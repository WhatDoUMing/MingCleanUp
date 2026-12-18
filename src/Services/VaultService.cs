using MingCleanUp.Core;
using System.Text.Json;

namespace MingCleanUp.Services;

public sealed class VaultService
{
    const string Journal = "receipts";
    readonly LocalStore store;
    readonly VaultFiles vault;
    readonly string[] exclusions;
    readonly IReadOnlyDictionary<string, ApprovedPreview> trusted;
    readonly HashSet<string> requiredInputs;
    internal Action<Receipt>? AfterPhysicalChange { get; init; }

    public VaultService(LocalStore store, IEnumerable<string> protectedPaths, IEnumerable<PreviewManifest>? approved = null)
        : this(store, protectedPaths, approved, null) { }

    internal VaultService(LocalStore store, IEnumerable<string> protectedPaths, IEnumerable<PreviewManifest>? approved,
        string? testVault)
    {
        this.store = store;
        vault = new VaultFiles(testVault == null ? null : DiskGuard.Normalize(testVault));
        exclusions = protectedPaths.Append(store.DirectoryPath).Select(DiskGuard.Normalize).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        trusted = ContentReview.ValidateManifests(approved ?? []);
        requiredInputs = trusted.Values.SelectMany(p => p.Inputs).Select(x => x.Path)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
    }

    public IReadOnlyList<Receipt> Records() => store.List<Receipt>(Journal);
    public string ArchivePath(Receipt receipt) => vault.Target(receipt);
    public string ArchiveDirectory(string source) => vault.Root(source);

    void Save(Receipt item) => store.Save(Journal, item.Id, item);

    static void CheckVolume(string path)
    {
        var drive = new DriveInfo(DiskGuard.Normalize(path)[..3]);
        if (drive.DriveType != DriveType.Fixed || !drive.DriveFormat.Equals("NTFS", StringComparison.OrdinalIgnoreCase))
            throw new IOException("仅支持本地 NTFS 数据盘上的操作");
    }

    void Valid(Receipt entry)
    {
        CheckVolume(entry.Root);
        var source = DiskGuard.Normalize(entry.Source.Path);
        if (!Guid.TryParseExact(entry.Batch, "N", out _) || !Guid.TryParseExact(entry.Id, "N", out _) ||
            !Protection.Under(source, DiskGuard.Normalize(entry.Root)) || Protection.Under(source, vault.Root(source)) ||
            !Protection.Under(vault.Root(source), source[..3]) ||
            !source.Equals(entry.Source.Path, StringComparison.OrdinalIgnoreCase))
            throw new IOException("恢复记录的路径不符合本批范围");
        foreach (var reference in entry.Retained())
            if (!Protection.Under(DiskGuard.Normalize(reference.Path), entry.Root))
                throw new IOException("保留件已超出审查范围");
    }

    void CheckTarget(Receipt entry)
    {
        if (requiredInputs.Contains(entry.Source.Path) || Protection.IsBlocked(entry.Source.Path, exclusions)) throw new IOException("原路径目前受保护");
        if (entry.Inputs.Length != 0)
        {
            if (!trusted.TryGetValue(entry.Source.Path, out var manifest) ||
                manifest.Digest != entry.Source.Digest || manifest.Inputs.Count != entry.Inputs.Length ||
                !entry.Inputs.All(input => manifest.Inputs.Any(m => m.Path.Equals(input.Path, StringComparison.OrdinalIgnoreCase)
                    && m.Sha256 == input.Digest)))
                throw new IOException("生成清单已撤销或更换，请先恢复文件并重新核对");
        }
    }

    void MatchRecord(Receipt expected)
    {
        var record = store.Read<Receipt>(Journal, expected.Id);
        if (record is not { State: Step.Stored } || JsonSerializer.Serialize(record) != JsonSerializer.Serialize(expected))
            throw new IOException("隔离记录已经变更，请刷新清单");
    }

    public BatchResult Isolate(ReviewPlan plan, IEnumerable<string> confirmedIds,
        IProgress<WorkProgress>? progress = null, CancellationToken token = default)
        => Apply(plan, confirmedIds, Step.Moving, progress, token);

    public BatchResult DeletePermanently(ReviewPlan plan, IEnumerable<string> confirmedIds,
        IProgress<WorkProgress>? progress = null, CancellationToken token = default)
        => Apply(plan, confirmedIds, Step.Deleting, progress, token);

    BatchResult Apply(ReviewPlan plan, IEnumerable<string> confirmedIds, Step operation,
        IProgress<WorkProgress>? progress, CancellationToken token)
    {
        lock (store)
        {
            var picks = plan.Consume(confirmedIds);
            token.ThrowIfCancellationRequested();
            CheckVolume(plan.Root);
            string batch = Guid.NewGuid().ToString("N");
            var current = Records();
            if (current.Any(r => r.Pending)) throw new IOException("上次操作尚未核对，请先核对隔离区");
            var retained = current.Where(r => r.InVault || r.NeedsAttention)
                .SelectMany(r => r.Retained()).Select(x => x.Stamp.FileId).ToHashSet();
            if (picks.Any(x => retained.Contains(x.Source.Stamp.FileId)))
                throw new IOException("所选项目仍是隔离件的保留基准或重建输入，请先处理相应隔离记录");
            string vaultId = operation == Step.Moving ? vault.Ensure(plan.Root) : "";
            var entries = picks.Select(pick => new Receipt(pick.Id, batch, plan.Root, pick.Finding.Group, pick.Source,
                pick.Keeper, pick.Inputs.ToArray(), pick.Finding.Label, pick.Finding.IsPersonal, DateTime.UtcNow,
                operation, vaultId)).ToArray();
            return Process(entries, progress, token);
        }
    }

    public BatchResult Purge(IReadOnlyCollection<Receipt> selected, IEnumerable<string> confirmedIds,
        IProgress<WorkProgress>? progress = null, CancellationToken token = default)
    {
        lock (store)
        {
            var ids = confirmedIds.ToHashSet(StringComparer.Ordinal);
            var rows = selected.Where(x => ids.Contains(x.Id)).ToArray();
            if (ids.Count == 0 || rows.Length != ids.Count || rows.Select(x => x.Id).Distinct().Count() != ids.Count)
                throw new InvalidOperationException("请再次复核要清除的隔离件");
            if (rows.Select(x => x.Root[..3]).Distinct(StringComparer.OrdinalIgnoreCase).Count() != 1)
                throw new IOException("请按磁盘分别清除，以便测量可用空间变化");
            foreach (var row in rows) MatchRecord(row);
            return Process(rows.Select(row => row with { State = Step.Purging, Note = null }).ToArray(), progress, token);
        }
    }

    public BatchResult Restore(Receipt stored, string? alternate = null, CancellationToken token = default)
    {
        lock (store)
        {
            MatchRecord(stored);
            string target = alternate == null ? stored.Source.Path : DiskGuard.Normalize(alternate);
            if (!Protection.Under(target, stored.Source.Path[..3]) || Protection.Under(target, vault.Root(stored.Source.Path))
                || Protection.Under(target, store.DirectoryPath))
                throw new IOException("恢复位置须在同一卷，且位于隔离区与运行数据之外");
            if (alternate != null && Protection.IsBlocked(target, exclusions))
                throw new IOException("另存位置已受保护，请选择普通目录");
            return Process([stored with { State = Step.Restoring, Destination = target, Note = null }], null, token);
        }
    }

    static long? Space(string path)
    {
        try { return new DriveInfo(path[..3]).AvailableFreeSpace; }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { return null; }
    }

    BatchResult Process(Receipt[] batch, IProgress<WorkProgress>? progress, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var outcomes = new List<Outcome>();
        bool permanent = batch[0].State is Step.Purging or Step.Deleting;
        long? before = permanent ? Space(batch[0].Root) : null;
        foreach (var entry in batch) Valid(entry);
        store.Atomic(() =>
        {
            foreach (var entry in batch)
            {
                if (entry.State is Step.Moving or Step.Deleting && store.Read<Receipt>(Journal, entry.Id) != null)
                    throw new IOException("清单标识发生冲突");
                Save(entry);
            }
        });
        var pending = batch.ToDictionary(x => x.Id);
        string? attempted = null;
        try
        {
            foreach (var group in batch.GroupBy(x => x.Group.Length == 0 ? x.Id : x.Group))
            {
                using var held = new HeldFiles();
                foreach (var entry in group)
                {
                    token.ThrowIfCancellationRequested();
                    progress?.Report(new WorkProgress(entry.Source.Path, outcomes.Count, batch.Length));
                    PinAndCheck(held, entry, token);
                }
                foreach (var entry in group)
                {
                    token.ThrowIfCancellationRequested();
                    string origin = Origin(entry);
                    string target = permanent ? "" : Destination(entry);
                    foreach (var reference in entry.State == Step.Restoring ? [] : entry.Retained())
                        held.Verify(reference.Path, reference.ParentId);
                    string parentId = entry.State is Step.Moving or Step.Deleting ? entry.Source.ParentId : entry.VaultDirectoryId;
                    var file = held.Verify(origin, parentId);
                    attempted = entry.Id;
                    if (permanent) VaultFiles.Delete(file);
                    else VaultFiles.Rename(file, target);
                    file.Dispose();
                    AfterPhysicalChange?.Invoke(entry);
                    if (!VaultFiles.Missing(origin) || !permanent && DiskGuard.Inspect(target) != entry.Source.Stamp)
                        throw new IOException("无法验证文件状态，请重新核对记录");
                    var state = entry.State switch
                    {
                        Step.Moving => Step.Stored,
                        Step.Restoring => Step.Restored,
                        Step.Deleting => Step.Deleted,
                        Step.Purging => Step.Purged,
                        _ => throw new InvalidOperationException("无效的操作状态")
                    };
                    var done = entry with { State = state, Note = null };
                    Save(done);
                    pending.Remove(entry.Id);
                    attempted = null;
                    outcomes.Add(new Outcome(entry.Id, entry.Source.Path, true, permanent ? "已永久删除" : target));
                    progress?.Report(new WorkProgress(entry.Source.Path, outcomes.Count, batch.Length));
                }
            }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or OperationCanceledException or ArgumentException)
        {
            string message = error is OperationCanceledException ? "已取消，未继续处理" : Detail(error);
            foreach (var entry in pending.Values)
            {
                var current = entry.Id != attempted && entry.State is Step.Deleting or Step.Moving
                    ? entry with { State = Step.Stopped, Note = message } : Resolve(entry, message);
                Save(current);
                bool done = entry.State == Step.Moving && current.State == Step.Stored ||
                            entry.State == Step.Restoring && current.State == Step.Restored;
                outcomes.Add(new Outcome(entry.Id, entry.Source.Path, done, done ? Destination(entry) : current.Note ?? message));
            }
        }
        return new BatchResult(outcomes, permanent ? Space(batch[0].Root) - before : 0);
    }

    string Origin(Receipt entry) => entry.State is Step.Moving or Step.Deleting ? entry.Source.Path : vault.Target(entry);
    string Destination(Receipt entry) => entry.State == Step.Moving ? vault.Target(entry) : entry.Destination!;

    void PinAndCheck(HeldFiles held, Receipt entry, CancellationToken token)
    {
        if (entry.State != Step.Deleting)
        {
            var root = vault.Root(entry.Source.Path);
            held.Pin(root);
            if (DiskGuard.DirectoryId(root) != entry.VaultDirectoryId) throw new IOException("隔离目录已被替换");
        }
        if (entry.State != Step.Restoring)
        {
            CheckTarget(entry);
            foreach (var file in entry.Retained()) held.Lock(file.Path, file, false, token);
        }
        held.Lock(Origin(entry), entry.Source, true, token);
        if (entry.State is Step.Purging or Step.Deleting) return;
        string target = Destination(entry);
        string folder = Path.GetDirectoryName(target)!;
        held.Pin(folder);
        if (!VaultFiles.Missing(target)) throw new IOException("目标位置已存在文件，请选择其他名称");
        if (entry.State == Step.Restoring && target.Equals(entry.Source.Path, StringComparison.OrdinalIgnoreCase)
            && DiskGuard.DirectoryId(folder) != entry.Source.ParentId)
            throw new IOException("原目录已被替换，请另存到其他位置");
    }

    static string Detail(Exception error) => error.Message + (error.InnerException == null ? "" : "    " + error.InnerException.Message);

    internal static bool Intact(FileProof proof, string path)
    {
        try
        {
            using var file = DiskGuard.OpenRead(path);
            proof.Check(file, path, default);
            return true;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException)
        { return false; }
    }

    Receipt Resolve(Receipt entry, string message)
    {
        try
        {
            Valid(entry);
            if (entry.State == Step.Deleting || entry.State == Step.Unknown && entry.VaultDirectoryId.Length == 0)
            {
                if (Intact(entry.Source, entry.Source.Path)) return entry with { State = Step.Stopped, Note = message };
                return entry with { State = Step.Unknown, Note = message + "    无法确认删除结果，未重试。" };
            }
            var archived = vault.Target(entry);
            using var pin = DiskGuard.PinDirectory(Path.GetDirectoryName(archived)!);
            if (DiskGuard.DirectoryId(Path.GetDirectoryName(archived)!) != entry.VaultDirectoryId)
                throw new IOException("隔离区目录身份不符");
            if (Intact(entry.Source, archived))
                return entry with { State = Step.Stored, Note = message };
            if (VaultFiles.Missing(archived))
            {
                if (entry.State is Step.Restoring or Step.Unknown && entry.Destination != null &&
                    Protection.Under(DiskGuard.Normalize(entry.Destination), entry.Root[..3]) &&
                    Intact(entry.Source, entry.Destination))
                    return entry with { State = Step.Restored, Note = message };
                if (entry.State is Step.Moving or Step.Unknown && entry.Destination == null && Intact(entry.Source, entry.Source.Path))
                    return entry with { State = Step.Stopped, Note = message };
            }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException)
        { message += "    " + Detail(error); }
        return entry with { State = Step.Unknown, Note = message + "    无法确定文件状态，请人工核对。" };
    }

    public int Reconcile(bool includeUnknown = false)
    {
        lock (store)
        {
            int count = 0;
            foreach (var entry in Records().Where(x => x.Pending || includeUnknown && x.State == Step.Unknown))
            {
                Save(Resolve(entry, "上次操作中断，已核对文件位置，未继续执行。"));
                count++;
            }
            return count;
        }
    }

    sealed class HeldFiles : IDisposable
    {
        readonly Dictionary<string, IDisposable> pins = new(StringComparer.OrdinalIgnoreCase);
        readonly Dictionary<string, (FileStream Handle, FileProof Proof, bool Mutate)> files = new(StringComparer.OrdinalIgnoreCase);

        public void Pin(string path)
        {
            if (!pins.ContainsKey(path)) pins.Add(path, DiskGuard.PinDirectory(path));
        }

        public void Lock(string path, FileProof proof, bool mutate, CancellationToken token)
        {
            if (files.TryGetValue(path, out var existing))
            {
                if (existing.Proof != proof || mutate || existing.Mutate) throw new IOException("保留件和处理目标冲突");
                return;
            }
            Pin(Path.GetDirectoryName(path)!);
            var handle = DiskGuard.OpenLocked(path, mutate);
            files.Add(path, (handle, proof, mutate));
            proof.Check(handle, path, token);
        }

        // Sharing prevents writes to the primary stream. Attributes and named
        // streams can still change, so check each handle at the point of use.
        public FileStream Verify(string path, string parentId)
        {
            var (handle, proof, mutate) = files[path];
            DiskGuard.CheckLocation(handle.SafeFileHandle, path);
            if (DiskGuard.DirectoryId(Path.GetDirectoryName(path)!) != parentId)
                throw new IOException("文件所在的目录已变化，停止后续处理");
            var stamp = DiskGuard.Stamp(handle.SafeFileHandle);
            if (stamp != proof.Stamp || stamp.Links != 1 || stamp.HasStreams || mutate && stamp.ProtectedAttributes != 0)
                throw new IOException("文件的身份、属性或数据流发生变化，停止后续处理");
            return handle;
        }
        public void Dispose()
        {
            foreach (var item in files.Values) item.Handle.Dispose();
            foreach (var pin in pins.Values) pin.Dispose();
        }
    }
}
