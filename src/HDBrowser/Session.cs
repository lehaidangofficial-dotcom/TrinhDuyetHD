using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace HDBrowser;

/// <summary>
/// Nhớ các tab đang mở để lần sau mở app thì mở lại đúng các tab đó (như "tiếp tục từ chỗ dừng"
/// của Chrome). Chỉ tab đang xem được tải ngay; các tab khác chờ tới khi bấm vào mới tải, nên
/// mở app vẫn nhanh. Không lưu cửa sổ ẩn danh.
/// </summary>
public sealed class Session
{
    public List<SessionTab> Tabs { get; set; } = [];
    public int Active { get; set; }

    static string FilePath => Path.Combine(AppSettings.DataDir, "session.json");

    public static Session? Load()
    {
        try
        {
            if (File.Exists(FilePath))
                return JsonSerializer.Deserialize(File.ReadAllText(FilePath), SessionJson.Default.Session);
        }
        catch
        {
        }
        return null;
    }

    public void Save()
    {
        try
        {
            Directory.CreateDirectory(AppSettings.DataDir);
            var tmp = FilePath + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(this, SessionJson.Default.Session));
            File.Move(tmp, FilePath, true);
        }
        catch
        {
        }
    }
}

public sealed class SessionTab
{
    public string Url { get; set; } = "";
    public string Title { get; set; } = "";
    public double Volume { get; set; } = -1; // -1: phiên bản cũ chưa lưu, dùng âm lượng mặc định
    public bool Muted { get; set; }
}

[JsonSerializable(typeof(Session))]
internal partial class SessionJson : JsonSerializerContext
{
}
