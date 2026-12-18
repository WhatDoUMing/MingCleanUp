using MingCleanUp.Services;
using MingCleanUp.Core;

internal static partial class Tests
{
    static void Direct()
    {
        using var c = new Case("direct");
        var plan = c.Plan();
        var service = c.Service();
        string id = plan.Items[1].Id;
        var result = service.DeletePermanently(plan, [id]);
        Check(result.Completed == 1 && result.AvailableChange.HasValue && result.Items.Single().Id == id,
            "direct operation with explicit subset and measured disk delta");
        Check(c.Entry(1).State == Step.Deleted && File.Exists(c.Paths[0]) && !File.Exists(c.Paths[1])
            && File.Exists(c.Paths[2]) && !Directory.Exists(c.Archive), "direct deletion does not create vault, preserves unchecked files");
        Reject<InvalidOperationException>(() => service.DeletePermanently(plan, [plan.Items[0].Id]), "permanent confirmation single use");
        Reject<IOException>(() => service.Restore(c.Entry(1)), "cannot restore a deleted record");
    }

    static void ClearVault()
    {
        using var c = new Case("purge");
        var s = c.Service();
        var plan = c.Plan();
        Check(s.Isolate(plan, plan.Items.Select(x => x.Id)).Completed == 2, "isolate both synthetic drafts");
        var stored = s.Records().ToList();
        var victim = c.Entry(0);
        var withdrawn = c.Entry(1);
        Reject<InvalidOperationException>(() => s.Purge([victim], [withdrawn.Id]), "purge outside confirmed subset blocked");
        var result = s.Purge(stored, [victim.Id]);
        Check(result.Completed == 1 && result.AvailableChange != null && c.Entry(0).State == Step.Purged
            && !File.Exists(s.ArchivePath(victim)) && File.Exists(s.ArchivePath(withdrawn)), "purge only confirmed vault object");
        Reject<IOException>(() => s.Purge(stored, [victim.Id]), "vault item cannot be purged twice");
        Check(s.Restore(withdrawn).Completed == 1 && File.Exists(c.Paths[1]), "withdrawn archive can be restored");
    }

    static void Keeper()
    {
        using var c = new Case("keeper");
        var s = c.Service();
        var plan = c.Plan();
        Check(s.Isolate(plan, plan.Items.Select(x => x.Id)).Completed == 2, "quarantine before keeper swap");
        var original = c.Paths.Last();
        var when = File.GetLastWriteTimeUtc(original);
        var backup = original + ".prior";
        File.Move(original, backup);
        File.WriteAllBytes(original, File.ReadAllBytes(backup));
        File.SetLastWriteTimeUtc(original, when);
        var stored = s.Records().ToList();
        Check(s.Purge(stored, stored.Select(x => x.Id)).Completed == 0
            && stored.All(x => File.Exists(s.ArchivePath(x))) && s.Records().All(x => x.InVault),
            "same-name, same-time, byte-identical replacement of keeper blocks whole group purge");
        File.Move(original, original + ".new");
        File.Move(backup, original);
        Alter(original);
        stored = s.Records().ToList();
        Check(s.Purge(stored, stored.Select(x => x.Id)).Completed == 0 && s.Records().All(x => x.InVault),
            "same identity, same timestamp but changed keeper contents blocks purge");
        foreach (var record in s.Records())
            Check(s.Restore(record).Completed == 1, "restoration possible after keeper change");
    }

    static void Emergency()
    {
        using var c = new Case("permanent-stop");
        var plan = c.Plan();
        Reject<SimulatedExit>(() => c.Interrupted().DeletePermanently(plan, plan.Items.Select(x => x.Id)), "interruption after direct operation");
        c.Restart();
        Check(c.Service().Reconcile() == 2 && c.Entry(0).State == Step.Unknown && c.Entry(1).State == Step.Stopped
            && File.Exists(c.Paths[1]) && File.Exists(c.Paths[2]), "interrupted permanent operation is never repeated");
        using var second = new Case("guarded-direct");
        plan = second.Plan();
        Alter(second.Paths[2]);
        Check(second.Service().DeletePermanently(plan, plan.Items.Select(x => x.Id)).Completed == 0 && second.Paths.All(File.Exists),
            "direct group with changed keeper executes zero deletes");
        using var third = new Case("guarded-capsule");
        plan = third.Plan();
        var service = third.Service();
        service.Isolate(plan, plan.Items.Select(x => x.Id));
        var rows = service.Records();
        Alter(service.ArchivePath(rows.Last()));
        Check(service.Purge(rows, rows.Select(x => x.Id)).Completed == 0 && rows.All(r => File.Exists(service.ArchivePath(r))),
            "modified archive freezes group purge");
    }
}
