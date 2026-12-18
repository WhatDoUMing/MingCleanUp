using System.Runtime.InteropServices;
using System.Text.Json;
using MingCleanUp.Core;

namespace MingCleanUp.Services;

public sealed class LocalStore : IDisposable
{
    const int Row = 100, Done = 101;
    readonly object gate = new();
    nint db;

    public string DirectoryPath { get; }

    public LocalStore(string folder) : this(folder, false) { }

    internal static LocalStore? OpenReadOnly(string folder)
    {
        try { _ = File.GetAttributes(Path.Combine(DiskGuard.Normalize(folder), "MingCleanUp.sqlite3")); }
        catch (Exception e) when (e is FileNotFoundException or DirectoryNotFoundException) { return null; }
        return new LocalStore(folder, true);
    }

    LocalStore(string folder, bool readOnly)
    {
        DirectoryPath = DiskGuard.Normalize(folder);
        if (!readOnly) Directory.CreateDirectory(DirectoryPath);
        using var pin = DiskGuard.PinDirectory(DirectoryPath);
        string file = Path.Combine(DirectoryPath, "MingCleanUp.sqlite3");
        if (File.Exists(file))
        {
            var stamp = DiskGuard.Inspect(file);
            if (stamp.Links != 1 || stamp.HasStreams) throw new IOException("记录库需要独立的普通文件");
        }
        try
        {
            Check(Native.sqlite3_open_v2(file, out db, (readOnly ? 1 : 2 | 4) | 0x10000, 0));
            Check(Native.sqlite3_busy_timeout(db, 4000));
            Exec("PRAGMA trusted_schema=OFF");
            if (readOnly) return;
            Exec("PRAGMA synchronous=FULL");
            Exec("PRAGMA temp_store=MEMORY");
            Exec("CREATE TABLE IF NOT EXISTS local_data(scope TEXT NOT NULL, name TEXT NOT NULL, data TEXT NOT NULL, PRIMARY KEY(scope,name))");
        }
        catch
        {
            Dispose();
            throw;
        }
    }

    public T? Read<T>(string scope, string key) =>
        Exec("SELECT data FROM local_data WHERE scope=? AND name=?", scope, key)
        .Select(s => JsonSerializer.Deserialize<T>(s)).FirstOrDefault();

    public IReadOnlyList<T> List<T>(string scope) where T : class =>
        Exec("SELECT data FROM local_data WHERE scope=? ORDER BY rowid DESC", scope)
        .Select(s => JsonSerializer.Deserialize<T>(s) ?? throw new InvalidDataException("记录为空")).ToList();

    public void Save<T>(string scope, string key, T value) =>
        Exec("INSERT OR REPLACE INTO local_data(scope,name,data) VALUES(?,?,?)",
            scope, key, JsonSerializer.Serialize(value));

    public void Remove(string scope, string key) =>
        Exec("DELETE FROM local_data WHERE scope=? AND name=?", scope, key);

    public void Atomic(Action write)
    {
        lock (gate)
        {
            Exec("BEGIN IMMEDIATE");
            try
            {
                write();
                Exec("COMMIT");
            }
            catch
            {
                Exec("ROLLBACK");
                throw;
            }
        }
    }

    public Dictionary<string, long> Record(ScanReport report, string policy)
    {
        string name = report.Root.ToUpperInvariant();
        policy += "|coverage=" + report.CoverageId;
        var previous = Read<HistoryRow>("disk", name);
        var totals = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
        foreach (var folder in report.Folders) totals[folder.Path.ToUpperInvariant()] = folder.Bytes;
        var deltas = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
        if (previous != null && previous.Policy == policy && previous.Skipped == report.Skipped)
        {
            foreach ((var path, var size) in totals)
                if (previous.Totals.TryGetValue(path, out var prior)) deltas[path] = size - prior;
                else if (report.FolderTotalsOmitted == 0 && !previous.Truncated) deltas[path] = size;
        }
        Save("disk", name, new HistoryRow(DateTime.UtcNow, policy, report.Skipped, totals, report.FolderTotalsOmitted != 0));
        return deltas;
    }

    sealed record HistoryRow(DateTime Time, string Policy, long Skipped, Dictionary<string, long> Totals, bool Truncated);

    List<string> Exec(string sql, params string[] values)
    {
        lock (gate)
        {
            ObjectDisposedException.ThrowIf(db == 0, this);
            var result = new List<string>();
            Check(Native.sqlite3_prepare_v2(db, sql, -1, out nint statement, 0));
            try
            {
                for (int i = 0; i < values.Length; i++)
                    Check(Native.sqlite3_bind_text(statement, i + 1, values[i], -1, -1));
                int status;
                while ((status = Native.sqlite3_step(statement)) == Row)
                    result.Add(Marshal.PtrToStringUTF8(Native.sqlite3_column_text(statement, 0)) ?? "");
                if (status != Done) Check(status);
            }
            finally { Native.sqlite3_finalize(statement); }
            return result;
        }
    }

    void Check(int status)
    {
        if (status == 0) return;
        string? msg = db == 0 ? "" : Marshal.PtrToStringUTF8(Native.sqlite3_errmsg(db));
        throw new IOException($"本机记录库不可用 ({status}) {msg}");
    }

    public void Dispose()
    {
        lock (gate)
        {
            if (db != 0) Native.sqlite3_close_v2(db);
            db = 0;
        }
    }

    internal static class Native
    {
        const string Dll = "winsqlite3.dll";
        [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
        internal static extern int sqlite3_reset(nint stmt);
        [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
        internal static extern int sqlite3_bind_int64(nint stmt, int index, long value);
        [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
        internal static extern long sqlite3_column_int64(nint stmt, int index);
        [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
        internal static extern void sqlite3_interrupt(nint db);
        [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
        internal static extern int sqlite3_open_v2([MarshalAs(UnmanagedType.LPUTF8Str)] string name, out nint db, int flags, nint vfs);
        [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
        internal static extern int sqlite3_close_v2(nint db);
        [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
        internal static extern int sqlite3_busy_timeout(nint db, int ms);
        [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
        internal static extern int sqlite3_prepare_v2(nint db, [MarshalAs(UnmanagedType.LPUTF8Str)] string sql, int size, out nint stmt, nint tail);
        [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
        internal static extern int sqlite3_bind_text(nint stmt, int i, [MarshalAs(UnmanagedType.LPUTF8Str)] string val, int size, nint release);
        [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
        internal static extern int sqlite3_step(nint stmt);
        [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
        internal static extern nint sqlite3_column_text(nint stmt, int i);
        [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
        internal static extern int sqlite3_finalize(nint stmt);
        [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
        internal static extern nint sqlite3_errmsg(nint db);
    }
}
