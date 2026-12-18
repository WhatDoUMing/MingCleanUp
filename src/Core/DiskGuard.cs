using Microsoft.Win32.SafeHandles;
using System.Buffers.Binary;
using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Text;

namespace MingCleanUp.Core;

public static partial class DiskGuard
{
    const uint AttributesOnly = 0x80, Read = 0x80000000, DeleteAccess = 0x10000;
    const uint NoFollow = 0x00200000, NoRecall = 0x00100000, DirectoryFlag = 0x02000000;
    const uint Unsupported = 0x400 | 0x1000 | 0x40000 | 0x400000;
    const uint AllSharing = 7, ProtectedFlags = 1 | 2 | 4 | 0x40 | 0x4000;

    [StructLayout(LayoutKind.Sequential)]
    struct NativeInfo
    {
        public uint Attributes;
        public uint CreatedLow, CreatedHigh, AccessLow, AccessHigh, WriteLow, WriteHigh;
        public uint Volume, SizeHigh, SizeLow, Links, IndexHigh, IndexLow;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true, ExactSpelling = true)]
    static extern SafeFileHandle CreateFileW(string name, uint access, uint share, nint security,
        uint creation, uint flags, nint template);

    [DllImport("kernel32.dll", SetLastError = true)]
    static extern bool GetFileInformationByHandle(SafeFileHandle handle, out NativeInfo info);

    [DllImport("kernel32.dll", SetLastError = true)]
    static extern unsafe bool GetFileInformationByHandleEx(SafeFileHandle handle, int type, void* data, uint size);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true, ExactSpelling = true)]
    static extern uint GetFinalPathNameByHandleW(SafeFileHandle handle, StringBuilder path, uint size, uint flags);

    internal static IOException Error(string action) => new(action,
        new Win32Exception(Marshal.GetLastPInvokeError()));

    public static string Normalize(string path)
    {
        if (!Path.IsPathFullyQualified(path) || path.Length < 3 || path[1] != ':' ||
            !char.IsAsciiLetter(path[0]) || path.AsSpan(2).Contains(':') || path.IndexOf('\0') != -1)
            throw new IOException("只支持本机盘符下的绝对路径");
        if (path.Split('\\', '/').Any(p => p is ".." or "."))
            throw new IOException("路径不能跨越上级目录");
        var full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
        if (full.Length > 3 && full.Split('\\').Skip(1).Any(p => p.EndsWith('.') || p.EndsWith(' ')))
            throw new IOException("此路径可能指向另一文件");
        return full;
    }

    static SafeFileHandle Open(string full, uint access, uint share, bool directory)
    {
        var h = CreateFileW(@"\\?\" + full, access, share, 0, 3,
            NoFollow | NoRecall | (directory ? DirectoryFlag : 0), 0);
        if (h.IsInvalid)
        {
            var exception = Error("无法锁定目标，可能已变动、占用或无权访问");
            h.Dispose();
            throw exception;
        }
        return h;
    }

    static NativeInfo Verify(SafeFileHandle h, bool directory)
    {
        if (!GetFileInformationByHandle(h, out var metadata)) throw Error("读取文件标识失败");
        if ((metadata.Attributes & Unsupported) != 0 ||
            ((metadata.Attributes & 0x10) != 0) != directory)
            throw new IOException("已跳过关联路径、离线项目或类型发生变化的文件");
        return metadata;
    }

    internal static void CheckLocation(SafeFileHandle h, string expected)
    {
        var buffer = new StringBuilder(Math.Max(expected.Length + 12, 300));
        uint n = GetFinalPathNameByHandleW(h, buffer, (uint)buffer.Capacity, 0);
        if (n == 0 || n >= buffer.Capacity ||
            !string.Equals(@"\\?\" + expected, buffer.ToString(), StringComparison.OrdinalIgnoreCase))
            throw new IOException("路径与实际文件位置不一致");
    }

    private sealed class Pins : IDisposable
    {
        readonly Stack<SafeFileHandle> handles = new();
        public void Add(string path)
        {
            var h = Open(path, AttributesOnly, 3, true);
            handles.Push(h);
            Verify(h, true);
        }
        public string Fingerprint(string expected)
        {
            CheckLocation(handles.Peek(), expected);
            using var digest = System.Security.Cryptography.IncrementalHash.CreateHash(System.Security.Cryptography.HashAlgorithmName.SHA256);
            foreach (var handle in handles)
                digest.AppendData(Convert.FromHexString(Identity(handle)));
            return Convert.ToHexString(digest.GetHashAndReset());
        }

        public void Dispose()
        {
            while (handles.TryPop(out var h)) h.Dispose();
        }
    }

    public static IDisposable PinDirectory(string path)
    {
        string full = Normalize(path);
        var pins = new Pins();
        try
        {
            pins.Add(full[..3]);
            for (int index = 3; index < full.Length;)
            {
                int end = full.IndexOf('\\', index);
                pins.Add(end < 0 ? full : full[..end]);
                if (end < 0) break;
                index = end + 1;
            }
            return pins;
        }
        catch { pins.Dispose(); throw; }
    }

    // Caller holds pins from the volume root through the parent.
    internal static IDisposable PinChildDirectory(string fullPath)
    {
        var h = Open(fullPath, AttributesOnly, 3, true);
        try { Verify(h, true); return h; }
        catch { h.Dispose(); throw; }
    }

    internal static string DirectoryId(string path)
    {
        using var pins = (Pins)PinDirectory(path);
        return pins.Fingerprint(Normalize(path));
    }

    static unsafe string Identity(SafeFileHandle h)
    {
        byte* buffer = stackalloc byte[24];
        if (!GetFileInformationByHandleEx(h, 18, buffer, 24)) throw Error("无法读取卷和文件标识");
        var data = new ReadOnlySpan<byte>(buffer, 24);
        if (data[8..].IndexOfAnyExcept((byte)0) < 0) throw new IOException("缺少可靠的文件标识");
        return Convert.ToHexString(data);
    }

    static unsafe bool HasStreams(SafeFileHandle h)
    {
        byte* ptr = stackalloc byte[1024];
        if (!GetFileInformationByHandleEx(h, 7, ptr, 1024))
        {
            if (Marshal.GetLastPInvokeError() is 234 or 122) return true;
            throw Error("无法核对附加数据流");
        }
        var record = new ReadOnlySpan<byte>(ptr, 1024);
        return BinaryPrimitives.ReadUInt32LittleEndian(record) != 0 ||
               BinaryPrimitives.ReadUInt32LittleEndian(record[4..]) != 14 ||
               !record.Slice(24, 14).SequenceEqual(MemoryMarshal.AsBytes("::$DATA".AsSpan()));
    }

    internal static FileStamp Stamp(SafeFileHandle h, bool streams = true)
    {
        var info = Verify(h, false);
        var time = DateTime.FromFileTimeUtc(((long)info.WriteHigh << 32) | info.WriteLow);
        return new(Identity(h), ((long)info.SizeHigh << 32) | info.SizeLow,
            time, info.Links, streams && HasStreams(h), info.Attributes & ProtectedFlags);
    }

    // Fast path for a child of a directory already pinned by the enumerator.
    public static FileStamp Identify(string path)
    {
        using var h = Open(path, AttributesOnly, AllSharing, false);
        return Stamp(h, false);
    }

    public static FileStamp Inspect(string path)
    {
        var full = Normalize(path);
        using var pins = PinDirectory(Path.GetDirectoryName(full) ?? throw new IOException("请选择文件"));
        using var h = Open(full, AttributesOnly, AllSharing, false);
        CheckLocation(h, full);
        return Stamp(h);
    }

    public static bool HasExtraStreams(string path) => Inspect(path).HasStreams;

    public static FileStream OpenRead(string path) => OpenLocked(path, false);

    internal static FileStream OpenLocked(string path, bool mutate)
    {
        var full = Normalize(path);
        using var pins = PinDirectory(Path.GetDirectoryName(full) ?? throw new IOException("不支持处理根目录"));
        var h = Open(full, Read | (mutate ? DeleteAccess : 0), 1, false);
        try
        {
            var meta = Verify(h, false);
            CheckLocation(h, full);
            if (mutate && (meta.Attributes & ProtectedFlags) != 0)
                throw new IOException("只读、隐藏或系统文件受保护");
            return new FileStream(h, FileAccess.Read, 65536, false);
        }
        catch { h.Dispose(); throw; }
    }
}
