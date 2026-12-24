using System.IO;
using System.IO.Compression;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text.RegularExpressions;

namespace HDBrowser;

/// <summary>Một công cụ mã nguồn mở mà nút Tải video cần, và nơi nhà làm ra nó phát hành.</summary>
/// <param name="Asset">Tên file trong bản phát hành.</param>
/// <param name="ChecksumUrl">File mã kiểm tra SHA-256 do chính nhà phát hành công bố.</param>
/// <param name="ChecksumPerAsset">File mã kiểm tra chỉ dành riêng cho <paramref name="Asset"/>.</param>
/// <param name="RefreshDays">Bao nhiêu ngày thì hỏi bản mới một lần; 0: không hỏi.</param>
public sealed record VideoTool(
    string Id, string Name, string Purpose, string License, string Exe, long ApproxBytes,
    string Url, string Asset, string ChecksumUrl, bool ChecksumPerAsset, int RefreshDays)
{
    public bool IsZip => Asset.EndsWith(".zip", StringComparison.OrdinalIgnoreCase);
}

/// <summary>Lỗi khi cài công cụ, kèm câu tiếng Việt để hiện thẳng cho người dùng.</summary>
public sealed class VideoToolException(string message, Exception? inner = null) : Exception(message, inner);

/// <summary>
/// Tự cài yt-dlp, ffmpeg, deno cho nút Tải video khi máy chưa có (người dùng bấm đồng ý một lần).
/// Chỉ tải từ trang phát hành chính thức qua https, đối chiếu SHA-256 rồi mới dùng, và chỉ ghi vào
/// thư mục dữ liệu của trình duyệt nên không cần quyền quản trị, không sửa PATH, không cần winget.
/// </summary>
public static class VideoTools
{
    const string YtDlpRelease = "https://github.com/yt-dlp/yt-dlp/releases/latest/download/";
    const string FfmpegRelease = "https://github.com/yt-dlp/FFmpeg-Builds/releases/latest/download/";
    const string DenoRelease = "https://github.com/denoland/deno/releases/latest/download/";
    const string FfmpegZip = "ffmpeg-master-latest-win64-gpl-shared.zip";
    const string DenoZip = "deno-x86_64-pc-windows-msvc.zip";

    // Mã yt-dlp là Unlicense; file .exe phát hành sẵn gộp thêm mã GPLv3+ nên cả gói theo GPL.
    public static readonly VideoTool YtDlp = new("yt-dlp", "yt-dlp", "tìm và tải video trên trang", "GPL", "yt-dlp.exe", 23_700_000,
        YtDlpRelease + "yt-dlp.exe", "yt-dlp.exe", YtDlpRelease + "SHA2-256SUMS", false, 3);
    // Bản dựng do chính nhóm yt-dlp phát hành (cũng là bản winget cài kèm yt-dlp); loại "shared" nhẹ hơn một nửa.
    public static readonly VideoTool Ffmpeg = new("ffmpeg", "ffmpeg", "ghép hình với tiếng, đổi sang MP3", "GPL", "ffmpeg.exe", 93_000_000,
        FfmpegRelease + FfmpegZip, FfmpegZip, FfmpegRelease + "checksums.sha256", false, 0);
    public static readonly VideoTool Deno = new("deno", "deno", "đọc trang YouTube", "MIT", "deno.exe", 44_300_000,
        DenoRelease + DenoZip, DenoZip, DenoRelease + DenoZip + ".sha256sum", true, 60);

    /// <summary>Cần chừng này chỗ trống để tải và giải nén đủ bộ.</summary>
    const long NeededDiskBytes = 700L * 1024 * 1024;
    const long MaxAssetBytes = 400L * 1024 * 1024;
    const int Attempts = 4;
    const string SourceHashFile = "nguon.sha256";

    static readonly TimeSpan StallTimeout = TimeSpan.FromSeconds(30);
    static readonly SemaphoreSlim Gate = new(1, 1);
    static int _busy;

    /// <summary>Đang có một lượt cài chạy (bấm tải video thứ hai thì chờ chung, không hỏi lại).</summary>
    public static bool Busy => Volatile.Read(ref _busy) > 0;

    // ---------------------------------------------------------- chỉ dùng khi tự kiểm tra
    /// <summary>Thư mục cài thay thế, để bài thử luôn bắt đầu từ máy trống.</summary>
    public static string? TestRoot { get; set; }
    /// <summary>Coi như máy chưa có công cụ nào, kể cả khi PATH hoặc winget đã có.</summary>
    public static bool TestIgnoreSystem { get; set; }
    /// <summary>Mạng giả: mất mạng, đứt giữa chừng, file bị sửa.</summary>
    public static Func<HttpMessageHandler>? TestHandler { get; set; }

    public static string Root => TestRoot ?? Path.Combine(AppSettings.DataDir, "Tools");
    static string DirOf(VideoTool t) => Path.Combine(Root, t.Id);

    /// <summary>Đường dẫn công cụ do trình duyệt tự cài; null nếu chưa cài.</summary>
    public static string? Installed(VideoTool t)
    {
        var exe = Path.Combine(DirOf(t), t.Exe);
        return File.Exists(exe) ? exe : null;
    }

    public static List<VideoTool> Missing()
    {
        var list = new List<VideoTool>();
        if (VideoDownloader.FindYtDlp() == null) list.Add(YtDlp);
        if (VideoDownloader.FindFfmpeg() == null) list.Add(Ffmpeg);
        if (VideoDownloader.FindDeno() == null) list.Add(Deno);
        return list;
    }

    public static int Megabytes(long bytes) => (int)Math.Round(bytes / 1_000_000.0);

    /// <summary>
    /// Cài những công cụ còn thiếu. Lỗi thì ném <see cref="VideoToolException"/> có câu tiếng Việt;
    /// công cụ nào đã cài xong thì giữ lại, lần sau chỉ tải phần còn thiếu.
    /// </summary>
    public static async Task InstallMissingAsync(Action<string, double> progress, CancellationToken ct)
    {
#if STORE
        // Bản Microsoft Store không có Tải video và không được tải chương trình từ ngoài gói.
        await Task.CompletedTask;
        throw new VideoToolException("Bản Microsoft Store không có tính năng này.");
#else
        Interlocked.Increment(ref _busy);
        try
        {
            if (Gate.CurrentCount == 0)
                progress("Đang chờ cài xong công cụ tải video…", 0);
            await Gate.WaitAsync(ct);
            try
            {
                var missing = Missing();
                if (missing.Count == 0)
                    return;
                CleanStaging();
                CheckDiskSpace();
                using var http = CreateClient();
                var sizes = missing.ToDictionary(t => t.Id, t => t.ApproxBytes);
                long done = 0;
                foreach (var tool in missing)
                {
                    var before = done;
                    await InstallOneAsync(http, tool, (got, total) =>
                    {
                        sizes[tool.Id] = Math.Max(total, got);
                        var all = Math.Max(1, sizes.Values.Sum());
                        progress($"Đang cài công cụ tải video ({tool.Name}): {Megabytes(before + got)}/{Megabytes(all)} MB…",
                            Math.Clamp((before + got) / (double)all, 0, 1));
                    }, ct);
                    done += sizes[tool.Id];
                }
                // Phần mềm diệt virus có thể xoá file ngay sau khi ghi xong.
                await Task.Delay(300, ct);
                var gone = missing.FirstOrDefault(t => Installed(t) == null);
                if (gone != null)
                    throw new VideoToolException($"{gone.Name} vừa cài xong đã bị xoá, thường là do phần mềm diệt virus chặn. Cho phép {gone.Exe} rồi bấm Tải video lại.");
            }
            finally
            {
                Gate.Release();
            }
        }
        finally
        {
            Interlocked.Decrement(ref _busy);
        }
#endif
    }

    /// <summary>
    /// Trang video đổi cách phát liên tục nên yt-dlp cũ vài tuần là hỏng. Với công cụ do trình duyệt tự cài:
    /// lâu lâu hỏi mã kiểm tra mới nhất, khác bản đang có thì tải bản mới. Lỗi gì cũng bỏ qua, dùng tiếp bản cũ.
    /// </summary>
    public static async Task RefreshAsync(Action<string, double> progress, Action<string> log, CancellationToken ct)
    {
#if STORE
        await Task.CompletedTask;
#else
        foreach (var tool in new[] { YtDlp, Deno })
        {
            var stamp = Path.Combine(DirOf(tool), SourceHashFile);
            if (tool.RefreshDays <= 0 || Installed(tool) == null || !IsOurs(tool))
                continue;
            if (File.Exists(stamp) && DateTime.UtcNow - File.GetLastWriteTimeUtc(stamp) < TimeSpan.FromDays(tool.RefreshDays))
                continue;
            if (!await Gate.WaitAsync(0, ct))
                return;
            try
            {
                progress($"Đang kiểm tra bản mới của {tool.Name}…", 0);
                using var http = CreateClient();
                using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
                limit.CancelAfter(TimeSpan.FromSeconds(15));
                var latest = await FetchChecksumAsync(http, tool, limit.Token);
                var current = File.Exists(stamp) ? File.ReadAllText(stamp).Trim() : "";
                if (latest.Equals(current, StringComparison.OrdinalIgnoreCase))
                    File.SetLastWriteTimeUtc(stamp, DateTime.UtcNow);
                else
                    await InstallOneAsync(http, tool, (got, total) =>
                        progress($"Đang cập nhật {tool.Name}: {Megabytes(got)}/{Megabytes(total)} MB…", total > 0 ? Math.Clamp(got / (double)total, 0, 1) : 0), ct);
            }
            catch (Exception ex) when (!ct.IsCancellationRequested)
            {
                log($"Không cập nhật được {tool.Name}, dùng tiếp bản đang có: {ex.Message}");
            }
            finally
            {
                Gate.Release();
            }
        }
#endif
    }

    /// <summary>Công cụ đang dùng là bản do trình duyệt cài (không phải bản người dùng tự cài).</summary>
    static bool IsOurs(VideoTool t)
    {
        var used = t == YtDlp ? VideoDownloader.FindYtDlp() : VideoDownloader.FindDeno();
        return used != null && used.Equals(Installed(t), StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Tải, đối chiếu SHA-256, giải nén vào thư mục tạm, rồi mới đưa vào chỗ dùng thật.</summary>
    public static async Task InstallOneAsync(HttpClient http, VideoTool tool, Action<long, long> progress, CancellationToken ct)
    {
        var staging = Path.Combine(Root, ".tam-" + Guid.NewGuid().ToString("N"));
        try
        {
            try
            {
                Directory.CreateDirectory(staging);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                throw DiskError(ex);
            }

            var file = Path.Combine(staging, tool.Asset);
            string expected;
            for (var round = 0; ; round++)
            {
                expected = await FetchChecksumAsync(http, tool, ct);
                await DownloadAsync(http, tool, file, progress, ct);
                string actual;
                try
                {
                    actual = await HashAsync(file, ct);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    throw Blocked(tool, ex);
                }
                if (actual.Equals(expected, StringComparison.OrdinalIgnoreCase))
                    break;
                TryDelete(file);
                // Có thể nhà phát hành vừa thay bản mới giữa lúc đang tải: làm lại đúng một lần.
                if (round >= 1)
                    throw new VideoToolException($"{tool.Name} tải về không khớp mã kiểm tra của nhà phát hành nên đã bỏ, không cài. Thử lại sau ít phút.");
            }

            try
            {
                var ready = Path.Combine(staging, "xong");
                Directory.CreateDirectory(ready);
                if (tool.IsZip)
                    await Task.Run(() => Extract(tool, file, ready), ct);
                else
                    File.Move(file, Path.Combine(ready, tool.Exe));
                if (!File.Exists(Path.Combine(ready, tool.Exe)))
                    throw new VideoToolException($"Gói {tool.Name} của nhà phát hành thiếu file {tool.Exe}. Thử lại sau ít phút.");
                File.WriteAllText(Path.Combine(ready, SourceHashFile), expected);
                ct.ThrowIfCancellationRequested();
                await SwapAsync(ready, DirOf(tool), staging);
            }
            catch (FileNotFoundException ex)
            {
                throw Blocked(tool, ex);
            }
            catch (InvalidDataException ex)
            {
                throw new VideoToolException($"Gói {tool.Name} bị hỏng, không giải nén được. Thử lại sau ít phút.", ex);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                throw DiskError(ex);
            }
        }
        finally
        {
            try { if (Directory.Exists(staging)) Directory.Delete(staging, true); } catch { }
        }
    }

    /// <summary>Đổi thư mục mới vào chỗ cũ; đổi không được thì trả bản cũ về.</summary>
    static async Task SwapAsync(string ready, string target, string staging)
    {
        string? old = null;
        if (Directory.Exists(target))
        {
            old = Path.Combine(staging, "cu");
            await MoveDirAsync(target, old);
        }
        try
        {
            await MoveDirAsync(ready, target);
        }
        catch
        {
            if (old != null && !Directory.Exists(target))
                Directory.Move(old, target);
            throw;
        }
    }

    /// <summary>Phần mềm diệt virus hay giữ file vừa ghi trong một lúc: thử lại vài giây rồi mới báo lỗi.</summary>
    static async Task MoveDirAsync(string from, string to)
    {
        for (var i = 0; ; i++)
        {
            try
            {
                Directory.Move(from, to);
                return;
            }
            catch (Exception ex) when (i < 15 && ex is IOException or UnauthorizedAccessException)
            {
                await Task.Delay(400);
            }
        }
    }

    /// <summary>Chỉ lấy file chạy, thư viện đi kèm và giấy phép, đều nằm thẳng trong thư mục đích.</summary>
    static void Extract(VideoTool tool, string zip, string dest)
    {
        using var archive = ZipFile.OpenRead(zip);
        foreach (var entry in archive.Entries)
        {
            var name = entry.Name; // chỉ tên file, không có đường dẫn: không thể ghi ra ngoài thư mục đích
            if (name.Length == 0 || name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
                continue;
            var program = name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) || name.EndsWith(".dll", StringComparison.OrdinalIgnoreCase);
            var license = name.Equals("LICENSE.txt", StringComparison.OrdinalIgnoreCase);
            if (!(program || license) || name.Equals("ffplay.exe", StringComparison.OrdinalIgnoreCase))
                continue;
            entry.ExtractToFile(Path.Combine(dest, name), true);
        }
    }

    static async Task<string> FetchChecksumAsync(HttpClient http, VideoTool tool, CancellationToken ct)
    {
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
                limit.CancelAfter(StallTimeout);
                using var resp = await http.GetAsync(tool.ChecksumUrl, HttpCompletionOption.ResponseHeadersRead, limit.Token);
                EnsureOk(resp);
                if (resp.Content.Headers.ContentLength > 1024 * 1024)
                    throw new VideoToolException($"Không đọc được mã kiểm tra của {tool.Name}. Thử lại sau ít phút.");
                var text = await resp.Content.ReadAsStringAsync(limit.Token);
                return ParseChecksum(text, tool.Asset, tool.ChecksumPerAsset)
                    ?? throw new VideoToolException($"Không tìm thấy mã kiểm tra của {tool.Name} trên trang phát hành. Thử lại sau ít phút.");
            }
            catch (Exception ex) when (IsNetworkError(ex, ct))
            {
                if (attempt >= Attempts)
                    throw NetworkError(ex);
                await Task.Delay(TimeSpan.FromSeconds(attempt), ct);
            }
        }
    }

    /// <summary>Đọc mã SHA-256 của một file trong danh sách mã do nhà phát hành công bố.</summary>
    public static string? ParseChecksum(string text, string asset, bool perAsset)
    {
        foreach (var line in text.Split('\n'))
        {
            var m = Regex.Match(line.Trim(), @"^([0-9A-Fa-f]{64})\s+\*?(\S+)$");
            if (m.Success && m.Groups[2].Value.Equals(asset, StringComparison.OrdinalIgnoreCase))
                return m.Groups[1].Value;
        }
        if (!perAsset)
            return null;
        var all = Regex.Matches(text, @"(?<![0-9A-Fa-f])[0-9A-Fa-f]{64}(?![0-9A-Fa-f])");
        return all.Count == 1 ? all[0].Value : null;
    }

    /// <summary>Tải file, đứt mạng giữa chừng thì nối tiếp phần đã có.</summary>
    static async Task DownloadAsync(HttpClient http, VideoTool tool, string path, Action<long, long> progress, CancellationToken ct)
    {
        FileStream file;
        try
        {
            file = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.None, 1 << 16, useAsync: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw DiskError(ex);
        }
        await using (file)
        {
            EntityTagHeaderValue? etag = null;
            var buffer = new byte[1 << 16];
            long best = 0;
            for (var attempt = 1; ; attempt++)
            {
                try
                {
                    using var req = new HttpRequestMessage(HttpMethod.Get, tool.Url);
                    if (file.Position > 0 && etag is { IsWeak: false })
                    {
                        req.Headers.Range = new RangeHeaderValue(file.Position, null);
                        req.Headers.IfRange = new RangeConditionHeaderValue(etag);
                    }
                    using var stall = CancellationTokenSource.CreateLinkedTokenSource(ct);
                    stall.CancelAfter(StallTimeout);
                    using var resp = await http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, stall.Token);
                    EnsureOk(resp);
                    if (resp.StatusCode != HttpStatusCode.PartialContent || resp.Content.Headers.ContentRange?.From != file.Position)
                    {
                        if (resp.StatusCode == HttpStatusCode.PartialContent)
                            throw new HttpRequestException("Máy chủ trả sai đoạn file");
                        file.SetLength(0);
                        file.Position = 0;
                    }
                    etag = resp.Headers.ETag;
                    var length = resp.Content.Headers.ContentLength;
                    var total = length is > 0 ? file.Position + length.Value : tool.ApproxBytes;
                    if (total > MaxAssetBytes)
                        throw new VideoToolException($"Gói {tool.Name} lớn bất thường nên đã dừng. Thử lại sau ít phút.");
                    using var body = await resp.Content.ReadAsStreamAsync(stall.Token);
                    while (true)
                    {
                        stall.CancelAfter(StallTimeout);
                        var read = await body.ReadAsync(buffer, stall.Token);
                        if (read == 0)
                            break;
                        try
                        {
                            await file.WriteAsync(buffer.AsMemory(0, read), ct);
                        }
                        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                        {
                            throw DiskError(ex);
                        }
                        if (file.Position > MaxAssetBytes)
                            throw new VideoToolException($"Gói {tool.Name} lớn bất thường nên đã dừng. Thử lại sau ít phút.");
                        progress(file.Position, total);
                    }
                    if (length is > 0 && file.Position < total)
                        throw new HttpRequestException("Kết nối đứt giữa chừng");
                    try
                    {
                        await file.FlushAsync(ct);
                    }
                    catch (IOException ex)
                    {
                        throw DiskError(ex);
                    }
                    return;
                }
                catch (Exception ex) when (IsNetworkError(ex, ct))
                {
                    // Mạng chập chờn mà vẫn tải thêm được thì không tính là một lần hỏng.
                    if (file.Position > best + 1_000_000)
                        attempt = 1;
                    best = Math.Max(best, file.Position);
                    if (attempt >= Attempts)
                        throw NetworkError(ex);
                    await Task.Delay(TimeSpan.FromSeconds(attempt), ct);
                }
            }
        }
    }

    static void EnsureOk(HttpResponseMessage resp)
    {
        if (resp.RequestMessage?.RequestUri?.Scheme != Uri.UriSchemeHttps)
            throw new VideoToolException("Nơi tải không dùng https nên đã dừng, không cài.");
        resp.EnsureSuccessStatusCode();
    }

    static bool IsNetworkError(Exception ex, CancellationToken ct) =>
        !ct.IsCancellationRequested && ex is HttpRequestException or IOException or OperationCanceledException;

    static VideoToolException NetworkError(Exception ex) => ex is HttpRequestException { StatusCode: { } code }
        ? new($"Trang phát hành công cụ (github.com) đang báo lỗi {(int)code}. Chờ ít phút rồi bấm Tải video lại.", ex)
        : new("Không tải được công cụ vì mất mạng hoặc mạng đang chặn github.com. Kiểm tra mạng rồi bấm Tải video lại.", ex);

    static VideoToolException DiskError(Exception ex) =>
        new("Không ghi được công cụ vào ổ đĩa (ổ đầy hoặc bị phần mềm khác chặn). Kiểm tra rồi bấm Tải video lại.", ex);

    static VideoToolException Blocked(VideoTool tool, Exception ex) =>
        new($"{tool.Name} vừa tải xong đã bị chặn, thường là do phần mềm diệt virus. Cho phép {tool.Exe} rồi bấm Tải video lại.", ex);

    static void CheckDiskSpace()
    {
        long free;
        try
        {
            free = new DriveInfo(Path.GetPathRoot(Path.GetFullPath(Root))!).AvailableFreeSpace;
        }
        catch
        {
            return; // ổ mạng hoặc ổ lạ: không đo được thì cứ thử
        }
        if (free < NeededDiskBytes)
            throw new VideoToolException($"Ổ đĩa chỉ còn trống {free / 1024 / 1024} MB, cần khoảng {NeededDiskBytes / 1024 / 1024} MB để cài công cụ tải video.");
    }

    /// <summary>Dọn phần tải dở nếu lần trước trình duyệt bị tắt ngang.</summary>
    static void CleanStaging()
    {
        try
        {
            if (Directory.Exists(Root))
                foreach (var d in Directory.GetDirectories(Root, ".tam-*"))
                    Directory.Delete(d, true);
        }
        catch
        {
        }
    }

    static async Task<string> HashAsync(string path, CancellationToken ct)
    {
        await using var fs = File.OpenRead(path);
        return Convert.ToHexString(await SHA256.HashDataAsync(fs, ct));
    }

    static void TryDelete(string path)
    {
        try { File.Delete(path); } catch { }
    }

    public static HttpClient CreateClient()
    {
        var http = new HttpClient(TestHandler?.Invoke() ?? new HttpClientHandler()) { Timeout = Timeout.InfiniteTimeSpan };
        http.DefaultRequestHeaders.UserAgent.ParseAdd($"HDBrowser/{App.VersionText}");
        return http;
    }
}
