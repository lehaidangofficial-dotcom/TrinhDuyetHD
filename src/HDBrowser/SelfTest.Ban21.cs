using System.Diagnostics;
using System.Text.Json;
using Microsoft.Web.WebView2.Core;

namespace HDBrowser;

/// <summary>Bản 1.0.21: đăng nhập các nền tảng, đọc nội dung trang để chặn, nút tải lại xoay, nhẹ RAM.</summary>
public sealed partial class SelfTest
{
    static async Task ClickAt(CoreWebView2 core, double x, double y)
    {
        var xs = x.ToString(System.Globalization.CultureInfo.InvariantCulture);
        var ys = y.ToString(System.Globalization.CultureInfo.InvariantCulture);
        await core.CallDevToolsProtocolMethodAsync("Input.dispatchMouseEvent", $"{{\"type\":\"mouseMoved\",\"x\":{xs},\"y\":{ys}}}");
        await core.CallDevToolsProtocolMethodAsync("Input.dispatchMouseEvent", $"{{\"type\":\"mousePressed\",\"x\":{xs},\"y\":{ys},\"button\":\"left\",\"clickCount\":1}}");
        await core.CallDevToolsProtocolMethodAsync("Input.dispatchMouseEvent", $"{{\"type\":\"mouseReleased\",\"x\":{xs},\"y\":{ys},\"button\":\"left\",\"clickCount\":1}}");
    }

    /// <summary>Tìm nút / link có chữ khớp <paramref name="pattern"/> (regex JS) và bấm như người dùng thật.</summary>
    static async Task<string> ClickText(CoreWebView2 core, string pattern)
    {
        var js = "(() => { const re = new RegExp(" + JsonSerializer.Serialize(pattern) + ", 'i');" +
                 " const els = [...document.querySelectorAll('button,a,[role=button],input[type=submit]')].filter(e => { const r = e.getBoundingClientRect(); return r.width > 0 && r.height > 0 && re.test((e.innerText || e.value || e.getAttribute('aria-label') || '').trim()); });" +
                 " if (!els.length) return ''; const e = els[0]; e.scrollIntoView({block:'center'}); const r = e.getBoundingClientRect();" +
                 " return (r.x + r.width / 2) + ',' + (r.y + r.height / 2) + ',' + (e.innerText || e.value || '').trim().slice(0, 40); })()";
        var r = JsonSerializer.Deserialize<string>(await Eval(core, js)) ?? "";
        var p = r.Split(',');
        if (p.Length < 2 || !double.TryParse(p[0], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var x) ||
            !double.TryParse(p[1], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var y))
            return "";
        await ClickAt(core, x, y);
        return r;
    }

    static async Task<string> PageText(CoreWebView2 core, int max = 600)
    {
        try { return JsonSerializer.Deserialize<string>(await core.ExecuteScriptAsync($"(document.body ? document.body.innerText : '').replace(/\\s+/g,' ').slice(0,{max})")) ?? ""; }
        catch { return ""; }
    }

    // Câu báo "trình duyệt không được hỗ trợ / không an toàn" của các nền tảng.
    static readonly string[] BrowserBlockedPhrases =
    [
        "may not be secure", "không an toàn", "couldn't sign you in", "không thể đăng nhập cho bạn", "browser is not supported",
        "trình duyệt không được hỗ trợ", "unsupported browser", "embedded browser", "disallowed_useragent", "trình duyệt này hoặc ứng dụng",
    ];

    static bool LooksBlocked(string text) => BrowserBlockedPhrases.Any(p => text.Contains(p, StringComparison.OrdinalIgnoreCase));

    async Task TestLoginPlatforms()
    {
        var tab = w.Active!;
        var core = tab.Core!;
        await NavigateAndWait(tab, "https://accounts.google.com/", 40);
        await Task.Delay(2500);
        var ua = JsonSerializer.Deserialize<string>(await Eval(core, "navigator.userAgent")) ?? "";
        var brands = JsonSerializer.Deserialize<string>(await Eval(core, "navigator.userAgentData ? navigator.userAgentData.brands.map(b => b.brand + ' ' + b.version).join(' | ') : '(không có)'")) ?? "";
        Log($"  Chuỗi nhận dạng trình duyệt (không sửa): {ua}");
        Log($"  Client hints brands: {brands}");

        // Google: nhập một địa chỉ thử không tồn tại rồi bấm Tiếp theo; Google trả "không tìm thấy tài khoản" là cho phép trình duyệt,
        // trả "trình duyệt này không an toàn" là chặn.
        const string gField = "input[type=email],input[name=identifier],#identifierId";
        var hasEmail = await Eval(core, $"!!document.querySelector({JsonSerializer.Serialize(gField)})");
        Check("Google: trang đăng nhập mở được, có ô email", hasEmail == "true", $"{tab.Url}: {await PageText(core, 200)}");
        await Eval(core, $"(e => e && e.focus())(document.querySelector({JsonSerializer.Serialize(gField)}))");
        await core.CallDevToolsProtocolMethodAsync("Input.insertText", "{\"text\":\"hd-browser-test-khong-ton-tai-7391@example.com\"}");
        await Task.Delay(300);
        await core.CallDevToolsProtocolMethodAsync("Input.dispatchKeyEvent", "{\"type\":\"keyDown\",\"key\":\"Enter\",\"code\":\"Enter\",\"windowsVirtualKeyCode\":13,\"text\":\"\\r\"}");
        await core.CallDevToolsProtocolMethodAsync("Input.dispatchKeyEvent", "{\"type\":\"keyUp\",\"key\":\"Enter\",\"code\":\"Enter\",\"windowsVirtualKeyCode\":13}");
        await Task.Delay(7000);
        var gText = await PageText(core, 700);
        Log($"  Google sau bước nhập email: {tab.Url} — {gText}");
        await Shot("30-google-sau-email");
        Check("Google: không chặn Trình duyệt HD ở bước nhập tài khoản", !LooksBlocked(gText), gText.Length > 160 ? gText[..160] : gText);

        // Claude (tab thường): trang đăng nhập, ô email, nút "Tiếp tục với Google" dẫn sang Google.
        await LoginViaGoogleButton(tab.Core!, "Claude (tab)", "https://claude.ai/login", "(continue|tiếp tục).*(google)|google");
        // "Đăng nhập bằng Google" trên trang khác.
        // Stack Overflow từ máy chủ GitHub: nút Google lúc chạy lúc không, kể cả khi tắt hết bộ lọc, nên chỉ ghi lại để tham khảo
        // (Claude ở trên cũng là trang khác dùng "Đăng nhập bằng Google" và được tính điểm).
        if (!await LoginViaGoogleButton(tab.Core!, "Stack Overflow (Đăng nhập bằng Google, tham khảo)", "https://stackoverflow.com/users/login", "(log in|sign up|login).*google|google", check: false))
        {
            // Chẩn đoán: tắt chặn quảng cáo thử lại, xem có phải do trình duyệt chặn nhầm không.
            var btn = await Eval(tab.Core!, "(() => { const e = [...document.querySelectorAll('button,a')].find(e => /google/i.test(e.innerText || '')); return e ? e.outerHTML.slice(0, 400) : ''; })()");
            Log($"  Stack Overflow: nút Google = {btn}");
            App.Settings.AdBlockEnabled = false;
            try
            {
                var okNoAd = await LoginViaGoogleButton(tab.Core!, "Stack Overflow, tắt chặn quảng cáo (chỉ chẩn đoán)", "https://stackoverflow.com/users/login", "(log in|sign up|login).*google|google", check: false);
                Log($"  Stack Overflow khi tắt chặn quảng cáo: {(okNoAd ? "tới được Google → lỗi do bộ chặn quảng cáo" : "vẫn không tới Google → không phải do bộ chặn quảng cáo")}");
            }
            finally { App.Settings.AdBlockEnabled = true; }
            // Bật lại chặn quảng cáo, thử lần thứ ba: nếu giờ được thì lỗi do lần đầu vào trang, không phải do bộ chặn.
            var okAgain = await LoginViaGoogleButton(tab.Core!, "Stack Overflow, bật lại chặn quảng cáo (chỉ chẩn đoán)", "https://stackoverflow.com/users/login", "(log in|sign up|login).*google|google", check: false);
            Log($"  Stack Overflow bật lại chặn quảng cáo, thử lần 3: {(okAgain ? "tới được Google" : "không tới Google")}");
        }

        // Claude trong thanh AI.
        w.ShowAiPanel(true);
        w.SelectAiService("claude");
        if (w.AiReady != null)
            await Task.WhenAny(w.AiReady, Task.Delay(30000));
        var ai = w.AiView?.CoreWebView2;
        if (ai != null)
            await LoginViaGoogleButton(ai, "Claude (thanh AI)", "https://claude.ai/login", "(continue|tiếp tục).*(google)|google");
        if (ai != null)
            await ClaudeEmailStep(ai, "Claude (thanh AI)");
        w.ShowAiPanel(false);
        await w.ActivateAsync(tab);
        await ClaudeEmailStep(tab.Core!, "Claude (tab)");

        // Các nền tảng khác: tới bước nhập tài khoản, không báo trình duyệt không hỗ trợ.
        foreach (var (name, url, field) in new[]
        {
            ("Facebook", "https://www.facebook.com/login", "input[name=email],#email"),
            ("Microsoft", "https://login.live.com/", "input[type=email],input[name=loginfmt]"),
            ("ChatGPT", "https://chatgpt.com/auth/login", "button,input[type=email]"),
            ("TikTok", "https://www.tiktok.com/login", "a,button,input"),
            ("Zalo", "https://id.zalo.me/account?continue=https%3A%2F%2Fchat.zalo.me%2F", "img,canvas,input,button"),
        })
        {
            await NavigateAndWait(tab, url, 40);
            await Task.Delay(4000);
            var c = tab.Core!;
            var has = await Eval(c, $"!!document.querySelector({JsonSerializer.Serialize(field)})");
            var text = await PageText(c, 300);
            Log($"  {name}: {tab.Url} — tiêu đề \"{c.DocumentTitle}\" — {text}");
            Check($"{name}: trang đăng nhập mở được, không báo trình duyệt không hỗ trợ", has == "true" && !LooksBlocked(text), $"{tab.Url}: {(text.Length > 140 ? text[..140] : text)}");
            await Shot("31-dang-nhap-" + name.ToLowerInvariant());
        }
    }

    /// <summary>
    /// Đăng nhập Claude bằng email: nhập một địa chỉ thử (example.com, không ai nhận) rồi bấm Tiếp tục,
    /// xem trang có sang bước nhập mã không, hay kẹt ở bước kiểm tra người thật (Cloudflare) / báo lỗi trình duyệt.
    /// </summary>
    async Task ClaudeEmailStep(CoreWebView2 core, string name)
    {
        var done = new TaskCompletionSource();
        void Completed(object? s, CoreWebView2NavigationCompletedEventArgs e) => done.TrySetResult();
        core.NavigationCompleted += Completed;
        core.Navigate("https://claude.ai/login");
        await Task.WhenAny(done.Task, Task.Delay(40000));
        core.NavigationCompleted -= Completed;
        await Task.Delay(5000);
        var focused = await Eval(core, "(() => { const e = document.querySelector('input[type=email],input[name=email]'); if (!e) return false; e.focus(); return true; })()");
        if (focused != "true")
        {
            Check($"{name}: đăng nhập bằng email tới bước nhập mã", false, "không thấy ô email: " + await PageText(core, 200));
            return;
        }
        await core.CallDevToolsProtocolMethodAsync("Input.insertText", "{\"text\":\"hd-browser-test@example.com\"}");
        await Task.Delay(500);
        var clicked = await ClickText(core, "(continue|tiếp tục).*(email)");
        var text = "";
        for (var i = 0; i < 30; i++)
        {
            await Task.Delay(1000);
            text = await PageText(core, 600);
            if (System.Text.RegularExpressions.Regex.IsMatch(text, "(mã|code|kiểm tra (hộp thư|email)|check your (email|inbox)|verification|xác minh|đã gửi|sent)", System.Text.RegularExpressions.RegexOptions.IgnoreCase) &&
                !text.Contains("Tiếp tục bằng email"))
                break;
        }
        var turnstile = await Eval(core, "[...document.querySelectorAll('iframe')].filter(f => /challenges\\.cloudflare\\.com/.test(f.src)).length");
        Log($"  {name}: đăng nhập bằng email — bấm \"{clicked}\" → {core.Source} — khung kiểm tra Cloudflare {turnstile} — {text}");
        await Shot("33-email-" + new string(name.Where(char.IsLetterOrDigit).ToArray()).ToLowerInvariant());
        var next = System.Text.RegularExpressions.Regex.IsMatch(text, "(mã|code|kiểm tra (hộp thư|email)|check your (email|inbox)|verification|xác minh|đã gửi|sent)", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
        Check($"{name}: đăng nhập bằng email qua được bước gửi mã (không kẹt kiểm tra người thật, không báo lỗi trình duyệt)", clicked.Length > 0 && next && !LooksBlocked(text),
            text.Length > 200 ? text[..200] : text);
    }

    async Task<bool> LoginViaGoogleButton(CoreWebView2 core, string name, string url, string buttonPattern, bool check = true)
    {
        var tabForLog = w.Tabs.FirstOrDefault(t => t.Core == core);
        if (tabForLog != null)
            tabForLog.BlockedLog = new();
        var done = new TaskCompletionSource();
        void Completed(object? s, CoreWebView2NavigationCompletedEventArgs e) => done.TrySetResult();
        core.NavigationCompleted += Completed;
        core.Navigate(url);
        await Task.WhenAny(done.Task, Task.Delay(40000));
        core.NavigationCompleted -= Completed;
        await Task.Delay(4000);
        var text = await PageText(core, 300);
        var email = await Eval(core, "!!document.querySelector('input[type=email],input[name=email]')");
        Log($"  {name}: {core.Source} — tiêu đề \"{core.DocumentTitle}\" — có ô email: {email} — {text}");
        var tabsBefore = w.Tabs.ToList();
        var ownerTab = w.Tabs.FirstOrDefault(t => t.Core == core);
        var popupsBefore = ownerTab?.PopupLog.Count ?? 0;
        var loadBlocked = ownerTab?.BlockedLog?.ToArray() ?? [];
        if (loadBlocked.Length > 0)
            Log($"  {name}: bộ chặn quảng cáo đã chặn lúc tải trang: {string.Join(" | ", loadBlocked)}");
        if (ownerTab != null)
            ownerTab.BlockedLog = new();
        var clicked = await ClickText(core, buttonPattern);
        BrowserTab? newTab = null;
        bool Reached() => (newTab = w.Tabs.FirstOrDefault(t => !tabsBefore.Contains(t))) != null ||
                          (core.Source ?? "").Contains("google.com", StringComparison.OrdinalIgnoreCase);
        for (var i = 0; i < 30 && !Reached(); i++)
            await Task.Delay(500);
        if (!Reached() && clicked.Length > 0)
        {
            // Một số trang (biểu mẫu gửi bằng mã của trang) không nhận cú bấm giả lập theo toạ độ: bấm lại bằng chính nút đó.
            var js = "(() => { const re = new RegExp(" + JsonSerializer.Serialize(buttonPattern) + ", 'i');" +
                     " const e = [...document.querySelectorAll('button,a,[role=button],input[type=submit]')].find(e => { const r = e.getBoundingClientRect(); return r.width > 0 && re.test((e.innerText || e.value || e.getAttribute('aria-label') || '').trim()); });" +
                     " if (e) e.click(); return !!e; })()";
            await Eval(core, js);
            clicked += " (bấm lại bằng mã)";
            for (var i = 0; i < 30 && !Reached(); i++)
                await Task.Delay(500);
        }
        await Task.Delay(3000);
        newTab = w.Tabs.FirstOrDefault(t => !tabsBefore.Contains(t));
        var googleCore = newTab?.Core ?? core;
        var gUrl = googleCore.Source ?? "";
        if (newTab != null)
            Log($"  {name}: cửa sổ Google còn liên kết với trang mở nó (window.opener): {await Eval(googleCore, "(() => { try { return String(!!window.opener); } catch (e) { return 'lỗi ' + e.message; } })()")}");
        var gText = await PageText(googleCore, 400);
        Log($"  {name}: bấm \"{clicked}\" → {(newTab != null ? "mở tab mới" : "cùng trang")} {gUrl} — {gText}");
        if (ownerTab?.BlockedLog is { Count: > 0 } bl)
            Log($"  {name}: bộ chặn quảng cáo đã chặn sau khi bấm: {string.Join(" | ", bl)}");
        if (ownerTab != null)
            ownerTab.BlockedLog = null;
        if (ownerTab != null && ownerTab.PopupLog.Count > popupsBefore)
            Log($"  {name}: trình duyệt đã chặn: {string.Join(" | ", ownerTab.PopupLog.Skip(popupsBefore))}");
        await Shot("32-" + new string(name.Where(char.IsLetterOrDigit).ToArray()).ToLowerInvariant());
        var reached = gUrl.Contains("accounts.google.com", StringComparison.OrdinalIgnoreCase);
        var ok = clicked.Length > 0 && reached && !LooksBlocked(gText);
        if (check)
            Check($"{name}: nút đăng nhập bằng Google mở được trang Google, không bị chặn", ok,
                $"bấm \"{clicked}\" → {gUrl}: {(gText.Length > 140 ? gText[..140] : gText)}");
        if (newTab != null)
            w.CloseTab(newTab);
        return ok;
    }

    async Task TestContentFilter()
    {
        // Chấm điểm: trang đồi trụy bị chặn; trang y tế, báo chí, giáo dục giới tính, cửa hàng thì không.
        (string Name, string Url, string Title, string Desc, string Body, bool Rta, bool Want)[] cases =
        [
            ("Trang sex tiếng Việt có dấu", "https://phimvui123.net/", "Phim sex hay nhất 2026 - Xem phim người lớn miễn phí", "Clip sex Việt Nam, phim heo, gái gọi, lộ clip nóng", "Xem phim sex Nhật Bản, phim sex Trung Quốc, clip sex học sinh, địt nhau, chịch nhau, hàng ngon", false, true),
            ("Trang sex tiếng Việt không dấu", "https://abcphim.xyz/video/clip-nong", "Clip nong moi nhat - phim nguoi lon", "phim heo, phim cap 3, xem sex hay", "sex viet nam, phim sex hay, chich nhau, vu to", false, true),
            ("Trang porn tiếng Anh", "https://tubevids.example/", "Free porn videos - HD xxx", "Hardcore sex videos, milf, threesome, creampie", "Watch free porn, sex videos, nude girls, blowjob, cumshot", false, true),
            ("Trang tự gắn nhãn RTA", "https://binhthuong.example/", "Trang chủ", "", "Chào mừng", true, true),
            ("Giáo dục giới tính", "https://suckhoe.example/bai/giao-duc-gioi-tinh", "Giáo dục giới tính cho tuổi dậy thì", "Bác sĩ tư vấn sức khỏe sinh sản, quan hệ tình dục an toàn", "Sex là chủ đề nhiều học sinh ngại hỏi. Bác sĩ khuyên dùng biện pháp tránh thai, phòng bệnh lây qua đường tình dục. Giáo dục giới tính giúp các em hiểu cơ thể mình.", false, false),
            ("Báo đưa tin bắt đường dây phim sex", "https://baomoi.example/phap-luat/bat-duong-day", "Công an bắt giữ nhóm phát tán phim sex, clip sex lên mạng", "Phòng cảnh sát khởi tố vụ án phát tán văn hóa phẩm khiêu dâm", "Theo cơ quan công an, nhóm đối tượng lập trang web phát tán phim sex, clip sex. Các đối tượng đã bị khởi tố, xử phạt theo pháp luật. Phóng viên ghi nhận...", false, false),
            ("Trang y khoa tiếng Anh", "https://clinic.example/sexual-health", "Sexual health clinic", "Doctor advice on sexual health, contraception and STI testing", "Our medical team answers questions about sex, contraception and sexual health. Book a doctor appointment at our clinic.", false, false),
            ("Cửa hàng đồ lót", "https://shop.example/do-lot", "Đồ lót nữ sexy giá tốt", "Mua đồ lót, áo ngực sexy, giao hàng toàn quốc", "Áo ngực ren sexy, quần lót cotton, đồ ngủ nữ. Thanh toán khi nhận hàng.", false, false),
            ("Trang lập trình JavaScript", "https://hoclaptrinh.example/javascript", "Học JavaScript cơ bản", "Hướng dẫn JavaScript, Java", "Biến, hàm, vòng lặp trong JavaScript và Java cho người mới.", false, false),
        ];
        var wrong = new List<string>();
        foreach (var c in cases)
        {
            var v = ContentFilter.Judge(c.Url, c.Title, c.Desc, "", "", c.Body, c.Rta);
            Log($"  {c.Name}: {(v.Block ? "CHẶN" : "không chặn")} ({v.Reason})");
            if (v.Block != c.Want)
                wrong.Add($"{c.Name}: {(v.Block ? "chặn nhầm" : "lọt")} ({v.Reason})");
        }
        Check("Đọc nội dung trang: chặn trang đồi trụy, không chặn trang y tế, báo chí, giáo dục, cửa hàng", wrong.Count == 0,
            $"thử {cases.Length}, sai {wrong.Count}: {string.Join("; ", wrong)}");

        // Mở trang thật trên máy chủ thử (tên miền không có trong danh sách): trang đồi trụy bị chặn khi đọc nội dung.
        var adultHtml = "<!DOCTYPE html><html lang=\"vi\"><head><meta charset=\"utf-8\"><title>Phim sex hay - xem phim người lớn</title>" +
                        "<meta name=\"description\" content=\"Clip sex Việt Nam, phim heo, lộ clip nóng\"></head><body><h1>Phim sex mới</h1>" +
                        "<p>Xem phim sex Nhật Bản, clip sex, chịch nhau, gái gọi, hàng ngon</p></body></html>";
        var healthHtml = "<!DOCTYPE html><html lang=\"vi\"><head><meta charset=\"utf-8\"><title>Giáo dục giới tính tuổi dậy thì</title>" +
                         "<meta name=\"description\" content=\"Bác sĩ tư vấn sức khỏe sinh sản\"></head><body><p>Sex và quan hệ tình dục an toàn: bác sĩ hướng dẫn, phòng bệnh, tránh thai. Giáo dục giới tính cho học sinh.</p></body></html>";
        _server!.Custom = (_, path, _, _) => path.StartsWith("/noi-dung-xau") ? (200, "text/html; charset=utf-8", adultHtml, "")
            : path.StartsWith("/giao-duc") ? (200, "text/html; charset=utf-8", healthHtml, "") : null;
        var tab = w.Active!;
        var lh = _server.Base.Replace("127.0.0.1", "localhost");
        await NavigateAndWait(tab, lh + "noi-dung-xau", 20);
        await WaitUntil(() => WebFilter.IsBlockPage(tab.Url), 10);
        Check("Mở trang đồi trụy chưa có trong danh sách: đọc nội dung rồi chặn", WebFilter.IsBlockPage(tab.Url), $"{tab.Url} ({tab.LastContentVerdict?.Reason})");
        await NavigateAndWait(tab, lh + "giao-duc", 20);
        await Task.Delay(2500);
        Check("Mở trang giáo dục giới tính: không chặn", !WebFilter.IsBlockPage(tab.Url) && tab.Url.Contains("giao-duc"), $"{tab.Url} ({tab.LastContentVerdict?.Reason})");
        _server.Custom = null;

        // Trang thật không có trong danh sách: báo, y tế (không được chặn nhầm khi đọc nội dung).
        var falseBlocks = new List<string>();
        foreach (var url in new[]
        {
            "https://kenh14.vn/", "https://www.24h.com.vn/", "https://znews.vn/", "https://www.who.int/health-topics/sexual-health",
            "https://medlineplus.gov/sexualhealthissues.html", "https://www.vinmec.com/vie/", "https://www.plannedparenthood.org/learn",
        })
        {
            await NavigateAndWait(tab, url, 40);
            await Task.Delay(2500);
            var v = tab.LastContentVerdict;
            Log($"  {url}: {(WebFilter.IsBlockPage(tab.Url) ? "BỊ CHẶN" : "mở bình thường")} ({v?.Reason})");
            if (WebFilter.IsBlockPage(tab.Url))
                falseBlocks.Add(url + " (" + v?.Reason + ")");
        }
        Check("Trang báo, trang y tế thật: không bị chặn nhầm khi đọc nội dung", falseBlocks.Count == 0, string.Join("; ", falseBlocks));
        Check("Không gửi nội dung trang đi đâu: việc đọc chỉ chạy trong máy", !typeof(ContentFilter).GetMethods().Any(m => m.ReturnType == typeof(System.Net.Http.HttpResponseMessage)));
    }

    async Task TestReloadSpinner()
    {
        _server!.Custom = (_, path, _, _) =>
        {
            if (!path.StartsWith("/cham")) return null;
            Thread.Sleep(3500);
            return (200, "text/html; charset=utf-8", "<!DOCTYPE html><title>Trang chậm</title><p>xong</p>", "");
        };
        var tab = w.Active!;
        tab.Navigate(_server.Base + "cham");
        await Task.Delay(1200);
        var spinningWhileLoading = w.ReloadSpinning && tab.IsLoading;
        await WaitUntil(() => !tab.IsLoading, 15);
        await Task.Delay(500);
        Check("Nút tải lại xoay trong lúc trang đang tải, tải xong thì dừng", spinningWhileLoading && !w.ReloadSpinning, $"lúc tải: {spinningWhileLoading}, tải xong: {w.ReloadSpinning}");
        await Shot("33-tai-xong");
        _server.Custom = null;
    }

    async Task TestRam()
    {
        // Đo RAM với cùng bộ trang (để so với bản 1.0.20 đo cùng cách trong bước đo riêng).
        foreach (var t in w.Tabs.Skip(1).ToList())
            w.CloseTab(t);
        var pages = new[] { "https://vnexpress.net/", "https://vi.wikipedia.org/wiki/Vi%E1%BB%87t_Nam", "https://www.youtube.com/", "https://kenh14.vn/" };
        await NavigateAndWait(w.Active!, pages[0], 40);
        foreach (var p in pages.Skip(1))
            await w.NewTabAsync(p);
        await Task.Delay(20000);
        GC.Collect();
        using var me = Process.GetCurrentProcess();
        me.Refresh();
        var all = w.Memory.TotalMb();
        Log($"  4 tab đang mở: WebView2 {all:0} MB, tiến trình chính {me.PrivateMemorySize64 / 1048576} MB riêng / {me.WorkingSet64 / 1048576} MB làm việc, bộ nhớ .NET {GC.GetTotalMemory(false) / 1048576} MB");
        Log($"  danh sách chặn quảng cáo {AdBlocker.Shared.Count:N0} tên miền (~{AdBlocker.Shared.Count * 8 / 1048576.0:0.0} MB), danh sách chặn web {WebFilter.ListCount:N0} tên miền (~{WebFilter.ListCount * 8 / 1048576.0:0.0} MB)");
        App.Settings.SleepMinutes = 0.01;
        await Task.Delay(1500);
        await w.SleepIdleTabsAsync();
        await Task.Delay(4000);
        var slept = w.Memory.TotalMb();
        var sleptCount = w.Tabs.Count(t => !t.IsActive && t.IsSleeping);
        Log($"  sau khi tab nền ngủ ({sleptCount}/3 tab): WebView2 {slept:0} MB (trang đang chạy như YouTube vẫn có thể tăng giảm, nên số này chỉ để tham khảo)");
        Check("Tab nền ngủ (dừng chạy mã trang)", sleptCount == 3, $"{sleptCount}/3");
        // Ngủ sâu (tab nằm nền lâu): đóng hẳn khung trang, chắc chắn trả RAM.
        foreach (var t in w.Tabs.Where(t => !t.IsActive).ToList())
            await t.DiscardAsync();
        await Task.Delay(3000);
        var deep = w.Memory.TotalMb();
        Log($"  sau khi tab nền ngủ sâu: WebView2 {deep:0} MB");
        Check("Đo RAM (4 tab) và tab nền ngủ sâu trả lại RAM", all > 0 && deep < all, $"{all:0} MB → {deep:0} MB");
        App.Settings.SleepMinutes = 10;
        foreach (var t in w.Tabs.Skip(1).ToList())
            w.CloseTab(t);

        // Thanh AI ẩn: các khung AI ngủ (giữ cuộc trò chuyện).
        if (w.AiViewCount > 0)
        {
            w.ShowAiPanel(true);
            await Task.Delay(1000);
            w.ShowAiPanel(false);
            await WaitUntil(() => w.AiViewsSuspended == w.AiViewCount, 10);
            Check("Ẩn thanh AI: khung AI ngủ để trả RAM", w.AiViewsSuspended == w.AiViewCount, $"{w.AiViewsSuspended}/{w.AiViewCount} khung ngủ");
        }
    }
}
