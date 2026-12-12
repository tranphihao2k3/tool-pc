using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using Microsoft.Win32.SafeHandles;

namespace LapDoctor
{
    public class StressJobState
    {
        public string Kind;
        public bool Running;
        public int DurationSec = 300;
        public int Intensity = 1; // 0 = Light, 1 = Medium, 2 = Max
        public int TempLimit = 95;
        public string Preset = "1080p";
        public string CustomFurMarkPath = "";
        public string DetectedFurMarkPath = "";
        public bool UsingWebGlFallback = false;
        public bool PreparingFurMark = false;
        public string StatusMessage = "";
        public int ElapsedSec;
        public DateTime StartedAt;

        // RAM specific metrics
        public long RamBitErrors;
        public double RamScannedGb;
        public double RamAllocatedMb;
        public double RamSpeedMBps;
        public int RamPasses;
        public string RamCurrentPattern = "—";

        // Disk Read Stress specific metrics (Zero-Write / Safe for SSD)
        public int DiskDriveIndex = 0;
        public double DiskReadSpeedMBps;
        public double DiskPeakSpeedMBps;
        public double DiskReadGb;
        public long DiskReadErrors;
        public string DiskMode = "Đọc trực tiếp (0 ghi)";

        // Telemetry samples
        public List<StressSample> Samples = new List<StressSample>();
        public Dictionary<string, object> LastResult;
        public string LastCsvPath = "";
    }

    public struct StressSample
    {
        public int Sec;
        public double Temp;
        public double Load;
        public double Clock;
        public double Power;
    }

    public class StressService : IDisposable
    {
        private readonly HardwareService _hw;
        private readonly object _lock = new object();
        private readonly Dictionary<string, StressJobState> _jobs = new Dictionary<string, StressJobState>(StringComparer.OrdinalIgnoreCase);
        private readonly Timer _tickTimer;

        private volatile bool _cpuStop;
        private readonly List<Thread> _cpuThreads = new List<Thread>();

        private volatile bool _ramStop;
        private Thread _ramThread;

        private volatile bool _diskStop;
        private Thread _diskThread;

        private Process _furmarkProc;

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

        public StressService(HardwareService hw)
        {
            _hw = hw;
            _jobs["cpu"] = new StressJobState { Kind = "cpu", DurationSec = 300, Intensity = 1, TempLimit = 95 };
            _jobs["ram"] = new StressJobState { Kind = "ram", DurationSec = 300, Intensity = 1, TempLimit = 0 };
            _jobs["gpu"] = new StressJobState
            {
                Kind = "gpu",
                DurationSec = 300,
                Intensity = 1,
                TempLimit = 88,
                Preset = "1080p",
                DetectedFurMarkPath = FindFurMarkExecutable("")
            };
            _jobs["disk"] = new StressJobState { Kind = "disk", DurationSec = 60, Intensity = 1, TempLimit = 0, DiskDriveIndex = 0, Preset = "SEQ1M" };
            _tickTimer = new Timer(OnTick, null, 1000, 1000);
        }

        public static string FindFurMarkExecutable(string customPath)
        {
            var candidates = new List<string>();
            string baseDir = AppDomain.CurrentDomain.BaseDirectory;

            if (!string.IsNullOrWhiteSpace(customPath))
            {
                string cp = customPath.Trim().Trim('"');
                if (Path.IsPathRooted(cp)) candidates.Add(cp);
                else candidates.Add(Path.Combine(baseDir, cp));
            }

            // Portable USB subfolder locations
            candidates.Add(Path.Combine(baseDir, @"tools\furmark\furmark.exe"));
            candidates.Add(Path.Combine(baseDir, @"tools\furmark\FurMark_GUI.exe"));
            candidates.Add(Path.Combine(baseDir, @"tools\FurMark_win64\furmark.exe"));
            candidates.Add(Path.Combine(baseDir, @"furmark\furmark.exe"));
            candidates.Add(Path.Combine(baseDir, @"furmark.exe"));

            foreach (var c in candidates)
            {
                if (File.Exists(c)) return c;
            }

            // Check standard installed folders (fast top-level directory check, no deep full-disk recursion)
            string[] roots = new[]
            {
                @"C:\Program Files\Geeks3D",
                @"C:\Program Files (x86)\Geeks3D",
                @"C:\FurMark",
                @"C:\FurMark2"
            };
            foreach (var r in roots)
            {
                try
                {
                    if (!Directory.Exists(r)) continue;
                    string direct = Path.Combine(r, "furmark.exe");
                    if (File.Exists(direct)) return direct;
                    foreach (var sub in Directory.GetDirectories(r))
                    {
                        string f1 = Path.Combine(sub, "furmark.exe");
                        if (File.Exists(f1)) return f1;
                        string f2 = Path.Combine(sub, "FurMark.exe");
                        if (File.Exists(f2)) return f2;
                    }
                }
                catch { }
            }

            return "";
        }

        private static readonly object _fmDlLock = new object();
        private static bool _fmDlRunning = false;
        private static bool _fmDlDone = false;
        private static bool _fmDlOk = false;
        private static int _fmDlPct = 0;
        private static string _fmDlStage = "";
        private static string _fmDlError = "";
        private static string _fmDlPath = "";
        private static readonly List<string> _fmDlLines = new List<string>();

        private static void FmDlUpdate(int pct, string stage, string logLine = null)
        {
            lock (_fmDlLock)
            {
                if (pct >= 0) _fmDlPct = Math.Max(0, Math.Min(100, pct));
                if (stage != null) _fmDlStage = stage;
                if (!string.IsNullOrWhiteSpace(logLine))
                {
                    string clean = logLine.Trim();
                    if (clean.Length > 0 && (_fmDlLines.Count == 0 || _fmDlLines[_fmDlLines.Count - 1] != clean))
                    {
                        _fmDlLines.Add(clean);
                        if (_fmDlLines.Count > 60) _fmDlLines.RemoveAt(0);
                    }
                }
            }
        }

        public static Dictionary<string, object> GetFurMarkDownloadProgress()
        {
            lock (_fmDlLock)
            {
                return new Dictionary<string, object>
                {
                    { "ok", _fmDlOk },
                    { "running", _fmDlRunning },
                    { "done", _fmDlDone },
                    { "pct", _fmDlPct },
                    { "stage", _fmDlStage },
                    { "error", _fmDlError },
                    { "path", _fmDlPath },
                    { "log", string.Join("\n", _fmDlLines) }
                };
            }
        }

        public static Dictionary<string, object> StartFurMarkDownloadAsync()
        {
            lock (_fmDlLock)
            {
                if (_fmDlRunning)
                    return new Dictionary<string, object> { { "ok", true }, { "started", false }, { "message", "Đang tải FurMark 2…" } };
                _fmDlRunning = true;
                _fmDlDone = false;
                _fmDlOk = false;
                _fmDlPct = 5;
                _fmDlStage = "Đang khởi tạo trình tải FurMark 2…";
                _fmDlError = "";
                _fmDlPath = "";
                _fmDlLines.Clear();
                _fmDlLines.Add("Bắt đầu tải Geeks3D FurMark 2 Portable...");
            }

            var th = new Thread(() =>
            {
                var res = DownloadFurMarkPortable();
                lock (_fmDlLock)
                {
                    _fmDlRunning = false;
                    _fmDlDone = true;
                    _fmDlOk = res.ContainsKey("ok") && Convert.ToBoolean(res["ok"]);
                    _fmDlPath = res.ContainsKey("path") ? Convert.ToString(res["path"]) : "";
                    if (_fmDlOk)
                    {
                        _fmDlPct = 100;
                        _fmDlStage = "✔ Đã tải và cài đặt sẵn FurMark 2!";
                        _fmDlLines.Add("Hoàn tất: " + _fmDlPath);
                    }
                    else
                    {
                        _fmDlError = res.ContainsKey("message") ? Convert.ToString(res["message"]) : "Tải FurMark 2 thất bại.";
                        _fmDlStage = "✖ Lỗi tải FurMark 2";
                        _fmDlLines.Add("LỖI: " + _fmDlError);
                    }
                }
            }) { IsBackground = true, Name = "LapTool_FurMarkDL" };
            th.Start();

            return new Dictionary<string, object> { { "ok", true }, { "started", true } };
        }

        public static Dictionary<string, object> DownloadFurMarkPortable()
        {
            string targetDir = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, @"tools\furmark");
            string tmpDir = Path.Combine(Path.GetTempPath(), "LapDoctor_FurMark_DL");
            try
            {
                Directory.CreateDirectory(targetDir);
                if (Directory.Exists(tmpDir)) { try { Directory.Delete(tmpDir, true); } catch { } }
                Directory.CreateDirectory(tmpDir);

                FmDlUpdate(12, "Đang tải gói FurMark 2 từ winget…", "Chạy: winget download --id Geeks3D.FurMark.2");

                // Download official Geeks3D.FurMark.2 installer via winget with live progress capture
                var psiDl = new ProcessStartInfo
                {
                    FileName = "winget.exe",
                    Arguments = "download --id \"Geeks3D.FurMark.2\" --exact -d \"" + tmpDir + "\" --accept-package-agreements --accept-source-agreements --disable-interactivity",
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true
                };
                try
                {
                    using (var p = new Process { StartInfo = psiDl })
                    {
                        int tickPct = 15;
                        p.OutputDataReceived += (s, ev) =>
                        {
                            if (string.IsNullOrWhiteSpace(ev.Data)) return;
                            string line = ev.Data.Trim();
                            if (line.Length < 2) return;
                            var mPct = System.Text.RegularExpressions.Regex.Match(line, @"(\d{1,3})%");
                            if (mPct.Success)
                            {
                                int wp = 0;
                                if (int.TryParse(mPct.Groups[1].Value, out wp))
                                    FmDlUpdate(15 + (int)(wp * 0.55), "Đang tải FurMark 2 (" + wp + "%)…", line);
                            }
                            else
                            {
                                tickPct = Math.Min(68, tickPct + 4);
                                FmDlUpdate(tickPct, "Đang tải gói FurMark 2…", line);
                            }
                        };
                        p.ErrorDataReceived += (s, ev) =>
                        {
                            if (!string.IsNullOrWhiteSpace(ev.Data))
                                FmDlUpdate(-1, null, "[STDERR] " + ev.Data.Trim());
                        };
                        p.Start();
                        p.BeginOutputReadLine();
                        p.BeginErrorReadLine();
                        if (!p.WaitForExit(120000))
                        {
                            try { p.Kill(); } catch { }
                            FmDlUpdate(68, "Quá thời gian chờ winget download…", "Timeout 120s khi tải qua winget.");
                        }
                    }
                }
                catch (Exception exW)
                {
                    FmDlUpdate(20, "Không chạy được winget.exe", "Lỗi khởi chạy winget: " + exW.Message);
                    return new Dictionary<string, object>
                    {
                        { "ok", false },
                        { "message", "Máy chưa có winget (App Installer) hoặc bị chặn: " + exW.Message }
                    };
                }

                string setupExe = null;
                foreach (var f in Directory.GetFiles(tmpDir, "*.exe"))
                {
                    setupExe = f;
                    break;
                }

                if (!string.IsNullOrEmpty(setupExe) && File.Exists(setupExe))
                {
                    double mb = Math.Round(new FileInfo(setupExe).Length / (1024.0 * 1024.0), 1);
                    FmDlUpdate(76, "Đang giải nén & cài vào tools\\furmark\\ (" + mb + " MB)…", "Tìm thấy bộ cài: " + Path.GetFileName(setupExe) + " (" + mb + " MB)");
                    // Inno Setup silent install straight into USB's tools\furmark\ folder!
                    var psiInst = new ProcessStartInfo
                    {
                        FileName = setupExe,
                        Arguments = "/VERYSILENT /SUPPRESSMSGBOXES /NORESTART /NOICONS /DIR=\"" + targetDir + "\"",
                        UseShellExecute = false,
                        CreateNoWindow = true
                    };
                    using (var p = Process.Start(psiInst))
                    {
                        if (p != null) p.WaitForExit(60000);
                    }
                    FmDlUpdate(92, "Đang kiểm tra tệp furmark.exe…", "Đã chạy xong bộ cài vào " + targetDir);
                }
                else
                {
                    FmDlUpdate(72, "Không thấy file .exe tải về — thử cài trực tiếp qua winget…", "Chuyển sang phương án dự phòng: winget install Geeks3D.FurMark.2");
                    // Fallback direct winget install
                    var psiW = new ProcessStartInfo
                    {
                        FileName = "winget.exe",
                        Arguments = "install --id \"Geeks3D.FurMark.2\" --exact --silent --accept-package-agreements --accept-source-agreements --disable-interactivity",
                        UseShellExecute = false,
                        CreateNoWindow = true
                    };
                    using (var p = Process.Start(psiW))
                    {
                        if (p != null) p.WaitForExit(120000);
                    }
                    FmDlUpdate(92, "Đang quét tìm FurMark 2 sau khi cài…");
                }

                string found = FindFurMarkExecutable("");
                if (!string.IsNullOrEmpty(found))
                {
                    return new Dictionary<string, object>
                    {
                        { "ok", true },
                        { "path", found },
                        { "message", "Đã tải & cài đặt sẵn FurMark 2 tại: " + found }
                    };
                }
                return new Dictionary<string, object>
                {
                    { "ok", false },
                    { "message", "Không tìm thấy FurMark.exe sau khi tải (kiểm tra kết nối mạng, tường lửa hoặc bấm mở trang tải thủ công)." }
                };
            }
            catch (Exception ex)
            {
                return new Dictionary<string, object> { { "ok", false }, { "message", "Lỗi tải FurMark: " + ex.Message } };
            }
            finally
            {
                try { if (Directory.Exists(tmpDir)) Directory.Delete(tmpDir, true); } catch { }
            }
        }

        public Dictionary<string, object> GetAllState()
        {
            lock (_lock)
            {
                var d = new Dictionary<string, object>();
                foreach (var kv in _jobs)
                {
                    var j = kv.Value;
                    if (kv.Key == "gpu")
                        j.DetectedFurMarkPath = FindFurMarkExecutable(j.CustomFurMarkPath);

                    d[kv.Key] = new Dictionary<string, object>
                    {
                        { "running", j.Running },
                        { "dur", j.DurationSec },
                        { "inten", j.Intensity },
                        { "limit", j.TempLimit },
                        { "preset", j.Preset },
                        { "path", j.CustomFurMarkPath },
                        { "detectedPath", j.DetectedFurMarkPath },
                        { "webglFallback", j.UsingWebGlFallback },
                        { "preparing", j.PreparingFurMark },
                        { "statusMsg", j.StatusMessage ?? "" },
                        { "el", j.ElapsedSec },
                        { "ramErrors", j.RamBitErrors },
                        { "ramScannedGb", Math.Round(j.RamScannedGb, 2) },
                        { "ramAllocMb", Math.Round(j.RamAllocatedMb, 0) },
                        { "ramSpeed", Math.Round(j.RamSpeedMBps, 0) },
                        { "ramPasses", j.RamPasses },
                        { "ramPat", j.RamCurrentPattern },
                        { "diskIdx", j.DiskDriveIndex },
                        { "diskSpeed", Math.Round(j.DiskReadSpeedMBps, 0) },
                        { "diskPeak", Math.Round(j.DiskPeakSpeedMBps, 0) },
                        { "diskReadGb", Math.Round(j.DiskReadGb, 2) },
                        { "diskErrors", j.DiskReadErrors },
                        { "diskMode", j.DiskMode },
                        { "csvPath", j.LastCsvPath },
                        { "res", j.LastResult }
                    };
                }
                return d;
            }
        }

        public Dictionary<string, object> StartJob(string kind, Dictionary<string, string> args)
        {
            kind = (kind ?? "").ToLowerInvariant();
            lock (_lock)
            {
                if (!_jobs.ContainsKey(kind))
                    return new Dictionary<string, object> { { "ok", false }, { "error", "Loại bài test không hợp lệ" } };

                var j = _jobs[kind];
                if (j.Running)
                    StopJobInternal(j, "Khởi động lại bài test");

                int dur, inten, lim, dIdx;
                if (args.ContainsKey("dur") && int.TryParse(args["dur"], out dur) && dur >= 10) j.DurationSec = dur;
                if (args.ContainsKey("inten") && int.TryParse(args["inten"], out inten)) j.Intensity = Math.Max(0, Math.Min(2, inten));
                if (args.ContainsKey("limit") && int.TryParse(args["limit"], out lim)) j.TempLimit = lim;
                if (args.ContainsKey("diskIdx") && int.TryParse(args["diskIdx"], out dIdx) && dIdx >= 0) j.DiskDriveIndex = dIdx;
                if (args.ContainsKey("preset") && !string.IsNullOrEmpty(args["preset"])) j.Preset = args["preset"];
                if (args.ContainsKey("path")) j.CustomFurMarkPath = args["path"] ?? "";

                j.ElapsedSec = 0;
                j.Samples.Clear();
                j.LastResult = null;
                j.LastCsvPath = "";
                j.StartedAt = DateTime.Now;
                j.Running = true;

                if (kind == "cpu")
                {
                    LaunchCpuWorkers(j.Intensity);
                }
                else if (kind == "ram")
                {
                    j.RamBitErrors = 0;
                    j.RamScannedGb = 0;
                    j.RamSpeedMBps = 0;
                    j.RamPasses = 0;
                    j.RamCurrentPattern = "Đang cấp phát vùng nhớ…";
                    LaunchRamWorker(j);
                }
                else if (kind == "disk")
                {
                    j.DiskReadSpeedMBps = 0;
                    j.DiskPeakSpeedMBps = 0;
                    j.DiskReadGb = 0;
                    j.DiskReadErrors = 0;
                    j.DiskMode = "Đang mở ổ vật lý…";
                    LaunchDiskReadWorker(j);
                }
                else if (kind == "gpu")
                {
                    string exe = FindFurMarkExecutable(j.CustomFurMarkPath);
                    j.DetectedFurMarkPath = exe;
                    j.PreparingFurMark = false;
                    j.StatusMessage = "";
                    if (!string.IsNullOrEmpty(exe) && File.Exists(exe))
                    {
                        j.UsingWebGlFallback = false;
                        string err;
                        if (!LaunchFurMarkProcess(exe, j.Preset, j.DurationSec, out err))
                        {
                            j.UsingWebGlFallback = true;
                        }
                    }
                    else
                    {
                        // Auto-download FurMark 2 into tools\furmark\, auto-detect path, then launch immediately!
                        j.UsingWebGlFallback = false;
                        j.PreparingFurMark = true;
                        j.StatusMessage = "Chưa có FurMark — đang tự động tải FurMark 2 vào tools\\furmark\\ rồi chạy ngay…";
                        ThreadPool.QueueUserWorkItem(_ => AutoDownloadAndLaunchFurMark(j));
                    }
                }

                return new Dictionary<string, object>
                {
                    { "ok", true },
                    { "state", GetAllState() }
                };
            }
        }

        public Dictionary<string, object> StopJob(string kind, string reason)
        {
            kind = (kind ?? "").ToLowerInvariant();
            lock (_lock)
            {
                if (_jobs.ContainsKey(kind))
                    StopJobInternal(_jobs[kind], string.IsNullOrEmpty(reason) ? "Dừng thủ công" : reason);
                return new Dictionary<string, object>
                {
                    { "ok", true },
                    { "state", GetAllState() }
                };
            }
        }

        private void LaunchCpuWorkers(int intensity)
        {
            _cpuStop = false;
            _cpuThreads.Clear();
            int logical = Math.Max(1, Environment.ProcessorCount);
            int workerCount = intensity == 0 ? Math.Max(1, logical / 2)
                            : intensity == 1 ? Math.Max(1, (int)Math.Round(logical * 0.8))
                            : logical;

            for (int t = 0; t < workerCount; t++)
            {
                var th = new Thread(() =>
                {
                    double a = 1.0000013, b = 1.0000027, c = 0.9999989, d = 1.41421356;
                    long iter = 0;
                    while (!_cpuStop)
                    {
                        // Tight floating-point & integer ALU loop
                        for (int k = 0; k < 250000; k++)
                        {
                            a = a * b + c;
                            d = Math.Sqrt(Math.Abs(a) + 1.0001) * 0.9999991;
                            c = (a - d) * 0.5000001 + 1.000003;
                            if (a > 1e12) a = 1.0000013;
                        }
                        iter++;
                        if (intensity == 0 && (iter % 3 == 0))
                            Thread.Sleep(8);
                    }
                    if (a == -999999.1234) Debug.WriteLine(d);
                })
                {
                    IsBackground = true,
                    Priority = ThreadPriority.BelowNormal, // Keeps UI responsive even at 100% CPU load!
                    Name = "LapDoctor_CpuStress_" + t
                };
                _cpuThreads.Add(th);
                th.Start();
            }
        }

        private void LaunchRamWorker(StressJobState job)
        {
            _ramStop = false;
            _ramThread = new Thread(() =>
            {
                ulong totalPhys, availPhys;
                HardwareService.GetPhysRamUsage(out totalPhys, out availPhys);
                double availMb = availPhys / 1048576.0;

                // Safe physical memory target so OS doesn't page-thrash
                double targetMb = job.Intensity == 0 ? Math.Min(512, availMb * 0.25)
                                : job.Intensity == 1 ? Math.Min(1536, availMb * 0.45)
                                : Math.Min(4096, availMb * 0.65);
                targetMb = Math.Max(128, targetMb);

                int chunkMb = 64;
                int numChunks = Math.Max(2, (int)(targetMb / chunkMb));
                int wordsPerChunk = (chunkMb * 1024 * 1024) / 8; // 8,388,608 ulongs per 64MB chunk

                var chunks = new List<ulong[]>();
                try
                {
                    for (int c = 0; c < numChunks && !_ramStop; c++)
                    {
                        chunks.Add(new ulong[wordsPerChunk]);
                    }
                }
                catch (OutOfMemoryException) { }

                job.RamAllocatedMb = chunks.Count * chunkMb;
                if (chunks.Count == 0)
                {
                    job.RamCurrentPattern = "Không đủ bộ nhớ trống";
                    return;
                }

                var sw = Stopwatch.StartNew();
                long totalBytesRW = 0;
                int pass = 0;

                while (!_ramStop)
                {
                    int patIdx = pass % 4;
                    if (patIdx == 0)
                    {
                        job.RamCurrentPattern = "Walking 1s / 0s";
                        foreach (var arr in chunks)
                        {
                            if (_ramStop) break;
                            for (int i = 0; i < arr.Length; i++)
                                arr[i] = (i & 1) == 0 ? (1UL << (i & 63)) : ~(1UL << (i & 63));
                            for (int i = 0; i < arr.Length; i++)
                            {
                                ulong exp = (i & 1) == 0 ? (1UL << (i & 63)) : ~(1UL << (i & 63));
                                if (arr[i] != exp) Interlocked.Increment(ref job.RamBitErrors);
                            }
                            UpdateRamStats(job, arr.Length * 16L, ref totalBytesRW, sw);
                        }
                    }
                    else if (patIdx == 1)
                    {
                        job.RamCurrentPattern = "Checkerboard (0xAA55)";
                        const ulong p1 = 0xAAAAAAAAAAAAAAAAUL;
                        const ulong p2 = 0x5555555555555555UL;
                        foreach (var arr in chunks)
                        {
                            if (_ramStop) break;
                            for (int i = 0; i < arr.Length; i++)
                                arr[i] = ((i & 1) == 0) ? p1 : p2;
                            for (int i = 0; i < arr.Length; i++)
                            {
                                ulong exp = ((i & 1) == 0) ? p1 : p2;
                                if (arr[i] != exp) Interlocked.Increment(ref job.RamBitErrors);
                            }
                            UpdateRamStats(job, arr.Length * 16L, ref totalBytesRW, sw);
                        }
                    }
                    else if (patIdx == 2)
                    {
                        job.RamCurrentPattern = "Moving Inversions";
                        foreach (var arr in chunks)
                        {
                            if (_ramStop) break;
                            for (int i = 0; i < arr.Length; i++) arr[i] = ulong.MaxValue;
                            for (int i = 0; i < arr.Length; i++)
                            {
                                if (arr[i] != ulong.MaxValue) Interlocked.Increment(ref job.RamBitErrors);
                                arr[i] = 0UL;
                            }
                            for (int i = 0; i < arr.Length; i++)
                            {
                                if (arr[i] != 0UL) Interlocked.Increment(ref job.RamBitErrors);
                            }
                            UpdateRamStats(job, arr.Length * 32L, ref totalBytesRW, sw);
                        }
                    }
                    else
                    {
                        job.RamCurrentPattern = "Random Xorshift64";
                        const ulong seedBase = 0x9E3779B97F4A7C15UL;
                        int ci = 0;
                        foreach (var arr in chunks)
                        {
                            if (_ramStop) break;
                            ulong x = seedBase ^ (ulong)(ci * 0x1000003 + pass + 1);
                            for (int i = 0; i < arr.Length; i++)
                            {
                                x ^= x << 13;
                                x ^= x >> 7;
                                x ^= x << 17;
                                arr[i] = x;
                            }
                            x = seedBase ^ (ulong)(ci * 0x1000003 + pass + 1);
                            for (int i = 0; i < arr.Length; i++)
                            {
                                x ^= x << 13;
                                x ^= x >> 7;
                                x ^= x << 17;
                                if (arr[i] != x) Interlocked.Increment(ref job.RamBitErrors);
                            }
                            ci++;
                            UpdateRamStats(job, arr.Length * 16L, ref totalBytesRW, sw);
                        }
                    }

                    if (!_ramStop)
                    {
                        pass++;
                        job.RamPasses = pass;
                        if (job.Intensity == 0) Thread.Sleep(40);
                    }
                }

                chunks.Clear();
                GC.Collect();
            })
            {
                IsBackground = true,
                Priority = ThreadPriority.BelowNormal,
                Name = "LapDoctor_RamStress"
            };
            _ramThread.Start();
        }

        private static void UpdateRamStats(StressJobState job, long deltaBytes, ref long totalBytes, Stopwatch sw)
        {
            totalBytes += deltaBytes;
            job.RamScannedGb = totalBytes / 1073741824.0;
            double sec = Math.Max(0.05, sw.Elapsed.TotalSeconds);
            job.RamSpeedMBps = (totalBytes / 1048576.0) / sec;
        }

        private void AutoDownloadAndLaunchFurMark(StressJobState j)
        {
            var dl = DownloadFurMarkPortable();
            lock (_lock)
            {
                j.PreparingFurMark = false;
                if (!j.Running) return; // User clicked Stop while downloading

                string exe = FindFurMarkExecutable(j.CustomFurMarkPath);
                j.DetectedFurMarkPath = exe;
                j.ElapsedSec = 0;
                j.Samples.Clear();
                j.StartedAt = DateTime.Now;

                if (!string.IsNullOrEmpty(exe) && File.Exists(exe))
                {
                    j.UsingWebGlFallback = false;
                    j.StatusMessage = "Đã tự tải & nhận diện FurMark tại: " + exe;
                    string err;
                    if (!LaunchFurMarkProcess(exe, j.Preset, j.DurationSec, out err))
                    {
                        j.UsingWebGlFallback = true;
                        j.StatusMessage = "Không khởi chạy được FurMark (" + err + ") — chuyển sang GPU Shader tích hợp.";
                    }
                }
                else
                {
                    // Offline PC fallback: run built-in WebGL2 GPU Raymarch Shader so GPU stress test still works!
                    j.UsingWebGlFallback = true;
                    j.StatusMessage = "Không có mạng để tải FurMark — tự chuyển sang GPU Shader tích hợp.";
                }
            }
        }

        public string RefreshDetectedFurMark(string customPath = null)
        {
            lock (_lock)
            {
                var j = _jobs["gpu"];
                if (customPath != null) j.CustomFurMarkPath = customPath.Trim();
                j.DetectedFurMarkPath = FindFurMarkExecutable(j.CustomFurMarkPath);
                return j.DetectedFurMarkPath;
            }
        }

        private bool LaunchFurMarkProcess(string exePath, string preset, int durationSec, out string err)
        {
            err = "";
            try
            {
                if (string.IsNullOrWhiteSpace(exePath) || !File.Exists(exePath))
                {
                    err = "Không tìm thấy tệp thực thi FurMark: " + exePath;
                    return false;
                }

                string dir = Path.GetDirectoryName(exePath) ?? AppDomain.CurrentDomain.BaseDirectory;
                string fileName = Path.GetFileName(exePath);

                int w = 1920, h = 1080;
                if (preset == "720p") { w = 1280; h = 720; }
                else if (preset == "1440p") { w = 2560; h = 1440; }
                else if (preset == "4K") { w = 3840; h = 2160; }

                // Detect FurMark 2 reliably (FileVersion on FurMark 2 CLI furmark.exe is often 0.0.0.0!)
                bool isFurMark2 = false;
                try
                {
                    var fvi = FileVersionInfo.GetVersionInfo(exePath);
                    if (fvi.FileMajorPart >= 2) isFurMark2 = true;
                }
                catch { }
                if (!isFurMark2)
                {
                    if (exePath.IndexOf("FurMark2", StringComparison.OrdinalIgnoreCase) >= 0 ||
                        exePath.IndexOf("FurMark_2", StringComparison.OrdinalIgnoreCase) >= 0 ||
                        exePath.IndexOf("FurMark_win64", StringComparison.OrdinalIgnoreCase) >= 0 ||
                        fileName.Equals("FurMark_GUI.exe", StringComparison.OrdinalIgnoreCase) ||
                        File.Exists(Path.Combine(dir, "FurMark_GUI.exe")) ||
                        File.Exists(Path.Combine(dir, "gxl_x64.dll")) ||
                        File.Exists(Path.Combine(dir, "geexlab_x64.dll")) ||
                        Directory.Exists(Path.Combine(dir, "libs")))
                    {
                        isFurMark2 = true;
                    }
                }

                // If user picked FurMark_GUI.exe and CLI furmark.exe exists beside it, prefer CLI for auto-run
                string launchExe = exePath;
                bool isGuiOnly = fileName.Equals("FurMark_GUI.exe", StringComparison.OrdinalIgnoreCase);
                if (isGuiOnly)
                {
                    string cliBeside = Path.Combine(dir, "furmark.exe");
                    if (File.Exists(cliBeside))
                    {
                        launchExe = cliBeside;
                        isGuiOnly = false;
                    }
                }

                string cliArgs = "";
                if (!isGuiOnly)
                {
                    cliArgs = isFurMark2
                        ? string.Format("--demo furmark-gl --width {0} --height {1} --max-time {2}", w, h, durationSec + 5)
                        : string.Format("/nogui /width={0} /height={1} /msaa=0 /max_time={2} /run_mode=1", w, h, (durationSec + 5) * 1000);
                }

                var psi = new ProcessStartInfo
                {
                    FileName = launchExe,
                    Arguments = cliArgs,
                    WorkingDirectory = dir,
                    UseShellExecute = isGuiOnly
                };
                _furmarkProc = Process.Start(psi);
                if (_furmarkProc == null) { err = "Process.Start trả về null"; return false; }

                // Wait briefly to verify CLI process didn't exit immediately due to unsupported flag/driver quirk
                Thread.Sleep(850);
                if (_furmarkProc.HasExited && !isGuiOnly)
                {
                    // Fallback: launch FurMark_GUI.exe (or exePath with no CLI args) via ShellExecute so user always gets FurMark window!
                    string guiFallback = Path.Combine(dir, "FurMark_GUI.exe");
                    string fbExe = File.Exists(guiFallback) ? guiFallback : exePath;
                    try
                    {
                        _furmarkProc.Dispose();
                        _furmarkProc = Process.Start(new ProcessStartInfo
                        {
                            FileName = fbExe,
                            WorkingDirectory = dir,
                            UseShellExecute = true
                        });
                        return _furmarkProc != null;
                    }
                    catch (Exception ex2)
                    {
                        err = "CLI thoát sớm, fallback GUI lỗi: " + ex2.Message;
                        return false;
                    }
                }
                return true;
            }
            catch (Exception ex)
            {
                err = ex.Message;
                return false;
            }
        }

        private void OnTick(object state)
        {
            lock (_lock)
            {
                foreach (var kv in _jobs)
                {
                    var j = kv.Value;
                    if (!j.Running || j.PreparingFurMark) continue;

                    j.ElapsedSec++;
                    if (j.Kind == "cpu")
                    {
                        j.Samples.Add(new StressSample
                        {
                            Sec = j.ElapsedSec,
                            Temp = _hw.CurrentCpuTemp,
                            Load = _hw.CurrentCpuLoad,
                            Clock = _hw.CurrentCpuClockGhz,
                            Power = _hw.CurrentCpuPowerW
                        });
                        if (j.TempLimit > 0 && _hw.CurrentCpuTemp >= j.TempLimit)
                        {
                            StopJobInternal(j, "Dừng tự động an toàn: Nhiệt độ CPU chạm ngưỡng " + _hw.CurrentCpuTemp.ToString("0") + "°C");
                            continue;
                        }
                    }
                    else if (j.Kind == "gpu")
                    {
                        j.Samples.Add(new StressSample
                        {
                            Sec = j.ElapsedSec,
                            Temp = _hw.CurrentGpuTemp,
                            Load = _hw.CurrentGpuLoad,
                            Clock = _hw.CurrentGpuClockMhz,
                            Power = _hw.CurrentGpuPowerW
                        });
                        if (j.TempLimit > 0 && _hw.CurrentGpuTemp >= j.TempLimit)
                        {
                            StopJobInternal(j, "Dừng tự động an toàn: Nhiệt độ GPU chạm ngưỡng " + _hw.CurrentGpuTemp.ToString("0") + "°C");
                            continue;
                        }
                        if (!j.UsingWebGlFallback && _furmarkProc != null)
                        {
                            try
                            {
                                if (_furmarkProc.HasExited && j.ElapsedSec >= 3)
                                {
                                    StopJobInternal(j, "Cửa sổ FurMark đã đóng sau " + FormatMmSs(j.ElapsedSec));
                                    continue;
                                }
                            }
                            catch { }
                        }
                    }

                    if (j.ElapsedSec >= j.DurationSec)
                    {
                        StopJobInternal(j, "Hoàn thành bài kiểm tra");
                    }
                }
            }
        }

        private void StopJobInternal(StressJobState j, string why)
        {
            if (!j.Running) return;
            j.Running = false;
            j.PreparingFurMark = false;
            j.StatusMessage = "";

            if (j.Kind == "cpu")
            {
                _cpuStop = true;
                _cpuThreads.Clear();
            }
            else if (j.Kind == "ram")
            {
                _ramStop = true;
                j.RamCurrentPattern = "Đã dừng";
            }
            else if (j.Kind == "disk")
            {
                _diskStop = true;
            }
            else if (j.Kind == "gpu")
            {
                if (_furmarkProc != null)
                {
                    try { if (!_furmarkProc.HasExited) _furmarkProc.Kill(); } catch { }
                    try { _furmarkProc.Dispose(); } catch { }
                    _furmarkProc = null;
                }
            }

            // Build result summary & write CSV telemetry log
            if (j.Kind == "ram")
            {
                bool ok = j.RamBitErrors == 0;
                j.LastResult = new Dictionary<string, object>
                {
                    { "why", why },
                    { "verdict", ok ? "good" : "bad" },
                    { "vt", ok ? "RAM ổn định, 0 lỗi bit" : ("Phát hiện " + j.RamBitErrors + " lỗi bit bộ nhớ!") },
                    { "rows", new List<string[]>
                        {
                            new[] { "Vùng nhớ cấp phát kiểm tra", j.RamAllocatedMb.ToString("F0") + " MB" },
                            new[] { "Tổng dữ liệu đã đọc/ghi", j.RamScannedGb.ToString("F2", CultureInfo.InvariantCulture) + " GB" },
                            new[] { "Số lượt mẫu hoàn tất", Math.Max(1, j.RamPasses).ToString() },
                            new[] { "Lỗi bit phát hiện", j.RamBitErrors.ToString() },
                            new[] { "Băng thông đo thực tế", "≈ " + j.RamSpeedMBps.ToString("N0", CultureInfo.GetCultureInfo("vi-VN")) + " MB/s" },
                            new[] { "Thời lượng chạy", FormatMmSs(j.ElapsedSec) }
                        }
                    }
                };
            }
            else if (j.Kind == "disk")
            {
                bool ok = j.DiskReadErrors == 0;
                double avgSpeed = j.ElapsedSec > 0 ? (j.DiskReadGb * 1024.0 / j.ElapsedSec) : j.DiskReadSpeedMBps;
                j.LastResult = new Dictionary<string, object>
                {
                    { "why", why },
                    { "verdict", ok ? "good" : "bad" },
                    { "vt", ok ? "Ổ cứng đọc ổn định, 0 lỗi đọc" : ("Phát hiện " + j.DiskReadErrors + " lỗi đọc (nguy cơ Bad Sector)!") },
                    { "rows", new List<string[]>
                        {
                            new[] { "Chế độ kiểm tra", j.DiskMode },
                            new[] { "Tốc độ đọc trung bình", Math.Round(avgSpeed, 0).ToString("N0", CultureInfo.GetCultureInfo("vi-VN")) + " MB/s" },
                            new[] { "Tốc độ đọc cao nhất", Math.Round(j.DiskPeakSpeedMBps, 0).ToString("N0", CultureInfo.GetCultureInfo("vi-VN")) + " MB/s" },
                            new[] { "Tổng dung lượng đã đọc", j.DiskReadGb.ToString("F2", CultureInfo.InvariantCulture) + " GB" },
                            new[] { "Số lỗi đọc (Read Errors)", j.DiskReadErrors.ToString() },
                            new[] { "Thời lượng chạy", FormatMmSs(j.ElapsedSec) }
                        }
                    }
                };
            }
            else
            {
                int n = Math.Max(1, j.Samples.Count);
                double pkTemp = j.Samples.Count > 0 ? j.Samples.Max(s => s.Temp) : 0;
                double avgTemp = j.Samples.Count > 0 ? j.Samples.Average(s => s.Temp) : 0;
                double avgLoad = j.Samples.Count > 0 ? j.Samples.Average(s => s.Load) : 0;
                double avgClk = j.Samples.Count > 0 ? j.Samples.Average(s => s.Clock) : 0;
                double avgPwr = j.Samples.Count > 0 ? j.Samples.Average(s => s.Power) : 0;
                int thrSec = j.Samples.Count(s => s.Temp >= (j.Kind == "cpu" ? 93 : 84));

                string csvPath = SaveTelemetryCsv(j);
                j.LastCsvPath = csvPath;

                double warnLim = j.Kind == "cpu" ? 86 : 80;
                string verdict = pkTemp == 0 ? "good" : (pkTemp <= warnLim ? "good" : (pkTemp <= warnLim + 9 ? "warn" : "bad"));
                string vt = pkTemp == 0
                    ? "Ổn định (xung nhịp giữ tốt)"
                    : (verdict == "good" ? "Tản nhiệt tốt, xung nhịp ổn định"
                     : verdict == "warn" ? "Nhiệt khá cao, nên vệ sinh quạt / tra keo nếu dùng nặng lâu dài"
                     : "Quá nhiệt! Cần kiểm tra quạt tản nhiệt và keo tản nhiệt");

                string engineNote = j.Kind == "gpu"
                    ? (j.UsingWebGlFallback ? "WebGL2 Raymarch Shader tích hợp" : ("FurMark (" + Path.GetFileName(j.DetectedFurMarkPath) + ")"))
                    : (Environment.ProcessorCount + " luồng Native C#");

                j.LastResult = new Dictionary<string, object>
                {
                    { "why", why + (!string.IsNullOrEmpty(csvPath) ? (" · Đã lưu log: " + Path.GetFileName(csvPath)) : "") },
                    { "verdict", verdict },
                    { "vt", vt },
                    { "rows", new List<string[]>
                        {
                            new[] { "Chế độ tải", engineNote },
                            new[] { "Nhiệt độ cao nhất", pkTemp > 0 ? (pkTemp.ToString("F1", CultureInfo.InvariantCulture) + " °C") : "Không có cảm biến" },
                            new[] { "Nhiệt độ trung bình", avgTemp > 0 ? (avgTemp.ToString("F1", CultureInfo.InvariantCulture) + " °C") : "—" },
                            new[] { "Tải trung bình", avgLoad.ToString("F0", CultureInfo.InvariantCulture) + "%" },
                            new[] { "Xung trung bình", j.Kind == "cpu" ? (avgClk.ToString("F2", CultureInfo.InvariantCulture) + " GHz") : (avgClk.ToString("F0", CultureInfo.InvariantCulture) + " MHz") },
                            new[] { "Công suất trung bình", avgPwr.ToString("F1", CultureInfo.InvariantCulture) + " W" },
                            new[] { "Thời gian chạm ngưỡng nóng", thrSec + " giây" },
                            new[] { "Thời lượng chạy", FormatMmSs(j.ElapsedSec) }
                        }
                    }
                };
            }
        }

        private static string SaveTelemetryCsv(StressJobState j)
        {
            try
            {
                if (j.Samples.Count == 0) return "";
                string dir = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "logs");
                Directory.CreateDirectory(dir);
                string file = Path.Combine(dir, string.Format("stress_{0}_{1:yyyyMMdd_HHmmss}.csv", j.Kind, DateTime.Now));
                var sb = new StringBuilder();
                sb.AppendLine("Second,Temp_C,Load_Pct,Clock,Power_W");
                foreach (var s in j.Samples)
                {
                    sb.AppendLine(string.Format(CultureInfo.InvariantCulture, "{0},{1:0.1},{2:0.1},{3:0.00},{4:0.1}",
                        s.Sec, s.Temp, s.Load, s.Clock, s.Power));
                }
                File.WriteAllText(file, sb.ToString(), Encoding.UTF8);
                return file;
            }
            catch { return ""; }
        }

        private static string FormatMmSs(int s)
        {
            return (s / 60).ToString("00") + ":" + (s % 60).ToString("00");
        }

        private void LaunchDiskReadWorker(StressJobState job)
        {
            _diskStop = false;
            _diskThread = new Thread(() =>
            {
                const uint GENERIC_READ = 0x80000000;
                const uint FILE_SHARE_READ = 0x00000001;
                const uint FILE_SHARE_WRITE = 0x00000002;
                const uint OPEN_EXISTING = 3;
                const uint FILE_FLAG_NO_BUFFERING = 0x20000000;
                const uint FILE_FLAG_SEQUENTIAL_SCAN = 0x08000000;
                const uint FILE_FLAG_RANDOM_ACCESS = 0x10000000;

                bool isRnd4k = string.Equals(job.Preset, "RND4K", StringComparison.OrdinalIgnoreCase);
                // Queue depth (parallel threads) like CrystalDiskMark SEQ1M Q8 / RND4K Q32
                int workers = isRnd4k
                    ? (job.Intensity == 0 ? 1 : (job.Intensity == 1 ? 8 : 16))
                    : (job.Intensity == 0 ? 2 : (job.Intensity == 1 ? 4 : 8));
                uint chunkBytes = isRnd4k ? 4096u : (1024u * 1024u); // 4 KB (RND4K) or 1 MB (SEQ1M)
                uint ioFlags = FILE_FLAG_NO_BUFFERING | (isRnd4k ? FILE_FLAG_RANDOM_ACCESS : FILE_FLAG_SEQUENTIAL_SCAN);
                string devPath = @"\\.\PhysicalDrive" + job.DiskDriveIndex;

                // Probe whether raw PhysicalDrive Direct I/O is accessible (requires Admin)
                SafeFileHandle probe = CreateFile(devPath, GENERIC_READ, FILE_SHARE_READ | FILE_SHARE_WRITE, IntPtr.Zero, OPEN_EXISTING, ioFlags, IntPtr.Zero);
                if (probe != null && !probe.IsInvalid)
                {
                    probe.Dispose();
                    job.DiskMode = string.Format("Direct I/O {0} Q{1} · PhysicalDrive{2} (0 ghi)", isRnd4k ? "RND4K" : "SEQ1M", workers, job.DiskDriveIndex);

                    long totalBytes = 0;
                    long totalErrors = 0;
                    var threads = new List<Thread>();

                    for (int w = 0; w < workers; w++)
                    {
                        int workerId = w;
                        var th = new Thread(() =>
                        {
                            SafeFileHandle h = CreateFile(devPath, GENERIC_READ, FILE_SHARE_READ | FILE_SHARE_WRITE, IntPtr.Zero, OPEN_EXISTING, ioFlags, IntPtr.Zero);
                            if (h == null || h.IsInvalid) return;

                            // 4096-byte page-aligned unmanaged buffer (required by FILE_FLAG_NO_BUFFERING, zero GC copy!)
                            IntPtr rawPtr = Marshal.AllocHGlobal((int)chunkBytes + 4096);
                            IntPtr alignedPtr = new IntPtr(((rawPtr.ToInt64() + 4095) & ~4095L));
                            try
                            {
                                using (h)
                                {
                                    // Each worker reads a distinct region to avoid overlapping cache/queue contention
                                    long baseOffset = (long)workerId * (isRnd4k ? 64L : 512L) * 1024L * 1024L;
                                    long maxSpan = isRnd4k ? (1024L * 1024L * 1024L) : (16L * 1024L * 1024L * 1024L);
                                    long pos = baseOffset;
                                    long dummy;
                                    var rng = new Random(Environment.TickCount ^ (workerId * 7919));
                                    if (!SetFilePointerEx(h, pos, out dummy, 0))
                                    {
                                        pos = 0;
                                        SetFilePointerEx(h, 0, out dummy, 0);
                                    }

                                    while (!_diskStop && job.Running)
                                    {
                                        if (isRnd4k)
                                        {
                                            // 4KB aligned random offset within 1GB test zone (CrystalDiskMark RND4K style)
                                            long blockIdx = rng.Next(0, 262144); // 262,144 * 4KB = 1 GB
                                            pos = blockIdx * 4096L;
                                            if (!SetFilePointerEx(h, pos, out dummy, 0))
                                            {
                                                pos = 0;
                                                SetFilePointerEx(h, 0, out dummy, 0);
                                            }
                                        }
                                        uint nRead;
                                        bool ok = ReadFile(h, alignedPtr, chunkBytes, out nRead, IntPtr.Zero);
                                        if (!ok)
                                        {
                                            int err = Marshal.GetLastWin32Error();
                                            if (err == 38 || err == 87 || err == 131)
                                            {
                                                pos = 0;
                                                SetFilePointerEx(h, 0, out dummy, 0);
                                                continue;
                                            }
                                            Interlocked.Increment(ref totalErrors);
                                            pos += chunkBytes;
                                            if (!SetFilePointerEx(h, pos, out dummy, 0))
                                            {
                                                pos = 0;
                                                SetFilePointerEx(h, 0, out dummy, 0);
                                            }
                                            continue;
                                        }
                                        if (nRead == 0)
                                        {
                                            pos = 0;
                                            SetFilePointerEx(h, 0, out dummy, 0);
                                            continue;
                                        }
                                        Interlocked.Add(ref totalBytes, nRead);
                                        if (!isRnd4k)
                                        {
                                            pos += nRead;
                                            if (pos - baseOffset >= maxSpan)
                                            {
                                                pos = baseOffset;
                                                SetFilePointerEx(h, pos, out dummy, 0);
                                            }
                                        }
                                    }
                                }
                            }
                            finally
                            {
                                Marshal.FreeHGlobal(rawPtr);
                            }
                        })
                        {
                            IsBackground = true,
                            Name = "LapDoctor_DiskRead_" + w
                        };
                        threads.Add(th);
                        th.Start();
                    }

                    // Aggregate throughput sampler every 350ms
                    var sw = Stopwatch.StartNew();
                    long prevBytes = 0;
                    while (!_diskStop && job.Running)
                    {
                        Thread.Sleep(350);
                        long curBytes = Interlocked.Read(ref totalBytes);
                        long delta = curBytes - prevBytes;
                        double sec = Math.Max(0.05, sw.Elapsed.TotalSeconds);
                        double mbps = (delta / 1048576.0) / sec;
                        job.DiskReadSpeedMBps = mbps;
                        if (mbps > job.DiskPeakSpeedMBps) job.DiskPeakSpeedMBps = mbps;
                        job.DiskReadGb = curBytes / 1073741824.0;
                        job.DiskReadErrors = Interlocked.Read(ref totalErrors);
                        prevBytes = curBytes;
                        sw.Restart();
                    }

                    foreach (var th in threads)
                    {
                        try { th.Join(500); } catch { }
                    }
                    job.DiskReadGb = Interlocked.Read(ref totalBytes) / 1073741824.0;
                    job.DiskReadErrors = Interlocked.Read(ref totalErrors);
                    return;
                }

                // Non-Admin fallback: read-only scan of Windows System32 binaries (still 0 writes!)
                job.DiskMode = "Đọc tệp hệ thống (Không cần Admin · 0 ghi)";
                try
                {
                    byte[] buf = new byte[512 * 1024];
                    string sysDir = Environment.GetFolderPath(Environment.SpecialFolder.System);
                    var files = Directory.GetFiles(sysDir, "*.dll");
                    var sw = Stopwatch.StartNew();
                    long windowBytes = 0;
                    long totalBytes = 0;
                    while (!_diskStop && job.Running && files.Length > 0)
                    {
                        for (int i = 0; i < files.Length && !_diskStop && job.Running; i++)
                        {
                            try
                            {
                                using (var fs = new FileStream(files[i], FileMode.Open, FileAccess.Read, FileShare.ReadWrite, 262144, FileOptions.SequentialScan))
                                {
                                    int n;
                                    while ((n = fs.Read(buf, 0, buf.Length)) > 0 && !_diskStop && job.Running)
                                    {
                                        windowBytes += n;
                                        totalBytes += n;
                                    }
                                }
                            }
                            catch { }

                            if (sw.ElapsedMilliseconds >= 400)
                            {
                                double mbps = (windowBytes / 1048576.0) / Math.Max(0.05, sw.Elapsed.TotalSeconds);
                                job.DiskReadSpeedMBps = mbps;
                                if (mbps > job.DiskPeakSpeedMBps) job.DiskPeakSpeedMBps = mbps;
                                job.DiskReadGb = totalBytes / 1073741824.0;
                                windowBytes = 0;
                                sw.Restart();
                            }
                        }
                    }
                    job.DiskReadGb = totalBytes / 1073741824.0;
                }
                catch { }
            })
            {
                IsBackground = true,
                Priority = ThreadPriority.BelowNormal,
                Name = "LapDoctor_DiskReadStress"
            };
            _diskThread.Start();
        }

        public void Dispose()
        {
            try { if (_tickTimer != null) _tickTimer.Dispose(); } catch { }
            _cpuStop = true;
            _ramStop = true;
            _diskStop = true;
            if (_furmarkProc != null)
            {
                try { if (!_furmarkProc.HasExited) _furmarkProc.Kill(); } catch { }
            }
        }
    }
}
