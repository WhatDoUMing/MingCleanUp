using System.ComponentModel;
using System.Diagnostics;
using System.Text;
using System.Text.Json;

namespace MingCleanUp.Services;

public sealed class CodexProvider(string model = "") : IAnalysisProvider
{
    const string Missing = "未找到 Codex。请安装或更新 Codex 桌面版，或将 codex.exe 加入 PATH。";
    const string Auth = "请先在 Codex 桌面版登录，或在终端运行 codex login。";
    const string Version = "当前 Codex 不支持所需的隔离选项，请更新 Codex 后重试。";
    const string Offline = "Codex 连接失败，请检查网络和登录状态。";
    string? executable;
    public string Name => "Codex";
    public static bool ValidModel(string? value) => value is { Length: <= 80 } &&
        (value.Length == 0 || char.IsAsciiLetterOrDigit(value[0]) &&
            value.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_' or '.'));

    public async Task<AgentStatus> CheckAsync(CancellationToken token)
    {
        try
        {
            executable = CodexLocator.Locate();
            if (executable == null) return new(false, Missing);
            if (!ValidModel(model)) return new(false, "请检查扫描设置中的模型名称。");
            var result = await Execute(executable, null, "", TimeSpan.FromSeconds(12), token).ConfigureAwait(false);
            return result.Code == 0
                ? new(true, "已登录    " + (model.Length == 0 ? "默认模型" : model), executable)
                : new(false, Auth, executable);
        }
        catch (AnalysisException e) { return new(false, e.Message, executable); }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { throw; }
        catch (Exception) { return new(false, "无法检查 Codex，请检查安装或权限。"); }
    }

    public async Task<string> AnalyzeAsync(InventorySession session, CancellationToken token)
    {
        if (!ValidModel(model)) throw new AnalysisException("模型名称无效。");
        executable ??= CodexLocator.Locate() ?? throw new AnalysisException(Missing);
        await using var bridge = new InventoryBridge(session, token);
        var result = await Execute(executable, InventorySession.Prompt, model, TimeSpan.FromMinutes(12), token, bridge.Name)
            .ConfigureAwait(false);
        if (result.Code != 0) throw new AnalysisException(Failure(result.Error + "\n" + result.Output));
        return ReadEvents(result.Output);
    }

    internal static string Failure(string error)
    {
        bool Has(string value) => error.Contains(value, StringComparison.OrdinalIgnoreCase);
        if (Has("unexpected argument") || Has("unknown feature") || Has("unrecognized") || Has("unknown variant"))
            return Version;
        if (Has("401") || Has("unauthorized") || Has("not logged in") || Has("login required")) return Auth;
        if (Has("429") || Has("usage limit") || Has("quota") || Has("rate limit"))
            return "Codex 额度已用完或请求过于频繁，请稍后再试。";
        if (Has("model") && (Has("not supported") || Has("not found") || Has("does not exist")))
            return "该模型不可用，请在扫描设置中留空或更换模型名称。";
        return Offline;
    }

    internal static string ReadEvents(string stream)
    {
        string? message = null;
        bool completed = false;
        try
        {
            foreach (var line in stream.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                using var doc = JsonDocument.Parse(line, new() { MaxDepth = 20, AllowDuplicateProperties = false });
                var evt = doc.RootElement;
                switch (evt.GetProperty("type").GetString())
                {
                    case "turn.completed":
                        completed = true;
                        break;
                    case "turn.failed":
                        throw new AnalysisException(Failure(line));
                    case "item.started":
                    case "item.completed":
                        var item = evt.GetProperty("item");
                        var type = item.GetProperty("type").GetString();
                        if (type == "agent_message" && evt.GetProperty("type").GetString() == "item.completed")
                            message = item.GetProperty("text").GetString();
                        else if (type == "mcp_tool_call" && item.GetProperty("server").GetString() == "mingcleanup" &&
                            item.GetProperty("tool").GetString() is "inventory" or "inspect") break;
                        else if (type == "tool_call" && item.GetProperty("tool").GetString() is "exec" or "wait") break;
                        else if (type is not ("reasoning" or "agent_message" or "error" or "todo_list"))
                            throw new AnalysisException("Codex 返回了意外的工具事件，未采用该次建议。");
                        break;
                }
            }
            if (!completed || string.IsNullOrWhiteSpace(message)) throw new JsonException();
            return message;
        }
        catch (Exception e) when (e is KeyNotFoundException or InvalidOperationException or JsonException)
        {
            throw new AnalysisException("Codex 没有返回完整的结构化建议，请重试。");
        }
    }

    internal static ProcessStartInfo StartInfo(string exe, string folder, string? schema, string model, string? pipe = null)
    {
        var utf8 = new UTF8Encoding(false);
        var start = new ProcessStartInfo(exe)
        {
            UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = folder,
            RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true,
            StandardInputEncoding = utf8, StandardOutputEncoding = utf8, StandardErrorEncoding = utf8
        };
        foreach (var key in start.Environment.Keys.ToArray())
            if (key.StartsWith("OPENAI_", StringComparison.OrdinalIgnoreCase) ||
                key.StartsWith("ARK_", StringComparison.OrdinalIgnoreCase) || key.StartsWith("DEEPSEEK_", StringComparison.OrdinalIgnoreCase) ||
                key.StartsWith("CODEX_", StringComparison.OrdinalIgnoreCase) &&
                !key.Equals("CODEX_HOME", StringComparison.OrdinalIgnoreCase))
                start.Environment.Remove(key);
        if (schema == null)
        {
            start.ArgumentList.Add("login");
            start.ArgumentList.Add("status");
            return start;
        }
        string[] args =
        [
            "exec", "--ignore-user-config", "--ephemeral", "--skip-git-repo-check", "--sandbox", "read-only",
            "--no-subagents", "--disable", "shell_tool", "--disable", "unified_exec", "--disable", "view_image",
            "--disable", "image_generation", "--disable", "plugins", "--disable", "apps", "--disable", "hooks",
            "--disable", "memories", "-c", "project_doc_max_bytes=0", "-c", "web_search=\"disabled\"",
            "-c", "approval_policy=\"never\"", "-c", "model_reasoning_effort=\"low\"",
            "--color", "never", "--json", "--output-schema", schema
        ];
        foreach (var value in args) start.ArgumentList.Add(value);
        if (pipe != null)
        {
            void Config(string value) { start.ArgumentList.Add("-c"); start.ArgumentList.Add("mcp_servers.mingcleanup." + value); }
            Config("command=" + JsonSerializer.Serialize(InventoryBridge.DotNetHost()));
            Config("args=" + JsonSerializer.Serialize(new[] { InventoryBridge.BridgeFile, "--query-pipe", pipe }));
            Config("required=true");
            Config("startup_timeout_sec=20");
            Config("tool_timeout_sec=120");
        }
        if (model.Length != 0) { start.ArgumentList.Add("--model"); start.ArgumentList.Add(model); }
        start.ArgumentList.Add("-");
        return start;
    }

    internal static async Task<string> ReadBounded(StreamReader reader, int limit, CancellationToken token)
    {
        var text = new StringBuilder();
        var buffer = new char[4096];
        int read;
        while ((read = await reader.ReadAsync(buffer, token).ConfigureAwait(false)) > 0)
            text.Append(buffer, 0, Math.Min(read, limit - text.Length));
        return text.ToString();
    }

    static async Task<(int Code, string Output, string Error)> Execute(string exe, string? prompt, string model,
        TimeSpan timeout, CancellationToken token, string? pipe = null)
    {
        token.ThrowIfCancellationRequested();
        using var source = CancellationTokenSource.CreateLinkedTokenSource(token);
        source.CancelAfter(timeout);
        var folder = Directory.CreateTempSubdirectory("MingCleanUp-Codex-").FullName;
        string? schema = prompt == null ? null : Path.Combine(folder, "response.schema.json");
        using var process = new Process { StartInfo = StartInfo(exe, folder, schema, model, pipe) };
        try
        {
            if (schema != null)
                await File.WriteAllTextAsync(schema, InventorySession.Schema, source.Token).ConfigureAwait(false);
            source.Token.ThrowIfCancellationRequested();
            process.Start();
            using var interrupt = source.Token.Register(() =>
            {
                try { if (!process.HasExited) process.Kill(entireProcessTree: true); }
                catch (Exception e) when (e is Win32Exception or InvalidOperationException or NotSupportedException) { }
            });
            var output = ReadBounded(process.StandardOutput, 8388608, source.Token);
            var error = ReadBounded(process.StandardError, 32768, source.Token);
            try
            {
                if (prompt != null)
                    await process.StandardInput.WriteAsync(prompt.AsMemory(), source.Token).ConfigureAwait(false);
                process.StandardInput.Close();
            }
            catch (IOException) when (process.HasExited) { }
            await process.WaitForExitAsync(source.Token).ConfigureAwait(false);
            var result = (process.ExitCode, await output.ConfigureAwait(false), await error.ConfigureAwait(false));
            source.Token.ThrowIfCancellationRequested();
            return result;
        }
        catch (Exception) when (source.IsCancellationRequested)
        {
            token.ThrowIfCancellationRequested();
            throw new AnalysisException("Codex 响应超时，请检查网络后重试。");
        }
        catch (Win32Exception) { throw new AnalysisException("无法启动 Codex，请检查安装和权限。"); }
        finally
        {
            try { if (!process.HasExited) process.Kill(entireProcessTree: true); }
            catch (Exception e) when (e is Win32Exception or InvalidOperationException or NotSupportedException) { }
            try
            {
                if (schema != null) File.Delete(schema);
                Directory.Delete(folder);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }
    }
}
