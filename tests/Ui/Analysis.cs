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
    sealed class DemoProvider : IAnalysisProvider
    {
        internal int Checks, Calls;
        internal bool LoggedIn = true, Wait;
        internal List<AgentFacts> Inputs = [];
        public string Name => "Codex";
        public Task<AgentStatus> CheckAsync(CancellationToken token)
        {
            Checks++;
            return Task.FromResult(new AgentStatus(LoggedIn, LoggedIn ? "已登录    默认模型" : "请登录 Codex"));
        }
        public async Task<IReadOnlyList<AgentAdvice>> AnalyzeAsync(IReadOnlyList<AgentFacts> items, CancellationToken token)
        {
            Calls++;
            Inputs.AddRange(items);
            if (Wait) await Task.Delay(Timeout.Infinite, token);
            return items.Select(f => new AgentAdvice(f.Id, f.Limit,
                f.Limit == AdviceTier.Keep ? "需要留存的版本" : f.Kind,
                f.Limit == AdviceTier.Keep ? "这份文件可能包含独有成果，现有信息不足以确认能重建。" : "仅凭修改时间无法判断是否仍有用。",
                "核对原件、保留版本和工程引用。")).ToArray();
        }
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

    static async Task AgentWalkthrough(DemoProvider fake)
    {
        Dictionary<string, AgentAdvice> Advice() => Read<Dictionary<string, AgentAdvice>>("advice");
        Dictionary<string, Pick> Selected() => Read<Dictionary<string, Pick>>("selected");
        async Task<Window> Confirm(string label)
        {
            Later(() => Click(label));
            var popup = await Dialog("AI 分析");
            await Until(() => ByName(popup, "发送并分析").IsEnabled);
            return popup;
        }
        Check(fake.Checks == 0 && fake.Calls == 0, "scanning and startup never contact Codex");
        var dialog = await Confirm("AI 分析");
        var include = Children<CheckBox>(dialog).Single();
        var preview = Children<TextBox>(dialog).Single();
        Check(include.IsChecked == false && preview.Text.Contains(@"\预览图.png"), "local preview available without sharing names");
        CaptureDialog(dialog, "ai-confirm");
        Click(ByName(dialog, "预览发送数据"));
        Check(!preview.Text.Contains("预览图.png") && !preview.Text.Contains("气象看板") && preview.Text.Contains("F01"),
            "wire preview omits private names and paths");
        include.IsChecked = true;
        Check(preview.Text.Contains("预览图.png") && !preview.Text.Contains("气象看板"), "name sharing is an explicit per-run choice");
        Children<ComboBox>(dialog).Single().SelectedIndex = 1;
        Check(((AnalysisDialog)dialog).Plan.Length > AgentPlan.BatchSize, "batch selector updates actual request");
        Click(ByName(dialog, "取消"));
        await Idle();
        Check(fake.Calls == 0 && Advice().Count == 0, "dismissal sends no file data");
        dialog = await Confirm("AI 分析");
        Check(!Children<CheckBox>(dialog).Single().IsChecked!.Value, "sharing names resets between requests");
        Click(ByName(dialog, "发送并分析"));
        await Until(() => Advice().Count == AgentPlan.BatchSize && Find("查看建议") != null);
        Check(fake.Inputs.All(f => f.Name == null) && fake.Calls == 1 && Selected().Count == 0,
            "overview runs a single bounded batch without selecting files");
        Read<Border>("Toast").Visibility = Visibility.Collapsed;
        await Capture("ai-home");
        Later(() => Click("查看建议"));
        var list = await Dialog("本次 AI 建议");
        Check(Children<ListBox>(list).Single().Items.Count == AgentPlan.BatchSize, "AI summary lists just reviewed files");
        CaptureDialog(list, "ai-list");
        Click(ByName(list, "查看文件详情"));
        await Until(() => Read<ListBox?>("rows") != null && Find("重新分析") != null);
        Check(Children<TextBlock>(window).Any(t => t.Text == "Codex 建议"), "summary opens the right file with provenance");
        Click("Agent 迭代");
        var query = Read<TextBox>("search");
        query.Text = "v7";
        await Idle();
        dialog = await Confirm("AI 分析");
        Check(((AnalysisDialog)dialog).Plan.Single().Facts.Limit == AdviceTier.Keep, "filter drives exact analysis scope");
        Click(ByName(dialog, "发送并分析"));
        await Until(() => Find("重新分析") != null && Read<ListBox?>("rows") != null);
        var row = (MainWindow.ResultLine)Read<ListBox>("rows").SelectedItem;
        Check(!row.CanToggle && row.Suggestion == "AI 建议保留" && Selected().Count == 0 &&
              Read<TextBox>("search").Text == "v7", "protected file cannot be selected and search survives analysis");
        Read<Border>("Toast").Visibility = Visibility.Collapsed;
        await Capture("ai-detail");
        query = Read<TextBox>("search");
        query.Text = "源图";
        await Idle();
        fake.Wait = true;
        int before = fake.Calls;
        dialog = await Confirm("AI 单项分析");
        Click(ByName(dialog, "发送并分析"));
        await Until(() => Find("停止分析") != null && fake.Calls > before);
        Click("停止分析");
        await Until(() => Find("AI 单项分析") != null);
        fake.Wait = false;
        Check(Advice().Count == AgentPlan.BatchSize + 1 && Selected().Count == 0, "cancel single request leaves previous advice intact");
        fake.LoggedIn = false;
        Later(() => Click("AI 单项分析"));
        var unavailable = await Dialog("AI 分析");
        await Until(() => Children<TextBlock>(unavailable).Any(t => t.Text == "请登录 Codex"));
        Check(!ByName(unavailable, "发送并分析").IsEnabled, "cannot submit when Codex is unavailable");
        unavailable.Close();
        fake.LoggedIn = true;
        await Idle();
        Click("空间概览");
        await Idle();
    }
}
