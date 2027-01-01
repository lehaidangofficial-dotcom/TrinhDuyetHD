using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace HDBrowser;

/// <summary>Máy của khách không giống máy viết app: chưa có Git, chưa từng lưu cài đặt, dùng giao diện sáng.</summary>
public sealed partial class SelfTest
{
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern IntPtr FindWindowEx(IntPtr parent, IntPtr after, string? cls, string? title);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetWindowText(IntPtr hwnd, StringBuilder text, int max);
    [DllImport("user32.dll")] static extern IntPtr GetDlgItem(IntPtr hwnd, int id);
    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr hwnd, out uint pid);
    [DllImport("user32.dll")] static extern bool PostMessage(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam);

    static string WinText(IntPtr hwnd)
    {
        var sb = new StringBuilder(2000);
        GetWindowText(hwnd, sb, sb.Capacity);
        return sb.ToString();
    }

    /// <summary>Hộp thoại (hộp báo, hộp chọn thư mục) app đang mở.</summary>
    static IntPtr OwnDialog()
    {
        for (var h = IntPtr.Zero; (h = FindWindowEx(IntPtr.Zero, h, "#32770", null)) != IntPtr.Zero;)
        {
            GetWindowThreadProcessId(h, out var pid);
            if (pid == System.Environment.ProcessId)
                return h;
        }
        return IntPtr.Zero;
    }

    static bool CanStart(string exe)
    {
        try
        {
            using var p = Process.Start(new ProcessStartInfo(exe, "--version") { UseShellExecute = false, CreateNoWindow = true });
            return p != null;
        }
        catch (System.ComponentModel.Win32Exception)
        {
            return false;
        }
    }

    static async Task<string> Text(Func<Task<string>> run)
    {
        try { return await run(); }
        catch (Exception ex) { return $"NÉM LỖI {ex.GetType().Name}: {ex.Message}"; }
    }

    async Task TestNoGit()
    {
        var path = System.Environment.GetEnvironmentVariable("PATH") ?? "";
        var folder = Path.Combine(Path.GetTempPath(), "HD-thu-git-" + Guid.NewGuid().ToString("N"));
        var savedFolder = App.Settings.GitHubSyncFolder;
        // Các chỗ trên PATH có git.exe / gh.exe: giấu đi để máy này giống máy khách chưa cài gì.
        string Without(params string[] exes) => string.Join(';', path.Split(';', StringSplitOptions.RemoveEmptyEntries)
            .Where(d => !exes.Any(x => { try { return File.Exists(Path.Combine(d.Trim('"'), x)); } catch { return false; } })));
        var hadGit = CanStart("git");
        try
        {
            Directory.CreateDirectory(folder);
            File.WriteAllText(Path.Combine(folder, "a.txt"), "a");
            System.Environment.SetEnvironmentVariable("PATH", Without("git.exe", "gh.exe"));
            Check("Máy thử đang không có Git", !CanStart("git") && !CanStart("gh"), $"trước khi giấu, máy có Git: {hadGit}");

            var init = await Text(() => GitHubSync.InitAndCreateRepoAsync(folder, "hd-thu", true));
            Check("Thiếu Git, tạo repo: báo rõ bằng tiếng Việt, không sập", init.Contains("chưa có Git") && !init.Contains("NÉM LỖI"), init);
            Check("Thiếu Git, tạo repo: không đụng vào thư mục của người dùng", !Directory.Exists(Path.Combine(folder, ".git")));
            var withGit = Path.Combine(folder, "da-co-git");
            Directory.CreateDirectory(Path.Combine(withGit, ".git"));
            var sync = await Text(() => GitHubSync.SyncFolderAsync(withGit));
            Check("Thiếu Git, đẩy file: báo rõ bằng tiếng Việt, không sập", sync.Contains("chưa có Git") && !sync.Contains("NÉM LỖI"), sync);

            // Bấm thật hai mục trong menu (gọi đúng hàm của mục đó), đọc hộp báo hiện ra.
            foreach (var (name, set) in new[] { ("PickGitHubSyncFolder", ""), ("PushGitHubNowAsync", ""), ("PushGitHubNowAsync", withGit) })
            {
                App.Settings.GitHubSyncFolder = set;
                var method = typeof(MainWindow).GetMethod(name, System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!;
                _ = w.Dispatcher.InvokeAsync(() => { method.Invoke(w, null); });
                await WaitUntil(() => OwnDialog() != IntPtr.Zero, 8);
                await Task.Delay(400);
                var dlg = OwnDialog();
                var text = dlg == IntPtr.Zero ? "(không có hộp báo)" : WinText(dlg) + ": " + WinText(GetDlgItem(dlg, 0xFFFF));
                await Shot("06b-thieu-git");
                if (dlg != IntPtr.Zero)
                    PostMessage(dlg, 0x0010, IntPtr.Zero, IntPtr.Zero); // WM_CLOSE
                await WaitUntil(() => OwnDialog() == IntPtr.Zero, 8);
                Check($"Thiếu Git, bấm menu GitHub ({(name.StartsWith("Pick") ? "Chọn thư mục" : set == "" ? "Đẩy ngay, chưa chọn thư mục" : "Đẩy ngay, đã chọn thư mục")}): hiện hộp báo cần cài Git",
                    text.Contains("chưa có Git") && text.Contains("git-scm.com"), text.Replace("\n", " "));
            }

            if (hadGit)
            {
                // Có Git, thiếu GitHub CLI.
                System.Environment.SetEnvironmentVariable("PATH", Without("gh.exe"));
                if (CanStart("git") && !CanStart("gh"))
                {
                    var gh = await Text(() => GitHubSync.InitAndCreateRepoAsync(folder, "hd-thu", true));
                    Check("Có Git, thiếu GitHub CLI: báo rõ, không sập", gh.Contains("cli.github.com") && !gh.Contains("NÉM LỖI"), gh);
                    Check("Có Git, thiếu GitHub CLI: không đụng vào thư mục của người dùng", !Directory.Exists(Path.Combine(folder, ".git")));
                }
                // Có Git thì vẫn đẩy được như cũ (đẩy vào một kho thử nằm trên máy).
                System.Environment.SetEnvironmentVariable("PATH", path);
                var bare = Path.Combine(folder, "kho.git");
                var work = Path.Combine(folder, "lam-viec");
                await Git(folder, "init", "--bare", bare);
                await Git(folder, "clone", bare, work);
                await Git(work, "config", "user.name", "HD");
                await Git(work, "config", "user.email", "hd@example.invalid");
                File.WriteAllText(Path.Combine(work, "b.txt"), "b");
                var ok = await Text(() => GitHubSync.SyncFolderAsync(work));
                var count = await Git(folder, "--git-dir=" + bare, "rev-list", "--all", "--count");
                Check("Máy có Git: đẩy file vẫn chạy như cũ", ok.StartsWith("Đã đẩy lên GitHub") && count.Trim() == "1", $"{ok}; số lần lưu trong kho thử: {count.Trim()}");
            }
            else
                Log("  (máy này không có Git thật: bỏ qua phần thử với Git)");
        }
        finally
        {
            System.Environment.SetEnvironmentVariable("PATH", path);
            App.Settings.GitHubSyncFolder = savedFolder;
            try
            {
                foreach (var f in Directory.GetFiles(folder, "*", SearchOption.AllDirectories))
                    File.SetAttributes(f, FileAttributes.Normal); // file trong .git là chỉ đọc
                Directory.Delete(folder, true);
            }
            catch { }
        }
    }

    static async Task<string> Git(string dir, params string[] args)
    {
        var psi = new ProcessStartInfo("git") { WorkingDirectory = dir, UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true };
        foreach (var a in args)
            psi.ArgumentList.Add(a);
        using var p = Process.Start(psi)!;
        var text = await p.StandardOutput.ReadToEndAsync();
        await p.WaitForExitAsync();
        return text;
    }

    Task TestNewMachineSettings()
    {
        var file = Path.Combine(AppSettings.DataDir, "settings.json");
        var backup = File.Exists(file) ? File.ReadAllBytes(file) : null;
        try
        {
            // Máy mới: chưa có file, chưa có vị trí cửa sổ.
            File.Delete(file);
            new AppSettings { DarkTheme = false, SleepMinutes = 25, AiService = "claude", Bookmarks = [new() { Title = "Báo", Url = "https://vnexpress.net/" }] }.Save();
            Check("Máy mới: chỉnh cài đặt là có file lưu ngay", File.Exists(file));
            var s = AppSettings.Load();
            Check("Máy mới: mở lại vẫn đúng những gì đã chỉnh", !s.DarkTheme && s.SleepMinutes == 25 && s.AiService == "claude" && s.Bookmarks.Count == 1,
                $"giao diện tối {s.DarkTheme}, ngủ {s.SleepMinutes} phút, AI {s.AiService}, dấu trang {s.Bookmarks.Count}");
            Check("Máy mới: chưa có vị trí cửa sổ thì vẫn để Windows đặt giữa màn hình", double.IsNaN(s.WindowLeft) && double.IsNaN(s.WindowTop));

            // Vị trí 0 (sát góc trái) là vị trí thật, phải được nhớ.
            s.WindowLeft = 0;
            s.WindowTop = 12.5;
            s.Save();
            var t = AppSettings.Load();
            Check("Nhớ đúng vị trí cửa sổ, kể cả sát góc màn hình", t.WindowLeft == 0 && t.WindowTop == 12.5 && !t.DarkTheme, $"{t.WindowLeft}, {t.WindowTop}");

            // File của khách đang dùng bản 1.0.17: đọc đủ, lưu lại không mất gì.
            File.WriteAllText(file, OldSettings);
            var old = AppSettings.Load();
            old.Save();
            var again = AppSettings.Load();
            Check("Khách cũ: cài đặt của bản 1.0.17 giữ nguyên", again is { SleepMinutes: 30, RamLimitMb: 4096, AdBlockEnabled: false, DarkTheme: false, DefaultVolume: 0.4,
                WindowLeft: -8, WindowTop: 40, WindowWidth: 1400, WindowHeight: 900, WindowMaximized: true, VerticalTabs: true, HttpsOnlyMode: false } &&
                again.GitHubSyncFolder == "D:\\Du an" && again.Bookmarks.Count == 1 && again.Bookmarks[0].Title == "Nhạc" && again.LastUpdateCheck.Year == 2026);
            using var a = JsonDocument.Parse(OldSettings);
            using var b = JsonDocument.Parse(File.ReadAllText(file));
            // Bản 1.0.21 cố ý bỏ lưu tab (khách yêu cầu: mở app là trình duyệt mới) nên hai mục này không còn.
            string[] removedOnPurpose = ["RestoreSessionOnStartup", "SavedSessionUrls"];
            var lost = a.RootElement.EnumerateObject().Where(p => !removedOnPurpose.Contains(p.Name)).Where(p => !b.RootElement.TryGetProperty(p.Name, out var v) || v.GetRawText() != p.Value.GetRawText()
                && p.Value.ValueKind is not (JsonValueKind.Array or JsonValueKind.Object or JsonValueKind.String)).Select(p => p.Name).ToList();
            Check("File lưu vẫn cùng kiểu với bản cũ, không mất mục nào (trừ mục lưu tab đã bỏ)", lost.Count == 0 && !b.RootElement.TryGetProperty("SavedSessionUrls", out _), string.Join(", ", lost));
        }
        finally
        {
            if (backup != null) File.WriteAllBytes(file, backup);
            else File.Delete(file);
        }
        return Task.CompletedTask;
    }

    /// <summary>File settings.json đúng như bản 1.0.17 ghi ra.</summary>
    const string OldSettings = """
        {
          "SleepMinutes": 30,
          "RamLimitMb": 4096,
          "AdBlockEnabled": false,
          "UseAbDownloadManager": true,
          "ScanDownloads": true,
          "DeveloperExtensionsEnabled": true,
          "DarkTheme": false,
          "ShowAiPanel": false,
          "AiService": "gemini",
          "AiPanelWidth": 500,
          "AiProjectFolder": "",
          "GitHubSyncFolder": "D:\\Du an",
          "GitHubAutoSync": true,
          "Bookmarks": [
            {
              "Title": "Nh\u1EA1c",
              "Url": "https://www.youtube.com/"
            }
          ],
          "HttpsOnlyMode": false,
          "AntiFingerprintEnabled": true,
          "AutoCleanOnExit": false,
          "RestoreSessionOnStartup": true,
          "VerticalTabs": true,
          "SavedSessionUrls": [],
          "DefaultVolume": 0.4,
          "UpdateUrl": "https://github.com/lehaidangofficial-dotcom/TrinhDuyetHD/releases/latest/download/update.json",
          "LastUpdateCheck": "2026-12-24T18:30:00.1234567+07:00",
          "WindowLeft": -8,
          "WindowTop": 40,
          "WindowWidth": 1400,
          "WindowHeight": 900,
          "WindowMaximized": true
        }
        """;

    static double Luminance(Color c)
    {
        static double F(byte v) { var x = v / 255.0; return x <= 0.03928 ? x / 12.92 : Math.Pow((x + 0.055) / 1.055, 2.4); }
        return 0.2126 * F(c.R) + 0.7152 * F(c.G) + 0.0722 * F(c.B);
    }

    static double Contrast(Brush? text, Brush? back)
    {
        if (text is not SolidColorBrush t || back is not SolidColorBrush b)
            return 0;
        double x = Luminance(t.Color), y = Luminance(b.Color);
        return (Math.Max(x, y) + 0.05) / (Math.Min(x, y) + 0.05);
    }

    /// <summary>Độ tương phản chữ/nền trong trang tab mới; nền chuyển màu thì lấy màu khó đọc nhất. Chuẩn WCAG AA: từ 4,5.</summary>
    const string PageContrast = """
        JSON.stringify((() => {
          const rgb = s => { const m = (s.match(/[\d.]+/g) || []).map(Number); return s.startsWith('#')
            ? [1, 3, 5].map(i => parseInt(s.slice(i, i + 2), 16)) : m.length > 3 && m[3] === 0 ? null : m.slice(0, 3); };
          const lum = c => { const f = c.map(v => (v /= 255) <= 0.03928 ? v / 12.92 : ((v + 0.055) / 1.055) ** 2.4); return 0.2126 * f[0] + 0.7152 * f[1] + 0.0722 * f[2]; };
          const ratio = (a, b) => { const x = lum(a), y = lum(b); return (Math.max(x, y) + 0.05) / (Math.min(x, y) + 0.05); };
          const root = getComputedStyle(document.body);
          const page = [root.getPropertyValue('--bg1').trim(), root.getPropertyValue('--bg2').trim()].map(rgb);
          const out = {};
          const one = (name, el, own) => {
            if (!el) { out[name] = 0; return; }
            const cs = getComputedStyle(el), bg = own ? rgb(getComputedStyle(own).backgroundColor) : null;
            out[name] = +Math.min(...(bg ? [bg] : page).map(b => ratio(rgb(cs.color), b))).toFixed(2);
          };
          one('lời chào', document.getElementById('greet'));
          one('ngày', document.getElementById('sub'));
          one('ghi chú', document.getElementById('note'));
          one('ô tìm kiếm', document.getElementById('q'), document.getElementById('q'));
          one('tên lối tắt', document.querySelector('.tile:not(.add) span'), document.querySelector('.tile:not(.add)'));
          one('thêm lối tắt', document.querySelector('.tile.add span'));
          one('hộp thêm lối tắt', document.querySelector('dialog b'), document.getElementById('dlg'));
          return out;
        })())
        """;

    async Task TestIncognitoLight()
    {
        var saved = App.Settings.DarkTheme;
        try
        {
            foreach (var dark in new[] { false, true })
            {
                var theme = dark ? "tối" : "sáng";
                App.Settings.DarkTheme = dark;
                App.ApplyTheme(dark);
                var inc = new MainWindow(true);
                inc.Show();
                await WaitUntil(() => inc.Active is { Core: not null, IsNewTabPage: true, IsLoading: false }, 30);
                var page = inc.Active!;
                await Task.Delay(500);
                var json = await Eval(page.Core!, PageContrast);
                var ratios = JsonSerializer.Deserialize<Dictionary<string, double>>(JsonSerializer.Deserialize<string>(json) ?? "{}") ?? [];
                Check($"Trang tab mới ẩn danh, giao diện {theme}: mọi chữ đọc được (từ 4,5)", ratios.Count == 7 && ratios.Values.All(v => v >= 4.5),
                    string.Join(", ", ratios.Select(r => $"{r.Key} {r.Value}")));

                // Tab thứ hai để tab đầu thành tab nền, chữ nằm thẳng trên dải tím.
                await inc.NewTabAsync(_server!.Base + "page.html");
                await Task.Delay(1500);
                var purple = inc.TitleBar.Background;
                var first = (Border)inc.TabStrip.Children[0];
                var second = (Border)inc.TabStrip.Children[1];
                TextBlock Title(Border b) => (TextBlock)((Grid)b.Child).Children[2];
                var bar = new (string Name, double Ratio)[]
                {
                    ("nút thu nhỏ", Contrast(inc.MinButton.Foreground, purple)),
                    ("nút phóng to", Contrast(inc.MaxButton.Foreground, purple)),
                    ("nút đóng", Contrast(inc.CloseWindowButton.Foreground, purple)),
                    ("nút tab mới", Contrast(inc.NewTabButton.Foreground, purple)),
                    ("tab nền", Contrast(Title(first).Foreground, purple)),
                    ("tab đang xem", Contrast(Title(second).Foreground, second.Background)),
                };
                Check($"Dải tab ẩn danh, giao diện {theme}: chữ và nút đọc được (từ 4,5)", bar.All(x => x.Ratio >= 4.5),
                    string.Join(", ", bar.Select(x => $"{x.Name} {x.Ratio:0.0}")));
                await inc.ActivateAsync(page);
                await Task.Delay(800);
                Check($"Đổi qua lại giữa hai tab, giao diện {theme}: tên tab vẫn đọc được",
                    Contrast(Title(first).Foreground, first.Background) >= 4.5 && Contrast(Title(second).Foreground, purple) >= 4.5,
                    $"tab đang xem {Contrast(Title(first).Foreground, first.Background):0.0}, tab nền {Contrast(Title(second).Foreground, purple):0.0}");
                await Shot(dark ? "06d-an-danh-toi" : "06c-an-danh-sang", inc);
                inc.CloseWindow();
                if (inc.IncognitoDeleteTask != null)
                    await Task.WhenAny(inc.IncognitoDeleteTask, Task.Delay(20000));
            }

            // Cửa sổ thường không bị đổi màu theo.
            App.Settings.DarkTheme = false;
            App.ApplyTheme(false);
            Check("Cửa sổ thường, giao diện sáng: màu chữ giữ nguyên", Equals((w.MinButton.Foreground as SolidColorBrush)?.Color, Color.FromRgb(0x1B, 0x1E, 0x27)));
        }
        finally
        {
            App.Settings.DarkTheme = saved;
            App.ApplyTheme(saved);
        }
    }
}
