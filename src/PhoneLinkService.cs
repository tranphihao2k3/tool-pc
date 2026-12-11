using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text;
using System.Threading;

namespace LapDoctor
{
    public class PhoneLinkService : IDisposable
    {
        private HttpListener _listener;
        private Thread _thread;
        private volatile bool _running;
        private int _port = 18090;
        private string _localIp = "127.0.0.1";
        private readonly string _transferDir;

        public PhoneLinkService()
        {
            _transferDir = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "transfers");
        }

        public bool IsRunning { get { return _running; } }
        public string ShareUrl { get { return "http://" + _localIp + ":" + _port + "/"; } }
        public string TransferDir { get { return _transferDir; } }

        public Dictionary<string, object> GetStatus()
        {
            Directory.CreateDirectory(_transferDir);
            var files = new List<Dictionary<string, object>>();
            try
            {
                var fis = Directory.GetFiles(_transferDir).Select(f => new FileInfo(f)).OrderByDescending(f => f.LastWriteTime).Take(30);
                foreach (var fi in fis)
                {
                    files.Add(new Dictionary<string, object>
                    {
                        { "name", fi.Name },
                        { "sizeMb", Math.Round(fi.Length / 1048576.0, 2) },
                        { "date", fi.LastWriteTime.ToString("dd/MM HH:mm") }
                    });
                }
            }
            catch { }

            string scrcpyPath = FindScrcpy();
            string airplayPath = FindAirPlayReceiver();
            return new Dictionary<string, object>
            {
                { "ok", true },
                { "running", _running },
                { "url", _running ? ShareUrl : "" },
                { "ip", _localIp },
                { "port", _port },
                { "transferDir", _transferDir },
                { "files", files },
                { "scrcpyPath", scrcpyPath },
                { "airplayPath", airplayPath }
            };
        }

        public Dictionary<string, object> StartServer()
        {
            if (_running) return GetStatus();
            Directory.CreateDirectory(_transferDir);
            _localIp = DetectLanIpv4();

            // Try binding on 0.0.0.0 (requires Admin or URLACL), fallback to specific LAN IP
            int[] ports = new[] { 18090, 18091, 18092, 18095 };
            foreach (int p in ports)
            {
                try
                {
                    var hl = new HttpListener();
                    hl.Prefixes.Add("http://+:" + p + "/");
                    hl.Start();
                    _listener = hl;
                    _port = p;
                    break;
                }
                catch
                {
                    try
                    {
                        var hl2 = new HttpListener();
                        hl2.Prefixes.Add("http://" + _localIp + ":" + p + "/");
                        hl2.Start();
                        _listener = hl2;
                        _port = p;
                        break;
                    }
                    catch { }
                }
            }

            if (_listener == null)
                return new Dictionary<string, object> { { "ok", false }, { "message", "Không mở được cổng LAN (hãy chạy LapTool bằng quyền Admin để mở cổng chia sẻ cho điện thoại)." } };

            // Allow port through Windows Firewall silently if Admin
            try
            {
                var psi = new ProcessStartInfo("netsh.exe", string.Format("advfirewall firewall add rule name=\"LapTool_PhoneLink_{0}\" dir=in action=allow protocol=TCP localport={0}", _port))
                { UseShellExecute = false, CreateNoWindow = true };
                using (var pr = Process.Start(psi)) { if (pr != null) pr.WaitForExit(2000); }
            }
            catch { }

            _running = true;
            _thread = new Thread(ListenLoop) { IsBackground = true, Name = "LapTool_PhoneLink" };
            _thread.Start();
            return GetStatus();
        }

        public Dictionary<string, object> StopServer()
        {
            _running = false;
            try { if (_listener != null) { _listener.Stop(); _listener.Close(); _listener = null; } } catch { }
            return GetStatus();
        }

        private void ListenLoop()
        {
            while (_running && _listener != null && _listener.IsListening)
            {
                try
                {
                    var ctx = _listener.GetContext();
                    ThreadPool.QueueUserWorkItem(_ => HandleRequest(ctx));
                }
                catch { break; }
            }
        }

        private void HandleRequest(HttpListenerContext ctx)
        {
            try
            {
                string path = ctx.Request.Url.AbsolutePath ?? "/";
                string method = ctx.Request.HttpMethod;

                if (path == "/" || path == "/index.html")
                {
                    SendText(ctx.Response, 200, "text/html; charset=utf-8", BuildMobileWebUi());
                    return;
                }
                if (path == "/api/files")
                {
                    var files = Directory.GetFiles(_transferDir).Select(f => new FileInfo(f)).OrderByDescending(f => f.LastWriteTime).Take(40)
                        .Select(fi => new Dictionary<string, object> { { "name", fi.Name }, { "sizeMb", Math.Round(fi.Length / 1048576.0, 2) } }).ToList();
                    SendText(ctx.Response, 200, "application/json; charset=utf-8", JsonLite.Serialize(new Dictionary<string, object> { { "ok", true }, { "files", files } }));
                    return;
                }
                if (path == "/api/clip" && method == "GET")
                {
                    string txt = ReadClipboardSta();
                    SendText(ctx.Response, 200, "application/json; charset=utf-8", JsonLite.Serialize(new Dictionary<string, object> { { "ok", true }, { "text", txt } }));
                    return;
                }
                if (path == "/api/clip" && method == "POST")
                {
                    string body;
                    using (var sr = new StreamReader(ctx.Request.InputStream, Encoding.UTF8)) body = sr.ReadToEnd();
                    WriteClipboardSta(body ?? "");
                    SendText(ctx.Response, 200, "application/json; charset=utf-8", "{\"ok\":true}");
                    return;
                }
                if (path == "/api/upload" && method == "POST")
                {
                    string rawName = ctx.Request.QueryString["name"] ?? ("phone_" + DateTime.Now.ToString("HHmmss") + ".bin");
                    string safeName = string.Concat(Uri.UnescapeDataString(rawName).Split(Path.GetInvalidFileNameChars())).Trim();
                    if (string.IsNullOrEmpty(safeName)) safeName = "upload_" + DateTime.Now.ToString("HHmmss") + ".bin";
                    string dest = Path.Combine(_transferDir, safeName);
                    using (var fs = new FileStream(dest, FileMode.Create, FileAccess.Write))
                        ctx.Request.InputStream.CopyTo(fs);
                    SendText(ctx.Response, 200, "application/json; charset=utf-8", JsonLite.Serialize(new Dictionary<string, object> { { "ok", true }, { "name", safeName } }));
                    return;
                }
                if (path.StartsWith("/download/"))
                {
                    string fn = Uri.UnescapeDataString(path.Substring("/download/".Length));
                    string safe = Path.GetFileName(fn);
                    string full = Path.Combine(_transferDir, safe);
                    if (File.Exists(full))
                    {
                        ctx.Response.StatusCode = 200;
                        ctx.Response.ContentType = "application/octet-stream";
                        ctx.Response.AddHeader("Content-Disposition", "attachment; filename=\"" + safe + "\"");
                        byte[] data = File.ReadAllBytes(full);
                        ctx.Response.ContentLength64 = data.Length;
                        ctx.Response.OutputStream.Write(data, 0, data.Length);
                        ctx.Response.OutputStream.Close();
                        return;
                    }
                }
                SendText(ctx.Response, 404, "text/plain; charset=utf-8", "Not found");
            }
            catch
            {
                try { ctx.Response.Abort(); } catch { }
            }
        }

        private static void SendText(HttpListenerResponse resp, int code, string ct, string text)
        {
            byte[] buf = Encoding.UTF8.GetBytes(text);
            resp.StatusCode = code;
            resp.ContentType = ct;
            resp.ContentLength64 = buf.Length;
            resp.OutputStream.Write(buf, 0, buf.Length);
            resp.OutputStream.Close();
        }

        private static string ReadClipboardSta()
        {
            string res = "";
            var t = new Thread(() => { try { if (System.Windows.Forms.Clipboard.ContainsText()) res = System.Windows.Forms.Clipboard.GetText(); } catch { } });
            t.SetApartmentState(ApartmentState.STA); t.Start(); t.Join(1500);
            return res;
        }

        private static void WriteClipboardSta(string text)
        {
            var t = new Thread(() => { try { if (!string.IsNullOrEmpty(text)) System.Windows.Forms.Clipboard.SetText(text); } catch { } });
            t.SetApartmentState(ApartmentState.STA); t.Start(); t.Join(1500);
        }

        private static string DetectLanIpv4()
        {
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
                            if (!ip.StartsWith("169.254.")) return ip;
                        }
                    }
                }
            }
            catch { }
            return "127.0.0.1";
        }

        public static string FindScrcpy()
        {
            string baseDir = AppDomain.CurrentDomain.BaseDirectory;
            string localApp = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            string[] cands = new[]
            {
                Path.Combine(baseDir, @"tools\scrcpy\scrcpy.exe"),
                Path.Combine(baseDir, @"scrcpy\scrcpy.exe"),
                Path.Combine(localApp, @"Microsoft\WinGet\Links\scrcpy.exe"),
                @"C:\scrcpy\scrcpy.exe"
            };
            foreach (var c in cands) if (File.Exists(c)) return c;

            // Search Winget Packages folders (Genymobile.scrcpy_*\scrcpy-win64-*\scrcpy.exe)
            string[] wingetRoots = new[]
            {
                Path.Combine(localApp, @"Microsoft\WinGet\Packages"),
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), @"WinGet\Packages")
            };
            foreach (var wr in wingetRoots)
            {
                try
                {
                    if (!Directory.Exists(wr)) continue;
                    foreach (var pkgDir in Directory.GetDirectories(wr, "*scrcpy*"))
                    {
                        string direct = Path.Combine(pkgDir, "scrcpy.exe");
                        if (File.Exists(direct)) return direct;
                        foreach (var sub in Directory.GetDirectories(pkgDir))
                        {
                            string nested = Path.Combine(sub, "scrcpy.exe");
                            if (File.Exists(nested)) return nested;
                        }
                    }
                }
                catch { }
            }

            try
            {
                var psi = new ProcessStartInfo("where.exe", "scrcpy") { UseShellExecute = false, RedirectStandardOutput = true, CreateNoWindow = true };
                using (var p = Process.Start(psi))
                {
                    if (p != null)
                    {
                        string o = p.StandardOutput.ReadToEnd().Trim();
                        p.WaitForExit(1500);
                        if (!string.IsNullOrEmpty(o))
                        {
                            string first = o.Split('\r', '\n')[0].Trim();
                            if (File.Exists(first)) return first;
                        }
                    }
                }
            }
            catch { }
            return "";
        }

        public static string FindAirPlayReceiver()
        {
            string baseDir = AppDomain.CurrentDomain.BaseDirectory;
            string localApp = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            string pf = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
            string pf86 = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86);

            string[] cands = new[]
            {
                Path.Combine(pf, @"uxplay-windows\uxplay-windows.exe"),
                Path.Combine(pf86, @"uxplay-windows\uxplay-windows.exe"),
                Path.Combine(localApp, @"Programs\uxplay-windows\uxplay-windows.exe"),
                Path.Combine(baseDir, @"tools\uxplay\uxplay-windows.exe"),
                Path.Combine(baseDir, @"tools\uxplay\uxplay.exe"),
                Path.Combine(localApp, @"Microsoft\WinGet\Links\uxplay.exe"),
                Path.Combine(pf, @"UxPlay\uxplay.exe"),
                Path.Combine(pf86, @"LetsView\LetsView.exe"),
                Path.Combine(pf, @"LetsView\LetsView.exe"),
                Path.Combine(localApp, @"Programs\LetsView\LetsView.exe")
            };
            foreach (var c in cands) if (File.Exists(c)) return c;

            string[] wingetRoots = new[]
            {
                Path.Combine(localApp, @"Microsoft\WinGet\Packages"),
                Path.Combine(pf, @"WinGet\Packages")
            };
            foreach (var wr in wingetRoots)
            {
                try
                {
                    if (!Directory.Exists(wr)) continue;
                    foreach (var pkgDir in Directory.GetDirectories(wr, "*uxplay*"))
                    {
                        string direct = Path.Combine(pkgDir, "uxplay.exe");
                        if (File.Exists(direct)) return direct;
                        foreach (var sub in Directory.GetDirectories(pkgDir))
                        {
                            string nested = Path.Combine(sub, "uxplay.exe");
                            if (File.Exists(nested)) return nested;
                            string binNested = Path.Combine(sub, @"bin\uxplay.exe");
                            if (File.Exists(binNested)) return binNested;
                        }
                    }
                }
                catch { }
            }

            try
            {
                var psi = new ProcessStartInfo("where.exe", "uxplay") { UseShellExecute = false, RedirectStandardOutput = true, CreateNoWindow = true };
                using (var p = Process.Start(psi))
                {
                    if (p != null)
                    {
                        string o = p.StandardOutput.ReadToEnd().Trim();
                        p.WaitForExit(1500);
                        if (!string.IsNullOrEmpty(o))
                        {
                            string first = o.Split('\r', '\n')[0].Trim();
                            if (File.Exists(first)) return first;
                        }
                    }
                }
            }
            catch { }
            return "";
        }

        public static Dictionary<string, object> LaunchAirPlay()
        {
            string exe = FindAirPlayReceiver();
            if (string.IsNullOrEmpty(exe))
            {
                try
                {
                    Process.Start(new ProcessStartInfo("cmd.exe", "/k winget install --id leapbtw.uxplay --exact --accept-package-agreements --accept-source-agreements") { UseShellExecute = true });
                    return new Dictionary<string, object> { { "ok", true }, { "message", "Chưa có AirPlay Receiver — đã mở Winget cài đặt UxPlay (miễn phí, mã nguồn mở). Cài xong bấm lại để chiếu iPhone!" } };
                }
                catch (Exception ex)
                {
                    return new Dictionary<string, object> { { "ok", false }, { "message", "Lỗi cài đặt UxPlay: " + ex.Message } };
                }
            }

            try
            {
                string fn = Path.GetFileName(exe);
                if (fn.Equals("uxplay.exe", StringComparison.OrdinalIgnoreCase))
                {
                    Process.Start(new ProcessStartInfo(exe, "-n \"LapTool AirPlay\" -fps 60")
                    {
                        WorkingDirectory = Path.GetDirectoryName(exe) ?? "",
                        UseShellExecute = true
                    });
                    return new Dictionary<string, object> { { "ok", true }, { "message", "Đã bật bộ thu AirPlay \"LapTool AirPlay\" (60 FPS)! Trên iPhone mở Trung tâm điều khiển → Phản chiếu màn hình." } };
                }
                Process.Start(new ProcessStartInfo(exe) { WorkingDirectory = Path.GetDirectoryName(exe) ?? "", UseShellExecute = true });
                return new Dictionary<string, object> { { "ok", true }, { "message", "Đã mở bộ thu AirPlay (" + fn + ")! Trên iPhone mở Trung tâm điều khiển → Phản chiếu màn hình để kết nối." } };
            }
            catch (Exception ex)
            {
                return new Dictionary<string, object> { { "ok", false }, { "message", "Lỗi khởi chạy AirPlay: " + ex.Message } };
            }
        }

        public static Dictionary<string, object> LaunchScrcpy(bool wireless, string phoneIp)
        {
            string exe = FindScrcpy();
            if (string.IsNullOrEmpty(exe))
            {
                try
                {
                    Process.Start(new ProcessStartInfo("cmd.exe", "/k winget install --id Genymobile.scrcpy --exact --accept-package-agreements --accept-source-agreements") { UseShellExecute = true });
                    return new Dictionary<string, object> { { "ok", true }, { "message", "Chưa có Scrcpy — đã mở cửa sổ tự động cài Genymobile.scrcpy qua Winget!" } };
                }
                catch (Exception ex)
                {
                    return new Dictionary<string, object> { { "ok", false }, { "message", "Không tìm thấy scrcpy.exe: " + ex.Message } };
                }
            }

            try
            {
                string args = "--max-fps=60 --stay-awake --window-title=\"LapTool Android 60 FPS\"";
                if (wireless && !string.IsNullOrWhiteSpace(phoneIp))
                {
                    string adb = Path.Combine(Path.GetDirectoryName(exe) ?? "", "adb.exe");
                    if (!File.Exists(adb)) adb = "adb.exe";
                    string target = phoneIp.Contains(":") ? phoneIp.Trim() : (phoneIp.Trim() + ":5555");
                    try
                    {
                        var pAdb = Process.Start(new ProcessStartInfo(adb, "connect " + target) { UseShellExecute = false, CreateNoWindow = true });
                        if (pAdb != null) pAdb.WaitForExit(4000);
                    }
                    catch { }
                    args += " --serial=" + target;
                }
                Process.Start(new ProcessStartInfo(exe, args) { WorkingDirectory = Path.GetDirectoryName(exe) ?? "", UseShellExecute = false, CreateNoWindow = true });
                return new Dictionary<string, object> { { "ok", true }, { "message", "Đã khởi chạy chiếu màn hình Android 60 FPS (Scrcpy)!" } };
            }
            catch (Exception ex)
            {
                return new Dictionary<string, object> { { "ok", false }, { "message", "Lỗi chạy Scrcpy: " + ex.Message } };
            }
        }

        private static string BuildMobileWebUi()
        {
            return @"<!DOCTYPE html><html lang='vi'><head><meta charset='utf-8'><meta name='viewport' content='width=device-width,initial-scale=1'>
<title>LapTool · Chia sẻ File &amp; Clipboard</title>
<style>
body{margin:0;background:#0b1117;color:#e6edf5;font-family:system-ui,-apple-system,sans-serif;padding:16px}
.box{max-width:520px;margin:0 auto;display:flex;flex-direction:column;gap:14px}
.card{background:#121a23;border:1px solid #223143;border-radius:14px;padding:16px}
h2{margin:0 0 8px;font-size:17px;color:#4da3ff}
.btn{display:inline-block;padding:10px 14px;border-radius:10px;border:0;background:#4da3ff;color:#04101d;font-weight:700;font-size:14px;cursor:pointer}
.btn.g{background:#3ecf8e}
textarea{width:100%;box-sizing:border-box;background:#0b1117;color:#fff;border:1px solid #223143;border-radius:10px;padding:10px;font-size:14px;margin-bottom:8px}
.row{display:flex;gap:8px;flex-wrap:wrap;align-items:center}
.li{display:flex;justify-content:space-between;align-items:center;padding:8px 0;border-bottom:1px solid #223143;gap:8px}
.li a{color:#3ecf8e;text-decoration:none;font-weight:600}
</style></head><body><div class='box'>
<div class='card'><h2>📱 LapTool · Gửi File lên Máy tính</h2>
<input type='file' id='f' multiple style='margin-bottom:10px;width:100%'>
<button class='btn' onclick='up()'>⬆ Gửi File ngay</button>
<div id='st' style='margin-top:8px;font-size:13px;color:#8a9aac'></div></div>

<div class='card'><h2>📋 Đồng bộ Clipboard 2 chiều</h2>
<textarea id='clip' rows='3' placeholder='Nhập hoặc dán chữ để gửi sang máy tính…'></textarea>
<div class='row'><button class='btn' onclick='sendClip()'>Gửi sang PC</button><button class='btn g' onclick='getClip()'>Lấy từ PC</button></div></div>

<div class='card'><h2>📂 File trên Máy tính (transfers)</h2><div id='fl'>Đang tải…</div></div>
</div><script>
async function up(){
  const fs=document.getElementById('f').files; if(!fs.length) return;
  const st=document.getElementById('st');
  for(let i=0;i<fs.length;i++){
    st.textContent='Đang gửi '+fs[i].name+'…';
    await fetch('/api/upload?name='+encodeURIComponent(fs[i].name),{method:'POST',body:fs[i]});
  }
  st.textContent='✔ Đã gửi xong '+fs.length+' file!'; loadFiles();
}
async function sendClip(){
  await fetch('/api/clip',{method:'POST',body:document.getElementById('clip').value});
  alert('Đã gửi vào Clipboard máy tính (bấm Ctrl+V trên PC)!');
}
async function getClip(){
  const r=await (await fetch('/api/clip')).json();
  document.getElementById('clip').value=r.text||'';
  try{await navigator.clipboard.writeText(r.text||'');}catch(e){}
}
async function loadFiles(){
  const r=await (await fetch('/api/files')).json();
  document.getElementById('fl').innerHTML=(r.files||[]).map(x=>`<div class='li'><span>${x.name} (${x.sizeMb} MB)</span><a href='/download/${encodeURIComponent(x.name)}'>⬇ Tải</a></div>`).join('')||'Chưa có file nào.';
}
loadFiles();
</script></body></html>";
        }

        public void Dispose()
        {
            StopServer();
        }
    }
}
