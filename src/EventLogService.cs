using System;
using System.Collections.Generic;
using System.Diagnostics.Eventing.Reader;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;

namespace LapDoctor
{
    /// <summary>
    /// Phân tích chuyên sâu Windows Event Viewer (System + Application) và C:\Windows\Minidump:
    /// - Giải mã tham số BugCheck (P1..P4), Kernel-Power 41 (uint32 BugcheckCode, SleepInProgress, PowerButtonTimestamp),
    ///   WHEA-Logger (ErrorSource, APICId nhân CPU, PCIe Vendor/Device ID), LiveKernelEvent (141/117/144/1a8),
    ///   ổ đĩa vật lý gặp lỗi, tiến trình gây tràn bộ nhớ ảo (Event 2004) và module gây crash ứng dụng.
    /// - Tương quan chéo các sự kiện để đưa ra kết luận nguyên nhân gốc sát thực tế kỹ thuật nhất.
    /// - Từ điển tra cứu 120+ mã lỗi BSOD (0x...) và Windows Event ID bằng tiếng Việt chi tiết.
    /// </summary>
    public class EventLogService
    {
        public class ErrorMeta
        {
            public string Code;       // "Event 41" or "0x00000116"
            public string Kind;       // "event" or "bsod"
            public string Category;   // power, bsod, thermal, hardware, gpu, disk, net
            public string Severity;   // bad, warn
            public string Title;
            public string Cause;
            public string Fix;
        }

        private static readonly List<ErrorMeta> BsodList = BuildBsodList();
        private static readonly Dictionary<string, ErrorMeta> BsodCatalog = BuildBsodMap(BsodList);
        private static readonly List<ErrorMeta> EventCatalog = BuildEventCatalog();

        private static ErrorMeta Meta(string code, string kind, string cat, string sev, string title, string cause, string fix)
        {
            return new ErrorMeta
            {
                Code = code,
                Kind = kind,
                Category = cat,
                Severity = sev,
                Title = title,
                Cause = cause,
                Fix = fix
            };
        }

        private static Dictionary<string, ErrorMeta> BuildBsodMap(List<ErrorMeta> list)
        {
            var dict = new Dictionary<string, ErrorMeta>(StringComparer.OrdinalIgnoreCase);
            foreach (var item in list)
            {
                dict[item.Code] = item;
            }
            return dict;
        }

        private static List<ErrorMeta> BuildBsodList()
        {
            return new List<ErrorMeta>
            {
                // ================= 1. PHẦN CỨNG: CPU / RAM / MAINBOARD / WHEA =================
                Meta("0x00000124", "bsod", "hardware", "bad",
                    "WHEA_UNCORRECTABLE_ERROR — Lỗi phần cứng mức nhân CPU / PCIe / NVMe",
                    "Phần cứng báo lỗi không thể tự sửa qua kiến trúc WHEA. Tham số P1=0x0: lỗi nhân/cache CPU hoặc thiếu áp VCore; P1=0x4: lỗi đường truyền PCI Express (VGA rời, SSD NVMe, Wi-Fi); P1=0x10: lỗi controller thiết bị (rất hay do SSD NVMe lỗi).",
                    "Kiểm tra nhiệt độ CPU/GPU, tắt ép xung/Undervolt (reset BIOS), tháo vệ sinh cắm lại SSD NVMe & VGA, chạy CPU/RAM Stress Test."),

                Meta("0x00000101", "bsod", "hardware", "bad",
                    "CLOCK_WATCHDOG_TIMEOUT — Một nhân CPU bị treo không phản hồi ngắt xung",
                    "Một luồng xử lý của CPU không phản hồi tín hiệu đồng hồ từ nhân khác trong thời gian quy định. Nguyên nhân chính: thiếu điện áp VCore (do Undervolt/OC hoặc VRM main yếu), quá nhiệt nặng, hoặc lỗi vật lý nhân CPU (hay gặp trên Intel Gen 13/14 hoặc Ryzen lỗi core).",
                    "Reset BIOS về mặc định, cập nhật BIOS/Microcode mới nhất, kiểm tra nhiệt độ CPU khi full load và test ổn định từng nhân CPU."),

                Meta("0x0000009C", "bsod", "hardware", "bad",
                    "MACHINE_CHECK_EXCEPTION — Ngoại lệ phần cứng trực tiếp từ CPU (MCE)",
                    "Bộ xử lý phát hiện lỗi phần cứng nghiêm trọng ở Bus hệ thống, bộ nhớ Cache L1/L2/L3, bộ điều khiển RAM tích hợp hoặc sụt nguồn cấp CPU.",
                    "Reset BIOS, kiểm tra bộ nguồn PSU / mạch VRM mainboard, kiểm tra nhiệt độ CPU và test từng thanh RAM."),

                Meta("0x0000012B", "bsod", "hardware", "bad",
                    "FAULTY_HARDWARE_CORRUPTED_PAGE — Lỗi lật bit vật lý trên thanh RAM",
                    "Trình nén bộ nhớ của Windows (Memory Compression) giải nén một trang RAM và phát hiện lỗi sai lệch 1 bit đơn lẻ (Single-bit flip) — gần như 99% do chip nhớ trên thanh RAM bị lỗi vật lý hoặc XMP/DOCP không ổn định.",
                    "Tắt XMP/EXPO trong BIOS để thử tốc độ JEDEC gốc, vệ sinh chân RAM và chạy bài Test RAM để xác định thanh RAM hỏng cần thay."),

                Meta("0x0000001A", "bsod", "hardware", "bad",
                    "MEMORY_MANAGEMENT — Lỗi nghiêm trọng trình quản lý bộ nhớ vật lý (RAM)",
                    "Cấu trúc quản lý bộ nhớ ảo/vật lý bị sai lệch. Nếu tham số P1=0x41790, 0x41792, 0x41793 hoặc 0x61941: hỏng bảng trang phần cứng do thanh RAM lỗi bit; các mã P1 khác có thể do pagefile trên ổ cứng lỗi hoặc driver ghi đè bộ nhớ.",
                    "Chạy Test RAM (hoặc Windows Memory Diagnostic), tháo lắp vệ sinh khe RAM, thử chạy từng thanh RAM độc lập và kiểm tra sức khỏe SSD."),

                Meta("0x00000050", "bsod", "hardware", "bad",
                    "PAGE_FAULT_IN_NONPAGED_AREA — Truy cập địa chỉ bộ nhớ không hợp lệ",
                    "Nhân Windows hoặc driver đọc địa chỉ vùng nhớ Non-Paged không tồn tại. Nguyên nhân phổ biến: thanh RAM bị lỗi bit, cache L2 CPU lỗi, driver xung đột (antivirus/card màn hình) hoặc phân vùng chứa pagefile.sys bị bad sector.",
                    "Test RAM trước tiên, kiểm tra S.M.A.R.T ổ cứng, gỡ driver/phần mềm bảo mật mới cài và chạy lệnh sfc /scannow."),

                Meta("0x0000004E", "bsod", "hardware", "bad",
                    "PFN_LIST_CORRUPT — Hỏng danh sách khung trang bộ nhớ vật lý (PFN)",
                    "Cơ sở dữ liệu theo dõi các trang RAM vật lý (Page Frame Number) bị ghi hỏng — nguyên nhân hàng đầu là thanh RAM lỗi phần cứng hoặc driver truyền dữ liệu I/O DMA sai địa chỉ.",
                    "Chạy Test RAM kỹ, thử từng thanh RAM ở từng khe trên mainboard và cập nhật bộ driver Chipset/Storage."),

                Meta("0x0000007F", "bsod", "hardware", "bad",
                    "UNEXPECTED_KERNEL_MODE_TRAP — Bẫy ngoại lệ phần cứng CPU/RAM",
                    "CPU phát sinh bẫy lỗi ở chế độ nhân mà kernel không bắt được. P1=0x8 (Double Fault - tràn ngăn xếp nhân do driver hoặc lỗi phần cứng CPU/RAM); P1=0x0 (chia cho 0); P1=0xD (General Protection Fault do RAM lỗi bit).",
                    "Kiểm tra RAM & xung nhịp RAM (tắt XMP), kiểm tra nhiệt độ CPU, cập nhật BIOS và gỡ các driver can thiệp sâu mức nhân."),

                Meta("0x00000109", "bsod", "hardware", "bad",
                    "CRITICAL_STRUCTURE_CORRUPTION — Vùng bộ nhớ lõi Kernel bị biến đổi bất thường",
                    "Kernel Patch Protection (PatchGuard) phát hiện vùng mã hoặc bảng IDT/GDT/MSR của nhân Windows bị thay đổi — thường do RAM bị lật bit ngẫu nhiên, driver cổ/crack can thiệp kernel hoặc rootkit.",
                    "Chạy Test RAM (rất hay do RAM lỗi 1 bit làm sai lệch mã lệnh kernel trong bộ nhớ), quét mã độc và gỡ phần mềm can thiệp hệ thống."),

                Meta("0x0000013A", "bsod", "hardware", "bad",
                    "KERNEL_MODE_HEAP_CORRUPTION — Hỏng vùng nhớ Heap của nhân Windows",
                    "Bộ quản lý cấp phát bộ nhớ Heap mức nhân phát hiện cấu trúc biên bị ghi đè (buffer overrun / use-after-free) bởi một driver lỗi hoặc do RAM không ổn định.",
                    "Cập nhật toàn bộ driver mạng, âm thanh, VGA, chipset; nếu mã lỗi xuất hiện ngẫu nhiên với nhiều tiến trình khác nhau → Test RAM."),

                Meta("0x00000019", "bsod", "hardware", "bad",
                    "BAD_POOL_HEADER — Hỏng tiêu đề vùng nhớ Kernel Pool",
                    "Header quản lý khối nhớ cấp phát cho driver bị hỏng, thường do driver bộ nhớ/mạng ghi tràn bộ đệm hoặc thanh RAM bị lỗi ô nhớ.",
                    "Kiểm tra RAM, cập nhật driver Storage (IRST/NVMe) và driver mạng Wi-Fi/LAN."),

                Meta("0x0000003D", "bsod", "hardware", "bad",
                    "INTERRUPT_EXCEPTION_NOT_HANDLED — Lỗi xử lý tín hiệu ngắt phần cứng (IRQ)",
                    "Trình phục vụ ngắt phần cứng gặp ngoại lệ không xử lý được do thiết bị PCIe (VGA, Wi-Fi, Capture Card) lỗi phần cứng hoặc xung đột BIOS ACPI.",
                    "Cập nhật BIOS & driver Chipset, tháo lắp lại các thiết bị gắn khe PCIe/M.2."),

                Meta("0x0000019C", "bsod", "gpu", "bad",
                    "WIN32K_POWER_WATCHDOG_TIMEOUT — Treo tiến trình đồ họa khi chuyển trạng thái nguồn",
                    "Hệ thống con đồ họa Win32k không hoàn tất lệnh bật/tắt màn hình đúng hạn (thường gặp trên laptop chạy song song iGPU + dGPU khi gập/mở máy hoặc rút sạc).",
                    "Cập nhật cả driver iGPU (Intel/AMD) lẫn dGPU (NVIDIA/AMD), cập nhật BIOS và tắt Fast Startup."),

                // ================= 2. CARD ĐỒ HỌA (GPU / DISPLAY / DIRECTX / VRAM) =================
                Meta("0x00000116", "bsod", "gpu", "bad",
                    "VIDEO_TDR_FAILURE — Card đồ họa bị treo cứng và không thể khôi phục",
                    "GPU ngừng phản hồi quá 2 giây (Timeout Detection & Recovery), Windows cố reset driver hiển thị (nvlddmkm.sys / amdkmdag.sys / igdkmdn64.sys) nhưng thất bại. Nguyên nhân: driver VGA xung đột, quá nhiệt GPU/VRAM, sụt nguồn PCIe hoặc lỗi hàn BGA chip GPU/VRAM.",
                    "Dùng DDU (Display Driver Uninstaller) trong Safe Mode gỡ sạch và cài bản driver WHQL ổn định; kiểm tra nhiệt độ GPU/HotSpot bằng FurMark. Nếu vẫn bị ngay khi tải nhẹ hoặc kèm rác hình → lỗi phần cứng GPU/VRAM."),

                Meta("0x00000117", "bsod", "gpu", "bad",
                    "VIDEO_TDR_TIMEOUT_DETECTED — Treo nhân đồ họa GPU (LiveKernelEvent 117/141)",
                    "GPU không phản hồi lệnh render nên Windows phải khởi tạo lại driver màn hình (gây đen màn hình vài giây, văng game/phần mềm đồ họa mà chưa sập hẳn sang màn hình xanh).",
                    "Hạ xung ép GPU (nếu có), cài lại driver VGA sạch bằng DDU, vệ sinh tra keo tản nhiệt GPU và kiểm tra nguồn cấp VGA."),

                Meta("0x00000119", "bsod", "gpu", "bad",
                    "VIDEO_SCHEDULER_INTERNAL_ERROR — Lỗi nội bộ bộ lập lịch khung hình GPU",
                    "Bộ lập lịch đồ họa DirectX (dxgmms2.sys) phát hiện hàng đợi lệnh gửi xuống GPU bị hỏng hoặc vi phạm đồng bộ — thường do lỗi driver VGA, Hardware-Accelerated GPU Scheduling (HAGS) xung đột hoặc chip nhớ VRAM lỗi.",
                    "Cài sạch driver VGA, thử tắt 'Hardware-accelerated GPU scheduling' trong cài đặt Graphics của Windows và chạy GPU Stress Test kiểm tra VRAM."),

                Meta("0x0000010E", "bsod", "gpu", "bad",
                    "VIDEO_MEMORY_MANAGEMENT_INTERNAL — Lỗi quản lý bộ nhớ đồ họa VRAM",
                    "Trình quản lý bộ nhớ video của DirectX gặp lỗi nghiêm trọng khi cấp phát/thu hồi VRAM hoặc bộ nhớ chia sẻ (Shared GPU Memory).",
                    "Dùng DDU cài lại driver iGPU + dGPU, chạy bài test VRAM/FurMark; nếu kèm sọc/chấm màu trên màn hình → lỗi chip VRAM."),

                Meta("0x00000113", "bsod", "gpu", "bad",
                    "VIDEO_DXGKRNL_FATAL_ERROR — Lỗi nghiêm trọng nhân DirectX Graphics (dxgkrnl.sys)",
                    "Rất phổ biến trên Laptop Gaming có 2 card đồ họa (NVIDIA Optimus / Advanced Optimus / MUX Switch) khi dGPU rời thức dậy từ chế độ tiết kiệm điện D3cold nhưng không phản hồi lệnh ACPI/PCIe.",
                    "Cài đúng bộ driver Chipset + iGPU + dGPU từ trang chủ hãng Laptop (OEM), cập nhật BIOS/VBIOS và thử chuyển MUX Switch hoặc tắt Fast Startup."),

                Meta("0x000000EA", "bsod", "gpu", "bad",
                    "THREAD_STUCK_IN_DEVICE_DRIVER — Luồng xử lý bị kẹt vô hạn trong driver VGA",
                    "Một luồng đồ họa bị lặp vô tận trong driver card màn hình chờ phần cứng GPU chuyển trạng thái nhàn rỗi.",
                    "Gỡ sạch và cập nhật driver card đồ họa, cập nhật BIOS và kiểm tra nhiệt độ GPU."),

                Meta("0x000001A8", "bsod", "gpu", "warn",
                    "VIDEO_DXGKRNL_BLACK_SCREEN_LIVEDUMP — Đen màn hình do lỗi xuất hình DirectX",
                    "Windows ghi nhận màn hình bị tối đen bất thường khi chuyển độ phân giải, tần số quét, HDR hoặc thức dậy từ chế độ Sleep.",
                    "Cập nhật driver đồ họa iGPU/dGPU, kiểm tra cáp màn hình (DisplayPort/HDMI/cáp eDP laptop) và tắt thử HDR/VRR."),

                Meta("0x000001B8", "bsod", "gpu", "warn",
                    "VIDEO_MINIPORT_BLACK_SCREEN_LIVEDUMP — Driver màn hình không xuất tín hiệu hình ảnh",
                    "Driver miniport của card đồ họa không hoàn tất quá trình bật tấm nền hiển thị khiến màn hình đen dù máy vẫn chạy.",
                    "Cài lại driver VGA chuẩn WHQL, cập nhật BIOS và kiểm tra cáp xuất hình."),

                // ================= 3. Ổ CỨNG (SSD / NVME / HDD / NTFS / BOOT) =================
                Meta("0x0000007A", "bsod", "disk", "bad",
                    "KERNEL_DATA_INPAGE_ERROR — Không đọc được trang dữ liệu nhân từ ổ cứng/Pagefile",
                    "Windows đọc dữ liệu từ file phân trang (pagefile.sys) trên ổ đĩa nhưng thất bại. Xem tham số P2: 0xC000009C = Bad Sector/lỗi NAND vật lý; 0xC000009D hoặc 0xC000000E = ổ cứng bị lỏng cáp/rớt kết nối khe M.2; 0xC0000185 = lỗi mạch giao tiếp I/O.",
                    "Kiểm tra ngay S.M.A.R.T ổ cứng (Media Errors / Reallocated Sectors), tháo vệ sinh cắm chặt lại khe M.2/cáp SATA và sao lưu dữ liệu khẩn cấp nếu ổ báo Bad."),

                Meta("0x00000077", "bsod", "disk", "bad",
                    "KERNEL_STACK_INPAGE_ERROR — Không nạp được ngăn xếp Kernel từ ổ cứng",
                    "Tương tự lỗi 0x7A: ổ cứng hệ thống gặp lỗi đọc/ghi vật lý hoặc rớt kết nối tạm thời khi nạp trang bộ nhớ nhân.",
                    "Kiểm tra S.M.A.R.T ổ cứng hệ thống, vệ sinh khe cắm SSD/cáp SATA và quét lỗi phân vùng."),

                Meta("0x0000007B", "bsod", "disk", "bad",
                    "INACCESSIBLE_BOOT_DEVICE — Không thể truy cập ổ đĩa khởi động Windows",
                    "Bootloader nạp xong nhân Windows nhưng nhân không thấy phân vùng C:. Nguyên nhân kinh điển: BIOS đổi chế độ Intel VMD / RST ↔ AHCI sau khi reset/update BIOS, thiếu driver lưu trữ NVMe/RAID, hỏng bảng BCD hoặc chết SSD.",
                    "Vào BIOS thử bật/tắt Intel VMD (hoặc đổi SATA Mode AHCI ↔ RAID/RST), kiểm tra BIOS có nhận tên SSD không và sửa Boot bằng WinPE."),

                Meta("0x000000ED", "bsod", "disk", "bad",
                    "UNMOUNTABLE_BOOT_VOLUME — Không thể gắn kết (Mount) phân vùng khởi động",
                    "Hệ thống tệp NTFS trên ổ C: bị hỏng nặng phần Master File Table ($MFT) do mất điện đột ngột khi đang ghi hoặc ổ cứng bị Bad Sector đầu ổ.",
                    "Khởi động vào WinRE / USB WinPE chạy lệnh 'chkdsk C: /f /r', kiểm tra sức khỏe S.M.A.R.T ổ cứng trước khi cài lại Win."),

                Meta("0x000000EF", "bsod", "disk", "bad",
                    "CRITICAL_PROCESS_DIED — Tiến trình sống còn của Windows (csrss/smss/svchost) bị sập",
                    "Một tiến trình hệ thống tối quan trọng bị tắt đột ngột. Rất thường xảy ra khi SSD hệ thống bị nghẽn/rớt kết nối giây lát, lỗi file hệ thống sau Windows Update hoặc hỏng ổ cứng/RAM.",
                    "Chạy 'DISM /Online /Cleanup-Image /RestoreHealth' và 'sfc /scannow', kiểm tra S.M.A.R.T & nhiệt độ SSD NVMe."),

                Meta("0x000000F4", "bsod", "disk", "bad",
                    "CRITICAL_OBJECT_TERMINATION — Ngắt đột ngột tiến trình lõi (Thường do rớt SSD hệ thống)",
                    "Tiến trình wininit.exe hoặc csrss.exe bị dừng vì không đọc được dữ liệu từ ổ C: — dấu hiệu kinh điển của SSD M.2/SATA bị rớt kết nối khi nóng lên hoặc sụt áp nguồn 3.3V.",
                    "Kiểm tra khe cắm M.2/cáp SATA, kiểm tra nhiệt độ SSD khi tải nặng, cập nhật firmware SSD và kiểm tra S.M.A.R.T."),

                Meta("0x00000154", "bsod", "disk", "bad",
                    "UNEXPECTED_STORE_EXCEPTION — Lỗi bất ngờ ở trình quản lý nén bộ nhớ & lưu trữ (Store)",
                    "Thành phần quản lý bộ nhớ nén và pagefile gặp ngoại lệ khi đọc dữ liệu từ ổ đĩa (I/O error) hoặc giải nén từ RAM bị lỗi.",
                    "Kiểm tra S.M.A.R.T ổ cứng hệ thống (đặc biệt mục Unsafe Shutdowns & Media Errors), cập nhật firmware SSD, tắt tạm Fast Startup và Test RAM."),

                Meta("0x000001C7", "bsod", "disk", "bad",
                    "STORE_DATA_STRUCTURE_CORRUPTION — Hỏng dữ liệu trong bộ đệm nén bộ nhớ (Memory Store)",
                    "Trang dữ liệu trong bộ nhớ nén của Windows bị sai checksum — gần như luôn do thanh RAM bị lỗi ô nhớ vật lý hoặc ổ chứa pagefile lỗi đọc/ghi.",
                    "Ưu tiên chạy Test RAM để tìm thanh RAM lỗi bit, sau đó kiểm tra S.M.A.R.T ổ cứng."),

                Meta("0x00000024", "bsod", "disk", "bad",
                    "NTFS_FILE_SYSTEM — Lỗi trình điều khiển hệ thống tệp NTFS (ntfs.sys)",
                    "Cấu trúc siêu dữ liệu phân vùng NTFS bị hỏng trên đĩa hoặc trong bộ nhớ đệm do sập nguồn ngang, rút nóng ổ đĩa hoặc ổ cứng bị Bad Sector.",
                    "Chạy 'chkdsk C: /f' để sửa cấu trúc tệp và kiểm tra S.M.A.R.T tất cả các ổ cứng đang gắn trên máy."),

                Meta("0x00000023", "bsod", "disk", "bad",
                    "FAT_FILE_SYSTEM — Lỗi hệ thống tệp FAT32 / Phân vùng EFI hoặc USB lỗi",
                    "Phân vùng định dạng FAT32 (phân vùng khởi động EFI hoặc thẻ nhớ/USB đang cắm) bị lỗi cấu trúc thư mục.",
                    "Rút thử USB/thẻ nhớ ngoài, chạy chkdsk kiểm tra phân vùng FAT32/EFI."),

                Meta("0xC000021A", "bsod", "disk", "bad",
                    "WINLOGON_FATAL_ERROR — Lỗi nghiêm trọng tiến trình đăng nhập (winlogon.exe / csrss.exe)",
                    "Hệ thống con chế độ người dùng (User-mode subsystem) bị hỏng không thể khởi tạo màn hình đăng nhập. Thường do hỏng file hệ thống Windows, bản cập nhật lỗi, xung đột driver chữ ký số hoặc ổ cứng lỗi.",
                    "Chạy DISM + SFC sửa file hệ thống, gỡ bản Windows Update gần nhất trong WinRE hoặc khôi phục System Restore."),

                Meta("0xC0000221", "bsod", "disk", "bad",
                    "STATUS_IMAGE_CHECKSUM_MISMATCH — Sai mã kiểm tra toàn vẹn file hệ thống (.dll / .sys)",
                    "Một tệp driver hoặc thư viện lõi của Windows bị biến đổi nội dung trên ổ cứng hoặc bị lỗi bit khi nạp lên RAM.",
                    "Chạy SFC / DISM để thay thế file lỗi, kiểm tra S.M.A.R.T ổ cứng và Test RAM."),

                Meta("0xC0000225", "bsod", "disk", "bad",
                    "STATUS_NOT_FOUND (Boot BCD Error) — Không tìm thấy tệp khởi động hệ điều hành",
                    " Dữ liệu cấu hình khởi động BCD trên phân vùng EFI bị mất hoặc trỏ sai phân vùng sau khi chia ổ / clone ổ cứng.",
                    "Dùng USB cài Win / WinPE chạy lệnh 'bcdboot C:\\Windows /s S: /f UEFI' để tạo lại bộ nạp khởi động."),

                // ================= 4. NGUỒN ĐIỆN / SLEEP / ACPI / MODERN STANDBY =================
                Meta("0x0000009F", "bsod", "power", "bad",
                    "DRIVER_POWER_STATE_FAILURE — Thiết bị treo khi chuyển chế độ Sleep / Hibernate / Tắt máy",
                    "Một driver không hoàn tất gói lệnh chuyển trạng thái nguồn (IRP_MJ_POWER). P1=0x3: thiết bị giữ chặn hàng đợi nguồn quá lâu; P1=0x4: hết thời gian chờ đồng bộ PnP. Rất hay gặp ở Laptop do driver Card VGA rời, Wi-Fi, Intel ME hoặc USB Hub.",
                    "Cập nhật driver Chipset, Intel Management Engine (MEI) / AMD PSP, Card Wi-Fi & VGA rời; tắt tính năng Fast Startup trong Windows."),

                Meta("0x000000A0", "bsod", "power", "bad",
                    "INTERNAL_POWER_ERROR — Lỗi nội bộ trình quản lý nguồn điện / Ngủ đông (Hibernate)",
                    "Trình quản lý nguồn Windows gặp lỗi khi ghi/đọc file ngủ đông hiberfil.sys (file quá nhỏ, SSD lỗi I/O hoặc firmware BIOS trả bảng ACPI sai).",
                    "Chạy lệnh 'powercfg -h off' rồi 'powercfg -h on' để tái tạo file ngủ đông, cập nhật BIOS và kiểm tra dung lượng trống ổ C:."),

                Meta("0x000000A5", "bsod", "power", "bad",
                    "ACPI_BIOS_ERROR — Bảng điều khiển nguồn ACPI của BIOS không tương thích",
                    "Firmware BIOS của bo mạch chủ có lỗi cấu trúc bảng ACPI hoặc cài đặt BIOS xung đột với chế độ quản lý nguồn của Windows.",
                    "Nạp (Flash) bản BIOS mới nhất từ hãng sản xuất và khôi phục cài đặt gốc BIOS (Load Optimized Defaults)."),

                Meta("0x0000014F", "bsod", "power", "bad",
                    "PDC_WATCHDOG_TIMEOUT — Treo máy khi ra/vào chế độ chờ Modern Standby (S0ix)",
                    "Power Dependency Coordinator bị treo quá thời gian quy định khi laptop chuyển sang ngủ chờ hiện đại (Modern Standby) — thường do driver Wi-Fi, Bluetooth, âm thanh hoặc SSD NVMe không chịu vào trạng thái ngủ.",
                    "Cập nhật BIOS, driver Wi-Fi/Bluetooth, Audio, Intel Serial IO / Chipset và firmware SSD NVMe."),

                // ================= 5. NHÂN WINDOWS / DRIVER XUNG ĐỘT / USB / MẠNG =================
                Meta("0x000000D1", "bsod", "bsod", "bad",
                    "DRIVER_IRQL_NOT_LESS_OR_EQUAL — Driver bên thứ 3 truy cập bộ nhớ sai mức ưu tiên IRQL",
                    "Một driver (thường được nêu tên trực tiếp trên màn hình xanh như rtwlane.sys, Netwtw10.sys, nvlddmkm.sys, kbdclass.sys, vgk.sys...) cố truy cập bộ nhớ phân trang khi đang chạy ở mức ngắt cao.",
                    "Xem tên file .sys đi kèm sự kiện để cập nhật hoặc gỡ đúng driver đó (rất hay gặp ở driver Wi-Fi/LAN, âm thanh, phần mềm chống gian lận game hoặc VPN)."),

                Meta("0x0000000A", "bsod", "bsod", "bad",
                    "IRQL_NOT_LESS_OR_EQUAL — Lỗi truy cập bộ nhớ mức nhân (ntoskrnl.exe) hoặc RAM không ổn định",
                    "Tiến trình mức nhân truy cập địa chỉ bộ nhớ sai quyền ở IRQL cao. Nếu gây ra bởi driver cụ thể → lỗi driver; nếu chỉ báo chung ntoskrnl.exe và xảy ra ngẫu nhiên → rất hay do RAM lỗi hoặc ép xung CPU/RAM không ổn định.",
                    "Chạy Test RAM, tắt XMP/OC nếu có, cập nhật BIOS/Chipset và kiểm tra các driver hoặc phần mềm diệt virus vừa cài."),

                Meta("0x00000133", "bsod", "bsod", "bad",
                    "DPC_WATCHDOG_VIOLATION — Driver xử lý ngắt trễ quá lâu gây đơ cứng toàn máy",
                    "P1=0x0: Một hàm DPC đơn lẻ chạy quá giới hạn thời gian; P1=0x1: Hệ thống bị kẹt liên tục ở mức ngắt DISPATCH_LEVEL (bão ngắt). Thủ phạm số 1 là driver SSD NVMe/SATA treo I/O, driver Card Wi-Fi hoặc Card VGA.",
                    "Cập nhật firmware SSD, driver lưu trữ (Intel RST/VMD/AMD Chipset), driver Wi-Fi và driver VGA."),

                Meta("0x0000003B", "bsod", "bsod", "bad",
                    "SYSTEM_SERVICE_EXCEPTION — Lỗi ngoại lệ khi chuyển lời gọi dịch vụ hệ thống",
                    "Một hàm hệ thống (thường trong win32kfull.sys, dxgkrnl.sys, fltmgr.sys hoặc driver đồ họa/antivirus) phát sinh lỗi truy cập bộ nhớ 0xC0000005.",
                    "Cập nhật driver VGA, chạy SFC / DISM sửa file Windows, gỡ thử phần mềm diệt virus bên thứ 3 hoặc phần mềm overlay màn hình."),

                Meta("0x0000001E", "bsod", "bsod", "bad",
                    "KMODE_EXCEPTION_NOT_HANDLED — Chương trình mức nhân phát sinh ngoại lệ không bắt được",
                    "Nhân Windows phát hiện lệnh bất hợp pháp hoặc vi phạm truy cập bộ nhớ (0xC0000005) từ một driver phần cứng/ảo hóa, hoặc do lỗi RAM.",
                    "Xem module .sys gây lỗi (nếu có), cập nhật driver mạng/VGA/ảo hóa, cập nhật BIOS và chạy Test RAM."),

                Meta("0x0000007E", "bsod", "bsod", "bad",
                    "SYSTEM_THREAD_EXCEPTION_NOT_HANDLED — Luồng hệ thống gặp lỗi nghiêm trọng (0x7E / 0x1000007E)",
                    "Một luồng nền của nhân hệ điều hành bị crash do driver thiết bị không tương thích (Âm thanh, Wi-Fi, USB, VGA) hoặc BIOS cũ.",
                    "Cập nhật bộ driver Chipset, Audio, Wi-Fi, VGA từ trang chủ hãng máy và kiểm tra dung lượng trống ổ C:."),

                Meta("0x1000007E", "bsod", "bsod", "bad",
                    "SYSTEM_THREAD_EXCEPTION_NOT_HANDLED_M — Luồng nhân bị sập do lỗi driver thiết bị",
                    "Biến thể minidump của mã 0x0000007E — một luồng nhân Windows dừng đột ngột bởi ngoại lệ trong driver phần cứng.",
                    "Kiểm tra tên file driver (.sys) trong chi tiết lỗi để cập nhật hoặc gỡ cài đặt driver đó."),

                Meta("0x00000139", "bsod", "bsod", "bad",
                    "KERNEL_SECURITY_CHECK_FAILURE — Phát hiện hỏng cấu trúc bảo mật ngăn xếp/danh sách nhân",
                    "Trình kiểm tra bảo mật nhanh (__fastfail) của Windows phát hiện hỏng danh sách liên kết (LIST_ENTRY), tràn bộ đệm stack cookie hoặc sai lệch bộ đếm tham chiếu trong driver/RAM.",
                    "Chạy Test RAM, chạy DISM & SFC sửa hệ điều hành và cập nhật các driver mạng/lưu trữ/bảo mật."),

                Meta("0x000000C2", "bsod", "bsod", "bad",
                    "BAD_POOL_CALLER — Driver giải phóng vùng nhớ Kernel Pool không hợp lệ hoặc giải phóng 2 lần",
                    "Lỗi lập trình trong một driver bên thứ 3 (USB, máy in, VPN, phần mềm ảo hóa, antivirus) cố giải phóng vùng nhớ đã đóng.",
                    "Gỡ hoặc cập nhật các phần mềm VPN, tường lửa/diệt virus bên thứ 3, phần mềm giả lập hoặc driver ngoại vi vừa cài."),

                Meta("0x000000C5", "bsod", "bsod", "bad",
                    "DRIVER_CORRUPTED_EXPOOL — Driver làm hỏng vùng bộ nhớ mở rộng của nhân",
                    "Một driver truy cập vào vùng nhớ Pool đã được giải phóng trước đó.",
                    "Cập nhật toàn bộ driver thiết bị ngoại vi, gỡ phần mềm can thiệp hệ thống và kiểm tra RAM."),

                Meta("0x000000BE", "bsod", "bsod", "bad",
                    "ATTEMPTED_WRITE_TO_READONLY_MEMORY — Driver cố ghi đè vào vùng bộ nhớ chỉ đọc",
                    "Một driver bị lỗi logic cố sửa đổi đoạn mã lệnh hoặc dữ liệu hằng của nhân Windows.",
                    "Cập nhật hoặc gỡ driver vừa cài đặt gần thời điểm phát sinh lỗi; kiểm tra RAM."),

                Meta("0x000000CE", "bsod", "bsod", "bad",
                    "DRIVER_UNLOADED_WITHOUT_CANCELLING_PENDING_OPERATIONS — Driver tắt nhưng bỏ sót tác vụ ngầm",
                    "Một driver gỡ khỏi bộ nhớ mà chưa hủy hết các hẹn giờ/luồng gọi lại (callback), khiến Windows gọi vào vùng nhớ trống.",
                    "Cập nhật driver thiết bị USB, VPN, ảo hóa hoặc phần mềm bảo mật liên quan."),

                Meta("0x000000D3", "bsod", "bsod", "bad",
                    "DRIVER_PORTION_MUST_BE_NONPAGED — Driver đánh dấu sai vùng nhớ cấm phân trang",
                    "Driver truy cập dữ liệu đã bị đẩy xuống pagefile trong khi đang xử lý ngắt phần cứng.",
                    "Cập nhật driver mạng (Wi-Fi/LAN), âm thanh hoặc thiết bị USB."),

                Meta("0x000000F7", "bsod", "bsod", "bad",
                    "DRIVER_OVERRAN_STACK_BUFFER — Driver ghi tràn bộ đệm ngăn xếp (Stack Cookie)",
                    "Mã bảo vệ chống tràn ngăn xếp (GS Cookie) bị ghi đè trong một hàm driver hoặc do lỗi bit RAM.",
                    "Cập nhật toàn bộ driver phần cứng, quét mã độc và chạy Test RAM."),

                Meta("0x000000FE", "bsod", "net", "bad",
                    "BUGCODE_USB_DRIVER — Lỗi nghiêm trọng ở trình điều khiển cổng USB",
                    "Trình điều khiển USB 2.0/3.0 gặp lỗi phần cứng hoặc chập nguồn trên cổng USB (thiết bị ngoại vi rò điện, cáp USB chạm chập hoặc chip USB Hub lỗi).",
                    "Rút thử các thiết bị USB ngoại vi đang cắm, kiểm tra các cổng USB trên máy có bị gãy/chập chân đồng không và cập nhật driver Chipset."),

                Meta("0x00000144", "bsod", "net", "bad",
                    "BUGCODE_USB3_DRIVER — Lỗi phần cứng bộ điều khiển USB 3.0 / Type-C / Thunderbolt",
                    "Bộ điều khiển USB 3.x (xHCI) gặp lỗi giao tiếp phần cứng không phục hồi được hoặc hub Type-C bị lỗi.",
                    "Thử rút hub chuyển Type-C / thiết bị USB 3.0 ngoài, cập nhật BIOS và driver USB/Thunderbolt."),

                Meta("0x0000018B", "bsod", "bsod", "bad",
                    "SECURE_KERNEL_ERROR — Lỗi nhân bảo mật ảo hóa (VBS / Memory Integrity HVCI)",
                    "Nhân bảo mật Hyper-V / Core Isolation gặp lỗi không tương thích với BIOS ảo hóa hoặc driver cũ.",
                    "Cập nhật BIOS mới nhất, hoặc tạm tắt 'Memory Integrity' trong Windows Security → Core Isolation nếu dùng driver thiết bị cũ."),

                Meta("0x00000044", "bsod", "bsod", "bad",
                    "MULTIPLE_IRP_COMPLETE_REQUESTS — Xung đột hai driver cùng đóng một gói lệnh I/O",
                    "Hai driver bộ lọc (thường là phần mềm diệt virus, sao lưu ổ đĩa, hoặc VPN/tường lửa mạng) xung đột khi xử lý chung một yêu cầu I/O.",
                    "Gỡ bớt phần mềm diệt virus/tường lửa bên thứ 3 hoặc công cụ tạo ổ đĩa ảo vừa cài."),

                Meta("0x0000008E", "bsod", "bsod", "bad",
                    "KERNEL_MODE_EXCEPTION_NOT_HANDLED — Lỗi ngoại lệ chế độ nhân (RAM / Driver)",
                    "Tương tự mã 0x0000001E — lỗi truy cập bộ nhớ ở mức nhân do phần cứng RAM lỗi hoặc driver không tương thích.",
                    "Test RAM và cập nhật driver VGA/Chipset."),

                Meta("0x000000E6", "bsod", "hardware", "bad",
                    "DRIVER_VERIFIER_DMA_VIOLATION — Thiết bị PCIe truy cập bộ nhớ DMA trái phép",
                    "IOMMU / Kernel DMA Protection chặn một thiết bị PCIe/Thunderbolt (card Wi-Fi, card capture, eGPU, SSD) ghi bộ nhớ sai vùng cho phép.",
                    "Cập nhật driver chính hãng cho thiết bị PCIe/M.2/Thunderbolt và cập nhật BIOS."),

                Meta("0x000000C4", "bsod", "bsod", "warn",
                    "DRIVER_VERIFIER_DETECTED_VIOLATION — Công cụ Driver Verifier bắt được lỗi driver",
                    "Windows đang bật chế độ kiểm thử khắt khe Driver Verifier (verifier.exe) và chủ động dừng máy khi phát hiện một driver vi phạm quy chuẩn.",
                    "Mở CMD quyền Admin gõ 'verifier /reset' rồi khởi động lại máy để tắt Driver Verifier, đồng thời cập nhật driver bị phát hiện."),

                Meta("0x00000074", "bsod", "disk", "bad",
                    "BAD_SYSTEM_CONFIG_INFO — Lỗi cấu hình khởi động BCD hoặc hỏng Registry SYSTEM",
                    "Hai nguyên nhân phổ biến nhất: (1) Người dùng tích nhầm giới hạn 'Number of processors' hoặc 'Maximum memory' trong msconfig; (2) Tệp cấu hình Registry C:\\Windows\\System32\\config\\SYSTEM bị hỏng sau khi sập nguồn.",
                    "Vào WinRE → Command Prompt chạy 'bcdedit /deletevalue {default} truncatememory' và 'bcdedit /deletevalue {default} numproc'; nếu vẫn lỗi thì chạy SFC/khôi phục System Restore."),

                Meta("0x00000051", "bsod", "disk", "bad",
                    "REGISTRY_ERROR — Hỏng cơ sở dữ liệu Registry cốt lõi của Windows",
                    "Nhân Windows gặp lỗi I/O hoặc sai lệch cấu trúc khi đọc/ghi tệp Registry Hive trên ổ C: (thường do tắt nóng mất điện đột ngột hoặc ổ SSD/HDD bị Bad Sector).",
                    "Kiểm tra S.M.A.R.T ổ cứng trước tiên, chạy chkdsk C: /f trong WinRE và dùng System Restore khôi phục mốc trước đó."),

                Meta("0x0000010D", "bsod", "bsod", "bad",
                    "WDF_VIOLATION — Lỗi khung trình điều khiển thiết bị (Windows Driver Framework)",
                    "Rất phổ biến trên Laptop đời mới: một driver chuẩn WDF (Touchpad I2C, cảm biến vân tay, Audio, Bluetooth, USB-C hoặc phần mềm phím tắt OEM của ASUS/Lenovo/HP/Dell) truyền tham số bất hợp pháp.",
                    "Cập nhật driver Intel Serial IO / AMD GPIO, Touchpad, Fingerprint, Audio và công cụ hãng máy; gỡ thiết bị USB ngoại vi đang cắm thử."),

                Meta("0x00000138", "bsod", "hardware", "bad",
                    "GPIO_CONTROLLER_DRIVER_ERROR — Lỗi trình điều khiển chân tín hiệu I/O (Serial IO / GPIO)",
                    "Driver điều khiển giao tiếp cấp thấp trên mainboard laptop (quản lý Touchpad, nút nguồn, cảm biến gập màn hình) bị treo.",
                    "Cài lại driver Intel Serial IO / AMD GPIO từ trang chủ hãng Laptop và cập nhật BIOS."),

                Meta("0xC0000428", "bsod", "bsod", "bad",
                    "STATUS_INVALID_IMAGE_HASH — Tệp Driver hoặc Bootloader không có chữ ký số hợp lệ",
                    "Windows từ chối nạp một driver (.sys) hoặc tệp khởi động vì chữ ký số hết hạn/bị sửa đổi trong khi BIOS đang bật Secure Boot.",
                    "Gỡ driver cũ/mod vừa cài, hoặc tạm tắt Secure Boot / Driver Signature Enforcement trong môi trường cứu hộ nếu cần vào Win gỡ driver."),

                Meta("0xC000000F", "bsod", "disk", "bad",
                    "STATUS_NO_SUCH_FILE (Boot Error) — Mất phân vùng khởi động EFI hoặc cáp ổ cứng lỏng",
                    "Trình nạp khởi động không tìm thấy tệp winload.efi / BCD do ổ cứng khởi động bị lỏng, đổi thứ tự boot hoặc hỏng phân vùng EFI 100MB.",
                    "Kiểm tra BIOS có nhận đúng SSD chứa Windows không; dùng USB WinPE nạp lại boot bằng lệnh 'bcdboot C:\\Windows'."),

                Meta("0x000000B8", "bsod", "bsod", "bad",
                    "ATTEMPTED_SWITCH_FROM_DPC — Driver thực hiện thao tác chờ không hợp lệ trong ngắt DPC",
                    "Một driver mạng, âm thanh hoặc USB cố chuyển ngữ cảnh luồng khi đang xử lý ngắt phần cứng tốc độ cao.",
                    "Cập nhật driver Card mạng Wi-Fi/LAN, Audio và các phần mềm lọc gói tin mạng (VPN / Antivirus)."),

                Meta("0x000000D5", "bsod", "bsod", "bad",
                    "DRIVER_PAGE_FAULT_IN_FREED_SPECIAL_POOL — Driver truy cập vùng bộ nhớ đã bị thu hồi",
                    "Lỗi con trỏ treo (Use-after-free) trong một driver thiết bị hoặc phần mềm bảo mật cài trên máy.",
                    "Xem tên tệp .sys gây lỗi để cập nhật hoặc gỡ bỏ driver đó."),

                Meta("0x000000CC", "bsod", "hardware", "bad",
                    "PAGE_FAULT_IN_FREED_SPECIAL_POOL — Truy cập trang bộ nhớ đã giải phóng",
                    "Nhân hệ điều hành tham chiếu tới vùng nhớ không còn hiệu lực do lỗi driver hoặc lỗi bit trên thanh RAM.",
                    "Cập nhật các driver hệ thống và chạy Test RAM kiểm tra lỗi phần cứng."),

                Meta("0x000000CD", "bsod", "bsod", "bad",
                    "PAGE_FAULT_BEYOND_END_OF_ALLOCATION — Driver đọc/ghi vượt quá giới hạn bộ nhớ được cấp",
                    "Một driver thiết bị đọc tràn sang trang bộ nhớ kế cận ngoài phạm vi đã xin cấp phát.",
                    "Cập nhật driver VGA, âm thanh, mạng hoặc gỡ driver thiết bị ngoại vi không chuẩn."),

                Meta("0x000000D4", "bsod", "bsod", "bad",
                    "SYSTEM_SCAN_AT_RAISED_IRQL_CAUGHT_IMPROPER_DRIVER_UNLOAD — Driver gỡ nạp sai quy trình",
                    "Một driver bị dỡ khỏi bộ nhớ khi vẫn còn hàm xử lý ngắt chưa hủy xong (hay gặp khi máy chuyển Sleep hoặc rút nóng thiết bị).",
                    "Cập nhật driver USB, Bluetooth, Wi-Fi và tắt thử Fast Startup."),

                Meta("0x0000004A", "bsod", "bsod", "bad",
                    "IRQL_GT_ZERO_AT_SYSTEM_SERVICE — Lỗi mức ưu tiên ngắt khi quay về chế độ người dùng",
                    "Một hàm nhân hệ thống thoát về User-mode nhưng quên hạ cờ ưu tiên ngắt IRQL (thường do phần mềm diệt virus, chống cheat game hoặc driver ảo hóa).",
                    "Gỡ thử phần mềm Antivirus bên thứ 3, cập nhật phần mềm Anti-Cheat hoặc phần mềm máy ảo (VMware/VirtualBox)."),

                Meta("0x000000E1", "bsod", "bsod", "bad",
                    "WORKER_THREAD_RETURNED_AT_BAD_IRQL — Luồng công tác hệ thống trả về sai trạng thái ngắt",
                    "Lỗi trong một driver mạng, USB hoặc lưu trữ không giải phóng khóa Spinlock trước khi kết thúc tác vụ nền.",
                    "Cập nhật driver Chipset, mạng Wi-Fi/LAN và lưu trữ."),

                Meta("0x0000017E", "bsod", "hardware", "bad",
                    "MICROCODE_REVISION_MISMATCH — Xung đột phiên bản vi mã (Microcode) giữa các nhân CPU",
                    "Các nhân xử lý của CPU nạp phiên bản vi mã không đồng nhất hoặc CPU gặp lỗi khởi tạo tập lệnh.",
                    "Cập nhật BIOS mới nhất cho bo mạch chủ và đặt lại cấu hình BIOS mặc định."),

                Meta("0x00000197", "bsod", "gpu", "bad",
                    "WIN32K_CRITICAL_FAILURE — Lỗi nghiêm trọng hệ thống con giao diện đồ họa Win32k",
                    "Nhân quản lý cửa sổ và hiển thị Win32k gặp trạng thái bất khả phục hồi do xung đột driver màn hình hoặc hỏng tệp hệ thống.",
                    "Chạy SFC / DISM kiểm tra tệp Windows và cài sạch lại driver Card đồ họa."),

                Meta("0x000001AA", "bsod", "hardware", "bad",
                    "EXCEPTION_ON_INVALID_STACK — Con trỏ ngăn xếp Kernel bị lệch sang vùng nhớ lỗi",
                    "Con trỏ RSP của nhân CPU trỏ ra ngoài phạm vi ngăn xếp hợp lệ — thường do lỗi phần cứng CPU/RAM hoặc tràn ngăn xếp mức nhân.",
                    "Reset BIOS (tắt OC/Undervolt/XMP), chạy Test RAM và CPU Stress Test."),

                Meta("0x000000E2", "bsod", "bsod", "warn",
                    "MANUALLY_INITIATED_CRASH — Màn hình xanh được kích hoạt chủ động từ bàn phím",
                    "Người dùng hoặc kỹ thuật viên bấm tổ hợp phím tạo Crash Dump thủ công (Ctrl + ScrollLock ×2) để thu thập file dump.",
                    "Không phải lỗi phần cứng tự phát; kiểm tra khóa Registry CrashOnCtrlScroll nếu muốn tắt tính năng này.")
            };
        }

        private static List<ErrorMeta> BuildEventCatalog()
        {
            return new List<ErrorMeta>
            {
                // ================= NGUỒN ĐIỆN & KHỞI ĐỘNG =================
                Meta("Event 41", "event", "power", "bad",
                    "Kernel-Power 41 — Hệ thống sập nguồn hoặc khởi động lại bất thường",
                    "Sự kiện quan trọng nhất để chẩn đoán sập máy. LapTool tự tách rõ 4 trường hợp từ XML: (1) BugcheckCode ≠ 0: máy tự reset do Màn hình xanh BSOD; (2) PowerButtonTimestamp ≠ 0: người dùng ấn giữ nút nguồn 4–10s để tắt cưỡng bức (thường do máy treo đơ); (3) SleepInProgress = true: máy chết nguồn/treo khi đang ngủ Modern Standby/Sleep; (4) BugcheckCode = 0 & PowerButton = 0: MẤT NGUỒN CỨNG ĐỘT NGỘT (sập áp pin, lỏng/yếu sạc, lỗi mạch nguồn VRM trên main, hoặc ngắt nóng quá nhiệt).",
                    "Đối chiếu trường hợp cụ thể được giải mã: nếu mất nguồn cứng (Bugcheck=0) khi đang tải nặng → đo nhiệt độ Stress Test, kiểm tra độ chai/sập áp Pin và công suất cục sạc/PSU."),

                Meta("Event 6008", "event", "power", "bad",
                    "EventLog 6008 — Ghi nhận mốc giờ lần tắt máy bất thường trước đó",
                    "Dịch vụ nhật ký Windows xác nhận phiên làm việc trước bị ngắt ngang mà không qua trình tự Shut Down chuẩn.",
                    "Đối chiếu mốc thời gian nêu trong nội dung Event 6008 với các lỗi WHEA, Nhiệt độ, Ổ cứng hoặc VGA xuất hiện ngay trước thời điểm đó."),

                Meta("Event 109", "event", "power", "warn",
                    "Kernel-Power 109 — Trình quản lý nguồn nhân kích hoạt lệnh tắt/khởi động lại",
                    "Ghi lại tác nhân phần cứng/hệ thống ra lệnh tắt máy (nút nguồn vật lý, gập nắp máy, pin chạm mức cạn kiệt 0% Critical Battery hoặc BIOS yêu cầu tắt).",
                    "Nếu máy tự tắt mà người dùng không bấm nút: kiểm tra nút nguồn bàn phím có bị chạm chập/ẩm không, hoặc pin báo ảo sụt về 0%."),

                Meta("Event 137", "event", "power", "bad",
                    "Kernel-Power 137 — BIOS/Firmware làm mất dữ liệu bộ nhớ khi chuyển chế độ Sleep",
                    "Khi thức dậy từ Sleep/Hibernate, bộ nhớ vật lý không khớp trạng thái trước khi ngủ do lỗi BIOS ACPI hoặc thanh RAM không giữ được dữ liệu ở điện áp chờ thấp.",
                    "Cập nhật BIOS mới nhất, tắt Fast Startup và chạy Test RAM."),

                // ================= MÀN HÌNH XANH & CRASH DUMP =================
                Meta("Event 1001", "event", "bsod", "bad",
                    "BugCheck / WER 1001 — Ghi nhận mã lỗi Màn hình xanh (BSOD) hoặc LiveKernelEvent",
                    "Lưu lại mã Stop Code (ví dụ 0x00000116, 0x00000124, 0x0000001A) kèm 4 tham số P1..P4 và đường dẫn tệp C:\\Windows\\Minidump\\*.dmp, hoặc sự kiện treo phần cứng LiveKernelEvent (141/117/144).",
                    "Xem mã Hex 0x... được trích xuất ngay trên dòng sự kiện để xác định chính xác nhóm linh kiện hoặc driver gây lỗi."),

                Meta("Event 161", "event", "disk", "bad",
                    "volmgr 161 — Không thể tạo tệp Minidump khi sập máy (Dấu hiệu rớt SSD hệ thống)",
                    "Khi Windows bị crash/BSOD, hệ điều hành cố ghi file chẩn đoán xuống ổ C: nhưng thất bại hoàn toàn. Đây là bằng chứng kinh điển cho thấy Ổ CỨNG HỆ THỐNG (SSD M.2/SATA) BỊ NGẮT KẾT NỐI ĐỘT NGỘT nên vừa gây sập Win vừa không có ổ để lưu Minidump.",
                    "Tháo vệ sinh và cắm chặt lại SSD M.2/cáp SATA, kiểm tra nhiệt độ SSD (quá 75°C controller tự ngắt), cập nhật firmware SSD hoặc thay thử SSD khác."),

                Meta("Event 46", "event", "disk", "warn",
                    "volmgr 46 — Khởi tạo vùng ghi Crash Dump thất bại khi khởi động",
                    "Windows không thể chuẩn bị vùng lưu Minidump lúc boot — thường do người dùng tắt hoàn toàn Pagefile trên ổ C: hoặc ổ C: sắp hết sạch dung lượng trống.",
                    "Bật lại bộ nhớ ảo Pagefile (System Managed) trên ổ C: và chừa trống tối thiểu 15–20 GB trên ổ hệ thống."),

                Meta("LKE 141", "event", "gpu", "bad",
                    "LiveKernelEvent 141 / 117 — Treo phần cứng nhân GPU (TDR Hardware Timeout)",
                    "Windows Error Reporting ghi nhận nhân xử lý đồ họa GPU bị treo cứng (đen màn hình, văng game/ứng dụng 3D) phải reset nóng phần cứng VGA.",
                    "Gỡ sạch driver VGA bằng DDU cài bản WHQL ổn định, kiểm tra nhiệt độ GPU/HotSpot và chạy GPU Stress Test kiểm tra độ bền chip VGA."),

                Meta("LKE 144", "event", "net", "warn",
                    "LiveKernelEvent 144 — Lỗi phần cứng cổng/thiết bị USB 3.0",
                    "Bộ điều khiển USB 3.x phát hiện thiết bị ngoại vi hoặc hub Type-C bị treo giao thức phần cứng.",
                    "Kiểm tra thiết bị USB/Hub Type-C đang cắm và cập nhật driver Chipset/USB."),

                // ================= NHIỆT ĐỘ & XUNG NHỊP =================
                Meta("Event 86", "event", "thermal", "bad",
                    "Kernel-Thermal 86 — Tự tắt nguồn khẩn cấp do QUÁ NHIỆT (Critical Thermal Trip)",
                    "Nhiệt độ CPU / Vùng nhiệt mainboard vượt ngưỡng bảo vệ tối đa (thường 100–105°C), buộc mạch bảo vệ cắt nguồn ngay lập tức để cứu chip khỏi cháy hỏng.",
                    "Vệ sinh bụi lấp kín lá tản nhiệt, tra lại keo tản nhiệt xịn (hoặc PTM7950), kiểm tra quạt tản nhiệt có quay đủ tốc độ và ống đồng có dẫn nhiệt đều không."),

                Meta("Event 87", "event", "thermal", "bad",
                    "Kernel-Thermal 87 — Ngủ đông / Tắt khẩn cấp do chạm ngưỡng nhiệt ACPI",
                    "Cảm biến nhiệt ACPI báo quá nóng khiến Windows buộc đưa máy vào ngủ đông hoặc tắt máy khẩn cấp.",
                    "Kiểm tra ngay hệ thống quạt tản nhiệt, keo tản nhiệt và luồng gió thoáng dưới đáy laptop/vỏ case."),

                Meta("Event 88", "event", "thermal", "warn",
                    "Kernel-Thermal 88 — Hệ thống bóp hiệu năng do chạm ngưỡng nhiệt giới hạn",
                    "Vùng nhiệt ACPI vượt ngưỡng cảnh báo khiến hệ điều hành chủ động hạ công suất xử lý để kìm nhiệt độ.",
                    "Theo dõi nhiệt độ CPU/GPU khi tải nặng và bảo dưỡng vệ sinh tản nhiệt."),

                Meta("Event 37", "event", "thermal", "warn",
                    "Kernel-Processor-Power 37 — CPU bị khóa xung thấp bởi BIOS/EC (BD PROCHOT)",
                    "Firmware BIOS/EC ép hạ xung nhịp CPU (nhiều trường hợp tụt cứng xuống 0.40 GHz / 0.79 GHz). Nguyên nhân: cắm sạc không đúng công suất / đứt chân kim nhận diện sạc (Dell/HP), pin lỗi kích hoạt cờ BD PROCHOT, hoặc mạch VRM quá nóng.",
                    "Kiểm tra công suất cục sạc thực nhận trong tab Tổng quan, thử sạc zin đủ Watt, kiểm tra nhiệt độ và pin laptop."),

                Meta("Event 13", "event", "power", "warn",
                    "ACPI 13 / 15 — Chip điều khiển nguồn Embedded Controller (EC) không phản hồi kịp",
                    "Nhân ACPI chờ chip I/O EC trên mainboard laptop trả lời trạng thái pin/nhiệt/quạt nhưng bị quá hạn (timeout). Có thể gây khựng chuột, quạt rú bất thường hoặc báo sai % pin.",
                    "Cập nhật BIOS + EC Firmware mới nhất của hãng laptop; tránh chạy chồng chéo nhiều phần mềm điều khiển quạt/đọc cảm biến cùng lúc."),

                // ================= PHẦN CỨNG WHEA & CHẨN ĐOÁN RAM / TPM =================
                Meta("Event 18", "event", "hardware", "bad",
                    "WHEA-Logger 18 — Lỗi phần cứng nghiêm trọng mức nhân (Fatal Hardware Error)",
                    "Báo cáo lỗi phần cứng không thể phục hồi từ Machine Check Architecture (MCA) của CPU. Nếu lặp lại trên cùng một APIC ID → lỗi nhân vật lý của CPU hoặc thiếu áp VCore (rất phổ biến gây tự sập đen màn rồi tự khởi động lại trên Ryzen & Intel).",
                    "Reset BIOS về mặc định (tắt Curve Optimizer / Undervolt / OC), cập nhật BIOS mới nhất, kiểm tra nguồn PSU/VRM và chạy CPU Stress Test."),

                Meta("Event 19", "event", "hardware", "warn",
                    "WHEA-Logger 19 — Lỗi phần cứng CPU/RAM/Bus (Đã tự sửa ECC/MCA nhưng nguy hiểm)",
                    "Phần cứng CPU, bộ nhớ Cache, Infinity Fabric/Ring Bus hoặc RAM phát sinh lỗi tín hiệu và vừa tự sửa kịp. Nếu xuất hiện dày đặc → máy sớm muộn sẽ văng app hoặc sập BSOD 0x124.",
                    "Hạ xung nhịp RAM (tắt thử XMP/EXPO), tắt Undervolt CPU, kiểm tra nhiệt độ CPU và chạy Test RAM."),

                Meta("Event 17", "event", "hardware", "warn",
                    "WHEA-Logger 17 — Lỗi truyền tín hiệu trên khe PCI Express (AER)",
                    "Thiết bị gắn trên bus PCIe (Card VGA rời, SSD M.2 NVMe hoặc Card Wi-Fi M.2) bị nhiễu đường truyền dữ liệu phải phát lại gói tin. LapTool tự giải mã mã Vendor/Device ID để chỉ rõ thiết bị PCIe nào đang lỗi.",
                    "Tháo vệ sinh chân đồng của Card Wi-Fi / SSD NVMe / Card VGA (hoặc cáp Riser VGA nếu dùng PC), cập nhật BIOS & driver Chipset, hoặc tắt 'PCI Express Link State Power Management'."),

                Meta("Event 20", "event", "hardware", "bad",
                    "WHEA-Logger 20 — Lỗi phần cứng nhân xử lý AMD Northbridge / Interconnect",
                    "Lỗi giao tiếp nội bộ giữa nhân CPU và bộ điều khiển bộ nhớ/PCIe tích hợp bên trong chip xử lý.",
                    "Reset BIOS mặc định (tắt XMP/PBO/Undervolt), cập nhật BIOS và kiểm tra phần cứng CPU/RAM."),

                Meta("Event 47", "event", "hardware", "bad",
                    "WHEA-Logger 46 / 47 — Phát hiện lỗi phần cứng trực tiếp trên bộ nhớ RAM",
                    "Kiến trúc phần cứng WHEA xác nhận lỗi đọc/ghi ô nhớ vật lý từ bộ điều khiển bộ nhớ (Memory Controller).",
                    "Vệ sinh chân tiếp xúc thanh RAM, thử từng thanh RAM bằng bài Test RAM và thay thế thanh RAM báo lỗi."),

                Meta("Event 1201", "event", "hardware", "bad",
                    "MemoryDiagnostics 1101 / 1201 — Windows xác nhận thanh RAM BỊ HỎNG VẬT LÝ",
                    "Công cụ kiểm tra bộ nhớ cấp thấp trước khi vào Win (Windows Memory Diagnostic) đã quét và khẳng định thanh RAM trên máy có ô nhớ chết phần cứng.",
                    "Tháo test từng thanh RAM để tách thanh hỏng và thay thế thanh RAM mới (không thể sửa bằng phần mềm)."),

                Meta("Event 15", "event", "hardware", "warn",
                    "TPM / TPM-WMI 15 / 17 / 1796 — Lỗi chip bảo mật TPM 2.0 hoặc chứng chỉ Secure Boot",
                    "Chip TPM rời hoặc fTPM trong BIOS gặp lỗi giao tiếp (có thể gây giật lag vài giây, mất mã PIN Windows Hello hoặc hỏi khóa BitLocker).",
                    "Cập nhật BIOS mới nhất để vá lỗi fTPM và cập nhật Windows Update đầy đủ."),

                // ================= CARD ĐỒ HỌA (VGA) =================
                Meta("Event 4101", "event", "gpu", "warn",
                    "Display 4101 — Driver Card đồ họa bị treo và vừa tự khôi phục (TDR Reset)",
                    "Driver màn hình (nvlddmkm / amdwddmg / igfx) ngừng phản hồi nên Windows tự động khởi động lại driver — biểu hiện thực tế là màn hình đơ hoặc chớp đen 1–3 giây rồi sáng lại, game/trình duyệt bị văng trắng xóa.",
                    "Gỡ sạch driver cũ bằng DDU và cài bản WHQL ổn định; kiểm tra nhiệt độ GPU/VRAM và nguồn cấp PCIe. Nếu bị liên tục kể cả ngoài màn hình Desktop → nghi lỗi phần cứng chip VGA/VRAM."),

                Meta("Event 14", "event", "gpu", "bad",
                    "nvlddmkm 0 / 13 / 14 / 153 — Lỗi ngoại lệ phần cứng / Driver GPU NVIDIA",
                    "Kernel driver của card đồ họa NVIDIA báo lỗi thực thi lệnh GPU (Graphics Exception / Xid / Bus Error) do xung nhịp GPU không ổn định, quá nhiệt HotSpot/VRAM, dây nguồn 12VHPWR/8-pin sụt áp hoặc lỗi chip GPU.",
                    "Dùng DDU cài lại driver NVIDIA Studio/Game Ready WHQL, kiểm tra giắc nguồn cấp cho card rời, đo nhiệt độ GPU HotSpot khi chạy FurMark."),

                // ================= Ổ CỨNG & HỆ THỐNG TỆP =================
                Meta("Event 7", "event", "disk", "bad",
                    "Disk 7 — Phát hiện Bad Block / Bad Sector vật lý trên ổ cứng!",
                    "Ổ cứng SSD/HDD có khối nhớ vật lý bị chết không thể đọc/ghi dữ liệu (thường ghi rõ tên ổ \\Device\\Harddisk0\\DR0...).",
                    "SAO LƯU DỮ LIỆU QUAN TRỌNG NGAY LẬP TỨC, mở tab Thông số → Lưu trữ xem chỉ số S.M.A.R.T (Media Errors / Reallocated Sectors) và thay ổ cứng mới."),

                Meta("Event 11", "event", "disk", "bad",
                    "Disk 11 — Lỗi mạch điều khiển (Controller) trên cổng kết nối ổ cứng",
                    "Driver lưu trữ phát hiện lỗi phần cứng trên đường truyền giao tiếp với ổ đĩa — rất hay do cáp dữ liệu SATA kém/lỏng, khe cắm M.2 bụi bẩn hoặc controller của SSD bị lỗi.",
                    "Thay mới cáp SATA (với PC) hoặc tháo vệ sinh cắm chặt lại SSD M.2; nếu vẫn tiếp diễn trên cổng khác → ổ cứng hỏng controller."),

                Meta("Event 51", "event", "disk", "warn",
                    "Disk 51 — Lỗi đọc/ghi trang dữ liệu (Paging I/O Error) trên ổ đĩa",
                    "Phát sinh lỗi khi Windows hoán đổi dữ liệu với ổ đĩa (dấu hiệu sớm của ổ cứng xuống cấp, USB/ổ cứng di động rút nóng hoặc lỏng kết nối).",
                    "Kiểm tra S.M.A.R.T của đúng ổ đĩa được nêu trong sự kiện (Lưu ý: nếu là Harddisk1/2 có thể là USB vừa rút nóng)."),

                Meta("Event 52", "event", "disk", "bad",
                    "Disk 52 — Cảnh báo khẩn cấp S.M.A.R.T: Ổ cứng sắp hỏng hoàn toàn!",
                    "Firmware của chính ổ cứng gửi cờ cảnh báo S.M.A.R.T Critical Warning báo hiệu tuổi thọ NAND/cơ học đã cạn kiệt.",
                    "Sao lưu toàn bộ dữ liệu ngay lập tức khi ổ còn nhận và thay ổ cứng mới."),

                Meta("Event 153", "event", "disk", "warn",
                    "Disk 153 — Lệnh đọc/ghi ổ cứng bị treo quá hạn phải thử lại (I/O Retry)",
                    "Ổ cứng phản hồi lệnh đọc/ghi quá chậm khiến Windows phải gửi lại lệnh I/O — gây hiện tượng Disk 100%, đơ khựng máy vài giây. Thường do SSD không DRAM bị đầy/quá nóng, NAND xuống cấp hoặc lỗi firmware SSD.",
                    "Kiểm tra nhiệt độ SSD & S.M.A.R.T, đảm bảo ổ còn trống >15% dung lượng và đo tốc độ Đọc/Ghi thực tế trong tab Thông số."),

                Meta("Event 157", "event", "disk", "bad",
                    "Disk 157 — Ổ cứng bị ngắt kết nối đột ngột (Surprise Removal)",
                    "Một ổ đĩa đang hoạt động bỗng biến mất khỏi bus hệ thống mà không qua bước ngắt an toàn. Nếu là ổ gắn trong (M.2 / SATA) → lỏng ốc/khe M.2, đứt ngầm cáp nguồn SATA hoặc SSD tự sập nguồn do quá nhiệt/lỗi mạch.",
                    "Nếu không phải rút USB ngoài: tháo kiểm tra vệ sinh khe cắm SSD M.2 / cáp nguồn SATA và theo dõi nhiệt độ SSD."),

                Meta("Event 129", "event", "disk", "bad",
                    "stornvme / storahci / iaStor 129 — Ổ cứng bị treo cứng buộc Reset cổng lưu trữ",
                    "SSD NVMe hoặc SATA ngừng phản hồi hoàn toàn trong nhiều giây khiến máy đơ cứng chuột/ứng dụng (Not Responding), buộc Windows phải phát lệnh Reset bus lưu trữ.",
                    "Tắt thử chế độ tiết kiệm điện PCIe (Link State Power Management), cập nhật firmware SSD + driver Chipset/IRST, kiểm tra nhiệt độ SSD hoặc thay ổ nếu lỗi controller."),

                Meta("Event 50", "event", "disk", "bad",
                    "NTFS 50 / 140 — Ghi dữ liệu xuống ổ đĩa thất bại ({Delayed Write Failed})",
                    "Windows không thể đẩy dữ liệu từ bộ đệm RAM xuống ổ cứng vì ổ đĩa vừa rớt kết nối hoặc gặp vùng nhớ lỗi — nguy cơ mất dữ liệu đang làm việc.",
                    "Kiểm tra kết nối vật lý ổ cứng, xem S.M.A.R.T và chạy chkdsk kiểm tra phân vùng."),

                Meta("Event 55", "event", "disk", "bad",
                    "NTFS 55 / 98 — Cấu trúc hệ thống tệp NTFS trên phân vùng bị lỗi (Dirty Volume)",
                    "Bảng quản lý tệp của phân vùng bị sai lệch (thường xuất hiện sau khi máy sập nguồn ngang hoặc ổ cứng có Bad Sector).",
                    "Mở CMD quyền Admin chạy 'chkdsk C: /f' (hoặc ký tự ổ tương ứng) để sửa cấu trúc tệp và kiểm tra sức khỏe S.M.A.R.T."),

                // ================= MẠNG, BỘ NHỚ ẢO & ỨNG DỤNG =================
                Meta("Event 2004", "event", "hardware", "warn",
                    "Resource-Exhaustion 2004 — Hết sạch bộ nhớ RAM & Pagefile (Tràn bộ nhớ ảo)",
                    "Tổng dung lượng bộ nhớ cam kết (Commit Charge) chạm trần 100% khiến Windows buộc đóng ứng dụng, đen màn hình nháy lại hoặc treo trình duyệt/game (rất hay gặp ở máy 8GB RAM mở nhiều tab/game nặng hoặc lỡ tắt Pagefile).",
                    "Bật lại bộ nhớ ảo Pagefile ở chế độ 'System managed size' trên ổ SSD, đóng ứng dụng ngốn RAM được liệt kê trong sự kiện, hoặc nâng cấp lên 16GB/32GB RAM."),

                Meta("Event 5002", "event", "net", "warn",
                    "Netwtw / rtwlane 5002 / 5005 / 5007 / 5010 — Card Wi-Fi bị treo phần cứng & tự reset",
                    "Card Wi-Fi M.2 (Intel AX200/AX201/AX211/9560 hoặc Realtek/MediaTek) gặp lỗi vi điều khiển hoặc tiếp xúc chân M.2 kém khiến biểu tượng Wi-Fi biến mất hoặc rớt mạng đột ngột.",
                    "Cài driver Wi-Fi mới nhất từ hãng, tháo vệ sinh chân đồng card Wi-Fi bằng gôm tẩy (rất hiệu quả trên laptop Gaming do khe Wi-Fi nằm dưới SSD nóng), hoặc tắt 'Allow the computer to turn off this device' trong Device Manager."),

                Meta("Event 10400", "event", "net", "warn",
                    "NDIS 10400 — Card mạng LAN / Wi-Fi bị treo phải khởi tạo lại giao diện mạng",
                    "Ngăn xếp mạng Windows phát hiện card mạng ngừng truyền nhận gói tin nên tự động reset phần cứng card mạng.",
                    "Cập nhật driver LAN/Wi-Fi, kiểm tra đầu bấm dây mạng RJ45 hoặc vệ sinh chân card Wi-Fi."),

                Meta("Event 1000", "event", "net", "warn",
                    "Application Error 1000 — Ứng dụng bị văng đột ngột (App Crash)",
                    "Phần mềm bị đóng cưỡng bức. LapTool tự giải mã mã Exception: 0xC0000005 (Access Violation — lỗi bộ nhớ/driver VGA/RAM); 0xC0000409 (Stack Buffer Overrun); 0xC0000006 (In-Page Error — lỗi đọc ổ cứng); 0xE0434352 (Ngoại lệ .NET). Lưu ý: nếu ứng dụng crash là dwm.exe → gây đen màn hình do lỗi driver VGA!",
                    "Cài đầy đủ bộ Visual C++ Redistributable All-in-One & DirectX, cập nhật driver VGA; nếu nhiều phần mềm khác nhau cùng tự văng lỗi 0xC0000005 → chạy Test RAM ngay."),

                Meta("Event 1002", "event", "net", "warn",
                    "Application Hang 1002 — Ứng dụng bị đơ treo cứng (Not Responding)",
                    "Cửa sổ phần mềm ngừng xử lý thông điệp giao diện quá lâu — thường do chờ đọc/ghi ổ cứng bị nghẽn (Disk 100%), thiếu RAM hoặc xung đột plugin.",
                    "Kiểm tra tốc độ & sức khỏe ổ cứng SSD, dung lượng RAM trống và cập nhật phần mềm."),

                Meta("Event 7034", "event", "net", "warn",
                    "Service Control Manager 7031 / 7034 — Dịch vụ nền của Windows bị sập bất ngờ",
                    "Một Windows Service đang chạy nền bị tắt đột ngột ngoài ý muốn do hỏng tệp hệ thống, thiếu quyền hoặc xung đột phần mềm.",
                    "Chạy lệnh 'sfc /scannow' và 'DISM /Online /Cleanup-Image /RestoreHealth' để kiểm tra toàn vẹn tệp Windows.")
            };
        }

        public Dictionary<string, object> GetCatalog()
        {
            var items = new List<Dictionary<string, object>>();
            foreach (var e in EventCatalog)
            {
                items.Add(new Dictionary<string, object>
                {
                    { "code", e.Code }, { "kind", e.Kind }, { "cat", e.Category },
                    { "sev", e.Severity }, { "title", e.Title }, { "cause", e.Cause }, { "fix", e.Fix }
                });
            }
            foreach (var b in BsodList)
            {
                items.Add(new Dictionary<string, object>
                {
                    { "code", b.Code }, { "kind", b.Kind }, { "cat", b.Category },
                    { "sev", b.Severity }, { "title", b.Title }, { "cause", b.Cause }, { "fix", b.Fix }
                });
            }
            return new Dictionary<string, object>
            {
                { "ok", true },
                { "count", items.Count },
                { "bsodCount", BsodList.Count },
                { "eventCount", EventCatalog.Count },
                { "items", items }
            };
        }

        public Dictionary<string, object> ScanEvents(int days = 30)
        {
            if (days < 1) days = 7;
            if (days > 365) days = 365;
            long ms = (long)days * 86400L * 1000L;

            var events = new List<Dictionary<string, object>>();
            var counts = new Dictionary<string, int>
            {
                { "power", 0 }, { "bsod", 0 }, { "thermal", 0 },
                { "hardware", 0 }, { "gpu", 0 }, { "disk", 0 }, { "net", 0 }
            };
            int hardShutdowns = 0;
            int forceBtnOff = 0;
            int sleepCrashes = 0;
            bool hasVolmgr161 = false;
            bool hasRamHardwareHit = false;
            bool hasOom2004 = false;

            // 1. System Log XPath — bao phủ toàn bộ nhóm lỗi phần cứng, nguồn, nhiệt, WHEA, GPU, ổ đĩa, Wi-Fi
            string sysQuery =
                "*[System[TimeCreated[timediff(@SystemTime) <= " + ms + "] and (" +
                "(Provider[@Name='Microsoft-Windows-Kernel-Power'] and (EventID=41 or EventID=109 or EventID=137)) or " +
                "(Provider[@Name='EventLog'] and EventID=6008) or " +
                "(Provider[@Name='Microsoft-Windows-WER-SystemErrorReporting' or @Name='BugCheck'] and (EventID=1000 or EventID=1001)) or " +
                "(Provider[@Name='volmgr'] and (EventID=46 or EventID=161)) or " +
                "(Provider[@Name='Microsoft-Windows-Kernel-Thermal' or @Name='Microsoft-Windows-Kernel-Power'] and (EventID=86 or EventID=87 or EventID=88)) or " +
                "(Provider[@Name='Microsoft-Windows-Kernel-Processor-Power'] and EventID=37) or " +
                "(Provider[@Name='ACPI'] and (EventID=13 or EventID=15)) or " +
                "(Provider[@Name='Microsoft-Windows-WHEA-Logger'] and (EventID=1 or EventID=17 or EventID=18 or EventID=19 or EventID=20 or EventID=46 or EventID=47)) or " +
                "(Provider[@Name='Microsoft-Windows-MemoryDiagnostics-Results'] and (EventID=1101 or EventID=1201)) or " +
                "(Provider[@Name='Microsoft-Windows-TPM-WMI' or @Name='TPM'] and (EventID=15 or EventID=17 or EventID=1796)) or " +
                "(Provider[@Name='Display'] and EventID=4101) or " +
                "(Provider[@Name='nvlddmkm'] and (EventID=0 or EventID=13 or EventID=14 or EventID=153)) or " +
                "(Provider[@Name='amdkmdag' or @Name='amdwddmg' or @Name='atikmdag'] and (EventID=2 or EventID=4101)) or " +
                "(Provider[@Name='disk' or @Name='Disk'] and (EventID=7 or EventID=11 or EventID=51 or EventID=52 or EventID=153 or EventID=154 or EventID=157)) or " +
                "(Provider[@Name='stornvme' or @Name='storahci' or @Name='iaStorA' or @Name='iaStorAC' or @Name='iaStorVD' or @Name='nvme'] and (EventID=129 or EventID=153)) or " +
                "(Provider[@Name='Ntfs' or @Name='NTFS'] and (EventID=50 or EventID=55 or EventID=98 or EventID=137 or EventID=140)) or " +
                "(Provider[@Name='Microsoft-Windows-Resource-Exhaustion-Detector'] and EventID=2004) or " +
                "(Provider[@Name='NDIS'] and EventID=10400) or " +
                "(EventID=5002 or EventID=5005 or EventID=5007 or EventID=5010)" +
                ")]]";

            ReadLog("System", sysQuery, 240, events, ref hardShutdowns, ref forceBtnOff, ref sleepCrashes, ref hasVolmgr161, ref hasRamHardwareHit, ref hasOom2004);

            // 2. Application Log XPath — App Crash (1000), App Hang (1002) & WER LiveKernelEvent / BlueScreen (1001)
            string appQuery =
                "*[System[TimeCreated[timediff(@SystemTime) <= " + ms + "] and (" +
                "(Provider[@Name='Application Error'] and EventID=1000) or " +
                "(Provider[@Name='Application Hang'] and EventID=1002) or " +
                "(Provider[@Name='Windows Error Reporting'] and EventID=1001)" +
                ")]]";

            ReadLog("Application", appQuery, 45, events, ref hardShutdowns, ref forceBtnOff, ref sleepCrashes, ref hasVolmgr161, ref hasRamHardwareHit, ref hasOom2004);

            // 3. Sắp xếp mới nhất trước & gộp các đợt bão lỗi trùng nhau trong cùng 1 phút (VD 50 lỗi WHEA 17 / Disk 153 liên tiếp)
            events.Sort((a, b) => string.Compare((string)b["tsSort"], (string)a["tsSort"], StringComparison.Ordinal));
            var compact = new List<Dictionary<string, object>>();
            foreach (var ev in events)
            {
                if (compact.Count > 0)
                {
                    var prev = compact[compact.Count - 1];
                    string pMin = ((string)prev["tsSort"]).Substring(0, 12);
                    string cMin = ((string)ev["tsSort"]).Substring(0, 12);
                    if (pMin == cMin && (int)prev["id"] == (int)ev["id"] && (string)prev["title"] == (string)ev["title"])
                    {
                        int rep = prev.ContainsKey("repeat") ? (int)prev["repeat"] : 1;
                        prev["repeat"] = rep + 1;
                        continue;
                    }
                }
                ev["repeat"] = 1;
                compact.Add(ev);
                string catKey = (string)ev["cat"];
                if (counts.ContainsKey(catKey)) counts[catKey]++;
            }
            events = compact;

            // 4. Quét trực tiếp thư mục C:\Windows\Minidump & C:\Windows\MEMORY.DMP
            var minidumps = ScanMinidumpFiles(days);
            bool hasMemoryDmp = false;
            try
            {
                string memDmp = @"C:\Windows\MEMORY.DMP";
                if (File.Exists(memDmp))
                {
                    DateTime mTime = File.GetLastWriteTime(memDmp);
                    if ((DateTime.Now - mTime).TotalDays <= days)
                        hasMemoryDmp = true;
                }
            }
            catch { }

            // 5. Tổng hợp tương quan chẩn đoán chuyên sâu (Root-Cause Correlation)
            var diagNotes = new List<string>();
            string verdict = "good";
            string headline = "Không phát hiện lỗi sập nguồn, màn hình xanh hay lỗi phần cứng nào trong " + days + " ngày qua.";

            if (hasVolmgr161 && (hardShutdowns > 0 || counts["disk"] > 1 || counts["bsod"] > 0))
            {
                diagNotes.Add("Tương quan quan trọng (volmgr 161 + sập máy): Ổ cứng SSD hệ thống bị ngắt kết nối đột ngột khiến Windows sập ngang và không thể ghi tệp Minidump → Kiểm tra khe M.2 / cáp SATA, nhiệt độ và controller SSD.");
            }
            if (hasRamHardwareHit)
            {
                diagNotes.Add("Cảnh báo phần cứng RAM: Phát hiện bằng chứng lỗi ô nhớ vật lý trên thanh RAM → Cần chạy Test RAM hoặc tháo test từng thanh để thay thế.");
            }
            if (hardShutdowns > 0)
            {
                diagNotes.Add("Phát hiện " + hardShutdowns + " lần mất nguồn cứng đột ngột (Kernel-Power 41, Bugcheck=0) → Kiểm tra pin sập áp, công suất cục sạc/PSU, quá nhiệt ngắt nóng hoặc mạch nguồn VRM.");
            }
            if (sleepCrashes > 0)
            {
                diagNotes.Add("Phát hiện " + sleepCrashes + " lần sập máy khi đang ngủ chờ (Sleep / Modern Standby) → Nên cập nhật BIOS, driver VGA/Chipset và tắt Fast Startup.");
            }
            if (forceBtnOff > 0)
            {
                diagNotes.Add("Ghi nhận " + forceBtnOff + " lần ấn giữ nút nguồn tắt cưỡng bức (thường do máy bị treo đơ màn hình trước đó).");
            }
            if (counts["thermal"] > 0)
            {
                diagNotes.Add("Phát hiện " + counts["thermal"] + " sự kiện quá nhiệt / khóa xung CPU (BD PROCHOT) → Kiểm tra bụi tản nhiệt, keo tản nhiệt, quạt và cục sạc đúng công suất.");
            }
            if (counts["bsod"] > 0)
            {
                diagNotes.Add("Phát hiện " + counts["bsod"] + " sự kiện Màn hình xanh (BSOD)" + (minidumps.Count > 0 ? (" kèm " + minidumps.Count + " tệp Minidump lưu trên ổ C:") : "") + " → Xem mã Stop Code 0x... bên dưới để xác định đúng nguyên nhân.");
            }
            if (counts["hardware"] > 0 && !hasRamHardwareHit)
            {
                if (hasOom2004 && counts["hardware"] == 1)
                    diagNotes.Add("Phát hiện tràn bộ nhớ ảo (RAM + Pagefile chạm 100%) → Bật lại Pagefile tự động trên ổ SSD hoặc nâng cấp thêm RAM.");
                else
                    diagNotes.Add("Phát hiện " + counts["hardware"] + " cảnh báo phần cứng (WHEA CPU/RAM/PCIe hoặc tràn bộ nhớ) → Kiểm tra chi tiết nhân APIC / thiết bị PCIe bên dưới.");
            }
            if (counts["gpu"] > 0)
            {
                diagNotes.Add("Phát hiện " + counts["gpu"] + " sự kiện treo / reset Driver Card đồ họa (TDR) → Gỡ sạch driver VGA bằng DDU cài bản WHQL và chạy GPU Stress Test.");
            }
            if (counts["disk"] > 0 && !hasVolmgr161)
            {
                diagNotes.Add("Phát hiện " + counts["disk"] + " sự kiện lỗi Ổ cứng / Hệ thống tệp NTFS → Kiểm tra ngay S.M.A.R.T trong tab Thông số và sao lưu dữ liệu nếu có Bad Block.");
            }

            bool hasBadEvent = events.Any(e => (string)e["sev"] == "bad");
            if (hasBadEvent || hardShutdowns > 0 || counts["bsod"] > 0 || hasRamHardwareHit)
            {
                verdict = "bad";
                headline = "Phát hiện " + events.Count + " sự kiện lỗi quan trọng trong " + days + " ngày qua — Cần kiểm tra theo chẩn đoán chi tiết bên dưới.";
            }
            else if (events.Count > 0)
            {
                verdict = "warn";
                headline = "Ghi nhận " + events.Count + " cảnh báo hệ thống / driver / ứng dụng trong " + days + " ngày qua (chưa có lỗi sập nguồn cứng).";
            }

            return new Dictionary<string, object>
            {
                { "ok", true },
                { "days", days },
                { "total", events.Count },
                { "verdict", verdict },
                { "headline", headline },
                { "diagNotes", diagNotes },
                { "counts", counts },
                { "hardShutdowns", hardShutdowns },
                { "forceBtnOff", forceBtnOff },
                { "sleepCrashes", sleepCrashes },
                { "minidumps", minidumps },
                { "hasMemoryDmp", hasMemoryDmp },
                { "catalogCount", EventCatalog.Count + BsodList.Count },
                { "events", events }
            };
        }

        private static List<Dictionary<string, object>> ScanMinidumpFiles(int days)
        {
            var res = new List<Dictionary<string, object>>();
            try
            {
                string dir = @"C:\Windows\Minidump";
                if (!Directory.Exists(dir)) return res;
                var files = new DirectoryInfo(dir).GetFiles("*.dmp")
                    .Where(f => (DateTime.Now - f.LastWriteTime).TotalDays <= days)
                    .OrderByDescending(f => f.LastWriteTime)
                    .Take(10)
                    .ToList();
                foreach (var f in files)
                {
                    res.Add(new Dictionary<string, object>
                    {
                        { "name", f.Name },
                        { "time", f.LastWriteTime.ToString("dd/MM/yyyy HH:mm") },
                        { "kb", Math.Max(1, (int)(f.Length / 1024L)) }
                    });
                }
            }
            catch { }
            return res;
        }

        private void ReadLog(
            string logName,
            string xpath,
            int maxItems,
            List<Dictionary<string, object>> output,
            ref int hardShutdowns,
            ref int forceBtnOff,
            ref int sleepCrashes,
            ref bool hasVolmgr161,
            ref bool hasRamHardwareHit,
            ref bool hasOom2004)
        {
            try
            {
                var q = new EventLogQuery(logName, PathType.LogName, xpath) { ReverseDirection = true };
                using (var reader = new EventLogReader(q))
                {
                    int n = 0;
                    EventRecord rec;
                    while ((rec = reader.ReadEvent()) != null && n < maxItems)
                    {
                        using (rec)
                        {
                            var item = AnalyzeRecord(rec, logName, ref hardShutdowns, ref forceBtnOff, ref sleepCrashes, ref hasVolmgr161, ref hasRamHardwareHit, ref hasOom2004);
                            if (item != null)
                            {
                                output.Add(item);
                                n++;
                            }
                        }
                    }
                }
            }
            catch { }
        }

        private Dictionary<string, object> AnalyzeRecord(
            EventRecord rec,
            string logName,
            ref int hardShutdowns,
            ref int forceBtnOff,
            ref int sleepCrashes,
            ref bool hasVolmgr161,
            ref bool hasRamHardwareHit,
            ref bool hasOom2004)
        {
            int id = rec.Id;
            string prov = rec.ProviderName ?? "";
            DateTime dt = rec.TimeCreated.HasValue ? rec.TimeCreated.Value : DateTime.Now;
            string rawMsg = "";
            try { rawMsg = rec.FormatDescription() ?? ""; } catch { }
            string xml = "";
            try { xml = rec.ToXml() ?? ""; } catch { }

            // Bỏ qua Windows Error Reporting 1001 thông thường (chỉ giữ LiveKernelEvent phần cứng hoặc BlueScreen)
            if (string.Equals(prov, "Windows Error Reporting", StringComparison.OrdinalIgnoreCase) && id == 1001)
            {
                return AnalyzeWerLiveKernelOrBsod(id, prov, dt, logName, rawMsg, xml);
            }

            string cat = "net";
            string sev = "warn";
            string codeBadge = "Event " + id;
            string title = prov + " (Event " + id + ")";
            string cause = "";
            string fix = "";
            string stopCode = "";
            string module = "";
            string paramInfo = "";

            // 1. KERNEL-POWER 41 / 109 / 137
            if (prov.IndexOf("Kernel-Power", StringComparison.OrdinalIgnoreCase) >= 0 && (id == 41 || id == 109 || id == 137))
            {
                if (id == 41)
                {
                    cat = "power";
                    sev = "bad";
                    ulong bugCode = ExtractXmlULong(xml, "BugcheckCode");
                    ulong p1 = ExtractXmlULong(xml, "BugcheckParameter1");
                    ulong p2 = ExtractXmlULong(xml, "BugcheckParameter2");
                    ulong p3 = ExtractXmlULong(xml, "BugcheckParameter3");
                    ulong p4 = ExtractXmlULong(xml, "BugcheckParameter4");
                    ulong pwrBtn = ExtractXmlULong(xml, "PowerButtonTimestamp");
                    string sleepStr = ExtractXmlString(xml, "SleepInProgress");
                    bool inSleep = string.Equals(sleepStr, "true", StringComparison.OrdinalIgnoreCase) || sleepStr == "1";

                    if (bugCode != 0)
                    {
                        uint code32 = (uint)(bugCode & 0xFFFFFFFFUL);
                        stopCode = "0x" + code32.ToString("X8");
                        codeBadge = stopCode;
                        paramInfo = FormatBugcheckParams(p1, p2, p3, p4);
                        ErrorMeta bm = LookupBsodMeta(stopCode);
                        if (bm != null)
                        {
                            cat = "bsod";
                            title = "Sập máy do BSOD " + stopCode + " — " + bm.Title.Split(new[] { " — " }, StringSplitOptions.None)[0];
                            cause = RefineBsodCause(stopCode, p1, p2, bm.Cause);
                            fix = bm.Fix;
                        }
                        else
                        {
                            cat = "bsod";
                            title = "Kernel-Power 41 — Tự khởi động lại do BSOD (" + stopCode + ")";
                            cause = "Hệ thống gặp lỗi dừng nhân Windows (Stop Code " + stopCode + ") và tự khởi động lại.";
                            fix = "Kiểm tra RAM, S.M.A.R.T ổ cứng, driver cài gần đây và tệp dump trong C:\\Windows\\Minidump.";
                        }
                        if (stopCode == "0x0000012B" || (stopCode == "0x0000001A" && (p1 == 0x41792 || p1 == 0x41790 || p1 == 0x61941)))
                            hasRamHardwareHit = true;
                    }
                    else if (pwrBtn > 0)
                    {
                        module = "Giữ nút nguồn tắt cứng";
                        title = "Kernel-Power 41 — Ấn giữ nút nguồn tắt cưỡng bức (Forced Power-Off)";
                        cause = "Người dùng đã ấn giữ nút nguồn vật lý 4–10 giây để tắt máy (PowerButtonTimestamp ≠ 0). Thường do máy bị đơ cứng màn hình/chuột trước đó không thể Shut Down bình thường.";
                        fix = "Xem các sự kiện Treo VGA (4101/nvlddmkm), Reset ổ cứng (129/153) hoặc WHEA ngay trước thời điểm này để tìm thủ phạm gây đơ máy.";
                        forceBtnOff++;
                    }
                    else if (inSleep)
                    {
                        module = "Sập khi đang Sleep";
                        title = "Kernel-Power 41 — Sập nguồn / Treo chết khi chuyển chế độ Ngủ (Sleep)";
                        cause = "Máy bị mất nguồn hoặc treo không thức dậy được trong lúc đang ở chế độ Sleep / Modern Standby (SleepInProgress=true, Bugcheck=0) — lỗi kinh điển do xung đột BIOS ACPI, driver VGA rời hoặc SSD NVMe không thức dậy.";
                        fix = "Cập nhật BIOS, cài đủ driver Chipset + Intel ME/AMD PSP + VGA từ hãng sản xuất máy và tắt Fast Startup.";
                        sleepCrashes++;
                    }
                    else
                    {
                        module = "Bugcheck = 0 (Mất điện đột ngột)";
                        title = "Kernel-Power 41 — Sập nguồn cứng đột ngột (Không kịp ghi BSOD)";
                        cause = "Nguồn điện bị cắt tức thời nên Windows không kịp hiện màn hình xanh (BugcheckCode=0, PowerButton=0). Nguyên nhân thực tế: (1) Pin laptop chai/lỗi mạch BMS sập áp khi tải tăng; (2) Sạc lỏng/thiếu công suất hoặc PSU sụt áp 12V; (3) Quá nhiệt ngắt nóng; (4) Chập/lỗi mạch nguồn VRM trên mainboard.";
                        fix = "Mở tab Stress Test chạy thử tải CPU + GPU để theo dõi nhiệt độ và công suất sạc/pin; kiểm tra độ chai Pin và nguồn cấp.";
                        hardShutdowns++;
                    }
                }
                else if (id == 137)
                {
                    cat = "power";
                    sev = "bad";
                    title = "Kernel-Power 137 — Firmware BIOS lỗi bộ nhớ khi thức dậy từ Sleep/Hibernate";
                    cause = "BIOS không bảo toàn được vùng bộ nhớ phần cứng qua chu kỳ ngủ chờ, gây lỗi khôi phục phiên làm việc hoặc reset máy.";
                    fix = "Cập nhật BIOS mới nhất, tắt Fast Startup / Hibernate và chạy Test RAM.";
                }
                else
                {
                    // Event 109: chỉ hiển thị nếu nguyên nhân tắt đáng chú ý (Critical Battery / Thermal / Button)
                    ulong action = ExtractXmlULong(xml, "ShutdownActionType");
                    ulong reason = ExtractXmlULong(xml, "ShutdownReason");
                    // Reason 5 = Battery critical, 6 = Thermal, 1 = Power Button
                    if (reason != 5 && reason != 6) return null;
                    cat = reason == 6 ? "thermal" : "power";
                    sev = "warn";
                    module = reason == 6 ? "BIOS Thermal Shutdown" : "Pin cạn kiệt 0% (Critical Battery)";
                    title = reason == 6
                        ? "Kernel-Power 109 — Hệ thống tự tắt để bảo vệ quá nhiệt"
                        : "Kernel-Power 109 — Hệ thống tự tắt/ngủ đông do Pin sụt chạm ngưỡng 0%";
                    cause = reason == 6
                        ? "Trình quản lý nguồn nhận tín hiệu quá nhiệt từ ACPI nên ra lệnh tắt máy khẩn cấp."
                        : "Pin báo chạm mức cạn kiệt khẩn cấp (Critical Battery Trigger). Nếu máy tắt khi vẫn báo còn 20–40% pin → cell pin đã bị chai/báo ảo sụt áp.";
                    fix = reason == 6
                        ? "Vệ sinh tản nhiệt, tra keo tản nhiệt và kiểm tra quạt ngay."
                        : "Kiểm tra % Sức khỏe Pin (Wear Level) trong tab Thông số → Pin & Nguồn; hiệu chuẩn hoặc thay pin nếu pin báo ảo.";
                }
            }
            // 2. EVENTLOG 6008
            else if (id == 6008)
            {
                cat = "power";
                sev = "warn";
                title = "EventLog 6008 — Xác nhận phiên làm việc trước bị tắt ngang bất thường";
                cause = "Windows ghi nhận lần tắt máy gần nhất không diễn ra đúng quy trình Shut Down chuẩn.";
                fix = "Đối chiếu mốc giờ ghi trong chi tiết gốc bên dưới với sự kiện Kernel-Power 41, WHEA hoặc Ổ cứng đi kèm.";
            }
            // 3. BUGCHECK / WER SYSTEM ERROR 1000 & 1001
            else if ((id == 1001 || id == 1000) && (prov.IndexOf("BugCheck", StringComparison.OrdinalIgnoreCase) >= 0 || prov.IndexOf("SystemErrorReporting", StringComparison.OrdinalIgnoreCase) >= 0))
            {
                cat = "bsod";
                sev = "bad";
                string dumpFile = ExtractDumpFileName(rawMsg + " " + xml);
                if (!string.IsNullOrEmpty(dumpFile)) module = dumpFile;

                ulong p1 = 0, p2 = 0, p3 = 0, p4 = 0;
                string norm = ExtractStopCodeAndParams(rawMsg + " " + xml, out p1, out p2, out p3, out p4);
                if (!string.IsNullOrEmpty(norm))
                {
                    stopCode = norm;
                    codeBadge = norm;
                    if (p1 != 0 || p2 != 0 || p3 != 0 || p4 != 0)
                        paramInfo = FormatBugcheckParams(p1, p2, p3, p4);

                    ErrorMeta bm = LookupBsodMeta(norm);
                    if (bm != null)
                    {
                        title = "BSOD " + norm + " — " + bm.Title;
                        cause = RefineBsodCause(norm, p1, p2, bm.Cause);
                        fix = bm.Fix;
                    }
                    else
                    {
                        title = "BugCheck " + norm + " — Lỗi màn hình xanh Windows";
                        cause = "Hệ điều hành dừng khẩn cấp với mã Stop Code " + norm + ".";
                        fix = "Kiểm tra RAM, S.M.A.R.T SSD, cập nhật driver và đối chiếu tệp dump trong C:\\Windows\\Minidump.";
                    }
                    if (norm == "0x0000012B" || (norm == "0x0000001A" && (p1 == 0x41792 || p1 == 0x41790 || p1 == 0x61941)))
                        hasRamHardwareHit = true;
                }
                else
                {
                    title = "BugCheck 1001 — Hệ thống khởi động lại sau lỗi Màn hình xanh (BSOD)";
                    cause = "Windows vừa phục hồi sau một sự cố dừng nhân nghiêm trọng.";
                    fix = "Kiểm tra tệp Minidump trong C:\\Windows\\Minidump, chạy Test RAM và kiểm tra S.M.A.R.T ổ cứng.";
                }
            }
            // 4. VOLMGR 161 / 46 (CRASH DUMP FAILURE -> SSD DISCONNECT)
            else if (prov.IndexOf("volmgr", StringComparison.OrdinalIgnoreCase) >= 0 && (id == 161 || id == 46))
            {
                cat = "disk";
                if (id == 161)
                {
                    sev = "bad";
                    hasVolmgr161 = true;
                    module = "Ổ C: mất kết nối khi ghi Dump";
                    title = "volmgr 161 — Ghi tệp Minidump thất bại (Dấu hiệu rớt ổ cứng SSD hệ thống)";
                    cause = "Khi máy đang sập lỗi, Windows cố ghi tệp chẩn đoán xuống ổ C: nhưng ổ đĩa không phản hồi. Trong thực tế sửa chữa Laptop/PC, 90% lỗi volmgr 161 đi kèm sập máy là do SSD M.2/SATA hệ thống bị rớt kết nối đột ngột, quá nhiệt controller hoặc lỗi SSD.";
                    fix = "Tháo vệ sinh và cắm chặt lại SSD M.2 / cáp SATA, theo dõi nhiệt độ SSD khi tải nặng, cập nhật firmware SSD và kiểm tra S.M.A.R.T.";
                }
                else
                {
                    sev = "warn";
                    title = "volmgr 46 — Khởi tạo bộ lưu Crash Dump thất bại lúc mở máy";
                    cause = "Ổ hệ thống C: đang bị tắt bộ nhớ ảo (Pagefile) hoặc quá đầy nên Windows không thể ghi Minidump nếu có BSOD.";
                    fix = "Bật lại Pagefile (System Managed) trên ổ C: và giải phóng bớt dung lượng ổ C:.";
                }
            }
            // 5. NHIỆT ĐỘ & BÓP XUNG & ACPI EC
            else if (id == 86 || id == 87 || id == 88)
            {
                cat = "thermal";
                sev = (id == 88) ? "warn" : "bad";
                title = (id == 88)
                    ? "Kernel-Thermal 88 — Hệ thống bóp công suất do chạm ngưỡng nhiệt cao"
                    : ("Kernel-Thermal " + id + " — TỰ TẮT NGUỒN KHẨN CẤP DO QUÁ NHIỆT!");
                cause = (id == 88)
                    ? "Vùng nhiệt ACPI vượt mức cảnh báo nên Windows tự giới hạn hiệu năng CPU để hạ nhiệt."
                    : "Cảm biến nhiệt độ chạm mức nguy hiểm (Critical Thermal Trip), phần cứng cắt điện khẩn cấp để bảo vệ CPU/Mainboard.";
                fix = "Vệ sinh bụi khe tản nhiệt, thay keo tản nhiệt chất lượng cao và kiểm tra quạt tản nhiệt ngay lập tức.";
            }
            else if (id == 37 && prov.IndexOf("Processor-Power", StringComparison.OrdinalIgnoreCase) >= 0)
            {
                cat = "thermal";
                sev = "warn";
                string grp = ExtractXmlString(xml, "Group");
                string num = ExtractXmlString(xml, "Number");
                if (!string.IsNullOrEmpty(num)) module = "Luồng CPU #" + (string.IsNullOrEmpty(grp) ? num : (grp + ":" + num));
                title = "Kernel-Processor-Power 37 — BIOS/EC đang khóa giới hạn xung nhịp CPU";
                cause = "Firmware chủ động ép hạ xung CPU (BD PROCHOT). Hay gặp khi: (1) Sạc laptop yếu/lỏng hoặc không nhận chân kim ID (Dell/HP khóa 0.4–0.8GHz); (2) Quá nhiệt CPU/VRM; (3) Pin lỗi báo sai tín hiệu về EC.";
                fix = "Kiểm tra công suất sạc thực tế và xung nhịp GHz dưới tải trong tab Thông số / Tổng quan; thử cục sạc zin đúng công suất.";
            }
            else if ((id == 13 || id == 15) && string.Equals(prov, "ACPI", StringComparison.OrdinalIgnoreCase))
            {
                cat = "power";
                sev = "warn";
                module = "Embedded Controller (EC)";
                title = "ACPI " + id + " — Chip điều khiển nguồn/nhiệt EC trên Mainboard phản hồi trễ";
                cause = "Trình điều khiển ACPI không nhận được phản hồi đúng hạn từ chip I/O Embedded Controller (gây khựng máy ngắn, báo pin hoặc tốc độ quạt trễ).";
                fix = "Cập nhật BIOS/EC Firmware mới nhất của hãng máy và tránh mở nhiều phần mềm đọc cảm biến/chỉnh quạt xung đột nhau.";
            }
            // 6. WHEA-LOGGER (PHẦN CỨNG CPU / RAM / PCIE)
            else if (prov.IndexOf("WHEA", StringComparison.OrdinalIgnoreCase) >= 0)
            {
                cat = "hardware";
                sev = (id == 18 || id == 20 || id == 46 || id == 47 || id == 1) ? "bad" : "warn";
                string apic = ExtractXmlString(xml, "APICId");
                string errSrc = ExtractXmlString(xml, "ErrorSource");
                string ven = ExtractXmlString(xml, "VendorId");
                string dev = ExtractXmlString(xml, "DeviceId");

                if (id == 17)
                {
                    string pcieHint = DecodePcieVendor(ven, dev);
                    if (!string.IsNullOrEmpty(pcieHint)) module = pcieHint;
                    title = "WHEA-Logger 17 — Lỗi đường truyền tín hiệu khe PCI Express" + (!string.IsNullOrEmpty(pcieHint) ? (" (" + pcieHint + ")") : "");
                    cause = "Thiết bị trên bus PCIe gặp lỗi truyền gói tin phần cứng (AER Correctable/Uncorrectable). Thường do bụi/lỏng khe cắm M.2 Wi-Fi, SSD NVMe, khe VGA rời hoặc chế độ tiết kiệm điện ASPM xung đột.";
                    fix = "Tháo vệ sinh chân tiếp xúc thiết bị PCIe/M.2 tương ứng, cập nhật BIOS + Chipset và tắt 'PCI Express Link State Power Management' trong Power Options.";
                }
                else if (id == 46 || id == 47)
                {
                    hasRamHardwareHit = true;
                    module = "Memory Controller / RAM";
                    title = "WHEA-Logger " + id + " — Phát hiện lỗi phần cứng trực tiếp trên bộ nhớ RAM";
                    cause = "Bộ điều khiển bộ nhớ báo cáo lỗi dữ liệu ô nhớ vật lý trên thanh RAM.";
                    fix = "Vệ sinh chân RAM, tắt XMP/EXPO và chạy Test RAM để xác định thanh RAM bị lỗi cần thay.";
                }
                else if (id == 19)
                {
                    if (!string.IsNullOrEmpty(apic)) module = "CPU APIC #" + apic;
                    title = "WHEA-Logger 19 — Lỗi phần cứng nhẹ trên CPU / Bus / RAM (Đã tự sửa)";
                    cause = "CPU hoặc Bus bộ nhớ vừa phát sinh lỗi tín hiệu phần cứng và tự sửa được" + (!string.IsNullOrEmpty(apic) ? (" tại nhân logic APIC #" + apic) : "") + " — dấu hiệu không ổn định do xung RAM XMP quá cao, Undervolt quá sâu hoặc nhiệt độ cao.";
                    fix = "Tắt ép xung / Undervolt trong BIOS, kiểm tra nhiệt độ CPU và chạy Test RAM + CPU Stress Test.";
                }
                else
                {
                    if (!string.IsNullOrEmpty(apic)) module = "CPU APIC #" + apic + (!string.IsNullOrEmpty(errSrc) ? (" · Src " + errSrc) : "");
                    title = "WHEA-Logger " + id + " — LỖI PHẦN CỨNG NGHIÊM TRỌNG (CPU / Mainboard / VCore)";
                    cause = "Phát hiện lỗi phần cứng mức nhân không thể tự sửa (Machine Check Exception" + (!string.IsNullOrEmpty(apic) ? (" tại nhân APIC #" + apic) : "") + "). Đây là nguyên nhân số 1 khiến máy đang dùng tự tắt đen màn rồi tự khởi động lại mà không hiện BSOD.";
                    fix = "Reset BIOS về mặc định (tắt PBO / Curve Optimizer / Undervolt / XMP), cập nhật BIOS mới nhất, kiểm tra nguồn VRM/PSU và chạy CPU Stress Test.";
                }
            }
            // 7. MEMORY DIAGNOSTICS & TPM & RESOURCE EXHAUSTION
            else if (prov.IndexOf("MemoryDiagnostics", StringComparison.OrdinalIgnoreCase) >= 0 && (id == 1101 || id == 1201))
            {
                string resType = ExtractXmlString(xml, "CompletionType");
                bool isPass = string.Equals(resType, "Pass", StringComparison.OrdinalIgnoreCase) && rawMsg.IndexOf("no errors", StringComparison.OrdinalIgnoreCase) >= 0;
                if (isPass) return null;
                cat = "hardware";
                sev = "bad";
                hasRamHardwareHit = true;
                module = "Physical RAM Defect";
                title = "MemoryDiagnostics " + id + " — Kết luận thanh RAM bị lỗi phần cứng vật lý!";
                cause = "Bài kiểm tra bộ nhớ cấp thấp của Windows phát hiện ô nhớ trên thanh RAM bị hỏng vật lý.";
                fix = "Tháo test từng thanh RAM độc lập để tìm đúng thanh hỏng và thay mới.";
            }
            else if (prov.IndexOf("Resource-Exhaustion", StringComparison.OrdinalIgnoreCase) >= 0 && id == 2004)
            {
                cat = "hardware";
                sev = "warn";
                hasOom2004 = true;
                string topApps = ExtractResourceExhaustionApps(xml, rawMsg);
                if (!string.IsNullOrEmpty(topApps)) module = topApps;
                title = "Resource-Exhaustion 2004 — Đầy 100% RAM & Bộ nhớ ảo (Gây văng App / Đen màn)";
                cause = "Windows cạn kiệt hoàn toàn bộ nhớ ảo (Commit Limit)" + (!string.IsNullOrEmpty(topApps) ? (", các tiến trình chiếm nhiều nhất: " + topApps) : "") + ". Khi chạm trần này, trình duyệt, game và cả driver màn hình sẽ bị văng hoặc đen màn hình tạm thời.";
                fix = "Kiểm tra bật lại Pagefile (System Managed) trên ổ SSD hệ thống; đóng bớt ứng dụng ngốn bộ nhớ hoặc nâng cấp thêm dung lượng RAM.";
            }
            else if ((prov.IndexOf("TPM", StringComparison.OrdinalIgnoreCase) >= 0) && (id == 15 || id == 17 || id == 1796))
            {
                cat = "hardware";
                sev = "warn";
                module = "TPM 2.0 / Secure Boot";
                title = prov + " " + id + " — Cảnh báo giao tiếp chip bảo mật TPM / Secure Boot";
                cause = id == 1796
                    ? "Cập nhật danh sách chứng chỉ thu hồi Secure Boot (DBX) gặp lỗi do phân vùng EFI đầy hoặc BIOS cũ."
                    : "Mô-đun bảo mật phần cứng TPM 2.0 / fTPM phản hồi lỗi tạm thời (có thể gây khựng máy hoặc hỏi lại mã PIN/BitLocker).";
                fix = "Cập nhật bản BIOS mới nhất từ hãng sản xuất bo mạch chủ / laptop.";
            }
            // 8. GPU / DISPLAY (NVIDIA / AMD / INTEL TDR)
            else if (id == 4101 || prov.IndexOf("nvlddmkm", StringComparison.OrdinalIgnoreCase) >= 0 || prov.IndexOf("amdkmdag", StringComparison.OrdinalIgnoreCase) >= 0 || prov.IndexOf("amdwddmg", StringComparison.OrdinalIgnoreCase) >= 0 || prov.IndexOf("atikmdag", StringComparison.OrdinalIgnoreCase) >= 0)
            {
                cat = "gpu";
                sev = (id == 4101) ? "warn" : "bad";
                if (prov.IndexOf("nvlddmkm", StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    module = "NVIDIA (nvlddmkm.sys)";
                    title = "nvlddmkm " + id + " — Lỗi thực thi nhân GPU / Driver NVIDIA";
                    cause = "Card đồ họa NVIDIA báo ngoại lệ phần cứng/driver (Graphics Exception / Timeout). Nguyên nhân: xung đột driver, quá nhiệt GPU HotSpot/VRAM, nguồn cấp VGA sụt áp hoặc chip GPU/VRAM lỗi.";
                }
                else if (prov.IndexOf("amd", StringComparison.OrdinalIgnoreCase) >= 0 || prov.IndexOf("ati", StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    module = "AMD Radeon (" + prov + ")";
                    title = prov + " " + id + " — Treo & Khôi phục Driver GPU AMD Radeon";
                    cause = "Card đồ họa AMD Radeon bị treo phản hồi (Driver Timeout) khiến màn hình chớp đen và văng ứng dụng 3D.";
                }
                else
                {
                    string drvName = ExtractDisplayDriverName(xml, rawMsg);
                    if (!string.IsNullOrEmpty(drvName)) module = drvName;
                    title = "Display 4101 — Driver Card đồ họa bị treo và tự khôi phục" + (!string.IsNullOrEmpty(drvName) ? (" (" + drvName + ")") : "");
                    cause = "GPU ngừng phản hồi quá hạn nên Windows phải reset nóng driver hiển thị (gây nháy đen màn hình 1–3 giây, văng game hoặc phần mềm đồ họa).";
                }
                fix = "Dùng DDU gỡ sạch driver cũ và cài lại bản WHQL ổn định; mở tab Stress Test chạy GPU Stress / FurMark kiểm tra nhiệt độ và hiện tượng sọc/rác hình.";
            }
            // 9. Ổ CỨNG & NTFS (DISK / STORNVME / STORAHCI / NTFS)
            else if (id == 7 || id == 11 || id == 50 || id == 51 || id == 52 || id == 55 || id == 98 || id == 129 || id == 137 || id == 140 || id == 153 || id == 154 || id == 157)
            {
                cat = "disk";
                string devName = ExtractDiskDeviceName(xml, rawMsg);
                if (!string.IsNullOrEmpty(devName)) module = devName;

                if (id == 7)
                {
                    sev = "bad";
                    title = "Disk 7 — Phát hiện Bad Block / Bad Sector vật lý" + (!string.IsNullOrEmpty(devName) ? (" (" + devName + ")") : "");
                    cause = "Ổ cứng có khối nhớ vật lý bị hỏng không thể đọc/ghi dữ liệu.";
                    fix = "SAO LƯU DỮ LIỆU NGAY LẬP TỨC, kiểm tra chi tiết S.M.A.R.T trong tab Thông số → Lưu trữ và thay thế ổ cứng.";
                }
                else if (id == 52)
                {
                    sev = "bad";
                    title = "Disk 52 — Cảnh báo S.M.A.R.T: Ổ cứng sắp hỏng hoàn toàn!";
                    cause = "Ổ đĩa tự phát cảnh báo S.M.A.R.T báo hiệu nguy cơ chết ổ bất cứ lúc nào.";
                    fix = "Sao lưu toàn bộ dữ liệu quan trọng ngay lập tức và thay ổ cứng mới.";
                }
                else if (id == 11 || id == 154)
                {
                    sev = "bad";
                    title = "Disk " + id + " — Lỗi giao tiếp Controller / Cổng kết nối ổ cứng";
                    cause = "Lỗi truyền tín hiệu phần cứng giữa Mainboard và ổ cứng (lỏng khe M.2, cáp SATA kém chất lượng hoặc controller SSD lỗi).";
                    fix = "Tháo vệ sinh cắm chặt lại SSD M.2 / thay cáp SATA và kiểm tra S.M.A.R.T.";
                }
                else if (id == 157)
                {
                    // Disk 157 cho ổ số >0 rất có thể là rút USB ngoài -> đánh mức warn và ghi chú rõ; Disk 0 là bad!
                    bool isDisk0 = devName.IndexOf("Disk 0", StringComparison.OrdinalIgnoreCase) >= 0 || devName.IndexOf("Harddisk0", StringComparison.OrdinalIgnoreCase) >= 0;
                    sev = isDisk0 ? "bad" : "warn";
                    title = "Disk 157 — Ổ đĩa bị ngắt kết nối đột ngột" + (!string.IsNullOrEmpty(devName) ? (" (" + devName + ")") : "");
                    cause = isDisk0
                        ? "Ổ cứng chính (Disk 0) bị rớt khỏi hệ thống đột ngột — dấu hiệu lỏng khe M.2/SATA, quá nhiệt controller hoặc sụt áp nguồn ổ cứng."
                        : "Một ổ đĩa bị rút nóng hoặc mất kết nối đột ngột (nếu là USB/ổ di động rút trực tiếp thì bình thường; nếu là ổ cứng gắn trong máy thì cần kiểm tra cáp/khe cắm).";
                    fix = isDisk0
                        ? "Kiểm tra ngay ốc cố định & chân tiếp xúc khe M.2 / cáp nguồn SATA và nhiệt độ SSD."
                        : "Nếu đây là ổ cứng gắn trong máy: kiểm tra lại cáp SATA/khe M.2 và nguồn cấp cho ổ.";
                }
                else if (id == 129)
                {
                    sev = "bad";
                    title = prov + " 129 — Ổ cứng bị treo phản hồi buộc Reset cổng lưu trữ";
                    cause = "SSD/HDD ngừng phản hồi lệnh I/O trong nhiều giây (gây đơ cứng máy 5–30 giây, Disk 100%) trước khi Windows reset lại bus NVMe/SATA.";
                    fix = "Kiểm tra nhiệt độ SSD, tắt tiết kiệm điện PCIe Link State, cập nhật firmware SSD + driver Chipset hoặc thay thử SSD khác.";
                }
                else if (id == 50 || id == 140)
                {
                    sev = "bad";
                    title = "NTFS " + id + " — Mất dữ liệu ghi trễ ({Delayed Write Failed})";
                    cause = "Hệ điều hành không thể ghi dữ liệu từ bộ đệm xuống ổ đĩa do ổ cứng bị treo hoặc rớt kết nối tạm thời.";
                    fix = "Kiểm tra kết nối vật lý ổ cứng, xem S.M.A.R.T và chạy chkdsk kiểm tra phân vùng.";
                }
                else if (id == 55 || id == 98 || id == 137)
                {
                    sev = (id == 55) ? "bad" : "warn";
                    title = "NTFS " + id + " — Lỗi cấu trúc hệ thống tệp trên phân vùng" + (!string.IsNullOrEmpty(devName) ? (" (" + devName + ")") : "");
                    cause = "Cấu trúc bảng tệp NTFS bị hỏng (thường là hệ quả sau một lần mất điện/tắt cứng máy hoặc ổ cứng có Bad Sector).";
                    fix = "Mở CMD quyền Admin chạy lệnh 'chkdsk C: /f' và kiểm tra S.M.A.R.T ổ cứng.";
                }
                else
                {
                    // Event 51 / 153
                    sev = "warn";
                    title = prov + " " + id + (id == 153 ? " — Ổ cứng phản hồi chậm phải thử lại lệnh I/O" : " — Lỗi phân trang đọc/ghi trên ổ đĩa") + (!string.IsNullOrEmpty(devName) ? (" (" + devName + ")") : "");
                    cause = id == 153
                        ? "Thao tác đọc/ghi mất quá nhiều thời gian phản hồi phải gửi lại (gây khựng máy, Disk 100% do SSD quá nóng, đầy ổ hoặc NAND yếu)."
                        : "Phát sinh lỗi I/O khi trao đổi trang dữ liệu với ổ đĩa (dấu hiệu ổ yếu, lỏng kết nối hoặc rút nóng USB).";
                    fix = "Kiểm tra S.M.A.R.T, nhiệt độ ổ đĩa và chạy Đo tốc độ Đọc/Ghi thực tế trong tab Thông số.";
                }
            }
            // 10. CARD MẠNG WI-FI / LAN RESET
            else if (id == 5002 || id == 5005 || id == 5007 || id == 5010 || (id == 10400 && string.Equals(prov, "NDIS", StringComparison.OrdinalIgnoreCase)))
            {
                if (id != 10400 &&
                    prov.IndexOf("Netw", StringComparison.OrdinalIgnoreCase) < 0 &&
                    prov.IndexOf("Wifi", StringComparison.OrdinalIgnoreCase) < 0 &&
                    prov.IndexOf("rtw", StringComparison.OrdinalIgnoreCase) < 0 &&
                    prov.IndexOf("mtk", StringComparison.OrdinalIgnoreCase) < 0 &&
                    prov.IndexOf("ath", StringComparison.OrdinalIgnoreCase) < 0)
                {
                    return null;
                }
                cat = "net";
                sev = "warn";
                module = prov;
                title = prov + " " + id + " — Card mạng / Wi-Fi bị lỗi phản hồi & tự khởi động lại";
                cause = "Chip phần cứng Wi-Fi/LAN bị treo firmware hoặc tiếp xúc khe M.2 kém (đặc biệt khi máy nóng) khiến mạng tự ngắt rồi kết nối lại.";
                fix = "Cập nhật driver Wi-Fi/LAN mới nhất, tháo vệ sinh chân đồng card Wi-Fi M.2 và tắt chế độ tự ngắt điện card mạng trong Device Manager.";
            }
            // 11. APPLICATION CRASH (1000) & HANG (1002)
            else if (id == 1000 || id == 1002)
            {
                string appName = ExtractAppName(rawMsg, xml);
                string faultMod = ExtractFaultModule(rawMsg, xml);
                string excCode = ExtractExceptionCode(rawMsg, xml);

                // Đặc biệt: dwm.exe (Desktop Window Manager) crash -> đen màn hình hệ thống (nhóm GPU!)
                bool isDwm = string.Equals(appName, "dwm.exe", StringComparison.OrdinalIgnoreCase);
                cat = isDwm ? "gpu" : "net";
                sev = isDwm ? "bad" : "warn";

                if (!string.IsNullOrEmpty(appName))
                    module = appName + (!string.IsNullOrEmpty(faultMod) && !string.Equals(appName, faultMod, StringComparison.OrdinalIgnoreCase) ? (" → " + faultMod) : "");
                if (!string.IsNullOrEmpty(excCode))
                    paramInfo = "Exception " + excCode;

                if (isDwm)
                {
                    title = "DWM Crash 1000 — Sập trình quản lý cửa sổ (dwm.exe) gây đen màn hình";
                    cause = "Tiến trình vẽ giao diện Windows (Desktop Window Manager) bị sập" + (!string.IsNullOrEmpty(faultMod) ? (" tại module " + faultMod) : "") + " — nguyên nhân phổ biến gây tối đen màn hình đột ngột khi máy vẫn còn tiếng do lỗi driver VGA hoặc GPU quá tải.";
                    fix = "Gỡ sạch driver card đồ họa bằng DDU và cài bản WHQL ổn định; thử tắt Hardware-Accelerated GPU Scheduling.";
                }
                else if (id == 1000)
                {
                    title = "App Crash 1000" + (string.IsNullOrEmpty(appName) ? "" : (" — " + appName));
                    cause = ExplainAppException(excCode, faultMod);
                    fix = "Cài đủ bộ thư viện Visual C++ Runtime & DirectX, cập nhật ứng dụng/driver VGA. Lưu ý: nếu nhiều phần mềm khác nhau liên tục tự văng mã 0xC0000005 → chạy Test RAM ngay.";
                }
                else
                {
                    title = "App Hang 1002" + (string.IsNullOrEmpty(appName) ? "" : (" — " + appName + " (Not Responding)"));
                    cause = "Ứng dụng ngừng phản hồi giao diện Windows do chờ đọc/ghi ổ đĩa bị nghẽn (Disk 100%), thiếu RAM hoặc treo luồng xử lý nội bộ.";
                    fix = "Kiểm tra tốc độ đọc/ghi SSD, dung lượng RAM trống và cập nhật ứng dụng.";
                }
            }
            else
            {
                return null;
            }

            string shortMsg = rawMsg.Replace("\r\n", " ").Replace("\n", " ").Trim();
            if (shortMsg.Length > 360) shortMsg = shortMsg.Substring(0, 360) + "…";

            return new Dictionary<string, object>
            {
                { "time", dt.ToString("dd/MM/yyyy HH:mm:ss") },
                { "tsSort", dt.ToString("yyyyMMddHHmmss") },
                { "id", id },
                { "log", logName },
                { "provider", prov },
                { "cat", cat },
                { "sev", sev },
                { "codeBadge", codeBadge },
                { "stopCode", stopCode },
                { "module", module },
                { "params", paramInfo },
                { "title", title },
                { "cause", cause },
                { "fix", fix },
                { "raw", shortMsg }
            };
        }

        private Dictionary<string, object> AnalyzeWerLiveKernelOrBsod(int id, string prov, DateTime dt, string logName, string rawMsg, string xml)
        {
            string combined = rawMsg + " " + xml;
            bool isLke = combined.IndexOf("LiveKernelEvent", StringComparison.OrdinalIgnoreCase) >= 0;
            bool isBsod = combined.IndexOf("BlueScreen", StringComparison.OrdinalIgnoreCase) >= 0;
            if (!isLke && !isBsod) return null;

            // Trích xuất mã P1 của LiveKernelEvent (141, 117, 144, 1a8, 1b8, 193...)
            string p1Code = "";
            var mP1 = Regex.Match(combined, @"P1:\s*([0-9a-fA-F]{2,8})", RegexOptions.IgnoreCase);
            if (mP1.Success) p1Code = mP1.Groups[1].Value.ToLowerInvariant();
            else
            {
                var mXml = Regex.Match(xml, @"<Data>(141|117|144|1a8|1b8|193)</Data>", RegexOptions.IgnoreCase);
                if (mXml.Success) p1Code = mXml.Groups[1].Value.ToLowerInvariant();
            }

            if (isLke)
            {
                string cat = "gpu";
                string sev = "bad";
                string badge = string.IsNullOrEmpty(p1Code) ? "LiveKernel" : ("LKE " + p1Code.ToUpperInvariant());
                string title;
                string cause;
                string fix;

                if (p1Code == "141" || p1Code == "117")
                {
                    title = "LiveKernelEvent " + p1Code.ToUpperInvariant() + " — Treo phần cứng nhân GPU (TDR Timeout)";
                    cause = "Card đồ họa ngừng phản hồi lệnh dựng hình buộc Windows reset nóng nhân GPU (gây chớp đen màn hình, văng game/ứng dụng đồ họa mà chưa sập sang BSOD).";
                    fix = "Gỡ sạch driver VGA bằng DDU cài bản WHQL ổn định, kiểm tra nhiệt độ GPU/HotSpot và chạy FurMark kiểm tra độ ổn định chip VGA/VRAM.";
                }
                else if (p1Code == "144")
                {
                    cat = "net";
                    sev = "warn";
                    title = "LiveKernelEvent 144 — Lỗi phần cứng cổng USB 3.0 / Hub Type-C";
                    cause = "Bộ điều khiển USB 3.x phát hiện thiết bị USB hoặc Hub chuyển Type-C bị lỗi giao tiếp phần cứng.";
                    fix = "Rút kiểm tra thiết bị USB / Hub Type-C đang gắn và cập nhật driver Chipset/USB.";
                }
                else if (p1Code == "1a8" || p1Code == "1b8" || p1Code == "193")
                {
                    sev = "warn";
                    title = "LiveKernelEvent " + p1Code.ToUpperInvariant() + " — Lỗi xuất hình gây tối đen màn hình (Black Screen)";
                    cause = "Hệ thống con hiển thị DirectX / driver màn hình không bật kịp tín hiệu xuất hình khi chuyển chế độ hoặc thức dậy từ Sleep.";
                    fix = "Cập nhật cả driver iGPU lẫn dGPU, kiểm tra cáp màn hình và tắt thử Fast Startup.";
                }
                else
                {
                    return null;
                }

                string shortMsg = rawMsg.Replace("\r\n", " ").Replace("\n", " ").Trim();
                if (shortMsg.Length > 340) shortMsg = shortMsg.Substring(0, 340) + "…";

                return new Dictionary<string, object>
                {
                    { "time", dt.ToString("dd/MM/yyyy HH:mm:ss") },
                    { "tsSort", dt.ToString("yyyyMMddHHmmss") },
                    { "id", id },
                    { "log", logName },
                    { "provider", "WER LiveKernelEvent" },
                    { "cat", cat },
                    { "sev", sev },
                    { "codeBadge", badge },
                    { "stopCode", "" },
                    { "module", "Hardware LiveDump" },
                    { "params", string.IsNullOrEmpty(p1Code) ? "" : ("Code 0x" + p1Code.ToUpperInvariant()) },
                    { "title", title },
                    { "cause", cause },
                    { "fix", fix },
                    { "raw", shortMsg }
                };
            }

            return null;
        }

        private static ErrorMeta LookupBsodMeta(string normHex)
        {
            if (string.IsNullOrEmpty(normHex)) return null;
            ErrorMeta bm;
            if (BsodCatalog.TryGetValue(normHex, out bm)) return bm;
            // Tương thích biến thể 0x1000007E -> 0x0000007E, 0x1000008E -> 0x0000008E, 0x100000EA -> 0x000000EA
            if (normHex.Length == 10 && normHex.StartsWith("0x1000", StringComparison.OrdinalIgnoreCase))
            {
                string alt = "0x0000" + normHex.Substring(6);
                if (BsodCatalog.TryGetValue(alt, out bm)) return bm;
            }
            return null;
        }

        private static string RefineBsodCause(string code, ulong p1, ulong p2, string baseCause)
        {
            if (string.Equals(code, "0x00000124", StringComparison.OrdinalIgnoreCase))
            {
                if (p1 == 0x0) return "[Giải mã P1=0x0: Lỗi Machine Check trực tiếp từ nhân/Cache CPU hoặc sụt điện áp VCore] " + baseCause;
                if (p1 == 0x4) return "[Giải mã P1=0x4: Lỗi thiết bị trên khe PCI Express — Card VGA rời, SSD NVMe hoặc Wi-Fi] " + baseCause;
                if (p1 == 0x10) return "[Giải mã P1=0x10: Lỗi phần cứng Controller ổ cứng SSD NVMe / Driver thiết bị] " + baseCause;
            }
            else if (string.Equals(code, "0x0000007A", StringComparison.OrdinalIgnoreCase) || string.Equals(code, "0x00000077", StringComparison.OrdinalIgnoreCase))
            {
                uint st = (uint)(p2 & 0xFFFFFFFFUL);
                if (st == 0xC000009CU) return "[Giải mã P2=0xC000009C: Ổ cứng bị Bad Sector / lỗi ô nhớ NAND vật lý!] " + baseCause;
                if (st == 0xC000009DU || st == 0xC000000EU) return "[Giải mã P2=0x" + st.ToString("X8") + ": Ổ cứng bị rớt kết nối / lỏng khe M.2 hoặc cáp SATA!] " + baseCause;
                if (st == 0xC0000185U) return "[Giải mã P2=0xC0000185: Lỗi phần cứng giao tiếp I/O trên cổng ổ cứng] " + baseCause;
            }
            else if (string.Equals(code, "0x0000001A", StringComparison.OrdinalIgnoreCase))
            {
                if (p1 == 0x41790 || p1 == 0x41792 || p1 == 0x41793 || p1 == 0x61941 || p1 == 0x41284)
                    return "[Giải mã P1=0x" + p1.ToString("X") + ": Hỏng bảng trang phần cứng — Khả năng rất cao thanh RAM bị lỗi ô nhớ vật lý!] " + baseCause;
            }
            else if (string.Equals(code, "0x00000133", StringComparison.OrdinalIgnoreCase))
            {
                if (p1 == 0x0) return "[Giải mã P1=0x0: Một driver đơn lẻ bị treo tác vụ DPC quá thời gian cho phép] " + baseCause;
                if (p1 == 0x1) return "[Giải mã P1=0x1: Toàn nhân bị kẹt liên tục ở mức ngắt DISPATCH_LEVEL do bão ngắt phần cứng/driver] " + baseCause;
            }
            else if (string.Equals(code, "0x0000009F", StringComparison.OrdinalIgnoreCase))
            {
                if (p1 == 0x3) return "[Giải mã P1=0x3: Thiết bị phần cứng chặn gói lệnh chuyển nguồn Sleep/Shutdown quá lâu] " + baseCause;
                if (p1 == 0x4) return "[Giải mã P1=0x4: Quá hạn đồng bộ trạng thái nguồn PnP khi tắt máy / ngủ chờ] " + baseCause;
            }
            return baseCause;
        }

        private static string ExplainAppException(string excCode, string faultMod)
        {
            string modPart = (!string.IsNullOrEmpty(faultMod) && !string.Equals(faultMod, "unknown", StringComparison.OrdinalIgnoreCase))
                ? (" tại thư viện/module " + faultMod)
                : "";
            if (string.IsNullOrEmpty(excCode))
                return "Ứng dụng bị đóng đột ngột" + modPart + " do lỗi phần mềm, thiếu thư viện hệ thống hoặc xung đột driver.";

            string up = excCode.ToUpperInvariant();
            if (up.EndsWith("C0000005"))
                return "Lỗi vi phạm truy cập bộ nhớ (0xC0000005 Access Violation)" + modPart + " — nguyên nhân do lỗi phần mềm, xung đột driver đồ họa hoặc thanh RAM bị lỗi bit.";
            if (up.EndsWith("C0000409"))
                return "Lỗi tràn bộ đệm ngăn xếp bảo mật (0xC0000409 Stack Buffer Overrun)" + modPart + " — tiến trình tự ngắt khẩn cấp để bảo vệ bộ nhớ.";
            if (up.EndsWith("C0000374"))
                return "Lỗi hỏng vùng nhớ cấp phát động (0xC0000374 Heap Corruption)" + modPart + " — thường do xung đột plugin/driver hoặc RAM không ổn định.";
            if (up.EndsWith("C0000006"))
                return "Lỗi không đọc được tệp thực thi từ ổ đĩa (0xC0000006 In-Page I/O Error)" + modPart + " — dấu hiệu ổ cứng chứa ứng dụng bị lỗi đọc/rớt mạng LAN.";
            if (up.EndsWith("C000001D"))
                return "Lỗi tập lệnh CPU không hợp lệ (0xC000001D Illegal Instruction)" + modPart + " — phần mềm yêu cầu tập lệnh AVX/AVX2 hoặc CPU ép xung/undervolt không ổn định.";
            if (up.EndsWith("C00000FD"))
                return "Lỗi tràn ngăn xếp đệ quy (0xC00000FD Stack Overflow)" + modPart + ".";
            if (up.EndsWith("E0434352"))
                return "Ngoại lệ chưa bắt của nền tảng .NET Runtime (0xE0434352)" + modPart + " — thiếu cấu hình hoặc lỗi ứng dụng .NET.";
            if (up.EndsWith("80000003"))
                return "Tiến trình dừng tại điểm ngắt khẩn cấp (0x80000003 Breakpoint — rất hay do trình duyệt/ứng dụng cạn kiệt bộ nhớ RAM).";

            return "Ứng dụng bị đóng đột ngột với mã ngoại lệ " + excCode + modPart + ".";
        }

        private static string DecodePcieVendor(string ven, string dev)
        {
            if (string.IsNullOrEmpty(ven)) return "";
            string v = ven.ToUpperInvariant().Replace("0X", "");
            string name = "PCIe " + ven;
            if (v.Contains("10DE")) name = "GPU NVIDIA";
            else if (v.Contains("1002") || v.Contains("1022")) name = "AMD PCIe / GPU";
            else if (v.Contains("8086")) name = "Intel PCIe / Wi-Fi / Root Port";
            else if (v.Contains("10EC")) name = "Realtek LAN / Wi-Fi";
            else if (v.Contains("14C3")) name = "MediaTek Wi-Fi";
            else if (v.Contains("144D")) name = "SSD Samsung NVMe";
            else if (v.Contains("15B7")) name = "SSD WD / SanDisk NVMe";
            else if (v.Contains("1987")) name = "SSD Phison NVMe";
            else if (v.Contains("126F")) name = "SSD Silicon Motion NVMe";
            else if (v.Contains("1CC1")) name = "SSD ADATA NVMe";
            else if (v.Contains("1E0F")) name = "SSD Kioxia NVMe";
            else if (v.Contains("1344")) name = "SSD Micron / Crucial NVMe";
            if (!string.IsNullOrEmpty(dev)) name += " [" + dev + "]";
            return name;
        }

        private static string ExtractStopCodeAndParams(string text, out ulong p1, out ulong p2, out ulong p3, out ulong p4)
        {
            p1 = 0; p2 = 0; p3 = 0; p4 = 0;
            if (string.IsNullOrEmpty(text)) return "";

            // Mẫu chuẩn của BugCheck 1001: "0x00000116 (0xffff..., 0xffff..., 0x..., 0x...)"
            var mFull = Regex.Match(text, @"(0x[0-9a-fA-F]{4,8})\s*\(\s*(0x[0-9a-fA-F]+)\s*,\s*(0x[0-9a-fA-F]+)\s*,\s*(0x[0-9a-fA-F]+)\s*,\s*(0x[0-9a-fA-F]+)\s*\)");
            if (mFull.Success)
            {
                p1 = ParseHexULong(mFull.Groups[2].Value);
                p2 = ParseHexULong(mFull.Groups[3].Value);
                p3 = ParseHexULong(mFull.Groups[4].Value);
                p4 = ParseHexULong(mFull.Groups[5].Value);
                return NormalizeHex32(mFull.Groups[1].Value);
            }

            var m = Regex.Match(text, @"0x[0-9a-fA-F]{4,8}");
            return m.Success ? NormalizeHex32(m.Value) : "";
        }

        private static string NormalizeHex32(string rawHex)
        {
            if (string.IsNullOrEmpty(rawHex)) return "";
            string h = rawHex.Trim();
            if (h.StartsWith("0x", StringComparison.OrdinalIgnoreCase))
                h = h.Substring(2);
            if (h.Length > 8) h = h.Substring(h.Length - 8);
            return "0x" + h.ToUpperInvariant().PadLeft(8, '0');
        }

        private static ulong ParseHexULong(string rawHex)
        {
            if (string.IsNullOrEmpty(rawHex)) return 0;
            string s = rawHex.Trim();
            if (s.StartsWith("0x", StringComparison.OrdinalIgnoreCase))
                s = s.Substring(2);
            ulong v;
            if (ulong.TryParse(s, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out v))
                return v;
            return 0;
        }

        private static string FormatBugcheckParams(ulong p1, ulong p2, ulong p3, ulong p4)
        {
            if (p1 == 0 && p2 == 0 && p3 == 0 && p4 == 0) return "";
            return string.Format("P1=0x{0:X}, P2=0x{1:X}, P3=0x{2:X}, P4=0x{3:X}", p1, p2, p3, p4);
        }

        private static string ExtractDumpFileName(string text)
        {
            if (string.IsNullOrEmpty(text)) return "";
            var m = Regex.Match(text, @"([A-Za-z0-9_\-]+\.dmp)", RegexOptions.IgnoreCase);
            return m.Success ? m.Groups[1].Value : "";
        }

        private static string ExtractDiskDeviceName(string xml, string rawMsg)
        {
            string d = ExtractXmlString(xml, "DeviceName");
            if (string.IsNullOrEmpty(d)) d = ExtractXmlString(xml, "VolumeName");
            if (string.IsNullOrEmpty(d))
            {
                var m = Regex.Match(rawMsg + " " + xml, @"(\\Device\\Harddisk\d+\\DR\d+|\\Device\\RaidPort\d+|[A-Z]:)", RegexOptions.IgnoreCase);
                if (m.Success) d = m.Groups[1].Value;
            }
            if (!string.IsNullOrEmpty(d))
            {
                var md = Regex.Match(d, @"Harddisk(\d+)", RegexOptions.IgnoreCase);
                if (md.Success) return "Disk " + md.Groups[1].Value + " (" + d + ")";
            }
            return d ?? "";
        }

        private static string ExtractDisplayDriverName(string xml, string rawMsg)
        {
            var m = Regex.Match(rawMsg + " " + xml, @"\b(nvlddmkm|amdkmdag|amdwddmg|atikmdag|igdkmdn64|igdkmd64|igfx| BasicDisplay)\b", RegexOptions.IgnoreCase);
            return m.Success ? m.Groups[1].Value.Trim() : "";
        }

        private static string ExtractResourceExhaustionApps(string xml, string rawMsg)
        {
            var apps = new List<string>();
            var matches = Regex.Matches(xml + " " + rawMsg, @"([A-Za-z0-9_\-\.]+\.exe)", RegexOptions.IgnoreCase);
            foreach (Match m in matches)
            {
                string nm = m.Groups[1].Value;
                if (!apps.Any(x => string.Equals(x, nm, StringComparison.OrdinalIgnoreCase)))
                {
                    apps.Add(nm);
                    if (apps.Count >= 3) break;
                }
            }
            return apps.Count > 0 ? string.Join(", ", apps.ToArray()) : "";
        }

        private static ulong ExtractXmlULong(string xml, string name)
        {
            try
            {
                string s = ExtractXmlString(xml, name);
                if (!string.IsNullOrEmpty(s))
                {
                    if (s.StartsWith("0x", StringComparison.OrdinalIgnoreCase))
                        return ParseHexULong(s);
                    ulong u;
                    if (ulong.TryParse(s, NumberStyles.Integer, CultureInfo.InvariantCulture, out u))
                        return u;
                    long sg;
                    if (long.TryParse(s, NumberStyles.Integer, CultureInfo.InvariantCulture, out sg))
                        return unchecked((ulong)sg);
                }
            }
            catch { }
            return 0;
        }

        private static string ExtractXmlString(string xml, string name)
        {
            if (string.IsNullOrEmpty(xml)) return "";
            try
            {
                var m = Regex.Match(xml, "Name=['\"]" + Regex.Escape(name) + "['\"][^>]*>([^<]+)<", RegexOptions.IgnoreCase);
                if (m.Success) return m.Groups[1].Value.Trim();
            }
            catch { }
            return "";
        }

        private static string ExtractAppName(string msg, string xml)
        {
            if (!string.IsNullOrEmpty(xml))
            {
                var mXml = Regex.Match(xml, @"<Data>([A-Za-z0-9_\-\.]+\.exe)</Data>", RegexOptions.IgnoreCase);
                if (mXml.Success) return mXml.Groups[1].Value;
            }
            if (!string.IsNullOrEmpty(msg))
            {
                var m = Regex.Match(msg, @"([A-Za-z0-9_\-\.]+\.exe)", RegexOptions.IgnoreCase);
                if (m.Success) return m.Groups[1].Value;
            }
            return "";
        }

        private static string ExtractFaultModule(string msg, string xml)
        {
            var matches = Regex.Matches((xml ?? "") + " " + (msg ?? ""), @"([A-Za-z0-9_\-\.]+\.(?:dll|sys|drv|ocx|exe))", RegexOptions.IgnoreCase);
            if (matches.Count >= 2)
                return matches[1].Groups[1].Value;
            return "";
        }

        private static string ExtractExceptionCode(string msg, string xml)
        {
            var m = Regex.Match((msg ?? "") + " " + (xml ?? ""), @"(0x[0-9a-fA-F]{8})");
            return m.Success ? m.Groups[1].Value.ToUpperInvariant().Replace("0X", "0x") : "";
        }
    }
}
