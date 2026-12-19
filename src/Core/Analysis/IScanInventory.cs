namespace MingCleanUp.Core;

public interface IScanInventory
{
    void Exclude();
    void Observe(string path, long size, DateTime modified, string project, Finding? local, bool alias, bool restricted,
        bool installed = false, string manualFileId = "");
    void Complete(ScanReport report, CancellationToken token);
}
