using System;
using System.Collections.Generic;
using System.Diagnostics.Eventing.Reader;
using System.Linq;
using System.Text.RegularExpressions;
using System.Xml;

namespace LapDoctor
{
    /// <summary>
    /// Đọc Windows Event Viewer (System + Application) siêu tốc bằng EventLogReader (XPath),
    /// lọc các mã lỗi quan trọng gây tắt đột ngột / BSOD / quá nhiệt / lỗi SSD / VGA / WHEA
    /// và cung cấp từ điển tra cứu 45+ mã lỗi Laptop/PC bằng tiếng Việt.
    /// </summary>
    public class EventLogService
    {
        public class ErrorMeta
        {
            public string Code;       // "Event 41" or "0x00000116"
            public string Kind;       // "event" or "bsod"
            public string Category;   // power, bsod, thermal, hardware, gpu, disk, net
            public string Severity;   // bad, warn, info
            public string Title;
            public string Cause;
            public string Fix;
        }

        private static readonly Dictionary<string, ErrorMeta> BsodCatalog = BuildBsodCatalog();
        private static readonly List<ErrorMeta> EventCatalog = BuildEventCatalog();

        private static Dictionary<string, ErrorMeta> BuildBsodCatalog()
        {
            var list = new List<ErrorMeta>
            {
                new ErrorMeta { Code="0x00000124", Kind="bsod", Category="hardware", Severity="bad", Title="WHEA_UNCORRECTABLE_ERROR", Cause="Lỗi phần cứng nghiêm trọng (CPU, Mainboard, khe PCIe/VGA, RAM hoặc quá nhiệt nặng).", Fix="Kiểm tra nhiệt độ CPU/GPU, test RAM & CPU Stress, tắt Undervolt/OC, kiểm tra nguồn & mainboard." },
                new ErrorMeta { Code="0x00000116", Kind="bsod", Category="gpu", Severity="bad", Title="VIDEO_TDR_FAILURE", Cause="Card đồ họa (VGA) bị treo và Windows không thể reset driver (nvlddmkm / amdkmdag / igfx).", Fix="Dùng DDU gỡ sạch và cài lại driver VGA bản ổn định; nếu vẫn bị khi tải nhẹ → nghi lỗi chip VGA/VRAM." },
                new ErrorMeta { Code="0x00000119", Kind="bsod", Category="gpu", Severity="bad", Title="VIDEO_SCHEDULER_INTERNAL_ERROR", Cause="Lỗi bộ lập lịch đồ họa GPU, xung đột driver VGA hoặc lỗi VRAM.", Fix="Cập nhật driver VGA + Windows Update; chạy GPU Stress kiểm tra artifact/nhiệt độ." },
                new ErrorMeta { Code="0x0000010E", Kind="bsod", Category="gpu", Severity="bad", Title="VIDEO_MEMORY_MANAGEMENT_INTERNAL", Cause="Lỗi quản lý bộ nhớ VRAM của card đồ họa.", Fix="Cài lại driver VGA sạch (DDU), kiểm tra nhiệt VRAM & chạy FurMark." },
                new ErrorMeta { Code="0x0000001A", Kind="bsod", Category="hardware", Severity="bad", Title="MEMORY_MANAGEMENT", Cause="Lỗi quản lý bộ nhớ — nguyên nhân hàng đầu là thanh RAM lỗi vật lý hoặc lỏng khe RAM.", Fix="Chạy Test RAM (Lỗi Bit) trong tab Stress Test, vệ sinh chân RAM, thử từng thanh RAM." },
                new ErrorMeta { Code="0x00000050", Kind="bsod", Category="hardware", Severity="bad", Title="PAGE_FAULT_IN_NONPAGED_AREA", Cause="Truy cập vùng nhớ không hợp lệ do lỗi RAM, lỗi SSD/pagefile hoặc driver xung đột.", Fix="Test RAM, kiểm tra S.M.A.R.T ổ cứng và chạy SFC / DISM sửa file hệ thống." },
                new ErrorMeta { Code="0x0000004E", Kind="bsod", Category="hardware", Severity="bad", Title="PFN_LIST_CORRUPT", Cause="Hỏng danh sách trang bộ nhớ vật lý (Page Frame Number), rất hay do lỗi RAM.", Fix="Chạy Test RAM (Lỗi Bit), tháo lắp vệ sinh khe RAM hoặc thay thử thanh RAM khác." },
                new ErrorMeta { Code="0x000000D1", Kind="bsod", Category="bsod", Severity="bad", Title="DRIVER_IRQL_NOT_LESS_OR_EQUAL", Cause="Driver (Wi-Fi, LAN, âm thanh, chipset, chuột/phím) truy cập bộ nhớ sai quyền.", Fix="Cập nhật hoặc rollback driver vừa cài, kiểm tra Device Manager xem thiết bị nào lỗi." },
                new ErrorMeta { Code="0x0000000A", Kind="bsod", Category="bsod", Severity="bad", Title="IRQL_NOT_LESS_OR_EQUAL", Cause="Xung đột driver mức nhân Windows hoặc RAM không ổn định.", Fix="Kiểm tra RAM, cập nhật BIOS/Chipset và gỡ driver/phần mềm diệt virus xung đột." },
                new ErrorMeta { Code="0x0000009F", Kind="bsod", Category="power", Severity="bad", Title="DRIVER_POWER_STATE_FAILURE", Cause="Driver thiết bị không phản hồi khi chuyển trạng thái Sleep / Hibernate / Tắt máy (rất hay gặp ở laptop Intel + NVIDIA Optimus).", Fix="Cập nhật driver Chipset, Intel ME, VGA rời và tắt Fast Startup trong Windows." },
                new ErrorMeta { Code="0x00000133", Kind="bsod", Category="bsod", Severity="bad", Title="DPC_WATCHDOG_VIOLATION", Cause="Một driver (thường là SSD NVMe, Wi-Fi hoặc VGA) treo quá thời gian chờ cho phép.", Fix="Cập nhật firmware SSD, driver SATA/NVMe, driver Wi-Fi & VGA." },
                new ErrorMeta { Code="0x0000007A", Kind="bsod", Category="disk", Severity="bad", Title="KERNEL_DATA_INPAGE_ERROR", Cause="Windows không thể đọc dữ liệu nhân từ ổ cứng (SSD/HDD bad sector, lỏng khe M.2/cáp SATA).", Fix="Kiểm tra S.M.A.R.T ổ cứng, chạy Test Đọc Ổ Cứng, cắm chặt lại SSD/cáp SATA." },
                new ErrorMeta { Code="0x0000007B", Kind="bsod", Category="disk", Severity="bad", Title="INACCESSIBLE_BOOT_DEVICE", Cause="Không thể truy cập phân vùng khởi động (thiếu driver Intel VMD/RST, đổi nhầm chế độ AHCI/RAID hoặc hỏng SSD).", Fix="Kiểm tra cài đặt SATA/VMD trong BIOS, kiểm tra sức khỏe SSD và sửa Boot BCD." },
                new ErrorMeta { Code="0x000000EF", Kind="bsod", Category="disk", Severity="bad", Title="CRITICAL_PROCESS_DIED", Cause="Tiến trình lõi của Windows bị chết đột ngột do hỏng file hệ thống hoặc ổ cứng lỗi.", Fix="Chạy DISM + SFC sửa Windows, kiểm tra sức khỏe S.M.A.R.T SSD; nếu nặng cần cài lại Win." },
                new ErrorMeta { Code="0x000000F4", Kind="bsod", Category="disk", Severity="bad", Title="CRITICAL_OBJECT_TERMINATION", Cause="Ổ cứng hệ thống bị ngắt kết nối đột ngột hoặc tiến trình quan trọng bị dừng.", Fix="Kiểm tra khe M.2 / cáp nguồn SSD, kiểm tra nhiệt độ SSD và S.M.A.R.T." },
                new ErrorMeta { Code="0x00000154", Kind="bsod", Category="disk", Severity="bad", Title="UNEXPECTED_STORE_EXCEPTION", Cause="Lỗi bất ngờ ở lớp lưu trữ (SSD gặp lỗi đọc/ghi đột ngột hoặc RAM lỗi).", Fix="Kiểm tra S.M.A.R.T + Test Đọc Ổ Cứng + Test RAM; chạy chkdsk / SFC." },
                new ErrorMeta { Code="0x00000024", Kind="bsod", Category="disk", Severity="bad", Title="NTFS_FILE_SYSTEM", Cause="Hỏng cấu trúc phân vùng NTFS do tắt ngang hoặc ổ cứng có bad sector.", Fix="Chạy chkdsk C: /f /r và kiểm tra S.M.A.R.T ổ đĩa." },
                new ErrorMeta { Code="0x00000101", Kind="bsod", Category="hardware", Severity="bad", Title="CLOCK_WATCHDOG_TIMEOUT", Cause="Một nhân CPU bị treo không phản hồi (quá nhiệt, thiếu điện áp VCore, lỗi CPU/Main).", Fix="Kiểm tra nhiệt độ & keo tản nhiệt, reset BIOS mặc định, chạy CPU Stress Test." },
                new ErrorMeta { Code="0x0000009C", Kind="bsod", Category="hardware", Severity="bad", Title="MACHINE_CHECK_EXCEPTION", Cause="CPU phát hiện lỗi phần cứng nghiêm trọng (lỗi chip CPU, mainboard hoặc nguồn điện yếu).", Fix="Reset BIOS về mặc định, kiểm tra nhiệt độ, nguồn sạc/PSU và phần cứng CPU/Main." },
                new ErrorMeta { Code="0x0000003B", Kind="bsod", Category="bsod", Severity="bad", Title="SYSTEM_SERVICE_EXCEPTION", Cause="Lỗi ngoại lệ ở dịch vụ hệ thống (thường do driver VGA, phần mềm quay màn hình/antivirus).", Fix="Cập nhật driver VGA, chạy SFC / DISM, gỡ phần mềm xung đột gần đây." },
                new ErrorMeta { Code="0x0000007E", Kind="bsod", Category="bsod", Severity="bad", Title="SYSTEM_THREAD_EXCEPTION_NOT_HANDLED", Cause="Luồng hệ thống gặp lỗi không xử lý được do driver lỗi thời hoặc xung đột phần cứng.", Fix="Cập nhật driver Chipset/VGA/BIOS và kiểm tra dung lượng trống ổ C." },
                new ErrorMeta { Code="0x0000001E", Kind="bsod", Category="bsod", Severity="bad", Title="KMODE_EXCEPTION_NOT_HANDLED", Cause="Chương trình mức nhân (driver) tạo ngoại lệ bất hợp pháp hoặc RAM lỗi.", Fix="Test RAM, cập nhật driver mới nhất và kiểm tra Windows Update." },
                new ErrorMeta { Code="0x00000139", Kind="bsod", Category="bsod", Severity="bad", Title="KERNEL_SECURITY_CHECK_FAILURE", Cause="Cấu trúc dữ liệu nhân bị hỏng do driver lỗi, malware hoặc thanh RAM lỗi.", Fix="Chạy Test RAM, quét virus và chạy DISM/SFC." },
                new ErrorMeta { Code="0x000000C2", Kind="bsod", Category="bsod", Severity="bad", Title="BAD_POOL_CALLER", Cause="Driver giải phóng sai vùng nhớ kernel pool.", Fix="Cập nhật hoặc gỡ driver thiết bị ngoại vi / phần mềm ảo hóa vừa cài." },
                new ErrorMeta { Code="0x00000019", Kind="bsod", Category="bsod", Severity="bad", Title="BAD_POOL_HEADER", Cause="Hỏng header bộ nhớ kernel do driver lỗi hoặc RAM lỗi.", Fix="Test RAM và cập nhật toàn bộ driver chính hãng." }
            };
            var dict = new Dictionary<string, ErrorMeta>(StringComparer.OrdinalIgnoreCase);
            foreach (var item in list) dict[item.Code] = item;
            return dict;
        }

        private static List<ErrorMeta> BuildEventCatalog()
        {
            return new List<ErrorMeta>
            {
                new ErrorMeta { Code="Event 41", Kind="event", Category="power", Severity="bad", Title="Kernel-Power 41 — Sập nguồn / Tắt đột ngột", Cause="Hệ thống khởi động lại mà không tắt đúng quy trình. Nếu BugcheckCode=0: mất điện đột ngột, lỗi sạc/pin, lỗi mạch nguồn hoặc quá nhiệt ngắt nóng. Nếu BugcheckCode≠0: sập do màn hình xanh BSOD.", Fix="Kiểm tra pin/sạc/PSU, nhiệt độ CPU/GPU khi tải nặng, và xem mã BugCheck đi kèm." },
                new ErrorMeta { Code="Event 6008", Kind="event", Category="power", Severity="bad", Title="EventLog 6008 — Lần tắt máy trước không bình thường", Cause="Windows phát hiện lần tắt máy trước đó bị ngắt ngang đột ngột (mất nguồn, treo cứng phải ấn giữ nút nguồn, hoặc BSOD).", Fix="Đối chiếu mốc giờ của Event 6008 với Kernel-Power 41, Kernel-Thermal 86 hoặc BugCheck 1001 ngay trước đó." },
                new ErrorMeta { Code="Event 1001", Kind="event", Category="bsod", Severity="bad", Title="BugCheck 1001 — Màn hình xanh (BSOD)", Cause="Windows đã dừng khẩn cấp do màn hình xanh và ghi lại mã lỗi Stop Code (ví dụ 0x116, 0x124, 0x1A...).", Fix="Xem mã Hex 0x... trong chi tiết sự kiện và tra cứu ngay bên bảng mã BSOD." },
                new ErrorMeta { Code="Event 86", Kind="event", Category="thermal", Severity="bad", Title="Kernel-Thermal 86 — Tự tắt máy do quá nhiệt", Cause="Cảm biến nhiệt độ vượt ngưỡng an toàn (Critical Thermal Trip), BIOS/Windows buộc phải ngắt nguồn để cứu CPU/GPU.", Fix="Vệ sinh bụi khe tản nhiệt, thay keo tản nhiệt, kiểm tra quạt tản nhiệt có quay hay kẹt không." },
                new ErrorMeta { Code="Event 87", Kind="event", Category="thermal", Severity="bad", Title="Kernel-Thermal 87 — Ngắt nóng vùng nhiệt ACPI", Cause="Vùng nhiệt ACPI chạm ngưỡng nguy hiểm khiến hệ thống tự động tắt hoặc ngủ đông khẩn cấp.", Fix="Kiểm tra quạt tản nhiệt, ống đồng và cảm biến nhiệt độ mainboard." },
                new ErrorMeta { Code="Event 37", Kind="event", Category="thermal", Severity="warn", Title="Kernel-Processor-Power 37 — CPU bị bóp xung bởi Firmware", Cause="Tốc độ CPU bị giới hạn bởi Firmware do quá nhiệt, sạc laptop không đủ công suất/không nhận sạc zin, hoặc chế độ tiết kiệm pin.", Fix="Kiểm tra cục sạc (đủ Watt, đúng zin), kiểm tra nhiệt độ CPU và pin." },
                new ErrorMeta { Code="Event 18", Kind="event", Category="hardware", Severity="bad", Title="WHEA-Logger 18 — Lỗi phần cứng nghiêm trọng (Fatal)", Cause="Phát hiện lỗi phần cứng mức nhân CPU (Cache Hierarchy / Bus / Interconnect) hoặc Mainboard/RAM lỗi nặng — hay gây tự khởi động lại không BSOD.", Fix="Reset BIOS mặc định (tắt OC/Undervolt), test CPU + RAM, kiểm tra nguồn điện và phần cứng CPU/Main." },
                new ErrorMeta { Code="Event 19", Kind="event", Category="hardware", Severity="warn", Title="WHEA-Logger 19 — Lỗi phần cứng đã sửa (Corrected)", Cause="CPU/RAM/Bus vừa gặp lỗi phần cứng nhẹ và tự sửa được — dấu hiệu sớm của RAM lỗi, CPU yếu hoặc quá nhiệt.", Fix="Chạy Test RAM (Lỗi Bit) và theo dõi nhiệt độ CPU/Main." },
                new ErrorMeta { Code="Event 17", Kind="event", Category="hardware", Severity="warn", Title="WHEA-Logger 17 — Lỗi đường truyền PCI Express", Cause="Thiết bị gắn trên khe PCIe (VGA rời, SSD NVMe hoặc card Wi-Fi M.2) gặp lỗi truyền tín hiệu.", Fix="Tháo vệ sinh và cắm chặt lại SSD NVMe / card Wi-Fi / VGA, cập nhật BIOS & driver Chipset." },
                new ErrorMeta { Code="Event 20", Kind="event", Category="hardware", Severity="bad", Title="WHEA-Logger 20 — Lỗi phần cứng nghiêm trọng (APIC/CPU)", Cause="Lỗi phần cứng nhân xử lý CPU tương tự WHEA 18.", Fix="Kiểm tra nhiệt độ, nguồn và phần cứng CPU/Mainboard." },
                new ErrorMeta { Code="Event 4101", Kind="event", Category="gpu", Severity="warn", Title="Display 4101 — Driver VGA bị treo và tự khôi phục", Cause="Driver card đồ họa (nvlddmkm / amdkmdag / igfx) bị treo nên Windows phải reset lại (màn hình nháy đen 2 giây rồi sáng lại, văng game/app).", Fix="Cập nhật hoặc cài sạch driver VGA bằng DDU; nếu hay bị kèm sọc hình → kiểm tra chip VGA/VRAM." },
                new ErrorMeta { Code="Event 14", Kind="event", Category="gpu", Severity="bad", Title="nvlddmkm 14 / 153 — Lỗi phần cứng/driver GPU NVIDIA", Cause="GPU NVIDIA không phản hồi lệnh đồ họa (thường do lỗi driver, thiếu nguồn hoặc chip GPU/VRAM xuống cấp).", Fix="Cài sạch driver NVIDIA Studio/WHQL, kiểm tra nhiệt độ GPU và chạy FurMark test." },
                new ErrorMeta { Code="Event 7", Kind="event", Category="disk", Severity="bad", Title="Disk 7 — Bad Block / Bad Sector vật lý trên ổ cứng", Cause="Ổ cứng SSD/HDD có khối nhớ bị hỏng không thể đọc/ghi dữ liệu.", Fix="Sao lưu dữ liệu NGAY LẬP TỨC, kiểm tra S.M.A.R.T và cân nhắc thay ổ cứng mới." },
                new ErrorMeta { Code="Event 11", Kind="event", Category="disk", Severity="bad", Title="Disk 11 — Lỗi bộ điều khiển ổ cứng / Cáp kết nối", Cause="Lỗi giao tiếp giữa Mainboard và ổ cứng (lỏng khe M.2, lỏng cáp SATA hoặc controller SSD lỗi).", Fix="Tháo vệ sinh cắm lại ổ cứng/cáp SATA; nếu vẫn báo → ổ cứng hoặc cổng main lỗi." },
                new ErrorMeta { Code="Event 51", Kind="event", Category="disk", Severity="warn", Title="Disk 51 — Lỗi phân trang đọc/ghi ổ đĩa", Cause="Phát hiện lỗi trong quá trình hoán đổi dữ liệu với ổ cứng (dấu hiệu sớm của ổ cứng yếu hoặc lỏng cáp).", Fix="Kiểm tra S.M.A.R.T, chạy Test Đọc Ổ Cứng và chkdsk." },
                new ErrorMeta { Code="Event 52", Kind="event", Category="disk", Severity="bad", Title="Disk 52 — Cảnh báo S.M.A.R.T ổ cứng sắp hỏng", Cause="Hệ thống S.M.A.R.T dự báo ổ đĩa sắp chết hoàn toàn.", Fix="Sao lưu toàn bộ dữ liệu quan trọng ngay và thay thế ổ cứng." },
                new ErrorMeta { Code="Event 153", Kind="event", Category="disk", Severity="warn", Title="Disk 153 — Thao tác đọc/ghi ổ cứng bị treo phải thử lại", Cause="Ổ cứng mất quá nhiều thời gian phản hồi lệnh I/O (SSD quá nóng, sắp chết NAND hoặc controller lỗi).", Fix="Kiểm tra nhiệt độ SSD, S.M.A.R.T và chạy Test Đọc Ổ Cứng." },
                new ErrorMeta { Code="Event 129", Kind="event", Category="disk", Severity="warn", Title="stornvme / storahci 129 — Reset thiết bị lưu trữ", Cause="Ổ cứng SSD NVMe/SATA bị treo không phản hồi nên Windows buộc phải reset cổng kết nối (gây đơ máy 5–30 giây).", Fix="Cập nhật firmware SSD & driver chipset, kiểm tra nhiệt độ SSD hoặc thay thử ổ khác." },
                new ErrorMeta { Code="Event 55", Kind="event", Category="disk", Severity="bad", Title="NTFS 55 — Hỏng cấu trúc hệ thống tệp NTFS", Cause="Cấu trúc phân vùng NTFS bị lỗi (thường sau khi sập nguồn đột ngột hoặc ổ cứng bị bad).", Fix="Chạy lệnh chkdsk /f để sửa lỗi phân vùng và kiểm tra S.M.A.R.T." },
                new ErrorMeta { Code="Event 5002", Kind="event", Category="net", Severity="warn", Title="Netwtw 5002 / 5005 / 5007 — Card Wi-Fi bị lỗi & tự reset", Cause="Card Wi-Fi Intel (AX200/AX201/AX211...) gặp lỗi firmware/phần cứng khiến mạng tự ngắt kết nối đột ngột.", Fix="Cập nhật driver Intel Wi-Fi mới nhất, tháo vệ sinh chân card Wi-Fi M.2 hoặc tắt tiết kiệm điện card mạng." },
                new ErrorMeta { Code="Event 1000", Kind="event", Category="net", Severity="warn", Title="Application Error 1000 — Ứng dụng bị văng (Crash)", Cause="Một phần mềm bị đóng đột ngột do lỗi bộ nhớ, thiếu thư viện VC++/DirectX hoặc xung đột driver.", Fix="Xem tên ứng dụng bị crash; cài lại Visual C++ Runtime, cập nhật phần mềm hoặc kiểm tra RAM." },
                new ErrorMeta { Code="Event 1002", Kind="event", Category="net", Severity="warn", Title="Application Hang 1002 — Ứng dụng bị treo (Not Responding)", Cause="Phần mềm không phản hồi Windows (do ổ cứng 100%, thiếu RAM hoặc lỗi bản thân ứng dụng).", Fix="Kiểm tra tốc độ SSD, dung lượng RAM trống và cập nhật phần mềm." }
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
            foreach (var b in BsodCatalog.Values)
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

            // 1. Query System Log with fast XPath filter for all critical laptop/PC fault Event IDs
            string sysQuery =
                "*[System[TimeCreated[timediff(@SystemTime) <= " + ms + "] and (" +
                "(Provider[@Name='Microsoft-Windows-Kernel-Power'] and (EventID=41)) or " +
                "(Provider[@Name='EventLog'] and (EventID=6008)) or " +
                "(Provider[@Name='Microsoft-Windows-WER-SystemErrorReporting' or @Name='BugCheck'] and EventID=1001) or " +
                "(Provider[@Name='Microsoft-Windows-Kernel-Thermal' or @Name='Microsoft-Windows-Kernel-Power'] and (EventID=86 or EventID=87)) or " +
                "(Provider[@Name='Microsoft-Windows-Kernel-Processor-Power'] and EventID=37) or " +
                "(Provider[@Name='Microsoft-Windows-WHEA-Logger'] and (EventID=17 or EventID=18 or EventID=19 or EventID=20 or EventID=46 or EventID=47)) or " +
                "(Provider[@Name='Display'] and EventID=4101) or " +
                "(Provider[@Name='nvlddmkm'] and (EventID=0 or EventID=13 or EventID=14 or EventID=153)) or " +
                "(Provider[@Name='disk' or @Name='Disk'] and (EventID=7 or EventID=11 or EventID=51 or EventID=52 or EventID=153)) or " +
                "(Provider[@Name='stornvme' or @Name='storahci' or @Name='iaStorA' or @Name='iaStorAC' or @Name='iaStorVD'] and EventID=129) or " +
                "(Provider[@Name='Ntfs' or @Name='NTFS'] and (EventID=55 or EventID=98)) or " +
                "(EventID=5002 or EventID=5005 or EventID=5007)" +
                ")]]";

            ReadLog("System", sysQuery, 180, events, counts, ref hardShutdowns);

            // 2. Query Application Log (limit to 15 most recent App Crash/Hang so hardware faults stay clear)
            string appQuery =
                "*[System[TimeCreated[timediff(@SystemTime) <= " + ms + "] and (" +
                "(Provider[@Name='Application Error'] and EventID=1000) or " +
                "(Provider[@Name='Application Hang'] and EventID=1002)" +
                ")]]";

            ReadLog("Application", appQuery, 15, events, counts, ref hardShutdowns);

            // Sort newest first & collapse consecutive identical bursts (e.g. 50 Disk 51 in same minute -> 1 row with repeatCount)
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
            }
            events = compact;

            // Build diagnostic summary for technician
            var diagNotes = new List<string>();
            string verdict = "good";
            string headline = "Không phát hiện lỗi sập nguồn, màn hình xanh hay lỗi phần cứng nào trong " + days + " ngày qua.";

            if (hardShutdowns > 0)
                diagNotes.Add("Phát hiện " + hardShutdowns + " lần sập nguồn cứng (Kernel-Power 41, Bugcheck=0) → Kiểm tra sạc/pin, mạch nguồn hoặc quá nhiệt ngắt nóng.");
            if (counts["thermal"] > 0)
                diagNotes.Add("Phát hiện " + counts["thermal"] + " cảnh báo nhiệt độ / bóp xung CPU → Kiểm tra keo tản nhiệt, bụi quạt và công suất cục sạc.");
            if (counts["bsod"] > 0)
                diagNotes.Add("Phát hiện " + counts["bsod"] + " lần Màn hình xanh (BSOD) → Xem mã Hex 0x... bên dưới để xác định đúng linh kiện/driver gây lỗi.");
            if (counts["hardware"] > 0)
                diagNotes.Add("Phát hiện " + counts["hardware"] + " lỗi phần cứng WHEA (CPU/RAM/PCIe) → Nguy cơ cao lỗi RAM, CPU hoặc lỏng khe SSD/VGA.");
            if (counts["gpu"] > 0)
                diagNotes.Add("Phát hiện " + counts["gpu"] + " lần treo/reset Driver VGA → Cần cài sạch driver VGA (DDU) và chạy FurMark kiểm tra chip GPU.");
            if (counts["disk"] > 0)
                diagNotes.Add("Phát hiện " + counts["disk"] + " lỗi Ổ cứng (Bad sector / Treo I/O / NTFS) → Kiểm tra ngay S.M.A.R.T và sao lưu dữ liệu khách.");

            int criticalTotal = counts["power"] + counts["bsod"] + counts["hardware"] + counts["disk"] + counts["gpu"];
            if (hardShutdowns > 0 || counts["bsod"] > 0 || counts["hardware"] > 0 || counts["disk"] > 0)
            {
                verdict = "bad";
                headline = "Phát hiện " + events.Count + " sự kiện lỗi quan trọng trong " + days + " ngày qua — Cần kiểm tra phần cứng/nguồn theo chẩn đoán bên dưới!";
            }
            else if (counts["gpu"] > 0 || counts["thermal"] > 0 || counts["net"] > 0)
            {
                verdict = "warn";
                headline = "Phát hiện " + events.Count + " cảnh báo hệ thống/driver trong " + days + " ngày qua.";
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
                { "events", events }
            };
        }

        private void ReadLog(string logName, string xpath, int maxItems, List<Dictionary<string, object>> output, Dictionary<string, int> counts, ref int hardShutdowns)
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
                            var item = AnalyzeRecord(rec, logName, counts, ref hardShutdowns);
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

        private Dictionary<string, object> AnalyzeRecord(EventRecord rec, string logName, Dictionary<string, int> counts, ref int hardShutdowns)
        {
            int id = rec.Id;
            string prov = rec.ProviderName ?? "";
            DateTime dt = rec.TimeCreated.HasValue ? rec.TimeCreated.Value : DateTime.Now;
            string rawMsg = "";
            try { rawMsg = rec.FormatDescription() ?? ""; } catch { }
            string xml = "";
            try { xml = rec.ToXml() ?? ""; } catch { }

            string cat = "net";
            string sev = "warn";
            string title = prov + " (Event " + id + ")";
            string cause = "";
            string fix = "";
            string stopCode = "";

            if (id == 41 && prov.IndexOf("Kernel-Power", StringComparison.OrdinalIgnoreCase) >= 0)
            {
                cat = "power"; sev = "bad";
                int bugCode = ExtractXmlInt(xml, "BugcheckCode");
                long pwrBtn = ExtractXmlLong(xml, "PowerButtonTimestamp");
                if (bugCode != 0)
                {
                    stopCode = "0x" + bugCode.ToString("X8");
                    ErrorMeta bm;
                    if (BsodCatalog.TryGetValue(stopCode, out bm))
                    {
                        title = "Kernel-Power 41 — Sập nguồn do BSOD (" + stopCode + " " + bm.Title + ")";
                        cause = bm.Cause;
                        fix = bm.Fix;
                    }
                    else
                    {
                        title = "Kernel-Power 41 — Sập nguồn do BSOD (" + stopCode + ")";
                        cause = "Hệ thống bị màn hình xanh (mã " + stopCode + ") và tự khởi động lại.";
                        fix = "Kiểm tra RAM, ổ cứng và driver gần đây; xem thêm file dump trong C:\\Windows\\Minidump.";
                    }
                }
                else if (pwrBtn > 0)
                {
                    title = "Kernel-Power 41 — Ấn giữ nút nguồn tắt cưỡng bức";
                    cause = "Người dùng đã giữ nút nguồn để tắt cứng máy (thường do máy bị treo đơ hoàn toàn không thao tác được).";
                    fix = "Kiểm tra nguyên nhân gây treo máy (SSD 100%, RAM lỗi, driver VGA hoặc quá nhiệt).";
                    hardShutdowns++;
                }
                else
                {
                    title = "Kernel-Power 41 — Sập nguồn cứng đột ngột (Bugcheck=0)";
                    cause = "Máy tắt cái bụp không kịp ghi lỗi BSOD — thường do mất điện đột ngột, pin sập áp/chai nặng, sạc lỏng/yếu, lỗi mạch nguồn mainboard hoặc quá nhiệt ngắt nóng.";
                    fix = "Kiểm tra độ chai pin & nguồn sạc (PSU), đo nhiệt độ khi Stress Test, kiểm tra keo tản nhiệt & mạch nguồn.";
                    hardShutdowns++;
                }
            }
            else if (id == 6008)
            {
                cat = "power"; sev = "bad";
                title = "EventLog 6008 — Lần tắt máy trước không bình thường";
                cause = "Windows ghi nhận máy bị tắt đột ngột trước đó mà không qua bước Shut Down bình thường.";
                fix = "Xem sự kiện Kernel-Power 41 hoặc BugCheck 1001 ngay cùng khung giờ để biết chính xác lý do.";
            }
            else if (id == 1001)
            {
                cat = "bsod"; sev = "bad";
                var m = Regex.Match(rawMsg + " " + xml, @"0x[0-9a-fA-F]{4,8}");
                if (m.Success)
                {
                    string hex = m.Value.ToUpperInvariant();
                    // Normalize e.g. 0x116 -> 0x00000116
                    string norm = hex;
                    if (hex.StartsWith("0X") && hex.Length < 10)
                        norm = "0x" + hex.Substring(2).PadLeft(8, '0');
                    stopCode = norm;
                    ErrorMeta bm;
                    if (BsodCatalog.TryGetValue(norm, out bm))
                    {
                        title = "BSOD " + norm + " — " + bm.Title;
                        cause = bm.Cause;
                        fix = bm.Fix;
                    }
                    else
                    {
                        title = "BugCheck 1001 — Màn hình xanh (" + norm + ")";
                        cause = "Windows gặp lỗi nghiêm trọng ở mức nhân hệ điều hành (Stop Code " + norm + ").";
                        fix = "Kiểm tra RAM, SSD, cập nhật driver và xem file dump trong C:\\Windows\\Minidump.";
                    }
                }
                else
                {
                    title = "BugCheck 1001 — Màn hình xanh (BSOD)";
                    cause = "Hệ thống vừa khởi động lại sau một lỗi BugCheck (màn hình xanh).";
                    fix = "Kiểm tra RAM, SSD và driver đồ họa/chipset.";
                }
            }
            else if (id == 86 || id == 87)
            {
                cat = "thermal"; sev = "bad";
                title = "Kernel-Thermal " + id + " — Tự tắt máy do QUÁ NHIỆT!";
                cause = "Nhiệt độ máy vượt ngưỡng nguy hiểm (Thermal Trip) nên phần cứng buộc phải ngắt nguồn để tránh cháy chip.";
                fix = "Vệ sinh bụi khe tản nhiệt, thay keo tản nhiệt mới và kiểm tra quạt tản nhiệt ngay.";
            }
            else if (id == 37)
            {
                cat = "thermal"; sev = "warn";
                title = "Kernel-Processor-Power 37 — CPU bị bóp xung bởi Firmware";
                cause = "Xung nhịp CPU bị giới hạn bởi BIOS/EC (thường do quá nhiệt, sạc không đủ Watt/không zin, hoặc chế độ tiết kiệm pin).";
                fix = "Kiểm tra nhiệt độ CPU và thử cắm sạc zin đủ công suất.";
            }
            else if (prov.IndexOf("WHEA", StringComparison.OrdinalIgnoreCase) >= 0)
            {
                cat = "hardware";
                sev = (id == 18 || id == 20 || id == 46) ? "bad" : "warn";
                if (id == 17)
                {
                    title = "WHEA-Logger 17 — Lỗi đường truyền PCI Express";
                    cause = "Thiết bị PCIe (Card đồ họa rời, SSD NVMe hoặc card Wi-Fi) gặp lỗi truyền tín hiệu.";
                    fix = "Tháo vệ sinh và cắm chặt lại SSD NVMe / card Wi-Fi / VGA, cập nhật BIOS.";
                }
                else if (id == 19)
                {
                    title = "WHEA-Logger 19 — Lỗi phần cứng nhẹ (Đã tự sửa)";
                    cause = "CPU/RAM/Bus phát sinh lỗi phần cứng và tự sửa được — dấu hiệu cảnh báo sớm phần cứng sắp yếu.";
                    fix = "Test RAM (Lỗi Bit), kiểm tra nhiệt độ CPU và tắt ép xung/undervolt.";
                }
                else
                {
                    title = "WHEA-Logger " + id + " — Lỗi phần cứng nghiêm trọng (CPU/Main/RAM)";
                    cause = "Lỗi phần cứng mức nhân (CPU Core/Cache/Mainboard/RAM) — nguyên nhân phổ biến gây tự reset không hiện màn hình xanh.";
                    fix = "Reset BIOS mặc định, test RAM & CPU Stress, kiểm tra nhiệt độ và nguồn điện.";
                }
            }
            else if (id == 4101 || prov.IndexOf("nvlddmkm", StringComparison.OrdinalIgnoreCase) >= 0)
            {
                cat = "gpu"; sev = (id == 4101 ? "warn" : "bad");
                title = (id == 4101)
                    ? "Display 4101 — Treo & Reset Driver Card đồ họa (VGA)"
                    : ("nvlddmkm " + id + " — Lỗi GPU / Driver NVIDIA");
                cause = "Card đồ họa bị treo không phản hồi nên Windows phải khởi động lại driver (gây nháy đen màn hình hoặc văng game/phần mềm).";
                fix = "Gỡ sạch driver bằng DDU và cài lại driver VGA bản WHQL ổn định; chạy GPU Stress kiểm tra nhiệt độ & chip VGA.";
            }
            else if (id == 7 || id == 11 || id == 51 || id == 52 || id == 55 || id == 98 || id == 129 || id == 153)
            {
                cat = "disk";
                sev = (id == 7 || id == 11 || id == 52 || id == 55) ? "bad" : "warn";
                if (id == 7) { title = "Disk 7 — Bad Block / Bad Sector vật lý"; cause = "Ổ cứng có vùng nhớ hỏng không thể đọc/ghi."; fix = "Sao lưu dữ liệu ngay và thay ổ cứng mới."; }
                else if (id == 11) { title = "Disk 11 — Lỗi Controller / Cáp ổ cứng"; cause = "Lỗi giao tiếp giữa Main và ổ cứng (lỏng khe M.2/cáp SATA hoặc controller SSD lỗi)."; fix = "Cắm chặt lại ổ cứng/cáp SATA và kiểm tra S.M.A.R.T."; }
                else if (id == 52) { title = "Disk 52 — Cảnh báo S.M.A.R.T ổ cứng sắp hỏng"; cause = "Ổ cứng tự báo sắp chết hoàn toàn."; fix = "Sao lưu dữ liệu ngay lập tức và thay ổ mới."; }
                else if (id == 55 || id == 98) { title = "NTFS " + id + " — Hỏng cấu trúc phân vùng NTFS"; cause = "Hệ thống tệp NTFS bị lỗi do tắt ngang hoặc ổ cứng có bad sector."; fix = "Chạy chkdsk /f và kiểm tra sức khỏe ổ cứng."; }
                else if (id == 129) { title = prov + " 129 — Ổ cứng bị treo & Reset cổng kết nối"; cause = "SSD/HDD treo không phản hồi khiến máy đơ 5–30 giây trước khi Windows reset cổng lưu trữ."; fix = "Kiểm tra nhiệt độ SSD, cập nhật firmware SSD hoặc thay thử ổ khác."; }
                else { title = "Disk " + id + " — Lỗi đọc/ghi I/O ổ đĩa"; cause = "Ổ cứng gặp lỗi phân trang hoặc phải thử lại lệnh đọc/ghi do ổ yếu/quá nóng."; fix = "Kiểm tra S.M.A.R.T và chạy Test Đọc Ổ Cứng."; }
            }
            else if (id == 5002 || id == 5005 || id == 5007)
            {
                if (prov.IndexOf("Netw", StringComparison.OrdinalIgnoreCase) < 0 && prov.IndexOf("Wifi", StringComparison.OrdinalIgnoreCase) < 0 && prov.IndexOf("rtw", StringComparison.OrdinalIgnoreCase) < 0)
                    return null;
                cat = "net"; sev = "warn";
                title = prov + " " + id + " — Card Wi-Fi bị lỗi & tự khởi động lại";
                cause = "Card Wi-Fi gặp lỗi firmware hoặc lỏng chân khe M.2 khiến rớt mạng đột ngột.";
                fix = "Cập nhật driver Wi-Fi mới nhất, vệ sinh chân card Wi-Fi hoặc tắt chế độ tiết kiệm điện Wi-Fi.";
            }
            else if (id == 1000 || id == 1002)
            {
                cat = "net"; sev = "warn";
                string appName = ExtractAppName(rawMsg);
                title = (id == 1000 ? "App Crash 1000" : "App Hang 1002") + (string.IsNullOrEmpty(appName) ? "" : " — " + appName);
                cause = id == 1000 ? "Ứng dụng bị đóng đột ngột do lỗi phần mềm, thiếu thư viện hoặc lỗi RAM." : "Ứng dụng bị treo không phản hồi (Not Responding).";
                fix = "Cập nhật ứng dụng, cài Visual C++ Runtime và kiểm tra RAM/SSD nếu nhiều app cùng crash.";
            }

            if (counts.ContainsKey(cat)) counts[cat]++;
            string shortMsg = rawMsg.Replace("\r\n", " ").Replace("\n", " ").Trim();
            if (shortMsg.Length > 320) shortMsg = shortMsg.Substring(0, 320) + "…";

            return new Dictionary<string, object>
            {
                { "time", dt.ToString("dd/MM/yyyy HH:mm:ss") },
                { "tsSort", dt.ToString("yyyyMMddHHmmss") },
                { "id", id },
                { "log", logName },
                { "provider", prov },
                { "cat", cat },
                { "sev", sev },
                { "stopCode", stopCode },
                { "title", title },
                { "cause", cause },
                { "fix", fix },
                { "raw", shortMsg }
            };
        }

        private static int ExtractXmlInt(string xml, string name)
        {
            try
            {
                var m = Regex.Match(xml, "Name=['\"]" + name + "['\"][^>]*>([^<]+)<", RegexOptions.IgnoreCase);
                if (m.Success)
                {
                    string s = m.Groups[1].Value.Trim();
                    if (s.StartsWith("0x", StringComparison.OrdinalIgnoreCase))
                        return Convert.ToInt32(s.Substring(2), 16);
                    int v;
                    if (int.TryParse(s, out v)) return v;
                }
            }
            catch { }
            return 0;
        }

        private static long ExtractXmlLong(string xml, string name)
        {
            try
            {
                var m = Regex.Match(xml, "Name=['\"]" + name + "['\"][^>]*>([^<]+)<", RegexOptions.IgnoreCase);
                if (m.Success)
                {
                    long v;
                    if (long.TryParse(m.Groups[1].Value.Trim(), out v)) return v;
                }
            }
            catch { }
            return 0;
        }

        private static string ExtractAppName(string msg)
        {
            if (string.IsNullOrEmpty(msg)) return "";
            var m = Regex.Match(msg, @"([A-Za-z0-9_\-\.]+\.exe)", RegexOptions.IgnoreCase);
            return m.Success ? m.Groups[1].Value : "";
        }
    }
}
