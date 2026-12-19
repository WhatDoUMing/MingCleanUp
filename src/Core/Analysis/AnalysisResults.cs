namespace MingCleanUp.Core;

public sealed record ScanGap(string Path, string Reason);

public sealed partial class ScanReport
{
    internal HashSet<Finding> ManualFiles { get; } = new(ReferenceEqualityComparer.Instance);
    public string CoverageId { get; internal set; } = "";
    public long VolumeCapacityBytes { get; internal set; }
    public long VolumeAvailableBytes { get; internal set; }
    public bool VolumeMeasured { get; internal set; }
    public long HardLinkAliases { get; internal set; }
    public long GapsOmitted { get; internal set; }
    public long FindingsOmitted { get; internal set; }
    public long FolderTotalsOmitted { get; internal set; }
    public long DuplicateInputsOmitted { get; internal set; }
    public IReadOnlyList<ScanGap> Gaps { get; internal set; } = [];
}

public sealed record PreviewManifest(int Version, string ProjectRoot, IReadOnlyList<PreviewRecord> Previews);

public sealed record PreviewRecord(string RelativePath, string Sha256, IReadOnlyList<PreviewInput> Inputs);

public sealed record PreviewInput(string RelativePath, string Sha256);

public sealed record VerifiedPreviewInput(string Path, string Sha256);

public sealed partial record Finding
{
    public bool RecommendedCache { get => field && Category == Category.Cache && Eligibility == Eligibility.Selectable; init; }
    public bool IsDirectory { get; init; }
    public bool IsGame { get; init; }
    public IReadOnlyList<VerifiedPreviewInput> InputEvidence { get; init; } = [];
}
