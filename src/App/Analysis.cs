using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using MingCleanUp.Core;
using MingCleanUp.Services;
using static MingCleanUp.Visuals;

namespace MingCleanUp;

public partial class MainWindow
{
    readonly Func<string, IAnalysisProvider> createAnalysis;
    readonly Dictionary<string, AgentAdvice> advice = new(StringComparer.Ordinal);

    static string TierName(AdviceTier tier) => tier switch
    {
        AdviceTier.Rebuild => "可重建",
        AdviceTier.Review => "需核对",
        _ => "建议保留"
    };

    static StackPanel AdviceDetails(AgentAdvice item)
    {
        var heading = Cols(-1, 0);
        heading.Put(T(item.Provider + " 建议", 13, "#6356AA", true));
        heading.Put(Tag(TierName(item.Tier), "#6356AA", "#F4F2FB"), 1);
        return Stack(heading, T(item.Title, 14, Ink, true, true).Space(top: 7),
            T(item.Reason, 12.5, Sub, wrap: true).Space(top: 6),
            T("核对方法", 12, Ink, true).Space(top: 10), T(item.Check, 12.5, Sub, wrap: true).Space(top: 4));
    }

    Border AnalysisSummary()
    {
        var line = Cols(-1, 0);
        var counts = string.Join("    ", Enum.GetValues<AdviceTier>().Select(t =>
            $"{TierName(t)} {advice.Values.Count(a => a.Tier == t):N0}"));
        line.Put(Stack(T($"AI 已分析 {advice.Count:N0} 项", 14, Ink, true),
            T(counts, 12.5, Sub).Space(top: 5)).Space(right: 8));
        line.Put(Button("查看建议", ShowAdvice, "Quiet", "\uE8A5"), 1);
        var box = Box(line, Paper, 12, line: true);
        box.Padding = new Thickness(19, 13, 13, 13);
        return box.Space(top: 14);
    }

    void ShowAdvice()
    {
        if (report == null) return;
        var files = report.Items.Where(f => advice.ContainsKey(f.Path))
            .OrderBy(f => advice[f.Path].Tier).ThenByDescending(f => f.Size).ToArray();
        var list = new ListBox
        {
            BorderThickness = new Thickness(0), ItemsSource = files.Select(f => new ResultLine(this, f)).ToArray(),
            ItemTemplate = (DataTemplate)FindResource("AdviceRow"), ItemContainerStyle = (Style)FindResource("FlatItem"),
            HorizontalContentAlignment = HorizontalAlignment.Stretch, SelectedIndex = 0
        };
        ScrollViewer.SetHorizontalScrollBarVisibility(list, ScrollBarVisibility.Disabled);
        var target = T("选择文件可查看建议", 13, Sub, wrap: true);
        var open = Button("查看文件详情", () =>
        {
            if (list.SelectedItem is not ResultLine line) return;
            Window.GetWindow(list)?.Close();
            var view = line.File.Category == Category.Residue ? ViewId.Cache :
                Categories.First(c => CategoryOf(c) == line.File.Category);
            query = selectedGroup = "";
            sizeFilter = 0;
            sortMode = 4;
            focusPath = line.File.Path;
            Navigate(view, false);
        }, "Solid");
        var bottom = Cols(-1, 0);
        bottom.Put(target.Space(right: 12));
        bottom.Put(open, 1);
        void Show()
        {
            if (list.SelectedItem is not ResultLine row) return;
            target.Text = advice[row.File.Path].Reason;
            target.ToolTip = target.Text;
        }
        list.SelectionChanged += (_, _) => Show();
        Show();
        var grid = Rows(-1, 0);
        grid.Put(list);
        grid.Put(bottom.Space(top: 12), 0, 1);
        OpenPanel("本次 AI 建议", grid);
    }

    async Task Analyze(Finding? single = null)
    {
        if (report == null || op != null) return;
        var protectedFiles = settings.Published.ToHashSet(StringComparer.OrdinalIgnoreCase);
        IEnumerable<Finding> scope = single != null ? [single] :
            rows != null ? rows.Items.OfType<ResultLine>().Select(r => r.File) : report.Items;
        var pending = scope.Where(f => !protectedFiles.Contains(f.Path) &&
            (single != null || !advice.ContainsKey(f.Path))).ToArray();
        if (pending.Length == 0)
        {
            Notice("当前范围没有待分析项。可在文件详情中重新分析单项。");
            return;
        }
        var description = single != null ? "当前项目" : page == ViewId.Home
            ? $"各分类轮流取样    待分析 {pending.Length:N0} 项" : $"按筛选结果顺序    待分析 {pending.Length:N0} 项";
        if (single == null && page == ViewId.Home)
            pending = AgentPlan.Prioritize(pending).Take(AgentPlan.MaxItems).ToArray();

        var provider = createAnalysis(settings.CodexModel);
        var dialog = new AnalysisDialog(this, provider, description, pending, report.Items, keepers);
        if (dialog.ShowDialog() != true) return;
        var plan = dialog.Plan;
        var source = Begin(provider.Name + " 正在分析", "保留本地规则与手动选择，不会移动或删除文件。");
        var cancel = Button("停止分析", () => source.Cancel(), "Action", "\uE711");
        Tools.Children.Add(cancel);
        var stage = T("正在准备文件信息…", 18, Ink, true);
        var amount = T("", 13, Sub);
        var elapsed = T("", 13, Sub);
        var clock = Stopwatch.StartNew();
        var timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        timer.Tick += (_, _) => elapsed.Text = $"已用 {clock.Elapsed:mm\\:ss}    正在等待 {provider.Name}，可随时停止";
        timer.Start();
        var bar = new ProgressBar { IsIndeterminate = true, Height = 4, Foreground = Brush(Blue),
            Background = Brush(Sky), BorderThickness = new Thickness(0) };
        var panel = Stack(Mascot(100).Space(bottom: 18), stage, amount.Space(top: 9), bar.Space(0, 20, 0, 15), elapsed);
        panel.MaxWidth = 535;
        panel.VerticalAlignment = VerticalAlignment.Center;
        foreach (var line in panel.Children.OfType<TextBlock>()) line.TextAlignment = TextAlignment.Center;
        Body.Children.Add(Box(panel, Paper, 14, 20, true));
        var progress = new Progress<AnalysisProgress>(p =>
        {
            if (!ReferenceEquals(op, source)) return;
            stage.Text = $"正在分析第 {p.Batch} / {p.TotalBatches} 批";
            amount.Text = $"已收到 {p.Completed} 项建议    本次共 {p.Requested} 项";
        });
        try
        {
            var result = await Task.Run(() => AgentReview.RunAsync(provider, plan, progress, source.Token));
            foreach (var (path, item) in result.Advice) advice[path] = item;
            var count = result.Advice.Count;
            var prefix = result.Cancelled ? "已停止分析。" : result.Failure ?? "";
            Notice(prefix + $"收到 {count} / {plan.Length} 项建议。" +
                (count < plan.Length ? "其余项目保留原有判断。" : "可在文件详情查看。"));
        }
        catch { Notice("分析未完成，已保留原有判断。"); }
        finally
        {
            timer.Stop();
            Finish(page);
        }
    }
}
