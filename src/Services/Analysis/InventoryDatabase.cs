using System.Runtime.InteropServices;
using static MingCleanUp.Services.LocalStore.Native;

namespace MingCleanUp.Services;

// An unnamed SQLite database is private to this connection. SQLite removes it on close.
internal sealed class InventoryDatabase : IDisposable
{
    nint db;
    readonly Dictionary<string, nint> statements = [];

    internal InventoryDatabase()
    {
        try
        {
            Check(sqlite3_open_v2("", out db, 2 | 4 | 0x10000, 0));
            Run("PRAGMA trusted_schema=OFF");
            Run("PRAGMA synchronous=OFF");
            Run("PRAGMA cache_size=-16384");
            Run("PRAGMA temp_store=FILE");
            Run("CREATE TABLE files(id INTEGER PRIMARY KEY,path TEXT NOT NULL,bytes INTEGER,mtime INTEGER," +
                "kind INTEGER,project INTEGER,series INTEGER,fmt TEXT,version INTEGER,alias INTEGER,preview INTEGER,manual_id TEXT)");
            Run("BEGIN");
        }
        catch { Dispose(); throw; }
    }

    static void Check(int code)
    {
        if (code == 9) throw new OperationCanceledException();
        if (code != 0) throw new IOException($"本地文件索引不可用（SQLite {code}）。请检查临时空间。");
    }

    public void Interrupt()
    {
        if (db != 0) sqlite3_interrupt(db);
    }

    nint Prepare(string sql)
    {
        ObjectDisposedException.ThrowIf(db == 0, this);
        if (!statements.TryGetValue(sql, out var stmt))
        {
            Check(sqlite3_prepare_v2(db, sql, -1, out stmt, 0));
            statements.Add(sql, stmt);
        }
        sqlite3_reset(stmt);
        return stmt;
    }

    static void Bind(nint stmt, int index, string text) => Check(sqlite3_bind_text(stmt, index, text, -1, -1));
    static void Bind(nint stmt, int index, long value) => Check(sqlite3_bind_int64(stmt, index, value));

    internal void Add(string path, long size, long modified, int kind, int project, int series, string format, int version, bool alias, bool preview, string manualId)
    {
        var stmt = Prepare("INSERT INTO files(path,bytes,mtime,kind,project,series,fmt,version,alias,preview,manual_id) VALUES(?,?,?,?,?,?,?,?,?,?,?)");
        Bind(stmt, 1, path);
        Bind(stmt, 2, size);
        Bind(stmt, 3, modified);
        Bind(stmt, 4, kind);
        Bind(stmt, 5, project);
        Bind(stmt, 6, series);
        Bind(stmt, 7, format);
        Bind(stmt, 8, version);
        Bind(stmt, 9, alias ? 1 : 0);
        Bind(stmt, 10, preview ? 1 : 0);
        Bind(stmt, 11, manualId);
        CheckStep(stmt);
    }

    static void CheckStep(nint stmt)
    {
        int status;
        while ((status = sqlite3_step(stmt)) == 100) { }
        if (status != 101) Check(status);
    }

    nint Query(string sql, object[] args)
    {
        var stmt = Prepare(sql);
        for (int i = 0; i < args.Length; i++)
        {
            if (args[i] is string text) Bind(stmt, i + 1, text);
            else Bind(stmt, i + 1, Convert.ToInt64(args[i]));
        }
        return stmt;
    }

    internal void Run(string sql, params object[] args) => CheckStep(Query(sql, args));

    internal readonly record struct Row(nint Statement)
    {
        internal long Num(int index) => sqlite3_column_int64(Statement, index);
        internal string Text(int index) => Marshal.PtrToStringUTF8(sqlite3_column_text(Statement, index)) ?? "";
    }

    internal List<T> Select<T>(string sql, Func<Row, T> read, params object[] args)
    {
        var stmt = Query(sql, args);
        var result = new List<T>();
        int status;
        while ((status = sqlite3_step(stmt)) == 100) result.Add(read(new(stmt)));
        if (status != 101) Check(status);
        return result;
    }

    public void Dispose()
    {
        if (db == 0) return;
        foreach (var statement in statements.Values) sqlite3_finalize(statement);
        statements.Clear();
        sqlite3_close_v2(db);
        db = 0;
    }
}
