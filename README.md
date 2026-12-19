# Trình duyệt HD

Trình duyệt web nhẹ cho Windows, viết bằng C# .NET 8 WPF và Microsoft Edge WebView2. Logo "Lõi sáng".

## Tính năng chính

- Chặn quảng cáo ở mức mạng (EasyList + danh sách tên miền), kể cả quảng cáo YouTube trước và giữa video.
- Chặn cửa sổ quảng cáo bật lên, popunder, tab-under và chuyển hướng sang trang quảng cáo. Link do người dùng bấm thật vẫn mở bình thường.
- Tab ngủ để tiết kiệm RAM, có giới hạn RAM; nhớ và mở lại các tab của lần trước.
- Âm lượng và tắt tiếng riêng từng tab.
- Quét file tải về bằng Microsoft Defender; có thể tải qua AB Download Manager.
- Cửa sổ ẩn danh, thanh AI (ChatGPT, Claude, Gemini), giao diện sáng/tối.

## Cài đặt

Tải `HD-Setup-1.0.1.exe` ở mục [Releases](../../releases) và bấm đúp: bộ cài tự cài vào `%LOCALAPPDATA%\Programs\TrinhDuyetHD` (không cần quyền quản trị, không hỏi gì) rồi mở trình duyệt.

Cần có:
- Windows 10/11 64-bit
- [.NET 8 Desktop Runtime (x64)](https://dotnet.microsoft.com/download/dotnet/8.0)
- Microsoft Edge WebView2 Runtime (có sẵn trên Windows 11)

Cài im lặng bằng dòng lệnh: `HD-Setup-1.0.1.exe /VERYSILENT /OPENHD=1`

HD không tự đặt mình làm trình duyệt mặc định và không đổi cài đặt Windows.

## Tự build

```powershell
dotnet publish src\HDBrowser\HDBrowser.csproj -c Release -r win-x64 --self-contained false -o publish
& "$env:LOCALAPPDATA\Programs\Inno Setup 6\ISCC.exe" installer\HD.iss   # tạo dist\HD-Setup-1.0.1.exe
```

Tự kiểm tra: `HDBrowser.exe --self-test <thư mục kết quả>`. Đo tốc độ so với Edge/Chrome: `tools/bench`.

## Giấy phép

Phát hành theo giấy phép miễn phí [MIT License](LICENSE).
