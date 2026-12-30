# Nhật Ký Phiên Bản (Changelog) — LapTool (`LapLapCanTho.store`)

Toàn bộ lịch sử cập nhật tính năng, cải tiến giao diện và sửa lỗi phần cứng từ phiên bản đầu tiên **`v1.0.0`** đến **`v1.2.38`**.

---

## Bảng tổng hợp nhanh các phiên bản

| Phiên bản | Ngày | Nhóm thay đổi chính | Tóm tắt nổi bật |
| :--- | :---: | :--- | :--- |
| **[v1.2.38](#v1238--2026-12-31)** | 2026-12-31 | Cài Driver · Nhật ký lỗi BSOD | Dò driver **đa nguồn** (ASUS OEM · Lenovo OEM · NVIDIA Official · Windows Update · MS Catalog) kèm nhãn mức độ ưu tiên; mở rộng phân tích BSOD với giải mã tham số P1–P4 chi tiết theo chuẩn Microsoft Learn |
| **[v1.2.30](#v1230--2026-12-27)** | 2026-12-27 | Cài Driver · UI | Thêm tab **Cài Driver** tối giản: quét tức thì driver cơ bản từ Device Manager (`SetupAPI` ~0.12s), tự bắt driver thiếu/lỗi, tải & cài trực tiếp từ Microsoft Update/Catalog kèm tiến độ realtime & tự cập nhật trạng thái |
| **[v1.2.29](#v1229--2026-12-26)** | 2026-12-26 | QR Báo cáo · Cảm biến nhiệt | Thêm **Mã QR Báo cáo nhanh** offline 100% theo **Mẫu Thu laptop** & nhúng sẵn driver **PawnIO (Microsoft WHQL)** tự nạp offline + 5 tầng đọc nhiệt độ mọi Laptop/PC |
| **[v1.2.28](#v1228--2026-12-23)** | 2026-12-23 | Burn-In 24H | Thêm tùy chọn tick **Test VGA (3D)** (tắt để chạy 0% GPU), siết chặt tự ngắt quá nhiệt GPU cho cả iGPU/dGPU & tối ưu nền 3D mượt 30–60 FPS |
| **[v1.2.27](#v1227--2026-12-23)** | 2026-12-23 | UI · Tổng quan · Test | Chỉ số sức khỏe hiện `??` khi đang tải & hiệu ứng đếm tăng dần khi tải xong; làm gọn danh sách Test chức năng (bỏ dòng mô tả dài) |
| **[v1.2.26](#v1226--2026-12-23)** | 2026-12-23 | UI · Tiện ích PC · Test | 5 Preset tối ưu (5 màu + chạy từng bước + Khôi phục mặc định), nút Làm mới theo từng tab, 13 tag lỗi màn hình, Bỏ qua mục test không lưu phiếu, làm gọn UI Stress Test & làm nổi nút Bắt đầu/Tải về |
| **[v1.2.25](#v1225--2026-12-22)** | 2026-12-22 | Stress Test | Giữ nguyên thời lượng Stress GPU/FurMark người dùng chọn khi poll realtime |
| **[v1.2.24](#v1224--2026-12-21)** | 2026-12-21 | UI · Phần cứng · Apps | Thiết kế lại giao diện **Hardware Precision UI**, kiểm tra KMS, Face ID IR, điều khiển quạt Fan Control & icon ứng dụng |
| **[v1.2.23](#v1223--2026-12-21)** | 2026-12-21 | macOS | Báo cáo nhanh MacBook (CPU/GPU, True Tone, MDM bypass, iCloud) & test loa bằng YouTube |
| **[v1.2.22](#v1222--2026-12-21)** | 2026-12-21 | macOS | Ra mắt **LapDoctor Mac Edition** (Apple Silicon `arm64` & Intel `amd64`) |
| **[v1.2.21](#v1221--2026-12-20)** | 2026-12-20 | UI · Tools · Burn-In | Tinh chỉnh Swiss UI, bố cục Tiện ích PC 6 tab 1 cột, quét máy in USB trước khi có driver & telemetry Burn-In realtime |
| **[v1.2.20](#v1220--2026-12-15)** | 2026-12-15 | UI · Hiệu năng | Cập nhật giao diện và tối ưu hiệu năng toàn app |
| **[v1.2.19](#v1219--2026-12-15)** | 2026-12-15 | Burn-In · Vân tay · Apps | Burn-In 3 cấp độ giữ mát/êm quạt, quét vân tay Windows Hello 4 bước & nâng cấp trình tải bền bỉ |
| **[v1.2.18](#v1218--2026-12-14)** | 2026-12-14 | Burn-In · Apps | Cảnh báo mất mạng trong Burn-In 24H & sửa tải/cài Foxit Reader, LibreOffice |
| **[v1.2.17](#v1217--2026-12-14)** | 2026-12-14 | Ổ cứng SMART | Sửa đọc NVMe SMART qua Intel VMD/RST & hiệu chuẩn % sức khỏe SATA SSD khớp HD Sentinel |
| **[v1.2.16](#v1216--2026-12-14)** | 2026-12-14 | Media · Ổ cứng · CI | Studio Loa/Mic/Camera, ThinkPad 2 pin, chỉnh độ phân giải/EDID, engine SMART `DiskHealthLib`, tự động hóa GitHub Release |
| **[v1.2.15](#v1215--2026-12-13)** | 2026-12-13 | Cài ứng dụng | Thêm Hard Disk Sentinel Pro & BatteryMon (PassMark) vào kho Cài ứng dụng |
| **[v1.2.14](#v1214--2026-12-13)** | 2026-12-13 | Ổ cứng SMART | Giải mã chính xác thuộc tính hao mòn M.2 SATA / SATA SSD (`E6h/E7h/E9h/CAh/B1h/A9h/ADh/F5h`) |
| **[v1.2.13](#v1213--2026-12-13)** | 2026-12-13 | Test chức năng | Thêm test phím click vật lý Touchpad & danh sách Wi-Fi + Speed Test |
| **[v1.2.12](#v1212--2026-12-13)** | 2026-12-13 | Cài đặt | Thiết kế lại trang Cài đặt dạng lưới 2 cột cân đối, thẻ chọn font trực quan |
| **[v1.2.11](#v1211--2026-12-13)** | 2026-12-13 | Cài đặt | Tùy chỉnh Font chữ, tỷ lệ giao diện (85–125%), độ đậm chữ & mật độ hiển thị |
| **[v1.2.10](#v1210--2026-12-13)** | 2026-12-13 | Tiện ích PC | Bật/Tắt có thể hoàn tác cho Windows Update, Firewall & Windows Defender + trang web giới thiệu `index.html` |
| **[v1.2.9](#v129--2026-12-13)** | 2026-12-13 | Setup · Docs | Lệnh chạy nhanh `irm nexgzone.top \| iex`, Thiết lập máy mới VN, Kho hình nền 4K, đo `SEQ1M Q8T1`, fix pin >100% |
| **[v1.2.8](#v128--2026-12-12)** | 2026-12-12 | Âm thanh | Điều khiển cân bằng loa Trái/Phải (L/R) realtime ở tầng Windows Core Audio khi phát nhạc YouTube |
| **[v1.2.7](#v127--2026-12-12)** | 2026-12-12 | Test chức năng | Test loa YouTube, test chạm vân tay WinBio, làm gọn test màn hình LCD |
| **[v1.2.6](#v126--2026-12-12)** | 2026-12-12 | GPU Stress | Sửa nhận diện FurMark 2 CLI/fallback, đồng bộ trạng thái & nút tải FurMark 2 |
| **[v1.2.5](#v125--2026-12-12)** | 2026-12-12 | BIOS | Phát hiện mật khẩu BIOS (Supervisor/Power-On) qua WMI Lenovo/HP/Dell & cảnh báo ở Tổng quan/Báo cáo nhanh |
| **[v1.2.4](#v124--2026-12-12)** | 2026-12-12 | Tiện ích PC | Sửa lệnh vào thẳng BIOS/UEFI (`/f` + fallback `/r /o`) & gỡ tab QC cũ |
| **[v1.2.3](#v123--2026-12-12)** | 2026-12-12 | Apps · Bảo hành | Thêm LibreOffice vào gói Văn phòng, gỡ ứng dụng 1-Click & tinh gọn danh sách tra cứu bảo hành |
| **[v1.2.2](#v122--2026-12-12)** | 2026-12-12 | Sao lưu | Thêm Khôi phục 1-Click cho bản sao lưu Zalo + Wi-Fi + Desktop + Documents |
| **[v1.2.1](#v121--2026-12-12)** | 2026-12-12 | Cảm biến · Log | Đọc Fan RPM Laptop, phân tích 47 mã lỗi Event Viewer, test đọc `RND4K` & Gỡ ứng dụng cứng đầu Pro |
| **[v1.2.0](#v120--2026-12-11)** | 2026-12-11 | Burn-In 24H | Ra mắt **Treo Test 24H (Burn-In)** kèm màn hình 3D Full-Screen, dò kẹt phím & báo động đỏ |
| **[v1.1.1](#v111--2026-12-11)** | 2026-12-11 | Tiện ích · Launcher | AirPlay UxPlay, thiết kế lại Tiện ích PC có tìm kiếm, tự cài Driver WHQL/GPU & launcher 1 dòng `run.ps1` |
| **[v1.1.0](#v110--2026-12-11)** | 2026-12-11 | Tiện ích · Apps | 3 Preset tối ưu, kho 49 ứng dụng + Nâng cấp tất cả, sửa LAN/Máy in, chuyển mã Font, sửa Office, Virus Shortcut, TreeSize, PhoneLink QR/Scrcpy & Lịch Âm 5D |
| **[v1.0.0](#v100--2026-12-11)** | 2026-12-11 | Khởi tạo | Đổi tên thành **LapTool**, ra mắt giao diện thương mại, đọc dải màu EDID, Skeleton Loading, Báo cáo nhanh, Stress Test, HUD Overlay & Xuất phiếu HTML |

---

## Chi tiết cập nhật theo từng phiên bản

### `v1.2.38` — 2026-12-31
- **Tab Cài Driver — Dò driver đa nguồn (Multi-Source Driver Scan):**
  - Bổ sung **3 tầng dò chính hãng** chạy song song trước Windows Update: **ASUS OEM WebAPI** (kho driver chính thức ASUS theo Model/Board), **Lenovo OEM Catalog XML** (tra cứu driver Lenovo theo Machine Type) và **NVIDIA Official** (tải thẳng bản driver NVIDIA mới nhất từ server nvidia.com theo GPU PCI ID).
  - Thay thế `QueryCatalogForMissingDevices` bằng `QuerySmartMicrosoftCatalog` — dò MS Catalog thông minh hơn, hoạt động ngay cả khi Windows Update đang tắt, ưu tiên giữ gói chính hãng OEM khi đã có bản mới hơn từ ASUS/Lenovo/NVIDIA.
  - Mỗi driver được gắn **nhãn mức độ ưu tiên** 4 cấp: `critical` (Bắt buộc cài), `recommended` (Nên cập nhật), `optional` (Có thể bỏ qua), `stable` (Ổn định); hiển thị rõ **nguồn gói** (`sourceLabel`) và **trang hỗ trợ hãng chip** (`chipVendorUrl`).
  - Thống kê phân loại bổ sung `criticalCount` / `recommendedCount`; tóm tắt kết quả dò hiển thị chi tiết theo từng nguồn (*x ASUS OEM · x Lenovo OEM · x NVIDIA Official · x Windows Update · x MS Catalog*).
  - Sửa lỗi quét offline INF: hỗ trợ so khớp bỏ qua hậu tố `&REV_xxxx`, fallback chọn INF duy nhất trong thư mục, cài đặt dùng `/subdirs` trước rồi mới thử file INF đơn.
  - Thêm `InstallViaDirectVendorExe` — cài thẳng file `.exe` từ gói ASUS/Lenovo/NVIDIA tải về với tham số silent install tương ứng.
  - Thư mục sao lưu driver mặc định dùng `GetSmartDefaultBackupDirectory` (thư mục tự chọn thông minh thay vì tạo thư mục `backup_yyyyMMdd` cứng).
- **Nhật ký lỗi BSOD — Giải mã tham số P1–P4 chi tiết:**
  - Mở rộng toàn bộ bảng phân tích lỗi BSOD: mỗi mã lỗi nay kèm **giải mã tham số BugCheck (P1–P4)** theo chuẩn Microsoft Learn, bao gồm các mã phổ biến `0x124` (WHEA), `0x1A` (MEMORY_MANAGEMENT), `0x7F` (UNEXPECTED_KERNEL_MODE_TRAP), `0x109` (CRITICAL_STRUCTURE_CORRUPTION), `0x12B` (FAULTY_HARDWARE_CORRUPTED_PAGE), `0x19` (BAD_POOL_HEADER), `0x13A` (KERNEL_MODE_HEAP_CORRUPTION), `0x80` (NMI_HARDWARE_FAILURE), `0x111` (RECURSIVE_NMI), `0x122` (WHEA_INTERNAL_ERROR) và nhiều mã mới.
  - Phân tích tương quan sự kiện `Kernel-Power 41`, `Kernel-Boot 29`, `WHEA-Logger`, `LiveKernelEvent` (141/117/142/144/15E/15F/193...) để đưa ra kết luận nguyên nhân gốc sát thực tế kỹ thuật sửa chữa Laptop/PC.
  - Chuẩn hóa ~200 mã lỗi BSOD/NTSTATUS đối chiếu chính xác Microsoft Learn; bổ sung hướng dẫn xử lý cụ thể từng bước cho kỹ thuật viên.

### `v1.2.30` — 2026-12-27
- **Tab Cài Driver toàn máy (Giao diện tối giản & Quét siêu tốc):**
  - Đọc trực tiếp Device Manager qua Win32 `SetupAPI` (`setupapi.dll` + `cfgmgr32.dll`) và Registry trong `~0.12s`, lọc gọn nhóm **Driver cơ bản** (*Đồ họa GPU, Wi-Fi/LAN/Bluetooth, Âm thanh, Chipset & USB chính, Ổ cứng & Thẻ nhớ, Camera/Touchpad/Phím nóng hãng*) cùng toàn bộ thiết bị đang thiếu/lỗi chấm than vàng.
  - Tự động dò gói `.cab` song song trên **Microsoft Update Catalog** theo `Hardware ID` khi phát hiện thiết bị thiếu driver, kết hợp tùy chọn **Tìm bản mới** qua **Windows Update Agent** (`Type='Driver'`).
  - Tải & cài đặt trực tiếp kèm thanh tiến trình realtime trên từng dòng thiết bị, tự động quét lại và cập nhật trạng thái ngay sau khi cài xong; tích hợp **Cài từ USB** (`pnputil`) và **Sao lưu Driver** (`dism`).

### `v1.2.29` — 2026-12-26
- **Mã QR Báo cáo nhanh & Chuẩn hoá "Mẫu Thu laptop":**
  - Tích hợp bộ tạo mã QR chuẩn ISO 18004 chạy **offline 100%** ngay trong hộp thoại **Báo cáo cấu hình nhanh** (quét bằng Camera điện thoại / Google Lens / Zalo lấy thẳng văn bản để copy dán tin nhắn).
  - Chuẩn hoá định dạng xuất theo đúng **Mẫu Thu laptop** (*Mã máy, Cpu, Ram kèm hãng, Ổ cứng, Màn hình, Vga, Pin, Loa, Camera + Mic, Bàn Phím, Các cổng kết nối, Wifi, Mô tả ngoại hình máy, Mô tả khách*); tự đánh số thứ tự khi máy có từ 2 ổ cứng / 2 màn hình / 2 VGA trở lên và chỉ tự chèn các mục phụ (*Vân tay/Face ID, Touchpad, Cảm ứng, Sạc/Nguồn…*) khi phát hiện lỗi.
- **Đọc nhiệt độ toàn diện cho mọi Laptop & PC (tương đương HWiNFO / OCCT):**
  - Nhúng trực tiếp driver kernel **`PawnIO` chữ ký số Microsoft WHQL** (`149 KB`) vào trong `LapTool.exe` và tự động nạp offline khi khởi động (không cần Internet / `winget`, tương thích hoàn toàn Windows 10/11 & Core Isolation HVCI).
  - Tách khởi tạo cảm biến 2 tầng không nghẽn (`< 0.4s` cho CPU/GPU/SuperIO/EC; Storage chạy ngầm riêng để ổ HDD ngủ đông/bad sector không làm kẹt nhiệt độ CPU/GPU).
  - Loại bỏ cảm biến `"Distance to TjMax"` gây sai lệch, mở rộng đọc nhiệt độ `SuperIO` (`CPUTIN`, `PECI`, `TSI`, `T_Sensor`), `EmbeddedController` Laptop, iGPU dùng chung đế với CPU và bổ sung 5 tầng fallback (`ASUS ATK WMI`, `HP InstrumentedBIOS`, `MSAcpi_ThermalZoneTemperature`, `ThermalZoneInformation`, `Win32_TemperatureProbe` & `MSFT_StorageReliabilityCounter` cho SSD Intel VMD/RST).

### `v1.2.28` — 2026-12-23
- **Treo Test Máy Dài Hạn (Burn-In 24H):**
  - Thêm ô tick **`Test VGA (3D)`**: khi bỏ tick sẽ tắt hẳn WebGL 3D (dùng nền tối tĩnh 0% tải GPU) và tắt hidden GPU worker, phù hợp khi chỉ cần treo test CPU/RAM/SSD/Mạng hoặc tránh ép tải máy nghi lỗi chip VGA.
  - Siết chặt cơ chế bảo vệ quá nhiệt GPU: tự ngắt khẩn cấp + báo động đỏ + hú còi khi nhiệt độ GPU vượt ngưỡng liên tục 3 giây cho cả card rời lẫn iGPU có cảm biến nhiệt.
  - Nới trần FPS nền 3D lên mượt **30–60 FPS** (tối ưu shader `mediump`, giảm octave `fbm` 4 → 3, giữ mát bằng độ phân giải nội bộ gọn thay vì bóp giật 10–15 FPS).
  - Bảo toàn tùy chọn người dùng tick/nhập trước khi bấm Bắt đầu (không bị live-poll ghi đè).

### `v1.2.27` — 2026-12-23
- **Chỉ số sức khỏe hệ thống (Tổng quan):**
  - Hiển thị `??` và để trống thanh 16 vạch khi dữ liệu ổ cứng (SMART), pin và bo mạch chủ chưa quét xong (tránh hiển thị điểm tạm).
  - Chạy hiệu ứng đếm số tăng dần mượt (`requestAnimationFrame` ease-out) kèm thanh 16 vạch sáng dần theo nhịp ngay khi tải xong; tiếp nối mượt nếu phần cứng khác hoàn tất sau đó.
- **Test chức năng:**
  - Bỏ dòng mô tả dài dưới tên từng mục test (giữ làm tooltip khi rê chuột) và thu gọn padding hàng để danh sách gọn, dễ nhìn hơn.

### `v1.2.26` — 2026-12-23
- **5 Preset tối ưu hệ thống (bảng 2 cột + chạy từng bước realtime):**
  - Đầy đủ 5 bộ cấu hình phối 5 màu riêng biệt: **Cơ bản** (Cyan · 6 bước), **Văn phòng** (Xanh dương · 10 bước), **Gaming** (Tím · 10 bước), **Bảo mật tối đa** (Xanh lá · 10 bước), **Tốc độ tối đa** (Vàng cam · 11 bước).
  - Cho phép tích chọn/bỏ chọn từng bước trước khi chạy, theo dõi trạng thái từng bước (`○` → `●` → `✔` / `✖`) và bỏ nút *Tăng tốc 1 chạm*.
  - Thêm nút **Khôi phục mặc định** đưa Power Plan (Cân bằng), Giao diện, Dịch vụ Windows, DNS (DHCP) và tệp Hosts (gỡ các mục chặn của LapTool) về mặc định an toàn.
- **Nút `Làm mới` thông minh theo từng tab:** Quét và cập nhật đúng dữ liệu của tab đang mở (Tổng quan, Thông số/Quạt, Test chức năng, Stress Test, Nhật ký lỗi BSOD, Tiện ích PC, Cài ứng dụng, Bảo hành, Cài đặt).
- **Test chức năng:**
  - Bổ sung 13 tag lỗi màn hình chi tiết (*Đốm sáng / Phản quang, Điểm chết, Sọc màn hình, Hằn màn / Trầy xước, Hằn phím, Đỏ màn / Ám hồng, Ám vàng / Ố màu, Hở sáng nhiều, Bầm màn / Chảy mực, Bụi trong màn, Lưu ảnh / Bóng mờ, Nhấp nháy / Chớp tắt, Nứt / Vỡ kính*) và hiển thị toàn bộ tag ngay trong hộp thoại test.
  - Bấm **Bỏ qua** cho các mục máy không có (Face ID / Vân tay, Cảm ứng…) sẽ không lưu kết quả và không xuất ra Phiếu kiểm tra HTML/PDF.
- **Giao diện Stress Test & Nút hành động:**
  - Tách hàng Stress Test sang bố cục 2 tầng (thanh 4 ô thông số dàn đủ 100% chiều rộng, thẳng hàng dọc, hết cắt chữ).
  - Thêm kiểu nút nhấn `.btn.cta` giúp các nút **Bắt đầu**, **Tải về**, **Cài ngay**, **Chạy đo** nổi bật và dễ nhìn hơn.

### `v1.2.25` — 2026-12-22
- Sửa lỗi Stress Test tự đặt lại thời lượng GPU/FurMark đã chọn khi cập nhật dữ liệu realtime.

### `v1.2.24` — 2026-12-21
- Thiết kế lại toàn bộ giao diện theo hệ thống **Hardware Precision UI** (theme *Lab Ceramic Light* / *Carbon Graphite Dark*, lưới vi điểm, phân cấp nút rõ ràng).
- Thêm kiểm tra bản quyền KMS, test **Face ID / Camera IR**, trang **Điều khiển quạt (Fan Control PWM/GPU)** và bộ icon sắc nét cho kho ứng dụng.

### `v1.2.23` — 2026-12-21
- **LapDoctor Mac:** Thêm Báo cáo nhanh cấu hình MacBook (CPU/GPU, True Tone, MDM bypass, trạng thái iCloud) và tính năng test loa bằng YouTube.

### `v1.2.22` — 2026-12-21
- Ra mắt **LapDoctor Mac Edition** (viết bằng Go, biên dịch sẵn cho Apple Silicon `arm64` và Intel `amd64`) kèm lệnh chạy nhanh `run-mac.sh`.

### `v1.2.21` — 2026-12-20
- Tinh chỉnh giao diện Swiss UI gọn gàng, sắp xếp **Tiện ích PC** thành 6 tab 1 cột dễ thao tác.
- Thêm tính năng quét nhận diện máy in USB ngay cả trước khi cài driver và hiển thị telemetry Burn-In realtime.

### `v1.2.20` — 2026-12-15
- Cập nhật giao diện và tối ưu hiệu năng khởi chạy, giảm độ trễ chuyển tab.

### `v1.2.19` — 2026-12-15
- Nâng cấp **Burn-In 24H** với 3 cấp độ tải giữ mát & êm quạt (tự điều tiết nhiệt độ).
- Nâng cấp bài test vân tay **Windows Hello 4 bước** và cải thiện bộ tải ứng dụng chống đứt kết nối.

### `v1.2.18` — 2026-12-14
- Thêm cảm biến giám sát & còi báo mất mạng/Wi-Fi trong **Burn-In 24H**.
- Sửa lỗi tải và cài đặt tự động cho Foxit PDF Reader và LibreOffice.

### `v1.2.17` — 2026-12-14
- Sửa đọc thông số SMART cho ổ NVMe chạy sau **Intel VMD / RST**.
- Hiệu chuẩn cách tính % sức khỏe SATA SSD khớp với Hard Disk Sentinel.

### `v1.2.16` — 2026-12-14
- Thêm **Studio Loa · Mic · Camera**, hiển thị dung lượng ổ cứng chuẩn thương mại (`256 GB / 512 GB / 1 TB…`), sửa lỗi mở link trình duyệt ngoài.
- Hỗ trợ **Win11 Snap Layouts**, **Laptop 2 pin (ThinkPad PowerBridge)** và tùy chỉnh Độ phân giải / Hz (`EDID_OVERRIDE`).
- Tích hợp engine đọc SMART `DiskHealthLib`, kho hình nền 4K cuộn vô hạn, sửa hàng loạt lỗi bộ cài ứng dụng (NVIDIA App, ZIP lồng nhau, MSIX, chống treo).
- Thiết lập GitHub Actions CI tự động build & phát hành `LapTool.exe` khi push tag `v*`.

### `v1.2.15` — 2026-12-13
- Bổ sung **Hard Disk Sentinel Pro** và **BatteryMon (PassMark)** vào kho Cài ứng dụng.

### `v1.2.14` — 2026-12-13
- Giải mã chuẩn xác các thuộc tính hao mòn SMART trên M.2 SATA / SATA SSD (`E6h`, `E7h`, `E9h`, `CAh`, `B1h`, `A9h`, `ADh`, `F5h`).

### `v1.2.13` — 2026-12-13
- Bổ sung bài test **Touchpad & phím click vật lý** (đo thời gian giữ, bắt lỗi đúp nút) và **Danh sách Wi-Fi + Speed Test** (Download/Upload/Ping).

### `v1.2.12` — 2026-12-13
- Thiết kế lại trang **Cài đặt** với thẻ trạng thái tổng quan, chọn font chữ trực quan và lưới 2 cột cân đối.

### `v1.2.11` — 2026-12-13
- Thêm tùy chỉnh **Font chữ**, **tỷ lệ thu phóng giao diện (85–125%)**, **độ đậm chữ** và **mật độ hiển thị**.

### `v1.2.10` — 2026-12-13
- Thêm công tắc Bật/Tắt an toàn (có thể hoàn tác) cho **Windows Update**, **Firewall** và **Windows Defender**.
- Thêm trang landing page tĩnh `index.html` giới thiệu phần mềm.

### `v1.2.9` — 2026-12-13
- Thêm lệnh chạy nhanh 1 dòng rút gọn `irm nexgzone.top | iex`.
- Hoàn thiện Thiết lập máy mới chuẩn Việt Nam, Kho hình nền 4K, đo tốc độ `SEQ1M Q8T1`, tab Cài đặt, định danh thương hiệu `LapLapCanTho.store` và sửa hiển thị sức khỏe pin khi dung lượng sạc đầy vượt thiết kế (>100%).

### `v1.2.8` — 2026-12-12
- Hỗ trợ chỉnh cân bằng **Loa Trái / Phải (L/R)** trực tiếp ở tầng Windows Core Audio ngay trong lúc phát nhạc YouTube.

### `v1.2.7` — 2026-12-12
- Thêm test loa qua YouTube, test chạm vân tay qua `WinBio`, làm gọn test màn hình LCD và bỏ các mục test USB/HDMI không cần thiết.

### `v1.2.6` — 2026-12-12
- Sửa lỗi nhận diện CLI & cơ chế fallback của **FurMark 2**, đồng bộ trạng thái sau khi tải/chọn file và thêm nút tải FurMark 2 nổi bật.

### `v1.2.5` — 2026-12-12
- Phát hiện **Mật khẩu BIOS** (Supervisor / Power-On Password) qua WMI cho Lenovo, HP, Dell và hiển thị cảnh báo ngay trên Tổng quan & Báo cáo nhanh.

### `v1.2.4` — 2026-12-12
- Sửa lệnh khởi động lại vào thẳng BIOS/UEFI (`/f` kèm fallback `/r /o`) và gỡ bỏ tab QC cũ.

### `v1.2.3` — 2026-12-12
- Thêm **LibreOffice** vào gói Văn phòng, tính năng gỡ ứng dụng 1-Click và tinh gọn danh sách cổng tra cứu bảo hành hãng/NPP.

### `v1.2.2` — 2026-12-12
- Thêm **Khôi phục 1-Click (Restore)** cho bộ sao lưu dữ liệu Zalo, Wi-Fi, Desktop và Documents.

### `v1.2.1` — 2026-12-12
- Thêm đọc tốc độ quạt **Fan RPM Laptop**, bộ phân tích **47 mã lỗi Event Viewer**, bài test đọc ngẫu nhiên **Disk `RND4K`** và công cụ **Gỡ ứng dụng cứng đầu Pro**.

### `v1.2.0` — 2026-12-11
- Ra mắt **Treo Test 24H (Burn-In)** với màn hình trưng bày 3D Full-Screen, dò kẹt phím tự động và cơ chế báo động đỏ (Red Alert + còi).

### `v1.1.1` — 2026-12-11
- Tích hợp **AirPlay (UxPlay)**, thiết kế lại tab Tiện ích PC có thanh tìm kiếm nhanh, tự cài Driver WHQL/GPU và script chạy nhanh 1 dòng `run.ps1`.

### `v1.1.0` — 2026-12-11
- Bổ sung 3 Preset tối ưu ban đầu, kho **49 ứng dụng** + Nâng cấp tất cả, Sửa lỗi Share LAN/Máy in, Chuyển mã Font (VNI/TCVN3 → Unicode), Sửa lỗi Office, Diệt Virus Shortcut USB, TreeSize, PhoneLink QR/Scrcpy và **Widget Lịch Âm 5D**.

### `v1.0.0` — 2026-12-11
- Phát hành phiên bản đầu tiên dưới tên **LapTool** (tiền thân *TOOL CUA HAO / LapDoctor*): đọc dải màu màn hình **EDID (CIE 1931)**, **Skeleton Loading** đa luồng, **Báo cáo cấu hình nhanh**, **Stress Test**, **HUD Overlay Taskbar** và **Xuất phiếu kiểm tra HTML/PDF**.
