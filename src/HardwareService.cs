using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Management;
using System.Numerics;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.ServiceProcess;
using System.Text;
using System.Threading;
using LibreHardwareMonitor.Hardware;
using Microsoft.Win32;
using Microsoft.Win32.SafeHandles;

namespace LapDoctor
{
    public class HardwareService : IDisposable
    {
        private readonly object _lock = new object();
        private Computer _computer;
        private Computer _storageComputer;
        private readonly object _storageLhmLock = new object();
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
        private readonly object _lhmLock = new object();
        private readonly HashSet<string> _modifiedFanControlIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        private int _scanSeq = 0;
        private volatile bool _isReady = false;
        private volatile string _initStatus = "Đang tải thông số phần cứng…";
        private volatile int _initPct = 15;

        public bool IsAdmin { get; private set; }
        public bool IsReady { get { return _isReady; } }
        // Burn-in must never substitute a board/system temperature for the CPU.
        internal sealed class ThermalReading
        {
            internal readonly long Time = Stopwatch.GetTimestamp();
            internal readonly double Cpu, Gpu, Disk;
            internal ThermalReading(double cpu, double gpu, double disk)
            { Cpu = cpu; Gpu = gpu; Disk = disk; }
        }
        internal volatile ThermalReading BurnInReading;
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
        public double CurrentDiskTemp { get; private set; }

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
                        { "installDate", "—" }, { "uptime", uptimeStr }, { "activation", "—" }, { "activationTone", "" }, { "activationDetail", "" },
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

        private string _thermalFallbackProvider = null; // null = not probed, "asus", "hp", "acpi_wmi", "perf_fmt", "perf_raw", "probe", "none"
        private DateTime _lastThermalFallbackPoll = DateTime.MinValue;
        private double _cachedFallbackCpuTemp = 0;
        private double _cachedFallbackGpuTemp = 0;
        private DateTime _lastStorageTempPoll = DateTime.MinValue;
        private double _cachedWmiStorageTemp = 0;
        private List<double> _cachedWmiStorageTemps = new List<double>();
        private int _storageTempPolling = 0;

        // ===================== EMBEDDED WHQL PAWNIO KERNEL DRIVER AUTO-BOOTSTRAP =====================
        [StructLayout(LayoutKind.Sequential)]
        private struct SP_DEVINFO_DATA_PAWN
        {
            public uint cbSize;
            public Guid ClassGuid;
            public uint DevInst;
            public IntPtr Reserved;
        }

        [DllImport("kernel32.dll", EntryPoint = "CreateFileW", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern SafeFileHandle CreateFilePawnIo(
            string lpFileName, uint dwDesiredAccess, uint dwShareMode,
            IntPtr lpSecurityAttributes, uint dwCreationDisposition,
            uint dwFlagsAndAttributes, IntPtr hTemplateFile);

        [DllImport("setupapi.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern IntPtr SetupDiGetClassDevsW(IntPtr ClassGuid, string Enumerator, IntPtr hwndParent, uint Flags);

        [DllImport("setupapi.dll", SetLastError = true)]
        private static extern bool SetupDiEnumDeviceInfo(IntPtr DeviceInfoSet, uint MemberIndex, ref SP_DEVINFO_DATA_PAWN DeviceInfoData);

        [DllImport("setupapi.dll", SetLastError = true)]
        private static extern bool SetupDiGetDeviceRegistryPropertyW(
            IntPtr DeviceInfoSet, ref SP_DEVINFO_DATA_PAWN DeviceInfoData, uint Property,
            out uint PropertyRegDataType, byte[] PropertyBuffer, uint PropertyBufferSize, out uint RequiredSize);

        [DllImport("setupapi.dll", SetLastError = true)]
        private static extern IntPtr SetupDiCreateDeviceInfoList(ref Guid ClassGuid, IntPtr hwndParent);

        [DllImport("setupapi.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern bool SetupDiCreateDeviceInfoW(
            IntPtr DeviceInfoSet, string DeviceName, ref Guid ClassGuid,
            string DeviceDescription, IntPtr hwndParent, uint CreationFlags,
            ref SP_DEVINFO_DATA_PAWN DeviceInfoData);

        [DllImport("setupapi.dll", SetLastError = true)]
        private static extern bool SetupDiSetDeviceRegistryPropertyW(
            IntPtr DeviceInfoSet, ref SP_DEVINFO_DATA_PAWN DeviceInfoData, uint Property,
            byte[] PropertyBuffer, uint PropertyBufferSize);

        [DllImport("setupapi.dll", SetLastError = true)]
        private static extern bool SetupDiCallClassInstaller(
            uint InstallFunction, IntPtr DeviceInfoSet, ref SP_DEVINFO_DATA_PAWN DeviceInfoData);

        [DllImport("setupapi.dll", SetLastError = true)]
        private static extern bool SetupDiDestroyDeviceInfoList(IntPtr DeviceInfoSet);

        [DllImport("newdev.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern bool UpdateDriverForPlugAndPlayDevicesW(
            IntPtr hwndParent, string HardwareId, string FullInfPath,
            uint InstallFlags, out bool bRebootRequired);

        public static bool IsPawnIoDeviceReady()
        {
            try
            {
                using (var h = CreateFilePawnIo(@"\\?\GLOBALROOT\Device\PawnIO", 0xC0000000u, 3u, IntPtr.Zero, 3u, 0u, IntPtr.Zero))
                {
                    return h != null && !h.IsInvalid;
                }
            }
            catch { return false; }
        }

        private static bool HasPresentRootPawnIoDevice()
        {
            IntPtr set = SetupDiGetClassDevsW(IntPtr.Zero, "ROOT", IntPtr.Zero, 2u | 4u); // DIGCF_PRESENT | DIGCF_ALLCLASSES
            if (set == IntPtr.Zero || set == new IntPtr(-1)) return false;
            try
            {
                var d = new SP_DEVINFO_DATA_PAWN { cbSize = (uint)Marshal.SizeOf(typeof(SP_DEVINFO_DATA_PAWN)) };
                byte[] buf = new byte[512];
                for (uint i = 0; SetupDiEnumDeviceInfo(set, i, ref d); i++)
                {
                    uint rt, req;
                    if (SetupDiGetDeviceRegistryPropertyW(set, ref d, 1u /* SPDRP_HARDWAREID */, out rt, buf, (uint)buf.Length, out req) && req >= 2)
                    {
                        string s = Encoding.Unicode.GetString(buf, 0, (int)Math.Min(req, (uint)buf.Length));
                        if (s.IndexOf("Root\\PawnIO", StringComparison.OrdinalIgnoreCase) >= 0)
                            return true;
                    }
                }
                return false;
            }
            catch { return false; }
            finally { SetupDiDestroyDeviceInfoList(set); }
        }

        private static void TryStartExistingPawnIoService()
        {
            try
            {
                using (var sc = new ServiceController("PawnIO"))
                {
                    if (sc.Status == ServiceControllerStatus.Stopped)
                    {
                        sc.Start();
                        sc.WaitForStatus(ServiceControllerStatus.Running, TimeSpan.FromMilliseconds(1500));
                    }
                }
            }
            catch { }
        }

        public bool EnsurePawnIoDriverLoaded()
        {
            if (IsPawnIoDeviceReady()) return true;
            if (!IsAdmin || !Environment.Is64BitOperatingSystem) return false;

            // 1. If service already exists in SCM, try starting it directly first
            TryStartExistingPawnIoService();
            if (IsPawnIoDeviceReady()) return true;

            // 2. Extract embedded Microsoft WHQL-signed PawnIO driver (pawnio.inf + PawnIO.cat + PawnIO.sys) & bind to Root\PawnIO
            string tmpDir = Path.Combine(Path.GetTempPath(), "LapTool_PawnIO_" + Process.GetCurrentProcess().Id);
            try
            {
                Directory.CreateDirectory(tmpDir);
                var asm = Assembly.GetExecutingAssembly();
                string[] files = new[] { "pawnio.inf", "PawnIO.cat", "PawnIO.sys" };
                foreach (string fn in files)
                {
                    using (var rs = asm.GetManifestResourceStream(fn))
                    {
                        if (rs == null) return false;
                        using (var fs = new FileStream(Path.Combine(tmpDir, fn), FileMode.Create, FileAccess.Write, FileShare.Read))
                        {
                            rs.CopyTo(fs);
                        }
                    }
                }

                string infPath = Path.Combine(tmpDir, "pawnio.inf");

                // Register Root\PawnIO software device node if not already present
                if (!HasPresentRootPawnIoDevice())
                {
                    Guid swCls = new Guid("62f9c741-b25a-46ce-b54c-9bccce08b6f2"); // SoftwareDevice
                    IntPtr devSet = SetupDiCreateDeviceInfoList(ref swCls, IntPtr.Zero);
                    if (devSet != IntPtr.Zero && devSet != new IntPtr(-1))
                    {
                        try
                        {
                            var devData = new SP_DEVINFO_DATA_PAWN { cbSize = (uint)Marshal.SizeOf(typeof(SP_DEVINFO_DATA_PAWN)) };
                            if (SetupDiCreateDeviceInfoW(devSet, "PawnIO", ref swCls, "PawnIO", IntPtr.Zero, 1u /* DICD_GENERATE_ID */, ref devData))
                            {
                                byte[] hwIdBytes = Encoding.Unicode.GetBytes("Root\\PawnIO\0\0");
                                if (SetupDiSetDeviceRegistryPropertyW(devSet, ref devData, 1u /* SPDRP_HARDWAREID */, hwIdBytes, (uint)hwIdBytes.Length))
                                {
                                    SetupDiCallClassInstaller(0x19u /* DIF_REGISTERDEVICE */, devSet, ref devData);
                                }
                            }
                        }
                        finally { SetupDiDestroyDeviceInfoList(devSet); }
                    }
                }

                bool rebootReq;
                UpdateDriverForPlugAndPlayDevicesW(IntPtr.Zero, "Root\\PawnIO", infPath, 1u | 4u /* INSTALLFLAG_FORCE | INSTALLFLAG_NONINTERACTIVE */, out rebootReq);

                if (!IsPawnIoDeviceReady())
                {
                    // Fallback via pnputil for stripped/custom Windows builds
                    try
                    {
                        var psi = new ProcessStartInfo("pnputil.exe", "/add-driver \"" + infPath + "\" /install")
                        {
                            CreateNoWindow = true,
                            UseShellExecute = false,
                            WindowStyle = ProcessWindowStyle.Hidden
                        };
                        using (var p = Process.Start(psi))
                        {
                            if (p != null) p.WaitForExit(8000);
                        }
                    }
                    catch { }
                    TryStartExistingPawnIoService();
                }
            }
            catch { }
            finally
            {
                try { if (Directory.Exists(tmpDir)) Directory.Delete(tmpDir, true); } catch { }
            }

            return IsPawnIoDeviceReady();
        }

        public bool EnsurePawnIoAndReinit()
        {
            bool ok = EnsurePawnIoDriverLoaded();
            ReinitSensors();
            return ok;
        }

        private void InitLibreHardwareMonitor()
        {
            try
            {
                // Auto-load WHQL-signed PawnIO kernel driver offline so Intel MSR, AMD Ryzen SMU, Desktop SuperIO & Laptop EC sensors work immediately on all machines
                EnsurePawnIoDriverLoaded();

                // Stage 1 (Fast <0.4s): Open CPU, GPU, Motherboard (SuperIO/EC) & Controllers FIRST without touching sleeping HDDs or slow SMBus SPD
                var comp = new Computer
                {
                    IsCpuEnabled = true,
                    IsGpuEnabled = true,
                    IsMotherboardEnabled = true,
                    IsControllerEnabled = true,
                    IsMemoryEnabled = false,
                    IsStorageEnabled = false,
                    IsBatteryEnabled = false
                };
                comp.Open();
                lock (_lhmLock)
                {
                    _computer = comp;
                }

                // Stage 2 (Non-blocking background): Open Storage temperature sensors separately so sleeping/bad-sector HDDs never block CPU/GPU temps!
                System.Threading.Tasks.Task.Run(() =>
                {
                    try
                    {
                        var stComp = new Computer { IsStorageEnabled = true };
                        stComp.Open();
                        lock (_storageLhmLock)
                        {
                            if (_disposed) { try { stComp.Close(); } catch { } return; }
                            var old = _storageComputer;
                            _storageComputer = stComp;
                            if (old != null) { try { old.Close(); } catch { } }
                        }
                    }
                    catch { }
                });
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
            lock (_lhmLock)
            {
                try { if (_computer != null) _computer.Close(); } catch { }
                _computer = null;
            }
            lock (_storageLhmLock)
            {
                try { if (_storageComputer != null) _storageComputer.Close(); } catch { }
                _storageComputer = null;
            }
            InitLibreHardwareMonitor();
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
                            { "regKeyPath", d.RegKeyPath ?? "" },
                            { "hasEdidOverride", d.HasEdidOverride },
                            { "modes", d.SupportedModes },
                            { "allModes", d.AllModes }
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
                    string oemKey = ReadOemProductKey();
                    bool hasOemBiosKey = !string.IsNullOrEmpty(oemKey) && !oemKey.StartsWith("Không", StringComparison.OrdinalIgnoreCase) && oemKey != "—";
                    string winActivation, winActTone, winActDetail;
                    CheckActivationDetailed(hasOemBiosKey, out winActivation, out winActTone, out winActDetail);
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
                        { "activationTone", winActTone },
                        { "activationDetail", winActDetail },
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
                                           un.Contains("QUADRO") || un.Contains("RADEON RX") || un.Contains("RADEON PRO") ||
                                           un.Contains("FIREPRO") || un.Contains("RADEON R9") ||
                                           un.Contains("ARC A") || un.Contains("ARC B") || un.Contains("ARC PRO"));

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

        private class DiskVolumeSummary
        {
            public readonly List<string> Letters = new List<string>();
            public long SumTotalBytes;
            public long SumFreeBytes;
        }

        private class WmiDiskMeta
        {
            public string PnpDeviceId = "";
            public long SizeBytes;
            public string Model = "";
            public string Serial = "";
            public string Firmware = "";
            public string InterfaceType = "";
        }

        [DllImport("kernel32.dll", EntryPoint = "CreateFileW", SetLastError = true, CharSet = CharSet.Unicode)]
        private static extern SafeFileHandle OpenWin32Device(
            string lpFileName, uint dwDesiredAccess, uint dwShareMode,
            IntPtr lpSecurityAttributes, uint dwCreationDisposition, uint dwFlagsAndAttributes, IntPtr hTemplateFile);

        [DllImport("kernel32.dll", EntryPoint = "DeviceIoControl", SetLastError = true)]
        private static extern bool DeviceIoControlBytes(
            SafeFileHandle hDevice, uint dwIoControlCode,
            byte[] lpInBuffer, int nInBufferSize,
            byte[] lpOutBuffer, int nOutBufferSize,
            out int lpBytesReturned, IntPtr lpOverlapped);

        private static Dictionary<int, DiskVolumeSummary> QueryVolumeExtentsByDisk()
        {
            const uint IOCTL_VOLUME_GET_VOLUME_DISK_EXTENTS = 0x00560000;
            const uint IOCTL_STORAGE_GET_DEVICE_NUMBER = 0x002D1080;

            var map = new Dictionary<int, DiskVolumeSummary>();
            try
            {
                foreach (var di in DriveInfo.GetDrives())
                {
                    try
                    {
                        if (di.DriveType != DriveType.Fixed && di.DriveType != DriveType.Removable) continue;
                        if (!di.IsReady) continue;

                        string rootName = di.Name; // e.g. "C:\"
                        if (string.IsNullOrEmpty(rootName) || !char.IsLetter(rootName[0])) continue;
                        string letter = char.ToUpperInvariant(rootName[0]) + ":";
                        long vTotal = 0, vFree = 0;
                        try { vTotal = di.TotalSize; vFree = di.AvailableFreeSpace; } catch { }

                        var diskNums = new HashSet<int>();
                        using (var h = OpenWin32Device(@"\\.\" + letter, 0, 3, IntPtr.Zero, 3, 0, IntPtr.Zero))
                        {
                            if (!h.IsInvalid)
                            {
                                byte[] extBuf = new byte[256];
                                int ret;
                                if (DeviceIoControlBytes(h, IOCTL_VOLUME_GET_VOLUME_DISK_EXTENTS, null, 0, extBuf, extBuf.Length, out ret, IntPtr.Zero) && ret >= 24)
                                {
                                    int count = BitConverter.ToInt32(extBuf, 0);
                                    for (int i = 0; i < count && (8 + i * 24 + 4) <= ret && (8 + i * 24 + 4) <= extBuf.Length; i++)
                                    {
                                        int dNum = BitConverter.ToInt32(extBuf, 8 + i * 24);
                                        if (dNum >= 0) diskNums.Add(dNum);
                                    }
                                }
                                else
                                {
                                    byte[] sdnBuf = new byte[16];
                                    if (DeviceIoControlBytes(h, IOCTL_STORAGE_GET_DEVICE_NUMBER, null, 0, sdnBuf, sdnBuf.Length, out ret, IntPtr.Zero) && ret >= 12)
                                    {
                                        int dNum = BitConverter.ToInt32(sdnBuf, 4);
                                        if (dNum >= 0) diskNums.Add(dNum);
                                    }
                                }
                            }
                        }

                        foreach (int dn in diskNums)
                        {
                            DiskVolumeSummary sum;
                            if (!map.TryGetValue(dn, out sum))
                            {
                                sum = new DiskVolumeSummary();
                                map[dn] = sum;
                            }
                            if (!sum.Letters.Contains(letter))
                                sum.Letters.Add(letter);
                            sum.SumTotalBytes += vTotal;
                            sum.SumFreeBytes += vFree;
                        }
                    }
                    catch { }
                }
            }
            catch { }
            return map;
        }

        private static Dictionary<int, WmiDiskMeta> QueryWmiDiskMeta()
        {
            var map = new Dictionary<int, WmiDiskMeta>();
            try
            {
                using (var s = new ManagementObjectSearcher("SELECT Index, PNPDeviceID, Size, Model, SerialNumber, FirmwareRevision, InterfaceType FROM Win32_DiskDrive"))
                {
                    foreach (ManagementObject mo in s.Get())
                    {
                        using (mo)
                        {
                            int idx = (int)LowLevelHardware.ToULong(mo["Index"]);
                            map[idx] = new WmiDiskMeta
                            {
                                PnpDeviceId = Convert.ToString(mo["PNPDeviceID"] ?? "").Trim(),
                                SizeBytes = (long)LowLevelHardware.ToULong(mo["Size"]),
                                Model = Clean(mo["Model"]),
                                Serial = Clean(mo["SerialNumber"]),
                                Firmware = Clean(mo["FirmwareRevision"]),
                                InterfaceType = Clean(mo["InterfaceType"])
                            };
                        }
                    }
                }
            }
            catch { }
            return map;
        }

        private static string FormatConfidenceLabel(string conf)
        {
            switch (conf ?? "")
            {
                case "drive-reported": return "Chuẩn ổ tự báo (NVMe)";
                case "model-verified": return "Chuẩn Model đã kiểm chứng";
                case "model-unverified": return "Theo quy tắc dòng ổ (Quirk)";
                case "generic": return "Thuộc tính hao mòn SSD";
                case "error-attributes": return "Theo bộ đếm lỗi SMART";
                default: return "Chưa xác định";
            }
        }

        private List<Dictionary<string, object>> ReadStorageSpecs(bool reload)
        {
            var result = new List<Dictionary<string, object>>();
            var vi = CultureInfo.GetCultureInfo("vi-VN");

            try
            {
                DiskHealthLib.QuirkTable.EnsureDefaultOverridesLoaded();
                var volMap = QueryVolumeExtentsByDisk();
                var wmiMap = QueryWmiDiskMeta();
                var detected = DiskHealthLib.DriveDetector.Enumerate();

                bool hasNonVirtual = detected.Any(x => x.Kind != DiskHealthLib.DriveKind.Virtual);
                var newTemps = new List<int>();
                int idx = 0;

                foreach (var pd in detected)
                {
                    // Skip Windows file-backed VHD/VHDX virtual mounts when real physical drives exist
                    if (hasNonVirtual && pd.Kind == DiskHealthLib.DriveKind.Virtual)
                        continue;

                    DiskVolumeSummary volSum;
                    volMap.TryGetValue(pd.Index, out volSum);
                    WmiDiskMeta wmi;
                    wmiMap.TryGetValue(pd.Index, out wmi);

                    long totalBytes = pd.TotalBytes > 0 ? pd.TotalBytes
                        : (wmi != null && wmi.SizeBytes > 0 ? wmi.SizeBytes
                        : (volSum != null ? volSum.SumTotalBytes : 0));

                    // Skip empty removable SD/MMC card-reader slots (0 bytes and no mounted volume)
                    if (pd.Removable && totalBytes <= 0 && (volSum == null || volSum.Letters.Count == 0))
                        continue;

                    // Core SMART & HD Sentinel Health % engine (from approved DiskHealthLib)
                    DiskHealthLib.DiskReport rep = DiskHealthLib.DiskService.Read(pd);

                    bool isNvme = (rep.NvmeDetail != null) || (pd.Kind == DiskHealthLib.DriveKind.NvmeSsd);
                    bool isSsd = rep.IsSsd ?? pd.IsSsd ?? isNvme;
                    bool hasSmart = string.IsNullOrEmpty(rep.Error)
                        && (rep.NvmeDetail != null || (rep.AtaAttrs != null && rep.AtaAttrs.Count > 0));

                    string model = !string.IsNullOrWhiteSpace(rep.Model) ? rep.Model.Trim()
                        : (!string.IsNullOrWhiteSpace(pd.Model) ? pd.Model.Trim()
                        : (wmi != null && wmi.Model != "—" ? wmi.Model : ("PhysicalDrive" + pd.Index)));
                    string fw = !string.IsNullOrWhiteSpace(rep.Firmware) ? rep.Firmware.Trim()
                        : (!string.IsNullOrWhiteSpace(pd.Firmware) ? pd.Firmware.Trim()
                        : (wmi != null ? wmi.Firmware : "—"));
                    string serial = !string.IsNullOrWhiteSpace(rep.Serial) ? rep.Serial.Trim()
                        : (!string.IsNullOrWhiteSpace(pd.Serial) ? pd.Serial.Trim()
                        : (wmi != null ? wmi.Serial : "—"));
                    string pnpId = wmi != null ? wmi.PnpDeviceId : "";

                    // Deep low-level inspection: PCIe Gen/Lanes, 4K Alignment, Write Cache, OS TRIM, Sector Size
                    var deep = StorageDeepInspector.InspectPhysicalDrive(pd.Index, pnpId, model, isNvme, isSsd);
                    int rpm = pd.RotationRpm > 0 ? pd.RotationRpm : deep.RotationRpm;

                    string kind;
                    if (isNvme)
                    {
                        if (pd.Bus == DiskHealthLib.StorageBus.Usb)
                            kind = "USB NVMe SSD";
                        else
                            kind = deep.Pcie.Found ? ("NVMe SSD · " + deep.Pcie.FormattedCurrent) : "NVMe SSD";
                    }
                    else if (pd.Kind == DiskHealthLib.DriveKind.M2Sata || string.Equals(rep.Kind, "M2Sata", StringComparison.OrdinalIgnoreCase))
                    {
                        kind = "M.2 SATA SSD";
                    }
                    else if (pd.Bus == DiskHealthLib.StorageBus.Usb)
                    {
                        kind = isSsd ? "USB SSD" : (rpm > 0 ? ("USB HDD " + rpm + " RPM") : "USB Storage");
                    }
                    else if (isSsd)
                    {
                        kind = "SATA SSD";
                    }
                    else
                    {
                        kind = rpm > 0 ? ("HDD " + rpm + " RPM") : "HDD cơ học";
                    }

                    double totalGb = totalBytes > 0 ? Math.Round(totalBytes / 1073741824.0, 1) : 0;
                    bool hasVolFree = (volSum != null && volSum.SumTotalBytes > 0);
                    double freeGb = hasVolFree ? Math.Round(volSum.SumFreeBytes / 1073741824.0, 1) : 0;
                    double freePct = (totalGb > 0 && hasVolFree) ? Math.Min(100.0, Math.Round(freeGb * 100.0 / totalGb, 1)) : 0.0;
                    double usedGb = (totalGb > 0 && hasVolFree) ? Math.Max(0.0, Math.Round(totalGb - freeGb, 1)) : 0.0;
                    string capShort, capBadge, capStr;
                    FormatCommercialDiskCapacity(totalBytes, totalGb, out capShort, out capBadge, out capStr);

                    ulong hours = rep.PowerOnHours.HasValue && rep.PowerOnHours.Value > 0 ? (ulong)rep.PowerOnHours.Value : 0UL;
                    ulong cycles = rep.PowerCycles.HasValue && rep.PowerCycles.Value > 0 ? (ulong)rep.PowerCycles.Value : 0UL;
                    double writtenTb = rep.TbWritten.HasValue && rep.TbWritten.Value > 0 ? Math.Round(rep.TbWritten.Value, 2) : 0;
                    double readTb = rep.TbRead.HasValue && rep.TbRead.Value > 0 ? Math.Round(rep.TbRead.Value, 2) : 0;
                    int temp = rep.TempC.HasValue ? (int)Math.Round(rep.TempC.Value) : 0;
                    int warnTemp = isNvme ? 82 : (isSsd ? 70 : 55);
                    int critTemp = isNvme ? 85 : (isSsd ? 78 : 60);

                    int healthPct = hasSmart ? (int)Math.Round(rep.Health) : 100;
                    var smartRows = new List<object[]>();

                    ulong realloc = 0, pending = 0, uncorr = 0, crcErr = 0, cmdTimeout = 0, mediaErr = 0;
                    ulong nvmeWarnTempMin = 0, nvmeThrottleCount = 0, nvmeThrottleSec = 0;
                    ulong nvmeSpare = (ulong)(rep.AvailableSpare ?? 100);
                    ulong nvmeSpareThr = (ulong)(rep.AvailableSpareThreshold ?? 10);

                    if (rep.NvmeDetail != null)
                    {
                        var n = rep.NvmeDetail;
                        mediaErr = (ulong)DiskHealthLib.DiskService.ToLong(n.MediaErrors);
                        nvmeWarnTempMin = n.WarningTempMinutes;
                        nvmeThrottleCount = (ulong)n.ThermalT1Count + n.ThermalT2Count;
                        nvmeThrottleSec = (ulong)n.ThermalT1Seconds + n.ThermalT2Seconds;

                        BuildNvmeSmartRows(n, warnTemp, critTemp, vi, smartRows);
                    }
                    else if (rep.AtaAttrs != null && rep.AtaAttrs.Count > 0)
                    {
                        DiskHealthLib.Quirk quirk = DiskHealthLib.QuirkTable.Match(model);
                        foreach (var a in rep.AtaAttrs)
                        {
                            byte thr = a.Threshold;
                            byte ioctlThr;
                            if (thr == 0 && deep.AtaThresholds.TryGetValue(a.Id, out ioctlThr))
                                thr = ioctlThr;

                            if (a.Id == 5) realloc = (ulong)Math.Max(0L, a.Raw32);
                            else if (a.Id == 197) pending = (ulong)Math.Max(0L, a.Raw32);
                            else if (a.Id == 198) uncorr = (ulong)Math.Max(0L, a.Raw32);
                            else if (a.Id == 199) crcErr = (ulong)Math.Max(0L, a.Raw32);
                            else if (a.Id == 188) cmdTimeout = (ulong)Math.Max(0L, a.Raw16);

                            string attrName = TranslateAtaSmartName(a.Id, isSsd, quirk);
                            string rawDisp = FormatAtaSmartRaw(a, isSsd, quirk, vi);
                            string status = EvaluateAtaRowStatus(a, thr, isSsd, rep);

                            // 7-element structure for SATA/ATA: [HexID, Name, Current, Worst, Threshold, Decoded Raw, Status]
                            smartRows.Add(new object[]
                            {
                                a.Id.ToString("X2"),
                                attrName,
                                a.Current.ToString(),
                                a.Worst.ToString(),
                                thr.ToString(),
                                rawDisp,
                                status
                            });
                        }
                    }

                    if (temp > 0) newTemps.Add(temp);

                    // ===================== 6-PILLAR TRANSPARENT PERFORMANCE % ENGINE =====================
                    double perfScore = 100.0;
                    var perfReasons = new List<string>();

                    // Pillar 1: Bus Interface Negotiation (PCIe Gen/Lanes or SATA Generation from IDENTIFY Words 76/77)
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
                        ifaceStr = FormatDetectedBusAndSataGen(pd, isNvme);
                        if (isSsd && pd.SataCurGen == 2 && pd.SataMaxGen >= 3)
                        {
                            perfScore -= 20;
                            perfReasons.Add("⚠ Nghẽn cổng SATA II (3.0 Gb/s): SSD hỗ trợ SATA III nhưng cổng chỉ chạy ~270 MB/s (-20%)");
                        }
                        else if (isSsd && pd.SataCurGen == 1)
                        {
                            perfScore -= 30;
                            perfReasons.Add("⚠ Nghẽn cổng SATA I (1.5 Gb/s): Băng thông bị giới hạn ~135 MB/s (-30%)");
                        }
                        else
                        {
                            perfReasons.Add("✔ Giao tiếp chuẩn: " + ifaceStr);
                        }
                    }

                    // Pillar 2: Signal Integrity & CRC / Command Timeout Errors
                    if (crcErr > 0)
                    {
                        // Theo chuan HD Sentinel: UDMA CRC (0xC7) la bo dem lich su cap SATA khong reset -> chi canh bao, khong tru % Performance
                        perfReasons.Add("⚠ Lịch sử " + crcErr.ToString("N0", vi) + " lỗi tín hiệu cáp SATA (UDMA CRC 0xC7 · Chỉ cảnh báo)");
                    }
                    if (cmdTimeout > 20)
                    {
                        perfScore -= 5;
                        perfReasons.Add("⚠ Ghi nhận " + cmdTimeout.ToString("N0", vi) + " lần trễ lệnh giao tiếp (Command Timeout 0xBC) (-5%)");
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

                    // Pillar 4: Write-Back Cache & OS TRIM (Chi hien canh bao nhu HD Sentinel, khong tru % Performance)
                    bool vwc = deep.WriteCacheEnabled;
                    bool trimSup = pd.TrimSupported ?? isSsd;
                    if (!vwc)
                    {
                        perfReasons.Add("⚠ Bộ đệm ghi (Write-Back Cache) đang tắt (Chỉ cảnh báo)");
                    }
                    if (isSsd)
                    {
                        if (!trimSup || !deep.OsTrimEnabled)
                        {
                            perfReasons.Add("⚠ Lệnh TRIM dọn rác NAND chưa kích hoạt đầy đủ (Chỉ cảnh báo)");
                        }
                        else if (vwc)
                        {
                            perfReasons.Add("✔ Lệnh TRIM & Bộ đệm ghi tốc độ cao (Write-Back Cache) đều đang Bật");
                        }
                    }

                    // Pillar 5: Dynamic SLC Cache Free-Space Headroom on SSDs
                    if (isSsd && totalGb > 0 && hasVolFree)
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
                    var letters = volSum != null ? volSum.Letters : new List<string>();

                    // Usage rate & remaining life projection (powered by DiskHealthLib.LifeDaysLeftByWear)
                    double daysUsed = Math.Round(hours / 24.0, 1);
                    double dailyWriteGb = (writtenTb > 0 && daysUsed >= 0.5) ? Math.Round((writtenTb * 1000.0) / Math.Max(1.0, daysUsed), 1) : 0;
                    string lifeEstText = "Ổn định lâu dài";
                    if (!hasSmart)
                    {
                        lifeEstText = "Cần đọc SMART để dự phóng";
                    }
                    else if (rep.LifeDaysLeftByWear.HasValue && rep.LifeDaysLeftByWear.Value > 0)
                    {
                        double remDays = rep.LifeDaysLeftByWear.Value;
                        double remYears = remDays / 365.0;
                        lifeEstText = remYears >= 8.0 ? "> 8 năm (Theo tốc độ hao mòn thực tế)"
                                    : remYears >= 1.0 ? ("≈ " + remYears.ToString("F1", CultureInfo.InvariantCulture) + " năm (~" + Math.Round(remDays).ToString("N0", vi) + " ngày còn lại)")
                                    : ("≈ " + Math.Max(1, (int)Math.Round(remDays)) + " ngày (Nên lên kế hoạch sao lưu)");
                    }
                    else if (isSsd && healthPct <= 0)
                    {
                        lifeEstText = "Đã chạm ngưỡng hết tuổi thọ thiết kế!";
                    }
                    else if (isSsd && daysUsed >= 5 && healthPct >= 100)
                    {
                        lifeEstText = "> 8 năm (Chưa hao mòn % nào)";
                    }

                    string sectorFormat = deep.LogicalSectorBytes == 512 && deep.PhysicalSectorBytes == 4096
                        ? "512B logic / 4096B vật lý (512e)"
                        : (deep.LogicalSectorBytes == 4096 ? "4096B Native (4Kn)" : (deep.LogicalSectorBytes + "B Native (512n)"));

                    string trimText = isSsd
                        ? (trimSup ? (deep.OsTrimEnabled ? "Hỗ trợ · Windows đang Bật TRIM" : "Ổ hỗ trợ · Windows đang Tắt TRIM!") : "Không báo cáo")
                        : "Không áp dụng (HDD cơ)";

                    result.Add(new Dictionary<string, object>
                    {
                        { "idx", idx },
                        { "driveNum", pd.Index },
                        { "name", model },
                        { "kind", kind },
                        { "bus", pd.Bus.ToString() },
                        { "isNvme", isNvme },
                        { "isSsd", isSsd },
                        { "hasSmart", hasSmart },
                        { "health", healthPct },
                        { "healthSource", hasSmart ? (rep.HealthSource ?? "") : "" },
                        { "healthConfidence", hasSmart ? (rep.HealthConfidence ?? "") : "" },
                        { "healthConfLabel", hasSmart ? FormatConfidenceLabel(rep.HealthConfidence) : "Chưa đọc được SMART" },
                        { "dataSource", rep.DataSource ?? "native" },
                        { "smartError", rep.Error ?? "" },
                        { "diagnostics", rep.Diagnostics ?? "" },
                        { "perf", perfPct },
                        { "perfReasons", perfReasons },
                        { "temp", temp },
                        { "tempLimits", "Cảnh báo " + warnTemp + "°C · Tới hạn " + critTemp + "°C" },
                        { "hours", hours },
                        { "days", daysUsed },
                        { "cycles", cycles },
                        { "writtenTb", writtenTb },
                        { "tbwApprox", rep.TbwApprox },
                        { "readTb", readTb },
                        { "dailyWriteGb", dailyWriteGb },
                        { "lifeDaysLeft", rep.LifeDaysLeftByWear ?? 0.0 },
                        { "lifeEst", lifeEstText },
                        { "iface", ifaceStr },
                        { "cap", capStr },
                        { "capShort", capShort },
                        { "capBadge", capBadge },
                        { "totalGb", totalGb },
                        { "usedGb", usedGb },
                        { "freeGb", freeGb },
                        { "freePct", freePct },
                        { "sectorInfo", sectorFormat },
                        { "alignInfo", deep.Is4KAligned ? ("Chuẩn 4K (" + (deep.FirstPartitionOffsetBytes / 1024) + " KB · " + deep.PartitionStyle + ")") : ("Lệch 4K! (" + deep.PartitionStyle + ")") },
                        { "cacheInfo", vwc ? "Đã bật (Write-Back Cache)" : "Đang tắt" },
                        { "rpmInfo", isSsd ? "NAND Flash (Không cơ học)" : (rpm > 0 ? (rpm + " vòng/phút (RPM)") : "HDD Từ tính") },
                        { "trim", trimText },
                        { "fw", string.IsNullOrWhiteSpace(fw) ? "—" : fw },
                        { "serial", string.IsNullOrWhiteSpace(serial) ? "—" : serial },
                        { "letters", letters.Count > 0 ? string.Join(", ", letters) : ("Disk " + pd.Index) },
                        { "benchLetter", letters.Count > 0 ? letters[0] : "" },
                        { "realloc", realloc + pending + uncorr + mediaErr },
                        { "nvmeCritWarn", rep.CriticalWarning ?? -1 },
                        { "nvmeSpare", (int)nvmeSpare },
                        { "nvmeSpareThr", (int)nvmeSpareThr },
                        { "nvmePctUsed", rep.PercentUsed ?? -1 },
                        { "nvmeMediaErr", rep.MediaErrors ?? 0L },
                        { "nvmeUnsafeShut", rep.UnsafeShutdowns ?? 0L },
                        { "smart", smartRows }
                    });
                    idx++;
                }

                // Prioritize the OS drive (C:) as disk #1 (idx = 0) for Overview, Burn-In & Inspection Report, keeping physical driveNum intact
                result.Sort((a, b) =>
                {
                    string la = Convert.ToString(a["letters"] ?? "");
                    string lb = Convert.ToString(b["letters"] ?? "");
                    bool aOs = la.IndexOf("C:", StringComparison.OrdinalIgnoreCase) >= 0;
                    bool bOs = lb.IndexOf("C:", StringComparison.OrdinalIgnoreCase) >= 0;
                    if (aOs != bOs) return aOs ? -1 : 1;
                    return Convert.ToInt32(a["driveNum"]).CompareTo(Convert.ToInt32(b["driveNum"]));
                });
                for (int i = 0; i < result.Count; i++)
                    result[i]["idx"] = i;

                lock (_lock)
                {
                    _diskTemps.Clear();
                    _diskTemps.AddRange(newTemps);
                }

                if (result.Count > 0)
                    return result;
            }
            catch { }

            return result;
        }

        private static readonly int[] CommercialDiskTiersGb = new[]
        {
            8, 16, 32, 60, 64, 80, 120, 128, 160, 180, 240, 250, 256, 320, 400, 480, 500, 512,
            640, 750, 800, 960, 1000, 1024, 1500, 1920, 2000, 2048, 3000, 3840, 4000, 4096,
            6000, 8000, 10000, 12000, 14000, 16000, 18000, 20000
        };

        private static void FormatCommercialDiskCapacity(long totalBytes, double binaryGiB, out string capShort, out string capBadge, out string capDetail)
        {
            if (totalBytes <= 0 || binaryGiB <= 0)
            {
                capShort = "—";
                capBadge = "—";
                capDetail = "—";
                return;
            }

            double decGb = totalBytes / 1000000000.0;
            int bestTier = 0;
            double bestRel = 0.035;
            for (int i = 0; i < CommercialDiskTiersGb.Length; i++)
            {
                int t = CommercialDiskTiersGb[i];
                double rel = Math.Abs(decGb - t) / t;
                if (rel <= bestRel)
                {
                    bestRel = rel;
                    bestTier = t;
                }
            }

            int nominalGb = bestTier > 0 ? bestTier : Math.Max(1, (int)Math.Round(decGb));
            string realStr = binaryGiB.ToString("0.0", CultureInfo.InvariantCulture) + " GB thực";

            if (nominalGb >= 1000)
            {
                string tbText;
                if (nominalGb % 1024 == 0)
                    tbText = (nominalGb / 1024) + " TB";
                else if (nominalGb % 1000 == 0)
                    tbText = (nominalGb / 1000) + " TB";
                else
                    tbText = Math.Round(nominalGb / 1000.0, 2).ToString(CultureInfo.InvariantCulture) + " TB";

                capShort = tbText;
                capBadge = tbText + " (" + nominalGb + " GB)";
                capDetail = tbText + " · " + nominalGb + " GB (" + realStr + ")";
            }
            else
            {
                capShort = nominalGb + " GB";
                capBadge = capShort;
                capDetail = capShort + " (" + realStr + ")";
            }
        }

        private static string FormatDetectedBusAndSataGen(DiskHealthLib.PhysicalDriveInfo pd, bool isNvme)
        {
            if (isNvme)
                return pd.Bus == DiskHealthLib.StorageBus.Usb ? "USB Bridge -> NVMe" : "NVMe PCIe";

            if (pd.SataCurGen > 0 || pd.SataMaxGen > 0)
            {
                string cur = pd.SataCurGen == 3 ? "SATA III 6.0 Gb/s"
                           : pd.SataCurGen == 2 ? "SATA II 3.0 Gb/s"
                           : pd.SataCurGen == 1 ? "SATA I 1.5 Gb/s" : "";
                string max = pd.SataMaxGen == 3 ? "SATA III 6.0 Gb/s"
                           : pd.SataMaxGen == 2 ? "SATA II 3.0 Gb/s"
                           : pd.SataMaxGen == 1 ? "SATA I 1.5 Gb/s" : "";
                string prefix = pd.Bus == DiskHealthLib.StorageBus.Usb ? "USB Bridge · " : "";
                if (!string.IsNullOrEmpty(cur) && !string.IsNullOrEmpty(max))
                    return prefix + cur + " | Tối đa " + max;
                if (!string.IsNullOrEmpty(max))
                    return prefix + max;
                if (!string.IsNullOrEmpty(cur))
                    return prefix + cur;
            }

            switch (pd.Bus)
            {
                case DiskHealthLib.StorageBus.Sata:
                case DiskHealthLib.StorageBus.Ata: return "SATA / ATA";
                case DiskHealthLib.StorageBus.Usb: return "USB Bridge (SAT)";
                case DiskHealthLib.StorageBus.Raid: return "RAID / Intel VMD";
                case DiskHealthLib.StorageBus.Scsi: return "SCSI / HBA";
                case DiskHealthLib.StorageBus.Sas: return "SAS";
                default: return pd.Bus.ToString();
            }
        }

        private static string FormatBigIntVi(BigInteger v, CultureInfo vi)
        {
            if (v <= 0) return "0";
            if (v <= ulong.MaxValue) return ((ulong)v).ToString("N0", vi);
            return v.ToString();
        }

        private static string FormatNvmeDataUnits(BigInteger units, CultureInfo vi)
        {
            if (units <= 0) return "0 (0 GB)";
            double bytes = (double)units * 512000.0;
            double tb = bytes / 1e12;
            double gb = bytes / 1e9;
            string sz = tb >= 1.0 ? (tb.ToString("F2", vi) + " TB") : (gb.ToString("F1", vi) + " GB");
            return FormatBigIntVi(units, vi) + " (" + sz + ")";
        }

        private static void BuildNvmeSmartRows(DiskHealthLib.NvmeLog n, int warnTemp, int critTemp, CultureInfo vi, List<object[]> rows)
        {
            int idx = 1;
            Action<string, string, string, string> add = delegate(string origName, string val, string guide, string st)
            {
                rows.Add(new object[]
                {
                    (idx++).ToString("X2"),
                    TranslateNvmeSmartName(origName),
                    val,
                    guide,
                    st
                });
            };

            string cwDisp = n.CriticalWarning == 0 ? "0 (An toàn)" : string.Format("0x{0:X2}", n.CriticalWarning);
            add("Critical Warning", cwDisp, ExplainNvmeSmartSpec("Critical Warning", warnTemp, critTemp, (ulong)n.SpareThreshold),
                n.CriticalWarning != 0 ? "bad" : "good");

            string tDisp = n.TempC.HasValue ? (n.TempC.Value.ToString("0.#", vi) + " °C") : "—";
            string tSt = (n.TempC.HasValue && n.TempC.Value >= critTemp) ? "bad"
                       : (n.TempC.HasValue && n.TempC.Value >= warnTemp) ? "warn" : "good";
            add("Composite Temperature", tDisp, ExplainNvmeSmartSpec("Composite Temperature", warnTemp, critTemp, (ulong)n.SpareThreshold), tSt);

            string spSt = n.AvailableSpare < n.SpareThreshold ? "bad"
                        : (n.AvailableSpare <= n.SpareThreshold + 5 ? "warn" : "good");
            add("Available Spare", n.AvailableSpare + "%", ExplainNvmeSmartSpec("Available Spare", warnTemp, critTemp, (ulong)n.SpareThreshold), spSt);
            add("Available Spare Threshold", n.SpareThreshold + "%", ExplainNvmeSmartSpec("Available Spare Threshold", warnTemp, critTemp, (ulong)n.SpareThreshold), "good");

            string puSt = n.PercentUsed > 35 ? "bad" : (n.PercentUsed > 15 ? "warn" : "good");
            add("Percentage Used", n.PercentUsed + "%", ExplainNvmeSmartSpec("Percentage Used", warnTemp, critTemp, (ulong)n.SpareThreshold), puSt);

            add("Data Units Read", FormatNvmeDataUnits(n.DataUnitsRead, vi), ExplainNvmeSmartSpec("Data Units Read", warnTemp, critTemp, (ulong)n.SpareThreshold), "good");
            add("Data Units Written", FormatNvmeDataUnits(n.DataUnitsWritten, vi), ExplainNvmeSmartSpec("Data Units Written", warnTemp, critTemp, (ulong)n.SpareThreshold), "good");

            if (n.HostReadCommands > 0 || n.HostWriteCommands > 0)
            {
                add("Host Read Commands", FormatBigIntVi(n.HostReadCommands, vi), ExplainNvmeSmartSpec("Host Read Commands", warnTemp, critTemp, (ulong)n.SpareThreshold), "good");
                add("Host Write Commands", FormatBigIntVi(n.HostWriteCommands, vi), ExplainNvmeSmartSpec("Host Write Commands", warnTemp, critTemp, (ulong)n.SpareThreshold), "good");
            }
            if (n.ControllerBusyTime > 0)
                add("Controller Busy Time", FormatBigIntVi(n.ControllerBusyTime, vi) + " phút", ExplainNvmeSmartSpec("Controller Busy Time", warnTemp, critTemp, (ulong)n.SpareThreshold), "good");

            add("Power Cycles", FormatBigIntVi(n.PowerCycles, vi) + " lần", ExplainNvmeSmartSpec("Power Cycles", warnTemp, critTemp, (ulong)n.SpareThreshold), "good");

            long poh = DiskHealthLib.DiskService.ToLong(n.PowerOnHours);
            add("Power On Hours", FormatBigIntVi(n.PowerOnHours, vi) + " giờ (" + (poh / 24.0).ToString("F1", vi) + " ngày)",
                ExplainNvmeSmartSpec("Power On Hours", warnTemp, critTemp, (ulong)n.SpareThreshold), "good");

            add("Unsafe Shutdowns", FormatBigIntVi(n.UnsafeShutdowns, vi) + " lần", ExplainNvmeSmartSpec("Unsafe Shutdowns", warnTemp, critTemp, (ulong)n.SpareThreshold), "good");
            add("Media and Data Integrity Errors", FormatBigIntVi(n.MediaErrors, vi),
                ExplainNvmeSmartSpec("Media and Data Integrity Errors", warnTemp, critTemp, (ulong)n.SpareThreshold), n.MediaErrors > 0 ? "bad" : "good");
            add("Number of Error Information Log Entries", FormatBigIntVi(n.ErrorLogEntries, vi),
                ExplainNvmeSmartSpec("Number of Error Information Log Entries", warnTemp, critTemp, (ulong)n.SpareThreshold), "good");

            add("Warning Composite Temperature Time", n.WarningTempMinutes.ToString("N0", vi) + " phút",
                ExplainNvmeSmartSpec("Warning Composite Temperature Time", warnTemp, critTemp, (ulong)n.SpareThreshold), n.WarningTempMinutes > 0 ? "warn" : "good");
            add("Critical Composite Temperature Time", n.CriticalTempMinutes.ToString("N0", vi) + " phút",
                ExplainNvmeSmartSpec("Critical Composite Temperature Time", warnTemp, critTemp, (ulong)n.SpareThreshold), n.CriticalTempMinutes > 0 ? "bad" : "good");

            if (n.TempSensorsC != null)
            {
                for (int s = 0; s < n.TempSensorsC.Length; s++)
                {
                    if (n.TempSensorsC[s].HasValue)
                    {
                        string sName = "Temperature Sensor " + (s + 1);
                        add(sName, n.TempSensorsC[s].Value.ToString("0.#", vi) + " °C", "Cảm biến nhiệt độ phụ trên bo mạch NVMe (ASIC / NAND)", "good");
                    }
                }
            }

            if (n.ThermalT1Count > 0 || n.ThermalT1Seconds > 0)
            {
                add("Thermal Management Temperature 1 Transition Count", n.ThermalT1Count.ToString("N0", vi) + " lần",
                    ExplainNvmeSmartSpec("Thermal Management Temperature 1 Transition Count", warnTemp, critTemp, (ulong)n.SpareThreshold), n.ThermalT1Count > 20 ? "warn" : "good");
                add("Total Time For Thermal Management Temperature 1", n.ThermalT1Seconds.ToString("N0", vi) + " giây",
                    ExplainNvmeSmartSpec("Total Time For Thermal Management Temperature 1", warnTemp, critTemp, (ulong)n.SpareThreshold), "good");
            }
            if (n.ThermalT2Count > 0 || n.ThermalT2Seconds > 0)
            {
                add("Thermal Management Temperature 2 Transition Count", n.ThermalT2Count.ToString("N0", vi) + " lần",
                    ExplainNvmeSmartSpec("Thermal Management Temperature 2 Transition Count", warnTemp, critTemp, (ulong)n.SpareThreshold), n.ThermalT2Count > 5 ? "warn" : "good");
                add("Total Time For Thermal Management Temperature 2", n.ThermalT2Seconds.ToString("N0", vi) + " giây",
                    ExplainNvmeSmartSpec("Total Time For Thermal Management Temperature 2", warnTemp, critTemp, (ulong)n.SpareThreshold), "good");
            }
        }

        private static string EvaluateAtaRowStatus(DiskHealthLib.AtaAttr a, byte thr, bool isSsd, DiskHealthLib.DiskReport rep)
        {
            long cnt = a.Id == 188 ? a.Raw16 : a.Raw32;
            if (DiskHealthLib.HealthCalc.IsErrorAttr(a.Id) && thr > 0 && (a.Current > 0 || a.Worst == 0))
            {
                if (a.Worst < thr) return "bad";
                if (a.Worst == thr && a.Worst < 100) return "warn";
            }

            switch (a.Id)
            {
                case 5:   return cnt > 50 ? "bad" : (cnt > 0 ? "warn" : "good");
                case 196: return cnt > 0 ? "warn" : "good";
                case 197: return cnt > 10 ? "bad" : (cnt > 0 ? "warn" : "good");
                case 198: return cnt > 0 ? "bad" : "good";
                case 184:
                case 187: return cnt > 20 ? "bad" : (cnt > 0 ? "warn" : "good");
                case 188: return cnt > 20 ? "warn" : "good";
                case 199: return cnt >= 15 ? "warn" : "good";
                case 10:  return cnt > 0 ? "warn" : "good";
            }

            if (isSsd && rep != null && !string.IsNullOrEmpty(rep.HealthSource) && rep.HealthSource.StartsWith("#" + a.Id + " "))
            {
                if (rep.Health < 60) return "bad";
                if (rep.Health < 80) return "warn";
            }
            return "good";
        }

        private static string TranslateNvmeSmartName(string origName)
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

        private static string TranslateAtaSmartName(byte id, bool isSsd, DiskHealthLib.Quirk quirk)
        {
            if (quirk != null)
            {
                if (quirk.WearRules != null)
                {
                    var wr = quirk.WearRules.FirstOrDefault(r => r.AttrId == id);
                    if (wr != null && !string.IsNullOrEmpty(wr.Name))
                        return wr.Name + " (Tuổi thọ NAND theo chuẩn Model)";
                }
                if (quirk.Written != null && quirk.Written.AttrId == id && !string.IsNullOrEmpty(quirk.Written.Name))
                    return quirk.Written.Name + " (Tổng dữ liệu đã ghi TBW)";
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
                case 0xA9: return "Remaining Lifetime Percentage (Tuổi thọ NAND còn lại)";
                case 0xAD: return "Wear Leveling / Erase Count (Số chu kỳ xóa/ghi NAND)";
                case 0xAE:
                case 0xAF:
                case 0xC0:
                case 0xEB: return "Unsafe Shutdown / POR Recovery (Tắt nguồn đột ngột)";
                case 0xB1: return "Wear Leveling Count (Độ đồng đều / Tuổi thọ P/E)";
                case 0xB3: return "Used Reserved Block Count (Khối dự phòng đã dùng)";
                case 0xB5: return "Program Fail Count (Số lỗi ghi trang NAND)";
                case 0xB6: return "Erase Fail Count (Số lỗi xóa khối NAND)";
                case 0xB7: return "Runtime Bad Block (Khối lỗi phát sinh khi chạy)";
                case 0xB8: return "End-to-End Error (Lỗi toàn vẹn bộ đệm đường truyền)";
                case 0xBB: return "Reported Uncorrectable Errors (Lỗi ECC không thể sửa)";
                case 0xBC: return "Command Timeout (Quá hạn lệnh giao tiếp)";
                case 0xBE:
                case 0xC2: return "Temperature (Nhiệt độ ổ cứng)";
                case 0xBF: return "G-Sense Error Rate (Cảm biến chấn động / va đập)";
                case 0xC1: return "Load/Unload Cycle Count (Chu kỳ gác đầu từ)";
                case 0xC3: return "Hardware ECC Recovered (Sửa lỗi ECC phần cứng)";
                case 0xC4: return "Reallocation Event Count (Sự kiện chuyển dời Sector lỗi)";
                case 0xC5: return "Current Pending Sector Count (Sector yếu chờ xử lý)";
                case 0xC6: return "Uncorrectable Sector Count (Sector hỏng không thể khôi phục)";
                case 0xC7: return "UltraDMA CRC Error Count (Lỗi nhiễu cáp / tín hiệu SATA)";
                case 0xCA: return "Percent Lifetime Used (Phần trăm tuổi thọ đã dùng)";
                case 0xD1: return "Remaining Drive Life (Tuổi thọ ổ SSD còn lại)";
                case 0xE6: return "Media Wearout / Life Protection (Bảo vệ tuổi thọ NAND)";
                case 0xE7: return isSsd ? "SSD Life Left (Tuổi thọ SSD còn lại)" : "Temperature / Drive Status (Nhiệt độ phụ #231)";
                case 0xE8: return "Available Reserved Space (Không gian dự phòng còn lại)";
                case 0xE9: return "Media Wearout Indicator (Chỉ số hao mòn NAND)";
                case 0xF0: return "Head Flying Hours (Số giờ bay đầu từ)";
                case 0xF1: return "Total Host Writes (Tổng dữ liệu đã ghi)";
                case 0xF2: return "Total Host Reads (Tổng dữ liệu đã đọc)";
                case 0xF5: return "Remaining Drive Life (Tuổi thọ SSD còn lại)";
                case 0xF6: return "Total LBAs Written (Tổng số LBA đã ghi)";
                case 0xF7: return "Host Program Page Count (Số trang NAND máy chủ ghi)";
                case 0xF8: return "FTL Program Page Count (Số trang NAND FTL ghi nền)";
                default: return "Thuộc tính SMART #" + id + " (0x" + id.ToString("X2") + ")";
            }
        }

        private static string FormatAtaSmartRaw(DiskHealthLib.AtaAttr a, bool isSsd, DiskHealthLib.Quirk quirk, CultureInfo vi)
        {
            if (a.Id == 194 || a.Id == 190)
            {
                double? tc = DiskHealthLib.DiskService.AtaTemp(new List<DiskHealthLib.AtaAttr> { a });
                if (tc.HasValue) return tc.Value.ToString("0.#", vi) + " °C";
            }
            if (a.Id == 0x09 || a.Id == 0xF0)
            {
                long hrs = a.Raw48 & 0xFFFFFFL;
                return hrs.ToString("N0", vi) + " giờ";
            }
            if (quirk != null && quirk.Written != null && quirk.Written.AttrId == a.Id && quirk.Written.BytesPerUnit > 0)
            {
                double bytes = a.Raw48 * quirk.Written.BytesPerUnit;
                double tb = bytes / 1e12;
                double gb = bytes / 1e9;
                if (tb >= 1.0) return a.Raw48.ToString("N0", vi) + " (" + tb.ToString("F2", vi) + " TB)";
                if (gb >= 0.5) return a.Raw48.ToString("N0", vi) + " (" + gb.ToString("F1", vi) + " GB)";
            }
            if (quirk != null && quirk.WearRules != null)
            {
                var wr = quirk.WearRules.FirstOrDefault(r => r.AttrId == a.Id);
                if (wr != null && wr.Mode == DiskHealthLib.WearMode.RawUsedPercent)
                    return a.Raw16.ToString("N0", vi) + "% đã dùng (Còn " + Math.Max(0, 100 - a.Raw16) + "%)";
                if (wr != null && wr.Mode == DiskHealthLib.WearMode.RawRemainingPercent)
                    return a.Raw16.ToString("N0", vi) + "% còn lại";
            }
            if (a.Id == 188)
                return a.Raw16.ToString("N0", vi);
            if (a.Id == 0x0C || a.Id == 0x04 || a.Id == 0x05 || a.Id == 0xC4 || a.Id == 0xC5 || a.Id == 0xC6 || a.Id == 0xC7 || a.Id == 184 || a.Id == 187 || a.Id == 10)
                return a.Raw32.ToString("N0", vi);
            return a.Raw48.ToString("N0", vi);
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

        private static Dictionary<string, object> BuildBatteryUnitDict(BatteryDetail b)
        {
            return new Dictionary<string, object>
            {
                { "index", b.Index > 0 ? b.Index : 1 },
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

        private static Dictionary<string, object> BuildBatteryDict(BatteryDetail b)
        {
            var dict = BuildBatteryUnitDict(b);
            var unitList = new List<Dictionary<string, object>>();
            if (b.Units != null && b.Units.Count > 0)
            {
                foreach (var u in b.Units)
                    unitList.Add(BuildBatteryUnitDict(u));
            }
            else if (b.HasBattery)
            {
                unitList.Add(BuildBatteryUnitDict(b));
            }
            dict["count"] = unitList.Count;
            dict["units"] = unitList;
            return dict;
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
                    bool hasSm = !d.ContainsKey("hasSmart") || Convert.ToBoolean(d["hasSmart"]);
                    if (!hasSm) continue;
                    int h = Convert.ToInt32(d["health"]);
                    ulong badSec = Convert.ToUInt64(d["realloc"]);
                    if (h < 80 || badSec > 0)
                    {
                        string hSrc = d.ContainsKey("healthSource") ? Convert.ToString(d["healthSource"] ?? "") : "";
                        alerts.Add(new Dictionary<string, object>
                        {
                            { "level", h < 60 ? "bad" : "warn" },
                            { "title", "Ổ " + d["name"] + " sức khỏe " + h + "%" + (badSec > 0 ? (" (" + badSec + " lỗi bề mặt/NAND)") : "") },
                            { "desc", (!string.IsNullOrEmpty(hSrc) ? ("Căn cứ: " + hSrc + " · ") : "") + "Nên sao lưu dữ liệu quan trọng và kiểm tra chi tiết bảng SMART." },
                            { "act", "specgo" },
                            { "arg", "storage" },
                            { "btn", "Xem SMART" }
                        });
                    }
                }
            }

            // Battery wear alert (supports dual/multi-battery laptops like ThinkPad Power Bridge)
            if (bat.HasBattery)
            {
                if (bat.Units != null && bat.Units.Count > 1)
                {
                    foreach (var u in bat.Units)
                    {
                        if (u.HealthPct > 0 && u.HealthPct < 80)
                        {
                            string uLabel = "Pin #" + u.Index + (!string.IsNullOrWhiteSpace(u.DeviceName) && u.DeviceName != "—" ? (" (" + u.DeviceName + ")") : "");
                            alerts.Add(new Dictionary<string, object>
                            {
                                { "level", u.HealthPct < 60 ? "bad" : "warn" },
                                { "title", uLabel + " còn " + u.HealthPct.ToString("0.0") + "% dung lượng thiết kế (chai " + (100 - u.HealthPct).ToString("0.0") + "%)" },
                                { "desc", u.FullChargeCapacityMwh.ToString("N0") + " / " + u.DesignCapacityMwh.ToString("N0") + " mWh · " + (u.CycleCount > 0 ? (u.CycleCount + " chu kỳ sạc.") : "Không báo số chu kỳ.") },
                                { "act", "specgo" },
                                { "arg", "battery" },
                                { "btn", "Xem Pin" }
                            });
                        }
                    }
                }
                else if (bat.HealthPct > 0 && bat.HealthPct < 80)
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

                // 3. LibreHardwareMonitor Sensors (CPU Temp/Power, GPU Temp/Clock/Load/Power/VRAM/Fan, Storage Temps, Motherboard/SuperIO/EC Temps & Fans)
                double cpuTemp = 0, cpuPower = 0, cpuGraphicsTemp = 0;
                int bestCpuTempTier = 0;
                bool hasRealCpuTemp = false;
                double directCpuTemp = 0;
                double boardCpuTemp = 0, boardSysTemp = 0, ecGpuTemp = 0;

                bool foundDiscreteGpu = false;
                double dGpuLoad = 0, dGpuTemp = 0, dGpuHotSpot = 0, dGpuClock = 0, dGpuMemClock = 0, dGpuPower = 0, dVramUsedGb = 0, dGpuVolt = 0;
                double iGpuLoad = 0, iGpuTemp = 0, iGpuHotSpot = 0, iGpuClock = 0, iGpuMemClock = 0, iGpuPower = 0, iVramUsedGb = 0, iGpuVolt = 0;

                double fan1 = 0, fan2 = 0;
                var fansList = new List<Dictionary<string, object>>();
                string fanSource = "";
                double v12 = 0, v5 = 0, v33 = 0, vcore = 0;
                var diskTempList = new List<double>();
                double maxDiskTemp = 0;

                Action<IHardware> updateTree = null;
                updateTree = (node) =>
                {
                    if (node == null) return;
                    try { node.Update(); } catch { }
                    var subs = node.SubHardware;
                    if (subs != null)
                    {
                        for (int si = 0; si < subs.Length; si++) updateTree(subs[si]);
                    }
                };

                Action<IHardware, List<ISensor>> collectSensors = null;
                collectSensors = (node, acc) =>
                {
                    if (node == null) return;
                    var sens = node.Sensors;
                    if (sens != null)
                    {
                        for (int si = 0; si < sens.Length; si++) acc.Add(sens[si]);
                    }
                    var subs = node.SubHardware;
                    if (subs != null)
                    {
                        for (int si = 0; si < subs.Length; si++) collectSensors(subs[si], acc);
                    }
                };

                lock (_lhmLock)
                {
                    if (_computer != null)
                    {
                        var allSensors = new List<ISensor>(64);
                        foreach (var hw in _computer.Hardware)
                        {
                            updateTree(hw);
                            allSensors.Clear();
                            collectSensors(hw, allSensors);

                            if (hw.HardwareType == HardwareType.Cpu)
                            {
                                double lhmCpuLoad = 0;
                                foreach (var s in allSensors)
                                {
                                    if (!s.Value.HasValue) continue;
                                    float v = s.Value.Value;
                                    string sn = s.Name ?? "";
                                    if (s.SensorType == SensorType.Temperature && v > 1f && v < 130f)
                                    {
                                        // CRITICAL: Exclude "Distance to TjMax" sensors (which report 100 - temp and invert readings!)
                                        if (sn.IndexOf("Distance", StringComparison.OrdinalIgnoreCase) >= 0) continue;

                                        if (sn.IndexOf("Graphics", StringComparison.OrdinalIgnoreCase) >= 0)
                                        {
                                            if (v > cpuGraphicsTemp) cpuGraphicsTemp = v;
                                            continue;
                                        }

                                        int tier = 1;
                                        if (sn.IndexOf("Package", StringComparison.OrdinalIgnoreCase) >= 0 ||
                                            sn.IndexOf("Tctl", StringComparison.OrdinalIgnoreCase) >= 0 ||
                                            sn.IndexOf("Tdie", StringComparison.OrdinalIgnoreCase) >= 0 ||
                                            sn.IndexOf("Core Max", StringComparison.OrdinalIgnoreCase) >= 0)
                                        {
                                            tier = 3;
                                        }
                                        else if (sn.IndexOf("CCDs", StringComparison.OrdinalIgnoreCase) >= 0 ||
                                                 sn.IndexOf("Average", StringComparison.OrdinalIgnoreCase) >= 0 ||
                                                 sn.IndexOf("CCD1", StringComparison.OrdinalIgnoreCase) >= 0 ||
                                                 sn.IndexOf("CCD2", StringComparison.OrdinalIgnoreCase) >= 0)
                                        {
                                            tier = 2;
                                        }

                                        if (tier > bestCpuTempTier || (tier == bestCpuTempTier && v > cpuTemp))
                                        {
                                            bestCpuTempTier = tier;
                                            cpuTemp = v;
                                            directCpuTemp = v;
                                            hasRealCpuTemp = true;
                                        }
                                    }
                                    else if (s.SensorType == SensorType.Power && v > 0f && v < 500f)
                                    {
                                        if (sn.IndexOf("Package", StringComparison.OrdinalIgnoreCase) >= 0 ||
                                            sn.IndexOf("Total", StringComparison.OrdinalIgnoreCase) >= 0 ||
                                            sn.IndexOf("Cores", StringComparison.OrdinalIgnoreCase) >= 0 && cpuPower == 0 ||
                                            cpuPower == 0)
                                        {
                                            if (sn.IndexOf("Package", StringComparison.OrdinalIgnoreCase) >= 0 || sn.IndexOf("Total", StringComparison.OrdinalIgnoreCase) >= 0 || v > cpuPower)
                                                cpuPower = v;
                                        }
                                    }
                                    else if (s.SensorType == SensorType.Load && sn.IndexOf("Total", StringComparison.OrdinalIgnoreCase) >= 0)
                                    {
                                        lhmCpuLoad = v;
                                    }
                                }
                                if (!hasRealCpuTemp && cpuGraphicsTemp > 1f)
                                {
                                    cpuTemp = cpuGraphicsTemp;
                                    hasRealCpuTemp = true;
                                }
                                if (totalCpuLoad <= 0.1 && lhmCpuLoad > 0) totalCpuLoad = lhmCpuLoad;
                            }
                            else if (hw.HardwareType == HardwareType.GpuNvidia || hw.HardwareType == HardwareType.GpuAmd || hw.HardwareType == HardwareType.GpuIntel)
                            {
                                string hn = hw.Name ?? "";
                                bool isDiscrete = hw.HardwareType == HardwareType.GpuNvidia ||
                                                  (hw.HardwareType == HardwareType.GpuAmd && (
                                                      hn.IndexOf("RX ", StringComparison.OrdinalIgnoreCase) >= 0 ||
                                                      hn.IndexOf("Radeon Pro", StringComparison.OrdinalIgnoreCase) >= 0 ||
                                                      hn.IndexOf("Radeon R9", StringComparison.OrdinalIgnoreCase) >= 0 ||
                                                      hn.IndexOf("Radeon R7", StringComparison.OrdinalIgnoreCase) >= 0 ||
                                                      hn.IndexOf("Radeon HD", StringComparison.OrdinalIgnoreCase) >= 0 ||
                                                      hn.IndexOf("Radeon VII", StringComparison.OrdinalIgnoreCase) >= 0 ||
                                                      hn.IndexOf("Vega 56", StringComparison.OrdinalIgnoreCase) >= 0 ||
                                                      hn.IndexOf("Vega 64", StringComparison.OrdinalIgnoreCase) >= 0)) ||
                                                  (hw.HardwareType == HardwareType.GpuIntel && (
                                                      hn.IndexOf("Arc A", StringComparison.OrdinalIgnoreCase) >= 0 ||
                                                      hn.IndexOf("Arc B", StringComparison.OrdinalIgnoreCase) >= 0));
                                if (isDiscrete) foundDiscreteGpu = true;

                                foreach (var s in allSensors)
                                {
                                    if (!s.Value.HasValue) continue;
                                    float v = s.Value.Value;
                                    string sn = s.Name ?? "";

                                    if (s.SensorType == SensorType.Temperature && v > 1f && v < 130f)
                                    {
                                        if (sn.IndexOf("Hot Spot", StringComparison.OrdinalIgnoreCase) >= 0 || sn.IndexOf("HotSpot", StringComparison.OrdinalIgnoreCase) >= 0)
                                        {
                                            if (isDiscrete) { if (v > dGpuHotSpot) dGpuHotSpot = v; }
                                            else { if (v > iGpuHotSpot) iGpuHotSpot = v; }
                                        }
                                        else if (sn.IndexOf("Core", StringComparison.OrdinalIgnoreCase) >= 0 ||
                                                 sn.IndexOf("Edge", StringComparison.OrdinalIgnoreCase) >= 0 ||
                                                 sn.IndexOf("GPU", StringComparison.OrdinalIgnoreCase) >= 0 ||
                                                 sn.IndexOf("SoC", StringComparison.OrdinalIgnoreCase) >= 0 ||
                                                 sn.IndexOf("VR", StringComparison.OrdinalIgnoreCase) >= 0)
                                        {
                                            if (isDiscrete)
                                            {
                                                if (sn.IndexOf("Core", StringComparison.OrdinalIgnoreCase) >= 0 || sn.IndexOf("Edge", StringComparison.OrdinalIgnoreCase) >= 0 || dGpuTemp == 0)
                                                    dGpuTemp = v;
                                            }
                                            else
                                            {
                                                if (sn.IndexOf("Core", StringComparison.OrdinalIgnoreCase) >= 0 || sn.IndexOf("Edge", StringComparison.OrdinalIgnoreCase) >= 0 || iGpuTemp == 0)
                                                    iGpuTemp = v;
                                            }
                                        }
                                        else
                                        {
                                            if (isDiscrete && dGpuTemp == 0) dGpuTemp = v;
                                            else if (!isDiscrete && iGpuTemp == 0) iGpuTemp = v;
                                        }
                                    }
                                    else if (s.SensorType == SensorType.Clock && v > 0f)
                                    {
                                        if (sn.IndexOf("Core", StringComparison.OrdinalIgnoreCase) >= 0)
                                        {
                                            if (isDiscrete) dGpuClock = v; else if (iGpuClock == 0) iGpuClock = v;
                                        }
                                        else if (sn.IndexOf("Memory", StringComparison.OrdinalIgnoreCase) >= 0)
                                        {
                                            if (isDiscrete) dGpuMemClock = v; else if (iGpuMemClock == 0) iGpuMemClock = v;
                                        }
                                    }
                                    else if (s.SensorType == SensorType.Load && v >= 0f)
                                    {
                                        if (sn == "GPU Core" || sn.IndexOf("D3D 3D", StringComparison.OrdinalIgnoreCase) >= 0)
                                        {
                                            if (isDiscrete) { if (sn == "GPU Core" || dGpuLoad == 0) dGpuLoad = v; }
                                            else { if (sn == "GPU Core" || iGpuLoad == 0) iGpuLoad = v; }
                                        }
                                    }
                                    else if (s.SensorType == SensorType.Power && v > 0f && v < 1000f)
                                    {
                                        if (isDiscrete) { if (v > dGpuPower) dGpuPower = v; }
                                        else { if (v > iGpuPower) iGpuPower = v; }
                                    }
                                    else if (s.SensorType == SensorType.SmallData && v > 0f)
                                    {
                                        if (sn.IndexOf("GPU Memory Used", StringComparison.OrdinalIgnoreCase) >= 0 ||
                                            sn.IndexOf("D3D Dedicated Memory Used", StringComparison.OrdinalIgnoreCase) >= 0 ||
                                            sn.IndexOf("D3D Shared Memory Used", StringComparison.OrdinalIgnoreCase) >= 0)
                                        {
                                            double gb = Math.Round(v / 1024.0, 2);
                                            if (isDiscrete) { if (sn.IndexOf("Shared", StringComparison.OrdinalIgnoreCase) < 0 || dVramUsedGb == 0) dVramUsedGb = gb; }
                                            else { if (iVramUsedGb == 0) iVramUsedGb = gb; }
                                        }
                                    }
                                    else if (s.SensorType == SensorType.Fan && v > 0f && v < 20000f)
                                    {
                                        fansList.Add(new Dictionary<string, object> { { "name", "Quạt GPU" + (string.IsNullOrWhiteSpace(sn) ? "" : " (" + sn + ")") }, { "rpm", Math.Round(v, 0) } });
                                        if (string.IsNullOrEmpty(fanSource)) fanSource = "GPU Sensor";
                                        if (fan2 == 0) fan2 = v;
                                        else if (fan1 == 0) fan1 = v;
                                    }
                                    else if (s.SensorType == SensorType.Voltage && v > 0.1f && v < 3.0f)
                                    {
                                        if (isDiscrete && dGpuVolt == 0) dGpuVolt = Math.Round(v, 3);
                                        else if (!isDiscrete && iGpuVolt == 0) iGpuVolt = Math.Round(v, 3);
                                    }
                                }
                            }
                            else if (hw.HardwareType == HardwareType.Motherboard || hw.HardwareType == HardwareType.EmbeddedController || hw.HardwareType == HardwareType.Cooler)
                            {
                                string srcLbl = hw.HardwareType == HardwareType.EmbeddedController ? "Embedded Controller" : "EC / SuperIO";
                                foreach (var s in allSensors)
                                {
                                    if (!s.Value.HasValue) continue;
                                    float vv = s.Value.Value;
                                    string sn = s.Name ?? "";

                                    if (s.SensorType == SensorType.Fan && vv > 0f && vv < 20000f)
                                    {
                                        fansList.Add(new Dictionary<string, object> { { "name", string.IsNullOrWhiteSpace(sn) ? "Quạt hệ thống" : sn }, { "rpm", Math.Round(vv, 0) } });
                                        if (string.IsNullOrEmpty(fanSource)) fanSource = srcLbl;
                                        if (fan1 == 0) fan1 = vv;
                                        else if (fan2 == 0) fan2 = vv;
                                    }
                                    else if (s.SensorType == SensorType.Temperature && vv > 10f && vv < 118f && Math.Abs(vv - 127f) > 1f)
                                    {
                                        if (sn.IndexOf("GPU", StringComparison.OrdinalIgnoreCase) >= 0 || sn.IndexOf("VGA", StringComparison.OrdinalIgnoreCase) >= 0)
                                        {
                                            if (vv > ecGpuTemp) ecGpuTemp = vv;
                                        }
                                        else if (sn.IndexOf("CPU", StringComparison.OrdinalIgnoreCase) >= 0 ||
                                                 sn.IndexOf("CPUTIN", StringComparison.OrdinalIgnoreCase) >= 0 ||
                                                 sn.IndexOf("PECI", StringComparison.OrdinalIgnoreCase) >= 0 ||
                                                 sn.IndexOf("TSI", StringComparison.OrdinalIgnoreCase) >= 0 ||
                                                 sn.IndexOf("Socket", StringComparison.OrdinalIgnoreCase) >= 0 ||
                                                 sn.IndexOf("Processor", StringComparison.OrdinalIgnoreCase) >= 0 ||
                                                 sn.IndexOf("T_Sensor", StringComparison.OrdinalIgnoreCase) >= 0)
                                        {
                                            if (vv > boardCpuTemp) boardCpuTemp = vv;
                                        }
                                        else if (sn.IndexOf("Temperature #1", StringComparison.OrdinalIgnoreCase) >= 0 ||
                                                 sn.IndexOf("SYSTIN", StringComparison.OrdinalIgnoreCase) >= 0 ||
                                                 sn.IndexOf("System", StringComparison.OrdinalIgnoreCase) >= 0 ||
                                                 sn.IndexOf("Mainboard", StringComparison.OrdinalIgnoreCase) >= 0)
                                        {
                                            if (vv > 15f && vv < 105f && boardSysTemp == 0) boardSysTemp = vv;
                                        }
                                    }
                                    else if (s.SensorType == SensorType.Voltage && vv > 0.2f && vv < 16f)
                                    {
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
                            else if (hw.HardwareType == HardwareType.Storage)
                            {
                                foreach (var s in allSensors)
                                {
                                    if (s.SensorType == SensorType.Temperature && s.Value.HasValue && s.Value.Value > 0 && s.Value.Value < 120)
                                    {
                                        string sn = s.Name ?? "";
                                        if (sn.IndexOf("Warning", StringComparison.OrdinalIgnoreCase) >= 0 ||
                                            sn.IndexOf("Critical", StringComparison.OrdinalIgnoreCase) >= 0 ||
                                            sn.IndexOf("Limit", StringComparison.OrdinalIgnoreCase) >= 0) continue;
                                        double dt = Math.Round(s.Value.Value, 0);
                                        diskTempList.Add(dt);
                                        if (dt > maxDiskTemp) maxDiskTemp = dt;
                                        break;
                                    }
                                }
                            }
                        }
                    }
                }

                // Read non-blocking background Storage temperature sensors if ready
                if (Monitor.TryEnter(_storageLhmLock))
                {
                    try
                    {
                        if (_storageComputer != null)
                        {
                            foreach (var shw in _storageComputer.Hardware)
                            {
                                if (shw.HardwareType != HardwareType.Storage) continue;
                                try { shw.Update(); } catch { continue; }
                                foreach (var s in shw.Sensors)
                                {
                                    if (s.SensorType == SensorType.Temperature && s.Value.HasValue && s.Value.Value > 0 && s.Value.Value < 120)
                                    {
                                        string sn = s.Name ?? "";
                                        if (sn.IndexOf("Warning", StringComparison.OrdinalIgnoreCase) >= 0 ||
                                            sn.IndexOf("Critical", StringComparison.OrdinalIgnoreCase) >= 0 ||
                                            sn.IndexOf("Limit", StringComparison.OrdinalIgnoreCase) >= 0) continue;
                                        double dt = Math.Round(s.Value.Value, 0);
                                        diskTempList.Add(dt);
                                        if (dt > maxDiskTemp) maxDiskTemp = dt;
                                        break;
                                    }
                                }
                            }
                        }
                    }
                    finally { Monitor.Exit(_storageLhmLock); }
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

                // Multi-layer CPU temperature fallback chain:
                // 1) CPU MSR / Ryzen SMU -> 2) SuperIO / EC CPU sensor -> 3) OEM BIOS WMI / Direct ACPI / ThermalZone -> 4) SuperIO primary board channel
                if (!hasRealCpuTemp && boardCpuTemp > 10)
                {
                    cpuTemp = boardCpuTemp;
                    hasRealCpuTemp = true;
                }

                double fbGpuTemp = 0;
                if (!hasRealCpuTemp || (foundDiscreteGpu ? dGpuTemp <= 0 : iGpuTemp <= 0))
                {
                    double fbCpuTemp = ReadFallbackThermalCelsius(out fbGpuTemp);
                    if (!hasRealCpuTemp && fbCpuTemp > 10 && fbCpuTemp < 120)
                    {
                        cpuTemp = fbCpuTemp;
                        hasRealCpuTemp = true;
                    }
                }

                if (!hasRealCpuTemp && boardSysTemp > 15 && boardSysTemp < 105)
                {
                    cpuTemp = boardSysTemp;
                    hasRealCpuTemp = true;
                }

                // Resolve GPU telemetry (Discrete GPU preferred; clean fallback for Optimus D3cold sleep & Intel/AMD shared-die iGPUs)
                double gpuLoad, gpuTemp, gpuHotSpot, gpuClock, gpuMemClock, gpuPower, vramUsedGb, gpuVolt;
                if (foundDiscreteGpu)
                {
                    bool dAwake = dGpuTemp > 0 || dGpuHotSpot > 0 || dGpuClock > 0 || dGpuLoad > 0.5 || dGpuPower > 0.5;
                    gpuLoad = dAwake ? dGpuLoad : Math.Max(dGpuLoad, iGpuLoad);
                    gpuClock = dAwake ? dGpuClock : (dGpuClock > 0 ? dGpuClock : iGpuClock);
                    gpuMemClock = dGpuMemClock > 0 ? dGpuMemClock : iGpuMemClock;
                    gpuPower = dGpuPower > 0 ? dGpuPower : iGpuPower;
                    vramUsedGb = dVramUsedGb > 0 ? dVramUsedGb : iVramUsedGb;
                    gpuVolt = dGpuVolt > 0 ? dGpuVolt : iGpuVolt;
                    gpuHotSpot = dGpuHotSpot > 0 ? dGpuHotSpot : iGpuHotSpot;
                    gpuTemp = dGpuTemp > 0 ? dGpuTemp
                            : (dGpuHotSpot > 0 ? dGpuHotSpot
                            : (ecGpuTemp > 0 ? ecGpuTemp
                            : (fbGpuTemp > 0 ? fbGpuTemp
                            : (iGpuTemp > 0 ? iGpuTemp : (cpuGraphicsTemp > 0 ? cpuGraphicsTemp : 0)))));
                }
                else
                {
                    gpuLoad = iGpuLoad;
                    gpuClock = iGpuClock;
                    gpuMemClock = iGpuMemClock;
                    gpuPower = iGpuPower;
                    vramUsedGb = iVramUsedGb;
                    gpuVolt = iGpuVolt;
                    gpuHotSpot = iGpuHotSpot;
                    // On Intel UHD/Iris Xe & AMD Radeon APUs, iGPU shares the CPU package die when no separate GPU diode is exposed
                    gpuTemp = iGpuTemp > 0 ? iGpuTemp
                            : (cpuGraphicsTemp > 0 ? cpuGraphicsTemp
                            : (ecGpuTemp > 0 ? ecGpuTemp
                            : (fbGpuTemp > 0 ? fbGpuTemp
                            : (hasRealCpuTemp ? cpuTemp : 0))));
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

                CurrentDiskTemp = maxDiskTemp > 0 ? maxDiskTemp : GetFallbackMaxDiskTemp(diskTempList);
                BurnInReading = new ThermalReading(directCpuTemp > 0 ? directCpuTemp : boardCpuTemp,
                    foundDiscreteGpu ? (dGpuTemp > 0 ? dGpuTemp : ecGpuTemp) : Math.Max(iGpuTemp, cpuGraphicsTemp),
                    maxDiskTemp);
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
                    { "diskTemp", CurrentDiskTemp },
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

        private double GetFallbackMaxDiskTemp(List<double> diskTempList)
        {
            double best = 0;
            lock (_lock)
            {
                if (_diskTemps.Count > 0)
                {
                    if (diskTempList != null && diskTempList.Count == 0)
                    {
                        foreach (int t in _diskTemps) diskTempList.Add(t);
                    }
                    best = _diskTemps.Max();
                }
                else if (_cachedWmiStorageTemps.Count > 0 && diskTempList != null && diskTempList.Count == 0)
                {
                    diskTempList.AddRange(_cachedWmiStorageTemps);
                }
                if (_cachedWmiStorageTemp > best) best = _cachedWmiStorageTemp;
            }

            // Async refresh via MSFT_PhysicalDisk -> MSFT_StorageReliabilityCounter every 10s (works on Intel VMD / RST laptops & never blocks PollRealtime)
            if ((DateTime.UtcNow - _lastStorageTempPoll).TotalSeconds >= 10 && Interlocked.CompareExchange(ref _storageTempPolling, 1, 0) == 0)
            {
                _lastStorageTempPoll = DateTime.UtcNow;
                System.Threading.Tasks.Task.Run(() =>
                {
                    try
                    {
                        double wmiMax = 0;
                        var wmiList = new List<double>();
                        using (var s = new ManagementObjectSearcher(@"root\Microsoft\Windows\Storage", "SELECT * FROM MSFT_PhysicalDisk"))
                        {
                            foreach (ManagementObject pd in s.Get())
                            {
                                using (pd)
                                {
                                    foreach (ManagementObject rc in pd.GetRelated("MSFT_StorageReliabilityCounter"))
                                    {
                                        using (rc)
                                        {
                                            double t = LowLevelHardware.ToULong(rc["Temperature"]);
                                            if (t > 0 && t < 115)
                                            {
                                                wmiList.Add(t);
                                                if (t > wmiMax) wmiMax = t;
                                            }
                                        }
                                    }
                                }
                            }
                        }
                        if (wmiMax > 0)
                        {
                            lock (_lock)
                            {
                                _cachedWmiStorageTemp = wmiMax;
                                _cachedWmiStorageTemps = wmiList;
                            }
                        }
                    }
                    catch { }
                    finally { Interlocked.Exchange(ref _storageTempPolling, 0); }
                });
            }

            return best;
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

        private double ReadFallbackThermalCelsius(out double gpuTempOut)
        {
            gpuTempOut = _cachedFallbackGpuTemp;
            if (_thermalFallbackProvider == "none" && (DateTime.UtcNow - _lastThermalFallbackPoll).TotalSeconds < 15)
                return 0;
            if (_thermalFallbackProvider != null && (DateTime.UtcNow - _lastThermalFallbackPoll).TotalMilliseconds < 1500)
                return _cachedFallbackCpuTemp;

            _lastThermalFallbackPoll = DateTime.UtcNow;
            double cpuBest = 0;
            double gpuBest = 0;

            // 1. ASUS Laptop ATK WMI (ROG / TUF / Zephyrus / ZenBook / VivoBook: 0x00120094 = CPU °C, 0x00120097 = GPU °C)
            if (_thermalFallbackProvider == null || _thermalFallbackProvider == "asus")
            {
                try
                {
                    using (var s = new ManagementObjectSearcher(@"root\wmi", "SELECT * FROM AsusAtkWmi_WMNB"))
                    {
                        foreach (ManagementObject obj in s.Get())
                        {
                            using (obj)
                            {
                                uint[] ids = new uint[] { 0x00120094u, 0x00120097u };
                                for (int i = 0; i < ids.Length; i++)
                                {
                                    try
                                    {
                                        var inP = obj.GetMethodParameters("DSTS");
                                        inP["Device_ID"] = ids[i];
                                        var outP = obj.InvokeMethod("DSTS", inP, null);
                                        if (outP != null && outP["device_status"] != null)
                                        {
                                            uint raw = Convert.ToUInt32(outP["device_status"]) & 0xFFFFu;
                                            if (raw > 12 && raw < 120)
                                            {
                                                if (i == 0) cpuBest = raw;
                                                else gpuBest = raw;
                                            }
                                        }
                                    }
                                    catch { }
                                }
                                break;
                            }
                        }
                    }
                    if (cpuBest > 0 || gpuBest > 0)
                    {
                        _thermalFallbackProvider = "asus";
                        _cachedFallbackCpuTemp = cpuBest;
                        _cachedFallbackGpuTemp = gpuBest;
                        gpuTempOut = gpuBest;
                        return cpuBest;
                    }
                }
                catch { }
            }

            // 2. HP InstrumentedBIOS Numeric Sensor (Omen / Victus / EliteBook / ProBook / ZBook)
            if (_thermalFallbackProvider == null || _thermalFallbackProvider == "hp")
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
                                double val = 0;
                                if (obj["CurrentReading"] != null) double.TryParse(obj["CurrentReading"].ToString(), out val);
                                if (val <= 10 || val >= 120) continue;
                                if ((n.IndexOf("CPU", StringComparison.OrdinalIgnoreCase) >= 0 || n.IndexOf("Processor", StringComparison.OrdinalIgnoreCase) >= 0) && val > cpuBest)
                                    cpuBest = val;
                                else if ((n.IndexOf("GPU", StringComparison.OrdinalIgnoreCase) >= 0 || n.IndexOf("Graphics", StringComparison.OrdinalIgnoreCase) >= 0) && val > gpuBest)
                                    gpuBest = val;
                            }
                        }
                    }
                    if (cpuBest > 0 || gpuBest > 0)
                    {
                        _thermalFallbackProvider = "hp";
                        _cachedFallbackCpuTemp = Math.Round(cpuBest, 1);
                        _cachedFallbackGpuTemp = Math.Round(gpuBest, 1);
                        gpuTempOut = _cachedFallbackGpuTemp;
                        return _cachedFallbackCpuTemp;
                    }
                }
                catch { }
            }

            // 3. Direct Kernel ACPI Thermal Zone (root\wmi MSAcpi_ThermalZoneTemperature — works even when PerfCounters are broken!)
            if (_thermalFallbackProvider == null || _thermalFallbackProvider == "acpi_wmi")
            {
                try
                {
                    using (var s = new ManagementObjectSearcher(@"root\wmi", "SELECT CurrentTemperature FROM MSAcpi_ThermalZoneTemperature"))
                    {
                        foreach (ManagementObject mo in s.Get())
                        {
                            using (mo)
                            {
                                double raw = LowLevelHardware.ToULong(mo["CurrentTemperature"]);
                                // Skip hardcoded dummy 3010 (27.85°C = 301.0K) & 2732 (0.0°C)
                                if (raw <= 2750 || Math.Abs(raw - 3010) <= 1) continue;
                                double c = raw / 10.0 - 273.15;
                                if (c > 12 && c < 120 && c > cpuBest) cpuBest = c;
                            }
                        }
                    }
                    if (cpuBest > 0)
                    {
                        _thermalFallbackProvider = "acpi_wmi";
                        _cachedFallbackCpuTemp = Math.Round(cpuBest, 1);
                        return _cachedFallbackCpuTemp;
                    }
                }
                catch { }
            }

            // 4. Windows ThermalZone PerfCounters (Formatted & Raw)
            if (_thermalFallbackProvider == null || _thermalFallbackProvider == "perf_fmt" || _thermalFallbackProvider == "perf_raw")
            {
                string[] classes = _thermalFallbackProvider == "perf_raw"
                    ? new[] { "Win32_PerfRawData_Counters_ThermalZoneInformation" }
                    : (_thermalFallbackProvider == "perf_fmt"
                        ? new[] { "Win32_PerfFormattedData_Counters_ThermalZoneInformation" }
                        : new[] { "Win32_PerfFormattedData_Counters_ThermalZoneInformation", "Win32_PerfRawData_Counters_ThermalZoneInformation" });
                for (int ci = 0; ci < classes.Length; ci++)
                {
                    try
                    {
                        using (var s = new ManagementObjectSearcher(@"root\cimv2", "SELECT HighPrecisionTemperature, Temperature FROM " + classes[ci]))
                        {
                            foreach (ManagementObject mo in s.Get())
                            {
                                using (mo)
                                {
                                    double hp = LowLevelHardware.ToULong(mo["HighPrecisionTemperature"]);
                                    double t = LowLevelHardware.ToULong(mo["Temperature"]);
                                    if (Math.Abs(hp - 3010) <= 1 || Math.Abs(t - 301) <= 0.1) continue;
                                    double c = hp > 2000 ? (hp / 10.0 - 273.15) : (t > 200 ? (t - 273.15) : t);
                                    if (c > 12 && c < 120 && c > cpuBest) cpuBest = c;
                                }
                            }
                        }
                        if (cpuBest > 0)
                        {
                            _thermalFallbackProvider = classes[ci].Contains("Raw") ? "perf_raw" : "perf_fmt";
                            _cachedFallbackCpuTemp = Math.Round(cpuBest, 1);
                            return _cachedFallbackCpuTemp;
                        }
                    }
                    catch { }
                }
            }

            // 5. SMBIOS / Dell / Lenovo CIM Temperature Probe
            if (_thermalFallbackProvider == null || _thermalFallbackProvider == "probe")
            {
                try
                {
                    using (var s = new ManagementObjectSearcher(@"root\cimv2", "SELECT CurrentReading FROM Win32_TemperatureProbe"))
                    {
                        foreach (ManagementObject mo in s.Get())
                        {
                            using (mo)
                            {
                                if (mo["CurrentReading"] == null) continue;
                                double raw = Convert.ToDouble(mo["CurrentReading"]);
                                double c = raw > 200 ? (raw / 10.0) : raw;
                                if (c > 12 && c < 120 && c > cpuBest) cpuBest = c;
                            }
                        }
                    }
                    if (cpuBest > 0)
                    {
                        _thermalFallbackProvider = "probe";
                        _cachedFallbackCpuTemp = Math.Round(cpuBest, 1);
                        return _cachedFallbackCpuTemp;
                    }
                }
                catch { }
            }

            _thermalFallbackProvider = "none";
            _cachedFallbackCpuTemp = 0;
            return 0;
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

        private static bool IsGenericDefaultKey(string partialKey)
        {
            if (string.IsNullOrEmpty(partialKey)) return false;
            string k = partialKey.Trim().ToUpperInvariant();
            // Các đuôi key Generic RTM / HWID / GVLK mặc định của Microsoft (Win 10/11 Home, Pro, SL, Edu, Ent, LTSC)
            string[] gen = {
                "3V66T", "8HVX7", "6F4BT", "PKCKT", "8HV2C", "7CFBY", "R7VHC", "WFG99", "27GG4", "DX38H", "2YV77", "BFK7F",
                "T83GX", "74X9J", "C467G", "2B7V9", "47899", "MH37W", "DPH2V", "WBPRV", "6MWKP"
            };
            for (int i = 0; i < gen.Length; i++)
                if (k == gen[i]) return true;
            return false;
        }

        private static bool IsSuspectKmsHost(string host, bool isDomainJoined)
        {
            if (string.IsNullOrEmpty(host)) return false;
            string h = host.Trim().ToLowerInvariant();
            if (h.StartsWith("127.") || h == "localhost" || h == "::1" || h == "0.0.0.0" || h.StartsWith("10.0.0."))
                return true;
            string[] badDomains = {
                "msguides", "digiboy", "lotro", "03k.org", "landian", "s8.uk.to",
                "kms.", ".kms", "v0v.bid", "chinapyg", "cangshui", "loli", "xpace", "pykms", "vlmcsd"
            };
            for (int i = 0; i < badDomains.Length; i++)
                if (h.Contains(badDomains[i])) return true;

            System.Net.IPAddress ip;
            if (!isDomainJoined && System.Net.IPAddress.TryParse(h, out ip))
                return true;

            return !isDomainJoined;
        }

        private static void AddUnique(List<string> list, string val)
        {
            if (string.IsNullOrWhiteSpace(val)) return;
            val = val.Trim();
            for (int i = 0; i < list.Count; i++)
                if (string.Equals(list[i], val, StringComparison.OrdinalIgnoreCase)) return;
            list.Add(val);
        }

        private static void CheckActivationDetailed(bool hasOemBiosKey, out string text, out string tone, out string detail)
        {
            text = "Chưa kích hoạt bản quyền";
            tone = "bad";
            detail = "Windows chưa được kích hoạt hoặc không đọc được trạng thái bản quyền.";
            try
            {
                bool isDomainJoined = false;
                try
                {
                    using (var cs = new ManagementObjectSearcher("SELECT PartOfDomain FROM Win32_ComputerSystem"))
                    {
                        foreach (ManagementObject mo in cs.Get())
                        {
                            if (mo["PartOfDomain"] != null && Convert.ToBoolean(mo["PartOfDomain"])) isDomainJoined = true;
                        }
                    }
                }
                catch { }

                var kmsHosts = new List<string>();
                var crackTraces = new List<string>();

                // 1. Quét Registry SoftwareProtectionPlatform (cả khóa gốc lẫn subkey AppId như Windows / Office) & IFEO Hook
                try
                {
                    using (var rk = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion\SoftwareProtectionPlatform"))
                    {
                        if (rk != null)
                        {
                            AddUnique(kmsHosts, Convert.ToString(rk.GetValue("KeyManagementServiceName") ?? ""));
                            foreach (string subName in rk.GetSubKeyNames())
                            {
                                try
                                {
                                    using (var sub = rk.OpenSubKey(subName))
                                    {
                                        if (sub != null)
                                        {
                                            AddUnique(kmsHosts, Convert.ToString(sub.GetValue("KeyManagementServiceName") ?? ""));
                                            foreach (string sub2Name in sub.GetSubKeyNames())
                                            {
                                                using (var sub2 = sub.OpenSubKey(sub2Name))
                                                {
                                                    if (sub2 != null)
                                                        AddUnique(kmsHosts, Convert.ToString(sub2.GetValue("KeyManagementServiceName") ?? ""));
                                                }
                                            }
                                        }
                                    }
                                }
                                catch { }
                            }
                        }
                    }
                    using (var ifeo = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion\Image File Execution Options\SppExtComObj.exe"))
                    {
                        if (ifeo != null && (ifeo.GetValue("VerifierDlls") != null || ifeo.GetValue("Debugger") != null))
                            AddUnique(crackTraces, "IFEO Hook SppExtComObj");
                    }
                }
                catch { }

                // 2. Quét Service giả lập KMS
                try
                {
                    string[] crackSvcs = { "SECOH-QAD", "KMSELDI", "AutoPico", "vlmcsd", "KMS-R@1n", "KMSServerService" };
                    using (var svcs = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Services"))
                    {
                        if (svcs != null)
                        {
                            foreach (string sc in crackSvcs)
                            {
                                using (var sub = svcs.OpenSubKey(sc))
                                {
                                    if (sub != null) AddUnique(crackTraces, "Service " + sc);
                                }
                            }
                        }
                    }
                }
                catch { }

                // 3. Quét File, Thư mục & Scheduled Tasks của các tool Crack / Online KMS (MAS, KMSpico, KMSAuto, Ohook)
                try
                {
                    string winDir = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
                    string sys32 = Environment.SystemDirectory;
                    string pf = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
                    string pf86 = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86);
                    string pData = Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData);

                    if (Directory.Exists(Path.Combine(pf, "Activation-Renewal"))
                        || (!string.IsNullOrEmpty(pf86) && Directory.Exists(Path.Combine(pf86, "Activation-Renewal")))
                        || File.Exists(Path.Combine(sys32, @"Tasks\Activation-Renewal")))
                        AddUnique(crackTraces, "Task Activation-Renewal");

                    if (File.Exists(Path.Combine(winDir, "SECOH-QAD.exe")) || Directory.Exists(Path.Combine(pf, "KMSpico")))
                        AddUnique(crackTraces, "KMSpico");

                    if (Directory.Exists(Path.Combine(pData, "KMSAutoS")) || Directory.Exists(Path.Combine(pData, "KMSAuto")) || Directory.Exists(Path.Combine(winDir, "KMSAutoS")))
                        AddUnique(crackTraces, "KMSAuto");

                    if (File.Exists(Path.Combine(sys32, "SppExtComObjHook.dll")) || File.Exists(Path.Combine(sys32, "SppExtComObjPatcher.exe")))
                        AddUnique(crackTraces, "SppExtComObjHook");

                    if (File.Exists(Path.Combine(sys32, "sppcs.dll")) || File.Exists(Path.Combine(pf, @"Microsoft Office\root\vfs\System\sppcs.dll")))
                        AddUnique(crackTraces, "Ohook DLL");

                    string tasksDir = Path.Combine(sys32, "Tasks");
                    if (Directory.Exists(tasksDir))
                    {
                        foreach (string tf in Directory.GetFiles(tasksDir))
                        {
                            string tn = Path.GetFileName(tf) ?? "";
                            if (tn.IndexOf("KMS", StringComparison.OrdinalIgnoreCase) >= 0
                                || tn.IndexOf("AutoPico", StringComparison.OrdinalIgnoreCase) >= 0
                                || tn.IndexOf("R@1n", StringComparison.OrdinalIgnoreCase) >= 0)
                            {
                                AddUnique(crackTraces, "Task " + tn);
                            }
                        }
                    }
                }
                catch { }

                // 4. Quét WMI SoftwareLicensingService + toàn bộ SoftwareLicensingProduct (cả Windows & Office)
                try
                {
                    using (var sls = new ManagementObjectSearcher("SELECT KeyManagementServiceMachine, DiscoveredKeyManagementServiceMachineName, DiscoveredKeyManagementServiceMachineIpAddress FROM SoftwareLicensingService"))
                    {
                        foreach (ManagementObject mo in sls.Get())
                        {
                            AddUnique(kmsHosts, Convert.ToString(mo["KeyManagementServiceMachine"] ?? ""));
                            AddUnique(kmsHosts, Convert.ToString(mo["DiscoveredKeyManagementServiceMachineName"] ?? ""));
                            AddUnique(kmsHosts, Convert.ToString(mo["DiscoveredKeyManagementServiceMachineIpAddress"] ?? ""));
                        }
                    }
                }
                catch { }

                bool foundWin = false;
                int winSt = 0;
                string winDesc = "", winPartial = "";
                uint winGraceMin = 0;
                bool hasOfficeKms = false;

                using (var s = new ManagementObjectSearcher("SELECT LicenseStatus, Name, Description, PartialProductKey, GracePeriodRemaining, KeyManagementServiceMachine, DiscoveredKeyManagementServiceMachineName, DiscoveredKeyManagementServiceMachineIpAddress FROM SoftwareLicensingProduct WHERE PartialProductKey IS NOT NULL"))
                {
                    foreach (ManagementObject mo in s.Get())
                    {
                        string n = Convert.ToString(mo["Name"] ?? "");
                        string desc = Convert.ToString(mo["Description"] ?? "");
                        int st = 0;
                        try { st = Convert.ToInt32(mo["LicenseStatus"]); } catch { }
                        string pk = Convert.ToString(mo["PartialProductKey"] ?? "").Trim();
                        uint gm = 0;
                        try { gm = Convert.ToUInt32(mo["GracePeriodRemaining"] ?? 0); } catch { }

                        AddUnique(kmsHosts, Convert.ToString(mo["KeyManagementServiceMachine"] ?? ""));
                        AddUnique(kmsHosts, Convert.ToString(mo["DiscoveredKeyManagementServiceMachineName"] ?? ""));
                        AddUnique(kmsHosts, Convert.ToString(mo["DiscoveredKeyManagementServiceMachineIpAddress"] ?? ""));

                        if (n.IndexOf("Windows", StringComparison.OrdinalIgnoreCase) >= 0)
                        {
                            if (!foundWin || (st == 1 && winSt != 1))
                            {
                                foundWin = true;
                                winSt = st;
                                winDesc = desc;
                                winPartial = pk;
                                winGraceMin = gm;
                            }
                        }
                        else if (st == 1 && desc.IndexOf("KMS", StringComparison.OrdinalIgnoreCase) >= 0)
                        {
                            hasOfficeKms = true;
                        }
                    }
                }

                string suspectHost = "";
                for (int i = 0; i < kmsHosts.Count; i++)
                {
                    if (IsSuspectKmsHost(kmsHosts[i], isDomainJoined))
                    {
                        suspectHost = kmsHosts[i];
                        break;
                    }
                }
                string primaryHost = !string.IsNullOrEmpty(suspectHost) ? suspectHost : (kmsHosts.Count > 0 ? kmsHosts[0] : "");

                var evParts = new List<string>();
                if (!string.IsNullOrEmpty(suspectHost)) evParts.Add("Server KMS: " + suspectHost);
                for (int i = 0; i < crackTraces.Count; i++) evParts.Add(crackTraces[i]);
                if (hasOfficeKms && string.IsNullOrEmpty(suspectHost)) evParts.Add("Office KMS");
                string evText = string.Join(" · ", evParts.ToArray());
                bool hasCrackEvidence = !string.IsNullOrEmpty(suspectHost) || crackTraces.Count > 0;

                if (!foundWin) return;

                if (winSt == 1)
                {
                    string dUp = winDesc.ToUpperInvariant();
                    int daysLeft = (int)Math.Round(winGraceMin / 1440.0);
                    bool isGenKey = IsGenericDefaultKey(winPartial);
                    string keyTag = !string.IsNullOrEmpty(winPartial) ? "*-" + winPartial : "—";

                    // A. Windows đang chạy kênh KMS hoặc KMS38
                    if (dUp.Contains("VOLUME_KMSCLIENT") || dUp.Contains("KMS") || winGraceMin > 260000)
                    {
                        if (winGraceMin > 260000)
                        {
                            tone = "bad";
                            text = "Key lậu / Crack KMS38";
                            detail = "Kích hoạt bằng KMS38 (hạn tới 2038 · Key " + keyTag + ")" + (!string.IsNullOrEmpty(evText) ? " · " + evText : "") + " — không phải bản quyền chính hãng.";
                            return;
                        }
                        if (hasCrackEvidence || !isDomainJoined)
                        {
                            tone = "bad";
                            text = "Key lậu / Crack KMS" + (daysLeft > 0 ? " (Còn " + daysLeft + " ngày)" : "");
                            detail = "Kích hoạt qua KMS không chính thức (" + (!string.IsNullOrEmpty(evText) ? evText : "Kênh VOLUME_KMSCLIENT trên máy cá nhân") + " · Key " + keyTag + ").";
                            return;
                        }
                        tone = "warn";
                        text = "KMS Doanh nghiệp" + (daysLeft > 0 ? " (Còn " + daysLeft + " ngày)" : "");
                        detail = "Máy thuộc Domain · Máy chủ KMS: " + (!string.IsNullOrEmpty(primaryHost) ? primaryHost : "Nội bộ") + " · Tự hết hạn sau 180 ngày nếu không gia hạn.";
                        return;
                    }

                    // B. Windows báo RETAIL/MAK/OEM nhưng máy có dấu vết KMS Crack / Tool kích hoạt (VD: MAS HWID + Online KMS)
                    if (hasCrackEvidence)
                    {
                        if (!hasOemBiosKey && (isGenKey || dUp.Contains("VOLUME_MAK")))
                        {
                            tone = "bad";
                            text = "Key lậu / Kích hoạt Tool KMS";
                            detail = "Phát hiện công cụ Crack KMS (" + evText + ") · Windows dùng Key Generic (" + keyTag + ", không có key OEM gốc trong BIOS).";
                            return;
                        }
                        if (hasOemBiosKey && dUp.Contains("OEM"))
                        {
                            tone = "warn";
                            text = "Win OEM gốc · Máy có Crack KMS";
                            detail = "Windows có key OEM gốc theo main (" + keyTag + "), nhưng phát hiện Crack KMS trên hệ thống (" + evText + ").";
                            return;
                        }
                        tone = "bad";
                        text = "Nghi vấn Crack / Tool KMS (" + keyTag + ")";
                        detail = "Phát hiện dấu vết KMS Crack trên máy (" + evText + ").";
                        return;
                    }

                    // C. Máy sạch không có dấu vết KMS Crack
                    if (dUp.Contains("OEM") || (hasOemBiosKey && winGraceMin == 0 && !isGenKey))
                    {
                        tone = "good";
                        text = "Bản quyền gốc (OEM theo máy)";
                        detail = "Kênh OEM — bản quyền chính hãng nhúng trong BIOS (" + keyTag + ").";
                        return;
                    }
                    if (dUp.Contains("VOLUME_MAK"))
                    {
                        tone = "warn";
                        text = "Key Volume MAK (" + keyTag + ")";
                        detail = "Kênh VOLUME_MAK — key doanh nghiệp kích hoạt theo lượt (không phải OEM theo máy).";
                        return;
                    }
                    if (isGenKey && !hasOemBiosKey)
                    {
                        tone = "warn";
                        text = "Digital License (Key Generic " + keyTag + ")";
                        detail = "Dùng key mặc định Microsoft (" + keyTag + "), không có key OEM trong BIOS — kích hoạt kỹ thuật số hoặc tool HWID.";
                        return;
                    }
                    if (winGraceMin == 0 || dUp.Contains("RETAIL"))
                    {
                        tone = "good";
                        text = hasOemBiosKey
                            ? "Bản quyền gốc (OEM / Digital · " + keyTag + ")"
                            : "Bản quyền vĩnh viễn (Retail · " + keyTag + ")";
                        detail = hasOemBiosKey
                            ? "Máy có sẵn key OEM gốc trong BIOS · Đang kích hoạt Digital License (" + keyTag + ")."
                            : "Kênh RETAIL — key bản quyền riêng biệt kích hoạt vĩnh viễn (" + keyTag + ").";
                        return;
                    }

                    tone = "warn";
                    text = "Kích hoạt có thời hạn (" + daysLeft + " ngày)";
                    detail = !string.IsNullOrEmpty(winDesc) ? winDesc : "Bản quyền có thời hạn.";
                    return;
                }
                if (winSt == 2 || winSt == 3)
                {
                    tone = "warn";
                    text = "Đang trong thời gian dùng thử";
                    detail = "Windows chưa kích hoạt vĩnh viễn (Grace Period).";
                    return;
                }
                if (winSt == 5)
                {
                    tone = "bad";
                    text = "Hết hạn / Chưa kích hoạt bản quyền";
                    detail = "Windows báo Notification (LicenseStatus = 5)" + (!string.IsNullOrEmpty(evText) ? " · " + evText : "") + ".";
                    return;
                }
            }
            catch { }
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

        private static void CollectFanControlSensors(IHardware hw, List<Tuple<IHardware, ISensor>> list, bool doUpdate)
        {
            if (hw == null) return;
            if (doUpdate) { try { hw.Update(); } catch { } }
            try
            {
                if (hw.Sensors != null)
                {
                    foreach (var s in hw.Sensors)
                    {
                        if (s != null && s.SensorType == SensorType.Control && s.Control != null)
                            list.Add(Tuple.Create(hw, s));
                    }
                }
            }
            catch { }
            try
            {
                if (hw.SubHardware != null)
                {
                    foreach (var sub in hw.SubHardware)
                        CollectFanControlSensors(sub, list, doUpdate);
                }
            }
            catch { }
        }

        private List<Dictionary<string, object>> BuildFanControlsList(bool doUpdate)
        {
            var result = new List<Dictionary<string, object>>();
            if (_computer == null) return result;
            var found = new List<Tuple<IHardware, ISensor>>();
            foreach (var hw in _computer.Hardware)
            {
                if (hw.HardwareType == HardwareType.Motherboard ||
                    hw.HardwareType == HardwareType.SuperIO ||
                    hw.HardwareType == HardwareType.Cooler ||
                    hw.HardwareType == HardwareType.GpuNvidia ||
                    hw.HardwareType == HardwareType.GpuAmd ||
                    hw.HardwareType == HardwareType.GpuIntel)
                {
                    CollectFanControlSensors(hw, found, doUpdate);
                }
            }
            foreach (var item in found)
            {
                var hw = item.Item1;
                var s = item.Item2;
                var ctrl = s.Control;
                if (ctrl == null) continue;
                bool isManual = ctrl.ControlMode == ControlMode.Software;
                float curPct = isManual ? ctrl.SoftwareValue : (s.Value.HasValue ? s.Value.Value : 0f);
                float minPct = ctrl.MinSoftwareValue;
                float maxPct = ctrl.MaxSoftwareValue;
                if (maxPct <= minPct) { minPct = 0f; maxPct = 100f; }
                string hwLabel = hw.Name ?? hw.HardwareType.ToString();
                string kind = (hw.HardwareType == HardwareType.GpuNvidia || hw.HardwareType == HardwareType.GpuAmd || hw.HardwareType == HardwareType.GpuIntel)
                    ? "GPU"
                    : (hw.HardwareType == HardwareType.Cooler ? "Cooler" : "Mainboard / SuperIO");
                result.Add(new Dictionary<string, object>
                {
                    { "id", s.Identifier.ToString() },
                    { "name", string.IsNullOrWhiteSpace(s.Name) ? "Quạt hệ thống" : s.Name },
                    { "hwName", hwLabel },
                    { "kind", kind },
                    { "pct", Math.Round(Math.Max(0f, Math.Min(100f, curPct)), 0) },
                    { "isManual", isManual },
                    { "minPct", Math.Round(minPct, 0) },
                    { "maxPct", Math.Round(maxPct, 0) }
                });
            }
            return result;
        }

        public Dictionary<string, object> GetFanControlsSnapshot()
        {
            var controls = new List<Dictionary<string, object>>();
            lock (_lhmLock)
            {
                try { controls = BuildFanControlsList(true); } catch { }
            }
            var live = GetLiveSnapshot();
            return new Dictionary<string, object>
            {
                { "ok", true },
                { "isAdmin", IsAdmin },
                { "fans", live.ContainsKey("fans") ? live["fans"] : new List<Dictionary<string, object>>() },
                { "fanSource", live.ContainsKey("fanSource") ? live["fanSource"] : "" },
                { "controls", controls }
            };
        }

        public Dictionary<string, object> SetFanControl(string id, string mode, float pct)
        {
            string m = (mode ?? "").Trim().ToLowerInvariant();
            if (_computer == null)
            {
                return new Dictionary<string, object>
                {
                    { "ok", false },
                    { "message", "Chưa khởi tạo bộ đọc cảm biến phần cứng." },
                    { "controls", new List<Dictionary<string, object>>() }
                };
            }

            lock (_lhmLock)
            {
                var found = new List<Tuple<IHardware, ISensor>>();
                foreach (var hw in _computer.Hardware)
                {
                    if (hw.HardwareType == HardwareType.Motherboard ||
                        hw.HardwareType == HardwareType.SuperIO ||
                        hw.HardwareType == HardwareType.Cooler ||
                        hw.HardwareType == HardwareType.GpuNvidia ||
                        hw.HardwareType == HardwareType.GpuAmd ||
                        hw.HardwareType == HardwareType.GpuIntel)
                    {
                        CollectFanControlSensors(hw, found, false);
                    }
                }

                if (m == "auto_all")
                {
                    int resetCount = 0;
                    foreach (var item in found)
                    {
                        try
                        {
                            item.Item2.Control.SetDefault();
                            resetCount++;
                        }
                        catch { }
                    }
                    _modifiedFanControlIds.Clear();
                    return new Dictionary<string, object>
                    {
                        { "ok", true },
                        { "message", resetCount > 0 ? ("Đã đưa " + resetCount + " kênh quạt về chế độ Tự động (BIOS / Driver).") : "Không có kênh quạt nào đang mở điều khiển." },
                        { "controls", BuildFanControlsList(true) }
                    };
                }

                ISensor target = null;
                foreach (var item in found)
                {
                    if (string.Equals(item.Item2.Identifier.ToString(), id ?? "", StringComparison.OrdinalIgnoreCase))
                    {
                        target = item.Item2;
                        break;
                    }
                }

                if (target == null || target.Control == null)
                {
                    return new Dictionary<string, object>
                    {
                        { "ok", false },
                        { "message", "Không tìm thấy kênh quạt tương ứng (phần cứng có thể đã khóa hoặc đổi cảm biến)." },
                        { "controls", BuildFanControlsList(true) }
                    };
                }

                try
                {
                    if (m == "auto" || m == "default")
                    {
                        target.Control.SetDefault();
                        _modifiedFanControlIds.Remove(target.Identifier.ToString());
                        return new Dictionary<string, object>
                        {
                            { "ok", true },
                            { "message", "Đã chuyển " + target.Name + " về chế độ Tự động (BIOS / Driver)." },
                            { "controls", BuildFanControlsList(true) }
                        };
                    }
                    else
                    {
                        float minV = target.Control.MinSoftwareValue;
                        float maxV = target.Control.MaxSoftwareValue;
                        if (maxV <= minV) { minV = 0f; maxV = 100f; }
                        float clamped = Math.Max(minV, Math.Min(maxV, pct));
                        target.Control.SetSoftware(clamped);
                        _modifiedFanControlIds.Add(target.Identifier.ToString());
                        return new Dictionary<string, object>
                        {
                            { "ok", true },
                            { "message", "Đã đặt " + target.Name + " ở mức " + Math.Round(clamped, 0) + "% (thủ công)." },
                            { "controls", BuildFanControlsList(true) }
                        };
                    }
                }
                catch (Exception ex)
                {
                    return new Dictionary<string, object>
                    {
                        { "ok", false },
                        { "message", "Không thể ghi tốc độ quạt (" + ex.Message + ")." },
                        { "controls", BuildFanControlsList(true) }
                    };
                }
            }
        }

        private void ResetAllFanControls()
        {
            if (_computer == null || _modifiedFanControlIds.Count == 0) return;
            lock (_lhmLock)
            {
                try
                {
                    var found = new List<Tuple<IHardware, ISensor>>();
                    foreach (var hw in _computer.Hardware)
                        CollectFanControlSensors(hw, found, false);
                    foreach (var item in found)
                    {
                        if (_modifiedFanControlIds.Contains(item.Item2.Identifier.ToString()))
                        {
                            try { item.Item2.Control.SetDefault(); } catch { }
                        }
                    }
                    _modifiedFanControlIds.Clear();
                }
                catch { }
            }
        }

        public void Dispose()
        {
            _disposed = true;
            try { if (_pollTimer != null) _pollTimer.Dispose(); } catch { }
            try { ResetAllFanControls(); } catch { }
            try { if (_computer != null) _computer.Close(); } catch { }
            try { if (_storageComputer != null) _storageComputer.Close(); } catch { }
            try { foreach (var c in _threadPerfCounters.ToArray()) { try { if (c != null) c.Dispose(); } catch { } } } catch { }
            try { foreach (var c in _threadLoadCounters.ToArray()) { try { if (c != null) c.Dispose(); } catch { } } } catch { }
            try { if (_totalCpuUtility != null) _totalCpuUtility.Dispose(); } catch { }
        }
    }
}
