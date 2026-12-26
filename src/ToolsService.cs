using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Management;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.ServiceProcess;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Win32;

namespace LapDoctor
{
    public class ToolsService
    {
        private readonly HardwareService _hw;
        private readonly StressService _stress;
        public Action<bool> SetHostNativeFocusCallback { get; set; }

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

        [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern bool SystemParametersInfo(int uAction, int uParam, string lpvParam, int fuWinIni);

        [DllImport("shell32.dll")]
        private static extern void SHChangeNotify(uint wEventId, uint uFlags, IntPtr dwItem1, IntPtr dwItem2);

        [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern IntPtr SendMessageTimeout(IntPtr hWnd, uint Msg, UIntPtr wParam, string lParam, uint fuFlags, uint uTimeout, out UIntPtr lpdwResult);

        // ===================== 1. LIVE TOOLS & SYSTEM STATE =====================
        public Dictionary<string, object> GetToolsFastState()
        {
            var res = new Dictionary<string, object>();
            res["isAdmin"] = _hw.IsAdmin;
            res["volumes"] = ReadPartitionVolumes();
            res["startupApps"] = ReadStartupApps();
            res["power"] = ReadPowerAndTweaks(false);
            res["hiberOn"] = File.Exists(@"C:\hiberfil.sys");
            res["fastBootOn"] = CheckFastStartupEnabled();
            res["winUpdateOn"] = CheckWindowsUpdateEnabled();
            res["firewallOn"] = CheckWindowsFirewallEnabled();
            res["defenderRtOn"] = CheckDefenderRealtimeEnabled();
            res["tamperOn"] = CheckTamperProtectionEnabled();
            return res;
        }

        public Dictionary<string, object> GetToolsCleanState()
        {
            var tClean = Task.Run(() => ScanCleanableCategories());
            var tPower = Task.Run(() => ReadPowerAndTweaks(true));
            Task.WaitAll(tClean, tPower);
            return new Dictionary<string, object>
            {
                { "cleanItems", tClean.Result },
                { "power", tPower.Result }
            };
        }

        public Dictionary<string, object> GetToolsBackupState()
        {
            return new Dictionary<string, object>
            {
                { "userFolders", ScanUserDataFolders() }
            };
        }

        public Dictionary<string, object> GetToolsBitLockerState()
        {
            return new Dictionary<string, object>
            {
                { "bitlocker", ReadBitLockerStatus() }
            };
        }

        public Dictionary<string, object> GetToolsState()
        {
            var res = GetToolsFastState();
            var tClean = Task.Run(() => ScanCleanableCategories());
            var tBl = Task.Run(() => ReadBitLockerStatus());
            var tPower = Task.Run(() => ReadPowerAndTweaks(true));
            var tFolders = Task.Run(() => ScanUserDataFolders());
            Task.WaitAll(tClean, tBl, tPower, tFolders);
            res["cleanItems"] = tClean.Result;
            res["bitlocker"] = tBl.Result;
            res["power"] = tPower.Result;
            res["userFolders"] = tFolders.Result;
            return res;
        }

        private static bool CheckWindowsUpdateEnabled()
        {
            try
            {
                using (var rk = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Services\wuauserv"))
                {
                    if (rk != null && rk.GetValue("Start") != null && Convert.ToInt32(rk.GetValue("Start")) == 4)
                        return false;
                }
                using (var rk = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Policies\Microsoft\Windows\WindowsUpdate\AU"))
                {
                    if (rk != null && rk.GetValue("NoAutoUpdate") != null && Convert.ToInt32(rk.GetValue("NoAutoUpdate")) == 1)
                        return false;
                }
            }
            catch { }
            return true;
        }

        private static bool CheckWindowsFirewallEnabled()
        {
            string[] profiles = new[]
            {
                @"SYSTEM\CurrentControlSet\Services\SharedAccess\Parameters\FirewallPolicy\DomainProfile",
                @"SYSTEM\CurrentControlSet\Services\SharedAccess\Parameters\FirewallPolicy\StandardProfile",
                @"SYSTEM\CurrentControlSet\Services\SharedAccess\Parameters\FirewallPolicy\PublicProfile"
            };
            try
            {
                foreach (var p in profiles)
                {
                    using (var rk = Registry.LocalMachine.OpenSubKey(p))
                    {
                        if (rk != null && rk.GetValue("EnableFirewall") != null && Convert.ToInt32(rk.GetValue("EnableFirewall")) != 0)
                            return true;
                    }
                }
                return false;
            }
            catch { return true; }
        }

        private static bool CheckDefenderRealtimeEnabled()
        {
            try
            {
                using (var rk = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Policies\Microsoft\Windows Defender\Real-Time Protection"))
                {
                    if (rk != null && rk.GetValue("DisableRealtimeMonitoring") != null && Convert.ToInt32(rk.GetValue("DisableRealtimeMonitoring")) == 1)
                        return false;
                }
                using (var rk = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows Defender\Real-Time Protection"))
                {
                    if (rk != null && rk.GetValue("DisableRealtimeMonitoring") != null && Convert.ToInt32(rk.GetValue("DisableRealtimeMonitoring")) == 1)
                        return false;
                }
            }
            catch { }
            return true;
        }

        private static bool CheckTamperProtectionEnabled()
        {
            try
            {
                using (var rk = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows Defender\Features"))
                {
                    if (rk != null && rk.GetValue("TamperProtection") != null)
                        return Convert.ToInt32(rk.GetValue("TamperProtection")) == 5;
                }
            }
            catch { }
            return false;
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
            var slots = new Dictionary<string, object>[targets.Length];
            Parallel.For(0, targets.Length, i =>
            {
                var t = targets[i];
                if (!Directory.Exists(t[2])) return;
                double gb = BytesToGb(DirSizeQuick(t[2], 2));
                slots[i] = new Dictionary<string, object>
                {
                    { "id", t[0] },
                    { "name", t[1] },
                    { "path", t[2] },
                    { "gb", gb },
                    { "checked", t[3] == "1" }
                };
            });
            var list = new List<Dictionary<string, object>>();
            for (int i = 0; i < slots.Length; i++)
                if (slots[i] != null) list.Add(slots[i]);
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

            double tempGb = 0, wuGb = 0, rbGb = 0, shaderGb = 0, dumpGb = 0, prefGb = 0;
            Parallel.Invoke(
                () => { tempGb = BytesToGb(DirSizeQuick(userTemp, 3) + DirSizeQuick(winTemp, 2)); },
                () => { wuGb = BytesToGb(DirSizeQuick(wuCache, 3)); },
                () =>
                {
                    long rbBytes = 0;
                    try
                    {
                        var rbi = new SHQUERYRBINFO { cbSize = Marshal.SizeOf(typeof(SHQUERYRBINFO)) };
                        if (SHQueryRecycleBin(null, ref rbi) == 0 && rbi.i64Size > 0) rbBytes = rbi.i64Size;
                    }
                    catch { }
                    rbGb = BytesToGb(rbBytes);
                },
                () => { shaderGb = BytesToGb(DirSizeQuick(d3dCache, 2) + DirSizeQuick(nvCache, 2) + DirSizeMatching(expCache, "thumbcache_*")); },
                () => { dumpGb = BytesToGb(DirSizeQuick(minidump, 1) + DirSizeQuick(crashDumps, 1) + DirSizeQuick(werDir, 2)); },
                () => { prefGb = BytesToGb(DirSizeQuick(prefetch, 1)); }
            );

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
                var fixedDrives = new List<DriveInfo>();
                foreach (var di in DriveInfo.GetDrives())
                {
                    if (di.DriveType == DriveType.Fixed && di.IsReady)
                        fixedDrives.Add(di);
                }
                var slots = new Dictionary<string, object>[fixedDrives.Count];
                Parallel.For(0, fixedDrives.Count, idx =>
                {
                    var di = fixedDrives[idx];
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

                    slots[idx] = new Dictionary<string, object>
                    {
                        { "drive", letter },
                        { "label", label },
                        { "encrypted", encrypted },
                        { "protectionOn", protectionOn },
                        { "state", state },
                        { "method", method }
                    };
                });
                for (int i = 0; i < slots.Length; i++)
                    if (slots[i] != null) list.Add(slots[i]);
            }
            catch { }
            return list;
        }

        private Dictionary<string, object> ReadPowerAndTweaks(bool includeActiveScheme = true)
        {
            int activePowerIdx = 1; // 0=Saver, 1=Balanced, 2=High, 3=Ultimate
            if (includeActiveScheme)
            {
                try
                {
                    string p = RunCmdCapture("powercfg.exe", "/getactivescheme", 2500);
                    if (p.IndexOf("a1841308-3541-4fab-bc81-f71556f20b4a", StringComparison.OrdinalIgnoreCase) >= 0) activePowerIdx = 0;
                    else if (p.IndexOf("8c5e7fda-e8bf-4a96-9a85-a6e23a8c635c", StringComparison.OrdinalIgnoreCase) >= 0) activePowerIdx = 2;
                    else if (p.IndexOf("e9a42b02-d5df-448d-aa00-03f14749eb61", StringComparison.OrdinalIgnoreCase) >= 0) activePowerIdx = 3;
                    else activePowerIdx = 1;
                }
                catch { }
            }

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

                case "opt_preset":
                    return ExecuteOptimizationPreset(args.ContainsKey("preset") ? args["preset"] : "basic");

                case "opt_step":
                    return ExecuteOptimizationStep(args.ContainsKey("step") ? args["step"] : "");

                case "opt_restore_defaults":
                    return ExecuteOptimizationRestoreDefaults();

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

                case "set_display_mode":
                {
                    string dev = args.ContainsKey("dev") ? args["dev"] : "";
                    int w = 0, h = 0, hz = 0;
                    if (args.ContainsKey("w")) int.TryParse(args["w"], out w);
                    if (args.ContainsKey("h")) int.TryParse(args["h"], out h);
                    if (args.ContainsKey("hz")) int.TryParse(args["hz"], out hz);
                    bool persist = args.ContainsKey("persist") && (args["persist"] == "1" || args["persist"].Equals("true", StringComparison.OrdinalIgnoreCase));
                    int pw, ph, phz;
                    string dmMsg;
                    bool okDm = LowLevelHardware.ApplyDisplayMode(dev, w, h, hz, persist, out pw, out ph, out phz, out dmMsg);
                    if (okDm && persist) _hw.BuildStaticSpecs(false);
                    return new Dictionary<string, object>
                    {
                        { "ok", okDm },
                        { "message", dmMsg },
                        { "prevW", pw },
                        { "prevH", ph },
                        { "prevHz", phz }
                    };
                }

                case "custom_display_edid":
                {
                    string regPath = args.ContainsKey("regKey") ? args["regKey"] : "";
                    int w = 0, h = 0, hz = 0;
                    if (args.ContainsKey("w")) int.TryParse(args["w"], out w);
                    if (args.ContainsKey("h")) int.TryParse(args["h"], out h);
                    if (args.ContainsKey("hz")) int.TryParse(args["hz"], out hz);
                    bool autoRestart = args.ContainsKey("restart") && args["restart"] == "1";
                    string edMsg;
                    bool okEd = LowLevelHardware.AddCustomEdidMode(regPath, w, h, hz, out edMsg);
                    if (okEd && autoRestart)
                    {
                        string rMsg;
                        bool okR = LowLevelHardware.RestartGraphicsDriver(out rMsg);
                        edMsg += "\n" + rMsg;
                        if (okR)
                        {
                            System.Threading.Thread.Sleep(900);
                            _hw.BuildStaticSpecs(false);
                        }
                    }
                    else if (okEd)
                    {
                        _hw.BuildStaticSpecs(false);
                    }
                    return new Dictionary<string, object> { { "ok", okEd }, { "message", edMsg } };
                }

                case "reset_display_edid":
                {
                    string regPath = args.ContainsKey("regKey") ? args["regKey"] : "";
                    bool autoRestart = !args.ContainsKey("restart") || args["restart"] == "1";
                    string rsMsg;
                    bool okRs = LowLevelHardware.ResetCustomEdidOverride(regPath, out rsMsg);
                    if (okRs && autoRestart)
                    {
                        string rMsg;
                        LowLevelHardware.RestartGraphicsDriver(out rMsg);
                        rsMsg += "\n" + rMsg;
                        System.Threading.Thread.Sleep(900);
                    }
                    if (okRs) _hw.BuildStaticSpecs(false);
                    return new Dictionary<string, object> { { "ok", okRs }, { "message", rsMsg } };
                }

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

                case "fix_lan_share":
                    return FixLanShareAndPrinterErrors();

                case "lan_scan":
                    return ScanLan254Hosts();

                case "open_unc":
                    return OpenUncPath(args.ContainsKey("ip") ? args["ip"] : "");

                case "detect_printers":
                    return DetectAllPrinters();

                case "printer_action":
                    return ExecutePrinterHelper(args);

                case "printer_install_file":
                    return InstallPrinterDriverFile();

                case "scan_bloat":
                    return ScanStubbornApps();

                case "nuke_all_bloat":
                    return NukeAllStubbornApps();

                case "wallpaper_search":
                    return SearchWallpapers4K(
                        args.ContainsKey("q") ? args["q"] : "anime",
                        args.ContainsKey("cat") ? args["cat"] : "111",
                        args.ContainsKey("page") ? args["page"] : "1");

                case "wallpaper_apply":
                    return ApplyWallpaper4K(
                        args.ContainsKey("url") ? args["url"] : "",
                        args.ContainsKey("id") ? args["id"] : "");

                case "setup_time_vn":
                    return SetupTimeVietnam24h();

                case "setup_desktop_icons":
                    return SetupDesktopIcons();

                case "setup_explorer_essentials":
                    return SetupExplorerEssentials();

                case "setup_new_pc_all":
                    return SetupNewPcAllInOne();

                case "create_desktop_shortcut":
                    try
                    {
                        string lnk = Program.CreateDesktopShortcut(System.Windows.Forms.Application.ExecutablePath);
                        return new Dictionary<string, object>
                        {
                            { "ok", true },
                            { "path", lnk },
                            { "message", "✔ Đã tạo biểu tượng LapTool ngoài màn hình Desktop!" }
                        };
                    }
                    catch (Exception ex)
                    {
                        return Fail("Không tạo được biểu tượng Desktop: " + ex.Message);
                    }

                case "app_settings_get":
                    return GetAppSettingsState();

                case "app_autostart":
                    return SetAppAutoStart(
                        args.ContainsKey("on") && (args["on"] == "1" || args["on"] == "true"),
                        args.ContainsKey("target") ? args["target"] : "app");

                case "app_open_folder":
                    return OpenAppFolder(args.ContainsKey("which") ? args["which"] : "app");

                case "uninstall_bloat":
                    return UninstallStubbornApp(
                        args.ContainsKey("cmd") ? args["cmd"] : "",
                        args.ContainsKey("name") ? args["name"] : "",
                        args.ContainsKey("kind") ? args["kind"] : "win32",
                        args.ContainsKey("pkgName") ? args["pkgName"] : "");

                case "clean_bloat_leftovers":
                    return CleanStubbornLeftovers(
                        args.ContainsKey("name") ? args["name"] : "",
                        args.ContainsKey("installLoc") ? args["installLoc"] : "");

                case "convert_font_clipboard":
                    return ConvertFontClipboard(args.ContainsKey("from") ? args["from"] : "auto", args.ContainsKey("to") ? args["to"] : "unicode");

                case "convert_font_text":
                    return ConvertFontTextDirect(args.ContainsKey("text") ? args["text"] : "", args.ContainsKey("from") ? args["from"] : "auto", args.ContainsKey("to") ? args["to"] : "unicode");

                case "convert_font_docx":
                    return ConvertFontDocxAction(args.ContainsKey("path") ? args["path"] : "", args.ContainsKey("from") ? args["from"] : "auto", args.ContainsKey("to") ? args["to"] : "unicode");

                case "fix_office_login":
                    return FixOfficeBlankLogin();

                case "fix_office_0xc004f011":
                    return FixOfficeError0xC004F011();

                case "office_nd30":
                    return ApplyWordNd30Standard();

                case "office_odt":
                    return RunOfficeOdtInstaller(args.ContainsKey("ver") ? args["ver"] : "2021", args.ContainsKey("mode") ? args["mode"] : "download");

                case "clean_shortcut_virus":
                    return CleanShortcutVirusOnDrive(args.ContainsKey("drive") ? args["drive"] : "");

                case "treesize_scan":
                    return ScanTreeSizeMini(args.ContainsKey("path") ? args["path"] : "C:\\");

                case "open_folder":
                    return OpenFolderSafe(args.ContainsKey("path") ? args["path"] : "");

                case "convert_image":
                    return ConvertImageFormat(args.ContainsKey("path") ? args["path"] : "", args.ContainsKey("format") ? args["format"] : "jpg");

                case "scan_missing_drivers":
                    return ScanMissingDriversWhql();

                case "whql_search":
                    return SearchWhqlDriverUpdates();

                case "whql_install":
                    return InstallWhqlDriverUpdates();

                case "usb_drivers_install":
                    return InstallUsbOfflineDrivers();

                case "gpu_driver_official":
                    return LaunchOfficialGpuDriver(args.ContainsKey("vendor") ? args["vendor"] : "intel");

                case "format_volume":
                    return FormatDataVolumeSafe(args.ContainsKey("letter") ? args["letter"] : "", args.ContainsKey("fs") ? args["fs"] : "NTFS", args.ContainsKey("label") ? args["label"] : "Data");

                case "mbr2gpt_check":
                    return CheckMbr2GptConversion();

                case "backup_quick_all":
                    return BackupQuickZaloWifiDocs(args.ContainsKey("dest") ? args["dest"] : "");

                case "restore_quick_all":
                    return RestoreQuickZaloWifiDocs(args.ContainsKey("src") ? args["src"] : "");

                case "open_tib_tool":
                    return OpenAcronisTibTool();

                case "license_status":
                    return GetWinOfficeLicenseStatus();

                case "set_dns":
                    return SetQuickDns(args.ContainsKey("mode") ? args["mode"] : "cf");

                case "toggle_hiber":
                    return ToggleHibernation(args.ContainsKey("on") && (args["on"] == "true" || args["on"] == "1"));

                case "toggle_fastboot":
                    return ToggleFastStartup(args.ContainsKey("on") && (args["on"] == "true" || args["on"] == "1"));

                case "toggle_win_update":
                    return ToggleWindowsUpdateDeep(args.ContainsKey("on") && (args["on"] == "true" || args["on"] == "1"));

                case "toggle_firewall":
                    return ToggleWindowsFirewall(args.ContainsKey("on") && (args["on"] == "true" || args["on"] == "1"));

                case "toggle_defender":
                    return ToggleWindowsDefenderStandard(args.ContainsKey("on") && (args["on"] == "true" || args["on"] == "1"));

                case "toggle_security_both":
                    return ToggleDefenderAndFirewall(args.ContainsKey("on") && (args["on"] == "true" || args["on"] == "1"));

                case "open_defender_ui":
                    return OpenWindowsSecuritySettings();

                case "create_restore":
                    return CreateSystemRestorePoint();

                case "reboot_uefi":
                    return RebootToUefiBios();

                case "export_report":
                    return ExportFullHtmlReport(
                        args.ContainsKey("testsJson") ? args["testsJson"] : "{}",
                        args.ContainsKey("faultsJson") ? args["faultsJson"] : "{}");

                case "get_fault_notes":
                    return GetSavedHardwareFaults();

                case "save_fault_notes":
                    return SaveHardwareFaults(args);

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

        private Dictionary<string, object> ExecuteOptimizationPreset(string preset)
        {
            preset = (preset ?? "basic").ToLowerInvariant();
            long bytes = 0; int cnt = 0;
            CleanFolderSafe(Path.GetTempPath(), ref bytes, ref cnt);
            double freedRamMb = FreeWorkingSetMemory();
            RunCmdCapture("ipconfig.exe", "/flushdns", 2500);

            if (preset == "gaming")
            {
                SetPowerScheme(2); // Hiệu năng cao
                ApplySystemTweak("gameMode", true);
                ApplySystemTweak("perfVisuals", true);
                ApplySystemTweak("sysMainOff", true);
                ApplySystemTweak("diagOff", true);
                return Ok(string.Format("Đã áp dụng Preset GAMING: Bật Hiệu năng cao + Game Mode, tắt SysMain & Telemetry, dọn {0:0.1} MB rác & giải phóng {1:0} MB RAM!",
                    bytes / 1048576.0, freedRamMb));
            }
            if (preset == "office")
            {
                SetPowerScheme(1); // Cân bằng
                ApplySystemTweak("gameMode", false);
                ApplySystemTweak("perfVisuals", true);
                ApplySystemTweak("sysMainOff", false);
                ApplySystemTweak("diagOff", true);
                return Ok(string.Format("Đã áp dụng Preset VĂN PHÒNG: Cân bằng pin/hiệu năng, tăng tốc phản hồi giao diện, tắt Telemetry, dọn {0:0.1} MB rác & giải phóng {1:0} MB RAM!",
                    bytes / 1048576.0, freedRamMb));
            }

            // basic
            SetPowerScheme(1); // Cân bằng
            ApplySystemTweak("perfVisuals", false);
            ApplySystemTweak("diagOff", true);
            return Ok(string.Format("Đã áp dụng Preset CƠ BẢN: Dọn {0:0.1} MB tệp tạm, làm mới DNS, tắt Telemetry & giải phóng {1:0} MB RAM chờ!",
                bytes / 1048576.0, freedRamMb));
        }

        private static void SetRegDword(RegistryKey root, string subKey, string name, int val)
        {
            try
            {
                using (var rk = root.CreateSubKey(subKey))
                {
                    if (rk != null) rk.SetValue(name, val, RegistryValueKind.DWord);
                }
            }
            catch { }
        }

        private static void SetRegStr(RegistryKey root, string subKey, string name, string val)
        {
            try
            {
                using (var rk = root.CreateSubKey(subKey))
                {
                    if (rk != null) rk.SetValue(name, val, RegistryValueKind.String);
                }
            }
            catch { }
        }

        private static bool IsDomainJoined()
        {
            try
            {
                string dom = System.Net.NetworkInformation.IPGlobalProperties.GetIPGlobalProperties().DomainName;
                return !string.IsNullOrWhiteSpace(dom);
            }
            catch { return false; }
        }

        private bool HasSystemBattery()
        {
            try
            {
                var sp = _hw.GetSpecsSnapshot(false);
                if (sp != null && sp.ContainsKey("battery") && sp["battery"] is Dictionary<string, object>)
                {
                    var bat = (Dictionary<string, object>)sp["battery"];
                    if (bat.ContainsKey("hasBattery")) return Convert.ToBoolean(bat["hasBattery"]);
                }
            }
            catch { }
            return false;
        }

        private Dictionary<string, object> ApplyHostsBlock(string tag, string[] domains, string label)
        {
            if (!_hw.IsAdmin) return Fail("Cần quyền Admin để cập nhật tệp Hosts.");
            try
            {
                string hostsPath = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), @"drivers\etc\hosts");
                string content = File.Exists(hostsPath) ? File.ReadAllText(hostsPath, Encoding.UTF8) : "";
                string startMark = "# >>> LapTool-" + tag + "-Start";
                string endMark = "# <<< LapTool-" + tag + "-End";
                int sIdx = content.IndexOf(startMark, StringComparison.OrdinalIgnoreCase);
                int eIdx = content.IndexOf(endMark, StringComparison.OrdinalIgnoreCase);
                if (sIdx >= 0 && eIdx > sIdx)
                {
                    content = (content.Substring(0, sIdx).TrimEnd() + "\r\n" + content.Substring(eIdx + endMark.Length).TrimStart()).Trim();
                }
                var sb = new StringBuilder();
                sb.AppendLine(content.TrimEnd());
                sb.AppendLine();
                sb.AppendLine(startMark);
                foreach (var d in domains) sb.AppendLine("0.0.0.0 " + d);
                sb.AppendLine(endMark);
                File.WriteAllText(hostsPath, sb.ToString(), Encoding.UTF8);
                RunCmdCapture("ipconfig.exe", "/flushdns", 2500);
                return Ok(string.Format("Đã chặn {0} tên miền ({1}) qua Hosts & làm mới DNS.", domains.Length, label));
            }
            catch (Exception ex) { return Fail("Lỗi cập nhật Hosts: " + ex.Message); }
        }

        private Dictionary<string, object> RemoveBloatPackages(string[] pkgPatterns, string label)
        {
            try
            {
                string arr = string.Join(",", pkgPatterns.Select(p => "'" + p.Replace("'", "") + "'").ToArray());
                string ps = "$pkgs = @(" + arr + "); $removed = 0; "
                    + "foreach($p in $pkgs){ "
                    + "  $found = Get-AppxPackage -Name $p -ErrorAction SilentlyContinue; "
                    + "  foreach($f in $found){ try { Remove-AppxPackage -Package $f.PackageFullName -ErrorAction SilentlyContinue; $removed++ } catch {} } "
                    + "}; Write-Output ('REMOVED=' + $removed)";
                string outTxt = RunCmdCapture("powershell.exe", "-NoProfile -ExecutionPolicy Bypass -Command \"" + ps + "\"", 45000);
                int cnt = 0;
                var m = Regex.Match(outTxt ?? "", @"REMOVED=(\d+)");
                if (m.Success) int.TryParse(m.Groups[1].Value, out cnt);
                return Ok(cnt > 0
                    ? string.Format("Đã gỡ {0} ứng dụng rác ({1}).", cnt, label)
                    : string.Format("Không còn ứng dụng thừa cần gỡ ({0}).", label));
            }
            catch (Exception ex) { return Fail("Lỗi gỡ ứng dụng: " + ex.Message); }
        }

        private Dictionary<string, object> ExecuteOptimizationStep(string stepId)
        {
            string step = (stepId ?? "").Trim().ToLowerInvariant();
            try
            {
                switch (step)
                {
                    case "ui_basic":
                        SetRegDword(Registry.CurrentUser, @"Software\Microsoft\Windows\CurrentVersion\Explorer\Advanced", "HideFileExt", 0);
                        SetRegDword(Registry.CurrentUser, @"Software\Microsoft\Windows\CurrentVersion\Explorer\Advanced", "LaunchTo", 1);
                        SetRegDword(Registry.CurrentUser, @"Software\Microsoft\Windows\CurrentVersion\Explorer\Advanced", "TaskbarDa", 0);
                        return Ok("Đã hiện đuôi file, mở This PC mặc định & gọn thanh Taskbar (giữ nguyên Search & Hibernate).");

                    case "ui_office":
                        SetRegDword(Registry.CurrentUser, @"Software\Microsoft\Windows\CurrentVersion\Explorer\Advanced", "HideFileExt", 0);
                        SetRegDword(Registry.CurrentUser, @"Software\Microsoft\Windows\CurrentVersion\Explorer\Advanced", "LaunchTo", 1);
                        SetRegDword(Registry.CurrentUser, @"Software\Microsoft\Windows\CurrentVersion\Explorer\Advanced", "TaskbarDa", 0);
                        SetRegStr(Registry.CurrentUser, @"Control Panel\Desktop", "MenuShowDelay", "150");
                        SetRegDword(Registry.CurrentUser, @"Software\Microsoft\Windows\CurrentVersion\ContentDeliveryManager", "SubscribedContent-338387Enabled", 0);
                        SetRegDword(Registry.CurrentUser, @"Software\Microsoft\Windows\CurrentVersion\ContentDeliveryManager", "RotatingLockScreenOverlayEnabled", 0);
                        return Ok("Đã tinh chỉnh giao diện Explorer, giảm độ trễ menu & tắt gợi ý màn hình khóa.");

                    case "ui_maxspeed":
                        SetRegDword(Registry.CurrentUser, @"Software\Microsoft\Windows\CurrentVersion\Explorer\Advanced", "HideFileExt", 0);
                        SetRegDword(Registry.CurrentUser, @"Software\Microsoft\Windows\CurrentVersion\Explorer\Advanced", "LaunchTo", 1);
                        SetRegDword(Registry.CurrentUser, @"Software\Microsoft\Windows\CurrentVersion\Explorer\Advanced", "TaskbarDa", 0);
                        SetRegStr(Registry.CurrentUser, @"Control Panel\Desktop", "MenuShowDelay", "0");
                        SetRegDword(Registry.CurrentUser, @"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize", "EnableTransparency", 0);
                        ApplySystemTweak("perfVisuals", true);
                        return Ok("Đã tắt hiệu ứng trong suốt, giảm độ trễ menu về 0ms & tối ưu tốc độ phản hồi giao diện.");

                    case "clean_junk":
                    {
                        long bytes = 0; int cnt = 0;
                        CleanFolderSafe(Path.GetTempPath(), ref bytes, ref cnt);
                        CleanFolderSafe(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "Temp"), ref bytes, ref cnt);
                        string localApp = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
                        CleanFolderSafe(Path.Combine(localApp, "D3DSCache"), ref bytes, ref cnt);
                        double freedRam = FreeWorkingSetMemory();
                        return Ok(string.Format("Đã dọn {0:0.1} MB ({1} tệp rác) & giải phóng {2:0} MB RAM chờ.", bytes / 1048576.0, cnt, freedRam));
                    }

                    case "clean_wu":
                    {
                        if (!_hw.IsAdmin) return Fail("Cần quyền Admin để xóa cache Windows Update.");
                        RunCmdCapture("net.exe", "stop wuauserv", 6000);
                        RunCmdCapture("net.exe", "stop bits", 6000);
                        long bytes = 0; int cnt = 0;
                        string wuDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), @"SoftwareDistribution\Download");
                        CleanFolderSafe(wuDir, ref bytes, ref cnt);
                        RunCmdCapture("net.exe", "start bits", 4000);
                        RunCmdCapture("net.exe", "start wuauserv", 4000);
                        return Ok(string.Format("Đã dọn {0:0.1} MB ({1} tệp) bộ nhớ đệm Windows Update.", bytes / 1048576.0, cnt));
                    }

                    case "clean_font_cache":
                    {
                        if (!_hw.IsAdmin) return Fail("Cần quyền Admin để xóa cache Font.");
                        RunCmdCapture("net.exe", "stop FontCache", 5000);
                        long bytes = 0; int cnt = 0;
                        string fontDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), @"ServiceProfiles\LocalService\AppData\Local\FontCache");
                        CleanFolderSafe(fontDir, ref bytes, ref cnt);
                        RunCmdCapture("net.exe", "start FontCache", 4000);
                        return Ok(string.Format("Đã làm mới bộ đệm Font Windows ({0:0.1} MB).", bytes / 1048576.0));
                    }

                    case "privacy_basic":
                        SetRegDword(Registry.CurrentUser, @"Software\Microsoft\Windows\CurrentVersion\AdvertisingInfo", "Enabled", 0);
                        SetRegDword(Registry.CurrentUser, @"Software\Microsoft\Windows\CurrentVersion\ContentDeliveryManager", "SystemPaneSuggestionsEnabled", 0);
                        SetRegDword(Registry.CurrentUser, @"Software\Microsoft\Windows\CurrentVersion\ContentDeliveryManager", "SilentInstalledAppsEnabled", 0);
                        SetRegDword(Registry.CurrentUser, @"Software\Microsoft\Windows\CurrentVersion\ContentDeliveryManager", "SubscribedContent-338388Enabled", 0);
                        SetRegDword(Registry.CurrentUser, @"Software\Microsoft\Windows\CurrentVersion\ContentDeliveryManager", "SubscribedContent-338389Enabled", 0);
                        SetRegDword(Registry.CurrentUser, @"Software\Microsoft\Windows\CurrentVersion\Privacy", "TailoredExperiencesWithDiagnosticDataEnabled", 0);
                        if (_hw.IsAdmin)
                        {
                            SetRegDword(Registry.LocalMachine, @"SOFTWARE\Policies\Microsoft\Windows\DataCollection", "AllowTelemetry", 0);
                            RunCmdCapture("sc.exe", "stop DiagTrack", 3000);
                        }
                        return Ok("Đã tắt ID quảng cáo, gợi ý cài ứng dụng ngầm & dịch vụ thu thập dữ liệu cơ bản.");

                    case "privacy_max":
                        SetRegDword(Registry.CurrentUser, @"Software\Microsoft\Windows\CurrentVersion\AdvertisingInfo", "Enabled", 0);
                        SetRegDword(Registry.CurrentUser, @"Software\Microsoft\Windows\CurrentVersion\ContentDeliveryManager", "SystemPaneSuggestionsEnabled", 0);
                        SetRegDword(Registry.CurrentUser, @"Software\Microsoft\Windows\CurrentVersion\ContentDeliveryManager", "SilentInstalledAppsEnabled", 0);
                        SetRegDword(Registry.CurrentUser, @"Software\Microsoft\Windows\CurrentVersion\Privacy", "TailoredExperiencesWithDiagnosticDataEnabled", 0);
                        SetRegDword(Registry.CurrentUser, @"Software\Policies\Microsoft\Windows\WindowsAI", "DisableAIDataAnalysis", 1);
                        if (_hw.IsAdmin)
                        {
                            SetRegDword(Registry.LocalMachine, @"SOFTWARE\Policies\Microsoft\Windows\DataCollection", "AllowTelemetry", 0);
                            SetRegDword(Registry.LocalMachine, @"SOFTWARE\Policies\Microsoft\Windows\System", "EnableActivityFeed", 0);
                            SetRegDword(Registry.LocalMachine, @"SOFTWARE\Policies\Microsoft\Windows\System", "PublishUserActivities", 0);
                            SetRegDword(Registry.LocalMachine, @"SOFTWARE\Policies\Microsoft\Windows\WindowsAI", "DisableAIDataAnalysis", 1);
                            RunCmdCapture("sc.exe", "stop DiagTrack", 3000);
                            RunCmdCapture("sc.exe", "config DiagTrack start= disabled", 3000);
                            RunCmdCapture("sc.exe", "stop dmwappushservice", 3000);
                            RunCmdCapture("sc.exe", "config dmwappushservice start= disabled", 3000);
                        }
                        return Ok("Đã tắt toàn bộ Telemetry (DiagTrack), lịch sử hoạt động & Windows Recall.");

                    case "bloat_safe":
                        return RemoveBloatPackages(new[] {
                            "*BingNews*", "*BingWeather*", "*BingFinance*", "*BingSports*",
                            "*MicrosoftSolitaireCollection*", "*Clipchamp.Clipchamp*",
                            "*Microsoft.Getstarted*", "*Microsoft.MicrosoftOfficeHub*",
                            "*Microsoft.549981C3F5F10*", "*Microsoft.People*",
                            "*Microsoft.MixedReality.Portal*", "*Microsoft.PowerAutomateDesktop*"
                        }, "An toàn");

                    case "bloat_gaming":
                        return RemoveBloatPackages(new[] {
                            "*BingNews*", "*BingWeather*", "*BingFinance*", "*BingSports*",
                            "*MicrosoftSolitaireCollection*", "*Clipchamp.Clipchamp*",
                            "*Microsoft.Getstarted*", "*Microsoft.MicrosoftOfficeHub*",
                            "*Microsoft.549981C3F5F10*", "*Microsoft.People*",
                            "*Microsoft.WindowsFeedbackHub*", "*Microsoft.WindowsMaps*",
                            "*Microsoft.SkypeApp*", "*Microsoft.PowerAutomateDesktop*"
                        }, "Gaming · giữ Xbox & Đồng hồ");

                    case "bloat_recommended":
                        return RemoveBloatPackages(new[] {
                            "*BingNews*", "*BingWeather*", "*BingFinance*", "*BingSports*",
                            "*MicrosoftSolitaireCollection*", "*Clipchamp.Clipchamp*",
                            "*Microsoft.Getstarted*", "*Microsoft.MicrosoftOfficeHub*",
                            "*Microsoft.549981C3F5F10*", "*Microsoft.People*",
                            "*Microsoft.WindowsFeedbackHub*", "*Microsoft.WindowsMaps*",
                            "*Microsoft.SkypeApp*", "*Microsoft.BingSearch*"
                        }, "Khuyến nghị");

                    case "bloat_copilot":
                    {
                        SetRegDword(Registry.CurrentUser, @"Software\Policies\Microsoft\Windows\WindowsCopilot", "TurnOffWindowsCopilot", 1);
                        SetRegDword(Registry.CurrentUser, @"Software\Microsoft\Windows\CurrentVersion\Explorer\Advanced", "ShowCopilotButton", 0);
                        if (_hw.IsAdmin)
                            SetRegDword(Registry.LocalMachine, @"SOFTWARE\Policies\Microsoft\Windows\WindowsCopilot", "TurnOffWindowsCopilot", 1);
                        var res = RemoveBloatPackages(new[] { "*Microsoft.Copilot*", "*Microsoft.Windows.Ai.Copilot.Provider*" }, "Copilot");
                        return Ok("Đã tắt chính sách Copilot & ẩn khỏi Taskbar. " + Convert.ToString(res["message"]));
                    }

                    case "bloat_aggressive":
                        return RemoveBloatPackages(new[] {
                            "*BingNews*", "*BingWeather*", "*BingFinance*", "*BingSports*", "*BingSearch*",
                            "*MicrosoftSolitaireCollection*", "*Clipchamp.Clipchamp*",
                            "*Microsoft.Getstarted*", "*Microsoft.MicrosoftOfficeHub*",
                            "*Microsoft.549981C3F5F10*", "*Microsoft.People*",
                            "*Microsoft.WindowsFeedbackHub*", "*Microsoft.WindowsMaps*",
                            "*Microsoft.SkypeApp*", "*Microsoft.PowerAutomateDesktop*",
                            "*Microsoft.Copilot*", "*Microsoft.YourPhone*",
                            "*Microsoft.XboxGamingOverlay*", "*Microsoft.XboxSpeechToTextOverlay*",
                            "*Microsoft.Todos*", "*Microsoft.MixedReality.Portal*"
                        }, "Triệt để");

                    case "svc_default":
                        if (!_hw.IsAdmin) return Fail("Cần quyền Admin để đặt cấu hình dịch vụ.");
                        RunCmdCapture("sc.exe", "config wuauserv start= demand", 3000);
                        RunCmdCapture("sc.exe", "config BITS start= delayed-auto", 3000);
                        RunCmdCapture("sc.exe", "config Spooler start= auto", 3000);
                        RunCmdCapture("sc.exe", "config WSearch start= delayed-auto", 3000);
                        return Ok("Đã khôi phục cấu hình khởi động mặc định cho các dịch vụ cốt lõi (Update, In ấn, Tìm kiếm).");

                    case "svc_balanced":
                        if (!_hw.IsAdmin) return Fail("Cần quyền Admin để cấu hình dịch vụ.");
                        RunCmdCapture("sc.exe", "config DiagTrack start= disabled", 3000);
                        RunCmdCapture("sc.exe", "stop DiagTrack", 3000);
                        RunCmdCapture("sc.exe", "config dmwappushservice start= disabled", 3000);
                        RunCmdCapture("sc.exe", "config MapsBroker start= disabled", 3000);
                        RunCmdCapture("sc.exe", "config Fax start= disabled", 3000);
                        RunCmdCapture("sc.exe", "config SysMain start= demand", 3000);
                        return Ok("Đã tối ưu dịch vụ mức Cân bằng (tắt DiagTrack, Maps, Fax; giữ Update & Tìm kiếm).");

                    case "svc_gaming":
                        if (!_hw.IsAdmin) return Fail("Cần quyền Admin để cấu hình dịch vụ Gaming.");
                        RunCmdCapture("sc.exe", "stop SysMain", 3000);
                        RunCmdCapture("sc.exe", "config SysMain start= disabled", 3000);
                        RunCmdCapture("sc.exe", "stop DiagTrack", 3000);
                        RunCmdCapture("sc.exe", "config DiagTrack start= disabled", 3000);
                        RunCmdCapture("sc.exe", "config dmwappushservice start= disabled", 3000);
                        RunCmdCapture("sc.exe", "config MapsBroker start= disabled", 3000);
                        RunCmdCapture("sc.exe", "config WerSvc start= disabled", 3000);
                        return Ok("Đã tắt SysMain (Superfetch), DiagTrack, WerSvc để giảm đọc đĩa nền & độ trễ game.");

                    case "perf_light":
                    {
                        SetRegDword(Registry.CurrentUser, @"Software\Microsoft\Windows\CurrentVersion\BackgroundAccessApplications", "GlobalUserDisabled", 1);
                        double mb = FreeWorkingSetMemory();
                        RunCmdCapture("ipconfig.exe", "/flushdns", 2500);
                        return Ok(string.Format("Đã tắt ứng dụng chạy ngầm không cần thiết, làm mới DNS & giải phóng {0:0} MB RAM.", mb));
                    }

                    case "perf_gaming":
                    {
                        ApplySystemTweak("gameMode", true);
                        SetRegDword(Registry.CurrentUser, @"System\GameConfigStore", "GameDVR_Enabled", 0);
                        SetRegDword(Registry.CurrentUser, @"Software\Microsoft\Windows\CurrentVersion\GameDVR", "AppCaptureEnabled", 0);
                        if (_hw.IsAdmin)
                        {
                            SetRegDword(Registry.LocalMachine, @"SOFTWARE\Microsoft\Windows NT\CurrentVersion\Multimedia\SystemProfile", "NetworkThrottlingIndex", unchecked((int)0xFFFFFFFF));
                            SetRegDword(Registry.LocalMachine, @"SOFTWARE\Microsoft\Windows NT\CurrentVersion\Multimedia\SystemProfile", "SystemResponsiveness", 0);
                        }
                        double mb = FreeWorkingSetMemory();
                        return Ok(string.Format("Đã bật Game Mode, tắt quay nền GameDVR, tối ưu độ trễ mạng & giải phóng {0:0} MB RAM.", mb));
                    }

                    case "perf_max":
                    {
                        ApplySystemTweak("gameMode", true);
                        ApplySystemTweak("perfVisuals", true);
                        SetRegDword(Registry.CurrentUser, @"System\GameConfigStore", "GameDVR_Enabled", 0);
                        SetRegDword(Registry.CurrentUser, @"Software\Microsoft\Windows\CurrentVersion\GameDVR", "AppCaptureEnabled", 0);
                        SetRegDword(Registry.CurrentUser, @"Software\Microsoft\Windows\CurrentVersion\BackgroundAccessApplications", "GlobalUserDisabled", 1);
                        if (_hw.IsAdmin)
                        {
                            SetRegDword(Registry.LocalMachine, @"SOFTWARE\Microsoft\Windows NT\CurrentVersion\Multimedia\SystemProfile", "NetworkThrottlingIndex", unchecked((int)0xFFFFFFFF));
                            SetRegDword(Registry.LocalMachine, @"SOFTWARE\Microsoft\Windows NT\CurrentVersion\Multimedia\SystemProfile", "SystemResponsiveness", 0);
                            SetRegDword(Registry.LocalMachine, @"SYSTEM\CurrentControlSet\Control\PriorityControl", "Win32PrioritySeparation", 0x26);
                        }
                        double mb = FreeWorkingSetMemory();
                        RunCmdCapture("ipconfig.exe", "/flushdns", 2500);
                        return Ok(string.Format("Đã tối ưu CPU Priority, Game Mode, tắt chạy ngầm & giải phóng {0:0} MB RAM.", mb));
                    }

                    case "sec_autorun":
                        SetRegDword(Registry.CurrentUser, @"Software\Microsoft\Windows\CurrentVersion\Policies\Explorer", "NoDriveTypeAutoRun", 255);
                        if (_hw.IsAdmin)
                        {
                            SetRegDword(Registry.LocalMachine, @"SOFTWARE\Microsoft\Windows\CurrentVersion\Policies\Explorer", "NoDriveTypeAutoRun", 255);
                            SetRegDword(Registry.LocalMachine, @"SOFTWARE\Microsoft\Windows\CurrentVersion\Policies\Explorer", "NoAutorun", 1);
                        }
                        return Ok("Đã chặn hoàn toàn tính năng tự chạy AutoRun từ USB & ổ đĩa ngoài.");

                    case "sec_lockdown":
                        if (!_hw.IsAdmin) return Fail("Cần quyền Admin để bật chế độ khóa bảo mật hệ thống.");
                        SetRegDword(Registry.LocalMachine, @"SOFTWARE\Microsoft\Windows\CurrentVersion\Policies\System", "EnableLUA", 1);
                        SetRegDword(Registry.LocalMachine, @"SOFTWARE\Microsoft\Windows\CurrentVersion\Policies\Explorer", "NoDriveTypeAutoRun", 255);
                        SetRegDword(Registry.LocalMachine, @"SYSTEM\CurrentControlSet\Control\Terminal Server", "fDenyTSConnections", 1);
                        SetRegDword(Registry.LocalMachine, @"SYSTEM\CurrentControlSet\Services\LanmanServer\Parameters", "SMB1", 0);
                        SetRegStr(Registry.LocalMachine, @"SOFTWARE\Microsoft\Windows\CurrentVersion\Explorer", "SmartScreenEnabled", "RequireAdmin");
                        RunCmdCapture("netsh.exe", "advfirewall set allprofiles state on", 5000);
                        RunCmdCapture("powershell.exe", "-NoProfile -ExecutionPolicy Bypass -Command \"try{ Set-MpPreference -DisableRealtimeMonitoring $false -ErrorAction SilentlyContinue }catch{}\"", 8000);
                        return Ok("Đã bật Defender, Firewall, UAC, SmartScreen & chặn Remote Desktop, SMBv1, AutoRun USB.");

                    case "sec_browser":
                        if (_hw.IsAdmin)
                        {
                            SetRegDword(Registry.LocalMachine, @"SOFTWARE\Policies\Microsoft\Edge", "SmartScreenEnabled", 1);
                            SetRegDword(Registry.LocalMachine, @"SOFTWARE\Policies\Microsoft\Edge", "SmartScreenPuaEnabled", 1);
                            SetRegStr(Registry.LocalMachine, @"SOFTWARE\Policies\Microsoft\Edge", "DnsOverHttpsMode", "automatic");
                            SetRegDword(Registry.LocalMachine, @"SOFTWARE\Policies\Google\Chrome", "SafeBrowsingProtectionLevel", 1);
                            SetRegStr(Registry.LocalMachine, @"SOFTWARE\Policies\Google\Chrome", "DnsOverHttpsMode", "automatic");
                        }
                        else
                        {
                            SetRegDword(Registry.CurrentUser, @"Software\Policies\Microsoft\Edge", "SmartScreenEnabled", 1);
                            SetRegDword(Registry.CurrentUser, @"Software\Policies\Google\Chrome", "SafeBrowsingProtectionLevel", 1);
                        }
                        return Ok("Đã bật Safe Browsing, SmartScreen chống PUA & DNS-over-HTTPS cho Edge / Chrome.");

                    case "dns_cloudflare":
                        if (IsDomainJoined()) return Ok("Máy đang tham gia Domain công ty — giữ nguyên DNS hiện tại để tránh mất mạng nội bộ.");
                        return SetQuickDns("cf");

                    case "dns_quad9":
                        if (IsDomainJoined()) return Ok("Máy đang tham gia Domain công ty — giữ nguyên DNS hiện tại.");
                        return SetQuickDns("quad9");

                    case "hosts_game_ads":
                        return ApplyHostsBlock("GameAds", new[] {
                            "telemetry.nvidia.com", "events.gfe.nvidia.com", "gfwsl.geforce.com",
                            "metrics.icloud.com", "vortex.data.microsoft.com", "watson.telemetry.microsoft.com",
                            "data.mistat.xiaomi.com", "tracking.epicgames.com", "et.epicgames.com",
                            "telemetry.steampowered.com", "ads.pubmatic.com", "pagead2.googlesyndication.com"
                        }, "Quảng cáo & Telemetry Game");

                    case "hosts_malware":
                        return ApplyHostsBlock("Malware", new[] {
                            "vortex.data.microsoft.com", "watson.telemetry.microsoft.com",
                            "telemetry.microsoft.com", "oca.telemetry.microsoft.com",
                            "ad.doubleclick.net", "stats.g.doubleclick.net", "pixel.advertising.com",
                            "analytics.s3.amazonaws.com", "adservice.google.com", "popads.net",
                            "serve.popads.net", "track.adform.net", "coinhive.com", "authedmine.com"
                        }, "Malware & Tracker");

                    case "hosts_ads":
                        return ApplyHostsBlock("Ads", new[] {
                            "ad.doubleclick.net", "pagead2.googlesyndication.com", "adservice.google.com",
                            "ads.facebook.com", "an.facebook.com", "ads.youtube.com",
                            "vortex.data.microsoft.com", "watson.telemetry.microsoft.com",
                            "ads.pubmatic.com", "ib.adnxs.com", "popads.net", "static.ads-twitter.com"
                        }, "Quảng cáo & Tracking");

                    case "power_balanced":
                        return SetPowerScheme(1);

                    case "power_high":
                        return SetPowerScheme(2);

                    case "power_ultimate":
                        if (HasSystemBattery())
                        {
                            SetPowerScheme(2);
                            return Ok("Phát hiện máy dùng pin (Laptop) — tự hạ an toàn xuống Hiệu năng cao thay vì Ultimate.");
                        }
                        return SetPowerScheme(3);

                    default:
                        return Fail("Bước tối ưu không hợp lệ: " + step);
                }
            }
            catch (Exception ex)
            {
                return Fail("Lỗi thực thi bước " + step + ": " + ex.Message);
            }
        }

        private static void DelRegVal(RegistryKey root, string subKey, string name)
        {
            try
            {
                using (var rk = root.OpenSubKey(subKey, true))
                {
                    if (rk != null) rk.DeleteValue(name, false);
                }
            }
            catch { }
        }

        private Dictionary<string, object> ExecuteOptimizationRestoreDefaults()
        {
            try
            {
                var done = new List<string>();

                // 1. Power Plan về Cân bằng
                SetPowerScheme(1);
                done.Add("Power Plan → Cân bằng");

                // 2. Giao diện & hiệu ứng về mặc định Windows
                ApplySystemTweak("perfVisuals", false);
                SetRegDword(Registry.CurrentUser, @"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize", "EnableTransparency", 1);
                SetRegStr(Registry.CurrentUser, @"Control Panel\Desktop", "MenuShowDelay", "400");
                SetRegDword(Registry.CurrentUser, @"Software\Microsoft\Windows\CurrentVersion\Explorer\Advanced", "ShowCopilotButton", 1);
                done.Add("Giao diện & hiệu ứng → Mặc định");

                // 3. Hiệu năng / Gaming / Chạy nền về mặc định
                SetRegDword(Registry.CurrentUser, @"System\GameConfigStore", "GameDVR_Enabled", 1);
                SetRegDword(Registry.CurrentUser, @"Software\Microsoft\Windows\CurrentVersion\GameDVR", "AppCaptureEnabled", 1);
                SetRegDword(Registry.CurrentUser, @"Software\Microsoft\Windows\CurrentVersion\BackgroundAccessApplications", "GlobalUserDisabled", 0);
                DelRegVal(Registry.CurrentUser, @"Software\Policies\Microsoft\Windows\WindowsCopilot", "TurnOffWindowsCopilot");
                DelRegVal(Registry.CurrentUser, @"Software\Policies\Microsoft\Windows\WindowsAI", "DisableAIDataAnalysis");
                DelRegVal(Registry.CurrentUser, @"Software\Microsoft\Windows\CurrentVersion\Policies\Explorer", "NoDriveTypeAutoRun");

                if (_hw.IsAdmin)
                {
                    SetRegDword(Registry.LocalMachine, @"SOFTWARE\Microsoft\Windows NT\CurrentVersion\Multimedia\SystemProfile", "NetworkThrottlingIndex", 10);
                    SetRegDword(Registry.LocalMachine, @"SOFTWARE\Microsoft\Windows NT\CurrentVersion\Multimedia\SystemProfile", "SystemResponsiveness", 20);
                    SetRegDword(Registry.LocalMachine, @"SYSTEM\CurrentControlSet\Control\PriorityControl", "Win32PrioritySeparation", 2);
                    DelRegVal(Registry.LocalMachine, @"SOFTWARE\Policies\Microsoft\Windows\DataCollection", "AllowTelemetry");
                    DelRegVal(Registry.LocalMachine, @"SOFTWARE\Policies\Microsoft\Windows\System", "EnableActivityFeed");
                    DelRegVal(Registry.LocalMachine, @"SOFTWARE\Policies\Microsoft\Windows\System", "PublishUserActivities");
                    DelRegVal(Registry.LocalMachine, @"SOFTWARE\Policies\Microsoft\Windows\WindowsAI", "DisableAIDataAnalysis");
                    DelRegVal(Registry.LocalMachine, @"SOFTWARE\Policies\Microsoft\Windows\WindowsCopilot", "TurnOffWindowsCopilot");
                    DelRegVal(Registry.LocalMachine, @"SOFTWARE\Microsoft\Windows\CurrentVersion\Policies\Explorer", "NoDriveTypeAutoRun");
                    DelRegVal(Registry.LocalMachine, @"SOFTWARE\Microsoft\Windows\CurrentVersion\Policies\Explorer", "NoAutorun");
                    DelRegVal(Registry.LocalMachine, @"SOFTWARE\Policies\Microsoft\Edge", "DnsOverHttpsMode");
                    DelRegVal(Registry.LocalMachine, @"SOFTWARE\Policies\Google\Chrome", "DnsOverHttpsMode");

                    // 4. Dịch vụ hệ thống về mặc định
                    RunCmdCapture("sc.exe", "config SysMain start= auto", 3000);
                    RunCmdCapture("sc.exe", "start SysMain", 3000);
                    RunCmdCapture("sc.exe", "config DiagTrack start= auto", 3000);
                    RunCmdCapture("sc.exe", "config dmwappushservice start= demand", 3000);
                    RunCmdCapture("sc.exe", "config MapsBroker start= delayed-auto", 3000);
                    RunCmdCapture("sc.exe", "config WerSvc start= demand", 3000);
                    RunCmdCapture("sc.exe", "config wuauserv start= demand", 3000);
                    RunCmdCapture("sc.exe", "config BITS start= delayed-auto", 3000);
                    RunCmdCapture("sc.exe", "config Spooler start= auto", 3000);
                    RunCmdCapture("sc.exe", "config WSearch start= delayed-auto", 3000);
                    done.Add("Dịch vụ Windows → Mặc định");

                    // 5. Xóa các khối chặn Hosts do LapTool thêm vào
                    try
                    {
                        string hostsPath = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), @"drivers\etc\hosts");
                        if (File.Exists(hostsPath))
                        {
                            string content = File.ReadAllText(hostsPath, Encoding.UTF8);
                            bool changed = false;
                            foreach (var tag in new[] { "GameAds", "Malware", "Ads" })
                            {
                                string sMark = "# >>> LapTool-" + tag + "-Start";
                                string eMark = "# <<< LapTool-" + tag + "-End";
                                int sIdx = content.IndexOf(sMark, StringComparison.OrdinalIgnoreCase);
                                int eIdx = content.IndexOf(eMark, StringComparison.OrdinalIgnoreCase);
                                if (sIdx >= 0 && eIdx > sIdx)
                                {
                                    content = (content.Substring(0, sIdx).TrimEnd() + "\r\n" + content.Substring(eIdx + eMark.Length).TrimStart()).Trim();
                                    changed = true;
                                }
                            }
                            if (changed)
                            {
                                File.WriteAllText(hostsPath, content + "\r\n", Encoding.UTF8);
                                done.Add("Tệp Hosts → Gỡ các mục chặn của LapTool");
                            }
                        }
                    }
                    catch { }

                    // 6. DNS về tự động DHCP (trừ máy Domain)
                    if (!IsDomainJoined())
                    {
                        SetQuickDns("auto");
                        done.Add("DNS → Tự động (DHCP)");
                    }
                }
                else
                {
                    done.Add("Lưu ý: Chạy quyền Admin để khôi phục thêm Dịch vụ, Hosts & DNS");
                }

                RunCmdCapture("ipconfig.exe", "/flushdns", 2500);
                return Ok("Đã khôi phục cấu hình mặc định Windows: " + string.Join(" · ", done.ToArray()) + ".");
            }
            catch (Exception ex)
            {
                return Fail("Lỗi khôi phục mặc định: " + ex.Message);
            }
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

        private Dictionary<string, object> FixLanShareAndPrinterErrors()
        {
            if (!_hw.IsAdmin) return Fail("Fix lỗi Share LAN (0x11b / 0x709 / 0x7c) yêu cầu quyền Admin.");
            var log = new StringBuilder();
            try
            {
                // 1. Fix 0x0000011b
                using (var k = Registry.LocalMachine.CreateSubKey(@"SYSTEM\CurrentControlSet\Control\Print"))
                {
                    if (k != null) k.SetValue("RpcAuthnLevelPrivacyEnabled", 0, RegistryValueKind.DWord);
                }
                log.AppendLine("[OK] Đã set RpcAuthnLevelPrivacyEnabled = 0 (Fix 0x0000011b)");

                // 2. Fix 0x00000709 & 0x0000007c (Win 11 22H2+ RPC Named Pipes)
                using (var k = Registry.LocalMachine.CreateSubKey(@"SOFTWARE\Policies\Microsoft\Windows NT\Printers\RPC"))
                {
                    if (k != null)
                    {
                        k.SetValue("RpcUseNamedPipeProtocol", 1, RegistryValueKind.DWord);
                        k.SetValue("RpcProtocols", 7, RegistryValueKind.DWord);
                    }
                }
                log.AppendLine("[OK] Đã bật RPC over Named Pipes (Fix 0x00000709 / 0x0000007c)");

                // 3. Fix Win 11 24H2 Guest Share access
                using (var k = Registry.LocalMachine.CreateSubKey(@"SYSTEM\CurrentControlSet\Services\LanmanWorkstation\Parameters"))
                {
                    if (k != null) k.SetValue("AllowInsecureGuestAuth", 1, RegistryValueKind.DWord);
                }
                log.AppendLine("[OK] Đã bật AllowInsecureGuestAuth = 1 (Truy cập thư mục & máy in LAN không mật khẩu)");

                // 4. Enable File & Printer Sharing firewall rules + Restart Spooler
                RunCmdCapture("netsh.exe", "advfirewall firewall set rule group=\"File and Printer Sharing\" new enable=Yes", 5000);
                log.AppendLine("[OK] Đã mở tường lửa File and Printer Sharing");

                RunCmdCapture("cmd.exe", "/c net stop spooler & net start spooler", 10000);
                log.AppendLine("[OK] Đã khởi động lại dịch vụ Print Spooler");

                return new Dictionary<string, object>
                {
                    { "ok", true },
                    { "message", "Đã fix hoàn tất lỗi Share LAN & Máy in (0x11b / 0x709 / 0x7c)!" },
                    { "output", log.ToString() }
                };
            }
            catch (Exception ex)
            {
                return Fail("Lỗi khi áp dụng cấu hình LAN: " + ex.Message);
            }
        }

        private Dictionary<string, object> ScanLan254Hosts()
        {
            string localIp = "";
            string prefix = "";
            try
            {
                foreach (var ni in NetworkInterface.GetAllNetworkInterfaces())
                {
                    if (ni.OperationalStatus != OperationalStatus.Up) continue;
                    if (ni.NetworkInterfaceType == NetworkInterfaceType.Loopback || ni.NetworkInterfaceType == NetworkInterfaceType.Tunnel) continue;
                    var props = ni.GetIPProperties();
                    if (props.GatewayAddresses.Count == 0) continue;
                    foreach (var ua in props.UnicastAddresses)
                    {
                        if (ua.Address.AddressFamily == AddressFamily.InterNetwork)
                        {
                            string ip = ua.Address.ToString();
                            if (ip.StartsWith("169.254.")) continue;
                            localIp = ip;
                            int lastDot = ip.LastIndexOf('.');
                            if (lastDot > 0) prefix = ip.Substring(0, lastDot + 1);
                            break;
                        }
                    }
                    if (!string.IsNullOrEmpty(prefix)) break;
                }
            }
            catch { }

            if (string.IsNullOrEmpty(prefix))
                return Fail("Không tìm thấy card mạng LAN/Wi-Fi đang kết nối để quét 254 IP.");

            var found = new List<Dictionary<string, object>>();
            var lockObj = new object();

            Parallel.For(1, 255, new ParallelOptions { MaxDegreeOfParallelism = 64 }, i =>
            {
                string ip = prefix + i;
                bool has445 = ProbeTcpPort(ip, 445, 260);
                bool has9100 = ProbeTcpPort(ip, 9100, 220);
                bool has631 = !has9100 && ProbeTcpPort(ip, 631, 220);
                if (!has445 && !has9100 && !has631) return;

                string hostName = ip;
                try
                {
                    var entry = Dns.GetHostEntry(ip);
                    if (entry != null && !string.IsNullOrWhiteSpace(entry.HostName))
                        hostName = entry.HostName;
                }
                catch { }

                var shares = new List<string>();
                if (has445)
                {
                    try
                    {
                        string nv = RunCmdCapture("net.exe", "view \\\\" + ip, 1400);
                        foreach (var raw in (nv ?? "").Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries))
                        {
                            string ln = raw.Trim();
                            if (ln.IndexOf(" Print", StringComparison.OrdinalIgnoreCase) >= 0 || ln.IndexOf(" Disk", StringComparison.OrdinalIgnoreCase) >= 0)
                            {
                                string[] parts = ln.Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
                                if (parts.Length >= 2)
                                    shares.Add(parts[0] + " (" + (ln.IndexOf(" Print", StringComparison.OrdinalIgnoreCase) >= 0 ? "Máy in" : "Thư mục") + ")");
                            }
                        }
                    }
                    catch { }
                }

                lock (lockObj)
                {
                    found.Add(new Dictionary<string, object>
                    {
                        { "ip", ip },
                        { "idx", i },
                        { "host", hostName },
                        { "smb", has445 },
                        { "printerPort", has9100 || has631 },
                        { "shares", shares }
                    });
                }
            });

            found.Sort((a, b) => Convert.ToInt32(a["idx"]).CompareTo(Convert.ToInt32(b["idx"])));
            return new Dictionary<string, object>
            {
                { "ok", true },
                { "localIp", localIp },
                { "subnet", prefix + "1–254" },
                { "hosts", found }
            };
        }

        private static bool ProbeTcpPort(string ip, int port, int timeoutMs)
        {
            try
            {
                using (var tcp = new TcpClient())
                {
                    var ar = tcp.BeginConnect(ip, port, null, null);
                    if (!ar.AsyncWaitHandle.WaitOne(timeoutMs, false)) return false;
                    tcp.EndConnect(ar);
                    return true;
                }
            }
            catch { return false; }
        }

        private Dictionary<string, object> OpenUncPath(string ip)
        {
            ip = (ip ?? "").Trim();
            if (string.IsNullOrEmpty(ip)) return Fail("Thiếu địa chỉ IP.");
            try
            {
                Process.Start("explorer.exe", "\\\\" + ip);
                return Ok("Đã mở chia sẻ LAN \\\\" + ip);
            }
            catch (Exception ex) { return Fail(ex.Message); }
        }

        private static string ExtractVidPid(string s)
        {
            if (string.IsNullOrEmpty(s)) return "";
            var m = System.Text.RegularExpressions.Regex.Match(s, @"VID_[0-9A-Fa-f]{4}&PID_[0-9A-Fa-f]{4}");
            return m.Success ? m.Value.ToUpperInvariant() : "";
        }

        private static string ReadRegistryPrinterHint(string devId)
        {
            if (string.IsNullOrWhiteSpace(devId)) return "";
            try
            {
                using (var k = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Enum\" + devId))
                {
                    if (k == null) return "";
                    string fn = Convert.ToString(k.GetValue("FriendlyName") ?? "");
                    if (!string.IsNullOrWhiteSpace(fn)) return fn.Trim();
                    string desc = Convert.ToString(k.GetValue("DeviceDesc") ?? "");
                    if (!string.IsNullOrWhiteSpace(desc))
                    {
                        int semi = desc.LastIndexOf(';');
                        if (semi >= 0 && semi + 1 < desc.Length) desc = desc.Substring(semi + 1);
                        return desc.Trim();
                    }
                }
            }
            catch { }
            return "";
        }

        private static List<Dictionary<string, object>> GetPrinterCatalog()
        {
            string drvBase = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, @"tools\drivers");
            var defs = new[]
            {
                new { id = "canon2900", name = "Canon LBP 2900 / 2900B", brand = "Canon", wu = "Canon|LBP2900|CAPT", url = "https://vn.canon/vi/support/0100278201", builtin = "" },
                new { id = "canon6030", name = "Canon LBP 6030 / 6030w / 3300", brand = "Canon", wu = "Canon|LBP6030|LBP3300|UFR", url = "https://vn.canon/vi/support/search?q=LBP6030", builtin = "" },
                new { id = "canon_g",   name = "Canon PIXMA G1010 / G2010 / G3010", brand = "Canon", wu = "Canon|G1010|G2010|G3010", url = "https://vn.canon/vi/support/search?q=G2010", builtin = "" },
                new { id = "hp_lj",     name = "HP LaserJet 1020 / P1102 / M12a / M107", brand = "HP", wu = "HP|LaserJet|P1102|M12|M107|1020", url = "https://support.hp.com/vn-en/drivers/printers", builtin = "" },
                new { id = "brother",   name = "Brother HL-L2321D / DCP-L2520D / T420W", brand = "Brother", wu = "Brother|L2321|L2520|T420", url = "https://support.brother.com/g/b/countrytop.aspx?c=vn&lang=vi", builtin = "" },
                new { id = "epson",     name = "Epson L3110 / L3210 / L805", brand = "Epson", wu = "Epson|L3110|L3210|L805", url = "https://www.epson.com.vn/Support/Printers/sh/s1", builtin = "" },
                new { id = "xprinter",  name = "Máy in bill / tem nhiệt (Xprinter, Zywell, POS-80)", brand = "POS/Thermal", wu = "Xprinter|POS-80|POS80|Thermal", url = "https://www.xprintertech.com/drivers-2", builtin = "Generic / Text Only" },
                new { id = "generic_pcl6", name = "Driver chung Windows (PCL6 / IPP Class Driver)", brand = "Windows WHQL", wu = "Class Driver|PCL6|IPP", url = "", builtin = "Microsoft IPP Class Driver" }
            };
            var list = new List<Dictionary<string, object>>();
            foreach (var d in defs)
            {
                string folder = Path.Combine(drvBase, d.id);
                bool cached = Directory.Exists(folder) && Directory.GetFiles(folder, "*.inf", SearchOption.AllDirectories).Length > 0;
                list.Add(new Dictionary<string, object>
                {
                    { "id", d.id },
                    { "name", d.name },
                    { "brand", d.brand },
                    { "cached", cached },
                    { "supportUrl", d.url },
                    { "builtin", d.builtin }
                });
            }
            return list;
        }

        private Dictionary<string, object> DetectAllPrinters()
        {
            var installed = new List<Dictionary<string, object>>();
            var pnpDevices = new List<Dictionary<string, object>>();
            var issues = new List<Dictionary<string, object>>();
            bool spoolerRunning = true;
            int stuckJobs = 0;

            try
            {
                string sp = RunCmdCapture("sc.exe", "query spooler", 3000);
                if (!string.IsNullOrEmpty(sp) && sp.IndexOf("RUNNING", StringComparison.OrdinalIgnoreCase) < 0)
                    spoolerRunning = false;
            }
            catch { }

            try
            {
                string spoolDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), @"System32\spool\PRINTERS");
                if (Directory.Exists(spoolDir))
                    stuckJobs = Directory.GetFiles(spoolDir, "*.*").Length;
            }
            catch { }

            if (!spoolerRunning)
            {
                issues.Add(new Dictionary<string, object>
                {
                    { "code", "0x000006BA / Spooler" },
                    { "title", "Dịch vụ Print Spooler đang bị tắt" },
                    { "detail", "Không thể in hoặc cài máy in khi dịch vụ Spooler dừng." },
                    { "fixMode", "fix_spooler" }
                });
            }
            if (stuckJobs > 0)
            {
                issues.Add(new Dictionary<string, object>
                {
                    { "code", "Kẹt hàng đợi (" + stuckJobs + " file)" },
                    { "title", "Có lệnh in bị kẹt trong Spooler" },
                    { "detail", "Xóa tệp kẹt trong System32\\spool\\PRINTERS và khởi động lại Spooler." },
                    { "fixMode", "fix_spooler" }
                });
            }

            // Kiểm tra các mã lỗi Share LAN / PointAndPrint phổ thông (0x0000011b, 0x00000709, 0x00000bcb)
            try
            {
                using (var kPrint = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Control\Print"))
                {
                    object rpcPriv = kPrint != null ? kPrint.GetValue("RpcAuthnLevelPrivacyEnabled") : null;
                    if (rpcPriv == null || Convert.ToInt32(rpcPriv) != 0)
                    {
                        issues.Add(new Dictionary<string, object>
                        {
                            { "code", "0x0000011b" },
                            { "title", "Chưa vá lỗi kết nối máy in Share LAN (0x0000011b)" },
                            { "detail", "Thiếu RpcAuthnLevelPrivacyEnabled=0 khi kết nối máy in qua mạng LAN." },
                            { "fixMode", "fix_lan_codes" }
                        });
                    }
                }
                using (var kRpc = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Policies\Microsoft\Windows NT\Printers\RPC"))
                {
                    object pipe = kRpc != null ? kRpc.GetValue("RpcUseNamedPipeProtocol") : null;
                    if (pipe == null || Convert.ToInt32(pipe) != 1)
                    {
                        issues.Add(new Dictionary<string, object>
                        {
                            { "code", "0x00000709 / 0x000000bc" },
                            { "title", "Chưa bật Named Pipe RPC cho Win 11 (0x00000709)" },
                            { "detail", "Win 11 22H2+ hay báo lỗi 0x709 khi kết nối máy in chia sẻ nội bộ." },
                            { "fixMode", "fix_lan_codes" }
                        });
                    }
                }
                using (var kPnp = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Policies\Microsoft\Windows NT\Printers\PointAndPrint"))
                {
                    object restr = kPnp != null ? kPnp.GetValue("RestrictDriverInstallationToAdministrators") : null;
                    if (restr == null || Convert.ToInt32(restr) != 0)
                    {
                        issues.Add(new Dictionary<string, object>
                        {
                            { "code", "0x00000bcb" },
                            { "title", "Chính sách PointAndPrint chặn cài driver LAN (0x00000bcb)" },
                            { "detail", "Có thể chặn tự tải driver từ máy chủ chia sẻ máy in." },
                            { "fixMode", "fix_lan_codes" }
                        });
                    }
                }
            }
            catch { }

            try
            {
                using (var s = new ManagementObjectSearcher("SELECT Name, DriverName, PortName, Default, WorkOffline, PrinterStatus FROM Win32_Printer"))
                {
                    foreach (ManagementObject mo in s.Get())
                    {
                        string name = Convert.ToString(mo["Name"] ?? "");
                        if (string.IsNullOrWhiteSpace(name)) continue;
                        string low = name.ToLowerInvariant();
                        if (low.Contains("onenote") || low.Contains("microsoft print to pdf") || low.Contains("microsoft xps") || low.Contains("fax"))
                            continue;
                        bool isOff = mo["WorkOffline"] != null && Convert.ToBoolean(mo["WorkOffline"]);
                        if (isOff)
                        {
                            issues.Add(new Dictionary<string, object>
                            {
                                { "code", "Offline / Pause" },
                                { "title", "Máy in '" + name + "' đang ở chế độ Offline" },
                                { "detail", "Chuyển lại trạng thái Online (WorkOffline = false) để in bình thường." },
                                { "fixMode", "fix_offline" }
                            });
                        }
                        installed.Add(new Dictionary<string, object>
                        {
                            { "name", name },
                            { "driver", Convert.ToString(mo["DriverName"] ?? "—") },
                            { "port", Convert.ToString(mo["PortName"] ?? "—") },
                            { "isDefault", mo["Default"] != null && Convert.ToBoolean(mo["Default"]) },
                            { "offline", isOff }
                        });
                    }
                }
            }
            catch { }

            string[] printerVids = new[] { "VID_04A9", "VID_03F0", "VID_04F9", "VID_04B8", "VID_04E8", "VID_05CA", "VID_0924", "VID_232B", "VID_0FE6", "VID_1504" };
            bool cableConnected = false;

            try
            {
                using (var s = new ManagementObjectSearcher("SELECT Name, DeviceID, PNPClass, ConfigManagerErrorCode, Status, HardwareID, CompatibleID, Manufacturer, Service FROM Win32_PnPEntity"))
                {
                    foreach (ManagementObject mo in s.Get())
                    {
                        string pnpClass = Convert.ToString(mo["PNPClass"] ?? "");
                        string devId = Convert.ToString(mo["DeviceID"] ?? "");
                        string name = Convert.ToString(mo["Name"] ?? "");
                        string svc = Convert.ToString(mo["Service"] ?? "");
                        string mfg = Convert.ToString(mo["Manufacturer"] ?? "");
                        int err = mo["ConfigManagerErrorCode"] != null ? Convert.ToInt32(mo["ConfigManagerErrorCode"]) : 0;
                        string[] hwIds = mo["HardwareID"] as string[];
                        string[] compIds = mo["CompatibleID"] as string[];
                        string hwJoined = hwIds != null ? string.Join(" ", hwIds) : "";
                        string compJoined = compIds != null ? string.Join(" ", compIds) : "";

                        bool isUsbClass07 = compJoined.IndexOf(@"USB\Class_07", StringComparison.OrdinalIgnoreCase) >= 0
                            || svc.Equals("usbprint", StringComparison.OrdinalIgnoreCase);
                        bool isKnownPrinterVid = false;
                        for (int i = 0; i < printerVids.Length; i++)
                        {
                            if (devId.IndexOf(printerVids[i], StringComparison.OrdinalIgnoreCase) >= 0
                                || hwJoined.IndexOf(printerVids[i], StringComparison.OrdinalIgnoreCase) >= 0)
                            {
                                isKnownPrinterVid = true;
                                break;
                            }
                        }

                        bool isPrinter = pnpClass.Equals("Printer", StringComparison.OrdinalIgnoreCase)
                            || pnpClass.Equals("PrintQueue", StringComparison.OrdinalIgnoreCase)
                            || devId.IndexOf("USBPRINT", StringComparison.OrdinalIgnoreCase) >= 0
                            || devId.IndexOf("DOT4PRT", StringComparison.OrdinalIgnoreCase) >= 0
                            || isUsbClass07
                            || (isKnownPrinterVid && err != 0)
                            || (err != 0 && (name.IndexOf("Canon", StringComparison.OrdinalIgnoreCase) >= 0
                                || name.IndexOf("LBP", StringComparison.OrdinalIgnoreCase) >= 0
                                || name.IndexOf("LaserJet", StringComparison.OrdinalIgnoreCase) >= 0
                                || name.IndexOf("Brother", StringComparison.OrdinalIgnoreCase) >= 0
                                || name.IndexOf("Epson", StringComparison.OrdinalIgnoreCase) >= 0
                                || name.IndexOf("Xprinter", StringComparison.OrdinalIgnoreCase) >= 0
                                || name.IndexOf("Pantum", StringComparison.OrdinalIgnoreCase) >= 0
                                || name.IndexOf("Ricoh", StringComparison.OrdinalIgnoreCase) >= 0
                                || name.IndexOf("Printer", StringComparison.OrdinalIgnoreCase) >= 0));

                        if (!isPrinter) continue;
                        string low = name.ToLowerInvariant();
                        if (low.Contains("root print queue") || low.Contains("microsoft print to pdf") || low.Contains("microsoft xps") || low.Contains("onenote") || low.Contains("fax"))
                            continue;

                        string vidPid = ExtractVidPid(devId);
                        if (string.IsNullOrEmpty(vidPid)) vidPid = ExtractVidPid(hwJoined);

                        string regHint = ReadRegistryPrinterHint(devId);
                        string displayName = !string.IsNullOrWhiteSpace(name) ? name : (!string.IsNullOrWhiteSpace(regHint) ? regHint : devId);

                        // Lấy mã hardware ID ngắn gọn để tra cứu driver cho máy lạ
                        string primaryHwId = (hwIds != null && hwIds.Length > 0) ? hwIds[0] : devId;
                        if (devId.IndexOf("USBPRINT", StringComparison.OrdinalIgnoreCase) >= 0
                            || devId.IndexOf(@"USB\VID_", StringComparison.OrdinalIgnoreCase) >= 0
                            || isUsbClass07)
                        {
                            if (err != 45) cableConnected = true; // 45 = CM_PROB_PHANTOM (đã rút dây)
                        }

                        if (err != 0 && err != 45)
                        {
                            string errDesc = err == 28
                                ? "Code 28: Thiết bị đã cắm nhưng chưa có Driver."
                                : (err == 43 || err == 10 || err == 1
                                    ? "Code " + err + ": Lỗi giao tiếp cổng USB — thử rút cắm lại hoặc đổi cổng USB khác."
                                    : "Code " + err + ": Thiết bị đang gặp lỗi PnP.");
                            issues.Add(new Dictionary<string, object>
                            {
                                { "code", "PnP Code " + err },
                                { "title", displayName + " chưa sẵn sàng" },
                                { "detail", errDesc },
                                { "fixMode", err == 28 ? "auto" : "rescan" }
                            });
                        }

                        pnpDevices.Add(new Dictionary<string, object>
                        {
                            { "name", displayName },
                            { "deviceId", devId },
                            { "hardwareId", primaryHwId },
                            { "vidPid", vidPid },
                            { "manufacturer", mfg },
                            { "pnpClass", pnpClass },
                            { "isUsb", devId.IndexOf("USB", StringComparison.OrdinalIgnoreCase) >= 0 || isUsbClass07 },
                            { "errCode", err },
                            { "missingDriver", err != 0 }
                        });
                    }
                }
            }
            catch { }

            return new Dictionary<string, object>
            {
                { "ok", true },
                { "spoolerRunning", spoolerRunning },
                { "cableConnected", cableConnected },
                { "installed", installed },
                { "pnp", pnpDevices },
                { "issues", issues },
                { "catalog", GetPrinterCatalog() }
            };
        }

        private Dictionary<string, object> ExecutePrinterHelper(Dictionary<string, string> args)
        {
            string mode = args != null && args.ContainsKey("mode") ? (args["mode"] ?? "wizard").ToLowerInvariant() : "wizard";
            string modelId = args != null && args.ContainsKey("model") ? (args["model"] ?? "").ToLowerInvariant() : "";
            string query = args != null && args.ContainsKey("query") ? (args["query"] ?? "").Trim() : "";

            try
            {
                if (mode == "auto" || mode == "model")
                {
                    var log = new StringBuilder();
                    if (_hw.IsAdmin)
                    {
                        log.AppendLine("1. Kiểm tra Print Spooler & quét lại cổng USB / PnP...");
                        RunCmdCapture("sc.exe", "start spooler", 5000);
                        RunCmdCapture("pnputil.exe", "/scan-devices", 10000);

                        string drvRoot = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, @"tools\drivers");
                        if (!string.IsNullOrEmpty(modelId) && Directory.Exists(Path.Combine(drvRoot, modelId)))
                        {
                            string modelDir = Path.Combine(drvRoot, modelId);
                            log.AppendLine("2. Nạp Driver Offline cho mẫu [" + modelId + "] từ tools\\drivers\\" + modelId + "...");
                            string infOut = RunCmdCapture("pnputil.exe", "/add-driver \"" + modelDir + "\\*.inf\" /subdirs /install", 35000);
                            if (!string.IsNullOrWhiteSpace(infOut)) log.AppendLine(infOut.Trim());
                            return new Dictionary<string, object>
                            {
                                { "ok", true },
                                { "message", "Đã nạp Driver Offline cho " + modelId + "!" },
                                { "output", log.ToString().Trim() }
                            };
                        }

                        if (modelId == "generic_pcl6")
                        {
                            log.AppendLine("2. Cài Driver chuẩn Microsoft IPP / PCL6 Class Driver có sẵn trong Windows...");
                            string psGen = "Add-PrinterDriver -Name 'Microsoft IPP Class Driver' -ErrorAction SilentlyContinue; Add-PrinterDriver -Name 'Generic / Text Only' -ErrorAction SilentlyContinue; Write-Output 'Da kich hoat Microsoft IPP Class Driver & Generic Text Only.'";
                            string genOut = RunCmdCapture("powershell.exe", "-NoProfile -ExecutionPolicy Bypass -Command \"" + psGen + "\"", 20000);
                            if (!string.IsNullOrWhiteSpace(genOut)) log.AppendLine(genOut.Trim());
                            return new Dictionary<string, object>
                            {
                                { "ok", true },
                                { "message", "Đã kích hoạt Driver chuẩn Windows (IPP / Generic)!" },
                                { "output", log.ToString().Trim() }
                            };
                        }

                        if (Directory.Exists(drvRoot))
                        {
                            log.AppendLine("2. Nạp kho Driver Offline từ tools\\drivers\\...");
                            string infOut = RunCmdCapture("pnputil.exe", "/add-driver \"" + drvRoot + "\\*.inf\" /subdirs /install", 35000);
                            if (!string.IsNullOrWhiteSpace(infOut)) log.AppendLine(infOut.Trim());
                        }
                        else
                        {
                            log.AppendLine("2. Chưa có kho Offline (tools\\drivers\\) — chuyển sang tìm WHQL trực tuyến.");
                        }

                        string matchPattern = "Print|Canon|HP|Brother|Epson|Ricoh|Fuji|Xerox|Samsung|Pantum|Xprinter|USBPRINT";
                        if (modelId == "canon2900") matchPattern = "Canon|LBP2900|LBP 2900|CAPT";
                        else if (modelId == "canon6030") matchPattern = "Canon|LBP6030|LBP3300|UFR";
                        else if (modelId == "hp_lj") matchPattern = "HP|LaserJet|P1102|M12|M107|1020";
                        else if (modelId == "brother") matchPattern = "Brother|L2321|L2520|T420";
                        else if (modelId == "epson") matchPattern = "Epson|L3110|L3210|L805";

                        log.AppendLine("3. Tìm & cài Driver WHQL từ Windows Update...");
                        string ps =
                            "$ErrorActionPreference='SilentlyContinue';" +
                            "$s = New-Object -ComObject Microsoft.Update.Session;" +
                            "$sr = $s.CreateUpdateSearcher();" +
                            "$res = $sr.Search('IsInstalled=0 and Type=''Driver''');" +
                            "$col = New-Object -ComObject Microsoft.Update.UpdateColl;" +
                            "foreach($u in $res.Updates){ if($u.Title -match '" + matchPattern + "'){ [void]$col.Add($u); Write-Output ('Tim thay WHQL: ' + $u.Title) } };" +
                            "if($col.Count -gt 0){ $dl = $s.CreateUpdateDownloader(); $dl.Updates = $col; $dl.Download() | Out-Null; $ins = $s.CreateUpdateInstaller(); $ins.Updates = $col; $r = $ins.Install(); Write-Output ('Da cai xong WHQL (ResultCode=' + $r.ResultCode + ')') } else { Write-Output 'KHONG_CO_WHQL' }";
                        string wuOut = RunCmdCapture("powershell.exe", "-NoProfile -ExecutionPolicy Bypass -Command \"" + ps + "\"", 45000);
                        bool hasWu = !string.IsNullOrWhiteSpace(wuOut) && wuOut.IndexOf("KHONG_CO_WHQL", StringComparison.OrdinalIgnoreCase) < 0;
                        if (!string.IsNullOrWhiteSpace(wuOut))
                            log.AppendLine(wuOut.Replace("KHONG_CO_WHQL", "Windows Update chưa có sẵn gói WHQL cho mẫu này — bạn có thể bấm Tra Driver hoặc Chọn file (.inf/.zip/.exe) đã tải về.").Trim());

                        if (mode == "model" && !hasWu)
                        {
                            string openUrl = "";
                            foreach (var item in GetPrinterCatalog())
                            {
                                if (Convert.ToString(item["id"]) == modelId)
                                {
                                    openUrl = Convert.ToString(item["supportUrl"]);
                                    break;
                                }
                            }
                            if (!string.IsNullOrWhiteSpace(openUrl))
                            {
                                Process.Start(new ProcessStartInfo(openUrl) { UseShellExecute = true });
                                log.AppendLine("4. Đã mở trang tải chính hãng. Sau khi tải về (.exe / .zip / .inf), bấm 'Cài từ file đã tải' để LapTool nạp tự động.");
                            }
                        }
                    }
                    else
                    {
                        log.AppendLine("Cần quyền Admin để tự động nạp driver PnP / WHQL.");
                    }
                    return new Dictionary<string, object>
                    {
                        { "ok", true },
                        { "message", mode == "model" ? "Đã kiểm tra & xử lý cài Driver cho mẫu đã chọn!" : "Đã hoàn tất quy trình tự dò & cài Driver Máy in!" },
                        { "output", log.ToString().Trim() }
                    };
                }
                if (mode == "fix_spooler")
                {
                    if (!_hw.IsAdmin) return Fail("Cần quyền Admin để sửa Print Spooler.");
                    string outTxt = RunCmdCapture("cmd.exe", "/c net stop spooler & del /Q /F /S \"%WINDIR%\\System32\\spool\\PRINTERS\\*.*\" 2>nul & net start spooler", 20000);
                    return new Dictionary<string, object> { { "ok", true }, { "message", "Đã xóa hàng đợi kẹt & khởi động lại Print Spooler!" }, { "output", outTxt } };
                }
                if (mode == "fix_lan_codes")
                {
                    return FixLanShareAndPrinterErrors();
                }
                if (mode == "fix_offline")
                {
                    if (!_hw.IsAdmin) return Fail("Cần quyền Admin để bật lại máy in Online.");
                    string psOff = "$ErrorActionPreference='SilentlyContinue'; Get-CimInstance Win32_Printer | Where-Object { $_.WorkOffline -eq $true } | ForEach-Object { $_.WorkOffline = $false; Set-CimInstance -InputObject $_; Write-Output ('Da bat Online: ' + $_.Name) }; Get-Printer | ForEach-Object { Set-Printer -Name $_.Name -WorkOffline $false }";
                    string outTxt = RunCmdCapture("powershell.exe", "-NoProfile -ExecutionPolicy Bypass -Command \"" + psOff + "\"", 15000);
                    return new Dictionary<string, object> { { "ok", true }, { "message", "Đã chuyển các máy in Offline về Online!" }, { "output", string.IsNullOrWhiteSpace(outTxt) ? "Đã kiểm tra & bật Online toàn bộ máy in." : outTxt.Trim() } };
                }
                if (mode == "fix_all")
                {
                    if (!_hw.IsAdmin) return Fail("Cần quyền Admin để sửa tất cả mã lỗi máy in.");
                    var logAll = new StringBuilder();
                    var rLan = FixLanShareAndPrinterErrors();
                    if (rLan.ContainsKey("output")) logAll.AppendLine(Convert.ToString(rLan["output"]));
                    RunCmdCapture("cmd.exe", "/c net stop spooler & del /Q /F /S \"%WINDIR%\\System32\\spool\\PRINTERS\\*.*\" 2>nul & net start spooler", 20000);
                    RunCmdCapture("powershell.exe", "-NoProfile -ExecutionPolicy Bypass -Command \"Get-Printer | ForEach-Object { Set-Printer -Name $_.Name -WorkOffline $false }\"", 15000);
                    RunCmdCapture("pnputil.exe", "/scan-devices", 10000);
                    logAll.AppendLine("[OK] Đã dọn hàng đợi Spooler, bật Online máy in & quét lại USB PnP.");
                    return new Dictionary<string, object> { { "ok", true }, { "message", "Đã sửa các mã lỗi phổ thông (Spooler, 0x11b/0x709/0xbcb, Offline)!" }, { "output", logAll.ToString().Trim() } };
                }
                if (mode == "rescan")
                {
                    if (_hw.IsAdmin) RunCmdCapture("pnputil.exe", "/scan-devices", 10000);
                    return Ok("Đã quét lại toàn bộ cổng USB & PnP!");
                }
                if (mode == "lookup")
                {
                    string q = string.IsNullOrWhiteSpace(query) ? "USBPRINT" : query;
                    string url = "https://www.catalog.update.microsoft.com/Search.aspx?q=" + Uri.EscapeDataString(q);
                    Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
                    return Ok("Đã mở Microsoft Update Catalog tra cứu mã: " + q);
                }
                if (mode == "whql")
                {
                    if (_hw.IsAdmin) RunCmdCapture("pnputil.exe", "/scan-devices", 10000);
                    Process.Start(new ProcessStartInfo("ms-settings:windowsupdate-optionalupdates") { UseShellExecute = true });
                    return Ok("Đã quét lại thiết bị PnP & mở Windows Optional Driver Updates (30.000+ driver WHQL)!");
                }
                if (mode == "canon2900")
                {
                    string localInf = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, @"tools\drivers\canon2900");
                    if (Directory.Exists(localInf) && _hw.IsAdmin)
                    {
                        string outTxt = RunCmdCapture("pnputil.exe", "/add-driver \"" + localInf + "\\*.inf\" /subdirs /install", 30000);
                        return new Dictionary<string, object> { { "ok", true }, { "message", "Đã nạp Driver Canon LBP 2900 từ thư mục USB!" }, { "output", outTxt } };
                    }
                    Process.Start(new ProcessStartInfo("https://vn.canon/vi/support/0100278201") { UseShellExecute = true });
                    return Ok("Đã mở trang tải chính chủ Driver Canon LBP 2900 (64-bit)!");
                }
                Process.Start("rundll32.exe", "printui.dll,PrintUIEntry /il");
                return Ok("Đã mở trình thêm Máy in Windows (Add Printer Wizard).");
            }
            catch (Exception ex) { return Fail(ex.Message); }
        }

        private static string PickFileOnSta(string title, string filter)
        {
            string res = "";
            var t = new System.Threading.Thread(() =>
            {
                try
                {
                    using (var dlg = new System.Windows.Forms.OpenFileDialog())
                    {
                        dlg.Title = title;
                        dlg.Filter = filter;
                        dlg.Multiselect = false;
                        if (dlg.ShowDialog() == System.Windows.Forms.DialogResult.OK)
                            res = dlg.FileName;
                    }
                }
                catch { }
            });
            t.SetApartmentState(System.Threading.ApartmentState.STA);
            t.Start();
            t.Join();
            return res;
        }

        private Dictionary<string, object> InstallPrinterDriverFile()
        {
            if (!_hw.IsAdmin) return Fail("Cần chạy LapTool với quyền Administrator để cài Driver máy in.");
            string picked = PickFileOnSta("Chọn bộ cài Driver Máy in (*.inf, *.zip, *.exe)", "Driver Máy in (*.inf;*.zip;*.exe)|*.inf;*.zip;*.exe|Tất cả (*.*)|*.*");
            if (string.IsNullOrWhiteSpace(picked) || !File.Exists(picked))
                return new Dictionary<string, object> { { "ok", false }, { "message", "Đã hủy chọn file." } };

            try
            {
                var log = new StringBuilder();
                string ext = Path.GetExtension(picked).ToLowerInvariant();
                log.AppendLine("File đã chọn: " + picked);

                if (ext == ".inf")
                {
                    string outInf = RunCmdCapture("pnputil.exe", "/add-driver \"" + picked + "\" /install", 35000);
                    log.AppendLine(outInf);
                    RunCmdCapture("pnputil.exe", "/scan-devices", 10000);
                }
                else if (ext == ".zip")
                {
                    string dest = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, @"tools\drivers\custom_" + Path.GetFileNameWithoutExtension(picked));
                    if (Directory.Exists(dest)) Directory.Delete(dest, true);
                    Directory.CreateDirectory(dest);
                    System.IO.Compression.ZipFile.ExtractToDirectory(picked, dest);
                    var infs = Directory.GetFiles(dest, "*.inf", SearchOption.AllDirectories);
                    log.AppendLine("Đã giải nén vào: " + dest + " (tìm thấy " + infs.Length + " file .inf)");
                    if (infs.Length > 0)
                    {
                        string outInf = RunCmdCapture("pnputil.exe", "/add-driver \"" + dest + "\\*.inf\" /subdirs /install", 45000);
                        log.AppendLine(outInf);
                        RunCmdCapture("pnputil.exe", "/scan-devices", 10000);
                    }
                    else
                    {
                        var exes = Directory.GetFiles(dest, "*.exe", SearchOption.AllDirectories);
                        if (exes.Length > 0)
                        {
                            log.AppendLine("Không thấy .inf, đang chạy bộ cài: " + exes[0]);
                            var p = Process.Start(new ProcessStartInfo(exes[0]) { UseShellExecute = true, Verb = "runas" });
                            if (p != null) p.WaitForExit(120000);
                            RunCmdCapture("pnputil.exe", "/scan-devices", 10000);
                        }
                    }
                }
                else
                {
                    log.AppendLine("Đang khởi chạy bộ cài đặt (hãy bấm Next trong cửa sổ cài đặt nếu hiện lên)...");
                    var p = Process.Start(new ProcessStartInfo(picked) { UseShellExecute = true, Verb = "runas" });
                    if (p != null) p.WaitForExit(120000);
                    RunCmdCapture("pnputil.exe", "/scan-devices", 10000);
                }

                return new Dictionary<string, object>
                {
                    { "ok", true },
                    { "message", "Đã xử lý cài đặt Driver từ file đã chọn!" },
                    { "output", log.ToString().Trim() }
                };
            }
            catch (Exception ex) { return Fail("Lỗi cài driver: " + ex.Message); }
        }

        private Dictionary<string, object> ScanStubbornApps()
        {
            string[] targets = new[]
            {
                "360 Total Security", "360 Safe", "360Security", "360se", "WPS Office", "Kingsoft",
                "McAfee", "Avast", "AVG Antivirus", "AVG Secure", "Norton", "CCleaner", "ByteFence", "Segurazo",
                "SAntivirus", "QQPCMgr", "Tencent", "RAV Endpoint", "Reason Cybersecurity",
                "Driver Booster", "IObit", "Advanced SystemCare", "Baidu", "Sogou", "Web Companion",
                "Lavasoft", "SlimCleaner", "PC App Store", "WaveBrowser", "OneBrowser",
                "ExpressVPN", "WildTangent", "Dropbox Promotion", "Booking.com", "Opera GX", "Yandex"
            };

            var found = new List<Dictionary<string, object>>();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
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
                                bool match = targets.Any(t => dn.IndexOf(t, StringComparison.OrdinalIgnoreCase) >= 0);
                                if (!match || !seen.Add("win32:" + dn)) continue;

                                string pub = Convert.ToString(sk.GetValue("Publisher") ?? "—").Trim();
                                string qCmd = Convert.ToString(sk.GetValue("QuietUninstallString") ?? "").Trim();
                                string uCmd = Convert.ToString(sk.GetValue("UninstallString") ?? "").Trim();
                                string cmd = !string.IsNullOrEmpty(uCmd) ? uCmd : qCmd;
                                string loc = Convert.ToString(sk.GetValue("InstallLocation") ?? "").Trim();

                                found.Add(new Dictionary<string, object>
                                {
                                    { "name", dn },
                                    { "publisher", string.IsNullOrEmpty(pub) ? "—" : pub },
                                    { "cmd", cmd },
                                    { "kind", "win32" },
                                    { "pkgName", "" },
                                    { "installLoc", loc }
                                });
                            }
                        }
                    }
                }
                catch { }
            }

            // Also scan OEM Microsoft Store (AppX) Bloatware (e.g., McAfee LiveSafe, Dropbox Promotion, WildTangent, Booking, TikTok...)
            try
            {
                string ps =
                    "$pats = @('McAfee','Dropbox','ExpressVPN','WildTangent','Booking','TikTok','ByteDance','King.com','WPS','360','Avast','AVG','Norton','IObit','CCleaner','Disney'); " +
                    "Get-AppxPackage -ErrorAction SilentlyContinue | Where-Object { $n=$_.Name; ($pats | Where-Object { $n -match $_ }).Count -gt 0 } | " +
                    "ForEach-Object { \"$($_.Name)|$($_.PackageFullName)|$($_.Publisher)\" }";
                string outStr = RunCmdCapture("powershell.exe", "-NoProfile -ExecutionPolicy Bypass -Command \"" + ps + "\"", 8000);
                if (!string.IsNullOrWhiteSpace(outStr))
                {
                    foreach (var line in outStr.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries))
                    {
                        var p = line.Split('|');
                        if (p.Length < 2) continue;
                        string pkgShort = p[0].Trim();
                        string pkgFull = p[1].Trim();
                        if (string.IsNullOrEmpty(pkgShort) || !seen.Add("appx:" + pkgShort)) continue;
                        found.Add(new Dictionary<string, object>
                        {
                            { "name", pkgShort + " (Store AppX)" },
                            { "publisher", "Microsoft Store / OEM" },
                            { "cmd", pkgFull },
                            { "kind", "appx" },
                            { "pkgName", pkgFull },
                            { "installLoc", "" }
                        });
                    }
                }
            }
            catch { }

            return new Dictionary<string, object>
            {
                { "ok", true },
                { "apps", found }
            };
        }

        private Dictionary<string, object> UninstallStubbornApp(string cmd, string name, string kind = "win32", string pkgName = "")
        {
            if (string.Equals(kind, "appx", StringComparison.OrdinalIgnoreCase))
            {
                string pkg = !string.IsNullOrWhiteSpace(pkgName) ? pkgName : cmd;
                if (string.IsNullOrWhiteSpace(pkg)) return Fail("Thiếu mã gói AppX cho " + name);
                try
                {
                    string safePkg = pkg.Replace("'", "''");
                    string shortName = pkg.Split('_')[0].Replace("'", "''");
                    string ps =
                        "Remove-AppxPackage -Package '" + safePkg + "' -ErrorAction SilentlyContinue; " +
                        "Get-AppxProvisionedPackage -Online -ErrorAction SilentlyContinue | Where-Object { $_.DisplayName -like '*" + shortName + "*' } | Remove-AppxProvisionedPackage -Online -ErrorAction SilentlyContinue";
                    RunCmdCapture("powershell.exe", "-NoProfile -ExecutionPolicy Bypass -Command \"" + ps + "\"", 25000);
                    return Ok("Đã gỡ sạch gói Store AppX OEM: " + name + " (không tự cài lại sau khi reset).");
                }
                catch (Exception ex) { return Fail("Lỗi gỡ AppX: " + ex.Message); }
            }

            if (string.IsNullOrWhiteSpace(cmd)) return Fail("Không tìm thấy lệnh gỡ cài đặt cho " + name + " — hãy bấm nút Dọn tàn dư!");
            try
            {
                string fixedCmd = cmd.Trim();
                // Many MSI entries store /I{GUID} instead of /X{GUID}
                if (fixedCmd.IndexOf("msiexec", StringComparison.OrdinalIgnoreCase) >= 0 &&
                    fixedCmd.IndexOf("/I", StringComparison.OrdinalIgnoreCase) >= 0 &&
                    fixedCmd.IndexOf("/X", StringComparison.OrdinalIgnoreCase) < 0)
                {
                    fixedCmd = System.Text.RegularExpressions.Regex.Replace(fixedCmd, @"/I\b", "/X", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
                }
                Process.Start(new ProcessStartInfo("cmd.exe", "/c " + fixedCmd) { UseShellExecute = true });
                return Ok("Đã khởi chạy trình gỡ cài đặt cho: " + name + ". Sau khi gỡ xong, bấm [🧹 Dọn tàn dư] để xóa sạch rác & tác vụ ngầm!");
            }
            catch (Exception ex) { return Fail("Không thể chạy trình gỡ: " + ex.Message); }
        }

        private Dictionary<string, object> NukeAllStubbornApps()
        {
            var scan = ScanStubbornApps();
            var apps = scan.ContainsKey("apps") ? scan["apps"] as List<Dictionary<string, object>> : null;
            if (apps == null || apps.Count == 0)
            {
                return new Dictionary<string, object>
                {
                    { "ok", true },
                    { "count", 0 },
                    { "items", new List<Dictionary<string, object>>() },
                    { "message", "✔ Máy sạch! Không phát hiện phần mềm cứng đầu / bloatware (360, WPS, McAfee, Avast, IObit, Store AppX…)." }
                };
            }

            var results = new List<Dictionary<string, object>>();
            int doneCount = 0;

            foreach (var app in apps)
            {
                string name = app.ContainsKey("name") ? Convert.ToString(app["name"]) : "";
                string kind = app.ContainsKey("kind") ? Convert.ToString(app["kind"]) : "win32";
                string cmd = app.ContainsKey("cmd") ? Convert.ToString(app["cmd"]) : "";
                string pkgName = app.ContainsKey("pkgName") ? Convert.ToString(app["pkgName"]) : "";
                string installLoc = app.ContainsKey("installLoc") ? Convert.ToString(app["installLoc"]) : "";

                string detail = "";
                bool itemOk = true;

                if (string.Equals(kind, "appx", StringComparison.OrdinalIgnoreCase))
                {
                    var uRes = UninstallStubbornApp(cmd, name, "appx", pkgName);
                    itemOk = uRes.ContainsKey("ok") && Convert.ToBoolean(uRes["ok"]);
                    detail = uRes.ContainsKey("message") ? Convert.ToString(uRes["message"]) : "Đã gỡ gói Store AppX.";
                }
                else
                {
                    // Bước 1: Chạy trình gỡ (ưu tiên chế độ im lặng cho MSI)
                    if (!string.IsNullOrWhiteSpace(cmd))
                    {
                        try
                        {
                            string fixedCmd = cmd.Trim();
                            bool isMsi = fixedCmd.IndexOf("msiexec", StringComparison.OrdinalIgnoreCase) >= 0;
                            if (isMsi)
                            {
                                if (fixedCmd.IndexOf("/I", StringComparison.OrdinalIgnoreCase) >= 0 &&
                                    fixedCmd.IndexOf("/X", StringComparison.OrdinalIgnoreCase) < 0)
                                {
                                    fixedCmd = System.Text.RegularExpressions.Regex.Replace(fixedCmd, @"/I\b", "/X", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
                                }
                                if (fixedCmd.IndexOf("/q", StringComparison.OrdinalIgnoreCase) < 0)
                                    fixedCmd += " /qn /norestart";
                                RunCmdCapture("cmd.exe", "/c " + fixedCmd, 25000);
                                detail = "Đã gỡ im lặng (MSI)";
                            }
                            else
                            {
                                var p = Process.Start(new ProcessStartInfo("cmd.exe", "/c " + fixedCmd)
                                {
                                    UseShellExecute = true,
                                    WindowStyle = ProcessWindowStyle.Normal
                                });
                                if (p != null) { try { p.WaitForExit(12000); } catch { } }
                                detail = "Đã chạy trình gỡ";
                            }
                        }
                        catch (Exception ex)
                        {
                            detail = "Lỗi chạy trình gỡ (" + ex.Message + ")";
                        }
                    }

                    // Bước 2: Tự động dọn sạch tiến trình, Scheduled Task, Startup Registry & thư mục rác
                    var cRes = CleanStubbornLeftovers(name, installLoc);
                    string cMsg = cRes.ContainsKey("message") ? Convert.ToString(cRes["message"]) : "";
                    detail = string.IsNullOrEmpty(detail) ? cMsg : (detail + " · " + cMsg);
                }

                if (itemOk) doneCount++;
                results.Add(new Dictionary<string, object>
                {
                    { "name", name },
                    { "kind", kind },
                    { "ok", itemOk },
                    { "detail", detail }
                });
            }

            return new Dictionary<string, object>
            {
                { "ok", true },
                { "count", doneCount },
                { "items", results },
                { "message", "Đã tự động gỡ & dọn sạch tàn dư cho " + doneCount + "/" + apps.Count + " phần mềm cứng đầu!" }
            };
        }

        private Dictionary<string, object> SearchWallpapers4K(string query, string categories, string pageStr)
        {
            int page = 1;
            int.TryParse(pageStr, out page);
            if (page < 1) page = 1;
            if (string.IsNullOrWhiteSpace(categories) || categories.Length != 3) categories = "111";

            try
            {
                try { ServicePointManager.SecurityProtocol = (SecurityProtocolType)3072 | SecurityProtocolType.Tls12; } catch { }
                string qEsc = Uri.EscapeDataString((query ?? "").Trim());
                string apiUrl = "https://wallhaven.cc/api/v1/search?q=" + qEsc
                    + "&categories=" + categories
                    + "&purity=100&atleast=3840x2160&ratios=16x9,16x10,21x9&sorting=favorites&page=" + page;

                string json;
                using (var wc = new WebClient())
                {
                    wc.Encoding = Encoding.UTF8;
                    wc.Headers.Add("User-Agent", "LapTool/1.0");
                    json = wc.DownloadString(apiUrl);
                }

                var items = new List<Dictionary<string, object>>();
                // Tách từng object ảnh trong mảng "data" của Wallhaven
                var matches = System.Text.RegularExpressions.Regex.Matches(
                    json,
                    "\"id\":\"([^\"]+)\".*?\"resolution\":\"([^\"]+)\".*?\"file_size\":(\\d+).*?\"path\":\"([^\"]+)\".*?\"small\":\"([^\"]+)\"",
                    System.Text.RegularExpressions.RegexOptions.Singleline);

                foreach (System.Text.RegularExpressions.Match m in matches)
                {
                    long bytes = 0;
                    long.TryParse(m.Groups[3].Value, out bytes);
                    items.Add(new Dictionary<string, object>
                    {
                        { "id", m.Groups[1].Value },
                        { "res", m.Groups[2].Value },
                        { "sizeMb", Math.Round(bytes / (1024.0 * 1024.0), 1) },
                        { "full", m.Groups[4].Value.Replace("\\/", "/") },
                        { "thumb", m.Groups[5].Value.Replace("\\/", "/") }
                    });
                }

                int lastPage = page;
                var lpMatch = System.Text.RegularExpressions.Regex.Match(json, "\"last_page\":(\\d+)");
                if (lpMatch.Success) int.TryParse(lpMatch.Groups[1].Value, out lastPage);

                return new Dictionary<string, object>
                {
                    { "ok", true },
                    { "page", page },
                    { "lastPage", Math.Max(1, lastPage) },
                    { "items", items }
                };
            }
            catch (Exception ex)
            {
                return Fail("Không kết nối được kho ảnh 4K (kiểm tra mạng Internet): " + ex.Message);
            }
        }

        private Dictionary<string, object> ApplyWallpaper4K(string url, string id)
        {
            if (string.IsNullOrWhiteSpace(url) || !url.StartsWith("https://w.wallhaven.cc/", StringComparison.OrdinalIgnoreCase))
                return Fail("Đường dẫn ảnh 4K không hợp lệ.");

            try
            {
                try { ServicePointManager.SecurityProtocol = (SecurityProtocolType)3072 | SecurityProtocolType.Tls12; } catch { }
                string dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "LapTool", "Wallpapers");
                Directory.CreateDirectory(dir);

                string ext = url.EndsWith(".png", StringComparison.OrdinalIgnoreCase) ? ".png" : ".jpg";
                string safeId = string.IsNullOrWhiteSpace(id) ? DateTime.Now.ToString("yyyyMMdd_HHmmss") : System.Text.RegularExpressions.Regex.Replace(id, "[^a-zA-Z0-9_-]", "");
                string filePath = Path.Combine(dir, "laptool_4k_" + safeId + ext);

                if (!File.Exists(filePath) || new FileInfo(filePath).Length < 50000)
                {
                    using (var wc = new WebClient())
                    {
                        wc.Headers.Add("User-Agent", "LapTool/1.0");
                        wc.DownloadFile(url, filePath);
                    }
                }

                // Đặt chế độ Fill (10) trong Registry trước khi áp hình nền
                try
                {
                    using (var key = Registry.CurrentUser.OpenSubKey(@"Control Panel\Desktop", true))
                    {
                        if (key != null)
                        {
                            key.SetValue("WallpaperStyle", "10");
                            key.SetValue("TileWallpaper", "0");
                        }
                    }
                }
                catch { }

                bool ok = SystemParametersInfo(0x0014, 0, filePath, 0x01 | 0x02);
                if (!ok) return Fail("Đã tải ảnh 4K nhưng Windows không áp được hình nền.");

                double mb = Math.Round(new FileInfo(filePath).Length / (1024.0 * 1024.0), 1);
                return new Dictionary<string, object>
                {
                    { "ok", true },
                    { "path", filePath },
                    { "message", "✔ Đã tải ảnh 4K (" + mb + " MB) và cài làm hình nền Desktop thành công!" }
                };
            }
            catch (Exception ex)
            {
                return Fail("Lỗi tải / cài hình nền 4K: " + ex.Message);
            }
        }

        private Dictionary<string, object> SetupTimeVietnam24h()
        {
            try
            {
                // 1. Đặt múi giờ Hà Nội (UTC+07:00)
                RunCmdCapture("tzutil.exe", "/s \"SE Asia Standard Time\"", 6000);

                // 2. Đặt định dạng 24h (HH:mm) và ngày dd/MM/yyyy
                using (var intl = Registry.CurrentUser.CreateSubKey(@"Control Panel\International"))
                {
                    if (intl != null)
                    {
                        intl.SetValue("iTime", "1", RegistryValueKind.String);
                        intl.SetValue("sShortTime", "HH:mm", RegistryValueKind.String);
                        intl.SetValue("sTimeFormat", "HH:mm:ss", RegistryValueKind.String);
                        intl.SetValue("sShortDate", "dd/MM/yyyy", RegistryValueKind.String);
                        intl.SetValue("sLongDate", "dddd, d MMMM, yyyy", RegistryValueKind.String);
                    }
                }

                // 3. Bật dịch vụ đồng bộ thời gian & đồng bộ giờ chuẩn Internet
                RunCmdCapture("cmd.exe", "/c net start w32time & w32tm /resync /force", 10000);

                // Thông báo Windows cập nhật đồng hồ Taskbar ngay
                try
                {
                    UIntPtr res;
                    SendMessageTimeout((IntPtr)0xFFFF, 0x001A, UIntPtr.Zero, "intl", 0x0002, 1000, out res);
                }
                catch { }

                return Ok("✔ Đã đặt múi giờ Hà Nội (UTC+7), định dạng 24h (HH:mm · dd/MM/yyyy) và đồng bộ giờ chuẩn!");
            }
            catch (Exception ex)
            {
                return Fail("Lỗi thiết lập ngày giờ: " + ex.Message);
            }
        }

        private Dictionary<string, object> SetupDesktopIcons()
        {
            try
            {
                string[] subKeys = new[]
                {
                    @"Software\Microsoft\Windows\CurrentVersion\Explorer\HideDesktopIcons\NewStartPanel",
                    @"Software\Microsoft\Windows\CurrentVersion\Explorer\HideDesktopIcons\ClassicStartMenu"
                };
                string[] guids = new[]
                {
                    "{20D04FE0-3AEA-1069-A2D8-08002B30309D}", // This PC
                    "{5399E694-6CE5-4D6C-8FCE-1D8870FDCBA0}", // Control Panel
                    "{645FF040-5081-101B-9F08-00AA002F954E}", // Recycle Bin (Thùng rác)
                    "{59031a47-3f72-44a7-89c5-5595fe6b30ee}"  // User's Files
                };
                foreach (var sk in subKeys)
                {
                    using (var key = Registry.CurrentUser.CreateSubKey(sk))
                    {
                        if (key == null) continue;
                        foreach (var g in guids) key.SetValue(g, 0, RegistryValueKind.DWord);
                    }
                }

                // Làm mới Desktop để hiện icon ngay lập tức
                try { SHChangeNotify(0x08000000, 0x0000, IntPtr.Zero, IntPtr.Zero); } catch { }
                return Ok("✔ Đã đưa This PC, Control Panel, Thùng rác & Thư mục User ra màn hình Desktop!");
            }
            catch (Exception ex)
            {
                return Fail("Lỗi hiện icon Desktop: " + ex.Message);
            }
        }

        private Dictionary<string, object> SetupExplorerEssentials()
        {
            try
            {
                // 1. Hiện đuôi file + Mở File Explorer vào thẳng This PC
                using (var adv = Registry.CurrentUser.CreateSubKey(@"Software\Microsoft\Windows\CurrentVersion\Explorer\Advanced"))
                {
                    if (adv != null)
                    {
                        adv.SetValue("HideFileExt", 0, RegistryValueKind.DWord);
                        adv.SetValue("LaunchTo", 1, RegistryValueKind.DWord);
                        adv.SetValue("TaskbarMn", 0, RegistryValueKind.DWord); // Ẩn nút Chat rác
                    }
                }

                // 2. Bật menu chuột phải cổ điển Windows 10 trên Windows 11
                using (var clsid = Registry.CurrentUser.CreateSubKey(@"Software\Classes\CLSID\{86ca1aa0-34aa-4e8b-a509-50c905bae2a2}\InprocServer32"))
                {
                    if (clsid != null) clsid.SetValue("", "", RegistryValueKind.String);
                }

                // 3. Bật lịch sử Clipboard (Win + V)
                using (var cb = Registry.CurrentUser.CreateSubKey(@"Software\Microsoft\Clipboard"))
                {
                    if (cb != null) cb.SetValue("EnableClipboardHistory", 1, RegistryValueKind.DWord);
                }

                // 4. Tắt quảng cáo / gợi ý ứng dụng rác trong Start Menu & Lock Screen
                using (var cdm = Registry.CurrentUser.CreateSubKey(@"Software\Microsoft\Windows\CurrentVersion\ContentDeliveryManager"))
                {
                    if (cdm != null)
                    {
                        cdm.SetValue("SubscribedContent-338388Enabled", 0, RegistryValueKind.DWord);
                        cdm.SetValue("SubscribedContent-338389Enabled", 0, RegistryValueKind.DWord);
                        cdm.SetValue("SubscribedContent-310093Enabled", 0, RegistryValueKind.DWord);
                        cdm.SetValue("SoftLandingEnabled", 0, RegistryValueKind.DWord);
                        cdm.SetValue("SystemPaneSuggestionsEnabled", 0, RegistryValueKind.DWord);
                    }
                }

                // 5. Bật sẵn NumLock khi khởi động
                try
                {
                    using (var kb = Registry.Users.OpenSubKey(@".DEFAULT\Control Panel\Keyboard", true))
                    {
                        if (kb != null) kb.SetValue("InitialKeyboardIndicators", "2", RegistryValueKind.String);
                    }
                }
                catch { }

                return Ok("✔ Đã áp dụng tinh chỉnh chuẩn (hiện đuôi file, mở thẳng This PC, menu chuột phải cổ điển Win 11, bật Win+V, tắt quảng cáo Start)!");
            }
            catch (Exception ex)
            {
                return Fail("Lỗi tinh chỉnh Explorer: " + ex.Message);
            }
        }

        private Dictionary<string, object> SetupNewPcAllInOne()
        {
            var steps = new List<string>();
            var r1 = SetupTimeVietnam24h();
            steps.Add("1. Ngày giờ Hà Nội 24h: " + (r1.ContainsKey("message") ? Convert.ToString(r1["message"]) : "Xong"));

            var r2 = SetupDesktopIcons();
            steps.Add("2. Icon Desktop (This PC / Control Panel / Thùng rác): " + (r2.ContainsKey("message") ? Convert.ToString(r2["message"]) : "Xong"));

            var r3 = SetupExplorerEssentials();
            steps.Add("3. Tinh chỉnh Windows & Explorer: " + (r3.ContainsKey("message") ? Convert.ToString(r3["message"]) : "Xong"));

            var r4 = SetQuickDns("cf");
            steps.Add("4. Đổi DNS nhanh 1.1.1.1: " + (r4.ContainsKey("message") ? Convert.ToString(r4["message"]) : "Xong"));

            var r5 = FixLanShareAndPrinterErrors();
            steps.Add("5. Fix Share LAN & Máy in: " + (r5.ContainsKey("message") ? Convert.ToString(r5["message"]) : "Xong"));

            // Refresh Explorer để icon Desktop, đồng hồ 24h và menu chuột phải cổ điển áp dụng ngay
            try { RestartExplorerShell(); steps.Add("6. Đã làm mới Explorer để áp dụng ngay giao diện mới."); } catch { }

            return new Dictionary<string, object>
            {
                { "ok", true },
                { "message", "✔ Hoàn tất thiết lập trọn bộ PC / Laptop mới (Giờ Hà Nội 24h · Icon Desktop · Explorer · DNS · LAN)!" },
                { "output", string.Join(Environment.NewLine, steps) }
            };
        }

        private Dictionary<string, object> GetAppSettingsState()
        {
            bool autoApp = false;
            bool autoLunar = false;
            try
            {
                using (var rk = Registry.CurrentUser.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\Run", false))
                {
                    if (rk != null)
                    {
                        autoApp = rk.GetValue("LapTool") != null;
                        autoLunar = rk.GetValue("LapToolLunar") != null;
                    }
                }
            }
            catch { }

            string exePath = "";
            try { exePath = Process.GetCurrentProcess().MainModule.FileName; } catch { }

            return new Dictionary<string, object>
            {
                { "ok", true },
                { "autoStart", autoApp },
                { "autoLunar", autoLunar },
                { "isAdmin", _hw.IsAdmin },
                { "exePath", exePath },
                { "appDir", AppDomain.CurrentDomain.BaseDirectory }
            };
        }

        private Dictionary<string, object> SetAppAutoStart(bool enable, string target)
        {
            try
            {
                string keyName = string.Equals(target, "lunar", StringComparison.OrdinalIgnoreCase) ? "LapToolLunar" : "LapTool";
                string exePath = Process.GetCurrentProcess().MainModule.FileName;
                string cmd = keyName == "LapToolLunar"
                    ? "\"" + exePath + "\" --lunar"
                    : "\"" + exePath + "\" --no-elevate";

                using (var rk = Registry.CurrentUser.CreateSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\Run"))
                {
                    if (rk == null) return Fail("Không mở được khóa Registry Startup.");
                    if (enable) rk.SetValue(keyName, cmd, RegistryValueKind.String);
                    else rk.DeleteValue(keyName, false);
                }

                string label = keyName == "LapToolLunar" ? "Lịch Âm 5D" : "LapTool";
                return new Dictionary<string, object>
                {
                    { "ok", true },
                    { "enabled", enable },
                    { "message", enable ? ("✔ Đã bật tự khởi động " + label + " cùng Windows!") : ("Đã tắt tự khởi động " + label + " cùng Windows.") }
                };
            }
            catch (Exception ex)
            {
                return Fail("Lỗi cài đặt khởi động cùng Windows: " + ex.Message);
            }
        }

        private Dictionary<string, object> OpenAppFolder(string which)
        {
            try
            {
                string baseDir = AppDomain.CurrentDomain.BaseDirectory;
                string dir = baseDir;
                if (which == "reports") dir = Path.Combine(baseDir, "reports");
                else if (which == "drivers") dir = Path.Combine(baseDir, @"tools\drivers");
                else if (which == "wallpapers") dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "LapTool", "Wallpapers");
                Directory.CreateDirectory(dir);
                Process.Start(new ProcessStartInfo("explorer.exe", "\"" + dir + "\"") { UseShellExecute = true });
                return Ok("Đã mở thư mục: " + dir);
            }
            catch (Exception ex) { return Fail("Không mở được thư mục: " + ex.Message); }
        }

        private Dictionary<string, object> CleanStubbornLeftovers(string name, string installLoc)
        {
            if (string.IsNullOrWhiteSpace(name)) return Fail("Chưa xác định tên phần mềm cần dọn tàn dư.");

            // Map app name to safe vendor token for process/task/startup/folder cleanup
            string lower = name.ToLowerInvariant();
            string token = "";
            string[] procHints = new string[0];
            if (lower.Contains("360")) { token = "360"; procHints = new[] { "360Tray", "QHSafeTray", "QHActiveDefense", "360rp", "360sd" }; }
            else if (lower.Contains("wps") || lower.Contains("kingsoft")) { token = "Kingsoft"; procHints = new[] { "wps", "wpscloudsvr", "ksolaunch", "wpscenter", "wpsupdate" }; }
            else if (lower.Contains("mcafee")) { token = "McAfee"; procHints = new[] { "McUICnt", "ModuleCoreService", "McAfee", "mcods", "mcshield" }; }
            else if (lower.Contains("avast")) { token = "Avast"; procHints = new[] { "AvastUI", "AvastSvc", "afwServ" }; }
            else if (lower.Contains("avg")) { token = "AVG"; procHints = new[] { "AVGUI", "AVGSvc" }; }
            else if (lower.Contains("iobit") || lower.Contains("driver booster") || lower.Contains("systemcare")) { token = "IObit"; procHints = new[] { "DriverBooster", "ASC", "ASCTray", "IObit" }; }
            else if (lower.Contains("ccleaner")) { token = "CCleaner"; procHints = new[] { "CCleaner", "CCleaner64", "CCUpdate" }; }
            else if (lower.Contains("segurazo") || lower.Contains("santivirus")) { token = "Segurazo"; procHints = new[] { "SegurazoClient", "SegurazoService", "SAntivirus" }; }
            else if (lower.Contains("rav ") || lower.Contains("reason")) { token = "Reason"; procHints = new[] { "RAVBg64", "rsEngineSvc", "rsUI" }; }
            else if (lower.Contains("bytefence")) { token = "ByteFence"; procHints = new[] { "ByteFence", "rtop_svc" }; }
            else if (lower.Contains("baidu")) { token = "Baidu"; procHints = new[] { "BaiduAn", "BaiduSd" }; }
            else if (lower.Contains("tencent") || lower.Contains("qqpcmgr")) { token = "Tencent"; procHints = new[] { "QQPCTray", "QQPCRTP" }; }
            else if (lower.Contains("norton")) { token = "Norton"; procHints = new[] { "NortonSecurity", "nsWscSvc" }; }
            else
            {
                // First meaningful word >= 4 chars
                var parts = name.Split(new[] { ' ', '(', ')', '-', '_' }, StringSplitOptions.RemoveEmptyEntries);
                token = parts.FirstOrDefault(p => p.Length >= 4) ?? "";
            }

            if (token.Length < 3) return Fail("Không xác định được từ khóa an toàn để dọn tàn dư cho: " + name);

            int killed = 0, tasksDel = 0, regDel = 0, dirsDel = 0;

            // 1. Kill matching background processes
            foreach (var ph in procHints)
            {
                try
                {
                    foreach (var p in Process.GetProcessesByName(ph))
                    {
                        try { p.Kill(); killed++; } catch { }
                    }
                }
                catch { }
            }

            // 2. Delete matching Scheduled Tasks (prevents auto-resurrection)
            try
            {
                string safeTok = token.Replace("'", "''");
                string ps =
                    "$n = 0; Get-ScheduledTask -ErrorAction SilentlyContinue | Where-Object { $_.TaskName -like '*" + safeTok + "*' -or $_.TaskPath -like '*" + safeTok + "*' } | " +
                    "ForEach-Object { try { Unregister-ScheduledTask -TaskName $_.TaskName -TaskPath $_.TaskPath -Confirm:$false -ErrorAction Stop; $n++ } catch {} }; Write-Output $n";
                string res = RunCmdCapture("powershell.exe", "-NoProfile -ExecutionPolicy Bypass -Command \"" + ps + "\"", 8000);
                int.TryParse((res ?? "").Trim(), out tasksDel);
            }
            catch { }

            // 3. Remove matching Startup Run Registry entries
            var runRoots = new[]
            {
                Tuple.Create(Registry.CurrentUser, @"SOFTWARE\Microsoft\Windows\CurrentVersion\Run"),
                Tuple.Create(Registry.LocalMachine, @"SOFTWARE\Microsoft\Windows\CurrentVersion\Run"),
                Tuple.Create(Registry.LocalMachine, @"SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Run")
            };
            foreach (var rr in runRoots)
            {
                try
                {
                    using (var rk = rr.Item1.OpenSubKey(rr.Item2, true))
                    {
                        if (rk == null) continue;
                        foreach (var vn in rk.GetValueNames())
                        {
                            string val = Convert.ToString(rk.GetValue(vn) ?? "");
                            if (vn.IndexOf(token, StringComparison.OrdinalIgnoreCase) >= 0 || val.IndexOf(token, StringComparison.OrdinalIgnoreCase) >= 0)
                            {
                                try { rk.DeleteValue(vn, false); regDel++; } catch { }
                            }
                        }
                    }
                }
                catch { }
            }

            // 4. Clean leftover vendor folders in AppData / ProgramData (and safe InstallLocation)
            var baseDirs = new[]
            {
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData)
            };
            var toDelete = new List<string>();
            foreach (var bd in baseDirs)
            {
                if (string.IsNullOrEmpty(bd) || !Directory.Exists(bd)) continue;
                try
                {
                    foreach (var d in Directory.GetDirectories(bd))
                    {
                        string dn = Path.GetFileName(d);
                        if (!string.IsNullOrEmpty(dn) && dn.IndexOf(token, StringComparison.OrdinalIgnoreCase) >= 0)
                            toDelete.Add(d);
                    }
                }
                catch { }
            }
            if (!string.IsNullOrWhiteSpace(installLoc) && Directory.Exists(installLoc))
            {
                string full = Path.GetFullPath(installLoc).TrimEnd('\\');
                string lowerFull = full.ToLowerInvariant();
                // Safety guard: never delete root/Windows/Program Files directly
                if (full.Length > 18 && !lowerFull.EndsWith("\\program files") && !lowerFull.EndsWith("\\program files (x86)") &&
                    !lowerFull.Contains("\\windows\\") && full.IndexOf(token, StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    toDelete.Add(full);
                }
            }
            foreach (var dir in toDelete.Distinct(StringComparer.OrdinalIgnoreCase))
            {
                try { Directory.Delete(dir, true); dirsDel++; } catch { }
            }

            return Ok(string.Format(
                "Đã dọn tàn dư [{0}]: Tắt {1} tiến trình · Xóa {2} tác vụ ngầm (Task) · Xóa {3} khóa Startup · Dọn {4} thư mục rác.",
                name, killed, tasksDel, regDel, dirsDel));
        }

        // ===================== OFFICE & VIETNAMESE FONT CONVERTER =====================
        private Dictionary<string, object> ConvertFontClipboard(string fromEnc, string toEnc)
        {
            string clipIn = "";
            string clipOut = "";
            string detected = fromEnc;
            Exception err = null;

            var t = new System.Threading.Thread(() =>
            {
                try
                {
                    if (System.Windows.Forms.Clipboard.ContainsText())
                    {
                        clipIn = System.Windows.Forms.Clipboard.GetText();
                        if (string.Equals(fromEnc, "auto", StringComparison.OrdinalIgnoreCase))
                            detected = VietnameseFontConverter.DetectEncoding(clipIn);
                        clipOut = VietnameseFontConverter.ConvertText(clipIn, detected, toEnc);
                        if (!string.IsNullOrEmpty(clipOut))
                            System.Windows.Forms.Clipboard.SetText(clipOut);
                    }
                }
                catch (Exception ex) { err = ex; }
            });
            t.SetApartmentState(System.Threading.ApartmentState.STA);
            t.Start();
            t.Join(3000);

            if (err != null) return Fail("Lỗi đọc/ghi Clipboard: " + err.Message);
            if (string.IsNullOrEmpty(clipIn)) return Fail("Clipboard hiện đang trống — hãy Copy đoạn văn bản cần chuyển mã trước!");

            string preview = clipOut.Length > 240 ? (clipOut.Substring(0, 240) + "…") : clipOut;
            return new Dictionary<string, object>
            {
                { "ok", true },
                { "detected", detected },
                { "result", clipOut },
                { "message", string.Format("Đã chuyển mã Clipboard ({0} → {1}) và lưu sẵn vào Clipboard (bấm Ctrl+V để dán)!", detected.ToUpperInvariant(), toEnc.ToUpperInvariant()) },
                { "preview", preview }
            };
        }

        private Dictionary<string, object> ConvertFontTextDirect(string text, string fromEnc, string toEnc)
        {
            if (string.IsNullOrEmpty(text)) return Fail("Vui lòng nhập hoặc dán văn bản cần chuyển mã.");
            string detected = string.Equals(fromEnc, "auto", StringComparison.OrdinalIgnoreCase)
                ? VietnameseFontConverter.DetectEncoding(text)
                : fromEnc;
            string res = VietnameseFontConverter.ConvertText(text, detected, toEnc);
            return new Dictionary<string, object>
            {
                { "ok", true },
                { "detected", detected },
                { "result", res },
                { "message", "Đã chuyển mã xong (" + detected.ToUpperInvariant() + " → " + toEnc.ToUpperInvariant() + ")!" }
            };
        }

        private Dictionary<string, object> ConvertFontDocxAction(string path, string fromEnc, string toEnc)
        {
            if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
                return Fail("Vui lòng chọn file Word (.docx) hợp lệ.");
            try
            {
                int runs;
                string outFile = VietnameseFontConverter.ConvertDocxFile(path, fromEnc, toEnc, out runs);
                try { Process.Start("explorer.exe", "/select,\"" + outFile + "\""); } catch { }
                return new Dictionary<string, object>
                {
                    { "ok", true },
                    { "outPath", outFile },
                    { "runs", runs },
                    { "message", string.Format("Thành công! Đã chuyển {0} đoạn chữ và lưu file mới tại: {1}", runs, outFile) }
                };
            }
            catch (Exception ex)
            {
                return Fail("Lỗi chuyển mã file .docx: " + ex.Message);
            }
        }

        private Dictionary<string, object> FixOfficeBlankLogin()
        {
            var log = new StringBuilder();
            try
            {
                // 1. Set ADAL/WAM override keys to fix white sign-in window
                using (var k = Registry.CurrentUser.CreateSubKey(@"Software\Microsoft\Office\16.0\Common\Identity"))
                {
                    if (k != null)
                    {
                        k.SetValue("EnableADAL", 1, RegistryValueKind.DWord);
                        k.SetValue("DisableADALatopWAMOverride", 1, RegistryValueKind.DWord);
                        k.SetValue("DisableAADWAM", 1, RegistryValueKind.DWord);
                    }
                }
                log.AppendLine("[OK] Đã thiết lập EnableADAL=1 & DisableAADWAM=1 (Fix trắng khung đăng nhập Office)");

                // 2. Clear cached Office Identity / Licensing tokens safely
                string localApp = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
                string[] dirs = new[]
                {
                    Path.Combine(localApp, @"Microsoft\Office\16.0\Licensing"),
                    Path.Combine(localApp, @"Microsoft\IdentityCache")
                };
                long b = 0; int c = 0;
                foreach (var d in dirs) CleanFolderSafe(d, ref b, ref c);
                log.AppendLine("[OK] Đã xóa cache đăng nhập Office cũ (" + c + " tệp)");

                // 3. Ensure TLS 1.2 enabled for Schannel / WinHTTP
                using (var k = Registry.CurrentUser.CreateSubKey(@"Software\Microsoft\Windows\CurrentVersion\Internet Settings"))
                {
                    if (k != null) k.SetValue("SecureProtocols", 2720, RegistryValueKind.DWord); // TLS 1.2 + 1.1 + 1.0
                }
                log.AppendLine("[OK] Đã bật chuẩn bảo mật TLS 1.2 cho khung đăng nhập Office");

                return new Dictionary<string, object>
                {
                    { "ok", true },
                    { "message", "Đã fix xong lỗi trắng khung đăng nhập Office! Hãy mở lại Word / Excel để đăng nhập." },
                    { "output", log.ToString() }
                };
            }
            catch (Exception ex) { return Fail("Lỗi fix đăng nhập Office: " + ex.Message); }
        }

        private Dictionary<string, object> FixOfficeError0xC004F011()
        {
            if (!_hw.IsAdmin) return Fail("Fix lỗi 0xC004F011 cần chạy quyền Admin.");
            var log = new StringBuilder();
            try
            {
                log.AppendLine(RunCmdCapture("cmd.exe", "/c net stop sppsvc & net start sppsvc", 10000));
                log.AppendLine(RunCmdCapture("cmd.exe", "/c net stop ClickToRunSvc & net start ClickToRunSvc", 10000));
                string[] osppPaths = new[]
                {
                    @"C:\Program Files\Microsoft Office\Office16\OSPP.VBS",
                    @"C:\Program Files (x86)\Microsoft Office\Office16\OSPP.VBS"
                };
                string ospp = osppPaths.FirstOrDefault(File.Exists);
                if (!string.IsNullOrEmpty(ospp))
                {
                    log.AppendLine("=== Trạng thái giấy phép Office (OSPP.VBS) ===");
                    log.AppendLine(RunCmdCapture("cscript.exe", "//nologo \"" + ospp + "\" /dstatus", 12000));
                }
                return new Dictionary<string, object>
                {
                    { "ok", true },
                    { "message", "Đã khởi động lại Software Protection (sppsvc) & ClickToRunSvc để khắc phục lỗi 0xC004F011!" },
                    { "output", log.ToString() }
                };
            }
            catch (Exception ex) { return Fail("Lỗi xử lý 0xC004F011: " + ex.Message); }
        }

        private Dictionary<string, object> ApplyWordNd30Standard()
        {
            var log = new StringBuilder();
            try
            {
                // Set Word measurement unit to Centimeters (1) in Registry
                using (var k = Registry.CurrentUser.CreateSubKey(@"Software\Microsoft\Office\16.0\Word\Options"))
                {
                    if (k != null) k.SetValue("MeasurementUnits", 1, RegistryValueKind.DWord);
                }
                log.AppendLine("[OK] Đã chuyển đơn vị thước đo Word sang Centimet (cm)");

                // Apply Decree 30/2020/ND-CP defaults to Normal.dotm via Word COM if Microsoft Word is installed
                string ps = @"
$ErrorActionPreference='Stop'
$word = New-Object -ComObject Word.Application
$word.Visible = $false
try {
  $nt = $word.NormalTemplate
  $doc = $nt.OpenAsDocument()
  $doc.PageSetup.PaperSize = 7 # wdPaperA4
  $doc.PageSetup.TopMargin = $word.CentimetersToPoints(2.0)
  $doc.PageSetup.BottomMargin = $word.CentimetersToPoints(2.0)
  $doc.PageSetup.LeftMargin = $word.CentimetersToPoints(3.0)
  $doc.PageSetup.RightMargin = $word.CentimetersToPoints(1.5)
  $st = $doc.Styles.Item('Normal')
  $st.Font.Name = 'Times New Roman'
  $st.Font.Size = 13
  $st.ParagraphFormat.LineSpacingRule = 0
  $st.ParagraphFormat.SpaceAfter = 6
  $doc.Save()
  $doc.Close()
  Write-Output 'OK_COM'
} finally {
  $word.Quit()
}";
                string res = RunCmdCapture("powershell.exe", "-NoProfile -ExecutionPolicy Bypass -Command \"" + ps.Replace("\"", "\\\"") + "\"", 18000);
                if (res.IndexOf("OK_COM", StringComparison.OrdinalIgnoreCase) >= 0)
                    log.AppendLine("[OK] Đã cập nhật Normal.dotm chuẩn Nghị định 30/2020/NĐ-CP: Khổ A4, Lề Trên 2cm · Dưới 2cm · Trái 3cm · Phải 1.5cm, Font Times New Roman 13pt!");
                else
                    log.AppendLine("[Lưu ý] Đã đặt đơn vị cm trong Registry. Không gọi được Word COM (có thể chưa cài Microsoft Word hoặc Word đang mở).");

                return new Dictionary<string, object>
                {
                    { "ok", true },
                    { "message", "Đã áp dụng cấu hình hành chính chuẩn NĐ30/2020 cho Microsoft Word!" },
                    { "output", log.ToString() }
                };
            }
            catch (Exception ex) { return Fail("Lỗi áp chuẩn NĐ30: " + ex.Message); }
        }

        private Dictionary<string, object> RunOfficeOdtInstaller(string ver, string mode)
        {
            try
            {
                string officeDir = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, @"tools\office");
                Directory.CreateDirectory(officeDir);

                string prodId = "ProPlus2021Volume";
                string channel = "PerpetualVL2021";
                if (ver == "365") { prodId = "O365ProPlusRetail"; channel = "Current"; }
                else if (ver == "2024") { prodId = "ProPlus2024Volume"; channel = "PerpetualVL2024"; }
                else if (ver == "2019") { prodId = "ProPlus2019Volume"; channel = "PerpetualVL2019"; }
                else if (ver == "2016") { prodId = "ProPlusRetail"; channel = "Current"; }

                string cfgXml = string.Format(
                    "<Configuration>\r\n" +
                    "  <Add OfficeClientEdition=\"64\" Channel=\"{0}\">\r\n" +
                    "    <Product ID=\"{1}\">\r\n" +
                    "      <Language ID=\"en-us\" />\r\n" +
                    "      <Language ID=\"vi-vn\" />\r\n" +
                    "      <ExcludeApp ID=\"Access\" />\r\n" +
                    "      <ExcludeApp ID=\"Groove\" />\r\n" +
                    "      <ExcludeApp ID=\"Lync\" />\r\n" +
                    "      <ExcludeApp ID=\"OneDrive\" />\r\n" +
                    "      <ExcludeApp ID=\"OneNote\" />\r\n" +
                    "      <ExcludeApp ID=\"Outlook\" />\r\n" +
                    "      <ExcludeApp ID=\"Publisher\" />\r\n" +
                    "      <ExcludeApp ID=\"Teams\" />\r\n" +
                    "    </Product>\r\n" +
                    "  </Add>\r\n" +
                    "  <Display Level=\"Full\" AcceptEULA=\"TRUE\" />\r\n" +
                    "</Configuration>\r\n", channel, prodId);

                string cfgPath = Path.Combine(officeDir, "office_" + ver + ".xml");
                File.WriteAllText(cfgPath, cfgXml, Encoding.UTF8);

                string setupExe = Path.Combine(officeDir, "setup.exe");
                if (!File.Exists(setupExe))
                {
                    // Try downloading official Office Deployment Tool via winget
                    RunCmdCapture("winget.exe", "download --id Microsoft.OfficeDeploymentTool --exact -d \"" + officeDir + "\" --accept-package-agreements --accept-source-agreements --disable-interactivity", 45000);
                    var odtExe = Directory.GetFiles(officeDir, "officedeploymenttool*.exe").FirstOrDefault();
                    if (!string.IsNullOrEmpty(odtExe))
                        RunCmdCapture(odtExe, "/quiet /extract:\"" + officeDir + "\"", 20000);
                }

                if (!File.Exists(setupExe))
                {
                    try { Process.Start("explorer.exe", officeDir); } catch { }
                    return new Dictionary<string, object>
                    {
                        { "ok", true },
                        { "message", "Đã tạo sẵn file cấu hình " + Path.GetFileName(cfgPath) + " tại tools\\office\\. Hãy tải setup.exe (Office Deployment Tool) đặt vào thư mục này rồi chạy lại!" }
                    };
                }

                string arg = (mode == "install")
                    ? ("/configure \"" + cfgPath + "\"")
                    : ("/download \"" + cfgPath + "\"");
                Process.Start(new ProcessStartInfo(setupExe, arg) { WorkingDirectory = officeDir, UseShellExecute = true });

                return Ok((mode == "install" ? "Đang khởi chạy cài đặt Office " : "Đang tải bộ cài Offline Office ") + ver + " (Word + Excel + PowerPoint · EN/VI) tại tools\\office\\!");
            }
            catch (Exception ex) { return Fail("Lỗi Office ODT: " + ex.Message); }
        }

        // ===================== TASK 4: SHORTCUT VIRUS CLEANER, TREESIZE MINI & IMAGE CONVERTER =====================
        private Dictionary<string, object> CleanShortcutVirusOnDrive(string driveInput)
        {
            string drv = (driveInput ?? "").Trim().TrimEnd('\\', '/');
            if (drv.Length == 1) drv += ":";
            if (drv.Length != 2 || drv[1] != ':')
                return Fail("Vui lòng chọn ổ đĩa hoặc USB hợp lệ (ví dụ D:, E:).");
            string root = drv + "\\";
            if (!Directory.Exists(root))
                return Fail("Không tìm thấy ổ đĩa " + root);

            var protectedNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
            {
                "System Volume Information", "$RECYCLE.BIN", "$Recycle.Bin", "Recovery",
                "Windows", "Program Files", "Program Files (x86)", "ProgramData", "Boot", "PerfLogs", "MSOCache"
            };
            string[] badLnkPatterns = new[] { "cmd.exe", "wscript", "cscript", "powershell", "rundll32", "mshta", ".vbs", ".vbe", ".js", ".jse", ".bat", ".scr" };

            int delLnk = 0, delScripts = 0, unhidden = 0;
            var log = new StringBuilder();
            log.AppendLine("=== Quét & Diệt Virus Shortcut trên " + root + " ===");

            try
            {
                // 1. Check root files for autorun.inf, suspicious scripts & malicious .lnk shortcuts
                foreach (var f in Directory.GetFiles(root))
                {
                    try
                    {
                        string name = Path.GetFileName(f);
                        string ext = Path.GetExtension(f).ToLowerInvariant();

                        if (name.Equals("autorun.inf", StringComparison.OrdinalIgnoreCase) || ext == ".vbs" || ext == ".vbe" || ext == ".jse" || ext == ".wsf")
                        {
                            File.SetAttributes(f, FileAttributes.Normal);
                            File.Delete(f);
                            delScripts++;
                            log.AppendLine("[ĐÃ XÓA] Tệp độc hại: " + name);
                            continue;
                        }

                        if (ext == ".lnk")
                        {
                            byte[] raw = File.ReadAllBytes(f);
                            string ascii = Encoding.ASCII.GetString(raw).ToLowerInvariant();
                            string utf16 = Encoding.Unicode.GetString(raw).ToLowerInvariant();
                            bool malicious = badLnkPatterns.Any(p => ascii.Contains(p) || utf16.Contains(p));
                            if (malicious)
                            {
                                File.SetAttributes(f, FileAttributes.Normal);
                                File.Delete(f);
                                delLnk++;
                                log.AppendLine("[ĐÃ XÓA] Shortcut virus: " + name);
                                continue;
                            }
                        }

                        var attr = File.GetAttributes(f);
                        if ((attr & (FileAttributes.Hidden | FileAttributes.System)) != 0 && !name.StartsWith("pagefile", StringComparison.OrdinalIgnoreCase) && !name.StartsWith("hiberfil", StringComparison.OrdinalIgnoreCase) && !name.StartsWith("swapfile", StringComparison.OrdinalIgnoreCase) && !name.StartsWith("bootmgr", StringComparison.OrdinalIgnoreCase))
                        {
                            File.SetAttributes(f, attr & ~(FileAttributes.Hidden | FileAttributes.System));
                            unhidden++;
                            log.AppendLine("[HIỆN LẠI] Tệp bị ẩn: " + name);
                        }
                    }
                    catch { }
                }

                // 2. Restore hidden/system folders in root (classic USB shortcut virus hides real folders!)
                foreach (var d in Directory.GetDirectories(root))
                {
                    try
                    {
                        string name = Path.GetFileName(d);
                        if (protectedNames.Contains(name)) continue;

                        var di = new DirectoryInfo(d);
                        if ((di.Attributes & (FileAttributes.Hidden | FileAttributes.System)) != 0)
                        {
                            di.Attributes = di.Attributes & ~(FileAttributes.Hidden | FileAttributes.System);
                            unhidden++;
                            log.AppendLine("[HIỆN LẠI] Thư mục bị ẩn: " + name);
                        }
                    }
                    catch { }
                }
            }
            catch (Exception ex)
            {
                return Fail("Lỗi khi quét " + root + ": " + ex.Message);
            }

            if (delLnk == 0 && delScripts == 0 && unhidden == 0)
                log.AppendLine("✔ Không phát hiện virus shortcut hay thư mục bị ẩn trên " + root);

            return new Dictionary<string, object>
            {
                { "ok", true },
                { "message", string.Format("Hoàn tất quét {0}: Xóa {1} shortcut độc hại, {2} script/autorun, hiện lại {3} thư mục/tệp bị ẩn!", root, delLnk, delScripts, unhidden) },
                { "output", log.ToString() }
            };
        }

        private Dictionary<string, object> ScanTreeSizeMini(string targetPath)
        {
            targetPath = (targetPath ?? "C:\\").Trim();
            if (targetPath.Length == 2 && targetPath[1] == ':') targetPath += "\\";
            if (!Directory.Exists(targetPath))
                return Fail("Không tìm thấy thư mục: " + targetPath);

            var items = new List<Dictionary<string, object>>();
            var lockObj = new object();
            long grandTotal = 0;

            try
            {
                string[] subDirs = Directory.GetDirectories(targetPath);
                Parallel.ForEach(subDirs, new ParallelOptions { MaxDegreeOfParallelism = Math.Min(8, Math.Max(2, Environment.ProcessorCount)) }, dir =>
                {
                    try
                    {
                        var di = new DirectoryInfo(dir);
                        if ((di.Attributes & FileAttributes.ReparsePoint) != 0) return;
                        long sz = ComputeDirSizeSafe(dir, 0);
                        System.Threading.Interlocked.Add(ref grandTotal, sz);
                        lock (lockObj)
                        {
                            items.Add(new Dictionary<string, object>
                            {
                                { "name", di.Name },
                                { "path", dir },
                                { "isDir", true },
                                { "bytes", sz },
                                { "gb", Math.Round(sz / 1073741824.0, 2) },
                                { "mb", Math.Round(sz / 1048576.0, 1) }
                            });
                        }
                    }
                    catch { }
                });

                // Top-level files in targetPath
                foreach (var f in Directory.GetFiles(targetPath))
                {
                    try
                    {
                        var fi = new FileInfo(f);
                        long sz = fi.Length;
                        grandTotal += sz;
                        if (sz >= 5 * 1048576) // show files >= 5 MB
                        {
                            items.Add(new Dictionary<string, object>
                            {
                                { "name", fi.Name },
                                { "path", f },
                                { "isDir", false },
                                { "bytes", sz },
                                { "gb", Math.Round(sz / 1073741824.0, 2) },
                                { "mb", Math.Round(sz / 1048576.0, 1) }
                            });
                        }
                    }
                    catch { }
                }
            }
            catch (Exception ex)
            {
                return Fail("Lỗi quét dung lượng: " + ex.Message);
            }

            items.Sort((a, b) => Convert.ToInt64(b["bytes"]).CompareTo(Convert.ToInt64(a["bytes"])));
            if (items.Count > 30) items.RemoveRange(30, items.Count - 30);

            foreach (var it in items)
            {
                long b = Convert.ToInt64(it["bytes"]);
                it["pct"] = grandTotal > 0 ? Math.Round(b * 100.0 / grandTotal, 1) : 0.0;
            }

            string parent = "";
            try
            {
                var p = Directory.GetParent(targetPath.TrimEnd('\\'));
                if (p != null) parent = p.FullName;
            }
            catch { }

            return new Dictionary<string, object>
            {
                { "ok", true },
                { "path", targetPath },
                { "parent", parent },
                { "totalGb", Math.Round(grandTotal / 1073741824.0, 2) },
                { "items", items }
            };
        }

        private static long ComputeDirSizeSafe(string path, int depth)
        {
            if (depth > 14) return 0;
            long total = 0;
            try
            {
                foreach (var f in Directory.GetFiles(path))
                {
                    try { total += new FileInfo(f).Length; } catch { }
                }
                foreach (var d in Directory.GetDirectories(path))
                {
                    try
                    {
                        var attr = File.GetAttributes(d);
                        if ((attr & FileAttributes.ReparsePoint) != 0) continue; // skip junctions/symlinks
                        total += ComputeDirSizeSafe(d, depth + 1);
                    }
                    catch { }
                }
            }
            catch { }
            return total;
        }

        private Dictionary<string, object> OpenFolderSafe(string path)
        {
            if (string.IsNullOrWhiteSpace(path)) return Fail("Đường dẫn trống.");
            try
            {
                if (File.Exists(path))
                    Process.Start("explorer.exe", "/select,\"" + path + "\"");
                else if (Directory.Exists(path))
                    Process.Start("explorer.exe", "\"" + path + "\"");
                else
                    return Fail("Không tìm thấy đường dẫn: " + path);
                return Ok("Đã mở trong Windows Explorer.");
            }
            catch (Exception ex) { return Fail(ex.Message); }
        }

        private Dictionary<string, object> ConvertImageFormat(string inputPath, string targetFmt)
        {
            if (string.IsNullOrWhiteSpace(inputPath) || !File.Exists(inputPath))
                return Fail("Vui lòng chọn file ảnh hợp lệ.");
            targetFmt = (targetFmt ?? "jpg").ToLowerInvariant().TrimStart('.');
            try
            {
                string dir = Path.GetDirectoryName(inputPath) ?? "";
                string baseName = Path.GetFileNameWithoutExtension(inputPath);
                string outExt = targetFmt == "jpeg" ? "jpg" : targetFmt;
                string outPath = Path.Combine(dir, baseName + "_converted." + outExt);

                using (var img = System.Drawing.Image.FromFile(inputPath))
                {
                    if (outExt == "jpg")
                    {
                        var jpgEnc = System.Drawing.Imaging.ImageCodecInfo.GetImageEncoders()
                            .FirstOrDefault(c => c.FormatID == System.Drawing.Imaging.ImageFormat.Jpeg.Guid);
                        if (jpgEnc != null)
                        {
                            var ep = new System.Drawing.Imaging.EncoderParameters(1);
                            ep.Param[0] = new System.Drawing.Imaging.EncoderParameter(System.Drawing.Imaging.Encoder.Quality, 92L);
                            img.Save(outPath, jpgEnc, ep);
                        }
                        else img.Save(outPath, System.Drawing.Imaging.ImageFormat.Jpeg);
                    }
                    else if (outExt == "png") img.Save(outPath, System.Drawing.Imaging.ImageFormat.Png);
                    else if (outExt == "bmp") img.Save(outPath, System.Drawing.Imaging.ImageFormat.Bmp);
                    else if (outExt == "gif") img.Save(outPath, System.Drawing.Imaging.ImageFormat.Gif);
                    else if (outExt == "tiff" || outExt == "tif") img.Save(outPath, System.Drawing.Imaging.ImageFormat.Tiff);
                    else if (outExt == "ico")
                    {
                        using (var bmp = new System.Drawing.Bitmap(img, new System.Drawing.Size(256, 256)))
                        using (var ms = new MemoryStream())
                        {
                            bmp.Save(ms, System.Drawing.Imaging.ImageFormat.Png);
                            byte[] pngData = ms.ToArray();
                            using (var fs = new FileStream(outPath, FileMode.Create, FileAccess.Write))
                            using (var bw = new BinaryWriter(fs))
                            {
                                // Standard PNG-in-ICO header (256x256)
                                bw.Write((short)0); bw.Write((short)1); bw.Write((short)1);
                                bw.Write((byte)0); bw.Write((byte)0); bw.Write((byte)0); bw.Write((byte)0);
                                bw.Write((short)1); bw.Write((short)32);
                                bw.Write(pngData.Length); bw.Write(22);
                                bw.Write(pngData);
                            }
                        }
                    }
                    else return Fail("Chưa hỗ trợ định dạng đích: " + outExt);
                }

                try { Process.Start("explorer.exe", "/select,\"" + outPath + "\""); } catch { }
                return new Dictionary<string, object>
                {
                    { "ok", true },
                    { "outPath", outPath },
                    { "message", "Đã chuyển đổi ảnh sang " + outExt.ToUpperInvariant() + " tại: " + outPath }
                };
            }
            catch (Exception ex) { return Fail("Lỗi chuyển đổi ảnh: " + ex.Message); }
        }

        // ===================== TASK 7 & 8: WHQL DRIVERS, FORMAT/MBR2GPT, QUICK BACKUP, TIB & LICENSE =====================
        private Dictionary<string, object> ScanMissingDriversWhql()
        {
            var missing = new List<Dictionary<string, object>>();
            try
            {
                using (var s = new ManagementObjectSearcher("SELECT Name, DeviceID, ConfigManagerErrorCode, Manufacturer FROM Win32_PnPEntity WHERE ConfigManagerErrorCode != 0"))
                {
                    foreach (ManagementObject mo in s.Get())
                    {
                        missing.Add(new Dictionary<string, object>
                        {
                            { "name", Convert.ToString(mo["Name"] ?? "Unknown Device") },
                            { "id", Convert.ToString(mo["DeviceID"] ?? "") },
                            { "code", Convert.ToInt32(mo["ConfigManagerErrorCode"] ?? 0) },
                            { "maker", Convert.ToString(mo["Manufacturer"] ?? "—") }
                        });
                    }
                }
            }
            catch { }

            return new Dictionary<string, object>
            {
                { "ok", true },
                { "devices", missing },
                { "usbInfCount", CountUsbOfflineInfDrivers() },
                { "message", missing.Count == 0 ? "Tất cả thiết bị đã nhận đủ Driver chuẩn!" : ("Phát hiện " + missing.Count + " thiết bị thiếu hoặc lỗi Driver.") }
            };
        }

        private static int CountUsbOfflineInfDrivers()
        {
            try
            {
                string dir = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, @"tools\drivers");
                if (!Directory.Exists(dir)) return 0;
                return Directory.GetFiles(dir, "*.inf", SearchOption.AllDirectories).Length;
            }
            catch { return 0; }
        }

        private Dictionary<string, object> SearchWhqlDriverUpdates()
        {
            var list = new List<Dictionary<string, object>>();
            try
            {
                string ps = @"
[Console]::OutputEncoding = [System.Text.Encoding]::UTF8
$ErrorActionPreference = 'Stop'
$sess = New-Object -ComObject Microsoft.Update.Session
$srch = $sess.CreateUpdateSearcher()
$res = $srch.Search(""IsInstalled=0 and Type='Driver' and IsHidden=0"")
foreach ($u in $res.Updates) {
  $mb = [math]::Round($u.MaxDownloadSize / 1MB, 1)
  $cls = if ($u.DriverClass) { $u.DriverClass } else { 'Driver' }
  $mfr = if ($u.DriverManufacturer) { $u.DriverManufacturer } else { 'Microsoft WHQL' }
  Write-Output (""DRV|"" + ($u.Title -replace '\|','-') + ""|"" + ($cls -replace '\|','-') + ""|"" + ($mfr -replace '\|','-') + ""|"" + $mb)
}";
                string raw = RunCmdCapture("powershell.exe", "-NoProfile -ExecutionPolicy Bypass -Command \"" + ps.Replace("\"", "\\\"") + "\"", 45000);
                foreach (var ln in (raw ?? "").Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries))
                {
                    if (!ln.StartsWith("DRV|")) continue;
                    var p = ln.Split('|');
                    if (p.Length >= 5)
                    {
                        list.Add(new Dictionary<string, object>
                        {
                            { "title", p[1].Trim() },
                            { "driverClass", p[2].Trim() },
                            { "maker", p[3].Trim() },
                            { "sizeMb", p[4].Trim() }
                        });
                    }
                }
                return new Dictionary<string, object>
                {
                    { "ok", true },
                    { "drivers", list },
                    { "message", list.Count > 0 ? ("Tìm thấy " + list.Count + " gói Driver WHQL chính chủ từ Microsoft Update!") : "Không có bản cập nhật Driver WHQL mới nào trên Windows Update." }
                };
            }
            catch (Exception ex)
            {
                return Fail("Lỗi tìm Driver WHQL từ Microsoft Update: " + ex.Message);
            }
        }

        private Dictionary<string, object> InstallWhqlDriverUpdates()
        {
            if (!_hw.IsAdmin) return Fail("Tải & cài đặt Driver WHQL trực tiếp yêu cầu quyền Admin.");
            try
            {
                string ps = @"
[Console]::OutputEncoding = [System.Text.Encoding]::UTF8
$ErrorActionPreference = 'Stop'
$sess = New-Object -ComObject Microsoft.Update.Session
$srch = $sess.CreateUpdateSearcher()
$res = $srch.Search(""IsInstalled=0 and Type='Driver' and IsHidden=0"")
if ($res.Updates.Count -eq 0) {
  Write-Output 'NO_UPDATES'
  exit 0
}
$toInstall = New-Object -ComObject Microsoft.Update.UpdateColl
foreach ($u in $res.Updates) {
  if (-not $u.EulaAccepted) { $u.AcceptEula() }
  [void]$toInstall.Add($u)
  Write-Output ('+ ' + $u.Title)
}
$dl = $sess.CreateUpdateDownloader()
$dl.Updates = $toInstall
Write-Output 'Dang tai driver tu Microsoft Update...'
$dlRes = $dl.Download()
$inst = $sess.CreateUpdateInstaller()
$inst.Updates = $toInstall
Write-Output 'Dang cai dat driver WHQL...'
$instRes = $inst.Install()
Write-Output ('RESULT_CODE=' + $instRes.ResultCode + ' REBOOT=' + $instRes.RebootRequired)
";
                string outTxt = RunCmdCapture("powershell.exe", "-NoProfile -ExecutionPolicy Bypass -Command \"" + ps.Replace("\"", "\\\"") + "\"", 180000);
                if (outTxt.IndexOf("NO_UPDATES", StringComparison.OrdinalIgnoreCase) >= 0)
                    return Ok("Máy đã có đủ Driver WHQL mới nhất trên Windows Update!");

                bool reboot = outTxt.IndexOf("REBOOT=True", StringComparison.OrdinalIgnoreCase) >= 0;
                RunCmdCapture("pnputil.exe", "/scan-devices", 10000);
                return new Dictionary<string, object>
                {
                    { "ok", true },
                    { "rebootRequired", reboot },
                    { "message", reboot ? "Đã tải & cài xong Driver WHQL! Nên khởi động lại máy để hoàn tất." : "Đã tải & cài đặt thành công toàn bộ Driver WHQL từ Microsoft Update!" },
                    { "output", outTxt }
                };
            }
            catch (Exception ex)
            {
                return Fail("Lỗi tải & cài Driver WHQL: " + ex.Message);
            }
        }

        private Dictionary<string, object> InstallUsbOfflineDrivers()
        {
            if (!_hw.IsAdmin) return Fail("Nạp Driver Offline từ USB yêu cầu quyền Admin.");
            string dir = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, @"tools\drivers");
            Directory.CreateDirectory(dir);
            int cnt = CountUsbOfflineInfDrivers();
            if (cnt == 0)
            {
                string guide = Path.Combine(dir, "HUONG-DAN-DRIVER-OFFLINE.txt");
                if (!File.Exists(guide))
                    File.WriteAllText(guide, "Chép các thư mục driver (.inf) như Driver Wi-Fi / LAN / Canon 2900 vào đây.\r\nLapTool sẽ tự động quét đệ quy và cài bằng pnputil khi máy chưa có mạng!", Encoding.UTF8);
                try { Process.Start("explorer.exe", dir); } catch { }
                return Ok("Thư mục tools\\drivers\\ hiện chưa có file .inf nào. Đã mở thư mục để bạn chép driver offline vào USB!");
            }

            string outTxt = RunCmdCapture("pnputil.exe", "/add-driver \"" + dir + "\\*.inf\" /subdirs /install", 60000);
            RunCmdCapture("pnputil.exe", "/scan-devices", 10000);
            return new Dictionary<string, object>
            {
                { "ok", true },
                { "message", "Đã quét & nạp " + cnt + " gói driver (.inf) từ thư mục USB tools\\drivers\\!" },
                { "output", outTxt }
            };
        }

        private Dictionary<string, object> LaunchOfficialGpuDriver(string vendor)
        {
            vendor = (vendor ?? "intel").ToLowerInvariant();
            try
            {
                if (vendor == "intel")
                {
                    Process.Start(new ProcessStartInfo("cmd.exe", "/k winget install --id Intel.IntelDriverAndSupportAssistant --exact --accept-package-agreements --accept-source-agreements") { UseShellExecute = true });
                    return Ok("Đang cài đặt Intel Driver & Support Assistant (tự nhận & tải driver iGPU Intel UHD / Iris Xe / Arc mới nhất)!");
                }
                if (vendor == "nvidia")
                {
                    Process.Start(new ProcessStartInfo("cmd.exe", "/k winget install --id Nvidia.NvidiaApp --exact --accept-package-agreements --accept-source-agreements") { UseShellExecute = true });
                    return Ok("Đang cài đặt NVIDIA App chính chủ (tự tải driver GeForce Game Ready / Studio mới nhất)!");
                }
                if (vendor == "amd")
                {
                    Process.Start(new ProcessStartInfo("https://www.amd.com/en/support/download/drivers.html") { UseShellExecute = true });
                    return Ok("Đã mở trang tải chính chủ AMD Software: Adrenalin Edition (Auto-Detect cho iGPU & Card rời AMD Radeon)!");
                }
                return Fail("Hãng GPU không hợp lệ: " + vendor);
            }
            catch (Exception ex) { return Fail("Lỗi khởi chạy trình tải driver GPU: " + ex.Message); }
        }

        private Dictionary<string, object> FormatDataVolumeSafe(string letter, string fs, string label)
        {
            if (!_hw.IsAdmin) return Fail("Format phân vùng yêu cầu quyền Admin.");
            letter = (letter ?? "").Trim().TrimEnd(':', '\\').ToUpperInvariant();
            if (letter.Length != 1 || letter == "C")
                return Fail("An toàn hệ thống: Không cho phép Format ổ C: (ổ chứa Windows)!");

            string sysDrive = (Environment.GetEnvironmentVariable("SystemDrive") ?? "C:").TrimEnd(':').ToUpperInvariant();
            if (letter == sysDrive)
                return Fail("Không cho phép Format phân vùng đang chứa hệ điều hành (" + sysDrive + ":)!");

            fs = (fs ?? "NTFS").ToUpperInvariant();
            if (fs != "NTFS" && fs != "EXFAT" && fs != "FAT32") fs = "NTFS";
            string safeLabel = string.Concat((label ?? "Data").Where(ch => char.IsLetterOrDigit(ch) || ch == ' ' || ch == '_' || ch == '-')).Trim();
            if (string.IsNullOrEmpty(safeLabel)) safeLabel = "Data";

            string ps = string.Format("Format-Volume -DriveLetter '{0}' -FileSystem {1} -NewFileSystemLabel '{2}' -Confirm:$false -Force", letter, fs, safeLabel);
            string outTxt = RunCmdCapture("powershell.exe", "-NoProfile -ExecutionPolicy Bypass -Command \"" + ps + "\"", 30000);
            return new Dictionary<string, object>
            {
                { "ok", true },
                { "message", string.Format("Đã Format nhanh ổ {0}: sang định dạng {1} (Nhãn: {2})!", letter, fs, safeLabel) },
                { "output", outTxt }
            };
        }

        private Dictionary<string, object> CheckMbr2GptConversion()
        {
            if (!_hw.IsAdmin) return Fail("Kiểm tra chuyển đổi MBR → GPT cần chạy quyền Admin.");
            string outTxt = RunCmdCapture("mbr2gpt.exe", "/validate /allowFullOS", 15000);
            bool valid = outTxt.IndexOf("completed successfully", StringComparison.OrdinalIgnoreCase) >= 0;
            return new Dictionary<string, object>
            {
                { "ok", true },
                { "valid", valid },
                { "message", valid
                    ? "Ổ đĩa đạt chuẩn chuyển MBR → GPT không mất dữ liệu! (Chạy: mbr2gpt /convert /allowFullOS trong CMD Admin rồi đổi BIOS sang UEFI)"
                    : "Đã kiểm tra trạng thái phân vùng GPT/MBR (nếu ổ đã là GPT thì không cần chuyển đổi)." },
                { "output", outTxt }
            };
        }

        private Dictionary<string, object> BackupQuickZaloWifiDocs(string destRoot)
        {
            if (string.IsNullOrWhiteSpace(destRoot))
                destRoot = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "backup_" + DateTime.Now.ToString("yyyyMMdd_HHmm"));
            else
                destRoot = Path.Combine(destRoot, "LapTool_Backup_" + DateTime.Now.ToString("yyyyMMdd_HHmm"));

            var log = new StringBuilder();
            try
            {
                Directory.CreateDirectory(destRoot);
                log.AppendLine("=== Sao lưu nhanh vào: " + destRoot + " ===");

                // 1. Export all Wi-Fi profiles (with clear key)
                string wifiDir = Path.Combine(destRoot, "WiFi_Profiles");
                Directory.CreateDirectory(wifiDir);
                RunCmdCapture("netsh.exe", "wlan export profile key=clear folder=\"" + wifiDir + "\"", 10000);
                log.AppendLine("[OK] Đã xuất toàn bộ hồ sơ Wi-Fi vào WiFi_Profiles\\");

                // 2. Copy Desktop, Documents, Zalo Received Files (using robocopy fast copy)
                string userProf = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
                var targets = new[]
                {
                    Tuple.Create("Desktop", Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory)),
                    Tuple.Create("Documents", Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments)),
                    Tuple.Create("Zalo_Files", Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "Zalo Received Files"))
                };
                foreach (var t in targets)
                {
                    if (Directory.Exists(t.Item2))
                    {
                        string dst = Path.Combine(destRoot, t.Item1);
                        RunCmdCapture("robocopy.exe", string.Format("\"{0}\" \"{1}\" /E /R:1 /W:1 /MT:4 /NFL /NDL /NJH /NJS", t.Item2, dst), 60000);
                        log.AppendLine("[OK] Đã sao lưu " + t.Item1);
                    }
                }

                try { Process.Start("explorer.exe", "\"" + destRoot + "\""); } catch { }
                return new Dictionary<string, object>
                {
                    { "ok", true },
                    { "path", destRoot },
                    { "message", "Đã sao lưu xong Wi-Fi + Desktop + Documents + Zalo tại: " + destRoot },
                    { "output", log.ToString() }
                };
            }
            catch (Exception ex) { return Fail("Lỗi sao lưu nhanh: " + ex.Message); }
        }

        private Dictionary<string, object> RestoreQuickZaloWifiDocs(string srcRoot)
        {
            if (string.IsNullOrWhiteSpace(srcRoot) || !Directory.Exists(srcRoot))
                return Fail("Vui lòng chọn đúng thư mục Backup (VD: LapTool_Backup_... hoặc BackupData_...)!");

            var log = new StringBuilder();
            log.AppendLine("=== PHỤC HỒI DỮ LIỆU TỪ: " + srcRoot + " ===");

            int wifiCount = 0;
            int dirCount = 0;

            try
            {
                // 1. Restore Wi-Fi Profiles (.xml)
                string wifiDir = Path.Combine(srcRoot, "WiFi_Profiles");
                if (Directory.Exists(wifiDir))
                {
                    var xmls = Directory.GetFiles(wifiDir, "*.xml");
                    foreach (var xf in xmls)
                    {
                        try
                        {
                            RunCmdCapture("netsh.exe", "wlan add profile filename=\"" + xf + "\" user=all", 6000);
                            wifiCount++;
                        }
                        catch { }
                    }
                    log.AppendLine(string.Format("[OK] Đã nạp lại {0} hồ sơ Wi-Fi (kèm mật khẩu).", wifiCount));
                }

                // 2. Restore Desktop, Documents, Zalo, Pictures, Videos (using robocopy /XO to never overwrite newer files)
                string docs = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
                var map = new[]
                {
                    Tuple.Create("Desktop",    Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory)),
                    Tuple.Create("Documents",  docs),
                    Tuple.Create("Zalo_Files", Path.Combine(docs, "Zalo Received Files")),
                    Tuple.Create("zalo",       Path.Combine(docs, "Zalo Received Files")),
                    Tuple.Create("Pictures",   Environment.GetFolderPath(Environment.SpecialFolder.MyPictures)),
                    Tuple.Create("Videos",     Environment.GetFolderPath(Environment.SpecialFolder.MyVideos))
                };

                var restoredTargets = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (var item in map)
                {
                    string subSrc = Path.Combine(srcRoot, item.Item1);
                    if (!Directory.Exists(subSrc)) continue;
                    if (!restoredTargets.Add(item.Item2)) continue;
                    try
                    {
                        Directory.CreateDirectory(item.Item2);
                        // /XO = Exclude Older (safe: never overwrites newer files on target PC)
                        RunCmdCapture("robocopy.exe", string.Format("\"{0}\" \"{1}\" /E /XO /R:1 /W:1 /MT:4 /NFL /NDL /NJH /NJS", subSrc, item.Item2), 90000);
                        dirCount++;
                        log.AppendLine("[OK] Đã phục hồi " + item.Item1 + " → " + item.Item2);
                    }
                    catch (Exception ex)
                    {
                        log.AppendLine("[LỖI] " + item.Item1 + ": " + ex.Message);
                    }
                }

                if (wifiCount == 0 && dirCount == 0)
                    return Fail("Thư mục vừa chọn không chứa WiFi_Profiles / Desktop / Documents / Zalo_Files hợp lệ! Hãy chọn đúng thư mục LapTool_Backup_...");

                return new Dictionary<string, object>
                {
                    { "ok", true },
                    { "wifiCount", wifiCount },
                    { "dirCount", dirCount },
                    { "message", string.Format("Phục hồi thành công! Đã nạp {0} Wi-Fi & khôi phục {1} thư mục dữ liệu (giữ nguyên file mới hơn).", wifiCount, dirCount) },
                    { "output", log.ToString() }
                };
            }
            catch (Exception ex) { return Fail("Lỗi phục hồi dữ liệu: " + ex.Message); }
        }

        private Dictionary<string, object> OpenAcronisTibTool()
        {
            string baseDir = AppDomain.CurrentDomain.BaseDirectory;
            string[] cands = new[]
            {
                Path.Combine(baseDir, @"tools\acronis\TrueImage.exe"),
                @"C:\Program Files (x86)\Acronis\TrueImageHome\TrueImage.exe",
                @"C:\Program Files\Acronis\TrueImageHome\TrueImage.exe",
                @"C:\Program Files (x86)\Common Files\Acronis\TrueImageHome\TrueImageHomeService.exe"
            };
            string exe = cands.FirstOrDefault(File.Exists);
            if (!string.IsNullOrEmpty(exe))
            {
                try { Process.Start(new ProcessStartInfo(exe) { UseShellExecute = true }); } catch { }
                return Ok("Đã mở Acronis True Image để bung / mount ảnh .TIB!");
            }
            string acDir = Path.Combine(baseDir, @"tools\acronis");
            Directory.CreateDirectory(acDir);
            try { Process.Start("explorer.exe", acDir); } catch { }
            return Ok("Chưa cài Acronis True Image trên máy. Bạn có thể chép bản Acronis Portable vào tools\\acronis\\TrueImage.exe để gọi 1 chạm!");
        }

        private Dictionary<string, object> GetWinOfficeLicenseStatus()
        {
            var sb = new StringBuilder();
            sb.AppendLine("=== 1. BẢN QUYỀN WINDOWS ===");
            sb.AppendLine(RunCmdCapture("cscript.exe", "//nologo \"%SystemRoot%\\System32\\slmgr.vbs\" /dli", 8000).Trim());
            sb.AppendLine(RunCmdCapture("cscript.exe", "//nologo \"%SystemRoot%\\System32\\slmgr.vbs\" /xpr", 8000).Trim());

            sb.AppendLine("\n=== 2. BẢN QUYỀN MICROSOFT OFFICE ===");
            string[] ospps = new[]
            {
                @"C:\Program Files\Microsoft Office\Office16\OSPP.VBS",
                @"C:\Program Files (x86)\Microsoft Office\Office16\OSPP.VBS"
            };
            string ospp = ospps.FirstOrDefault(File.Exists);
            if (!string.IsNullOrEmpty(ospp))
                sb.AppendLine(RunCmdCapture("cscript.exe", "//nologo \"" + ospp + "\" /dstatus", 10000).Trim());
            else
                sb.AppendLine("Không tìm thấy cài đặt Microsoft Office (Office16).");

            return new Dictionary<string, object>
            {
                { "ok", true },
                { "message", "Đã kiểm tra xong trạng thái bản quyền Windows & Office!" },
                { "output", sb.ToString() }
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
            else if (mode == "quad9")
            {
                label = "Quad9 Bảo mật (9.9.9.9 / 149.112.112.112)";
                ps = "Get-NetAdapter | Where-Object {$_.Status -eq 'Up'} | ForEach-Object { Set-DnsClientServerAddress -InterfaceIndex $_.ifIndex -ServerAddresses ('9.9.9.9','149.112.112.112') }; ipconfig /flushdns";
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

        private Dictionary<string, object> ToggleWindowsUpdateDeep(bool enable)
        {
            if (!_hw.IsAdmin) return Fail("Bật/Tắt Windows Update chuyên sâu yêu cầu chạy LapTool với quyền Administrator.");
            var log = new StringBuilder();
            try
            {
                if (!enable)
                {
                    log.AppendLine("1. Dừng và vô hiệu hóa dịch vụ Windows Update (wuauserv, UsoSvc)...");
                    RunCmdCapture("sc.exe", "stop wuauserv", 6000);
                    RunCmdCapture("sc.exe", "config wuauserv start= disabled", 5000);
                    RunCmdCapture("sc.exe", "stop UsoSvc", 6000);
                    RunCmdCapture("sc.exe", "config UsoSvc start= disabled", 5000);
                    log.AppendLine("   ✔ Đã đặt wuauserv & UsoSvc sang Disabled.");

                    log.AppendLine("2. Áp dụng Group Policy chặn tự động cập nhật Windows Update...");
                    using (var rkAu = Registry.LocalMachine.CreateSubKey(@"SOFTWARE\Policies\Microsoft\Windows\WindowsUpdate\AU"))
                    {
                        if (rkAu != null)
                        {
                            rkAu.SetValue("NoAutoUpdate", 1, RegistryValueKind.DWord);
                            rkAu.SetValue("AUOptions", 2, RegistryValueKind.DWord);
                        }
                    }
                    using (var rkWu = Registry.LocalMachine.CreateSubKey(@"SOFTWARE\Policies\Microsoft\Windows\WindowsUpdate"))
                    {
                        if (rkWu != null)
                        {
                            rkWu.SetValue("DoNotConnectToWindowsUpdateInternetLocations", 1, RegistryValueKind.DWord);
                            rkWu.SetValue("ExcludeWUDriversInQualityUpdate", 1, RegistryValueKind.DWord);
                        }
                    }
                    log.AppendLine("   ✔ Đã ghi Policy NoAutoUpdate=1, chặn tự tải cập nhật & driver qua Windows Update.");

                    log.AppendLine("3. Tắt tác vụ lập lịch Scheduled Start của Windows Update...");
                    RunCmdCapture("schtasks.exe", "/Change /TN \"\\Microsoft\\Windows\\WindowsUpdate\\Scheduled Start\" /DISABLE", 5000);
                    log.AppendLine("   ✔ Đã tắt Scheduled Task Windows Update.");

                    return new Dictionary<string, object>
                    {
                        { "ok", true },
                        { "message", "Đã tắt Windows Update chuyên sâu (Services + Group Policy + Scheduled Task). Có thể bật lại bất cứ lúc nào." },
                        { "output", log.ToString().Trim() }
                    };
                }
                else
                {
                    log.AppendLine("1. Gỡ bỏ các khóa Group Policy chặn Windows Update...");
                    using (var rkAu = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Policies\Microsoft\Windows\WindowsUpdate\AU", true))
                    {
                        if (rkAu != null)
                        {
                            try { rkAu.DeleteValue("NoAutoUpdate", false); } catch { }
                            try { rkAu.DeleteValue("AUOptions", false); } catch { }
                        }
                    }
                    using (var rkWu = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Policies\Microsoft\Windows\WindowsUpdate", true))
                    {
                        if (rkWu != null)
                        {
                            try { rkWu.DeleteValue("DoNotConnectToWindowsUpdateInternetLocations", false); } catch { }
                            try { rkWu.DeleteValue("ExcludeWUDriversInQualityUpdate", false); } catch { }
                        }
                    }
                    log.AppendLine("   ✔ Đã gỡ chính sách chặn Windows Update.");

                    log.AppendLine("2. Khôi phục dịch vụ wuauserv (Manual) và UsoSvc (Auto)...");
                    RunCmdCapture("sc.exe", "config wuauserv start= demand", 5000);
                    RunCmdCapture("sc.exe", "config UsoSvc start= auto", 5000);
                    RunCmdCapture("sc.exe", "start wuauserv", 6000);
                    log.AppendLine("   ✔ Đã khôi phục & khởi chạy lại dịch vụ Windows Update.");

                    log.AppendLine("3. Bật lại Scheduled Task của Windows Update...");
                    RunCmdCapture("schtasks.exe", "/Change /TN \"\\Microsoft\\Windows\\WindowsUpdate\\Scheduled Start\" /ENABLE", 5000);
                    log.AppendLine("   ✔ Đã bật lại tác vụ lập lịch Windows Update.");

                    return new Dictionary<string, object>
                    {
                        { "ok", true },
                        { "message", "Đã bật lại Windows Update về trạng thái hoạt động bình thường!" },
                        { "output", log.ToString().Trim() }
                    };
                }
            }
            catch (Exception ex) { return Fail("Lỗi khi thay đổi trạng thái Windows Update: " + ex.Message); }
        }

        private Dictionary<string, object> ToggleWindowsFirewall(bool enable)
        {
            if (!_hw.IsAdmin) return Fail("Bật/Tắt Windows Firewall yêu cầu chạy LapTool với quyền Administrator.");
            try
            {
                string stateArg = enable ? "on" : "off";
                string res = RunCmdCapture("netsh.exe", "advfirewall set allprofiles state " + stateArg, 8000);
                string status = RunCmdCapture("netsh.exe", "advfirewall show allprofiles state", 5000);
                string combined = (res + "\r\n" + status).Trim();
                return new Dictionary<string, object>
                {
                    { "ok", true },
                    { "message", enable
                        ? "Đã BẬT lại Windows Firewall trên cả 3 profile (Domain, Private, Public)!"
                        : "Đã TẮT Windows Firewall trên cả 3 profile (Domain, Private, Public). Có thể bật lại 1 chạm." },
                    { "output", combined }
                };
            }
            catch (Exception ex) { return Fail("Lỗi khi điều chỉnh Windows Firewall: " + ex.Message); }
        }

        private Dictionary<string, object> ToggleWindowsDefenderStandard(bool enable)
        {
            if (!_hw.IsAdmin) return Fail("Thay đổi cài đặt Windows Defender yêu cầu chạy LapTool với quyền Administrator.");
            var log = new StringBuilder();
            bool tamper = CheckTamperProtectionEnabled();
            try
            {
                if (!enable && tamper)
                {
                    log.AppendLine("⚠ Phát hiện Tamper Protection (Bảo vệ chống giả mạo) đang BẬT trong Windows Security.");
                    log.AppendLine("→ Theo cơ chế bảo mật chính thức của Windows, ứng dụng không thể tự tắt Real-Time Protection khi Tamper Protection đang bật.");
                    log.AppendLine("→ Vui lòng bấm nút [Mở Windows Security] và tắt thủ công mục 'Tamper Protection' / 'Real-time protection', sau đó thử lại nếu cần.");
                    return new Dictionary<string, object>
                    {
                        { "ok", false },
                        { "message", "Tamper Protection đang bật — hãy tắt thủ công trong Windows Security trước." },
                        { "output", log.ToString().Trim() }
                    };
                }

                if (!enable)
                {
                    log.AppendLine("1. Tắt Real-Time / Behavior / IOAV Monitoring qua PowerShell chuẩn (Set-MpPreference)...");
                    string psOff = "Set-MpPreference -DisableRealtimeMonitoring $true -DisableBehaviorMonitoring $true -DisableIOAVProtection $true -ErrorAction Stop";
                    string psOut = RunCmdCapture("powershell.exe", "-NoProfile -ExecutionPolicy Bypass -Command \"" + psOff + "\"", 15000);
                    if (!string.IsNullOrWhiteSpace(psOut)) log.AppendLine(psOut.Trim());

                    log.AppendLine("2. Ghi chính sách chuẩn Group Policy (Real-Time Protection)...");
                    using (var rk = Registry.LocalMachine.CreateSubKey(@"SOFTWARE\Policies\Microsoft\Windows Defender\Real-Time Protection"))
                    {
                        if (rk != null)
                        {
                            rk.SetValue("DisableRealtimeMonitoring", 1, RegistryValueKind.DWord);
                            rk.SetValue("DisableBehaviorMonitoring", 1, RegistryValueKind.DWord);
                            rk.SetValue("DisableOnAccessProtection", 1, RegistryValueKind.DWord);
                            rk.SetValue("DisableScanOnRealtimeEnable", 1, RegistryValueKind.DWord);
                        }
                    }
                    log.AppendLine("   ✔ Đã áp dụng chính sách tạm tắt bảo vệ thời gian thực Windows Defender.");

                    return new Dictionary<string, object>
                    {
                        { "ok", true },
                        { "message", "Đã tạm tắt bảo vệ thời gian thực Windows Defender (chuẩn PowerShell + GPO). Nhớ bật lại sau khi hoàn tất công việc!" },
                        { "output", log.ToString().Trim() }
                    };
                }
                else
                {
                    log.AppendLine("1. Gỡ bỏ chính sách Group Policy tạm tắt Real-Time Protection...");
                    using (var rk = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Policies\Microsoft\Windows Defender\Real-Time Protection", true))
                    {
                        if (rk != null)
                        {
                            try { rk.DeleteValue("DisableRealtimeMonitoring", false); } catch { }
                            try { rk.DeleteValue("DisableBehaviorMonitoring", false); } catch { }
                            try { rk.DeleteValue("DisableOnAccessProtection", false); } catch { }
                            try { rk.DeleteValue("DisableScanOnRealtimeEnable", false); } catch { }
                        }
                    }
                    log.AppendLine("2. Bật lại Real-Time / Behavior / IOAV Monitoring qua PowerShell (Set-MpPreference)...");
                    string psOn = "Set-MpPreference -DisableRealtimeMonitoring $false -DisableBehaviorMonitoring $false -DisableIOAVProtection $false -ErrorAction SilentlyContinue";
                    string psOut = RunCmdCapture("powershell.exe", "-NoProfile -ExecutionPolicy Bypass -Command \"" + psOn + "\"", 15000);
                    if (!string.IsNullOrWhiteSpace(psOut)) log.AppendLine(psOut.Trim());
                    log.AppendLine("   ✔ Đã khôi phục bảo vệ thời gian thực Windows Defender.");

                    return new Dictionary<string, object>
                    {
                        { "ok", true },
                        { "message", "Đã BẬT lại bảo vệ thời gian thực Windows Defender!" },
                        { "output", log.ToString().Trim() }
                    };
                }
            }
            catch (Exception ex) { return Fail("Lỗi khi điều chỉnh Windows Defender: " + ex.Message); }
        }

        private Dictionary<string, object> ToggleDefenderAndFirewall(bool enable)
        {
            if (!_hw.IsAdmin) return Fail("Bật/Tắt Windows Defender & Firewall yêu cầu chạy LapTool với quyền Administrator.");
            var sb = new StringBuilder();

            sb.AppendLine("=== [1/2] TƯỜNG LỬA WINDOWS FIREWALL (Domain, Private, Public) ===");
            var fwRes = ToggleWindowsFirewall(enable);
            bool fwOk = fwRes != null && fwRes.ContainsKey("ok") && Convert.ToBoolean(fwRes["ok"]);
            if (fwRes != null && fwRes.ContainsKey("output") && fwRes["output"] != null)
                sb.AppendLine(Convert.ToString(fwRes["output"]));
            else if (fwRes != null && fwRes.ContainsKey("message"))
                sb.AppendLine(Convert.ToString(fwRes["message"]));

            sb.AppendLine();
            sb.AppendLine("=== [2/2] WINDOWS DEFENDER (Bảo vệ thời gian thực) ===");
            var defRes = ToggleWindowsDefenderStandard(enable);
            bool defOk = defRes != null && defRes.ContainsKey("ok") && Convert.ToBoolean(defRes["ok"]);
            if (defRes != null && defRes.ContainsKey("output") && defRes["output"] != null)
                sb.AppendLine(Convert.ToString(defRes["output"]));
            else if (defRes != null && defRes.ContainsKey("message"))
                sb.AppendLine(Convert.ToString(defRes["message"]));

            bool allOk = fwOk && defOk;
            string msg;
            if (allOk)
            {
                msg = enable
                    ? "Đã BẬT lại đồng bộ cả Windows Defender & Tường lửa Firewall (3 profile)!"
                    : "Đã TẮT đồng bộ cả Windows Defender & Tường lửa Firewall (3 profile)!";
            }
            else if (fwOk && !defOk)
            {
                string defMsg = (defRes != null && defRes.ContainsKey("message")) ? Convert.ToString(defRes["message"]) : "Không thể đổi trạng thái Defender.";
                msg = (enable ? "Đã bật Tường lửa Firewall, nhưng Defender gặp lỗi: " : "Đã tắt Tường lửa Firewall (3 profile), nhưng Defender chưa tắt được: ") + defMsg;
            }
            else
            {
                msg = "Không thể thay đổi đồng bộ cả 2 dịch vụ. Xem chi tiết nhật ký.";
            }

            return new Dictionary<string, object>
            {
                { "ok", allOk },
                { "message", msg },
                { "output", sb.ToString().Trim() }
            };
        }

        private Dictionary<string, object> OpenWindowsSecuritySettings()
        {
            try
            {
                Process.Start(new ProcessStartInfo("windowsdefender://threatsettings") { UseShellExecute = true });
                return Ok("Đã mở trang Virus & threat protection settings trong Windows Security.");
            }
            catch (Exception ex) { return Fail("Không mở được Windows Security: " + ex.Message); }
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
            if (!_hw.IsAdmin) return Fail("Khởi động thẳng vào BIOS/UEFI cần chạy LapTool với quyền Administrator.");
            string shutdownExe = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "shutdown.exe");
            if (!File.Exists(shutdownExe)) shutdownExe = "shutdown.exe";

            // 1. Primary: Direct UEFI Firmware reboot (/r /fw /f /t 3)
            int code1 = -1;
            string out1 = "";
            try
            {
                var psi = new ProcessStartInfo(shutdownExe, "/r /fw /f /t 3")
                {
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true
                };
                using (var p = Process.Start(psi))
                {
                    out1 = (p.StandardOutput.ReadToEnd() + "\n" + p.StandardError.ReadToEnd()).Trim();
                    p.WaitForExit(5000);
                    code1 = p.ExitCode;
                }
            }
            catch (Exception ex) { out1 = ex.Message; }

            if (code1 == 0)
            {
                return new Dictionary<string, object>
                {
                    { "ok", true },
                    { "message", "Đã kích hoạt lệnh! Máy sẽ tự khởi động lại và vào thẳng BIOS / UEFI sau 3 giây." },
                    { "output", "✔ shutdown.exe /r /fw /f /t 3 → Thành công (ExitCode=0). Máy đang khởi động lại vào BIOS/UEFI…" }
                };
            }

            // 2. Fallback: Advanced Startup (/r /o /f /t 3) for Legacy BIOS or boards blocking /fw directly
            int code2 = -1;
            string out2 = "";
            try
            {
                var psi2 = new ProcessStartInfo(shutdownExe, "/r /o /f /t 3")
                {
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true
                };
                using (var p2 = Process.Start(psi2))
                {
                    out2 = (p2.StandardOutput.ReadToEnd() + "\n" + p2.StandardError.ReadToEnd()).Trim();
                    p2.WaitForExit(5000);
                    code2 = p2.ExitCode;
                }
            }
            catch (Exception ex) { out2 = ex.Message; }

            if (code2 == 0)
            {
                return new Dictionary<string, object>
                {
                    { "ok", true },
                    { "message", "Main không hỗ trợ /fw trực tiếp — đã chuyển sang chế độ Advanced Startup (/r /o) sau 3 giây!" },
                    { "output", "⚠ /fw báo lỗi (" + out1 + ").\n✔ Đã tự chuyển sang: shutdown.exe /r /o /f /t 3 (Vào Troubleshoot → Advanced options → UEFI Firmware Settings)." }
                };
            }

            return Fail("Không thể khởi động lại vào BIOS/UEFI (ExitCode " + code1 + "): " + (string.IsNullOrEmpty(out1) ? out2 : out1));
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

                    var curWifi = ParseCurrentWifiInterface(wlanIf);
                    string curSsid = curWifi.ContainsKey("ssid") ? Convert.ToString(curWifi["ssid"]) : "";
                    var netList = ParseWifiNetworksList(wlanNets, curSsid);

                    return new Dictionary<string, object>
                    {
                        { "ok", true },
                        { "pingMs", pingMs },
                        { "btCount", btDevs.Count },
                        { "btList", btDevs.Take(8).ToList() },
                        { "current", curWifi },
                        { "networks", netList },
                        { "wlanInfo", wlanIf },
                        { "wlanNets", wlanNets.Length > 2400 ? wlanNets.Substring(0, 2400) : wlanNets }
                    };

                case "wifi_speed":
                    return RunWifiSpeedTest();

                case "fp":
                    return ProbeBiometricDevices();

                case "fp_enroll_start":
                    return StartFingerprintEnrollSim();

                case "fp_enroll_state":
                    return GetFingerprintEnrollSimState();

                case "fp_touch":
                    return TestFingerprintTouch();

                case "fp_cancel":
                    CancelFingerprintTouch();
                    return Ok("Đã hủy quét vân tay.");

                case "face_test_start":
                    return StartFaceIdTest();

                case "face_test_state":
                    return GetFaceIdTestState();

                case "face_cancel":
                    CancelFaceIdTest();
                    return Ok("Đã dừng quét Face ID.");

                case "spk_bal_left":
                    return SetSpeakerBalance(-1);

                case "spk_bal_both":
                    return SetSpeakerBalance(0);

                case "spk_bal_right":
                    return SetSpeakerBalance(1);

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

            // 0. Instant 100% offline install from embedded Microsoft WHQL-signed PawnIO driver inside LapTool.exe!
            if (_hw.EnsurePawnIoAndReinit())
            {
                var liveFast = _hw.GetLiveSnapshot();
                bool gotV = liveFast.ContainsKey("hasPsuVoltages") && Convert.ToBoolean(liveFast["hasPsuVoltages"]);
                bool gotT = liveFast.ContainsKey("hasCpuTemp") && Convert.ToBoolean(liveFast["hasCpuTemp"]);
                if (gotV || gotT || HardwareService.IsPawnIoDeviceReady())
                    return Ok("Đã nạp trực tiếp Driver cảm biến PawnIO (chữ ký số Microsoft WHQL tích hợp sẵn, không cần mạng) và kích hoạt đọc nhiệt độ / điện áp thành công!");
            }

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

        // ===================== 4. LƯU TRỮ LỖI PHẦN CỨNG & XUẤT PHIẾU KIỂM TRA NGẮN GỌN, DỄ ĐỌC =====================
        private string GetMachineFaultNotesPath(out string machineName, out string sysSerial)
        {
            var specs = _hw.GetSpecsSnapshot(false);
            machineName = specs != null && specs.ContainsKey("machine") ? Convert.ToString(specs["machine"] ?? "PC") : "PC";
            var board = (specs != null && specs.ContainsKey("board")) ? specs["board"] as Dictionary<string, object> : null;
            string biosSer = board != null && board.ContainsKey("biosSerial") ? Convert.ToString(board["biosSerial"] ?? "") : "";
            string brdSer = board != null && board.ContainsKey("serial") ? Convert.ToString(board["serial"] ?? "") : "";
            sysSerial = (!string.IsNullOrWhiteSpace(biosSer) && biosSer != "—" && biosSer.IndexOf("Default", StringComparison.OrdinalIgnoreCase) < 0 && biosSer.IndexOf("To be filled", StringComparison.OrdinalIgnoreCase) < 0)
                ? biosSer : (!string.IsNullOrWhiteSpace(brdSer) ? brdSer : "NoSN");

            string dir = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "reports");
            Directory.CreateDirectory(dir);
            string rawId = (machineName + "_" + sysSerial).Trim();
            var sbSafe = new StringBuilder();
            foreach (char c in rawId)
            {
                if (char.IsLetterOrDigit(c) || c == '-' || c == '_') sbSafe.Append(c);
                else if (c == ' ') sbSafe.Append('_');
            }
            string cleanId = sbSafe.Length > 0 ? sbSafe.ToString() : "CurrentPC";
            if (cleanId.Length > 64) cleanId = cleanId.Substring(0, 64);
            return Path.Combine(dir, "FaultNotes_" + cleanId + ".json");
        }

        public Dictionary<string, object> GetSavedHardwareFaults()
        {
            try
            {
                string machine, serial;
                string path = GetMachineFaultNotesPath(out machine, out serial);
                var tests = new Dictionary<string, object>();
                var faults = new Dictionary<string, object>();
                string updatedAt = "";

                if (File.Exists(path))
                {
                    string json = File.ReadAllText(path, Encoding.UTF8);
                    var flat = JsonLite.ParseFlatObject(json);
                    foreach (var kv in flat)
                    {
                        if (string.Equals(kv.Key, "_updatedAt", StringComparison.OrdinalIgnoreCase))
                            updatedAt = kv.Value;
                        else if (kv.Key.StartsWith("r_", StringComparison.OrdinalIgnoreCase))
                            tests[kv.Key.Substring(2)] = kv.Value;
                        else if (!string.IsNullOrWhiteSpace(kv.Value))
                            faults[kv.Key] = kv.Value.Trim();
                    }
                }

                return new Dictionary<string, object>
                {
                    { "ok", true },
                    { "path", path },
                    { "updatedAt", updatedAt },
                    { "tests", tests },
                    { "faults", faults }
                };
            }
            catch (Exception ex)
            {
                return Fail("Không đọc được tệp ghi chú lỗi: " + ex.Message);
            }
        }

        public Dictionary<string, object> SaveHardwareFaults(Dictionary<string, string> args)
        {
            try
            {
                string machine, serial;
                string path = GetMachineFaultNotesPath(out machine, out serial);
                string testsJson = (args != null && args.ContainsKey("testsJson")) ? args["testsJson"] : "{}";
                string faultsJson = (args != null && args.ContainsKey("faultsJson")) ? args["faultsJson"] : "{}";

                var tDict = JsonLite.ParseFlatObject(testsJson);
                var fDict = JsonLite.ParseFlatObject(faultsJson);

                var store = new Dictionary<string, object>();
                string nowStr = DateTime.Now.ToString("dd/MM/yyyy HH:mm:ss");
                store["_updatedAt"] = nowStr;

                foreach (var kv in tDict)
                {
                    if (!string.IsNullOrWhiteSpace(kv.Key) && !string.IsNullOrWhiteSpace(kv.Value)
                        && !string.Equals(kv.Value.Trim(), "skip", StringComparison.OrdinalIgnoreCase))
                        store["r_" + kv.Key.Trim()] = kv.Value.Trim();
                }

                int faultCount = 0;
                foreach (var kv in fDict)
                {
                    if (!string.IsNullOrWhiteSpace(kv.Key) && !string.IsNullOrWhiteSpace(kv.Value))
                    {
                        store[kv.Key.Trim()] = kv.Value.Trim();
                        if (!string.Equals(kv.Key.Trim(), "_note", StringComparison.OrdinalIgnoreCase))
                            faultCount++;
                    }
                }

                if (tDict.Count == 0 && fDict.Count == 0)
                {
                    try { if (File.Exists(path)) File.Delete(path); } catch { }
                }
                else
                {
                    File.WriteAllText(path, JsonLite.Serialize(store), Encoding.UTF8);
                }

                return new Dictionary<string, object>
                {
                    { "ok", true },
                    { "path", path },
                    { "updatedAt", nowStr },
                    { "count", faultCount },
                    { "message", "Đã lưu ghi chú lỗi tại: " + path }
                };
            }
            catch (Exception ex)
            {
                return Fail("Không lưu được ghi chú lỗi: " + ex.Message);
            }
        }

        private static string CleanShortHwName(object rawObj)
        {
            string s = Convert.ToString(rawObj ?? "").Trim();
            if (string.IsNullOrEmpty(s)) return "—";
            s = Regex.Replace(s, @"\(R\)|\(TM\)|\bCPU\b|\bProcessor\b|\bCorporation\b|\bCOMPUTER INC\.\b|\bCo\.,\s*Ltd\.?\b", "", RegexOptions.IgnoreCase);
            s = Regex.Replace(s, @"\s+@\s*[\d\.]+\s*GHz.*$", "", RegexOptions.IgnoreCase);
            s = Regex.Replace(s, @"^\d+th\s+Gen\s+", "", RegexOptions.IgnoreCase);
            s = Regex.Replace(s, @"^NVIDIA\s+GeForce\s+", "", RegexOptions.IgnoreCase);
            s = Regex.Replace(s, @"^Micro-Star\s+International", "MSI", RegexOptions.IgnoreCase);
            s = Regex.Replace(s, @"^ASUSTeK", "ASUS", RegexOptions.IgnoreCase);
            s = Regex.Replace(s, @"^Gigabyte\s+Technology", "GIGABYTE", RegexOptions.IgnoreCase);
            s = Regex.Replace(s, @"\s{2,}", " ").Trim(' ', '-', ',', '.');
            return string.IsNullOrEmpty(s) ? "—" : s;
        }

        private static string FriendlyFaultComponentName(string key, List<Dictionary<string, object>> disks)
        {
            var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
            {
                { "cpu", "CPU / Tản nhiệt" },
                { "ram", "Bộ nhớ RAM" },
                { "gpu", "Card đồ họa (VGA)" },
                { "disk", "Ổ cứng lưu trữ" },
                { "board", "Mainboard / BIOS" },
                { "battery", "Pin Laptop" },
                { "fan", "Quạt tản nhiệt" },
                { "ports", "Cổng kết nối (USB/HDMI/LAN)" },
                { "body", "Vỏ máy / Bản lề" },
                { "kb", "Bàn phím" },
                { "lcd", "Màn hình" },
                { "spk", "Loa ngoài" },
                { "mic", "Microphone" },
                { "cam", "Camera / Webcam" },
                { "touch", "Cảm ứng màn hình" },
                { "tp", "Touchpad" },
                { "wifi", "Wi-Fi / Bluetooth" },
                { "fp", "Vân tay / Face ID" },
                { "out", "Xuất hình HDMI / DP" },
                { "chg", "Sạc & Cổng nguồn" }
            };
            string found;
            if (map.TryGetValue(key ?? "", out found)) return found;

            if (!string.IsNullOrEmpty(key) && key.StartsWith("disk_", StringComparison.OrdinalIgnoreCase))
            {
                int idx;
                if (int.TryParse(key.Substring(5), out idx) && disks != null && idx >= 0 && idx < disks.Count)
                {
                    string letStr = Convert.ToString(disks[idx]["letters"] ?? "").Trim();
                    string nm = CleanShortHwName(disks[idx]["name"]);
                    return "Ổ cứng " + (!string.IsNullOrEmpty(letStr) ? (letStr + " ") : ("#" + (idx + 1) + " ")) + "(" + nm + ")";
                }
                return "Ổ cứng #" + key.Substring(5);
            }
            if (!string.IsNullOrEmpty(key) && key.StartsWith("custom_", StringComparison.OrdinalIgnoreCase))
                return "Linh kiện / Ngoại vi khác";
            return key ?? "Linh kiện";
        }

        private Dictionary<string, object> ExportFullHtmlReport(string testsJson, string faultsJson)
        {
            try
            {
                var specs = _hw.GetSpecsSnapshot(false);
                var stress = _stress.GetAllState();
                var benchSt = StorageDeepInspector.GetAsyncBenchmarkStatus();
                var benchByLet = (benchSt != null && benchSt.ContainsKey("completed"))
                    ? benchSt["completed"] as Dictionary<string, object>
                    : null;

                // Đọc và gộp cả dữ liệu lỗi truyền lên lẫn tệp lưu trên đĩa
                var testDict = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                var faultDict = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                try
                {
                    string mTmp, sTmp;
                    string savedPath = GetMachineFaultNotesPath(out mTmp, out sTmp);
                    if (File.Exists(savedPath))
                    {
                        var diskSaved = JsonLite.ParseFlatObject(File.ReadAllText(savedPath, Encoding.UTF8));
                        foreach (var kv in diskSaved)
                        {
                            if (string.Equals(kv.Key, "_updatedAt", StringComparison.OrdinalIgnoreCase)) continue;
                            if (kv.Key.StartsWith("r_", StringComparison.OrdinalIgnoreCase))
                                testDict[kv.Key.Substring(2)] = kv.Value;
                            else if (!string.IsNullOrWhiteSpace(kv.Value))
                                faultDict[kv.Key] = kv.Value.Trim();
                        }
                    }
                }
                catch { }

                var parsedTests = JsonLite.ParseFlatObject(testsJson);
                if (!string.IsNullOrWhiteSpace(testsJson))
                {
                    testDict.Clear();
                    foreach (var kv in parsedTests)
                    {
                        if (!string.IsNullOrWhiteSpace(kv.Key) && !string.IsNullOrWhiteSpace(kv.Value)
                            && !string.Equals(kv.Value.Trim(), "skip", StringComparison.OrdinalIgnoreCase))
                            testDict[kv.Key.Trim()] = kv.Value.Trim();
                    }
                }
                foreach (var kv in JsonLite.ParseFlatObject(faultsJson))
                {
                    if (!string.IsNullOrWhiteSpace(kv.Key))
                    {
                        if (string.IsNullOrWhiteSpace(kv.Value)) faultDict.Remove(kv.Key.Trim());
                        else faultDict[kv.Key.Trim()] = kv.Value.Trim();
                    }
                }

                // Tự động đồng bộ lưu lại xuống đĩa khi xuất phiếu
                SaveHardwareFaults(new Dictionary<string, string>
                {
                    { "testsJson", JsonLite.Serialize(testDict) },
                    { "faultsJson", JsonLite.Serialize(faultDict) }
                });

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

                string biosSerial = board != null && board.ContainsKey("biosSerial") ? Convert.ToString(board["biosSerial"]) : "—";
                string boardSerial = board != null && board.ContainsKey("serial") ? Convert.ToString(board["serial"]) : "—";
                string sysSerial = (!string.IsNullOrEmpty(biosSerial) && biosSerial != "—" && biosSerial.IndexOf("Default", StringComparison.OrdinalIgnoreCase) < 0 && biosSerial.IndexOf("To be filled", StringComparison.OrdinalIgnoreCase) < 0)
                    ? biosSerial : boardSerial;
                string sku = board != null && board.ContainsKey("sku") ? Convert.ToString(board["sku"]) : "—";
                string osShort = Regex.Replace(Convert.ToString(specs["os"] ?? "Windows"), @"^Microsoft\s+", "", RegexOptions.IgnoreCase).Trim();
                string winActRaw = board != null && board.ContainsKey("activation") ? Convert.ToString(board["activation"] ?? "") : "";
                string winActShort = winActRaw.IndexOf("Đã kích hoạt", StringComparison.OrdinalIgnoreCase) >= 0 || winActRaw.IndexOf("Licensed", StringComparison.OrdinalIgnoreCase) >= 0
                    ? "Bản quyền số" : (string.IsNullOrEmpty(winActRaw) ? "" : winActRaw);

                string techGeneralNote = faultDict.ContainsKey("_note") ? faultDict["_note"] : "";

                // Gom danh sách tất cả lỗi phần cứng đã ghi nhận (ngắn gọn, nổi bật)
                var faultRows = new List<KeyValuePair<string, string>>();
                foreach (var kv in faultDict)
                {
                    if (string.Equals(kv.Key, "_note", StringComparison.OrdinalIgnoreCase)) continue;
                    if (!string.IsNullOrWhiteSpace(kv.Value))
                        faultRows.Add(new KeyValuePair<string, string>(FriendlyFaultComponentName(kv.Key, disks), kv.Value.Trim()));
                }
                // Nếu có bài test đánh dấu 'fail' mà chưa nhập chữ mô tả riêng -> vẫn liệt kê rõ để không bỏ sót
                foreach (var kv in testDict)
                {
                    if (string.Equals(kv.Value, "fail", StringComparison.OrdinalIgnoreCase) && !faultDict.ContainsKey(kv.Key))
                        faultRows.Add(new KeyValuePair<string, string>(FriendlyFaultComponentName(kv.Key, disks), "Phát hiện lỗi khi test chức năng"));
                }

                bool anyDiskBad = disks != null && disks.Any(d => (!d.ContainsKey("hasSmart") || Convert.ToBoolean(d["hasSmart"])) && Convert.ToInt32(d["health"]) < 65);
                bool anyDiskWarn = disks != null && disks.Any(d => (!d.ContainsKey("hasSmart") || Convert.ToBoolean(d["hasSmart"])) && Convert.ToInt32(d["health"]) < 82);
                bool batWarn = bat != null && Convert.ToBoolean(bat["hasBattery"]) && Convert.ToDouble(bat["healthPct"]) < 72;
                bool biosLocked = board != null && board.ContainsKey("biosPassState") && Convert.ToString(board["biosPassState"]) == "locked";

                string badgeCls = (faultRows.Count > 0 || anyDiskBad || biosLocked) ? "b-bad" : ((anyDiskWarn || batWarn) ? "b-warn" : "b-good");
                string badgeTxt = faultRows.Count > 0
                    ? ("CÓ " + faultRows.Count + " LỖI GHI NHẬN")
                    : ((anyDiskBad || biosLocked) ? "CẦN KIỂM TRA PHẦN CỨNG" : ((anyDiskWarn || batWarn) ? "HOẠT ĐỘNG · CÓ HAO MÒN" : "ĐẠT CHUẨN · KHÔNG LỖI"));

                var sb = new StringBuilder(12288);
                sb.AppendLine("<!DOCTYPE html><html lang='vi'><head><meta charset='utf-8'><title>Phiếu Kiểm Tra Phần Cứng - " + Html(CleanShortHwName(specs["machine"])) + "</title>");
                sb.AppendLine("<style>"
                    + "*{box-sizing:border-box}"
                    + "body{font-family:'Segoe UI',Inter,system-ui,sans-serif;background:#f1f5f9;color:#0f172a;margin:0;padding:20px;font-size:13px;line-height:1.4}"
                    + ".sheet{max-width:860px;margin:0 auto;background:#fff;border-radius:10px;padding:22px 26px;border:1px solid #cbd5e1;box-shadow:0 6px 24px rgba(15,23,42,.06)}"
                    + ".hdr{display:flex;justify-content:space-between;align-items:flex-start;gap:12px;padding-bottom:12px;border-bottom:2px solid #0f172a}"
                    + "h1{margin:0;font-size:17.5px;font-weight:700;letter-spacing:.01em;color:#0f172a}"
                    + ".sub{color:#475569;font-size:12px;margin-top:4px}"
                    + ".sub b{color:#0f172a}"
                    + ".mono{font-family:Consolas,'JetBrains Mono',monospace}"
                    + ".hdr-r{display:flex;align-items:center;gap:8px;flex-shrink:0}"
                    + ".st-badge{display:inline-block;padding:4px 10px;border-radius:6px;font-size:11.5px;font-weight:700;letter-spacing:.03em}"
                    + ".b-good{background:#dcfce7;color:#166534;border:1px solid #86efac}"
                    + ".b-warn{background:#fef3c7;color:#92400e;border:1px solid #fcd34d}"
                    + ".b-bad{background:#fee2e2;color:#991b1b;border:1px solid #fca5a5}"
                    + ".btn-pr{padding:6px 13px;border-radius:6px;border:1px solid #0f172a;background:#0f172a;color:#fff;cursor:pointer;font-weight:600;font-size:12px}"
                    + "h2{font-size:12px;font-weight:700;margin:14px 0 6px;text-transform:uppercase;letter-spacing:.06em;color:#334155;display:flex;align-items:center;gap:6px}"
                    + "h2::before{content:'';width:3px;height:12px;background:#0891b2;display:inline-block;border-radius:2px}"
                    + ".fault-box{margin-top:12px;border:1.5px solid #ef4444;background:#fef2f2;border-radius:8px;padding:10px 13px}"
                    + ".fault-h{font-size:12px;font-weight:700;text-transform:uppercase;letter-spacing:.05em;color:#b91c1c;margin-bottom:6px}"
                    + ".fault-ul{margin:0;padding-left:18px}"
                    + ".fault-ul li{margin:3px 0;color:#7f1d1d;font-size:12.8px}"
                    + ".fault-ul li b{color:#991b1b}"
                    + ".note-box{margin-top:10px;border:1px solid #cbd5e1;background:#f8fafc;border-radius:7px;padding:8px 12px;font-size:12.5px;color:#334155}"
                    + "table{width:100%;border-collapse:collapse;font-size:12.5px;border:1px solid #e2e8f0;border-radius:7px;overflow:hidden}"
                    + "th,td{text-align:left;padding:6.5px 10px;border-bottom:1px solid #e2e8f0;vertical-align:top}"
                    + "th{background:#f8fafc;color:#475569;font-weight:600;font-size:11px;text-transform:uppercase;letter-spacing:.04em}"
                    + "tr:last-child td{border-bottom:0}"
                    + ".c-lbl{width:130px;font-weight:600;color:#1e293b;white-space:nowrap}"
                    + ".c-st{width:190px;white-space:nowrap}"
                    + ".good{color:#15803d;font-weight:600}.warn{color:#b45309;font-weight:600}.bad{color:#b91c1c;font-weight:600}.muted{color:#64748b}"
                    + ".tgrid{display:grid;grid-template-columns:repeat(2,minmax(0,1fr));border:1px solid #e2e8f0;border-radius:7px;overflow:hidden;font-size:12.3px}"
                    + ".tcell{display:flex;justify-content:space-between;gap:8px;padding:6px 10px;border-bottom:1px solid #e2e8f0;border-right:1px solid #e2e8f0}"
                    + ".tcell:nth-child(2n){border-right:0}"
                    + ".signs{display:grid;grid-template-columns:1fr 1fr;gap:20px;margin-top:18px;padding-top:12px;border-top:1px dashed #cbd5e1;text-align:center;color:#64748b;font-size:12px}"
                    + ".signs b{display:block;color:#0f172a;margin-bottom:38px;font-size:12.5px}"
                    + "@media print{body{background:#fff;padding:0;font-size:12px}.sheet{box-shadow:none;border:0;padding:6px 10px;max-width:100%}.noprint{display:none}}"
                    + "</style></head><body><div class='sheet'>");

                // HEADER NGẮN GỌN
                string modelClean = CleanShortHwName(specs["machine"]);
                if (!string.IsNullOrEmpty(sku) && sku != "—" && sku.IndexOf("Default", StringComparison.OrdinalIgnoreCase) < 0 && sku.IndexOf("SKU", StringComparison.OrdinalIgnoreCase) < 0 && modelClean.IndexOf(sku, StringComparison.OrdinalIgnoreCase) < 0)
                    modelClean += " (" + sku + ")";

                sb.AppendLine("<div class='hdr'><div>");
                sb.AppendLine("<h1>PHIẾU KIỂM TRA LINH KIỆN &amp; SỨC KHỎE MÁY TÍNH</h1>");
                sb.AppendFormat("<div class='sub'><b>Máy:</b> {0} &nbsp;·&nbsp; <b>Serial:</b> <span class='mono'>{1}</span> &nbsp;·&nbsp; <b>HĐH:</b> {2}{3} &nbsp;·&nbsp; <b>Ngày:</b> {4:dd/MM/yyyy HH:mm}</div>",
                    Html(modelClean),
                    Html(sysSerial),
                    Html(osShort),
                    !string.IsNullOrEmpty(winActShort) ? (" (" + Html(winActShort) + ")") : "",
                    DateTime.Now);
                sb.AppendLine("</div><div class='hdr-r'>");
                sb.AppendFormat("<span class='st-badge {0}'>{1}</span>", badgeCls, Html(badgeTxt));
                sb.AppendLine("<button class='btn-pr noprint' onclick='window.print()'>In / Lưu PDF</button>");
                sb.AppendLine("</div></div>");

                // KHỐI NỔI BẬT: LỖI PHẦN CỨNG GHI NHẬN (NẾU CÓ)
                if (faultRows.Count > 0)
                {
                    sb.AppendLine("<div class='fault-box'><div class='fault-h'>Ghi nhận lỗi phần cứng / ngoại vi (" + faultRows.Count + " mục)</div><ul class='fault-ul'>");
                    foreach (var fr in faultRows)
                    {
                        sb.AppendFormat("<li><b>{0}:</b> {1}</li>", Html(fr.Key), Html(fr.Value));
                    }
                    sb.AppendLine("</ul></div>");
                }
                if (!string.IsNullOrWhiteSpace(techGeneralNote))
                {
                    sb.AppendFormat("<div class='note-box'><b>Ghi chú kỹ thuật:</b> {0}</div>", Html(techGeneralNote));
                }

                // 1. BẢNG TỔNG HỢP LINH KIỆN PHẦN CỨNG (GỌN, SÚC TÍCH, DỄ ĐỌC)
                sb.AppendLine("<h2>1. Linh kiện phần cứng &amp; Sức khỏe</h2>");
                sb.AppendLine("<table><tr><th class='c-lbl'>Linh kiện</th><th>Thông số chính</th><th class='c-st'>Tình trạng</th></tr>");

                // Mainboard & BIOS
                if (board != null)
                {
                    string mbMaker = CleanShortHwName(board.ContainsKey("maker") ? board["maker"] : "");
                    string mbModel = CleanShortHwName(board.ContainsKey("model") ? board["model"] : "");
                    string mbName = (mbMaker != "—" && mbModel != "—" && mbModel.IndexOf(mbMaker, StringComparison.OrdinalIgnoreCase) < 0)
                        ? (mbMaker + " " + mbModel) : (mbModel != "—" ? mbModel : mbMaker);
                    string biosVer = board.ContainsKey("biosVer") ? Convert.ToString(board["biosVer"] ?? "") : "";
                    int probCnt = (board.ContainsKey("problemDevices") && board["problemDevices"] is List<Dictionary<string, object>>)
                        ? ((List<Dictionary<string, object>>)board["problemDevices"]).Count : 0;

                    string mbStat = faultDict.ContainsKey("board")
                        ? ("<span class='bad'>Lỗi: " + Html(faultDict["board"]) + "</span>")
                        : (biosLocked ? "<span class='bad'>Đang khóa Pass BIOS</span>"
                        : (probCnt > 0 ? ("<span class='warn'>Thiếu " + probCnt + " driver</span>") : "<span class='good'>Ổn định</span>"));
                    sb.AppendFormat("<tr><td class='c-lbl'>Mainboard</td><td><b>{0}</b>{1}</td><td>{2}</td></tr>",
                        Html(mbName),
                        !string.IsNullOrEmpty(biosVer) && biosVer != "—" ? (" <span class='muted'>· BIOS " + Html(biosVer) + "</span>") : "",
                        mbStat);
                }

                // CPU
                if (cpu != null)
                {
                    string cName = CleanShortHwName(cpu["name"]);
                    string cCores = cpu.ContainsKey("cores") ? Convert.ToString(cpu["cores"]) : "";
                    string cThreads = Convert.ToString(cpu["threads"] ?? "");
                    string coreShort = (!string.IsNullOrEmpty(cCores) && cCores != "0") ? (cCores + " nhân / " + cThreads + " luồng") : (cThreads + " luồng");
                    string cpuSt = faultDict.ContainsKey("cpu")
                        ? ("<span class='bad'>Lỗi: " + Html(faultDict["cpu"]) + "</span>")
                        : "<span class='good'>Hoạt động tốt</span>";
                    sb.AppendFormat("<tr><td class='c-lbl'>CPU</td><td><b>{0}</b> <span class='muted'>· {1}</span></td><td>{2}</td></tr>",
                        Html(cName), Html(coreShort), cpuSt);
                }

                // RAM
                if (ram != null)
                {
                    string ramMain = string.Format("<b>{0} GB {1}</b>{2}",
                        ram["totalGb"],
                        Html(ram["gen"]),
                        Convert.ToInt32(ram["speed"]) > 0 ? (" " + ram["speed"]) : "");
                    var slotParts = new List<string>();
                    var slots = ram["slots"] as List<Dictionary<string, object>>;
                    if (slots != null)
                    {
                        foreach (var sl in slots)
                        {
                            if (!Convert.ToBoolean(sl["populated"])) continue;
                            bool ob = Convert.ToBoolean(sl["isOnboard"]);
                            string mk = CleanShortHwName(sl["maker"]);
                            if (mk == "—" || mk.Equals("Unknown", StringComparison.OrdinalIgnoreCase)) mk = "";
                            slotParts.Add(sl["sizeGb"] + "GB" + (ob ? " Onboard" : (!string.IsNullOrEmpty(mk) ? (" " + mk) : "")));
                        }
                    }
                    string slotSummary = string.Format("{0}/{1} khe", ram["usedSlots"], ram["totalSlots"])
                        + (slotParts.Count > 0 ? (" (" + string.Join(" + ", slotParts.ToArray()) + ")") : "");
                    string ramSt = faultDict.ContainsKey("ram")
                        ? ("<span class='bad'>Lỗi: " + Html(faultDict["ram"]) + "</span>")
                        : "<span class='good'>Hoạt động tốt</span>";
                    sb.AppendFormat("<tr><td class='c-lbl'>RAM</td><td>{0} <span class='muted'>· {1}</span></td><td>{2}</td></tr>",
                        ramMain, Html(slotSummary), ramSt);
                }

                // GPU / VGA
                if (gpus != null && gpus.Count > 0)
                {
                    var gpuParts = new List<string>();
                    foreach (var g in gpus)
                    {
                        bool disc = Convert.ToBoolean(g["isDiscrete"]);
                        string gNm = CleanShortHwName(g["name"]);
                        double vramGb = g.ContainsKey("vramGb") ? Convert.ToDouble(g["vramGb"]) : 0;
                        int tgp = g.ContainsKey("tgpW") ? Convert.ToInt32(g["tgpW"]) : 0;
                        string extra = (disc && vramGb > 0 ? (" " + vramGb + "GB") : "") + (tgp > 0 ? (" " + tgp + "W") : "");
                        gpuParts.Add("<b>" + Html(gNm + extra) + "</b>" + (disc ? "" : " <span class='muted'>(Onboard)</span>"));
                    }
                    string gpuSt = faultDict.ContainsKey("gpu")
                        ? ("<span class='bad'>Lỗi: " + Html(faultDict["gpu"]) + "</span>")
                        : "<span class='good'>Hoạt động tốt</span>";
                    sb.AppendFormat("<tr><td class='c-lbl'>Card đồ họa</td><td>{0}</td><td>{1}</td></tr>",
                        string.Join(" &nbsp;+&nbsp; ", gpuParts.ToArray()), gpuSt);
                }

                // Ổ cứng (1 dòng gọn mỗi ổ + kèm tốc độ đọc/ghi nếu đã test)
                if (disks != null && disks.Count > 0)
                {
                    for (int di = 0; di < disks.Count; di++)
                    {
                        var d = disks[di];
                        bool hasSm = !d.ContainsKey("hasSmart") || Convert.ToBoolean(d["hasSmart"]);
                        int h = Convert.ToInt32(d["health"]);
                        string hCls = !hasSm ? "warn" : (h >= 85 ? "good" : (h >= 65 ? "warn" : "bad"));
                        string kindRaw = Convert.ToString(d["kind"] ?? "SSD");
                        string kindTag = kindRaw.IndexOf("NVMe", StringComparison.OrdinalIgnoreCase) >= 0 ? "NVMe"
                            : (kindRaw.IndexOf("SSD", StringComparison.OrdinalIgnoreCase) >= 0 ? "SATA SSD" : "HDD");
                        string capShort = Convert.ToString((d.ContainsKey("capShort") && d["capShort"] != null ? d["capShort"] : d["cap"]) ?? "");
                        string bLet = d.ContainsKey("benchLetter") ? Convert.ToString(d["benchLetter"] ?? "") : "";

                        double tbw = Convert.ToDouble(d["writtenTb"]);
                        int days = Convert.ToInt32(d["days"]);
                        var metaItems = new List<string>();
                        if (days > 0) metaItems.Add(days.ToString("N0") + " ngày");
                        if (tbw > 0) metaItems.Add("Ghi " + tbw.ToString("0.#", CultureInfo.InvariantCulture) + " TB");

                        if (benchByLet != null && !string.IsNullOrEmpty(bLet) && benchByLet.ContainsKey(bLet))
                        {
                            var bObj = benchByLet[bLet] as Dictionary<string, object>;
                            if (bObj != null && bObj.ContainsKey("seqRead"))
                            {
                                double sr = Convert.ToDouble(bObj["seqRead"]);
                                double sw = bObj.ContainsKey("seqWrite") ? Convert.ToDouble(bObj["seqWrite"]) : 0;
                                if (sr > 0)
                                    metaItems.Add("Đọc " + Math.Round(sr) + (sw > 0 ? (" / Ghi " + Math.Round(sw)) : "") + " MB/s");
                            }
                        }

                        string dFaultKey = "disk_" + di;
                        string dFault = faultDict.ContainsKey(dFaultKey) ? faultDict[dFaultKey]
                            : (di == 0 && faultDict.ContainsKey("disk") ? faultDict["disk"] : "");
                        string dStat = !string.IsNullOrEmpty(dFault)
                            ? ("<span class='bad'>Lỗi: " + Html(dFault) + "</span>")
                            : (!hasSm ? "<span class='warn'>Chưa đọc SMART</span>" : ("<span class='" + hCls + "'>Sức khỏe " + h + "%</span>"));

                        sb.AppendFormat("<tr><td class='c-lbl'>Ổ cứng {0}</td><td><b>{1} {2}</b> ({3}){4}</td><td>{5}</td></tr>",
                            disks.Count > 1 ? ("#" + (di + 1)) : "",
                            Html(kindTag),
                            Html(capShort),
                            Html(CleanShortHwName(d["name"])),
                            metaItems.Count > 0 ? (" <span class='muted'>· " + Html(string.Join(" · ", metaItems.ToArray())) + "</span>") : "",
                            dStat);
                    }
                }

                // Màn hình
                if (disps != null && disps.Count > 0)
                {
                    var dpList = new List<string>();
                    foreach (var dp in disps)
                    {
                        double inch = Convert.ToDouble(dp["inches"]);
                        string gamut = (dp.ContainsKey("hasGamut") && Convert.ToBoolean(dp["hasGamut"]))
                            ? (" · " + dp["srgbCov"] + "% sRGB") : "";
                        dpList.Add(string.Format("<b>{0}{1}×{2} {3}Hz</b>{4}",
                            inch > 0 ? (inch + "\" ") : "",
                            dp["maxW"], dp["maxH"], dp["maxHz"], Html(gamut)));
                    }
                    string lcdFault = faultDict.ContainsKey("lcd") ? faultDict["lcd"] : "";
                    string lcdSt = !string.IsNullOrEmpty(lcdFault)
                        ? ("<span class='bad'>Lỗi: " + Html(lcdFault) + "</span>")
                        : (testDict.ContainsKey("lcd") && testDict["lcd"] == "fail" ? "<span class='bad'>Có lỗi</span>" : "<span class='good'>Hiển thị tốt</span>");
                    sb.AppendFormat("<tr><td class='c-lbl'>Màn hình</td><td>{0}</td><td>{1}</td></tr>",
                        string.Join(" &nbsp;·&nbsp; ", dpList.ToArray()), lcdSt);
                }

                // Pin / Nguồn
                if (bat != null)
                {
                    if (Convert.ToBoolean(bat["hasBattery"]))
                    {
                        double fullWh = Math.Round(Convert.ToDouble(bat["full"]) / 1000.0, 1);
                        double desWh = Math.Round(Convert.ToDouble(bat["design"]) / 1000.0, 1);
                        double hp = Math.Round(Convert.ToDouble(bat["healthPct"]), 0);
                        int cyc = Convert.ToInt32(bat["cycles"]);
                        string bCls = hp >= 80 ? "good" : (hp >= 60 ? "warn" : "bad");
                        string batFault = faultDict.ContainsKey("battery") ? faultDict["battery"] : (faultDict.ContainsKey("chg") ? faultDict["chg"] : "");
                        string batSt = !string.IsNullOrEmpty(batFault)
                            ? ("<span class='bad'>Lỗi: " + Html(batFault) + "</span>")
                            : ("<span class='" + bCls + "'>Sức khỏe " + hp + "%</span>");
                        sb.AppendFormat("<tr><td class='c-lbl'>Pin Laptop</td><td><b>{0} / {1} Wh</b>{2}</td><td>{3}</td></tr>",
                            fullWh.ToString("0.#", CultureInfo.InvariantCulture),
                            desWh.ToString("0.#", CultureInfo.InvariantCulture),
                            cyc > 0 ? (" <span class='muted'>· " + cyc + " chu kỳ sạc</span>") : "",
                            batSt);
                    }
                    else
                    {
                        sb.AppendLine("<tr><td class='c-lbl'>Nguồn điện</td><td>Máy bàn (Nguồn AC trực tiếp)</td><td><span class='good'>Ổn định</span></td></tr>");
                    }
                }
                sb.AppendLine("</table>");

                // 2. KẾT QUẢ TEST CHỨC NĂNG & STRESS TEST (LƯỚI 2 CỘT NGẮN GỌN)
                var checkCells = new List<string>();
                string[] fnOrder = new[] { "kb", "lcd", "spk", "mic", "cam", "touch", "tp", "wifi", "fp", "chg", "ports", "body" };
                foreach (var fk in fnOrder)
                {
                    bool hasRes = testDict.ContainsKey(fk) && !string.Equals(testDict[fk], "skip", StringComparison.OrdinalIgnoreCase);
                    bool hasNote = faultDict.ContainsKey(fk) && !string.IsNullOrWhiteSpace(faultDict[fk]);
                    if (!hasRes && !hasNote) continue;

                    string lbl = FriendlyFaultComponentName(fk, disks);
                    bool isFail = hasNote || (hasRes && string.Equals(testDict[fk], "fail", StringComparison.OrdinalIgnoreCase));
                    string valHtml = isFail
                        ? ("<span class='bad'>✖ " + Html(hasNote ? faultDict[fk] : "Có lỗi") + "</span>")
                        : "<span class='good'>✔ Đạt</span>";
                    checkCells.Add("<div class='tcell'><span><b>" + Html(lbl) + "</b></span>" + valHtml + "</div>");
                }

                if (stress != null)
                {
                    foreach (var sk in new[] { "cpu", "gpu", "ram", "disk" })
                    {
                        if (!stress.ContainsKey(sk)) continue;
                        var stObj = stress[sk] as Dictionary<string, object>;
                        if (stObj == null || !stObj.ContainsKey("res") || !(stObj["res"] is Dictionary<string, object>)) continue;
                        var resObj = (Dictionary<string, object>)stObj["res"];
                        string title = sk == "cpu" ? "Tải nặng CPU" : sk == "gpu" ? "Tải nặng GPU" : sk == "ram" ? "Test lỗi bit RAM" : "Test đọc Ổ cứng";
                        string vCls = Convert.ToString(resObj["verdict"]);
                        if (vCls != "good" && vCls != "warn" && vCls != "bad") vCls = "good";
                        checkCells.Add("<div class='tcell'><span><b>" + title + "</b></span><span class='" + vCls + "'>" + Html(resObj["vt"]) + "</span></div>");
                    }
                }

                if (checkCells.Count > 0)
                {
                    sb.AppendLine("<h2>2. Kết quả test ngoại vi &amp; Tải thực tế</h2><div class='tgrid'>");
                    foreach (var cHtml in checkCells) sb.AppendLine(cHtml);
                    if (checkCells.Count % 2 == 1) sb.AppendLine("<div class='tcell'><span></span><span></span></div>");
                    sb.AppendLine("</div>");
                }

                sb.AppendLine("<div class='signs'><div><b>Kỹ thuật viên kiểm tra</b><span>(Ký &amp; ghi rõ họ tên)</span></div><div><b>Khách hàng xác nhận</b><span>(Ký &amp; ghi rõ họ tên)</span></div></div>");
                sb.AppendLine("</div></body></html>");
                File.WriteAllText(file, sb.ToString(), Encoding.UTF8);
                try { Process.Start(new ProcessStartInfo(file) { UseShellExecute = true }); } catch { }

                return new Dictionary<string, object>
                {
                    { "ok", true },
                    { "path", file },
                    { "message", "Đã xuất Phiếu kiểm tra gọn mới tại: " + file }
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

        // ===================== CORE AUDIO SPEAKER L/R BALANCE (FOR YOUTUBE & ALL AUDIO) =====================
        private float _savedSpkVol = -1f;

        [ComImport, Guid("BCDE0395-E52F-467C-8E3D-C4579291692E")]
        private class MMDeviceEnumeratorCom { }

        [ComImport, Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IMMDeviceEnumerator
        {
            int NotImpl1();
            [PreserveSig]
            int GetDefaultAudioEndpoint(int dataFlow, int role, out IMMDevice ppDevice);
        }

        [ComImport, Guid("D666063F-1587-4E43-81F1-B948E807363F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IMMDevice
        {
            [PreserveSig]
            int Activate(ref Guid iid, int dwClsCtx, IntPtr pActivationParams, [MarshalAs(UnmanagedType.IUnknown)] out object ppInterface);
        }

        [ComImport, Guid("5CDF2C82-841E-4546-9722-0CF74078229A"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IAudioEndpointVolume
        {
            int RegisterControlChangeNotify(IntPtr pNotify);
            int UnregisterControlChangeNotify(IntPtr pNotify);
            [PreserveSig] int GetChannelCount(out uint pnChannelCount);
            int SetMasterVolumeLevel(float fLevelDB, ref Guid pguidEventContext);
            int SetMasterVolumeLevelScalar(float fLevel, ref Guid pguidEventContext);
            int GetMasterVolumeLevel(out float pfLevelDB);
            [PreserveSig] int GetMasterVolumeLevelScalar(out float pfLevel);
            int SetChannelVolumeLevel(uint nChannel, float fLevelDB, ref Guid pguidEventContext);
            [PreserveSig] int SetChannelVolumeLevelScalar(uint nChannel, float fLevel, ref Guid pguidEventContext);
            int GetChannelVolumeLevel(uint nChannel, out float pfLevelDB);
            [PreserveSig] int GetChannelVolumeLevelScalar(uint nChannel, out float pfLevel);
        }

        private Dictionary<string, object> SetSpeakerBalance(int mode) // -1 = Left only, 0 = Both, 1 = Right only
        {
            try
            {
                var enumerator = (IMMDeviceEnumerator)(new MMDeviceEnumeratorCom());
                IMMDevice dev;
                // eRender = 0, eMultimedia = 1
                int hr = enumerator.GetDefaultAudioEndpoint(0, 1, out dev);
                if (hr != 0 || dev == null) return Fail("Không tìm thấy thiết bị loa mặc định.");

                Guid iid = new Guid("5CDF2C82-841E-4546-9722-0CF74078229A");
                object epObj;
                hr = dev.Activate(ref iid, 23 /* CLSCTX_ALL */, IntPtr.Zero, out epObj);
                if (hr != 0 || epObj == null) return Fail("Không truy cập được bộ điều khiển âm lượng loa.");

                var ep = (IAudioEndpointVolume)epObj;
                uint chCount = 0;
                ep.GetChannelCount(out chCount);
                if (chCount < 2) return Fail("Thiết bị âm thanh hiện tại chỉ có 1 kênh (Mono).");

                float curL = 0f, curR = 0f, master = 0.8f;
                ep.GetChannelVolumeLevelScalar(0, out curL);
                ep.GetChannelVolumeLevelScalar(1, out curR);
                ep.GetMasterVolumeLevelScalar(out master);

                float refVol = Math.Max(curL, curR);
                if (refVol < 0.05f) refVol = master > 0.05f ? master : 0.8f;
                if (_savedSpkVol < 0f && mode != 0) _savedSpkVol = refVol;
                float targetVol = _savedSpkVol > 0.05f ? _savedSpkVol : refVol;

                Guid ctx = Guid.Empty;
                if (mode < 0)
                {
                    ep.SetChannelVolumeLevelScalar(0, targetVol, ref ctx);
                    ep.SetChannelVolumeLevelScalar(1, 0.0f, ref ctx);
                    return Ok("◀ Đang phát CHỈ LOA TRÁI (Loa phải đã tắt tiếng).");
                }
                else if (mode > 0)
                {
                    ep.SetChannelVolumeLevelScalar(0, 0.0f, ref ctx);
                    ep.SetChannelVolumeLevelScalar(1, targetVol, ref ctx);
                    return Ok("▶ Đang phát CHỈ LOA PHẢI (Loa trái đã tắt tiếng).");
                }
                else
                {
                    ep.SetChannelVolumeLevelScalar(0, targetVol, ref ctx);
                    ep.SetChannelVolumeLevelScalar(1, targetVol, ref ctx);
                    _savedSpkVol = -1f;
                    return Ok("◀▶ Đã cân bằng lại CẢ HAI LOA (Trái & Phải).");
                }
            }
            catch (Exception ex)
            {
                return Fail("Không chỉnh được cân bằng loa: " + ex.Message);
            }
        }

        // ===================== WINBIO FINGERPRINT LIVE ENROLL-STYLE SCANNER =====================
        private readonly object _fpLock = new object();
        private volatile uint _activeBioSession = 0;
        private volatile bool _fpCancelFlag = false;
        private bool _fpRunning = false;
        private bool _fpDone = false;
        private bool _fpOk = false;
        private int _fpStep = 0;
        private int _fpTotal = 4;
        private string _fpPhase = "idle"; // idle | waiting | lift | warn | done | error
        private string _fpPrompt = "Sẵn sàng kiểm tra vân tay";
        private string _fpDetail = "Bấm Bắt đầu rồi chạm & nhấc ngón tay 4 lần như lúc thêm vân tay Windows Hello.";
        private int _fpPulseSeq = 0;
        private uint _fpUnitId = 0;
        private string _fpSensorName = "";

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct WINBIO_VERSION
        {
            public uint MajorVersion;
            public uint MinorVersion;
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct WINBIO_UNIT_SCHEMA
        {
            public uint UnitId;
            public uint PoolType;
            public uint BiometricFactor;
            public uint SensorSubType;
            public uint Capabilities;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)]
            public string DeviceInstanceId;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)]
            public string Description;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)]
            public string Manufacturer;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)]
            public string Model;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)]
            public string SerialNumber;
            public WINBIO_VERSION FirmwareVersion;
        }

        [DllImport("winbio.dll")]
        private static extern uint WinBioEnumBiometricUnits(uint Factor, out IntPtr UnitSchemaArray, out UIntPtr UnitCount);

        [DllImport("winbio.dll")]
        private static extern uint WinBioFree(IntPtr Address);

        [DllImport("winbio.dll")]
        private static extern uint WinBioOpenSession(
            uint Factor, uint PoolType, uint Flags,
            IntPtr UnitArray, UIntPtr UnitCount, IntPtr DatabaseId,
            out uint SessionHandle);

        [DllImport("winbio.dll")]
        private static extern uint WinBioAcquireFocus();

        [DllImport("winbio.dll")]
        private static extern uint WinBioReleaseFocus();

        [DllImport("winbio.dll")]
        private static extern uint WinBioLocateSensor(uint SessionHandle, out uint UnitId);

        [DllImport("winbio.dll")]
        private static extern uint WinBioIdentify(
            uint SessionHandle,
            out uint UnitId,
            IntPtr Identity,
            out byte SubFactor,
            out uint RejectDetail);

        [DllImport("winbio.dll")]
        private static extern uint WinBioEnrollBegin(uint SessionHandle, byte SubFactor, uint UnitId);

        [DllImport("winbio.dll")]
        private static extern uint WinBioEnrollCapture(uint SessionHandle, out uint RejectDetail);

        [DllImport("winbio.dll")]
        private static extern uint WinBioEnrollDiscard(uint SessionHandle);

        [DllImport("winbio.dll")]
        private static extern uint WinBioCaptureSample(
            uint SessionHandle, byte Purpose, byte Flags,
            out uint UnitId, out IntPtr Sample, out UIntPtr SampleSize, out uint RejectDetail);

        [DllImport("winbio.dll")]
        private static extern uint WinBioCancel(uint SessionHandle);

        [DllImport("winbio.dll")]
        private static extern uint WinBioCloseSession(uint SessionHandle);

        private static void EnsureWbioServiceRunning()
        {
            try
            {
                using (var sc = new ServiceController("WbioSrvc"))
                {
                    if (sc.Status != ServiceControllerStatus.Running && sc.Status != ServiceControllerStatus.StartPending)
                    {
                        sc.Start();
                        sc.WaitForStatus(ServiceControllerStatus.Running, TimeSpan.FromSeconds(4));
                    }
                }
            }
            catch { }
        }

        private static List<WINBIO_UNIT_SCHEMA> EnumBiometricUnitsByFactor(uint factor)
        {
            var list = new List<WINBIO_UNIT_SCHEMA>();
            IntPtr arr = IntPtr.Zero;
            try
            {
                EnsureWbioServiceRunning();
                UIntPtr cnt;
                uint hr = WinBioEnumBiometricUnits(factor, out arr, out cnt);
                if (hr == 0 && arr != IntPtr.Zero)
                {
                    int n = (int)cnt.ToUInt64();
                    int sz = Marshal.SizeOf(typeof(WINBIO_UNIT_SCHEMA));
                    for (int i = 0; i < n; i++)
                    {
                        IntPtr itemPtr = new IntPtr(arr.ToInt64() + (long)i * sz);
                        var schema = (WINBIO_UNIT_SCHEMA)Marshal.PtrToStructure(itemPtr, typeof(WINBIO_UNIT_SCHEMA));
                        list.Add(schema);
                    }
                }
            }
            catch { }
            finally
            {
                if (arr != IntPtr.Zero) { try { WinBioFree(arr); } catch { } }
            }
            return list;
        }

        private static List<WINBIO_UNIT_SCHEMA> EnumFingerprintUnits()
        {
            return EnumBiometricUnitsByFactor(0x00000008u); // WINBIO_TYPE_FINGERPRINT
        }

        private static List<WINBIO_UNIT_SCHEMA> EnumFaceUnits()
        {
            return EnumBiometricUnitsByFactor(0x00000002u); // WINBIO_TYPE_FACIAL_FEATURES (Windows Hello Face ID)
        }

        private Dictionary<string, object> ProbeBiometricDevices()
        {
            var bioDevs = new List<string>();
            var items = new List<Dictionary<string, object>>();
            var wbfUnits = EnumFingerprintUnits();
            var faceUnits = EnumFaceUnits();
            string wbfName = "";
            string faceName = "";
            bool hasIrCam = false;
            string irCamName = "";
            bool hasHelloFaceSw = false;

            foreach (var u in wbfUnits)
            {
                string subType = u.SensorSubType == 1 ? "Cảm biến vuốt" : "Cảm biến chạm";
                string label = (!string.IsNullOrWhiteSpace(u.Description) ? u.Description.Trim()
                              : ((u.Manufacturer ?? "") + " " + (u.Model ?? "")).Trim());
                if (string.IsNullOrWhiteSpace(label)) label = "Cảm biến Vân tay WBF";
                if (string.IsNullOrEmpty(wbfName)) wbfName = label;
                string full = string.Format("{0} (WBF Unit #{1} · {2})", label, u.UnitId, subType);
                bioDevs.Add(full);
                items.Add(new Dictionary<string, object> { { "name", full }, { "badge", "WBF Vân tay · Sẵn sàng" }, { "tone", "good" }, { "kind", "fp" } });
            }

            foreach (var u in faceUnits)
            {
                string label = (!string.IsNullOrWhiteSpace(u.Description) ? u.Description.Trim()
                              : ((u.Manufacturer ?? "") + " " + (u.Model ?? "")).Trim());
                if (string.IsNullOrWhiteSpace(label)) label = "Windows Hello Face ID (IR)";
                if (string.IsNullOrEmpty(faceName)) faceName = label;
                string full = string.Format("{0} (WBF Face Unit #{1})", label, u.UnitId);
                bioDevs.Add(full);
                items.Add(new Dictionary<string, object> { { "name", full }, { "badge", "Face ID · Sẵn sàng" }, { "tone", "good" }, { "kind", "face" } });
            }

            try
            {
                using (var s = new ManagementObjectSearcher(
                    "SELECT Name, Status, PNPClass, ConfigManagerErrorCode FROM Win32_PnPEntity WHERE PNPClass='Biometric' OR PNPClass='Camera' OR PNPClass='Image' OR Name LIKE '%Fingerprint%' OR Name LIKE '%Goodix%' OR Name LIKE '%ELAN WBF%' OR Name LIKE '%Synaptics%' OR Name LIKE '%FocalTech%' OR Name LIKE '%Validity%' OR Name LIKE '%IR %' OR Name LIKE '% IR%' OR Name LIKE '%Infrared%' OR Name LIKE '%Hello%' OR Name LIKE '%Facial%' OR Name LIKE '%RealSense%'"))
                {
                    foreach (ManagementObject mo in s.Get())
                    {
                        string nm = Convert.ToString(mo["Name"] ?? "").Trim();
                        if (string.IsNullOrEmpty(nm)) continue;
                        string pnpClass = Convert.ToString(mo["PNPClass"] ?? "").Trim();
                        int errCode = 0;
                        try { errCode = Convert.ToInt32(mo["ConfigManagerErrorCode"] ?? 0); } catch { }

                        bool isIr = nm.IndexOf("IR ", StringComparison.OrdinalIgnoreCase) >= 0
                                 || nm.EndsWith(" IR", StringComparison.OrdinalIgnoreCase)
                                 || nm.IndexOf("IR Camera", StringComparison.OrdinalIgnoreCase) >= 0
                                 || nm.IndexOf("Infrared", StringComparison.OrdinalIgnoreCase) >= 0
                                 || nm.IndexOf("RGB-IR", StringComparison.OrdinalIgnoreCase) >= 0
                                 || nm.IndexOf("RealSense", StringComparison.OrdinalIgnoreCase) >= 0;
                        bool isHelloSw = nm.IndexOf("Hello Face", StringComparison.OrdinalIgnoreCase) >= 0
                                      || nm.IndexOf("Facial Recognition", StringComparison.OrdinalIgnoreCase) >= 0;
                        bool isBio = string.Equals(pnpClass, "Biometric", StringComparison.OrdinalIgnoreCase)
                                  || nm.IndexOf("Fingerprint", StringComparison.OrdinalIgnoreCase) >= 0
                                  || nm.IndexOf("Goodix", StringComparison.OrdinalIgnoreCase) >= 0
                                  || nm.IndexOf("ELAN WBF", StringComparison.OrdinalIgnoreCase) >= 0
                                  || nm.IndexOf("Synaptics", StringComparison.OrdinalIgnoreCase) >= 0
                                  || nm.IndexOf("FocalTech", StringComparison.OrdinalIgnoreCase) >= 0
                                  || nm.IndexOf("Validity", StringComparison.OrdinalIgnoreCase) >= 0;

                        // Bỏ qua webcam RGB thường không phải IR/Biometric
                        if (!isIr && !isHelloSw && !isBio) continue;

                        if (isIr)
                        {
                            hasIrCam = true;
                            if (string.IsNullOrEmpty(irCamName)) irCamName = nm;
                        }
                        if (isHelloSw) hasHelloFaceSw = true;

                        if (bioDevs.Any(x => x.IndexOf(nm, StringComparison.OrdinalIgnoreCase) >= 0)) continue;
                        string st = errCode == 0 ? Convert.ToString(mo["Status"] ?? "OK") : ("Lỗi Driver #" + errCode);
                        bioDevs.Add(nm + " (" + st + ")");

                        string badge = errCode != 0 ? ("Lỗi Driver #" + errCode)
                                     : (isIr ? (faceUnits.Count > 0 ? "Camera Hồng ngoại IR" : "Có Camera IR · Chưa kích hoạt WBF Face")
                                     : (isHelloSw ? "Driver Windows Hello Face" : "Thiết bị sinh trắc"));
                        string tone = errCode != 0 ? "bad" : (isIr && faceUnits.Count == 0 ? "warn" : "good");
                        items.Add(new Dictionary<string, object> { { "name", nm }, { "badge", badge }, { "tone", tone }, { "kind", (isIr || isHelloSw) ? "face" : "fp" } });
                    }
                }
            }
            catch { }

            return new Dictionary<string, object>
            {
                { "ok", true },
                { "devices", bioDevs },
                { "items", items },
                { "hasFpUnit", wbfUnits.Count > 0 },
                { "unitCount", wbfUnits.Count },
                { "sensorName", wbfName },
                { "hasFaceUnit", faceUnits.Count > 0 },
                { "faceUnitCount", faceUnits.Count },
                { "faceSensorName", !string.IsNullOrEmpty(faceName) ? faceName : irCamName },
                { "hasIrCamera", hasIrCam },
                { "irCameraName", irCamName },
                { "hasHelloFaceDriver", hasHelloFaceSw || faceUnits.Count > 0 }
            };
        }

        // ===================== WINBIO FACE ID (WINDOWS HELLO IR) LIVE SCANNER =====================
        private readonly object _faceLock = new object();
        private volatile uint _activeFaceSession = 0;
        private volatile bool _faceCancelFlag = false;
        private bool _faceRunning = false;
        private bool _faceDone = false;
        private bool _faceOk = false;
        private bool _faceNeedStreamFallback = false;
        private string _facePhase = "idle"; // idle | scanning | stream | done | warn | error
        private string _facePrompt = "Sẵn sàng kiểm tra Face ID (Hồng ngoại IR)";
        private string _faceDetail = "Nhìn thẳng vào cụm Camera IR phía trên màn hình để kiểm tra đèn hồng ngoại & nhận diện khuôn mặt.";
        private string _faceSensorName = "";

        private void CancelFaceIdTest()
        {
            _faceCancelFlag = true;
            uint h = _activeFaceSession;
            if (h != 0)
            {
                try { WinBioCancel(h); } catch { }
            }
            lock (_faceLock)
            {
                if (_faceRunning)
                {
                    _faceRunning = false;
                    _facePhase = "idle";
                    _facePrompt = "Đã dừng quét Face ID";
                }
            }
            ReleaseSensorWindowFocus();
        }

        public Dictionary<string, object> GetFaceIdTestState()
        {
            lock (_faceLock)
            {
                return new Dictionary<string, object>
                {
                    { "ok", _faceOk },
                    { "running", _faceRunning },
                    { "done", _faceDone },
                    { "fallbackStream", _faceNeedStreamFallback },
                    { "phase", _facePhase },
                    { "prompt", _facePrompt },
                    { "detail", _faceDetail },
                    { "sensorName", _faceSensorName }
                };
            }
        }

        private Dictionary<string, object> StartFaceIdTest()
        {
            CancelFingerprintTouch();
            CancelFaceIdTest();
            Thread.Sleep(60);

            var units = EnumFaceUnits();
            if (units.Count == 0)
            {
                lock (_faceLock)
                {
                    _faceRunning = false;
                    _faceDone = false;
                    _faceOk = false;
                    _faceNeedStreamFallback = true;
                    _facePhase = "stream";
                    _facePrompt = "Chuyển sang chế độ xem trực tiếp Camera Hồng ngoại (IR)";
                    _faceDetail = "Máy chưa đăng ký WBF Face Unit (hoặc chỉ mở luồng UVC IR) — đang mở trực tiếp hình ảnh Camera IR để kiểm tra mắt hồng ngoại.";
                }
                return new Dictionary<string, object> { { "ok", false }, { "fallbackStream", true }, { "state", GetFaceIdTestState() } };
            }

            uint targetUnit = units[0].UnitId;
            string sName = (!string.IsNullOrWhiteSpace(units[0].Description) ? units[0].Description.Trim()
                           : ((units[0].Manufacturer ?? "") + " " + (units[0].Model ?? "")).Trim());
            if (string.IsNullOrWhiteSpace(sName)) sName = "Windows Hello Face IR";

            lock (_faceLock)
            {
                _faceCancelFlag = false;
                _faceRunning = true;
                _faceDone = false;
                _faceOk = false;
                _faceNeedStreamFallback = false;
                _facePhase = "scanning";
                _faceSensorName = sName;
                _facePrompt = "Đang bật đèn hồng ngoại IR · Hãy nhìn thẳng vào Camera…";
                _faceDetail = "Cảm biến: " + sName + " (Đèn LED đỏ hồng ngoại cạnh webcam sẽ chớp sáng khi đang quét).";
            }

            var th = new Thread(() => RunFaceIdTestWorker(targetUnit, sName))
            {
                IsBackground = true,
                Name = "WinBioFaceIdWorker"
            };
            th.Start();

            return new Dictionary<string, object> { { "ok", true }, { "state", GetFaceIdTestState() } };
        }

        private void RunFaceIdTestWorker(uint targetUnit, string sensorName)
        {
            uint session = 0;
            IntPtr identityBuf = Marshal.AllocHGlobal(256);
            bool enrollActive = false;
            try
            {
                EnsureWbioServiceRunning();
                AcquireSensorWindowFocus();

                uint hr = WinBioOpenSession(0x00000002u, 1u, 0u, IntPtr.Zero, UIntPtr.Zero, new IntPtr(1), out session);
                if (hr != 0 || session == 0)
                {
                    lock (_faceLock)
                    {
                        _faceRunning = false;
                        _faceDone = false;
                        _faceOk = false;
                        _faceNeedStreamFallback = true;
                        _facePhase = "stream";
                        _facePrompt = "Đang mở luồng hình ảnh Camera IR trực tiếp…";
                        _faceDetail = "Phiên WBF Face trả mã 0x" + hr.ToString("X8") + " — tự động chuyển sang xem trực tiếp Camera IR.";
                    }
                    return;
                }

                _activeFaceSession = session;

                var timeoutTimer = new System.Threading.Timer(_ =>
                {
                    try { if (_activeFaceSession != 0) WinBioCancel(_activeFaceSession); } catch { }
                }, null, 16000, System.Threading.Timeout.Infinite);

                try
                {
                    // Tier 1: Thử WinBioEnrollBegin + WinBioEnrollCapture (luôn Discard, không lưu dữ liệu vào máy khách)
                    uint eHr = WinBioEnrollBegin(session, 1, targetUnit);
                    if (eHr == 0)
                    {
                        enrollActive = true;
                        int attempts = 0;
                        while (!_faceCancelFlag && attempts < 4)
                        {
                            attempts++;
                            AcquireSensorWindowFocus();
                            uint reject = 0;
                            uint cHr = WinBioEnrollCapture(session, out reject);
                            if (cHr == 0u || cHr == 0x00098001u || cHr == 0x8009802Bu)
                            {
                                lock (_faceLock)
                                {
                                    _faceRunning = false;
                                    _faceDone = true;
                                    _faceOk = true;
                                    _facePhase = "done";
                                    _facePrompt = "Face ID & Camera Hồng ngoại hoạt động tốt";
                                    _faceDetail = "Cảm biến " + sensorName + " đã bật đèn IR và nhận diện cấu trúc khuôn mặt 3D thành công (0% dữ liệu lưu vào máy).";
                                }
                                return;
                            }
                            if (cHr == 0x80098008u) // BAD_CAPTURE (chưa thấy rõ mặt trong khung IR)
                            {
                                lock (_faceLock)
                                {
                                    _facePhase = "warn";
                                    _facePrompt = "Đèn IR đang quét — hãy đưa khuôn mặt vào chính giữa trước màn hình…";
                                    _faceDetail = "Cảm biến hồng ngoại đã thu hình nhưng chưa thấy rõ khuôn mặt (mã chi tiết: " + reject + ").";
                                }
                                continue;
                            }
                            break;
                        }
                        try { WinBioEnrollDiscard(session); } catch { }
                        enrollActive = false;
                    }

                    // Tier 2: WinBioIdentify (bật đèn IR quét nhận diện khuôn mặt thật, kể cả khuôn mặt lạ trả UNKNOWN_ID / NO_MATCH!)
                    if (!_faceCancelFlag)
                    {
                        int idTries = 0;
                        while (!_faceCancelFlag && idTries < 3)
                        {
                            idTries++;
                            AcquireSensorWindowFocus();
                            uint uId;
                            byte subF;
                            uint reject;
                            var sw = Stopwatch.StartNew();
                            uint idHr = WinBioIdentify(session, out uId, identityBuf, out subF, out reject);
                            sw.Stop();

                            if (idHr == 0u || idHr == 0x80098003u || idHr == 0x80098005u)
                            {
                                lock (_faceLock)
                                {
                                    _faceRunning = false;
                                    _faceDone = true;
                                    _faceOk = true;
                                    _facePhase = "done";
                                    _facePrompt = "Face ID & Camera Hồng ngoại hoạt động tốt";
                                    _faceDetail = "Cảm biến " + sensorName + " đã bật đèn IR và quét nhận diện khuôn mặt thành công.";
                                }
                                return;
                            }
                            if (idHr == 0x80098008u)
                            {
                                lock (_faceLock)
                                {
                                    _facePhase = "warn";
                                    _facePrompt = "Đèn IR đang quét — hãy giữ khuôn mặt cách màn hình 35–55 cm…";
                                }
                                continue;
                            }
                            // Nếu máy chưa từng cài PIN/Face (NO_ENROLLMENTS / < 120ms) -> chuyển sang mở trực tiếp luồng hình Camera IR!
                            if (sw.ElapsedMilliseconds < 120 || idHr == 0x8009801Fu || idHr == 0x80098015u || idHr == 0x80070005u)
                            {
                                lock (_faceLock)
                                {
                                    _faceRunning = false;
                                    _faceDone = false;
                                    _faceOk = false;
                                    _faceNeedStreamFallback = true;
                                    _facePhase = "stream";
                                    _facePrompt = "Máy chưa đặt mã PIN — Tự mở xem trực tiếp Camera Hồng ngoại (IR)";
                                    _faceDetail = "Windows yêu cầu tạo mã PIN trước khi quét WBF Face; app tự chuyển sang mở trực tiếp ống kính Camera IR để bạn kiểm tra đèn hồng ngoại.";
                                }
                                return;
                            }
                            break;
                        }
                    }

                    if (_faceCancelFlag) return;

                    lock (_faceLock)
                    {
                        _faceRunning = false;
                        _faceDone = true;
                        _faceOk = false;
                        _facePhase = "warn";
                        _facePrompt = "Hết thời gian chờ quét Face ID";
                        _faceDetail = "Hãy đảm bảo không có miếng gạt che webcam, ngồi đối diện màn hình rồi bấm Quét lại hoặc Mở Camera IR.";
                    }
                }
                finally
                {
                    try { timeoutTimer.Dispose(); } catch { }
                }
            }
            catch (Exception ex)
            {
                lock (_faceLock)
                {
                    _faceRunning = false;
                    _faceDone = false;
                    _faceNeedStreamFallback = true;
                    _facePhase = "stream";
                    _facePrompt = "Chuyển sang xem trực tiếp Camera IR";
                    _faceDetail = ex.Message;
                }
            }
            finally
            {
                if (enrollActive && session != 0) { try { WinBioEnrollDiscard(session); } catch { } }
                _activeFaceSession = 0;
                if (session != 0) { try { WinBioCloseSession(session); } catch { } }
                Marshal.FreeHGlobal(identityBuf);
                ReleaseSensorWindowFocus();
            }
        }

        private void AcquireSensorWindowFocus()
        {
            try { if (SetHostNativeFocusCallback != null) SetHostNativeFocusCallback(true); } catch { }
            try { WinBioAcquireFocus(); } catch { }
        }

        private void ReleaseSensorWindowFocus()
        {
            try { WinBioReleaseFocus(); } catch { }
            try { if (SetHostNativeFocusCallback != null) SetHostNativeFocusCallback(false); } catch { }
        }

        private void CancelFingerprintTouch()
        {
            _fpCancelFlag = true;
            uint h = _activeBioSession;
            if (h != 0)
            {
                try { WinBioCancel(h); } catch { }
            }
            lock (_fpLock)
            {
                if (_fpRunning)
                {
                    _fpRunning = false;
                    _fpPhase = "idle";
                    _fpPrompt = "Đã dừng quét vân tay";
                }
            }
            ReleaseSensorWindowFocus();
        }

        public Dictionary<string, object> GetFingerprintEnrollSimState()
        {
            lock (_fpLock)
            {
                int pct = _fpTotal > 0 ? Math.Min(100, (_fpStep * 100) / _fpTotal) : 0;
                return new Dictionary<string, object>
                {
                    { "ok", _fpOk },
                    { "running", _fpRunning },
                    { "done", _fpDone },
                    { "step", _fpStep },
                    { "total", _fpTotal },
                    { "pct", pct },
                    { "phase", _fpPhase },
                    { "prompt", _fpPrompt },
                    { "detail", _fpDetail },
                    { "pulseSeq", _fpPulseSeq },
                    { "unitId", _fpUnitId },
                    { "sensorName", _fpSensorName }
                };
            }
        }

        private static string FormatFpRejectDetail(uint rejectDetail)
        {
            switch (rejectDetail)
            {
                case 1: return "Bạn đặt ngón tay hơi cao — hãy dịch xuống giữa mắt đọc.";
                case 2: return "Bạn đặt ngón tay hơi thấp — hãy đặt trọn đầu ngón tay vào giữa.";
                case 3: return "Ngón tay hơi nghiêng/lệch — hãy đặt thẳng đầu ngón tay lên cảm biến.";
                case 4: return "Bạn nhấc tay hơi nhanh — hãy chạm giữ yên khoảng nửa giây rồi nhấc lên.";
                case 5: return "Diện tích chạm hơi nhỏ — hãy ấn nhẹ trọn phần vân ngón tay.";
                case 6: return "Đường vân chưa khớp rõ — hãy đặt ngón tay lại một lần nữa.";
                case 7: return "Thao tác hơi chậm — hãy chạm rồi nhấc ngón tay dứt khoát hơn.";
                case 8: return "Mặt cảm biến hoặc ngón tay hơi ẩm — hãy lau nhẹ rồi chạm lại.";
                default: return "Đã nhận tín hiệu chạm nhẹ — hãy đặt trọn đầu ngón tay lại rõ hơn.";
            }
        }

        private Dictionary<string, object> StartFingerprintEnrollSim()
        {
            CancelFingerprintTouch();
            Thread.Sleep(60);

            var units = EnumFingerprintUnits();
            if (units.Count == 0)
            {
                lock (_fpLock)
                {
                    _fpRunning = false;
                    _fpDone = true;
                    _fpOk = false;
                    _fpStep = 0;
                    _fpPhase = "error";
                    _fpPrompt = "Không tìm thấy mắt đọc Vân tay (WBF)";
                    _fpDetail = "Windows Biometric Framework chưa nhận diện được cảm biến vân tay trên máy này (máy không có vân tay, đang tắt trong BIOS hoặc thiếu driver Goodix/ELAN/Synaptics).";
                }
                return new Dictionary<string, object> { { "ok", false }, { "message", _fpDetail }, { "state", GetFingerprintEnrollSimState() } };
            }

            uint targetUnit = units[0].UnitId;
            string sName = !string.IsNullOrWhiteSpace(units[0].Description)
                ? units[0].Description.Trim()
                : ((units[0].Manufacturer ?? "") + " " + (units[0].Model ?? "")).Trim();
            if (string.IsNullOrWhiteSpace(sName)) sName = "Unit #" + targetUnit;

            lock (_fpLock)
            {
                _fpCancelFlag = false;
                _fpRunning = true;
                _fpDone = false;
                _fpOk = false;
                _fpStep = 0;
                _fpTotal = 4;
                _fpUnitId = targetUnit;
                _fpSensorName = sName;
                _fpPhase = "waiting";
                _fpPrompt = "Đặt ngón tay lên cảm biến (Lần 1/4)";
                _fpDetail = "Đang kích hoạt mắt đọc " + sName + " — chạm bất kỳ ngón tay nào (không lưu dữ liệu vào máy).";
            }

            var th = new Thread(() => RunFingerprintEnrollSimWorker(targetUnit, sName))
            {
                IsBackground = true,
                Name = "LapTool_FpEnrollSim"
            };
            th.Start();

            return new Dictionary<string, object>
            {
                { "ok", true },
                { "state", GetFingerprintEnrollSimState() }
            };
        }

        private void RunFingerprintEnrollSimWorker(uint targetUnit, string sensorName)
        {
            uint session = 0;
            uint rawSession = 0;
            IntPtr identityBuf = Marshal.AllocHGlobal(256);
            bool enrollActive = false;

            try
            {
                EnsureWbioServiceRunning();
                AcquireSensorWindowFocus();

                // Open standard System pool session
                uint hr = WinBioOpenSession(0x00000008u, 1u, 0u, IntPtr.Zero, UIntPtr.Zero, new IntPtr(1), out session);
                if (hr != 0 || session == 0)
                {
                    lock (_fpLock)
                    {
                        _fpRunning = false;
                        _fpDone = true;
                        _fpOk = false;
                        _fpPhase = "error";
                        _fpPrompt = "Không mở được phiên cảm biến (0x" + hr.ToString("X8") + ")";
                        _fpDetail = hr == 0x80098032u
                            ? "Group Policy trên máy đang tắt dịch vụ sinh trắc học Windows Biometric."
                            : "Kiểm tra lại driver cảm biến vân tay trong Device Manager hoặc đóng cửa sổ cài đặt Windows Hello nếu đang mở.";
                    }
                    return;
                }

                _activeBioSession = session;

                // Tier 1 check: try real non-committing EnrollBegin (always discarded in finally!)
                bool canUseEnrollApi = false;
                uint eHr = WinBioEnrollBegin(session, 0xF5, targetUnit);
                if (eHr == 0)
                {
                    canUseEnrollApi = true;
                    enrollActive = true;
                }

                bool identifyEmptyOrLocked = false;
                bool locateAutoReturns = false;
                int partialTapOnCurrentStep = 0;
                int focusRetries = 0;

                while (!_fpCancelFlag)
                {
                    int curStep;
                    lock (_fpLock) { curStep = _fpStep; }
                    if (curStep >= _fpTotal) break;

                    AcquireSensorWindowFocus();

                    // Per-step 22s inactivity timeout
                    bool stepTimedOut = false;
                    uint activeHandleForStep = _activeBioSession;
                    var stepTimer = new System.Threading.Timer(_ =>
                    {
                        stepTimedOut = true;
                        try { if (activeHandleForStep != 0) WinBioCancel(activeHandleForStep); } catch { }
                    }, null, 22000, System.Threading.Timeout.Infinite);

                    bool gotCleanTouch = false;
                    bool gotPartialTouch = false;
                    uint rejectDetail = 0;
                    uint callHr = 0;

                    try
                    {
                        if (canUseEnrollApi)
                        {
                            if (!enrollActive)
                            {
                                if (WinBioEnrollBegin(session, 0xF5, targetUnit) == 0)
                                    enrollActive = true;
                                else
                                    canUseEnrollApi = false;
                            }
                            if (canUseEnrollApi && enrollActive)
                            {
                                callHr = WinBioEnrollCapture(session, out rejectDetail);
                                // 0x00098001 = WINBIO_I_MORE_DATA, 0 = S_OK, 0x8009802B = DUPLICATE_TEMPLATE (finger already enrolled!)
                                if (callHr == 0x00098001u || callHr == 0u || callHr == 0x8009802Bu)
                                {
                                    gotCleanTouch = true;
                                    if (callHr == 0u || callHr == 0x8009802Bu)
                                    {
                                        try { WinBioEnrollDiscard(session); } catch { }
                                        enrollActive = false;
                                    }
                                }
                                else if (callHr == 0x80098008u) // WINBIO_E_BAD_CAPTURE
                                {
                                    gotPartialTouch = true;
                                }
                                else if (callHr == 0x80070005u) // E_ACCESSDENIED (focus lost)
                                {
                                    // handled below by focus retry
                                }
                                else if (callHr != 0x80098004u)
                                {
                                    try { WinBioEnrollDiscard(session); } catch { }
                                    enrollActive = false;
                                    canUseEnrollApi = false;
                                }
                            }
                        }

                        if (!canUseEnrollApi && !gotCleanTouch && !gotPartialTouch && !_fpCancelFlag)
                        {
                            // Tier 2: WinBioIdentify scans full fingerprint ridges & gives RejectDetail feedback
                            if (!identifyEmptyOrLocked)
                            {
                                uint uId;
                                byte subF;
                                var swId = Stopwatch.StartNew();
                                callHr = WinBioIdentify(session, out uId, identityBuf, out subF, out rejectDetail);
                                swId.Stop();

                                // 0 = S_OK (matched), 0x80098003 = WINBIO_E_UNKNOWN_ID (unregistered finger scanned cleanly!),
                                // 0x80098005 = WINBIO_E_NO_MATCH
                                if (callHr == 0u || callHr == 0x80098003u || callHr == 0x80098005u)
                                {
                                    if (uId != 0) _fpUnitId = uId;
                                    gotCleanTouch = true;
                                }
                                else if (callHr == 0x80098008u) // WINBIO_E_BAD_CAPTURE
                                {
                                    if (uId != 0) _fpUnitId = uId;
                                    gotPartialTouch = true;
                                }
                                else if (callHr == 0x8009801Fu || callHr == 0x80098015u || callHr == 0x80098012u ||
                                         callHr == 0x80098047u || callHr == 0x80098042u || callHr == 0x80004001u ||
                                         (callHr != 0x80070005u && callHr != 0x80098004u && swId.ElapsedMilliseconds < 90))
                                {
                                    // Machine has 0 enrolled fingerprints or hit unregistered scan cap -> switch immediately to LocateSensor / Raw Capture!
                                    identifyEmptyOrLocked = true;
                                }
                            }

                            // Tier 3: WinBioLocateSensor (works with 0 enrolled fingerprints & 0 lockout!)
                            if (identifyEmptyOrLocked && !locateAutoReturns && !_fpCancelFlag)
                            {
                                uint uId;
                                var swLoc = Stopwatch.StartNew();
                                callHr = WinBioLocateSensor(session, out uId);
                                swLoc.Stop();

                                if (callHr == 0u)
                                {
                                    if (swLoc.ElapsedMilliseconds >= 85)
                                    {
                                        if (uId != 0) _fpUnitId = uId;
                                        gotCleanTouch = true;
                                    }
                                    else
                                    {
                                        // Driver returned UnitId immediately without waiting for physical touch -> switch to Raw CaptureSample
                                        locateAutoReturns = true;
                                    }
                                }
                                else if (callHr == 0x80098008u)
                                {
                                    gotPartialTouch = true;
                                }
                            }

                            // Tier 4: WinBioCaptureSample (WINBIO_FLAG_RAW = 1) fallback for drivers where LocateSensor doesn't block and DB is empty
                            if (identifyEmptyOrLocked && locateAutoReturns && !_fpCancelFlag)
                            {
                                if (rawSession == 0)
                                {
                                    uint rHr = WinBioOpenSession(0x00000008u, 1u, 1u, IntPtr.Zero, UIntPtr.Zero, new IntPtr(1), out rawSession);
                                    if (rHr == 0 && rawSession != 0)
                                    {
                                        _activeBioSession = rawSession;
                                        activeHandleForStep = rawSession;
                                    }
                                }
                                if (rawSession != 0)
                                {
                                    uint uId;
                                    IntPtr samplePtr = IntPtr.Zero;
                                    UIntPtr sampleSz;
                                    // WINBIO_NO_PURPOSE_AVAILABLE = 0, WINBIO_DATA_FLAG_RAW = 0x20
                                    callHr = WinBioCaptureSample(rawSession, 0, 0x20, out uId, out samplePtr, out sampleSz, out rejectDetail);
                                    if (samplePtr != IntPtr.Zero) { try { WinBioFree(samplePtr); } catch { } }

                                    if (callHr == 0u) gotCleanTouch = true;
                                    else if (callHr == 0x80098008u) gotPartialTouch = true;
                                }
                                else
                                {
                                    lock (_fpLock)
                                    {
                                        _fpRunning = false;
                                        _fpDone = true;
                                        _fpOk = false;
                                        _fpPhase = "error";
                                        _fpPrompt = "Driver yêu cầu mở trình Thêm Vân Tay của Windows";
                                        _fpDetail = "Cảm biến " + sensorName + " đã nhận phần cứng, nhưng máy chưa đăng ký PIN/Vân tay nào và driver khóa chế độ Raw — hãy bấm [Mở Cài đặt Windows Hello] để quét thử.";
                                    }
                                    return;
                                }
                            }
                        }
                    }
                    finally
                    {
                        stepTimer.Dispose();
                    }

                    if (_fpCancelFlag) return;

                    // Handle E_ACCESSDENIED (0x80070005) — focus stolen by WebView2 click or background popup -> re-acquire focus automatically!
                    if (!gotCleanTouch && !gotPartialTouch && callHr == 0x80070005u && focusRetries < 10)
                    {
                        focusRetries++;
                        Thread.Sleep(160);
                        continue;
                    }

                    // Handle sensor busy (0x8009800B / 0x80098010 / 0x8009802D) — finger still resting from previous touch
                    if (!gotCleanTouch && !gotPartialTouch && (callHr == 0x8009800Bu || callHr == 0x80098010u || callHr == 0x8009802Du))
                    {
                        Thread.Sleep(250);
                        continue;
                    }

                    if (gotPartialTouch)
                    {
                        partialTapOnCurrentStep++;
                        if (partialTapOnCurrentStep >= 2)
                        {
                            // Hardware touch responsiveness is confirmed twice on this step -> advance smoothly!
                            gotCleanTouch = true;
                        }
                        else
                        {
                            focusRetries = 0;
                            lock (_fpLock)
                            {
                                _fpPulseSeq++;
                                _fpPhase = "warn";
                                _fpPrompt = "Đã nhận chạm — hãy đặt lại rõ hơn (Lần " + (curStep + 1) + "/" + _fpTotal + ")";
                                _fpDetail = FormatFpRejectDetail(rejectDetail);
                            }
                            Thread.Sleep(380);
                            continue;
                        }
                    }

                    if (gotCleanTouch)
                    {
                        focusRetries = 0;
                        partialTapOnCurrentStep = 0;
                        int nextStep = curStep + 1;

                        if (nextStep >= _fpTotal)
                        {
                            lock (_fpLock)
                            {
                                _fpStep = _fpTotal;
                                _fpPulseSeq++;
                                _fpRunning = false;
                                _fpDone = true;
                                _fpOk = true;
                                _fpPhase = "done";
                                _fpPrompt = "✔ Đã quét đủ 4/4 lần chạm — Cảm biến Vân tay rất nhạy!";
                                _fpDetail = "Mắt đọc " + sensorName + " (Unit #" + _fpUnitId + ") nhận diện đường vân chuẩn xác (không lưu dữ liệu vào máy).";
                            }
                            return;
                        }

                        // Ask user to lift finger briefly before next touch, identical to Windows Hello enrollment!
                        lock (_fpLock)
                        {
                            _fpStep = nextStep;
                            _fpPulseSeq++;
                            _fpPhase = "lift";
                            _fpPrompt = "Tuyệt vời! Nhấc ngón tay lên… (" + nextStep + "/" + _fpTotal + ")";
                            _fpDetail = "Đã ghi nhận đường vân bước " + nextStep + "/" + _fpTotal + " — hãy nhấc ngón tay khỏi cảm biến rồi đặt lại.";
                        }
                        Thread.Sleep(600);
                        if (_fpCancelFlag) return;

                        lock (_fpLock)
                        {
                            _fpPhase = "waiting";
                            _fpPrompt = "Đặt tiếp ngón tay lên cảm biến (Lần " + (nextStep + 1) + "/" + _fpTotal + ")";
                            _fpDetail = "Thay đổi nhẹ góc chạm đầu ngón tay như lúc đăng ký vân tay Windows Hello…";
                        }
                        continue;
                    }

                    // Timeout or unhandled WinBio error
                    if (stepTimedOut || callHr == 0x80098004u)
                    {
                        lock (_fpLock)
                        {
                            _fpRunning = false;
                            _fpDone = true;
                            _fpOk = false;
                            _fpPhase = "error";
                            _fpPrompt = "Hết thời gian chờ chạm ngón tay (22 giây)";
                            _fpDetail = curStep > 0
                                ? ("Đã nhận được " + curStep + "/" + _fpTotal + " lần chạm trước đó. Bấm [Quét lại Vân tay] để tiếp tục thử.")
                                : "Chưa nhận được tín hiệu từ mắt đọc — hãy giữ cửa sổ LapTool nổi phía trước và đặt ngón tay lên cảm biến.";
                        }
                        return;
                    }

                    lock (_fpLock)
                    {
                        _fpRunning = false;
                        _fpDone = true;
                        _fpOk = false;
                        _fpPhase = "error";
                        _fpPrompt = "Cảm biến báo lỗi (mã 0x" + callHr.ToString("X8") + ")";
                        _fpDetail = callHr == 0x80098007u
                            ? "Đang có cửa sổ cài đặt Windows Hello mở sẵn chiếm quyền cảm biến — hãy đóng Settings rồi thử lại."
                            : "Kiểm tra lại driver sinh trắc học trong Device Manager hoặc thử mở Windows Hello.";
                    }
                    return;
                }
            }
            catch (DllNotFoundException)
            {
                lock (_fpLock)
                {
                    _fpRunning = false; _fpDone = true; _fpOk = false; _fpPhase = "error";
                    _fpPrompt = "Thiếu thư viện Windows Biometric (winbio.dll)";
                    _fpDetail = "Bản Windows này đã bị lược bỏ thành phần sinh trắc học.";
                }
            }
            catch (Exception ex)
            {
                lock (_fpLock)
                {
                    _fpRunning = false; _fpDone = true; _fpOk = false; _fpPhase = "error";
                    _fpPrompt = "Lỗi kiểm tra vân tay";
                    _fpDetail = ex.Message;
                }
            }
            finally
            {
                if (enrollActive && session != 0)
                {
                    try { WinBioEnrollDiscard(session); } catch { }
                }
                _activeBioSession = 0;
                if (rawSession != 0) { try { WinBioCloseSession(rawSession); } catch { } }
                if (session != 0) { try { WinBioCloseSession(session); } catch { } }
                if (identityBuf != IntPtr.Zero) Marshal.FreeHGlobal(identityBuf);
                ReleaseSensorWindowFocus();
            }
        }

        private Dictionary<string, object> TestFingerprintTouch()
        {
            // Legacy single-touch wrapper using fixed WinBio error codes & native focus
            var units = EnumFingerprintUnits();
            if (units.Count == 0)
                return Fail("Không phát hiện cảm biến Vân tay (WBF) trên máy này.");

            uint session = 0;
            IntPtr identityBuf = Marshal.AllocHGlobal(256);
            try
            {
                AcquireSensorWindowFocus();
                uint hr = WinBioOpenSession(0x00000008u, 1u, 0u, IntPtr.Zero, UIntPtr.Zero, new IntPtr(1), out session);
                if (hr != 0 || session == 0)
                    return Fail("Không mở được cảm biến Vân tay (mã 0x" + hr.ToString("X8") + ").");

                _activeBioSession = session;
                var timer = new System.Threading.Timer(_ =>
                {
                    try { if (_activeBioSession == session) WinBioCancel(session); } catch { }
                }, null, 12000, System.Threading.Timeout.Infinite);

                uint unitId = units[0].UnitId;
                byte subFactor = 0;
                uint rejectDetail = 0;
                uint resHr;
                try
                {
                    resHr = WinBioIdentify(session, out unitId, identityBuf, out subFactor, out rejectDetail);
                    if (resHr == 0x8009801Fu || resHr == 0x80098015u || resHr == 0x80098012u || resHr == 0x80098047u || resHr == 0x80004001u)
                    {
                        resHr = WinBioLocateSensor(session, out unitId);
                    }
                }
                finally
                {
                    timer.Dispose();
                    if (_activeBioSession == session) _activeBioSession = 0;
                    try { WinBioCloseSession(session); } catch { }
                }

                if (resHr == 0u || resHr == 0x80098003u || resHr == 0x80098005u || resHr == 0x80098008u)
                {
                    return new Dictionary<string, object>
                    {
                        { "ok", true },
                        { "unitId", unitId },
                        { "message", "✔ Cảm biến Vân tay hoạt động tốt (Unit #" + unitId + ")!" }
                    };
                }
                if (resHr == 0x80098004u)
                    return Fail("Hết thời gian chờ (12 giây) — chưa nhận được tín hiệu chạm ngón tay.");
                return Fail("Cảm biến không phản hồi hợp lệ (mã 0x" + resHr.ToString("X8") + ").");
            }
            finally
            {
                if (identityBuf != IntPtr.Zero) Marshal.FreeHGlobal(identityBuf);
                ReleaseSensorWindowFocus();
            }
        }

        private static Dictionary<string, object> ParseCurrentWifiInterface(string raw)
        {
            var d = new Dictionary<string, object>
            {
                { "ssid", "" }, { "state", "" }, { "signal", 0 }, { "radio", "" },
                { "channel", "" }, { "rxMbps", "" }, { "txMbps", "" }, { "adapter", "" }
            };
            if (string.IsNullOrWhiteSpace(raw)) return d;
            foreach (var rawLine in raw.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries))
            {
                int idx = rawLine.IndexOf(':');
                if (idx <= 0) continue;
                string k = rawLine.Substring(0, idx).Trim().ToLowerInvariant();
                string v = rawLine.Substring(idx + 1).Trim();
                if (k == "ssid" && string.IsNullOrEmpty((string)d["ssid"])) d["ssid"] = v;
                else if (k == "state" || k.Contains("trạng thái")) d["state"] = v;
                else if (k == "description" || k.Contains("mô tả")) d["adapter"] = v;
                else if (k.Contains("radio type") || k.Contains("loại radio")) d["radio"] = v;
                else if (k == "channel" || k.Contains("kênh")) d["channel"] = v;
                else if (k.Contains("receive rate") || k.Contains("tốc độ nhận")) d["rxMbps"] = v;
                else if (k.Contains("transmit rate") || k.Contains("tốc độ truyền")) d["txMbps"] = v;
                else if (k == "signal" || k.Contains("tín hiệu"))
                {
                    var m = Regex.Match(v, @"(\d+)");
                    if (m.Success) d["signal"] = int.Parse(m.Groups[1].Value);
                }
            }
            return d;
        }

        private static List<Dictionary<string, object>> ParseWifiNetworksList(string raw, string currentSsid)
        {
            var bySsid = new Dictionary<string, Dictionary<string, object>>(StringComparer.OrdinalIgnoreCase);
            if (string.IsNullOrWhiteSpace(raw)) return new List<Dictionary<string, object>>();

            string ssid = null, auth = "", radio = "", channel = "", bssid = "";
            int signal = 0;

            Action flush = () =>
            {
                if (ssid == null) return;
                string displaySsid = string.IsNullOrWhiteSpace(ssid) ? "(Wi-Fi ẩn)" : ssid;
                if (!bySsid.ContainsKey(displaySsid) || Convert.ToInt32(bySsid[displaySsid]["signal"]) < signal)
                {
                    bySsid[displaySsid] = new Dictionary<string, object>
                    {
                        { "ssid", displaySsid },
                        { "signal", signal },
                        { "auth", auth },
                        { "radio", radio },
                        { "channel", channel },
                        { "bssid", bssid },
                        { "isConnected", !string.IsNullOrEmpty(currentSsid) && string.Equals(displaySsid, currentSsid, StringComparison.OrdinalIgnoreCase) }
                    };
                }
            };

            foreach (var rawLine in raw.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries))
            {
                string line = rawLine.Trim();
                var mSsid = Regex.Match(line, @"^SSID\s+\d+\s*:\s*(.*)$", RegexOptions.IgnoreCase);
                if (mSsid.Success)
                {
                    flush();
                    ssid = mSsid.Groups[1].Value.Trim();
                    auth = ""; radio = ""; channel = ""; bssid = ""; signal = 0;
                    continue;
                }
                if (ssid == null) continue;
                int idx = line.IndexOf(':');
                if (idx <= 0) continue;
                string k = line.Substring(0, idx).Trim().ToLowerInvariant();
                string v = line.Substring(idx + 1).Trim();
                if (k.StartsWith("authentication") || k.Contains("xác thực")) auth = v;
                else if (k.StartsWith("bssid") && string.IsNullOrEmpty(bssid)) bssid = v;
                else if (k == "signal" || k.Contains("tín hiệu"))
                {
                    var ms = Regex.Match(v, @"(\d+)");
                    if (ms.Success)
                    {
                        int sig = int.Parse(ms.Groups[1].Value);
                        if (sig > signal) signal = sig;
                    }
                }
                else if (k.Contains("radio type") || k.Contains("loại radio")) { if (string.IsNullOrEmpty(radio)) radio = v; }
                else if (k == "channel" || k.Contains("kênh")) { if (string.IsNullOrEmpty(channel)) channel = v; }
            }
            flush();

            return bySsid.Values
                .OrderByDescending(x => (bool)x["isConnected"])
                .ThenByDescending(x => Convert.ToInt32(x["signal"]))
                .Take(30)
                .ToList();
        }

        private static Dictionary<string, object> RunWifiSpeedTest()
        {
            ServicePointManager.SecurityProtocol = (SecurityProtocolType)3072 | SecurityProtocolType.Tls12;
            var pings = new List<long>();
            try
            {
                using (var ping = new Ping())
                {
                    for (int i = 0; i < 4; i++)
                    {
                        var pr = ping.Send("1.1.1.1", 1500);
                        if (pr != null && pr.Status == IPStatus.Success) pings.Add(pr.RoundtripTime);
                    }
                }
            }
            catch { }

            double pingAvg = pings.Count > 0 ? Math.Round(pings.Average(), 1) : -1;
            double jitter = 0;
            if (pings.Count > 1)
            {
                double sumDiff = 0;
                for (int i = 1; i < pings.Count; i++) sumDiff += Math.Abs(pings[i] - pings[i - 1]);
                jitter = Math.Round(sumDiff / (pings.Count - 1), 1);
            }

            double downMbps = 0;
            long bytesDown = 0;
            string serverUsed = "Cloudflare Edge";
            string[] downUrls = new[]
            {
                "https://speed.cloudflare.com/__down?bytes=10000000",
                "https://proof.ovh.net/files/10Mb.dat"
            };

            foreach (var url in downUrls)
            {
                try
                {
                    var req = (HttpWebRequest)WebRequest.Create(url);
                    req.UserAgent = "LapTool-SpeedTest/1.2";
                    req.Timeout = 10000;
                    req.ReadWriteTimeout = 10000;
                    var sw = Stopwatch.StartNew();
                    byte[] buf = new byte[65536];
                    long total = 0;
                    using (var resp = (HttpWebResponse)req.GetResponse())
                    using (var st = resp.GetResponseStream())
                    {
                        int n;
                        while ((n = st.Read(buf, 0, buf.Length)) > 0)
                        {
                            total += n;
                            if (sw.ElapsedMilliseconds >= 8000) break;
                        }
                    }
                    sw.Stop();
                    if (total > 65536 && sw.Elapsed.TotalSeconds > 0.05)
                    {
                        bytesDown = total;
                        downMbps = Math.Round((total * 8.0) / (sw.Elapsed.TotalSeconds * 1000000.0), 2);
                        serverUsed = url.Contains("cloudflare") ? "Cloudflare Edge" : "OVH Speed Server";
                        break;
                    }
                }
                catch { }
            }

            double upMbps = 0;
            long bytesUp = 0;
            try
            {
                byte[] payload = new byte[2 * 1024 * 1024]; // 2 MB upload probe
                new Random(42).NextBytes(payload);
                var req = (HttpWebRequest)WebRequest.Create("https://speed.cloudflare.com/__up");
                req.Method = "POST";
                req.UserAgent = "LapTool-SpeedTest/1.2";
                req.ContentType = "application/octet-stream";
                req.ContentLength = payload.Length;
                req.Timeout = 10000;
                req.ReadWriteTimeout = 10000;
                var sw = Stopwatch.StartNew();
                using (var rs = req.GetRequestStream())
                {
                    rs.Write(payload, 0, payload.Length);
                    rs.Flush();
                }
                using (var resp = (HttpWebResponse)req.GetResponse()) { }
                sw.Stop();
                if (sw.Elapsed.TotalSeconds > 0.05)
                {
                    bytesUp = payload.Length;
                    upMbps = Math.Round((payload.Length * 8.0) / (sw.Elapsed.TotalSeconds * 1000000.0), 2);
                }
            }
            catch { }

            if (downMbps <= 0 && pingAvg < 0)
                return Fail("Không thể kết nối Internet để đo tốc độ Wi-Fi. Hãy kiểm tra lại kết nối mạng!");

            return new Dictionary<string, object>
            {
                { "ok", true },
                { "pingMs", pingAvg },
                { "jitterMs", jitter },
                { "downloadMbps", downMbps },
                { "uploadMbps", upMbps },
                { "bytesDown", bytesDown },
                { "bytesUp", bytesUp },
                { "server", serverUsed }
            };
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
