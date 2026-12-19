using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using MingCleanUp.Core;
using MingCleanUp.Services;
using static MingCleanUp.Visuals;

namespace MingCleanUp;

public partial class MainWindow
{
    readonly Dictionary<Finding, ResultTab> suggestions = new(ReferenceEqualityComparer.Instance);
    int recommendedCount, optionalCount;
    long recommendedBytes;
    Border? suggestionCard;
    string sourceFilter = "";
    readonly Dictionary<string, (int Count, long Bytes)> sources = new(StringComparer.OrdinalIgnoreCase);

    void RefreshSuggestions()
    {
        suggestions.Clear();
        sources.Clear();
        recommendedCount = optionalCount = 0;
        recommendedBytes = 0;
        if (report == null) return;
        var peerCounts = report.Items.Where(CanKeep).GroupBy(f => f.Group)
            .ToDictionary(g => g.Key, g => g.Count());
        foreach (var f in report.Items)
        {
            if (f.IsDirectory) continue;
            var hint = advice.GetValueOrDefault(f.Path);
            if (settings.Locked(f) || IsKept(f) || f.NeedsKeeper && peerCounts.GetValueOrDefault(f.Group) < 2 ||
                hint?.Tier == AdviceTier.Keep)
                suggestions[f] = ResultTab.Retained;
            else if (f.Category == Category.Cache && f.RecommendedCache && f.Eligibility == Eligibility.Selectable &&
                !f.IsPersonal && !f.NeedsKeeper && hint?.Tier is null or AdviceTier.Rebuild)
            {
                suggestions[f] = ResultTab.Primary;
                recommendedCount++;
                recommendedBytes += f.Size;
                string source = CacheTitle(f);
                var totals = sources.GetValueOrDefault(source);
                sources[source] = (totals.Count + 1, totals.Bytes + f.Size);
            }
            else
            {
                suggestions[f] = ResultTab.Optional;
                optionalCount++;
            }
        }
    }

    ResultTab DefaultSuggestionTab() => recommendedCount > 0 ? ResultTab.Primary :
        optionalCount > 0 ? ResultTab.Optional : ResultTab.Retained;

    string SuggestionNote() => resultTab switch
    {
        ResultTab.Primary => $"可重建的缓存共 {Bytes(recommendedBytes)}。请先退出相关程序，勾选后再复核。",
        ResultTab.Optional => (recommendedCount == 0 ? "暂无推荐清理项。" : "") + "核对用途、重建成本或保留件后再选择。",
        _ => "受保护的文件不能清理。助手建议保留的普通文件仍由你决定。"
    };

    Border SuggestionSummary()
    {
        suggestionCard = Box(SuggestionContent(), Paper, 14, 0, true).Space(top: 15);
        return suggestionCard;
    }

    Grid SuggestionContent()
    {
        var row = Cols(45, -1, 0);
        row.Put(Tile(Category.Cache));
        var heading = H(T("推荐清理", 15, Ink, true),
            Num($"{recommendedCount:N0} 项    {Bytes(recommendedBytes)}", 16, Teal).Space(12));
        var description = recommendedCount > 0 ? "仅含可重建的缓存" : "暂未发现适合批量清理的缓存";
        if (sources.Count > 0)
        {
            var largest = sources.MaxBy(pair => pair.Value.Bytes);
            description = $"{largest.Key}占用 {Bytes(largest.Value.Bytes)}";
        }
        if (optionalCount > 0) description += $"，另有 {optionalCount:N0} 项需要你决定";
        if (report!.FindingsOmitted > 0) description += "。仅统计已列出的文件";
        var info = Stack(heading, T(description, 12.5, Sub, wrap: true).Space(top: 4));
        row.Put(info.Space(right: 12), 1);
        row.Put(Button("查看清理建议", () => Navigate(ViewId.Suggestions), "Solid", "\uE76C"), 2);
        return row.Space(18, 13, 17, 13);
    }

    bool IsRecommended(Finding f) => suggestions.GetValueOrDefault(f) == ResultTab.Primary;

    static string CacheTitle(Finding file)
    {
        if (file.Label == "浏览器磁盘缓存")
        {
            if (file.Path.Contains(@"\Google\Chrome\", StringComparison.OrdinalIgnoreCase)) return "Chrome 浏览器缓存";
            if (file.Path.Contains(@"\Microsoft\Edge\", StringComparison.OrdinalIgnoreCase)) return "Edge 浏览器缓存";
        }
        if (file.Label == "图形缓存")
            return Path.GetFileName(Path.GetDirectoryName(Path.GetDirectoryName(file.Path))) + " 图形缓存";
        return AgentPlan.Kind(file);
    }

    bool BySource => page == ViewId.Suggestions && resultTab == ResultTab.Primary;

    Button SourceSelector()
    {
        var button = Button("按来源筛选", PickSource, "Action");
        var title = sourceFilter == "" ? "全部来源" : sourceFilter;
        var label = Cols(19, -1, 16);
        label.Put(Symbol("\uE71C", 14));
        label.Put(T(title).Space(6, 0, 6), 1);
        label.Put(Symbol("\uE70D", 10), 2);
        button.Content = label;
        button.MaxWidth = 200;
        button.Height = 40;
        button.ToolTip = title;
        AutomationProperties.SetHelpText(button, title);
        return button;
    }

    void PickSource()
    {
        var menu = new ContextMenu { PlacementTarget = selector,
            Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom, MaxWidth = 420, MaxHeight = 390 };
        void Add(string source, int count, long bytes)
        {
            var line = Cols(-1, 0);
            line.Put(T(source == "" ? "全部来源" : source, 13, Ink, true).Space(right: 20));
            line.Put(T($"{count:N0} 项    {Bytes(bytes)}", 12.5, Sub), 1);
            var option = new MenuItem { Header = line, IsChecked = sourceFilter == source, Padding = new Thickness(8) };
            AutomationProperties.SetName(option, source == "" ? "全部来源" : source);
            option.Click += (_, _) =>
            {
                sourceFilter = source;
                focusPath = null;
                Navigate(page, false);
            };
            menu.Items.Add(option);
        }
        Add("", recommendedCount, recommendedBytes);
        foreach (var (name, stats) in sources.OrderByDescending(x => x.Value.Bytes))
            Add(name, stats.Count, stats.Bytes);
        menu.IsOpen = true;
    }

    Finding[] VisibleRecommendations() => results.Where(f => visible.Contains(f.Path) &&
        IsRecommended(f) && !selected.ContainsKey(f.Path) && MayPick(f)).ToArray();

    void SelectRecommendations()
    {
        if (op != null || page is not (ViewId.Suggestions or ViewId.Cache)) return;
        var files = VisibleRecommendations();
        foreach (var file in files) selected[file.Path] = new Pick(file);
        RefreshChecks();
        Notice($"已勾选当前可见的 {files.Length:N0} 项推荐缓存，点击「清理所选」复核");
    }
}
