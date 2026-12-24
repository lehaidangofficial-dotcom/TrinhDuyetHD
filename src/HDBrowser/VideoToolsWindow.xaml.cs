using System.Windows;

namespace HDBrowser;

/// <summary>Hỏi một lần trước khi trình duyệt tự cài công cụ tải video còn thiếu.</summary>
public partial class VideoToolsWindow : Window
{
    /// <summary>Chỉ dùng khi tự kiểm tra: trả lời thay người dùng (danh sách công cụ còn thiếu) → cài?</summary>
    public static Func<IReadOnlyList<VideoTool>, bool>? TestAnswer { get; set; }

    public VideoToolsWindow(IReadOnlyList<VideoTool> missing, bool canSkip)
    {
        InitializeComponent();
        var total = VideoTools.Megabytes(missing.Sum(t => t.ApproxBytes));
        Heading.Text = $"Cần cài thêm công cụ tải video ({total} MB)";
        Intro.Text = "Máy này chưa có đủ công cụ. Bấm \"Cài giúp tôi\", trình duyệt tự cài rồi tải luôn video này. Chỉ cần làm một lần.";
        List.ItemsSource = missing.Select(t => new
        {
            t.Name,
            t.Purpose,
            Size = $"{VideoTools.Megabytes(t.ApproxBytes)} MB",
        }).ToList();
        Note.Text = "Phần mềm miễn phí, mã nguồn mở (" + string.Join(", ", missing.Select(t => $"{t.Name}: giấy phép {t.License}")) + "). " +
                    "Lấy từ trang phát hành chính thức trên GitHub, kiểm tra mã SHA-256 rồi mới dùng và tự cập nhật khi có bản mới. Không cần quyền quản trị.";
        LaterButton.Content = canSkip ? "Không cài, cứ tải" : "Để sau";
    }

    void Install_Click(object sender, RoutedEventArgs e) => DialogResult = true;

    public static bool Ask(Window owner, IReadOnlyList<VideoTool> missing, bool canSkip) =>
        TestAnswer?.Invoke(missing) ?? new VideoToolsWindow(missing, canSkip) { Owner = owner }.ShowDialog() == true;
}
