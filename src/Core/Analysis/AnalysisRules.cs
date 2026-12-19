using System.Text.RegularExpressions;

namespace MingCleanUp.Core;

internal static class AnalysisRules
{
    private static readonly HashSet<string> SystemAreas = Names("$Recycle.Bin", "System Volume Information",
        "Windows", "Windows.old", "WindowsApps", "WpSystem", "ProgramData", "Recovery", "Boot", "Config.Msi",
        "PerfLogs", "MSOCache", "System32", ".git", ".hg", ".svn", ".mingcleanup", ".MingCleanUp.Vault", "MingCleanUp.Data",
        "MingCleanUp-Quarantine", "PurrgeCache", ".tools", ".work");
    private static readonly HashSet<string> SoftwareAreas = Names("SteamLibrary", "steamapps", "Epic Games", "AppData",
        "User Data", "游戏");
    private static readonly HashSet<string> AgentState = Names(".codex", ".claude", ".agents", ".cursor",
        ".opencode", ".gitlab", ".github", ".idea", "secrets", "credentials", ".ssh", ".gnupg");
    private static readonly HashSet<string> SourceAreas = Names("src", "source", "sources", "assets", "raw",
        "original", "originals", "reference", "references", "footage", "textures", "resources", "node_modules",
        "vendor", ".venv", "venv", "源码", "原稿", "原图", "素材", "源文件", "参考");
    private static readonly HashSet<string> BackupAreas = Names("backup", "backups", ".backup", "bak", "archive",
        "archives", "restore", "备份", "历史备份", "归档", "存档");
    private static readonly HashSet<string> PublishedAreas = Names("release", "releases", "published", "delivered",
        "deliverable", "deliverables", "final", "delivery", "交付", "发布", "已发布", "成品", "终稿", "验收通过");
    private static readonly HashSet<string> OutputAreas = Names("output", "outputs", "artifact", "artifacts", "render",
        "renders", "preview", "previews", "screenshots", "captures", "proofs", "iteration", "iterations", "variants",
        "scratch", "drafts", "candidates", "exports", "generated", "snapshots", "产物", "生成物", "输出", "预览",
        "截图", "对照", "候选", "渲染", "导出", "迭代");
    private static readonly HashSet<string> BuildAreas = Names("bin", "obj", "build", "dist", "out", "target");
    private static readonly HashSet<string> PersonalAreas = Names("Personal", "Documents", "My Documents", "Downloads",
        "Desktop", "Photos", "Pictures", "Videos", "Music", "Homework", "Coursework", "Family", "个人", "个人资料",
        "文档", "作业", "学习", "学习资料", "课堂资料", "课程资料", "复习资料", "下载", "桌面", "照片", "相册",
        "视频", "音乐", "家庭资料");
    private static readonly HashSet<string> ProjectMarkers = Names(".git", ".hg", ".svn", ".jj", "package.json", "pyproject.toml",
        "go.mod", "Cargo.toml", "CMakeLists.txt", "pom.xml", "build.gradle", "build.gradle.kts", "project.godot",
        "Directory.Build.props", "global.json", "pnpm-workspace.yaml", "composer.json", "Gemfile", "mix.exs", "setup.py",
        "requirements.txt");
    private static readonly HashSet<string> ProjectExtensions = Names(".csproj", ".fsproj", ".vcxproj", ".sln", ".slnx",
        ".uproject", ".xcodeproj");
    private static readonly HashSet<string> OfficeFormats = Names(".doc", ".docx", ".docm", ".xls", ".xlsx", ".xlsm",
        ".ppt", ".pptx", ".pptm", ".odt", ".ods", ".odp", ".pages", ".numbers", ".key");
    private static readonly HashSet<string> PersonalFormats = Names(".pdf", ".txt", ".rtf", ".csv", ".epub", ".mobi",
        ".mp3", ".m4a", ".wav", ".flac", ".heic", ".avif", ".dng", ".cr2", ".nef");
    private static readonly HashSet<string> PreviewFormats = Names(".png", ".jpeg", ".jpg", ".webp", ".gif", ".bmp",
        ".tif", ".tiff", ".mp4", ".webm", ".mov", ".avi", ".mkv");
    private static readonly HashSet<string> SourceFormats = Names(".psd", ".psb", ".kra", ".xcf", ".clip", ".ai", ".svg",
        ".blend", ".aep", ".prproj", ".fig", ".aseprite", ".spine", ".fbx", ".gltf", ".glb", ".unity", ".tscn",
        ".ts", ".tsx", ".js", ".jsx", ".cs", ".py", ".cpp", ".c", ".h", ".java", ".rs", ".gd", ".html",
        ".css", ".md", ".toml", ".ini", ".env", ".yaml", ".yml", ".json");
    private static readonly HashSet<string> ResidueFormats = Names(".tmp", ".dmp", ".crdownload", ".part", ".partial",
        ".download", ".old", ".bak", ".msi", ".msix", ".appinstaller");
    private static readonly HashSet<string> ManualFormats = Names(".zip", ".7z", ".rar", ".tar", ".gz", ".iso",
        ".tmp", ".dmp", ".msi", ".msix", ".log", ".cache", ".dat", ".bin", ".m4v", ".m4b", ".ogg", ".opus", ".flv");

    private const RegexOptions NameRegex = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.NonBacktracking;
    private static readonly Regex VersionPattern = new(
        @"(?:^|[_.\-\s])(?:v|ver|version|rev|r|pass|round|draft|iter|candidate|variant|stage)[_\-\s]?\d{1,5}(?:[_.\-\s]|$)|(?:第\s*\d{1,5}\s*(?:版|稿|轮)|(?:迭代|版本)[_\-\s]?\d{1,5})", NameRegex);
    private static readonly Regex PreviewName = new(
        @"(?:^|[^\p{L}\d])(?:preview|proof|render|screenshot|capture|contact[ _-]?sheet|compare|comparison|mockup|thumbnail|frame|demo|draft|output)(?:\d|[^\p{L}]|$)|预览|样张|渲染|截图|对照|草稿|候选|缩略图|冒烟", NameRegex);
    private static readonly Regex ProtectedName = new(
        @"(?:^|[^\p{L}\d])(?:original|source|raw|template|reference|input|texture|master|mask|backup|archive|final|release|released|published|delivered|deliverable)(?:\d|[^\p{L}]|$)|源图|原图|源文件|原稿|原件|底图|素材|参考|备份|归档|终稿|最终版|正式版|发布|交付", NameRegex);

    internal static bool IsVersionName(string name) => VersionPattern.IsMatch(name);

    internal static FolderContext Enter(string path, string name, FolderSignals signals, FolderContext parent)
    {
        var hardRestricted = parent.HardRestricted || SystemAreas.Contains(name) || AgentState.Contains(name);
        var software = SoftwareRules.Recognize(path, name, signals, parent.Software);
        var restricted = parent.Restricted || hardRestricted || InstallRules.IsAppRoot(name)
            || SoftwareAreas.Contains(name) || software != SoftwareKind.None;
        var protectedContent = parent.ProtectedContent || SourceAreas.Contains(name) || BackupAreas.Contains(name)
            || InstallRules.IsSaveArea(name) || Same(name, "Profiles") && !HasSegment(path, "Firefox")
            || PublishedAreas.Contains(name) || ProtectedName.IsMatch(name);
        var container = protectedContent || PersonalAreas.Contains(name) || BuildAreas.Contains(name) || OutputAreas.Contains(name);
        var installation = hardRestricted || container && parent.Installation == null
            ? null : InstallRules.Detect(path, name, signals, parent);
        restricted |= installation != null;
        var area = InstallRules.Area(name, parent, restricted && !hardRestricted);
        var version = !protectedContent && !restricted && IsVersionName(name);
        var output = !protectedContent && !restricted && OutputAreas.Contains(name);
        var newProject = !restricted && !protectedContent && !parent.Version && !version && !output && signals.HasProjectMarker;
        var project = parent.Project;
        var inferred = !restricted && !protectedContent && project.Length == 0 && !newProject && signals.VersionChildren >= 2;
        if (newProject || inferred)
            project = path;

        var build = parent.Build || (!protectedContent && project.Length != 0 && BuildAreas.Contains(name));
        var series = newProject ? "" : parent.Series;
        if (series.Length == 0 && !protectedContent && !restricted)
        {
            if (output)
                series = path;
            else if (version && project.Length != 0)
                series = Path.GetDirectoryName(path) ?? path;
        }

        if (!build && !signals.HasProjectMarker && (signals.HasUninstaller || signals.HasExecutable && signals.HasRuntimeFiles))
            restricted = true;
        return new FolderContext(project, series, !newProject && parent.Output || output, parent.Version || version,
            parent.Personal || PersonalAreas.Contains(name), restricted,
            protectedContent, build, hardRestricted, software, inferred || !newProject && parent.InferredProject, installation, area);
    }

    internal static Finding? Classify(string path, string name, FileStamp stamp, FileAttributes attributes,
        FolderContext scope, DateTime idleBefore, long largeBytes)
    {
        var extension = Path.GetExtension(name);
        var stem = Path.GetFileNameWithoutExtension(name);
        var protectedFile = scope.ProtectedContent || ProtectedName.IsMatch(stem) || SourceFormats.Contains(extension);
        var ordinary = IsOrdinary(attributes, stamp);
        var safe = !scope.Restricted && ordinary;
        if (!scope.HardRestricted && (SoftwareRules.Classify(path, name, extension, scope.Software)
            ?? InstallRules.Data(scope, path, name, extension)) is { } software)
        {
            var level = ordinary && !protectedFile ? software.Level : Eligibility.Locked;
            return Create(path, stamp, software.Category, level, software.Label, software.Reason) with
            {
                Group = "cache:" + (Path.GetDirectoryName(path) ?? path),
                RecommendedCache = level == Eligibility.Selectable && software.Recommend
            };
        }
        if (scope.Installation != null || scope.Area != InstallArea.Program)
            return null;
        var visual = PreviewFormats.Contains(extension);
        var person = !protectedFile && IsPersonal(extension, scope);
        var project = scope.Project;
        var series = scope.Series;
        var versionName = IsVersionName(stem);
        var previewName = visual && PreviewName.IsMatch(stem);
        if (series.Length == 0 && !scope.Restricted && project.Length != 0 && visual && versionName)
            series = Path.GetDirectoryName(path) ?? project;

        if (!scope.Restricted && series.Length != 0 && (visual || scope.Version && (!scope.ProtectedContent || SourceFormats.Contains(extension))))
        {
            var preview = !protectedFile && visual && (scope.Output || previewName || scope.Version);
            return Create(path, stamp, Category.Iteration, preview && safe ? Eligibility.Manual : Eligibility.Locked,
                preview ? "待核实预览" : "留存或用途未核实",
                preview ? "输出目录、版本结构或预览命名提供线索。请打开原件确认用途。"
                    : "可能含源文件、发布件或独有成果，保留原址。") with
            {
                Project = project.Length == 0 ? series : project,
                Group = "iteration:" + series,
                Evidence = "依据工程与相对目录结构归组，文件用途以可核验证据或人工查看为准。",
                IsPreview = preview,
                IsPersonal = person,
                NeedsKeeper = true
            };
        }

        if (person && stamp.ModifiedUtc <= idleBefore)
        {
            return Create(path, stamp, Category.Personal, safe ? Eligibility.Manual : Eligibility.Locked,
                "久未修改的个人资料", "按文件格式、所在目录及最后修改时间筛选。请逐件打开资料确认用途。") with
                { IsPersonal = true, Evidence = "最后修改时间仅用于筛选。" };
        }

        if (!scope.Restricted && !scope.ProtectedContent && !ProtectedName.IsMatch(stem)
            && CacheReason(path, name, extension, scope) is { } cache)
        {
            return Create(path, stamp, Category.Cache, safe ? Eligibility.Selectable : Eligibility.Locked,
                "可重建的缓存子项", cache) with
                { Project = project, Group = "cache:" + (Path.GetDirectoryName(path) ?? path), RecommendedCache = safe };
        }

        if (!scope.Restricted && !scope.ProtectedContent && scope.Build
            && (extension.Equals(".dll", StringComparison.OrdinalIgnoreCase) || extension.Equals(".exe", StringComparison.OrdinalIgnoreCase)
                || extension.Equals(".pdb", StringComparison.OrdinalIgnoreCase)))
        {
            return Create(path, stamp, Category.Cache, Eligibility.Locked, "工程构建产物",
                "文件位于工程构建目录，来源和当前运行依赖需核实。") with { Project = project };
        }

        if (!scope.Restricted && !scope.ProtectedContent && ResidueFormats.Contains(extension))
        {
            var manual = safe && !protectedFile && !scope.Build && ManualFormats.Contains(extension);
            return Create(path, stamp, Category.Residue, manual ? Eligibility.Manual : Eligibility.Locked, "疑似残留",
                manual ? "可能是临时文件、故障转储或安装包。确认没有正在使用它的程序，再决定是否清理。"
                    : "可能是备份、未完成的下载或受保护文件，不能仅凭后缀清理。") with { Project = project };
        }

        if (stamp.Size < largeBytes) return null;
        var canReview = safe && !protectedFile && CanReviewFile(name, scope);
        return Create(path, stamp, Category.Large, canReview ? Eligibility.Manual : Eligibility.Locked, "大文件",
            canReview ? "占用较大。请核对文件用途和备份，确认不再需要后再清理。"
                : "达到体积筛选值，可能是工程依赖、程序文件或受保护内容，仅供定位。")
            with { Project = project, IsPersonal = person };
    }

    internal static bool CanReviewFile(string name, FolderContext scope)
    {
        if (scope.Restricted || scope.ProtectedContent || scope.Build || scope.Installation != null ||
            scope.Project.Length > 0 || scope.Series.Length > 0 || scope.Area != InstallArea.Program)
            return false;
        var ext = Path.GetExtension(name);
        return (ManualFormats.Contains(ext) || OfficeFormats.Contains(ext) || PersonalFormats.Contains(ext) ||
            PreviewFormats.Contains(ext)) && !ProtectedName.IsMatch(Path.GetFileNameWithoutExtension(name));
    }

    internal static bool CanCheckDuplicate(string name, FileStamp stamp, FileAttributes attributes, FolderContext scope, Finding? finding)
    {
        var ext = Path.GetExtension(name);
        return stamp.Size > 0 && IsOrdinary(attributes, stamp) && !scope.Restricted && !scope.ProtectedContent
            && !scope.Build && !ProtectedName.IsMatch(Path.GetFileNameWithoutExtension(name))
            && !SourceFormats.Contains(ext) && !ResidueFormats.Contains(ext)
            && (finding is null || finding.Category is Category.Personal or Category.Large);
    }

    internal static bool IsPersonalFile(string name, FolderContext scope) => IsPersonal(Path.GetExtension(name), scope);

    internal static bool IsUnavailable(FileAttributes attributes)
    {
        const FileAttributes recallOnOpen = (FileAttributes)0x40000;
        const FileAttributes recallOnRead = (FileAttributes)0x400000;
        return (attributes & (FileAttributes.ReparsePoint | FileAttributes.Offline | recallOnOpen | recallOnRead)) != 0;
    }

    internal static Finding Create(string path, FileStamp stamp, Category category, Eligibility eligibility,
        string label, string reason) => new()
        {
            Path = path,
            FileId = stamp.FileId,
            ModifiedUtc = stamp.ModifiedUtc,
            Size = stamp.Size,
            Category = category,
            Eligibility = eligibility,
            Label = label,
            Reason = stamp.Links > 1 ? reason + " 同一文件有多个硬链接，保持只读。" : reason
        };

    private static bool IsPersonal(string extension, FolderContext scope)
    {
        if (scope.Restricted || scope.ProtectedContent || scope.Build
            || scope.Project.Length != 0 && (!scope.InferredProject || !scope.Personal))
            return false;
        return OfficeFormats.Contains(extension) || Same(extension, ".pdf")
            || (scope.Personal && (PersonalFormats.Contains(extension) || PreviewFormats.Contains(extension)));
    }

    internal static bool IsOrdinary(FileAttributes attributes, FileStamp stamp) => stamp.Links == 1 && !stamp.HasStreams
        && (attributes & (FileAttributes.System | FileAttributes.Device | FileAttributes.Encrypted
            | FileAttributes.ReadOnly | FileAttributes.Hidden)) == 0;

    private static string? CacheReason(string path, string name, string extension, FolderContext scope)
    {
        var directory = Path.GetDirectoryName(path) ?? "";
        var directoryName = Path.GetFileName(directory);
        if (Same(directoryName, "__pycache__") && Same(extension, ".pyc") && name.IndexOf(".cpython-", StringComparison.OrdinalIgnoreCase) > 0)
            return "Python 字节码缓存，运行相应代码后可再生成。";
        if (scope.Project.Length != 0 && Same(directoryName, "cache") && HasSegment(directory, ".pytest_cache")
            && (Same(name, "nodeids") || Same(name, "lastfailed") || Same(name, "stepwise")))
            return "pytest 生成的测试状态缓存，可在下一次测试时再建。";
        if (scope.Project.Length != 0 && HasSegment(directory, "obj")
            && (Same(name, "project.assets.json") || Same(name, "project.nuget.cache")
                || name.EndsWith(".nuget.g.props", StringComparison.OrdinalIgnoreCase)
                || name.EndsWith(".nuget.g.targets", StringComparison.OrdinalIgnoreCase)))
            return "NuGet 还原产生的工程中间文件，可通过工程还原再建。";
        return null;
    }

    internal static bool HasSegment(string path, string name)
    {
        var remaining = path.AsSpan();
        while (!remaining.IsEmpty)
        {
            var separator = remaining.IndexOfAny('\\', '/');
            if (separator < 0)
                return remaining.Equals(name, StringComparison.OrdinalIgnoreCase);
            if (remaining[..separator].Equals(name, StringComparison.OrdinalIgnoreCase))
                return true;
            remaining = remaining[(separator + 1)..];
        }
        return false;
    }

    private static bool Same(string a, string b) => a.Equals(b, StringComparison.OrdinalIgnoreCase);
    private static HashSet<string> Names(params string[] items) => new(items, StringComparer.OrdinalIgnoreCase);

    internal sealed record FolderContext(string Project, string Series, bool Output, bool Version, bool Personal,
        bool Restricted, bool ProtectedContent, bool Build, bool HardRestricted, SoftwareKind Software, bool InferredProject,
        Installation? Installation = null, InstallArea Area = InstallArea.Program)
    {
        internal static FolderContext Empty { get; } = new("", "", false, false, false, false, false, false, false,
            SoftwareKind.None, false);
    }

    internal struct FolderSignals
    {
        internal bool HasProjectMarker;
        internal bool HasExecutable;
        internal bool HasLauncher;
        internal bool HasGameRuntime;
        internal bool HasEpicStore;
        internal bool HasXboxManifest;
        internal bool HasGameContent;
        internal bool HasGamePackage;
        internal bool HasBinaries;
        internal bool HasRuntimeFiles;
        internal bool HasUninstaller;
        internal bool HasSteamExecutable;
        internal bool HasSteamApps;
        internal int VersionChildren;

        internal void Observe(string name, bool isDirectory)
        {
            var extension = Path.GetExtension(name);
            HasProjectMarker |= ProjectMarkers.Contains(name) || ProjectExtensions.Contains(extension);
            if (isDirectory)
            {
                if (VersionChildren < 2 && IsVersionName(name))
                    VersionChildren++;
                HasProjectMarker |= Same(name, "src");
                HasRuntimeFiles |= Same(name, "locales") || Same(name, "runtime") || Same(name, "resources");
                HasSteamApps |= Same(name, "steamapps");
                HasEpicStore |= Same(name, ".egstore");
                HasGameContent |= Same(name, "Content");
                HasBinaries |= Same(name, "Binaries");
                return;
            }

            if (Same(extension, ".exe"))
            {
                HasExecutable = true;
                HasUninstaller |= Same(name, "uninstall.exe") || name.StartsWith("unins0", StringComparison.OrdinalIgnoreCase);
                HasSteamExecutable |= Same(name, "steam.exe");
                HasLauncher |= !name.Contains("setup", StringComparison.OrdinalIgnoreCase)
                    && !name.Contains("install", StringComparison.OrdinalIgnoreCase)
                    && !name.StartsWith("unins", StringComparison.OrdinalIgnoreCase);
            }
            HasRuntimeFiles |= Same(extension, ".dll") || name.EndsWith(".runtimeconfig.json", StringComparison.OrdinalIgnoreCase);
            HasGameRuntime |= Same(name, "UnityPlayer.dll") || Same(name, "steam_api64.dll") || Same(name, "steam_api.dll");
            HasXboxManifest |= Same(name, "MicrosoftGame.config");
            HasGamePackage |= Same(extension, ".pak") || Same(extension, ".pck") || Same(extension, ".ucas") || Same(extension, ".utoc");
        }
    }
}
