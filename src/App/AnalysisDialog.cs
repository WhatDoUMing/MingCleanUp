using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using MingCleanUp.Services;
using static MingCleanUp.Visuals;

namespace MingCleanUp;

internal sealed class AnalysisDialog : Window
{
    internal AgentBinding Choice { get; private set; }

    internal AnalysisDialog(MainWindow owner, AgentBinding current, Func<AgentBinding, IAnalysisProvider> factory, bool hasScan)
    {
        Choice = current;
        Owner = owner;
        Title = "设置分析助手";
        Icon = owner.Icon;
        Background = Brush(Paper);
        FontFamily = owner.FontFamily;
        FontSize = 13;
        ShowInTaskbar = false;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        Width = Math.Min(618, owner.ActualWidth - 30);
        Height = Math.Min(552, owner.ActualHeight - 30);
        MinWidth = 485;
        MinHeight = 410;
        var root = Rows(0, -1, 0);
        Content = root.Space(25, 20, 25, 20);
        root.Put(T(Title, 21, Ink, true).Space(bottom: 12));

        var picker = new ComboBox { ItemsSource = AgentBinding.Options.Select(AgentBinding.Label).ToArray(),
            Padding = new Thickness(9, 7, 9, 7), SelectedIndex = Math.Max(0, Array.IndexOf(AgentBinding.Options, current.Agent)) };
        AutomationProperties.SetName(picker, "默认分析助手");
        var model = new TextBox { Padding = new Thickness(9, 6, 9, 6), MaxLength = 80 };
        AutomationProperties.SetName(model, "模型或接入点");
        var names = new CheckBox { Content = "后续扫描也允许发送文件名（可能包含个人信息）", VerticalContentAlignment = VerticalAlignment.Center };
        var fields = Cols(-1, 16, -1);
        var assistantField = fields.Put(Stack(T("默认助手", 13, Ink, true).Space(bottom: 7), picker));
        var modelField = fields.Put(Stack(T("模型或接入点", 13, Ink, true).Space(bottom: 7), model), 2);
        var hint = T("", 13, Sub, wrap: true);
        var status = T("", 12.5, Sub, wrap: true);
        var check = Button("检查配置", null);
        var connection = Cols(-1, 0);
        connection.Put(status.Space(right: 15));
        connection.Put(check, 1);
        var terms = Stack(
            T("扫描完成后自动分析", 15, Ink, true),
            T("助手可查询本次清单中所有未被排除的文件，包括未命中本地规则的文件。小清单逐项给出建议，大清单按同类给出建议，并可单独核对例外。", 13, Sub, wrap: true).Space(top: 7),
            T("只发送类型、大小、未修改天数、分组、版本等特征。完整路径和文件内容留在本机。调用会使用你的账户额度，助手无权操作文件。", 13, Sub, wrap: true).Space(top: 7),
            names.Space(top: 13));
        var note = T("", 12.5, Sub, wrap: true);
        root.Put(Scroll(Stack(fields.Space(top: 4), hint.Space(top: 10), connection.Space(top: 11),
            Divider().Space(0, 16, 0, 16), terms, note.Space(top: 15))), 0, 1);

        var cancel = Button("取消", Close);
        cancel.IsCancel = true;
        var apply = Button("同意并启用", null, "Solid");
        void Accept(AgentBinding choice) { Choice = choice; DialogResult = true; }
        var local = Button("仅本地扫描", () => Accept(new("local")), "Quiet");
        var chat = Button("使用对话分析", () => Accept(new("chat", ChatSource: AgentBinding.Options[picker.SelectedIndex])), "Quiet");
        var buttons = Cols(0, 0, -1, 0, 0);
        buttons.Put(local);
        buttons.Put(chat, 1);
        buttons.Put(cancel, 3);
        buttons.Put(apply.Space(left: 10), 4);
        root.Put(buttons.Space(top: 14), 0, 2);

        string Id() => AgentBinding.Options[picker.SelectedIndex];
        AgentBinding Requested() => Id() switch
        {
            "local" => new("local"),
            "chat" => new("chat", ChatSource: current.ChatSource),
            _ => new(Id(), model.Text.Trim(), names.IsChecked == true, true)
        };
        int version = 0;
        var lifetime = new CancellationTokenSource();
        Closed += (_, _) => { version++; lifetime.Cancel(); lifetime.Dispose(); };
        async Task Verify(bool save)
        {
            int request = ++version;
            var selected = Requested();
            try
            {
                selected.Validate();
                if (!selected.Background) { if (save) Accept(selected); return; }
                check.IsEnabled = apply.IsEnabled = false;
                status.Text = "正在检查本机配置…";
                status.Foreground = Brush(Sub);
                var token = lifetime.Token;
                var answer = await Task.Run(() => factory(selected).CheckAsync(token), token);
                if (version != request) return;
                status.Text = answer.Available ? answer.Message : answer.Message + " 也可改用对话分析。";
                status.ToolTip = answer.Executable;
                status.Foreground = Brush(answer.Available ? Teal : Warning);
                if (save && answer.Available && selected == Requested()) Accept(selected);
            }
            catch (Exception e)
            {
                if (version != request) return;
                status.Text = e is ArgumentException ? e.Message : "无法检查该助手，请检查安装和登录。";
                status.Foreground = Brush(Warning);
            }
            finally { if (request == version) check.IsEnabled = apply.IsEnabled = true; }
        }
        check.Click += async (_, _) => await Verify(false);
        apply.Click += async (_, _) => await Verify(true);

        void ClearStatus()
        {
            version++;
            check.IsEnabled = apply.IsEnabled = true;
            status.Foreground = Brush(Sub);
            status.Text = "检查配置不会发送文件信息。";
            status.ToolTip = null;
        }
        void Select()
        {
            ClearStatus();
            string id = Id();
            bool offline = id is "local" or "chat";
            model.IsEnabled = !offline;
            modelField.Visibility = offline ? Visibility.Collapsed : Visibility.Visible;
            Grid.SetColumnSpan(assistantField, offline ? 3 : 1);
            Height = Math.Min(offline ? 410 : 552, owner.ActualHeight - 30);
            model.Text = id == current.Agent ? current.Model : "";
            names.IsChecked = id == current.Agent && current.IncludeNames;
            connection.Visibility = terms.Visibility = chat.Visibility = offline ? Visibility.Collapsed : Visibility.Visible;
            local.Visibility = id == "local" ? Visibility.Collapsed : Visibility.Visible;
            hint.Text = id switch
            {
                "doubao" => "使用火山方舟 ARK_API_KEY。填写支持工具调用的模型或接入点 ID，留空使用 ARK_MODEL_ID。",
                "dsh" => "使用本机 DSH、Node.js 和 DEEPSEEK_API_KEY。模型可留空，桌面登录不用于后台分析。",
                "local" => "只在本机扫描和查看完整清单。不会将文件信息发送给任何助手。",
                "chat" => "无需 API Key。扫描后点击「交给对话」，把请求粘贴到常用的助手。本机助手可将建议直接交回，网页助手可通过复制回复导入。只在你主动分享时提供脱敏特征。",
                _ => "使用本机已登录的 Codex CLI。模型可留空，使用 Codex 默认模型。"
            };
            apply.Content = offline ? "保存" : "同意并启用";
            AutomationProperties.SetName(apply, apply.Content.ToString());
            note.Text = offline ? "以后可以随时切换助手。" : hasScan ?
                "保存后立即分析本次清单，以后扫描沿用此设置。" : "保存后每次扫描沿用此设置，可随时切换或关闭。";
        }
        model.TextChanged += (_, _) => ClearStatus();
        picker.SelectionChanged += (_, _) => Select();
        Select();
    }
}
