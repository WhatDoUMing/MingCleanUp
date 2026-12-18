using System.Diagnostics;
using System.Text;
using System.Text.Json;
using Microsoft.Win32;

namespace MingCleanUp.Services;

public sealed class DshProvider : IAnalysisProvider
{
    const string VerifiedVersion = "0.2.1-rc.2";
    const string MissingKey = "DSH 后台模式需要 DEEPSEEK_API_KEY，不会读取桌面版保存的登录凭据。";
    const string Mismatch = "该 DSH 版本或工具配置未通过只读校验，未发送文件信息。";
    static readonly string[] Disabled = (
        "tool-plugin-manager session-title-llm tool-working-directory otel session-telemetry-otel tool-bash " +
        "tool-pwsh tool-jobs tool-fs tool-fs-search agent-instructions skill-filesystem tool-skill plan-mode " +
        "subagent-spawn-in-process subagent-fork-in-process tool-subagent-control tool-subagent-list-agents " +
        "tool-subagent tool-subagent-fork ptc-runtime workflow-ptc tool-workflow tool-result-pruner tool-todo " +
        "tool-goal web-search-deepseek web-fetch-http tool-web mcp-resources").Split(' ');
    readonly string model;
    readonly Uri? testServer;
    string? cli, node;
    public string Name => "DeepSeek Harness";

    public DshProvider(string model = "") => this.model = model;

    internal DshProvider(Uri localTest) : this()
    {
        if (!localTest.IsLoopback || localTest.Host != "127.0.0.1" || localTest.Scheme != "http")
            throw new ArgumentException("仅限本机模拟服务。");
        testServer = localTest;
    }

    static IEnumerable<string> Locations()
    {
        string package = Path.Combine("node_modules", "@deepseek-ai", "dsh");
        yield return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "npm", package);
        foreach (var hive in new[] { Registry.CurrentUser, Registry.LocalMachine })
        {
            using var uninstall = hive.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall");
            if (uninstall == null) continue;
            foreach (string id in uninstall.GetSubKeyNames())
            {
                using var entry = uninstall.OpenSubKey(id);
                if (entry?.GetValue("DisplayName") is not string name ||
                    !(name.StartsWith("DSH Desktop ", StringComparison.Ordinal) || name.StartsWith("DSH NEXT ", StringComparison.Ordinal)))
                    continue;
                if (entry.GetValue("DisplayIcon") is string icon &&
                    Path.GetDirectoryName(icon.Trim('"')) is string location && Path.IsPathFullyQualified(location))
                    yield return Path.Combine(location, "resources", "app", package);
            }
        }
    }

    public Task<AgentStatus> CheckAsync(CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        try
        {
            node = (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator)
                .Select(p => p.Trim().Trim('"')).Where(p => p.Length >= 3 && p[1] == ':' && Path.IsPathFullyQualified(p))
                .Select(p => Path.Combine(p, "node.exe")).FirstOrDefault(File.Exists);
            if (node == null) return Task.FromResult(new AgentStatus(false, "未找到运行 DSH 所需的 Node.js。"));
            var installed = false;
            foreach (var path in Locations())
            {
                var package = Path.Combine(path, "package.json");
                if (!File.Exists(package)) continue;
                installed = true;
                using var meta = JsonDocument.Parse(File.ReadAllText(package));
                if (meta.RootElement.GetProperty("version").GetString() != VerifiedVersion ||
                    meta.RootElement.GetProperty("name").GetString() != "@deepseek-ai/dsh") continue;
                var file = Path.Combine(path, "lib", "bin.js");
                if (!File.Exists(file)) continue;
                cli = file;
                if (testServer == null && string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("DEEPSEEK_API_KEY")))
                    return Task.FromResult(new AgentStatus(false, MissingKey, cli));
                return Task.FromResult(new AgentStatus(true, "已找到 DSH 和后台凭据，调用时验证权限。", cli));
            }
            return Task.FromResult(new AgentStatus(false, installed ? Mismatch : "未找到 DSH 后台运行组件。"));
        }
        catch { return Task.FromResult(new AgentStatus(false, "无法检查 DSH 的安装位置和版本。")); }
    }

    internal static string Patch(string pipe, string model)
    {
        if (!CodexProvider.ValidModel(model)) throw new AnalysisException("模型名称无效。");
        var disabled = string.Join("\n", Disabled.Select(id => $"- id: {id}\n  disabled: true"));
        var customModel = model.Length == 0 ? "" :
            $"- id: agent-default-model\n  config:\n    model: {JsonSerializer.Serialize(model)}\n";
        return disabled + "\n" + customModel + $"""
            - insert:
                - id: mc-inventory
                  name: '@deepseek-ai/dsh-mcp-client'
                  config:
                    serverName: mingcleanup
                    transport: stdio
                    failOnStartupError: true
                    command: {JsonSerializer.Serialize(InventoryBridge.DotNetHost())}
                    args: {JsonSerializer.Serialize(new[] {InventoryBridge.BridgeFile, "--query-pipe", pipe})}
            """;
    }

    internal static bool SafeConfig(string config)
    {
        var blocks = config.Replace("\r", "").Split("\n- id: ").Skip(1)
            .Select(b => b.Split('\n')).ToArray();
        if (blocks.Any(b => b[0].StartsWith("tool-", StringComparison.Ordinal) && !Disabled.Contains(b[0]))) return false;
        return Disabled.All(id => blocks.Count(b => b[0] == id && b.Contains("  disabled: true")) == 1) &&
            blocks.Count(b => b[0] == "mc-inventory" && b.Contains("    serverName: mingcleanup")) == 1 &&
            blocks.Count(b => b.Any(l => l.Contains("dsh-mcp-client", StringComparison.Ordinal))) == 1;
    }

    public async Task<string> AnalyzeAsync(InventorySession session, CancellationToken token)
    {
        var status = await CheckAsync(token);
        if (!status.Available) throw new AnalysisException(status.Message);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromMinutes(12));
        await using var bridge = new InventoryBridge(session, timeout.Token);
        var work = Directory.CreateTempSubdirectory("MingCleanUp-DSH-").FullName;
        try
        {
            var patch = Path.Combine(work, "read-only.yml");
            await File.WriteAllTextAsync(patch, Patch(bridge.Name, model), token).ConfigureAwait(false);
            var config = await Invoke(work, patch, true, timeout.Token).ConfigureAwait(false);
            if (!SafeConfig(config)) throw new AnalysisException(Mismatch);
            var result = await Invoke(work, patch, false, timeout.Token).ConfigureAwait(false);
            foreach (var line in result.Split('\n', StringSplitOptions.RemoveEmptyEntries).Reverse())
            {
                using var doc = JsonDocument.Parse(line);
                if (doc.RootElement.GetProperty("type").GetString() == "final")
                    return doc.RootElement.GetProperty("text").GetString() ?? throw new JsonException();
            }
            throw new AnalysisException("DSH 未返回完整结果。");
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested)
        { throw new AnalysisException("DSH 响应超时，已保留本地判断。"); }
        finally
        {
            var temp = Path.TrimEndingDirectorySeparator(Path.GetFullPath(Path.GetTempPath()));
            if (string.Equals(Path.GetDirectoryName(Path.GetFullPath(work)), temp, StringComparison.OrdinalIgnoreCase) &&
                Path.GetFileName(work).StartsWith("MingCleanUp-DSH-", StringComparison.Ordinal))
            {
                try
                {
                    if (!File.GetAttributes(work).HasFlag(FileAttributes.ReparsePoint)) Directory.Delete(work, true);
                }
                catch (Exception e) when (e is UnauthorizedAccessException or IOException) { }
            }
        }
    }

    async Task<string> Invoke(string work, string patch, bool check, CancellationToken token)
    {
        var utf = new UTF8Encoding(false);
        var start = new ProcessStartInfo(node!)
        {
            WorkingDirectory = work, UseShellExecute = false, CreateNoWindow = true, RedirectStandardInput = true,
            RedirectStandardOutput = true, RedirectStandardError = true, StandardInputEncoding = utf,
            StandardOutputEncoding = utf, StandardErrorEncoding = utf
        };
        foreach (var key in start.Environment.Keys.ToArray())
            if (new[] { "DSH_", "NODE_", "OPENAI_", "CODEX_", "DEEPSEEK_", "ARK_" }.Any(s => key.StartsWith(s, StringComparison.OrdinalIgnoreCase)))
                start.Environment.Remove(key);
        start.Environment["DSH_HOME"] = Path.Combine(work, "home");
        if (!check)
        {
            if (testServer != null)
            {
                start.Environment["DEEPSEEK_API_KEY"] = "synthetic-only";
                start.Environment["DEEPSEEK_BASE_URL"] = testServer.AbsoluteUri;
            }
            else start.Environment["DEEPSEEK_API_KEY"] = Environment.GetEnvironmentVariable("DEEPSEEK_API_KEY");
        }
        foreach (var arg in new[] { cli!, "--profile", "headless", "--patch", patch, check ? "--dump-config" : "--json" })
            start.ArgumentList.Add(arg);
        if (!check) start.ArgumentList.Add("-");
        token.ThrowIfCancellationRequested();
        using var process = Process.Start(start) ?? throw new AnalysisException("无法启动 DSH。");
        using var stop = token.Register(() =>
        {
            try { if (!process.HasExited) process.Kill(true); } catch (Exception) { }
        });
        try
        {
            var output = CodexProvider.ReadBounded(process.StandardOutput, 8388608, token);
            var error = CodexProvider.ReadBounded(process.StandardError, 0, token);
            if (!check)
                await process.StandardInput.WriteAsync((InventorySession.Prompt + "\n只返回匹配以下 JSON Schema 的对象，不加围栏。\n" +
                    InventorySession.Schema).AsMemory(), token).ConfigureAwait(false);
            process.StandardInput.Close();
            await process.WaitForExitAsync(token).ConfigureAwait(false);
            await error.ConfigureAwait(false);
            var result = await output.ConfigureAwait(false);
            token.ThrowIfCancellationRequested();
            if (process.ExitCode != 0) throw new AnalysisException(check ? Mismatch : "DSH 未完成查询，请检查凭据和网络。");
            return result;
        }
        finally
        {
            if (!process.HasExited)
            {
                try { process.Kill(true); await process.WaitForExitAsync().ConfigureAwait(false); }
                catch (Exception) { }
            }
        }
    }
}
