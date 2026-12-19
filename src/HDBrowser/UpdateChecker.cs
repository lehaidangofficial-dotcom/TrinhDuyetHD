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
    const int MaxResponseBytes = 1024 * 1024; // 1 MB tối đa cho file JSON cập nhật
    static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(15) };

    static UpdateChecker()
    {
        Http.DefaultRequestHeaders.UserAgent.ParseAdd($"HDBrowser/{App.VersionText}");
    }

    public static bool IsHttpsUrl(string? url) =>
        !string.IsNullOrWhiteSpace(url) &&
        Uri.TryCreate(url, UriKind.Absolute, out var u) &&
        u.Scheme == Uri.UriSchemeHttps &&
        !string.IsNullOrEmpty(u.Host);

    public sealed record Result(bool Configured, bool Ok, Version? Latest, string? DownloadUrl, string? Notes, string? Error)
    {
        public bool HasUpdate => Ok && Latest != null && Latest > App.Version;
    }

    public static async Task<Result> CheckAsync(string? url)
    {
        if (string.IsNullOrWhiteSpace(url))
            return new(false, false, null, null, null, null);
        if (!IsHttpsUrl(url))
            return new(true, false, null, null, null, "Địa chỉ cập nhật phải bắt đầu bằng https:// và hợp lệ.");
        try
        {
            using var resp = await Http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead);
            resp.EnsureSuccessStatusCode();
            if (resp.Content.Headers.ContentLength > MaxResponseBytes)
                return new(true, false, null, null, null, "Phản hồi cập nhật quá lớn.");
            using var stream = await resp.Content.ReadAsStreamAsync();
            using var ms = new System.IO.MemoryStream();
            var buf = new byte[8192];
            int read;
            while ((read = await stream.ReadAsync(buf)) > 0)
            {
                if (ms.Length + read > MaxResponseBytes)
                    return new(true, false, null, null, null, "Phản hồi cập nhật quá lớn.");
                ms.Write(buf, 0, read);
            }
            var text = System.Text.Encoding.UTF8.GetString(ms.ToArray());
            var json = JsonNode.Parse(text);
            var v = Version.TryParse(json?["version"]?.GetValue<string>(), out var parsed) ? parsed : null;
            var dl = json?["url"]?.GetValue<string>();
            if (!string.IsNullOrWhiteSpace(dl) && !IsHttpsUrl(dl))
                dl = null;
            return new(true, v != null, v, dl, json?["notes"]?.GetValue<string>(),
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

    public static async Task CheckInteractiveAsync(Window owner, string? overrideUrl = null)
    {
        var r = await CheckAsync(overrideUrl ?? App.Settings.UpdateUrl);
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
        if (string.IsNullOrWhiteSpace(r.DownloadUrl) || !IsHttpsUrl(r.DownloadUrl))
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
