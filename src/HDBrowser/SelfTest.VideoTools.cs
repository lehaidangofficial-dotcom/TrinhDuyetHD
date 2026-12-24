using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Windows;

namespace HDBrowser;

/// <summary>Nút Tải video trên máy chưa có công cụ nào: hỏi, tự cài, tải tiếp, và các trường hợp hỏng.</summary>
public sealed partial class SelfTest
{
    async Task TestVideoTools()
    {
        Log($"  công cụ sẵn có trên máy này: yt-dlp={VideoDownloader.FindYtDlp() ?? "(không)"} ffmpeg={VideoDownloader.FindFfmpeg() ?? "(không)"} deno={VideoDownloader.FindDeno() ?? "(không)"}");
        // Tên thư mục có dấu và khoảng trắng: nhiều máy khách đặt tên Windows bằng tiếng Việt.
        var root = Path.Combine(Path.GetTempPath(), "hd công cụ Đặng " + Guid.NewGuid().ToString("N")[..8]);
        var scan = App.Settings.ScanDownloads;
        VideoTools.TestRoot = root;
        VideoTools.TestIgnoreSystem = true;
        VideoDownloader.ForgetTools();
        try
        {
            await TestVideoToolFailures(root);
            await TestVideoToolInstall(root);
        }
        finally
        {
            App.Settings.ScanDownloads = scan;
            VideoTools.TestHandler = null;
            VideoTools.TestRoot = null;
            VideoTools.TestIgnoreSystem = false;
            VideoToolsWindow.TestAnswer = null;
            VideoDownloader.ForgetTools();
            try { if (Directory.Exists(root)) Directory.Delete(root, true); } catch { }
        }
    }

    static bool NoLeftovers(string root) =>
        !Directory.Exists(root) || Directory.GetFileSystemEntries(root, ".tam-*").Length == 0;

    /// <summary>Mạng giả, không tải gì thật.</summary>
    async Task TestVideoToolFailures(string root)
    {
        Check("Máy trống: nhận ra thiếu đủ 3 công cụ", VideoTools.Missing().Count == 3, string.Join(", ", VideoTools.Missing().Select(t => t.Name)));
        Check("Đọc mã kiểm tra: đúng dòng của đúng file",
            VideoTools.ParseChecksum(new string('a', 64) + "  yt-dlp\r\n" + new string('b', 64) + "  yt-dlp.exe\n", "yt-dlp.exe", false) == new string('b', 64) &&
            VideoTools.ParseChecksum(new string('a', 64) + "  yt-dlp\n", "yt-dlp.exe", false) == null &&
            VideoTools.ParseChecksum("\nAlgorithm : SHA256\nHash      : " + new string('C', 64) + "\nPath      : C:\\a\\deno.zip\n", "deno.zip", true) == new string('C', 64));

        // Hộp hỏi thật, chụp cả hai giao diện.
        foreach (var dark in new[] { true, false })
        {
            App.ApplyTheme(dark);
            var ask = new VideoToolsWindow(VideoTools.Missing(), false) { Owner = w };
            ask.Show();
            await Task.Delay(700);
            await Shot(dark ? "12-hoi-cai-cong-cu-toi" : "12-hoi-cai-cong-cu-sang", ask);
            ask.Close();
        }
        App.ApplyTheme(App.Settings.DarkTheme);

        // Bấm "Để sau": không tải gì, không tạo lượt tải.
        var asked = 0;
        VideoTools.TestHandler = () => throw new InvalidOperationException("không được lên mạng");
        VideoToolsWindow.TestAnswer = _ => { asked++; return false; };
        var count = DownloadService.Items.Count;
        VideoDownloader.Start(_server!.Base + "clip/thu.mpd", "Thử", VideoDownloadMode.Mp4_1080, w);
        await Task.Delay(500);
        Check("Bấm Để sau thì không tải gì", asked == 1 && DownloadService.Items.Count == count && !Directory.Exists(root));

        VideoToolsWindow.TestAnswer = _ => true;
        var good = new byte[3_000_000];
        new Random(7).NextBytes(good);

        // Mất mạng.
        var net = new FakeNet(good);
        VideoTools.TestHandler = () => net;
        net.Offline = true;
        var item = await StartVideo("clip/thu.mpd", VideoDownloadMode.Mp4_1080, 60);
        Check("Mất mạng: báo rõ bằng tiếng Việt, không treo", item != null && item.Status.Contains("mất mạng") && !item.CanCancel, item?.Status ?? "không có lượt tải");

        // Máy chủ báo lỗi.
        net = new FakeNet(good) { Status = HttpStatusCode.ServiceUnavailable };
        item = await StartVideo("clip/thu.mpd", VideoDownloadMode.Mp4_1080, 60);
        Check("GitHub báo lỗi 503: nói đúng lý do", item?.Status.Contains("503") == true, item?.Status ?? "không có lượt tải");

        // File bị sửa: không khớp mã kiểm tra.
        net = new FakeNet(good) { Corrupt = true };
        item = await StartVideo("clip/thu.mpd", VideoDownloadMode.Mp4_1080, 60);
        Check("File sai mã kiểm tra: bỏ, không cài", item?.Status.Contains("không khớp mã kiểm tra") == true && VideoTools.Installed(VideoTools.YtDlp) == null && NoLeftovers(root),
            item?.Status ?? "không có lượt tải");

        // Đứt giữa chừng: tải nối tiếp phần đã có.
        net = new FakeNet(good) { CutAt = 1_200_000 };
        using (var http = VideoTools.CreateClient())
            await VideoTools.InstallOneAsync(http, VideoTools.YtDlp, (_, _) => { }, CancellationToken.None);
        var exe = VideoTools.Installed(VideoTools.YtDlp);
        Check("Mạng đứt giữa chừng: tải nối tiếp rồi cài được", exe != null && new FileInfo(exe).Length == good.Length && net.Resumed == 1 && NoLeftovers(root),
            $"nối tiếp {net.Resumed} lần, {net.Gets} lần gọi");

        // Có bản mới: quá hạn kiểm tra thì tự thay, chưa tới hạn thì không lên mạng.
        VideoDownloader.ForgetTools();
        var newer = new byte[2_000_000];
        new Random(9).NextBytes(newer);
        net = new FakeNet(newer);
        await VideoTools.RefreshAsync((_, _) => { }, Log, CancellationToken.None);
        var quiet = net.Gets == 0;
        File.SetLastWriteTimeUtc(Path.Combine(root, "yt-dlp", "nguon.sha256"), DateTime.UtcNow.AddDays(-10));
        await VideoTools.RefreshAsync((_, _) => { }, Log, CancellationToken.None);
        Check("yt-dlp tự cài: quá hạn thì tự lên bản mới, chưa tới hạn thì không hỏi mạng", quiet && new FileInfo(exe!).Length == newer.Length);
        File.SetLastWriteTimeUtc(Path.Combine(root, "yt-dlp", "nguon.sha256"), DateTime.UtcNow.AddDays(-10));
        net = new FakeNet(newer) { Offline = true };
        await VideoTools.RefreshAsync((_, _) => { }, _ => { }, CancellationToken.None);
        Check("Hỏi bản mới mà mất mạng: vẫn giữ bản đang có", File.Exists(exe) && new FileInfo(exe!).Length == newer.Length);
        Directory.Delete(root, true);
        VideoDownloader.ForgetTools();

        // Huỷ giữa chừng.
        net = new FakeNet(good) { Slow = true };
        count = DownloadService.Items.Count;
        VideoDownloader.Start(_server.Base + "clip/thu.mpd", "Thử", VideoDownloadMode.Mp4_1080, w);
        await WaitUntil(() => DownloadService.Items.Count > count && DownloadService.Items[0].Status.Contains("MB"), 20);
        item = DownloadService.Items[0];
        item.CancelAction?.Invoke();
        await WaitUntil(() => !VideoTools.Busy, 20);
        await Task.Delay(500);
        Check("Bấm Huỷ khi đang cài: dừng và dọn sạch", !VideoTools.Busy && item.Status.Contains("huỷ") && NoLeftovers(root) && VideoTools.Installed(VideoTools.YtDlp) == null, item.Status);
        VideoTools.TestHandler = null;
    }

    /// <summary>Cài thật từ GitHub trên máy trống rồi tải tiếp video đã chọn.</summary>
    async Task TestVideoToolInstall(string root)
    {
        App.Settings.ScanDownloads = false;
        var asked = 0;
        VideoToolsWindow.TestAnswer = _ => { asked++; return true; };
        VideoDownloader.ForgetTools();
        _server!.MediaDir = Path.Combine(root, "phim-thu");

        // Lượt đầu: bấm Tải video một lần, trình duyệt cài đủ công cụ rồi tự tải tiếp (video do bài thử dựng ngay khi có ffmpeg).
        var watch = Stopwatch.StartNew();
        var count = DownloadService.Items.Count;
        _server.OnMediaRequest = () => MakeClip(_server.MediaDir);
        VideoDownloader.Start(_server.Base + "clip/thu.mpd", "Video thử", VideoDownloadMode.Mp4_1080, w);
        var item = DownloadService.Items[0];
        await WaitUntil(() => item.Status.Contains("MB") || Final(item), 60);
        DownloadsWindow.ShowFor(w);
        foreach (Window win in Application.Current.Windows)
            if (win is DownloadsWindow d)
            {
                await Shot("13-dang-cai-cong-cu", d);
                d.Close();
            }
        // Bấm tải video thứ hai khi đang cài: không hỏi lại.
        VideoDownloader.Start(_server.Base + "clip/thu.mpd", "Video thử", VideoDownloadMode.Audio_Mp3, w);
        var mp3 = DownloadService.Items[0];
        await WaitUntil(() => VideoTools.Missing().Count == 0 || Final(item), 600);
        Log($"  cài xong sau {watch.Elapsed.TotalSeconds:0} giây");
        Check("Tự cài đủ yt-dlp, ffmpeg, deno từ trang phát hành thật", VideoTools.Missing().Count == 0,
            string.Join("; ", new[] { VideoTools.YtDlp, VideoTools.Ffmpeg, VideoTools.Deno }.Select(t => $"{t.Name}: {VideoTools.Installed(t) ?? "thiếu"}")) + " | " + item.Status);
        await WaitUntil(() => Final(item) && Final(mp3), 240);
        Check("Cài xong tự tải tiếp video đang chọn, không phải bấm lại", item.CanOpen && item.FilePath?.EndsWith(".mp4") == true && File.Exists(item.FilePath), $"{item.Status} · {item.FilePath}");
        Check("Lượt tải thứ hai bấm lúc đang cài: chờ chung, ra MP3", mp3.CanOpen && mp3.FilePath?.EndsWith(".mp3") == true, $"{mp3.Status} · {mp3.FilePath}");
        Check("Chỉ hỏi người dùng một lần", asked == 1, asked + " lần");
        if (VideoTools.Missing().Count > 0)
            return;

        var (_, yt) = await RunTool(VideoDownloader.FindYtDlp()!, "--version");
        var (_, ff) = await RunTool(VideoDownloader.FindFfmpeg()!, "-version");
        var (_, de) = await RunTool(VideoDownloader.FindDeno()!, "--version");
        Check("Ba công cụ vừa cài chạy được", yt.StartsWith("20") && ff.StartsWith("ffmpeg version") && de.StartsWith("deno 2"),
            $"yt-dlp {yt.Split('\n')[0].Trim()} · {ff.Split('\n')[0].Trim()} · {de.Split('\n')[0].Trim()}");
        var (_, debug) = await RunTool(VideoDownloader.FindYtDlp()!, "--no-config", "-v", "--js-runtimes", "deno:" + VideoDownloader.FindDeno());
        var runtime = debug.Split('\n').FirstOrDefault(l => l.Contains("JS runtimes"))?.Trim() ?? "";
        Check("yt-dlp nhận ra deno vừa cài (để đọc YouTube)", runtime.Contains("deno-"), runtime);
        if (item.FilePath != null && File.Exists(item.FilePath))
        {
            var probe = Path.Combine(Path.GetDirectoryName(VideoDownloader.FindFfmpeg()!)!, "ffprobe.exe");
            var (_, streams) = await RunTool(probe, "-v", "error", "-show_entries", "stream=codec_type,height", "-of", "csv=p=0", item.FilePath);
            Check("Video HD tải về có cả hình lẫn tiếng (đã ghép)", streams.Contains("video,1080") && streams.Contains("audio"), streams.Replace("\r", "").Replace("\n", " "));
        }
        Check("Không để lại file tạm", NoLeftovers(root));

        // Lần sau: không hỏi, không cài lại, không lên mạng tải công cụ.
        foreach (var f in new[] { item.FilePath, mp3.FilePath })
            if (f != null && File.Exists(f))
                File.Delete(f);
        VideoTools.TestHandler = () => throw new InvalidOperationException("không được lên mạng");
        var again = await StartVideo("clip/thu.mpd", VideoDownloadMode.Mp4_Best, 120);
        Check("Bấm tải lần sau: chạy ngay, không hỏi lại", asked == 1 && again?.CanOpen == true, again?.Status ?? "không có lượt tải");
        if (again?.FilePath != null && File.Exists(again.FilePath))
            File.Delete(again.FilePath);
        VideoTools.TestHandler = null;

        // Bản thật vừa cài phải khớp mã đang công bố (so mã, không tải lại).
        var stamp = Path.Combine(root, "yt-dlp", "nguon.sha256");
        File.SetLastWriteTimeUtc(stamp, DateTime.UtcNow.AddDays(-10));
        var statuses = new List<string>();
        await VideoTools.RefreshAsync((t, _) => statuses.Add(t), Log, CancellationToken.None);
        Check("Hỏi bản mới thật trên GitHub: đang mới nhất thì không tải lại", statuses.Count == 1 && File.GetLastWriteTimeUtc(stamp) > DateTime.UtcNow.AddDays(-1), string.Join(" | ", statuses));

        // YouTube hay chặn máy chủ đám mây: chỉ ghi lại, không tính đạt/lỗi.
        count = DownloadService.Items.Count;
        VideoDownloader.Start("https://www.youtube.com/watch?v=aqz-KE-bpKQ", "Big Buck Bunny", VideoDownloadMode.Audio_Mp3, w);
        var ytItem = DownloadService.Items[0];
        await WaitUntil(() => Final(ytItem), 150);
        Log($"  (YouTube thật, chỉ ghi lại) {ytItem.Status}");
        if (!Final(ytItem))
            ytItem.CancelAction?.Invoke();
        if (ytItem.FilePath != null && File.Exists(ytItem.FilePath))
            File.Delete(ytItem.FilePath);
        await Task.Delay(1500);
        try
        {
            foreach (var line in File.ReadAllLines(Path.Combine(AppSettings.DataDir, "video-download.log"), Encoding.UTF8).TakeLast(25))
                Log("    " + (line.Length > 260 ? line[..260] + "…" : line));
        }
        catch { }
    }

    async Task<DownloadItem?> StartVideo(string path, VideoDownloadMode mode, int seconds)
    {
        var count = DownloadService.Items.Count;
        VideoDownloader.Start(_server!.Base + path, "Video thử", mode, w);
        if (DownloadService.Items.Count == count)
            return null;
        var item = DownloadService.Items[0];
        await WaitUntil(() => Final(item) && item.Finalized, seconds);
        return item;
    }

    /// <summary>Dựng video thử 1080p có hình và tiếng tách rời (như YouTube) bằng ffmpeg vừa cài.</summary>
    static void MakeClip(string dir)
    {
        lock (typeof(FakeNet))
        {
            if (File.Exists(Path.Combine(dir, "thu.mpd")))
                return;
            Directory.CreateDirectory(dir);
            var psi = new ProcessStartInfo(VideoDownloader.FindFfmpeg()!) { CreateNoWindow = true, UseShellExecute = false, WorkingDirectory = dir };
            foreach (var a in "-v error -nostdin -f lavfi -i testsrc2=s=1920x1080:r=25 -f lavfi -i sine=f=440:r=44100 -t 4 -map 0:v -map 1:a -c:v libx264 -preset ultrafast -pix_fmt yuv420p -g 25 -c:a aac -b:a 128k -f dash -seg_duration 2 thu.mpd".Split(' '))
                psi.ArgumentList.Add(a);
            using var p = Process.Start(psi)!;
            if (!p.WaitForExit(60_000))
                p.Kill(true);
        }
    }

    static async Task<(int Code, string Output)> RunTool(string exe, params string[] args)
    {
        try
        {
            var psi = new ProcessStartInfo(exe) { CreateNoWindow = true, UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true, StandardOutputEncoding = Encoding.UTF8, StandardErrorEncoding = Encoding.UTF8 };
            foreach (var a in args)
                psi.ArgumentList.Add(a);
            using var p = Process.Start(psi)!;
            var error = p.StandardError.ReadToEndAsync();
            var text = await p.StandardOutput.ReadToEndAsync();
            await p.WaitForExitAsync();
            return (p.ExitCode, text + await error);
        }
        catch (Exception ex)
        {
            return (-1, "không chạy được: " + ex.Message);
        }
    }

    /// <summary>Trang phát hành giả: mất mạng, báo lỗi, đứt giữa chừng, file bị sửa, mạng chậm.</summary>
    sealed class FakeNet(byte[] content) : HttpMessageHandler
    {
        public bool Offline, Corrupt, Slow;
        public HttpStatusCode Status = HttpStatusCode.OK;
        public int CutAt, Resumed, Gets;

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage req, CancellationToken ct)
        {
            Gets++;
            if (Offline)
                throw new HttpRequestException("No such host is known.");
            var resp = new HttpResponseMessage(Status) { RequestMessage = req, Content = new ByteArrayContent([]) };
            if (Status != HttpStatusCode.OK)
                return Task.FromResult(resp);
            var url = req.RequestUri!.AbsoluteUri;
            if (url == VideoTools.YtDlp.ChecksumUrl)
            {
                resp.Content = new StringContent(Convert.ToHexString(SHA256.HashData(content)).ToLowerInvariant() + "  " + VideoTools.YtDlp.Asset + "\n");
                return Task.FromResult(resp);
            }
            var data = content;
            if (Corrupt)
            {
                data = (byte[])content.Clone();
                data[data.Length / 2] ^= 1;
            }
            var from = (int)(req.Headers.Range?.Ranges.FirstOrDefault()?.From ?? 0);
            var end = data.Length;
            if (from > 0)
            {
                Resumed++;
                resp.StatusCode = HttpStatusCode.PartialContent;
            }
            else if (CutAt > 0)
                end = CutAt;
            resp.Content = new StreamContent(new NetStream(data, from, end, cut: end < data.Length, Slow));
            resp.Content.Headers.ContentLength = data.Length - from;
            if (from > 0)
                resp.Content.Headers.ContentRange = new ContentRangeHeaderValue(from, data.Length - 1, data.Length);
            resp.Headers.ETag = new EntityTagHeaderValue("\"thu\"");
            return Task.FromResult(resp);
        }

        /// <summary>HttpClient đóng handler theo mình; bài thử còn đọc số đếm nên không cần làm gì.</summary>
        protected override void Dispose(bool disposing) { }
    }

    sealed class NetStream(byte[] data, int from, int end, bool cut, bool slow) : MemoryStream(data, from, end - from)
    {
        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken ct = default)
        {
            if (slow)
                await Task.Delay(100, ct);
            var n = Read(buffer.Span);
            if (n == 0 && cut)
                throw new IOException("Unable to read data from the transport connection.");
            return n;
        }
    }
}
