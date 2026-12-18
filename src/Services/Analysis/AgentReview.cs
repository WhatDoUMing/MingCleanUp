namespace MingCleanUp.Services;

public sealed record AgentStatus(bool Available, string Message, string? Executable = null);
public sealed record AgentAdvice(string Id, AdviceTier Tier, string Title, string Reason, string Check)
{
    public string Provider { get; internal init; } = "";
}
public sealed record AnalysisProgress(int Batch, int TotalBatches, int Completed, int Requested);
public sealed record AnalysisResult(IReadOnlyDictionary<string, AgentAdvice> Advice, string? Failure, bool Cancelled);

public interface IAnalysisProvider
{
    string Name { get; }
    Task<AgentStatus> CheckAsync(CancellationToken token);
    Task<IReadOnlyList<AgentAdvice>> AnalyzeAsync(IReadOnlyList<AgentFacts> items, CancellationToken token);
}

public sealed class AnalysisException(string message) : Exception(message);

public static class AgentReview
{
    static bool Plain(string? s, int length) =>
        !string.IsNullOrWhiteSpace(s) && s.Length <= length && !s.Any(c => char.IsControl(c) ||
            c is '\u2028' or '\u2029' or >= '\u202A' and <= '\u202E' or >= '\u2066' and <= '\u2069');

    public static async Task<AnalysisResult> RunAsync(IAnalysisProvider provider, IReadOnlyList<AgentEntry> entries,
        IProgress<AnalysisProgress>? progress, CancellationToken token)
    {
        if (entries.Count > AgentPlan.MaxItems ||
            entries.DistinctBy(e => e.Facts.Id, StringComparer.Ordinal).Count() != entries.Count)
            throw new ArgumentException("分析范围不正确。", nameof(entries));
        var accepted = new Dictionary<string, AgentAdvice>(StringComparer.Ordinal);
        int total = (entries.Count + AgentPlan.BatchSize - 1) / AgentPlan.BatchSize;
        int current = 0;
        try
        {
            foreach (var batch in entries.Chunk(AgentPlan.BatchSize))
            {
                token.ThrowIfCancellationRequested();
                progress?.Report(new(++current, total, accepted.Count, entries.Count));
                var response = await provider.AnalyzeAsync(batch.Select(e => e.Facts).ToArray(), token).ConfigureAwait(false);
                token.ThrowIfCancellationRequested();
                var byId = response.ToLookup(x => x.Id, StringComparer.Ordinal);
                int previous = accepted.Count;
                foreach (var entry in batch)
                {
                    var matches = byId[entry.Facts.Id];
                    if (matches.Count() != 1) continue;
                    var item = matches.First();
                    if (!Enum.IsDefined(item.Tier) || item.Tier < entry.Facts.Limit ||
                        !Plain(item.Title, 60) || !Plain(item.Reason, 240) || !Plain(item.Check, 160)) continue;
                    accepted[entry.File.Path] = item with { Provider = provider.Name };
                }
                if (accepted.Count == previous) return new(accepted, "本批没有通过校验的建议，已停止后续请求。", false);
            }
            return new(accepted, accepted.Count < entries.Count ? "部分建议缺失或与本地保护规则冲突。" : null, false);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { return new(accepted, null, true); }
        catch (AnalysisException ex) { return new(accepted, ex.Message, false); }
        catch (Exception) { return new(accepted, "分析服务暂不可用，请检查登录和网络后重试。", false); }
    }
}
