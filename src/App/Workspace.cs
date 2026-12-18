using System.IO;
using System.Text.Json;
using MingCleanUp.Services;
using MingCleanUp.Core;

namespace MingCleanUp;

internal sealed class Workspace
{
    public string Root { get; set; } = Directory.Exists(@"D:\") ? @"D:\" : Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
    public int IdleDays { get; set; } = 180;
    public int LargeMiB { get; set; } = 256;
    public bool Deep { get; set; }
    public List<string> Protected { get; set; } = [];
    public List<PreviewManifest> Approved { get; set; } = [];
    public List<string> Published { get; set; } = [];

    public static Workspace Load(LocalStore store)
    {
        var result = store.Read<Workspace>("app", "options") ?? new Workspace();
        if (!Directory.Exists(result.Root)) result.Root = new Workspace().Root;
        return result;
    }

    public static string InstallRoot()
    {
        var folder = new DirectoryInfo(AppContext.BaseDirectory);
        for (var dir = folder; dir?.Parent != null; dir = dir.Parent)
            if (File.Exists(Path.Combine(dir.FullName, "src", "App", "MingCleanUp.csproj")))
                return dir.FullName;
        return folder.FullName;
    }

    public IEnumerable<string> Exclusions(LocalStore store) =>
        Protected.Concat([InstallRoot(), store.DirectoryPath,
            Path.Combine(Path.GetPathRoot(Root)!, ".MingCleanUp.Vault")]).Distinct(StringComparer.OrdinalIgnoreCase);

    public bool Locked(Finding file) => file.Eligibility == Eligibility.Locked ||
        Published.Contains(file.Path, StringComparer.OrdinalIgnoreCase) || Protection.IsBlocked(file.Path, Protected);

    public void Save(LocalStore store) => store.Save("app", "options", this);

    public PreviewManifest LoadManifest(string filename)
    {
        using var stream = DiskGuard.OpenRead(filename);
        if (stream.Length > 4 * 1024 * 1024) throw new InvalidDataException("生成清单超过 4 MiB，请拆分后导入");
        var manifest = JsonSerializer.Deserialize<PreviewManifest>(stream,
            new JsonSerializerOptions { PropertyNameCaseInsensitive = true, MaxDepth = 16 })
            ?? throw new InvalidDataException("生成清单为空");
        if (manifest.ProjectRoot == null || manifest.Previews is not { Count: > 0 })
            throw new InvalidDataException("缺少工程位置或预览记录");
        _ = new ScanEngine([manifest]);
        return manifest with { ProjectRoot = DiskGuard.Normalize(manifest.ProjectRoot) };
    }
}

internal enum ViewId { Home, Agent, Personal, Duplicates, Cache, Large, Vault, Protected, Settings }
