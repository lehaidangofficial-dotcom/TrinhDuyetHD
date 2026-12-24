// TẠM (xoá trước khi gộp): dùng trình duyệt như khách, bấm chuột thật từ ngoài, trên máy không có Git.
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows.Automation;
using System.Windows.Media.Imaging;
using System.Text.Json;

static class P
{
    [DllImport("user32.dll")] static extern bool SetCursorPos(int x, int y);
    [DllImport("user32.dll")] static extern void mouse_event(uint f, uint x, uint y, uint d, UIntPtr e);
    [DllImport("user32.dll")] static extern bool SetForegroundWindow(IntPtr h);
    [DllImport("user32.dll")] static extern bool SetProcessDPIAware();
    [DllImport("user32.dll")] static extern int GetSystemMetrics(int i);
    [DllImport("user32.dll")] static extern IntPtr GetDC(IntPtr h);
    [DllImport("gdi32.dll")] static extern IntPtr CreateCompatibleDC(IntPtr dc);
    [DllImport("gdi32.dll")] static extern IntPtr CreateCompatibleBitmap(IntPtr dc, int w, int h);
    [DllImport("gdi32.dll")] static extern IntPtr SelectObject(IntPtr dc, IntPtr o);
    [DllImport("gdi32.dll")] static extern bool BitBlt(IntPtr d, int x, int y, int w, int h, IntPtr s, int sx, int sy, int rop);
    [DllImport("user32.dll")] static extern void keybd_event(byte vk, byte scan, uint flags, UIntPtr e);

    static string exe = "", dataDir = "", tag = "";
    static string Settings => Path.Combine(dataDir, "settings.json");

    static void Shot(string name)
    {
        int w = GetSystemMetrics(0), h = GetSystemMetrics(1);
        var s = GetDC(IntPtr.Zero); var m = CreateCompatibleDC(s); var b = CreateCompatibleBitmap(s, w, h);
        SelectObject(m, b); BitBlt(m, 0, 0, w, h, s, 0, 0, 0x00CC0020);
        var src = System.Windows.Interop.Imaging.CreateBitmapSourceFromHBitmap(b, IntPtr.Zero, System.Windows.Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
        var enc = new JpegBitmapEncoder { QualityLevel = 60 };
        enc.Frames.Add(BitmapFrame.Create(src));
        using var ms = new MemoryStream(); enc.Save(ms);
        Console.WriteLine($"ANH|{tag}-{name}|{Convert.ToBase64String(ms.ToArray())}|HET");
    }

    static void Click(AutomationElement e)
    {
        var r = e.Current.BoundingRectangle;
        SetCursorPos((int)(r.X + r.Width / 2), (int)(r.Y + r.Height / 2)); Thread.Sleep(150);
        mouse_event(2, 0, 0, 0, UIntPtr.Zero); Thread.Sleep(50); mouse_event(4, 0, 0, 0, UIntPtr.Zero);
        Thread.Sleep(400);
    }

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

    static Process Start(string args = "")
    {
        var p = Process.Start(new ProcessStartInfo(exe, args) { UseShellExecute = false })!;
        Find(p, Id("MenuButton"), 40);
        Thread.Sleep(4000);
        return p;
    }

    static bool Menu(Process p, string item)
    {
        var b = Find(p, Id("MenuButton"));
        if (b == null) return false;
        Click(b);
        var i = Find(p, Name(item), 5);
        if (i == null) { Console.WriteLine($"  không thấy mục menu \"{item}\""); return false; }
        Click(i);
        return true;
    }

    static string Dialog(Process p, int seconds = 6)
    {
        var d = Find(p, new PropertyCondition(AutomationElement.ClassNameProperty, "#32770"), seconds);
        if (d == null) return "";
        var t = d.FindFirst(TreeScope.Children, Id("65535"));
        return d.Current.Name + ": " + (t?.Current.Name ?? "").Replace("\n", " ").Replace("\r", "");
    }

    static void Key(params byte[] ks)
    {
        foreach (var k in ks) keybd_event(k, 0, 0, UIntPtr.Zero);
        foreach (var k in ks.Reverse()) keybd_event(k, 0, 2, UIntPtr.Zero);
        Thread.Sleep(300);
    }

    static void Kill(Process p) { try { p.Kill(true); p.WaitForExit(8000); } catch { } Thread.Sleep(1500); }

    static string Theme()
    {
        if (!File.Exists(Settings)) return "KHÔNG CÓ FILE settings.json";
        using var d = JsonDocument.Parse(File.ReadAllText(Settings));
        return "DarkTheme=" + d.RootElement.GetProperty("DarkTheme") + ", có WindowLeft=" + d.RootElement.TryGetProperty("WindowLeft", out _);
    }

    [STAThread]
    static int Main(string[] a)
    {
        Console.OutputEncoding = System.Text.Encoding.UTF8;
        SetProcessDPIAware();
        exe = a[0]; tag = a[1];
        dataDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "HDBrowser");
        if (Directory.Exists(dataDir)) Directory.Delete(dataDir, true);
        try { using var g = Process.Start(new ProcessStartInfo("git", "--version") { UseShellExecute = false }); Console.WriteLine("MÁY NÀY VẪN CÓ GIT"); return 3; }
        catch (System.ComponentModel.Win32Exception) { Console.WriteLine("Máy không có Git: đúng"); }
        Console.WriteLine($"Màn hình {GetSystemMetrics(0)}x{GetSystemMetrics(1)}, bản {FileVersionInfo.GetVersionInfo(exe).ProductVersion}");
        var bad = 0;
        void Check(string n, bool ok, string d) { if (!ok) bad++; Console.WriteLine($"[{(ok ? "ĐẠT" : "LỖI")}] {n} — {d}"); }

        // 1. Máy mới cài: đổi sang giao diện sáng rồi máy tắt đột ngột (chưa đóng trình duyệt lần nào).
        var p = Start();
        Shot("1-mo-lan-dau");
        Menu(p, "Giao diện sáng");
        Thread.Sleep(1500);
        Kill(p);
        Check("Máy mới: đổi giao diện sáng thì lưu ngay", Theme().Contains("False"), Theme());
        p = Start();
        var mb = Find(p, Id("MenuButton"));
        if (mb != null) Click(mb);
        var kept = Find(p, Name("Giao diện tối"), 4) != null;
        Shot("2-mo-lai");
        Check("Mở lại vẫn là giao diện sáng", kept, kept ? "menu hiện \"Giao diện tối\" để đổi lại" : "quay về giao diện tối");
        Key(0x1B);

        // 2. Đổi trong bảng Cài đặt rồi đóng bình thường, mở lại.
        Kill(p);

        // 3. Menu GitHub khi không có Git: hai mục.
        foreach (var item in new[] { "Đẩy lên GitHub ngay", "Chọn thư mục GitHub (Tự động up)" })
        {
            p = Start();
            Menu(p, item);
            var d = Dialog(p);
            Shot(item.StartsWith("Đẩy") ? "3-day-len" : "4-chon-thu-muc");
            if (d.Contains("chưa có Git"))
            {
                Key(0x0D);
                Thread.Sleep(2000);
                Check($"Bấm \"{item}\"", !p.HasExited && Find(p, Id("MenuButton"), 5) != null, $"hộp báo: {d}; trình duyệt vẫn chạy: {!p.HasExited}");
            }
            else
            {
                // Bản cũ mở hộp chọn thư mục: chọn một thư mục chưa có Git, bấm Có để tạo repo.
                Console.WriteLine("  hộp đầu tiên: " + d);
                Directory.CreateDirectory(@"C:\thu-github");
                File.WriteAllText(@"C:\thu-github\a.txt", "a");
                System.Windows.Clipboard.SetText(@"C:\thu-github");
                Key(0x11, 0x56); Thread.Sleep(500);
                Key(0x0D); Thread.Sleep(2500);
                var q = Dialog(p, 3);
                Console.WriteLine("  hộp thứ hai: " + q);
                Shot(item.StartsWith("Đẩy") ? "3b" : "4b");
                for (var k = 0; k < 4 && !p.HasExited && !Dialog(p, 2).Contains("Tạo repo"); k++) { Key(0x0D); Thread.Sleep(1500); }
                Console.WriteLine("  hộp cuối trước khi bấm Có: " + (p.HasExited ? "(đã thoát)" : Dialog(p, 2)));
                Key(0x0D); Thread.Sleep(9000);
                Shot(item.StartsWith("Đẩy") ? "3c" : "4c");
                Check($"Bấm \"{item}\"", false, p.HasExited ? $"TRÌNH DUYỆT SẬP, mã thoát 0x{p.ExitCode:X}" : "không sập nhưng không có hộp báo cần Git: " + Dialog(p, 2));
            }
            Kill(p);
        }

        // 4. Đóng mở bình thường: vị trí cửa sổ được nhớ như cũ.
        p = Start();
        var close = Find(p, Id("CloseWindowButton"));
        if (close != null) Click(close);
        p.WaitForExit(15000);
        Check("Đóng bình thường: nhớ vị trí cửa sổ", File.Exists(Settings) && File.ReadAllText(Settings).Contains("\"WindowLeft\""), Theme());
        Kill(p);

        // 5. Ẩn danh với giao diện sáng.
        File.WriteAllText(Settings, "{\"DarkTheme\": false}");
        p = Start("--incognito");
        Thread.Sleep(3000);
        var nt = Find(p, Id("NewTabButton"));
        if (nt != null) Click(nt);
        Thread.Sleep(4000);
        Shot("5-an-danh-sang");
        Kill(p);
        Console.WriteLine($"Tổng: {bad} lỗi");
        return bad == 0 ? 0 : 1;
    }
}
