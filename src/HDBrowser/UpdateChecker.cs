using System.Diagnostics;
using System.IO;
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

    static int _updating;

    /// <summary>
    /// Tự kiểm tra bản mới khi mở app (6 giờ/lần); có bản mới thì tải và cài im lặng rồi tự mở lại.
    /// Kiểm tra lỗi (mất mạng...) thì thử lại sau 30 phút, không bỏ qua cả ngày.
    /// </summary>
    public static async Task AutoCheckAsync(Window owner)
    {
        var s = App.Settings;
        if (string.IsNullOrWhiteSpace(s.UpdateUrl))
            return;
        await Task.Delay(TimeSpan.FromSeconds(8));
        while (true)
        {
            var since = s.LastUpdateCheck == default ? TimeSpan.MaxValue : DateTime.Now - s.LastUpdateCheck;
            if (since >= TimeSpan.FromHours(6))
            {
                var r = await CheckAsync(s.UpdateUrl);
                if (r.Ok)
                {
                    s.LastUpdateCheck = DateTime.Now;
                    s.Save();
                    if (r.HasUpdate && IsHttpsUrl(r.DownloadUrl))
                    {
                        await DownloadAndSilentUpdateAsync(r, silent: true, owner: owner);
                        if (Volatile.Read(ref _updating) == 0)
                        {
                            await Task.Delay(TimeSpan.FromMinutes(30));
                            continue;
                        }
                        return; // đang khởi chạy bộ cài và thoát app
                    }
                    await Task.Delay(TimeSpan.FromHours(6));
                    continue;
                }
                await Task.Delay(TimeSpan.FromMinutes(30));
                continue;
            }
            var wait = TimeSpan.FromHours(6) - since;
            if (wait < TimeSpan.FromMinutes(1))
                wait = TimeSpan.FromMinutes(1);
            await Task.Delay(wait);
        }
    }

    public static async Task CheckInteractiveAsync(Window owner, string? overrideUrl = null)
    {
        if (!Edition.SelfUpdate)
        {
            Edition.OpenStoreUpdates();
            return;
        }
        var r = await CheckAsync(overrideUrl ?? App.Settings.UpdateUrl);
        if (!r.Configured)
            MessageBox.Show(owner, $"Đang dùng Trình duyệt HD {App.VersionText}.\n\nChưa cấu hình máy chủ cập nhật (Cài đặt › Cập nhật).",
                "Kiểm tra cập nhật", MessageBoxButton.OK, MessageBoxImage.Information);
        else if (!r.Ok)
            MessageBox.Show(owner, "Không kiểm tra được bản mới: " + r.Error, "Kiểm tra cập nhật", MessageBoxButton.OK, MessageBoxImage.Warning);
        else if (r.HasUpdate)
            await OfferAsync(owner, r);
        else
            MessageBox.Show(owner, $"Anh đang dùng bản mới nhất ({App.VersionText}).", "Kiểm tra cập nhật", MessageBoxButton.OK, MessageBoxImage.Information);
    }

    static async Task OfferAsync(Window owner, Result r)
    {
        var text = $"Có bản mới {r.Latest} (đang dùng {App.VersionText}).";
        if (!string.IsNullOrWhiteSpace(r.Notes))
            text += "\n\n" + r.Notes;
        if (string.IsNullOrWhiteSpace(r.DownloadUrl) || !IsHttpsUrl(r.DownloadUrl))
        {
            MessageBox.Show(owner, text, "Cập nhật", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        text += "\n\nTải và cập nhật ngay?";
        if (MessageBox.Show(owner, text, "Cập nhật", MessageBoxButton.YesNo, MessageBoxImage.Information) == MessageBoxResult.Yes)
            await DownloadAndSilentUpdateAsync(r, silent: false, owner: owner);
    }

    /// <summary>Tải bản cài đặt về thư mục tạm và chạy cập nhật im lặng (chỉ chạy 1 lần).</summary>
    public static async Task DownloadAndSilentUpdateAsync(Result r, bool silent, Window? owner = null)
    {
        if (!IsHttpsUrl(r.DownloadUrl) || Interlocked.CompareExchange(ref _updating, 1, 0) != 0)
            return;
        try
        {
            var ext = Path.GetExtension(new Uri(r.DownloadUrl!).AbsolutePath);
            if (string.IsNullOrWhiteSpace(ext)) ext = ".exe";
            var tempFile = Path.Combine(Path.GetTempPath(), $"HDBrowser-Update-{r.Latest}{ext}");

            using var dlHttp = new HttpClient { Timeout = TimeSpan.FromMinutes(10) };
            dlHttp.DefaultRequestHeaders.UserAgent.ParseAdd($"HDBrowser/{App.VersionText}");
            long total = 0;
            using (var resp = await dlHttp.GetAsync(r.DownloadUrl, HttpCompletionOption.ResponseHeadersRead))
            {
                resp.EnsureSuccessStatusCode();
                await using var src = await resp.Content.ReadAsStreamAsync();
                await using var dst = new FileStream(tempFile, FileMode.Create, FileAccess.Write, FileShare.None);
                var buf = new byte[81920];
                int read;
                while ((read = await src.ReadAsync(buf)) > 0)
                {
                    await dst.WriteAsync(buf.AsMemory(0, read));
                    total += read;
                }
            }
            if (total < 1024 * 1024)
                throw new InvalidDataException("File cập nhật tải về quá nhỏ hoặc chưa tải xong.");

            // Bộ cài tự đóng HD đang chạy, cài im lặng rồi mở lại HD (mục [Run] trong HDBrowser.iss).
            Process.Start(new ProcessStartInfo(tempFile)
            {
                Arguments = "/VERYSILENT /SUPPRESSMSGBOXES /NORESTART /SP- /CLOSEAPPLICATIONS /FORCECLOSEAPPLICATIONS",
                UseShellExecute = true
            });

            await Application.Current.Dispatcher.InvokeAsync(() => Application.Current.Shutdown());
        }
        catch (Exception ex)
        {
            Interlocked.Exchange(ref _updating, 0);
            if (!silent && owner != null)
                MessageBox.Show(owner, "Không tải hoặc cập nhật được: " + ex.Message, "Cập nhật", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }
}
