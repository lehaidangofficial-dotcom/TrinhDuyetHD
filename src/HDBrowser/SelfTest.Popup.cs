using Microsoft.Web.WebView2.Core;

namespace HDBrowser;

/// <summary>
/// Mô phỏng cửa sổ đăng nhập (như "Tiếp tục với Google"): trang mở cửa sổ mới, cửa sổ chuyển trang,
/// gửi kết quả về trang mở nó rồi tự đóng. Lặp nhiều lần, ở tab thường và ở thanh AI: app không được sập.
/// </summary>
public sealed partial class SelfTest
{
    async Task TestLoginPopupLoop()
    {
        var got = 0;
        var gotSignal = new SemaphoreSlim(0);
        _server!.Custom = (_, path, _, _) =>
        {
            if (path.StartsWith("/mo-popup"))
                return (200, "text/html; charset=utf-8", """
                    <!DOCTYPE html><html><head><meta charset="utf-8"><title>Trang có nút đăng nhập</title></head><body>
                    <button id="b" style="font-size:30px;margin:40px" onclick="window.open('/popup-1' + location.search, 'dang_nhap', 'width=480,height=600')">Đăng nhập thử</button>
                    <script>window.addEventListener('message', e => { if (e.data === 'xong') fetch('/nhan'); });</script></body></html>
                    """, "");
            if (path.StartsWith("/popup-1"))
                return (200, "text/html; charset=utf-8",
                    "<!DOCTYPE html><html><head><meta charset=utf-8><title>Xác nhận</title></head><body>Đang xác nhận…<script>setTimeout(() => location.href = '/popup-2' + location.search, 300);</script></body></html>", "");
            if (path.StartsWith("/popup-2"))
                return (200, "text/html; charset=utf-8",
                    "<!DOCTYPE html><html><head><meta charset=utf-8><title>Xong</title></head><body>Xong<script>" +
                    "try { window.opener && window.opener.postMessage('xong', '*'); } catch (e) {}" +
                    "setTimeout(() => window.close(), location.search.indexOf('cham') >= 0 ? 3000 : 200);</script></body></html>", "");
            if (path.StartsWith("/nhan"))
            {
                Interlocked.Increment(ref got);
                gotSignal.Release();
                return (200, "text/plain", "ok", "");
            }
            return null;
        };
        var errorsBefore = CrashLog.Count;
        try
        {
            async Task<(int Ok, int TabsLeft)> Loop(CoreWebView2 core, int times, string query = "")
            {
                var nav = new TaskCompletionSource();
                void Done(object? s, CoreWebView2NavigationCompletedEventArgs e) => nav.TrySetResult();
                core.NavigationCompleted += Done;
                core.Navigate(_server.Base + "mo-popup" + query);
                await Task.WhenAny(nav.Task, Task.Delay(20000));
                core.NavigationCompleted -= Done;
                await Task.Delay(800);
                var tabsBefore = w.Tabs.Count;
                var ok = 0;
                for (var i = 0; i < times; i++)
                {
                    while (gotSignal.CurrentCount > 0) await gotSignal.WaitAsync();
                    Log($"  lần {i + 1}: bấm (số tab {w.Tabs.Count})");
                    await ClickText(core, "Đăng nhập thử");
                    if (await gotSignal.WaitAsync(10000))
                        ok++;
                    // chờ cửa sổ tự đóng
                    for (var k = 0; k < 40 && w.Tabs.Count > tabsBefore; k++)
                        await Task.Delay(100);
                    await Task.Delay(300);
                    Log($"  lần {i + 1}: nhận kết quả {ok}, số tab {w.Tabs.Count}");
                }
                var owner = w.Tabs.FirstOrDefault(t => t.Core == core);
                if (owner != null && owner.PopupLog.Count > 0)
                    Log($"  trình duyệt đã chặn: {string.Join(" | ", owner.PopupLog.TakeLast(5))}");
                return (ok, w.Tabs.Count - tabsBefore);
            }

            var tab = w.Active!;
            foreach (var t in w.Tabs.Where(t => t != tab).ToList())
                w.CloseTab(t);
            var (okTab, leftTab) = await Loop(tab.Core!, 6);
            Check("Cửa sổ đăng nhập ở tab: mở, gửi kết quả về, tự đóng, lặp 6 lần, app không sập",
                okTab == 6 && leftTab == 0 && w.IsVisible && CrashLog.Count == errorsBefore,
                $"nhận kết quả {okTab}/6, tab thừa {leftTab}, lỗi ghi nhật ký {CrashLog.Count - errorsBefore}");

            w.ShowAiPanel(true);
            w.SelectAiService("claude");
            if (w.AiReady != null)
                await Task.WhenAny(w.AiReady, Task.Delay(30000));
            var ai = w.AiView?.CoreWebView2;
            if (ai != null)
            {
                var (okAi, leftAi) = await Loop(ai, 4);
                Check("Cửa sổ đăng nhập ở thanh AI: mở, gửi kết quả về, tự đóng, lặp 4 lần, app không sập",
                    okAi == 4 && leftAi == 0 && w.IsVisible && CrashLog.Count == errorsBefore,
                    $"nhận kết quả {okAi}/4, tab thừa {leftAi}, lỗi ghi nhật ký {CrashLog.Count - errorsBefore}");
                w.SelectAiService("claude"); // về lại trang Claude cho các bước sau
            }
            w.ShowAiPanel(false);
            await w.ActivateAsync(tab);

            // Khách đóng tab gốc trong lúc cửa sổ đăng nhập còn mở; cửa sổ đăng nhập (giờ là tab cuối) tự đóng:
            // trình duyệt không được tắt theo.
            var nav2 = new TaskCompletionSource();
            void Done2(object? s, CoreWebView2NavigationCompletedEventArgs e) => nav2.TrySetResult();
            tab.Core!.NavigationCompleted += Done2;
            tab.Core.Navigate(_server.Base + "mo-popup?cham=1");
            await Task.WhenAny(nav2.Task, Task.Delay(20000));
            tab.Core.NavigationCompleted -= Done2;
            await Task.Delay(800);
            var before = w.Tabs.ToList();
            await ClickText(tab.Core, "Đăng nhập thử");
            for (var k = 0; k < 50 && w.Tabs.Count == before.Count; k++)
                await Task.Delay(100);
            var popup = w.Tabs.FirstOrDefault(t => !before.Contains(t));
            if (popup != null)
            {
                w.CloseTab(tab);
                await Task.Delay(5000);
            }
            Check("Đóng tab gốc, cửa sổ đăng nhập là tab cuối tự đóng: trình duyệt vẫn mở", popup != null && w.IsVisible && w.Tabs.Count >= 1,
                $"cửa sổ đăng nhập mở {popup != null}, cửa sổ chính còn {w.IsVisible}, số tab {w.Tabs.Count}");
            Log($"  nhật ký lỗi trên máy: {CrashLog.FilePath} ({CrashLog.Count - errorsBefore} lỗi mới)");
        }
        finally
        {
            _server.Custom = null;
            if (w.Tabs.Count == 0)
                await w.NewTabAsync();
        }
    }
}
