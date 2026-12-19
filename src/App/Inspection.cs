using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using MingCleanUp.Core;
using MingCleanUp.Services;
using static MingCleanUp.Visuals;

namespace MingCleanUp;

public partial class MainWindow
{
    sealed record Snapshot(FileProof Proof, BitmapSource? Picture, string? Excerpt);

    void Inspect(Finding file, bool open = false)
    {
        CancelPreview();
        if (inspector == null) return;
        previewOpen = open;
        var pane = Stack().Space(19, 15, 19, 15);
        inspector.Content = pane;
        inspector.ScrollToTop();
        void Add(UIElement elem) => pane.Children.Add(elem);
        bool locked = settings.Locked(file), kept = IsKept(file), picked = selected.ContainsKey(file.Path);
        var keeper = keepers.GetValueOrDefault(file.Group);
        var heading = Cols(-1, 0);
        heading.Put(T(file.Category == Category.Software ? "软件详情" : file.IsDirectory ? "工程目录" : "文件详情", 15.5, Ink, true));
        bool canDelete = !file.IsDirectory && !open && MayPick(file);
        if (canDelete)
            heading.Put(DeleteFileButton(file, () => Inspect(file, true)), 1);
        else heading.Put(locked ? Tag(Caption(file), Sub, "#F2F4F7") :
            picked || kept ? Tag(Caption(file)) : Tag(Caption(file), Blue, Sky), 1);
        Add(heading);
        Add(T(Path.GetFileName(file.Path), 16, Ink, true, true).Space(top: 14));
        string modified = file.ModifiedUtc.ToLocalTime().ToString("yyyy-MM-dd HH:mm");
        Add(T(file.Category == Category.Software ? $"本体 {Bytes(file.Size)}    最近修改 {modified}" :
            $"{Bytes(file.Size)}    {modified}", 12, Sub, wrap: true).Space(top: 5));
        var path = T(file.Path, 12.5, Sub, wrap: true).Space(top: 8);
        path.ToolTip = file.Path;
        Add(path);
        var links = new WrapPanel { Margin = new Thickness(-8, 5, 0, 5) };
        links.Children.Add(Button("定位", () => Locate(file.Path), "Quiet", "\uE8B7"));
        if (!file.IsDirectory && !settings.Published.Contains(file.Path, StringComparer.OrdinalIgnoreCase))
            links.Children.Add(Button("始终保留", () => Protect(file.Path, true), "Quiet", "\uE72E"));
        Add(links);
        var protection = !file.IsDirectory && !open && locked ? ProtectionNote(file) : null;
        if (protection != null) Add(T(protection, 12.5, Sub, wrap: true).Space(bottom: 10));
        Add(Divider().Space(0, 2, 0, 13));
        if (file.Category == Category.Software)
        {
            Add(T(file.Reason, 13, Ink, true, true).Space(bottom: 6));
            Add(T(file.Evidence, 12.5, Sub, wrap: true).Space(bottom: 6));
            Add(T(file.IsGame ? "需要卸载时，请使用游戏平台或系统的应用管理。" : "需要卸载时，请使用软件自带的卸载程序或系统的应用管理。",
                12.5, Sub, wrap: true).Space(bottom: 9));
            string prefix = file.Path + Path.DirectorySeparatorChar;
            var caches = ItemsFor(ViewId.Cache).Where(x => x.Path.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)).ToArray();
            if (caches.Length > 0)
            {
                var available = caches.Count(MayPick);
                Add(T(available > 0 ? $"有 {available:N0} 项可以核对后清理，请先退出对应软件。" :
                    "已识别的缓存暂时受保护，可打开查看原因。", 12.5, Sub, wrap: true).Space(bottom: 7));
                Add(Button($"查看缓存与残留    {caches.Length:N0} 项    {Bytes(caches.DistinctBy(x => x.FileId).Sum(x => x.Size))}", () =>
                {
                    query = prefix;
                    selectedGroup = "";
                    sizeFilter = sortMode = 0;
                    focusPath = null;
                    Navigate(ViewId.Cache, false);
                }, "Solid").Space(bottom: 8));
            }
            if (catalog != null)
                Add(Button("查看软件目录内的文件", () => ShowInventory(prefix)).Space(bottom: 8));
        }
        bool explain = !open && page == ViewId.Suggestions;
        if (explain)
        {
            Add(T(file.Label, 13, Ink, true, true));
            if (file.Reason != protection) Add(T(file.Reason, 12.5, Sub, wrap: true).Space(0, 6, 0, 12));
        }
        if (!open && advice.TryGetValue(file.Path, out var suggestion))
        {
            if (file.Category == Category.Software) Add(Divider().Space(0, 5, 0, 12));
            Add(AdviceDetails(suggestion));
            Add(Divider().Space(0, 13, 0, 13));
        }
        if (file.Category == Category.Software) return;
        if (file.IsDirectory && projects.TryGetValue(file.Path, out var members))
        {
            int count = members.Count(x => x.Category == Category.Iteration);
            Add(T($"迭代文件 {count:N0} 项    大文件 {members.Count(x => !x.IsDirectory && x.Category == Category.Large):N0} 项", 13, Ink, true).Space(bottom: 8));
            if (count > 0)
                Add(Button("查看本工程迭代", () => OpenProject(file.Path, ResultTab.Iterations), "Solid").Space(bottom: 8));
            if (members.Any(x => !x.IsDirectory && x.Category == Category.Large))
                Add(Button("查看本工程大文件", () => OpenProject(file.Path, ResultTab.LargeFiles)).Space(bottom: 8));
            Add(T("目录大小包含已扫描的子文件。工程目录仅供定位，不会加入清理清单。", 12.5, Sub, wrap: true));
        }
        if (file.NeedsKeeper && !open)
        {
            bool cross = page is ViewId.Personal or ViewId.Suggestions;
            if (keeper != null)
            {
                Add(T("会留下", 12, Teal, true));
                Add(T(keeper.Path, 12.5, Ink, wrap: true).Space(top: 4, bottom: 10));
            }
            else
            {
                Add(T("本组尚未指定保留件", 13.5, Ink, true));
                Add(T("先找到希望留在原处的版本，把它设为保留件。", 12.5, Sub, wrap: true)
                    .Space(top: 4, bottom: 9));
            }
            if (cross)
            {
                Add(Button("查看同组文件", () =>
                {
                    selectedGroup = file.Group;
                    query = "";
                    sizeFilter = 0;
                    focusPath = file.Path;
                    resultTab = ResultTab.Iterations;
                    Navigate(ViewOf(file.Category), false);
                }).Space(bottom: 9));
            }
            else if (CanKeep(file) && !kept)
                Add(Button(keeper == null ? "将这份设为保留件" : "改为保留这份", () => _ = Keep(file),
                    keeper == null ? "Solid" : "Action", "\uE8EC").Space(bottom: 9));
        }

        if (open)
        {
            var toolbar = new WrapPanel().Space(-8, 0, 0, 8);
            toolbar.Children.Add(Button("返回详情", () =>
            {
                if (page == ViewId.Suggestions) Navigate(page, false);
                else Inspect(file);
            }, "Quiet", "\uE72B"));
            if (CanKeep(file) && !kept && page != ViewId.Personal)
                toolbar.Children.Add(Button(keeper == null ? "设为保留件" : "改为保留这份", () => _ = Keep(file), "Quiet"));
            Add(toolbar);
        }
        var preview = Stack();
        Add(preview);
        if (!file.IsDirectory)
        {
            if (open)
            {
                inspecting = new CancellationTokenSource();
                _ = LoadPreview(file, keeper == file ? null : keeper, preview, inspecting.Token);
            }
            else
            {
                if (picked) Add(Button("从清单移除", () => { selected.Remove(file.Path); RefreshChecks(); }).Space(bottom: 8));
                if (MayPick(file) && !NeedsReview(file) && !picked)
                    Add(Button("加入本次清单", () => Toggle(new ResultLine(this, file)), "Solid", "\uE710").Space(bottom: 8));
                Add(Button(keeper != null && !kept ? "打开原件对照" : "查看原件",
                    () => Inspect(file, true), NeedsReview(file) && MayPick(file) && !picked ? "Solid" : "Action",
                    "\uE890").Space(bottom: 8));
            }
        }
        if (!explain || file.Evidence.Length > 0 || file.Project.Length > 0 || file.Inputs.Count > 0 || file.Digest.Length > 0)
            Add(Divider().Space(0, 8, 0, 13));
        if (!explain)
        {
            Add(T(file.Label, 13, Ink, true, true));
            if (file.Reason != protection) Add(T(file.Reason, 12.5, Sub, wrap: true).Space(top: 6));
        }
        if (file.Evidence.Length > 0) Add(T(file.Evidence, 12.5, Sub, wrap: true).Space(top: 6));
        if (!file.IsDirectory && file.Project.Length > 0)
            Add(T("所属工程    " + file.Project, 12, Sub, wrap: true).Space(top: 11));
        if (file.Inputs.Count > 0)
            Add(T("重建输入\n" + string.Join("\n", file.Inputs), 12, Sub, wrap: true).Space(top: 11));
        if (file.Digest.Length > 0) Add(T("SHA-256    " + file.Digest, 11.5, Muted, wrap: true).Space(top: 11));
        if (file.Category == Category.Iteration && groups.TryGetValue(file.Group, out var group))
        {
            var safe = group.Where(f => IsKept(f) || settings.Locked(f)).ToList();
            if (safe.Count > 0)
            {
                Add(Divider().Space(0, 15, 0, 12));
                Add(T($"本组保留    {safe.Count} 项", 13, Ink, true));
                foreach (var other in safe.Take(4))
                    Add(T(Path.GetRelativePath(file.Project, other.Path), 12, Sub, wrap: true).Space(top: 6));
                if (safe.Count > 4) Add(Button("查看全部保留路径", () => ShowPaths(safe), "Quiet"));
            }
        }
    }

    void ShowPaths(IEnumerable<Finding> files) => OpenPanel("保留的文件",
        new TextBox { IsReadOnly = true, Text = string.Join("\r\n\r\n", files.Select(x => x.Path)),
            TextWrapping = TextWrapping.Wrap, BorderThickness = new Thickness(0),
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto });

    static Snapshot ReadSnapshot(Finding item, CancellationToken token)
    {
        using var stream = DiskGuard.OpenRead(item.Path);
        var proof = FileProof.Read(item.Path, token);
        if (proof.Stamp.FileId != item.FileId || proof.Stamp.Size != item.Size ||
            proof.Stamp.ModifiedUtc != item.ModifiedUtc ||
            (item.Digest.Length > 0 && !item.Digest.Equals(proof.Digest, StringComparison.OrdinalIgnoreCase)))
            throw new IOException("文件自扫描后已发生变化，请重新扫描。");
        string ext = Path.GetExtension(item.Path).ToLowerInvariant();
        token.ThrowIfCancellationRequested();
        if (ext is ".txt" or ".log" or ".csv" or ".md" or ".json" or ".py" or ".cs" or ".js")
        {
            using var reader = new StreamReader(stream, Encoding.UTF8, true, 4096, true);
            char[] text = new char[3000];
            int count = reader.ReadBlock(text);
            return new Snapshot(proof, null, new string(text, 0, count));
        }
        if (item.Size <= 32 * 1024 * 1024 && ext is ".png" or ".jpg" or ".jpeg" or ".gif" or ".bmp")
        {
            try
            {
                var decoder = BitmapDecoder.Create(stream, BitmapCreateOptions.DelayCreation |
                    BitmapCreateOptions.IgnoreColorProfile, BitmapCacheOption.None);
                var frame = decoder.Frames[0];
                int w = frame.PixelWidth, h = frame.PixelHeight;
                if (w > 0 && h > 0 && w <= 20000 && h <= 20000 && (long)w * h <= 48_000_000)
                {
                    stream.Position = 0;
                    var image = new BitmapImage();
                    image.BeginInit();
                    image.StreamSource = stream;
                    image.CacheOption = BitmapCacheOption.OnLoad;
                    image.CreateOptions = BitmapCreateOptions.IgnoreColorProfile;
                    if (w >= h) image.DecodePixelWidth = Math.Min(1600, w);
                    else image.DecodePixelHeight = Math.Min(1600, h);
                    image.EndInit();
                    image.Freeze();
                    return new Snapshot(proof, image, null);
                }
            }
            catch (Exception e) when (e is IOException or NotSupportedException or ArgumentException or InvalidOperationException)
            { }
        }
        return new Snapshot(proof, null, null);
    }

    UIElement PreviewTile(Snapshot snap, string label, Action enlarge)
    {
        var parent = Path.GetFileName(Path.GetDirectoryName(snap.Proof.Path));
        var group = Stack(T(label + "    " + parent, 12, Sub, true).Space(bottom: 5));
        if (snap.Picture != null)
        {
            var image = new Image { Source = snap.Picture, Height = 115, Stretch = Stretch.Uniform };
            RenderOptions.SetBitmapScalingMode(image, BitmapScalingMode.HighQuality);
            var zoom = Button("放大查看", enlarge, "Quiet");
            zoom.Content = image;
            zoom.ToolTip = "点击放大";
            zoom.Padding = new Thickness(4);
            zoom.Background = Brush("#F7F8FA");
            zoom.HorizontalContentAlignment = HorizontalAlignment.Stretch;
            group.Children.Add(zoom);
        }
        else if (snap.Excerpt != null)
            group.Children.Add(new TextBox { Text = snap.Excerpt, IsReadOnly = true, TextWrapping = TextWrapping.Wrap,
                FontSize = 12, Padding = new Thickness(7), MaxHeight = 150, VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                BorderBrush = Brush(Edge) });
        else group.Children.Add(T("此格式或大小不支持内嵌预览，请定位后用本机应用核对。", 12, Sub, wrap: true));
        group.ToolTip = snap.Proof.Path;
        return group;
    }

    void Enlarge(Snapshot current, Snapshot? reference)
    {
        var sheet = reference == null ? Cols(-1) : Cols(-1, 18, -1);
        UIElement PanelFor(Snapshot snapshot, string heading)
        {
            var panel = Rows(0, 0, -1);
            var path = snapshot.Proof.Path;
            panel.Put(T(heading + "    " + Path.GetFileName(Path.GetDirectoryName(path)), 15, Ink, true));
            panel.Put(T(path, 12, Sub, wrap: true).Space(top: 5, bottom: 12), 0, 1);
            if (snapshot.Picture != null)
            {
                var image = new Image { Source = snapshot.Picture, Stretch = Stretch.Uniform };
                RenderOptions.SetBitmapScalingMode(image, BitmapScalingMode.HighQuality);
                panel.Put(Box(image, "#F7F8FA", 10, 8), 0, 2);
            }
            else panel.Put(T("请在原位置核对这份文件。", 13, Sub), 0, 2);
            return panel;
        }
        sheet.Put(PanelFor(current, "当前文件"));
        if (reference != null) sheet.Put(PanelFor(reference, "保留件"), 2);
        OpenPanel(reference == null ? "查看图片" : "对照预览", sheet, true);
    }

    string ProtectionNote(Finding file)
    {
        if (settings.Published.Contains(file.Path, StringComparer.OrdinalIgnoreCase))
            return "已设为始终保留。可以在保护清单中解除保护后重新扫描。";
        if (AgentPlan.PrivateLocation(file)) return "文件所在位置受到保护，无法加入清理清单。";
        if (file.Category == Category.Iteration && !file.IsPreview) return "源文件、发布件及用途未核实的工程文件受到保护。";
        if (file.Reason.Contains("核对未完成") || file.Reason.Contains("附加数据流") || file.Reason.Contains("多个硬链接") ||
            file.Reason.Contains("属性") || file.Reason.Contains("扫描期间")) return file.Reason;
        if (file.Label == "重建输入") return "这份文件是其他预览的重建依据，需要保留。";
        if (file.Category == Category.Duplicate && file.Project != "") return "工程可能依赖这条路径，不能只凭内容相同删除文件。";
        return "此文件受保护，不能清理。请查看下方判定依据。";
    }

    Button DeleteFileButton(Finding file, Action verify, Action? leave = null)
    {
        var needsCheck = NeedsReview(file) && !selected.ContainsKey(file.Path);
        var button = Button(needsCheck ? "核对并删除" : "删除此文件", () =>
        {
            if (op != null || !MayPick(file)) return;
            if (!selected.TryGetValue(file.Path, out var pick))
            {
                if (NeedsReview(file)) { verify(); return; }
                pick = new Pick(file, keepers.GetValueOrDefault(file.Group), null, keeperProofs.GetValueOrDefault(file.Group));
            }
            leave?.Invoke();
            _ = ReviewSelected(pick);
        }, "Danger", "\uE74D");
        button.ToolTip = "仅复核这一份。可移入隔离区，或取消勾选并再次确认永久删除。";
        return button;
    }

    async Task LoadPreview(Finding file, Finding? keeper, StackPanel preview, CancellationToken token, Action? leave = null)
    {
        preview.Children.Add(T("正在核验原件…", 13, Sub));
        try
        {
            var snap = await Task.Run(() => ReadSnapshot(file, token), token);
            var reference = keeper == null ? null : await Task.Run(() => ReadSnapshot(keeper, token), token);
            token.ThrowIfCancellationRequested();
            if (reference != null && reference.Proof != keeperProofs.GetValueOrDefault(file.Group))
                throw new IOException("保留件在指定后发生变化，请重新扫描。");
            preview.Children.Clear();
            var pair = reference == null ? Cols(-1) : Cols(-1, 10, -1);
            void Zoom() => Enlarge(snap, reference);
            pair.Put(PreviewTile(snap, "当前原件", Zoom));
            if (reference != null) pair.Put(PreviewTile(reference, "保留件", Zoom), 2);
            preview.Children.Add(pair.Space(0, 5, 0, 12));
            if (reference != null)
            {
                pair.ToolTip = $"当前文件    {snap.Proof.Path}\n保留件    {reference.Proof.Path}";
                string comparison = snap.Proof.Digest == reference.Proof.Digest ? "内容完全一致" : "内容有差异";
                var result = Cols(-1, 0);
                result.Put(T(comparison, 12.5, Sub, true));
                if (snap.Picture != null || reference.Picture != null) result.Put(Button("放大对照", Zoom, "Quiet", "\uE8A3"), 1);
                preview.Children.Add(result.Space(bottom: 7));
            }
            if (snap.Proof.Stamp.ProtectedAttributes != 0)
                preview.Children.Add(T("文件带有只读、隐藏或其他保护属性，不能清理。", 12.5, Warning, wrap: true));
            else if (MayPick(file) && !selected.ContainsKey(file.Path))
            {
                string title = file.IsPersonal && file.Category != Category.Other ? "已核对，加入个人清单" :
                    NeedsReview(file) && file.IsPreview ? "确认为预览稿，加入清单" :
                    NeedsReview(file) ? "已核对，加入清单" : "加入本次清单";
                if (snap.Picture == null && snap.Excerpt == null)
                    preview.Children.Add(Button("定位原件", () => Locate(file.Path)).Space(bottom: 7));
                void Submit(bool single)
                {
                    if (op != null || token.IsCancellationRequested || !MayPick(file) || keeper != keepers.GetValueOrDefault(file.Group)) return;
                    var pick = new Pick(file, keeper, snap.Proof, reference?.Proof);
                    leave?.Invoke();
                    if (single) { _ = ReviewSelected(pick); return; }
                    selected[file.Path] = pick;
                    RefreshChecks();
                    Notice("已加入本次清单");
                }
                preview.Children.Add(Button("已核对，删除此文件", () => Submit(true), "Danger", "\uE74D").Space(bottom: 8));
                preview.Children.Add(Button(title, () => Submit(false), "Solid").Space(bottom: 8));
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            if (token.IsCancellationRequested) return;
            preview.Children.Clear();
            preview.Children.Add(T($"无法预览。{ex.Message}", 12.5, Warning, wrap: true));
        }
    }
}
