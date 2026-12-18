using MingCleanUp.Cli;
using MingCleanUp.Services;

internal static partial class Tests
{
    static async Task AgentCommandChecks()
    {
        string folder = Path.Combine(sandbox, "agent-install");
        var fake = new InventoryDouble();
        Task<(int Code, object Result)> Invoke(params string[] args) => AgentCommand.Run(args, folder, default, _ => fake);
        string? sessionId = Environment.GetEnvironmentVariable("DSH_SESSION_ID");
        try
        {
            Environment.SetEnvironmentVariable("DSH_SESSION_ID", null);
            var fresh = Path.Combine(sandbox, "auto-fresh");
            await AgentCommand.Run(["install", "--agent", "auto"], fresh, default, _ => fake);
            Check(AgentBinding.ReadSaved(fresh) == new AgentBinding("codex"), "fresh automatic installation selects available Codex without consent");
            fake.Available = false;
            var external = Path.Combine(sandbox, "auto-chat");
            await AgentCommand.Run(["install", "--agent", "auto"], external, default, _ => fake);
            Check(AgentBinding.ReadSaved(external) == new AgentBinding("chat"), "fresh install without any backend provides generic chat");
            Environment.SetEnvironmentVariable("DSH_SESSION_ID", "synthetic-session");
            var harness = Path.Combine(sandbox, "auto-harness");
            await AgentCommand.Run(["install", "--agent", "auto"], harness, default, _ => fake);
            Check(AgentBinding.ReadSaved(harness) == new AgentBinding("chat", ChatSource: "dsh"),
                "DSH session without credentials can stay with the same assistant in a conversation");
        }
        finally
        {
            Environment.SetEnvironmentVariable("DSH_SESSION_ID", sessionId);
            fake.Available = true;
        }
        var initial = await Invoke("agent", "status");
        Check(initial.Code == 0 && !Directory.Exists(folder), "agent discovery never initializes settings");
        var preview = await Invoke("install", "--agent", "dsh", "--dry-run");
        Check(preview.Code == 0 && !Directory.Exists(folder) && fake.Calls == 0, "ZIP verification does not create settings or call a model");
        await Invoke("install", "--agent", "dsh");
        Check(AgentBinding.ReadSaved(folder) is { Agent: "dsh", Ready: false }, "agent installation without permission stays pending");
        await Invoke("install", "--agent", "codex", "--allow-analysis");
        Check(AgentBinding.ReadSaved(folder) is { Agent: "codex", Ready: true, IncludeNames: false },
            "explicit install approval preselects and authorizes automatic review");
        fake.Available = false;
        Check((await Invoke("install", "--agent", "doubao", "--allow-analysis")).Code == 1 &&
            AgentBinding.ReadSaved(folder) is { Agent: "codex", Ready: true },
            "a failed explicitly authorized installation leaves previous provider and consent untouched");
        Check((await Invoke("agent", "use", "doubao", "--model", "example", "--allow-analysis")).Code == 1 &&
            AgentBinding.ReadSaved(folder).Agent == "codex", "missing adapter credentials keep existing default");
        fake.Available = true;
        await Invoke("agent", "use", "doubao", "--model", "example", "--allow-analysis", "--include-names");
        Check(AgentBinding.ReadSaved(folder) == new AgentBinding("doubao", "example", true, true),
            "switch records exact target, consent, selected model and name scope");
        await Invoke("agent", "use", "local");
        Check(AgentBinding.ReadSaved(folder) == new AgentBinding("local") && fake.Calls == 0,
            "local switch revokes sharing and setup never invokes a model");
        await Invoke("install", "--agent", "auto");
        Check(AgentBinding.ReadSaved(folder).Local, "automatic reinstall preserves existing local choice");
        fake.Available = false;
        await Invoke("install", "--agent", "doubao");
        Check(AgentBinding.ReadSaved(folder) is { Agent: "chat", ChatSource: "doubao", Ready: false, IncludeNames: false },
            "missing key selects chat with the same assistant and never authorizes sharing");
        int checks = fake.Checks;
        var demo = await Invoke("install", "--agent", "chat", "--dry-run");
        Check(demo.Code == 0 && AgentBinding.ReadSaved(folder).ChatSource == "doubao", "dry run never overwrites the previous selection");
        await Invoke("agent", "use", "chat");
        Check(AgentBinding.ReadSaved(folder) is { Chat: true, Background: false } && checks == fake.Checks,
            "chat requires no credentials or background executable");
        Reject<ArgumentException>(() => new AgentBinding("chat", Authorized: true).Validate(),
            "chat cannot silently enable automatic sharing");
        Reject<ArgumentException>(() => new AgentBinding("chat", IncludeNames: true).Validate(),
            "chat requests cannot opt into filename disclosure");
    }
}
