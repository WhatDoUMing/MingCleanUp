using System.Buffers;
using System.Security.Cryptography;
using MingCleanUp.Core;

namespace MingCleanUp.Services;

public sealed record Pick(Finding File, Finding? Keeper = null, FileProof? ReviewedSource = null, FileProof? ReviewedKeeper = null);

public sealed record FileProof(string Path, FileStamp Stamp, string Digest, string ParentId)
{
    public static FileProof Read(string path, CancellationToken token = default)
    {
        var parent = System.IO.Path.GetDirectoryName(DiskGuard.Normalize(path)) ?? throw new IOException("请选择文件");
        using var pin = DiskGuard.PinDirectory(parent);
        using var file = DiskGuard.OpenRead(path);
        return Read(file, path, token);
    }

    internal static FileProof Read(FileStream file, string path, CancellationToken token)
    {
        var before = DiskGuard.Stamp(file.SafeFileHandle);
        if (before.HasStreams || before.Links != 1)
            throw new IOException("文件包含附加数据流或多个硬链接，需要保留");
        using var sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var data = ArrayPool<byte>.Shared.Rent(256 * 1024);
        try
        {
            file.Position = 0;
            int size;
            while ((size = file.Read(data)) != 0)
            {
                token.ThrowIfCancellationRequested();
                sha.AppendData(data, 0, size);
            }
            if (DiskGuard.Stamp(file.SafeFileHandle) != before)
                throw new IOException("校验期间文件发生变化");
            return new(path, before, Convert.ToHexString(sha.GetHashAndReset()),
                DiskGuard.DirectoryId(System.IO.Path.GetDirectoryName(path)!));
        }
        finally { ArrayPool<byte>.Shared.Return(data, clearArray: true); }
    }

    internal void Check(FileStream file, string path, CancellationToken token)
    {
        var proof = Read(file, path, token);
        if (proof.Stamp != Stamp || !string.Equals(proof.Digest, Digest, StringComparison.Ordinal) ||
            (path.Equals(Path, StringComparison.OrdinalIgnoreCase) && ParentId != proof.ParentId))
            throw new IOException($"内容、时间或文件身份已变化，保留本组并重新扫描。{System.IO.Path.GetFileName(Path)}");
    }
}

public sealed class PreparedEntry
{
    public string Id { get; } = Guid.NewGuid().ToString("N");
    public Finding Finding { get; }
    public FileProof Source { get; }
    public FileProof? Keeper { get; }
    public IReadOnlyList<FileProof> Inputs { get; }
    internal PreparedEntry(Finding finding, FileProof source, FileProof? keeper, List<FileProof> inputs)
    {
        Finding = finding;
        Source = source;
        Keeper = keeper;
        Inputs = inputs.AsReadOnly();
    }
}

public sealed class ReviewPlan
{
    public IReadOnlyList<PreparedEntry> Items { get; }
    public string Root { get; }
    private int spent;

    ReviewPlan(string root, List<PreparedEntry> items)
    {
        Root = root;
        Items = items.AsReadOnly();
    }

    internal PreparedEntry[] Consume(IEnumerable<string> ids)
    {
        var set = new HashSet<string>(ids, StringComparer.Ordinal);
        var keep = Items.Where(x => set.Contains(x.Id)).ToArray();
        if (keep.Length == 0 || keep.Length != set.Count)
            throw new InvalidOperationException("复核清单已失效");
        if (Interlocked.Exchange(ref spent, 1) != 0) throw new InvalidOperationException("本次确认已使用");
        return keep;
    }

    public static ReviewPlan Build(ScanReport scan, IReadOnlyCollection<Pick> selections,
        IEnumerable<string> protectedPaths, CancellationToken token = default, IProgress<int>? progress = null)
    {
        if (selections.Count == 0) throw new InvalidOperationException("请选择要处理的文件");
        var root = DiskGuard.Normalize(scan.Root);
        var blocked = protectedPaths.Select(DiskGuard.Normalize).ToArray();
        var members = scan.Items.ToHashSet(ReferenceEqualityComparer.Instance);
        var proofs = new Dictionary<string, FileProof>(StringComparer.OrdinalIgnoreCase);
        var targets = new HashSet<string>(StringComparer.Ordinal);
        var retained = new HashSet<string>(StringComparer.Ordinal);
        var output = new List<PreparedEntry>();

        FileProof Get(string path)
        {
            string full = DiskGuard.Normalize(path);
            if (!Protection.Under(full, root) || !StringComparer.OrdinalIgnoreCase.Equals(path, full))
                throw new IOException("文件不在本次扫描范围内");
            if (!proofs.TryGetValue(full, out var proof))
                proofs[full] = proof = FileProof.Read(full, token);
            return proof;
        }

        FileProof Match(Finding item)
        {
            if (!(item.Category == Category.Other ? scan.ManualFiles.Contains(item) : members.Contains(item)))
                throw new InvalidOperationException("数据来自另一份报告");
            FileProof proof = Get(item.Path);
            if (proof.Stamp.FileId != item.FileId || proof.Stamp.Size != item.Size ||
                proof.Stamp.ModifiedUtc != item.ModifiedUtc ||
                (item.Digest.Length != 0 && !proof.Digest.Equals(item.Digest, StringComparison.OrdinalIgnoreCase)))
                throw new IOException($"扫描后文件已变动，请重新扫描。{Path.GetFileName(item.Path)}");
            return proof;
        }

        foreach (var pick in selections)
        {
            token.ThrowIfCancellationRequested();
            var item = pick.File;
            if (item.Eligibility is not (Eligibility.Manual or Eligibility.Selectable or Eligibility.Batch) ||
                item.IsDirectory || item.Category == Category.Software || Protection.IsBlocked(item.Path, blocked) ||
                (item.Category is Category.Large or Category.Other && item.Eligibility != Eligibility.Manual))
                throw new IOException("清单中含受保护的项目");
            var source = Match(item);
            if (source.Stamp.ProtectedAttributes != 0) throw new IOException("只读、隐藏、加密或系统文件受保护");
            if (!targets.Add(source.Stamp.FileId)) throw new IOException("同一个对象只能选择一次");
            if ((item.Eligibility == Eligibility.Manual || item.IsPersonal || item.Category == Category.Personal) &&
                source != pick.ReviewedSource)
                throw new IOException("请先核对当前版本的原件并逐件确认用途");

            FileProof? keeper = null;
            if (item.NeedsKeeper || item.Category is Category.Duplicate or Category.Iteration)
            {
                var baseItem = pick.Keeper;
                if (baseItem == null || item.Group.Length == 0 || baseItem.Group != item.Group ||
                    baseItem.Category != item.Category || baseItem.FileId == item.FileId ||
                    (item.Category == Category.Iteration && (!item.IsPreview || !baseItem.IsPreview)))
                    throw new IOException("每组需要指定另一份要保留的文件");
                keeper = Match(baseItem);
                if (pick.ReviewedKeeper != keeper)
                    throw new IOException("指定保留后，保留件或其所在目录已变化，请重新核对");
                if (item.Category == Category.Duplicate && !source.Digest.Equals(keeper.Digest, StringComparison.Ordinal))
                    throw new IOException("副本与保留件的内容不同，请重新核对");
                retained.Add(keeper.Stamp.FileId);
            }

            var inputs = new List<FileProof>();
            if (item.Category == Category.Iteration && item.Eligibility == Eligibility.Batch &&
                (item.Inputs.Count == 0 || item.Inputs.Count != item.InputEvidence.Count || item.Digest.Length == 0))
                throw new IOException("缺少可核实的重建依据");
            foreach (string path in item.Inputs)
            {
                var input = Get(path);
                if (!item.InputEvidence.Any(expected =>
                    StringComparer.OrdinalIgnoreCase.Equals(expected.Path, input.Path) &&
                    StringComparer.OrdinalIgnoreCase.Equals(expected.Sha256, input.Digest)))
                    throw new IOException("重建输入与已批准的生成清单不符");
                inputs.Add(input);
                retained.Add(input.Stamp.FileId);
            }
            output.Add(new PreparedEntry(item, source, keeper, inputs));
            progress?.Report(output.Count);
        }
        if (targets.Overlaps(retained))
            throw new IOException("选择中包含其他文件需要的保留件或重建输入");
        return new ReviewPlan(root, output);
    }
}

public static class Protection
{
    static readonly HashSet<string> Protected = new(StringComparer.OrdinalIgnoreCase)
    {
        "Windows", "WindowsApps", "WpSystem", "System Volume Information", "$Recycle.Bin",
        "ProgramData", "System32", "Recovery", ".git", ".svn", ".hg", ".ssh", ".codex", ".claude",
        "PurrgeCache", ".MingCleanUp.Vault", "MingCleanUp.Data", "WPS-Data",
        "JianyingPro Drafts", "备份", "backup", "backups", "存档", "saves", "交付", "已发布", "源文件"
    };

    public static bool Under(string path, string folder)
    {
        if (path.Equals(folder, StringComparison.OrdinalIgnoreCase)) return true;
        var parent = Path.EndsInDirectorySeparator(folder) ? folder : folder + Path.DirectorySeparatorChar;
        return path.StartsWith(parent, StringComparison.OrdinalIgnoreCase);
    }

    public static bool IsBlocked(string path, IEnumerable<string> extra)
    {
        var full = DiskGuard.Normalize(path);
        return full.Split(Path.DirectorySeparatorChar).Any(Protected.Contains)
            || extra.Any(root => Under(full, root));
    }
}
