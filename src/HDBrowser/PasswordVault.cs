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
}

/// <summary>
/// Két mật khẩu cục bộ, mã hóa bằng Windows DPAPI (ProtectedData - CurrentUser).
/// Chỉ người dùng Windows hiện tại mới giải mã được.
/// </summary>
public static class PasswordVault
{
    static string VaultPath => Path.Combine(AppSettings.DataDir, "vault.dat");
    static readonly object Gate = new();

    public static List<PasswordEntry> LoadAll()
    {
        lock (Gate)
        {
            try
            {
                if (!File.Exists(VaultPath)) return [];
                var encrypted = File.ReadAllBytes(VaultPath);
                var plain = ProtectedData.Unprotect(encrypted, null, DataProtectionScope.CurrentUser);
                var json = Encoding.UTF8.GetString(plain);
                return JsonSerializer.Deserialize<List<PasswordEntry>>(json) ?? [];
            }
            catch
            {
                return [];
            }
        }
    }

    public static void SaveAll(List<PasswordEntry> entries)
    {
        lock (Gate)
        {
            Directory.CreateDirectory(AppSettings.DataDir);
            var json = JsonSerializer.Serialize(entries);
            var plain = Encoding.UTF8.GetBytes(json);
            var encrypted = ProtectedData.Protect(plain, null, DataProtectionScope.CurrentUser);
            File.WriteAllBytes(VaultPath, encrypted);
        }
    }

    public static void Upsert(string host, string username, string password)
    {
        if (string.IsNullOrWhiteSpace(host) || string.IsNullOrWhiteSpace(username)) return;
        var list = LoadAll();
        var existing = list.FirstOrDefault(e =>
            e.Host.Equals(host, StringComparison.OrdinalIgnoreCase) &&
            e.Username.Equals(username, StringComparison.OrdinalIgnoreCase));
        if (existing != null)
        {
            existing.Password = password;
            existing.UpdatedAt = DateTime.UtcNow;
        }
        else
        {
            list.Add(new PasswordEntry { Host = host, Username = username, Password = password });
        }
        SaveAll(list);
    }

    public static void Remove(string host, string username)
    {
        var list = LoadAll();
        list.RemoveAll(e =>
            e.Host.Equals(host, StringComparison.OrdinalIgnoreCase) &&
            e.Username.Equals(username, StringComparison.OrdinalIgnoreCase));
        SaveAll(list);
    }
}
