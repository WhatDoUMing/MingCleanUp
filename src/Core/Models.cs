namespace MingCleanUp.Core;

public enum Category { Iteration, Personal, Duplicate, Cache, Residue, Large, Software, Other }
public enum Eligibility { Locked, Manual, Selectable, Batch }

public sealed record ScanOptions(string Root, int IdleDays = 180, bool Deep = false,
    long LargeBytes = 268435456, IReadOnlyList<string>? Exclusions = null);
public sealed record ScanProgress(long Files, long Bytes, string Current, string Phase);
public sealed record FolderTotal(string Path, long Bytes, long Files);
public sealed record FileStamp(string FileId, long Size, DateTime ModifiedUtc, uint Links, bool HasStreams, uint ProtectedAttributes = 0);

public sealed partial class ScanReport
{
    public string Root { get; set; } = "";
    public List<Finding> Items { get; set; } = [];
    public List<FolderTotal> Folders { get; set; } = [];
    public List<string> Warnings { get; set; } = [];
    public long Files { get; set; }
    public long Bytes { get; set; }
    public long Skipped { get; set; }
    public long FoldersScanned { get; set; }
}

public sealed partial record Finding
{
    public string Path { get; init; } = "";
    public string Group { get; init; } = "";
    public string Reason { get; init; } = "";
    public string Label { get; init; } = "";
    public string Digest { get; init; } = "";
    public string FileId { get; init; } = "";
    public string Project { get; init; } = "";
    public string Evidence { get; init; } = "";
    public List<string> Inputs { get; init; } = [];
    public DateTime ModifiedUtc { get; init; }
    public long Size { get; init; }
    public Category Category { get; init; }
    public Eligibility Eligibility { get; init; }
    public bool IsPersonal { get; init; }
    public bool IsPreview { get; init; }
    public bool NeedsKeeper { get; init; }
}
