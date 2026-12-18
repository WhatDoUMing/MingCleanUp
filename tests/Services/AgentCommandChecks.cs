using MingCleanUp.Cli;
using MingCleanUp.Services;

internal static partial class Tests
{
    static async Task AgentCommandChecks()
    {
        string folder = Path.Combine(sandbox, "agent-install");
        var fake = new InventoryDouble();
        Task<(int Code, object Result)> Invoke(params string[] args) => AgentCommand.Run(args, folder, default, _ => fake);
        var initial = await Invoke("agent", "status");
        Check(initial.Code == 0 && !Directory.Exists(folder), "agent discovery never initializes settings");
        await Invoke("install", "--agent", "dsh");
        Check(AgentBinding.ReadSaved(folder) is { Agent: "dsh", Ready: false }, "agent installation without permission stays pending");
        await Invoke("install", "--agent", "codex", "--allow-analysis");
        Check(AgentBinding.ReadSaved(folder) is { Agent: "codex", Ready: true, IncludeNames: false },
            "explicit install approval preselects and authorizes automatic review");
        fake.Available = false;
        Check((await Invoke("agent", "use", "doubao", "--model", "example", "--allow-analysis")).Code == 1 &&
            AgentBinding.ReadSaved(folder).Agent == "codex", "missing adapter credentials keep existing default");
        fake.Available = true;
        await Invoke("agent", "use", "doubao", "--model", "example", "--allow-analysis", "--include-names");
        Check(AgentBinding.ReadSaved(folder) == new AgentBinding("doubao", "example", true, true),
            "switch records exact target, consent, selected model and name scope");
        await Invoke("agent", "use", "local");
        Check(AgentBinding.ReadSaved(folder) == new AgentBinding("local") && fake.Calls == 0,
            "local switch revokes sharing and setup never invokes a model");
    }
}
