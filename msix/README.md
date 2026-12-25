# Gói Microsoft Store (MSIX)

Chỉ dùng cho bản Store. Bản GitHub (`HD-Setup.exe`) không đổi gì.

1. Partner Center › app **Trình duyệt HD** (tên giữ chỗ cũ: HD Web Pro) › Product identity: chép 3 giá trị vào `identity.json`
   (`Package/Identity/Name`, `Package/Identity/Publisher`, `Package/Properties/PublisherDisplayName`), đúng từng chữ.
2. Đẩy lên nhánh `store`. GitHub Actions (`Store`) dựng gói, cài thử, chạy tự kiểm và bộ kiểm của Microsoft.
3. Tải `TrinhDuyetHD-<phiên bản>-store.msix` ở nhánh `store-goi` rồi nộp lên Partner Center.

`identity.json` còn trống thì chỉ ra gói thử (ký bằng chứng chỉ tạm), không nộp được.

Khác bản GitHub (xem `src/HDBrowser/Edition.cs`): không tự tải bộ cài từ GitHub (Store lo cập nhật), không có nút
Tải video, không có nút Chạy lệnh trong thanh AI, ẩn mục đẩy lên GitHub, không đọc thẳng tệp mật khẩu của Chrome/Cốc Cốc
(chỉ nhập dấu trang và tệp CSV), chưa có đồng bộ, hỏi trước khi nút Tông gửi dữ liệu, dữ liệu để trong thư mục riêng của gói.
