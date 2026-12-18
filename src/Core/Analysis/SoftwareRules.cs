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
        if (software == SoftwareKind.None)
            return null;
        var directory = Path.GetDirectoryName(path) ?? "";
        var leaf = Path.GetFileName(directory);
        if (software == SoftwareKind.Steam && Same(leaf, "logs") && !HasSegment(directory, "steamapps")
            && (name.EndsWith("_log.previous.txt", StringComparison.OrdinalIgnoreCase)
                || name.EndsWith("_logs.previous.txt", StringComparison.OrdinalIgnoreCase)))
        {
            return new KnownItem(Category.Cache, true, "Steam 历史日志",
                "Steam 已轮换的旧日志。处理后会失去这一段排障记录。");
        }
        if (software == SoftwareKind.Steam && ShaderTypes.Contains(extension) && SteamShaderArea(directory))
        {
            return new KnownItem(Category.Cache, true, "Steam 着色器缓存",
                "位于 Steam 的游戏着色器缓存目录。游戏重新生成缓存时可能变慢。");
        }
        if (software == SoftwareKind.CapCut && (HasSegment(directory, "Presets") || HasSegment(directory, "预设")))
        {
            return new KnownItem(Category.Cache, false, "剪映预设",
                "预设目录可能含自定义效果或配置，保留原址。");
        }
        if (software == SoftwareKind.CapCut && RenderTypes.Contains(extension) && RenderCacheArea(directory))
        {
            return new KnownItem(Category.Cache, true, "剪映预渲染缓存",
                "位于专用预渲染缓存目录。项目仍有素材时可重新渲染，首次预览可能较慢。");
        }
        if (software == SoftwareKind.Wps && HasWpsBackup(directory))
        {
            return new KnownItem(Category.Residue, false, "WPS 恢复备份",
                "位于 WPS 的恢复或备份目录，可能含尚未保存的版本，保留原址。");
        }
        if (software == SoftwareKind.VisualStudio && VisualStudioCacheTypes.Contains(extension)
            && (Same(leaf, "ComponentModelCache") || Same(leaf, "RegistrationCache")))
        {
            return new KnownItem(Category.Cache, true, "Visual Studio 组件缓存",
                "组件或注册缓存可由 Visual Studio 重建，重新启动时可能变慢。");
        }
        if (software == SoftwareKind.Chromium && Same(leaf, "Cache_Data") && HasSegment(directory, "User Data")
            && Same(Path.GetFileName(Path.GetDirectoryName(directory) ?? ""), "Cache")
            && (name.Length == 6 && name.StartsWith("data_", StringComparison.OrdinalIgnoreCase) && name[5] is >= '0' and <= '3'
                || name.Length == 8 && name.StartsWith("f_", StringComparison.OrdinalIgnoreCase) && name[2..].All(char.IsAsciiHexDigit)
                || Same(name, "index")))
        {
            return new KnownItem(Category.Cache, true, "浏览器磁盘缓存",
                "浏览器再次访问相关页面后会重新下载缓存资源。");
        }
        return null;
    }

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

    internal sealed record KnownItem(Category Category, bool CanSelect, string Label, string Reason);
}
