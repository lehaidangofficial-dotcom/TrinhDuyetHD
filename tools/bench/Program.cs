// Đo tốc độ: Trình duyệt HD so với Edge / Chrome, cùng máy, cùng trang, cùng cách đo.
// Mỗi trình duyệt chạy với hồ sơ tạm riêng (không đụng dữ liệu của người dùng), điều khiển qua
// DevTools (CDP). Thời gian tải trang lấy từ Navigation Timing ngay trong trang, giống nhau cho mọi
// trình duyệt. Thời gian mở app: từ lúc chạy tiến trình tới khi trang đầu tiên tải xong.
//
// dotnet run -- <hd.exe> <thư mục kết quả> [số lượt] [nhãn HD]
using System.Diagnostics;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

var hdExe = args.ElementAtOrDefault(0) ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", "TrinhDuyetHD", "HDBrowser.exe");
var outDir = args.ElementAtOrDefault(1) ?? Path.Combine(Path.GetTempPath(), "hdbench");
var rounds = int.TryParse(args.ElementAtOrDefault(2), out var r) ? r : 3;
var only = (args.ElementAtOrDefault(3) ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries);
Directory.CreateDirectory(outDir);

string[] urls = ["https://www.google.com/", "https://www.youtube.com/", "https://vnexpress.net/", "https://dantri.com.vn/"];
var browsers = new List<Browser>
{
    new("HD", hdExe, 9341, true, ""),
    new("HD (tắt lọc, để so)", hdExe, 9342, true, "nofilter"),
    new("HD (tắt SmartScreen, để so)", hdExe, 9345, true, "nosmartscreen"),
    new("Edge", @"C:\Program Files (x86)\Microsoft\Edge\Application\msedge.exe", 9343, false, ""),
    new("Chrome", @"C:\Program Files\Google\Chrome\Application\chrome.exe", 9344, false, ""),
};
if (only.Length > 0)
    browsers = browsers.Where(b => only.Any(o => b.Name.Equals(o, StringComparison.OrdinalIgnoreCase))).ToList();

var results = new Dictionary<string, Dictionary<string, List<double>>>();
var log = new StringBuilder();
void Log(string s) { Console.WriteLine(s); log.AppendLine(s); File.WriteAllText(Path.Combine(outDir, "log.txt"), log.ToString()); }
void Add(string b, string k, double v)
{
    if (!results.TryGetValue(b, out var d)) results[b] = d = [];
    if (!d.TryGetValue(k, out var l)) d[k] = l = [];
    l.Add(v);
}

for (var round = 1; round <= rounds; round++)
{
    foreach (var b in browsers)
    {
        var profile = Path.Combine(Path.GetTempPath(), "hdbench-profile-" + b.Port);
        TryDelete(profile);
        try
        {
            // Lần 1: mở app lần đầu (hồ sơ mới) với trang đầu là google.com.
            var (p, ms) = await Launch(b, profile, urls[0]);
            Add(b.Name, "mở app + trang đầu (lần đầu)", ms);
            Log($"[{round}] {b.Name}: mở app lần đầu {ms:0} ms");
            await using (var cdp = await Cdp.Connect(b.Port))
            {
                foreach (var (u, kind) in urls.Skip(1).Select(u => (u, "lần đầu")).Concat(urls.Select(u => (u, "mở lại"))))
                {
                    try
                    {
                        var (t, dcl) = await cdp.Load(u);
                        Add(b.Name, $"{kind} {Host(u)}", t);
                        Add(b.Name, $"{kind} {Host(u)} (hiện nội dung, DCL)", dcl);
                        Log($"[{round}] {b.Name}: {kind} {Host(u)} tải xong {t:0} ms, nội dung {dcl:0} ms");
                    }
                    catch (Exception ex) { Log($"[{round}] {b.Name}: {kind} {Host(u)} LỖI {ex.Message}"); }
                }
            }
            await Close(b, p);
            // Lần 2: mở lại app (đã có bộ nhớ đệm).
            (p, ms) = await Launch(b, profile, urls[0]);
            Add(b.Name, "mở app + trang đầu (mở lại app)", ms);
            Log($"[{round}] {b.Name}: mở lại app {ms:0} ms");
            await Close(b, p);
        }
        catch (Exception ex)
        {
            Log($"[{round}] {b.Name}: LỖI {ex.Message}");
            KillPort(b);
        }
        TryDelete(profile);
    }
}

// Bảng trung vị.
var keys = results.Values.SelectMany(d => d.Keys).Distinct().ToList();
var sb = new StringBuilder();
sb.AppendLine("| Mục (trung vị, ms) | " + string.Join(" | ", results.Keys) + " |");
sb.AppendLine("|---|" + string.Join("|", results.Keys.Select(_ => "---:")) + "|");
foreach (var k in keys)
    sb.AppendLine($"| {k} | " + string.Join(" | ", results.Keys.Select(b => results[b].TryGetValue(k, out var l) ? Median(l).ToString("0") : "-")) + " |");
Log("\n" + sb);
File.WriteAllText(Path.Combine(outDir, "ket-qua.md"), sb.ToString());
File.WriteAllText(Path.Combine(outDir, "ket-qua.json"), JsonSerializer.Serialize(results));
return;

static string Host(string u) => new Uri(u).Host.Replace("www.", "");
static double Median(List<double> l) { var s = l.OrderBy(x => x).ToList(); return s.Count == 0 ? 0 : s.Count % 2 == 1 ? s[s.Count / 2] : (s[s.Count / 2 - 1] + s[s.Count / 2]) / 2; }
static void TryDelete(string d) { for (var i = 0; i < 10; i++) { try { if (Directory.Exists(d)) Directory.Delete(d, true); return; } catch { Thread.Sleep(500); } } }

static async Task<(Process p, double ms)> Launch(Browser b, string profile, string url)
{
    var psi = new ProcessStartInfo(b.Exe) { UseShellExecute = false };
    if (b.IsHd)
    {
        psi.ArgumentList.Add(url);
        psi.Environment["HD_DATA_DIR"] = profile;
        psi.Environment["WEBVIEW2_ADDITIONAL_BROWSER_ARGUMENTS"] = $"--remote-debugging-port={b.Port}";
        if (b.Mode == "nofilter") psi.Environment["HD_BENCH_NOFILTER"] = "1";
        if (b.Mode == "nosmartscreen") psi.Environment["HD_BENCH_NOSMARTSCREEN"] = "1";
        psi.Environment["HD_TRACE"] = Path.Combine(profile + "-trace.txt");
        // Danh sách chặn đã tải sẵn, giống máy người dùng.
        var cache = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "HDBrowser", "adblock");
        if (Directory.Exists(cache) && !Directory.Exists(Path.Combine(profile, "adblock")))
        {
            Directory.CreateDirectory(Path.Combine(profile, "adblock"));
            foreach (var f in Directory.GetFiles(cache))
            {
                var dst = Path.Combine(profile, "adblock", Path.GetFileName(f));
                File.Copy(f, dst);
                File.SetLastWriteTime(dst, File.GetLastWriteTime(f));
            }
        }
    }
    else
    {
        foreach (var a in new[] { $"--user-data-dir={profile}", $"--remote-debugging-port={b.Port}", "--no-first-run", "--no-default-browser-check",
                     "--disable-features=msEdgeWelcomePage", "--hide-crash-restore-bubble", url })
            psi.ArgumentList.Add(a);
    }
    var sw = Stopwatch.StartNew();
    var p = Process.Start(psi)!;
    // Chờ cổng DevTools rồi chờ trang đầu tải xong.
    await using var cdp = await Cdp.Connect(b.Port, 60, new Uri(url).Host);
    await cdp.WaitLoaded(new Uri(url).Host, 60);
    return (p, sw.Elapsed.TotalMilliseconds);
}

static async Task Close(Browser b, Process p)
{
    if (b.IsHd)
    {
        foreach (var hp in Process.GetProcessesByName("HDBrowser").Where(x => x.Id == p.Id))
            hp.CloseMainWindow();
    }
    else
    {
        try { await using var cdp = await Cdp.ConnectBrowser(b.Port); await cdp.Send("Browser.close"); } catch { }
    }
    if (!p.WaitForExit(15000))
        try { p.Kill(true); } catch { }
    await Task.Delay(2500); // cho tiến trình con thoát hẳn, nhả khoá hồ sơ
}

static void KillPort(Browser b)
{
    foreach (var name in new[] { "HDBrowser", "msedge", "chrome" })
        foreach (var p in Process.GetProcessesByName(name))
            try { if ((p.StartInfo?.ToString() ?? "") != "" && p.MainModule?.FileName == b.Exe) { } } catch { }
}

record Browser(string Name, string Exe, int Port, bool IsHd, string Mode);

sealed class Cdp : IAsyncDisposable
{
    readonly ClientWebSocket _ws = new();
    int _id;
    static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(3) };

    public static async Task<Cdp> Connect(int port, int waitSec = 30, string? preferHost = null)
    {
        var end = DateTime.Now.AddSeconds(waitSec);
        while (true)
        {
            try
            {
                var json = await Http.GetStringAsync($"http://127.0.0.1:{port}/json/list");
                var pages = JsonNode.Parse(json)!.AsArray()
                    .Where(t => (string?)t!["type"] == "page" && !((string?)t["url"] ?? "").StartsWith("devtools"))
                    .ToList();
                var page = (preferHost != null ? pages.FirstOrDefault(t => ((string?)t!["url"] ?? "").Contains(preferHost)) : null) ?? pages.FirstOrDefault();
                if (page != null)
                {
                    var c = new Cdp();
                    await c._ws.ConnectAsync(new Uri((string)page["webSocketDebuggerUrl"]!), CancellationToken.None);
                    return c;
                }
            }
            catch { }
            if (DateTime.Now > end) throw new TimeoutException("không kết nối được DevTools cổng " + port);
            await Task.Delay(30);
        }
    }

    public static async Task<Cdp> ConnectBrowser(int port)
    {
        var json = await Http.GetStringAsync($"http://127.0.0.1:{port}/json/version");
        var c = new Cdp();
        await c._ws.ConnectAsync(new Uri((string)JsonNode.Parse(json)!["webSocketDebuggerUrl"]!), CancellationToken.None);
        return c;
    }

    public async Task<JsonNode?> Send(string method, object? prms = null)
    {
        var id = ++_id;
        var msg = JsonSerializer.Serialize(new { id, method, @params = prms ?? new { } });
        await _ws.SendAsync(Encoding.UTF8.GetBytes(msg), WebSocketMessageType.Text, true, CancellationToken.None);
        var buf = new byte[1 << 20];
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        while (true)
        {
            var ms = new MemoryStream();
            WebSocketReceiveResult res;
            do
            {
                res = await _ws.ReceiveAsync(buf, cts.Token);
                ms.Write(buf, 0, res.Count);
            } while (!res.EndOfMessage);
            var node = JsonNode.Parse(Encoding.UTF8.GetString(ms.ToArray()));
            if ((int?)node?["id"] == id)
                return node;
        }
    }

    const string TimingJs = "(() => { const n = performance.getEntriesByType('navigation')[0]; return location.hostname + '|' + (n ? n.loadEventEnd : 0) + '|' + (n ? n.domContentLoadedEventEnd : 0); })()";
    public double LastDcl;

    async Task<(string host, double load)> Timing()
    {
        try
        {
            var r = await Send("Runtime.evaluate", new { expression = TimingJs, returnByValue = true });
            var v = (string?)r?["result"]?["result"]?["value"] ?? "";
            var parts = v.Split('|');
            if (parts.Length >= 3) LastDcl = double.Parse(parts[2], System.Globalization.CultureInfo.InvariantCulture);
            return parts.Length >= 2 ? (parts[0], double.Parse(parts[1], System.Globalization.CultureInfo.InvariantCulture)) : ("", 0);
        }
        catch { return ("", 0); }
    }

    public async Task<double> WaitLoaded(string host, int sec)
    {
        var end = DateTime.Now.AddSeconds(sec);
        while (DateTime.Now < end)
        {
            var (h, load) = await Timing();
            if (load > 0 && h != "" && host.Contains(h.Replace("www.", "")))
                return load;
            await Task.Delay(30);
        }
        throw new TimeoutException("trang không tải xong: " + host);
    }

    /// <summary>Mở trang và trả về loadEventEnd (ms, tính từ lúc bắt đầu điều hướng).</summary>
    public async Task<(double load, double dcl)> Load(string url)
    {
        await Send("Page.navigate", new { url = "about:blank" });
        await Task.Delay(300);
        await Send("Page.navigate", new { url });
        var load = await WaitLoaded(new Uri(url).Host, 60);
        var dcl = LastDcl;
        await Task.Delay(1000); // để trang chạy xong việc phụ trước khi đo trang sau
        return (load, dcl);
    }

    public async ValueTask DisposeAsync()
    {
        try { await _ws.CloseAsync(WebSocketCloseStatus.NormalClosure, "", CancellationToken.None); } catch { }
        _ws.Dispose();
    }
}
