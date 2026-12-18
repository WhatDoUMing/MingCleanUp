using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using MingCleanUp.Services;
using static MingCleanUp.Visuals;

namespace MingCleanUp;

public partial class MainWindow
{
    ChatHandoff? handoff;
    HandoffPipe? chatPipe;
    DispatcherTimer? handoffTimer;
    event Action? HandoffExpired;
    internal Action<string> CopyRequest { get; set; } = Clipboard.SetText;
    internal Func<string> ReadReply { get; set; } = () => Clipboard.GetText();

    void RevokeHandoff()
    {
        handoffTimer?.Stop();
        handoffTimer = null;
        handoff?.Dispose();
        handoff = null;
        if (chatPipe != null) _ = chatPipe.DisposeAsync();
        chatPipe = null;
    }

    void StartHandoffTimer(ChatHandoff current)
    {
        handoffTimer = new DispatcherTimer { Interval = ChatHandoff.Lifetime };
        handoffTimer.Tick += (_, _) =>
        {
            if (handoff != current) return;
            RevokeHandoff();
            RefreshAgentBar();
            HandoffExpired?.Invoke();
        };
        handoffTimer.Start();
    }

    void AcceptHandoff(ChatHandoff source, InventoryReview result)
    {
        if (source != handoff || !result.Complete || catalog == null || analyzing != null) return;
        RevokeHandoff();
        review = result;
        analysisFailure = null;
        DisplayReview();
        Notice($"已收到对话建议，覆盖 {result.Covered:N0} 项。文件选择保持不变。");
    }

    void ShowHandoff()
    {
        if (catalog is not { Count: > 0 } snapshot || binding.Local || analyzing != null || review != null) return;
        var layout = Rows(0, 0, 0, -1);
        var note = T($"本次共 {snapshot.Count:N0} 项。选择一种方式，把请求粘贴到常用的助手。仅分享脱敏特征，不含文件名、路径和内容。",
            13, Sub, wrap: true);
        layout.Put(note.Space(bottom: 16));
        var methods = Cols(-1, 12, -1);
        var status = T("", 12.5, Sub, wrap: true);
        void Message(string text, bool warning = false)
        {
            status.Text = text;
            status.Foreground = Brush(warning ? Warning : Teal);
        }
        var submit = Button("粘贴并核对建议", null, "Solid", "\uE77F");
        var withdraw = Button("撤销请求", null, "Quiet");
        void Update()
        {
            submit.IsEnabled = withdraw.IsEnabled = handoff?.Active == true;
            RefreshAgentBar();
        }
        void Copy(bool local)
        {
            try
            {
                if (handoff?.Active != true || (local ? chatPipe?.Active != true : chatPipe != null))
                {
                    RevokeHandoff();
                    var current = handoff = new ChatHandoff(snapshot);
                    if (local)
                    {
                        chatPipe = new HandoffPipe(current, accepted =>
                            Dispatcher.InvokeAsync(() => AcceptHandoff(current, accepted)));
                    }
                    StartHandoffTimer(current);
                }
                var prompt = local ? chatPipe!.Invitation :
                    "请分析下方清单并只回复指定格式的 JSON，供 MingCleanUp 导入。\n" + handoff.Request();
                CopyRequest(prompt);
                Message(local ? "已复制本机请求。发给本机助手后请保持应用打开，建议会自动显示。" :
                    "已复制脱敏清单。粘贴到对话后，请复制助手的完整回复，再点「粘贴并核对建议」。");
            }
            catch (Exception)
            {
                RevokeHandoff();
                Message("无法生成或复制请求，请检查剪贴板，或改用另一种方式。", true);
            }
            Update();
        }

        static Border Method(string title, string body, Button action)
        {
            var content = Rows(0, -1, 0);
            content.Put(T(title, 15, Ink, true));
            content.Put(T(body, 12.5, Sub, wrap: true).Space(0, 8, 0, 13), 0, 1);
            content.Put(action, 0, 2);
            return Box(content, Paper, 11, 16, true);
        }
        methods.Put(Method("本机助手", "适合能在此电脑运行命令的助手。它能按需查明细并直接交回建议。",
            Button("复制本机请求", () => Copy(true), "Action", "\uE8C8")));
        methods.Put(Method("网页或手机助手", "适合普通聊天窗口。复制清单给助手，再把它的完整回复带回来。",
            Button("复制脱敏清单", () => Copy(false), "Action", "\uE8C8")), 2);
        layout.Put(methods, 0, 1);
        var controls = Cols(-1, 0, 0);
        controls.Put(T("接收建议", 15, Ink, true));
        controls.Put(withdraw.Space(right: 8), 1);
        controls.Put(submit, 2);
        layout.Put(controls.Space(top: 20, bottom: 10), 0, 2);
        layout.Put(Scroll(Stack(status, T("请求 30 分钟内有效。切换方式、重新扫描或关闭应用后旧请求失效。导入建议不会勾选、隔离或删除文件。",
            12.5, Muted, wrap: true).Space(top: 12))), 0, 3);
        withdraw.Click += (_, _) =>
        {
            RevokeHandoff();
            Message("请求已撤销。已复制或发出的内容无法撤回。");
            Update();
        };
        submit.Click += (_, _) =>
        {
            if (handoff == null) return;
            try
            {
                var source = handoff;
                var accepted = source.Submit(ReadReply());
                AcceptHandoff(source, accepted);
            }
            catch (AnalysisException error) { Message(error.Message, true); }
            catch (Exception) { Message("无法读取回复。请复制助手的完整 JSON 再试。", true); }
            Update();
        };
        Update();
        if (handoff?.Active == true) Message("当前请求仍然有效，可等待本机助手交回或粘贴完整回复。");
        else status.Text = "当前还没有发出的请求。";
        void CloseOnSuccess() { if (review != null) Window.GetWindow(layout)?.Close(); }
        void Expired()
        {
            Update();
            Message("请求已过期，可重新复制。", true);
        }
        HandoffExpired += Expired;
        AdviceChanged += CloseOnSuccess;
        try { OpenPanel("交给对话", layout, minWidth: 565, height: 505); }
        finally { AdviceChanged -= CloseOnSuccess; HandoffExpired -= Expired; }
    }
}
