using System.Text.Json;

namespace MingCleanUp.Services;

public sealed record AgentStatus(bool Available, string Message, string? Executable = null);
public sealed record AgentAdvice(string Id, AdviceTier Tier, string Title, string Reason, string Check)
{
    public string Provider { get; internal init; } = "";
    public bool Shared => Id.StartsWith('C');
}

public interface IAnalysisProvider
{
    string Name { get; }
    Task<AgentStatus> CheckAsync(CancellationToken token);
    Task<string> AnalyzeAsync(InventorySession session, CancellationToken token);
}

public sealed class AnalysisException(string message) : Exception(message);

public sealed class InventoryReview
{
    readonly Dictionary<string, AgentAdvice> advice;
    public long Total { get; }
    public long Covered { get; }
    public int Queries { get; }
    public int Inspected { get; }
    public int Individual { get; }
    public string Provider { get; }
    public string? Error { get; }
    public bool Cancelled { get; }
    public bool Complete => Error == null && !Cancelled && Total == Covered;

    internal InventoryReview(InventorySession session, string provider, Dictionary<string, AgentAdvice>? accepted = null,
        string? error = null, bool cancelled = false)
    {
        advice = accepted ?? new(StringComparer.Ordinal);
        Total = session.Catalog.Count;
        Queries = session.Queries;
        Inspected = session.Inspected.Count;
        Individual = advice.Values.Count(a => !a.Shared);
        Covered = session.Catalog.Groups.Where(g => advice.ContainsKey(g.Id)).Sum(g => g.Count)
            + advice.Values.Where(a => !a.Shared).LongCount(a =>
                InventorySession.TryFile(a.Id, out var id) && session.Catalog.Get(id) is { } row && !advice.ContainsKey(row.Cohort));
        Provider = provider;
        Error = error;
        Cancelled = cancelled;
    }

    public AgentAdvice? For(InventoryRow row) => advice.GetValueOrDefault(row.Id) ?? advice.GetValueOrDefault(row.Cohort);
}

public static class AgentReview
{
    static bool Plain(string? text, int max) =>
        !string.IsNullOrWhiteSpace(text) && text.Length <= max && !text.Any(c => char.IsControl(c) ||
            c is '\u2028' or '\u2029' or >= '\u202A' and <= '\u202E' or >= '\u2066' and <= '\u2069');

    public static async Task<InventoryReview> RunAsync(IAnalysisProvider provider, ScanCatalog catalog, bool names,
        IProgress<InventoryProgress>? progress, CancellationToken token)
    {
        var session = new InventorySession(catalog, names, progress);
        try
        {
            token.ThrowIfCancellationRequested();
            if (catalog.Count == 0) return new(session, provider.Name);
            var message = await provider.AnalyzeAsync(session, token).ConfigureAwait(false);
            token.ThrowIfCancellationRequested();
            var result = Parse(session, provider.Name, message);
            token.ThrowIfCancellationRequested();
            return result;
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { return new(session, provider.Name, cancelled: true); }
        catch (AnalysisException ex) { return new(session, provider.Name, error: ex.Message); }
        catch (Exception e) when (e is InvalidOperationException or JsonException or KeyNotFoundException or FormatException)
        { return new(session, provider.Name, error: "建议格式不完整，已保留本地判断。"); }
        catch (Exception) { return new(session, provider.Name, error: "分析服务暂不可用，请检查登录或网络。"); }
    }

    internal static InventoryReview Parse(InventorySession session, string provider, string json)
    {
        var catalog = session.Catalog;
        if (!session.SummaryRead || session.Inspected.Count == 0 || session.Individual && session.Inspected.Count != catalog.Count)
            throw new AnalysisException("Agent 未完成所需的清单查询，未采用该次建议。");
        using var doc = JsonDocument.Parse(json, new() { MaxDepth = 8, AllowDuplicateProperties = false });
        var root = doc.RootElement;
        if (root.GetPropertyCount() != 2 || root.GetProperty("scan").GetString() != session.Ticket)
            throw new AnalysisException("建议与本次扫描不匹配，已丢弃。");
        var items = root.GetProperty("items");
        if (items.GetArrayLength() > catalog.Groups.Count + session.Inspected.Count) throw new JsonException();
        var accepted = new Dictionary<string, AgentAdvice>(StringComparer.Ordinal);
        var groups = catalog.Groups.ToDictionary(g => g.Id, StringComparer.Ordinal);
        foreach (var item in items.EnumerateArray())
        {
            string Field(string key) => item.GetProperty(key).GetString() ?? throw new JsonException();
            if (item.GetPropertyCount() != 6) throw new JsonException();
            string id = Field("id");
            long count = item.GetProperty("count").GetInt64();
            InventoryGroup target;
            if (InventorySession.TryFile(id, out long file))
            {
                if (count != 1 || !session.Inspected.Contains(file) || catalog.Get(file) is not { } row) throw new JsonException();
                target = groups[row.Cohort];
            }
            else
            {
                if (session.Individual || !groups.TryGetValue(id, out var group) || count != group.Count)
                    throw new AnalysisException("分组或覆盖数量无法核对，未采用该次建议。");
                target = group;
            }
            var tier = Field("tier") switch
            {
                "keep" => AdviceTier.Keep,
                "review" => AdviceTier.Review,
                "rebuild" => AdviceTier.Rebuild,
                _ => throw new JsonException()
            };
            var advice = new AgentAdvice(id, tier, Field("title").Trim(), Field("reason").Trim(), Field("check").Trim())
                { Provider = provider };
            if (tier < target.Kind.Limit) throw new AnalysisException("建议与本地保护规则冲突，未采用该次建议。");
            if (!Plain(advice.Title, 60) || !Plain(advice.Reason, 240) || !Plain(advice.Check, 160) ||
                !accepted.TryAdd(id, advice)) throw new JsonException();
        }
        var review = new InventoryReview(session, provider, accepted);
        if (!review.Complete || !session.Individual && catalog.Groups.Any(g => !accepted.ContainsKey(g.Id)))
            throw new AnalysisException($"仅核对了 {review.Covered:N0} / {review.Total:N0} 项，未采用不完整的结果。");
        return review;
    }
}
