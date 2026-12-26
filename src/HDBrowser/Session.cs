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

    static readonly object Gate = new();
    static string? _lastJson;

    public void Save() => Write(JsonSerializer.Serialize(this, SessionJson.Default.Session));

    /// <summary>Lưu ở luồng nền (mỗi 30 giây): ghi đĩa chậm hoặc bị phần mềm diệt virus giữ thì cửa sổ không đơ.</summary>
    public void SaveInBackground()
    {
        var json = JsonSerializer.Serialize(this, SessionJson.Default.Session);
        if (json == _lastJson)
            return; // không đổi gì: khỏi ghi
        _ = Task.Run(() => Write(json));
    }

    static void Write(string json)
    {
        lock (Gate)
        {
            try
            {
                Directory.CreateDirectory(AppSettings.DataDir);
                var tmp = FilePath + ".tmp";
                File.WriteAllText(tmp, json);
                File.Move(tmp, FilePath, true);
                _lastJson = json;
            }
            catch
            {
            }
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
