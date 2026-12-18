using System.Text.Json;
using System.Text.Json.Nodes;
using MingCleanUp.Core;
using MingCleanUp.Services;

internal static partial class Tests
{
    static ScanCatalog Synthetic(Finding[] files)
    {
        var catalog = new ScanCatalog(180);
        foreach (var f in files) catalog.Observe(f.Path, f.Size, f.ModifiedUtc, f.Project, f, false, false);
        catalog.Complete(new ScanReport { Files = files.Length, Items = [.. files] }, default);
        return catalog;
    }

    static async Task InventoryChecks(Finding[] files)
    {
        using var catalog = Synthetic(files);
        var provider = new InventoryDouble();
        Task<InventoryReview> Run(CancellationToken token = default) => AgentReview.RunAsync(provider, catalog, false, null, token);
        var report = await Run();
        Check(provider.Calls == 1 && report is { Complete: true, Individual: 5, Covered: 5, Queries: 2, Inspected: 5 } &&
            catalog.Display.Values.All(r => report.For(r) is { Shared: false, Provider: "Codex" }), "one full task binds every small-scan ID");
        var versions = new[]
        {
            files[0] with { Path = @"D:\synthetic\v1\preview.png", ModifiedUtc = DateTime.UtcNow },
            files[0] with { Path = @"D:\synthetic\v11\preview.png", ModifiedUtc = DateTime.UtcNow.AddDays(-25) }
        };
        using (var comparison = Synthetic(versions))
        {
            var single = comparison.Groups.Single();
            Check(single.Formats[".png"] == 2 && single.WithNewerPreview == 1 && single.WithHigherVersion == 1 &&
                comparison.Get(1) is { HigherVersion: true, NewerPreview: false, Peers: 1 } &&
                comparison.Get(2) is { HigherVersion: false, NewerPreview: true, Peers: 1 },
                "version order and edit order independently aggregated over all members");
        }
        var wire = provider.Summary + provider.Details;
        Check(new[] { "secret", "敏感", "private", "某人", "机密", "analysis.cpython", "自定义", @"D:" }
            .All(s => !wire.Contains(s, StringComparison.OrdinalIgnoreCase)), "no names, raw paths, labels, digests, private formats or IDs on default wire");
        var session = new InventorySession(catalog, true);
        Reject<ArgumentException>(() => session.Call("inspect", default), "no details before inventory");
        Reject<ArgumentException>(() => session.Call("sql", default), "only inventory and inspect accepted");
        Reject<ArgumentException>(() => session.Call("inventory", JsonSerializer.SerializeToElement(new { path = "private" })),
            "query cannot expand the scan root");
        session.Call("inventory", default);
        Reject<ArgumentOutOfRangeException>(() => session.Call("inspect", JsonSerializer.SerializeToElement(new { count = 400 })),
            "detail lookups bounded");
        Reject<ArgumentException>(() => session.Call("inspect", JsonSerializer.SerializeToElement(new { related = "F2" })),
            "related id must be observed");
        var detail = session.Call("inspect", JsonSerializer.SerializeToElement(new { count = 1 }));
        Check(detail.Contains("privatev1.png") && !detail.Contains("敏感目录"), "approved names never include the parent");
        var related = session.Call("inspect", JsonSerializer.SerializeToElement(new { related = "F1" }));
        Check(related.Contains("privatev2.png") && !related.Contains("机密"), "on-demand lookup scoped to related previews");
        var bad = InventoryBridge.Respond(session, """{"id":1,"method":"tools/call","params":{"name":"delete","arguments":{}}}""");
        Check(bad.Contains("\"isError\":true") && !bad.Contains("private"), "pipe rejects actions without leaking inventory");
        var methods = JsonNode.Parse(InventoryBridge.Respond(session, """{"id":1,"method":"tools/list"}"""))!;
        Check(methods["result"]!["tools"]!.AsArray().Select(t => (string)t!["name"]!).SequenceEqual(["inventory", "inspect"]),
            "the bridge registers two read-only tools");

        async Task Invalid(Action<JsonObject> breakResult, string why)
        {
            provider.Override = (s, _) =>
            {
                var response = InventoryDouble.Answer(s.Call("inventory", default), s.Call("inspect", default));
                breakResult(response);
                return Task.FromResult(response.ToJsonString());
            };
            var invalid = await Run();
            Check(!invalid.Complete && invalid.Covered == 0 && invalid.Error != null && invalid.For(catalog.Get(1)!) == null, why);
        }
        await Invalid(x => x["scan"] = "stale", "stale scan discarded");
        await Invalid(x => x["items"]!.AsArray().RemoveAt(1), "omitted file cannot produce coverage");
        await Invalid(x => x["items"]![1]!["id"] = "F1", "duplicate file rejected");
        await Invalid(x => x["items"]![0]!["id"] = "F42", "invented file rejected");
        await Invalid(x => x["items"]![2]!["tier"] = "rebuild", "cannot demote locked backup");
        await Invalid(x => x["items"]![3]!["tier"] = "rebuild", "cannot demote personal records");
        await Invalid(x => x["items"]![0]!["tier"] = "delete", "unknown tier rejected");
        await Invalid(x => x["items"]![0]!["reason"] = "\u202E伪装", "hidden formatting rejected");
        await Invalid(x => x["items"]![0]!["check"] = new string('A', 161), "long output rejected");
        await Invalid(x => x["delete"] = true, "unexpected instructions rejected");
        provider.Override = (s, _) =>
        {
            var payload = InventoryDouble.Answer(s.Call("inventory", default), s.Call("inspect", default)).ToJsonString();
            return Task.FromResult("{\"items\":[]," + payload[1..]);
        };
        Check((await Run()).Error != null, "duplicate JSON properties rejected");
        provider.Override = (_, _) => throw new IOException("secret credentials");
        Check((await Run()).Error is { } safe && !safe.Contains("secret"), "provider failure hides raw exceptions");
        using var stop = new CancellationTokenSource();
        provider.Override = (s, _) =>
        {
            string response = InventoryDouble.Answer(s.Call("inventory", default), s.Call("inspect", default)).ToJsonString();
            stop.Cancel();
            return Task.FromResult(response);
        };
        Check((await Run(stop.Token)) is { Cancelled: true, Covered: 0 }, "late response ignored after stop");
        int calls = provider.Calls;
        Check((await Run(stop.Token)).Cancelled && provider.Calls == calls, "cancelled task never starts");
        provider.Override = null;
        Check((await Run()).Complete && provider.Calls == calls + 1, "retry reuses local snapshot");
        using var empty = Synthetic([]);
        var emptyResult = await AgentReview.RunAsync(provider, empty, false, null, default);
        Check(emptyResult.Total == 0 && provider.Calls == calls + 1, "empty scan does not contact an agent");
    }

    static async Task<int> CatalogStress()
    {
        var timer = System.Diagnostics.Stopwatch.StartNew();
        var now = DateTime.UtcNow;
        using var catalog = new ScanCatalog(180);
        var scan = new ScanReport { Files = 1_000_000 };
        string[] samples = ["main.cs", "icon.png", "build.dll", "origin.psd", "cache.tmp", "副本.jpg", "sample.data",
            "blob", "测试.json", "course.pdf", "app.exe", "archive.zip", "volume.vhd", "book.docx", "sound.wav",
            "render.mp4", "image.bmp", "data.sav"];
        for (int i = 1; i <= scan.Files; i++)
        {
            string project = $@"D:\benchmark\scope-{i % 341}\synthetic-project-{i % 233}\Output\test";
            string path = $@"{project}\v{i % 99}\{i}-{samples[i % samples.Length]}";
            long size = i % 513 + i % 313;
            var modified = now.AddDays(-i % 811);
            Finding? item = null;
            if (i % 167 == 0 && scan.Items.Count < 3000)
            {
                item = new Finding { Category = Category.Large, Path = path, Label = "大文件",
                    Size = size, ModifiedUtc = modified, Eligibility = Eligibility.Locked };
                scan.Items.Add(item);
            }
            catalog.Observe(path, size, modified, i % 4 == 0 ? project : "", item, false, false);
        }
        catalog.Complete(scan, default);
        Console.WriteLine($"Indexed {catalog.Files:N0} synthetic records in {timer.ElapsedMilliseconds} ms.");
        var fake = new InventoryDouble();
        var review = await AgentReview.RunAsync(fake, catalog, false, null, default);
        timer.Restart();
        var last = catalog.Page(null, 0, 80, "1000000-").Single();
        using var process = System.Diagnostics.Process.GetCurrentProcess();
        Console.WriteLine($"Last record search {timer.ElapsedMilliseconds} ms. Peak working set {process.PeakWorkingSet64 / 1048576d:F1} MiB.");
        Check(fake.Calls == 1 && review.Complete && review.Covered == scan.Files && last.Number == scan.Files &&
            review.For(last) != null, "one full task covers one million records, including the last unmatched file");
        return 0;
    }

    static async Task LargeInventory()
    {
        string root = Directory.CreateDirectory(Path.Combine(sandbox, "full-scan")).FullName;
        for (int i = 0; i < 3030; i++) File.WriteAllText(Path.Combine(root, $"test-{i}.bak"), "synthetic");
        string unknown = Path.Combine(root, "未分类小文件.unknown");
        File.WriteAllText(unknown, "test");
        string kept = Path.Combine(root, "kept.unknown");
        File.WriteAllText(kept, "private");
        File.WriteAllText(Path.Combine(Directory.CreateDirectory(Path.Combine(root, ".git")).FullName, "config"), "hidden");
        string skip = Directory.CreateDirectory(Path.Combine(root, "excluded")).FullName;
        File.WriteAllText(Path.Combine(skip, "excluded.bak"), "hidden");
        using var catalog = new ScanCatalog(180, [kept]);
        var scan = new ScanEngine().Scan(new ScanOptions(root, Exclusions: [skip]), null, default, catalog);
        Check(scan.Items.Count == 3000 && scan.FindingsOmitted == 30 && catalog.Files == 3031 &&
            catalog.Excluded == 2 && catalog.Skipped == 1 && catalog.Groups.Sum(g => g.Count) == catalog.Count,
            "uncapped inventory beyond 3000 candidates, protected records and gaps counted separately");
        using (var handoff = new ChatHandoff(catalog))
        {
            var task = JsonNode.Parse(handoff.Request())!;
            var reply = InventoryDouble.Answer(task["inventory"]!.ToJsonString(), task["inspect"]!.ToJsonString());
            Check(task["inspect"]!["files"]!.AsArray().Count == catalog.Groups.Count &&
                handoff.Submit(reply.ToJsonString()) is { Complete: true, Covered: 3031, Individual: 0 },
                "manual handoff includes all groups and examples without selecting a batch");
        }
        var other = catalog.Page(null, 0, 1, "未分类").Single();
        Check(other.Path == unknown && !catalog.Display.ContainsKey(unknown) && catalog.Page(null, 0, 10, "kept").Count == 0 &&
            catalog.Page(null, 0, 10, "excluded").Count == 0, "uncategorized files discoverable, exclusions stay private");
        var provider = new InventoryDouble();
        Task<InventoryReview> Run() => AgentReview.RunAsync(provider, catalog, false, null, default);
        var result = await Run();
        Check(provider.Calls == 1 && result is { Complete: true, Individual: 0, Covered: 3031, Inspected: 40 } &&
            result.For(other) is { Shared: true } && result.For(catalog.Get(3031)!) != null,
            "one conversation covers all groups and explicitly distinguishes inspected files");
        provider.Override = (s, _) =>
        {
            var reply = InventoryDouble.Answer(s.Call("inventory", default), s.Call("inspect", default));
            reply["items"]![0]!["count"] = 20;
            return Task.FromResult(reply.ToJsonString());
        };
        Check((await Run()) is { Complete: false, Covered: 0 }, "incorrect group size invalidates the entire result");
        provider.Override = (s, _) =>
        {
            var reply = InventoryDouble.Answer(s.Call("inventory", default), s.Call("inspect", default));
            reply["items"]!.AsArray().RemoveAt(0);
            return Task.FromResult(reply.ToJsonString());
        };
        Check((await Run()) is { Complete: false, Covered: 0 }, "missing group rejected");
        provider.Override = (s, _) =>
        {
            var reply = InventoryDouble.Answer(s.Call("inventory", default), s.Call("inspect", default));
            reply["items"]!.AsArray().Add(new JsonObject
            {
                ["id"] = "F1", ["count"] = 1, ["tier"] = "keep", ["title"] = "例外", ["reason"] = "用途待确认", ["check"] = "核对来源"
            });
            return Task.FromResult(reply.ToJsonString());
        };
        Check((await Run()) is { Complete: true, Individual: 1, Covered: 3031 } updated &&
            updated.For(catalog.Get(1)!) is { Shared: false, Title: "例外" }, "individual exception replaces group without double-counting");
    }
}
