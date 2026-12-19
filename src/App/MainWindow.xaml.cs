using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using Microsoft.Win32;
using MingCleanUp.Core;
using MingCleanUp.Services;
using static MingCleanUp.Visuals;

namespace MingCleanUp;

public partial class MainWindow : Window
{
    readonly LocalStore store;
    readonly Workspace settings;
    readonly Dictionary<string, Pick> selected = new(StringComparer.OrdinalIgnoreCase);
    readonly Dictionary<string, FileProof> keeperProofs = new(StringComparer.Ordinal);
    readonly Dictionary<string, Finding> keepers = new(StringComparer.Ordinal);
    readonly DispatcherTimer toastTimer = new() { Interval = TimeSpan.FromSeconds(4) };
    readonly Dictionary<ViewId, Button> nav = [];
    readonly Dictionary<ViewId, TextBlock> badges = [];
    Dictionary<string, long> changes = new(StringComparer.OrdinalIgnoreCase);
    ScanReport? report;
    ViewId page;
    Button scanButton = null!;
    TextBox? search;
    Button? scopeButton;
    CancellationTokenSource? op;
    bool modifying;
    bool scannedDeep;
    bool compact;
    bool navigating;
    string query = "", selectedGroup = "";
    DateTime finished;
    double elapsed;
    string statusLine = "";
    static readonly ViewId[] Categories = [ViewId.Projects, ViewId.Software, ViewId.Personal, ViewId.Duplicates, ViewId.Cache];

    internal MainWindow(LocalStore store, Func<IEnumerable<string>, IEnumerable<PreviewManifest>, VaultService>? serviceFactory = null,
        Func<AgentBinding, IAnalysisProvider>? analysisFactory = null)
    {
        this.store = store;
        createAnalysis = analysisFactory ?? (choice => choice.Create());
        settings = Workspace.Load(store);
        binding = AgentBinding.Load(store, settings.CodexModel);
        createService = serviceFactory ?? ((blocked, approved) => new VaultService(store, blocked, approved));
        InitializeComponent();
        Width = Math.Min(Width, SystemParameters.WorkArea.Width);
        Height = Math.Min(Height, SystemParameters.WorkArea.Height);
        MinWidth = Math.Min(MinWidth, Width);
        MinHeight = Math.Min(MinHeight, Height);
        toastTimer.Tick += (_, _) => { toastTimer.Stop(); Toast.Visibility = Visibility.Collapsed; };
        StateChanged += (_, _) =>
        {
            Frame.Margin = WindowState == WindowState.Maximized ? new Thickness(7) : new Thickness(0);
            MaxButton.Content = WindowState == WindowState.Maximized ? "\uE923" : "\uE922";
        };
        SizeChanged += (_, _) =>
        {
            bool narrow = ActualWidth < 1110;
            if (compact == narrow) return;
            compact = narrow;
            SideWidth.Width = new GridLength(compact ? 78 : 204);
            Brand.Visibility = compact ? Visibility.Collapsed : Visibility.Visible;
            PopulateMenu();
            UpdateBadges();
        };
        PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape && op != null && !modifying) { op.Cancel(); e.Handled = true; }
            if (e.Key == Key.F5 && op == null) { _ = Scan(); e.Handled = true; }
            if (e.Key == Key.F && Keyboard.Modifiers == ModifierKeys.Control && search != null)
            {
                search.Focus(); search.SelectAll(); e.Handled = true;
            }
        };
        Closing += OnClosing;
        Loaded += (_, _) =>
        {
            try { if (Vault().Records().Any(x => x.Pending)) _ = Reconcile(false); }
            catch (Exception error) { Error(error); }
        };
        Closed += (_, _) => { ClearAnalysis(true); CancelPreview(); toastTimer.Stop(); store.Dispose(); };
        PopulateMenu();
        Navigate(ViewId.Home);
    }

    void Minimize(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;
    void Maximize(object sender, RoutedEventArgs e) => WindowState = WindowState == WindowState.Maximized
        ? WindowState.Normal : WindowState.Maximized;
    void CloseApp(object sender, RoutedEventArgs e) => Close();

    void OnClosing(object? sender, CancelEventArgs e)
    {
        if (op != null)
        {
            e.Cancel = true;
            if (modifying) Notice("正在写入本批记录，结束后可关闭");
            else { op.Cancel(); Notice("正在停止任务，完成后可关闭"); }
        }
        else if (pendingReviews.Count > 0)
        {
            e.Cancel = true;
            if (!closingAnalysis) _ = StopBeforeExit();
        }
    }

    void Notice(string text)
    {
        ToastText.Text = text;
        Toast.Visibility = Visibility.Visible;
        toastTimer.Stop();
        toastTimer.Start();
    }
    void Error(Exception ex)
    {
        MessageBox.Show(this, ex.Message + (ex.InnerException is not null ? "\n" + ex.InnerException.Message : ""),
            "MingCleanUp", MessageBoxButton.OK, MessageBoxImage.Warning);
    }
    bool Ask(string title, string message) => MessageBox.Show(this, message, title,
        MessageBoxButton.OKCancel, MessageBoxImage.Question, MessageBoxResult.Cancel) == MessageBoxResult.OK;

    static Category CategoryOf(ViewId view) => view switch
    {
        ViewId.Projects => Category.Iteration,
        ViewId.Software => Category.Software,
        ViewId.Personal => Category.Personal,
        ViewId.Duplicates => Category.Duplicate,
        ViewId.Cache or ViewId.Suggestions => Category.Cache,
        _ => throw new ArgumentOutOfRangeException(nameof(view))
    };

    static ViewId ViewOf(Category category) => category switch
    {
        Category.Iteration or Category.Large => ViewId.Projects,
        Category.Software => ViewId.Software,
        Category.Personal => ViewId.Personal,
        Category.Duplicate => ViewId.Duplicates,
        Category.Cache or Category.Residue => ViewId.Cache,
        _ => throw new ArgumentOutOfRangeException(nameof(category))
    };

    static bool IsCategory(ViewId view) => view == ViewId.Suggestions || Categories.Contains(view);

    IEnumerable<Finding> ItemsFor(ViewId view) => view == ViewId.Suggestions ? suggestions.Keys : report?.Items.Where(x =>
        ViewOf(x.Category) == view || view == ViewId.Personal && x.IsPersonal && x.Eligibility == Eligibility.Manual) ?? [];

    static (string Title, string Icon) NavLabel(ViewId view) => view switch
    {
        ViewId.Home => ("空间概览", "\uE80F"),
        ViewId.Suggestions => ("清理建议", "\uE945"),
        ViewId.Settings => ("扫描设置", "\uE713"),
        ViewId.Protected => ("保护清单", "\uEA18"),
        ViewId.Vault => ("隔离区", "\uE7B8"),
        _ => (Info(CategoryOf(view)).name, Info(CategoryOf(view)).glyph)
    };

    void PopulateMenu()
    {
        Menu.Children.Clear();
        LowerMenu.Children.Clear();
        nav.Clear();
        badges.Clear();
        void Add(ViewId view, bool bottom = false)
        {
            var (title, glyph) = NavLabel(view);
            var btn = Button(title, () => Navigate(view), "Nav");
            var bar = Cols(21, -1, 0);
            bar.Put(Symbol(glyph, 17));
            if (!compact)
            {
                bar.Put(new TextBlock { Text = title, VerticalAlignment = VerticalAlignment.Center,
                    TextTrimming = TextTrimming.CharacterEllipsis }.Space(11), 1);
                if (IsCategory(view))
                    badges[view] = bar.Put(Num("", 11.5, Sub, false), 2);
            }
            else
            {
                btn.ToolTip = title;
                btn.Padding = new Thickness(5, 0, 5, 0);
                btn.Height = 36;
                btn.Margin = new Thickness(0, 1, 0, 1);
            }
            btn.Content = bar;
            nav.Add(view, btn);
            (bottom ? LowerMenu : Menu).Children.Add(btn);
        }
        void Section(string title)
        {
            if (!compact) Menu.Children.Add(T(title, 11.5, Muted, true).Space(13, 21, 0, 7));
            else Menu.Children.Add(Divider().Space(6, 10, 6, 10));
        }
        Add(ViewId.Home);
        Add(ViewId.Suggestions);
        Section("分析结果");
        foreach (var id in Categories) Add(id);
        Section("文件管理");
        Add(ViewId.Vault);
        Add(ViewId.Protected);
        LowerMenu.Children.Add(Divider().Space(4, 3, 4, 8));
        Add(ViewId.Settings, true);
    }

    void UpdateBadges()
    {
        foreach (var (view, btn) in nav)
        {
            btn.Background = Brush(view == page ? "#F0F5FF" : "#00000000");
            btn.Foreground = Brush(view == page ? "#285ECD" : "#414A59");
            btn.FontWeight = view == page ? FontWeights.SemiBold : FontWeights.Normal;
            if (badges.TryGetValue(view, out var badge))
                badge.Text = report == null ? "" : (view == ViewId.Suggestions ? recommendedCount : ItemsFor(view).Count()).ToString("N0");
        }
    }

    void Navigate(ViewId next, bool reset = true)
    {
        if (op != null || navigating) return;
        navigating = true;
        try
        {
            if (reset) { toastTimer.Stop(); Toast.Visibility = Visibility.Collapsed; query = sourceFilter = selectedGroup = ""; focusPath = null; sortMode = sizeFilter = 0; resultTab = ResultTab.All; }
            search = null;
            suggestionCard = null;
            scopeButton = null;
            ClearInspection();
            page = next;
            if (page == ViewId.Suggestions && report != null && !suggestions.ContainsValue(resultTab))
                resultTab = DefaultSuggestionTab();
            UpdateBadges();
            Tools.Children.Clear();
            Body.Children.Clear();
            Heading.Text = NavLabel(page).Title;
            Synopsis.Text = "";
            scanButton = Button(report == null ? "开始扫描" : "重新扫描", () => _ = Scan(), "Solid", "\uE72C");
            scanButton.Height = 39;
            if (page == ViewId.Home || IsCategory(page))
            {
                var scope = settings.Root;
                scopeButton = Button(scope.Length <= 3 ? $"本地磁盘  {scope[..2]}" : Path.GetFileName(scope),
                    PickRoot, "Action", "\uE8B7");
                scopeButton.Height = 39;
                scopeButton.MaxWidth = 210;
                scopeButton.ToolTip = "更改扫描范围\n" + scope;
                var agent = Button(AgentCaption + "  ▾", () => SwitchAssistant(), "Action", "\uE945");
                agent.Height = 39;
                agent.ToolTip = "切换分析助手";
                AutomationProperties.SetName(agent, "切换分析助手");
                Tools.Children.Add(agent.Space(right: 10));
                Tools.Children.Add(scopeButton.Space(right: 10));
                Tools.Children.Add(scanButton);
            }
            if (page == ViewId.Home) Overview();
            else if (page == ViewId.Settings) Configure();
            else if (page == ViewId.Protected) ProtectionPage();
            else if (page == ViewId.Vault) VaultPage();
            else ShowResults();
            Synopsis.ToolTip = Synopsis.Text;
            RefreshAgentBar();
            RefreshTray();
        }
        finally { navigating = false; }
    }

    void PickRoot()
    {
        if (op != null) return;
        var menu = new ContextMenu { PlacementTarget = scopeButton, Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom };
        foreach (var drive in DriveInfo.GetDrives().Where(x => x.DriveType == DriveType.Fixed && x.IsReady))
        {
            var entry = new MenuItem { Header = $"本地磁盘  {drive.Name[..2]}    {Bytes(drive.AvailableFreeSpace)} 可用", Padding = new Thickness(10, 6, 10, 6) };
            entry.Click += (_, _) => ChangeScope(drive.Name);
            menu.Items.Add(entry);
        }
        menu.Items.Add(new Separator());
        var choose = new MenuItem { Header = "选择文件夹…", Padding = new Thickness(10, 6, 10, 6) };
        choose.Click += (_, _) =>
        {
            var dialog = new OpenFolderDialog { Title = "选择分析范围", InitialDirectory = settings.Root };
            if (dialog.ShowDialog(this) == true) ChangeScope(dialog.FolderName);
        };
        menu.Items.Add(choose);
        menu.IsOpen = true;
    }

    void ChangeScope(string path)
    {
        try
        {
            var full = DiskGuard.Normalize(path);
            if (new DriveInfo(full[..3]).DriveType != DriveType.Fixed) throw new IOException("请选择本机固定磁盘上的目录");
            using var pin = DiskGuard.PinDirectory(full);
            if (settings.Exclusions(store).Any(x => Protection.Under(full, x)))
                throw new IOException("该范围已受保护，请选择其他文件夹");
            if (!ClearApproval()) return;
            settings.Root = full;
            settings.Save(store);
            InvalidateReport();
            Navigate(ViewId.Home);
        }
        catch (Exception ex) { Error(ex); }
    }

    bool ClearApproval() => selected.Count == 0 ||
        Ask("重新选择文件", $"当前有 {selected.Count} 项已选。继续会清空选择，不会修改文件。");

    void InvalidateReport()
    {
        report = null;
        ClearAnalysis(true);
        changes.Clear();
        selected.Clear();
        keepers.Clear();
        keeperProofs.Clear();
        statusLine = "";
    }

    internal async Task Scan()
    {
        if (op != null || !ClearApproval()) return;
        try
        {
            var saved = AgentBinding.Load(store, settings.CodexModel);
            if (saved != binding)
            {
                ClearAnalysis(false);
                binding = saved;
                Navigate(page, false);
            }
        }
        catch (Exception ex) { Error(ex); return; }
        if (binding.Background && !binding.Ready && !SwitchAssistant(true)) return;
        var previous = page;
        ScanCatalog? created = null;
        bool changed = false;
        RevokeHandoff();
        analyzing?.Cancel();
        var clock = Stopwatch.StartNew();
        var source = Begin("正在扫描", "只读扫描，可随时取消");
        scanButton = Button("取消扫描", () => source.Cancel(), "Action", "\uE711");
        Tools.Children.Add(scanButton);
        var current = T("正在读取目录…", 13, Sub);
        var total = Num("0", 45, Ink);
        var amount = T("正在获取磁盘占用", 14, Sub);
        var stage = T("盘点文件", 18, Ink, true);
        var bar = new ProgressBar { IsIndeterminate = true, Height = 4, Foreground = Brush(Green),
            Background = Brush(Mint), BorderThickness = new Thickness(0) };
        var field = Stack(Mascot(108).Space(bottom: 16), stage, total.Space(top: 5), amount, bar.Space(0, 22, 0, 16), current);
        foreach (var line in field.Children.OfType<TextBlock>()) line.TextAlignment = TextAlignment.Center;
        field.MaxWidth = 620;
        field.VerticalAlignment = VerticalAlignment.Center;
        Body.Children.Add(Box(field, Paper, 15, 34, true));
        var progress = new Progress<ScanProgress>(p =>
        {
            if (!ReferenceEquals(op, source)) return;
            stage.Text = p.Phase;
            total.Text = p.Files.ToString("N0");
            amount.Text = $"个文件    {Bytes(p.Bytes)}    {clock.Elapsed:mm\\:ss}";
            current.Text = p.Current;
            current.ToolTip = p.Current;
        });
        try
        {
            var excluded = settings.Exclusions(store).ToArray();
            var options = new ScanOptions(settings.Root, settings.IdleDays, settings.Deep,
                settings.LargeMiB * 1048576L, excluded);
            var engine = new ScanEngine(settings.Approved);
            created = new ScanCatalog(settings.IdleDays, settings.Published);
            var next = await Task.Run(() => engine.Scan(options, progress, source.Token, created));
            source.Token.ThrowIfCancellationRequested();
            var delta = store.Record(next, string.Join("|", excluded.Order(StringComparer.OrdinalIgnoreCase)));
            InvalidateReport();
            query = sourceFilter = selectedGroup = "";
            focusPath = null;
            resultTab = ResultTab.All;
            sizeFilter = 0;
            scannedDeep = options.Deep;
            report = next;
            RefreshSuggestions();
            catalog = created;
            created = null;
            changed = true;
            changes = delta;
            finished = DateTime.Now;
            elapsed = clock.Elapsed.TotalSeconds;
            statusLine = $"已盘点 {next.Files:N0} 个文件    {Bytes(next.Bytes)}    {elapsed:0.#} 秒";
            if (!IsCategory(previous)) previous = ViewId.Home;
        }
        catch (OperationCanceledException) { Notice("扫描已停止，保留上一次完整结果"); }
        catch (Exception ex) { Error(ex); }
        finally { created?.Dispose(); Finish(previous); }
        if (changed) _ = StartAnalysis();
    }

    CancellationTokenSource Begin(string title, string subtitle, bool writing = false)
    {
        toastTimer.Stop();
        Toast.Visibility = Visibility.Collapsed;
        op = new CancellationTokenSource();
        modifying = writing;
        Menu.IsEnabled = LowerMenu.IsEnabled = false;
        ClearInspection();
        Tools.Children.Clear();
        Body.Children.Clear();
        Tray.Visibility = AgentBar.Visibility = Visibility.Collapsed;
        Heading.Text = title;
        Synopsis.Text = subtitle;
        return op;
    }

    void Finish(ViewId target)
    {
        op?.Dispose();
        op = null;
        modifying = false;
        Menu.IsEnabled = LowerMenu.IsEnabled = true;
        Navigate(target, false);
    }

    void RefreshTray()
    {
        Tray.Child = null;
        Tray.Visibility = selected.Count == 0 && (rows == null || page == ViewId.Software) ? Visibility.Collapsed : Visibility.Visible;
        if (Tray.Visibility != Visibility.Visible) return;
        int outside = selected.Values.Count(p => !visible.Contains(p.File.Path));
        var line = Cols(-1, 0, 0);
        var text = H(T($"已选 {selected.Count:N0} 项", 14, Ink, true),
            Num(Bytes(selected.Values.Sum(x => x.File.Size)), 15, Teal).Space(12));
        if (outside > 0 && IsCategory(page)) text.Children.Add(T($"筛选外 {outside} 项", 12, Warning).Space(15));
        line.Put(text);
        var clear = line.Put(Button("清空选择", () => { selected.Clear(); RefreshChecks(); }, "Quiet"), 1);
        clear.IsEnabled = selected.Count > 0;
        var review = line.Put(Button("清理所选", () => _ = ReviewSelected(), "Solid", "\uE74D").Space(16), 2);
        review.ToolTip = "复核清单，选择移入隔离区或永久删除";
        review.Height = 39;
        review.IsEnabled = selected.Count > 0;
        Tray.Child = line;
    }
}
