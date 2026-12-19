using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using System.IO.Enumeration;
using Microsoft.Win32.SafeHandles;
using static MingCleanUp.Core.AnalysisRules;

namespace MingCleanUp.Core;

public sealed class ScanEngine
{
    private readonly IReadOnlyDictionary<string, ApprovedPreview> approvedPreviews;

    public ScanEngine() : this([])
    {
    }

    public ScanEngine(IEnumerable<PreviewManifest> approvedManifests)
    {
        approvedPreviews = ContentReview.ValidateManifests(approvedManifests);
    }

    public ScanReport Scan(ScanOptions options, IProgress<ScanProgress>? progress, CancellationToken token,
        IScanInventory? inventory = null)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentOutOfRangeException.ThrowIfNegative(options.IdleDays);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(options.IdleDays, 36500);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(options.LargeBytes);
        token.ThrowIfCancellationRequested();
        return new ScanRun(options, progress, token, approvedPreviews, inventory).Execute();
    }

    private sealed class ScanRun(ScanOptions options, IProgress<ScanProgress>? progress, CancellationToken token,
        IReadOnlyDictionary<string, ApprovedPreview> approvedPreviews, IScanInventory? inventory)
    {
        private const int FindingsPerCategory = 3000;
        private const int FolderLimit = 20000;
        private const int DuplicateInputLimit = 50000;
        private const int GapLimit = 300;
        private readonly ScanReport report = new() { Root = DiskGuard.Normalize(options.Root) };
        private readonly DateTime idleBefore = DateTime.UtcNow.AddDays(-options.IdleDays);
        private readonly HashSet<string> exclusions = new((options.Exclusions ?? []).Select(DiskGuard.Normalize), StringComparer.OrdinalIgnoreCase);
        private readonly HashSet<string> rebuildInputs = approvedPreviews.Values.SelectMany(record => record.Inputs)
            .Select(input => input.Path).ToHashSet(StringComparer.OrdinalIgnoreCase);
        private readonly HashSet<ulong> fileIds = [];
        private readonly HashSet<Guid> extendedIds = [];
        private ulong volume;
        private readonly List<ScanGap> gaps = [];
        private readonly Dictionary<Category, LargestItems<Finding>> findings = [];
        private readonly LargestItems<FolderTotal> folderTotals = new(FolderLimit);
        private readonly LargestItems<DuplicateInput> duplicateInputs = new(DuplicateInputLimit);
        private readonly Stopwatch time = Stopwatch.StartNew();
        private long lastProgress = -1000;
        private readonly IncrementalHash coverage = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);

        internal ScanReport Execute()
        {
            using var signature = coverage;
            if (new DriveInfo(report.Root[..3]).DriveType != DriveType.Fixed)
                throw new IOException("请选择本机固定磁盘");
            MeasureVolume();
            Publish(report.Root, "盘点目录", true);
            if (exclusions.Any(path => IsBelow(report.Root, path)))
                Gap(report.Root, "整段路径已由用户排除");
            else
                Walk();

            var items = findings.Values.SelectMany(bucket => bucket.Items).ToList();
            if (options.Deep)
            {
                Publish(report.Root, "核对重复与重建证据", true);
                ContentReview.Review(items, duplicateInputs.Items, approvedPreviews, idleBefore, FindingsPerCategory,
                    AllowedToVerify, Gap, path => Publish(path, "核对重复与重建证据"), token);
            }

            Publish(report.Root, "核对可审查项目", true);
            CheckEligibility(items);
            report.Items = items.OrderBy(item => item.Category).ThenBy(item => item.Group, StringComparer.Ordinal)
                .ThenByDescending(item => item.Size).ThenBy(item => item.Path, StringComparer.OrdinalIgnoreCase).ToList();
            report.Folders.AddRange(folderTotals.Items.OrderByDescending(item => item.Bytes)
                .ThenBy(item => item.Path, StringComparer.OrdinalIgnoreCase));
            report.FolderTotalsOmitted = folderTotals.Omitted;
            report.FindingsOmitted = findings.Values.Sum(bucket => bucket.Omitted);
            report.DuplicateInputsOmitted = duplicateInputs.Omitted;
            report.Gaps = gaps;
            report.CoverageId = Convert.ToHexString(coverage.GetHashAndReset());
            if (report.GapsOmitted != 0)
                report.Warnings.Add($"另有 {report.GapsOmitted:N0} 处未覆盖位置未逐一列出。");
            if (report.FindingsOmitted != 0)
                report.Warnings.Add($"当前各分类优先展示可核对项目，再按体积排列，另有 {report.FindingsOmitted:N0} 项未列入分类页。");
            if (report.FolderTotalsOmitted != 0)
                report.Warnings.Add($"目录汇总仍含已扫描的子目录，另有 {report.FolderTotalsOmitted:N0} 项目录明细未展开。");
            if (report.DuplicateInputsOmitted != 0)
                report.Warnings.Add($"深查优先核验体积较大的文件，另有 {report.DuplicateInputsOmitted:N0} 个路径未核验重复。");
            if (options.Deep && report.Items.Count(item => item.Category == Category.Duplicate) >= FindingsPerCategory)
                report.Warnings.Add("重复结果达到本次显示上限，可缩小目录再次深查。");
            if (inventory != null)
            {
                Publish(report.Root, "汇总全量文件索引", true);
                inventory.Complete(report, token);
            }
            Publish(report.Root, "完成", true);
            return report;
        }

        private void Walk()
        {
            var stack = new Stack<DirectoryFrame>();
            try
            {
                if (OpenDirectory(report.Root, 0, AncestorContext(report.Root)) is { } root)
                    stack.Push(root);
                while (stack.TryPeek(out var frame))
                {
                    token.ThrowIfCancellationRequested();
                    DirectoryEntry entry;
                    try
                    {
                        if (!frame.Entries.MoveNext())
                        {
                            Complete(stack);
                            continue;
                        }
                        entry = frame.Entries.Current;
                    }
                    catch (Exception e) when (IsReadError(e))
                    {
                        Gap(frame.Path, "目录枚举中断");
                        Complete(stack);
                        continue;
                    }

                    var path = Path.Join(frame.Path, entry.Name);
                    if (exclusions.Contains(path))
                        Gap(path, "路径已由用户排除");
                    else if (IsUnavailable(entry.Attributes))
                        Gap(path, "关联路径或云占位已跳过");
                    else if (entry.IsDirectory)
                    {
                        if (OpenDirectory(path, frame.Depth + 1, frame.Scope) is { } child)
                            stack.Push(child);
                    }
                    else
                        VisitFile(frame, path, entry);
                }
            }
            finally
            {
                while (stack.TryPop(out var open))
                    open.Dispose();
            }
        }

        private FolderContext AncestorContext(string root)
        {
            var ancestors = new Stack<string>();
            for (var parent = Path.GetDirectoryName(root); parent is not null; parent = Path.GetDirectoryName(parent))
                ancestors.Push(parent);
            var context = FolderContext.Empty;
            foreach (var path in ancestors)
            {
                var name = Path.GetFileName(path);
                var signals = default(FolderSignals);
                if (name.Length != 0 && !context.HardRestricted && context.Installation == null && !context.ProtectedContent)
                {
                    try
                    {
                        using var pin = DiskGuard.PinDirectory(path);
                        foreach (var marker in AncestorMarkers)
                        {
                            token.ThrowIfCancellationRequested();
                            var match = Directory.EnumerateFileSystemEntries(path, marker, EnumerateOptions).FirstOrDefault();
                            if (match is not null)
                                signals.Observe(Path.GetFileName(match), marker is "steamapps" or ".egstore" or "src" or "resources" or "runtime" or "locales" or "Content" or "Binaries");
                        }
                    }
                    catch (Exception e) when (IsReadError(e))
                    {
                        Gap(root, "无法核实所选目录的上级工程归属");
                        context = context with { Restricted = true };
                    }
                }
                context = Enter(path, name, signals, context);
            }
            return context;
        }

        private DirectoryFrame? OpenDirectory(string path, int depth, FolderContext inherited)
        {
            IDisposable? pins = null;
            SafeFileHandle? handle = null;
            try
            {
                if (depth == 0) pins = DiskGuard.PinDirectory(path);
                handle = DiskGuard.OpenList(path);
                if (depth == 0)
                {
                    volume = DiskGuard.VolumeId(handle);
                    coverage.AppendData(Convert.FromHexString(DiskGuard.DirectoryId(path)));
                }
                IEnumerable<DirectoryEntry> Entries() => DiskGuard.ReadDirectory(handle, () => Enumerate(path));
                List<DirectoryEntry>? cache = null;
                var name = Path.GetFileName(path);
                var scope = Enter(path, name, default, inherited);
                if (name.Length != 0 && !scope.HardRestricted && !scope.ProtectedContent
                    && inherited.Installation == null && scope.Area == InstallArea.Program)
                {
                    var signals = new FolderSignals();
                    cache = [];
                    foreach (var entry in Entries())
                    {
                        token.ThrowIfCancellationRequested();
                        signals.Observe(entry.Name, entry.IsDirectory);
                        if (cache?.Count == 1024) cache = null;
                        cache?.Add(entry);
                    }
                    scope = Enter(path, name, signals, inherited);
                }
                var frame = new DirectoryFrame(path, depth, scope, pins, handle, (cache ?? Entries()).GetEnumerator());
                report.FoldersScanned++;
                Publish(path, "盘点目录");
                return frame;
            }
            catch (Exception e) when (IsReadError(e))
            {
                handle?.Dispose();
                pins?.Dispose();
                Gap(path, "目录无法安全打开或枚举");
                return null;
            }
            catch
            {
                handle?.Dispose();
                pins?.Dispose();
                throw;
            }
        }

        private void VisitFile(DirectoryFrame frame, string path, DirectoryEntry entry)
        {
            FileStamp stamp;
            try
            {
                stamp = entry.Metadata(path, volume);
            }
            catch (Exception e) when (IsReadError(e))
            {
                Gap(path, "无法获取文件身份，文件可能已变动或无访问权");
                return;
            }

            Span<byte> id = stackalloc byte[16];
            if (entry.Id != Guid.Empty) entry.Id.TryWriteBytes(id);
            else Convert.FromHexString(stamp.FileId.AsSpan(16), id, out _, out _);
            var added = BitConverter.ToUInt64(id[8..]) == 0
                ? fileIds.Add(BitConverter.ToUInt64(id)) : extendedIds.Add(new Guid(id));
            if (!added)
                report.HardLinkAliases++;
            else
            {
                frame.Files++;
                frame.Bytes += stamp.Size;
                report.Files++;
                report.Bytes += stamp.Size;
            }
            if (stamp.ModifiedUtc > frame.LatestWrite)
                frame.LatestWrite = stamp.ModifiedUtc;

            var result = Classify(path, entry.Name, stamp, entry.Attributes, frame.Scope, idleBefore, options.LargeBytes);
            if (result is { Eligibility: Eligibility.Locked } && !IsOrdinary(entry.Attributes, stamp))
                result = result with { Reason = ProtectedReason(stamp, (uint)entry.Attributes) };
            bool installed = result == null && frame.Scope.Installation != null && frame.Scope.Area == InstallArea.Program
                && !InstallRules.IsPrivateFile(Path.GetExtension(entry.Name));
            if (installed && added)
            {
                frame.ProgramBytes += stamp.Size;
                frame.ProgramFiles++;
                if (stamp.ModifiedUtc > frame.ProgramWrite) frame.ProgramWrite = stamp.ModifiedUtc;
            }
            if (inventory != null)
            {
                if (frame.Scope.HardRestricted) inventory.Exclude();
                else
                {
                    var restricted = frame.Scope.ProtectedContent || frame.Scope.Restricted ||
                        !IsOrdinary(entry.Attributes, stamp) || rebuildInputs.Contains(path);
                    var manual = result == null && added && !restricted && CanReviewFile(entry.Name, frame.Scope);
                    inventory.Observe(path, stamp.Size, stamp.ModifiedUtc, frame.Scope.Project, result, !added,
                        restricted, installed, manual ? stamp.FileId : "");
                }
            }
            if (result is not null)
                AddFinding(result);
            if (options.Deep && CanCheckDuplicate(entry.Name, stamp, entry.Attributes, frame.Scope, result))
            {
                var personal = IsPersonalFile(entry.Name, frame.Scope);
                duplicateInputs.Add(new DuplicateInput(path, stamp, personal, frame.Scope.Project), stamp.Size);
            }
            Publish(path, "盘点目录");
        }

        private void Complete(Stack<DirectoryFrame> stack)
        {
            var frame = stack.Pop();
            frame.Dispose();
            if (frame.Depth == 0)
                report.Folders.Add(new FolderTotal(frame.Path, frame.Bytes, frame.Files));
            else if (frame.Depth <= 2)
                folderTotals.Add(new FolderTotal(frame.Path, frame.Bytes, frame.Files), frame.Bytes);
            if (stack.TryPeek(out var parent))
            {
                parent.Files += frame.Files;
                parent.Bytes += frame.Bytes;
                if (frame.Scope.Installation != null && frame.Scope.Installation == parent.Scope.Installation)
                {
                    parent.ProgramBytes += frame.ProgramBytes;
                    parent.ProgramFiles += frame.ProgramFiles;
                    if (frame.ProgramWrite > parent.ProgramWrite) parent.ProgramWrite = frame.ProgramWrite;
                }
                if (frame.LatestWrite > parent.LatestWrite)
                    parent.LatestWrite = frame.LatestWrite;
            }
            if (frame.Scope.Installation is { } install && frame.ProgramFiles > 0
                && (frame.Depth == 0 || frame.Path == install.Root))
            {
                var directory = new Finding
                {
                    Path = frame.Path,
                    Category = Category.Software,
                    Eligibility = Eligibility.Locked,
                    Label = install.Game ? "游戏目录" : "应用目录",
                    Reason = install.Basis + (frame.Path == install.Root ? "" : "本次仅扫描了安装目录的一部分。"),
                    Evidence = $"统计已扫描的 {frame.ProgramFiles:N0} 个程序文件，已扣除识别出的缓存、日志和用户数据。",
                    Size = frame.ProgramBytes,
                    ModifiedUtc = frame.ProgramWrite,
                    IsDirectory = true,
                    IsGame = install.Game
                };
                inventory?.Observe(directory.Path, directory.Size, directory.ModifiedUtc, "", directory, false, true);
                AddFinding(directory);
            }
            if (!frame.Scope.Restricted && frame.Scope.Project == frame.Path && frame.Files > 0
                && (frame.LatestWrite <= idleBefore || frame.Bytes >= options.LargeBytes))
            {
                var directory = new Finding
                {
                    Path = frame.Path,
                    Category = Category.Large,
                    Eligibility = Eligibility.Locked,
                    Label = frame.LatestWrite <= idleBefore ? "久未修改的工程" : "大型工程",
                    Reason = "基于已覆盖的目录体积与文件修改时间，供查看定位。",
                    Project = frame.Path,
                    Size = frame.Bytes,
                    ModifiedUtc = frame.LatestWrite,
                    IsDirectory = true
                };
                inventory?.Observe(directory.Path, directory.Size, directory.ModifiedUtc, directory.Project, directory, false, true);
                AddFinding(directory);
            }
        }

        private void AddFinding(Finding item)
        {
            if (!findings.TryGetValue(item.Category, out var bucket))
                findings[item.Category] = bucket = new LargestItems<Finding>(FindingsPerCategory);
            bucket.Add(item, item.Eligibility == Eligibility.Locked ? item.Size : item.Size | 1L << 62);
        }

        private static string ProtectedReason(FileStamp stamp, uint attributes)
        {
            if (stamp.Links != 1) return "同一文件有多个硬链接，其他位置可能仍在使用。";
            if (stamp.HasStreams) return "文件含附加数据流，不能完整核对，保留原件。";
            if ((attributes & (uint)FileAttributes.ReadOnly) != 0) return "文件本身设置了只读属性，保留原件。";
            if ((attributes & (uint)FileAttributes.Hidden) != 0) return "文件带有隐藏属性，保留原件。";
            return "系统、设备或加密文件受保护。";
        }

        private void CheckEligibility(List<Finding> items)
        {
            var incompleteIteration = findings.TryGetValue(Category.Iteration, out var iteration) && iteration.Omitted != 0;
            var uncertainGroups = new HashSet<string>(StringComparer.Ordinal);
            for (var index = 0; index < items.Count; index++)
            {
                token.ThrowIfCancellationRequested();
                var item = items[index];
                if (item.Eligibility == Eligibility.Locked)
                    continue;
                if (rebuildInputs.Contains(item.Path))
                {
                    items[index] = item with { Eligibility = Eligibility.Locked, Label = "重建输入",
                        Reason = "已批准的生成清单依赖这个文件，保留原址。" };
                    continue;
                }
                Publish(item.Path, "核对可审查项目");
                try
                {
                    var stamp = DiskGuard.Inspect(item.Path);
                    if (!ContentReview.Matches(item, stamp) || stamp.HasStreams || stamp.Links != 1 || stamp.ProtectedAttributes != 0)
                    {
                        if (item.NeedsKeeper)
                            uncertainGroups.Add(item.Group);
                        items[index] = item with { Eligibility = Eligibility.Locked, Reason =
                            stamp.HasStreams || stamp.Links != 1 || stamp.ProtectedAttributes != 0
                                ? ProtectedReason(stamp, stamp.ProtectedAttributes) : "扫描期间文件已变化，请重新扫描。" };
                    }
                }
                catch (Exception e) when (IsReadError(e))
                {
                    Gap(item.Path, "无法复核文件身份及附加数据流");
                    if (item.NeedsKeeper)
                        uncertainGroups.Add(item.Group);
                    items[index] = item with { Eligibility = Eligibility.Locked, Reason = item.Reason + " 文件核对未完成。" };
                }
            }

            for (var index = 0; index < items.Count; index++)
            {
                var item = items[index];
                if (item.Eligibility == Eligibility.Locked)
                    continue;
                if (uncertainGroups.Contains(item.Group))
                    items[index] = item with { Eligibility = Eligibility.Locked, Reason = item.Reason + " 同组有未通过复核的文件。" };
                else if (item.Eligibility == Eligibility.Batch && (incompleteIteration || !AllowedToVerify(item.Project)))
                    items[index] = item with { Eligibility = Eligibility.Manual, Reason = item.Reason + " 工程覆盖不全，需逐件复核。" };
            }
        }

        private bool AllowedToVerify(string project) => IsBelow(project, report.Root) && report.GapsOmitted == 0
            && !gaps.Any(gap => IsBelow(gap.Path, project) || IsBelow(project, gap.Path));

        private static bool IsBelow(string path, string parent) => path.Equals(parent, StringComparison.OrdinalIgnoreCase)
            || (path.Length > parent.Length && path.StartsWith(parent, StringComparison.OrdinalIgnoreCase)
                && (Path.EndsInDirectorySeparator(parent) || path[parent.Length] == '\\'));

        private void Gap(string path, string reason)
        {
            coverage.AppendData(Encoding.UTF8.GetBytes(path + "\0" + reason + "\0"));
            report.Skipped++;
            if (gaps.Count < GapLimit)
                gaps.Add(new ScanGap(path, reason));
            else
                report.GapsOmitted++;
        }

        private void MeasureVolume()
        {
            try
            {
                var drive = new DriveInfo(Path.GetPathRoot(report.Root)!);
                report.VolumeCapacityBytes = drive.TotalSize;
                report.VolumeAvailableBytes = drive.AvailableFreeSpace;
                report.VolumeMeasured = true;
            }
            catch (Exception e) when (IsReadError(e))
            {
                report.Warnings.Add("无法读取卷容量或可用空间。");
            }
        }

        private void Publish(string current, string phase, bool force = false)
        {
            token.ThrowIfCancellationRequested();
            if (progress is null || (!force && time.ElapsedMilliseconds - lastProgress < 150))
                return;
            lastProgress = time.ElapsedMilliseconds;
            progress.Report(new ScanProgress(report.Files, report.Bytes, current, phase));
        }
    }

    internal static bool IsReadError(Exception error) => error is IOException or UnauthorizedAccessException
        or ArgumentException or NotSupportedException or System.Security.SecurityException;

    private static readonly string[] AncestorMarkers = [".git", ".hg", ".svn", "package.json", "pyproject.toml", "go.mod",
        "Cargo.toml", "project.godot", "CMakeLists.txt", "pom.xml", "build.gradle*", "*.csproj", "*.sln", "*.slnx",
        "*.uproject", "src", "uninstall.exe", "unins0*.exe", "steam.exe", "steamapps", "*.exe", "*.dll",
        "*.runtimeconfig.json", "locales", "resources", "runtime", "UnityPlayer.dll", "steam_api*.dll",
        ".egstore", "MicrosoftGame.config", "Content", "Binaries", "*.pak", "*.pck", "*.ucas", "*.utoc"];

    private static readonly EnumerationOptions EnumerateOptions = new()
    {
        AttributesToSkip = 0,
        IgnoreInaccessible = false,
        RecurseSubdirectories = false,
        ReturnSpecialDirectories = false,
        MatchCasing = MatchCasing.CaseInsensitive
    };

    private static FileSystemEnumerable<DirectoryEntry> Enumerate(string path) => new(path,
        static (ref FileSystemEntry entry) => new DirectoryEntry(entry.FileName.ToString(), entry.Attributes),
        EnumerateOptions);

    private sealed class DirectoryFrame(string path, int depth, FolderContext scope, IDisposable? pins,
        SafeFileHandle handle, IEnumerator<DirectoryEntry> entries) : IDisposable
    {
        internal string Path { get; } = path;
        internal int Depth { get; } = depth;
        internal FolderContext Scope { get; } = scope;
        internal IEnumerator<DirectoryEntry> Entries { get; } = entries;
        internal long Bytes { get; set; }
        internal long Files { get; set; }
        internal long ProgramBytes { get; set; }
        internal long ProgramFiles { get; set; }
        internal DateTime ProgramWrite { get; set; }
        internal DateTime LatestWrite { get; set; }

        public void Dispose()
        {
            Entries.Dispose();
            handle.Dispose();
            pins?.Dispose();
        }
    }
}

internal sealed class LargestItems<T>(int capacity)
{
    private readonly PriorityQueue<T, long> queue = new();
    private long seen;

    internal long Omitted => seen - queue.Count;
    internal IEnumerable<T> Items => queue.UnorderedItems.Select(pair => pair.Element);

    internal void Add(T item, long size)
    {
        seen++;
        if (queue.Count < capacity)
            queue.Enqueue(item, size);
        else if (queue.TryPeek(out _, out var smallest) && size > smallest)
            queue.EnqueueDequeue(item, size);
    }
}
