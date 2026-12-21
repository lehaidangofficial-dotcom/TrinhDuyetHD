# Trình duyệt HD cho Android

Bản Android của [Trình duyệt HD](https://github.com/lehaidangofficial-dotcom/TrinhDuyetHD) (nhánh `android`, tách hẳn khỏi bản Windows ở nhánh `main`). Viết bằng Kotlin trên Android System WebView. Logo "Lõi sáng".

## Tính năng

- Chặn quảng cáo theo tên miền, đường dẫn và ẩn khung quảng cáo (ABPVN, EasyList, EasyPrivacy, hosts), tải lại danh sách mỗi tuần.
- Chặn cửa sổ bật lên, tự chuyển hướng sang trang quảng cáo, lớp phủ bẫy bấm, quảng cáo nổi; chặn quảng cáo YouTube (cùng mã với bản Windows).
- Nhiều tab, tab ngủ (tab nền không dùng thì giải phóng RAM, bấm lại mở đúng trang), nhớ và mở lại tab lần trước.
- Tab ẩn danh (hồ sơ riêng, xoá khi đóng; cần Android System WebView mới), giao diện sáng / tối.
- Thanh AI: ChatGPT, Gemini, Claude, đăng nhập bằng tài khoản của chính người dùng.
- Nút **Tông** trên trang xem video YouTube: đọc tông trên tiêu đề, tra kho tông hongdangstudio.com, hoặc nghe tiếng video đang phát ngay trong trang để dò tông (không tải gì từ YouTube) và góp kết quả chắc chắn vào kho.
- Tự kiểm tra bản mới (bản phát hành có thẻ `android-v…`), tải và mở trình cài đặt của Android.
- Không có tính năng tải video YouTube.

## Cài đặt

Tải `HD-Android.apk` ở mục [Releases](https://github.com/lehaidangofficial-dotcom/TrinhDuyetHD/releases) (bản có thẻ `android-v…`), mở file trên điện thoại và cho phép cài. Cần Android 7 trở lên.

## Tự build

```bash
./gradlew :core:test :app:assembleRelease
```

Mỗi lần đẩy lên nhánh `android` với số phiên bản mới (`appVersionName` trong `app/build.gradle.kts`), GitHub tự build, chạy bài kiểm tra trên máy ảo Android, ký APK bằng khóa trong GitHub Secrets và phát hành thẻ `android-v<số>`.

## Giấy phép

Phát hành theo giấy phép miễn phí [MIT License](LICENSE).
