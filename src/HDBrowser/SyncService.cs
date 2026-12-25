using System.IO;
using System.IO.Compression;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Windows;

namespace HDBrowser;

/// <summary>
/// Đồng bộ dấu trang và mật khẩu giữa các máy qua tài khoản Hồng Đăng (hongdangstudio.com).
/// Mã hoá đầu-cuối: dữ liệu được mã hoá ngay trên máy bằng "mật khẩu đồng bộ" riêng của người dùng
/// (PBKDF2-SHA256 600.000 vòng → AES-256-GCM). Máy chủ chỉ giữ một khối đã mã hoá, không đọc được.
/// Mục đồng bộ chỉ hiện khi máy chủ có dịch vụ (/api/hd-sync/info trả lời).
/// </summary>
public static class SyncService
{
    public static string BaseUrl { get; set; } = "https://hongdangstudio.com";
    const int Iterations = 600_000;
    static readonly byte[] Aad = "HD-SYNC-1"u8.ToArray();
    static string StatePath => Path.Combine(AppSettings.DataDir, "sync.dat");
    static readonly SemaphoreSlim Gate = new(1, 1);

    sealed class State
    {
        public string Session { get; set; } = "";
        public string Email { get; set; } = "";
        public string Key { get; set; } = "";   // khoá đã dẫn xuất (base64), cất bằng DPAPI
        public string Salt { get; set; } = "";
        public DateTime LastSync { get; set; }
        public string LastError { get; set; } = "";
    }

    public sealed class Payload
    {
        public int V { get; set; } = 1;
        public List<PasswordEntry> Passwords { get; set; } = [];
        public List<PasswordTombstone> DeletedPasswords { get; set; } = [];
        public List<BookmarkEntry> Bookmarks { get; set; } = [];
        public List<BookmarkTombstone> DeletedBookmarks { get; set; } = [];
    }

    static State Load()
    {
        try
        {
            if (File.Exists(StatePath))
                return JsonSerializer.Deserialize<State>(Encoding.UTF8.GetString(
                    ProtectedData.Unprotect(File.ReadAllBytes(StatePath), null, DataProtectionScope.CurrentUser))) ?? new();
        }
        catch { }
        return new();
    }

    static void Save(State s)
    {
        Directory.CreateDirectory(AppSettings.DataDir);
        File.WriteAllBytes(StatePath, ProtectedData.Protect(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(s)), null, DataProtectionScope.CurrentUser));
    }

    public static bool LoggedIn => Load().Session.Length > 0;
    public static bool Enabled { get { var s = Load(); return s.Session.Length > 0 && s.Key.Length > 0; } }
    public static string Email => Load().Email;
    public static DateTime LastSync => Load().LastSync;
    public static string LastError => Load().LastError;
    public static event Action? StatusChanged;

    static HttpClient Client(string? session)
    {
        var h = new HttpClientHandler { UseCookies = false, AllowAutoRedirect = false };
        var c = new HttpClient(h) { BaseAddress = new Uri(BaseUrl), Timeout = TimeSpan.FromSeconds(30) };
        c.DefaultRequestHeaders.UserAgent.ParseAdd("TrinhDuyetHD/" + App.VersionText);
        c.DefaultRequestHeaders.Accept.ParseAdd("application/json");
        if (!string.IsNullOrEmpty(session))
            c.DefaultRequestHeaders.Add("Cookie", "hds_session=" + session);
        return c;
    }

    // Gửi JSON có Content-Length (không dùng chunked) cho chắc với mọi máy chủ, proxy.
    static StringContent Json(object o) => new(JsonSerializer.Serialize(o), Encoding.UTF8, "application/json");

    static bool? _available;
    static DateTime _availableAt;

    /// <summary>Máy chủ đã có dịch vụ đồng bộ chưa (hỏi lại sau 10 phút).</summary>
    public static async Task<bool> AvailableAsync()
    {
        if (!Edition.Sync)
            return false;
        if (_available is { } a && DateTime.UtcNow - _availableAt < TimeSpan.FromMinutes(10))
            return a;
        try
        {
            using var c = Client(null);
            using var r = await c.GetAsync("/api/hd-sync/info");
            var ok = r.StatusCode == HttpStatusCode.OK && (await r.Content.ReadAsStringAsync()).Contains("\"ok\":true");
            _available = ok;
        }
        catch
        {
            _available = false;
        }
        _availableAt = DateTime.UtcNow;
        return _available.Value;
    }

    public static void ResetAvailability() => _available = null;

    /// <summary>Đăng nhập bằng tài khoản Hồng Đăng. Mật khẩu tài khoản không được lưu lại.</summary>
    public static async Task<string?> LoginAsync(string email, string password)
    {
        try
        {
            using var c = Client(null);
            using var r = await c.PostAsync("/api/market/login", Json(new { email = email.Trim(), password }));
            var body = await r.Content.ReadAsStringAsync();
            string? session = null;
            if (r.Headers.TryGetValues("Set-Cookie", out var cookies))
                foreach (var ck in cookies)
                    if (ck.StartsWith("hds_session=", StringComparison.Ordinal))
                        session = ck["hds_session=".Length..].Split(';')[0];
            if (!r.IsSuccessStatusCode || string.IsNullOrEmpty(session))
                return Message(body) ?? "Đăng nhập không thành công.";
            var s = Load();
            if (!s.Email.Equals(email.Trim(), StringComparison.OrdinalIgnoreCase)) { s.Key = ""; s.Salt = ""; }
            s.Session = session;
            s.Email = email.Trim();
            Save(s);
            StatusChanged?.Invoke();
            return null;
        }
        catch
        {
            return "Không kết nối được hongdangstudio.com. Kiểm tra mạng rồi thử lại.";
        }
    }

    static string? Message(string body)
    {
        try
        {
            using var d = JsonDocument.Parse(body);
            return d.RootElement.TryGetProperty("message", out var m) ? m.GetString() : null;
        }
        catch { return null; }
    }

    public static void Logout()
    {
        try { File.Delete(StatePath); } catch { }
        StatusChanged?.Invoke();
    }

    sealed record Remote(int Version, string Salt, string Data);

    static async Task<Remote?> GetRemoteAsync(string session)
    {
        using var c = Client(session);
        using var r = await c.GetAsync("/api/hd-sync");
        if (r.StatusCode == HttpStatusCode.Unauthorized)
            throw new UnauthorizedAccessException();
        r.EnsureSuccessStatusCode();
        using var d = JsonDocument.Parse(await r.Content.ReadAsStringAsync());
        var root = d.RootElement;
        var ver = root.TryGetProperty("version", out var v) && v.TryGetInt32(out var vi) ? vi : 0;
        var salt = root.TryGetProperty("salt", out var sa) ? sa.GetString() ?? "" : "";
        var data = root.TryGetProperty("data", out var da) ? da.GetString() ?? "" : "";
        return ver == 0 || data.Length == 0 ? new Remote(ver, "", "") : new Remote(ver, salt, data);
    }

    static byte[] Derive(string passphrase, byte[] salt) =>
        Rfc2898DeriveBytes.Pbkdf2(Encoding.UTF8.GetBytes(passphrase), salt, Iterations, HashAlgorithmName.SHA256, 32);

    public static string Encrypt(Payload p, byte[] key)
    {
        var json = JsonSerializer.SerializeToUtf8Bytes(p);
        using var ms = new MemoryStream();
        using (var gz = new GZipStream(ms, CompressionLevel.Optimal, true)) gz.Write(json);
        var plain = ms.ToArray();
        var nonce = RandomNumberGenerator.GetBytes(12);
        var ct = new byte[plain.Length];
        var tag = new byte[16];
        using (var aes = new AesGcm(key, 16)) aes.Encrypt(nonce, plain, ct, tag, Aad);
        return Convert.ToBase64String([.. nonce, .. ct, .. tag]);
    }

    public static Payload Decrypt(string data, byte[] key)
    {
        var all = Convert.FromBase64String(data);
        if (all.Length < 28) throw new CryptographicException("Dữ liệu đồng bộ hỏng.");
        var plain = new byte[all.Length - 28];
        using (var aes = new AesGcm(key, 16)) aes.Decrypt(all.AsSpan(0, 12), all.AsSpan(12, all.Length - 28), all.AsSpan(all.Length - 16), plain, Aad);
        using var gz = new GZipStream(new MemoryStream(plain), CompressionMode.Decompress);
        using var outMs = new MemoryStream();
        gz.CopyTo(outMs);
        return JsonSerializer.Deserialize<Payload>(outMs.ToArray()) ?? new();
    }

    /// <summary>
    /// Đặt mật khẩu đồng bộ. Lần đầu (máy chủ chưa có dữ liệu): tạo khoá mới. Máy thứ hai: phải nhập đúng
    /// mật khẩu đồng bộ đã đặt ở máy đầu (kiểm tra bằng cách giải mã thử). Trả về lỗi, hoặc null nếu được.
    /// </summary>
    public static async Task<string?> SetPassphraseAsync(string passphrase)
    {
        if (passphrase.Length < 8)
            return "Mật khẩu đồng bộ cần ít nhất 8 ký tự.";
        var s = Load();
        if (s.Session.Length == 0)
            return "Hãy đăng nhập trước.";
        try
        {
            var remote = await GetRemoteAsync(s.Session);
            byte[] salt;
            if (remote is { Data.Length: > 0 })
            {
                salt = Convert.FromBase64String(remote.Salt);
                var key = await Task.Run(() => Derive(passphrase, salt));
                try { Decrypt(remote.Data, key); }
                catch { return "Mật khẩu đồng bộ không đúng với mật khẩu đã đặt ở máy khác."; }
                s.Key = Convert.ToBase64String(key);
            }
            else
            {
                salt = RandomNumberGenerator.GetBytes(16);
                s.Key = Convert.ToBase64String(await Task.Run(() => Derive(passphrase, salt)));
            }
            s.Salt = Convert.ToBase64String(salt);
            Save(s);
            StatusChanged?.Invoke();
            return await SyncAsync();
        }
        catch (UnauthorizedAccessException)
        {
            s.Session = "";
            Save(s);
            return "Phiên đăng nhập đã hết, hãy đăng nhập lại.";
        }
        catch (Exception ex)
        {
            return "Không đồng bộ được: " + ex.Message;
        }
    }

    static CancellationTokenSource? _soon;

    /// <summary>Đồng bộ sau vài giây (gộp nhiều thay đổi liền nhau thành một lần).</summary>
    public static async Task SyncSoonAsync()
    {
        if (!Enabled) return;
        _soon?.Cancel();
        var cts = _soon = new CancellationTokenSource();
        try { await Task.Delay(8000, cts.Token); }
        catch { return; }
        await SyncAsync();
    }

    /// <summary>Gộp dữ liệu trên máy với dữ liệu trên máy chủ rồi ghi lại cả hai phía. Trả về lỗi, hoặc null.</summary>
    public static async Task<string?> SyncAsync()
    {
        if (!await Gate.WaitAsync(0))
            return null; // đang đồng bộ
        var s = Load();
        try
        {
            if (s.Session.Length == 0 || s.Key.Length == 0)
                return "Chưa bật đồng bộ.";
            var key = Convert.FromBase64String(s.Key);
            for (var attempt = 0; attempt < 4; attempt++)
            {
                var remote = await GetRemoteAsync(s.Session);
                Payload? theirs = null;
                if (remote is { Data.Length: > 0 })
                {
                    if (remote.Salt != s.Salt)
                        return Fail(s, "Mật khẩu đồng bộ đã được đổi ở máy khác. Hãy nhập lại mật khẩu đồng bộ.", clearKey: true);
                    try { theirs = Decrypt(remote.Data, key); }
                    catch { return Fail(s, "Không giải mã được dữ liệu trên máy chủ. Hãy nhập lại mật khẩu đồng bộ.", clearKey: true); }
                }
                var mine = await OnUi(LocalPayload);
                var merged = Merge(mine, theirs ?? new Payload());
                await OnUi(() => ApplyLocal(merged));
                if (theirs != null && Same(merged, theirs))
                    break; // máy chủ đã đủ
                var data = Encrypt(merged, key);
                using var c = Client(s.Session);
                using var r = await c.PutAsync("/api/hd-sync", Json(new { baseVersion = remote?.Version ?? 0, salt = s.Salt, data }));
                if (r.StatusCode == HttpStatusCode.Conflict)
                    continue; // máy khác vừa ghi: đọc lại rồi gộp lần nữa
                if (r.StatusCode == HttpStatusCode.Unauthorized)
                    throw new UnauthorizedAccessException();
                if (!r.IsSuccessStatusCode)
                    return Fail(s, Message(await r.Content.ReadAsStringAsync()) ?? $"Máy chủ báo lỗi {(int)r.StatusCode}.");
                break;
            }
            s.LastSync = DateTime.UtcNow;
            s.LastError = "";
            Save(s);
            StatusChanged?.Invoke();
            return null;
        }
        catch (UnauthorizedAccessException)
        {
            s.Session = "";
            return Fail(s, "Phiên đăng nhập đã hết, hãy đăng nhập lại.");
        }
        catch (Exception ex)
        {
            return Fail(s, "Không đồng bộ được: " + ex.Message);
        }
        finally
        {
            Gate.Release();
        }
    }

    static string Fail(State s, string msg, bool clearKey = false)
    {
        if (clearKey) s.Key = "";
        s.LastError = msg;
        Save(s);
        StatusChanged?.Invoke();
        return msg;
    }

    static Task<T> OnUi<T>(Func<T> f) => Application.Current?.Dispatcher is { } d ? d.InvokeAsync(f).Task : Task.FromResult(f());
    static Task OnUi(Action f) => Application.Current?.Dispatcher is { } d ? d.InvokeAsync(f).Task : Task.Run(f);

    static Payload LocalPayload()
    {
        var v = PasswordVault.LoadData();
        return new Payload
        {
            Passwords = v.Entries,
            DeletedPasswords = v.Deleted,
            Bookmarks = App.Settings.Bookmarks.Select(b => new BookmarkEntry { Title = b.Title, Url = b.Url, Folder = b.Folder, Added = b.Added }).ToList(),
            DeletedBookmarks = App.Settings.BookmarkDeleted.ToList(),
        };
    }

    /// <summary>Gộp hai phía: mục sửa sau cùng thắng; mục bị xoá sau lần sửa cuối thì xoá ở cả hai phía.</summary>
    public static Payload Merge(Payload a, Payload b)
    {
        static string PK(string h, string u) => h.ToLowerInvariant() + "\n" + u;
        var pw = new Dictionary<string, PasswordEntry>();
        foreach (var e in a.Passwords.Concat(b.Passwords))
        {
            var k = PK(e.Host, e.Username);
            if (!pw.TryGetValue(k, out var cur) || e.UpdatedAt > cur.UpdatedAt)
                pw[k] = new PasswordEntry { Host = e.Host, Username = e.Username, Password = e.Password, UpdatedAt = e.UpdatedAt, LastUsed = cur != null && cur.LastUsed > e.LastUsed ? cur.LastUsed : e.LastUsed };
        }
        var pdel = new Dictionary<string, PasswordTombstone>();
        foreach (var t in a.DeletedPasswords.Concat(b.DeletedPasswords))
        {
            var k = PK(t.Host, t.Username);
            if (!pdel.TryGetValue(k, out var cur) || t.DeletedAt > cur.DeletedAt) pdel[k] = t;
        }
        foreach (var (k, t) in pdel.ToList())
        {
            if (pw.TryGetValue(k, out var e))
            {
                if (t.DeletedAt >= e.UpdatedAt) pw.Remove(k);
                else pdel.Remove(k); // thêm lại sau khi xoá
            }
        }
        static string BK(string f, string u) => f + "\n" + u;
        var bm = new Dictionary<string, BookmarkEntry>();
        foreach (var e in a.Bookmarks.Concat(b.Bookmarks))
        {
            var k = BK(e.Folder, e.Url);
            if (!bm.TryGetValue(k, out var cur) || e.Added > cur.Added) bm[k] = e;
        }
        var bdel = new Dictionary<string, BookmarkTombstone>();
        foreach (var t in a.DeletedBookmarks.Concat(b.DeletedBookmarks))
        {
            var k = BK(t.Folder, t.Url);
            if (!bdel.TryGetValue(k, out var cur) || t.DeletedAt > cur.DeletedAt) bdel[k] = t;
        }
        foreach (var (k, t) in bdel.ToList())
        {
            if (bm.TryGetValue(k, out var e))
            {
                if (t.DeletedAt >= e.Added) bm.Remove(k);
                else bdel.Remove(k);
            }
        }
        // Giữ thứ tự dấu trang của máy này trước, mục mới từ máy khác nối sau.
        var order = a.Bookmarks.Concat(b.Bookmarks).Select(e => BK(e.Folder, e.Url)).Distinct().Where(bm.ContainsKey).ToList();
        return new Payload
        {
            Passwords = pw.Values.OrderBy(e => e.Host).ThenBy(e => e.Username).ToList(),
            DeletedPasswords = pdel.Values.ToList(),
            Bookmarks = order.Select(k => bm[k]).ToList(),
            DeletedBookmarks = bdel.Values.ToList(),
        };
    }

    static bool Same(Payload x, Payload y) =>
        JsonSerializer.Serialize(Normalize(x)) == JsonSerializer.Serialize(Normalize(y));

    static object Normalize(Payload p) => new
    {
        pw = p.Passwords.OrderBy(e => e.Host).ThenBy(e => e.Username).Select(e => new { e.Host, e.Username, e.Password, e.UpdatedAt }),
        pd = p.DeletedPasswords.OrderBy(e => e.Host).ThenBy(e => e.Username).Select(e => new { e.Host, e.Username, e.DeletedAt }),
        bm = p.Bookmarks.Select(e => new { e.Folder, e.Url, e.Title, e.Added }),
        bd = p.DeletedBookmarks.OrderBy(e => e.Folder).ThenBy(e => e.Url).Select(e => new { e.Folder, e.Url, e.DeletedAt }),
    };

    static void ApplyLocal(Payload p)
    {
        var v = PasswordVault.LoadData();
        var changed = JsonSerializer.Serialize(Normalize(new Payload { Passwords = v.Entries, DeletedPasswords = v.Deleted })) !=
                      JsonSerializer.Serialize(Normalize(new Payload { Passwords = p.Passwords, DeletedPasswords = p.DeletedPasswords }));
        if (changed)
            PasswordVault.SaveData(new VaultData { Entries = p.Passwords, Deleted = p.DeletedPasswords });
        var bmChanged = JsonSerializer.Serialize(Normalize(new Payload { Bookmarks = App.Settings.Bookmarks, DeletedBookmarks = App.Settings.BookmarkDeleted })) !=
                        JsonSerializer.Serialize(Normalize(new Payload { Bookmarks = p.Bookmarks, DeletedBookmarks = p.DeletedBookmarks }));
        if (bmChanged)
        {
            App.Settings.Bookmarks = p.Bookmarks;
            App.Settings.BookmarkDeleted = p.DeletedBookmarks;
            App.Settings.Save();
            foreach (Window w in Application.Current.Windows)
                if (w is MainWindow m) m.RenderBookmarks();
        }
    }

    /// <summary>Đồng bộ định kỳ khi đã bật (mở app sau 20 giây, rồi 30 phút một lần).</summary>
    public static void StartBackground()
    {
        _ = Task.Run(async () =>
        {
            await Task.Delay(TimeSpan.FromSeconds(20));
            while (true)
            {
                if (Enabled && !SelfTest.Running)
                    await SyncAsync();
                await Task.Delay(TimeSpan.FromMinutes(30));
            }
        });
    }
}
