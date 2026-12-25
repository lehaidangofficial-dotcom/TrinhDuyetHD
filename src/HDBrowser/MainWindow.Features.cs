using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Threading;

namespace HDBrowser;

// Dấu trang có thư mục, bộ gõ tiếng Việt, dịch trang, hỏi lưu mật khẩu, tiện ích Chrome Web Store.
public partial class MainWindow
{
    // ---------------------------------------------------------------- Dấu trang

    void ToggleBookmark()
    {
        if (Active == null || string.IsNullOrWhiteSpace(Active.Url) || Active.Url == "about:blank")
            return;
        // Chỉ xét dấu trang nằm thẳng trên thanh; dấu trang nhập trong thư mục không bị xoá nhầm.
        var existing = App.Settings.Bookmarks.FirstOrDefault(b => b.Url == Active.Url && string.IsNullOrEmpty(b.Folder));
        if (existing != null)
        {
            RemoveBookmarks(b => b == existing);
            StatusText.Text = "Đã xóa khỏi dấu trang.";
        }
        else
        {
            App.Settings.Bookmarks.Add(new BookmarkEntry
            {
                Title = string.IsNullOrWhiteSpace(Active.Title) ? Active.Url : Active.Title,
                Url = Active.Url,
                Added = DateTime.UtcNow,
            });
            StatusText.Text = "Đã lưu vào thanh dấu trang.";
        }
        App.Settings.Save();
        RefreshBookmarksAll();
        _ = SyncService.SyncSoonAsync();
    }

    /// <summary>Xoá dấu trang và ghi lại để máy khác (đồng bộ) cũng xoá theo.</summary>
    public static void RemoveBookmarks(Predicate<BookmarkEntry> match)
    {
        var now = DateTime.UtcNow;
        foreach (var b in App.Settings.Bookmarks.Where(b => match(b)).ToList())
        {
            App.Settings.Bookmarks.Remove(b);
            App.Settings.BookmarkDeleted.RemoveAll(t => t.Folder == b.Folder && t.Url == b.Url);
            App.Settings.BookmarkDeleted.Add(new BookmarkTombstone { Folder = b.Folder, Url = b.Url, DeletedAt = now });
        }
        App.Settings.BookmarkDeleted.RemoveAll(t => t.DeletedAt < now.AddDays(-180));
    }

    /// <summary>Vẽ lại thanh dấu trang ở mọi cửa sổ (sau khi nhập hoặc đồng bộ).</summary>
    public void RefreshBookmarksAll()
    {
        foreach (Window win in Application.Current.Windows)
            if (win is MainWindow m)
                m.RenderBookmarks();
    }

    Button BarButton(string text, string tip)
    {
        var b = new Button
        {
            Content = text.Length > 26 ? text[..26] + "…" : text,
            ToolTip = tip,
            Margin = new Thickness(0, 0, 4, 0),
            Padding = new Thickness(8, 0, 8, 0),
            Style = (Style)FindResource("IconButton"),
            Width = double.NaN,
            Height = 26,
            FontFamily = (System.Windows.Media.FontFamily)FindResource("UiFont"),
            FontSize = 12,
        };
        return b;
    }

    public void RenderBookmarks()
    {
        BookmarkBar.Children.Clear();
        var all = App.Settings.Bookmarks;
        BookmarkBarBorder.Visibility = all.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        foreach (var bm in all.Where(b => string.IsNullOrEmpty(b.Folder)).ToList())
        {
            var btn = BarButton(bm.Title, $"{bm.Title}\n{bm.Url}\n(Chuột phải để xóa)");
            btn.Click += (_, _) => Active?.Navigate(bm.Url);
            btn.MouseRightButtonUp += (_, _) =>
            {
                RemoveBookmarks(b => b == bm);
                App.Settings.Save();
                RefreshBookmarksAll();
                _ = SyncService.SyncSoonAsync();
            };
            BookmarkBar.Children.Add(btn);
        }
        foreach (var top in all.Where(b => !string.IsNullOrEmpty(b.Folder)).Select(b => b.Folder.Split('/')[0]).Distinct().ToList())
        {
            var btn = BarButton("\U0001F4C1 " + top, top);
            btn.Tag = "folder:" + top;
            btn.Click += (_, _) =>
            {
                var menu = new ContextMenu { PlacementTarget = btn, Placement = PlacementMode.Bottom };
                FillFolderMenu(menu.Items, top);
                menu.Items.Add(new Separator());
                var del = new MenuItem { Header = $"Xóa thư mục \"{top}\"" };
                del.Click += (_, _) =>
                {
                    var n = App.Settings.Bookmarks.Count(b => b.Folder == top || b.Folder.StartsWith(top + "/"));
                    if (MessageBox.Show(this, $"Xóa thư mục \"{top}\" và {n} dấu trang trong đó?", "Dấu trang", MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) != MessageBoxResult.Yes)
                        return;
                    RemoveBookmarks(b => b.Folder == top || b.Folder.StartsWith(top + "/"));
                    App.Settings.Save();
                    RefreshBookmarksAll();
                    _ = SyncService.SyncSoonAsync();
                };
                menu.Items.Add(del);
                menu.IsOpen = true;
            };
            BookmarkBar.Children.Add(btn);
        }
    }

    void FillFolderMenu(ItemCollection items, string folder)
    {
        var all = App.Settings.Bookmarks;
        var subs = all.Where(b => b.Folder.StartsWith(folder + "/"))
            .Select(b => b.Folder[(folder.Length + 1)..].Split('/')[0]).Distinct().ToList();
        foreach (var sub in subs)
        {
            var path = folder + "/" + sub;
            var mi = new MenuItem { Header = "\U0001F4C1 " + sub };
            mi.Items.Add(new MenuItem { Header = "…" }); // để menu con có mũi tên; điền khi mở
            mi.SubmenuOpened += (_, e) =>
            {
                if (e.OriginalSource != mi) return;
                mi.Items.Clear();
                FillFolderMenu(mi.Items, path);
            };
            items.Add(mi);
        }
        var marks = all.Where(b => b.Folder == folder).ToList();
        foreach (var bm in marks.Take(500))
        {
            var title = bm.Title.Length > 60 ? bm.Title[..60] + "…" : bm.Title;
            var mi = new MenuItem { Header = title, ToolTip = bm.Url };
            mi.Click += (_, _) => Active?.Navigate(bm.Url);
            items.Add(mi);
        }
        if (marks.Count > 500)
            items.Add(new MenuItem { Header = $"(còn {marks.Count - 500} dấu trang nữa)", IsEnabled = false });
        if (subs.Count == 0 && marks.Count == 0)
            items.Add(new MenuItem { Header = "(trống)", IsEnabled = false });
    }

    // ---------------------------------------------------------------- Bộ gõ tiếng Việt

    void UpdateVnButton()
    {
        var on = App.Settings.VnTypingOn;
        VnButtonText.Text = on ? "V" : "E";
        VnButtonText.SetResourceReference(TextBlock.ForegroundProperty, on ? "AccentBrush" : "SubTextBrush");
        VnButton.ToolTip = (on ? $"Đang gõ tiếng Việt ({(App.Settings.VnTypingMethod == "vni" ? "VNI" : "Telex")})" : "Đang gõ tiếng Anh") +
            ". Bấm để bật/tắt" + (App.Settings.VnTypingUsed ? " (hoặc Ctrl+Shift)" : "") + ", chuột phải để chọn kiểu gõ.";
    }

    public void ToggleVietTyping(bool fromShortcut = false)
    {
        if (fromShortcut && !App.Settings.VnTypingUsed)
            return; // chưa từng bật bộ gõ HD: Ctrl+Shift là của Unikey/EVKey, đừng đụng vào
        App.Settings.VnTypingOn = !App.Settings.VnTypingOn;
        if (App.Settings.VnTypingOn) App.Settings.VnTypingUsed = true;
        App.Settings.Save();
        _ = ApplyVietTypingEverywhereAsync();
        StatusText.Text = App.Settings.VnTypingOn ? "Bộ gõ tiếng Việt: bật" : "Bộ gõ tiếng Việt: tắt";
    }

    public static async Task ApplyVietTypingEverywhereAsync()
    {
        foreach (Window win in Application.Current.Windows)
            if (win is MainWindow m)
            {
                m.UpdateVnButton();
                foreach (var t in m.Tabs.ToList())
                    await t.ApplyVietTypingAsync();
            }
    }

    void Vn_Click(object sender, RoutedEventArgs e) => ToggleVietTyping();

    void Vn_RightClick(object sender, System.Windows.Input.MouseButtonEventArgs e)
    {
        e.Handled = true;
        var m = new ContextMenu { PlacementTarget = VnButton, Placement = PlacementMode.Bottom };
        MenuItem Opt(string header, bool check, Action act)
        {
            var mi = new MenuItem { Header = header, IsCheckable = true, IsChecked = check };
            mi.Click += (_, _) => { act(); App.Settings.Save(); _ = ApplyVietTypingEverywhereAsync(); };
            return mi;
        }
        m.Items.Add(Opt("Bật gõ tiếng Việt", App.Settings.VnTypingOn, () =>
        {
            App.Settings.VnTypingOn = !App.Settings.VnTypingOn;
            if (App.Settings.VnTypingOn) App.Settings.VnTypingUsed = true;
        }));
        m.Items.Add(new Separator());
        m.Items.Add(Opt("Kiểu gõ Telex (aa → â, s → sắc)", App.Settings.VnTypingMethod != "vni", () => { App.Settings.VnTypingMethod = "telex"; App.Settings.VnTypingOn = true; App.Settings.VnTypingUsed = true; }));
        m.Items.Add(Opt("Kiểu gõ VNI (a6 → â, 1 → sắc)", App.Settings.VnTypingMethod == "vni", () => { App.Settings.VnTypingMethod = "vni"; App.Settings.VnTypingOn = true; App.Settings.VnTypingUsed = true; }));
        m.Items.Add(new Separator());
        m.Items.Add(Opt("Đặt dấu kiểu mới (hoà, thuỷ)", App.Settings.VnToneNewStyle, () => App.Settings.VnToneNewStyle = !App.Settings.VnToneNewStyle));
        m.Items.Add(new MenuItem
        {
            Header = "Nếu máy đang bật Unikey/EVKey, hãy tắt một trong hai để không bị gõ chồng dấu.",
            IsEnabled = false,
        });
        m.IsOpen = true;
    }

    // ---------------------------------------------------------------- Dịch trang

    void Translate_Click(object sender, RoutedEventArgs e) => ToggleTranslate();

    public void ToggleTranslate()
    {
        var t = Active;
        if (t == null || t.IsNewTabPage)
            return;
        var url = !string.IsNullOrWhiteSpace(t.Core?.Source) ? t.Core!.Source : t.Url;
        if (PageTranslate.IsTranslated(url))
        {
            if (PageTranslate.ToOriginal(url) is { } orig)
                t.Navigate(orig);
            return;
        }
        var tr = PageTranslate.ToTranslated(url);
        if (tr == null)
        {
            StatusText.Text = "Trang này không dịch được (trang nội bộ hoặc địa chỉ IP).";
            return;
        }
        StatusText.Text = "Đang dịch trang sang tiếng Việt (Google Dịch)…";
        t.Navigate(tr);
    }

    void UpdateTranslateButton(BrowserTab t)
    {
        var translated = PageTranslate.IsTranslated(t.Url);
        var web = !t.IsNewTabPage && (t.Url.StartsWith("http://", StringComparison.OrdinalIgnoreCase) || t.Url.StartsWith("https://", StringComparison.OrdinalIgnoreCase));
        TranslateButton.IsEnabled = web;
        var foreign = web && !translated && t.PageLang.Length > 0 && !t.PageLang.StartsWith("vi", StringComparison.OrdinalIgnoreCase);
        TranslateButton.SetResourceReference(ForegroundProperty, translated || foreign ? "AccentBrush" : "TextBrush");
        TranslateButton.ToolTip = translated ? "Đang xem bản dịch tiếng Việt. Bấm để xem bản gốc"
            : foreign ? $"Trang viết bằng tiếng nước ngoài ({t.PageLang}). Bấm để dịch sang tiếng Việt"
            : "Dịch trang sang tiếng Việt";
    }

    // ---------------------------------------------------------------- Hỏi lưu mật khẩu

    (string Host, string User, string Pass)? _pendingPassword;
    readonly DispatcherTimer _passwordTimer = new() { Interval = TimeSpan.FromSeconds(40) };

    /// <summary>Trang vừa gửi đăng nhập: hỏi có lưu mật khẩu không (cửa sổ thường, chưa lưu y hệt, chưa chọn "Không bao giờ").</summary>
    public void OfferSavePassword(BrowserTab tab, string host, string user, string pass, bool secure)
    {
        if (IsIncognito || !App.Settings.PasswordManagerEnabled || host.Length == 0)
            return;
        if (App.Settings.PasswordNeverHosts.Contains(host, StringComparer.OrdinalIgnoreCase))
            return;
        var existing = PasswordVault.Find(host).FirstOrDefault(e => e.Username == user);
        if (existing != null && existing.Password == pass)
            return;
        if (_pendingPassword is { } p && p.Host == host && p.User == user && p.Pass == pass && PasswordPopup.IsOpen)
            return;
        _pendingPassword = (host, user, pass);
        PasswordPopupTitle.Text = existing != null ? $"Cập nhật mật khẩu cho {host}?" : $"Lưu mật khẩu cho {host}?";
        PasswordPopupDetail.Text = (user.Length > 0 ? $"Tài khoản: {user}" : "Không thấy tên tài khoản") +
            ". Mật khẩu được Windows mã hoá, chỉ người dùng Windows này mở được." +
            (secure ? "" : " Cảnh báo: trang này không mã hoá kết nối.");
        PasswordSaveButton.Content = existing != null ? "Cập nhật" : "Lưu";
        PasswordPopup.IsOpen = true;
        _passwordTimer.Stop();
        _passwordTimer.Tick -= PasswordTimer_Tick;
        _passwordTimer.Tick += PasswordTimer_Tick;
        _passwordTimer.Start();
    }

    /// <summary>Đang hỏi lưu mật khẩu (tự kiểm tra đọc).</summary>
    public bool PasswordPromptOpen => PasswordPopup.IsOpen;
    public string PasswordPromptHost => _pendingPassword?.Host ?? "";

    void PasswordTimer_Tick(object? s, EventArgs e) => ClosePasswordPrompt();

    void ClosePasswordPrompt()
    {
        _passwordTimer.Stop();
        PasswordPopup.IsOpen = false;
        _pendingPassword = null;
    }

    public void PasswordSave_Click(object? sender, RoutedEventArgs? e)
    {
        if (_pendingPassword is { } p)
        {
            PasswordVault.Upsert(p.Host, p.User, p.Pass);
            StatusText.Text = $"Đã lưu mật khẩu cho {p.Host}.";
            _ = SyncService.SyncSoonAsync();
        }
        ClosePasswordPrompt();
    }

    void PasswordLater_Click(object sender, RoutedEventArgs e) => ClosePasswordPrompt();

    void PasswordNever_Click(object sender, RoutedEventArgs e)
    {
        if (_pendingPassword is { } p && !App.Settings.PasswordNeverHosts.Contains(p.Host, StringComparer.OrdinalIgnoreCase))
        {
            App.Settings.PasswordNeverHosts.Add(p.Host);
            App.Settings.Save();
        }
        ClosePasswordPrompt();
    }

    // ---------------------------------------------------------------- Tiện ích Chrome Web Store

    bool _installingExtension;

    /// <summary>Nút "Thêm vào Trình duyệt HD" trên trang Chrome Web Store.</summary>
    public async void InstallFromWebStore(string id)
    {
        if (ChromeStore.ParseId(id) != id || _installingExtension)
            return;
        await InstallExtensionAsync(id, this);
    }

    public async Task<bool> InstallExtensionAsync(string id, Window dialogOwner)
    {
        if (IsIncognito)
        {
            MessageBox.Show(dialogOwner, "Cửa sổ ẩn danh không cài được tiện ích. Hãy mở cửa sổ thường.", "Tiện ích mở rộng", MessageBoxButton.OK, MessageBoxImage.Information);
            return false;
        }
        if (!App.ExtensionsRuntimeActive)
        {
            App.Settings.DeveloperExtensionsEnabled = true;
            App.Settings.Save();
            MessageBox.Show(dialogOwner, "Đã bật tiện ích mở rộng. Hãy khởi động lại Trình duyệt HD rồi cài lại tiện ích này.", "Tiện ích mở rộng", MessageBoxButton.OK, MessageBoxImage.Information);
            return false;
        }
        var profile = Active?.Core?.Profile;
        if (profile == null)
            return false;
        _installingExtension = true;
        try
        {
            StatusText.Text = "Đang tải tiện ích từ Chrome Web Store…";
            var pkg = await ChromeStore.DownloadAsync(id);
            var ask = SelfTest.Running ? MessageBoxResult.Yes : MessageBox.Show(dialogOwner,
                $"Cài tiện ích \"{pkg.Name}\" {pkg.Version}?\n\n" +
                (pkg.PermissionsSummary.Length > 0 ? $"Quyền tiện ích xin: {pkg.PermissionsSummary}\n\n" : "") +
                "Tiện ích có thể đọc và thay đổi trang web bạn mở. Chữ ký của nhà phát triển đã được kiểm tra.\n" +
                "Trình duyệt HD chạy tiện ích bằng WebView2: tiện ích chặn quảng cáo, đổi giao diện trang… thường chạy tốt; " +
                "tiện ích cần nút trên thanh công cụ thì mở bảng điều khiển bằng nút tiện ích (hình mảnh ghép); một số tính năng riêng của Chrome có thể không chạy.",
                "Cài tiện ích", MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.Yes);
            if (ask != MessageBoxResult.Yes)
            {
                StatusText.Text = "";
                return false;
            }
            await ChromeStore.InstallAsync(profile, pkg);
            StatusText.Text = $"Đã cài tiện ích \"{pkg.Name}\".";
            return true;
        }
        catch (Exception ex)
        {
            StatusText.Text = "Cài tiện ích không thành công.";
            if (!SelfTest.Running)
                MessageBox.Show(dialogOwner, "Không cài được tiện ích:\n\n" + ex.Message, "Tiện ích mở rộng", MessageBoxButton.OK, MessageBoxImage.Warning);
            LastExtensionError = ex.Message;
            return false;
        }
        finally
        {
            _installingExtension = false;
        }
    }

    public string LastExtensionError { get; private set; } = "";

    async void Ext_Click(object sender, RoutedEventArgs e)
    {
        var m = new ContextMenu { PlacementTarget = ExtButton, Placement = PlacementMode.Bottom };
        var profile = Active?.Core?.Profile;
        if (!IsIncognito && App.ExtensionsRuntimeActive && profile != null)
        {
            try
            {
                foreach (var ext in (await profile.GetBrowserExtensionsAsync()).OrderBy(x => x.Name))
                {
                    var name = string.IsNullOrWhiteSpace(ext.Name) ? ext.Id : ext.Name;
                    var (popup, options) = App.Settings.ExtensionFolders.TryGetValue(ext.Id, out var dir) ? ChromeStore.ReadPages(dir) : (null, null);
                    var page = popup ?? options;
                    var mi = new MenuItem { Header = name + (ext.IsEnabled ? "" : " (đang tắt)"), IsEnabled = ext.IsEnabled && page != null };
                    if (page != null)
                        mi.ToolTip = popup != null ? "Mở bảng điều khiển của tiện ích" : "Mở trang tuỳ chọn của tiện ích";
                    var id = ext.Id;
                    mi.Click += (_, _) => OpenExtensionPage(id, page!, name);
                    m.Items.Add(mi);
                }
            }
            catch { }
        }
        if (m.Items.Count == 0)
            m.Items.Add(new MenuItem { Header = IsIncognito ? "Cửa sổ ẩn danh không chạy tiện ích" : "Chưa cài tiện ích nào", IsEnabled = false });
        m.Items.Add(new Separator());
        var store = new MenuItem { Header = "Mở Chrome Web Store" };
        store.Click += (_, _) => _ = NewTabAsync("https://chromewebstore.google.com/");
        m.Items.Add(store);
        var manage = new MenuItem { Header = "Quản lý tiện ích…" };
        manage.Click += (_, _) => ExtensionsWindow.ShowFor(this);
        m.Items.Add(manage);
        m.IsOpen = true;
    }

    public ExtensionPageWindow? OpenExtensionPage(string id, string page, string name)
    {
        try
        {
            var w = new ExtensionPageWindow(this, $"chrome-extension://{id}/{page.TrimStart('/')}", name) { Owner = this };
            w.Show();
            return w;
        }
        catch (Exception ex)
        {
            StatusText.Text = "Không mở được tiện ích: " + ex.Message;
            return null;
        }
    }
}
