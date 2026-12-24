using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;

namespace HDBrowser;

/// <summary>
/// Bản Microsoft Store khác bản GitHub ở vài chỗ mà quy định của Store không cho hoặc không cần.
/// Bật bằng <c>dotnet publish -p:Store=true</c>; không bật thì mọi thứ giữ y như bản GitHub.
/// </summary>
public static class Edition
{
#if STORE
    public const bool IsStore = true;
#else
    public const bool IsStore = false;
#endif

    /// <summary>Store tự cập nhật app: không hỏi GitHub, không tải và chạy bộ cài .exe.</summary>
    public static bool SelfUpdate => !IsStore;

    /// <summary>Tải video bằng yt-dlp là chương trình bên ngoài gói, tải từ trang của bên khác.</summary>
    public static bool VideoDownload => !IsStore;

    /// <summary>Chạy lệnh PowerShell lấy từ trang web trong thanh AI.</summary>
    public static bool AiRunCommand => !IsStore;

    /// <summary>Két mật khẩu chưa có chỗ thêm mật khẩu nên luôn trống; mật khẩu do WebView2 nhớ.</summary>
    public static bool PasswordVaultMenu => !IsStore;

    /// <summary>Tự đẩy thư mục lên GitHub: cần Git cài riêng, máy không có thì app lỗi.</summary>
    public static bool GitHubSyncMenu => !IsStore;

    /// <summary>Phải hỏi trước khi nút Tông gửi dữ liệu về máy chủ (quy định 10.5.2 của Store).</summary>
    public static bool AskTongShare => IsStore;

    /// <summary>Tên hiện trên cửa sổ, khớp với tên app trên Store.</summary>
    public static string AppTitle => IsStore ? "HD Web Pro" : "Trình duyệt HD";

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    static extern int GetCurrentPackageFamilyName(ref uint length, StringBuilder? name);

    /// <summary>Tên họ gói MSIX đang chạy; null khi chạy ngoài gói (bản GitHub, hoặc chạy thử).</summary>
    public static string? PackageFamilyName()
    {
        try
        {
            uint n = 0;
            if (GetCurrentPackageFamilyName(ref n, null) != 122) // ERROR_INSUFFICIENT_BUFFER
                return null;
            var sb = new StringBuilder((int)n);
            return GetCurrentPackageFamilyName(ref n, sb) == 0 ? sb.ToString() : null;
        }
        catch
        {
            return null;
        }
    }

    /// <summary>Mở trang cập nhật của Microsoft Store.</summary>
    public static void OpenStoreUpdates()
    {
        try
        {
            Process.Start(new ProcessStartInfo("ms-windows-store://downloadsandupdates") { UseShellExecute = true });
        }
        catch
        {
        }
    }
}
