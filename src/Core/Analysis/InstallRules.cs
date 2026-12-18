using static MingCleanUp.Core.AnalysisRules;

namespace MingCleanUp.Core;

internal enum InstallArea { Program, Cache, Downloads, Logs, UserData }
internal sealed record Installation(string Root, bool Game, string Basis);

internal static class InstallRules
{
    private static readonly HashSet<string> AppRoots = Names("Program Files", "Program Files (x86)", "Software",
        "Applications", "Apps", "Installed Programs", "软件", "程序", "应用程序", "软件安装", "应用安装");
    private static readonly HashSet<string> GameRoots = Names("Games", "Game", "Epic Games", "WeGameApps",
        "XboxGames", "GOG Games", "Riot Games", "游戏", "游戏安装", "单机游戏", "网络游戏");
    private static readonly HashSet<string> Caches = Names("Cache", "Caches", "Cache_Data", "Code Cache",
        "GPUCache", "ShaderCache", "ShaderCaches", "D3DSCache", "webcache", "depotcache", "DownloadCache", "缓存");
    private static readonly HashSet<string> PrivateAreas = Names("save", "saves", "SaveData", "SaveGames", "Saved", "Saved Games",
        "userdata", "User Data", "UserDataLocal", "Profiles", "Screenshots", "Configs", "Config", "Backups", "Backup",
        "存档", "存档备份", "用户数据", "备份", "截图");

    internal static bool IsAppRoot(string name) => AppRoots.Contains(name);

    internal static Installation? Detect(string path, string name, FolderSignals signals, FolderContext parent)
    {
        if (Same(name, "steamapps")) return null;
        if (parent.Installation != null) return parent.Installation;
        if (parent.Project.Length != 0 || signals.HasProjectMarker || parent.Area != InstallArea.Program ||
            parent.ProtectedContent || name.Length == 0 || Caches.Contains(name) || PrivateAreas.Contains(name))
            return null;

        var directory = Path.GetDirectoryName(path) ?? "";
        var owner = Path.GetFileName(directory);
        if (Same(owner, "common") && Same(Path.GetFileName(Path.GetDirectoryName(directory) ?? ""), "steamapps"))
        {
            if (Same(name, "Steamworks Shared") || Same(name, "_CommonRedist"))
                return new(path, false, "位于 Steam 的共享运行库目录。");
            return new(path, true, "位于 Steam 游戏库的 steamapps\\common 目录。");
        }
        if (AppRoots.Contains(name) || GameRoots.Contains(name) && !GameRoots.Contains(owner)) return null;
        if (signals.HasSteamExecutable && (signals.HasSteamApps || Same(name, "Steam")))
            return new(path, false, "识别到 Steam 客户端和平台目录结构。");
        if (signals.HasEpicStore || signals.HasXboxManifest || Same(owner, "XboxGames") && signals.HasGameContent)
            return new(path, true, "识别到游戏平台的安装标记。");
        if (signals.HasGameRuntime && signals.HasLauncher)
            return new(path, true, "识别到启动程序和游戏运行库。");
        if (GameRoots.Contains(owner) && (signals.HasLauncher || signals.HasUninstaller || signals.HasGamePackage ||
            signals.HasGameContent && signals.HasBinaries))
            return new(path, true, "游戏目录内含程序或游戏资源包。");
        if (signals.HasUninstaller || signals.HasLauncher && signals.HasRuntimeFiles)
            return new(path, false, signals.HasUninstaller ? "识别到软件卸载程序。" : "识别到启动程序和配套运行库。");
        if (signals.HasLauncher && (AppRoots.Contains(owner) || Same(owner, "Programs") && HasSegment(directory, "AppData")))
            return new(path, false, "位于应用安装目录，含独立启动程序。");
        return null;
    }

    internal static InstallArea Area(string name, FolderContext parent, bool softwareArea)
    {
        if (parent.Area is InstallArea.Downloads or InstallArea.Cache or InstallArea.Logs) return parent.Area;
        if (!softwareArea) return InstallArea.Program;
        if (Same(name, "DownloadCache") || Same(name, "downloading") || Same(name, "download_cache") ||
            Same(name, "depotcache") || Same(name, "下载缓存")) return InstallArea.Downloads;
        if (Caches.Contains(name)) return InstallArea.Cache;
        if (Same(name, "logs") || Same(name, "log")) return InstallArea.Logs;
        if (PrivateAreas.Contains(name)) return InstallArea.UserData;
        return parent.Area;
    }

    internal static bool IsPrivateFile(string extension) =>
        Same(extension, ".sav") || Same(extension, ".save") || Same(extension, ".bak") ||
        Same(extension, ".ini") || Same(extension, ".cfg");

    internal static SoftwareRules.KnownItem? Data(FolderContext scope, string extension) => scope.Area switch
    {
        _ when IsPrivateFile(extension) => null,
        InstallArea.Cache => new(Category.Cache, false, "软件缓存目录文件",
            "位于应用或游戏缓存目录，尚未确认可重建，保留原址。"),
        InstallArea.Downloads => new(Category.Cache, false, "软件下载缓存",
            "可能仍在下载或等待更新，请在对应平台管理。"),
        _ when (scope.Installation != null || scope.Area == InstallArea.Logs) && Same(extension, ".log") =>
            new(Category.Cache, false, "软件日志", "可能正在使用或需要排障，保留原址。"),
        _ => null
    };

    private static bool Same(string a, string b) => a.Equals(b, StringComparison.OrdinalIgnoreCase);
    private static HashSet<string> Names(params string[] names) => new(names, StringComparer.OrdinalIgnoreCase);
}
