using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using MingCleanUp.Core;
using MingCleanUp.Services;

internal static partial class Tests
{
    sealed class ArkStub : HttpMessageHandler
    {
        internal int Calls;
        internal bool Correct = true;
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Calls++;
            var body = JsonNode.Parse(await request.Content!.ReadAsStringAsync(cancellationToken))!;
            var messages = body["messages"]!.AsArray();
            Correct &= request.RequestUri?.Host == "ark.cn-beijing.volces.com" &&
                request.Headers.Authorization?.Parameter == "synthetic-only" && messages.Count == Calls * 2 &&
                body["tools"]!.AsArray().Select(t => (string)t!["function"]!["name"]!).SequenceEqual(["inventory", "inspect"]) &&
                (string)body["model"]! == "demo" && !messages.ToJsonString().Contains("privatev");
            if (Calls > 3) throw new InvalidOperationException();
            object message = Calls < 3 ? new
            {
                role = "assistant",
                tool_calls = new[] { new { id = $"call_{Calls}", type = "function", function = new
                    { name = Calls == 1 ? "inventory" : "inspect", arguments = "{}" } } }
            } : new
            {
                role = "assistant", content = InventoryDouble.Answer((string)messages[3]!["content"]!, (string)messages[5]!["content"]!).ToJsonString()
            };
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = JsonContent.Create(new { choices = new[] { new { message, finish_reason = Calls == 3 ? "stop" : "tool_calls" } } })
            };
        }
    }

    static async Task AdapterChecks(Finding[] files)
    {
        using var catalog = Synthetic(files);
        using var handler = new ArkStub();
        var missing = new DoubaoProvider("demo", () => "", handler);
        Check(!(await missing.CheckAsync(default)).Available && handler.Calls == 0, "missing Ark credential never issues a request");
        var ark = new DoubaoProvider("demo", () => "synthetic-only", handler);
        var reply = await AgentReview.RunAsync(ark, catalog, false, null, default);
        Check(handler.Correct && handler.Calls == 3 && reply is { Complete: true, Inspected: 5, Queries: 2 },
            "Ark mock follows a single conversation across both read-only tool calls");
        Reject<ArgumentException>(() => new DshProvider(new Uri("https://example.org/")), "DSH test endpoint restricted to loopback");
        var config = DshProvider.Patch("mc-test", "deepseek-test");
        Check(config.Contains("tool-pwsh\n  disabled: true") && config.Contains("tool-bash\n  disabled: true") &&
            config.Contains("tool-fs\n  disabled: true") && config.Contains("tool-web\n  disabled: true") &&
            config.Contains("agent-default-model") && !DshProvider.SafeConfig("config disabled"),
            "DSH disables file, shell and network tools and rejects unverifiable configuration");
    }
}
