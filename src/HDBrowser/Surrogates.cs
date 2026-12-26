namespace HDBrowser;

/// <summary>
/// Khi chặn mã thống kê (Google Analytics, Google Tag Manager) thì trả về một đoạn mã "giả" rỗng thay vì lỗi:
/// nhiều trang chờ mã thống kê báo xong mới chuyển trang (nút đăng nhập bằng Google, nút thanh toán...),
/// chặn hẳn thì bấm nút không có gì xảy ra. Mã giả không gửi gì đi đâu, chỉ gọi lại hàm trang đang chờ.
/// Công cụ hỏi đồng ý cookie (OneTrust, Cookiebot...) không phải quảng cáo: không chặn, vì nhiều trang cần nó mới chạy.
/// </summary>
public static class Surrogates
{
    const string DataLayerStub = """
        (function(){
          var w = window, dl = w.dataLayer = w.dataLayer || [];
          function fire(f){ if (typeof f === 'function') setTimeout(function(){ try { f(); } catch (e) {} }, 1); }
          function scan(o){
            try {
              if (!o || typeof o !== 'object') return;
              fire(o.eventCallback); fire(o.event_callback);
              if (typeof o.length === 'number') {
                // gtag('get', id, 'client_id', callback): trang chờ hàm này được gọi (không có giá trị thật).
                if (o[0] === 'get' && typeof o[3] === 'function') { var g = o[3]; setTimeout(function(){ try { g(undefined); } catch (e) {} }, 1); }
                for (var i = 0; i < o.length; i++) if (o[i] && typeof o[i] === 'object') { fire(o[i].eventCallback); fire(o[i].event_callback); }
              }
            } catch (e) {}
          }
          for (var i = 0; i < dl.length; i++) scan(dl[i]);
          var push = dl.push;
          dl.push = function(){ for (var i = 0; i < arguments.length; i++) scan(arguments[i]); return push.apply(this, arguments); };
          if (typeof w.gtag !== 'function') w.gtag = function(){ dl.push(arguments); };
          w.google_tag_manager = w.google_tag_manager || {};
        })();
        """;

    const string AnalyticsStub = """
        (function(){
          var w = window, name = w.GoogleAnalyticsObject || 'ga', old = w[name];
          var tracker = { get: function(){}, set: function(){}, send: function(){} };
          function ga(){
            var a = arguments, o = a[a.length - 1];
            if (o && typeof o === 'object' && typeof o.hitCallback === 'function') setTimeout(function(){ try { o.hitCallback(); } catch (e) {} }, 1);
            if (typeof a[0] === 'function') try { a[0](tracker); } catch (e) {}
          }
          ga.create = function(){ return tracker; }; ga.getByName = function(){ return tracker; };
          ga.getAll = function(){ return [tracker]; }; ga.remove = function(){}; ga.loaded = true;
          w[name] = ga;
          if (old && Array.isArray(old.q)) old.q.forEach(function(a){ ga.apply(null, a); });
        })();
        """;

    static readonly string[] ConsentHosts =
    [
        "cookielaw.org", "onetrust.com", "cookiebot.com", "privacy-mgmt.com", "privacy-center.org",
        "usercentrics.eu", "consensu.org", "trustarc.com", "cookieyes.com", "quantcast.mgr.consensu.org",
    ];

    /// <summary>Công cụ hỏi đồng ý cookie: không chặn.</summary>
    public static bool IsConsentTool(string host) =>
        ConsentHosts.Any(h => host.Equals(h, StringComparison.OrdinalIgnoreCase) || host.EndsWith("." + h, StringComparison.OrdinalIgnoreCase));

    /// <summary>Mã giả thay cho mã thống kê bị chặn (null nếu không có).</summary>
    public static string? For(Uri u)
    {
        var host = u.IdnHost.ToLowerInvariant();
        var path = u.AbsolutePath.ToLowerInvariant();
        if (host == "www.googletagmanager.com" && (path == "/gtag/js" || path == "/gtm.js"))
            return DataLayerStub;
        if ((host == "www.google-analytics.com" || host == "ssl.google-analytics.com") &&
            (path == "/analytics.js" || path == "/analytics_debug.js"))
            return AnalyticsStub;
        return null;
    }
}
