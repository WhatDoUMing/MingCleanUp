using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;

namespace MingCleanUp.Services;

public sealed class DoubaoProvider : IAnalysisProvider
{
    const string Address = "https://ark.cn-beijing.volces.com/api/v3/chat/completions";
    const string MissingKey = "请为火山方舟配置 ARK_API_KEY，重启应用后生效。";
    const string MissingModel = "请填写已开通且支持工具调用的豆包模型 ID 或推理接入点 ID。";
    readonly string model;
    readonly Func<string?> getKey;
    readonly HttpMessageHandler? testHandler;
    public string Name => "豆包（火山方舟）";

    public DoubaoProvider(string model) : this(model, () => Environment.GetEnvironmentVariable("ARK_API_KEY"), null) { }

    internal DoubaoProvider(string model, Func<string?> key, HttpMessageHandler? handler)
    {
        this.model = model.Length == 0 ? Environment.GetEnvironmentVariable("ARK_MODEL_ID") ?? "" : model;
        getKey = key;
        testHandler = handler;
    }

    public Task<AgentStatus> CheckAsync(CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (string.IsNullOrWhiteSpace(getKey())) return Task.FromResult(new AgentStatus(false, MissingKey));
        return Task.FromResult(model.Length == 0 || !CodexProvider.ValidModel(model)
            ? new AgentStatus(false, MissingModel) : new AgentStatus(true, "已配置方舟凭据与模型，调用时验证权限。"));
    }

    public async Task<string> AnalyzeAsync(InventorySession session, CancellationToken token)
    {
        var status = await CheckAsync(token);
        if (!status.Available) throw new AnalysisException(status.Message);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromMinutes(12));
        using var client = new HttpClient(testHandler ?? new HttpClientHandler { AllowAutoRedirect = false },
            disposeHandler: testHandler == null)
        {
            Timeout = Timeout.InfiniteTimeSpan, MaxResponseContentBufferSize = 8 * 1024 * 1024
        };
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", getKey());
        var tools = InventorySession.Tools.EnumerateArray().Select(t => new
        {
            type = "function",
            function = new { name = t.GetProperty("name"), description = t.GetProperty("description"), parameters = t.GetProperty("inputSchema") }
        }).ToArray();
        List<object> messages =
        [
            new { role = "system", content = InventorySession.Prompt + "\n回答只输出符合以下 JSON Schema 的对象。\n" + InventorySession.Schema },
            new { role = "user", content = "请查询本次扫描并给出完整建议。" }
        ];
        try
        {
            // One conversation. Subsequent requests only answer the model's own read-only tool calls.
            while (true)
            {
                using var response = await client.PostAsJsonAsync(Address, new
                {
                    model, messages, tools, stream = false, thinking = new { type = "disabled" }
                }, timeout.Token).ConfigureAwait(false);
                if (!response.IsSuccessStatusCode)
                    throw new AnalysisException(response.StatusCode switch
                    {
                        HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden => "方舟凭据或模型权限无效，请检查设置。",
                        HttpStatusCode.TooManyRequests => "方舟请求受限，请检查额度或稍后重试。",
                        _ => $"方舟调用未完成（HTTP {(int)response.StatusCode}），请核对模型和工具调用支持。"
                    });
                using var doc = JsonDocument.Parse(await response.Content.ReadAsByteArrayAsync(timeout.Token).ConfigureAwait(false),
                    new() { AllowDuplicateProperties = false, MaxDepth = 32 });
                var choice = doc.RootElement.GetProperty("choices")[0];
                var message = choice.GetProperty("message");
                if (!message.TryGetProperty("tool_calls", out var calls) || calls.ValueKind == JsonValueKind.Null || calls.GetArrayLength() == 0)
                {
                    if (choice.GetProperty("finish_reason").GetString() != "stop")
                        throw new AnalysisException("豆包未能返回完整建议。");
                    return message.GetProperty("content").GetString() ?? throw new JsonException();
                }
                messages.Add(new { role = "assistant", content = "", tool_calls = calls.Clone() });
                foreach (var call in calls.EnumerateArray())
                {
                    if (session.Queries >= 128) throw new AnalysisException("豆包查询次数异常，已停止以保护额度。");
                    var function = call.GetProperty("function");
                    using var arguments = JsonDocument.Parse(function.GetProperty("arguments").GetString()!,
                        new() { MaxDepth = 6, AllowDuplicateProperties = false });
                    var data = session.Call(function.GetProperty("name").GetString()!, arguments.RootElement);
                    messages.Add(new { role = "tool", tool_call_id = call.GetProperty("id").GetString(), content = data });
                }
            }
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested)
        { throw new AnalysisException("豆包响应超时，已保留本地判断。"); }
        catch (HttpRequestException) { throw new AnalysisException("无法连接火山方舟，请检查网络。"); }
    }
}
