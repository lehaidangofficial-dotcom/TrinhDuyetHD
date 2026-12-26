using System.Diagnostics;
using System.IO;
using Microsoft.Web.WebView2.Core;

namespace HDBrowser;

/// <summary>Bản 1.0.20: chặn web xấu, đăng nhập Google/Claude, trang sập, cửa sổ đơ.</summary>
public sealed partial class SelfTest
{
    async Task TestWebFilter()
    {
        // Nhận diện tên miền.
        (string Host, WebFilter.Category Want)[] cases =
        [
            ("pornhub.com", WebFilter.Category.Adult),
            ("www.xvideos.com", WebFilter.Category.Adult),
            ("m.xnxx.com", WebFilter.Category.Adult),
            ("phimsexmoi.net", WebFilter.Category.Adult),
            ("sex.com", WebFilter.Category.Adult),
            ("fb88.vip", WebFilter.Category.Gambling),
            ("abc-nhacai-uytin.net", WebFilter.Category.Gambling),
            ("www.bet365.com", WebFilter.Category.Gambling),
            ("kubet.ws", WebFilter.Category.Gambling),
            ("google.com", WebFilter.Category.None),
            ("www.youtube.com", WebFilter.Category.None),
            ("vnexpress.net", WebFilter.Category.None),
            ("claude.ai", WebFilter.Category.None),
            ("essex.ac.uk", WebFilter.Category.None),
            ("middlesex.edu", WebFilter.Category.None),
            ("betterhelp.com", WebFilter.Category.None),
            ("hongdangstudio.com", WebFilter.Category.None),
            ("javascript.info", WebFilter.Category.None),
        ];
        var wrong = cases.Where(c => WebFilter.CheckHost(c.Host) != c.Want).Select(c => $"{c.Host}={WebFilter.CheckHost(c.Host)} (cần {c.Want})").ToList();
        Check("Nhận diện trang đồi trụy, cá cược; không chặn nhầm trang thường", wrong.Count == 0, string.Join("; ", wrong));

        // Tải danh sách theo danh mục trên mạng.
        WebFilter.DebugLog = t => Log("  (danh sách chặn) " + t);
        var upd = WebFilter.UpdateAsync();
        var done = await Task.WhenAny(upd, Task.Delay(180000));
        var count = done == upd ? upd.Result : -2;
        WebFilter.DebugLog = null;
        Check("Tải danh sách chặn (người lớn, cờ bạc, lừa đảo)", count > 50000, $"{count:N0} tên miền");
        Check("Có đủ cả ba danh mục chặn", WebFilter.AllCategoriesLoaded, WebFilter.ListSummary);

        var sw = Stopwatch.StartNew();
        for (var i = 0; i < 20000; i++)
            WebFilter.CheckHost("trang" + i + ".vi-du-binh-thuong.com.vn");
        sw.Stop();
        Check("Kiểm tra tên miền đủ nhanh (20.000 lần)", sw.ElapsedMilliseconds < 1000, $"{sw.ElapsedMilliseconds} ms");

        // Gõ địa chỉ trang bị chặn: hiện trang báo chặn.
        var tab = w.Active!;
        tab.Navigate("https://www.pornhub.com/");
        await WaitUntil(() => WebFilter.IsBlockPage(tab.Url) && !tab.IsLoading, 20);
        await Task.Delay(800);
        var text = await Eval(tab.Core!, "document.body ? document.body.innerText : ''");
        Check("Gõ địa chỉ trang đồi trụy: hiện trang báo chặn", WebFilter.IsBlockPage(tab.Url) && text.Contains("chặn"), tab.Url + " — " + text[..Math.Min(text.Length, 160)]);
        Check("Trang báo chặn ghi đúng tên trang và lý do", text.Contains("pornhub.com") && text.Contains("đồi trụy"), text[..Math.Min(text.Length, 200)]);
        await Shot("20-trang-bao-chan");

        // Trang thường tự chuyển hướng sang trang cá cược.
        await NavigateAndWait(tab, _server!.Base + "page.html?loc", 20);
        await Eval(tab.Core!, "location.href = 'https://www.fb88.com/'");
        await WaitUntil(() => WebFilter.IsBlockPage(tab.Url), 15);
        Check("Trang tự chuyển sang trang cá cược: bị chặn", WebFilter.IsBlockPage(tab.Url), tab.Url);

        // Khung iframe chứa trang bị chặn.
        await NavigateAndWait(tab, _server.Base + "page.html?frame", 20);
        var frameResults = new List<string>();
        void FrameDone(object? s, CoreWebView2NavigationCompletedEventArgs e) => frameResults.Add(e.IsSuccess + "/" + e.WebErrorStatus);
        tab.Core!.FrameNavigationCompleted += FrameDone;
        await Eval(tab.Core, "(() => { const f = document.createElement('iframe'); f.id = 'xx'; f.src = 'https://www.xvideos.com/'; document.body.appendChild(f); return 1; })()");
        await Task.Delay(4000);
        tab.Core.FrameNavigationCompleted -= FrameDone;
        Check("Khung iframe chứa trang đồi trụy: không tải", !frameResults.Contains("True/Unknown") && !frameResults.Any(r => r.StartsWith("True")),
            "kết quả khung: " + string.Join(", ", frameResults));
        Check("Trang chứa khung vẫn mở bình thường", tab.Url.Contains("page.html?frame"), tab.Url);

        // Không có công tắc tắt: cài đặt không có mục nào cho phép bỏ chặn.
        Check("Không có công tắc tắt chặn web", typeof(AppSettings).GetProperties().All(p => !p.Name.Contains("WebFilter", StringComparison.OrdinalIgnoreCase)));
    }

    async Task TestLoginSites()
    {
        Check("Nhận đúng trang đăng nhập / kiểm tra người thật",
            LoginSites.IsLoginUrl("https://accounts.google.com/v3/signin") && LoginSites.IsLoginUrl("https://claude.ai/login") &&
            LoginSites.IsLoginUrl("https://challenges.cloudflare.com/turnstile/v0/") && LoginSites.IsLoginUrl("https://www.google.com/recaptcha/api2/anchor") &&
            !LoginSites.IsLoginUrl("https://www.google.com/search?q=a") && !LoginSites.IsLoginUrl("https://evilclaude.ai/") && !LoginSites.IsLoginUrl("https://claude.ai.evil.com/"));

        const string probe = "JSON.stringify({ pop: !!window.__hdPop, webdriverOwn: Object.getOwnPropertyDescriptor(navigator, 'webdriver') !== undefined, " +
                             "hc: Object.getOwnPropertyDescriptor(navigator, 'hardwareConcurrency') !== undefined, " +
                             "openNative: String(window.open).includes('[native code]'), dispatchNative: String(EventTarget.prototype.dispatchEvent).includes('[native code]'), " +
                             "clickNative: String(HTMLAnchorElement.prototype.click).includes('[native code]'), heap: (performance.memory || {}).jsHeapSizeLimit || 0 })";

        var tab = w.Active!;
        foreach (var url in new[] { "https://accounts.google.com/", "https://claude.ai/login" })
        {
            await NavigateAndWait(tab, url, 40);
            await Task.Delay(2500);
            var r = await Eval(tab.Core!, probe);
            // window.open của chính trang có thể do trang tự bọc (claude.ai làm vậy): chỉ xét phần app có thể sửa.
            var ok = r.Contains("\\\"pop\\\":false") && r.Contains("\\\"webdriverOwn\\\":false") && r.Contains("\\\"hc\\\":false") &&
                     r.Contains("\\\"dispatchNative\\\":true") && r.Contains("\\\"clickNative\\\":true") &&
                     (url.Contains("claude") || r.Contains("\\\"openNative\\\":true"));
            Check($"Trang đăng nhập {new Uri(url).Host}: không bị chèn mã sửa trang", ok, $"địa chỉ {tab.Url}: {r}");
        }

        // Trang thường vẫn chặn popup quảng cáo, nhưng không còn dấu sửa navigator.
        await NavigateAndWait(tab, _server!.Base + "page.html?login", 20);
        await Task.Delay(800);
        var normal = await Eval(tab.Core!, probe);
        Check("Trang thường: vẫn chặn cửa sổ quảng cáo, không sửa navigator.webdriver",
            normal.Contains("\\\"pop\\\":true") && normal.Contains("\\\"webdriverOwn\\\":false") && normal.Contains("\\\"hc\\\":false"), normal);

        // Bộ nhớ JavaScript không còn bị giới hạn 384 MB (trang nặng như Claude không sập).
        var heap = System.Text.RegularExpressions.Regex.Match(normal, "heap\\\\\":(\\d+)");
        var heapBytes = heap.Success ? long.Parse(heap.Groups[1].Value) : 0;
        Check("Bộ nhớ JavaScript của trang không bị giới hạn thấp", heapBytes > 1L * 1024 * 1024 * 1024, $"{heapBytes / 1048576} MB");
    }

    async Task TestCrashAndFreeze()
    {
        // Trang bị sập: tự tải lại thay vì để trang trắng.
        var tab = w.Active!;
        await NavigateAndWait(tab, _server!.Base + "page.html?crash", 20);
        var before = tab.CrashReloads;
        try { await tab.Core!.CallDevToolsProtocolMethodAsync("Page.crash", "{}"); } catch { }
        await WaitUntil(() => tab.CrashReloads > before && !tab.IsLoading, 25);
        await Task.Delay(1500);
        var title = await Eval(tab.Core!, "document.title");
        Check("Trang bị sập: tự tải lại", tab.CrashReloads > before && title.Contains("Trang thử"), $"tự tải lại {tab.CrashReloads - before} lần, tiêu đề {title}");

        // Dọn bộ nhớ không còn đẩy hết bộ nhớ của app ra đĩa (quay lại cửa sổ không bị đơ).
        using var p = Process.GetCurrentProcess();
        p.Refresh();
        var ws0 = p.WorkingSet64;
        WorkingSetTrim.Trim();
        await Task.Delay(500);
        p.Refresh();
        var ws1 = p.WorkingSet64;
        Check("Dọn bộ nhớ không làm app phải nạp lại từ đĩa", ws1 > ws0 / 2, $"{ws0 / 1048576} MB → {ws1 / 1048576} MB");

        // Giao diện phản hồi nhanh khi trang đang tải nhiều tài nguyên.
        var nav = NavigateAndWait(tab, "https://vnexpress.net/", 40);
        var worst = 0L;
        var sw = new Stopwatch();
        for (var i = 0; i < 40 && !nav.IsCompleted; i++)
        {
            sw.Restart();
            await System.Windows.Application.Current.Dispatcher.InvokeAsync(() => { }, System.Windows.Threading.DispatcherPriority.Input);
            worst = Math.Max(worst, sw.ElapsedMilliseconds);
            await Task.Delay(100);
        }
        await nav;
        Check("Cửa sổ không đơ khi trang đang tải", worst < 1500, $"chậm nhất {worst} ms");

        // Lưu phiên ở luồng nền.
        var file = Path.Combine(AppSettings.DataDir, "session.json");
        var t0 = File.Exists(file) ? File.GetLastWriteTimeUtc(file) : DateTime.MinValue;
        w.SaveSession(background: true);
        await WaitUntil(() => File.Exists(file) && File.GetLastWriteTimeUtc(file) >= t0, 5);
        Check("Lưu các tab đang mở (chạy nền)", File.Exists(file), file);
    }
}
