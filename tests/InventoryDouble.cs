using System.Text.Json;
using System.Text.Json.Nodes;
using MingCleanUp.Services;

internal sealed class InventoryDouble(string name = "Codex") : IAnalysisProvider
{
    public string Name { get; } = name;
    internal int Calls;
    internal int Checks;
    internal bool Available = true;
    internal string Summary = "";
    internal string Details = "";
    internal Func<InventorySession, CancellationToken, Task<string>>? Override { get; set; }
    public Task<AgentStatus> CheckAsync(CancellationToken token)
    {
        Interlocked.Increment(ref Checks);
        token.ThrowIfCancellationRequested();
        return Task.FromResult(new AgentStatus(Available, Available ? "本机配置已就绪" : "缺少模拟凭据"));
    }
    public Task<string> AnalyzeAsync(InventorySession session, CancellationToken token)
    {
        Interlocked.Increment(ref Calls);
        if (Override != null) return Override(session, token);
        token.ThrowIfCancellationRequested();
        Summary = session.Call("inventory", default);
        Details = session.Call("inspect", default);
        return Task.FromResult(Answer(Summary, Details).ToJsonString());
    }

    internal static JsonObject Answer(string summary, string details)
    {
        var overview = JsonNode.Parse(summary)!;
        bool individual = overview["mode"]!.GetValue<string>() == "files";
        var groups = overview["groups"]!.AsArray().ToDictionary(g => (string)g!["id"]!, g => g!);
        var rows = individual ? JsonNode.Parse(details)!["files"]!.AsArray() : overview["groups"]!.AsArray();
        var answer = new JsonArray();
        foreach (var row in rows)
        {
            var group = individual ? groups[(string)row!["cohort"]!] : row!;
            answer.Add(new JsonObject
            {
                ["id"] = (string)row!["id"]!, ["count"] = individual ? 1 : (long)group["count"]!,
                ["tier"] = (string)group["limit"]!, ["title"] = (string)group["topic"]!,
                ["reason"] = "仅凭修改时间和版本编号无法判断是否还有引用。",
                ["check"] = "核对保留件、工程依赖和备份状态。"
            });
        }
        return new JsonObject { ["scan"] = (string)overview["scan"]!, ["items"] = answer };
    }
}
