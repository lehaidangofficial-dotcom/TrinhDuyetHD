using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace HDBrowser;

public sealed class PasswordEntry
{
    public string Host { get; set; } = "";
    public string Username { get; set; } = "";
    public string Password { get; set; } = "";
    public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;
    public DateTime LastUsed { get; set; }
}

/// <summary>Mục đã xoá (giữ lại để khi đồng bộ, máy khác cũng xoá theo).</summary>
public sealed class PasswordTombstone
{
    public string Host { get; set; } = "";
    public string Username { get; set; } = "";
    public DateTime DeletedAt { get; set; }
}

public sealed class VaultData
{
    public List<PasswordEntry> Entries { get; set; } = [];
    public List<PasswordTombstone> Deleted { get; set; } = [];
}

/// <summary>
/// Két mật khẩu cục bộ, mã hóa bằng Windows DPAPI (ProtectedData - CurrentUser).
/// Chỉ người dùng Windows hiện tại mới giải mã được.
/// </summary>
public static class PasswordVault
{
    static string VaultPath => Path.Combine(AppSettings.DataDir, "vault.dat");
    static readonly object Gate = new();

    /// <summary>Có thay đổi trong két (để cửa sổ mật khẩu vẽ lại, đồng bộ chạy lại).</summary>
    public static event Action? Changed;

    public static string HostOf(string url) =>
        Uri.TryCreate(url, UriKind.Absolute, out var u) && u.Scheme is "http" or "https" ? u.IdnHost.ToLowerInvariant() : "";

    static string Key(string host, string user) => host.ToLowerInvariant() + "\n" + user;

    public static VaultData LoadData()
    {
        lock (Gate)
        {
            try
            {
                if (!File.Exists(VaultPath)) return new();
                var encrypted = File.ReadAllBytes(VaultPath);
                var plain = ProtectedData.Unprotect(encrypted, null, DataProtectionScope.CurrentUser);
                var json = Encoding.UTF8.GetString(plain);
                // Bản cũ (≤1.0.18) lưu một danh sách; bản mới lưu đối tượng có cả mục đã xoá.
                if (json.TrimStart().StartsWith('['))
                    return new VaultData { Entries = JsonSerializer.Deserialize<List<PasswordEntry>>(json) ?? [] };
                return JsonSerializer.Deserialize<VaultData>(json) ?? new();
            }
            catch
            {
                return new();
            }
        }
    }

    public static void SaveData(VaultData data, bool notify = true)
    {
        lock (Gate)
        {
            Directory.CreateDirectory(AppSettings.DataDir);
            // Mục đã xoá chỉ cần giữ một thời gian cho các máy khác kịp đồng bộ.
            data.Deleted.RemoveAll(d => d.DeletedAt < DateTime.UtcNow.AddDays(-180));
            var json = JsonSerializer.Serialize(data);
            var plain = Encoding.UTF8.GetBytes(json);
            var encrypted = ProtectedData.Protect(plain, null, DataProtectionScope.CurrentUser);
            var tmp = VaultPath + ".tmp";
            File.WriteAllBytes(tmp, encrypted);
            File.Move(tmp, VaultPath, true);
        }
        if (notify)
            Changed?.Invoke();
    }

    public static List<PasswordEntry> LoadAll() => LoadData().Entries;

    public static void SaveAll(List<PasswordEntry> entries)
    {
        var d = LoadData();
        d.Entries = entries;
        SaveData(d);
    }

    /// <summary>Mật khẩu đã lưu cho một trang (cùng tên miền, coi www. như nhau).</summary>
    public static List<PasswordEntry> Find(string host)
    {
        static string Bare(string h) => h.StartsWith("www.", StringComparison.OrdinalIgnoreCase) ? h[4..] : h;
        var b = Bare(host.ToLowerInvariant());
        return LoadAll().Where(e => Bare(e.Host.ToLowerInvariant()) == b)
            .OrderByDescending(e => e.LastUsed > e.UpdatedAt ? e.LastUsed : e.UpdatedAt).ToList();
    }

    public static void Upsert(string host, string username, string password) =>
        UpsertMany([(host, username, password)]);

    /// <summary>Thêm/cập nhật nhiều mục một lần. Trả về số mục mới hoặc có mật khẩu đổi.</summary>
    public static int UpsertMany(IEnumerable<(string Host, string Username, string Password)> items)
    {
        var d = LoadData();
        var changed = 0;
        foreach (var (host, username, password) in items)
        {
            if (string.IsNullOrWhiteSpace(host) || string.IsNullOrEmpty(password)) continue;
            var existing = d.Entries.FirstOrDefault(e =>
                e.Host.Equals(host, StringComparison.OrdinalIgnoreCase) &&
                e.Username.Equals(username, StringComparison.Ordinal));
            if (existing != null)
            {
                if (existing.Password == password) continue;
                existing.Password = password;
                existing.UpdatedAt = DateTime.UtcNow;
            }
            else
                d.Entries.Add(new PasswordEntry { Host = host.ToLowerInvariant(), Username = username, Password = password });
            d.Deleted.RemoveAll(t => Key(t.Host, t.Username) == Key(host, username));
            changed++;
        }
        if (changed > 0)
            SaveData(d);
        return changed;
    }

    public static void MarkUsed(string host, string username)
    {
        var d = LoadData();
        var e = d.Entries.FirstOrDefault(x => x.Host.Equals(host, StringComparison.OrdinalIgnoreCase) && x.Username == username);
        if (e == null) return;
        e.LastUsed = DateTime.UtcNow;
        SaveData(d, notify: false);
    }

    public static void Remove(string host, string username)
    {
        var d = LoadData();
        var n = d.Entries.RemoveAll(e =>
            e.Host.Equals(host, StringComparison.OrdinalIgnoreCase) &&
            e.Username.Equals(username, StringComparison.Ordinal));
        if (n == 0) return;
        d.Deleted.RemoveAll(t => Key(t.Host, t.Username) == Key(host, username));
        d.Deleted.Add(new PasswordTombstone { Host = host.ToLowerInvariant(), Username = username, DeletedAt = DateTime.UtcNow });
        SaveData(d);
    }
}
