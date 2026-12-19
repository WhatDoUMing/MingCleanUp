using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.Json;
using MingCleanUp.Core;

using var fixtures = new Fixtures();
CheckInventory(fixtures);
CheckIterations(fixtures);
CheckDuplicates(fixtures);
CheckPersonalRules(fixtures);
CheckSoftware(fixtures);
CheckInstallSignals();
CheckPerformance(fixtures);
Console.WriteLine("Analysis checks passed.");

static void CheckInventory(Fixtures fixtures)
{
    var root = fixtures.Directory("Inventory");
    var original = fixtures.Write("Inventory/Layer/Below/Nested/exact.bin", new byte[240]);
    var home = fixtures.Directory("Inventory/Other");
    var alias = Path.Combine(home, "alias.bin");
    Fixtures.HardLink(alias, original);
    _ = fixtures.Write("Inventory/Layer/Below/Nested/second.bin", new byte[90]);
    var hidden = fixtures.Write("Inventory/hidden/.hidden.tmp", new byte[30]);
    File.SetAttributes(hidden, FileAttributes.Hidden);
    var outside = fixtures.Directory("Outside");
    _ = fixtures.Write("Outside/foreign.bin", new byte[1024]);
    fixtures.Junction(Path.Combine(root, "link"), outside);
    var ignored = fixtures.Directory("Inventory/Excluded");
    _ = fixtures.Write("Inventory/Excluded/ignored.bin", new byte[512]);

    var report = new ScanEngine().Scan(new ScanOptions(root, LargeBytes: 100, Exclusions: [ignored]), null, default);
    Require(report.Bytes == 360 && report.Files == 3 && report.HardLinkAliases == 1, "depth/hard-link totals");
    Require(report.VolumeMeasured && report.VolumeCapacityBytes >= report.VolumeAvailableBytes, "volume readings");
    Require(report.Folders[0] == new FolderTotal(root, 360, 3), "root total first");
    var differentSkip = new ScanEngine().Scan(new ScanOptions(root, Exclusions: [home]), null, default);
    Require(differentSkip.Skipped == report.Skipped && differentSkip.CoverageId != report.CoverageId,
        "equal gap counts with distinct paths have distinct coverage");
    var below = report.Folders.Single(f => f.Path == Path.Combine(root, "Layer", "Below"));
    Require(below.Bytes is 90 or 330, "depth-three files counted in second-level total");
    Require(report.Gaps.Any(gap => gap.Path == Path.Combine(root, "link")), "junction coverage");
    Require(report.Gaps.Any(gap => gap.Path == ignored), "exclusion coverage");
    Require(report.Items.Where(item => item.Path == original || item.Path == alias).All(item => item.Eligibility == Eligibility.Locked), "hard-link protection");
    Require(report.Items.All(item => !item.Path.Contains("foreign.bin", StringComparison.Ordinal)), "never enter a junction");
    Console.WriteLine("Inventory, hard links, exclusions and junctions passed.");
}

static void CheckIterations(Fixtures fixtures)
{
    var root = fixtures.Directory("Iteration");
    var project = fixtures.Directory("Iteration/Blueprint");
    _ = fixtures.Write("Iteration/Blueprint/package.json", "{}"u8.ToArray());
    var input = fixtures.Write("Iteration/Blueprint/assets/control.png", [4, 6, 10, 9]);
    var source = fixtures.Write("Iteration/Blueprint/output/renders/v3/source.psd", [12, 11, 12]);
    var paths = new List<string>();
    var records = new List<PreviewRecord>();
    for (var number = 1; number <= 12; number++)
    {
        var name = number == 7 ? "released-final.png" : "preview.png";
        var relative = $"output/renders/v{number}/{name}";
        var path = fixtures.Write("Iteration/Blueprint/" + relative, [(byte)number, 3, 5]);
        paths.Add(path);
        records.Add(new PreviewRecord(relative, Hash(path), [new PreviewInput("assets/control.png", Hash(input))]));
    }

    var fake = new PreviewManifest(1, project, records);
    _ = fixtures.Write("Iteration/Blueprint/manifest.json", JsonSerializer.SerializeToUtf8Bytes(fake));
    var options = new ScanOptions(root, Deep: true);
    var untrusted = new ScanEngine().Scan(options, null, default);
    Require(untrusted.Items.All(item => item.Eligibility != Eligibility.Batch), "directory manifests cannot grant batch privileges");
    Require(untrusted.Items.Count(item => paths.Contains(item.Path)) == 12, "all twelve versions found");
    Require(untrusted.Items.Where(item => paths.Contains(item.Path)).Select(item => item.Group).Distinct().Count() == 1,
        "one stable group through multiple output levels");
    Require(Find(untrusted, paths[0]).Eligibility == Eligibility.Manual && Find(untrusted, paths[0]).NeedsKeeper,
        "no record still permits manual use confirmation");
    Require(Find(untrusted, paths[6]).Eligibility == Eligibility.Locked && Find(untrusted, source).Eligibility == Eligibility.Locked,
        "published and unique source remain locked");

    var subtree = new ScanEngine([fake]).Scan(options with { Root = Path.Combine(project, "output") }, null, default);
    Require(Find(subtree, paths[0]).Eligibility == Eligibility.Manual, "partial project scan cannot authorize external inputs");
    var dependent = new PreviewManifest(1, project, [
        new PreviewRecord(records[2].RelativePath, records[2].Sha256,
            [new PreviewInput(records[3].RelativePath, records[3].Sha256)])]);
    var protectedReport = new ScanEngine([dependent]).Scan(options, null, default);
    Require(Find(protectedReport, paths[3]).Eligibility == Eligibility.Locked, "preview used as rebuilding input must be protected");
    var edited = paths[1];
    var beforeEdit = File.GetLastWriteTimeUtc(edited);
    File.WriteAllBytes(edited, [99, 3, 5]);
    File.SetLastWriteTimeUtc(edited, beforeEdit);
    var trusted = new ScanEngine([fake]).Scan(options, null, default);
    var approved = Find(trusted, paths[0]);
    Require(approved.Eligibility == Eligibility.Batch && approved.InputEvidence.Count == 1 && approved.InputEvidence[0].Path == input,
        $"approved preview and exact reconstruction input permit batch review ({approved.Eligibility}, {approved.Evidence}, {approved.Project})");
    Require(Find(trusted, edited).Eligibility == Eligibility.Manual, "same-size same-time change drops batch eligibility");
    Require(Find(trusted, paths[6]).Eligibility == Eligibility.Locked, "approved manifest cannot release a protected publication");
    File.WriteAllBytes(input, [4, 6, 22, 9]);
    var changedInput = new ScanEngine([fake]).Scan(options, null, default);
    Require(changedInput.Items.All(item => item.Eligibility != Eligibility.Batch), "changed input blocks batch approval");
    var forbidden = new PreviewManifest(1, project,
        [new PreviewRecord("../elsewhere.png", Hash(paths[0]), [new PreviewInput("assets/control.png", Hash(input))])]);
    Expect<ArgumentException>(() => _ = new ScanEngine([forbidden]), "reject escaping manifest path");
    var sibling = fixtures.Write("Iteration/Blueprint/v4/resolution.png", [1, 7, 2]);
    var byShape = new ScanEngine().Scan(options, null, default);
    Require(Find(byShape, sibling).Eligibility == Eligibility.Manual, "ordinary visual file in a version directory can be reviewed by hand");
    Console.WriteLine("Twelve versions, source protection and manifest trust checks passed.");
}

static void CheckDuplicates(Fixtures fixtures)
{
    var root = fixtures.Directory("Duplicates");
    var data = Enumerable.Range(0, 128 * 1024).Select(index => (byte)(index % 251)).ToArray();
    var one = fixtures.Write("Duplicates/a.png", data);
    var two = fixtures.Write("Duplicates/b.png", data);
    var extra = fixtures.Write("Duplicates/extra.png", data);
    File.WriteAllText(extra + ":notes", "alternate content");
    var middle = data.ToArray();
    middle[40 * 1024] ^= 0xff;
    var similar = fixtures.Write("Duplicates/same-samples.png", middle);
    var initial = new ScanEngine().Scan(new ScanOptions(root), null, default);
    Require(initial.Items.All(item => item.Category != Category.Duplicate), "ordinary inventory avoids content hashing");
    var report = new ScanEngine().Scan(new ScanOptions(root, Deep: true), null, default);
    var same = report.Items.Where(item => item.Category == Category.Duplicate).ToArray();
    Require(same.Length == 2 && same.Any(item => item.Path == one) && same.Any(item => item.Path == two), "exact duplicate paths only");
    Require(same.All(item => item.Digest == Hash(one) && item.NeedsKeeper) && same[0].Group == same[1].Group, "exact digest and keeper");
    Require(same.All(item => item.Path != extra && item.Path != similar), "exclude ADS and same-sample mismatches");
    Console.WriteLine("Sample collisions, complete duplicate hashes and alternate streams passed.");
}

static void CheckPersonalRules(Fixtures fixtures)
{
    var root = fixtures.Directory("Personal");
    var old = DateTime.UtcNow.AddDays(-250);
    var personal = fixtures.Write("Personal/fee.docx", [41, 42]);
    File.SetLastWriteTimeUtc(personal, old);
    var ordinary = fixtures.Write("Ordinary/copy.dat", [41, 42]);
    var cutoff = DateTime.UtcNow.AddDays(-180);
    var context = AnalysisRules.Enter(root, "Personal", default, AnalysisRules.FolderContext.Empty);
    var stamp = DiskGuard.Inspect(personal);
    var candidate = AnalysisRules.Classify(personal, "fee.docx", stamp, FileAttributes.Normal, context, cutoff, long.MaxValue);
    Require(candidate?.IsPersonal == true && candidate.Eligibility == Eligibility.Manual, "idle personal file requires manual confirmation");
    Require(AnalysisRules.Classify(personal, "fee.docx", stamp, FileAttributes.ReadOnly, context, cutoff, long.MaxValue)?.Eligibility
        == Eligibility.Locked, "read-only personal file protected");
    var installed = new AnalysisRules.FolderSignals { HasExecutable = true, HasRuntimeFiles = true };
    var software = AnalysisRules.Enter(root, "Unlabeled Install", installed, AnalysisRules.FolderContext.Empty);
    Require(AnalysisRules.Classify(personal, "fee.docx", stamp, FileAttributes.Normal, software, cutoff, long.MaxValue) is null,
        "installed-software document stays outside personal files");
    var inferred = AnalysisRules.Enter(root, "Photos", new AnalysisRules.FolderSignals { VersionChildren = 2 }, AnalysisRules.FolderContext.Empty);
    var version = AnalysisRules.Enter(Path.Combine(root, "v1"), "v1", default, inferred);
    Require(AnalysisRules.Classify(personal, "portrait.png", stamp, FileAttributes.Normal, version, cutoff, long.MaxValue)
        is { Category: Category.Iteration, IsPersonal: true, Eligibility: Eligibility.Manual }, "personal photos keep separate review in an inferred group");

    var duplicates = new List<Finding>();
    ContentReview.Review(duplicates, [new DuplicateInput(personal, stamp, true, ""),
            new DuplicateInput(ordinary, DiskGuard.Inspect(ordinary), false, "")],
        new Dictionary<string, ApprovedPreview>(), cutoff, 20, _ => true,
        (_, reason) => throw new InvalidOperationException(reason), _ => { }, default);
    Require(duplicates.Count == 2 && duplicates.All(item => item.Category == Category.Duplicate), "duplicate precedence");
    Require(duplicates.Single(item => item.Path == personal) is { IsPersonal: true, Eligibility: Eligibility.Manual },
        "duplicates cannot skip the separate personal-file review");
    Console.WriteLine("Personal age, placement, attributes and duplicate intersection passed.");
}

static void CheckInstallSignals()
{
    static AnalysisRules.FolderContext Folder(string path, AnalysisRules.FolderContext? parent = null,
        string[]? files = null, string[]? folders = null)
    {
        var signals = new AnalysisRules.FolderSignals();
        foreach (var name in files ?? []) signals.Observe(name, false);
        foreach (var name in folders ?? []) signals.Observe(name, true);
        return AnalysisRules.Enter(path, Path.GetFileName(path), signals, parent ?? AnalysisRules.FolderContext.Empty);
    }
    static Finding? Classify(AnalysisRules.FolderContext folder, string name) =>
        AnalysisRules.Classify(Path.Join(@"D:\Sample", name), name,
            new FileStamp("test", 999, DateTime.UtcNow.AddDays(-800), 1, false), FileAttributes.Normal,
            folder, DateTime.UtcNow.AddDays(-100), 1);

    var game = Folder(@"D:\游戏\海岸", files: ["start.exe", "UnityPlayer.dll"]);
    Require(game.Installation is { Game: true } && Classify(game, "resources.pak") == null,
        "Unity games are installation payload, not separate large files");
    Require(Folder(@"D:\游戏\星空", files: ["region-03.pak"]).Installation is { Game: true } &&
        Folder(@"D:\文档\素材", files: ["region-03.pak"]).Installation == null, "package hint needs a game library");
    var mixed = Folder(@"D:\Games\Editor", files: ["sample.exe", "sample.dll", "project.godot"]);
    var compiled = Folder(@"D:\Games\Editor\bin", mixed, ["play.exe", "UnityPlayer.dll"]);
    Require(mixed.Installation == null && mixed.Project.Length > 0 && compiled.Installation == null &&
        Classify(compiled, "play.exe")?.Label == "工程构建产物", "project markers and outputs take priority");
    Require(Folder(@"D:\Downloads", files: ["a.exe", "b.dll"]).Installation == null &&
        Folder(@"D:\Downloads\Setup", files: ["Photo-setup.exe", "setup.dll"]).Installation == null &&
        Folder(@"D:\临时文件", files: ["a.exe"]).Installation == null, "downloads and standalone executables are not installations");
    var app = Folder(@"D:\Applications\小工具", files: ["tool.exe"]);
    var appCache = Folder(@"D:\Applications\小工具\Cache", app, ["uninstall.exe"]);
    Require(app.Installation is { Game: false } && appCache.Installation == app.Installation &&
        Classify(appCache, "x.bin") is { Category: Category.Cache, Eligibility: Eligibility.Locked } &&
        Classify(appCache, "slot.sav") == null, "no duplicate installation inside software cache or save candidate");
    var data = Folder(@"D:\AppData");
    var gpu = Folder(@"D:\AppData\GPUCache", data, ["fake.exe", "a.dll"]);
    Require(gpu.Installation == null && Classify(gpu, "index") is { Category: Category.Cache, Eligibility: Eligibility.Locked },
        "application data alone can supply read-only cache evidence");
    var xbox = Folder(@"D:\XboxGames\Campaign", folders: ["Content"]);
    Require(xbox.Installation is { Game: true } && Folder(@"D:\XboxGames\Campaign\Content", xbox,
        ["MicrosoftGame.config"]).Installation == xbox.Installation, "Xbox root counted once");
    var archive = Folder(@"D:\Archive-2026");
    Require(archive.ProtectedContent && Folder(@"D:\Archive-2026\App", archive, ["tool.exe", "runtime.dll"]).Installation == null,
        "backup ancestry is protected even if the snapshot contains an application");
    var restricted = Folder(@"D:\.MingCleanUp.Vault");
    Require(Folder(@"D:\.MingCleanUp.Vault\Game", restricted, ["demo.exe", "UnityPlayer.dll"]).Installation == null,
        "protected system area cannot become a software entry");
    Console.WriteLine("Game libraries, portable apps, builds, caches, saves and installer negatives passed.");
}

static void CheckSoftware(Fixtures fixtures)
{
    var root = fixtures.Directory("SoftwareCases");
    _ = fixtures.Write("SoftwareCases/Steam/steam.exe", [1, 8]);
    var steam = fixtures.Write("SoftwareCases/Steam/logs/content_log.previous.txt", [1, 3]);
    var current = fixtures.Write("SoftwareCases/Steam/logs/content_log.txt", [1, 4]);
    var shader = fixtures.Write("SoftwareCases/Steam/steamapps/shadercache/9513/renderer/render.foz", [2, 3]);
    var gameLog = fixtures.Write("SoftwareCases/Steam/steamapps/common/ExampleGame/logs/content_log.previous.txt", [4, 3]);
    var hidden = fixtures.Write("SoftwareCases/Steam/logs/hidden_log.previous.txt", [2, 4]);
    File.SetAttributes(hidden, FileAttributes.Hidden);
    var preRender = fixtures.Write("SoftwareCases/JianyingPro/User Data/Cache/PreRender/cache-item.mp4", [2, 5]);
    var readOnly = fixtures.Write("SoftwareCases/JianyingPro/User Data/Cache/PreRender/locked.mp4", [2, 7]);
    File.SetAttributes(readOnly, FileAttributes.ReadOnly);
    var presets = fixtures.Write("SoftwareCases/JianyingPro/User Data/Presets/current.json", [2, 6]);
    var wps = fixtures.Write("SoftwareCases/WPS-Data/Backup-20261215/recovered.docx", [3, 8]);
    var vs = fixtures.Write("SoftwareCases/VisualStudio/17.0/ComponentModelCache/component.cache", [3, 9]);
    const string chrome = "SoftwareCases/Google/Chrome/User Data/Default/Cache/Cache_Data/";
    var art = fixtures.Write(chrome + "f_art.psd", [5, 4]);
    var text = fixtures.Write(chrome + "data_personal.txt", [1, 4]);
    var block = fixtures.Write(chrome + "f_000ace", [9, 4]);
    var pipKey = new string('a', 56);
    var tools = new[]
    {
        fixtures.Write("SoftwareCases/pip/Cache/http-v2/a/a/a/a/a/" + pipKey + ".body", [2, 1]),
        fixtures.Write("SoftwareCases/go-build/fe/fe" + new string('c', 62) + "-a", [3, 1]),
        fixtures.Write("SoftwareCases/.gradle/caches/build-cache-1/" + new string('b', 32), [4, 1]),
        fixtures.Write("SoftwareCases/.cargo/registry/cache/index.crates.io-1234/sample-2.0.crate", [5, 1]),
        fixtures.Write("SoftwareCases/AppData/Roaming/Code/Cache/Cache_Data/f_0000ae", [6, 1]),
        fixtures.Write("SoftwareCases/AppData/Roaming/Cursor/Code Cache/js/123456789abcdef0_0", [7, 1])
    };
    var lookalikes = new[]
    {
        fixtures.Write("SoftwareCases/pip/Cache/http-v2/xx/" + pipKey + ".body", [8, 1]),
        fixtures.Write("SoftwareCases/go-build/aa/fe" + new string('c', 62) + "-a", [8, 2]),
        fixtures.Write("SoftwareCases/.gradle/caches/build-cache-1/notes.txt", [8, 3]),
        fixtures.Write("SoftwareCases/.cargo/registry/cache/other/info.crate", [8, 4]),
        fixtures.Write("SoftwareCases/AppData/Roaming/Code/User/settings.json", [8, 5]),
        fixtures.Write("SoftwareCases/AppData/Roaming/Cursor/GPUCache/custom.jpg", [8, 6]),
        fixtures.Write("SoftwareCases/backup/AppData/Roaming/Code/GPUCache/data_0", [8, 7]),
        fixtures.Write("SoftwareCases/Work/source/npm-cache/_cacache/content-v2/sha512/ab/cd/" + new string('d', 124), [8, 8])
    };
    var self = fixtures.Write("SoftwareCases/.MingCleanUp.Vault/Steam/logs/content_log.previous.txt", [9]);
    var report = new ScanEngine().Scan(new ScanOptions(root), null, default);
    Require(tools.All(path => Find(report, path) is { RecommendedCache: true, Category: Category.Cache, Eligibility: Eligibility.Selectable }),
        "recognized pip, Go, Gradle, Cargo, VS Code and Cursor caches");
    Require(!report.Items.Any(f => lookalikes.Contains(f.Path) && f.Eligibility != Eligibility.Locked),
        "invalid cache signatures, backup paths and settings stay out of cleanup");
    Require(report.Items.All(x => x.Path != art && x.Path != text || x.Eligibility == Eligibility.Locked), "cache prefixes cannot override source or personal files");
    Require(Find(report, block).Eligibility == Eligibility.Selectable, "known Chromium cache block");
    Require(Find(report, steam).Eligibility == Eligibility.Selectable && Find(report, steam).Reason.Contains("排障"), "Steam old log only");
    Require(report.Items.All(item => item.Path != current), "current Steam log stays out");
    Require(Find(report, shader).Eligibility == Eligibility.Selectable, "Steam shader cache");
    Require(report.Items.All(f => f.Path != gameLog || f.Eligibility == Eligibility.Locked), "client log rule never unlocks installed game files");
    Require(Find(report, hidden).Eligibility == Eligibility.Locked && Find(report, hidden).Reason.Contains("隐藏属性"), "hidden cache explains its lock");
    Require(Find(report, preRender).Eligibility == Eligibility.Selectable, "Jianying pre-render cache");
    Require(Find(report, readOnly).Eligibility == Eligibility.Locked && Find(report, readOnly).Reason.Contains("只读属性"), "read-only cache explains its lock");
    Require(Find(report, presets).Eligibility == Eligibility.Locked, "Jianying presets stay protected");
    Require(Find(report, wps) is { IsPersonal: false, Eligibility: Eligibility.Locked }, "WPS backup stays protected");
    Require(Find(report, vs).Eligibility == Eligibility.Selectable, "Visual Studio component cache");
    Require(report.Items.All(item => item.Path != self), "app quarantine cannot produce actionable caches");
    Console.WriteLine("Steam, Jianying, WPS, Visual Studio and quarantine checks passed.");
}

static void CheckPerformance(Fixtures fixtures)
{
    const int count = 8000;
    var root = fixtures.Directory("ManySmallFiles");
    for (var index = 0; index < count; index++)
        _ = fixtures.Write($"ManySmallFiles/shard{index % 25}/metadata-{index}.dat", [17]);

    var sw = Stopwatch.StartNew();
    var report = new ScanEngine().Scan(new ScanOptions(root), null, default);
    sw.Stop();
    Require(report.Files == count && report.Bytes == count && report.Items.Count == 0, "all small-file bytes without findings");
    Console.WriteLine($"Metadata-only: {count:N0} files in {sw.Elapsed.TotalMilliseconds:N0} ms.");

    using var cancellation = new CancellationTokenSource();
    var requested = default(long);
    var progress = new DirectProgress(update =>
    {
        if (update.Phase != "完成" && update.Files > 0 && requested == 0)
        {
            requested = Stopwatch.GetTimestamp();
            cancellation.Cancel();
        }
    });
    Expect<OperationCanceledException>(() => new ScanEngine().Scan(new ScanOptions(root), progress, cancellation.Token), "mid-scan cancellation");
    Require(requested != 0, "scan cancellation occurred after visiting files");
    Console.WriteLine($"Cancellation: {Stopwatch.GetElapsedTime(requested).TotalMilliseconds:N1} ms after request.");
}

static Finding Find(ScanReport report, string path) => report.Items.Single(item => item.Path == path);
static string Hash(string path) => Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path)));

static void Require(bool condition, string name)
{
    if (!condition)
        throw new InvalidOperationException(name);
}

static void Expect<T>(Action act, string name) where T : Exception
{
    try { act(); }
    catch (T) { return; }
    throw new InvalidOperationException(name);
}

sealed class DirectProgress(Action<ScanProgress> report) : IProgress<ScanProgress>
{
    public void Report(ScanProgress value) => report(value);
}

sealed class Fixtures : IDisposable
{
    private readonly string fixtureBase;
    private readonly string run;
    private readonly List<string> junctions = [];

    internal Fixtures()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "MingCleanUp.Analysis.Tests.csproj")))
            directory = directory.Parent;
        if (directory is null)
        {
            var fromProject = Path.Combine(Environment.CurrentDirectory, "tests", "Analysis");
            if (!File.Exists(Path.Combine(fromProject, "MingCleanUp.Analysis.Tests.csproj")))
                throw new InvalidOperationException("Run tests from the project root or build beneath tests/Analysis.");
            directory = new DirectoryInfo(fromProject);
        }
        fixtureBase = DiskGuard.Normalize(Environment.GetEnvironmentVariable("MINGCLEANUP_SAMPLE_PARENT")
            ?? Path.Combine(directory.FullName, ".fixtures"));
        System.IO.Directory.CreateDirectory(fixtureBase);
        using var pin = DiskGuard.PinDirectory(fixtureBase);
        run = Path.GetFullPath(Path.Combine(fixtureBase, "mc-analysis-" + Guid.NewGuid().ToString("N")));
        if (System.IO.Directory.Exists(run)) throw new InvalidOperationException("Analysis fixture path occupied.");
        System.IO.Directory.CreateDirectory(run);
        VerifyRoot();
    }

    internal string Directory(string relative)
    {
        var path = BeneathRoot(relative);
        System.IO.Directory.CreateDirectory(path);
        return path;
    }

    internal string Write(string relative, byte[] bytes)
    {
        var path = BeneathRoot(relative);
        System.IO.Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllBytes(path, bytes);
        return path;
    }

    internal void Junction(string path, string target)
    {
        try
        {
            System.IO.Directory.CreateSymbolicLink(path, target);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            using var process = Process.Start(new ProcessStartInfo("cmd.exe")
            {
                ArgumentList = { "/d", "/c", "mklink", "/J", path, target },
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true
            }) ?? throw new InvalidOperationException("Unable to create a test junction.");
            process.WaitForExit();
            if (process.ExitCode != 0)
                throw new IOException("Unable to create a test junction.");
        }
        junctions.Add(path);
    }

    internal static void HardLink(string path, string target)
    {
        if (!CreateHardLink(path, target, 0))
            throw new IOException("Unable to create a test hard link.", Marshal.GetLastPInvokeError());
    }

    private string BeneathRoot(string relative)
    {
        var path = Path.GetFullPath(Path.Combine(run, relative));
        if (!path.StartsWith(run + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Fixture path escaped the test directory.");
        return path;
    }

    private void VerifyRoot()
    {
        if (Path.GetDirectoryName(run) != fixtureBase || !Path.GetFileName(run).StartsWith("mc-analysis-", StringComparison.Ordinal)
            || (File.GetAttributes(fixtureBase) & FileAttributes.ReparsePoint) != 0
            || (File.GetAttributes(run) & FileAttributes.ReparsePoint) != 0)
            throw new InvalidOperationException("Fixture root escaped the test directory.");
    }

    public void Dispose()
    {
        VerifyRoot();
        foreach (var path in junctions)
            System.IO.Directory.Delete(path);
        foreach (var path in System.IO.Directory.EnumerateFiles(run, "*", SearchOption.AllDirectories))
        {
            var attributes = File.GetAttributes(path);
            if ((attributes & FileAttributes.ReadOnly) != 0)
                File.SetAttributes(path, attributes & ~FileAttributes.ReadOnly);
        }
        System.IO.Directory.Delete(run, recursive: true);
    }

    [DllImport("kernel32.dll", EntryPoint = "CreateHardLinkW", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CreateHardLink(string path, string target, nint reserved);
}
