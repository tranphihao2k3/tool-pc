# LapTool — Kế hoạch thương mại hóa

**Đã hoàn thành 2/59 · Đang làm 01.03 · Tiếp theo kiểm tra phụ thuộc bắc cầu, PawnIO, biểu tượng, font và quyền phân phối bộ cài ngoài.**

Mục tiêu là một file LapTool.exe dùng từ USB trên nhiều máy, phục vụ kiểm tra, thu mua, sửa chữa, cài đặt và bàn giao. Giữ C# và WebView2. FREE, PRO và BUSINESS dùng chung bản phát hành. Bản Rust tiếp tục tạm dừng.

## Cách thực hiện

- Làm theo mã tăng dần. Mỗi lần bắt đầu, chọn ô đầu tiên chưa hoàn thành và kiểm tra điều kiện của giai đoạn trước.
- Khi hoàn thành, đánh dấu [x], ghi ngày, commit hoặc đường dẫn bằng chứng vào nhật ký cuối file và cập nhật dòng trạng thái đầu file. Nếu bị chặn, ghi rõ vướng mắc và chỉ chuyển sang việc độc lập.
- Mỗi lần sửa desktop, kiểm tra chức năng cũ liên quan, chạy build.ps1 và kiểm tra LapTool.exe. Chỉ phát hành một file EXE. Không tự push hay phát hành khi chưa có yêu cầu.
- Dùng máy ảo có snapshot và dữ liệu giả cho thử nghiệm cài lại hệ điều hành, gỡ ứng dụng, đổi phân vùng và khôi phục. Không thử thao tác phá hủy trên máy làm việc.
- Giá, hạn mức, công nghệ mới và thời gian dưới đây là đề xuất. Chốt trước khi áp dụng cho khách hàng.

## 01 · Chốt phiên bản nền và bảo mật desktop · 1–2 tuần

- [x] 01.01 Kiểm tra git status, diff và file chưa theo dõi. Phân loại thay đổi Office, Windows, phần cứng và giao diện. Ghi nhận bản chạy ổn định, sao lưu cả phần chưa commit, tạo nhánh thương mại và thử khôi phục riêng. Không ghi đè công việc đang làm.
- [x] 01.02 Lập bảng kiểm hồi quy cho Tổng quan, thông số, test chức năng, ghi chú lỗi, báo cáo, Stress Test, BSOD, tiện ích, driver, ứng dụng, Windows, Office và bảo hành. Ghi điều kiện chạy trên Windows sạch, WebView2, quyền quản trị và USB.
- [ ] 01.03 Kiểm kê thư viện, driver, bộ cài và tài nguyên nhúng trong build.ps1. Ghi phiên bản, nguồn, giấy phép, quyền phân phối và thông báo bắt buộc cho LibreHardwareMonitorLib, DiskInfoToolkit, RAMSPDToolkit-NDD, HidSharp, BlackSharp.Core, WebView2 và các phụ thuộc. Thay thế thành phần chưa đủ quyền trước khi bán.
- [ ] 01.04 Kiểm tra quyền truy cập GitHub, bí mật trong mã và pipeline. Tách kho mã riêng khỏi nơi phân phối EXE, thay khóa từng bị lộ nếu có. Đảm bảo người dùng cũ vẫn cập nhật được.
- [ ] 01.05 Trong src/LocalApiServer.cs, giữ loopback, bỏ CORS wildcard, kiểm tra Host, Origin và phương thức, xác thực phiên ngẫu nhiên từng lần mở. Không đưa bí mật vào URL hoặc log. Kiểm thử yêu cầu thiếu quyền bị từ chối.
- [ ] 01.06 Trong src/Program.cs, giới hạn điều hướng WebView2, cửa sổ mới và cầu nối native. Chỉ nâng quyền khi cần. Xác nhận riêng trước khi đọc thông tin nhạy cảm, gỡ phần mềm, cài hệ điều hành hoặc ghi lên ổ đĩa.
- [ ] 01.07 Trong src/UpdateService.cs, bổ sung thông tin phát hành có chữ ký, SHA-256, kiểm tra chữ ký nhà phát hành và phiên bản. Thử file hỏng, sai chữ ký, gián đoạn tải và khôi phục bản tốt khi cập nhật lỗi.
- [ ] 01.08 Thiết lập CI build sạch, kiểm thử, ký số EXE và đóng dấu thời gian. Bảo vệ khóa ký ngoài source và EXE. Lưu kết quả kiểm tra chữ ký theo phiên bản.
- [ ] 01.09 Tách dần LapDoctor-UI.html thành pages, components, styles, services. Tách ToolsService.cs và HardwareService.cs theo chức năng. Giữ khả năng nhúng tài nguyên vào một EXE và kiểm tra sau từng lần tách.
- [ ] 01.10 Nghiệm thu bằng bản build sạch trên VM. API trái quyền bị từ chối, bản cập nhật sai bị chặn, báo cáo giữ ghi chú lỗi và Office chỉ có một tab riêng.

## 02 · Máy chủ, dữ liệu và bản quyền · 2–3 tuần

Điều kiện bắt đầu tích hợp là có bản nền khôi phục được. Kiến trúc đề xuất gồm desktop C# → API ASP.NET Core → PostgreSQL. Website dùng Next.js, TypeScript, Tailwind và shadcn/ui. Chỉ bổ sung Redis khi có nhu cầu.

- [ ] 02.01 Chốt gói theo bảng bên dưới, quy tắc hết hạn, giới hạn phiên, cấp thử và quyền offline. Cấp theo kỹ thuật viên hoặc cửa hàng, không khóa theo HWID máy khách.
- [ ] 02.02 Chuẩn bị tên miền, DNS, HTTPS, VPS Linux, Docker Compose, Caddy hoặc Nginx. Tách môi trường phát triển, thử nghiệm và vận hành. Cấu hình secrets, theo dõi lỗi, cảnh báo và sao lưu ngoài VPS.
- [ ] 02.03 Tạo schema, migration, ràng buộc và dữ liệu mẫu theo danh sách bảng bên dưới. Kiểm tra hai cửa hàng không thể đọc hay sửa dữ liệu của nhau.
- [ ] 02.04 Xây API đăng ký, xác nhận email, đăng nhập, đặt lại mật khẩu, đăng xuất, thu hồi phiên và giới hạn yêu cầu. Phân vai quản trị hệ thống, chủ cửa hàng, quản lý chi nhánh và kỹ thuật viên.
- [ ] 02.05 Xây đăng nhập QR một lần có thời hạn. Hiện máy và phiên cần xác nhận trên điện thoại. Thử hết hạn, hủy và quét lại. Không để lại mật khẩu hoặc phiên dài hạn trên máy khách.
- [ ] 02.06 Xây API cấp, đổi, gia hạn và thu hồi bản quyền. Mã kích hoạt dùng một lần, lưu dạng băm và che khi hiển thị. Máy chủ ký giấy phép, desktop chỉ giữ khóa công khai.
- [ ] 02.07 Quản lý số phiên đồng thời bằng giao dịch nguyên tử. Thử gửi tín hiệu mỗi 60 giây, giải phóng khi đóng, tự hết hạn khi treo và đăng xuất từ xa. Kiểm tra nhiều máy đăng nhập cùng lúc.
- [ ] 02.08 Cấp quyền offline có chữ ký và thời hạn. Thử PRO 72 giờ, BUSINESS 7 ngày. Thiết kế trao đổi yêu cầu và phản hồi qua điện thoại khi PC chưa có mạng. Ghi rõ giới hạn thu hồi và đếm phiên khi offline.
- [ ] 02.09 Tạo AuthService, CloudApiClient, SecureStorage, LicenseService, LicenseVerifier, SessionService và OfflineLicenseService trong desktop. Không lưu bí mật trên USB. Dọn thông tin phiên khi kết thúc.
- [ ] 02.10 Tạo FeatureGate kiểm tra quyền ở C# trước khi chạy tác vụ và kiểm tra lại trên API Cloud. UI hiển thị gói, thời hạn, phiên, trạng thái offline và lý do khóa. Mặc định FREE khi chưa xác thực.
- [ ] 02.11 Khi mất mạng hoặc hết hạn, cho tác vụ đang chạy kết thúc an toàn. Không khóa cảnh báo, nút dừng, bảo vệ nhiệt hay khả năng cứu dữ liệu.
- [ ] 02.12 Nghiệm thu trên nhiều VM với tài khoản FREE, thử, PRO, BUSINESS, hết hạn, bị khóa, mất mạng, đổi giờ, máy chủ ngừng hoạt động và vượt số phiên. Ghi kết quả từng ca.

## 03 · Trang quản trị hệ thống · 2–3 tuần

Chỉ kết nối dữ liệu thật sau khi có phân quyền và kiểm thử cách ly cửa hàng.

- [ ] 03.01 Xây admin portal, bắt buộc xác thực hai lớp cho quản trị viên, phân quyền theo hành động, ghi người thực hiện, thời điểm và thay đổi trước/sau.
- [ ] 03.02 Dashboard có doanh thu, khách trả phí, dùng thử, sắp hết hạn, phiên hoạt động, bất thường, giao dịch chờ và biểu đồ theo thời gian.
- [ ] 03.03 Quản lý khách hàng, tìm theo email, tên, điện thoại, cửa hàng. Xem lịch sử, khóa, mở khóa, tặng ngày và thu hồi phiên.
- [ ] 03.04 Quản lý key đơn lẻ hoặc hàng loạt, cấp thử, gia hạn, đổi gói, điều chỉnh hạn mức, chuyển nhân viên và xem lịch sử kích hoạt.
- [ ] 03.05 Quản lý gói và quyền tính năng từ danh sách có sẵn. Cho tạm dừng chức năng lỗi. Không cho chạy lệnh tùy ý từ xa.
- [ ] 03.06 Quản lý phiên trực tuyến, quyền offline đã cấp, thiết bị hiển thị tối thiểu, cảnh báo chia sẻ tài khoản và xử lý tranh chấp.
- [ ] 03.07 Quản lý bản phát hành đã ký, ghi chú, cập nhật tùy chọn hoặc bắt buộc, mở thử 5%, theo dõi lỗi, tạm dừng và khôi phục an toàn.
- [ ] 03.08 Thêm thông báo, hỗ trợ khách hàng, báo lỗi đã lọc dữ liệu riêng tư, cấu hình và tra cứu nhật ký quản trị.
- [ ] 03.09 Nghiệm thu bằng quy trình tạo cửa hàng → cấp PRO thủ công → đăng nhập QR → dùng trên hai máy → thu hồi → gia hạn. Kiểm tra mọi thay đổi có nhật ký.

**Mốc thử nội bộ** sau 03.09. Thử cấp key thủ công với dữ liệu giả. Trước khi thu tiền thật phải hoàn thành điều khoản, kiểm tra pháp lý, bảo mật và quy trình hỗ trợ.

## 04 · Website, thanh toán và cổng khách hàng · 1–2 tuần

- [ ] 04.01 Làm trang giới thiệu, tải EXE, phiên bản, hướng dẫn, bảng giá, câu hỏi thường gặp và liên hệ. Phân biệt phí LapTool với giấy phép Windows và Office.
- [ ] 04.02 Làm portal chủ cửa hàng gồm tài khoản, gói, hạn dùng, phiên, đăng xuất từ xa, nhân viên, vai trò, chi nhánh, hóa đơn và hỗ trợ.
- [ ] 04.03 Tạo đơn hàng, QR thanh toán và tích hợp thử payOS hoặc SePay. Xác minh webhook, mã đơn, số tiền và trạng thái ở máy chủ. Mỗi giao dịch chỉ được gia hạn một lần.
- [ ] 04.04 Bổ sung duyệt thủ công, đối soát, hoàn tiền, mã giảm giá, đại lý, lịch sử thanh toán và báo cáo doanh thu.
- [ ] 04.05 Gửi email xác nhận, nhắc hạn trước 7, 3 và 1 ngày. Đồng bộ quyền sau thanh toán mà không cần tải EXE khác.
- [ ] 04.06 Chuẩn bị điều khoản, chính sách riêng tư, lưu và xóa dữ liệu, đồng ý sao lưu, hoàn tiền, hỗ trợ. Rà soát giấy phép, thuế, hóa đơn và nghĩa vụ kinh doanh tại Việt Nam với người có chuyên môn.
- [ ] 04.07 Nghiệm thu trong môi trường thử nghiệm với giao dịch thành công, sai tiền, gửi trùng, đến muộn, hủy và hoàn tiền. Đối chiếu đơn hàng, bản quyền và nhật ký.

## 05 · Nghiệp vụ thu mua và bàn giao · 3–5 tuần cho phần ưu tiên

- [ ] 05.01 Chuẩn hóa từng kết quả thành đạt, lỗi xác nhận, nghi vấn hoặc chưa kiểm. Lưu nguồn, thời gian, thông số và kỹ thuật viên. Không tự cho đạt khi thiếu dữ liệu.
- [ ] 05.02 Nâng cấp EventLogService.cs. Phân tích WHEA, CPU, RAM, GPU/TDR, LiveKernelEvent, SSD/I/O, PCIe, ACPI, nguồn, BSOD và driver. Gom sự kiện cùng đợt, thống kê 7/30/90 ngày, ghi rõ lịch sử ngắn và hỗ trợ Minidump.
- [ ] 05.03 Đưa cảnh báo nghiêm trọng vào Cần chú ý khi mở tool, bấm xem bằng chứng và bài test xác minh. Pin hoặc sức khỏe SSD giảm thông thường chỉ làm nổi bật số sau giảm, không phát còi.
- [ ] 05.04 Tạo quy trình kiểm nhanh 5 phút, văn phòng 10 phút, gaming 20 phút, bàn giao 15 phút, sau sửa chữa 30 phút và treo tùy chỉnh. Hướng dẫn test thủ công, tự chạy bước phù hợp, ghi nhận bước bỏ qua.
- [ ] 05.05 Làm phiếu thu mua gồm cấu hình, ngoại hình, ốc, ảnh có đồng ý, lỗi, mức hoàn thành, điểm theo linh kiện và hạng A+/A/B+/B/C. Cho chỉnh tiêu chuẩn, giá nhập và phí sửa. Chưa đủ bài bắt buộc thì chưa chốt hạng.
- [ ] 05.06 Tạo ReportSyncService, lưu cục bộ khi mất mạng, đồng bộ có đồng ý, tránh trùng và xử lý serial thiếu hoặc trùng. So sánh lịch sử RAM, SSD, pin, GPU, màn hình và bảo hành.
- [ ] 05.07 Phiếu điện tử có logo, màu, địa chỉ, hotline, web, chữ ký và điều khoản bảo hành. QR dùng mã ngẫu nhiên, hết hạn, thu hồi được và che dữ liệu cá nhân. Thử xem trên điện thoại.
- [ ] 05.08 Bổ sung portal tra cứu lịch sử theo serial, quản lý phiếu, mẫu kiểm tra, bộ ứng dụng, thống kê lỗi, kỹ thuật viên và chi nhánh. Lưu ảnh và báo cáo riêng tư trên R2 hoặc S3.
- [ ] 05.09 Nghiệm thu một máy từ lúc tiếp nhận đến bàn giao, quay lại bảo hành và so sánh linh kiện. Thử mất mạng, đồng bộ lại, thu hồi QR và xóa dữ liệu.

## 06 · Thử nghiệm và phát hành

- [ ] 06.01 Kiểm thử laptop nhiều hãng, Intel/AMD, iGPU/dGPU, SATA/NVMe, máy thiếu mạng, Windows sạch và môi trường USB. Ghi rõ cấu hình đã thử và giới hạn hỗ trợ.
- [ ] 06.02 Trên VM kiểm tra cài Windows tại chỗ, USB, chọn phân vùng, BitLocker, driver, tự thiết lập và cài ứng dụng. Kiểm tra Office x86/x64, tải lại, offline, gỡ cũ có xác nhận và xác minh ứng dụng. Không suy rộng từ lần thử LTSC 2024 sang mọi phiên bản.
- [ ] 06.03 Thử ngắt mạng, mô phỏng mất điện trên VM, hết quyền giữa tác vụ, lỗi cập nhật và khôi phục database từ bản sao độc lập. Ghi thời gian phục hồi.
- [ ] 06.04 Rà soát quyền admin, cách ly dữ liệu, chữ ký, log, phụ thuộc, thông tin cá nhân và quy trình xử lý sự cố. Chặn phát hành nếu còn lỗi gây mất dữ liệu, sai quyền hoặc nguy hiểm phần cứng.
- [ ] 06.05 Mời 10–20 cửa hàng thử có thỏa thuận. Đo thời gian kiểm máy, lỗi chẩn đoán, tỷ lệ hoàn thành, nhu cầu offline, mức giá chấp nhận và phản hồi hỗ trợ.
- [ ] 06.06 Sửa lỗi, chạy lại bảng kiểm, chốt giá và giới hạn. Chuẩn bị hướng dẫn, kênh hỗ trợ, người trực, kế hoạch quay lui và xác nhận trước khi phát hành.
- [ ] 06.07 Phát hành một EXE đã ký theo từng nhóm. Theo dõi lỗi, tỷ lệ cập nhật, kích hoạt, gia hạn, chi phí và kiểm tra khôi phục định kỳ.

## 07 · Hàng đợi nâng cấp sau khi có phản hồi

- [ ] 07.01 Ưu tiên cao — kiểm tra VRAM và RAM có xác minh dữ liệu, theo dõi throttling nhiệt/điện, benchmark CPU/GPU cùng model và đo pin thực tế. Nghiệm thu bằng dữ liệu tham chiếu và giới hạn an toàn.
- [ ] 07.02 Ưu tiên cao — sao lưu và phục hồi driver, dữ liệu có đồng ý trước khi cài Windows, kho ứng dụng offline trên USB và bộ cài từng cửa hàng. Xác minh phục hồi trước khi cho phép xóa dữ liệu nguồn.
- [ ] 07.03 Ưu tiên vừa — đo tốc độ SSD có giới hạn ghi, kiểm tra USB-C và công suất nếu phần cứng hỗ trợ. Hiển thị không hỗ trợ khi thiếu cảm biến.
- [ ] 07.04 Thử định giá từ dữ liệu riêng của cửa hàng, hiển thị mẫu so sánh và độ tin cậy. Kỹ thuật viên quyết định giá cuối.
- [ ] 07.05 Thử AI giải thích lỗi dựa trên bằng chứng đã ẩn thông tin riêng tư. Đối chiếu với kỹ thuật viên, không tự kết luận hỏng linh kiện.

## Phụ lục A · Gói dịch vụ dự kiến

| Quyền | FREE | PRO | BUSINESS |
|---|---|---|---|
| Giá tháng / năm | 0đ | 99.000 / 799.000đ | 299.000 / 2.490.000đ |
| Tài khoản / phiên đồng thời | Không buộc đăng nhập | 1 / 2 | 5 / 10 |
| Quyền offline trả phí | — | 72 giờ | 7 ngày |
| Thông số, SSD, pin, test chức năng, tiện ích cơ bản | Có | Có | Có |
| Cảnh báo nghiêm trọng, tự dừng an toàn | Có | Có | Có |
| Stress Test | 5 phút | Đầy đủ | Đầy đủ |
| Treo độ bền, BSOD sâu, Minidump | — | Có | Có |
| Driver / cài ứng dụng | Quét / giới hạn | Đầy đủ | Đầy đủ |
| Windows, Office, sao lưu, thu mua | — | Có | Có |
| Phiếu kiểm tra | Cơ bản | Logo và QR | Logo và QR |
| Cloud mỗi tháng | — | 100 phiếu | 1.000 phiếu |
| Quy trình riêng | — | Cá nhân | Cửa hàng |
| Nhân viên, chi nhánh, thống kê | — | — | Có |

Thử PRO 7 ngày. ENTERPRISE báo giá riêng. Chưa bán vĩnh viễn. Không cắt quyền an toàn ở bất kỳ gói nào.

## Phụ lục B · Dữ liệu và vận hành

| Nhóm | Bảng dự kiến |
|---|---|
| Tổ chức | users, organizations, branches, memberships |
| Quyền | plans, features, plan_features, licenses, activation_codes, sessions, offline_grants |
| Kinh doanh | subscriptions, orders, payments, coupons |
| Kiểm tra | machines, inspections, test_results, reports |
| Quản trị | releases, announcements, audit_logs, support_tickets |

Không đồng bộ mật khẩu Wi-Fi, hồ sơ trình duyệt hoặc tài liệu riêng tư vào hệ thống quản lý. TelemetryService chỉ thu thống kê đã được đồng ý. Đặt thời hạn lưu cho báo cáo, ảnh, log và bản sao lưu. Khóa ký bản quyền và khóa ký bản phát hành phải được quản lý riêng.

Ngân sách tham khảo mỗi tháng gồm VPS 250–600 nghìn, lưu trữ 0–200 nghìn, email 0–200 nghìn và sao lưu 50–200 nghìn đồng. Tên miền 300–800 nghìn đồng/năm. Lấy báo giá riêng cho ký số, phí thanh toán, nhân sự và tư vấn. Xác nhận lại trước khi đặt mua.

## Nhật ký thực hiện

| Ngày | Mã việc | Kết quả và bằng chứng | Vướng mắc hoặc bước kế tiếp |
|---|---|---|---|
| 30/12/2026 | 01.01 | Nhánh commercial, [mốc khôi phục](docs/REGRESSION.md), 516/516 file khớp | Chưa chạy toàn bộ hồi quy |
| 30/12/2026 | 01.02 | [16 ca kiểm thử](docs/REGRESSION.md) | Thực thi theo từng thay đổi và tại 01.10 |
| 30/12/2026 | 01.03 | [Kiểm kê sơ bộ](docs/DEPENDENCIES.md) | Còn xác minh giấy phép, phụ thuộc và bộ cài ngoài |
| 30/12/2026 | 01.03 | [26 file khớp NuGet](docs/NUGET-HASHES.md), 7 liên kết nguồn trả HTTP 200, 51 mục cài ngoài. Build v1.2.31 và kiểm tra API thông báo trong EXE khớp 59.559 byte | Đã thêm Cài đặt → Giấy phép thư viện. Chưa thử trực tiếp trên giao diện và chưa duyệt quyền phân phối |
| 30/12/2026 | Tích hợp main | Đã ghép commercial vào main trên nền 3bf4703, build 1.2.34. Edge chạy thử UI Windows và Office với API giả, EXE quét Office thật. [Bốn mẫu UI](LapDoctor-UI-Concepts.html) để tham khảo riêng. | Tiếp tục 01.03 trên main. Chưa thử lại cài hệ điều hành hoặc Office. |
