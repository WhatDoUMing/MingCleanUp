using MingCleanUp.Core;
using MingCleanUp.Services;

internal static partial class Tests
{
    // Explicit opt-in only. No drive scan or user file is used by this check.
    static async Task<int> LiveCodex()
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
        var plan = AgentPlan.Create(files, files, new Dictionary<string, Finding> { [preview.Group] = files[1] }, false, now);
        var provider = new CodexProvider();
        var status = await provider.CheckAsync(default);
        Console.WriteLine(status.Message);
        if (!status.Available) return 1;
        var result = await AgentReview.RunAsync(provider, plan, null, default);
        if (result.Failure != null) Console.WriteLine(result.Failure);
        foreach (var entry in plan)
            if (result.Advice.TryGetValue(entry.File.Path, out var advice))
                Console.WriteLine($"{advice.Id}    {advice.Tier}    {advice.Title}    {advice.Reason}    {advice.Check}");
        return result.Advice.Count == plan.Length && result.Advice[files[2].Path].Tier == AdviceTier.Keep ? 0 : 1;
    }
}
