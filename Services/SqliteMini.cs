using System.IO;
using System.Runtime.InteropServices;
using System.Text;

namespace Astra.Services;

/// <summary>
/// Минимальная обёртка над системной winsqlite3.dll (Windows 10+).
/// Нужна только для чтения копий баз Chromium/Firefox при импорте.
/// </summary>
public sealed class SqliteDb : IDisposable
{
    private const int SQLITE_OK = 0;
    private const int SQLITE_ROW = 100;
    private const int SQLITE_DONE = 101;
    private const int SQLITE_OPEN_READONLY = 0x00000001;
    private const int SQLITE_OPEN_READWRITE = 0x00000002;
    private static readonly IntPtr SQLITE_TRANSIENT = new(-1);

    [DllImport("winsqlite3.dll", CallingConvention = CallingConvention.Cdecl)]
    private static extern int sqlite3_open_v2(byte[] filename, out IntPtr db, int flags, IntPtr vfs);

    [DllImport("winsqlite3.dll", CallingConvention = CallingConvention.Cdecl)]
    private static extern int sqlite3_close(IntPtr db);

    [DllImport("winsqlite3.dll", CallingConvention = CallingConvention.Cdecl)]
    private static extern int sqlite3_prepare_v2(IntPtr db, byte[] sql, int nByte, out IntPtr stmt, IntPtr tail);

    [DllImport("winsqlite3.dll", CallingConvention = CallingConvention.Cdecl)]
    private static extern int sqlite3_step(IntPtr stmt);

    [DllImport("winsqlite3.dll", CallingConvention = CallingConvention.Cdecl)]
    private static extern int sqlite3_finalize(IntPtr stmt);

    [DllImport("winsqlite3.dll", CallingConvention = CallingConvention.Cdecl)]
    private static extern int sqlite3_column_count(IntPtr stmt);

    [DllImport("winsqlite3.dll", CallingConvention = CallingConvention.Cdecl)]
    private static extern int sqlite3_column_type(IntPtr stmt, int col);

    [DllImport("winsqlite3.dll", CallingConvention = CallingConvention.Cdecl)]
    private static extern long sqlite3_column_int64(IntPtr stmt, int col);

    [DllImport("winsqlite3.dll", CallingConvention = CallingConvention.Cdecl)]
    private static extern double sqlite3_column_double(IntPtr stmt, int col);

    [DllImport("winsqlite3.dll", CallingConvention = CallingConvention.Cdecl)]
    private static extern IntPtr sqlite3_column_text(IntPtr stmt, int col);

    [DllImport("winsqlite3.dll", CallingConvention = CallingConvention.Cdecl)]
    private static extern IntPtr sqlite3_column_blob(IntPtr stmt, int col);

    [DllImport("winsqlite3.dll", CallingConvention = CallingConvention.Cdecl)]
    private static extern int sqlite3_column_bytes(IntPtr stmt, int col);

    [DllImport("winsqlite3.dll", CallingConvention = CallingConvention.Cdecl)]
    private static extern int sqlite3_bind_text(IntPtr stmt, int index, byte[] value, int n, IntPtr destructor);

    [DllImport("winsqlite3.dll", CallingConvention = CallingConvention.Cdecl)]
    private static extern int sqlite3_bind_int64(IntPtr stmt, int index, long value);

    [DllImport("winsqlite3.dll", CallingConvention = CallingConvention.Cdecl)]
    private static extern int sqlite3_bind_blob(IntPtr stmt, int index, byte[] value, int n, IntPtr destructor);

    [DllImport("winsqlite3.dll", CallingConvention = CallingConvention.Cdecl)]
    private static extern int sqlite3_bind_null(IntPtr stmt, int index);

    [DllImport("winsqlite3.dll", CallingConvention = CallingConvention.Cdecl)]
    private static extern IntPtr sqlite3_errmsg(IntPtr db);

    private IntPtr _db;
    private bool _disposed;

    private SqliteDb(IntPtr db) { _db = db; }

    public static SqliteDb Open(string path, bool readOnly = true)
    {
        var bytes = Encoding.UTF8.GetBytes(path + "\0");
        int rc = sqlite3_open_v2(bytes, out var db, readOnly ? SQLITE_OPEN_READONLY : SQLITE_OPEN_READWRITE, IntPtr.Zero);
        if (rc != SQLITE_OK || db == IntPtr.Zero)
        {
            if (db != IntPtr.Zero) try { sqlite3_close(db); } catch { }
            throw new InvalidOperationException("Не удалось открыть базу данных (код " + rc + ")");
        }
        return new SqliteDb(db);
    }

    public List<object?[]> Query(string sql, params object?[] args)
    {
        var rows = new List<object?[]>();
        if (_disposed || _db == IntPtr.Zero) return rows;
        byte[] sqlBytes = Encoding.UTF8.GetBytes(sql + "\0");
        IntPtr stmt = IntPtr.Zero;
        int rc = sqlite3_prepare_v2(_db, sqlBytes, sqlBytes.Length, out stmt, IntPtr.Zero);
        if (rc != SQLITE_OK || stmt == IntPtr.Zero)
            throw new InvalidOperationException("Ошибка запроса: " + ErrMsg());
        try
        {
            for (int i = 0; i < args.Length; i++)
            {
                int idx = i + 1;
                object? a = args[i];
                switch (a)
                {
                    case null:
                        sqlite3_bind_null(stmt, idx);
                        break;
                    case byte[] b:
                        sqlite3_bind_blob(stmt, idx, b, b.Length, SQLITE_TRANSIENT);
                        break;
                    case int n:
                        sqlite3_bind_int64(stmt, idx, n);
                        break;
                    case long l:
                        sqlite3_bind_int64(stmt, idx, l);
                        break;
                    case bool bo:
                        sqlite3_bind_int64(stmt, idx, bo ? 1 : 0);
                        break;
                    default:
                        var tb = Encoding.UTF8.GetBytes(Convert.ToString(a) ?? "");
                        sqlite3_bind_text(stmt, idx, tb, tb.Length, SQLITE_TRANSIENT);
                        break;
                }
            }

            int cols = sqlite3_column_count(stmt);
            int guard = 0;
            while (guard++ < 200000)
            {
                rc = sqlite3_step(stmt);
                if (rc == SQLITE_ROW)
                {
                    var row = new object?[cols];
                    for (int c = 0; c < cols; c++)
                    {
                        int t = sqlite3_column_type(stmt, c);
                        if (t == 5) row[c] = null;
                        else if (t == 1) row[c] = sqlite3_column_int64(stmt, c);
                        else if (t == 2) row[c] = sqlite3_column_double(stmt, c);
                        else if (t == 3) row[c] = ReadText(stmt, c);
                        else if (t == 4) row[c] = ReadBlob(stmt, c);
                        else row[c] = ReadText(stmt, c);
                    }
                    rows.Add(row);
                }
                else break;
            }
        }
        finally
        {
            sqlite3_finalize(stmt);
        }
        return rows;
    }

    public object? Scalar(string sql, params object?[] args)
    {
        var rows = Query(sql, args);
        return rows.Count > 0 && rows[0].Length > 0 ? rows[0][0] : null;
    }

    private static string ReadText(IntPtr stmt, int col)
    {
        IntPtr p = sqlite3_column_text(stmt, col);
        int n = sqlite3_column_bytes(stmt, col);
        if (p == IntPtr.Zero || n <= 0) return "";
        var buf = new byte[n];
        Marshal.Copy(p, buf, 0, n);
        return Encoding.UTF8.GetString(buf);
    }

    private static byte[] ReadBlob(IntPtr stmt, int col)
    {
        IntPtr p = sqlite3_column_blob(stmt, col);
        int n = sqlite3_column_bytes(stmt, col);
        if (p == IntPtr.Zero || n <= 0) return Array.Empty<byte>();
        var buf = new byte[n];
        Marshal.Copy(p, buf, 0, n);
        return buf;
    }

    private string ErrMsg()
    {
        try { return Marshal.PtrToStringAnsi(sqlite3_errmsg(_db)) ?? "unknown"; } catch { return "unknown"; }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        if (_db != IntPtr.Zero)
        {
            try { sqlite3_close(_db); } catch { }
            _db = IntPtr.Zero;
        }
    }
}

/// <summary>Временная копия SQLite-базы (включая -wal и -shm), чтобы не мешать работающему браузеру и не блокировать оригинал.</summary>
public sealed class TempSqliteCopy : IDisposable
{
    private readonly string _dir;
    public string DbPath { get; }

    private TempSqliteCopy(string dir, string dbPath)
    {
        _dir = dir;
        DbPath = dbPath;
    }

    public static TempSqliteCopy Create(string sourcePath, string tempRoot)
    {
        if (!File.Exists(sourcePath)) throw new FileNotFoundException("База данных не найдена", sourcePath);
        Directory.CreateDirectory(tempRoot);
        string dir = Path.Combine(tempRoot, "imp-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        string dst = Path.Combine(dir, "db.sqlite");
        try
        {
            CopyShared(sourcePath, dst);
            foreach (var suffix in new[] { "-wal", "-shm", "-journal" })
            {
                var from = sourcePath + suffix;
                if (File.Exists(from))
                {
                    try { CopyShared(from, dst + suffix); } catch { }
                }
            }
            return new TempSqliteCopy(dir, dst);
        }
        catch
        {
            try { Directory.Delete(dir, true); } catch { }
            throw;
        }
    }

    /// <summary>Копирует файл, даже если браузер держит его открытым (FileShare.ReadWrite | Delete).</summary>
    private static void CopyShared(string from, string to)
    {
        using var src = new FileStream(from, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 81920, FileOptions.SequentialScan);
        using var dst = new FileStream(to, FileMode.Create, FileAccess.Write, FileShare.None, 81920, FileOptions.SequentialScan);
        src.CopyTo(dst);
    }

    public SqliteDb Open(bool readOnly = true) => SqliteDb.Open(DbPath, readOnly);

    public void Dispose()
    {
        try { if (Directory.Exists(_dir)) Directory.Delete(_dir, true); } catch { }
    }
}
