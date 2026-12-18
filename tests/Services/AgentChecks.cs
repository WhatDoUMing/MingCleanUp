using System.Text.Json;
using MingCleanUp.Core;
using MingCleanUp.Services;

internal static partial class Tests
{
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
        var prompt = AgentProtocol.Payload(facts);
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
        await InventoryChecks(files);
        await HandoffChecks(files);
        await LargeInventory();
        await AdapterChecks(files);
        await AgentCommandChecks();
        ProtocolChecks();
        var folder = Path.Combine(sandbox, "settings");
        Check(Workspace.ReadForAnalysis(folder).Protected.Count == 0 && !Directory.Exists(folder), "read-only CLI does not create a settings database");
        using (var db = new LocalStore(folder)) new Workspace { Protected = [@"D:\private"] }.Save(db);
        using (var db = new LocalStore(folder))
        {
            var fresh = AgentBinding.Load(db, "previous");
            Check(fresh is { Ready: false, Model: "previous" }, "upgrades never silently enable sharing");
            var setup = new AgentBinding("doubao", "test-model", Authorized: true);
            setup.Save(db);
            Check(AgentBinding.Load(db) == setup, "binding and authorization persist without a credential");
            new AgentBinding("local").Save(db);
            Check(AgentBinding.Load(db) is { Local: true, Ready: false }, "local mode revokes automatic calls");
            Reject<ArgumentException>(() => new AgentBinding("shell").Save(db), "untrusted executable not a provider");
            Reject<ArgumentException>(() => new AgentBinding("dsh", "bad\ncommand").Save(db), "invalid model argument rejected");
        }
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
        Check(CodexProvider.ReadEvents(lines) == valid, "a completed Codex retry is accepted");
        Reject<AnalysisException>(() => CodexProvider.ReadEvents(lines[..lines.LastIndexOf('\n')]), "incomplete turn rejected");
        Reject<AnalysisException>(() => CodexProvider.ReadEvents("""{"type":"item.started","item":{"type":"command_execution"}}""" + "\n" + lines), "tool event rejected");
        Reject<AnalysisException>(() => CodexProvider.ReadEvents("""{"type":"item.started","item":{"type":"mcp_tool_call","server":"other","tool":"inspect"}}""" + "\n" + lines),
            "foreign MCP calls rejected");
        var start = CodexProvider.StartInfo(@"C:\codex.exe", @"C:\isolated", "schema.json", "gpt-test", "test-channel");
        string command = string.Join(' ', start.ArgumentList);
        Check(!start.UseShellExecute && start.RedirectStandardInput && start.CreateNoWindow &&
            !start.Environment.ContainsKey("OPENAI_API_KEY") && !start.Environment.ContainsKey("CODEX_THREAD_ID") &&
            command.Contains("--sandbox read-only") && command.Contains("--ignore-user-config") && command.Contains("--ephemeral") &&
            command.Contains("--no-subagents") && command.Contains("--disable shell_tool") &&
            command.Contains("mcp_servers.mingcleanup.args=") && command.Contains("--query-pipe") && command.Contains("test-channel") &&
            command.Contains("--output-schema") && command.EndsWith("--model gpt-test -"), "isolated CLI arguments, input via stdin and no inherited provider secrets");
        Check(CodexProvider.ValidModel("") && CodexProvider.ValidModel("gpt-5.4-mini") &&
            !CodexProvider.ValidModel("--unsafe") && !CodexProvider.ValidModel("bad value"), "model input validation");
        Check(CodexProvider.Failure("unexpected argument --flag").Contains("更新") &&
            CodexProvider.Failure("401").Contains("登录") && CodexProvider.Failure("quota").Contains("额度"),
            "CLI failures give actionable guidance without raw logs");
    }
}
