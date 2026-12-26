using System.Collections.Concurrent;
using System.Diagnostics;
using System.IO;

namespace HDBrowser;

/// <summary>Đăng nhập xong tắt app rồi mở lại: vẫn còn đăng nhập (cookie, dữ liệu trang), không mở lại tab cũ.</summary>
public sealed partial class SelfTest
{
    int _restartRun;

    async Task TestLoginKeptAfterRestart()
    {
        if (Environment.ProcessPath == null || _server == null)
        {
            Check("Tắt app rồi mở lại vẫn còn đăng nhập", false, "không tìm thấy app để chạy lại");
            return;
        }
        // Như bản cũ (app thoát không chờ WebView2) để so sánh, rồi bản mới.
        var old = await RestartOnce(noExitWait: true);
        Log($"  (so sánh) app thoát không chờ WebView2: cookie máy chủ {old.ServerCookie}, cookie do trang ghi {old.JsCookie}, dữ liệu trang {old.Storage}");
        var now = await RestartOnce(noExitWait: false);
        Check("Đăng nhập xong tắt app ngay rồi mở lại: vẫn còn đăng nhập (cookie, dữ liệu trang)",
            now.PageRan && now.ServerCookie && now.JsCookie && now.Storage,
            $"trang chạy {now.PageRan}, cookie máy chủ {now.ServerCookie}, cookie do trang ghi {now.JsCookie}, dữ liệu trang {now.Storage}");
        Check("Mở lại app không mở lại tab cũ", now.Reopened == 0, $"trang cũ mở lại {now.Reopened} lần");
        Check("Tắt app bằng nút X: thoát gọn", now.Exited, $"{now.CloseSeconds:0.0} giây");
    }

    async Task<(bool PageRan, bool ServerCookie, bool JsCookie, bool Storage, int Reopened, bool Exited, double CloseSeconds)> RestartOnce(bool noExitWait)
    {
        var exe = Environment.ProcessPath!;
        var dir = Path.Combine(Path.GetTempPath(), "hd-mo-lai-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(dir);
        var tag = noExitWait ? "a" : "b";
        var setHits = 0;
        var jsDone = new TaskCompletionSource();
        var seen = new TaskCompletionSource<(string Cookie, string Ls)>();
        var paths = new ConcurrentQueue<string>();
        var sw0 = Stopwatch.StartNew();
        _server!.Custom = (_, path, head, _) =>
        {
            paths.Enqueue($"{sw0.Elapsed.TotalSeconds:0.0}s {path.Split('?')[0]}");
            if (path.StartsWith("/dat-dang-nhap"))
            {
                Interlocked.Increment(ref setHits);
                return (200, "text/html; charset=utf-8",
                    "<!DOCTYPE html><html><head><meta charset=utf-8><title>Dang nhap thu</title></head><body>Dang nhap thu<script>" +
                    $"localStorage.setItem('hd_ls','ok{tag}'); document.cookie='hd_js=js{tag}; max-age=2592000; path=/';" +
                    "fetch('/da-chay-js'); new Image().src='/anh-js';</script></body></html>",
                    $"Set-Cookie: hd_login=sv{tag}; Max-Age=2592000; Path=/; HttpOnly; SameSite=Lax\r\n");
            }
            if (path.StartsWith("/da-chay-js") || path.StartsWith("/anh-js"))
            {
                jsDone.TrySetResult();
                return (200, "text/plain", "ok", "");
            }
            if (path.StartsWith("/xem-dang-nhap"))
            {
                var cookie = head.Split("\r\n").FirstOrDefault(l => l.StartsWith("Cookie:", StringComparison.OrdinalIgnoreCase)) ?? "";
                return (200, "text/html; charset=utf-8",
                    "<!DOCTYPE html><html><head><meta charset=utf-8><title>Xem</title></head><body><script>" +
                    "fetch('/bao-ls?v=' + encodeURIComponent(localStorage.getItem('hd_ls') || '') + '&c=' + encodeURIComponent(" +
                    System.Text.Json.JsonSerializer.Serialize(cookie) + "));</script></body></html>", "");
            }
            if (path.StartsWith("/bao-ls"))
            {
                var q = System.Web.HttpUtility.ParseQueryString(path.Contains('?') ? path[(path.IndexOf('?') + 1)..] : "");
                seen.TrySetResult((q["c"] ?? "", q["v"] ?? ""));
                return (200, "text/plain", "ok", "");
            }
            return null;
        };

        Process Start(string url)
        {
            var psi = new ProcessStartInfo(exe, $"\"{url}\"") { UseShellExecute = false };
            psi.Environment["HD_DATA_DIR"] = dir;
            psi.Environment["HD_TRACE"] = Path.Combine(dir, "trace-" + (++_restartRun) + ".txt");
            if (noExitWait)
                psi.Environment["HD_NO_EXIT_WAIT"] = "1";
            return Process.Start(psi)!;
        }

        async Task<(bool Exited, double Seconds)> CloseLikeUser(Process p)
        {
            for (var i = 0; i < 20 && p.MainWindowHandle == IntPtr.Zero && !p.HasExited; i++)
            {
                await Task.Delay(500);
                p.Refresh();
            }
            var sw = Stopwatch.StartNew();
            p.CloseMainWindow(); // như bấm nút X
            var exited = await Task.Run(() => p.WaitForExit(30000));
            if (!exited)
                try { p.Kill(true); } catch { }
            return (exited, sw.Elapsed.TotalSeconds);
        }

        try
        {
            // Lần 1: "đăng nhập" (máy chủ đặt cookie, trang tự ghi cookie và dữ liệu), tắt app sau 1,5 giây như khách hay làm.
            var p1 = Start(_server.Base + "dat-dang-nhap");
            var ran = await Task.WhenAny(jsDone.Task, Task.Delay(60000)) == jsDone.Task;
            await Task.Delay(1500);
            var (exit1, sec1) = await CloseLikeUser(p1);

            // Lần 2: mở lại app với trang khác, xem còn cookie và dữ liệu trang không.
            var p2 = Start(_server.Base + "xem-dang-nhap");
            var got = await Task.WhenAny(seen.Task, Task.Delay(60000)) == seen.Task;
            var (cookie, ls) = got ? seen.Task.Result : ("", "");
            await Task.Delay(1500);
            await CloseLikeUser(p2);
            Log($"  [{(noExitWait ? "không chờ" : "bản mới")}] lần 1: trang chạy {ran}, tắt bằng nút X {(exit1 ? "xong" : "KHÔNG tắt được")} sau {sec1:0.0} giây; lần 2: \"{cookie}\", dữ liệu trang \"{ls}\"");
            Log($"  [{(noExitWait ? "không chờ" : "bản mới")}] máy chủ nhận: {string.Join(" | ", paths)}");
            foreach (var f in Directory.GetFiles(dir, "trace-*.txt"))
                Log($"  [{(noExitWait ? "không chờ" : "bản mới")}] {Path.GetFileName(f)}: " + string.Join(" | ", File.ReadAllLines(f).Select(l => l.Trim()).TakeLast(20)));
            return (ran, cookie.Contains($"hd_login=sv{tag}"), cookie.Contains($"hd_js=js{tag}"), ls == $"ok{tag}", setHits - 1, exit1, sec1);
        }
        finally
        {
            _server.Custom = null;
            try { Directory.Delete(dir, true); } catch { }
        }
    }
}
