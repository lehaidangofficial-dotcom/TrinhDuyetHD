using System.Diagnostics;
using System.IO;

namespace HDBrowser;

/// <summary>Đăng nhập xong tắt app rồi mở lại: vẫn còn đăng nhập (cookie, dữ liệu trang), không mở lại tab cũ.</summary>
public sealed partial class SelfTest
{
    async Task TestLoginKeptAfterRestart()
    {
        var exe = Environment.ProcessPath;
        if (exe == null || _server == null)
        {
            Check("Tắt app rồi mở lại vẫn còn đăng nhập", false, "không tìm thấy app để chạy lại");
            return;
        }
        var dir = Path.Combine(Path.GetTempPath(), "hd-mo-lai-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(dir);
        var setHits = 0;
        var jsDone = new TaskCompletionSource();
        var seen = new TaskCompletionSource<(string Cookie, string Ls)>();
        _server.Custom = (_, path, head, _) =>
        {
            if (path.StartsWith("/dat-dang-nhap"))
            {
                Interlocked.Increment(ref setHits);
                return (200, "text/html; charset=utf-8",
                    "<!DOCTYPE html><html><head><meta charset=utf-8><title>Đã đăng nhập</title></head><body>Đăng nhập thử<script>" +
                    "localStorage.setItem('hd_ls','ok3'); document.cookie='hd_js=ok2; max-age=2592000; path=/';" +
                    "fetch('/da-chay-js');</script></body></html>",
                    "Set-Cookie: hd_login=ok123; Max-Age=2592000; Path=/; HttpOnly; SameSite=Lax\r\n");
            }
            if (path.StartsWith("/da-chay-js"))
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
            return Process.Start(psi)!;
        }

        async Task<(bool Exited, double Seconds)> CloseLikeUser(Process p)
        {
            var sw = Stopwatch.StartNew();
            for (var i = 0; i < 20 && p.MainWindowHandle == IntPtr.Zero && !p.HasExited; i++)
            {
                await Task.Delay(500);
                p.Refresh();
            }
            p.CloseMainWindow(); // như bấm nút X
            var exited = await Task.Run(() => p.WaitForExit(30000));
            if (!exited)
                try { p.Kill(true); } catch { }
            return (exited, sw.Elapsed.TotalSeconds);
        }

        try
        {
            // Lần 1: "đăng nhập" (trang đặt cookie + dữ liệu trang), tắt app ngay sau 1,5 giây như khách hay làm.
            var p1 = Start(_server.Base + "dat-dang-nhap");
            var ok1 = await Task.WhenAny(jsDone.Task, Task.Delay(60000)) == jsDone.Task;
            await Task.Delay(1500);
            var (exit1, sec1) = await CloseLikeUser(p1);
            Log($"  lần 1: trang đăng nhập chạy {ok1}, tắt app bằng nút X {(exit1 ? "xong" : "không tắt được")} sau {sec1:0.0} giây");

            // Lần 2: mở lại app với một trang khác, xem cookie và dữ liệu trang còn không.
            var p2 = Start(_server.Base + "xem-dang-nhap");
            var got = await Task.WhenAny(seen.Task, Task.Delay(60000)) == seen.Task;
            var (cookie, ls) = got ? seen.Task.Result : ("", "");
            await Task.Delay(2000);
            await CloseLikeUser(p2);
            Log($"  lần 2: cookie gửi lên \"{cookie}\", dữ liệu trang \"{ls}\", số lần trang đăng nhập bị mở lại {setHits - 1}");
            Check("Đăng nhập xong tắt app ngay rồi mở lại: vẫn còn đăng nhập (cookie, dữ liệu trang)",
                ok1 && got && cookie.Contains("hd_login=ok123") && cookie.Contains("hd_js=ok2") && ls == "ok3",
                $"cookie \"{cookie}\", dữ liệu trang \"{ls}\"");
            Check("Mở lại app không mở lại tab cũ", got && setHits == 1, $"trang cũ mở lại {setHits - 1} lần");
            Check("Tắt app bằng nút X: thoát gọn", exit1, $"{sec1:0.0} giây");
        }
        finally
        {
            _server.Custom = null;
            try { Directory.Delete(dir, true); } catch { }
        }
    }
}
