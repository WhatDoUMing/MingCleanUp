using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using MingCleanUp.Core;
using MingCleanUp.Services;
using static MingCleanUp.Visuals;

namespace MingCleanUp;

public partial class MainWindow
{
    readonly HashSet<string> visible = new(StringComparer.OrdinalIgnoreCase);
    ListBox? rows;
    ScrollViewer? inspector;
    TextBlock? tally;
    Button? multi;
    Button? selector;
    Button? sorter;
    Finding[] results = [];
    Dictionary<string, Finding[]> groups = new(StringComparer.Ordinal);
    CancellationTokenSource? inspecting;
    string? focusPath;
    bool previewOpen;
    int sortMode, sizeFilter;
    static readonly long[] Sizes = [0, 1L << 20, 10L << 20, 100L << 20, 1L << 30];
    static string SizeLabel(int index) => index == 0 ? "所有大小" : "至少 " + Bytes(Sizes[index]);
    static readonly string[] SortTitles = ["默认排序", "体积从大到小", "最近修改", "最久未修改", "按 AI 建议排序"];
    static readonly IComparer<string> ByVersion = Comparer<string>.Create((a, b) =>
        CultureInfo.InvariantCulture.CompareInfo.Compare(a, b, CompareOptions.NumericOrdering | CompareOptions.IgnoreCase));

    void ClearInspection()
    {
        CancelPreview();
        if (rows != null) rows.SelectionChanged -= RowFocus;
        visible.Clear();
        rows = null;
        inspector = null;
        previewOpen = false;
        tally = null;
        multi = selector = sorter = null;
        results = [];
        groups.Clear();
        projects.Clear();
        tabSize = null;
    }

    void CancelPreview()
    {
        inspecting?.Cancel();
        inspecting?.Dispose();
        inspecting = null;
    }

    bool IsKept(Finding f) => keepers.TryGetValue(f.Group, out var k) && k.Path == f.Path;
    bool CanKeep(Finding f) => f.Group.Length != 0 && (f.Category == Category.Duplicate || f.Category == Category.Iteration && f.IsPreview);
    bool NeedsReview(Finding f) => f.Eligibility == Eligibility.Manual || f.IsPersonal;
    bool MayPick(Finding f) => !settings.Locked(f) && !IsKept(f) && (!f.NeedsKeeper || keepers.ContainsKey(f.Group));
    bool IsBatch(Finding f) => f.Eligibility == Eligibility.Batch && f.IsPreview && !f.IsPersonal && MayPick(f);

    string Caption(Finding f)
    {
        if (IsKept(f)) return "保留基准";
        if (selected.ContainsKey(f.Path)) return "已选";
        if (settings.Published.Contains(f.Path, StringComparer.OrdinalIgnoreCase)) return "已保护";
        if (f.Category == Category.Software) return f.IsGame ? "游戏" : "应用";
        if (settings.Locked(f)) return f.Category == Category.Iteration ? "保留" : "只读";
        if (IsRecommended(f)) return "推荐清理";
        if (f.NeedsKeeper && !keepers.ContainsKey(f.Group)) return "待指定保留件";
        if (f.IsPersonal) return "逐件核对";
        if (f.Eligibility == Eligibility.Batch) return "可重建";
        if (NeedsReview(f)) return "待核对";
        return "可选择";
    }

    internal sealed class ResultLine(MainWindow owner, Finding file) : INotifyPropertyChanged
    {
        public Finding File => file;
        public string Name { get; } = owner.BySource ? CacheTitle(file) : file.Category == Category.Iteration ?
            Path.GetFileName(Path.GetDirectoryName(file.Path)) + "    " + Path.GetFileName(file.Path) : Path.GetFileName(file.Path);
        public string Parent { get; } = (owner.BySource ? Path.GetFileName(file.Path) + "    " : owner.page == ViewId.Suggestions ? file.Label + "    " :
            file.Category == Category.Software ? "" : file.IsDirectory ? "工程目录    " : file.Category == Category.Large ? "大文件    " : "") +
            (Path.GetDirectoryName(file.Path) ?? file.Path);
        public string Space { get; } = Bytes(file.Size);
        public string State => owner.Caption(file);
        public string Suggestion => owner.advice.TryGetValue(file.Path, out var item) ? "AI " + TierName(item.Tier) : "";
        public string? Summary => owner.advice.GetValueOrDefault(file.Path)?.Reason;
        bool Chosen => owner.selected.ContainsKey(file.Path);
        public Brush Color => Brush(Chosen || owner.IsKept(file) || owner.IsRecommended(file) ? Teal : owner.settings.Locked(file) ? Muted : Blue);
        public bool CanToggle => Chosen || owner.MayPick(file);
        public string ToggleDescription => (Chosen ? "从清单移除" : !CanToggle ? State :
            owner.NeedsReview(file) ? "逐件核对" : "加入清单") + "    " + Name;
        public Brush CheckEdge => Brush(Chosen ? "#6FC7A9" : CanToggle ? "#A4ADBC" : "#E2E6ED");
        public Brush CheckColor => Brush(Chosen ? Mint : Paper);
        public Brush CheckInk => Brush(Chosen ? Teal : Sub);
        public bool Software => file.Category == Category.Software;
        public string SoftwareGlyph => file.IsGame ? "\uE7FC" : "\uECAA";
        public string CheckMark => Chosen ? "\uE73E" : CanToggle ? "" : "\uE72E";
        public event PropertyChangedEventHandler? PropertyChanged;
        public void Update() => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(null));
    }

    void ShowResults()
    {
        Synopsis.Text = page switch
        {
            ViewId.Suggestions => report == null ? "扫描后查看推荐清理项及其依据。" : SuggestionNote(),
            ViewId.Projects => "按工程核对预览和大文件。工程目录、源文件和发布件受保护。",
            ViewId.Software => "查看应用和游戏本体，已识别的缓存与日志另计。",
            ViewId.Duplicates => "完整内容一致的文件按组展示。每组需指定一份保留件。",
            ViewId.Personal => "仅根据修改日期筛选。打开原件核对后，可以逐件加入清单。",
            ViewId.Cache => "请先退出对应软件。查看用途和重建成本后再选择。",
            _ => throw new ArgumentOutOfRangeException(nameof(page))
        };
        results = ItemsFor(page).ToArray();
        if (results.Length == 0)
        {
            var deep = report != null && page == ViewId.Duplicates && !scannedDeep;
            string title = report == null ? "从一次只读扫描开始" : deep ? "还没有核验重复内容" :
                page == ViewId.Suggestions ? "没有需要清理的候选文件" : "没有符合条件的项目";
            var hint = report == null ? "当前范围    " + settings.Root : deep
                ? "核验时会在本机读取候选文件内容，较大的目录可能需要一些时间。"
                : $"已扫描 {report!.Files:N0} 个文件，跳过 {report.Skipped:N0} 处。可调整范围或检查扫描详情。";
            var action = report == null ? Button("开始扫描", () => _ = Scan(), "Solid")
                : deep ? Button("启用内容核验并重扫", () => { settings.Deep = true; SaveOptions(); _ = Scan(); }, "Solid")
                : page == ViewId.Suggestions && catalog != null ? Button("查看全量清单", ShowInventory)
                : Button("扫描详情", ShowGaps);
            var center = Stack(Tile(CategoryOf(page), 46), T(title, 18, Ink, true).Space(top: 20),
                T(hint, 13, Sub, wrap: true).Space(top: 9), action.Space(top: 22));
            center.MaxWidth = 480;
            center.VerticalAlignment = VerticalAlignment.Center;
            foreach (var element in center.Children.OfType<FrameworkElement>()) element.HorizontalAlignment = HorizontalAlignment.Center;
            Body.Children.Add(Box(center, Paper, 14, 22, true));
            return;
        }
        groups = results.Where(x => x.Group.Length > 0).GroupBy(x => x.Group)
            .ToDictionary(g => g.Key, g => g.OrderBy(x => x.Path, ByVersion).ToArray());
        if (page == ViewId.Projects) IndexProjects();
        if (!groups.ContainsKey(selectedGroup) && !HasProjectFilter()) selectedGroup = "";

        var layout = Rows(0, 0, -1);
        if (page is ViewId.Projects or ViewId.Software or ViewId.Suggestions) layout.Put(ResultTabs());
        var filter = Cols(-1, 0, 0);
        var field = Cols(29, -1, 30);
        field.Put(Symbol("\uE721", 15, Muted));
        string placeholder = page == ViewId.Software ? "搜索软件名、路径或平台    Ctrl+F" : "搜索文件名、路径或用途    Ctrl+F";
        var hintText = field.Put(T(placeholder, 12.5, Muted), 1);
        hintText.IsHitTestVisible = false;
        search = field.Put(new TextBox { Text = query, BorderThickness = new Thickness(0),
            Padding = new Thickness(0), Background = Brushes.Transparent, Foreground = Brush(Ink),
            VerticalContentAlignment = VerticalAlignment.Center }, 1);
        AutomationProperties.SetName(search, "搜索文件");
        var reset = field.Put(IconButton("\uE711", "清空搜索", () => search.Clear()), 2);
        void SearchChanged()
        {
            query = search.Text.Trim();
            hintText.Visibility = search.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
            reset.Visibility = search.Text.Length == 0 ? Visibility.Hidden : Visibility.Visible;
        }
        SearchChanged();
        search.TextChanged += (_, _) => { SearchChanged(); FilterResults(); };
        var searchBox = Box(field, Paper, 9, 3, true);
        search.GotKeyboardFocus += (_, _) => searchBox.BorderBrush = Brush("#AAC4F6");
        search.LostKeyboardFocus += (_, _) => searchBox.BorderBrush = Brush(Edge);
        filter.Put(searchBox);
        if (BySource) selector = filter.Put(SourceSelector().Space(10), 1);
        if (page is ViewId.Projects or ViewId.Duplicates)
        {
            selector = filter.Put(Button("筛选组", GroupPicker, "Action", "\uE71C").Space(10), 1);
            selector.MaxWidth = 208;
            selector.Height = 40;
            UpdateGroupLabel();
        }
        if (page is ViewId.Personal or ViewId.Cache)
        {
            selector = filter.Put(Button(SizeLabel(sizeFilter), SizePicker, "Action", "\uE71C").Space(10), 1);
            selector.Height = 40;
        }
        sorter = filter.Put(Button(SortTitles[sortMode], SortPicker, "Action", "\uE8CB").Space(10), 2);
        sorter.Height = 40;
        layout.Put(filter.Space(bottom: 15), 0, 1);

        var columns = Cols(-1.52, 15, -1);
        columns.ColumnDefinitions[2].MinWidth = 320;
        var table = Rows(52, 1, -1);
        var header = Cols(-1, 0);
        tally = header.Put(T("", 13, Sub, true));
        multi = header.Put(page is ViewId.Suggestions or ViewId.Cache ?
            Button("勾选推荐项", SelectRecommendations, "Quiet") : Button("选中本组可重建项", BatchPick, "Quiet"), 1);
        multi.Visibility = Visibility.Collapsed;
        table.Put(header.Space(18, 0, 10));
        table.Put(Divider(), 0, 1);
        rows = table.Put(new ListBox
        {
            BorderThickness = new Thickness(0), Background = Brushes.Transparent, Padding = new Thickness(0),
            HorizontalContentAlignment = HorizontalAlignment.Stretch, ItemTemplate = (DataTemplate)FindResource("ResultRow"),
            ItemContainerStyle = (Style)FindResource("FlatItem")
        }.Space(1, 0, 1, 6), 0, 2);
        VirtualizingPanel.SetIsVirtualizing(rows, true);
        VirtualizingPanel.SetVirtualizationMode(rows, VirtualizationMode.Recycling);
        ScrollViewer.SetHorizontalScrollBarVisibility(rows, ScrollBarVisibility.Disabled);
        ScrollViewer.SetVerticalScrollBarVisibility(rows, ScrollBarVisibility.Auto);
        AutomationProperties.SetName(rows, "分析结果");
        rows.SelectionChanged += RowFocus;
        rows.PreviewKeyDown += (_, e) =>
        {
            if (e.Key != Key.Space || rows.SelectedItem is not ResultLine item) return;
            e.Handled = true;
            Toggle(item);
        };
        columns.Put(Box(table, Paper, 14, line: true));
        inspector = Scroll(Stack());
        columns.Put(Box(inspector.Space(0, 3, 0, 5), Paper, 14, line: true), 2);
        layout.Put(columns, 0, 2);
        Body.Children.Add(layout);
        FilterResults();
    }

    void SizePicker()
    {
        var menu = new ContextMenu { PlacementTarget = tabSize ?? selector, Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom };
        for (int i = 0; i < Sizes.Length; i++)
        {
            var index = i;
            var option = new MenuItem { Header = SizeLabel(i), IsChecked = sizeFilter == i, Padding = new Thickness(9) };
            option.Click += (_, _) => { sizeFilter = index; Navigate(page, false); };
            menu.Items.Add(option);
        }
        menu.IsOpen = true;
    }

    void SortPicker()
    {
        var menu = new ContextMenu { PlacementTarget = sorter, Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom };
        for (int i = 0; i < SortTitles.Length; i++)
        {
            var index = i;
            var option = new MenuItem { Header = SortTitles[i], IsChecked = sortMode == i, Padding = new Thickness(9) };
            option.Click += (_, _) => { sortMode = index; Navigate(page, false); };
            menu.Items.Add(option);
        }
        menu.IsOpen = true;
    }

    string GroupName(string key)
    {
        if (key.StartsWith(ProjectPrefix, StringComparison.Ordinal)) return ProjectTitle(key[ProjectPrefix.Length..]);
        var g = groups[key];
        if (page == ViewId.Duplicates) return $"{Path.GetFileName(g[0].Path)}    {g.Length} 份相同内容";
        var project = Path.GetFileName(g[0].Project);
        var series = key["iteration:".Length..];
        return $"{project}    {Path.GetRelativePath(g[0].Project, series)}    {g.Length} 项";
    }

    void UpdateGroupLabel()
    {
        if (selector == null) return;
        string label = selectedGroup.Length > 0 ? GroupName(selectedGroup) :
            page == ViewId.Projects ? AllProjectsLabel() : $"全部分组    {groups.Count:N0}";
        var bar = Cols(22, -1, 17);
        bar.Put(Symbol("\uE71C", 14));
        bar.Put(T(label).Space(5, 0, 9), 1);
        bar.Put(Symbol("\uE70D", 10), 2);
        selector.Content = bar;
        selector.ToolTip = HasProjectFilter() && selectedGroup.Length > ProjectPrefix.Length ? selectedGroup[ProjectPrefix.Length..] : label;
        AutomationProperties.SetName(selector, label);
    }

    void GroupPicker()
    {
        var menu = new ContextMenu { PlacementTarget = selector, Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom,
            MaxWidth = 530, MaxHeight = 390 };
        void Option(string key, string label, string? detail = null)
        {
            var option = new MenuItem { Header = T(label), IsChecked = selectedGroup == key,
                Padding = new Thickness(9, 7, 12, 7), ToolTip = detail };
            option.Click += (_, _) =>
            {
                selectedGroup = key;
                if (page == ViewId.Projects)
                {
                    if (!results.Any(f => InScope(f) && MatchesTab(f, resultTab))) resultTab = ResultTab.All;
                    Navigate(page, false);
                }
                else { UpdateGroupLabel(); FilterResults(); }
            };
            menu.Items.Add(option);
        }
        Option("", "显示全部");
        if (page == ViewId.Projects) ProjectOptions(Option);
        else
        {
            foreach (var (key, group) in groups.OrderByDescending(g => g.Value.Sum(x => x.Size)))
                Option(key, GroupName(key), group[0].Path);
        }
        menu.IsOpen = true;
    }

    void FilterResults()
    {
        if (rows == null) return;
        var items = results.Where(f => f.Size >= Sizes[sizeFilter] && InScope(f) &&
            (page is not (ViewId.Projects or ViewId.Software or ViewId.Suggestions) || MatchesTab(f, resultTab))
            && (!BySource || sourceFilter == "" || CacheTitle(f).Equals(sourceFilter, StringComparison.OrdinalIgnoreCase))
            && (query.Length == 0 || f.Path.Contains(query, StringComparison.OrdinalIgnoreCase)
                || BySource && CacheTitle(f).Contains(query, StringComparison.OrdinalIgnoreCase)
                || f.Label.Contains(query, StringComparison.OrdinalIgnoreCase) || f.Reason.Contains(query, StringComparison.OrdinalIgnoreCase)));
        items = sortMode switch
        {
            1 => items.OrderByDescending(x => x.Size),
            2 => items.OrderByDescending(x => x.ModifiedUtc),
            3 => items.OrderBy(x => x.ModifiedUtc),
            4 => items.OrderBy(f => advice.TryGetValue(f.Path, out var item) ? (int)item.Tier : 3).ThenByDescending(f => f.Size),
            _ when page == ViewId.Projects && resultTab is ResultTab.All or ResultTab.Iterations =>
                items.OrderBy(f => f.Project.Length == 0).ThenBy(f => f.Project, ByVersion)
                    .ThenBy(f => f.IsDirectory ? 0 : f.Category == Category.Iteration ? 1 : 2)
                    .ThenBy(f => f.Group, ByVersion).ThenBy(f => f.Path, ByVersion),
            _ when page == ViewId.Duplicates => items.OrderByDescending(x => x.Size).ThenBy(x => x.Group),
            _ when page == ViewId.Cache => items.OrderByDescending(IsRecommended).ThenByDescending(x => x.Size),
            _ => items.OrderByDescending(x => x.Size)
        };
        var values = items.Select(f => new ResultLine(this, f)).ToArray();
        visible.Clear();
        foreach (var row in values) visible.Add(row.File.Path);
        rows.ItemsSource = values;
        rows.SelectedItem = values.FirstOrDefault(x => x.File.Path == focusPath) ?? values.FirstOrDefault();
        if (rows.SelectedItem != null) rows.ScrollIntoView(rows.SelectedItem);
        else { CancelPreview(); inspector!.Content = T("没有匹配的文件", 14, Muted).Space(22, 22); }
        RefreshChecks(false);
    }

    void RowFocus(object sender, SelectionChangedEventArgs e)
    {
        if (rows?.SelectedItem is not ResultLine current) return;
        focusPath = current.File.Path;
        Inspect(current.File);
        if (page == ViewId.Projects) UpdateCounts();
    }

    void ToggleRow(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: ResultLine item }) Toggle(item);
        e.Handled = true;
    }

    void Toggle(ResultLine row)
    {
        if (rows == null) return;
        if (rows.SelectedItem is not ResultLine focus || focus.File != row.File) rows.SelectedItem = row;
        var f = row.File;
        if (!selected.Remove(f.Path))
        {
            if (!MayPick(f)) { Notice(f.NeedsKeeper && !settings.Locked(f) ? "请先指定本组保留件" : "此项受保护"); return; }
            if (NeedsReview(f)) { Inspect(f, true); return; }
            selected.Add(f.Path, new Pick(f, keepers.GetValueOrDefault(f.Group), null, keeperProofs.GetValueOrDefault(f.Group)));
        }
        RefreshChecks();
    }

    async Task Keep(Finding file)
    {
        if (op != null || !CanKeep(file)) return;
        var source = Begin("正在核验保留件", "核对文件身份与完整内容");
        Tools.Children.Add(Button("取消", () => source.Cancel()));
        Body.Children.Add(T(file.Path, 14, Sub, wrap: true));
        try
        {
            var proof = await Task.Run(() => FileProof.Read(file.Path, source.Token));
            source.Token.ThrowIfCancellationRequested();
            if (proof.Stamp.FileId != file.FileId || proof.Stamp.ModifiedUtc != file.ModifiedUtc ||
                proof.Stamp.Size != file.Size || file.Digest.Length > 0 && proof.Digest != file.Digest)
                throw new IOException("保留件自扫描后已变化，请重新扫描");
            foreach (var f in selected.Values.Where(p => p.File.Group == file.Group).ToArray()) selected.Remove(f.File.Path);
            keepers[file.Group] = file;
            UpdateAdvice();
            keeperProofs[file.Group] = proof;
            Notice("已指定保留件，本组之前的选择已清空");
        }
        catch (OperationCanceledException) { Notice("已取消核对"); }
        catch (Exception e) { Error(e); }
        finally { Finish(page); }
    }

    Finding[] BatchCandidates() => rows?.SelectedItem is ResultLine row && row.File.Group.Length > 0
        ? groups[row.File.Group].Where(x => visible.Contains(x.Path) && IsBatch(x) && !selected.ContainsKey(x.Path)).ToArray()
        : [];

    void BatchPick()
    {
        var batch = BatchCandidates();
        foreach (var f in batch) selected[f.Path] = new Pick(f, keepers[f.Group], null, keeperProofs[f.Group]);
        RefreshChecks();
        Notice($"已加入当前组内可见的 {batch.Length} 份可重建预览");
    }

    void UpdateCounts()
    {
        if (tally == null || multi == null || rows == null) return;
        tally.Text = $"显示 {visible.Count:N0} / {results.Length:N0} 项";
        if (page == ViewId.Suggestions)
        {
            tally.Text = $"{visible.Count:N0} 项";
            if (resultTab == ResultTab.Primary)
                tally.Text += $"    {Bytes(results.Where(f => visible.Contains(f.Path)).Sum(f => f.Size))}";
        }
        else if (advice.Count > 0 && visible.Count(advice.ContainsKey) is > 0 and var reviewed)
            tally.Text += $"    AI {reviewed:N0} 项";
        if (page == ViewId.Software) tally.Text += $"    {Bytes(results.Where(f => visible.Contains(f.Path)).Sum(f => f.Size))}";
        if (page is ViewId.Suggestions or ViewId.Cache)
        {
            var pending = VisibleRecommendations().Length;
            multi.Visibility = pending > 0 ? Visibility.Visible : Visibility.Collapsed;
            multi.Content = $"勾选推荐项 ({pending:N0})";
            multi.ToolTip = "只勾选当前筛选结果中的低风险可重建缓存";
            return;
        }
        if (page != ViewId.Projects) return;
        var count = BatchCandidates().Length;
        multi.Visibility = count == 0 ? Visibility.Collapsed : Visibility.Visible;
        multi.Content = $"选中本组可重建项 ({count})";
    }

    void RefreshChecks(bool repaint = true)
    {
        if (rows != null && repaint)
        {
            foreach (var row in rows.Items.OfType<ResultLine>()) row.Update();
            if (rows.SelectedItem is ResultLine current) Inspect(current.File);
        }
        UpdateCounts();
        RefreshTray();
    }
}
