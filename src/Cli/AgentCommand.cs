using MingCleanUp.Services;

namespace MingCleanUp.Cli;

internal static class AgentCommand
{
    internal static async Task<(int Code, object Result)> Run(string[] args, string directory, CancellationToken token,
        Func<AgentBinding, IAnalysisProvider>? create = null)
    {
        create ??= choice => choice.Create();
        async Task<AgentStatus> Check(AgentBinding binding) => binding.Local ? new(true, "仅在本机扫描。")
            : binding.Chat ? new(true, "扫描后把请求发给对话助手，无需 API Key。")
            : await create(binding).CheckAsync(token);
        static object Describe(AgentBinding binding, AgentStatus status) => new
        {
            agent = binding.Agent, binding.Name, binding.Model, autoAnalyze = binding.Ready,
            mode = binding.Chat ? "chat" : binding.Local ? "local" : "background", binding.ChatSource,
            includeNames = binding.IncludeNames && binding.Ready, needsConsent = binding.Background && !binding.Ready,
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
        bool names = false, authorize = false, dryRun = false;
        for (int i = 3; i < args.Length; i++)
            switch (args[i])
            {
                case "--model" when model == null && i + 1 < args.Length: model = args[++i]; break;
                case "--include-names" when !names: names = true; break;
                case "--allow-analysis" when !authorize: authorize = true; break;
                case "--dry-run" when install && !dryRun: dryRun = true; break;
                default: throw new ArgumentException();
            }
        if (names && !authorize || idToUse == "local" && authorize) throw new ArgumentException();
        bool automatic = install && idToUse == "auto";
        if (automatic && (model != null || authorize || names)) throw new ArgumentException();
        if (automatic)
        {
            idToUse = !string.IsNullOrEmpty(Environment.GetEnvironmentVariable("DSH_SESSION_ID")) ? "dsh" : "codex";
        }
        var requested = new AgentBinding(idToUse, model ?? "", names, authorize);
        requested.Validate();
        if (install && !authorize && model == null && AgentBinding.Existing(directory) is { } existing &&
            (automatic || requested.Agent == existing.Agent))
        {
            return (0, new { schemaVersion = 1, readOnly = true, saved = false, preserved = true,
                current = Describe(existing, await Check(existing)), launch = "启动MingCleanUp.cmd" });
        }
        var availability = await Check(requested);
        if (authorize && !availability.Available)
            return (1, new { error = "agent_unavailable", saved = false, availability.Message });
        string? fallbackReason = null;
        if (install && !availability.Available && requested.Background)
        {
            fallbackReason = availability.Message;
            requested = new("chat", ChatSource: automatic && idToUse == "codex" ? "" : idToUse);
            availability = await Check(requested);
        }
        token.ThrowIfCancellationRequested();
        if (!dryRun)
        {
            using var store = new LocalStore(directory);
            requested.Save(store);
        }
        return (0, new { schemaVersion = 1, readOnly = dryRun, saved = !dryRun, fallbackReason, current = Describe(requested, availability),
            launch = install ? "启动MingCleanUp.cmd" : null });
    }
}
