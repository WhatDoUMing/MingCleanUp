namespace MingCleanUp.Review;

public sealed record ReviewRow(
    string Id,
    string Path,
    long Size,
    string Reason,
    string KeepPath = "",
    bool Hidden = false,
    bool Personal = false);
