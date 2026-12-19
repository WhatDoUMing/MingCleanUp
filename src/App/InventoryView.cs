using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using MingCleanUp.Core;
using MingCleanUp.Services;
using static MingCleanUp.Visuals;

namespace MingCleanUp;

public partial class MainWindow
{
    sealed record InventoryLine(InventoryRow File, AgentAdvice? Advice)
    {
        public string Name => (File.Version < 0 ? "" : $"v{File.Version}    ") + Path.GetFileName(File.Path);
        public string Parent => Path.GetDirectoryName(File.Path) ?? File.Path;
        public string Space => Bytes(File.Bytes);
        public string Suggestion => Advice == null ? "" : $"{(Advice.Shared ? "同类" : "单项")}    {TierName(Advice.Tier)}";
    }

    void ShowInventory() => ShowInventory("");

    void ShowInventory(string initialPath)
    {
        if (catalog is not { } snapshot || report is not { } scan) return;
        const int pageSize = 80;
        var groups = snapshot.Groups.OrderByDescending(g => g.Count).ToArray();
        var groupInfo = groups.ToDictionary(g => g.Id);
        var candidates = scan.Items.DistinctBy(f => f.Path).ToDictionary(f => f.Path, StringComparer.Ordinal);
        var root = Rows(0, 0, -1, 0);
        var totals = T("", 12.5, Sub, wrap: true);
        root.Put(totals.Space(bottom: 13));
        var filter = Cols(0, 0, -1, 0, 0);
        var group = filter.Put(new ComboBox
        {
            ItemsSource = new[] { $"全部    {snapshot.Count:N0} 项" }.Concat(groups.Select(g =>
                $"{g.Kind.Subject}    {g.Count:N0} 项    {g.Id}")).ToArray(),
            SelectedIndex = 0, Width = 246, Padding = new Thickness(8, 6, 8, 6)
        });
        AutomationProperties.SetName(group, "按同类特征筛选");
        var order = filter.Put(new ComboBox
        {
            ItemsSource = new[] { "扫描顺序", "体积从大到小", "最久未修改" },
            SelectedIndex = 0, Width = 126, Padding = new Thickness(8, 6, 8, 6)
        }.Space(left: 10), 1);
        AutomationProperties.SetName(order, "全量清单排序");
        var field = filter.Put(new TextBox { Text = initialPath, Padding = new Thickness(8, 4, 8, 4),
            VerticalContentAlignment = VerticalAlignment.Center }.Space(10), 2);
        AutomationProperties.SetName(field, "搜索全量清单");
        var find = filter.Put(Button("搜索路径", null, "Action", "\uE721").Space(8), 3);
        var reset = filter.Put(Button("重置", null, "Quiet").Space(6), 4);
        root.Put(filter.Space(bottom: 13), 0, 1);
        var list = new ListBox
        {
            BorderThickness = new Thickness(0), ItemTemplate = (DataTemplate)FindResource("AdviceRow"),
            ItemContainerStyle = (Style)FindResource("FlatItem"), HorizontalContentAlignment = HorizontalAlignment.Stretch
        };
        AutomationProperties.SetName(list, "完整文件列表");
        ScrollViewer.SetHorizontalScrollBarVisibility(list, ScrollBarVisibility.Disabled);
        var content = Cols(-1.5, 16, -1);
        content.Put(Box(list, Paper, 10, 4, true));
        var panel = new ScrollViewer { HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        content.Put(Box(panel, Paper, 10, 15, true), 2);
        root.Put(content, 0, 2);
        var bottom = Cols(-1, 0, 0);
        var range = bottom.Put(T("", 12.5, Sub));
        var previous = bottom.Put(Button("上一页", null), 1);
        var next = bottom.Put(Button("下一页", null).Space(8), 2);
        root.Put(bottom.Space(top: 11), 0, 3);
        CancellationTokenSource? preview = null;
        void StopPreview()
        {
            preview?.Cancel();
            preview?.Dispose();
            preview = null;
        }
        void Detail()
        {
            StopPreview();
            if (list.SelectedItem is not InventoryLine line)
            {
                panel.Content = T("没有匹配的文件", 13, Muted);
                return;
            }
            var row = line.File;
            var evidence = groupInfo[row.Cohort];
            var kind = evidence.Kind;
            var modified = row.Modified == default ? "修改时间未知" : row.Modified.ToLocalTime().ToString("yyyy-MM-dd HH:mm");
            var info = Stack(T(line.Name, 16, Ink, true, true),
                T($"{line.Space}    {modified}", 12.5, Sub).Space(top: 7),
                T(row.Path, 12.5, Sub, wrap: true).Space(top: 6),
                T($"{kind.Subject}    {evidence.Count:N0} 项", 13, Ink, true, true).Space(top: 13));
            if (evidence.Count > 1)
                info.Children.Add(T($"至少 {snapshot.IdleDays:N0} 天未修改    {evidence.Older:N0} 项", 12.5, Sub, wrap: true).Space(top: 5));
            if (row.Version >= 0)
            {
                var versionNote = row.HigherVersion ? "有更高编号" : "未见更高编号";
                var timeNote = row.NewerPreview ? "有修改时间更晚的预览" : "未见修改时间更晚的预览";
                info.Children.Add(T($"版本 {row.Version}    {versionNote}    {timeNote}", 12.5, Sub, wrap: true).Space(top: 5));
            }
            if (row.Alias) info.Children.Add(T("硬链接别名，空间不会重复计入。", 12, Sub, wrap: true).Space(top: 5));
            void Leave() => Window.GetWindow(list)?.Close();
            void Verify(Finding target)
            {
                StopPreview();
                preview = new CancellationTokenSource();
                var view = Stack(Button("返回详情", Detail, "Quiet", "\uE72B").Space(bottom: 8),
                    T(line.Name, 15, Ink, true, true), T(row.Path, 12.5, Sub, wrap: true).Space(0, 5, 0, 9),
                    T(target.Reason, 12.5, Sub, wrap: true).Space(bottom: 12));
                var body = Stack();
                view.Children.Add(body);
                panel.Content = view;
                panel.ScrollToTop();
                _ = LoadPreview(target, keepers.GetValueOrDefault(target.Group), body, preview.Token, Leave);
            }
            var file = candidates.GetValueOrDefault(row.Path) ?? selected.GetValueOrDefault(row.Path)?.File;
            if (file != null && MayPick(file))
                info.Children.Add(DeleteFileButton(file, () => Verify(file), Leave).Space(top: 12));
            else if (file == null && row.CanReview)
                info.Children.Add(Button("核对并删除", () =>
                {
                    try { Verify(snapshot.ManualFile(scan, row)); }
                    catch (Exception ex) { info.Children.Add(T(ex.Message, 12.5, Warning, wrap: true)); }
                }, "Danger", "\uE74D").Space(top: 12));
            if (selected.ContainsKey(row.Path))
                info.Children.Add(Button("从清单移除", () =>
                {
                    selected.Remove(row.Path);
                    RefreshChecks();
                    Detail();
                }).Space(top: 8));
            if (line.Advice != null)
            {
                info.Children.Add(Divider().Space(0, 14, 0, 14));
                info.Children.Add(AdviceDetails(line.Advice));
            }
            if (file != null && file.Category != Category.Other)
            {
                info.Children.Add(T("本地判定    " + Caption(file), 12.5, Sub).Space(top: 15));
                info.Children.Add(Button("查看文件详情", () =>
                {
                    Leave();
                    resultTab = ResultTab.All;
                    query = selectedGroup = "";
                    sizeFilter = sortMode = 0;
                    focusPath = file.Path;
                    Navigate(ViewOf(file.Category), false);
                }, "Solid").Space(top: 10));
            }
            else
            {
                info.Children.Add(T(row.CanReview ? "可手动核对这一份，不会自动推荐或批量选中。" :
                    "未列入本地清理候选，程序本体、受保护内容或用途不明的文件仅供定位。", 12.5, Sub, wrap: true).Space(top: 14));
                info.Children.Add(Button("定位", () => Locate(row.Path)).Space(top: 10));
            }
            panel.Content = info;
            panel.ScrollToTop();
        }

        long offset = 0;
        int request = 0;
        string searchTerm = initialPath;
        IReadOnlyList<InventoryRow> files = [];
        void Refresh()
        {
            totals.Text = $"{snapshot.Files:N0} 个文件    {snapshot.Directories:N0} 个目录    排除 {snapshot.Excluded:N0} 个文件    跳过 {snapshot.Skipped:N0} 处" +
                (review != null ? $"    单项建议 {review.Individual:N0} 项    同类建议 {review.Covered - review.Individual:N0} 项" :
                    analyzing != null ? "    助手正在分析" : "    本地扫描结果");
            int index = list.SelectedIndex;
            list.ItemsSource = files.Select(row => new InventoryLine(row,
                candidates.TryGetValue(row.Path, out var f) && IsKept(f) ? null : review?.For(row))).ToArray();
            list.SelectedIndex = index >= 0 && index < files.Count ? index : files.Count > 0 ? 0 : -1;
            if (list.SelectedItem != null) list.ScrollIntoView(list.SelectedItem);
            Detail();
        }
        async Task ReadPage(long start, bool search = false)
        {
            var id = ++request;
            var cohort = group.SelectedIndex > 0 ? groups[group.SelectedIndex - 1].Id : null;
            string sort = order.SelectedIndex switch { 1 => "largest", 2 => "oldest", _ => "id" };
            if (search) searchTerm = field.Text.Trim();
            string term = searchTerm;
            previous.IsEnabled = next.IsEnabled = false;
            range.Text = "正在读取本地清单…";
            try
            {
                var found = await Task.Run(() => snapshot.Page(cohort, start, pageSize + 1, term, order: sort));
                if (request != id) return;
                offset = start;
                files = found.Take(pageSize).ToArray();
                range.Text = files.Count > 0 ? $"显示第 {offset + 1:N0} 至 {offset + files.Count:N0} 项" : "没有匹配的文件";
                next.IsEnabled = found.Count > pageSize;
                previous.IsEnabled = offset > 0;
                list.SelectedIndex = -1;
                Refresh();
            }
            catch (Exception)
            {
                if (request == id) range.Text = "清单暂时无法读取，请重试。";
            }
        }
        previous.Click += (_, _) => _ = ReadPage(offset - pageSize);
        next.Click += (_, _) => _ = ReadPage(offset + pageSize);
        find.Click += (_, _) => _ = ReadPage(0, true);
        group.SelectionChanged += (_, _) => _ = ReadPage(0, true);
        order.SelectionChanged += (_, _) => _ = ReadPage(0, true);
        reset.Click += (_, _) =>
        {
            field.Clear();
            if (group.SelectedIndex == 0 && order.SelectedIndex == 0) _ = ReadPage(0, true);
            group.SelectedIndex = order.SelectedIndex = 0;
        };
        field.KeyDown += (_, e) => { if (e.Key == Key.Enter) { e.Handled = true; _ = ReadPage(0, true); } };
        list.SelectionChanged += (_, _) => Detail();
        void UpdateHints() { if (preview == null) Refresh(); }
        AdviceChanged += UpdateHints;
        try
        {
            _ = ReadPage(0);
            OpenPanel("全量清单", root, true, minWidth: 760);
        }
        finally { request++; StopPreview(); AdviceChanged -= UpdateHints; }
    }
}
