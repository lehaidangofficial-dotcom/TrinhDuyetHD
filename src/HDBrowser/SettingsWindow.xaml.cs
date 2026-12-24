using System.Windows;
using Microsoft.Web.WebView2.Core;

namespace HDBrowser;

public partial class SettingsWindow : Window
{
    public SettingsWindow()
    {
        InitializeComponent();
        var s = App.Settings;
        SleepSlider.Value = Math.Round(s.SleepMinutes);
        RamSlider.Value = s.RamLimitMb;
        AdBlockCheck.IsChecked = s.AdBlockEnabled;
        ScanCheck.IsChecked = s.ScanDownloads;
        AbdmCheck.IsChecked = s.UseAbDownloadManager;
        DevExtensionsCheck.IsChecked = s.DeveloperExtensionsEnabled;
        DarkRadio.IsChecked = s.DarkTheme;
        LightRadio.IsChecked = !s.DarkTheme;
        UpdateUrlBox.Text = s.UpdateUrl;
        VersionText.Text = $"Đang dùng bản {App.VersionText}";
        if (Edition.AskTongShare)
        {
            TongSharePanel.Visibility = Visibility.Visible;
            TongShareCheck.IsChecked = s.TongShare == true;
        }
        if (!Edition.SelfUpdate)
        {
            UpdateUrlBox.Visibility = Visibility.Collapsed;
            UpdateUrlNote.Text = "Microsoft Store tự cập nhật trình duyệt khi có bản mới.";
        }
        AbdmInfo.Text = AbdmClient.IsInstalled
            ? $"Đã tìm thấy AB Download Manager ở {AbdmClient.InstallDir}. Không chạy thì trình duyệt tự mở nó; không kết nối được thì tải bằng trình duyệt."
            : "Chưa cài AB Download Manager trên máy này: file được tải bằng trình duyệt.";
        UpdateAdInfo();
        UpdateLabels();
    }

    void UpdateAdInfo() =>
        AdBlockInfo.Text = $"Đang có {AdBlocker.Shared.Count:N0} tên miền quảng cáo" +
                           (AdBlocker.Shared.ListDate > DateTime.MinValue ? $", cập nhật {AdBlocker.Shared.ListDate:dd/MM/yyyy}." : " (danh sách gốc, đang tải bản đầy đủ).");

    void UpdateLabels()
    {
        if (SleepValue == null || RamValue == null)
            return;
        SleepValue.Text = SleepSlider.Value <= 0 ? "Không ngủ" : $"{SleepSlider.Value:0} phút";
        RamValue.Text = RamSlider.Value <= 0 ? "Không giới hạn" : $"{RamSlider.Value / 1024:0.##} GB";
    }

    void SleepSlider_Changed(object s, RoutedPropertyChangedEventArgs<double> e) => UpdateLabels();
    void RamSlider_Changed(object s, RoutedPropertyChangedEventArgs<double> e) => UpdateLabels();

    async void UpdateList_Click(object sender, RoutedEventArgs e)
    {
        UpdateListButton.IsEnabled = false;
        AdBlockInfo.Text = "Đang tải EasyList và danh sách hosts…";
        var n = await AdBlocker.Shared.UpdateAsync();
        if (n < 0)
            AdBlockInfo.Text = "Không tải được danh sách (kiểm tra mạng).";
        else
            UpdateAdInfo();
        UpdateListButton.IsEnabled = true;
    }

    async void CheckUpdate_Click(object sender, RoutedEventArgs e)
    {
        await UpdateChecker.CheckInteractiveAsync(this, UpdateUrlBox.Text.Trim());
    }

    async void ClearData_Click(object sender, RoutedEventArgs e)
    {
        if (MessageBox.Show(this, "Xoá lịch sử duyệt web, cookie (sẽ phải đăng nhập lại các trang) và bộ nhớ đệm?",
                "Xoá dữ liệu", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes)
            return;
        if (Owner is MainWindow m && m.Active?.Core != null)
        {
            await m.Active.Core.Profile.ClearBrowsingDataAsync(
                CoreWebView2BrowsingDataKinds.BrowsingHistory | CoreWebView2BrowsingDataKinds.Cookies |
                CoreWebView2BrowsingDataKinds.DiskCache | CoreWebView2BrowsingDataKinds.CacheStorage |
                CoreWebView2BrowsingDataKinds.DownloadHistory);
            MessageBox.Show(this, "Đã xoá.", "Trình duyệt HD");
        }
    }

    void Save_Click(object sender, RoutedEventArgs e)
    {
        var s = App.Settings;
        s.SleepMinutes = SleepSlider.Value;
        s.RamLimitMb = (int)RamSlider.Value;
        var adChanged = s.AdBlockEnabled != (AdBlockCheck.IsChecked == true);
        s.AdBlockEnabled = AdBlockCheck.IsChecked == true;
        s.ScanDownloads = ScanCheck.IsChecked == true;
        if (Edition.AskTongShare && (s.TongShare != null || TongShareCheck.IsChecked == true))
            s.TongShare = TongShareCheck.IsChecked == true;
        s.UseAbDownloadManager = AbdmCheck.IsChecked == true;
        var devExtChanged = s.DeveloperExtensionsEnabled != (DevExtensionsCheck.IsChecked == true);
        s.DeveloperExtensionsEnabled = DevExtensionsCheck.IsChecked == true;
        var updateUrl = UpdateUrlBox.Text.Trim();
        if (!string.IsNullOrWhiteSpace(updateUrl) && !UpdateChecker.IsHttpsUrl(updateUrl))
        {
            MessageBox.Show(this, "Địa chỉ cập nhật phải để trống hoặc là URL https:// hợp lệ.", "Cài đặt",
                MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        s.UpdateUrl = updateUrl;
        var dark = DarkRadio.IsChecked == true;
        var themeChanged = dark != s.DarkTheme;
        s.DarkTheme = dark;
        s.Save();
        if (themeChanged)
            App.ApplyTheme(dark);
        if (adChanged)
            BrowserTab.AdBlockSettingChanged();
        foreach (Window w in Application.Current.Windows)
            if (w is MainWindow m)
                m.UpdateMemoryText();
        if (devExtChanged)
            MessageBox.Show(this, "Thay đổi chế độ tiện ích mở rộng sẽ có hiệu lực sau khi khởi động lại Trình duyệt HD.",
                "Cài đặt", MessageBoxButton.OK, MessageBoxImage.Information);
        DialogResult = true;
    }

    void ManageExtensions_Click(object sender, RoutedEventArgs e)
    {
        if (Owner is MainWindow m)
            ExtensionsWindow.ShowFor(m);
    }

    void Cancel_Click(object sender, RoutedEventArgs e) => DialogResult = false;
}
