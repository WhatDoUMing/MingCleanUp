using System.IO.Pipes;
using System.Text;
using System.Text.Json;

namespace MingCleanUp.Services;

// One private pipe per scan. Only the named read operations are exposed, never database handles or paths.
internal sealed class InventoryBridge : IAsyncDisposable
{
    readonly NamedPipeServerStream pipe;
    readonly InventorySession session;
    readonly CancellationTokenSource stop;
    readonly Task serving;
    public string Name { get; } = "mc-" + Guid.NewGuid().ToString("N");

    internal InventoryBridge(InventorySession session, CancellationToken token)
    {
        this.session = session;
        pipe = new(Name, PipeDirection.InOut, 1, PipeTransmissionMode.Byte,
            PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
        stop = CancellationTokenSource.CreateLinkedTokenSource(token);
        serving = Serve(stop.Token);
    }

    public static string DotNetHost()
    {
        var path = Environment.ProcessPath;
        if (path != null && Path.GetFileName(path).Equals("dotnet.exe", StringComparison.OrdinalIgnoreCase))
            return path;
        var host = Path.GetFullPath(Path.Combine(System.Runtime.InteropServices.RuntimeEnvironment.GetRuntimeDirectory(),
            "..", "..", "..", "dotnet.exe"));
        if (!File.Exists(host)) throw new AnalysisException("未找到 .NET 运行环境。");
        return host;
    }

    public static string BridgeFile => typeof(MingCleanUp.Bridge.Program).Assembly.Location;

    async Task Serve(CancellationToken token)
    {
        try
        {
            // Some clients start a short-lived discovery process before opening their actual stdio session.
            for (int probe = 0; probe <= 2; probe++)
            {
                await pipe.WaitForConnectionAsync(token).ConfigureAwait(false);
                if (!await Conversation(token).ConfigureAwait(false)) break;
                pipe.Disconnect();
            }
        }
        catch (Exception e) when (e is IOException or OperationCanceledException or ObjectDisposedException) { }
    }

    async Task<bool> Conversation(CancellationToken token)
    {
        var utf = new UTF8Encoding(false);
        using var reader = new StreamReader(pipe, utf, false, 4096, true);
        await using var writer = new StreamWriter(pipe, utf, 4096, true) { AutoFlush = true };
        bool discoveryOnly = true;
        while (await reader.ReadLineAsync(token).ConfigureAwait(false) is { Length: <= 65536 } line)
        {
            var reply = Respond(() => session, line, out var discovery);
            discoveryOnly &= discovery;
            await writer.WriteLineAsync(reply.AsMemory(), token).ConfigureAwait(false);
        }
        return discoveryOnly;
    }

    internal static string Respond(InventorySession session, string line) => Respond(() => session, line, out _);

    internal static string Respond(Func<InventorySession> getSession, string line, out bool discovery)
    {
        discovery = false;
        try
        {
            using var doc = JsonDocument.Parse(line, new() { MaxDepth = 16, AllowDuplicateProperties = false });
            var request = doc.RootElement;
            if (!request.TryGetProperty("id", out var id)) return "";
            if (id.ValueKind is not (JsonValueKind.String or JsonValueKind.Number)) return "";
            object? response = null;
            var method = request.GetProperty("method").GetString();
            request.TryGetProperty("params", out var data);
            discovery = method == "server/discover";
            switch (method)
            {
                case "initialize":
                    response = new
                    {
                        protocolVersion = data.GetProperty("protocolVersion").GetString(),
                        capabilities = new { tools = new { } },
                        serverInfo = new { name = "mingcleanup", version = "1.0" }
                    };
                    break;
                case "ping": response = new { }; break;
                case "tools/list": response = new { tools = InventorySession.Tools }; break;
                case "tools/call":
                    data.TryGetProperty("arguments", out var fields);
                    try
                    {
                        var name = data.GetProperty("name").GetString();
                        if (name is not ("inventory" or "inspect")) throw new ArgumentException();
                        var text = getSession().Call(name, fields);
                        response = new { content = new[] { new { type = "text", text } }, isError = false };
                    }
                    catch (Exception e) when (e is ArgumentException or InvalidOperationException or KeyNotFoundException or JsonException)
                    {
                        response = new { content = new[] { new { type = "text", text = "Invalid request. Use inventory or inspect with valid result IDs." } }, isError = true };
                    }
                    break;
            }
            return response == null
                ? JsonSerializer.Serialize(new { jsonrpc = "2.0", id, error = new { code = -32601, message = "Unknown method" } })
                : JsonSerializer.Serialize(new { jsonrpc = "2.0", id, result = response });
        }
        catch (Exception e) when (e is InvalidOperationException or JsonException or KeyNotFoundException)
        {
            return """{"jsonrpc":"2.0","id":null,"error":{"code":-32600,"message":"Invalid request"}}""";
        }
    }

    public async ValueTask DisposeAsync()
    {
        await stop.CancelAsync().ConfigureAwait(false);
        try { await serving.ConfigureAwait(false); }
        finally { pipe.Dispose(); stop.Dispose(); }
    }
}
