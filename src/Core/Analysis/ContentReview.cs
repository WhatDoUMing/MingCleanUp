using System.Buffers;
using System.Security.Cryptography;

namespace MingCleanUp.Core;

internal sealed record ApprovedPreview(string Project, string Digest, IReadOnlyList<VerifiedPreviewInput> Inputs);
internal sealed record DuplicateInput(string Path, FileStamp Stamp, bool Personal, string Project);

internal static class ContentReview
{
    private const int SampleBytes = 16 * 1024;

    internal static IReadOnlyDictionary<string, ApprovedPreview> ValidateManifests(IEnumerable<PreviewManifest> manifests)
    {
        ArgumentNullException.ThrowIfNull(manifests);
        var previews = new Dictionary<string, ApprovedPreview>(StringComparer.Ordinal);
        foreach (var manifest in manifests)
        {
            if (manifest is null || manifest.Version != 1 || manifest.Previews is null || manifest.Previews.Count == 0)
                throw new ArgumentException("可信清单应使用第 1 版格式，且包含至少一个预览。", nameof(manifests));
            var root = DiskGuard.Normalize(manifest.ProjectRoot);
            foreach (var preview in manifest.Previews)
            {
                if (preview is null || preview.Inputs is null || preview.Inputs.Count == 0)
                    throw new ArgumentException("每个预览需要明确的本地重建输入。", nameof(manifests));
                var path = RelativeTo(root, preview.RelativePath);
                var digest = NormalizeDigest(preview.Sha256);
                var paths = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { path };
                var inputs = new List<VerifiedPreviewInput>(preview.Inputs.Count);
                foreach (var input in preview.Inputs)
                {
                    if (input is null)
                        throw new ArgumentException("重建输入缺少路径与摘要。", nameof(manifests));
                    var inputPath = RelativeTo(root, input.RelativePath);
                    if (!paths.Add(inputPath))
                        throw new ArgumentException("重建输入含重复路径或指向预览自身。", nameof(manifests));
                    inputs.Add(new VerifiedPreviewInput(inputPath, NormalizeDigest(input.Sha256)));
                }
                if (!previews.TryAdd(path, new ApprovedPreview(root, digest, inputs)))
                    throw new ArgumentException("可信清单重复记录同一个预览路径。", nameof(manifests));
            }
        }
        return previews;
    }

    internal static void Review(List<Finding> items, IEnumerable<DuplicateInput> duplicateInputs,
        IReadOnlyDictionary<string, ApprovedPreview> approved, DateTime idleBefore, int duplicateLimit,
        Func<string, bool> completeCoverage, Action<string, string> gap, Action<string> progress, CancellationToken token)
    {
        var duplicates = FindDuplicates(duplicateInputs, idleBefore, duplicateLimit, gap, progress, token);
        if (duplicates.Count != 0)
        {
            var paths = duplicates.Select(item => item.Path).ToHashSet(StringComparer.Ordinal);
            items.RemoveAll(item => paths.Contains(item.Path));
            items.AddRange(duplicates);
        }

        if (approved.Count == 0)
            return;
        var confirmedInputs = new Dictionary<string, string>(StringComparer.Ordinal);
        for (var index = 0; index < items.Count; index++)
        {
            token.ThrowIfCancellationRequested();
            var item = items[index];
            if (!item.IsPreview || item.IsPersonal || item.Eligibility != Eligibility.Manual
                || !approved.TryGetValue(item.Path, out var record))
                continue;
            if (!string.Equals(item.Project, record.Project, StringComparison.OrdinalIgnoreCase) || !completeCoverage(record.Project))
            {
                items[index] = item with { Evidence = "导入记录的工程归属不一致，或工程覆盖不全。可查看原件逐件核实。" };
                continue;
            }

            try
            {
                progress(item.Path);
                using var file = DiskGuard.OpenRead(item.Path);
                var stamp = DiskGuard.Stamp(file.SafeFileHandle);
                if (!Matches(item, stamp) || !CanUseContent(stamp) || Digest(file, token) != record.Digest
                    || !InputsMatch(record.Inputs, confirmedInputs, token))
                {
                    items[index] = item with { Evidence = "导入记录与现有预览或重建输入有差异。可查看原件逐件核实。" };
                    continue;
                }
                items[index] = item with
                {
                    Eligibility = Eligibility.Batch,
                    Label = "已核验的可重建预览",
                    Evidence = "本机批准的清单与预览内容、工程路径及重建输入摘要一致。",
                    Digest = record.Digest,
                    Inputs = record.Inputs.Select(input => input.Path).ToList(),
                    InputEvidence = record.Inputs
                };
            }
            catch (Exception error) when (ScanEngine.IsReadError(error))
            {
                gap(item.Path, "无法核验导入记录的预览或重建输入");
                items[index] = item with { Evidence = "导入记录核验未完成。可查看原件逐件核实。" };
            }
        }
    }

    private static List<Finding> FindDuplicates(IEnumerable<DuplicateInput> inputs, DateTime idleBefore, int limit,
        Action<string, string> gap, Action<string> progress, CancellationToken token)
    {
        var results = new List<Finding>();
        foreach (var sized in inputs.GroupBy(input => input.Stamp.Size).Where(sized => sized.Skip(1).Any())
                     .OrderByDescending(sized => sized.Key))
        {
            var distinct = sized.DistinctBy(input => input.Stamp.FileId, StringComparer.Ordinal);
            var samples = sized.Key > SampleBytes * 3
                ? ReadGroups(distinct, true, gap, progress, token).Select(group => group.AsEnumerable())
                : [distinct];

            foreach (var sampleGroup in samples)
            {
                foreach (var verified in ReadGroups(sampleGroup, false, gap, progress, token))
                {
                    var remaining = limit - results.Count;
                    if (remaining < 2)
                        return results;
                    foreach (var match in verified.OrderByDescending(input => input.Personal)
                                 .ThenBy(input => input.Path, StringComparer.OrdinalIgnoreCase).Take(remaining))
                    {
                        var eligibility = match.Personal
                            ? match.Stamp.ModifiedUtc <= idleBefore ? Eligibility.Manual : Eligibility.Locked
                            : match.Project.Length == 0 ? Eligibility.Selectable : Eligibility.Locked;
                        results.Add(AnalysisRules.Create(match.Path, match.Stamp, Category.Duplicate, eligibility,
                            "内容相同的文件", match.Personal
                                ? "完整内容摘要一致。个人资料仍需单独逐件复核。"
                                : "完整内容摘要一致。处理副本前请指定保留件。") with
                        {
                            Group = "duplicate:" + verified.Key,
                            Digest = verified.Key,
                            Evidence = "文件大小和完整 SHA-256 一致，未发现额外数据流。",
                            IsPersonal = match.Personal,
                            NeedsKeeper = true,
                            Project = match.Project
                        });
                    }
                }
            }
        }
        return results;
    }

    private static IEnumerable<IGrouping<string, DuplicateInput>> ReadGroups(IEnumerable<DuplicateInput> inputs,
        bool sample, Action<string, string> gap, Action<string> progress, CancellationToken token)
    {
        var hashes = new List<(string Digest, DuplicateInput Input)>();
        foreach (var input in inputs)
        {
            token.ThrowIfCancellationRequested();
            progress(input.Path);
            try
            {
                using var file = DiskGuard.OpenRead(input.Path);
                var stamp = DiskGuard.Stamp(file.SafeFileHandle);
                if (stamp.HasStreams)
                    continue;
                if (!CanUseContent(stamp) || stamp.FileId != input.Stamp.FileId || stamp.Size != input.Stamp.Size
                    || stamp.ModifiedUtc != input.Stamp.ModifiedUtc)
                {
                    gap(input.Path, "重复核验期间文件身份或状态改变");
                    continue;
                }
                hashes.Add((sample ? Sample(file, token) : Digest(file, token), input));
            }
            catch (Exception error) when (ScanEngine.IsReadError(error))
            {
                gap(input.Path, "无法完成重复内容核验");
            }
        }
        return hashes.GroupBy(pair => pair.Digest, pair => pair.Input, StringComparer.Ordinal)
            .Where(group => group.Skip(1).Any());
    }

    private static bool InputsMatch(IReadOnlyList<VerifiedPreviewInput> inputs, Dictionary<string, string> confirmed,
        CancellationToken token)
    {
        foreach (var input in inputs)
        {
            token.ThrowIfCancellationRequested();
            if (!confirmed.TryGetValue(input.Path, out var digest))
            {
                using var file = DiskGuard.OpenRead(input.Path);
                if (!CanUseContent(DiskGuard.Stamp(file.SafeFileHandle)))
                    return false;
                digest = Digest(file, token);
                confirmed[input.Path] = digest;
            }
            if (digest != input.Sha256)
                return false;
        }
        return true;
    }

    internal static bool Matches(Finding item, FileStamp current) => current.FileId == item.FileId
        && current.Size == item.Size && current.ModifiedUtc == item.ModifiedUtc;

    private static bool CanUseContent(FileStamp stamp) => stamp.Links == 1 && !stamp.HasStreams;

    private static string Sample(FileStream file, CancellationToken token)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var bytes = ArrayPool<byte>.Shared.Rent(SampleBytes);
        try
        {
            var last = file.Length - SampleBytes;
            foreach (var offset in new[] { 0L, last / 2, last })
            {
                token.ThrowIfCancellationRequested();
                file.Position = offset;
                file.ReadExactly(bytes.AsSpan(0, SampleBytes));
                hash.AppendData(bytes, 0, SampleBytes);
            }
            return Convert.ToHexString(hash.GetHashAndReset());
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(bytes, clearArray: true);
        }
    }

    private static string Digest(FileStream file, CancellationToken token)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var bytes = ArrayPool<byte>.Shared.Rent(128 * 1024);
        try
        {
            while (true)
            {
                token.ThrowIfCancellationRequested();
                var count = file.Read(bytes);
                if (count == 0)
                    break;
                hash.AppendData(bytes, 0, count);
            }
            return Convert.ToHexString(hash.GetHashAndReset());
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(bytes, clearArray: true);
        }
    }

    private static string RelativeTo(string root, string relative)
    {
        if (string.IsNullOrWhiteSpace(relative) || Path.IsPathRooted(relative) || relative.Contains(':')
            || relative.Split('\\', '/').Any(part => part.Length == 0 || part is "." or ".."))
            throw new ArgumentException("可信清单中的路径必须是工程内相对路径。", nameof(relative));
        return DiskGuard.Normalize(Path.Join(root, relative));
    }

    private static string NormalizeDigest(string digest)
    {
        if (digest is null || digest.Length != 64 || !digest.All(Uri.IsHexDigit))
            throw new ArgumentException("可信清单需要完整的 SHA-256 十六进制摘要。", nameof(digest));
        return digest.ToUpperInvariant();
    }
}
