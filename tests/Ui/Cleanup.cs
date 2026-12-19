using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using MingCleanUp.Core;
using MingCleanUp.Review;
using MingCleanUp.Services;

namespace MingCleanUp.UiTests;

internal static partial class Program
{
    static async Task CleanupWalkthrough(string root, InventoryDouble agent)
    {
        string FileAt(string relative, int size)
        {
            var path = Path.Combine(root, relative);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            using var stream = File.Create(path);
            stream.SetLength(size);
            return path;
        }
        const int mb = 1024 * 1024;
        const string chrome = @"Google\Chrome\User Data\Default\";
        const string game = @"Steam\steamapps\common\星海漫游\";
        var browser = FileAt(chrome + @"Cache\Cache_Data\0123456789abcdef_0", 12 * mb);
        var code = FileAt(chrome + @"Code Cache\js\f_0000af", 4 * mb);
        var firefox = FileAt(@"Mozilla\Firefox\Profiles\sample\cache2\entries\" + new string('F', 40), 2 * mb);
        var npm = FileAt(@"npm-cache\_cacache\content-v2\sha512\ab\cd\" + new string('a', 124), 6 * mb);
        var gpu = FileAt(game + @"GPUCache\data_0", 8 * mb);
        var gameCache = Path.Join(root, game, "GPUCache", "index.bin");
        var log = Path.Join(root, game, "Logs", "player.log");
        var ordinary = FileAt(@"下载\临时说明.txt", 320);
        File.WriteAllText(ordinary, "这是一份用于手动核对的普通资料。");
        var backup = FileAt(@"备份\重要文档.txt", 300);
        var saved = FileAt(game + @"Saves\GPUCache\data_0", mb);
        var hidden = FileAt(chrome + @"Cache\Cache_Data\f_abcdef", mb);
        File.SetAttributes(hidden, FileAttributes.Hidden);
        var temp = FileAt(@"下载\旧安装包.msi", 2012);
        var large = Path.Combine(root, "光盘镜像.iso");
        string[] expected = [browser, code, firefox, npm, gpu];
        var selections = Read<Dictionary<string, Pick>>("selected");
        MainWindow.ResultLine[] Lines() => Read<ListBox>("rows").Items.Cast<MainWindow.ResultLine>().ToArray();
        void Focus(string file)
        {
            var list = Read<ListBox>("rows");
            list.SelectedItem = Lines().Single(line => line.File.Path == file);
            list.ScrollIntoView(list.SelectedItem);
            window.UpdateLayout();
        }
        static bool Has(Window dialog, string label) =>
            Children<Button>(dialog).Any(b => b.IsVisible && AutomationProperties.GetName(b) == label);
        async Task<Window> SearchFor(string name)
        {
            Later(() => Click("查看全量清单"));
            var popup = await Dialog("全量清单");
            Children<TextBox>(popup).Single().Text = name;
            Click(ByName(popup, "搜索路径"));
            await Until(() => Children<ListBox>(popup).Single().Items.Count == 1);
            return popup;
        }
        static async Task<ReviewDialog> SingleReview(string path)
        {
            var dialog = (ReviewDialog)await Dialog("复核所选文件");
            Check(((TextBox)dialog.FindName("SourcePath")).Text == path &&
                ((ListBox)dialog.FindName("ReviewList")).Items.Count == 1, "single-file action contains only " + Path.GetFileName(path));
            return dialog;
        }

        window.Width = 1230;
        window.Height = 804;
        Click("空间概览");
        await SwitchTo("local");
        int before = agent.Calls;
        await window.Scan();
        await Idle();
        Check(Read<int>("recommendedCount") == expected.Length && Read<long>("recommendedBytes") == 32L * mb &&
            selections.Count == 0 && agent.Calls == before, "offline recommendation count and size exclude programs, saves, shader files, logs and protected files");
        await Capture("cleanup-overview");
        Click("查看清理建议");
        await Idle();
        Check(expected.ToHashSet().SetEquals(Lines().Select(r => r.File.Path)) &&
            Lines().All(r => r.CanToggle && r.State == "推荐清理"), "only reconstructible caches appear in the primary tab");
        await Capture("cleanup");
        window.Width = 902;
        window.Height = 615;
        await Capture("cleanup-narrow");
        Check(new[] { "推荐清理", "需要你决定", "建议保留", "所有大小", "清理所选", "勾选推荐项", "按来源筛选", "删除此文件" }
            .All(text => Find(text) is { } button && button.TranslatePoint(new Point(), window).X + button.ActualWidth < window.ActualWidth),
            "recommendation controls stay reachable in compact mode");
        Click("按来源筛选");
        await Idle();
        var bySource = PresentationSource.CurrentSources.OfType<PresentationSource>().Select(x => x.RootVisual)
            .Where(x => x != null).SelectMany(x => Children<ContextMenu>(x!)).Single(x => x.IsOpen);
        var chromeSource = bySource.Items.OfType<MenuItem>().Single(x => AutomationProperties.GetName(x) == "Chrome 浏览器缓存");
        Check(Children<TextBlock>(chromeSource).Any(x => x.Text == "2 项    16 MiB"), "source picker shows exact subtotal per app");
        chromeSource.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        bySource.IsOpen = false;
        await Idle();
        Click("勾选推荐项");
        Check(selections.Count == 2 && selections.ContainsKey(browser) && selections.ContainsKey(code) &&
            Lines().Length == 2, "selecting a single source includes both Chrome cache types and no other software");
        Click("清空选择");
        Click("清理建议");
        window.Width = 1230;
        window.Height = 804;
        var query = Read<TextBox>("search");
        query.Text = "Firefox";
        await Idle();
        Click("勾选推荐项");
        Check(selections.Count == 1 && selections.ContainsKey(firefox) && expected.All(File.Exists),
            "bulk selection respects search and cannot change files");
        query.Text = "";
        Focus(browser);
        Later(() => Click("删除此文件"));
        var review = await SingleReview(browser);
        review.Close();
        await Idle();
        Check(selections.Count == 1 && selections.ContainsKey(firefox) && File.Exists(browser),
            "cancelling direct review preserves existing picks and never adds this file");
        Click("清空选择");
        Click("勾选推荐项");
        Check(expected.ToHashSet().SetEquals(selections.Keys), "select recommendations ignores all optional and protected items");
        Click("清空选择");
        Click("需要你决定");
        Check(new[] { temp, large, log, gameCache }.All(path => Lines().Any(l => l.File.Path == path && l.CanToggle)) &&
            Find("勾选推荐项") == null, "logs, software caches, installer and large file require manual decisions");
        Focus(large);
        Click("核对并删除");
        await Until(() => Find("已核对，删除此文件") != null);
        Later(() => Click("已核对，删除此文件"));
        review = await SingleReview(large);
        review.Close();
        await Idle();
        Click("建议保留");
        Check(Lines().Any(l => l.File.Path == hidden && !l.CanToggle) && !Lines().Any(l => l.File.Path == saved && l.CanToggle),
            "hidden browser data and cache-like game saves cannot be selected");

        agent.Override = (session, _) =>
        {
            var response = InventoryDouble.Answer(session.Call("inventory", default), session.Call("inspect", default));
            foreach (var answer in response["items"]!.AsArray())
                if ((string?)answer!["tier"] == "rebuild") answer["tier"] = "keep";
            return Task.FromResult(response.ToJsonString());
        };
        Click("推荐清理");
        await SwitchTo("codex");
        await Ready();
        Check(Read<int>("recommendedCount") == 0 && Find("勾选推荐项") == null && selections.Count == 0,
            "assistant keep advice removes files from recommendations without touching choices");
        agent.Override = null;
        await SwitchTo("local");
        Click("清理建议");
        Check(Read<int>("recommendedCount") == expected.Length, "local recommendations return when switching off AI");
        Click("软件");
        Click("游戏");
        Focus(Path.Join(root, game.TrimEnd('\\')));
        Later(() => Click("查看软件目录内的文件"));
        var inventory = await Dialog("全量清单");
        await Until(() => Children<ListBox>(inventory).Single().Items.Count > 0);
        Check(Children<TextBox>(inventory).Single().Text == Path.Join(root, game), "software details open that program's full list");
        inventory.Close();
        await Idle();
        Click("查看缓存与残留    3 项    " + Visuals.Bytes(9 * mb + 3000));
        Focus(gameCache);
        Click("核对并删除");
        await Until(() => Find("已核对，删除此文件") != null);
        Later(() => Click("已核对，删除此文件"));
        review = await SingleReview(gameCache);
        Check(review.UseIsolation, "direct review defaults to isolation");
        Click(Control(review, "ConfirmButton"));
        await FinishDialog("移入隔离区结果", "释放 0 B");
        Check(!File.Exists(gameCache) && File.Exists(log) && File.Exists(saved) && expected.All(File.Exists),
            "isolating one game cache leaves game data, logs and recommended files untouched");
        Click("恢复到原位置");
        await FinishDialog("恢复文件结果", "不会覆盖");
        Click("空间概览");
        await window.Scan();
        inventory = await SearchFor("重要文档.txt");
        Check(!Has(inventory, "核对并删除") && !Has(inventory, "删除此文件"), "no manual bypass via inventory for protected backup");
        inventory.Close();
        inventory = await SearchFor("临时说明.txt");
        Click(ByName(inventory, "核对并删除"));
        await Until(() => Has(inventory, "已核对，删除此文件"));
        CaptureDialog(inventory, "inventory-delete");
        Later(() => Click(ByName(inventory, "已核对，删除此文件")));
        review = await SingleReview(ordinary);
        Option(review, "IsolateOption").SetCurrentValue(CheckBox.IsCheckedProperty, false);
        Later(() => Click(Control(review, "ConfirmButton")));
        var confirm = await Dialog("确认永久删除");
        Check(File.Exists(ordinary), "inventory deletion waits for second confirmation");
        Click(Control(confirm, "DeleteButton"));
        await FinishDialog("直接永久删除结果", "净变化");
        Check(!File.Exists(ordinary) && File.Exists(backup) && File.Exists(saved) && File.Exists(gameCache) &&
            File.Exists(large) && expected.All(File.Exists), "only the explicitly confirmed inventory file was permanently deleted");
        await window.Scan();
        await Until(() => Find("查看清理建议") != null);
        Click("查看清理建议");
        Read<TextBox>("search").Text = "Chrome";
        await Idle();
        Click("勾选推荐项");
        Later(() => Click("清理所选"));
        review = (ReviewDialog)await Dialog("复核所选文件");
        Check(review.UseIsolation && ((ListBox)review.FindName("ReviewList")).Items.Count == 2 &&
            ((TextBlock)review.FindName("SelectionCount")).Text.Contains("16 MiB"), "filtered batch review shows only the selected 16 MiB");
        Click(Control(review, "ConfirmButton"));
        var result = await Dialog("移入隔离区结果");
        Check(Children<TextBlock>(result).Any(t => t.Text.Contains("成功 2 项")) &&
            !File.Exists(browser) && !File.Exists(code) && File.Exists(firefox) && File.Exists(gpu) &&
            File.Exists(npm) && File.Exists(hidden), "filtered batch only moves selected Chrome caches, not a protected sibling");
        result.Close();
        await Idle();
        for (int i = 0; i < 2; i++)
        {
            Click("恢复到原位置");
            await FinishDialog("恢复文件结果", "不会覆盖");
        }
        Check(expected.All(File.Exists), "both isolated cache files restore successfully");
    }
}
