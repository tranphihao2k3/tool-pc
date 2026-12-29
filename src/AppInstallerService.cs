using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Management;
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
        public bool IsPortableExe;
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
            EnableModernTls();
            _settingsFile = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "lapdoctor_apps.ini");
            _saveDir = LoadSavedDirectory();
            _hasWinget = CheckWingetExists();
            _catalog = BuildCatalog();
        }

        public static void EnableModernTls()
        {
            try
            {
                // TLS 1.2 (3072) + TLS 1.3 (12288) on supported Windows 10/11 Schannel
                ServicePointManager.SecurityProtocol = (SecurityProtocolType)3072 | (SecurityProtocolType)12288 | SecurityProtocolType.Tls12;
            }
            catch
            {
                try { ServicePointManager.SecurityProtocol = (SecurityProtocolType)3072 | SecurityProtocolType.Tls12; } catch { }
            }
        }

        private string _cachedAvSummary = null;
        private bool _cachedHasThirdPartyAv = false;
        private DateTime _lastAvProbeUtc = DateTime.MinValue;

        private void ProbeSecurityAndProxy(out string avSummary, out bool hasThirdPartyAv, out string proxyInfo)
        {
            proxyInfo = "";
            try
            {
                using (var rk = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Internet Settings"))
                {
                    if (rk != null)
                    {
                        int pe = Convert.ToInt32(rk.GetValue("ProxyEnable", 0));
                        string ps = Convert.ToString(rk.GetValue("ProxyServer", "") ?? "").Trim();
                        if (pe == 1 && !string.IsNullOrEmpty(ps))
                            proxyInfo = ps;
                    }
                }
            }
            catch { }

            if (_cachedAvSummary != null && (DateTime.UtcNow - _lastAvProbeUtc).TotalSeconds < 120)
            {
                avSummary = _cachedAvSummary;
                hasThirdPartyAv = _cachedHasThirdPartyAv;
                return;
            }

            var avList = new List<string>();
            bool thirdParty = false;
            try
            {
                using (var searcher = new ManagementObjectSearcher(@"root\SecurityCenter2", "SELECT displayName FROM AntiVirusProduct"))
                {
                    foreach (ManagementObject mo in searcher.Get())
                    {
                        string dn = Convert.ToString(mo["displayName"] ?? "").Trim();
                        if (string.IsNullOrEmpty(dn)) continue;
                        if (!avList.Any(x => string.Equals(x, dn, StringComparison.OrdinalIgnoreCase)))
                            avList.Add(dn);
                        if (dn.IndexOf("Windows Defender", StringComparison.OrdinalIgnoreCase) < 0 &&
                            dn.IndexOf("Microsoft Defender", StringComparison.OrdinalIgnoreCase) < 0)
                        {
                            thirdParty = true;
                        }
                    }
                }
            }
            catch { }

            _cachedAvSummary = avList.Count > 0 ? string.Join(", ", avList) : "Windows Defender";
            _cachedHasThirdPartyAv = thirdParty;
            _lastAvProbeUtc = DateTime.UtcNow;
            avSummary = _cachedAvSummary;
            hasThirdPartyAv = _cachedHasThirdPartyAv;
        }

        private static bool IsDirectoryWritable(string dir)
        {
            try
            {
                Directory.CreateDirectory(dir);
                string probe = Path.Combine(dir, ".laptool_wtest_" + Guid.NewGuid().ToString("N").Substring(0, 8) + ".tmp");
                File.WriteAllBytes(probe, new byte[] { 1 });
                File.Delete(probe);
                return true;
            }
            catch
            {
                return false;
            }
        }

        private string ResolveWritableSaveDirectory(out bool usedTempFallback, out string originalDir)
        {
            originalDir = SaveDirectory;
            usedTempFallback = false;
            if (IsDirectoryWritable(originalDir))
                return originalDir;

            string tempFallback = Path.Combine(Path.GetTempPath(), "LapTool_Apps");
            try { Directory.CreateDirectory(tempFallback); } catch { }
            usedTempFallback = true;
            return tempFallback;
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
                    Id = "evkey", Name = "EVKey (Gõ tiếng Việt)", Category = "office", DefaultOfficePack = false,
                    Description = "Bộ gõ tiếng Việt ổn định nhất trên Windows 10/11, sửa lỗi gõ trên Chrome/Excel.",
                    DirectUrl = "https://github.com/lamquangminh/EVKey/releases/download/Release/EVKey.zip",
                    FileName = "EVKey.zip", IsZipPortable = true, ZipExeName = "EVKey64.exe",
                    DetectKeywords = new[] { "EVKey" }
                },
                new AppCatalogItem {
                    Id = "unikey", Name = "UniKey 4.6 RC2 (64-bit)", Category = "office", DefaultOfficePack = true,
                    Description = "Bộ gõ tiếng Việt truyền thống siêu nhẹ, chuẩn chính chủ unikey.org.",
                    DirectUrl = "https://www.unikey.org/assets/release/unikey46RC2-230919-win64.zip",
                    FileName = "UniKey46RC2-x64.zip", IsZipPortable = true, ZipExeName = "UniKeyNT.exe",
                    DetectKeywords = new[] { "UniKey" }
                },
                new AppCatalogItem {
                    Id = "7zip", Name = "7-Zip (Giải nén miễn phí)", Category = "office", DefaultOfficePack = false,
                    Description = "Giải nén file .zip, .rar, .7z, .iso tốc độ cao, hoàn toàn miễn phí không quảng cáo.",
                    FileName = "7zip-x64.msi", SilentArgs = "/qn /norestart",
                    WingetId = "7zip.7zip", DetectKeywords = new[] { "7-Zip" }
                },
                new AppCatalogItem {
                    Id = "winrar", Name = "WinRAR 64-bit", Category = "office", DefaultOfficePack = true,
                    Description = "Công cụ nén & giải nén .RAR quen thuộc cho văn phòng.",
                    FileName = "winrar-x64.exe", SilentArgs = "-s1",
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
                    DirectUrl = "https://free.nchc.org.tw/tdf/libreoffice/stable/26.8.3/win/x86_64/LibreOffice_26.8.3_Win_x86-64.msi",
                    FileName = "LibreOffice-x64.msi", SilentArgs = "/qn /norestart ALLUSERS=1 CREATEDESKTOPLINK=1 REBOOT=ReallySuppress",
                    WingetId = "TheDocumentFoundation.LibreOffice", DetectKeywords = new[] { "LibreOffice" }
                },
                new AppCatalogItem {
                    Id = "foxit", Name = "Foxit PDF Reader", Category = "office", DefaultOfficePack = true,
                    Description = "Đọc, ghi chú và ký file PDF nhẹ và nhanh hơn Adobe Reader.",
                    DirectUrl = "https://cdn99.foxitsoftware.com/ms-store/reader/win/2026.x/FoxitPDFReader202621_L10N_Setup_MSStore_x64.exe",
                    FileName = "FoxitPDFReader.exe", SilentArgs = "/quiet", WingetId = "Foxit.FoxitReader",
                    DetectKeywords = new[] { "Foxit PDF", "Foxit Reader" }
                },
                new AppCatalogItem {
                    Id = "vlc", Name = "VLC Media Player", Category = "office", DefaultOfficePack = true,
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
                    Id = "firefox", Name = "Mozilla Firefox", Category = "office", DefaultOfficePack = false,
                    Description = "Trình duyệt web nhanh, bảo mật cao và tiết kiệm RAM.",
                    DirectUrl = "https://download.mozilla.org/?product=firefox-msi-latest-ssl&os=win64&lang=vi",
                    FileName = "FirefoxSetup-x64.msi", SilentArgs = "/qn /norestart", WingetId = "Mozilla.Firefox",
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
                    FileName = "MSTeams.msix", WingetId = "Microsoft.Teams",
                    DetectKeywords = new[] { "Microsoft Teams" }, AppxPrefixes = new[] { "MSTeams" }
                },
                new AppCatalogItem {
                    Id = "sumatrapdf", Name = "SumatraPDF (Siêu nhẹ)", Category = "office", DefaultOfficePack = false,
                    Description = "Đọc PDF, EPUB, MOBI khởi động tức thì dưới 1 giây.",
                    FileName = "SumatraPDF.exe", SilentArgs = "-s", WingetId = "SumatraPDF.SumatraPDF",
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
                    FileName = "SpotifySetup.exe", SilentArgs = "/silent /skip-app-launch", WingetId = "Spotify.Spotify",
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
                    FileName = "LenovoLegionToolkitSetup.exe", SilentArgs = "/SP- /VERYSILENT /SUPPRESSMSGBOXES /NORESTART", WingetId = "BartoszCichecki.LenovoLegionToolkit",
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
                    FileName = "DellCommandUpdate.exe", SilentArgs = "/passthrough /S /V/quiet /V/norestart", WingetId = "Dell.CommandUpdate",
                    DetectKeywords = new[] { "Dell Command | Update", "Dell SupportAssist" }
                },
                new AppCatalogItem {
                    Id = "nvidiaapp", Name = "NVIDIA App (Driver & Game Ready)", Category = "oem", BrandMatch = "NVIDIA",
                    Description = "Cập nhật Driver NVIDIA GeForce chính chủ, tối ưu game và quay màn hình cho máy có card rời NVIDIA.",
                    WingetId = "XP8CLZL93F5Z4P", WingetSource = "msstore",
                    DetectKeywords = new[] { "NVIDIA App", "NVIDIA GeForce Experience" },
                    AppxPrefixes = new[] { "NVIDIACorp.NVIDIAApp" }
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
                    FileName = "rufus.exe", IsPortableExe = true, WingetId = "Rufus.Rufus", DetectKeywords = new[] { "Rufus" }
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

            string avSummary, proxyInfo;
            bool hasThirdPartyAv;
            ProbeSecurityAndProxy(out avSummary, out hasThirdPartyAv, out proxyInfo);

            return new Dictionary<string, object>
            {
                { "saveDir", saveDir },
                { "hasWinget", _hasWinget },
                { "avSummary", avSummary },
                { "hasThirdPartyAv", hasThirdPartyAv },
                { "proxyInfo", proxyInfo },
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
            if (app.IsPortableExe)
            {
                string d1 = Path.Combine(@"C:\Program Files\LapDoctorApps", app.Id);
                string d2 = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "LapDoctorApps", app.Id);
                if ((Directory.Exists(d1) && Directory.GetFiles(d1, "*.exe").Length > 0) ||
                    (Directory.Exists(d2) && Directory.GetFiles(d2, "*.exe").Length > 0))
                    return true;
            }
            if (app.Id == "directx" && File.Exists(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "d3dx9_43.dll")))
                return true;
            return false;
        }

        internal void UseSetupCache(string path){_saveDir=path;}
        internal string SetupInstaller(string id){return FindCachedInstaller(SaveDirectory,_catalog.First(x=>x.Id==id));}
        private static string FindCachedInstaller(string saveDir, AppCatalogItem app)
        {
            if (string.IsNullOrEmpty(saveDir) || !Directory.Exists(saveDir)) return "";
            if (!string.IsNullOrEmpty(app.FileName))
            {
                string p1 = Path.Combine(saveDir, app.FileName);
                if (File.Exists(p1) && new FileInfo(p1).Length > 100 * 1024) return p1;
            }

            string sub = Path.Combine(saveDir, app.Id);
            if (Directory.Exists(sub))
            {
                foreach (var f in Directory.GetFiles(sub))
                {
                    string ext = Path.GetExtension(f).ToLowerInvariant();
                    if ((ext == ".exe" || ext == ".msi" || ext == ".zip" || ext == ".msix" || ext == ".msixbundle" || ext == ".appx" || ext == ".appxbundle")
                        && new FileInfo(f).Length > 100 * 1024)
                        return f;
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
                // 1. Portable ZIP / Portable EXE apps (EVKey / UniKey / G-Helper / Rufus)
                if (app.IsZipPortable || app.IsPortableExe)
                {
                    string exeToKill = !string.IsNullOrEmpty(app.ZipExeName) ? app.ZipExeName : app.FileName;
                    if (!string.IsNullOrEmpty(exeToKill))
                    {
                        string procName = Path.GetFileNameWithoutExtension(exeToKill);
                        foreach (var p in Process.GetProcessesByName(procName))
                        {
                            try { p.Kill(); } catch { }
                        }
                    }
                    string pDir1 = Path.Combine(@"C:\Program Files\LapDoctorApps", app.Id);
                    string pDir2 = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "LapDoctorApps", app.Id);
                    if (Directory.Exists(pDir1)) { try { Directory.Delete(pDir1, true); } catch { } }
                    if (Directory.Exists(pDir2)) { try { Directory.Delete(pDir2, true); } catch { } }

                    string safeName = string.Concat(app.Name.Split(Path.GetInvalidFileNameChars())).Trim();
                    if (safeName.Contains("(")) safeName = safeName.Substring(0, safeName.IndexOf('(')).Trim();
                    string lnk1 = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), safeName + ".lnk");
                    string lnk2 = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), app.Name + ".lnk");
                    if (File.Exists(lnk1)) { try { File.Delete(lnk1); } catch { } }
                    if (File.Exists(lnk2)) { try { File.Delete(lnk2); } catch { } }
                    return !Directory.Exists(pDir1) && !Directory.Exists(pDir2);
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
            bool usedTempFallback;
            string origDir;
            string saveDir = ResolveWritableSaveDirectory(out usedTempFallback, out origDir);
            if (usedTempFallback)
            {
                AddLog("⚠ Thư mục [" + origDir + "] đang bị khóa ghi (USB chống ghi hoặc Controlled Folder Access) — tự động chuyển lưu tạm sang: " + saveDir);
            }
            else
            {
                AddLog("📂 Thư mục lưu bộ cài: " + saveDir);
            }

            string avSummary, proxyInfo;
            bool hasThirdPartyAv;
            ProbeSecurityAndProxy(out avSummary, out hasThirdPartyAv, out proxyInfo);
            if (hasThirdPartyAv)
                AddLog("🛡 Phát hiện trình bảo mật hãng thứ 3: " + avSummary + " (sẽ tự động dùng curl.exe hệ thống nếu kết nối bị chặn).");
            if (!string.IsNullOrEmpty(proxyInfo))
                AddLog("🌐 Máy đang bật System Proxy (" + proxyInfo + ") — sẽ tự động bỏ qua nếu Proxy chết.");

            // Uu tien cai dat cac thu vien nen (Visual C++ / .NET / DirectX) TRUOC cac phan mem van phong (vd LibreOffice can VC++ x64)
            if (!downloadOnly && queue.Count > 1)
            {
                queue = queue
                    .OrderBy(a => string.Equals(a.Category, "runtime", StringComparison.OrdinalIgnoreCase) ? 0 : 1)
                    .ToList();
            }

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
                    string cachedPath = FindCachedInstaller(origDir, app);
                    if (string.IsNullOrEmpty(cachedPath) && usedTempFallback)
                        cachedPath = FindCachedInstaller(saveDir, app);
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
                            string targetPath = Path.Combine(saveDir, app.FileName);
                            List<string> candidateUrls = GetCandidateDownloadUrls(app);
                            string dlErr = "";
                            for (int uIdx = 0; uIdx < candidateUrls.Count; uIdx++)
                            {
                                string tryUrl = candidateUrls[uIdx];
                                AddLog(uIdx == 0
                                    ? ("⬇ Đang tải " + app.Name + " từ máy chủ tốc độ cao…")
                                    : ("🔄 Đang chuyển sang mirror dự phòng #" + (uIdx + 1) + " cho " + app.Name + "…"));
                                if (DownloadFileWithProgress(tryUrl, targetPath, out dlErr))
                                {
                                    string tempAlt = Path.Combine(Path.GetTempPath(), "LapTool_Apps", app.FileName);
                                    localFile = File.Exists(targetPath) ? targetPath : (File.Exists(tempAlt) ? tempAlt : targetPath);
                                    AddLog("✔ Đã lưu " + app.FileName + " vào thư mục lưu.");
                                    break;
                                }
                                if (_cancelFlag) break;
                            }

                            if (_cancelFlag)
                            {
                                SetItemState(app.Id, "stopped");
                                continue;
                            }
                            if (string.IsNullOrEmpty(localFile))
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
                                string wArgs = "download --id \"" + app.WingetId + "\" --exact --skip-dependencies -d \"" + subDir + "\" --accept-package-agreements --accept-source-agreements --disable-interactivity";
                                string wOut;
                                int ec = RunTrackedProcess("winget.exe", wArgs, out wOut, 900000);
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
            EnableModernTls();
            err = "";

            // Ensure destination directory is writable; if locked by Controlled Folder Access / USB read-only, redirect destPath?
            string destDir = Path.GetDirectoryName(destPath) ?? SaveDirectory;
            if (!IsDirectoryWritable(destDir))
            {
                string fallbackDir = Path.Combine(Path.GetTempPath(), "LapTool_Apps");
                if (IsDirectoryWritable(fallbackDir))
                {
                    destPath = Path.Combine(fallbackDir, Path.GetFileName(destPath));
                }
            }

            string tempPath = destPath + ".part";
            string proxyInfo, avSummary;
            bool hasThirdPartyAv;
            ProbeSecurityAndProxy(out avSummary, out hasThirdPartyAv, out proxyInfo);

            // 1. Primary download via HttpWebRequest (default system proxy)
            Exception lastEx = null;
            bool renameBlocked = false;
            if (TryHttpDownloadAttempt(url, tempPath, destPath, true, out err, out lastEx, out renameBlocked))
                return true;
            if (_cancelFlag) return false;

            // If file finished downloading 100% and failed ONLY while renaming .part -> .exe, AV/PUA locked the binary!
            if (renameBlocked)
            {
                err = DiagnoseDownloadError(lastEx, err, true, avSummary, hasThirdPartyAv, proxyInfo);
                return false;
            }

            // 2. Dead System Proxy bypass: retry directly with Proxy = null!
            bool shouldRetryNoProxy = !string.IsNullOrEmpty(proxyInfo) || IsLikelyProxyOrConnectFailure(lastEx, err);
            if (shouldRetryNoProxy && !_cancelFlag)
            {
                if (!string.IsNullOrEmpty(proxyInfo))
                    AddLog("⚠ Kết nối qua Proxy (" + proxyInfo + ") bị lỗi — tự động thử kết nối trực tiếp bỏ qua Proxy…");
                if (TryHttpDownloadAttempt(url, tempPath, destPath, false, out err, out lastEx, out renameBlocked))
                    return true;
                if (_cancelFlag) return false;
                if (renameBlocked)
                {
                    err = DiagnoseDownloadError(lastEx, err, true, avSummary, hasThirdPartyAv, proxyInfo);
                    return false;
                }
            }

            // 3. Fallback via official Microsoft-signed System32\curl.exe (bypasses .NET 4.x TLS/cipher quirks & unsigned-process AV Web Shields)
            string curlOut = "";
            if (!_cancelFlag && TryCurlDownloadFallback(url, tempPath, destPath, !string.IsNullOrEmpty(proxyInfo), out curlOut, out renameBlocked))
            {
                return true;
            }
            if (_cancelFlag) return false;

            err = DiagnoseDownloadError(lastEx, !string.IsNullOrEmpty(curlOut) ? curlOut : err, renameBlocked, avSummary, hasThirdPartyAv, proxyInfo);
            return false;
        }

        private static bool IsLikelyProxyOrConnectFailure(Exception ex, string msg)
        {
            string s = ((ex != null ? ex.Message : "") + " " + (msg ?? "")).ToLowerInvariant();
            return s.Contains("proxy") || s.Contains("127.0.0.1") || s.Contains("actively refused") ||
                   s.Contains("unable to connect") || s.Contains("không thể kết nối") || s.Contains("timed out") ||
                   s.Contains("underlying connection was closed") || s.Contains("ssl") || s.Contains("tls");
        }

        private bool TryHttpDownloadAttempt(string url, string tempPath, string destPath, bool useSystemProxy, out string err, out Exception caughtEx, out bool failedAtRename)
        {
            err = "";
            caughtEx = null;
            failedAtRename = false;
            bool downloadStreamFinished = false;
            try
            {
                if (File.Exists(tempPath)) File.Delete(tempPath);
                var req = (HttpWebRequest)WebRequest.Create(url);
                req.UserAgent = "Mozilla/5.0 (Windows NT 10.0; Win64; x64) LapDoctor/1.0";
                req.AllowAutoRedirect = true;
                req.Timeout = 25000;
                req.ReadWriteTimeout = 45000;
                if (!useSystemProxy) req.Proxy = null;
                _activeWebReq = req;

                using (var resp = (HttpWebResponse)req.GetResponse())
                {
                    string ct = (resp.ContentType ?? "").ToLowerInvariant();
                    if (ct.Contains("text/html"))
                    {
                        err = "Máy chủ trả về trang HTML thay vì tệp cài đặt";
                        return false;
                    }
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
                        if (readTotal < 20 * 1024)
                        {
                            err = "Tệp tải về quá nhỏ (" + readTotal + " byte), có thể link đã đổi";
                            return false;
                        }
                    }
                }

                downloadStreamFinished = true;
                if (File.Exists(destPath)) File.Delete(destPath);
                File.Move(tempPath, destPath);
                lock (_lock) { _prog.CurrentPct = 100; }
                return true;
            }
            catch (Exception ex)
            {
                caughtEx = ex;
                failedAtRename = downloadStreamFinished;
                err = ex.Message;
                try { if (File.Exists(tempPath)) File.Delete(tempPath); } catch { }
                return false;
            }
            finally
            {
                _activeWebReq = null;
            }
        }

        private bool TryCurlDownloadFallback(string url, string tempPath, string destPath, bool bypassDeadProxy, out string curlErr, out bool failedAtRename)
        {
            curlErr = "";
            failedAtRename = false;
            try
            {
                string curlExe = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "curl.exe");
                if (!File.Exists(curlExe)) return false;

                AddLog("🔄 Đang chuyển sang trình tải hệ thống Windows (curl.exe)…");
                if (File.Exists(tempPath)) { try { File.Delete(tempPath); } catch { } }

                string noproxyArg = bypassDeadProxy ? " --noproxy \"*\"" : "";
                string args = "--location --fail --silent --show-error --connect-timeout 20 --max-time 900" + noproxyArg +
                              " -A \"Mozilla/5.0 (Windows NT 10.0; Win64; x64)\" -o \"" + tempPath + "\" \"" + url + "\"";

                var psi = new ProcessStartInfo
                {
                    FileName = curlExe,
                    Arguments = args,
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    RedirectStandardError = true,
                    RedirectStandardOutput = true
                };

                var sw = Stopwatch.StartNew();
                string stderr = "";
                using (var p = Process.Start(psi))
                {
                    if (p == null) return false;
                    _activeProc = p;
                    while (!p.WaitForExit(350))
                    {
                        if (_cancelFlag)
                        {
                            try { if (!p.HasExited) p.Kill(); } catch { }
                            return false;
                        }
                        try
                        {
                            if (File.Exists(tempPath))
                            {
                                long len = new FileInfo(tempPath).Length;
                                double mb = len / 1048576.0;
                                double sec = Math.Max(0.2, sw.Elapsed.TotalSeconds);
                                lock (_lock)
                                {
                                    _prog.DownloadedMb = mb;
                                    _prog.SpeedMBs = mb / sec;
                                    if (_prog.TotalMb > 0)
                                        _prog.CurrentPct = Math.Min(99, (int)(mb * 100.0 / _prog.TotalMb));
                                    else
                                        _prog.CurrentPct = Math.Min(92, 25 + (int)Math.Min(67, mb * 1.5));
                                }
                            }
                        }
                        catch { }
                    }
                    try { stderr = (p.StandardError.ReadToEnd() ?? "").Trim(); } catch { }
                    if (p.ExitCode != 0)
                    {
                        curlErr = !string.IsNullOrEmpty(stderr) ? stderr : ("curl mã lỗi " + p.ExitCode);
                        try { if (File.Exists(tempPath)) File.Delete(tempPath); } catch { }
                        return false;
                    }
                }

                if (!File.Exists(tempPath)) return false;
                long finalLen = new FileInfo(tempPath).Length;
                if (finalLen < 20 * 1024)
                {
                    curlErr = "Tệp tải qua curl quá nhỏ (" + finalLen + " byte)";
                    try { File.Delete(tempPath); } catch { }
                    return false;
                }

                // Make sure server didn't return an HTML error/captive page
                byte[] head = new byte[256];
                using (var fs = File.OpenRead(tempPath))
                {
                    int n = fs.Read(head, 0, head.Length);
                    string hTxt = Encoding.ASCII.GetString(head, 0, Math.Max(0, n)).TrimStart().ToLowerInvariant();
                    if (hTxt.StartsWith("<!doctype html") || hTxt.StartsWith("<html"))
                    {
                        curlErr = "Máy chủ hoặc tường lửa mạng trả về trang HTML thay vì bộ cài";
                        try { File.Delete(tempPath); } catch { }
                        return false;
                    }
                }

                try
                {
                    if (File.Exists(destPath)) File.Delete(destPath);
                    File.Move(tempPath, destPath);
                    lock (_lock) { _prog.CurrentPct = 100; }
                    AddLog("✔ Tải thành công qua curl.exe hệ thống!");
                    return true;
                }
                catch (Exception exMove)
                {
                    failedAtRename = true;
                    curlErr = exMove.Message;
                    try { if (File.Exists(tempPath)) File.Delete(tempPath); } catch { }
                    return false;
                }
            }
            catch (Exception ex)
            {
                curlErr = ex.Message;
                return false;
            }
            finally
            {
                _activeProc = null;
            }
        }

        private static string DiagnoseDownloadError(Exception ex, string rawMsg, bool failedAtRename, string avSummary, bool hasThirdPartyAv, string proxyInfo)
        {
            string combined = ((ex != null ? ex.Message : "") + " " + (rawMsg ?? "")).Trim();
            string lower = combined.ToLowerInvariant();
            int hr = ex != null ? ex.HResult : 0;

            // 0x800700E1 = ERROR_VIRUS_INFECTED (Defender / PUA / SmartScreen blocked the downloaded binary)
            if (hr == unchecked((int)0x800700E1) || lower.Contains("virus") || lower.Contains("potentially unwanted") || failedAtRename)
            {
                return "Trình diệt virus (" + avSummary + ") hoặc SmartScreen/PUA đã khóa tệp ngay khi tải xong — hãy bấm [Mở Windows Security] kiểm tra mục Protection History";
            }
            if (ex is UnauthorizedAccessException || lower.Contains("access to the path") || lower.Contains("denied"))
            {
                return "Bị chặn quyền ghi tệp (Controlled Folder Access hoặc " + avSummary + ") — hãy thử đổi thư mục lưu hoặc kiểm tra Windows Security";
            }
            if (lower.Contains("could not resolve host") || lower.Contains("name could not be resolved") || lower.Contains("curl: (6)"))
            {
                return "Không phân giải được tên miền (mất mạng Internet hoặc kẹt DNS)";
            }
            if (lower.Contains("ssl") || lower.Contains("tls") || lower.Contains("certificate") || lower.Contains("curl: (35)") || lower.Contains("curl: (60)"))
            {
                return "Lỗi chứng chỉ bảo mật SSL/TLS (kiểm tra ngày giờ hệ thống hoặc Web Shield của " + avSummary + ")";
            }
            if (hasThirdPartyAv && (lower.Contains("actively refused") || lower.Contains("connection was closed") || lower.Contains("curl: (7)") || lower.Contains("curl: (56)")))
            {
                return "Kết nối tải bị ngắt — máy đang cài [" + avSummary + "] có thể đang chặn kết nối mạng của ứng dụng";
            }
            if (!string.IsNullOrEmpty(proxyInfo) && (lower.Contains("proxy") || lower.Contains("127.0.0.1") || lower.Contains("actively refused")))
            {
                return "Kẹt System Proxy (" + proxyInfo + ") — hãy mở Cài đặt Proxy của Windows để tắt Proxy rác";
            }
            return string.IsNullOrEmpty(rawMsg) ? combined : rawMsg;
        }

        private class YamlManifestInfo
        {
            public string InstallerType = "";
            public string NestedInstallerType = "";
            public string RelativeFilePath = "";
            public string SilentSwitch = "";
        }

        private static YamlManifestInfo ParseYamlManifest(string filePath)
        {
            var info = new YamlManifestInfo();
            try
            {
                string yamlPath = Path.ChangeExtension(filePath, ".yaml");
                if (!File.Exists(yamlPath))
                {
                    string dir = Path.GetDirectoryName(filePath);
                    if (!string.IsNullOrEmpty(dir) && Directory.Exists(dir))
                    {
                        var yFiles = Directory.GetFiles(dir, "*.yaml");
                        if (yFiles.Length > 0) yamlPath = yFiles[0];
                    }
                }
                if (string.IsNullOrEmpty(yamlPath) || !File.Exists(yamlPath)) return info;

                string[] lines = File.ReadAllLines(yamlPath, Encoding.UTF8);
                bool inSwitches = false;
                int switchesIndent = 0;
                foreach (var rawLine in lines)
                {
                    string t = rawLine.Trim();
                    if (string.IsNullOrEmpty(t) || t.StartsWith("#")) continue;
                    int indent = rawLine.Length - rawLine.TrimStart(' ', '\t').Length;

                    if (inSwitches && indent <= switchesIndent)
                        inSwitches = false;

                    if (t.StartsWith("InstallerType:", StringComparison.OrdinalIgnoreCase))
                    {
                        string v = t.Substring(14).Trim().Trim('\'', '"').ToLowerInvariant();
                        if (!string.IsNullOrEmpty(v) && string.IsNullOrEmpty(info.InstallerType)) info.InstallerType = v;
                    }
                    else if (t.StartsWith("NestedInstallerType:", StringComparison.OrdinalIgnoreCase))
                    {
                        string v = t.Substring(20).Trim().Trim('\'', '"').ToLowerInvariant();
                        if (!string.IsNullOrEmpty(v) && string.IsNullOrEmpty(info.NestedInstallerType)) info.NestedInstallerType = v;
                    }
                    else if (t.StartsWith("RelativeFilePath:", StringComparison.OrdinalIgnoreCase))
                    {
                        string v = t.Substring(17).Trim().Trim('\'', '"');
                        if (!string.IsNullOrEmpty(v) && string.IsNullOrEmpty(info.RelativeFilePath)) info.RelativeFilePath = v;
                    }
                    else if (t.StartsWith("InstallerSwitches:", StringComparison.OrdinalIgnoreCase))
                    {
                        inSwitches = true;
                        switchesIndent = indent;
                    }
                    else if (inSwitches && t.StartsWith("Silent:", StringComparison.OrdinalIgnoreCase))
                    {
                        string sw = t.Substring(7).Trim().Trim('\'', '"');
                        if (!string.IsNullOrEmpty(sw) && string.IsNullOrEmpty(info.SilentSwitch))
                            info.SilentSwitch = sw;
                    }
                }
            }
            catch { }
            return info;
        }

        private List<string> GetCandidateDownloadUrls(AppCatalogItem app)
        {
            var urls = new List<string>();
            if (!string.IsNullOrEmpty(app.DirectUrl))
                urls.Add(app.DirectUrl);

            // Foxit PDF Reader: cdn01.foxitsoftware.com thuong bi timeout tai VN -> tu dong lay link CDN99 Hong Kong moi nhat tu MS Store API
            if (string.Equals(app.Id, "foxit", StringComparison.OrdinalIgnoreCase))
            {
                try
                {
                    var req = (HttpWebRequest)WebRequest.Create("https://storeedgefd.dsx.mp.microsoft.com/v9.0/packageManifests/XPFCG5NRKXQPKT");
                    req.UserAgent = "Mozilla/5.0 (Windows NT 10.0; Win64; x64) LapDoctor/1.0";
                    req.Timeout = 10000;
                    using (var resp = (HttpWebResponse)req.GetResponse())
                    using (var sr = new StreamReader(resp.GetResponseStream(), Encoding.UTF8))
                    {
                        string json = sr.ReadToEnd();
                        var matches = System.Text.RegularExpressions.Regex.Matches(json, @"https://cdn99\.foxitsoftware\.com/[^""'\\\s]+_x64\.exe", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
                        foreach (System.Text.RegularExpressions.Match m in matches)
                        {
                            if (!urls.Contains(m.Value, StringComparer.OrdinalIgnoreCase))
                                urls.Add(m.Value);
                        }
                    }
                }
                catch { }
            }
            // LibreOffice: neu ban stable cu chuyen sang archive hoac co ban moi, tu dong anh xa sang mirror Dai Loan NCHC toc do cao + archive TDF vinh vien
            else if (string.Equals(app.Id, "libreoffice", StringComparison.OrdinalIgnoreCase))
            {
                if (_hasWinget)
                {
                    try
                    {
                        string wOut;
                        int ec = RunTrackedProcess("winget.exe", "show --id \"TheDocumentFoundation.LibreOffice\" --exact --accept-source-agreements", out wOut, 15000);
                        if (ec == 0 && !string.IsNullOrEmpty(wOut))
                        {
                            var m = System.Text.RegularExpressions.Regex.Match(wOut, @"Installer Url:\s*(https://download\.documentfoundation\.org/[^\r\n\s]+\.msi)", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
                            if (m.Success)
                            {
                                string origUrl = m.Groups[1].Value.Trim();
                                string twMirror = origUrl.Replace("https://download.documentfoundation.org/", "https://free.nchc.org.tw/tdf/");
                                if (!urls.Contains(twMirror, StringComparer.OrdinalIgnoreCase)) urls.Add(twMirror);
                                if (!urls.Contains(origUrl, StringComparer.OrdinalIgnoreCase)) urls.Add(origUrl);
                            }
                        }
                    }
                    catch { }
                }
                string archiveFallback = "https://downloadarchive.documentfoundation.org/libreoffice/old/26.8.3.1/win/x86_64/LibreOffice_26.8.3.1_Win_x86-64.msi";
                if (!urls.Contains(archiveFallback, StringComparer.OrdinalIgnoreCase))
                    urls.Add(archiveFallback);
            }

            return urls;
        }

        private void WaitForMsiInstallerIdle(int maxWaitSeconds)
        {
            // Cho Windows Installer (_MSIExecute mutex) ranh truoc khi chay goi MSI moi de tranh ma loi 1618
            var sw = Stopwatch.StartNew();
            while (!_cancelFlag && sw.Elapsed.TotalSeconds < maxWaitSeconds)
            {
                Mutex m = null;
                try
                {
                    if (!Mutex.TryOpenExisting(@"Global\_MSIExecute", out m))
                        break; // Khong co giao dich MSI nao dang giu khoa
                }
                catch
                {
                    break;
                }
                finally
                {
                    if (m != null) { try { m.Dispose(); } catch { } }
                }
                Thread.Sleep(1500);
            }
        }

        private int RunInstallerWithMsiRetry(string exe, string args, out string outTxt, int timeoutMs)
        {
            outTxt = "";
            WaitForMsiInstallerIdle(45);
            int ec = -1;
            for (int attempt = 1; attempt <= 4 && !_cancelFlag; attempt++)
            {
                ec = RunTrackedProcess(exe, args, out outTxt, timeoutMs);
                if (ec != 1618) break; // 1618 = ERROR_INSTALL_ALREADY_RUNNING
                AddLog("⏳ Windows Installer đang bận hoàn tất gói trước (mã 1618) — tự động đợi và thử lại (" + attempt + "/3)…");
                Thread.Sleep(4000);
                WaitForMsiInstallerIdle(45);
            }
            return ec;
        }

        private void EnsureVcRedistX64ForLibreOffice()
        {
            try
            {
                string vcDll = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "vcruntime140_1.dll");
                if (File.Exists(vcDll) || _cancelFlag) return;

                var vcApp = _catalog.FirstOrDefault(a => string.Equals(a.Id, "vcredist64", StringComparison.OrdinalIgnoreCase));
                if (vcApp == null) return;

                AddLog("ℹ Máy mới chưa có Visual C++ 2015–2022 (x64) — tự động cài trước để LibreOffice không bị lỗi thiếu DLL…");
                string saveDir = SaveDirectory;
                string vcFile = FindCachedInstaller(saveDir, vcApp);
                if (string.IsNullOrEmpty(vcFile) && !string.IsNullOrEmpty(vcApp.DirectUrl))
                {
                    string target = Path.Combine(saveDir, vcApp.FileName);
                    string dlErr;
                    if (DownloadFileWithProgress(vcApp.DirectUrl, target, out dlErr))
                        vcFile = target;
                }
                if (!string.IsNullOrEmpty(vcFile) && File.Exists(vcFile))
                {
                    string vcOut;
                    RunInstallerWithMsiRetry(vcFile, "/install /quiet /norestart", out vcOut, 300000);
                }
            }
            catch { }
        }

        private static bool IsInstallerSuccessCode(int code)
        {
            return code == 0 || code == 3010 || code == 1638 || code == 1641;
        }

        private bool TryWingetInstallFallback(AppCatalogItem app)
        {
            if (!_hasWinget || string.IsNullOrEmpty(app.WingetId) || _cancelFlag) return false;
            string wArgs = "install --id \"" + app.WingetId + "\" --exact --silent --accept-package-agreements --accept-source-agreements --disable-interactivity";
            if (!string.IsNullOrEmpty(app.WingetSource)) wArgs += " --source " + app.WingetSource;
            string wOut;
            int wec = RunTrackedProcess("winget.exe", wArgs, out wOut, 900000);
            if (wec == 0 || wec == -1978335189 || wec == -1978335188) return true;
            AddLog("✖ Winget fallback trả lỗi: " + ExtractLastLine(wOut, wec));
            return false;
        }

        private bool InstallLocalFile(AppCatalogItem app, string filePath)
        {
            string ext = Path.GetExtension(filePath).ToLowerInvariant();
            string fnLower = Path.GetFileName(filePath).ToLowerInvariant();
            YamlManifestInfo yaml = ParseYamlManifest(filePath);
            string outTxt;

            long fileSizeBytes = 0;
            try { fileSizeBytes = new FileInfo(filePath).Length; } catch { }
            // Cac bo cai lon (>= 100 MB nhu LibreOffice 359MB, Foxit 298MB) can toi da 15 phut tren o HDD/SATA khi Defender quet
            int instTimeoutMs = fileSizeBytes >= 100L * 1024L * 1024L ? 900000 : 420000;

            if (string.Equals(app.Id, "libreoffice", StringComparison.OrdinalIgnoreCase))
                EnsureVcRedistX64ForLibreOffice();

            // 1. MSI package
            if (ext == ".msi")
            {
                string msiTail = (!string.IsNullOrEmpty(app.SilentArgs) && app.SilentArgs.IndexOf("/q", StringComparison.OrdinalIgnoreCase) >= 0)
                    ? app.SilentArgs
                    : "/qn /norestart";
                string msiArgs = "/i \"" + filePath + "\" " + msiTail;
                int ec = RunInstallerWithMsiRetry("msiexec.exe", msiArgs, out outTxt, instTimeoutMs);
                if (IsInstallerSuccessCode(ec)) return true;

                // Ma 1620 = file MSI trong cache bi loi/dut nua chung -> xoa cache va tai lai tu mirror
                if (ec == 1620)
                {
                    AddLog("⚠ Tệp MSI đã lưu bị hỏng (mã 1620) — đang xóa tệp lỗi và tải lại…");
                    try { File.Delete(filePath); } catch { }
                    if (!string.IsNullOrEmpty(app.DirectUrl))
                    {
                        string dlErr;
                        foreach (string retryUrl in GetCandidateDownloadUrls(app))
                        {
                            if (_cancelFlag) return false;
                            if (DownloadFileWithProgress(retryUrl, filePath, out dlErr))
                            {
                                ec = RunInstallerWithMsiRetry("msiexec.exe", msiArgs, out outTxt, instTimeoutMs);
                                if (IsInstallerSuccessCode(ec)) return true;
                                break;
                            }
                        }
                    }
                }

                // Kiem tra lai Registry phong truong hop MSI da cai thanh cong nhung tra ma canh bao phu
                if (CheckAppInstalled(app, ReadInstalledDisplayNames(), ReadInstalledAppxPackageFolders()))
                    return true;

                AddLog("⚠ msiexec trả mã " + ec + " cho " + app.Name + " (" + ExtractLastLine(outTxt, ec) + ")");
                return TryWingetInstallFallback(app);
            }

            // 2. MSIX / APPX package (e.g. Microsoft Teams)
            if (ext == ".msix" || ext == ".msixbundle" || ext == ".appx" || ext == ".appxbundle")
            {
                AddLog("▶ Cài gói MSIX/AppX: " + Path.GetFileName(filePath));
                string psCmd = "-NoProfile -ExecutionPolicy Bypass -Command \"Add-AppxPackage -Path '" + filePath.Replace("'", "''") + "'\"";
                int ec = RunTrackedProcess("powershell.exe", psCmd, out outTxt, 300000);
                if (ec == 0) return true;
                AddLog("⚠ Add-AppxPackage trả mã " + ec + " — thử cài qua Winget…");
                return TryWingetInstallFallback(app);
            }

            // 3. ZIP file: distinguish Portable ZIP (EVKey, UniKey, G-Helper, Armoury) vs Nested-Installer ZIP (HDSentinel Pro, MSI Afterburner)!
            if (ext == ".zip")
            {
                bool isNestedInstallerZip = !app.IsZipPortable
                    && (!string.IsNullOrEmpty(yaml.NestedInstallerType)
                        || yaml.InstallerType == "zip"
                        || fnLower.Contains("_inno_")
                        || fnLower.Contains("_nullsoft_")
                        || fnLower.Contains("_msi_"));

                if (isNestedInstallerZip)
                {
                    string tempExtract = Path.Combine(Path.GetTempPath(), "LapTool_Extract_" + app.Id + "_" + Guid.NewGuid().ToString("N").Substring(0, 6));
                    try
                    {
                        Directory.CreateDirectory(tempExtract);
                        using (var za = ZipFile.OpenRead(filePath))
                        {
                            foreach (var entry in za.Entries)
                            {
                                if (string.IsNullOrEmpty(entry.Name)) continue;
                                string outPath = Path.Combine(tempExtract, entry.FullName);
                                string dir = Path.GetDirectoryName(outPath);
                                if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
                                entry.ExtractToFile(outPath, true);
                            }
                        }

                        string nested = null;
                        if (!string.IsNullOrEmpty(yaml.RelativeFilePath))
                        {
                            string cand = Path.Combine(tempExtract, yaml.RelativeFilePath);
                            if (File.Exists(cand)) nested = cand;
                        }
                        if (string.IsNullOrEmpty(nested))
                        {
                            var msis = Directory.GetFiles(tempExtract, "*.msi", SearchOption.AllDirectories);
                            if (msis.Length > 0) nested = msis[0];
                        }
                        if (string.IsNullOrEmpty(nested))
                        {
                            var exes = Directory.GetFiles(tempExtract, "*.exe", SearchOption.AllDirectories);
                            nested = exes.FirstOrDefault(x => Path.GetFileName(x).IndexOf("setup", StringComparison.OrdinalIgnoreCase) >= 0)
                                  ?? exes.FirstOrDefault();
                        }

                        if (!string.IsNullOrEmpty(nested))
                        {
                            string nExt = Path.GetExtension(nested).ToLowerInvariant();
                            if (nExt == ".msi")
                            {
                                AddLog("▶ Chạy bộ cài MSI trong gói ZIP: " + Path.GetFileName(nested));
                                int ec = RunTrackedProcess("msiexec.exe", "/i \"" + nested + "\" /qn /norestart", out outTxt, 300000);
                                if (ec == 0 || ec == 3010 || ec == 1638) return true;
                            }
                            else
                            {
                                string sw = ResolveSilentSwitchForExe(app, nested, yaml);
                                AddLog("▶ Chạy bộ cài trong gói ZIP: " + Path.GetFileName(nested) + " " + sw);
                                int ec = RunTrackedProcess(nested, sw, out outTxt, 300000);
                                if (ec == 0 || ec == 3010 || ec == 1638) return true;
                                AddLog("⚠ Bộ cài lồng trong ZIP trả mã " + ec + " — thử cài qua Winget…");
                            }
                        }
                        return TryWingetInstallFallback(app);
                    }
                    catch (Exception ex)
                    {
                        AddLog("✖ Lỗi giải nén bộ cài " + app.Name + ": " + ex.Message);
                        return TryWingetInstallFallback(app);
                    }
                    finally
                    {
                        try { if (Directory.Exists(tempExtract)) Directory.Delete(tempExtract, true); } catch { }
                    }
                }

                // True Portable ZIP (EVKey, UniKey, G-Helper, Armoury Crate)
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
                            Process.Start(new ProcessStartInfo(exeFound) { UseShellExecute = true });
                            AddLog("ℹ Đã giải nén & khởi chạy trình cài đặt ASUS Armoury Crate.");
                            return true;
                        }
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

            // 4. Standalone Portable EXE (e.g. Rufus — NOT an installer, never run with /S!)
            if (app.IsPortableExe || yaml.InstallerType == "portable" || fnLower.Contains("_portable_"))
            {
                string baseInstall = _hw.IsAdmin
                    ? Path.Combine(@"C:\Program Files\LapDoctorApps", app.Id)
                    : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "LapDoctorApps", app.Id);
                try
                {
                    Directory.CreateDirectory(baseInstall);
                    string targetName = !string.IsNullOrEmpty(app.FileName) ? app.FileName : Path.GetFileName(filePath);
                    string dstExe = Path.Combine(baseInstall, targetName);
                    File.Copy(filePath, dstExe, true);
                    CreateDesktopShortcut(app.Name, dstExe);
                    AddLog("✔ Đã cài bản Portable vào " + dstExe + " & tạo lối tắt ngoài Desktop.");
                    return true;
                }
                catch (Exception ex)
                {
                    AddLog("✖ Lỗi cài bản Portable " + app.Name + ": " + ex.Message);
                    return false;
                }
            }

            // 5. Standard .exe installer: resolve exact silent switch from Winget .yaml -> filename marker -> catalog -> fallback
            string silent = ResolveSilentSwitchForExe(app, filePath, yaml);
            AddLog("▶ Chạy bộ cài: " + Path.GetFileName(filePath) + " " + silent);
            int code = RunInstallerWithMsiRetry(filePath, silent, out outTxt, instTimeoutMs);
            if (IsInstallerSuccessCode(code)) return true;

            // Neu la Foxit hoac bo cai cu trong USB dung Inno Setup (/VERYSILENT) thay vi /quiet, tu thu lai tham so Inno!
            if (!_cancelFlag && string.Equals(app.Id, "foxit", StringComparison.OrdinalIgnoreCase) && silent.IndexOf("VERYSILENT", StringComparison.OrdinalIgnoreCase) < 0)
            {
                if (CheckAppInstalled(app, ReadInstalledDisplayNames(), ReadInstalledAppxPackageFolders()))
                    return true;
                string innoSw = "/SP- /VERYSILENT /SUPPRESSMSGBOXES /NORESTART";
                AddLog("🔄 Thử lại Foxit với tham số bộ cài Inno Setup: " + innoSw);
                int code2 = RunInstallerWithMsiRetry(filePath, innoSw, out outTxt, instTimeoutMs);
                if (IsInstallerSuccessCode(code2)) return true;
            }

            if (CheckAppInstalled(app, ReadInstalledDisplayNames(), ReadInstalledAppxPackageFolders()))
                return true;

            AddLog("⚠ Bộ cài trả mã " + code + " với tham số [" + silent + "]" + (_hasWinget && !string.IsNullOrEmpty(app.WingetId) ? " — thử tự động cài qua Winget…" : ""));
            return TryWingetInstallFallback(app);
        }

        private static string ResolveSilentSwitchForExe(AppCatalogItem app, string filePath, YamlManifestInfo yaml)
        {
            if (yaml != null)
            {
                if (!string.IsNullOrEmpty(yaml.SilentSwitch)) return yaml.SilentSwitch;
                string effType = !string.IsNullOrEmpty(yaml.NestedInstallerType) ? yaml.NestedInstallerType : yaml.InstallerType;
                if (effType == "inno") return "/SP- /VERYSILENT /SUPPRESSMSGBOXES /NORESTART";
                if (effType == "nullsoft") return "/S";
                if (effType == "burn") return "/install /quiet /norestart";
            }

            string fnLower = Path.GetFileName(filePath).ToLowerInvariant();
            if (fnLower.Contains("_inno_")) return "/SP- /VERYSILENT /SUPPRESSMSGBOXES /NORESTART";
            if (fnLower.Contains("_nullsoft_")) return "/S";
            if (fnLower.Contains("_burn_")) return "/install /quiet /norestart";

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

        private int RunTrackedProcess(string exe, string args, out string capturedOutput, int timeoutMs = 420000)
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
                    var sw = Stopwatch.StartNew();
                    while (!p.WaitForExit(250))
                    {
                        if (_cancelFlag)
                        {
                            try { p.Kill(); } catch { }
                            capturedOutput = sb.ToString();
                            return -2;
                        }
                        if (timeoutMs > 0 && sw.ElapsedMilliseconds > timeoutMs)
                        {
                            try { p.Kill(); } catch { }
                            capturedOutput = sb.ToString() + "\nQuá thời gian chờ (" + (timeoutMs / 1000) + "s) — đã tự ngắt tiến trình bị treo.";
                            return -3;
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

        private readonly Dictionary<string, byte[]> _iconMemCache = new Dictionary<string, byte[]>(StringComparer.OrdinalIgnoreCase);

        public byte[] GetAppIconPng(string id)
        {
            if (string.IsNullOrWhiteSpace(id)) return null;
            id = id.Trim();
            lock (_iconMemCache)
            {
                byte[] cached;
                if (_iconMemCache.TryGetValue(id, out cached)) return cached;
            }

            string iconDir = Path.Combine(SaveDirectory, ".icons");
            string diskCache = Path.Combine(iconDir, id + ".png");
            try
            {
                if (File.Exists(diskCache))
                {
                    byte[] b = File.ReadAllBytes(diskCache);
                    if (b != null && b.Length > 32)
                    {
                        lock (_iconMemCache) { _iconMemCache[id] = b; }
                        return b;
                    }
                }
            }
            catch { }

            var app = _catalog.FirstOrDefault(x => string.Equals(x.Id, id, StringComparison.OrdinalIgnoreCase));
            if (app == null) return null;

            byte[] png = null;

            // 1. Trích xuất từ file .exe đã cài trên máy (Registry DisplayIcon / Portable)
            string exePath = FindInstalledIconSource(app);
            if (!string.IsNullOrEmpty(exePath))
                png = ExtractExeIconPng(exePath);

            // 2. Trích xuất từ bộ cài .exe đã lưu sẵn trong thư mục apps/
            if (png == null && !string.IsNullOrEmpty(app.FileName))
            {
                string cachedSetup = Path.Combine(SaveDirectory, app.FileName);
                if (File.Exists(cachedSetup) && cachedSetup.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
                    png = ExtractExeIconPng(cachedSetup);
            }

            // 3. Tải logo từ domain chính chủ (cache lại dùng offline lần sau)
            if (png == null)
            {
                string dom = ResolveAppDomain(app);
                if (!string.IsNullOrEmpty(dom))
                    png = DownloadDomainFavicon(dom);
            }

            if (png != null && png.Length > 32)
            {
                try
                {
                    Directory.CreateDirectory(iconDir);
                    File.WriteAllBytes(diskCache, png);
                }
                catch { }
                lock (_iconMemCache) { _iconMemCache[id] = png; }
                return png;
            }
            return null;
        }

        private static string FindInstalledIconSource(AppCatalogItem app)
        {
            if (app.IsZipPortable && !string.IsNullOrEmpty(app.ZipExeName))
            {
                string p1 = Path.Combine(@"C:\Program Files\LapDoctorApps", app.Id, app.ZipExeName);
                string p2 = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "LapDoctorApps", app.Id, app.ZipExeName);
                if (File.Exists(p1)) return p1;
                if (File.Exists(p2)) return p2;
            }
            if (app.DetectKeywords == null || app.DetectKeywords.Length == 0) return "";

            string[] regPaths = {
                @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall",
                @"SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall"
            };
            RegistryKey[] hives = { Registry.LocalMachine, Registry.CurrentUser };
            foreach (var hive in hives)
            {
                foreach (var rp in regPaths)
                {
                    try
                    {
                        using (var rk = hive.OpenSubKey(rp))
                        {
                            if (rk == null) continue;
                            foreach (var sub in rk.GetSubKeyNames())
                            {
                                using (var sk = rk.OpenSubKey(sub))
                                {
                                    if (sk == null) continue;
                                    string dn = Convert.ToString(sk.GetValue("DisplayName") ?? "").Trim();
                                    if (string.IsNullOrEmpty(dn)) continue;
                                    bool hit = false;
                                    foreach (var kw in app.DetectKeywords)
                                        if (dn.IndexOf(kw, StringComparison.OrdinalIgnoreCase) >= 0) { hit = true; break; }
                                    if (!hit) continue;

                                    string ico = Convert.ToString(sk.GetValue("DisplayIcon") ?? "").Trim().Trim('"');
                                    if (!string.IsNullOrEmpty(ico))
                                    {
                                        int comma = ico.LastIndexOf(',');
                                        if (comma > 2) ico = ico.Substring(0, comma).Trim().Trim('"');
                                        if (File.Exists(ico)) return ico;
                                    }
                                    string loc = Convert.ToString(sk.GetValue("InstallLocation") ?? "").Trim().Trim('"');
                                    if (!string.IsNullOrEmpty(loc) && Directory.Exists(loc) && !string.IsNullOrEmpty(app.FileName))
                                    {
                                        string cand = Path.Combine(loc, app.FileName);
                                        if (File.Exists(cand)) return cand;
                                    }
                                }
                            }
                        }
                    }
                    catch { }
                }
            }
            return "";
        }

        private static byte[] ExtractExeIconPng(string filePath)
        {
            try
            {
                using (var ico = Icon.ExtractAssociatedIcon(filePath))
                {
                    if (ico == null) return null;
                    using (var bmp = ico.ToBitmap())
                    using (var ms = new MemoryStream())
                    {
                        bmp.Save(ms, ImageFormat.Png);
                        return ms.ToArray();
                    }
                }
            }
            catch { return null; }
        }

        private static string ResolveAppDomain(AppCatalogItem app)
        {
            string id = (app.Id ?? "").ToLowerInvariant();
            if (id.Contains("chrome")) return "google.com";
            if (id.Contains("coccoc")) return "coccoc.com";
            if (id.Contains("zalo")) return "zalo.me";
            if (id.Contains("evkey")) return "evkeyvn.com";
            if (id.Contains("unikey")) return "unikey.org";
            if (id.Contains("winrar")) return "win-rar.com";
            if (id.Contains("7zip")) return "7-zip.org";
            if (id.Contains("vlc")) return "videolan.org";
            if (id.Contains("foxit")) return "foxit.com";
            if (id.Contains("sumatra")) return "sumatrapdfreader.org";
            if (id.Contains("ultraviewer")) return "ultraviewer.net";
            if (id.Contains("anydesk")) return "anydesk.com";
            if (id.Contains("teamviewer")) return "teamviewer.com";
            if (id.Contains("revo")) return "revouninstaller.com";
            if (id.Contains("crystal")) return "crystalmark.info";
            if (id.Contains("cpuz") || id.Contains("hwmonitor")) return "cpuid.com";
            if (id.Contains("gpu_z") || id.Contains("gpuz")) return "techpowerup.com";
            if (id.Contains("telegram")) return "telegram.org";
            if (id.Contains("zoom")) return "zoom.us";
            if (id.Contains("notepad")) return "notepad-plus-plus.org";
            if (id.Contains("vscode")) return "code.visualstudio.com";
            if (id.Contains("vcredist") || id.Contains("dotnet") || id.Contains("directx") || id.Contains("dxweb") || id.Contains("office") || id.Contains("edge") || id.Contains("teams") || id.Contains("onedrive")) return "microsoft.com";
            string brand = (app.BrandMatch ?? "").ToUpperInvariant();
            if (brand == "ASUS" || id.Contains("asus")) return "asus.com";
            if (brand == "DELL" || id.Contains("dell")) return "dell.com";
            if (brand == "HP" || id.Contains("hp")) return "hp.com";
            if (brand == "LENOVO" || id.Contains("lenovo")) return "lenovo.com";
            if (brand == "ACER" || id.Contains("acer")) return "acer.com";
            if (brand == "MSI" || id.Contains("msi")) return "msi.com";
            if (brand == "NVIDIA" || id.Contains("nvidia")) return "nvidia.com";

            string u = !string.IsNullOrEmpty(app.PortalUrl) ? app.PortalUrl : app.DirectUrl;
            if (!string.IsNullOrEmpty(u))
            {
                try
                {
                    string h = new Uri(u).Host.ToLowerInvariant();
                    if (!h.Contains("github") && !h.Contains("sourceforge") && !h.Contains("cloudfront"))
                        return h;
                }
                catch { }
            }
            return "";
        }

        private static byte[] DownloadDomainFavicon(string domain)
        {
            try
            {
                ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12;
                var req = (HttpWebRequest)WebRequest.Create("https://www.google.com/s2/favicons?domain=" + Uri.EscapeDataString(domain) + "&sz=64");
                req.Timeout = 3000;
                req.ReadWriteTimeout = 3000;
                req.UserAgent = "Mozilla/5.0";
                using (var resp = (HttpWebResponse)req.GetResponse())
                using (var st = resp.GetResponseStream())
                using (var ms = new MemoryStream())
                {
                    if (st == null) return null;
                    st.CopyTo(ms);
                    byte[] data = ms.ToArray();
                    return data.Length > 80 ? data : null;
                }
            }
            catch { return null; }
        }

        public void Dispose()
        {
            _cancelFlag = true;
            try { if (_activeWebReq != null) _activeWebReq.Abort(); } catch { }
            try { if (_activeProc != null && !_activeProc.HasExited) _activeProc.Kill(); } catch { }
        }
    }
}
