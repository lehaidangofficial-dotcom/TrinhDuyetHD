using System.IO;
using System.IO.Compression;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Web.WebView2.Core;

namespace HDBrowser;

/// <summary>
/// Cài tiện ích từ Chrome Web Store: tải gói CRX3 qua địa chỉ cập nhật công khai mà Chrome dùng,
/// kiểm tra chữ ký RSA của nhà phát triển và khớp mã tiện ích, giải nén rồi nạp vào WebView2.
/// WebView2 nạp được tiện ích nhưng không có thanh nút tiện ích như Chrome: bảng điều khiển (popup)
/// của tiện ích được mở trong một cửa sổ nhỏ riêng.
/// </summary>
public static class ChromeStore
{
    public static string ExtensionsDir => Path.Combine(AppSettings.DataDir, "Extensions");

    /// <summary>Địa chỉ tải gói (chỉ dùng khi tự kiểm tra để thử gói hỏng).</summary>
    public static Func<string, string>? DownloadUrlOverride { get; set; }

    /// <summary>Lấy mã tiện ích (32 chữ a–p) từ link Chrome Web Store hoặc mã dán thẳng.</summary>
    public static string? ParseId(string input)
    {
        input = (input ?? "").Trim();
        var m = System.Text.RegularExpressions.Regex.Match(input, @"(?<![a-p])([a-p]{32})(?![a-p])");
        return m.Success ? m.Groups[1].Value : null;
    }

    static string DownloadUrl(string id)
    {
        if (DownloadUrlOverride != null)
            return DownloadUrlOverride(id);
        var ver = "130.0.0.0";
        try { ver = CoreWebView2Environment.GetAvailableBrowserVersionString().Split(' ')[0]; } catch { }
        return "https://clients2.google.com/service/update2/crx?response=redirect&os=win&arch=x64&os_arch=x86_64&nacl_arch=x86-64" +
               $"&prod=chromecrx&prodchannel=&prodversion={ver}&lang=vi&acceptformat=crx3&x=id%3D{id}%26installsource%3Dondemand%26uc";
    }

    public sealed record Package(string Id, string Name, string Version, string Folder, string? Popup, string? Options, string PermissionsSummary);

    /// <summary>Tải, kiểm tra và giải nén. Chưa nạp vào trình duyệt.</summary>
    public static async Task<Package> DownloadAsync(string id, CancellationToken ct = default)
    {
        if (ParseId(id) != id)
            throw new InvalidOperationException("Mã tiện ích không hợp lệ.");
        using var http = new HttpClient(new HttpClientHandler { AllowAutoRedirect = true, MaxAutomaticRedirections = 5 }) { Timeout = TimeSpan.FromSeconds(90) };
        http.DefaultRequestHeaders.UserAgent.ParseAdd("Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/130.0.0.0 Safari/537.36");
        using var resp = await http.GetAsync(DownloadUrl(id), HttpCompletionOption.ResponseHeadersRead, ct);
        if (!resp.IsSuccessStatusCode)
            throw new InvalidOperationException($"Chrome Web Store không trả gói tiện ích (HTTP {(int)resp.StatusCode}). Có thể tiện ích đã bị gỡ hoặc chỉ dành cho Chrome.");
        var len = resp.Content.Headers.ContentLength ?? 0;
        if (len > 200_000_000)
            throw new InvalidOperationException("Gói tiện ích quá lớn.");
        var crx = await resp.Content.ReadAsByteArrayAsync(ct);
        if (crx.Length == 0)
            throw new InvalidOperationException("Không tải được gói tiện ích (trống). Tiện ích này có thể không cho tải ngoài Chrome.");
        var zip = VerifyCrx3(crx, id);
        return Unpack(id, zip, crx);
    }

    /// <summary>Kiểm tra gói CRX3: chữ ký RSA-SHA256 hợp lệ và khoá ký khớp mã tiện ích. Trả về phần ZIP.</summary>
    public static byte[] VerifyCrx3(byte[] crx, string expectedId)
    {
        if (crx.Length < 12 || Encoding.ASCII.GetString(crx, 0, 4) != "Cr24")
            throw new InvalidDataException("Tệp tải về không phải gói tiện ích Chrome.");
        var version = BitConverter.ToUInt32(crx, 4);
        if (version != 3)
            throw new InvalidDataException($"Gói tiện ích dạng cũ (CRX{version}) không được hỗ trợ.");
        var headerLen = (int)BitConverter.ToUInt32(crx, 8);
        if (headerLen <= 0 || 12L + headerLen > crx.Length)
            throw new InvalidDataException("Gói tiện ích hỏng.");
        var header = crx.AsSpan(12, headerLen).ToArray();
        var zip = crx.AsSpan(12 + headerLen).ToArray();

        var rsaProofs = new List<(byte[] Key, byte[] Sig)>();
        byte[]? signedHeaderData = null;
        foreach (var (field, val) in ReadProto(header))
        {
            if (field == 2) // sha256_with_rsa
            {
                byte[]? k = null, sg = null;
                foreach (var (f2, v2) in ReadProto(val))
                {
                    if (f2 == 1) k = v2;
                    else if (f2 == 2) sg = v2;
                }
                if (k != null && sg != null) rsaProofs.Add((k, sg));
            }
            else if (field == 10000)
                signedHeaderData = val;
        }
        if (signedHeaderData == null)
            throw new InvalidDataException("Gói tiện ích thiếu phần ký.");
        byte[]? crxId = null;
        foreach (var (f, v) in ReadProto(signedHeaderData))
            if (f == 1) crxId = v;
        if (crxId == null || crxId.Length != 16 || IdFromBytes(crxId) != expectedId)
            throw new InvalidDataException("Gói tải về không đúng tiện ích đã chọn.");

        var signed = new MemoryStream();
        signed.Write("CRX3 SignedData\0"u8);
        signed.Write(BitConverter.GetBytes((uint)signedHeaderData.Length));
        signed.Write(signedHeaderData);
        signed.Write(zip);
        var data = signed.ToArray();

        var verifiedByOwner = false;
        foreach (var (key, sig) in rsaProofs)
        {
            using var rsa = RSA.Create();
            try { rsa.ImportSubjectPublicKeyInfo(key, out _); }
            catch { continue; }
            if (!rsa.VerifyData(data, sig, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1))
                throw new InvalidDataException("Chữ ký gói tiện ích không hợp lệ (gói có thể đã bị sửa).");
            if (IdFromBytes(SHA256.HashData(key).AsSpan(0, 16).ToArray()) == expectedId)
                verifiedByOwner = true;
        }
        if (!verifiedByOwner)
            throw new InvalidDataException("Không xác minh được nhà phát triển của tiện ích.");
        return zip;
    }

    /// <summary>Khoá công khai của nhà phát triển (để ghi vào manifest, giữ đúng mã tiện ích).</summary>
    static byte[]? OwnerKey(byte[] crx, string id)
    {
        var headerLen = (int)BitConverter.ToUInt32(crx, 8);
        foreach (var (field, val) in ReadProto(crx.AsSpan(12, headerLen).ToArray()))
            if (field == 2)
                foreach (var (f2, v2) in ReadProto(val))
                    if (f2 == 1 && IdFromBytes(SHA256.HashData(v2).AsSpan(0, 16).ToArray()) == id)
                        return v2;
        return null;
    }

    static string IdFromBytes(byte[] b)
    {
        var sb = new StringBuilder(32);
        foreach (var x in b)
        {
            sb.Append((char)('a' + (x >> 4)));
            sb.Append((char)('a' + (x & 0xF)));
        }
        return sb.ToString();
    }

    /// <summary>Đọc protobuf tối giản: chỉ các trường dạng độ dài (wire type 2), bỏ qua varint.</summary>
    static IEnumerable<(int Field, byte[] Value)> ReadProto(byte[] buf)
    {
        var res = new List<(int, byte[])>();
        var i = 0;
        while (i < buf.Length)
        {
            var tag = ReadVarint(buf, ref i);
            var field = (int)(tag >> 3);
            var wire = (int)(tag & 7);
            if (wire == 2)
            {
                var len = (int)ReadVarint(buf, ref i);
                if (len < 0 || i + len > buf.Length) throw new InvalidDataException("Gói tiện ích hỏng.");
                res.Add((field, buf.AsSpan(i, len).ToArray()));
                i += len;
            }
            else if (wire == 0) ReadVarint(buf, ref i);
            else throw new InvalidDataException("Gói tiện ích hỏng.");
        }
        return res;
    }

    static ulong ReadVarint(byte[] b, ref int i)
    {
        ulong r = 0;
        for (var shift = 0; shift < 64; shift += 7)
        {
            if (i >= b.Length) throw new InvalidDataException("Gói tiện ích hỏng.");
            var x = b[i++];
            r |= (ulong)(x & 0x7F) << shift;
            if ((x & 0x80) == 0) return r;
        }
        throw new InvalidDataException("Gói tiện ích hỏng.");
    }

    static Package Unpack(string id, byte[] zip, byte[] crx)
    {
        var dir = Path.Combine(ExtensionsDir, id);
        var tmp = dir + ".tmp-" + Guid.NewGuid().ToString("N")[..8];
        Directory.CreateDirectory(tmp);
        try
        {
            using (var ms = new MemoryStream(zip))
            using (var za = new ZipArchive(ms, ZipArchiveMode.Read))
            {
                long total = 0;
                var root = Path.GetFullPath(tmp) + Path.DirectorySeparatorChar;
                foreach (var e in za.Entries)
                {
                    total += e.Length;
                    if (total > 500_000_000) throw new InvalidDataException("Tiện ích giải nén quá lớn.");
                    var dest = Path.GetFullPath(Path.Combine(tmp, e.FullName));
                    if (!dest.StartsWith(root, StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException("Gói tiện ích có đường dẫn không hợp lệ.");
                    if (e.FullName.EndsWith('/') || e.FullName.EndsWith('\\')) { Directory.CreateDirectory(dest); continue; }
                    Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
                    e.ExtractToFile(dest, true);
                }
            }
            // Thư mục "_metadata" là của Chrome Web Store; nạp dạng thư mục thì Chromium không nhận tên bắt đầu bằng "_".
            var meta = Path.Combine(tmp, "_metadata");
            if (Directory.Exists(meta)) Directory.Delete(meta, true);
            var manifestPath = Path.Combine(tmp, "manifest.json");
            if (!File.Exists(manifestPath)) throw new InvalidDataException("Gói tiện ích thiếu manifest.json.");
            var node = JsonNode.Parse(File.ReadAllText(manifestPath), documentOptions: new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true })!.AsObject();
            // Ghi khoá của nhà phát triển để tiện ích giữ đúng mã như trên Chrome Web Store.
            if (OwnerKey(crx, id) is { } key)
                node["key"] = Convert.ToBase64String(key);
            node.Remove("update_url");
            File.WriteAllText(manifestPath, node.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));

            var name = ResolveName(tmp, node["name"]?.GetValue<string>() ?? id, node["default_locale"]?.GetValue<string>());
            var ver = node["version"]?.GetValue<string>() ?? "";
            var action = node["action"] ?? node["browser_action"] ?? node["page_action"];
            var popup = action?["default_popup"]?.GetValue<string>();
            var options = node["options_page"]?.GetValue<string>() ?? node["options_ui"]?["page"]?.GetValue<string>();
            var perms = new List<string>();
            foreach (var k in new[] { "permissions", "host_permissions" })
                if (node[k] is JsonArray arr)
                    foreach (var p in arr) if (p is JsonValue v && v.TryGetValue<string>(out var ps)) perms.Add(ps);
            var permSummary = perms.Count == 0 ? "" : string.Join(", ", perms.Take(8)) + (perms.Count > 8 ? $" (+{perms.Count - 8})" : "");

            if (Directory.Exists(dir)) Directory.Delete(dir, true);
            Directory.Move(tmp, dir);
            return new Package(id, name, ver, dir, popup, options, permSummary);
        }
        catch
        {
            try { Directory.Delete(tmp, true); } catch { }
            throw;
        }
    }

    static string ResolveName(string dir, string name, string? locale)
    {
        if (!name.StartsWith("__MSG_", StringComparison.Ordinal) || !name.EndsWith("__", StringComparison.Ordinal))
            return name;
        var keyName = name[6..^2].ToLowerInvariant();
        foreach (var loc in new[] { "vi", locale ?? "en", "en", "en_US" })
        {
            var f = Path.Combine(dir, "_locales", loc, "messages.json");
            if (!File.Exists(f)) continue;
            try
            {
                using var doc = JsonDocument.Parse(File.ReadAllText(f));
                foreach (var p in doc.RootElement.EnumerateObject())
                    if (p.Name.ToLowerInvariant() == keyName && p.Value.TryGetProperty("message", out var m))
                        return m.GetString() ?? name;
            }
            catch { }
        }
        return name;
    }

    /// <summary>Đọc popup/options từ manifest của tiện ích đã cài (biết thư mục).</summary>
    public static (string? Popup, string? Options) ReadPages(string folder)
    {
        try
        {
            var node = JsonNode.Parse(File.ReadAllText(Path.Combine(folder, "manifest.json")), documentOptions: new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true });
            var action = node?["action"] ?? node?["browser_action"] ?? node?["page_action"];
            return (action?["default_popup"]?.GetValue<string>(), node?["options_page"]?.GetValue<string>() ?? node?["options_ui"]?["page"]?.GetValue<string>());
        }
        catch
        {
            return (null, null);
        }
    }

    /// <summary>Nạp gói đã giải nén vào hồ sơ trình duyệt và nhớ thư mục để mở bảng điều khiển sau này.</summary>
    public static async Task<CoreWebView2BrowserExtension> InstallAsync(CoreWebView2Profile profile, Package pkg)
    {
        // Bản cũ của cùng tiện ích: gỡ trước rồi nạp bản mới.
        foreach (var e in await profile.GetBrowserExtensionsAsync())
            if (e.Id == pkg.Id)
                await e.RemoveAsync();
        var ext = await profile.AddBrowserExtensionAsync(pkg.Folder);
        App.Settings.ExtensionFolders[ext.Id] = pkg.Folder;
        App.Settings.Save();
        return ext;
    }
}
