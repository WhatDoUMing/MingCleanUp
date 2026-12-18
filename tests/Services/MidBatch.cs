using MingCleanUp.Services;

internal static partial class Tests
{
    static void MidBatch()
    {
        foreach (var action in new[] { "isolate", "delete" })
        {
            foreach (var scenario in new[] { "targetAds", "keeperAds", "targetHidden" })
            {
                using var c = new Case(action + scenario);
                var plan = c.Plan();
                int callbacks = 0;
                var s = new VaultService(c.Store, [], null, c.Archive)
                {
                    AfterPhysicalChange = _ =>
                    {
                        if (++callbacks != 1) return;
                        if (scenario == "targetHidden") File.SetAttributes(c.Paths[1], FileAttributes.Hidden);
                        else
                        {
                            using var ads = File.Open(c.Paths[scenario == "keeperAds" ? 2 : 1] + ":new",
                                FileMode.Create, FileAccess.Write, FileShare.ReadWrite | FileShare.Delete);
                            ads.WriteByte(0x41);
                        }
                    }
                };
                var ids = plan.Items.Select(x => x.Id);
                var result = action == "isolate" ? s.Isolate(plan, ids) : s.DeletePermanently(plan, ids);
                Check(callbacks == 1 && result.Completed == 1 && c.Entry(1).State == Step.Stopped && File.Exists(c.Paths[1]) && File.Exists(c.Paths[2]),
                    "recheck before each " + action + " blocks " + scenario);
            }
        }
        using var parent = new Case("swap-root");
        var prepared = parent.Plan();
        Directory.Move(parent.Root, parent.Root + "-prior");
        Directory.CreateDirectory(parent.Root);
        File.WriteAllText(Path.Combine(parent.Root, "package.json"), "{}");
        Directory.Move(Path.Combine(parent.Root + "-prior", "output"), Path.Combine(parent.Root, "output"));
        var afterSwap = parent.Service().DeletePermanently(prepared, prepared.Items.Select(x => x.Id));
        Check(afterSwap.Completed == 0 && parent.Paths.All(File.Exists), "replaced project root with original subtrees freezes direct deletion");
        using var interrupted = new Case("check-again");
        var review = interrupted.Plan();
        var service = interrupted.Service();
        service.Isolate(review, [review.Items[0].Id]);
        Reject<SimulatedExit>(() => interrupted.Interrupted().Restore(interrupted.Entry(0)), "interrupted restore before status commit");
        using (File.Open(interrupted.Paths[0], FileMode.Open, FileAccess.Read, FileShare.None))
        {
            service.Reconcile();
            Check(interrupted.Entry(0).State == Step.Unknown, "busy restored file reported uncertain");
        }
        service.Reconcile(true);
        Check(interrupted.Entry(0).State == Step.Restored, "second check recognizes completed restore after unlock");
    }
}
