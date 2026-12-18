using Microsoft.Win32.SafeHandles;
using System.Buffers;
using System.Buffers.Binary;
using System.Runtime.InteropServices;

namespace MingCleanUp.Core;

internal readonly record struct DirectoryEntry(string Name, FileAttributes Attributes, Guid Id = default,
    long Size = 0, long LastWrite = 0)
{
    internal bool IsDirectory => (Attributes & FileAttributes.Directory) != 0;

    // The directory record has no link count or stream list. These provisional stamps
    // are solely for ranking. ScanEngine reopens every actionable result before exposure.
    internal FileStamp Metadata(string path, ulong volume)
    {
        if (Id == Guid.Empty || Size < 0 || LastWrite is < 0 or > 2650467743999999999)
            return DiskGuard.Identify(path);
        Span<byte> key = stackalloc byte[24];
        BinaryPrimitives.WriteUInt64LittleEndian(key, volume);
        Id.TryWriteBytes(key[8..]);
        return new FileStamp(Convert.ToHexString(key), Size, DateTime.FromFileTimeUtc(LastWrite), 1, false);
    }
}

public static partial class DiskGuard
{
    internal static SafeFileHandle OpenList(string fullPath)
    {
        var h = Open(fullPath, AttributesOnly | 1, 3, true);
        try { Verify(h, true); return h; }
        catch { h.Dispose(); throw; }
    }

    internal static unsafe ulong VolumeId(SafeFileHandle directory)
    {
        byte* data = stackalloc byte[24];
        if (!GetFileInformationByHandleEx(directory, 18, data, 24)) throw Error("无法读取卷标识");
        return BinaryPrimitives.ReadUInt64LittleEndian(new ReadOnlySpan<byte>(data, 8));
    }

    private static unsafe int Fetch(SafeFileHandle directory, bool start, byte[] buffer)
    {
        fixed (byte* target = buffer)
        {
            if (GetFileInformationByHandleEx(directory, start ? 20 : 19, target, (uint)buffer.Length))
                return 0;
            return Marshal.GetLastPInvokeError();
        }
    }

    // FILE_ID_EXTD_DIR_INFO, variable length UTF-16 name and 8-byte aligned records.
    private static DirectoryEntry ParseEntry(ReadOnlySpan<byte> record, out int advance)
    {
        if (record.Length < 90) throw new IOException("目录记录不完整");
        advance = BinaryPrimitives.ReadInt32LittleEndian(record);
        var count = BinaryPrimitives.ReadInt32LittleEndian(record[60..]);
        if (count < 2 || count % 2 != 0 || count > record.Length - 88 ||
            (advance != 0 && (advance % 8 != 0 || advance < 88 + count || advance > record.Length - 90)))
            throw new IOException("无法验证目录记录边界");
        var name = MemoryMarshal.Cast<byte, char>(record.Slice(88, count));
        if (name.ContainsAny('\0', '\\', '/') || name.Contains(':')) throw new IOException("异常的子路径");
        return new DirectoryEntry(name.ToString(),
            (FileAttributes)BinaryPrimitives.ReadUInt32LittleEndian(record[56..]), new Guid(record.Slice(72, 16)),
            BinaryPrimitives.ReadInt64LittleEndian(record[40..]), BinaryPrimitives.ReadInt64LittleEndian(record[24..]));
    }

    internal static IEnumerable<DirectoryEntry> ReadDirectory(SafeFileHandle handle,
        Func<IEnumerable<DirectoryEntry>> fallback)
    {
        var buffer = ArrayPool<byte>.Shared.Rent(32768);
        try
        {
            bool first = true;
            while (true)
            {
                int error = Fetch(handle, first, buffer);
                if (error == 18 || first && error == 2) yield break;
                if (first && error is 1 or 50 or 87 or 120 or 124)
                {
                    foreach (var item in fallback()) yield return item;
                    yield break;
                }
                if (error != 0) throw new IOException("无法读取完整目录", new System.ComponentModel.Win32Exception(error));
                first = false;
                int offset = 0;
                while (true)
                {
                    var item = ParseEntry(buffer.AsSpan(offset), out int next);
                    if (item.Name is not ("." or "..")) yield return item;
                    if (next == 0) break;
                    offset += next;
                }
            }
        }
        finally { ArrayPool<byte>.Shared.Return(buffer); }
    }
}
