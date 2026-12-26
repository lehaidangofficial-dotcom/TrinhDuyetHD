using System.IO;
using System.Net.Http;

namespace HDBrowser;

/// <summary>
/// Chặn hẳn trang đồi trụy, cờ bạc / cá cược và lừa đảo (luôn bật, không có công tắc tắt).
/// Danh sách theo danh mục lấy từ các danh sách chặn công khai miễn phí (HaGeZi), tự tải lại vài ngày một lần,
/// cộng thêm danh sách gốc kèm app và nhận diện theo từ khoá trong tên miền (nhà cái, phim sex...).
/// Tên miền được lưu dạng số băm 64 bit đã sắp xếp: vài trăm nghìn tên miền chỉ tốn vài MB RAM.
/// </summary>
public static class WebFilter
{
    public enum Category { None = 0, Adult = 1, Gambling = 2, Scam = 3 }

    /// <summary>Nguồn danh sách: (địa chỉ chính, địa chỉ dự phòng, danh mục).</summary>
    public static readonly (string Url, string Mirror, Category Cat)[] Sources =
    [
        ("https://raw.githubusercontent.com/hagezi/dns-blocklists/main/wildcard/nsfw-onlydomains.txt",
         "https://cdn.jsdelivr.net/gh/hagezi/dns-blocklists@latest/wildcard/nsfw-onlydomains.txt", Category.Adult),
        ("https://raw.githubusercontent.com/hagezi/dns-blocklists/main/wildcard/gambling-onlydomains.txt",
         "https://cdn.jsdelivr.net/gh/hagezi/dns-blocklists@latest/wildcard/gambling-onlydomains.txt", Category.Gambling),
        ("https://raw.githubusercontent.com/hagezi/dns-blocklists/main/wildcard/fake-onlydomains.txt",
         "https://cdn.jsdelivr.net/gh/hagezi/dns-blocklists@latest/wildcard/fake-onlydomains.txt", Category.Scam),
        ("https://raw.githubusercontent.com/hagezi/dns-blocklists/main/wildcard/tif.medium-onlydomains.txt",
         "https://cdn.jsdelivr.net/gh/hagezi/dns-blocklists@latest/wildcard/tif.medium-onlydomains.txt", Category.Scam),
    ];

    /// <summary>Ghi lại việc tải danh sách (tự kiểm tra dùng).</summary>
    public static Action<string>? DebugLog { get; set; }

    static readonly TimeSpan RefreshEvery = TimeSpan.FromDays(3);
    const int MaxListBytes = 40 * 1024 * 1024;
    const int MaxEntriesPerCategory = 2_500_000;

    /// <summary>Tên miền lớn, dùng hằng ngày: không bao giờ chặn (kể cả tên miền con), tránh chặn nhầm.</summary>
    static readonly string[] NeverBlock =
    [
        "google.com", "google.com.vn", "youtube.com", "youtu.be", "googlevideo.com", "gstatic.com", "googleapis.com",
        "googleusercontent.com", "gmail.com", "facebook.com", "fbcdn.net", "messenger.com", "instagram.com", "threads.net",
        "tiktok.com", "tiktokcdn.com", "zalo.me", "zaloapp.com", "zadn.vn", "microsoft.com", "live.com", "office.com",
        "microsoftonline.com", "bing.com", "msn.com", "windows.com", "apple.com", "icloud.com", "github.com",
        "githubusercontent.com", "claude.ai", "anthropic.com", "openai.com", "chatgpt.com", "wikipedia.org",
        "cloudflare.com", "x.com", "twitter.com", "reddit.com", "discord.com", "amazon.com", "shopee.vn", "lazada.vn",
        "tiki.vn", "vnexpress.net", "dantri.com.vn", "tuoitre.vn", "thanhnien.vn", "gov.vn", "edu.vn",
        "hongdangstudio.com", "hd.example", "hd.local",
    ];

    /// <summary>Danh sách gốc kèm app (dùng ngay cả khi chưa tải được danh sách trên mạng).</summary>
    static readonly string[] BaseAdult =
    [
        "pornhub.com", "xvideos.com", "xnxx.com", "xhamster.com", "redtube.com", "youporn.com", "spankbang.com",
        "chaturbate.com", "stripchat.com", "onlyfans.com", "fansly.com", "brazzers.com", "tube8.com", "eporner.com",
        "porntrex.com", "txxx.com", "hqporner.com", "javhd.com", "javlibrary.com", "missav.com", "missav.ws",
        "jable.tv", "sex.com", "bongacams.com", "livejasmin.com", "camsoda.com", "motherless.com", "rule34.xxx",
        "nhentai.net", "hentaihaven.xxx", "vlxx.com", "vlxx.tv", "sexviet88.com", "phimsex.com",
    ];

    static readonly string[] BaseGambling =
    [
        "188bet.com", "w88.com", "fb88.com", "fun88.com", "kubet.com", "jun88.com", "12bet.com", "m88.com",
        "bet365.com", "1xbet.com", "stake.com", "dafabet.com", "8xbet.com", "sbobet.com", "bong88.com", "vn88.com",
        "new88.com", "hi88.com", "shbet.com", "f8bet.com", "789bet.com", "sv388.com", "nhacaiuytin.com",
        "keonhacai.com", "pinnacle.com", "betway.com", "williamhill.com", "888casino.com", "pokerstars.com",
    ];

    /// <summary>Chuỗi con trong tên miền: gặp là chặn (ít khi chặn nhầm).</summary>
    static readonly (string Part, Category Cat)[] Keywords =
    [
        ("porn", Category.Adult), ("xnxx", Category.Adult), ("xvideo", Category.Adult), ("xhamster", Category.Adult),
        ("hentai", Category.Adult), ("phimsex", Category.Adult), ("phim-sex", Category.Adult), ("clipsex", Category.Adult),
        ("clip-sex", Category.Adult), ("sexviet", Category.Adult), ("vlxx", Category.Adult), ("javhd", Category.Adult),
        ("redtube", Category.Adult), ("youporn", Category.Adult), ("brazzers", Category.Adult), ("chaturbate", Category.Adult),
        ("onlyfans", Category.Adult), ("stripchat", Category.Adult),
        ("casino", Category.Gambling), ("nhacai", Category.Gambling), ("nha-cai", Category.Gambling),
        ("keonhacai", Category.Gambling), ("kubet", Category.Gambling), ("jun88", Category.Gambling),
        ("fb88", Category.Gambling), ("fun88", Category.Gambling), ("188bet", Category.Gambling),
        ("bong88", Category.Gambling), ("1xbet", Category.Gambling), ("bet365", Category.Gambling),
        ("8xbet", Category.Gambling), ("789bet", Category.Gambling), ("f8bet", Category.Gambling),
        ("shbet", Category.Gambling), ("sv388", Category.Gambling), ("sbobet", Category.Gambling),
        ("dafabet", Category.Gambling), ("okvip", Category.Gambling), ("taixiu", Category.Gambling),
        ("tai-xiu", Category.Gambling), ("baccarat", Category.Gambling), ("danhde", Category.Gambling),
        ("lodeonline", Category.Gambling), ("cacuoc", Category.Gambling), ("ca-cuoc", Category.Gambling),
    ];

    /// <summary>Nhãn đứng riêng trong tên miền (tách theo dấu chấm, gạch ngang): "sex", "xxx".</summary>
    static readonly (string Label, Category Cat)[] Labels =
    [
        ("sex", Category.Adult), ("xxx", Category.Adult), ("jav", Category.Adult), ("porno", Category.Adult),
    ];

    static readonly HashSet<string> NeverSet = new(NeverBlock, StringComparer.OrdinalIgnoreCase);

    // Danh sách đã tải (số băm đã sắp xếp), theo danh mục.
    static volatile ulong[] _adult = [];
    static volatile ulong[] _gambling = [];
    static volatile ulong[] _scam = [];
    static readonly ulong[] BaseAdultHashes = SortedHashes(BaseAdult);
    static readonly ulong[] BaseGamblingHashes = SortedHashes(BaseGambling);

    public static int ListCount => _adult.Length + _gambling.Length + _scam.Length;
    public static string ListSummary => $"người lớn {_adult.Length:N0}, cờ bạc {_gambling.Length:N0}, lừa đảo {_scam.Length:N0}";
    public static bool AllCategoriesLoaded => _adult.Length > 0 && _gambling.Length > 0 && _scam.Length > 0;
    public static DateTime ListDate { get; private set; }

    static string CacheDir => Path.Combine(AppSettings.DataDir, "webfilter");
    static string CacheFile(Category c) => Path.Combine(CacheDir, c.ToString().ToLowerInvariant() + ".bin");

    static int _started;

    /// <summary>Nạp danh sách đã lưu ở luồng nền (không chặn lúc mở app), rồi tải bản mới nếu đã cũ.</summary>
    public static void StartInBackground()
    {
        if (Interlocked.Exchange(ref _started, 1) == 1)
            return;
        _ = Task.Run(async () =>
        {
            try
            {
                _adult = ReadCache(Category.Adult);
                _gambling = ReadCache(Category.Gambling);
                _scam = ReadCache(Category.Scam);
                var f = CacheFile(Category.Scam);
                ListDate = File.Exists(f) ? File.GetLastWriteTime(f) : DateTime.MinValue;
            }
            catch
            {
            }
            if (ListCount == 0 || DateTime.Now - ListDate > RefreshEvery)
                await UpdateAsync();
        });
    }

    /// <summary>Tải lại mọi danh sách. Trả về tổng số tên miền, hoặc -1 nếu không tải được nguồn nào.</summary>
    public static async Task<int> UpdateAsync()
    {
        try
        {
            using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(90) };
            http.DefaultRequestHeaders.UserAgent.ParseAdd("TrinhDuyetHD/" + App.VersionText);
            var lists = new Dictionary<Category, List<ulong>>
            {
                [Category.Adult] = [], [Category.Gambling] = [], [Category.Scam] = [],
            };
            var got = new HashSet<Category>();
            foreach (var (url, mirror, cat) in Sources)
            {
                var text = await DownloadAsync(http, url) ?? await DownloadAsync(http, mirror);
                if (text == null)
                {
                    DebugLog?.Invoke($"không tải được {url}");
                    continue;
                }
                var before = lists[cat].Count;
                ParseInto(lists[cat], text);
                DebugLog?.Invoke($"{cat}: +{lists[cat].Count - before:N0} tên miền từ {url} ({text.Length / 1024:N0} KB)");
                if (lists[cat].Count > before)
                    got.Add(cat);
            }
            if (got.Count == 0)
                return -1;
            Directory.CreateDirectory(CacheDir);
            foreach (var cat in got)
            {
                var arr = SortDistinct(lists[cat]);
                WriteCache(cat, arr);
                switch (cat)
                {
                    case Category.Adult: _adult = arr; break;
                    case Category.Gambling: _gambling = arr; break;
                    case Category.Scam: _scam = arr; break;
                }
            }
            ListDate = DateTime.Now;
            return ListCount;
        }
        catch (Exception ex)
        {
            DebugLog?.Invoke("lỗi: " + ex.Message);
            return -1;
        }
    }

    static async Task<string?> DownloadAsync(HttpClient http, string url)
    {
        try
        {
            using var resp = await http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead);
            if (!resp.IsSuccessStatusCode || resp.Content.Headers.ContentLength > MaxListBytes)
            {
                DebugLog?.Invoke($"HTTP {(int)resp.StatusCode}, {resp.Content.Headers.ContentLength} byte: {url}");
                return null;
            }
            using var stream = await resp.Content.ReadAsStreamAsync();
            using var ms = new MemoryStream();
            var buf = new byte[65536];
            int read;
            while ((read = await stream.ReadAsync(buf)) > 0)
            {
                if (ms.Length + read > MaxListBytes)
                    return null;
                ms.Write(buf, 0, read);
            }
            return System.Text.Encoding.UTF8.GetString(ms.GetBuffer(), 0, (int)ms.Length);
        }
        catch (Exception ex)
        {
            DebugLog?.Invoke($"{ex.GetType().Name}: {ex.Message} ({url})");
            return null;
        }
    }

    /// <summary>Đọc danh sách dạng "một tên miền mỗi dòng", file hosts (0.0.0.0 tên) hoặc ||tên^.</summary>
    public static void ParseInto(List<ulong> into, string text)
    {
        foreach (var raw in text.AsSpan().EnumerateLines())
        {
            if (into.Count >= MaxEntriesPerCategory)
                break;
            var l = raw.Trim();
            if (l.Length == 0 || l[0] == '#' || l[0] == '!' || l[0] == '[')
                continue;
            var hash = l.IndexOf('#');
            if (hash > 0)
                l = l[..hash].TrimEnd();
            if (l.StartsWith("0.0.0.0 ") || l.StartsWith("127.0.0.1 "))
                l = l[(l.IndexOf(' ') + 1)..].Trim();
            else if (l.StartsWith("||"))
            {
                var end = l.IndexOf('^');
                if (end < 0)
                    continue;
                l = l[2..end];
            }
            if (l.StartsWith("*."))
                l = l[2..];
            if (!IsPlainHost(l) || l.SequenceEqual("0.0.0.0") || l.StartsWith("localhost"))
                continue;
            into.Add(Hash(l));
        }
    }

    static bool IsPlainHost(ReadOnlySpan<char> h)
    {
        if (h.Length < 4 || h.Length > 253 || h.IndexOf('.') < 0)
            return false;
        foreach (var c in h)
            if (!(char.IsAsciiLetterOrDigit(c) || c == '.' || c == '-' || c == '_'))
                return false;
        return true;
    }

    /// <summary>Băm FNV-1a 64 bit của tên miền (chữ thường).</summary>
    public static ulong Hash(ReadOnlySpan<char> host)
    {
        var h = 14695981039346656037UL;
        foreach (var ch in host)
        {
            var c = ch is >= 'A' and <= 'Z' ? (char)(ch + 32) : ch;
            h ^= c;
            h *= 1099511628211UL;
        }
        return h;
    }

    static ulong[] SortedHashes(IEnumerable<string> hosts) => SortDistinct(hosts.Select(h => Hash(h)).ToList());

    static ulong[] SortDistinct(List<ulong> list)
    {
        list.Sort();
        var n = 0;
        for (var i = 0; i < list.Count; i++)
            if (i == 0 || list[i] != list[i - 1])
                list[n++] = list[i];
        return list.GetRange(0, n).ToArray();
    }

    static ulong[] ReadCache(Category c)
    {
        var f = CacheFile(c);
        if (!File.Exists(f))
            return [];
        var bytes = File.ReadAllBytes(f);
        var arr = new ulong[bytes.Length / 8];
        Buffer.BlockCopy(bytes, 0, arr, 0, arr.Length * 8);
        // Kiểm tra file còn đúng thứ tự (file hỏng thì bỏ, lần sau tải lại).
        for (var i = 1; i < arr.Length; i++)
            if (arr[i] <= arr[i - 1])
                return [];
        return arr;
    }

    static void WriteCache(Category c, ulong[] arr)
    {
        var bytes = new byte[arr.Length * 8];
        Buffer.BlockCopy(arr, 0, bytes, 0, bytes.Length);
        var f = CacheFile(c);
        File.WriteAllBytes(f + ".tmp", bytes);
        File.Move(f + ".tmp", f, true);
    }

    /// <summary>Địa chỉ có thuộc trang phải chặn không (http/https). Trang nội bộ, IP, máy này: không chặn.</summary>
    public static Category Check(string? url)
    {
        if (string.IsNullOrEmpty(url) || !Uri.TryCreate(url, UriKind.Absolute, out var u) || u.Scheme is not ("http" or "https"))
            return Category.None;
        if (u.HostNameType != UriHostNameType.Dns)
            return Category.None;
        return CheckHost(u.IdnHost);
    }

    public static Category CheckHost(string host)
    {
        host = host.TrimEnd('.').ToLowerInvariant();
        if (host.Length == 0 || !host.Contains('.'))
            return Category.None;

        // Tên miền lớn trong danh sách không chặn: bỏ qua (kể cả tên miền con).
        var span = host.AsSpan();
        while (true)
        {
            if (NeverSet.Contains(span.ToString()))
                return Category.None;
            var dot = span.IndexOf('.');
            if (dot < 0 || span[(dot + 1)..].IndexOf('.') < 0)
                break;
            span = span[(dot + 1)..];
        }

        foreach (var (part, cat) in Keywords)
            if (host.Contains(part, StringComparison.Ordinal))
                return cat;
        foreach (var label in host.Split('.', '-'))
            foreach (var (l, cat) in Labels)
                if (label == l)
                    return cat;

        span = host.AsSpan();
        while (true)
        {
            var h = Hash(span);
            if (Array.BinarySearch(BaseAdultHashes, h) >= 0 || Array.BinarySearch(_adult, h) >= 0)
                return Category.Adult;
            if (Array.BinarySearch(BaseGamblingHashes, h) >= 0 || Array.BinarySearch(_gambling, h) >= 0)
                return Category.Gambling;
            if (Array.BinarySearch(_scam, h) >= 0)
                return Category.Scam;
            var dot = span.IndexOf('.');
            if (dot < 0 || span[(dot + 1)..].IndexOf('.') < 0)
                break;
            span = span[(dot + 1)..];
        }
        return Category.None;
    }

    /// <summary>Trang báo chặn của Trình duyệt HD.</summary>
    public static string BlockPageUrl(string blockedUrl, Category cat)
    {
        var host = Uri.TryCreate(blockedUrl, UriKind.Absolute, out var u) ? u.IdnHost : "";
        return $"https://{App.NewTabHost}/blocked.html#c={(int)cat}&h={Uri.EscapeDataString(host)}";
    }

    public static bool IsBlockPage(string? url) =>
        url != null && url.StartsWith($"https://{App.NewTabHost}/blocked.html", StringComparison.OrdinalIgnoreCase);
}
