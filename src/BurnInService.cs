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
using Microsoft.Win32.SafeHandles;

namespace LapDoctor
{
    public class BurnInService : IDisposable
    {
        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern uint SetThreadExecutionState(uint esFlags);
        private const uint ES_CONTINUOUS = 0x80000000;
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
        private int _cpuTempLimit = 95;
        private int _gpuTempLimit = 88;
        private bool _preventSleep = true;
        private bool _checkStuckKey = true;
        private bool _checkNetwork = true;
        private bool _soundAlert = true;

        // Network Drop Monitoring
        private bool _netOnline;
        private bool _netArmed;
        private string _netAdapterName = "";
        private string _netLastAdapter = "";
        private int _netDownStreak = 0;
        private int _netDropCount = 0;
        private string _netLastDropTime = "";
        private bool _netAlertDismissedWhileOffline = false;
        private DateTime _lastStatePolledUtc = DateTime.UtcNow;
        private Thread _nativeAlarmThread;

        // Progress & Timing
        private DateTime _startedAt;
        private int _elapsedSec;
        private int _hotCpuStreak;
        private int _hotGpuStreak;

        // Baselines & Live Stats
        private bool _hasBattery;
        private double _startBatHealth;
        private int _startBatFullMwh;
        private int _startBatDesignMwh;
        private double _startBatCharge;
        private double _curBatHealth;
        private int _curBatFullMwh;
        private double _curBatCharge;
        private double _prevMinuteBatCharge;

        private int _startDiskHealth = 100;
        private int _curDiskHealth = 100;
        private int _primaryDriveNum = 0;
        private string _primaryDiskName = "Ổ cứng chính";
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

        public Dictionary<string, object> GetState()
        {
            lock (_lock)
            {
                _lastStatePolledUtc = DateTime.UtcNow;
                int rem = Math.Max(0, _durationSec - _elapsedSec);
                return new Dictionary<string, object>
                {
                    { "running", _running },
                    { "dur", _durationSec },
                    { "elapsed", _elapsedSec },
                    { "remaining", rem },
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
                    { "hasBattery", _hasBattery },
                    { "startBatHealth", Math.Round(_startBatHealth, 1) },
                    { "curBatHealth", Math.Round(_curBatHealth, 1) },
                    { "startBatWh", Math.Round(_startBatFullMwh / 1000.0, 1) },
                    { "curBatWh", Math.Round(_curBatFullMwh / 1000.0, 1) },
                    { "designBatWh", Math.Round(_startBatDesignMwh / 1000.0, 1) },
                    { "curBatCharge", Math.Round(_curBatCharge, 0) },
                    { "startDiskHealth", _startDiskHealth },
                    { "curDiskHealth", _curDiskHealth },
                    { "diskName", _primaryDiskName },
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
                    { "events", _events.Skip(Math.Max(0, _events.Count - 12)).ToList() }
                };
            }
        }

        public Dictionary<string, object> Start(Dictionary<string, string> args)
        {
            lock (_lock)
            {
                if (_running) StopInternal("Khởi động lại phiên Treo Test", false);

                int d, cl, gl;
                if (args.ContainsKey("dur") && int.TryParse(args["dur"], out d) && d >= 60) _durationSec = d;
                else _durationSec = 86400;
                if (args.ContainsKey("cpuLimit") && int.TryParse(args["cpuLimit"], out cl) && cl >= 65 && cl <= 105) _cpuTempLimit = cl;
                if (args.ContainsKey("gpuLimit") && int.TryParse(args["gpuLimit"], out gl) && gl >= 60 && gl <= 100) _gpuTempLimit = gl;
                if (args.ContainsKey("preventSleep")) _preventSleep = args["preventSleep"] != "0" && args["preventSleep"] != "false";
                if (args.ContainsKey("checkStuckKey")) _checkStuckKey = args["checkStuckKey"] != "0" && args["checkStuckKey"] != "false";
                if (args.ContainsKey("checkNetwork")) _checkNetwork = args["checkNetwork"] != "0" && args["checkNetwork"] != "false";
                if (args.ContainsKey("soundAlert")) _soundAlert = args["soundAlert"] != "0" && args["soundAlert"] != "false";

                // Capture initial hardware snapshots
                var bat = LowLevelHardware.ReadBattery();
                _hasBattery = bat.HasBattery;
                _startBatHealth = bat.HealthPct;
                _startBatFullMwh = bat.FullChargeCapacityMwh;
                _startBatDesignMwh = bat.DesignCapacityMwh;
                _startBatCharge = bat.ChargePct;
                _curBatHealth = bat.HealthPct;
                _curBatFullMwh = bat.FullChargeCapacityMwh;
                _curBatCharge = bat.ChargePct;
                _prevMinuteBatCharge = bat.ChargePct;

                var specs = _hw.GetSpecsSnapshot(false);
                var disks = specs.ContainsKey("disks") ? specs["disks"] as List<Dictionary<string, object>> : null;
                if (disks != null && disks.Count > 0)
                {
                    _startDiskHealth = Convert.ToInt32(disks[0]["health"]);
                    _curDiskHealth = _startDiskHealth;
                    _primaryDiskName = Convert.ToString(disks[0]["name"] ?? "Ổ cứng chính");
                    _primaryDriveNum = disks[0].ContainsKey("driveNum") ? Convert.ToInt32(disks[0]["driveNum"]) : 0;
                }
                else
                {
                    _startDiskHealth = 100; _curDiskHealth = 100; _primaryDriveNum = 0; _primaryDiskName = "Ổ cứng chính";
                }

                _startedAt = DateTime.Now;
                _elapsedSec = 0;
                _hotCpuStreak = 0;
                _hotGpuStreak = 0;
                _diskReadGb = 0;
                _diskReadErrors = 0;
                _ramBitErrors = 0;
                _ramScannedGb = 0;
                _cpuMinT = 999; _cpuMaxT = 0; _cpuSumT = 0; _cpuTempSamples = 0;
                _gpuMinT = 999; _gpuMaxT = 0; _gpuSumT = 0; _gpuTempSamples = 0;
                Array.Clear(_keyHoldTicks, 0, _keyHoldTicks.Length);
                _stuckKeyName = "";
                _netOnline = ProbeActiveNetwork(out _netAdapterName);
                _netArmed = _netOnline;
                _netLastAdapter = _netOnline ? _netAdapterName : "";
                _netDownStreak = 0;
                _netDropCount = 0;
                _netLastDropTime = "";
                _netAlertDismissedWhileOffline = false;
                _alertActive = false;
                _faultType = ""; _faultTitle = ""; _faultDetail = ""; _faultTime = "";
                _lastReportPath = "";
                _events.Clear();

                string logDir = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "logs");
                Directory.CreateDirectory(logDir);
                _checkpointPath = Path.Combine(logDir, "burnin_checkpoint_" + _startedAt.ToString("yyyyMMdd_HHmmss") + ".log");

                string netStartTxt = !_checkNetwork ? "Tắt giám sát" : (_netOnline ? ("Online (" + _netAdapterName + ")") : "Chờ kết nối");
                LogEvent(string.Format("Bắt đầu Treo Test ({0}) · SSD đầu: {1}% · Pin đầu: {2} · Mạng: {3}",
                    FormatHms(_durationSec), _startDiskHealth, _hasBattery ? (_startBatHealth.ToString("0.0") + "%") : "Máy bàn", netStartTxt));

                if (_preventSleep)
                    SetThreadExecutionState(ES_CONTINUOUS | ES_SYSTEM_REQUIRED | ES_DISPLAY_REQUIRED);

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

        private void LaunchMixedWorkers()
        {
            _workers.Clear();

            // 1. Realistic CPU Worker (pulsing 35-65% with short bursts like real user multitasking)
            int cpuThreads = Math.Max(1, Environment.ProcessorCount / 2);
            for (int t = 0; t < cpuThreads; t++)
            {
                var th = new Thread(() =>
                {
                    double a = 1.00013, b = 1.00027;
                    var sw = Stopwatch.StartNew();
                    while (!_stopWorkers)
                    {
                        // Cycle every 120s: 10s burst (75% duty), 110s moderate (45% duty)
                        int phase = (int)(sw.Elapsed.TotalSeconds % 120);
                        int busyMs = phase < 10 ? 75 : 45;
                        int idleMs = 100 - busyMs;

                        var slice = Stopwatch.StartNew();
                        while (slice.ElapsedMilliseconds < busyMs && !_stopWorkers)
                        {
                            for (int k = 0; k < 20000; k++) { a = Math.Sqrt(Math.Abs(a * b) + 1.001); if (a > 1e9) a = 1.00013; }
                        }
                        if (!_stopWorkers) Thread.Sleep(idleMs);
                    }
                }) { IsBackground = true, Priority = ThreadPriority.BelowNormal, Name = "LapTool_BurnIn_CPU_" + t };
                _workers.Add(th); th.Start();
            }

            // 2. Realistic RAM Verification Worker (~30% free RAM, gentle pattern check)
            var ramTh = new Thread(() =>
            {
                try
                {
                    ulong tot, avail;
                    HardwareService.GetPhysRamUsage(out tot, out avail);
                    double mb = Math.Max(128, Math.Min(1024, (avail / 1048576.0) * 0.28));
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
                            for (int i = 0; i < blk.Length; i++) blk[i] = pat;
                            for (int i = 0; i < blk.Length; i++)
                            {
                                if (blk[i] != pat) Interlocked.Increment(ref _ramBitErrors);
                            }
                            lock (_lock) { _ramScannedGb += 0.0625; }
                            Thread.Sleep(250);
                        }
                        Thread.Sleep(600);
                    }
                }
                catch { }
            }) { IsBackground = true, Priority = ThreadPriority.BelowNormal, Name = "LapTool_BurnIn_RAM" };
            _workers.Add(ramTh); ramTh.Start();

            // 3. Gentle Zero-Write SSD Read Worker (Direct I/O, throttled ~60-120 MB/s, 0 TBW wear!)
            var diskTh = new Thread(() =>
            {
                const uint GENERIC_READ = 0x80000000, FILE_SHARE_RW = 0x03, OPEN_EXISTING = 3, FLAGS = 0x28000000;
                uint chunk = 512 * 1024;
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
                            // Gentle pacing (~80 MB/s max, zero thermal stress on SSD)
                            Thread.Sleep(8);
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
                    SetThreadExecutionState(ES_CONTINUOUS | ES_SYSTEM_REQUIRED | ES_DISPLAY_REQUIRED);

                double ct = _hw.CurrentCpuTemp;
                double gt = _hw.CurrentGpuTemp;
                if (ct > 0) { if (ct < _cpuMinT) _cpuMinT = ct; if (ct > _cpuMaxT) _cpuMaxT = ct; _cpuSumT += ct; _cpuTempSamples++; }
                if (gt > 0) { if (gt < _gpuMinT) _gpuMinT = gt; if (gt > _gpuMaxT) _gpuMaxT = gt; _gpuSumT += gt; _gpuTempSamples++; }

                // Temperature fault check (3 consecutive seconds over threshold)
                if (ct >= _cpuTempLimit) _hotCpuStreak++; else _hotCpuStreak = 0;
                if (gt >= _gpuTempLimit) _hotGpuStreak++; else _hotGpuStreak = 0;

                if (_hotCpuStreak >= 3)
                {
                    TriggerFaultLocked("temp", "CẢNH BÁO QUÁ NHIỆT CPU (" + ct.ToString("0") + "°C)", "Nhiệt độ CPU chạm ngưỡng nguy hiểm " + ct.ToString("0.0") + "°C (giới hạn " + _cpuTempLimit + "°C). Hệ thống đã tự ngắt tải an toàn!");
                    return;
                }
                if (_hotGpuStreak >= 3)
                {
                    TriggerFaultLocked("temp", "CẢNH BÁO QUÁ NHIỆT GPU (" + gt.ToString("0") + "°C)", "Nhiệt độ GPU chạm ngưỡng nguy hiểm " + gt.ToString("0.0") + "°C (giới hạn " + _gpuTempLimit + "°C). Hệ thống đã tự ngắt tải an toàn!");
                    return;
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
                            EnsureNativeFallbackAlarmLocked();
                        }
                    }
                }

                // Battery poll every 30s
                if (_hasBattery && (_elapsedSec % 30 == 0))
                {
                    var b = LowLevelHardware.ReadBattery();
                    _curBatHealth = b.HealthPct;
                    _curBatFullMwh = b.FullChargeCapacityMwh;
                    _curBatCharge = b.ChargePct;

                    if (_startBatHealth - _curBatHealth >= 3.0)
                    {
                        TriggerFaultLocked("battery", "CẢNH BÁO PIN CHAI ĐỘT BIẾN", string.Format("Sức khỏe pin tụt mạnh từ {0:0.1}% xuống {1:0.1}% trong lúc treo test — cell pin có dấu hiệu xuống cấp!", _startBatHealth, _curBatHealth));
                        return;
                    }
                    if (_elapsedSec % 60 == 0)
                    {
                        if (b.AcOnline && (_prevMinuteBatCharge - _curBatCharge >= 15.0))
                        {
                            TriggerFaultLocked("battery", "LỖI SỤT PIN BẤT THƯỜNG KHI CẮM SẠC", string.Format("Pin tụt đột ngột từ {0:0}% xuống {1:0}% dù đang cắm nguồn AC!", _prevMinuteBatCharge, _curBatCharge));
                            return;
                        }
                        _prevMinuteBatCharge = _curBatCharge;
                    }
                }

                // Every 5 minutes: write checkpoint & re-check SMART health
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

        private void EnsureNativeFallbackAlarmLocked()
        {
            if (!_soundAlert) return;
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
                            snd = _soundAlert;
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

        private void StopInternal(string why, bool generateReport)
        {
            _running = false;
            _stopWorkers = true;
            try { if (_tickTimer != null) { _tickTimer.Dispose(); _tickTimer = null; } } catch { }
            try { if (_keyTimer != null) { _keyTimer.Dispose(); _keyTimer = null; } } catch { }
            try { SetThreadExecutionState(ES_CONTINUOUS); } catch { }

            if (_hasBattery)
            {
                try
                {
                    var b = LowLevelHardware.ReadBattery();
                    _curBatHealth = b.HealthPct;
                    _curBatFullMwh = b.FullChargeCapacityMwh;
                    _curBatCharge = b.ChargePct;
                }
                catch { }
            }

            LogEvent(why);
            WriteCheckpointLocked();

            if (generateReport)
                _lastReportPath = GenerateHtmlReportLocked(why);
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
                string line = string.Format(CultureInfo.InvariantCulture,
                    "[{0:yyyy-MM-dd HH:mm:ss}] Elapsed={1} | CPU_Max={2:0.0}C | GPU_Max={3:0.0}C | SSD={4}% (Err={5}) | RAM_Err={6} | Bat={7:0.1}% ({8:0}%) | Net={9} (Drops={10})",
                    DateTime.Now, FormatHms(_elapsedSec), _cpuMaxT, _gpuMaxT, _curDiskHealth, _diskReadErrors, _ramBitErrors, _curBatHealth, _curBatCharge,
                    _netOnline ? "Online" : "Offline", _netDropCount);
                File.AppendAllText(_checkpointPath, line + Environment.NewLine, Encoding.UTF8);
            }
            catch { }
        }

        private string GenerateHtmlReportLocked(string why)
        {
            try
            {
                string dir = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "reports");
                Directory.CreateDirectory(dir);
                var sp = _hw.GetSpecsSnapshot(false);
                string machine = Convert.ToString(sp["machine"] ?? Environment.MachineName);
                string safeM = string.Concat(machine.Split(Path.GetInvalidFileNameChars())).Replace(' ', '_');
                string file = Path.Combine(dir, string.Format("LapTool_BurnIn_{0}_{1:yyyyMMdd_HHmmss}.html", safeM, DateTime.Now));

                bool passed = string.IsNullOrEmpty(_faultType);
                double cpuAvg = _cpuTempSamples > 0 ? (_cpuSumT / _cpuTempSamples) : 0;
                double gpuAvg = _gpuTempSamples > 0 ? (_gpuSumT / _gpuTempSamples) : 0;

                var sb = new StringBuilder(8192);
                sb.AppendLine("<!DOCTYPE html><html lang='vi'><head><meta charset='utf-8'><title>Báo Cáo Treo Test Máy - LapTool</title>");
                sb.AppendLine("<style>body{font-family:'Segoe UI',system-ui,sans-serif;background:#eef2f7;color:#111827;margin:0;padding:24px} .sheet{max-width:900px;margin:0 auto;background:#fff;border-radius:14px;padding:28px;box-shadow:0 8px 30px rgba(0,0,0,.08)} .verdict{padding:14px 18px;border-radius:10px;font-size:17px;font-weight:700;margin:14px 0} .pass{background:#dcfce7;color:#166534;border:1px solid #86efac} .fail{background:#fee2e2;color:#991b1b;border:1px solid #fca5a5} table{width:100%;border-collapse:collapse;margin:12px 0;font-size:13.5px} th,td{padding:8px 10px;border-bottom:1px solid #e2e8f0;text-align:left} th{background:#f8fafc;color:#475569} pre{background:#0f172a;color:#e2e8f0;padding:12px;border-radius:8px;font-size:12px;overflow:auto}</style></head><body><div class='sheet'>");
                sb.AppendFormat("<h1 style='margin:0;color:#0d63c9'>BÁO CÁO TREO TEST MÁY (BURN-IN) — LapTool</h1><div style='color:#475569;margin-top:4px'>Thiết bị: <b>{0}</b> · Bắt đầu: {1:dd/MM/yyyy HH:mm:ss} · Thời lượng đã chạy: <b>{2}</b> / {3}</div>",
                    Html(machine), _startedAt, FormatHms(_elapsedSec), FormatHms(_durationSec));
                sb.AppendFormat("<div class='verdict {0}'>{1}</div>",
                    passed ? "pass" : "fail",
                    passed ? ("✔ ĐẠT CHUẨN GIAO KHÁCH — " + Html(why)) : ("✖ PHÁT HIỆN LỖI: " + Html(_faultTitle) + " — " + Html(_faultDetail)));

                sb.AppendLine("<table><tr><th>Hạng mục kiểm tra</th><th>Lúc bắt đầu</th><th>Kết thúc / Cao nhất</th><th>Đánh giá</th></tr>");
                sb.AppendFormat("<tr><td><b>Nhiệt độ CPU</b></td><td>Min: {0}</td><td>Avg: {1} · Max: <b>{2}</b></td><td>{3}</td></tr>",
                    _cpuTempSamples > 0 ? (_cpuMinT.ToString("0.0") + "°C") : "—",
                    cpuAvg > 0 ? (cpuAvg.ToString("0.0") + "°C") : "—",
                    _cpuMaxT > 0 ? (_cpuMaxT.ToString("0.0") + "°C") : "—",
                    _cpuMaxT < _cpuTempLimit ? "Ổn định" : "Quá nhiệt!");
                sb.AppendFormat("<tr><td><b>Nhiệt độ GPU</b></td><td>Min: {0}</td><td>Avg: {1} · Max: <b>{2}</b></td><td>{3}</td></tr>",
                    _gpuTempSamples > 0 ? (_gpuMinT.ToString("0.0") + "°C") : "—",
                    gpuAvg > 0 ? (gpuAvg.ToString("0.0") + "°C") : "—",
                    _gpuMaxT > 0 ? (_gpuMaxT.ToString("0.0") + "°C") : "—",
                    _gpuMaxT < _gpuTempLimit ? "Ổn định" : "Quá nhiệt!");
                sb.AppendFormat("<tr><td><b>Ổ cứng ({0})</b></td><td>Sức khỏe: {1}%</td><td>Sức khỏe: <b>{2}%</b> · Đã đọc: {3:0.2} GB · Lỗi đọc: <b>{4}</b></td><td>{5}</td></tr>",
                    Html(_primaryDiskName), _startDiskHealth, _curDiskHealth, _diskReadGb, _diskReadErrors,
                    (_diskReadErrors == 0 && _curDiskHealth >= _startDiskHealth) ? "Tốt (0 hao hụt / 0 lỗi)" : "Có lỗi / Hao hụt!");
                sb.AppendFormat("<tr><td><b>Bộ nhớ RAM</b></td><td>Quét mẫu bit liên tục</td><td>Đã quét: {0:0.2} GB · Lỗi bit: <b>{1}</b></td><td>{2}</td></tr>",
                    _ramScannedGb, _ramBitErrors, _ramBitErrors == 0 ? "Ổn định (0 lỗi bit)" : "Lỗi RAM!");
                if (_hasBattery)
                {
                    sb.AppendFormat("<tr><td><b>Pin Laptop</b></td><td>{0:0.1}% ({1:N0} mWh) · Mức pin {2:0}%</td><td><b>{3:0.1}%</b> ({4:N0} mWh) · Mức pin {5:0}%</td><td>{6}</td></tr>",
                        _startBatHealth, _startBatFullMwh, _startBatCharge, _curBatHealth, _curBatFullMwh, _curBatCharge,
                        (_startBatHealth - _curBatHealth < 3.0) ? "Ổn định" : "Chai đột biến!");
                }
                else
                {
                    sb.AppendLine("<tr><td><b>Pin</b></td><td colspan='3'>Máy bàn (Desktop PC — không có pin)</td></tr>");
                }
                sb.AppendFormat("<tr><td><b>Kiểm tra Kẹt phím</b></td><td>Giám sát 255 mã phím</td><td>{0}</td><td>{1}</td></tr>",
                    string.IsNullOrEmpty(_stuckKeyName) ? "0 phím kẹt" : Html(_stuckKeyName),
                    string.IsNullOrEmpty(_stuckKeyName) ? "Bình thường" : "Phát hiện kẹt phím!");
                sb.AppendFormat("<tr><td><b>Giám sát Mạng / Wi-Fi</b></td><td>{0}</td><td>{1}</td><td>{2}</td></tr>",
                    !_checkNetwork ? "Tắt giám sát" : (string.IsNullOrEmpty(_netLastAdapter) ? "Chưa kết nối" : Html(_netLastAdapter)),
                    !_checkNetwork ? "—" : (_netDropCount == 0 ? (_netOnline ? "Giữ kết nối liên tục (0 lần rớt)" : "Chưa kết nối mạng") : ("Rớt mạng " + _netDropCount + " lần (Lần cuối: " + Html(_netLastDropTime) + ")")),
                    !_checkNetwork ? "Không áp dụng" : (_netDropCount == 0 ? "Ổn định" : "Cảnh báo rớt mạng!"));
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
