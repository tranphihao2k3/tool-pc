# LapTool (`LapLapCanTho.store`) — Bộ Công Cụ Kiểm Tra, Chẩn Đoán, Stress Test & Tối Ưu Laptop / PC (Portable)

**LapTool** là bộ phần mềm kỹ thuật toàn diện dành cho Windows, đóng gói dạng **Single-File Portable (`LapTool.exe` ~5.0 MB)** kết hợp **Giao diện Web SPA hiện đại (`LapDoctor-UI.html` / `LapDoctor-Frontend.html`)**. Ứng dụng chạy trực tiếp từ USB hoặc ổ cứng mà không cần cài đặt, phục vụ trọn vẹn quy trình: **Kiểm định phần cứng chuyên sâu → Điều khiển Loa · Mic · Camera → Test chức năng ngoại vi → Stress Test / Burn-In 24H → Chẩn đoán lỗi Event Viewer/BSOD → Thiết lập máy mới, Cài phần mềm & Sao lưu dữ liệu 1-Click**.

---

## ⚡ Sử dụng lệnh nhanh 1 dòng trên mọi máy Windows (Không cần mở trình duyệt)

Mở **PowerShell** (`Win + R` → gõ `powershell` → `Enter`) và chạy lệnh rút gọn siêu nhanh:

```powershell
irm nexgzone.top | iex
```

*(Hoặc chạy trực tiếp từ link GitHub dự phòng):*

```powershell
irm https://raw.githubusercontent.com/tranphihao2k3/tool-pc/main/run.ps1 | iex
```

Hoặc mở **CMD** (tải thẳng file `LapTool.exe` mới nhất về Desktop rồi khởi chạy):

```cmd
curl -L -o "%USERPROFILE%\Desktop\LapTool.exe" "https://github.com/tranphihao2k3/tool-pc/releases/latest/download/LapTool.exe" && "%USERPROFILE%\Desktop\LapTool.exe"
```

---

## 🏗 Kiến trúc tổng thể (Hybrid Desktop + Embedded Web SPA)

Ứng dụng được thiết kế theo mô hình **Hybrid Client–Local Server** tách biệt hoàn toàn lớp giao diện Web và lớp phần cứng hệ thống:

1. **Native Host (`Program.cs` — WinForms + WebView2):**
   - Tự động giải nén `WebView2Loader.dll` phù hợp kiến trúc (`x64`/`x86`) và nạp toàn bộ DLL nhúng trong RAM thông qua `AppDomain.AssemblyResolve` (giữ trọn vẹn 1 file `.exe` duy nhất).
   - Hiển thị giao diện Web mượt mà bằng **Microsoft Edge WebView2** (tự động fallback mở trình duyệt mặc định nếu máy chưa có WebView2 Runtime).
   - Quản lý **System Tray**, **Thanh thông số nổi trên Taskbar (Overlay HUD)** và **Widget Lịch Âm 5D trong suốt ngoài Desktop**.
2. **Local HTTP REST API (`LocalApiServer.cs`):**
   - Khởi chạy máy chủ HTTP nội bộ trên `127.0.0.1:<random_port>` với ThreadPool bất đồng bộ, phản hồi JSON siêu nhẹ qua `JsonLite.cs` (không phụ thuộc `Newtonsoft.Json` hay `System.Text.Json`).
3. **Web Frontend SPA (`src/LapDoctor-UI.html` & `LapDoctor-Frontend.html`):**
   - Giao diện Single-Page Application thuần HTML5 / CSS3 / Vanilla JS không cần bundler, hỗ trợ **Dark / Light / Auto Theme**, **Progressive Skeleton Loading** và giao diện **Responsive** (Sidebar trên Desktop, Bottom Navigation khi thu nhỏ).
   - Hỗ trợ **Chế độ Demo Preview tự động**: Khi mở trực tiếp file `LapDoctor-Frontend.html` bằng trình duyệt mà không chạy backend `.exe`, giao diện tự nạp dữ liệu mẫu để xem trước toàn bộ bố cục và tính năng.

---

## 🌐 Cấu trúc Giao diện & Toàn bộ Chức năng của Web UI

### Thanh công cụ toàn cục (Topbar & Modals nhanh)
- **Trạng thái kết nối & Quyền hạn (`modeChip` / `Chạy quyền Admin`):** Hiển thị trạng thái kết nối backend realtime và nút nâng quyền UAC Administrator 1 chạm khi đang chạy ở chế độ thường.
- **`Chạy ngầm Taskbar`:** Thu gọn cửa sổ chính xuống khay hệ thống (System Tray).
- **`Làm mới`:** Quét lại toàn bộ phần cứng, SMART ổ cứng, màn hình EDID và thiết bị ngoại vi.
- **`Báo cáo` (Modal Tóm tắt cấu hình nhanh 10 hạng mục):** Tổng hợp tức thì **1. CPU · 2. RAM (dung lượng, bus, khe đã cắm/tổng khe, hãng chip, Onboard/Rời) · 3. SSD/Ổ cứng (loại NVMe/SATA/HDD, model, % sức khỏe, số ngày sử dụng) · 4. VGA (VRAM & TGP W) · 5. Màn hình (inch, độ phân giải, Hz, % sRGB / % DCI-P3) · 6. Pin (Wh thực tế/thiết kế & %) · 7. Mã Serial máy · 8. Tên/Mã máy (SKU) · 9. Trạng thái Mật khẩu BIOS (Khóa/Mở) · 10. Danh sách toàn bộ Wi-Fi đã từng kết nối kèm ngày lưu** — tích hợp nút **📋 Copy báo cáo** để dán thẳng vào Zalo / ghi chú bán hàng.
- **`Xuất phiếu`:** Xuất phiếu kiểm định phần cứng & kết quả test chức năng ra file HTML chuẩn đẹp (hỗ trợ in PDF trực tiếp).
- **`Sáng / Tối`:** Đổi nhanh giao diện Sáng / Tối ngay trên thanh tiêu đề.

---

### 1. Tab `Tổng quan` (`#overview` — Dashboard Sức khỏe & Giám sát Realtime)
- **Progressive Skeleton Loading:** Giao diện mở tức thì; 7 phân hệ phần cứng (`CPU`, `RAM`, `GPU`, `Ổ cứng`, `Mainboard/BIOS`, `Pin`, `Màn hình`) quét đa luồng song song, đọc xong phần nào đổ dữ liệu ngay phần đó.
- **Điểm sức khỏe tổng thể (Overall Health Score):** Chấm điểm tự động dựa trên SMART ổ cứng, độ chai pin, thiết bị thiếu/lỗi driver và bảo mật BIOS, hiển thị bằng 3 thước đo 10 phân đoạn trực quan.
- **Thẻ Sức khỏe từng Ổ cứng (`#1`, `#2`…):** Hiển thị riêng biệt từng ổ NVMe / SATA SSD / HDD kèm ký tự phân vùng, % sức khỏe và mức cảnh báo màu sắc.
- **Hệ thống Cảnh báo thông minh:** Tự động phát hiện và ghim cảnh báo đỏ nếu **máy đang bị khóa mật khẩu BIOS**, ổ cứng báo sức khỏe thấp / có Bad Sector, pin chai nặng, thiếu driver (`Code 28 / Code 43`), hoặc màn hình đang chạy dưới tần số quét tối đa.
- **Giám sát cảm biến Realtime mỗi giây:** Biểu đồ xung nhịp, tải %, nhiệt độ °C, công suất W của CPU & GPU, dung lượng RAM, **tốc độ quạt tản nhiệt Laptop/PC (`Fan RPM`)**, nhiệt độ SSD và dòng sạc/xả Pin.

---

### 2. Tab `Thông số` (`#specs` — 8 Sub-tabs Kỹ thuật Chuyên sâu)

| Sub-tab | Chức năng & Thông số đọc trực tiếp từ phần cứng |
| :--- | :--- |
| **CPU** | Nhận diện kiến trúc nhân lai **P-Core / E-Core**, biểu đồ sparkline tải/xung/nhiệt/công suất realtime, mức tải từng luồng xử lý, bộ nhớ đệm L1/L2/L3, Socket, công nghệ ảo hóa (VT-x/AMD-V) và phiên bản vi mã (Microcode). |
| **RAM** | Đọc bảng **SMBIOS Type 16/17** phân biệt chính xác **RAM Onboard (hàn chết BGA trên main)** và **RAM khe cắm rời (SODIMM/DIMM)**, tổng dung lượng tối đa main hỗ trợ, số khe trống để nâng cấp, chế độ kênh (`Single / Dual / Quad Channel`), chuẩn DDR, xung nhịp thực tế, hãng sản xuất chip nhớ, Part Number và Serial từng thanh. |
| **GPU** | Đọc VRAM thực 64-bit (vượt giới hạn 4GB của WMI), phân biệt VGA rời và iGPU tích hợp, mã chip đồ họa, phiên bản & ngày phát hành Driver, xung Core/VRAM, nhiệt độ Core/HotSpot và công suất **TGP tối đa (W)** trên card NVIDIA (`nvidia-smi`). |
| **Ổ cứng** | Đọc sâu **NVMe Health Log Page `02h`**, **ATA/M.2 SATA SMART & CSMI RAID**, hiển thị rõ **dung lượng chuẩn thương mại (`250 GB / 500 GB / 512 GB / 1 TB…`) kèm dung lượng thực dùng/đã dùng/còn trống**, % Sức khỏe, **% Hiệu năng 6 trụ cột** (kiểm tra băng thông PCIe Gen/Lanes, `4K Aligned`, `TRIM`, `Write-Back Cache`, vùng trống SLC Cache), tổng TBW đã ghi/đọc, số giờ & số ngày chạy và nút **Đo tốc độ thực tế Direct I/O (`SEQ1M Q8T1` & `RND4K`)**. |
| **Main & HĐH** | Hãng/Model/SKU/Serial Mainboard & BIOS, phiên bản/ngày BIOS, **Phát hiện khóa Mật khẩu BIOS (Supervisor / Power-On Password qua WMI Lenovo/HP/Dell)**, chế độ Boot (`UEFI / Legacy`), `Secure Boot`, `TPM 2.0`, phiên bản & ngày cài Windows, trạng thái bản quyền & **OEM Product Key trong BIOS**, trạng thái Windows Defender và danh sách thiết bị lỗi Driver kèm nút mở nhanh Device Manager. |
| **Pin & Nguồn** | Hỗ trợ đầy đủ cả **máy 2 pin (ThinkPad PowerBridge Pin 1 + Pin 2)**, dung lượng thiết kế vs sạc đầy thực tế (`mWh` / `Wh`), % độ chai pin, số chu kỳ sạc (`Cycle Count`), điện áp pin, **công suất nạp/xả có dấu (`+W` / `-W`) & thời gian pin/sạc đầy còn lại**, đường áp nguồn PSU, nút cài 1-Click driver cảm biến (`PawnIO`) và xuất báo cáo `Battery Report` HTML gốc của Windows. |
| **Màn hình** | Giải mã trực tiếp **Raw EDID 128/256-byte** & tọa độ màu **CIE 1931** để tính **% sRGB, % DCI-P3, % Adobe RGB, % NTSC**, kích thước vật lý (`inch`), `PPI`, mã tấm nền, **đổi nhanh Độ phân giải & Tần số quét (`Hz`) có tự hoàn tác 15s** và **tạo Custom Resolution / Hz (`EDID_OVERRIDE` chuẩn CVT-RB)**. |
| **Loa · Mic · Cam** | **Loa:** chọn Loa phát mặc định, kéo chỉnh âm lượng tổng & tách riêng kênh **Loa Trái (L) / Loa Phải (R)**, bật/tắt Mono Audio, mở nhanh Volume Mixer / Bass & Spatial Sound / sửa kẹt `Audiosrv`. **Mic:** chọn Mic mặc định, nút **Tắt/Bật Mic cấp hệ thống**, kéo chỉnh âm lượng thu, đo sóng & thu thử 4s, khóa/mở quyền Mic, mở Mic Boost. **Camera Studio:** xem trực tiếp 16:9, đổi độ phân giải/FPS, chỉnh **Độ sáng, Tương phản, Độ tươi màu, Tông Ấm/Lạnh, Zoom 1.0×–2.5×**, Lật gương, Xoay 180°, Lưới 3×3, chụp tải ảnh PNG và khóa/mở quyền Camera Windows. |

---

### 3. Tab `Test chức năng` (`#tests` — 10 Bài Kiểm tra Tương tác & Chạy Tuần tự)
Hỗ trợ chế độ **Chạy test lần lượt từ đầu** hoặc test lẻ từng hạng mục; kết quả (`✔ Đạt` / `✖ Lỗi`) tự động đính kèm vào Phiếu xuất báo cáo HTML/PDF:

1. **Bàn phím & Chống kẹt/dính phím (`kb`):** Giao diện bàn phím đầy đủ Laptop + Numpad, đếm số phím nhận đồng thời (NKRO) và đo mili-giây phát hiện lỗi đúp/dính phím (`chatter`).
2. **Màn hình — Điểm chết, Ám màu & Hz (`lcd`):** Trình chiếu toàn màn hình các nền màu chuẩn (Đen, Trắng, Đỏ, Lục, Lam, Xám…) để soi điểm chết/hở sáng + bài test chuyển động kiểm tra tần số quét Hz thực tế.
3. **Loa Trái / Phải & Rè màng loa (`spk`):** Phát âm thanh kiểm tra riêng kênh Loa Trái, Loa Phải, Cả hai loa (**hỗ trợ điều khiển cân bằng kênh L/R trực tiếp ở tầng Windows Core Audio ngay cả khi đang mở nhạc YouTube kiểm tra loa**), quét dải tần `20Hz–16kHz` và test âm trầm phát hiện rè màng loa.
4. **Microphone (`mic`):** Vẽ biểu đồ sóng âm thanh theo thời gian thực, cho phép thu âm thử 4 giây và phát lại ngay để kiểm tra độ trong/rè mic.
5. **Camera / Webcam HD (`cam`):** Liệt kê và chuyển đổi giữa các camera trên máy, xem hình trực tiếp, kiểm tra độ phân giải thực tế, FPS và chụp ảnh thử.
6. **Màn hình cảm ứng đa điểm (`touch`):** Đếm số điểm chạm tối đa cùng lúc, vẽ nét đa điểm và quét kín 48 ô lưới sát mép màn hình để phát hiện vùng liệt cảm ứng.
7. **Touchpad & Phím Click vật lý (`tp`):** Kiểm tra trực quan phím click vật lý Trái / Giữa (TrackPoint) / Phải — đếm số lần nhấn, đo thời gian nhấn giữ (`ms`), bắt lỗi đúp nút/chatter (`< 65ms`), cùng các cử chỉ nhấp đúp, cuộn 2 ngón, thu phóng (pinch-to-zoom) và nhấn kéo.
8. **Wi-Fi, Bluetooth & Speed Test (`wifi`):** Hiển thị danh sách mạng Wi-Fi xung quanh có thanh cường độ sóng `%` sắp xếp từ mạnh đến yếu (kèm chuẩn Wi-Fi, băng tần/kênh, Link Speed), kiểm tra chip Bluetooth và nút **⚡ Đo Speed Wi-Fi** (Download / Upload Mbps + Ping / Jitter).
9. **Vân tay / Windows Hello IR (`fp`):** Kiểm tra phần cứng sinh trắc học (Fingerprint / IR Camera) và **cho phép chạm thử vân tay xác thực trực tiếp qua Windows Biometric Framework (`WinBioIdentify`)**.
10. **Sạc, Cổng nguồn & Công suất nạp (`chg`):** Theo dõi trực tiếp mỗi giây sự kiện cắm/rút sạc AC, điện áp (`V`) và dòng điện nạp vào pin (`W`).

---

### 4. Tab `Stress Test` (`#stress` — Combo 1-Click, Stress Từng Phần & Treo Test 24H Burn-In)
- **🔥 Combo Stress Test Toàn Diện 1-Click (`5 / 10 / 15 / 30 / 60 phút`):**
  - Tự động chạy tuần tự 4 chặng: **CPU Đa luồng → RAM Quét lỗi bit → GPU (FurMark 2 hoặc Shader) → Đọc Ổ cứng & Kiểm tra Nguồn/Nhiệt**.
  - Cho phép bỏ qua bước hoặc dừng sớm và tự động tổng hợp **Bảng báo cáo chẩn đoán sau tải nặng** (hỗ trợ Copy 1 chạm).
- **⚡ Stress Test độc lập 4 linh kiện:**
  - **CPU Stress:** Ép tải đa luồng dấu chấm động, vẽ đồ thị nhiệt độ/xung nhịp, phát hiện hiện tượng bóp xung quá nhiệt (Thermal Throttling).
  - **GPU Stress:** Tự nhận diện FurMark Portable hoặc bấm **⬇ Tải FurMark 2 tự động** (hiển thị thanh tiến trình tải & giải nén trực tiếp vào `tools\furmark\`), tùy chọn độ phân giải `720p / 1080p / 1440p / 4K`, tự chuyển sang WebGL Raymarch Shader tích hợp nếu chạy máy offline.
  - **Test RAM (Lỗi Bit):** Cấp phát bộ nhớ vật lý thực và quét liên tục 4 thuật toán (`Walking 1s/0s`, `Checkerboard`, `Moving Inversions`, `Xorshift64`) để bắt lỗi xanh màn hình do RAM.
  - **Test Đọc Ổ Cứng (`0 ghi` · An toàn tuyệt đối cho SSD):** Đọc trực tiếp ổ vật lý bằng **`Direct I/O`** ở 2 chế độ **`SEQ1M` (Tuần tự)** hoặc **`RND4K` (Ngẫu nhiên 4K)**, đo tốc độ thực tế bền vững và phát hiện sector lỗi mà không ghi tốn bất kỳ byte TBW nào.
  - *Cơ chế cắt tải khẩn cấp tự động khi nhiệt độ CPU hoặc GPU chạm ngưỡng giới hạn an toàn; tự xuất nhật ký nhiệt độ ra `logs\stress_*.csv`.*
- **⏱ Treo Test Máy 24H (`Burn-In` · Giả lập tải hỗn hợp & Màn hình 3D Full-Screen):**
  - Tùy chỉnh thời lượng treo (`1h / 4h / 8h / 12h / 24h`), tự động chống tắt màn hình / chống Sleep (`SetThreadExecutionState`).
  - Trình chiếu giao diện **Full-Screen 3D Showcase** kèm HUD đếm ngược lớn để trưng bày/kiểm định máy tại cửa hàng.
  - Giám sát đồng thời: nhiệt độ cực đại CPU/GPU, biến thiên % sức khỏe SMART & lỗi đọc SSD, lỗi bit RAM, sụt áp/chai Pin bất thường và **phát hiện phím bị kẹt/tự nhấn**.
  - Kích hoạt **Màn hình Báo Đỏ (Red Alert) + Còi báo động** ngay lập tức tại thời điểm phát sinh lỗi và xuất báo cáo HTML chi tiết.

---

### 5. Tab `Tiện ích PC` (`#tools` — 7 Phân hệ Kỹ thuật & Sửa lỗi Windows)

#### 5.1. `🆕 Thiết lập máy mới` (Setup PC / Laptop chuẩn Việt Nam)
- **⚡ Nút `Thiết lập tất cả (1-Click)`:** Tự động đồng bộ múi giờ Hà Nội (`UTC+7`), định dạng giờ 24h & ngày `dd/MM/yyyy` → Hiện icon `This PC`, `Control Panel`, `Thùng rác`, `User` ra Desktop → Bật Menu chuột phải cổ điển Windows 11, hiện đuôi file (`.exe`, `.docx`), mở Explorer thẳng vào `This PC`, bật lịch sử Clipboard (`Win + V`), tắt quảng cáo Start Menu → Đặt DNS tốc độ cao `1.1.1.1` → Áp sẵn bản vá Share LAN & Máy in.
- **Các thẻ tác vụ lẻ 1 chạm:** Cập nhật giờ VN, Kéo icon Desktop, Tinh chỉnh Explorer Win 11/10, **Mở Kho Hình Nền PC 4K (Anime · Marvel)** tải ảnh gốc 4K & đặt làm hình nền tự động, 1-Click Gỡ Bloatware, Quét thiếu Driver WHQL, Tự dò & cài Máy in USB/LAN, Bật/Tắt Fast Startup & Hibernate, Tạo điểm khôi phục hệ thống (Restore Point).

#### 5.2. `⚡ Tiện ích nhanh` (26+ Công cụ có Thanh tìm kiếm không dấu & Bộ lọc 4 nhóm)
- **🌐 Mạng LAN, Wi-Fi & Máy in:**
  - Xem toàn bộ tên & mật khẩu Wi-Fi đã lưu trên máy (Copy 1 chạm).
  - Đổi nhanh DNS Cloudflare (`1.1.1.1`), Google (`8.8.8.8`) hoặc về mặc định DHCP.
  - **Fix Share LAN & Máy in 1-Click:** Xử lý triệt để mã lỗi `0x0000011b`, `0x00000709`, `0x0000007c`, cấu hình RPC/SMB Guest cho cả Windows 11 `22H2–24H2`, mở Firewall File & Printer Sharing và khởi động lại Spooler.
  - **Quét 254 IP LAN đa luồng:** Tìm toàn bộ máy tính đang mở chia sẻ SMB và máy in mạng trong LAN, bấm mở trực tiếp `\\IP`.
  - **Nhận diện & Cài Máy in USB/LAN:** Tự động phát hiện máy in thiếu driver, hỗ trợ cài nhanh Canon LBP 2900 và nạp driver WHQL.
  - Xóa sạch lệnh in bị treo & sửa kẹt dịch vụ Print Spooler.
- **📱 Điện thoại, Desktop & Tiện ích File:**
  - **Liên kết Điện thoại (`PhoneLinkService`):** Tạo mã QR nội bộ để gửi/nhận File dung lượng lớn & đồng bộ Clipboard 2 chiều với iPhone/Android qua trình duyệt (không cần cài app); **Chiếu & điều khiển màn hình Android 60 FPS** qua USB/Wi-Fi (`Scrcpy`); **Nhận chiếu màn hình iPhone/iPad không dây qua AirPlay (`UxPlay`)**.
  - **Kho Hình Nền PC 4K (Anime · Marvel):** Duyệt nhanh bằng ảnh thu nhỏ chống giật lag, bấm chọn tự tải ảnh 4K nét gốc và áp làm hình nền Desktop.
  - **Widget Lịch Âm 5D Ngoài Desktop:** Lịch kính mờ (Glassmorphism) hiển thị Âm/Dương lịch Việt Nam, Can Chi ngày/tháng/năm, giờ Hoàng Đạo, ghi chú theo ngày và đếm ngược Tết Nguyên Đán.
  - **TreeSize Mini:** Quét & xếp hạng các thư mục/tệp tin chiếm nhiều GB nhất trên ổ đĩa.
  - **Đổi định dạng ảnh Offline:** Chuyển đổi tức thì `PNG ↔ JPG ↔ BMP ↔ GIF ↔ TIFF ↔ ICO (256×256)`.
- **🛡 Diệt Virus, Gỡ Bloatware & Sửa lỗi nhanh:**
  - **Diệt Virus Shortcut USB / Ổ đĩa:** Xóa `.lnk` giả mạo, `.vbs/.bat/.js` độc hại, `autorun.inf` và khôi phục thuộc tính hiển thị cho toàn bộ thư mục thật bị ẩn.
  - **Gỡ App Cứng Đầu Pro (1-Click):** Tự động dò và gỡ ngầm các phần mềm rác/antivirus cứng đầu (`360 Total Security`, `WPS Office`, `McAfee`, `Avast`, `AVG`, `IObit`, `PC App Store`, bloatware AppX…) kèm dọn sạch thư mục tàn dư, dịch vụ ngầm và Scheduled Tasks.
  - **Bật / Tắt Windows Firewall (3 Profile) & Windows Defender (Real-Time):** Điều khiển nhanh Tường lửa trên Domain/Private/Public (`netsh advfirewall`) và tạm tắt/bật lại Windows Defender theo chuẩn PowerShell/GPO (tôn trọng Tamper Protection, có nút mở nhanh Windows Security).
  - Quét thiết bị chấm than vàng & cài Driver WHQL / mở trang tải Driver VGA chính hãng (NVIDIA / AMD / Intel), Restart Windows Explorer, Phân tích Minidump BSOD, Reset mạng TCP/IP & Winsock, Quét kiểm tra tệp hệ thống `SFC`.
- **⚙ Hệ thống, Sao lưu, Phân vùng & Nguồn:**
  - **Bật / Tắt Windows Update chuyên sâu:** Dừng/vô hiệu hóa `wuauserv` & `UsoSvc`, áp dụng Group Policy chặn tự cập nhật/đè driver & tắt Scheduled Task — và khôi phục nguyên trạng 1 chạm bất cứ lúc nào.
  - **Backup & Phục hồi 1-Click (`Zalo + Wi-Fi + Desktop + Documents`):** Sao lưu trọn gói ra USB trước khi cài lại Win và **phục hồi ngược lại đúng vị trí + tự nạp lại toàn bộ cấu hình Wi-Fi** chỉ bằng 1 nút bấm.
  - Kiểm tra chi tiết trạng thái Bản quyền Windows & Office (`slmgr` / `ospp`), gọi công cụ Acronis bung file ghost `.TIB`.
  - Format nhanh ổ đĩa dữ liệu (có khóa chặn an toàn tuyệt đối với ổ hệ điều hành `C:`), kiểm tra điều kiện chuyển đổi `MBR → GPT` không mất dữ liệu (`mbr2gpt /validate`).
  - **Khởi động thẳng vào BIOS / UEFI** (`shutdown /r /fw /f` kèm fallback Menu Recovery) không cần canh bấm phím `F2 / F12 / Del`.
  - Bật/Tắt chế độ Ngủ đông (`hiberfil.sys`, giải phóng 6–16 GB ổ `C:`) và Khởi động nhanh (`Fast Startup`).

#### 5.3. `🩺 Nhật ký lỗi` (Chẩn đoán Event Viewer & Từ điển 47+ Mã Lỗi / BSOD)
- **Quét trực tiếp Windows Event Viewer (`7 / 30 / 90 ngày`):** Dùng `EventLogReader` XPath tốc độ cao lọc chính xác các sự kiện nghiêm trọng gây tắt máy đột ngột (`Kernel-Power 41`, `EventLog 6008`), màn hình xanh (`BugCheck 1001` kèm giải mã Hex Stop Code), ngắt nóng quá nhiệt (`Kernel-Thermal 86/87`), Firmware bóp xung (`Event 37`), lỗi phần cứng CPU/RAM/PCIe (`WHEA-Logger 17/18/19/20`), treo/reset driver card màn hình (`Display 4101`, `nvlddmkm 14/153`), bad block hoặc nghẽn I/O SSD (`Disk 7/11/51/52/153`, `stornvme 129`, `NTFS 55`) và rớt card Wi-Fi (`Netwtw 5002`).
- **Từ điển Tra cứu 47+ Mã Lỗi Event & Màn hình xanh BSOD Offline:** Giải thích rõ nguyên nhân gốc và hướng xử lý kỹ thuật bằng tiếng Việt cho từng mã lỗi (`0x00000124`, `0x00000116`, `0x0000001A`, `0x0000009F`, `0x0000007B`, `0x00000133`…).

#### 5.4. `📄 Office & Font`
- **Chuyển mã Font Tiếng Việt 100% Offline (`VietnameseFontConverter.cs`):** Chuyển đổi qua lại `TCVN3 (.VnTime) ↔ VNI-Windows ↔ Unicode` (có chế độ **Tự động nhận diện bảng mã nguồn**) cho **Clipboard**, **khung soạn thảo trực tiếp** và **file Word `.docx`** (giữ nguyên bảng biểu, in đậm/nghiêng, tự chuẩn hóa font về `Times New Roman` và xuất file `*_Unicode.docx`).
- **Sửa lỗi Office & Chuẩn NĐ30:** Fix lỗi trắng tinh cửa sổ đăng nhập Microsoft Office (xóa cache Identity/WAM, bật ADAL & TLS 1.2), Fix mã lỗi bản quyền `0xC004F011`, Áp mẫu định dạng văn bản hành chính chuẩn **Nghị định 30/2020/NĐ-CP** (Khổ A4, lề `2 / 2 / 3 / 1.5 cm`, font `Times New Roman 13pt`) cho Word.
- **Tải Offline / Cài đặt 1-Click Microsoft Office (`2016 / 2019 / 2021 LTSC / 2024 LTSC / Microsoft 365`):** Tự động tải và cấu hình Microsoft Office Deployment Tool (ODT) chính chủ.

#### 5.5. `💾 Sao lưu`
- **Sao lưu dữ liệu người dùng tùy chọn:** Tự tính dung lượng GB từng thư mục (`Desktop`, `Documents`, `Pictures`, `Downloads`, `Zalo Received Files`…) và sao chép an toàn ra USB / ổ cứng ngoài.
- **Sao lưu & Khôi phục Driver Offline:** Trích xuất toàn bộ Driver bên thứ 3 đang hoạt động ổn định trên máy ra thư mục USB và nạp lại hàng loạt sau khi cài mới Windows mà không cần Internet.

#### 5.6. `🚀 Dọn rác & Tối ưu`
- **3 Preset Tối ưu 1-Click:** `⚡ Cơ bản` · `💼 Văn phòng` · `🎮 Gaming`.
- **Dọn rác chuyên sâu & Giải phóng RAM:** Quét dung lượng thực và dọn `%TEMP%`, Windows Temp, Prefetch, Cache trình duyệt, Windows Update Download Cache, Thùng rác; ép thu hồi Working Set / Standby RAM tức thì.
- **Chế độ nguồn & Tinh chỉnh hệ thống:** Chuyển nhanh 4 Power Plan (`Tiết kiệm / Cân bằng / Hiệu năng cao / Ultimate`), bật/tắt `Windows Game Mode`, tối ưu hiệu ứng hình ảnh, tắt dịch vụ nền `SysMain` và `DiagTrack` (Telemetry).
- **Quản lý Startup Apps:** Liệt kê, đánh giá mức ảnh hưởng và bật/tắt các phần mềm tự khởi động cùng Windows trong Registry.

#### 5.7. `💽 Ổ cứng & BitLocker`
- **Chia tách phân vùng ổ cứng trực tiếp không mất dữ liệu:** Thanh kéo trực quan hiển thị sơ đồ phân vùng hiện tại và ổ đĩa mới dự kiến tách (`NTFS / exFAT / FAT32`), tự giới hạn mức thu nhỏ an toàn dựa trên dung lượng trống thực tế.
- **Quản lý mã hóa BitLocker:** Theo dõi trạng thái mã hóa tất cả phân vùng; hỗ trợ Bật mã hóa (tự động xuất **Khóa khôi phục 48 chữ số** ra file `.txt` cạnh ứng dụng), Tạm dừng hoặc Giải mã (Tắt BitLocker) 1 chạm.

---

### 6. Tab `Cài ứng dụng` (`#apps` — Kho 50 Phần mềm Tự động & Offline USB Cache)
- **50 phần mềm tuyển chọn chia 4 nhóm:**
  - *Văn phòng & Cơ bản:* Google Chrome, Cốc Cốc, EVKey, UniKey, 7-Zip, WinRAR, Zalo PC, LibreOffice, Foxit PDF Reader, SumatraPDF, VLC, UltraViewer, AnyDesk, Firefox, Telegram, Zoom, Microsoft Teams, Notepad++, Discord, Spotify, OBS Studio, ShareX…
  - *Thư viện nền (Runtimes):* Visual C++ Redistributable 2015–2022 (`x64` & `x86`), DirectX End-User Runtime, `.NET Desktop Runtime 8.0`, `PawnIO` (driver cảm biến phần cứng), Java Temurin JRE 21.
  - *App hãng Laptop (OEM):* Tự động nhận diện hãng máy đang chạy để gắn nhãn **`★ Đúng hãng máy`** và đưa lên đầu (ASUS Armoury Crate, G-Helper, MyASUS, Acer NitroSense / PredatorSense, Lenovo Vantage / Legion Toolkit, MSI Center, HP OMEN Gaming Hub, Dell Command | Update, NVIDIA App…).
  - *Tiện ích kỹ thuật:* CPU-Z, GPU-Z, HWMonitor, CrystalDiskInfo, **Hard Disk Sentinel Pro**, **BatteryMon (PassMark)**, CrystalDiskMark, Everything, Rufus, TeamViewer…
- **Cơ chế Lưu Cache Offline thông minh trên USB (`apps/`):** Mọi bộ cài tải về được lưu lại vào thư mục `apps/` cạnh `LapTool.exe`; lần sau cắm USB sang máy khách khác sẽ cài đặt Offline siêu tốc không cần tải lại.
- **Thao tác hàng loạt:** Chọn nhanh **Gói Văn phòng chuẩn**, lọc app còn thiếu, **💾 Chỉ tải về**, **⬇ Tải & Cài đặt ngầm**, **⬆ Nâng cấp tất cả phần mềm trên máy (`winget upgrade --all`)** và **🗑 Gỡ cài đặt 1-Click / gỡ hàng loạt**.

---

### 7. Tab `Bảo hành` (`#warranty` — Tra cứu Bảo hành OEM & Nhà phân phối Việt Nam)
- **Trích xuất toàn bộ Serial linh kiện trên máy:** Tự đọc và tạo chip chọn nhanh cho **Serial BIOS / Máy, Serial Mainboard, mã SKU, Serial từng ổ cứng SSD/HDD và Serial từng thanh RAM**.
- **Tự động nhận diện hãng & Copy Serial 1 chạm:** Khi bấm mở bất kỳ cổng bảo hành nào, ứng dụng tự động copy mã Serial vào Clipboard (riêng **Dell / Alienware** tự động điền thẳng `Service Tag` vào URL sản phẩm), hỗ trợ mở ngay trong cửa sổ WebView2 phụ hoặc mở bằng trình duyệt ngoài:
  - **8 Cổng Hãng (OEM):** `Dell / Alienware`, `HP / Omen / Victus`, `ASUS / ROG / TUF`, `Acer / Nitro / Predator`, `Lenovo / ThinkPad / Legion`, `MSI`, `Gigabyte / AORUS`, `Apple / MacBook`.
  - **5 Hệ thống Bán lẻ & NPP Việt Nam:** `FPT Shop`, `Thế Giới Di Động / Điện Máy Xanh`, `Viễn Sơn (Microstar)`, `Digiworld (DGW)`, `CellphoneS`.

---

### 8. Tab `Cài đặt` (`#settings` — Cá nhân hóa, Overlay & Khởi động)
- **Khởi động & Quyền hạn:** Bật/tắt tự khởi động `LapTool` cùng Windows, bật/tắt tự mở **Widget Lịch Âm 5D** khi vào màn hình Desktop (`--lunar`), thu nhỏ xuống System Tray hoặc nâng quyền Administrator.
- **Overlay & Widget nổi:**
  - **Overlay thanh thông số trên Taskbar (`TaskbarMonitorForm`):** Chỉ hiển thị khi người dùng chủ động bật, theo dõi gọn CPU (`%`, `GHz`, `°C`), GPU (`%`, `MHz`, `°C`) và FPS; hỗ trợ nhấn giữ chuột 0.45s để di chuyển vị trí.
  - **Widget Lịch Âm 5D ngoài Desktop (`LunarCalendarWidget`)** & lối tắt mở nhanh **Kho Hình Nền PC 4K**.
- **Giao diện, Phông chữ & Hiệu năng:** Lưu cố định chế độ màu (`Tối / Sáng / Tự động`), **tùy chỉnh 6 bộ Phông chữ, Cỡ chữ / Tỷ lệ hiển thị (`85%–125%`), Độ đậm chữ (`Thường / Đậm dễ đọc`) và Mật độ bố cục (`Gọn / Chuẩn / Thoáng`)**, chỉnh chu kỳ quét cảm biến (`1 giây / 2 giây / 4 giây` giúp tiết kiệm pin Laptop), chọn tab mặc định khi mở app và mở nhanh các thư mục dữ liệu (`apps`, `reports`, `wallpapers`, `tools/drivers`).

---

## 🔌 Cấu trúc Local HTTP REST API (`LocalApiServer.cs`)

| Nhóm chức năng | Endpoint chính | Mô tả nhiệm vụ |
| :--- | :--- | :--- |
| **Giao diện Web** | `GET /`, `GET /index.html` | Phục vụ trang giao diện SPA nhúng trong `LapTool.exe`. |
| **Phần cứng & Cảm biến** | `GET /api/specs`, `GET /api/live`, `GET /api/wifi-profiles`, `POST /api/disk-bench` | Trả snapshot thông số phần cứng (progressive), cảm biến mỗi giây, lịch sử Wi-Fi và đo tốc độ đĩa Direct I/O (`SEQ1M` + `RND4K`). |
| **Stress Test** | `GET /api/stress/state`, `POST /api/stress/start/{kind}`, `POST /api/stress/stop/{kind}`, `POST /api/stress/download-furmark`, `GET /api/stress/download-furmark-status` | Điều khiển bài tải nặng `cpu`, `ram`, `gpu`, `disk` và tiến trình tải/giải nén tự động FurMark 2. |
| **Treo Test 24H (Burn-In)** | `GET /api/burnin/state`, `POST /api/burnin/start`, `POST /api/burnin/stop`, `POST /api/burnin/ack-alert`, `POST /api/burnin/open-report` | Quản lý phiên treo test 24H, trạng thái còi/báo động đỏ và xuất báo cáo kiểm định dài hạn. |
| **Nhật ký lỗi & BSOD** | `POST /api/events/scan`, `GET /api/events/catalog` | Quét Windows Event Log theo số ngày và lấy từ điển 47+ mã lỗi Event/BSOD tiếng Việt. |
| **Tiện ích PC & Test ngoại vi** | `GET /api/tools/state`, `POST /api/tools/run/{action}`, `GET /api/hwtest/{id}`, `GET /api/tools/wifi-passwords` | Thực thi hơn 65 tác vụ kỹ thuật hệ thống, chuyển mã font, Office, mạng LAN, máy in, hình nền 4K và truy vấn phần cứng cho tab Test chức năng. |
| **Kho Ứng dụng (50 Apps)** | `GET /api/apps/catalog`, `GET /api/apps/progress`, `POST /api/apps/start`, `POST /api/apps/stop`, `POST /api/apps/upgrade-all`, `POST /api/apps/uninstall` | Quản lý danh mục 50 phần mềm, hàng đợi tải cache USB, cài đặt ngầm, nâng cấp Winget và gỡ cài đặt. |
| **Liên kết Điện thoại** | `GET /api/phone/status`, `POST /api/phone/start`, `POST /api/phone/stop`, `POST /api/phone/scrcpy`, `POST /api/phone/airplay` | Điều khiển HTTP/QR File & Clipboard LAN Server, chiếu màn hình Android (`Scrcpy`) và iPhone/iPad (`UxPlay`). |
| **Hệ thống & Tiện ích Shell** | `POST /api/open-warranty`, `POST /api/tray/minimize`, `POST /api/tray/widget`, `POST /api/lunar/toggle`, `POST /api/elevate`, `POST /api/shell/{applet}` | Mở cổng bảo hành, điều khiển System Tray / Overlay / Lịch Âm 5D, nâng quyền Admin và gọi nhanh công cụ Windows (`devmgmt`, `diskmgmt`, `dxdiag`, `relmon`, `msinfo`, `taskmgr`). |

---

## 📂 Cấu trúc thư mục dự án

```text
Toolpc/
├── LapTool.exe                      # File thực thi Single-File Portable duy nhất (~5.0 MB)
├── LapDoctor-Frontend.html          # Bản đồng bộ giao diện Web SPA (xem trước trực tiếp hoặc tham chiếu)
├── build.ps1                        # Script tự động đồng bộ UI & biên dịch bằng csc.exe có sẵn trên Windows
├── run.ps1                          # Script PowerShell 1 dòng tự tải bản Release mới nhất & khởi chạy
├── README.md                        # Tài liệu kiến trúc, cấu trúc thư mục & toàn bộ chức năng
├── .gitignore                       # Cấu hình loại trừ thư mục tạm/log/cache bộ cài khi commit
│
├── src/                             # Toàn bộ mã nguồn C# Backend & Web Frontend
│   ├── Program.cs                   # Điểm vào ứng dụng, Assembly Loader, WebView2 Host, Tray & Taskbar Overlay
│   ├── LocalApiServer.cs            # Máy chủ HTTP REST API nội bộ kết nối giao diện Web <-> C# Services
│   ├── LapDoctor-UI.html            # Mã nguồn giao diện Web SPA chính (được nhúng thẳng vào LapTool.exe)
│   ├── HardwareService.cs           # Quét đa luồng 7 nhóm phần cứng, Fan RPM, BIOS Password WMI, TGP, Wi-Fi
│   ├── LowLevelHardware.cs          # Đọc mức thấp SMBIOS RAM, Raw EDID & CIE 1931 Color Gamut, ACPI Battery
│   ├── StorageDeepInspector.cs      # Phân tích sâu 6 trụ cột SSD, NVMe/ATA SMART & Benchmark Direct I/O Q8T1/4K
│   ├── StressService.cs             # Engine tải nặng CPU, RAM 4-pattern, GPU (FurMark 2/Shader) & Disk Read 0-Write
│   ├── BurnInService.cs             # Engine treo test 24H hỗn hợp, chống Sleep, dò kẹt phím & báo động lỗi
│   ├── EventLogService.cs           # Trình phân tích nhanh Windows Event Viewer & Từ điển 47+ mã lỗi/BSOD
│   ├── ToolsService.cs              # 65+ tiện ích kỹ thuật: Setup máy mới, LAN/Printer, Bloatware, 4K Wallpaper, WinBio...
│   ├── AppInstallerService.cs       # Kho 50 phần mềm, quản lý cache USB Offline, cài/nâng cấp/gỡ hàng loạt
│   ├── VietnameseFontConverter.cs   # Bộ chuyển mã Font TCVN3 <-> VNI <-> Unicode Offline (Clipboard, Text & .docx)
│   ├── DiskHealthEngine.cs          # Engine đọc SMART NVMe / ATA / M.2 SATA / CSMI RAID & bảng Quirk theo dòng ổ
│   ├── MediaControlService.cs       # Điều khiển Core Audio (Loa L/R, Mic, chọn thiết bị mặc định, Mono) & Camera Studio
│   ├── PhoneLinkService.cs          # Máy chủ Web QR truyền File & Clipboard 2 chiều qua Wi-Fi + Scrcpy + AirPlay
│   ├── LunarCalendarWidget.cs       # Widget Lịch Âm 5D kính mờ ngoài Desktop (Âm lịch VN, Can Chi, ghi chú, Tết)
│   ├── JsonLite.cs                  # Thư viện Serialize / Parse JSON gọn nhẹ tự viết, không phụ thuộc DLL ngoài
│   └── packages/                    # Các gói thư viện nhúng vào file thực thi:
│       ├── microsoft.web.webview2.1.0.4370.26/
│       ├── librehardwaremonitorlib.0.9.6/
│       ├── diskinfotoolkit.1.1.2/
│       ├── ramspdtoolkit-ndd.1.4.2/
│       ├── hidsharp.2.6.4/
│       ├── blacksharp.core.1.0.7/
│       └── system.memory / buffers / numerics.vectors / runtime.compilerservices.unsafe
│
├── tools/                           # Thư mục công cụ kỹ thuật Portable đi kèm trên USB (tùy chọn)
│   ├── furmark/                     # Nơi lưu FurMark 2 Portable (tự tải từ UI hoặc chép sẵn furmark.exe)
│   ├── drivers/                     # Kho chứa gói Driver Offline trên USB (Wi-Fi, LAN, Máy in...)
│   ├── office/                      # Nơi lưu bộ cài Microsoft Office Deployment Tool (ODT) Offline
│   ├── scrcpy/                      # Công cụ chiếu màn hình Android / AirPlay tự nạp khi sử dụng
│   └── acronis/                     # Công cụ Acronis True Image Portable để bung file .TIB
│
├── apps/                            # (Runtime) Kho lưu bộ cài .exe/.msi/.zip để tái cài đặt Offline trên USB
├── logs/                            # (Runtime) Nhật ký nhiệt độ Stress Test & Burn-In (stress_*.csv)
├── reports/                         # (Runtime) Nơi xuất Phiếu báo cáo kiểm định HTML & báo cáo Burn-In
└── transfers/                       # (Runtime) Thư mục nhận tệp tin gửi từ Điện thoại qua mã QR Wi-Fi
```

---

## 🛠 Yêu cầu hệ thống & Hướng dẫn tự biên dịch (Build)

### Yêu cầu môi trường chạy
- **Hệ điều hành:** Windows 10 / Windows 11 (64-bit).
- **Nền tảng có sẵn:** `.NET Framework 4.7.2+` và `Microsoft Edge WebView2 Runtime` (tích hợp sẵn trên Windows 10/11; nếu máy Win bản rút gọn thiếu WebView2, ứng dụng tự động mở giao diện trên trình duyệt mặc định).
- **Quyền Administrator:** Khuyến nghị chạy với quyền Admin để đọc trọn vẹn SMART ổ cứng, cảm biến nhiệt độ/điện áp, đo tốc độ Direct I/O vật lý và thực thi các tác vụ sửa lỗi hệ thống.
- **Tham số dòng lệnh hỗ trợ:**
  - `LapTool.exe` — Mở giao diện đầy đủ của ứng dụng.
  - `LapTool.exe --lunar` — Chỉ khởi chạy độc lập **Widget Lịch Âm 5D ngoài Desktop** (dùng cho chế độ tự khởi động nhẹ cùng Windows).

### Tự biên dịch ra `LapTool.exe` (Không cần cài Visual Studio / .NET SDK)
Dự án sử dụng trực tiếp trình biên dịch C# (`csc.exe`) có sẵn trong mọi bản Windows (`C:\Windows\Microsoft.NET\Framework64\v4.0.30319\csc.exe`). Tại thư mục gốc dự án, chạy lệnh:

```powershell
powershell -ExecutionPolicy Bypass -File .\build.ps1
```

Script `build.ps1` sẽ tự động:
1. Đồng bộ `src\LapDoctor-UI.html` sang `LapDoctor-Frontend.html` ở thư mục gốc.
2. Nhúng toàn bộ các thư viện `.dll` (managed + native `WebView2Loader`) và giao diện `LapDoctor-UI.html` vào tài nguyên (Embedded Resources).
3. Xuất ra một tệp thực thi độc lập duy nhất **`LapTool.exe`**.

---

## 📌 Lưu ý kỹ thuật về độ chuẩn màu màn hình (EDID)
- Các chỉ số **% sRGB, % DCI-P3, % Adobe RGB, % NTSC** được tính toán trực tiếp bằng hình học không gian màu từ **10 byte tọa độ sắc độ CIE 1931** lưu trong chip **EDID** của tấm nền màn hình.
- Thông số phản ánh năng lực dải màu gốc do nhà sản xuất tấm nền công bố trong phần cứng. Với nhu cầu hiệu chỉnh màu in ấn/điện ảnh chuyên sâu hoặc đo độ xuống màu của đèn nền theo thời gian, vẫn cần sử dụng mắt đo quang học chuyên dụng (Colorimeter).

---

## 📋 Nhật ký phiên bản (Changelog)
Xem đầy đủ lịch sử cập nhật từ **`v1.0.0`** đến **`v1.2.27`** tại [CHANGELOG.md](CHANGELOG.md).

---

## 👤 Thông tin Tác giả & Liên hệ
- **Thương hiệu:** [LapLapCanTho.store](https://laplapcantho.store) — Hệ thống mua bán & kiểm định Laptop uy tín Cần Thơ
- **Tác giả:** **Trần Phi Hào**
- **Hotline / Zalo:** [0978.648.720](https://zalo.me/0978648720)
- **Facebook:** [facebook.com/tranphihao2k3](https://www.facebook.com/tranphihao2k3)
