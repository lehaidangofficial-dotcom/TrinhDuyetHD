using System.IO;
using System.Reflection;

namespace HDBrowser;

/// <summary>Mã JS đi kèm (Scripts/*.js, nhúng trong HDBrowser.dll).</summary>
static class EmbeddedScripts
{
    static readonly Dictionary<string, string> Cache = [];

    public static string Get(string name)
    {
        lock (Cache)
        {
            if (Cache.TryGetValue(name, out var s))
                return s;
            using var st = Assembly.GetExecutingAssembly().GetManifestResourceStream("HDBrowser.Scripts." + name)
                ?? throw new FileNotFoundException("Thiếu mã nhúng " + name);
            using var rd = new StreamReader(st);
            return Cache[name] = rd.ReadToEnd();
        }
    }
}

/// <summary>Bộ gõ tiếng Việt có sẵn (Telex / VNI) chạy ngay trong trang, không cần Unikey.</summary>
public static class VietTyping
{
    public static string Mode => App.Settings.VnTypingOn ? (App.Settings.VnTypingMethod == "vni" ? "vni" : "telex") : "off";

    public static string Script() => EmbeddedScripts.Get("vietime.js")
        .Replace("'__HD_VN_MODE__'", "'" + Mode + "'")
        .Replace("__HD_VN_NEWSTYLE__", App.Settings.VnToneNewStyle ? "true" : "false");

    public static string SetScript() =>
        $"window.__hdVn && window.__hdVn.set('{Mode}', {(App.Settings.VnToneNewStyle ? "true" : "false")})";
}

/// <summary>
/// Dịch cả trang sang tiếng Việt bằng dịch vụ dịch trang web miễn phí của Google (translate.goog):
/// không cần khoá API, không tốn phí. Trang cần đăng nhập thì bản dịch có thể không thấy nội dung riêng.
/// </summary>
public static class PageTranslate
{
    const string Suffix = ".translate.goog";

    public static bool IsTranslated(string url) =>
        Uri.TryCreate(url, UriKind.Absolute, out var u) && u.Host.EndsWith(Suffix, StringComparison.OrdinalIgnoreCase);

    /// <summary>Địa chỉ bản dịch tiếng Việt của một trang; null nếu trang không dịch được (máy nội bộ, địa chỉ IP…).</summary>
    public static string? ToTranslated(string url)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var u) || u.Scheme is not ("http" or "https"))
            return null;
        if (IsTranslated(url))
            return url;
        var host = u.IdnHost.ToLowerInvariant();
        if (u.HostNameType != UriHostNameType.Dns || !host.Contains('.') || !u.IsDefaultPort ||
            host.EndsWith(".local") || host.EndsWith(".example") || host == "localhost")
            return null;
        var enc = host.Replace("-", "--").Replace('.', '-');
        var q = u.Query;
        var extra = "_x_tr_sl=auto&_x_tr_tl=vi&_x_tr_hl=vi&_x_tr_pto=wapp" + (u.Scheme == "http" ? "&_x_tr_sch=http" : "");
        q = q.Length > 1 ? q + "&" + extra : "?" + extra;
        return $"https://{enc}{Suffix}{u.AbsolutePath}{q}{u.Fragment}";
    }

    /// <summary>Từ địa chỉ bản dịch về địa chỉ gốc.</summary>
    public static string? ToOriginal(string url)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var u) || !IsTranslated(url))
            return null;
        var enc = u.Host[..^Suffix.Length];
        var host = enc.Replace("--", "\u0001").Replace('-', '.').Replace('\u0001', '-');
        var parts = u.Query.TrimStart('?').Split('&', StringSplitOptions.RemoveEmptyEntries);
        var scheme = "https";
        var keep = new List<string>();
        foreach (var p in parts)
        {
            if (p.StartsWith("_x_tr_sch=", StringComparison.Ordinal)) scheme = p[10..] == "http" ? "http" : "https";
            else if (!p.StartsWith("_x_tr_", StringComparison.Ordinal)) keep.Add(p);
        }
        var q = keep.Count > 0 ? "?" + string.Join("&", keep) : "";
        return $"{scheme}://{host}{u.AbsolutePath}{q}{u.Fragment}";
    }
}
