using System.IO;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;

namespace HDBrowser;

public partial class ImportWindow : Window
{
    readonly List<ImportSource> _sources;
    readonly MainWindow _owner;

    public ImportWindow(MainWindow owner)
    {
        InitializeComponent();
        Owner = owner;
        _owner = owner;
        _sources = BrowserImport.FindSources();
        SourceList.ItemsSource = _sources;
        NoSourceText.Visibility = _sources.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        ImportButton.IsEnabled = _sources.Count > 0;
        if (!Edition.ImportPasswordsDirect)
        {
            PasswordsCheck.IsChecked = false;
            PasswordsCheck.Visibility = Visibility.Collapsed;
            PasswordHelpText.Text = "Mật khẩu: trong Chrome mở chrome://password-manager/settings (Cốc Cốc: coccoc://password-manager/settings), " +
                "bấm \"Xuất mật khẩu\" để lưu tệp CSV, rồi bấm \"Nhập mật khẩu từ tệp CSV\" ở đây. Nhập xong nên xoá tệp CSV vì trong đó mật khẩu không được mã hoá.";
        }
    }

    List<ImportSource> Selected()
    {
        var list = new List<ImportSource>();
        for (var i = 0; i < _sources.Count; i++)
        {
            var c = SourceList.ItemContainerGenerator.ContainerFromIndex(i) as ContentPresenter;
            var cb = c != null && VisualTreeHelperFind<CheckBox>(c) is { } b ? b : null;
            if (cb == null || cb.IsChecked == true)
                list.Add(_sources[i]);
        }
        return list;
    }

    static T? VisualTreeHelperFind<T>(DependencyObject root) where T : DependencyObject
    {
        for (var i = 0; i < System.Windows.Media.VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var ch = System.Windows.Media.VisualTreeHelper.GetChild(root, i);
            if (ch is T t) return t;
            if (VisualTreeHelperFind<T>(ch) is { } r) return r;
        }
        return null;
    }

    async void Import_Click(object sender, RoutedEventArgs e)
    {
        var bm = BookmarksCheck.IsChecked == true;
        var pw = PasswordsCheck.IsChecked == true;
        var sel = Selected();
        if (sel.Count == 0 || (!bm && !pw))
        {
            ResultText.Text = "Hãy chọn ít nhất một trình duyệt và một loại dữ liệu.";
            return;
        }
        ImportButton.IsEnabled = false;
        ResultText.Text = "Đang nhập…";
        var lines = new List<string>();
        foreach (var s in sel)
        {
            // Đọc tệp ở luồng nền; dấu trang thêm vào cài đặt trên luồng giao diện.
            var pwItems = new List<BrowserImport.ImportedLogin>();
            var unreadable = 0;
            string? err = null;
            List<BrowserImport.ImportedBookmark> bmItems = [];
            await Task.Run(() =>
            {
#if !STORE
                if (pw) pwItems = BrowserImport.ReadPasswords(s, out unreadable, out err);
#endif
                if (bm) { try { bmItems = BrowserImport.ReadBookmarks(s.ProfileDir, "Từ " + s.Browser); } catch (Exception ex) { err = (err == null ? "" : err + " ") + "Dấu trang: " + ex.Message; } }
            });
            var parts = new List<string>();
            if (bm)
            {
                var added = BrowserImport.MergeBookmarks(bmItems);
                parts.Add($"{added} dấu trang mới (thấy {bmItems.Count})");
            }
            if (pw)
            {
                var added = await Task.Run(() => BrowserImport.MergePasswords(pwItems));
                parts.Add($"{added} mật khẩu mới (đọc được {pwItems.Count}" + (unreadable > 0 ? $", {unreadable} chưa đọc được: dùng cách xuất CSV bên dưới" : "") + ")");
            }
            lines.Add($"{s.Label}: {string.Join(", ", parts)}." + (err != null ? " " + err : ""));
        }
        App.Settings.Save();
        _owner.RefreshBookmarksAll();
        ResultText.Text = string.Join("\n", lines);
        ImportButton.IsEnabled = true;
    }

    async void Csv_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new OpenFileDialog { Title = "Chọn tệp mật khẩu CSV", Filter = "Tệp CSV (*.csv)|*.csv|Mọi tệp|*.*" };
        if (dlg.ShowDialog(this) != true)
            return;
        try
        {
            var fi = new FileInfo(dlg.FileName);
            if (fi.Length > 20_000_000)
            {
                ResultText.Text = "Tệp quá lớn.";
                return;
            }
            var text = await File.ReadAllTextAsync(dlg.FileName);
            var items = BrowserImport.ReadPasswordCsv(text, out var err);
            if (err != null)
            {
                ResultText.Text = err;
                return;
            }
            var added = await Task.Run(() => BrowserImport.MergePasswords(items));
            ResultText.Text = $"Đã nhập {added} mật khẩu mới từ tệp (có {items.Count} mục). Nên xoá tệp CSV đi vì mật khẩu trong đó không được mã hoá.";
        }
        catch (Exception ex)
        {
            ResultText.Text = "Không đọc được tệp: " + ex.Message;
        }
    }

    void Close_Click(object sender, RoutedEventArgs e) => Close();
}
