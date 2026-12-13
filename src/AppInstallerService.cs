using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net;
using System.Text;
using System.Threading;
using Microsoft.Win32;

namespace LapDoctor
{
    public class AppCatalogItem
    {
        public string Id;
        public string Name;
        public string Category; // "office" | "runtime" | "oem" | "util"
        public string Description;
        public bool DefaultOfficePack;
        public string BrandMatch; // e.g. "ASUS", "ACER", "MSI", "LENOVO", "HP", "DELL", "NVIDIA"
        public string DirectUrl;
        public string FileName;
        public string SilentArgs;
        public string WingetId;
        public string WingetSource; // "winget" or "msstore"
        public string PortalUrl;    // For model-specific OEM apps like Acer NitroSense
        public string[] DetectKeywords;
        public string[] AppxPrefixes;
        public bool IsZipPortable;
        public string ZipExeName;
    }

    public class AppQueueProgress
    {
        public bool Running;
        public bool DownloadOnly;
        public bool CancelRequested;
        public int TotalCount;
        public int CompletedCount;
        public string CurrentAppId = "";
        public string CurrentAppName = "";
        public string Phase = "Sẵn sàng";
        public int CurrentPct;
        public double DownloadedMb;
        public double TotalMb;
        public double SpeedMBs;
        public Dictionary<string, string> ItemStates = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        public List<string> Logs = new List<string>();
    }

    public class AppInstallerService : IDisposable
    {
        private readonly object _lock = new object();
        private readonly HardwareService _hw;
        private readonly List<AppCatalogItem> _catalog;
        private readonly AppQueueProgress _prog = new AppQueueProgress();
        private readonly string _settingsFile;

        private string _saveDir;
        private volatile bool _cancelFlag;
        private HttpWebRequest _activeWebReq;
        private Process _activeProc;
        private Thread _workerThread;
        private bool _hasWinget;

        public string SaveDirectory
        {
            get { lock (_lock) { return _saveDir; } }
        }

        public AppInstallerService(HardwareService hw)
        {
            _hw = hw;
            ServicePointManager.SecurityProtocol = (SecurityProtocolType)3072 | SecurityProtocolType.Tls12;
            _settingsFile = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "lapdoctor_apps.ini");
            _saveDir = LoadSavedDirectory();
            _hasWinget = CheckWingetExists();
            _catalog = BuildCatalog();
        }

        private string LoadSavedDirectory()
        {
            string defDir = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "apps");
            try
            {
                if (File.Exists(_settingsFile))
                {
                    string line = File.ReadAllText(_settingsFile, Encoding.UTF8).Trim();
                    if (!string.IsNullOrWhiteSpace(line))
                        return line;
                }
            }
            catch { }
            return defDir;
        }

        public Dictionary<string, object> SetSaveDirectory(string dir)
        {
            if (string.IsNullOrWhiteSpace(dir))
                return new Dictionary<string, object> { { "ok", false }, { "message", "Đường dẫn thư mục không hợp lệ." } };
            try
            {
                string full = Path.GetFullPath(dir.Trim());
                Directory.CreateDirectory(full);
                lock (_lock) { _saveDir = full; }
                try { File.WriteAllText(_settingsFile, full, Encoding.UTF8); } catch { }
                return new Dictionary<string, object> { { "ok", true }, { "saveDir", full }, { "message", "Đã đặt thư mục lưu bộ cài: " + full } };
            }
            catch (Exception ex)
            {
                return new Dictionary<string, object> { { "ok", false }, { "message", "Không thể sử dụng thư mục này: " + ex.Message } };
            }
        }

        public Dictionary<string, object> OpenSaveDirectory()
        {
            try
            {
                string d = SaveDirectory;
                Directory.CreateDirectory(d);
                Process.Start(new ProcessStartInfo("explorer.exe", "\"" + d + "\"") { UseShellExecute = true });
                return new Dictionary<string, object> { { "ok", true }, { "message", "Đã mở thư mục lưu bộ cài." } };
            }
            catch (Exception ex)
            {
                return new Dictionary<string, object> { { "ok", false }, { "message", ex.Message } };
            }
        }

        private static bool CheckWingetExists()
        {
            try
            {
                string localWinApps = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), @"Microsoft\WindowsApps\winget.exe");
                if (File.Exists(localWinApps)) return true;
                var psi = new ProcessStartInfo("where.exe", "winget") { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true };
                using (var p = Process.Start(psi))
                {
                    if (p != null) { p.WaitForExit(2000); return p.ExitCode == 0; }
                }
            }
            catch { }
            return false;
        }

        private static List<AppCatalogItem> BuildCatalog()
        {
            return new List<AppCatalogItem>
            {
                // ============ 1. VĂN PHÒNG & CƠ BẢN CHO MÁY MỚI ============
                new AppCatalogItem {
                    Id = "chrome", Name = "Google Chrome", Category = "office", DefaultOfficePack = true,
                    Description = "Trình duyệt web phổ biến nhất, ổn định cho công việc & học tập.",
                    DirectUrl = "https://dl.google.com/dl/chrome/install/googlechromestandaloneenterprise64.msi",
                    FileName = "GoogleChromeStandaloneEnterprise64.msi", SilentArgs = "/qn /norestart",
                    WingetId = "Google.Chrome", DetectKeywords = new[] { "Google Chrome" }
                },
                new AppCatalogItem {
                    Id = "coccoc", Name = "Trình duyệt Cốc Cốc", Category = "office", DefaultOfficePack = false,
                    Description = "Trình duyệt Việt Nam hỗ trợ bắt link tải video & tra từ điển.",
                    FileName = "CocCocSetup.exe", SilentArgs = "/silent /install", WingetId = "CocCoc.CocCoc",
                    DetectKeywords = new[] { "Cốc Cốc", "CocCoc", "Coc Coc" }
                },
                new AppCatalogItem {
                    Id = "evkey", Name = "EVKey (Gõ tiếng Việt)", Category = "office", DefaultOfficePack = true,
                    Description = "Bộ gõ tiếng Việt ổn định nhất trên Windows 10/11, sửa lỗi gõ trên Chrome/Excel.",
                    DirectUrl = "https://github.com/lamquangminh/EVKey/releases/download/Release/EVKey.zip",
                    FileName = "EVKey.zip", IsZipPortable = true, ZipExeName = "EVKey64.exe",
                    DetectKeywords = new[] { "EVKey" }
                },
                new AppCatalogItem {
                    Id = "unikey", Name = "UniKey 4.6 RC2 (64-bit)", Category = "office", DefaultOfficePack = false,
                    Description = "Bộ gõ tiếng Việt truyền thống siêu nhẹ, chuẩn chính chủ unikey.org.",
                    DirectUrl = "https://www.unikey.org/assets/release/unikey46RC2-230919-win64.zip",
                    FileName = "UniKey46RC2-x64.zip", IsZipPortable = true, ZipExeName = "UniKeyNT.exe",
                    DetectKeywords = new[] { "UniKey" }
                },
                new AppCatalogItem {
                    Id = "7zip", Name = "7-Zip (Giải nén miễn phí)", Category = "office", DefaultOfficePack = true,
                    Description = "Giải nén file .zip, .rar, .7z, .iso tốc độ cao, hoàn toàn miễn phí không quảng cáo.",
                    FileName = "7zip-x64.msi", SilentArgs = "/qn /norestart",
                    WingetId = "7zip.7zip", DetectKeywords = new[] { "7-Zip" }
                },
                new AppCatalogItem {
                    Id = "winrar", Name = "WinRAR 64-bit", Category = "office", DefaultOfficePack = true,
                    Description = "Công cụ nén & giải nén .RAR quen thuộc cho văn phòng.",
                    FileName = "winrar-x64.exe", SilentArgs = "/S",
                    WingetId = "RARLab.WinRAR", DetectKeywords = new[] { "WinRAR" }
                },
                new AppCatalogItem {
                    Id = "zalo", Name = "Zalo PC", Category = "office", DefaultOfficePack = true,
                    Description = "Ứng dụng nhắn tin, gửi file công việc thiết yếu tại Việt Nam.",
                    FileName = "ZaloSetup.exe", SilentArgs = "/S", WingetId = "VNGCorp.Zalo",
                    DetectKeywords = new[] { "Zalo" }
                },
                new AppCatalogItem {
                    Id = "libreoffice", Name = "LibreOffice (Bộ Office miễn phí)", Category = "office", DefaultOfficePack = true,
                    Description = "Bộ soạn thảo Word, Excel, PowerPoint miễn phí mã nguồn mở, đọc chuẩn file .docx / .xlsx / .pptx.",
                    FileName = "LibreOffice-x64.msi", SilentArgs = "/qn /norestart",
                    WingetId = "TheDocumentFoundation.LibreOffice", DetectKeywords = new[] { "LibreOffice" }
                },
                new AppCatalogItem {
                    Id = "foxit", Name = "Foxit PDF Reader", Category = "office", DefaultOfficePack = true,
                    Description = "Đọc, ghi chú và ký file PDF nhẹ và nhanh hơn Adobe Reader.",
                    FileName = "FoxitPDFReader.exe", SilentArgs = "/VERYSILENT /SUPPRESSMSGBOXES /NORESTART", WingetId = "Foxit.FoxitReader",
                    DetectKeywords = new[] { "Foxit PDF", "Foxit Reader" }
                },
                new AppCatalogItem {
                    Id = "vlc", Name = "VLC Media Player", Category = "office", DefaultOfficePack = false,
                    Description = "Trình phát video & âm thanh đọc được mọi định dạng (.mkv, .mp4, .flac...).",
                    FileName = "vlc-x64.msi", SilentArgs = "/qn /norestart", WingetId = "VideoLAN.VLC",
                    DetectKeywords = new[] { "VLC media player" }
                },
                new AppCatalogItem {
                    Id = "ultraviewer", Name = "UltraViewer (Hỗ trợ từ xa)", Category = "office", DefaultOfficePack = true,
                    Description = "Điều khiển máy tính từ xa hỗ trợ khách hàng kỹ thuật nhanh chóng.",
                    DirectUrl = "https://www.ultraviewer.net/vi/UltraViewer_setup_6.6_vi.exe",
                    FileName = "UltraViewer_setup.exe", SilentArgs = "/VERYSILENT /SUPPRESSMSGBOXES /NORESTART",
                    WingetId = "DucFabulous.UltraViewer", DetectKeywords = new[] { "UltraViewer" }
                },
                new AppCatalogItem {
                    Id = "anydesk", Name = "AnyDesk", Category = "office", DefaultOfficePack = false,
                    Description = "Phần mềm điều khiển từ xa tốc độ cao, nhẹ, không lag.",
                    DirectUrl = "https://download.anydesk.com/AnyDesk.exe",
                    FileName = "AnyDesk.exe", SilentArgs = "--install \"C:\\Program Files (x86)\\AnyDesk\" --start-with-win --create-shortcuts --create-desktop-icon --silent",
                    WingetId = "AnyDesk.AnyDesk", DetectKeywords = new[] { "AnyDesk" }
                },
                new AppCatalogItem {
                    Id = "libreoffice", Name = "LibreOffice (Bộ Office miễn phí)", Category = "office", DefaultOfficePack = false,
                    Description = "Bộ soạn thảo văn bản, bảng tính, trình chiếu tương thích Word/Excel/PowerPoint.",
                    FileName = "LibreOffice.msi", SilentArgs = "/qn /norestart", WingetId = "TheDocumentFoundation.LibreOffice",
                    DetectKeywords = new[] { "LibreOffice", "Microsoft Office", "Microsoft 365" }
                },
                new AppCatalogItem {
                    Id = "firefox", Name = "Mozilla Firefox", Category = "office", DefaultOfficePack = false,
                    Description = "Trình duyệt web nhanh, bảo mật cao và tiết kiệm RAM.",
                    FileName = "FirefoxSetup.exe", SilentArgs = "/S", WingetId = "Mozilla.Firefox",
                    DetectKeywords = new[] { "Mozilla Firefox" }
                },
                new AppCatalogItem {
                    Id = "telegram", Name = "Telegram Desktop", Category = "office", DefaultOfficePack = false,
                    Description = "Ứng dụng nhắn tin, gửi file dung lượng lớn tốc độ cao.",
                    FileName = "TelegramSetup.exe", SilentArgs = "/VERYSILENT /NORESTART", WingetId = "Telegram.TelegramDesktop",
                    DetectKeywords = new[] { "Telegram Desktop" }
                },
                new AppCatalogItem {
                    Id = "zoom", Name = "Zoom Workplace", Category = "office", DefaultOfficePack = false,
                    Description = "Họp trực tuyến, học online và chia sẻ màn hình phổ biến.",
                    FileName = "ZoomInstaller.msi", SilentArgs = "/qn /norestart", WingetId = "Zoom.Zoom",
                    DetectKeywords = new[] { "Zoom" }
                },
                new AppCatalogItem {
                    Id = "teams", Name = "Microsoft Teams", Category = "office", DefaultOfficePack = false,
                    Description = "Làm việc nhóm, họp online và tích hợp Microsoft 365.",
                    FileName = "MSTeams.exe", WingetId = "Microsoft.Teams",
                    DetectKeywords = new[] { "Microsoft Teams" }
                },
                new AppCatalogItem {
                    Id = "sumatrapdf", Name = "SumatraPDF (Siêu nhẹ)", Category = "office", DefaultOfficePack = false,
                    Description = "Đọc PDF, EPUB, MOBI khởi động tức thì dưới 1 giây.",
                    FileName = "SumatraPDF.exe", SilentArgs = "-s -install", WingetId = "SumatraPDF.SumatraPDF",
                    DetectKeywords = new[] { "SumatraPDF" }
                },
                new AppCatalogItem {
                    Id = "notepadpp", Name = "Notepad++", Category = "office", DefaultOfficePack = false,
                    Description = "Trình soạn thảo văn bản & code siêu nhẹ thay thế Notepad.",
                    FileName = "npp.Installer.exe", SilentArgs = "/S", WingetId = "Notepad++.Notepad++",
                    DetectKeywords = new[] { "Notepad++" }
                },
                new AppCatalogItem {
                    Id = "discord", Name = "Discord", Category = "office", DefaultOfficePack = false,
                    Description = "Chat voice, stream màn hình và kết nối cộng đồng gaming/làm việc.",
                    FileName = "DiscordSetup.exe", SilentArgs = "-s", WingetId = "Discord.Discord",
                    DetectKeywords = new[] { "Discord" }
                },
                new AppCatalogItem {
                    Id = "spotify", Name = "Spotify", Category = "office", DefaultOfficePack = false,
                    Description = "Nghe nhạc, podcast trực tuyến chất lượng cao.",
                    FileName = "SpotifySetup.exe", WingetId = "Spotify.Spotify",
                    DetectKeywords = new[] { "Spotify" }
                },
                new AppCatalogItem {
                    Id = "obs", Name = "OBS Studio", Category = "office", DefaultOfficePack = false,
                    Description = "Quay màn hình và livestream chuyên nghiệp miễn phí.",
                    FileName = "OBS-Studio.exe", SilentArgs = "/S", WingetId = "OBSProject.OBSStudio",
                    DetectKeywords = new[] { "OBS Studio" }
                },
                new AppCatalogItem {
                    Id = "sharex", Name = "ShareX (Chụp & Quay màn hình)", Category = "office", DefaultOfficePack = false,
                    Description = "Chụp ảnh màn hình, ghi GIF, trích xuất chữ OCR và chỉnh sửa nhanh.",
                    FileName = "ShareX-Setup.exe", SilentArgs = "/VERYSILENT /NORESTART", WingetId = "ShareX.ShareX",
                    DetectKeywords = new[] { "ShareX" }
                },

                // ============ 2. THƯ VIỆN NỀN & CHỐNG LỖI THIẾU DLL ============
                new AppCatalogItem {
                    Id = "vcredist64", Name = "Visual C++ 2015–2022 (x64)", Category = "runtime", DefaultOfficePack = true,
                    Description = "Thư viện nền bắt buộc của Microsoft để chạy game, phần mềm đồ họa & không bị lỗi thiếu MSVCP140.dll.",
                    DirectUrl = "https://aka.ms/vs/17/release/vc_redist.x64.exe",
                    FileName = "vc_redist.x64.exe", SilentArgs = "/install /quiet /norestart",
                    WingetId = "Microsoft.VCRedist.2015+.x64", DetectKeywords = new[] { "Visual C++ 2015-2022 Redistributable (x64)", "Visual C++ 2022 X64" }
                },
                new AppCatalogItem {
                    Id = "vcredist86", Name = "Visual C++ 2015–2022 (x86)", Category = "runtime", DefaultOfficePack = true,
                    Description = "Thư viện nền 32-bit đi kèm để các ứng dụng/game 32-bit chạy ổn định.",
                    DirectUrl = "https://aka.ms/vs/17/release/vc_redist.x86.exe",
                    FileName = "vc_redist.x86.exe", SilentArgs = "/install /quiet /norestart",
                    WingetId = "Microsoft.VCRedist.2015+.x86", DetectKeywords = new[] { "Visual C++ 2015-2022 Redistributable (x86)", "Visual C++ 2022 X86" }
                },
                new AppCatalogItem {
                    Id = "directx", Name = "DirectX End-User Runtime", Category = "runtime", DefaultOfficePack = false,
                    Description = "Bổ sung các thư viện DirectX 9/10/11 cũ chống lỗi thiếu d3dx9_43.dll khi chơi game.",
                    DirectUrl = "https://download.microsoft.com/download/1/7/1/1718CCC4-6315-4D8E-9543-8E28A4E18C4C/dxwebsetup.exe",
                    FileName = "dxwebsetup.exe", SilentArgs = "/Q",
                    DetectKeywords = new[] { "DirectX" }
                },
                new AppCatalogItem {
                    Id = "dotnet8", Name = ".NET Desktop Runtime 8.0", Category = "runtime", DefaultOfficePack = false,
                    Description = "Môi trường chạy cho các phần mềm Windows hiện đại.",
                    FileName = "windowsdesktop-runtime-8.exe", SilentArgs = "/install /quiet /norestart", WingetId = "Microsoft.DotNet.DesktopRuntime.8",
                    DetectKeywords = new[] { "Microsoft Windows Desktop Runtime - 8." }
                },
                new AppCatalogItem {
                    Id = "pawnio", Name = "PawnIO (Driver Cảm Biến +12V & Nhiệt CPU)", Category = "runtime", DefaultOfficePack = false,
                    Description = "Driver có chữ ký số Microsoft WHQL giúp đọc +12V/+5V/+3.3V, VCore và nhiệt độ CPU trên Windows 11 24H2/25H2.",
                    FileName = "PawnIO_setup.exe", WingetId = "namazso.PawnIO", SilentArgs = "-install -silent",
                    DetectKeywords = new[] { "PawnIO" }
                },
                new AppCatalogItem {
                    Id = "temurin21", Name = "Eclipse Temurin JRE 21 (Java)", Category = "runtime", DefaultOfficePack = false,
                    Description = "Môi trường chạy Java Runtime chuẩn mã nguồn mở, nhẹ và bảo mật.",
                    FileName = "Temurin21.msi", SilentArgs = "/qn /norestart", WingetId = "EclipseAdoptium.Temurin.21.JRE",
                    DetectKeywords = new[] { "Temurin", "Java" }
                },

                // ============ 3. PHẦN MỀM ĐIỀU KHIỂN CHÍNH HÃNG LAPTOP (OEM) ============
                new AppCatalogItem {
                    Id = "armoury", Name = "ASUS Armoury Crate", Category = "oem", BrandMatch = "ASUS",
                    Description = "Điều khiển quạt, hiệu năng Turbo/Performance, LED RGB & MUX Switch cho ASUS ROG / TUF.",
                    DirectUrl = "https://dlcdnets.asus.com/pub/ASUS/mb/14Utilities/ArmouryCrateInstallTool.zip",
                    FileName = "ArmouryCrateInstallTool.zip", IsZipPortable = true, ZipExeName = "ArmouryCrateInstaller.exe",
                    DetectKeywords = new[] { "Armoury Crate", "ARMOURY CRATE" },
                    AppxPrefixes = new[] { "B9ECED6F.ArmouryCrate" }
                },
                new AppCatalogItem {
                    Id = "ghelper", Name = "G-Helper (Tối ưu ASUS siêu nhẹ)", Category = "oem", BrandMatch = "ASUS",
                    Description = "Thay thế Armoury Crate cực nhẹ (~5 MB): chỉnh quạt, giới hạn sạc pin 80%, MUX Switch cho ROG/TUF/Zenbook.",
                    DirectUrl = "https://github.com/seerge/g-helper/releases/latest/download/GHelper.zip",
                    FileName = "GHelper.zip", IsZipPortable = true, ZipExeName = "GHelper.exe",
                    DetectKeywords = new[] { "G-Helper", "GHelper" }
                },
                new AppCatalogItem {
                    Id = "myasus", Name = "MyASUS", Category = "oem", BrandMatch = "ASUS",
                    Description = "Cập nhật BIOS/Driver, giới hạn sạc bảo vệ pin 80% và chẩn đoán cho Laptop ASUS.",
                    WingetId = "9N7R5S6B0ZZH", WingetSource = "msstore",
                    DetectKeywords = new[] { "MyASUS" }, AppxPrefixes = new[] { "B9ECED6F.ASUSPCAssistant" }
                },
                new AppCatalogItem {
                    Id = "nitrosense", Name = "Acer NitroSense", Category = "oem", BrandMatch = "ACER",
                    Description = "Điều chỉnh tốc độ quạt CoolBoost, chế độ hiệu năng & đèn bàn phím cho Acer Nitro 5 / V15 (hoặc tự cài nếu có file trong apps\\).",
                    FileName = "NitroSense_Setup.exe",
                    PortalUrl = "https://www.acer.com/vn-vi/support/drivers-and-manuals",
                    DetectKeywords = new[] { "NitroSense", "Nitro Sense" },
                    AppxPrefixes = new[] { "AcerIncorporated.NitroSense" }
                },
                new AppCatalogItem {
                    Id = "predatorsense", Name = "Acer PredatorSense", Category = "oem", BrandMatch = "ACER",
                    Description = "Trung tâm điều khiển quạt, ép xung GPU & LED RGB cho Acer Predator Helios / Triton.",
                    FileName = "PredatorSense_Setup.exe",
                    PortalUrl = "https://www.acer.com/vn-vi/support/drivers-and-manuals",
                    DetectKeywords = new[] { "PredatorSense", "Predator Sense" },
                    AppxPrefixes = new[] { "AcerIncorporated.PredatorSense" }
                },
                new AppCatalogItem {
                    Id = "vantage", Name = "Lenovo Vantage", Category = "oem", BrandMatch = "LENOVO",
                    Description = "Cập nhật Driver, chế độ bảo vệ pin Conservation Mode & chỉnh hiệu năng cho ThinkPad/IdeaPad/Legion.",
                    WingetId = "9WZDNCRFJ4MV", WingetSource = "msstore",
                    DetectKeywords = new[] { "Lenovo Vantage" }, AppxPrefixes = new[] { "E046963F.LenovoCompanion" }
                },
                new AppCatalogItem {
                    Id = "legiontoolkit", Name = "Lenovo Legion Toolkit", Category = "oem", BrandMatch = "LENOVO",
                    Description = "Công cụ mã nguồn mở siêu nhẹ thay Lenovo Vantage cho dòng Lenovo Legion / LOQ.",
                    FileName = "LenovoLegionToolkitSetup.exe", WingetId = "BartoszCichecki.LenovoLegionToolkit",
                    DetectKeywords = new[] { "Lenovo Legion Toolkit" }
                },
                new AppCatalogItem {
                    Id = "msicenter", Name = "MSI Center", Category = "oem", BrandMatch = "MSI",
                    Description = "Điều chỉnh quạt Cooler Boost, MUX Switch, Mystic Light & giới hạn pin cho Laptop / Mainboard MSI.",
                    WingetId = "9NVMNJCR03XV", WingetSource = "msstore",
                    DetectKeywords = new[] { "MSI Center" }, AppxPrefixes = new[] { "9426MICRO-STARINTERNATION.MSICenter" }
                },
                new AppCatalogItem {
                    Id = "omenhub", Name = "HP OMEN Gaming Hub", Category = "oem", BrandMatch = "HP",
                    Description = "Quản lý hiệu năng, quạt tản nhiệt và dưới áp cho Laptop HP Victus / OMEN.",
                    WingetId = "9NQDW009T0T5", WingetSource = "msstore",
                    DetectKeywords = new[] { "OMEN Gaming Hub", "HP System Event" }, AppxPrefixes = new[] { "AD2F1837.OMENCommandCenter" }
                },
                new AppCatalogItem {
                    Id = "dellupdate", Name = "Dell Command | Update", Category = "oem", BrandMatch = "DELL",
                    Description = "Tự động tải và cài đặt đầy đủ Driver & BIOS chính hãng cho Laptop Dell.",
                    FileName = "DellCommandUpdate.exe", WingetId = "Dell.CommandUpdate",
                    DetectKeywords = new[] { "Dell Command | Update", "Dell SupportAssist" }
                },
                new AppCatalogItem {
                    Id = "nvidiaapp", Name = "NVIDIA App (Driver & Game Ready)", Category = "oem", BrandMatch = "NVIDIA",
                    Description = "Cập nhật Driver NVIDIA GeForce chính chủ, tối ưu game và quay màn hình cho máy có card rời NVIDIA.",
                    FileName = "NVIDIA_App.exe", WingetId = "Nvidia.NvidiaApp",
                    DetectKeywords = new[] { "NVIDIA App", "NVIDIA GeForce Experience" }
                },

                // ============ 4. TIỆN ÍCH KỸ THUẬT & BẢO TRÌ ============
                new AppCatalogItem {
                    Id = "cpuz", Name = "CPU-Z", Category = "util",
                    Description = "Xem thông số sâu CPU, Mainboard, timing RAM (CL-tRCD-tRP).",
                    FileName = "cpu-z.exe", SilentArgs = "/VERYSILENT /SUPPRESSMSGBOXES /NORESTART", WingetId = "CPUID.CPU-Z", DetectKeywords = new[] { "CPU-Z" }
                },
                new AppCatalogItem {
                    Id = "gpuz", Name = "GPU-Z", Category = "util",
                    Description = "Kiểm tra thông số chi tiết VBIOS, VRAM hãng Samsung/Hynix/Micron cho VGA.",
                    FileName = "GPU-Z.exe", SilentArgs = "-installSilent", WingetId = "TechPowerUp.GPU-Z", DetectKeywords = new[] { "GPU-Z" }
                },
                new AppCatalogItem {
                    Id = "cdi", Name = "CrystalDiskInfo", Category = "util",
                    Description = "Phần mềm kiểm tra SMART ổ cứng SSD/HDD phổ biến.",
                    FileName = "CrystalDiskInfo.exe", SilentArgs = "/VERYSILENT /SUPPRESSMSGBOXES /NORESTART", WingetId = "CrystalDewWorld.CrystalDiskInfo", DetectKeywords = new[] { "CrystalDiskInfo" }
                },
                new AppCatalogItem {
                    Id = "hdsentinel", Name = "Hard Disk Sentinel Pro", Category = "util",
                    Description = "Kiểm tra % sức khỏe, nhiệt độ, SMART và test bề mặt ổ cứng SSD/HDD chuyên sâu.",
                    FileName = "HDSentinel_Pro_Setup.exe", SilentArgs = "/VERYSILENT /SUPPRESSMSGBOXES /NORESTART", WingetId = "JanosMathe.HardDiskSentinel.Professional", DetectKeywords = new[] { "Hard Disk Sentinel" }
                },
                new AppCatalogItem {
                    Id = "batterymon", Name = "BatteryMon (PassMark)", Category = "util",
                    Description = "Theo dõi biểu đồ xả/sạc Pin Laptop, dung lượng thực tế (mWh) và tốc độ chai pin theo giây.",
                    FileName = "batmon.exe", SilentArgs = "/VERYSILENT /SUPPRESSMSGBOXES /NORESTART", WingetId = "PassMark.BatteryMon", DetectKeywords = new[] { "BatteryMon" }
                },
                new AppCatalogItem {
                    Id = "everything", Name = "Everything Search", Category = "util",
                    Description = "Tìm kiếm mọi file trên ổ cứng tức thì trong 0,1 giây.",
                    FileName = "Everything-Setup.exe", SilentArgs = "/S", WingetId = "voidtools.Everything", DetectKeywords = new[] { "Everything" }
                },
                new AppCatalogItem {
                    Id = "revo", Name = "Revo Uninstaller Free", Category = "util",
                    Description = "Gỡ sạch tận gốc ứng dụng rác và khóa Registry còn sót lại.",
                    FileName = "RevoUninstaller.exe", SilentArgs = "/VERYSILENT /SUPPRESSMSGBOXES /NORESTART", WingetId = "RevoUninstaller.RevoUninstaller", DetectKeywords = new[] { "Revo Uninstaller" }
                },
                new AppCatalogItem {
                    Id = "hwinfo", Name = "HWiNFO64", Category = "util",
                    Description = "Đọc cảm biến phần cứng chuyên sâu toàn bộ hệ thống.",
                    FileName = "HWiNFO64.exe", SilentArgs = "/VERYSILENT /NORESTART", WingetId = "REALiX.HWiNFO", DetectKeywords = new[] { "HWiNFO" }
                },
                new AppCatalogItem {
                    Id = "cdm", Name = "CrystalDiskMark", Category = "util",
                    Description = "Đo tốc độ đọc/ghi tuần tự và 4K chuẩn quốc tế cho SSD/HDD.",
                    FileName = "CrystalDiskMark.exe", SilentArgs = "/VERYSILENT /NORESTART", WingetId = "CrystalDewWorld.CrystalDiskMark", DetectKeywords = new[] { "CrystalDiskMark" }
                },
                new AppCatalogItem {
                    Id = "rufus", Name = "Rufus (Tạo USB Boot)", Category = "util",
                    Description = "Công cụ tạo USB cài Windows 10/11 chuẩn UEFI/Legacy phổ biến nhất.",
                    FileName = "rufus.exe", WingetId = "Rufus.Rufus", DetectKeywords = new[] { "Rufus" }
                },
                new AppCatalogItem {
                    Id = "afterburner", Name = "MSI Afterburner", Category = "util",
                    Description = "Theo dõi FPS/nhiệt độ trong game (OSD) và điều chỉnh quạt VGA.",
                    FileName = "MSIAfterburnerSetup.exe", SilentArgs = "/S", WingetId = "Guru3D.Afterburner", DetectKeywords = new[] { "MSI Afterburner" }
                },
                new AppCatalogItem {
                    Id = "vscode", Name = "Visual Studio Code", Category = "util",
                    Description = "Trình soạn thảo mã nguồn chuyên nghiệp, nhẹ và đa năng.",
                    FileName = "VSCodeSetup.exe", SilentArgs = "/VERYSILENT /NORESTART /MERGETASKS=!runcode", WingetId = "Microsoft.VisualStudioCode", DetectKeywords = new[] { "Visual Studio Code" }
                }
            };
        }

        // ===================== 1. SCAN INSTALLED APPS & CACHED INSTALLERS =====================
        public Dictionary<string, object> GetCatalogAndStatus()
        {
            var installedNames = ReadInstalledDisplayNames();
            var appxFolders = ReadInstalledAppxPackageFolders();
            string saveDir = SaveDirectory;

            // Detect machine brand + NVIDIA GPU to highlight recommended OEM apps!
            string brandContext = "";
            try
            {
                var sp = _hw.GetSpecsSnapshot(false);
                if (sp != null && !sp.ContainsKey("loading"))
                {
                    brandContext = Convert.ToString(sp["machine"] ?? "") + " ";
                    var bd = sp["board"] as Dictionary<string, object>;
                    if (bd != null) brandContext += Convert.ToString(bd["maker"] ?? "") + " " + Convert.ToString(bd["model"] ?? "") + " ";
                    var gpus = sp["gpus"] as List<Dictionary<string, object>>;
                    if (gpus != null)
                    {
                        foreach (var g in gpus) brandContext += Convert.ToString(g["name"] ?? "") + " ";
                    }
                }
            }
            catch { }
            brandContext = brandContext.ToUpperInvariant();

            var itemsOut = new List<Dictionary<string, object>>();
            int installedCount = 0;
            int missingOfficeCount = 0;

            foreach (var app in _catalog)
            {
                bool isInstalled = CheckAppInstalled(app, installedNames, appxFolders);
                string cachedFile = FindCachedInstaller(saveDir, app);
                bool hasCached = !string.IsNullOrEmpty(cachedFile);
                double cachedMb = 0;
                if (hasCached)
                {
                    try { cachedMb = Math.Round(new FileInfo(cachedFile).Length / 1048576.0, 1); } catch { }
                }

                bool recommendedForThisPc = false;
                if (!string.IsNullOrEmpty(app.BrandMatch))
                {
                    if (app.BrandMatch == "MSI")
                        recommendedForThisPc = brandContext.Contains("MSI") || brandContext.Contains("MICRO-STAR");
                    else
                        recommendedForThisPc = brandContext.Contains(app.BrandMatch);
                }

                if (isInstalled) installedCount++;
                if (app.DefaultOfficePack && !isInstalled) missingOfficeCount++;

                string qState = "";
                lock (_lock)
                {
                    _prog.ItemStates.TryGetValue(app.Id, out qState);
                }

                itemsOut.Add(new Dictionary<string, object>
                {
                    { "id", app.Id },
                    { "name", app.Name },
                    { "cat", app.Category },
                    { "desc", app.Description },
                    { "officePack", app.DefaultOfficePack },
                    { "brandMatch", app.BrandMatch ?? "" },
                    { "recommended", recommendedForThisPc },
                    { "installed", isInstalled },
                    { "cached", hasCached },
                    { "cachedMb", cachedMb },
                    { "cachedName", hasCached ? Path.GetFileName(cachedFile) : "" },
                    { "canAutoDownload", !string.IsNullOrEmpty(app.DirectUrl) || (!string.IsNullOrEmpty(app.WingetId) && _hasWinget) },
                    { "portalUrl", app.PortalUrl ?? "" },
                    { "qState", qState ?? "" }
                });
            }

            return new Dictionary<string, object>
            {
                { "saveDir", saveDir },
                { "hasWinget", _hasWinget },
                { "installedCount", installedCount },
                { "missingOfficeCount", missingOfficeCount },
                { "items", itemsOut },
                { "progress", GetProgressSnapshot() }
            };
        }

        public Dictionary<string, object> GetProgressSnapshot()
        {
            lock (_lock)
            {
                return new Dictionary<string, object>
                {
                    { "running", _prog.Running },
                    { "downloadOnly", _prog.DownloadOnly },
                    { "cancelRequested", _prog.CancelRequested },
                    { "total", _prog.TotalCount },
                    { "done", _prog.CompletedCount },
                    { "curId", _prog.CurrentAppId },
                    { "curName", _prog.CurrentAppName },
                    { "phase", _prog.Phase },
                    { "pct", _prog.CurrentPct },
                    { "dlMb", Math.Round(_prog.DownloadedMb, 1) },
                    { "totMb", Math.Round(_prog.TotalMb, 1) },
                    { "speed", Math.Round(_prog.SpeedMBs, 1) },
                    { "itemStates", new Dictionary<string, string>(_prog.ItemStates) },
                    { "logs", new List<string>(_prog.Logs) }
                };
            }
        }

        private static HashSet<string> ReadInstalledDisplayNames()
        {
            var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            string[] regPaths = new[]
            {
                @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall",
                @"SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall"
            };
            foreach (var p in regPaths)
            {
                ReadUninstallHive(Registry.LocalMachine, p, set);
                ReadUninstallHive(Registry.CurrentUser, p, set);
            }
            return set;
        }

        private static void ReadUninstallHive(RegistryKey hive, string path, HashSet<string> set)
        {
            try
            {
                using (var rk = hive.OpenSubKey(path))
                {
                    if (rk == null) return;
                    foreach (var sub in rk.GetSubKeyNames())
                    {
                        using (var sk = rk.OpenSubKey(sub))
                        {
                            if (sk == null) continue;
                            string dn = Convert.ToString(sk.GetValue("DisplayName") ?? "").Trim();
                            if (!string.IsNullOrEmpty(dn)) set.Add(dn);
                        }
                    }
                }
            }
            catch { }
        }

        private static List<string> ReadInstalledAppxPackageFolders()
        {
            var list = new List<string>();
            try
            {
                string pkgDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Packages");
                if (Directory.Exists(pkgDir))
                {
                    foreach (var d in Directory.GetDirectories(pkgDir))
                        list.Add(Path.GetFileName(d));
                }
            }
            catch { }
            return list;
        }

        private static bool CheckAppInstalled(AppCatalogItem app, HashSet<string> installedNames, List<string> appxFolders)
        {
            if (app.DetectKeywords != null)
            {
                foreach (var kw in app.DetectKeywords)
                {
                    foreach (var dn in installedNames)
                    {
                        if (dn.IndexOf(kw, StringComparison.OrdinalIgnoreCase) >= 0)
                            return true;
                    }
                }
            }
            if (app.AppxPrefixes != null)
            {
                foreach (var pref in app.AppxPrefixes)
                {
                    foreach (var f in appxFolders)
                    {
                        if (f.StartsWith(pref, StringComparison.OrdinalIgnoreCase))
                            return true;
                    }
                }
            }
            // Check portable-installed folders created by LapDoctor
            if (app.IsZipPortable && !string.IsNullOrEmpty(app.ZipExeName))
            {
                string p1 = Path.Combine(@"C:\Program Files\LapDoctorApps", app.Id, app.ZipExeName);
                string p2 = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "LapDoctorApps", app.Id, app.ZipExeName);
                if (File.Exists(p1) || File.Exists(p2)) return true;
                if (app.Id == "unikey" && (Directory.Exists(@"C:\Program Files\UniKey") || File.Exists(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), "UniKey.lnk"))))
                    return true;
                if (app.Id == "evkey" && (Directory.Exists(@"C:\Program Files\EVKey") || File.Exists(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), "EVKey.lnk"))))
                    return true;
            }
            return false;
        }

        private static string FindCachedInstaller(string saveDir, AppCatalogItem app)
        {
            if (string.IsNullOrEmpty(saveDir) || !Directory.Exists(saveDir)) return "";
            if (!string.IsNullOrEmpty(app.FileName))
            {
                string p1 = Path.Combine(saveDir, app.FileName);
                if (File.Exists(p1) && new FileInfo(p1).Length > 100 * 1024) return p1;

                string sub = Path.Combine(saveDir, app.Id);
                if (Directory.Exists(sub))
                {
                    foreach (var f in Directory.GetFiles(sub))
                    {
                        string ext = Path.GetExtension(f).ToLowerInvariant();
                        if ((ext == ".exe" || ext == ".msi" || ext == ".zip") && new FileInfo(f).Length > 100 * 1024)
                            return f;
                    }
                }
            }
            return "";
        }

        // ===================== 2. START / STOP DOWNLOAD & AUTO-INSTALL QUEUE =====================
        public Dictionary<string, object> StartQueue(string idsCsv, bool downloadOnly)
        {
            var ids = (idsCsv ?? "").Split(new[] { ',', ';', '"' }, StringSplitOptions.RemoveEmptyEntries)
                .Select(x => x.Trim()).Where(x => x.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase).ToList();

            var selected = new List<AppCatalogItem>();
            foreach (var id in ids)
            {
                var found = _catalog.FirstOrDefault(a => string.Equals(a.Id, id, StringComparison.OrdinalIgnoreCase));
                if (found != null) selected.Add(found);
            }

            if (selected.Count == 0)
                return new Dictionary<string, object> { { "ok", false }, { "message", "Vui lòng tích chọn ít nhất 1 ứng dụng." } };

            lock (_lock)
            {
                if (_prog.Running)
                    return new Dictionary<string, object> { { "ok", false }, { "message", "Đang có tiến trình tải/cài đặt đang chạy. Hãy đợi xong hoặc bấm Dừng." } };

                _cancelFlag = false;
                _prog.Running = true;
                _prog.DownloadOnly = downloadOnly;
                _prog.CancelRequested = false;
                _prog.TotalCount = selected.Count;
                _prog.CompletedCount = 0;
                _prog.CurrentAppId = "";
                _prog.CurrentAppName = "";
                _prog.Phase = "Đang chuẩn bị danh sách…";
                _prog.CurrentPct = 0;
                _prog.DownloadedMb = 0;
                _prog.TotalMb = 0;
                _prog.SpeedMBs = 0;
                _prog.ItemStates.Clear();
                _prog.Logs.Clear();

                foreach (var a in selected) _prog.ItemStates[a.Id] = "queued";
            }

            _workerThread = new Thread(() => RunQueueWorker(selected, downloadOnly))
            {
                IsBackground = true,
                Name = "LapDoctor_AppInstaller"
            };
            _workerThread.Start();

            return new Dictionary<string, object>
            {
                { "ok", true },
                { "message", (downloadOnly ? "Bắt đầu tải " : "Bắt đầu tải & tự động cài đặt ") + selected.Count + " ứng dụng…" }
            };
        }

        public Dictionary<string, object> StartUninstallQueue(string idsCsv)
        {
            var ids = (idsCsv ?? "").Split(new[] { ',', ';', ' ' }, StringSplitOptions.RemoveEmptyEntries)
                                    .Select(x => x.Trim())
                                    .Distinct(StringComparer.OrdinalIgnoreCase)
                                    .ToList();
            var selected = new List<AppCatalogItem>();
            foreach (var id in ids)
            {
                var found = _catalog.FirstOrDefault(a => string.Equals(a.Id, id, StringComparison.OrdinalIgnoreCase));
                if (found != null) selected.Add(found);
            }
            if (selected.Count == 0)
                return new Dictionary<string, object> { { "ok", false }, { "message", "Chưa chọn ứng dụng hợp lệ để gỡ cài đặt." } };

            lock (_lock)
            {
                if (_prog.Running)
                    return new Dictionary<string, object> { { "ok", false }, { "message", "Đang có tiến trình cài/gỡ ứng dụng đang chạy. Hãy đợi xong hoặc bấm Dừng." } };

                _cancelFlag = false;
                _prog.Running = true;
                _prog.DownloadOnly = false;
                _prog.CancelRequested = false;
                _prog.TotalCount = selected.Count;
                _prog.CompletedCount = 0;
                _prog.CurrentAppId = "";
                _prog.CurrentAppName = "";
                _prog.Phase = "Đang chuẩn bị gỡ cài đặt…";
                _prog.CurrentPct = 0;
                _prog.DownloadedMb = 0;
                _prog.TotalMb = 0;
                _prog.SpeedMBs = 0;
                _prog.ItemStates.Clear();
                _prog.Logs.Clear();
                foreach (var a in selected) _prog.ItemStates[a.Id] = "queued";
            }

            _workerThread = new Thread(() => RunUninstallWorker(selected))
            {
                IsBackground = true,
                Name = "LapDoctor_AppUninstaller"
            };
            _workerThread.Start();

            return new Dictionary<string, object>
            {
                { "ok", true },
                { "message", "Bắt đầu gỡ cài đặt " + selected.Count + " ứng dụng…" }
            };
        }

        private void RunUninstallWorker(List<AppCatalogItem> queue)
        {
            AddLog("=== Bắt đầu gỡ " + queue.Count + " ứng dụng ===");
            foreach (var app in queue)
            {
                if (_cancelFlag) break;
                lock (_lock)
                {
                    _prog.CurrentAppId = app.Id;
                    _prog.CurrentAppName = app.Name;
                    _prog.Phase = "Đang gỡ cài đặt " + app.Name + "…";
                    _prog.CurrentPct = 35;
                    _prog.ItemStates[app.Id] = "installing";
                }
                AddLog("🗑 Đang gỡ: " + app.Name + "…");
                bool ok = UninstallSingleApp(app);
                lock (_lock)
                {
                    _prog.ItemStates[app.Id] = ok ? "done" : "error";
                    _prog.CompletedCount++;
                    _prog.CurrentPct = 100;
                }
                AddLog(ok ? ("✔ Đã gỡ xong: " + app.Name) : ("✖ Không thể gỡ tự động: " + app.Name));
            }
            lock (_lock)
            {
                _prog.Running = false;
                _prog.Phase = _cancelFlag ? "Đã dừng theo yêu cầu" : "Đã hoàn tất gỡ ứng dụng!";
            }
        }

        private bool UninstallSingleApp(AppCatalogItem app)
        {
            try
            {
                // 1. Portable ZIP apps (EVKey / UniKey)
                if (app.IsZipPortable)
                {
                    if (!string.IsNullOrEmpty(app.ZipExeName))
                    {
                        string procName = Path.GetFileNameWithoutExtension(app.ZipExeName);
                        foreach (var p in Process.GetProcessesByName(procName))
                        {
                            try { p.Kill(); } catch { }
                        }
                    }
                    string pDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "LapDoctorApps", app.Id);
                    if (Directory.Exists(pDir))
                    {
                        try { Directory.Delete(pDir, true); } catch { }
                    }
                    string lnk = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), app.Name + ".lnk");
                    if (File.Exists(lnk)) { try { File.Delete(lnk); } catch { } }
                    return !Directory.Exists(pDir);
                }

                // 2. Try Winget silent uninstall first (cleanest)
                if (!string.IsNullOrEmpty(app.WingetId) && CheckWingetExists())
                {
                    string outTxt;
                    string wArgs = "uninstall --id \"" + app.WingetId + "\" --silent --accept-source-agreements --disable-interactivity";
                    int code = RunTrackedProcess("winget.exe", wArgs, out outTxt);
                    if (code == 0) return true;
                }

                // 3. Fallback: Registry QuietUninstallString / UninstallString
                if (app.DetectKeywords != null && app.DetectKeywords.Length > 0)
                {
                    var roots = new[]
                    {
                        Tuple.Create(Registry.LocalMachine, @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall"),
                        Tuple.Create(Registry.LocalMachine, @"SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall"),
                        Tuple.Create(Registry.CurrentUser, @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall")
                    };
                    foreach (var r in roots)
                    {
                        try
                        {
                            using (var key = r.Item1.OpenSubKey(r.Item2))
                            {
                                if (key == null) continue;
                                foreach (var sub in key.GetSubKeyNames())
                                {
                                    using (var sk = key.OpenSubKey(sub))
                                    {
                                        if (sk == null) continue;
                                        string dn = Convert.ToString(sk.GetValue("DisplayName") ?? "").Trim();
                                        if (string.IsNullOrEmpty(dn)) continue;
                                        if (!app.DetectKeywords.Any(kw => dn.IndexOf(kw, StringComparison.OrdinalIgnoreCase) >= 0)) continue;
                                        string qCmd = Convert.ToString(sk.GetValue("QuietUninstallString") ?? "").Trim();
                                        string uCmd = Convert.ToString(sk.GetValue("UninstallString") ?? "").Trim();
                                        string cmd = !string.IsNullOrEmpty(qCmd) ? qCmd : uCmd;
                                        if (string.IsNullOrEmpty(cmd)) continue;
                                        if (cmd.IndexOf("msiexec", StringComparison.OrdinalIgnoreCase) >= 0 && cmd.IndexOf("/I", StringComparison.OrdinalIgnoreCase) >= 0)
                                            cmd = System.Text.RegularExpressions.Regex.Replace(cmd, @"/I\b", "/X", System.Text.RegularExpressions.RegexOptions.IgnoreCase) + " /qn /norestart";
                                        string outTxt;
                                        int code = RunTrackedProcess("cmd.exe", "/c " + cmd, out outTxt);
                                        if (code == 0 || code == 3010) return true;
                                    }
                                }
                            }
                        }
                        catch { }
                    }
                }
            }
            catch (Exception ex)
            {
                AddLog("Lỗi gỡ " + app.Name + ": " + ex.Message);
            }
            return false;
        }

        public Dictionary<string, object> StartUpgradeAll()
        {
            if (!CheckWingetExists())
                return new Dictionary<string, object> { { "ok", false }, { "message", "Máy chưa có Winget (App Installer) để nâng cấp tự động." } };

            lock (_lock)
            {
                if (_prog.Running)
                    return new Dictionary<string, object> { { "ok", false }, { "message", "Đang có tiến trình tải/cài đặt đang chạy. Hãy đợi xong hoặc bấm Dừng." } };

                _cancelFlag = false;
                _prog.Running = true;
                _prog.DownloadOnly = false;
                _prog.CancelRequested = false;
                _prog.TotalCount = 1;
                _prog.CompletedCount = 0;
                _prog.CurrentAppId = "upgrade_all";
                _prog.CurrentAppName = "Nâng cấp toàn bộ phần mềm (Winget)";
                _prog.Phase = "Đang kiểm tra & nâng cấp hàng loạt…";
                _prog.CurrentPct = 20;
                _prog.DownloadedMb = 0;
                _prog.TotalMb = 0;
                _prog.SpeedMBs = 0;
                _prog.ItemStates.Clear();
                _prog.Logs.Clear();
                _prog.Logs.Add("[" + DateTime.Now.ToString("HH:mm:ss") + "] Bắt đầu: winget upgrade --all --silent");
            }

            _workerThread = new Thread(() =>
            {
                try
                {
                    var psi = new ProcessStartInfo
                    {
                        FileName = "winget.exe",
                        Arguments = "upgrade --all --silent --accept-package-agreements --accept-source-updates --accept-source-agreements --disable-interactivity",
                        UseShellExecute = false,
                        RedirectStandardOutput = true,
                        RedirectStandardError = true,
                        StandardOutputEncoding = Encoding.UTF8,
                        CreateNoWindow = true
                    };
                    using (var p = Process.Start(psi))
                    {
                        if (p != null)
                        {
                            while (!p.StandardOutput.EndOfStream)
                            {
                                string line = p.StandardOutput.ReadLine();
                                if (!string.IsNullOrWhiteSpace(line))
                                {
                                    lock (_lock)
                                    {
                                        if (_prog.Logs.Count > 150) _prog.Logs.RemoveAt(0);
                                        _prog.Logs.Add(line.Trim());
                                        _prog.CurrentPct = Math.Min(92, _prog.CurrentPct + 4);
                                    }
                                }
                                if (_cancelFlag)
                                {
                                    try { if (!p.HasExited) p.Kill(); } catch { }
                                    break;
                                }
                            }
                            p.WaitForExit(10000);
                        }
                    }
                    lock (_lock)
                    {
                        _prog.CompletedCount = 1;
                        _prog.CurrentPct = 100;
                        _prog.Phase = _cancelFlag ? "Đã dừng nâng cấp" : "Hoàn tất nâng cấp hàng loạt!";
                        _prog.Logs.Add("[" + DateTime.Now.ToString("HH:mm:ss") + "] " + _prog.Phase);
                    }
                }
                catch (Exception ex)
                {
                    lock (_lock)
                    {
                        _prog.Phase = "Lỗi nâng cấp: " + ex.Message;
                        _prog.Logs.Add(_prog.Phase);
                    }
                }
                finally
                {
                    lock (_lock) { _prog.Running = false; }
                }
            })
            {
                IsBackground = true,
                Name = "LapTool_AppUpgradeAll"
            };
            _workerThread.Start();

            return new Dictionary<string, object> { { "ok", true }, { "message", "Đang kiểm tra và nâng cấp hàng loạt phần mềm…" } };
        }

        public Dictionary<string, object> StopQueue()
        {
            _cancelFlag = true;
            lock (_lock)
            {
                _prog.CancelRequested = true;
                _prog.Phase = "Đang dừng tiến trình theo yêu cầu…";
            }
            try { if (_activeWebReq != null) _activeWebReq.Abort(); } catch { }
            try
            {
                if (_activeProc != null && !_activeProc.HasExited)
                    _activeProc.Kill();
            }
            catch { }
            AddLog("■ Người dùng đã bấm Dừng tiến trình.");
            return new Dictionary<string, object> { { "ok", true }, { "message", "Đã gửi lệnh dừng ngay lập tức." } };
        }

        private void RunQueueWorker(List<AppCatalogItem> queue, bool downloadOnly)
        {
            string saveDir = SaveDirectory;
            try { Directory.CreateDirectory(saveDir); } catch { }
            AddLog("Thư mục lưu bộ cài: " + saveDir);

            foreach (var app in queue)
            {
                if (_cancelFlag)
                {
                    SetItemState(app.Id, "stopped");
                    continue;
                }

                lock (_lock)
                {
                    _prog.CurrentAppId = app.Id;
                    _prog.CurrentAppName = app.Name;
                    _prog.CurrentPct = 0;
                    _prog.DownloadedMb = 0;
                    _prog.TotalMb = 0;
                    _prog.SpeedMBs = 0;
                }

                try
                {
                    // Case A: Model-specific OEM portal (like Acer NitroSense / PredatorSense) when no local cached exe exists
                    string cachedPath = FindCachedInstaller(saveDir, app);
                    if (string.IsNullOrEmpty(cachedPath) && string.IsNullOrEmpty(app.DirectUrl) && string.IsNullOrEmpty(app.WingetId) && !string.IsNullOrEmpty(app.PortalUrl))
                    {
                        AddLog("ℹ " + app.Name + " yêu cầu chọn đúng mã máy trên trang hãng — đang mở trang tải chính chủ…");
                        try { Process.Start(new ProcessStartInfo(app.PortalUrl) { UseShellExecute = true }); } catch { }
                        SetItemState(app.Id, "portal");
                        IncrementDone();
                        continue;
                    }

                    // Step 1: Download if not already cached in saveDir
                    string localFile = cachedPath;
                    bool usedWingetDirectInstall = false;

                    if (string.IsNullOrEmpty(localFile))
                    {
                        if (!string.IsNullOrEmpty(app.DirectUrl))
                        {
                            SetItemState(app.Id, "downloading");
                            SetPhase("Đang tải " + app.Name + "…");
                            AddLog("⬇ Đang tải " + app.Name + " từ nguồn chính chủ…");
                            string targetPath = Path.Combine(saveDir, app.FileName);
                            string dlErr;
                            if (DownloadFileWithProgress(app.DirectUrl, targetPath, out dlErr))
                            {
                                localFile = targetPath;
                                AddLog("✔ Đã lưu " + app.FileName + " vào thư mục lưu.");
                            }
                            else if (_cancelFlag)
                            {
                                SetItemState(app.Id, "stopped");
                                continue;
                            }
                            else
                            {
                                AddLog("⚠ Tải trực tiếp " + app.Name + " thất bại (" + dlErr + ")" + (_hasWinget && !string.IsNullOrEmpty(app.WingetId) ? " — tự chuyển sang Winget…" : ""));
                            }
                        }

                        // Fallback or primary Winget path
                        if (string.IsNullOrEmpty(localFile) && _hasWinget && !string.IsNullOrEmpty(app.WingetId))
                        {
                            bool isMsStore = string.Equals(app.WingetSource, "msstore", StringComparison.OrdinalIgnoreCase);
                            if (!isMsStore)
                            {
                                // Always download installer into SaveDir/<id>/ first so it's cached for USB offline reuse AND installs reliably!
                                SetItemState(app.Id, "downloading");
                                SetPhase("Đang tải bộ cài " + app.Name + " vào thư mục lưu…");
                                AddLog("⬇ Đang tải bộ cài " + app.Name + " (" + app.WingetId + ") về thư mục lưu…");
                                lock (_lock) { _prog.CurrentPct = 30; }
                                string subDir = Path.Combine(saveDir, app.Id);
                                Directory.CreateDirectory(subDir);
                                string wArgs = "download --id \"" + app.WingetId + "\" --exact -d \"" + subDir + "\" --accept-package-agreements --accept-source-agreements --disable-interactivity";
                                string wOut;
                                int ec = RunTrackedProcess("winget.exe", wArgs, out wOut);
                                if (_cancelFlag) { SetItemState(app.Id, "stopped"); continue; }
                                localFile = FindCachedInstaller(saveDir, app);
                                if (ec == 0 && !string.IsNullOrEmpty(localFile))
                                {
                                    lock (_lock) { _prog.CurrentPct = 100; }
                                    AddLog("✔ Đã tải & lưu thành công: " + Path.GetFileName(localFile));
                                }
                                else if (downloadOnly)
                                {
                                    AddLog("✖ Không tải được " + app.Name + ": " + ExtractLastLine(wOut, ec));
                                    SetItemState(app.Id, "error");
                                    IncrementDone();
                                    continue;
                                }
                            }

                            // If MS Store app (or winget download didn't yield a standalone file), run winget install directly
                            if (string.IsNullOrEmpty(localFile) && !downloadOnly)
                            {
                                SetItemState(app.Id, "installing");
                                SetPhase("Đang tải & tự động cài đặt " + app.Name + " qua Winget…");
                                AddLog("⚙ Đang cài đặt " + app.Name + " (" + app.WingetId + ")…");
                                lock (_lock) { _prog.CurrentPct = 50; }
                                string wArgs = "install --id \"" + app.WingetId + "\" --exact --silent --accept-package-agreements --accept-source-agreements --disable-interactivity";
                                if (!string.IsNullOrEmpty(app.WingetSource)) wArgs += " --source " + app.WingetSource;
                                string wOut;
                                int ec = RunTrackedProcess("winget.exe", wArgs, out wOut);
                                if (_cancelFlag) { SetItemState(app.Id, "stopped"); continue; }
                                if (ec == 0 || ec == -1978335189 || ec == -1978335188)
                                {
                                    usedWingetDirectInstall = true;
                                    lock (_lock) { _prog.CurrentPct = 100; }
                                    AddLog("✔ Đã cài đặt thành công " + app.Name + "!");
                                    SetItemState(app.Id, "done");
                                }
                                else
                                {
                                    AddLog("✖ Cài " + app.Name + " gặp lỗi: " + ExtractLastLine(wOut, ec));
                                    SetItemState(app.Id, "error");
                                }
                                IncrementDone();
                                continue;
                            }
                        }
                    }
                    else
                    {
                        AddLog("💾 Dùng bộ cài đã lưu sẵn trong thư mục: " + Path.GetFileName(localFile));
                    }

                    if (downloadOnly)
                    {
                        SetItemState(app.Id, !string.IsNullOrEmpty(localFile) ? "downloaded" : "error");
                        IncrementDone();
                        continue;
                    }

                    // Step 2: Install from local downloaded file
                    if (!usedWingetDirectInstall && !string.IsNullOrEmpty(localFile) && File.Exists(localFile))
                    {
                        SetItemState(app.Id, "installing");
                        SetPhase("Đang tự động cài đặt " + app.Name + "…");
                        AddLog("⚙ Đang tự động cài đặt " + app.Name + "…");

                        bool okInst = InstallLocalFile(app, localFile);
                        if (_cancelFlag) { SetItemState(app.Id, "stopped"); continue; }
                        if (okInst)
                        {
                            AddLog("✔ Cài đặt hoàn tất: " + app.Name + "!");
                            SetItemState(app.Id, "done");
                        }
                        else
                        {
                            AddLog("✖ Cài đặt " + app.Name + " không thành công.");
                            SetItemState(app.Id, "error");
                        }
                    }
                    else if (!usedWingetDirectInstall)
                    {
                        SetItemState(app.Id, "error");
                    }
                }
                catch (Exception ex)
                {
                    if (!_cancelFlag)
                    {
                        AddLog("✖ Lỗi khi xử lý " + app.Name + ": " + ex.Message);
                        SetItemState(app.Id, "error");
                    }
                    else SetItemState(app.Id, "stopped");
                }

                IncrementDone();
            }

            lock (_lock)
            {
                _prog.Running = false;
                _prog.CurrentPct = _cancelFlag ? _prog.CurrentPct : 100;
                _prog.Phase = _cancelFlag ? "Đã dừng tiến trình." : (downloadOnly ? "Đã hoàn tất tải về thư mục lưu!" : "Đã hoàn tất tải & cài đặt tất cả ứng dụng đã chọn!");
            }
            AddLog(_cancelFlag ? "■ Tiến trình đã dừng." : "★ Toàn bộ hàng đợi đã hoàn tất!");
        }

        private bool DownloadFileWithProgress(string url, string destPath, out string err)
        {
            err = "";
            string tempPath = destPath + ".part";
            try
            {
                if (File.Exists(tempPath)) File.Delete(tempPath);
                var req = (HttpWebRequest)WebRequest.Create(url);
                req.UserAgent = "Mozilla/5.0 (Windows NT 10.0; Win64; x64) LapDoctor/1.0";
                req.AllowAutoRedirect = true;
                req.Timeout = 20000;
                req.ReadWriteTimeout = 30000;
                _activeWebReq = req;

                using (var resp = (HttpWebResponse)req.GetResponse())
                using (var netStream = resp.GetResponseStream())
                using (var fs = File.Create(tempPath))
                {
                    long total = resp.ContentLength;
                    byte[] buf = new byte[65536];
                    long readTotal = 0;
                    var sw = Stopwatch.StartNew();

                    int r;
                    while ((r = netStream.Read(buf, 0, buf.Length)) > 0)
                    {
                        if (_cancelFlag)
                        {
                            try { req.Abort(); } catch { }
                            return false;
                        }
                        fs.Write(buf, 0, r);
                        readTotal += r;

                        double sec = Math.Max(0.1, sw.Elapsed.TotalSeconds);
                        lock (_lock)
                        {
                            _prog.DownloadedMb = readTotal / 1048576.0;
                            _prog.TotalMb = total > 0 ? (total / 1048576.0) : 0;
                            _prog.SpeedMBs = (readTotal / 1048576.0) / sec;
                            _prog.CurrentPct = total > 0 ? Math.Min(99, (int)(readTotal * 100L / total)) : 50;
                        }
                    }
                }

                if (File.Exists(destPath)) File.Delete(destPath);
                File.Move(tempPath, destPath);
                lock (_lock) { _prog.CurrentPct = 100; }
                return true;
            }
            catch (Exception ex)
            {
                err = ex.Message;
                try { if (File.Exists(tempPath)) File.Delete(tempPath); } catch { }
                return false;
            }
            finally
            {
                _activeWebReq = null;
            }
        }

        private bool InstallLocalFile(AppCatalogItem app, string filePath)
        {
            string ext = Path.GetExtension(filePath).ToLowerInvariant();
            string outTxt;
            if (ext == ".msi")
            {
                string msiArgs = "/i \"" + filePath + "\" /qn /norestart";
                int ec = RunTrackedProcess("msiexec.exe", msiArgs, out outTxt);
                if (ec == 0 || ec == 3010 || ec == 1638) return true;
                AddLog("⚠ msiexec trả mã " + ec + " cho " + app.Name + " (" + ExtractLastLine(outTxt, ec) + ")");
                return false;
            }
            if (ext == ".zip")
            {
                string baseInstall = _hw.IsAdmin
                    ? Path.Combine(@"C:\Program Files\LapDoctorApps", app.Id)
                    : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "LapDoctorApps", app.Id);
                try
                {
                    Directory.CreateDirectory(baseInstall);
                    using (var za = ZipFile.OpenRead(filePath))
                    {
                        foreach (var entry in za.Entries)
                        {
                            if (string.IsNullOrEmpty(entry.Name)) continue;
                            string outPath = Path.Combine(baseInstall, entry.FullName);
                            string dir = Path.GetDirectoryName(outPath);
                            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
                            entry.ExtractToFile(outPath, true);
                        }
                    }

                    // Find target executable inside extracted folder
                    string exeFound = null;
                    if (!string.IsNullOrEmpty(app.ZipExeName))
                    {
                        var matches = Directory.GetFiles(baseInstall, app.ZipExeName, SearchOption.AllDirectories);
                        if (matches.Length > 0) exeFound = matches[0];
                    }
                    if (string.IsNullOrEmpty(exeFound))
                    {
                        var exes = Directory.GetFiles(baseInstall, "*.exe", SearchOption.AllDirectories);
                        if (exes.Length > 0) exeFound = exes[0];
                    }

                    if (!string.IsNullOrEmpty(exeFound))
                    {
                        if (app.Id == "armoury")
                        {
                            // Launch ASUS Armoury Crate official installer tool
                            Process.Start(new ProcessStartInfo(exeFound) { UseShellExecute = true });
                            AddLog("ℹ Đã giải nén & khởi chạy trình cài đặt ASUS Armoury Crate.");
                            return true;
                        }
                        // Create Desktop shortcut for portable utilities (EVKey, UniKey, G-Helper)
                        CreateDesktopShortcut(app.Name, exeFound);
                        AddLog("✔ Đã giải nén vào " + baseInstall + " & tạo lối tắt ngoài Desktop.");
                        return true;
                    }
                    return true;
                }
                catch (Exception ex)
                {
                    AddLog("✖ Lỗi giải nén " + app.Name + ": " + ex.Message);
                    return false;
                }
            }

            // Standard .exe installer: resolve exact silent switch from side-by-side Winget .yaml -> filename hint -> catalog -> smart fallback
            string silent = ResolveSilentSwitchForExe(app, filePath);
            AddLog("▶ Chạy bộ cài: " + Path.GetFileName(filePath) + " " + silent);
            int code = RunTrackedProcess(filePath, silent, out outTxt);
            if (code == 0 || code == 3010 || code == 1638) return true;

            // Automatic fallback: if Winget is available and local silent switch returned non-zero, try winget install --silent
            AddLog("⚠ Bộ cài trả mã " + code + " với tham số [" + silent + "]" + (_hasWinget && !string.IsNullOrEmpty(app.WingetId) ? " — thử tự động cài qua Winget…" : ""));
            if (_hasWinget && !string.IsNullOrEmpty(app.WingetId) && !_cancelFlag)
            {
                string wArgs = "install --id \"" + app.WingetId + "\" --exact --silent --accept-package-agreements --accept-source-agreements --disable-interactivity";
                string wOut;
                int wec = RunTrackedProcess("winget.exe", wArgs, out wOut);
                if (wec == 0 || wec == -1978335189 || wec == -1978335188) return true;
                AddLog("✖ Winget fallback trả lỗi: " + ExtractLastLine(wOut, wec));
            }
            return false;
        }

        private static string ResolveSilentSwitchForExe(AppCatalogItem app, string filePath)
        {
            // 1. Check side-by-side Winget manifest .yaml for official Silent switch!
            try
            {
                string yamlPath = Path.ChangeExtension(filePath, ".yaml");
                if (File.Exists(yamlPath))
                {
                    string[] lines = File.ReadAllLines(yamlPath, Encoding.UTF8);
                    string yamlType = "";
                    bool inSwitches = false;
                    foreach (var rawLine in lines)
                    {
                        string t = rawLine.Trim();
                        if (t.StartsWith("InstallerType:", StringComparison.OrdinalIgnoreCase))
                        {
                            string v = t.Substring(14).Trim().Trim('\'', '"').ToLowerInvariant();
                            if (!string.IsNullOrEmpty(v) && string.IsNullOrEmpty(yamlType)) yamlType = v;
                        }
                        if (t.StartsWith("InstallerSwitches:", StringComparison.OrdinalIgnoreCase))
                        {
                            inSwitches = true;
                            continue;
                        }
                        if (inSwitches)
                        {
                            if (t.StartsWith("Silent:", StringComparison.OrdinalIgnoreCase))
                            {
                                string sw = t.Substring(7).Trim().Trim('\'', '"');
                                if (!string.IsNullOrEmpty(sw)) return sw;
                            }
                            if (!rawLine.StartsWith(" ") && !rawLine.StartsWith("\t"))
                                inSwitches = false;
                        }
                    }
                    if (yamlType == "inno") return "/VERYSILENT /SUPPRESSMSGBOXES /NORESTART";
                    if (yamlType == "nullsoft") return "/S";
                    if (yamlType == "burn") return "/install /quiet /norestart";
                }
            }
            catch { }

            // 2. Check Winget download filename markers (_inno_, _nullsoft_, _burn_)
            string fnLower = Path.GetFileName(filePath).ToLowerInvariant();
            if (fnLower.Contains("_inno_")) return "/VERYSILENT /SUPPRESSMSGBOXES /NORESTART";
            if (fnLower.Contains("_nullsoft_")) return "/S";
            if (fnLower.Contains("_burn_")) return "/install /quiet /norestart";

            // 3. Explicit catalog switch
            if (!string.IsNullOrEmpty(app.SilentArgs)) return app.SilentArgs;
            return "/S";
        }

        private static void CreateDesktopShortcut(string name, string exePath)
        {
            try
            {
                string safeName = string.Concat(name.Split(Path.GetInvalidFileNameChars())).Trim();
                if (safeName.Contains("(")) safeName = safeName.Substring(0, safeName.IndexOf('(')).Trim();
                string lnkPath = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), safeName + ".lnk");
                string ps = string.Format(
                    "$ws = New-Object -ComObject WScript.Shell; $s = $ws.CreateShortcut('{0}'); $s.TargetPath = '{1}'; $s.WorkingDirectory = '{2}'; $s.Save()",
                    lnkPath.Replace("'", "''"), exePath.Replace("'", "''"), (Path.GetDirectoryName(exePath) ?? "").Replace("'", "''"));
                var psi = new ProcessStartInfo("powershell.exe", "-NoProfile -ExecutionPolicy Bypass -Command \"" + ps + "\"")
                {
                    UseShellExecute = false,
                    CreateNoWindow = true
                };
                using (var p = Process.Start(psi)) { if (p != null) p.WaitForExit(4000); }
            }
            catch { }
        }

        private int RunTrackedProcess(string exe, string args, out string capturedOutput)
        {
            var sb = new StringBuilder();
            var psi = new ProcessStartInfo
            {
                FileName = exe,
                Arguments = args,
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                StandardOutputEncoding = Encoding.UTF8,
                StandardErrorEncoding = Encoding.UTF8
            };
            using (var p = Process.Start(psi))
            {
                if (p == null) { capturedOutput = ""; return -1; }
                _activeProc = p;
                p.OutputDataReceived += (s, e) => { if (!string.IsNullOrWhiteSpace(e.Data)) lock (sb) { sb.AppendLine(e.Data); } };
                p.ErrorDataReceived += (s, e) => { if (!string.IsNullOrWhiteSpace(e.Data)) lock (sb) { sb.AppendLine(e.Data); } };
                try
                {
                    p.BeginOutputReadLine();
                    p.BeginErrorReadLine();
                    while (!p.WaitForExit(250))
                    {
                        if (_cancelFlag)
                        {
                            try { p.Kill(); } catch { }
                            capturedOutput = sb.ToString();
                            return -2;
                        }
                    }
                    p.WaitForExit(1000);
                    capturedOutput = sb.ToString();
                    return p.ExitCode;
                }
                finally
                {
                    _activeProc = null;
                }
            }
        }

        private static string ExtractLastLine(string text, int code)
        {
            if (!string.IsNullOrWhiteSpace(text))
            {
                var lines = text.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries);
                for (int i = lines.Length - 1; i >= 0; i--)
                {
                    string ln = lines[i].Trim();
                    if (ln.Length > 3 && !ln.StartsWith("-") && !ln.StartsWith("\\") && !ln.StartsWith("/") && !ln.StartsWith("|"))
                        return ln;
                }
            }
            return "mã thoát 0x" + (code & 0xFFFFFFFF).ToString("X8");
        }

        private void SetItemState(string id, string state)
        {
            lock (_lock) { _prog.ItemStates[id] = state; }
        }

        private void SetPhase(string text)
        {
            lock (_lock) { _prog.Phase = text; }
        }

        private void IncrementDone()
        {
            lock (_lock) { _prog.CompletedCount++; }
        }

        private void AddLog(string msg)
        {
            lock (_lock)
            {
                _prog.Logs.Add("[" + DateTime.Now.ToString("HH:mm:ss") + "] " + msg);
                if (_prog.Logs.Count > 120) _prog.Logs.RemoveAt(0);
            }
        }

        public void Dispose()
        {
            _cancelFlag = true;
            try { if (_activeWebReq != null) _activeWebReq.Abort(); } catch { }
            try { if (_activeProc != null && !_activeProc.HasExited) _activeProc.Kill(); } catch { }
        }
    }
}
