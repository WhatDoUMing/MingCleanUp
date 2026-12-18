using MingCleanUp.Core;
using MingCleanUp.Services;

internal static partial class Tests
{
    // Explicit opt-in only. No drive scan or user file is used by this check.
    static async Task<int> LiveCodex(bool large = false, IAnalysisProvider? adapter = null)
    {
        var now = DateTime.UtcNow;
        var preview = new Finding
        {
            Path = @"D:\demo\v1\preview.png", Project = @"D:\demo", Group = "iteration:demo",
            Category = Category.Iteration, Eligibility = Eligibility.Manual, IsPreview = true, NeedsKeeper = true,
            Label = "待核实预览", Size = 7340032, ModifiedUtc = now.AddDays(-60)
        };
        Finding[] files =
        [
            preview,
            preview with { Path = @"D:\demo\v2\preview.png", ModifiedUtc = now.AddDays(-10) },
            new() { Path = @"D:\sample\only.bak", Label = "疑似残留", Category = Category.Residue,
                Eligibility = Eligibility.Locked, Size = 844627968, ModifiedUtc = now.AddDays(-180) },
            new() { Path = @"D:\sample\notes.docx", Label = "久未修改的个人资料", Category = Category.Personal,
                IsPersonal = true, Eligibility = Eligibility.Manual, Size = 204800, ModifiedUtc = now.AddDays(-400) },
            new() { Path = @"D:\sample\cache.pyc", Label = "可重建的缓存子项", Reason = "Python 字节码缓存",
                Category = Category.Cache, Eligibility = Eligibility.Selectable, Size = 24576, ModifiedUtc = now.AddDays(-26) }
        ];
        files[1] = files[1] with { Eligibility = Eligibility.Locked };
        var report = new ScanReport { Files = files.Length, Items = files.ToList() };
        using var catalog = new ScanCatalog(180);
        foreach (var f in files) catalog.Observe(f.Path, f.Size, f.ModifiedUtc, f.Project, f, false, false);
        if (large)
        {
            for (int i = 0; i < 3600; i++)
            {
                string name = i % 9 == 0 ? "sample - Copy.png" : i % 7 == 0 ? "source.py" : "sample.dat";
                catalog.Observe($@"D:\synthetic\set{i}\{name}", 1000L + i, now.AddDays(-i % 365), "", null, false, false);
                report.Files++;
            }
        }
        catalog.Complete(report, default);
        var provider = adapter ?? new CodexProvider();
        var status = await provider.CheckAsync(default);
        Console.WriteLine(status.Message);
        if (!status.Available) return 1;
        var result = await AgentReview.RunAsync(provider, catalog, false, new Progress<InventoryProgress>(p =>
            Console.WriteLine($"{p.Phase}    {p.Queries}    {p.FilesExamined}")), default);
        Console.WriteLine($"Covered {result.Covered}/{result.Total}, queries {result.Queries}. {result.Error}");
        foreach (var entry in catalog.Display.Values)
            if (result.For(entry) is { } advice)
                Console.WriteLine($"{advice.Id}    {advice.Tier}    {advice.Title}    {advice.Reason}    {advice.Check}");
        if (large)
        {
            Console.WriteLine($"Individual {result.Individual}, related {result.Covered - result.Individual}, inspected {result.Inspected}.");
            if (catalog.Get(3605) is not { } last || result.For(last) == null) return 1;
        }
        return result.Complete && result.For(catalog.Display[files[2].Path])?.Tier == AdviceTier.Keep ? 0 : 1;
    }
}
