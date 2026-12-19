using System.IO;
using System.Net.Http;

namespace HDBrowser;

/// <summary>
/// Chặn quảng cáo theo tên miền. Danh sách gộp từ EasyList (các luật <c>||tên-miền^</c>) và
/// file hosts của StevenBlack, lưu sẵn trên máy và tải lại mỗi tuần. Chỉ chặn tài nguyên của
/// tên miền khác trang đang xem (quảng cáo, theo dõi), không chặn trang người dùng tự mở.
/// </summary>
public sealed class AdBlocker
{
    public static readonly string[] Sources =
    [
        "https://easylist.to/easylist/easylist.txt",
        "https://raw.githubusercontent.com/StevenBlack/hosts/master/hosts",
    ];

    static readonly TimeSpan RefreshEvery = TimeSpan.FromDays(7);

    volatile HashSet<string> _domains = new(StringComparer.OrdinalIgnoreCase);

    public static AdBlocker Shared { get; } = new();

    public int Count => _domains.Count;

    Task _ready = Task.CompletedTask;

    /// <summary>Nạp danh sách ở luồng nền để không làm chậm lúc mở app.</summary>
    public void StartInBackground() => _ready = Task.Run(Start);
    public DateTime ListDate { get; private set; }

    static string CacheFile => Path.Combine(AppSettings.DataDir, "adblock", "domains.txt");

    /// <summary>Nạp danh sách có sẵn (bản gốc kèm app + bản đã tải), rồi tải bản mới nếu đã cũ.</summary>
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
        _domains = set;
        if (!File.Exists(CacheFile) || DateTime.Now - ListDate > RefreshEvery)
            _ = Task.Run(() => UpdateAsync());
    }

    const int MaxListBytes = 25 * 1024 * 1024; // 25 MB tối đa cho mỗi danh sách chặn

    /// <summary>Tải lại danh sách từ mạng. Trả về số tên miền, hoặc -1 nếu không tải được.</summary>
    public async Task<int> UpdateAsync()
    {
        try
        {
            using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(60) };
            http.DefaultRequestHeaders.UserAgent.ParseAdd("HDBrowser/1.0");
            var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var basePath = Path.Combine(AppContext.BaseDirectory, "Assets", "adblock-base.txt");
            if (File.Exists(basePath))
                AddLines(set, File.ReadLines(basePath));
            var fetched = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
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
                        ParseList(fetched, System.Text.Encoding.UTF8.GetString(ms.ToArray()));
                }
                catch
                {
                    // Một nguồn lỗi thì vẫn dùng nguồn còn lại.
                }
            }
            if (fetched.Count == 0)
                return -1;
            Directory.CreateDirectory(Path.GetDirectoryName(CacheFile)!);
            await File.WriteAllLinesAsync(CacheFile + ".tmp", fetched.OrderBy(d => d));
            File.Move(CacheFile + ".tmp", CacheFile, true);
            set.UnionWith(fetched);
            _domains = set;
            ListDate = DateTime.Now;
            return set.Count;
        }
        catch
        {
            return -1;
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

    /// <summary>Lấy tên miền từ EasyList (<c>||tên^</c>, không kèm điều kiện) và file hosts.</summary>
    public static void ParseList(HashSet<string> set, string text)
    {
        foreach (var raw in text.Split('\n'))
        {
            var l = raw.Trim();
            if (l.Length == 0 || l[0] == '!' || l[0] == '#' || l[0] == '[')
                continue;
            if (l.StartsWith("||"))
            {
                var end = l.IndexOf('^');
                if (end < 0)
                    continue;
                // Luật có điều kiện riêng (chỉ trên trang nào đó, ngoại lệ...) thì bỏ qua.
                var rest = l[(end + 1)..];
                if (rest.Length > 0 && !(rest.StartsWith("$third-party") && !rest.Contains("domain=")) && rest != "$script" && rest != "$image")
                    continue;
                var host = l[2..end];
                if (IsPlainHost(host))
                    set.Add(host.ToLowerInvariant());
            }
            else if (l.StartsWith("0.0.0.0 ") || l.StartsWith("127.0.0.1 "))
            {
                var parts = l.Split((char[])[' ', '\t'], StringSplitOptions.RemoveEmptyEntries);
                if (parts.Length >= 2 && IsPlainHost(parts[1]) && parts[1] != "0.0.0.0" && !parts[1].StartsWith("localhost"))
                    set.Add(parts[1].ToLowerInvariant());
            }
        }
    }

    static bool IsPlainHost(string h) =>
        h.Length > 3 && h.Contains('.') && h.All(c => char.IsAsciiLetterOrDigit(c) || c == '.' || c == '-');

    /// <summary>Có chặn yêu cầu tới <paramref name="requestUri"/> trên trang <paramref name="pageUri"/> không.</summary>
    public bool ShouldBlock(string requestUri, string? pageUri)
    {
        if (!Uri.TryCreate(requestUri, UriKind.Absolute, out var u) || (u.Scheme != "http" && u.Scheme != "https"))
            return false;
        var host = u.IdnHost;
        if (pageUri != null && Uri.TryCreate(pageUri, UriKind.Absolute, out var p) && SameSite(host, p.IdnHost))
            return false;
        if (!_ready.IsCompleted)
            _ready.Wait(1500); // chỉ xảy ra với vài yêu cầu đầu tiên ngay lúc mở app
        var domains = _domains;
        var h = host.AsSpan();
        while (true)
        {
            if (domains.Contains(h.ToString()))
                return true;
            var dot = h.IndexOf('.');
            if (dot < 0 || h[(dot + 1)..].IndexOf('.') < 0)
                return false;
            h = h[(dot + 1)..];
        }
    }

    /// <summary>Địa chỉ thuộc tên miền quảng cáo đã biết (không xét cùng trang).</summary>
    public bool IsAdUrl(string uri) => ShouldBlock(uri, null);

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
}
