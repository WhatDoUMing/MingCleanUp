using System.IO;
using System.Windows.Controls;
using MingCleanUp.Core;
using MingCleanUp.Services;

namespace MingCleanUp.UiTests;

internal static partial class Program
{
    static async Task SoftwareView(string root, InventoryDouble agent)
    {
        const int MiB = 1024 * 1024;
        string Sample(string relative, int length)
        {
            var path = Path.Join(root, relative);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            using var stream = File.Create(path);
            stream.SetLength(length);
            return path;
        }

        const string game = @"Steam\steamapps\common\星海漫游";
        var client = Sample(@"Steam\steam.exe", 6000);
        var package = Sample(game + @"\resources\星图.pak", 6 * MiB);
        var save = Sample(game + @"\Saves\slot.dat", 2 * MiB);
        var cache = Sample(game + @"\GPUCache\index.bin", MiB);
        var log = Sample(game + @"\Logs\player.log", 3000);
        var shader = Sample(@"Steam\steamapps\shadercache\9513\render.foz", 7000);
        var download = Sample(@"Steam\steamapps\downloading\9513\data.part", 2 * MiB);
        Sample(@"Epic Games\冬日手记\.egstore\state.dat", 600);
        Sample(@"Epic Games\冬日手记\Content\Scenes.pak", 3 * MiB);
        Sample(@"软件\轻舟笔记\Notes.exe", 4000);
        Sample(@"软件\轻舟笔记\locales\zh.pak", 7200);
        Sample(@"图片工坊\Paint.exe", 5000);
        Sample(@"图片工坊\engine.dll", 4000);
        Sample(@"Downloads\viewer-setup.exe", 8000);
        Sample(@"Games\制作中\project.godot", 110);
        Sample(@"Games\制作中\build\preview.exe", 300);
        Sample(@"Games\制作中\build\UnityPlayer.dll", 300);
        var data = Sample(@"Games\制作中\原型.dat", 2 * MiB);

        window.Width = 1230;
        window.Height = 804;
        Click("空间概览");
        int before = agent.Calls;
        await window.Scan();
        await Ready();
        var report = Read<ScanReport>("report");
        var software = report.Items.Where(f => f.Category == Category.Software).ToArray();
        var caches = report.Items.Where(f => f.Category == Category.Cache).ToDictionary(f => f.Path);
        var expected = 9 * MiB + 600 + 6000 + 11200 + 9000;
        Check(software.Length == 5 && software.Count(f => f.IsGame) == 2 &&
            software.All(f => f.IsDirectory && f.Project == "" && f.Eligibility == Eligibility.Locked) &&
            software.Sum(f => f.Size) == expected && software.Single(f => f.Path == Path.Join(root, game)).Size == 6 * MiB,
            "five installations exclude game saves, caches, downloads, logs and nested game libraries");
        Check(caches[shader].Eligibility == Eligibility.Selectable &&
            new[] { cache, log }.All(path => caches[path].Eligibility == Eligibility.Manual) &&
            caches[download].Eligibility == Eligibility.Locked &&
            report.Items.All(f => f.Path != save && f.Path != package && f.Path != client) &&
            report.Items.Any(f => f.Path == data && f.Category == Category.Large && f.Project.EndsWith("制作中")) &&
            report.Items.Any(f => f.Label == "工程构建产物" && f.Path.EndsWith("preview.exe")),
            "cache specificity preserved, installed assets stay out of large files and build products are not apps");
        var catalog = Read<ScanCatalog>("catalog");
        var kinds = catalog.Groups.Where(g => g.Kind.Category == "Software").ToArray();
        Check(kinds.All(g => g.Kind.Limit == AdviceTier.Keep) && kinds.Where(g => g.Kind.Directory).Sum(g => g.Count) == 5 &&
            kinds.Where(g => !g.Kind.Directory).Sum(g => g.Bytes) == expected &&
            Read<InventoryReview>("review").Covered == catalog.Count && agent.Calls == before + 1,
            "full inventory distinguishes software directories and program files with keep-only advice");
        await Capture("software-overview");
        Click("软件");
        await Idle();
        MainWindow.ResultLine[] Rows() => Read<ListBox>("rows").Items.Cast<MainWindow.ResultLine>().ToArray();
        Check(Rows().Length == 5 && Rows().All(r => !r.CanToggle && r.Suggestion == "AI 建议保留"),
            "installed software has no cleanup control");
        await Capture("software");
        Click("应用");
        Check(Rows().Length == 3 && Rows().All(r => !r.File.IsGame), "application filter");
        Click("游戏");
        Check(Rows().Length == 2 && Rows().All(r => r.File.IsGame), "game filter");
        Click("查看缓存与残留    2 项    " + Visuals.Bytes(MiB + 3000));
        Check(Read<ViewId>("page") == ViewId.Cache && Rows().Length == 2 &&
            Rows().All(r => r.File.Path == cache || r.File.Path == log), "scope the cache view to the selected game only");
        Click("工程迭代");
        Check(Rows().All(r => !r.File.Path.Contains(@"\steamapps\")), "game assets never appear as projects");
        Click("软件");
        window.Width = 902;
        window.Height = 615;
        await Capture("software-narrow");
        Check(Rows().Length == 5 && Read<Dictionary<string, Pick>>("selected").Count == 0 &&
            File.Exists(package) && File.Exists(save) && File.Exists(cache), "navigation resets filters and leaves all data intact");
        var subset = new ScanEngine().Scan(new ScanOptions(Path.GetDirectoryName(package)!, LargeBytes: 1), null, default);
        Check(subset.Items.Single() is { Category: Category.Software, IsGame: true, Size: 6 * MiB } &&
            subset.Items[0].Path == subset.Root, "partial game scan only reports the selected subtree");
        var cacheOnly = new ScanEngine().Scan(new ScanOptions(Path.GetDirectoryName(cache)!, LargeBytes: 1), null, default);
        Check(cacheOnly.Items.Single() is { Category: Category.Cache, Eligibility: Eligibility.Manual, RecommendedCache: false },
            "scanning only a cache does not invent a second application");
    }
}
