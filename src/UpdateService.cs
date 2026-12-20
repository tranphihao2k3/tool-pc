using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Net;
using System.Reflection;
using System.Text;
using System.Threading;
using System.Web.Script.Serialization;

namespace LapDoctor
{
    public class UpdateService : IDisposable
    {
        private const string LatestReleaseApi = "https://api.github.com/repos/tranphihao2k3/tool-pc/releases/latest";
        private const string LatestDownloadFallback = "https://github.com/tranphihao2k3/tool-pc/releases/latest/download/LapTool.exe";

        private readonly object _lock = new object();
        private volatile bool _cancelFlag;
        private HttpWebRequest _activeReq;
        private Thread _worker;

        private DateTime _lastCheckUtc = DateTime.MinValue;
        private Dictionary<string, object> _cachedCheck;

        // Cached metadata from latest check
        private string _latestVersion = "";
        private string _releaseName = "";
        private string _releaseNotes = "";
        private string _releaseUrl = "https://github.com/tranphihao2k3/tool-pc/releases/latest";
        private string _downloadUrl = LatestDownloadFallback;
        private long _assetSizeBytes = 0;
        private string _publishedAt = "";
        private bool _hasUpdate = false;

        // Live download/apply progress
        private string _state = "idle"; // idle | downloading | verifying | applying | done | error
        private int _pct = 0;
        private double _dlMb = 0;
        private double _totMb = 0;
        private double _speedMBs = 0;
        private string _statusMsg = "";

        public static string GetCurrentVersionTag()
        {
            try
            {
                Version v = Assembly.GetExecutingAssembly().GetName().Version;
                if (v != null && (v.Major > 0 || v.Minor > 0 || v.Build > 0))
                    return string.Format("v{0}.{1}.{2}", v.Major, v.Minor, Math.Max(0, v.Build));
            }
            catch { }
            return "v1.2.21";
        }

        private static Version ParseSemVer(string tag)
        {
            if (string.IsNullOrWhiteSpace(tag)) return new Version(0, 0, 0);
            string s = tag.Trim().TrimStart('v', 'V');
            int dash = s.IndexOf('-');
            if (dash > 0) s = s.Substring(0, dash);
            string[] parts = s.Split('.');
            int maj = 0, min = 0, pat = 0;
            if (parts.Length > 0) int.TryParse(parts[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out maj);
            if (parts.Length > 1) int.TryParse(parts[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out min);
            if (parts.Length > 2) int.TryParse(parts[2], NumberStyles.Integer, CultureInfo.InvariantCulture, out pat);
            return new Version(Math.Max(0, maj), Math.Max(0, min), Math.Max(0, pat));
        }

        public Dictionary<string, object> GetStatus()
        {
            lock (_lock)
            {
                return new Dictionary<string, object>
                {
                    { "currentVersion", GetCurrentVersionTag() },
                    { "latestVersion", _latestVersion },
                    { "hasUpdate", _hasUpdate },
                    { "releaseName", _releaseName },
                    { "notes", _releaseNotes },
                    { "releaseUrl", _releaseUrl },
                    { "downloadUrl", _downloadUrl },
                    { "sizeMb", _assetSizeBytes > 0 ? Math.Round(_assetSizeBytes / 1048576.0, 2) : 0.0 },
                    { "publishedAt", _publishedAt },
                    { "checked", _lastCheckUtc != DateTime.MinValue },
                    { "state", _state },
                    { "pct", _pct },
                    { "dlMb", Math.Round(_dlMb, 2) },
                    { "totMb", Math.Round(_totMb, 2) },
                    { "speed", Math.Round(_speedMBs, 2) },
                    { "message", _statusMsg }
                };
            }
        }

        public Dictionary<string, object> CheckForUpdate(bool force)
        {
            lock (_lock)
            {
                // Cache 10 phut khi kiem tra tu dong, va chong spam 5 giay khi bam thu cong
                double ageSec = (DateTime.UtcNow - _lastCheckUtc).TotalSeconds;
                if (_cachedCheck != null && ((!force && ageSec < 600) || (force && ageSec < 5)))
                    return new Dictionary<string, object>(_cachedCheck);
            }

            string curTag = GetCurrentVersionTag();
            Version curVer = ParseSemVer(curTag);

            try
            {
                AppInstallerService.EnableModernTls();
                string json = null;
                for (int attempt = 0; attempt < 2; attempt++)
                {
                    try
                    {
                        var req = (HttpWebRequest)WebRequest.Create(LatestReleaseApi);
                        req.UserAgent = "LapTool-Updater/" + curTag;
                        req.Accept = "application/vnd.github+json";
                        req.Timeout = 10000;
                        req.ReadWriteTimeout = 10000;
                        if (attempt == 1) req.Proxy = null;

                        using (var resp = (HttpWebResponse)req.GetResponse())
                        using (var sr = new StreamReader(resp.GetResponseStream(), Encoding.UTF8))
                        {
                            json = sr.ReadToEnd();
                        }
                        break;
                    }
                    catch
                    {
                        if (attempt == 1) throw;
                    }
                }

                var jss = new JavaScriptSerializer { MaxJsonLength = int.MaxValue };
                var root = jss.DeserializeObject(json) as IDictionary<string, object>;
                if (root == null)
                    throw new InvalidOperationException("Phản hồi từ GitHub không hợp lệ.");

                string tagName = Str(root, "tag_name");
                string relName = Str(root, "name");
                string body = Str(root, "body");
                string htmlUrl = Str(root, "html_url");
                string pubAt = Str(root, "published_at");
                string dlUrl = LatestDownloadFallback;
                long sizeBytes = 0;

                object assetsObj;
                if (root.TryGetValue("assets", out assetsObj) && assetsObj is IEnumerable)
                {
                    foreach (object item in (IEnumerable)assetsObj)
                    {
                        var a = item as IDictionary<string, object>;
                        if (a == null) continue;
                        string nm = Str(a, "name");
                        if (string.Equals(nm, "LapTool.exe", StringComparison.OrdinalIgnoreCase) || nm.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
                        {
                            string u = Str(a, "browser_download_url");
                            if (!string.IsNullOrEmpty(u)) dlUrl = u;
                            object sz;
                            if (a.TryGetValue("size", out sz) && sz != null)
                            {
                                long tmp;
                                if (long.TryParse(Convert.ToString(sz, CultureInfo.InvariantCulture), out tmp))
                                    sizeBytes = tmp;
                            }
                            if (string.Equals(nm, "LapTool.exe", StringComparison.OrdinalIgnoreCase))
                                break;
                        }
                    }
                }

                Version latestVer = ParseSemVer(tagName);
                bool hasUpd = !string.IsNullOrEmpty(tagName) && latestVer > curVer;

                // Rut gon ghi chu phat hanh cho gon dep tren giao dien
                string shortNotes = CompactReleaseNotes(body);
                string formattedDate = pubAt;
                DateTime dt;
                if (!string.IsNullOrEmpty(pubAt) && DateTime.TryParse(pubAt, CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal, out dt))
                    formattedDate = dt.ToLocalTime().ToString("dd/MM/yyyy HH:mm");

                lock (_lock)
                {
                    _latestVersion = string.IsNullOrEmpty(tagName) ? curTag : tagName;
                    _releaseName = string.IsNullOrEmpty(relName) ? ("LapTool " + _latestVersion) : relName;
                    _releaseNotes = shortNotes;
                    _releaseUrl = string.IsNullOrEmpty(htmlUrl) ? "https://github.com/tranphihao2k3/tool-pc/releases/latest" : htmlUrl;
                    _downloadUrl = dlUrl;
                    _assetSizeBytes = sizeBytes;
                    _publishedAt = formattedDate;
                    _hasUpdate = hasUpd;
                    _lastCheckUtc = DateTime.UtcNow;

                    var res = GetStatus();
                    res["ok"] = true;
                    res["message"] = hasUpd
                        ? ("Đã có bản cập nhật mới " + _latestVersion + "!")
                        : ("Bạn đang dùng phiên bản mới nhất (" + curTag + ").");
                    _cachedCheck = new Dictionary<string, object>(res);
                    return res;
                }
            }
            catch (WebException wex)
            {
                string msg = "Không thể kết nối GitHub để kiểm tra cập nhật.";
                var hr = wex.Response as HttpWebResponse;
                if (hr != null && (int)hr.StatusCode == 403)
                    msg = "GitHub tạm giới hạn tốc độ kiểm tra (60 lượt/giờ). Vui lòng thử lại sau ít phút.";
                else if (!string.IsNullOrEmpty(wex.Message))
                    msg = "Lỗi kiểm tra cập nhật: " + wex.Message;

                var errRes = GetStatus();
                errRes["ok"] = false;
                errRes["message"] = msg;
                return errRes;
            }
            catch (Exception ex)
            {
                var errRes = GetStatus();
                errRes["ok"] = false;
                errRes["message"] = "Lỗi kiểm tra cập nhật: " + ex.Message;
                return errRes;
            }
        }

        public Dictionary<string, object> StartUpdate(Action exitAppCallback)
        {
            lock (_lock)
            {
                if (_state == "downloading" || _state == "verifying" || _state == "applying")
                    return new Dictionary<string, object> { { "ok", false }, { "message", "Đang tải bản cập nhật, vui lòng đợi…" } };

                _cancelFlag = false;
                _state = "downloading";
                _pct = 0;
                _dlMb = 0;
                _totMb = _assetSizeBytes > 0 ? (_assetSizeBytes / 1048576.0) : 0;
                _speedMBs = 0;
                _statusMsg = "Đang chuẩn bị tải bản mới…";
            }

            _worker = new Thread(() => DownloadAndApplyWorker(exitAppCallback))
            {
                IsBackground = true,
                Name = "LapTool_SelfUpdater"
            };
            _worker.Start();

            return new Dictionary<string, object> { { "ok", true }, { "message", "Bắt đầu tải bản cập nhật mới…" } };
        }

        private void DownloadAndApplyWorker(Action exitAppCallback)
        {
            string dlUrl;
            string latestVer;
            lock (_lock)
            {
                dlUrl = _downloadUrl;
                latestVer = _latestVersion;
            }

            if (string.IsNullOrEmpty(latestVer))
            {
                var chk = CheckForUpdate(true);
                lock (_lock)
                {
                    dlUrl = _downloadUrl;
                    latestVer = _latestVersion;
                }
                if (chk.ContainsKey("ok") && !Convert.ToBoolean(chk["ok"]))
                {
                    SetError(Convert.ToString(chk["message"] ?? "Không lấy được thông tin bản cập nhật."));
                    return;
                }
            }

            string currentExe = "";
            try { currentExe = Process.GetCurrentProcess().MainModule.FileName; }
            catch { currentExe = Assembly.GetExecutingAssembly().Location; }

            if (string.IsNullOrEmpty(currentExe) || !File.Exists(currentExe))
            {
                SetError("Không xác định được đường dẫn tệp LapTool.exe hiện tại.");
                return;
            }

            string exeDir = Path.GetDirectoryName(currentExe) ?? AppDomain.CurrentDomain.BaseDirectory;
            string stagedPath = Path.Combine(exeDir, Path.GetFileName(currentExe) + ".new");
            bool inPlaceReplace = true;

            // Kiem tra quyen ghi tai thu muc hien tai (phong truong hop USB khoa ghi / Program Files khong co quyen Admin)
            if (!CanWriteToDirectory(exeDir))
            {
                string desk = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
                if (!string.IsNullOrEmpty(desk) && Directory.Exists(desk) && CanWriteToDirectory(desk))
                {
                    inPlaceReplace = false;
                    string tagSafe = string.IsNullOrEmpty(latestVer) ? "latest" : latestVer;
                    stagedPath = Path.Combine(desk, "LapTool_" + tagSafe + ".exe");
                }
                else
                {
                    SetError("Thư mục hiện tại đang bị khóa quyền ghi (" + exeDir + "). Hãy chạy bằng quyền Administrator hoặc chép ra thư mục khác.");
                    return;
                }
            }

            try
            {
                if (File.Exists(stagedPath)) File.Delete(stagedPath);
                AppInstallerService.EnableModernTls();

                lock (_lock) { _statusMsg = "Đang tải LapTool " + latestVer + " từ GitHub…"; }

                long readTotal = 0;
                long contentLen = 0;
                for (int attempt = 0; attempt < 2; attempt++)
                {
                    try
                    {
                        if (File.Exists(stagedPath)) File.Delete(stagedPath);
                        readTotal = 0;
                        var req = (HttpWebRequest)WebRequest.Create(dlUrl);
                        req.UserAgent = "LapTool-Updater/" + GetCurrentVersionTag();
                        req.AllowAutoRedirect = true;
                        req.Timeout = 25000;
                        req.ReadWriteTimeout = 45000;
                        if (attempt == 1) req.Proxy = null;
                        _activeReq = req;

                        using (var resp = (HttpWebResponse)req.GetResponse())
                        {
                            string ct = (resp.ContentType ?? "").ToLowerInvariant();
                            if (ct.Contains("text/html"))
                                throw new InvalidOperationException("Link tải trả về trang HTML thay vì tệp .exe.");

                            contentLen = resp.ContentLength;
                            using (var netStream = resp.GetResponseStream())
                            using (var fs = File.Create(stagedPath))
                            {
                                byte[] buf = new byte[65536];
                                var sw = Stopwatch.StartNew();
                                int r;
                                while ((r = netStream.Read(buf, 0, buf.Length)) > 0)
                                {
                                    if (_cancelFlag)
                                    {
                                        try { req.Abort(); } catch { }
                                        throw new OperationCanceledException("Đã hủy tải cập nhật.");
                                    }
                                    fs.Write(buf, 0, r);
                                    readTotal += r;
                                    double sec = Math.Max(0.1, sw.Elapsed.TotalSeconds);
                                    lock (_lock)
                                    {
                                        _dlMb = readTotal / 1048576.0;
                                        _totMb = contentLen > 0 ? (contentLen / 1048576.0) : _totMb;
                                        _speedMBs = (readTotal / 1048576.0) / sec;
                                        _pct = contentLen > 0 ? Math.Min(98, (int)(readTotal * 100L / contentLen)) : 50;
                                    }
                                }
                            }
                        }
                        break;
                    }
                    catch (OperationCanceledException) { throw; }
                    catch
                    {
                        if (attempt == 1) throw;
                    }
                }
                _activeReq = null;

                // Xac thuc tep .exe tai ve (>= 2 MB va dung header PE "MZ")
                lock (_lock)
                {
                    _state = "verifying";
                    _pct = 99;
                    _statusMsg = "Đang xác thực tệp LapTool.exe mới…";
                }

                if (readTotal < 2L * 1024L * 1024L || (contentLen > 0 && readTotal != contentLen))
                    throw new InvalidOperationException("Tệp tải về không đầy đủ (" + Math.Round(readTotal / 1048576.0, 2) + " MB).");

                byte[] hdr = new byte[2];
                using (var fsChk = File.OpenRead(stagedPath))
                {
                    if (fsChk.Read(hdr, 0, 2) < 2 || hdr[0] != 0x4D || hdr[1] != 0x5A)
                        throw new InvalidOperationException("Tệp tải về không phải định dạng thực thi Windows (.exe).");
                }

                lock (_lock)
                {
                    _state = "applying";
                    _pct = 100;
                    _statusMsg = inPlaceReplace
                        ? ("Tải xong " + latestVer + "! Đang tự thay thế & khởi động lại LapTool…")
                        : ("Thư mục cũ chỉ đọc — đã lưu bản mới tại Desktop & đang mở " + Path.GetFileName(stagedPath) + "…");
                }

                if (inPlaceReplace)
                {
                    LaunchPowerShellSelfSwap(Process.GetCurrentProcess().Id, currentExe, stagedPath);
                }
                else
                {
                    Process.Start(new ProcessStartInfo(stagedPath) { UseShellExecute = true });
                }

                // Cho giao dien WebView2 kip nhan trang thai 100% truoc khi dong app cu
                Thread.Sleep(550);
                if (exitAppCallback != null) exitAppCallback();
            }
            catch (Exception ex)
            {
                _activeReq = null;
                try { if (inPlaceReplace && File.Exists(stagedPath)) File.Delete(stagedPath); } catch { }
                SetError("Cập nhật thất bại: " + ex.Message);
            }
        }

        private static void LaunchPowerShellSelfSwap(int oldPid, string currentExe, string stagedExe)
        {
            string curEsc = currentExe.Replace("'", "''");
            string newEsc = stagedExe.Replace("'", "''");
            string script = string.Format(
                "$oldPid = {0}; " +
                "$cur = '{1}'; " +
                "$new = '{2}'; " +
                "for ($i = 0; $i -lt 40; $i++) {{ if (-not (Get-Process -Id $oldPid -ErrorAction SilentlyContinue)) {{ break }}; Start-Sleep -Milliseconds 300 }}; " +
                "$ok = $false; " +
                "for ($j = 0; $j -lt 20; $j++) {{ try {{ Move-Item -LiteralPath $new -Destination $cur -Force -ErrorAction Stop; $ok = $true; break }} catch {{ Start-Sleep -Milliseconds 400 }} }}; " +
                "if ($ok) {{ Start-Process -FilePath $cur }} elseif (Test-Path -LiteralPath $new) {{ Start-Process -FilePath $new }}",
                oldPid, curEsc, newEsc);

            string encoded = Convert.ToBase64String(Encoding.Unicode.GetBytes(script));
            var psi = new ProcessStartInfo
            {
                FileName = "powershell.exe",
                Arguments = "-NoProfile -ExecutionPolicy Bypass -WindowStyle Hidden -EncodedCommand " + encoded,
                UseShellExecute = false,
                CreateNoWindow = true
            };
            Process.Start(psi);
        }

        private static bool CanWriteToDirectory(string dir)
        {
            try
            {
                string probe = Path.Combine(dir, ".laptool_upd_probe_" + Guid.NewGuid().ToString("N").Substring(0, 6));
                File.WriteAllText(probe, "ok");
                File.Delete(probe);
                return true;
            }
            catch { return false; }
        }

        private void SetError(string msg)
        {
            lock (_lock)
            {
                _state = "error";
                _statusMsg = msg;
            }
        }

        private static string Str(IDictionary<string, object> d, string key)
        {
            object v;
            if (d == null || !d.TryGetValue(key, out v) || v == null) return "";
            return Convert.ToString(v).Trim();
        }

        private static string CompactReleaseNotes(string body)
        {
            if (string.IsNullOrWhiteSpace(body)) return "";
            var lines = body.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries);
            var outLines = new List<string>();
            foreach (var raw in lines)
            {
                string ln = raw.Trim();
                if (ln.StartsWith("```") || ln.StartsWith("irm ") || ln.StartsWith("### ⚡ Chạy nhanh")) break;
                if (ln.StartsWith("## ")) continue;
                ln = ln.Replace("**", "").Replace("`", "");
                if (ln.Length > 0) outLines.Add(ln);
                if (outLines.Count >= 6) break;
            }
            return string.Join("\n", outLines);
        }

        public void Dispose()
        {
            _cancelFlag = true;
            try { if (_activeReq != null) _activeReq.Abort(); } catch { }
        }
    }
}
