# LapTool — Bộ Công Cụ Kiểm Tra, Chẩn Đoán & Tối Ưu Laptop / PC (Portable)

**LapTool** là ứng dụng kiểm tra phần cứng, stress test, test ngoại vi và tối ưu hệ thống Windows dạng **Single-File Portable (`LapTool.exe`)** — chạy trực tiếp từ USB mà không cần cài đặt, không cần Visual Studio hay SDK nặng đi kèm.

---

## Tính năng nổi bật

### 1. Tổng quan & Giám sát phần cứng Realtime
- **Tải song song & Skeleton Loading tức thì:** Giao diện mở ngay lập tức, 7 nhóm phần cứng (`CPU`, `RAM`, `GPU`, `Ổ cứng SMART`, `Mainboard/BIOS`, `Pin`, `Màn hình`) được quét song song và đổ dữ liệu tới đâu hiển thị tới đó — mượt ngay cả trên CPU đời cũ hoặc máy dùng HDD.
- **Chỉ số sức khỏe hệ thống & Cảnh báo thông minh:** Tổng hợp điểm sức khỏe từ SMART ổ cứng, độ chai pin, trạng thái driver (`Code 43 / Code 28`) và nhắc nhở tối ưu tần số quét màn hình.
- **Overlay chạy ngầm (HUD):** Thu nhỏ xuống khay hệ thống và hiển thị thanh thông số nổi luôn rõ nét gồm **CPU (`%`, `GHz`, `°C`)**, **GPU (`%`, `MHz`, `°C`)** và **FPS (DWM)**. Nhấn giữ chuột trái **0.45 giây** để di chuyển vị trí, tránh kéo nhầm khi lỡ rê chuột qua.

### 2. Thông số kỹ thuật chuyên sâu (Low-Level)
- **CPU:** Phát hiện cấu trúc nhân lai **P-Core / E-Core**, bộ nhớ đệm L1/L2/L3, bản vi mã (Microcode), xung nhịp và tải từng luồng xử lý theo thời gian thực.
- **RAM:** Đọc trực tiếp bảng **SMBIOS** phân biệt chính xác RAM **Onboard (hàn main)** với **Thanh cắm rời**, số khe trống, bus thực tế, hãng chip nhớ (Samsung, SK Hynix, Micron…), Part Number và Serial.
- **GPU:** Đọc VRAM thực 64-bit, phân biệt GPU rời / tích hợp, driver và tự động lấy công suất **TGP tối đa (W)** cho card NVIDIA qua `nvidia-smi`.
- **Ổ cứng & Sức khỏe SMART:** Đọc chi tiết NVMe Log Page `02h` / ATA SMART, % sức khỏe, % hiệu năng 6 trụ cột (PCIe Gen/Lanes, 4K alignment, Write Cache, TRIM…), tổng TBW đã ghi, số ngày/giờ sử dụng và đo tốc độ **Direct I/O** bỏ qua RAM cache.
- **Pin & Nguồn điện:** Dung lượng thiết kế vs sạc đầy thực tế, độ chai pin, số chu kỳ sạc, công suất nạp/xả (W) và điện áp các đường nguồn PSU (`+12V`, `+5V`, `+3.3V`, `VCore`).
- **Màn hình & Độ chuẩn màu (EDID CIE 1931):** Đọc trực tiếp EDID tấm nền để tính **% sRGB, % DCI-P3, % Adobe RGB, % NTSC** (Coverage & Volume), điểm trắng (K), mã tấm nền, thời điểm xuất xưởng và nút bật nhanh tần số quét tối đa.

### 3. Báo cáo cấu hình nhanh & Xuất phiếu kiểm tra
- **Nút `Báo cáo` (Modal nhanh 9 hạng mục):** Tóm tắt gọn sạch **CPU, RAM, SSD (kèm tên model & ngày dùng), VGA (kèm VRAM & TGP), Màn hình, Pin, Serial máy, Tên/Mã máy** và **danh sách toàn bộ Wi-Fi đã từng kết nối trên Windows kèm ngày lưu** — có nút **Copy báo cáo** 1 chạm để dán ngay vào Zalo / ghi chú.
- **Nút `Xuất phiếu`:** Tạo phiếu kiểm tra phần cứng chi tiết dạng HTML/In PDF lưu kèm kết quả test chức năng.

### 4. Stress Test (4 bài kiểm tra tải nặng)
- **CPU Stress:** Chạy tính toán dấu chấm động đa luồng, ghi đồ thị nhiệt độ/tải và phát hiện sụt xung (Thermal Throttling).
- **GPU Stress:** Tự động nhận diện hoặc tải `furmark.exe` vào `tools\furmark\`, fallback sang GPU Raymarch Shader tích hợp khi offline. Tự động xuất log nhiệt độ ra `logs\stress_*.csv`.
- **Test RAM (Lỗi Bit):** Cấp phát vùng nhớ vật lý thật và kiểm tra 4 mẫu bit (`Walking 1s/0s`, `Checkerboard`, `Moving Inversions`, `Xorshift64`).
- **Test Đọc Ổ Cứng (0 ghi · An toàn cho SSD):** Đọc tuần tự trực tiếp chuẩn `Direct I/O SEQ1M` đa hàng đợi (`Q2 / Q4 / Q8`) để kiểm tra tốc độ đọc tối đa của NVMe/SATA và phát hiện lỗi đọc (Bad Sector) mà không ghi bất kỳ byte nào lên ổ.
- *Tự động cắt tải an toàn khi nhiệt độ CPU/GPU chạm ngưỡng cài đặt.*

### 5. Bộ 12 bài Test chức năng phần cứng
- Bàn phím & chống kẹt/dính phím (`chatter`)
- Màn hình: Điểm chết, ám màu & test độ mượt Hz
- Loa Trái / Phải & quét dải tần 20Hz–16kHz
- Microphone (đo sóng & thu phát lại)
- Camera / Webcam HD
- Màn hình cảm ứng đa điểm & lưới 48 ô
- Touchpad & cử chỉ đa điểm
- Cổng USB / Type-C realtime
- Wi-Fi, Bluetooth & độ trễ Ping
- Vân tay / Windows Hello IR
- Cổng xuất hình HDMI / Type-C DP
- Sạc, cổng nguồn & công suất nạp ACPI

### 6. Tiện ích PC, Cài ứng dụng hàng loạt, Bảo hành & Kiểm tra máy cũ
- **Tiện ích PC:** Xem mật khẩu Wi-Fi đã lưu, đổi nhanh DNS (`1.1.1.1` / `8.8.8.8`), vào thẳng BIOS/UEFI, sửa kẹt máy in (Spooler), tạo điểm khôi phục, sao lưu dữ liệu & Driver, dọn rác, tách phân vùng ổ đĩa và kiểm tra BitLocker.
- **Cài ứng dụng nhanh:** Chọn gói phần mềm phổ biến (Văn phòng, Trình duyệt, Unikey, Zalo, Ultraview…) để tải về thư mục USB hoặc tự động cài đặt hàng loạt.
- **Tra cứu Bảo hành & Kiểm tra máy cũ:** Tự động copy Serial/Service Tag và mở trang check bảo hành chính hãng; checklist 10 điểm khi kiểm tra laptop/PC cũ.

---

## Cấu trúc thư mục

```text
Toolpc/
├── LapTool.exe              # File chạy Portable duy nhất (Single-File)
├── LapDoctor-Frontend.html  # Bản đồng bộ giao diện Web UI
├── build.ps1                # Script biên dịch bằng csc.exe tích hợp sẵn của Windows
├── src/
│   ├── Program.cs               # WinForms + WebView2 Host, Tray Icon & Overlay HUD
│   ├── LocalApiServer.cs        # HTTP Local API Server giao tiếp Backend <-> UI
│   ├── HardwareService.cs       # Đọc phần cứng song song, TGP NVIDIA, Wi-Fi Profiles
│   ├── LowLevelHardware.cs      # SMBIOS RAM, Raw EDID & CIE 1931 Color Gamut, Battery
│   ├── StorageDeepInspector.cs  # Kiểm tra PCIe Gen/Lanes, 4K Align, TRIM, Direct I/O Bench
│   ├── StressService.cs         # CPU/RAM/GPU Stress & Direct I/O Q8 Disk Read Test
│   ├── ToolsService.cs          # Tiện ích hệ thống, Backup/Restore, Xuất phiếu báo cáo
│   ├── AppInstallerService.cs   # Quản lý tải & cài đặt phần mềm hàng loạt
│   ├── JsonLite.cs              # JSON serializer/parser nhẹ không phụ thuộc ngoài
│   ├── LapDoctor-UI.html        # Giao diện chính (nhúng vào LapTool.exe khi build)
│   └── packages/                # Thư viện NuGet đi kèm (WebView2, LibreHardwareMonitor, DiskInfoToolkit...)
└── tools/furmark/           # Thư mục đặt FurMark Portable (tùy chọn)
```

---

## Yêu cầu hệ thống & Hướng dẫn biên dịch (Build)

- **Hệ điều hành:** Windows 10 / Windows 11 (64-bit).
- **Runtime:** `.NET Framework 4.7.2+` và `Microsoft Edge WebView2 Runtime` (có sẵn trên Windows 10/11; nếu thiếu WebView2, app tự động mở bằng trình duyệt mặc định).
- **Quyền Administrator:** Khuyến nghị chạy với quyền Admin để đọc đầy đủ SMART ổ cứng, điện áp PSU, Direct I/O ổ vật lý và thực thi các tiện ích hệ thống.

### Tự biên dịch thành `LapTool.exe`
Chỉ cần mở PowerShell tại thư mục gốc và chạy:

```powershell
powershell -ExecutionPolicy Bypass -File .\build.ps1
```

Script sử dụng sẵn `C:\Windows\Microsoft.NET\Framework64\v4.0.30319\csc.exe` trên Windows, nhúng toàn bộ DLL và giao diện HTML vào một file `LapTool.exe` duy nhất (~4.3 MB).

---

## Lưu ý kỹ thuật về độ chuẩn màu (EDID)
- Thông số **% sRGB, % DCI-P3, % Adobe RGB, % NTSC** được tính toán trực tiếp từ 10 byte tọa độ sắc độ **CIE 1931** trong chip **EDID** của màn hình (cùng phương pháp với `f.lux Driver Info`).
- Kết quả phản ánh thông số gốc do nhà sản xuất tấm nền khai báo trong EDID. Để đo sai lệch màu thực tế do lão hóa đèn nền hoặc cân chỉnh màu chuyên nghiệp, vẫn cần thiết bị đo quang học chuyên dụng (Colorimeter).
