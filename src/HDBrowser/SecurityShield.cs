namespace HDBrowser;

/// <summary>
/// Lớp bảo vệ quyền riêng tư và nâng cao trải nghiệm:
/// - Tự động nâng cấp HTTP lên HTTPS (HTTPS-Only)
/// - Chống lấy dấu vân tay trình duyệt (Anti-Fingerprinting)
/// - Cử chỉ chuột (Mouse Gestures)
/// </summary>
public static class SecurityShield
{
    public static bool TryUpgradeToHttps(string url, out string upgraded)
    {
        upgraded = url;
        if (!App.Settings.HttpsOnlyMode) return false;
        if (!Uri.TryCreate(url, UriKind.Absolute, out var u)) return false;
        if (!u.Scheme.Equals("http", StringComparison.OrdinalIgnoreCase)) return false;

        var host = u.IdnHost;
        if (host.Equals("localhost", StringComparison.OrdinalIgnoreCase) ||
            host == "127.0.0.1" || host == "::1" ||
            host.StartsWith("192.168.", StringComparison.Ordinal) ||
            host.StartsWith("10.", StringComparison.Ordinal))
            return false;

        var b = new UriBuilder(u) { Scheme = "https", Port = u.IsDefaultPort ? 443 : u.Port };
        upgraded = b.Uri.AbsoluteUri;
        return true;
    }

    /// <summary>Trang http (không mã hoá) trên mạng: hiện cảnh báo "Không an toàn". Máy này (localhost) không tính.</summary>
    public static bool IsInsecurePage(string? url)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var u)) return false;
        if (!u.Scheme.Equals("http", StringComparison.OrdinalIgnoreCase)) return false;
        var host = u.IdnHost;
        return !(host.Equals("localhost", StringComparison.OrdinalIgnoreCase) || host == "127.0.0.1" || host == "[::1]" || host == "::1");
    }

    /// <summary>
    /// Chống lấy dấu vân tay: chỉ chặn đọc pin. Trước đây còn sửa navigator.webdriver và
    /// navigator.hardwareConcurrency ngay trên đối tượng navigator: Google, Cloudflare (Claude dùng)
    /// coi dấu vết sửa đổi đó là máy tự động, nên đăng nhập lúc được lúc không, Claude bị đá ra.
    /// WebView2 vốn đã báo webdriver = false nên không cần sửa. Trang đăng nhập / kiểm tra người thật: không chạy.
    /// </summary>
    public static string AntiFingerprintScript => AntiFingerprintTemplate.Replace("__HD_LOGIN__", LoginSites.JsTest);

    const string AntiFingerprintTemplate = """
        (() => {
            if (window.__hdAntiFp) return;
            window.__hdAntiFp = true;
            if (__HD_LOGIN__) return;
            try {
                if (navigator.getBattery) {
                    navigator.getBattery = () => Promise.reject(new Error('Disabled for privacy'));
                }
            } catch {}
        })();
        """;

    public const string MouseGesturesScript = """
        (() => {
            if (window.__hdGestures) return;
            window.__hdGestures = true;
            let sx = 0, sy = 0, tracking = false, moved = false;
            window.addEventListener('mousedown', (e) => {
                if (e.button === 2) { sx = e.clientX; sy = e.clientY; tracking = true; moved = false; }
            }, true);
            window.addEventListener('mousemove', (e) => {
                if (!tracking) return;
                if (Math.hypot(e.clientX - sx, e.clientY - sy) > 45) moved = true;
            }, true);
            window.addEventListener('contextmenu', (e) => {
                if (moved) { e.preventDefault(); moved = false; }
            }, true);
            window.addEventListener('mouseup', (e) => {
                if (!tracking || e.button !== 2) return;
                tracking = false;
                const dx = e.clientX - sx, dy = e.clientY - sy;
                if (Math.abs(dx) < 55 && Math.abs(dy) < 55) return;
                if (Math.abs(dx) > Math.abs(dy)) {
                    if (dx < 0) history.back();
                    else history.forward();
                } else {
                    if (dy > 0 && window.chrome?.webview) window.chrome.webview.postMessage('hd-gesture-close');
                    else if (dy < 0) window.scrollTo({ top: 0, behavior: 'smooth' });
                }
            }, true);
        })();
        """;
}

/// <summary>
/// Trang đăng nhập và trang kiểm tra "bạn có phải người thật" (Google, Claude, Cloudflare, Microsoft, Apple,
/// reCAPTCHA, hCaptcha). Ở các trang này trình duyệt không chèn mã sửa trang và không lọc quảng cáo,
/// vì hệ thống chống máy tự động của họ thấy trang bị sửa là từ chối đăng nhập.
/// </summary>
public static class LoginSites
{
    static readonly string[] Hosts =
    [
        "accounts.google.com", "accounts.youtube.com", "myaccount.google.com", "gds.google.com",
        "claude.ai", "anthropic.com", "challenges.cloudflare.com",
        "login.microsoftonline.com", "login.live.com", "account.live.com", "login.microsoft.com",
        "appleid.apple.com", "idmsa.apple.com", "recaptcha.net", "hcaptcha.com",
    ];

    public static bool IsLoginHost(string? host)
    {
        if (string.IsNullOrEmpty(host))
            return false;
        host = host.TrimEnd('.').ToLowerInvariant();
        foreach (var h in Hosts)
            if (host == h || host.EndsWith("." + h, StringComparison.Ordinal))
                return true;
        return false;
    }

    public static bool IsLoginUrl(string? url)
    {
        if (string.IsNullOrEmpty(url) || !Uri.TryCreate(url, UriKind.Absolute, out var u) || u.Scheme is not ("http" or "https"))
            return false;
        if (IsLoginHost(u.IdnHost))
            return true;
        // reCAPTCHA của Google nằm ở www.google.com/recaptcha/...
        return u.IdnHost.Equals("www.google.com", StringComparison.OrdinalIgnoreCase) &&
               u.AbsolutePath.StartsWith("/recaptcha", StringComparison.OrdinalIgnoreCase);
    }

    static readonly string[] LoginPathWords =
        ["login", "log-in", "signin", "sign-in", "signup", "sign-up", "register", "auth", "oauth", "oauth2", "sso", "dang-nhap", "dangnhap", "dang-ky"];

    /// <summary>
    /// Trang đăng nhập của trang web bất kỳ (đường dẫn có login, signin, auth, dang-nhap...): không chặn quảng cáo ở đây,
    /// vì chặn mã thống kê hay mã của bên thứ ba trên trang đăng nhập hay làm nút "Đăng nhập bằng Google/Facebook" đứng im.
    /// Trang xấu (đồi trụy, cá cược, lừa đảo) vẫn bị chặn như thường.
    /// </summary>
    public static bool IsLoginPage(string? url)
    {
        if (IsLoginUrl(url))
            return true;
        if (string.IsNullOrEmpty(url) || !Uri.TryCreate(url, UriKind.Absolute, out var u) || u.Scheme is not ("http" or "https"))
            return false;
        foreach (var seg in u.AbsolutePath.Split('/', StringSplitOptions.RemoveEmptyEntries))
        {
            var word = seg.ToLowerInvariant();
            var dot = word.IndexOf('.');
            if (dot > 0)
                word = word[..dot]; // login.php, signin.aspx
            if (LoginPathWords.Contains(word))
                return true;
        }
        return false;
    }

    /// <summary>Biểu thức JavaScript: trang hiện tại là trang đăng nhập / kiểm tra người thật.</summary>
    public static string JsTest { get; } =
        "(/(^|\\.)(" + string.Join("|", Hosts.Select(h => h.Replace(".", "\\."))) + ")$/i.test(location.hostname) || " +
        "(location.hostname === 'www.google.com' && location.pathname.indexOf('/recaptcha') === 0))";
}
