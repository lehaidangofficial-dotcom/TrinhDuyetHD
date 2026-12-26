using System.Globalization;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace HDBrowser;

/// <summary>
/// Nhận ra trang đồi trụy không có trong danh sách tên miền, bằng cách đọc chữ của chính trang ngay trên máy:
/// nhãn RTA / rating=adult, tiêu đề, thẻ mô tả, từ khoá, địa chỉ và vài nghìn chữ đầu của trang (tiếng Việt có dấu,
/// không dấu, tiếng Anh). Không gửi địa chỉ hay nội dung trang đi đâu. Chạy một lần mỗi lần mở trang.
/// Chấm nhiều dấu hiệu cùng lúc và trừ điểm khi trang có ngữ cảnh y tế, báo chí, giáo dục, để không chặn nhầm.
/// Không xét hình ảnh: mô hình nhận dạng hình chạy trên máy tốn vài trăm MB RAM, ngược với yêu cầu nhẹ máy.
/// </summary>
public static class ContentFilter
{
    /// <summary>Mã đọc dữ liệu trang (chỉ chạy một lần khi trang dựng xong khung, ở khung chính).</summary>
    public const string ExtractScript = """
        (() => {
          const meta = n => { const e = document.querySelector('meta[name="' + n + '" i],meta[property="' + n + '" i]'); return e ? (e.content || '') : ''; };
          let rta = false;
          for (const e of document.querySelectorAll('meta')) {
            const c = ((e.getAttribute('content') || '') + ' ' + (e.getAttribute('name') || '')).toUpperCase();
            if (c.includes('RTA-5042-1996-1400-1577-RTA')) { rta = true; break; }
          }
          const body = document.body ? (document.body.innerText || '').slice(0, 4000) : '';
          return JSON.stringify({
            t: (document.title || '').slice(0, 300),
            d: (meta('description') + ' ' + meta('og:description')).slice(0, 600),
            k: meta('keywords').slice(0, 600),
            r: (meta('rating') + ' ' + meta('ratings') + ' ' + meta('audience')).slice(0, 120),
            a: rta,
            x: body
          });
        })()
        """;

    // Từ / cụm từ đồi trụy, viết không dấu (chữ của trang được bỏ dấu trước khi so). Điểm: 3 rõ ràng, 1 mơ hồ.
    static readonly (string Term, int Weight)[] AdultTerms =
    [
        ("porn", 3), ("porno", 3), ("pornhub", 3), ("xxx", 3), ("hentai", 3), ("blowjob", 3), ("creampie", 3), ("cumshot", 3),
        ("gangbang", 3), ("milf", 3), ("hardcore sex", 3), ("sex video", 3), ("sex videos", 3), ("sex tape", 3), ("free sex", 3),
        ("nude girls", 3), ("naked girls", 3), ("pussy", 3), ("threesome", 3), ("lesbian sex", 3), ("anal sex", 3),
        ("jav uncensored", 3), ("jav", 2), ("camgirl", 3), ("camgirls", 3), ("onlyfans", 2), ("nsfw", 2), ("fuck", 1), ("fucking", 1),
        ("phim sex", 3), ("clip sex", 3), ("xem sex", 3), ("sex viet", 3), ("sex hay", 3), ("phim nguoi lon", 3), ("phim heo", 3),
        ("phim cap 3", 3), ("phim xxx", 3), ("dit nhau", 3), ("chich nhau", 3), ("lon dep", 3), ("vu to", 3), ("gai goi", 3),
        ("lo clip nong", 3), ("clip nong", 2), ("hang ngon", 2), ("phim jav", 3), ("sex nhat ban", 3), ("sex trung quoc", 3),
        ("sex", 1), ("sexy", 1), ("18+", 1), ("nude", 1), ("adult", 1), ("erotic", 1), ("khieu dam", 1), ("thu dam", 1),
    ];

    // Ngữ cảnh y tế, báo chí, giáo dục, pháp luật (không dấu): có nhiều thì không chặn.
    static readonly string[] ContextTerms =
    [
        "suc khoe", "bac si", "y te", "benh vien", "giao duc gioi tinh", "suc khoe sinh san", "tu van", "nghien cuu",
        "phap luat", "cong an", "bat giu", "xu phat", "khoi to", "tin tuc", "phong vien", "bao chi", "hoc sinh", "giao duc",
        "health", "medical", "doctor", "clinic", "research", "education", "news", "police", "arrested", "court", "wikipedia",
        "contraception", "sexual health", "tranh thai", "benh lay qua duong tinh duc",
    ];

    static readonly Regex[] AdultRegex = AdultTerms.Select(t => new Regex(@"(?<![\p{L}\p{N}])" + Regex.Escape(t.Term) + @"(?![\p{L}\p{N}])", RegexOptions.Compiled | RegexOptions.CultureInvariant)).ToArray();
    static readonly Regex[] ContextRegex = ContextTerms.Select(t => new Regex(@"(?<![\p{L}\p{N}])" + Regex.Escape(t) + @"(?![\p{L}\p{N}])", RegexOptions.Compiled | RegexOptions.CultureInvariant)).ToArray();

    static readonly string[] SearchHosts = ["google.", "bing.com", "duckduckgo.com", "coccoc.com", "yahoo.com", "yandex.", "baidu.com", "search.brave.com", "ecosia.org"];

    /// <summary>Trang nào cần đọc: trang web thường. Không đọc trang tìm kiếm (đã ép tìm kiếm an toàn), trang đăng nhập, trang lớn quen thuộc.</summary>
    public static bool ShouldScan(string? url)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var u) || u.Scheme is not ("http" or "https"))
            return false;
        var host = u.IdnHost.ToLowerInvariant();
        if (host == App.NewTabHost || host == App.OldNewTabHost || LoginSites.IsLoginUrl(url) || WebFilter.IsNeverBlock(host))
            return false;
        foreach (var s in SearchHosts)
            if (host.StartsWith(s) || host.Contains("." + s) || host.EndsWith(s))
                return false;
        return true;
    }

    public sealed record Verdict(bool Block, int Score, int Strong, int Context, string Reason);

    /// <summary>Chấm trang từ dữ liệu <see cref="ExtractScript"/> trả về (chuỗi JSON của chuỗi JSON).</summary>
    public static Verdict Judge(string url, string scriptResult)
    {
        string t = "", d = "", k = "", r = "", x = "";
        var rta = false;
        try
        {
            var inner = JsonSerializer.Deserialize<string>(scriptResult) ?? "";
            using var doc = JsonDocument.Parse(inner);
            var o = doc.RootElement;
            string S(string n) => o.TryGetProperty(n, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() ?? "" : "";
            t = S("t"); d = S("d"); k = S("k"); r = S("r"); x = S("x");
            rta = o.TryGetProperty("a", out var a) && a.ValueKind == JsonValueKind.True;
        }
        catch
        {
            return new(false, 0, 0, 0, "không đọc được trang");
        }
        return Judge(url, t, d, k, r, x, rta);
    }

    public static Verdict Judge(string url, string title, string description, string keywords, string rating, string body, bool rta)
    {
        if (rta)
            return new(true, 100, 0, 0, "trang tự gắn nhãn RTA dành cho người lớn");
        var rt = Plain(rating);
        if (Regex.IsMatch(rt, @"(?<![a-z])(adult|mature|rta|18\+)(?![a-z])"))
            return new(true, 100, 0, 0, "trang tự ghi rating dành cho người lớn");

        var path = Uri.TryCreate(url, UriKind.Absolute, out var u) ? Plain(Uri.UnescapeDataString(u.AbsolutePath + " " + u.Query).Replace('-', ' ').Replace('_', ' ').Replace('/', ' ')) : "";
        var fields = new (string Text, int Weight)[] { (Plain(title), 3), (Plain(description + " " + keywords), 2), (path, 2), (Plain(body), 1) };
        var score = 0;
        var strong = new HashSet<string>();
        for (var i = 0; i < AdultTerms.Length; i++)
        {
            var (term, weight) = AdultTerms[i];
            foreach (var (text, fw) in fields)
            {
                if (text.Length == 0 || !text.Contains(term.Split(' ')[0], StringComparison.Ordinal) || !AdultRegex[i].IsMatch(text))
                    continue;
                score += weight * fw;
                if (weight >= 2)
                    strong.Add(term);
            }
        }
        var all = string.Join(" ", fields.Select(f => f.Text));
        var context = ContextRegex.Count(re => re.IsMatch(all));
        var block = (strong.Count >= 3 && score >= 12 && context <= 1) || (strong.Count >= 5 && score >= 24 && context <= 3);
        var reason = $"điểm {score}, {strong.Count} dấu hiệu rõ ({string.Join(", ", strong.Take(6))}), {context} dấu hiệu y tế/báo chí/giáo dục";
        return new(block, score, strong.Count, context, reason);
    }

    /// <summary>Chữ thường, bỏ dấu tiếng Việt (đ → d), gộp khoảng trắng.</summary>
    public static string Plain(string s)
    {
        if (string.IsNullOrEmpty(s))
            return "";
        var norm = s.ToLowerInvariant().Replace('đ', 'd').Normalize(NormalizationForm.FormD);
        var sb = new StringBuilder(norm.Length);
        var space = false;
        foreach (var c in norm)
        {
            if (CharUnicodeInfo.GetUnicodeCategory(c) == UnicodeCategory.NonSpacingMark)
                continue;
            if (char.IsWhiteSpace(c))
            {
                if (!space) sb.Append(' ');
                space = true;
                continue;
            }
            space = false;
            sb.Append(c);
        }
        return sb.ToString();
    }
}
