using System.Runtime.InteropServices;
using System.Text;

namespace MingCleanUp.Services;

internal static class CodexLocator
{
    // Explorer launches do not inherit the desktop app's private PATH.
    const string Family = "OpenAI.Codex_2p2nqsd0c76g0";
    const int InsufficientBuffer = 122;

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    static extern int GetPackagesByPackageFamily(string family, ref uint count, IntPtr names, ref uint length, IntPtr buffer);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    static extern int GetPackagePathByFullName(string fullName, ref uint length, StringBuilder? path);

    internal static unsafe string? DesktopCli()
    {
        uint count = 0, length = 0;
        if (GetPackagesByPackageFamily(Family, ref count, 0, ref length, 0) != InsufficientBuffer ||
            count is 0 or > 128 || length is 0 or > 65536) return null;
        var pointers = new IntPtr[count];
        var buffer = new char[length];
        fixed (IntPtr* names = pointers)
        fixed (char* data = buffer)
        {
            if (GetPackagesByPackageFamily(Family, ref count, (IntPtr)names, ref length, (IntPtr)data) != 0) return null;
            for (int i = 0; i < count; i++)
            {
                var name = Marshal.PtrToStringUni(names[i]);
                uint size = 0;
                if (name == null || GetPackagePathByFullName(name, ref size, null) != InsufficientBuffer ||
                    size is 0 or > 32768) continue;
                var path = new StringBuilder((int)size);
                if (GetPackagePathByFullName(name, ref size, path) != 0) continue;
                var cli = Path.Combine(path.ToString(), "app", "resources", "codex.exe");
                if (File.Exists(cli)) return cli;
            }
        }
        return null;
    }

    internal static string? Locate()
    {
        if (!OperatingSystem.IsWindows()) return null;
        try
        {
            if (DesktopCli() is { } desktop) return desktop;
        }
        catch (EntryPointNotFoundException) { }

        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        var npm = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            "npm", "node_modules", "@openai", "codex");
        var arch = RuntimeInformation.OSArchitecture == Architecture.Arm64 ? "arm64" : "x64";
        var target = (arch == "arm64" ? "aarch64" : "x86_64") + "-pc-windows-msvc";
        string[] locations =
        [
            Path.Combine(home, ".local", "bin"),
            Path.Combine(local, "Programs", "Codex", "resources"),
            Path.Combine(npm, "node_modules", "@openai", "codex-win32-" + arch, "vendor", target, "codex"),
            Path.Combine(npm, "vendor", target, "codex"),
            .. (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator)
        ];
        foreach (var entry in locations)
        {
            var dir = entry.Trim().Trim('"');
            if (dir.Length < 3 || !char.IsAsciiLetter(dir[0]) || dir[1] != ':' || !Path.IsPathFullyQualified(dir)) continue;
            var cli = Path.Combine(dir, "codex.exe");
            if (File.Exists(cli)) return cli;
        }
        return null;
    }
}
