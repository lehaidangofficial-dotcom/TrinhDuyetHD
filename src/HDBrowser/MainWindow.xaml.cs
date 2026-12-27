using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;

namespace HDBrowser;

public partial class MainWindow : Window
{
    public bool IsIncognito { get; }
    public List<BrowserTab> Tabs { get; } = [];
    public BrowserTab? Active { get; private set; }
    public MemoryMonitor Memory { get; } = new();
    public Task<CoreWebView2Environment> Environment { get; }
    public string? IncognitoFolder { get; }
    public DispatcherTimer SleepTimer { get; } = new() { Interval = TimeSpan.FromSeconds(30) };

    readonly Dictionary<BrowserTab, Border> _headers = [];
    readonly List<string> _closedTabUrls = [];
    int _trimTicks;
    readonly string? _startUrl;
    FileStream? _incognitoLock;
    WebView2? _aiView;
    /// <summary>
    /// Mỗi AI (ChatGPT, Gemini, Claude) và khung xem song song có khung riêng, giữ sống khi ẩn hoặc đổi AI:
    /// quay lại đúng cuộc trò chuyện đang dở, không tải lại trang từ đầu.
    /// </summary>
    readonly Dictionary<string, (WebView2 View, Task Ready)> _aiViews = [];
    const string SplitViewKey = "split";
    string _aiService;
    bool _fullScreen;
    WindowState _stateBeforeFullScreen;
    WindowStyle _styleBeforeFullScreen;

    public static readonly (string Key, string Name, string Url)[] AiServicesList =
    [
        ("chatgpt", "ChatGPT", "https://chatgpt.com/"),
        ("gemini", "Gemini", "https://gemini.google.com/app"),
        ("claude", "Claude", "https://claude.ai/new"),
    ];

    public MainWindow(bool incognito = false, string? url = null)
    {
        StartupTrace.Mark("bắt đầu dựng cửa sổ");
        InitializeComponent();
        StartupTrace.Mark("InitializeComponent xong");
        IsIncognito = incognito;
        _startUrl = url;
        _aiService = App.Settings.AiService;
        if (incognito)
        {
            IncognitoFolder = Incognito.NewFolder();
            _incognitoLock = Incognito.Lock(IncognitoFolder);
            Environment = App.CreateEnvironment(IncognitoFolder, enableExtensions: false);
            IncognitoBadge.Visibility = Visibility.Visible;
            Title = "Trình duyệt HD – Ẩn danh";
        }
        else
        {
            Environment = App.SharedEnvironment;
            var s = App.Settings;
            Width = s.WindowWidth;
            Height = s.WindowHeight;
            if (!double.IsNaN(s.WindowLeft) && !double.IsNaN(s.WindowTop) && IsOnScreen(s.WindowLeft, s.WindowTop))
            {
                WindowStartupLocation = WindowStartupLocation.Manual;
                Left = s.WindowLeft;
                Top = s.WindowTop;
            }
            else
                WindowStartupLocation = WindowStartupLocation.CenterScreen;
            if (s.WindowMaximized)
                WindowState = WindowState.Maximized;
        }

        StartupTrace.Mark("đặt vị trí cửa sổ xong");
        BuildAiServiceButtons();
        if (!Edition.VideoDownload)
            VideoButton.Visibility = Visibility.Collapsed;
        RenderBookmarks();
        StartupTrace.Mark("nút AI xong");
        // Bắt đầu tạo tab ngay khi cửa sổ có HWND, không chờ vẽ xong khung hình đầu tiên.
        SourceInitialized += (s, _) => OnLoaded(s, new RoutedEventArgs());
        Closing += OnClosing;
        PreviewKeyDown += OnPreviewKeyDown;
        StateChanged += (_, _) => { UpdateMaxButton(); if (WindowState == WindowState.Minimized) WorkingSetTrim.Trim(); };
        SourceInitialized += (_, _) => { ApplyTitleBarTheme(); HookWindowMessages(); };
        UpdateMaxButton();
        SleepTimer.Tick += async (_, _) =>
        {
            await SleepIdleTabsAsync();
            // Cứ ~5 phút, khi cửa sổ không phải đang dùng: dọn rác bộ nhớ .NET (không chặn giao diện).
            if (++_trimTicks >= 10)
            {
                _trimTicks = 0;
                if (!IsActive || WindowState == WindowState.Minimized)
                    WorkingSetTrim.Trim();
            }
        };
        DownloadService.Added += OnDownloadAdded;
    }

    static bool IsOnScreen(double left, double top) =>
        left > SystemParameters.VirtualScreenLeft - 50 && top > SystemParameters.VirtualScreenTop - 50 &&
        left < SystemParameters.VirtualScreenLeft + SystemParameters.VirtualScreenWidth - 100 &&
        top < SystemParameters.VirtualScreenTop + SystemParameters.VirtualScreenHeight - 100;

    async void OnLoaded(object? sender, RoutedEventArgs e)
    {
        try
        {
            StartupTrace.Mark("OnLoaded");
            var env = await Environment;
            StartupTrace.Mark("tạo môi trường WebView2 xong");
            Memory.Attach(env);
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, "Không khởi động được WebView2: " + ex.Message +
                "\n\nNếu máy chưa có Microsoft Edge WebView2 Runtime, tải miễn phí tại: https://developer.microsoft.com/microsoft-edge/webview2/",
                "Trình duyệt HD", MessageBoxButton.OK, MessageBoxImage.Error);
            CloseWindow("WebView2 không khởi động được");
            return;
        }
        // Mỗi lần mở là trình duyệt mới: một tab mới, không mở lại tab cũ; thanh AI đóng, chỉ tạo khi bấm mở.
        await NewTabAsync(_startUrl);
        SleepTimer.Start();
    }

    bool _allowClose;
    string _closeReason = "";

    void AllowClose(string reason)
    {
        _allowClose = true;
        _closeReason = reason;
    }

    /// <summary>Đóng cửa sổ do người dùng (nút X, Alt+F4, đóng tab cuối, menu) hoặc do app chủ động.</summary>
    public void CloseWindow(string reason = "app")
    {
        AllowClose(reason);
        Close();
    }

    void OnClosing(object? sender, System.ComponentModel.CancelEventArgs e)
    {
        // Không phải người dùng đóng (ví dụ cửa sổ đăng nhập Google tự đóng mà kéo theo cả trình duyệt): giữ cửa sổ lại.
        // Khi Windows tắt máy / app thoát hẳn thì WPF bỏ qua việc giữ lại này.
        if (!_allowClose && !App.Quitting)
        {
            e.Cancel = true;
            CrashLog.Write("giữ cửa sổ chính", null, "có lệnh đóng cửa sổ không do người dùng: " + System.Environment.StackTrace);
            return;
        }
        CrashLog.Info("đóng cửa sổ", (IsIncognito ? "ẩn danh, " : "") + (App.Quitting ? "app thoát" : _closeReason));
        StopTongListening();
        DownloadService.Added -= OnDownloadAdded;
        SleepTimer.Stop();
        if (!IsIncognito)
        {
            var s = App.Settings;
            s.WindowMaximized = WindowState == WindowState.Maximized;
            var r = RestoreBounds;
            if (!r.IsEmpty && !_fullScreen)
            {
                s.WindowLeft = r.Left;
                s.WindowTop = r.Top;
                s.WindowWidth = r.Width;
                s.WindowHeight = r.Height;
            }
            s.Save();
            if (s.AutoCleanOnExit && Active?.Core != null)
                _ = Active.Core.Profile.ClearBrowsingDataAsync();
        }

        int? browserPid = null;
        foreach (var t in Tabs.ToList()) // bản sao: đóng tab có thể làm danh sách đổi (lỗi "Collection was modified" ở 1.0.19)
        {
            try { browserPid ??= (int?)t.Core?.BrowserProcessId; } catch { }
            try { t.Close(); } catch (Exception ex) { CrashLog.Write("đóng tab khi tắt app", ex); }
        }
        Tabs.Clear();
        foreach (var (view, _) in _aiViews.Values.ToList())
        {
            try { view.Dispose(); } catch { }
        }
        _aiViews.Clear();
        _aiView = null;

        if (IsIncognito && IncognitoFolder != null)
        {
            _incognitoLock?.Dispose();
            _incognitoLock = null;
            var folder = IncognitoFolder;
            var task = Incognito.DeleteWhenFreeAsync(folder, null, browserPid);
            IncognitoDeleteTask = task;
        }
    }

    /// <summary>Việc xoá hồ sơ ẩn danh sau khi đóng cửa sổ (để tự kiểm tra chờ được).</summary>
    public Task? IncognitoDeleteTask { get; private set; }

    // ---------------------------------------------------------------- Tab

    public async Task<BrowserTab> NewTabAsync(string? url = null, bool activate = true, CoreWebView2NewWindowRequestedEventArgs? opener = null)
    {
        var tab = new BrowserTab(this);
        var index = Active != null && opener != null ? Tabs.IndexOf(Active) + 1 : Tabs.Count;
        Tabs.Insert(index, tab);
        tab.Changed += OnTabChanged;
        var header = BuildHeader(tab);
        _headers[tab] = header;
        TabStrip.Children.Insert(index, header);
        if (activate)
        {
            if (Active != null)
                Deactivate(Active);
            Active = tab;
            tab.IsActive = true;
        }
        var env = await Environment;
        await tab.InitializeAsync(env, url, opener);
        if (activate)
            await ActivateAsync(tab);
        else
            tab.SetMemoryLow(true);
        UpdateHeader(tab);
        LayoutTabs();
        return tab;
    }

    public void AttachWebView(BrowserTab tab)
    {
        if (tab.WebView != null && !TabHost.Children.Contains(tab.WebView))
            TabHost.Children.Add(tab.WebView);
    }

    public void DetachWebView(BrowserTab tab)
    {
        if (tab.WebView != null)
            TabHost.Children.Remove(tab.WebView);
    }

    void Deactivate(BrowserTab tab)
    {
        tab.IsActive = false;
        tab.LastActive = DateTime.Now;
        tab.SetMemoryLow(true);
        if (tab.WebView != null)
            tab.WebView.Visibility = Visibility.Hidden;
        UpdateHeader(tab);
    }

    public async Task ActivateAsync(BrowserTab tab)
    {
        if (Active != null && Active != tab)
            Deactivate(Active);
        Active = tab;
        tab.IsActive = true;
        tab.LastActive = DateTime.Now;
        if (tab.IsDiscarded || tab.IsSleeping)
            await tab.WakeAsync(await Environment);
        tab.SetMemoryLow(false);
        if (tab.WebView != null)
        {
            tab.WebView.Visibility = Visibility.Visible;
            if (!AddressBox.IsKeyboardFocused)
                tab.WebView.Focus();
        }
        foreach (var t in Tabs)
            UpdateHeader(t);
        UpdateToolbar();
        if (_headers.TryGetValue(tab, out var h))
            h.BringIntoView();
    }

    /// <summary>Trang tự đóng (window.close): đóng tab; là tab cuối thì mở trang tab mới thay vì tắt trình duyệt.</summary>
    public void CloseTabFromPage(BrowserTab tab)
    {
        if (!Tabs.Contains(tab))
            return;
        if (Tabs.Count == 1)
        {
            try { tab.Navigate(App.NewTabUrl); } catch (Exception ex) { CrashLog.Write("trang tự đóng", ex); }
            return;
        }
        CloseTab(tab);
    }

    public void CloseTab(BrowserTab tab)
    {
        var i = Tabs.IndexOf(tab);
        if (i < 0)
            return;
        if (Tabs.Count == 1)
        {
            CloseWindow("đóng tab cuối");
            return;
        }
        Tabs.RemoveAt(i);
        if (_headers.Remove(tab, out var h))
            TabStrip.Children.Remove(h);
        if (!string.IsNullOrWhiteSpace(tab.Url) && tab.Url != "about:blank")
        {
            _closedTabUrls.Add(tab.Url);
            if (_closedTabUrls.Count > 20)
                _closedTabUrls.RemoveAt(0);
        }
        tab.Close();
        if (Active == tab)
        {
            Active = null;
            var next = Tabs[Math.Min(i, Tabs.Count - 1)];
            _ = ActivateAsync(next);
        }
        LayoutTabs();
    }

    public void ReopenClosedTab()
    {
        if (_closedTabUrls.Count == 0)
            return;
        var url = _closedTabUrls[^1];
        _closedTabUrls.RemoveAt(_closedTabUrls.Count - 1);
        _ = NewTabAsync(url, activate: true);
    }

    public async Task TogglePictureInPictureAsync()
    {
        if (Active?.Core == null)
            return;
        try
        {
            await Active.Core.ExecuteScriptAsync(
                "(async()=>{const v=[...document.querySelectorAll('video')].find(x=>!x.paused&&x.readyState>=2)||document.querySelector('video');if(!v)return;if(document.pictureInPictureElement)await document.exitPictureInPicture();else await v.requestPictureInPicture();})()");
        }
        catch { }
    }

    public async Task SummarizePageAsync()
    {
        if (Active?.Core == null)
            return;
        try
        {
            var json = await Active.Core.ExecuteScriptAsync("(document.body?.innerText||'').trim().slice(0,6000)");
            var text = System.Text.Json.JsonSerializer.Deserialize<string>(json) ?? "";
            if (string.IsNullOrWhiteSpace(text))
                return;
            var prompt = $"Hãy tóm tắt ngắn gọn, rõ ràng bằng tiếng Việt nội dung trang web sau:\nTiêu đề: {Active.Title}\nURL: {Active.Url}\n\nNội dung:\n{text}";
            Clipboard.SetText(prompt);
            ShowAiPanel(true);
            StatusText.Text = "Đã sao chép nội dung trang — bấm Ctrl+V vào thanh AI bên phải để tóm tắt.";
        }
        catch { }
    }

    public void OnNewWindowRequested(BrowserTab from, CoreWebView2NewWindowRequestedEventArgs e)
    {
        var deferral = e.GetDeferral();
        Dispatcher.InvokeAsync(async () =>
        {
            try
            {
                await NewTabAsync(e.Uri, true, e);
            }
            finally
            {
                deferral.Complete();
            }
        });
    }

    bool _syncingVolumePopup;

    void OnTabChanged(BrowserTab tab)
    {
        UpdateHeader(tab);
        if (tab != Active)
            return;
        UpdateToolbar();
        if (VolumePopup.IsOpen)
        {
            _syncingVolumePopup = true;
            try
            {
                VolumeSlider.Value = tab.Volume * 100;
                MuteCheck.IsChecked = tab.IsMuted;
                VolumeValue.Text = $"{tab.Volume * 100:0}%";
            }
            finally
            {
                _syncingVolumePopup = false;
            }
        }
    }

    public void OnBlockedChanged(BrowserTab tab)
    {
        if (tab == Active)
            ShieldCount.Text = tab.BlockedCount.ToString();
    }

    // Tiêu đề tab được dựng bằng mã để dễ cập nhật biểu tượng (âm thanh, ngủ, đang tải).
    Border BuildHeader(BrowserTab tab)
    {
        var icon = new Image { Width = 16, Height = 16, Margin = new Thickness(0, 0, 8, 0), VerticalAlignment = VerticalAlignment.Center };
        RenderOptions.SetBitmapScalingMode(icon, BitmapScalingMode.HighQuality);
        var glyph = new TextBlock
        {
            FontFamily = (FontFamily)FindResource("IconFont"), FontSize = 13, Margin = new Thickness(0, 0, 8, 0),
            VerticalAlignment = VerticalAlignment.Center, Visibility = Visibility.Collapsed,
        };
        glyph.SetResourceReference(TextBlock.ForegroundProperty, "SubTextBrush");
        var title = new TextBlock { FontSize = 12.5, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center };
        var sleep = new TextBlock
        {
            Text = "", FontFamily = (FontFamily)FindResource("IconFont"), FontSize = 11, Margin = new Thickness(6, 0, 0, 0),
            VerticalAlignment = VerticalAlignment.Center, ToolTip = "Tab đang ngủ để tiết kiệm RAM",
        };
        sleep.SetResourceReference(TextBlock.ForegroundProperty, "AccentBrush");
        var audio = new Button { Style = (Style)FindResource("IconButton"), Width = 24, Height = 22, FontSize = 12, Margin = new Thickness(4, 0, 0, 0) };
        audio.Click += (_, _) => tab.SetMuted(!tab.IsMuted);
        var close = new Button { Style = (Style)FindResource("IconButton"), Content = "", Width = 24, Height = 22, FontSize = 9, ToolTip = "Đóng tab (Ctrl+W)" };
        close.Click += (_, _) => CloseTab(tab);

        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        Grid.SetColumn(glyph, 1);
        Grid.SetColumn(title, 2);
        Grid.SetColumn(sleep, 3);
        Grid.SetColumn(audio, 4);
        Grid.SetColumn(close, 5);
        grid.Children.Add(icon);
        grid.Children.Add(glyph);
        grid.Children.Add(title);
        grid.Children.Add(sleep);
        grid.Children.Add(audio);
        grid.Children.Add(close);

        var border = new Border
        {
            Child = grid, CornerRadius = new CornerRadius(8, 8, 0, 0), Padding = new Thickness(10, 0, 4, 0),
            Height = 34, Width = 220, Margin = new Thickness(0, 0, 2, 0), VerticalAlignment = VerticalAlignment.Bottom,
            Cursor = Cursors.Hand, Tag = tab,
        };
        border.MouseLeftButtonDown += async (_, e) => { if (e.OriginalSource is not Button) await ActivateAsync(tab); };
        border.MouseUp += (_, e) => { if (e.ChangedButton == MouseButton.Middle) CloseTab(tab); };
        border.MouseEnter += (_, _) => UpdateHeader(tab);
        border.MouseLeave += (_, _) => UpdateHeader(tab);
        border.ContextMenuOpening += (_, _) => border.ContextMenu = BuildTabMenu(tab);
        border.ContextMenu = BuildTabMenu(tab);
        return border;
    }

    void UpdateHeader(BrowserTab tab)
    {
        if (!_headers.TryGetValue(tab, out var b) || b.Child is not Grid g)
            return;
        var icon = (Image)g.Children[0];
        var glyph = (TextBlock)g.Children[1];
        var title = (TextBlock)g.Children[2];
        var sleep = (TextBlock)g.Children[3];
        var audio = (Button)g.Children[4];

        if (IsIncognito)
            UseLightText(b, !tab.IsActive);
        if (tab.IsActive)
            b.SetResourceReference(Border.BackgroundProperty, "TabActiveBrush");
        else if (b.IsMouseOver)
            b.SetResourceReference(Border.BackgroundProperty, "TabHoverBrush");
        else
            b.Background = Brushes.Transparent;
        title.SetResourceReference(TextBlock.ForegroundProperty, tab.IsActive ? "TextBrush" : "SubTextBrush");
        title.Text = tab.IsNewTabPage ? "Tab mới" : (string.IsNullOrWhiteSpace(tab.Title) ? tab.Url : tab.Title);
        b.ToolTip = tab.IsNewTabPage ? "Tab mới" : $"{title.Text}\n{tab.Url}";

        if (tab.IsLoading && !tab.IsSleeping)
        {
            icon.Visibility = Visibility.Collapsed;
            glyph.Visibility = Visibility.Visible;
            glyph.Text = "\ue72c"; // đang tải: vòng xoay
        }
        else if (tab.IsNewTabPage || tab.Favicon == null)
        {
            icon.Visibility = tab.IsNewTabPage ? Visibility.Visible : Visibility.Collapsed;
            icon.Source = tab.IsNewTabPage ? Logo16 : null;
            glyph.Visibility = tab.IsNewTabPage ? Visibility.Collapsed : Visibility.Visible;
            glyph.Text = ""; // quả địa cầu
        }
        else
        {
            icon.Visibility = Visibility.Visible;
            icon.Source = tab.Favicon;
            glyph.Visibility = Visibility.Collapsed;
        }
        SetSpinning(glyph, tab.IsLoading && !tab.IsSleeping);
        icon.Opacity = tab.IsSleeping ? 0.45 : 1;
        title.Opacity = tab.IsSleeping ? 0.6 : 1;
        sleep.Visibility = tab.IsSleeping ? Visibility.Visible : Visibility.Collapsed;
        sleep.ToolTip = tab.SavedMb > 1 ? $"Tab đang ngủ, tiết kiệm ~{tab.SavedMb:0} MB" : "Tab đang ngủ để tiết kiệm RAM";

        var showAudio = tab.PlayingAudio || tab.IsMuted || Math.Abs(tab.Volume - 1) > 0.001;
        audio.Visibility = showAudio ? Visibility.Visible : Visibility.Collapsed;
        audio.Content = tab.IsMuted ? "" : "";
        audio.ToolTip = tab.IsMuted ? "Bật tiếng tab" : "Tắt tiếng tab";
    }

    /// <summary>Cho biểu tượng xoay tròn liên tục (đang tải) hoặc dừng xoay. Chỉ bắt đầu / dừng khi trạng thái đổi.</summary>
    static void SetSpinning(FrameworkElement el, bool on)
    {
        if (el.Tag is bool cur && cur == on)
            return;
        el.Tag = on;
        el.RenderTransformOrigin = new Point(0.5, 0.5);
        if (el.RenderTransform is not RotateTransform rt || rt.IsFrozen)
            el.RenderTransform = rt = new RotateTransform();
        if (on)
            rt.BeginAnimation(RotateTransform.AngleProperty,
                new System.Windows.Media.Animation.DoubleAnimation(0, 360, TimeSpan.FromSeconds(0.9)) { RepeatBehavior = System.Windows.Media.Animation.RepeatBehavior.Forever });
        else
        {
            rt.BeginAnimation(RotateTransform.AngleProperty, null);
            rt.Angle = 0;
        }
    }

    /// <summary>Biểu tượng tải lại đang xoay (tự kiểm tra đọc).</summary>
    public bool ReloadSpinning => ReloadGlyph.Tag is true;

    static ImageSource? _logo16;
    static ImageSource Logo16 => _logo16 ??= new System.Windows.Media.Imaging.BitmapImage(new Uri("pack://application:,,,/Assets/logo-32.png"));

    /// <summary>Thu hẹp tiêu đề tab khi có nhiều tab.</summary>
    void LayoutTabs()
    {
        // Chừa chỗ cho nút tab mới nằm sau tab cuối.
        var strip = (TabScroll.Parent as FrameworkElement)?.ActualWidth ?? 0;
        var available = Math.Max(200, (strip > 0 ? strip : ActualWidth - 120) - 56);
        var w = Math.Clamp(available / Math.Max(1, Tabs.Count) - 2, 72, 220);
        foreach (var b in _headers.Values)
            b.Width = w;
    }

    protected override void OnRenderSizeChanged(SizeChangedInfo sizeInfo)
    {
        base.OnRenderSizeChanged(sizeInfo);
        LayoutTabs();
    }

    void TabScroll_Wheel(object sender, MouseWheelEventArgs e)
    {
        TabScroll.ScrollToHorizontalOffset(TabScroll.HorizontalOffset - e.Delta);
        e.Handled = true;
    }

    ContextMenu BuildTabMenu(BrowserTab tab)
    {
        var m = new ContextMenu();
        m.Items.Add(Item("Tải lại", "", () => tab.Core?.Reload()));
        m.Items.Add(Item("Nhân bản tab", "", () => _ = NewTabAsync(tab.Url)));
        m.Items.Add(new Separator());
        m.Items.Add(Item(tab.IsMuted ? "Bật tiếng tab" : "Tắt tiếng tab", tab.IsMuted ? "" : "", () => tab.SetMuted(!tab.IsMuted)));
        var slider = new Slider { Minimum = 0, Maximum = 100, Value = tab.Volume * 100, Width = 150, IsMoveToPointEnabled = true };
        var label = new TextBlock { Text = $"Âm lượng {tab.Volume * 100:0}%", Margin = new Thickness(0, 0, 10, 0), VerticalAlignment = VerticalAlignment.Center };
        slider.ValueChanged += async (_, e) =>
        {
            label.Text = $"Âm lượng {e.NewValue:0}%";
            await tab.SetVolumeAsync(e.NewValue / 100);
        };
        var volumeRow = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(36, 6, 10, 6) };
        volumeRow.Children.Add(label);
        volumeRow.Children.Add(slider);
        label.SetResourceReference(TextBlock.ForegroundProperty, "TextBrush");
        m.Items.Add(volumeRow);
        m.Items.Add(new Separator());
        var sleepItem = Item("Cho tab ngủ ngay", "", async () => await tab.SleepAsync(true));
        sleepItem.IsEnabled = !tab.IsActive && !tab.IsSleeping;
        m.Items.Add(sleepItem);
        m.Items.Add(new Separator());
        m.Items.Add(Item("Đóng tab", "", () => CloseTab(tab), "Ctrl+W"));
        m.Items.Add(Item("Đóng các tab khác", "", () =>
        {
            foreach (var t in Tabs.Where(t => t != tab).ToList())
                CloseTab(t);
        }));
        return m;
    }

    static MenuItem Item(string header, string glyph, Action onClick, string? gesture = null)
    {
        var mi = new MenuItem { Header = header, Icon = new TextBlock { Text = glyph }, InputGestureText = gesture ?? "" };
        mi.Click += (_, _) => onClick();
        return mi;
    }

    // ---------------------------------------------------------------- Thanh công cụ

    void UpdateToolbar()
    {
        var t = Active;
        if (t == null)
            return;
        BackButton.IsEnabled = t.Core?.CanGoBack ?? false;
        ForwardButton.IsEnabled = t.Core?.CanGoForward ?? false;
        // Đang tải: biểu tượng tải lại xoay tròn (như Chrome); bấm lúc đó là dừng tải.
        SetSpinning(ReloadGlyph, t.IsLoading && !t.IsSleeping);
        ReloadButton.ToolTip = t.IsLoading ? "Đang tải… bấm để dừng" : "Tải lại (F5)";
        if (!AddressBox.IsKeyboardFocused)
            AddressBox.Text = t.IsNewTabPage ? "" : t.Url;
        AddressHint.Visibility = AddressBox.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        var secure = t.Url.StartsWith("https://", StringComparison.OrdinalIgnoreCase) && !t.IsNewTabPage;
        AddressIcon.Text = t.IsNewTabPage ? "" : secure ? "" : "";
        AddressIcon.ToolTip = secure ? "Kết nối bảo mật (HTTPS)" : t.IsNewTabPage ? null : "Kết nối không mã hoá";
        // Trang http trên mạng: cảnh báo "Không an toàn" ngay trong thanh địa chỉ.
        var insecure = !t.IsNewTabPage && SecurityShield.IsInsecurePage(t.Url);
        AddressWarn.Visibility = insecure ? Visibility.Visible : Visibility.Collapsed;
        AddressBox.Padding = insecure ? new Thickness(106, 2, 6, 2) : new Thickness(15, 2, 6, 2);
        AddressIcon.SetResourceReference(TextBlock.ForegroundProperty, insecure ? "WarnBrush" : "SubTextBrush");
        if (insecure)
            AddressIcon.ToolTip = "Trang không an toàn: kết nối không mã hoá, đừng nhập mật khẩu hay số thẻ ở đây";
        ShieldCount.Text = t.BlockedCount.ToString();
        ShieldIcon.SetResourceReference(TextBlock.ForegroundProperty, App.Settings.AdBlockEnabled ? "GoodBrush" : "SubTextBrush");
        VideoButton.IsEnabled = !t.IsNewTabPage && (t.Url.StartsWith("http://", StringComparison.OrdinalIgnoreCase) || t.Url.StartsWith("https://", StringComparison.OrdinalIgnoreCase));
        UpdateTongButton(t);
        VolumeButton.Content = t.IsMuted ? "" : t.Volume < 0.01 ? "" : "";
        StatusText.Text = !string.IsNullOrEmpty(t.StatusText) ? t.StatusText : t.IsLoading ? "Đang tải…" : "";
        var title = t.IsNewTabPage ? "Tab mới" : t.Title;
        Title = (IsIncognito ? "Ẩn danh – " : "") + title + " – Trình duyệt HD";
    }

    void Back_Click(object s, RoutedEventArgs e) { if (Active?.Core?.CanGoBack == true) Active.Core.GoBack(); }
    void Forward_Click(object s, RoutedEventArgs e) { if (Active?.Core?.CanGoForward == true) Active.Core.GoForward(); }

    void Reload_Click(object s, RoutedEventArgs e)
    {
        if (Active?.Core == null)
            return;
        if (Active.IsLoading)
            Active.Core.Stop();
        else
            Active.Core.Reload();
    }

    void Home_Click(object s, RoutedEventArgs e) => Active?.Navigate("");
    async void NewTab_Click(object s, RoutedEventArgs e) => await NewTabAndFocusAsync();

    async Task NewTabAndFocusAsync()
    {
        await NewTabAsync();
        FocusAddress();
    }

    void FocusAddress()
    {
        AddressBox.Focus();
        Keyboard.Focus(AddressBox);
        AddressBox.SelectAll();
    }

    void Address_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter && Active != null)
        {
            var text = AddressBox.Text;
            Active.Navigate(text);
            Active.WebView?.Focus();
            e.Handled = true;
        }
        else if (e.Key == Key.Escape && Active != null)
        {
            AddressBox.Text = Active.IsNewTabPage ? "" : Active.Url;
            Active.WebView?.Focus();
            e.Handled = true;
        }
        Dispatcher.InvokeAsync(() => AddressHint.Visibility = AddressBox.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed);
    }

    void Address_GotFocus(object sender, KeyboardFocusChangedEventArgs e) => AddressBox.SelectAll();

    // Dòng gợi ý ẩn ngay khi ô có chữ (kể cả khi đang gõ, dán, hay bộ gõ của máy đang soạn chữ).
    void Address_TextChanged(object sender, TextChangedEventArgs e) =>
        AddressHint.Visibility = AddressBox.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;

    void Address_PreviewMouseDown(object sender, MouseButtonEventArgs e)
    {
        if (!AddressBox.IsKeyboardFocusWithin)
        {
            FocusAddress();
            e.Handled = true;
        }
    }

    void Volume_Click(object s, RoutedEventArgs e)
    {
        if (Active == null)
            return;
        _syncingVolumePopup = true;
        try
        {
            VolumeSlider.Value = Active.Volume * 100;
            MuteCheck.IsChecked = Active.IsMuted;
            VolumeValue.Text = $"{Active.Volume * 100:0}%";
        }
        finally
        {
            _syncingVolumePopup = false;
        }
        VolumePopup.IsOpen = true;
    }

    async void VolumeSlider_Changed(object s, RoutedPropertyChangedEventArgs<double> e)
    {
        if (VolumeValue == null || _syncingVolumePopup)
            return;
        VolumeValue.Text = $"{e.NewValue:0}%";
        if (Active != null && VolumePopup.IsOpen)
        {
            await Active.SetVolumeAsync(e.NewValue / 100);
        }
    }

    void MuteCheck_Click(object s, RoutedEventArgs e) => Active?.SetMuted(MuteCheck.IsChecked == true);

    void Shield_Click(object s, RoutedEventArgs e)
    {
        var m = new ContextMenu { PlacementTarget = ShieldButton, Placement = PlacementMode.Bottom };
        var count = Active?.BlockedCount ?? 0;
        m.Items.Add(new MenuItem { Header = $"Đã chặn {count} quảng cáo / theo dõi trên trang này", IsEnabled = false, Icon = new TextBlock { Text = "" } });
        m.Items.Add(new MenuItem
        {
            Header = $"Danh sách chặn: {AdBlocker.Shared.Count:N0} tên miền · {AdBlocker.Shared.CosmeticCount:N0} CSS ẩn QC" +
                     (AdBlocker.Shared.ListDate > DateTime.MinValue ? $" (cập nhật {AdBlocker.Shared.ListDate:dd/MM/yyyy})" : ""),
            IsEnabled = false, Icon = new TextBlock { Text = "" },
        });
        m.Items.Add(new Separator());
        m.Items.Add(Item(App.Settings.AdBlockEnabled ? "Tắt chặn quảng cáo" : "Bật chặn quảng cáo", "", () =>
        {
            App.Settings.AdBlockEnabled = !App.Settings.AdBlockEnabled;
            App.Settings.Save();
            BrowserTab.AdBlockSettingChanged();
            UpdateToolbar();
            Active?.Core?.Reload();
        }));
        m.Items.Add(Item("Cập nhật danh sách chặn ngay", "", async () =>
        {
            StatusText.Text = "Đang tải ABPVN, EasyList, EasyPrivacy và danh sách hosts…";
            var n = await AdBlocker.Shared.UpdateAsync();
            StatusText.Text = n > 0 ? $"Đã cập nhật danh sách chặn: {n:N0} tên miền, {AdBlocker.Shared.CosmeticCount:N0} quy tắc ẩn QC." : "Không tải được danh sách chặn (kiểm tra mạng).";
        }));
        m.IsOpen = true;
    }

    void Video_Click(object s, RoutedEventArgs e)
    {
        var tab = Active;
        if (tab == null || tab.IsNewTabPage)
            return;
        var m = new ContextMenu { PlacementTarget = VideoButton, Placement = PlacementMode.Bottom };
        m.Items.Add(new MenuItem { Header = "Tải video từ trang này", IsEnabled = false, Icon = new TextBlock { Text = "" } });
        m.Items.Add(new MenuItem { Header = VideoDownloader.ToolStatusText(), IsEnabled = false, Icon = new TextBlock { Text = "" } });
        m.Items.Add(new Separator());
        var pageUrl = !string.IsNullOrWhiteSpace(tab.Core?.Source) ? tab.Core.Source : tab.Url;
        m.Items.Add(Item("Tải video MP4 (tối đa 1080p)", "", () => VideoDownloader.Start(pageUrl, tab.Title, VideoDownloadMode.Mp4_1080, this)));
        m.Items.Add(Item("Tải video MP4 (chất lượng cao nhất)", "", () => VideoDownloader.Start(pageUrl, tab.Title, VideoDownloadMode.Mp4_Best, this)));
        m.Items.Add(Item("Tải chỉ âm thanh (MP3)", "", () => VideoDownloader.Start(pageUrl, tab.Title, VideoDownloadMode.Audio_Mp3, this)));
        m.Items.Add(new Separator());
        m.Items.Add(new MenuItem { Header = "Chỉ tải video bạn sở hữu hoặc được phép tải.", IsEnabled = false });
        m.IsOpen = true;
    }

    void Downloads_Click(object s, RoutedEventArgs e) => DownloadsWindow.ShowFor(this);

    void OnDownloadAdded(DownloadItem item)
    {
        if (!IsActive)
            return;
        DownloadsButton.SetResourceReference(ForegroundProperty, "AccentBrush");
        if (!SelfTest.Running)
            DownloadsWindow.ShowFor(this);
    }

    void Menu_Click(object s, RoutedEventArgs e)
    {
        var m = new ContextMenu { PlacementTarget = MenuButton, Placement = PlacementMode.Bottom };
        m.Items.Add(Item("Tab mới", "", () => _ = NewTabAndFocusAsync(), "Ctrl+T"));
        m.Items.Add(Item("Cửa sổ mới", "", () => new MainWindow(false).Show(), "Ctrl+N"));
        m.Items.Add(Item("Cửa sổ ẩn danh mới", "", () => new MainWindow(true).Show(), "Ctrl+Shift+N"));
        m.Items.Add(new Separator());
        m.Items.Add(Item("Mở lại tab vừa đóng", "", ReopenClosedTab, "Ctrl+Shift+T"));
        m.Items.Add(Item("Lưu dấu trang", "", ToggleBookmark, "Ctrl+D"));
        m.Items.Add(Item("Chia đôi màn hình (xem 2 trang)", "", () => _ = ToggleSplitViewAsync(), "Ctrl+Shift+V"));
        m.Items.Add(Item("Chế độ Đọc tập trung", "", () => _ = ToggleReaderModeAsync(), "Ctrl+Shift+R"));
        m.Items.Add(Item("Lưu trang đọc ngoại tuyến", "", () => _ = SavePageOfflineAsync(), "Ctrl+Shift+O"));
        m.Items.Add(Item(Edition.Sync ? "Mật khẩu đã lưu, đồng bộ…" : "Mật khẩu đã lưu…", "", () => PasswordsWindow.ShowFor(this)));
        m.Items.Add(Item("Nhập dữ liệu từ Chrome, Cốc Cốc…", "", () => new ImportWindow(this).ShowDialog()));
        m.Items.Add(Item("Hình trong hình (PiP)", "", () => _ = TogglePictureInPictureAsync(), "Ctrl+Shift+P"));
        m.Items.Add(Item("Tải xuống", "", () => DownloadsWindow.ShowFor(this), "Ctrl+J"));
        m.Items.Add(Item("Tiện ích mở rộng (Chrome Web Store)", "", () => ExtensionsWindow.ShowFor(this)));
        m.Items.Add(Item(AiColumn.Width.Value > 0 ? "Ẩn thanh AI" : "Hiện thanh AI", "", () => ShowAiPanel(AiColumn.Width.Value <= 0), "Ctrl+Shift+A"));
        m.Items.Add(Item("Tóm tắt trang bằng AI", "", () => _ = SummarizePageAsync(), "Ctrl+Shift+S"));
        m.Items.Add(Item("Chọn thư mục dự án AI", "", PickAiProjectFolder));
        if (Edition.GitHubSyncMenu)
        {
            m.Items.Add(Item("Chọn thư mục GitHub (Tự động up)", "", PickGitHubSyncFolder));
            m.Items.Add(Item("Đẩy lên GitHub ngay", "", () => _ = PushGitHubNowAsync(), "Ctrl+Shift+G"));
        }
        m.Items.Add(Item("Cho mọi tab nền ngủ ngay", "", async () =>
        {
            foreach (var t in Tabs.Where(t => !t.IsActive).ToList())
                await t.SleepAsync(true);
        }));
        m.Items.Add(new Separator());
        m.Items.Add(Item(App.Settings.DarkTheme ? "Giao diện sáng" : "Giao diện tối", App.Settings.DarkTheme ? "" : "", () =>
        {
            App.Settings.DarkTheme = !App.Settings.DarkTheme;
            App.Settings.Save();
            App.ApplyTheme(App.Settings.DarkTheme);
        }));
        m.Items.Add(Item("Cài đặt", "", () => new SettingsWindow { Owner = this }.ShowDialog()));
        m.Items.Add(Item("Kiểm tra cập nhật", "", async () => await UpdateChecker.CheckInteractiveAsync(this)));
        m.Items.Add(Item("Giới thiệu", "", () => MessageBox.Show(this,
            $"Trình duyệt HD {App.VersionText}\n\nNền: Microsoft Edge WebView2 {CoreWebView2Environment.GetAvailableBrowserVersionString()}\n" +
            "Chặn quảng cáo, tab tự ngủ tiết kiệm RAM, quét file tải về bằng Windows Defender." +
            (Edition.IsStore ? "\n\nGóp ý, báo lỗi hoặc báo nội dung không phù hợp: mục Liên hệ ở hongdangstudio.com" : ""),
            "Giới thiệu", MessageBoxButton.OK, MessageBoxImage.Information)));
        m.IsOpen = true;
    }

    // ---------------------------------------------------------------- Thanh AI

    void BuildAiServiceButtons()
    {
        AiServices.Children.Clear();
        foreach (var (key, name, _) in AiServicesList)
        {
            var b = new Button { Style = (Style)FindResource("TextButton"), Content = name, Margin = new Thickness(0, 0, 6, 0), Padding = new Thickness(12, 4, 12, 4), Tag = key };
            b.Click += (_, _) => SelectAiService(key);
            AiServices.Children.Add(b);
        }
        HighlightAiService();
    }

    void HighlightAiService()
    {
        foreach (Button b in AiServices.Children)
        {
            var on = (string)b.Tag == _aiService;
            b.SetResourceReference(BackgroundProperty, on ? "AccentSoftBrush" : "FieldBrush");
            b.SetResourceReference(BorderBrushProperty, on ? "AccentBrush" : "BorderBrush");
        }
    }

    public WebView2? AiView => _aiView;
    /// <summary>Đang hiện cảnh báo "Không an toàn" trên thanh địa chỉ (tự kiểm tra đọc).</summary>
    public bool AddressWarningShown => AddressWarn.Visibility == Visibility.Visible;
    public string AiService => _aiService;

    public void ShowAiPanel(bool show) => ShowAiPanel(show, null, null);

    /// <summary>Hiện/ẩn thanh AI. Ẩn thì các khung AI vẫn giữ nguyên (không tải lại khi hiện lại).</summary>
    void ShowAiPanel(bool show, string? viewKey, string? url)
    {
        if (show)
        {
            SplitterColumn.Width = new GridLength(5);
            AiColumn.Width = new GridLength(Math.Clamp(App.Settings.AiPanelWidth, 300, 900));
            AiPanel.Visibility = Visibility.Visible;
            ShowAiView(viewKey ?? _aiService, url);
        }
        else
        {
            SplitterColumn.Width = new GridLength(0);
            AiColumn.Width = new GridLength(0);
            AiPanel.Visibility = Visibility.Collapsed;
            foreach (var (view, _) in _aiViews.Values)
            {
                SetAiViewLow(view, true);
                _ = SuspendAiViewAsync(view); // ẩn thanh AI: khung AI ngủ (giữ nguyên cuộc trò chuyện), trả RAM
            }
        }
        AiButton.SetResourceReference(ForegroundProperty, show ? "AccentBrush" : "TextBrush");
    }

    public Task? AiReady { get; private set; }

    /// <summary>Số khung AI đang giữ (tự kiểm tra đọc).</summary>
    public int AiViewCount => _aiViews.Count;

    /// <summary>Đưa khung của một AI lên trước; chưa có thì tạo (mở lại đúng trang lần trước). Không tải lại khung đã có.</summary>
    void ShowAiView(string key, string? url = null)
    {
        if (!_aiViews.TryGetValue(key, out var entry))
        {
            var view = new WebView2 { DefaultBackgroundColor = System.Drawing.Color.Transparent };
            AiHost.Children.Add(view);
            entry = (view, InitAiAsync(view, key, url));
            _aiViews[key] = entry;
        }
        else if (url != null && entry.View.CoreWebView2 != null)
        {
            try { entry.View.CoreWebView2.Navigate(url); } catch { }
        }
        foreach (var (k, (view, _)) in _aiViews)
        {
            if (k == key)
                continue;
            view.Visibility = Visibility.Hidden;
            SetAiViewLow(view, true);
            _ = SuspendAiViewAsync(view);
        }
        entry.View.Visibility = Visibility.Visible;
        try { if (entry.View.CoreWebView2?.IsSuspended == true) entry.View.CoreWebView2.Resume(); } catch { }
        SetAiViewLow(entry.View, false);
        _aiView = entry.View;
        AiReady = entry.Ready;
        AiHint.Visibility = entry.View.CoreWebView2 == null ? Visibility.Visible : Visibility.Collapsed;
    }

    /// <summary>Khung AI đang ẩn: cho ngủ (dừng chạy mã trang, giảm RAM). Hiện lại là chạy tiếp đúng chỗ cũ.</summary>
    static async Task SuspendAiViewAsync(WebView2 view)
    {
        try
        {
            await Task.Delay(1500); // để trang kịp lưu nháp đang gõ
            var core = view.CoreWebView2;
            if (core != null && !core.IsSuspended && !view.IsVisible)
                await core.TrySuspendAsync();
        }
        catch
        {
        }
    }

    /// <summary>Số khung AI đang ngủ (tự kiểm tra đọc).</summary>
    public int AiViewsSuspended => _aiViews.Values.Count(v => v.View.CoreWebView2?.IsSuspended == true);

    static void SetAiViewLow(WebView2 view, bool low)
    {
        try
        {
            if (view.CoreWebView2 != null)
                view.CoreWebView2.MemoryUsageTargetLevel = low ? CoreWebView2MemoryUsageTargetLevel.Low : CoreWebView2MemoryUsageTargetLevel.Normal;
        }
        catch
        {
        }
    }

    /// <summary>Trang mở đầu của một AI: trang lần trước đang xem (cùng trang AI đó), không có thì trang chủ của AI.</summary>
    string AiStartUrl(string key)
    {
        var home = AiServicesList.FirstOrDefault(a => a.Key == key).Url ?? AiServicesList[0].Url;
        if (!IsIncognito && App.Settings.AiLastUrls.TryGetValue(key, out var last) && IsSameAiSite(last, home))
            return last;
        return home;
    }

    static bool IsSameAiSite(string? url, string home) =>
        Uri.TryCreate(url, UriKind.Absolute, out var u) && u.Scheme == "https" &&
        Uri.TryCreate(home, UriKind.Absolute, out var h) && AdBlocker.SameSite(u.IdnHost, h.IdnHost);

    async Task InitAiAsync(WebView2 view, string key, string? url)
    {
        await view.EnsureCoreWebView2Async(await Environment);
        var core = view.CoreWebView2;
        core.Settings.IsStatusBarEnabled = false;
        core.Settings.IsReputationCheckingRequired = true;
        core.Settings.AreHostObjectsAllowed = false;
        core.Settings.IsWebMessageEnabled = true;
        DevToolsLock.Apply(core);
        SitePermissions.Attach(core, this, IsIncognito);
        core.NavigationStarting += (_, e) =>
        {
            if (DevToolsLock.IsBlockedUrl(e.Uri))
                e.Cancel = true;
            else if (WebFilter.Check(e.Uri) is var cat && cat != WebFilter.Category.None)
            {
                e.Cancel = true;
                try { core.Navigate(WebFilter.BlockPageUrl(e.Uri, cat)); } catch { }
            }
        };
        core.SetVirtualHostNameToFolderMapping(App.NewTabHost, App.NewTabFolder, CoreWebView2HostResourceAccessKind.DenyCors);
        core.WebMessageReceived += OnAiWebMessageReceived;
        core.ProcessFailed += (_, e) =>
        {
            if (e.ProcessFailedKind == CoreWebView2ProcessFailedKind.RenderProcessUnresponsive)
                return;
            CrashLog.Write("thanh AI", null, $"tiến trình dừng: {e.ProcessFailedKind}, lý do {e.Reason}, mã thoát {e.ExitCode}");
            if (e.ProcessFailedKind == CoreWebView2ProcessFailedKind.RenderProcessExited)
                Dispatcher.BeginInvoke(() => { try { core.Reload(); } catch { } });
        };
        await core.AddScriptToExecuteOnDocumentCreatedAsync(AiPageScript);
        core.NewWindowRequested += (_, e) =>
        {
            if (!e.IsUserInitiated || !Uri.TryCreate(e.Uri, UriKind.Absolute, out var u) || u.Scheme is not ("http" or "https"))
            {
                e.Handled = true;
                return;
            }
            if (WebFilter.Check(e.Uri) is var wcat && wcat != WebFilter.Category.None)
            {
                e.Handled = true;
                _ = NewTabAsync(WebFilter.BlockPageUrl(e.Uri, wcat));
                return;
            }
            // Cửa sổ đăng nhập (Google, Microsoft...) mở thành tab, vẫn liên kết với khung AI.
            var deferral = e.GetDeferral();
            Dispatcher.InvokeAsync(async () =>
            {
                try { await NewTabAsync(e.Uri, true, e); }
                finally { deferral.Complete(); }
            });
        };
        core.NavigationCompleted += (_, _) =>
        {
            if (view == _aiView)
                AiHint.Visibility = Visibility.Collapsed;
        };
        // Nhớ trang đang xem của từng AI (cuộc trò chuyện đang dở) để lần sau mở app quay lại đúng chỗ.
        if (key != SplitViewKey)
        {
            var home = AiServicesList.FirstOrDefault(a => a.Key == key).Url ?? AiServicesList[0].Url;
            core.SourceChanged += (_, _) =>
            {
                var src = core.Source;
                if (IsIncognito || !IsSameAiSite(src, home) || src.Length > 2048)
                    return;
                if (App.Settings.AiLastUrls.TryGetValue(key, out var old) && old == src)
                    return;
                App.Settings.AiLastUrls[key] = src;
                App.Settings.Save();
            };
        }
        DownloadService.Attach(core, IsIncognito);
        if (view == _aiView)
            AiHint.Visibility = Visibility.Visible;
        if (!_aiViews.ContainsKey(key) || _aiViews[key].View == view)
            core.Navigate(url ?? AiStartUrl(key));
        SetAiViewLow(view, view != _aiView);
    }

    /// <summary>Nút "Chạy lệnh" trong <see cref="AiBridgeScript"/>; bản Store bỏ ra.</summary>
    const string AiRunButton = ", mk('Chạy lệnh', 'run')";

    /// <summary>Mã gắn vào trang trong thanh AI của bản đang chạy.</summary>
    public static string AiPageScript => Edition.AiRunCommand ? AiBridgeScript : AiBridgeScript.Replace(AiRunButton, "");

    const string AiBridgeScript = """
        (() => {
          if (window.__hdAiBridge) return;
          window.__hdAiBridge = true;
          const addButtons = () => {
            document.querySelectorAll('pre').forEach(pre => {
              if (pre.dataset.hdBridge) return;
              const codeEl = pre.querySelector('code') || pre;
              const text = (codeEl.innerText || '').trim();
              if (!text) return;
              pre.dataset.hdBridge = '1';
              if (getComputedStyle(pre).position === 'static') pre.style.position = 'relative';
              const bar = document.createElement('div');
              bar.style.cssText = 'position:absolute;top:6px;right:8px;z-index:9999;display:flex;gap:4px;opacity:0.92;';
              const mk = (label, type) => {
                const b = document.createElement('button');
                b.type = 'button';
                b.textContent = label;
                b.style.cssText = 'font:600 11px/1.2 Segoe UI,sans-serif;padding:4px 8px;border-radius:6px;border:1px solid rgba(255,255,255,0.2);background:#1e293b;color:#f8fafc;cursor:pointer;';
                b.onclick = (e) => {
                  e.preventDefault();
                  e.stopPropagation();
                  const cls = (codeEl.className || '').match(/language-([a-z0-9_+-]+)/i);
                  window.chrome?.webview?.postMessage(JSON.stringify({ type, code: codeEl.innerText || '', lang: cls ? cls[1] : '' }));
                };
                return b;
              };
              bar.append(mk('Lưu file', 'save'), mk('Chạy lệnh', 'run'));
              pre.appendChild(bar);
            });
          };
          const obs = new MutationObserver(() => addButtons());
          window.addEventListener('DOMContentLoaded', () => {
            addButtons();
            if (document.body) obs.observe(document.body, { childList: true, subtree: true });
          });
        })();
        """;

    async void OnAiWebMessageReceived(object? sender, CoreWebView2WebMessageReceivedEventArgs e)
    {
        try
        {
            using var doc = System.Text.Json.JsonDocument.Parse(e.TryGetWebMessageAsString());
            var root = doc.RootElement;
            var type = root.GetProperty("type").GetString();
            var code = root.GetProperty("code").GetString() ?? "";
            var lang = root.TryGetProperty("lang", out var l) ? (l.GetString() ?? "") : "";
            if (string.IsNullOrWhiteSpace(code))
                return;

            if (type == "save")
            {
                var ext = lang.ToLowerInvariant() switch
                {
                    "python" or "py" => ".py",
                    "csharp" or "cs" => ".cs",
                    "javascript" or "js" => ".js",
                    "typescript" or "ts" => ".ts",
                    "html" => ".html",
                    "css" => ".css",
                    "json" => ".json",
                    "powershell" or "ps1" => ".ps1",
                    "bash" or "sh" => ".sh",
                    _ => ".txt"
                };
                var dlg = new Microsoft.Win32.SaveFileDialog
                {
                    FileName = "code" + ext,
                    Filter = $"Tệp (*{ext})|*{ext}|Tất cả tệp (*.*)|*.*"
                };
                if (!string.IsNullOrWhiteSpace(App.Settings.AiProjectFolder) && System.IO.Directory.Exists(App.Settings.AiProjectFolder))
                    dlg.InitialDirectory = App.Settings.AiProjectFolder;
                if (dlg.ShowDialog(this) == true)
                {
                    System.IO.File.WriteAllText(dlg.FileName, code, System.Text.Encoding.UTF8);
                    StatusText.Text = $"Đã lưu file từ AI: {System.IO.Path.GetFileName(dlg.FileName)}";
                }
            }
#if !STORE
            else if (type == "run")
            {
                var preview = code.Length > 600 ? code[..600] + "\n..." : code;
                var ok = MessageBox.Show(this,
                    $"Bạn có chắc muốn chạy lệnh PowerShell sau trên máy?\n\n{preview}",
                    "Xác nhận chạy lệnh từ AI",
                    MessageBoxButton.YesNo,
                    MessageBoxImage.Warning);
                if (ok != MessageBoxResult.Yes)
                    return;

                StatusText.Text = "Đang chạy lệnh từ AI...";
                var result = await Task.Run(() =>
                {
                    var psi = new System.Diagnostics.ProcessStartInfo("powershell.exe")
                    {
                        UseShellExecute = false,
                        RedirectStandardOutput = true,
                        RedirectStandardError = true,
                        CreateNoWindow = true
                    };
                    psi.ArgumentList.Add("-NoProfile");
                    psi.ArgumentList.Add("-Command");
                    psi.ArgumentList.Add(code);
                    using var p = System.Diagnostics.Process.Start(psi)!;
                    var stdout = p.StandardOutput.ReadToEnd();
                    var stderr = p.StandardError.ReadToEnd();
                    p.WaitForExit();
                    return (p.ExitCode, stdout, stderr);
                });
                var output = string.IsNullOrWhiteSpace(result.stderr) ? result.stdout : $"{result.stdout}\n[Lỗi]:\n{result.stderr}";
                if (output.Length > 1500) output = output[..1500] + "\n...";
                StatusText.Text = $"Lệnh AI chạy xong (mã {result.ExitCode}).";
                MessageBox.Show(this,
                    string.IsNullOrWhiteSpace(output) ? $"(Không có đầu ra, mã thoát {result.ExitCode})" : output,
                    $"Kết quả lệnh (mã {result.ExitCode})",
                    MessageBoxButton.OK,
                    result.ExitCode == 0 ? MessageBoxImage.Information : MessageBoxImage.Error);
            }
#endif
        }
        catch { }
    }

    void PickAiProjectFolder()
    {
        var dlg = new Microsoft.Win32.OpenFolderDialog { Title = "Chọn thư mục dự án cho AI" };
        if (dlg.ShowDialog(this) == true)
        {
            App.Settings.AiProjectFolder = dlg.FolderName;
            App.Settings.Save();
            StatusText.Text = $"Đã chọn thư mục dự án AI: {dlg.FolderName}";
        }
    }

    /// <summary>Máy chưa có Git: báo rõ cho người dùng ngay khi bấm, thay vì sập giữa chừng.</summary>
    bool GitReady()
    {
        if (GitHubSync.GitProblem() is not { } problem)
            return true;
        StatusText.Text = "Chưa đẩy lên GitHub được: cần cài Git.";
        MessageBox.Show(this, problem, "Đẩy file lên GitHub", MessageBoxButton.OK, MessageBoxImage.Information);
        return false;
    }

    async void PickGitHubSyncFolder()
    {
        if (!GitReady())
            return;
        var dlg = new Microsoft.Win32.OpenFolderDialog { Title = "Chọn thư mục GitHub để tự động đẩy file" };
        if (dlg.ShowDialog(this) != true)
            return;

        var folder = dlg.FolderName;
        if (!System.IO.Directory.Exists(System.IO.Path.Combine(folder, ".git")))
        {
            var defaultName = System.IO.Path.GetFileName(folder.TrimEnd('\\', '/'));
            var ask = MessageBox.Show(this,
                $"Thư mục '{defaultName}' chưa có Git (.git).\nBạn có muốn tự tạo repo mới trên GitHub (Public) và đẩy toàn bộ file lên ngay không?",
                "Tạo repo GitHub mới",
                MessageBoxButton.YesNoCancel,
                MessageBoxImage.Question);
            if (ask == MessageBoxResult.Cancel)
                return;
            if (ask == MessageBoxResult.Yes)
            {
                StatusText.Text = $"Đang tạo repo '{defaultName}' và đẩy lên GitHub...";
                var res = await GitHubSync.InitAndCreateRepoAsync(folder, defaultName, isPrivate: false);
                StatusText.Text = res.Split('\n')[0];
                if (!System.IO.Directory.Exists(System.IO.Path.Combine(folder, ".git")))
                {
                    MessageBox.Show(this, res, "Tạo repo GitHub", MessageBoxButton.OK, MessageBoxImage.Warning);
                    return;
                }
            }
        }

        App.Settings.GitHubSyncFolder = folder;
        App.Settings.GitHubAutoSync = true;
        App.Settings.Save();
        GitHubSync.StartWatching(folder, true, msg => Dispatcher.Invoke(() => StatusText.Text = msg));
        StatusText.Text = $"Đang theo dõi & tự động đẩy lên GitHub: {folder}";
    }

    async Task PushGitHubNowAsync()
    {
        if (string.IsNullOrWhiteSpace(App.Settings.GitHubSyncFolder))
            PickGitHubSyncFolder();
        if (string.IsNullOrWhiteSpace(App.Settings.GitHubSyncFolder))
            return;
        if (!GitReady())
            return;
        StatusText.Text = "Đang đẩy thay đổi lên GitHub...";
        var msg = await GitHubSync.SyncFolderAsync(App.Settings.GitHubSyncFolder);
        StatusText.Text = msg;
    }

    async Task ToggleSplitViewAsync()
    {
        if (AiColumn.Width.Value > 0)
        {
            ShowAiPanel(false);
            return;
        }
        // Xem song song trang đang mở: dùng khung riêng, không đè lên cuộc trò chuyện của khung AI.
        var url = Active != null && Uri.TryCreate(Active.Url, UriKind.Absolute, out var u) && u.Scheme is "http" or "https" ? Active.Url : null;
        ShowAiPanel(true, url != null ? SplitViewKey : null, url);
        await (AiReady ?? Task.CompletedTask);
    }

    /// <summary>Chọn AI. Khung của AI đó (nếu đã mở) hiện lại nguyên trạng, không tải lại trang.</summary>
    public void SelectAiService(string key)
    {
        var match = AiServicesList.FirstOrDefault(a => a.Key == key);
        if (match.Key == null)
            match = AiServicesList[0];
        _aiService = match.Key;
        HighlightAiService();
        if (!IsIncognito)
        {
            App.Settings.AiService = _aiService;
            App.Settings.Save();
        }
        if (AiPanel.Visibility == Visibility.Visible)
            ShowAiView(_aiService);
    }

    void Ai_Click(object s, RoutedEventArgs e) => ShowAiPanel(AiColumn.Width.Value <= 0);

    void AiOpenInTab_Click(object s, RoutedEventArgs e)
    {
        var url = _aiView?.CoreWebView2?.Source;
        if (string.IsNullOrWhiteSpace(url) || !Uri.TryCreate(url, UriKind.Absolute, out var u) || u.Scheme is not ("http" or "https"))
            url = AiServicesList.FirstOrDefault(a => a.Key == _aiService).Url ?? AiServicesList[0].Url;
        _ = NewTabAsync(url);
    }

    void Splitter_DragCompleted(object s, DragCompletedEventArgs e)
    {
        if (AiColumn.ActualWidth > 0)
        {
            App.Settings.AiPanelWidth = AiColumn.ActualWidth;
            App.Settings.Save();
        }
    }

    // ---------------------------------------------------------------- Ngủ tab, RAM

    /// <summary>Cho các tab nền quá thời gian ngủ; nếu RAM vượt giới hạn, cho tab cũ nhất ngủ sâu.</summary>
    public async Task SleepIdleTabsAsync()
    {
        var s = App.Settings;
        if (s.SleepMinutes > 0)
        {
            foreach (var t in Tabs.ToList())
            {
                if (!t.IsActive && !t.IsSleeping && (DateTime.Now - t.LastActive).TotalMinutes >= s.SleepMinutes)
                    await t.SleepAsync();
            }
            // Tab ngủ đã lâu (tối thiểu 30 phút): đóng hẳn WebView2 để trả RAM, bấm vào thì mở lại đúng trang.
            var deepAfter = Math.Max(30, s.SleepMinutes * 3);
            foreach (var t in Tabs.ToList())
            {
                if (!t.IsActive && t.IsSleeping && !t.IsDiscarded && !t.PlayingAudio &&
                    (DateTime.Now - t.LastActive).TotalMinutes >= deepAfter)
                    await t.DiscardAsync();
            }
        }
        if (s.RamLimitMb > 0 && Memory.TotalMb() > s.RamLimitMb)
        {
            // Vượt giới hạn RAM: trước hết cho tab nền ngủ (bấm vào là thức ngay, không phải tải
            // lại). Chỉ khi mọi tab nền đã ngủ mà vẫn vượt mới đóng hẳn tab cũ nhất (ngủ sâu).
            var napper = Tabs.Where(t => !t.IsActive && !t.IsSleeping && !t.PlayingAudio)
                .OrderBy(t => t.LastActive).FirstOrDefault();
            if (napper != null)
                await napper.SleepAsync();
            else
            {
                var victim = Tabs.Where(t => !t.IsActive && !t.IsDiscarded && !t.PlayingAudio)
                    .OrderBy(t => t.LastActive).FirstOrDefault();
                if (victim != null)
                    await victim.DiscardAsync();
            }
        }
    }

    // ---------------------------------------------------------------- Phím tắt, toàn màn hình, giao diện

    void OnPreviewKeyDown(object sender, KeyEventArgs e)
    {
        var ctrl = Keyboard.Modifiers.HasFlag(ModifierKeys.Control);
        var shift = Keyboard.Modifiers.HasFlag(ModifierKeys.Shift);
        var alt = Keyboard.Modifiers.HasFlag(ModifierKeys.Alt);
        var key = e.Key == Key.System ? e.SystemKey : e.Key;
        var handled = true;
        if (DevToolsLock.IsBlockedKey(key, Keyboard.Modifiers)) { } // khoá F12, Ctrl+Shift+I/J/C, Ctrl+U
        else if (ctrl && shift && key == Key.N) new MainWindow(true).Show();
        else if (ctrl && shift && key == Key.T) ReopenClosedTab();
        else if (ctrl && shift && key == Key.P) _ = TogglePictureInPictureAsync();
        else if (ctrl && shift && key == Key.S) _ = SummarizePageAsync();
        else if (ctrl && shift && key == Key.G && Edition.GitHubSyncMenu) _ = PushGitHubNowAsync();
        else if (ctrl && shift && key == Key.V) _ = ToggleSplitViewAsync();
        else if (ctrl && shift && key == Key.R) _ = ToggleReaderModeAsync();
        else if (ctrl && shift && key == Key.O) _ = SavePageOfflineAsync();
        else if (ctrl && key == Key.D) ToggleBookmark();
        else if (ctrl && shift && key == Key.A) ShowAiPanel(AiColumn.Width.Value <= 0);
        else if (ctrl && key == Key.T) _ = NewTabAndFocusAsync();
        else if (ctrl && key == Key.N) new MainWindow(false).Show();
        else if (ctrl && (key == Key.W || key == Key.F4) && Active != null) CloseTab(Active);
        else if ((ctrl && key == Key.L) || key == Key.F6 || (alt && key == Key.D)) FocusAddress();
        else if (key == Key.F5 || (ctrl && key == Key.R)) Active?.Core?.Reload();
        else if (alt && key == Key.Left) Back_Click(this, e);
        else if (alt && key == Key.Right) Forward_Click(this, e);
        else if (ctrl && key == Key.J) DownloadsWindow.ShowFor(this);
        else if (ctrl && key == Key.Tab && Tabs.Count > 1 && Active != null)
        {
            var i = Tabs.IndexOf(Active);
            _ = ActivateAsync(Tabs[(i + (shift ? Tabs.Count - 1 : 1)) % Tabs.Count]);
        }
        else if (key == Key.Escape && _fullScreen) SetFullScreen(false);
        else handled = false;
        if (handled)
            e.Handled = true;
    }

    public void SetFullScreen(bool on)
    {
        if (on == _fullScreen)
            return;
        _fullScreen = on;
        if (on)
        {
            _stateBeforeFullScreen = WindowState;
            _styleBeforeFullScreen = WindowStyle;
            TabsRow.Height = new GridLength(0);
            ToolbarRow.Height = new GridLength(0);
            StatusRow.Height = new GridLength(0);
            TitleBar.Visibility = Visibility.Collapsed;
            WindowStyle = WindowStyle.None;
            if (WindowState == WindowState.Maximized)
                WindowState = WindowState.Normal;
            WindowState = WindowState.Maximized;
        }
        else
        {
            TabsRow.Height = GridLength.Auto;
            ToolbarRow.Height = GridLength.Auto;
            StatusRow.Height = GridLength.Auto;
            TitleBar.Visibility = Visibility.Visible;
            WindowStyle = _styleBeforeFullScreen;
            WindowState = _stateBeforeFullScreen;
        }
    }

    public void OnThemeChanged()
    {
        ApplyTitleBarTheme();
        BuildAiServiceButtons();
        RenderBookmarks();
        foreach (var t in Tabs)
        {
            UpdateHeader(t);
            if (t.IsNewTabPage)
                t.Navigate("");
        }
        UpdateToolbar();
    }

    [DllImport("dwmapi.dll")]
    static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int value, int size);

    /// <summary>Thanh tiêu đề Windows tối/sáng theo giao diện, màu khớp dải tab (Windows 11).</summary>
    void ApplyTitleBarTheme()
    {
        var hwnd = new WindowInteropHelper(this).Handle;
        if (hwnd == IntPtr.Zero)
            return;
        var dark = App.Settings.DarkTheme ? 1 : 0;
        DwmSetWindowAttribute(hwnd, 20, ref dark, sizeof(int));
        if (TryFindResource("ChromeColor") is Color c)
        {
            if (IsIncognito)
                c = Color.FromRgb(0x2A, 0x1F, 0x45);
            var colorref = c.R | (c.G << 8) | (c.B << 16);
            DwmSetWindowAttribute(hwnd, 35, ref colorref, sizeof(int));
            var text = App.Settings.DarkTheme || IsIncognito ? 0x00F4ECE9 : 0x00271E1B;
            DwmSetWindowAttribute(hwnd, 36, ref text, sizeof(int));
        }
        if (IsIncognito)
        {
            var incognitoBg = new SolidColorBrush(Color.FromRgb(0x2A, 0x1F, 0x45));
            Background = incognitoBg;
            TitleBar.Background = incognitoBg;
            foreach (var b in new[] { NewTabButton, MinButton, MaxButton, CloseWindowButton })
                UseLightText(b, true);
        }
        else
        {
            TitleBar.SetResourceReference(BackgroundProperty, "ChromeBrush");
        }
    }

    static ResourceDictionary? _lightText;

    /// <summary>
    /// Dải tab ẩn danh luôn nền tím đậm, kể cả khi dùng giao diện sáng: phần nằm thẳng trên nền đó
    /// lấy màu chữ của giao diện tối. Tab đang xem (nền trắng ở giao diện sáng) giữ màu như cũ.
    /// </summary>
    static void UseLightText(FrameworkElement e, bool on)
    {
        var dicts = e.Resources.MergedDictionaries;
        if (on == dicts.Count > 0)
            return;
        if (on)
            dicts.Add(_lightText ??= new ResourceDictionary { Source = new Uri("Themes/Dark.xaml", UriKind.Relative) });
        else
            dicts.Clear();
    }

    // ---------------------------------------------------------------- Thanh tiêu đề / cửa sổ (kiểu Chrome)

    void TitleBar_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton != MouseButton.Left || IsInteractiveSource(e.OriginalSource as DependencyObject))
            return;
        if (e.ClickCount == 2)
        {
            ToggleMaximize();
            return;
        }
        try { DragMove(); } catch { }
    }

    static bool IsInteractiveSource(DependencyObject? d)
    {
        while (d != null)
        {
            if (d is ButtonBase)
                return true;
            if (d is FrameworkElement fe && fe.Tag is BrowserTab)
                return true;
            d = VisualTreeHelper.GetParent(d);
        }
        return false;
    }

    void ToggleMaximize() =>
        WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;

    void UpdateMaxButton()
    {
        if (MaxButton == null)
            return;
        var max = WindowState == WindowState.Maximized;
        MaxButton.Content = max ? "\uE923" : "\uE922";
        MaxButton.ToolTip = max ? "Khôi phục" : "Phóng to";
    }

    void Min_Click(object s, RoutedEventArgs e) => WindowState = WindowState.Minimized;
    void Max_Click(object s, RoutedEventArgs e) => ToggleMaximize();
    void Close_Click(object s, RoutedEventArgs e) => CloseWindow("nút X");

    const int WM_GETMINMAXINFO = 0x0024;
    const uint MONITOR_DEFAULTTONEAREST = 2;

    [StructLayout(LayoutKind.Sequential)]
    struct POINT { public int X, Y; }

    [StructLayout(LayoutKind.Sequential)]
    struct MINMAXINFO
    {
        public POINT ptReserved, ptMaxSize, ptMaxPosition, ptMinTrackSize, ptMaxTrackSize;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct RECT { public int Left, Top, Right, Bottom; }

    [StructLayout(LayoutKind.Sequential)]
    struct MONITORINFO
    {
        public int cbSize;
        public RECT rcMonitor, rcWork;
        public int dwFlags;
    }

    [DllImport("user32.dll")]
    static extern IntPtr MonitorFromWindow(IntPtr hwnd, uint flags);

    [DllImport("user32.dll")]
    static extern bool GetMonitorInfo(IntPtr hMonitor, ref MONITORINFO lpmi);

    void HookWindowMessages()
    {
        var hwnd = new WindowInteropHelper(this).Handle;
        HwndSource.FromHwnd(hwnd)?.AddHook(WndProc);
        // Lệnh đóng gửi qua hàng đợi (chương trình khác, trình quản lý tác vụ, Windows) là lệnh đóng thật: cho đóng.
        ThreadMessageEventHandler pre = (ref MSG m, ref bool _) =>
        {
            if (m.message == 0x0010 && m.hwnd == hwnd)
                AllowClose("chương trình khác yêu cầu");
        };
        ComponentDispatcher.ThreadPreprocessMessage += pre;
        Closed += (_, _) => ComponentDispatcher.ThreadPreprocessMessage -= pre;
    }

    IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == 0x0112 && ((long)wParam & 0xFFF0) == 0xF060) // WM_SYSCOMMAND / SC_CLOSE: Alt+F4, nút đóng trên thanh tác vụ
            AllowClose("Alt+F4 / thanh tác vụ");
        if (msg == 0x0011 || msg == 0x0016) // WM_QUERYENDSESSION / WM_ENDSESSION: Windows tắt máy, đăng xuất
            AllowClose("Windows tắt máy / đăng xuất");
        if (msg == WM_GETMINMAXINFO && lParam != IntPtr.Zero)
        {
            var mmi = Marshal.PtrToStructure<MINMAXINFO>(lParam);
            var monitor = MonitorFromWindow(hwnd, MONITOR_DEFAULTTONEAREST);
            if (monitor != IntPtr.Zero)
            {
                var mi = new MONITORINFO { cbSize = Marshal.SizeOf<MONITORINFO>() };
                if (GetMonitorInfo(monitor, ref mi))
                {
                    // Cửa sổ không viền: khi phóng to chỉ chiếm vùng làm việc, không đè lên taskbar.
                    mmi.ptMaxPosition.X = mi.rcWork.Left - mi.rcMonitor.Left;
                    mmi.ptMaxPosition.Y = mi.rcWork.Top - mi.rcMonitor.Top;
                    mmi.ptMaxSize.X = mi.rcWork.Right - mi.rcWork.Left;
                    mmi.ptMaxSize.Y = mi.rcWork.Bottom - mi.rcWork.Top;
                    Marshal.StructureToPtr(mmi, lParam, true);
                    handled = true;
                }
            }
        }
        return IntPtr.Zero;
    }

    async Task ToggleReaderModeAsync()
    {
        if (Active?.Core == null) return;
        const string script = """
            (() => {
                if (window.__hdReaderActive) { location.reload(); return; }
                window.__hdReaderActive = true;
                const el = document.querySelector('article, main, [role="main"]') || document.body;
                const title = document.title || '';
                const html = el.innerHTML;
                document.head.innerHTML = `<meta charset="utf-8"><title>${title}</title><style>
                    body { background:#18181b; color:#e4e4e7; font:19px/1.75 system-ui,sans-serif; max-width:740px; margin:40px auto; padding:0 24px; }
                    img, video { max-width:100%; height:auto; border-radius:8px; }
                    a { color:#60a5fa; }
                    h1,h2,h3 { color:#fafafa; line-height:1.3; }
                </style>`;
                document.body.innerHTML = `<h1>${title}</h1>${html}`;
            })();
            """;
        try { await Active.Core.ExecuteScriptAsync(script); } catch { }
    }

    async Task SavePageOfflineAsync()
    {
        if (Active?.Core == null) return;
        try
        {
            var raw = await Active.Core.ExecuteScriptAsync("document.documentElement.outerHTML");
            var html = System.Text.Json.JsonSerializer.Deserialize<string>(raw) ?? "";
            if (string.IsNullOrWhiteSpace(html)) return;
            var dlg = new Microsoft.Win32.SaveFileDialog
            {
                Filter = "Trang web ngoại tuyến (*.html)|*.html",
                FileName = string.Join("_", (Active.Title ?? "trang-web").Split(System.IO.Path.GetInvalidFileNameChars())) + ".html"
            };
            if (dlg.ShowDialog(this) == true)
            {
                await System.IO.File.WriteAllTextAsync(dlg.FileName, html, System.Text.Encoding.UTF8);
                StatusText.Text = $"Đã lưu trang ngoại tuyến: {System.IO.Path.GetFileName(dlg.FileName)}";
            }
        }
        catch { }
    }

}
