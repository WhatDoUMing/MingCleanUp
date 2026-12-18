using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using MingCleanUp.Core;
using MingCleanUp.Services;

namespace MingCleanUp.UiTests;

internal static partial class Program
{
    static async Task<Window> OpenSetup()
    {
        Later(() => Click("切换分析助手"));
        return await Dialog("设置分析助手");
    }

    static Task Ready() => Until(() => Read<InventoryReview?>("review")?.Complete == true && Find("查看全量清单") != null);
    static async Task SwitchTo(string id, bool names = false)
    {
        var dialog = await OpenSetup();
        if (id == "local") Click(ByName(dialog, "仅本地扫描"));
        else
        {
            Children<ComboBox>(dialog).Single().SelectedIndex = Array.IndexOf(AgentBinding.Options, id);
            if (id != "chat") Children<CheckBox>(dialog).Single().IsChecked = names;
            else
            {
                dialog.UpdateLayout();
                Check(!Children<CheckBox>(dialog).Any(x => x.IsVisible) &&
                    !Children<TextBox>(dialog).Any(x => x.IsVisible) &&
                    !ByName(dialog, "检查配置").IsVisible, "chat mode hides model settings and filename permission");
            }
            Click(ByName(dialog, id == "chat" ? "保存" : "同意并启用"));
        }
        await Until(() => !dialog.IsVisible && Read<AgentBinding>("binding").Agent == id);
    }

    static async Task FirstScan(InventoryDouble agent)
    {
        Later(() => Click("开始扫描"));
        var setup = await Dialog("设置分析助手");
        Check(Children<CheckBox>(setup).Single().IsChecked == false &&
            Children<ComboBox>(setup).Single().SelectedIndex == 0, "first run proposes Codex with no name sharing");
        CaptureDialog(setup, "ai-confirm");
        Click(ByName(setup, "取消"));
        await Idle();
        Check(agent.Calls == 0 && Read<ScanReport?>("report") == null, "dismissing initial permission sends nothing");
        Later(() => Click("开始扫描"));
        setup = await Dialog("设置分析助手");
        Click(ByName(setup, "同意并启用"));
        await Ready();
        Check(agent.Calls == 1 && AgentBinding.Load(Read<LocalStore>("store")).Ready,
            "one-time confirmation saves agent and starts scan plus automatic review");
    }

    static Button ByName(Window dialog, string label) =>
        Children<Button>(dialog).First(x => AutomationProperties.GetName(x) == label);

    static void CaptureDialog(Window dialog, string label)
    {
        dialog.UpdateLayout();
        var body = (FrameworkElement)VisualTreeHelper.GetChild(dialog, 0);
        var bitmap = new RenderTargetBitmap((int)body.ActualWidth, (int)body.ActualHeight, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(body);
        Write(bitmap, Path.Combine(output, label + ".png"));
    }

    static async Task AgentWalkthrough(InventoryDouble fake, InventoryDouble alternative)
    {
        Dictionary<string, AgentAdvice> Advice() => Read<Dictionary<string, AgentAdvice>>("advice");
        Dictionary<string, Pick> Selected() => Read<Dictionary<string, Pick>>("selected");
        Check(fake.Calls == 1 && !fake.Details.Contains("预览图") && !fake.Details.Contains("气象看板") &&
            Read<InventoryReview>("review") is { Covered: 19, Individual: 19 } && Selected().Count == 0,
            "all 19 files in one task, including items outside the results list, no selection or file names");
        Check(Find("AI 分析") == null && Find("AI 单项分析") == null, "no manual analysis buttons");
        await Capture("ai-home");
        Later(() => Click("查看全量清单"));
        var list = await Dialog("全量清单");
        var items = Children<ListBox>(list).Single();
        await Until(() => items.Items.Count == 19);
        var input = Children<TextBox>(list).Single();
        input.Text = "monthly.csv";
        Click(ByName(list, "搜索路径"));
        await Until(() => items.Items.Count == 1);
        Check(!Children<Button>(list).Any(b => AutomationProperties.GetName(b) == "查看文件详情") &&
            Children<TextBlock>(list).Any(t => t.Text.StartsWith("未列入本地清理候选")), "unmatched file stays view-only");
        input.Text = "预览图.png";
        Click(ByName(list, "搜索路径"));
        await Until(() => items.Items.Count == 11);
        var order = Children<ComboBox>(list).Single(x => AutomationProperties.GetName(x) == "全量清单排序");
        order.SelectedIndex = 2;
        await Until(() => ByName(list, "上一页").IsEnabled == false && Children<TextBlock>(list).Any(t => t.Text.Contains("有更高编号")));
        Check(fake.Calls == 1, "full inventory sorts locally and shows version relationships without a new request");
        CaptureDialog(list, "ai-list");
        input.Text = "v7";
        Click(ByName(list, "搜索路径"));
        await Until(() => Children<Button>(list).Any(b => AutomationProperties.GetName(b) == "查看文件详情"));
        Click(ByName(list, "查看文件详情"));
        await Until(() => Read<ListBox?>("rows") != null);
        Check(Children<TextBlock>(window).Any(t => t.Text == "Codex 单项建议"), "catalog opens correct file with provenance");
        var query = Read<TextBox>("search");
        query.Text = "v7";
        await Idle();
        var row = (MainWindow.ResultLine)Read<ListBox>("rows").SelectedItem;
        Check(!row.CanToggle && row.Suggestion == "AI 建议保留" && Selected().Count == 0 && fake.Calls == 1,
            "filter does not restart analysis or unlock a release");
        await Capture("ai-detail");
        alternative.Available = false;
        var unavailable = await OpenSetup();
        Children<ComboBox>(unavailable).Single().SelectedIndex = 1;
        Click(ByName(unavailable, "同意并启用"));
        await Until(() => Children<TextBlock>(unavailable).Any(t => t.Text.StartsWith("缺少模拟凭据")));
        Check(alternative.Calls == 0 && Read<AgentBinding>("binding").Agent == "codex", "unavailable agent leaves previous binding intact");
        unavailable.Close();
        alternative.Available = true;
        await Idle();
        var snapshot = Read<ScanCatalog>("catalog");
        await SwitchTo("doubao", true);
        await Ready();
        Check(alternative.Calls == 1 && alternative.Details.Contains("预览图.png") && !alternative.Details.Contains("气象看板") &&
            ReferenceEquals(snapshot, Read<ScanCatalog>("catalog")) && Read<TextBox>("search").Text == "v7" &&
            Advice().Values.All(x => x.Provider == alternative.Name), "switch analyzes the same whole snapshot with explicit name permission");
        await SwitchTo("local");
        Check(Advice().Count == 0 && Read<InventoryReview?>("review") == null, "local mode clears previous suggestions");
        await window.Scan();
        Check(alternative.Calls == 1 && fake.Calls == 1 && Find("查看全量清单") != null,
            "local-only scan keeps full inventory without requests");
        fake.Override = async (s, token) =>
        {
            s.Call("inventory", default);
            await Task.Delay(Timeout.Infinite, token);
            return "";
        };
        await SwitchTo("codex");
        await Until(() => Find("停止分析") != null && fake.Calls == 2);
        Click("空间概览");
        Check(Find("停止分析") != null, "navigation remains available during background analysis");
        Click("停止分析");
        await Until(() => Find("重试分析") != null);
        Check(Advice().Count == 0 && Selected().Count == 0, "cancel retains the local scan only");
        fake.Override = null;
        Click("重试分析");
        await Ready();
        Check(fake.Calls == 3 && !fake.Details.Contains("预览图"), "retry works without scanning and no name permission crosses providers");
        var late = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        alternative.Override = (s, _) =>
        {
            var response = InventoryDouble.Answer(s.Call("inventory", default), s.Call("inspect", default)).ToJsonString();
            return late.Task.ContinueWith(_ => response, TaskScheduler.Default);
        };
        await SwitchTo("doubao");
        await Until(() => alternative.Calls == 2 && Read<InventoryProgress?>("latestQuery")?.Queries == 2);
        await SwitchTo("codex");
        await Ready();
        late.SetResult("");
        alternative.Override = null;
        await Task.Delay(40);
        await Idle();
        Check(Read<InventoryReview>("review").Provider == "Codex" && Find("重试分析") == null,
            "late completion from previous assistant cannot overwrite current recommendations");
    }

    static async Task Preinstalled(string root, string vault)
    {
        window.Close();
        var location = Path.Combine(root, "测试状态");
        var agent = new InventoryDouble("DeepSeek Harness");
        using (var profile = new LocalStore(location))
            new AgentBinding("dsh", Authorized: true).Save(profile);
        var reopened = new LocalStore(location);
        window = new MainWindow(reopened, (paths, manifests) => new VaultService(reopened, paths, manifests, vault),
            choice => choice.Agent == "dsh" ? agent : throw new InvalidOperationException())
        {
            WindowStartupLocation = WindowStartupLocation.Manual, ShowActivated = false, ShowInTaskbar = false,
            Left = -18000, Top = -18000
        };
        window.Show();
        await Idle();
        Check(agent.Calls == 0 && Read<AgentBinding>("binding").Ready, "preinstalled binding loads without reading files at startup");
        Later(() => Click("开始扫描"));
        await Ready();
        Check(agent.Calls == 1 && agent.Checks == 0 && Read<InventoryReview>("review").Provider == agent.Name &&
            Read<ScanCatalog>("catalog").Page(null, 0, 1, "已发布.png").Count == 0,
            "first scan uses preauthorized adapter and excludes the published file");
        new AgentBinding("local").Save(reopened);
        await window.Scan();
        Check(agent.Calls == 1 && Read<AgentBinding>("binding").Local, "next scan picks up a CLI revocation without a restart");
        bool cleaned = false;
        agent.Override = async (_, token) =>
        {
            try { await Task.Delay(Timeout.Infinite, token); }
            finally { await Task.Delay(40); cleaned = true; }
            return "";
        };
        new AgentBinding("dsh", Authorized: true).Save(reopened);
        await window.Scan();
        await Until(() => agent.Calls == 2);
        window.Close();
        await Until(() => !window.IsVisible);
        Check(cleaned, "closing waits for the active analysis to cancel and release its resources");
    }

    static async Task ManyFiles(string root, InventoryDouble fake)
    {
        for (int i = 0; i < 112; i++)
            File.WriteAllText(Path.Combine(root, $"清单示例{i}.test"), "demo");
        int before = fake.Calls;
        Click("空间概览");
        await window.Scan();
        await Ready();
        var result = Read<InventoryReview>("review");
        Check(result.Covered > 112 && result.Individual == 0 && result.Inspected == 40 && fake.Calls == before + 1,
            "large automatic review reports shared coverage and exact detail count");
        Later(() => Click("查看全量清单"));
        var list = await Dialog("全量清单");
        await Until(() => Children<ListBox>(list).Single().Items.Count == 80);
        Click(ByName(list, "下一页"));
        await Until(() => ByName(list, "上一页").IsEnabled);
        Check(Children<ListBox>(list).Single().Items.Count == result.Covered - 80 && fake.Calls == before + 1,
            "pagination affects local browsing only");
        list.Close();
        await Idle();
    }
}
