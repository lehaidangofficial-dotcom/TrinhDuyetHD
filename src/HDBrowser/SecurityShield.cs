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

    public const string AntiFingerprintScript = """
        (() => {
            if (window.__hdAntiFp) return;
            window.__hdAntiFp = true;
            try {
                Object.defineProperty(navigator, 'webdriver', { get: () => false });
                if (navigator.hardwareConcurrency > 8) {
                    Object.defineProperty(navigator, 'hardwareConcurrency', { get: () => 8 });
                }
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
