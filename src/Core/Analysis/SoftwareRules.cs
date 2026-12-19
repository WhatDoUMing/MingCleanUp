using static MingCleanUp.Core.AnalysisRules;

namespace MingCleanUp.Core;

internal enum SoftwareKind { None, Steam, CapCut, Wps, VisualStudio, Chromium }

internal static class SoftwareRules
{
    private static readonly HashSet<string> ShaderTypes = Names(".foz", ".bin", ".toc", ".cache", ".vks", ".dxvk-cache", ".spv");
    private static readonly HashSet<string> RenderTypes = Names(".cache", ".prerender", ".render", ".mp4", ".mov");
    private static readonly HashSet<string> CapCutNames = Names("CapCut", "CapCut Pro", "JianyingPro", "剪映", "剪映专业版");
    private static readonly HashSet<string> WpsNames = Names("WPS-Data", "WPS Office", "kingsoft", "金山办公");
    private static readonly HashSet<string> VisualStudioNames = Names("VisualStudio", "Visual Studio", ".vs");
    private static readonly HashSet<string> WpsBackupNames = Names("backup", "backups", "autobackup", "autosave",
        "recover", "recovery", "备份", "恢复", "自动备份");
    private static readonly HashSet<string> VisualStudioCacheTypes = Names(".cache", ".bin", ".catalog", ".err");

    internal static SoftwareKind Recognize(string path, string name, FolderSignals signals, SoftwareKind previous)
    {
        if (previous != SoftwareKind.None)
            return previous;
        if (signals.HasSteamExecutable && (signals.HasSteamApps || Same(name, "steam")))
            return SoftwareKind.Steam;
        if (Same(name, "steamapps") && (HasSegment(path, "SteamLibrary") || HasSegment(path, "Steam")))
            return SoftwareKind.Steam;
        if (CapCutNames.Contains(name))
            return SoftwareKind.CapCut;
        if (WpsNames.Contains(name))
            return SoftwareKind.Wps;
        if (VisualStudioNames.Contains(name))
            return SoftwareKind.VisualStudio;
        if ((Same(name, "Chrome") && HasSegment(path, "Google")) || (Same(name, "Edge") && HasSegment(path, "Microsoft")))
            return SoftwareKind.Chromium;
        return SoftwareKind.None;
    }

    internal static KnownItem? Classify(string path, string name, string extension, SoftwareKind software)
    {
        if (software == SoftwareKind.None && name.Length is not (32 or 40 or 56 or 61 or 66 or 124)
            && !Same(extension, ".crate") && !ChromiumBlock(name))
            return null;
        var directory = Path.GetDirectoryName(path) ?? "";
        var leaf = Path.GetFileName(directory);
        if (software == SoftwareKind.None && ToolCache(directory, leaf, name, extension) is { } tool)
            return tool;
        if (Same(leaf, "entries") && directory.EndsWith(@"\cache2\entries", StringComparison.OrdinalIgnoreCase)
            && directory.Contains(@"\Firefox\Profiles\", StringComparison.OrdinalIgnoreCase)
            && name.Length == 40 && name.All(char.IsAsciiHexDigit))
            return new(Category.Cache, Eligibility.Selectable, "Firefox 网页缓存",
                "浏览器再次访问时可重新下载网页资源。请先关闭 Firefox。", true);
        if (name.Length == 124 && IsSharded(directory, @"\npm-cache\_cacache\content-v2\sha512", 2, 2) && name.All(char.IsAsciiHexDigit))
            return new(Category.Cache, Eligibility.Selectable, "npm 下载缓存",
                "已下载的软件包缓存。再次安装可能需要联网下载，不包含项目依赖目录。", true);
        if (software == SoftwareKind.None)
            return null;
        if (software == SoftwareKind.Steam && Same(leaf, "logs") && !HasSegment(directory, "steamapps")
            && (name.EndsWith("_log.previous.txt", StringComparison.OrdinalIgnoreCase)
                || name.EndsWith("_logs.previous.txt", StringComparison.OrdinalIgnoreCase)))
        {
            return new KnownItem(Category.Cache, Eligibility.Selectable, "Steam 历史日志",
                "Steam 已轮换的旧日志。处理后会失去这一段排障记录。");
        }
        if (software == SoftwareKind.Steam && ShaderTypes.Contains(extension) && SteamShaderArea(directory))
        {
            return new KnownItem(Category.Cache, Eligibility.Selectable, "Steam 着色器缓存",
                "位于 Steam 的游戏着色器缓存目录。游戏重新生成缓存时可能变慢。");
        }
        if (software == SoftwareKind.CapCut && (HasSegment(directory, "Presets") || HasSegment(directory, "预设")))
        {
            return new KnownItem(Category.Cache, Eligibility.Locked, "剪映预设",
                "预设目录可能含自定义效果或配置，保留原址。");
        }
        if (software == SoftwareKind.CapCut && RenderTypes.Contains(extension) && RenderCacheArea(directory))
        {
            return new KnownItem(Category.Cache, Eligibility.Selectable, "剪映预渲染缓存",
                "位于专用预渲染缓存目录。项目仍有素材时可重新渲染，首次预览可能较慢。");
        }
        if (software == SoftwareKind.Wps && HasWpsBackup(directory))
        {
            return new KnownItem(Category.Residue, Eligibility.Locked, "WPS 恢复备份",
                "位于 WPS 的恢复或备份目录，可能含尚未保存的版本，保留原址。");
        }
        if (software == SoftwareKind.VisualStudio && VisualStudioCacheTypes.Contains(extension)
            && (Same(leaf, "ComponentModelCache") || Same(leaf, "RegistrationCache")))
        {
            return new KnownItem(Category.Cache, Eligibility.Selectable, "Visual Studio 组件缓存",
                "组件或注册缓存可由 Visual Studio 重建，重新启动时可能变慢。", true);
        }
        if (software == SoftwareKind.Chromium && HasSegment(directory, "User Data") && ChromiumBlock(name) &&
            (Same(leaf, "Cache_Data") && Same(Path.GetFileName(Path.GetDirectoryName(directory) ?? ""), "Cache")
             || (Same(leaf, "js") || Same(leaf, "wasm")) && Same(Path.GetFileName(Path.GetDirectoryName(directory) ?? ""), "Code Cache")
             || Same(leaf, "GPUCache")))
        {
            return new KnownItem(Category.Cache, Eligibility.Selectable, "浏览器磁盘缓存",
                "关闭浏览器后再清理。再次访问相关页面时会重新下载或编译缓存资源。", true);
        }
        return null;
    }

    private static KnownItem? ToolCache(string directory, string leaf, string name, string extension)
    {
        if (name.Length is 56 or 61 && (name.Length == 56 || Same(extension, ".body")) &&
            IsSharded(directory, @"\pip\Cache\http-v2", 5, 1) && name[..56].All(char.IsAsciiHexDigit))
            return new(Category.Cache, Eligibility.Selectable, "pip 下载缓存",
                "pip 的 HTTP 下载缓存。再次安装相关包需要联网，不包含虚拟环境。", true);
        if (name.Length == 66 && name[64] == '-' && name[65] is 'a' or 'd' &&
            IsSharded(directory, @"\go-build", 1, 2) && name.StartsWith(leaf, StringComparison.OrdinalIgnoreCase) &&
            name[..64].All(char.IsAsciiHexDigit))
            return new(Category.Cache, Eligibility.Selectable, "Go 编译缓存",
                "Go 编译器生成的缓存，下次构建会重新编译。", true);
        if (name.Length == 32 && directory.EndsWith(@"\.gradle\caches\build-cache-1", StringComparison.OrdinalIgnoreCase)
            && name.All(char.IsAsciiHexDigit))
            return new(Category.Cache, Eligibility.Selectable, "Gradle 构建缓存",
                "本机 Gradle 任务输出缓存。请先结束构建，下次执行可能变慢。", true);
        if (Same(extension, ".crate") && leaf.StartsWith("index.crates.io-", StringComparison.OrdinalIgnoreCase)
            && (Path.GetDirectoryName(directory) ?? "").EndsWith(@"\.cargo\registry\cache", StringComparison.OrdinalIgnoreCase))
            return new(Category.Cache, Eligibility.Selectable, "Cargo 下载缓存",
                "Cargo 下载的软件包压缩文件，再次使用时可能需要联网。", true);
        if (ChromiumBlock(name) && (Same(leaf, "GPUCache") || directory.EndsWith(@"\Cache\Cache_Data", StringComparison.OrdinalIgnoreCase)
            || directory.EndsWith(@"\Code Cache\js", StringComparison.OrdinalIgnoreCase)
            || directory.EndsWith(@"\Code Cache\wasm", StringComparison.OrdinalIgnoreCase)))
        {
            string? label = directory.Contains(@"\Roaming\Code\", StringComparison.OrdinalIgnoreCase) ? "VS Code 界面缓存" :
                directory.Contains(@"\Roaming\Cursor\", StringComparison.OrdinalIgnoreCase) ? "Cursor 界面缓存" : null;
            if (label != null)
                return new(Category.Cache, Eligibility.Selectable, label, "编辑器重新启动时会重建界面缓存。请先保存工作并退出编辑器。", true);
        }
        return null;
    }

    private static bool IsSharded(string directory, string suffix, int levels, int width)
    {
        for (int i = 0; i < levels; i++)
        {
            var segment = Path.GetFileName(directory);
            if (segment.Length != width || !segment.All(char.IsAsciiHexDigit)) return false;
            directory = Path.GetDirectoryName(directory) ?? "";
        }
        return directory.EndsWith(suffix, StringComparison.OrdinalIgnoreCase);
    }

    internal static bool ChromiumBlock(string name) =>
        name.Length == 6 && name.StartsWith("data_", StringComparison.OrdinalIgnoreCase) && name[5] is >= '0' and <= '3'
        || name.Length == 8 && name.StartsWith("f_", StringComparison.OrdinalIgnoreCase) && name[2..].All(char.IsAsciiHexDigit)
        || name.Length == 18 && name[16] == '_' && name[17] is '0' or '1' or 's' && name[..16].All(char.IsAsciiHexDigit)
        || Same(name, "index");

    private static bool SteamShaderArea(string directory)
    {
        var parts = directory.Split('\\', '/');
        for (var index = 0; index + 2 < parts.Length; index++)
        {
            if (Same(parts[index], "steamapps") && Same(parts[index + 1], "shadercache")
                && parts[index + 2].Length > 0 && parts[index + 2].All(char.IsAsciiDigit))
                return true;
        }
        return false;
    }

    private static bool RenderCacheArea(string directory) => (HasSegment(directory, "Cache") || HasSegment(directory, "MediaCache")
        || HasSegment(directory, "缓存")) && (HasSegment(directory, "PreRender") || HasSegment(directory, "PreRendering")
        || HasSegment(directory, "pre_render") || HasSegment(directory, "pre-render") || HasSegment(directory, "预渲染"));

    private static bool HasWpsBackup(string directory) => directory.Split('\\', '/').Any(segment => WpsBackupNames.Contains(segment)
        || segment.StartsWith("Backup-", StringComparison.OrdinalIgnoreCase) || segment.StartsWith("备份-", StringComparison.Ordinal));

    private static bool Same(string first, string second) => first.Equals(second, StringComparison.OrdinalIgnoreCase);
    private static HashSet<string> Names(params string[] values) => new(values, StringComparer.OrdinalIgnoreCase);

    internal sealed record KnownItem(Category Category, Eligibility Level, string Label, string Reason, bool Recommend = false);
}
