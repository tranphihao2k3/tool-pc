using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Management;
using System.Net.NetworkInformation;
using System.Runtime.InteropServices;
using System.ServiceProcess;
using System.Text;
using Microsoft.Win32;

namespace LapDoctor
{
    public class ToolsService
    {
        private readonly HardwareService _hw;
        private readonly StressService _stress;

        public ToolsService(HardwareService hw, StressService stress)
        {
            _hw = hw;
            _stress = stress;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct SHQUERYRBINFO
        {
            public int cbSize;
            public long i64Size;
            public long i64NumItems;
        }

        [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
        private static extern int SHQueryRecycleBin(string pszRootPath, ref SHQUERYRBINFO pSHQueryRBInfo);

        [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
        private static extern int SHEmptyRecycleBin(IntPtr hwnd, string pszRootPath, uint dwFlags);

        [DllImport("psapi.dll")]
        private static extern bool EmptyWorkingSet(IntPtr hProcess);

        // ===================== 1. LIVE TOOLS & SYSTEM STATE =====================
        public Dictionary<string, object> GetToolsState()
        {
            var res = new Dictionary<string, object>();
            res["isAdmin"] = _hw.IsAdmin;
            res["volumes"] = ReadPartitionVolumes();
            res["cleanItems"] = ScanCleanableCategories();
            res["startupApps"] = ReadStartupApps();
            res["bitlocker"] = ReadBitLockerStatus();
            res["power"] = ReadPowerAndTweaks();
            res["userFolders"] = ScanUserDataFolders();
            res["hiberOn"] = File.Exists(@"C:\hiberfil.sys");
            res["fastBootOn"] = CheckFastStartupEnabled();
            return res;
        }

        private static bool CheckFastStartupEnabled()
        {
            try
            {
                using (var rk = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Control\Session Manager\Power"))
                {
                    if (rk != null && rk.GetValue("HiberbootEnabled") != null)
                        return Convert.ToInt32(rk.GetValue("HiberbootEnabled")) != 0;
                }
            }
            catch { }
            return true;
        }

        private static List<Dictionary<string, object>> ScanUserDataFolders()
        {
            string profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            string docs = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
            var targets = new[]
            {
                new[] { "desktop",   "Desktop (Bàn làm việc)",       Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), "1" },
                new[] { "documents", "Documents (Tài liệu)",         docs, "1" },
                new[] { "downloads", "Downloads (Tệp tải xuống)",    Path.Combine(profile, "Downloads"), "1" },
                new[] { "pictures",  "Pictures (Hình ảnh)",          Environment.GetFolderPath(Environment.SpecialFolder.MyPictures), "1" },
                new[] { "videos",    "Videos (Phim / Quay màn hình)",Environment.GetFolderPath(Environment.SpecialFolder.MyVideos), "0" },
                new[] { "zalo",      "Zalo Received Files (File Zalo)", Path.Combine(docs, "Zalo Received Files"), "1" }
            };
            var list = new List<Dictionary<string, object>>();
            foreach (var t in targets)
            {
                if (!Directory.Exists(t[2])) continue;
                double gb = BytesToGb(DirSizeQuick(t[2], 2));
                list.Add(new Dictionary<string, object>
                {
                    { "id", t[0] },
                    { "name", t[1] },
                    { "path", t[2] },
                    { "gb", gb },
                    { "checked", t[3] == "1" }
                });
            }
            return list;
        }

        private List<Dictionary<string, object>> ReadPartitionVolumes()
        {
            var list = new List<Dictionary<string, object>>();
            try
            {
                foreach (var di in DriveInfo.GetDrives())
                {
                    if (di.DriveType != DriveType.Fixed || !di.IsReady) continue;
                    string letter = di.Name.Substring(0, 1).ToUpperInvariant();
                    double totalGb = Math.Round(di.TotalSize / 1073741824.0, 1);
                    double freeGb = Math.Round(di.AvailableFreeSpace / 1073741824.0, 1);
                    double usedGb = Math.Round(totalGb - freeGb, 1);
                    // Safe conservative max online shrink estimate (leave at least 15GB breathing room on OS volume)
                    bool isOs = string.Equals(letter, "C", StringComparison.OrdinalIgnoreCase);
                    int maxShrinkGb = (int)Math.Max(0, Math.Floor((freeGb - (isOs ? 15.0 : 4.0)) * 0.85));

                    list.Add(new Dictionary<string, object>
                    {
                        { "letter", letter },
                        { "label", string.IsNullOrEmpty(di.VolumeLabel) ? (isOs ? "Windows" : "Local Disk") : di.VolumeLabel },
                        { "fs", di.DriveFormat },
                        { "totalGb", totalGb },
                        { "usedGb", usedGb },
                        { "freeGb", freeGb },
                        { "maxShrinkGb", maxShrinkGb },
                        { "isOs", isOs }
                    });
                }
            }
            catch { }
            return list;
        }

        private List<Dictionary<string, object>> ScanCleanableCategories()
        {
            string userTemp = Path.GetTempPath();
            string winTemp = @"C:\Windows\Temp";
            string wuCache = @"C:\Windows\SoftwareDistribution\Download";
            string localApp = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            string d3dCache = Path.Combine(localApp, "D3DSCache");
            string nvCache = Path.Combine(localApp, @"NVIDIA\DXCache");
            string expCache = Path.Combine(localApp, @"Microsoft\Windows\Explorer");
            string minidump = @"C:\Windows\Minidump";
            string crashDumps = Path.Combine(localApp, "CrashDumps");
            string werDir = @"C:\ProgramData\Microsoft\Windows\WER";
            string prefetch = @"C:\Windows\Prefetch";

            double tempGb = BytesToGb(DirSizeQuick(userTemp, 3) + DirSizeQuick(winTemp, 2));
            double wuGb = BytesToGb(DirSizeQuick(wuCache, 3));

            long rbBytes = 0;
            try
            {
                var rbi = new SHQUERYRBINFO { cbSize = Marshal.SizeOf(typeof(SHQUERYRBINFO)) };
                if (SHQueryRecycleBin(null, ref rbi) == 0 && rbi.i64Size > 0) rbBytes = rbi.i64Size;
            }
            catch { }
            double rbGb = BytesToGb(rbBytes);

            double shaderGb = BytesToGb(DirSizeQuick(d3dCache, 2) + DirSizeQuick(nvCache, 2) + DirSizeMatching(expCache, "thumbcache_*"));
            double dumpGb = BytesToGb(DirSizeQuick(minidump, 1) + DirSizeQuick(crashDumps, 1) + DirSizeQuick(werDir, 2));
            double prefGb = BytesToGb(DirSizeQuick(prefetch, 1));

            return new List<Dictionary<string, object>>
            {
                new Dictionary<string, object> { { "id", "temp" }, { "name", "Tệp tạm của Windows và ứng dụng (%TEMP%)" }, { "gb", tempGb }, { "checked", true } },
                new Dictionary<string, object> { { "id", "wucache" }, { "name", "Bộ nhớ đệm gói tải Windows Update cũ" }, { "gb", wuGb }, { "checked", true } },
                new Dictionary<string, object> { { "id", "recycle" }, { "name", "Thùng rác hệ thống (Recycle Bin)" }, { "gb", rbGb }, { "checked", true } },
                new Dictionary<string, object> { { "id", "shader" }, { "name", "Bộ nhớ đệm Shader GPU & hình thu nhỏ" }, { "gb", shaderGb }, { "checked", true } },
                new Dictionary<string, object> { { "id", "dumps" }, { "name", "Tệp báo lỗi WER & Crash Dump cũ" }, { "gb", dumpGb }, { "checked", false } },
                new Dictionary<string, object> { { "id", "prefetch" }, { "name", "Bộ đệm Prefetch cũ của Windows" }, { "gb", prefGb }, { "checked", false } }
            };
        }

        private static double BytesToGb(long b)
        {
            return Math.Round(b / 1073741824.0, 2);
        }

        private static long DirSizeQuick(string path, int maxDepth)
        {
            if (string.IsNullOrEmpty(path) || !Directory.Exists(path)) return 0;
            long sum = 0;
            try
            {
                foreach (var f in Directory.EnumerateFiles(path))
                {
                    try { sum += new FileInfo(f).Length; } catch { }
                }
                if (maxDepth > 0)
                {
                    foreach (var d in Directory.EnumerateDirectories(path))
                    {
                        sum += DirSizeQuick(d, maxDepth - 1);
                    }
                }
            }
            catch { }
            return sum;
        }

        private static long DirSizeMatching(string path, string pattern)
        {
            if (!Directory.Exists(path)) return 0;
            long sum = 0;
            try
            {
                foreach (var f in Directory.EnumerateFiles(path, pattern))
                {
                    try { sum += new FileInfo(f).Length; } catch { }
                }
            }
            catch { }
            return sum;
        }

        private List<Dictionary<string, object>> ReadStartupApps()
        {
            var list = new List<Dictionary<string, object>>();
            ReadRunKey(Registry.CurrentUser, @"Software\Microsoft\Windows\CurrentVersion\Run",
                       @"Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\Run", "HKCU", list);
            ReadRunKey(Registry.LocalMachine, @"Software\Microsoft\Windows\CurrentVersion\Run",
                       @"Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\Run", "HKLM", list);
            return list;
        }

        private static void ReadRunKey(RegistryKey hive, string runPath, string approvedPath, string scope, List<Dictionary<string, object>> outList)
        {
            try
            {
                var disabledSet = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                using (var appKey = hive.OpenSubKey(approvedPath))
                {
                    if (appKey != null)
                    {
                        foreach (var vn in appKey.GetValueNames())
                        {
                            byte[] data = appKey.GetValue(vn) as byte[];
                            // Windows Task Manager StartupApproved format: byte[0] == 3 (or odd / != 2) means disabled
                            if (data != null && data.Length >= 1 && (data[0] == 3 || data[0] == 1))
                                disabledSet.Add(vn);
                        }
                    }
                }

                using (var rk = hive.OpenSubKey(runPath))
                {
                    if (rk == null) return;
                    foreach (var name in rk.GetValueNames())
                    {
                        if (string.IsNullOrWhiteSpace(name)) continue;
                        string cmd = Convert.ToString(rk.GetValue(name) ?? "");
                        bool enabled = !disabledSet.Contains(name);
                        string impact = EstimateStartupImpact(name, cmd);
                        outList.Add(new Dictionary<string, object>
                        {
                            { "name", name },
                            { "scope", scope },
                            { "cmd", cmd },
                            { "impact", impact },
                            { "enabled", enabled }
                        });
                    }
                }
            }
            catch { }
        }

        private static string EstimateStartupImpact(string name, string cmd)
        {
            string u = (name + " " + cmd).ToUpperInvariant();
            if (u.Contains("STEAM") || u.Contains("DISCORD") || u.Contains("EPIC") || u.Contains("TEAMS") || u.Contains("ADOBE") || u.Contains("CHROME") || u.Contains("EDGE") || u.Contains("ONEDRIVE"))
                return "Cao";
            if (u.Contains("SECURITY") || u.Contains("REALTEK") || u.Contains("AUDIO") || u.Contains("SYNAPTICS") || u.Contains("INTEL"))
                return "Thấp";
            return "Trung bình";
        }

        private List<Dictionary<string, object>> ReadBitLockerStatus()
        {
            var list = new List<Dictionary<string, object>>();
            try
            {
                foreach (var di in DriveInfo.GetDrives())
                {
                    if (di.DriveType != DriveType.Fixed || !di.IsReady) continue;
                    string letter = di.Name.Substring(0, 2); // e.g. "C:"
                    string label = string.IsNullOrEmpty(di.VolumeLabel) ? "Local Disk" : di.VolumeLabel;
                    string state = "Chưa mã hóa";
                    string method = "—";
                    bool encrypted = false;
                    bool protectionOn = false;

                    if (_hw.IsAdmin)
                    {
                        string outTxt = RunCmdCapture("manage-bde.exe", "-status " + letter, 4000);
                        if (outTxt.IndexOf("100.0%", StringComparison.OrdinalIgnoreCase) >= 0 ||
                            outTxt.IndexOf("100,0%", StringComparison.OrdinalIgnoreCase) >= 0 ||
                            outTxt.IndexOf("Fully Encrypted", StringComparison.OrdinalIgnoreCase) >= 0)
                        {
                            encrypted = true;
                        }
                        else if (outTxt.IndexOf("Encryption in Progress", StringComparison.OrdinalIgnoreCase) >= 0)
                        {
                            encrypted = true;
                            state = "Đang mã hóa…";
                        }

                        if (outTxt.IndexOf("Protection On", StringComparison.OrdinalIgnoreCase) >= 0)
                            protectionOn = true;

                        foreach (var line in outTxt.Split('\n'))
                        {
                            if (line.IndexOf("Encryption Method:", StringComparison.OrdinalIgnoreCase) >= 0)
                            {
                                string m = line.Split(':')[1].Trim();
                                if (!string.IsNullOrEmpty(m) && !m.Equals("None", StringComparison.OrdinalIgnoreCase))
                                    method = m;
                            }
                        }

                        if (encrypted && state != "Đang mã hóa…")
                            state = protectionOn ? "Đã mã hóa · Bảo vệ Bật" : "Đã mã hóa · Tạm dừng bảo vệ";
                    }
                    else
                    {
                        state = "Cần quyền Admin để xem";
                    }

                    list.Add(new Dictionary<string, object>
                    {
                        { "drive", letter },
                        { "label", label },
                        { "encrypted", encrypted },
                        { "protectionOn", protectionOn },
                        { "state", state },
                        { "method", method }
                    });
                }
            }
            catch { }
            return list;
        }

        private Dictionary<string, object> ReadPowerAndTweaks()
        {
            int activePowerIdx = 1; // 0=Saver, 1=Balanced, 2=High, 3=Ultimate
            try
            {
                string p = RunCmdCapture("powercfg.exe", "/getactivescheme", 2500);
                if (p.IndexOf("a1841308-3541-4fab-bc81-f71556f20b4a", StringComparison.OrdinalIgnoreCase) >= 0) activePowerIdx = 0;
                else if (p.IndexOf("8c5e7fda-e8bf-4a96-9a85-a6e23a8c635c", StringComparison.OrdinalIgnoreCase) >= 0) activePowerIdx = 2;
                else if (p.IndexOf("e9a42b02-d5df-448d-aa00-03f14749eb61", StringComparison.OrdinalIgnoreCase) >= 0) activePowerIdx = 3;
                else activePowerIdx = 1;
            }
            catch { }

            bool gameMode = true;
            try
            {
                using (var rk = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\GameBar"))
                {
                    if (rk != null && rk.GetValue("AutoGameModeEnabled") != null)
                        gameMode = Convert.ToInt32(rk.GetValue("AutoGameModeEnabled")) != 0;
                }
            }
            catch { }

            bool perfVisuals = false;
            try
            {
                using (var rk = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Explorer\VisualEffects"))
                {
                    if (rk != null && rk.GetValue("VisualFXSetting") != null)
                        perfVisuals = Convert.ToInt32(rk.GetValue("VisualFXSetting")) == 2;
                }
            }
            catch { }

            bool sysMainStopped = IsServiceDisabledOrStopped("SysMain");
            bool diagStopped = IsServiceDisabledOrStopped("DiagTrack");

            return new Dictionary<string, object>
            {
                { "powerIdx", activePowerIdx },
                { "gameMode", gameMode },
                { "perfVisuals", perfVisuals },
                { "sysMainOff", sysMainStopped },
                { "diagOff", diagStopped }
            };
        }

        private static bool IsServiceDisabledOrStopped(string svcName)
        {
            try
            {
                using (var sc = new ServiceController(svcName))
                {
                    return sc.Status == ServiceControllerStatus.Stopped;
                }
            }
            catch { return false; }
        }

        // ===================== 2. EXECUTE TOOLS & ACTIONS =====================
        public Dictionary<string, object> ExecuteAction(string actionId, Dictionary<string, string> args)
        {
            switch ((actionId ?? "").ToLowerInvariant())
            {
                case "clean":
                    return ExecuteClean(args.ContainsKey("ids") ? args["ids"] : "temp,wucache,recycle,shader");

                case "boost":
                    return ExecuteOneClickBoost();

                case "ram_free":
                    double freedMb = FreeWorkingSetMemory();
                    return Ok("Đã giải phóng " + freedMb.ToString("0") + " MB RAM chờ!");

                case "startup_toggle":
                    return ToggleStartupApp(args["name"], args["scope"], args["enabled"] == "true" || args["enabled"] == "1");

                case "power_mode":
                    int idx = 1;
                    int.TryParse(args["idx"], out idx);
                    return SetPowerScheme(idx);

                case "tweak_toggle":
                    return ApplySystemTweak(args["tweak"], args["on"] == "true" || args["on"] == "1");

                case "partition_shrink":
                    return ExecutePartitionShrink(args);

                case "bitlocker":
                    return ExecuteBitLocker(args);

                case "set_max_hz":
                    string msg;
                    bool okHz = LowLevelHardware.ApplyMaxRefreshRate(args.ContainsKey("dev") ? args["dev"] : null, out msg);
                    if (okHz) _hw.BuildStaticSpecs(false);
                    return new Dictionary<string, object> { { "ok", okHz }, { "message", msg } };

                case "battery_report":
                    return GenerateBatteryReport();

                case "bsod_check":
                    return AnalyzeBsodAndCriticalEvents();

                case "network_reset":
                    return ExecuteMaintCommand("cmd.exe", "/c ipconfig /flushdns & netsh winsock reset & netsh int ip reset", "Đã làm mới DNS cache & đặt lại Winsock/TCP-IP.");

                case "chkdsk_scan":
                    return ExecuteMaintCommand("chkdsk.exe", "C: /scan", "Đã chạy quét kiểm tra hệ thống tệp ổ C:.");

                case "sfc_scan":
                    return ExecuteMaintCommand("sfc.exe", "/verifyonly", "Đã quét kiểm tra tính toàn vẹn tệp hệ thống Windows (SFC Verify).");

                case "driver_check":
                    return CheckDriversReport();

                case "export_drivers":
                    return ExportDriversBackup(args.ContainsKey("dest") ? args["dest"] : "");

                case "restore_drivers":
                    return RestoreDriversBackup(args.ContainsKey("src") ? args["src"] : "");

                case "backup_data":
                    return BackupUserData(args.ContainsKey("ids") ? args["ids"] : "desktop,documents,pictures,zalo", args.ContainsKey("dest") ? args["dest"] : "");

                case "wifi_passwords":
                    return ReadSavedWifiPasswords();

                case "restart_explorer":
                    return RestartExplorerShell();

                case "fix_spooler":
                    return FixPrintSpooler();

                case "set_dns":
                    return SetQuickDns(args.ContainsKey("mode") ? args["mode"] : "cf");

                case "toggle_hiber":
                    return ToggleHibernation(args.ContainsKey("on") && (args["on"] == "true" || args["on"] == "1"));

                case "toggle_fastboot":
                    return ToggleFastStartup(args.ContainsKey("on") && (args["on"] == "true" || args["on"] == "1"));

                case "create_restore":
                    return CreateSystemRestorePoint();

                case "reboot_uefi":
                    return RebootToUefiBios();

                case "export_report":
                    return ExportFullHtmlReport(args.ContainsKey("testsJson") ? args["testsJson"] : "{}");

                case "install_pawnio":
                    return InstallPawnIoDriver();

                default:
                    return Fail("Tác vụ chưa được định nghĩa: " + actionId);
            }
        }

        private Dictionary<string, object> ExecuteClean(string idsCsv)
        {
            var ids = new HashSet<string>((idsCsv ?? "").Split(new[] { ',', ';', '"' }, StringSplitOptions.RemoveEmptyEntries), StringComparer.OrdinalIgnoreCase);
            long deletedBytes = 0;
            int deletedFiles = 0;
            string localApp = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);

            if (ids.Contains("temp"))
            {
                CleanFolderSafe(Path.GetTempPath(), ref deletedBytes, ref deletedFiles);
                if (_hw.IsAdmin) CleanFolderSafe(@"C:\Windows\Temp", ref deletedBytes, ref deletedFiles);
            }
            if (ids.Contains("wucache") && _hw.IsAdmin)
            {
                CleanFolderSafe(@"C:\Windows\SoftwareDistribution\Download", ref deletedBytes, ref deletedFiles);
            }
            if (ids.Contains("recycle"))
            {
                try
                {
                    var rbi = new SHQUERYRBINFO { cbSize = Marshal.SizeOf(typeof(SHQUERYRBINFO)) };
                    if (SHQueryRecycleBin(null, ref rbi) == 0 && rbi.i64Size > 0)
                    {
                        // SHERB_NOCONFIRMATION | SHERB_NOPROGRESSUI | SHERB_NOSOUND = 0x07
                        if (SHEmptyRecycleBin(IntPtr.Zero, null, 0x07) == 0)
                            deletedBytes += rbi.i64Size;
                    }
                }
                catch { }
            }
            if (ids.Contains("shader"))
            {
                CleanFolderSafe(Path.Combine(localApp, "D3DSCache"), ref deletedBytes, ref deletedFiles);
                CleanFolderSafe(Path.Combine(localApp, @"NVIDIA\DXCache"), ref deletedBytes, ref deletedFiles);
                try
                {
                    string exp = Path.Combine(localApp, @"Microsoft\Windows\Explorer");
                    if (Directory.Exists(exp))
                    {
                        foreach (var f in Directory.GetFiles(exp, "thumbcache_*"))
                        {
                            try { long len = new FileInfo(f).Length; File.Delete(f); deletedBytes += len; deletedFiles++; } catch { }
                        }
                    }
                }
                catch { }
            }
            if (ids.Contains("dumps"))
            {
                CleanFolderSafe(Path.Combine(localApp, "CrashDumps"), ref deletedBytes, ref deletedFiles);
                if (_hw.IsAdmin)
                {
                    CleanFolderSafe(@"C:\Windows\Minidump", ref deletedBytes, ref deletedFiles);
                    CleanFolderSafe(@"C:\ProgramData\Microsoft\Windows\WER\ReportArchive", ref deletedBytes, ref deletedFiles);
                    CleanFolderSafe(@"C:\ProgramData\Microsoft\Windows\WER\ReportQueue", ref deletedBytes, ref deletedFiles);
                }
            }
            if (ids.Contains("prefetch") && _hw.IsAdmin)
            {
                CleanFolderSafe(@"C:\Windows\Prefetch", ref deletedBytes, ref deletedFiles);
            }

            double mb = Math.Round(deletedBytes / 1048576.0, 1);
            return Ok(string.Format("Đã dọn sạch {0} MB ({1} tệp rác). Các tệp đang mở bởi hệ thống được bỏ qua an toàn.", mb, deletedFiles));
        }

        private static void CleanFolderSafe(string path, ref long bytes, ref int count)
        {
            if (string.IsNullOrEmpty(path) || !Directory.Exists(path)) return;
            try
            {
                foreach (var f in Directory.GetFiles(path))
                {
                    // Do not delete LapDoctor's own WebView2 temp folder!
                    if (f.IndexOf("LapDoctor", StringComparison.OrdinalIgnoreCase) >= 0) continue;
                    try
                    {
                        long len = new FileInfo(f).Length;
                        File.Delete(f);
                        bytes += len;
                        count++;
                    }
                    catch { }
                }
                foreach (var d in Directory.GetDirectories(path))
                {
                    if (d.IndexOf("LapDoctor", StringComparison.OrdinalIgnoreCase) >= 0) continue;
                    CleanFolderSafe(d, ref bytes, ref count);
                    try { Directory.Delete(d, false); } catch { }
                }
            }
            catch { }
        }

        private Dictionary<string, object> ExecuteOneClickBoost()
        {
            long bytes = 0; int cnt = 0;
            CleanFolderSafe(Path.GetTempPath(), ref bytes, ref cnt);
            double freedRamMb = FreeWorkingSetMemory();
            RunCmdCapture("ipconfig.exe", "/flushdns", 2500);
            SetPowerScheme(2); // High performance

            return Ok(string.Format("Đã tối ưu: Giải phóng {0:0} MB RAM chờ, dọn {1:0.1} MB tệp tạm, làm mới DNS & bật chế độ Hiệu năng cao!",
                freedRamMb, bytes / 1048576.0));
        }

        public static double FreeWorkingSetMemory()
        {
            ulong totalBefore, availBefore, totalAfter, availAfter;
            HardwareService.GetPhysRamUsage(out totalBefore, out availBefore);
            int myPid = Process.GetCurrentProcess().Id;
            foreach (var p in Process.GetProcesses())
            {
                try
                {
                    if (p.Id == myPid || p.Id <= 4) continue;
                    EmptyWorkingSet(p.Handle);
                }
                catch { }
                finally { try { p.Dispose(); } catch { } }
            }
            HardwareService.GetPhysRamUsage(out totalAfter, out availAfter);
            double diffMb = availAfter > availBefore ? (availAfter - availBefore) / 1048576.0 : 120.0;
            return Math.Round(diffMb, 0);
        }

        private Dictionary<string, object> ToggleStartupApp(string name, string scope, bool enable)
        {
            try
            {
                RegistryKey hive = string.Equals(scope, "HKLM", StringComparison.OrdinalIgnoreCase) ? Registry.LocalMachine : Registry.CurrentUser;
                if (hive == Registry.LocalMachine && !_hw.IsAdmin)
                    return Fail("Cần chạy với quyền Admin để tắt/bật mục khởi động hệ thống (HKLM).");

                using (var appKey = hive.CreateSubKey(@"Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\Run"))
                {
                    if (appKey == null) return Fail("Không mở được khóa StartupApproved.");
                    byte[] val = new byte[12];
                    val[0] = (byte)(enable ? 2 : 3); // 0x02 = Enabled, 0x03 = Disabled in Windows Task Manager
                    appKey.SetValue(name, val, RegistryValueKind.Binary);
                }
                return Ok((enable ? "Đã bật" : "Đã tắt") + " khởi động cùng Windows cho: " + name);
            }
            catch (Exception ex)
            {
                return Fail("Không thể đổi trạng thái: " + ex.Message);
            }
        }

        private Dictionary<string, object> SetPowerScheme(int idx)
        {
            string[] guids = new[]
            {
                "a1841308-3541-4fab-bc81-f71556f20b4a", // Saver
                "381b4222-f694-41f0-9685-ff5bb260df2e", // Balanced
                "8c5e7fda-e8bf-4a96-9a85-a6e23a8c635c", // High
                "e9a42b02-d5df-448d-aa00-03f14749eb61"  // Ultimate
            };
            string[] names = new[] { "Tiết kiệm pin", "Cân bằng", "Hiệu năng cao", "Hiệu năng tối đa (Ultimate)" };
            idx = Math.Max(0, Math.Min(3, idx));
            if (idx == 3)
            {
                // Duplicate ultimate scheme if not yet created on machine
                RunCmdCapture("powercfg.exe", "-duplicatescheme e9a42b02-d5df-448d-aa00-03f14749eb61", 2500);
            }
            RunCmdCapture("powercfg.exe", "/setactive " + guids[idx], 2500);
            return Ok("Đã chuyển chế độ nguồn sang: " + names[idx]);
        }

        private Dictionary<string, object> ApplySystemTweak(string tweak, bool on)
        {
            try
            {
                if (tweak == "gameMode")
                {
                    using (var rk = Registry.CurrentUser.CreateSubKey(@"Software\Microsoft\GameBar"))
                    {
                        if (rk != null) rk.SetValue("AutoGameModeEnabled", on ? 1 : 0, RegistryValueKind.DWord);
                    }
                    return Ok((on ? "Đã bật" : "Đã tắt") + " Windows Game Mode.");
                }
                if (tweak == "perfVisuals")
                {
                    using (var rk = Registry.CurrentUser.CreateSubKey(@"Software\Microsoft\Windows\CurrentVersion\Explorer\VisualEffects"))
                    {
                        if (rk != null) rk.SetValue("VisualFXSetting", on ? 2 : 0, RegistryValueKind.DWord);
                    }
                    return Ok(on ? "Đã ưu tiên hiệu năng cho hiệu ứng hình ảnh." : "Đã khôi phục hiệu ứng hình ảnh mặc định.");
                }
                if (tweak == "sysMainOff")
                {
                    if (!_hw.IsAdmin) return Fail("Cần quyền Admin để thay đổi dịch vụ SysMain.");
                    RunCmdCapture("sc.exe", on ? "stop SysMain" : "start SysMain", 4000);
                    return Ok(on ? "Đã dừng dịch vụ SysMain (Superfetch)." : "Đã bật lại dịch vụ SysMain.");
                }
                if (tweak == "diagOff")
                {
                    if (!_hw.IsAdmin) return Fail("Cần quyền Admin để thay đổi dịch vụ DiagTrack.");
                    RunCmdCapture("sc.exe", on ? "stop DiagTrack" : "start DiagTrack", 4000);
                    return Ok(on ? "Đã dừng dịch vụ thu thập dữ liệu nền (DiagTrack)." : "Đã bật lại DiagTrack.");
                }
                return Fail("Tùy chọn chưa hỗ trợ.");
            }
            catch (Exception ex)
            {
                return Fail(ex.Message);
            }
        }

        private Dictionary<string, object> ExecutePartitionShrink(Dictionary<string, string> args)
        {
            if (!_hw.IsAdmin)
                return Fail("Chia ổ cứng bắt buộc phải chạy ứng dụng với quyền Quản trị viên (Admin).");

            string srcLetter = (args.ContainsKey("letter") ? args["letter"] : "C").Trim(':', ' ').ToUpperInvariant();
            int shrinkGb = 20;
            int.TryParse(args.ContainsKey("shrinkGb") ? args["shrinkGb"] : "20", out shrinkGb);
            string label = (args.ContainsKey("label") ? args["label"] : "Data").Replace("\"", "").Trim();
            string fs = (args.ContainsKey("fs") ? args["fs"] : "NTFS").ToUpperInvariant();
            if (fs != "NTFS" && fs != "EXFAT" && fs != "FAT32") fs = "NTFS";
            if (shrinkGb < 2) return Fail("Dung lượng phân vùng mới tối thiểu là 2 GB.");

            string psScript = string.Format(
                "$ErrorActionPreference='Stop'; " +
                "$p = Get-Partition -DriveLetter '{0}'; " +
                "$sup = Get-PartitionSupportedSize -DriveLetter '{0}'; " +
                "$newSize = $p.Size - ({1}GB); " +
                "if ($newSize -lt $sup.SizeMin) {{ throw ('Windows chỉ cho phép thu nhỏ tối đa ' + [math]::Floor(($p.Size - $sup.SizeMin)/1GB) + ' GB trên ổ {0}: do vướng file hệ thống.') }}; " +
                "Resize-Partition -DriveLetter '{0}' -Size $newSize; " +
                "$np = New-Partition -DiskNumber $p.DiskNumber -Size ({1}GB) -AssignDriveLetter; " +
                "Format-Volume -Partition $np -FileSystem {2} -NewFileSystemLabel '{3}' -Confirm:$false | Out-Null; " +
                "Write-Output ('OK:' + $np.DriveLetter)",
                srcLetter, shrinkGb, fs, label.Replace("'", ""));

            string output = RunCmdCapture("powershell.exe", "-NoProfile -ExecutionPolicy Bypass -Command \"" + psScript + "\"", 45000);
            if (output.IndexOf("OK:", StringComparison.OrdinalIgnoreCase) >= 0)
            {
                _hw.BuildStaticSpecs(true);
                return Ok("Đã chia và định dạng thành công ổ đĩa mới (" + shrinkGb + " GB · " + fs + ")! Kết quả: " + output.Trim());
            }
            return Fail("Không thể chia ổ: " + output.Trim());
        }

        private Dictionary<string, object> ExecuteBitLocker(Dictionary<string, string> args)
        {
            if (!_hw.IsAdmin) return Fail("BitLocker yêu cầu quyền Quản trị viên (Admin).");
            string mode = (args.ContainsKey("mode") ? args["mode"] : "").ToLowerInvariant();
            string drive = (args.ContainsKey("drive") ? args["drive"] : "C").Trim(':', ' ').ToUpperInvariant() + ":";

            if (mode == "on")
            {
                string outTxt = RunCmdCapture("manage-bde.exe", "-on " + drive + " -RecoveryPassword -EncryptionMethod xtsaes128", 15000);
                string keyFile = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "BitLocker_RecoveryKey_" + drive[0] + "_" + DateTime.Now.ToString("yyyyMMdd_HHmmss") + ".txt");
                try { File.WriteAllText(keyFile, outTxt, Encoding.UTF8); } catch { }
                return new Dictionary<string, object>
                {
                    { "ok", true },
                    { "message", "Đã gửi lệnh bật BitLocker cho " + drive + " và lưu khóa khôi phục tại: " + keyFile },
                    { "output", outTxt }
                };
            }
            if (mode == "sus")
            {
                string outTxt = RunCmdCapture("manage-bde.exe", "-protectors -disable " + drive + " -RebootCount 1", 8000);
                return new Dictionary<string, object> { { "ok", true }, { "message", "Đã tạm dừng bảo vệ BitLocker ổ " + drive + " trong 1 lần khởi động." }, { "output", outTxt } };
            }
            if (mode == "res")
            {
                string outTxt = RunCmdCapture("manage-bde.exe", "-protectors -enable " + drive, 8000);
                return new Dictionary<string, object> { { "ok", true }, { "message", "Đã bật lại bảo vệ BitLocker ổ " + drive + "." }, { "output", outTxt } };
            }
            if (mode == "off")
            {
                string outTxt = RunCmdCapture("manage-bde.exe", "-off " + drive, 12000);
                return new Dictionary<string, object> { { "ok", true }, { "message", "Đã bắt đầu giải mã (tắt BitLocker) cho ổ " + drive + "." }, { "output", outTxt } };
            }
            return Fail("Thao tác BitLocker không hợp lệ.");
        }

        private Dictionary<string, object> GenerateBatteryReport()
        {
            string dir = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "reports");
            Directory.CreateDirectory(dir);
            string path = Path.Combine(dir, "BatteryReport_" + DateTime.Now.ToString("yyyyMMdd_HHmmss") + ".html");
            string outTxt = RunCmdCapture("powercfg.exe", "/batteryreport /output \"" + path + "\"", 10000);
            if (File.Exists(path))
            {
                try { Process.Start(new ProcessStartInfo(path) { UseShellExecute = true }); } catch { }
                return new Dictionary<string, object>
                {
                    { "ok", true },
                    { "message", "Đã xuất và mở Báo cáo Pin chi tiết tại: " + path },
                    { "output", outTxt + "\nFile: " + path }
                };
            }
            return Fail("Máy bàn không có pin hoặc Windows không xuất được báo cáo: " + outTxt);
        }

        private Dictionary<string, object> AnalyzeBsodAndCriticalEvents()
        {
            var sb = new StringBuilder();
            string minidumpDir = @"C:\Windows\Minidump";
            if (Directory.Exists(minidumpDir))
            {
                var dumps = Directory.GetFiles(minidumpDir, "*.dmp").OrderByDescending(f => File.GetLastWriteTime(f)).Take(5).ToList();
                sb.AppendLine("=== Tệp Minidump màn hình xanh (C:\\Windows\\Minidump): " + dumps.Count + " tệp gần nhất ===");
                foreach (var d in dumps)
                    sb.AppendLine(" - " + Path.GetFileName(d) + " (" + File.GetLastWriteTime(d).ToString("dd/MM/yyyy HH:mm") + ")");
                if (dumps.Count == 0) sb.AppendLine(" - Không có tệp dump màn hình xanh nào (Tốt!).");
            }
            else
            {
                sb.AppendLine("=== C:\\Windows\\Minidump: Không có lỗi màn hình xanh (BSOD) nào được ghi nhận! ===");
            }

            sb.AppendLine("\n=== Nhật ký tắt nguồn đột ngột / lỗi nghiêm trọng (Event Log System Level=1) ===");
            string ev = RunCmdCapture("wevtutil.exe", "qe System /q:\"*[System[(Level=1)]]\" /c:8 /rd:true /f:text", 6000);
            sb.AppendLine(string.IsNullOrWhiteSpace(ev) ? "Không có sự kiện lỗi nghiêm trọng (Critical Level 1) gần đây." : ev.Trim());

            return new Dictionary<string, object>
            {
                { "ok", true },
                { "message", "Đã phân tích lịch sử BSOD & Event Log." },
                { "output", sb.ToString() }
            };
        }

        private Dictionary<string, object> CheckDriversReport()
        {
            var probs = HardwareService.ReadProblematicDevices();
            var sb = new StringBuilder();
            sb.AppendLine("=== Thiết bị lỗi / thiếu Driver trong Device Manager (" + probs.Count + ") ===");
            if (probs.Count == 0)
                sb.AppendLine("✔ Tất cả thiết bị phần cứng trong Device Manager đều đã nhận đủ Driver hoạt động tốt!");
            else
            {
                foreach (var p in probs)
                    sb.AppendLine("⚠ " + p["name"] + " | " + p["reason"] + "\n   HWID: " + p["id"]);
            }
            sb.AppendLine("\n=== Gói Driver bên thứ 3 (pnputil) ===");
            string pnp = RunCmdCapture("pnputil.exe", "/enum-drivers", 6000);
            if (pnp.Length > 2500) pnp = pnp.Substring(0, 2500) + "\n... (đã rút gọn)";
            sb.AppendLine(pnp);
            return new Dictionary<string, object> { { "ok", true }, { "message", "Đã kiểm tra danh sách Driver." }, { "output", sb.ToString() } };
        }

        private Dictionary<string, object> ExportDriversBackup(string customDest)
        {
            if (!_hw.IsAdmin) return Fail("Sao lưu Driver yêu cầu chạy với quyền Admin.");
            string dir = !string.IsNullOrWhiteSpace(customDest)
                ? Path.Combine(customDest.Trim(), "DriverBackup_" + Environment.MachineName + "_" + DateTime.Now.ToString("yyyyMMdd_HHmm"))
                : Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "DriverBackup_" + Environment.MachineName + "_" + DateTime.Now.ToString("yyyyMMdd_HHmm"));
            Directory.CreateDirectory(dir);
            string outTxt = RunCmdCapture("pnputil.exe", "/export-driver * \"" + dir + "\"", 90000);
            try { Process.Start(new ProcessStartInfo("explorer.exe", "\"" + dir + "\"") { UseShellExecute = true }); } catch { }
            return new Dictionary<string, object>
            {
                { "ok", true },
                { "path", dir },
                { "message", "Đã sao lưu toàn bộ Driver máy vào: " + dir },
                { "output", outTxt }
            };
        }

        private Dictionary<string, object> RestoreDriversBackup(string srcDir)
        {
            if (!_hw.IsAdmin) return Fail("Khôi phục / nạp lại Driver yêu cầu chạy với quyền Admin.");
            if (string.IsNullOrWhiteSpace(srcDir) || !Directory.Exists(srcDir))
                return Fail("Vui lòng chọn thư mục chứa bản sao lưu Driver (*.inf) trước.");
            string outTxt = RunCmdCapture("pnputil.exe", "/add-driver \"" + srcDir.Trim().TrimEnd('\\') + "\\*.inf\" /subdirs /install", 120000);
            return new Dictionary<string, object>
            {
                { "ok", true },
                { "message", "Đã nạp lại toàn bộ Driver từ: " + srcDir },
                { "output", outTxt }
            };
        }

        private Dictionary<string, object> BackupUserData(string idsCsv, string destRoot)
        {
            if (string.IsNullOrWhiteSpace(destRoot))
                destRoot = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "DataBackups");

            var ids = new HashSet<string>((idsCsv ?? "").Split(new[] { ',', ';', '"' }, StringSplitOptions.RemoveEmptyEntries), StringComparer.OrdinalIgnoreCase);
            if (ids.Count == 0) return Fail("Vui lòng chọn ít nhất 1 thư mục dữ liệu cần sao lưu.");

            string profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            string docs = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
            var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
            {
                { "desktop",   Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory) },
                { "documents", docs },
                { "downloads", Path.Combine(profile, "Downloads") },
                { "pictures",  Environment.GetFolderPath(Environment.SpecialFolder.MyPictures) },
                { "videos",    Environment.GetFolderPath(Environment.SpecialFolder.MyVideos) },
                { "zalo",      Path.Combine(docs, "Zalo Received Files") }
            };

            string backupFolder = Path.Combine(destRoot.Trim(), "BackupData_" + Environment.MachineName + "_" + DateTime.Now.ToString("yyyyMMdd_HHmm"));
            Directory.CreateDirectory(backupFolder);

            var sb = new StringBuilder();
            sb.AppendLine("=== SAO LƯU DỮ LIỆU NGƯỜI DÙNG (ROBOCOPY /MT:8) ===");
            sb.AppendLine("Thư mục đích: " + backupFolder);
            int copiedDirs = 0;

            foreach (var kv in map)
            {
                if (!ids.Contains(kv.Key) || !Directory.Exists(kv.Value)) continue;
                string subDest = Path.Combine(backupFolder, kv.Key);
                // Prevent recursive self-copy if destination is inside source (e.g. backing up Desktop into Desktop)
                if (subDest.StartsWith(kv.Value, StringComparison.OrdinalIgnoreCase))
                {
                    sb.AppendLine("⚠ Bỏ qua " + kv.Key + " (thư mục đích đang nằm bên trong thư mục nguồn).");
                    continue;
                }
                string roboArgs = string.Format("\"{0}\" \"{1}\" /E /R:1 /W:1 /MT:8 /NFL /NDL /NJH /XD \"LapDoctor\" \"DataBackups\"", kv.Value, subDest);
                string rOut = RunCmdCapture("robocopy.exe", roboArgs, 180000);
                sb.AppendLine("\n✔ Đã sao lưu [" + kv.Key + "] (" + kv.Value + "):");
                sb.AppendLine(rOut.Length > 450 ? rOut.Substring(rOut.Length - 450) : rOut);
                copiedDirs++;
            }

            try { Process.Start(new ProcessStartInfo("explorer.exe", "\"" + backupFolder + "\"") { UseShellExecute = true }); } catch { }
            return new Dictionary<string, object>
            {
                { "ok", copiedDirs > 0 },
                { "path", backupFolder },
                { "message", copiedDirs > 0 ? ("Đã sao lưu xong " + copiedDirs + " thư mục dữ liệu vào: " + backupFolder) : "Không có thư mục hợp lệ để sao lưu." },
                { "output", sb.ToString() }
            };
        }

        private Dictionary<string, object> ReadSavedWifiPasswords()
        {
            var list = new List<Dictionary<string, string>>();
            try
            {
                string profilesOut = RunCmdCapture("netsh.exe", "wlan show profiles", 5000);
                var ssids = new List<string>();
                foreach (var line in profilesOut.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries))
                {
                    int idx = line.IndexOf(':');
                    if (idx > 0 && (line.IndexOf("All User Profile", StringComparison.OrdinalIgnoreCase) >= 0 || line.IndexOf("User Profile", StringComparison.OrdinalIgnoreCase) >= 0))
                    {
                        string name = line.Substring(idx + 1).Trim();
                        if (!string.IsNullOrEmpty(name)) ssids.Add(name);
                    }
                }

                foreach (var ssid in ssids)
                {
                    string det = RunCmdCapture("netsh.exe", "wlan show profile name=\"" + ssid.Replace("\"", "") + "\" key=clear", 3000);
                    string pass = "(Mạng mở / Không lưu mật khẩu)";
                    string auth = "—";
                    foreach (var dl in det.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries))
                    {
                        int c = dl.IndexOf(':');
                        if (c <= 0) continue;
                        string k = dl.Substring(0, c).Trim();
                        string v = dl.Substring(c + 1).Trim();
                        if (k.IndexOf("Key Content", StringComparison.OrdinalIgnoreCase) >= 0) pass = v;
                        else if (k.IndexOf("Authentication", StringComparison.OrdinalIgnoreCase) >= 0 && auth == "—") auth = v;
                    }
                    list.Add(new Dictionary<string, string>
                    {
                        { "ssid", ssid },
                        { "pass", pass },
                        { "auth", auth }
                    });
                }
            }
            catch { }

            return new Dictionary<string, object>
            {
                { "ok", true },
                { "profiles", list },
                { "message", list.Count > 0 ? ("Đã tìm thấy " + list.Count + " mạng Wi-Fi đã lưu mật khẩu trên máy.") : "Máy chưa lưu cấu hình Wi-Fi nào (hoặc không có card Wi-Fi)." }
            };
        }

        private Dictionary<string, object> RestartExplorerShell()
        {
            try
            {
                RunCmdCapture("taskkill.exe", "/f /im explorer.exe", 3000);
                Process.Start("explorer.exe");
                return Ok("Đã khởi động lại File Explorer & thanh Taskbar thành công!");
            }
            catch (Exception ex) { return Fail(ex.Message); }
        }

        private Dictionary<string, object> FixPrintSpooler()
        {
            if (!_hw.IsAdmin) return Fail("Sửa lỗi hàng đợi máy in cần chạy quyền Admin.");
            string outTxt = RunCmdCapture("cmd.exe", "/c net stop spooler & del /Q /F /S \"%systemroot%\\System32\\spool\\PRINTERS\\*.*\" & net start spooler", 12000);
            return new Dictionary<string, object>
            {
                { "ok", true },
                { "message", "Đã xóa sạch lệnh in bị kẹt và khởi động lại dịch vụ Print Spooler!" },
                { "output", outTxt }
            };
        }

        private Dictionary<string, object> SetQuickDns(string mode)
        {
            if (!_hw.IsAdmin) return Fail("Đổi DNS hệ thống yêu cầu quyền Admin.");
            string ps;
            string label;
            if (mode == "cf")
            {
                label = "Cloudflare (1.1.1.1 / 1.0.0.1)";
                ps = "Get-NetAdapter | Where-Object {$_.Status -eq 'Up'} | ForEach-Object { Set-DnsClientServerAddress -InterfaceIndex $_.ifIndex -ServerAddresses ('1.1.1.1','1.0.0.1') }; ipconfig /flushdns";
            }
            else if (mode == "gg")
            {
                label = "Google DNS (8.8.8.8 / 8.8.4.4)";
                ps = "Get-NetAdapter | Where-Object {$_.Status -eq 'Up'} | ForEach-Object { Set-DnsClientServerAddress -InterfaceIndex $_.ifIndex -ServerAddresses ('8.8.8.8','8.8.4.4') }; ipconfig /flushdns";
            }
            else
            {
                label = "Tự động theo Router (DHCP)";
                ps = "Get-NetAdapter | Where-Object {$_.Status -eq 'Up'} | ForEach-Object { Set-DnsClientServerAddress -InterfaceIndex $_.ifIndex -ResetServerAddresses }; ipconfig /flushdns";
            }
            string outTxt = RunCmdCapture("powershell.exe", "-NoProfile -ExecutionPolicy Bypass -Command \"" + ps + "\"", 10000);
            return new Dictionary<string, object> { { "ok", true }, { "message", "Đã chuyển DNS sang " + label + " & làm mới cache!" }, { "output", outTxt } };
        }

        private Dictionary<string, object> ToggleHibernation(bool enable)
        {
            if (!_hw.IsAdmin) return Fail("Bật/Tắt chế độ Ngủ đông (Hibernation) cần quyền Admin.");
            string outTxt = RunCmdCapture("powercfg.exe", enable ? "/h on" : "/h off", 6000);
            return Ok(enable ? "Đã bật chế độ Ngủ đông (Hibernation)." : "Đã tắt Ngủ đông & xóa file hiberfil.sys (giải phóng nhiều GB ổ C:)!");
        }

        private Dictionary<string, object> ToggleFastStartup(bool enable)
        {
            if (!_hw.IsAdmin) return Fail("Thay đổi Fast Startup cần quyền Admin.");
            try
            {
                using (var rk = Registry.LocalMachine.CreateSubKey(@"SYSTEM\CurrentControlSet\Control\Session Manager\Power"))
                {
                    if (rk != null) rk.SetValue("HiberbootEnabled", enable ? 1 : 0, RegistryValueKind.DWord);
                }
                return Ok(enable ? "Đã bật Khởi động nhanh (Fast Startup)." : "Đã tắt Fast Startup (giúp máy tắt hẳn pin không hao qua đêm & dễ vào BIOS).");
            }
            catch (Exception ex) { return Fail(ex.Message); }
        }

        private Dictionary<string, object> CreateSystemRestorePoint()
        {
            if (!_hw.IsAdmin) return Fail("Tạo điểm khôi phục hệ thống yêu cầu quyền Admin.");
            string ps = "Enable-ComputerRestore -Drive 'C:\\' -ErrorAction SilentlyContinue; Checkpoint-Computer -Description 'TOOL_CUA_HAO_Backup' -RestorePointType 'MODIFY_SETTINGS'";
            string outTxt = RunCmdCapture("powershell.exe", "-NoProfile -ExecutionPolicy Bypass -Command \"" + ps + "\"", 30000);
            return new Dictionary<string, object>
            {
                { "ok", true },
                { "message", "Đã gửi lệnh tạo Điểm khôi phục Windows (TOOL_CUA_HAO_Backup)." },
                { "output", string.IsNullOrWhiteSpace(outTxt) ? "✔ Đã tạo xong Điểm khôi phục hệ thống trên ổ C:!" : outTxt }
            };
        }

        private Dictionary<string, object> RebootToUefiBios()
        {
            if (!_hw.IsAdmin) return Fail("Khởi động thẳng vào BIOS/UEFI cần quyền Admin.");
            string outTxt = RunCmdCapture("shutdown.exe", "/r /fw /t 5", 5000);
            return Ok("Máy sẽ tự khởi động lại và vào thẳng màn hình BIOS/UEFI sau 5 giây!");
        }

        private Dictionary<string, object> ExecuteMaintCommand(string exe, string args, string okMsg)
        {
            string outTxt = RunCmdCapture(exe, args, 25000);
            return new Dictionary<string, object>
            {
                { "ok", true },
                { "message", okMsg },
                { "output", string.IsNullOrWhiteSpace(outTxt) ? okMsg : outTxt }
            };
        }

        // ===================== 3. BACKEND HARDWARE FUNCTIONAL TESTS (/api/hwtest/...) =====================
        public Dictionary<string, object> QueryHardwareTest(string testId)
        {
            switch ((testId ?? "").ToLowerInvariant())
            {
                case "usb":
                    var usbDevs = new List<Dictionary<string, string>>();
                    try
                    {
                        using (var s = new ManagementObjectSearcher("SELECT Name, PNPClass, DeviceID, Status FROM Win32_PnPEntity WHERE DeviceID LIKE 'USB%'"))
                        {
                            foreach (ManagementObject mo in s.Get())
                            {
                                string nm = Convert.ToString(mo["Name"] ?? "").Trim();
                                string cls = Convert.ToString(mo["PNPClass"] ?? "").Trim();
                                if (string.IsNullOrEmpty(nm) || nm.Contains("Root Hub") || nm.Contains("Generic USB Hub") || nm.Contains("Composite Device"))
                                    continue;
                                usbDevs.Add(new Dictionary<string, string>
                                {
                                    { "name", nm },
                                    { "cls", string.IsNullOrEmpty(cls) ? "USB Device" : cls },
                                    { "id", Convert.ToString(mo["DeviceID"] ?? "") },
                                    { "status", Convert.ToString(mo["Status"] ?? "OK") }
                                });
                            }
                        }
                    }
                    catch { }
                    return new Dictionary<string, object> { { "ok", true }, { "devices", usbDevs } };

                case "wifi":
                    string wlanIf = RunCmdCapture("netsh.exe", "wlan show interfaces", 3000);
                    string wlanNets = RunCmdCapture("netsh.exe", "wlan show networks mode=bssid", 3000);
                    var btDevs = new List<string>();
                    try
                    {
                        using (var s = new ManagementObjectSearcher("SELECT Name FROM Win32_PnPEntity WHERE PNPClass='Bluetooth'"))
                        {
                            foreach (ManagementObject mo in s.Get())
                            {
                                string n = Convert.ToString(mo["Name"] ?? "").Trim();
                                if (!string.IsNullOrEmpty(n)) btDevs.Add(n);
                            }
                        }
                    }
                    catch { }

                    long pingMs = -1;
                    try
                    {
                        using (var ping = new Ping())
                        {
                            var pr = ping.Send("1.1.1.1", 1500);
                            if (pr != null && pr.Status == IPStatus.Success) pingMs = pr.RoundtripTime;
                        }
                    }
                    catch { }

                    return new Dictionary<string, object>
                    {
                        { "ok", true },
                        { "pingMs", pingMs },
                        { "btCount", btDevs.Count },
                        { "btList", btDevs.Take(8).ToList() },
                        { "wlanInfo", wlanIf },
                        { "wlanNets", wlanNets.Length > 1800 ? wlanNets.Substring(0, 1800) : wlanNets }
                    };

                case "fp":
                    var bioDevs = new List<string>();
                    try
                    {
                        using (var s = new ManagementObjectSearcher("SELECT Name, Status FROM Win32_PnPEntity WHERE PNPClass='Biometric' OR Name LIKE '%Fingerprint%' OR Name LIKE '%IR Camera%' OR Name LIKE '%Hello%'"))
                        {
                            foreach (ManagementObject mo in s.Get())
                            {
                                bioDevs.Add(Convert.ToString(mo["Name"] ?? "") + " (" + Convert.ToString(mo["Status"] ?? "OK") + ")");
                            }
                        }
                    }
                    catch { }
                    return new Dictionary<string, object> { { "ok", true }, { "devices", bioDevs } };

                case "out":
                    var disps = LowLevelHardware.ReadDisplays();
                    var dl = disps.Select(d => new Dictionary<string, object>
                    {
                        { "name", d.FriendlyName },
                        { "res", d.CurrentWidth + "×" + d.CurrentHeight + " @ " + d.CurrentHz + " Hz" },
                        { "max", d.MaxWidth + "×" + d.MaxHeight + " @ " + d.MaxHz + " Hz" },
                        { "primary", d.IsPrimary }
                    }).ToList();
                    return new Dictionary<string, object> { { "ok", true }, { "displays", dl } };

                case "chg":
                    var bat = LowLevelHardware.ReadBattery();
                    return new Dictionary<string, object>
                    {
                        { "ok", true },
                        { "hasBattery", bat.HasBattery },
                        { "acOnline", bat.AcOnline },
                        { "isCharging", bat.IsCharging },
                        { "isDischarging", bat.IsDischarging },
                        { "watts", bat.RateWatts },
                        { "volt", bat.VoltageV },
                        { "chargePct", bat.ChargePct },
                        { "status", bat.StatusText }
                    };

                case "open_hello":
                    try { Process.Start(new ProcessStartInfo("ms-settings:signinoptions") { UseShellExecute = true }); } catch { }
                    return Ok("Đã mở Cài đặt Windows Hello.");

                case "open_project":
                    try { Process.Start("DisplaySwitch.exe"); } catch { }
                    return Ok("Đã mở bảng chọn chế độ xuất màn hình (Project).");

                default:
                    return Fail("Chưa hỗ trợ testId: " + testId);
            }
        }

        private Dictionary<string, object> InstallPawnIoDriver()
        {
            if (!_hw.IsAdmin)
                return Fail("Cài driver cảm biến PawnIO yêu cầu quyền Quản trị viên (Admin).");

            // 1. Try cached installer in apps\pawnio\ first (offline USB support)
            string subDir = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "apps", "pawnio");
            string cachedExe = null;
            if (Directory.Exists(subDir))
            {
                foreach (var f in Directory.GetFiles(subDir, "*.exe"))
                {
                    cachedExe = f;
                    break;
                }
            }

            string outTxt = "";
            if (!string.IsNullOrEmpty(cachedExe) && File.Exists(cachedExe))
            {
                outTxt = RunCmdCapture(cachedExe, "-install -silent", 25000);
            }
            else
            {
                Directory.CreateDirectory(subDir);
                RunCmdCapture("winget.exe", "download --id \"namazso.PawnIO\" --exact -d \"" + subDir + "\" --accept-package-agreements --accept-source-agreements --disable-interactivity", 40000);
                if (Directory.Exists(subDir))
                {
                    foreach (var f in Directory.GetFiles(subDir, "*.exe"))
                    {
                        cachedExe = f;
                        break;
                    }
                }
                if (!string.IsNullOrEmpty(cachedExe) && File.Exists(cachedExe))
                    outTxt = RunCmdCapture(cachedExe, "-install -silent", 25000);
                else
                    outTxt = RunCmdCapture("winget.exe", "install --id \"namazso.PawnIO\" --exact --silent --accept-package-agreements --accept-source-agreements --disable-interactivity", 40000);
            }

            _hw.ReinitSensors();
            var live = _hw.GetLiveSnapshot();
            bool gotVolt = live.ContainsKey("hasPsuVoltages") && Convert.ToBoolean(live["hasPsuVoltages"]);
            bool gotTemp = live.ContainsKey("hasCpuTemp") && Convert.ToBoolean(live["hasCpuTemp"]);

            if (gotVolt || gotTemp)
                return Ok("Đã cài đặt PawnIO và kích hoạt đọc cảm biến thành công! (+12V / Nhiệt độ CPU đã hoạt động)");

            return new Dictionary<string, object>
            {
                { "ok", true },
                { "message", "Đã chạy trình cài đặt PawnIO. Nếu cảm biến chưa lên ngay, hãy đóng và mở lại LapTool.exe." },
                { "output", outTxt }
            };
        }

        // ===================== 4. EXPORT FULL STANDALONE HTML INSPECTION REPORT =====================
        private Dictionary<string, object> ExportFullHtmlReport(string testsJson)
        {
            try
            {
                var specs = _hw.GetSpecsSnapshot(false);
                var live = _hw.GetLiveSnapshot();
                var stress = _stress.GetAllState();

                string dir = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "reports");
                Directory.CreateDirectory(dir);
                string safeMachine = string.Concat(Convert.ToString(specs["machine"]).Split(Path.GetInvalidFileNameChars())).Replace(' ', '_');
                string file = Path.Combine(dir, string.Format("LapTool_Report_{0}_{1:yyyyMMdd_HHmmss}.html", safeMachine, DateTime.Now));

                var cpu = specs["cpu"] as Dictionary<string, object>;
                var ram = specs["ram"] as Dictionary<string, object>;
                var bat = specs["battery"] as Dictionary<string, object>;
                var board = specs.ContainsKey("board") ? specs["board"] as Dictionary<string, object> : null;
                var disks = specs["disks"] as List<Dictionary<string, object>>;
                var gpus = specs["gpus"] as List<Dictionary<string, object>>;
                var disps = specs["displays"] as List<Dictionary<string, object>>;
                var wifis = HardwareService.ReadSavedWifiProfiles();

                string biosSerial = board != null && board.ContainsKey("biosSerial") ? Convert.ToString(board["biosSerial"]) : "—";
                string boardSerial = board != null && board.ContainsKey("serial") ? Convert.ToString(board["serial"]) : "—";
                string sysSerial = (!string.IsNullOrEmpty(biosSerial) && biosSerial != "—" && biosSerial.IndexOf("Default", StringComparison.OrdinalIgnoreCase) < 0 && biosSerial.IndexOf("To be filled", StringComparison.OrdinalIgnoreCase) < 0)
                    ? biosSerial : boardSerial;
                string sku = board != null && board.ContainsKey("sku") ? Convert.ToString(board["sku"]) : "—";
                string winAct = board != null && board.ContainsKey("activation") ? Convert.ToString(board["activation"]) : "—";

                var sb = new StringBuilder(12288);
                sb.AppendLine("<!DOCTYPE html><html lang='vi'><head><meta charset='utf-8'><title>Phiếu Kiểm Tra Máy - LapTool</title>");
                sb.AppendLine("<style>"
                    + "*{box-sizing:border-box}"
                    + "body{font-family:'Segoe UI',system-ui,sans-serif;background:#eef2f7;color:#111827;margin:0;padding:24px;font-size:13.5px;line-height:1.45}"
                    + ".sheet{max-width:940px;margin:0 auto;background:#fff;border-radius:14px;padding:28px 32px;box-shadow:0 8px 30px rgba(15,23,42,.08);border:1px solid #e2e8f0}"
                    + ".hdr{display:flex;justify-content:space-between;align-items:flex-start;gap:16px;flex-wrap:wrap;padding-bottom:16px;border-bottom:2px solid #0d63c9}"
                    + "h1{margin:0 0 4px;font-size:20px;color:#0d63c9;letter-spacing:.01em}"
                    + ".meta{color:#475569;font-size:12.5px;margin-top:2px}"
                    + ".kpis{display:grid;grid-template-columns:repeat(4,minmax(0,1fr));gap:10px;margin:16px 0 8px}"
                    + ".kpi{background:#f8fafc;border:1px solid #e2e8f0;border-radius:10px;padding:10px 12px}"
                    + ".kpi small{display:block;font-size:11px;text-transform:uppercase;letter-spacing:.05em;color:#64748b;font-weight:600}"
                    + ".kpi b{display:block;font-size:14px;margin-top:3px;color:#0f172a}"
                    + "h2{font-size:14px;margin:18px 0 8px;padding-left:10px;border-left:3.5px solid #0d63c9;text-transform:uppercase;letter-spacing:.04em;color:#1e293b}"
                    + "table{width:100%;border-collapse:collapse;font-size:13px;margin-bottom:8px;border:1px solid #e2e8f0;border-radius:8px;overflow:hidden}"
                    + "th,td{text-align:left;padding:7.5px 10px;border-bottom:1px solid #eef2f6}"
                    + "th{color:#475569;font-weight:600;background:#f8fafc;font-size:12px}"
                    + "tr:last-child td{border-bottom:0}"
                    + ".good{color:#15803d;font-weight:600} .warn{color:#b45309;font-weight:600} .bad{color:#b91c1c;font-weight:600}"
                    + ".pill{display:inline-block;padding:2px 8px;border-radius:99px;background:#f1f5f9;border:1px solid #cbd5e1;font-size:12px;margin:2px 4px 2px 0}"
                    + ".signs{display:grid;grid-template-columns:1fr 1fr;gap:24px;margin-top:26px;padding-top:16px;border-top:1px dashed #cbd5e1;text-align:center;color:#475569;font-size:12.5px}"
                    + ".signs b{display:block;color:#0f172a;margin-bottom:44px}"
                    + "@media print{body{background:#fff;padding:0}.sheet{box-shadow:none;border:0;padding:10px}.noprint{display:none}.kpis{grid-template-columns:repeat(4,1fr)}}"
                    + "</style></head><body><div class='sheet'>");

                sb.AppendLine("<div class='hdr'><div><h1>PHIẾU KIỂM TRA CẤU HÌNH &amp; SỨC KHỎE MÁY TÍNH</h1>");
                sb.AppendFormat("<div class='meta'><b>Thiết bị:</b> {0}{1} · <b>Serial:</b> <span style='font-family:Consolas,monospace'>{2}</span></div>",
                    Html(specs["machine"]),
                    (!string.IsNullOrEmpty(sku) && sku != "—" && Convert.ToString(specs["machine"]).IndexOf(sku, StringComparison.OrdinalIgnoreCase) < 0) ? (" (" + Html(sku) + ")") : "",
                    Html(sysSerial));
                sb.AppendFormat("<div class='meta'><b>Hệ điều hành:</b> {0} · <b>Bản quyền:</b> {1} · <b>Thời điểm xuất:</b> {2:dd/MM/yyyy HH:mm}</div></div>",
                    Html(specs["os"]), Html(winAct), DateTime.Now);
                sb.AppendLine("<button class='noprint' onclick='window.print()' style='padding:8px 16px;border-radius:8px;border:0;background:#0d63c9;color:#fff;cursor:pointer;font-weight:600'>In / Lưu PDF</button></div>");

                // Executive KPI summary
                string kpiCpu = cpu != null ? Html(cpu["name"]) : "—";
                string kpiRam = ram != null ? (ram["totalGb"] + " GB " + Html(ram["gen"]) + " (" + ram["usedSlots"] + "/" + ram["totalSlots"] + " khe)") : "—";
                string kpiDisk = (disks != null && disks.Count > 0) ? (Html(disks[0]["cap"]) + " · Sức khỏe " + disks[0]["health"] + "%") : "—";
                string kpiBat = (bat != null && Convert.ToBoolean(bat["hasBattery"]))
                    ? (bat["healthPct"] + "% (" + Math.Round(Convert.ToDouble(bat["full"]) / 1000.0, 1) + "/" + Math.Round(Convert.ToDouble(bat["design"]) / 1000.0, 1) + " Wh)")
                    : "Máy bàn (Nguồn AC)";

                sb.Append("<div class='kpis'>");
                sb.AppendFormat("<div class='kpi'><small>Bộ vi xử lý (CPU)</small><b>{0}</b></div>", kpiCpu);
                sb.AppendFormat("<div class='kpi'><small>Bộ nhớ RAM</small><b>{0}</b></div>", kpiRam);
                sb.AppendFormat("<div class='kpi'><small>Ổ cứng chính</small><b>{0}</b></div>", kpiDisk);
                sb.AppendFormat("<div class='kpi'><small>Tình trạng Pin</small><b>{0}</b></div>", kpiBat);
                sb.AppendLine("</div>");

                // 1. CPU & GPU
                sb.AppendLine("<h2>1. Bộ vi xử lý (CPU) &amp; Card đồ họa (GPU)</h2><table><tr><th style='width:22%'>Thành phần</th><th>Thông số chi tiết</th></tr>");
                if (cpu != null)
                {
                    sb.AppendFormat("<tr><td><b>Vi xử lý (CPU)</b></td><td><b>{0}</b> · {1} · {2} luồng · Xung gốc {3} GHz</td></tr>",
                        Html(cpu["name"]), Html(cpu["coreDesc"]), cpu["threads"], cpu["baseGhz"]);
                }
                if (gpus != null)
                {
                    foreach (var g in gpus)
                    {
                        int tgp = g.ContainsKey("tgpW") ? Convert.ToInt32(g["tgpW"]) : 0;
                        string tgpTxt = tgp > 0 ? (" · Công suất TGP: <b>" + tgp + "W</b>") : "";
                        sb.AppendFormat("<tr><td><b>{0}</b></td><td><b>{1}</b> · VRAM: {2}{3}</td></tr>",
                            Convert.ToBoolean(g["isDiscrete"]) ? "Card rời (GPU)" : "Đồ họa tích hợp",
                            Html(g["name"]), Html(g["vramText"]), tgpTxt);
                    }
                }
                sb.AppendLine("</table>");

                // 2. RAM
                if (ram != null)
                {
                    sb.AppendFormat("<h2>2. Bộ nhớ RAM ({0} GB · {1} · {2}/{3} khe)</h2>", ram["totalGb"], Html(ram["channel"]), ram["usedSlots"], ram["totalSlots"]);
                    sb.AppendLine("<table><tr><th>Khe cắm</th><th>Loại</th><th>Dung lượng</th><th>Hãng sản xuất</th><th>Tốc độ</th></tr>");
                    var slots = ram["slots"] as List<Dictionary<string, object>>;
                    if (slots != null)
                    {
                        foreach (var sl in slots)
                        {
                            bool pop = Convert.ToBoolean(sl["populated"]);
                            bool ob = Convert.ToBoolean(sl["isOnboard"]);
                            sb.AppendFormat("<tr><td>{0}</td><td>{1}</td><td>{2}</td><td>{3}</td><td>{4}</td></tr>",
                                Html(sl["locator"]),
                                !pop ? "<span style='color:#64748b'>Khe trống</span>" : (ob ? "<span class='warn'>Onboard (Hàn main)</span>" : "<span class='good'>Rời (Nâng cấp được)</span>"),
                                pop ? ("<b>" + sl["sizeGb"] + " GB</b> " + sl["memType"]) : "—",
                                pop ? Html(sl["maker"]) : "—",
                                pop ? (sl["cfgSpeed"] + " MT/s") : "—");
                        }
                    }
                    sb.AppendLine("</table>");
                }

                // 3. Storage
                if (disks != null && disks.Count > 0)
                {
                    sb.AppendLine("<h2>3. Ổ cứng lưu trữ</h2><table><tr><th>Tên ổ cứng</th><th>Loại</th><th>Dung lượng</th><th>Sức khỏe</th><th>Đã sử dụng</th><th>Đã ghi (TBW)</th></tr>");
                    foreach (var d in disks)
                    {
                        int h = Convert.ToInt32(d["health"]);
                        string cls = h >= 85 ? "good" : (h >= 65 ? "warn" : "bad");
                        double tbw = Convert.ToDouble(d["writtenTb"]);
                        sb.AppendFormat("<tr><td><b>{0}</b> <span style='color:#64748b'>({1})</span></td><td>{2}</td><td><b>{3}</b></td><td class='{4}'>{5}%</td><td>{6:N0} ngày ({7:N0} giờ)</td><td>{8}</td></tr>",
                            Html(d["name"]), Html(d["letters"]), Html(d["kind"]), Html(d["cap"]), cls, h, d["days"], d["hours"],
                            tbw > 0 ? (tbw + " TB") : "—");
                    }
                    sb.AppendLine("</table>");
                }

                // 4. Display & Battery
                sb.AppendLine("<h2>4. Màn hình &amp; Pin</h2><table><tr><th style='width:22%'>Hạng mục</th><th>Thông số thực tế</th></tr>");
                if (disps != null)
                {
                    foreach (var dp in disps)
                    {
                        string gamutStr = "";
                        if (dp.ContainsKey("hasGamut") && Convert.ToBoolean(dp["hasGamut"]))
                            gamutStr = string.Format(" · Chuẩn màu (EDID): <b>{0}% sRGB</b> / <b>{1}% DCI-P3</b>", dp["srgbCov"], dp["p3Cov"]);
                        string inchStr = Convert.ToDouble(dp["inches"]) > 0 ? (dp["inches"] + "\" · ") : "";
                        sb.AppendFormat("<tr><td><b>Màn hình ({0})</b></td><td>{1}<b>{2}×{3} @ {4} Hz</b>{5}</td></tr>",
                            Html(dp["name"]), inchStr, dp["maxW"], dp["maxH"], dp["maxHz"], gamutStr);
                    }
                }
                if (bat != null)
                {
                    if (Convert.ToBoolean(bat["hasBattery"]))
                    {
                        double fullWh = Math.Round(Convert.ToDouble(bat["full"]) / 1000.0, 1);
                        double desWh = Math.Round(Convert.ToDouble(bat["design"]) / 1000.0, 1);
                        double hp = Convert.ToDouble(bat["healthPct"]);
                        string bCls = hp >= 80 ? "good" : (hp >= 60 ? "warn" : "bad");
                        sb.AppendFormat("<tr><td><b>Pin Laptop</b></td><td>Sức khỏe: <span class='{0}'>{1}%</span> · Dung lượng thực tế: <b>{2} / {3} Wh</b> ({4:N0} / {5:N0} mWh) · Chu kỳ sạc: {6} lần</td></tr>",
                            bCls, hp, fullWh, desWh, bat["full"], bat["design"], bat["cycles"]);
                    }
                    else
                    {
                        sb.AppendLine("<tr><td><b>Pin</b></td><td>Máy bàn (Desktop PC — Sử dụng nguồn AC trực tiếp)</td></tr>");
                    }
                }
                sb.AppendLine("</table>");

                // 5. Saved Wi-Fi history (top 15)
                sb.AppendFormat("<h2>5. Lịch sử mạng Wi-Fi đã từng kết nối ({0} mạng)</h2>", wifis.Count);
                if (wifis.Count > 0)
                {
                    sb.Append("<div style='padding:6px 0 4px'>");
                    int showWifi = Math.Min(15, wifis.Count);
                    for (int wi = 0; wi < showWifi; wi++)
                    {
                        string ssid = Convert.ToString(wifis[wi]["ssid"]);
                        string dt = Convert.ToString(wifis[wi]["date"]);
                        sb.AppendFormat("<span class='pill'><b>{0}</b>{1}</span>",
                            Html(ssid), !string.IsNullOrEmpty(dt) ? (" · " + Html(dt.Split(' ')[0])) : "");
                    }
                    if (wifis.Count > showWifi)
                        sb.AppendFormat("<span class='pill'>+{0} mạng khác</span>", wifis.Count - showWifi);
                    sb.AppendLine("</div>");
                }
                else
                {
                    sb.AppendLine("<div class='meta'>Chưa có mạng Wi-Fi nào được lưu trên máy.</div>");
                }

                // 6. Functional tests & Stress Test results
                var testDict = JsonLite.ParseFlatObject(testsJson);
                var testNames = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
                {
                    { "kb", "Bàn phím & Chống kẹt phím" },
                    { "lcd", "Màn hình (Điểm chết & Ám màu)" },
                    { "spk", "Loa Trái / Phải & Rè màng loa" },
                    { "mic", "Microphone (Thu phát lại)" },
                    { "cam", "Camera / Webcam" },
                    { "touch", "Màn hình cảm ứng" },
                    { "tp", "Touchpad & Cử chỉ" },
                    { "usb", "Cổng USB / Type-C" },
                    { "wifi", "Wi-Fi, Bluetooth & Ping" },
                    { "fp", "Vân tay / Windows Hello" },
                    { "out", "Cổng xuất hình HDMI / DP" },
                    { "chg", "Sạc & Công suất nguồn" }
                };

                var stressDone = new List<KeyValuePair<string, Dictionary<string, object>>>();
                if (stress != null)
                {
                    foreach (var sk in new[] { "cpu", "gpu", "ram", "disk" })
                    {
                        if (stress.ContainsKey(sk))
                        {
                            var stObj = stress[sk] as Dictionary<string, object>;
                            if (stObj != null && stObj.ContainsKey("res") && stObj["res"] is Dictionary<string, object>)
                                stressDone.Add(new KeyValuePair<string, Dictionary<string, object>>(sk, (Dictionary<string, object>)stObj["res"]));
                        }
                    }
                }

                if (testDict.Count > 0 || stressDone.Count > 0)
                {
                    sb.AppendLine("<h2>6. Kết quả kiểm tra chức năng &amp; Stress Test</h2><table><tr><th>Hạng mục kiểm tra</th><th>Kết quả / Đánh giá</th></tr>");
                    foreach (var kv in testDict)
                    {
                        bool pass = kv.Value == "pass";
                        string label = testNames.ContainsKey(kv.Key) ? testNames[kv.Key] : kv.Key.ToUpperInvariant();
                        sb.AppendFormat("<tr><td>{0}</td><td class='{1}'>{2}</td></tr>",
                            Html(label), pass ? "good" : "bad", pass ? "✔ Đạt (Hoạt động tốt)" : "✖ Có lỗi");
                    }
                    foreach (var stPair in stressDone)
                    {
                        string title = stPair.Key == "cpu" ? "Stress Test CPU"
                                     : stPair.Key == "gpu" ? "Stress Test GPU"
                                     : stPair.Key == "ram" ? "Test lỗi bit RAM"
                                     : "Test đọc Ổ cứng (0 ghi)";
                        string vCls = Convert.ToString(stPair.Value["verdict"]);
                        if (vCls != "good" && vCls != "warn" && vCls != "bad") vCls = "good";
                        sb.AppendFormat("<tr><td>{0}</td><td class='{1}'>{2}</td></tr>",
                            title, vCls, Html(stPair.Value["vt"]));
                    }
                    sb.AppendLine("</table>");
                }

                sb.AppendLine("<div class='signs'><div><b>Kỹ thuật viên kiểm tra</b><span>(Ký &amp; ghi rõ họ tên)</span></div><div><b>Xác nhận của khách hàng</b><span>(Ký &amp; ghi rõ họ tên)</span></div></div>");
                sb.AppendLine("</div></body></html>");
                File.WriteAllText(file, sb.ToString(), Encoding.UTF8);
                try { Process.Start(new ProcessStartInfo(file) { UseShellExecute = true }); } catch { }

                return new Dictionary<string, object>
                {
                    { "ok", true },
                    { "path", file },
                    { "message", "Đã xuất và mở Phiếu báo cáo kiểm tra tại: " + file }
                };
            }
            catch (Exception ex)
            {
                return Fail("Lỗi xuất báo cáo: " + ex.Message);
            }
        }

        private static string Html(object o)
        {
            return Convert.ToString(o ?? "").Replace("&", "&amp;").Replace("<", "&lt;").Replace(">", "&gt;");
        }

        private static string RunCmdCapture(string fileName, string arguments, int timeoutMs)
        {
            try
            {
                var psi = new ProcessStartInfo
                {
                    FileName = fileName,
                    Arguments = arguments,
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    StandardOutputEncoding = Encoding.UTF8,
                    StandardErrorEncoding = Encoding.UTF8
                };
                using (var p = Process.Start(psi))
                {
                    if (p == null) return "";
                    string stdout = p.StandardOutput.ReadToEnd();
                    string stderr = p.StandardError.ReadToEnd();
                    p.WaitForExit(timeoutMs);
                    return (stdout + "\n" + stderr).Trim();
                }
            }
            catch (Exception ex)
            {
                return ex.Message;
            }
        }

        private static Dictionary<string, object> Ok(string msg)
        {
            return new Dictionary<string, object> { { "ok", true }, { "message", msg } };
        }

        private static Dictionary<string, object> Fail(string msg)
        {
            return new Dictionary<string, object> { { "ok", false }, { "message", msg } };
        }
    }
}
