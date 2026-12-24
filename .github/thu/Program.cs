// TẠM (xoá trước khi gộp): dùng Trình duyệt HD đã cài như khách trên Windows trống: chuột, bàn phím thật từ ngoài.
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Windows.Automation;
using System.Windows.Media.Imaging;

namespace HDBrowser;

static class P
{
    [DllImport("user32.dll")] static extern bool SetCursorPos(int x, int y);
    [DllImport("user32.dll")] static extern void mouse_event(uint f, uint x, uint y, uint d, UIntPtr e);
    [DllImport("user32.dll")] static extern bool SetProcessDPIAware();
    [DllImport("user32.dll")] static extern int GetSystemMetrics(int i);
    [DllImport("user32.dll")] static extern IntPtr GetDC(IntPtr h);
    [DllImport("gdi32.dll")] static extern IntPtr CreateCompatibleDC(IntPtr dc);
    [DllImport("gdi32.dll")] static extern IntPtr CreateCompatibleBitmap(IntPtr dc, int w, int h);
    [DllImport("gdi32.dll")] static extern IntPtr SelectObject(IntPtr dc, IntPtr o);
    [DllImport("gdi32.dll")] static extern bool BitBlt(IntPtr d, int x, int y, int w, int h, IntPtr s, int sx, int sy, int rop);
    [DllImport("user32.dll")] static extern void keybd_event(byte vk, byte scan, uint flags, UIntPtr e);
    [DllImport("user32.dll")] static extern bool SetForegroundWindow(IntPtr h);

    static string exe = "", dataDir = "", tag = "";
    static readonly Dictionary<string, string> Got = [];
    static int bad;

    static void Check(string n, bool ok, string d = "") { if (!ok) bad++; Console.WriteLine($"[{(ok ? "ĐẠT" : "LỖI")}] {n}{(d.Length > 0 ? " — " + d : "")}"); }

    static void Shot(string name)
    {
        int w = GetSystemMetrics(0), h = GetSystemMetrics(1);
        var s = GetDC(IntPtr.Zero); var m = CreateCompatibleDC(s); var b = CreateCompatibleBitmap(s, w, h);
        SelectObject(m, b); BitBlt(m, 0, 0, w, h, s, 0, 0, 0x00CC0020);
        var src = System.Windows.Interop.Imaging.CreateBitmapSourceFromHBitmap(b, IntPtr.Zero, System.Windows.Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
        var enc = new JpegBitmapEncoder { QualityLevel = 45 };
        enc.Frames.Add(BitmapFrame.Create(new TransformedBitmap(src, new System.Windows.Media.ScaleTransform(0.6, 0.6))));
        using var ms = new MemoryStream(); enc.Save(ms);
        Console.WriteLine($"ANH|{tag}-{name}|{Convert.ToBase64String(ms.ToArray())}|HET");
    }

    static void ClickAt(double x, double y)
    {
        SetCursorPos((int)x, (int)y); Thread.Sleep(150);
        mouse_event(2, 0, 0, 0, UIntPtr.Zero); Thread.Sleep(60); mouse_event(4, 0, 0, 0, UIntPtr.Zero);
        Thread.Sleep(500);
    }
    static void Click(AutomationElement e) { var r = e.Current.BoundingRectangle; ClickAt(r.X + r.Width / 2, r.Y + r.Height / 2); }

    static AutomationElement? Find(Process p, Condition c, int seconds = 10)
    {
        var end = DateTime.Now.AddSeconds(seconds);
        do
        {
            if (p.HasExited) return null;
            try
            {
                foreach (AutomationElement top in AutomationElement.RootElement.FindAll(TreeScope.Children, new PropertyCondition(AutomationElement.ProcessIdProperty, p.Id)))
                {
                    if (c is PropertyCondition pc && top.GetCurrentPropertyValue(pc.Property) is object v && v.Equals(pc.Value)) return top;
                    var e = top.FindFirst(TreeScope.Subtree, c);
                    if (e != null) return e;
                }
            }
            catch (ElementNotAvailableException) { }
            Thread.Sleep(300);
        } while (DateTime.Now < end);
        return null;
    }
    static Condition Id(string id) => new PropertyCondition(AutomationElement.AutomationIdProperty, id);
    static Condition Name(string n) => new PropertyCondition(AutomationElement.NameProperty, n);

    static AutomationElement MainWin(Process p) => Find(p, Id("MenuButton")) is { } mb ? TreeWalker.ControlViewWalker.GetParent(mb) is { } _ ? AutomationElement.FromHandle(p.MainWindowHandle) : mb : throw new Exception("không thấy cửa sổ");

    static Process Start()
    {
        var p = Process.Start(new ProcessStartInfo(exe) { UseShellExecute = false })!;
        Find(p, Id("MenuButton"), 60);
        Thread.Sleep(5000);
        p.Refresh();
        SetForegroundWindow(p.MainWindowHandle);
        return p;
    }

    static void Key(params byte[] ks)
    {
        foreach (var k in ks) keybd_event(k, 0, 0, UIntPtr.Zero);
        foreach (var k in ks.Reverse()) keybd_event(k, 0, 2, UIntPtr.Zero);
        Thread.Sleep(120);
    }

    static void TypeLetters(string s)
    {
        foreach (var ch in s)
        {
            if (ch == ' ') Key(0x20);
            else if (char.IsUpper(ch)) Key(0x10, (byte)ch);
            else if (char.IsDigit(ch)) Key((byte)ch);
            else Key((byte)char.ToUpperInvariant(ch));
        }
    }

    static void Go(Process p, string url)
    {
        var a = Find(p, Id("AddressBox"))!;
        Click(a);
        System.Windows.Clipboard.SetText(url);
        Key(0x11, 0x41); Key(0x11, 0x56); Key(0x0D);
        Thread.Sleep(4000);
    }

    static string AddressText(Process p) => Find(p, Id("AddressBox")) is { } a && a.TryGetCurrentPattern(ValuePattern.Pattern, out var vp) ? ((ValuePattern)vp).Current.Value : "";

    /// <summary>Bấm vào vùng trang web theo tỉ lệ (0..1) của phần nội dung dưới thanh công cụ.</summary>
    static void ClickPage(Process p, double fx, double fy)
    {
        var w = AutomationElement.FromHandle(p.MainWindowHandle).Current.BoundingRectangle;
        var top = Find(p, Id("AddressBox"))!.Current.BoundingRectangle.Bottom + 50;
        ClickAt(w.X + w.Width * fx, top + (w.Bottom - 40 - top) * fy);
    }

    static bool Menu(Process p, string item)
    {
        Click(Find(p, Id("MenuButton"))!);
        var i = Find(p, Name(item), 5);
        if (i == null) { Console.WriteLine($"  không thấy mục menu \"{item}\""); Key(0x1B); return false; }
        Click(i);
        return true;
    }

    static string Wait(string key, Func<string, bool> ok, int seconds)
    {
        var end = DateTime.Now.AddSeconds(seconds);
        while (DateTime.Now < end)
        {
            lock (Got) if (Got.TryGetValue(key, out var v) && ok(v)) return v;
            Thread.Sleep(300);
        }
        lock (Got) return Got.GetValueOrDefault(key, "");
    }

    static void Server()
    {
        var l = new HttpListener();
        l.Prefixes.Add("http://localhost:8765/");
        l.Start();
        new Thread(() =>
        {
            while (true)
            {
                var c = l.GetContext();
                var path = c.Request.Url!.AbsolutePath;
                var q = c.Request.Url.Query.TrimStart('?');
                string html = "";
                if (path == "/type")
                    html = "<!DOCTYPE html><html lang='vi'><meta charset='utf-8'><title>Go thu</title><body style='margin:0'><input id='t' style='width:96vw;height:80vh;font-size:40px' oninput=\"fetch('/r/v?'+encodeURIComponent(this.value))\"></body>";
                else if (path == "/login")
                    html = "<!DOCTYPE html><html lang='vi'><meta charset='utf-8'><title>Dang nhap</title><body style='margin:0'><form action='/login' method='post'>" +
                           "<input id='u' name='username' autocomplete='username' style='display:block;width:90vw;height:28vh;font-size:30px'>" +
                           "<input id='p' name='password' type='password' style='display:block;width:90vw;height:28vh;font-size:30px'>" +
                           "<button style='display:block;width:90vw;height:20vh'>Đăng nhập</button></form>" +
                           "<script>setInterval(()=>fetch('/r/f?'+encodeURIComponent(u.value+'|'+p.value)),400)</script></body>";
                else if (path.StartsWith("/r/"))
                    lock (Got) Got[path[3..]] = Uri.UnescapeDataString(q);
                var b = Encoding.UTF8.GetBytes(html);
                c.Response.ContentType = "text/html; charset=utf-8";
                c.Response.OutputStream.Write(b);
                c.Response.Close();
            }
        }) { IsBackground = true }.Start();
    }

    /// <summary>Cho Chrome thật tạo hồ sơ mặc định, rồi thêm 1 dấu trang + 1 mật khẩu như khách đã lưu trong Chrome.</summary>
    static void PrepareChrome()
    {
        var chrome = new[] { @"C:\Program Files\Google\Chrome\Application\chrome.exe", @"C:\Program Files (x86)\Google\Chrome\Application\chrome.exe" }.FirstOrDefault(File.Exists);
        if (chrome == null) { Console.WriteLine("  máy không có Chrome"); return; }
        var ud = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), @"Google\Chrome\User Data");
        var p = Process.Start(new ProcessStartInfo(chrome, "--headless=new --no-first-run --disable-gpu about:blank") { UseShellExecute = false })!;
        Thread.Sleep(15000);
        foreach (var x in Process.GetProcessesByName("chrome")) try { x.Kill(true); } catch { }
        Thread.Sleep(3000);
        var def = Path.Combine(ud, "Default");
        File.WriteAllText(Path.Combine(def, "Bookmarks"), "{\"roots\":{\"bookmark_bar\":{\"type\":\"folder\",\"children\":[{\"type\":\"url\",\"name\":\"Hồng Đăng Studio\",\"url\":\"https://hongdangstudio.com/\"}]},\"other\":{\"type\":\"folder\",\"children\":[]}}}");
        using var d = JsonDocument.Parse(File.ReadAllText(Path.Combine(ud, "Local State")));
        var enc = Convert.FromBase64String(d.RootElement.GetProperty("os_crypt").GetProperty("encrypted_key").GetString()!);
        var key = ProtectedData.Unprotect(enc[5..], null, DataProtectionScope.CurrentUser);
        var nonce = RandomNumberGenerator.GetBytes(12); var pt = Encoding.UTF8.GetBytes("MatKhauTuChrome"); var ct = new byte[pt.Length]; var tg = new byte[16];
        using (var aes = new AesGcm(key, 16)) aes.Encrypt(nonce, pt, ct, tg);
        byte[] blob = [.. "v10"u8.ToArray(), .. nonce, .. ct, .. tg];
        using var db = WinSqlite.Open(Path.Combine(def, "Login Data"), true);
        var names = new List<string>(); var args = new List<object?>();
        foreach (var c in db.Query("PRAGMA table_info(logins)"))
        {
            var n = WinSqlite.Text(c[1]); var t = WinSqlite.Text(c[2]).ToUpperInvariant(); var nn = WinSqlite.Text(c[3]) == "1"; var df = c[4] != null;
            object? v = n switch
            {
                "origin_url" => "https://dangnhap.chrome-thu.vn/", "signon_realm" => "https://dangnhap.chrome-thu.vn/", "username_value" => "khach.chrome",
                "password_value" => blob, "blacklisted_by_user" => "0",
                _ => !nn || df ? null : t.Contains("BLOB") ? Array.Empty<byte>() : t.Contains("INT") ? "0" : "",
            };
            if (v != null) { names.Add(n); args.Add(v); }
        }
        db.Query($"INSERT INTO logins ({string.Join(",", names)}) VALUES ({string.Join(",", names.Select(_ => "?"))})", [.. args]);
        Console.WriteLine($"  Chrome {FileVersionInfo.GetVersionInfo(chrome).ProductVersion}: đã thêm 1 dấu trang, 1 mật khẩu vào hồ sơ thật");
    }

    static string VaultText()
    {
        var f = Path.Combine(dataDir, "vault.dat");
        return File.Exists(f) ? Encoding.UTF8.GetString(ProtectedData.Unprotect(File.ReadAllBytes(f), null, DataProtectionScope.CurrentUser)) : "";
    }

    [STAThread]
    static int Main(string[] a)
    {
        Console.OutputEncoding = Encoding.UTF8;
        SetProcessDPIAware();
        exe = a[0]; tag = a[1];
        dataDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "HDBrowser");
        if (Directory.Exists(dataDir)) Directory.Delete(dataDir, true);
        Console.WriteLine($"Màn hình {GetSystemMetrics(0)}x{GetSystemMetrics(1)}, bản {FileVersionInfo.GetVersionInfo(exe).ProductVersion}, Windows {Environment.OSVersion.Version}");
        Server();
        try { PrepareChrome(); } catch (Exception ex) { Console.WriteLine("  chuẩn bị Chrome lỗi: " + ex.Message); }

        var p = Start();
        Shot("1-mo");
        // 1. Bộ gõ: bấm nút E → V, gõ bằng bàn phím thật của Windows.
        var vn = Find(p, Id("VnButton"));
        Check("Có nút bộ gõ, nút Dịch, nút tiện ích trên thanh công cụ", vn != null && Find(p, Id("TranslateButton")) != null && Find(p, Id("ExtButton")) != null);
        if (vn != null) Click(vn);
        Thread.Sleep(800);
        Check("Bấm nút bộ gõ: bật gõ tiếng Việt", File.Exists(Path.Combine(dataDir, "settings.json")) && File.ReadAllText(Path.Combine(dataDir, "settings.json")).Contains("\"VnTypingOn\": true"));
        Go(p, "localhost:8765/type");
        ClickPage(p, 0.4, 0.3);
        TypeLetters("Tieengs Vieetj ddepj quas");
        var typed = Wait("v", v => v == "Tiếng Việt đẹp quá", 8);
        Check("Gõ phím thật (Telex) vào trang ra đúng chữ có dấu", typed == "Tiếng Việt đẹp quá", typed);
        Shot("2-bo-go");
        Click(Find(p, Id("VnButton"))!);

        // 2. Lưu mật khẩu, tự điền.
        Go(p, "localhost:8765/login");
        ClickPage(p, 0.4, 0.12);
        TypeLetters("khach");
        ClickPage(p, 0.4, 0.45);
        TypeLetters("MatKhau1");
        Key(0x0D);
        var save = Find(p, Name("Lưu"), 10);
        Shot("3-hoi-luu");
        Check("Đăng nhập: hiện hỏi lưu mật khẩu", save != null);
        if (save != null) Click(save);
        Thread.Sleep(1000);
        Check("Bấm Lưu: két (Windows mã hoá) có mật khẩu", VaultText().Contains("\"khach\"") && VaultText().Contains("MatKhau1"));
        Go(p, "localhost:8765/login");
        lock (Got) Got.Remove("f");
        ClickPage(p, 0.4, 0.12);
        var filled = Wait("f", v => v == "khach|MatKhau1", 8);
        Check("Mở lại, bấm vào ô tên: tự điền tên và mật khẩu", filled == "khach|MatKhau1", filled.Length > 0 ? filled.Split('|')[0] + "|" + (filled.EndsWith("|") ? "(trống)" : "(có)") : "");

        // 3. Dịch trang.
        Go(p, "https://example.com/");
        Thread.Sleep(2000);
        Click(Find(p, Id("TranslateButton"))!);
        Thread.Sleep(12000);
        var addr = AddressText(p);
        Shot("4-dich");
        Check("Bấm nút Dịch: chuyển sang bản dịch tiếng Việt", addr.Contains("translate.goog") && addr.Contains("_x_tr_tl=vi"), addr);

        // 4. Nhập từ Chrome thật.
        if (Menu(p, "Nhập dữ liệu từ Chrome, Cốc Cốc…"))
        {
            var imp = Find(p, Id("ImportButton"), 10);
            if (imp != null) Click(imp);
            Thread.Sleep(5000);
            var res = Find(p, Id("ResultText"))?.Current.Name ?? "";
            Shot("5-nhap-chrome");
            Check("Nhập từ Chrome: 1 dấu trang, 1 mật khẩu", res.Contains("1 dấu trang mới") && res.Contains("1 mật khẩu mới"), res);
            Key(0x1B);
            Thread.Sleep(800);
            Check("Thanh dấu trang có thư mục \"Từ Chrome\"; két có mật khẩu Chrome", Find(p, Name("\U0001F4C1 Từ Chrome"), 5) != null && VaultText().Contains("MatKhauTuChrome"));
        }

        // 5. Ctrl+D lưu dấu trang (bản 1.0.18 có thể sập ở đây).
        Go(p, "localhost:8765/type");
        ClickPage(p, 0.4, 0.3);
        Key(0x11, 0x44);
        Thread.Sleep(1500);
        Check("Ctrl+D: trình duyệt vẫn chạy, có dấu trang mới", !p.HasExited && Find(p, Name("Go thu"), 5) != null);

        // 6. Tiện ích Chrome Web Store.
        if (Menu(p, "Tiện ích mở rộng (Chrome Web Store)"))
        {
            var box = Find(p, Id("StoreLinkBox"), 10);
            if (box != null)
            {
                Click(box);
                System.Windows.Clipboard.SetText("https://chromewebstore.google.com/detail/dark-reader/eimadpbcbfnmbkopoojfekhnkhdbieeh");
                Key(0x11, 0x56);
                Click(Find(p, Id("StoreInstallButton"))!);
                var dlg = Find(p, new PropertyCondition(AutomationElement.ClassNameProperty, "#32770"), 40);
                Shot("6-hoi-cai");
                Check("Hỏi xác nhận cài tiện ích", dlg != null, dlg?.Current.Name ?? "");
                Key(0x0D);
                var item = Find(p, Name("Dark Reader"), 30);
                Shot("7-da-cai");
                Check("Cài Dark Reader: hiện trong danh sách tiện ích", item != null);
                Key(0x1B);
            }
            Thread.Sleep(800);
            Click(Find(p, Id("ExtButton"))!);
            var mi = Find(p, Name("Dark Reader"), 6);
            if (mi != null) Click(mi);
            var pop = Find(p, Name("Dark Reader – Tiện ích – Trình duyệt HD"), 10);
            Thread.Sleep(4000);
            Shot("8-bang-tien-ich");
            Check("Nút tiện ích → mở bảng điều khiển Dark Reader", pop != null);
        }

        // 7. Đóng, mở lại: dữ liệu còn, mở được khi đã có dấu trang.
        try { p.CloseMainWindow(); p.WaitForExit(15000); } catch { }
        foreach (var x in Process.GetProcessesByName("HDBrowser")) try { x.Kill(true); } catch { }
        Thread.Sleep(2000);
        p = Start();
        Check("Mở lại: trình duyệt chạy, còn dấu trang và thư mục", !p.HasExited && Find(p, Name("\U0001F4C1 Từ Chrome"), 8) != null);
        Shot("9-mo-lai");
        try { p.Kill(true); } catch { }
        Console.WriteLine($"Tổng: {bad} lỗi");
        return bad == 0 ? 0 : 1;
    }
}
