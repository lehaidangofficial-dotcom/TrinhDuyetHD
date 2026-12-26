using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization.Metadata;

namespace HDBrowser;

/// <summary>Cài đặt của trình duyệt, lưu ở %LOCALAPPDATA%\HDBrowser\settings.json.</summary>
public sealed class AppSettings
{
    /// <summary>Tab không dùng quá số phút này thì tự ngủ. 0: không bao giờ.</summary>
    public double SleepMinutes { get; set; } = 10;

    /// <summary>Khi tổng RAM của trình duyệt vượt mức này (MB), tab cũ nhất được cho ngủ sâu. 0: tắt.</summary>
    public int RamLimitMb { get; set; } = 3072;

    public bool AdBlockEnabled { get; set; } = true;

    /// <summary>Bản Store: người dùng có cho nút Tông gửi tên bài, kết quả dò về máy chủ không. null: chưa hỏi.</summary>
    public bool? TongShare { get; set; }
    public bool UseAbDownloadManager { get; set; } = true;
    public bool ScanDownloads { get; set; } = true;
    public bool DeveloperExtensionsEnabled { get; set; } = true;
    public bool DarkTheme { get; set; } = true;
    public bool ShowAiPanel { get; set; }
    public string AiService { get; set; } = "chatgpt";
    /// <summary>Trang đang xem lần trước của từng AI (cuộc trò chuyện đang dở), để mở lại đúng chỗ.</summary>
    public Dictionary<string, string> AiLastUrls { get; set; } = [];
    public double AiPanelWidth { get; set; } = 420;
    public string AiProjectFolder { get; set; } = "";
    public string GitHubSyncFolder { get; set; } = "";
    public bool GitHubAutoSync { get; set; }
    public List<BookmarkEntry> Bookmarks { get; set; } = [];
    public bool HttpsOnlyMode { get; set; } = true;
    public bool AntiFingerprintEnabled { get; set; } = true;
    public bool AutoCleanOnExit { get; set; }
    public bool RestoreSessionOnStartup { get; set; } = true;
    public bool VerticalTabs { get; set; }
    public List<string> SavedSessionUrls { get; set; } = [];

    /// <summary>Bộ gõ tiếng Việt có sẵn: bật/tắt (mặc định tắt để không đụng Unikey/EVKey), kiểu gõ, kiểu đặt dấu.</summary>
    public bool VnTypingOn { get; set; }
    public string VnTypingMethod { get; set; } = "telex";
    public bool VnToneNewStyle { get; set; }
    /// <summary>Đã từng bật bộ gõ HD: chỉ khi đó Ctrl+Shift mới bật/tắt (tránh đụng phím tắt của Unikey).</summary>
    public bool VnTypingUsed { get; set; }

    /// <summary>Trình duyệt tự hỏi lưu mật khẩu và tự điền khi bấm vào ô đăng nhập.</summary>
    public bool PasswordManagerEnabled { get; set; } = true;
    /// <summary>Trang người dùng chọn "Không bao giờ lưu".</summary>
    public List<string> PasswordNeverHosts { get; set; } = [];

    /// <summary>Thư mục của từng tiện ích đã cài (mã tiện ích → thư mục), để mở bảng điều khiển của tiện ích.</summary>
    public Dictionary<string, string> ExtensionFolders { get; set; } = [];

    /// <summary>Dấu trang đã xoá (giữ lại một thời gian để máy khác đồng bộ xoá theo).</summary>
    public List<BookmarkTombstone> BookmarkDeleted { get; set; } = [];

    /// <summary>Âm lượng mặc định (0..1) cho tab mới và các lần mở lại; nhớ sau khi tắt trình duyệt.</summary>
    public double DefaultVolume { get; set; } = 1.0;

    /// <summary>Nơi app hỏi bản mới: file update.json đi kèm bản phát hành mới nhất trên GitHub.</summary>
    public const string DefaultUpdateUrl = "https://github.com/lehaidangofficial-dotcom/TrinhDuyetHD/releases/latest/download/update.json";

    /// <summary>Địa chỉ file JSON mô tả bản mới. Để trống thì dùng <see cref="DefaultUpdateUrl"/>.</summary>
    public string UpdateUrl { get; set; } = DefaultUpdateUrl;
    public DateTime LastUpdateCheck { get; set; }

    public double WindowLeft { get; set; } = double.NaN;
    public double WindowTop { get; set; } = double.NaN;
    public double WindowWidth { get; set; } = 1280;
    public double WindowHeight { get; set; } = 800;
    public bool WindowMaximized { get; set; }

    /// <summary>Thư mục dữ liệu. HD_DATA_DIR (chỉ dùng khi đo tốc độ) chuyển sang thư mục khác.</summary>
    public static string DataDir { get; } =
        Environment.GetEnvironmentVariable("HD_DATA_DIR") is { Length: > 0 } d ? d :
        // Bản Store: thư mục dữ liệu riêng của gói, gỡ app thì Windows xoá theo, không đụng dữ liệu bản GitHub.
        Edition.IsStore && Edition.PackageFamilyName() is { Length: > 0 } pfn
            ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Packages", pfn, "LocalState", "HDBrowser")
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "HDBrowser");

    static string FilePath => Path.Combine(DataDir, "settings.json");

    /// <summary>
    /// JSON không ghi được NaN: máy mới cài chưa có vị trí cửa sổ (NaN) làm hỏng cả lần lưu. Số nào chưa có
    /// giá trị thì bỏ khỏi file (đọc lại ra mặc định); các mục khác vẫn lưu, và bản cũ vẫn đọc được file.
    /// </summary>
    static JsonTypeInfo<AppSettings> SaveInfo => _saveInfo ??= (JsonTypeInfo<AppSettings>)new JsonSerializerOptions
    {
        WriteIndented = true,
        TypeInfoResolver = AppSettingsJson.Default.WithAddedModifier(t =>
        {
            foreach (var p in t.Properties)
                if (p.PropertyType == typeof(double))
                    p.ShouldSerialize = (_, v) => v is double d && double.IsFinite(d);
        }),
    }.GetTypeInfo(typeof(AppSettings));
    static JsonTypeInfo<AppSettings>? _saveInfo;

    public static AppSettings Load()
    {
        try
        {
            if (File.Exists(FilePath))
            {
                var loaded = JsonSerializer.Deserialize(File.ReadAllText(FilePath), AppSettingsJson.Default.AppSettings) ?? new();
                loaded.SleepMinutes = double.IsFinite(loaded.SleepMinutes) ? Math.Clamp(loaded.SleepMinutes, 0, 1440) : 10;
                loaded.RamLimitMb = Math.Clamp(loaded.RamLimitMb, 0, 131072);
                loaded.AiPanelWidth = double.IsFinite(loaded.AiPanelWidth) ? Math.Clamp(loaded.AiPanelWidth, 300, 900) : 420;
                loaded.WindowWidth = double.IsFinite(loaded.WindowWidth) ? Math.Clamp(loaded.WindowWidth, 400, 7680) : 1280;
                loaded.WindowHeight = double.IsFinite(loaded.WindowHeight) ? Math.Clamp(loaded.WindowHeight, 300, 4320) : 800;
                loaded.DefaultVolume = double.IsFinite(loaded.DefaultVolume) ? Math.Clamp(loaded.DefaultVolume, 0, 1) : 1;
                if (!UpdateChecker.IsHttpsUrl(loaded.UpdateUrl))
                    loaded.UpdateUrl = DefaultUpdateUrl; // bản cũ để trống: tự hỏi bản mới trên GitHub
                return loaded;
            }
        }
        catch
        {
            // File hỏng: dùng cài đặt mặc định, không làm phiền người dùng.
        }
        return new();
    }

    public void Save()
    {
        try
        {
            Directory.CreateDirectory(DataDir);
            var tmp = FilePath + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(this, SaveInfo));
            File.Move(tmp, FilePath, true);
        }
        catch
        {
        }
    }
}

public sealed class BookmarkEntry
{
    public string Title { get; set; } = "";
    public string Url { get; set; } = "";
    /// <summary>Thư mục, các cấp cách nhau bằng "/" (trống: nằm thẳng trên thanh dấu trang).</summary>
    public string Folder { get; set; } = "";
    public DateTime Added { get; set; }
}

public sealed class BookmarkTombstone
{
    public string Folder { get; set; } = "";
    public string Url { get; set; } = "";
    public DateTime DeletedAt { get; set; }
}

/// <summary>Đọc/ghi cài đặt bằng mã sinh sẵn (không dùng reflection): mở app nhanh hơn.</summary>
[System.Text.Json.Serialization.JsonSourceGenerationOptions(WriteIndented = true)]
[System.Text.Json.Serialization.JsonSerializable(typeof(AppSettings))]
internal partial class AppSettingsJson : System.Text.Json.Serialization.JsonSerializerContext
{
}
