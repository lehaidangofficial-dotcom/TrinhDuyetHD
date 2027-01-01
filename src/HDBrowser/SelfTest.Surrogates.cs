namespace HDBrowser;

/// <summary>Chặn mã thống kê mà không làm hỏng nút bấm của trang (đăng nhập bằng Google, thanh toán...).</summary>
public sealed partial class SelfTest
{
    async Task TestSurrogates()
    {
        Check("Mã thống kê Google bị chặn được thay bằng mã giả", Surrogates.For(new Uri("https://www.googletagmanager.com/gtag/js?id=G-X")) != null &&
            Surrogates.For(new Uri("https://www.google-analytics.com/analytics.js")) != null && Surrogates.For(new Uri("https://www.googletagmanager.com/other.js")) == null);
        Check("Không chặn công cụ hỏi đồng ý cookie", Surrogates.IsConsentTool("cdn.cookielaw.org") && Surrogates.IsConsentTool("consent.cookiebot.com") && !Surrogates.IsConsentTool("doubleclick.net"));

        Check("Nhận ra trang đăng nhập của trang web bất kỳ (không chặn quảng cáo ở đó)",
            LoginSites.IsLoginPage("https://stackoverflow.com/users/login") && LoginSites.IsLoginPage("https://shop.example/dang-nhap") &&
            LoginSites.IsLoginPage("https://a.example/account/signin.aspx") && !LoginSites.IsLoginPage("https://vnexpress.net/the-thao") &&
            !LoginSites.IsLoginPage("https://blog.example/author/loginov"));
        var called = new TaskCompletionSource();
        _server!.Custom = (_, path, _, _) =>
        {
            if (path.StartsWith("/nut-thong-ke"))
                return (200, "text/html; charset=utf-8", """
                    <!DOCTYPE html><html><head><meta charset="utf-8"><title>Nút chờ thống kê</title>
                    <script async src="https://www.googletagmanager.com/gtag/js?id=G-HDTEST1"></script>
                    <script>window.dataLayer = window.dataLayer || []; function gtag(){ dataLayer.push(arguments); }
                    gtag('js', new Date()); gtag('config', 'G-HDTEST1');
                    setTimeout(function(){ gtag('event', 'login', { event_callback: function(){ fetch('/da-goi-lai'); } }); }, 2500);</script>
                    </head><body>Bấm đăng nhập</body></html>
                    """, "");
            if (path.StartsWith("/da-goi-lai"))
            {
                called.TrySetResult();
                return (200, "text/plain", "ok", "");
            }
            return null;
        };
        try
        {
            var tab = w.Active!;
            await NavigateAndWait(tab, _server.Base + "nut-thong-ke", 20);
            var ok = await Task.WhenAny(called.Task, Task.Delay(12000)) == called.Task;
            Check("Trang chờ mã thống kê báo xong mới chuyển trang: vẫn chạy khi đang chặn quảng cáo", ok);
        }
        finally { _server.Custom = null; }
    }
}
