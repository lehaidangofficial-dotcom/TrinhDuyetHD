using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using System.Windows;

namespace HDBrowser;

public enum VideoDownloadMode
{
    Mp4_1080,
    Mp4_Best,
    Audio_Mp3,
}

/// <summary>
/// Tải video/âm thanh từ trang hiện tại (ví dụ YouTube) bằng yt-dlp và ffmpeg có trên máy;
/// máy chưa có thì hỏi một lần rồi tự cài (<see cref="VideoTools"/>).
/// Dành cho nội dung người dùng sở hữu hoặc được phép tải.
/// </summary>
public static class VideoDownloader
{
    static string? _cachedYtDlp;
    static string? _cachedFfmpeg;
    static string? _cachedDeno;

    /// <summary>Đã có yt-dlp, người dùng không muốn cài thêm ffmpeg/deno: không hỏi lại trong lần mở này.</summary>
    static bool _declinedExtras;

    public static string? FindYtDlp() => Find(ref _cachedYtDlp, () =>
        FindExecutable("yt-dlp.exe", "yt-dlp.yt-dlp_*", recursive: false) ?? VideoTools.Installed(VideoTools.YtDlp));

    public static string? FindFfmpeg() => Find(ref _cachedFfmpeg, () =>
        FindExecutable("ffmpeg.exe", "yt-dlp.FFmpeg_*", recursive: true) ??
        FindExecutable("ffmpeg.exe", "Gyan.FFmpeg_*", recursive: true) ?? VideoTools.Installed(VideoTools.Ffmpeg));

    public static string? FindDeno() => Find(ref _cachedDeno, () =>
        FindExecutable("deno.exe", "DenoLand.Deno_*", recursive: false) ?? VideoTools.Installed(VideoTools.Deno));

    /// <summary>Nhớ kết quả đã tìm thấy, nhưng tìm lại nếu file đó đã bị xoá.</summary>
    static string? Find(ref string? cached, Func<string?> search) =>
        cached != null && File.Exists(cached) ? cached : cached = search();

    /// <summary>Chỉ dùng khi tự kiểm tra: quên các đường dẫn đã nhớ.</summary>
    public static void ForgetTools() => _cachedYtDlp = _cachedFfmpeg = _cachedDeno = null;

    static string? FindExecutable(string exeName, string wingetPackagePattern, bool recursive)
    {
        if (VideoTools.TestIgnoreSystem)
            return null;
        try
        {
            var pathVar = Environment.GetEnvironmentVariable("PATH") ?? "";
            foreach (var dir in pathVar.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
            {
                try
                {
                    var candidate = Path.Combine(dir.Trim(), exeName);
                    if (File.Exists(candidate))
                        return candidate;
                }
                catch { }
            }

            var localApp = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            var links = Path.Combine(localApp, "Microsoft", "WinGet", "Links", exeName);
            if (File.Exists(links))
                return links;

            var packagesDir = Path.Combine(localApp, "Microsoft", "WinGet", "Packages");
            if (Directory.Exists(packagesDir))
            {
                foreach (var pkg in Directory.GetDirectories(packagesDir, wingetPackagePattern))
                {
                    var found = Directory.GetFiles(pkg, exeName, recursive ? SearchOption.AllDirectories : SearchOption.TopDirectoryOnly)
                        .FirstOrDefault();
                    if (found != null)
                        return found;
                }
            }
        }
        catch { }
        return null;
    }

    public static string ToolStatusText()
    {
        if (FindYtDlp() == null)
            return $"Lần đầu dùng: bấm tải, trình duyệt sẽ hỏi rồi tự cài công cụ (khoảng {VideoTools.Megabytes(VideoTools.Missing().Sum(t => t.ApproxBytes))} MB)";
        var yt = "yt-dlp: sẵn sàng";
        var ff = FindFfmpeg() != null ? "ffmpeg: sẵn sàng" : "ffmpeg: thiếu (sẽ không ghép được HD)";
        return $"{yt} · {ff}";
    }

    public static void Start(string? rawUrl, string? pageTitle, VideoDownloadMode mode, Window owner)
    {
        if (string.IsNullOrWhiteSpace(rawUrl) || rawUrl.Length > 2048 ||
            rawUrl.IndexOfAny(['\r', '\n', '\0']) >= 0 ||
            !Uri.TryCreate(rawUrl, UriKind.Absolute, out var uri) ||
            uri.Scheme is not ("http" or "https"))
        {
            MessageBox.Show(owner, "Hãy mở một trang video (http/https) trước khi bấm tải.",
                "Tải video", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        if (IsNonVideoYouTubePage(uri))
        {
            MessageBox.Show(owner,
                "Bạn đang ở trang chủ hoặc trang danh sách của YouTube.\n\n" +
                "Hãy bấm mở một video cụ thể (trang watch, shorts hoặc live) rồi bấm Tải video lại.",
                "Tải video", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        // Máy chưa đủ công cụ: hỏi một lần, bấm đồng ý là trình duyệt tự cài rồi tải tiếp luôn video này.
        var install = false;
        var missing = VideoTools.Missing();
        if (missing.Count > 0)
        {
            var hasYtDlp = missing.All(t => t != VideoTools.YtDlp);
            if (VideoTools.Busy)
                install = true;
            else if (!hasYtDlp || !_declinedExtras)
            {
                install = VideoToolsWindow.Ask(owner, missing, canSkip: hasYtDlp);
                if (!install && !hasYtDlp)
                    return;
                _declinedExtras = !install;
            }
        }

        var modeLabel = mode switch
        {
            VideoDownloadMode.Audio_Mp3 => "MP3",
            VideoDownloadMode.Mp4_Best => "MP4 gốc",
            _ => "MP4 1080p",
        };
        var displayTitle = string.IsNullOrWhiteSpace(pageTitle) ? uri.Host : pageTitle.Trim();
        if (displayTitle.Length > 100)
            displayTitle = displayTitle[..100] + "…";
        // Bỏ hậu tố " - YouTube" cho gọn.
        if (displayTitle.EndsWith(" - YouTube", StringComparison.OrdinalIgnoreCase))
            displayTitle = displayTitle[..^10].Trim();

        var cts = new CancellationTokenSource();
        var item = new DownloadItem
        {
            Name = $"[{modeLabel}] {displayTitle}",
            Url = uri.AbsoluteUri,
            Status = install ? "Đang chuẩn bị cài công cụ tải video…" : "Đang lấy thông tin video…",
            Progress = 0,
        };
        item.CancelAction = () =>
        {
            if (item.Finalized)
                return;
            item.Finalized = true;
            item.CanCancel = false;
            item.Progress = 0;
            item.Status = "Đã huỷ tải video";
            try { cts.Cancel(); } catch { }
        };
        item.CanCancel = true;

        var dispatcher = Application.Current.Dispatcher;
        dispatcher.Invoke(() => DownloadService.AddExternalItem(item));

        WriteLog($"=== QUEUE {uri.AbsoluteUri} mode={mode} install={install} missing={string.Join(",", missing.Select(t => t.Id))}");

        // Không truy cập đối tượng WebView2 (core) bên trong Task.Run vì nó thuộc luồng giao diện (STA).
        _ = Task.Run(async () =>
            {
                if (await PrepareToolsAsync(install, item, cts))
                    await RunAsync(FindYtDlp()!, uri.AbsoluteUri, mode, item, cts);
            })
            .ContinueWith(t =>
            {
                var ex = t.Exception?.GetBaseException();
                WriteLog("FATAL: " + (ex?.ToString() ?? "Unknown background failure"));
                if (item.Finalized)
                    return;
                item.Finalized = true;
                dispatcher.InvokeAsync(() =>
                {
                    item.CanCancel = false;
                    item.Progress = 0;
                    item.Status = "Lỗi tải video: " + (ex?.Message ?? "Lỗi không xác định");
                });
            }, TaskContinuationOptions.OnlyOnFaulted);
    }

    /// <summary>Cài công cụ còn thiếu (nếu người dùng đã đồng ý) và giữ bản do trình duyệt cài luôn mới.</summary>
    static async Task<bool> PrepareToolsAsync(bool install, DownloadItem item, CancellationTokenSource cts)
    {
        var dispatcher = Application.Current.Dispatcher;
        long lastTick = 0;
        var lastStatus = "";

        void Report(string status, double progress)
        {
            var now = Environment.TickCount64;
            if (status == lastStatus || (now - lastTick < 100 && progress is > 0 and < 1))
                return;
            lastTick = now;
            lastStatus = status;
            dispatcher.InvokeAsync(() =>
            {
                if (item.Finalized)
                    return;
                item.Progress = progress;
                item.Status = status;
            });
        }

        string error;
        try
        {
            if (install)
            {
                await VideoTools.InstallMissingAsync(Report, cts.Token);
                WriteLog($"Đã cài công cụ: yt={FindYtDlp()} ff={FindFfmpeg()} deno={FindDeno()}");
            }
            else
                await VideoTools.RefreshAsync(Report, WriteLog, cts.Token);
            cts.Token.ThrowIfCancellationRequested();
            if (FindYtDlp() != null)
            {
                Report("Đang lấy thông tin video…", 0);
                return true;
            }
            error = "không tìm thấy yt-dlp.";
        }
        catch (OperationCanceledException) when (cts.IsCancellationRequested)
        {
            WriteLog("Người dùng huỷ khi đang cài công cụ");
            error = "đã huỷ.";
        }
        catch (Exception ex)
        {
            WriteLog("Cài công cụ lỗi: " + ex);
            error = ex is VideoToolException ? ex.Message : "Lỗi không xác định: " + ex.Message;
        }

        if (!item.Finalized)
        {
            item.Finalized = true;
            await dispatcher.InvokeAsync(() =>
            {
                item.CanCancel = false;
                item.Progress = 0;
                item.Status = "Chưa cài được công cụ tải video. " + error;
            });
        }
        cts.Dispose();
        return false;
    }

    static async Task RunAsync(string ytDlp, string url, VideoDownloadMode mode, DownloadItem item, CancellationTokenSource cts)
    {
        var outDir = DownloadService.DownloadsFolder;
        var outRoot = Path.GetFullPath(outDir);
        var outPrefix = outRoot.EndsWith(Path.DirectorySeparatorChar) ? outRoot : outRoot + Path.DirectorySeparatorChar;
        var resultFile = Path.Combine(Path.GetTempPath(), $"hd-yt-result-{Guid.NewGuid():N}.txt");
        var ffmpeg = FindFfmpeg();
        var deno = FindDeno();

        var psi = new ProcessStartInfo(ytDlp)
        {
            CreateNoWindow = true,
            UseShellExecute = false,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
            WorkingDirectory = outRoot,
        };
        psi.Environment["PYTHONUTF8"] = "1";
        psi.Environment["PYTHONIOENCODING"] = "utf-8";

        var pathParts = new List<string>();
        if (deno != null && Path.GetDirectoryName(deno) is { } denoDir)
            pathParts.Add(denoDir);
        if (ffmpeg != null && Path.GetDirectoryName(ffmpeg) is { } ffDir)
            pathParts.Add(ffDir);
        if (pathParts.Count > 0)
        {
            var curPath = Environment.GetEnvironmentVariable("PATH") ?? "";
            psi.Environment["PATH"] = string.Join(Path.PathSeparator, pathParts) + Path.PathSeparator + curPath;
        }

        string[] commonArgs =
        [
            "--no-config",
            "--no-exec",
            "--no-playlist",
            "--no-overwrites",
            "--no-simulate",
            "--no-quiet",
            "--no-color",
            "--encoding", "utf-8",
            "--windows-filenames",
            "--concurrent-fragments", "16",
            "--socket-timeout", "15",
            "--retries", "3",
            "--fragment-retries", "3",
            "--extractor-retries", "2",
            "--newline",
            "--progress",
            "--progress-template", "download:HDPROG:%(progress._percent_str)s|%(progress._speed_str)s|%(progress._eta_str)s",
            "--print", "after_move:HDFILE:%(filepath)s",
            "--print-to-file", "after_move:%(filepath)s", resultFile,
            "-P", outRoot,
            "-o", "%(title).120B [%(id)s].%(ext)s",
        ];
        foreach (var a in commonArgs)
            psi.ArgumentList.Add(a);

        if (ffmpeg != null && Path.GetDirectoryName(ffmpeg) is { } ffmpegDir)
        {
            psi.ArgumentList.Add("--ffmpeg-location");
            psi.ArgumentList.Add(ffmpegDir);
        }
        if (deno != null)
        {
            psi.ArgumentList.Add("--js-runtimes");
            psi.ArgumentList.Add($"deno:{deno}");
        }

        switch (mode)
        {
            case VideoDownloadMode.Audio_Mp3:
                psi.ArgumentList.Add("-x");
                psi.ArgumentList.Add("--audio-format");
                psi.ArgumentList.Add("mp3");
                psi.ArgumentList.Add("--audio-quality");
                psi.ArgumentList.Add("0");
                break;
            case VideoDownloadMode.Mp4_Best:
                psi.ArgumentList.Add("-f");
                psi.ArgumentList.Add("bv*[ext=mp4]+ba[ext=m4a]/b[ext=mp4]/bv*+ba/b");
                psi.ArgumentList.Add("--merge-output-format");
                psi.ArgumentList.Add("mp4");
                break;
            default:
                psi.ArgumentList.Add("-f");
                psi.ArgumentList.Add("bv*[ext=mp4][height<=1080]+ba[ext=m4a]/bv*[ext=mp4][width<=1080]+ba[ext=m4a]/b[ext=mp4][height<=1080]/b[ext=mp4][width<=1080]/bv*[height<=1080]+ba/bv*[width<=1080]+ba/b[height<=1080]/b[width<=1080]/b");
                psi.ArgumentList.Add("--merge-output-format");
                psi.ArgumentList.Add("mp4");
                break;
        }

        // Luôn đặt "--" trước URL để URL không bao giờ bị hiểu nhầm là tham số dòng lệnh.
        psi.ArgumentList.Add("--");
        psi.ArgumentList.Add(url);

        string? finalFile = null;
        string? existingFile = null;
        string? lastError = null;
        string? lastWarning = null;
        var hasProgress = false;
        long lastUiProgressTick = 0;
        var startedAt = DateTime.UtcNow;
        var lastLineAt = startedAt;
        var dispatcher = Application.Current.Dispatcher;

        void Update(Action a) => dispatcher.InvokeAsync(a);

        bool ShouldEmitProgress(double pct)
        {
            var now = Environment.TickCount64;
            if (pct >= 0.999 || lastUiProgressTick == 0 || now - lastUiProgressTick >= 100)
            {
                lastUiProgressTick = now;
                return true;
            }
            return false;
        }

        WriteLog($"=== START {url} mode={mode} yt={ytDlp} ff={ffmpeg ?? "(none)"} deno={deno ?? "(none)"}");

        try
        {
            using var proc = Process.Start(psi);
            if (proc == null)
            {
                item.Finalized = true;
                Update(() =>
                {
                    item.CanCancel = false;
                    item.Status = "Không chạy được yt-dlp.";
                });
                return;
            }

            // Đóng stdin ngay để yt-dlp/ffmpeg/deno không bao giờ treo chờ nhập phím.
            try { proc.StandardInput.Close(); } catch { }

            using var reg = cts.Token.Register(() =>
            {
                try
                {
                    if (!proc.HasExited)
                        proc.Kill(true);
                }
                catch { }
            });

            var pctRegex = new Regex(@"(\d+(?:\.\d+)?)\s*%", RegexOptions.Compiled);
            var rawProgressRegex = new Regex(@"^\[download\]\s+(\d+(?:\.\d+)?)%\s+of\s+\S+(?:\s+at\s+(\S+))?(?:\s+ETA\s+(\S+))?", RegexOptions.Compiled | RegexOptions.IgnoreCase);
            var alreadyRegex = new Regex(@"^\[download\]\s+(.+?)\s+has already been downloaded", RegexOptions.Compiled | RegexOptions.IgnoreCase);
            var sleepRegex = new Regex(@"^\[download\]\s+Sleeping\s+(\d+(?:\.\d+)?)\s+seconds", RegexOptions.Compiled | RegexOptions.IgnoreCase);

            using var watchCts = CancellationTokenSource.CreateLinkedTokenSource(cts.Token);
            var watchTask = Task.Run(async () =>
            {
                try
                {
                    while (!watchCts.IsCancellationRequested && !item.Finalized && !hasProgress)
                    {
                        await Task.Delay(5000, watchCts.Token);
                        if (hasProgress || item.Finalized)
                            break;
                        var totalSec = (int)(DateTime.UtcNow - startedAt).TotalSeconds;
                        var idleSec = (int)(DateTime.UtcNow - lastLineAt).TotalSeconds;
                        if (totalSec >= 15)
                        {
                            var msg = idleSec >= 10
                                ? $"Đang chờ phản hồi máy chủ video ({totalSec} giây)… có thể bấm Huỷ để thử lại"
                                : $"Đang lấy thông tin video ({totalSec} giây)…";
                            Update(() =>
                            {
                                if (!item.Finalized && !hasProgress)
                                    item.Status = msg;
                            });
                        }
                    }
                }
                catch (OperationCanceledException) { }
            });

            var outTask = Task.Run(async () =>
            {
                string? line;
                while ((line = await proc.StandardOutput.ReadLineAsync()) != null)
                {
                    lastLineAt = DateTime.UtcNow;
                    if (!line.StartsWith("HDPROG:", StringComparison.Ordinal))
                        WriteLog("OUT: " + line);
                    if (item.Finalized)
                        continue;
                    if (line.StartsWith("HDPROG:", StringComparison.Ordinal))
                    {
                        hasProgress = true;
                        var parts = line[7..].Split('|');
                        var pctStr = parts.Length > 0 ? parts[0].Trim() : "";
                        var speed = parts.Length > 1 ? parts[1].Trim() : "";
                        var eta = parts.Length > 2 ? parts[2].Trim() : "";
                        var m = pctRegex.Match(pctStr);
                        var pct = m.Success && double.TryParse(m.Groups[1].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out var v)
                            ? Math.Clamp(v / 100.0, 0, 1)
                            : item.Progress;
                        if (!ShouldEmitProgress(pct))
                            continue;
                        var status = $"Đang tải… {pctStr}";
                        if (!string.IsNullOrWhiteSpace(speed) && !speed.Equals("Unknown", StringComparison.OrdinalIgnoreCase) && !speed.StartsWith("Unknown ", StringComparison.OrdinalIgnoreCase) && speed != "NA")
                            status += $" · {speed}";
                        if (!string.IsNullOrWhiteSpace(eta) && !eta.Equals("Unknown", StringComparison.OrdinalIgnoreCase) && eta != "NA")
                            status += $" · còn {eta}";
                        Update(() =>
                        {
                            if (!item.Finalized)
                            {
                                item.Progress = pct;
                                item.Status = status;
                            }
                        });
                    }
                    else if (line.StartsWith("HDFILE:", StringComparison.Ordinal))
                    {
                        finalFile = line[7..].Trim();
                    }
                    else if (rawProgressRegex.Match(line) is { Success: true } rm)
                    {
                        hasProgress = true;
                        var pctStr = rm.Groups[1].Value + "%";
                        var pct = double.TryParse(rm.Groups[1].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out var rv)
                            ? Math.Clamp(rv / 100.0, 0, 1)
                            : item.Progress;
                        if (!ShouldEmitProgress(pct))
                            continue;
                        var status = $"Đang tải… {pctStr}";
                        if (rm.Groups[2].Success && !string.IsNullOrWhiteSpace(rm.Groups[2].Value))
                            status += $" · {rm.Groups[2].Value}";
                        if (rm.Groups[3].Success && !string.IsNullOrWhiteSpace(rm.Groups[3].Value))
                            status += $" · còn {rm.Groups[3].Value}";
                        Update(() =>
                        {
                            if (!item.Finalized)
                            {
                                item.Progress = pct;
                                item.Status = status;
                            }
                        });
                    }
                    else if (sleepRegex.Match(line) is { Success: true } sm)
                    {
                        var secText = sm.Groups[1].Value.EndsWith(".00", StringComparison.Ordinal)
                            ? sm.Groups[1].Value[..^3]
                            : sm.Groups[1].Value;
                        Update(() =>
                        {
                            if (!item.Finalized)
                                item.Status = $"YouTube yêu cầu chờ {secText} giây trước khi tải…";
                        });
                    }
                    else if (alreadyRegex.Match(line) is { Success: true } am)
                    {
                        hasProgress = true;
                        existingFile = am.Groups[1].Value.Trim();
                        Update(() =>
                        {
                            if (!item.Finalized)
                            {
                                item.Progress = 1;
                                item.Status = "Video này đã có sẵn trong thư mục Tải xuống";
                            }
                        });
                    }
                    else if (line.Contains("[Merger]", StringComparison.OrdinalIgnoreCase) ||
                             line.Contains("[ExtractAudio]", StringComparison.OrdinalIgnoreCase) ||
                             line.Contains("[Fixup", StringComparison.OrdinalIgnoreCase))
                    {
                        hasProgress = true;
                        Update(() =>
                        {
                            if (!item.Finalized)
                                item.Status = "Đang ghép hình và âm thanh…";
                        });
                    }
                    else if (line.StartsWith("[download] Destination:", StringComparison.OrdinalIgnoreCase))
                    {
                        hasProgress = true;
                        Update(() =>
                        {
                            if (!item.Finalized)
                                item.Status = "Đang bắt đầu tải dữ liệu…";
                        });
                    }
                    else if (line.StartsWith("[info]", StringComparison.OrdinalIgnoreCase))
                    {
                        Update(() =>
                        {
                            if (!item.Finalized && !hasProgress)
                                item.Status = "Đã lấy thông tin, đang chuẩn bị tải…";
                        });
                    }
                    else if (line.Contains("Solving JS challenges", StringComparison.OrdinalIgnoreCase))
                    {
                        Update(() =>
                        {
                            if (!item.Finalized && !hasProgress)
                                item.Status = "Đang giải mã luồng video (deno)…";
                        });
                    }
                    else if (line.Contains("Downloading webpage", StringComparison.OrdinalIgnoreCase) ||
                             line.Contains("Extracting URL", StringComparison.OrdinalIgnoreCase))
                    {
                        Update(() =>
                        {
                            if (!item.Finalized && !hasProgress)
                                item.Status = "Đang kết nối tới trang video…";
                        });
                    }
                    else if (line.Contains("Downloading player", StringComparison.OrdinalIgnoreCase) ||
                             line.Contains("player API JSON", StringComparison.OrdinalIgnoreCase))
                    {
                        Update(() =>
                        {
                            if (!item.Finalized && !hasProgress)
                                item.Status = "Đang đọc định dạng video…";
                        });
                    }
                }
            });

            var errTask = Task.Run(async () =>
            {
                string? line;
                while ((line = await proc.StandardError.ReadLineAsync()) != null)
                {
                    lastLineAt = DateTime.UtcNow;
                    WriteLog("ERR: " + line);
                    if (line.Contains("ERROR:", StringComparison.OrdinalIgnoreCase))
                        lastError = line.Trim();
                    else if (line.Contains("WARNING:", StringComparison.OrdinalIgnoreCase))
                        lastWarning = line.Trim();
                }
            });

            await Task.WhenAll(outTask, errTask, proc.WaitForExitAsync());
            watchCts.Cancel();
            await watchTask;
            var fileFromPrint = ReadLastNonEmptyLine(resultFile);
            WriteLog($"=== EXIT code={proc.ExitCode} resultFile={fileFromPrint ?? "(none)"} finalFile={finalFile ?? "(none)"} existingFile={existingFile ?? "(none)"}");

            if (item.Finalized || cts.IsCancellationRequested)
                return;

            if (proc.ExitCode != 0)
            {
                item.Finalized = true;
                var msg = string.IsNullOrWhiteSpace(lastError)
                    ? $"Không tải được video (mã lỗi {proc.ExitCode})."
                    : "Lỗi: " + CleanError(lastError);
                Update(() =>
                {
                    item.CanCancel = false;
                    item.Progress = 0;
                    item.Status = msg;
                });
                return;
            }

            // Kiểm tra đường dẫn file đầu ra có nằm trong thư mục Tải xuống không.
            string? verifiedPath = TryVerifyOutputPath(fileFromPrint, outPrefix)
                ?? TryVerifyOutputPath(finalFile, outPrefix)
                ?? TryVerifyOutputPath(existingFile, outPrefix)
                ?? TryFindDownloadedById(outRoot, outPrefix, url, finalFile ?? existingFile, startedAt);

            if (verifiedPath == null)
            {
                item.Finalized = true;
                var noFileMsg = !string.IsNullOrWhiteSpace(lastWarning)
                    ? "Không tải được video: " + CleanWarning(lastWarning)
                    : "Không tìm thấy video tải được trên trang này.";
                Update(() =>
                {
                    item.CanCancel = false;
                    item.Progress = 0;
                    item.Status = noFileMsg;
                });
                return;
            }

            Update(() =>
            {
                item.CanCancel = false;
                item.FilePath = verifiedPath;
                item.Progress = 1;
                item.Status = App.Settings.ScanDownloads
                    ? "Đang quét virus bằng Windows Defender…"
                    : $"Tải thành công · {Path.GetFileName(verifiedPath)} (không quét virus)";
            });

            if (!App.Settings.ScanDownloads)
            {
                item.Finalized = true;
                Update(() => item.CanOpen = File.Exists(verifiedPath));
                return;
            }

            var scan = await DefenderScanner.ScanAsync(verifiedPath);
            item.Finalized = true;
            switch (scan)
            {
                case ScanResult.Clean:
                    Update(() =>
                    {
                        item.Status = $"Tải thành công · {Path.GetFileName(verifiedPath)} · Defender: an toàn";
                        item.CanOpen = true;
                    });
                    break;
                case ScanResult.Threat:
                    try { if (File.Exists(verifiedPath)) File.Delete(verifiedPath); } catch { }
                    Update(() =>
                    {
                        item.Status = "Có virus – đã xoá file";
                        item.CanOpen = false;
                    });
                    break;
                default:
                    Update(() =>
                    {
                        item.Status = $"Tải thành công · {Path.GetFileName(verifiedPath)} · không quét được (Defender không chạy)";
                        item.CanOpen = File.Exists(verifiedPath);
                    });
                    break;
            }
        }
        catch (Exception ex)
        {
            if (item.Finalized)
                return;
            item.Finalized = true;
            Update(() =>
            {
                item.CanCancel = false;
                item.Progress = 0;
                item.Status = "Lỗi tải video: " + ex.Message;
            });
        }
        finally
        {
            try { if (File.Exists(resultFile)) File.Delete(resultFile); } catch { }
            cts.Dispose();
        }
    }

    static readonly HashSet<string> MediaExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".mp4", ".mkv", ".webm", ".m4a", ".mp3", ".opus", ".aac", ".mov",
    };

    static string? ReadLastNonEmptyLine(string path)
    {
        try
        {
            if (!File.Exists(path))
                return null;
            string? last = null;
            foreach (var line in File.ReadLines(path, Encoding.UTF8))
            {
                var trimmed = line.Trim();
                if (trimmed.Length > 0)
                    last = trimmed;
            }
            return last;
        }
        catch
        {
            return null;
        }
    }

    static string? TryVerifyOutputPath(string? candidatePath, string outPrefix)
    {
        if (string.IsNullOrWhiteSpace(candidatePath))
            return null;
        try
        {
            var full = Path.GetFullPath(candidatePath);
            if (full.StartsWith(outPrefix, StringComparison.OrdinalIgnoreCase) && File.Exists(full))
                return full;
        }
        catch { }
        return null;
    }

    static string? TryFindDownloadedById(string outRoot, string outPrefix, string url, string? rawPath, DateTime startedAtUtc)
    {
        var ids = new List<string>();
        if (!string.IsNullOrWhiteSpace(rawPath))
        {
            var m = Regex.Match(rawPath, @"\[([A-Za-z0-9_-]{6,20})\]");
            if (m.Success)
                ids.Add(m.Groups[1].Value);
        }
        if (Uri.TryCreate(url, UriKind.Absolute, out var uri))
        {
            var qm = Regex.Match(uri.Query, @"[?&]v=([A-Za-z0-9_-]{6,20})");
            if (qm.Success)
                ids.Add(qm.Groups[1].Value);
            var pm = Regex.Match(uri.AbsolutePath, @"/(?:shorts|live|embed)/([A-Za-z0-9_-]{6,20})");
            if (pm.Success)
                ids.Add(pm.Groups[1].Value);
        }
        if (ids.Count == 0)
            return null;

        try
        {
            var cutoff = startedAtUtc.AddSeconds(-2);
            return new DirectoryInfo(outRoot)
                .EnumerateFiles()
                .Where(f => MediaExtensions.Contains(f.Extension) &&
                            f.LastWriteTimeUtc >= cutoff &&
                            ids.Any(id => f.Name.Contains($"[{id}]", StringComparison.Ordinal)))
                .OrderByDescending(f => f.LastWriteTimeUtc)
                .Select(f => f.FullName)
                .FirstOrDefault(full => full.StartsWith(outPrefix, StringComparison.OrdinalIgnoreCase));
        }
        catch
        {
            return null;
        }
    }

    static bool IsNonVideoYouTubePage(Uri uri)
    {
        var host = uri.IdnHost.ToLowerInvariant();
        if (host is not ("youtube.com" or "www.youtube.com" or "m.youtube.com" or "music.youtube.com"))
            return false;
        var path = uri.AbsolutePath.TrimEnd('/').ToLowerInvariant();
        if (path is "" or "/feed/subscriptions" or "/feed/explore" or "/feed/history" or "/feed/you" or "/results" or "/gaming" or "/podcasts")
            return true;
        if (path.StartsWith("/feed/", StringComparison.Ordinal))
            return true;
        if (path == "/watch" && !uri.Query.Contains("v=", StringComparison.OrdinalIgnoreCase))
            return true;
        return false;
    }

    static readonly object _logLock = new();

    static string LogPath => Path.Combine(AppSettings.DataDir, "video-download.log");

    static void WriteLog(string line)
    {
        try
        {
            lock (_logLock)
            {
                Directory.CreateDirectory(AppSettings.DataDir);
                var fi = new FileInfo(LogPath);
                if (fi.Exists && fi.Length > 262_144)
                    File.WriteAllText(LogPath, "");
                File.AppendAllText(LogPath, $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff}] {line}{Environment.NewLine}");
            }
        }
        catch { }
    }

    static string CleanWarning(string line)
    {
        var idx = line.IndexOf("WARNING:", StringComparison.OrdinalIgnoreCase);
        var msg = idx >= 0 ? line[(idx + 8)..].Trim() : line;
        return msg.Length > 160 ? msg[..160] + "…" : msg;
    }

    static string CleanError(string line)
    {
        var idx = line.IndexOf("ERROR:", StringComparison.OrdinalIgnoreCase);
        var msg = idx >= 0 ? line[(idx + 6)..].Trim() : line;
        if (msg.Contains("Unsupported URL", StringComparison.OrdinalIgnoreCase))
            return "Trang này không có video được hỗ trợ.";
        if (msg.Contains("Private video", StringComparison.OrdinalIgnoreCase))
            return "Video ở chế độ riêng tư.";
        if (msg.Contains("Sign in", StringComparison.OrdinalIgnoreCase))
            return "Video yêu cầu đăng nhập để tải.";
        return msg.Length > 180 ? msg[..180] + "…" : msg;
    }
}
