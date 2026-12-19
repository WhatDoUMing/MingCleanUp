using MingCleanUp.Core;
using MingCleanUp.Services;

internal static partial class Tests
{
    static void ManualSelection()
    {
        var root = Directory.CreateDirectory(Path.Join(sandbox, "manual")).FullName;
        var path = Path.Join(root, "选择.txt");
        var other = Path.Join(root, "其他.txt");
        var replacement = Path.Join(root, "替换.txt");
        File.WriteAllText(path, "aaaa");
        File.WriteAllText(other, "bbbb");
        File.WriteAllText(replacement, "cccc");
        var proof = FileProof.Read(path);
        var stamp = proof.Stamp;
        var scan = new ScanReport { Root = root, Files = 3 };
        using var catalog = new ScanCatalog(180);
        catalog.Observe(path, stamp.Size, stamp.ModifiedUtc, "", null, false, false, manualFileId: stamp.FileId);
        catalog.Observe(other, 4, stamp.ModifiedUtc, "", null, false, true, manualFileId: FileProof.Read(other).Stamp.FileId);
        catalog.Observe(replacement, 4, stamp.ModifiedUtc, "", null, false, false, manualFileId: FileProof.Read(replacement).Stamp.FileId);
        scan.Items.Add(new Finding { Path = replacement, Category = Category.Duplicate, Eligibility = Eligibility.Locked });
        catalog.Complete(scan, default);
        var rows = catalog.Page(null, 0, 3);
        Check(rows[0].CanReview && !rows[1].CanReview && !rows[2].CanReview,
            "restricted and reclassified duplicate rows cannot take the manual route");
        var session = new InventorySession(catalog, false);
        session.Call("inventory", default);
        var wire = session.Call("inspect", default);
        Check(!wire.Contains("CanReview", StringComparison.OrdinalIgnoreCase) && !wire.Contains(stamp.FileId) &&
            !wire.Contains("选择.txt"), "private inventory identifiers and local selection state are never shared");
        Reject<InvalidOperationException>(() => catalog.ManualFile(scan, rows[0] with { Path = other }), "forged manual row");
        Reject<InvalidOperationException>(() => catalog.ManualFile(new ScanReport { Root = root }, rows[0]), "manual row from another scan");
        Reject<InvalidOperationException>(() => catalog.ManualFile(scan, rows[1]), "restricted row");
        var target = catalog.ManualFile(scan, rows[0]);
        var pick = new Pick(target, ReviewedSource: proof);
        Reject<InvalidOperationException>(() => ReviewPlan.Build(scan, [pick with { File = target with { } }], []), "cloned inventory finding");
        Reject<IOException>(() => ReviewPlan.Build(scan, [new Pick(target)], []), "manual inventory selection needs exact reviewed proof");
        Reject<IOException>(() => ReviewPlan.Build(scan, [pick], [root]), "new exclusion overrides manual eligibility");
        var large = target with { Category = Category.Large, IsPersonal = false };
        scan.Items.Add(large);
        Reject<IOException>(() => ReviewPlan.Build(scan, [new Pick(large)], []), "standalone large files always require proof");
        Check(ReviewPlan.Build(scan, [new Pick(large, ReviewedSource: proof)], []).Items.Count == 1, "verified standalone large file is eligible");
        var changed = large with { Eligibility = Eligibility.Selectable };
        scan.Items.Add(changed);
        Reject<IOException>(() => ReviewPlan.Build(scan, [new Pick(changed, ReviewedSource: proof)], []), "large file cannot be made batch-selectable");
        var plan = ReviewPlan.Build(scan, [pick], []);
        File.SetLastWriteTimeUtc(replacement, stamp.ModifiedUtc);
        File.Move(replacement, path, true);
        Reject<IOException>(() => ReviewPlan.Build(scan, [pick], []), "same-name, same-size, same-time replacement fails before review");
        using var store = new LocalStore(Path.Join(sandbox, "manual-state"));
        var vault = new VaultService(store, [], null, Path.Join(sandbox, ".MingCleanUp.Vault", "manual"));
        var result = vault.DeletePermanently(plan, [plan.Items.Single().Id]);
        Check(result.Completed == 0 && File.ReadAllText(path) == "cccc" && File.ReadAllText(other) == "bbbb",
            "same metadata replacement after review is never deleted");
    }
}
