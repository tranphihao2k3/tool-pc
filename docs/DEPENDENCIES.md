# Kiểm kê sơ bộ 01.03

Đối chiếu build.ps1 và metadata cục bộ ngày 30/12/2026. Các liên kết NuGet dùng để tra cứu. Đã đối chiếu 13 DLL, 10 nuspec và 3 file LICENSE/NOTICE với NuGet. Việc này chưa xác nhận đầy đủ quyền phân phối.

| Thành phần | Phiên bản | Khai báo | Bằng chứng |
|---|---|---|---|
| [BlackSharp.Core](https://www.nuget.org/packages/BlackSharp.Core/1.0.7) | 1.0.7 | MPL-2.0 | [BlackSharp.Core.nuspec](../src/packages/blacksharp.core.1.0.7/BlackSharp.Core.nuspec) |
| [DiskInfoToolkit](https://www.nuget.org/packages/DiskInfoToolkit/1.1.2) | 1.1.2 | MPL-2.0 | [DiskInfoToolkit.nuspec](../src/packages/diskinfotoolkit.1.1.2/DiskInfoToolkit.nuspec) |
| [HidSharp](https://www.nuget.org/packages/HidSharp/2.6.4) | 2.6.4 | LICENSE.txt | [HidSharp.nuspec](../src/packages/hidsharp.2.6.4/HidSharp.nuspec) |
| [LibreHardwareMonitorLib](https://www.nuget.org/packages/LibreHardwareMonitorLib/0.9.6) | 0.9.6 | MPL-2.0 | [LibreHardwareMonitorLib.nuspec](../src/packages/librehardwaremonitorlib.0.9.6/LibreHardwareMonitorLib.nuspec) |
| [Microsoft.Web.WebView2](https://www.nuget.org/packages/Microsoft.Web.WebView2/1.0.4370.26) | 1.0.4370.26 | LICENSE.txt | [Microsoft.Web.WebView2.nuspec](../src/packages/microsoft.web.webview2.1.0.4370.26/Microsoft.Web.WebView2.nuspec) |
| [RAMSPDToolkit-NDD](https://www.nuget.org/packages/RAMSPDToolkit-NDD/1.4.2) | 1.4.2 | MPL-2.0 | [RAMSPDToolkit-NDD.nuspec](../src/packages/ramspdtoolkit-ndd.1.4.2/RAMSPDToolkit-NDD.nuspec) |
| [System.Buffers](https://www.nuget.org/packages/System.Buffers/4.6.1) | 4.6.1 | MIT | [System.Buffers.nuspec](../src/packages/system.buffers.4.6.1/System.Buffers.nuspec) |
| [System.Memory](https://www.nuget.org/packages/System.Memory/4.6.3) | 4.6.3 | MIT | [System.Memory.nuspec](../src/packages/system.memory.4.6.3/System.Memory.nuspec) |
| [System.Numerics.Vectors](https://www.nuget.org/packages/System.Numerics.Vectors/4.6.1) | 4.6.1 | MIT | [System.Numerics.Vectors.nuspec](../src/packages/system.numerics.vectors.4.6.1/System.Numerics.Vectors.nuspec) |
| [System.Runtime.CompilerServices.Unsafe](https://www.nuget.org/packages/System.Runtime.CompilerServices.Unsafe/6.1.2) | 6.1.2 | MIT | [System.Runtime.CompilerServices.Unsafe.nuspec](../src/packages/system.runtime.compilerservices.unsafe.6.1.2/System.Runtime.CompilerServices.Unsafe.nuspec) |
| PawnIO | 2.2.0.0 | GPL-2.0-or-later theo tag, cần đối chiếu binary | [INF](../src/drivers/pawnio/pawnio.inf), CAT, SYS |
| Biểu tượng LapTool | Chưa rõ | Chờ xác minh | src/app.ico |

## Kết quả đối chiếu

- Chạy `python docs/verify-nuget.py` từ gốc dự án để kiểm tra lại [26 SHA-256](NUGET-HASHES.md) với gói NuGet. Chạy `python docs/generate-notices.py` để tạo [văn bản nhúng](../src/ThirdPartyNotices.txt) trước khi build. Kiểm tra lại nếu đổi phiên bản.
- HidSharp có Apache-2.0. WebView2 SDK có điều khoản ba điểm và NOTICE riêng. Giữ nguyên văn bản hai gói, không dùng tên Microsoft để quảng bá. Runtime cần xem riêng.
- Bốn gói System có MIT. Đã kèm thông báo và giấy phép. Bốn gói MPL-2.0 có liên kết mã nguồn theo commit trong nuspec. Cần kiểm chứng người nhận tải được mã nguồn tương ứng và bổ sung phần đã sửa nếu có.
- [PawnIO 2.2.0](https://github.com/namazso/PawnIO/tree/2.2.0) có ngoại lệ ghi trong README. Đã kèm README và COPYING. Chữ ký CAT hợp lệ trên máy kiểm tra. Chưa xác nhận nguồn tương ứng của SYS, thành phần con, phạm vi ngoại lệ hay phương án cung cấp đầy đủ mã nguồn driver.
- Tham chiếu [MPL](https://www.mozilla.org/en-US/MPL/2.0/FAQ/), [Apache](https://www.apache.org/licenses/LICENSE-2.0), [MIT](https://opensource.org/license/mit).

## Chưa duyệt phân phối

Kiểm tra phụ thuộc bắc cầu và tài nguyên trong DLL, nguồn biểu tượng và font. Tách quyền tự tải từ nhà cung cấp khỏi quyền đóng gói trong USB, kể cả Windows ISO, Office Deployment Tool, Office CDN và driver OEM. Không coi bản kiểm kê này là xác nhận đủ điều kiện bán.

### Danh mục nhận diện từ AppInstallerService.cs

Các dòng dưới đây chờ đánh giá điều khoản theo phiên bản thực tải và nguồn. Cần rà riêng bộ cài qua script và công cụ ngoài danh mục.

| ID | Ứng dụng | Nhóm |
|---|---|---|
| chrome | Google Chrome | office |
| coccoc | Trình duyệt Cốc Cốc | office |
| evkey | EVKey (Gõ tiếng Việt) | office |
| unikey | UniKey 4.6 RC2 (64-bit) | office |
| 7zip | 7-Zip (Giải nén miễn phí) | office |
| winrar | WinRAR 64-bit | office |
| zalo | Zalo PC | office |
| libreoffice | LibreOffice (Bộ Office miễn phí) | office |
| foxit | Foxit PDF Reader | office |
| vlc | VLC Media Player | office |
| ultraviewer | UltraViewer (Hỗ trợ từ xa) | office |
| anydesk | AnyDesk | office |
| firefox | Mozilla Firefox | office |
| telegram | Telegram Desktop | office |
| zoom | Zoom Workplace | office |
| teams | Microsoft Teams | office |
| sumatrapdf | SumatraPDF (Siêu nhẹ) | office |
| notepadpp | Notepad++ | office |
| discord | Discord | office |
| spotify | Spotify | office |
| obs | OBS Studio | office |
| sharex | ShareX (Chụp & Quay màn hình) | office |
| vcredist64 | Visual C++ 2015–2022 (x64) | runtime |
| vcredist86 | Visual C++ 2015–2022 (x86) | runtime |
| directx | DirectX End-User Runtime | runtime |
| dotnet8 | .NET Desktop Runtime 8.0 | runtime |
| pawnio | PawnIO (Driver Cảm Biến +12V & Nhiệt CPU) | runtime |
| temurin21 | Eclipse Temurin JRE 21 (Java) | runtime |
| armoury | ASUS Armoury Crate | oem |
| ghelper | G-Helper (Tối ưu ASUS siêu nhẹ) | oem |
| myasus | MyASUS | oem |
| nitrosense | Acer NitroSense | oem |
| predatorsense | Acer PredatorSense | oem |
| vantage | Lenovo Vantage | oem |
| legiontoolkit | Lenovo Legion Toolkit | oem |
| msicenter | MSI Center | oem |
| omenhub | HP OMEN Gaming Hub | oem |
| dellupdate | Dell Command | Update | oem |
| nvidiaapp | NVIDIA App (Driver & Game Ready) | oem |
| cpuz | CPU-Z | util |
| gpuz | GPU-Z | util |
| cdi | CrystalDiskInfo | util |
| hdsentinel | Hard Disk Sentinel Pro | util |
| batterymon | BatteryMon (PassMark) | util |
| everything | Everything Search | util |
| revo | Revo Uninstaller Free | util |
| hwinfo | HWiNFO64 | util |
| cdm | CrystalDiskMark | util |
| rufus | Rufus (Tạo USB Boot) | util |
| afterburner | MSI Afterburner | util |
| vscode | Visual Studio Code | util |
