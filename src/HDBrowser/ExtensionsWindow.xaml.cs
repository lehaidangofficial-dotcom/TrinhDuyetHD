using System.Collections.ObjectModel;
using System.IO;
using System.Text.Json;
using System.Windows;
using Microsoft.Web.WebView2.Core;
using Microsoft.Win32;

namespace HDBrowser;

public sealed class ExtensionEntry
{
    public required CoreWebView2BrowserExtension Extension { get; init; }
    public string Name => string.IsNullOrWhiteSpace(Extension.Name) ? Extension.Id : Extension.Name;
    public string StatusLine => $"{(Extension.IsEnabled ? "Đang bật" : "Đang tắt")} · ID: {Extension.Id}";
    public string ToggleLabel => Extension.IsEnabled ? "Tắt" : "Bật";
}

public partial class ExtensionsWindow : Window
{
    static ExtensionsWindow? _instance;
    readonly ObservableCollection<ExtensionEntry> _items = [];
    readonly MainWindow _owner;

    public ExtensionsWindow(MainWindow owner)
    {
        InitializeComponent();
        _owner = owner;
        Owner = owner;
        List.ItemsSource = _items;
        DevModeCheck.IsChecked = App.Settings.DeveloperExtensionsEnabled;
        Loaded += async (_, _) => await RefreshAsync();
    }

    public static void ShowFor(MainWindow owner)
    {
        if (_instance == null || !_instance.IsLoaded || _instance.Owner != owner)
        {
            if (_instance != null && _instance.IsLoaded)
                _instance.Close();
            _instance = new ExtensionsWindow(owner);
            _instance.Closed += (_, _) => _instance = null;
            _instance.Show();
        }
        else
            _instance.Activate();
    }

    CoreWebView2Profile? GetProfile() => _owner.Active?.Core?.Profile;

    void UpdateHeaderState()
    {
        if (_owner.IsIncognito)
        {
            DevModeCheck.IsEnabled = false;
            AddButton.IsEnabled = false;
            RefreshButton.IsEnabled = false;
            StatusText.Text = "Cửa sổ ẩn danh không hỗ trợ tiện ích mở rộng. Hãy mở cửa sổ thường để cài đặt hoặc quản lý.";
            return;
        }

        if (!App.ExtensionsRuntimeActive)
        {
            AddButton.IsEnabled = false;
            RefreshButton.IsEnabled = false;
            StatusText.Text = App.Settings.DeveloperExtensionsEnabled
                ? "Chế độ nhà phát triển đã được bật trong cài đặt. Hãy khởi động lại Trình duyệt HD để áp dụng."
                : "Chế độ nhà phát triển đang tắt. Đánh dấu ô phía trên rồi khởi động lại Trình duyệt HD để cài tiện ích.";
            return;
        }

        var profile = GetProfile();
        AddButton.IsEnabled = profile != null;
        RefreshButton.IsEnabled = profile != null;
        if (!App.Settings.DeveloperExtensionsEnabled)
            StatusText.Text = "Bạn đã tắt chế độ nhà phát triển. Thay đổi sẽ có hiệu lực sau khi khởi động lại Trình duyệt HD.";
        else if (profile == null)
            StatusText.Text = "Chưa có tab web sẵn sàng. Hãy mở một tab rồi bấm Làm mới.";
        else
            StatusText.Text = $"Sẵn sàng cài tiện ích chưa đóng gói ({_items.Count} tiện ích đã cài).";
    }

    async Task RefreshAsync()
    {
        _items.Clear();
        UpdateHeaderState();
        if (_owner.IsIncognito || !App.ExtensionsRuntimeActive)
        {
            EmptyText.Visibility = Visibility.Visible;
            return;
        }
        var profile = GetProfile();
        if (profile == null)
        {
            EmptyText.Visibility = Visibility.Visible;
            return;
        }

        try
        {
            var list = await profile.GetBrowserExtensionsAsync();
            foreach (var ext in list.OrderBy(x => x.Name, StringComparer.OrdinalIgnoreCase))
                _items.Add(new ExtensionEntry { Extension = ext });
            EmptyText.Visibility = _items.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
            UpdateHeaderState();
        }
        catch (Exception ex)
        {
            EmptyText.Visibility = Visibility.Visible;
            StatusText.Text = "Không đọc được danh sách tiện ích: " + ex.Message;
        }
    }

    void DevMode_Click(object sender, RoutedEventArgs e)
    {
        App.Settings.DeveloperExtensionsEnabled = DevModeCheck.IsChecked == true;
        App.Settings.Save();
        UpdateHeaderState();
    }

    async void Refresh_Click(object sender, RoutedEventArgs e) => await RefreshAsync();

    async void Add_Click(object sender, RoutedEventArgs e)
    {
        if (_owner.IsIncognito || !App.ExtensionsRuntimeActive)
        {
            UpdateHeaderState();
            return;
        }
        var profile = GetProfile();
        if (profile == null)
        {
            UpdateHeaderState();
            return;
        }

        var dlg = new OpenFolderDialog
        {
            Title = "Chọn thư mục tiện ích mở rộng (chứa manifest.json)",
            Multiselect = false,
        };
        if (dlg.ShowDialog(this) != true)
            return;

        var folder = dlg.FolderName;
        if (!ValidateExtensionFolder(folder, out var name, out var version, out var permissionsSummary, out var error))
        {
            MessageBox.Show(this, error, "Không thể cài tiện ích", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        var permsText = string.IsNullOrWhiteSpace(permissionsSummary)
            ? "(không khai báo quyền đặc biệt)"
            : permissionsSummary;

        var confirm = MessageBox.Show(this,
            $"Sắp cài tiện ích nhà phát triển:\n\n" +
            $"• Tên: {name}\n" +
            $"• Phiên bản: {version}\n" +
            $"• Thư mục: {folder}\n" +
            $"• Quyền: {permsText}\n\n" +
            "Tiện ích chưa đóng gói có thể đọc và thay đổi nội dung trang web bạn mở. Chỉ cài nếu bạn tin tưởng mã nguồn này. Tiếp tục cài?",
            "Xác nhận cài tiện ích", MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No);
        if (confirm != MessageBoxResult.Yes)
            return;

        try
        {
            AddButton.IsEnabled = false;
            StatusText.Text = "Đang cài tiện ích…";
            await profile.AddBrowserExtensionAsync(folder);
            await RefreshAsync();
            StatusText.Text = $"Đã cài tiện ích \"{name}\".";
        }
        catch (Exception ex)
        {
            StatusText.Text = "Cài tiện ích thất bại.";
            MessageBox.Show(this,
                "WebView2 không cài được tiện ích này:\n\n" + ex.Message +
                "\n\nHãy kiểm tra tệp manifest.json hợp lệ (Manifest V2/V3) và thư mục có đủ tài nguyên khai báo.",
                "Lỗi cài tiện ích", MessageBoxButton.OK, MessageBoxImage.Error);
        }
        finally
        {
            UpdateHeaderState();
        }
    }

    async void Toggle_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is not ExtensionEntry entry)
            return;
        try
        {
            await entry.Extension.EnableAsync(!entry.Extension.IsEnabled);
            await RefreshAsync();
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, "Không đổi được trạng thái tiện ích: " + ex.Message,
                "Tiện ích mở rộng", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    async void Remove_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is not ExtensionEntry entry)
            return;
        var ok = MessageBox.Show(this,
            $"Gỡ tiện ích \"{entry.Name}\" khỏi Trình duyệt HD?",
            "Gỡ tiện ích", MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No);
        if (ok != MessageBoxResult.Yes)
            return;
        try
        {
            await entry.Extension.RemoveAsync();
            await RefreshAsync();
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, "Không gỡ được tiện ích: " + ex.Message,
                "Tiện ích mở rộng", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    static bool ValidateExtensionFolder(
        string folder,
        out string name,
        out string version,
        out string permissionsSummary,
        out string error)
    {
        name = "";
        version = "";
        permissionsSummary = "";
        error = "";

        try
        {
            if (string.IsNullOrWhiteSpace(folder) || !Directory.Exists(folder))
            {
                error = "Thư mục tiện ích không tồn tại.";
                return false;
            }
            if ((File.GetAttributes(folder) & FileAttributes.ReparsePoint) != 0)
            {
                error = "Vì lý do an toàn, không hỗ trợ chọn thư mục là liên kết tượng trưng (symlink/junction).";
                return false;
            }

            var manifestPath = Path.Combine(folder, "manifest.json");
            if (!File.Exists(manifestPath))
            {
                error = "Không tìm thấy tệp manifest.json trong thư mục đã chọn.\n\nHãy chọn đúng thư mục gốc của tiện ích Chromium/Edge.";
                return false;
            }
            if ((File.GetAttributes(manifestPath) & FileAttributes.ReparsePoint) != 0)
            {
                error = "Tệp manifest.json không hợp lệ (là liên kết tượng trưng).";
                return false;
            }
            var fi = new FileInfo(manifestPath);
            if (fi.Length > 1_048_576)
            {
                error = "Tệp manifest.json quá lớn (vượt quá 1 MB).";
                return false;
            }

            using var doc = JsonDocument.Parse(File.ReadAllText(manifestPath));
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                error = "Nội dung manifest.json phải là đối tượng JSON.";
                return false;
            }

            if (!root.TryGetProperty("manifest_version", out var mv) || mv.ValueKind != JsonValueKind.Number ||
                !mv.TryGetInt32(out var mvNum) || mvNum is not (2 or 3))
            {
                error = "manifest.json phải có manifest_version là 2 hoặc 3.";
                return false;
            }

            name = root.TryGetProperty("name", out var n) && n.ValueKind == JsonValueKind.String
                ? n.GetString()?.Trim() ?? ""
                : "";
            if (string.IsNullOrEmpty(name))
                name = Path.GetFileName(folder);
            if (name.Length > 120)
                name = name[..120] + "…";

            version = root.TryGetProperty("version", out var v) && v.ValueKind == JsonValueKind.String
                ? v.GetString()?.Trim() ?? "không rõ"
                : "không rõ";

            var perms = new List<string>();
            if (root.TryGetProperty("permissions", out var pArr) && pArr.ValueKind == JsonValueKind.Array)
                foreach (var p in pArr.EnumerateArray())
                    if (p.ValueKind == JsonValueKind.String && p.GetString() is { Length: > 0 } ps)
                        perms.Add(ps);
            if (root.TryGetProperty("host_permissions", out var hpArr) && hpArr.ValueKind == JsonValueKind.Array)
                foreach (var p in hpArr.EnumerateArray())
                    if (p.ValueKind == JsonValueKind.String && p.GetString() is { Length: > 0 } ps)
                        perms.Add(ps);

            if (perms.Count > 0)
            {
                var shown = perms.Take(8).ToList();
                permissionsSummary = string.Join(", ", shown) + (perms.Count > 8 ? $" (+{perms.Count - 8} quyền khác)" : "");
            }
            return true;
        }
        catch (Exception ex)
        {
            error = "Không đọc được manifest.json: " + ex.Message;
            return false;
        }
    }
}
