using System.Diagnostics;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using MingCleanUp.Core;
using MingCleanUp.Services;

internal static partial class Tests
{
    sealed class TestClock : TimeProvider
    {
        public override long TimestampFrequency => TimeSpan.TicksPerSecond;
        public long Now;
        public override long GetTimestamp() => Now;
    }

    static async Task<int> HandoffCli(string cli)
    {
        var sample = new Finding { Path = @"D:\private\secret.exe", Size = 256, Label = "应用目录",
            Category = Category.Software, Eligibility = Eligibility.Locked, ModifiedUtc = DateTime.UtcNow };
        using var catalog = Synthetic([sample]);
        using var session = new ChatHandoff(catalog);
        var finished = new TaskCompletionSource<InventoryReview>(TaskCreationOptions.RunContinuationsAsynchronously);
        await using var pipe = new HandoffPipe(session, answer => finished.TrySetResult(answer));
        async Task<JsonNode> Call(string operation, string input = "", int exit = 0)
        {
            var start = new ProcessStartInfo(Environment.ProcessPath!)
            {
                ArgumentList = { cli, "handoff", pipe.Code, operation },
                UseShellExecute = false, CreateNoWindow = true, RedirectStandardInput = true,
                RedirectStandardOutput = true, StandardOutputEncoding = Encoding.UTF8, StandardInputEncoding = new UTF8Encoding(false)
            };
            using var child = Process.Start(start)!;
            var result = child.StandardOutput.ReadToEndAsync();
            await child.StandardInput.WriteAsync(input);
            child.StandardInput.Close();
            await child.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(30));
            if (child.ExitCode != exit) throw new InvalidOperationException("Unexpected CLI exit " + child.ExitCode + " " + await result);
            return JsonNode.Parse(await result)!;
        }
        var request = await Call("request");
        var summary = request["inventory"]!.ToJsonString();
        Check(!request.ToJsonString().Contains("secret") && request["inventory"]!["groups"]![0]!["limit"]!.GetValue<string>() == "keep",
            "separate CLI process receives an anonymized software request");
        Check((string?)(await Call("inspect", """{"delete":true}""", 1))["error"] == "invalid_request", "no handoff file actions");
        var files = await Call("inspect", """{"count":1}""");
        var answer = InventoryDouble.Answer(summary, files.ToJsonString());
        var text = answer.ToJsonString(new JsonSerializerOptions { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping });
        var reply = await Call("submit", text);
        var review = await finished.Task.WaitAsync(TimeSpan.FromSeconds(3));
        Check((bool)reply["accepted"]! && (int)reply["covered"]! == 1 && review.Complete &&
            review.For(catalog.Get(1)!)?.Reason == (string)answer["items"]![0]!["reason"]!,
            "UTF-8 advice round trip through CLI request, inspect and submit");
        return 0;
    }

    static async Task HandoffChecks(Finding[] files)
    {
        using var catalog = Synthetic(files);
        using var handoff = new ChatHandoff(catalog);
        var message = handoff.Request();
        var data = JsonNode.Parse(message)!;
        var response = InventoryDouble.Answer(data["inventory"]!.ToJsonString(), data["inspect"]!.ToJsonString());
        string json = response.ToJsonString();
        Check(handoff.Request() == message && !message.Contains("private") && !message.Contains("secret") &&
            !message.Contains(@"D:") && !message.Contains("敏感目录") && !message.Contains("机密.bak"),
            "manual task uses stable ticket and strips all original names and paths");
        using var old = new ChatHandoff(catalog);
        old.Request();
        Reject<AnalysisException>(() => old.Submit(json), "cannot import a different invitation");
        Reject<AnalysisException>(() => handoff.Submit("not JSON"), "invalid message does not expire a valid request");
        response["items"]![2]!["tier"] = "rebuild";
        Reject<AnalysisException>(() => handoff.Submit(response.ToJsonString()), "chat cannot weaken a backup rule");
        var valid = handoff.Submit("```json\r\n" + json + "\r\n```");
        Check(valid is { Complete: true, Covered: 5, Provider: "对话助手" }, "valid fenced JSON accepted as chat advice");
        Reject<AnalysisException>(() => handoff.Submit(json), "response cannot be replayed");
        var time = new TestClock();
        using var expired = new ChatHandoff(catalog, time);
        expired.Request();
        time.Now += TimeSpan.FromMinutes(30).Ticks;
        Reject<AnalysisException>(() => expired.Request(), "expired request cannot be reopened");
        Reject<AnalysisException>(() => expired.Submit(json), "expired request cannot be submitted");
        var accepted = new TaskCompletionSource<InventoryReview>(TaskCreationOptions.RunContinuationsAsynchronously);
        await using var pipe = new HandoffPipe(old, x => accepted.TrySetResult(x));
        Task<string> Send(string operation, string input = "") =>
            HandoffPipe.SendAsync(pipe.Code, operation, input, default);
        var request = JsonNode.Parse(await Send("request"))!;
        var fresh = InventoryDouble.Answer(request["inventory"]!.ToJsonString(), request["inspect"]!.ToJsonString());
        Check(!pipe.Invitation.Contains("private") && !pipe.Invitation.Contains("D:") &&
            !pipe.Invitation.Contains((string)fresh["scan"]!), "local invitation contains neither metadata nor the review ID");
        Check(JsonNode.Parse(await Send("inspect", """{"count":1}"""))!["files"]!.AsArray().Count == 1,
            "a second connection reads the same current snapshot");
        Check((await Send("inspect", """{"delete":true}""")).Contains("invalid_request") &&
            (await Send("submit", json)).Contains("review_rejected") && !accepted.Task.IsCompleted,
            "forbidden operations and stale responses do not close a current local handoff");
        Check((await Send("submit", fresh.ToJsonString())).Contains("\"accepted\":true") &&
            (await accepted.Task.WaitAsync(TimeSpan.FromSeconds(3))).Covered == files.Length,
            "local handoff acknowledges a validated whole-scan result exactly once");
    }
}
