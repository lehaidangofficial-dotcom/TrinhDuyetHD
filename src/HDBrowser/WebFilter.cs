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
        ("onlyfans", Category.Adult), ("stripchat", Category.Adult), ("nsfw", Category.Adult),
        ("rule34", Category.Adult), ("phimheo", Category.Adult), ("heovl", Category.Adult), ("xnhau", Category.Adult),
        ("vietsex", Category.Adult), ("viet69", Category.Adult), ("gaigoi", Category.Adult), ("gai-goi", Category.Adult), ("camgirl", Category.Adult), ("hentai", Category.Adult),
        ("missav", Category.Adult), ("supjav", Category.Adult), ("bokep", Category.Adult), ("erotic", Category.Adult),
        ("casino", Category.Gambling), ("nhacai", Category.Gambling), ("nha-cai", Category.Gambling),
        ("keonhacai", Category.Gambling), ("kubet", Category.Gambling), ("jun88", Category.Gambling),
        ("fb88", Category.Gambling), ("fun88", Category.Gambling), ("188bet", Category.Gambling),
        ("bong88", Category.Gambling), ("1xbet", Category.Gambling), ("bet365", Category.Gambling),
        ("8xbet", Category.Gambling), ("789bet", Category.Gambling), ("f8bet", Category.Gambling),
        ("shbet", Category.Gambling), ("sv388", Category.Gambling), ("sbobet", Category.Gambling),
        ("dafabet", Category.Gambling), ("okvip", Category.Gambling), ("taixiu", Category.Gambling),
        ("tai-xiu", Category.Gambling), ("baccarat", Category.Gambling), ("danhde", Category.Gambling),
        ("lodeonline", Category.Gambling), ("cacuoc", Category.Gambling), ("ca-cuoc", Category.Gambling),
        ("go88", Category.Gambling), ("sunwin", Category.Gambling), ("rikvip", Category.Gambling), ("hitclub", Category.Gambling),
        ("iwin68", Category.Gambling), ("b52club", Category.Gambling), ("789club", Category.Gambling), ("68gamebai", Category.Gambling),
        ("gamebai", Category.Gambling), ("game-bai", Category.Gambling), ("nohu", Category.Gambling), ("no-hu", Category.Gambling),
        ("xocdia", Category.Gambling), ("xoc-dia", Category.Gambling), ("soikeo", Category.Gambling), ("soi-keo", Category.Gambling),
        ("tylekeo", Category.Gambling), ("ty-le-keo", Category.Gambling), ("keonhacai", Category.Gambling), ("mb66", Category.Gambling),
        ("hi88", Category.Gambling), ("new88", Category.Gambling), ("8kbet", Category.Gambling), ("j88", Category.Gambling),
        ("da88", Category.Gambling), ("vn88", Category.Gambling), ("w88", Category.Gambling), ("m88", Category.Gambling),
        ("12bet", Category.Gambling), ("v9bet", Category.Gambling), ("fi88", Category.Gambling), ("qh88", Category.Gambling),
        ("ok365", Category.Gambling), ("kubet", Category.Gambling), ("thabet", Category.Gambling), ("bet88", Category.Gambling),
        ("cmd368", Category.Gambling), ("lucky88", Category.Gambling), ("vin777", Category.Gambling),
    ];

    /// <summary>Nhãn đứng riêng trong tên miền (tách theo dấu chấm, gạch ngang): "sex", "xxx".</summary>
    static readonly (string Label, Category Cat)[] Labels =
    [
        ("sex", Category.Adult), ("xxx", Category.Adult), ("jav", Category.Adult), ("porno", Category.Adult),
    ];

    static readonly HashSet<string> NeverSet = new(NeverBlock, StringComparer.OrdinalIgnoreCase);

    /// <summary>Trang lớn quen thuộc (kể cả tên miền con): không chặn, không đọc nội dung.</summary>
    public static bool IsNeverBlock(string host)
    {
        var span = host.TrimEnd('.').ToLowerInvariant().AsSpan();
        while (true)
        {
            if (NeverSet.Contains(span.ToString()))
                return true;
            var dot = span.IndexOf('.');
            if (dot < 0 || span[(dot + 1)..].IndexOf('.') < 0)
                return false;
            span = span[(dot + 1)..];
        }
    }

    // Trang máy này tự nhận ra là đồi trụy khi đọc nội dung (chỉ lưu trên máy): lần sau chặn ngay từ lúc mở.
    static readonly object LearnedGate = new();
    static HashSet<string>? _learned;
    static string LearnedFile => Path.Combine(CacheDir, "learned.txt");

    static HashSet<string> Learned
    {
        get
        {
            if (_learned != null)
                return _learned;
            lock (LearnedGate)
            {
                if (_learned != null)
                    return _learned;
                var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                try
                {
                    if (File.Exists(LearnedFile))
                        foreach (var l in File.ReadLines(LearnedFile).Take(20000))
                            if (IsPlainHost(l.Trim()))
                                set.Add(l.Trim().ToLowerInvariant());
                }
                catch
                {
                }
                return _learned = set;
            }
        }
    }

    /// <summary>Ghi nhớ tên miền vừa nhận ra là đồi trụy (không nhớ máy này / địa chỉ IP).</summary>
    public static void Learn(string host)
    {
        host = host.TrimEnd('.').ToLowerInvariant();
        if (!IsPlainHost(host) || host == "localhost" || System.Net.IPAddress.TryParse(host, out _) || IsNeverBlock(host))
            return;
        lock (LearnedGate)
        {
            if (!Learned.Add(host))
                return;
            try
            {
                Directory.CreateDirectory(CacheDir);
                File.AppendAllLines(LearnedFile, [host]);
            }
            catch
            {
            }
        }
    }

    public static int LearnedCount => Learned.Count;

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
    static Task _ready = Task.CompletedTask;
    static bool _readyStarted;

    /// <summary>
    /// Danh sách đã nạp xong (từ bản lưu trên máy hoặc bản kèm bộ cài). Trước lúc đó trình duyệt giữ
    /// điều hướng lại chờ, để lần mở đầu sau khi cài / nâng cấp không lọt trang nào.
    /// </summary>
    public static bool IsReady => !_readyStarted || _ready.IsCompleted;
    public static Task Ready => _ready;

    /// <summary>Danh sách kèm bộ cài (tải lúc dựng bản, nén trong Assets\webfilter.zip).</summary>
    static string SnapshotFile => Path.Combine(AppContext.BaseDirectory, "Assets", "webfilter.zip");
    public static bool HasSnapshot => File.Exists(SnapshotFile);

    /// <summary>Chỉ dùng khi tự kiểm: không tải danh sách trên mạng (giả lập máy khách mất mạng / mạng chậm).</summary>
    public static bool OfflineForTest { get; set; }

    static bool _lastUpdateFailed;

    /// <summary>
    /// Nạp danh sách ở luồng nền ngay lúc mở app: bản đã lưu trên máy, không có thì bản kèm bộ cài
    /// (máy vừa cài / vừa nâng cấp). Sau đó tải bản mới trên mạng nếu đã cũ; tải hỏng thì 10 phút thử lại,
    /// app mở lâu thì vài giờ kiểm tra một lần.
    /// </summary>
    public static void StartInBackground()
    {
        if (Interlocked.Exchange(ref _started, 1) == 1)
            return;
        _readyStarted = true;
        _ready = Task.Run(LoadLocal);
        _ = Task.Run(async () =>
        {
            await _ready;
            while (true)
            {
                if (!OfflineForTest && (ListCount == 0 || _lastUpdateFailed || DateTime.Now - ListDate > RefreshEvery))
                    _lastUpdateFailed = await UpdateAsync() < 0;
                await Task.Delay(_lastUpdateFailed || ListCount == 0 ? TimeSpan.FromMinutes(10) : TimeSpan.FromHours(6));
            }
        });
    }

    static void LoadLocal()
    {
        // Chỉ dùng khi tự kiểm: giả lập máy chậm, danh sách nạp lâu.
        if (int.TryParse(Environment.GetEnvironmentVariable("HD_TEST_FILTER_DELAY_MS"), out var slowMs) && slowMs is > 0 and <= 30000)
            Thread.Sleep(slowMs);
        _ = Learned.Count;
        try
        {
            var adult = ReadCache(Category.Adult);
            var gambling = ReadCache(Category.Gambling);
            var scam = ReadCache(Category.Scam);
            if (adult.Length > 0 && gambling.Length > 0 && scam.Length > 0)
            {
                _adult = adult;
                _gambling = gambling;
                _scam = scam;
                ListDate = File.GetLastWriteTime(CacheFile(Category.Scam));
                LastLoadSource = "bản lưu";
                DebugLog?.Invoke("nạp bản lưu trên máy: " + ListSummary);
                return;
            }
        }
        catch (Exception ex)
        {
            DebugLog?.Invoke("bản lưu hỏng: " + ex.Message);
        }
        LoadSnapshot();
    }

    /// <summary>Nạp danh sách kèm bộ cài. Trả về số tên miền (0 nếu bộ cài không có).</summary>
    public static int LoadSnapshot()
    {
        try
        {
            if (!File.Exists(SnapshotFile))
            {
                DebugLog?.Invoke("bộ cài không có danh sách kèm theo");
                return 0;
            }
            var lists = new Dictionary<Category, List<ulong>> { [Category.Adult] = [], [Category.Gambling] = [], [Category.Scam] = [] };
            using (var zip = System.IO.Compression.ZipFile.OpenRead(SnapshotFile))
            {
                foreach (var entry in zip.Entries)
                {
                    var cat = entry.Name.StartsWith("adult", StringComparison.OrdinalIgnoreCase) ? Category.Adult
                        : entry.Name.StartsWith("gambling", StringComparison.OrdinalIgnoreCase) ? Category.Gambling
                        : entry.Name.StartsWith("scam", StringComparison.OrdinalIgnoreCase) ? Category.Scam
                        : Category.None;
                    if (cat == Category.None || entry.Length > MaxListBytes)
                        continue;
                    using var reader = new StreamReader(entry.Open());
                    ParseInto(lists[cat], reader.ReadToEnd());
                }
            }
            var adult = SortDistinct(lists[Category.Adult]);
            var gambling = SortDistinct(lists[Category.Gambling]);
            var scam = SortDistinct(lists[Category.Scam]);
            if (adult.Length + gambling.Length + scam.Length == 0)
                return 0;
            if (adult.Length > 0) _adult = adult;
            if (gambling.Length > 0) _gambling = gambling;
            if (scam.Length > 0) _scam = scam;
            ListDate = File.GetLastWriteTime(SnapshotFile);
            try
            {
                Directory.CreateDirectory(CacheDir);
                if (adult.Length > 0) WriteCache(Category.Adult, adult);
                if (gambling.Length > 0) WriteCache(Category.Gambling, gambling);
                if (scam.Length > 0) WriteCache(Category.Scam, scam);
            }
            catch
            {
            }
            LastLoadSource = "bộ cài";
            DebugLog?.Invoke("nạp danh sách kèm bộ cài: " + ListSummary);
            return ListCount;
        }
        catch (Exception ex)
        {
            DebugLog?.Invoke("danh sách kèm bộ cài hỏng: " + ex.Message);
            return 0;
        }
    }

    /// <summary>Chỉ dùng khi tự kiểm: xoá danh sách đang nạp và bản lưu, như máy vừa cài / vừa nâng cấp từ bản cũ.</summary>
    public static void ResetForTest(bool deleteCache)
    {
        _adult = [];
        _gambling = [];
        _scam = [];
        ListDate = DateTime.MinValue;
        LastLoadSource = "";
        if (deleteCache)
            foreach (var c in new[] { Category.Adult, Category.Gambling, Category.Scam })
                try { File.Delete(CacheFile(c)); } catch { }
        _started = 0;
    }

    /// <summary>Chỉ dùng khi tự kiểm: giữ trạng thái "chưa nạp xong" tới khi <paramref name="gate"/> xong.</summary>
    public static void HoldReadyForTest(Task gate)
    {
        // Như máy vừa mở app: danh sách trống, đang nạp; gate xong thì nạp (bản lưu / bộ cài).
        ResetForTest(deleteCache: false);
        _readyStarted = true;
        _ready = Task.Run(async () => { await gate; LoadLocal(); });
    }

    /// <summary>Chỉ danh sách gốc kèm mã và từ khoá (không tính danh sách tải về): tự kiểm dùng để chọn tên miền thử.</summary>
    public static bool MatchesBuiltIn(string host) => CheckHostCore(host, useLists: false) != Category.None;

    /// <summary>Lấy ngẫu nhiên vài tên miền trong danh sách kèm bộ cài (tự kiểm dùng).</summary>
    public static List<(string Host, Category Cat)> SampleSnapshot(int perCategory, int seed)
    {
        var result = new List<(string, Category)>();
        if (!File.Exists(SnapshotFile))
            return result;
        var rnd = new Random(seed);
        using var zip = System.IO.Compression.ZipFile.OpenRead(SnapshotFile);
        foreach (var entry in zip.Entries)
        {
            var cat = entry.Name.StartsWith("adult") ? Category.Adult : entry.Name.StartsWith("gambling") ? Category.Gambling : entry.Name.StartsWith("scam") ? Category.Scam : Category.None;
            if (cat == Category.None)
                continue;
            using var reader = new StreamReader(entry.Open());
            var lines = reader.ReadToEnd().Split('\n').Select(l => l.Trim().TrimStart('*', '.'))
                .Where(l => l.Length > 3 && l[0] != '#' && l.Contains('.') && !System.Net.IPAddress.TryParse(l, out _) && l.All(c => char.IsAsciiLetterOrDigit(c) || c is '.' or '-'))
                .ToList();
            for (var i = 0; i < perCategory && lines.Count > 0; i++)
                result.Add((lines[rnd.Next(lines.Count)], cat));
        }
        return result;
    }

    /// <summary>Tải lại mọi danh sách. Trả về tổng số tên miền, hoặc -1 nếu không tải được nguồn nào.</summary>
    static readonly SemaphoreSlim UpdateGate = new(1, 1);

    /// <summary>Nguồn của danh sách đang dùng: "bản lưu", "bộ cài" hoặc "mạng" (tự kiểm tra đọc).</summary>
    public static string LastLoadSource { get; private set; } = "";

    /// <summary>Chỉ dùng khi tự kiểm: chờ lượt tải danh sách đang chạy (nếu có) xong.</summary>
    public static async Task WaitIdleForTest()
    {
        await UpdateGate.WaitAsync();
        UpdateGate.Release();
    }

    public static async Task<int> UpdateAsync()
    {
        await UpdateGate.WaitAsync();
        try
        {
            return await UpdateCoreAsync();
        }
        finally
        {
            UpdateGate.Release();
        }
    }

    static async Task<int> UpdateCoreAsync()
    {
        if (OfflineForTest)
            return -1;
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
            LastLoadSource = "mạng";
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
        if (u.HostNameType is not (UriHostNameType.Dns or UriHostNameType.Basic))
            return Category.None;
        return CheckHost(u.IdnHost);
    }

    public static Category CheckHost(string host) => CheckHostCore(host, useLists: true);

    static Category CheckHostCore(string host, bool useLists)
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
        if (HasAdultWord(host))
            return Category.Adult;

        span = host.AsSpan();
        while (true)
        {
            var h = Hash(span);
            if (useLists && _learned is { Count: > 0 } learned && learned.Contains(span.ToString()))
                return Category.Adult;
            if (Array.BinarySearch(BaseAdultHashes, h) >= 0 || (useLists && Array.BinarySearch(_adult, h) >= 0))
                return Category.Adult;
            if (Array.BinarySearch(BaseGamblingHashes, h) >= 0 || (useLists && Array.BinarySearch(_gambling, h) >= 0))
                return Category.Gambling;
            if (useLists && Array.BinarySearch(_scam, h) >= 0)
                return Category.Scam;
            var dot = span.IndexOf('.');
            if (dot < 0 || span[(dot + 1)..].IndexOf('.') < 0)
                break;
            span = span[(dot + 1)..];
        }
        return Category.None;
    }

    /// <summary>
    /// Chữ "sex" nằm trong tên miền (sextop1, phimsexhay...) hoặc nhãn bắt đầu bằng "jav" (javmost...): chặn,
    /// trừ các chữ quen thuộc có chứa nó (Essex, Sussex, Middlesex, unisex, java, javascript).
    /// </summary>
    static bool HasAdultWord(string host)
    {
        var i = host.IndexOf("sex", StringComparison.Ordinal);
        while (i >= 0)
        {
            var ok = (i >= 1 && host[i - 1] == 's') /* essex, sussex, wessex, middlesex */ ||
                     (i >= 3 && string.CompareOrdinal(host, i - 3, "uni", 0, 3) == 0) /* unisex */;
            if (!ok)
                return true;
            i = host.IndexOf("sex", i + 3, StringComparison.Ordinal);
        }
        // Nhãn bắt đầu bằng "jav" (javhd, javmost, jav-guru...), trừ java, javascript, javelin, javier.
        foreach (var label in host.Split('.', '-'))
            if (label.StartsWith("jav", StringComparison.Ordinal) && !label.StartsWith("java", StringComparison.Ordinal) &&
                !label.StartsWith("jave", StringComparison.Ordinal) && !label.StartsWith("javi", StringComparison.Ordinal))
                return true;
        return false;
    }

    /// <summary>
    /// Tìm kiếm luôn ở chế độ an toàn (Google SafeSearch, Bing, DuckDuckGo): ẩn ảnh, video đồi trụy trong kết quả.
    /// Trả về địa chỉ đã thêm tham số an toàn; null nếu không cần đổi.
    /// </summary>
    public static string? ForceSafeSearch(string? url)
    {
        if (string.IsNullOrEmpty(url) || !Uri.TryCreate(url, UriKind.Absolute, out var u) || u.Scheme is not ("http" or "https"))
            return null;
        var host = u.IdnHost.ToLowerInvariant();
        var path = u.AbsolutePath.ToLowerInvariant();
        string? key = null, value = null;
        if ((host.StartsWith("www.google.") || host.StartsWith("google.")) && IsGoogleTld(host) && (path == "/search" || path.StartsWith("/images")))
            (key, value) = ("safe", "active");
        else if ((host == "www.bing.com" || host == "bing.com" || host == "cn.bing.com") && (path.StartsWith("/search") || path.StartsWith("/images") || path.StartsWith("/videos")))
            (key, value) = ("adlt", "strict");
        else if ((host == "duckduckgo.com" || host == "www.duckduckgo.com" || host == "html.duckduckgo.com") && (path == "/" || path.StartsWith("/html")) && u.Query.Contains("q="))
            (key, value) = ("kp", "1");
        if (key == null)
            return null;
        var query = u.Query.TrimStart('?');
        var parts = query.Length == 0 ? new List<string>() : query.Split('&').ToList();
        var want = key + "=" + value;
        if (parts.Count(p => p.Split('=')[0].Equals(key, StringComparison.OrdinalIgnoreCase)) == 1 && parts.Contains(want))
            return null;
        parts.RemoveAll(p => p.Split('=')[0].Equals(key, StringComparison.OrdinalIgnoreCase));
        parts.Add(want);
        return u.GetLeftPart(UriPartial.Path) + "?" + string.Join("&", parts) + u.Fragment;
    }

    static bool IsGoogleTld(string host)
    {
        var rest = host.StartsWith("www.") ? host[4..] : host;
        rest = rest["google.".Length..];
        return rest is "com" or "com.vn" or "vn" || (rest.Length <= 6 && rest.All(c => char.IsAsciiLetter(c) || c == '.'));
    }

    /// <summary>Trang báo chặn của Trình duyệt HD.</summary>
    static int _blockSeq;

    public static string BlockPageUrl(string blockedUrl, Category cat)
    {
        var host = Uri.TryCreate(blockedUrl, UriKind.Absolute, out var u) ? u.IdnHost : "";
        // Thêm số thứ tự để mỗi lần chặn là một lần mở trang mới: nếu chỉ đổi phần sau dấu #, đang ở trang chặn này
        // mà mở trang xấu khác thì WebView2 coi là cùng trang, có lúc không đổi gì (vẫn hiện lý do của trang trước).
        return $"https://{App.NewTabHost}/blocked.html?n={Interlocked.Increment(ref _blockSeq)}#c={(int)cat}&h={Uri.EscapeDataString(host)}";
    }

    public static bool IsBlockPage(string? url) =>
        url != null && url.StartsWith($"https://{App.NewTabHost}/blocked.html", StringComparison.OrdinalIgnoreCase);
}
