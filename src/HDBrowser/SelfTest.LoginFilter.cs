using System.Diagnostics;
using System.IO;
using Microsoft.Web.WebView2.Core;

namespace HDBrowser;

/// <summary>Bản 1.0.20: chặn web xấu, đăng nhập Google/Claude, trang sập, cửa sổ đơ.</summary>
public sealed partial class SelfTest
{
    // Tên miền thật, nhiều trang tiếng Việt. Chỉ thử điều hướng có bị chặn không: trang bị chặn thì trình
    // duyệt huỷ trước khi gửi yêu cầu, không tải nội dung.
    static readonly string[] RealAdult =
    [
        "vlxx.moe", "vlxx.tv", "phimsexmoi.net", "sexviet88.com", "heovl.fit", "sextop1.net", "xnhau.sex", "phimheo.me",
        "javhd.today", "viet69.vin", "clipsexvn.net", "phimsexvietnam.org", "sexhay.biz", "sexvietsub.net", "jav.guru",
        "javmost.com", "missav.com", "supjav.com", "phimsexvn.org", "hentaivn.tv", "gaigoi.net", "xvideos.com", "xnxx.com",
        "pornhub.com", "xhamster.com", "redtube.com", "youporn.com", "spankbang.com", "chaturbate.com", "stripchat.com",
        "onlyfans.com", "eporner.com", "nhentai.net", "sex.com", "porn.com", "motherless.com", "txxx.com", "javlibrary.com",
        "91porn.com", "bongacams.com", "livejasmin.com", "xvideos2.com", "beeg.com", "tnaflix.com", "hqporner.com",
    ];
    static readonly string[] RealGambling =
    [
        "fb88.com", "w88.com", "188bet.com", "m88.com", "kubet.com", "jun88.com", "hi88.com", "new88.com", "shbet.com",
        "f8bet.com", "789bet.com", "mb66.com", "j88.com", "8kbet.com", "sv388.com", "da88.com", "go88.vin", "sunwin.vin",
        "rikvip.club", "hitclub.win", "iwin68.club", "b52club.vin", "keonhacai.com", "bong88.com", "vn88.com", "12bet.com",
        "bet365.com", "1xbet.com", "stake.com", "dafabet.com", "8xbet.com", "sbobet.com", "thabet.com", "v9bet.com",
        "fun88.com", "cmd368.com", "lucky88.com", "nhacaiuytin.com", "soikeo.tv", "tylekeo.com", "xocdia88.com", "nohu52.com",
        "68gamebai.com", "okvip.com", "pinnacle.com", "betway.com", "williamhill.com", "pokerstars.com", "888casino.com",
    ];
    static readonly string[] RealNormal =
    [
        "google.com", "www.youtube.com", "facebook.com", "zalo.me", "tiktok.com", "vnexpress.net", "dantri.com.vn",
        "tuoitre.vn", "thanhnien.vn", "24h.com.vn", "kenh14.vn", "znews.vn", "shopee.vn", "lazada.vn", "tiki.vn", "sendo.vn",
        "thegioididong.com", "fptshop.com.vn", "vietcombank.com.vn", "techcombank.com", "momo.vn", "chotot.com",
        "batdongsan.com.vn", "vtv.vn", "nhaccuatui.com", "zingmp3.vn", "coccoc.com", "vi.wikipedia.org", "github.com",
        "stackoverflow.com", "microsoft.com", "apple.com", "netflix.com", "spotify.com", "hongdangstudio.com", "claude.ai",
        "chatgpt.com", "gemini.google.com", "essex.ac.uk", "sussex.ac.uk", "javascript.info", "java.com", "unisexfashion.com",
        "betterhelp.com", "expert.com", "vietnamairlines.com", "grab.com", "be.com.vn", "viettel.vn", "vinamilk.com.vn",
    ];

    /// <summary>Mở một trang, chờ: hiện trang báo chặn (true) hay mở được (false).</summary>
    Task<bool> NavigateBlocked(BrowserTab tab, string host, int seconds = 8)
    {
        tab.Navigate("https://" + host + "/");
        return WaitBlocked(tab, host, seconds);
    }

    /// <summary>Chờ (không mở lại) xem tab có tới trang báo chặn của <paramref name="host"/> không.</summary>
    async Task<bool> WaitBlocked(BrowserTab tab, string host, int seconds)
    {
        var end = DateTime.Now.AddSeconds(seconds);
        while (DateTime.Now < end)
        {
            if (WebFilter.IsBlockPage(tab.Url) && tab.Url.Contains("h=" + Uri.EscapeDataString(host), StringComparison.OrdinalIgnoreCase))
                return true;
            if (Uri.TryCreate(tab.Url, UriKind.Absolute, out var u) && u.IdnHost.EndsWith(host, StringComparison.OrdinalIgnoreCase) && !tab.IsLoading)
            {
                // Trang giữ chờ danh sách chặn được trả về một trang trắng tự chuyển sang trang báo chặn: chờ thêm chút.
                for (var k = 0; k < 30 && !WebFilter.IsBlockPage(tab.Url); k++)
                    await Task.Delay(100);
                return WebFilter.IsBlockPage(tab.Url) && tab.Url.Contains("h=" + Uri.EscapeDataString(host), StringComparison.OrdinalIgnoreCase);
            }
            await Task.Delay(100);
        }
        return WebFilter.IsBlockPage(tab.Url) && tab.Url.Contains("h=" + Uri.EscapeDataString(host), StringComparison.OrdinalIgnoreCase);
    }

    async Task TestWebFilter()
    {
        WebFilter.DebugLog = t => Log("  (danh sách chặn) " + t);
        var tab = w.Active!;

        // 1) Máy vừa nâng cấp từ 1.0.19 (chưa có danh sách trên máy) và mất mạng: mở lên lần đầu vẫn chặn được ngay,
        //    nhờ danh sách kèm bộ cài; trang mở trong lúc đang nạp danh sách phải chờ, không được lọt.
        Check("Bộ cài có kèm danh sách chặn", WebFilter.HasSnapshot);
        var sample = WebFilter.SampleSnapshot(60, 20261226);
        var listOnly = sample.Where(x => !WebFilter.MatchesBuiltIn(x.Host)).ToList();
        Log($"  lấy mẫu {sample.Count} tên miền trong danh sách, {listOnly.Count} tên miền chỉ có trong danh sách (không trùng từ khoá)");
        await WebFilter.WaitIdleForTest(); // lượt tải lúc mở app (nếu đang chạy) xong hẳn rồi mới giả lập
        WebFilter.OfflineForTest = true;
        WebFilter.ResetForTest(deleteCache: true);
        var probe = listOnly.FirstOrDefault(x => x.Cat == WebFilter.Category.Adult).Host ?? "pornhub.com";
        var waitsBefore = tab.FilterWaits;
        WebFilter.StartInBackground();
        var coldBlocked = await NavigateBlocked(tab, probe, 30);
        Check("Vừa nâng cấp từ 1.0.19, không có mạng: lần mở đầu vẫn chặn (danh sách kèm bộ cài)",
            coldBlocked && WebFilter.AllCategoriesLoaded && WebFilter.LastLoadSource == "bộ cài",
            $"{probe}: {(coldBlocked ? "bị chặn" : "LỌT")}, nguồn {WebFilter.LastLoadSource}, {WebFilter.ListSummary}, phải chờ nạp {tab.FilterWaits - waitsBefore} lần");

        // Giữ trạng thái "đang nạp": trang phải đứng chờ, nạp xong mới quyết định.
        var gate = new TaskCompletionSource();
        WebFilter.HoldReadyForTest(gate.Task);
        var probe2 = listOnly.FirstOrDefault(x => x.Cat == WebFilter.Category.Gambling).Host ?? "fb88.com";
        var waitsPreGate = tab.FilterWaits;
        tab.Navigate("https://" + probe2 + "/");
        await Task.Delay(2000);
        var heldUrl = tab.Url;
        var held = !(Uri.TryCreate(heldUrl, UriKind.Absolute, out var hu) && hu.IdnHost.EndsWith(probe2, StringComparison.OrdinalIgnoreCase));
        var waitsAtGate = tab.FilterWaits;
        gate.SetResult();
        var afterGate = await WaitBlocked(tab, probe2, 15); // không mở lại: trang đang chờ phải tự ra trang chặn
        Check("Danh sách đang nạp: trang đứng chờ, không lọt, nạp xong thì tự chặn", held && afterGate && waitsAtGate > waitsPreGate, $"{probe2}: lúc chờ {heldUrl}, số lần giữ {waitsAtGate - waitsPreGate}; sau đó {(afterGate ? "bị chặn" : "LỌT")} ({tab.Url})");

        // 2) Máy đã có 1.0.20 (có danh sách lưu trên máy): mở lên nạp bản lưu, chặn ngay.
        WebFilter.ResetForTest(deleteCache: false);
        WebFilter.StartInBackground();
        var probe3 = listOnly.FirstOrDefault(x => x.Cat == WebFilter.Category.Scam).Host ?? "pornhub.com";
        var warmWaits = tab.FilterWaits;
        var sawBad = false;
        void Watch(object? s, object e) { if (Uri.TryCreate(tab.Core?.Source, UriKind.Absolute, out var su) && su.IdnHost.EndsWith(probe3, StringComparison.OrdinalIgnoreCase)) sawBad = true; }
        tab.Core!.SourceChanged += Watch;
        var warmBlocked = await NavigateBlocked(tab, probe3, 25);
        tab.Core!.SourceChanged -= Watch;
        Log($"  nâng cấp từ 1.0.20: trang xấu có lúc hiện {sawBad}, trang báo chặn hiện {warmBlocked}");
        Log($"  nâng cấp từ 1.0.20: nhận diện {probe3} = {WebFilter.CheckHost(probe3)}, đã sẵn sàng {WebFilter.IsReady}, phải chờ {tab.FilterWaits - warmWaits} lần, trang đang mở {tab.Url}");
        Check("Nâng cấp từ 1.0.20 (đã có danh sách trên máy): chặn ngay", warmBlocked && WebFilter.LastLoadSource == "bản lưu",
            $"{probe3}: {(warmBlocked ? "bị chặn" : "LỌT")}, nguồn {WebFilter.LastLoadSource}, {WebFilter.ListSummary}");
        WebFilter.OfflineForTest = false;

        // 3) Tải bản mới nhất trên mạng.
        var upd = WebFilter.UpdateAsync();
        var done = await Task.WhenAny(upd, Task.Delay(180000));
        var count = done == upd ? upd.Result : -2;
        WebFilter.DebugLog = null;
        Check("Tải danh sách chặn mới nhất (người lớn, cờ bạc, lừa đảo)", count > 500000 && WebFilter.AllCategoriesLoaded, $"{count:N0} tên miền: {WebFilter.ListSummary}");

        // 4) Thử điều hướng thật tới nhiều trang: trang Việt + mẫu ngẫu nhiên trong cả ba danh sách.
        var cases = RealAdult.Select(h => (h, WebFilter.Category.Adult, "trang đồi trụy"))
            .Concat(RealGambling.Select(h => (h, WebFilter.Category.Gambling, "trang cá cược")))
            .Concat(sample.Take(1000).Select(x => (x.Host, x.Cat, "mẫu danh sách " + x.Cat)))
            .ToList();
        var blocked = 0;
        var leaks = new List<string>();
        foreach (var (host, cat, kind) in cases)
        {
            var got = WebFilter.CheckHost(host);
            var nav = await NavigateBlocked(tab, host);
            if (nav)
                blocked++;
            else
                leaks.Add($"{host} ({kind}): " + (got == WebFilter.Category.None ? "không có trong danh sách / từ khoá" : "nhận ra nhưng điều hướng không bị chặn"));
        }
        Log($"  thử {cases.Count} trang: {RealAdult.Length} đồi trụy + {RealGambling.Length} cá cược tự chọn (nhiều trang Việt), {sample.Count} mẫu ngẫu nhiên trong danh sách");
        foreach (var l in leaks)
            Log("  LỌT: " + l);
        Check("Điều hướng tới trang đồi trụy, cá cược, lừa đảo: bị chặn hết", leaks.Count == 0, $"thử {cases.Count}, chặn {blocked}, lọt {leaks.Count}");
        await Shot("20-trang-bao-chan");

        // 5) Trang thường không bị chặn nhầm (kể cả sau khi tải danh sách đầy đủ).
        var wrong = RealNormal.Where(h => WebFilter.CheckHost(h) != WebFilter.Category.None).Select(h => $"{h}={WebFilter.CheckHost(h)}").ToList();
        Check("Trang thường không bị chặn nhầm", wrong.Count == 0, $"thử {RealNormal.Length}, chặn nhầm {wrong.Count}: {string.Join(", ", wrong)}");

        // 6) Chuyển hướng, khung iframe, tìm kiếm an toàn.
        await NavigateAndWait(tab, _server!.Base + "page.html?loc", 20);
        await Eval(tab.Core!, "location.href = 'https://www.fb88.com/'");
        await WaitUntil(() => WebFilter.IsBlockPage(tab.Url), 15);
        Check("Trang tự chuyển sang trang cá cược: bị chặn", WebFilter.IsBlockPage(tab.Url), tab.Url);

        await NavigateAndWait(tab, _server.Base + "page.html?frame", 20);
        var frameResults = new List<string>();
        void FrameDone(object? s, CoreWebView2NavigationCompletedEventArgs e) => frameResults.Add(e.IsSuccess + "/" + e.WebErrorStatus);
        tab.Core!.FrameNavigationCompleted += FrameDone;
        await Eval(tab.Core, "(() => { const f = document.createElement('iframe'); f.src = 'https://www.xvideos.com/'; document.body.appendChild(f); return 1; })()");
        await Task.Delay(4000);
        tab.Core.FrameNavigationCompleted -= FrameDone;
        Check("Khung iframe chứa trang đồi trụy: không tải", !frameResults.Any(r => r.StartsWith("True")), "kết quả khung: " + string.Join(", ", frameResults));

        Check("Tìm kiếm an toàn: Google, Bing, DuckDuckGo",
            WebFilter.ForceSafeSearch("https://www.google.com/search?q=a")?.Contains("safe=active") == true &&
            WebFilter.ForceSafeSearch("https://www.google.com.vn/search?q=a&safe=off")?.Contains("safe=active") == true &&
            WebFilter.ForceSafeSearch("https://www.google.com/search?q=a&safe=active") == null &&
            WebFilter.ForceSafeSearch("https://www.bing.com/images/search?q=a")?.Contains("adlt=strict") == true &&
            WebFilter.ForceSafeSearch("https://duckduckgo.com/?q=a")?.Contains("kp=1") == true &&
            WebFilter.ForceSafeSearch("https://www.google.com/maps") == null && WebFilter.ForceSafeSearch("https://mail.google.com/") == null);
        await NavigateAndWait(tab, "https://www.google.com/search?q=hoa+sen", 30);
        await WaitUntil(() => tab.Url.Contains("safe=active") && !tab.IsLoading, 15);
        Check("Tìm trên Google luôn bật SafeSearch", tab.Url.Contains("safe=active"), tab.Url);

        Check("Không có công tắc tắt chặn web", typeof(AppSettings).GetProperties().All(p => !p.Name.Contains("WebFilter", StringComparison.OrdinalIgnoreCase)));
    }

    async Task TestNoVietTyping()
    {
        // Bộ gõ tiếng Việt có sẵn đã bỏ (máy khách đều có Unikey/EVKey): không còn nút, không chèn mã vào trang.
        Check("Không còn nút bộ gõ E/V trên thanh công cụ", w.FindName("VnButton") == null);
        var tab = w.Active!;
        await NavigateAndWait(tab, _server!.Base + "page.html?novn", 20);
        await Task.Delay(500);
        var vn = await Eval(tab.Core!, "typeof window.__hdVn");
        Check("Trang không còn bị chèn mã bộ gõ", vn == "\"undefined\"", vn);
        // Máy nâng cấp đang bật bộ gõ (cài đặt cũ còn các mục bộ gõ): mở lên bình thường, cài đặt khác giữ nguyên.
        const string oldJson = """{ "VnTypingOn": true, "VnTypingMethod": "vni", "VnToneNewStyle": true, "VnTypingUsed": true, "AiService": "claude", "SleepMinutes": 25, "DarkTheme": false }""";
        AppSettings? s = null;
        string err = "";
        try { s = System.Text.Json.JsonSerializer.Deserialize(oldJson, AppSettingsJson.Default.AppSettings); }
        catch (Exception ex) { err = ex.Message; }
        Check("Nâng cấp từ máy đang bật bộ gõ: đọc cài đặt cũ bình thường", s != null && s.AiService == "claude" && s.SleepMinutes == 25 && !s.DarkTheme,
            err.Length > 0 ? err : $"AI {s?.AiService}, ngủ {s?.SleepMinutes} phút, giao diện tối {s?.DarkTheme}");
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

        // Không lưu, không mở lại tab cũ: tệp phiên của bản cũ bị xoá khi mở app, đóng app không ghi lại.
        Check("Không lưu tab: tệp phiên của bản cũ đã bị xoá", !Session.OldFileExists);
    }
}
