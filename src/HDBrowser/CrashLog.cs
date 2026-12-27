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

    /// <summary>Chỉ dùng khi tự kiểm: in thêm mỗi dòng ra báo cáo.</summary>
    public static Action<string>? Echo { get; set; }

    public static string Clean(string? text) => Secrets.Replace(text ?? "", "[…]");

    public static void Write(string where, Exception? ex, string? note = null)
    {
        try
        {
            var line = $"{DateTime.Now:yyyy-MM-dd HH:mm:ss} | bản {App.VersionText} | {where} | {Clean(note)} | " +
                       (ex == null ? "" : Clean(ex.GetType().FullName + ": " + ex.Message + Environment.NewLine + ex.StackTrace));
            Echo?.Invoke(line);
            lock (Gate)
            {
                Count++;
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
