using System.Diagnostics;
using System.IO;

namespace HDBrowser;

/// <summary>Ghi mốc thời gian khởi động (chỉ khi đặt biến HD_TRACE = đường dẫn file), để đo tốc độ.</summary>
public static class StartupTrace
{
    static readonly string? File_ = Environment.GetEnvironmentVariable("HD_TRACE");
    static DateTime? _start;
    static DateTime Start => _start ??= Process.GetCurrentProcess().StartTime;
    static readonly object Gate = new();

    public static void Mark(string what)
    {
        if (string.IsNullOrEmpty(File_))
            return;
        var ms = (DateTime.Now - Start).TotalMilliseconds;
        lock (Gate)
            File.AppendAllText(File_, $"{ms,8:0} ms  {what}{Environment.NewLine}");
    }
}
