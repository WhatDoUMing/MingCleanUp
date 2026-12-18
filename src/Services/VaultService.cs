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
        if (Protection.IsBlocked(entry.Source.Path, exclusions)) throw new IOException("原路径目前受保护");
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
            string vaultId = vault.Ensure(plan.Root);
            var entries = picks.Select(pick => new Receipt(pick.Id, batch, plan.Root, pick.Finding.Group, pick.Source,
                pick.Keeper, pick.Inputs.ToArray(), pick.Finding.Label, pick.Finding.IsPersonal, DateTime.UtcNow,
                Step.Moving, vaultId)).ToArray();
            return Process(entries, progress, token);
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

    BatchResult Process(Receipt[] batch, IProgress<WorkProgress>? progress, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var outcomes = new List<Outcome>();
        foreach (var entry in batch) Valid(entry);
        store.Atomic(() =>
        {
            foreach (var entry in batch)
            {
                if (entry.State == Step.Moving && store.Read<Receipt>(Journal, entry.Id) != null)
                    throw new IOException("清单标识发生冲突");
                Save(entry);
            }
        });
        var pending = batch.ToDictionary(x => x.Id);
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
                    string target = Destination(entry);
                    var file = held.Get(origin);
                    VaultFiles.Rename(file, target);
                    file.Dispose();
                    AfterPhysicalChange?.Invoke(entry);
                    if (!VaultFiles.Missing(origin) || DiskGuard.Inspect(target) != entry.Source.Stamp)
                        throw new IOException("无法验证移动结果，请重新核对记录");
                    var done = entry with { State = entry.State == Step.Moving ? Step.Stored : Step.Restored, Note = null };
                    Save(done);
                    pending.Remove(entry.Id);
                    outcomes.Add(new Outcome(entry.Id, entry.Source.Path, true, target));
                    progress?.Report(new WorkProgress(entry.Source.Path, outcomes.Count, batch.Length));
                }
            }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or OperationCanceledException or ArgumentException)
        {
            string message = error is OperationCanceledException ? "已取消，未继续处理" : Detail(error);
            foreach (var entry in pending.Values)
            {
                var current = Resolve(entry, message);
                Save(current);
                bool done = entry.State == Step.Moving && current.State == Step.Stored ||
                            entry.State == Step.Restoring && current.State == Step.Restored;
                outcomes.Add(new Outcome(entry.Id, entry.Source.Path, done, done ? Destination(entry) : current.Note ?? message));
            }
        }
        return new BatchResult(outcomes, 0);
    }

    string Origin(Receipt entry) => entry.State == Step.Moving ? entry.Source.Path : vault.Target(entry);
    string Destination(Receipt entry) => entry.State == Step.Moving ? vault.Target(entry) : entry.Destination!;

    void PinAndCheck(HeldFiles held, Receipt entry, CancellationToken token)
    {
        var root = vault.Root(entry.Source.Path);
        held.Pin(root);
        if (DiskGuard.DirectoryId(root) != entry.VaultDirectoryId) throw new IOException("隔离目录已被替换");
        if (entry.State == Step.Moving)
        {
            CheckTarget(entry);
            foreach (var file in entry.Retained()) held.Lock(file.Path, file, false, token);
        }
        string target = Destination(entry);
        string folder = Path.GetDirectoryName(target)!;
        held.Pin(folder);
        if (!VaultFiles.Missing(target)) throw new IOException("目标位置已存在文件，请选择其他名称");
        if (entry.State == Step.Restoring && target.Equals(entry.Source.Path, StringComparison.OrdinalIgnoreCase)
            && DiskGuard.DirectoryId(folder) != entry.Source.ParentId)
            throw new IOException("原目录已被替换，请另存到其他位置");
        held.Lock(Origin(entry), entry.Source, true, token);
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
            var archived = vault.Target(entry);
            using var pin = DiskGuard.PinDirectory(Path.GetDirectoryName(archived)!);
            if (DiskGuard.DirectoryId(Path.GetDirectoryName(archived)!) != entry.VaultDirectoryId)
                throw new IOException("隔离区目录身份不符");
            if (Intact(entry.Source, archived))
                return entry with { State = Step.Stored, Note = message };
            if (VaultFiles.Missing(archived))
            {
                if (entry.State == Step.Moving && Intact(entry.Source, entry.Source.Path))
                    return entry with { State = Step.Stopped, Note = message };
                if (entry.State == Step.Restoring && entry.Destination != null &&
                    Protection.Under(DiskGuard.Normalize(entry.Destination), entry.Root[..3]) &&
                    Intact(entry.Source, entry.Destination))
                    return entry with { State = Step.Restored, Note = message };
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

        public FileStream Get(string path) => files[path].Handle;
        public void Dispose()
        {
            foreach (var item in files.Values) item.Handle.Dispose();
            foreach (var pin in pins.Values) pin.Dispose();
        }
    }
}
