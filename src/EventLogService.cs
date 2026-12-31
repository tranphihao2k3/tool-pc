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
    /// - Giải mã tham số BugCheck (P1..P4) theo chuẩn Microsoft Learn (0x124, 0x1A, 0x7A/0x77, 0x133, 0x9F, 0x139, 0x7F, 0x1E/0x3B/0x7E, 0x119, 0x10E, 0x18C...),
    ///   Kernel-Power 41 (uint32 BugcheckCode, SleepInProgress, PowerButtonTimestamp), Kernel-Boot 29 (Fast Startup),
    ///   WHEA-Logger (ErrorSource, APICId nhân CPU, PCIe Vendor/Device ID), LiveKernelEvent (141/117/142/144/15E/15F/193/1A1/1A8/1B8/1D4/1F5),
    ///   ổ đĩa vật lý gặp lỗi, tiến trình gây tràn bộ nhớ ảo (Event 2004), Bluetooth/Wi-Fi USB/PCIe rớt mạch và module gây crash ứng dụng.
    /// - Tương quan chéo các sự kiện để đưa ra kết luận nguyên nhân gốc sát thực tế kỹ thuật sửa chữa Laptop/PC nhất.
    /// - Từ điển chuẩn hóa ~200 mã lỗi BSOD / Boot NTSTATUS (0x...) và Windows Event ID / LiveKernelEvent đối chiếu chính xác Microsoft Learn.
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
                // ================= 1. PHẦN CỨNG: CPU / RAM / MAINBOARD / WHEA / HAL =================
                Meta("0x00000124", "bsod", "hardware", "bad",
                    "WHEA_UNCORRECTABLE_ERROR — Lỗi phần cứng nghiêm trọng mức nhân CPU / PCIe / NVMe",
                    "Kiến trúc phần cứng WHEA ghi nhận lỗi không thể tự phục hồi. Theo chuẩn Microsoft: P1=0x0 (Machine Check Exception từ nhân/Cache CPU hoặc sụt áp VCore); P1=0x1 (Corrected Error vượt ngưỡng); P1=0x3 (NMI phần cứng); P1=0x4 (lỗi bus PCI Express — VGA rời, SSD NVMe, Card Wi-Fi); P1=0x5 (lỗi PCI/PCI-X); P1=0x7 (lỗi phần cứng ngay giai đoạn BOOT); P1=0x10 (Device Driver Error Source — rất hay do controller SSD NVMe lỗi).",
                    "1) Reset BIOS về mặc định (tắt OC / Undervolt / Curve Optimizer / XMP); 2) Kiểm tra nhiệt độ CPU/GPU và nguồn VRM/PSU bằng Stress Test; 3) Cập nhật BIOS/Microcode mới nhất (đặc biệt với CPU Intel Gen 13/14 & Ryzen); 4) Nếu P1=0x4 hoặc 0x10: tháo vệ sinh cắm lại SSD M.2 NVMe, Card VGA rời và kiểm tra S.M.A.R.T."),

                Meta("0x00000101", "bsod", "hardware", "bad",
                    "CLOCK_WATCHDOG_TIMEOUT — Một nhân CPU bị treo cứng không phản hồi ngắt xung (IPI)",
                    "Một nhân xử lý phụ (Secondary Processor) không phản hồi tín hiệu đồng hồ Inter-Processor Interrupt trong thời gian quy định. Nguyên nhân cốt lõi: thiếu điện áp VCore (do Undervolt, PBO/OC hoặc mạch VRM mainboard suy hao), quá nhiệt nặng, lỗi vi mã BIOS cũ, hoặc suy giảm silicon nhân CPU (rất phổ biến trên Intel Gen 13/14 dòng K/HX hoặc Ryzen lỗi core).",
                    "1) Khôi phục BIOS mặc định (Load Defaults) và nạp BIOS mới nhất chứa bản vá Microcode CPU; 2) Theo dõi nhiệt độ & điện áp VCore khi chạy CPU Stress Test; 3) Gỡ các phần mềm ép xung/chỉnh điện áp trong Windows (XTU, ThrottleStop, Ryzen Master)."),

                Meta("0x0000009C", "bsod", "hardware", "bad",
                    "MACHINE_CHECK_EXCEPTION — Ngoại lệ phần cứng trực tiếp từ kiến trúc CPU (MCE)",
                    "Bộ xử lý phát hiện lỗi phần cứng nghiêm trọng thông qua thanh ghi MSR của Machine Check Architecture: lỗi bộ nhớ đệm Cache L1/L2/L3, lỗi đường truyền System Bus / Infinity Fabric, bộ điều khiển RAM tích hợp (IMC) hoặc sụt nguồn cấp CPU đột ngột.",
                    "1) Tắt toàn bộ ép xung CPU/RAM, đặt BIOS về mặc định và cập nhật BIOS; 2) Kiểm tra nhiệt độ CPU, keo tản nhiệt và công suất nguồn PSU / cục sạc; 3) Chạy Test RAM để loại trừ lỗi IMC/RAM."),

                Meta("0x0000012B", "bsod", "hardware", "bad",
                    "FAULTY_HARDWARE_CORRUPTED_PAGE — Lỗi lật bit đơn lẻ (Single-Bit Flip) trên thanh RAM",
                    "Trình nén bộ nhớ của Windows (Memory Compression / Store) giải nén một trang RAM và phát hiện sai lệch đúng 1 bit vật lý. Theo thống kê kỹ thuật của Microsoft, mã 0x12B chỉ điểm >95% do chip nhớ DRAM trên thanh RAM bị lỗi vật lý hoặc cấu hình XMP/EXPO không ổn định.",
                    "1) Vào BIOS tắt XMP/DOCP/EXPO đưa xung RAM về chuẩn JEDEC gốc để thử; 2) Tháo thanh RAM vệ sinh chân đồng bằng cồn/gôm tẩy; 3) Chạy Test RAM (hoặc mdsched.exe / MemTest86) từng thanh độc lập để tách đúng thanh RAM lỗi đem bảo hành/thay mới."),

                Meta("0x0000001A", "bsod", "hardware", "bad",
                    "MEMORY_MANAGEMENT — Lỗi nghiêm trọng trình quản lý bộ nhớ vật lý (RAM / Page Table)",
                    "Cấu trúc quản lý bộ nhớ ảo/vật lý bị hỏng. Giải mã tham số P1 theo Microsoft: P1=0x41790, 0x41791, 0x41792, 0x41793, 0x41284, 0x41287 hoặc 0x61941 = hỏng bảng trang phần cứng (Page Table / PTE) gần như chắc chắn do lỗi thanh RAM; P1=0x3F = lỗi sai mã kiểm tra CRC khi đọc trang dữ liệu từ ổ chứa Pagefile (lỗi SSD/RAM); P1=0x41201 hoặc 0x5003 = lỗi trạng thái bộ nhớ ảo hoặc driver.",
                    "1) Chạy ngay bài Test RAM hoặc Windows Memory Diagnostic (mdsched.exe chế độ Extended); 2) Tắt XMP/EXPO trong BIOS và thử cắm từng thanh RAM ở từng khe; 3) Kiểm tra S.M.A.R.T ổ cứng chứa pagefile.sys (nhất là khi P1=0x3F) và chạy 'sfc /scannow'."),

                Meta("0x00000050", "bsod", "hardware", "bad",
                    "PAGE_FAULT_IN_NONPAGED_AREA — Tham chiếu địa chỉ bộ nhớ không hợp lệ vùng Non-Paged",
                    "Nhân Windows hoặc driver truy cập địa chỉ bộ nhớ không tồn tại trong vùng cấm phân trang (P2=0: lỗi Đọc, P2=2: lỗi Ghi, P2=10: lỗi Thực thi mã lệnh). Nguyên nhân chính: thanh RAM bị lỗi ô nhớ, bộ nhớ Cache L2 CPU hoặc VRAM lỗi, driver xung đột (VGA, Antivirus, Anti-Cheat) hoặc ổ cứng chứa pagefile bị Bad Sector.",
                    "1) Xem tên file .sys gây lỗi (nếu có) để gỡ/cập nhật driver đó; 2) Chạy Test RAM kiểm tra lỗi phần cứng bộ nhớ; 3) Kiểm tra S.M.A.R.T ổ cứng, chạy 'chkdsk C: /f' và 'sfc /scannow'; 4) Tạm gỡ phần mềm diệt virus bên thứ 3 để đối chứng."),

                Meta("0x0000004E", "bsod", "hardware", "bad",
                    "PFN_LIST_CORRUPT — Hỏng cơ sở dữ liệu khung trang bộ nhớ vật lý (Page Frame Number)",
                    "Danh sách PFN theo dõi trạng thái từng trang RAM vật lý bị ghi đè. P1=0x99: PTE hoặc PFN bị hỏng trực tiếp (rất đặc trưng của thanh RAM lỗi bit); P1=0x2, 0x7, 0x8F, 0x9A: driver truyền bộ mô tả I/O (MDL/DMA) sai quy chuẩn mở khóa trang nhớ nhiều lần.",
                    "1) Chạy Test RAM kỹ và thử từng thanh RAM ở từng khe trên mainboard; 2) Tắt XMP/EXPO nếu đang bật; 3) Cập nhật bộ driver Chipset, Storage (NVMe/IRST) và Card mạng."),

                Meta("0x0000007F", "bsod", "hardware", "bad",
                    "UNEXPECTED_KERNEL_MODE_TRAP — CPU phát sinh bẫy ngoại lệ phần cứng ở chế độ nhân",
                    "CPU kích hoạt Hardware Trap mà nhân không thể phục hồi. Giải mã P1: P1=0x8 (Double Fault — tràn ngăn xếp nhân do driver đệ quy hoặc lỗi phần cứng CPU/RAM/bo mạch); P1=0x0 (Divide by Zero); P1=0x4 (Overflow); P1=0x6 (Invalid Opcode — CPU thực thi lệnh rác do RAM/Cache lật bit); P1=0xD (General Protection Fault — tham chiếu bộ nhớ sai chuẩn).",
                    "1) Reset BIOS mặc định (tắt XMP/ép xung CPU), kiểm tra nhiệt độ CPU dưới tải; 2) Chạy Test RAM kiểm tra tính toàn vẹn bộ nhớ; 3) Cập nhật BIOS và gỡ các driver bộ lọc (Antivirus, VPN, Anti-Cheat) can thiệp sâu vào ngăn xếp nhân."),

                Meta("0x00000109", "bsod", "hardware", "bad",
                    "CRITICAL_STRUCTURE_CORRUPTION — Vùng mã/bảng điều khiển lõi Kernel bị biến đổi (PatchGuard)",
                    "Kernel Patch Protection phát hiện vùng mã nhân không được phép sửa đổi (IDT, GDT, MSR, SSDT hoặc hàm hệ thống) bị thay đổi checksum. Nguyên nhân thực tế hàng đầu trên máy người dùng là thanh RAM bị lật bit ngẫu nhiên trong vùng nhớ nhân, kế đến là driver quá cũ/mod can thiệp kernel hoặc rootkit.",
                    "1) Chạy Test RAM ngay (rất nhiều ca 0x109 ngẫu nhiên là do thanh RAM lỗi 1 bit); 2) Gỡ các phần mềm crack/mod giao diện sâu, phần mềm ép xung cấp thấp hoặc driver cổ; 3) Quét mã độc và chạy 'DISM /Online /Cleanup-Image /RestoreHealth' + 'sfc /scannow'."),

                Meta("0x0000013A", "bsod", "hardware", "bad",
                    "KERNEL_MODE_HEAP_CORRUPTION — Hỏng cấu trúc vùng nhớ cấp phát động Heap mức nhân",
                    "Trình quản lý Kernel Heap phát hiện khối nhớ bị ghi tràn biên (Buffer Overrun), giải phóng kép (Double Free) hoặc sửa đổi sau khi đã thu hồi (Use-After-Free). Nếu xảy ra cố định khi dùng một thiết bị → lỗi driver thiết bị đó; nếu xảy ra ngẫu nhiên nhiều tác vụ → lỗi RAM.",
                    "1) Cập nhật toàn bộ driver mạng Wi-Fi/LAN, Âm thanh, VGA và Chipset; 2) Nếu BSOD xuất hiện ngẫu nhiên không theo quy luật → tắt XMP và chạy Test RAM; 3) Xem tệp .dmp trong C:\\Windows\\Minidump để bắt đúng driver ghi tràn bộ nhớ."),

                Meta("0x00000019", "bsod", "hardware", "bad",
                    "BAD_POOL_HEADER — Hỏng tiêu đề quản lý khối nhớ Kernel Pool",
                    "Cấu trúc Header đặt đầu khối nhớ cấp phát trong Pool của nhân Windows bị sai lệch chữ ký hoặc kích thước. Thường do driver lưu trữ/mạng ghi tràn bộ đệm sang vùng nhớ kế cận hoặc thanh RAM bị lỗi ô nhớ.",
                    "1) Chạy Test RAM kiểm tra lỗi bộ nhớ vật lý; 2) Cập nhật driver lưu trữ (Intel RST/VMD, AMD Chipset, NVMe) và driver mạng; 3) Gỡ thử phần mềm diệt virus hoặc tường lửa bên thứ 3."),

                Meta("0x0000003D", "bsod", "hardware", "bad",
                    "INTERRUPT_EXCEPTION_NOT_HANDLED — Ngoại lệ trong trình phục vụ ngắt phần cứng (ISR)",
                    "Hàm xử lý tín hiệu ngắt phần cứng (Interrupt Service Routine) gặp lỗi không bắt được. Nguyên nhân thường do thiết bị gắn khe PCIe/M.2 (VGA rời, Wi-Fi, Capture Card, Sound Card) bị lỗi mạch, lỏng chân tiếp xúc hoặc bảng định tuyến ngắt ACPI của BIOS bị lỗi.",
                    "1) Cập nhật BIOS và driver Chipset mới nhất; 2) Tắt nguồn, tháo vệ sinh chân tiếp xúc các linh kiện cắm khe PCIe / M.2; 3) Kiểm tra driver của thiết bị ngoại vi vừa lắp thêm."),

                Meta("0x00000080", "bsod", "hardware", "bad",
                    "NMI_HARDWARE_FAILURE — Ngắt không thể che (Non-Maskable Interrupt) báo lỗi phần cứng bo mạch",
                    "Bo mạch chủ hoặc chip cầu PCIe phát tín hiệu khẩn cấp NMI trực tiếp về CPU báo hiệu sự cố phần cứng nghiêm trọng (lỗi chẵn lẻ RAM Parity/ECC, lỗi bus PCIe nghiêm trọng hoặc chạm chập mạch nguồn trên mainboard).",
                    "1) Tháo vệ sinh và cắm lại RAM, Card VGA rời, SSD M.2; 2) Chạy Test RAM và kiểm tra nguồn cấp PSU / mạch nguồn mainboard; 3) Cập nhật BIOS và tắt mọi thiết lập ép xung."),

                Meta("0x00000111", "bsod", "hardware", "bad",
                    "RECURSIVE_NMI — Xảy ra ngắt phần cứng NMI chồng chéo liên tiếp trên CPU",
                    "Một tín hiệu lỗi phần cứng Non-Maskable Interrupt mới ập tới trong khi CPU vẫn đang xử lý dở một lỗi NMI trước đó — chỉ điểm lỗi phần cứng nặng ở CPU, bo mạch chủ hoặc thiết bị PCIe.",
                    "Reset BIOS mặc định, tháo kiểm tra từng thanh RAM và thiết bị gắn khe PCIe/M.2, kiểm tra nguồn cấp và nhiệt độ CPU."),

                Meta("0x00000122", "bsod", "hardware", "bad",
                    "WHEA_INTERNAL_ERROR — Lỗi nội bộ hệ thống kiến trúc báo lỗi phần cứng WHEA / PSHED",
                    "Khung xử lý lỗi phần cứng WHEA hoặc plugin PSHED của firmware BIOS gặp trạng thái bất hợp lệ khi khởi tạo hoặc đọc bản ghi lỗi từ CPU/Mainboard.",
                    "Nạp (Flash) bản BIOS mới nhất từ hãng sản xuất, khôi phục cài đặt gốc BIOS và cài lại bộ driver Chipset chính hãng."),

                Meta("0x0000014C", "bsod", "hardware", "bad",
                    "FATAL_ABNORMAL_RESET_ERROR — Hệ thống phát hiện tín hiệu Reset phần cứng bất thường",
                    "Firmware hoặc SoC ghi nhận mạch phần cứng bị reset cưỡng bức do sụt nguồn đột ngột, lỗi bộ đếm Watchdog phần cứng hoặc lỗi mạch nguồn trên mainboard.",
                    "Kiểm tra pin, cục sạc/bộ nguồn PSU, nhiệt độ linh kiện và cập nhật BIOS/EC Firmware mới nhất."),

                Meta("0x0000017E", "bsod", "hardware", "bad",
                    "MICROCODE_REVISION_MISMATCH — Lệch phiên bản vi mã (Microcode) giữa các nhân xử lý CPU",
                    "Một nhân logic của CPU đang chạy phiên bản Microcode khác với các nhân còn lại (hay xảy ra khi thức dậy từ trạng thái ngủ sâu C-State/Sleep hoặc BIOS nạp vi mã lỗi).",
                    "Cập nhật BIOS mới nhất cho bo mạch chủ/laptop, đặt BIOS về mặc định và cài bản cập nhật Windows mới nhất."),

                Meta("0x000001AA", "bsod", "hardware", "bad",
                    "EXCEPTION_ON_INVALID_STACK — Con trỏ ngăn xếp Kernel (RSP) trỏ sang vùng nhớ bất hợp lệ",
                    "Khi xử lý ngoại lệ mức nhân, thanh ghi con trỏ ngăn xếp của CPU bị lệch khỏi ranh giới Kernel Stack hợp lệ — thường do lỗi phần cứng CPU/RAM, thiếu áp VCore hoặc tràn ngăn xếp driver.",
                    "Reset BIOS (tắt OC/Undervolt/XMP), cập nhật BIOS, chạy Test RAM và CPU Stress Test kiểm tra độ ổn định nhân CPU."),

                Meta("0x000001DF", "bsod", "hardware", "bad",
                    "PROCESSOR_START_TIMEOUT — Một nhân phụ của CPU không thể khởi động đúng hạn lúc Boot",
                    "Nhân chính (BSP) gửi lệnh đánh thức nhân phụ của CPU trong quá trình khởi động Windows nhưng nhân đó bị treo không phản hồi — dấu hiệu lỗi phần cứng nhân CPU, thiếu điện áp khởi tạo hoặc lỗi BIOS.",
                    "Nạp lại BIOS mới nhất, tắt mọi thiết lập Undervolt/ép xung/Core Parking trong BIOS và kiểm tra phần cứng CPU/Mainboard."),

                Meta("0x000001DA", "bsod", "hardware", "bad",
                    "HAL_BLOCKED_PROCESSOR_INTERNAL_ERROR — Lỗi nội bộ tầng phần cứng HAL khi điều phối nhân CPU",
                    "Thư viện quản lý bộ xử lý trong Hardware Abstraction Layer (HAL) gặp lỗi đồng bộ trạng thái giữa các luồng CPU.",
                    "Cập nhật BIOS mới nhất, cập nhật Windows và kiểm tra độ ổn định của CPU bằng CPU Stress Test."),

                Meta("0x0000005C", "bsod", "hardware", "bad",
                    "HAL_INITIALIZATION_FAILED — Khởi tạo tầng trừu tượng phần cứng (HAL) thất bại lúc mở máy",
                    "Windows không thể khởi tạo bộ điều khiển ngắt APIC, bộ đếm thời gian HPET hoặc bảng ACPI của bo mạch chủ ngay giai đoạn đầu nạp nhân.",
                    "Vào BIOS chọn 'Load Optimized Defaults', cập nhật BIOS mới nhất, bật chế độ UEFI chuẩn và kiểm tra RAM."),

                Meta("0x0000005D", "bsod", "hardware", "bad",
                    "UNSUPPORTED_PROCESSOR — Bộ xử lý CPU không tương thích hoặc thiếu tập lệnh bắt buộc",
                    "Phiên bản Windows hiện tại không hỗ trợ vi kiến trúc/tập lệnh của CPU (ví dụ tắt nhầm NX/XD Bit, CMPXCHG16B, SSE4.2/POPCNT trên Win 11 24H2, hoặc bản Win quá cũ so với CPU đời mới).",
                    "Vào BIOS bật tính năng 'Execute Disable Bit (XD / NX)', khôi phục mặc định BIOS và dùng bộ cài Windows tương thích với thế hệ CPU."),

                Meta("0x00000079", "bsod", "hardware", "bad",
                    "MISMATCHED_HAL — Lệch cấu hình tầng phần cứng HAL với nhân hệ điều hành (ntoskrnl)",
                    "Tệp hal.dll và ntoskrnl.exe không khớp phiên bản hoặc người dùng can thiệp sai cờ cấu hình nhân/CPU trong msconfig (bcdedit).",
                    "Vào WinRE Command Prompt xóa các cờ giới hạn CPU/HAL trong bcdedit và chạy 'sfc /scannow /offbootdir=C:\\ /offwindir=C:\\Windows'."),

                Meta("0x0000002E", "bsod", "hardware", "bad",
                    "DATA_BUS_ERROR — Lỗi chẵn lẻ (Parity Error) trên đường truyền dữ liệu RAM / PCIe",
                    "Phát hiện lỗi bit chẵn lẻ trên Bus bộ nhớ hệ thống hoặc khi CPU đọc thanh ghi từ thiết bị phần cứng gắn khe mở rộng bị lỗi vật lý.",
                    "Tháo vệ sinh và test từng thanh RAM, kiểm tra Card VGA rời hoặc thiết bị PCIe đang gắn trên mainboard."),

                Meta("0x000000FC", "bsod", "hardware", "bad",
                    "ATTEMPTED_EXECUTE_OF_NOEXECUTE_MEMORY — Thực thi mã lệnh trong vùng nhớ cấm chạy (NX/DEP)",
                    "Một con trỏ hàm mức nhân nhảy vào vùng bộ nhớ dữ liệu đã khóa cờ No-Execute (Data Execution Prevention). Thường do driver bị ghi đè con trỏ trên ngăn xếp hoặc thanh RAM bị lỗi bit làm lệch địa chỉ nhảy.",
                    "1) Cập nhật hoặc gỡ driver vừa cài gần đây (đặc biệt driver mạng, âm thanh, bảo mật); 2) Chạy Test RAM; 3) Quét virus/rootkit và chạy SFC."),

                Meta("0x000000DE", "bsod", "hardware", "bad",
                    "POOL_CORRUPTION_IN_FILE_AREA — Hỏng dữ liệu vùng đệm RAM trước khi ghi xuống ổ đĩa",
                    "Trình quản lý bộ nhớ phát hiện vùng RAM chứa trang tệp chờ ghi xuống đĩa bị biến đổi bất thường — nguy cơ gây hỏng file trên ổ cứng, thường do RAM lỗi hoặc driver bộ lọc ổ đĩa.",
                    "Chạy ngay bài Test RAM, sau đó chạy 'chkdsk C: /f' và cập nhật driver lưu trữ."),

                Meta("0x0000004D", "bsod", "hardware", "bad",
                    "NO_PAGES_AVAILABLE — Hệ thống cạn kiệt hoàn toàn trang bộ nhớ vật lý trống",
                    "Không còn bất kỳ trang RAM vật lý khả dụng nào để duy trì nhân Windows do một driver bị rò rỉ bộ nhớ (Memory Leak vùng Non-Paged Pool) hoặc ổ chứa pagefile bị treo cứng không thể ghi trang bẩn.",
                    "Kiểm tra dung lượng Non-paged Pool trong Task Manager → Performance → Memory (nếu cao bất thường vài GB thường do driver LAN Killer/Realtek rò nhớ), bật lại Pagefile tự động và kiểm tra ổ cứng."),

                Meta("0x00000041", "bsod", "hardware", "bad",
                    "MUST_SUCCEED_POOL_EMPTY — Hết sạch vùng nhớ dự phòng khẩn cấp của nhân Windows",
                    "Một driver yêu cầu cấp phát vùng nhớ bắt buộc phải thành công nhưng toàn bộ Non-Paged Pool đã bị rò rỉ cạn kiệt bởi một driver lỗi khác.",
                    "Cập nhật driver mạng (LAN/Wi-Fi), âm thanh, phần mềm sao lưu/diệt virus để xử lý lỗi rò rỉ bộ nhớ nhân."),

                Meta("0x0000003F", "bsod", "hardware", "bad",
                    "NO_MORE_SYSTEM_PTES — Cạn kiệt bảng ánh xạ trang hệ thống (System Page Table Entries)",
                    "Bảng PTE hệ thống bị phân mảnh hoặc dùng hết sạch do driver card đồ họa / phần mềm sao lưu ổ đĩa xin ánh xạ I/O liên tục mà không giải phóng.",
                    "Cập nhật driver Card đồ họa (VGA), driver lưu trữ và phần mềm sao lưu/ảo hóa."),

                Meta("0x0000014B", "bsod", "hardware", "bad",
                    "SOC_SUBSYSTEM_FAILURE — Lỗi không thể phục hồi trong khối vi mạch tích hợp SoC",
                    "Một khối phần cứng tích hợp bên trong chip xử lý (Audio DSP, NPU, ISP Camera, Sensor Hub hoặc bộ điều khiển I2C/SPI trên laptop mỏng nhẹ) bị treo cứng phần cứng.",
                    "Cập nhật trọn bộ driver Chipset / Intel Serial IO / Intel SST / AMD PMF từ trang chủ hãng Laptop và cập nhật BIOS."),

                Meta("0x0000014E", "bsod", "hardware", "bad",
                    "SOC_CRITICAL_DEVICE_REMOVED — Thiết bị cốt lõi của nền tảng SoC bị ngắt khỏi bus",
                    "Một vi mạch thiết yếu trên bo mạch laptop bị mất kết nối đột ngột khỏi bus nội bộ (do lỗi firmware, lỏng cáp bo phụ hoặc sụt nguồn rail 1.8V/3.3V).",
                    "Cập nhật BIOS & driver Chipset/Serial IO; nếu tái diễn khi xê dịch máy → kiểm tra phần cứng mainboard."),

                Meta("0x00000138", "bsod", "hardware", "bad",
                    "GPIO_CONTROLLER_DRIVER_ERROR — Lỗi trình điều khiển chân tín hiệu I/O (Intel Serial IO / AMD GPIO)",
                    "Driver điều khiển giao tiếp GPIO cấp thấp trên mainboard laptop (quản lý ngắt Touchpad I2C, nút nguồn, cảm biến gập màn hình) gặp lỗi trạng thái.",
                    "Cài lại đúng bản driver Intel Serial IO / AMD GPIO từ trang hỗ trợ của hãng Laptop và cập nhật BIOS."),

                Meta("0x000000E6", "bsod", "hardware", "bad",
                    "DRIVER_VERIFIER_DMA_VIOLATION — Thiết bị PCIe/Thunderbolt truy cập bộ nhớ DMA trái phép",
                    "Công nghệ bảo vệ IOMMU / Kernel DMA Protection phát hiện và chặn một thiết bị PCIe/M.2/Thunderbolt (Card Wi-Fi, Capture Card, eGPU, SSD NVMe, Dock USB4) đọc/ghi trực tiếp vào vùng RAM chưa được cấp phép.",
                    "1) Cập nhật driver chính hãng mới nhất cho thiết bị PCIe/Wi-Fi/Thunderbolt và cập nhật BIOS; 2) Nếu dùng card mở rộng PCIe cũ (capture card/sound card đời cũ), có thể cần tắt tạm 'Kernel DMA Protection' trong BIOS."),

                // ================= 2. CARD ĐỒ HỌA (GPU / DISPLAY / DIRECTX / VRAM / WIN32K) =================
                Meta("0x00000116", "bsod", "gpu", "bad",
                    "VIDEO_TDR_FAILURE — Card đồ họa bị treo cứng và khôi phục TDR thất bại",
                    "Theo chuẩn Microsoft: GPU ngừng phản hồi quá hạn (mặc định 2 giây), Windows gọi driver hiển thị (nvlddmkm.sys / amdkmdag.sys / igdkmdn64.sys — xem tham số P3/module) để reset GPU nhưng quá trình reset bị treo/thất bại nên buộc hiện BSOD. Nguyên nhân: xung đột driver VGA, quá nhiệt GPU/HotSpot/VRAM, nguồn PCIe sụt áp, cáp Riser lỗi hoặc hở chân BGA chip GPU/VRAM.",
                    "1) Vào Safe Mode dùng DDU gỡ sạch driver VGA rồi cài lại bản WHQL ổn định (với laptop nên cài bản OEM hoặc bản WHQL chuẩn); 2) Mở Stress Test / FurMark theo dõi nhiệt độ GPU & HotSpot, kiểm tra hiện tượng sọc/rác hình (Artifact); 3) Với PC kiểm tra đầu nguồn 8-pin/12VHPWR và khe PCIe; nếu cài sạch Win/driver vẫn bị ngay khi vừa nạp driver → lỗi phần cứng chip GPU/VRAM."),

                Meta("0x00000117", "bsod", "gpu", "bad",
                    "VIDEO_TDR_TIMEOUT_DETECTED — Phát hiện GPU treo quá hạn phản hồi (Mã LiveDump 0x117)",
                    "Theo tài liệu Microsoft Learn, mã 0x117 là mã Kernel Live Dump (ghi lại trạng thái ngay khoảnh khắc driver màn hình ngừng phản hồi trước khi hệ thống cố reset TDR, gây chớp đen màn hình vài giây và văng game/ứng dụng 3D).",
                    "1) Hạ xung GPU/VRAM về mặc định nếu đang ép xung; 2) Dùng DDU gỡ sạch và cài lại driver VGA ổn định; 3) Vệ sinh tra keo tản nhiệt GPU và kiểm tra nguồn cấp VGA."),

                Meta("0x00000141", "bsod", "gpu", "bad",
                    "VIDEO_ENGINE_TIMEOUT_DETECTED — Một nhân xử lý đồ họa (3D/Compute/Copy Engine) bị treo (LiveDump 0x141)",
                    "Mã Kernel Live Dump phổ biến nhất của lỗi VGA: một engine cụ thể bên trong GPU bị đơ lệnh dựng hình buộc DirectX kích hoạt TDR reset nóng card đồ họa.",
                    "Dùng DDU cài lại driver VGA sạch, tắt thử 'Hardware-accelerated GPU scheduling' (HAGS), cập nhật DirectX/game và chạy GPU Stress Test kiểm tra nhiệt độ & độ bền VGA."),

                Meta("0x00000142", "bsod", "gpu", "warn",
                    "VIDEO_TDR_APPLICATION_BLOCKED — Windows chặn ứng dụng truy cập phần cứng GPU do gây treo liên tục",
                    "Một phần mềm/game làm treo driver GPU lặp đi lặp lại quá ngưỡng TDR cho phép nên Windows chủ động khóa quyền gọi phần cứng đồ họa của tiến trình đó.",
                    "Cập nhật driver Card đồ họa bằng DDU, cập nhật hoặc sửa file cài đặt của game/phần mềm đồ họa bị chặn và kiểm tra nhiệt độ GPU."),

                Meta("0x00000119", "bsod", "gpu", "bad",
                    "VIDEO_SCHEDULER_INTERNAL_ERROR — Lỗi nghiêm trọng bộ lập lịch khung hình DirectX (dxgmms2.sys)",
                    "Bộ lập lịch GPU phát hiện vi phạm đồng bộ nghiêm trọng từ driver màn hình. Giải mã P1 theo Microsoft: P1=0x1 (Driver báo sai Fence ID); P1=0x2 (Lỗi gửi gói lệnh xuống GPU — rất hay gặp khi GPU rớt bus/sụt áp); P1=0x3 (Lỗi vá bộ đệm lệnh); P1=0x5 / 0xA000000E (Lỗi hàng đợi phần cứng hoặc VRAM).",
                    "1) Dùng DDU gỡ sạch và cài lại cả driver iGPU lẫn dGPU; 2) Vào Settings → System → Display → Graphics tắt thử 'Hardware-accelerated GPU scheduling'; 3) Chạy GPU Stress Test kiểm tra lỗi chip nhớ VRAM."),

                Meta("0x0000010E", "bsod", "gpu", "bad",
                    "VIDEO_MEMORY_MANAGEMENT_INTERNAL — Lỗi quản lý bộ nhớ đồ họa VRAM / Shared GPU Memory",
                    "Trình quản lý bộ nhớ Video (VidMm) gặp trạng thái không thể phục hồi. P1=0x2D: lỗi ánh xạ vùng nhớ PCIe Host Aperture (rất hay gặp khi máy thức dậy từ Sleep/Hibernate); P1=0x33: giải phóng thiết bị khi vẫn còn vùng nhớ VRAM chưa thu hồi; P1=0x36/0x37: lỗi khóa trang bộ nhớ khi khôi phục TDR.",
                    "1) Dùng DDU cài sạch driver iGPU + dGPU; 2) Cập nhật BIOS để sửa lỗi ánh xạ bộ nhớ PCIe Resizable BAR / Sleep (nhất là khi P1=0x2D); 3) Chạy test tải GPU/VRAM; nếu kèm chấm vuông/rác hình → lỗi chip nhớ VRAM."),

                Meta("0x00000113", "bsod", "gpu", "bad",
                    "VIDEO_DXGKRNL_FATAL_ERROR — Lỗi nghiêm trọng nhân DirectX Graphics (Thường gặp trên Laptop 2 VGA)",
                    "Bệnh kinh điển trên Laptop Gaming chạy song song iGPU + dGPU (NVIDIA Optimus / Advanced Optimus / MUX Switch): card rời dGPU đang ở trạng thái ngủ tiết kiệm điện sâu (D3cold) được gọi thức dậy nhưng không phản hồi trên bus PCIe/ACPI.",
                    "1) Cài đúng cặp driver Chipset + iGPU + dGPU theo khuyến nghị hãng Laptop (OEM); 2) Cập nhật BIOS & VBIOS mới nhất; 3) Tắt Fast Startup trong Windows; nếu dùng Laptop Gaming có MUX Switch, thử chuyển sang chế độ dGPU-only để kiểm tra xem chip VGA rời còn hoạt động ổn định không."),

                Meta("0x000000EA", "bsod", "gpu", "bad",
                    "THREAD_STUCK_IN_DEVICE_DRIVER — Luồng đồ họa bị kẹt vòng lặp vô hạn trong driver VGA",
                    "Một luồng xử lý của driver màn hình chờ phần cứng GPU chuyển sang trạng thái nhàn rỗi trong vòng lặp spin-wait quá lâu (bao gồm cả biến thể minidump 0x100000EA).",
                    "Gỡ sạch driver card màn hình bằng DDU và cài bản WHQL mới, cập nhật BIOS, tắt ép xung GPU và kiểm tra nhiệt độ VGA."),

                Meta("0x000000B4", "bsod", "gpu", "bad",
                    "VIDEO_DRIVER_INIT_FAILURE — Không thể nạp driver hiển thị để vào giao diện đồ họa Windows",
                    "Windows thất bại khi khởi tạo driver card màn hình lúc boot vào màn hình đăng nhập (do driver VGA bị hỏng nặng, xung đột hai bản driver cũ-mới hoặc chip VGA rời bị lỗi phần cứng).",
                    "Khởi động vào chế độ Safe Mode (dùng Basic Display Driver), chạy DDU gỡ sạch hoàn toàn driver VGA cũ rồi khởi động lại cài bản driver chuẩn."),

                Meta("0x00000187", "bsod", "gpu", "bad",
                    "VIDEO_DPC_WATCHDOG_FAILURE — Tác vụ ngắt DPC của driver Card đồ họa chạy quá thời gian",
                    "Hàm xử lý ngắt trễ (DPC) thuộc trình điều khiển hiển thị giữ CPU ở mức DISPATCH_LEVEL quá lâu gây đơ cứng hình ảnh và âm thanh.",
                    "Cài sạch driver VGA bằng DDU, cập nhật driver âm thanh HDMI/DisplayPort đi kèm VGA và kiểm tra nhiệt độ GPU."),

                Meta("0x000001E4", "bsod", "gpu", "bad",
                    "VIDEO_DXGKRNL_SYSMM_FATAL_ERROR — Lỗi trình quản lý bộ nhớ hệ thống của nhân đồ họa DirectX",
                    "Thành phần System Memory Manager trong dxgkrnl.sys phát hiện lỗi ánh xạ IOMMU hoặc trang RAM chia sẻ cho GPU (Shared System Memory) bị hỏng.",
                    "Cập nhật driver iGPU/dGPU, cập nhật BIOS, chạy Test RAM (vì iGPU dùng trực tiếp RAM hệ thống làm VRAM)."),

                Meta("0x0000019C", "bsod", "gpu", "bad",
                    "WIN32K_POWER_WATCHDOG_TIMEOUT — Win32k treo quá hạn khi bật/tắt nguồn màn hình hiển thị",
                    "Theo Microsoft: hệ thống con đồ họa win32k.sys không hoàn tất lệnh bật sáng màn hình đúng thời gian quy định khi thức dậy từ Modern Standby/Sleep, gập mở nắp laptop hoặc cắm rút màn hình rời.",
                    "1) Cập nhật cả hai driver iGPU (Intel/AMD) và dGPU (NVIDIA/AMD); 2) Cập nhật BIOS hệ thống; 3) Tắt tính năng Fast Startup trong Control Panel → Power Options."),

                Meta("0x00000164", "bsod", "gpu", "bad",
                    "WIN32K_CRITICAL_FAILURE — Lỗi nghiêm trọng không thể phục hồi trong nhân đồ họa Win32k",
                    "Hệ thống con quản lý cửa sổ và vẽ giao diện hạt nhân (win32k.sys / win32kbase.sys / win32kfull.sys) gặp lỗi trạng thái nội bộ do xung đột driver hiển thị hoặc hỏng tệp hệ thống.",
                    "Chạy lệnh 'DISM /Online /Cleanup-Image /RestoreHealth' và 'sfc /scannow', đồng thời cập nhật driver Card đồ họa."),

                Meta("0x00000197", "bsod", "gpu", "bad",
                    "WIN32K_SECURITY_FAILURE — Phát hiện vi phạm kiểm tra bảo mật trong nhân đồ họa Win32k",
                    "Cơ chế kiểm tra bảo mật của win32k.sys phát hiện cấu trúc dữ liệu giao diện đồ họa mức nhân bị ghi đè hoặc tham chiếu sai quyền.",
                    "Cập nhật đầy đủ bản vá bảo mật Windows Update, chạy SFC / DISM sửa file hệ thống và cập nhật driver VGA."),

                Meta("0x000001A2", "bsod", "gpu", "bad",
                    "WIN32K_CALLOUT_WATCHDOG_BUGCHECK — Lời gọi hàm đồ họa Win32k bị treo quá thời gian Watchdog",
                    "Một luồng gọi vào win32k.sys (thường chờ khóa đồng bộ với driver hiển thị dxgkrnl) bị kẹt không trả kết quả quá giới hạn thời gian cho phép.",
                    "Gỡ sạch và cài lại driver VGA ổn định bằng DDU, gỡ các phần mềm can thiệp/hook giao diện màn hình hoặc phần mềm điều khiển màn hình ảo."),

                Meta("0x000001A8", "bsod", "gpu", "warn",
                    "VIDEO_DXGKRNL_BLACK_SCREEN_LIVEDUMP — Đen màn hình do lỗi xuất hình DirectX (LiveDump 0x1A8)",
                    "DirectX ghi nhận sự cố màn hình tối đen bất thường khi chuyển độ phân giải, tần số quét (Hz), bật HDR hoặc đánh thức màn hình từ chế độ tiết kiệm điện.",
                    "Cập nhật driver đồ họa iGPU/dGPU, kiểm tra cáp xuất hình (DisplayPort/HDMI/cáp eDP màn laptop) và thử tắt HDR hoặc hạ tần số quét để đối chiếu."),

                Meta("0x000001B8", "bsod", "gpu", "warn",
                    "VIDEO_MINIPORT_BLACK_SCREEN_LIVEDUMP — Driver màn hình không xuất tín hiệu lên tấm nền (LiveDump 0x1B8)",
                    "Driver miniport của card đồ họa không hoàn tất quá trình kích hoạt hiển thị khiến màn hình đen dù máy và âm thanh vẫn đang chạy.",
                    "Cài lại driver VGA chuẩn WHQL bằng DDU, cập nhật BIOS và kiểm tra kết nối cáp màn hình."),

                // ================= 3. Ổ CỨNG (SSD / NVME / HDD / NTFS / REGISTRY / BOOT) =================
                Meta("0x0000007A", "bsod", "disk", "bad",
                    "KERNEL_DATA_INPAGE_ERROR — Không đọc được trang dữ liệu nhân từ ổ cứng / Pagefile",
                    "Windows nạp trang dữ liệu từ pagefile.sys trên ổ đĩa vào RAM nhưng gặp lỗi I/O. Giải mã chính xác tham số P2 theo Microsoft: 0xC000009C (STATUS_DEVICE_DATA_ERROR) hoặc 0xC000016A = ổ cứng bị Bad Sector / lỗi ô nhớ NAND vật lý; 0xC000009D (STATUS_DEVICE_NOT_CONNECTED) hoặc 0xC000000E (STATUS_NO_SUCH_DEVICE) = ổ cứng bị rớt kết nối, lỏng khe M.2 hoặc cáp SATA; 0xC0000185 (STATUS_IO_DEVICE_ERROR) = lỗi đường truyền phần cứng I/O; 0xC0000483 = lỗi hỏng dữ liệu thiết bị lưu trữ.",
                    "1) SAO LƯU DỮ LIỆU QUAN TRỌNG NGAY nếu ổ báo Bad; 2) Mở tab Thông số → Lưu trữ kiểm tra S.M.A.R.T (Media and Data Integrity Errors / Reallocated Sectors / Critical Warning); 3) Tắt máy tháo vệ sinh cắm chặt lại khe SSD M.2 hoặc thay cáp SATA mới; 4) Chạy 'chkdsk C: /f /r'."),

                Meta("0x00000077", "bsod", "disk", "bad",
                    "KERNEL_STACK_INPAGE_ERROR — Không nạp được ngăn xếp Kernel từ file phân trang ổ cứng",
                    "Tương tự mã 0x7A: Windows không thể đọc trang ngăn xếp của nhân từ pagefile trên ổ đĩa hệ thống (xem mã NTSTATUS ở tham số P1/P2: 0xC000009C/0xC000016A = Bad Sector; 0xC000009D/0xC000000E = ổ cứng rớt khỏi bus; 0xC0000185 = lỗi cáp/giao tiếp I/O).",
                    "Kiểm tra ngay S.M.A.R.T ổ cứng hệ thống, tháo vệ sinh gắn chặt lại SSD M.2 / cáp SATA và sao lưu dữ liệu trước khi quét sửa ổ."),

                Meta("0x0000007B", "bsod", "disk", "bad",
                    "INACCESSIBLE_BOOT_DEVICE — Nhân Windows không thể truy cập ổ đĩa khởi động C:",
                    "Bootloader đã nạp nhân Windows nhưng nhân không đọc được phân vùng hệ thống. 4 nguyên nhân thực tế phổ biến nhất: (1) BIOS bị đổi chế độ lưu trữ Intel VMD / RST ↔ AHCI (sau khi reset/cập nhật BIOS hoặc hết pin CMOS); (2) Thiếu driver Intel VMD / RAID / NVMe sau khi clone ổ hoặc thay mainboard; (3) Hỏng cấu trúc phân vùng Boot/BCD; (4) SSD bị lỗi phần cứng.",
                    "1) Vào BIOS tìm mục Intel VMD Controller / SATA Mode: thử đảo trạng thái (Bật ↔ Tắt VMD, hoặc AHCI ↔ RAID/RST) rồi lưu lại xem vào thẳng Win được không; 2) Kiểm tra trong BIOS có nhận đúng tên SSD không; 3) Nếu vừa đổi main/clone ổ, vào Safe Mode để Windows tự nhận lại driver AHCI/NVMe chuẩn."),

                Meta("0x000000ED", "bsod", "disk", "bad",
                    "UNMOUNTABLE_BOOT_VOLUME — Không thể gắn kết (Mount) phân vùng khởi động Windows",
                    "Trình điều khiển hệ thống tệp không thể gắn kết phân vùng chứa Windows do hỏng nặng bảng quản lý tệp NTFS ($MFT / $LogFile) sau khi sập nguồn mất điện đột ngột, hoặc do ổ SSD/HDD bị Bad Sector vùng đầu ổ.",
                    "1) Khởi động từ USB WinPE / WinRE, kiểm tra sức khỏe S.M.A.R.T ổ cứng trước tiên (nếu ổ sắp chết cần chép cứu dữ liệu trước khi chạy chkdsk!); 2) Nếu S.M.A.R.T ổ còn tốt, mở CMD chạy 'chkdsk C: /f /r' để sửa lỗi bảng tệp NTFS."),

                Meta("0x000000EF", "bsod", "disk", "bad",
                    "CRITICAL_PROCESS_DIED — Tiến trình sống còn của Windows (csrss / smss / wininit / svchost) bị sập",
                    "Một tiến trình hệ thống tối quan trọng dừng hoạt động đột ngột khiến Windows buộc dừng máy. Nguyên nhân hàng đầu: ổ SSD hệ thống bị treo I/O hoặc rớt kết nối tích tắc khiến tiến trình lõi gặp lỗi In-Page Error, hỏng tệp hệ thống Windows sau khi tắt nóng/cập nhật lỗi, hoặc lỗi RAM.",
                    "1) Mở CMD Admin chạy 'DISM /Online /Cleanup-Image /RestoreHealth' rồi 'sfc /scannow'; 2) Kiểm tra S.M.A.R.T, nhiệt độ và khe cắm SSD M.2 hệ thống (xem có kèm sự kiện volmgr 161 hoặc stornvme 129 không); 3) Chạy Test RAM."),

                Meta("0x000000F4", "bsod", "disk", "bad",
                    "CRITICAL_OBJECT_TERMINATION — Ngắt đột ngột đối tượng/tiến trình cốt lõi (Dấu hiệu rớt SSD C:)",
                    "Một tiến trình hoặc luồng thiết yếu đối với sự sống còn của Windows (wininit.exe / csrss.exe) bị chấm dứt. Trong thực tế kỹ thuật, 0xF4 xảy ra khi đang dùng máy bình thường là triệu chứng kinh điển của ổ SSD M.2/SATA bị rớt kết nối khi nóng lên, lỏng chân cắm hoặc lỗi firmware SSD.",
                    "Tháo vệ sinh và cắm chặt lại SSD M.2 / cáp nguồn & cáp dữ liệu SATA, theo dõi nhiệt độ SSD khi tải nặng, cập nhật firmware SSD và kiểm tra S.M.A.R.T."),

                Meta("0x00000154", "bsod", "disk", "bad",
                    "UNEXPECTED_STORE_EXCEPTION — Ngoại lệ bất ngờ ở trình quản lý nén bộ nhớ & lưu trữ (Store)",
                    "Thành phần quản lý bộ nhớ nén (smkm) và hoán đổi trang dữ liệu gặp ngoại lệ (thường là lỗi đọc I/O 0xC0000006 từ ổ đĩa hệ thống khi SSD bị treo/rớt kết nối, hoặc lỗi giải nén do thanh RAM bị lỗi ô nhớ).",
                    "1) Kiểm tra S.M.A.R.T ổ cứng hệ thống (chú ý Media Errors, Critical Warning & Unsafe Shutdowns) và vệ sinh cắm lại khe M.2; 2) Cập nhật firmware SSD + driver lưu trữ (Intel RST/AMD Chipset); 3) Tắt tạm Fast Startup và chạy Test RAM."),

                Meta("0x000001C7", "bsod", "disk", "bad",
                    "STORE_DATA_STRUCTURE_CORRUPTION — Sai lệch dữ liệu trong bộ đệm nén bộ nhớ (Memory Store)",
                    "Một trang dữ liệu trong vùng bộ nhớ nén của Windows bị hỏng nội dung hoặc sai mã kiểm tra toàn vẹn (P1=0x0: hỏng khối trang nén trong RAM vật lý; P1=0x1/0x2: lỗi dữ liệu đọc về từ pagefile trên ổ đĩa).",
                    "1) Ưu tiên số 1: tắt XMP/EXPO và chạy Test RAM kỹ để tìm thanh RAM bị lỗi bit; 2) Kiểm tra S.M.A.R.T ổ cứng chứa pagefile.sys và chạy 'sfc /scannow'."),

                Meta("0x00000024", "bsod", "disk", "bad",
                    "NTFS_FILE_SYSTEM — Lỗi nghiêm trọng trình điều khiển hệ thống tệp NTFS (ntfs.sys)",
                    "Driver ntfs.sys gặp ngoại lệ khi đọc/ghi siêu dữ liệu phân vùng NTFS do cấu trúc tệp trên đĩa bị hỏng (sập nguồn khi đang ghi), ổ đĩa có Bad Sector hoặc bộ đệm tệp trên RAM bị lỗi.",
                    "1) Kiểm tra S.M.A.R.T tất cả các ổ cứng đang gắn trên máy (cả ổ phụ D:/E: lẫn USB/ổ cứng rời); 2) Mở CMD Admin chạy 'chkdsk C: /f' (và các phân vùng NTFS khác) để sửa cấu trúc tệp."),

                Meta("0x00000023", "bsod", "disk", "bad",
                    "FAT_FILE_SYSTEM — Lỗi trình điều khiển hệ thống tệp FAT32 / exFAT (fastfat.sys)",
                    "Phân vùng định dạng FAT32 (phân vùng khởi động hệ thống EFI 100MB, hoặc USB / thẻ nhớ SD đang cắm vào máy) bị hỏng bảng FAT.",
                    "Rút thử tất cả USB, thẻ nhớ SD hoặc thiết bị lưu trữ ngoài đang cắm; nếu vẫn lỗi lúc khởi động thì dùng WinPE kiểm tra sửa lỗi phân vùng EFI."),

                Meta("0x00000022", "bsod", "disk", "bad",
                    "FILE_SYSTEM — Lỗi nội bộ tầng nhận diện và điều phối hệ thống tệp",
                    "Một trình điều khiển hệ thống tệp hoặc bộ lọc tệp (File System Filter như Antivirus/Backup) gặp lỗi cấu trúc dữ liệu nội bộ.",
                    "Chạy 'chkdsk C: /f', kiểm tra S.M.A.R.T ổ cứng và gỡ thử phần mềm diệt virus hoặc phần mềm sao lưu ổ đĩa bên thứ 3."),

                Meta("0x000000F5", "bsod", "disk", "bad",
                    "FLTMGR_FILE_SYSTEM — Lỗi trình quản lý bộ lọc hệ thống tệp (fltmgr.sys)",
                    "Filter Manager của Windows gặp lỗi không phục hồi được do một minifilter driver (phần mềm diệt virus, chống mã độc tống tiền, đồng bộ đám mây OneDrive/Google Drive hoặc phần mềm đóng băng ổ cứng) truyền dữ liệu lỗi.",
                    "Gỡ hoặc cập nhật phần mềm diệt virus, phần mềm đóng băng máy (Deep Freeze) hoặc công cụ đồng bộ/mã hóa tệp bên thứ 3; chạy 'sfc /scannow'."),

                Meta("0x00000149", "bsod", "disk", "bad",
                    "REFS_FILE_SYSTEM — Lỗi hệ thống tệp Resilient File System (ReFS / Dev Drive)",
                    "Phân vùng định dạng chuẩn ReFS (hoặc ổ Dev Drive trên Windows 11) bị hỏng cấu trúc siêu dữ liệu hoặc ổ cứng chứa phân vùng ReFS gặp lỗi I/O vật lý.",
                    "Kiểm tra S.M.A.R.T và kết nối vật lý của ổ cứng chứa phân vùng ReFS/Dev Drive, cập nhật Windows lên bản vá mới nhất."),

                Meta("0x000000F0", "bsod", "disk", "bad",
                    "STORAGE_MINIPORT_ERROR — Lỗi trình điều khiển cổng lưu trữ Miniport (NVMe / AHCI / RAID)",
                    "Một gói lệnh lưu trữ (Storage Request Block - SRB) bị kẹt hoặc báo lỗi nghiêm trọng trong driver miniport ổ cứng (stornvme.sys, storahci.sys, iaStorVD.sys).",
                    "Cập nhật driver lưu trữ (Intel RST/VMD hoặc AMD Chipset), cập nhật firmware SSD và kiểm tra khe cắm M.2 / S.M.A.R.T ổ cứng."),

                Meta("0x0000015A", "bsod", "disk", "warn",
                    "SDBUS_INTERNAL_ERROR — Lỗi phần cứng đầu đọc thẻ nhớ SD / khe eMMC",
                    "Bus giao tiếp thẻ nhớ SD hoặc bộ nhớ hàn chết eMMC gặp lỗi phần cứng không thể phục hồi.",
                    "Lấy thẻ nhớ SD/microSD ra khỏi khe đọc thẻ trên laptop, vệ sinh khe thẻ và cập nhật driver Card Reader (Realtek/Genesys)."),

                Meta("0x00000051", "bsod", "disk", "bad",
                    "REGISTRY_ERROR — Lỗi nghiêm trọng khi đọc/ghi cơ sở dữ liệu Registry cốt lõi",
                    "Trình quản lý cấu hình (Configuration Manager) không thể đọc hoặc ghi tệp Registry Hive (SYSTEM / SOFTWARE) do lỗi I/O ổ cứng (Bad Sector / rớt SSD) hoặc hỏng cấu trúc Hive sau khi mất điện đột ngột.",
                    "1) Kiểm tra ngay sức khỏe S.M.A.R.T ổ cứng; 2) Vào WinRE chạy 'chkdsk C: /f' và dùng System Restore khôi phục về điểm khôi phục trước đó."),

                Meta("0x00000074", "bsod", "disk", "bad",
                    "BAD_SYSTEM_CONFIG_INFO — Sai lệch cấu hình khởi động BCD hoặc hỏng tệp Registry SYSTEM",
                    "Hai nguyên nhân thực tế chiếm 95%: (1) Người dùng mở msconfig → Boot → Advanced options tích nhầm giới hạn 'Number of processors' hoặc 'Maximum memory' quá thấp; (2) Tệp C:\\Windows\\System32\\config\\SYSTEM bị hỏng sau khi sập nguồn.",
                    "1) Vào WinRE → Command Prompt gõ lần lượt 2 lệnh: 'bcdedit /deletevalue {default} numproc' và 'bcdedit /deletevalue {default} truncatememory' rồi khởi động lại; 2) Nếu vẫn lỗi, dùng System Restore trong WinRE hoặc kiểm tra ổ cứng."),

                Meta("0x00000073", "bsod", "disk", "bad",
                    "CONFIG_LIST_FAILED — Không thể nạp cây cấu hình Registry gốc lúc khởi động Windows",
                    "Một trong các tệp Registry cốt lõi (SYSTEM, HARDWARE, SAM, SECURITY, SOFTWARE) bị thiếu, hỏng hoặc ổ đĩa khởi động hết sạch dung lượng/lỗi đọc.",
                    "Khởi động vào WinRE thử System Restore / Startup Repair, chạy 'chkdsk C: /f' và kiểm tra S.M.A.R.T ổ cứng."),

                Meta("0x00000067", "bsod", "disk", "bad",
                    "CONFIG_INITIALIZATION_FAILED — Khởi tạo hệ thống cấu hình Registry thất bại",
                    "Nhân Windows không cấp phát đủ bộ nhớ hoặc không đọc được dữ liệu khởi tạo hệ thống Registry trong giai đoạn boot.",
                    "Kiểm tra RAM, kiểm tra ổ cứng hệ thống và chạy sửa lỗi khởi động từ USB cài Windows."),

                Meta("0x0000005A", "bsod", "disk", "bad",
                    "CRITICAL_SERVICE_FAILED — Một dịch vụ hoặc driver khởi động cốt lõi nạp thất bại",
                    "Windows không thể khởi chạy một boot-start driver hoặc dịch vụ hệ thống bắt buộc (thường do file .sys bị hỏng sau bản cập nhật gián đoạn, tắt chữ ký số sai hoặc hỏng ổ cứng).",
                    "Vào WinRE chọn Startup Repair hoặc Uninstall Updates (gỡ bản cập nhật gần nhất), hoặc mở CMD chạy 'sfc /scannow /offbootdir=C:\\ /offwindir=C:\\Windows'."),

                Meta("0x0000006B", "bsod", "disk", "bad",
                    "PROCESS1_INITIALIZATION_FAILED — Khởi tạo tiến trình phiên hệ thống đầu tiên (smss.exe) thất bại",
                    "Giai đoạn chuyển giao khởi tạo nhân sang Session Manager thất bại do hỏng tệp hệ thống cốt lõi (ntdll.dll, smss.exe, bootcat.cache) hoặc ổ cứng hệ thống lỗi đọc.",
                    "Vào WinRE Command Prompt xóa thử tệp C:\\Windows\\System32\\codeintegrity\\bootcat.cache, chạy 'chkdsk C: /f' và 'sfc /scannow /offbootdir=C:\\ /offwindir=C:\\Windows'."),

                Meta("0x0000006F", "bsod", "disk", "bad",
                    "SESSION3_INITIALIZATION_FAILED — Khởi tạo phiên làm việc Windows lúc mở máy thất bại",
                    "Hệ thống không thể hoàn tất khởi tạo môi trường phiên hệ điều hành do thiếu/hỏng thư viện hệ thống hoặc xung đột phần mềm bảo mật cấp thấp.",
                    "Dùng WinRE chạy System Restore hoặc SFC offline để khôi phục tệp hệ thống Windows."),

                Meta("0xC000021A", "bsod", "disk", "bad",
                    "WINLOGON_FATAL_ERROR — Tiến trình hệ thống đăng nhập (winlogon.exe / csrss.exe) bị dừng đột ngột",
                    "Hệ thống con chế độ người dùng (User-mode subsystem) thoát bất ngờ khiến Windows không thể vào màn hình Desktop. Thường do hỏng tệp hệ thống Windows, bản cập nhật dở dang, sai chữ ký số driver hoặc lỗi ổ cứng.",
                    "1) Vào WinRE gỡ bản cập nhật chất lượng (Uninstall latest quality update) hoặc dùng System Restore; 2) Mở CMD trong WinRE chạy SFC & DISM sửa tệp hệ thống; 3) Thử bật 'Disable Driver Signature Enforcement' trong Startup Settings để vào Win gỡ driver lỗi."),

                Meta("0xC0000221", "bsod", "disk", "bad",
                    "STATUS_IMAGE_CHECKSUM_MISMATCH — Sai mã kiểm tra toàn vẹn tệp hệ thống (.dll / .sys)",
                    "Header checksum của một tệp thực thi hệ thống hoặc driver không khớp dữ liệu thực tế — do tệp trên ổ cứng bị lỗi/Bad Sector hoặc bị lật bit trong lúc nạp từ ổ đĩa lên thanh RAM.",
                    "1) Ghi lại tên tệp .dll/.sys hiển thị trên màn hình lỗi; 2) Chạy Test RAM và kiểm tra S.M.A.R.T ổ cứng; 3) Dùng WinRE chạy SFC / DISM để chép đè lại tệp hệ thống sạch."),

                Meta("0xC0000225", "bsod", "disk", "bad",
                    "STATUS_NOT_FOUND (Boot BCD Error) — Không tìm thấy tệp nạp khởi động Windows (winload.efi)",
                    "Cơ sở dữ liệu cấu hình khởi động BCD trên phân vùng EFI bị mất, hỏng hoặc trỏ sai GUID phân vùng sau khi chia lại ổ đĩa, ghost/clone ổ hoặc thay SSD.",
                    "Boot vào USB WinPE / bộ cài Windows, gán ký tự S: cho phân vùng EFI (FAT32 100MB) rồi chạy lệnh: 'bcdboot C:\\Windows /s S: /f UEFI' để tạo lại bộ nạp khởi động chuẩn."),

                Meta("0xC000000F", "bsod", "disk", "bad",
                    "STATUS_NO_SUCH_FILE (Boot Error) — Thiết bị hoặc tệp BCD khởi động không truy cập được",
                    "Windows Boot Manager không tìm thấy thiết bị/tệp BCD cần thiết để khởi động do lỏng khe SSD, sai thứ tự Boot UEFI trong BIOS hoặc mất phân vùng EFI.",
                    "Kiểm tra trong BIOS đã nhận SSD chứa Windows chưa; nếu còn nhận ổ, dùng USB WinPE chạy lệnh 'bcdboot C:\\Windows' nạp lại vùng khởi động."),

                Meta("0xC0000098", "bsod", "disk", "bad",
                    "STATUS_FILE_INVALID (Boot BCD Error) — Tệp cấu hình khởi động BCD trống hoặc bị hỏng cấu trúc",
                    "Tệp \\Boot\\BCD hoặc winload.efi trên phân vùng EFI bị hỏng nội dung không chứa mục nạp hệ điều hành hợp lệ (hay gặp sau khi clone ổ bằng công cụ cũ hoặc sập nguồn lúc Windows Update).",
                    "Dùng USB cài Windows / WinPE mở CMD, định dạng hoặc sửa phân vùng EFI rồi chạy 'bcdboot C:\\Windows /s S: /f UEFI'."),

                Meta("0xC0000001", "bsod", "disk", "bad",
                    "STATUS_UNSUCCESSFUL (Boot Recovery) — Quá trình khởi động thiết bị/hệ thống thất bại",
                    "Lỗi khởi động tổng quát trên màn hình xanh Recovery do hỏng dữ liệu BCD, driver khởi động bị treo hoặc hỏng tệp Registry/hệ thống sau khi mất điện.",
                    "Vào WinRE thử Startup Repair / Safe Mode, gỡ phần mềm hoặc bản cập nhật vừa cài, chạy 'chkdsk C: /f' và 'sfc /scannow'."),

                Meta("0xC0000034", "bsod", "disk", "bad",
                    "STATUS_OBJECT_NAME_NOT_FOUND (Boot BCD) — Thiếu đối tượng cấu hình trong tệp khởi động BCD",
                    "Phân vùng EFI thiếu tệp cấu hình BCD hoặc mục định danh phân vùng Windows trong BCD bị xóa mất.",
                    "Khởi động vào USB cài Windows / WinPE mở CMD và chạy lệnh 'bcdboot C:\\Windows /f UEFI' để tái tạo toàn bộ tệp Boot."),

                Meta("0xC000014C", "bsod", "disk", "bad",
                    "STATUS_REGISTRY_CORRUPT (Boot Error) — Tệp cấu hình Registry hệ thống bị hỏng nặng không thể mở máy",
                    "Tệp \\Windows\\System32\\config\\SYSTEM hoặc SOFTWARE bị hỏng cấu trúc nhị phân khiến Windows dừng ngay tại màn hình nạp khởi động.",
                    "Kiểm tra S.M.A.R.T ổ cứng bằng USB WinPE trước tiên, chạy 'chkdsk C: /f', thử khôi phục bằng System Restore trong WinRE hoặc cài lại Windows nếu Hive không còn bản sao."),

                Meta("0xC0000218", "bsod", "disk", "bad",
                    "STATUS_CANNOT_LOAD_REGISTRY_FILE — Không thể nạp tệp Registry Hive do lỗi đọc ổ cứng",
                    "Trình nạp khởi động hoặc nhân không đọc được tệp nhánh Registry thiết yếu từ ổ đĩa hệ thống (thường do Bad Sector đúng vị trí thư mục System32\\config).",
                    "Dùng USB WinPE kiểm tra S.M.A.R.T ổ cứng ngay lập tức, sao lưu dữ liệu quan trọng rồi chạy chkdsk / khôi phục hệ điều hành."),

                Meta("0xC0000185", "bsod", "disk", "bad",
                    "STATUS_IO_DEVICE_ERROR (Boot I/O) — Lỗi giao tiếp phần cứng I/O với ổ cứng khởi động",
                    "Bo mạch chủ gặp lỗi truyền nhận tín hiệu vật lý với ổ SSD/HDD chứa hệ điều hành ngay lúc mở máy (lỏng khe M.2, lỏng cáp SATA hoặc lỗi controller ổ cứng).",
                    "Tắt nguồn, tháo ổ SSD M.2 / cáp SATA vệ sinh sạch chân tiếp xúc và gắn chặt lại; kiểm tra sức khỏe S.M.A.R.T ổ cứng bằng USB WinPE."),

                // ================= 4. NGUỒN ĐIỆN / SLEEP / ACPI / MODERN STANDBY =================
                Meta("0x0000009F", "bsod", "power", "bad",
                    "DRIVER_POWER_STATE_FAILURE — Thiết bị bị treo khi chuyển trạng thái Sleep / Hibernate / Tắt máy",
                    "Một driver không hoàn tất gói lệnh nguồn (IRP_MJ_POWER) đúng hạn. Giải mã P1 theo Microsoft: P1=0x3 (một thiết bị giữ chặn Power IRP quá lâu khi vào/ra Sleep hoặc Shutdown — phổ biến nhất); P1=0x4 (quá hạn chờ khóa đồng bộ Plug-and-Play); P1=0x5 / 0x6 (thiết bị treo khi chuyển nguồn Directed Power Fx trong Modern Standby). Trên Laptop thủ phạm hàng đầu là driver Card VGA rời, Wi-Fi, Intel MEI / AMD PSP hoặc USB Hub/Dock.",
                    "1) Cập nhật bộ driver Chipset, Intel Management Engine (MEI) / AMD PSP, Card Wi-Fi và cả 2 driver iGPU + dGPU từ hãng máy; 2) Cập nhật BIOS mới nhất; 3) Tắt Fast Startup và tắt thử 'USB Selective Suspend' + 'PCI Express Link State Power Management' trong Power Options."),

                Meta("0x000000A0", "bsod", "power", "bad",
                    "INTERNAL_POWER_ERROR — Lỗi nội bộ trình quản lý nguồn điện / Ngủ đông (Hibernate)",
                    "Trình quản lý nguồn gặp lỗi nghiêm trọng (thường khi đọc/ghi tệp ngủ đông hiberfil.sys do dung lượng file nén quá nhỏ, ổ SSD gặp lỗi I/O khi resume, hoặc bảng nguồn ACPI của BIOS trả dữ liệu mâu thuẫn).",
                    "1) Mở CMD quyền Admin chạy 'powercfg /h off' sau đó chạy 'powercfg /h /type full' (hoặc để tắt hẳn Hibernate/Fast Startup nếu không dùng); 2) Đảm bảo ổ C: còn trống trên 20GB, kiểm tra S.M.A.R.T SSD và cập nhật BIOS."),

                Meta("0x000000A5", "bsod", "power", "bad",
                    "ACPI_BIOS_ERROR — Bảng điều khiển nguồn & phần cứng ACPI của BIOS không tuân chuẩn Windows",
                    "Firmware BIOS/UEFI trên bo mạch chủ có lỗi mã AML trong bảng ACPI hoặc thiết lập BIOS xung đột với trình điều khiển ACPI.sys của hệ điều hành.",
                    "Nạp (Flash) bản BIOS mới nhất từ trang chủ hãng sản xuất mainboard/laptop và chọn 'Load Optimized Defaults' trong BIOS."),

                Meta("0x000000A3", "bsod", "power", "bad",
                    "ACPI_DRIVER_INTERNAL — Xung đột nội bộ trong trình điều khiển nguồn và nhiệt ACPI (acpi.sys)",
                    "Driver ACPI phát hiện trạng thái không nhất quán khi giao tiếp với Embedded Controller (EC) hoặc bảng thiết bị nguồn của BIOS.",
                    "Cập nhật BIOS + EC Firmware mới nhất của hãng máy và cài đặt đầy đủ gói driver Chipset/ATK/System Interface của nhà sản xuất."),

                Meta("0x0000014F", "bsod", "power", "bad",
                    "PDC_WATCHDOG_TIMEOUT — Treo máy khi chuyển tiếp chế độ ngủ chờ hiện đại Modern Standby (S0ix)",
                    "Power Dependency Coordinator (pdc.sys) hết thời gian chờ vì một thành phần mạng/âm thanh/lưu trữ không hoàn tất bước chuyển pha năng lượng thấp S0 Low Power Idle trên laptop đời mới.",
                    "Cập nhật BIOS, firmware SSD NVMe, driver Wi-Fi/Bluetooth, Audio (Intel Smart Sound / Realtek) và bộ driver Intel Serial IO / AMD Chipset."),

                Meta("0x0000015F", "bsod", "power", "warn",
                    "CONNECTED_STANDBY_WATCHDOG_TIMEOUT_LIVEDUMP — Kẹt tiến trình ngăn máy vào ngủ sâu Modern Standby (LiveDump 0x15F)",
                    "Theo Microsoft: hệ thống tạo Live Dump vì một driver hoặc thiết bị giữ khóa nguồn (Power Veto) không cho CPU hạ xuống trạng thái tiết kiệm điện sâu DRIPS khi gập nắp máy (gây nóng máy và tụt sạch pin trong balo).",
                    "Chạy lệnh 'powercfg /sleepstudy' hoặc 'powercfg /requests' trong CMD Admin để xem thiết bị nào giữ thức máy; cập nhật BIOS, driver Wi-Fi/Bluetooth/VGA và tắt đánh thức qua mạng LAN/USB."),

                Meta("0x000001C8", "bsod", "power", "warn",
                    "MANUALLY_INITIATED_POWER_BUTTON_HOLD — Nhấn giữ nút nguồn 7–10 giây khi máy đang bị đơ treo",
                    "Người dùng giữ lì nút nguồn phần cứng để buộc tắt máy khi hệ thống bị treo cứng, và firmware kích hoạt ghi nhận Bug Check 0x1C8 nhằm lưu lại trạng thái luồng đang bị kẹt để chẩn đoán.",
                    "Đây là thao tác tắt máy cưỡng bức do máy bị đơ trước đó: hãy kiểm tra sự kiện Treo VGA (4101/LKE 141), Treo SSD (Event 129/153) hoặc lỗi Modern Standby ngay trước thời điểm giữ nút nguồn."),

                Meta("0x000000F3", "bsod", "power", "warn",
                    "DISORDERLY_SHUTDOWN — Không thể tắt máy an toàn do cạn kiệt hoàn toàn bộ nhớ trống",
                    "Trong quá trình Shut Down, Windows không còn đủ trang RAM/Pagefile trống để các driver lưu dữ liệu đệm xuống ổ đĩa.",
                    "Bật lại bộ nhớ ảo Pagefile ở chế độ tự động (System Managed) trên ổ C:, kiểm tra dung lượng trống ổ C: và kiểm tra các phần mềm/driver rò rỉ RAM."),

                // ================= 5. NHÂN WINDOWS / DRIVER XUNG ĐỘT / BẢO MẬT VBS / USB / MẠNG =================
                Meta("0x000000D1", "bsod", "bsod", "bad",
                    "DRIVER_IRQL_NOT_LESS_OR_EQUAL — Driver bên thứ 3 truy cập bộ nhớ sai mức ưu tiên ngắt IRQL",
                    "Một driver thiết bị cố truy cập vùng nhớ phân trang (hoặc con trỏ NULL) khi đang chạy ở mức ngắt cao DISPATCH_LEVEL trở lên. Tham số P4 là địa chỉ lệnh của chính driver gây lỗi (rất hay chỉ thẳng tên file như Netwtw10.sys, rtwlane.sys, nvlddmkm.sys, iaStorAC.sys, vgk.sys, kbdclass.sys...).",
                    "1) Xem tên module .sys đi kèm sự kiện hoặc trong tệp Minidump để cập nhật / gỡ sạch đúng driver đó; 2) Thường gặp nhất ở driver Wi-Fi/LAN, VGA, phần mềm VPN, tường lửa/Antivirus bên thứ 3 và Anti-Cheat game."),

                Meta("0x0000000A", "bsod", "bsod", "bad",
                    "IRQL_NOT_LESS_OR_EQUAL — Nhân Windows / Driver truy cập địa chỉ bộ nhớ sai quyền ở IRQL cao",
                    "Tương tự 0xD1 nhưng phát hiện trực tiếp trong hàm nhân (ntoskrnl.exe). Nếu tái diễn kèm tên driver cụ thể → lỗi driver; nếu chỉ báo ntoskrnl.exe với địa chỉ P1 ngẫu nhiên mỗi lần sập → nguyên nhân hàng đầu là thanh RAM lỗi bit hoặc ép xung CPU/RAM (XMP/Undervolt) không ổn định.",
                    "1) Tắt XMP/EXPO/Undervolt trong BIOS và chạy Test RAM; 2) Cập nhật BIOS, driver Chipset, VGA, Mạng; 3) Gỡ thử phần mềm bảo mật / công cụ ép xung can thiệp nhân vừa cài đặt."),

                Meta("0x00000133", "bsod", "bsod", "bad",
                    "DPC_WATCHDOG_VIOLATION — Tác vụ ngắt trễ DPC chạy quá giới hạn gây đơ cứng toàn máy rồi sập",
                    "Bộ giám sát DPC Watchdog phát hiện CPU bị khóa cứng ở mức ngắt cao không thể chuyển luồng (biểu hiện: chuột đơ đứng im, tiếng rè lặp lại vài giây trước khi xanh màn). Theo Microsoft: P1=0x0 = một hàm DPC đơn lẻ chạy quá thời gian; P1=0x1 = hệ thống bị kẹt liên tục ở DISPATCH_LEVEL (bão ngắt). 3 thủ phạm phổ biến nhất: SSD NVMe/SATA bị treo lệnh I/O, driver Card Wi-Fi/LAN và driver Card VGA.",
                    "1) Kiểm tra tab Nhật ký xem có kèm lỗi 'stornvme / iaStor 129' hoặc 'Disk 153' không → cập nhật firmware SSD và driver lưu trữ; 2) Cập nhật driver Card Wi-Fi/Bluetooth và dùng DDU cài lại driver VGA; 3) Tắt thử 'PCI Express Link State Power Management'."),

                Meta("0x0000003B", "bsod", "bsod", "bad",
                    "SYSTEM_SERVICE_EXCEPTION — Ngoại lệ phát sinh khi thực thi lời gọi dịch vụ hệ thống (System Call)",
                    "Lỗi xảy ra khi luồng chuyển từ chế độ người dùng (User-mode) vào hàm dịch vụ nhân (Kernel-mode). Xem P1: 0xC0000005 = vi phạm truy cập bộ nhớ (Access Violation); 0xC0000096 = lệnh đặc quyền; 0x80000003 = Breakpoint. Rất hay xảy ra tại win32kfull.sys, dxgkrnl.sys (do driver đồ họa), fltmgr.sys (do Antivirus) hoặc do RAM không ổn định.",
                    "1) Dùng DDU cài lại driver VGA chuẩn WHQL; 2) Chạy 'DISM /Online /Cleanup-Image /RestoreHealth' và 'sfc /scannow'; 3) Gỡ thử phần mềm Antivirus/Overlay màn hình bên thứ 3 và chạy Test RAM nếu lỗi biến thiên ngẫu nhiên."),

                Meta("0x0000001E", "bsod", "bsod", "bad",
                    "KMODE_EXCEPTION_NOT_HANDLED — Chương trình mức nhân phát sinh ngoại lệ không có trình bắt lỗi",
                    "Nhân Windows bắt gặp ngoại lệ nghiêm trọng. Giải mã P1: 0xC0000005 (STATUS_ACCESS_VIOLATION — đọc/ghi con trỏ lỗi do driver hoặc RAM lỗi bit); 0xC000001D (STATUS_ILLEGAL_INSTRUCTION — tập lệnh rác do RAM/CPU OC lỗi); 0xC0000096 (Privileged Instruction); 0x80000003 (Breakpoint). Tham số P2 trỏ tới địa chỉ module gây lỗi.",
                    "1) Kiểm tra tên driver (.sys) gây lỗi nếu có để cập nhật/gỡ bỏ (hay gặp ở driver mạng, VGA, ảo hóa Hyper-V/VMware, Anti-Cheat); 2) Reset BIOS mặc định (tắt OC/Undervolt/XMP) và chạy Test RAM."),

                Meta("0x0000007E", "bsod", "bsod", "bad",
                    "SYSTEM_THREAD_EXCEPTION_NOT_HANDLED — Luồng nền hệ thống sập do ngoại lệ (0x7E / 0x1000007E)",
                    "Một System Thread gặp ngoại lệ không được xử lý (P1=0xC0000005: lỗi truy cập bộ nhớ; P2: địa chỉ lệnh trong driver gây ra). Rất phổ biến khi driver Âm thanh, Wi-Fi, USB, VGA hoặc BIOS ACPI không tương thích với bản cập nhật Windows.",
                    "1) Xác định tên file .sys trong chi tiết lỗi/Minidump để cập nhật hoặc gỡ cài đặt driver đó (nếu không vào được Win thì vào Safe Mode gỡ driver vừa cài); 2) Cập nhật BIOS, driver Chipset và kiểm tra dung lượng trống ổ C:."),

                Meta("0x1000007E", "bsod", "bsod", "bad",
                    "SYSTEM_THREAD_EXCEPTION_NOT_HANDLED_M — Biến thể Minidump của lỗi sập luồng nhân hệ thống (0x7E)",
                    "Tương đương trực tiếp mã 0x0000007E: một luồng nền mức nhân gặp ngoại lệ không bắt được (thường là 0xC0000005 Access Violation) bên trong một driver phần cứng.",
                    "Kiểm tra tên module .sys đi kèm để cập nhật/gỡ driver đó (VGA, Wi-Fi, Audio, USB), cập nhật BIOS và chạy Test RAM."),

                Meta("0x0000008E", "bsod", "bsod", "bad",
                    "KERNEL_MODE_EXCEPTION_NOT_HANDLED — Ngoại lệ chế độ nhân (0x8E / 0x1000008E — RAM hoặc Driver)",
                    "Tương tự mã 0x0000001E: ngoại lệ truy cập bộ nhớ hoặc sai tập lệnh trong chế độ nhân, nguyên nhân chủ yếu do thanh RAM bị lỗi ô nhớ hoặc driver hiển thị/phần cứng xung đột.",
                    "Chạy Test RAM kiểm tra từng thanh nhớ, cập nhật driver VGA/Chipset và BIOS."),

                Meta("0x00000139", "bsod", "bsod", "bad",
                    "KERNEL_SECURITY_CHECK_FAILURE — Phát hiện hỏng cấu trúc dữ liệu bảo mật nhân (__fastfail)",
                    "Nhân Windows chủ động dừng khẩn cấp qua lệnh int 29h (__fastfail) khi phát hiện cấu trúc cốt lõi bị hỏng. Giải mã P1 theo Microsoft: P1=0x2 hoặc 0x5/0x25 (ghi tràn bộ đệm Stack Cookie); P1=0x3 (CORRUPT_LIST_ENTRY — hỏng danh sách liên kết kép, phổ biến nhất do driver mạng/âm thanh/bảo mật giải phóng sai); P1=0x6/0xA/0x2F (vi phạm Control Flow Guard do phần mềm hook nhân); P1=0x12 (hỏng Local Heap); P1=0x1D (hỏng cây Red-Black Tree quản lý bộ nhớ — rất hay do RAM lỗi!).",
                    "1) Nếu P1=0x1D hoặc lỗi xảy ra ngẫu nhiên trên nhiều tiến trình: tắt XMP và chạy Test RAM ngay; 2) Nếu P1=0x3: cập nhật driver Mạng, Âm thanh, VGA hoặc gỡ phần mềm Antivirus/VPN/Anti-Cheat vừa cài; 3) Chạy DISM + 'sfc /scannow'."),

                Meta("0x0000010D", "bsod", "bsod", "bad",
                    "WDF_VIOLATION — Lỗi vi phạm khung trình điều khiển thiết bị (Windows Driver Framework)",
                    "Khung WDF (Wdf01000.sys) phát hiện một driver thiết bị truyền handle sai, truy cập bộ nhớ I/O không hợp lệ hoặc kẹt trạng thái nguồn. Rất hay gặp trên Laptop ở các driver: Touchpad I2C, cảm biến vân tay, Camera, Audio, Bluetooth, cổng USB-C hoặc tiện ích phím nóng của hãng (ASUS System Control, Lenovo Vantage, HP Hotkey).",
                    "1) Rút thử các thiết bị cắm cổng USB / Dock Type-C; 2) Mở tab Cài Driver / trang chủ hãng Laptop cập nhật bộ Intel Serial IO / AMD GPIO, Touchpad, Fingerprint, Audio, Bluetooth và System Interface của hãng."),

                Meta("0x000001D5", "bsod", "bsod", "bad",
                    "DRIVER_PNP_WATCHDOG — Driver thiết bị treo quá hạn khi khởi tạo Plug-and-Play (PnP)",
                    "Một trình điều khiển thiết bị bị đơ cứng quá thời gian cho phép khi Windows quét nhận diện phần cứng lúc khởi động, thức dậy từ Sleep hoặc cắm thiết bị mới (thường do thiết bị USB/Thunderbolt/PCIe bị treo phần cứng).",
                    "Rút toàn bộ thiết bị USB, Hub Type-C, thẻ nhớ ngoài rồi khởi động lại; cập nhật BIOS, driver Chipset, USB/Thunderbolt và VGA."),

                Meta("0x000000CA", "bsod", "bsod", "bad",
                    "PNP_DETECTED_FATAL_ERROR — Trình quản lý Plug and Play phát hiện lỗi nghiêm trọng từ driver",
                    "PnP Manager phát hiện lỗi sai lệch đối tượng thiết bị (PDO bị nhân bản hoặc xóa trái phép) do driver thiết bị ảo, driver USB/Bluetooth hoặc phần mềm gắn ổ ảo.",
                    "Gỡ các phần mềm tạo thiết bị ảo (ổ đĩa ảo, USB over IP, gamepad ảo) hoặc cập nhật driver USB/Bluetooth."),

                Meta("0x000001CA", "bsod", "bsod", "bad",
                    "SYNTHETIC_WATCHDOG_TIMEOUT — Bộ giám sát tổng hợp phát hiện toàn hệ thống treo cứng đồng hồ",
                    "Toàn hệ thống bị đơ cứng hoàn toàn không xử lý các nhịp ngắt đồng hồ hệ thống quá giới hạn Watchdog (thường do treo tầng ảo hóa Hyper-V/VBS, kẹt SMI của BIOS hoặc treo cứng bus PCIe/CPU).",
                    "Cập nhật BIOS mới nhất, cập nhật driver Chipset & VGA, tắt thử ép xung/Undervolt và kiểm tra nhiệt độ phần cứng."),

                Meta("0x0000019A", "bsod", "bsod", "bad",
                    "WORKER_THREAD_FROZEN_WATCHDOG_VIOLATION — Luồng xử lý nền của nhân Windows bị đóng băng quá hạn",
                    "Các luồng công tác hệ thống (System Worker Threads) bị tắc nghẽn hoàn toàn không chạy tiếp được, thường do một driver lưu trữ hoặc mạng giữ khóa I/O vô hạn.",
                    "Kiểm tra sức khỏe & kết nối SSD (xem có lỗi stornvme 129 / Disk 153 không), cập nhật driver lưu trữ, mạng và VGA."),

                Meta("0x000000C2", "bsod", "bsod", "bad",
                    "BAD_POOL_CALLER — Driver yêu cầu cấp phát hoặc giải phóng vùng nhớ Kernel Pool bất hợp lệ",
                    "Một luồng mức nhân cố giải phóng vùng nhớ đã được giải phóng trước đó (Double Free), giải phóng sai địa chỉ hoặc gọi hàm Pool ở mức IRQL cấm. Thủ phạm gần như luôn là driver bên thứ 3 (VPN, Antivirus, máy in, USB, ảo hóa).",
                    "Gỡ hoặc cập nhật phần mềm VPN, tường lửa/diệt virus bên thứ 3, trình điều khiển ngoại vi USB vừa cài đặt; chạy 'sfc /scannow'."),

                Meta("0x000000C5", "bsod", "bsod", "bad",
                    "DRIVER_CORRUPTED_EXPOOL — Driver làm hỏng cấu trúc bộ nhớ Executive Pool (khối nhỏ)",
                    "Hệ thống truy cập bộ nhớ không hợp lệ ở IRQL cao do một driver ghi đè làm hỏng cấu trúc quản lý khối nhớ nhỏ trong Kernel Pool.",
                    "Cập nhật các driver phần cứng trên máy, gỡ phần mềm can thiệp mức nhân không rõ nguồn gốc và kiểm tra RAM."),

                Meta("0x000000D0", "bsod", "bsod", "bad",
                    "DRIVER_CORRUPTED_MMPOOL — Driver làm hỏng vùng cấp phát bộ nhớ lớn của Memory Manager",
                    "Tương tự mã 0xC5 nhưng xảy ra trên các vùng cấp phát bộ nhớ lớn (>= 4KB PAGE_SIZE) do driver ghi tràn biên hoặc RAM lỗi.",
                    "Cập nhật driver VGA, mạng, lưu trữ và chạy Test RAM."),

                Meta("0x000000C1", "bsod", "bsod", "bad",
                    "SPECIAL_POOL_DETECTED_MEMORY_CORRUPTION — Phát hiện driver ghi tràn biên vùng nhớ Special Pool",
                    "Một driver ghi dữ liệu vượt ra ngoài phạm vi khối nhớ được cấp phát hoặc sửa đổi vùng đệm bảo vệ.",
                    "Xem tên tệp .sys gây lỗi trong Minidump để gỡ hoặc cập nhật đúng driver đó."),

                Meta("0x000000C6", "bsod", "bsod", "bad",
                    "DRIVER_CAUGHT_MODIFYING_FREED_POOL — Bắt quả tang driver ghi dữ liệu vào vùng nhớ đã giải phóng",
                    "Lỗi Use-After-Free điển hình trong một driver bên thứ 3: tiếp tục ghi dữ liệu sau khi đã trả vùng nhớ lại cho hệ điều hành.",
                    "Cập nhật hoặc gỡ bỏ driver thiết bị / phần mềm bảo mật được chỉ tên trong bản ghi lỗi."),

                Meta("0x000000BE", "bsod", "bsod", "bad",
                    "ATTEMPTED_WRITE_TO_READONLY_MEMORY — Driver cố ghi đè vào vùng mã/dữ liệu chỉ đọc của nhân",
                    "Một driver bị lỗi con trỏ cố ghi đè lên đoạn mã thực thi hoặc vùng dữ liệu hằng (Read-Only) trong bộ nhớ nhân.",
                    "Gỡ hoặc cập nhật driver vừa cài trước thời điểm phát sinh lỗi; chạy Test RAM nếu lỗi xuất hiện ngẫu nhiên."),

                Meta("0x000000CE", "bsod", "bsod", "bad",
                    "DRIVER_UNLOADED_WITHOUT_CANCELLING_PENDING_OPERATIONS — Driver thoát nhưng quên hủy tác vụ ngầm",
                    "Một driver tự dỡ khỏi bộ nhớ mà chưa hủy hết các bộ hẹn giờ (Timer), DPC hoặc luồng chờ I/O, khiến nhân Windows gọi vào địa chỉ trống.",
                    "Xem tên file .sys trong tham số lỗi để cập nhật driver đó (rất hay gặp ở driver USB, Bluetooth, VPN, máy ảo hoặc Anti-Cheat)."),

                Meta("0x000000D4", "bsod", "bsod", "bad",
                    "SYSTEM_SCAN_AT_RAISED_IRQL_CAUGHT_IMPROPER_DRIVER_UNLOAD — Driver gỡ nạp sai quy trình ở IRQL cao",
                    "Tương tự mã 0xCE: driver bị dỡ khỏi bộ nhớ trong khi vẫn còn tác vụ ngắt chưa hoàn tất (hay xảy ra khi máy chuyển sang Sleep hoặc rút nhanh thiết bị USB).",
                    "Cập nhật driver USB, Bluetooth, Wi-Fi và tắt thử tính năng Fast Startup."),

                Meta("0x000000D3", "bsod", "bsod", "bad",
                    "DRIVER_PORTION_MUST_BE_NONPAGED — Driver đánh dấu sai phân đoạn mã cấm đẩy xuống Pagefile",
                    "Driver truy cập phần mã/dữ liệu của chính nó ở mức ngắt cao nhưng vùng đó lại bị cho phép đẩy xuống ổ cứng phân trang.",
                    "Cập nhật driver Card mạng (Wi-Fi/LAN), âm thanh hoặc thiết bị ngoại vi gây lỗi."),

                Meta("0x000000D5", "bsod", "bsod", "bad",
                    "DRIVER_PAGE_FAULT_IN_FREED_SPECIAL_POOL — Driver tham chiếu vùng nhớ Special Pool đã thu hồi",
                    "Lỗi con trỏ treo (Dangling Pointer) trong một driver thiết bị truy cập lại khối nhớ đã đóng.",
                    "Kiểm tra tên tệp .sys gây lỗi trong chi tiết sự kiện/Minidump để cập nhật hoặc gỡ bỏ."),

                Meta("0x000000D6", "bsod", "bsod", "bad",
                    "DRIVER_PAGE_FAULT_BEYOND_END_OF_ALLOCATION — Driver đọc/ghi vượt quá cuối vùng nhớ đã xin cấp",
                    "Một driver thiết bị đọc hoặc ghi tràn qua ranh giới kết thúc của khối bộ nhớ đã được cấp phát.",
                    "Cập nhật driver liên quan (VGA, Audio, Mạng, USB) lên phiên bản mới nhất."),

                Meta("0x000000CC", "bsod", "hardware", "bad",
                    "PAGE_FAULT_IN_FREED_SPECIAL_POOL — Nhân hệ thống tham chiếu trang bộ nhớ đã giải phóng",
                    "Truy cập địa chỉ bộ nhớ không còn hiệu lực do lỗi driver bên thứ 3 hoặc thanh RAM bị lỗi ô nhớ.",
                    "Cập nhật các driver hệ thống và chạy Test RAM kiểm tra lỗi phần cứng."),

                Meta("0x000000CD", "bsod", "bsod", "bad",
                    "PAGE_FAULT_BEYOND_END_OF_ALLOCATION — Truy cập tràn qua giới hạn khối bộ nhớ được cấp phát",
                    "Một thành phần mức nhân đọc tràn sang trang nhớ bảo vệ kế cận ngoài phạm vi cấp phát.",
                    "Cập nhật bộ driver phần cứng của máy và gỡ các trình điều khiển cũ không tương thích."),

                Meta("0x000000F7", "bsod", "bsod", "bad",
                    "DRIVER_OVERRAN_STACK_BUFFER — Driver ghi tràn bộ đệm trên ngăn xếp (Hỏng GS Stack Cookie)",
                    "Mã bảo vệ chống tràn ngăn xếp (Security Cookie) của một hàm trong driver bị ghi đè (tương tự cơ chế __fastfail của 0x139), hoặc do lỗi bit RAM trên vùng Stack.",
                    "Cập nhật driver gây lỗi (xem Minidump), quét mã độc hệ thống và chạy Test RAM."),

                Meta("0x00000121", "bsod", "bsod", "bad",
                    "DRIVER_VIOLATION — Driver thực hiện lời gọi hàm hệ thống vi phạm quy tắc an toàn của nhân",
                    "Một driver gọi API nhân ở trạng thái IRQL hoặc khóa đồng bộ không hợp lệ.",
                    "Cập nhật các driver thiết bị (mạng, lưu trữ, âm thanh, bảo mật) và BIOS mới nhất."),

                Meta("0x00000001", "bsod", "bsod", "bad",
                    "APC_INDEX_MISMATCH — Lệch chỉ số lời gọi thủ tục bất đồng bộ (APC) khi thoát hàm hệ thống",
                    "Một hàm hệ thống hoặc driver bước vào vùng Critical/Guarded Region (tắt Kernel APC) nhưng khi thoát ra về User-mode lại quên bật trả lại cân bằng bộ đếm APC. Rất hay do driver âm thanh Realtek, driver webcam, phần mềm diệt virus hoặc driver VGA.",
                    "Cập nhật driver Âm thanh, Webcam, Card đồ họa và gỡ thử phần mềm Antivirus/bảo mật bên thứ 3 vừa cài đặt."),

                Meta("0x00000018", "bsod", "bsod", "bad",
                    "REFERENCE_BY_POINTER — Sai lệch bộ đếm tham chiếu đối tượng Kernel (Object Reference Count)",
                    "Bộ đếm tham chiếu của một đối tượng nhân bị giảm xuống dưới 0 hoặc lệch thực tế (do một driver gọi ObDereferenceObject thừa lần, hoặc do RAM lỗi bit làm nhảy giá trị bộ đếm).",
                    "Gỡ thử phần mềm diệt virus / tường lửa / phần mềm can thiệp hệ thống bên thứ 3, cập nhật driver và chạy Test RAM."),

                Meta("0x00000035", "bsod", "bsod", "bad",
                    "NO_MORE_IRP_STACK_LOCATIONS — Gói lệnh I/O hết chỗ chứa ngăn xếp do chồng quá nhiều Filter Driver",
                    "Ngăn xếp gói lệnh I/O (IRP) bị vượt quá số tầng cấp phát, thường do cài chồng chéo nhiều phần mềm diệt virus, sao lưu, mã hóa ổ đĩa hoặc lọc mạng cùng lúc.",
                    "Gỡ bớt các phần mềm diệt virus, công cụ lọc mạng/ổ đĩa cài trùng lặp trên hệ thống."),

                Meta("0x00000044", "bsod", "bsod", "bad",
                    "MULTIPLE_IRP_COMPLETE_REQUESTS — Hai driver cùng gọi hoàn tất trùng lặp trên một gói lệnh I/O",
                    "Một gói lệnh IRP đã được đánh dấu hoàn tất (IoCompleteRequest) nhưng một driver khác trong chuỗi lại gọi hoàn tất thêm lần nữa — điển hình của xung đột giữa 2 driver bộ lọc (Antivirus, VPN, USB filter, ổ ảo).",
                    "Gỡ bớt phần mềm diệt virus/VPN/tường lửa bên thứ 3 hoặc phần mềm gắn ổ đĩa/USB ảo vừa cài đặt."),

                Meta("0x0000004A", "bsod", "bsod", "bad",
                    "IRQL_GT_ZERO_AT_SYSTEM_SERVICE — Quên hạ mức ưu tiên ngắt IRQL về 0 khi trả luồng về User-mode",
                    "Một hàm dịch vụ nhân kết thúc và quay về chế độ ứng dụng người dùng nhưng vẫn giữ mức ngắt IRQL > PASSIVE_LEVEL (thường do phần mềm Antivirus, Anti-Cheat game hoặc phần mềm máy ảo VMware/VirtualBox).",
                    "Cập nhật hoặc gỡ phần mềm Antivirus bên thứ 3, phần mềm máy ảo (VMware/VirtualBox) hoặc Anti-Cheat game liên quan."),

                Meta("0x000000B8", "bsod", "bsod", "bad",
                    "ATTEMPTED_SWITCH_FROM_DPC — Driver thực hiện lệnh chờ (Wait/Sleep) trái phép bên trong ngắt DPC",
                    "Một hàm xử lý ngắt trễ DPC cố chuyển ngữ cảnh luồng hoặc chờ khóa đồng bộ — thao tác bị cấm tuyệt đối ở mức DISPATCH_LEVEL (hay gặp ở driver Wi-Fi/LAN, VPN hoặc Audio).",
                    "Cập nhật driver Card mạng Wi-Fi/LAN, Audio và gỡ/cập nhật các phần mềm lọc gói tin mạng (VPN, Firewall, Antivirus)."),

                Meta("0x000000C8", "bsod", "bsod", "bad",
                    "IRQL_UNEXPECTED_VALUE — Giá trị mức ưu tiên ngắt IRQL của bộ xử lý bị sai lệch sau khi gọi hàm",
                    "Một hàm driver thay đổi mức IRQL hoặc khóa Spinlock nhưng không khôi phục đúng mức IRQL ban đầu khi trả về.",
                    "Cập nhật bộ driver mạng, âm thanh, chipset và gỡ phần mềm bảo mật can thiệp nhân lỗi thời."),

                Meta("0x000000CB", "bsod", "bsod", "bad",
                    "DRIVER_LEFT_LOCKED_PAGES_IN_PROCESS — Driver quên mở khóa các trang RAM sau khi kết thúc I/O",
                    "Một tiến trình kết thúc nhưng một driver thiết bị vẫn giữ khóa MDL trên các trang bộ nhớ của tiến trình đó mà không giải phóng.",
                    "Cập nhật driver mạng, card đồ họa, thiết bị chụp hình/âm thanh và phần mềm sao lưu."),

                Meta("0x000000E1", "bsod", "bsod", "bad",
                    "WORKER_THREAD_RETURNED_AT_BAD_IRQL — Luồng công tác hệ thống kết thúc nhưng vẫn giữ IRQL cao",
                    "Một tác vụ chạy nền của driver kết thúc và trả luồng về Worker Pool nhưng quên nhả khóa Spinlock (IRQL != 0).",
                    "Cập nhật driver Chipset, mạng Wi-Fi/LAN, USB và lưu trữ."),

                Meta("0x000000E3", "bsod", "bsod", "bad",
                    "RESOURCE_NOT_OWNED — Luồng hệ thống cố mở khóa tài nguyên (ERESOURCE) không thuộc sở hữu",
                    "Lỗi đồng bộ đa luồng trong driver hệ thống tệp, bộ lọc Antivirus hoặc driver mạng khi nhả khóa tài nguyên mà luồng đó chưa nắm giữ.",
                    "Cập nhật driver hệ thống, gỡ thử phần mềm diệt virus bên thứ 3 và chạy 'sfc /scannow'."),

                Meta("0x00000093", "bsod", "bsod", "bad",
                    "INVALID_KERNEL_HANDLE — Đóng một Handle đối tượng nhân không hợp lệ hoặc đang được bảo vệ",
                    "Một driver truyền mã định danh Handle rỗng/đã đóng hoặc cố đóng Handle đã khóa cờ bảo vệ của hệ thống.",
                    "Gỡ hoặc cập nhật các phần mềm bảo mật, chống gian lận game hoặc driver ngoại vi vừa cài đặt."),

                Meta("0x00000096", "bsod", "bsod", "bad",
                    "INVALID_WORK_QUEUE_ITEM — Hỏng cấu trúc hàng đợi tác vụ nền của nhân (Work Queue)",
                    "Danh sách liên kết hàng đợi công việc nền của Kernel bị chèn trùng hoặc bị ghi hỏng bởi một driver lỗi / lỗi bit RAM.",
                    "Cập nhật driver mạng/lưu trữ và chạy Test RAM."),

                Meta("0x000000C4", "bsod", "bsod", "warn",
                    "DRIVER_VERIFIER_DETECTED_VIOLATION — Công cụ kiểm thử Driver Verifier chủ động dừng driver lỗi",
                    "Windows đang được bật công cụ kiểm tra khắt khe Driver Verifier (verifier.exe) và vừa bắt quả tang một driver vi phạm quy tắc bộ nhớ/I/O (cùng biến thể LiveDump 0x1C4 / IOManager 0xC9).",
                    "1) Mở CMD quyền Admin gõ lệnh 'verifier /reset' rồi khởi động lại máy để tắt chế độ kiểm thử nặng này; 2) Xem tên driver bị bắt lỗi trong Minidump để gỡ hoặc cập nhật nó."),

                Meta("0x000000C9", "bsod", "bsod", "warn",
                    "DRIVER_VERIFIER_IOMANAGER_VIOLATION — Driver Verifier phát hiện driver xử lý gói lệnh I/O sai chuẩn",
                    "Công cụ Driver Verifier bắt được một driver truyền hoặc đóng gói tin IRP sai quy định của I/O Manager.",
                    "Mở CMD Admin chạy 'verifier /reset' rồi khởi động lại để tắt Driver Verifier, đồng thời cập nhật driver bị phát hiện."),

                Meta("0x0000018B", "bsod", "bsod", "bad",
                    "SECURE_KERNEL_ERROR — Lỗi nghiêm trọng trong nhân bảo mật ảo hóa (VBS / Core Isolation HVCI)",
                    "Nhân bảo mật chạy trong môi trường ảo hóa VTL1 (securekernel.exe) gặp ngoại lệ do xung đột với BIOS ảo hóa (VT-x / AMD-V / IOMMU), driver cũ không tương thích Memory Integrity hoặc RAM không ổn định.",
                    "1) Cập nhật BIOS mới nhất cho bo mạch chủ/laptop; 2) Tạm tắt 'Memory Integrity' trong Windows Security → Device Security → Core Isolation nếu dùng driver thiết bị/game cũ; 3) Chạy Test RAM."),

                Meta("0x0000018C", "bsod", "bsod", "bad",
                    "HYPERGUARD_VIOLATION — Hypervisor phát hiện vùng nhớ/thanh ghi nhân bị sửa đổi trái phép",
                    "Thành phần bảo vệ mã nhân dựa trên ảo hóa (HyperGuard) phát hiện trang mã nhân, bảng IDT/GDT hoặc bitmap CFG bị biến đổi (P1=0x1002: sai hash trang mã; P1=0x1004/1005: sửa IDT/GDT). Thường do RAM lật bit hoặc phần mềm/driver hook trái phép vào nhân khi đang bật VBS.",
                    "1) Chạy Test RAM kiểm tra lỗi phần cứng bộ nhớ; 2) Gỡ các công cụ cheat/mod/driver không chữ ký can thiệp sâu vào kernel; 3) Cập nhật BIOS và Windows."),

                Meta("0x00000199", "bsod", "bsod", "bad",
                    "KERNEL_SHADOW_STACK_VIOLATION — Vi phạm ngăn xếp bóng phần cứng (Intel CET / AMD Shadow Stack)",
                    "Công nghệ bảo vệ luồng thực thi bằng phần cứng (Kernel-mode Hardware-enforced Stack Protection) phát hiện địa chỉ trả về trên ngăn xếp không khớp Shadow Stack do driver cũ/anti-cheat can thiệp ngăn xếp.",
                    "Cập nhật driver/phần mềm bảo mật hoặc Anti-Cheat game; nếu cần tương thích tạm thời, tắt 'Kernel-mode Hardware-enforced Stack Protection' trong Windows Security → Core Isolation."),

                Meta("0x00020001", "bsod", "bsod", "bad",
                    "HYPERVISOR_ERROR — Lỗi nghiêm trọng ở tầng ảo hóa Microsoft Hyper-V / Virtualization",
                    "Trình quản lý ảo hóa Hypervisor gặp lỗi phần cứng CPU (VT-x / AMD-V / SLAT / IOMMU) khi chạy WSL2, Docker, Windows Sandbox, VBS hoặc do BIOS cũ / Undervolt CPU không ổn định.",
                    "1) Cập nhật BIOS mới nhất từ hãng sản xuất và tắt Undervolt/OC CPU-RAM; 2) Cài đặt driver Chipset mới nhất; 3) Nếu không dùng máy ảo/WSL2, có thể thử tắt Virtual Machine Platform hoặc Memory Integrity để kiểm tra."),

                Meta("0xC0000428", "bsod", "bsod", "bad",
                    "STATUS_INVALID_IMAGE_HASH — Windows chặn nạp Driver hoặc tệp Boot do chữ ký số không hợp lệ",
                    "Tệp driver (.sys) hoặc trình nạp khởi động có chữ ký số bị thu hồi, hết hạn, bị chỉnh sửa hoặc chưa ký WHQL trong khi hệ thống bật Secure Boot / Driver Signature Enforcement.",
                    "Gỡ bỏ driver cũ/driver mod vừa cài đặt; nếu máy không vào được Win, bấm F8/Startup Settings trong WinRE chọn mục số 7 (Disable driver signature enforcement) để vào Win gỡ driver đó."),

                Meta("0x000000E2", "bsod", "bsod", "warn",
                    "MANUALLY_INITIATED_CRASH — Màn hình xanh được kích hoạt chủ động từ tổ hợp phím người dùng",
                    "Người dùng hoặc kỹ thuật viên chủ động kích hoạt Crash Dump thủ công từ bàn phím (thường là Right Ctrl + ScrollLock ×2) để thu thập tệp bộ nhớ.",
                    "Không phải lỗi tự phát của máy; nếu bị bấm nhầm, kiểm tra và xóa khóa Registry 'CrashOnCtrlScroll' trong dịch vụ i8042prt / kbdhid."),

                // ================= 6. CỔNG USB / TYPE-C UCSI / MẠNG NDIS & WFP =================
                Meta("0x000000FE", "bsod", "net", "bad",
                    "BUGCODE_USB_DRIVER — Lỗi nghiêm trọng trình điều khiển cổng USB (Chập cổng / Thiết bị ngoại vi lỗi)",
                    "Ngăn xếp điều khiển USB gặp lỗi phần cứng hoặc quá dòng/chập tín hiệu trên cổng USB (P1=0x8: thiết bị/hub treo lệnh nguồn hoặc timeout). Rất hay gặp khi chuột/phím/cáp sạc điện thoại cắm vào cổng USB bị đứt ngầm chạm dây hoặc cổng USB trên máy bị gãy lưỡi gà chạm vỏ.",
                    "1) Rút toàn bộ thiết bị USB ngoại vi đang cắm và soi kiểm tra kỹ các khe USB trên máy có bị cong/chạm chân đồng không; 2) Cập nhật BIOS và driver Chipset; 3) Tắt 'USB Selective Suspend' trong Power Options."),

                Meta("0x00000144", "bsod", "net", "bad",
                    "BUGCODE_USB3_DRIVER — Lỗi bộ điều khiển cổng USB 3.x (xHCI) / Hub chuyển Type-C",
                    "Bộ điều khiển USB 3.0/3.1/3.2 (usbxhci.sys) báo lỗi phần cứng Host System Error, lỗi firmware controller hoặc treo giao thức với Hub USB-C / ổ cứng di động tốc độ cao.",
                    "Thử rút Hub chuyển đa năng Type-C hoặc thiết bị USB 3.0 đang cắm, cập nhật BIOS/EC Firmware và driver Chipset/Thunderbolt."),

                Meta("0x000001D8", "bsod", "net", "bad",
                    "UCMUCSI_FAILURE — Lỗi trình quản lý cổng USB Type-C / Power Delivery (UcmUcsiCx.sys)",
                    "Giao thức điều khiển cổng USB Type-C (UCSI) giữa Windows và chip PD Controller/EC trên mainboard laptop bị quá hạn phản hồi khi cắm sạc Type-C, xuất hình DisplayPort Alt-Mode hoặc gắn Dock.",
                    "1) Cập nhật BIOS + PD Firmware mới nhất từ trang chủ hãng Laptop; 2) Thực hiện EC Reset (tắt hẳn máy, rút sạc, nhấn giữ nút nguồn 20–30 giây để xả tĩnh điện mạch PD Type-C); 3) Thử bộ sạc/cáp/Hub Type-C chuẩn khác."),

                Meta("0x0000007C", "bsod", "net", "bad",
                    "BUGCODE_NDIS_DRIVER — Lỗi nghiêm trọng trong trình điều khiển Card mạng (NDIS)",
                    "Hệ thống mạng NDIS (ndis.sys) phát hiện driver Card Wi-Fi, LAN hoặc adapter mạng ảo (VPN / Hyper-V / VMware) vi phạm trạng thái bộ đệm mạng.",
                    "Cập nhật driver Card Wi-Fi & LAN chính hãng, đồng thời gỡ hoặc cập nhật phần mềm VPN / phần mềm tạo card mạng ảo."),

                Meta("0x000000D2", "bsod", "net", "bad",
                    "BUGCODE_ID_DRIVER — Lỗi logic thực thi hoặc treo gói tin trong driver mạng NDIS",
                    "Một driver miniport mạng (Wi-Fi / Ethernet) xử lý sai gói tin hoặc khóa đồng bộ trong ngăn xếp NDIS.",
                    "Tải và cài đặt lại driver Wi-Fi / LAN mới nhất từ nhà sản xuất chip mạng (Intel / Realtek / MediaTek / Qualcomm)."),

                Meta("0x000001D3", "bsod", "net", "bad",
                    "WFP_INVALID_OPERATION — Lỗi bộ lọc tường lửa mạng (Windows Filtering Platform)",
                    "Một driver lọc lưu lượng mạng (Phần mềm VPN, tường lửa/Antivirus bên thứ 3, phần mềm tăng tốc mạng game như Killer Network / Asus GameFirst / Lenovo Network Boost) chèn gói tin sai quy lệ WFP.",
                    "Gỡ bỏ các phần mềm tối ưu/ưu tiên băng thông mạng đi kèm máy (Killer Intelligence Center, GameFirst, cFosSpeed, Network Boost) hoặc cập nhật phần mềm VPN/Antivirus."),

                Meta("0x00000027", "bsod", "net", "bad",
                    "RDR_FILE_SYSTEM — Lỗi hệ thống tệp chia sẻ mạng nội bộ LAN / SMB (rdbss.sys)",
                    "Trình điều khiển truy cập thư mục chia sẻ qua mạng SMB gặp lỗi hoặc cạn vùng nhớ Non-Paged Pool khi đọc/ghi ổ đĩa mạng.",
                    "Cập nhật Windows, cập nhật driver mạng LAN/Wi-Fi và kiểm tra phần mềm Antivirus quét tệp qua mạng LAN."),

                // ================= 7. BỔ SUNG ĐẦY ĐỦ MÃ BSOD HỆ THỐNG, HAL, STORAGE, VIDEO & DRIVER =================
                Meta("0x00000012", "bsod", "hardware", "bad",
                    "TRAP_CAUSE_UNKNOWN — Bẫy ngoại lệ phần cứng CPU không xác định nguyên nhân",
                    "CPU phát tín hiệu Hardware Trap nhưng thanh ghi trạng thái không khớp các mẫu ngoại lệ chuẩn — thường do lỗi phần cứng CPU, xung nhịp ép xung quá mức hoặc thanh RAM lỗi nặng.",
                    "Khôi phục BIOS về mặc định (tắt mọi ép xung CPU/RAM), cập nhật BIOS và chạy Test RAM + CPU Stress Test."),

                Meta("0x0000003E", "bsod", "hardware", "bad",
                    "MULTIPROCESSOR_CONFIGURATION_NOT_SUPPORTED — Cấu hình đa nhân/đa luồng CPU không đồng nhất",
                    "Các nhân xử lý của CPU có tập tính năng hoặc vi mã lệch nhau do lỗi BIOS khởi tạo SMP/APIC.",
                    "Cập nhật bản BIOS mới nhất cho bo mạch chủ và khôi phục cài đặt gốc BIOS."),

                Meta("0x00000100", "bsod", "disk", "bad",
                    "LOADER_BLOCK_MISMATCH — Khối dữ liệu trình nạp khởi động (winload.efi) không khớp nhân Windows",
                    "Tệp trình nạp khởi động winload.efi và tệp nhân ntoskrnl.exe bị lệch phiên bản (thường xảy ra khi máy sập nguồn giữa lúc đang cài đặt bản cập nhật lớn của Windows).",
                    "Khởi động vào WinRE chọn 'Uninstall Updates' (gỡ bản cập nhật gần nhất) hoặc chạy SFC offline từ USB cài Windows."),

                Meta("0x0000013D", "bsod", "hardware", "bad",
                    "CRITICAL_INITIALIZATION_FAILURE — Lỗi khởi tạo cấu trúc cốt lõi của nhân Windows ngay lúc Boot",
                    "Giai đoạn khởi tạo sớm của Kernel thất bại khi thiết lập bảng bộ nhớ, APIC hoặc bảo mật nhân do hỏng tệp hệ thống, lỗi BIOS hoặc lỗi RAM.",
                    "Reset BIOS mặc định, cập nhật BIOS, chạy Test RAM và sửa tệp khởi động bằng USB cài Windows."),

                Meta("0x00000155", "bsod", "bsod", "bad",
                    "OS_DATA_TAMPERING — Phát hiện dữ liệu bảo mật của hệ điều hành bị can thiệp trái phép",
                    "Windows phát hiện vùng dữ liệu trạng thái bảo mật nhân bị sửa đổi bất thường (do phần mềm crack/bypass bản quyền can thiệp kernel, rootkit hoặc lỗi bit trên RAM).",
                    "Gỡ bỏ công cụ crack/mod hệ thống, quét mã độc toàn diện, chạy SFC / DISM và kiểm tra RAM."),

                Meta("0x00000158", "bsod", "hardware", "bad",
                    "ILLEGAL_IOMMU_PAGE_FAULT — Lỗi truy cập trang bộ nhớ IOMMU trái phép từ thiết bị phần cứng",
                    "Bộ quản lý bộ nhớ I/O (Intel VT-d / AMD-Vi IOMMU) bắt gặp một thiết bị PCIe/M.2 truy cập trang địa chỉ DMA không hợp lệ.",
                    "Cập nhật BIOS mới nhất, cập nhật driver Chipset / VGA / SSD NVMe / Card Wi-Fi."),

                Meta("0x00000159", "bsod", "hardware", "bad",
                    "HAL_ILLEGAL_IOMMU_PAGE_FAULT — Tầng phần cứng HAL phát hiện lỗi trang IOMMU trên bus PCIe",
                    "Tương tự mã 0x158: lỗi ánh xạ bộ nhớ DMA giữa thiết bị PCIe/Thunderbolt và bộ điều khiển IOMMU trên bo mạch chủ.",
                    "Cập nhật BIOS và bộ driver Chipset / Thunderbolt / PCIe của hãng sản xuất máy."),

                Meta("0x000001E9", "bsod", "hardware", "bad",
                    "ILLEGAL_ATS_INITIALIZATION — Xung đột khởi tạo dịch vụ dịch địa chỉ PCIe ATS / SVM",
                    "Driver thiết bị PCIe/GPU/NPU kích hoạt trùng lặp tính năng Address Translation Service (ATS) và Shared Virtual Memory trên bus IOMMU.",
                    "Cập nhật BIOS, driver Chipset, driver NPU / Card đồ họa lên bản mới nhất."),

                Meta("0x00000034", "bsod", "disk", "bad",
                    "CACHE_MANAGER — Lỗi nghiêm trọng trong trình quản lý bộ đệm tệp (File System Cache)",
                    "Cache Manager của Windows gặp lỗi khi quản lý vùng đệm đọc/ghi ổ cứng — thường do cạn kiệt vùng nhớ Non-Paged Pool, thanh RAM lỗi hoặc ổ cứng bị lỗi I/O.",
                    "Chạy Test RAM, kiểm tra S.M.A.R.T ổ cứng và chạy 'chkdsk C: /f'."),

                Meta("0x00000069", "bsod", "disk", "bad",
                    "IO1_INITIALIZATION_FAILED — Khởi tạo hệ thống vào/ra lưu trữ (I/O Subsystem) thất bại lúc Boot",
                    "Windows không thể khởi tạo ngăn xếp driver lưu trữ khi mở máy do sai chế độ SATA/VMD trong BIOS, hỏng tệp driver hệ thống hoặc ổ cứng khởi động lỗi nặng.",
                    "Kiểm tra thiết lập Intel VMD / AHCI trong BIOS, kiểm tra sức khỏe SSD bằng WinPE và chạy Startup Repair."),

                Meta("0x0000012F", "bsod", "disk", "bad",
                    "VHD_BOOT_INITIALIZATION_FAILURE — Không thể khởi tạo ổ đĩa ảo khởi động (VHD / VHDX Boot)",
                    "Quá trình khởi động từ tệp ổ cứng ảo .vhd/.vhdx thất bại do ổ đĩa vật lý chứa tệp VHD bị đầy, phân mảnh nặng hoặc lỗi đọc.",
                    "Đảm bảo ổ đĩa gốc chứa tệp VHD còn đủ dung lượng trống và kiểm tra lỗi ổ đĩa bằng chkdsk."),

                Meta("0x000000EB", "bsod", "disk", "bad",
                    "DIRTY_MAPPED_PAGES_CONGESTION — Tắc nghẽn toàn bộ trang dữ liệu chờ ghi do ổ cứng bị treo cứng",
                    "Trình quản lý bộ nhớ không thể đẩy các trang dữ liệu bẩn (Dirty Pages) xuống ổ đĩa trong thời gian dài vì ổ cứng bị treo I/O 100% (thường đi kèm lỗi stornvme 129 / Disk 153).",
                    "Kiểm tra ngay kết nối khe M.2 / cáp SATA, nhiệt độ SSD, S.M.A.R.T ổ cứng và cập nhật firmware SSD."),

                Meta("0x000000FD", "bsod", "disk", "bad",
                    "DIRTY_NOWRITE_PAGES_CONGESTION — Tắc nghẽn trang bộ nhớ không thể ghi xuống phân vùng lưu trữ",
                    "Không còn trang RAM trống vì ổ đĩa lưu trữ ngừng hoàn tất các lệnh ghi dữ liệu của hệ thống tệp.",
                    "Kiểm tra sức khỏe S.M.A.R.T và nhiệt độ ổ cứng SSD/HDD, cập nhật driver lưu trữ."),

                Meta("0x0000010C", "bsod", "disk", "bad",
                    "FSRTL_EXTRA_CREATE_PARAMETER_VIOLATION — Lỗi tham số mở tệp từ Filter Driver (Antivirus / Backup)",
                    "Một trình điều khiển bộ lọc hệ thống tệp (thường là phần mềm diệt virus, mã hóa dữ liệu hoặc sao lưu) quản lý sai cấu trúc Extra Create Parameter khi mở tệp.",
                    "Gỡ hoặc cập nhật phần mềm diệt virus, phần mềm sao lưu hoặc bảo mật tệp bên thứ 3."),

                Meta("0x00000114", "bsod", "gpu", "bad",
                    "VIDEO_SHADOW_DRIVER_FATAL_ERROR — Lỗi nghiêm trọng ở driver phản chiếu màn hình (Remote / Virtual Display)",
                    "Trình điều khiển màn hình ảo hoặc chiếu màn hình từ xa (spacedesk, Duet Display, UltraViewer/TeamViewer virtual display, Parsec) gặp lỗi mức nhân.",
                    "Gỡ hoặc cập nhật các phần mềm tạo màn hình phụ ảo / điều khiển từ xa có cài Virtual Display Adapter."),

                Meta("0x00000191", "bsod", "gpu", "bad",
                    "VIDEO_MINIPORT_LOCKED_PAGES_TRACKING_BUG — Driver Card đồ họa quên mở khóa trang bộ nhớ RAM",
                    "Driver miniport của GPU khóa các trang bộ nhớ hệ thống phục vụ DMA đồ họa nhưng không giải phóng đúng quy định khi đóng thiết bị.",
                    "Dùng DDU gỡ sạch và cài đặt lại phiên bản driver Card đồ họa WHQL mới nhất."),

                Meta("0x0000019B", "bsod", "gpu", "bad",
                    "TTM_FATAL_ERROR — Lỗi trình quản lý phiên đầu cuối & màn hình hiển thị (Terminal & Display Power)",
                    "Terminal Topology Manager trong nhân Windows gặp lỗi không khôi phục được khi điều phối trạng thái bật/tắt màn hình và thiết bị đầu vào khi chuyển Sleep/Wake.",
                    "Cập nhật driver Card đồ họa (iGPU + dGPU), cập nhật BIOS và tắt thử Fast Startup."),

                Meta("0x000000A2", "bsod", "hardware", "bad",
                    "MEMORY_IMAGE_CORRUPT — Vùng mã thực thi của tệp hệ thống trên RAM bị biến đổi bit",
                    "Đoạn mã lệnh chỉ đọc (Read-Only Code Section) của một tệp thực thi/driver nằm trong RAM không còn khớp bản gốc trên đĩa — dấu hiệu rất đặc trưng của thanh RAM bị lỗi ô nhớ vật lý.",
                    "Tắt XMP/EXPO trong BIOS và chạy Test RAM kỹ từng thanh để tìm thanh RAM lỗi; chạy thêm 'sfc /scannow'."),

                Meta("0x00000020", "bsod", "bsod", "bad",
                    "KERNEL_APC_PENDING_DURING_EXIT — Luồng hệ thống thoát khi vẫn còn tác vụ Kernel APC treo",
                    "Một driver giữ khóa tắt APC (KeEnterCriticalRegion) nhưng thoát luồng mà không mở khóa — thường do driver hệ thống tệp, Antivirus hoặc VPN bị lỗi.",
                    "Gỡ hoặc cập nhật phần mềm diệt virus, VPN bên thứ 3 và cập nhật các driver thiết bị ngoại vi."),

                Meta("0x00000076", "bsod", "bsod", "bad",
                    "PROCESS_HAS_LOCKED_PAGES — Tiến trình đóng nhưng driver vẫn giữ khóa trang nhớ I/O",
                    "Một driver thiết bị (mạng, USB, capture hình ảnh/âm thanh) quên gọi MmUnlockPages sau khi hoàn tất truyền dữ liệu I/O cho ứng dụng.",
                    "Cập nhật driver Card mạng, thiết bị thu hình/âm thanh USB và phần mềm bảo mật."),

                Meta("0x000000C7", "bsod", "bsod", "bad",
                    "TIMER_OR_DPC_INVALID — Bộ hẹn giờ Kernel Timer hoặc đối tượng DPC nằm trong vùng nhớ đã hủy",
                    "Một driver giải phóng vùng nhớ chứa KTIMER hoặc KDPC mà không hủy đăng ký với nhân Windows trước đó.",
                    "Cập nhật toàn bộ driver mạng, USB, Bluetooth, âm thanh hoặc gỡ driver ngoại vi vừa cài."),

                Meta("0x000000D8", "bsod", "bsod", "bad",
                    "DRIVER_USED_EXCESSIVE_PTES — Một driver tiêu thụ cạn kiệt bảng ánh xạ trang hệ thống (PTE)",
                    "Một driver (thường là driver VGA hoặc phần mềm sao lưu/ảo hóa) bị rò rỉ yêu cầu ánh xạ bộ nhớ lớn làm hết sạch System PTE.",
                    "Cập nhật driver Card đồ họa (VGA), driver lưu trữ và các phần mềm sao lưu/máy ảo."),

                Meta("0x000000D9", "bsod", "bsod", "bad",
                    "LOCKED_PAGES_TRACKER_CORRUPTION — Hỏng cấu trúc theo dõi các trang bộ nhớ khóa I/O",
                    "Cấu trúc theo dõi MDL của nhân bị hỏng do một driver mở khóa sai trang bộ nhớ hoặc do lỗi RAM.",
                    "Cập nhật driver lưu trữ/mạng và chạy Test RAM."),

                Meta("0x000000DA", "bsod", "bsod", "bad",
                    "SYSTEM_PTE_MISUSE — Driver quản lý và thao tác sai quy tắc trên bảng trang hệ thống (System PTE)",
                    "Một driver ghi đè hoặc giải phóng nhầm mục System Page Table Entry.",
                    "Cập nhật driver VGA, mạng, chipset và kiểm tra bằng Test RAM."),

                Meta("0x000000DC", "bsod", "bsod", "bad",
                    "DRIVER_INVALID_STACK_ACCESS — Driver truy cập vùng bộ nhớ nằm ngoài phạm vi ngăn xếp hiện hành",
                    "Một hàm trong driver truy cập địa chỉ nằm dưới đỉnh con trỏ ngăn xếp (Stack Pointer) hợp lệ của luồng.",
                    "Cập nhật hoặc gỡ bỏ driver bên thứ 3 được nêu tên trong tệp Minidump."),

                Meta("0x000000E4", "bsod", "bsod", "bad",
                    "WORKER_INVALID — Hỏng cấu trúc mục công việc nền của nhân (Executive Work Item)",
                    "Vùng nhớ chứa Work Item bị giải phóng khi vẫn đang nằm trong hàng đợi xử lý nền của Windows (thường do driver mạng Wi-Fi, Bluetooth hoặc USB).",
                    "Cập nhật driver Wi-Fi, Bluetooth, USB và tắt thử Fast Startup."),

                Meta("0x00000127", "bsod", "hardware", "bad",
                    "PAGE_FAULT_WITH_INTERRUPTS_OFF — Lỗi truy cập trang bộ nhớ khi CPU đang tắt ngắt phần cứng",
                    "Nhân hoặc driver truy cập vùng nhớ phân trang/lỗi trong lúc cờ Interrupt của CPU đang tắt — do lỗi driver cấp thấp hoặc thanh RAM bị lỗi ô nhớ.",
                    "Reset BIOS mặc định, chạy Test RAM và cập nhật BIOS + driver Chipset."),

                Meta("0x0000012E", "bsod", "bsod", "bad",
                    "INVALID_MDL_RANGE — Driver truyền phạm vi bộ đệm I/O (MDL) vượt quá giới hạn cho phép",
                    "Một driver lưu trữ, mạng hoặc USB gọi hàm chia nhỏ bộ đệm I/O với kích thước sai lệch.",
                    "Cập nhật driver lưu trữ, mạng, USB hoặc phần mềm lọc đĩa vừa cài đặt."),

                Meta("0x0000013B", "bsod", "hardware", "bad",
                    "PASSIVE_INTERRUPT_ERROR — Lỗi xử lý ngắt mức thấp (GPIO / I2C Touchpad / Sensor trên Laptop)",
                    "Driver thiết bị ngoại vi tích hợp trên mainboard laptop (Touchpad I2C, màn hình cảm ứng, cảm biến xoay/vân tay) thao tác sai khóa đồng bộ ngắt.",
                    "Cập nhật driver Intel Serial IO / AMD GPIO, Touchpad và Chipset từ trang chủ hãng Laptop."),

                Meta("0x00000152", "bsod", "bsod", "bad",
                    "INVALID_PUSH_LOCK_FLAGS — Lỗi cờ khóa đồng bộ Push Lock trong nhân hoặc driver",
                    "Một driver truyền cờ bất hợp lệ vào API đồng bộ Push Lock hoặc cấu trúc khóa trong RAM bị lật bit.",
                    "Cập nhật driver hệ thống, chạy 'sfc /scannow' và kiểm tra RAM."),

                Meta("0x00000153", "bsod", "bsod", "bad",
                    "KERNEL_LOCK_ENTRY_LEAKED_ON_THREAD_TERMINATION — Luồng kết thúc nhưng bỏ sót khóa AutoBoost",
                    "Một luồng mức nhân bị kết thúc trong khi vẫn chưa giải phóng hết các mục khóa đồng bộ AutoBoost (do driver lỗi hoặc hỏng vùng nhớ RAM).",
                    "Cập nhật Windows, cập nhật driver mạng/âm thanh/VGA và chạy Test RAM."),

                Meta("0x00000162", "bsod", "bsod", "bad",
                    "KERNEL_AUTO_BOOST_INVALID_LOCK_RELEASE — Giải phóng khóa đồng bộ AutoBoost không hợp lệ",
                    "Luồng hệ thống cố mở khóa AutoBoost mà nó không sở hữu hoặc trạng thái khóa trong bộ nhớ bị sai lệch.",
                    "Chạy Test RAM kiểm tra lỗi bộ nhớ vật lý, cập nhật Windows và các driver bên thứ 3."),

                Meta("0x0000016C", "bsod", "bsod", "bad",
                    "INVALID_RUNDOWN_PROTECTION_FLAGS — Hỏng cờ bảo vệ vòng đời đối tượng nhân (Rundown Protection)",
                    "Cấu trúc ExAcquireRundownProtection bị truyền sai cờ hoặc bị ghi đè trên RAM.",
                    "Cập nhật các driver mạng/bảo mật và chạy Test RAM."),

                Meta("0x0000017B", "bsod", "hardware", "bad",
                    "PREVIOUS_IRQL_IS_NOT_VALID — Giá trị IRQL lưu trên ngăn xếp bị hỏng trước khi thoát hàm",
                    "Giá trị mức ngắt cũ lưu trên Kernel Stack bị biến đổi sang con số phi vật lý — thường do tràn ngăn xếp driver hoặc lỗi phần cứng CPU/RAM.",
                    "Tắt ép xung/Undervolt/XMP trong BIOS, chạy Test RAM và CPU Stress Test."),

                Meta("0x00000189", "bsod", "hardware", "bad",
                    "BAD_OBJECT_HEADER — Hỏng tiêu đề quản lý đối tượng nhân Windows (OBJECT_HEADER)",
                    "Vùng nhớ chứa tiêu đề đối tượng của Kernel bị ghi hỏng hoặc lật bit (nguyên nhân rất phổ biến là thanh RAM bị lỗi ô nhớ hoặc driver ghi tràn Pool).",
                    "Chạy ngay bài Test RAM kiểm tra từng thanh nhớ, sau đó chạy 'sfc /scannow' và cập nhật driver."),

                Meta("0x00000192", "bsod", "bsod", "bad",
                    "KERNEL_SECURITY_CHECK_AUTO_RECOVERY_FAILED — Tự khôi phục kiểm tra bảo mật nhân thất bại",
                    "Nhân Windows phát hiện hỏng cấu trúc dữ liệu bảo mật và không thể tự sửa chữa an toàn.",
                    "Chạy DISM + 'sfc /scannow', cập nhật driver và chạy Test RAM."),

                Meta("0x00000196", "bsod", "bsod", "bad",
                    "BAD_EXPOOL_FLAGS — Driver truyền cờ xin cấp phát bộ nhớ Executive Pool không hợp lệ",
                    "Một driver cũ hoặc không tương thích phiên bản Windows mới truyền tham số sai khi gọi hàm cấp phát bộ nhớ Pool.",
                    "Cập nhật hoặc gỡ bỏ driver thiết bị / phần mềm cũ vừa cài đặt trên máy."),

                Meta("0x000001C6", "bsod", "bsod", "bad",
                    "FAST_ERESOURCE_PRECONDITION_VIOLATION — Driver vi phạm điều kiện đồng bộ khóa Fast ERESOURCE",
                    "Một driver hệ thống tệp hoặc bộ lọc bảo mật gọi hàm khóa tài nguyên nhanh sai trạng thái IRQL hoặc sai luồng sở hữu.",
                    "Gỡ hoặc cập nhật phần mềm diệt virus / sao lưu bên thứ 3 và cập nhật Windows."),

                Meta("0x000000FA", "bsod", "net", "bad",
                    "HTTP_DRIVER_CORRUPTED — Trình điều khiển dịch vụ mạng HTTP mức nhân (http.sys) bị hỏng bộ nhớ",
                    "Driver http.sys bị một driver lọc mạng khác (Antivirus Web Shield, Firewall, Proxy/VPN) ghi đè làm hỏng vùng bộ nhớ.",
                    "Tắt thử tính năng Web Shield của Antivirus bên thứ 3, gỡ/cập nhật VPN và chạy 'sfc /scannow'."),

                Meta("0xC000007B", "bsod", "disk", "bad",
                    "STATUS_INVALID_IMAGE_FORMAT (Boot Error) — Tệp hệ thống/driver sai định dạng nhị phân PE 64-bit",
                    "Một tệp .sys/.dll quan trọng trong quá trình khởi động bị hỏng header nhị phân hoặc chép nhầm phiên bản 32-bit vào hệ thống 64-bit.",
                    "Dùng WinRE / USB cài Windows chạy lệnh 'sfc /scannow /offbootdir=C:\\ /offwindir=C:\\Windows' và kiểm tra S.M.A.R.T ổ cứng.")
            };
        }

        private static List<ErrorMeta> BuildEventCatalog()
        {
            return new List<ErrorMeta>
            {
                // ================= NGUỒN ĐIỆN, PIN, FAST STARTUP & KHỞI ĐỘNG =================
                Meta("Event 41", "event", "power", "bad",
                    "Kernel-Power 41 — Hệ thống sập nguồn hoặc khởi động lại bất thường",
                    "Sự kiện cốt lõi nhất để chẩn đoán sập máy (ghi nhận ở lần mở máy kế tiếp). LapTool tự động đọc XML tách rõ 4 kịch bản gốc: (1) BugcheckCode ≠ 0: máy tự khởi động lại do Màn hình xanh BSOD (kèm mã Hex); (2) PowerButtonTimestamp ≠ 0: người dùng nhấn giữ nút nguồn 4–10s tắt cưỡng bức (vì máy bị treo đơ trước đó); (3) SleepInProgress = true: máy sập nguồn/treo chết khi đang ngủ Sleep / Modern Standby; (4) BugcheckCode = 0 & PowerButton = 0: MẤT ĐIỆN CỨNG TỨC THỜI (pin laptop chai sập áp khi tải tăng, lỏng/thiếu công suất cục sạc hoặc PSU sụt áp 12V, quá nhiệt ngắt nóng, hoặc chạm chập VRM mainboard).",
                    "Đối chiếu đúng kịch bản được LapTool giải mã: nếu mất nguồn cứng (Bugcheck=0) → mở Stress Test thử tải CPU+GPU kết hợp kiểm tra độ chai Pin, công suất Sạc/PSU và nhiệt độ; nếu do giữ nút nguồn → xem các lỗi VGA/SSD/WHEA ngay sát mốc giờ đó."),

                Meta("Event 6008", "event", "power", "warn",
                    "EventLog 6008 — Xác nhận mốc thời gian chính xác lúc máy bị tắt ngang trước đó",
                    "Dịch vụ Event Log ghi lại thời điểm gần nhất hệ thống ngừng hoạt động đột ngột mà không qua quy trình Shut Down sạch.",
                    "Lấy mốc giờ nêu trong chi tiết Event 6008 đối chiếu với các sự kiện WHEA, Nhiệt độ, Ổ cứng hoặc Card đồ họa xuất hiện trong vòng 1–5 phút ngay trước đó để bắt đúng thủ phạm."),

                Meta("Event 109", "event", "power", "warn",
                    "Kernel-Power 109 — Trình quản lý nguồn nhân kích hoạt lệnh tắt máy (Pin cạn 0% / Quá nhiệt)",
                    "Kernel Power Manager ghi lại nguyên nhân phần cứng/hệ thống phát lệnh tắt máy. Đặc biệt chú ý khi ShutdownReason = 5 (Critical Battery — Pin sụt chạm ngưỡng cạn kiệt khẩn cấp) hoặc ShutdownReason = 6 (Thermal — Quá nhiệt ACPI buộc tắt máy).",
                    "Nếu máy tự tắt/ngủ đông khi pin vẫn báo còn 20–50% → cell pin đã bị chai nặng / lệch áp báo ảo (cần kiểm tra Wear Level pin hoặc thay pin); nếu do Thermal → vệ sinh tản nhiệt ngay."),

                Meta("Event 137", "event", "power", "bad",
                    "Kernel-Power 137 — Firmware BIOS làm sai lệch bộ nhớ vật lý khi thức dậy từ Sleep",
                    "Khi khôi phục từ chế độ ngủ chờ, BIOS không bảo toàn nguyên vẹn cấu trúc bộ nhớ phần cứng khiến Windows không thể tiếp tục phiên làm việc an toàn.",
                    "Nạp bản BIOS mới nhất từ hãng sản xuất máy, tắt tính năng Fast Startup và chạy Test RAM."),

                Meta("Event 29", "event", "power", "warn",
                    "Kernel-Boot 29 — Khởi động nhanh (Fast Startup) thất bại làm máy khởi động lại từ đầu",
                    "Windows nạp tệp trạng thái ngủ đông lai (hiberfil.sys) của tính năng Fast Startup không thành công (thường kèm mã 0xC00000D4 hoặc lỗi driver không chịu khôi phục), gây hiện tượng bật máy lên chớp tắt rồi khởi động lại lần 2.",
                    "Vào Control Panel → Power Options → Choose what the power buttons do → bỏ tích 'Turn on fast startup' (hoặc chạy lệnh 'powercfg /h off' nếu không dùng Hibernate) và cập nhật driver Chipset/VGA."),

                Meta("Event 12", "event", "power", "bad",
                    "HAL 12 / 13 — Lỗi firmware nền tảng / bộ đếm thời gian phần cứng khi thức dậy từ nguồn thấp",
                    "Hardware Abstraction Layer phát hiện lỗi đồng bộ đồng hồ phần cứng hoặc bảng firmware IOMMU/ACPI khi chuyển trạng thái nguồn.",
                    "Cập nhật BIOS/UEFI mới nhất từ nhà sản xuất bo mạch chủ / laptop và cài đủ driver Chipset."),

                // ================= MÀN HÌNH XANH, CRASH DUMP & LIVE KERNEL EVENT =================
                Meta("Event 1001", "event", "bsod", "bad",
                    "BugCheck / WER 1001 — Ghi nhận mã Stop Code Màn hình xanh (BSOD) & tệp Minidump",
                    "Sự kiện lưu trữ chính thức mã lỗi BSOD (ví dụ 0x00000116, 0x00000124, 0x0000001A...) cùng 4 tham số P1..P4 và đường dẫn tệp dump trong C:\\Windows\\Minidump, hoặc bản ghi chẩn đoán phần cứng LiveKernelEvent.",
                    "Xem mã Hex 0x... và phần giải mã tham số P1/P2 ngay trên dòng sự kiện để xác định chính xác linh kiện phần cứng hoặc driver gây sập máy."),

                Meta("Event 161", "event", "disk", "bad",
                    "volmgr 161 — Không thể tạo tệp Minidump lúc sập máy (Bằng chứng kinh điển rớt SSD hệ thống!)",
                    "Ngay khoảnh khắc Windows bị crash/BSOD, nhân hệ điều hành cố ghi file chẩn đoán xuống ổ C: nhưng ổ đĩa hoàn toàn biến mất/không phản hồi. Trong thực tế sửa chữa Laptop/PC, 'volmgr 161 + Kernel-Power 41' đi cặp với nhau là dấu hiệu đặc trưng nhất của việc Ổ CỨNG SSD HỆ THỐNG BỊ NGẮT KẾT NỐI ĐỘT NGỘT (gây sập Win và không còn ổ để ghi Dump).",
                    "1) Tắt máy tháo SSD M.2 / cáp SATA vệ sinh chân tiếp xúc và gắn chặt lại (kiểm tra ốc bắt M.2 hoặc miếng tản nhiệt đè cong SSD); 2) Kiểm tra nhiệt độ SSD dưới tải (controller quá 75–80°C sẽ tự ngắt bảo vệ); 3) Cập nhật firmware SSD, tắt PCIe Link State Power Management hoặc thay thử SSD khác."),

                Meta("Event 46", "event", "disk", "warn",
                    "volmgr 46 — Khởi tạo vùng ghi Crash Dump thất bại khi mở máy",
                    "Windows không thể chuẩn bị không gian ghi Minidump lúc boot — nguyên nhân chủ yếu do người dùng tắt hoàn toàn bộ nhớ ảo Pagefile trên ổ C:, ổ C: quá đầy hoặc bật mã hóa ảo hóa xung đột driver lưu trữ.",
                    "Bật lại Pagefile ở chế độ 'System managed size' trên ổ C: và dọn trống tối thiểu 15–20 GB trên phân vùng hệ thống."),

                Meta("LKE 141", "event", "gpu", "bad",
                    "LiveKernelEvent 141 / 117 — Treo phần cứng nhân GPU (VIDEO_ENGINE / TDR_TIMEOUT)",
                    "Windows Error Reporting ghi nhận nhân xử lý đồ họa GPU ngừng phản hồi quá hạn buộc DirectX phải reset nóng card màn hình (biểu hiện: đơ hình, nháy đen màn hình 1–3 giây, văng game/phần mềm đồ họa mà chưa sập sang màn hình xanh).",
                    "1) Dùng DDU trong Safe Mode gỡ sạch driver VGA và cài lại bản WHQL ổn định; 2) Kiểm tra nhiệt độ GPU & HotSpot bằng FurMark / GPU Stress Test; 3) Hạ ép xung GPU/VRAM (nếu có) và kiểm tra nguồn cấp PCIe."),

                Meta("LKE 142", "event", "gpu", "warn",
                    "LiveKernelEvent 142 — Ứng dụng bị chặn truy cập phần cứng GPU do gây treo TDR lặp lại",
                    "Một game hoặc ứng dụng đồ họa liên tục làm treo GPU nên Windows khóa quyền dựng hình phần cứng của tiến trình đó (VIDEO_TDR_APPLICATION_BLOCKED).",
                    "Cài sạch lại driver VGA bằng DDU, cập nhật bản vá game/phần mềm đồ họa và kiểm tra nhiệt độ VGA."),

                Meta("LKE 193", "event", "gpu", "warn",
                    "LiveKernelEvent 193 / 1A1 — Lỗi đồng bộ nội bộ nhân đồ họa DirectX / Win32k (LiveDump)",
                    "Hệ thống đồ họa dxgkrnl.sys (0x193) hoặc lời gọi giao diện win32k (0x1A1) bị trễ đồng bộ khi chuyển trạng thái hiển thị hoặc đánh thức màn hình.",
                    "Cập nhật cả hai bộ driver iGPU và dGPU, cập nhật BIOS và tắt thử Hardware-Accelerated GPU Scheduling."),

                Meta("LKE 1A8", "event", "gpu", "warn",
                    "LiveKernelEvent 1A8 / 1B8 — Lỗi xuất hình gây tối đen màn hình (Black Screen LiveDump)",
                    "DirectX (0x1A8) hoặc driver miniport màn hình (0x1B8) không bật kịp tấm nền hiển thị khi đổi độ phân giải/Hz, cắm màn hình rời hoặc thức dậy từ chế độ Sleep.",
                    "Cập nhật driver đồ họa iGPU/dGPU chuẩn WHQL, kiểm tra cáp xuất hình (HDMI/DP/cáp eDP laptop) và tắt thử Fast Startup / HDR."),

                Meta("LKE 144", "event", "net", "warn",
                    "LiveKernelEvent 144 — Lỗi giao tiếp phần cứng bộ điều khiển USB 3.0 (BUGCODE_USB3_DRIVER)",
                    "Bộ điều khiển USB 3.x (xHCI) gặp lỗi phần cứng hoặc thiết bị USB / Hub chuyển Type-C bị treo giao thức.",
                    "Rút kiểm tra các thiết bị USB 3.0 / Hub Type-C đang cắm, kiểm tra cổng USB và cập nhật driver Chipset/USB."),

                Meta("LKE 1D4", "event", "net", "warn",
                    "LiveKernelEvent 1D4 — Lỗi chip quản lý cổng USB Type-C / Sạc PD / Xuất hình (UCMUCSI_LIVEDUMP)",
                    "Trình quản lý kết nối USB Type-C (UcmUcsiCx.sys) gặp lỗi timeout từ firmware PD/EC trên mainboard khi thương lượng sạc nhanh USB-C hoặc xuất hình qua cổng Type-C.",
                    "Cập nhật BIOS/PD Firmware của laptop, tắt hẳn máy rút sạc nhấn giữ nút nguồn 25 giây để reset mạch EC/PD Type-C và thử cáp/Hub Type-C khác."),

                Meta("LKE 15E", "event", "net", "warn",
                    "LiveKernelEvent 15E — Card mạng Wi-Fi / LAN bị treo hàng đợi gói tin (NDIS LiveDump)",
                    "Ngăn xếp mạng NDIS phát hiện driver card mạng giữ gói tin quá hạn không trả về nên thu thập Live Dump và tự khởi tạo lại card mạng.",
                    "Cập nhật driver Wi-Fi / LAN mới nhất, tháo vệ sinh chân đồng card Wi-Fi M.2 và tắt chế độ tự ngắt điện tiết kiệm pin của card mạng."),

                Meta("LKE 15F", "event", "power", "warn",
                    "LiveKernelEvent 15F — Kẹt thiết bị ngăn laptop vào chế độ ngủ sâu Modern Standby",
                    "Connected Standby Watchdog ghi nhận máy không thể hạ xuống mức tiêu thụ điện thấp khi gập màn hình ngủ chờ (gây nóng máy âm ỉ và hao sạch pin).",
                    "Cập nhật BIOS, driver Wi-Fi/Bluetooth/Audio/VGA và kiểm tra thiết bị đánh thức máy bằng lệnh 'powercfg /sleepstudy'."),

                // ================= NHIỆT ĐỘ, XUNG NHỊP & EMBEDDED CONTROLLER =================
                Meta("Event 86", "event", "thermal", "bad",
                    "Kernel-Thermal 86 — TỰ TẮT NGUỒN KHẨN CẤP DO QUÁ NHIỆT (Critical Thermal Trip)",
                    "Nhiệt độ CPU hoặc vùng nhiệt ACPI trên mainboard vượt ngưỡng bảo vệ tối đa (thường 100–105°C), buộc hệ thống cắt nguồn khẩn cấp để cứu vi xử lý khỏi hư hỏng vật lý.",
                    "1) Vệ sinh sạch thảm bụi bít kín khe lá đồng tản nhiệt; 2) Thay keo tản nhiệt cao cấp hoặc tấm tản nhiệt pha PTM7950 (tránh keo khô/tràn); 3) Kiểm tra quạt tản nhiệt có quay đúng RPM và ống đồng dẫn nhiệt có bị xì mất chất lỏng dẫn nhiệt không."),

                Meta("Event 87", "event", "thermal", "bad",
                    "Kernel-Thermal 87 — Ngủ đông / Tắt máy cưỡng bức do chạm ngưỡng nhiệt bảo vệ ACPI",
                    "Cảm biến nhiệt độ báo vượt mức giới hạn an toàn khiến Windows buộc đưa máy vào trạng thái ngủ đông hoặc tắt máy khẩn cấp.",
                    "Kiểm tra ngay hoạt động quạt tản nhiệt trong tab Thông số / Quạt, vệ sinh tra keo tản nhiệt và kê thoáng khe hút gió đáy máy."),

                Meta("Event 88", "event", "thermal", "warn",
                    "Kernel-Thermal 88 — Hệ thống chủ động bóp hiệu năng do chạm ngưỡng nhiệt cảnh báo",
                    "Vùng nhiệt ACPI vượt mốc Passive Trip Point khiến Windows ép giảm xung nhịp và điện năng CPU để kìm nhiệt độ xuống.",
                    "Mở Stress Test kiểm tra nhiệt độ thực tế của CPU/GPU dưới tải và bảo dưỡng hệ thống tản nhiệt."),

                Meta("Event 37", "event", "thermal", "warn",
                    "Kernel-Processor-Power 37 — Firmware BIOS/EC đang khóa giới hạn xung nhịp CPU (BD PROCHOT)",
                    "BIOS hoặc chip EC chủ động khóa trần tần số CPU (nhiều máy Dell/HP/Lenovo bị ghim cứng ở 0.39 GHz – 0.79 GHz gây lag nặng). 3 nguyên nhân thực tế: (1) Sạc cắm vào thiếu công suất hoặc đứt chân kim nhận diện công suất sạc ID Pin (rất phổ biến trên sạc Dell/HP); (2) Pin laptop lỗi báo tín hiệu sai về EC; (3) Quá nhiệt mạch nguồn VRM.",
                    "1) Xem xung nhịp CPU (GHz) và công suất Sạc trong tab Tổng quan: nếu CPU bị ghim < 1.0 GHz, thử rút sạc chạy pin hoặc cắm thử một cục sạc zin đúng Watt khác; 2) Kiểm tra tình trạng Pin và nhiệt độ máy; 3) Cập nhật BIOS."),

                Meta("Event 13", "event", "power", "warn",
                    "ACPI 13 / 15 — Chip điều khiển nguồn/quạt Embedded Controller (EC) không phản hồi kịp",
                    "Driver ACPI gửi truy vấn đọc % pin, nhiệt độ hoặc tốc độ quạt xuống chip I/O EC trên mainboard laptop nhưng quá thời hạn không nhận được trả lời (gây khựng máy thoáng qua, quạt rú hoặc báo pin trễ).",
                    "Cập nhật BIOS & EC Firmware mới nhất của hãng Laptop; tránh mở đồng thời nhiều phần mềm đọc cảm biến/chỉnh quạt (HWiNFO, Armory Crate, Afterburner, FanControl) tranh chấp bus EC."),

                // ================= PHẦN CỨNG WHEA, RAM DIAGNOSTICS & TPM =================
                Meta("Event 18", "event", "hardware", "bad",
                    "WHEA-Logger 1 / 18 — LỖI PHẦN CỨNG NGHIÊM TRỌNG MỨC NHÂN (Fatal Hardware Error)",
                    "Báo cáo lỗi phần cứng không thể phục hồi từ Machine Check Architecture (MCA) của CPU hoặc bus hệ thống. Nếu lặp lại kèm 'Processor Core' và chỉ đích danh một 'APIC ID' → nhân vật lý đó của CPU bị thiếu điện áp VCore hoặc lỗi silicon (nguyên nhân số 1 khiến PC/Laptop tự tắt đen màn rồi tự khởi động lại ngay khi tải nặng hoặc vừa giảm tải).",
                    "1) Reset BIOS về mặc định (tắt ngay Curve Optimizer, Undervolt, PBO, XMP/EXPO); 2) Cập nhật BIOS mới nhất; 3) Kiểm tra nguồn PSU / VRM mainboard và chạy CPU Stress Test kiểm tra độ ổn định."),

                Meta("Event 19", "event", "hardware", "warn",
                    "WHEA-Logger 19 — Lỗi phần cứng trên CPU / Cache / RAM / Bus (Đã tự sửa nhưng cảnh báo đỏ!)",
                    "Phần cứng CPU, bộ nhớ Cache, Infinity Fabric/Ring Bus hoặc IMC RAM vừa phát sinh lỗi bit tín hiệu và mạch sửa lỗi phần cứng vừa cứu kịp. Máy khỏe mạnh bình thường phải có 0 lỗi WHEA 19; nếu xuất hiện lặp lại → hệ thống đang mất ổn định và sớm muộn sẽ văng game, hỏng file hoặc sập BSOD 0x124.",
                    "Hạ nhẹ xung nhịp RAM hoặc tắt XMP/EXPO để kiểm chứng, bớt mức Undervolt CPU, kiểm tra nhiệt độ CPU và chạy bài Test RAM."),

                Meta("Event 17", "event", "hardware", "warn",
                    "WHEA-Logger 17 — Lỗi truyền dữ liệu phần cứng trên đường mạch PCI Express (AER)",
                    "Thiết bị gắn trên khe PCIe (Card Wi-Fi M.2, SSD M.2 NVMe, Card VGA rời hoặc PCIe Root Port) gặp lỗi nhiễu/mất gói tin trên bus PCIe phải truyền lại. LapTool tự động đọc mã Vendor/Device ID trong XML để chỉ thẳng tên thiết bị PCIe đang bị lỗi!",
                    "1) Tháo vệ sinh sạch chân đồng thiết bị PCIe/M.2 được LapTool chỉ tên (hoặc bỏ cáp dựng VGA Riser kém chất lượng cắm thẳng VGA vào main để thử); 2) Vào Power Options tắt 'PCI Express → Link State Power Management'; 3) Cập nhật BIOS và driver Chipset."),

                Meta("Event 20", "event", "hardware", "bad",
                    "WHEA-Logger 20 — Lỗi phần cứng khối giao tiếp nội bộ AMD Northbridge / SoC Interconnect",
                    "Lỗi đường truyền nội bộ Infinity Fabric / Memory Controller tích hợp bên trong vi xử lý AMD Ryzen (thường do xung FCLK/RAM quá cao hoặc điện áp SoC không ổn định).",
                    "Đặt lại BIOS về mặc định (tắt EXPO/DOCP/PBO/Curve Optimizer), cập nhật BIOS AGESA mới nhất và kiểm tra RAM + CPU."),

                Meta("Event 47", "event", "hardware", "bad",
                    "WHEA-Logger 46 / 47 — Phần cứng xác nhận lỗi ô nhớ trực tiếp trên thanh RAM",
                    "Kiến trúc phần cứng WHEA và Memory Controller báo cáo lỗi dữ liệu trực tiếp từ mô-đun bộ nhớ vật lý (Event 46: lỗi nghiêm trọng không sửa được; Event 47: lỗi ô nhớ đã sửa ECC/cảnh báo suy hao).",
                    "Tắt nguồn, tháo vệ sinh chân tiếp xúc thanh RAM, tắt XMP/EXPO và chạy Test RAM từng thanh để xác định thanh hỏng thay thế."),

                Meta("Event 1201", "event", "hardware", "bad",
                    "MemoryDiagnostics 1101 / 1201 — Windows Memory Diagnostic khẳng định RAM HỎNG VẬT LÝ",
                    "Công cụ kiểm tra bộ nhớ cấp thấp trước khi vào Windows (mdsched.exe) đã quét trực tiếp các địa chỉ ô nhớ và kết luận thanh RAM trên máy bị lỗi phần cứng vật lý.",
                    "Đây là lỗi phần cứng chắc chắn trên thanh RAM (không thể sửa bằng cài lại Win): nếu máy có 2 thanh RAM, hãy tháo rời từng thanh test độc lập để tìm đúng thanh lỗi đem bảo hành hoặc thay mới."),

                Meta("Event 15", "event", "hardware", "warn",
                    "TPM / TPM-WMI 14 / 15 / 17 / 1796 — Lỗi chip bảo mật TPM 2.0 hoặc chứng chỉ Secure Boot",
                    "Mô-đun bảo mật phần cứng TPM 2.0 / fTPM gặp lỗi khởi tạo hoặc phản hồi trễ (gây hiện tượng máy khựng 1–2 giây trên AMD fTPM cũ, mất đăng nhập PIN/Vân tay Windows Hello, văng game yêu cầu Anti-Cheat TPM hoặc lỗi cập nhật Secure Boot DBX 1796).",
                    "Cập nhật bản BIOS mới nhất từ hãng sản xuất máy (chứa bản vá firmware fTPM/TPM 2.0) và cập nhật đầy đủ Windows Update."),

                // ================= CARD ĐỒ HỌA (VGA NVIDIA / AMD / INTEL) =================
                Meta("Event 4101", "event", "gpu", "warn",
                    "Display 4101 — Driver Card đồ họa bị treo phản hồi và vừa tự khởi động lại (TDR Reset)",
                    "Driver màn hình (nvlddmkm / amdkmdag / amdwddmg / igfx) ngừng phản hồi quá hạn nên Windows tự reset nóng driver. Biểu hiện thực tế: màn hình đứng hình rồi chớp đen 1–3 giây sau đó sáng lại, game/phần mềm dựng hình bị văng hoặc báo 'DXGI_ERROR_DEVICE_REMOVED / DEVICE_HUNG'.",
                    "1) Dùng DDU trong Safe Mode gỡ sạch driver cũ và cài bản WHQL ổn định; 2) Mở Stress Test chạy GPU Stress / FurMark theo dõi nhiệt độ GPU & HotSpot; 3) Kiểm tra đầu cắm nguồn PCIe VGA (dây nối chia chữ Y rất dễ sụt áp gây 4101); nếu bị liên tục cả khi lướt web nhẹ → nghi lỗi phần cứng GPU/VRAM."),

                Meta("Event 14", "event", "gpu", "bad",
                    "nvlddmkm 0 / 13 / 14 / 153 — Lỗi thực thi nhân phần cứng / Driver GPU NVIDIA",
                    "Kernel driver NVIDIA (nvlddmkm.sys) báo ngoại lệ trực tiếp từ GPU (Event 13/14: Graphics Exception / Bus Error; Event 153: lỗi hàng đợi lệnh TDR của GPU). Nguyên nhân: xung đột driver NVIDIA mới, ép xung/Undervolt GPU không ổn định, quá nhiệt HotSpot/VRAM, lỏng dây nguồn 12VHPWR/8-pin hoặc lỗi phần cứng chip GPU/VRAM.",
                    "1) Dùng DDU gỡ sạch trong Safe Mode và cài lại bản driver NVIDIA WHQL ổn định (hoặc bản Studio Driver); 2) Trong NVIDIA Control Panel đặt Power Management Mode = 'Prefer maximum performance' để thử; 3) Kiểm tra giắc nguồn VGA, khe PCIe và chạy FurMark kiểm tra nhiệt độ/rác hình."),

                // ================= Ổ CỨNG (SSD / NVME / HDD / STORPORT / NTFS) =================
                Meta("Event 7", "event", "disk", "bad",
                    "Disk 7 — Phát hiện khối nhớ chết (Bad Block / Bad Sector vật lý) trên ổ cứng!",
                    "Trình điều khiển đĩa xác nhận một khối dữ liệu vật lý trên ổ SSD/HDD bị hỏng không thể đọc/ghi (chi tiết sự kiện chỉ rõ \\Device\\Harddisk0\\DR0 là Disk 0, DR1 là Disk 1...).",
                    "1) SAO LƯU DỮ LIỆU QUAN TRỌNG NGAY LẬP TỨC khi ổ vẫn còn nhận; 2) Mở tab Thông số → Lưu trữ kiểm tra chỉ số S.M.A.R.T (Reallocated Sectors, Current Pending Sectors, Media and Data Integrity Errors); 3) Thay thế ổ cứng mới để tránh mất dữ liệu và treo/sập Win."),

                Meta("Event 11", "event", "disk", "bad",
                    "Disk 11 / 154 — Lỗi phần cứng mạch điều khiển (Controller) hoặc đường truyền cáp ổ cứng",
                    "Driver phát hiện lỗi giao tiếp phần cứng trên cổng kết nối với ổ đĩa (Event 11: Controller Error; Event 154: IO Operation Failed due to Hardware Error) — rất hay do cáp SATA lỏng/hỏng, khe M.2 bám bụi oxy hóa hoặc controller của SSD bị lỗi.",
                    "Tắt máy, thay sợi cáp SATA mới (trên PC) hoặc tháo SSD M.2 vệ sinh chân đồng cắm chặt lại; kiểm tra S.M.A.R.T ổ đĩa. Nếu đổi khe/cáp vẫn báo lỗi → hỏng mạch controller trên ổ cứng."),

                Meta("Event 51", "event", "disk", "warn",
                    "Disk 51 — Cảnh báo lỗi đọc/ghi phân trang dữ liệu (Paging I/O Error) trên ổ đĩa",
                    "Phát sinh lỗi I/O trong lúc Windows đọc hoặc ghi trang bộ nhớ xuống ổ đĩa. Lưu ý: nếu xảy ra trên ổ gắn ngoài (Harddisk1/2...) lúc rút nóng USB thì không đáng ngại; nếu xảy ra lặp lại trên Disk 0 (ổ hệ thống) → dấu hiệu sớm của SSD/HDD xuống cấp hoặc lỏng kết nối.",
                    "Xem tên ổ đĩa (Disk 0 hay ổ ngoài) được giải mã trên sự kiện, kiểm tra bảng S.M.A.R.T của ổ đó trong tab Thông số và vệ sinh lại cáp/khe cắm."),

                Meta("Event 52", "event", "disk", "bad",
                    "Disk 52 — Cảnh báo khẩn cấp S.M.A.R.T: Ổ cứng sắp hỏng hoàn toàn!",
                    "Firmware tự chẩn đoán của ổ SSD/HDD vừa bật cờ S.M.A.R.T Predict Failure báo hiệu tuổi thọ chip nhớ NAND hoặc cơ học đầu đọc đã tới giới hạn nguy hiểm.",
                    "Sao lưu toàn bộ dữ liệu ra ổ khác ngay lập tức và tiến hành thay ổ cứng mới."),

                Meta("Event 153", "event", "disk", "warn",
                    "Disk / stornvme 153 — Lệnh đọc/ghi ổ cứng bị trễ quá hạn phải thử lại (I/O Retry — Gây Disk 100%)",
                    "Ổ cứng phản hồi lệnh đọc/ghi quá chậm nên Windows phải hủy và gửi lại lệnh I/O tại địa chỉ khối LBA đó. Đây là nguyên nhân trực tiếp gây hiện tượng 'Active Time 100% (Disk 100%)' nhưng tốc độ Read/Write = 0 MB/s, máy đơ khựng 3–15 giây rồi chạy tiếp. Thường do SSD DRAM-less bị đầy/quá nóng, chip NAND lão hóa đọc chậm hoặc cáp SATA chập chờn.",
                    "1) Mở tab Thông số → Lưu trữ kiểm tra nhiệt độ SSD, S.M.A.R.T và bấm 'Đo tốc độ' để kiểm tra tốc độ thực tế; 2) Chừa trống tối thiểu 15–20% dung lượng SSD; 3) Vệ sinh khe M.2/thay cáp SATA và cập nhật firmware SSD."),

                Meta("Event 157", "event", "disk", "bad",
                    "Disk 157 — Ổ đĩa bị ngắt kết nối đột ngột khỏi hệ thống (Surprise Removal)",
                    "Một ổ đĩa biến mất ngang khỏi bus lưu trữ mà không qua lệnh ngắt an toàn. Nếu là USB/ổ di động người dùng rút trực tiếp thì bình thường; nhưng nếu là Disk 0 / ổ SSD-HDD gắn trong máy → ổ bị sập nguồn controller do quá nhiệt, lỏng ốc M.2 hoặc lỏng giắc nguồn SATA.",
                    "Nếu xảy ra với ổ gắn trong máy: kiểm tra ngay ốc bắt cố định khe M.2 / dây nguồn SATA, theo dõi nhiệt độ SSD khi tải nặng và kiểm tra sức khỏe S.M.A.R.T."),

                Meta("Event 129", "event", "disk", "bad",
                    "stornvme / storahci / iaStor 129 — Ổ cứng treo cứng buộc Windows phát lệnh Reset cổng lưu trữ!",
                    "SSD NVMe hoặc ổ SATA ngừng trả lời hoàn toàn trong 15–30 giây khiến toàn bộ Windows đơ cứng chuột/cửa sổ (Not Responding), buộc driver lưu trữ phải phát lệnh Bus Reset để cứu máy (hoặc sập sang BSOD 0x133 / 0xEF nếu reset thất bại).",
                    "1) Vào Control Panel → Power Options → Change advanced power settings → tắt 'PCI Express → Link State Power Management' (fix triệt để lỗi xung đột ngủ ASPM trên nhiều SSD NVMe); 2) Kiểm tra nhiệt độ SSD, tháo vệ sinh gắn lại khe M.2; 3) Cập nhật firmware SSD + driver Chipset/Intel RST; nếu vẫn treo → lỗi controller SSD cần thay ổ."),

                Meta("Event 504", "event", "disk", "warn",
                    "storport 504 / 513 / 549 — Hàng đợi lệnh lưu trữ ổ cứng hoàn tất quá chậm (High Disk Latency)",
                    "Tầng lưu trữ StorPort cảnh báo một yêu cầu đọc/ghi ổ đĩa mất thời gian phản hồi cao bất thường (hàng trăm ms tới vài giây), báo hiệu ổ SSD bị nghẽn bộ đệm SLC/quá nhiệt hoặc ổ HDD bị yếu cơ.",
                    "Kiểm tra nhiệt độ SSD, dung lượng trống còn lại, chỉ số S.M.A.R.T và chạy bài đo tốc độ ổ cứng trong tab Thông số."),

                Meta("Event 50", "event", "disk", "bad",
                    "NTFS 50 / 140 — Ghi dữ liệu đệm xuống ổ đĩa thất bại ({Delayed Write Failed})",
                    "Hệ thống tệp NTFS không thể đẩy dữ liệu từ RAM Cache xuống ổ cứng vì ổ đĩa vừa bị rớt kết nối, khóa ghi (Read-Only khi SSD chết NAND) hoặc gặp vùng lỗi I/O — gây mất dữ liệu đang lưu.",
                    "Kiểm tra ngay S.M.A.R.T ổ cứng (đặc biệt cờ Read-Only / Critical Warning trên SSD NVMe), kiểm tra kết nối vật lý ổ đĩa và sao lưu dữ liệu."),

                Meta("Event 55", "event", "disk", "bad",
                    "NTFS 55 / 98 / 137 — Cấu trúc bảng tệp NTFS trên phân vùng bị lỗi (Corrupt / Dirty Volume)",
                    "Hệ thống phát hiện sai lệch trong bảng quản lý tệp NTFS trên ổ đĩa (Event 55: hỏng cấu trúc tệp; Event 98: phân vùng cần quét sửa lỗi; Event 137: lỗi khôi phục giao dịch Transaction Log NTFS) — thường xuất hiện sau khi mất điện đột ngột hoặc ổ có Bad Sector.",
                    "Kiểm tra S.M.A.R.T ổ cứng trước để đảm bảo ổ không bị hỏng vật lý, sau đó mở CMD quyền Admin chạy 'chkdsk C: /f' (hoặc ký tự ổ tương ứng) để sửa sạch cấu trúc tệp."),

                // ================= MẠNG WI-FI/BLUETOOTH, USB, TRÀN BỘ NHỚ & ỨNG DỤNG =================
                Meta("Event 2004", "event", "hardware", "warn",
                    "Resource-Exhaustion 2004 — Chạm trần 100% RAM & Pagefile (Tràn bộ nhớ ảo gây văng App / Đen màn)",
                    "Tổng bộ nhớ cam kết (Commit Charge = RAM + Pagefile) đã cạn sạch 100%. Khi xảy ra Event 2004, Windows buộc giết nóng các tiến trình ngốn bộ nhớ nhất (game, Chrome, phần mềm đồ họa) và thậm chí làm reset cả trình vẽ màn hình gây chớp đen màn hình vài giây (rất hay bị nhầm với lỗi hỏng VGA trên máy 8GB/16GB RAM bị tắt Pagefile!).",
                    "1) Mở System Properties → Advanced → Performance Settings → Advanced → Virtual Memory → tích chọn 'Automatically manage paging file size for all drives' (tuyệt đối không tắt Pagefile kể cả máy 16–32GB RAM); 2) Đóng bớt tab/ứng dụng ngốn RAM được nêu tên hoặc nâng cấp thêm thanh RAM."),

                Meta("Event 5002", "event", "net", "warn",
                    "Netwtw / rtwlane / mtkwl 5002 / 5005 / 5007 / 5010 — Card Wi-Fi bị treo phần cứng & tự reset",
                    "Driver Card Wi-Fi M.2 (Intel Netwtw10/12/14 như AX200/AX201/AX211/9560, hoặc Realtek/MediaTek MT7921) báo chip Wi-Fi ngừng phản hồi firmware buộc Windows tự khởi tạo lại card — biểu hiện là rớt mạng đột ngột hoặc mất hẳn biểu tượng Wi-Fi trên khay hệ thống.",
                    "1) Tắt máy tháo card Wi-Fi M.2 dùng gôm tẩy vệ sinh sạch hai mặt chân đồng (cực kỳ hiệu quả trên Laptop Gaming đặt card Wi-Fi nằm dưới khe SSD nóng như Asus TUF / Acer Nitro / Legion); 2) Cập nhật driver Wi-Fi mới nhất; 3) Trong Device Manager → Wi-Fi Adapter → Power Management bỏ tích 'Allow the computer to turn off this device to save power'."),

                Meta("Event 10400", "event", "net", "warn",
                    "NDIS 10400 — Giao diện Card mạng LAN / Wi-Fi bị treo nên hệ thống vừa tự Reset mạch mạng",
                    "Ngăn xếp mạng NDIS phát hiện card mạng ngừng xử lý gói tin truyền/nhận quá hạn nên tự phát lệnh Reset phần cứng card mạng.",
                    "Cập nhật driver LAN / Wi-Fi mới nhất, kiểm tra đầu dây cáp mạng RJ45 hoặc vệ sinh chân tiếp xúc card Wi-Fi M.2."),

                Meta("Event 17 (BTHUSB)", "event", "net", "warn",
                    "BTHUSB 17 / 18 / 34 — Chip Bluetooth tích hợp bị lỗi phần cứng hoặc rớt khỏi nhánh USB nội bộ",
                    "Mô-đun Bluetooth (nằm chung trên card Wi-Fi M.2 nhưng đi qua đường tín hiệu USB nội bộ trên mainboard) ngừng phản hồi và bị Windows gỡ nạp khiến mất biểu tượng Bluetooth hoặc đứt kết nối tai nghe/chuột Bluetooth.",
                    "1) Thực hiện xả tĩnh điện mạch EC/USB (Shut down hẳn máy, rút sạc, nhấn giữ nút nguồn 25–30 giây rồi bật lại — cách khắc phục chuẩn của Intel/ASUS/Lenovo khi mất Bluetooth); 2) Cài lại driver Bluetooth + Wi-Fi và tắt tự ngắt điện tiết kiệm pin cho Bluetooth trong Device Manager."),

                Meta("Event 219", "event", "net", "warn",
                    "Kernel-PnP 219 / 411 — Thiết bị ngoại vi gặp lỗi nạp driver hoặc xung đột khởi tạo PnP",
                    "Event 411 báo một thiết bị phần cứng gặp sự cố cấu hình/driver không thể hoạt động (dấu chấm than vàng trong Device Manager); Event 219 báo driver khung WudfRd chờ thiết bị khởi động chậm.",
                    "Mở tab 'Cài Driver' trong LapTool để quét tức thì xem có thiết bị nào đang báo lỗi chấm than vàng hoặc thiếu driver trong Device Manager và cài đặt bổ sung."),

                Meta("Event 1000", "event", "net", "warn",
                    "Application Error 1000 — Ứng dụng hoặc tiến trình hệ thống bị văng đột ngột (App Crash)",
                    "Tiến trình bị đóng cưỡng bức kèm tên module gây lỗi. Giải mã Exception chuẩn: 0xC0000005 (Access Violation — lỗi bộ nhớ/driver VGA/RAM lỗi bit); 0xC0000409 (Stack Buffer Overrun); 0xC0000374 (Heap Corruption); 0xC0000006 (In-Page Error — lỗi đọc ổ cứng); 0xC000001D (Illegal Instruction — CPU thiếu AVX hoặc OC/Undervolt lỗi); 0xE0434352 (Lỗi .NET). ĐẶC BIỆT: nếu tiến trình crash là dwm.exe → gây tối đen màn hình do lỗi VGA!",
                    "1) Mở kho Cài ứng dụng cài gói Visual C++ Redistributable All-in-One & DirectX, cập nhật driver VGA; 2) Nếu nhiều phần mềm/trình duyệt/game khác nhau liên tục tự văng mã 0xC0000005 hoặc 0xC0000374 → dấu hiệu rất rõ của RAM lỗi hoặc CPU không ổn định, cần chạy Test RAM & CPU Stress Test ngay."),

                Meta("Event 1002", "event", "net", "warn",
                    "Application Hang 1002 — Ứng dụng bị treo cứng không phản hồi (Not Responding)",
                    "Luồng giao diện chính của phần mềm bị kẹt không xử lý thông điệp Windows — nguyên nhân phần cứng thường gặp là ổ cứng bị nghẽn (Disk 100% / Event 129, 153) hoặc thiếu bộ nhớ RAM.",
                    "Kiểm tra tốc độ đọc/ghi & S.M.A.R.T ổ cứng SSD, kiểm tra dung lượng RAM trống và cập nhật phần mềm."),

                Meta("Event 33", "event", "net", "warn",
                    "SideBySide 33 / 59 — Phần mềm không mở được do thiếu thư viện Visual C++ Runtime",
                    "Windows không thể tạo ngữ cảnh kích hoạt (Activation Context) cho ứng dụng vì máy thiếu gói thư viện Microsoft.VC80/VC90/VC140 CRT hoặc tệp manifest của phần mềm bị hỏng.",
                    "Vào tab 'Cài ứng dụng' trong LapTool tích cài bộ Visual C++ Redistributable (2005–2022 x86 & x64) hoặc cài lại phần mềm bị báo lỗi."),

                Meta("Event 7034", "event", "net", "warn",
                    "Service Control Manager 7031 / 7034 — Dịch vụ nền của Windows bị sập đột ngột",
                    "Một Windows Service quan trọng đang chạy ngầm bị tắt bất ngờ ngoài dự kiến do hỏng tệp hệ thống, thiếu thư viện hoặc xung đột phần mềm bảo mật.",
                    "Mở CMD quyền Admin chạy lệnh 'DISM /Online /Cleanup-Image /RestoreHealth' và 'sfc /scannow' để sửa chữa tệp hệ thống Windows.")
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
            return ScanFiltered(days, -1);
        }

        public Dictionary<string, object> ScanFiltered(int days, int eventId)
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

            var issues = new List<string>();
            var channels = new[] { "System", "Application", "Setup", "Microsoft-Windows-Kernel-PnP/Configuration",
                "Microsoft-Windows-DriverFrameworks-UserMode/Operational", "Microsoft-Windows-Diagnostics-Performance/Operational" };
            // Separate levels so a warning flood cannot hide errors. Keep XPath small.
            foreach (string channel in channels)
            {
                var filters = new List<string>();
                if (eventId >= 0) filters.Add("EventID=" + eventId);
                else
                {
                    filters.Add("Level=1 or Level=2");
                    filters.Add("Level=3");
                    if (channel == "Application") filters.Add("(Level=4 or Level=0) and EventID=1001");
                    if (channel == "System") filters.Add("(Level=4 or Level=0) and (EventID=41 or EventID=109 or EventID=137 or EventID=6008 or EventID=1001 or EventID=1101 or EventID=1201)");
                }
                foreach (string filter in filters)
                {
                    string query = "*[System[TimeCreated[timediff(@SystemTime) <= " + ms + "] and (" + filter + ")]]";
                    if (!ReadLog(channel, query, 1500, events, issues, eventId >= 0, ref hardShutdowns, ref forceBtnOff,
                        ref sleepCrashes, ref hasVolmgr161, ref hasRamHardwareHit, ref hasOom2004)) break;
                }
            }
            int rawCount = events.Count;
            events.Sort((a,b) => String.CompareOrdinal((string)b["tsSort"], (string)a["tsSort"]));
            var groups = new Dictionary<Tuple<string,string,string,int,int,string>,Dictionary<string,object>>();
            var compact = new List<Dictionary<string,object>>();
            counts["other"] = 0;
            foreach (var ev in events)
            {
                var key = Tuple.Create(((string)ev["tsSort"]).Substring(0,12), (string)ev["log"], (string)ev["provider"],
                    (int)ev["id"], (int)ev["level"], (string)ev["signature"]);
                ev.Remove("signature");
                Dictionary<string,object> prev;
                if (groups.TryGetValue(key, out prev))
                {
                    prev["repeat"] = (int)prev["repeat"] + 1;
                    ((List<string>)prev["records"]).Add((string)ev["record"]);
                    continue;
                }
                groups[key] = ev;
                ev["repeat"] = 1;
                ev["records"] = new List<string> { (string)ev["record"] };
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
                diagNotes.Add("Cảnh báo phần cứng RAM: Phát hiện bằng chứng lỗi ô nhớ vật lý trên thanh RAM → Cần tắt XMP/EXPO và chạy Test RAM hoặc tháo test từng thanh để thay thế.");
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
                diagNotes.Add("Phát hiện " + counts["bsod"] + " sự kiện Màn hình xanh (BSOD)" + (minidumps.Count > 0 ? (" kèm " + minidumps.Count + " tệp Minidump lưu trên ổ C:") : "") + " → Xem mã Stop Code 0x... và giải mã tham số P1/P2 bên dưới để xác định đúng nguyên nhân.");
            }
            if (counts["hardware"] > 0 && !hasRamHardwareHit)
            {
                if (hasOom2004 && counts["hardware"] == 1)
                    diagNotes.Add("Phát hiện tràn bộ nhớ ảo (RAM + Pagefile chạm 100%) → Bật lại Pagefile tự động trên ổ SSD hoặc nâng cấp thêm RAM.");
                else
                    diagNotes.Add("Phát hiện " + counts["hardware"] + " cảnh báo phần cứng (WHEA CPU/RAM/PCIe, TPM hoặc tràn bộ nhớ) → Kiểm tra chi tiết nhân APIC / thiết bị PCIe bên dưới.");
            }
            if (counts["gpu"] > 0)
            {
                diagNotes.Add("Phát hiện " + counts["gpu"] + " sự kiện treo / reset Driver Card đồ họa (TDR / LiveKernelEvent) → Gỡ sạch driver VGA bằng DDU cài bản WHQL và chạy GPU Stress Test.");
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

            if (eventId >= 0 || issues.Count > 0 || events.Count > 0)
                headline = "Đã đọc " + rawCount + " bản ghi phù hợp, gộp thành " + events.Count + " mục. Mức lỗi Windows không tự xác nhận hỏng phần cứng.";
            if (issues.Count > 0 && verdict == "good") verdict = "warn";
            return new Dictionary<string, object>
            {
                { "ok", true },
                { "days", days },
                { "channels", channels }, { "issues", issues }, { "rawCount", rawCount }, { "eventId", eventId },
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

        private static bool CanDiagnose(string provider, int id)
        {
            // Event IDs are only meaningful within their provider.
            switch (provider.ToLowerInvariant())
            {
                case "microsoft-windows-kernel-power": return id == 41 || id == 109 || id == 137 || id == 86 || id == 87 || id == 88;
                case "microsoft-windows-kernel-boot": return id == 29;
                case "microsoft-windows-hal": return id == 12 || id == 13;
                case "eventlog": return id == 6008;
                case "microsoft-windows-wer-systemerrorreporting" : case "bugcheck": return id == 1000 || id == 1001;
                case "volmgr": return id == 46 || id == 161;
                case "microsoft-windows-kernel-thermal": return id == 86 || id == 87 || id == 88;
                case "microsoft-windows-kernel-processor-power": return id == 37;
                case "acpi": return id == 13 || id == 15;
                case "microsoft-windows-whea-logger": return id == 1 || id == 17 || id == 18 || id == 19 || id == 20 || id == 46 || id == 47;
                case "microsoft-windows-memorydiagnostics-results": return id == 1101 || id == 1201;
                case "microsoft-windows-tpm-wmi" : case "tpm": return id == 14 || id == 15 || id == 17 || id == 1796;
                case "display": return id == 4101;
                case "nvlddmkm": return id == 0 || id == 13 || id == 14 || id == 153;
                case "amdkmdag" : case "amdwddmg" : case "atikmdag" : case "igfx" : case "igdkmdn64": return id == 2 || id == 4101;
                case "disk": return id == 7 || id == 11 || id == 51 || id == 52 || id == 153 || id == 154 || id == 157;
                case "stornvme" : case "storahci" : case "iastora" : case "iastorac" : case "iastorvd" : case "nvme" : case "storport": return id == 129 || id == 153 || id == 504 || id == 513 || id == 549;
                case "ntfs": return id == 50 || id == 55 || id == 98 || id == 137 || id == 140;
                case "microsoft-windows-resource-exhaustion-detector": return id == 2004;
                case "ndis": return id == 10400;
                case "bthusb" : case "bthmini": return id == 17 || id == 18 || id == 34;
                case "microsoft-windows-kernel-pnp": return id == 411;
                case "service control manager": return id == 7031 || id == 7034;
                case "application error": return id == 1000;
                case "application hang": return id == 1002;
                case "sidebyside": return id == 33 || id == 59;
                case "windows error reporting": return id == 1001;
                default: return id == 5002 || id == 5005 || id == 5007 || id == 5010;
            }
        }

        private bool ReadLog(
            string logName, string xpath, int maxItems, List<Dictionary<string, object>> output,
            List<string> issues, bool exactId,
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
                    int n = 0, failed = 0;
                    EventRecord rec;
                    while ((rec = reader.ReadEvent()) != null)
                    using (rec)
                    {
                        if (++n > maxItems)
                        {
                            issues.Add(logName + " có hơn " + maxItems + " bản ghi trong một nhóm. Lọc theo ID hoặc giảm số ngày để xem thêm.");
                            break;
                        }
                        try
                        {
                            int level = rec.Level ?? 0;
                            int id = rec.Id;
                            string provider = rec.ProviderName ?? "";
                            string raw = "";
                            try { raw = rec.FormatDescription() ?? ""; } catch (Exception) { }
                            var dt = rec.TimeCreated ?? DateTime.MinValue;
                            Dictionary<string, object> item = null;
                            if (CanDiagnose(provider,id))
                            {
                                try { item = AnalyzeRecord(rec, logName, raw, ref hardShutdowns, ref forceBtnOff, ref sleepCrashes, ref hasVolmgr161, ref hasRamHardwareHit, ref hasOom2004); }
                                catch (Exception) { failed++; }
                            }
                            if (item == null)
                            {
                                if (!exactId && (level < 1 || level > 3)) continue;
                                if (String.IsNullOrWhiteSpace(raw))
                                {
                                    try { raw = String.Join(" · ", rec.Properties.Select(x => Convert.ToString(x.Value)).Where(x => x.Length > 0)); } catch { }
                                }
                                string msg = raw.Replace("\r", " ").Replace("\n", " ").Trim();
                                item = new Dictionary<string,object> {
                                    {"id",id},{"log",logName},{"provider",provider},{"cat","other"},
                                    {"sev",level==1?"bad":level==2?"error":level==3?"warn":"info"},
                                    {"time",dt.ToString("dd/MM/yyyy HH:mm:ss")},{"tsSort",dt.ToString("yyyyMMddHHmmss")},
                                    {"title",provider},{"codeBadge","Event "+id},
                                    {"cause","Chưa có quy tắc chẩn đoán cho nguồn và mã này."},
                                    {"fix","Đối chiếu thời điểm và Record ID trong Event Viewer."},
                                    {"raw",msg.Length > 1600 ? msg.Substring(0,1600)+"…" : msg}
                                };
                            }
                            if (level == 1) item["sev"] = "bad";
                            item["level"] = level;
                            item["record"] = Convert.ToString(rec.RecordId, CultureInfo.InvariantCulture);
                            item["signature"] = raw.Length > 0 ? raw : "#" + item["record"];
                            output.Add(item);
                        }
                        catch (Exception) { failed++; }
                    }
                    if (failed > 0) issues.Add(logName + ": " + failed + " bản ghi không đọc hoặc giải mã được đầy đủ.");
                }
                return true;
            }
            catch (Exception ex)
            {
                issues.Add(logName + ": " + ex.Message);
                return false;
            }
        }

        private Dictionary<string, object> AnalyzeRecord(
            EventRecord rec,
            string logName, string rawMsg,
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
            string xml = "";
            try { xml = rec.ToXml() ?? ""; } catch { }

            // Bỏ qua Windows Error Reporting 1001 thông thường (chỉ giữ LiveKernelEvent phần cứng hoặc BlueScreen)
            if (string.Equals(prov, "Windows Error Reporting", StringComparison.OrdinalIgnoreCase) && id == 1001)
            {
                return AnalyzeWerLiveKernelOrBsod(id, prov, dt, logName, rawMsg, xml, ref hasRamHardwareHit);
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

            // 1. KERNEL-POWER 41 / 109 / 137 & KERNEL-BOOT 29 & HAL 12/13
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
                        stopCode = FormatBugCheckHex(code32);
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
                        if (IsDefiniteRamBugcheck(stopCode, p1))
                            hasRamHardwareHit = true;
                    }
                    else if (pwrBtn > 0)
                    {
                        module = "Giữ nút nguồn tắt cứng";
                        title = "Kernel-Power 41 — Ấn giữ nút nguồn tắt cưỡng bức (Forced Power-Off)";
                        cause = "Người dùng đã ấn giữ nút nguồn vật lý 4–10 giây để tắt máy (PowerButtonTimestamp ≠ 0). Thường do máy bị đơ cứng màn hình/chuột trước đó không thể Shut Down bình thường.";
                        fix = "Xem các sự kiện Treo VGA (4101/nvlddmkm/LKE 141), Reset ổ cứng (129/153) hoặc WHEA ngay trước thời điểm này để tìm thủ phạm gây đơ máy.";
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
                    // ShutdownReason alone does not establish a battery or thermal fault.
                    ulong reason = ExtractXmlULong(xml, "ShutdownReason");
                    if (reason != 5 && reason != 6) return null;
                    cat = "power";
                    sev = "info";
                    paramInfo = "ShutdownReason=" + reason;
                    title = "Kernel-Power 109 — Windows bắt đầu quá trình tắt máy";
                    cause = "Bản ghi này chưa đủ để kết luận lỗi pin hoặc quá nhiệt.";
                    fix = "Đối chiếu các sự kiện nguồn và nhiệt độ cùng thời điểm.";
                }
            }
            else if (prov.IndexOf("Kernel-Boot", StringComparison.OrdinalIgnoreCase) >= 0 && id == 29)
            {
                cat = "power";
                sev = "warn";
                string errSt = ExtractExceptionCode(rawMsg, xml);
                if (!string.IsNullOrEmpty(errSt)) paramInfo = "Status " + errSt;
                module = "Fast Startup (hiberfil.sys)";
                title = "Kernel-Boot 29 — Khởi động nhanh (Fast Startup) thất bại làm máy khởi động lại";
                cause = "Windows không thể khôi phục phiên khởi động nhanh từ tệp hiberfil.sys" + (!string.IsNullOrEmpty(errSt) ? (" (mã lỗi " + errSt + ")") : "") + " do driver thiết bị không tương thích chế độ ngủ đông lai.";
                fix = "Tắt tính năng Fast Startup trong Control Panel → Power Options và cập nhật driver Chipset / VGA.";
            }
            else if (prov.IndexOf("Microsoft-Windows-HAL", StringComparison.OrdinalIgnoreCase) >= 0 && (id == 12 || id == 13))
            {
                cat = "power";
                sev = "warn";
                module = "HAL / Firmware Watchdog";
                title = "HAL " + id + " — Cảnh báo đồng bộ phần cứng BIOS / IOMMU khi chuyển nguồn";
                cause = "Tầng phần cứng HAL ghi nhận lỗi đồng bộ bộ đếm thời gian hoặc bảng IOMMU của BIOS khi chuyển trạng thái nguồn.";
                fix = "Cập nhật BIOS mới nhất cho bo mạch chủ / laptop và cài đặt driver Chipset chính hãng.";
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
                    if (IsDefiniteRamBugcheck(norm, p1))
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
                    fix = "Tháo vệ sinh và cắm chặt lại SSD M.2 / cáp SATA, theo dõi nhiệt độ SSD khi tải nặng, tắt PCIe Link State Power Management, cập nhật firmware SSD và kiểm tra S.M.A.R.T.";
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
                fix = "Vệ sinh bụi khe tản nhiệt, thay keo tản nhiệt chất lượng cao (hoặc PTM7950) và kiểm tra quạt tản nhiệt ngay lập tức.";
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
                    cause = "Thiết bị trên bus PCIe gặp lỗi truyền gói tin phần cứng (AER Correctable/Uncorrectable). Thường do bụi/lỏng khe cắm M.2 Wi-Fi, SSD NVMe, khe VGA rời/cáp Riser hoặc chế độ tiết kiệm điện ASPM xung đột.";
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
                    title = "WHEA-Logger 19 — Lỗi phần cứng trên CPU / Bus / RAM (Đã tự sửa nhưng nguy hiểm)";
                    cause = "CPU hoặc Bus bộ nhớ vừa phát sinh lỗi tín hiệu phần cứng và tự sửa được" + (!string.IsNullOrEmpty(apic) ? (" tại nhân logic APIC #" + apic) : "") + " — dấu hiệu không ổn định do xung RAM XMP/EXPO quá cao, Undervolt quá sâu hoặc nhiệt độ cao.";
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
                bool isPass = string.Equals(resType, "Pass", StringComparison.OrdinalIgnoreCase) || rawMsg.IndexOf("no errors", StringComparison.OrdinalIgnoreCase) >= 0;
                if (isPass && !string.Equals(resType, "Fail", StringComparison.OrdinalIgnoreCase)) return null;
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
            else if ((prov.IndexOf("TPM", StringComparison.OrdinalIgnoreCase) >= 0) && (id == 14 || id == 15 || id == 17 || id == 1796))
            {
                cat = "hardware";
                sev = "warn";
                module = "TPM 2.0 / Secure Boot";
                title = prov + " " + id + " — Cảnh báo giao tiếp chip bảo mật TPM / Secure Boot";
                cause = id == 1796
                    ? "Cập nhật danh sách chứng chỉ thu hồi Secure Boot (DBX) gặp lỗi do phân vùng EFI đầy hoặc BIOS cũ."
                    : "Mô-đun bảo mật phần cứng TPM 2.0 / fTPM phản hồi lỗi hoặc timeout (có thể gây khựng máy, văng Anti-Cheat hoặc hỏi lại mã PIN/BitLocker).";
                fix = "Cập nhật bản BIOS mới nhất từ hãng sản xuất bo mạch chủ / laptop và cập nhật Windows Update.";
            }
            // 8. GPU / DISPLAY (NVIDIA / AMD / INTEL TDR)
            else if (id == 4101 || prov.IndexOf("nvlddmkm", StringComparison.OrdinalIgnoreCase) >= 0 || prov.IndexOf("amdkmdag", StringComparison.OrdinalIgnoreCase) >= 0 || prov.IndexOf("amdwddmg", StringComparison.OrdinalIgnoreCase) >= 0 || prov.IndexOf("atikmdag", StringComparison.OrdinalIgnoreCase) >= 0 || prov.IndexOf("igdkmdn64", StringComparison.OrdinalIgnoreCase) >= 0)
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
            // 9. Ổ CỨNG & STORPORT & NTFS
            else if (id == 7 || id == 11 || id == 50 || id == 51 || id == 52 || id == 55 || id == 98 || id == 129 || id == 137 || id == 140 || id == 153 || id == 154 || id == 157 || id == 504 || id == 513 || id == 549)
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
                    cause = "Hệ điều hành không thể ghi dữ liệu từ bộ đệm xuống ổ đĩa do ổ cứng bị treo, khóa Read-Only hoặc rớt kết nối tạm thời.";
                    fix = "Kiểm tra kết nối vật lý ổ cứng, xem S.M.A.R.T và sao lưu dữ liệu.";
                }
                else if (id == 55 || id == 98 || id == 137)
                {
                    sev = (id == 55) ? "bad" : "warn";
                    title = "NTFS " + id + " — Lỗi cấu trúc hệ thống tệp trên phân vùng" + (!string.IsNullOrEmpty(devName) ? (" (" + devName + ")") : "");
                    cause = "Cấu trúc bảng tệp NTFS bị hỏng (thường là hệ quả sau một lần mất điện/tắt cứng máy hoặc ổ cứng có Bad Sector).";
                    fix = "Kiểm tra S.M.A.R.T ổ cứng trước, sau đó mở CMD quyền Admin chạy lệnh 'chkdsk C: /f'.";
                }
                else if (id == 504 || id == 513 || id == 549)
                {
                    sev = "warn";
                    title = "storport " + id + " — Ổ cứng phản hồi lệnh đọc/ghi trễ bất thường (High Latency)" + (!string.IsNullOrEmpty(devName) ? (" (" + devName + ")") : "");
                    cause = "Yêu cầu I/O xuống ổ đĩa mất quá nhiều thời gian để hoàn tất, gây hiện tượng khựng đơ ứng dụng (do SSD quá nhiệt, tràn cache hoặc NAND xuống cấp).";
                    fix = "Kiểm tra nhiệt độ ổ đĩa, dung lượng trống, S.M.A.R.T và đo tốc độ thực tế trong tab Thông số.";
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
            // 10. CARD MẠNG WI-FI / LAN / BLUETOOTH / KERNEL-PNP / SERVICE CRASH
            else if (prov.IndexOf("BTHUSB", StringComparison.OrdinalIgnoreCase) >= 0 || prov.IndexOf("BTHMINI", StringComparison.OrdinalIgnoreCase) >= 0)
            {
                cat = "net";
                sev = "warn";
                module = "Bluetooth USB Bus";
                codeBadge = "Event " + id + " (BTH)";
                title = prov + " " + id + " — Mô-đun Bluetooth gặp lỗi phần cứng hoặc mất kết nối USB nội bộ";
                cause = "Chip Bluetooth (tích hợp trên card Wi-Fi M.2) ngừng phản hồi hoặc rớt nguồn trên nhánh USB nội bộ khiến mất Bluetooth / đứt kết nối thiết bị.";
                fix = "Tắt hẳn máy, rút sạc, nhấn giữ nút nguồn 25 giây để xả tĩnh điện reset mạch Bluetooth; cập nhật driver Bluetooth và tắt tự ngắt điện tiết kiệm pin trong Device Manager.";
            }
            else if (prov.IndexOf("Kernel-PnP", StringComparison.OrdinalIgnoreCase) >= 0 && id == 411)
            {
                cat = "net";
                sev = "warn";
                string pnpDev = ExtractXmlString(xml, "DeviceInstanceId");
                if (!string.IsNullOrEmpty(pnpDev)) module = pnpDev;
                title = "Kernel-PnP 411 — Thiết bị phần cứng gặp sự cố khởi tạo Driver";
                cause = "Windows phát hiện một thiết bị phần cứng gặp lỗi cấu hình hoặc xung đột driver khi khởi động" + (!string.IsNullOrEmpty(pnpDev) ? (" (" + pnpDev + ")") : "") + ".";
                fix = "Mở tab 'Cài Driver' trong LapTool để kiểm tra thiết bị nào đang báo chấm than vàng trong Device Manager và cài lại driver chuẩn.";
            }
            else if (prov.IndexOf("Service Control Manager", StringComparison.OrdinalIgnoreCase) >= 0 && (id == 7031 || id == 7034))
            {
                cat = "net";
                sev = "warn";
                string svcName = ExtractXmlString(xml, "param1");
                if (!string.IsNullOrEmpty(svcName)) module = svcName;
                title = "Service " + id + " — Dịch vụ hệ thống bị sập bất ngờ" + (!string.IsNullOrEmpty(svcName) ? (" (" + svcName + ")") : "");
                cause = "Một dịch vụ chạy nền của Windows dừng đột ngột ngoài dự kiến do lỗi tệp hệ thống, thiếu bộ nhớ hoặc xung đột phần mềm.";
                fix = "Chạy lệnh 'DISM /Online /Cleanup-Image /RestoreHealth' và 'sfc /scannow' để kiểm tra toàn vẹn tệp Windows.";
            }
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
            // 11. SIDEBYSIDE (33 / 59) & APPLICATION CRASH (1000) & HANG (1002)
            else if (prov.IndexOf("SideBySide", StringComparison.OrdinalIgnoreCase) >= 0 && (id == 33 || id == 59))
            {
                cat = "net";
                sev = "warn";
                string appPath = ExtractAppName(rawMsg, xml);
                if (!string.IsNullOrEmpty(appPath)) module = appPath;
                title = "SideBySide " + id + " — Ứng dụng thiếu thư viện Visual C++ Runtime" + (!string.IsNullOrEmpty(appPath) ? (" (" + appPath + ")") : "");
                cause = "Phần mềm không thể khởi chạy vì thiếu gói thư viện Microsoft Visual C++ Redistributable tương ứng hoặc hỏng file cấu hình manifest.";
                fix = "Mở tab 'Cài ứng dụng' trong LapTool để cài gói Visual C++ Redistributable All-in-One (x86 & x64).";
            }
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
                    fix = "Cài đủ bộ thư viện Visual C++ Runtime & DirectX, cập nhật ứng dụng/driver VGA. Lưu ý: nếu nhiều phần mềm khác nhau liên tục tự văng mã 0xC0000005 / 0xC0000374 → chạy Test RAM ngay.";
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

        private Dictionary<string, object> AnalyzeWerLiveKernelOrBsod(
            int id,
            string prov,
            DateTime dt,
            string logName,
            string rawMsg,
            string xml,
            ref bool hasRamHardwareHit)
        {
            string combined = rawMsg + " " + xml;
            bool isLke = combined.IndexOf("LiveKernelEvent", StringComparison.OrdinalIgnoreCase) >= 0;
            bool isBsod = combined.IndexOf("BlueScreen", StringComparison.OrdinalIgnoreCase) >= 0;
            if (!isLke && !isBsod) return null;

            // Trích xuất mã P1 của WER 1001 (LiveKernelEvent hoặc BlueScreen)
            string p1Code = "";
            var mP1 = Regex.Match(combined, @"P1:\s*(?:0x)?([0-9a-fA-F]{1,8})\b", RegexOptions.IgnoreCase);
            if (mP1.Success) p1Code = mP1.Groups[1].Value.ToLowerInvariant().TrimStart('0');
            else
            {
                var mXml = Regex.Match(xml, @"<Data>(?:0x)?(141|117|142|144|15e|15f|193|1a1|1a8|1b8|1d4|1f5)</Data>", RegexOptions.IgnoreCase);
                if (mXml.Success) p1Code = mXml.Groups[1].Value.ToLowerInvariant();
            }
            if (p1Code == "") p1Code = "";

            if (isLke)
            {
                string cat = "gpu";
                string sev = "bad";
                string upCode = p1Code.ToUpperInvariant();
                string badge = string.IsNullOrEmpty(upCode) ? "LiveKernel" : ("LKE " + upCode);
                string title;
                string cause;
                string fix;

                if (p1Code == "141" || p1Code == "117")
                {
                    title = "LiveKernelEvent " + upCode + " — Treo phần cứng nhân GPU (TDR Timeout)";
                    cause = "Card đồ họa ngừng phản hồi lệnh dựng hình buộc Windows reset nóng nhân GPU (gây chớp đen màn hình, văng game/ứng dụng đồ họa mà chưa sập sang BSOD).";
                    fix = "Gỡ sạch driver VGA bằng DDU cài bản WHQL ổn định, kiểm tra nhiệt độ GPU/HotSpot và chạy FurMark kiểm tra độ ổn định chip VGA/VRAM.";
                }
                else if (p1Code == "142")
                {
                    sev = "warn";
                    title = "LiveKernelEvent 142 — Ứng dụng bị chặn truy cập GPU do gây treo TDR lặp lại";
                    cause = "Một ứng dụng/game làm treo driver màn hình liên tiếp nên Windows khóa quyền truy cập phần cứng đồ họa của ứng dụng đó.";
                    fix = "Cài lại driver VGA sạch bằng DDU, cập nhật game/phần mềm đồ họa và kiểm tra nhiệt độ GPU.";
                }
                else if (p1Code == "144")
                {
                    cat = "net";
                    sev = "warn";
                    title = "LiveKernelEvent 144 — Lỗi phần cứng cổng USB 3.0 / Hub Type-C";
                    cause = "Bộ điều khiển USB 3.x phát hiện thiết bị USB hoặc Hub chuyển Type-C bị lỗi giao tiếp phần cứng.";
                    fix = "Rút kiểm tra thiết bị USB / Hub Type-C đang gắn và cập nhật driver Chipset/USB.";
                }
                else if (p1Code == "1d4")
                {
                    cat = "net";
                    sev = "warn";
                    title = "LiveKernelEvent 1D4 — Lỗi chip quản lý cổng USB Type-C / Sạc PD (UCSI)";
                    cause = "Trình điều khiển cổng USB Type-C (UcmUcsiCx.sys) gặp lỗi timeout từ firmware PD/EC khi cắm sạc Type-C, Dock hoặc xuất hình.";
                    fix = "Cập nhật BIOS/PD Firmware của máy, tắt máy rút sạc giữ nút nguồn 25 giây để reset mạch Type-C và thử cáp/sạc khác.";
                }
                else if (p1Code == "15e")
                {
                    cat = "net";
                    sev = "warn";
                    title = "LiveKernelEvent 15E — Card mạng Wi-Fi / LAN bị treo gói tin (NDIS LiveDump)";
                    cause = "Driver card mạng giữ gói tin quá hạn không phản hồi nên Windows tạo Live Dump và khởi tạo lại giao diện mạng.";
                    fix = "Cập nhật driver Wi-Fi/LAN mới nhất, vệ sinh chân đồng card Wi-Fi M.2 và tắt chế độ tự ngắt điện tiết kiệm pin.";
                }
                else if (p1Code == "15f")
                {
                    cat = "power";
                    sev = "warn";
                    title = "LiveKernelEvent 15F — Kẹt thiết bị ngăn máy vào chế độ ngủ sâu Modern Standby";
                    cause = "Một thiết bị/driver giữ khóa nguồn không cho hệ thống hạ xuống trạng thái ngủ tiết kiệm điện sâu khi gập máy.";
                    fix = "Cập nhật BIOS, driver Wi-Fi/Bluetooth/VGA và kiểm tra bằng lệnh 'powercfg /sleepstudy'.";
                }
                else if (p1Code == "1a8" || p1Code == "1b8" || p1Code == "193" || p1Code == "1a1")
                {
                    sev = "warn";
                    title = "LiveKernelEvent " + upCode + " — Lỗi đồng bộ xuất hình / Đen màn hình (DirectX / Win32k)";
                    cause = "Hệ thống con hiển thị DirectX / Win32k hoặc driver màn hình không bật kịp tín hiệu xuất hình khi chuyển chế độ hoặc thức dậy từ Sleep.";
                    fix = "Cập nhật cả driver iGPU lẫn dGPU, kiểm tra cáp màn hình và tắt thử Fast Startup.";
                }
                else if (p1Code == "1f5")
                {
                    cat = "disk";
                    sev = "warn";
                    title = "LiveKernelEvent 1F5 — Ứng dụng treo cứng không thể tắt do kẹt lệnh I/O mức nhân";
                    cause = "Tiến trình bị treo cứng trong chế độ nhân (thường do chờ lệnh đọc/ghi từ ổ cứng hoặc thiết bị ngoại vi bị đơ) khiến Task Manager không thể đóng.";
                    fix = "Kiểm tra S.M.A.R.T & kết nối ổ cứng (xem có kèm lỗi stornvme 129 / Disk 153 không) và cập nhật driver lưu trữ.";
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
                    { "params", string.IsNullOrEmpty(upCode) ? "" : ("Code 0x" + upCode) },
                    { "title", title },
                    { "cause", cause },
                    { "fix", fix },
                    { "raw", shortMsg }
                };
            }

            if (isBsod && !string.IsNullOrEmpty(p1Code))
            {
                string norm = NormalizeHex32("0x" + p1Code);
                ErrorMeta bm = LookupBsodMeta(norm);
                string title = bm != null
                    ? ("WER BlueScreen " + norm + " — " + bm.Title)
                    : ("WER BlueScreen " + norm + " — Báo cáo lỗi Màn hình xanh Windows");
                string cause = bm != null ? bm.Cause : ("Windows Error Reporting ghi nhận sự cố dừng hệ thống với mã Stop Code " + norm + ".");
                string fix = bm != null ? bm.Fix : "Kiểm tra RAM, S.M.A.R.T ổ cứng, cập nhật driver và xem tệp dump trong C:\\Windows\\Minidump.";

                if (norm == "0x0000012B") hasRamHardwareHit = true;

                string shortMsg = rawMsg.Replace("\r\n", " ").Replace("\n", " ").Trim();
                if (shortMsg.Length > 340) shortMsg = shortMsg.Substring(0, 340) + "…";

                return new Dictionary<string, object>
                {
                    { "time", dt.ToString("dd/MM/yyyy HH:mm:ss") },
                    { "tsSort", dt.ToString("yyyyMMddHHmmss") },
                    { "id", id },
                    { "log", logName },
                    { "provider", "WER BlueScreen" },
                    { "cat", "bsod" },
                    { "sev", "bad" },
                    { "codeBadge", norm },
                    { "stopCode", norm },
                    { "module", ExtractDumpFileName(combined) },
                    { "params", "" },
                    { "title", title },
                    { "cause", cause },
                    { "fix", fix },
                    { "raw", shortMsg }
                };
            }

            return null;
        }

        private static bool IsDefiniteRamBugcheck(string normCode, ulong p1)
        {
            if (string.Equals(normCode, "0x0000012B", StringComparison.OrdinalIgnoreCase))
                return true;
            if (string.Equals(normCode, "0x0000001A", StringComparison.OrdinalIgnoreCase) &&
                (p1 == 0x41790 || p1 == 0x41791 || p1 == 0x41792 || p1 == 0x41793 || p1 == 0x41284 || p1 == 0x41287 || p1 == 0x61941))
                return true;
            return false;
        }

        private static string FormatBugCheckHex(uint code32)
        {
            return "0x" + code32.ToString("X8");
        }

        private static ErrorMeta LookupBsodMeta(string normHex)
        {
            if (string.IsNullOrEmpty(normHex)) return null;
            ErrorMeta bm;
            if (BsodCatalog.TryGetValue(normHex, out bm)) return bm;
            // Tương thích biến thể minidump 0x1000007E -> 0x0000007E, 0x1000008E -> 0x0000008E, 0x100000EA -> 0x000000EA, 0x100000D1 -> 0x000000D1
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
                if (p1 == 0x0) return "[Giải mã P1=0x0: Lỗi Machine Check (MCE) trực tiếp từ nhân/Cache CPU hoặc sụt áp VCore] " + baseCause;
                if (p1 == 0x1) return "[Giải mã P1=0x1: Lỗi phần cứng đã sửa vượt ngưỡng an toàn (Corrected Error)] " + baseCause;
                if (p1 == 0x3) return "[Giải mã P1=0x3: Ngắt phần cứng khẩn cấp Non-Maskable Interrupt (NMI)] " + baseCause;
                if (p1 == 0x4) return "[Giải mã P1=0x4: Lỗi thiết bị trên đường truyền PCI Express — Card VGA rời, SSD NVMe hoặc Wi-Fi] " + baseCause;
                if (p1 == 0x5) return "[Giải mã P1=0x5: Lỗi phần cứng trên bus PCI / PCI-X] " + baseCause;
                if (p1 == 0x7) return "[Giải mã P1=0x7: Lỗi khởi tạo phần cứng nghiêm trọng ngay trong giai đoạn BOOT] " + baseCause;
                if (p1 == 0x10) return "[Giải mã P1=0x10: Device Driver Error Source — Rất đặc trưng của lỗi Controller SSD NVMe!] " + baseCause;
            }
            else if (string.Equals(code, "0x0000007A", StringComparison.OrdinalIgnoreCase) || string.Equals(code, "0x00000077", StringComparison.OrdinalIgnoreCase))
            {
                uint st = (uint)(p2 & 0xFFFFFFFFUL);
                if (st == 0 && (p1 & 0xC0000000UL) == 0xC0000000UL) st = (uint)(p1 & 0xFFFFFFFFUL);
                if (st == 0xC000009CU || st == 0xC000016AU) return "[Giải mã Status 0x" + st.ToString("X8") + ": Ổ cứng bị Bad Sector / lỗi ô nhớ NAND vật lý!] " + baseCause;
                if (st == 0xC000009DU || st == 0xC000000EU) return "[Giải mã Status 0x" + st.ToString("X8") + ": Ổ cứng bị rớt kết nối đột ngột / lỏng khe M.2 hoặc cáp SATA!] " + baseCause;
                if (st == 0xC0000185U) return "[Giải mã Status 0xC0000185: Lỗi giao tiếp phần cứng I/O trên cổng ổ cứng] " + baseCause;
                if (st == 0xC0000483U) return "[Giải mã Status 0xC0000483: Hỏng dữ liệu phần cứng trên thiết bị lưu trữ] " + baseCause;
                if (st == 0xC0000010U) return "[Giải mã Status 0xC0000010: Controller ổ cứng từ chối gói lệnh I/O không hợp lệ] " + baseCause;
            }
            else if (string.Equals(code, "0x0000001A", StringComparison.OrdinalIgnoreCase))
            {
                if (p1 == 0x41790 || p1 == 0x41791 || p1 == 0x41792 || p1 == 0x41793 || p1 == 0x61941 || p1 == 0x41284 || p1 == 0x41287)
                    return "[Giải mã P1=0x" + p1.ToString("X") + ": Hỏng bảng trang phần cứng (Page Table) — Khả năng rất cao thanh RAM bị lỗi ô nhớ vật lý!] " + baseCause;
                if (p1 == 0x3F)
                    return "[Giải mã P1=0x3F: Sai mã kiểm tra toàn vẹn CRC khi đọc dữ liệu từ Pagefile trên ổ cứng / RAM!] " + baseCause;
            }
            else if (string.Equals(code, "0x00000133", StringComparison.OrdinalIgnoreCase))
            {
                if (p1 == 0x0) return "[Giải mã P1=0x0: Một driver đơn lẻ bị treo tác vụ DPC quá thời gian quy định] " + baseCause;
                if (p1 == 0x1) return "[Giải mã P1=0x1: Toàn nhân bị kẹt liên tục ở mức ngắt DISPATCH_LEVEL do bão ngắt phần cứng/driver] " + baseCause;
            }
            else if (string.Equals(code, "0x0000009F", StringComparison.OrdinalIgnoreCase))
            {
                if (p1 == 0x3) return "[Giải mã P1=0x3: Thiết bị phần cứng chặn gói lệnh chuyển nguồn Sleep/Shutdown quá lâu] " + baseCause;
                if (p1 == 0x4) return "[Giải mã P1=0x4: Quá hạn đồng bộ trạng thái nguồn PnP khi tắt máy / ngủ chờ] " + baseCause;
                if (p1 == 0x5 || p1 == 0x6) return "[Giải mã P1=0x" + p1.ToString("X") + ": Thiết bị treo chuyển nguồn Directed Power Fx trong chế độ Modern Standby] " + baseCause;
            }
            else if (string.Equals(code, "0x00000139", StringComparison.OrdinalIgnoreCase))
            {
                if (p1 == 0x2 || p1 == 0x5 || p1 == 0x25) return "[Giải mã P1=0x" + p1.ToString("X") + ": Ghi tràn bộ đệm ngăn xếp (Stack Cookie Overrun)] " + baseCause;
                if (p1 == 0x3) return "[Giải mã P1=0x3: Hỏng danh sách liên kết kép CORRUPT_LIST_ENTRY — Thường do driver mạng/âm thanh/bảo mật bên thứ 3] " + baseCause;
                if (p1 == 0x6 || p1 == 0xA || p1 == 0x2F) return "[Giải mã P1=0x" + p1.ToString("X") + ": Vi phạm Control Flow Guard (CFG) do driver/phần mềm hook sai con trỏ hàm] " + baseCause;
                if (p1 == 0x12) return "[Giải mã P1=0x12: Hỏng cấu trúc vùng nhớ Heap cục bộ] " + baseCause;
                if (p1 == 0x1D) return "[Giải mã P1=0x1D: Hỏng cấu trúc cây cân bằng Red-Black Tree — Rất hay do thanh RAM lỗi hoặc xung XMP cao!] " + baseCause;
            }
            else if (string.Equals(code, "0x0000007F", StringComparison.OrdinalIgnoreCase))
            {
                if (p1 == 0x8) return "[Giải mã P1=0x8: Double Fault — Tràn ngăn xếp nhân hoặc lỗi phần cứng CPU/RAM] " + baseCause;
                if (p1 == 0x0) return "[Giải mã P1=0x0: Lỗi chia cho 0 (Divide-by-Zero) trong mã mức nhân] " + baseCause;
                if (p1 == 0x6) return "[Giải mã P1=0x6: Invalid Opcode — CPU gặp mã lệnh rác do RAM/Cache lật bit] " + baseCause;
                if (p1 == 0xD) return "[Giải mã P1=0xD: General Protection Fault — Truy cập địa chỉ bộ nhớ vi phạm bảo vệ CPU] " + baseCause;
            }
            else if (string.Equals(code, "0x0000001E", StringComparison.OrdinalIgnoreCase) ||
                     string.Equals(code, "0x0000003B", StringComparison.OrdinalIgnoreCase) ||
                     string.Equals(code, "0x0000007E", StringComparison.OrdinalIgnoreCase) ||
                     string.Equals(code, "0x1000007E", StringComparison.OrdinalIgnoreCase))
            {
                uint ex = (uint)(p1 & 0xFFFFFFFFUL);
                if (ex == 0xC0000005U) return "[Giải mã P1=0xC0000005: Lỗi vi phạm truy cập bộ nhớ (Access Violation) trong driver hoặc do RAM lỗi bit] " + baseCause;
                if (ex == 0xC000001DU) return "[Giải mã P1=0xC000001D: Tập lệnh CPU bất hợp pháp (Illegal Instruction) do OC/Undervolt CPU hoặc lỗi RAM] " + baseCause;
                if (ex == 0xC0000096U) return "[Giải mã P1=0xC0000096: Thực thi lệnh đặc quyền CPU sai ngữ cảnh] " + baseCause;
                if (ex == 0x80000003U) return "[Giải mã P1=0x80000003: Điểm ngắt khẳng định lỗi nội bộ (Breakpoint / Assert)] " + baseCause;
            }
            else if (string.Equals(code, "0x00000119", StringComparison.OrdinalIgnoreCase))
            {
                if (p1 == 0x1) return "[Giải mã P1=0x1: Driver màn hình báo cáo mã đồng bộ Fence ID không hợp lệ] " + baseCause;
                if (p1 == 0x2) return "[Giải mã P1=0x2: Driver thất bại khi gửi gói lệnh xuống GPU — Hay gặp khi GPU quá nhiệt/sụt áp/lỗi phần cứng] " + baseCause;
                if (p1 == 0x5) return "[Giải mã P1=0x5: Lỗi phản hồi hàng đợi phần cứng trên nhân GPU] " + baseCause;
            }
            else if (string.Equals(code, "0x0000010E", StringComparison.OrdinalIgnoreCase))
            {
                if (p1 == 0x2D) return "[Giải mã P1=0x2D: Lỗi ánh xạ vùng nhớ PCIe Host Aperture — Thường xảy ra khi thức dậy từ chế độ Sleep] " + baseCause;
                if (p1 == 0x33) return "[Giải mã P1=0x33: Thu hồi thiết bị đồ họa khi vẫn còn vùng nhớ VRAM chưa giải phóng] " + baseCause;
                if (p1 == 0x37) return "[Giải mã P1=0x37: Không thể khóa trang bộ nhớ VRAM trong lúc khôi phục treo GPU (TDR)] " + baseCause;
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
                return "Lỗi tràn bộ đệm ngăn xếp bảo mật (0xC0000409 Stack Buffer Overrun / __fastfail)" + modPart + " — tiến trình tự ngắt khẩn cấp để bảo vệ bộ nhớ.";
            if (up.EndsWith("C0000374"))
                return "Lỗi hỏng vùng nhớ cấp phát động (0xC0000374 Heap Corruption)" + modPart + " — thường do xung đột plugin/driver hoặc thanh RAM không ổn định.";
            if (up.EndsWith("C0000006"))
                return "Lỗi không đọc được tệp thực thi từ ổ đĩa (0xC0000006 In-Page I/O Error)" + modPart + " — dấu hiệu ổ cứng chứa ứng dụng bị lỗi đọc hoặc đứt kết nối ổ mạng LAN.";
            if (up.EndsWith("C000001D"))
                return "Lỗi tập lệnh CPU không hợp lệ (0xC000001D Illegal Instruction)" + modPart + " — phần mềm yêu cầu tập lệnh AVX/AVX2 hoặc CPU ép xung/undervolt không ổn định.";
            if (up.EndsWith("C00000FD"))
                return "Lỗi tràn ngăn xếp đệ quy (0xC00000FD Stack Overflow)" + modPart + ".";
            if (up.EndsWith("C0000142") || up.EndsWith("C000007B"))
                return "Lỗi khởi tạo thư viện DLL sai kiến trúc 32-bit/64-bit (" + excCode + ")" + modPart + " — cần cài lại bộ Visual C++ Runtime & DirectX.";
            if (up.EndsWith("E0434352"))
                return "Ngoại lệ chưa bắt của nền tảng .NET Runtime (0xE0434352)" + modPart + " — thiếu cấu hình hoặc lỗi ứng dụng .NET.";
            if (up.EndsWith("E06D7363"))
                return "Ngoại lệ Microsoft C++ Exception chưa được bắt (0xE06D7363)" + modPart + ".";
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
            else if (v.Contains("10EC")) name = "Realtek LAN / Wi-Fi / Card Reader";
            else if (v.Contains("14C3")) name = "MediaTek Wi-Fi";
            else if (v.Contains("17CB") || v.Contains("168C")) name = "Qualcomm / Atheros Wi-Fi";
            else if (v.Contains("14E4")) name = "Broadcom LAN / Wi-Fi";
            else if (v.Contains("144D")) name = "SSD Samsung NVMe";
            else if (v.Contains("15B7")) name = "SSD WD / SanDisk NVMe";
            else if (v.Contains("1987")) name = "SSD Phison NVMe";
            else if (v.Contains("126F")) name = "SSD Silicon Motion NVMe";
            else if (v.Contains("1CC1")) name = "SSD ADATA NVMe";
            else if (v.Contains("1E0F")) name = "SSD Kioxia NVMe";
            else if (v.Contains("1344")) name = "SSD Micron / Crucial NVMe";
            else if (v.Contains("1C5C")) name = "SSD SK hynix NVMe";
            else if (v.Contains("2646")) name = "SSD Kingston NVMe";
            else if (v.Contains("1E4B")) name = "SSD YMTC / Maxio NVMe";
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
            var m = Regex.Match(rawMsg + " " + xml, @"\b(nvlddmkm|amdkmdag|amdwddmg|atikmdag|igdkmdn64|igdkmd64|igfx|BasicDisplay)\b", RegexOptions.IgnoreCase);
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
