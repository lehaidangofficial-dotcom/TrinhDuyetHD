using System.Diagnostics;
using System.Net.Http;
using System.Text.Json.Nodes;
using System.Windows;

namespace HDBrowser;

/// <summary>
/// Kiểm tra bản mới. Máy chủ chỉ cần một file JSON tĩnh:
/// <c>{"version": "1.0.1", "url": "https://…/HD-Setup-1.0.1.exe", "notes": "…"}</c>.
/// Chưa có máy chủ thì <see cref="AppSettings.UpdateUrl"/> để trống và không kiểm tra.
/// </summary>
public static class UpdateChecker
{
    public sealed record Result(bool Configured, bool Ok, Version? Latest, string? DownloadUrl, string? Notes, string? Error)
    {
        public bool HasUpdate => Ok && Latest != null && Latest > App.Version;
    }

    public static async Task<Result> CheckAsync(string? url)
    {
        if (string.IsNullOrWhiteSpace(url))
            return new(false, false, null, null, null, null);
        if (!url.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
            return new(true, false, null, null, null, "Địa chỉ cập nhật phải bắt đầu bằng https://");
        try
        {
            using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(15) };
            http.DefaultRequestHeaders.UserAgent.ParseAdd($"HDBrowser/{App.VersionText}");
            var json = JsonNode.Parse(await http.GetStringAsync(url));
            var v = Version.TryParse(json?["version"]?.GetValue<string>(), out var parsed) ? parsed : null;
            return new(true, v != null, v, json?["url"]?.GetValue<string>(), json?["notes"]?.GetValue<string>(),
                v == null ? "File cập nhật không có số phiên bản." : null);
        }
        catch (Exception ex)
        {
            return new(true, false, null, null, null, ex.Message);
        }
    }

    /// <summary>Lúc mở app: mỗi ngày kiểm tra một lần nếu đã có máy chủ cập nhật.</summary>
    public static async Task AutoCheckAsync(Window owner)
    {
        var s = App.Settings;
        if (string.IsNullOrWhiteSpace(s.UpdateUrl) || DateTime.Now - s.LastUpdateCheck < TimeSpan.FromDays(1))
            return;
        await Task.Delay(TimeSpan.FromSeconds(20));
        var r = await CheckAsync(s.UpdateUrl);
        s.LastUpdateCheck = DateTime.Now;
        s.Save();
        if (r.HasUpdate)
            Offer(owner, r);
    }

    public static async Task CheckInteractiveAsync(Window owner)
    {
        var r = await CheckAsync(App.Settings.UpdateUrl);
        if (!r.Configured)
            MessageBox.Show(owner, $"Đang dùng Trình duyệt HD {App.VersionText}.\n\nChưa cấu hình máy chủ cập nhật (Cài đặt › Cập nhật).",
                "Kiểm tra cập nhật", MessageBoxButton.OK, MessageBoxImage.Information);
        else if (!r.Ok)
            MessageBox.Show(owner, "Không kiểm tra được bản mới: " + r.Error, "Kiểm tra cập nhật", MessageBoxButton.OK, MessageBoxImage.Warning);
        else if (r.HasUpdate)
            Offer(owner, r);
        else
            MessageBox.Show(owner, $"Anh đang dùng bản mới nhất ({App.VersionText}).", "Kiểm tra cập nhật", MessageBoxButton.OK, MessageBoxImage.Information);
    }

    static void Offer(Window owner, Result r)
    {
        var text = $"Có bản mới {r.Latest} (đang dùng {App.VersionText}).";
        if (!string.IsNullOrWhiteSpace(r.Notes))
            text += "\n\n" + r.Notes;
        if (string.IsNullOrWhiteSpace(r.DownloadUrl) || !r.DownloadUrl.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
        {
            MessageBox.Show(owner, text, "Cập nhật", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        text += "\n\nMở trang tải bản mới?";
        if (MessageBox.Show(owner, text, "Cập nhật", MessageBoxButton.YesNo, MessageBoxImage.Information) == MessageBoxResult.Yes)
        {
            if (owner is MainWindow m)
                _ = m.NewTabAsync(r.DownloadUrl);
            else
                Process.Start(new ProcessStartInfo(r.DownloadUrl) { UseShellExecute = true });
        }
    }
}
