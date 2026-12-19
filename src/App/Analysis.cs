using System.Diagnostics;
using System.Windows;
using System.Windows.Threading;
using System.Windows.Controls;
using MingCleanUp.Services;
using static MingCleanUp.Visuals;

namespace MingCleanUp;

public partial class MainWindow
{
    readonly Func<AgentBinding, IAnalysisProvider> createAnalysis;
    readonly Dictionary<string, AgentAdvice> advice = new(StringComparer.Ordinal);
    AgentBinding binding;
    ScanCatalog? catalog;
    InventoryReview? review;
    InventoryProgress? latestQuery;
    CancellationTokenSource? analyzing;
    readonly HashSet<Task> pendingReviews = [];
    readonly Stopwatch analysisClock = new();
    TextBlock? analysisElapsed;
    bool closingAnalysis;
    string? analysisFailure;
    event Action? AdviceChanged;

    string AgentCaption => binding.Local ? "仅本地" : binding.Chat ? binding.Name : !binding.Ready ? "设置助手" :
        binding.Agent switch { "doubao" => "豆包", "dsh" => "DSH", _ => binding.Name };
    string AnalysisHint => binding.Local ? "仅在本机扫描，文件不会自动删除。" :
        binding.Chat ? "扫描后可交给常用对话助手分析，无需 API Key。只有主动分享才会提供脱敏特征。" : !binding.Ready ?
        "首次扫描时可设置自动分析助手，也可仅在本机扫描。" :
        $"扫描后由 {AgentCaption} 自动分析{(binding.IncludeNames ? "，包含文件名" : "，不发送文件名")}。处置文件需本人确认。";

    static string TierName(AdviceTier tier) => tier switch
    {
        AdviceTier.Rebuild => "可重建",
        AdviceTier.Review => "需核对",
        _ => "建议保留"
    };

    static StackPanel AdviceDetails(AgentAdvice item)
    {
        var heading = Cols(-1, 0);
        heading.Put(T(item.Provider + (item.Shared ? " 同类建议" : " 单项建议"), 13, "#6356AA", true));
        heading.Put(Tag(TierName(item.Tier), "#6356AA", "#F4F2FB"), 1);
        return Stack(heading, T(item.Title, 14, Ink, true, true).Space(top: 7),
            T(item.Reason, 12.5, Sub, wrap: true).Space(top: 6),
            T("核对方法", 12, Ink, true).Space(top: 10), T(item.Check, 12.5, Sub, wrap: true).Space(top: 4));
    }

    bool SwitchAssistant(bool beforeScan = false)
    {
        if (op != null) return false;
        var dialog = new AnalysisDialog(this, binding, createAnalysis, catalog != null && !beforeScan);
        if (dialog.ShowDialog() != true) return false;
        if (binding == dialog.Choice) return true;
        try { dialog.Choice.Save(store); }
        catch (Exception ex) { Error(ex); return false; }
        ClearAnalysis(false);
        binding = dialog.Choice;
        if (!beforeScan)
        {
            if (page != ViewId.Settings) Navigate(page, false);
            _ = StartAnalysis();
        }
        return true;
    }

    void ClearAnalysis(bool closeCatalog)
    {
        RevokeHandoff();
        var previous = analyzing;
        analyzing = null;
        previous?.Cancel();
        latestQuery = null;
        review = null;
        analysisFailure = null;
        advice.Clear();
        RefreshSuggestions();
        if (closeCatalog)
        {
            catalog?.Dispose();
            catalog = null;
        }
    }

    async Task StopBeforeExit()
    {
        closingAnalysis = true;
        IsEnabled = false;
        Notice("正在关闭分析助手…");
        ClearAnalysis(false);
        var cleanup = Task.WhenAll(pendingReviews);
        await Dispatcher.Yield();
        try { await cleanup.WaitAsync(TimeSpan.FromSeconds(8)); }
        catch (Exception) { /* No recommendations can be accepted after cancellation. */ }
        pendingReviews.Clear();
        Close();
    }

    void UpdateAdvice()
    {
        advice.Clear();
        if (catalog != null && review?.Complete == true && report != null)
        {
            foreach (var f in report.Items)
                if (!IsKept(f) && catalog.Display.TryGetValue(f.Path, out var row) && review.For(row) is { } item)
                    advice[f.Path] = item;
        }
        RefreshSuggestions();
    }

    async Task StartAnalysis()
    {
        if (catalog == null || catalog.Count == 0 || !binding.Ready || analyzing != null || op != null) return;
        RevokeHandoff();
        var snapshot = catalog;
        var choice = binding;
        using var source = new CancellationTokenSource();
        analyzing = source;
        analysisClock.Restart();
        var clock = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        clock.Tick += (_, _) =>
        {
            if (analyzing == source && analysisElapsed != null) analysisElapsed.Text = analysisClock.Elapsed.ToString(@"mm\:ss");
        };
        clock.Start();
        latestQuery = null;
        analysisFailure = null;
        review = null;
        RefreshAgentBar();
        var progress = new Progress<InventoryProgress>(p =>
        {
            if (analyzing != source) return;
            latestQuery = p;
            RefreshAgentBar();
        });
        var job = Task.Run(() => AgentReview.RunAsync(createAnalysis(choice), snapshot, choice.IncludeNames, progress, source.Token));
        pendingReviews.Add(job);
        try
        {
            var result = await job;
            if (analyzing != source) return;
            if (source.IsCancellationRequested || result.Cancelled) analysisFailure = "已停止分析，保留本地扫描结果。";
            else if (result.Complete) review = result;
            else analysisFailure = result.Error ?? "未收到完整建议，保留本地扫描结果。";
        }
        catch
        {
            if (analyzing == source) analysisFailure = "无法启动助手，请检查配置。";
        }
        finally
        {
            clock.Stop();
            pendingReviews.Remove(job);
            if (analyzing == source)
            {
                analyzing = null;
                DisplayReview();
            }
        }
    }

    void DisplayReview()
    {
        UpdateAdvice();
        UpdateBadges();
        RefreshAgentBar();
        if (op == null && report != null && page == ViewId.Home && suggestionCard != null)
            suggestionCard.Child = SuggestionContent();
        if (op == null && page == ViewId.Suggestions && !previewOpen)
        {
            Navigate(page, false);
        }
        else if (rows != null)
        {
            foreach (var row in rows.Items.OfType<ResultLine>()) row.Update();
            UpdateCounts();
            if (!previewOpen && sortMode == 4) FilterResults();
            else if (!previewOpen && rows.SelectedItem is ResultLine current) Inspect(current.File);
        }
        AdviceChanged?.Invoke();
    }

    void RefreshAgentBar()
    {
        AgentBar.Visibility = Visibility.Collapsed;
        AgentBar.Child = null;
        analysisElapsed = null;
        if (op != null || page != ViewId.Home && !IsCategory(page) || report == null) return;
        if (catalog == null)
        {
            AgentBar.Child = T("保护清单已更新，旧索引已关闭。其他文件的选择仍有效，重新扫描后更新全量清单。", 12.5, Sub, wrap: true);
            AgentBar.Visibility = Visibility.Visible;
            return;
        }
        var line = Cols(-1, 0, 0);
        string title, detail;
        string limits = $"排除 {catalog.Excluded:N0} 个文件    跳过 {catalog.Skipped:N0} 处";
        if (analyzing is { } active)
        {
            title = $"{AgentCaption} 正在分析全部 {catalog.Count:N0} 项";
            detail = latestQuery == null ? "正在连接助手，可先查看本地结果" :
                $"{latestQuery.Phase}    查询 {latestQuery.Queries:N0} 次    已查阅 {latestQuery.FilesExamined:N0} 项明细";
            line.Put(Button("停止分析", active.Cancel, "Quiet"), 1);
        }
        else if (review == null && catalog.Count > 0 && (binding.Chat || analysisFailure != null))
        {
            bool waiting = handoff?.Active == true;
            title = waiting ? $"等待对话建议    {catalog.Count:N0} 项" :
                binding.Chat ? $"{binding.Name}    {catalog.Count:N0} 项待分析" : $"{AgentCaption} 分析未完成";
            detail = waiting ? "可以继续查看本地结果。网页回复可在「交给对话」中导入。" :
                analysisFailure ?? "复制请求给常用助手，无需 API Key。文件名、路径和内容留在本机。";
            var actions = H();
            if (analysisFailure != null) actions.Children.Add(Button("重试分析", () => _ = StartAnalysis(), "Quiet"));
            actions.Children.Add(Button("交给对话", ShowHandoff, "Action"));
            line.Put(actions, 1);
        }
        else if (review != null)
        {
            title = $"{review.Provider} 已覆盖 {review.Covered:N0} / {review.Total:N0} 项    单项建议 {review.Individual:N0}    同类建议 {review.Covered - review.Individual:N0}";
            detail = $"{(review.Provider == "对话助手" ? "提供明细" : "查阅明细")} {review.Inspected:N0} 项    {limits}";
        }
        else
        {
            title = catalog.Count == 0 ? "没有可分析的文件" : $"本地清单    {catalog.Files:N0} 个文件    {catalog.Directories:N0} 个目录";
            detail = limits;
        }
        var headline = T(title, 13, Ink, true);
        headline.ToolTip = title;
        var note = T(detail, 12, analysisFailure == null ? Sub : Warning);
        note.ToolTip = detail;
        var top = Cols(-1, 0);
        top.Put(headline);
        if (analyzing != null)
            analysisElapsed = top.Put(Num(analysisClock.Elapsed.ToString(@"mm\:ss"), 12, Muted, false).Space(8), 1);
        line.Put(Stack(top, note.Space(top: 3)).Space(right: 8));
        line.Put(Button("查看全量清单", ShowInventory, "Quiet", "\uE8A5"), 2);
        AgentBar.Child = line;
        AgentBar.Visibility = Visibility.Visible;
    }
}
