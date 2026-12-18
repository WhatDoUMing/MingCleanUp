using System.IO;
using System.Windows;
using System.Windows.Controls;
using MingCleanUp.Core;
using MingCleanUp.Services;
using MingCleanUp.Review;

namespace MingCleanUp.UiTests;

internal static partial class Program
{
    static void Later(Action act) => window.Dispatcher.InvokeAsync(act);
    static async Task<Window> Dialog(string name)
    {
        Window? dialog = null;
        await Until(() =>
        {
            dialog = Application.Current.Windows.Cast<Window>().FirstOrDefault(x => x.IsVisible && x.Title == name);
            return dialog != null;
        });
        dialog!.UpdateLayout();
        return dialog;
    }

    static Button Control(Window dialog, string name) => (Button)dialog.FindName(name);
    static CheckBox Option(Window dialog, string name) => (CheckBox)dialog.FindName(name);

    static async Task FinishDialog(string title, string expected)
    {
        var result = await Dialog(title);
        Check(Children<TextBlock>(result).Any(x => x.Text.Contains(expected)) &&
            Children<TextBlock>(result).Any(x => x.Text.Contains("成功 1 项")), title + " reports actual operation");
        result.Close();
        await Idle();
    }

    static async Task WithdrawAndRestore(LocalStore store, string root, string project)
    {
        var note = Path.Combine(root, "个人资料", "课程笔记.txt");
        var preview = Path.Combine(project, "output", "v3", "预览图.png");
        var original = FileProof.Read(note);
        var service = new VaultService(store, [], null, Path.Combine(root, ".MingCleanUp.Vault", "合成隔离区"));
        var preference = new ReviewPreferenceStore(store.DirectoryPath);
        Later(() => Click("复核清单"));
        var popup = await Dialog("复核所选文件");
        var review = (ReviewDialog)popup;
        Check(review.UseIsolation && !review.RememberChoice, "fresh UI defaults to isolate without remembering");
        Check(((TextBox)popup.FindName("SourcePath")).Text == preview, "filtered item first in actual review");
        var list = (ListBox)popup.FindName("ReviewList");
        var content = (FrameworkElement)review.Content;
        var capture = new System.Windows.Media.Imaging.RenderTargetBitmap((int)content.ActualWidth, (int)content.ActualHeight,
            96, 96, System.Windows.Media.PixelFormats.Pbgra32);
        capture.Render(content);
        Write(capture, Path.Combine(output, "review.png"));
        var boxes = Children<CheckBox>(list).ToArray();
        Check(boxes.Length == 2 && boxes.All(x => x.IsChecked == true), "review shows exactly the two approved items");
        boxes[0].SetCurrentValue(CheckBox.IsCheckedProperty, false);
        Option(review, "RememberOption").SetCurrentValue(CheckBox.IsCheckedProperty, true);
        await Idle();
        Click(Control(popup, "ConfirmButton"));
        await FinishDialog("移入隔离区结果", "释放 0 B");
        Check(preference.Read() == true && File.Exists(preview) && !File.Exists(note)
            && service.Records().Single().InVault, "hidden withdrawal never moved and preference saved");
        await Capture("vault");
        Click("恢复到原位置");
        await FinishDialog("恢复文件结果", "不会覆盖");
        Check(FileProof.Read(note) == original && service.Records().Single().State == Step.Restored, "exact restore through the UI");
    }

    static async Task VerifyBatch(string project)
    {
        var settings = Read<Workspace>("settings");
        var input = Path.Combine(project, "assets", "monthly.csv");
        var records = Directory.GetFiles(Path.Combine(project, "output"), "*.png", SearchOption.AllDirectories)
            .Select(path => new PreviewRecord(Path.GetRelativePath(project, path), FileProof.Read(path).Digest,
                [new PreviewInput("assets/monthly.csv", FileProof.Read(input).Digest)])).ToArray();
        settings.Approved = [new PreviewManifest(1, project, records)];
        settings.Deep = true;
        await window.Scan();
        await Idle();
        Click("Agent 迭代");
        var list = Read<ListBox>("rows");
        list.SelectedItem = list.Items.Cast<MainWindow.ResultLine>().Single(x => x.File.Path.Contains("v12\\"));
        window.UpdateLayout();
        Click("将这份设为保留件");
        await Until(() => Read<ListBox?>("rows") != null);
        var filter = Read<TextBox>("search");
        filter.Text = "v11\\";
        await Idle();
        var button = Read<Button>("multi");
        var picks = Read<Dictionary<string, Pick>>("selected");
        Check(button.IsVisible && picks.Count == 0, "trusted evidence only enables opt-in batch");
        Click(button);
        Check(picks.Count == 1 && picks.Single().Key.Contains("v11\\"), "visible subset only");
        Click("清空选择");
        filter.Text = "";
        await Idle();
        Click(button);
        Check(picks.Count == 10 && picks.Keys.All(x => !x.Contains("v7\\") && !x.Contains("v12\\") && !x.EndsWith(".psd")),
            "only ten proven previews, excludes retained, published and unique source");
        var plan = ReviewPlan.Build(Read<ScanReport>("report"), picks.Values, []);
        Check(plan.Items.All(p => p.Inputs.Single().Path == input && p.Keeper!.Path.Contains("v12\\")),
            "batch binds keeper and rebuilding input for all ten files");
        Click("清空选择");
        Click("闲置资料");
        Click("所有大小");
        await Idle();
        var menu = PresentationSource.CurrentSources.OfType<PresentationSource>().Select(x => x.RootVisual)
            .Where(x => x != null).SelectMany(x => Children<ContextMenu>(x!)).FirstOrDefault(x => x.IsOpen);
        if (menu == null) throw new InvalidOperationException("Size filter menu unavailable");
        ((MenuItem)menu.Items[1]).RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        menu.IsOpen = false;
        await Idle();
        Check(Read<ListBox>("rows").Items.Count == 0, "minimum-size filter hides small personal file");
    }

    static async Task PermanentWorkflow(string root, string project, LocalStore store)
    {
        string cached = Path.Combine(project, "__pycache__", "analysis.cpython-312.pyc");
        var preference = new ReviewPreferenceStore(store.DirectoryPath);
        Click("缓存与残留");
        Click("加入本次清单");
        Later(() => Click("复核清单"));
        var review = (ReviewDialog)await Dialog("复核所选文件");
        Check(review.UseIsolation && review.RememberChoice, "remembered isolation pre-filled on next operation");
        Option(review, "IsolateOption").SetCurrentValue(CheckBox.IsCheckedProperty, false);
        Later(() => Click(Control(review, "ConfirmButton")));
        var warning = await Dialog("确认永久删除");
        Check(File.Exists(cached) && preference.Read() == true, "no early deletion or persistence");
        warning.Close();
        await Idle();
        Check(File.Exists(cached) && review.IsVisible, "cancelling second confirmation preserves original");
        Later(() => Click(Control(review, "ConfirmButton")));
        warning = await Dialog("确认永久删除");
        Click(Control(warning, "DeleteButton"));
        await FinishDialog("直接永久删除结果", "净变化");
        Check(!File.Exists(cached) && preference.Read() == false, "direct deletion and explicit memory confirmed");

        File.WriteAllBytes(cached, [31, 32]);
        await window.Scan();
        await Idle();
        Click("缓存与残留");
        Click("加入本次清单");
        Later(() => Click("复核清单"));
        review = (ReviewDialog)await Dialog("复核所选文件");
        Check(!review.UseIsolation && review.RememberChoice, "direct choice remembered");
        Later(() => Click(Control(review, "ConfirmButton")));
        warning = await Dialog("确认永久删除");
        Check(File.Exists(cached), "remembered permanent choice still asks every time");
        warning.Close();
        await Idle();
        Option(review, "IsolateOption").SetCurrentValue(CheckBox.IsCheckedProperty, true);
        Option(review, "RememberOption").SetCurrentValue(CheckBox.IsCheckedProperty, false);
        Click(Control(review, "ConfirmButton"));
        await FinishDialog("移入隔离区结果", "释放 0 B");
        Check(preference.Read() == null, "uncheck forgets prior preference on confirmation");
        var mark = Children<CheckBox>(window).Single(x => x.IsEnabled && x.IsVisible);
        mark.SetCurrentValue(CheckBox.IsCheckedProperty, true);
        await Idle();
        Later(() => Click("复核永久清除"));
        var purge = await Dialog("复核隔离条目");
        Check(!((FrameworkElement)purge.FindName("ChoiceControls")).IsVisible, "purge is a separate review");
        Later(() => Click(Control(purge, "ConfirmButton")));
        warning = await Dialog("确认永久清除");
        Click(Control(warning, "DeleteButton"));
        await FinishDialog("清除隔离件结果", "净变化");
        Check(store.List<Receipt>("receipts").Count(x => x.State == Step.Purged) == 1
            && File.Exists(Path.Combine(root, "个人资料", "课程笔记.txt")) && preference.Read() == null,
            "confirmed vault purge does not alter preferences or restored personal file");
    }
}
