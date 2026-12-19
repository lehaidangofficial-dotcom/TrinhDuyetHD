using System.Diagnostics;
using System.IO;

namespace HDBrowser;

public enum ScanResult
{
    Clean,
    Threat,
    /// <summary>Không quét được (không có Windows Defender, hết thời gian...).</summary>
    Unknown,
}

/// <summary>Quét một file bằng Windows Defender: MpCmdRun -Scan -ScanType 3 -File.</summary>
public static class DefenderScanner
{
    /// <summary>MpCmdRun.exe mới nhất (bản trong Platform được Defender tự cập nhật).</summary>
    public static string? MpCmdRun
    {
        get
        {
            try
            {
                var platform = @"C:\ProgramData\Microsoft\Windows Defender\Platform";
                if (Directory.Exists(platform))
                {
                    var latest = Directory.GetDirectories(platform)
                        .Where(d => File.Exists(Path.Combine(d, "MpCmdRun.exe")))
                        .OrderByDescending(d => Version.TryParse(Path.GetFileName(d).Split('-')[0], out var v) ? v : new Version())
                        .FirstOrDefault();
                    if (latest != null)
                        return Path.Combine(latest, "MpCmdRun.exe");
                }
            }
            catch
            {
            }
            var pf = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Windows Defender", "MpCmdRun.exe");
            return File.Exists(pf) ? pf : null;
        }
    }

    public static async Task<ScanResult> ScanAsync(string file)
    {
        var exe = MpCmdRun;
        if (exe == null)
            return ScanResult.Unknown;
        if (!File.Exists(file))
            // Defender (bảo vệ thời gian thực) đã xoá file ngay khi ghi xong.
            return ScanResult.Threat;
        try
        {
            var psi = new ProcessStartInfo(exe)
            {
                CreateNoWindow = true,
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
            };
            foreach (var a in new[] { "-Scan", "-ScanType", "3", "-File", file, "-DisableRemediation" })
                psi.ArgumentList.Add(a);
            using var p = Process.Start(psi);
            if (p == null)
                return ScanResult.Unknown;
            var output = p.StandardOutput.ReadToEndAsync();
            _ = p.StandardError.ReadToEndAsync();
            using var cts = new CancellationTokenSource(TimeSpan.FromMinutes(3));
            try
            {
                await p.WaitForExitAsync(cts.Token);
            }
            catch (OperationCanceledException)
            {
                try { p.Kill(true); } catch { }
                return ScanResult.Unknown;
            }
            var text = await output;
            // Mã thoát 2: có mối đe doạ. 0: sạch.
            if (p.ExitCode == 2 || text.Contains("found", StringComparison.OrdinalIgnoreCase) && text.Contains("threat", StringComparison.OrdinalIgnoreCase) && !text.Contains("no threats", StringComparison.OrdinalIgnoreCase))
                return ScanResult.Threat;
            if (p.ExitCode == 0)
                return File.Exists(file) ? ScanResult.Clean : ScanResult.Threat;
            return File.Exists(file) ? ScanResult.Unknown : ScanResult.Threat;
        }
        catch
        {
            return ScanResult.Unknown;
        }
    }

    static readonly string[] RiskyExtensions =
    [
        ".exe", ".bat", ".cmd", ".js", ".jse", ".msi", ".msp", ".vbs", ".vbe", ".ps1", ".scr",
        ".com", ".pif", ".hta", ".wsf", ".jar", ".lnk", ".reg", ".appx", ".msix",
    ];

    /// <summary>File có thể chạy chương trình: phải hỏi lại trước khi mở.</summary>
    public static bool IsRisky(string path) =>
        RiskyExtensions.Contains(Path.GetExtension(path).ToLowerInvariant());
}
