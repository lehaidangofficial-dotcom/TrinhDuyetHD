using System.Diagnostics;
using System.IO;
using Microsoft.Web.WebView2.Core;

namespace HDBrowser;

/// <summary>
/// Cửa sổ ẩn danh dùng một hồ sơ tạm riêng (thư mục trong %TEMP%): cookie, lịch sử, bộ nhớ
/// đệm nằm hết trong đó và bị xoá khi đóng cửa sổ.
/// </summary>
public static class Incognito
{
    const string Prefix = "HDBrowser-AnDanh-";

    public static string NewFolder() => Path.Combine(Path.GetTempPath(), Prefix + Guid.NewGuid().ToString("N"));

    /// <summary>Giữ khoá của hồ sơ trong lúc cửa sổ còn mở, để lần dọn dẹp khác không xoá nhầm.</summary>
    public static FileStream? Lock(string folder)
    {
        try
        {
            Directory.CreateDirectory(folder);
            return new FileStream(Path.Combine(folder, "hd.lock"), FileMode.Create, FileAccess.ReadWrite, FileShare.None);
        }
        catch
        {
            return null;
        }
    }

    /// <summary>Xoá hồ sơ tạm sau khi các tiến trình trình duyệt của nó đã thoát.</summary>
    public static async Task DeleteWhenFreeAsync(string folder, CoreWebView2Environment? env, int? browserPid)
    {
        if (browserPid is int pid)
        {
            try
            {
                using var p = Process.GetProcessById(pid);
                using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(15));
                await p.WaitForExitAsync(cts.Token);
            }
            catch
            {
            }
        }
        for (var i = 0; i < 30 && Directory.Exists(folder); i++)
        {
            try
            {
                if ((File.GetAttributes(folder) & FileAttributes.ReparsePoint) != 0)
                    return; // không xoá theo liên kết tượng trưng / junction
                Directory.Delete(folder, true);
            }
            catch
            {
                await Task.Delay(500);
            }
        }
    }

    /// <summary>Hồ sơ ẩn danh còn sót (app bị tắt đột ngột): xoá khi khởi động.</summary>
    public static void CleanLeftovers()
    {
        _ = Task.Run(() =>
        {
            try
            {
                foreach (var d in Directory.GetDirectories(Path.GetTempPath(), Prefix + "*"))
                {
                    try
                    {
                        if ((File.GetAttributes(d) & FileAttributes.ReparsePoint) != 0)
                            continue; // bỏ qua junction / symlink để tránh xoá nhầm thư mục ngoài
                        var lockFile = Path.Combine(d, "hd.lock");
                        if (File.Exists(lockFile))
                        {
                            if ((File.GetAttributes(lockFile) & FileAttributes.ReparsePoint) != 0)
                                continue;
                            // Mở được khoá: không cửa sổ nào còn dùng hồ sơ này.
                            using (new FileStream(lockFile, FileMode.Open, FileAccess.ReadWrite, FileShare.None)) { }
                        }
                        else if (Directory.GetLastWriteTime(d) > DateTime.Now.AddMinutes(-5))
                            continue;
                        Directory.Delete(d, true);
                    }
                    catch
                    {
                        // Đang được cửa sổ ẩn danh khác dùng.
                    }
                }
            }
            catch
            {
            }
        });
    }
}
