using System.IO;
using System.Windows;
using System.Windows.Controls;
using MingCleanUp.Core;
using MingCleanUp.Review;
using MingCleanUp.Services;
using static MingCleanUp.Visuals;

namespace MingCleanUp;

public partial class MainWindow
{
    readonly Func<IEnumerable<string>, IEnumerable<PreviewManifest>, VaultService> createService;

    string[] ProtectionPaths() => settings.Exclusions(store).Concat(settings.Published).ToArray();
    VaultService Vault() => createService(ProtectionPaths(), settings.Approved);

    (TextBlock Detail, ProgressBar Bar) OperationView(CancellationTokenSource source, string text, int total)
    {
        Tools.Children.Clear();
        Body.Children.Clear();
        var cancel = Button(modifying ? "停止后续操作" : "取消", () => source.Cancel());
        Tools.Children.Add(cancel);
        var heading = T(text, 16, Ink, true, true);
        var detail = T("", 12.5, Sub, wrap: true);
        var bar = new ProgressBar { Minimum = 0, Maximum = Math.Max(total, 1), IsIndeterminate = total <= 1, Height = 5,
            Foreground = Brush(Green), Background = Brush("#EFF2F5"), BorderThickness = new Thickness(0) };
        var field = Stack(Mascot(82).Space(bottom: 20), heading, bar.Space(0, 18, 0, 15), detail);
        field.VerticalAlignment = VerticalAlignment.Center;
        field.MaxWidth = 500;
        heading.TextAlignment = detail.TextAlignment = TextAlignment.Center;
        Body.Children.Add(Box(field, Paper, 14, 22, true));
        return (detail, bar);
    }

    async Task ReviewSelected(Pick? only = null)
    {
        if (op != null || report == null || only == null && selected.Count == 0) return;
        var scan = report;
        Pick[] picks = only == null ? selected.Values.ToArray() : [only];
        var hidden = picks.Where(p => only == null && !visible.Contains(p.File.Path)).Select(p => p.File.Path).ToHashSet(StringComparer.OrdinalIgnoreCase);
        int others = only == null ? 0 : selected.Keys.Count(p => !p.Equals(only.File.Path, StringComparison.OrdinalIgnoreCase));
        var paths = ProtectionPaths();
        var source = Begin("正在复核", "核验原件、保留件和重建输入，可随时取消。");
        var (detail, bar) = OperationView(source, $"正在核对 {picks.Length:N0} 份文件", picks.Length);
        var progress = new Progress<int>(count =>
        {
            if (op != source) return;
            detail.Text = $"已核验 {count:N0} / {picks.Length:N0} 项";
            bar.Value = count;
        });
        bool submitted = false;
        var previous = page;
        try
        {
            var service = Vault();
            var plan = await Task.Run(() => ReviewPlan.Build(scan, picks, paths, source.Token, progress));
            source.Token.ThrowIfCancellationRequested();
            var items = plan.Items.Select(x => new ReviewRow(x.Id, x.Source.Path, x.Source.Stamp.Size,
                x.Finding.Label + "\n" + x.Finding.Reason +
                (advice.TryGetValue(x.Source.Path, out var a) ? $"\n{a.Provider} {TierName(a.Tier)}    {a.Reason}" : "") +
                (others > 0 ? $"\n只处理这一份。执行后另外 {others} 项勾选会清空，文件留在原处。" : ""),
                x.Keeper?.Path ?? "", hidden.Contains(x.Source.Path), x.Finding.IsPersonal)).ToArray();
            var review = new ReviewDialog(items, store.DirectoryPath, isolationFolder: service.ArchiveDirectory(scan.Root)) { Owner = this };
            if (review.ShowDialog() != true) return;
            bool isolate = review.UseIsolation;
            var ids = review.ConfirmedIds;
            submitted = true;
            await ExecuteFiles(source, isolate ? "移入隔离区" : "直接永久删除", ids.Count,
                (updates, token) => isolate ? service.Isolate(plan, ids, updates, token)
                    : service.DeletePermanently(plan, ids, updates, token),
                isolate ? ViewId.Vault : ViewId.Home, isolate);
        }
        catch (OperationCanceledException) { Notice("复核已取消"); }
        catch (Exception ex) { Error(ex); }
        finally
        {
            if (op != null)
            {
                if (submitted) InvalidateReport();
                Finish(submitted ? ViewId.Vault : previous);
            }
        }
    }

    async Task ExecuteFiles(CancellationTokenSource source, string action, int count,
        Func<IProgress<WorkProgress>, CancellationToken, BatchResult> work, ViewId after, bool isolate = false)
    {
        modifying = true;
        Heading.Text = action;
        Synopsis.Text = "停止后续操作会保留已完成的结果。";
        var (detail, bar) = OperationView(source, $"正在处理 {count:N0} 项", count);
        var updates = new Progress<WorkProgress>(p =>
        {
            if (op != source) return;
            bar.Value = p.Count;
            detail.Text = $"{p.Count:N0} / {p.Total:N0}    {p.Path}";
        });
        BatchResult result;
        try
        {
            result = await Task.Run(() => work(updates, source.Token));
        }
        catch (OperationCanceledException) { Notice("已停止后续操作"); return; }
        catch (Exception ex)
        {
            after = ViewId.Vault;
            Error(ex);
            Notice("操作已停止，请检查隔离区的操作记录");
            return;
        }
        finally
        {
            InvalidateReport();
            Finish(after);
        }
        ShowOutcome(action, result, isolate);
    }

    void ShowOutcome(string action, BatchResult result, bool isolated)
    {
        int failed = result.Items.Count - result.Completed;
        var footer = isolated ? "移入同卷隔离区释放 0 B，可在隔离区恢复或单独清除。" :
            action == "恢复文件" ? "恢复操作不会覆盖已有文件。" :
            result.AvailableChange is long delta ? $"磁盘可用空间净变化    {Bytes(delta, true)}    计入同期其他磁盘活动" :
            "本次未能读取磁盘可用空间变化。";
        var panel = Rows(0, 0, -1);
        panel.Put(H(T($"成功 {result.Completed:N0} 项", 16, Teal, true), T($"未完成 {failed:N0} 项", 15,
            failed == 0 ? Sub : Warning, true).Space(24)));
        panel.Put(T(footer, 13, Sub, wrap: true).Space(0, 12, 0, 18), 0, 1);
        var details = string.Join("\r\n\r\n", result.Items.OrderBy(x => x.Success).Select(x =>
            (x.Success ? "成功" : "未完成") + "    " + x.Path + "\r\n" + x.Message));
        panel.Put(new TextBox
        {
            Text = details, IsReadOnly = true, TextWrapping = TextWrapping.Wrap, BorderBrush = Brush(Edge),
            Padding = new Thickness(10), VerticalScrollBarVisibility = ScrollBarVisibility.Auto
        }, 0, 2);
        OpenPanel(action + "结果", panel);
    }

    async Task Reconcile(bool includeUnknown)
    {
        if (op != null) return;
        var service = Vault();
        Begin("正在核对文件状态", "只核对上次中断的记录，不会继续移动或删除文件。", true);
        Body.Children.Add(Box(T("正在确认原位置与隔离位置…", 14, Sub), Paper, 14, 24, true));
        try
        {
            int count = await Task.Run(() => service.Reconcile(includeUnknown));
            Notice($"已核对 {count:N0} 条记录，未继续执行中断的操作");
        }
        catch (Exception error) { Error(error); }
        finally { Finish(ViewId.Vault); }
    }

    async Task Restore(Receipt receipt, bool alternate)
    {
        if (op != null || !ClearApproval()) return;
        string? other = null;
        try
        {
            if (alternate)
            {
                var save = new Microsoft.Win32.SaveFileDialog
                {
                    Title = "恢复到同一磁盘的空闲位置",
                    InitialDirectory = Path.GetDirectoryName(receipt.Source.Path),
                    FileName = Path.GetFileName(receipt.Source.Path),
                    AddExtension = false, OverwritePrompt = false, CheckPathExists = true
                };
                if (save.ShowDialog(this) != true) return;
                other = save.FileName;
                if (Path.GetExtension(other).ToLowerInvariant() != Path.GetExtension(receipt.Source.Path).ToLowerInvariant())
                    throw new IOException("另存时请保留原扩展名");
            }
            string target = other ?? receipt.Source.Path;
            if (File.Exists(target) || Directory.Exists(target))
            {
                Notice("已存在同名项目。请用「另存恢复」选择新名称");
                return;
            }
            if (!Directory.Exists(Path.GetDirectoryName(target)))
            {
                Notice("原目录不存在，请另存恢复到同盘目录");
                return;
            }
            var service = Vault();
            var source = Begin("恢复文件", "重新核验隔离件和目标目录。", true);
            await ExecuteFiles(source, "恢复文件", 1, (_, token) => service.Restore(receipt, other, token), ViewId.Vault);
        }
        catch (Exception error) { Error(error); }
    }

    async Task Purge(Receipt[] entries)
    {
        if (op != null || entries.Length == 0 || !ClearApproval()) return;
        try
        {
            var service = Vault();
            var rows = entries.Select(x => new ReviewRow(x.Id, x.Source.Path, x.Source.Stamp.Size,
                $"{x.Label}\n隔离位置    {service.ArchivePath(x)}", x.Keeper?.Path ?? "", false, x.Personal)).ToArray();
            var review = new ReviewDialog(rows, store.DirectoryPath, true) { Owner = this };
            if (review.ShowDialog() != true) return;
            var ids = review.ConfirmedIds;
            var source = Begin("永久清除", "重新核验隔离件和所有保留依据。", true);
            await ExecuteFiles(source, "清除隔离件", ids.Count,
                (progress, token) => service.Purge(entries, ids, progress, token), ViewId.Vault);
        }
        catch (Exception ex) { Error(ex); }
    }
}
