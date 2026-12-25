using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Web.WebView2.Core;

namespace HDBrowser;

// Tự kiểm tra 5 tính năng mới (1.0.19): nhập từ Chrome/Cốc Cốc, bộ gõ tiếng Việt, dịch trang,
// lưu/tự điền mật khẩu, đồng bộ, cài tiện ích Chrome Web Store.
public sealed partial class SelfTest
{
    static string JsStr(string s) => JsonSerializer.Serialize(s);
    static string Unq(string json) { try { return JsonSerializer.Deserialize<string>(json) ?? ""; } catch { return json; } }

    /// <summary>Giữ lại dữ liệu thật của máy (két mật khẩu, dấu trang, đồng bộ) để khôi phục sau bài kiểm tra.</summary>
    sealed class DataBackup : IDisposable
    {
        readonly Dictionary<string, byte[]?> _files = [];
        readonly List<BookmarkEntry> _bm = [.. App.Settings.Bookmarks];
        readonly List<BookmarkTombstone> _bd = [.. App.Settings.BookmarkDeleted];
        readonly bool _pm = App.Settings.PasswordManagerEnabled;
        public DataBackup()
        {
            foreach (var f in new[] { "vault.dat", "sync.dat" })
            {
                var p = Path.Combine(AppSettings.DataDir, f);
                _files[p] = File.Exists(p) ? File.ReadAllBytes(p) : null;
            }
        }
        public void Dispose()
        {
            foreach (var (p, b) in _files)
            {
                try { if (b == null) File.Delete(p); else File.WriteAllBytes(p, b); } catch { }
            }
            App.Settings.Bookmarks = _bm;
            App.Settings.BookmarkDeleted = _bd;
            App.Settings.PasswordManagerEnabled = _pm;
            App.Settings.Save();
            foreach (Window win in Application.Current.Windows)
                if (win is MainWindow m) m.RenderBookmarks();
        }
    }

    // ------------------------------------------------------------------ 4) Nhập từ Chrome / Cốc Cốc

    async Task TestImport()
    {
        using var backup = new DataBackup();
        PasswordVault.SaveData(new VaultData());
        App.Settings.Bookmarks = [];
        var root = Path.Combine(Path.GetTempPath(), "hd-import-test-" + Guid.NewGuid().ToString("N")[..8]);
        BrowserImport.LocalAppDataOverride = root;
        try
        {
            var key = RandomNumberGenerator.GetBytes(32);
            var chrome = Path.Combine(root, @"Google\Chrome\User Data");
            var def = Path.Combine(chrome, "Default");
            Directory.CreateDirectory(def);
            var encKey = Convert.ToBase64String([.. "DPAPI"u8.ToArray(), .. ProtectedData.Protect(key, null, DataProtectionScope.CurrentUser)]);
            File.WriteAllText(Path.Combine(chrome, "Local State"),
                "{\"os_crypt\":{\"encrypted_key\":\"" + encKey + "\"},\"profile\":{\"info_cache\":{\"Default\":{\"name\":\"Hồ sơ thử\"}}}}");
            File.WriteAllText(Path.Combine(def, "Bookmarks"), """
                {"roots":{
                  "bookmark_bar":{"type":"folder","name":"Bookmarks bar","children":[
                    {"type":"url","name":"Báo Tuổi Trẻ","url":"https://tuoitre.vn/"},
                    {"type":"url","name":"Bookmarklet","url":"javascript:alert(1)"},
                    {"type":"folder","name":"Công việc/Dự án","children":[
                      {"type":"url","name":"GitHub","url":"https://github.com/"},
                      {"type":"url","name":"Kho tông","url":"https://hongdangstudio.com/"}]}]},
                  "other":{"type":"folder","name":"Other","children":[{"type":"url","name":"Wikipedia","url":"https://vi.wikipedia.org/"}]},
                  "synced":{"type":"folder","name":"Mobile","children":[]}}}
                """);
#if !STORE
            using (var db = WinSqlite.Open(Path.Combine(def, "Login Data"), write: true))
            {
                db.Query("CREATE TABLE logins (origin_url VARCHAR NOT NULL, username_value VARCHAR, password_value BLOB, blacklisted_by_user INTEGER NOT NULL)");
                db.Query("INSERT INTO logins VALUES (?, ?, ?, '0')", "https://dangnhap.example.vn/login", "anh.dang", BrowserImport.EncryptV10("Mật-khẩu thử 1", key));
                db.Query("INSERT INTO logins VALUES (?, ?, ?, '0')", "https://khoa.example.vn/", "bi.khoa", "v20"u8.ToArray().Concat(RandomNumberGenerator.GetBytes(40)).ToArray());
                db.Query("INSERT INTO logins VALUES (?, ?, ?, '1')", "https://never.example.vn/", "", BrowserImport.EncryptV10("x", key));
            }
#endif
            var coc = Path.Combine(root, @"CocCoc\Browser\User Data\Default");
            Directory.CreateDirectory(coc);
            File.WriteAllText(Path.Combine(coc, "Bookmarks"), """{"roots":{"bookmark_bar":{"type":"folder","children":[{"type":"url","name":"Cốc Cốc","url":"https://coccoc.com/"}]}}}""");

            var sources = BrowserImport.FindSources();
            Log("  nguồn tìm thấy: " + string.Join(", ", sources.Select(s => s.Label)));
            Check("Tìm thấy Chrome và Cốc Cốc trên máy", sources.Any(s => s.Browser == "Chrome" && s.ProfileName == "Hồ sơ thử") && sources.Any(s => s.Browser == "Cốc Cốc"),
                string.Join(", ", sources.Select(s => s.Label)));
            var cr = BrowserImport.Import(sources.First(s => s.Browser == "Chrome"), true, true);
            Check("Nhập dấu trang Chrome (bỏ link javascript, giữ thư mục)", cr.BookmarksAdded == 4 &&
                App.Settings.Bookmarks.Any(b => b.Folder == "Từ Chrome/Công việc∕Dự án" && b.Url == "https://github.com/") &&
                App.Settings.Bookmarks.Any(b => b.Folder == "Từ Chrome/Dấu trang khác") && !App.Settings.Bookmarks.Any(b => b.Url.StartsWith("javascript")),
                $"thêm {cr.BookmarksAdded}/{cr.BookmarksFound}; " + string.Join(" | ", App.Settings.Bookmarks.Select(b => b.Folder + " > " + b.Title)));
#if !STORE
            var pw = PasswordVault.Find("dangnhap.example.vn");
            Check("Nhập mật khẩu Chrome (giải mã v10 đúng, dấu tiếng Việt)", cr.PasswordsAdded == 1 && pw.Count == 1 && pw[0].Password == "Mật-khẩu thử 1" && pw[0].Username == "anh.dang",
                $"thêm {cr.PasswordsAdded}, chưa đọc được {cr.PasswordsUnreadable}; {string.Join(" ", cr.Notes)}");
            Check("Mật khẩu khoá lớp Chrome (v20) được báo là chưa đọc được, mục \"không bao giờ lưu\" bị bỏ", cr.PasswordsUnreadable == 1 && PasswordVault.Find("never.example.vn").Count == 0,
                $"chưa đọc được {cr.PasswordsUnreadable}");
#else
            var iw = new ImportWindow(w);
            iw.Show();
            await Task.Delay(800);
            Check("Bản Store: chỉ nhập dấu trang và tệp CSV, không đọc tệp mật khẩu của trình duyệt khác",
                iw.PasswordsCheck.Visibility == Visibility.Collapsed && iw.PasswordsCheck.IsChecked == false && iw.CsvButton.IsVisible && cr.PasswordsFound == 0 && PasswordVault.LoadAll().Count == 0);
            await Shot("20a-nhap-du-lieu", iw);
            iw.Close();
#endif
            var cc = BrowserImport.Import(sources.First(s => s.Browser == "Cốc Cốc"), true, true);
            var again = BrowserImport.Import(sources.First(s => s.Browser == "Chrome"), true, true);
            Check("Nhập Cốc Cốc; nhập lại lần hai không bị trùng", cc.BookmarksAdded == 1 && again.BookmarksAdded == 0 && again.PasswordsAdded == 0 && App.Settings.Bookmarks.Count == 5,
                $"Cốc Cốc +{cc.BookmarksAdded}; lần hai +{again.BookmarksAdded} dấu trang, +{again.PasswordsAdded} mật khẩu; tổng {App.Settings.Bookmarks.Count}");

            // Thanh dấu trang: thư mục và dấu trang thường (bản 1.0.18 sập khi vẽ dấu trang vì thiếu kiểu nút).
            App.Settings.Bookmarks.Insert(0, new BookmarkEntry { Title = "Trang thử", Url = _server!.Base + "target.html" });
            w.RefreshBookmarksAll();
            var buttons = w.BookmarkBar.Children.OfType<Button>().ToList();
            Check("Thanh dấu trang hiện thư mục \"Từ Chrome\", \"Từ Cốc Cốc\" và dấu trang thường, không lỗi",
                w.BookmarkBarBorder.Visibility == Visibility.Visible && buttons.Any(b => (b.Tag as string) == "folder:Từ Chrome") && buttons.Any(b => (b.Tag as string) == "folder:Từ Cốc Cốc") && buttons.Count == 3,
                string.Join(", ", buttons.Select(b => b.Content)));
            await Shot("20-dau-trang-nhap");

            var csv = "name,url,username,password,note\r\n\"Trang, có phẩy\",https://csv.example.vn/dn,\"user \"\"x\"\"\",\"p,1\"\"2\",\r\nandroid,android://abc,u,p,\r\n";
            var items = BrowserImport.ReadPasswordCsv(csv, out var err);
            var added = BrowserImport.MergePasswords(items);
            var c1 = PasswordVault.Find("csv.example.vn").FirstOrDefault();
            Check("Nhập mật khẩu từ tệp CSV của Chrome (dấu phẩy, ngoặc kép; bỏ dòng android)", err == null && added == 1 && c1?.Username == "user \"x\"" && c1?.Password == "p,1\"2",
                $"lỗi {err}; thêm {added}; {c1?.Username} / {c1?.Password}");

#if !STORE
            await TestRealChromeProfile(root);
#endif
        }
        finally
        {
            BrowserImport.LocalAppDataOverride = null;
            try { Directory.Delete(root, true); } catch { }
        }
    }

#if !STORE
    /// <summary>Nếu máy có Chrome thật: cho Chrome tạo hồ sơ mới, rồi đọc đúng khoá và tệp mật khẩu thật của Chrome.</summary>
    async Task TestRealChromeProfile(string root)
    {
        var exe = new[]
        {
            Path.Combine(System.Environment.GetFolderPath(System.Environment.SpecialFolder.ProgramFiles), @"Google\Chrome\Application\chrome.exe"),
            Path.Combine(System.Environment.GetFolderPath(System.Environment.SpecialFolder.ProgramFilesX86), @"Google\Chrome\Application\chrome.exe"),
        }.FirstOrDefault(File.Exists);
        if (exe == null)
        {
            Log("  (máy không có Chrome thật: bỏ qua phần hồ sơ Chrome thật)");
            return;
        }
        var ud = Path.Combine(root, "real", @"Google\Chrome\User Data");
        Directory.CreateDirectory(ud);
        var p = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(exe, $"--headless=new --no-first-run --disable-gpu --user-data-dir=\"{ud}\" about:blank") { UseShellExecute = false });
        await Task.Delay(12000);
        try { p?.Kill(true); } catch { }
        await Task.Delay(2000);
        var ver = System.Diagnostics.FileVersionInfo.GetVersionInfo(exe).ProductVersion;
        var loginData = Path.Combine(ud, "Default", "Login Data");
        var ls = File.Exists(Path.Combine(ud, "Local State")) ? File.ReadAllText(Path.Combine(ud, "Local State")) : "";
        Log($"  Chrome thật {ver}: Local State {(ls.Length > 0 ? "có" : "không")}, có khoá app-bound: {ls.Contains("app_bound_encrypted_key")}, Login Data {(File.Exists(loginData) ? "có" : "không")}");
        byte[]? key = null;
        try { key = BrowserImport.ReadMasterKey(ud); } catch (Exception ex) { Log("  đọc khoá lỗi: " + ex.Message); }
        Check($"Đọc được khoá mật khẩu (os_crypt) do Chrome thật {ver} tạo", key is { Length: 32 }, key == null ? "không có khoá" : $"{key.Length} byte");
        if (key == null || !File.Exists(loginData))
            return;
        // Thêm một mục vào chính bảng logins của Chrome thật (đủ mọi cột bắt buộc theo lược đồ thật), rồi nhập.
        using (var db = WinSqlite.Open(loginData, write: true))
        {
            var cols = db.Query("PRAGMA table_info(logins)");
            var names = new List<string>();
            var args = new List<object?>();
            foreach (var c in cols)
            {
                var name = WinSqlite.Text(c[1]);
                var type = WinSqlite.Text(c[2]).ToUpperInvariant();
                var notnull = WinSqlite.Text(c[3]) == "1";
                var hasDefault = c[4] != null;
                object? v = name switch
                {
                    "origin_url" => "https://that.example.vn/dang-nhap",
                    "signon_realm" => "https://that.example.vn/",
                    "username_value" => "chrome.that",
                    "password_value" => BrowserImport.EncryptV10("MK-chrome-that", key),
                    "blacklisted_by_user" => "0",
                    _ => !notnull || hasDefault ? null : type.Contains("BLOB") ? Array.Empty<byte>() : type.Contains("INT") ? "0" : "",
                };
                if (v == null) continue;
                names.Add(name);
                args.Add(v);
            }
            db.Query($"INSERT INTO logins ({string.Join(",", names)}) VALUES ({string.Join(",", names.Select(_ => "?"))})", [.. args]);
        }
        var src = new ImportSource { Browser = "Chrome", ProfileName = "thật", ProfileDir = Path.Combine(ud, "Default"), UserDataDir = ud };
        var items = BrowserImport.ReadPasswords(src, out var unreadable, out var err);
        Check("Đọc mật khẩu từ tệp Login Data đúng lược đồ của Chrome thật", items.Any(i => i.Username == "chrome.that" && i.Password == "MK-chrome-that"),
            $"đọc được {items.Count}, chưa đọc được {unreadable}, lỗi {err}");
    }
#endif

    // ------------------------------------------------------------------ 1) Bộ gõ tiếng Việt

    static async Task TypeKeys(CoreWebView2 core, string text)
    {
        foreach (var ch in text)
        {
            var k = ch.ToString();
            var vk = char.IsLetter(ch) ? (int)char.ToUpperInvariant(ch) : char.IsDigit(ch) ? ch : ch == ' ' ? 32 : 0;
            await core.CallDevToolsProtocolMethodAsync("Input.dispatchKeyEvent", JsonSerializer.Serialize(new { type = "keyDown", key = k, text = k, unmodifiedText = k, windowsVirtualKeyCode = vk }));
            await core.CallDevToolsProtocolMethodAsync("Input.dispatchKeyEvent", JsonSerializer.Serialize(new { type = "keyUp", key = k, windowsVirtualKeyCode = vk }));
            await Task.Delay(15);
        }
    }

    async Task TestVietTyping()
    {
        var saved = (App.Settings.VnTypingOn, App.Settings.VnTypingMethod, App.Settings.VnToneNewStyle, App.Settings.VnTypingUsed);
        try
        {
            var tab = w.Active!;
            Check("Bộ gõ mặc định tắt (không đụng Unikey/EVKey)", !new AppSettings().VnTypingOn);
            App.Settings.VnTypingOn = true;
            App.Settings.VnTypingMethod = "telex";
            App.Settings.VnToneNewStyle = false;
            await MainWindow.ApplyVietTypingEverywhereAsync();
            var (ok, _) = await NavigateAndWait(tab, _server!.Base + "type.html", 20);
            var core = tab.Core!;
            Check("Mở trang thử gõ", ok);

            // Lõi bộ gõ: gõ từng phím như người dùng (không trạng thái, đọc lại từ trước con trỏ).
            var cases = new (string Keys, string Want, string Method, bool NewStyle)[]
            {
                ("Tieengs Vieetj", "Tiếng Việt", "telex", false), ("dduowcj", "được", "telex", false), ("nguwowif", "người", "telex", false),
                ("hoaf", "hòa", "telex", false), ("hoaf", "hoà", "telex", true), ("thuyr", "thủy", "telex", false), ("quas", "quá", "telex", false),
                ("gif", "gì", "telex", false), ("class", "class", "telex", false), ("ass", "as", "telex", false), ("hoafn", "hoàn", "telex", false),
                ("tiengse", "tiếng", "telex", false), ("DDUWOWCJ", "ĐƯỢC", "telex", false), ("facebook", "facebook", "telex", false), ("cacf", "cacf", "telex", false),
                ("Tie61ng Vie65t", "Tiếng Việt", "vni", false), ("d9u7o75c", "được", "vni", false), ("abc123", "abc123", "vni", false),
            };
            var js = new StringBuilder("(() => { const r = []; const t = (keys, m, ns) => { let s = ''; for (const k of keys) { const w = (s.match(/[a-zA-ZđĐ\\u00C0-\\u1EF9]*$/) || [''])[0]; const x = (w || (m === 'telex' && (k === 'w' || k === 'W'))) ? __hdVn.transform(w, k, m, ns) : null; s = x == null ? s + k : s.slice(0, s.length - w.length) + x; } return s; };");
            foreach (var c in cases)
                js.Append($"r.push(t({JsStr(c.Keys)}, '{c.Method}', {(c.NewStyle ? "true" : "false")}));");
            js.Append("return JSON.stringify(r); })()");
            var got = JsonSerializer.Deserialize<string[]>(Unq(await Eval(core, js.ToString()))) ?? [];
            var bad = cases.Select((c, i) => (c, g: i < got.Length ? got[i] : "?")).Where(x => x.g != x.c.Want).Select(x => $"{x.c.Keys}→{x.g} (cần {x.c.Want})").ToList();
            Check($"Lõi Telex/VNI: {cases.Length} ca gõ đúng", bad.Count == 0, string.Join("; ", bad));

            // Gõ phím thật (sự kiện bàn phím qua DevTools) vào ô chữ, ô nhiều dòng, ô soạn thảo.
            foreach (var (sel, getter) in new[] { ("#t", "document.querySelector('#t').value"), ("#a", "document.querySelector('#a').value"), ("#c", "document.querySelector('#c').innerText") })
            {
                await RealClick(core, sel);
                await Task.Delay(200);
                await TypeKeys(core, "Tieengs Vieetj ddepj quas");
                await Task.Delay(300);
                var v = Unq(await Eval(core, getter)).Trim();
                Check($"Gõ Telex bằng bàn phím vào {sel} ra \"Tiếng Việt đẹp quá\"", v == "Tiếng Việt đẹp quá", v);
            }
            var inputs = Unq(await Eval(core, "String(window.__inputEvents||0)"));
            Check("Trang nhận được sự kiện input khi bộ gõ đổi chữ (React/Vue thấy chữ mới)", int.TryParse(inputs, out var ie) && ie > 10, "số sự kiện input: " + inputs);
            await RealClick(core, "#pw");
            await TypeKeys(core, "aas");
            var pwv = Unq(await Eval(core, "document.querySelector('#pw').value"));
            await RealClick(core, "#em");
            await TypeKeys(core, "ddaa");
            var emv = Unq(await Eval(core, "document.querySelector('#em').value"));
            Check("Ô mật khẩu và ô email không bị bộ gõ đổi chữ", pwv == "aas" && emv == "ddaa", $"mật khẩu \"{pwv}\", email \"{emv}\"");
            await Shot("21-bo-go");

            App.Settings.VnTypingMethod = "vni";
            await MainWindow.ApplyVietTypingEverywhereAsync();
            await Eval(core, "document.querySelector('#t').value=''");
            await RealClick(core, "#t");
            await TypeKeys(core, "Vie65t Nam");
            var vni = Unq(await Eval(core, "document.querySelector('#t').value"));
            Check("Đổi sang VNI ngay trên trang đang mở", vni == "Việt Nam", vni);

            App.Settings.VnTypingOn = false;
            await MainWindow.ApplyVietTypingEverywhereAsync();
            await Eval(core, "document.querySelector('#t').value=''");
            await RealClick(core, "#t");
            await TypeKeys(core, "Tieengs");
            var off = Unq(await Eval(core, "document.querySelector('#t').value"));
            Check("Tắt bộ gõ thì gõ chữ thường", off == "Tieengs", off);
            Check("Nút bộ gõ trên thanh công cụ hiện E khi tắt", w.VnButtonText.Text == "E", w.VnButtonText.Text);

            // Trang mở sau khi bật: bộ gõ có sẵn ngay từ đầu trang (mã chạy đầu trang đã được thay).
            App.Settings.VnTypingOn = true;
            App.Settings.VnTypingMethod = "telex";
            await MainWindow.ApplyVietTypingEverywhereAsync();
            await NavigateAndWait(tab, _server.Base + "type.html?lan2", 20);
            await RealClick(core, "#t");
            await TypeKeys(core, "Chaof");
            var fresh = Unq(await Eval(core, "document.querySelector('#t').value"));
            Check("Trang mở sau khi bật bộ gõ: gõ được ngay", fresh == "Chào" && w.VnButtonText.Text == "V", fresh);
        }
        finally
        {
            (App.Settings.VnTypingOn, App.Settings.VnTypingMethod, App.Settings.VnToneNewStyle, App.Settings.VnTypingUsed) = saved;
            App.Settings.Save();
            await MainWindow.ApplyVietTypingEverywhereAsync();
        }
    }

    // ------------------------------------------------------------------ 2) Dịch trang

    async Task TestTranslate()
    {
        var a = PageTranslate.ToTranslated("https://example.com/a/b?x=1#h");
        Check("Địa chỉ bản dịch đúng dạng translate.goog", a == "https://example-com.translate.goog/a/b?x=1&_x_tr_sl=auto&_x_tr_tl=vi&_x_tr_hl=vi&_x_tr_pto=wapp#h", a ?? "null");
        var b = PageTranslate.ToTranslated("https://my-site.co.uk/");
        Check("Tên miền có gạch nối, http, trang nội bộ", b != null && b.StartsWith("https://my--site-co-uk.translate.goog/") &&
            PageTranslate.ToOriginal(b) == "https://my-site.co.uk/" && PageTranslate.ToOriginal(PageTranslate.ToTranslated("http://abc.vn/x")!) == "http://abc.vn/x" &&
            PageTranslate.ToTranslated("http://127.0.0.1:5000/") == null && PageTranslate.ToOriginal(a!) == "https://example.com/a/b?x=1#h", b ?? "null");

        var tab = w.Active!;
        var (ok, _) = await NavigateAndWait(tab, "https://example.com/", 30);
        await WaitUntil(() => tab.PageLang.Length > 0, 8);
        await Task.Delay(500);
        Check("Trang tiếng Anh: nút Dịch được tô sáng gợi ý", ok && tab.PageLang.StartsWith("en") && (w.TranslateButton.ToolTip as string ?? "").Contains("nước ngoài"),
            $"lang={tab.PageLang}; {w.TranslateButton.ToolTip}");
        var before = Unq(await Eval(tab.Core!, "document.body.innerText.slice(0,200)"));
        w.ToggleTranslate();
        await WaitUntil(() => PageTranslate.IsTranslated(tab.Core?.Source ?? ""), 20);
        var vi = new System.Text.RegularExpressions.Regex("[ạảấầẩẫậắằẳẵặẹẻẽếềểễệỉịọỏốồổỗộớờởỡợụủứừửữựỳỵỷỹđ]");
        var text = "";
        for (var i = 0; i < 30 && !vi.IsMatch(text); i++)
        {
            await Task.Delay(1000);
            text = Unq(await Eval(tab.Core!, "document.body ? document.body.innerText.slice(0,400) : ''"));
        }
        Check("Bấm Dịch: trang chuyển sang tiếng Việt (Google Dịch)", PageTranslate.IsTranslated(tab.Core?.Source ?? "") && vi.IsMatch(text) && text != before,
            $"{tab.Core?.Source} — \"{text.Replace("\n", " ")[..Math.Min(160, text.Length)]}\"");
        await Shot("22-dich-trang");
        w.ToggleTranslate();
        await WaitUntil(() => (tab.Core?.Source ?? "").StartsWith("https://example.com"), 20);
        Check("Bấm lần nữa: về trang gốc", (tab.Core?.Source ?? "").StartsWith("https://example.com/"), tab.Core?.Source ?? "");
    }

    // ------------------------------------------------------------------ 3a) Lưu và tự điền mật khẩu

    async Task TestPasswords()
    {
        using var backup = new DataBackup();
        PasswordVault.SaveData(new VaultData());
        App.Settings.PasswordManagerEnabled = true;
        var tab = w.Active!;
        await NavigateAndWait(tab, _server!.Base + "login.html", 20);
        var core = tab.Core!;
        await RealClick(core, "#user");
        await TypeKeys(core, "hd-test");
        await RealClick(core, "#pass");
        await TypeKeys(core, "MatKhau123");
        await RealClick(core, "#go");
        await WaitUntil(() => w.PasswordPromptOpen, 10);
        Check("Đăng nhập xong: hỏi lưu mật khẩu cho đúng trang", w.PasswordPromptOpen && w.PasswordPromptHost == "127.0.0.1", w.PasswordPromptHost);
        await Shot("23-hoi-luu-mat-khau");
        w.PasswordSave_Click(null, null);
        var saved = PasswordVault.Find("127.0.0.1");
        Check("Bấm Lưu: két có mật khẩu (Windows mã hoá)", saved.Count == 1 && saved[0].Username == "hd-test" && saved[0].Password == "MatKhau123" &&
            !Encoding.UTF8.GetString(File.ReadAllBytes(Path.Combine(AppSettings.DataDir, "vault.dat"))).Contains("MatKhau123"),
            string.Join(", ", saved.Select(s => s.Username)));

        await NavigateAndWait(tab, _server.Base + "login.html?lan2", 20);
        var before = Unq(await Eval(core, "document.querySelector('#pass').value"));
        await RealClick(core, "#user");
        for (var i = 0; i < 24 && Unq(await Eval(core, "document.querySelector('#pass').value")) == ""; i++)
            await Task.Delay(250);
        var u = Unq(await Eval(core, "document.querySelector('#user').value"));
        var p = Unq(await Eval(core, "document.querySelector('#pass').value"));
        Check("Mở lại trang: chưa điền gì cho tới khi bấm vào ô; bấm vào thì tự điền", before == "" && u == "hd-test" && p == "MatKhau123", $"trước: \"{before}\"; sau: {u} / {(p.Length > 0 ? "đã điền" : "trống")}");

        await Eval(core, "document.querySelector('#pass').value=''");
        await RealClick(core, "#pass");
        await Eval(core, "document.querySelector('#pass').value=''");
        await TypeKeys(core, "MatKhauMoi9");
        await RealClick(core, "#go");
        await WaitUntil(() => w.PasswordPromptOpen, 10);
        Check("Đổi mật khẩu: hỏi cập nhật", w.PasswordPromptOpen && w.PasswordPopupTitle.Text.Contains("Cập nhật"), w.PasswordPopupTitle.Text);
        w.PasswordSave_Click(null, null);
        Check("Cập nhật xong vẫn một mục, mật khẩu mới", PasswordVault.Find("127.0.0.1") is [{ Password: "MatKhauMoi9" }]);

        var pwWin = new PasswordsWindow(w);
        pwWin.Show();
        await Task.Delay(1500);
        Check("Cửa sổ Mật khẩu đã lưu liệt kê mục vừa lưu", pwWin.List.Items.Count == 1, $"{pwWin.List.Items.Count} mục");
        await Shot("24-mat-khau-da-luu", pwWin);
        pwWin.Close();
    }

    // ------------------------------------------------------------------ 3b) Đồng bộ (máy chủ giả lập theo đặc tả /api/hd-sync)

    async Task TestSync()
    {
        if (!Edition.Sync)
        {
            var pwin = new PasswordsWindow(w);
            pwin.Show();
            await Task.Delay(1500);
            Check("Bản Store: chưa có đồng bộ, mục đồng bộ ẩn", !await SyncService.AvailableAsync() && pwin.SyncPanel.Visibility == Visibility.Collapsed);
            pwin.Close();
            return;
        }
        using var backup = new DataBackup();
        var oldBase = SyncService.BaseUrl;
        int version = 0; string salt = "", data = ""; var puts = 0;
        const string Session = "phien-thu-abc123";
        _server!.Custom = (method, path, head, body) =>
        {
            const string J = "application/json; charset=utf-8";
            if (path == "/api/hd-sync/info") return (200, J, "{\"ok\":true,\"maxBytes\":2000000}", "");
            if (path == "/api/market/login" && method == "POST")
                return body.Contains("\"hd@test.vn\"") && body.Contains("\"matkhau-thu\"")
                    ? (200, J, "{\"ok\":true}", $"Set-Cookie: hds_session={Session}; Path=/; HttpOnly\r\n")
                    : (401, J, "{\"ok\":false,\"message\":\"Sai email hoặc mật khẩu.\"}", "");
            if (path == "/api/hd-sync")
            {
                if (!head.Contains("hds_session=" + Session)) return (401, J, "{\"ok\":false,\"message\":\"Chưa đăng nhập.\"}", "");
                lock (_server)
                {
                    if (method == "GET") return (200, J, JsonSerializer.Serialize(new { ok = true, version, salt, data }), "");
                    if (method == "PUT")
                    {
                        var n = JsonNode.Parse(body)!;
                        if ((int)n["baseVersion"]! != version) return (409, J, JsonSerializer.Serialize(new { ok = false, code = "VERSION_CONFLICT", version }), "");
                        salt = (string)n["salt"]!; data = (string)n["data"]!; version++; puts++;
                        return (200, J, JsonSerializer.Serialize(new { ok = true, version }), "");
                    }
                }
            }
            return null;
        };
        try
        {
            SyncService.BaseUrl = _server.Base.TrimEnd('/');
            SyncService.ResetAvailability();
            SyncService.Logout();
            Check("Máy chủ có dịch vụ đồng bộ thì mục đồng bộ hiện", await SyncService.AvailableAsync());
            var bad = await SyncService.LoginAsync("hd@test.vn", "sai");
            Check("Sai mật khẩu tài khoản: báo lỗi của máy chủ", bad == "Sai email hoặc mật khẩu." && !SyncService.LoggedIn, bad ?? "null");
            Check("Đăng nhập tài khoản Hồng Đăng", await SyncService.LoginAsync("hd@test.vn", "matkhau-thu") == null && SyncService.LoggedIn);

            // Máy A
            PasswordVault.SaveData(new VaultData());
            PasswordVault.Upsert("a.example.vn", "an", "MatKhauBiMat1");
            PasswordVault.Upsert("b.example.vn", "binh", "MatKhauBiMat2");
            App.Settings.Bookmarks = [new() { Title = "Một", Url = "https://mot.vn/", Added = DateTime.UtcNow }, new() { Title = "Hai", Url = "https://hai.vn/", Folder = "Từ Chrome", Added = DateTime.UtcNow }];
            App.Settings.BookmarkDeleted = [];
            Check("Mật khẩu đồng bộ quá ngắn bị từ chối", await SyncService.SetPassphraseAsync("ngan") != null);
            var e1 = await SyncService.SetPassphraseAsync("dong-bo-thu-123");
            var raw = data.Length > 0 ? Encoding.UTF8.GetString(Convert.FromBase64String(data)) : "";
            Check("Bật đồng bộ: máy chủ nhận dữ liệu đã mã hoá (không thấy mật khẩu, địa chỉ)", e1 == null && version == 1 && data.Length > 0 && !raw.Contains("MatKhauBiMat1") && !raw.Contains("mot.vn"),
                $"lỗi {e1}; phiên bản {version}; {data.Length} ký tự");
            var key = Rfc2898DeriveBytes.Pbkdf2(Encoding.UTF8.GetBytes("dong-bo-thu-123"), Convert.FromBase64String(salt), 600_000, HashAlgorithmName.SHA256, 32);
            var snapA = SyncService.Decrypt(data, key);
            Check("Giải mã đúng bằng mật khẩu đồng bộ: đủ 2 mật khẩu, 2 dấu trang", snapA.Passwords.Count == 2 && snapA.Bookmarks.Count == 2);

            // Máy B: chưa có gì
            SyncService.Logout();
            PasswordVault.SaveData(new VaultData());
            App.Settings.Bookmarks = [];
            await SyncService.LoginAsync("hd@test.vn", "matkhau-thu");
            var wrong = await SyncService.SetPassphraseAsync("sai-mat-khau-dong-bo");
            Check("Máy khác nhập sai mật khẩu đồng bộ: báo không đúng, không ghi đè máy chủ", wrong != null && wrong.Contains("không đúng") && version == 1, wrong ?? "null");
            var eB = await SyncService.SetPassphraseAsync("dong-bo-thu-123");
            Check("Máy khác nhập đúng: nhận đủ mật khẩu và dấu trang", eB == null && PasswordVault.LoadAll().Count == 2 && App.Settings.Bookmarks.Count == 2 &&
                PasswordVault.Find("a.example.vn").FirstOrDefault()?.Password == "MatKhauBiMat1" && w.BookmarkBar.Children.Count == 2,
                $"lỗi {eB}; {PasswordVault.LoadAll().Count} mật khẩu, {App.Settings.Bookmarks.Count} dấu trang");

            // Xoá ở máy B lan sang máy A (máy A còn bản cũ).
            await Task.Delay(50);
            PasswordVault.Remove("b.example.vn", "binh");
            MainWindow.RemoveBookmarks(x => x.Url == "https://hai.vn/");
            Check("Đồng bộ sau khi xoá", await SyncService.SyncAsync() == null);
            PasswordVault.SaveData(new VaultData { Entries = snapA.Passwords, Deleted = snapA.DeletedPasswords });
            App.Settings.Bookmarks = snapA.Bookmarks;
            App.Settings.BookmarkDeleted = [];
            await SyncService.SyncAsync();
            Check("Mục đã xoá ở máy này cũng mất ở máy kia (không bị bản cũ hồi sinh)", PasswordVault.Find("b.example.vn").Count == 0 && PasswordVault.LoadAll().Count == 1 &&
                App.Settings.Bookmarks.Count == 1, $"{PasswordVault.LoadAll().Count} mật khẩu, {App.Settings.Bookmarks.Count} dấu trang");

            // Hai máy cùng ghi: máy khác vừa thêm một mục (phiên bản máy chủ tăng), máy này cũng thêm một mục.
            var other = SyncService.Decrypt(data, key);
            other.Passwords.Add(new PasswordEntry { Host = "c.example.vn", Username = "cuong", Password = "MK3", UpdatedAt = DateTime.UtcNow });
            lock (_server) { data = SyncService.Encrypt(other, key); version++; }
            PasswordVault.Upsert("d.example.vn", "dung", "MK4");
            var putsBefore = puts;
            Check("Hai máy cùng thêm: gộp đủ cả hai", await SyncService.SyncAsync() == null && PasswordVault.Find("c.example.vn").Count == 1 && PasswordVault.Find("d.example.vn").Count == 1 &&
                SyncService.Decrypt(data, key).Passwords.Count == 3 && puts == putsBefore + 1, $"{PasswordVault.LoadAll().Count} mật khẩu trên máy");

            var win = new PasswordsWindow(w);
            win.Show();
            await WaitUntil(() => win.SyncPanel.Visibility == Visibility.Visible, 8);
            Check("Cửa sổ mật khẩu hiện mục đồng bộ (đang đồng bộ với tài khoản)", win.SyncPanel.Visibility == Visibility.Visible && win.SyncRow.Visibility == Visibility.Visible, win.SyncStatus.Text);
            await Shot("25-dong-bo", win);
            win.Close();

            SyncService.BaseUrl = _server.Base.TrimEnd('/') + "/khong-co";
            SyncService.ResetAvailability();
            _server.Custom = null;
            var win2 = new PasswordsWindow(w);
            win2.Show();
            await Task.Delay(2500);
            Check("Máy chủ chưa có dịch vụ đồng bộ: ẩn hẳn mục đồng bộ", win2.SyncPanel.Visibility == Visibility.Collapsed);
            win2.Close();
        }
        finally
        {
            _server.Custom = null;
            SyncService.BaseUrl = oldBase;
            SyncService.ResetAvailability();
        }
    }

    // ------------------------------------------------------------------ 5) Tiện ích Chrome Web Store

    async Task TestChromeStore()
    {
        Check("Nhận mã tiện ích từ link Chrome Web Store", ChromeStore.ParseId("https://chromewebstore.google.com/detail/dark-reader/eimadpbcbfnmbkopoojfekhnkhdbieeh?hl=vi") == "eimadpbcbfnmbkopoojfekhnkhdbieeh" &&
            ChromeStore.ParseId("eimadpbcbfnmbkopoojfekhnkhdbieeh") == "eimadpbcbfnmbkopoojfekhnkhdbieeh" && ChromeStore.ParseId("https://google.com") == null);
        const string id = "eimadpbcbfnmbkopoojfekhnkhdbieeh"; // Dark Reader (MIT)
        if (!App.ExtensionsRuntimeActive)
        {
            Check("Tiện ích mở rộng đang bật trong cài đặt", false, "DeveloperExtensionsEnabled = false");
            return;
        }
        // Gói hỏng / sai mã: phải từ chối.
        byte[] crx;
        using (var http = new System.Net.Http.HttpClient())
        {
            http.DefaultRequestHeaders.UserAgent.ParseAdd("Mozilla/5.0 Chrome/130.0.0.0");
            var ver = CoreWebView2Environment.GetAvailableBrowserVersionString().Split(' ')[0];
            crx = await http.GetByteArrayAsync($"https://clients2.google.com/service/update2/crx?response=redirect&os=win&arch=x64&os_arch=x86_64&nacl_arch=x86-64&prod=chromecrx&prodchannel=&prodversion={ver}&lang=vi&acceptformat=crx3&x=id%3D{id}%26installsource%3Dondemand%26uc");
        }
        string Try(byte[] b, string want) { try { ChromeStore.VerifyCrx3(b, want); return "ok"; } catch (Exception ex) { return ex.Message; } }
        var good = Try(crx, id);
        var tampered = (byte[])crx.Clone();
        tampered[^100] ^= 0x55;
        var bad = Try(tampered, id);
        var wrongId = Try(crx, "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa");
        Check("Kiểm chữ ký gói CRX3: gói thật đạt, gói bị sửa và sai mã bị từ chối", good == "ok" && bad != "ok" && wrongId != "ok",
            $"{crx.Length} byte; thật: {good}; sửa 1 byte: {bad}; sai mã: {wrongId}");

        var ok = await w.InstallExtensionAsync(id, w);
        var profile = w.Active!.Core!.Profile;
        var list = await profile.GetBrowserExtensionsAsync();
        var ext = list.FirstOrDefault(e => e.Id == id);
        Check("Cài Dark Reader từ Chrome Web Store, giữ đúng mã tiện ích", ok && ext != null && ext.IsEnabled, ok ? string.Join(", ", list.Select(e => e.Name + " " + e.Id)) : w.LastExtensionError);
        if (ext == null) return;
        try
        {
            var tab = w.Active!;
            await NavigateAndWait(tab, _server!.Base + "target.html?ext", 20);
            var dark = false;
            for (var i = 0; i < 20 && !dark; i++)
            {
                await Task.Delay(500);
                dark = Unq(await Eval(tab.Core!, "String(!!document.querySelector('style.darkreader, .darkreader'))")) == "true";
            }
            Check("Tiện ích chạy trên trang (Dark Reader đổi trang sang nền tối)", dark);
            await Shot("26-tien-ich-chay");

            var (popup, _) = ChromeStore.ReadPages(App.Settings.ExtensionFolders.GetValueOrDefault(id, ""));
            var pw = popup != null ? w.OpenExtensionPage(id, popup, ext.Name) : null;
            if (pw != null) await WaitUntil(() => pw.Loaded2, 15);
            await Task.Delay(2500);
            var txt = pw?.Core != null ? Unq(await Eval(pw.Core, "document.body ? document.body.innerText.slice(0,200) : ''")) : "";
            Check("Mở bảng điều khiển (popup) của tiện ích trong cửa sổ nhỏ", pw is { LoadedOk: true } && txt.Trim().Length > 0, $"{popup}; \"{txt.Replace("\n", " ")}\"");
            if (pw != null) { await Shot("27-bang-tien-ich", pw); pw.Close(); }

            await NavigateAndWait(tab, "https://chromewebstore.google.com/detail/dark-reader/" + id, 30);
            var btn = "";
            for (var i = 0; i < 16 && btn == ""; i++)
            {
                await Task.Delay(500);
                btn = Unq(await Eval(tab.Core!, "(() => { const b = [...document.querySelectorAll('button')].find(b => b.textContent === 'Thêm vào Trình duyệt HD'); return b ? b.dataset.id : ''; })()"));
            }
            Check("Trang Chrome Web Store có nút \"Thêm vào Trình duyệt HD\"", btn == id, $"{tab.Core?.Source} → \"{btn}\"");
            await Shot("28-chrome-web-store");
        }
        finally
        {
            try { await ext.RemoveAsync(); } catch { }
            if (App.Settings.ExtensionFolders.Remove(id, out var dir))
                try { Directory.Delete(dir, true); } catch { }
            App.Settings.Save();
        }
    }
}
