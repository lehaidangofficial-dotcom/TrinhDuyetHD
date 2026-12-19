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
    readonly DispatcherTimer _memoryTimer = new() { Interval = TimeSpan.FromSeconds(4) };
    readonly string? _startUrl;
    FileStream? _incognitoLock;
    WebView2? _aiView;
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
            Environment = App.CreateEnvironment(IncognitoFolder);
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
        StartupTrace.Mark("nút AI xong");
        // Bắt đầu tạo tab ngay khi cửa sổ có HWND, không chờ vẽ xong khung hình đầu tiên.
        SourceInitialized += (s, _) => OnLoaded(s, new RoutedEventArgs());
        Closing += OnClosing;
        PreviewKeyDown += OnPreviewKeyDown;
        SourceInitialized += (_, _) => ApplyTitleBarTheme();
        SleepTimer.Tick += async (_, _) => { SaveSession(); await SleepIdleTabsAsync(); };
        _memoryTimer.Tick += (_, _) => UpdateMemoryText();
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
            Close();
            return;
        }
        if (!await RestoreSessionAsync())
            await NewTabAsync(_startUrl);
        if (App.Settings.ShowAiPanel && !IsIncognito)
            ShowAiPanel(true);
        SleepTimer.Start();
        _memoryTimer.Start();
        UpdateMemoryText();
    }

    static bool _sessionRestored;

    /// <summary>Mở lại các tab của lần trước (chỉ cửa sổ thường đầu tiên, khi không mở kèm địa chỉ).</summary>
    async Task<bool> RestoreSessionAsync()
    {
        if (IsIncognito || _startUrl != null || _sessionRestored)
            return false;
        _sessionRestored = true;
        var session = Session.Load();
        if (session == null || session.Tabs.Count == 0)
            return false;
        var active = Math.Clamp(session.Active, 0, session.Tabs.Count - 1);
        // Tab đang xem tải trước tiên, các tab khác chỉ tạo tiêu đề.
        var first = await NewTabAsync(session.Tabs[active].Url);
        for (var i = 0; i < session.Tabs.Count; i++)
        {
            if (i == active)
                continue;
            var tab = new BrowserTab(this);
            tab.InitLazy(session.Tabs[i].Url, session.Tabs[i].Title);
            var index = i < active ? Tabs.IndexOf(first) : Tabs.Count;
            Tabs.Insert(index, tab);
            tab.Changed += OnTabChanged;
            var header = BuildHeader(tab);
            _headers[tab] = header;
            TabStrip.Children.Insert(index, header);
            UpdateHeader(tab);
        }
        LayoutTabs();
        return true;
    }

    /// <summary>Ghi lại các tab đang mở (gọi định kỳ và khi đóng cửa sổ).</summary>
    public void SaveSession()
    {
        if (IsIncognito || Tabs.Count == 0)
            return;
        var s = new Session { Active = Math.Max(0, Active != null ? Tabs.IndexOf(Active) : 0) };
        foreach (var t in Tabs)
            s.Tabs.Add(new SessionTab { Url = t.IsNewTabPage ? "" : t.Url, Title = t.IsNewTabPage ? "" : t.Title });
        s.Save();
    }

    void OnClosing(object? sender, System.ComponentModel.CancelEventArgs e)
    {
        SaveSession();
        DownloadService.Added -= OnDownloadAdded;
        SleepTimer.Stop();
        _memoryTimer.Stop();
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
        }

        int? browserPid = null;
        foreach (var t in Tabs)
        {
            try { browserPid ??= (int?)t.Core?.BrowserProcessId; } catch { }
            t.Close();
        }
        Tabs.Clear();
        _aiView?.Dispose();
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

    public void CloseTab(BrowserTab tab)
    {
        var i = Tabs.IndexOf(tab);
        if (i < 0)
            return;
        if (Tabs.Count == 1)
        {
            Close();
            return;
        }
        Tabs.RemoveAt(i);
        if (_headers.Remove(tab, out var h))
            TabStrip.Children.Remove(h);
        tab.Close();
        if (Active == tab)
        {
            Active = null;
            var next = Tabs[Math.Min(i, Tabs.Count - 1)];
            _ = ActivateAsync(next);
        }
        LayoutTabs();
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

    void OnTabChanged(BrowserTab tab)
    {
        UpdateHeader(tab);
        if (tab == Active)
            UpdateToolbar();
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
            Child = grid, CornerRadius = new CornerRadius(9, 9, 0, 0), Padding = new Thickness(12, 0, 6, 0),
            Height = 36, Width = 220, Margin = new Thickness(0, 0, 2, 0), Cursor = Cursors.Hand, Tag = tab,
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
            glyph.Text = ""; // đang tải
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
        icon.Opacity = tab.IsSleeping ? 0.45 : 1;
        title.Opacity = tab.IsSleeping ? 0.6 : 1;
        sleep.Visibility = tab.IsSleeping ? Visibility.Visible : Visibility.Collapsed;
        sleep.ToolTip = tab.SavedMb > 1 ? $"Tab đang ngủ, tiết kiệm ~{tab.SavedMb:0} MB" : "Tab đang ngủ để tiết kiệm RAM";

        var showAudio = tab.PlayingAudio || tab.IsMuted || Math.Abs(tab.Volume - 1) > 0.001;
        audio.Visibility = showAudio ? Visibility.Visible : Visibility.Collapsed;
        audio.Content = tab.IsMuted ? "" : "";
        audio.ToolTip = tab.IsMuted ? "Bật tiếng tab" : "Tắt tiếng tab";
    }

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
        ReloadButton.Content = t.IsLoading ? "" : "";
        ReloadButton.ToolTip = t.IsLoading ? "Dừng tải" : "Tải lại (F5)";
        if (!AddressBox.IsKeyboardFocused)
            AddressBox.Text = t.IsNewTabPage ? "" : t.Url;
        AddressHint.Visibility = AddressBox.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        var secure = t.Url.StartsWith("https://", StringComparison.OrdinalIgnoreCase) && !t.IsNewTabPage;
        AddressIcon.Text = t.IsNewTabPage ? "" : secure ? "" : "";
        AddressIcon.ToolTip = secure ? "Kết nối bảo mật (HTTPS)" : t.IsNewTabPage ? null : "Kết nối không mã hoá";
        ShieldCount.Text = t.BlockedCount.ToString();
        ShieldIcon.SetResourceReference(TextBlock.ForegroundProperty, App.Settings.AdBlockEnabled ? "GoodBrush" : "SubTextBrush");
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

    // Dòng gợi ý ẩn ngay khi ô có chữ (kể cả khi đang gõ, dán, hay bộ gõ tiếng Việt đang soạn chữ).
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
        VolumeSlider.Value = Active.Volume * 100;
        MuteCheck.IsChecked = Active.IsMuted;
        VolumeValue.Text = $"{Active.Volume * 100:0}%";
        VolumePopup.IsOpen = true;
    }

    async void VolumeSlider_Changed(object s, RoutedPropertyChangedEventArgs<double> e)
    {
        if (VolumeValue == null)
            return;
        VolumeValue.Text = $"{e.NewValue:0}%";
        if (Active != null && VolumePopup.IsOpen)
            await Active.SetVolumeAsync(e.NewValue / 100);
    }

    void MuteCheck_Click(object s, RoutedEventArgs e) => Active?.SetMuted(MuteCheck.IsChecked == true);

    void Shield_Click(object s, RoutedEventArgs e)
    {
        var m = new ContextMenu { PlacementTarget = ShieldButton, Placement = PlacementMode.Bottom };
        var count = Active?.BlockedCount ?? 0;
        m.Items.Add(new MenuItem { Header = $"Đã chặn {count} quảng cáo / theo dõi trên trang này", IsEnabled = false, Icon = new TextBlock { Text = "" } });
        m.Items.Add(new MenuItem
        {
            Header = $"Danh sách chặn: {AdBlocker.Shared.Count:N0} tên miền" +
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
            StatusText.Text = "Đang tải EasyList và danh sách hosts…";
            var n = await AdBlocker.Shared.UpdateAsync();
            StatusText.Text = n > 0 ? $"Đã cập nhật danh sách chặn: {n:N0} tên miền." : "Không tải được danh sách chặn (kiểm tra mạng).";
        }));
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
        m.Items.Add(Item("Tải xuống", "", () => DownloadsWindow.ShowFor(this), "Ctrl+J"));
        m.Items.Add(Item(AiColumn.Width.Value > 0 ? "Ẩn thanh AI" : "Hiện thanh AI", "", () => ShowAiPanel(AiColumn.Width.Value <= 0), "Ctrl+Shift+A"));
        m.Items.Add(Item("Cho mọi tab nền ngủ ngay", "", async () =>
        {
            foreach (var t in Tabs.Where(t => !t.IsActive).ToList())
                await t.SleepAsync(true);
            UpdateMemoryText();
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
            "Chặn quảng cáo, tab tự ngủ tiết kiệm RAM, quét file tải về bằng Windows Defender.",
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
    public string AiService => _aiService;

    public void ShowAiPanel(bool show)
    {
        if (show)
        {
            SplitterColumn.Width = new GridLength(5);
            AiColumn.Width = new GridLength(Math.Clamp(App.Settings.AiPanelWidth, 300, 900));
            AiPanel.Visibility = Visibility.Visible;
            if (_aiView == null)
                _ = CreateAiViewAsync();
        }
        else
        {
            SplitterColumn.Width = new GridLength(0);
            AiColumn.Width = new GridLength(0);
            AiPanel.Visibility = Visibility.Collapsed;
        }
        AiButton.SetResourceReference(ForegroundProperty, show ? "AccentBrush" : "TextBrush");
        if (!IsIncognito)
        {
            App.Settings.ShowAiPanel = show;
            App.Settings.Save();
        }
    }

    public Task? AiReady { get; private set; }

    Task CreateAiViewAsync()
    {
        _aiView = new WebView2 { DefaultBackgroundColor = System.Drawing.Color.Transparent };
        AiHost.Children.Add(_aiView);
        AiReady = InitAiAsync(_aiView);
        return AiReady;
    }

    async Task InitAiAsync(WebView2 view)
    {
        await view.EnsureCoreWebView2Async(await Environment);
        var core = view.CoreWebView2;
        core.Settings.IsStatusBarEnabled = false;
        core.Settings.IsReputationCheckingRequired = true;
        core.Settings.AreHostObjectsAllowed = false;
        core.NewWindowRequested += (_, e) =>
        {
            if (!e.IsUserInitiated || !Uri.TryCreate(e.Uri, UriKind.Absolute, out var u) || u.Scheme is not ("http" or "https"))
            {
                e.Handled = true;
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
        core.NavigationCompleted += (_, _) => AiHint.Visibility = Visibility.Collapsed;
        DownloadService.Attach(core, IsIncognito);
        SelectAiService(_aiService);
    }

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
        if (_aiView?.CoreWebView2 != null)
        {
            AiHint.Visibility = Visibility.Visible;
            _aiView.CoreWebView2.Navigate(match.Url);
        }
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
        UpdateMemoryText();
    }

    public void UpdateMemoryText()
    {
        var total = Memory.TotalMb();
        var sleeping = Tabs.Count(t => t.IsSleeping);
        var saved = Tabs.Sum(t => t.SavedMb);
        var text = $"RAM {total:0} MB";
        if (sleeping > 0)
            text += $" · {sleeping} tab đang ngủ · tiết kiệm ~{saved:0} MB";
        if (App.Settings.RamLimitMb > 0)
            text += $" · giới hạn {App.Settings.RamLimitMb} MB";
        MemoryText.Text = text;
    }

    // ---------------------------------------------------------------- Phím tắt, toàn màn hình, giao diện

    void OnPreviewKeyDown(object sender, KeyEventArgs e)
    {
        var ctrl = Keyboard.Modifiers.HasFlag(ModifierKeys.Control);
        var shift = Keyboard.Modifiers.HasFlag(ModifierKeys.Shift);
        var alt = Keyboard.Modifiers.HasFlag(ModifierKeys.Alt);
        var key = e.Key == Key.System ? e.SystemKey : e.Key;
        var handled = true;
        if (ctrl && shift && key == Key.N) new MainWindow(true).Show();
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
            WindowStyle = _styleBeforeFullScreen;
            WindowState = _stateBeforeFullScreen;
        }
    }

    public void OnThemeChanged()
    {
        ApplyTitleBarTheme();
        BuildAiServiceButtons();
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
            Background = new SolidColorBrush(Color.FromRgb(0x2A, 0x1F, 0x45));
    }
}
