using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace HDBrowser;

/// <summary>
/// Gửi link tải sang AB Download Manager qua cổng tích hợp trình duyệt của nó (giống tiện ích
/// trình duyệt chính thức): POST http://localhost:&lt;apiPort&gt;/add với danh sách link, header,
/// trang tải. Cổng và khoá API đọc từ ~/.abdm/config/appSettings.json.
/// </summary>
public static class AbdmClient
{
    // Không tự theo chuyển hướng HTTP để tránh rò rỉ X-Api-Key / Cookie ra máy chủ khác.
    static readonly HttpClient Http = new(new HttpClientHandler { AllowAutoRedirect = false }) { Timeout = TimeSpan.FromSeconds(3) };

    static string ConfigDir => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".abdm", "config");

    /// <summary>Thư mục cài AB DM (bản cài cho người dùng hiện tại), hoặc null nếu chưa cài.</summary>
    public static string? InstallDir
    {
        get
        {
            string[] candidates =
            [
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "ABDownloadManager"),
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "ABDownloadManager"),
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", "ABDownloadManager"),
            ];
            return candidates.FirstOrDefault(d => File.Exists(Path.Combine(d, "ABDownloadManager.exe")));
        }
    }

    public static bool IsInstalled => InstallDir != null;

    static (int port, string? key, bool keyEnforced, bool enabled) ReadSettings()
    {
        int port = 15151;
        string? key = null;
        bool enforced = false, enabled = true;
        try
        {
            var path = Path.Combine(ConfigDir, "appSettings.json");
            if (File.Exists(path))
            {
                var j = JsonNode.Parse(File.ReadAllText(path));
                var parsedPort = j?["apiPort"]?.GetValue<int>() ?? port;
                port = parsedPort is >= 1 and <= 65535 ? parsedPort : 15151;
                key = j?["apiAuthKey"]?.GetValue<string>();
                enforced = j?["apiAuthEnabled"]?.GetValue<bool>() ?? false;
                enabled = j?["apiEnabled"]?.GetValue<bool>() ?? true;
            }
        }
        catch
        {
        }
        return (port, key, enforced, enabled);
    }

    static HttpRequestMessage Request(string path, string? body)
    {
        if (path is not ("ping" or "add"))
            throw new ArgumentException("Endpoint ABDM không hợp lệ.", nameof(path));
        var (port, key, enforced, _) = ReadSettings();
        var req = new HttpRequestMessage(HttpMethod.Post, $"http://localhost:{port}/{path}");
        if (enforced && !string.IsNullOrEmpty(key) && key.IndexOfAny(['\r', '\n', '\0']) < 0)
            req.Headers.Add("X-Api-Key", key);
        req.Content = new StringContent(body ?? "null", Encoding.UTF8, "application/json");
        return req;
    }

    public static async Task<bool> PingAsync()
    {
        try
        {
            using var resp = await Http.SendAsync(Request("ping", null));
            return resp.IsSuccessStatusCode;
        }
        catch
        {
            return false;
        }
    }

    /// <summary>Mở AB DM chạy nền nếu chưa chạy, chờ tối đa vài giây cho cổng tích hợp sẵn sàng.</summary>
    public static async Task<bool> EnsureRunningAsync()
    {
        if (!ReadSettings().enabled)
            return false;
        if (await PingAsync())
            return true;
        var dir = InstallDir;
        if (dir == null)
            return false;
        try
        {
            var cli = Path.Combine(dir, "ABDownloadManagerCli.exe");
            var psi = File.Exists(cli)
                ? new ProcessStartInfo(cli, "gui start-if-not-started") { CreateNoWindow = true, UseShellExecute = false }
                : new ProcessStartInfo(Path.Combine(dir, "ABDownloadManager.exe"), "--background") { UseShellExecute = false };
            psi.WorkingDirectory = dir;
            Process.Start(psi);
        }
        catch
        {
            return false;
        }
        for (var i = 0; i < 30; i++)
        {
            await Task.Delay(500);
            if (await PingAsync())
                return true;
        }
        return false;
    }

    /// <summary>
    /// Gửi một link sang AB DM. <paramref name="silent"/>: thêm và tải luôn, không hỏi (chỉ dùng
    /// khi tự kiểm tra); bình thường AB DM mở hộp thoại để người dùng chọn chỗ lưu.
    /// </summary>
    public static async Task<bool> AddAsync(string link, string? pageUrl, string? suggestedName,
        IDictionary<string, string> headers, bool silent = false)
    {
        if (!Uri.TryCreate(link, UriKind.Absolute, out var u) || u.Scheme is not ("http" or "https"))
            return false;
        var cleanHeaders = headers
            .Where(kv => kv.Key.IndexOfAny(['\r', '\n', '\0']) < 0 && kv.Value.IndexOfAny(['\r', '\n', '\0']) < 0)
            .ToDictionary(kv => kv.Key, kv => kv.Value);
        var payload = new JsonObject
        {
            ["requestId"] = Guid.NewGuid().ToString(),
            ["items"] = new JsonArray
            {
                new JsonObject
                {
                    ["type"] = "http",
                    ["link"] = link,
                    ["downloadPage"] = pageUrl,
                    ["suggestedName"] = suggestedName,
                    ["description"] = null,
                    ["headers"] = JsonSerializer.SerializeToNode(cleanHeaders),
                },
            },
            ["options"] = new JsonObject { ["silentAdd"] = silent, ["silentStart"] = silent },
        };
        try
        {
            using var resp = await Http.SendAsync(Request("add", payload.ToJsonString()));
            return resp.IsSuccessStatusCode;
        }
        catch
        {
            return false;
        }
    }
}
