using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Controls;
using MingCleanUp.Services;

namespace MingCleanUp.UiTests;

internal static partial class Program
{
    static async Task ChatWalkthrough(InventoryDouble fake)
    {
        string clipboard = "";
        window.CopyRequest = text => clipboard = text;
        window.ReadReply = () => clipboard;
        static JsonObject Reply(string input)
        {
            var task = JsonNode.Parse(input[input.IndexOf('{')..])!;
            return InventoryDouble.Answer(task["inventory"]!.ToJsonString(), task["inspect"]!.ToJsonString());
        }
        static async Task<Window> Open()
        {
            Later(() => Click("交给对话"));
            return await Dialog("交给对话");
        }
        int before = fake.Calls;
        await SwitchTo("chat");
        await window.Scan();
        Check(fake.Calls == before && Read<ChatHandoff?>("handoff") == null && Find("交给对话") != null &&
            Find("停止分析") == null && clipboard == "", "chat scans never auto-share or start a model");
        var snapshot = Read<ScanCatalog>("catalog");
        var dialog = await Open();
        Check(!ByName(dialog, "粘贴并核对建议").IsEnabled, "opening the dialog does not inspect the clipboard");
        CaptureDialog(dialog, "chat-handoff");
        Click(ByName(dialog, "复制脱敏清单"));
        var response = Reply(clipboard);
        Check(response["items"]!.AsArray().Count == 19 && !clipboard.Contains("气象看板") && !clipboard.Contains("预览图.png") &&
            !clipboard.Contains("monthly.csv") && !clipboard.Contains(@"D:"), "web prompt includes all 19 entries without names or paths");
        var prior = Read<ChatHandoff>("handoff");
        Click(ByName(dialog, "撤销请求"));
        Check(!prior.Active && !ByName(dialog, "粘贴并核对建议").IsEnabled, "explicit revocation disables submission");
        Click(ByName(dialog, "复制脱敏清单"));
        dialog.Close();
        await Idle();
        dialog = await Open();
        Read<System.Windows.Threading.DispatcherTimer>("handoffTimer").Interval = TimeSpan.FromMilliseconds(20);
        await Until(() => !ByName(dialog, "粘贴并核对建议").IsEnabled);
        Check(Children<TextBlock>(dialog).Any(t => t.Text.Contains("已过期")) &&
            Read<ChatHandoff?>("handoff") == null, "expiry updates the currently open dialog even after reopening");
        Click(ByName(dialog, "复制脱敏清单"));
        var current = Reply(clipboard);
        clipboard = response.ToJsonString();
        Click(ByName(dialog, "粘贴并核对建议"));
        Check(dialog.IsVisible && Read<InventoryReview?>("review") == null &&
            Children<TextBlock>(dialog).Any(t => t.Text.Contains("不匹配")), "wrong scan remains unaccepted with visible guidance");
        clipboard = current.ToJsonString();
        Click(ByName(dialog, "粘贴并核对建议"));
        await Ready();
        Check(!dialog.IsVisible && Read<InventoryReview>("review").Provider == "对话助手" &&
            ReferenceEquals(snapshot, Read<ScanCatalog>("catalog")) && Read<Dictionary<string, Pick>>("selected").Count == 0,
            "pasted response updates the same catalog with no picks");
        fake.Override = (_, _) => throw new AnalysisException("模拟后台不可用");
        await SwitchTo("codex");
        await Until(() => Find("重试分析") != null);
        dialog = await Open();
        Click(ByName(dialog, "复制本机请求"));
        var pipe = Read<HandoffPipe>("chatPipe");
        Check(clipboard.Contains(pipe.Code) && !clipboard.Contains("气象看板") && !clipboard.Contains("monthly.csv") &&
            !clipboard.Contains("inventory\""), "local invitation contains no actual inventory or names");
        dialog.Close();
        await Idle();
        var task = await HandoffPipe.SendAsync(pipe.Code, "request", "", default);
        var receipt = await HandoffPipe.SendAsync(pipe.Code, "submit", Reply(task).ToJsonString(), default);
        await Ready();
        Check(receipt.Contains("\"accepted\":true") && !pipe.Active && ReferenceEquals(snapshot, Read<ScanCatalog>("catalog")) &&
            Read<AgentBinding>("binding").Agent == "codex" && Read<InventoryReview>("review").Covered == 19,
            "failed background review can use a local conversation without rescanning or changing defaults");
        await SwitchTo("chat");
        dialog = await Open();
        Click(ByName(dialog, "复制脱敏清单"));
        prior = Read<ChatHandoff>("handoff");
        dialog.Close();
        await Idle();
        await window.Scan();
        Check(!prior.Active && Read<ChatHandoff?>("handoff") == null && fake.Calls == before + 1,
            "a new scan invalidates an active share and makes no extra model requests");
        fake.Override = null;
        await SwitchTo("codex");
        await Ready();
    }
}
