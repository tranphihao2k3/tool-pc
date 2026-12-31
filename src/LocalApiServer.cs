using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Reflection;
using System.Text;
using System.Threading;

namespace LapDoctor
{
    public class LocalApiServer : IDisposable
    {
        private readonly HardwareService _hw;
        private readonly StressService _stress;
        private readonly BurnInService _burnIn;
        private readonly ToolsService _tools;
        private readonly AppInstallerService _apps;
        private readonly DriverService _drivers;
        private readonly MediaControlService _media;
        private readonly PhoneLinkService _phone = new PhoneLinkService();
        private readonly EventLogService _events = new EventLogService();
        private readonly UpdateService _updater = new UpdateService();
        private readonly TcpListener _listener;
        private readonly Thread _acceptThread;
        private volatile bool _running;
        private readonly string _uiHtml;

        public int Port { get; private set; }
        public Func<string> PickFurMarkDialogCallback { get; set; }
        public Func<string> PickDocxDialogCallback { get; set; }
        public Func<string> PickImageDialogCallback { get; set; }
        public Func<string, string> PickAppsFolderCallback { get; set; }
        public Action RequestElevateCallback { get; set; }
        public Action<string, string, string> OpenWarrantyUrlCallback { get; set; }
        public Action<string> CopyClipboardCallback { get; set; }
        public Action<bool> ToggleTaskbarWidgetCallback { get; set; }
        public Action ToggleLunarWidgetCallback { get; set; }
        public Action ExitForUpdateCallback { get; set; }
        public Action<bool> SetHostNativeFocusCallback
        {
            get { return _tools != null ? _tools.SetHostNativeFocusCallback : null; }
            set { if (_tools != null) _tools.SetHostNativeFocusCallback = value; }
        }
        public bool IsBurnInAlertActive { get { return _burnIn != null && _burnIn.IsAlertActive; } }

        public LocalApiServer(HardwareService hw, StressService stress, ToolsService tools, AppInstallerService apps, string uiHtml)
        {
            _hw = hw;
            _stress = stress;
            _burnIn = new BurnInService(hw);
            _tools = tools;
            _apps = apps;
            _drivers = new DriverService(hw);
            _media = new MediaControlService(hw != null && hw.IsAdmin);
            _uiHtml = uiHtml ?? "<h1>LapDoctor UI Missing</h1>";

            _listener = new TcpListener(IPAddress.Loopback, 0);
            _listener.Start();
            Port = ((IPEndPoint)_listener.LocalEndpoint).Port;
            _running = true;

            _acceptThread = new Thread(AcceptLoop)
            {
                IsBackground = true,
                Name = "LapDoctor_HttpAccept"
            };
            _acceptThread.Start();
        }

        private void AcceptLoop()
        {
            while (_running)
            {
                try
                {
                    var client = _listener.AcceptTcpClient();
                    ThreadPool.QueueUserWorkItem(_ => HandleClient(client));
                }
                catch
                {
                    if (!_running) break;
                }
            }
        }

        private void HandleClient(TcpClient client)
        {
            using (client)
            {
                try
                {
                    client.ReceiveTimeout = 10000;
                    client.SendTimeout = 15000;
                    using (var ns = client.GetStream())
                    {
                        string method, rawPath, body;
                        if (!ReadHttpRequest(ns, out method, out rawPath, out body))
                            return;

                        if (method == "OPTIONS")
                        {
                            WriteHttpResponse(ns, "204 No Content", "text/plain", new byte[0]);
                            return;
                        }

                        string path = rawPath;
                        string query = "";
                        int qIdx = rawPath.IndexOf('?');
                        if (qIdx >= 0)
                        {
                            path = rawPath.Substring(0, qIdx);
                            query = rawPath.Substring(qIdx + 1);
                        }

                        if (method == "GET" && path == "/third-party-notices.txt")
                        {
                            using (var stream = typeof(LocalApiServer).Assembly.GetManifestResourceStream("ThirdPartyNotices.txt"))
                            using (var reader = new StreamReader(stream, Encoding.UTF8))
                                WriteHttpResponse(ns, "200 OK", "text/plain; charset=utf-8", Encoding.UTF8.GetBytes(reader.ReadToEnd()));
                            return;
                        }
                        if (path == "/" || path == "/index.html")
                        {
                            byte[] htmlBytes = Encoding.UTF8.GetBytes(_uiHtml);
                            WriteHttpResponse(ns, "200 OK", "text/html; charset=utf-8", htmlBytes);
                            return;
                        }
                        if (path == "/api/apps/icon")
                        {
                            string id = "";
                            foreach (string kvp in query.Split('&'))
                            {
                                int eq = kvp.IndexOf('=');
                                if (eq > 0 && string.Equals(kvp.Substring(0, eq), "id", StringComparison.OrdinalIgnoreCase))
                                {
                                    id = Uri.UnescapeDataString(kvp.Substring(eq + 1).Replace('+', ' '));
                                    break;
                                }
                            }
                            byte[] png = _apps != null ? _apps.GetAppIconPng(id) : null;
                            if (png != null && png.Length > 0)
                                WriteHttpResponse(ns, "200 OK", "image/png", png);
                            else
                                WriteHttpResponse(ns, "404 Not Found", "text/plain", new byte[0]);
                            return;
                        }

                        object apiResult = RouteApi(method, path, query, body);
                        string json = JsonLite.Serialize(apiResult);
                        WriteHttpResponse(ns, "200 OK", "application/json; charset=utf-8", Encoding.UTF8.GetBytes(json));
                    }
                }
                catch { }
            }
        }

        private object RouteApi(string method, string path, string query, string body)
        {
            try
            {
                if (path == "/api/specs")
                {
                    bool force = query.IndexOf("refresh=1", StringComparison.OrdinalIgnoreCase) >= 0;
                    return _hw.GetSpecsSnapshot(force);
                }
                if (path == "/api/disk-health")
                {
                    bool strict = query.IndexOf("strict=1", StringComparison.OrdinalIgnoreCase) >= 0;
                    var reports = DiskHealthLib.DiskService.ReadAll(strict);
                    var items = new List<Dictionary<string, object>>();
                    foreach (var r in reports)
                    {
                        items.Add(new Dictionary<string, object>
                        {
                            { "index", r.Index },
                            { "model", r.Model },
                            { "serial", r.Serial },
                            { "firmware", r.Firmware },
                            { "bus", r.Bus },
                            { "kind", r.Kind },
                            { "isSsd", r.IsSsd },
                            { "health", r.Health },
                            { "healthSource", r.HealthSource },
                            { "healthConfidence", r.HealthConfidence },
                            { "tempC", r.TempC },
                            { "tbWritten", r.TbWritten },
                            { "tbwApprox", r.TbwApprox },
                            { "tbRead", r.TbRead },
                            { "powerOnHours", r.PowerOnHours },
                            { "powerCycles", r.PowerCycles },
                            { "lifeDaysLeftByWear", r.LifeDaysLeftByWear },
                            { "criticalWarning", r.CriticalWarning },
                            { "availableSpare", r.AvailableSpare },
                            { "availableSpareThreshold", r.AvailableSpareThreshold },
                            { "percentUsed", r.PercentUsed },
                            { "mediaErrors", r.MediaErrors },
                            { "unsafeShutdowns", r.UnsafeShutdowns },
                            { "errorLogEntries", r.ErrorLogEntries },
                            { "dataSource", r.DataSource },
                            { "diagnostics", r.Diagnostics },
                            { "error", r.Error },
                            { "attributes", r.Attributes }
                        });
                    }
                    return new Dictionary<string, object>
                    {
                        { "ok", true },
                        { "strict", strict },
                        { "disks", items }
                    };
                }
                if (path == "/api/wifi-profiles")
                {
                    return new Dictionary<string, object>
                    {
                        { "ok", true },
                        { "profiles", HardwareService.ReadSavedWifiProfiles() }
                    };
                }
                if (path == "/api/live")
                {
                    var live = _hw.GetLiveSnapshot();
                    live["stress"] = _stress.GetAllState();
                    live["burnin"] = _burnIn.GetState();
                    return live;
                }
                if (path == "/api/fans/controls")
                {
                    return _hw.GetFanControlsSnapshot();
                }
                if (path == "/api/fans/set")
                {
                    var args = JsonLite.ParseFlatObject(body);
                    string id = args.ContainsKey("id") ? args["id"] : "";
                    string mode = args.ContainsKey("mode") ? args["mode"] : "manual";
                    float pct = 50f;
                    if (args.ContainsKey("pct"))
                        float.TryParse(args["pct"], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out pct);
                    return _hw.SetFanControl(id, mode, pct);
                }
                if (path == "/api/burnin/state")
                {
                    return _burnIn.GetState();
                }
                if (path == "/api/burnin/start")
                {
                    return _burnIn.Start(JsonLite.ParseFlatObject(body));
                }
                if (path == "/api/burnin/stop")
                {
                    var args = JsonLite.ParseFlatObject(body);
                    return _burnIn.Stop(args.ContainsKey("why") ? args["why"] : "Dừng thủ công");
                }
                if (path == "/api/burnin/ack-alert")
                {
                    return _burnIn.AcknowledgeAlert();
                }
                if (path == "/api/burnin/open-report")
                {
                    return _burnIn.OpenLastReport();
                }
                if (path == "/api/update/check")
                {
                    bool force = query.Contains("force=1") || query.Contains("force=true");
                    return _updater.CheckForUpdate(force);
                }
                if (path == "/api/update/status")
                {
                    return _updater.GetStatus();
                }
                if (path == "/api/update/apply")
                {
                    return _updater.StartUpdate(() =>
                    {
                        if (ExitForUpdateCallback != null) ExitForUpdateCallback();
                    });
                }
                if (path == "/api/events/scan")
                {
                    var args = JsonLite.ParseFlatObject(body);
                    int days = 30;
                    if (args.ContainsKey("days")) int.TryParse(args["days"], out days);
                    int eventId;
                    if (args.ContainsKey("eventId") && !String.IsNullOrEmpty(args["eventId"]))
                    {
                        if (!int.TryParse(args["eventId"], out eventId) || eventId < 0 || eventId > 65535)
                            return new { ok = false, message = "Event ID không hợp lệ." };
                        return _events.ScanFiltered(days, eventId);
                    }
                    return _events.ScanEvents(days);
                }
                if (path == "/api/events/catalog")
                {
                    return _events.GetCatalog();
                }
                if (path == "/api/stress/state")
                {
                    return _stress.GetAllState();
                }
                if (path.StartsWith("/api/stress/start/"))
                {
                    string kind = path.Substring("/api/stress/start/".Length);
                    var args = JsonLite.ParseFlatObject(body);
                    return _stress.StartJob(kind, args);
                }
                if (path.StartsWith("/api/stress/stop/"))
                {
                    string kind = path.Substring("/api/stress/stop/".Length);
                    var args = JsonLite.ParseFlatObject(body);
                    string why = args.ContainsKey("why") ? args["why"] : "Dừng thủ công";
                    return _stress.StopJob(kind, why);
                }
                if (path == "/api/disk-bench")
                {
                    var args = JsonLite.ParseFlatObject(body);
                    string letter = args.ContainsKey("letter") ? args["letter"] : "C";
                    var br = StorageDeepInspector.RunLiveDiskBenchmark(letter);
                    return br.ToDict();
                }
                if (path == "/api/disk-bench/start")
                {
                    var args = JsonLite.ParseFlatObject(body);
                    string letter = args.ContainsKey("letter") ? args["letter"] : "C";
                    string preset = args.ContainsKey("preset") ? args["preset"] : "standard";
                    string mode = args.ContainsKey("mode") ? args["mode"] : "rw";
                    int fileSizeMiB = 1024;
                    if (args.ContainsKey("sizeMiB")) int.TryParse(args["sizeMiB"], out fileSizeMiB);
                    int loops = 2;
                    if (args.ContainsKey("loops")) int.TryParse(args["loops"], out loops);
                    return StorageDeepInspector.StartAsyncBenchmark(letter, preset, mode, fileSizeMiB, loops);
                }
                if (path == "/api/disk-bench/status")
                {
                    return StorageDeepInspector.GetAsyncBenchmarkStatus();
                }
                if (path == "/api/disk-bench/stop")
                {
                    return StorageDeepInspector.StopAsyncBenchmark();
                }
                if (path == "/api/apps/catalog")
                {
                    return _apps.GetCatalogAndStatus();
                }
                if (path == "/api/apps/progress")
                {
                    return _apps.GetProgressSnapshot();
                }
                if (path == "/api/apps/start")
                {
                    var args = JsonLite.ParseFlatObject(body);
                    string ids = args.ContainsKey("ids") ? args["ids"] : "";
                    bool dlOnly = args.ContainsKey("downloadOnly") && (args["downloadOnly"] == "true" || args["downloadOnly"] == "1");
                    return _apps.StartQueue(ids, dlOnly);
                }
                if (path == "/api/apps/stop")
                {
                    return _apps.StopQueue();
                }
                if (path == "/api/apps/upgrade-all")
                {
                    return _apps.StartUpgradeAll();
                }
                if (path == "/api/apps/uninstall")
                {
                    var args = JsonLite.ParseFlatObject(body);
                    string ids = args.ContainsKey("ids") ? args["ids"] : "";
                    return _apps.StartUninstallQueue(ids);
                }
                if (path == "/api/apps/pick-dir")
                {
                    string picked = PickAppsFolderCallback != null ? PickAppsFolderCallback(_apps.SaveDirectory) : "";
                    if (!string.IsNullOrEmpty(picked))
                        return _apps.SetSaveDirectory(picked);
                    return new Dictionary<string, object> { { "ok", false }, { "message", "Đã hủy chọn thư mục." } };
                }
                if (path == "/api/apps/open-dir")
                {
                    return _apps.OpenSaveDirectory();
                }
                if (path == "/api/drivers/state")
                {
                    return _drivers.GetStateSnapshot();
                }
                if (path == "/api/drivers/progress")
                {
                    return _drivers.GetProgressSnapshot();
                }
                if (path == "/api/drivers/scan")
                {
                    var args = JsonLite.ParseFlatObject(body);
                    bool online = true;
                    if (args.ContainsKey("online") && (args["online"] == "false" || args["online"] == "0"))
                        online = false;
                    return _drivers.StartScanAsync(online);
                }
                if (path == "/api/drivers/install")
                {
                    var args = JsonLite.ParseFlatObject(body);
                    string ids = args.ContainsKey("ids") ? args["ids"] : "";
                    int version = 0;
                    if (args.ContainsKey("version")) int.TryParse(args["version"], out version);
                    return _drivers.StartInstallAsync(ids, args.ContainsKey("missingOnly") && args["missingOnly"] == "true", version);
                }
                if (path == "/api/drivers/stop")
                {
                    return _drivers.StopCurrentWork();
                }
                if (path == "/api/drivers/backup")
                {
                    var args = JsonLite.ParseFlatObject(body);
                    string folder = args.ContainsKey("folder") ? args["folder"] : "";
                    return _drivers.StartBackupAsync(folder);
                }
                if (path == "/api/drivers/restore-pick" || path == "/api/drivers/scan-folder")
                {
                    if (PickAppsFolderCallback != null)
                    {
                        string picked = PickAppsFolderCallback(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "drivers"));
                        if (!string.IsNullOrEmpty(picked))
                            return path == "/api/drivers/scan-folder" ? _drivers.StartScanAsync(false, picked)
                                : _drivers.StartRestoreFolderAsync(picked);
                    }
                    return new Dictionary<string, object> { { "ok", false }, { "message", "Đã hủy chọn thư mục driver." } };
                }
                if (path == "/api/drivers/open-dir")
                {
                    return _drivers.OpenDriversFolder();
                }
                if (path == "/api/open-url")
                {
                    var args = JsonLite.ParseFlatObject(body);
                    string url = args.ContainsKey("url") ? (args["url"] ?? "").Trim() : "";
                    string err;
                    if (!OpenExternalUrl(url, out err))
                        return new Dictionary<string, object> { { "ok", false }, { "message", err ?? "Đường dẫn không hợp lệ." } };
                    return new Dictionary<string, object> { { "ok", true }, { "message", "Đã mở trình duyệt." } };
                }
                if (path == "/api/deployment/progress")
                    return Deployment.GetProgress();
                if (method == "GET" && path == "/api/office-phase")
                    return new { phase=Deployment.OfficePhase };
                if (method == "POST" && path == "/api/deployment")
                    return Deployment.Run(JsonLite.ParseFlatObject(body),_apps);
                if (path == "/api/open-warranty")
                {
                    var args = JsonLite.ParseFlatObject(body);
                    string url = args.ContainsKey("url") ? args["url"] : "";
                    string title = args.ContainsKey("title") ? args["title"] : "Tra cứu bảo hành";
                    string serial = args.ContainsKey("serial") ? args["serial"] : "";
                    bool external = args.ContainsKey("external") && (args["external"] == "true" || args["external"] == "1");
                    if (string.IsNullOrWhiteSpace(url) || (!url.StartsWith("https://", StringComparison.OrdinalIgnoreCase) && !url.StartsWith("http://", StringComparison.OrdinalIgnoreCase)))
                        return new Dictionary<string, object> { { "ok", false }, { "message", "Đường dẫn không hợp lệ." } };
                    if (external)
                    {
                        if (!string.IsNullOrEmpty(serial) && CopyClipboardCallback != null)
                            CopyClipboardCallback.Invoke(serial);
                        try { Process.Start(new ProcessStartInfo(url) { UseShellExecute = true }); } catch { }
                    }
                    else if (OpenWarrantyUrlCallback != null)
                        OpenWarrantyUrlCallback.Invoke(url, title, serial);
                    else
                        try { Process.Start(new ProcessStartInfo(url) { UseShellExecute = true }); } catch { }
                    return new Dictionary<string, object> { { "ok", true }, { "message", "Đã mở trang " + title + (string.IsNullOrEmpty(serial) ? "" : (" (đã copy sẵn mã " + serial + ")")) } };
                }
                if (path == "/api/copy")
                {
                    var args = JsonLite.ParseFlatObject(body);
                    string text = args.ContainsKey("text") ? args["text"] : "";
                    if (!string.IsNullOrEmpty(text) && CopyClipboardCallback != null)
                        CopyClipboardCallback.Invoke(text);
                    return new Dictionary<string, object> { { "ok", true } };
                }
                if (path == "/api/stress/download-furmark")
                {
                    return StressService.StartFurMarkDownloadAsync();
                }
                if (path == "/api/stress/download-furmark-status")
                {
                    var st = StressService.GetFurMarkDownloadProgress();
                    bool done = st.ContainsKey("done") && Convert.ToBoolean(st["done"]);
                    if (done)
                    {
                        string found = _stress.RefreshDetectedFurMark();
                        if (!string.IsNullOrEmpty(found)) st["path"] = found;
                        st["state"] = _stress.GetAllState();
                    }
                    return st;
                }
                if (path == "/api/pick-furmark")
                {
                    string picked = PickFurMarkDialogCallback != null ? PickFurMarkDialogCallback() : "";
                    if (!string.IsNullOrEmpty(picked)) _stress.RefreshDetectedFurMark(picked);
                    return new Dictionary<string, object> { { "ok", !string.IsNullOrEmpty(picked) }, { "path", picked ?? "" }, { "state", _stress.GetAllState() } };
                }
                if (path == "/api/pick-docx")
                {
                    string picked = PickDocxDialogCallback != null ? PickDocxDialogCallback() : "";
                    return new Dictionary<string, object> { { "ok", !string.IsNullOrEmpty(picked) }, { "path", picked ?? "" } };
                }
                if (path == "/api/pick-image")
                {
                    string picked = PickImageDialogCallback != null ? PickImageDialogCallback() : "";
                    return new Dictionary<string, object> { { "ok", !string.IsNullOrEmpty(picked) }, { "path", picked ?? "" } };
                }
                if (path == "/api/tools/state")
                {
                    return _tools.GetToolsState();
                }
                if (path == "/api/tools/state/fast")
                {
                    return _tools.GetToolsFastState();
                }
                if (path == "/api/tools/state/clean")
                {
                    return _tools.GetToolsCleanState();
                }
                if (path == "/api/tools/state/backup")
                {
                    return _tools.GetToolsBackupState();
                }
                if (path == "/api/tools/state/bitlocker")
                {
                    return _tools.GetToolsBitLockerState();
                }
                if (path == "/api/tools/pick-folder")
                {
                    string picked = PickAppsFolderCallback != null ? PickAppsFolderCallback(AppDomain.CurrentDomain.BaseDirectory) : "";
                    return new Dictionary<string, object> { { "ok", !string.IsNullOrEmpty(picked) }, { "path", picked ?? "" } };
                }
                if (path == "/api/tools/wifi-passwords")
                {
                    return _tools.ExecuteAction("wifi_passwords", new Dictionary<string, string>());
                }
                if (path.StartsWith("/api/tools/run/"))
                {
                    string act = path.Substring("/api/tools/run/".Length);
                    var args = JsonLite.ParseFlatObject(body);
                    return _tools.ExecuteAction(act, args);
                }
                if (path == "/api/faults/get" || path == "/api/testresults/get")
                {
                    return _tools.GetSavedHardwareFaults();
                }
                if (path == "/api/faults/save" || path == "/api/testresults/save")
                {
                    return _tools.SaveHardwareFaults(JsonLite.ParseFlatObject(body));
                }
                if (path.StartsWith("/api/hwtest/"))
                {
                    string tid = path.Substring("/api/hwtest/".Length);
                    return _tools.QueryHardwareTest(tid);
                }
                if (path == "/api/tray/minimize")
                {
                    if (ToggleTaskbarWidgetCallback != null)
                        ToggleTaskbarWidgetCallback.Invoke(true);
                    return new Dictionary<string, object> { { "ok", true }, { "message", "Đã thu nhỏ chạy ngầm & bật thanh thông số trên Taskbar." } };
                }
                if (path == "/api/tray/widget")
                {
                    if (ToggleTaskbarWidgetCallback != null)
                        ToggleTaskbarWidgetCallback.Invoke(false);
                    return new Dictionary<string, object> { { "ok", true }, { "message", "Đã bật/tắt thanh thông số nổi trên Taskbar." } };
                }
                if (path == "/api/lunar/toggle")
                {
                    if (ToggleLunarWidgetCallback != null)
                        ToggleLunarWidgetCallback.Invoke();
                    return new Dictionary<string, object> { { "ok", true }, { "message", "Đã bật / tắt Lịch Âm 5D ngoài Desktop!" } };
                }
                if (path == "/api/phone/status")
                {
                    return _phone.GetStatus();
                }
                if (path == "/api/phone/start")
                {
                    return _phone.StartServer();
                }
                if (path == "/api/phone/stop")
                {
                    return _phone.StopServer();
                }
                if (path == "/api/phone/scrcpy")
                {
                    var args = JsonLite.ParseFlatObject(body);
                    bool wireless = args.ContainsKey("wireless") && (args["wireless"] == "1" || args["wireless"] == "true");
                    string ip = args.ContainsKey("ip") ? args["ip"] : "";
                    return PhoneLinkService.LaunchScrcpy(wireless, ip);
                }
                if (path == "/api/phone/airplay")
                {
                    return PhoneLinkService.LaunchAirPlay();
                }
                if (path == "/api/elevate")
                {
                    if (_hw.IsAdmin)
                        return new Dictionary<string, object> { { "ok", true }, { "message", "Ứng dụng đã có quyền Admin." } };

                    ThreadPool.QueueUserWorkItem(_ =>
                    {
                        Thread.Sleep(250);
                        if (RequestElevateCallback != null) RequestElevateCallback.Invoke();
                    });
                    return new Dictionary<string, object> { { "ok", true }, { "message", "Đang mở hộp thoại xin quyền Admin (UAC)…" } };
                }
                if (path == "/api/media/state")
                {
                    return _media.GetMediaState();
                }
                if (path == "/api/media/set-default")
                {
                    return _media.SetDefaultDevice(JsonLite.ParseFlatObject(body));
                }
                if (path == "/api/media/speaker-volume")
                {
                    return _media.SetSpeakerVolume(JsonLite.ParseFlatObject(body));
                }
                if (path == "/api/media/mic-volume")
                {
                    return _media.SetMicVolume(JsonLite.ParseFlatObject(body));
                }
                if (path == "/api/media/mono")
                {
                    return _media.SetMonoAudio(JsonLite.ParseFlatObject(body));
                }
                if (path == "/api/media/privacy")
                {
                    return _media.SetDevicePrivacy(JsonLite.ParseFlatObject(body));
                }
                if (path == "/api/media/open-setting")
                {
                    return _media.OpenMediaSetting(JsonLite.ParseFlatObject(body));
                }
                if (path.StartsWith("/api/shell/"))
                {
                    string target = path.Substring("/api/shell/".Length).ToLowerInvariant();
                    LaunchSystemApplet(target);
                    return new Dictionary<string, object> { { "ok", true }, { "message", "Đã mở công cụ Windows." } };
                }

                return new Dictionary<string, object> { { "ok", false }, { "error", "Not found: " + path } };
            }
            catch (Exception ex)
            {
                return new Dictionary<string, object> { { "ok", false }, { "message", ex.Message } };
            }
        }

        public static bool OpenExternalUrl(string rawUrl, out string error)
        {
            error = null;
            if (string.IsNullOrWhiteSpace(rawUrl))
            {
                error = "Đường dẫn trống.";
                return false;
            }
            Uri uri;
            if (!Uri.TryCreate(rawUrl.Trim(), UriKind.Absolute, out uri) ||
                (!string.Equals(uri.Scheme, Uri.UriSchemeHttp, StringComparison.OrdinalIgnoreCase) &&
                 !string.Equals(uri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase)))
            {
                error = "Chỉ hỗ trợ mở liên kết http:// hoặc https://.";
                return false;
            }
            string safeUrl = uri.AbsoluteUri;
            try
            {
                Process.Start(new ProcessStartInfo(safeUrl) { UseShellExecute = true });
                return true;
            }
            catch
            {
                try
                {
                    Process.Start(new ProcessStartInfo("explorer.exe", "\"" + safeUrl.Replace("\"", "") + "\"") { UseShellExecute = false });
                    return true;
                }
                catch (Exception ex)
                {
                    error = ex.Message;
                    return false;
                }
            }
        }

        private static void LaunchSystemApplet(string target)
        {
            try
            {
                string cmd = null;
                switch (target)
                {
                    case "devmgmt": cmd = "devmgmt.msc"; break;
                    case "diskmgmt": cmd = "diskmgmt.msc"; break;
                    case "dxdiag": cmd = "dxdiag.exe"; break;
                    case "relmon": cmd = "perfmon.exe"; break;
                    case "taskmgr": cmd = "taskmgr.exe"; break;
                    case "msinfo": cmd = "msinfo32.exe"; break;
                    case "displays": cmd = "ms-settings:display"; break;
                    case "winsec": cmd = "windowsdefender://threatsettings"; break;
                    case "firewall": cmd = "firewall.cpl"; break;
                    case "proxy": cmd = "ms-settings:network-proxy"; break;
                    case "eventvwr": cmd = "eventvwr.msc"; break;
                }
                if (cmd != null)
                {
                    try
                    {
                        var psi = new ProcessStartInfo(cmd) { UseShellExecute = true };
                        if (target == "relmon") psi.Arguments = "/rel";
                        Process.Start(psi);
                    }
                    catch
                    {
                        if (target == "winsec")
                        {
                            try { Process.Start(new ProcessStartInfo("ms-settings:windowsdefender") { UseShellExecute = true }); } catch { }
                        }
                    }
                }
            }
            catch { }
        }

        private static bool ReadHttpRequest(NetworkStream ns, out string method, out string path, out string body)
        {
            method = ""; path = ""; body = "";
            var headerBuf = new List<byte>(2048);
            int matched = 0;
            while (headerBuf.Count < 32768)
            {
                int b = ns.ReadByte();
                if (b < 0) return false;
                headerBuf.Add((byte)b);
                if ((matched == 0 || matched == 2) && b == '\r') matched++;
                else if ((matched == 1 || matched == 3) && b == '\n') matched++;
                else matched = (b == '\r') ? 1 : 0;

                if (matched == 4) break;
            }

            string headerStr = Encoding.ASCII.GetString(headerBuf.ToArray());
            var lines = headerStr.Split(new[] { "\r\n" }, StringSplitOptions.None);
            if (lines.Length == 0) return false;

            var reqParts = lines[0].Split(' ');
            if (reqParts.Length < 2) return false;
            method = reqParts[0].ToUpperInvariant();
            path = reqParts[1];

            int contentLen = 0;
            foreach (var ln in lines)
            {
                if (ln.StartsWith("Content-Length:", StringComparison.OrdinalIgnoreCase))
                {
                    int.TryParse(ln.Substring(15).Trim(), out contentLen);
                }
            }

            if (contentLen > 0 && contentLen < 5 * 1024 * 1024)
            {
                byte[] bodyBytes = new byte[contentLen];
                int readTotal = 0;
                while (readTotal < contentLen)
                {
                    int r = ns.Read(bodyBytes, readTotal, contentLen - readTotal);
                    if (r <= 0) break;
                    readTotal += r;
                }
                body = Encoding.UTF8.GetString(bodyBytes, 0, readTotal);
            }
            return true;
        }

        private static void WriteHttpResponse(NetworkStream ns, string status, string contentType, byte[] body)
        {
            string hdr = "HTTP/1.1 " + status + "\r\n" +
                         "Content-Type: " + contentType + "\r\n" +
                         "Content-Length: " + body.Length + "\r\n" +
                         "Access-Control-Allow-Origin: *\r\n" +
                         "Access-Control-Allow-Methods: GET, POST, OPTIONS\r\n" +
                         "Access-Control-Allow-Headers: Content-Type\r\n" +
                         "Cache-Control: no-store, no-cache\r\n" +
                         "Connection: close\r\n\r\n";
            byte[] hdrBytes = Encoding.ASCII.GetBytes(hdr);
            ns.Write(hdrBytes, 0, hdrBytes.Length);
            if (body.Length > 0)
                ns.Write(body, 0, body.Length);
            ns.Flush();
        }

        public void Dispose()
        {
            _running = false;
            try { StorageDeepInspector.CleanupTempBenchmarkFiles(); } catch { }
            try { _updater.Dispose(); } catch { }
            try { _drivers.Dispose(); } catch { }
            try { _burnIn.Dispose(); } catch { }
            try { _phone.Dispose(); } catch { }
            try { _listener.Stop(); } catch { }
        }
    }
}
