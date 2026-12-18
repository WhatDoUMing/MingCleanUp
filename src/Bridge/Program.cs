using System.IO.Pipes;
using System.Text;

namespace MingCleanUp.Bridge;

public static class Program
{
    public static async Task<int> Main(string[] args)
    {
        if (args is not ["--query-pipe", var name] || name.Length != 35 || !name.StartsWith("mc-", StringComparison.Ordinal)
            || !Guid.TryParseExact(name.AsSpan(3), "N", out _)) return 2;
        try
        {
            using var channel = new NamedPipeClientStream(".", name, PipeDirection.InOut,
                PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
            await channel.ConnectAsync(15000);
            var utf = new UTF8Encoding(false);
            using var reader = new StreamReader(channel, utf, false, 4096, true);
            await using var writer = new StreamWriter(channel, utf, 4096, true) { AutoFlush = true };
            Console.InputEncoding = Console.OutputEncoding = utf;
            while (await Console.In.ReadLineAsync() is { } message)
            {
                if (message.Length > 65536) return 2;
                await writer.WriteLineAsync(message);
                if (await reader.ReadLineAsync() is not { } answer) break;
                if (answer.Length > 0) await Console.Out.WriteLineAsync(answer);
            }
            return 0;
        }
        catch (Exception e) when (e is IOException or TimeoutException or UnauthorizedAccessException) { return 1; }
    }
}
