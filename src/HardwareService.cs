using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Management;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Text;
using System.Threading;
using DiskInfoToolkit;
using LibreHardwareMonitor.Hardware;
using Microsoft.Win32;

namespace LapDoctor
{
    public class HardwareService : IDisposable
    {
        private readonly object _lock = new object();
        private Computer _computer;
        private Timer _pollTimer;
        private bool _disposed;

        // Performance counters for exact real-time per-thread GHz without kernel driver
        private readonly List<PerformanceCounter> _threadPerfCounters = new List<PerformanceCounter>();
        private readonly List<PerformanceCounter> _threadLoadCounters = new List<PerformanceCounter>();
        private PerformanceCounter _totalCpuUtility;
        private double _cpuBaseMhz = 2500;
        private double _cpuMaxMhz = 4500;
        private int _logicalCount = Environment.ProcessorCount;
        private bool[] _isEfficiencyThread;
        private string[] _threadLabels;

        // Cached static specs & live snapshot (progressive per-section readiness)
        private Dictionary<string, object> _staticSpecs;
        private Dictionary<string, object> _liveData = new Dictionary<string, object>();
        private readonly List<int> _diskTemps = new List<int>();
        private readonly Dictionary<string, bool> _readyFlags = new Dictionary<string, bool>();
        private List<DisplayDetail> _lastDisplays = new List<DisplayDetail>();
        private List<Dictionary<string, string>> _lastProblemDevs = new List<Dictionary<string, string>>();
        private BatteryDetail _lastBattery = new BatteryDetail();
        private int _specsVersion = 1;
        private int _scanSeq = 0;
        private volatile bool _isReady = false;
        private volatile string _initStatus = "Đang tải thông số phần cứng…";
        private volatile int _initPct = 15;

        public bool IsAdmin { get; private set; }
        public bool IsReady { get { return _isReady; } }
        public double CurrentCpuTemp { get; private set; }
        public double CurrentCpuLoad { get; private set; }
        public double CurrentCpuClockGhz { get; private set; }
        public double CurrentCpuPowerW { get; private set; }
        public double CurrentGpuTemp { get; private set; }
        public double CurrentGpuLoad { get; private set; }
        public double CurrentGpuClockMhz { get; private set; }
        public double CurrentGpuPowerW { get; private set; }
        public double CurrentRamUsedGb { get; private set; }
        public double TotalRamGb { get; private set; }

        public HardwareService()
        {
            IsAdmin = CheckIsAdmin();
            InitCpuBaseClock();
            InitEmptySpecs();
            // Start progressive parallel hardware probing immediately so UI opens in < 0.2s with skeleton loading!
            ThreadPool.QueueUserWorkItem(_ => InitializeAsync());
        }

        private void InitEmptySpecs()
        {
            lock (_lock)
            {
                _readyFlags["cpu"] = false;
                _readyFlags["ram"] = false;
                _readyFlags["gpu"] = false;
                _readyFlags["disks"] = false;
                _readyFlags["board"] = false;
                _readyFlags["battery"] = false;
                _readyFlags["displays"] = false;
                _readyFlags["sensors"] = false;

                TotalRamGb = Math.Round(GetTotalPhysRamBytes() / 1073741824.0, 1);
                TimeSpan up = TimeSpan.FromMilliseconds(GetTickCount64Native());
                string uptimeStr = (up.Days > 0 ? (up.Days + " ngày ") : "") + up.Hours.ToString("00") + " giờ " + up.Minutes.ToString("00") + " phút";

                _staticSpecs = new Dictionary<string, object>
                {
                    { "isAdmin", IsAdmin },
                    { "loading", true },
                    { "ver", _specsVersion },
                    { "doneCount", 0 },
                    { "totalCount", 7 },
                    { "machine", Environment.MachineName },
                    { "os", Environment.OSVersion.VersionString },
                    { "uptime", uptimeStr },
                    { "cpu", new Dictionary<string, object> {
                        { "name", "Đang đọc CPU…" }, { "cores", 0 }, { "threads", _logicalCount },
                        { "coreDesc", "Đang đọc…" }, { "isHybrid", false }, { "baseGhz", Math.Round(_cpuBaseMhz / 1000.0, 2) },
                        { "l1Mb", 0.0 }, { "l2Mb", 0.0 }, { "l3Mb", 0.0 }, { "socket", "—" },
                        { "virt", "—" }, { "microcode", "—" }, { "threadMeta", new List<Dictionary<string, object>>() }
                    }},
                    { "ram", new Dictionary<string, object> {
                        { "totalGb", TotalRamGb }, { "maxBoardGb", 0.0 }, { "totalSlots", 0 }, { "usedSlots", 0 },
                        { "emptySlots", 0 }, { "onboardGb", 0.0 }, { "removableGb", 0.0 }, { "channel", "—" },
                        { "gen", "—" }, { "speed", 0 }, { "slots", new List<Dictionary<string, object>>() }
                    }},
                    { "gpus", new List<Dictionary<string, object>>() },
                    { "disks", new List<Dictionary<string, object>>() },
                    { "board", new Dictionary<string, object> {
                        { "maker", "—" }, { "model", "—" }, { "serial", "—" }, { "biosSerial", "—" }, { "sku", "—" },
                        { "biosVendor", "—" }, { "biosVer", "—" }, { "biosDate", "—" }, { "bootMode", "—" },
                        { "secureBoot", "—" }, { "tpm", "—" }, { "os", Environment.OSVersion.VersionString },
                        { "arch", Environment.Is64BitOperatingSystem ? "64-bit (x64)" : "32-bit (x86)" },
                        { "installDate", "—" }, { "uptime", uptimeStr }, { "activation", "—" },
                        { "oemKey", "—" }, { "defender", "—" }, { "biosPassState", "unknown" }, { "biosPassDetail", "Đang kiểm tra…" }, { "problemDevices", new List<Dictionary<string, object>>() }
                    }},
                    { "battery", new Dictionary<string, object> {
                        { "hasBattery", false }, { "status", "Đang đọc…" }, { "chargePct", 0.0 }, { "healthPct", 100.0 },
                        { "design", 0 }, { "full", 0 }, { "now", 0 }, { "cycles", 0 }, { "watts", 0.0 }, { "volt", 0.0 },
                        { "acOnline", true }, { "isCharging", false }, { "isDischarging", false }
                    }},
                    { "displays", new List<Dictionary<string, object>>() },
                    { "alerts", new List<Dictionary<string, object>>() }
                };
            }
        }

        private void InitializeAsync()
        {
            try
            {
                // Start live polling immediately (uses fast native RAM + perf counters while LHM initializes in background)
                _pollTimer = new Timer(PollRealtime, null, 300, 1000);

                // Background perf counters & LibreHardwareMonitor — NEVER block UI or static specs!
                System.Threading.Tasks.Task.Run(() =>
                {
                    InitPerfCounters();
                    PollRealtime(null);
                });
                System.Threading.Tasks.Task.Run(() =>
                {
                    InitLibreHardwareMonitor();
                    PollRealtime(null);
                    lock (_lock)
                    {
                        _readyFlags["sensors"] = true;
                        _specsVersion++;
                    }
                });

                StartProgressiveScan(true);
            }
            catch
            {
                _isReady = true;
            }
        }

        private double _l1Mb, _l2Mb, _l3Mb;
        private int _physicalCores, _pCoreCount, _eCoreCount;

        private static bool CheckIsAdmin()
        {
            try
            {
                using (var id = WindowsIdentity.GetCurrent())
                {
                    return new WindowsPrincipal(id).IsInRole(WindowsBuiltInRole.Administrator);
                }
            }
            catch { return false; }
        }

        // Native GetLogicalProcessorInformationEx for exact P-Core / E-Core & L1/L2/L3 cache detection
        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool GetLogicalProcessorInformationEx(int RelationshipType, IntPtr Buffer, ref uint ReturnedLength);

        private static void DetectCoreTopologyAndCache(
            out bool[] isEffThread,
            out string[] threadLabels,
            out double l1Mb, out double l2Mb, out double l3Mb,
            out int physCores, out int pCores, out int eCores)
        {
            int nLog = Environment.ProcessorCount;
            isEffThread = new bool[nLog];
            threadLabels = new string[nLog];
            l1Mb = 0; l2Mb = 0; l3Mb = 0;
            physCores = 0; pCores = 0; eCores = 0;

            for (int i = 0; i < nLog; i++) threadLabels[i] = "C" + i;

            try
            {
                // 0 = RelationProcessorCore, 2 = RelationCache
                uint len = 0;
                GetLogicalProcessorInformationEx(0, IntPtr.Zero, ref len);
                if (len > 0)
                {
                    IntPtr buf = Marshal.AllocHGlobal((int)len);
                    try
                    {
                        if (GetLogicalProcessorInformationEx(0, buf, ref len))
                        {
                            var coreMasks = new List<Tuple<ulong, byte, int>>();
                            int offset = 0;
                            while (offset + 8 <= len)
                            {
                                int rel = Marshal.ReadInt32(buf, offset);
                                int size = Marshal.ReadInt32(buf, offset + 4);
                                if (size <= 0) break;
                                if (rel == 0)
                                {
                                    byte flags = Marshal.ReadByte(buf, offset + 8);
                                    byte effClass = Marshal.ReadByte(buf, offset + 9);
                                    // GroupCount at offset + 30 (ushort), first GROUP_AFFINITY mask at offset + 32 (IntPtr)
                                    ulong mask = (ulong)(IntPtr.Size == 8 ? Marshal.ReadInt64(buf, offset + 32) : Marshal.ReadInt32(buf, offset + 32));
                                    int threadsInCore = CountBits(mask);
                                    coreMasks.Add(Tuple.Create(mask, effClass, threadsInCore));
                                }
                                offset += size;
                            }

                            physCores = coreMasks.Count;
                            bool hasHybridEff = coreMasks.Any(c => c.Item2 > 0);
                            bool hasHybridSmt = coreMasks.Any(c => c.Item3 > 1) && coreMasks.Any(c => c.Item3 == 1);

                            int pIdx = 0, eIdx = 0, cIdx = 0;
                            foreach (var cm in coreMasks)
                            {
                                bool isE = false;
                                if (hasHybridEff)
                                    isE = cm.Item2 == 0; // On Intel Alder/Raptor Lake, EfficiencyClass 1 = P-core, 0 = E-core
                                else if (hasHybridSmt)
                                    isE = cm.Item3 == 1;

                                if (hasHybridEff || hasHybridSmt)
                                {
                                    if (isE) eCores++; else pCores++;
                                }

                                int subT = 0;
                                for (int bit = 0; bit < 64 && bit < nLog; bit++)
                                {
                                    if ((cm.Item1 & (1UL << bit)) != 0)
                                    {
                                        isEffThread[bit] = isE;
                                        if (hasHybridEff || hasHybridSmt)
                                            threadLabels[bit] = (isE ? ("E" + (eIdx + 1)) : ("P" + (pIdx + 1))) + "·T" + bit;
                                        else
                                            threadLabels[bit] = "C" + (cIdx + 1) + (cm.Item3 > 1 ? ("·T" + subT) : "");
                                        subT++;
                                    }
                                }
                                if (isE) eIdx++; else pIdx++;
                                cIdx++;
                            }
                        }
                    }
                    finally { Marshal.FreeHGlobal(buf); }
                }

                // Cache sizes
                uint cLen = 0;
                GetLogicalProcessorInformationEx(2, IntPtr.Zero, ref cLen);
                if (cLen > 0)
                {
                    IntPtr cBuf = Marshal.AllocHGlobal((int)cLen);
                    try
                    {
                        if (GetLogicalProcessorInformationEx(2, cBuf, ref cLen))
                        {
                            ulong l1Bytes = 0, l2Bytes = 0, l3Bytes = 0;
                            int offset = 0;
                            while (offset + 8 <= cLen)
                            {
                                int rel = Marshal.ReadInt32(cBuf, offset);
                                int size = Marshal.ReadInt32(cBuf, offset + 4);
                                if (size <= 0) break;
                                if (rel == 2)
                                {
                                    byte level = Marshal.ReadByte(cBuf, offset + 8);
                                    uint cacheSize = (uint)Marshal.ReadInt32(cBuf, offset + 16);
                                    if (level == 1) l1Bytes += cacheSize;
                                    else if (level == 2) l2Bytes += cacheSize;
                                    else if (level == 3) l3Bytes += cacheSize;
                                }
                                offset += size;
                            }
                            l1Mb = Math.Round(l1Bytes / 1048576.0, 2);
                            l2Mb = Math.Round(l2Bytes / 1048576.0, 2);
                            l3Mb = Math.Round(l3Bytes / 1048576.0, 2);
                        }
                    }
                    finally { Marshal.FreeHGlobal(cBuf); }
                }
            }
            catch { }
        }

        private static int CountBits(ulong v)
        {
            int c = 0;
            while (v != 0) { v &= (v - 1); c++; }
            return c;
        }

        private void InitCpuBaseClock()
        {
            try
            {
                using (var rk = Registry.LocalMachine.OpenSubKey(@"HARDWARE\DESCRIPTION\System\CentralProcessor\0"))
                {
                    if (rk != null)
                    {
                        object mhz = rk.GetValue("~MHz");
                        if (mhz != null) _cpuBaseMhz = Convert.ToDouble(mhz);
                    }
                }
            }
            catch { }
        }

        private void InitPerfCounters()
        {
            try
            {
                _totalCpuUtility = new PerformanceCounter("Processor", "% Processor Time", "_Total", true);
                _totalCpuUtility.NextValue();
            }
            catch { }

            try
            {
                var cat = new PerformanceCounterCategory("Processor Information");
                var names = cat.GetInstanceNames()
                    .Where(n => n.Contains(",") && !n.Contains("_Total"))
                    .OrderBy(n =>
                    {
                        var p = n.Split(',');
                        int g = 0, idx = 0;
                        int.TryParse(p[0], out g);
                        if (p.Length > 1) int.TryParse(p[1], out idx);
                        return g * 256 + idx;
                    })
                    .ToList();

                foreach (var inst in names)
                {
                    try
                    {
                        var pc = new PerformanceCounter("Processor Information", "% Processor Performance", inst, true);
                        pc.NextValue();
                        _threadPerfCounters.Add(pc);

                        var lc = new PerformanceCounter("Processor Information", "% Processor Time", inst, true);
                        lc.NextValue();
                        _threadLoadCounters.Add(lc);
                    }
                    catch { }
                }
            }
            catch { }
        }

        private string _oemFanProvider = null; // null = not probed yet, "none", "asus", "hp", "win32"
        private DateTime _lastOemFanPoll = DateTime.MinValue;
        private List<Dictionary<string, object>> _cachedOemFans = new List<Dictionary<string, object>>();

        private void InitLibreHardwareMonitor()
        {
            try
            {
                _computer = new Computer
                {
                    IsCpuEnabled = true,
                    IsGpuEnabled = true,
                    IsMemoryEnabled = true,
                    IsMotherboardEnabled = true,
                    IsControllerEnabled = true,
                    IsStorageEnabled = true,
                    IsBatteryEnabled = true
                };
                _computer.Open();
            }
            catch { }
        }

        private List<Dictionary<string, object>> ReadLaptopOemFans(out string source)
        {
            source = "";
            if (_oemFanProvider == "none") return _cachedOemFans;
            if ((DateTime.UtcNow - _lastOemFanPoll).TotalMilliseconds < 1800 && _oemFanProvider != null)
            {
                source = _oemFanProvider == "asus" ? "ASUS WMI" : (_oemFanProvider == "hp" ? "HP BIOS WMI" : "Win32_Fan");
                return _cachedOemFans;
            }
            _lastOemFanPoll = DateTime.UtcNow;

            var list = new List<Dictionary<string, object>>();
            try
            {
                // 1. ASUS Laptop ATK WMI (ROG / TUF / ZenBook / VivoBook)
                if (_oemFanProvider == null || _oemFanProvider == "asus")
                {
                    try
                    {
                        using (var s = new ManagementObjectSearcher(@"root\wmi", "SELECT * FROM AsusAtkWmi_WMNB"))
                        {
                            foreach (ManagementObject obj in s.Get())
                            {
                                using (obj)
                                {
                                    // 0x00110013 = CPU Fan, 0x00110014 = GPU Fan (returns RPM / 100 or raw RPM depending on model)
                                    uint[] devIds = new uint[] { 0x00110013u, 0x00110014u };
                                    string[] names = new string[] { "Quạt CPU", "Quạt GPU" };
                                    for (int i = 0; i < devIds.Length; i++)
                                    {
                                        try
                                        {
                                            var inP = obj.GetMethodParameters("DSTS");
                                            inP["Device_ID"] = devIds[i];
                                            var outP = obj.InvokeMethod("DSTS", inP, null);
                                            if (outP != null && outP["device_status"] != null)
                                            {
                                                uint raw = Convert.ToUInt32(outP["device_status"]);
                                                uint val = raw & 0xFFFFu;
                                                if (val > 0 && val < 20000)
                                                {
                                                    double rpm = val < 150 ? val * 100.0 : val;
                                                    list.Add(new Dictionary<string, object> { { "name", names[i] }, { "rpm", Math.Round(rpm, 0) } });
                                                }
                                            }
                                        }
                                        catch { }
                                    }
                                    break;
                                }
                            }
                        }
                        if (list.Count > 0)
                        {
                            _oemFanProvider = "asus";
                            _cachedOemFans = list;
                            source = "ASUS WMI";
                            return list;
                        }
                    }
                    catch { }
                }

                // 2. HP Laptop InstrumentedBIOS (Omen / Victus / EliteBook / ZBook)
                if (_oemFanProvider == null || _oemFanProvider == "hp")
                {
                    try
                    {
                        using (var s = new ManagementObjectSearcher(@"root\HP\InstrumentedBIOS", "SELECT Name, CurrentReading FROM HP_BIOSNumericSensor"))
                        {
                            foreach (ManagementObject obj in s.Get())
                            {
                                using (obj)
                                {
                                    string n = (obj["Name"] ?? "").ToString();
                                    if (n.IndexOf("Fan", StringComparison.OrdinalIgnoreCase) >= 0)
                                    {
                                        double rpm = 0;
                                        if (obj["CurrentReading"] != null) double.TryParse(obj["CurrentReading"].ToString(), out rpm);
                                        if (rpm >= 0 && rpm < 20000)
                                            list.Add(new Dictionary<string, object> { { "name", n }, { "rpm", Math.Round(rpm, 0) } });
                                    }
                                }
                            }
                        }
                        if (list.Count > 0)
                        {
                            _oemFanProvider = "hp";
                            _cachedOemFans = list;
                            source = "HP BIOS WMI";
                            return list;
                        }
                    }
                    catch { }
                }

                // 3. Standard Win32_Fan fallback (some Lenovo/Dell/Acer ACPI implementations)
                if (_oemFanProvider == null || _oemFanProvider == "win32")
                {
                    try
                    {
                        using (var s = new ManagementObjectSearcher(@"root\cimv2", "SELECT Name, DesiredSpeed FROM Win32_Fan"))
                        {
                            int idx = 1;
                            foreach (ManagementObject obj in s.Get())
                            {
                                using (obj)
                                {
                                    double rpm = 0;
                                    if (obj["DesiredSpeed"] != null) double.TryParse(obj["DesiredSpeed"].ToString(), out rpm);
                                    if (rpm > 0 && rpm < 20000)
                                    {
                                        string n = (obj["Name"] ?? ("Quạt #" + idx)).ToString();
                                        list.Add(new Dictionary<string, object> { { "name", n }, { "rpm", Math.Round(rpm, 0) } });
                                        idx++;
                                    }
                                }
                            }
                        }
                        if (list.Count > 0)
                        {
                            _oemFanProvider = "win32";
                            _cachedOemFans = list;
                            source = "Win32_Fan";
                            return list;
                        }
                    }
                    catch { }
                }

                if (_oemFanProvider == null) _oemFanProvider = "none";
            }
            catch
            {
                if (_oemFanProvider == null) _oemFanProvider = "none";
            }
            _cachedOemFans = list;
            return list;
        }

        public void ReinitSensors()
        {
            lock (_lock)
            {
                try { if (_computer != null) _computer.Close(); } catch { }
                _computer = null;
                InitLibreHardwareMonitor();
            }
            PollRealtime(null);
        }

        public Dictionary<string, object> GetSpecsSnapshot(bool forceRefresh)
        {
            if (forceRefresh)
                StartProgressiveScan(true);

            lock (_lock)
            {
                var snap = new Dictionary<string, object>(_staticSpecs);
                var readyCopy = new Dictionary<string, object>();
                foreach (var kv in _readyFlags) readyCopy[kv.Key] = kv.Value;
                snap["ready"] = readyCopy;
                snap["loading"] = !_isReady;
                snap["ver"] = _specsVersion;
                snap["pct"] = _initPct;
                snap["status"] = _initStatus;
                return snap;
            }
        }

        public Dictionary<string, object> GetLiveSnapshot()
        {
            lock (_lock)
            {
                return new Dictionary<string, object>(_liveData);
            }
        }

        private void PublishSection(int seq, string key, Action updateAction, bool refreshAlerts)
        {
            lock (_lock)
            {
                if (seq != _scanSeq) return;
                updateAction();
                _readyFlags[key] = true;

                int done = 0;
                string[] staticKeys = new[] { "cpu", "ram", "gpu", "disks", "board", "battery", "displays" };
                for (int i = 0; i < staticKeys.Length; i++)
                {
                    bool v;
                    if (_readyFlags.TryGetValue(staticKeys[i], out v) && v) done++;
                }

                _staticSpecs["doneCount"] = done;
                _staticSpecs["totalCount"] = staticKeys.Length;
                _initPct = Math.Min(100, 10 + (done * 90 / staticKeys.Length));

                if (refreshAlerts)
                {
                    try { _staticSpecs["alerts"] = BuildAttentionAlerts(_staticSpecs, _lastDisplays, _lastProblemDevs, _lastBattery); }
                    catch { }
                }

                if (done >= staticKeys.Length)
                {
                    _isReady = true;
                    _staticSpecs["loading"] = false;
                    _initStatus = "Hoàn tất";
                }
                else
                {
                    _initStatus = "Đang tải phần cứng (" + done + "/" + staticKeys.Length + ")…";
                }
                _specsVersion++;
            }
        }

        public void BuildStaticSpecs(bool reloadDisks)
        {
            StartProgressiveScan(reloadDisks);
        }

        public void StartProgressiveScan(bool reloadDisks)
        {
            int seq;
            lock (_lock)
            {
                seq = ++_scanSeq;
                _isReady = false;
                _initPct = 10;
                _initStatus = "Đang tải phần cứng (0/7)…";
                _readyFlags["cpu"] = false;
                _readyFlags["ram"] = false;
                _readyFlags["gpu"] = false;
                _readyFlags["disks"] = false;
                _readyFlags["board"] = false;
                _readyFlags["battery"] = false;
                _readyFlags["displays"] = false;
                _staticSpecs["loading"] = true;
                _staticSpecs["doneCount"] = 0;
                _staticSpecs["totalCount"] = 7;
                _specsVersion++;
            }

            // 1. Displays (EDID + Color Gamut) — fastest (~20-60ms)
            System.Threading.Tasks.Task.Run(() =>
            {
                try
                {
                    var disps = LowLevelHardware.ReadDisplays();
                    var dispList = new List<Dictionary<string, object>>();
                    foreach (var d in disps)
                    {
                        dispList.Add(new Dictionary<string, object>
                        {
                            { "deviceName", d.DeviceName },
                            { "name", d.FriendlyName },
                            { "edid", d.EdidCode },
                            { "maker", d.Manufacturer },
                            { "yearWeek", d.PanelYearWeek },
                            { "primary", d.IsPrimary },
                            { "internal", d.IsInternal },
                            { "curW", d.CurrentWidth },
                            { "curH", d.CurrentHeight },
                            { "curHz", d.CurrentHz },
                            { "maxW", d.MaxWidth },
                            { "maxH", d.MaxHeight },
                            { "maxHz", d.MaxHz },
                            { "maxHzNative", d.MaxHzAtNative },
                            { "inches", d.DiagonalInches },
                            { "ppi", d.Ppi },
                            { "bitDepth", d.BitDepth },
                            { "scale", d.ScalePct },
                            { "touchPoints", d.MaxTouchPoints },
                            { "hasGamut", d.HasColorGamut },
                            { "srgbCov", d.SrgbCoverage },
                            { "srgbVol", d.SrgbVolume },
                            { "p3Cov", d.DciP3Coverage },
                            { "p3Vol", d.DciP3Volume },
                            { "adobeCov", d.AdobeRgbCoverage },
                            { "ntscCov", d.NtscCoverage },
                            { "ntscVol", d.NtscVolume },
                            { "whiteK", d.WhitePointK },
                            { "colorGrade", d.ColorGrade },
                            { "chromaText", d.ChromaticityText },
                            { "modes", d.SupportedModes }
                        });
                    }
                    PublishSection(seq, "displays", () => { _lastDisplays = disps; _staticSpecs["displays"] = dispList; }, true);
                }
                catch { PublishSection(seq, "displays", () => { }, false); }
            });

            // 2. Battery — fastest (~20-60ms)
            System.Threading.Tasks.Task.Run(() =>
            {
                try
                {
                    var bat = LowLevelHardware.ReadBattery();
                    var batDict = BuildBatteryDict(bat);
                    PublishSection(seq, "battery", () => { _lastBattery = bat; _staticSpecs["battery"] = batDict; }, true);
                }
                catch { PublishSection(seq, "battery", () => { }, false); }
            });

            // 3. RAM (SMBIOS + WMI) — fast (~100-300ms)
            System.Threading.Tasks.Task.Run(() =>
            {
                try
                {
                    var ram = LowLevelHardware.ReadRamFromSmbiosAndWmi();
                    double totalGb = ram.TotalGB > 0 ? ram.TotalGB : Math.Round(GetTotalPhysRamBytes() / 1073741824.0, 1);
                    TotalRamGb = totalGb;
                    var ramSlotsOut = new List<Dictionary<string, object>>();
                    foreach (var sl in ram.Slots)
                    {
                        ramSlotsOut.Add(new Dictionary<string, object>
                        {
                            { "locator", sl.Locator },
                            { "bank", sl.Bank },
                            { "populated", sl.Populated },
                            { "isOnboard", sl.IsOnboard },
                            { "formFactor", sl.FormFactorName },
                            { "memType", sl.MemoryTypeName },
                            { "sizeGb", sl.SizeGB },
                            { "speed", sl.SpeedMTs },
                            { "cfgSpeed", sl.ConfiguredSpeedMTs },
                            { "maker", sl.Manufacturer },
                            { "part", sl.PartNumber },
                            { "serial", sl.SerialNumber }
                        });
                    }
                    var ramDict = new Dictionary<string, object>
                    {
                        { "totalGb", totalGb },
                        { "maxBoardGb", ram.MaxBoardGB },
                        { "totalSlots", ram.TotalSlots },
                        { "usedSlots", ram.UsedSlots },
                        { "emptySlots", ram.EmptySlots },
                        { "onboardGb", ram.OnboardGB },
                        { "removableGb", ram.RemovableGB },
                        { "channel", ram.ChannelMode },
                        { "gen", ram.MemoryGeneration },
                        { "speed", ram.ActiveSpeedMTs },
                        { "slots", ramSlotsOut }
                    };
                    PublishSection(seq, "ram", () => { _staticSpecs["ram"] = ramDict; }, false);
                }
                catch { PublishSection(seq, "ram", () => { }, false); }
            });

            // 4. CPU (Native topology + Win32_Processor + Registry microcode) — fast (~150-350ms)
            System.Threading.Tasks.Task.Run(() =>
            {
                try
                {
                    DetectCoreTopologyAndCache(out _isEfficiencyThread, out _threadLabels, out _l1Mb, out _l2Mb, out _l3Mb, out _physicalCores, out _pCoreCount, out _eCoreCount);

                    string cpuName = "CPU", cpuSocket = "—", cpuVirt = "—", cpuMicrocode = "—";
                    int wmiCores = _physicalCores, wmiThreads = _logicalCount;
                    try
                    {
                        using (var s = new ManagementObjectSearcher("SELECT Name, NumberOfCores, NumberOfLogicalProcessors, MaxClockSpeed, SocketDesignation, VirtualizationFirmwareEnabled, L2CacheSize, L3CacheSize FROM Win32_Processor"))
                        {
                            foreach (ManagementObject mo in s.Get())
                            {
                                cpuName = Clean(mo["Name"]);
                                int nc = (int)LowLevelHardware.ToULong(mo["NumberOfCores"]);
                                int nl = (int)LowLevelHardware.ToULong(mo["NumberOfLogicalProcessors"]);
                                if (nc > 0 && _physicalCores == 0) wmiCores = nc;
                                if (nl > 0) wmiThreads = nl;
                                double mx = LowLevelHardware.ToULong(mo["MaxClockSpeed"]);
                                if (mx > _cpuBaseMhz) _cpuMaxMhz = mx;
                                cpuSocket = Clean(mo["SocketDesignation"]);
                                if (mo["VirtualizationFirmwareEnabled"] != null)
                                    cpuVirt = Convert.ToBoolean(mo["VirtualizationFirmwareEnabled"]) ? "Đã bật (VT-x / AMD-V)" : "Đang tắt";
                                if (_l2Mb <= 0) _l2Mb = Math.Round(LowLevelHardware.ToULong(mo["L2CacheSize"]) / 1024.0, 2);
                                if (_l3Mb <= 0) _l3Mb = Math.Round(LowLevelHardware.ToULong(mo["L3CacheSize"]) / 1024.0, 2);
                                break;
                            }
                        }
                        using (var rk = Registry.LocalMachine.OpenSubKey(@"HARDWARE\DESCRIPTION\System\CentralProcessor\0"))
                        {
                            if (rk != null)
                            {
                                byte[] rev = rk.GetValue("Update Revision") as byte[];
                                if (rev != null && rev.Length >= 8)
                                {
                                    uint mc = BitConverter.ToUInt32(rev, 4);
                                    if (mc == 0) mc = BitConverter.ToUInt32(rev, 0);
                                    if (mc > 0) cpuMicrocode = "0x" + mc.ToString("X");
                                }
                            }
                        }
                    }
                    catch { }

                    string coreDesc = (_pCoreCount > 0 && _eCoreCount > 0)
                        ? (wmiCores + " nhân (" + _pCoreCount + " P-core + " + _eCoreCount + " E-core)")
                        : (wmiCores + " nhân vật lý");

                    var threadMeta = new List<Dictionary<string, object>>();
                    for (int i = 0; i < _logicalCount; i++)
                    {
                        threadMeta.Add(new Dictionary<string, object>
                        {
                            { "idx", i },
                            { "label", (_threadLabels != null && i < _threadLabels.Length) ? _threadLabels[i] : ("T" + i) },
                            { "isE", _isEfficiencyThread != null && i < _isEfficiencyThread.Length && _isEfficiencyThread[i] }
                        });
                    }

                    var cpuDict = new Dictionary<string, object>
                    {
                        { "name", cpuName },
                        { "cores", wmiCores },
                        { "threads", wmiThreads },
                        { "coreDesc", coreDesc },
                        { "isHybrid", _pCoreCount > 0 && _eCoreCount > 0 },
                        { "baseGhz", Math.Round(_cpuBaseMhz / 1000.0, 2) },
                        { "l1Mb", _l1Mb },
                        { "l2Mb", _l2Mb },
                        { "l3Mb", _l3Mb },
                        { "socket", cpuSocket },
                        { "virt", cpuVirt },
                        { "microcode", cpuMicrocode },
                        { "threadMeta", threadMeta }
                    };
                    PublishSection(seq, "cpu", () => { _staticSpecs["cpu"] = cpuDict; }, false);
                }
                catch { PublishSection(seq, "cpu", () => { }, false); }
            });

            // 5. GPUs (True 64-bit VRAM + Discrete vs Integrated)
            System.Threading.Tasks.Task.Run(() =>
            {
                try
                {
                    var gpus = ReadGpuSpecs();
                    PublishSection(seq, "gpu", () => { _staticSpecs["gpus"] = gpus; }, false);
                }
                catch { PublishSection(seq, "gpu", () => { }, false); }
            });

            // 6. Mainboard, BIOS, OS, Security, Problematic Devices
            System.Threading.Tasks.Task.Run(() =>
            {
                try
                {
                    string machineModel = Environment.MachineName;
                    string sysMaker = "";
                    string osCaption = Environment.OSVersion.VersionString;
                    string osBuild = "";
                    string osInstallDate = "—";
                    string biosVendor = "—", biosVer = "—", biosDate = "—", biosSerial = "—", sysSku = "—";
                    string boardMaker = "—", boardModel = "—", boardSerial = "—";

                    try
                    {
                        using (var s = new ManagementObjectSearcher("SELECT Manufacturer, Model, SystemSKUNumber FROM Win32_ComputerSystem"))
                        {
                            foreach (ManagementObject mo in s.Get())
                            {
                                sysMaker = Convert.ToString(mo["Manufacturer"] ?? "").Trim();
                                string mdl = Convert.ToString(mo["Model"] ?? "").Trim();
                                sysSku = Clean(mo["SystemSKUNumber"]);
                                if (!string.IsNullOrEmpty(mdl) && !mdl.Equals("System Product Name", StringComparison.OrdinalIgnoreCase))
                                    machineModel = (sysMaker + " " + mdl).Trim();
                            }
                        }
                        using (var s = new ManagementObjectSearcher("SELECT Manufacturer, Product, SerialNumber FROM Win32_BaseBoard"))
                        {
                            foreach (ManagementObject mo in s.Get())
                            {
                                boardMaker = Clean(mo["Manufacturer"]);
                                boardModel = Clean(mo["Product"]);
                                boardSerial = Clean(mo["SerialNumber"]);
                                if (machineModel == Environment.MachineName && boardModel != "—")
                                    machineModel = (boardMaker != "—" ? boardMaker + " " : "") + boardModel;
                            }
                        }
                        using (var s = new ManagementObjectSearcher("SELECT Manufacturer, SMBIOSBIOSVersion, ReleaseDate, SerialNumber FROM Win32_BIOS"))
                        {
                            foreach (ManagementObject mo in s.Get())
                            {
                                biosVendor = Clean(mo["Manufacturer"]);
                                biosVer = Clean(mo["SMBIOSBIOSVersion"]);
                                biosSerial = Clean(mo["SerialNumber"]);
                                string rd = Convert.ToString(mo["ReleaseDate"] ?? "");
                                if (rd.Length >= 8)
                                    biosDate = rd.Substring(6, 2) + "/" + rd.Substring(4, 2) + "/" + rd.Substring(0, 4);
                            }
                        }
                        using (var s = new ManagementObjectSearcher("SELECT Caption, BuildNumber, InstallDate, OSArchitecture FROM Win32_OperatingSystem"))
                        {
                            foreach (ManagementObject mo in s.Get())
                            {
                                osCaption = Clean(mo["Caption"]);
                                osBuild = Clean(mo["BuildNumber"]);
                                string id = Convert.ToString(mo["InstallDate"] ?? "");
                                if (id.Length >= 8)
                                    osInstallDate = id.Substring(6, 2) + "/" + id.Substring(4, 2) + "/" + id.Substring(0, 4);
                            }
                        }
                    }
                    catch { }

                    TimeSpan up = TimeSpan.FromMilliseconds(GetTickCount64Native());
                    string uptimeStr = (up.Days > 0 ? (up.Days + " ngày ") : "") + up.Hours.ToString("00") + " giờ " + up.Minutes.ToString("00") + " phút";
                    string osFull = osCaption + (!string.IsNullOrEmpty(osBuild) ? (" (Build " + osBuild + ")") : "");

                    // Publish machine & OS early for the top header bar
                    lock (_lock)
                    {
                        if (seq == _scanSeq)
                        {
                            _staticSpecs["machine"] = machineModel;
                            _staticSpecs["os"] = osFull;
                            _staticSpecs["uptime"] = uptimeStr;
                            _specsVersion++;
                        }
                    }

                    bool secureBoot = CheckSecureBoot();
                    string tpmInfo = CheckTpm();
                    bool defenderOn = CheckDefender();
                    string winActivation = CheckActivationQuick();
                    string oemKey = ReadOemProductKey();
                    var problemDevs = ReadProblematicDevices();
                    string biosPassState, biosPassDetail;
                    DetectBiosPassword(out biosPassState, out biosPassDetail);

                    var boardDict = new Dictionary<string, object>
                    {
                        { "maker", boardMaker },
                        { "model", boardModel },
                        { "serial", boardSerial },
                        { "biosSerial", biosSerial },
                        { "sku", sysSku },
                        { "biosVendor", biosVendor },
                        { "biosVer", biosVer },
                        { "biosDate", biosDate },
                        { "bootMode", CheckIsUefi() ? "UEFI" : "Legacy BIOS" },
                        { "secureBoot", secureBoot ? "Đang bật" : "Đang tắt" },
                        { "tpm", tpmInfo },
                        { "biosPassState", biosPassState },
                        { "biosPassDetail", biosPassDetail },
                        { "os", osFull },
                        { "arch", Environment.Is64BitOperatingSystem ? "64-bit (x64)" : "32-bit (x86)" },
                        { "installDate", osInstallDate },
                        { "uptime", uptimeStr },
                        { "activation", winActivation },
                        { "oemKey", oemKey },
                        { "defender", defenderOn ? "Đang bật bảo vệ thời gian thực" : "Tắt hoặc dùng Antivirus khác" },
                        { "problemDevices", problemDevs }
                    };

                    PublishSection(seq, "board", () =>
                    {
                        _lastProblemDevs = problemDevs;
                        _staticSpecs["machine"] = machineModel;
                        _staticSpecs["os"] = osFull;
                        _staticSpecs["uptime"] = uptimeStr;
                        _staticSpecs["board"] = boardDict;
                    }, true);
                }
                catch { PublishSection(seq, "board", () => { }, false); }
            });

            // 7. Storage Drives (DiskInfoToolkit + SMART) — slowest on old HDDs, runs fully isolated
            System.Threading.Tasks.Task.Run(() =>
            {
                try
                {
                    var disks = ReadStorageSpecs(reloadDisks);
                    PublishSection(seq, "disks", () => { _staticSpecs["disks"] = disks; }, true);
                }
                catch { PublishSection(seq, "disks", () => { }, false); }
            });
        }

        private List<Dictionary<string, object>> ReadGpuSpecs()
        {
            var regVram = new Dictionary<string, ulong>(StringComparer.OrdinalIgnoreCase);
            try
            {
                using (var cls = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Control\Class\{4d36e968-e325-11ce-bfc1-08002be10318}"))
                {
                    if (cls != null)
                    {
                        foreach (var sub in cls.GetSubKeyNames())
                        {
                            if (!sub.StartsWith("0")) continue;
                            using (var k = cls.OpenSubKey(sub))
                            {
                                if (k == null) continue;
                                string desc = Convert.ToString(k.GetValue("DriverDesc") ?? "").Trim();
                                object qw = k.GetValue("HardwareInformation.qwMemorySize");
                                if (!string.IsNullOrEmpty(desc) && qw != null)
                                {
                                    ulong bytes = 0;
                                    byte[] qwBytes = qw as byte[];
                                    if (qw is long) bytes = (ulong)(long)qw;
                                    else if (qwBytes != null && qwBytes.Length >= 8) bytes = BitConverter.ToUInt64(qwBytes, 0);
                                    else ulong.TryParse(qw.ToString(), out bytes);
                                    if (bytes > 0) regVram[desc] = bytes;
                                }
                            }
                        }
                    }
                }
            }
            catch { }

            var list = new List<Dictionary<string, object>>();
            try
            {
                using (var s = new ManagementObjectSearcher("SELECT Name, AdapterRAM, DriverVersion, DriverDate, VideoProcessor, CurrentHorizontalResolution, CurrentVerticalResolution, CurrentRefreshRate FROM Win32_VideoController"))
                {
                    foreach (ManagementObject mo in s.Get())
                    {
                        string name = Clean(mo["Name"]);
                        ulong vramBytes = LowLevelHardware.ToULong(mo["AdapterRAM"]);
                        ulong trueBytes;
                        if (regVram.TryGetValue(name, out trueBytes) && trueBytes > vramBytes)
                            vramBytes = trueBytes;

                        string drvVer = Clean(mo["DriverVersion"]);
                        string drvDate = "—";
                        string dd = Convert.ToString(mo["DriverDate"] ?? "");
                        if (dd.Length >= 8) drvDate = dd.Substring(6, 2) + "/" + dd.Substring(4, 2) + "/" + dd.Substring(0, 4);

                        string un = name.ToUpperInvariant();
                        bool isDiscrete = (un.Contains("NVIDIA") || un.Contains("GEFORCE") || un.Contains("RTX") || un.Contains("GTX") ||
                                           un.Contains("QUADRO") || un.Contains("RADEON RX") || un.Contains("ARC A"));

                        double vramGb = Math.Round(vramBytes / 1073741824.0, 1);
                        list.Add(new Dictionary<string, object>
                        {
                            { "name", name },
                            { "isDiscrete", isDiscrete },
                            { "vramGb", vramGb },
                            { "vramText", isDiscrete && vramGb > 0 ? (vramGb + " GB Dedicated") : (vramGb > 0 ? ("Dùng chung RAM (tối đa ~" + Math.Round(TotalRamGb / 2.0, 0) + " GB)") : "Dùng chung RAM hệ thống") },
                            { "driver", drvVer },
                            { "driverDate", drvDate },
                            { "processor", Clean(mo["VideoProcessor"]) },
                            { "output", mo["CurrentHorizontalResolution"] != null ? (mo["CurrentHorizontalResolution"] + "×" + mo["CurrentVerticalResolution"] + " @ " + mo["CurrentRefreshRate"] + " Hz") : "Chế độ chờ / Optimus" }
                        });
                    }
                }
            }
            catch { }

            // Enrich NVIDIA GPUs with exact Max TGP (Watts) via nvidia-smi if present
            bool hasNvidia = list.Any(g => Convert.ToString(g["name"] ?? "").IndexOf("NVIDIA", StringComparison.OrdinalIgnoreCase) >= 0);
            var tgpMap = hasNvidia ? ReadNvidiaGpuTgpMap() : new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            foreach (var g in list)
            {
                int tgpW = 0;
                string gName = Convert.ToString(g["name"] ?? "");
                if (tgpMap.Count > 0)
                {
                    foreach (var kv in tgpMap)
                    {
                        if (gName.IndexOf(kv.Key, StringComparison.OrdinalIgnoreCase) >= 0 || kv.Key.IndexOf(gName, StringComparison.OrdinalIgnoreCase) >= 0)
                        {
                            tgpW = kv.Value;
                            break;
                        }
                    }
                    if (tgpW == 0 && Convert.ToBoolean(g["isDiscrete"]) && gName.IndexOf("NVIDIA", StringComparison.OrdinalIgnoreCase) >= 0)
                        tgpW = tgpMap.Values.FirstOrDefault();
                }
                g["tgpW"] = tgpW;
            }

            // Put discrete GPU first
            list.Sort((a, b) => Convert.ToBoolean(b["isDiscrete"]).CompareTo(Convert.ToBoolean(a["isDiscrete"])));
            return list;
        }

        private static Dictionary<string, int> ReadNvidiaGpuTgpMap()
        {
            var map = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            try
            {
                string smi = "nvidia-smi";
                string sysSmi = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "nvidia-smi.exe");
                if (File.Exists(sysSmi)) smi = sysSmi;
                else
                {
                    string nvSmi = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), @"NVIDIA Corporation\NVSMI\nvidia-smi.exe");
                    if (File.Exists(nvSmi)) smi = nvSmi;
                }
                var psi = new ProcessStartInfo(smi, "--query-gpu=name,power.max_limit,power.default_limit --format=csv,noheader,nounits")
                {
                    UseShellExecute = false,
                    RedirectStandardOutput = true,
                    CreateNoWindow = true
                };
                using (var p = Process.Start(psi))
                {
                    if (p != null)
                    {
                        string outTxt = p.StandardOutput.ReadToEnd();
                        p.WaitForExit(1200);
                        if (!string.IsNullOrWhiteSpace(outTxt))
                        {
                            foreach (var rawLine in outTxt.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries))
                            {
                                var parts = rawLine.Split(',');
                                if (parts.Length >= 2)
                                {
                                    string n = parts[0].Trim();
                                    double wMax = 0, wDef = 0;
                                    double.TryParse(parts[1].Trim(), NumberStyles.Any, CultureInfo.InvariantCulture, out wMax);
                                    if (parts.Length >= 3)
                                        double.TryParse(parts[2].Trim(), NumberStyles.Any, CultureInfo.InvariantCulture, out wDef);
                                    int w = (int)Math.Round(wMax > 0 ? wMax : wDef);
                                    if (!string.IsNullOrEmpty(n) && w > 0) map[n] = w;
                                }
                            }
                        }
                    }
                }
            }
            catch { }
            return map;
        }

        public static List<Dictionary<string, object>> ReadSavedWifiProfiles()
        {
            var items = new List<Dictionary<string, object>>();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            // 1. Primary: Read Windows WLAN XML profile files (fast, Unicode-safe, includes LastWriteTime!)
            try
            {
                string profRoot = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), @"Microsoft\Wlansvc\Profiles\Interfaces");
                if (Directory.Exists(profRoot))
                {
                    var xmlFiles = new List<FileInfo>();
                    foreach (var dir in Directory.GetDirectories(profRoot))
                    {
                        try
                        {
                            foreach (var f in Directory.GetFiles(dir, "*.xml"))
                                xmlFiles.Add(new FileInfo(f));
                        }
                        catch { }
                    }
                    xmlFiles.Sort((a, b) => b.LastWriteTime.CompareTo(a.LastWriteTime));
                    foreach (var fi in xmlFiles)
                    {
                        try
                        {
                            string xml = File.ReadAllText(fi.FullName, Encoding.UTF8);
                            int i1 = xml.IndexOf("<name>", StringComparison.OrdinalIgnoreCase);
                            int i2 = i1 >= 0 ? xml.IndexOf("</name>", i1 + 6, StringComparison.OrdinalIgnoreCase) : -1;
                            if (i1 >= 0 && i2 > i1 + 6)
                            {
                                string ssid = System.Net.WebUtility.HtmlDecode(xml.Substring(i1 + 6, i2 - (i1 + 6)).Trim());
                                if (!string.IsNullOrEmpty(ssid) && seen.Add(ssid))
                                {
                                    items.Add(new Dictionary<string, object>
                                    {
                                        { "ssid", ssid },
                                        { "date", fi.LastWriteTime.ToString("dd/MM/yyyy HH:mm") }
                                    });
                                }
                            }
                        }
                        catch { }
                    }
                }
            }
            catch { }

            // 2. Fallback: netsh wlan show profiles (works even without Admin / when XML folder is restricted)
            if (items.Count == 0)
            {
                try
                {
                    var psi = new ProcessStartInfo("netsh", "wlan show profiles")
                    {
                        UseShellExecute = false,
                        RedirectStandardOutput = true,
                        StandardOutputEncoding = Encoding.UTF8,
                        CreateNoWindow = true
                    };
                    using (var p = Process.Start(psi))
                    {
                        if (p != null)
                        {
                            string txt = p.StandardOutput.ReadToEnd();
                            p.WaitForExit(1800);
                            foreach (var line in txt.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries))
                            {
                                int colon = line.IndexOf(':');
                                if (colon > 0 && (line.IndexOf("Profile", StringComparison.OrdinalIgnoreCase) >= 0 || line.IndexOf("Hồ sơ", StringComparison.OrdinalIgnoreCase) >= 0))
                                {
                                    string ssid = line.Substring(colon + 1).Trim();
                                    if (!string.IsNullOrEmpty(ssid) && seen.Add(ssid))
                                    {
                                        items.Add(new Dictionary<string, object>
                                        {
                                            { "ssid", ssid },
                                            { "date", "" }
                                        });
                                    }
                                }
                            }
                        }
                    }
                }
                catch { }
            }

            return items;
        }

        private List<Dictionary<string, object>> ReadStorageSpecs(bool reload)
        {
            var result = new List<Dictionary<string, object>>();
            try
            {
                if (reload) StorageManager.ReloadStorages();
                var storages = StorageManager.Storages;
                if (storages != null && storages.Count > 0)
                {
                    _diskTemps.Clear();
                    int idx = 0;
                    foreach (var st in storages)
                    {
                        try { st.Update(); } catch { }
                        string model = !string.IsNullOrWhiteSpace(st.Model) ? st.Model.Trim('\0', ' ') : ("PhysicalDrive" + st.DriveNumber);
                        bool isNvme = st.IsNVMe;
                        bool isSsd = st.IsSSD || isNvme;

                        // Deep low-level inspection: PCIe Gen/Lanes, 4K Alignment, Write Cache, OS TRIM, RPM, ATA Thresholds
                        var deep = StorageDeepInspector.InspectPhysicalDrive(st.DriveNumber, st.DeviceID, model, isNvme, isSsd);

                        string kind = isNvme
                            ? (deep.Pcie.Found ? ("NVMe SSD · " + deep.Pcie.FormattedCurrent) : "NVMe SSD")
                            : (isSsd ? "SATA SSD" : (deep.RotationRpm > 0 ? ("HDD " + deep.RotationRpm + " RPM") : "HDD cơ học"));

                        double totalGb = Math.Round(st.TotalSize / 1073741824.0, 1);
                        double freeGb = st.TotalFreeSize.HasValue ? Math.Round(st.TotalFreeSize.Value / 1073741824.0, 1) : 0;
                        double freePct = totalGb > 0 && freeGb > 0 ? Math.Round(freeGb * 100.0 / totalGb, 1) : 50.0;
                        string capStr = totalGb >= 950
                            ? (Math.Round(totalGb / 1024.0, 2) + " TB (" + totalGb.ToString("0.0", CultureInfo.InvariantCulture) + " GB)")
                            : (totalGb.ToString("0.0", CultureInfo.InvariantCulture) + " GB");

                        var sm = st.Smart;
                        ulong hours = (sm != null && sm.MeasuredPowerOnHours > 0) ? sm.MeasuredPowerOnHours : (sm != null ? sm.DetectedPowerOnHours : 0);
                        ulong cycles = sm != null ? sm.PowerOnCount : 0;
                        double writtenTb = (sm != null && sm.HostWrites.HasValue && sm.HostWrites.Value > 0) ? Math.Round(sm.HostWrites.Value / 1024.0, 2) : 0;
                        double readTb = (sm != null && sm.HostReads.HasValue && sm.HostReads.Value > 0) ? Math.Round(sm.HostReads.Value / 1024.0, 2) : 0;
                        int temp = (sm != null && sm.Temperature.HasValue) ? sm.Temperature.Value : 0;
                        int warnTemp = (sm != null && sm.TemperatureWarning.HasValue && sm.TemperatureWarning.Value > 0) ? sm.TemperatureWarning.Value : (isNvme ? 82 : (isSsd ? 70 : 55));
                        int critTemp = (sm != null && sm.TemperatureCritical.HasValue && sm.TemperatureCritical.Value > 0) ? sm.TemperatureCritical.Value : (isNvme ? 85 : (isSsd ? 78 : 60));

                        // Extract SMART table and telemetry counters
                        int healthPct = (sm != null && sm.Life.HasValue && sm.Life.Value >= 0) ? (int)sm.Life.Value : 100;
                        var smartRows = new List<object[]>();

                        ulong realloc = 0, pending = 0, uncorr = 0, reallocEv = 0, crcErr = 0, cmdTimeout = 0, mediaErr = 0;
                        ulong nvmeWarnTempMin = 0, nvmeThrottleCount = 0, nvmeThrottleSec = 0, nvmeSpare = 100, nvmeSpareThr = 10;
                        var ataAttrs = new Dictionary<byte, Tuple<byte, ulong, string>>();

                        int nvmeIdx = 1;
                        if (sm != null && sm.SmartAttributes != null)
                        {
                            foreach (var sa in sm.SmartAttributes)
                            {
                                byte id = sa.Attribute.ID;
                                string rawOrigName = sa.Info != null ? (sa.Info.Name ?? "") : "";
                                ulong rawVal = sa.Attribute.RawValueULong;

                                // On NVMe, skip unpopulated secondary Temperature Sensors 1..8 when Kelvin == 0
                                if (isNvme && rawVal == 0 && rawOrigName.StartsWith("Temperature Sensor", StringComparison.OrdinalIgnoreCase))
                                    continue;

                                string hexId = isNvme ? nvmeIdx.ToString("X2") : id.ToString("X2");
                                nvmeIdx++;

                                string attrName = TranslateSmartName(id, rawOrigName, isNvme);
                                byte curVal = sa.Attribute.CurrentValue;
                                byte worstVal = sa.Attribute.WorstValue;
                                byte thresh = sa.Attribute.Threshold;
                                byte ioctlThr;
                                if (!isNvme && thresh == 0 && deep.AtaThresholds.TryGetValue(id, out ioctlThr))
                                    thresh = ioctlThr;

                                string status = "good";
                                string rawDisp = FormatSmartRaw(id, rawVal, isNvme, isSsd, rawOrigName);

                                if (isNvme)
                                {
                                    string u = rawOrigName.ToUpperInvariant();
                                    if (u.Contains("CRITICAL WARNING") && rawVal > 0) status = "bad";
                                    else if (u.Contains("MEDIA") && rawVal > 0) { mediaErr = rawVal; status = "bad"; }
                                    else if (u == "AVAILABLE SPARE") { nvmeSpare = rawVal; }
                                    else if (u.Contains("AVAILABLE SPARE THRESHOLD")) { nvmeSpareThr = rawVal; }
                                    else if (u.Contains("PERCENTAGE USED") && rawVal >= 80) status = rawVal >= 95 ? "bad" : "warn";
                                    else if (u.Contains("WARNING COMPOSITE TEMPERATURE TIME")) { nvmeWarnTempMin = rawVal; if (rawVal > 0) status = "warn"; }
                                    else if (u.Contains("CRITICAL COMPOSITE TEMPERATURE TIME") && rawVal > 0) status = "bad";
                                    else if (u.Contains("TRANSITION COUNT")) { nvmeThrottleCount += rawVal; if (rawVal > 20) status = "warn"; }
                                    else if (u.Contains("TOTAL TIME FOR THERMAL MANAGEMENT")) { nvmeThrottleSec += rawVal; }

                                    string nvmeGuide = ExplainNvmeSmartSpec(rawOrigName, warnTemp, critTemp, nvmeSpareThr);
                                    // 5-element structure for NVMe: [HexID, Vietnamese+English Name, Decoded Value, Technical Meaning/Threshold, Status]
                                    smartRows.Add(new object[]
                                    {
                                        hexId,
                                        attrName,
                                        rawDisp,
                                        nvmeGuide,
                                        status
                                    });
                                }
                                else
                                {
                                    ataAttrs[id] = Tuple.Create(curVal, rawVal, rawOrigName);
                                    if (id == 0x05) { realloc = rawVal & 0xFFFFFFFFUL; if (realloc > 0) status = realloc > 50 ? "bad" : "warn"; }
                                    else if (id == 0xC4) { reallocEv = rawVal & 0xFFFFFFFFUL; if (reallocEv > 0) status = "warn"; }
                                    else if (id == 0xC5) { pending = rawVal & 0xFFFFFFFFUL; if (pending > 0) status = pending > 10 ? "bad" : "warn"; }
                                    else if (id == 0xC6) { uncorr = rawVal & 0xFFFFFFFFUL; if (uncorr > 0) status = "bad"; }
                                    else if (id == 0xC7) { crcErr = rawVal & 0xFFFFFFFFUL; if (crcErr >= 15) status = "warn"; }
                                    else if (id == 0xBC) { cmdTimeout = rawVal & 0xFFFFUL; if (cmdTimeout > 20) status = "warn"; }
                                    else if (thresh > 0 && curVal > 0 && curVal <= thresh) status = "bad";

                                    if (id == 0x09 && hours == 0) hours = rawVal & 0xFFFFFFUL;
                                    if (id == 0x0C && cycles == 0) cycles = rawVal & 0xFFFFFFFFUL;
                                    if ((id == 0xC2 || id == 0xBE) && temp == 0) temp = (int)(rawVal & 0xFF);
                                    if (id == 0xF1 && writtenTb <= 0 && rawVal > 100000)
                                        writtenTb = Math.Round((rawVal * 512.0) / 1099511627776.0, 2);
                                    if (id == 0xF2 && readTb <= 0 && rawVal > 100000)
                                        readTb = Math.Round((rawVal * 512.0) / 1099511627776.0, 2);

                                    // 7-element structure for SATA/ATA: [HexID, Name, Current, Worst, Threshold, Decoded Raw, Status]
                                    smartRows.Add(new object[]
                                    {
                                        hexId,
                                        attrName,
                                        curVal.ToString(),
                                        worstVal.ToString(),
                                        thresh.ToString(),
                                        rawDisp,
                                        status
                                    });
                                }
                            }
                        }

                        _diskTemps.Add(temp);

                        // ===================== HEALTH % ENGINE (HDSentinel + SATA/M.2 SATA + NVMe Wear Calibrated) =====================
                        int? ataSsdHealth = (!isNvme && isSsd) ? ComputeAtaSsdWearHealth(ataAttrs, model) : null;
                        if (ataSsdHealth.HasValue)
                        {
                            if (sm == null || !sm.Life.HasValue || sm.Life.Value < 0 || sm.Life.Value == 100)
                                healthPct = ataSsdHealth.Value;
                            else
                                healthPct = Math.Min(healthPct, ataSsdHealth.Value);
                        }

                        if ((sm == null || !sm.Life.HasValue) && !ataSsdHealth.HasValue || !isSsd)
                        {
                            double h = 100.0;
                            if (realloc > 0) h -= Math.Min(45, 8 + Math.Log(realloc + 1, 2) * 6);
                            if (pending > 0) h -= Math.Min(50, 14 + Math.Log(pending + 1, 2) * 8);
                            if (uncorr > 0) h -= Math.Min(55, 18 + Math.Log(uncorr + 1, 2) * 8);
                            if (reallocEv > 0 && realloc == 0) h -= Math.Min(15, reallocEv * 2);
                            if (h >= 99 && !isSsd && hours > 40000) h = 95;
                            healthPct = Math.Max(1, Math.Min(100, (int)Math.Round(h)));
                        }
                        else
                        {
                            if (mediaErr > 0 || realloc > 0 || pending > 0)
                                healthPct = Math.Max(1, healthPct - (int)Math.Min(45, (mediaErr + realloc + pending) * 6));
                            if (isNvme && nvmeSpare < nvmeSpareThr)
                                healthPct = Math.Min(healthPct, 25);
                        }

                        // ===================== 6-PILLAR TRANSPARENT PERFORMANCE % ENGINE =====================
                        double perfScore = 100.0;
                        var perfReasons = new List<string>();

                        // Pillar 1: Bus Interface Negotiation (PCIe Gen/Lanes or SATA Generation)
                        string ifaceStr;
                        if (isNvme && deep.Pcie.Found)
                        {
                            ifaceStr = deep.Pcie.FormattedCurrent + " | Tối đa " + deep.Pcie.FormattedMax + " (" + deep.Pcie.TheoreticalMaxGBs.ToString("0.00", CultureInfo.InvariantCulture) + " GB/s)";
                            if (deep.Pcie.CurWidth < deep.Pcie.MaxWidth)
                            {
                                perfScore -= 18;
                                perfReasons.Add("⚠ Nghẽn số làn PCIe: Đang chạy x" + deep.Pcie.CurWidth + " thay vì tối đa x" + deep.Pcie.MaxWidth + " (-18%)");
                            }
                            else if (deep.Pcie.CurGen < deep.Pcie.MaxGen)
                            {
                                perfScore -= 12;
                                perfReasons.Add("⚠ Giới hạn khe M.2: Ổ hỗ trợ PCIe " + deep.Pcie.MaxGen + ".0 nhưng khe đang chạy PCIe " + deep.Pcie.CurGen + ".0 (-12%)");
                            }
                            else
                            {
                                perfReasons.Add("✔ Băng thông Bus tối đa: " + deep.Pcie.FormattedCurrent + " (" + deep.Pcie.TheoreticalMaxGBs.ToString("0.00", CultureInfo.InvariantCulture) + " GB/s)");
                            }
                        }
                        else
                        {
                            string rawMode = st.ATAInfo != null ? st.ATAInfo.TransferMode.ToString() : "";
                            ifaceStr = FormatBusAndMode(st.BusType.ToString(), rawMode);
                            if (isSsd && rawMode.IndexOf("Sata300", StringComparison.OrdinalIgnoreCase) >= 0)
                            {
                                perfScore -= 20;
                                perfReasons.Add("⚠ Nghẽn cổng SATA II (3.0 Gb/s): SSD bị giới hạn ~270 MB/s thay vì 550 MB/s của SATA III (-20%)");
                            }
                            else
                            {
                                perfReasons.Add("✔ Giao tiếp chuẩn tối đa: " + ifaceStr);
                            }
                        }

                        // Pillar 2: Signal Integrity & CRC / Command Timeout Errors
                        if (crcErr > 0)
                        {
                            int pen = crcErr < 15 ? 2 : Math.Min(12, 3 + (int)Math.Round(Math.Log(crcErr, 2)));
                            perfScore -= pen;
                            perfReasons.Add("⚠ Lịch sử " + crcErr.ToString("N0", CultureInfo.GetCultureInfo("vi-VN")) + " lỗi tín hiệu cáp SATA (UDMA CRC 0xC7) (-" + pen + "%)");
                        }
                        if (cmdTimeout > 20)
                        {
                            perfScore -= 5;
                            perfReasons.Add("⚠ Ghi nhận " + cmdTimeout + " lần trễ lệnh giao tiếp (Command Timeout 0xBC) (-5%)");
                        }

                        // Pillar 3: 4K Physical Sector Alignment
                        if (!deep.Is4KAligned)
                        {
                            perfScore -= 15;
                            perfReasons.Add("✖ Phân vùng lệch chuẩn 4K Sector (gây ghi đúp Read-Modify-Write) (-15%)");
                        }
                        else
                        {
                            perfReasons.Add("✔ Phân vùng căn chỉnh chuẩn 4K Aligned (Offset " + (deep.FirstPartitionOffsetBytes / 1024) + " KB · " + deep.PartitionStyle + ")");
                        }

                        // Pillar 4: Write-Back Cache & OS TRIM
                        bool vwc = st.IsVolatileWriteCachePresent || deep.WriteCacheEnabled;
                        if (!vwc)
                        {
                            perfScore -= 12;
                            perfReasons.Add("✖ Bộ đệm ghi (Write-Back Cache) đang tắt, giảm tốc độ ghi ngẫu nhiên 4K (-12%)");
                        }
                        if (isSsd)
                        {
                            if (!st.IsTrimSupported || !deep.OsTrimEnabled)
                            {
                                perfScore -= 7;
                                perfReasons.Add("⚠ Lệnh TRIM dọn rác NAND chưa kích hoạt đầy đủ (-7%)");
                            }
                            else
                            {
                                perfReasons.Add("✔ Lệnh TRIM & Bộ đệm ghi tốc độ cao (Volatile Write Cache) đều đang Bật");
                            }
                        }

                        // Pillar 5: Dynamic SLC Cache Free-Space Headroom on SSDs
                        if (isSsd && totalGb > 0 && freeGb > 0)
                        {
                            if (freePct < 4.0)
                            {
                                perfScore -= 18;
                                perfReasons.Add("✖ Ổ SSD quá đầy (chỉ còn trống " + freePct.ToString("0.0") + "%) — Cạn vùng đệm SLC Cache, tốc độ ghi giảm mạnh (-18%)");
                            }
                            else if (freePct < 10.0)
                            {
                                perfScore -= 9;
                                perfReasons.Add("⚠ Dung lượng trống thấp (" + freePct.ToString("0.0") + "%) — Bộ đệm SLC Cache bị thu hẹp khi chép file lớn (-9%)");
                            }
                            else if (freePct < 15.0)
                            {
                                perfScore -= 4;
                                perfReasons.Add("⚠ Dung lượng trống dưới 15% (" + freePct.ToString("0.0") + "%) — Nên giữ trống >=15% để tối ưu SLC Cache (-4%)");
                            }
                            else
                            {
                                perfReasons.Add("✔ Vùng trống dồi dào (" + freePct.ToString("0.0") + "% trống) — Bộ đệm Dynamic SLC Cache đạt tốc độ tối đa");
                            }
                        }

                        // Pillar 6: Live Thermal State & Historical Thermal Throttling
                        if (temp >= warnTemp)
                        {
                            perfScore -= 15;
                            perfReasons.Add("✖ Nhiệt độ hiện tại quá cao (" + temp + "°C >= " + warnTemp + "°C) — Controller đang giảm xung bảo vệ! (-15%)");
                        }
                        else if ((isSsd && temp >= 66) || (!isSsd && temp >= 52))
                        {
                            perfScore -= 6;
                            perfReasons.Add("⚠ Nhiệt độ vận hành khá nóng (" + temp + "°C) (-6%)");
                        }
                        if (isNvme && (nvmeWarnTempMin > 0 || nvmeThrottleSec > 30))
                        {
                            int tPen = nvmeWarnTempMin > 10 ? 6 : 3;
                            perfScore -= tPen;
                            perfReasons.Add("⚠ Từng bị bóp băng thông do nóng trong quá khứ (" + nvmeThrottleCount + " lần · " + nvmeThrottleSec + "s) (-" + tPen + "%)");
                        }

                        int perfPct = Math.Max(35, Math.Min(100, (int)Math.Round(perfScore)));

                        // Partitions letters
                        var letters = new List<string>();
                        if (st.Partitions != null)
                        {
                            foreach (var pt in st.Partitions)
                            {
                                try
                                {
                                    var prop = pt.GetType().GetProperty("DriveLetter");
                                    if (prop != null)
                                    {
                                        object dl = prop.GetValue(pt, null);
                                        if (dl != null)
                                        {
                                            string dls = dl.ToString().Trim('\0', ' ');
                                            if (!string.IsNullOrEmpty(dls) && char.IsLetter(dls[0]))
                                                letters.Add(char.ToUpperInvariant(dls[0]) + ":");
                                        }
                                    }
                                }
                                catch { }
                            }
                        }

                        // Usage rate & remaining life projection
                        double daysUsed = Math.Round(hours / 24.0, 1);
                        double dailyWriteGb = (writtenTb > 0 && daysUsed >= 0.5) ? Math.Round((writtenTb * 1024.0) / Math.Max(1.0, daysUsed), 1) : 0;
                        string lifeEstText = "Ổn định lâu dài";
                        int wearUsed = Math.Max(0, 100 - healthPct);
                        if (isSsd && daysUsed >= 5)
                        {
                            if (wearUsed == 0)
                                lifeEstText = "> 8 năm (Chưa hao mòn % nào)";
                            else
                            {
                                double daysPerPct = daysUsed / wearUsed;
                                double remYears = (healthPct * daysPerPct) / 365.0;
                                lifeEstText = remYears >= 8.0 ? "> 8 năm (Theo mức ghi hiện tại)"
                                            : remYears >= 1.0 ? ("≈ " + remYears.ToString("F1", CultureInfo.InvariantCulture) + " năm (Theo tốc độ ghi " + dailyWriteGb.ToString("F1", CultureInfo.InvariantCulture) + " GB/ngày)")
                                            : ("≈ " + Math.Max(1, (int)Math.Round(remYears * 12)) + " tháng (Nên lên kế hoạch sao lưu)");
                            }
                        }

                        string sectorFormat = deep.LogicalSectorBytes == 512 && deep.PhysicalSectorBytes == 4096
                            ? "512B logic / 4096B vật lý (512e)"
                            : (deep.LogicalSectorBytes == 4096 ? "4096B Native (4Kn)" : (deep.LogicalSectorBytes + "B Native (512n)"));

                        string trimText = isSsd
                            ? (st.IsTrimSupported ? (deep.OsTrimEnabled ? "Hỗ trợ · Windows đang Bật TRIM" : "Ổ hỗ trợ · Windows đang Tắt TRIM!") : "Không báo cáo")
                            : "Không áp dụng (HDD cơ)";

                        result.Add(new Dictionary<string, object>
                        {
                            { "idx", idx },
                            { "driveNum", st.DriveNumber },
                            { "name", model },
                            { "kind", kind },
                            { "isNvme", isNvme },
                            { "isSsd", isSsd },
                            { "health", healthPct },
                            { "perf", perfPct },
                            { "perfReasons", perfReasons },
                            { "temp", temp },
                            { "tempLimits", "Cảnh báo " + warnTemp + "°C · Tới hạn " + critTemp + "°C" },
                            { "hours", hours },
                            { "days", daysUsed },
                            { "cycles", cycles },
                            { "writtenTb", writtenTb },
                            { "readTb", readTb },
                            { "dailyWriteGb", dailyWriteGb },
                            { "lifeEst", lifeEstText },
                            { "iface", ifaceStr },
                            { "cap", capStr },
                            { "totalGb", totalGb },
                            { "freeGb", freeGb },
                            { "freePct", freePct },
                            { "sectorInfo", sectorFormat },
                            { "alignInfo", deep.Is4KAligned ? ("Chuẩn 4K (" + (deep.FirstPartitionOffsetBytes / 1024) + " KB · " + deep.PartitionStyle + ")") : ("Lệch 4K! (" + deep.PartitionStyle + ")") },
                            { "cacheInfo", vwc ? "Đã bật (Write-Back Cache)" : "Đang tắt" },
                            { "rpmInfo", isSsd ? "NAND Flash (Không cơ học)" : (deep.RotationRpm > 0 ? (deep.RotationRpm + " vòng/phút (RPM)") : "HDD Từ tính") },
                            { "trim", trimText },
                            { "fw", string.IsNullOrWhiteSpace(st.Firmware) ? "—" : st.Firmware.Trim('\0', ' ') },
                            { "serial", string.IsNullOrWhiteSpace(st.SerialNumber) ? "—" : st.SerialNumber.Trim('\0', ' ') },
                            { "letters", letters.Count > 0 ? string.Join(", ", letters) : ("Disk " + st.DriveNumber) },
                            { "benchLetter", letters.Count > 0 ? letters[0] : "" },
                            { "realloc", realloc + pending + uncorr + mediaErr },
                            { "smart", smartRows }
                        });
                        idx++;
                    }
                    return result;
                }
            }
            catch { }

            // Fallback via WMI Win32_DiskDrive if non-admin restricted DiskInfoToolkit
            try
            {
                using (var s = new ManagementObjectSearcher("SELECT Index, Model, InterfaceType, MediaType, Size, SerialNumber, FirmwareRevision, Status FROM Win32_DiskDrive"))
                {
                    int idx = 0;
                    foreach (ManagementObject mo in s.Get())
                    {
                        double gb = Math.Round(LowLevelHardware.ToULong(mo["Size"]) / 1073741824.0, 1);
                        result.Add(new Dictionary<string, object>
                        {
                            { "idx", idx++ },
                            { "driveNum", LowLevelHardware.ToULong(mo["Index"]) },
                            { "name", Clean(mo["Model"]) },
                            { "kind", Clean(mo["MediaType"]) },
                            { "health", Clean(mo["Status"]) == "OK" ? 95 : 65 },
                            { "perf", 95 },
                            { "temp", 38 },
                            { "hours", 0 },
                            { "days", 0 },
                            { "cycles", 0 },
                            { "writtenTb", 0 },
                            { "readTb", 0 },
                            { "iface", Clean(mo["InterfaceType"]) },
                            { "cap", gb + " GB" },
                            { "trim", "Cần quyền Admin để đọc SMART chi tiết" },
                            { "fw", Clean(mo["FirmwareRevision"]) },
                            { "serial", Clean(mo["SerialNumber"]) },
                            { "letters", "" },
                            { "realloc", 0 },
                            { "smart", new List<object[]>() }
                        });
                    }
                }
            }
            catch { }

            return result;
        }

        private static int? ComputeAtaSsdWearHealth(Dictionary<byte, Tuple<byte, ulong, string>> attrs, string model)
        {
            if (attrs == null || attrs.Count == 0) return null;
            string mUp = (model ?? "").ToUpperInvariant();
            bool isWdSanDisk = mUp.Contains("WD") || mUp.Contains("WDC") || mUp.Contains("SANDISK");
            var candidates = new List<int>();
            Tuple<byte, ulong, string> t;

            // 0xCA (202): Crucial / Micron Percent Lifetime Used / Remaining
            if (attrs.TryGetValue(0xCA, out t))
            {
                int cur = t.Item1;
                ulong raw = t.Item2 & 0xFFFFUL;
                if (cur >= 1 && cur <= 100 && !(cur == 100 && raw > 0 && raw <= 100))
                    candidates.Add(cur);
                else if (raw <= 100)
                    candidates.Add(Math.Max(1, 100 - (int)raw));
            }

            // 0xE7 (231): SSD Life Left (Kingston / Phison / Intel / Transcend / ADATA)
            if (attrs.TryGetValue(0xE7, out t))
            {
                string nm = (t.Item3 ?? "").ToUpperInvariant();
                if (!nm.Contains("TEMP"))
                {
                    int cur = t.Item1;
                    if (cur >= 1 && cur <= 100) candidates.Add(cur);
                }
            }

            // 0xE9 (233): Media Wearout Indicator (Intel / Micron / SK Hynix / LiteOn / WD)
            if (attrs.TryGetValue(0xE9, out t))
            {
                string nm = (t.Item3 ?? "").ToUpperInvariant();
                int cur = t.Item1;
                if (cur >= 1 && cur <= 100 && (!nm.Contains("NAND WRITE") || cur < 100))
                    candidates.Add(cur);
            }

            // 0xA9 (169): Remaining Life Percentage (Kingston A400/UV500 / Phison / Realtek / SMI / Maxio)
            if (attrs.TryGetValue(0xA9, out t))
            {
                int cur = t.Item1;
                ulong raw = t.Item2 & 0xFFFFUL;
                if (cur >= 1 && cur < 100) candidates.Add(cur);
                else if (raw >= 1 && raw <= 100) candidates.Add((int)raw);
                else if (cur == 100) candidates.Add(100);
            }

            // 0xB1 (177): Wear Leveling Count (Samsung 850/860/870 EVO / PM871 / SK Hynix)
            if (attrs.TryGetValue(0xB1, out t))
            {
                int cur = t.Item1;
                if (cur >= 1 && cur <= 100) candidates.Add(cur);
            }

            // 0xE6 (230): WD Blue/Green & SanDisk M.2 SATA Media Wearout Indicator
            if (attrs.TryGetValue(0xE6, out t))
            {
                string nm = (t.Item3 ?? "").ToUpperInvariant();
                int cur = t.Item1;
                ulong raw16 = t.Item2 & 0xFFFFUL;
                if (isWdSanDisk || nm.Contains("WEAR") || nm.Contains("LIFE"))
                {
                    if (cur >= 1 && cur < 100) candidates.Add(cur);
                    else if (raw16 >= 100 && raw16 <= 10000)
                        candidates.Add(Math.Max(1, Math.Min(100, 100 - (int)Math.Round(raw16 / 100.0))));
                    else if (raw16 >= 1 && raw16 < 100)
                        candidates.Add(Math.Max(1, 100 - (int)raw16));
                }
            }

            // 0xAD (173): Average Erase / Wear Leveling Count (only trust when < 100)
            if (attrs.TryGetValue(0xAD, out t) && t.Item1 >= 1 && t.Item1 < 100)
                candidates.Add(t.Item1);

            // 0xF5 (245): Remaining Drive Life (only trust when < 100)
            if (attrs.TryGetValue(0xF5, out t) && t.Item1 >= 1 && t.Item1 < 100)
                candidates.Add(t.Item1);

            // 0xE8 (232): Available Reserved Space / Endurance Remaining (fallback when < 100)
            if (candidates.Count == 0 && attrs.TryGetValue(0xE8, out t) && t.Item1 >= 1 && t.Item1 < 100)
                candidates.Add(t.Item1);

            if (candidates.Count == 0) return null;
            return Math.Max(1, Math.Min(100, candidates.Min()));
        }

        private static string TranslateSmartName(byte id, string origName, bool isNvme)
        {
            if (isNvme)
            {
                string u = (origName ?? "").Trim();
                switch (u)
                {
                    case "Critical Warning": return "Critical Warning (Cảnh báo lỗi nghiêm trọng)";
                    case "Composite Temperature": return "Composite Temperature (Nhiệt độ tổng hợp SSD)";
                    case "Available Spare": return "Available Spare (Khối chip nhớ dự phòng còn lại)";
                    case "Available Spare Threshold": return "Available Spare Threshold (Ngưỡng dự phòng tối thiểu)";
                    case "Percentage Used": return "Percentage Used (Mức hao mòn tuổi thọ NAND)";
                    case "Data Units Read": return "Data Units Read (Tổng lượng dữ liệu đã đọc)";
                    case "Data Units Written": return "Data Units Written (Tổng lượng dữ liệu đã ghi TBW)";
                    case "Host Read Commands": return "Host Read Commands (Tổng số lệnh đọc từ máy chủ)";
                    case "Host Write Commands": return "Host Write Commands (Tổng số lệnh ghi từ máy chủ)";
                    case "Controller Busy Time": return "Controller Busy Time (Thời gian bận của Controller)";
                    case "Power Cycles": return "Power Cycles (Tổng số lần bật nguồn)";
                    case "Power On Hours": return "Power On Hours (Tổng thời gian hoạt động)";
                    case "Unsafe Shutdowns": return "Unsafe Shutdowns (Số lần mất điện / tắt đột ngột)";
                    case "Media and Data Integrity Errors": return "Media & Data Integrity Errors (Lỗi hỏng dữ liệu NAND)";
                    case "Number of Error Information Log Entries": return "Error Info Log Entries (Bản ghi nhật ký lỗi Controller)";
                    case "Warning Composite Temperature Time": return "Warning Temperature Time (Thời gian vượt ngưỡng nóng)";
                    case "Critical Composite Temperature Time": return "Critical Temperature Time (Thời gian quá nhiệt nguy hiểm)";
                    case "Thermal Management Temperature 1 Transition Count": return "Thermal Throttle T1 Count (Số lần giảm xung nhiệt mức 1)";
                    case "Thermal Management Temperature 2 Transition Count": return "Thermal Throttle T2 Count (Số lần giảm xung nhiệt mức 2)";
                    case "Total Time For Thermal Management Temperature 1": return "Thermal Throttle T1 Time (Tổng thời gian giảm xung mức 1)";
                    case "Total Time For Thermal Management Temperature 2": return "Thermal Throttle T2 Time (Tổng thời gian giảm xung mức 2)";
                }
                if (u.StartsWith("Temperature Sensor", StringComparison.OrdinalIgnoreCase))
                {
                    string num = u.Substring("Temperature Sensor".Length).Trim();
                    return "Temperature Sensor " + num + " (Cảm biến nhiệt độ phụ #" + num + ")";
                }
                return !string.IsNullOrEmpty(u) ? u : "Thuộc tính NVMe";
            }
            switch (id)
            {
                case 0x01: return "Raw Read Error Rate (Tỷ lệ lỗi đọc bề mặt)";
                case 0x02: return "Throughput Performance (Hiệu suất thông lượng)";
                case 0x03: return "Spin-Up Time (Thời gian khởi tốc mâm đĩa)";
                case 0x04: return "Start/Stop Count (Số chu kỳ quay/dừng trục)";
                case 0x05: return "Reallocated Sectors Count (Sector lỗi đã cấp phát lại)";
                case 0x07: return "Seek Error Rate (Tỷ lệ lỗi định vị đầu đọc)";
                case 0x08: return "Seek Time Performance (Hiệu năng định vị đầu từ)";
                case 0x09: return "Power-On Hours (Tổng thời gian hoạt động)";
                case 0x0A: return "Spin Retry Count (Số lần thử khởi động lại mâm)";
                case 0x0B: return "Recalibration Retries (Số lần hiệu chuẩn lại cơ học)";
                case 0x0C: return "Power Cycle Count (Số lần bật nguồn)";
                case 0xA9:
                case 0xAD:
                case 0xB1:
                case 0xCA:
                case 0xE7:
                case 0xE8: return (!string.IsNullOrWhiteSpace(origName) ? origName : "SSD Wear Leveling") + " (Độ đồng đều / Tuổi thọ NAND)";
                case 0xB3: return "Used Reserved Block Count (Khối dự phòng đã dùng)";
                case 0xB5: return "Program Fail Count (Số lỗi ghi trang NAND)";
                case 0xB6: return "Erase Fail Count (Số lỗi xóa khối NAND)";
                case 0xB7: return "Runtime Bad Block (Khối lỗi phát sinh khi chạy)";
                case 0xAF:
                case 0xAE:
                case 0xC0:
                case 0xEB: return "Unsafe Shutdown / POR Recovery (Tắt nguồn đột ngột)";
                case 0xBB: return "Reported Uncorrectable Errors (Lỗi ECC không thể sửa)";
                case 0xBC: return "Command Timeout (Quá hạn lệnh giao tiếp)";
                case 0xBE:
                case 0xC2: return "Temperature (Nhiệt độ ổ cứng)";
                case 0xBF: return "G-Sense Error Rate (Cảm biến chấn động / va đập)";
                case 0xC1: return "Load/Unload Cycle Count (Chu kỳ gác đầu từ)";
                case 0xC3: return "Hardware ECC Recovered ( Sửa lỗi ECC phần cứng)";
                case 0xC4: return "Reallocation Event Count (Sự kiện chuyển dời Sector lỗi)";
                case 0xC5: return "Current Pending Sector Count (Sector yếu chờ xử lý)";
                case 0xC6: return "Uncorrectable Sector Count (Sector hỏng không thể khôi phục)";
                case 0xC7: return "UltraDMA CRC Error Count (Lỗi nhiễu cáp / tín hiệu SATA)";
                case 0xF0: return "Head Flying Hours (Số giờ bay đầu từ)";
                case 0xF1: return "Total LBAs Written (Tổng dữ liệu đã ghi)";
                case 0xF2: return "Total LBAs Read (Tổng dữ liệu đã đọc)";
                default: return !string.IsNullOrWhiteSpace(origName) ? origName : ("Thuộc tính 0x" + id.ToString("X2"));
            }
        }

        private static string ExplainNvmeSmartSpec(string origName, int warnTemp, int critTemp, ulong spareThr)
        {
            switch ((origName ?? "").Trim())
            {
                case "Critical Warning": return "Chuẩn = 0 (Khác 0 là lỗi phần cứng/quá nhiệt/hết khối dự phòng)";
                case "Composite Temperature": return "Cảnh báo >= " + warnTemp + " °C · Tới hạn >= " + critTemp + " °C";
                case "Available Spare": return "Tối ưu 100% (Cảnh báo khi tụt xuống <= " + spareThr + "%)";
                case "Available Spare Threshold": return "Ngưỡng cảnh báo khối dự phòng do hãng đặt (" + spareThr + "%)";
                case "Percentage Used": return "0% = Mới tinh · 100% = Chạm mức TBW bảo hành thiết kế";
                case "Data Units Read": return "1 đơn vị = 512.000 byte dữ liệu đọc thực tế";
                case "Data Units Written": return "1 đơn vị = 512.000 byte dữ liệu ghi vào NAND";
                case "Host Read Commands": return "Số yêu cầu I/O đọc hệ điều hành gửi xuống ổ";
                case "Host Write Commands": return "Số yêu cầu I/O ghi hệ điều hành gửi xuống ổ";
                case "Controller Busy Time": return "Tổng số phút chip điều khiển xử lý lệnh I/O";
                case "Power Cycles": return "Tổng số chu kỳ cấp nguồn / khởi động máy";
                case "Power On Hours": return "Tổng số giờ ổ được cấp nguồn hoạt động";
                case "Unsafe Shutdowns": return "Mất nguồn trước khi nhận lệnh tắt sạch từ HĐH";
                case "Media and Data Integrity Errors": return "Chuẩn bắt buộc = 0 (Lớn hơn 0 là lỗi ô nhớ NAND/CRC!)";
                case "Number of Error Information Log Entries": return "Số bản ghi thông báo giao thức trong bộ nhớ NVMe";
                case "Warning Composite Temperature Time": return "Chuẩn = 0 phút (Thời gian chạy trên " + warnTemp + " °C)";
                case "Critical Composite Temperature Time": return "Chuẩn = 0 phút (Thời gian chạy trên " + critTemp + " °C)";
                case "Thermal Management Temperature 1 Transition Count": return "Số lần tự hạ xung nhẹ để giữ mát Controller";
                case "Thermal Management Temperature 2 Transition Count": return "Số lần hạ xung sâu để chống quá nhiệt";
                case "Total Time For Thermal Management Temperature 1": return "Tổng số giây chạy ở trạng thái giảm xung mức 1";
                case "Total Time For Thermal Management Temperature 2": return "Tổng số giây chạy ở trạng thái giảm xung mức 2";
                default: return "Cảm biến trên bo mạch NVMe (ASIC / NAND)";
            }
        }

        private static string FormatBusAndMode(string bus, string mode)
        {
            string b = (bus ?? "").Replace("BusType", "");
            if (b.Equals("Nvme", StringComparison.OrdinalIgnoreCase)) b = "NVMe PCIe";
            else if (b.Equals("Sata", StringComparison.OrdinalIgnoreCase)) b = "SATA";
            else if (b.Equals("Usb", StringComparison.OrdinalIgnoreCase)) b = "USB";

            string m = (mode ?? "").Replace("TransferMode", "");
            if (m.Equals("Sata600", StringComparison.OrdinalIgnoreCase)) m = "SATA III 6.0 Gb/s | Tối đa SATA III 6.0 Gb/s";
            else if (m.Equals("Sata300", StringComparison.OrdinalIgnoreCase)) m = "SATA II 3.0 Gb/s";
            else if (m.Equals("Unknown", StringComparison.OrdinalIgnoreCase)) m = "";

            if (!string.IsNullOrEmpty(m))
                return b == "SATA" ? m : (b + " (" + m + ")");
            return string.IsNullOrEmpty(b) ? "—" : b;
        }

        private static string FormatSmartRaw(byte id, ulong raw, bool isNvme, bool isSsd, string origName)
        {
            var vi = CultureInfo.GetCultureInfo("vi-VN");
            if (isNvme)
            {
                string u = (origName ?? "").Trim();
                if ((u == "Composite Temperature" || u.StartsWith("Temperature Sensor", StringComparison.OrdinalIgnoreCase)))
                {
                    if (raw >= 250 && raw <= 400) return (raw - 273) + " °C";
                    if (raw > 0 && raw < 130) return raw + " °C";
                    return "—";
                }
                if (u == "Available Spare" || u == "Available Spare Threshold" || u == "Percentage Used")
                    return raw + "%";
                if (u == "Data Units Read" || u == "Data Units Written")
                {
                    double tb = (raw * 512000.0) / 1099511627776.0;
                    double gb = (raw * 512000.0) / 1073741824.0;
                    string sz = tb >= 1.0 ? (tb.ToString("F2", vi) + " TB") : (gb.ToString("F1", vi) + " GB");
                    return raw.ToString("N0", vi) + " (" + sz + ")";
                }
                if (u == "Controller Busy Time" || u == "Warning Composite Temperature Time" || u == "Critical Composite Temperature Time")
                    return raw.ToString("N0", vi) + " phút";
                if (u.StartsWith("Total Time For Thermal Management", StringComparison.OrdinalIgnoreCase))
                    return raw.ToString("N0", vi) + " giây";
                if (u == "Power On Hours")
                    return raw.ToString("N0", vi) + " giờ (" + (raw / 24.0).ToString("F1", vi) + " ngày)";
                if (u == "Power Cycles" || u == "Unsafe Shutdowns" || u.EndsWith("Transition Count", StringComparison.OrdinalIgnoreCase))
                    return raw.ToString("N0", vi) + " lần";
                return raw.ToString("N0", vi);
            }

            if (id == 0xC2 || id == 0xBE)
            {
                ulong curC = raw & 0xFF;
                return curC + " °C";
            }
            if (id == 0x09 || id == 0xF0)
            {
                ulong hrs = raw & 0xFFFFFFUL; // Mask vendor upper-word sub-minute counters (e.g. Seagate Head Flying Hours)
                return hrs.ToString("N0", vi) + " giờ";
            }
            if (id == 0xF1 || id == 0xF2)
            {
                double gb = (raw * 512.0) / 1073741824.0;
                if (gb >= 1024.0)
                    return raw.ToString("N0", vi) + " LBA (" + (gb / 1024.0).ToString("F2", vi) + " TB)";
                if (gb >= 1.0)
                    return raw.ToString("N0", vi) + " LBA (" + gb.ToString("F1", vi) + " GB)";
            }
            if (id == 0x0C || id == 0x04 || id == 0x05 || id == 0xC4 || id == 0xC5 || id == 0xC6 || id == 0xC7 || id == 0xBC)
                return (raw & 0xFFFFFFFFUL).ToString("N0", vi);
            return raw.ToString("N0", vi);
        }

        private static Dictionary<string, object> BuildBatteryDict(BatteryDetail b)
        {
            return new Dictionary<string, object>
            {
                { "hasBattery", b.HasBattery },
                { "isCharging", b.IsCharging },
                { "isDischarging", b.IsDischarging },
                { "acOnline", b.AcOnline },
                { "design", b.DesignCapacityMwh },
                { "full", b.FullChargeCapacityMwh },
                { "now", b.CurrentCapacityMwh },
                { "healthPct", b.HealthPct },
                { "chargePct", b.ChargePct },
                { "cycles", b.CycleCount },
                { "volt", b.VoltageV },
                { "watts", b.RateWatts },
                { "chem", b.Chemistry ?? "—" },
                { "maker", b.Manufacturer ?? "—" },
                { "name", b.DeviceName ?? "—" },
                { "serial", b.SerialNumber ?? "—" },
                { "status", b.StatusText ?? "—" }
            };
        }

        private List<Dictionary<string, object>> BuildAttentionAlerts(
            Dictionary<string, object> root,
            List<DisplayDetail> disps,
            List<Dictionary<string, string>> problemDevs,
            BatteryDetail bat)
        {
            var alerts = new List<Dictionary<string, object>>();

            if (!IsAdmin)
            {
                alerts.Add(new Dictionary<string, object>
                {
                    { "level", "warn" },
                    { "title", "Đang chạy quyền người dùng thường (chưa có Admin)" },
                    { "desc", "Bật quyền Admin để đọc đầy đủ bảng SMART ổ cứng, BitLocker và chia ổ." },
                    { "act", "elevate" },
                    { "arg", "" },
                    { "btn", "Chạy Admin" }
                });
            }

            // Disk alerts
            var disks = root["disks"] as List<Dictionary<string, object>>;
            if (disks != null)
            {
                foreach (var d in disks)
                {
                    int h = Convert.ToInt32(d["health"]);
                    ulong badSec = Convert.ToUInt64(d["realloc"]);
                    if (h < 80 || badSec > 0)
                    {
                        alerts.Add(new Dictionary<string, object>
                        {
                            { "level", h < 60 ? "bad" : "warn" },
                            { "title", "Ổ " + d["name"] + " sức khỏe " + h + "%" + (badSec > 0 ? (" (" + badSec + " sector lỗi)") : "") },
                            { "desc", "Nên sao lưu dữ liệu quan trọng và kiểm tra chi tiết bảng SMART." },
                            { "act", "specgo" },
                            { "arg", "storage" },
                            { "btn", "Xem SMART" }
                        });
                    }
                }
            }

            // Battery wear alert
            if (bat.HasBattery && bat.HealthPct > 0 && bat.HealthPct < 80)
            {
                alerts.Add(new Dictionary<string, object>
                {
                    { "level", bat.HealthPct < 60 ? "bad" : "warn" },
                    { "title", "Pin còn " + bat.HealthPct.ToString("0.0") + "% dung lượng thiết kế (chai " + (100 - bat.HealthPct).ToString("0.0") + "%)" },
                    { "desc", bat.FullChargeCapacityMwh.ToString("N0") + " / " + bat.DesignCapacityMwh.ToString("N0") + " mWh · " + bat.CycleCount + " chu kỳ sạc." },
                    { "act", "specgo" },
                    { "arg", "battery" },
                    { "btn", "Xem Pin" }
                });
            }

            // Display running below Max Hz
            foreach (var dp in disps)
            {
                if (dp.MaxHzAtNative > dp.CurrentHz + 5)
                {
                    alerts.Add(new Dictionary<string, object>
                    {
                        { "level", "warn" },
                        { "title", "Màn hình " + dp.FriendlyName + " đang chạy " + dp.CurrentHz + " Hz (tối đa " + dp.MaxHzAtNative + " Hz)" },
                        { "desc", "Bấm để mở tab Màn hình và bật tần số quét tối đa " + dp.MaxHzAtNative + " Hz chỉ với 1 chạm." },
                        { "act", "specgo" },
                        { "arg", "display" },
                        { "btn", "Bật " + dp.MaxHzAtNative + " Hz" }
                    });
                }
            }

            // Missing / error drivers in Device Manager
            if (problemDevs.Count > 0)
            {
                alerts.Add(new Dictionary<string, object>
                {
                    { "level", "warn" },
                    { "title", "Phát hiện " + problemDevs.Count + " thiết bị thiếu hoặc lỗi Driver trong Device Manager" },
                    { "desc", problemDevs[0]["name"] + " (Mã lỗi " + problemDevs[0]["code"] + ")" },
                    { "act", "specgo" },
                    { "arg", "board" },
                    { "btn", "Xem thiết bị" }
                });
            }

            // Single-channel RAM hint
            var ram = root["ram"] as Dictionary<string, object>;
            if (ram != null && Convert.ToString(ram["channel"]).StartsWith("Single") && Convert.ToInt32(ram["emptySlots"]) > 0)
            {
                alerts.Add(new Dictionary<string, object>
                {
                    { "level", "warn" },
                    { "title", "RAM đang chạy Single Channel (" + ram["emptySlots"] + " khe còn trống)" },
                    { "desc", "Gắn thêm 1 thanh RAM để kích hoạt Dual Channel giúp tăng 15–30% hiệu năng CPU/iGPU." },
                    { "act", "specgo" },
                    { "arg", "ram" },
                    { "btn", "Xem khe RAM" }
                });
            }

            // Stress test reminder
            alerts.Add(new Dictionary<string, object>
            {
                { "level", "acc" },
                { "title", "Kiểm tra tải nặng & nhiệt độ (CPU / RAM / GPU FurMark)" },
                { "desc", "Chạy bài Stress Test để kiểm tra tản nhiệt, độ ổn định RAM và xem máy có bị tuột xung không." },
                { "act", "go" },
                { "arg", "stress" },
                { "btn", "Stress Test" }
            });

            return alerts;
        }

        // ===================== REALTIME 1-SECOND POLLING =====================
        private void PollRealtime(object state)
        {
            if (_disposed) return;
            try
            {
                // 1. CPU Load & Per-Thread Clocks
                double totalCpuLoad = 0;
                try
                {
                    if (_totalCpuUtility != null)
                        totalCpuLoad = Math.Min(100.0, Math.Max(0.0, _totalCpuUtility.NextValue()));
                }
                catch { }

                var coreClocks = new List<double>();
                var coreLoads = new List<double>();
                double sumClock = 0;
                int clkCnt = 0;

                for (int i = 0; i < _threadPerfCounters.Count; i++)
                {
                    double pctPerf = 100.0;
                    double tLoad = 0;
                    try { pctPerf = _threadPerfCounters[i].NextValue(); } catch { }
                    try { if (i < _threadLoadCounters.Count) tLoad = Math.Min(100.0, Math.Max(0, _threadLoadCounters[i].NextValue())); } catch { }

                    double ghz = Math.Round((_cpuBaseMhz * (pctPerf / 100.0)) / 1000.0, 2);
                    if (ghz < 0.4) ghz = Math.Round(_cpuBaseMhz / 1000.0, 2);
                    coreClocks.Add(ghz);
                    coreLoads.Add(Math.Round(tLoad, 0));
                    sumClock += ghz;
                    clkCnt++;
                }
                while (coreClocks.Count < _logicalCount)
                {
                    double g = Math.Round(_cpuBaseMhz / 1000.0, 2);
                    coreClocks.Add(g);
                    coreLoads.Add(Math.Round(totalCpuLoad, 0));
                }

                double avgCpuGhz = clkCnt > 0 ? Math.Round(sumClock / clkCnt, 2) : Math.Round(_cpuBaseMhz / 1000.0, 2);

                // 2. Memory Used / Available via GlobalMemoryStatusEx
                ulong totalPhys, availPhys;
                GetPhysRamUsage(out totalPhys, out availPhys);
                double ramUsedGb = Math.Round((totalPhys - availPhys) / 1073741824.0, 2);
                if (TotalRamGb <= 0) TotalRamGb = Math.Round(totalPhys / 1073741824.0, 1);

                // 3. LibreHardwareMonitor Sensors (CPU Temp/Power, GPU Temp/Clock/Load/Power/VRAM/Fan, Storage Temps, Motherboard Fans)
                double cpuTemp = 0, cpuPower = 0;
                bool hasRealCpuTemp = false;
                double gpuLoad = 0, gpuTemp = 0, gpuHotSpot = 0, gpuClock = 0, gpuMemClock = 0, gpuPower = 0, vramUsedGb = 0;
                double fan1 = 0, fan2 = 0;
                var fansList = new List<Dictionary<string, object>>();
                string fanSource = "";
                double v12 = 0, v5 = 0, v33 = 0, vcore = 0, gpuVolt = 0;
                var diskTempList = new List<double>();
                double maxDiskTemp = 0;

                if (_computer != null)
                {
                    foreach (var hw in _computer.Hardware)
                    {
                        try { hw.Update(); } catch { continue; }
                        if (hw.HardwareType == HardwareType.Cpu)
                        {
                            double lhmCpuLoad = 0;
                            foreach (var s in hw.Sensors)
                            {
                                if (!s.Value.HasValue) continue;
                                float v = s.Value.Value;
                                if (s.SensorType == SensorType.Temperature && v > 1 && v < 130)
                                {
                                    if (s.Name.Contains("Package") || s.Name.Contains("Core Max") || s.Name.Contains("Tctl") || v > cpuTemp)
                                    {
                                        cpuTemp = v;
                                        hasRealCpuTemp = true;
                                    }
                                }
                                else if (s.SensorType == SensorType.Power && (s.Name.Contains("Package") || s.Name.Contains("Total") || cpuPower == 0))
                                {
                                    if (v > 0 && v < 500) cpuPower = v;
                                }
                                else if (s.SensorType == SensorType.Load && s.Name.Contains("Total"))
                                {
                                    lhmCpuLoad = v;
                                }
                            }
                            if (totalCpuLoad <= 0.1 && lhmCpuLoad > 0) totalCpuLoad = lhmCpuLoad;
                        }
                        else if (hw.HardwareType == HardwareType.GpuNvidia || hw.HardwareType == HardwareType.GpuAmd || hw.HardwareType == HardwareType.GpuIntel)
                        {
                            bool isDiscrete = hw.HardwareType == HardwareType.GpuNvidia ||
                                              (hw.HardwareType == HardwareType.GpuAmd && hw.Name.IndexOf("RX ", StringComparison.OrdinalIgnoreCase) >= 0);
                            // Prefer discrete GPU for primary GPU telemetry, or take first if only iGPU exists
                            bool useThis = isDiscrete || (gpuClock == 0 && gpuTemp == 0);
                            foreach (var s in hw.Sensors)
                            {
                                if (!s.Value.HasValue) continue;
                                float v = s.Value.Value;
                                if (!useThis) continue;

                                if (s.SensorType == SensorType.Temperature)
                                {
                                    if (s.Name.Contains("Hot Spot")) gpuHotSpot = v;
                                    else if (s.Name.Contains("Core") || gpuTemp == 0) gpuTemp = v;
                                }
                                else if (s.SensorType == SensorType.Clock)
                                {
                                    if (s.Name.Contains("Core")) gpuClock = v;
                                    else if (s.Name.Contains("Memory")) gpuMemClock = v;
                                }
                                else if (s.SensorType == SensorType.Load)
                                {
                                    if (s.Name == "GPU Core" || (s.Name.Contains("D3D 3D") && gpuLoad == 0)) gpuLoad = v;
                                }
                                else if (s.SensorType == SensorType.Power)
                                {
                                    if (v > gpuPower) gpuPower = v;
                                }
                                else if (s.SensorType == SensorType.SmallData)
                                {
                                    if ((s.Name.Contains("GPU Memory Used") || s.Name.Contains("D3D Dedicated Memory Used") || (s.Name.Contains("D3D Shared Memory Used") && vramUsedGb == 0)) && v > 0)
                                        vramUsedGb = Math.Round(v / 1024.0, 2);
                                }
                                else if (s.SensorType == SensorType.Fan)
                                {
                                    if (v > 0 && v < 20000)
                                    {
                                        fansList.Add(new Dictionary<string, object> { { "name", "Quạt GPU" + (string.IsNullOrWhiteSpace(s.Name) ? "" : " (" + s.Name + ")") }, { "rpm", Math.Round(v, 0) } });
                                        if (string.IsNullOrEmpty(fanSource)) fanSource = "GPU Sensor";
                                        if (fan2 == 0) fan2 = v;
                                        else if (fan1 == 0) fan1 = v;
                                    }
                                }
                                else if (s.SensorType == SensorType.Voltage && v > 0.1f && v < 3.0f && gpuVolt == 0)
                                {
                                    gpuVolt = Math.Round(v, 3);
                                }
                            }
                        }
                        else if (hw.HardwareType == HardwareType.Motherboard)
                        {
                            foreach (var s in hw.Sensors)
                            {
                                if (s.SensorType == SensorType.Fan && s.Value.HasValue && s.Value.Value > 0 && s.Value.Value < 20000)
                                {
                                    fansList.Add(new Dictionary<string, object> { { "name", s.Name ?? "Quạt hệ thống" }, { "rpm", Math.Round(s.Value.Value, 0) } });
                                    if (string.IsNullOrEmpty(fanSource)) fanSource = "EC / Mainboard";
                                    if (fan1 == 0) fan1 = s.Value.Value;
                                    else if (fan2 == 0) fan2 = s.Value.Value;
                                }
                            }
                            foreach (var sub in hw.SubHardware)
                            {
                                try { sub.Update(); } catch { continue; }
                                foreach (var s in sub.Sensors)
                                {
                                    if (!s.Value.HasValue) continue;
                                    if (s.SensorType == SensorType.Fan && s.Value.Value > 0 && s.Value.Value < 20000)
                                    {
                                        fansList.Add(new Dictionary<string, object> { { "name", s.Name ?? "Quạt hệ thống" }, { "rpm", Math.Round(s.Value.Value, 0) } });
                                        if (string.IsNullOrEmpty(fanSource)) fanSource = "EC / SuperIO";
                                        if (fan1 == 0) fan1 = s.Value.Value;
                                        else if (fan2 == 0) fan2 = s.Value.Value;
                                    }
                                    else if (!hasRealCpuTemp && s.SensorType == SensorType.Temperature && s.Name.Contains("CPU") && s.Value.Value > 15 && s.Value.Value < 115)
                                    {
                                        cpuTemp = s.Value.Value;
                                        hasRealCpuTemp = true;
                                    }
                                    else if (s.SensorType == SensorType.Voltage && s.Value.Value > 0.2f && s.Value.Value < 16f)
                                    {
                                        float vv = s.Value.Value;
                                        string sn = s.Name ?? "";
                                        if ((sn.Contains("+12V") || sn.Contains("12V") || (vv >= 10.5f && vv <= 13.5f)) && v12 == 0)
                                            v12 = Math.Round(vv, 2);
                                        else if ((sn.Contains("+5V") || sn.Contains("5V") || (vv >= 4.4f && vv <= 5.6f)) && v5 == 0)
                                            v5 = Math.Round(vv, 2);
                                        else if ((sn.Contains("+3.3V") || sn.Contains("3.3V") || sn.Contains("3VCC") || sn.Contains("AVCC") || (vv >= 2.9f && vv <= 3.7f)) && v33 == 0)
                                            v33 = Math.Round(vv, 2);
                                        else if ((sn.Contains("VCore") || sn.Contains("CPU Core")) && vcore == 0)
                                            vcore = Math.Round(vv, 3);
                                    }
                                }
                            }
                        }
                        else if (hw.HardwareType == HardwareType.EmbeddedController || hw.HardwareType == HardwareType.Cooler)
                        {
                            foreach (var s in hw.Sensors)
                            {
                                if (s.SensorType == SensorType.Fan && s.Value.HasValue && s.Value.Value > 0 && s.Value.Value < 20000)
                                {
                                    fansList.Add(new Dictionary<string, object> { { "name", s.Name ?? "Quạt EC" }, { "rpm", Math.Round(s.Value.Value, 0) } });
                                    if (string.IsNullOrEmpty(fanSource)) fanSource = "Embedded Controller";
                                    if (fan1 == 0) fan1 = s.Value.Value;
                                    else if (fan2 == 0) fan2 = s.Value.Value;
                                }
                            }
                        }
                        else if (hw.HardwareType == HardwareType.Storage)
                        {
                            foreach (var s in hw.Sensors)
                            {
                                if (s.SensorType == SensorType.Temperature && s.Value.HasValue && s.Value.Value > 0 && s.Value.Value < 120)
                                {
                                    double dt = Math.Round(s.Value.Value, 0);
                                    diskTempList.Add(dt);
                                    if (dt > maxDiskTemp) maxDiskTemp = dt;
                                    break;
                                }
                            }
                        }
                    }
                }

                // Laptop OEM WMI Fan fallback (ASUS ATK WMI, HP InstrumentedBIOS, Win32_Fan) when LHM finds no fan sensors
                if (fansList.Count == 0)
                {
                    string oemSrc;
                    var oemFans = ReadLaptopOemFans(out oemSrc);
                    if (oemFans != null && oemFans.Count > 0)
                    {
                        fansList.AddRange(oemFans);
                        fanSource = oemSrc;
                        if (fan1 == 0 && oemFans.Count > 0) fan1 = Convert.ToDouble(oemFans[0]["rpm"]);
                        if (fan2 == 0 && oemFans.Count > 1) fan2 = Convert.ToDouble(oemFans[1]["rpm"]);
                    }
                }

                // Fallback ACPI thermal zone for laptops if LHM MSR wasn't loaded
                if (!hasRealCpuTemp)
                {
                    double acpiTemp = ReadAcpiThermalCelsius();
                    // Ignore dummy constant 27.8°C (301.0K) reported by some desktop BIOSes
                    if (acpiTemp > 15 && acpiTemp < 115 && Math.Abs(acpiTemp - 27.85) > 0.3)
                    {
                        cpuTemp = acpiTemp;
                        hasRealCpuTemp = true;
                    }
                }

                // Estimate TDP package power dynamically only if hardware MSR power counter unavailable, flagged transparently
                bool estimatedCpuPower = false;
                if (cpuPower <= 0.1)
                {
                    estimatedCpuPower = true;
                    cpuPower = Math.Round(8.0 + (totalCpuLoad / 100.0) * 55.0 * (avgCpuGhz / Math.Max(1.5, _cpuBaseMhz / 1000.0)), 1);
                }

                // Live battery wattage / status
                var bat = LowLevelHardware.ReadBattery();
                double sysWatts = bat.HasBattery && bat.RateWatts > 0.2
                    ? bat.RateWatts
                    : Math.Round(cpuPower + gpuPower + 12.0, 1);
                double batSignedW = 0;
                double chargerEstW = 0;
                int batRemainMin = 0;
                if (bat.HasBattery)
                {
                    if (bat.IsCharging) batSignedW = Math.Round(bat.RateWatts, 1);
                    else if (bat.IsDischarging) batSignedW = Math.Round(-bat.RateWatts, 1);

                    if (bat.AcOnline)
                    {
                        double toBat = bat.IsCharging ? bat.RateWatts : 0.0;
                        chargerEstW = Math.Round(toBat + cpuPower + gpuPower + 12.0, 1);
                    }

                    if (bat.IsDischarging && bat.RateWatts > 1.0 && bat.CurrentCapacityMwh > 0)
                    {
                        batRemainMin = (int)Math.Round((bat.CurrentCapacityMwh / 1000.0) / bat.RateWatts * 60.0);
                    }
                    else if (bat.IsCharging && bat.RateWatts > 1.0 && bat.FullChargeCapacityMwh > bat.CurrentCapacityMwh)
                    {
                        batRemainMin = (int)Math.Round(((bat.FullChargeCapacityMwh - bat.CurrentCapacityMwh) / 1000.0) / bat.RateWatts * 60.0);
                    }
                }

                bool hasPsuVoltages = v12 > 0 || v5 > 0 || v33 > 0;
                int estFullLoadW = EstimateSystemFullLoadWatts();
                int psuRecW = RoundUpPsuTier(estFullLoadW + 150);

                CurrentCpuLoad = Math.Round(totalCpuLoad, 1);
                CurrentCpuClockGhz = avgCpuGhz;
                CurrentCpuTemp = Math.Round(cpuTemp, 1);
                CurrentCpuPowerW = Math.Round(cpuPower, 1);
                CurrentRamUsedGb = ramUsedGb;
                CurrentGpuLoad = Math.Round(gpuLoad, 1);
                CurrentGpuTemp = Math.Round(gpuTemp, 1);
                CurrentGpuClockMhz = Math.Round(gpuClock, 0);
                CurrentGpuPowerW = Math.Round(gpuPower, 1);

                TimeSpan up = TimeSpan.FromMilliseconds(GetTickCount64Native());
                string uptimeStr = (up.Days > 0 ? (up.Days + " ngày ") : "") + up.Hours.ToString("00") + " giờ " + up.Minutes.ToString("00") + " phút";

                var snap = new Dictionary<string, object>
                {
                    { "cpuLoad", CurrentCpuLoad },
                    { "cpuTemp", CurrentCpuTemp },
                    { "hasCpuTemp", hasRealCpuTemp },
                    { "cpuClock", CurrentCpuClockGhz },
                    { "cpuPower", CurrentCpuPowerW },
                    { "estCpuPower", estimatedCpuPower },
                    { "ramUsed", CurrentRamUsedGb },
                    { "ramTotal", TotalRamGb },
                    { "gpuLoad", CurrentGpuLoad },
                    { "gpuTemp", CurrentGpuTemp },
                    { "gpuHotSpot", Math.Round(gpuHotSpot, 1) },
                    { "gpuClock", CurrentGpuClockMhz },
                    { "gpuMemClock", Math.Round(gpuMemClock, 0) },
                    { "gpuPower", CurrentGpuPowerW },
                    { "vramUsed", vramUsedGb },
                    { "fan1", Math.Round(fan1, 0) },
                    { "fan2", Math.Round(fan2, 0) },
                    { "fans", fansList },
                    { "fanSource", fanSource },
                    { "diskTemp", maxDiskTemp > 0 ? maxDiskTemp : (_diskTemps.Count > 0 ? _diskTemps.Max() : 0) },
                    { "diskTemps", diskTempList },
                    { "batW", sysWatts },
                    { "batSignedW", batSignedW },
                    { "chargerEstW", chargerEstW },
                    { "batRemainMin", batRemainMin },
                    { "v12", v12 },
                    { "v5", v5 },
                    { "v33", v33 },
                    { "vcore", vcore },
                    { "gpuVolt", gpuVolt },
                    { "hasPsuVoltages", hasPsuVoltages },
                    { "estFullLoadW", estFullLoadW },
                    { "psuRecW", psuRecW },
                    { "battery", BuildBatteryDict(bat) },
                    { "cores", coreClocks },
                    { "coreLoads", coreLoads },
                    { "uptime", uptimeStr }
                };

                lock (_lock)
                {
                    _liveData = snap;
                }
            }
            catch { }
        }

        private int EstimateSystemFullLoadWatts()
        {
            int cpuMax = 65;
            int gpuMax = 0;
            int disksCnt = 1;
            try
            {
                if (_staticSpecs != null)
                {
                    var cpu = _staticSpecs["cpu"] as Dictionary<string, object>;
                    if (cpu != null)
                    {
                        string cn = Convert.ToString(cpu["name"] ?? "").ToUpperInvariant();
                        int cores = Convert.ToInt32(cpu["cores"]);
                        if (cn.Contains("14900K") || cn.Contains("13900K")) cpuMax = 250;
                        else if (cn.Contains("14700K") || cn.Contains("13700K") || cn.Contains("7950X") || cn.Contains("9950X")) cpuMax = 210;
                        else if (cn.Contains("14600K") || cn.Contains("13600K") || cn.Contains("12600K") || cn.Contains("7900X")) cpuMax = 175;
                        else if (cores >= 12) cpuMax = 140;
                        else if (cores >= 8) cpuMax = 105;
                        else cpuMax = 65;
                    }
                    var gpus = _staticSpecs["gpus"] as List<Dictionary<string, object>>;
                    if (gpus != null)
                    {
                        foreach (var g in gpus)
                        {
                            if (!Convert.ToBoolean(g["isDiscrete"])) continue;
                            string gn = Convert.ToString(g["name"] ?? "").ToUpperInvariant();
                            if (gn.Contains("4090") || gn.Contains("5090")) gpuMax = 450;
                            else if (gn.Contains("4080") || gn.Contains("5080") || gn.Contains("7900 XTX")) gpuMax = 340;
                            else if (gn.Contains("4070 TI") || gn.Contains("3080") || gn.Contains("7800 XT")) gpuMax = 285;
                            else if (gn.Contains("3070") || gn.Contains("2080") || gn.Contains("2070 SUPER") || gn.Contains("4070")) gpuMax = 215;
                            else if (gn.Contains("3060") || gn.Contains("4060") || gn.Contains("2060") || gn.Contains("6600")) gpuMax = 160;
                            else gpuMax = 115;
                            break;
                        }
                    }
                    var disks = _staticSpecs["disks"] as List<Dictionary<string, object>>;
                    if (disks != null) disksCnt = Math.Max(1, disks.Count);
                }
            }
            catch { }
            return cpuMax + gpuMax + 45 + disksCnt * 7;
        }

        private static int RoundUpPsuTier(int watts)
        {
            int[] tiers = new[] { 350, 450, 500, 550, 650, 750, 850, 1000, 1200 };
            foreach (int t in tiers) if (watts <= t) return t;
            return 1200;
        }

        private static double ReadAcpiThermalCelsius()
        {
            try
            {
                using (var s = new ManagementObjectSearcher("SELECT HighPrecisionTemperature, Temperature FROM Win32_PerfFormattedData_Counters_ThermalZoneInformation"))
                {
                    double best = 0;
                    foreach (ManagementObject mo in s.Get())
                    {
                        double hp = LowLevelHardware.ToULong(mo["HighPrecisionTemperature"]);
                        double c = hp > 2000 ? (hp / 10.0 - 273.15) : (LowLevelHardware.ToULong(mo["Temperature"]) - 273.15);
                        if (c > best && c < 120) best = c;
                    }
                    return Math.Round(best, 1);
                }
            }
            catch { return 0; }
        }

        // ===================== SYSTEM HELPERS =====================
        [DllImport("kernel32.dll")]
        private static extern ulong GetTickCount64();

        private static ulong GetTickCount64Native()
        {
            try { return GetTickCount64(); }
            catch { return (ulong)(uint)Environment.TickCount; }
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Auto)]
        private class MEMORYSTATUSEX
        {
            public uint dwLength = (uint)Marshal.SizeOf(typeof(MEMORYSTATUSEX));
            public uint dwMemoryLoad;
            public ulong ullTotalPhys;
            public ulong ullAvailPhys;
            public ulong ullTotalPageFile;
            public ulong ullAvailPageFile;
            public ulong ullTotalVirtual;
            public ulong ullAvailVirtual;
            public ulong ullAvailExtendedVirtual;
        }

        [DllImport("kernel32.dll", CharSet = CharSet.Auto, SetLastError = true)]
        private static extern bool GlobalMemoryStatusEx([In, Out] MEMORYSTATUSEX lpBuffer);

        public static ulong GetTotalPhysRamBytes()
        {
            ulong t, a;
            GetPhysRamUsage(out t, out a);
            return t;
        }

        public static void GetPhysRamUsage(out ulong total, out ulong avail)
        {
            var m = new MEMORYSTATUSEX();
            if (GlobalMemoryStatusEx(m))
            {
                total = m.ullTotalPhys;
                avail = m.ullAvailPhys;
            }
            else
            {
                total = 8UL * 1073741824UL;
                avail = 4UL * 1073741824UL;
            }
        }

        private static bool CheckIsUefi()
        {
            try
            {
                using (var rk = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Control\SecureBoot\State"))
                {
                    if (rk != null) return true;
                }
                return Directory.Exists(@"C:\Windows\Panther") && File.Exists(@"C:\Windows\System32\winload.efi");
            }
            catch { return true; }
        }

        private static bool CheckSecureBoot()
        {
            try
            {
                using (var rk = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Control\SecureBoot\State"))
                {
                    if (rk != null)
                        return Convert.ToInt32(rk.GetValue("UEFISecureBootEnabled", 0)) == 1;
                }
            }
            catch { }
            return false;
        }

        private static void DetectBiosPassword(out string state, out string detail)
        {
            state = "unknown";
            detail = "Không đọc được từ Windows (Cần vào BIOS kiểm tra)";

            // 1. Lenovo ThinkPad / ThinkBook / Business WMI (root\wmi -> Lenovo_BiosPasswordSettings)
            try
            {
                using (var s = new ManagementObjectSearcher(@"root\wmi", "SELECT PasswordState FROM Lenovo_BiosPasswordSettings"))
                {
                    foreach (ManagementObject mo in s.Get())
                    {
                        using (mo)
                        {
                            if (mo["PasswordState"] != null)
                            {
                                int ps = Convert.ToInt32(mo["PasswordState"]);
                                if (ps > 0)
                                {
                                    var flags = new List<string>();
                                    if ((ps & 1) != 0) flags.Add("Power-On");
                                    if ((ps & 2) != 0) flags.Add("HDD/SSD");
                                    if ((ps & 4) != 0) flags.Add("Supervisor/Admin");
                                    if (flags.Count == 0) flags.Add("Code " + ps);
                                    state = "locked";
                                    detail = "CÓ KHÓA MẬT KHẨU BIOS (" + string.Join(" + ", flags) + ") · Lenovo WMI";
                                }
                                else
                                {
                                    state = "unlocked";
                                    detail = "Không khóa mật khẩu BIOS (Lenovo WMI)";
                                }
                                return;
                            }
                        }
                    }
                }
            }
            catch { }

            // 2. HP EliteBook / ProBook / ZBook WMI (root\HP\InstrumentedBIOS -> HP_BIOSSetting)
            try
            {
                bool foundHpBios = false;
                var lockedNames = new List<string>();
                using (var s = new ManagementObjectSearcher(@"root\HP\InstrumentedBIOS", "SELECT Name, Value, IsSet FROM HP_BIOSSetting"))
                {
                    foreach (ManagementObject mo in s.Get())
                    {
                        using (mo)
                        {
                            string n = Convert.ToString(mo["Name"] ?? "");
                            if (n.IndexOf("Setup Password", StringComparison.OrdinalIgnoreCase) >= 0 ||
                                n.IndexOf("Administrator Password", StringComparison.OrdinalIgnoreCase) >= 0 ||
                                n.IndexOf("BIOS Power-On", StringComparison.OrdinalIgnoreCase) >= 0)
                            {
                                foundHpBios = true;
                                bool isSet = false;
                                try { if (mo["IsSet"] != null) isSet = Convert.ToBoolean(mo["IsSet"]); } catch { }
                                string val = Convert.ToString(mo["Value"] ?? "");
                                if (isSet || val.Equals("Enable", StringComparison.OrdinalIgnoreCase) || val.Equals("Enabled", StringComparison.OrdinalIgnoreCase))
                                    lockedNames.Add(n);
                            }
                        }
                    }
                }
                if (foundHpBios)
                {
                    if (lockedNames.Count > 0)
                    {
                        state = "locked";
                        detail = "CÓ KHÓA MẬT KHẨU BIOS (" + string.Join(", ", lockedNames) + ") · HP WMI";
                    }
                    else
                    {
                        state = "unlocked";
                        detail = "Không khóa mật khẩu BIOS (HP WMI)";
                    }
                    return;
                }
            }
            catch { }

            // 3. Dell Latitude / Precision / XPS with Dell Command Monitor (root\dcim\sysman -> DCIM_BIOSPassword)
            try
            {
                bool foundDell = false;
                var lockedNames = new List<string>();
                using (var s = new ManagementObjectSearcher(@"root\dcim\sysman", "SELECT AttributeName, IsSet FROM DCIM_BIOSPassword"))
                {
                    foreach (ManagementObject mo in s.Get())
                    {
                        using (mo)
                        {
                            foundDell = true;
                            string n = Convert.ToString(mo["AttributeName"] ?? "BIOS");
                            int isSet = 0;
                            try { if (mo["IsSet"] != null) isSet = Convert.ToInt32(mo["IsSet"]); } catch { }
                            if (isSet == 1) lockedNames.Add(n);
                        }
                    }
                }
                if (foundDell)
                {
                    if (lockedNames.Count > 0)
                    {
                        state = "locked";
                        detail = "CÓ KHÓA MẬT KHẨU BIOS (" + string.Join(", ", lockedNames) + ") · Dell WMI";
                    }
                    else
                    {
                        state = "unlocked";
                        detail = "Không khóa mật khẩu BIOS (Dell WMI)";
                    }
                    return;
                }
            }
            catch { }
        }

        private static string CheckTpm()
        {
            try
            {
                using (var s = new ManagementObjectSearcher(@"root\CIMV2\Security\MicrosoftTpm", "SELECT IsActivated_InitialValue, IsEnabled_InitialValue, SpecVersion FROM Win32_Tpm"))
                {
                    foreach (ManagementObject mo in s.Get())
                    {
                        string ver = Convert.ToString(mo["SpecVersion"] ?? "").Split(',')[0].Trim();
                        bool en = mo["IsEnabled_InitialValue"] != null && Convert.ToBoolean(mo["IsEnabled_InitialValue"]);
                        return (string.IsNullOrEmpty(ver) ? "TPM" : ("TPM " + ver)) + (en ? " (Đã bật)" : " (Đang tắt)");
                    }
                }
            }
            catch { }
            try
            {
                using (var rk = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Services\TPM"))
                {
                    if (rk != null) return "Có hỗ trợ TPM (cần quyền Admin để xem phiên bản)";
                }
            }
            catch { }
            return "Không phát hiện TPM";
        }

        private static bool CheckDefender()
        {
            try
            {
                using (var s = new ManagementObjectSearcher(@"root\Microsoft\Windows\Defender", "SELECT RealTimeProtectionEnabled FROM MSFT_MpComputerStatus"))
                {
                    foreach (ManagementObject mo in s.Get())
                    {
                        if (mo["RealTimeProtectionEnabled"] != null)
                            return Convert.ToBoolean(mo["RealTimeProtectionEnabled"]);
                    }
                }
            }
            catch { }
            return false;
        }

        private static string CheckActivationQuick()
        {
            try
            {
                using (var s = new ManagementObjectSearcher("SELECT LicenseStatus, Name FROM SoftwareLicensingProduct WHERE PartialProductKey IS NOT NULL"))
                {
                    foreach (ManagementObject mo in s.Get())
                    {
                        string n = Convert.ToString(mo["Name"] ?? "");
                        if (n.IndexOf("Windows", StringComparison.OrdinalIgnoreCase) >= 0)
                        {
                            int st = Convert.ToInt32(mo["LicenseStatus"]);
                            if (st == 1) return "Đã kích hoạt bản quyền";
                        }
                    }
                }
            }
            catch { }
            return "Chưa kích hoạt hoặc kiểm tra thủ công";
        }

        private static string ReadOemProductKey()
        {
            try
            {
                using (var s = new ManagementObjectSearcher("SELECT OA3xOriginalProductKey FROM SoftwareLicensingService"))
                {
                    foreach (ManagementObject mo in s.Get())
                    {
                        string k = Convert.ToString(mo["OA3xOriginalProductKey"] ?? "").Trim();
                        if (!string.IsNullOrEmpty(k)) return k;
                    }
                }
            }
            catch { }
            return "Không nhúng key OEM trong BIOS";
        }

        public static List<Dictionary<string, string>> ReadProblematicDevices()
        {
            var list = new List<Dictionary<string, string>>();
            try
            {
                using (var s = new ManagementObjectSearcher("SELECT Name, DeviceID, ConfigManagerErrorCode FROM Win32_PnPEntity WHERE ConfigManagerErrorCode <> 0"))
                {
                    foreach (ManagementObject mo in s.Get())
                    {
                        int code = Convert.ToInt32(mo["ConfigManagerErrorCode"]);
                        // Code 22 is manually disabled by user; still helpful to show with note
                        list.Add(new Dictionary<string, string>
                        {
                            { "name", Clean(mo["Name"]) },
                            { "id", Clean(mo["DeviceID"]) },
                            { "code", code.ToString() },
                            { "reason", ExplainCmError(code) }
                        });
                    }
                }
            }
            catch { }
            return list;
        }

        private static string ExplainCmError(int code)
        {
            switch (code)
            {
                case 1: return "Chưa cấu hình đúng (Thiếu driver)";
                case 10: return "Thiết bị không thể khởi động (Code 10)";
                case 22: return "Đang bị vô hiệu hóa thủ công";
                case 28: return "Chưa cài đặt Driver (Code 28)";
                case 31: return "Windows không nạp được driver (Code 31)";
                case 43: return "Thiết bị báo lỗi phần cứng / driver (Code 43 — hay gặp trên GPU lỗi!)";
                case 52: return "Driver chưa ký số hợp lệ (Code 52)";
                default: return "Mã lỗi Device Manager " + code;
            }
        }

        private static string Clean(object o)
        {
            if (o == null) return "—";
            string s = Convert.ToString(o).Trim();
            return string.IsNullOrEmpty(s) ? "—" : s;
        }

        public void Dispose()
        {
            _disposed = true;
            try { if (_pollTimer != null) _pollTimer.Dispose(); } catch { }
            try { if (_computer != null) _computer.Close(); } catch { }
            foreach (var c in _threadPerfCounters) { try { c.Dispose(); } catch { } }
            foreach (var c in _threadLoadCounters) { try { c.Dispose(); } catch { } }
            try { if (_totalCpuUtility != null) _totalCpuUtility.Dispose(); } catch { }
        }
    }
}
