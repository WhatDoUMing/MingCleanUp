using System.Buffers.Binary;
using System.IO.Pipes;
using System.Text;
using System.Text.Json;

namespace MingCleanUp.Services;

// One temporary, user-scoped channel, opened only by an explicit copy action.
public sealed class HandoffPipe : IAsyncDisposable
{
    readonly CancellationTokenSource lifetime = new(ChatHandoff.Lifetime);
    readonly Task server;
    readonly ChatHandoff session;
    readonly Action<InventoryReview> completed;
    public string Code { get; } = Guid.NewGuid().ToString("N");
    public bool Active => session.Active && !server.IsCompleted;
    public string Invitation => $"""
        请在本机已安装的 MingCleanUp 目录中接手这一次分析。仅运行 .\mingcleanup.cmd handoff {Code} request 获取脱敏清单，按返回的 instructions 和 schema 分析。
        如需更多明细，用同一命令把 request 换为 inspect，通过 UTF-8 标准输入传入 JSON，可选 cohort、related、offset、count、order。
        完成后把 request 换为 submit，通过 UTF-8 标准输入提交一个完整的建议 JSON 对象，核对 accepted 和 covered。无法提交时把 JSON 发给我。
        只分析这份清单。不要重新扫描、打开原文件、更改设置或执行文件操作。仅限当前 Windows 用户，30 分钟内有效。
        """;

    public HandoffPipe(ChatHandoff session, Action<InventoryReview> completed)
    {
        this.session = session;
        this.completed = completed;
        var pipe = new NamedPipeServerStream(PipeName(Code), PipeDirection.InOut, 1, PipeTransmissionMode.Byte,
            PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
        server = Listen(pipe);
    }

    static string PipeName(string code)
    {
        if (code.Length != 32 || !Guid.TryParseExact(code, "N", out _)) throw new ArgumentException("请求编号无效。");
        return "mingcleanup-handoff-" + code;
    }

    static async Task Write(Stream pipe, string text, CancellationToken token)
    {
        var bytes = Encoding.UTF8.GetBytes(text);
        if (bytes.Length > ChatHandoff.MaxBytes) throw new InvalidDataException();
        var header = new byte[4];
        BinaryPrimitives.WriteInt32LittleEndian(header, bytes.Length);
        await pipe.WriteAsync(header, token).ConfigureAwait(false);
        await pipe.WriteAsync(bytes, token).ConfigureAwait(false);
        await pipe.FlushAsync(token).ConfigureAwait(false);
    }

    static async Task<string> Read(Stream pipe, CancellationToken token)
    {
        var header = new byte[4];
        await pipe.ReadExactlyAsync(header, token).ConfigureAwait(false);
        int length = BinaryPrimitives.ReadInt32LittleEndian(header);
        if (length is < 0 or > ChatHandoff.MaxBytes) throw new InvalidDataException();
        var bytes = new byte[length];
        await pipe.ReadExactlyAsync(bytes, token).ConfigureAwait(false);
        return new UTF8Encoding(false, true).GetString(bytes);
    }

    static string Respond(ChatHandoff session, string message, out InventoryReview? accepted)
    {
        accepted = null;
        try
        {
            if (message == "request") return session.Request();
            if (message.StartsWith("inspect\n", StringComparison.Ordinal)) return session.Inspect(message[8..]);
            if (message.StartsWith("submit\n", StringComparison.Ordinal))
            {
                accepted = session.Submit(message[7..]);
                return JsonSerializer.Serialize(new { accepted = true, covered = accepted.Covered, total = accepted.Total });
            }
            throw new ArgumentException();
        }
        catch (AnalysisException ex) { return JsonSerializer.Serialize(new { error = "review_rejected", message = ex.Message }); }
        catch (Exception e) when (e is ArgumentException or FormatException or JsonException or InvalidOperationException or IOException)
        {
            return """{"error":"invalid_request","message":"Check the command, fields and identifiers."}""";
        }
    }

    async Task Listen(NamedPipeServerStream pipe)
    {
        var token = lifetime.Token;
        using (pipe)
        {
            try
            {
                while (session.Active && !token.IsCancellationRequested)
                {
                    await pipe.WaitForConnectionAsync(token).ConfigureAwait(false);
                    using var exchange = CancellationTokenSource.CreateLinkedTokenSource(token);
                    exchange.CancelAfter(TimeSpan.FromSeconds(15));
                    InventoryReview? accepted = null;
                    try
                    {
                        var message = await Read(pipe, exchange.Token).ConfigureAwait(false);
                        var result = Respond(session, message, out accepted);
                        await Write(pipe, result, exchange.Token).ConfigureAwait(false);
                        // Let the client consume its reply before disconnecting this pipe instance.
                        await pipe.ReadAsync(new byte[1], exchange.Token).ConfigureAwait(false);
                    }
                    catch (Exception e) when (e is IOException or OperationCanceledException or InvalidDataException or DecoderFallbackException) { }
                    finally
                    {
                        if (accepted != null && !token.IsCancellationRequested) completed(accepted);
                    }
                    pipe.Disconnect();
                }
            }
            catch (Exception e) when (e is IOException or OperationCanceledException or ObjectDisposedException) { }
        }
    }

    internal static async Task<string> SendAsync(string code, string operation, string input, CancellationToken token)
    {
        if (operation is not ("request" or "inspect" or "submit")) throw new ArgumentException();
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromSeconds(20));
        using var pipe = new NamedPipeClientStream(".", PipeName(code), PipeDirection.InOut,
            PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
        await pipe.ConnectAsync(2500, timeout.Token).ConfigureAwait(false);
        var request = operation == "request" ? operation : operation + "\n" + input;
        await Write(pipe, request, timeout.Token).ConfigureAwait(false);
        return await Read(pipe, timeout.Token).ConfigureAwait(false);
    }

    public async ValueTask DisposeAsync()
    {
        await lifetime.CancelAsync().ConfigureAwait(false);
        try { await server.ConfigureAwait(false); }
        finally { lifetime.Dispose(); }
    }
}
