# Trình duyệt HD

Trình duyệt web nhẹ cho Windows, viết bằng C# .NET 8 WPF và Microsoft Edge WebView2. Logo "Lõi sáng".

[![Tải xuống từ Microsoft Store](https://get.microsoft.com/images/vi%20dark.svg)](https://apps.microsoft.com/detail/9PPBT2WG83GH)

## Tính năng chính

- Chặn quảng cáo ở mức mạng & ẩn khung CSS (ABPVN, EasyList, EasyPrivacy, hosts), kể cả quảng cáo YouTube trước và giữa video.
- Chặn cửa sổ quảng cáo bật lên, popunder, tab-under, lớp phủ bẫy click và quảng cáo nổi (catfish/sticky/floating). Link do người dùng bấm thật vẫn mở bình thường.
- Tab ngủ để tiết kiệm RAM, có giới hạn RAM; nhớ và mở lại các tab của lần trước.
- Âm lượng và tắt tiếng riêng từng tab.
- Quét file tải về bằng Microsoft Defender; có thể tải qua AB Download Manager.
- Nút **Tải video** (MP4 1080p / gốc / MP3) dùng `yt-dlp` + `ffmpeg` + `deno`. Máy chưa có thì trình duyệt hỏi một lần rồi tự tải từ trang phát hành chính thức, kiểm tra SHA-256 và cài vào `%LOCALAPPDATA%\HDBrowser\Tools`, không cần quyền quản trị (dành cho video bạn sở hữu hoặc được phép tải).
- Cửa sổ ẩn danh, thanh AI (ChatGPT, Claude, Gemini), giao diện sáng/tối.
- Nút **Tông** trên trang xem video YouTube: đọc tông trên tiêu đề, tra kho tông hongdangstudio.com, hoặc nghe tiếng video đang phát để dò tông (không tải gì từ YouTube).
- Tự cập nhật: tự hỏi bản mới tại mục Releases của kho này.

## Cài đặt

**Từ Microsoft Store:** [Trình duyệt HD trên Microsoft Store](https://apps.microsoft.com/detail/9PPBT2WG83GH). Bản này được Microsoft ký số và cập nhật qua Store. Bản Store thường ra sau bản trên GitHub và không có nút Tải video.

**Từ GitHub:** link tải cố định, luôn ra bản mới nhất:
https://github.com/lehaidangofficial-dotcom/TrinhDuyetHD/releases/latest/download/HD-Setup.exe

Bấm đúp `HD-Setup.exe` để cài (bộ cài đã gồm .NET 8). Cần Windows 10/11 64-bit và Microsoft Edge WebView2 Runtime (có sẵn trên Windows 11).

Cài im lặng bằng dòng lệnh: `HD-Setup.exe /VERYSILENT`

HD không tự đặt mình làm trình duyệt mặc định và không đổi cài đặt Windows.

## Tự build

```powershell
dotnet publish src\HDBrowser\HDBrowser.csproj -c Release -r win-x64 --self-contained true -o publish_setup
& "${env:ProgramFiles(x86)}\Inno Setup 6\ISCC.exe" HDBrowser.iss   # tạo dist\HD-Setup.exe
```

Mỗi lần đẩy lên `main` với số phiên bản mới (`HDBrowser.csproj` và `HDBrowser.iss`), GitHub tự build, chạy bài tự kiểm tra và phát hành bản mới kèm `HD-Setup.exe` và `update.json` (file trình duyệt đọc để tự cập nhật).

Tự kiểm tra: `HDBrowser.exe --self-test <thư mục kết quả>`. Đo tốc độ so với Edge/Chrome: `tools/bench`.

## Giấy phép

Phát hành theo giấy phép miễn phí [MIT License](LICENSE).
