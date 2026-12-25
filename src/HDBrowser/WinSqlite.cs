#if !STORE
using System.IO;
using System.Runtime.InteropServices;
using System.Text;

namespace HDBrowser;

/// <summary>
/// Đọc/ghi SQLite bằng winsqlite3.dll có sẵn trong Windows 10/11 (không phải mang thêm thư viện).
/// Chỉ dùng để đọc tệp mật khẩu của Chrome/Cốc Cốc khi nhập dữ liệu (và tự kiểm tra tạo tệp mẫu).
/// </summary>
sealed class WinSqlite : IDisposable
{
    const string Dll = "winsqlite3.dll";
    const int SQLITE_OK = 0, SQLITE_ROW = 100, SQLITE_DONE = 101;
    const int OPEN_READONLY = 0x1, OPEN_READWRITE = 0x2, OPEN_CREATE = 0x4;

    [DllImport(Dll, CallingConvention = CallingConvention.StdCall)] static extern int sqlite3_open_v2(byte[] filename, out IntPtr db, int flags, IntPtr vfs);
    [DllImport(Dll, CallingConvention = CallingConvention.StdCall)] static extern int sqlite3_close_v2(IntPtr db);
    [DllImport(Dll, CallingConvention = CallingConvention.StdCall)] static extern int sqlite3_prepare_v2(IntPtr db, byte[] sql, int nBytes, out IntPtr stmt, IntPtr tail);
    [DllImport(Dll, CallingConvention = CallingConvention.StdCall)] static extern int sqlite3_step(IntPtr stmt);
    [DllImport(Dll, CallingConvention = CallingConvention.StdCall)] static extern int sqlite3_finalize(IntPtr stmt);
    [DllImport(Dll, CallingConvention = CallingConvention.StdCall)] static extern IntPtr sqlite3_column_blob(IntPtr stmt, int col);
    [DllImport(Dll, CallingConvention = CallingConvention.StdCall)] static extern int sqlite3_column_bytes(IntPtr stmt, int col);
    [DllImport(Dll, CallingConvention = CallingConvention.StdCall)] static extern IntPtr sqlite3_column_text(IntPtr stmt, int col);
    [DllImport(Dll, CallingConvention = CallingConvention.StdCall)] static extern int sqlite3_column_count(IntPtr stmt);
    [DllImport(Dll, CallingConvention = CallingConvention.StdCall)] static extern int sqlite3_bind_blob(IntPtr stmt, int idx, byte[] data, int n, IntPtr destructor);
    [DllImport(Dll, CallingConvention = CallingConvention.StdCall)] static extern int sqlite3_bind_text(IntPtr stmt, int idx, byte[] data, int n, IntPtr destructor);
    [DllImport(Dll, CallingConvention = CallingConvention.StdCall)] static extern IntPtr sqlite3_errmsg(IntPtr db);

    static readonly IntPtr Transient = new(-1);
    IntPtr _db;

    WinSqlite(IntPtr db) => _db = db;

    static byte[] Z(string s) => Encoding.UTF8.GetBytes(s + "\0");

    public static WinSqlite Open(string path, bool write = false)
    {
        var rc = sqlite3_open_v2(Z(path), out var db, write ? OPEN_READWRITE | OPEN_CREATE : OPEN_READONLY, IntPtr.Zero);
        if (rc != SQLITE_OK)
        {
            if (db != IntPtr.Zero) sqlite3_close_v2(db);
            throw new IOException($"Không mở được cơ sở dữ liệu ({rc}).");
        }
        return new WinSqlite(db);
    }

    string Err() => Marshal.PtrToStringUTF8(sqlite3_errmsg(_db)) ?? "";

    /// <summary>Chạy câu lệnh; tham số là string hoặc byte[]. Trả về các dòng (mỗi ô: string hoặc byte[]).</summary>
    public List<object?[]> Query(string sql, params object?[] args)
    {
        var rows = new List<object?[]>();
        if (sqlite3_prepare_v2(_db, Z(sql), -1, out var st, IntPtr.Zero) != SQLITE_OK)
            throw new IOException("SQLite: " + Err());
        try
        {
            for (var i = 0; i < args.Length; i++)
            {
                var rc = args[i] switch
                {
                    byte[] b => sqlite3_bind_blob(st, i + 1, b, b.Length, Transient),
                    string t => sqlite3_bind_text(st, i + 1, Encoding.UTF8.GetBytes(t), Encoding.UTF8.GetByteCount(t), Transient),
                    _ => SQLITE_OK,
                };
                if (rc != SQLITE_OK) throw new IOException("SQLite bind: " + Err());
            }
            while (true)
            {
                var rc = sqlite3_step(st);
                if (rc == SQLITE_DONE) break;
                if (rc != SQLITE_ROW) throw new IOException("SQLite: " + Err());
                var n = sqlite3_column_count(st);
                var row = new object?[n];
                for (var c = 0; c < n; c++)
                {
                    var len = sqlite3_column_bytes(st, c);
                    var p = sqlite3_column_blob(st, c);
                    if (p == IntPtr.Zero) { row[c] = null; continue; }
                    var bytes = new byte[len];
                    Marshal.Copy(p, bytes, 0, len);
                    row[c] = bytes;
                }
                rows.Add(row);
            }
        }
        finally
        {
            sqlite3_finalize(st);
        }
        return rows;
    }

    public static string Text(object? cell) => cell is byte[] b ? Encoding.UTF8.GetString(b) : "";

    public void Dispose()
    {
        if (_db != IntPtr.Zero)
        {
            sqlite3_close_v2(_db);
            _db = IntPtr.Zero;
        }
    }
}
#endif
