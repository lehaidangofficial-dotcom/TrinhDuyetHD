using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;

namespace HDBrowser;

public partial class DownloadsWindow : Window
{
    static DownloadsWindow? _instance;

    public DownloadsWindow()
    {
        InitializeComponent();
        List.ItemsSource = DownloadService.Items;
        DownloadService.Items.CollectionChanged += OnItemsChanged;
        Closed += (_, _) => DownloadService.Items.CollectionChanged -= OnItemsChanged;
        UpdateEmpty();
        var videoTool = VideoDownloader.FindYtDlp() != null ? " Nút Tải video trên thanh công cụ đã sẵn sàng (yt-dlp)." : "";
        ModeText.Text = (App.Settings.UseAbDownloadManager && AbdmClient.IsInstalled
            ? "Link tải được chuyển sang AB Download Manager. Cửa sổ ẩn danh và link không chuyển được thì tải tại đây, rồi quét bằng Windows Defender."
            : "File tải về được quét bằng Windows Defender trước khi cho mở.") + videoTool;
    }

    void OnItemsChanged(object? sender, System.Collections.Specialized.NotifyCollectionChangedEventArgs e) => UpdateEmpty();

    void UpdateEmpty() => EmptyText.Visibility = DownloadService.Items.Count == 0 ? Visibility.Visible : Visibility.Collapsed;

    public static void ShowFor(Window owner)
    {
        if (_instance == null || !_instance.IsLoaded)
        {
            _instance = new DownloadsWindow { Owner = owner };
            _instance.Closed += (_, _) => _instance = null;
            _instance.Show();
        }
        else
            _instance.Activate();
    }

    void Cancel_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is DownloadItem item)
            item.CancelAction?.Invoke();
    }

    void Open_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is DownloadItem item)
            DownloadService.Open(item, this);
    }

    void Show_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is DownloadItem item)
            DownloadService.ShowInFolder(item);
    }

    void Clear_Click(object sender, RoutedEventArgs e)
    {
        foreach (var i in DownloadService.Items.Where(i => !i.Status.StartsWith("Đang")).ToList())
            DownloadService.Items.Remove(i);
    }

    void OpenFolder_Click(object sender, RoutedEventArgs e)
    {
        var explorer = System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe");
        Process.Start(new ProcessStartInfo(explorer, $"\"{DownloadService.DownloadsFolder}\"") { UseShellExecute = false });
    }
}
