using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using Microsoft.Win32;
using Microsoft.Win32.SafeHandles;

namespace LapDoctor
{
    public class BurnInService : IDisposable
    {
        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern uint SetThreadExecutionState(uint esFlags);

        private const uint ES_SYSTEM_REQUIRED = 0x00000001;
        private const uint ES_DISPLAY_REQUIRED = 0x00000002;

        [DllImport("user32.dll")]
        private static extern short GetAsyncKeyState(int vKey);

        [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Auto)]
        private static extern SafeFileHandle CreateFile(
            string lpFileName, uint dwDesiredAccess, uint dwShareMode,
            IntPtr lpSecurityAttributes, uint dwCreationDisposition,
            uint dwFlagsAndAttributes, IntPtr hTemplateFile);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool ReadFile(
            SafeFileHandle hFile, IntPtr lpBuffer, uint nNumberOfBytesToRead,
            out uint lpNumberOfBytesRead, IntPtr lpOverlapped);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool SetFilePointerEx(
            SafeFileHandle hFile, long liDistanceToMove, out long lpNewFilePointer, uint dwMoveMethod);

        private readonly HardwareService _hw;
        private readonly object _lock = new object();
        private Timer _tickTimer;
        private Timer _keyTimer;

        private volatile bool _running;
        private volatile bool _stopWorkers;

        // Config
        private int _durationSec = 86400; // 24h default
        private int _intensity = 1; // 0 = Nhe (Em ai), 1 = Vua (Can bang), 2 = Toi da (Nang)
        private bool _thermalControl = true; // Chu dong giam tai giu mat & em quat
        private int _cpuTempLimit = 95;
        private int _gpuTempLimit = 88;
        private bool _preventSleep = true;
        private bool _checkStuckKey = true;
        private bool _checkNetwork = true;
        private bool _soundAlert = true;
        private bool _testGpu = true;

        // Dynamic Thermal Governor (keeps machine cool & fans quiet)
        private volatile int _thermalScalePct = 100;     // 0..100 for CPU & RAM
        private volatile int _diskThermalScalePct = 100; // 0..100 for SSD
        private int _cpuTargetTemp = 74;
        private int _gpuTargetTemp = 70;
        private int _diskTargetTemp = 64;
        private string _thermalMode = "normal"; // normal | throttling | cooldown | recovering | off
        private string _thermalStatusText = "Mát mẻ · Quạt êm";
        private int _thermalThrottleSec = 0;
        private double _diskMaxT = 0;

        // Network Drop & Ping Monitoring
        private bool _netOnline;
        private bool _netArmed;
        private string _netAdapterName = "";
        private string _netLastAdapter = "";
        private int _netDownStreak = 0;
        private int _netDropCount = 0;
        private string _netLastDropTime = "";
        private bool _netAlertDismissedWhileOffline = false;
        private int _pingMs = -1;
        private int _pingMinMs = 99999;
        private int _pingMaxMs = 0;
        private long _pingSumMs = 0;
        private int _pingSamples = 0;
        private int _pingFailCount = 0;
        private int _pingInFlight = 0;
        private int _batPollInFlight = 0;
        private int _smartPollInFlight = 0;
        private DateTime _lastStatePolledUtc = DateTime.UtcNow;
        private Thread _nativeAlarmThread;

        // Progress & Timing
        private DateTime _startedAt;
        private int _elapsedSec;
        private volatile bool _diskPaused;
        private long _lastThermalTick;
        private bool ThermalTickExpired()
        {
            return Stopwatch.GetTimestamp() - Interlocked.Read(ref _lastThermalTick) > 5L * Stopwatch.Frequency;
        }
        private static Dictionary<string, object> RejectStart(string message)
        {
            return new Dictionary<string, object> { { "ok", false }, { "message", message } };
        }

        private static string ThermalProblem(HardwareService.ThermalReading r, bool gpu, int cpuLimit, int gpuLimit)
        {
            if (r == null || Stopwatch.GetTimestamp() - r.Time > 5L * Stopwatch.Frequency)
                return "Không có dữ liệu nhiệt mới trong 5 giây.";
            if (!(r.Cpu > 0)) return "Không đọc được cảm biến CPU. Kiểm tra quyền đọc cảm biến.";
            if (gpu && !(r.Gpu > 0)) return "Thiếu nhiệt độ GPU. Tắt Test VGA để kiểm tra các phần còn lại.";
            if (r.Cpu >= cpuLimit) return "CPU đạt " + r.Cpu.ToString("0.0") + "°C (ngưỡng " + cpuLimit + "°C).";
            if (r.Gpu >= gpuLimit) return "GPU đạt " + r.Gpu.ToString("0.0") + "°C (ngưỡng " + gpuLimit + "°C).";
            return null;
        }

        // Baselines & Live Stats
        private bool _hasBattery;
        private bool _curBatAcOnline = true;
        private double _startBatHealth;
        private int _startBatFullMwh;
        private int _startBatDesignMwh;
        private double _startBatCharge;
        private double _curBatHealth;
        private double _lastLoggedBatHealth;
        private int _curBatFullMwh;
        private double _curBatCharge;


        private int _startDiskHealth = 100;
        private int _curDiskHealth = 100;
        private int _lastLoggedDiskHealth = 100;
        private double _curDiskSmartTemp = 0;
        private int _primaryDriveNum = 0;
        private string _primaryDiskName = "Ổ cứng chính";
        private bool _hasDiscreteGpu = false;
        private string _primaryGpuName = "VGA tích hợp";
        private double _diskReadGb;
        private long _diskReadErrors;
        private long _ramBitErrors;
        private double _ramScannedGb;

        // Temp aggregates
        private double _cpuMinT = 999, _cpuMaxT = 0, _cpuSumT = 0;
        private int _cpuTempSamples = 0;
        private double _gpuMinT = 999, _gpuMaxT = 0, _gpuSumT = 0;
        private int _gpuTempSamples = 0;

        // Stuck key tracking
        private readonly int[] _keyHoldTicks = new int[256];
        private string _stuckKeyName = "";

        // Alert & Report
        private bool _alertActive;
        private string _faultType = ""; // temp, disk, ram, key, battery
        private string _faultTitle = "";
        private string _faultDetail = "";
        private string _faultTime = "";
        private string _lastReportPath = "";
        private string _desktopAutoReportPath = "";
        private bool _desktopAutoSaved = false;
        private bool _powerEventsHooked = false;
        private string _checkpointPath = "";
        private readonly List<string> _events = new List<string>();

        private readonly List<Thread> _workers = new List<Thread>();

        public BurnInService(HardwareService hw)
        {
            _hw = hw;
        }

        public bool IsAlertActive
        {
            get { lock (_lock) { return _alertActive; } }
        }

        private bool ProbeDiscreteGpu(out string gpuLabel)
        {
            gpuLabel = "VGA Onboard";
            try
            {
                var specs = _hw.GetSpecsSnapshot(false);
                var gpus = specs != null && specs.ContainsKey("gpus") ? specs["gpus"] as List<Dictionary<string, object>> : null;
                if (gpus != null && gpus.Count > 0)
                {
                    foreach (var g in gpus)
                    {
                        if (g != null && g.ContainsKey("isDiscrete") && Convert.ToBoolean(g["isDiscrete"]))
                        {
                            gpuLabel = Convert.ToString(g["name"] ?? "Card rời");
                            return true;
                        }
                    }
                    gpuLabel = Convert.ToString(gpus[0]["name"] ?? "VGA Onboard");
                }
            }
            catch { }
            return false;
        }

        public Dictionary<string, object> GetState()
        {
            lock (_lock)
            {
                _lastStatePolledUtc = DateTime.UtcNow;
                if (!_running)
                {
                    _hasDiscreteGpu = ProbeDiscreteGpu(out _primaryGpuName);
                }
                int rem = Math.Max(0, _durationSec - _elapsedSec);
                return new Dictionary<string, object>
                {
                    { "running", _running },
                    { "dur", _durationSec },
                    { "elapsed", _elapsedSec },
                    { "remaining", rem },
                    { "hasDiscreteGpu", _hasDiscreteGpu },
                    { "testGpu", _testGpu },
                    { "gpuName", _primaryGpuName },
                    { "intensity", _intensity },
                    { "intensityLabel", GetIntensityLabel(_intensity) },
                    { "thermalControl", _thermalControl },
                    { "thermalScale", _thermalScalePct },
                    { "thermalMode", _thermalMode },
                    { "thermalStatus", _thermalStatusText },
                    { "thermalThrottleSec", _thermalThrottleSec },
                    { "cpuTarget", _cpuTargetTemp },
                    { "gpuTarget", _gpuTargetTemp },
                    { "diskTarget", _diskTargetTemp },
                    { "diskMaxT", Math.Round(_diskMaxT, 1) },
                    { "cpuLimit", _cpuTempLimit },
                    { "gpuLimit", _gpuTempLimit },
                    { "preventSleep", _preventSleep },
                    { "checkStuckKey", _checkStuckKey },
                    { "checkNetwork", _checkNetwork },
                    { "soundAlert", _soundAlert },
                    { "netOnline", _netOnline },
                    { "netArmed", _netArmed },
                    { "netName", _netAdapterName },
                    { "netDropCount", _netDropCount },
                    { "netLastDrop", _netLastDropTime },
                    { "pingMs", _pingMs },
                    { "pingAvgMs", _pingSamples > 0 ? (int)Math.Round((double)_pingSumMs / _pingSamples) : -1 },
                    { "pingMaxMs", _pingSamples > 0 ? _pingMaxMs : -1 },
                    { "pingFailCount", _pingFailCount },
                    { "hasBattery", _hasBattery },
                    { "batAcOnline", _curBatAcOnline },
                    { "startBatHealth", Math.Round(_startBatHealth, 1) },
                    { "curBatHealth", Math.Round(_curBatHealth, 1) },
                    { "startBatWh", Math.Round(_startBatFullMwh / 1000.0, 1) },
                    { "curBatWh", Math.Round(_curBatFullMwh / 1000.0, 1) },
                    { "designBatWh", Math.Round(_startBatDesignMwh / 1000.0, 1) },
                    { "startBatMwh", _startBatFullMwh },
                    { "curBatMwh", _curBatFullMwh },
                    { "designBatMwh", _startBatDesignMwh },
                    { "startBatCharge", Math.Round(_startBatCharge, 0) },
                    { "curBatCharge", Math.Round(_curBatCharge, 0) },
                    { "startDiskHealth", _startDiskHealth },
                    { "curDiskHealth", _curDiskHealth },
                    { "curDiskTemp", Math.Round(_curDiskSmartTemp, 0) },
                    { "diskName", _primaryDiskName },
                    { "diskPaused", _diskPaused },
                    { "diskReadGb", Math.Round(_diskReadGb, 2) },
                    { "diskErrors", _diskReadErrors },
                    { "ramErrors", _ramBitErrors },
                    { "ramScannedGb", Math.Round(_ramScannedGb, 2) },
                    { "cpuMaxT", Math.Round(_cpuMaxT, 1) },
                    { "gpuMaxT", Math.Round(_gpuMaxT, 1) },
                    { "stuckKey", _stuckKeyName },
                    { "alertActive", _alertActive },
                    { "faultType", _faultType },
                    { "faultTitle", _faultTitle },
                    { "faultDetail", _faultDetail },
                    { "faultTime", _faultTime },
                    { "reportPath", _lastReportPath },
                    { "desktopAutoSaved", _desktopAutoSaved },
                    { "desktopReportPath", _desktopAutoSaved ? _desktopAutoReportPath : "" },
                    { "events", _events.Skip(Math.Max(0, _events.Count - 12)).ToList() }
                };
            }
        }

        public Dictionary<string, object> Start(Dictionary<string, string> args)
        {
            lock (_lock)
            {
                if (_running) return RejectStart("Đang có phiên Burn-in.");
                if (_workers.Exists(worker => worker.IsAlive)) return RejectStart("Phiên trước đang dừng. Hãy thử lại sau vài giây.");

                int d, cl, gl, inten;
                if (args.ContainsKey("dur") && int.TryParse(args["dur"], out d) && d >= 60) _durationSec = d;
                else _durationSec = 86400;
                if (args.ContainsKey("intensity") && int.TryParse(args["intensity"], out inten)) _intensity = Math.Max(0, Math.Min(2, inten));
                else _intensity = 1;
                if (args.ContainsKey("thermalControl")) _thermalControl = args["thermalControl"] != "0" && args["thermalControl"] != "false";
                else _thermalControl = true;
                if (!int.TryParse(args.ContainsKey("cpuLimit") ? args["cpuLimit"] : "95", out cl) || cl < 65 || cl > 95 ||
                    !int.TryParse(args.ContainsKey("gpuLimit") ? args["gpuLimit"] : "88", out gl) || gl < 60 || gl > 88)
                    return RejectStart("Chọn ngưỡng CPU 65–95°C và GPU 60–88°C.");
                _cpuTempLimit = cl;
                _gpuTempLimit = gl;
                if (args.ContainsKey("preventSleep")) _preventSleep = args["preventSleep"] != "0" && args["preventSleep"] != "false";
                if (args.ContainsKey("checkStuckKey")) _checkStuckKey = args["checkStuckKey"] != "0" && args["checkStuckKey"] != "false";
                if (args.ContainsKey("checkNetwork")) _checkNetwork = args["checkNetwork"] != "0" && args["checkNetwork"] != "false";
                if (args.ContainsKey("soundAlert")) _soundAlert = args["soundAlert"] != "0" && args["soundAlert"] != "false";
                if (args.ContainsKey("testGpu")) _testGpu = args["testGpu"] != "0" && args["testGpu"] != "false";
                else _testGpu = true;

                if (_durationSec > 86400) return RejectStart("Thời lượng tối đa là 24 giờ.");
                var initial = _hw.BurnInReading;
                string problem = ThermalProblem(initial, _testGpu, _cpuTempLimit, _gpuTempLimit);
                if (problem != null) return RejectStart(problem);
                _diskPaused = !(initial.Disk > 0 && initial.Disk < 70);
                ComputeThermalTargetsLocked();

                // Capture initial hardware snapshots
                var bat = LowLevelHardware.ReadBattery();
                _hasBattery = bat.HasBattery;
                _curBatAcOnline = bat.AcOnline;
                _startBatHealth = bat.HealthPct;
                _startBatFullMwh = bat.FullChargeCapacityMwh;
                _startBatDesignMwh = bat.DesignCapacityMwh;
                _startBatCharge = bat.ChargePct;
                _curBatHealth = bat.HealthPct;
                _lastLoggedBatHealth = bat.HealthPct;
                _curBatFullMwh = bat.FullChargeCapacityMwh;
                _curBatCharge = bat.ChargePct;


                var specs = _hw.GetSpecsSnapshot(false);
                _hasDiscreteGpu = ProbeDiscreteGpu(out _primaryGpuName);
                var disks = specs.ContainsKey("disks") ? specs["disks"] as List<Dictionary<string, object>> : null;
                if (disks != null && disks.Count > 0)
                {
                    _startDiskHealth = Convert.ToInt32(disks[0]["health"]);
                    _curDiskHealth = _startDiskHealth;
                    _lastLoggedDiskHealth = _startDiskHealth;
                    _primaryDiskName = Convert.ToString(disks[0]["name"] ?? "Ổ cứng chính");
                    _primaryDriveNum = disks[0].ContainsKey("driveNum") ? Convert.ToInt32(disks[0]["driveNum"]) : 0;
                }
                else
                {
                    _startDiskHealth = 100; _curDiskHealth = 100; _lastLoggedDiskHealth = 100; _primaryDriveNum = 0; _primaryDiskName = "Ổ cứng chính";
                }
                _curDiskSmartTemp = 0;

                _startedAt = DateTime.Now;
                _elapsedSec = 0;

                _diskReadGb = 0;
                _diskReadErrors = 0;
                _ramBitErrors = 0;
                _ramScannedGb = 0;
                _cpuMinT = 999; _cpuMaxT = 0; _cpuSumT = 0; _cpuTempSamples = 0;
                _gpuMinT = 999; _gpuMaxT = 0; _gpuSumT = 0; _gpuTempSamples = 0;
                _diskMaxT = 0;
                _thermalScalePct = 100;
                _diskThermalScalePct = 100;
                _thermalThrottleSec = 0;
                _thermalMode = _thermalControl ? "normal" : "off";
                _thermalStatusText = _thermalControl ? ("Mát mẻ · Giữ CPU ≤ " + _cpuTargetTemp + "°C") : "Tắt điều tiết (chỉ ngắt quá nhiệt)";
                Array.Clear(_keyHoldTicks, 0, _keyHoldTicks.Length);
                _stuckKeyName = "";
                _netOnline = ProbeActiveNetwork(out _netAdapterName);
                _netArmed = _netOnline;
                _netLastAdapter = _netOnline ? _netAdapterName : "";
                _netDownStreak = 0;
                _netDropCount = 0;
                _netLastDropTime = "";
                _netAlertDismissedWhileOffline = false;
                _pingMs = -1; _pingMinMs = 99999; _pingMaxMs = 0; _pingSumMs = 0; _pingSamples = 0; _pingFailCount = 0;
                _alertActive = false;
                _faultType = ""; _faultTitle = ""; _faultDetail = ""; _faultTime = "";
                _lastReportPath = "";
                _desktopAutoSaved = false;
                string machName = specs != null && specs.ContainsKey("machine") ? Convert.ToString(specs["machine"] ?? Environment.MachineName) : Environment.MachineName;
                string safeMach = string.Concat(machName.Split(Path.GetInvalidFileNameChars())).Replace(' ', '_');
                string desktopDir = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
                _desktopAutoReportPath = Path.Combine(desktopDir, string.Format("LapTool_BurnIn_AutoSave_{0}_{1:yyyyMMdd_HHmmss}.html", safeMach, _startedAt));
                _events.Clear();
                HookPowerEventsLocked();

                string logDir = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "logs");
                Directory.CreateDirectory(logDir);
                _checkpointPath = Path.Combine(logDir, "burnin_checkpoint_" + _startedAt.ToString("yyyyMMdd_HHmmss") + ".log");

                string netStartTxt = !_checkNetwork ? "Tắt giám sát" : (_netOnline ? ("Online (" + _netAdapterName + ")") : "Chờ kết nối");
                string gpuModeTxt = !_testGpu ? "Tắt test VGA (0% GPU)" : (_hasDiscreteGpu ? ("Card rời: " + _primaryGpuName) : ("VGA tích hợp: " + _primaryGpuName));
                string thermTxt = _thermalControl
                    ? ((_hasDiscreteGpu || _testGpu) ? string.Format("Bật (CPU≤{0}°C / GPU≤{1}°C)", _cpuTargetTemp, _gpuTargetTemp) : string.Format("Bật (CPU≤{0}°C)", _cpuTargetTemp))
                    : "Tắt";
                LogEvent(string.Format("Bắt đầu Treo Test ({0}) · Mức: {1} · {2} · Giữ mát: {3} · SSD đầu: {4}% · Pin đầu: {5} · Mạng: {6}",
                    FormatHms(_durationSec), GetIntensityLabel(_intensity), gpuModeTxt, thermTxt, _startDiskHealth, _hasBattery ? (_startBatHealth.ToString("0.0") + "%") : "Máy bàn", netStartTxt));

                if (_preventSleep)
                    SetThreadExecutionState(ES_SYSTEM_REQUIRED | ES_DISPLAY_REQUIRED);

                problem = ThermalProblem(_hw.BurnInReading, _testGpu, _cpuTempLimit, _gpuTempLimit);
                if (problem != null) { UnhookPowerEventsLocked(); return RejectStart(problem); }
                Interlocked.Exchange(ref _lastThermalTick, Stopwatch.GetTimestamp());
                _stopWorkers = false;
                _running = true;
                LaunchMixedWorkers();

                _tickTimer = new Timer(OnTick, null, 1000, 1000);
                _keyTimer = new Timer(OnKeyPoll, null, 1500, 500);
            }

            return new Dictionary<string, object>
            {
                { "ok", true },
                { "message", "Đã bắt đầu phiên Treo Test Máy! Chế độ chống ngủ màn hình đã kích hoạt." },
                { "state", GetState() }
            };
        }

        public Dictionary<string, object> Stop(string reason)
        {
            lock (_lock)
            {
                _alertActive = false;
                if (_running) StopInternal(string.IsNullOrEmpty(reason) ? "Dừng thủ công" : reason, true);
            }
            return new Dictionary<string, object> { { "ok", true }, { "state", GetState() } };
        }

        public Dictionary<string, object> AcknowledgeAlert()
        {
            lock (_lock)
            {
                _alertActive = false;
                // Neu user bam "Tat coi & Tiep tuc Treo Test" khi dang mat mang, cho toi khi co mang tro lai moi kich hoat lai bao dong lan tiep theo
                if (_faultType == "network" && !_netOnline)
                    _netAlertDismissedWhileOffline = true;
            }
            return new Dictionary<string, object> { { "ok", true }, { "state", GetState() } };
        }

        public Dictionary<string, object> OpenLastReport()
        {
            string p;
            lock (_lock) { p = _lastReportPath; }
            if (string.IsNullOrEmpty(p) || !File.Exists(p))
                return new Dictionary<string, object> { { "ok", false }, { "message", "Chưa có file báo cáo Treo Test." } };
            try { Process.Start(new ProcessStartInfo(p) { UseShellExecute = true }); } catch { }
            return new Dictionary<string, object> { { "ok", true }, { "path", p } };
        }

        private static string GetIntensityLabel(int level)
        {
            if (level == 0) return "Nhẹ (Êm ái)";
            if (level == 2) return "Tối đa (Nặng)";
            return "Vừa (Cân bằng)";
        }

        private void ComputeThermalTargetsLocked()
        {
            // Target ceilings keep laptop/PC cool & fans quiet well below hard fault limits
            if (_intensity == 0)
            {
                _cpuTargetTemp = Math.Max(50, Math.Min(65, _cpuTempLimit - 14));
                _gpuTargetTemp = Math.Max(48, Math.Min(62, _gpuTempLimit - 14));
                _diskTargetTemp = 58;
            }
            else if (_intensity == 2)
            {
                _cpuTargetTemp = Math.Max(60, Math.Min(82, _cpuTempLimit - 6));
                _gpuTargetTemp = Math.Max(58, Math.Min(78, _gpuTempLimit - 6));
                _diskTargetTemp = 70;
            }
            else
            {
                _cpuTargetTemp = Math.Max(55, Math.Min(74, _cpuTempLimit - 10));
                _gpuTargetTemp = Math.Max(52, Math.Min(70, _gpuTempLimit - 10));
                _diskTargetTemp = 64;
            }
        }

        private void LaunchMixedWorkers()
        {
            _workers.Clear();
            int level = _intensity;
            int logical = Math.Max(1, Environment.ProcessorCount);

            // 1. Realistic CPU Worker with 3 levels + Dynamic Thermal Governor
            int cpuThreads = level == 0 ? Math.Max(1, logical / 4)
                           : level == 2 ? Math.Max(1, (int)Math.Round(logical * 0.85))
                           : Math.Max(1, logical / 2);
            int burstSec = level == 0 ? 8 : (level == 2 ? 20 : 10);
            int burstDuty = level == 0 ? 36 : (level == 2 ? 90 : 62);
            int cruiseDuty = level == 0 ? 20 : (level == 2 ? 75 : 38);

            for (int t = 0; t < cpuThreads; t++)
            {
                var th = new Thread(() =>
                {
                    double a = 1.00013, b = 1.00027;
                    var sw = Stopwatch.StartNew();
                    while (!_stopWorkers)
                    {
                        int scalePct = _thermalScalePct;
                        if (scalePct <= 5 || ThermalTickExpired())
                        {
                            // Active cooldown pause to drop temp & quiet fans quickly
                            Thread.Sleep(250);
                            continue;
                        }

                        int phase = (int)(sw.Elapsed.TotalSeconds % 120);
                        int baseBusy = phase < burstSec ? burstDuty : cruiseDuty;
                        int effBusy = Math.Max(5, (baseBusy * scalePct) / 100);
                        int effIdle = Math.Max(10, 100 - effBusy);
                        if (scalePct < 50) effIdle += (50 - scalePct); // extra breathing room when cooling

                        var slice = Stopwatch.StartNew();
                        while (slice.ElapsedMilliseconds < effBusy && !_stopWorkers)
                        {
                            for (int k = 0; k < 15000; k++) { a = Math.Sqrt(Math.Abs(a * b) + 1.001); if (a > 1e9) a = 1.00013; }
                        }
                        if (!_stopWorkers) Thread.Sleep(effIdle);
                    }
                }) { IsBackground = true, Priority = ThreadPriority.BelowNormal, Name = "LapTool_BurnIn_CPU_" + t };
                _workers.Add(th); th.Start();
            }

            // 2. Realistic RAM Verification Worker (3 levels + thermal pacing)
            double ramFrac = level == 0 ? 0.15 : (level == 2 ? 0.48 : 0.28);
            double ramCapMb = level == 0 ? 512 : (level == 2 ? 2560 : 1024);
            double ramMinMb = level == 2 ? 256 : 128;
            int ramBlockSleep = level == 0 ? 450 : (level == 2 ? 60 : 250);
            int ramPassSleep = level == 0 ? 1200 : (level == 2 ? 250 : 700);

            var ramTh = new Thread(() =>
            {
                try
                {
                    ulong tot, avail;
                    HardwareService.GetPhysRamUsage(out tot, out avail);
                    double mb = Math.Max(ramMinMb, Math.Min(ramCapMb, (avail / 1048576.0) * ramFrac));
                    int chunksCount = Math.Max(2, (int)(mb / 32));
                    int words = (32 * 1024 * 1024) / 8;
                    var blocks = new List<ulong[]>();
                    for (int i = 0; i < chunksCount && !_stopWorkers; i++)
                    {
                        try { blocks.Add(new ulong[words]); } catch (OutOfMemoryException) { break; }
                    }
                    ulong[] pats = new ulong[] { 0x5555555555555555UL, 0xAAAAAAAAAAAAAAAAUL, 0xA5A5A5A55A5A5A5AUL };
                    int pIdx = 0;
                    while (!_stopWorkers && blocks.Count > 0)
                    {
                        ulong pat = pats[pIdx++ % pats.Length];
                        foreach (var blk in blocks)
                        {
                            if (_stopWorkers) break;
                            while (!_stopWorkers && (_thermalScalePct <= 5 || ThermalTickExpired())) Thread.Sleep(400);
                            if (_stopWorkers) break;

                            for (int i = 0; i < blk.Length; i++) blk[i] = pat;
                            for (int i = 0; i < blk.Length; i++)
                            {
                                if (blk[i] != pat) Interlocked.Increment(ref _ramBitErrors);
                            }
                            lock (_lock) { _ramScannedGb += 0.0625; }
                            int sc = Math.Max(20, _thermalScalePct);
                            Thread.Sleep((ramBlockSleep * 100) / sc);
                        }
                        int scPass = Math.Max(20, _thermalScalePct);
                        Thread.Sleep((ramPassSleep * 100) / scPass);
                    }
                }
                catch { }
            }) { IsBackground = true, Priority = ThreadPriority.BelowNormal, Name = "LapTool_BurnIn_RAM" };
            _workers.Add(ramTh); ramTh.Start();

            // 3. Gentle Zero-Write SSD Read Worker (3 levels + SSD thermal pacing, 0 TBW wear!)
            uint diskChunk = level == 0 ? (256u * 1024u) : (512u * 1024u);
            int diskBaseSleep = level == 0 ? 22 : (level == 2 ? 2 : 10);

            var diskTh = new Thread(() =>
            {
                const uint GENERIC_READ = 0x80000000, FILE_SHARE_RW = 0x03, OPEN_EXISTING = 3, FLAGS = 0x28000000;
                uint chunk = diskChunk;
                string dev = @"\\.\PhysicalDrive" + _primaryDriveNum;
                SafeFileHandle h = CreateFile(dev, GENERIC_READ, FILE_SHARE_RW, IntPtr.Zero, OPEN_EXISTING, FLAGS, IntPtr.Zero);
                if (h == null || h.IsInvalid) return;

                IntPtr raw = Marshal.AllocHGlobal((int)chunk + 4096);
                IntPtr aligned = new IntPtr(((raw.ToInt64() + 4095) & ~4095L));
                try
                {
                    using (h)
                    {
                        long pos = 0, dummy;
                        while (!_stopWorkers)
                        {
                            int dScale = _diskThermalScalePct;
                            if (ThermalTickExpired() || _diskPaused || dScale <= 5 || _thermalScalePct <= 5)
                            {
                                Thread.Sleep(300);
                                continue;
                            }

                            uint nRead;
                            if (!ReadFile(h, aligned, chunk, out nRead, IntPtr.Zero))
                            {
                                int err = Marshal.GetLastWin32Error();
                                if (err == 38 || err == 87 || err == 131)
                                {
                                    pos = 0; SetFilePointerEx(h, 0, out dummy, 0);
                                }
                                else
                                {
                                    Interlocked.Increment(ref _diskReadErrors);
                                    pos += chunk;
                                    SetFilePointerEx(h, pos, out dummy, 0);
                                }
                            }
                            else if (nRead > 0)
                            {
                                pos += nRead;
                                lock (_lock) { _diskReadGb += nRead / 1073741824.0; }
                                if (pos > 32L * 1024 * 1024 * 1024) { pos = 0; SetFilePointerEx(h, 0, out dummy, 0); }
                            }
                            int sleepMs = Math.Max(diskBaseSleep, (diskBaseSleep * 100) / Math.Max(15, dScale));
                            Thread.Sleep(sleepMs);
                        }
                    }
                }
                finally { Marshal.FreeHGlobal(raw); }
            }) { IsBackground = true, Priority = ThreadPriority.BelowNormal, Name = "LapTool_BurnIn_Disk" };
            _workers.Add(diskTh); diskTh.Start();
        }

        private void OnKeyPoll(object state)
        {
            if (!_running || !_checkStuckKey) return;
            try
            {
                // Ignore mouse buttons (1..6) and lock toggles (Caps 0x14, Num 0x90, Scroll 0x91)
                for (int vk = 8; vk <= 222; vk++)
                {
                    if (vk == 0x14 || vk == 0x90 || vk == 0x91 || vk == 0xA0 || vk == 0xA1 || vk == 0xA2 || vk == 0xA3 || vk == 0xA4 || vk == 0xA5)
                        continue;
                    bool down = (GetAsyncKeyState(vk) & 0x8000) != 0;
                    if (down)
                    {
                        _keyHoldTicks[vk]++;
                        if (_keyHoldTicks[vk] >= 10) // held continuously >= 5 seconds!
                        {
                            string kName = ((System.Windows.Forms.Keys)vk).ToString();
                            TriggerFault("key", "PHÁT HIỆN KẸT PHÍM (" + kName + ")", "Phím [" + kName + "] bị giữ dính liên tục trên 5 giây trong lúc treo máy — nghi ngờ chập hoặc kẹt mạch bàn phím!");
                            return;
                        }
                    }
                    else
                    {
                        _keyHoldTicks[vk] = 0;
                    }
                }
            }
            catch { }
        }

        private void OnTick(object state)
        {
            lock (_lock)
            {
                if (!_running) return;
                _elapsedSec++;

                if (_preventSleep && (_elapsedSec % 30 == 0))
                    SetThreadExecutionState(ES_SYSTEM_REQUIRED | ES_DISPLAY_REQUIRED);

                var sample = _hw.BurnInReading;
                string problem = ThermalTickExpired() ? "Giám sát nhiệt bị gián đoạn." : ThermalProblem(sample, _testGpu, _cpuTempLimit, _gpuTempLimit);
                if (problem != null)
                {
                    _stopWorkers = true;
                    if (sample != null)
                    {
                        if (sample.Cpu > _cpuMaxT) _cpuMaxT = sample.Cpu;
                        if (sample.Gpu > _gpuMaxT) _gpuMaxT = sample.Gpu;
                    }
                    TriggerFaultLocked("temp", "Dừng tải để bảo vệ máy", problem);
                    return;
                }
                Interlocked.Exchange(ref _lastThermalTick, Stopwatch.GetTimestamp());
                double ct = sample.Cpu, gt = sample.Gpu, dt = sample.Disk;
                _diskPaused = !(dt > 0 && dt < (_diskPaused ? 65 : 70));
                if (ct > 0) { if (ct < _cpuMinT) _cpuMinT = ct; if (ct > _cpuMaxT) _cpuMaxT = ct; _cpuSumT += ct; _cpuTempSamples++; }
                if (gt > 0) { if (gt < _gpuMinT) _gpuMinT = gt; if (gt > _gpuMaxT) _gpuMaxT = gt; _gpuSumT += gt; _gpuTempSamples++; }
                if (dt > 0 && dt > _diskMaxT) _diskMaxT = dt;

                // Dynamic Thermal Governor (prevents overheating & loud fan spikes)
                if (_thermalControl)
                {
                    bool nearHardCut = (ct > 0 && ct >= _cpuTempLimit - 3) || (gt > 0 && gt >= _gpuTempLimit - 3);
                    bool hotFast = (ct > 0 && ct >= _cpuTargetTemp + 4) || (gt > 0 && gt >= _gpuTargetTemp + 4);
                    bool aboveTarget = (ct > 0 && ct >= _cpuTargetTemp) || (gt > 0 && gt >= _gpuTargetTemp);
                    bool coolEnough = (ct <= 0 || ct <= _cpuTargetTemp - 4) && (gt <= 0 || gt <= _gpuTargetTemp - 4);

                    if (nearHardCut)
                    {
                        _thermalScalePct = 0;
                        _thermalMode = "cooldown";
                        _thermalStatusText = "Tạm nghỉ làm mát (sát ngưỡng cắt)";
                        _thermalThrottleSec++;
                    }
                    else if (hotFast)
                    {
                        _thermalScalePct = Math.Max(12, _thermalScalePct - 18);
                        _thermalMode = "throttling";
                        _thermalStatusText = string.Format("Hạ tải ({0}%) để giữ mát & êm quạt", _thermalScalePct);
                        _thermalThrottleSec++;
                    }
                    else if (aboveTarget)
                    {
                        _thermalScalePct = Math.Max(18, _thermalScalePct - 8);
                        _thermalMode = "throttling";
                        _thermalStatusText = string.Format("Điều tiết ({0}%) giữ CPU ≤ {1}°C", _thermalScalePct, _cpuTargetTemp);
                        _thermalThrottleSec++;
                    }
                    else if (coolEnough)
                    {
                        if (_thermalScalePct < 100)
                        {
                            _thermalScalePct = Math.Min(100, _thermalScalePct + 4);
                            if (_thermalScalePct >= 98)
                            {
                                _thermalScalePct = 100;
                                _thermalMode = "normal";
                                _thermalStatusText = "Mát mẻ · Quạt êm";
                            }
                            else
                            {
                                _thermalMode = "recovering";
                                _thermalStatusText = string.Format("Nhiệt đã dịu · Tăng tải nhẹ ({0}%)", _thermalScalePct);
                            }
                        }
                        else
                        {
                            _thermalMode = "normal";
                            _thermalStatusText = "Mát mẻ · Quạt êm";
                        }
                    }
                    else
                    {
                        // Hysteresis deadband [target-4, target): hold current scale steady so fan doesn't oscillate
                        if (_thermalScalePct < 100)
                        {
                            _thermalMode = "throttling";
                            _thermalStatusText = string.Format("Giữ ổn định ({0}%) · Quạt êm", _thermalScalePct);
                        }
                        else
                        {
                            _thermalMode = "normal";
                            _thermalStatusText = "Mát mẻ · Quạt êm";
                        }
                    }

                    // Independent SSD thermal throttling so NVMe stays cool
                    if (dt > 0 && dt >= _diskTargetTemp + 4)
                        _diskThermalScalePct = Math.Max(10, _diskThermalScalePct - 20);
                    else if (dt > 0 && dt >= _diskTargetTemp)
                        _diskThermalScalePct = Math.Max(20, _diskThermalScalePct - 10);
                    else if (dt <= 0 || dt <= _diskTargetTemp - 4)
                        _diskThermalScalePct = Math.Min(100, _diskThermalScalePct + 5);
                }
                else
                {
                    _thermalScalePct = 100;
                    _diskThermalScalePct = 100;
                    _thermalMode = "off";
                    _thermalStatusText = "Tắt điều tiết (chỉ ngắt quá nhiệt)";
                }

                // RAM & Disk read errors
                if (Interlocked.Read(ref _ramBitErrors) > 0)
                {
                    TriggerFaultLocked("ram", "PHÁT HIỆN LỖI BIT RAM (" + _ramBitErrors + " lỗi)", "Phát hiện sai lệch dữ liệu trên vùng nhớ vật lý — thanh RAM có dấu hiệu lỗi chip nhớ hoặc tiếp xúc kém!");
                    return;
                }
                if (Interlocked.Read(ref _diskReadErrors) > 0)
                {
                    TriggerFaultLocked("disk", "PHÁT HIỆN LỖI ĐỌC Ổ CỨNG (" + _diskReadErrors + " lỗi)", "Ổ cứng " + _primaryDiskName + " phát sinh lỗi đọc Direct I/O — nghi ngờ Bad Sector hoặc lỗi mạch NAND!");
                    return;
                }

                // Live Network Connection Monitor (every 1s when armed or checking)
                string curNetName;
                bool nowOnline = ProbeActiveNetwork(out curNetName);
                _netOnline = nowOnline;
                if (nowOnline)
                {
                    _netAdapterName = curNetName;
                    _netLastAdapter = curNetName;
                    _netDownStreak = 0;
                    if (_netAlertDismissedWhileOffline)
                    {
                        _netAlertDismissedWhileOffline = false;
                        if (_faultType == "network" && !_alertActive)
                        {
                            _faultType = ""; _faultTitle = ""; _faultDetail = "";
                        }
                        LogEvent("✔ Kết nối mạng đã khôi phục (" + curNetName + ") — tự động bật lại giám sát rớt mạng.");
                    }
                    if (!_netArmed)
                    {
                        _netArmed = true;
                        if (_checkNetwork)
                            LogEvent("📡 Đã nhận kết nối mạng (" + curNetName + ") — kích hoạt giám sát rớt mạng.");
                    }
                }
                else
                {
                    _netAdapterName = "";
                    if (_checkNetwork && _netArmed && !_netAlertDismissedWhileOffline && !_alertActive)
                    {
                        _netDownStreak++;
                        if (_netDownStreak >= 3) // Mat mang lien tuc >= 3 giay -> Hu coi bao dong!
                        {
                            _netDropCount++;
                            _netLastDropTime = DateTime.Now.ToString("HH:mm:ss dd/MM/yyyy");
                            string lostAdapter = string.IsNullOrEmpty(_netLastAdapter) ? "Wi-Fi / LAN" : _netLastAdapter;
                            _alertActive = true;
                            _faultType = "network";
                            _faultTitle = "MẤT KẾT NỐI MẠNG (" + lostAdapter + ")";
                            _faultDetail = string.Format("Kết nối mạng [{0}] đã bị tắt hoặc rớt kết nối trong lúc đang Treo Test (lần #{1} tại mốc {2}) — kiểm tra card Wi-Fi/cáp mạng hoặc Router!",
                                lostAdapter, _netDropCount, FormatHms(_elapsedSec));
                            _faultTime = _netLastDropTime;
                            LogEvent("[BÁO ĐỘNG MẠNG] " + _faultTitle + " — " + _faultDetail);
                            WriteCheckpointLocked();

                        }
                    }
                }

                // Realtime Ping monitor every 5s (non-blocking)
                if (_netOnline && (_elapsedSec == 1 || _elapsedSec % 5 == 0))
                {
                    PollPingAsync();
                }

                // Realtime Battery poll every 10s (non-blocking: tracks wear, mWh, & low-battery Desktop auto-save)
                if (_hasBattery && (_elapsedSec % 10 == 0))
                {
                    PollBatteryAsync(_elapsedSec);
                }

                // Realtime SMART disk health & temp poll every 30s (non-blocking)
                if (_elapsedSec % 30 == 0)
                {
                    PollDiskSmartAsync();
                }

                // Every 5 minutes: write checkpoint
                if (_elapsedSec % 300 == 0)
                {
                    WriteCheckpointLocked();
                }

                // Completed full duration!
                if (_elapsedSec >= _durationSec)
                {
                    StopInternal("Hoàn tất trọn vẹn phiên Treo Test (" + FormatHms(_durationSec) + ")", true);
                }
            }
        }

        private void TriggerFault(string type, string title, string detail)
        {
            lock (_lock) { TriggerFaultLocked(type, title, detail); }
        }

        private void TriggerFaultLocked(string type, string title, string detail)
        {
            if (!_running) return;
            _alertActive = true;
            _faultType = type;
            _faultTitle = title;
            _faultDetail = detail;
            _faultTime = DateTime.Now.ToString("HH:mm:ss dd/MM/yyyy");
            if (type == "key") _stuckKeyName = title;
            LogEvent("[LỖI] " + title + " — " + detail);
            EnsureNativeFallbackAlarmLocked();
            StopInternal("Dừng khẩn cấp do phát hiện lỗi: " + title, true);
        }

        private static string ReportPercent(double start, double current, int precision)
        {
            double value = Math.Round(current, precision);
            string text = value.ToString("F" + precision) + "%";
            return value < Math.Round(start, precision)
                ? "<strong style='color:#a14100;background:#fff1ce;padding:2px 5px'>↓ " + text + "</strong>" : text;
        }

        private bool AudibleFault()
        {
            return _soundAlert && (_faultType == "temp" || _faultType == "ram" || _faultType == "disk");
        }

        private void EnsureNativeFallbackAlarmLocked()
        {
            if (!AudibleFault()) return;
            if (_nativeAlarmThread != null && _nativeAlarmThread.IsAlive) return;
            _nativeAlarmThread = new Thread(() =>
            {
                try
                {
                    while (true)
                    {
                        bool active, snd;
                        double idleSec;
                        lock (_lock)
                        {
                            active = _alertActive;
                            snd = AudibleFault();
                            idleSec = (DateTime.UtcNow - _lastStatePolledUtc).TotalSeconds;
                        }
                        if (!active || !snd) break;
                        // Chi phat Beep he thong C# du phong neu giao dien WebView2 dang an/tam ngung poll > 3.5s
                        if (idleSec > 3.5)
                        {
                            try { Console.Beep(1100, 220); Console.Beep(1560, 260); } catch { }
                        }
                        Thread.Sleep(900);
                    }
                }
                catch { }
            }) { IsBackground = true, Name = "LapTool_BurnIn_NativeAlarm" };
            _nativeAlarmThread.Start();
        }

        private static bool ProbeActiveNetwork(out string adapterSummary)
        {
            adapterSummary = "";
            try
            {
                if (!NetworkInterface.GetIsNetworkAvailable())
                    return false;

                string fallbackNoGw = "";
                foreach (var ni in NetworkInterface.GetAllNetworkInterfaces())
                {
                    if (ni == null || ni.OperationalStatus != OperationalStatus.Up) continue;
                    var t = ni.NetworkInterfaceType;
                    if (t == NetworkInterfaceType.Loopback || t == NetworkInterfaceType.Tunnel) continue;

                    string desc = ((ni.Description ?? "") + " " + (ni.Name ?? "")).ToUpperInvariant();
                    bool isVirtual = desc.Contains("VIRTUAL") || desc.Contains("HYPER-V") || desc.Contains("VETHERNET")
                                  || desc.Contains("VMWARE") || desc.Contains("VBOX") || desc.Contains("LOOPBACK")
                                  || desc.Contains("NPCAP") || desc.Contains("WSL");

                    IPInterfaceProperties ipProps;
                    try { ipProps = ni.GetIPProperties(); } catch { continue; }
                    if (ipProps == null) continue;

                    bool hasValidIp = false;
                    foreach (var ua in ipProps.UnicastAddresses)
                    {
                        if (ua == null || ua.Address == null) continue;
                        if (ua.Address.AddressFamily == AddressFamily.InterNetwork)
                        {
                            byte[] b = ua.Address.GetAddressBytes();
                            if (b.Length == 4 && b[0] != 127 && !(b[0] == 169 && b[1] == 254))
                            {
                                hasValidIp = true;
                                break;
                            }
                        }
                        else if (ua.Address.AddressFamily == AddressFamily.InterNetworkV6 && !ua.Address.IsIPv6LinkLocal && !IPAddress.IsLoopback(ua.Address))
                        {
                            hasValidIp = true;
                            break;
                        }
                    }
                    if (!hasValidIp) continue;

                    bool hasGateway = false;
                    foreach (var gw in ipProps.GatewayAddresses)
                    {
                        if (gw == null || gw.Address == null) continue;
                        string gs = gw.Address.ToString();
                        if (gs != "0.0.0.0" && gs != "::")
                        {
                            hasGateway = true;
                            break;
                        }
                    }

                    string kind = t == NetworkInterfaceType.Wireless80211 ? "Wi-Fi"
                                : (t == NetworkInterfaceType.Ethernet || t == NetworkInterfaceType.GigabitEthernet || t == NetworkInterfaceType.FastEthernetT) ? "LAN"
                                : "Mạng";
                    string cleanDesc = (ni.Description ?? ni.Name ?? kind).Trim();
                    if (cleanDesc.Length > 34) cleanDesc = cleanDesc.Substring(0, 34).Trim() + "…";
                    long mbps = ni.Speed > 0 ? (ni.Speed / 1000000L) : 0;
                    string label = mbps > 0 && mbps <= 100000 ? string.Format("{0} ({1} · {2} Mbps)", kind, cleanDesc, mbps) : string.Format("{0} ({1})", kind, cleanDesc);

                    if (hasGateway && !isVirtual)
                    {
                        adapterSummary = label;
                        return true;
                    }
                    if (hasGateway && string.IsNullOrEmpty(fallbackNoGw))
                        fallbackNoGw = label;
                    else if (!isVirtual && string.IsNullOrEmpty(fallbackNoGw) && (t == NetworkInterfaceType.Wireless80211 || t == NetworkInterfaceType.Ethernet))
                        fallbackNoGw = label;
                }

                if (!string.IsNullOrEmpty(fallbackNoGw))
                {
                    adapterSummary = fallbackNoGw;
                    return true;
                }
            }
            catch { }
            return false;
        }

        private void PollPingAsync()
        {
            if (Interlocked.CompareExchange(ref _pingInFlight, 1, 0) != 0) return;
            ThreadPool.QueueUserWorkItem(_ =>
            {
                try
                {
                    int ms = -1;
                    string[] targets = new[] { "1.1.1.1", "8.8.8.8" };
                    using (var ping = new Ping())
                    {
                        foreach (var host in targets)
                        {
                            try
                            {
                                var reply = ping.Send(host, 1200);
                                if (reply != null && reply.Status == IPStatus.Success)
                                {
                                    ms = (int)Math.Max(1, reply.RoundtripTime);
                                    break;
                                }
                            }
                            catch { }
                        }
                    }

                    lock (_lock)
                    {
                        if (!_running) return;
                        _pingMs = ms;
                        if (ms > 0)
                        {
                            if (ms < _pingMinMs) _pingMinMs = ms;
                            if (ms > _pingMaxMs) _pingMaxMs = ms;
                            _pingSumMs += ms;
                            _pingSamples++;
                        }
                        else if (_netOnline)
                        {
                            _pingFailCount++;
                        }
                    }
                }
                catch { }
                finally { Interlocked.Exchange(ref _pingInFlight, 0); }
            });
        }

        private void PollBatteryAsync(int tickSec)
        {
            if (Interlocked.CompareExchange(ref _batPollInFlight, 1, 0) != 0) return;
            ThreadPool.QueueUserWorkItem(_ =>
            {
                try
                {
                    var b = LowLevelHardware.ReadBattery();
                    lock (_lock)
                    {
                        if (!_running) return;
                        _curBatAcOnline = b.AcOnline;
                        if (b.HealthPct > 0) _curBatHealth = b.HealthPct;
                        if (b.FullChargeCapacityMwh > 0) _curBatFullMwh = b.FullChargeCapacityMwh;
                        _curBatCharge = b.ChargePct;

                        // Log realtime khi do chai pin giam (vd: 100% -> 99%)
                        if (_curBatHealth > 0 && Math.Round(_curBatHealth, 1) < Math.Round(_lastLoggedBatHealth, 1))
                        {
                            LogEvent(string.Format("🔋 Độ chai pin thay đổi: {0:0.1}% → {1:0.1}% ({2:N0} → {3:N0} mWh)",
                                _lastLoggedBatHealth, _curBatHealth, _startBatFullMwh, _curBatFullMwh));
                            _lastLoggedBatHealth = _curBatHealth;
                        }

                        // Tu dong luu bao cao ra Desktop khi pin yeu (tranh mat bao cao neu het pin tat nguon)
                        if (!b.AcOnline && _curBatCharge > 0 && _curBatCharge <= 15)
                        {
                            bool criticalLow = _curBatCharge <= 8;
                            bool shouldSave = !_desktopAutoSaved || (criticalLow && (tickSec % 20 == 0)) || (!criticalLow && (tickSec % 60 == 0));
                            if (shouldSave)
                            {
                                bool firstTime = !_desktopAutoSaved;
                                string reason = string.Format("Tự động lưu phòng hết pin tắt nguồn (Pin còn {0:0}% · {1:0.1}% · {2:N0} mWh)",
                                    _curBatCharge, _curBatHealth, _curBatFullMwh);
                                if (firstTime)
                                    LogEvent("💾 Pin yếu còn " + _curBatCharge.ToString("0") + "% (không cắm sạc) — tự động lưu báo cáo ra Desktop!");
                                string saved = GenerateHtmlReportLocked(reason, _desktopAutoReportPath);
                                if (!string.IsNullOrEmpty(saved))
                                {
                                    _desktopAutoSaved = true;
                                    _lastReportPath = saved;
                                }
                            }
                        }

                    }
                }
                catch { }
                finally { Interlocked.Exchange(ref _batPollInFlight, 0); }
            });
        }

        private void PollDiskSmartAsync()
        {
            if (Interlocked.CompareExchange(ref _smartPollInFlight, 1, 0) != 0) return;
            ThreadPool.QueueUserWorkItem(_ =>
            {
                try
                {
                    int targetDrive;
                    lock (_lock) { targetDrive = _primaryDriveNum; }

                    var detected = DiskHealthLib.DriveDetector.Enumerate();
                    if (detected == null || detected.Count == 0) return;
                    var targetPd = detected.FirstOrDefault(pd => pd != null && pd.Index == targetDrive) ?? detected[0];

                    var rep = DiskHealthLib.DiskService.Read(targetPd);
                    if (rep == null || !string.IsNullOrEmpty(rep.Error)) return;

                    int newHealth = rep.Health > 0 ? (int)Math.Round(rep.Health) : -1;
                    double smartTemp = (rep.TempC.HasValue && rep.TempC.Value > 0) ? rep.TempC.Value : 0;

                    lock (_lock)
                    {
                        if (!_running) return;
                        if (smartTemp > 0)
                        {
                            _curDiskSmartTemp = smartTemp;
                            if (smartTemp > _diskMaxT) _diskMaxT = smartTemp;
                        }
                        if (newHealth > 0)
                        {
                            _curDiskHealth = newHealth;
                            if (newHealth < _lastLoggedDiskHealth)
                            {
                                LogEvent(string.Format("💾 Sức khỏe SMART ổ {0} giảm: {1}% → {2}%", _primaryDiskName, _lastLoggedDiskHealth, newHealth));
                                _lastLoggedDiskHealth = newHealth;
                                WriteCheckpointLocked();
                            }
                        }
                    }
                }
                catch { }
                finally { Interlocked.Exchange(ref _smartPollInFlight, 0); }
            });
        }

        private void HookPowerEventsLocked()
        {
            if (_powerEventsHooked) return;
            try
            {
                SystemEvents.PowerModeChanged += OnPowerModeChanged;
                SystemEvents.SessionEnding += OnSessionEnding;
                _powerEventsHooked = true;
            }
            catch { }
        }

        private void UnhookPowerEventsLocked()
        {
            if (!_powerEventsHooked) return;
            try
            {
                SystemEvents.PowerModeChanged -= OnPowerModeChanged;
                SystemEvents.SessionEnding -= OnSessionEnding;
            }
            catch { }
            _powerEventsHooked = false;
        }

        private void OnPowerModeChanged(object sender, PowerModeChangedEventArgs e)
        {
            if (e.Mode != PowerModes.Suspend) return;
            SaveEmergencyDesktopReport("Tự động lưu trước khi máy ngủ đông / hết pin tắt nguồn");
        }

        private void OnSessionEnding(object sender, SessionEndingEventArgs e)
        {
            SaveEmergencyDesktopReport("Tự động lưu trước khi Windows tắt nguồn (" + e.Reason + ")");
        }

        private void SaveEmergencyDesktopReport(string reason)
        {
            lock (_lock)
            {
                if (!_running) return;
                try
                {
                    if (_hasBattery)
                    {
                        var b = LowLevelHardware.ReadBattery();
                        _curBatAcOnline = b.AcOnline;
                        if (b.HealthPct > 0) _curBatHealth = b.HealthPct;
                        if (b.FullChargeCapacityMwh > 0) _curBatFullMwh = b.FullChargeCapacityMwh;
                        _curBatCharge = b.ChargePct;
                    }
                    LogEvent("⚡ " + reason + " — Đã lưu báo cáo ra Desktop!");
                    WriteCheckpointLocked();
                    string saved = GenerateHtmlReportLocked(reason, _desktopAutoReportPath);
                    if (!string.IsNullOrEmpty(saved))
                    {
                        _desktopAutoSaved = true;
                        _lastReportPath = saved;
                    }
                }
                catch { }
            }
        }

        private void StopInternal(string why, bool generateReport)
        {
            _running = false;
            _stopWorkers = true;
            UnhookPowerEventsLocked();
            try { if (_tickTimer != null) { _tickTimer.Dispose(); _tickTimer = null; } } catch { }
            try { if (_keyTimer != null) { _keyTimer.Dispose(); _keyTimer = null; } } catch { }


            if (_hasBattery)
            {
                try
                {
                    var b = LowLevelHardware.ReadBattery();
                    _curBatAcOnline = b.AcOnline;
                    if (b.HealthPct > 0) _curBatHealth = b.HealthPct;
                    if (b.FullChargeCapacityMwh > 0) _curBatFullMwh = b.FullChargeCapacityMwh;
                    _curBatCharge = b.ChargePct;
                }
                catch { }
            }

            LogEvent(why);
            WriteCheckpointLocked();

            if (generateReport)
                _lastReportPath = GenerateHtmlReportLocked(why, null);
        }

        private void LogEvent(string msg)
        {
            _events.Add("[" + DateTime.Now.ToString("HH:mm:ss") + "] " + msg);
        }

        private void WriteCheckpointLocked()
        {
            try
            {
                if (string.IsNullOrEmpty(_checkpointPath)) return;
                string gpuCheckpoint = _hasDiscreteGpu ? string.Format(CultureInfo.InvariantCulture, "{0:0.0}C", _gpuMaxT) : "Skipped(Office)";
                string line = string.Format(CultureInfo.InvariantCulture,
                    "[{0:yyyy-MM-dd HH:mm:ss}] Level={1} | Elapsed={2} | Scale={3}% | CPU_Max={4:0.0}C | GPU_Max={5} | SSD={6}% (MaxT={7:0}C, Err={8}) | RAM_Err={9} | Bat={10:0.1}% ({11:0}%) | Net={12} (Drops={13})",
                    DateTime.Now, GetIntensityLabel(_intensity), FormatHms(_elapsedSec), _thermalScalePct, _cpuMaxT, gpuCheckpoint, _curDiskHealth, _diskMaxT, _diskReadErrors, _ramBitErrors, _curBatHealth, _curBatCharge,
                    _netOnline ? "Online" : "Offline", _netDropCount);
                File.AppendAllText(_checkpointPath, line + Environment.NewLine, Encoding.UTF8);
            }
            catch { }
        }

        private string GenerateHtmlReportLocked(string why, string customPath)
        {
            try
            {
                var sp = _hw.GetSpecsSnapshot(false);
                string machine = Convert.ToString(sp["machine"] ?? Environment.MachineName);
                string file = customPath;
                if (string.IsNullOrEmpty(file))
                {
                    string dir = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "reports");
                    Directory.CreateDirectory(dir);
                    string safeM = string.Concat(machine.Split(Path.GetInvalidFileNameChars())).Replace(' ', '_');
                    file = Path.Combine(dir, string.Format("LapTool_BurnIn_{0}_{1:yyyyMMdd_HHmmss}.html", safeM, DateTime.Now));
                }
                else
                {
                    string parent = Path.GetDirectoryName(file);
                    if (!string.IsNullOrEmpty(parent)) Directory.CreateDirectory(parent);
                }

                bool complete = _elapsedSec >= _durationSec && _cpuTempSamples > 0 && _ramScannedGb > 0
                    && _diskReadGb > 0 && !_diskPaused && (!_testGpu || _gpuTempSamples > 0);
                bool passed = complete && _curDiskHealth >= _startDiskHealth && string.IsNullOrEmpty(_faultType) && _ramBitErrors == 0 && _diskReadErrors == 0;
                double cpuAvg = _cpuTempSamples > 0 ? (_cpuSumT / _cpuTempSamples) : 0;
                double gpuAvg = _gpuTempSamples > 0 ? (_gpuSumT / _gpuTempSamples) : 0;

                var sb = new StringBuilder(8192);
                sb.AppendLine("<!DOCTYPE html><html lang='vi'><head><meta charset='utf-8'><title>Báo Cáo Treo Test Máy - LapTool</title>");
                sb.AppendLine("<style>body{font-family:'Segoe UI',system-ui,sans-serif;background:#eef2f7;color:#111827;margin:0;padding:24px} .sheet{max-width:900px;margin:0 auto;background:#fff;border-radius:14px;padding:28px;box-shadow:0 8px 30px rgba(0,0,0,.08)} .verdict{padding:14px 18px;border-radius:10px;font-size:17px;font-weight:700;margin:14px 0} .pass{background:#dcfce7;color:#166534;border:1px solid #86efac} .fail{background:#fee2e2;color:#991b1b;border:1px solid #fca5a5} table{width:100%;border-collapse:collapse;margin:12px 0;font-size:13.5px} th,td{padding:8px 10px;border-bottom:1px solid #e2e8f0;text-align:left} th{background:#f8fafc;color:#475569} pre{background:#0f172a;color:#e2e8f0;padding:12px;border-radius:8px;font-size:12px;overflow:auto}</style></head><body><div class='sheet'>");
                sb.AppendFormat("<h1 style='margin:0;color:#0d63c9'>BÁO CÁO TREO TEST MÁY (BURN-IN) — LapTool</h1><div style='color:#475569;margin-top:4px'>Thiết bị: <b>{0}</b> · Mức tải: <b>{1}</b> · Giữ mát êm quạt: <b>{2}</b> · Bắt đầu: {3:dd/MM/yyyy HH:mm:ss} · Thời lượng đã chạy: <b>{4}</b> / {5}</div>",
                    Html(machine), Html(GetIntensityLabel(_intensity)),
                    _thermalControl ? string.Format("Bật (mục tiêu CPU≤{0}°C · điều tiết {1}s)", _cpuTargetTemp, _thermalThrottleSec) : "Tắt",
                    _startedAt, FormatHms(_elapsedSec), FormatHms(_durationSec));
                sb.AppendFormat("<div class='verdict {0}'>{1}</div>",
                    passed ? "pass" : "fail",
                    passed ? ("Hoàn tất phiên, chưa ghi nhận lỗi · " + Html(why))
                        : string.IsNullOrEmpty(_faultType) ? ("Chưa đủ dữ liệu kết luận · " + Html(why))
                        : ("Dừng hoặc có cảnh báo · " + Html(_faultTitle) + " — " + Html(_faultDetail)));

                sb.AppendLine("<table><tr><th>Hạng mục kiểm tra</th><th>Lúc bắt đầu</th><th>Kết thúc / Cao nhất</th><th>Đánh giá</th></tr>");
                sb.AppendFormat("<tr><td><b>Nhiệt độ CPU</b></td><td>Min: {0}</td><td>Avg: {1} · Max: <b>{2}</b></td><td>{3}</td></tr>",
                    _cpuTempSamples > 0 ? (_cpuMinT.ToString("0.0") + "°C") : "—",
                    cpuAvg > 0 ? (cpuAvg.ToString("0.0") + "°C") : "—",
                    _cpuMaxT > 0 ? (_cpuMaxT.ToString("0.0") + "°C") : "—",
                    _cpuMaxT <= 0 ? "Chưa đo" : _cpuMaxT < _cpuTempLimit ? "Dưới ngưỡng" : "Quá nhiệt!");
                if (!_testGpu)
                {
                    sb.AppendFormat("<tr><td><b>VGA / Đồ họa ({0})</b></td><td>Tắt test VGA</td><td>{1}</td><td>Bỏ qua (0% tải GPU)</td></tr>",
                        Html(_primaryGpuName),
                        _gpuTempSamples > 0 ? string.Format("Avg: {0:0.0}°C · Max: <b>{1:0.0}°C</b>", gpuAvg, _gpuMaxT) : "Không chạy tải đồ họa 3D");
                }
                else if (_hasDiscreteGpu)
                {
                    sb.AppendFormat("<tr><td><b>Card đồ họa rời ({0})</b></td><td>Min: {1}</td><td>Avg: {2} · Max: <b>{3}</b></td><td>{4}</td></tr>",
                        Html(_primaryGpuName),
                        _gpuTempSamples > 0 ? (_gpuMinT.ToString("0.0") + "°C") : "—",
                        gpuAvg > 0 ? (gpuAvg.ToString("0.0") + "°C") : "—",
                        _gpuMaxT > 0 ? (_gpuMaxT.ToString("0.0") + "°C") : "—",
                        _gpuMaxT <= 0 ? "Chưa đo" : _gpuMaxT < _gpuTempLimit ? "Dưới ngưỡng" : "Quá nhiệt!");
                }
                else
                {
                    sb.AppendFormat("<tr><td><b>VGA Tích hợp ({0})</b></td><td>Tải nhẹ theo mức ({1})</td><td>{2}</td><td>{3}</td></tr>",
                        Html(_primaryGpuName),
                        Html(GetIntensityLabel(_intensity)),
                        _gpuTempSamples > 0 ? string.Format("Avg: {0:0.0}°C · Max: <b>{1:0.0}°C</b>", gpuAvg, _gpuMaxT) : "Chạy nền 3D nhẹ giữ mát 24H",
                        _gpuMaxT <= 0 ? "Chưa đo" : _gpuMaxT < _gpuTempLimit ? "Dưới ngưỡng" : "Quá nhiệt!");
                }
                sb.AppendFormat("<tr><td><b>Ổ cứng ({0})</b></td><td>Sức khỏe: {1}%</td><td>Sức khỏe: {2} · Đã đọc: {3:0.2} GB · Lỗi đọc: <b>{4}</b></td><td>{5}</td></tr>",
                    Html(_primaryDiskName), _startDiskHealth, ReportPercent(_startDiskHealth, _curDiskHealth, 0), _diskReadGb, _diskReadErrors,
                    _diskReadErrors > 0 || _curDiskHealth < _startDiskHealth ? "Cần kiểm tra" : _diskPaused || _diskReadGb <= 0 ? "Kiểm tra chưa đầy đủ" : "Chưa ghi nhận lỗi đọc");
                sb.AppendFormat("<tr><td><b>Bộ nhớ RAM</b></td><td>Quét mẫu bit liên tục</td><td>Đã quét: {0:0.2} GB · Lỗi bit: <b>{1}</b></td><td>{2}</td></tr>",
                    _ramScannedGb, _ramBitErrors, _ramScannedGb <= 0 && _ramBitErrors == 0 ? "Chưa quét" : _ramBitErrors == 0 ? "Chưa ghi nhận lỗi bit" : "Lỗi RAM!");
                if (_hasBattery)
                {
                    int deltaMwh = _curBatFullMwh - _startBatFullMwh;
                    string deltaStr = deltaMwh == 0 ? "0 mWh" : string.Format("{0:+#,0;-#,0} mWh", deltaMwh);
                    sb.AppendFormat("<tr><td><b>Pin Laptop</b></td><td>{0:0.1}% ({1:N0} / {2:N0} mWh) · Mức pin {3:0}%</td><td>{4} ({5:N0} mWh · Chênh lệch: {6}) · Mức pin {7}</td><td>{8}</td></tr>",
                        _startBatHealth, _startBatFullMwh, _startBatDesignMwh, _startBatCharge, ReportPercent(_startBatHealth, _curBatHealth, 1), _curBatFullMwh, deltaStr, ReportPercent(_startBatCharge, _curBatCharge, 0),
                        Math.Round(_curBatHealth, 1) < Math.Round(_startBatHealth, 1) ? "Sức khỏe giảm" : "Không ghi nhận giảm sức khỏe");
                }
                else
                {
                    sb.AppendLine("<tr><td><b>Pin</b></td><td colspan='3'>Máy bàn (Desktop PC — không có pin)</td></tr>");
                }
                sb.AppendFormat("<tr><td><b>Kiểm tra Kẹt phím</b></td><td>Giám sát 255 mã phím</td><td>{0}</td><td>{1}</td></tr>",
                    string.IsNullOrEmpty(_stuckKeyName) ? "0 phím kẹt" : Html(_stuckKeyName),
                    string.IsNullOrEmpty(_stuckKeyName) ? "Bình thường" : "Phát hiện kẹt phím!");
                string pingSummary = _pingSamples > 0
                    ? string.Format(" · Ping: TB {0}ms (Min {1}ms / Max {2}ms · {3} timeout)", (int)Math.Round((double)_pingSumMs / _pingSamples), _pingMinMs, _pingMaxMs, _pingFailCount)
                    : (_pingFailCount > 0 ? string.Format(" · Ping timeout ({0} lần)", _pingFailCount) : "");
                sb.AppendFormat("<tr><td><b>Giám sát Mạng / Wi-Fi &amp; Ping</b></td><td>{0}</td><td>{1}{2}</td><td>{3}</td></tr>",
                    !_checkNetwork ? "Tắt giám sát" : (string.IsNullOrEmpty(_netLastAdapter) ? "Chưa kết nối" : Html(_netLastAdapter)),
                    !_checkNetwork ? "—" : (_netDropCount == 0 ? (_netOnline ? "Giữ kết nối liên tục (0 lần rớt)" : "Chưa kết nối mạng") : ("Rớt mạng " + _netDropCount + " lần (Lần cuối: " + Html(_netLastDropTime) + ")")),
                    pingSummary,
                    !_checkNetwork ? "Không áp dụng" : (_netDropCount == 0 ? (_pingFailCount == 0 ? "Ổn định" : "Có rớt gói Ping") : "Cảnh báo rớt mạng!"));
                sb.AppendLine("</table>");

                sb.AppendLine("<h3>Nhật ký phiên Treo Test</h3><pre>" + Html(string.Join("\n", _events)) + "</pre>");
                sb.AppendLine("</div></body></html>");
                File.WriteAllText(file, sb.ToString(), Encoding.UTF8);
                return file;
            }
            catch { return ""; }
        }

        private static string FormatHms(int totalSec)
        {
            int h = totalSec / 3600;
            int m = (totalSec % 3600) / 60;
            int s = totalSec % 60;
            return string.Format("{0:00}:{1:00}:{2:00}", h, m, s);
        }

        private static string Html(string s)
        {
            return (s ?? "").Replace("&", "&amp;").Replace("<", "&lt;").Replace(">", "&gt;");
        }

        public void Dispose()
        {
            StopInternal("Đóng ứng dụng", false);
        }
    }
}
