namespace MingCleanUp.Services;

public sealed record AgentBinding(string Agent, string Model = "", bool IncludeNames = false, bool Authorized = false)
{
    public static readonly string[] Options = ["codex", "doubao", "dsh", "local"];

    public static string Label(string id) => id switch
    {
        "codex" => "Codex",
        "doubao" => "豆包（火山方舟）",
        "dsh" => "DeepSeek Harness",
        "local" => "仅本地扫描",
        _ => "待设置"
    };

    public string Name => Label(Agent);
    public bool Local => Agent == "local";
    public bool Ready => Authorized && !Local && Options.Contains(Agent);

    public void Validate()
    {
        if (!Options.Contains(Agent)) throw new ArgumentException("不支持这个 Agent。");
        if (!CodexProvider.ValidModel(Model)) throw new ArgumentException("请检查模型名称，仅支持字母、数字、点、横线和下划线。");
        if (Local && (IncludeNames || Model.Length > 0)) throw new ArgumentException("本地模式无需指定模型或共享文件名。");
    }

    public IAnalysisProvider Create()
    {
        Validate();
        return Agent switch
        {
            "codex" => new CodexProvider(Model),
            "doubao" => new DoubaoProvider(Model),
            "dsh" => new DshProvider(Model),
            _ => throw new InvalidOperationException("已选择仅在本地扫描。")
        };
    }

    public static AgentBinding ReadSaved(string folder)
    {
        using var store = LocalStore.OpenReadOnly(folder);
        if (store == null) return new("codex");
        var previous = store.Read<Workspace>("app", "options")?.CodexModel ?? "";
        return Load(store, previous);
    }

    public static AgentBinding Load(LocalStore store, string previousModel = "") =>
        store.Read<AgentBinding>("app", "analysis-agent") ?? new("codex", previousModel);

    public void Save(LocalStore store)
    {
        Validate();
        store.Save("app", "analysis-agent", this);
    }
}
