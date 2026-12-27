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
                    <script>window.addEventListener('message', e => { if (e.data === 'xong') { fetch('/nhan'); if (location.search.indexOf('hai') >= 0) setTimeout(() => location.href = '/mo-popup' + location.search, 50); } });</script></body></html>
                    """, "");
            if (path.StartsWith("/popup-1"))
                return (200, "text/html; charset=utf-8",
                    "<!DOCTYPE html><html><head><meta charset=utf-8><title>Xác nhận</title></head><body>Đang xác nhận…<script>setTimeout(() => location.href = '/popup-2' + location.search, 300);</script></body></html>", "");
            if (path.StartsWith("/popup-2"))
                return (200, "text/html; charset=utf-8",
                    "<!DOCTYPE html><html><head><meta charset=utf-8><title>Xong</title></head><body>Xong<script>" +
                    "try { window.opener && window.opener.postMessage('xong', '*'); } catch (e) {}" +
                    "setTimeout(() => { window.close(); if (location.search.indexOf('hai') >= 0) window.close(); }, location.search.indexOf('cham') >= 0 ? 3000 : 200);</script></body></html>", "");
            if (path.StartsWith("/nhan"))
            {
                Interlocked.Increment(ref got);
                gotSignal.Release();
                return (200, "text/plain", "ok", "");
            }
            return null;
        };
        var errorsBefore = CrashLog.CountOther;
        var keptBefore = CrashLog.Kept;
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
                for (var k = 0; k < 3 && !(core.Source ?? "").Contains("/mo-popup"); k++)
                {
                    // Tab vừa mở còn đang tải trang tab mới: mở lại.
                    core.Navigate(_server.Base + "mo-popup" + query);
                    await Task.Delay(3000);
                }
                await Task.Delay(800);
                var tabsBefore = w.Tabs.Count;
                var ok = 0;
                for (var i = 0; i < times; i++)
                {
                    while (gotSignal.CurrentCount > 0) await gotSignal.WaitAsync();
                    var at = await ClickText(core, "Đăng nhập thử");
                    Log($"  lần {i + 1}: bấm \"{at}\" (số tab {w.Tabs.Count}, trang {core.Source})");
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
                okTab == 6 && leftTab == 0 && w.IsVisible && CrashLog.CountOther == errorsBefore,
                $"nhận kết quả {okTab}/6, tab thừa {leftTab}, lỗi khác {CrashLog.CountOther - errorsBefore}, lần giữ cửa sổ chính {CrashLog.Kept - keptBefore}");

            // Cửa sổ gọi đóng 2 lần, trang gốc chuyển trang ngay lúc đó.
            var (okTwice, leftTwice) = await Loop(tab.Core!, 4, "?hai=1");
            Check("Cửa sổ đăng nhập đóng 2 lần, trang gốc chuyển trang cùng lúc, lặp 4 lần: trình duyệt vẫn mở",
                okTwice == 4 && leftTwice == 0 && w.IsVisible && CrashLog.CountOther == errorsBefore,
                $"nhận kết quả {okTwice}/4, tab thừa {leftTwice}, lỗi khác {CrashLog.CountOther - errorsBefore}, lần giữ cửa sổ chính {CrashLog.Kept - keptBefore}");

            w.ShowAiPanel(true);
            w.SelectAiService("claude");
            if (w.AiReady != null)
                await Task.WhenAny(w.AiReady, Task.Delay(30000));
            var ai = w.AiView?.CoreWebView2;
            if (ai != null)
            {
                var (okAi, leftAi) = await Loop(ai, 4);
                Check("Cửa sổ đăng nhập ở thanh AI: mở, gửi kết quả về, tự đóng, lặp 4 lần, app không sập",
                    okAi == 4 && leftAi == 0 && w.IsVisible && CrashLog.CountOther == errorsBefore,
                    $"nhận kết quả {okAi}/4, tab thừa {leftAi}, lỗi khác {CrashLog.CountOther - errorsBefore}, lần giữ cửa sổ chính {CrashLog.Kept - keptBefore}");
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
            Log($"  nhật ký lỗi trên máy: {CrashLog.FilePath} (lỗi khác {CrashLog.CountOther - errorsBefore}, giữ cửa sổ chính {CrashLog.Kept - keptBefore} lần)");
        }
        finally
        {
            _server.Custom = null;
            if (w.Tabs.Count == 0)
                await w.NewTabAsync();
        }
    }
}
