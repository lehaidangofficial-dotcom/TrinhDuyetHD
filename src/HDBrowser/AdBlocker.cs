using System.IO;
using System.Net.Http;
using System.Text;
using System.Text.Json;

namespace HDBrowser;

/// <summary>
/// Chặn quảng cáo theo tên miền, đường dẫn và ẩn khung quảng cáo (cosmetic CSS).
/// Danh sách gộp từ EasyList, EasyPrivacy, ABPVN (Việt Nam) và file hosts của StevenBlack,
/// lưu sẵn trên máy và tải lại mỗi tuần.
/// </summary>
public sealed class AdBlocker
{
    public static readonly string[] Sources =
    [
        "https://raw.githubusercontent.com/abpvn/abpvn/master/filter/abpvn.txt",
        "https://easylist.to/easylist/easylist.txt",
        "https://easylist.to/easylist/easyprivacy.txt",
        "https://raw.githubusercontent.com/StevenBlack/hosts/master/hosts",
    ];

    static readonly TimeSpan RefreshEvery = TimeSpan.FromDays(7);
    const int MaxListBytes = 25 * 1024 * 1024; // 25 MB tối đa cho mỗi danh sách chặn
    const int MaxGlobalCosmetic = 900;
    const int MaxSiteCosmeticPerPage = 300;
    const int MaxSelectorLen = 220;

    /// <summary>Các selector quảng cáo / banner nổi / catfish phổ biến (kể cả khi chưa kịp tải danh sách).</summary>
    static readonly string[] BuiltInCosmetic =
    [
        "ins.adsbygoogle",
        ".adsbygoogle",
        "[id^=\"div-gpt-ad\"]",
        "[id^=\"google_ads_iframe\"]",
        "[data-ad-slot]",
        "[data-ad-client]",
        "iframe[src*=\"doubleclick.net\"]",
        "iframe[src*=\"googlesyndication.com\"]",
        "iframe[src*=\"adnxs.com\"]",
        "iframe[src*=\"taboola.com\"]",
        "iframe[src*=\"outbrain.com\"]",
        "iframe[src*=\"mgid.com\"]",
        "iframe[src*=\"admicro.vn\"]",
        "iframe[src*=\"eclick.vn\"]",
        "iframe[src*=\"ants.vn\"]",
        "iframe[src*=\"adbro.me\"]",
        "iframe[src*=\"ambientplatform.vn\"]",
        "iframe[src*=\"yldbt.com\"]",
        ".catfish",
        ".catfish-ad",
        ".catfish-ads",
        ".ad-catfish",
        ".ads-catfish",
        ".floating-ad",
        ".floating-ads",
        ".float-ad",
        ".float-ads",
        ".sticky-ad",
        ".sticky-ads",
        ".ad-sticky",
        ".ads-sticky",
        ".balloon-ad",
        ".balloon-ads",
        ".ads-bottom",
        ".ad-bottom",
        ".banner-float",
        ".qc-float",
        ".qc-popup",
        ".qc-bottom",
        ".qc-sticky",
        ".popup-ad",
        ".popup-ads",
        ".popup-banner",
        ".ad-overlay",
        ".ads-overlay",
        ".interstitial-ad",
        ".ad_float",
        ".ads_float",
        ".taboola-container",
        ".OUTBRAIN",
        "[id^=\"mgid-\"]",
        "[id^=\"admzone\"]",
        ".admzone",
        ".admicro-ad",
        ".eclick-ad",
        "[id^=\"eclick_\"]",
        "[id^=\"zone-ad\"]",
    ];

    /// <summary>Đường dẫn tài nguyên quảng cáo rõ ràng (chỉ áp dụng cho tài nguyên con, không chặn trang chính).</summary>
    static readonly string[] AdSubPaths =
    [
        "/pagead/",
        "/adserver/",
        "/adsense/",
        "/doubleclick/",
        "/gpt/pubads",
        "/popunder.js",
        "/pop.js",
        "/popup-ad",
        "/banner-ad",
        "/catfish.js",
        "/catfish/",
    ];

    static readonly HashSet<string> AllowedRuleOptions = new(StringComparer.OrdinalIgnoreCase)
    {
        "third-party", "3p", "script", "image", "subdocument", "frame",
        "xmlhttprequest", "xhr", "popup", "document", "stylesheet",
        "media", "object", "font", "ping", "beacon", "all", "important",
    };

    // Tên miền chặn / ngoại lệ lưu dạng số băm 64 bit đã sắp xếp (thay cho bảng chuỗi): ~200.000 tên miền
    // chỉ tốn ~1,6 MB RAM thay vì ~20 MB.
    volatile ulong[] _domains = [];
    volatile ulong[] _allowedDomains = [];

    static ulong[] ToHashes(HashSet<string> set)
    {
        var arr = set.Select(d => WebFilter.Hash(d)).ToArray();
        Array.Sort(arr);
        return arr;
    }
    volatile string[] _globalCosmetic = [.. BuiltInCosmetic];
    volatile string _cachedGlobalCss = "";
    volatile Dictionary<string, string[]> _siteCosmetic = new(StringComparer.OrdinalIgnoreCase);
    volatile Dictionary<string, HashSet<string>> _siteCosmeticExcept = new(StringComparer.OrdinalIgnoreCase);

    public static AdBlocker Shared { get; } = new();

    public int Count => _domains.Length;
    public int CosmeticCount => _globalCosmetic.Length + _siteCosmetic.Values.Sum(v => v.Length);

    Task _ready = Task.CompletedTask;

    /// <summary>Nạp danh sách ở luồng nền để không làm chậm lúc mở app.</summary>
    public void StartInBackground() => _ready = Task.Run(Start);
    public DateTime ListDate { get; private set; }

    static string CacheDir => Path.Combine(AppSettings.DataDir, "adblock");
    static string CacheFile => Path.Combine(CacheDir, "domains.txt");
    static string AllowFile => Path.Combine(CacheDir, "allow.txt");
    static string CosmeticFile => Path.Combine(CacheDir, "cosmetic.json");

    /// <summary>Nạp danh sách có sẵn (bản gốc kèm app + bản đã tải), rồi tải bản mới nếu đã cũ hoặc thiếu CSS ẩn QC.</summary>
    public void Start()
    {
        var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var basePath = Path.Combine(AppContext.BaseDirectory, "Assets", "adblock-base.txt");
        if (File.Exists(basePath))
            AddLines(set, File.ReadLines(basePath));
        if (File.Exists(CacheFile))
        {
            AddLines(set, File.ReadLines(CacheFile));
            ListDate = File.GetLastWriteTime(CacheFile);
        }
        _domains = ToHashes(set);

        var allow = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (File.Exists(AllowFile))
            AddLines(allow, File.ReadLines(AllowFile));
        _allowedDomains = ToHashes(allow);

        LoadCosmeticCache();

        if (!File.Exists(CacheFile) || !File.Exists(CosmeticFile) || DateTime.Now - ListDate > RefreshEvery)
            _ = Task.Run(() => UpdateAsync());
    }

    /// <summary>Tải lại danh sách từ mạng. Trả về số tên miền, hoặc -1 nếu không tải được.</summary>
    public async Task<int> UpdateAsync()
    {
        try
        {
            using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(60) };
            http.DefaultRequestHeaders.UserAgent.ParseAdd("HDBrowser/1.0");
            var baseSet = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var basePath = Path.Combine(AppContext.BaseDirectory, "Assets", "adblock-base.txt");
            if (File.Exists(basePath))
                AddLines(baseSet, File.ReadLines(basePath));

            var fetched = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var allowed = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var globalCss = new HashSet<string>(StringComparer.Ordinal);
            foreach (var s in BuiltInCosmetic)
                globalCss.Add(s);
            var siteCss = new Dictionary<string, HashSet<string>>(StringComparer.OrdinalIgnoreCase);
            var siteExcept = new Dictionary<string, HashSet<string>>(StringComparer.OrdinalIgnoreCase);

            foreach (var url in Sources)
            {
                try
                {
                    using var resp = await http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead);
                    resp.EnsureSuccessStatusCode();
                    if (resp.Content.Headers.ContentLength > MaxListBytes)
                        continue;
                    using var stream = await resp.Content.ReadAsStreamAsync();
                    using var ms = new MemoryStream();
                    var buf = new byte[16384];
                    int read;
                    var tooBig = false;
                    while ((read = await stream.ReadAsync(buf)) > 0)
                    {
                        if (ms.Length + read > MaxListBytes)
                        {
                            tooBig = true;
                            break;
                        }
                        ms.Write(buf, 0, read);
                    }
                    if (!tooBig)
                    {
                        var isVn = url.Contains("abpvn", StringComparison.OrdinalIgnoreCase);
                        ParseList(fetched, allowed, globalCss, siteCss, siteExcept,
                            Encoding.UTF8.GetString(ms.ToArray()), prioritizeGlobal: isVn);
                    }
                }
                catch
                {
                    // Một nguồn lỗi thì vẫn dùng nguồn còn lại.
                }
            }
            if (fetched.Count == 0)
                return -1;

            // Không để danh sách ngoại lệ vô hiệu hoá bản gốc kèm app.
            allowed.ExceptWith(baseSet);

            Directory.CreateDirectory(CacheDir);
            await File.WriteAllLinesAsync(CacheFile + ".tmp", fetched.OrderBy(d => d));
            File.Move(CacheFile + ".tmp", CacheFile, true);

            await File.WriteAllLinesAsync(AllowFile + ".tmp", allowed.OrderBy(d => d));
            File.Move(AllowFile + ".tmp", AllowFile, true);

            var finalGlobal = globalCss.Take(MaxGlobalCosmetic).ToArray();
            var finalSite = siteCss.ToDictionary(
                kv => kv.Key,
                kv => kv.Value.Take(MaxSiteCosmeticPerPage).ToArray(),
                StringComparer.OrdinalIgnoreCase);
            var finalExcept = siteExcept.ToDictionary(
                kv => kv.Key,
                kv => kv.Value.ToArray(),
                StringComparer.OrdinalIgnoreCase);

            var cache = new CosmeticCache
            {
                Global = finalGlobal,
                Site = finalSite,
                Except = finalExcept,
            };
            await File.WriteAllTextAsync(CosmeticFile + ".tmp", JsonSerializer.Serialize(cache));
            File.Move(CosmeticFile + ".tmp", CosmeticFile, true);

            baseSet.UnionWith(fetched);
            _domains = ToHashes(baseSet);
            _allowedDomains = ToHashes(allowed);
            _globalCosmetic = finalGlobal;
            _cachedGlobalCss = BuildCssBlock(finalGlobal);
            _siteCosmetic = finalSite;
            _siteCosmeticExcept = finalExcept.ToDictionary(
                kv => kv.Key,
                kv => new HashSet<string>(kv.Value, StringComparer.Ordinal),
                StringComparer.OrdinalIgnoreCase);
            ListDate = DateTime.Now;
            return baseSet.Count;
        }
        catch
        {
            return -1;
        }
    }

    void LoadCosmeticCache()
    {
        try
        {
            if (!File.Exists(CosmeticFile))
                return;
            var fi = new FileInfo(CosmeticFile);
            if (fi.Length == 0 || fi.Length > 15 * 1024 * 1024)
                return;
            var cache = JsonSerializer.Deserialize<CosmeticCache>(File.ReadAllText(CosmeticFile));
            if (cache == null)
                return;

            var global = new HashSet<string>(StringComparer.Ordinal);
            foreach (var s in BuiltInCosmetic)
                global.Add(s);
            if (cache.Global != null)
                foreach (var s in cache.Global)
                    if (IsSafeSelector(s))
                        global.Add(s);
            _globalCosmetic = global.Take(MaxGlobalCosmetic).ToArray();
            _cachedGlobalCss = BuildCssBlock(_globalCosmetic);

            var site = new Dictionary<string, string[]>(StringComparer.OrdinalIgnoreCase);
            if (cache.Site != null)
            {
                foreach (var (k, v) in cache.Site)
                {
                    if (!IsPlainHost(k) || v == null)
                        continue;
                    var clean = v.Where(IsSafeSelector).Take(MaxSiteCosmeticPerPage).ToArray();
                    if (clean.Length > 0)
                        site[k] = clean;
                }
            }
            _siteCosmetic = site;

            var except = new Dictionary<string, HashSet<string>>(StringComparer.OrdinalIgnoreCase);
            if (cache.Except != null)
            {
                foreach (var (k, v) in cache.Except)
                {
                    if (!IsPlainHost(k) || v == null)
                        continue;
                    var clean = new HashSet<string>(v.Where(IsSafeSelector), StringComparer.Ordinal);
                    if (clean.Count > 0)
                        except[k] = clean;
                }
            }
            _siteCosmeticExcept = except;
        }
        catch
        {
            _globalCosmetic = [.. BuiltInCosmetic];
            _cachedGlobalCss = BuildCssBlock(_globalCosmetic);
        }
    }

    static void AddLines(HashSet<string> set, IEnumerable<string> lines)
    {
        foreach (var raw in lines)
        {
            var l = raw.Trim();
            if (l.Length > 0 && l.Length <= 253 && l[0] != '#' && IsPlainHost(l))
                set.Add(l.ToLowerInvariant());
        }
    }

    /// <summary>Tương thích hàm cũ: chỉ lấy tên miền chặn.</summary>
    public static void ParseList(HashSet<string> set, string text) =>
        ParseList(set, new HashSet<string>(StringComparer.OrdinalIgnoreCase),
            new HashSet<string>(StringComparer.Ordinal),
            new Dictionary<string, HashSet<string>>(StringComparer.OrdinalIgnoreCase),
            new Dictionary<string, HashSet<string>>(StringComparer.OrdinalIgnoreCase),
            text, false);

    /// <summary>
    /// Lấy tên miền chặn, ngoại lệ (<c>@@||tên^</c>), quy tắc ẩn CSS (<c>##selector</c>, <c>domain##selector</c>,
    /// <c>domain#@#selector</c>) và file hosts.
    /// </summary>
    public static void ParseList(
        HashSet<string> set,
        HashSet<string> allowed,
        HashSet<string> globalCosmetic,
        Dictionary<string, HashSet<string>> siteCosmetic,
        Dictionary<string, HashSet<string>> siteExcept,
        string text,
        bool prioritizeGlobal)
    {
        foreach (var raw in text.Split('\n'))
        {
            var l = raw.Trim();
            if (l.Length == 0 || l[0] == '!' || l[0] == '[' || (l[0] == '#' && !l.StartsWith("##")))
                continue;

            // Quy tắc ẩn phần tử CSS (cosmetic filter)
            if (l.Contains("#@#"))
            {
                var idx = l.IndexOf("#@#", StringComparison.Ordinal);
                var domains = l[..idx];
                var sel = l[(idx + 3)..].Trim();
                if (domains.Length > 0 && IsSafeSelector(sel))
                {
                    foreach (var d in domains.Split(','))
                    {
                        var h = d.Trim().ToLowerInvariant();
                        if (!IsPlainHost(h))
                            continue;
                        if (!siteExcept.TryGetValue(h, out var hs))
                            siteExcept[h] = hs = new HashSet<string>(StringComparer.Ordinal);
                        hs.Add(sel);
                    }
                }
                continue;
            }
            if (l.Contains("##") && !l.Contains("#?#") && !l.Contains("#$#") && !l.Contains("#%#"))
            {
                var idx = l.IndexOf("##", StringComparison.Ordinal);
                var domains = l[..idx].Trim();
                var sel = l[(idx + 2)..].Trim();
                if (!IsSafeSelector(sel))
                    continue;
                if (domains.Length == 0)
                {
                    if (prioritizeGlobal || globalCosmetic.Count < MaxGlobalCosmetic)
                        globalCosmetic.Add(sel);
                }
                else
                {
                    foreach (var d in domains.Split(','))
                    {
                        var h = d.Trim().ToLowerInvariant();
                        if (h.StartsWith('~') || !IsPlainHost(h))
                            continue;
                        if (!siteCosmetic.TryGetValue(h, out var hs))
                            siteCosmetic[h] = hs = new HashSet<string>(StringComparer.Ordinal);
                        if (hs.Count < MaxSiteCosmeticPerPage)
                            hs.Add(sel);
                    }
                }
                continue;
            }

            // Quy tắc ngoại lệ toàn cục: chỉ nhận @@||domain^ không giới hạn loại tài nguyên.
            if (l.StartsWith("@@||"))
            {
                var end = l.IndexOf('^', 4);
                if (end < 0)
                    continue;
                var rest = l[(end + 1)..];
                if (rest.Length > 0 && !rest.Equals("$important", StringComparison.OrdinalIgnoreCase))
                    continue;
                var host = l[4..end];
                if (IsPlainHost(host))
                    allowed.Add(host.ToLowerInvariant());
                continue;
            }

            // Quy tắc chặn tên miền: ||domain^ (cho phép các option phổ biến, bỏ qua rule có domain= riêng).
            if (l.StartsWith("||"))
            {
                var end = l.IndexOf('^', 2);
                if (end < 0)
                    continue;
                var rest = l[(end + 1)..];
                if (rest.Length > 0 && !HasOnlyAllowedOptions(rest))
                    continue;
                var host = l[2..end];
                if (IsPlainHost(host))
                    set.Add(host.ToLowerInvariant());
                continue;
            }

            // File hosts: 0.0.0.0 / 127.0.0.1
            if (l.StartsWith("0.0.0.0 ") || l.StartsWith("127.0.0.1 "))
            {
                var parts = l.Split((char[])[' ', '\t'], StringSplitOptions.RemoveEmptyEntries);
                if (parts.Length >= 2 && IsPlainHost(parts[1]) && parts[1] != "0.0.0.0" && !parts[1].StartsWith("localhost"))
                    set.Add(parts[1].ToLowerInvariant());
            }
        }
    }

    static bool HasOnlyAllowedOptions(string rest)
    {
        if (rest.Length == 0)
            return true;
        if (rest[0] != '$')
            return false;
        foreach (var part in rest[1..].Split(','))
        {
            var opt = part.Trim();
            if (opt.Length == 0 || !AllowedRuleOptions.Contains(opt))
                return false;
        }
        return true;
    }

    static bool IsSafeSelector(string s)
    {
        if (s.Length == 0 || s.Length > MaxSelectorLen)
            return false;
        if (s.Any(char.IsControl))
            return false;
        if (s.Contains('{') || s.Contains('}') || s.Contains(';') || s.Contains('\\') ||
            s.Contains("/*") || s.Contains("*/") || s.Contains("</") || s.Contains('@') ||
            s.Contains("url(", StringComparison.OrdinalIgnoreCase) ||
            s.Contains("expression(", StringComparison.OrdinalIgnoreCase) ||
            s.Contains(":has-text", StringComparison.OrdinalIgnoreCase) ||
            s.Contains(":-abp-", StringComparison.OrdinalIgnoreCase) ||
            s.Contains(":upward", StringComparison.OrdinalIgnoreCase) ||
            s.Contains(":matches-", StringComparison.OrdinalIgnoreCase) ||
            s.Contains(":style(", StringComparison.OrdinalIgnoreCase) ||
            s.Contains(":remove", StringComparison.OrdinalIgnoreCase))
            return false;
        return true;
    }

    static bool IsPlainHost(string h) =>
        h.Length > 3 && h.Length <= 253 && h.Contains('.') &&
        h.All(c => char.IsAsciiLetterOrDigit(c) || c == '.' || c == '-');

    static string BuildCssBlock(IEnumerable<string> selectors)
    {
        var sb = new StringBuilder();
        var chunk = new List<string>(100);
        void Flush()
        {
            if (chunk.Count == 0)
                return;
            sb.AppendJoin(',', chunk);
            sb.Append("{display:none!important}\n");
            chunk.Clear();
        }
        foreach (var sel in selectors)
        {
            if (!IsSafeSelector(sel))
                continue;
            chunk.Add(sel);
            if (chunk.Count >= 100)
                Flush();
        }
        Flush();
        return sb.ToString();
    }

    /// <summary>Tạo CSS ẩn quảng cáo cho trang <paramref name="pageUri"/> (gồm bộ chung đã dựng sẵn + riêng theo tên miền).</summary>
    public string GetCosmeticCss(string? pageUri)
    {
        var isYouTube = !string.IsNullOrEmpty(pageUri) && Uri.TryCreate(pageUri, UriKind.Absolute, out var yt) &&
                        (yt.IdnHost.Equals("youtube.com", StringComparison.OrdinalIgnoreCase) ||
                         yt.IdnHost.EndsWith(".youtube.com", StringComparison.OrdinalIgnoreCase));

        var site = _siteCosmetic;
        var except = _siteCosmeticExcept;
        List<string>? siteSelectors = null;
        HashSet<string>? excluded = null;

        if (!string.IsNullOrEmpty(pageUri) && Uri.TryCreate(pageUri, UriKind.Absolute, out var u) && u.Scheme is "http" or "https")
        {
            var h = u.IdnHost.AsSpan();
            while (true)
            {
                var key = h.ToString();
                if (except.TryGetValue(key, out var ex))
                {
                    excluded ??= new HashSet<string>(StringComparer.Ordinal);
                    excluded.UnionWith(ex);
                }
                if (site.TryGetValue(key, out var list))
                {
                    siteSelectors ??= new List<string>(list.Length);
                    foreach (var sel in list)
                    {
                        if (siteSelectors.Count >= MaxSiteCosmeticPerPage)
                            break;
                        siteSelectors.Add(sel);
                    }
                }
                var dot = h.IndexOf('.');
                if (dot < 0 || h[(dot + 1)..].IndexOf('.') < 0)
                    break;
                h = h[(dot + 1)..];
            }
        }

        // Trường hợp phổ biến (không phải YouTube, không có ngoại lệ riêng): dùng thẳng chuỗi CSS đã dựng sẵn!
        if (!isYouTube && excluded == null)
        {
            var baseCss = _cachedGlobalCss;
            if (string.IsNullOrEmpty(baseCss))
                baseCss = _cachedGlobalCss = BuildCssBlock(_globalCosmetic);
            if (siteSelectors == null || siteSelectors.Count == 0)
                return baseCss;
            return baseCss + BuildCssBlock(siteSelectors);
        }

        var sb = new StringBuilder();
        if (!isYouTube)
        {
            var filtered = excluded == null
                ? _globalCosmetic
                : _globalCosmetic.Where(s => !excluded.Contains(s));
            sb.Append(BuildCssBlock(filtered));
        }
        if (siteSelectors != null && siteSelectors.Count > 0)
        {
            var filteredSite = excluded == null
                ? siteSelectors
                : siteSelectors.Where(s => !excluded.Contains(s));
            sb.Append(BuildCssBlock(filteredSite));
        }
        return sb.ToString();
    }

    /// <summary>Có chặn yêu cầu tới <paramref name="requestUri"/> trên trang <paramref name="pageUri"/> không.</summary>
    public bool ShouldBlock(string requestUri, string? pageUri, bool isDocument = false)
    {
        if (!Uri.TryCreate(requestUri, UriKind.Absolute, out var u) || (u.Scheme != "http" && u.Scheme != "https"))
            return false;
        var host = u.IdnHost;
        // Danh sách chưa nạp xong (vài giây đầu lúc mở app): dùng tạm phần đã có, KHÔNG chờ.
        // Hàm này chạy trên luồng giao diện cho từng yêu cầu của trang; chờ ở đây làm cửa sổ đơ.

        // Kiểm tra đường dẫn quảng cáo rõ ràng trên tài nguyên con (kể cả cùng tên miền).
        if (!isDocument)
        {
            var path = u.AbsolutePath;
            foreach (var p in AdSubPaths)
            {
                if (path.Contains(p, StringComparison.OrdinalIgnoreCase))
                    return true;
            }
        }

        if (pageUri != null && Uri.TryCreate(pageUri, UriKind.Absolute, out var pUri) && SameSite(host, pUri.IdnHost))
            return false;

        var allowed = _allowedDomains;
        if (MatchesDomain(allowed, host))
            return false;

        return MatchesDomain(_domains, host);
    }

    static bool MatchesDomain(ulong[] set, string host)
    {
        if (set.Length == 0)
            return false;
        var h = host.AsSpan();
        while (true)
        {
            if (Array.BinarySearch(set, WebFilter.Hash(h)) >= 0)
                return true;
            var dot = h.IndexOf('.');
            if (dot < 0 || h[(dot + 1)..].IndexOf('.') < 0)
                return false;
            h = h[(dot + 1)..];
        }
    }

    /// <summary>Địa chỉ thuộc tên miền quảng cáo đã biết (không xét cùng trang).</summary>
    public bool IsAdUrl(string uri) => ShouldBlock(uri, null, isDocument: true);

    /// <summary>Cùng một trang (so hai nhãn cuối của tên miền, ba nhãn với .com.vn, .co.uk...).</summary>
    public static bool SameSite(string a, string b) => Site(a) == Site(b);

    static string Site(string host)
    {
        var parts = host.ToLowerInvariant().Split('.');
        if (parts.Length <= 2)
            return host.ToLowerInvariant();
        var take = parts[^2].Length <= 3 && parts[^1].Length == 2 ? 3 : 2;
        return string.Join('.', parts[^Math.Min(take, parts.Length)..]);
    }

    sealed class CosmeticCache
    {
        public string[]? Global { get; set; }
        public Dictionary<string, string[]>? Site { get; set; }
        public Dictionary<string, string[]>? Except { get; set; }
    }
}
