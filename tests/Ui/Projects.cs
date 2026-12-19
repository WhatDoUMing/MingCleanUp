using System.IO;
using System.Windows;
using System.Windows.Controls;
using MingCleanUp.Core;
using MingCleanUp.Services;

namespace MingCleanUp.UiTests;

internal static partial class Program
{
    static async Task ProjectView(string root, string project, InventoryDouble agent)
    {
        var old = Path.Combine(root, "早期工程");
        Directory.CreateDirectory(old);
        File.WriteAllText(Path.Combine(old, "package.json"), "{}");
        File.SetLastWriteTimeUtc(Path.Combine(old, "package.json"), DateTime.UtcNow.AddDays(-400));
        var external = Path.Combine(root, "光盘镜像.iso");
        var data = Path.Combine(project, "测试数据.bin");
        using (var stream = File.Create(external)) stream.SetLength(2 * 1048576);
        using (var stream = File.Create(data)) stream.SetLength(3 * 1048576);
        var settings = Read<Workspace>("settings");
        settings.LargeMiB = 1;
        settings.Deep = false;
        Click("空间概览");
        int before = agent.Calls;
        await window.Scan();
        await Ready();
        var report = Read<ScanReport>("report");
        var combined = report.Items.Where(f => f.Category is Category.Large or Category.Iteration).ToArray();
        var folders = combined.Where(f => f.IsDirectory).ToArray();
        Check(folders.Length == 2 && folders.Any(f => f.Path == old && f.Label == "久未修改的工程") &&
            folders.Any(f => f.Path == project && f.Label == "大型工程"), "old and large folders retained in project view");
        Check(MainWindow.ProjectBytes(combined) == folders.Sum(f => f.Size) + new FileInfo(external).Length,
            "combined project total counts project children only once");
        Check(Read<Dictionary<ViewId, Button>>("nav").ContainsKey(ViewId.Suggestions) &&
            Read<Dictionary<ViewId, TextBlock>>("badges")[ViewId.Projects].Text == combined.Length.ToString(),
            "single project entry in navigation with correct count");
        await Capture("projects-overview");
        Click("工程迭代");
        await Idle();
        MainWindow.ResultLine[] Rows() => Read<ListBox>("rows").Items.Cast<MainWindow.ResultLine>().ToArray();
        Check(Rows().Length == combined.Length && Rows().Count(r => r.File.Category == Category.Large) == 4,
            "merged view shows iterations, project directories and independent files");
        var projects = Read<ListBox>("rows");
        projects.SelectedItem = Rows().Single(r => r.File.Path == project);
        await Idle();
        await Capture("projects-all");
        Click("工程目录");
        Check(Rows().Length == 2 && Rows().All(x => x.File.IsDirectory && !x.CanToggle), "directory tab is read-only");
        Read<ListBox>("rows").SelectedItem = Rows().Single(r => r.File.Path == project);
        await Idle();
        Click("查看本工程迭代");
        Check(Rows().Length == 13 && Rows().All(x => x.File.Project == project && x.File.Category == Category.Iteration),
            "directory opens just its own preview group");
        Click("大文件");
        Check(Rows().Single().File.Path == data && !Rows().Single().CanToggle, "project scope persists when switching tabs");
        Click("工程迭代");
        Click("工程目录");
        Read<ListBox>("rows").SelectedItem = Rows().Single(r => r.File.Path == project);
        await Idle();
        Click("查看本工程大文件");
        Check(Rows().Single().File.Path == data, "directory drills down to related large files");
        Click("工程迭代");
        Click("大文件");
        Check(Rows().Length == 2 && Rows().Single(r => r.File.Path == external) is { CanToggle: true, File.Eligibility: Eligibility.Manual }
            && !Rows().Single(r => r.File.Path == data).CanToggle,
            "standalone large file requires review, project binary stays protected");
        Check(Rows().Length == 2 && agent.Calls == before + 1 && Rows().Single(r => r.File.Path == data).Suggestion == "AI 建议保留" &&
            Rows().Single(r => r.File.Path == external).Suggestion == "AI 需核对", "all tabs share automatic suggestions with file-specific limits");
        Click("空间概览");
        Later(() => Click("查看全量清单"));
        var list = await Dialog("全量清单");
        Children<TextBox>(list).Single().Text = "光盘镜像.iso";
        Click(ByName(list, "搜索路径"));
        await Until(() => Children<ListBox>(list).Single().Items.Count == 1);
        Click(ByName(list, "查看文件详情"));
        await Until(() => Read<ListBox?>("rows") != null);
        Check(Read<ViewId>("page") == ViewId.Projects && ((MainWindow.ResultLine)Read<ListBox>("rows").SelectedItem).File.Category == Category.Large,
            "AI summary navigates large files to the new combined view");
        Click("工程迭代");
        Click("迭代文件");
        Check(Rows().Length == 13 && Rows().All(x => x.File.Category == Category.Iteration), "iteration tab excludes directories and other files");
        Click("全部");
        window.Width = 902;
        window.Height = 615;
        await Capture("projects-narrow");
        Check(new[] { "全部", "迭代文件", "工程目录", "大文件", "所有大小" }.All(label =>
        {
            var button = Find(label)!;
            var origin = button.TranslatePoint(new Point(), window);
            return origin.X > 0 && origin.X + button.ActualWidth < window.ActualWidth;
        }), "all project filters fit narrow windows");
        Check(Read<Dictionary<string, Pick>>("selected").Count == 0 &&
            File.Exists(data) && File.Exists(external), "drill-down and AI leave files and picks unchanged");
    }
}
