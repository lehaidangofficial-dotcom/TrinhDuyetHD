using System.IO;
using System.Text.RegularExpressions;

namespace HDBrowser;

/// <summary>
/// Nhật ký lỗi nằm trên máy (thư mục dữ liệu của app, tệp loi.log), không gửi đi đâu.
/// Chỉ ghi loại lỗi và chỗ trong mã; xoá mọi địa chỉ web, email, chuỗi số dài trước khi ghi.
/// </summary>
public static class CrashLog
{
    static readonly object Gate = new();
    static readonly Regex Secrets = new(@"(https?|wss?|file)://\S+|[\w.+-]+@[\w-]+\.[\w.]+|\b\d{6,}\b|[A-Za-z0-9_\-]{32,}", RegexOptions.Compiled);

    public static string FilePath => Path.Combine(AppSettings.DataDir, "loi.log");

    /// <summary>Số lỗi đã ghi từ lúc mở app (tự kiểm đọc).</summary>
    public static int Count { get; private set; }

    /// <summary>Số lần giữ cửa sổ chính lại (lệnh đóng không do người dùng).</summary>
    public static int Kept { get; private set; }

    /// <summary>Số lỗi thật (không tính lần giữ cửa sổ chính).</summary>
    public static int CountOther => Count - Kept;

    /// <summary>Chỉ dùng khi tự kiểm: in thêm mỗi dòng ra báo cáo.</summary>
    public static Action<string>? Echo { get; set; }

    public static string Clean(string? text) => Secrets.Replace(text ?? "", "[…]");

    /// <summary>Ghi một dòng thông tin (không tính là lỗi), ví dụ lý do đóng cửa sổ.</summary>
    public static void Info(string where, string note) => Write(where, null, note, countAsError: false);

    public static void Write(string where, Exception? ex, string? note = null) => Write(where, ex, note, countAsError: true);

    static void Write(string where, Exception? ex, string? note, bool countAsError)
    {
        try
        {
            var line = $"{DateTime.Now:yyyy-MM-dd HH:mm:ss} | bản {App.VersionText} | {where} | {Clean(note)} | " +
                       (ex == null ? "" : Clean(ex.GetType().FullName + ": " + ex.Message + Environment.NewLine + ex.StackTrace));
            Echo?.Invoke(line);
            lock (Gate)
            {
                if (countAsError)
                {
                    Count++;
                    if (where == "giữ cửa sổ chính")
                        Kept++;
                }
                Directory.CreateDirectory(AppSettings.DataDir);
                var f = FilePath;
                // Giữ tệp nhỏ: quá 512 KB thì chỉ giữ nửa sau.
                if (File.Exists(f) && new FileInfo(f).Length > 512 * 1024)
                {
                    var all = File.ReadAllText(f);
                    File.WriteAllText(f, all[(all.Length / 2)..]);
                }
                File.AppendAllText(f, line + Environment.NewLine + Environment.NewLine);
            }
        }
        catch { }
    }
}
