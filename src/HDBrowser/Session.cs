using System.IO;

namespace HDBrowser;

/// <summary>
/// Trình duyệt không lưu và không mở lại các tab cũ: tắt app là đóng hết tab, lần sau mở lên là một tab mới.
/// Tệp phiên của bản cũ (session.json) được xoá khi mở app. Đăng nhập, cookie, dấu trang, mật khẩu, lịch sử,
/// cài đặt vẫn giữ.
/// </summary>
public static class Session
{
    static string FilePath => Path.Combine(AppSettings.DataDir, "session.json");

    public static void DeleteOld()
    {
        try
        {
            File.Delete(FilePath);
            File.Delete(FilePath + ".tmp");
        }
        catch
        {
        }
    }

    public static bool OldFileExists => File.Exists(FilePath);
}
