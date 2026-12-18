using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using MingCleanUp.Core;
using MingCleanUp.Services;
using static MingCleanUp.Visuals;

namespace MingCleanUp;

internal sealed class AnalysisDialog : Window
{
    internal AgentEntry[] Plan { get; private set; } = [];

    internal AnalysisDialog(MainWindow owner, IAnalysisProvider provider, string scope, IReadOnlyList<Finding> candidates,
        IReadOnlyList<Finding> report, IReadOnlyDictionary<string, Finding> keepers)
    {
        Owner = owner;
        Title = "AI 分析";
        Icon = owner.Icon;
        Background = Brush(Paper);
        FontFamily = owner.FontFamily;
        FontSize = 13;
        ShowInTaskbar = false;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        Width = Math.Min(696, owner.ActualWidth - 40);
        Height = Math.Min(604, owner.ActualHeight - 30);
        MinWidth = 530;
        MinHeight = 485;
        var root = Rows(0, 0, 0, 0, -1, 0, 0);
        Content = root.Space(24, 20, 24, 20);
        var head = Cols(-1, 0);
        head.Put(T(provider.Name + " 分析", 21, Ink, true));
        head.Put(Tag("仅提供建议", Blue, Sky), 1);
        root.Put(head);
        root.Put(T("确认后将向 " + provider.Name + " 发送类型、大小、未修改天数、版本编号、分组及本地判定等信息。不会发送完整路径或文件内容。分析会使用你的账户额度。",
            13, Sub, wrap: true).Space(top: 10, bottom: 13), 0, 1);
        var top = Cols(-1, 0, 0);
        top.Put(T(scope, 13, Ink, true));
        var limits = new[] { AgentPlan.BatchSize, AgentPlan.BatchSize * 3, AgentPlan.MaxItems }
            .Select(n => Math.Min(n, candidates.Count)).Distinct().ToArray();
        var limit = new ComboBox
        {
            ItemsSource = limits.Select(n => $"{n} 项    {(n + AgentPlan.BatchSize - 1) / AgentPlan.BatchSize} 批").ToArray(),
            SelectedIndex = 0, IsEnabled = limits.Length > 1,
            Width = 115, Height = 33, VerticalContentAlignment = VerticalAlignment.Center
        };
        AutomationProperties.SetName(limit, "分析数量");
        top.Put(T("本次", 12.5, Sub).Space(12, 0, 10), 1);
        top.Put(limit, 2);
        root.Put(top, 0, 2);
        var names = new CheckBox { Content = "本次附带文件名", VerticalAlignment = VerticalAlignment.Center };
        var preview = new TextBox
        {
            IsReadOnly = true, Padding = new Thickness(12, 10, 12, 10), Background = Brush("#FAFBFD"),
            Foreground = Brush(Sub), FontSize = 12.5, TextWrapping = TextWrapping.Wrap, BorderThickness = new Thickness(0),
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto
        };
        AutomationProperties.SetName(preview, "分析预览");
        var previewHeader = Cols(-1, 0);
        var label = previewHeader.Put(T("本机清单", 12.5, Muted));
        var toggle = previewHeader.Put(Button("预览发送数据", null, "Quiet"), 1);
        root.Put(previewHeader.Space(0, 6, 0, 3), 0, 3);
        root.Put(Box(preview, "#FAFBFD", 8, 3, true), 0, 4);
        var options = Stack(names, T("文件名可能含私人信息。建议只对确有需要的项目开启。", 12, Muted, wrap: true).Space(top: 5));
        root.Put(options.Space(0, 13, 0, 16), 0, 5);
        var footer = Cols(-1, 0, 0);
        var state = footer.Put(T("正在检查登录…", 12.5, Sub, wrap: true).Space(right: 12));
        var cancel = footer.Put(Button("取消", () => DialogResult = false), 1);
        cancel.IsCancel = true;
        var start = footer.Put(Button("发送并分析", () => DialogResult = true, "Solid").Space(10), 2);
        start.IsEnabled = false;
        root.Put(footer, 0, 6);

        static string DisplayName(Finding file)
        {
            string leaf = Path.GetFileName(file.Path);
            var dir = Path.GetFileName(Path.GetDirectoryName(file.Path));
            return string.IsNullOrEmpty(dir) ? leaf : Path.Combine(dir, leaf);
        }

        bool wire = false;
        void Display()
        {
            label.Text = wire ? "将发送的文件信息    JSON" : "本机清单    仅供核对";
            toggle.Content = wire ? "返回本机清单" : "预览发送数据";
            AutomationProperties.SetName(toggle, (string)toggle.Content);
            preview.Text = wire
                ? string.Join("\r\n\r\n", Plan.Chunk(AgentPlan.BatchSize)
                    .Select(batch => AgentProtocol.Payload(batch.Select(x => x.Facts).ToArray())))
                : string.Join("\r\n\r\n", Plan.Select(x =>
                    $"{x.Facts.Id}    {DisplayName(x.File)}    {Bytes(x.File.Size)}    {x.File.Label}"));
            preview.ScrollToHome();
        }
        void Update()
        {
            var files = candidates.Take(limits[limit.SelectedIndex]).ToArray();
            names.IsEnabled = files.Any(f => !f.IsDirectory && !AgentPlan.PrivateLocation(f));
            Plan = AgentPlan.Create(files, report, keepers, names.IsChecked == true, DateTime.UtcNow);
            Display();
        }
        names.Checked += (_, _) => Update();
        names.Unchecked += (_, _) => Update();
        limit.SelectionChanged += (_, _) => { if (limit.SelectedIndex >= 0) Update(); };
        toggle.Click += (_, _) => { wire = !wire; Display(); };
        Update();
        var source = new CancellationTokenSource();
        var token = source.Token;
        Closed += (_, _) => { source.Cancel(); source.Dispose(); };
        Loaded += async (_, _) =>
        {
            try
            {
                var check = await Task.Run(() => provider.CheckAsync(token), token);
                if (token.IsCancellationRequested) return;
                state.Text = check.Message;
                state.ToolTip = check.Executable;
                state.Foreground = Brush(check.Available ? Teal : Warning);
                start.IsEnabled = check.Available;
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { }
            catch { state.Text = "无法连接分析服务，请检查安装与登录状态。"; }
        };
    }
}
