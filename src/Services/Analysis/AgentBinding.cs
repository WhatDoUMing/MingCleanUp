namespace MingCleanUp.Services;

public sealed record AgentBinding(string Agent, string Model = "", bool IncludeNames = false, bool Authorized = false, string ChatSource = "")
{
    public static readonly string[] Options = ["codex", "doubao", "dsh", "local", "chat"];

    public static string Label(string id) => id switch
    {
        "codex" => "Codex",
        "doubao" => "豆包（火山方舟）",
        "dsh" => "DeepSeek Harness",
        "local" => "仅本地扫描",
        "chat" => "对话分析",
        _ => "待设置"
    };

    public string Name => Chat && ChatSource != "" ? ChatSource switch
    {
        "doubao" => "豆包对话",
        "dsh" => "DSH 对话",
        "codex" => "Codex 对话",
        _ => Label(Agent)
    } : Label(Agent);
    public bool Chat => Agent == "chat";
    public bool Local => Agent == "local";
    public bool Background => Agent is "codex" or "doubao" or "dsh";
    public bool Ready => Authorized && Background;

    public void Validate()
    {
        if (!Options.Contains(Agent)) throw new ArgumentException("不支持这个 Agent。");
        if (!CodexProvider.ValidModel(Model)) throw new ArgumentException("请检查模型名称，仅支持字母、数字、点、横线和下划线。");
        if (!Background && (Authorized || IncludeNames || Model.Length > 0))
            throw new ArgumentException("本地和对话模式无需指定模型、共享文件名或授权后台分析。");
        if (ChatSource != "" && (!Chat || ChatSource is not ("doubao" or "dsh" or "codex")))
            throw new ArgumentException("未知的对话助手。");
    }

    public IAnalysisProvider Create()
    {
        Validate();
        return Agent switch
        {
            "codex" => new CodexProvider(Model),
            "doubao" => new DoubaoProvider(Model),
            "dsh" => new DshProvider(Model),
            _ => throw new InvalidOperationException("当前模式不使用后台模型。")
        };
    }

    public static AgentBinding? Existing(string folder)
    {
        using var store = LocalStore.OpenReadOnly(folder);
        return store?.Read<AgentBinding>("app", "analysis-agent");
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
