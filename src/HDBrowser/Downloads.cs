using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.CompilerServices;
using System.Windows;
using Microsoft.Web.WebView2.Core;

namespace HDBrowser;

public sealed class DownloadItem : INotifyPropertyChanged
{
    string _status = "";
    double _progress;
    bool _canOpen;
    bool _canCancel;

    public required string Name { get; init; }
    public string? FilePath { get; set; }
    public required string Url { get; init; }
    public bool ViaAbdm { get; init; }
    public CoreWebView2DownloadOperation? Operation { get; set; }
    public Action? CancelAction { get; set; }
    /// <summary>Đã có kết luận cuối (vd. huỷ vì virus): bỏ qua các đổi trạng thái sau đó.</summary>
    public bool Finalized { get; set; }

    public string Status { get => _status; set { _status = value; OnChanged(); } }
    public double Progress { get => _progress; set { _progress = value; OnChanged(); } }
    /// <summary>File đã tải xong, đã quét và còn trên máy.</summary>
    public bool CanOpen { get => _canOpen; set { _canOpen = value; OnChanged(); } }
    /// <summary>Có thể huỷ tác vụ đang chạy (vd. tải video qua yt-dlp).</summary>
    public bool CanCancel { get => _canCancel; set { _canCancel = value; OnChanged(); } }

    public event PropertyChangedEventHandler? PropertyChanged;
    void OnChanged([CallerMemberName] string? p = null) => PropertyChanged?.Invoke(this, new(p));
}

/// <summary>
/// Bắt mọi lượt tải của các tab: gửi sang AB Download Manager nếu có, không thì tải bằng
/// WebView2 vào thư mục Tải xuống rồi quét bằng Windows Defender.
/// </summary>
public static class DownloadService
{
    public static ObservableCollection<DownloadItem> Items { get; } = [];

    /// <summary>Có lượt tải mới (giao diện hiện nút / danh sách tải xuống).</summary>
    public static event Action<DownloadItem>? Added;

    /// <summary>Thêm một lượt tải do bộ tải video (yt-dlp) quản lý.</summary>
    public static void AddExternalItem(DownloadItem item)
    {
        Items.Insert(0, item);
        Added?.Invoke(item);
    }

    /// <summary>Ghi chú chẩn đoán (chỉ dùng khi tự kiểm tra).</summary>
    public static Action<string>? DebugLog { get; set; }

    /// <summary>Đặt true khi tự kiểm tra: AB DM thêm và tải luôn, không mở hộp thoại.</summary>
    public static bool SilentAbdm { get; set; }

    /// <summary>Chỉ dùng khi tự kiểm tra: trả lời thay người dùng khi tải file chạy được (tên file) → vẫn tải?</summary>
    public static Func<string, bool>? RiskyAnswer { get; set; }

    /// <summary>Số lần đã hỏi trước khi tải file chạy được (tự kiểm tra đọc).</summary>
    public static int RiskyAskCount { get; private set; }

    static async Task<bool> ConfirmRiskyDownloadAsync(string name, string uri)
    {
        RiskyAskCount++;
        if (RiskyAnswer != null)
            return RiskyAnswer(name);
        var host = Uri.TryCreate(uri, UriKind.Absolute, out var u) ? u.Host : uri;
        var ext = Path.GetExtension(name.TrimEnd(' ', '.'));
        var text = $"Tệp \"{name}\" là loại tệp chạy được chương trình ({ext}) và có thể gây hại cho máy.\n" +
                   $"Nguồn: {host}\n\nChỉ tải nếu bạn tin nguồn này. Vẫn tải về?";
        const string caption = "Trình duyệt HD – Cảnh báo tải tệp";
        return await Application.Current.Dispatcher.InvokeAsync(() =>
        {
            var owner = Application.Current.MainWindow;
            var r = owner != null
                ? MessageBox.Show(owner, text, caption, MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No)
                : MessageBox.Show(text, caption, MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No);
            return r == MessageBoxResult.Yes;
        });
    }

    public static string DownloadsFolder
    {
        get
        {
            var d = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads");
            Directory.CreateDirectory(d);
            return d;
        }
    }

    public static void Attach(CoreWebView2 core, bool incognito)
    {
        core.DownloadStarting += async (_, e) =>
        {
            var deferral = e.GetDeferral();
            try
            {
                e.Handled = true; // không hiện bảng tải xuống mặc định của WebView2
                var op = e.DownloadOperation;
                var name = SanitizeFileName(e.ResultFilePath);
                var uri = op.Uri;
                var page = core.Source;
                var s = App.Settings;

                // File chạy được (.exe, .msi, .bat...): hỏi trước khi tải.
                if (DefenderScanner.IsRisky(name) && !await ConfirmRiskyDownloadAsync(name, uri))
                {
                    e.Cancel = true;
                    return;
                }

                if (s.UseAbDownloadManager && !incognito && AbdmClient.IsInstalled &&
                    (uri.StartsWith("http://", StringComparison.OrdinalIgnoreCase) || uri.StartsWith("https://", StringComparison.OrdinalIgnoreCase)))
                {
                    var headers = new Dictionary<string, string> { ["User-Agent"] = StripCrLf(core.Settings.UserAgent) };
                    if (!string.IsNullOrEmpty(page) &&
                        (page.StartsWith("http://", StringComparison.OrdinalIgnoreCase) || page.StartsWith("https://", StringComparison.OrdinalIgnoreCase)))
                        headers["Referer"] = StripCrLf(page);
                    try
                    {
                        var cookies = await core.CookieManager.GetCookiesAsync(uri);
                        if (cookies.Count > 0)
                        {
                            var pairs = cookies
                                .Where(c => !HasCrLf(c.Name) && !HasCrLf(c.Value))
                                .Select(c => $"{c.Name}={c.Value}");
                            var cookieHeader = string.Join("; ", pairs);
                            if (cookieHeader.Length > 0)
                                headers["Cookie"] = cookieHeader;
                        }
                    }
                    catch
                    {
                    }
                    if (await AbdmClient.EnsureRunningAsync() &&
                        await AbdmClient.AddAsync(uri, page, name, headers, SilentAbdm))
                    {
                        e.Cancel = true;
                        var sent = new DownloadItem
                        {
                            Name = name,
                            Url = uri,
                            ViaAbdm = true,
                            Status = "Đã chuyển sang AB Download Manager",
                            Progress = 1,
                        };
                        Items.Insert(0, sent);
                        Added?.Invoke(sent);
                        return;
                    }
                }

                // Tải bằng WebView2.
                var target = UniquePath(SafeDownloadPath(DownloadsFolder, name));
                e.ResultFilePath = target;
                var item = new DownloadItem
                {
                    Name = Path.GetFileName(target),
                    FilePath = target,
                    Url = uri,
                    Operation = op,
                    Status = "Đang tải…",
                };
                Items.Insert(0, item);
                Added?.Invoke(item);
                op.BytesReceivedChanged += (_, _) =>
                {
                    if (item.Finalized)
                        return;
                    var total = (long?)op.TotalBytesToReceive ?? 0;
                    item.Progress = total > 0 ? (double)op.BytesReceived / total : 0;
                    item.Status = total > 0
                        ? $"Đang tải… {FormatSize(op.BytesReceived)} / {FormatSize(total)}"
                        : $"Đang tải… {FormatSize(op.BytesReceived)}";
                };
                op.StateChanged += async (_, _) => await OnStateChanged(item, op);
                _ = WatchStalledAsync(core, item, op, DateTime.Now);
            }
            finally
            {
                deferral.Complete();
            }
        };
    }

    static async Task OnStateChanged(DownloadItem item, CoreWebView2DownloadOperation op)
    {
        if (op.State == CoreWebView2DownloadState.InProgress || item.Finalized)
            return;
        item.FilePath = op.ResultFilePath;
        if (op.State == CoreWebView2DownloadState.Interrupted)
        {
            item.Progress = 0;
            var reason = op.InterruptReason;
            if (reason is CoreWebView2DownloadInterruptReason.FileMalicious
                or CoreWebView2DownloadInterruptReason.FileBlockedByPolicy
                or CoreWebView2DownloadInterruptReason.FileSecurityCheckFailed)
            {
                item.Status = "Bị chặn: file không an toàn (virus hoặc bị SmartScreen chặn)";
                Notify($"Đã chặn file \"{item.Name}\" vì không an toàn.", true);
            }
            else if (reason == CoreWebView2DownloadInterruptReason.UserCanceled)
                item.Status = "Đã huỷ";
            else
                item.Status = "Lỗi tải: " + DescribeInterrupt(reason);
            return;
        }

        // Tải xong.
        item.Progress = 1;
        var path = op.ResultFilePath;
        if (!App.Settings.ScanDownloads)
        {
            item.Status = "Xong (không quét virus)";
            item.CanOpen = File.Exists(path);
            return;
        }
        item.Status = "Đang quét virus bằng Windows Defender…";
        var result = await DefenderScanner.ScanAsync(path);
        switch (result)
        {
            case ScanResult.Clean:
                item.Status = "Xong · Defender: an toàn";
                item.CanOpen = true;
                break;
            case ScanResult.Threat:
                try
                {
                    if (File.Exists(path))
                        File.Delete(path);
                }
                catch
                {
                }
                item.Status = "Có virus – đã xoá file";
                item.CanOpen = false;
                Notify($"Windows Defender phát hiện virus trong \"{item.Name}\". File đã bị xoá.", true);
                break;
            default:
                item.Status = "Xong · không quét được (Defender không chạy)";
                item.CanOpen = File.Exists(path);
                break;
        }
    }

    /// <summary>
    /// Lượt tải đã nhận đủ dữ liệu mà vẫn "đang tải": trình duyệt đang giữ file lại để kiểm tra
    /// an ninh (file chạy được, nguồn không mã hoá) hoặc Defender đã xoá file tạm vì có virus.
    /// Quét file tạm: có virus thì huỷ và báo; không thì mở bảng tải xuống của WebView2 để người
    /// dùng tự quyết giữ hay bỏ file theo cảnh báo.
    /// </summary>
    static async Task WatchStalledAsync(CoreWebView2 core, DownloadItem item, CoreWebView2DownloadOperation op, DateTime started)
    {
        var stalled = 0;
        while (true)
        {
            await Task.Delay(1000);
            try
            {
                if (op.State != CoreWebView2DownloadState.InProgress)
                    return;
                var total = (long?)op.TotalBytesToReceive ?? 0;
                stalled = total > 0 && op.BytesReceived >= total ? stalled + 1 : 0;
                if (stalled < 3)
                    continue;
                var dir = Path.GetDirectoryName(op.ResultFilePath) ?? DownloadsFolder;
                DebugLog?.Invoke($"đứng ở {op.BytesReceived}/{total}; file mới trong {dir}: " + string.Join(", ",
                    new DirectoryInfo(dir).GetFiles("*", new EnumerationOptions { AttributesToSkip = 0 })
                        .Where(f => f.LastWriteTime >= started.AddSeconds(-5) || f.CreationTime >= started.AddSeconds(-5))
                        .Select(f => $"{f.Name} ({f.Length} B, {f.Attributes})")));
                // Dữ liệu nằm ở đúng tên file đích, hoặc ở file tạm .crdownload trùng tên đích.
                var targetName = Path.GetFileName(op.ResultFilePath);
                var temp = File.Exists(op.ResultFilePath)
                    ? new FileInfo(op.ResultFilePath)
                    : Directory.GetFiles(dir, "*.crdownload")
                        .Select(f => new FileInfo(f))
                        .Where(f => f.LastWriteTime >= started.AddSeconds(-5) &&
                                    !string.IsNullOrEmpty(targetName) &&
                                    f.Name.StartsWith(targetName, StringComparison.OrdinalIgnoreCase))
                        .OrderByDescending(f => f.LastWriteTime)
                        .FirstOrDefault();
                var threat = temp == null
                    ? ScanResult.Unknown
                    : App.Settings.ScanDownloads ? await DefenderScanner.ScanAsync(temp.FullName) : ScanResult.Unknown;
                if (op.State != CoreWebView2DownloadState.InProgress)
                    return;
                if (temp == null && App.Settings.ScanDownloads)
                {
                    // File đích và file tạm trùng tên đều biến mất (thường do Defender thời gian thực đã xoá).
                    item.Finalized = true;
                    try { op.Cancel(); } catch { }
                    item.Progress = 0;
                    item.Status = "Có virus – Windows Defender đã chặn và xoá file";
                    item.CanOpen = false;
                    Notify($"Windows Defender phát hiện virus trong \"{item.Name}\". File đã bị chặn và xoá.", true);
                }
                else if (threat == ScanResult.Threat)
                {
                    item.Finalized = true;
                    try { op.Cancel(); } catch { }
                    try { if (temp != null && temp.Exists) temp.Delete(); } catch { }
                    item.Progress = 0;
                    item.Status = "Có virus – Windows Defender đã chặn và xoá file";
                    item.CanOpen = false;
                    Notify($"Windows Defender phát hiện virus trong \"{item.Name}\". File đã bị chặn và xoá.", true);
                }
                else
                {
                    item.Status = "Trình duyệt cảnh báo file này có thể nguy hiểm – chọn Giữ hoặc Xoá trong bảng tải xuống";
                    try { core.OpenDefaultDownloadDialog(); } catch { }
                }
                return;
            }
            catch
            {
                return;
            }
        }
    }

    /// <summary>Thông báo cho người dùng (hộp thoại; khi tự kiểm tra thì chỉ ghi lại).</summary>
    public static event Action<string, bool>? Notified;

    static void Notify(string text, bool warning)
    {
        if (Notified != null)
        {
            Notified(text, warning);
            return;
        }
        MessageBox.Show(text, "Trình duyệt HD", MessageBoxButton.OK,
            warning ? MessageBoxImage.Warning : MessageBoxImage.Information);
    }

    /// <summary>Mở file đã tải; file chạy được (.exe, .bat, .js, .msi...) phải xác nhận trước.</summary>
    public static void Open(DownloadItem item, Window owner)
    {
        if (string.IsNullOrWhiteSpace(item.FilePath) || !File.Exists(item.FilePath))
        {
            MessageBox.Show(owner, "File không còn trên máy.", "Trình duyệt HD", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        var unscanned = item.Status.Contains("không quét", StringComparison.OrdinalIgnoreCase);
        if (DefenderScanner.IsRisky(item.FilePath) || unscanned)
        {
            var reason = DefenderScanner.IsRisky(item.FilePath)
                ? $"\"{item.Name}\" là file có thể chạy chương trình hoặc chứa mã trên máy."
                : $"\"{item.Name}\" chưa được Windows Defender quét kiểm tra.";
            var extra = unscanned && DefenderScanner.IsRisky(item.FilePath) ? "\nCảnh báo: file này chưa được quét virus!" : "";
            var ok = MessageBox.Show(owner,
                $"{reason}{extra}\n\n" +
                $"Nguồn: {item.Url}\n\nChỉ mở nếu anh tin nguồn này. Mở file?",
                "Xác nhận mở file", MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No);
            if (ok != MessageBoxResult.Yes)
                return;
        }
        try
        {
            Process.Start(new ProcessStartInfo(item.FilePath) { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            MessageBox.Show(owner, "Không mở được file: " + ex.Message, "Trình duyệt HD");
        }
    }

    public static void ShowInFolder(DownloadItem item)
    {
        var explorer = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe");
        var fp = item.FilePath;
        if (!string.IsNullOrWhiteSpace(fp) && !fp.Contains('"') && !HasCrLf(fp) && File.Exists(fp))
            Process.Start(new ProcessStartInfo(explorer, $"/select,\"{Path.GetFullPath(fp)}\"") { UseShellExecute = false });
        else
            Process.Start(new ProcessStartInfo(explorer, $"\"{DownloadsFolder}\"") { UseShellExecute = false });
    }

    static bool HasCrLf(string s) => s.IndexOfAny(['\r', '\n', '\0']) >= 0;

    static string StripCrLf(string s) => s.Replace("\r", "").Replace("\n", "").Replace("\0", "");

    static readonly HashSet<string> ReservedNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "CON", "PRN", "AUX", "NUL",
        "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9",
        "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9",
    };

    static string SanitizeFileName(string? rawPath)
    {
        var name = Path.GetFileName(rawPath ?? "").Trim().TrimEnd('.');
        var invalid = Path.GetInvalidFileNameChars();
        name = new string(name.Where(c => !invalid.Contains(c) && !char.IsControl(c) && c != ':').ToArray()).Trim().TrimEnd('.');
        if (string.IsNullOrWhiteSpace(name) || name is "." or "..")
            name = "download";
        var stem = Path.GetFileNameWithoutExtension(name);
        if (ReservedNames.Contains(stem))
            name = "_" + name;
        return name;
    }

    static string SafeDownloadPath(string folder, string fileName)
    {
        var root = Path.GetFullPath(folder);
        var rootPrefix = root.EndsWith(Path.DirectorySeparatorChar) ? root : root + Path.DirectorySeparatorChar;
        var candidate = Path.GetFullPath(Path.Combine(root, fileName));
        if (!candidate.StartsWith(rootPrefix, StringComparison.OrdinalIgnoreCase))
            return Path.Combine(root, "download");
        return candidate;
    }

    static string UniquePath(string path)
    {
        if (!File.Exists(path))
            return path;
        var dir = Path.GetDirectoryName(path)!;
        var stem = Path.GetFileNameWithoutExtension(path);
        var ext = Path.GetExtension(path);
        for (var i = 1; ; i++)
        {
            var p = Path.Combine(dir, $"{stem} ({i}){ext}");
            if (!File.Exists(p))
                return p;
        }
    }

    public static string FormatSize(long bytes) => bytes switch
    {
        >= 1L << 30 => $"{bytes / (double)(1L << 30):0.0} GB",
        >= 1L << 20 => $"{bytes / (double)(1L << 20):0.0} MB",
        >= 1L << 10 => $"{bytes / 1024.0:0} KB",
        _ => $"{bytes} B",
    };

    static string DescribeInterrupt(CoreWebView2DownloadInterruptReason r) => r switch
    {
        CoreWebView2DownloadInterruptReason.NetworkFailed or CoreWebView2DownloadInterruptReason.NetworkDisconnected
            or CoreWebView2DownloadInterruptReason.NetworkTimeout => "mất mạng",
        CoreWebView2DownloadInterruptReason.FileNoSpace => "ổ đĩa hết chỗ",
        CoreWebView2DownloadInterruptReason.FileAccessDenied => "không ghi được file",
        CoreWebView2DownloadInterruptReason.ServerFailed or CoreWebView2DownloadInterruptReason.ServerBadContent
            or CoreWebView2DownloadInterruptReason.ServerNoRange => "máy chủ lỗi",
        CoreWebView2DownloadInterruptReason.ServerUnauthorized or CoreWebView2DownloadInterruptReason.ServerForbidden => "máy chủ từ chối",
        _ => r.ToString(),
    };
}
