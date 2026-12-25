using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace HDBrowser;

/// <summary>Một hồ sơ trình duyệt khác tìm thấy trên máy (Chrome hoặc Cốc Cốc).</summary>
public sealed class ImportSource
{
    public required string Browser { get; init; }   // "Chrome" | "Cốc Cốc"
    public required string ProfileName { get; init; }
    public required string ProfileDir { get; init; }
    public required string UserDataDir { get; init; }
    public string Label => $"{Browser} – {ProfileName}";
    public override string ToString() => Label;
}

public sealed class ImportResult
{
    public int BookmarksFound, BookmarksAdded;
    public int PasswordsFound, PasswordsAdded, PasswordsUnreadable;
    public List<string> Notes { get; } = [];
}

/// <summary>
/// Nhập dấu trang và mật khẩu từ Chrome, Cốc Cốc (cùng người dùng Windows, đọc tệp trên máy, không gửi đi đâu).
/// Mật khẩu Chromium được mã hoá bằng khoá trong "Local State" (khoá này Windows DPAPI giữ cho đúng người dùng).
/// Bản Chrome mới mã hoá thêm một lớp gắn với chính Chrome ("v20"): những mật khẩu đó không đọc được từ bên ngoài,
/// khi ấy người dùng xuất tệp CSV từ trang mật khẩu của Chrome rồi nhập tệp đó.
/// </summary>
public static class BrowserImport
{
    /// <summary>Chỉ dùng khi tự kiểm tra: thư mục thay cho %LOCALAPPDATA%.</summary>
    public static string? LocalAppDataOverride { get; set; }

    static string LocalAppData => LocalAppDataOverride ??
        System.Environment.GetFolderPath(System.Environment.SpecialFolder.LocalApplicationData);

    public static readonly (string Browser, string RelPath)[] Known =
    [
        ("Chrome", @"Google\Chrome\User Data"),
        ("Cốc Cốc", @"CocCoc\Browser\User Data"),
    ];

    public static List<ImportSource> FindSources()
    {
        var list = new List<ImportSource>();
        foreach (var (browser, rel) in Known)
        {
            var root = Path.Combine(LocalAppData, rel);
            if (!Directory.Exists(root))
                continue;
            var names = ProfileNames(root);
            var dirs = Directory.GetDirectories(root)
                .Where(d => Path.GetFileName(d) is "Default" || Path.GetFileName(d).StartsWith("Profile ", StringComparison.Ordinal))
                .Where(d => File.Exists(Path.Combine(d, "Bookmarks"))
#if !STORE
                    || File.Exists(Path.Combine(d, "Login Data"))
#endif
                )
                .OrderBy(d => Path.GetFileName(d) == "Default" ? "" : Path.GetFileName(d), StringComparer.OrdinalIgnoreCase);
            foreach (var d in dirs)
            {
                var id = Path.GetFileName(d);
                list.Add(new ImportSource
                {
                    Browser = browser,
                    ProfileName = names.TryGetValue(id, out var n) && n.Length > 0 ? n : id == "Default" ? "Hồ sơ chính" : id,
                    ProfileDir = d,
                    UserDataDir = root,
                });
            }
        }
        return list;
    }

    static Dictionary<string, string> ProfileNames(string root)
    {
        var map = new Dictionary<string, string>();
        try
        {
            using var doc = JsonDocument.Parse(File.ReadAllText(Path.Combine(root, "Local State")));
            if (doc.RootElement.TryGetProperty("profile", out var p) && p.TryGetProperty("info_cache", out var ic) && ic.ValueKind == JsonValueKind.Object)
                foreach (var prop in ic.EnumerateObject())
                    if (prop.Value.TryGetProperty("name", out var n) && n.ValueKind == JsonValueKind.String)
                        map[prop.Name] = n.GetString() ?? "";
        }
        catch
        {
        }
        return map;
    }

    // ------------------------------------------------------------------ dấu trang

    public sealed record ImportedBookmark(string Title, string Url, string Folder);

    /// <summary>Đọc tệp Bookmarks (JSON) của Chromium. Chỉ lấy link http/https.</summary>
    public static List<ImportedBookmark> ReadBookmarks(string profileDir, string topFolder)
    {
        var list = new List<ImportedBookmark>();
        var path = Path.Combine(profileDir, "Bookmarks");
        if (!File.Exists(path))
            return list;
        using var doc = JsonDocument.Parse(ReadShared(path));
        if (!doc.RootElement.TryGetProperty("roots", out var roots))
            return list;
        foreach (var (key, label) in new[] { ("bookmark_bar", ""), ("other", "Dấu trang khác"), ("synced", "Trên điện thoại") })
        {
            if (roots.TryGetProperty(key, out var node))
                Walk(node, label.Length == 0 ? topFolder : topFolder + "/" + label, list, 0);
        }
        return list;
    }

    static void Walk(JsonElement node, string folder, List<ImportedBookmark> list, int depth)
    {
        if (depth > 30 || list.Count > 20000 || !node.TryGetProperty("children", out var children) || children.ValueKind != JsonValueKind.Array)
            return;
        foreach (var c in children.EnumerateArray())
        {
            var type = c.TryGetProperty("type", out var t) ? t.GetString() : "";
            var name = (c.TryGetProperty("name", out var n) ? n.GetString() : "") ?? "";
            if (type == "url")
            {
                var url = (c.TryGetProperty("url", out var u) ? u.GetString() : "") ?? "";
                if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || uri.Scheme is not ("http" or "https") || url.Length > 4096)
                    continue;
                list.Add(new ImportedBookmark(Clean(name, 300) is { Length: > 0 } nm ? nm : url, url, folder));
            }
            else if (type == "folder")
                Walk(c, folder + "/" + FolderName(name), list, depth + 1);
        }
    }

    public static string FolderName(string name)
    {
        var n = Clean(name, 80).Replace('/', '∕');
        return n.Length == 0 ? "Thư mục" : n;
    }

    static string Clean(string s, int max)
    {
        var sb = new StringBuilder();
        foreach (var ch in s)
            if (!char.IsControl(ch)) sb.Append(ch);
        var r = sb.ToString().Trim();
        return r.Length > max ? r[..max] : r;
    }

    /// <summary>Thêm dấu trang chưa có (cùng địa chỉ trong cùng thư mục thì bỏ qua). Trả về số đã thêm.</summary>
    public static int MergeBookmarks(List<ImportedBookmark> items)
    {
        var have = new HashSet<string>(App.Settings.Bookmarks.Select(b => b.Folder + "\n" + b.Url));
        var added = 0;
        foreach (var b in items)
        {
            if (!have.Add(b.Folder + "\n" + b.Url))
                continue;
            App.Settings.Bookmarks.Add(new BookmarkEntry { Title = b.Title, Url = b.Url, Folder = b.Folder, Added = DateTime.UtcNow });
            added++;
        }
        return added;
    }

    // ------------------------------------------------------------------ mật khẩu

    public sealed record ImportedLogin(string Url, string Username, string Password);

#if !STORE
    /// <summary>Đọc mật khẩu đã lưu. unreadable: số mật khẩu bị khoá thêm lớp "v20" (Chrome mới) nên không đọc được.</summary>
    public static List<ImportedLogin> ReadPasswords(ImportSource src, out int unreadable, out string? error)
    {
        unreadable = 0;
        error = null;
        var list = new List<ImportedLogin>();
        byte[]? key = null;
        try { key = ReadMasterKey(src.UserDataDir); }
        catch (Exception ex) { error = "Không đọc được khoá mật khẩu: " + ex.Message; }
        foreach (var file in new[] { "Login Data", "Login Data For Account" })
        {
            var path = Path.Combine(src.ProfileDir, file);
            if (!File.Exists(path))
                continue;
            var tmp = Path.Combine(Path.GetTempPath(), "hd-import-" + Guid.NewGuid().ToString("N") + ".db");
            try
            {
                // Chrome đang mở thì tệp bị khoá ghi: chép ra bản tạm rồi đọc bản đó.
                File.WriteAllBytes(tmp, ReadShared(path));
                using var db = WinSqlite.Open(tmp);
                var rows = db.Query("SELECT origin_url, username_value, password_value FROM logins WHERE blacklisted_by_user = 0");
                foreach (var r in rows)
                {
                    var url = WinSqlite.Text(r[0]);
                    var user = WinSqlite.Text(r[1]);
                    var blob = r[2] as byte[] ?? [];
                    if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || uri.Scheme is not ("http" or "https") || blob.Length == 0)
                        continue;
                    var pw = Decrypt(blob, key, out var locked);
                    if (locked) { unreadable++; continue; }
                    if (pw == null) { unreadable++; continue; }
                    list.Add(new ImportedLogin(url, user, pw));
                }
            }
            catch (Exception ex)
            {
                error = $"Không đọc được tệp mật khẩu ({file}): {ex.Message}";
            }
            finally
            {
                try { File.Delete(tmp); } catch { }
            }
        }
        return list;
    }

#endif

    static byte[] ReadShared(string path)
    {
        using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        using var ms = new MemoryStream();
        fs.CopyTo(ms);
        return ms.ToArray();
    }

#if !STORE
    public static byte[]? ReadMasterKey(string userDataDir)
    {
        var path = Path.Combine(userDataDir, "Local State");
        if (!File.Exists(path))
            return null;
        using var doc = JsonDocument.Parse(ReadShared(path));
        if (!doc.RootElement.TryGetProperty("os_crypt", out var oc) || !oc.TryGetProperty("encrypted_key", out var ek) || ek.GetString() is not { Length: > 0 } b64)
            return null;
        var enc = Convert.FromBase64String(b64);
        if (enc.Length < 6 || Encoding.ASCII.GetString(enc, 0, 5) != "DPAPI")
            return null;
        return ProtectedData.Unprotect(enc[5..], null, DataProtectionScope.CurrentUser);
    }

    /// <summary>Giải mã một mật khẩu Chromium. locked = true khi là dạng "v20" (khoá gắn với chính Chrome).</summary>
    public static string? Decrypt(byte[] blob, byte[]? key, out bool locked)
    {
        locked = false;
        try
        {
            if (blob.Length > 3 && blob[0] == 'v' && blob[1] == '2' && blob[2] == '0')
            {
                locked = true;
                return null;
            }
            if (blob.Length > 3 + 12 + 16 && blob[0] == 'v' && blob[1] == '1' && (blob[2] == '0' || blob[2] == '1'))
            {
                if (key == null)
                    return null;
                var nonce = blob.AsSpan(3, 12);
                var tag = blob.AsSpan(blob.Length - 16);
                var ct = blob.AsSpan(15, blob.Length - 15 - 16);
                var plain = new byte[ct.Length];
                using var aes = new AesGcm(key, 16);
                aes.Decrypt(nonce, ct, tag, plain);
                return Encoding.UTF8.GetString(plain);
            }
            // Bản Chromium rất cũ: cả mật khẩu được DPAPI mã hoá trực tiếp.
            return Encoding.UTF8.GetString(ProtectedData.Unprotect(blob, null, DataProtectionScope.CurrentUser));
        }
        catch
        {
            return null;
        }
    }

    /// <summary>Mã hoá như Chromium (v10). Chỉ dùng trong tự kiểm tra để tạo tệp mẫu.</summary>
    public static byte[] EncryptV10(string password, byte[] key)
    {
        var nonce = RandomNumberGenerator.GetBytes(12);
        var pt = Encoding.UTF8.GetBytes(password);
        var ct = new byte[pt.Length];
        var tag = new byte[16];
        using var aes = new AesGcm(key, 16);
        aes.Encrypt(nonce, pt, ct, tag);
        return [.. "v10"u8.ToArray(), .. nonce, .. ct, .. tag];
    }
#endif

    /// <summary>
    /// Đọc tệp CSV mật khẩu xuất từ Chrome / Cốc Cốc / Edge / Firefox (có dòng tiêu đề: url, username, password).
    /// </summary>
    public static List<ImportedLogin> ReadPasswordCsv(string text, out string? error)
    {
        error = null;
        var rows = ParseCsv(text);
        var list = new List<ImportedLogin>();
        if (rows.Count == 0) { error = "Tệp trống."; return list; }
        var head = rows[0].Select(h => h.Trim().Trim('\uFEFF').ToLowerInvariant()).ToList();
        int Col(params string[] names) => head.FindIndex(h => names.Contains(h));
        int cu = Col("url", "origin_url", "login_uri", "website"), cn = Col("username", "login", "username_value", "login_username", "user"),
            cp = Col("password", "password_value", "login_password");
        if (cu < 0 || cp < 0)
        {
            error = "Không thấy cột url và password ở dòng đầu. Hãy dùng tệp CSV xuất từ trang mật khẩu của trình duyệt.";
            return list;
        }
        foreach (var r in rows.Skip(1))
        {
            string Get(int i) => i >= 0 && i < r.Count ? r[i] : "";
            var url = Get(cu).Trim();
            var pw = Get(cp);
            if (pw.Length == 0 || !Uri.TryCreate(url, UriKind.Absolute, out var uri) || uri.Scheme is not ("http" or "https"))
                continue;
            list.Add(new ImportedLogin(url, Get(cn).Trim(), pw));
        }
        return list;
    }

    static List<List<string>> ParseCsv(string text)
    {
        var rows = new List<List<string>>();
        var row = new List<string>();
        var cell = new StringBuilder();
        var quoted = false;
        for (var i = 0; i < text.Length; i++)
        {
            var ch = text[i];
            if (quoted)
            {
                if (ch == '"')
                {
                    if (i + 1 < text.Length && text[i + 1] == '"') { cell.Append('"'); i++; }
                    else quoted = false;
                }
                else cell.Append(ch);
            }
            else if (ch == '"') quoted = true;
            else if (ch == ',') { row.Add(cell.ToString()); cell.Clear(); }
            else if (ch == '\n' || ch == '\r')
            {
                if (ch == '\r' && i + 1 < text.Length && text[i + 1] == '\n') i++;
                row.Add(cell.ToString()); cell.Clear();
                if (row.Count > 1 || row[0].Length > 0) rows.Add(row);
                row = [];
            }
            else cell.Append(ch);
        }
        row.Add(cell.ToString());
        if (row.Count > 1 || row[0].Length > 0) rows.Add(row);
        return rows;
    }

    /// <summary>Đưa mật khẩu vào két của HD. Trả về số mục mới hoặc được cập nhật.</summary>
    public static int MergePasswords(IEnumerable<ImportedLogin> items)
    {
        var batch = items.Select(i => (Host: PasswordVault.HostOf(i.Url), i.Username, i.Password))
            .Where(i => i.Host.Length > 0).ToList();
        return PasswordVault.UpsertMany(batch);
    }

    /// <summary>Nhập từ một hồ sơ: dấu trang và/hoặc mật khẩu.</summary>
    public static ImportResult Import(ImportSource src, bool bookmarks, bool passwords)
    {
        var res = new ImportResult();
        if (bookmarks)
        {
            try
            {
                var items = ReadBookmarks(src.ProfileDir, "Từ " + src.Browser);
                res.BookmarksFound = items.Count;
                res.BookmarksAdded = MergeBookmarks(items);
                if (res.BookmarksAdded > 0)
                    App.Settings.Save();
            }
            catch (Exception ex)
            {
                res.Notes.Add("Không đọc được dấu trang: " + ex.Message);
            }
        }
#if !STORE
        if (passwords)
        {
            var items = ReadPasswords(src, out var unreadable, out var err);
            res.PasswordsFound = items.Count + unreadable;
            res.PasswordsUnreadable = unreadable;
            if (err != null) res.Notes.Add(err);
            res.PasswordsAdded = MergePasswords(items);
        }
#endif
        return res;
    }
}
