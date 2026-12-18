using Microsoft.Win32.SafeHandles;
using MingCleanUp.Core;
using System.Buffers.Binary;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;

namespace MingCleanUp.Services;

internal sealed class VaultFiles(string? privateRoot = null)
{
    private static readonly SecurityIdentifier Owner = WindowsIdentity.GetCurrent().User
        ?? throw new IOException("需要本机用户身份");
    private static readonly SecurityIdentifier SystemAccount = new(WellKnownSidType.LocalSystemSid, null);

    internal string Root(string path)
    {
        var drive = DiskGuard.Normalize(path)[..3];
        return privateRoot ?? Path.Combine(drive, ".MingCleanUp.Vault", Owner.Value);
    }

    internal string Target(Receipt item)
    {
        if (!Guid.TryParseExact(item.Id, "N", out _)) throw new IOException("隔离记录标识无效");
        return Path.Combine(Root(item.Source.Path), item.Id + ".mcq");
    }

    internal string Ensure(string source)
    {
        string root = Root(source);
        string parent = Path.GetDirectoryName(root)!;
        string volume = DiskGuard.Normalize(source)[..3];
        if (!Protection.Under(root, volume) || !new DriveInfo(volume).DriveFormat.Equals("NTFS", StringComparison.OrdinalIgnoreCase))
            throw new IOException("隔离需要同卷的本地 NTFS 目录");
        using var grand = DiskGuard.PinDirectory(Path.GetDirectoryName(parent) ?? volume);
        Directory.CreateDirectory(parent);
        using var pin = DiskGuard.PinDirectory(parent);
        if (!Directory.Exists(root))
        {
            var permissions = new DirectorySecurity();
            permissions.SetAccessRuleProtection(true, false);
            foreach (var sid in new[] { Owner, SystemAccount })
                permissions.AddAccessRule(new FileSystemAccessRule(sid, FileSystemRights.FullControl,
                    InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit,
                    PropagationFlags.None, AccessControlType.Allow));
            new DirectoryInfo(root).Create(permissions);
        }
        using var handle = DiskGuard.PinDirectory(root);
        var acl = new DirectoryInfo(root).GetAccessControl();
        if (!acl.AreAccessRulesProtected || acl.GetAccessRules(true, true, typeof(SecurityIdentifier))
            .OfType<FileSystemAccessRule>().Any(rule => rule.AccessControlType == AccessControlType.Allow &&
                !rule.IdentityReference.Equals(Owner) && !rule.IdentityReference.Equals(SystemAccount)))
            throw new IOException("隔离目录权限不符合要求，操作已停止");
        return DiskGuard.DirectoryId(root);
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool SetFileInformationByHandle(SafeFileHandle handle, int kind,
        [In] byte[] buffer, uint size);

    [DllImport("kernel32.dll", EntryPoint = "GetFileAttributesW", ExactSpelling = true,
        CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern uint Attributes(string name);

    internal static bool Missing(string path)
    {
        if (Attributes(@"\\?\" + DiskGuard.Normalize(path)) != uint.MaxValue) return false;
        if (Marshal.GetLastPInvokeError() is 2 or 3) return true;
        throw DiskGuard.Error("无法确认路径状态");
    }

    internal static void Delete(FileStream file)
    {
        if (!SetFileInformationByHandle(file.SafeFileHandle, 4, [1, 0, 0, 0], 4))
            throw DiskGuard.Error("无法完成永久删除，文件可能已被占用");
    }

    internal static void Rename(FileStream file, string destination)
    {
        var name = Encoding.Unicode.GetBytes(@"\\?\" + DiskGuard.Normalize(destination));
        int sizeOffset = 2 * IntPtr.Size;
        var data = new byte[sizeOffset + 4 + name.Length + 2];
        // FILE_RENAME_INFO: ReplaceIfExists = false, RootDirectory = NULL.
        BinaryPrimitives.WriteInt32LittleEndian(data.AsSpan(sizeOffset), name.Length);
        name.CopyTo(data.AsSpan(sizeOffset + 4));
        if (!SetFileInformationByHandle(file.SafeFileHandle, 3, data, (uint)data.Length))
            throw DiskGuard.Error("不能移动到目标位置，原址可能已被占用");
        DiskGuard.CheckLocation(file.SafeFileHandle, destination);
    }
}
