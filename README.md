# LapTool — Bộ Công Cụ Kiểm Tra, Chẩn Đoán & Tối Ưu Laptop / PC (Portable)

**LapTool** là ứng dụng kiểm tra phần cứng, stress test, test ngoại vi và tối ưu hệ thống Windows dạng **Single-File Portable (`LapTool.exe`)** — chạy trực tiếp từ USB mà không cần cài đặt, không cần Visual Studio hay SDK nặng đi kèm.

## Chạy nhanh 1 lệnh trên mọi máy Windows (Không cần tải qua trình duyệt)

Mở **PowerShell** (`Win + R` → gõ `powershell` → `Enter`) và chạy:

```powershell
irm https://raw.githubusercontent.com/tranphihao2k3/tool-pc/main/run.ps1 | iex
```

Hoặc dùng **CMD** (lưu thẳng về Desktop rồi mở):

```cmd
curl -L -o "%USERPROFILE%\Desktop\LapTool.exe" "https://github.com/tranphihao2k3/tool-pc/releases/latest/download/LapTool.exe" && "%USERPROFILE%\Desktop\LapTool.exe"
```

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

### 6. Tiện ích PC, Office & Chuyển Font, Mạng LAN, Điện thoại & Lịch Âm 5D
- **3 Preset Tối ưu 1-Click (`Cơ bản · Văn phòng · Gaming`):** Dọn rác tạm, giải phóng RAM chờ, làm mới DNS, tinh chỉnh Power Plan, Game Mode, SysMain & Telemetry chỉ với 1 chạm.
- **Mạng LAN, Máy in & Gỡ Bloatware:**
  - **Fix Share LAN & Máy in 1-Click** (`0x0000011b / 0x00000709 / 0x0000007c`, bật `AllowInsecureGuestAuth` cho Win 11 24H2, mở tường lửa & restart Spooler).
  - **Quét 254 IP LAN** song song tìm máy tính chia sẻ thư mục (SMB) và máy in mạng, mở `\\IP` trực tiếp.
  - **Nhận diện & Cài nhanh Máy in USB/LAN** (dò thiết bị thiếu driver, cài Driver WHQL Windows Update, Canon LBP 2900).
  - **Gỡ App cứng đầu** (`360 Total Security`, `WPS Office`, `McAfee`, `Avast`, `IObit`…).
- **Office & Chuyển mã Font Tiếng Việt 100% Offline:**
  - **Chuyển mã Font `TCVN3 ↔ VNI-Windows ↔ Unicode`** tự động nhận diện bảng mã cho cả **Clipboard** lẫn **file Word `.docx`** (giữ nguyên định dạng, tự đổi font sang `Times New Roman`).
  - **Fix trắng khung đăng nhập Office**, **Fix lỗi `0xC004F011`**, **Áp chuẩn hành chính NĐ30/2020** (A4, lề `2/2/3/1.5cm`, `Times New Roman 13pt`) và **Tải/Cài Offline Office (2016–365)** qua Microsoft ODT.
- **Diệt Virus Shortcut, TreeSize Mini & Đổi định dạng ảnh:**
  - Diệt virus shortcut USB/ổ đĩa (xóa `.lnk`/script độc hại, `autorun.inf` và hiện lại thư mục ẩn).
  - **TreeSize Mini** phân tích dung lượng thư mục/file chiếm nhiều GB nhất (hỗ trợ xem sâu & mở Explorer).
  - **Đổi định dạng ảnh Offline:** `PNG ↔ JPG ↔ BMP ↔ GIF ↔ TIFF ↔ ICO (256×256)`.
- **Liên kết Điện thoại & Lịch Âm 5D Ngoài Desktop:**
  - **Quét mã QR gửi/nhận File & đồng bộ Clipboard 2 chiều** qua Wi-Fi cho mọi iPhone/Android (không cần cài app).
  - **Chiếu & Điều khiển Android 60 FPS** qua USB hoặc Wi-Fi (`ADB/Scrcpy`).
  - **Widget Lịch Âm 5D kính trong suốt ngoài Desktop:** Âm lịch Việt Nam (UTC+7), Can Chi, ghi chú ngày, đếm ngược Tết Nguyên Đán và tùy chọn tự chạy cùng Windows (`--lunar`).
- **Kho 49+ Ứng dụng, Driver WHQL, Phân vùng & Sao lưu:**
  - Kho **49 phần mềm** (Văn phòng, Thư viện nền, App hãng Laptop, Tiện ích kỹ thuật) + nút **⬆ Nâng cấp tất cả** qua Winget.
  - Quét thiết bị thiếu Driver WHQL, Format nhanh phân vùng dữ liệu (chặn an toàn ổ `C:`), kiểm tra **MBR → GPT** không mất dữ liệu (`mbr2gpt`), **Backup nhanh 1-Click (Wi-Fi + Desktop + Documents + Zalo)**, gọi Acronis bung `.TIB`, kiểm tra Bản quyền Win/Office và Tra cứu Bảo hành.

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
│   ├── VietnameseFontConverter.cs # Chuyển mã Font TCVN3 <-> VNI <-> Unicode (Clipboard & .docx)
│   ├── PhoneLinkService.cs      # Máy chủ QR gửi/nhận File & Clipboard LAN + Scrcpy Android
│   ├── LunarCalendarWidget.cs   # Widget Lịch Âm 5D trong suốt ngoài Desktop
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
