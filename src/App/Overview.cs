using MingCleanUp.Core;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using static MingCleanUp.Visuals;

namespace MingCleanUp;

public partial class MainWindow
{
    static string Detail(ViewId view) => view switch
    {
        ViewId.Projects => "对照迭代文件，查看工程目录和大文件",
        ViewId.Software => "查看应用和游戏本体占用，缓存另计",
        ViewId.Personal => "按最后修改时间找出待整理的个人文件",
        ViewId.Duplicates => "完整核验文件内容，指定保留副本",
        ViewId.Cache => "检查应用缓存、开发中间文件和旧日志",
        _ => throw new ArgumentOutOfRangeException(nameof(view))
    };

    void Overview()
    {
        Synopsis.Text = report == null ? "选择磁盘或文件夹，查看空间占用和可审查的文件。" :
            $"{finished:HH:mm} 扫描完成    {statusLine}";
        var content = Stack();
        var drive = new DriveInfo(Path.GetPathRoot(settings.Root)!);
        long total = 0, free = 0;
        try { total = drive.TotalSize; free = drive.AvailableFreeSpace; }
        catch (IOException) { }
        var usedPercent = total == 0 ? 0 : Math.Clamp(1.0 - (double)free / total, 0, 1);
        var card = Cols(185, -1, 200);
        card.Height = 181;
        var graphic = new Grid { Width = 128, Height = 128 };
        graphic.Children.Add(new StorageRing { Progress = usedPercent });
        var percent = Num(total == 0 ? "—" : $"{usedPercent:P0}".Replace(" ", ""), 26, Ink);
        percent.HorizontalAlignment = HorizontalAlignment.Center;
        var diskText = T("已使用", 11.5, Muted);
        diskText.HorizontalAlignment = HorizontalAlignment.Center;
        var center = Stack(percent, diskText);
        center.VerticalAlignment = VerticalAlignment.Center;
        graphic.Children.Add(center);
        card.Put(graphic);
        var disk = Stack();
        disk.VerticalAlignment = VerticalAlignment.Center;
        var label = H(Symbol("\uEDA2", 17, Blue), T($"本地磁盘  {drive.Name[..2]}", 15, Sub, true).Space(9));
        if (usedPercent > .9)
            label.Children.Add(Tag("空间偏低", "#924A29", "#FCE7D8").Space(14));
        disk.Children.Add(label);
        var available = Num(total == 0 ? "—" : Bytes(free), 36, Ink);
        disk.Children.Add(H(available, T("可用", 14, Muted).Space(10, 11)).Space(top: 5));
        disk.Children.Add(T(total == 0 ? "无法读取容量" : $"已用 {Bytes(total - free)}    共 {Bytes(total)}",
            13, Sub).Space(top: 8));
        card.Put(disk, 1);
        var art = new Grid { ClipToBounds = true };
        art.Children.Add(new PaperLines());
        var character = Mascot(156);
        character.VerticalAlignment = VerticalAlignment.Bottom;
        character.Margin = new Thickness(-7, 0, 10, -5);
        art.Children.Add(character);
        card.Put(art, 2);
        var panel = Box(card, Paper, 16, line: true);
        content.Children.Add(panel);
        if (report != null) content.Children.Add(SuggestionSummary());

        var columns = Cols(-1.22, 18, -1);
        columns.Margin = new Thickness(0, 20, 0, 0);
        var categories = Stack();
        var heading = Cols(-1, 0);
        heading.Put(T(report == null ? "检查项目" : "分类结果", 16, Ink, true));
        if (report != null)
            heading.Put(Button($"{report.Skipped:N0} 处跳过", ShowGaps, "Quiet"), 1);
        else heading.Put(Tag("只读扫描"), 1);
        categories.Children.Add(heading.Space(18, 16, 17, 9));
        foreach (var kind in Categories)
        {
            var line = Cols(46, -1, 0, 20);
            line.Height = 55;
            line.Put(Tile(CategoryOf(kind)));
            var list = ItemsFor(kind).ToList();
            string description = Detail(kind);
            if (report != null)
                description = kind == ViewId.Duplicates && !scannedDeep ? "尚未启用内容查重" :
                    list.Count > 0 ? $"{list.Count:N0} 项    {list.Count(x => settings.Locked(x)):N0} 项只读" : "暂无符合条件的文件";
            if (kind == ViewId.Projects && list.Count > 0)
                description = $"{list.Count(x => x.Category == Category.Iteration):N0} 项迭代    {list.Count(x => x.IsDirectory):N0} 个工程目录    {list.Count(x => x.Category == Category.Large && !x.IsDirectory):N0} 个大文件";
            if (kind == ViewId.Software && report != null)
                description = list.Count == 0 ? "未识别到应用或游戏目录" :
                    $"{list.Count(x => !x.IsGame):N0} 个应用    {list.Count(x => x.IsGame):N0} 个游戏    缓存另计";
            var words = Stack(T(NavLabel(kind).Title, 14, Ink, true), T(description, 12, Muted).Space(top: 4));
            words.ToolTip = description;
            words.VerticalAlignment = VerticalAlignment.Center;
            line.Put(words, 1);
            if (report != null && list.Count > 0)
            {
                var amount = kind switch
                {
                    ViewId.Projects => ProjectBytes(list),
                    ViewId.Software => list.Sum(x => x.Size),
                    _ => list.DistinctBy(x => x.FileId).Sum(x => x.Size)
                };
                line.Put(Num(amount == 0 ? "查看" : Bytes(amount), 13.5, Sub).Space(8, 0, 6), 2);
            }
            line.Put(Symbol("\uE76C", 11, Muted), 3);
            var button = Button(NavLabel(kind).Title, () => Navigate(kind), "Quiet");
            button.Content = line;
            button.Padding = new Thickness(10, 0, 7, 0);
            button.HorizontalContentAlignment = HorizontalAlignment.Stretch;
            categories.Children.Add(button.Space(8, 0, 8));
        }
        columns.Put(Box(categories.Space(bottom: 10), Paper, 14, line: true));
        var side = report == null ? ScanSetup() : FolderSummary();
        columns.Put(Box(side, Paper, 14, 18, true), 2);
        content.Children.Add(columns);

        var foot = report == null ? AnalysisHint :
            $"统计为可访问文件的逻辑大小。硬链接已合并 {report.HardLinkAliases:N0} 个，分类大小不代表可释放空间。";
        var footer = Cols(22, -1, 0);
        footer.Put(Symbol("\uE72E", 13, Muted));
        footer.Put(T(foot, 12, Muted, wrap: true).Space(5), 1);
        if (report != null) footer.Put(Button("扫描详情", ShowGaps, "Quiet"), 2);
        content.Children.Add(footer.Space(0, 14, 0, 3));
        Body.Children.Add(Scroll(content));
        if (report != null && report.FindingsOmitted > 0)
            Synopsis.Text += "    结果已截取";
    }

    StackPanel ScanSetup()
    {
        var stack = Stack(T("本次扫描", 16, Ink, true).Space(bottom: 18));
        stack.Children.Add(T("扫描范围", 12, Muted));
        var folder = Cols(-1, 0);
        folder.Put(T(settings.Root, 13, Ink, true, true));
        folder.Put(Button("更改", PickRoot, "Quiet"), 1);
        stack.Children.Add(folder.Space(top: 2, bottom: 10));
        stack.Children.Add(Divider().Space(bottom: 16));
        var days = Cols(-1, 0);
        days.Put(T("闲置资料", 13.5, Ink, true));
        days.Put(T($"{settings.IdleDays} 天未修改", 13, Sub), 1);
        stack.Children.Add(days.Space(bottom: 14));
        var large = Cols(-1, 0);
        large.Put(T("大文件起点", 13.5, Ink, true));
        large.Put(Num(Bytes(settings.LargeMiB * 1048576L), 14, Sub), 1);
        stack.Children.Add(large.Space(bottom: 17));
        stack.Children.Add(Divider().Space(bottom: 17));
        var deep = new CheckBox
        {
            Content = "核验重复内容", FontSize = 13.5, FontWeight = FontWeights.SemiBold,
            Foreground = Brush(Ink), IsChecked = settings.Deep, VerticalContentAlignment = VerticalAlignment.Center,
            Cursor = System.Windows.Input.Cursors.Hand
        };
        deep.Click += (_, _) => { settings.Deep = deep.IsChecked == true; SaveOptions(); };
        stack.Children.Add(deep);
        stack.Children.Add(T("在本机核对文件内容和生成记录，耗时较长。", 12.5, Sub, wrap: true).Space(0, 8, 0, 20));
        stack.Children.Add(Button("调整扫描设置", () => Navigate(ViewId.Settings), "Action", "\uE713"));
        return stack;
    }

    UIElement FolderSummary()
    {
        var grid = Rows(0, -1, 0);
        var title = Cols(-1, 0);
        title.Put(T("目录占用", 16, Ink, true));
        title.Put(Button("查看目录", ShowFolders, "Quiet"), 1);
        grid.Put(title);
        var folders = TopFolders();
        var list = Stack();
        if (folders.Length == 0) list.Children.Add(T("当前范围内没有可统计的子目录。", 13, Sub, wrap: true));
        foreach (var f in folders.Take(5))
        {
            list.Children.Add(FolderBar(f, folders[0].Bytes, true));
        }
        grid.Put(list.Space(top: 10), 0, 1);
        grid.Put(T(changes.Count > 0 ? "变化量对比上次同范围的扫描。" : "再次扫描相同范围后可比较变化。", 12, Sub, wrap: true).Space(top: 11), 0, 2);
        return grid;
    }

    FolderTotal[] TopFolders() => report!.Folders
        .Where(f => string.Equals(Path.GetDirectoryName(f.Path), report.Root, StringComparison.OrdinalIgnoreCase))
        .OrderByDescending(x => x.Bytes).ToArray();

    UIElement FolderBar(FolderTotal folder, long max, bool shortName)
    {
        var row = Cols(-1, 0, 0);
        var name = T(shortName ? Path.GetFileName(folder.Path) : folder.Path, 12.5, Ink, true);
        name.ToolTip = folder.Path;
        row.Put(name);
        if (changes.TryGetValue(folder.Path, out var change) && change != 0)
            row.Put(Num(Bytes(change, true), 11.5, change > 0 ? Warning : Teal, false).Space(6, 0, 10), 1);
        row.Put(Num(Bytes(folder.Bytes), 13, Sub).Space(5), 2);
        var track = new ProgressBar
        {
            Minimum = 0, Maximum = Math.Max(max, 1), Value = folder.Bytes, Height = 5,
            Background = Brush("#EFF2F8"), Foreground = Brush("#83A8F6"), BorderThickness = new Thickness(0)
        };
        var content = Stack(row, track.Space(top: 8));
        var btn = Button(folder.Path, () => Locate(folder.Path), "Quiet");
        btn.ToolTip = $"打开位置    {folder.Files:N0} 个文件";
        btn.HorizontalContentAlignment = HorizontalAlignment.Stretch;
        btn.Padding = new Thickness(0, 8, 0, 12);
        btn.Content = content;
        return btn;
    }

    void ShowFolders()
    {
        var folders = report!.Folders.OrderByDescending(f => f.Bytes).ToArray();
        var box = new TextBox { Padding = new Thickness(9), Margin = new Thickness(0, 6, 0, 8) };
        var list = Stack();
        var count = T("", 12, Muted);
        void Filter()
        {
            list.Children.Clear();
            var found = folders.Where(f => f.Path.Contains(box.Text, StringComparison.OrdinalIgnoreCase)).ToArray();
            count.Text = $"范围内前两级目录    匹配 {found.Length:N0} 个，最多显示前 100 个";
            foreach (var f in found.Take(100))
            {
                var row = Cols(-1, 0);
                row.Put(FolderBar(f, found[0].Bytes, false));
                var choose = Button("选为范围", () =>
                {
                    Window.GetWindow(box)?.Close();
                    ChangeScope(f.Path);
                }, "Quiet");
                choose.IsEnabled = !f.Path.Equals(report.Root, StringComparison.OrdinalIgnoreCase);
                row.Put(choose.Space(12), 1);
                list.Children.Add(row);
            }
        }
        box.TextChanged += (_, _) => Filter();
        Filter();
        var grid = Rows(0, 0, 0, -1);
        grid.Put(T("搜索目录，点击路径定位或选为下次扫描范围", 13, Sub));
        grid.Put(box, 0, 1);
        grid.Put(count, 0, 2);
        grid.Put(Scroll(list).Space(top: 10), 0, 3);
        OpenPanel("目录占用与变化", grid);
    }

    void ShowGaps()
    {
        var r = report!;
        var text = new List<string>
        {
            $"已盘点 {r.Files:N0} 个独立文件，{r.FoldersScanned:N0} 个目录。",
            $"范围    {r.Root}",
            $"扫描耗时    {elapsed:0.#} 秒",
            $"未覆盖 {r.Skipped:N0} 处，合并 {r.HardLinkAliases:N0} 个硬链接。",
            $"未列出的候选 {r.FindingsOmitted:N0} 条，目录 {r.FolderTotalsOmitted:N0} 条，查重输入 {r.DuplicateInputsOmitted:N0} 条。",
            "扫描不穿越联接点，不主动下载云端占位文件。大范围可改选具体目录复查。", ""
        };
        text.AddRange(r.Warnings);
        text.AddRange(r.Gaps.Select(g => $"{g.Reason}\n{g.Path}\n"));

        OpenPanel("扫描详情", new TextBox { Text = string.Join("\n", text), IsReadOnly = true,
            TextWrapping = TextWrapping.Wrap, BorderThickness = new Thickness(0), VerticalScrollBarVisibility = ScrollBarVisibility.Auto });
    }

    internal void OpenPanel(string title, UIElement content, bool wide = false, double minWidth = 480, double height = 590)
    {
        var dlg = new Window
        {
            Owner = this, Title = title, Icon = Icon, Background = Brush(Paper),
            FontFamily = FontFamily, FontSize = 13, ShowInTaskbar = false, WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Width = Math.Min(wide ? 1440 : 720, ActualWidth - 40), Height = Math.Min(wide ? 960 : height, ActualHeight - 40), MinWidth = minWidth, MinHeight = 350
        };
        var body = Rows(0, -1, 0);
        body.Put(T(title, 20, Ink, true).Space(bottom: 15));
        body.Put(content, 0, 1);
        var close = Button("关闭", dlg.Close);
        close.IsCancel = true;
        close.HorizontalAlignment = HorizontalAlignment.Right;
        body.Put(close.Space(top: 15), 0, 2);
        dlg.Content = body.Space(20, 20, 20, 18);
        dlg.ShowDialog();
    }
}

internal sealed class StorageRing : FrameworkElement
{
    public double Progress { get; init; }
    protected override void OnRender(DrawingContext dc)
    {
        var center = new Point(64,64);
        dc.DrawEllipse(null, new Pen(Brush("#EDF1F5"), 11), center, 56, 56);
        var end = Math.Clamp(Progress, 0, .99999) * Math.PI * 2;
        if (end <= 0) return;
        var geo = new StreamGeometry();
        using (var g = geo.Open())
        {
            g.BeginFigure(new Point(64,8), false, false);
            g.ArcTo(new Point(64 + 56 * Math.Sin(end), 64 - 56 * Math.Cos(end)),
                new Size(56,56), 0, Progress > .5, SweepDirection.Clockwise, true, true);
        }
        dc.DrawGeometry(null, new Pen(Brush(Green), 10) { StartLineCap=PenLineCap.Round, EndLineCap=PenLineCap.Round }, geo);
    }
}

internal sealed class PaperLines : FrameworkElement
{
    protected override void OnRender(DrawingContext dc)
    {
        dc.DrawEllipse(null, new Pen(Brush("#F2EDE6"), 1.2), new Point(104,107), 74,74);
        dc.DrawEllipse(null, new Pen(Brush("#DEE7F5"), 1.2), new Point(100,107), 92,92);
        var pen = new Pen(Brush("#ADC4EB"), 1.8) { StartLineCap=PenLineCap.Round, EndLineCap=PenLineCap.Round };
        foreach (var point in new[]{new Point(17,49),new Point(172,85),new Point(31,118)})
        {
            dc.DrawLine(pen,new Point(point.X,point.Y-5),new Point(point.X,point.Y+5));
            dc.DrawLine(pen,new Point(point.X-4,point.Y),new Point(point.X+4,point.Y));
        }
    }
}
