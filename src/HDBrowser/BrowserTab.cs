using System.Runtime.InteropServices;
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;

namespace HDBrowser;

/// <summary>
/// Một tab: một WebView2. Tab nền lâu không dùng thì ngủ (TrySuspend + giảm RAM); khi trình
/// duyệt dùng quá giới hạn RAM, tab cũ nhất được cho "ngủ sâu" (đóng WebView2, giữ địa chỉ,
/// mở lại khi bấm vào).
/// </summary>
public sealed class BrowserTab
{
    readonly MainWindow _owner;
    string? _pendingTopUrl;
    string? _userNavigateUrl;

    public WebView2? WebView { get; private set; }
    public CoreWebView2? Core => WebView?.CoreWebView2;

    public string Title { get; private set; } = "Tab mới";
    public string Url { get; private set; } = "";
    public ImageSource? Favicon { get; private set; }
    public DateTime LastActive { get; set; } = DateTime.Now;
    public bool IsActive { get; set; }
    public bool IsLoading { get; private set; }
    public bool IsSleeping { get; private set; }
    public bool IsDiscarded { get; private set; }
    public bool PlayingAudio { get; private set; }
    public bool IsMuted { get; private set; }
    /// <summary>Âm lượng riêng của tab (0..1), áp cho mọi thẻ video/audio của trang.</summary>
    public double Volume { get; private set; } = Math.Clamp(App.Settings.DefaultVolume, 0, 1);
    /// <summary>Số MB ước tính tiết kiệm được khi tab ngủ.</summary>
    public double SavedMb { get; private set; }
    public int BlockedCount { get; private set; }
    public string StatusText { get; private set; } = "";

    /// <summary>Có gì đổi (tiêu đề, biểu tượng, trạng thái...) để giao diện vẽ lại.</summary>
    public event Action<BrowserTab>? Changed;

    public BrowserTab(MainWindow owner) => _owner = owner;

    public bool IsNewTabPage => Url.StartsWith(App.NewTabUrl, StringComparison.OrdinalIgnoreCase);

    public async Task InitializeAsync(CoreWebView2Environment env, string? url, CoreWebView2NewWindowRequestedEventArgs? opener = null)
    {
        var wv = new WebView2
        {
            DefaultBackgroundColor = App.Settings.DarkTheme ? System.Drawing.Color.FromArgb(255, 31, 34, 43) : System.Drawing.Color.White,
            Visibility = IsActive ? Visibility.Visible : Visibility.Hidden,
        };
        WebView = wv;
        _owner.AttachWebView(this);
        StartupTrace.Mark("tạo WebView2 cho tab");
        await wv.EnsureCoreWebView2Async(env);
        StartupTrace.Mark("WebView2 sẵn sàng");
        var core = wv.CoreWebView2;
        Configure(core);
        StartupTrace.Mark("cấu hình tab xong");
        // Gắn xong toàn bộ mã chạy đầu trang rồi mới điều hướng, tránh tải trang khi mã chưa kịp gắn.
        await InstallScriptsAsync(core);
        StartupTrace.Mark("gắn mã trang xong");
        if (!IsActive)
            SetMemoryLow(true);
        if (opener != null)
        {
            // Trang mở cửa sổ mới (đăng nhập, window.open): giữ liên kết với trang mở nó.
            opener.NewWindow = core;
            opener.Handled = true;
        }
        else
            Navigate(string.IsNullOrWhiteSpace(url) ? "" : url!);
    }

    async Task InstallScriptsAsync(CoreWebView2 core)
    {
        _frames.Clear();
        try { await core.AddScriptToExecuteOnDocumentCreatedAsync(VolumeScript); } catch { }
        await ApplyYouTubeScriptToCoreAsync(core);
        if (App.Settings.AntiFingerprintEnabled)
        {
            try { await core.AddScriptToExecuteOnDocumentCreatedAsync(SecurityShield.AntiFingerprintScript); } catch { }
        }
        try { await core.AddScriptToExecuteOnDocumentCreatedAsync(SecurityShield.MouseGesturesScript); } catch { }
        if (!_owner.IsIncognito)
        {
            try { await core.AddScriptToExecuteOnDocumentCreatedAsync(EmbeddedScripts.Get("pwmgr.js")); } catch { }
            try { await core.AddScriptToExecuteOnDocumentCreatedAsync(EmbeddedScripts.Get("cws.js")); } catch { }
        }
        DownloadService.Attach(core, _owner.IsIncognito);
    }

    readonly List<CoreWebView2Frame> _frames = [];

    /// <summary>Gửi mật khẩu đã lưu cho trang, chỉ khi trang vẫn đúng tên miền vừa hỏi.</summary>
    void SendPasswords(CoreWebView2 core, Uri src)
    {
        if (_owner.IsIncognito || !App.Settings.PasswordManagerEnabled)
            return;
        var loopback = src.IsLoopback;
        if (src.Scheme != "https" && !loopback)
            return; // trang http không mã hoá: không tự điền mật khẩu
        var list = PasswordVault.Find(src.IdnHost).Select(e => new { u = e.Username, p = e.Password }).Take(20).ToList();
        if (list.Count == 0)
            return;
        if (!Uri.TryCreate(core.Source, UriKind.Absolute, out var now) || !now.IdnHost.Equals(src.IdnHost, StringComparison.OrdinalIgnoreCase))
            return;
        core.PostWebMessageAsJson(System.Text.Json.JsonSerializer.Serialize(new { __hdPwFill = list }));
    }

    void Configure(CoreWebView2 core)
    {
        var s = core.Settings;
        s.IsStatusBarEnabled = false;
#if DEBUG || HD_BENCH
        s.IsReputationCheckingRequired = System.Environment.GetEnvironmentVariable("HD_BENCH_NOSMARTSCREEN") != "1"; // SmartScreen
#else
        s.IsReputationCheckingRequired = true; // SmartScreen luôn bật ở bản phát hành
#endif
        s.AreHostObjectsAllowed = false;
        s.AreDefaultContextMenusEnabled = true;
        s.IsZoomControlEnabled = true;
        // Trình duyệt HD tự lưu/điền mật khẩu (xem được, nhập được, đồng bộ được); mật khẩu WebView2 đã lưu trước đây vẫn tự điền.
        s.IsPasswordAutosaveEnabled = !_owner.IsIncognito && !App.Settings.PasswordManagerEnabled;
        s.IsGeneralAutofillEnabled = !_owner.IsIncognito;
        DevToolsLock.Apply(core); // không cho mở F12 / Kiểm tra / xem mã nguồn
        SitePermissions.Attach(core, _owner, _owner.IsIncognito); // hỏi trước khi dùng camera / micro / vị trí
        try { core.Profile.PreferredColorScheme = CoreWebView2PreferredColorScheme.Auto; } catch { }
        core.SetVirtualHostNameToFolderMapping(App.NewTabHost, App.NewTabFolder, CoreWebView2HostResourceAccessKind.DenyCors);
        core.SetVirtualHostNameToFolderMapping(App.OldNewTabHost, App.NewTabFolder, CoreWebView2HostResourceAccessKind.DenyCors);

        core.DocumentTitleChanged += (_, _) => { Title = string.IsNullOrWhiteSpace(core.DocumentTitle) ? Url : core.DocumentTitle; Raise(); };
        core.SourceChanged += (_, _) => { Url = core.Source; Raise(); };
        core.NavigationStarting += (_, e) =>
        {
            if (DevToolsLock.IsBlockedUrl(e.Uri))
            {
                e.Cancel = true;
                return;
            }
            StartupTrace.Mark($"bắt đầu mở {e.Uri} (danh sách chặn sẵn sàng: {WebFilter.IsReady})");
            // (Danh sách chưa nạp xong thì yêu cầu tải trang được giữ lại ở WebResourceRequested cho tới khi nạp xong.
            // Trước đây huỷ rồi mở lại: WebView2 có lúc bỏ lần mở lại, trang trắng ở lần mở app đầu sau khi cài.)
            // Trang đồi trụy / cá cược / lừa đảo: chặn hẳn (kể cả chuyển hướng), hiện trang báo chặn.
            var blockedCat = WebFilter.Check(e.Uri);
            if (blockedCat != WebFilter.Category.None)
            {
                e.Cancel = true;
                ShowBlockedPage(core, e.Uri, blockedCat);
                return;
            }
            // Tìm kiếm Google, Bing, DuckDuckGo luôn ở chế độ an toàn (không hiện ảnh, video đồi trụy).
            var safeSearch = WebFilter.ForceSafeSearch(e.Uri);
            if (safeSearch != null)
            {
                e.Cancel = true;
                _userNavigateUrl = safeSearch;
                try { core.Navigate(safeSearch); } catch { }
                return;
            }
            if (SecurityShield.TryUpgradeToHttps(e.Uri, out var httpsUrl))
            {
                e.Cancel = true;
                core.Navigate(httpsUrl);
                return;
            }
            if (App.Settings.AdBlockEnabled && ShouldBlockNavigation(core, e))
            {
                e.Cancel = true;
                if (!PopupLog.Any(l => l.EndsWith(e.Uri)))
                    CountPopupBlocked("chuyển hướng", e.Uri);
                return;
            }
            _pendingTopUrl = e.Uri;
            _cosmeticUrl = null;
            BlockedCount = 0;
            IsLoading = true;
            Raise();
        };
        core.DOMContentLoaded += async (_, _) =>
        {
            StartupTrace.Mark("dựng xong trang " + core.Source);
            // Đọc chữ của trang một lần (ngay trên máy) để nhận ra trang đồi trụy chưa có trong danh sách.
            _ = ContentScanAsync(core);
            if (App.Settings.AdBlockEnabled)
                await ApplyCosmeticCssAsync(core);
            if (Volume < 0.999)
                await ApplyVolumeAsync();
        };
        core.NavigationCompleted += (_, _) =>
        {
            StartupTrace.Mark("tải xong " + core.Source);
            _pendingTopUrl = null;
            IsLoading = false;
            Raise();
            if (IsMuted && !core.IsMuted)
            {
                try { core.IsMuted = true; } catch { }
            }
            if (Volume < 0.999)
                _ = ApplyVolumeAsync();
            if (App.Settings.AdBlockEnabled)
                _ = ApplyCosmeticCssAsync(core);
        };
        core.HistoryChanged += (_, _) => Raise();
        // Khung con (iframe) của trang bị chặn: không cho tải.
        core.FrameNavigationStarting += (_, e) =>
        {
            if (WebFilter.Check(e.Uri) != WebFilter.Category.None)
                e.Cancel = true;
        };
        core.FrameCreated += (_, e) =>
        {
            var f = e.Frame;
            _frames.Add(f);
            f.Destroyed += (_, _) => _frames.Remove(f);
        };
        core.FaviconChanged += async (_, _) => await LoadFaviconAsync(core);
        core.StatusBarTextChanged += (_, _) => { StatusText = core.StatusBarText; Raise(); };
        core.IsDocumentPlayingAudioChanged += (_, _) => { PlayingAudio = core.IsDocumentPlayingAudio; Raise(); };
        core.IsMutedChanged += (_, _) => { IsMuted = core.IsMuted; Raise(); };
        core.NewWindowRequested += (_, e) =>
        {
            if (DevToolsLock.IsBlockedUrl(e.Uri))
            {
                e.Handled = true;
                return;
            }
            var popupCat = WebFilter.Check(e.Uri);
            if (popupCat != WebFilter.Category.None)
            {
                e.Handled = true; // không mở trang bị chặn; người dùng tự bấm thì mở trang báo chặn
                if (e.IsUserInitiated)
                    _ = _owner.NewTabAsync(WebFilter.BlockPageUrl(e.Uri, popupCat));
                return;
            }
            if (!App.Settings.AdBlockEnabled)
            {
                _owner.OnNewWindowRequested(this, e);
                return;
            }
            // Cửa sổ đăng nhập (Google, Microsoft, Apple...) người dùng vừa bấm mở: mở ngay, không qua
            // bộ lọc quảng cáo (trước đây đôi khi bị chặn nhầm nên đăng nhập lúc được lúc không).
            if (e.IsUserInitiated && LoginSites.IsLoginUrl(e.Uri))
            {
                _owner.OnNewWindowRequested(this, e);
                return;
            }
            if (ShouldBlockPopup(e))
            {
                e.Handled = true; // không mở cửa sổ nào; window.open trả về null
                CountPopupBlocked("cửa sổ bật lên", e.Uri);
                return;
            }
            // Đợi chút để tin báo cú bấm từ trang tới kịp, rồi xét cú bấm đó.
            var deferral = e.GetDeferral();
            _ = _owner.Dispatcher.InvokeAsync(async () =>
            {
                try
                {
                    await Task.Delay(120);
                    if (!ClickAllows(e.Uri))
                    {
                        e.Handled = true;
                        CountPopupBlocked("cửa sổ quảng cáo", e.Uri);
                        return;
                    }
                    _lastPopupAt = DateTime.UtcNow;
                    await _owner.NewTabAsync(e.Uri, true, e);
                }
                catch { }
                finally
                {
                    deferral.Complete();
                }
            });
        };
        core.WebMessageReceived += (_, e) =>
        {
            try
            {
                if (!Uri.TryCreate(e.Source, UriKind.Absolute, out var src) || src.Scheme is not ("http" or "https"))
                    return;
                using var doc = System.Text.Json.JsonDocument.Parse(e.WebMessageAsJson);
                var root = doc.RootElement;
                if (root.ValueKind != System.Text.Json.JsonValueKind.Object)
                    return;
                if (root.TryGetProperty("__hdPwReq", out System.Text.Json.JsonElement _))
                {
                    SendPasswords(core, src);
                    return;
                }
                if (root.TryGetProperty("__hdPwSave", out System.Text.Json.JsonElement _))
                {
                    var user = root.TryGetProperty("u", out var pu) && pu.ValueKind == System.Text.Json.JsonValueKind.String ? pu.GetString() ?? "" : "";
                    var pass = root.TryGetProperty("p", out var pp) && pp.ValueKind == System.Text.Json.JsonValueKind.String ? pp.GetString() ?? "" : "";
                    if (pass.Length > 0 && pass.Length <= 500 && user.Length <= 200)
                        _owner.OfferSavePassword(this, src.IdnHost.ToLowerInvariant(), user, pass, src.Scheme == "https" || src.IsLoopback);
                    return;
                }
                if (root.TryGetProperty("__hdPwUsed", out System.Text.Json.JsonElement _))
                {
                    var user = root.TryGetProperty("u", out var pu) && pu.ValueKind == System.Text.Json.JsonValueKind.String ? pu.GetString() ?? "" : "";
                    PasswordVault.MarkUsed(src.IdnHost, user);
                    return;
                }
                if (root.TryGetProperty("__hdCwsInstall", out var cws) && cws.ValueKind == System.Text.Json.JsonValueKind.String)
                {
                    if (src.Host.Equals("chromewebstore.google.com", StringComparison.OrdinalIgnoreCase) && src.Scheme == "https")
                        _owner.InstallFromWebStore(cws.GetString() ?? "");
                    return;
                }
                if (root.TryGetProperty("__hdVolume", out var hdVol) && hdVol.ValueKind == System.Text.Json.JsonValueKind.Number)
                {
                    if (hdVol.TryGetDouble(out var pageVol))
                        OnPageVolumeChanged(pageVol);
                    return;
                }
                if (root.TryGetProperty("__hdClick", out System.Text.Json.JsonElement _))
                {
                    var inter = root.TryGetProperty("inter", out var it) && it.ValueKind == System.Text.Json.JsonValueKind.True;
                    var rawHref = inter && root.TryGetProperty("href", out var hr) && hr.ValueKind == System.Text.Json.JsonValueKind.String
                        ? hr.GetString() ?? ""
                        : "";
                    if (rawHref.Length > 2048 || (rawHref.Length > 0 && (!Uri.TryCreate(rawHref, UriKind.Absolute, out var hu) || hu.Scheme is not ("http" or "https"))))
                        rawHref = "";
                    _lastClickAt = DateTime.UtcNow;
                    _lastClickInter = inter;
                    _lastClickHref = rawHref;
                    return;
                }
                if (root.TryGetProperty("__hdPopupBlocked", out System.Text.Json.JsonElement _))
                {
                    var rawUrl = root.TryGetProperty("url", out var u) && u.ValueKind == System.Text.Json.JsonValueKind.String
                        ? u.GetString() ?? ""
                        : "";
                    var rawKind = root.TryGetProperty("kind", out var k) && k.ValueKind == System.Text.Json.JsonValueKind.String
                        ? k.GetString() ?? ""
                        : "";
                    var label = rawKind switch
                    {
                        "floating-ad" => "quảng cáo nổi",
                        "overlay-ad" => "lớp phủ quảng cáo",
                        _ => "cửa sổ quảng cáo",
                    };
                    CountPopupBlocked(label, SanitizeLogText(rawUrl, 300));
                }
            }
            catch { }
        };
        core.ContainsFullScreenElementChanged += (_, _) => _owner.SetFullScreen(core.ContainsFullScreenElement);
        // Trang tự đóng (window.close), ví dụ cửa sổ đăng nhập Google xong việc: đóng tab SAU khi sự kiện kết thúc
        // (huỷ WebView2 ngay trong sự kiện của chính nó có thể làm sập app), và không tắt cả trình duyệt khi đó là tab cuối.
        core.WindowCloseRequested += (_, _) => _owner.Dispatcher.BeginInvoke(() => _owner.CloseTabFromPage(this));
        core.ProcessFailed += (_, e) => OnProcessFailed(core, e);

        // Chặn quảng cáo theo tên miền.
#if DEBUG || HD_BENCH
        if (System.Environment.GetEnvironmentVariable("HD_BENCH_NOFILTER") == "1")
        {
            DownloadService.Attach(core, _owner.IsIncognito);
            return; // chỉ để đo: tắt hết bộ lọc và mã tiêm vào trang
        }
#endif
        core.AddWebResourceRequestedFilter("*", CoreWebView2WebResourceContext.All, CoreWebView2WebResourceRequestSourceKinds.All);
        core.WebResourceRequested += (_, e) =>
        {
            // Danh sách chặn chưa nạp xong (vài giây đầu sau khi cài / nâng cấp): giữ yêu cầu tải trang lại,
            // nạp xong mới quyết định chặn hay cho tải. Không cho lọt, cũng không bỏ trang của khách.
            if (!WebFilter.IsReady && e.ResourceContext == CoreWebView2WebResourceContext.Document && NeedsFilterWait(e.Request.Uri))
            {
                _ = HoldUntilFilterReadyAsync(core, e);
                return;
            }
            FilterRequest(core, e);
        };
        
        // Âm lượng riêng từng tab: áp cho mọi thẻ video/audio, kể cả thẻ tạo sau;
        // đổi âm lượng trên trang (vd. nút âm lượng YouTube) cũng được đồng bộ ngược về tab.
        if (IsMuted)
        {
            try { core.IsMuted = true; } catch { }
        }
    }

    async Task HoldUntilFilterReadyAsync(CoreWebView2 core, CoreWebView2WebResourceRequestedEventArgs e)
    {
        var deferral = e.GetDeferral();
        try
        {
            FilterWaits++;
            StatusText = "Đang nạp danh sách chặn trang xấu…";
            Raise();
            await Task.WhenAny(WebFilter.Ready, Task.Delay(20000));
            var uri = e.Request.Uri;
            var cat = WebFilter.Check(uri);
            var top = IsTopDocument(uri);
            WebFilter.DebugLog?.Invoke($"nạp xong, quyết định {uri}: {cat}, trang chính {top} (đang mở {_pendingTopUrl})");
            if (cat != WebFilter.Category.None)
            {
                RespondBlocked(core, e, uri, cat, top);
                return;
            }
            FilterRequest(core, e);
        }
        catch { }
        finally
        {
            deferral.Complete();
            if (StatusText == "Đang nạp danh sách chặn trang xấu…")
                StatusText = "";
            Raise();
        }
    }

    bool IsTopDocument(string uri) =>
        _pendingTopUrl == null || uri == _pendingTopUrl ||
        (Uri.TryCreate(uri, UriKind.Absolute, out var a) && Uri.TryCreate(_pendingTopUrl, UriKind.Absolute, out var b) &&
         a.IdnHost.Equals(b.IdnHost, StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// Trả lời yêu cầu tải một trang xấu. Trang chính: trả về ngay một trang tạm tự chuyển sang trang báo chặn
    /// (không mở thêm điều hướng thứ hai lúc điều hướng cũ chưa xong: WebView2 có lúc để điều hướng cũ thắng).
    /// Khung con: trả lỗi, không tải gì.
    /// </summary>
    void RespondBlocked(CoreWebView2 core, CoreWebView2WebResourceRequestedEventArgs e, string uri, WebFilter.Category cat, bool top)
    {
        if (!top)
        {
            e.Response = core.Environment.CreateWebResourceResponse(null, 403, "Blocked", "");
            return;
        }
        var page = WebFilter.BlockPageUrl(uri, cat);
        _userNavigateUrl = page;
        var js = System.Text.Json.JsonSerializer.Serialize(page);
        var html = $"<!DOCTYPE html><html><head><meta charset=\"utf-8\"><meta http-equiv=\"refresh\" content=\"0;url={System.Net.WebUtility.HtmlEncode(page)}\"><title>Trang này đã bị chặn</title></head><body style=\"font-family:Segoe UI,sans-serif;text-align:center;padding-top:20vh\"><h1>Trang này đã bị chặn</h1><script>location.replace({js});</script></body></html>";
        e.Response = core.Environment.CreateWebResourceResponse(new MemoryStream(System.Text.Encoding.UTF8.GetBytes(html)), 200, "OK",
            "Content-Type: text/html; charset=utf-8\r\nCache-Control: no-store");
        WebFilter.DebugLog?.Invoke($"chặn {uri} → {page}");
        StatusText = "Đã chặn trang " + (Uri.TryCreate(uri, UriKind.Absolute, out var bu) ? bu.IdnHost : "");
        Raise();
    }

    void FilterRequest(CoreWebView2 core, CoreWebView2WebResourceRequestedEventArgs e)
    {
        {
            var uri = e.Request.Uri;
            var isDoc = e.ResourceContext == CoreWebView2WebResourceContext.Document;
            // Trang bị chặn nạp trong khung con hoặc qua đường khác (kể cả lúc danh sách vừa nạp xong giữa chừng điều hướng):
            // không tải nội dung; trang chính thì chuyển sang trang báo chặn.
            if (isDoc && WebFilter.Check(uri) is var docCat && docCat != WebFilter.Category.None)
            {
                RespondBlocked(core, e, uri, docCat, uri == _pendingTopUrl);
                return;
            }
            if (!App.Settings.AdBlockEnabled)
                return;
            // Trang đăng nhập và trang kiểm tra "bạn có phải người thật" không bao giờ bị chặn; khi đang ở trang
            // đăng nhập (Claude, Google...) thì không lọc gì cả, để mọi thứ trang đăng nhập cần đều tải được.
            if (LoginSites.IsLoginUrl(uri) || LoginSites.IsLoginPage(_pendingTopUrl ?? core.Source))
                return;
            // Tab-under: yêu cầu trang mới ngay sau khi vừa bật tab mới (chặn cả ở mức mạng).
            if (isDoc && uri != _userNavigateUrl && !WebFilter.IsBlockPage(uri) &&
                (DateTime.UtcNow - _lastPopupAt).TotalSeconds < 2 &&
                Uri.TryCreate(uri, UriKind.Absolute, out var nu) && Uri.TryCreate(core.Source, UriKind.Absolute, out var cu) &&
                !AdBlocker.SameSite(nu.IdnHost, cu.IdnHost))
            {
                e.Response = core.Environment.CreateWebResourceResponse(null, 204, "Blocked", "");
                if (!PopupLog.Any(l => l.EndsWith(uri)))
                    CountPopupBlocked("chuyển hướng", uri);
                return;
            }
            if (isDoc && uri == _pendingTopUrl)
                return; // trang người dùng tự mở
            var page = _pendingTopUrl ?? core.Source;
            if (YouTubeAdBlock.ShouldBlock(uri) || AdBlocker.Shared.ShouldBlock(uri, page, isDoc))
            {
                Uri.TryCreate(uri, UriKind.Absolute, out var bu);
                if (bu != null && Surrogates.IsConsentTool(bu.IdnHost))
                    return; // công cụ hỏi đồng ý cookie: trang cần nó mới chạy được
                var stub = bu != null && !isDoc ? Surrogates.For(bu) : null;
                e.Response = stub != null
                    ? core.Environment.CreateWebResourceResponse(new MemoryStream(System.Text.Encoding.UTF8.GetBytes(stub)), 200, "OK",
                        "Content-Type: application/javascript; charset=utf-8\r\nCache-Control: no-store")
                    : core.Environment.CreateWebResourceResponse(null, 403, "Blocked", "");
                BlockedCount++;
                if (BlockedLog != null)
                {
                    BlockedLog.Enqueue(SanitizeLogText(uri, 200));
                    while (BlockedLog.Count > 40) BlockedLog.TryDequeue(out _);
                }
                _owner.OnBlockedChanged(this);
            }
        }
    }

    /// <summary>
    /// Mở trang báo chặn sau khi điều hướng vừa huỷ kết thúc, rồi kiểm tra lại: gọi Navigate ngay trong lúc điều hướng
    /// trước chưa xong thì WebView2 có lúc bỏ qua, tab đứng yên ở trang cũ.
    /// </summary>
    async Task NavigateToBlockPageAsync(CoreWebView2 core, string page)
    {
        await Task.Yield();
        var basePage = page.Split('#')[0];
        for (var i = 0; i < 3; i++)
        {
            if (Core != core || _userNavigateUrl != page)
            {
                WebFilter.DebugLog?.Invoke($"thôi mở trang báo chặn: người dùng đã mở {_userNavigateUrl}");
                return; // người dùng đã đi trang khác
            }
            try { core.Navigate(page); } catch (Exception ex) { WebFilter.DebugLog?.Invoke("không mở được trang báo chặn: " + ex.Message); return; }
            await Task.Delay(1500);
            if ((core.Source ?? "").StartsWith(basePage, StringComparison.OrdinalIgnoreCase) && Url.StartsWith(basePage, StringComparison.OrdinalIgnoreCase))
                return;
            WebFilter.DebugLog?.Invoke($"trang báo chặn chưa hiện (Source {core.Source}, tab {Url}), mở lại");
        }
    }

    void ShowBlockedPage(CoreWebView2 core, string blockedUrl, WebFilter.Category cat)
    {
        var page = WebFilter.BlockPageUrl(blockedUrl, cat);
        WebFilter.DebugLog?.Invoke($"chặn {blockedUrl} → {page}");
        _userNavigateUrl = page;
        _ = NavigateToBlockPageAsync(core, page);
        StatusText = "Đã chặn trang " + (Uri.TryCreate(blockedUrl, UriKind.Absolute, out var u) ? u.IdnHost : "");
        Raise();
    }

    static bool NeedsFilterWait(string url) =>
        Uri.TryCreate(url, UriKind.Absolute, out var u) && u.Scheme is "http" or "https" &&
        !u.IdnHost.Equals(App.NewTabHost, StringComparison.OrdinalIgnoreCase) && !u.IdnHost.Equals(App.OldNewTabHost, StringComparison.OrdinalIgnoreCase);

    /// <summary>Số lần phải chờ danh sách chặn nạp xong mới mở trang (tự kiểm tra đọc).</summary>
    public int FilterWaits { get; private set; }

    string? _lastScanned;

    /// <summary>Kết quả đọc nội dung trang lần gần nhất (tự kiểm tra đọc).</summary>
    public ContentFilter.Verdict? LastContentVerdict { get; private set; }

    async Task ContentScanAsync(CoreWebView2 core)
    {
        try
        {
            var url = core.Source;
            if (url == _lastScanned || !ContentFilter.ShouldScan(url))
                return;
            _lastScanned = url;
            var json = await core.ExecuteScriptAsync(ContentFilter.ExtractScript);
            if (Core != core || core.Source != url)
                return;
            var v = ContentFilter.Judge(url, json);
            LastContentVerdict = v;
            if (!v.Block)
                return;
            if (Uri.TryCreate(url, UriKind.Absolute, out var u))
                WebFilter.Learn(u.IdnHost);
            ShowBlockedPage(core, url, WebFilter.Category.Adult);
        }
        catch
        {
        }
    }

    DateTime _lastCrashReload = DateTime.MinValue;

    /// <summary>
    /// Trang bị sập (hết bộ nhớ, lỗi trình hiển thị): tự tải lại một lần thay vì để trang trắng
    /// (khách thấy như "bị văng" khỏi Claude). Sập liên tục trong 1 phút thì chỉ báo, không tải lại vòng lặp.
    /// </summary>
    void OnProcessFailed(CoreWebView2 core, CoreWebView2ProcessFailedEventArgs e)
    {
        if (e.ProcessFailedKind != CoreWebView2ProcessFailedKind.RenderProcessUnresponsive)
            CrashLog.Write("WebView2", null, $"tiến trình dừng: {e.ProcessFailedKind}, lý do {e.Reason}, mã thoát {e.ExitCode}");
        if (e.ProcessFailedKind == CoreWebView2ProcessFailedKind.BrowserProcessExited)
        {
            // Cả WebView2 dừng: mọi tab trắng. Mở lại tab này (WebView2 tạo lại), không để khách thấy như app sập.
            _ = _owner.Dispatcher.InvokeAsync(async () =>
            {
                await Task.Delay(500);
                try { await RecreateAfterBrowserExitAsync(); } catch (Exception ex) { CrashLog.Write("mở lại tab", ex); }
            });
            return;
        }
        if (e.ProcessFailedKind == CoreWebView2ProcessFailedKind.RenderProcessUnresponsive)
        {
            StatusText = "Trang đang không phản hồi; chờ chút hoặc bấm Tải lại.";
            Raise();
            return;
        }
        if (e.ProcessFailedKind != CoreWebView2ProcessFailedKind.RenderProcessExited)
            return;
        if (WebView == null || Core != core || IsDiscarded)
            return;
        if ((DateTime.UtcNow - _lastCrashReload).TotalSeconds > 60)
        {
            _lastCrashReload = DateTime.UtcNow;
            CrashReloads++;
            StatusText = "Trang vừa bị dừng đột ngột, đã tự tải lại.";
            Raise();
            _ = _owner.Dispatcher.InvokeAsync(() => { try { core.Reload(); } catch { } });
        }
        else
        {
            StatusText = "Trang bị dừng nhiều lần; bấm Tải lại.";
            Raise();
        }
    }

    /// <summary>Số lần tự tải lại sau khi trang bị sập (tự kiểm tra đọc).</summary>
    public int CrashReloads { get; private set; }

    DateTime _lastPopupAt = DateTime.MinValue;

    /// <summary>Số cửa sổ quảng cáo / chuyển hướng quảng cáo đã chặn trên trang hiện tại.</summary>
    public int PopupsBlocked { get; private set; }

    /// <summary>Danh sách gần đây (để tự kiểm tra và hiện trong menu khiên).</summary>
    public List<string> PopupLog { get; } = [];

    /// <summary>Chỉ dùng khi tự kiểm (bật bằng cách gán): 40 địa chỉ bị chặn quảng cáo gần nhất.</summary>
    public System.Collections.Concurrent.ConcurrentQueue<string>? BlockedLog { get; set; }

    DateTime _lastClickAt = DateTime.MinValue;
    bool _lastClickInter;
    string _lastClickHref = "";

    /// <summary>
    /// Cú bấm thật gần nhất có cho phép mở <paramref name="uri"/> không: bấm vào nền trang / lớp
    /// phủ thì không; bấm vào link thật thì chỉ được mở đúng trang của link đó.
    /// </summary>
    bool ClickAllows(string uri)
    {
        if ((DateTime.UtcNow - _lastClickAt).TotalSeconds > 2)
            return true; // không có tin cú bấm (bàn phím, menu chuột phải...): đã có IsUserInitiated
        if (!_lastClickInter)
            return false;
        if (_lastClickHref == "")
            return true;
        if (!Uri.TryCreate(uri, UriKind.Absolute, out var u) || !Uri.TryCreate(_lastClickHref, UriKind.Absolute, out var h))
            return true;
        if (u.Scheme is not ("http" or "https"))
            return false; // không cho popup mở file:, edge:, javascript:, data: hoặc giao thức hệ điều hành khác
        if (u.IdnHost == h.IdnHost || AdBlocker.SameSite(u.IdnHost, h.IdnHost))
            return true;
        // Link trong trang trỏ về chính trang (vd. link "chia sẻ" mở cửa sổ khác) vẫn cho.
        return Uri.TryCreate(Core?.Source, UriKind.Absolute, out var cur) && AdBlocker.SameSite(cur.IdnHost, h.IdnHost) && AdBlocker.SameSite(cur.IdnHost, u.IdnHost);
    }

    bool ShouldBlockPopup(CoreWebView2NewWindowRequestedEventArgs e)
    {
        if (!e.IsUserInitiated)
            return true; // không do người dùng bấm thật
        return AdBlocker.Shared.IsAdUrl(e.Uri);
    }

    bool ShouldBlockNavigation(CoreWebView2 core, CoreWebView2NavigationStartingEventArgs e)
    {
        if (e.Uri == _userNavigateUrl || e.NavigationKind != CoreWebView2NavigationKind.NewDocument)
            return false; // người dùng tự gõ, lùi/tới, tải lại
        if (LoginSites.IsLoginUrl(e.Uri) || WebFilter.IsBlockPage(e.Uri))
            return false; // chuyển sang trang đăng nhập (Google, Claude...) hoặc trang báo chặn
        var current = core.Source;
        if (!Uri.TryCreate(e.Uri, UriKind.Absolute, out var target) || (target.Scheme != "http" && target.Scheme != "https"))
            return false;
        var crossSite = !Uri.TryCreate(current, UriKind.Absolute, out var cur) || !AdBlocker.SameSite(cur.IdnHost, target.IdnHost);
        // Chuyển hướng (do script hoặc máy chủ) tới tên miền quảng cáo đã biết.
        // WebView2 có thể báo IsUserInitiated=true cho cả location.href sau một cú bấm gần đó, nên chặn theo tên miền.
        if (crossSite && AdBlocker.Shared.IsAdUrl(e.Uri))
            return true;
        // Tab-under: vừa bật tab mới xong thì trang cũ tự nhảy sang trang khác.
        if (crossSite && !e.IsRedirected && (DateTime.UtcNow - _lastPopupAt).TotalSeconds < 2 && !e.Uri.StartsWith("about:"))
            return true;
        return false;
    }

    static string SanitizeLogText(string value, int maxLen)
    {
        if (string.IsNullOrEmpty(value))
            return "";
        var chars = value.Where(c => !char.IsControl(c)).Take(maxLen).ToArray();
        return new string(chars);
    }

    void CountPopupBlocked(string kind, string url)
    {
        PopupsBlocked++;
        BlockedCount++;
        PopupLog.Add($"{kind}: {SanitizeLogText(url, 300)}");
        if (PopupLog.Count > 50)
            PopupLog.RemoveAt(0);
        StatusText = $"Đã chặn {kind} quảng cáo ({PopupsBlocked})";
        Raise();
        _owner.OnBlockedChanged(this);
    }

    string? _ytScriptId;
    string? _popupScriptId;

    string? _cosmeticUrl;

    async Task ApplyCosmeticCssAsync(CoreWebView2 core)
    {
        if (!App.Settings.AdBlockEnabled)
            return;
        try
        {
            var src = core.Source;
            if (!Uri.TryCreate(src, UriKind.Absolute, out var u) || u.Scheme is not ("http" or "https") || LoginSites.IsLoginPage(src))
                return;
            // Mỗi lần tải trang chỉ chèn một lần (trước đây chèn hai lần: lúc dựng trang và lúc tải xong).
            if (_cosmeticUrl == src)
                return;
            _cosmeticUrl = src;
            var css = AdBlocker.Shared.GetCosmeticCss(src);
            if (string.IsNullOrEmpty(css))
                return;
            var cssLiteral = System.Text.Json.JsonSerializer.Serialize(css);
            await core.ExecuteScriptAsync($"(()=>{{let s=document.getElementById('hd-cosmetic');if(!s){{s=document.createElement('style');s.id='hd-cosmetic';(document.head||document.documentElement).appendChild(s);}}s.textContent={cssLiteral};}})()");
        }
        catch { }
    }

    /// <summary>Nạp lại mã chặn quảng cáo YouTube theo cài đặt hiện tại (áp dụng từ lần tải trang sau).</summary>
    public Task ApplyYouTubeScriptAsync()
    {
        var core = Core;
        return core == null ? Task.CompletedTask : ApplyYouTubeScriptToCoreAsync(core);
    }

    async Task ApplyYouTubeScriptToCoreAsync(CoreWebView2 core)
    {
        try
        {
            if (_ytScriptId != null)
                core.RemoveScriptToExecuteOnDocumentCreated(_ytScriptId);
            if (_popupScriptId != null)
                core.RemoveScriptToExecuteOnDocumentCreated(_popupScriptId);
            _ytScriptId = await core.AddScriptToExecuteOnDocumentCreatedAsync(YouTubeAdBlock.Script(App.Settings.AdBlockEnabled));
            _popupScriptId = await core.AddScriptToExecuteOnDocumentCreatedAsync(PopupBlock.Script(App.Settings.AdBlockEnabled));
        }
        catch { }
    }

    /// <summary>Áp lại mã YouTube cho mọi tab của mọi cửa sổ khi bật/tắt chặn quảng cáo.</summary>
    public static void AdBlockSettingChanged()
    {
        foreach (System.Windows.Window w in System.Windows.Application.Current.Windows)
            if (w is MainWindow m)
                foreach (var t in m.Tabs)
                    _ = t.ApplyYouTubeScriptAsync();
    }

    const string VolumeScript = """
        (() => {
          if (window.__hdVolInit) return; window.__hdVolInit = 1;
          // null = chưa đặt: để trang tự dùng âm lượng riêng của nó (vd. YouTube nhớ mức nhỏ).
          window.__hdVol = null;
          let ignoreUntil = 0;
          const post = v => { try { window.chrome?.webview?.postMessage(JSON.stringify({ __hdVolume: v })); } catch (e) {} };
          const apply = m => {
            if (!(m instanceof HTMLMediaElement) || typeof window.__hdVol !== 'number') return;
            try {
              if (Math.abs(m.volume - window.__hdVol) > 0.005) {
                ignoreUntil = Date.now() + 300;
                m.volume = window.__hdVol;
              }
            } catch (e) {}
          };
          const hook = m => {
            if (!(m instanceof HTMLMediaElement) || m.__hdHooked) return;
            m.__hdHooked = 1;
            apply(m);
            m.addEventListener('play', () => {
              ignoreUntil = Date.now() + 1200;
              if (typeof window.__hdVol === 'number') apply(m);
              else setTimeout(() => {
                if (typeof window.__hdVol !== 'number' && !m.paused) post(Math.max(0, Math.min(1, m.volume)));
              }, 1400);
            });
            m.addEventListener('loadedmetadata', () => apply(m));
          };
          for (const ev of ['play', 'loadedmetadata'])
            document.addEventListener(ev, e => { if (e.target instanceof HTMLMediaElement) { hook(e.target); apply(e.target); } }, true);
          // Người dùng kéo âm lượng trên trang (YouTube, trình phát khác): đồng bộ về tab.
          document.addEventListener('volumechange', e => {
            const m = e.target;
            if (!(m instanceof HTMLMediaElement)) return;
            if (Date.now() < ignoreUntil || m.paused) return;
            const v = Math.max(0, Math.min(1, m.volume));
            if (typeof window.__hdVol === 'number' && Math.abs(v - window.__hdVol) < 0.005) return;
            window.__hdVol = v;
            post(v);
          }, true);
          const scan = () => { if (document.body) document.querySelectorAll('video,audio').forEach(hook); };
          window.addEventListener('DOMContentLoaded', scan);
          window.__hdSetVol = v => {
            window.__hdVol = v;
            ignoreUntil = Date.now() + 300;
            document.querySelectorAll('video,audio').forEach(m => { hook(m); apply(m); });
            return v;
          };
        })();
        """;

    void OnPageVolumeChanged(double v)
    {
        v = Math.Clamp(double.IsFinite(v) ? v : 1, 0, 1);
        if (Math.Abs(v - Volume) < 0.005)
            return;
        Volume = v;
        if (!_owner.IsIncognito)
        {
            App.Settings.DefaultVolume = v;
            App.Settings.Save();
        }
        Raise();
    }

    async Task LoadFaviconAsync(CoreWebView2 core)
    {
        try
        {
            if (string.IsNullOrEmpty(core.FaviconUri))
            {
                Favicon = null;
                Raise();
                return;
            }
            using var stream = await core.GetFaviconAsync(CoreWebView2FaviconImageFormat.Png);
            const int maxFaviconBytes = 2 * 1024 * 1024;
            if (stream == null || stream.Length == 0 || stream.Length > maxFaviconBytes)
                return;
            var ms = new MemoryStream();
            var buffer = new byte[8192];
            int read, total = 0;
            while ((read = await stream.ReadAsync(buffer)) > 0)
            {
                total += read;
                if (total > maxFaviconBytes)
                    return;
                ms.Write(buffer, 0, read);
            }
            ms.Position = 0;
            var bmp = new BitmapImage();
            bmp.BeginInit();
            bmp.CacheOption = BitmapCacheOption.OnLoad;
            bmp.StreamSource = ms;
            bmp.DecodePixelWidth = 32;
            bmp.EndInit();
            bmp.Freeze();
            Favicon = bmp;
            Raise();
        }
        catch
        {
        }
    }

    void Raise() => Changed?.Invoke(this);

    /// <summary>Mở địa chỉ hoặc tìm trên Google.</summary>
    public void Navigate(string input)
    {
        var url = NormalizeInput(input);
        if (url == App.NewTabUrl)
            url = App.NewTabUrl + (App.Settings.DarkTheme ? "?theme=dark" : "?theme=light") + (_owner.IsIncognito ? "&incognito=1" : "");
        if (IsDiscarded)
        {
            Url = url;
            return;
        }
        try
        {
            _userNavigateUrl = url;
            Core?.Navigate(url);
        }
        catch (ArgumentException)
        {
            _userNavigateUrl = "https://www.google.com/search?q=" + Uri.EscapeDataString(input);
            Core?.Navigate(_userNavigateUrl);
        }
    }

    public static string NormalizeInput(string input)
    {
        var t = input.Trim();
        if (t.Length == 0)
            return App.NewTabUrl;
        if (t.StartsWith("http://", StringComparison.OrdinalIgnoreCase) || t.StartsWith("https://", StringComparison.OrdinalIgnoreCase) ||
            t.StartsWith("file:", StringComparison.OrdinalIgnoreCase) || t.StartsWith("about:", StringComparison.OrdinalIgnoreCase) ||
            t.StartsWith("edge:", StringComparison.OrdinalIgnoreCase) || t.StartsWith("view-source:", StringComparison.OrdinalIgnoreCase))
            return t;
        var looksLikeHost = !t.Contains(' ') &&
            (t.StartsWith("localhost", StringComparison.OrdinalIgnoreCase) ||
             (t.Contains('.') && !t.EndsWith('.') && Uri.CheckHostName(t.Split('/', '?', '#')[0].Split(':')[0]) != UriHostNameType.Unknown));
        if (looksLikeHost)
            return (t.StartsWith("localhost", StringComparison.OrdinalIgnoreCase) || t.StartsWith("127.") ? "http://" : "https://") + t;
        return "https://www.google.com/search?q=" + Uri.EscapeDataString(t);
    }

    public void SetMuted(bool muted)
    {
        IsMuted = muted;
        if (Core != null)
            Core.IsMuted = muted;
        Raise();
    }

    public async Task SetVolumeAsync(double v)
    {
        Volume = Math.Clamp(v, 0, 1);
        if (!_owner.IsIncognito)
        {
            App.Settings.DefaultVolume = Volume;
            App.Settings.Save();
        }
        await ApplyVolumeAsync();
        Raise();
    }

    public async Task<string> ApplyVolumeAsync()
    {
        if (Core == null)
            return "";
        try
        {
            return await Core.ExecuteScriptAsync(
                $"window.__hdSetVol ? window.__hdSetVol({Volume.ToString(System.Globalization.CultureInfo.InvariantCulture)}) : null");
        }
        catch
        {
            return "";
        }
    }

    /// <summary>Cho tab nền ngủ: giảm RAM và dừng chạy mã trang. Không ngủ khi đang phát âm thanh.</summary>
    public async Task<bool> SleepAsync(bool force = false)
    {
        var core = Core;
        if (core == null || IsActive || IsSleeping || IsDiscarded || (PlayingAudio && !force))
            return false;
        var before = _owner.Memory.TotalMb();
        try
        {
            core.MemoryUsageTargetLevel = CoreWebView2MemoryUsageTargetLevel.Low;
            var ok = await core.TrySuspendAsync();
            if (!ok)
                return false;
        }
        catch
        {
            return false;
        }
        IsSleeping = true;
        Raise();
        await Task.Delay(2500);
        if (IsSleeping)
        {
            SavedMb = Math.Max(0, before - _owner.Memory.TotalMb());
            Raise();
        }
        return true;
    }

    /// <summary>Ngủ sâu: đóng hẳn WebView2 của tab, giữ địa chỉ và tiêu đề; mở lại khi bấm vào.</summary>
    public async Task<bool> DiscardAsync()
    {
        if (IsActive || IsDiscarded || WebView == null)
            return false;
        var before = _owner.Memory.TotalMb();
        var wv = WebView;
        _owner.DetachWebView(this);
        WebView = null;
        wv.Dispose();
        IsDiscarded = true;
        IsSleeping = true;
        Raise();
        await Task.Delay(2500);
        SavedMb = Math.Max(SavedMb, before - _owner.Memory.TotalMb());
        Raise();
        return true;
    }

    /// <summary>Tab nền: báo WebView2 dùng chế độ tiết kiệm RAM; tab đang xem thì trả lại bình thường.</summary>
    public void SetMemoryLow(bool low)
    {
        if (Core == null || IsDiscarded)
            return;
        try
        {
            Core.MemoryUsageTargetLevel = low ? CoreWebView2MemoryUsageTargetLevel.Low : CoreWebView2MemoryUsageTargetLevel.Normal;
        }
        catch
        {
        }
    }

    /// <summary>WebView2 dừng hẳn: bỏ khung cũ; tab đang xem thì mở lại ngay, tab nền mở lại khi bấm vào.</summary>
    async Task RecreateAfterBrowserExitAsync()
    {
        if (IsDiscarded || WebView == null)
            return;
        var wv = WebView;
        _owner.DetachWebView(this);
        WebView = null;
        try { wv.Dispose(); } catch { }
        IsDiscarded = true;
        IsSleeping = true;
        Raise();
        if (IsActive)
            await WakeAsync(await _owner.Environment);
    }

    /// <summary>Tab được chọn lại: đánh thức (hoặc mở lại nếu đã ngủ sâu).</summary>
    public async Task WakeAsync(CoreWebView2Environment env)
    {
        LastActive = DateTime.Now;
        if (IsDiscarded)
        {
            IsDiscarded = false;
            IsSleeping = false;
            SavedMb = 0;
            Raise();
            await InitializeAsync(env, Url);
            return;
        }
        if (IsSleeping && Core != null)
        {
            try
            {
                Core.Resume();
                Core.MemoryUsageTargetLevel = CoreWebView2MemoryUsageTargetLevel.Normal;
            }
            catch
            {
            }
            IsSleeping = false;
            SavedMb = 0;
            Raise();
        }
    }

    public void Close()
    {
        if (WebView != null)
        {
            _owner.DetachWebView(this);
            WebView.Dispose();
            WebView = null;
        }
    }
}

/// <summary>Đo RAM của mọi tiến trình WebView2 (trình duyệt, trang, GPU...) của một môi trường.</summary>
public sealed class MemoryMonitor
{
    CoreWebView2Environment? _env;

    public void Attach(CoreWebView2Environment env) => _env = env;

    public double TotalMb()
    {
        if (_env == null)
            return 0;
        long total = 0;
        try
        {
            // Đọc thẳng bộ nhớ từng tiến trình (nhanh), thay vì Process.GetProcessById vốn quét
            // toàn bộ tiến trình của máy mỗi lần và làm khựng luồng giao diện.
            foreach (var info in _env.GetProcessInfos())
            {
                var h = OpenProcess(0x1000 /* PROCESS_QUERY_LIMITED_INFORMATION */, false, info.ProcessId);
                if (h == IntPtr.Zero)
                    continue;
                try
                {
                    var c = new PROCESS_MEMORY_COUNTERS { cb = (uint)Marshal.SizeOf<PROCESS_MEMORY_COUNTERS>() };
                    if (K32GetProcessMemoryInfo(h, ref c, c.cb))
                        total += (long)c.WorkingSetSize;
                }
                finally
                {
                    CloseHandle(h);
                }
            }
        }
        catch
        {
        }
        return total / 1048576.0;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct PROCESS_MEMORY_COUNTERS
    {
        public uint cb, PageFaultCount;
        public UIntPtr PeakWorkingSetSize, WorkingSetSize, QuotaPeakPagedPoolUsage, QuotaPagedPoolUsage,
            QuotaPeakNonPagedPoolUsage, QuotaNonPagedPoolUsage, PagefileUsage, PeakPagefileUsage;
    }

    [DllImport("kernel32.dll", SetLastError = true)] static extern IntPtr OpenProcess(uint access, bool inherit, int pid);
    [DllImport("kernel32.dll")] static extern bool CloseHandle(IntPtr h);
    [DllImport("kernel32.dll")] static extern bool K32GetProcessMemoryInfo(IntPtr h, ref PROCESS_MEMORY_COUNTERS c, uint cb);
}

/// <summary>Trả bộ nhớ làm việc thừa của tiến trình chính về hệ thống khi cửa sổ thu nhỏ / không dùng.</summary>
public static class WorkingSetTrim
{
    /// <summary>
    /// Chỉ dọn rác .NET, không chặn giao diện. Trước đây còn ép Windows đẩy toàn bộ bộ nhớ của app ra đĩa
    /// (SetProcessWorkingSetSize): quay lại cửa sổ thì phải nạp lại từ đĩa, cửa sổ đơ vài giây.
    /// </summary>
    public static void Trim()
    {
        try
        {
            GC.Collect(2, GCCollectionMode.Optimized, blocking: false, compacting: false);
        }
        catch
        {
        }
    }
}
