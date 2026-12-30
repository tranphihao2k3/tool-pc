using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Management;
using System.Net;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using Microsoft.Win32;

namespace LapDoctor
{
    public class DriverDeviceItem
    {
        public string Id;
        public string DeviceId;
        public string Name;
        public string Manufacturer;
        public string Category;      // display | net | audio | chipset | storage | input | other
        public string CategoryLabel;
        public string PnpClass;
        public string InstalledVersion;
        public string InstalledDate;
        public string InstalledProvider;
        public string InfName;
        public bool IsSigned;
        public int ErrorCode;
        public string ErrorText;
        public string InstallError;
        public string HardwareId;
        public List<string> HardwareIds = new List<string>();
        public int MatchRank = int.MaxValue;
        public List<string> AllHardwareIds = new List<string>();
        public bool IsBasic;

        // Status: "missing" | "update" | "ok"
        public string Status;

        // Online update info (WUA, Microsoft Update Catalog, ASUS OEM, Lenovo OEM, NVIDIA Official, Offline INF)
        public bool HasOnlinePackage;
        public string Source;        // wua | catalog | asus_oem | lenovo_oem | nvidia_official | offline
        public string SourceLabel;
        public string DirectDownloadUrl;
        public string SilentInstallArgs;
        public string OfflinePath;
        public string RecommendLevel; // critical | recommended | optional | stable
        public string RecommendLabel; // Bắt buộc cài | Nên cập nhật | Giữ ổn định | Ổn định
        public string ChipVendorName;
        public string ChipVendorUrl;
        public bool MissingOffer
        {
            get
            {
                return Status == "missing" && HasOnlinePackage &&
                    (Source == "wua" || Source == "offline" || Source == "asus_oem" || Source == "lenovo_oem" || Source == "nvidia_official" || Source == "catalog");
            }
        }
        public string UpdateTitle;
        public string UpdateVersion;
        public string UpdateDate;
        public double UpdateSizeMb;
        public string CatalogUpdateId;
        public string WuaUpdateId;
        public bool RebootRequired;
    }

    public class DriverProgressState
    {
        public bool Scanning;
        public int ScanPct;
        public string ScanPhase = "Chưa quét";
        public bool OnlineChecked;
        public string OnlineNote = "";

        public bool Running;
        public string Mode = ""; // "install" | "backup" | "restore"
        public bool CancelRequested;
        public int TotalCount;
        public int CompletedCount;
        public string CurrentId = "";
        public string CurrentName = "";
        public string Phase = "Sẵn sàng";
        public int CurrentPct;
        public double DownloadedMb;
        public double TotalMb;
        public double SpeedMBs;
        public bool RebootNeeded;
        public Dictionary<string, string> ItemStates = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        public Dictionary<string, int> ItemPcts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        public List<string> Logs = new List<string>();
    }

    public partial class DriverService : IDisposable
    {
        private readonly object _lock = new object();
        private readonly HardwareService _hw;
        private readonly DriverProgressState _prog = new DriverProgressState();
        private List<DriverDeviceItem> _items = new List<DriverDeviceItem>();
        private Dictionary<string, object> _wuaUpdateObjects = new Dictionary<string, object>(StringComparer.OrdinalIgnoreCase);

        private string _driversRootDir;
        private volatile bool _cancelFlag;
        private HttpWebRequest _activeReq;
        private Process _activeProc;
        private Thread _scanThread;
        private Thread _workThread;
        private DateTime _lastScanUtc = DateTime.MinValue;
        private int _stateVersion = 1;

        public DriverService(HardwareService hw)
        {
            _hw = hw;
            AppInstallerService.EnableModernTls();
            _driversRootDir = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "drivers");
        }

        private string EnsureDriversDir(string sub)
        {
            string dir = string.IsNullOrEmpty(sub) ? _driversRootDir : Path.Combine(_driversRootDir, sub);
            try
            {
                Directory.CreateDirectory(dir);
                string probe = Path.Combine(dir, ".wtest_" + Guid.NewGuid().ToString("N").Substring(0, 6));
                File.WriteAllBytes(probe, new byte[] { 1 });
                File.Delete(probe);
                return dir;
            }
            catch
            {
                string fallback = Path.Combine(Path.GetTempPath(), "LapTool_Drivers");
                if (!string.IsNullOrEmpty(sub)) fallback = Path.Combine(fallback, sub);
                try { Directory.CreateDirectory(fallback); } catch { }
                return fallback;
            }
        }

        private void AddLog(string msg)
        {
            string line = "[" + DateTime.Now.ToString("HH:mm:ss") + "] " + msg;
            lock (_lock)
            {
                _prog.Logs.Add(line);
                if (_prog.Logs.Count > 250)
                    _prog.Logs.RemoveRange(0, _prog.Logs.Count - 250);
            }
        }

        public Dictionary<string, object> GetStateSnapshot()
        {
            bool needAutoCatalog = false;
            lock (_lock)
            {
                // Quét tức thì từ Device Manager (SetupAPI ~30-50ms) ngay lần đầu mở tab
                if (_lastScanUtc == DateTime.MinValue && !_prog.Scanning && !_prog.Running)
                {
                    var fast = ScanLocalDevices();
                    fast.Sort(CompareDriverItems);
                    _items = fast;
                    _lastScanUtc = DateTime.UtcNow;
                    _stateVersion++;
                    foreach (var x in _items)
                    {
                        if (x.Status == "missing") { needAutoCatalog = true; break; }
                    }
                    int basicTotal = 0;
                    foreach (var x in _items) { if (x.IsBasic) basicTotal++; }
                    _prog.OnlineNote = needAutoCatalog
                        ? "Đã quét nhanh Device Manager (" + basicTotal + " driver cơ bản). Đang tự tìm gói tải cho thiết bị thiếu driver…"
                        : ("Đã quét nhanh Device Manager (" + basicTotal + " driver cơ bản) — Không có thiết bị báo lỗi hay thiếu driver.");
                }
            }

            if (needAutoCatalog)
            {
                StartScanAsync(false);
            }

            lock (_lock)
            {
                var list = new List<Dictionary<string, object>>();
                int missingCnt = 0;
                int updateCnt = 0;
                int okCnt = 0;
                int basicCnt = 0;
                int basicOkCnt = 0;
                int criticalCnt = 0;
                int recommendedCnt = 0;
                var oem = GetMachineOemProfile();

                foreach (var it in _items)
                {
                    if (string.IsNullOrEmpty(it.RecommendLevel))
                        EvaluateRecommendation(it);
                    if (it.IsBasic) basicCnt++;
                    if (it.Status == "missing") missingCnt++;
                    else if (it.Status == "update") updateCnt++;
                    else
                    {
                        okCnt++;
                        if (it.IsBasic) basicOkCnt++;
                    }
                    if (it.RecommendLevel == "critical") criticalCnt++;
                    else if (it.RecommendLevel == "recommended") recommendedCnt++;

                    list.Add(new Dictionary<string, object>
                    {
                        { "id", it.Id },
                        { "deviceId", it.DeviceId ?? "" },
                        { "name", it.Name ?? "" },
                        { "manufacturer", it.Manufacturer ?? "" },
                        { "cat", it.Category ?? "other" },
                        { "catLabel", it.CategoryLabel ?? "Khác" },
                        { "pnpClass", it.PnpClass ?? "" },
                        { "isBasic", it.IsBasic },
                        { "installedVer", it.InstalledVersion ?? "" },
                        { "installedDate", it.InstalledDate ?? "" },
                        { "installedProvider", it.InstalledProvider ?? "" },
                        { "infName", it.InfName ?? "" },
                        { "isSigned", it.IsSigned },
                        { "errorCode", it.ErrorCode },
                        { "errorText", it.ErrorText ?? "" },
                        { "installError", it.InstallError ?? "" },
                        { "hwid", it.HardwareId ?? "" },
                        { "matchId", it.MatchRank < it.AllHardwareIds.Count ? it.AllHardwareIds[it.MatchRank] : "" },
                        { "compatibleMatch", it.MatchRank != int.MaxValue && it.MatchRank >= it.HardwareIds.Count },
                        { "status", it.Status ?? "ok" },
                        { "hasOnline", it.HasOnlinePackage },
                        { "missingOffer", it.MissingOffer },
                        { "source", it.Source ?? "" },
                        { "sourceLabel", it.SourceLabel ?? "" },
                        { "recLevel", it.RecommendLevel ?? "stable" },
                        { "recLabel", it.RecommendLabel ?? "Ổn định" },
                        { "chipVendor", it.ChipVendorName ?? "" },
                        { "chipVendorUrl", it.ChipVendorUrl ?? "" },
                        { "updateTitle", it.UpdateTitle ?? "" },
                        { "updateVer", it.UpdateVersion ?? "" },
                        { "updateDate", it.UpdateDate ?? "" },
                        { "updateSizeMb", Math.Round(it.UpdateSizeMb, 2) },
                        { "rebootRequired", it.RebootRequired }
                    });
                }

                return new Dictionary<string, object>
                {
                    { "ok", true },
                    { "stateVer", _stateVersion },
                    { "isAdmin", _hw != null && _hw.IsAdmin },
                    { "driversDir", _driversRootDir },
                    { "defaultBackupDir", GetSmartDefaultBackupDirectory() },
                    { "oemBrand", oem.BrandLabel ?? "" },
                    { "oemModel", IsUsableOemToken(oem.BoardProduct) ? oem.BoardProduct : (oem.SystemModel ?? "") },
                    { "oemSupportUrl", oem.SupportUrl ?? "" },
                    { "scanned", _lastScanUtc != DateTime.MinValue },
                    { "lastScan", _lastScanUtc != DateTime.MinValue ? _lastScanUtc.ToLocalTime().ToString("HH:mm:ss dd/MM/yyyy") : "" },
                    { "totalCount", _items.Count },
                    { "basicCount", basicCnt },
                    { "basicOkCount", basicOkCnt },
                    { "missingCount", missingCnt },
                    { "updateCount", updateCnt },
                    { "criticalCount", criticalCnt },
                    { "recommendedCount", recommendedCnt },
                    { "okCount", okCnt },
                    { "items", list },
                    { "progress", BuildProgressDictNoLock() }
                };
            }
        }

        public Dictionary<string, object> GetProgressSnapshot()
        {
            lock (_lock)
            {
                return BuildProgressDictNoLock();
            }
        }

        private Dictionary<string, object> BuildProgressDictNoLock()
        {
            return new Dictionary<string, object>
            {
                { "ok", true },
                { "stateVer", _stateVersion },
                { "scanning", _prog.Scanning },
                { "scanPct", _prog.ScanPct },
                { "scanPhase", _prog.ScanPhase ?? "" },
                { "onlineChecked", _prog.OnlineChecked },
                { "onlineNote", _prog.OnlineNote ?? "" },
                { "running", _prog.Running },
                { "mode", _prog.Mode ?? "" },
                { "total", _prog.TotalCount },
                { "done", _prog.CompletedCount },
                { "curId", _prog.CurrentId ?? "" },
                { "curName", _prog.CurrentName ?? "" },
                { "phase", _prog.Phase ?? "" },
                { "pct", _prog.CurrentPct },
                { "dlMb", Math.Round(_prog.DownloadedMb, 2) },
                { "totMb", Math.Round(_prog.TotalMb, 2) },
                { "speed", Math.Round(_prog.SpeedMBs, 2) },
                { "rebootNeeded", _prog.RebootNeeded },
                { "itemStates", new Dictionary<string, string>(_prog.ItemStates, StringComparer.OrdinalIgnoreCase) },
                { "itemPcts", new Dictionary<string, int>(_prog.ItemPcts, StringComparer.OrdinalIgnoreCase) },
                { "logs", new List<string>(_prog.Logs) }
            };
        }

        public Dictionary<string, object> StartScanAsync(bool checkWindowsUpdate, string offlineFolder = null)
        {
            lock (_lock)
            {
                if (_prog.Scanning)
                    return new Dictionary<string, object> { { "ok", true }, { "message", "Đang quét driver…" } };
                if (_prog.Running)
                    return new Dictionary<string, object> { { "ok", false }, { "message", "Đang cài đặt / sao lưu driver, vui lòng đợi xong hoặc bấm Dừng." } };

                _prog.ItemStates.Clear();
                _prog.ItemPcts.Clear();
                _prog.Mode = offlineFolder == null ? "scan" : "folder";
                _prog.Phase = "";
                _prog.Scanning = true;
                _prog.ScanPct = 15;
                _prog.ScanPhase = checkWindowsUpdate
                    ? "Đang quét Device Manager & kiểm tra bản mới từ Windows Update…"
                    : "Đang quét nhanh Driver cơ bản trong Device Manager…";
                _prog.OnlineChecked = false;
                _prog.OnlineNote = "";
            }

            _scanThread = new Thread(delegate() { RunScanWorker(checkWindowsUpdate, offlineFolder); });
            _scanThread.IsBackground = true;
            _scanThread.SetApartmentState(ApartmentState.MTA);
            _scanThread.Name = "LapDoctor_DriverScan";
            _scanThread.Start();

            return new Dictionary<string, object>
            {
                { "ok", true },
                { "message", checkWindowsUpdate ? "Đang kiểm tra bản cập nhật mới từ Windows Update…" : "Đang quét nhanh Driver cơ bản từ Device Manager…" }
            };
        }

        private void RunScanWorker(bool checkWindowsUpdate, string offlineFolder)
        {
            try
            {
                var sw = Stopwatch.StartNew();
                var scanned = ScanLocalDevices();
                scanned.Sort(CompareDriverItems);

                int missingCnt = 0;
                int basicCnt = 0;
                foreach (var x in scanned)
                {
                    if (x.IsBasic) basicCnt++;
                    if (x.Status == "missing") missingCnt++;
                }

                lock (_lock)
                {
                    _items = scanned;
                    _lastScanUtc = DateTime.UtcNow;
                    _stateVersion++;
                    _prog.ScanPct = checkWindowsUpdate ? 35 : (missingCnt > 0 ? 55 : 100);
                    _prog.ScanPhase = checkWindowsUpdate
                        ? "Đã quét Device Manager (" + basicCnt + " driver cơ bản). Đang dò bản cập nhật từ Windows Update…"
                        : (missingCnt > 0
                            ? "Phát hiện " + missingCnt + " thiết bị thiếu/lỗi driver. Đang tìm nhanh gói tải trên Microsoft Catalog…"
                            : "Hoàn tất quét nhanh Device Manager (" + basicCnt + " driver cơ bản).");
                }

                if (offlineFolder != null)
                {
                    ScanDriverFolder(scanned, offlineFolder);
                    return;
                }
                var oem = GetMachineOemProfile();
                if (checkWindowsUpdate)
                {
                    // Tầng 1: Dò máy chủ chính hãng OEM (ASUS WebAPI / Lenovo Catalog XML) & Hãng Chip NVIDIA Official
                    lock (_lock)
                    {
                        _prog.ScanPct = 28;
                        _prog.ScanPhase = "Đang dò kho driver chính hãng ("
                            + (!string.IsNullOrEmpty(oem.BrandLabel) ? (oem.BrandLabel + " / ") : "")
                            + "NVIDIA Official)…";
                    }
                    int asusFound = 0, lenovoFound = 0, nvFound = 0;
                    QueryAsusOemDrivers(scanned, oem, out asusFound);
                    QueryLenovoOemDrivers(scanned, oem, out lenovoFound);
                    QueryNvidiaOfficialDriver(scanned, oem, out nvFound);

                    // Tầng 2: Dò Windows Update Agent (WUA)
                    lock (_lock)
                    {
                        _prog.ScanPct = 52;
                        _prog.ScanPhase = "Đang kiểm tra bản cập nhật từ Windows Update Agent…";
                    }
                    int wuaFound = 0;
                    string wuaErr = null;
                    QueryWindowsUpdateDrivers(scanned, out wuaFound, out wuaErr);

                    // Tầng 3: Quét thư mục offline đi kèm USB (nếu có) + Microsoft Update Catalog thông minh (chạy tốt kể cả khi tắt Windows Update!)
                    lock (_lock)
                    {
                        _prog.ScanPct = 78;
                        _prog.ScanPhase = "Đang đối chiếu phiên bản mới trên Microsoft Update Catalog…";
                    }
                    if (missingCnt > 0) ScanDriverFolder(scanned, Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "tools", "drivers"));
                    int catFound = 0;
                    QuerySmartMicrosoftCatalog(scanned, oem, true, out catFound);

                    foreach (var x in scanned) EvaluateRecommendation(x);
                    lock (_lock) scanned.Sort(CompareDriverItems);

                    int totalOffers = scanned.Count(x => x.HasOnlinePackage);
                    var srcParts = new List<string>();
                    if (asusFound > 0) srcParts.Add(asusFound + " ASUS OEM");
                    if (lenovoFound > 0) srcParts.Add(lenovoFound + " Lenovo OEM");
                    if (nvFound > 0) srcParts.Add(nvFound + " NVIDIA Official");
                    if (wuaFound > 0) srcParts.Add(wuaFound + " Windows Update");
                    if (catFound > 0) srcParts.Add(catFound + " MS Catalog");

                    string note;
                    if (totalOffers > 0)
                        note = "Đã dò đa nguồn (" + string.Join(" · ", srcParts.ToArray()) + "): tìm thấy " + totalOffers + " gói driver mới/thiếu.";
                    else if (!string.IsNullOrEmpty(wuaErr))
                        note = "Đã dò kho Hãng & MS Catalog (Windows Update đang tắt): các driver hiện tại đã ở bản ổn định.";
                    else
                        note = "Đã kiểm tra kho Hãng, Windows Update & MS Catalog: toàn bộ driver đang ở bản mới và ổn định.";

                    lock (_lock)
                    {
                        _items = scanned;
                        _lastScanUtc = DateTime.UtcNow;
                        _stateVersion++;
                        _prog.OnlineChecked = true;
                        _prog.OnlineNote = note;
                        _prog.ScanPct = 100;
                        _prog.ScanPhase = "Hoàn tất dò driver đa nguồn.";
                    }
                }
                else
                {
                    // Chế độ Quét Nhanh Device Manager: nếu có thiết bị thiếu/lỗi driver -> tự dò nhanh USB + Hãng + MS Catalog
                    int autoFound = 0;
                    if (missingCnt > 0)
                    {
                        ScanDriverFolder(scanned, Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "tools", "drivers"));
                        int af = 0, lf = 0, nf = 0, cf = 0;
                        QueryAsusOemDrivers(scanned, oem, out af);
                        QueryLenovoOemDrivers(scanned, oem, out lf);
                        QueryNvidiaOfficialDriver(scanned, oem, out nf);
                        QuerySmartMicrosoftCatalog(scanned, oem, false, out cf);
                        autoFound = scanned.Count(x => x.Status == "missing" && x.HasOnlinePackage);
                        foreach (var x in scanned) EvaluateRecommendation(x);
                        lock (_lock) scanned.Sort(CompareDriverItems);
                    }

                    sw.Stop();
                    string note = missingCnt > 0
                        ? ("Quét nhanh (" + sw.ElapsedMilliseconds + " ms): phát hiện " + missingCnt + " thiết bị thiếu/lỗi, tìm thấy sẵn " + autoFound + " gói tải từ kho Hãng & MS Catalog.")
                        : ("Đã quét nhanh Device Manager trong " + sw.ElapsedMilliseconds + " ms (" + basicCnt + " driver cơ bản) — Đủ toàn bộ driver, bấm 'Dò đa nguồn' nếu muốn kiểm tra bản cập nhật mới.");

                    lock (_lock)
                    {
                        _items = scanned;
                        _lastScanUtc = DateTime.UtcNow;
                        _stateVersion++;
                        _prog.OnlineNote = note;
                        _prog.ScanPct = 100;
                        _prog.ScanPhase = "Hoàn tất quét nhanh Device Manager.";
                    }
                }
            }
            catch (Exception ex)
            {
                lock (_lock)
                {
                    _prog.ScanPhase = "Lỗi khi quét driver: " + ex.Message;
                    _prog.OnlineNote = ex.Message;
                }
            }
            finally
            {
                lock (_lock)
                {
                    _prog.Scanning = false;
                }
            }
        }

        private static int StatusRank(string s)
        {
            if (s == "missing") return 0;
            if (s == "update") return 1;
            return 2;
        }

        private static int CompareDriverItems(DriverDeviceItem a, DriverDeviceItem b)
        {
            int c = StatusRank(a.Status).CompareTo(StatusRank(b.Status));
            if (c != 0) return c;
            if (a.IsBasic != b.IsBasic) return a.IsBasic ? -1 : 1;
            c = string.Compare(a.CategoryLabel, b.CategoryLabel, StringComparison.OrdinalIgnoreCase);
            if (c != 0) return c;
            return string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase);
        }

        // ===== NATIVE SETUPAPI + CFGMGR32 + REGISTRY (QUÉT DEVICE MANAGER SIÊU TỐC ~30-60ms) =====
        private const uint DIGCF_PRESENT = 0x00000002;
        private const uint DIGCF_ALLCLASSES = 0x00000004;
        private const uint DN_HAS_PROBLEM = 0x00000400;

        private const uint SPDRP_DEVICEDESC = 0x00000000;
        private const uint SPDRP_HARDWAREID = 0x00000001;
        private const uint SPDRP_COMPATIBLEIDS = 0x00000002;
        private const uint SPDRP_CLASS = 0x00000007;
        private const uint SPDRP_DRIVER = 0x00000009;
        private const uint SPDRP_MFG = 0x0000000B;
        private const uint SPDRP_FRIENDLYNAME = 0x0000000C;

        [StructLayout(LayoutKind.Sequential)]
        private struct SP_DEVINFO_DATA
        {
            public uint cbSize;
            public Guid ClassGuid;
            public uint DevInst;
            public IntPtr Reserved;
        }

        [DllImport("setupapi.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern IntPtr SetupDiGetClassDevsW(IntPtr ClassGuid, string Enumerator, IntPtr hwndParent, uint Flags);

        [DllImport("setupapi.dll", SetLastError = true)]
        private static extern bool SetupDiEnumDeviceInfo(IntPtr DeviceInfoSet, uint MemberIndex, ref SP_DEVINFO_DATA DeviceInfoData);

        [DllImport("setupapi.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern bool SetupDiGetDeviceInstanceIdW(IntPtr DeviceInfoSet, ref SP_DEVINFO_DATA DeviceInfoData, StringBuilder DeviceInstanceId, int DeviceInstanceIdSize, out int RequiredSize);

        [DllImport("setupapi.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern bool SetupDiGetDeviceRegistryPropertyW(IntPtr DeviceInfoSet, ref SP_DEVINFO_DATA DeviceInfoData, uint Property, out uint PropertyRegDataType, byte[] PropertyBuffer, uint PropertyBufferSize, out uint RequiredSize);

        [DllImport("setupapi.dll", SetLastError = true)]
        private static extern bool SetupDiDestroyDeviceInfoList(IntPtr DeviceInfoSet);

        [DllImport("cfgmgr32.dll")]
        private static extern int CM_Get_DevNode_Status(out uint pulStatus, out uint pulProblemNumber, uint dnDevInst, uint ulFlags);

        private static string GetSetupStringProp(IntPtr hDevInfo, ref SP_DEVINFO_DATA devData, uint prop, byte[] sharedBuf)
        {
            uint regType, reqSize;
            if (SetupDiGetDeviceRegistryPropertyW(hDevInfo, ref devData, prop, out regType, sharedBuf, (uint)sharedBuf.Length, out reqSize) && reqSize >= 2)
            {
                string s = Encoding.Unicode.GetString(sharedBuf, 0, (int)Math.Min(reqSize, (uint)sharedBuf.Length));
                int nul = s.IndexOf('\0');
                return (nul >= 0 ? s.Substring(0, nul) : s).Trim();
            }
            return "";
        }

        private static List<string> GetSetupMultiSzProp(IntPtr hDevInfo, ref SP_DEVINFO_DATA devData, uint prop, byte[] sharedBuf)
        {
            var list = new List<string>();
            uint regType, reqSize;
            if (SetupDiGetDeviceRegistryPropertyW(hDevInfo, ref devData, prop, out regType, sharedBuf, (uint)sharedBuf.Length, out reqSize) && reqSize >= 2)
            {
                string raw = Encoding.Unicode.GetString(sharedBuf, 0, (int)Math.Min(reqSize, (uint)sharedBuf.Length));
                foreach (string part in raw.Split('\0'))
                {
                    string t = part.Trim();
                    if (!string.IsNullOrEmpty(t)) list.Add(t);
                }
            }
            return list;
        }

        private static void ReadDriverRegistryInfo(string driverKey, out string ver, out string dateStr, out string provider, out string infName)
        {
            ver = ""; dateStr = ""; provider = ""; infName = "";
            if (string.IsNullOrEmpty(driverKey)) return;
            try
            {
                using (var rk = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Control\Class\" + driverKey))
                {
                    if (rk == null) return;
                    ver = SafeStr(rk.GetValue("DriverVersion"));
                    provider = SafeStr(rk.GetValue("ProviderName"));
                    infName = SafeStr(rk.GetValue("InfPath"));
                    dateStr = NormalizeRegistryDate(SafeStr(rk.GetValue("DriverDate")));
                }
            }
            catch { }
        }

        private static string NormalizeRegistryDate(string raw)
        {
            if (string.IsNullOrEmpty(raw)) return "";
            // Registry DriverDate is typically M-d-yyyy (e.g. "11-8-2023")
            var parts = raw.Split(new[] { '-', '/' }, StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length == 3)
            {
                int m, d, y;
                if (parts[2].Length == 4 && int.TryParse(parts[0], out m) && int.TryParse(parts[1], out d) && int.TryParse(parts[2], out y))
                    return y.ToString("0000") + "-" + m.ToString("00") + "-" + d.ToString("00");
                if (parts[0].Length == 4 && int.TryParse(parts[0], out y) && int.TryParse(parts[1], out m) && int.TryParse(parts[2], out d))
                    return y.ToString("0000") + "-" + m.ToString("00") + "-" + d.ToString("00");
            }
            return raw;
        }

        private List<DriverDeviceItem> ScanLocalDevices()
        {
            var fast = ScanLocalDevicesSetupApi();
            if (fast.Count > 0) return fast;
            return ScanLocalDevicesWmiFallback();
        }

        private List<DriverDeviceItem> ScanLocalDevicesSetupApi()
        {
            var result = new List<DriverDeviceItem>();
            IntPtr hDevInfo = SetupDiGetClassDevsW(IntPtr.Zero, null, IntPtr.Zero, DIGCF_ALLCLASSES | DIGCF_PRESENT);
            if (hDevInfo == IntPtr.Zero || hDevInfo == new IntPtr(-1))
                return result;

            try
            {
                byte[] buf = new byte[4096];
                var idSb = new StringBuilder(512);
                int seq = 0;
                uint idx = 0;

                while (true)
                {
                    var devData = new SP_DEVINFO_DATA();
                    devData.cbSize = (uint)Marshal.SizeOf(typeof(SP_DEVINFO_DATA));
                    if (!SetupDiEnumDeviceInfo(hDevInfo, idx++, ref devData))
                        break;

                    idSb.Clear();
                    int reqChars;
                    if (!SetupDiGetDeviceInstanceIdW(hDevInfo, ref devData, idSb, idSb.Capacity, out reqChars))
                        continue;

                    string devId = idSb.ToString().Trim();
                    if (string.IsNullOrEmpty(devId)) continue;

                    uint dnStatus = 0, problemNum = 0;
                    int errCode = 0;
                    if (CM_Get_DevNode_Status(out dnStatus, out problemNum, devData.DevInst, 0) == 0)
                    {
                        if ((dnStatus & DN_HAS_PROBLEM) != 0)
                            errCode = (int)problemNum;
                    }

                    string pnpClass = GetSetupStringProp(hDevInfo, ref devData, SPDRP_CLASS, buf);
                    string friendly = GetSetupStringProp(hDevInfo, ref devData, SPDRP_FRIENDLYNAME, buf);
                    string desc = GetSetupStringProp(hDevInfo, ref devData, SPDRP_DEVICEDESC, buf);
                    string name = !string.IsNullOrEmpty(friendly) ? friendly : desc;
                    string mfg = GetSetupStringProp(hDevInfo, ref devData, SPDRP_MFG, buf);

                    if (ShouldAlwaysSkipDevice(devId, pnpClass))
                        continue;
                    if (errCode == 0 && ShouldSkipVirtualDevice(devId, pnpClass, name))
                        continue;

                    var hwIds = GetSetupMultiSzProp(hDevInfo, ref devData, SPDRP_HARDWAREID, buf);
                    var compatIds = GetSetupMultiSzProp(hDevInfo, ref devData, SPDRP_COMPATIBLEIDS, buf);
                    string primaryHwId = hwIds.Count > 0 ? hwIds[0] : (compatIds.Count > 0 ? compatIds[0] : devId);

                    string drvKey = GetSetupStringProp(hDevInfo, ref devData, SPDRP_DRIVER, buf);
                    string ver, dt, prov, inf;
                    ReadDriverRegistryInfo(drvKey, out ver, out dt, out prov, out inf);
                    if (string.IsNullOrEmpty(prov)) prov = mfg;

                    var item = BuildScannedDeviceItem(++seq, devId, name, mfg, pnpClass, ver, dt, prov, inf, !string.IsNullOrEmpty(inf), errCode, primaryHwId, hwIds, compatIds);
                    result.Add(item);
                }
            }
            catch { }
            finally
            {
                SetupDiDestroyDeviceInfoList(hDevInfo);
            }
            return result;
        }

        private List<DriverDeviceItem> ScanLocalDevicesWmiFallback()
        {
            var result = new List<DriverDeviceItem>();
            int seq = 0;
            try
            {
                using (var s = new ManagementObjectSearcher("SELECT Name, DeviceID, Manufacturer, PNPClass, ConfigManagerErrorCode, HardwareID, CompatibleID, Present FROM Win32_PnPEntity"))
                {
                    foreach (ManagementObject mo in s.Get())
                    {
                        bool present = true;
                        try { if (mo["Present"] != null) present = Convert.ToBoolean(mo["Present"]); } catch { }
                        if (!present) continue;

                        string devId = SafeStr(mo["DeviceID"]);
                        if (string.IsNullOrEmpty(devId)) continue;

                        int errCode = 0;
                        try { if (mo["ConfigManagerErrorCode"] != null) errCode = Convert.ToInt32(mo["ConfigManagerErrorCode"]); } catch { }

                        string name = SafeStr(mo["Name"]);
                        string pnpClass = SafeStr(mo["PNPClass"]);
                        string mfg = SafeStr(mo["Manufacturer"]);

                        if (ShouldAlwaysSkipDevice(devId, pnpClass))
                            continue;
                        if (errCode == 0 && ShouldSkipVirtualDevice(devId, pnpClass, name))
                            continue;

                        var hwIds = ExtractStringArray(mo["HardwareID"]);
                        var compatIds = ExtractStringArray(mo["CompatibleID"]);
                        string primaryHwId = hwIds.Count > 0 ? hwIds[0] : (compatIds.Count > 0 ? compatIds[0] : devId);

                        string drvKey = "";
                        try
                        {
                            using (var ek = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Enum\" + devId))
                            {
                                if (ek != null) drvKey = SafeStr(ek.GetValue("Driver"));
                            }
                        }
                        catch { }

                        string ver, dt, prov, inf;
                        ReadDriverRegistryInfo(drvKey, out ver, out dt, out prov, out inf);
                        if (string.IsNullOrEmpty(prov)) prov = mfg;

                        var item = BuildScannedDeviceItem(++seq, devId, name, mfg, pnpClass, ver, dt, prov, inf, !string.IsNullOrEmpty(inf), errCode, primaryHwId, hwIds, compatIds);
                        result.Add(item);
                    }
                }
            }
            catch { }
            return result;
        }

        private static DriverDeviceItem BuildScannedDeviceItem(
            int seq, string devId, string name, string mfg, string pnpClass,
            string ver, string dt, string prov, string inf, bool isSigned,
            int errCode, string primaryHwId, List<string> hwIds, List<string> compatIds)
        {
            bool isDisplayClass = string.Equals(pnpClass, "Display", StringComparison.OrdinalIgnoreCase);
            bool isBasicDisplay = isDisplayClass && (
                (name ?? "").IndexOf("Microsoft Basic Display", StringComparison.OrdinalIgnoreCase) >= 0 ||
                (name ?? "").IndexOf("Standard VGA", StringComparison.OrdinalIgnoreCase) >= 0);

            bool isUnknownDevice =
                string.IsNullOrEmpty(name) ||
                name.IndexOf("Unknown device", StringComparison.OrdinalIgnoreCase) >= 0 ||
                name.IndexOf("PCI Device", StringComparison.OrdinalIgnoreCase) >= 0 ||
                name.IndexOf("PCI Simple Communications", StringComparison.OrdinalIgnoreCase) >= 0 ||
                name.IndexOf("SM Bus Controller", StringComparison.OrdinalIgnoreCase) >= 0 ||
                name.IndexOf("PCI Data Acquisition", StringComparison.OrdinalIgnoreCase) >= 0 ||
                name.IndexOf("Base System Device", StringComparison.OrdinalIgnoreCase) >= 0;

            // Code 22 = manually disabled, Code 14 = installed & waiting for system reboot
            bool hasRealError = (errCode != 0 && errCode != 22 && errCode != 14);
            bool isMissing = hasRealError || isBasicDisplay || (isUnknownDevice && string.IsNullOrEmpty(inf));

            string cat, catLabel;
            ClassifyDevice(pnpClass, name, devId, out cat, out catLabel);
            bool isBasic = IsBasicCoreDriver(pnpClass, name, devId, isMissing);

            var item = new DriverDeviceItem
            {
                Id = "drv_" + seq,
                DeviceId = devId,
                Name = string.IsNullOrEmpty(name) ? ("Thiết bị chưa nhận diện (" + ShortHwId(primaryHwId) + ")") : name,
                Manufacturer = (string.IsNullOrEmpty(mfg) || mfg.StartsWith("(Standard ", StringComparison.OrdinalIgnoreCase))
                    ? (string.IsNullOrEmpty(prov) ? "Microsoft" : prov)
                    : mfg,
                Category = cat,
                CategoryLabel = catLabel,
                PnpClass = pnpClass,
                IsBasic = isBasic,
                InstalledVersion = ver,
                InstalledDate = dt,
                InstalledProvider = prov,
                InfName = inf,
                IsSigned = isSigned,
                ErrorCode = errCode,
                ErrorText = isBasicDisplay && errCode == 0 ? "Đang dùng driver hiển thị cơ bản Microsoft (chưa cài driver GPU gốc)" : DescribeErrorCode(errCode),
                HardwareId = primaryHwId,
                Status = isMissing ? "missing" : "ok"
            };

            item.HardwareIds.AddRange(hwIds);
            item.AllHardwareIds.AddRange(hwIds);
            foreach (var c in compatIds)
            {
                if (!item.AllHardwareIds.Contains(c)) item.AllHardwareIds.Add(c);
            }
            ResolveChipVendorSupport(primaryHwId, item.Name, out item.ChipVendorName, out item.ChipVendorUrl);
            EvaluateRecommendation(item);
            return item;
        }

        private static bool IsBasicCoreDriver(string pnpClass, string name, string devId, bool isMissing)
        {
            // 1. Mọi thiết bị đang thiếu / chấm than vàng / lỗi trong Device Manager LUÔN thuộc nhóm cơ bản ưu tiên
            if (isMissing) return true;

            string c = (pnpClass ?? "").ToLowerInvariant();
            string n = (name ?? "").ToLowerInvariant();
            string d = (devId ?? "").ToUpperInvariant();

            // 2. Card màn hình (GPU rời & tích hợp)
            if (c == "display") return true;

            // 3. Mạng Wi-Fi, LAN Ethernet & Bluetooth chính
            if (c == "net")
            {
                if (n.Contains("personal area network") || n.Contains("virtual") || n.Contains("hyper-v") ||
                    n.Contains("loopback") || n.Contains("wan miniport") || n.Contains("kernel debug"))
                    return false;
                return d.StartsWith("PCI\\") || d.StartsWith("USB\\");
            }
            if (c == "bluetooth")
            {
                if (n.Contains("enumerator") || n.Contains("rfcomm") || n.Contains("service") || d.StartsWith("BTHENUM\\"))
                    return false;
                return d.StartsWith("USB\\") || d.StartsWith("PCI\\") || d.StartsWith("ACPI\\");
            }

            // 4. Chip Âm thanh chính (Sound card dưới nhánh Sound, video and game controllers)
            if (c == "media") return true;

            // 5. Webcam, Vân tay / Windows Hello, Đầu đọc thẻ nhớ
            if (c == "camera" || c == "image" || c == "biometric" || c == "mtd") return true;

            // 6. Chuẩn điều khiển ổ cứng SATA AHCI / NVMe / RAID / VMD
            if (c == "hdc") return true;
            if (c == "scsiadapter")
            {
                if (n.Contains("storage spaces") || n.Contains("vhd loopback") || n.Contains("virtual"))
                    return false;
                return true;
            }

            // 7. Touchpad & Phím nóng đặc thù Laptop (Acer/ASUS/Lenovo/HP/Dell/MSI)
            if (c == "mouse" || c == "hidclass")
            {
                if (n.Contains("touch pad") || n.Contains("touchpad") || n.Contains("elan") || n.Contains("synaptics") ||
                    n.Contains("alps") || n.Contains("focaltech") || n.Contains("airplane mode") ||
                    n.Contains("hotkey") || n.Contains("asus") || n.Contains("lenovo") || n.Contains("acer") ||
                    n.Contains("dell") || n.Contains("hp ") || n.Contains("msi"))
                    return true;
                return false;
            }

            // 8. Chipset cốt lõi & USB Host Controller chính
            if (c == "usb")
            {
                return n.Contains("host controller") || n.Contains("thunderbolt") || n.Contains("usb4");
            }
            if (c == "system")
            {
                if (n.Contains("smbus") || n.Contains("management engine") || n.Contains("serial io") ||
                    n.Contains("thermal") || n.Contains("dynamic tuning") || n.Contains("lpc controller") ||
                    n.Contains("psp") || n.Contains("amd gpio") || n.Contains("amd i2c") || n.Contains("thunderbolt"))
                    return true;
                return false;
            }

            return false;
        }

        private static bool ShouldAlwaysSkipDevice(string devId, string pnpClass)
        {
            string uId = (devId ?? "").ToUpperInvariant();
            string uCls = (pnpClass ?? "").ToUpperInvariant();
            // Skip BIOS/UEFI capsule firmware nodes so driver manager never touches BIOS flashing
            if (uId.StartsWith("UEFI\\") || uCls == "FIRMWARE")
                return true;
            return false;
        }

        private static bool ShouldSkipVirtualDevice(string devId, string pnpClass, string name)
        {
            string uId = devId.ToUpperInvariant();
            string uCls = (pnpClass ?? "").ToUpperInvariant();

            if (string.IsNullOrEmpty(uCls) && string.IsNullOrEmpty(name))
                return true;

            if (uId.StartsWith("HTREE\\") || uId.StartsWith("SWD\\") || uId.StartsWith("STORAGE\\VOLUME") ||
                uId.StartsWith("ROOT\\") || uId.StartsWith("BTHENUM\\") || uId.StartsWith("UMB\\") ||
                uId.StartsWith("DISPLAY\\"))
                return true;

            if (uCls == "SOFTWARE" || uCls == "SOFTWAREDEVICE" || uCls == "SOFTWARECOMPONENT" ||
                uCls == "PRINTQUEUE" || uCls == "VOLUME" || uCls == "VOLUMESNAPSHOT" ||
                uCls == "PROCESSOR" || uCls == "COMPUTER" || uCls == "BATTERY" ||
                uCls == "FIRMWARE" || uCls == "SECURITYDEVICES" || uCls == "WPD" ||
                uCls == "MONITOR" || uCls == "AUDIOENDPOINT" || uCls == "DISKDRIVE" || uCls == "CDROM")
                return true;

            if (uCls == "SYSTEM")
            {
                string n = (name ?? "").ToLowerInvariant();
                if (n.Contains("thermal zone") || n.Contains("power button") || n.Contains("sleep button") ||
                    n.Contains("lid") || n.Contains("speaker") || n.Contains("timer") || n.Contains("cmos") ||
                    n.Contains("dma") || n.Contains("interrupt") || n.Contains("numeric data") ||
                    n.Contains("motherboard resources") || n.Contains("acpi fixed") || n.Contains("composite bus") ||
                    n.Contains("plug and play") || n.Contains("remote desktop") || n.Contains("virtual") ||
                    n.Contains("microsoft acpi") || n.Contains("microsoft system management") ||
                    n.Contains("microsoft basic") || n.Contains("microsoft uefi") || n.Contains("microsoft windows management") ||
                    n.Contains("microsoft hyper-v") || n.Contains("ndis virtual") || n.Contains("umbus") ||
                    n.Contains("volume manager") || n.Contains("charge arbitration") || n.Contains("processor aggregator"))
                    return true;
            }

            if (uCls == "NET")
            {
                string n = (name ?? "").ToLowerInvariant();
                if (n.Contains("wan miniport") || n.Contains("kernel debug") || n.Contains("wi-fi direct virtual") ||
                    n.Contains("teredo") || n.Contains("isatap") || n.Contains("6to4"))
                    return true;
            }

            return false;
        }

        private static void ClassifyDevice(string pnpClass, string name, string devId, out string cat, out string label)
        {
            string c = (pnpClass ?? "").ToLowerInvariant();
            string n = (name ?? "").ToLowerInvariant();

            if (c == "display" || n.Contains("geforce") || n.Contains("radeon") || n.Contains("uhd graphics") || n.Contains("iris") || n.Contains("display adapter"))
            {
                cat = "display"; label = "Đồ họa (GPU)"; return;
            }
            if (c == "net" || c == "bluetooth" || n.Contains("wi-fi") || n.Contains("wifi") || n.Contains("wireless") || n.Contains("ethernet") || n.Contains("gigabit") || n.Contains("bluetooth"))
            {
                cat = "net"; label = "Mạng & Bluetooth"; return;
            }
            if (c == "media" || c == "audioendpoint" || n.Contains("high definition audio") || n.Contains("smart sound"))
            {
                cat = "audio"; label = "Âm thanh"; return;
            }
            if (c == "hdc" || c == "scsiadapter" || c == "mtd" || c == "diskdrive" || n.Contains("nvme") || n.Contains("sata") || n.Contains("ahci") || n.Contains("raid") || n.Contains("cardreader") || n.Contains("card reader"))
            {
                cat = "storage"; label = "Ổ cứng & Thẻ nhớ"; return;
            }
            if (c == "mouse" || c == "keyboard" || c == "hidclass" || c == "camera" || c == "image" || c == "biometric" || n.Contains("touchpad") || n.Contains("touch pad") || n.Contains("camera") || n.Contains("webcam") || n.Contains("fingerprint"))
            {
                cat = "input"; label = "Nhập liệu & Camera"; return;
            }
            if (c == "system" || c == "usb" || c == "ports" || n.Contains("chipset") || n.Contains("smbus") || n.Contains("usb") || n.Contains("pci") || n.Contains("management engine") || n.Contains("serial io"))
            {
                cat = "chipset"; label = "Chipset & USB"; return;
            }
            cat = "other"; label = "Thiết bị khác";
        }

        private void QueryWindowsUpdateDrivers(List<DriverDeviceItem> devices, out int matchedCount, out string errorMsg)
        {
            matchedCount = 0;
            errorMsg = null;
            var newWuaMap = new Dictionary<string, object>(StringComparer.OrdinalIgnoreCase);

            try
            {
                Type sessionType = Type.GetTypeFromProgID("Microsoft.Update.Session");
                if (sessionType == null)
                {
                    errorMsg = "Windows Update COM không khả dụng";
                    return;
                }

                dynamic session = Activator.CreateInstance(sessionType);
                try { session.ClientApplicationID = "LapTool Driver Manager"; } catch { }
                dynamic searcher = session.CreateUpdateSearcher();
                try { searcher.Online = true; } catch { }

                dynamic searchResult = searcher.Search("IsInstalled=0 and Type='Driver' and IsHidden=0");
                dynamic updates = searchResult.Updates;
                int count = 0;
                try { count = (int)updates.Count; } catch { }

                for (int i = 0; i < count; i++)
                {
                    dynamic u = updates.Item(i);
                    string title = "";
                    string drvHwId = "";
                    string drvDate = "";
                    double sizeMb = 0;
                    string updateId = "wua_" + i;
                    bool rebootReq = false;

                    try { title = Convert.ToString(u.Title ?? ""); } catch { }
                    try { drvHwId = Convert.ToString(u.DriverHardwareID ?? ""); } catch { }
                    try
                    {
                        DateTime dt = Convert.ToDateTime(u.DriverVerDate);
                        if (dt.Year > 1990) drvDate = dt.ToString("yyyy-MM-dd");
                    }
                    catch { }
                    try { sizeMb = Convert.ToDouble(u.MaxDownloadSize) / (1024.0 * 1024.0); } catch { }
                    try { updateId = Convert.ToString(u.Identity.UpdateID ?? updateId); } catch { }
                    try { rebootReq = Convert.ToBoolean(u.RebootRequired); } catch { }

                    // Try matching against scanned local devices
                    int rank;
                    DriverDeviceItem matched = FindMatchingDevice(devices, drvHwId, out rank);
                    if (matched == null) continue;
                    string wuaVer = CleanDriverVersion(title);
                    lock (_lock)
                    {
                        // Nếu đã có gói từ chính hãng OEM (ASUS/Lenovo/NVIDIA) mới hơn thì ưu tiên giữ gói chính hãng
                        if (matched.HasOnlinePackage && (matched.Source == "asus_oem" || matched.Source == "lenovo_oem" || matched.Source == "nvidia_official"))
                            continue;
                        if (matched.HasOnlinePackage && (rank > matched.MatchRank ||
                            (rank == matched.MatchRank && string.CompareOrdinal(drvDate, matched.UpdateDate) <= 0))) continue;
                        if (!matched.HasOnlinePackage) matchedCount++;
                        matched.MatchRank = rank;
                        matched.HasOnlinePackage = true;
                        matched.Source = "wua";
                        matched.SourceLabel = "Windows Update";
                        matched.UpdateTitle = title;
                        if (!string.IsNullOrEmpty(wuaVer)) matched.UpdateVersion = wuaVer;
                        matched.UpdateDate = drvDate;
                        matched.UpdateSizeMb = sizeMb;
                        matched.WuaUpdateId = updateId;
                        matched.RebootRequired = rebootReq;
                        if (matched.Status != "missing") matched.Status = "update";
                        EvaluateRecommendation(matched);
                        newWuaMap[matched.Id] = (object)u;
                    }
                }
            }
            catch (Exception ex)
            {
                errorMsg = ex.Message;
            }

            lock (_lock)
            {
                _wuaUpdateObjects = newWuaMap;
            }
        }

        // Windows lists hardware IDs before compatible IDs, most specific first.
        // A shared ID cannot establish which physical device the offer belongs to.
        private static DriverDeviceItem FindMatchingDevice(List<DriverDeviceItem> devices, string id, out int rank)
        {
            rank = int.MaxValue;
            if (string.IsNullOrWhiteSpace(id)) return null;
            string target = id.Trim();
            DriverDeviceItem best = null;
            foreach (var d in devices)
            {
                int index = d.AllHardwareIds.FindIndex(h => string.Equals(h, target, StringComparison.OrdinalIgnoreCase));
                if (index < 0 || d.ErrorCode == 22 || d.ErrorCode == 14) continue;
                if (best != null) return null;
                best = d;
                rank = index;
            }
            return best;
        }

        private void QueryCatalogForMissingDevices(List<DriverDeviceItem> devices, out int foundCount)
        {
            var targets = new List<DriverDeviceItem>();
            foreach (var d in devices)
            {
                if (d.Status != "missing" || d.HasOnlinePackage) continue;
                if (d.HardwareIds.Count == 0 || string.IsNullOrEmpty(d.HardwareId)) continue;
                string qId = ShortHwId(d.HardwareId);
                if (string.IsNullOrEmpty(qId) || qId.Length < 8) continue;
                targets.Add(d);
                if (targets.Count >= 12) break;
            }

            if (targets.Count == 0)
            {
                foundCount = 0;
                return;
            }

            int found = 0;
            int remaining = targets.Count;
            using (var doneEvt = new ManualResetEvent(false))
            {
                foreach (var targetItem in targets)
                {
                    var d = targetItem;
                    ThreadPool.QueueUserWorkItem(delegate(object _)
                    {
                        try
                        {
                            string queryId = d.HardwareId;
                            string url = "https://www.catalog.update.microsoft.com/Search.aspx?q=" + Uri.EscapeDataString(queryId);
                            string html = HttpGetString(url, 5500);
                            if (!string.IsNullOrEmpty(html))
                            {
                                var results = Regex.Matches(html, @"goToDetails\s*\(\s*""([0-9a-fA-F\-]{36})""\s*\)", RegexOptions.IgnoreCase);
                                var ids = results.Cast<Match>().Select(m => m.Groups[1].Value).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
                                if (ids.Count == 1)
                                {
                                    string guid = ids[0];
                                    string title = d.Name + " (Microsoft Update Catalog)";
                                    var mTitle = Regex.Match(html, @"id=""" + Regex.Escape(guid) + @"_link""[^>]*>\s*([^<]+?)\s*</a>", RegexOptions.IgnoreCase | RegexOptions.Singleline);
                                    if (mTitle.Success)
                                        title = WebUtility.HtmlDecode(mTitle.Groups[1].Value).Trim();

                                    double sizeMb = 0;
                                    var mSize = Regex.Match(html, @"id=""" + Regex.Escape(guid) + @"_size""[^>]*>\s*([^<]+?)\s*</span>", RegexOptions.IgnoreCase);
                                    if (mSize.Success)
                                        sizeMb = ParseSizeToMb(mSize.Groups[1].Value);

                                    lock (_lock)
                                    {
                                        d.HasOnlinePackage = true;
                                        d.Source = "catalog";
                                        d.CatalogUpdateId = guid;
                                        d.UpdateTitle = title;
                                        d.UpdateSizeMb = sizeMb;
                                    }
                                    Interlocked.Increment(ref found);
                                }
                            }
                        }
                        catch { }
                        finally
                        {
                            if (Interlocked.Decrement(ref remaining) == 0)
                            {
                                try { doneEvt.Set(); } catch { }
                            }
                        }
                    });
                }
                doneEvt.WaitOne(7000);
            }
            foundCount = found;
        }

        public Dictionary<string, object> StartInstallAsync(string idsCsv, bool missingOnly = false, int expectedVersion = 0)
        {
            var idSet = new HashSet<string>(
                (idsCsv ?? "").Split(new[] { ',', ';', ' ' }, StringSplitOptions.RemoveEmptyEntries),
                StringComparer.OrdinalIgnoreCase);

            List<DriverDeviceItem> queue = new List<DriverDeviceItem>();
            lock (_lock)
            {
                if (_prog.Running)
                    return new Dictionary<string, object> { { "ok", false }, { "message", "Đang có tiến trình cài đặt driver chạy!" } };
                if (_prog.Scanning)
                    return new Dictionary<string, object> { { "ok", false }, { "message", "Đang quét driver, vui lòng đợi hoàn tất!" } };

                if ((expectedVersion != 0 && expectedVersion != _stateVersion) || (missingOnly && (expectedVersion == 0 || idSet.Count == 0)))
                    return new Dictionary<string, object> { { "ok", false }, { "message", "Danh sách đã thay đổi. Hãy quét lại trước khi cài." } };

                foreach (var it in _items)
                {
                    if (missingOnly && !it.MissingOffer) continue;
                    if (idSet.Count == 0)
                    {
                        if (it.HasOnlinePackage && (it.RecommendLevel == "critical" || it.RecommendLevel == "recommended"))
                            queue.Add(it);
                    }
                    else if (idSet.Contains(it.Id) && it.HasOnlinePackage)
                    {
                        queue.Add(it);
                    }
                }

                if (missingOnly && queue.Count != idSet.Count)
                    return new Dictionary<string, object> { { "ok", false }, { "message", "Một số gói không còn khớp. Hãy quét lại." } };
                if (queue.Count == 0)
                    return new Dictionary<string, object> { { "ok", false }, { "message", "Không có gói driver trực tuyến nào được chọn để cài đặt." } };

                _cancelFlag = false;
                _prog.Running = true;
                _prog.Mode = "install";
                _prog.CancelRequested = false;
                _prog.TotalCount = queue.Count;
                _prog.CompletedCount = 0;
                _prog.CurrentId = "";
                _prog.CurrentName = "";
                _prog.CurrentPct = 0;
                _prog.DownloadedMb = 0;
                _prog.TotalMb = 0;
                _prog.SpeedMBs = 0;
                _prog.RebootNeeded = false;
                _prog.Phase = "Chuẩn bị cài đặt " + queue.Count + " driver…";
                _prog.ItemStates.Clear();
                _prog.ItemPcts.Clear();
                _prog.Logs.Clear();

                foreach (var q in queue)
                {
                    q.InstallError = "";
                    _prog.ItemStates[q.Id] = "queued";
                    _prog.ItemPcts[q.Id] = 0;
                }
            }

            _workThread = new Thread(delegate() { RunInstallWorker(queue, missingOnly); });
            _workThread.IsBackground = true;
            _workThread.SetApartmentState(ApartmentState.MTA);
            _workThread.Name = "LapDoctor_DriverInstall";
            _workThread.Start();

            return new Dictionary<string, object>
            {
                { "ok", true },
                { "message", "Bắt đầu tải & cài đặt " + queue.Count + " driver…" }
            };
        }

        private void RunInstallWorker(List<DriverDeviceItem> queue, bool missingOnly)
        {
            int okCount = 0;
            int failCount = 0;
            AddLog("Bắt đầu hàng đợi cài đặt " + queue.Count + " driver…");

            for (int i = 0; i < queue.Count; i++)
            {
                if (_cancelFlag)
                {
                    lock (_lock)
                    {
                        for (int j = i; j < queue.Count; j++)
                            _prog.ItemStates[queue[j].Id] = "stopped";
                    }
                    AddLog("Đã dừng hàng đợi theo yêu cầu người dùng.");
                    break;
                }

                var item = queue[i];
                if (missingOnly)
                {
                    var current = FindFreshWmiMatch(ScanLocalDevices(), item);
                    if (current == null || current.Status != "missing")
                    {
                        lock (_lock)
                        {
                            _prog.ItemStates[item.Id] = "done";
                            _prog.CompletedCount = i + 1;
                        }
                        continue;
                    }
                }
                lock (_lock)
                {
                    _prog.CurrentId = item.Id;
                    _prog.CurrentName = string.IsNullOrEmpty(item.UpdateTitle) ? item.Name : item.UpdateTitle;
                    _prog.CurrentPct = 5;
                    _prog.DownloadedMb = 0;
                    _prog.TotalMb = item.UpdateSizeMb;
                    _prog.SpeedMBs = 0;
                    _prog.Phase = "Đang xử lý (" + (i + 1) + "/" + queue.Count + "): " + item.Name;
                    _prog.ItemStates[item.Id] = "downloading";
                    _prog.ItemPcts[item.Id] = 5;
                }

                bool success = false;
                bool reboot = false;
                string err = null;

                if (item.Source == "offline")
                {
                    success = InstallOfflineInf(item, out reboot, out err);
                }
                else if (item.Source == "wua")
                {
                    success = InstallViaWindowsUpdate(item, out reboot, out err);
                }
                else if (item.Source == "catalog")
                {
                    success = InstallViaCatalogCab(item, out reboot, out err);
                }
                else if (item.Source == "asus_oem" || item.Source == "lenovo_oem" || item.Source == "nvidia_official")
                {
                    success = InstallViaDirectVendorExe(item, out reboot, out err);
                }
                else
                {
                    err = "Không có nguồn tải trực tuyến cho thiết bị này.";
                }

                if (success)
                {
                    okCount++;
                    if (reboot)
                    {
                        lock (_lock) { _prog.RebootNeeded = true; }
                    }
                    AddLog("✓ Cài thành công: " + item.Name + " — đang cập nhật trạng thái thiết bị…" + (reboot ? " (cần khởi động lại máy)" : ""));
                    RefreshDevicesAfterInstall(item, item.Source != "wua", reboot);
                }
                else
                {
                    failCount++;
                    AddLog("✗ Lỗi cài " + item.Name + ": " + (err ?? "Không rõ nguyên nhân"));
                    lock (_lock)
                    {
                        item.InstallError = err;
                        _prog.ItemStates[item.Id] = _cancelFlag ? "stopped" : "error";
                    }
                }

                lock (_lock)
                {
                    _prog.CompletedCount = i + 1;
                    _prog.CurrentPct = 100;
                }
            }

            if (okCount > 0 || missingOnly)
            {
                RefreshDevicesAfterInstall(null, okCount > 0, false);
            }

            lock (_lock)
            {
                _items.Sort(CompareDriverItems);
                _stateVersion++;
                _prog.Running = false;
                int verify = _prog.ItemStates.Values.Count(x => x == "verify");
                _prog.Phase = _cancelFlag
                    ? "Đã dừng hàng đợi cài đặt."
                    : ("Gói đã xử lý " + okCount + " · Lỗi cài đặt " + failCount + " · Cần kiểm lại " + verify + " · Còn thiếu " + _items.Count(x => x.ErrorCode == 28) + (_prog.RebootNeeded ? " · Nên khởi động lại máy." : ""));
            }
            AddLog("Kết thúc hàng đợi: " + okCount + " thành công, " + failCount + " lỗi.");
        }

        private void RefreshDevicesAfterInstall(DriverDeviceItem justInstalled, bool triggerPnpRescan, bool rebootFlag)
        {
            try
            {
                if (triggerPnpRescan)
                {
                    string dummy;
                    try { RunToolProcess("pnputil.exe", "/scan-devices", 15000, out dummy); } catch { }
                }

                var freshList = ScanLocalDevices();

                lock (_lock)
                {
                    if (justInstalled != null)
                    {
                        justInstalled.RebootRequired = rebootFlag || justInstalled.RebootRequired;
                        justInstalled.HasOnlinePackage = false;
                        if (justInstalled.Status == "update") justInstalled.Status = "ok";
                        _wuaUpdateObjects.Remove(justInstalled.Id);
                        _prog.ItemStates[justInstalled.Id] = "verify";
                        _prog.ItemPcts[justInstalled.Id] = 100;
                    }

                    if (_items.Count == 0 && freshList.Count > 0)
                    {
                        _items = freshList;
                    }
                    else
                    {
                        foreach (var it in _items)
                        {
                            DriverDeviceItem f = FindFreshWmiMatch(freshList, it);
                            bool isJustInstalled = (justInstalled != null && string.Equals(it.Id, justInstalled.Id, StringComparison.OrdinalIgnoreCase));

                            if (f != null)
                            {
                                if (!string.IsNullOrEmpty(f.Name)) it.Name = f.Name;
                                if (!string.IsNullOrEmpty(f.Manufacturer)) it.Manufacturer = f.Manufacturer;
                                if (!string.IsNullOrEmpty(f.Category)) it.Category = f.Category;
                                if (!string.IsNullOrEmpty(f.CategoryLabel)) it.CategoryLabel = f.CategoryLabel;
                                if (!string.IsNullOrEmpty(f.PnpClass)) it.PnpClass = f.PnpClass;
                                it.InstalledVersion = f.InstalledVersion;
                                it.InstalledDate = f.InstalledDate;
                                it.InstalledProvider = f.InstalledProvider;
                                it.InfName = f.InfName;
                                it.IsSigned = f.IsSigned;

                                it.ErrorCode = f.ErrorCode;
                                it.ErrorText = f.ErrorText;
                                it.Status = f.Status == "missing" ? "missing" : (it.HasOnlinePackage ? "update" : "ok");
                                string state;
                                if (isJustInstalled || (_prog.ItemStates.TryGetValue(it.Id, out state) && state == "verify"))
                                    _prog.ItemStates[it.Id] = f.Status == "missing" ? "verify" : "done";
                            }
                        }
                    }

                    // Keep the queue IDs stable when a bus driver exposes new devices.
                    var seen = new HashSet<string>(_items.Select(x => x.DeviceId), StringComparer.OrdinalIgnoreCase);
                    foreach (var added in freshList)
                    {
                        if (string.IsNullOrEmpty(added.DeviceId) || !seen.Add(added.DeviceId)) continue;
                        added.Id = "drv_new_" + _items.Count;
                        _items.Add(added);
                    }
                    _lastScanUtc = DateTime.UtcNow;
                    _stateVersion++;
                }
            }
            catch { }
        }

        private static DriverDeviceItem FindFreshWmiMatch(List<DriverDeviceItem> freshList, DriverDeviceItem target)
        {
            if (freshList == null || target == null) return null;
            if (!string.IsNullOrEmpty(target.DeviceId))
            {
                foreach (var f in freshList)
                {
                    if (string.Equals(f.DeviceId, target.DeviceId, StringComparison.OrdinalIgnoreCase))
                        return f;
                }
            }
            return null;
        }

        private bool InstallViaWindowsUpdate(DriverDeviceItem item, out bool rebootRequired, out string error)
        {
            rebootRequired = false;
            error = null;

            object updateObj = null;
            lock (_lock)
            {
                _wuaUpdateObjects.TryGetValue(item.Id, out updateObj);
            }
            if (updateObj == null)
            {
                error = "Phiên Windows Update đã hết hạn, hãy bấm Quét lại.";
                return false;
            }

            try
            {
                Type sessionType = Type.GetTypeFromProgID("Microsoft.Update.Session");
                Type collType = Type.GetTypeFromProgID("Microsoft.Update.UpdateColl");
                if (sessionType == null || collType == null)
                {
                    error = "Không khởi tạo được Windows Update COM.";
                    return false;
                }

                dynamic session = Activator.CreateInstance(sessionType);
                dynamic coll = Activator.CreateInstance(collType);
                coll.Add(updateObj);

                // Phase 1: Download
                AddLog("Đang tải từ Windows Update: " + (item.UpdateTitle ?? item.Name) + (item.UpdateSizeMb > 0 ? " (" + item.UpdateSizeMb.ToString("0.0") + " MB)" : "") + "…");
                lock (_lock)
                {
                    _prog.Phase = "Đang tải từ Windows Update: " + item.Name;
                    _prog.ItemStates[item.Id] = "downloading";
                    _prog.ItemPcts[item.Id] = 20;
                    _prog.CurrentPct = 20;
                }

                dynamic downloader = session.CreateUpdateDownloader();
                downloader.Updates = coll;
                dynamic dlResult = downloader.Download();
                int dlCode = 0;
                try { dlCode = (int)dlResult.ResultCode; } catch { }
                // 2 = Succeeded, 3 = SucceededWithErrors
                if (dlCode != 2 && dlCode != 3)
                {
                    error = "Tải từ Windows Update thất bại (mã " + dlCode + ").";
                    return false;
                }

                if (_cancelFlag)
                {
                    error = "Đã hủy.";
                    return false;
                }

                // Phase 2: Install
                AddLog("Đang cài đặt driver: " + item.Name + "…");
                lock (_lock)
                {
                    _prog.Phase = "Đang cài đặt: " + item.Name;
                    _prog.ItemStates[item.Id] = "installing";
                    _prog.ItemPcts[item.Id] = 70;
                    _prog.CurrentPct = 70;
                    _prog.DownloadedMb = item.UpdateSizeMb;
                }

                dynamic installer = session.CreateUpdateInstaller();
                installer.Updates = coll;
                dynamic instResult = installer.Install();
                int instCode = 0;
                try { instCode = (int)instResult.ResultCode; } catch { }
                try { rebootRequired = Convert.ToBoolean(instResult.RebootRequired); } catch { }

                if (instCode == 2 || instCode == 3)
                    return true;

                error = "Windows Update cài đặt thất bại (mã " + instCode + "). Hãy thử chạy LapTool bằng quyền Admin.";
                return false;
            }
            catch (Exception ex)
            {
                error = ex.Message;
                return false;
            }
        }

        private static string SelectCatalogInf(string folder, List<string> hardwareIds)
        {
            string best = null;
            int rank = int.MaxValue;
            var allInfs = Directory.EnumerateFiles(folder, "*.inf", SearchOption.AllDirectories).ToList();
            foreach (string path in allInfs)
            {
                int fileRank = int.MaxValue;
                foreach (string id in ReadModelIds(path))
                {
                    string cleanId = StripRevFromHwId(id);
                    int index = hardwareIds.FindIndex(h =>
                        string.Equals(h, id, StringComparison.OrdinalIgnoreCase) ||
                        string.Equals(StripRevFromHwId(h), cleanId, StringComparison.OrdinalIgnoreCase));
                    if (index >= 0) fileRank = Math.Min(fileRank, index);
                }
                if (fileRank < rank) { rank = fileRank; best = path; }
                else if (fileRank == rank && fileRank != int.MaxValue && best == null) best = path;
            }
            if (best != null) return best;
            if (allInfs.Count == 1) return allInfs[0];
            return null;
        }

        private bool InstallViaCatalogCab(DriverDeviceItem item, out bool rebootRequired, out string error)
        {
            rebootRequired = false;
            error = null;

            if (string.IsNullOrEmpty(item.CatalogUpdateId))
            {
                error = "Thiếu mã gói Microsoft Catalog.";
                return false;
            }

            try
            {
                AddLog("Đang lấy link tải .cab từ Microsoft Catalog cho " + item.Name + "…");
                string cabUrl = ResolveCatalogDownloadUrl(item.CatalogUpdateId);
                if (string.IsNullOrEmpty(cabUrl))
                {
                    error = "Không lấy được link tải .cab trực tiếp từ Microsoft Update Catalog.";
                    return false;
                }

                string workDir = EnsureDriversDir(Path.Combine("cache", SanitizeFileName(item.CatalogUpdateId)));
                string cabFile = Path.Combine(workDir, "driver.cab");
                string extractDir = Path.Combine(workDir, "extracted");

                // Download .cab with live byte-level progress
                AddLog("Đang tải: " + cabUrl);
                if (!DownloadFileWithProgress(cabUrl, cabFile, item.Id, out error))
                    return false;

                if (_cancelFlag)
                {
                    error = "Đã hủy.";
                    return false;
                }

                // Extract .cab
                lock (_lock)
                {
                    _prog.Phase = "Đang giải nén gói driver: " + item.Name;
                    _prog.ItemStates[item.Id] = "extracting";
                    _prog.ItemPcts[item.Id] = 75;
                    _prog.CurrentPct = 75;
                }
                AddLog("Đang giải nén file .cab…");
                if (Directory.Exists(extractDir)) Directory.Delete(extractDir, true);
                Directory.CreateDirectory(extractDir);

                string expOut;
                int expCode = RunToolProcess("expand.exe", "\"" + cabFile + "\" -F:* \"" + extractDir + "\"", 120000, out expOut);
                if (expCode != 0)
                {
                    error = "Giải nén .cab thất bại (mã " + expCode + ").";
                    return false;
                }

                // Restrict Catalog CAB installation to a single INF declaring a known hardware ID.
                string selectedInf = SelectCatalogInf(extractDir, item.HardwareIds);
                if (selectedInf == null)
                {
                    error = "Không xác định được một INF duy nhất khớp Hardware ID. Hãy kiểm tra gói OEM.";
                    return false;
                }

                // Install via pnputil
                lock (_lock)
                {
                    _prog.Phase = "Đang cài đặt driver (.inf) vào hệ thống: " + item.Name;
                    _prog.ItemStates[item.Id] = "installing";
                    _prog.ItemPcts[item.Id] = 88;
                    _prog.CurrentPct = 88;
                }
                AddLog("Đang cài đặt bằng pnputil /add-driver … /install");
                string pnpOut;
                int pnpCode = RunToolProcess("pnputil.exe", "/add-driver \"" + Path.Combine(extractDir, "*.inf") + "\" /subdirs /install", 180000, out pnpOut);
                if (pnpCode != 0 && pnpCode != 3010)
                {
                    pnpCode = RunToolProcess("pnputil.exe", "/add-driver \"" + selectedInf + "\" /install", 180000, out pnpOut);
                }
                if (!string.IsNullOrWhiteSpace(pnpOut))
                {
                    foreach (var ln in pnpOut.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries).Take(6))
                        AddLog("  " + ln.Trim());
                }

                // Only accept success or success with reboot required.
                if (pnpCode == 0 || pnpCode == 3010)
                {
                    if (pnpCode == 3010) rebootRequired = true;
                    return true;
                }

                error = pnpCode == 259 ? "Windows không áp dụng gói này." : "pnputil trả về mã lỗi " + pnpCode + ".";
                return false;
            }
            catch (Exception ex)
            {
                error = ex.Message;
                return false;
            }
        }

        private string ResolveCatalogDownloadUrl(string updateGuid)
        {
            string postData = "updateIDs=" + Uri.EscapeDataString("[{\"size\":0,\"languages\":\"\",\"uidInfo\":\"" + updateGuid + "\",\"updateID\":\"" + updateGuid + "\"}]");
            var req = (HttpWebRequest)WebRequest.Create("https://www.catalog.update.microsoft.com/DownloadDialog.aspx");
            req.Method = "POST";
            req.ContentType = "application/x-www-form-urlencoded";
            req.UserAgent = "Mozilla/5.0 (Windows NT 10.0; Win64; x64) LapTool/1.2";
            req.Timeout = 12000;
            byte[] bytes = Encoding.UTF8.GetBytes(postData);
            req.ContentLength = bytes.Length;
            using (var rs = req.GetRequestStream())
                rs.Write(bytes, 0, bytes.Length);

            using (var resp = (HttpWebResponse)req.GetResponse())
            using (var sr = new StreamReader(resp.GetResponseStream(), Encoding.UTF8))
            {
                string body = sr.ReadToEnd();
                var m = Regex.Match(body, @"https?://[^'""\s<>]+?\.cab", RegexOptions.IgnoreCase);
                if (m.Success) return m.Value;
                var m2 = Regex.Match(body, @"https?://[^'""\s<>]+?\.exe", RegexOptions.IgnoreCase);
                if (m2.Success) return m2.Value;
            }
            return null;
        }

        private bool DownloadFileWithProgress(string url, string destPath, string itemId, out string error)
        {
            error = null;
            try
            {
                var req = (HttpWebRequest)WebRequest.Create(url);
                req.Method = "GET";
                req.UserAgent = "Mozilla/5.0 (Windows NT 10.0; Win64; x64) LapTool/1.2";
                req.Timeout = 20000;
                req.ReadWriteTimeout = 30000;
                _activeReq = req;

                using (var resp = (HttpWebResponse)req.GetResponse())
                using (var src = resp.GetResponseStream())
                using (var dst = new FileStream(destPath, FileMode.Create, FileAccess.Write, FileShare.None))
                {
                    long totalBytes = resp.ContentLength;
                    byte[] buf = new byte[32768];
                    long readTotal = 0;
                    var sw = Stopwatch.StartNew();
                    long lastUiTick = 0;

                    int n;
                    while ((n = src.Read(buf, 0, buf.Length)) > 0)
                    {
                        if (_cancelFlag)
                        {
                            error = "Đã hủy tải.";
                            return false;
                        }
                        dst.Write(buf, 0, n);
                        readTotal += n;

                        long now = sw.ElapsedMilliseconds;
                        if (now - lastUiTick >= 200)
                        {
                            lastUiTick = now;
                            double dlMb = readTotal / (1024.0 * 1024.0);
                            double totMb = totalBytes > 0 ? totalBytes / (1024.0 * 1024.0) : 0;
                            double speed = now > 0 ? dlMb / (now / 1000.0) : 0;
                            // Map download phase to 5%..70% of item progress
                            int pct = totalBytes > 0 ? Math.Min(70, Math.Max(5, (int)(5 + (readTotal * 65.0 / totalBytes)))) : 35;
                            lock (_lock)
                            {
                                _prog.DownloadedMb = dlMb;
                                _prog.TotalMb = totMb;
                                _prog.SpeedMBs = speed;
                                _prog.CurrentPct = pct;
                                _prog.ItemPcts[itemId] = pct;
                            }
                        }
                    }
                }
                return true;
            }
            catch (Exception ex)
            {
                error = ex.Message;
                return false;
            }
            finally
            {
                _activeReq = null;
            }
        }

        public Dictionary<string, object> StartBackupAsync(string targetFolder)
        {
            lock (_lock)
            {
                if (_prog.Running)
                    return new Dictionary<string, object> { { "ok", false }, { "message", "Đang có tiến trình chạy!" } };

                _cancelFlag = false;
                _prog.Running = true;
                _prog.Mode = "backup";
                _prog.TotalCount = 1;
                _prog.CompletedCount = 0;
                _prog.CurrentId = "backup";
                _prog.CurrentName = "Sao lưu toàn bộ Driver hiện tại của máy";
                _prog.CurrentPct = 10;
                _prog.Phase = "Đang sao lưu toàn bộ driver bằng DISM…";
                _prog.Logs.Clear();
            }

            _workThread = new Thread(delegate()
            {
                try
                {
                    string outDir = string.IsNullOrWhiteSpace(targetFolder)
                        ? GetSmartDefaultBackupDirectory()
                        : targetFolder.Trim();
                    Directory.CreateDirectory(outDir);

                    AddLog("Đang xuất toàn bộ driver của máy vào: " + outDir);
                    string output;
                    int code = RunToolProcess("dism.exe", "/online /export-driver /destination:\"" + outDir + "\"", 300000, out output);
                    if (!string.IsNullOrWhiteSpace(output))
                    {
                        foreach (var ln in output.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries).Take(12))
                            AddLog("  " + ln.Trim());
                    }

                    lock (_lock)
                    {
                        _prog.CompletedCount = 1;
                        _prog.CurrentPct = 100;
                        _prog.Running = false;
                        _prog.Phase = code == 0
                            ? "Sao lưu driver thành công vào: " + outDir
                            : "Sao lưu driver kết thúc với mã " + code + " (cần quyền Admin).";
                    }
                    AddLog(code == 0 ? "✓ Hoàn tất sao lưu driver!" : "✗ DISM trả về mã lỗi " + code);
                }
                catch (Exception ex)
                {
                    lock (_lock)
                    {
                        _prog.Running = false;
                        _prog.Phase = "Lỗi sao lưu driver: " + ex.Message;
                    }
                    AddLog("✗ Lỗi: " + ex.Message);
                }
            });
            _workThread.IsBackground = true;
            _workThread.Start();

            return new Dictionary<string, object> { { "ok", true }, { "message", "Đang bắt đầu sao lưu toàn bộ driver của máy…" } };
        }

        public Dictionary<string, object> StartRestoreFolderAsync(string folderPath)
        {
            if (string.IsNullOrWhiteSpace(folderPath) || !Directory.Exists(folderPath))
                return new Dictionary<string, object> { { "ok", false }, { "message", "Thư mục chứa driver không tồn tại." } };

            lock (_lock)
            {
                if (_prog.Running)
                    return new Dictionary<string, object> { { "ok", false }, { "message", "Đang có tiến trình chạy!" } };

                _cancelFlag = false;
                _prog.Running = true;
                _prog.Mode = "restore";
                _prog.TotalCount = 1;
                _prog.CompletedCount = 0;
                _prog.CurrentId = "restore";
                _prog.CurrentName = "Cài đặt driver offline từ thư mục";
                _prog.CurrentPct = 15;
                _prog.Phase = "Đang quét & cài toàn bộ file .inf trong thư mục…";
                _prog.Logs.Clear();
            }

            _workThread = new Thread(delegate()
            {
                try
                {
                    AddLog("Đang cài đặt driver offline từ: " + folderPath);
                    string output;
                    int code = RunToolProcess("pnputil.exe", "/add-driver \"" + Path.Combine(folderPath, "*.inf") + "\" /subdirs /install", 300000, out output);
                    if (!string.IsNullOrWhiteSpace(output))
                    {
                        foreach (var ln in output.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries).Take(16))
                            AddLog("  " + ln.Trim());
                    }

                    bool ok = (code == 0 || code == 3010 || code == 259);
                    if (ok)
                    {
                        AddLog("Đang quét lại trạng thái thiết bị sau khi cài…");
                        RefreshDevicesAfterInstall(null, true, code == 3010);
                    }
                    lock (_lock)
                    {
                        if (ok) _items.Sort(CompareDriverItems);
                        _stateVersion++;
                        _prog.CompletedCount = 1;
                        _prog.CurrentPct = 100;
                        if (code == 3010) _prog.RebootNeeded = true;
                        _prog.Running = false;
                        _prog.Phase = ok
                            ? "Cài đặt driver từ thư mục hoàn tất & đã cập nhật trạng thái!" + (code == 3010 ? " (Nên khởi động lại máy)" : "")
                            : "Cài đặt kết thúc với mã " + code + " (hãy kiểm tra quyền Admin và file .inf).";
                    }
                    AddLog(ok ? "✓ Hoàn tất cài driver từ thư mục!" : "✗ pnputil trả về mã " + code);
                }
                catch (Exception ex)
                {
                    lock (_lock)
                    {
                        _prog.Running = false;
                        _prog.Phase = "Lỗi cài driver từ thư mục: " + ex.Message;
                    }
                    AddLog("✗ Lỗi: " + ex.Message);
                }
            });
            _workThread.IsBackground = true;
            _workThread.Start();

            return new Dictionary<string, object> { { "ok", true }, { "message", "Đang cài đặt driver từ thư mục đã chọn…" } };
        }

        public Dictionary<string, object> StopCurrentWork()
        {
            _cancelFlag = true;
            lock (_lock) { _prog.CancelRequested = true; }
            try { if (_activeReq != null) _activeReq.Abort(); } catch { }
            try { if (_activeProc != null && !_activeProc.HasExited) _activeProc.Kill(); } catch { }
            return new Dictionary<string, object> { { "ok", true }, { "message", "Đã gửi lệnh dừng tiến trình driver." } };
        }

        public Dictionary<string, object> OpenDriversFolder()
        {
            try
            {
                string dir = EnsureDriversDir("");
                Process.Start(new ProcessStartInfo("explorer.exe", "\"" + dir + "\"") { UseShellExecute = true });
                return new Dictionary<string, object> { { "ok", true }, { "path", dir } };
            }
            catch (Exception ex)
            {
                return new Dictionary<string, object> { { "ok", false }, { "message", ex.Message } };
            }
        }

        private int RunToolProcess(string exe, string args, int timeoutMs, out string output)
        {
            output = "";
            var psi = new ProcessStartInfo(exe, args)
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                StandardOutputEncoding = Encoding.UTF8,
                StandardErrorEncoding = Encoding.UTF8
            };

            using (var p = Process.Start(psi))
            {
                _activeProc = p;
                var sb = new StringBuilder();
                p.OutputDataReceived += delegate(object s, DataReceivedEventArgs e)
                {
                    if (!string.IsNullOrEmpty(e.Data)) sb.AppendLine(e.Data);
                };
                p.ErrorDataReceived += delegate(object s, DataReceivedEventArgs e)
                {
                    if (!string.IsNullOrEmpty(e.Data)) sb.AppendLine(e.Data);
                };
                p.BeginOutputReadLine();
                p.BeginErrorReadLine();

                if (!p.WaitForExit(timeoutMs))
                {
                    try { p.Kill(); } catch { }
                    output = sb.ToString();
                    _activeProc = null;
                    return -1;
                }
                p.WaitForExit();
                output = sb.ToString();
                _activeProc = null;
                return p.ExitCode;
            }
        }

        private static string HttpGetString(string url, int timeoutMs)
        {
            var req = (HttpWebRequest)WebRequest.Create(url);
            req.Method = "GET";
            req.UserAgent = "Mozilla/5.0 (Windows NT 10.0; Win64; x64) LapTool/1.2";
            req.Timeout = timeoutMs;
            using (var resp = (HttpWebResponse)req.GetResponse())
            using (var sr = new StreamReader(resp.GetResponseStream(), Encoding.UTF8))
                return sr.ReadToEnd();
        }

        private static double ParseSizeToMb(string raw)
        {
            if (string.IsNullOrWhiteSpace(raw)) return 0;
            string s = raw.Trim().ToUpperInvariant();
            double val;
            var m = Regex.Match(s, @"([\d\.,]+)");
            if (!m.Success) return 0;
            if (!double.TryParse(m.Groups[1].Value.Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out val))
                return 0;
            if (s.Contains("GB")) return val * 1024.0;
            if (s.Contains("KB")) return val / 1024.0;
            return val;
        }

        private static string SafeStr(object o)
        {
            return o == null ? "" : Convert.ToString(o).Trim();
        }

        private static List<string> ExtractStringArray(object o)
        {
            var list = new List<string>();
            var arr = o as string[];
            if (arr != null)
            {
                foreach (var s in arr)
                {
                    if (!string.IsNullOrWhiteSpace(s))
                        list.Add(s.Trim());
                }
            }
            return list;
        }

        private static string ShortHwId(string hwid)
        {
            if (string.IsNullOrEmpty(hwid)) return "";
            // e.g. PCI\VEN_8086&DEV_9A49&SUBSYS_... -> PCI\VEN_8086&DEV_9A49
            var parts = hwid.Split('&');
            if (parts.Length >= 2)
                return parts[0] + "&" + parts[1];
            return hwid;
        }

        private static string FormatWmiDate(string raw)
        {
            if (string.IsNullOrEmpty(raw) || raw.Length < 8) return "";
            return raw.Substring(0, 4) + "-" + raw.Substring(4, 2) + "-" + raw.Substring(6, 2);
        }

        private static string SanitizeFileName(string name)
        {
            foreach (char c in Path.GetInvalidFileNameChars())
                name = name.Replace(c, '_');
            return name;
        }

        private static string DescribeErrorCode(int code)
        {
            switch (code)
            {
                case 0: return "";
                case 1: return "Thiết bị chưa được cấu hình đúng (Code 1)";
                case 10: return "Không khởi động được thiết bị (Code 10)";
                case 12: return "Xung đột tài nguyên phần cứng (Code 12)";
                case 14: return "Đã cài đặt, chờ khởi động lại máy để có hiệu lực (Code 14)";
                case 18: return "Cần cài lại driver cho thiết bị (Code 18)";
                case 22: return "Thiết bị đang bị tắt thủ công (Code 22)";
                case 28: return "Chưa cài đặt driver (Code 28)";
                case 31: return "Windows không nạp được driver (Code 31)";
                case 39: return "File driver bị hỏng hoặc thiếu (Code 39)";
                case 43: return "Thiết bị báo lỗi và đã bị dừng (Code 43)";
                case 45: return "Thiết bị hiện không kết nối (Code 45)";
                case 52: return "Driver chưa có chữ ký số hợp lệ (Code 52)";
                default: return "Lỗi thiết bị (Code " + code + ")";
            }
        }

        public void Dispose()
        {
            _cancelFlag = true;
            try { if (_activeReq != null) _activeReq.Abort(); } catch { }
            try { if (_activeProc != null && !_activeProc.HasExited) _activeProc.Kill(); } catch { }
        }
    }
}
