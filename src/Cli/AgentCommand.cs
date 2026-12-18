using MingCleanUp.Services;

namespace MingCleanUp.Cli;

internal static class AgentCommand
{
    internal static async Task<(int Code, object Result)> Run(string[] args, string directory, CancellationToken token,
        Func<AgentBinding, IAnalysisProvider>? create = null)
    {
        create ??= choice => choice.Create();
        async Task<AgentStatus> Check(AgentBinding binding) => binding.Local ? new(true, "仅在本机扫描。")
            : await create(binding).CheckAsync(token);
        static object Describe(AgentBinding binding, AgentStatus status) => new
        {
            agent = binding.Agent, binding.Name, binding.Model, autoAnalyze = binding.Ready,
            includeNames = binding.IncludeNames && binding.Ready, needsConsent = !binding.Local && !binding.Ready,
            status.Available, status.Message
        };
        if (args is ["agent", "status"])
        {
            var binding = AgentBinding.ReadSaved(directory);
            return (0, new { schemaVersion = 1, readOnly = true, current = Describe(binding, await Check(binding)) });
        }
        if (args is ["agent", "list"])
        {
            var current = AgentBinding.ReadSaved(directory);
            var options = new List<object>();
            foreach (var id in AgentBinding.Options)
            {
                var choice = current.Agent == id ? current : new AgentBinding(id);
                options.Add(Describe(choice, await Check(choice)));
            }
            return (0, new { schemaVersion = 1, readOnly = true, current = current.Agent, options });
        }

        bool install = args is ["install", "--agent", _, ..];
        if (!install && args is not ["agent", "use", _, ..]) throw new ArgumentException();
        string idToUse = args[2].ToLowerInvariant();
        string? model = null;
        bool names = false, authorize = false;
        for (int i = 3; i < args.Length; i++)
            switch (args[i])
            {
                case "--model" when model == null && i + 1 < args.Length: model = args[++i]; break;
                case "--include-names" when !names: names = true; break;
                case "--allow-analysis" when !authorize: authorize = true; break;
                default: throw new ArgumentException();
            }
        if (names && !authorize || idToUse == "local" && authorize) throw new ArgumentException();
        var requested = new AgentBinding(idToUse, model ?? "", names, authorize);
        requested.Validate();
        var availability = await Check(requested);
        if (authorize && !availability.Available)
            return (1, new { error = "agent_unavailable", saved = false, availability.Message });
        token.ThrowIfCancellationRequested();
        using (var store = new LocalStore(directory)) requested.Save(store);
        return (0, new { schemaVersion = 1, readOnly = false, saved = true, current = Describe(requested, availability),
            launch = install ? "启动MingCleanUp.cmd" : null });
    }
}
