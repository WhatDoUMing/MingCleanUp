using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using MingCleanUp.Core;
using MingCleanUp.Services;
using System.Security.Cryptography;

namespace MingCleanUp.UiTests;

internal static partial class Program
{
    static MainWindow window = null!;
    static int status = 1;
    static readonly string output = Path.Combine(AppContext.BaseDirectory, "captures");
    static T Read<T>(string field) => (T)typeof(MainWindow).GetField(field,
        BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public)!.GetValue(window)!;
    static void Check(bool ok, string check)
    {
        if (!ok) throw new InvalidOperationException(check);
        Console.WriteLine("PASS    " + check);
    }

    [STAThread]
    static int Main()
    {
        var app = new Application();
        app.Resources = new ResourceDictionary { Source = new Uri("/MingCleanUp;component/Theme.xaml", UriKind.Relative) };
        app.ShutdownMode = ShutdownMode.OnExplicitShutdown;
        EventManager.RegisterClassHandler(typeof(Window), FrameworkElement.LoadedEvent, new RoutedEventHandler((sender, _) =>
        {
            if (sender is Window popup && popup != window)
            {
                popup.ShowInTaskbar = false;
                popup.Opacity = 0;
                popup.Left = -18000;
                popup.Top = -18000;
            }
        }));
        app.Dispatcher.BeginInvoke(async () =>
        {
            try { await Run(); status = 0; }
            catch (Exception e) { Console.Error.WriteLine(e); }
            finally { app.Shutdown(); }
        });
        app.Run();
        return status;
    }

    static IEnumerable<T> Children<T>(DependencyObject parent) where T : DependencyObject
    {
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++)
        {
            var child = VisualTreeHelper.GetChild(parent, i);
            if (child is T hit) yield return hit;
            foreach (var nested in Children<T>(child)) yield return nested;
        }
    }

    static Button? Find(string label) => Children<Button>(window)
        .FirstOrDefault(x => x.IsVisible && (AutomationProperties.GetName(x) == label || x.Content as string == label));
    static void Click(Button button)
    {
        if (!button.IsEnabled) throw new InvalidOperationException("Disabled " + AutomationProperties.GetName(button));
        button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        window.UpdateLayout();
    }
    static void Click(string label) => Click(Find(label) ?? throw new InvalidOperationException("Missing control " + label));
    static async Task Idle()
    {
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        window.UpdateLayout();
    }
    static async Task Until(Func<bool> condition)
    {
        for (int i = 0; i < 250; i++)
        {
            await Idle();
            if (condition()) return;
            await Task.Delay(20);
        }
        throw new InvalidOperationException("Window did not reach expected state");
    }

    static void Write(BitmapSource source, string path)
    {
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(source));
        using var stream = File.Create(path);
        encoder.Save(stream);
    }
    static async Task Capture(string name, int dpi = 96)
    {
        await Idle();
        var content = (FrameworkElement)window.Content;
        var image = new RenderTargetBitmap((int)Math.Ceiling(content.ActualWidth * dpi / 96),
            (int)Math.Ceiling(content.ActualHeight * dpi / 96), dpi, dpi, PixelFormats.Pbgra32);
        image.Render(content);
        Write(image, Path.Combine(output, name + ".png"));
    }

    static string Prepare(string root)
    {
        var project = Path.Combine(root, "气象看板");
        var assets = Path.Combine(project, "assets");
        Directory.CreateDirectory(assets);
        File.WriteAllText(Path.Combine(project, "package.json"), "{}");
        var data = Path.Combine(assets, "monthly.csv");
        File.WriteAllText(data, "month,temp\n3,11\n4,20\n");
        for (int version = 1; version <= 12; version++)
        {
            string folder = Path.Combine(project, "output", "v" + version);
            Directory.CreateDirectory(folder);
            if (version == 3) File.WriteAllBytes(Path.Combine(folder, "独有源图.psd"), new byte[300]);
            string name = version == 7 ? "已发布.png" : "预览图.png";
            var visual = new DrawingVisual();
            using (var dc = visual.RenderOpen())
            {
                dc.DrawRectangle(Brushes.AliceBlue, null, new Rect(0, 0, 420, 270));
                dc.DrawEllipse(Brushes.Gold, null, new Point(340 - version * 2, 60), 25, 25);
                for (int i = 0; i < 10; i++)
                {
                    var height = 50 + i * 9 + Math.Cos(i + version) * 23;
                    dc.DrawRoundedRectangle(i == 5 ? Brushes.CornflowerBlue : Brushes.LightSteelBlue,
                        null, new Rect(24 + i * 38, 240 - height, 25, height), 6, 6);
                }
            }
            var image = new RenderTargetBitmap(420, 270, 96, 96, PixelFormats.Pbgra32);
            image.Render(visual);
            Write(image, Path.Combine(folder, name));
        }
        string folder2 = Path.Combine(root, "个人资料");
        Directory.CreateDirectory(folder2);
        var note = Path.Combine(folder2, "课程笔记.txt");
        File.WriteAllText(note, "这是合成的课程笔记。\n核对原件后再决定是否保留。");
        File.SetLastWriteTimeUtc(note, DateTime.UtcNow.AddDays(-250));
        var other = Path.Combine(root, "归类中");
        Directory.CreateDirectory(other);
        File.WriteAllText(Path.Combine(other, "示例数据.dat"), "local synthetic duplicate");
        File.WriteAllText(Path.Combine(other, "副本.dat"), "local synthetic duplicate");
        var cache = Path.Combine(project, "__pycache__");
        Directory.CreateDirectory(cache);
        File.WriteAllBytes(Path.Combine(cache, "analysis.cpython-312.pyc"), new byte[12345]);
        return project;
    }

    static async Task Run()
    {
        Directory.CreateDirectory(output);
        string parent = Environment.GetEnvironmentVariable("MINGCLEANUP_SAMPLE_PARENT")
            ?? Path.GetDirectoryName(Workspace.InstallRoot())!;
        parent = DiskGuard.Normalize(parent);
        string root = Path.Combine(parent, "整理示例-" + Guid.NewGuid().ToString("N")[..8]);
        if (Directory.Exists(root)) throw new IOException("Fixture already exists");
        Directory.CreateDirectory(root);
        try
        {
            var project = Prepare(root);
            var store = new LocalStore(Path.Combine(root, "测试状态"));
            var settings = new Workspace { Root = root, Deep = true };
            settings.Save(store);
            var testVault = Path.Combine(root, ".MingCleanUp.Vault", "合成隔离区");
            var fakeAgent = new InventoryDouble();
            var otherAgent = new InventoryDouble(AgentBinding.Label("doubao"));
            window = new MainWindow(store, (paths, manifests) => new VaultService(store, paths, manifests, testVault), choice => choice.Agent == "codex" ? fakeAgent : otherAgent)
            {
                WindowStartupLocation = WindowStartupLocation.Manual, ShowActivated = false, ShowInTaskbar = false,
                Left = -18000, Top = -18000, Width = 1230, Height = 804
            };
            window.Show();
            await Capture("home");
            await FirstScan(fakeAgent);
            await Capture("results");
            var report = Read<ScanReport>("report");
            Check(report.Files == 19 && report.Items.Count(x => x.Category == Category.Duplicate) == 2, "scan and duplicate grouping");
            await AgentWalkthrough(fakeAgent, otherAgent);
            await ChatWalkthrough(fakeAgent);
            var previousReview = Read<InventoryReview>("review");
            await window.Scan();
            Check(Read<Dictionary<string, long>>("changes").Count > 1, "same scope history");
            await Ready();
            Check(!ReferenceEquals(previousReview, Read<InventoryReview>("review")), "rescan replaces stale advice automatically");
            await Idle();
            Click("工程迭代");
            await Idle();
            ListBox List() => Read<ListBox>("rows");
            Dictionary<string, Pick> Selected() => Read<Dictionary<string, Pick>>("selected");
            void Focus(string part)
            {
                var view = List();
                view.SelectedItem = view.Items.Cast<MainWindow.ResultLine>().Single(x => x.File.Path.Contains(part));
                view.ScrollIntoView(view.SelectedItem);
                window.UpdateLayout();
            }
            Check(List().Items.Count == 13 && Selected().Count == 0, "twelve iterations plus source, no default selection");
            Focus("v12\\");
            Click("将这份设为保留件");
            await Until(() => Read<ListBox?>("rows") != null);
            Focus("v3\\预览");
            Click("打开原件对照");
            await Until(() => Find("确认为预览稿，加入清单") != null);
            Check(Selected().Count == 0, "opening a preview leaves selection empty");
            Read<Border>("Toast").Visibility = Visibility.Collapsed;
            await Capture("comparison");
            Later(() => Click("放大对照"));
            var compare = await Dialog("对照预览");
            Check(Children<Image>(compare).Count() == 2, "full-size comparison shows both versions");
            compare.Close();
            await Idle();
            Click("确认为预览稿，加入清单");
            Check(Selected().Single().Value.Keeper!.Path.Contains("v12\\"), "explicit manual approval tied to keeper");
            var query = Read<TextBox>("search");
            query.Text = "v7";
            await Idle();
            Check(List().Items.Count == 1 && !((MainWindow.ResultLine)List().SelectedItem).CanToggle,
                "published version stays locked");
            Check(Children<TextBlock>(window).Any(x => x.Text == "筛选外 1 项"), "hidden selection is announced");
            var originalChoice = Selected().Single().Value;
            await SwitchTo("doubao");
            await Ready();
            await SwitchTo("codex");
            await Ready();
            Check(ReferenceEquals(Selected().Single().Value, originalChoice) && List().Items.Count == 1,
                "AI on a filtered-out selection preserves keeper proof and manual approval");
            query = Read<TextBox>("search");
            Read<Border>("Toast").Visibility = Visibility.Collapsed;
            await Capture("filtered");
            int beforeProtection = fakeAgent.Calls;
            Click("始终保留");
            await Idle();
            Check(Read<ScanCatalog?>("catalog") == null && Read<InventoryReview?>("review") == null &&
                ReferenceEquals(Selected().Single().Value, originalChoice) && Read<Workspace>("settings").Published.Count == 1 &&
                fakeAgent.Calls == beforeProtection, "new protection closes shared index and preserves unrelated approvals without resubmission");
            query = Read<TextBox>("search");
            query.Text = "";
            Focus("源图");
            Check(Find("改为保留这份") == null, "source cannot be the keeper for preview cleanup");
            Click("闲置资料");
            Click("查看原件");
            await Until(() => Find("已核对，加入个人清单") != null);
            await Capture("personal");
            Click("已核对，加入个人清单");
            Check(Selected().Count == 2, "personal item added only after confirmation");
            var plan = ReviewPlan.Build(Read<ScanReport>("report"), Selected().Values, settings.Exclusions(store));
            Check(plan.Items.Count == 2 && plan.Items.Count(x => x.Keeper != null) == 1, "proofs survive filtering");
            await WithdrawAndRestore(store, root, project);
            Click("空间概览");
            await window.Scan();
            await Idle();
            Click("重复文件");
            await Capture("duplicates");
            Click("缓存与残留");
            await Capture("cache");
            Click("工程迭代");
            await Capture("projects");
            Click("扫描设置");
            await Capture("settings");
            Click("保护清单");
            await Capture("protected");
            Click("工程迭代");
            window.Width = 906;
            window.Height = 620;
            await Capture("narrow", 120);
            Check(Selected().Count == 0 && File.Exists(Path.Combine(project, "output", "v3", "独有源图.psd")),
                "withdrawn and restored samples survived the walkthrough");
            window.Width = 1230;
            window.Height = 804;
            await Idle();
            await PermanentWorkflow(root, project, store);
            await VerifyBatch(project);
            await ProjectView(root, project, fakeAgent);
            await ManyFiles(root, fakeAgent);
            await SoftwareView(root, fakeAgent);
            await CleanupWalkthrough(root, fakeAgent);
            await Preinstalled(root, testVault);
        }
        finally
        {
            foreach (Window open in Application.Current.Windows.Cast<Window>().Where(x => x != window).Reverse().ToArray())
                open.Close();
            window?.Close();
            if (Path.GetDirectoryName(root) == parent && Path.GetFileName(root).StartsWith("整理示例-")
                && (File.GetAttributes(root) & FileAttributes.ReparsePoint) == 0)
                Directory.Delete(root, true);
        }
    }
}
