# LapTool v1.2.31 · Bảng kiểm hồi quy 01.02

Mốc Git 5de17f3 trên main, nhánh mới commercial. Bản làm việc có thay đổi Office và Windows trong Deployment, hai script OfficeScan và UpgradeTask, build, API tiến trình, giao diện và EXE. HardwareService thay cách giải phóng bộ đếm CPU. Bản Rust, ý tưởng UI, dữ liệu graphify và cấu hình công cụ được giữ riêng trong bản sao.

Bản sao ngày 30/12/2026 tại %USERPROFILE%/LapTool-backups/baseline-5de17f3 gồm source.zip và sha256.json. Đã giải nén riêng và so khớp 516 file Git theo dõi hoặc chưa theo dõi, loại trừ file bị ignore và .git. SHA-256 EXE c88ad1dfe24013d35919e98b4a1c5b23ea71c8c8e8f0153ecc9ade9b323fe0ee. Đây là mốc phục hồi mã, chưa chứng nhận ổn định toàn bộ chức năng.

## Điều kiện chạy

Tạo bản ghi riêng cho mỗi lần thử, gồm ngày, mã bản build, SHA-256, Windows/build, model, quyền, WebView2, kết nối, vị trí EXE, ID ca, kết quả thực tế và bằng chứng đã ẩn dữ liệu cá nhân. Ghi Đạt, Lỗi, Chưa chạy hoặc Thiếu thiết bị. Hiện mọi ca dưới đây đều chưa chạy lại.

- A. VM Windows 11 x64 sạch, WebView2 có sẵn, tài khoản thường, có mạng, dữ liệu giả. Kiểm tra thêm Windows 10 x64 nếu đưa vào phạm vi hỗ trợ.
- B. VM sạch thiếu WebView2, thử khi có mạng và mất mạng. Không gỡ runtime trên máy chính.
- C. Laptop thử nghiệm Intel/AMD, thử USB có quyền ghi và chỉ đọc, offline và online, quyền thường và nâng quyền khi cần.
- D. VM có snapshot, ổ dữ liệu giả riêng, quyền quản trị. Khôi phục snapshot giữa các ca thay đổi hệ thống.

| ID | Môi trường | Thao tác | Kết quả cần thấy |
|---|---|---|---|
| 01 | A/B/C | Mở EXE duy nhất, đóng, mở lại | Hiện giao diện hoặc phương án dự phòng rõ ràng, không kẹt nền |
| 02 | A/C | Làm mới Tổng quan, xem thông số | CPU, RAM, GPU, SSD khớp thiết bị đối chiếu, thiếu cảm biến ghi chưa đọc được |
| 03 | C | Thử phím, LCD, âm thanh, mic, camera, touchpad | Từng mục lưu đúng đạt, lỗi, chưa kiểm, thiết bị thiếu không tự đạt |
| 04 | C | Ghi lỗi F5, mở lại cùng máy rồi đổi máy | Đúng ghi chú từng máy, USB chỉ đọc báo không lưu được |
| 05 | C | Xuất phiếu và HTML, mở lại | Có lỗi F5, đủ tiếng Việt và đúng serial, không lẫn máy |
| 06 | C | Chạy tải ngắn, dừng thủ công, kiểm tra tiến trình | Tải giảm sau dừng, không còn tiến trình test |
| 07 | A | Mô phỏng nhiệt nguy hiểm và pin giảm nhẹ bằng dữ liệu mẫu | Bảo vệ dừng khi nguy hiểm, pin giảm nhẹ chỉ đổi hiển thị |
| 08 | A/C | Xem BSOD với lịch sử rỗng và sự kiện đã biết | Báo đúng phạm vi và sự kiện, không kết luận máy tốt khi thiếu log |
| 09 | A/C | Tìm Office trong Tiện ích và mở Điện thoại | Không còn bộ cài Office trùng, tab Office riêng hoạt động |
| 10 | D | Quét driver, thử hủy trước cài | Phân biệt thiếu driver với lỗi thiết bị, hủy không đổi driver |
| 11 | D | Chọn gói văn phòng cơ bản | Chọn VLC và UniKey khi còn thiếu, không tự chọn EVKey hoặc 7-Zip |
| 12 | D | Quét ISO, hủy trước khi cài Windows | Đúng phiên bản, không thay đổi phân vùng hay tự khởi động lại |
| 13 | D | Quét Office x86, chọn x64, hủy gỡ | Cảnh báo xung đột và giữ bản cũ khi hủy |
| 14 | D | Cài LTSC 2024 từ bộ đã tải khi có quyền sử dụng | Xác nhận Word, Excel, PowerPoint và phiên bản sau cài |
| 15 | C | Mở Bảo hành với serial có và thiếu | Đúng hãng, không dùng serial giả hoặc nhầm máy |
| 16 | A/B | Kiểm tra cập nhật khi mất mạng | Báo lỗi rõ, EXE gốc còn chạy được |
