using System.IO;
using System.Windows;
using Microsoft.Web.WebView2.Core;

namespace HDBrowser;

public partial class App : Application
{
    public static AppSettings Settings { get; private set; } = new();

    public App()
    {
        StartupTrace.Mark("App() – .NET đã chạy");
        // Ghi lại các hàm được biên dịch lúc mở app để lần sau biên dịch song song trên nhiều lõi (mở nhanh hơn).
        try
        {
            Directory.CreateDirectory(AppSettings.DataDir);
            System.Runtime.ProfileOptimization.SetProfileRoot(AppSettings.DataDir);
            System.Runtime.ProfileOptimization.StartProfile("startup.jitprofile");
        }
        catch
        {
        }
    }
    public static Version Version => typeof(App).Assembly.GetName().Version ?? new Version(1, 0);
    public static string VersionText => $"{Version.Major}.{Version.Minor}.{Version.Build}";

    /// <summary>Môi trường WebView2 dùng chung cho mọi cửa sổ thường (hồ sơ lưu lâu dài).</summary>
    static Task<CoreWebView2Environment>? _env;

    public static string ProfileDir => Path.Combine(AppSettings.DataDir, "Profile");
    public static string NewTabFolder => Path.Combine(AppContext.BaseDirectory, "Assets", "newtab");
    // Tên miền ảo cho trang tab mới. Dùng ".example" (tên dành riêng): tên ".local" làm Windows dò
    // mDNS, trễ ~2 giây mỗi lần mở tab mới. "hd.local" chỉ còn giữ để chuyển lối tắt cũ sang.
    public const string NewTabHost = "hd.example";
    public const string OldNewTabHost = "hd.local";
    public const string NewTabUrl = "https://hd.example/newtab.html";

    public static bool ExtensionsRuntimeActive { get; private set; }

    public static Task<CoreWebView2Environment> SharedEnvironment =>
        _env ??= CreateSharedEnvironment();

    static Task<CoreWebView2Environment> CreateSharedEnvironment()
    {
        ExtensionsRuntimeActive = Settings.DeveloperExtensionsEnabled;
        return CreateEnvironment(ProfileDir, ExtensionsRuntimeActive);
    }

    public static Task<CoreWebView2Environment> CreateEnvironment(string userDataFolder, bool enableExtensions = false)
    {
        Directory.CreateDirectory(userDataFolder);
        var options = new CoreWebView2EnvironmentOptions
        {
            Language = "vi",
            AreBrowserExtensionsEnabled = enableExtensions,
            AdditionalBrowserArguments =
                "--enable-quic --enable-gpu-rasterization --enable-zero-copy --ignore-gpu-blocklist " +
                // Cho phép video tự phát khi mở tab mới (kể cả khi đã lọc quảng cáo, không còn quảng cáo mở màn).
                "--autoplay-policy=no-user-gesture-required " +
                // Đừng giữ trang cũ trong bộ nhớ đệm tiến/lùi; giới hạn cache đĩa để đỡ chỗ.
                // KHÔNG giới hạn bộ nhớ JavaScript (trước đây 384 MB): trang nặng như Claude, Gemini chạm trần
                // thì giật liên tục rồi sập (khách thấy bị văng, cửa sổ đơ). Tab nền đã có chế độ ngủ để đỡ RAM.
                "--disable-features=BackForwardCache --disk-cache-size=134217728 " +
                "--force-webrtc-ip-handling-policy=disable_non_proxied_udp --disable-background-networking",
        };
        return CoreWebView2Environment.CreateAsync(null, userDataFolder, options);
    }

    public static void ApplyTheme(bool dark)
    {
        var dicts = Current.Resources.MergedDictionaries;
        dicts[0] = new ResourceDictionary
        {
            Source = new Uri(dark ? "Themes/Dark.xaml" : "Themes/Light.xaml", UriKind.Relative),
        };
        foreach (Window w in Current.Windows)
            if (w is MainWindow m)
                m.OnThemeChanged();
    }

    /// <summary>App đang thoát hẳn (cập nhật, tự kiểm xong): cho mọi cửa sổ đóng.</summary>
    public static bool Quitting { get; private set; }

    public static void Quit(int code = 0)
    {
        Quitting = true;
        Current.Shutdown(code);
    }

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        StartupTrace.Mark("OnStartup");
        // Lỗi không lường trước: ghi vào nhật ký trên máy; lỗi ở giao diện thì giữ app chạy tiếp thay vì tắt hẳn.
        DispatcherUnhandledException += (_, ev) =>
        {
            CrashLog.Write("giao diện", ev.Exception);
            ev.Handled = true;
        };
        AppDomain.CurrentDomain.UnhandledException += (_, ev) => CrashLog.Write("nặng" + (ev.IsTerminating ? " (app tắt)" : ""), ev.ExceptionObject as Exception);
        TaskScheduler.UnobservedTaskException += (_, ev) =>
        {
            CrashLog.Write("tác vụ nền", ev.Exception);
            ev.SetObserved();
        };
        Settings = AppSettings.Load();
        if (Edition.IsStore)
        {
            // Lỗi bất ngờ của một thao tác không được làm tắt cả trình duyệt (quy định 10.4.2 của Store).
            DispatcherUnhandledException += (_, ex) => ex.Handled = Current.MainWindow?.IsLoaded == true;
        }
        StartupTrace.Mark("đọc cài đặt xong");
        // Khởi động WebView2 ngay từ đầu, song song với việc dựng cửa sổ (sau khi đọc cài đặt).
        if (!e.Args.Contains("--incognito"))
            _ = SharedEnvironment;
        if (!Settings.DarkTheme)
            ApplyTheme(false);
        AdBlocker.Shared.StartInBackground();
        WebFilter.StartInBackground();
        _ = Task.Run(Session.DeleteOld); // không mở lại tab cũ: xoá tệp phiên của bản cũ
        _ = Task.Run(Incognito.CleanLeftovers);

        // Chỉ kiểm tra WebView2 Runtime khi tạo môi trường thất bại (đỡ tốn thời gian lúc mở app).
        if (_env != null && _env.IsFaulted && CoreWebView2RuntimeMissing())
        {
            MessageBox.Show(
                "Máy chưa có Microsoft Edge WebView2 Runtime, trình duyệt HD cần nó để hiển thị trang web.\n\n" +
                "Tải miễn phí tại: https://developer.microsoft.com/microsoft-edge/webview2/",
                "Trình duyệt HD", MessageBoxButton.OK, MessageBoxImage.Error);
            Shutdown(1);
            return;
        }

        var args = e.Args;
        var selfTest = Array.IndexOf(args, "--self-test");
        var incognito = args.Contains("--incognito");
        var url = args.FirstOrDefault(a => !a.StartsWith("--") && (selfTest < 0 || a != args.ElementAtOrDefault(selfTest + 1)));

        var w = new MainWindow(incognito, url);
        StartupTrace.Mark("tạo cửa sổ xong");
        w.Show();
        StartupTrace.Mark("hiện cửa sổ xong");
        if (selfTest >= 0)
        {
            var outDir = args.ElementAtOrDefault(selfTest + 1) ?? Path.Combine(AppSettings.DataDir, "selftest");
            _ = new SelfTest(w, outDir).RunAsync();
        }
        else
        {
            if (Edition.SelfUpdate)
                _ = UpdateChecker.AutoCheckAsync(w);
            if (Edition.Sync)
                SyncService.StartBackground();
        }
    }

    static bool CoreWebView2RuntimeMissing()
    {
        try
        {
            return string.IsNullOrEmpty(CoreWebView2Environment.GetAvailableBrowserVersionString());
        }
        catch
        {
            return true;
        }
    }

    protected override void OnExit(ExitEventArgs e)
    {
        Settings.Save();
        base.OnExit(e);
    }
}
