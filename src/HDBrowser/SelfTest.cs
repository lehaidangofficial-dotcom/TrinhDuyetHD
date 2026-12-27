using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media.Imaging;
using Microsoft.Web.WebView2.Core;

namespace HDBrowser;

/// <summary>
/// Tự kiểm tra (HDBrowser.exe --self-test &lt;thư_mục&gt;): chạy lần lượt các tính năng trên một
/// cửa sổ thật, ghi kết quả vào report.txt và chụp ảnh màn hình, rồi đóng app.
/// </summary>
public sealed partial class SelfTest(MainWindow w, string outDir)
{
    public static bool Running { get; private set; }

    readonly StringBuilder _report = new();
    int _pass, _fail;
    TestServer? _server;

    void Log(string line)
    {
        _report.AppendLine(line);
        File.WriteAllText(Path.Combine(outDir, "report.txt"), _report.ToString(), new UTF8Encoding(true));
    }

    void Check(string name, bool ok, string detail = "")
    {
        if (ok) _pass++; else _fail++;
        Log($"[{(ok ? "ĐẠT" : "LỖI")}] {name}{(detail.Length > 0 ? " — " + detail : "")}");
    }

    public async Task RunAsync()
    {
        Running = true;
        Directory.CreateDirectory(outDir);
        foreach (var f in Directory.GetFiles(outDir))
            File.Delete(f);
        Log($"Tự kiểm tra Trình duyệt HD {App.VersionText} — {DateTime.Now:dd/MM/yyyy HH:mm:ss}");
        Log($"WebView2 runtime: {CoreWebView2Environment.GetAvailableBrowserVersionString()}");
        var saved = (App.Settings.SleepMinutes, App.Settings.UseAbDownloadManager, App.Settings.ScanDownloads,
            App.Settings.AdBlockEnabled, App.Settings.DarkTheme, App.Settings.ShowAiPanel, App.Settings.RamLimitMb);
        var notices = new List<string>();
        DownloadService.DebugLog = t => Log("  (tải) " + t);
        // Hộp hỏi người dùng (quyền camera/micro/vị trí, tải file chạy được): tự kiểm tra trả lời thay.
        SitePermissions.TestAnswer = (_, _) => true;
        DownloadService.RiskyAnswer = _ => true;
        DownloadService.Notified += (text, _) => { notices.Add(text); Log("  (thông báo) " + text); };
        w.Closing += (_, _) => Log("  (cửa sổ chính đang đóng)\n" + System.Environment.StackTrace);
        CrashLog.Echo = t => Log("  (nhật ký lỗi) " + t);
        try
        {
            // Ghi các thông điệp đóng cửa sổ gửi tới cửa sổ chính (để biết ai đóng app).
            var hs = System.Windows.Interop.HwndSource.FromHwnd(new System.Windows.Interop.WindowInteropHelper(w).Handle);
            hs?.AddHook((IntPtr hwnd, int msg, IntPtr wp, IntPtr lp, ref bool handled) =>
            {
                if (msg is 0x10 or 0x2 || (msg == 0x112 && ((long)wp & 0xFFF0) == 0xF060))
                    Log($"  (thông điệp cửa sổ chính) 0x{msg:X} wParam=0x{(long)wp:X}");
                return IntPtr.Zero;
            });
        }
        catch { }
        Application.Current.DispatcherUnhandledException += (_, e) => Log("  (lỗi giao diện) " + e.Exception);
        TaskScheduler.UnobservedTaskException += (_, e) => Log("  (lỗi tác vụ) " + e.Exception);
        AppDomain.CurrentDomain.UnhandledException += (_, e) => Log("  (lỗi nặng) " + e.ExceptionObject);
        Application.Current.Exit += (_, e) => Log("  (app thoát, mã " + e.ApplicationExitCode + ")");
        try
        {
            _server = new TestServer();
            Log($"Máy chủ thử: {_server.Base}");
            await WaitUntil(() => w.Active?.Core != null, 20);

            await Step("Mở web", TestWeb);
            await Step("Chặn quảng cáo", TestAdBlock);
            await Step("Quảng cáo YouTube", TestYouTube);
            await Step("Chặn cửa sổ quảng cáo bật lên", TestPopups);
            await Step("Âm lượng / tắt tiếng từng tab", TestVolume);
            await Step("Tab ngủ", TestSleep);
            await Step("Tải file (WebView2 + Defender)", () => TestDownloadInternal(notices));
            await Step("Tải file qua AB Download Manager", TestAbdm);
            if (Edition.VideoDownload)
                await Step("Tải video: máy chưa có công cụ", TestVideoTools);
            await Step("Cửa sổ ẩn danh", TestIncognito);
            await Step("Ẩn danh với giao diện sáng: chữ đọc được", TestIncognitoLight);
            await Step("Máy chưa có Git", TestNoGit);
            await Step("Máy mới: cài đặt được lưu", TestNewMachineSettings);
            await Step("Thanh AI", TestAi);
            await Step("Khoá công cụ nhà phát triển", TestDevToolsLock);
            await Step("Bảo mật trang web", TestWebSecurity);
            await Step("Giao diện sáng / tối", TestTheme);
            await Step("Nút Tông (YouTube)", TestTong);
            await Step("Cài đặt, cập nhật", TestSettings);
            await Step("Khác biệt bản Store / bản GitHub", TestEdition);
            await Step("Nhập dữ liệu từ Chrome, Cốc Cốc", TestImport);
            await Step("Mật khẩu: lưu và tự điền", TestPasswords);
            await Step("Đồng bộ dấu trang, mật khẩu", TestSync);
            await Step("Tiện ích Chrome Web Store", TestChromeStore);
            await Step("Chặn web đồi trụy, cá cược, lừa đảo", TestWebFilter);
            await Step("Đăng nhập Google, Claude: trang không bị sửa", TestLoginSites);
            await Step("Trang sập tự tải lại, cửa sổ không đơ", TestCrashAndFreeze);
            await Step("Bỏ bộ gõ tiếng Việt có sẵn", TestNoVietTyping);
            await Step("Đọc nội dung trang để chặn trang đồi trụy", TestContentFilter);
            await Step("Nút tải lại xoay khi đang tải", TestReloadSpinner);
            await Step("Chặn mã thống kê không làm hỏng nút bấm", TestSurrogates);
            await Step("Cửa sổ đăng nhập tự đóng: app không sập", TestLoginPopupLoop);
            await Step("Đăng nhập Google, Claude, Facebook, Microsoft, ChatGPT, TikTok, Zalo", TestLoginPlatforms);
            await Step("Tắt app rồi mở lại: còn đăng nhập, không mở lại tab", TestLoginKeptAfterRestart);
            await Step("RAM", TestRam);
            await Step("RAM do mã chèn vào trang", TestScriptCost);
        }
        catch (Exception ex)
        {
            Check("Lỗi không mong đợi", false, ex.ToString());
        }
        finally
        {
            (App.Settings.SleepMinutes, App.Settings.UseAbDownloadManager, App.Settings.ScanDownloads,
                App.Settings.AdBlockEnabled, App.Settings.DarkTheme, App.Settings.ShowAiPanel, App.Settings.RamLimitMb) = saved;
            App.Settings.Save();
            DownloadService.SilentAbdm = false;
            SitePermissions.TestAnswer = null;
            DownloadService.RiskyAnswer = null;
            Log($"\nKết quả: {_pass} đạt, {_fail} lỗi.");
            Log("XONG");
            _server?.Dispose();
            Running = false;
            await Task.Delay(1500);
            App.Quit(_fail == 0 ? 0 : 1);
        }
    }

    static readonly string[] Only = (System.Environment.GetEnvironmentVariable("HD_SELFTEST_ONLY") ?? "")
        .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

    async Task Step(string name, Func<Task> body)
    {
        if (Only.Length > 0 && !Only.Any(o => name.Contains(o, StringComparison.OrdinalIgnoreCase)))
            return;
        Log($"\n== {name}");
        try
        {
            await body();
        }
        catch (Exception ex)
        {
            Check(name, false, ex.GetType().Name + ": " + ex.Message);
        }
    }

    // ------------------------------------------------------------------ các bước

    async Task TestWeb()
    {
        var tab = w.Active!;
        await WaitUntil(() => tab.IsNewTabPage && !tab.IsLoading, 20);
        var nt = tab.Url;
        Check("Trang tab mới mở", tab.IsNewTabPage, nt);
        await Task.Delay(1500);
        var hasSearch = await Eval(tab.Core!, "!!document.querySelector('#q') && document.querySelectorAll('.tile').length");
        Check("Tab mới có ô tìm kiếm và lối tắt", hasSearch is not ("false" or "0" or "null"), "số ô: " + hasSearch);
        await Shot("01-tab-moi");

        var (ok, status) = await NavigateAndWait(tab, "google.com", 30);
        Check("Mở google.com từ thanh địa chỉ", ok, $"HTTP {status}, tiêu đề \"{tab.Title}\", địa chỉ {tab.Url}");
        var (ok2, status2) = await NavigateAndWait(tab, "học lập trình C#", 30);
        await WaitUntil(() => tab.Url.Contains("google.com/search") && !tab.IsLoading, 15);
        Check("Gõ chữ thường thì tìm trên Google (chế độ an toàn)", tab.Url.Contains("google.com/search") && tab.Url.Contains("safe=active"), $"{tab.Url} (lần tải đầu {(ok2 ? "đạt" : "được chuyển sang tìm kiếm an toàn")})");
        Check("Nút Lùi bật sau khi chuyển trang", tab.Core!.CanGoBack);
        tab.Core.GoBack();
        await Task.Delay(2500);
        Check("Lùi về trang trước", tab.Url.Contains("google.com") && !tab.Url.Contains("search"), tab.Url);
        await Shot("02-google");

        var t2 = await w.NewTabAsync("https://vnexpress.net");
        await WaitUntil(() => !t2.IsLoading && t2.Url.Contains("vnexpress"), 40);
        await Task.Delay(3000);
        Check("Mở trang tiếng Việt (vnexpress.net)", t2.Url.Contains("vnexpress"), $"tiêu đề \"{t2.Title}\"");
        Check("Tiêu đề tiếng Việt có dấu hiển thị đúng", t2.Title.Any(c => c > 127), t2.Title);
        Check("Có ít nhất 2 tab", w.Tabs.Count >= 2, w.Tabs.Count + " tab");
        await Shot("03-vnexpress");
    }

    async Task TestAdBlock()
    {
        App.Settings.AdBlockEnabled = true;
        var vn = w.Tabs.FirstOrDefault(t => t.Url.Contains("vnexpress"));
        if (vn != null)
            Check("Chặn quảng cáo trên vnexpress.net", vn.BlockedCount > 0, $"{vn.BlockedCount} yêu cầu bị chặn");
        Check("Danh sách chặn có dữ liệu", AdBlocker.Shared.Count > 30, $"{AdBlocker.Shared.Count:N0} tên miền");

        var tab = w.Active!;
        await NavigateAndWait(tab, _server!.Base + "page.html", 20);
        await Task.Delay(1500);
        var loaded = await Eval(tab.Core!, "JSON.stringify(window.__adsLoaded || [])");
        Check("Trang thử: script quảng cáo bị chặn", tab.BlockedCount >= 3 && loaded == "\"[]\"",
            $"{tab.BlockedCount} yêu cầu bị chặn, script quảng cáo chạy được: {loaded}");
        var firstParty = await Eval(tab.Core!, "document.title");
        Check("Trang thử vẫn hiển thị (không chặn nhầm)", firstParty.Contains("Trang thử"), firstParty);

        App.Settings.AdBlockEnabled = false;
        await NavigateAndWait(tab, _server.Base + "page.html?off", 20);
        await Task.Delay(800);
        Check("Tắt chặn quảng cáo thì không chặn", tab.BlockedCount == 0, $"{tab.BlockedCount} bị chặn");
        App.Settings.AdBlockEnabled = true;
    }

    async Task TestVolume()
    {
        var tab = w.Active!;
        await NavigateAndWait(tab, _server!.Base + "page.html", 20);
        await tab.SetVolumeAsync(0.3);
        var v = await Eval(tab.Core!, "document.querySelector('audio').volume");
        Check("Đặt âm lượng tab 30%", v.StartsWith("0.3"), "volume của thẻ audio = " + v);
        var v2 = await Eval(tab.Core!, "(() => { const a = document.createElement('audio'); document.body.appendChild(a); a.src='/tone.wav'; a.dispatchEvent(new Event('loadedmetadata')); return a.volume; })()");
        Check("Thẻ audio tạo sau cũng theo âm lượng tab", v2.StartsWith("0.3"), v2);
        tab.SetMuted(true);
        await Task.Delay(300);
        Check("Tắt tiếng tab", tab.Core!.IsMuted && tab.IsMuted);
        tab.SetMuted(false);
        Check("Bật tiếng lại", !tab.Core.IsMuted);
        await tab.SetVolumeAsync(1);
    }

    async Task TestSleep()
    {
        App.Settings.SleepMinutes = 0.05; // 3 giây
        App.Settings.RamLimitMb = 0;
        var bg = w.Active!;
        await NavigateAndWait(bg, "https://vi.wikipedia.org/wiki/Vi%E1%BB%87t_Nam", 40);
        var other = await w.NewTabAsync("https://www.google.com");
        await WaitUntil(() => !other.IsLoading, 30);
        Check("Tab cũ thành tab nền", !bg.IsActive && other.IsActive);
        var before = w.Memory.TotalMb();
        await Task.Delay(3500);
        await w.SleepIdleTabsAsync();
        await WaitUntil(() => bg.IsSleeping, 15);
        Check("Tab nền tự ngủ sau thời gian chờ", bg.IsSleeping && (bg.Core?.IsSuspended ?? false),
            $"IsSuspended={bg.Core?.IsSuspended}");
        await Task.Delay(3000);
        Log($"  sau 3s: bg ngủ={bg.IsSleeping} bg active={bg.IsActive} số tab={w.Tabs.Count} tab ngủ={w.Tabs.Count(t => t.IsSleeping)} bg còn trong danh sách={w.Tabs.Contains(bg)}");
        Log($"  RAM trước: {before:0} MB, sau: {w.Memory.TotalMb():0} MB, tab tính tiết kiệm ~{bg.SavedMb:0} MB");
        await Shot("04-tab-ngu");

        await w.ActivateAsync(bg);
        await Task.Delay(1000);
        Check("Bấm vào tab ngủ thì thức dậy", !bg.IsSleeping && !(bg.Core?.IsSuspended ?? true));
        var alive = await Eval(bg.Core!, "document.title");
        Check("Trang vẫn còn nguyên sau khi thức", alive.Contains("Việt Nam"), alive);

        // Giới hạn RAM: tab nền cũ nhất ngủ sâu (đóng WebView2), bấm vào thì mở lại.
        App.Settings.SleepMinutes = 0;
        App.Settings.RamLimitMb = 1;
        // Lần đầu: tab nền chỉ ngủ (thức nhanh); các lần sau mới ngủ sâu.
        for (var i = 0; i < 4 && !w.Tabs.Any(t => t.IsDiscarded); i++)
        {
            await w.SleepIdleTabsAsync();
            if (i == 0)
                Check("Vượt giới hạn RAM: tab nền ngủ trước", w.Tabs.Any(t => !t.IsActive && t.IsSleeping));
        }
        var discarded = w.Tabs.FirstOrDefault(t => t.IsDiscarded);
        Check("Vượt giới hạn RAM: tab nền ngủ sâu", discarded != null, discarded?.Url ?? "");
        App.Settings.RamLimitMb = 0;
        if (discarded != null)
        {
            await w.ActivateAsync(discarded);
            await WaitUntil(() => discarded.Core != null && !discarded.IsLoading, 30);
            Check("Tab ngủ sâu mở lại đúng trang", discarded.Core != null && !discarded.IsDiscarded, discarded.Url);
        }
        await w.ActivateAsync(other);
        foreach (var t in w.Tabs.Where(t => t != other).ToList())
            w.CloseTab(t);
    }

    async Task TestDownloadInternal(List<string> notices)
    {
        App.Settings.UseAbDownloadManager = false;
        App.Settings.ScanDownloads = true;
        var tab = w.Active!;
        var count = DownloadService.Items.Count;
        tab.Navigate(_server!.Base + "file.bin");
        await WaitUntil(() => DownloadService.Items.Count > count && Final(DownloadService.Items[0]), 120);
        var item = DownloadService.Items.Count > count ? DownloadService.Items[0] : null;
        Check("Tải file bằng WebView2 vào thư mục Tải xuống", item != null && item.FilePath != null && item.FilePath.StartsWith(DownloadService.DownloadsFolder),
            item?.FilePath ?? "không có lượt tải");
        Check("Quét bằng Windows Defender: an toàn", item?.Status.Contains("an toàn") == true && item.CanOpen, item?.Status ?? "");
        if (item?.FilePath != null && File.Exists(item.FilePath))
        {
            var len = new FileInfo(item.FilePath).Length;
            Check("File tải về đủ dung lượng", len == TestServer.FileSize, $"{len} byte");
            File.Delete(item.FilePath);
        }
        Check("File .exe/.bat/.js/.msi phải xác nhận mới mở",
            DefenderScanner.IsRisky("a.exe") && DefenderScanner.IsRisky("b.BAT") && DefenderScanner.IsRisky("c.js") && DefenderScanner.IsRisky("d.msi") && !DefenderScanner.IsRisky("e.pdf"));

        // File thử EICAR (file chuẩn để thử phần mềm diệt virus, vô hại).
        count = DownloadService.Items.Count;
        var noticeCount = notices.Count;
        tab.Navigate(_server.Base + "eicar");
        for (var k = 0; k < 20; k++)
        {
            await Task.Delay(1000);
            if (DownloadService.Items.Count > count)
            {
                var it = DownloadService.Items[0];
                var op = it.Operation;
                string files = string.Join(", ", Directory.GetFiles(DownloadService.DownloadsFolder, "*eicar*").Select(Path.GetFileName));
                Log($"  t={k}s trạng thái={op?.State} lý do={op?.InterruptReason} byte={op?.BytesReceived}/{op?.TotalBytesToReceive} path={op?.ResultFilePath} status={it.Status} files=[{files}] dialog={tab.Core!.IsDefaultDownloadDialogOpen}");
                if (Final(it)) break;
            }
        }
        await WaitUntil(() => DownloadService.Items.Count > count && Final(DownloadService.Items[0]), 10);
        var ev = DownloadService.Items.Count > count ? DownloadService.Items[0] : null;
        var gone = ev?.FilePath == null || !File.Exists(ev.FilePath);
        Check("File có virus (EICAR) bị báo và xoá", ev != null && gone && (ev.Status.Contains("virus") || ev.Status.Contains("chặn")) && notices.Count > noticeCount,
            ev?.Status ?? "không có lượt tải");

        // Tải file .exe mà người dùng bấm "Không": không tải, không có file.
        DownloadService.RiskyAnswer = _ => false;
        var asked0 = DownloadService.RiskyAskCount;
        count = DownloadService.Items.Count;
        tab.Navigate(_server.Base + "file.bin?name=HD-thu-tu-choi.exe");
        await WaitUntil(() => DownloadService.RiskyAskCount > asked0, 20);
        await Task.Delay(2500);
        var refusedFiles = Directory.GetFiles(DownloadService.DownloadsFolder, "HD-thu-tu-choi*");
        Check("Hỏi trước khi tải file .exe; bấm Không thì không tải", DownloadService.RiskyAskCount > asked0 &&
            DownloadService.Items.Count == count && refusedFiles.Length == 0, $"đã hỏi {DownloadService.RiskyAskCount - asked0} lần, file còn lại: {refusedFiles.Length}");
        foreach (var f in refusedFiles)
            File.Delete(f);
        DownloadService.RiskyAnswer = _ => true;
        Check("Không hỏi khi tải file thường (.pdf, .zip, .mp3)", !DefenderScanner.IsRisky("a.pdf") && !DefenderScanner.IsRisky("b.zip") && !DefenderScanner.IsRisky("c.mp3"));

        // File .exe tải qua http (không mã hoá): trình duyệt giữ lại chờ người dùng xác nhận.
        count = DownloadService.Items.Count;
        var asked1 = DownloadService.RiskyAskCount;
        tab.Navigate(_server.Base + "file.bin?name=HD-thu-chuong-trinh.exe");
        await WaitUntil(() => DownloadService.Items.Count > count && (Final(DownloadService.Items[0]) || DownloadService.Items[0].Status.Contains("cảnh báo")), 60);
        var exe = DownloadService.Items.Count > count ? DownloadService.Items[0] : null;
        Check("File .exe không rõ nguồn: báo cho người dùng, không tự mở", exe != null && !exe.Status.StartsWith("Đang"), exe?.Status ?? "");
        Check("Bấm Có thì vẫn tải file .exe (đã hỏi trước)", exe != null && DownloadService.RiskyAskCount > asked1, exe?.Status ?? "không có lượt tải");
        Log($"  bảng tải xuống của WebView2 đang mở: {tab.Core!.IsDefaultDownloadDialogOpen}");
        await Shot("05a-canh-bao-exe");
        try { exe?.Operation?.Cancel(); } catch { }
        tab.Core.CloseDefaultDownloadDialog();
        // Dọn file thử: vừa huỷ tải thì Defender hoặc WebView2 có thể còn giữ file một lát.
        for (var k = 0; k < 20; k++)
        {
            try
            {
                foreach (var f in Directory.GetFiles(DownloadService.DownloadsFolder, "HD-thu-chuong-trinh*"))
                    File.Delete(f);
                break;
            }
            catch (Exception ex) when (ex is UnauthorizedAccessException or IOException)
            {
                await Task.Delay(500);
            }
        }

        DownloadsWindow.ShowFor(w);
        await Task.Delay(800);
        await Shot("05-tai-xuong");
        foreach (Window win in Application.Current.Windows)
            if (win is DownloadsWindow d)
                d.Close();
    }

    static bool Final(DownloadItem i) =>
        !i.Status.StartsWith("Đang");

    async Task TestAbdm()
    {
        if (!AbdmClient.IsInstalled)
        {
            Check("AB Download Manager có trên máy", false, "không tìm thấy");
            return;
        }
        Check("Tìm thấy AB Download Manager", true, AbdmClient.InstallDir!);
        var running = await AbdmClient.EnsureRunningAsync();
        Check("Kết nối cổng tích hợp trình duyệt của AB DM", running);
        if (!running)
            return;
        App.Settings.UseAbDownloadManager = true;
        DownloadService.SilentAbdm = true;
        var count = DownloadService.Items.Count;
        w.Active!.Navigate(_server!.Base + "file.bin?abdm=1&name=HD-thu-abdm.bin");
        await WaitUntil(() => DownloadService.Items.Count > count, 30);
        var item = DownloadService.Items.Count > count ? DownloadService.Items[0] : null;
        Check("Link tải được chuyển sang AB DM (WebView2 không tự tải)", item?.ViaAbdm == true, item?.Status ?? "không có lượt tải");
        // Chờ AB DM tải xong từ máy chủ thử.
        var hit = await WaitUntil(() => _server.AbdmHits > 0, 30);
        Check("AB DM đã tải file từ link được gửi", hit, $"AB DM gọi máy chủ {_server.AbdmHits} lần");
        await Task.Delay(5000);
        DownloadService.SilentAbdm = false;
        App.Settings.UseAbDownloadManager = false;
    }

    async Task TestIncognito()
    {
        var inc = new MainWindow(true);
        inc.Show();
        // Đợi trang tab mới mở xong đã: nếu không, "tải xong" của nó bị nhận nhầm là của trang thử và cookie ghi sai trang.
        await WaitUntil(() => inc.Active is { Core: not null, IsNewTabPage: true, IsLoading: false }, 30);
        await Task.Delay(500);
        var folder = inc.IncognitoFolder!;
        Check("Cửa sổ ẩn danh dùng hồ sơ tạm riêng", Directory.Exists(folder) && folder.StartsWith(Path.GetTempPath()), folder);
        var tab = inc.Active!;
        await NavigateAndWait(tab, _server!.Base + "page.html?setcookie", 20);
        await Eval(tab.Core!, "document.cookie = 'hdtest=1; max-age=3600'; localStorage.setItem('hdtest','1'); 1");
        var c = await tab.Core!.CookieManager.GetCookiesAsync(_server.Base);
        for (var k = 0; k < 10 && !c.Any(x => x.Name == "hdtest"); k++) // cookie vừa đặt có thể tới trễ một chút
        {
            await Task.Delay(300);
            c = await tab.Core.CookieManager.GetCookiesAsync(_server.Base);
        }
        Check("Ẩn danh: có cookie trong phiên", c.Any(x => x.Name == "hdtest"), tab.Core.Source);
        // Cookie ẩn danh không lọt sang cửa sổ thường.
        var normal = await w.Active!.Core!.CookieManager.GetCookiesAsync(_server.Base);
        Check("Cookie ẩn danh không lọt sang cửa sổ thường", normal.All(x => x.Name != "hdtest"));
        await NavigateAndWait(tab, "", 10);
        await Task.Delay(1000);
        await Shot("06-an-danh", inc);
        inc.CloseWindow();
        if (inc.IncognitoDeleteTask != null)
            await Task.WhenAny(inc.IncognitoDeleteTask, Task.Delay(30000));
        Check("Đóng cửa sổ ẩn danh thì xoá hồ sơ tạm", !Directory.Exists(folder), folder);
    }

    async Task TestDevToolsLock()
    {
        var tab = w.Active!;
        Check("Tab: tắt DevTools (F12, chuột phải Kiểm tra)", !tab.Core!.Settings.AreDevToolsEnabled);
        var ai = w.AiView?.CoreWebView2;
        if (ai != null)
            Check("Khung AI: tắt DevTools", !ai.Settings.AreDevToolsEnabled);
        const System.Windows.Input.ModifierKeys C = System.Windows.Input.ModifierKeys.Control, S = System.Windows.Input.ModifierKeys.Shift;
        Check("Khoá phím F12, Ctrl+Shift+I/J/C, Ctrl+U",
            DevToolsLock.IsBlockedKey(System.Windows.Input.Key.F12, System.Windows.Input.ModifierKeys.None) &&
            DevToolsLock.IsBlockedKey(System.Windows.Input.Key.I, C | S) && DevToolsLock.IsBlockedKey(System.Windows.Input.Key.J, C | S) &&
            DevToolsLock.IsBlockedKey(System.Windows.Input.Key.C, C | S) && DevToolsLock.IsBlockedKey(System.Windows.Input.Key.U, C));
        Check("Phím thường vẫn dùng được (Ctrl+T, Ctrl+C, Ctrl+I, gõ chữ U)",
            !DevToolsLock.IsBlockedKey(System.Windows.Input.Key.T, C) && !DevToolsLock.IsBlockedKey(System.Windows.Input.Key.C, C) &&
            !DevToolsLock.IsBlockedKey(System.Windows.Input.Key.I, C) && !DevToolsLock.IsBlockedKey(System.Windows.Input.Key.U, System.Windows.Input.ModifierKeys.None));
        await NavigateAndWait(tab, _server!.Base + "page.html", 20);
        await NavigateAndWait(tab, "view-source:" + _server.Base + "page.html", 10);
        await Task.Delay(800);
        var src = tab.Core!.Source ?? "";
        Check("Không mở được trang xem mã nguồn (view-source:)",
            !tab.Url.StartsWith("view-source", StringComparison.OrdinalIgnoreCase) && !src.StartsWith("view-source", StringComparison.OrdinalIgnoreCase), src);
        var cdp = await tab.Core.CallDevToolsProtocolMethodAsync("Runtime.evaluate", "{\"expression\":\"20+22\",\"returnByValue\":true}");
        Check("Lệnh nội bộ của app (dùng cho nút Tông) vẫn chạy", cdp.Contains("42"), cdp);
    }

    async Task TestWebSecurity()
    {
        var tab = w.Active!;
        Check("Chặn trang lừa đảo, mã độc (Microsoft Defender SmartScreen) đang bật", tab.Core!.Settings.IsReputationCheckingRequired);
        var fresh = new AppSettings();
        Check("Mặc định: bắt buộc https, chặn quảng cáo và theo dõi, chống lấy dấu vân tay",
            fresh.HttpsOnlyMode && fresh.AdBlockEnabled && fresh.AntiFingerprintEnabled);

        var savedHttps = App.Settings.HttpsOnlyMode;
        try
        {
            App.Settings.HttpsOnlyMode = true;
            var up = SecurityShield.TryUpgradeToHttps("http://example.com/a?b=1", out var https) && https == "https://example.com/a?b=1";
            var local = !SecurityShield.TryUpgradeToHttps(_server!.Base, out _);
            Check("Bắt buộc https: http tự chuyển sang https (trừ máy này)", up && local, https);
            Check("Nhận ra trang không an toàn",
                SecurityShield.IsInsecurePage("http://example.com/") && !SecurityShield.IsInsecurePage("https://example.com/") &&
                !SecurityShield.IsInsecurePage(_server.Base) && !SecurityShield.IsInsecurePage("view-source:http://example.com/"));

            // Trang http thật trên mạng: thanh địa chỉ hiện "Không an toàn".
            App.Settings.HttpsOnlyMode = false;
            await NavigateAndWait(tab, "http://neverssl.com", 30);
            await WaitUntil(() => tab.Url.StartsWith("http://", StringComparison.OrdinalIgnoreCase), 10);
            await Task.Delay(800);
            Check("Trang http hiện cảnh báo \"Không an toàn\" trên thanh địa chỉ", w.AddressWarningShown, tab.Url);
            await Shot("07-canh-bao-khong-an-toan");
        }
        finally
        {
            App.Settings.HttpsOnlyMode = savedHttps;
        }
        await NavigateAndWait(tab, _server.Base + "page.html", 20);
        await Task.Delay(500);
        Check("Trang https/máy này không hiện cảnh báo", !w.AddressWarningShown, tab.Url);

        // Trang xin vị trí: phải hỏi người dùng; bấm Không thì trang bị từ chối, hỏi một lần mỗi phiên.
        var asked = SitePermissions.AskCount;
        SitePermissions.TestAnswer = (_, _) => false;
        try
        {
            const string ask = "window.__geo='cho'; navigator.geolocation.getCurrentPosition(()=>window.__geo='duoc', e=>window.__geo='loi'+e.code); 1";
            await Eval(tab.Core!, ask);
            var geo = "";
            for (var k = 0; k < 60 && (geo = await Eval(tab.Core!, "window.__geo")) == "\"cho\""; k++)
                await Task.Delay(250);
            Check("Trang xin vị trí: hỏi người dùng trước, bấm Không thì bị từ chối",
                SitePermissions.AskCount == asked + 1 && geo == "\"loi1\"", $"đã hỏi {SitePermissions.AskCount - asked} lần, kết quả {geo}");
            await Eval(tab.Core!, ask);
            for (var k = 0; k < 60 && (geo = await Eval(tab.Core!, "window.__geo")) == "\"cho\""; k++)
                await Task.Delay(250);
            Check("Trang hỏi lại trong cùng phiên: nhớ lựa chọn, không hỏi lần nữa",
                SitePermissions.AskCount == asked + 1 && geo == "\"loi1\"", geo);
        }
        finally
        {
            SitePermissions.TestAnswer = (_, _) => true;
        }
    }

    async Task TestAi()
    {
        w.ShowAiPanel(true);
        await WaitUntil(() => w.AiReady != null, 10);
        if (w.AiReady != null)
            await Task.WhenAny(w.AiReady, Task.Delay(30000));
        foreach (var (key, name, _) in MainWindow.AiServicesList)
        {
            w.SelectAiService(key);
            if (w.AiReady != null)
                await Task.WhenAny(w.AiReady, Task.Delay(30000));
            var core = w.AiView?.CoreWebView2;
            if (core == null)
            {
                Check($"Thanh AI: {name}", false, "khung AI chưa sẵn sàng");
                continue;
            }
            var hostWord = key == "chatgpt" ? "chatgpt" : key == "gemini" ? "google" : "claude";
            await WaitUntil(() => Uri.TryCreate(core.Source, UriKind.Absolute, out var s0) && s0.Host.Contains(hostWord), 40);
            await Task.Delay(4000);
            var title = core.DocumentTitle;
            var body = await Eval(core, "document.body ? document.body.innerText.slice(0, 160) : ''");
            var loaded = Uri.TryCreate(core.Source, UriKind.Absolute, out var src) && src.Host.Contains(hostWord) && body.Trim('"').Length > 40;
            var onHost = src != null && src.Host.Contains(hostWord);
            Check($"Thanh AI: {name} mở được", loaded || (onHost && title.Length > 0), $"địa chỉ {core.Source}, tiêu đề \"{title}\", nội dung: {body.Replace("\\n", " ")}");
            await Shot($"07-ai-{key}");
        }

        // Đổi qua lại giữa các AI, ẩn rồi hiện thanh AI: giữ nguyên khung và trang, không tải lại.
        var first = MainWindow.AiServicesList[0].Key;
        var last = MainWindow.AiServicesList[^1].Key;
        w.SelectAiService(first);
        var firstView = w.AiView;
        var firstCore = firstView?.CoreWebView2;
        if (firstCore != null)
        {
            var marker = await Eval(firstCore, "window.__hdKeep = 'con-nguyen-' + Date.now(); window.__hdKeep");
            var navs = 0;
            void Count(object? s0, CoreWebView2NavigationStartingEventArgs e0) => navs++;
            firstCore.NavigationStarting += Count;
            w.SelectAiService(last);
            await Task.Delay(800);
            w.SelectAiService(first);
            await Task.Delay(800);
            w.ShowAiPanel(false);
            await Task.Delay(500);
            w.ShowAiPanel(true);
            await Task.Delay(800);
            w.SelectAiService(first); // bấm lại đúng AI đang mở
            await Task.Delay(800);
            firstCore.NavigationStarting -= Count;
            var still = await Eval(firstCore, "window.__hdKeep || ''");
            Check("Thanh AI: đổi AI, ẩn rồi hiện lại không tải lại trang (giữ cuộc trò chuyện)",
                navs == 0 && still == marker && w.AiView == firstView && w.AiViewCount == MainWindow.AiServicesList.Length,
                $"số lần tải lại {navs}, dấu trên trang trước {marker} sau {still}, số khung {w.AiViewCount}");
        }
        else
            Check("Thanh AI: đổi AI không tải lại trang", false, "khung AI chưa sẵn sàng");

        // Lần sau mở app: mở lại đúng trang AI lần trước (cùng trang AI, https).
        var lastUrls = App.Settings.AiLastUrls;
        Check("Thanh AI: nhớ trang đang xem của từng AI để mở lại lần sau",
            MainWindow.AiServicesList.Any(a => lastUrls.ContainsKey(a.Key)),
            string.Join(", ", lastUrls.Select(kv => kv.Key + "=" + kv.Value)));
        w.ShowAiPanel(false);
    }

    async Task TestTheme()
    {
        App.Settings.DarkTheme = false;
        App.ApplyTheme(false);
        w.Active!.Navigate("");
        await Task.Delay(2500);
        await Shot("08-giao-dien-sang");
        App.Settings.DarkTheme = true;
        App.ApplyTheme(true);
        w.Active.Navigate("");
        await Task.Delay(2500);
        await Shot("09-giao-dien-toi");
        Check("Đổi giao diện sáng / tối", true);
    }

    /// <summary>Hợp âm tổng hợp để thử dò tông: vòng I-vi-IV-V (trưởng) hoặc i-iv-V-i (thứ), có bass và trống.</summary>
    static float[] SynthSong(int tonic, bool minor, int sr, double seconds, double bpm)
    {
        var y = new float[(int)(seconds * sr)];
        int[][] maj = [[0, 4, 7], [9, 12, 16], [5, 9, 12], [7, 11, 14]];
        int[][] mnr = [[0, 3, 7], [5, 8, 12], [7, 11, 14], [0, 3, 7]];
        var prog = minor ? mnr : maj;
        double beat = 60.0 / bpm, bar = 4 * beat;
        void Note(double midi, double start, double dur, double vol)
        {
            double f0 = 440.0 * Math.Pow(2.0, (midi - 69.0) / 12.0);
            int a = (int)(start * sr), len = (int)(dur * sr);
            for (int i = 0; i < len && a + i < y.Length; i++)
            {
                double t = (double)i / sr, env = Math.Min(1.0, t * 50.0) * Math.Exp(-2.0 * t), v = 0;
                for (int h = 1; h <= 8 && f0 * h < sr / 2.0; h++) v += Math.Sin(2 * Math.PI * f0 * h * t) / h;
                y[a + i] += (float)(vol * env * v);
            }
        }
        int ci = 0;
        for (double t = 0; t < seconds; t += bar, ci = (ci + 1) % prog.Length)
        {
            foreach (var n in prog[ci]) Note(48 + tonic + n, t, bar, 0.12);
            Note(36 + tonic + prog[ci][0] % 12, t, bar, 0.2);
            for (int b = 0; b < 4; b++)
            {
                Note(60 + tonic + prog[ci][b % 3] % 12, t + b * beat, beat, 0.1);
                int k0 = (int)((t + b * beat) * sr);
                for (int i = 0; i < (int)(0.15 * sr) && k0 + i < y.Length; i++)
                {
                    double tt = (double)i / sr;
                    y[k0 + i] += (float)(0.6 * Math.Exp(-tt * 30) * Math.Sin(2 * Math.PI * (50 + 100 * Math.Exp(-tt * 40)) * tt));
                }
            }
        }
        return y;
    }

    async Task TestTong()
    {
        // 1) Đọc tông, tên bài trên tiêu đề video.
        var k1 = YouTubeTitle.ExtractKeys("Karaoke Đắp Mộ Cuộc Tình Tone Nữ (Am) | Nhạc Sống Hay Nhất");
        var n1 = YouTubeTitle.ExtractSong("Karaoke Đắp Mộ Cuộc Tình Tone Nữ (Am) | Nhạc Sống Hay Nhất");
        Check("Tiêu đề \"Tone Nữ (Am)\": tông nữ Am, tên bài đúng", k1.KeyFemale == "Am" && n1.Title == "Đắp Mộ Cuộc Tình", $"{k1.KeyFemale} / {n1.Title}");
        var k2 = YouTubeTitle.ExtractKeys("Đêm Lạnh Karaoke Tông Nam La Thứ");
        Check("Tiêu đề \"Tông Nam La Thứ\": tông nam Am", k2.KeyMale == "Am", k2.KeyMale);
        var n3 = YouTubeTitle.ExtractSong(YouTubeTitle.FromPageTitle("(3) Lạc Trôi - Sơn Tùng M-TP | Official MV - YouTube"));
        Check("Tách tên bài và ca sĩ", n3.Title == "Lạc Trôi" && n3.Artist == "Sơn Tùng M-TP", $"{n3.Title} / {n3.Artist}");
        var s4 = YouTubeTitle.ExtractSongs("MỸ TÂM - HẸN ƯỚC TỪ HƯ VÔ (LIVE) | MY SOUL 1981");
        Check("Tiêu đề \"Ca sĩ - Bài (Live)\": thử được tên bài", s4.Any(x => x.Title == "HẸN ƯỚC TỪ HƯ VÔ" && x.Artist == "MỸ TÂM"),
            string.Join(" | ", s4.Select(x => x.Title + " / " + x.Artist)));
        Check("Không nhận bài khác tên khi kho khớp mờ",
            !TongApi.TitleMatches("Bạc Phận", "Bạc Phan - Muou - Hát Nối") && TongApi.TitleMatches("Hẹn Ước Từ Hư Vô", "Hẹn Ước Từ Hư Vô (Live)"));
        Check("Không có tông trên tiêu đề thì để trống", YouTubeTitle.ExtractKeys("Lạc Trôi - Sơn Tùng M-TP").Empty);

        // 2) Dò tông từ âm thanh (đúng thuật toán C++ của Hồng Đăng Studio).
        var am = await Task.Run(() => KeyDetector.Detect(SynthSong(9, true, 48000, 30, 96), 48000));
        Check("Dò tông bản nhạc La thứ → Am", am.Ok && am.Key == "Am", $"{am.Key} tin cậy {am.Confidence:0.00}, {am.Bpm} BPM");
        var c = await Task.Run(() => KeyDetector.Detect(SynthSong(2, false, 44100, 30, 120), 44100));
        Check("Dò tông bản nhạc Rê trưởng → D, BPM ~120", c.Ok && c.Key == "D" && Math.Abs(c.Bpm - 120) < 3, $"{c.Key} tin cậy {c.Confidence:0.00}, {c.Bpm} BPM");
        var quiet = KeyDetector.Detect(new float[48000 * 5], 48000);
        Check("Im lặng thì không đoán bừa", !quiet.Ok, quiet.Message);
        var dec = TongDecision.Decide(am, YouTubeTitle.ExtractKeys("Beat Am"), null);
        Check("Máy dò khớp tiêu đề → tin cậy cao", dec.Ok && dec.Key == "Am" && dec.Confidence >= 0.95, $"{dec.Key} {dec.Confidence}");

        // 3) Tra kho tông thật trên hongdangstudio.com (chỉ đọc, không gửi gì).
        var web = await TongApi.LookupAsync("Shape of You", "Ed Sheeran", "", "");
        Check("Tra kho tông hongdangstudio.com", web.Ok && web.Error.Length == 0, $"có={web.Found} tông={web.Key} {web.Bpm} BPM {web.Message}{web.Error}");

        // 4) Nút Tông hiện trên trang YouTube, và nghe được tiếng video trong tab (không tải gì từ YouTube).
        var tab = w.Active!;
        Check("Nút Tông ẩn trên trang không phải YouTube", w.TongButton.Visibility != Visibility.Visible);
        await NavigateAndWait(tab, "https://www.youtube.com/watch?v=dQw4w9WgXcQ", 40);
        await Task.Delay(4000);
        Check("Nút Tông hiện trên trang xem video YouTube", w.TongButton.Visibility == Visibility.Visible, tab.Url);
        await Eval(tab.Core!, "(() => { const v = document.querySelector('.html5-video-player video'); if (v) { v.muted = true; if (v.paused) v.play().catch(()=>{}); } return !!v; })()");
        await WaitUntil(() => false, 3);
        var tap = new TabAudioTap(tab.Core!);
        var err = await tap.StartAsync();
        Check("Bắt đầu nghe tiếng video trong tab", err.Length == 0, err.Length > 0 ? err : $"{tap.SampleRate} Hz");
        if (err.Length == 0)
        {
            var got = new List<float>();
            for (int i = 0; i < 12 && got.Count < tap.SampleRate * 4; i++)
            {
                await Task.Delay(1000);
                got.AddRange(await tap.TakeAsync());
            }
            await tap.StopAsync();
            double rms = got.Count > 0 ? Math.Sqrt(got.Sum(v => (double)v * v) / got.Count) : 0;
            var secs = got.Count / (double)tap.SampleRate;
            Check("Nghe được tiếng video (kể cả khi video tắt tiếng)", secs >= 2 && rms > 1e-4, $"{secs:0.0} giây, mức {rms:0.0000}");
        }
        await Shot("11-nut-tong");
    }

    /// <summary>Bản Store tắt đúng các mục quy định không cho; bản GitHub vẫn còn đủ.</summary>
    async Task TestEdition()
    {
        var store = Edition.IsStore;
        Log($"  bản: {(store ? "Microsoft Store" : "GitHub")}, gói: {Edition.PackageFamilyName() ?? "(chạy ngoài gói)"}, dữ liệu: {AppSettings.DataDir}");
        Check("Nút Tải video: " + (store ? "ẩn" : "còn"), (w.VideoButton.Visibility != Visibility.Visible) == store);
        if (store)
        {
            var refused = false;
            try { await VideoTools.InstallMissingAsync((_, _) => { }, CancellationToken.None); }
            catch (VideoToolException) { refused = true; }
            Check("Không tải chương trình tải video từ ngoài gói", refused && VideoTools.Missing().All(t => VideoTools.Installed(t) == null));
        }
        Check("Nút Chạy lệnh trong thanh AI: " + (store ? "bỏ" : "còn"), MainWindow.AiPageScript.Contains("Chạy lệnh") != store && MainWindow.AiPageScript.Contains("Lưu file"));
        Check("Tự tải bộ cài từ GitHub: " + (store ? "tắt" : "bật"), Edition.SelfUpdate != store);
        var sw = new SettingsWindow { Owner = w };
        sw.Show();
        await Task.Delay(500);
        Check("Ô địa chỉ cập nhật trong Cài đặt: " + (store ? "ẩn" : "còn"), (sw.UpdateUrlBox.Visibility != Visibility.Visible) == store);
        sw.Close();
        Check("Mục đẩy lên GitHub trong menu: " + (store ? "bỏ" : "còn"), Edition.GitHubSyncMenu != store);
        Check("Tên trên cửa sổ khớp tên app", w.Title.EndsWith("Trình duyệt HD"), w.Title);

        // Nút Tông: bản Store phải hỏi trước, nhớ lựa chọn; bản GitHub như cũ.
        var savedShare = App.Settings.TongShare;
        var asked = 0;
        App.Settings.TongShare = null;
        MainWindow.TongShareAnswer = () => { asked++; return false; };
        var no = w.TongShareAllowed();
        var again = w.TongShareAllowed();
        Check(store ? "Nút Tông hỏi trước khi gửi dữ liệu, từ chối thì nhớ và không hỏi lại" : "Nút Tông: bản GitHub không đổi",
            store ? !no && !again && asked == 1 : no && again && asked == 0, $"hỏi {asked} lần");
        App.Settings.TongShare = null;
        MainWindow.TongShareAnswer = () => true;
        Check("Đồng ý thì nút Tông gửi được", w.TongShareAllowed());
        MainWindow.TongShareAnswer = null;
        App.Settings.TongShare = savedShare;

        if (store && Edition.PackageFamilyName() is { } pfn)
            Check("Dữ liệu nằm trong thư mục riêng của gói", AppSettings.DataDir.Contains(pfn) && Directory.Exists(App.ProfileDir), AppSettings.DataDir);
    }

    async Task TestSettings()
    {
        var sw = new SettingsWindow { Owner = w };
        sw.Show();
        await Task.Delay(1200);
        await Shot("10-cai-dat", sw);
        sw.Close();
        var r = await UpdateChecker.CheckAsync("");
        Check("Kiểm tra cập nhật khi chưa có máy chủ: báo chưa cấu hình", !r.Configured);
        Check("Phiên bản app", App.VersionText == "1.0.22", App.VersionText);
        Check("Tự cập nhật mặc định hỏi bản mới trên GitHub", App.Settings.UpdateUrl == AppSettings.DefaultUpdateUrl, App.Settings.UpdateUrl);
        var gh = await UpdateChecker.CheckAsync(AppSettings.DefaultUpdateUrl);
        Log($"  (cập nhật từ GitHub) đọc được: {gh.Ok}, bản mới nhất {gh.Latest}, tải: {gh.DownloadUrl} {gh.Error}");
    }

    const string YtState = """
        JSON.stringify((() => {
          const st = window.__hdYtStats || {};
          const p = document.querySelector('.html5-video-player');
          const v = p && p.querySelector('video');
          return {
            mode: st.mode || '', pruned: st.pruned || 0, placements: st.placements || [], adShows: st.adShows || 0,
            skipped: st.skipped || 0, dialogs: st.dialogs || 0,
            ad: !!p && (p.classList.contains('ad-showing') || p.classList.contains('ad-interrupting')),
            t: v ? v.currentTime : -1, dur: v ? v.duration : -1, paused: v ? v.paused : true, ready: v ? v.readyState : 0,
            title: document.title, err: !!document.querySelector('.ytp-error'),
            feedAds: document.querySelectorAll('ytd-ad-slot-renderer, ytd-in-feed-ad-layout-renderer, #player-ads').length,
            feedAdsVisible: [...document.querySelectorAll('ytd-ad-slot-renderer, ytd-in-feed-ad-layout-renderer, #player-ads')].filter(e => e.offsetHeight > 0).length
          };
        })())
        """;

    static async Task<System.Text.Json.JsonElement> EvalJson(CoreWebView2 core, string js)
    {
        var raw = await Eval(core, js);
        try
        {
            var inner = System.Text.Json.JsonSerializer.Deserialize<string>(raw) ?? "{}";
            return System.Text.Json.JsonDocument.Parse(inner).RootElement.Clone();
        }
        catch { return System.Text.Json.JsonDocument.Parse("{}").RootElement.Clone(); }
    }

    const string YtPlay = "(() => { const v = document.querySelector('.html5-video-player video'); if (v) { v.muted = true; if (v.paused) v.play().catch(()=>{}); } return !!v; })()";

    /// <summary>Tìm vài video dài (có thể có quảng cáo giữa video) từ trang tìm kiếm YouTube.</summary>
    async Task<List<string>> FindYouTubeVideos(BrowserTab tab)
    {
        var ids = new List<string> { "dQw4w9WgXcQ", "kJQP7kiw5Fk" };
        await NavigateAndWait(tab, "https://www.youtube.com/results?search_query=phim+ho%E1%BA%A1t+h%C3%ACnh+tr%E1%BB%8Dn+b%E1%BB%99&sp=EgIYAg%253D%253D", 30);
        await Task.Delay(5000);
        var r = await Eval(tab.Core!, "JSON.stringify([...document.querySelectorAll('ytd-video-renderer a#thumbnail[href*=\"watch?v=\"]')].slice(0,6).map(a => new URL(a.href).searchParams.get('v')))");
        try
        {
            var arr = System.Text.Json.JsonSerializer.Deserialize<string[]>(System.Text.Json.JsonSerializer.Deserialize<string>(r) ?? "[]") ?? [];
            ids.AddRange(arr.Where(x => !string.IsNullOrEmpty(x)).Distinct().Take(3));
        }
        catch { }
        Log("  video thử: " + string.Join(", ", ids));
        return ids;
    }

    async Task<System.Text.Json.JsonElement> WatchYouTube(BrowserTab tab, string id, int seconds)
    {
        await NavigateAndWait(tab, "https://www.youtube.com/watch?v=" + id, 30);
        System.Text.Json.JsonElement st = default;
        for (var i = 0; i < seconds; i++)
        {
            await Eval(tab.Core!, YtPlay);
            await Task.Delay(1000);
        }
        st = await EvalJson(tab.Core!, YtState);
        return st;
    }

    static string Short(System.Text.Json.JsonElement st)
    {
        string P(string k) => st.TryGetProperty(k, out var v) ? v.ToString() : "?";
        var places = st.TryGetProperty("placements", out var pl) && pl.ValueKind == System.Text.Json.JsonValueKind.Array
            ? string.Join(" ", pl.EnumerateArray().Select(x => x.GetProperty("start").GetDouble() == 0 ? "trước" : $"giữa@{x.GetProperty("start").GetDouble() / 1000:0}s"))
            : "";
        return $"quảng cáo khai báo=[{places}] lọc={P("pruned")} lượt hiện QC={P("adShows")} bỏ qua={P("skipped")} đang QC={P("ad")} t={P("t")}/{P("dur")} dừng={P("paused")} lỗi={P("err")} QC ô={P("feedAdsVisible")}/{P("feedAds")}";
    }

    async Task TestYouTube()
    {
        var tab = w.Active!;
        tab.SetMuted(true);
        var ids = await FindYouTubeVideos(tab);

        // 1) Tắt chặn: xem video nào thật sự có quảng cáo (trước video / giữa video).
        App.Settings.AdBlockEnabled = false;
        await tab.ApplyYouTubeScriptAsync();
        var withAds = new List<(string id, double[] mids)>();
        foreach (var id in ids)
        {
            var st = await WatchYouTube(tab, id, 10);
            Log($"  [tắt chặn] {id}: {Short(st)}");
            var pl = st.TryGetProperty("placements", out var p) && p.ValueKind == System.Text.Json.JsonValueKind.Array ? p.EnumerateArray().ToList() : [];
            var adShows = st.TryGetProperty("adShows", out var a) ? a.GetInt32() : 0;
            var dur = st.TryGetProperty("dur", out var dd) && dd.ValueKind == System.Text.Json.JsonValueKind.Number ? dd.GetDouble() : 0;
            var midList = pl.Select(x => x.GetProperty("start").GetDouble()).Where(x => x >= 1000 && (dur <= 0 || x / 1000 < dur - 10)).ToArray();
            if (midList.Length > 0)
            {
                // Không chặn: tua tới trước mốc quảng cáo giữa video để xem quảng cáo có hiện không.
                var at = midList[0] / 1000;
                await Eval(tab.Core!, $"(() => {{ const v = document.querySelector('.html5-video-player video'); if (v) v.currentTime = {Math.Max(0, at - 3).ToString(System.Globalization.CultureInfo.InvariantCulture)}; }})()");
                for (var i = 0; i < 10; i++) { await Eval(tab.Core!, YtPlay); await Task.Delay(1000); }
                var stm = await EvalJson(tab.Core!, YtState);
                Log($"  [tắt chặn] {id} qua mốc {at:0}s: {Short(stm)}");
                adShows = stm.TryGetProperty("adShows", out var a2) ? a2.GetInt32() : adShows;
            }
            if (pl.Count > 0 || adShows > 0)
                withAds.Add((id, midList));
            if (withAds.Count == 1 && adShows > 0)
                await Shot("03y-youtube-khong-chan");
        }
        Check("Tìm được video YouTube có quảng cáo để thử", withAds.Count > 0,
            $"{withAds.Count}/{ids.Count} video có quảng cáo; có quảng cáo giữa video: {withAds.Count(x => x.mids.Length > 0)}");

        // 2) Bật chặn: cùng các video đó phải không còn quảng cáo, video vẫn phát.
        App.Settings.AdBlockEnabled = true;
        await tab.ApplyYouTubeScriptAsync();
        var targets = withAds.Count > 0 ? withAds : ids.Select(i => (i, Array.Empty<double>())).ToList();
        var first = true;
        foreach (var (id, mids) in targets)
        {
            var blockedBefore = tab.BlockedCount;
            var st = await WatchYouTube(tab, id, 12);
            Log($"  [bật chặn] {id}: {Short(st)}");
            if (first) { await Shot("03y-youtube-chan"); first = false; }
            var t1 = st.GetProperty("t").GetDouble();
            await Task.Delay(4000);
            var st2 = await EvalJson(tab.Core!, YtState);
            var t2 = st2.GetProperty("t").GetDouble();
            var shows = st2.GetProperty("adShows").GetInt32();
            Check($"YouTube {id}: không có quảng cáo trước video", shows == 0 && !st2.GetProperty("ad").GetBoolean(),
                $"lượt QC hiện {shows}, tự bỏ qua {st2.GetProperty("skipped")}");
            Check($"YouTube {id}: video vẫn phát bình thường", t2 > t1 + 1 && !st2.GetProperty("err").GetBoolean(),
                $"thời gian {t1:0.0}s → {t2:0.0}s");
            // Giữa video: tua tới trước mốc quảng cáo, xem qua mốc đó.
            var vdur = st2.GetProperty("dur").GetDouble();
            var points = mids.Where(m => m / 1000 < vdur - 10).Take(2).Select(m => m / 1000).ToArray();
            if (points.Length == 0)
                points = [Math.Max(10, vdur * 0.5)];
            foreach (var at in points)
            {
                await Eval(tab.Core!, $"(() => {{ const v = document.querySelector('.html5-video-player video'); if (v) v.currentTime = {Math.Max(0, at - 3).ToString(System.Globalization.CultureInfo.InvariantCulture)}; }})()");
                for (var i = 0; i < 10; i++) { await Eval(tab.Core!, YtPlay); await Task.Delay(1000); }
                var st3 = await EvalJson(tab.Core!, YtState);
                var t3 = st3.GetProperty("t").GetDouble();
                Check($"YouTube {id}: không có quảng cáo giữa video (mốc {at:0}s{(mids.Length > 0 ? ", có khai báo" : "")})",
                    st3.GetProperty("adShows").GetInt32() == 0 && !st3.GetProperty("ad").GetBoolean() && t3 > at - 1 && !st3.GetProperty("err").GetBoolean(),
                    Short(st3));
            }
            Log($"  yêu cầu bị chặn trên trang: {tab.BlockedCount - blockedBefore}");
        }

        // 3) Trang chủ: ô quảng cáo bị ẩn.
        await NavigateAndWait(tab, "https://www.youtube.com/", 30);
        await Task.Delay(6000);
        var home = await EvalJson(tab.Core!, YtState);
        Check("Trang chủ YouTube: khung quảng cáo bị ẩn", home.GetProperty("feedAdsVisible").GetInt32() == 0,
            $"{home.GetProperty("feedAds")} khung QC trong trang, đang hiện {home.GetProperty("feedAdsVisible")}");
        tab.SetMuted(false);
    }

    /// <summary>Bấm chuột thật (qua DevTools: sự kiện isTrusted, có cử chỉ người dùng).</summary>
    static async Task<bool> RealClick(CoreWebView2 core, string selectorOrPoint, string button = "left", int modifiers = 0)
    {
        double x, y;
        if (selectorOrPoint.StartsWith("@"))
        {
            var xy = selectorOrPoint[1..].Split(',');
            x = double.Parse(xy[0], System.Globalization.CultureInfo.InvariantCulture);
            y = double.Parse(xy[1], System.Globalization.CultureInfo.InvariantCulture);
        }
        else
        {
            var r = await Eval(core, $"(() => {{ const e = document.querySelector({System.Text.Json.JsonSerializer.Serialize(selectorOrPoint)}); if (!e) return ''; e.scrollIntoView({{block:'center'}}); const b = e.getClientRects()[0] || e.getBoundingClientRect(); return (b.left + Math.min(b.width/2, 20)) + ',' + (b.top + b.height/2); }})()");
            var t = System.Text.Json.JsonSerializer.Deserialize<string>(r) ?? "";
            if (t == "")
                return false;
            var xy = t.Split(',');
            x = double.Parse(xy[0], System.Globalization.CultureInfo.InvariantCulture);
            y = double.Parse(xy[1], System.Globalization.CultureInfo.InvariantCulture);
        }
        string P(string type) => System.Text.Json.JsonSerializer.Serialize(new { type, x, y, button, clickCount = 1, modifiers, buttons = button == "middle" ? 4 : 1 });
        await core.CallDevToolsProtocolMethodAsync("Input.dispatchMouseEvent", System.Text.Json.JsonSerializer.Serialize(new { type = "mouseMoved", x, y }));
        await core.CallDevToolsProtocolMethodAsync("Input.dispatchMouseEvent", P("mousePressed"));
        await Task.Delay(40);
        await core.CallDevToolsProtocolMethodAsync("Input.dispatchMouseEvent", P("mouseReleased"));
        return true;
    }

    async Task TestPopups()
    {
        App.Settings.AdBlockEnabled = true;
        var tab = w.Active!;
        await tab.ApplyYouTubeScriptAsync();
        var core = tab.Core!;
        var srv = _server!;

        async Task<(int newTabs, string[] urls, int ads, string here)> Case(string mode, Func<Task> act)
        {
            foreach (var t in w.Tabs.Where(t => t != tab).ToList())
                w.CloseTab(t);
            await w.ActivateAsync(tab);
            await NavigateAndWait(tab, srv.Base + "pop.html?mode=" + mode, 15);
            await Task.Delay(400);
            foreach (var t in w.Tabs.Where(t => t != tab).ToList())
                w.CloseTab(t);
            var old = w.Tabs.ToHashSet();
            var before = w.Tabs.Count;
            var ads = srv.AdHits;
            await act();
            await Task.Delay(2500);
            var extra = w.Tabs.Where(t => !old.Contains(t)).ToList();
            await Task.Delay(500);
            return (w.Tabs.Count - before, extra.Select(t => t.Url).ToArray(), srv.AdHits - ads, tab.Core?.Source ?? "");
        }
        string D((int newTabs, string[] urls, int ads, string here) r) =>
            $"tab mới {r.newTabs} [{string.Join(", ", r.urls)}], trang QC được mở {r.ads} lần, tab hiện tại: {r.here}, đã chặn {tab.PopupsBlocked}";

        var r = await Case("popunder", () => RealClick(core, "#real"));
        Check("Popunder: bấm link thật → chỉ mở link thật, không mở quảng cáo",
            r.ads == 0 && r.urls.Length == 1 && r.urls[0].Contains("target.html?real"), D(r));
        r = await Case("popunder", () => RealClick(core, "#bg"));
        Check("Popunder: bấm vào nền trang → không mở quảng cáo", r.ads == 0 && r.newTabs == 0, D(r));
        r = await Case("synthetic", () => RealClick(core, "#bg"));
        Check("Script tạo link ẩn rồi tự bấm → chặn", r.ads == 0 && r.newTabs == 0, D(r));
        r = await Case("overlay", async () => { await RealClick(core, "@60,40"); await Task.Delay(500); await RealClick(core, "#real"); });
        Check("Lớp phủ trong suốt bắt cú bấm → chặn; bấm lại link vẫn mở", r.ads == 0 && r.urls.Length == 1 && r.urls[0].Contains("target.html?real"), D(r));
        r = await Case("iframe", () => RealClick(core, "#bg"));
        Check("Mượn window.open từ iframe ẩn để né chặn → vẫn chặn", r.ads == 0 && r.newTabs == 0, D(r));
        r = await Case("timer", () => Task.CompletedTask);
        Check("Tự bật cửa sổ không do người dùng bấm → chặn", r.ads == 0 && r.newTabs == 0, D(r));
        r = await Case("redirect", () => Task.Delay(1500));
        Check("Tự chuyển hướng sang tên miền quảng cáo → chặn", r.here.Contains("pop.html"), D(r));
        r = await Case("tabunder", () => RealClick(core, "#tu"));
        Check("Tab-under (mở tab mới rồi đẩy trang cũ sang quảng cáo) → chặn", r.ads == 0 && r.here.Contains("pop.html") && r.urls.Any(u => u.Contains("target.html?tu")), D(r));
        r = await Case("", () => RealClick(core, "#btn"));
        Check("Nút mở cửa sổ thật (chia sẻ) vẫn mở", r.urls.Any(u => u.Contains("target.html?share")), D(r));
        r = await Case("", () => RealClick(core, "#same"));
        Check("Bấm link thường (cùng tab) vẫn chuyển trang", r.here.Contains("target.html?same"), D(r));
        r = await Case("", () => RealClick(core, "#real", "middle"));
        Check("Bấm chuột giữa vào link → mở tab mới", r.urls.Any(u => u.Contains("target.html?real")), D(r));
        lock (srv.AdLog) if (srv.AdLog.Count > 0) Log("  trang QC đã bị gọi: " + string.Join(", ", srv.AdLog));
        Log("  nhật ký chặn: " + string.Join(" | ", tab.PopupLog.TakeLast(12)));

        // Trang thật: bấm link bài viết vẫn mở bình thường.
        foreach (var t in w.Tabs.Where(t => t != tab).ToList())
            w.CloseTab(t);
        foreach (var (site, sel) in new[] { ("https://vnexpress.net/", "article.item-news h3.title-news a[href]"), ("https://dantri.com.vn/", "article h3 a[href]") })
        {
            await NavigateAndWait(tab, site, 30);
            await Task.Delay(3000);
            var href = System.Text.Json.JsonSerializer.Deserialize<string>(await Eval(core, $"(() => {{ const a = document.querySelector({System.Text.Json.JsonSerializer.Serialize(sel)}); return a ? a.href : ''; }})()")) ?? "";
            var before = w.Tabs.Count;
            await Eval(core, $"document.querySelector({System.Text.Json.JsonSerializer.Serialize(sel)}).scrollIntoView({{block:'center'}})");
            await Task.Delay(1500); // chờ trang hết xê dịch bố cục
            var hit = await Eval(core, $"(() => {{ const a = document.querySelector({System.Text.Json.JsonSerializer.Serialize(sel)}); const b = a.getClientRects()[0] || a.getBoundingClientRect(); const e = document.elementFromPoint(b.left + Math.min(b.width/2, 20), b.top + b.height/2); return (e === a || a.contains(e)) + ' ' + (e ? e.outerHTML.slice(0, 120) : ''); }})()");
            Log($"  điểm bấm trên {new Uri(site).Host}: {hit}");
            // Bấm vào chỗ trống của trang (không phải link): không được bật tab quảng cáo.
            var pb = tab.PopupsBlocked;
            await RealClick(core, "@5,300");
            await Task.Delay(2500);
            var stray = w.Tabs.Where(t => t != tab).Select(t => t.Url).ToList();
            Check($"Bấm chỗ trống trên {new Uri(site).Host}: không bật tab quảng cáo", stray.Count == 0 && (tab.Core?.Source ?? "").TrimEnd('/') == site.TrimEnd('/'),
                $"tab mở thêm {stray.Count} [{string.Join(", ", stray)}], đã chặn thêm {tab.PopupsBlocked - pb}");
            foreach (var t in w.Tabs.Where(t => t != tab).ToList())
                w.CloseTab(t);
            await w.ActivateAsync(tab);
            await RealClick(core, sel);
            await WaitUntil(() => (tab.Core?.Source ?? "") != site && !tab.IsLoading, 20);
            await Task.Delay(1500);
            var now = tab.Core?.Source ?? "";
            var others = w.Tabs.Where(t => t != tab).Select(t => t.Url).ToList();
            Check($"Bấm link bài viết thật trên {new Uri(site).Host} vẫn mở đúng bài", href != "" && now.TrimEnd('/') == href.TrimEnd('/') ,
                $"link {href} → tab đang ở {now}; tab khác mở thêm: {others.Count} [{string.Join(", ", others)}]; đã chặn {tab.PopupsBlocked}");
            foreach (var t in w.Tabs.Where(t => t != tab).ToList())
                w.CloseTab(t);
        }
        await Shot("03p-chan-popup");
    }

    // ------------------------------------------------------------------ tiện ích

    async Task<(bool ok, int status)> NavigateAndWait(BrowserTab tab, string input, int seconds)
    {
        var core = tab.Core!;
        var tcs = new TaskCompletionSource<(bool, int)>();
        void Done(object? s, CoreWebView2NavigationCompletedEventArgs e) => tcs.TrySetResult((e.IsSuccess, e.HttpStatusCode));
        core.NavigationCompleted += Done;
        tab.Navigate(input);
        var r = await Task.WhenAny(tcs.Task, Task.Delay(seconds * 1000));
        core.NavigationCompleted -= Done;
        await Task.Delay(300);
        return r == tcs.Task ? tcs.Task.Result : (false, 0);
    }

    static async Task<string> Eval(CoreWebView2 core, string js)
    {
        try { return await core.ExecuteScriptAsync(js); }
        catch (Exception ex) { return "lỗi: " + ex.Message; }
    }

    static async Task<bool> WaitUntil(Func<bool> cond, int seconds)
    {
        var end = DateTime.Now.AddSeconds(seconds);
        while (DateTime.Now < end)
        {
            if (cond())
                return true;
            await Task.Delay(250);
        }
        return cond();
    }

    [DllImport("user32.dll")] static extern IntPtr GetDC(IntPtr hwnd);
    [DllImport("user32.dll")] static extern int ReleaseDC(IntPtr hwnd, IntPtr dc);
    [DllImport("gdi32.dll")] static extern IntPtr CreateCompatibleDC(IntPtr dc);
    [DllImport("gdi32.dll")] static extern IntPtr CreateCompatibleBitmap(IntPtr dc, int w, int h);
    [DllImport("gdi32.dll")] static extern IntPtr SelectObject(IntPtr dc, IntPtr obj);
    [DllImport("gdi32.dll")] static extern bool BitBlt(IntPtr dst, int x, int y, int w, int h, IntPtr src, int sx, int sy, int rop);
    [DllImport("gdi32.dll")] static extern bool DeleteObject(IntPtr obj);
    [DllImport("gdi32.dll")] static extern bool DeleteDC(IntPtr dc);
    [DllImport("user32.dll")] static extern bool GetWindowRect(IntPtr hwnd, out RECT r);
    [DllImport("user32.dll")] static extern bool SetForegroundWindow(IntPtr hwnd);
    [StructLayout(LayoutKind.Sequential)] struct RECT { public int Left, Top, Right, Bottom; }

    /// <summary>Chụp cửa sổ đúng như trên màn hình (kể cả nội dung WebView2).</summary>
    async Task Shot(string name, Window? win = null)
    {
        win ??= w;
        try
        {
            win.Activate();
            await Task.Delay(600);
            var hwnd = new WindowInteropHelper(win).Handle;
            SetForegroundWindow(hwnd);
            GetWindowRect(hwnd, out var r);
            int width = r.Right - r.Left, height = r.Bottom - r.Top;
            var screen = GetDC(IntPtr.Zero);
            var mem = CreateCompatibleDC(screen);
            var bmp = CreateCompatibleBitmap(screen, width, height);
            var old = SelectObject(mem, bmp);
            BitBlt(mem, 0, 0, width, height, screen, r.Left, r.Top, 0x00CC0020);
            SelectObject(mem, old);
            var src = Imaging.CreateBitmapSourceFromHBitmap(bmp, IntPtr.Zero, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
            DeleteObject(bmp);
            DeleteDC(mem);
            ReleaseDC(IntPtr.Zero, screen);
            var enc = new PngBitmapEncoder();
            enc.Frames.Add(BitmapFrame.Create(src));
            using var fs = File.Create(Path.Combine(outDir, name + ".png"));
            enc.Save(fs);
        }
        catch (Exception ex)
        {
            Log($"  (không chụp được {name}: {ex.Message})");
        }
    }
}

/// <summary>Máy chủ HTTP rất nhỏ trên 127.0.0.1 phục vụ trang thử, file tải và file EICAR.</summary>
sealed class TestServer : IDisposable
{
    public const int FileSize = 300 * 1024;
    readonly TcpListener _listener;
    readonly CancellationTokenSource _cts = new();
    public string Base { get; }
    public int AbdmHits;
    public int AdHits;
    public readonly List<string> AdLog = [];
    /// <summary>Thư mục video thử phục vụ ở /clip/; dựng khi có người hỏi lần đầu.</summary>
    public string MediaDir = "";
    public Action? OnMediaRequest;
    /// <summary>Trả lời riêng cho bài kiểm tra (phương thức, đường dẫn, tiêu đề, thân) → (mã, kiểu, thân, tiêu đề thêm) hoặc null.</summary>
    public Func<string, string, string, string, (int Status, string Type, string Body, string Extra)?>? Custom;
    /// <summary>Trang "quảng cáo" ở tên miền khác (localhost ≠ 127.0.0.1) và không có trong danh sách chặn.</summary>
    public string AdUrl => Base.Replace("127.0.0.1", "localhost") + "ad.html?x=1";

    const string PopPage = """
        <!DOCTYPE html><html lang="vi"><head><meta charset="utf-8"><title>Trang popup thử</title>
        <style>body{margin:0;font:16px sans-serif}.box{position:absolute;width:140px;height:40px;display:block}#ov{position:fixed;inset:0;background:transparent;display:none;z-index:9}</style>
        </head><body>
        <a id="real" class="box" style="left:20px;top:20px" href="/target.html?real" target="_blank">Link thật</a>
        <a id="same" class="box" style="left:20px;top:80px" href="/target.html?same">Link cùng tab</a>
        <button id="btn" class="box" style="left:20px;top:140px" onclick="window.open('/target.html?share','share','width=400,height=300')">Chia sẻ</button>
        <div id="bg" class="box" style="left:300px;top:20px;background:#eee">Nền trang</div>
        <a id="tu" class="box" style="left:20px;top:200px" href="/target.html?tu" target="_blank">Tab-under</a>
        <div id="ov"></div>
        <script>
        const AD = 'AD_URL';
        const mode = new URLSearchParams(location.search).get('mode') || '';
        if (mode === 'popunder') document.addEventListener('click', () => { window.open(AD + '&popunder'); }, true);
        if (mode === 'synthetic') document.addEventListener('click', () => { const a = document.createElement('a'); a.href = AD + '&synthetic'; a.target = '_blank'; a.click(); });
        if (mode === 'overlay') { const o = document.getElementById('ov'); o.style.display = 'block'; o.addEventListener('click', () => { o.remove(); window.open(AD + '&overlay'); }); }
        if (mode === 'iframe') document.addEventListener('click', () => { const f = document.createElement('iframe'); f.style.display = 'none'; document.body.appendChild(f); f.contentWindow.open(AD + '&iframe'); });
        if (mode === 'timer') setTimeout(() => window.open(AD + '&timer'), 300);
        if (mode === 'redirect') setTimeout(() => { location.href = 'https://ad.doubleclick.net/ddm/clk/hdtest'; }, 300);
        if (mode === 'tabunder') document.getElementById('tu').addEventListener('click', () => setTimeout(() => { location.href = AD + '&tabunder'; }, 50));
        </script></body></html>
        """;

    public TestServer()
    {
        _listener = new TcpListener(IPAddress.Loopback, 0);
        _listener.Start();
        Base = $"http://127.0.0.1:{((IPEndPoint)_listener.LocalEndpoint).Port}/";
        _ = Task.Run(AcceptLoop);
    }

    async Task AcceptLoop()
    {
        while (!_cts.IsCancellationRequested)
        {
            TcpClient c;
            try { c = await _listener.AcceptTcpClientAsync(_cts.Token); }
            catch { return; }
            _ = Task.Run(() => Handle(c));
        }
    }

    async Task Handle(TcpClient c)
    {
        using var _ = c;
        try
        {
            var s = c.GetStream();
            var buf = new byte[8192];
            var n = await s.ReadAsync(buf);
            var raw = new List<byte>(buf[..n]);
            // Đọc hết thân yêu cầu (POST/PUT) theo Content-Length.
            while (true)
            {
                var txt = Encoding.UTF8.GetString(raw.ToArray());
                var he = txt.IndexOf("\r\n\r\n", StringComparison.Ordinal);
                if (he < 0) { if (n == 0) break; n = await s.ReadAsync(buf); if (n == 0) break; raw.AddRange(buf[..n]); continue; }
                var m = System.Text.RegularExpressions.Regex.Match(txt[..he], @"(?im)^content-length:\s*(\d+)");
                var want = m.Success ? int.Parse(m.Groups[1].Value) : 0;
                var have = raw.Count - Encoding.UTF8.GetByteCount(txt[..(he + 4)]);
                if (have >= want) break;
                n = await s.ReadAsync(buf);
                if (n == 0) break;
                raw.AddRange(buf[..n]);
            }
            var req = Encoding.UTF8.GetString(raw.ToArray());
            var line = req.Split("\r\n")[0].Split(' ');
            var path = line.Length > 1 ? line[1] : "/";
            var headEnd = req.IndexOf("\r\n\r\n", StringComparison.Ordinal);
            if (Custom != null && headEnd > 0 && Custom(line[0], path, req[..headEnd], req[(headEnd + 4)..]) is { } cr)
            {
                var cb = Encoding.UTF8.GetBytes(cr.Body);
                var reason = cr.Status switch { 200 => "OK", 401 => "Unauthorized", 404 => "Not Found", 409 => "Conflict", _ => "Status" };
                await s.WriteAsync(Encoding.UTF8.GetBytes($"HTTP/1.1 {cr.Status} {reason}\r\nContent-Type: {cr.Type}\r\nContent-Length: {cb.Length}\r\n{cr.Extra}Cache-Control: no-store\r\nConnection: close\r\n\r\n"));
                await s.WriteAsync(cb);
                return;
            }
            byte[] body;
            string type, extra = "";
            if (path.StartsWith("/page.html"))
            {
                type = "text/html; charset=utf-8";
                body = Encoding.UTF8.GetBytes("""
                    <!DOCTYPE html><html lang="vi"><head><meta charset="utf-8"><title>Trang thử HD</title>
                    <script>window.__adsLoaded = [];</script>
                    <script src="https://securepubads.g.doubleclick.net/tag/js/gpt.js" onload="__adsLoaded.push('gpt')"></script>
                    <script src="https://pagead2.googlesyndication.com/pagead/js/adsbygoogle.js" onload="__adsLoaded.push('adsense')"></script>
                    <script src="https://static.criteo.net/js/ld/publishertag.js" onload="__adsLoaded.push('criteo')"></script>
                    </head><body><h1>Trang thử: chữ tiếng Việt đúng dấu – Ẩn danh, tải xuống</h1>
                    <img src="https://ad.doubleclick.net/ddm/ad.gif" alt="">
                    <audio src="/tone.wav" controls loop></audio>
                    </body></html>
                    """);
            }
            else if (path.StartsWith("/pop.html"))
            {
                type = "text/html; charset=utf-8";
                body = Encoding.UTF8.GetBytes(PopPage.Replace("AD_URL", AdUrl));
            }
            else if (path.StartsWith("/type.html"))
            {
                type = "text/html; charset=utf-8";
                body = Encoding.UTF8.GetBytes("""
                    <!DOCTYPE html><html lang="vi"><head><meta charset="utf-8"><title>Gõ thử</title></head><body style="font:16px sans-serif">
                    <input id="t" style="width:400px"><br><textarea id="a" style="width:400px"></textarea><br>
                    <div id="c" contenteditable="true" style="width:400px;min-height:30px;border:1px solid #888"></div>
                    <input id="pw" type="password"><input id="em" type="email">
                    <script>window.__inputEvents=0;document.addEventListener('input',()=>window.__inputEvents++,true);</script>
                    </body></html>
                    """);
            }
            else if (path.StartsWith("/login.html") || path.StartsWith("/after.html"))
            {
                type = "text/html; charset=utf-8";
                body = Encoding.UTF8.GetBytes("""
                    <!DOCTYPE html><html lang="vi"><head><meta charset="utf-8"><title>Đăng nhập thử</title></head><body style="font:16px sans-serif">
                    <form id="f" action="/after.html" method="post"><input id="user" name="username" autocomplete="username"><br>
                    <input id="pass" name="password" type="password"><br><button id="go" type="submit">Đăng nhập</button></form>
                    </body></html>
                    """);
            }
            else if (path.StartsWith("/target.html"))
            {
                type = "text/html; charset=utf-8";
                body = Encoding.UTF8.GetBytes("<!DOCTYPE html><meta charset=utf-8><title>Trang đích</title><h1>Trang đích thật</h1>");
            }
            else if (path.StartsWith("/ad.html"))
            {
                Interlocked.Increment(ref AdHits);
                lock (AdLog) AdLog.Add(path);
                type = "text/html; charset=utf-8";
                body = Encoding.UTF8.GetBytes("<!DOCTYPE html><meta charset=utf-8><title>QUẢNG CÁO</title><h1>Trang quảng cáo</h1>");
            }
            else if (path.StartsWith("/tone.wav"))
            {
                type = "audio/wav";
                body = Tone();
            }
            else if (path.StartsWith("/file.bin"))
            {
                if (path.Contains("abdm=1") && !req.Contains("Sec-Fetch-", StringComparison.OrdinalIgnoreCase))
                    Interlocked.Increment(ref AbdmHits);
                var name = path.Contains("name=") ? Uri.UnescapeDataString(path[(path.IndexOf("name=") + 5)..]) : "HD-thu-tai.bin";
                type = "application/octet-stream";
                extra = $"Content-Disposition: attachment; filename=\"{name}\"\r\n";
                body = new byte[FileSize];
                new Random(1).NextBytes(body);
            }
            else if (path.StartsWith("/clip/") && MediaDir.Length > 0)
            {
                OnMediaRequest?.Invoke();
                var file = Path.Combine(MediaDir, Path.GetFileName(path.Split('?')[0]));
                if (!File.Exists(file))
                {
                    await s.WriteAsync("HTTP/1.1 404 Not Found\r\nContent-Length: 0\r\nConnection: close\r\n\r\n"u8.ToArray());
                    return;
                }
                type = file.EndsWith(".mpd") ? "application/dash+xml" : "video/mp4";
                body = await File.ReadAllBytesAsync(file);
            }
            else if (path.StartsWith("/eicar"))
            {
                // Chuỗi thử EICAR được ghép lúc chạy để chính file app không bị nhận nhầm là virus.
                type = "application/octet-stream";
                extra = "Content-Disposition: attachment; filename=\"HD-thu-eicar.com\"\r\n";
                var parts = new[] { "X5O!P%@AP[4\\PZX54(P^)7CC)7}$", "EICAR-STANDARD-", "ANTIVIRUS-TEST-FILE!$H+H*" };
                body = Encoding.ASCII.GetBytes(string.Concat(parts));
            }
            else
            {
                await s.WriteAsync(Encoding.ASCII.GetBytes("HTTP/1.1 404 Not Found\r\nContent-Length: 0\r\nConnection: close\r\n\r\n"));
                return;
            }
            var head = $"HTTP/1.1 200 OK\r\nContent-Type: {type}\r\nContent-Length: {body.Length}\r\n{extra}Cache-Control: no-store\r\nConnection: close\r\n\r\n";
            await s.WriteAsync(Encoding.ASCII.GetBytes(head));
            if (!line[0].Equals("HEAD", StringComparison.OrdinalIgnoreCase))
                await s.WriteAsync(body);
        }
        catch
        {
        }
    }

    static byte[] Tone()
    {
        const int rate = 22050, samples = rate;
        using var ms = new MemoryStream();
        using var bw = new BinaryWriter(ms);
        bw.Write("RIFF"u8); bw.Write(36 + samples * 2); bw.Write("WAVEfmt "u8); bw.Write(16); bw.Write((short)1); bw.Write((short)1);
        bw.Write(rate); bw.Write(rate * 2); bw.Write((short)2); bw.Write((short)16); bw.Write("data"u8); bw.Write(samples * 2);
        for (var i = 0; i < samples; i++)
            bw.Write((short)(Math.Sin(2 * Math.PI * 440 * i / rate) * 3000));
        return ms.ToArray();
    }

    public void Dispose()
    {
        _cts.Cancel();
        _listener.Stop();
    }
}
