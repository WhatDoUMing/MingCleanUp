namespace MingCleanUp.Services;

public enum Step { Moving, Stored, Restoring, Restored, Stopped, Unknown, Deleting, Deleted, Purging, Purged }

public sealed record Receipt(string Id, string Batch, string Root, string Group, FileProof Source,
    FileProof? Keeper, FileProof[] Inputs, string Label, bool Personal, DateTime Time, Step State,
    string VaultDirectoryId, string? Destination = null, string? Note = null)
{
    public bool Pending => State is Step.Moving or Step.Restoring or Step.Deleting or Step.Purging;
    public bool InVault => State == Step.Stored;
    public bool NeedsAttention => State == Step.Unknown || Pending;
    public IEnumerable<FileProof> Retained()
    {
        if (Keeper != null) yield return Keeper;
        foreach (var input in Inputs) yield return input;
    }
}

public sealed record Outcome(string Id, string Path, bool Success, string Message);
public sealed record BatchResult(IReadOnlyList<Outcome> Items, long? AvailableChange)
{
    public int Completed => Items.Count(x => x.Success);
}

public sealed record WorkProgress(string Path, int Count, int Total);
