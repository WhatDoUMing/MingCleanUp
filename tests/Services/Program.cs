using MingCleanUp.Core;
using MingCleanUp.Services;
using System.Security.Cryptography;

internal static partial class Tests
{
    static int count;
    static string parent = null!, sandbox = null!;
    static int Main(string[] args)
    {
        if (args is ["--handoff-cli", var cli]) return HandoffCli(cli).GetAwaiter().GetResult();
        if (args is ["--catalog-stress"]) return CatalogStress().GetAwaiter().GetResult();
        if (args is ["--dsh-loopback", var url]) return LiveCodex(adapter: new DshProvider(new Uri(url))).GetAwaiter().GetResult();
        if (args is ["--codex-live-large"]) return LiveCodex(true).GetAwaiter().GetResult();
        if (args is ["--codex-live"]) return LiveCodex().GetAwaiter().GetResult();
        if (args is ["--read-recording", var file])
        {
            var record = System.Text.Json.JsonSerializer.Deserialize<PreviewManifest>(File.ReadAllText(file))!;
            var report = new ScanEngine([record]).Scan(new ScanOptions(record.ProjectRoot, Deep: true), null, default);
            Check(report.Items.Count(x => x.Eligibility == Eligibility.Batch) == 2, "two generated records verified in the scanner");
            return 0;
        }
        parent = DiskGuard.Normalize(Environment.GetEnvironmentVariable("MINGCLEANUP_SAMPLE_PARENT")
            ?? Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", ".fixtures")));
        Directory.CreateDirectory(parent);
        using var pin = DiskGuard.PinDirectory(parent);
        sandbox = Path.Combine(parent, "mcqa-" + Guid.NewGuid().ToString("N"));
        if (Directory.Exists(sandbox)) throw new InvalidOperationException("Fixture path occupied");
        Directory.CreateDirectory(sandbox);
        try
        {
            AgentChecks().GetAwaiter().GetResult();
            ManualSelection();
            Basic();
            Halt();
            Guard();
            Manifest();
            Failure();
            Direct();
            ClearVault();
            Keeper();
            Emergency();
            MidBatch();
            Console.WriteLine($"Passed {count} service checks.");
            return 0;
        }
        catch (Exception error)
        {
            Console.Error.WriteLine(error);
            return 1;
        }
        finally
        {
            if (Path.GetDirectoryName(sandbox) == parent && Path.GetFileName(sandbox).StartsWith("mcqa-") &&
                (File.GetAttributes(sandbox) & FileAttributes.ReparsePoint) == 0)
                Directory.Delete(sandbox, true);
        }
    }

    static void Check(bool result, string name)
    {
        if (!result) throw new InvalidOperationException("FAILED " + name);
        count++;
        Console.WriteLine("PASS    " + name);
    }

    static void Reject<T>(Action action, string name) where T : Exception
    {
        try { action(); }
        catch (T) { Check(true, name); return; }
        throw new InvalidOperationException("Expected rejection: " + name);
    }

    sealed class SimulatedExit : Exception;
    sealed class Case : IDisposable
    {
        public readonly string Root;
        public readonly string Archive;
        public readonly string StorePath;
        public readonly string[] Paths;
        public LocalStore Store;
        public PreviewManifest? Manifest;

        public Case(string name)
        {
            var folder = Path.Combine(sandbox, name);
            Root = Path.Combine(folder, "工程");
            Archive = Path.Combine(folder, ".MingCleanUp.Vault", "private");
            StorePath = Path.Combine(folder, "state");
            Store = new LocalStore(StorePath);
            Directory.CreateDirectory(Root);
            File.WriteAllText(Path.Combine(Root, "package.json"), "{}");
            Paths = [Make(1), Make(2), Make(3)];
        }
        string Make(int number)
        {
            string dir = Path.Combine(Root, "output", "v" + number);
            Directory.CreateDirectory(dir);
            string file = Path.Combine(dir, "预览.png");
            File.WriteAllBytes(file, [(byte)number, 6, 8, 0]);
            return file;
        }

        public string Hash(string path) => Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path)));
        public PreviewManifest[] Approved => Manifest == null ? [] : [Manifest];
        public ScanReport Scan() => new ScanEngine(Approved).Scan(new ScanOptions(Root, Deep: true), null, default);

        public ReviewPlan Plan()
        {
            var report = Scan();
            var selected = Paths.Take(2).Select(p => new Pick(report.Items.Single(x => x.Path == p),
                report.Items.Single(x => x.Path == Paths.Last()), FileProof.Read(p), FileProof.Read(Paths.Last()))).ToList();
            return ReviewPlan.Build(report, selected, []);
        }

        public VaultService Service(params string[] exclusions) => new(Store, exclusions, Approved, Archive);
        public VaultService Interrupted() => new(Store, [], Approved, Archive) { AfterPhysicalChange = _ => throw new SimulatedExit() };
        public void Restart()
        {
            Store.Dispose();
            Store = new LocalStore(StorePath);
        }
        public Receipt Entry(int n) => Service().Records().Single(x => x.Source.Path == Paths[n]);
        public void Dispose() => Store.Dispose();
    }

    static void Basic()
    {
        using var c = new Case("basic");
        var service = c.Service();
        var plan = c.Plan();
        var id = plan.Items[0].Id;
        Reject<InvalidOperationException>(() => service.Isolate(plan, ["forged"]), "unselected identifier rejected");
        var proof = FileProof.Read(c.Paths[0]);
        var result = service.Isolate(plan, [id]);
        Check(result.Completed == 1 && result.AvailableChange == 0, "move one, report zero space freed    " + result.Items[0].Message);
        Check(!File.Exists(c.Paths[0]) && c.Paths.Skip(1).All(File.Exists), "withdrawn and retained files unchanged");
        Reject<InvalidOperationException>(() => service.Isolate(plan, [id]), "duplicate confirmation rejected");
        c.Restart();
        service = c.Service();
        var receipt = c.Entry(0);
        Check(receipt.InVault && DiskGuard.Inspect(service.ArchivePath(receipt)) == proof.Stamp, "journal and original identity after restart");
        File.WriteAllText(c.Paths[0], "do not replace");
        var occupied = service.Restore(receipt);
        Check(occupied.Completed == 0 && File.ReadAllText(c.Paths[0]) == "do not replace" && c.Entry(0).InVault, "restore conflict never overwrites");
        var other = Path.Combine(c.Root, "保留的副本.png");
        var restored = service.Restore(c.Entry(0), other);
        Check(restored.Completed == 1 && c.Hash(other) == proof.Digest && c.Entry(0).State == Step.Restored, "restore to another name");
        Reject<IOException>(() => service.Restore(receipt), "stale restore record rejected");
    }

    static void Halt()
    {
        using var c = new Case("interrupt");
        var plan = c.Plan();
        Reject<SimulatedExit>(() => c.Interrupted().Isolate(plan, plan.Items.Select(x => x.Id)), "simulated interruption after physical move");
        c.Restart();
        var s = c.Service();
        Check(s.Records().Count(x => x.Pending) == 2 && s.Reconcile() == 2, "interrupted moves reconciled on restart");
        Check(c.Entry(0).InVault && c.Entry(1).State == Step.Stopped && File.Exists(c.Paths[1]) && !File.Exists(c.Paths[0]),
            "resume only reconciles, does not run outstanding work");
        Reject<SimulatedExit>(() => c.Interrupted().Restore(c.Entry(0)), "simulated interruption after restoration");
        c.Restart();
        Check(c.Service().Reconcile() == 1 && c.Entry(0).State == Step.Restored && c.Paths.All(File.Exists), "recover completed restore");
    }

    static void Alter(string path)
    {
        DateTime when = File.GetLastWriteTimeUtc(path);
        var data = File.ReadAllBytes(path);
        data[0] ^= 1;
        File.WriteAllBytes(path, data);
        File.SetLastWriteTimeUtc(path, when);
    }

    static void Guard()
    {
        using var c = new Case("guards");
        var report = c.Scan();
        var keeper = report.Items.Single(f => f.Path == c.Paths.Last());
        var item = report.Items.Single(f => f.Path == c.Paths[0]);
        var pick = new Pick(item, keeper, FileProof.Read(item.Path), FileProof.Read(keeper.Path));
        var software = item with { Category = Category.Software, Eligibility = Eligibility.Selectable, NeedsKeeper = false };
        var faulty = new ScanReport { Root = report.Root, Items = [software] };
        Reject<IOException>(() => ReviewPlan.Build(faulty, [pick with { File = software }], []), "software cannot enter a plan even with invalid selectable state");
        Check(new Workspace().Locked(software) && AgentPlan.Limit(software, null, false) == AdviceTier.Keep,
            "software cannot be unlocked by UI or model classification");
        Reject<IOException>(() => ReviewPlan.Build(report, [pick with { ReviewedSource = null }], []), "manual proof required");
        Reject<IOException>(() => ReviewPlan.Build(report, [pick with { Keeper = item }], []), "sole copy cannot be keeper");
        Reject<IOException>(() => ReviewPlan.Build(report, [pick], [c.Root]), "manual protection blocks the plan");
        Alter(keeper.Path);
        Reject<IOException>(() => ReviewPlan.Build(report, [pick], []), "changed keeper after preview and before review rejected");
        Alter(keeper.Path);
        var plan = c.Plan();
        Alter(c.Paths[1]);
        var result = c.Service().Isolate(plan, plan.Items.Select(x => x.Id));
        Check(result.Completed == 0 && c.Paths.All(File.Exists), "same-size same-time change freezes complete group");
        plan = c.Plan();
        var blocked = c.Service(c.Paths[1]).Isolate(plan, plan.Items.Select(x => x.Id));
        Check(blocked.Completed == 0 && c.Paths.All(File.Exists), "protection added after review freezes group");
        plan = c.Plan();
        using (var open = new FileStream(c.Paths[1], FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            var busy = c.Service().Isolate(plan, plan.Items.Select(x => x.Id));
            Check(busy.Completed == 0 && c.Paths.All(File.Exists), "busy file cannot cause partial group move");
        }
        plan = c.Plan();
        var folder = Path.GetDirectoryName(c.Paths[1])!;
        var changed = folder + "-original";
        Directory.Move(folder, changed);
        Directory.CreateDirectory(folder);
        File.Move(Path.Combine(changed, "预览.png"), c.Paths[1]);
        Check(c.Service().Isolate(plan, plan.Items.Select(x => x.Id)).Completed == 0 && c.Paths.All(File.Exists),
            "same file under a replaced parent blocked");
        plan = c.Plan();
        File.WriteAllText(c.Paths[1] + ":extra", "private content");
        Check(c.Service().Isolate(plan, plan.Items.Select(x => x.Id)).Completed == 0 && c.Paths.All(File.Exists),
            "alternate stream added after review freezes group");
    }

    static void Manifest()
    {
        using var c = new Case("manifest");
        var input = Path.Combine(c.Root, "control.psd");
        File.WriteAllBytes(input, [8, 7, 6]);
        c.Manifest = new PreviewManifest(1, c.Root, c.Paths.Take(2)
            .Select(p => new PreviewRecord(Path.GetRelativePath(c.Root, p), c.Hash(p),
                [new PreviewInput("control.psd", c.Hash(input))])).ToArray());
        var plan = c.Plan();
        Check(plan.Items.All(x => x.Inputs.Count == 1), "batch approval includes rechecked proof of input");
        Alter(input);
        Check(c.Service().Isolate(plan, plan.Items.Select(x => x.Id)).Completed == 0 && c.Paths.All(File.Exists), "changed input blocks group");
        Alter(input);
        plan = c.Plan();
        c.Manifest = null;
        Check(c.Service().Isolate(plan, plan.Items.Select(x => x.Id)).Completed == 0 && c.Paths.All(File.Exists), "revoked trust blocks batch");
    }

    static void Failure()
    {
        using var c = new Case("failure");
        var plan = c.Plan();
        var service = c.Service();
        var cancelled = new CancellationToken(true);
        Reject<OperationCanceledException>(() => service.Isolate(plan, plan.Items.Select(x => x.Id), token: cancelled),
            "cancel before journal leaves files untouched");
        plan = c.Plan();
        c.Store.Dispose();
        Reject<ObjectDisposedException>(() => service.Isolate(plan, plan.Items.Select(x => x.Id)), "unavailable journal halts operation");
        c.Restart();
        Check(c.Paths.All(File.Exists) && c.Service().Records().Count == 0, "no moves executed after cancellation or log failure");
    }
}
