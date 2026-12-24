using System.ComponentModel;
using System.Windows;

namespace HDBrowser;

public sealed class PasswordRow : INotifyPropertyChanged
{
    public required PasswordEntry Entry { get; init; }
    public string Host => Entry.Host;
    public string UserText => Entry.Username.Length > 0 ? Entry.Username : "(không có tên tài khoản)";
    bool _shown;
    public bool Shown { get => _shown; set { _shown = value; PropertyChanged?.Invoke(this, new(nameof(PasswordText))); PropertyChanged?.Invoke(this, new(nameof(ShowLabel))); } }
    public string PasswordText => Shown ? Entry.Password : new string('•', Math.Min(12, Math.Max(6, Entry.Password.Length)));
    public string ShowLabel => Shown ? "Ẩn" : "Hiện";
    public event PropertyChangedEventHandler? PropertyChanged;
}

public partial class PasswordsWindow : Window
{
    static PasswordsWindow? _instance;
    readonly MainWindow _owner;
    List<PasswordEntry> _all = [];

    public PasswordsWindow(MainWindow owner)
    {
        InitializeComponent();
        _owner = owner;
        Owner = owner;
        EnabledCheck.IsChecked = App.Settings.PasswordManagerEnabled;
        PasswordVault.Changed += OnVaultChanged;
        SyncService.StatusChanged += OnSyncChanged;
        Closed += (_, _) => { PasswordVault.Changed -= OnVaultChanged; SyncService.StatusChanged -= OnSyncChanged; };
        Loaded += async (_, _) => { Reload(); await RefreshSyncAsync(); };
    }

    public static void ShowFor(MainWindow owner)
    {
        if (_instance == null || !_instance.IsLoaded)
        {
            _instance = new PasswordsWindow(owner);
            _instance.Closed += (_, _) => _instance = null;
            _instance.Show();
        }
        else
            _instance.Activate();
    }

    void OnVaultChanged() => Dispatcher.InvokeAsync(Reload);
    void OnSyncChanged() => Dispatcher.InvokeAsync(async () => await RefreshSyncAsync());

    void Reload()
    {
        _all = PasswordVault.LoadAll().OrderBy(e => e.Host).ThenBy(e => e.Username).ToList();
        ApplyFilter();
    }

    void ApplyFilter()
    {
        var q = SearchBox.Text.Trim();
        var rows = _all.Where(e => q.Length == 0 || e.Host.Contains(q, StringComparison.OrdinalIgnoreCase) || e.Username.Contains(q, StringComparison.OrdinalIgnoreCase))
            .Select(e => new PasswordRow { Entry = e }).ToList();
        List.ItemsSource = rows;
        EmptyText.Visibility = _all.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        CountText.Text = _all.Count == 0 ? "" : q.Length == 0 ? $"{_all.Count} mật khẩu" : $"{rows.Count}/{_all.Count} mật khẩu";
    }

    void Search_Changed(object sender, System.Windows.Controls.TextChangedEventArgs e) => ApplyFilter();

    void Enabled_Click(object sender, RoutedEventArgs e)
    {
        App.Settings.PasswordManagerEnabled = EnabledCheck.IsChecked == true;
        App.Settings.Save();
    }

    void Import_Click(object sender, RoutedEventArgs e) => new ImportWindow(_owner) { Owner = this }.ShowDialog();

    static PasswordRow? Row(object sender) => (sender as FrameworkElement)?.DataContext as PasswordRow;

    void Show_Click(object sender, RoutedEventArgs e) { if (Row(sender) is { } r) r.Shown = !r.Shown; }

    void Copy_Click(object sender, RoutedEventArgs e)
    {
        if (Row(sender) is not { } r) return;
        try
        {
            Clipboard.SetText(r.Entry.Password);
            CountText.Text = "Đã chép mật khẩu. Bộ nhớ tạm sẽ được xoá sau 30 giây.";
            var pw = r.Entry.Password;
            _ = Task.Delay(30000).ContinueWith(_ => Dispatcher.Invoke(() => { try { if (Clipboard.GetText() == pw) Clipboard.Clear(); } catch { } }));
        }
        catch { }
    }

    void Delete_Click(object sender, RoutedEventArgs e)
    {
        if (Row(sender) is not { } r) return;
        if (MessageBox.Show(this, $"Xoá mật khẩu của {r.UserText} trên {r.Host}?", "Mật khẩu", MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) != MessageBoxResult.Yes)
            return;
        PasswordVault.Remove(r.Entry.Host, r.Entry.Username);
        _ = SyncService.SyncSoonAsync();
    }

    // ---------------------------------------------------------------- đồng bộ

    async Task RefreshSyncAsync()
    {
        // Chỉ hiện phần đồng bộ khi máy chủ hongdangstudio.com đã có dịch vụ đồng bộ.
        if (!await SyncService.AvailableAsync())
        {
            SyncPanel.Visibility = Visibility.Collapsed;
            return;
        }
        SyncPanel.Visibility = Visibility.Visible;
        LoginRow.Visibility = PassphraseRow.Visibility = SyncRow.Visibility = Visibility.Collapsed;
        if (!SyncService.LoggedIn)
        {
            LoginRow.Visibility = Visibility.Visible;
            SyncStatus.Text = "Đăng nhập tài khoản hongdangstudio.com (cùng tài khoản DAW Plugin Market, Trợ lý HD). Chưa có tài khoản thì đăng ký ở hongdangstudio.com.";
        }
        else if (!SyncService.Enabled)
        {
            PassphraseRow.Visibility = Visibility.Visible;
            SyncStatus.Text = $"Đã đăng nhập {SyncService.Email}. Đặt mật khẩu đồng bộ (ít nhất 8 ký tự). Dữ liệu được mã hoá bằng mật khẩu này ngay trên máy; máy chủ không đọc được. Ở máy khác nhập đúng mật khẩu này. Quên mật khẩu đồng bộ thì không lấy lại được dữ liệu trên máy chủ." +
                (SyncService.LastError.Length > 0 ? "\n" + SyncService.LastError : "");
        }
        else
        {
            SyncRow.Visibility = Visibility.Visible;
            var last = SyncService.LastSync;
            SyncStatus.Text = $"Đang đồng bộ với {SyncService.Email}. " +
                (last == default ? "Chưa đồng bộ lần nào." : $"Lần cuối: {last.ToLocalTime():HH:mm dd/MM/yyyy}.") +
                (SyncService.LastError.Length > 0 ? "\n" + SyncService.LastError : "");
        }
    }

    async void Login_Click(object sender, RoutedEventArgs e)
    {
        SyncStatus.Text = "Đang đăng nhập…";
        var err = await SyncService.LoginAsync(EmailBox.Text, AccountPassBox.Password);
        AccountPassBox.Clear();
        if (err != null) SyncStatus.Text = err;
        else await RefreshSyncAsync();
    }

    async void Passphrase_Click(object sender, RoutedEventArgs e)
    {
        SyncStatus.Text = "Đang tạo khoá và đồng bộ… (mất vài giây)";
        var err = await SyncService.SetPassphraseAsync(PassphraseBox.Password);
        PassphraseBox.Clear();
        await RefreshSyncAsync();
        if (err != null) SyncStatus.Text = err;
    }

    async void SyncNow_Click(object sender, RoutedEventArgs e)
    {
        SyncStatus.Text = "Đang đồng bộ…";
        var err = await SyncService.SyncAsync();
        await RefreshSyncAsync();
        if (err != null) SyncStatus.Text = err;
    }

    async void Logout_Click(object sender, RoutedEventArgs e)
    {
        SyncService.Logout();
        await RefreshSyncAsync();
    }
}
