using System.Text.Json;
using MingCleanUp.Core;
using MingCleanUp.Services;

internal static partial class Tests
{
    sealed class StubClient(Func<IReadOnlyList<AgentFacts>, int, CancellationToken, Task<IReadOnlyList<AgentAdvice>>> run) : IAnalysisProvider
    {
        internal int Calls;
        public string Name => "TestProvider";
        public Task<AgentStatus> CheckAsync(CancellationToken token) => Task.FromResult(new AgentStatus(true, "OK"));
        public Task<IReadOnlyList<AgentAdvice>> AnalyzeAsync(IReadOnlyList<AgentFacts> items, CancellationToken token) =>
            run(items, ++Calls, token);
    }

    static AgentAdvice Suggest(AgentFacts item) => new(item.Id, item.Limit, "用途", "现有证据", "确认方法");

    static async Task AgentChecks()
    {
        var now = new DateTime(2026, 6, 15, 12, 0, 0, DateTimeKind.Utc);
        var file = new Finding
        {
            Path = @"D:\敏感目录\privatev1.png", Category = Category.Iteration, Group = "iteration:secret-path",
            Label = "待核实预览", Reason = "Project: secret-project", Evidence = "secret-evidence",
            Digest = "secret-digest", Project = "secret-project", FileId = "secret-id", Inputs = ["secret-input"],
            Eligibility = Eligibility.Batch, IsPreview = true, NeedsKeeper = true, ModifiedUtc = now.AddDays(-49), Size = 1 << 24
        };
        var keeper = file with { Path = @"D:\敏感目录\privatev2.png", ModifiedUtc = now.AddDays(-5) };
        var backup = new Finding
        {
            Path = @"D:\某人\机密.bak", Category = Category.Residue, Label = "疑似残留",
            Eligibility = Eligibility.Locked, ModifiedUtc = now.AddDays(-181)
        };
        var personal = new Finding
        {
            Path = @"D:\某人\私人.secret-suffix", Category = Category.Personal, Label = "secret-label",
            Eligibility = Eligibility.Manual, IsPersonal = true, ModifiedUtc = now.AddDays(1)
        };
        var cache = new Finding
        {
            Path = @"D:\private\analysis.cpython-312.pyc", Category = Category.Cache, Label = "可重建的缓存子项",
            Reason = "Python 自定义不外传", Eligibility = Eligibility.Selectable
        };
        Finding[] files = [file, keeper, backup, personal, cache];
        var keep = new Dictionary<string, Finding> { [file.Group] = keeper };
        var plan = AgentPlan.Create(files, files, keep, false, now);
        var facts = plan.Select(f => f.Facts).ToArray();
        var prompt = AgentProtocol.Prompt(facts);
        Check(new[] { "D:", "secret", "private", "机密", "某人", "敏感", "自定义", "私人", "analysis.cpython" }
            .All(s => !prompt.Contains(s, StringComparison.OrdinalIgnoreCase)), "no paths, names, free-form labels, IDs, hashes, evidence or private extensions in default prompt");
        Check(facts[0] is { NewerPreviews: 1, GroupSize: 2, VerifiedInputs: 1, DaysSinceModified: 49, MiB: 16 } &&
            facts[0].Group == facts[1].Group && facts[0].Limit == AdviceTier.Rebuild && facts[1].Limit == AdviceTier.Keep,
            "group context, days since modification, trusted preview and selected keeper");
        Check(facts[2] is { Format: ".bak", Limit: AdviceTier.Keep } && facts[3] is { Limit: AdviceTier.Review, DaysSinceModified: null } &&
            facts[4] is { Limit: AdviceTier.Rebuild, Kind: "Python 字节码缓存" }, "backup locked, personal manual, cache regeneration distinguished");
        var named = AgentPlan.Create([file], files, new Dictionary<string, Finding>(), true, now).Single().Facts;
        Check(named.Name == "privatev1.png" && named.Limit == AdviceTier.Review && !AgentProtocol.Payload([named]).Contains("敏感目录"),
            "opt-in basename only and no rebuild priority without a keeper");
        var lockedCache = cache with { Path = @"D:\.ssh\__pycache__\private.pyc" };
        Check(AgentPlan.Create([lockedCache], [lockedCache], keep, true, now)[0].Facts is { Limit: AdviceTier.Keep, Name: null },
            "additional desktop protections take precedence even for a recognized cache");
        var older = file with { Path = @"D:\secret\v2\preview.png", ModifiedUtc = now };
        var newer = file with { Path = @"D:\secret\v12\preview.png", ModifiedUtc = now.AddDays(-1) };
        Check(AgentPlan.Create([older], [older, newer], keep, false, now)[0].Facts is
            { VersionNumber: 2, HigherNumberedPreviews: 1, NewerPreviews: 0, Name: null },
            "version numbers and actual edit order stay separate without folder disclosure");
        var fakeDir = file with { IsDirectory = true, Path = @"D:\secret-private" };
        Check(AgentPlan.Create([fakeDir], [fakeDir], keep, true, now)[0].Facts is { Name: null, Limit: AdviceTier.Keep },
            "directory names excluded and project directories remain locked");
        Check(AgentPlan.Prioritize(files).Take(4).Select(f => f.Category).Distinct().Count() == 4, "overview balances categories");
        var rejected = new StubClient((items, _, _) =>
            Task.FromResult<IReadOnlyList<AgentAdvice>>([
                Suggest(items[0]), Suggest(items[0]), Suggest(items[1]) with { Tier = AdviceTier.Review },
                Suggest(items[2]) with { Tier = AdviceTier.Rebuild }, Suggest(items[3]) with { Tier = AdviceTier.Rebuild },
                Suggest(items[4]), Suggest(items[4]) with { Id = "unrequested" }]));
        var result = await AgentReview.RunAsync(rejected, plan, null, default);
        Check(result.Advice.Count == 1 && result.Advice[cache.Path].Provider == rejected.Name && result.Failure != null,
            "duplicates, unknown IDs and attempts to downgrade keeper, backup or personal checks are excluded");
        var malicious = new StubClient((items, _, _) =>
            Task.FromResult<IReadOnlyList<AgentAdvice>>([
                Suggest(items[0]) with { Reason = "\u202E伪装" }, Suggest(items[1]) with { Title = " " },
                Suggest(items[2]) with { Check = new string('A', 161) }, Suggest(items[3]) with { Tier = (AdviceTier)99 },
                Suggest(items[4]) with { Reason = "a\tb" }]));
        result = await AgentReview.RunAsync(malicious, plan, null, default);
        Check(result.Advice.Count == 0 && result.Failure != null, "unusable response text and undefined tiers rejected");
        var many = Enumerable.Range(0, AgentPlan.BatchSize * 2 + 3)
            .Select(i => cache with { Path = $@"D:\example\{i}.pyc" }).ToArray();
        plan = AgentPlan.Create(many, many, keep, false, now);
        var failure = new StubClient((items, n, _) => n == 2 ? throw new IOException("secret-error-and-credentials")
            : Task.FromResult<IReadOnlyList<AgentAdvice>>(items.Select(Suggest).ToArray()));
        result = await AgentReview.RunAsync(failure, plan, null, default);
        Check(result.Advice.Count == AgentPlan.BatchSize && failure.Calls == 2 && result.Failure != null &&
            !result.Failure.Contains("secret"), "failure keeps successful batch, stops further requests and hides raw errors");
        using var cts = new CancellationTokenSource();
        var cancelled = new StubClient((items, n, token) =>
        {
            if (n == 2) cts.Cancel();
            token.ThrowIfCancellationRequested();
            return Task.FromResult<IReadOnlyList<AgentAdvice>>(items.Select(Suggest).ToArray());
        });
        result = await AgentReview.RunAsync(cancelled, plan, null, cts.Token);
        Check(result.Cancelled && cancelled.Calls == 2 && result.Advice.Count == AgentPlan.BatchSize, "cancellation preserves earlier advice and skips the last batch");
        result = await AgentReview.RunAsync(cancelled, plan, null, cts.Token);
        Check(result.Cancelled && result.Advice.Count == 0 && cancelled.Calls == 2, "cancelled token never starts a request");
        var reordered = new StubClient((items, _, _) => Task.FromResult<IReadOnlyList<AgentAdvice>>(items.Reverse().Select(Suggest).ToArray()));
        result = await AgentReview.RunAsync(reordered, plan, null, default);
        Check(result.Advice.Count == many.Length && reordered.Calls == 3 && result.Advice[many[9].Path].Id == "F10",
            "out-of-order results bind by per-run IDs across batches");
        ProtocolChecks();
        var folder = Path.Combine(sandbox, "settings");
        Check(Workspace.ReadForAnalysis(folder).Protected.Count == 0 && !Directory.Exists(folder), "read-only CLI does not create a settings database");
        using (var db = new LocalStore(folder)) new Workspace { Protected = [@"D:\private"] }.Save(db);
        using var reader = LocalStore.OpenReadOnly(folder)!;
        Check(Workspace.ReadForAnalysis(folder).Protected.Single() == @"D:\private", "CLI reads the same protections as the UI");
        Reject<IOException>(() => reader.Save("app", "options", "attempt"), "read-only settings connection refuses writes");
    }

    static void ProtocolChecks()
    {
        const string item = """{"id":"F01","tier":"keep","title":"备份","reason":"来源未知","check":"确认原件"}""";
        string valid = """{"items":[""" + item + "]}";
        var lines = JsonSerializer.Serialize(new { type = "error", message = "reconnecting" }) + "\n" +
            JsonSerializer.Serialize(new { type = "item.completed", item = new { type = "agent_message", text = valid } }) +
            "\n" + """{"type":"turn.completed"}""";
        Check(CodexProvider.ReadEvents(lines).Single().Tier == AdviceTier.Keep, "a completed Codex retry is accepted");
        Reject<AnalysisException>(() => CodexProvider.ReadEvents(lines[..lines.LastIndexOf('\n')]), "incomplete turn rejected");
        Reject<AnalysisException>(() => CodexProvider.ReadEvents("""{"type":"item.started","item":{"type":"command_execution"}}""" + "\n" + lines), "tool event rejected");
        Reject<AnalysisException>(() => AgentProtocol.Parse("""{"items":[],"items":[]}"""), "duplicate response keys rejected");
        Reject<AnalysisException>(() => AgentProtocol.Parse("""{"items":[],"delete":true}"""), "unexpected command fields rejected");
        Check(AgentProtocol.Parse(valid.Replace(item, item + "," + item)).Count == 0 &&
            AgentProtocol.Parse(valid.Replace("keep", "delete")).Count == 0, "invalid or duplicate recommendation IDs fail closed");
        var start = CodexProvider.StartInfo(@"C:\codex.exe", @"C:\isolated", "schema.json", "gpt-test");
        string command = string.Join(' ', start.ArgumentList);
        Check(!start.UseShellExecute && start.RedirectStandardInput && start.CreateNoWindow &&
            !start.Environment.ContainsKey("OPENAI_API_KEY") && !start.Environment.ContainsKey("CODEX_THREAD_ID") &&
            command.Contains("--sandbox read-only") && command.Contains("--ignore-user-config") && command.Contains("--ephemeral") &&
            command.Contains("--no-subagents") && command.Contains("--disable shell_tool") &&
            command.Contains("--output-schema") && command.EndsWith("--model gpt-test -"), "isolated CLI arguments, input via stdin and no inherited provider secrets");
        Check(CodexProvider.ValidModel("") && CodexProvider.ValidModel("gpt-5.4-mini") &&
            !CodexProvider.ValidModel("--unsafe") && !CodexProvider.ValidModel("bad value"), "model input validation");
        Check(CodexProvider.Failure("unexpected argument --flag").Contains("更新") &&
            CodexProvider.Failure("401").Contains("登录") && CodexProvider.Failure("quota").Contains("额度"),
            "CLI failures give actionable guidance without raw logs");
    }
}
