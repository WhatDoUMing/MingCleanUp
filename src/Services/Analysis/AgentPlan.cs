using System.Text.RegularExpressions;
using MingCleanUp.Core;

namespace MingCleanUp.Services;

public enum AdviceTier { Rebuild, Review, Keep }

public sealed record AgentFacts(string Id, string Category, string Kind, string Format, double MiB,
    int? DaysSinceModified, bool InProject, bool Personal, bool Preview, int VerifiedInputs,
    string? Group, int? GroupSize, int? NewerPreviews, int? VersionNumber, int? HigherNumberedPreviews,
    string? Keeper, AdviceTier Limit, string? Name);

public sealed record AgentEntry(Finding File, AgentFacts Facts);

public static partial class AgentPlan
{
    public const int CliPageSize = 80;
    static readonly HashSet<string> Formats = new((
        ".png .jpg .jpeg .gif .bmp .webp .tif .tiff .heic .avif .dng .cr2 .nef .mp4 .mov .mkv .avi .webm " +
        ".mp3 .flac .wav .m4a .pdf .epub .txt .csv .rtf .doc .docx .xls .xlsx .ppt .pptx .odt .ods .odp " +
        ".psd .ai .svg .blend .zip .7z .rar .tar .gz .iso .msi .msix .exe .dll .pdb .json .md .py .cs .ts .js " +
        ".pyc .log .cache .bin .tmp .dmp .crdownload .part .partial .download .old .bak .appinstaller .db .sqlite " +
        ".vhd .vhdx .vmdk .psb .kra .aep .prproj .aseprite .spv .foz .toc .dxvk-cache .render .prerender").Split(' '));

    // Only fixed labels are allowed through. Reasons, evidence, hashes and project paths stay local.
    public static string Kind(Finding f) => f.Label switch
    {
        "可重建的缓存子项" when f.Reason.StartsWith("Python ", StringComparison.Ordinal) => "Python 字节码缓存",
        "可重建的缓存子项" when f.Reason.StartsWith("pytest ", StringComparison.Ordinal) => "pytest 测试状态",
        "可重建的缓存子项" when f.Reason.StartsWith("NuGet ", StringComparison.Ordinal) => "NuGet 还原文件",
        "可重建的缓存子项" or "已核验的可重建预览" or "留存或用途未核实" or "待核实预览" or
        "久未修改的个人资料" or "工程构建产物" or "重建输入" or "疑似残留" or "大文件" or "大型工程" or
        "久未修改的工程" or "内容相同的文件" or "Steam 历史日志" or "Steam 着色器缓存" or "剪映预设" or
        "游戏目录" or "应用目录" or "软件日志" or "软件缓存目录文件" or "软件下载缓存" or
        "剪映预渲染缓存" or "WPS 恢复备份" or "Visual Studio 组件缓存" or "浏览器磁盘缓存" or
        "Firefox 网页缓存" or "npm 下载缓存" or "图形缓存" or "pip 下载缓存" or "Go 编译缓存" or
        "Gradle 构建缓存" or "Cargo 下载缓存" or "VS Code 界面缓存" or "Cursor 界面缓存" => f.Label,
        _ => "用途未确认"
    };

    [GeneratedRegex(@"^(?:(?:v|version|rev|r|round|pass|iter|迭代|版本)[_\- ]?([0-9]{1,5})|第([0-9]{1,5})[版稿轮])$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex VersionFolder();

    internal static int? Version(Finding file)
    {
        if (file.Category != Category.Iteration || !file.IsPreview) return null;
        var match = VersionFolder().Match(Path.GetFileName(Path.GetDirectoryName(file.Path)) ?? "");
        if (!match.Success) return null;
        return int.Parse(match.Groups[1].Success ? match.Groups[1].Value : match.Groups[2].Value,
            System.Globalization.CultureInfo.InvariantCulture);
    }

    public static bool PrivateLocation(Finding file) => PrivateLocation(file.Path);

    internal static bool PrivateLocation(string path)
    {
        try { return Protection.IsBlocked(path, []); }
        catch (IOException) { return true; }
    }

    internal static AdviceTier Limit(Finding file, Finding? keeper, bool blocked)
    {
        if (blocked || file.IsDirectory || file.Category == Category.Software || file.Eligibility == Eligibility.Locked ||
            string.Equals(file.Path, keeper?.Path, StringComparison.OrdinalIgnoreCase)) return AdviceTier.Keep;
        if (file.IsPersonal || file.NeedsKeeper && keeper == null) return AdviceTier.Review;
        if (file.Category == Category.Cache && file.Eligibility == Eligibility.Selectable &&
            (file.RecommendedCache || file.Label is "可重建的缓存子项" or "Steam 着色器缓存" or "剪映预渲染缓存" or "Visual Studio 组件缓存" or "浏览器磁盘缓存"))
            return AdviceTier.Rebuild;
        if (file.Category == Category.Iteration && file.Eligibility == Eligibility.Batch && file.IsPreview && file.Inputs.Count > 0)
            return AdviceTier.Rebuild;
        return AdviceTier.Review;
    }

    static string Format(Finding file)
    {
        if (file.IsDirectory) return "目录";
        return FormatOf(file.Path);
    }

    internal static string FormatOf(string path)
    {
        var ext = Path.GetExtension(path).ToLowerInvariant();
        return Formats.Contains(ext) ? ext : "其他";
    }

    public static IEnumerable<Finding> Prioritize(IEnumerable<Finding> items) =>
        items.GroupBy(f => f.Category).SelectMany(group =>
            group.OrderBy(f => f.Eligibility == Eligibility.Locked).ThenByDescending(f => f.Size)
                .ThenBy(f => f.Path, StringComparer.Ordinal).Select((file, rank) => (file, rank)))
            .OrderBy(x => x.rank).ThenBy(x => x.file.Category).Select(x => x.file);

    public static AgentEntry[] Create(IReadOnlyList<Finding> scope, IReadOnlyList<Finding> report,
        IReadOnlyDictionary<string, Finding> keepers, bool includeNames, DateTime now)
    {
        if (scope.Count > CliPageSize) throw new ArgumentOutOfRangeException(nameof(scope));
        var ids = scope.Where(f => f.NeedsKeeper && f.Group.Length > 0)
            .Select(f => f.Group).Distinct(StringComparer.Ordinal)
            .Select((key, i) => (key, id: $"G{i + 1}")).ToDictionary(x => x.key, x => x.id, StringComparer.Ordinal);
        var groups = report.Where(f => ids.ContainsKey(f.Group))
            .ToLookup(f => f.Group, f => (f.IsPreview, f.ModifiedUtc, Version: Version(f)), StringComparer.Ordinal);
        var result = new List<AgentEntry>(scope.Count);
        foreach (var file in scope)
        {
            var group = ids.GetValueOrDefault(file.Group);
            var keeper = keepers.GetValueOrDefault(file.Group);
            var blocked = PrivateLocation(file);
            var limit = Limit(file, keeper, blocked);
            var name = includeNames && !blocked && !file.IsDirectory ? Path.GetFileName(file.Path) : null;
            var version = Version(file);
            var facts = new AgentFacts($"F{result.Count + 1:D2}", file.Category.ToString(), Kind(file),
                Format(file), Math.Round(file.Size / 1048576d, 2),
                file.ModifiedUtc == default || file.ModifiedUtc > now ? null : (int)(now - file.ModifiedUtc).TotalDays,
                file.Project.Length > 0, file.IsPersonal, file.IsPreview,
                file.Eligibility == Eligibility.Batch ? file.Inputs.Count : 0,
                group, group != null ? groups[file.Group].Count() : null,
                file.IsPreview && group != null ? groups[file.Group].Count(x => x.IsPreview && x.ModifiedUtc > file.ModifiedUtc) : null,
                version, version != null && group != null ? groups[file.Group].Count(x => x.Version > version) : null,
                !file.NeedsKeeper ? null : keeper == null ? "未指定" :
                    string.Equals(keeper.Path, file.Path, StringComparison.OrdinalIgnoreCase) ? "本件" : "同组另有保留件",
                limit, name);
            result.Add(new(file, facts));
        }
        return [.. result];
    }
}
