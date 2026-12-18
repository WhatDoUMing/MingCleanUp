using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using MingCleanUp.Core;
using MingCleanUp.Review;
using MingCleanUp.Services;
using Microsoft.Win32;
using static MingCleanUp.Visuals;

namespace MingCleanUp;

public partial class MainWindow
{
    void Locate(string path)
    {
        try
        {
            var full = DiskGuard.Normalize(path);
            var folder = Directory.Exists(full);
            using var guard = DiskGuard.PinDirectory(folder ? full : Path.GetDirectoryName(full)!);
            if (!folder) _ = DiskGuard.Inspect(full);
            var start = new ProcessStartInfo(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe"))
            {
                UseShellExecute = false,
                Arguments = folder ? $"\"{full}\"" : $"/select,\"{full}\""
            };
            Process.Start(start)?.Dispose();
        }
        catch (Exception ex) { Error(ex); }
    }

    bool SaveOptions()
    {
        try { settings.Save(store); return true; }
        catch (Exception ex) { Error(ex); return false; }
    }

    static Grid Setting(string title, string caption, FrameworkElement control)
    {
        var row = Cols(-1, 0);
        var left = Stack(T(title, 14, Ink, true), T(caption, 12.5, Sub, wrap: true).Space(top: 5));
        left.VerticalAlignment = VerticalAlignment.Center;
        row.Put(left.Space(0, 12, 30, 12));
        row.Put(control, 1);
        return row;
    }

    static Border GroupBox(string title, params UIElement[] entries)
    {
        var panel = Stack(T(title, 16.5, Ink, true).Space(bottom: 6));
        for (int i = 0; i < entries.Length; i++)
        {
            if (i > 0) panel.Children.Add(Divider());
            panel.Children.Add(entries[i]);
        }
        var box = Box(panel, Paper, 13, 19, true);
        box.Padding = new Thickness(20, 18, 20, 8);
        return box.Space(bottom: 16);
    }

    static Grid ConnectionRow(TextBlock status, Button check)
    {
        var line = Cols(-1, 0);
        line.Put(status.Space(0, 12, 20, 12));
        line.Put(check.Space(0, 8, 0, 8), 1);
        return line;
    }

    void Configure()
    {
        Synopsis.Text = "扫描与记录保存在本机。只有确认发送后才会请求 AI 分析。";
        var model = new TextBox { Text = settings.CodexModel, Width = 192, MaxLength = 80, Padding = new Thickness(8) };
        System.Windows.Automation.AutomationProperties.SetName(model, "Codex 模型");
        var connection = T("使用本机已登录的 Codex，检查时不发送文件信息。", 12.5, Sub, wrap: true);
        var check = Button("检查登录", null);
        check.Click += async (_, _) =>
        {
            check.IsEnabled = false;
            connection.Text = "正在检查 Codex…";
            try
            {
                var provider = createAnalysis(model.Text.Trim());
                var status = await Task.Run(() => provider.CheckAsync(default));
                connection.Text = status.Message;
                connection.ToolTip = status.Executable;
                connection.Foreground = Brush(status.Available ? Teal : Warning);
            }
            catch { connection.Text = "暂时无法检查 Codex，请检查安装。"; }
            finally { check.IsEnabled = true; }
        };
        var idle = new TextBox { Text = settings.IdleDays.ToString(), Width = 86, Padding = new Thickness(8), FontSize = 14 };
        var size = new TextBox { Text = settings.LargeMiB.ToString(), Width = 86, Padding = new Thickness(8), FontSize = 14 };
        var deep = new CheckBox { IsChecked = settings.Deep, Content = "启用内容核验", VerticalAlignment = VerticalAlignment.Center };
        var pref = new ReviewPreferenceStore(store.DirectoryPath);
        void ClearMode()
        {
            if (!pref.TryUpdate(null)) { Notice("无法清空偏好，请检查本地权限"); return; }
            Navigate(ViewId.Settings);
            Notice("下次复核默认勾选移入隔离区");
        }
        var saved = pref.Read();
        var forget = Button("清除记忆", ClearMode);
        forget.IsEnabled = saved.HasValue;
        void Apply()
        {
            if (!int.TryParse(idle.Text, out int days) || days < 1 || days > 36500 ||
                !int.TryParse(size.Text, out int mib) || mib < 1 || mib > 1024000)
            {
                Notice("闲置天数可填 1 至 36500，大文件起点可填 1 至 1024000 MiB");
                return;
            }
            if (!CodexProvider.ValidModel(model.Text.Trim())) { Notice("请填写有效的模型名称，或留空使用默认模型"); return; }
            settings.CodexModel = model.Text.Trim();
            (settings.IdleDays, settings.LargeMiB, settings.Deep) = (days, mib, deep.IsChecked == true);
            if (SaveOptions()) { Navigate(ViewId.Home); Notice("设置已保存，下次扫描时生效"); }
        }
        Tools.Children.Add(Button("保存设置", Apply, "Solid", "\uE74E"));
        var list = Stack(GroupBox("分析范围",
            Setting("闲置资料", "按最后修改日期筛选，不推断实际使用频率。", H(idle, T("天", 13).Space(9))),
            Setting("大文件起点", "用于筛选大型文件和工程。", H(size, T("MiB", 13).Space(9))),
            Setting("核对重复文件和生成记录", "额外读取候选文件内容。只有内容完整核验一致才认定为重复。", deep)),
            GroupBox("AI 分析",
            Setting("Codex 模型", "留空使用 Codex 默认模型。分析按批次调用，可能消耗账户额度。", model),
            ConnectionRow(connection, check)),
            GroupBox("处置偏好",
            Setting("记住我的选择", saved switch
            {
                true => "当前记住了「移入隔离区」。仍需逐批复核。",
                false => "当前记住了「直接永久删除」。每批仍需再次明确确认。",
                null => "尚未记住。每次复核时默认勾选「移入隔离区」。"
            }, forget),
            Setting("保护清单", "排除已指定的路径，锁定发布件和要保留的文件。", Button("查看清单", () => Navigate(ViewId.Protected)))));

        var manifests = new List<UIElement>
        {
            Setting("手动导入可信清单", "只导入你信任的本地 JSON。核验通过前，预览稿只能逐份确认。", Button("导入清单", ImportManifest))
        };
        foreach (var manifest in settings.Approved)
        {
            manifests.Add(Setting(manifest.ProjectRoot, $"{manifest.Previews.Count:N0} 份预览，本地核对 SHA-256 与重建输入。",
                Button("撤销信任", () =>
                {
                    if (!ClearApproval()) return;
                    settings.Approved.Remove(manifest);
                    SaveOptions(); InvalidateReport(); Navigate(ViewId.Settings);
                })));
        }
        list.Children.Add(GroupBox("Agent 生成记录", manifests.ToArray()));
        Body.Children.Add(Scroll(list));
    }

    void ImportManifest()
    {
        var dialog = new OpenFileDialog { Title = "选择你已核实来源的生成清单", Filter = "JSON 清单|*.json", CheckFileExists = true };
        if (dialog.ShowDialog(this) != true) return;
        try
        {
            var manifest = settings.LoadManifest(dialog.FileName);
            var names = string.Join("\n", manifest.Previews.Take(4).Select(x => x.RelativePath));
            if (!Ask("确认生成记录的来源",
                $"工程    {manifest.ProjectRoot}\n共 {manifest.Previews.Count:N0} 份预览\n\n{names}\n\n只有在你确认这些是可重建的预览时才继续。程序会替换同一工程的旧清单，下一次扫描时核验。") || !ClearApproval())
                return;
            settings.Approved.RemoveAll(m => m.ProjectRoot.Equals(manifest.ProjectRoot, StringComparison.OrdinalIgnoreCase));
            settings.Approved.Add(manifest);
            settings.Deep = true;
            if (SaveOptions()) { InvalidateReport(); Navigate(ViewId.Settings); Notice("已启用内容核验，请重新扫描"); }
        }
        catch (Exception ex) { Error(ex); }
    }

    void ProtectionPage()
    {
        Synopsis.Text = "保留的文件不能加入任何清理清单，排除的目录不会继续扫描。";
        Tools.Children.Add(Button("添加保护目录", () =>
        {
            var picker = new OpenFolderDialog { Title = "选择无需扫描和处置的目录", InitialDirectory = settings.Root };
            if (picker.ShowDialog(this) == true) Protect(picker.FolderName, false);
        }, "Solid", "\uE710"));
        var rows = new List<UIElement>();
        foreach (var path in settings.Protected.Concat(settings.Published).Distinct(StringComparer.OrdinalIgnoreCase))
        {
            var item = path;
            var caption = settings.Published.Contains(item) ? "保留文件" : "排除目录";
            rows.Add(Setting(caption, item, Button("解除保护", () =>
            {
                if (!Ask("解除保护", $"解除对以下路径的保护？\n\n{item}\n\n下次扫描才会重新判定。") || !ClearApproval()) return;
                settings.Protected.Remove(item);
                settings.Published.Remove(item);
                SaveOptions();
                InvalidateReport();
                Navigate(ViewId.Protected);
            })));
        }
        if (rows.Count == 0) rows.Add(T("尚未添加。也可以在结果中把单个文件标为保留件。", 13, Sub, wrap: true).Space(0,12,0,18));
        var info = Stack(GroupBox($"手动保护    {rows.Count(x => x is Grid)}", rows.ToArray()),
            GroupBox("内置保护",
            Setting("原始工程与备份", "已识别的源码、发布件、存档及受保护的数据位置只供查看。", Tag("始终保护")),
            Setting("系统与关联文件", "不跟随目录联接，不处理多硬链接、附加数据流或无法核实的文件。", Tag("始终保护")),
            Setting("运行数据", "本程序、隔离区及本地记录都不进入候选清单。", Tag("始终保护"))));
        Body.Children.Add(Scroll(info));
    }

    void Protect(string path, bool file)
    {
        try
        {
            string canonical = DiskGuard.Normalize(path);
            if (file)
            {
                if (!settings.Published.Contains(canonical, StringComparer.OrdinalIgnoreCase)) settings.Published.Add(canonical);
                selected.Remove(canonical);
                advice.Remove(canonical);
            }
            else
            {
                using var pin = DiskGuard.PinDirectory(canonical);
                if (settings.Protected.Contains(canonical, StringComparer.OrdinalIgnoreCase)) { Notice("该路径已在保护清单中"); return; }
                if (!ClearApproval()) return;
                settings.Protected.Add(canonical);
                InvalidateReport();
            }
            if (SaveOptions()) { Navigate(page, false); Notice("已加入保护清单"); }
        }
        catch (Exception ex) { Error(ex); }
    }
}
