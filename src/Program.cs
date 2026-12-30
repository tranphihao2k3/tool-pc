using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Net;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Text;
using System.Threading;
using System.Windows.Forms;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;

[assembly: AssemblyTitle("LapLapCanTho.store — Bộ Công Cụ Kiểm Tra & Tối Ưu Laptop / PC")]
[assembly: AssemblyDescription("Cong cu kiem tra thong so, test phan cung, stress test & toi uu Laptop/PC Portable - Tran Phi Hao")]
[assembly: AssemblyCompany("LapLapCanTho.store - Tran Phi Hao")]
[assembly: AssemblyProduct("LapLapCanTho.store")]
[assembly: AssemblyVersion("1.2.38.0")]
[assembly: AssemblyFileVersion("1.2.38.0")]

namespace LapDoctor
{
    internal static class Program
    {
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern bool SetDllDirectory(string lpPathName);

        [DllImport("user32.dll")]
        private static extern bool SetProcessDPIAware();

        [DllImport("dwmapi.dll")]
        private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int attrValue, int attrSize);

        [DllImport("shell32.dll")]
        internal static extern void SHChangeNotify(int wEventId, uint uFlags, IntPtr dwItem1, IntPtr dwItem2);

        private static string _tempNativeDir;

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool AttachConsole(int dwProcessId);

        [STAThread]
        private static int Main(string[] args)
        {
            // 1. Hook AssemblyResolve BEFORE touching any type from embedded DLLs!
            AppDomain.CurrentDomain.AssemblyResolve += OnResolveEmbeddedAssembly;
            if(args!=null && args.Length==1 && args[0]=="--finish-windows")return FreshSetup.Finish();
            PrepareNativeWebView2Loader();

            // CLI modes from DiskHealth engine: --disk-health, --disk-compare, --disk-calibrate <dir> [--strict]
            if (args != null && args.Length > 0)
            {
                string a0 = args[0] ?? "";
                if (string.Equals(a0, "--disk-health", StringComparison.OrdinalIgnoreCase)
                    || string.Equals(a0, "--disk-compare", StringComparison.OrdinalIgnoreCase)
                    || string.Equals(a0, "--disk-calibrate", StringComparison.OrdinalIgnoreCase)
                    || string.Equals(a0, "--specs-disks", StringComparison.OrdinalIgnoreCase))
                {
                    try { AttachConsole(-1); } catch { }
                    try { Console.OutputEncoding = Encoding.UTF8; } catch { }
                    string quirkErr = DiskHealthLib.QuirkTable.LoadOverrides(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "quirks.json"));
                    if (quirkErr != null) { try { Console.Error.WriteLine(quirkErr); } catch { } }

                    if (string.Equals(a0, "--specs-disks", StringComparison.OrdinalIgnoreCase))
                    {
                        using (var hw = new HardwareService())
                        {
                            for (int i = 0; i < 40; i++)
                            {
                                var sp = hw.GetSpecsSnapshot(false);
                                var rdy = sp.ContainsKey("ready") ? sp["ready"] as Dictionary<string, object> : null;
                                if (rdy != null && rdy.ContainsKey("disks") && Convert.ToBoolean(rdy["disks"]))
                                {
                                    Console.WriteLine(JsonLite.Serialize(sp["disks"]));
                                    return 0;
                                }
                                Thread.Sleep(250);
                            }
                        }
                        return 1;
                    }

                    if (string.Equals(a0, "--disk-calibrate", StringComparison.OrdinalIgnoreCase) && args.Length >= 2)
                    {
                        bool strictCal = args.Length > 2 && string.Equals(args[2], "--strict", StringComparison.OrdinalIgnoreCase);
                        Console.WriteLine(DiskHealthLib.Smartctl.Calibrate(args[1], strictCal));
                        return 0;
                    }
                    if (string.Equals(a0, "--disk-compare", StringComparison.OrdinalIgnoreCase))
                    {
                        foreach (var d in DiskHealthLib.DriveDetector.Enumerate())
                            Console.WriteLine(DiskHealthLib.Smartctl.CompareLive(d));
                        return 0;
                    }
                    bool strictRead = args.Length > 1 && string.Equals(args[1], "--strict", StringComparison.OrdinalIgnoreCase);
                    Console.WriteLine(DiskHealthLib.DiskService.ToJson(DiskHealthLib.DiskService.ReadAll(strictRead)));
                    return 0;
                }
            }

            try { SetProcessDPIAware(); } catch { }

            // Optional automatic UAC elevation on first double-click unless --no-elevate or --smoke-test is passed
            bool noElevate = false;
            bool smokeTest = false;
            bool lunarOnly = false;
            if (args != null)
            {
                foreach (var a in args)
                {
                    if (string.Equals(a, "--no-elevate", StringComparison.OrdinalIgnoreCase)) noElevate = true;
                    if (string.Equals(a, "--smoke-test", StringComparison.OrdinalIgnoreCase)) { smokeTest = true; noElevate = true; }
                    if (string.Equals(a, "--lunar", StringComparison.OrdinalIgnoreCase)) { lunarOnly = true; noElevate = true; }
                }
            }

            if (lunarOnly)
            {
                Application.EnableVisualStyles();
                Application.SetCompatibleTextRenderingDefault(false);
                Application.Run(new LunarCalendarWidgetForm());
                return 0;
            }

            if (!noElevate && !IsCurrentlyAdmin())
            {
                // Try elevating seamlessly; if user declines UAC on a locked customer PC, continue in standard user mode!
                try
                {
                    var psi = new ProcessStartInfo
                    {
                        FileName = Application.ExecutablePath,
                        Arguments = "--no-elevate",
                        Verb = "runas",
                        UseShellExecute = true
                    };
                    Process.Start(psi);
                    return 0;
                }
                catch
                {
                    // User clicked No on UAC or UAC blocked — run gracefully in portable standard-user mode!
                }
            }

            return RunApplication(smokeTest);
        }

        private static bool IsCurrentlyAdmin()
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

        private static void PrepareNativeWebView2Loader()
        {
            try
            {
                _tempNativeDir = Path.Combine(Path.GetTempPath(), "LapDoctor_Runtime_" + (IntPtr.Size == 8 ? "x64" : "x86"));
                Directory.CreateDirectory(_tempNativeDir);
                string resName = IntPtr.Size == 8 ? "WebView2Loader_x64.dll" : "WebView2Loader_x86.dll";
                string outDll = Path.Combine(_tempNativeDir, "WebView2Loader.dll");
                if (!File.Exists(outDll))
                {
                    using (var st = Assembly.GetExecutingAssembly().GetManifestResourceStream(resName))
                    {
                        if (st != null)
                        {
                            using (var fs = File.Create(outDll))
                            {
                                st.CopyTo(fs);
                            }
                        }
                    }
                }
                SetDllDirectory(_tempNativeDir);
            }
            catch { }
        }

        private static readonly Dictionary<string, Assembly> _loadedCache = new Dictionary<string, Assembly>(StringComparer.OrdinalIgnoreCase);

        private static Assembly OnResolveEmbeddedAssembly(object sender, ResolveEventArgs args)
        {
            string shortName = new AssemblyName(args.Name).Name + ".dll";
            lock (_loadedCache)
            {
                Assembly cached;
                if (_loadedCache.TryGetValue(shortName, out cached))
                    return cached;

                var asm = Assembly.GetExecutingAssembly();
                string match = null;
                foreach (var rn in asm.GetManifestResourceNames())
                {
                    if (string.Equals(rn, shortName, StringComparison.OrdinalIgnoreCase) ||
                        rn.EndsWith("." + shortName, StringComparison.OrdinalIgnoreCase))
                    {
                        match = rn;
                        break;
                    }
                }
                if (match == null) return null;

                using (var st = asm.GetManifestResourceStream(match))
                {
                    if (st == null) return null;
                    byte[] raw = new byte[st.Length];
                    int pos = 0;
                    while (pos < raw.Length)
                    {
                        int r = st.Read(raw, pos, raw.Length - pos);
                        if (r <= 0) break;
                        pos += r;
                    }
                    var loaded = Assembly.Load(raw);
                    _loadedCache[shortName] = loaded;
                    return loaded;
                }
            }
        }

        private static string LoadEmbeddedUiHtml()
        {
            try
            {
                var asm = Assembly.GetExecutingAssembly();
                using (var st = asm.GetManifestResourceStream("LapDoctor-UI.html"))
                {
                    if (st != null)
                    {
                        using (var sr = new StreamReader(st, Encoding.UTF8))
                            return sr.ReadToEnd();
                    }
                }
            }
            catch { }

            string external = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "LapDoctor-Frontend.html");
            if (File.Exists(external)) return File.ReadAllText(external, Encoding.UTF8);
            return "<h1>Không tìm thấy giao diện LapDoctor</h1>";
        }

        private static int RunApplication(bool smokeTest)
        {
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);

            string uiHtml = LoadEmbeddedUiHtml();
            using (var hw = new HardwareService())
            using (var stress = new StressService(hw))
            using (var apps = new AppInstallerService(hw))
            {
                var tools = new ToolsService(hw, stress);
                using (var server = new LocalApiServer(hw, stress, tools, apps, uiHtml))
                {
                    string url = "http://127.0.0.1:" + server.Port + "/";

                    if (smokeTest)
                    {
                        using (var wc = new WebClient { Encoding = Encoding.UTF8 })
                        {
                            for (int i = 0; i < 40; i++)
                            {
                                string sp = wc.DownloadString(url + "api/specs");
                                if (!sp.Contains("\"loading\":true")) break;
                                Thread.Sleep(400);
                            }
                            string live = wc.DownloadString(url + "api/live");
                            File.WriteAllText(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, @"src\smoke_check.txt"), live, Encoding.UTF8);
                        }
                        return 0;
                    }

                    using (var mainForm = new MainHostForm(url, server, hw, hw.IsAdmin))
                    {
                        ThreadPool.QueueUserWorkItem(_ => EnsureDesktopShortcutIfWebBootstrapped());
                        Application.Run(mainForm);
                    }
                }
            }
            return 0;
        }

        internal static string CreateDesktopShortcut(string targetExePath)
        {
            if (string.IsNullOrWhiteSpace(targetExePath) || !File.Exists(targetExePath))
                targetExePath = Application.ExecutablePath;

            string desk = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
            if (string.IsNullOrWhiteSpace(desk) || !Directory.Exists(desk))
                throw new InvalidOperationException("Không tìm thấy thư mục Desktop của người dùng.");

            string lnkPath = Path.Combine(desk, "LapTool.lnk");
            Type shellType = Type.GetTypeFromProgID("WScript.Shell");
            if (shellType == null)
                throw new InvalidOperationException("Không khởi tạo được WScript.Shell để tạo Shortcut.");

            object shell = Activator.CreateInstance(shellType);
            object sc = shellType.InvokeMember("CreateShortcut", BindingFlags.InvokeMethod, null, shell, new object[] { lnkPath });
            Type scType = sc.GetType();
            scType.InvokeMember("TargetPath", BindingFlags.SetProperty, null, sc, new object[] { targetExePath });
            scType.InvokeMember("WorkingDirectory", BindingFlags.SetProperty, null, sc, new object[] { Path.GetDirectoryName(targetExePath) ?? desk });
            scType.InvokeMember("IconLocation", BindingFlags.SetProperty, null, sc, new object[] { targetExePath + ",0" });
            scType.InvokeMember("Description", BindingFlags.SetProperty, null, sc, new object[] { "LapTool — Bộ Công Cụ Kiểm Tra & Tối Ưu Laptop / PC (LapLapCanTho.store)" });
            scType.InvokeMember("Save", BindingFlags.InvokeMethod, null, sc, null);

            // Lam moi bo nho dem Icon cua Windows Explorer ngay lap tuc
            try { SHChangeNotify(0x08000000, 0, IntPtr.Zero, IntPtr.Zero); } catch { }
            return lnkPath;
        }

        private static void EnsureDesktopShortcutIfWebBootstrapped()
        {
            try
            {
                // Luon bao Explorer cap nhat icon moi cua file .exe
                try { SHChangeNotify(0x08000000, 0, IntPtr.Zero, IntPtr.Zero); } catch { }

                string curExe = Application.ExecutablePath;
                if (string.IsNullOrWhiteSpace(curExe) || !File.Exists(curExe)) return;

                string curDir = (Path.GetDirectoryName(curExe) ?? "").TrimEnd('\\', '/');
                string tempLapTool = Path.Combine(Path.GetTempPath(), "LapTool").TrimEnd('\\', '/');
                string localLapTool = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "LapTool").TrimEnd('\\', '/');

                bool fromTemp = string.Equals(curDir, tempLapTool, StringComparison.OrdinalIgnoreCase);
                bool fromLocal = string.Equals(curDir, localLapTool, StringComparison.OrdinalIgnoreCase);
                if (!fromTemp && !fromLocal) return;

                string persistentExe = Path.Combine(localLapTool, "LapTool.exe");
                if (fromTemp)
                {
                    try
                    {
                        Directory.CreateDirectory(localLapTool);
                        File.Copy(curExe, persistentExe, true);
                    }
                    catch
                    {
                        persistentExe = curExe;
                    }
                }
                else
                {
                    persistentExe = curExe;
                }

                CreateDesktopShortcut(persistentExe);
            }
            catch { }
        }

        internal static Icon BuildAppIcon()
        {
            try
            {
                using (var st = Assembly.GetExecutingAssembly().GetManifestResourceStream("app.ico"))
                {
                    if (st != null) return new Icon(st, new Size(64, 64));
                }
            }
            catch { }

            try
            {
                Icon assoc = Icon.ExtractAssociatedIcon(Application.ExecutablePath);
                if (assoc != null) return assoc;
            }
            catch { }

            using (var bmp = new Bitmap(64, 64))
            using (var g = Graphics.FromImage(bmp))
            {
                g.SmoothingMode = SmoothingMode.AntiAlias;
                using (var bg = new LinearGradientBrush(new Rectangle(0, 0, 64, 64), Color.FromArgb(11, 22, 46), Color.FromArgb(14, 165, 233), 45f))
                using (var path = RoundedRect(new Rectangle(3, 3, 58, 58), 14))
                {
                    g.FillPath(bg, path);
                }
                using (var bezel = RoundedRect(new Rectangle(12, 14, 40, 27), 4))
                using (var bBrush = new SolidBrush(Color.FromArgb(241, 245, 249)))
                {
                    g.FillPath(bBrush, bezel);
                }
                using (var scr = RoundedRect(new Rectangle(15, 17, 34, 21), 3))
                using (var sBrush = new SolidBrush(Color.FromArgb(8, 16, 32)))
                {
                    g.FillPath(sBrush, scr);
                }
                using (var pen = new Pen(Color.FromArgb(56, 189, 248), 3.0f) { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round })
                {
                    g.DrawLines(pen, new[]
                    {
                        new PointF(18, 28),
                        new PointF(24, 28),
                        new PointF(28, 20),
                        new PointF(34, 34),
                        new PointF(38, 25),
                        new PointF(46, 28)
                    });
                }
                using (var baseBrush = new SolidBrush(Color.FromArgb(203, 213, 225)))
                using (var basePath = RoundedRect(new Rectangle(8, 43, 48, 5), 2))
                {
                    g.FillPath(baseBrush, basePath);
                }
                IntPtr hIcon = bmp.GetHicon();
                return Icon.FromHandle(hIcon);
            }
        }

        private static GraphicsPath RoundedRect(Rectangle b, int r)
        {
            var gp = new GraphicsPath();
            int d = r * 2;
            gp.AddArc(b.X, b.Y, d, d, 180, 90);
            gp.AddArc(b.Right - d, b.Y, d, d, 270, 90);
            gp.AddArc(b.Right - d, b.Bottom - d, d, d, 0, 90);
            gp.AddArc(b.X, b.Bottom - d, d, d, 90, 90);
            gp.CloseFigure();
            return gp;
        }

        internal static void ApplyDarkTitleBar(IntPtr handle)
        {
            try
            {
                int dark = 1;
                // DWMWA_USE_IMMERSIVE_DARK_MODE = 20 (Win11 / Win10 20H1+), fallback 19
                if (DwmSetWindowAttribute(handle, 20, ref dark, 4) != 0)
                    DwmSetWindowAttribute(handle, 19, ref dark, 4);
            }
            catch { }
        }
    }

    internal class MainHostForm : Form
    {
        [DllImport("user32.dll", EntryPoint = "SetFocus")]
        private static extern IntPtr SetWin32Focus(IntPtr hWnd);

        private readonly string _url;
        private readonly LocalApiServer _server;
        private readonly HardwareService _hw;
        private readonly Button _bioFocusAnchor;
        private WebView2 _webView;
        private NotifyIcon _trayIcon;
        private TaskbarMonitorForm _miniBar;
        private LunarCalendarWidgetForm _lunarWidget;
        private bool _forceExit;
        private bool _isFullscreen;
        private FormWindowState _prevWindowState;
        private FormBorderStyle _prevBorderStyle;
        private Rectangle _prevBounds;

        public MainHostForm(string url, LocalApiServer server, HardwareService hw, bool isAdmin)
        {
            _url = url;
            _server = server;
            _hw = hw;
            Text = "LapLapCanTho.store — Bộ Công Cụ Kiểm Tra, Test Chức Năng & Tối Ưu Laptop / PC" + (isAdmin ? " (Administrator)" : " (Chế độ thường)");
            StartPosition = FormStartPosition.CenterScreen;

            var screen = Screen.PrimaryScreen.WorkingArea;
            int w = Math.Min(1340, Math.Max(900, (int)(screen.Width * 0.86)));
            int h = Math.Min(880, Math.Max(640, (int)(screen.Height * 0.88)));
            Size = new Size(w, h);
            FormBorderStyle = FormBorderStyle.Sizable;
            MaximizeBox = true;
            MinimizeBox = true;
            // Nhỏ gọn để hỗ trợ đầy đủ 6 kiểu Windows 11 Snap Layouts (kể cả chia 4 góc 2x2 và 3 cột)
            MinimumSize = new Size(320, 320);
            BackColor = Color.FromArgb(11, 17, 23);
            ForeColor = Color.FromArgb(228, 235, 242);
            Icon = Program.BuildAppIcon();
            KeyPreview = true;

            // Off-screen native focus anchor owned by LapTool.exe PID so Windows Biometric Framework (WbioSrvc) grants sensor focus
            _bioFocusAnchor = new Button
            {
                Size = new Size(1, 1),
                Location = new Point(-200, -200),
                TabStop = true
            };
            Controls.Add(_bioFocusAnchor);

            server.SetHostNativeFocusCallback = wantNativeFocus =>
            {
                try
                {
                    if (!IsHandleCreated || IsDisposed) return;
                    if (wantNativeFocus)
                    {
                        Invoke(new Action(() =>
                        {
                            try
                            {
                                if (WindowState == FormWindowState.Minimized)
                                    WindowState = FormWindowState.Normal;
                                Activate();
                                ActiveControl = _bioFocusAnchor;
                                _bioFocusAnchor.Focus();
                                if (_bioFocusAnchor.IsHandleCreated)
                                    SetWin32Focus(_bioFocusAnchor.Handle);
                            }
                            catch { }
                        }));
                    }
                    else
                    {
                        BeginInvoke(new Action(() =>
                        {
                            try
                            {
                                if (_webView != null && !_webView.IsDisposed)
                                {
                                    ActiveControl = _webView;
                                    _webView.Focus();
                                }
                            }
                            catch { }
                        }));
                    }
                }
                catch { }
            };

            server.PickFurMarkDialogCallback = () =>
            {
                string picked = "";
                Invoke(new Action(() =>
                {
                    using (var ofd = new OpenFileDialog
                    {
                        Title = "Chọn tệp chạy FurMark (furmark.exe)",
                        Filter = "FurMark Executable (furmark*.exe)|furmark*.exe;FurMark*.exe|Tất cả file .exe (*.exe)|*.exe"
                    })
                    {
                        if (ofd.ShowDialog(this) == DialogResult.OK)
                            picked = ofd.FileName;
                    }
                }));
                return picked;
            };

            server.PickDocxDialogCallback = () =>
            {
                string picked = "";
                Invoke(new Action(() =>
                {
                    using (var ofd = new OpenFileDialog
                    {
                        Title = "Chọn file Word (.docx) cần chuyển mã Font Tiếng Việt",
                        Filter = "Word Document (*.docx)|*.docx"
                    })
                    {
                        if (ofd.ShowDialog(this) == DialogResult.OK)
                            picked = ofd.FileName;
                    }
                }));
                return picked;
            };

            server.PickImageDialogCallback = () =>
            {
                string picked = "";
                Invoke(new Action(() =>
                {
                    using (var ofd = new OpenFileDialog
                    {
                        Title = "Chọn file ảnh cần đổi định dạng",
                        Filter = "Hình ảnh (*.png;*.jpg;*.jpeg;*.bmp;*.gif;*.tif;*.tiff)|*.png;*.jpg;*.jpeg;*.bmp;*.gif;*.tif;*.tiff|Tất cả (*.*)|*.*"
                    })
                    {
                        if (ofd.ShowDialog(this) == DialogResult.OK)
                            picked = ofd.FileName;
                    }
                }));
                return picked;
            };

            server.PickAppsFolderCallback = currentDir =>
            {
                string picked = "";
                Invoke(new Action(() =>
                {
                    using (var fbd = new FolderBrowserDialog
                    {
                        Description = "Chọn thư mục lưu các file cài đặt ứng dụng (nên chọn thư mục trên USB để tái sử dụng offline)",
                        SelectedPath = Directory.Exists(currentDir) ? currentDir : AppDomain.CurrentDomain.BaseDirectory,
                        ShowNewFolderButton = true
                    })
                    {
                        if (fbd.ShowDialog(this) == DialogResult.OK)
                            picked = fbd.SelectedPath;
                    }
                }));
                return picked;
            };

            server.CopyClipboardCallback = text =>
            {
                try
                {
                    BeginInvoke(new Action(() =>
                    {
                        try { if (!string.IsNullOrEmpty(text)) Clipboard.SetText(text); } catch { }
                    }));
                }
                catch { }
            };

            server.OpenWarrantyUrlCallback = (targetUrl, title, serial) =>
            {
                try
                {
                    BeginInvoke(new Action(() =>
                    {
                        try { if (!string.IsNullOrEmpty(serial)) Clipboard.SetText(serial); } catch { }
                        try
                        {
                            string ver = CoreWebView2Environment.GetAvailableBrowserVersionString();
                            if (!string.IsNullOrEmpty(ver))
                            {
                                var dlg = new WarrantyBrowserForm(targetUrl, title, serial);
                                dlg.Show(this);
                                return;
                            }
                        }
                        catch { }
                        try { Process.Start(new ProcessStartInfo(targetUrl) { UseShellExecute = true }); } catch { }
                    }));
                }
                catch { }
            };

            server.RequestElevateCallback = () =>
            {
                try
                {
                    var psi = new ProcessStartInfo
                    {
                        FileName = Application.ExecutablePath,
                        Verb = "runas",
                        UseShellExecute = true
                    };
                    Process.Start(psi);
                    BeginInvoke(new Action(Close));
                }
                catch { }
            };

            server.ExitForUpdateCallback = () =>
            {
                try
                {
                    if (IsHandleCreated)
                    {
                        BeginInvoke(new Action(() =>
                        {
                            try { if (_trayIcon != null) _trayIcon.Visible = false; } catch { }
                            try { if (_miniBar != null) _miniBar.Close(); } catch { }
                            try { if (_lunarWidget != null) _lunarWidget.Close(); } catch { }
                            Close();
                            Application.Exit();
                        }));
                    }
                    else
                    {
                        Application.Exit();
                    }
                }
                catch { Environment.Exit(0); }
            };

            Load += async (s, e) =>
            {
                Program.ApplyDarkTitleBar(Handle);
                InitTrayAndMiniBar();
                await InitWebViewOrFallbackAsync();
            };

            // Bấm dấu X: thoát hẳn ứng dụng, không tự chạy ngầm hay hiện hộp thoại hỏi phiền phức
            FormClosing += (s, e) =>
            {
                try { if (_miniBar != null && !_miniBar.IsDisposed) _miniBar.Close(); } catch { }
                try { if (_lunarWidget != null && !_lunarWidget.IsDisposed) _lunarWidget.Close(); } catch { }
                try { if (_trayIcon != null) _trayIcon.Visible = false; } catch { }
            };

            // Overlay chỉ bật khi người dùng chủ động bấm nút Bật / Tắt Overlay
            server.ToggleTaskbarWidgetCallback = minimizeMain =>
            {
                try
                {
                    BeginInvoke(new Action(() =>
                    {
                        if (minimizeMain)
                        {
                            MinimizeToTrayOnly();
                        }
                        else if (_miniBar != null)
                        {
                            if (_miniBar.Visible)
                            {
                                _miniBar.Hide();
                            }
                            else
                            {
                                _miniBar.ShowDocked();
                                if (_trayIcon != null) _trayIcon.Visible = true;
                            }
                        }
                    }));
                }
                catch { }
            };

            server.ToggleLunarWidgetCallback = () =>
            {
                try
                {
                    BeginInvoke(new Action(() =>
                    {
                        if (_lunarWidget == null || _lunarWidget.IsDisposed)
                            _lunarWidget = new LunarCalendarWidgetForm();
                        if (_lunarWidget.Visible) _lunarWidget.Hide();
                        else _lunarWidget.Show();
                    }));
                }
                catch { }
            };

            KeyDown += (s, e) =>
            {
                if (e.KeyCode == Keys.F11)
                {
                    ToggleNativeFullscreen();
                    e.Handled = true;
                }
            };
        }

        private void InitTrayAndMiniBar()
        {
            _miniBar = new TaskbarMonitorForm(_hw, RestoreFromTray);

            var menu = new ContextMenuStrip();
            var mShow = new ToolStripMenuItem("Mở cửa sổ LapLapCanTho.store");
            mShow.Font = new Font(mShow.Font, FontStyle.Bold);
            mShow.Click += (s, e) => RestoreFromTray();

            var mBar = new ToolStripMenuItem("Bật / Tắt Thanh thông số nổi (Taskbar)");
            mBar.Click += (s, e) =>
            {
                if (_miniBar.Visible) _miniBar.Hide();
                else _miniBar.ShowDocked();
            };

            var mExit = new ToolStripMenuItem("Thoát hẳn LapLapCanTho.store");
            mExit.Click += (s, e) =>
            {
                _forceExit = true;
                try { _miniBar.Close(); } catch { }
                try { _trayIcon.Visible = false; } catch { }
                Close();
            };

            menu.Items.Add(mShow);
            menu.Items.Add(mBar);
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add(mExit);

            _trayIcon = new NotifyIcon
            {
                Icon = Icon,
                Text = "LapLapCanTho.store",
                ContextMenuStrip = menu,
                Visible = false
            };
            _trayIcon.DoubleClick += (s, e) => RestoreFromTray();

            // Update tray tooltip live every 1.5s
            var trayTimer = new System.Windows.Forms.Timer { Interval = 1500 };
            trayTimer.Tick += (s, e) =>
            {
                try
                {
                    if (_server != null && _server.IsBurnInAlertActive && (!Visible || WindowState == FormWindowState.Minimized))
                    {
                        RestoreFromTray();
                    }
                    if (_trayIcon == null || !_trayIcon.Visible) return;
                    var lv = _hw.GetLiveSnapshot();
                    if (lv == null || lv.Count == 0) return;
                    double cpuL = lv.ContainsKey("cpuLoad") ? Convert.ToDouble(lv["cpuLoad"]) : 0;
                    double ramU = lv.ContainsKey("ramUsed") ? Convert.ToDouble(lv["ramUsed"]) : 0;
                    double ramT = lv.ContainsKey("ramTotal") ? Convert.ToDouble(lv["ramTotal"]) : 0;
                    double gpuT = lv.ContainsKey("gpuTemp") ? Convert.ToDouble(lv["gpuTemp"]) : 0;
                    double batW = lv.ContainsKey("batW") ? Convert.ToDouble(lv["batW"]) : 0;
                    string tip = string.Format("LapTool\nCPU: {0:0}% | RAM: {1:0.0}/{2:0}GB\nGPU: {3:0}°C | Nguồn: {4:0}W", cpuL, ramU, ramT, gpuT, batW);
                    if (tip.Length > 63) tip = tip.Substring(0, 63);
                    _trayIcon.Text = tip;
                }
                catch { }
            };
            trayTimer.Start();
        }

        private void MinimizeToTrayOnly()
        {
            Hide();
            if (_trayIcon != null)
            {
                _trayIcon.Visible = true;
                _trayIcon.ShowBalloonTip(1500, "LapTool đang thu nhỏ", "Bấm đúp icon dưới khay hệ thống để mở lại.", ToolTipIcon.Info);
            }
        }

        private void RestoreFromTray()
        {
            Show();
            WindowState = FormWindowState.Normal;
            Activate();
        }

        private int AskCloseBehavior()
        {
            // Returns: 1 = Run in background (Taskbar), 2 = Exit completely, 0 = Cancel
            int result = 0;
            using (var dlg = new Form())
            {
                dlg.Text = "Đóng LapTool";
                dlg.FormBorderStyle = FormBorderStyle.FixedDialog;
                dlg.MaximizeBox = false;
                dlg.MinimizeBox = false;
                dlg.StartPosition = FormStartPosition.CenterParent;
                dlg.Size = new Size(440, 185);
                dlg.BackColor = Color.FromArgb(18, 26, 35);
                dlg.ForeColor = Color.FromArgb(228, 235, 242);
                dlg.ShowInTaskbar = false;
                dlg.Icon = Icon;

                var lbl = new Label
                {
                    Text = "Bạn muốn thu nhỏ chạy ngầm (hiện thông số ở Taskbar)\nhay tắt hẳn ứng dụng?",
                    Location = new Point(20, 20),
                    Size = new Size(390, 48),
                    Font = new Font("Segoe UI", 10.5f, FontStyle.Regular)
                };

                var btnBg = new Button
                {
                    Text = "Chạy ngầm Taskbar",
                    Location = new Point(20, 92),
                    Size = new Size(150, 36),
                    BackColor = Color.FromArgb(77, 163, 255),
                    ForeColor = Color.FromArgb(4, 16, 29),
                    FlatStyle = FlatStyle.Flat,
                    Font = new Font("Segoe UI", 9.5f, FontStyle.Bold),
                    Cursor = Cursors.Hand
                };
                btnBg.FlatAppearance.BorderSize = 0;
                btnBg.Click += (s, e) => { result = 1; dlg.Close(); };

                var btnExit = new Button
                {
                    Text = "Tắt hẳn",
                    Location = new Point(180, 92),
                    Size = new Size(115, 36),
                    BackColor = Color.FromArgb(255, 107, 107),
                    ForeColor = Color.FromArgb(25, 4, 4),
                    FlatStyle = FlatStyle.Flat,
                    Font = new Font("Segoe UI", 9.5f, FontStyle.Bold),
                    Cursor = Cursors.Hand
                };
                btnExit.FlatAppearance.BorderSize = 0;
                btnExit.Click += (s, e) => { result = 2; dlg.Close(); };

                var btnCancel = new Button
                {
                    Text = "Hủy",
                    Location = new Point(305, 92),
                    Size = new Size(98, 36),
                    BackColor = Color.FromArgb(24, 34, 45),
                    ForeColor = Color.FromArgb(228, 235, 242),
                    FlatStyle = FlatStyle.Flat,
                    Font = new Font("Segoe UI", 9.5f),
                    Cursor = Cursors.Hand
                };
                btnCancel.FlatAppearance.BorderColor = Color.FromArgb(46, 66, 88);
                btnCancel.Click += (s, e) => { result = 0; dlg.Close(); };

                dlg.Controls.Add(lbl);
                dlg.Controls.Add(btnBg);
                dlg.Controls.Add(btnExit);
                dlg.Controls.Add(btnCancel);
                dlg.AcceptButton = btnBg;
                dlg.CancelButton = btnCancel;
                dlg.Load += (s, e) => Program.ApplyDarkTitleBar(dlg.Handle);

                dlg.ShowDialog(this);
            }
            return result;
        }

        private async System.Threading.Tasks.Task InitWebViewOrFallbackAsync()
        {
            try
            {
                string ver = CoreWebView2Environment.GetAvailableBrowserVersionString();
                if (string.IsNullOrEmpty(ver))
                    throw new Exception("No WebView2 Runtime");

                _webView = new WebView2
                {
                    Dock = DockStyle.Fill,
                    DefaultBackgroundColor = Color.FromArgb(11, 17, 23)
                };
                Controls.Add(_webView);

                string userDataDir = Path.Combine(Path.GetTempPath(), "LapDoctor_WebView2Data");
                var env = await CoreWebView2Environment.CreateAsync(null, userDataDir);
                await _webView.EnsureCoreWebView2Async(env);

                // Auto-allow Camera & Microphone permissions inside the standalone desktop app!
                _webView.CoreWebView2.PermissionRequested += (s, pe) =>
                {
                    if (pe.PermissionKind == CoreWebView2PermissionKind.Camera ||
                        pe.PermissionKind == CoreWebView2PermissionKind.Microphone ||
                        pe.PermissionKind == CoreWebView2PermissionKind.ClipboardRead)
                    {
                        pe.State = CoreWebView2PermissionState.Allow;
                    }
                };

                // Support HTML5 requestFullscreen() natively inside WinForms window!
                _webView.CoreWebView2.ContainsFullScreenElementChanged += (s, fe) =>
                {
                    bool wantFs = _webView.CoreWebView2.ContainsFullScreenElement;
                    if (wantFs != _isFullscreen)
                        ToggleNativeFullscreen();
                };

                // Open any external target="_blank" / window.open() links in the user's default system browser
                _webView.CoreWebView2.NewWindowRequested += (s, ne) =>
                {
                    try
                    {
                        Uri targetUri;
                        if (!string.IsNullOrEmpty(ne.Uri) &&
                            Uri.TryCreate(ne.Uri, UriKind.Absolute, out targetUri) &&
                            (string.Equals(targetUri.Scheme, Uri.UriSchemeHttp, StringComparison.OrdinalIgnoreCase) ||
                             string.Equals(targetUri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase)) &&
                            !targetUri.IsLoopback)
                        {
                            ne.Handled = true;
                            string err;
                            LocalApiServer.OpenExternalUrl(targetUri.AbsoluteUri, out err);
                        }
                    }
                    catch { }
                };

                _webView.CoreWebView2.Settings.AreDefaultContextMenusEnabled = false;
                _webView.CoreWebView2.Settings.IsStatusBarEnabled = false;
                _webView.Source = new Uri(_url);
            }
            catch
            {
                // Fallback for older Windows 7 / stripped Win10 LTSC without WebView2 Runtime:
                // Open Edge / Chrome in standalone --app mode and keep a compact control bar window!
                Controls.Clear();
                Size = new Size(460, 210);
                FormBorderStyle = FormBorderStyle.FixedSingle;
                MaximizeBox = false;

                var lbl = new Label
                {
                    Text = "LapTool đang chạy ở chế độ Trình duyệt App độc lập\n(Máy chưa cài WebView2 Runtime — tự động mở trình duyệt có sẵn).\n\nĐịa chỉ cục bộ: " + _url + "\nĐóng cửa sổ này khi bạn đã kiểm tra máy xong.",
                    Dock = DockStyle.Top,
                    Height = 115,
                    Padding = new Padding(16, 16, 16, 4),
                    Font = new Font("Segoe UI", 9.5f)
                };
                var btnOpen = new Button
                {
                    Text = "Mở lại giao diện LapTool",
                    Location = new Point(16, 125),
                    Size = new Size(210, 36),
                    BackColor = Color.FromArgb(77, 163, 255),
                    ForeColor = Color.Black,
                    FlatStyle = FlatStyle.Flat
                };
                btnOpen.Click += (s, e) => LaunchBrowserAppWindow(_url);
                Controls.Add(lbl);
                Controls.Add(btnOpen);

                LaunchBrowserAppWindow(_url);
            }
        }

        private static void LaunchBrowserAppWindow(string url)
        {
            string[] appBrowsers = new[]
            {
                @"C:\Program Files (x86)\Microsoft\Edge\Application\msedge.exe",
                @"C:\Program Files\Microsoft\Edge\Application\msedge.exe",
                @"C:\Program Files\Google\Chrome\Application\chrome.exe",
                @"C:\Program Files (x86)\Google\Chrome\Application\chrome.exe"
            };
            foreach (var b in appBrowsers)
            {
                if (File.Exists(b))
                {
                    try
                    {
                        Process.Start(new ProcessStartInfo(b, "--app=" + url + " --window-size=1320,860") { UseShellExecute = false });
                        return;
                    }
                    catch { }
                }
            }
            try { Process.Start(new ProcessStartInfo(url) { UseShellExecute = true }); } catch { }
        }

        private void ToggleNativeFullscreen()
        {
            if (!_isFullscreen)
            {
                _prevWindowState = WindowState;
                _prevBorderStyle = FormBorderStyle;
                _prevBounds = Bounds;
                WindowState = FormWindowState.Normal;
                FormBorderStyle = FormBorderStyle.None;
                Bounds = Screen.FromControl(this).Bounds;
                _isFullscreen = true;
            }
            else
            {
                FormBorderStyle = _prevBorderStyle;
                Bounds = _prevBounds;
                WindowState = _prevWindowState;
                _isFullscreen = false;
            }
        }
    }

    internal class WarrantyBrowserForm : Form
    {
        private readonly string _url;
        private readonly string _serial;
        private WebView2 _wv;

        public WarrantyBrowserForm(string url, string title, string serial)
        {
            _url = url;
            _serial = serial ?? "";
            Text = "Tra cứu bảo hành — " + (title ?? "LapTool");
            StartPosition = FormStartPosition.CenterParent;
            Size = new Size(1120, 760);
            FormBorderStyle = FormBorderStyle.Sizable;
            MaximizeBox = true;
            MinimizeBox = true;
            MinimumSize = new Size(360, 320);
            BackColor = Color.FromArgb(11, 17, 23);
            ForeColor = Color.FromArgb(228, 235, 242);
            Icon = Program.BuildAppIcon();

            var bar = new Panel
            {
                Dock = DockStyle.Top,
                Height = 46,
                BackColor = Color.FromArgb(18, 26, 35),
                Padding = new Padding(10, 7, 10, 7)
            };

            var lbl = new Label
            {
                Text = string.IsNullOrEmpty(_serial)
                    ? "Trang chính chủ: " + _url
                    : "Đã copy sẵn Serial: " + _serial + "  (bấm Ctrl+V vào ô tra cứu trên trang)",
                AutoSize = true,
                Location = new Point(12, 13),
                ForeColor = Color.FromArgb(62, 207, 142),
                Font = new Font("Segoe UI", 9.5f, FontStyle.Bold)
            };

            var btnCopy = new Button
            {
                Text = "Copy Serial",
                Width = 100,
                Height = 30,
                Anchor = AnchorStyles.Top | AnchorStyles.Right,
                Location = new Point(bar.Width - 266, 8),
                BackColor = Color.FromArgb(77, 163, 255),
                ForeColor = Color.Black,
                FlatStyle = FlatStyle.Flat,
                Visible = !string.IsNullOrEmpty(_serial)
            };
            btnCopy.Click += (s, e) =>
            {
                try { Clipboard.SetText(_serial); btnCopy.Text = "Đã Copy ✔"; } catch { }
            };

            var btnExt = new Button
            {
                Text = "Mở trình duyệt ngoài",
                Width = 148,
                Height = 30,
                Anchor = AnchorStyles.Top | AnchorStyles.Right,
                Location = new Point(bar.Width - 158, 8),
                BackColor = Color.FromArgb(24, 34, 45),
                ForeColor = Color.White,
                FlatStyle = FlatStyle.Flat
            };
            btnExt.Click += (s, e) =>
            {
                try { Process.Start(new ProcessStartInfo(_url) { UseShellExecute = true }); } catch { }
            };

            bar.Controls.Add(lbl);
            bar.Controls.Add(btnCopy);
            bar.Controls.Add(btnExt);
            Controls.Add(bar);

            _wv = new WebView2
            {
                Dock = DockStyle.Fill,
                DefaultBackgroundColor = Color.FromArgb(11, 17, 23)
            };
            Controls.Add(_wv);
            _wv.BringToFront();

            Load += async (s, e) =>
            {
                Program.ApplyDarkTitleBar(Handle);
                try
                {
                    string userDataDir = Path.Combine(Path.GetTempPath(), "LapDoctor_WebView2Data");
                    var env = await CoreWebView2Environment.CreateAsync(null, userDataDir);
                    await _wv.EnsureCoreWebView2Async(env);
                    _wv.Source = new Uri(_url);
                }
                catch
                {
                    try { Process.Start(new ProcessStartInfo(_url) { UseShellExecute = true }); } catch { }
                    Close();
                }
            };
        }
    }

    internal class TaskbarMonitorForm : Form
    {
        [DllImport("dwmapi.dll")]
        private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int attrValue, int attrSize);

        [StructLayout(LayoutKind.Sequential, Pack = 1)]
        private struct UNSIGNED_RATIO
        {
            public uint uiNumerator;
            public uint uiDenominator;
        }

        [StructLayout(LayoutKind.Sequential, Pack = 1)]
        private struct DWM_TIMING_INFO
        {
            public uint cbSize;
            public UNSIGNED_RATIO rateRefresh;
            public ulong qpcRefreshPeriod;
            public UNSIGNED_RATIO rateCompose;
            public ulong qpcVBlank;
            public ulong cRefresh;
            public uint cDXRefresh;
            public ulong qpcCompose;
            public ulong cFrame;
            public uint cDXPresent;
            public ulong cRefreshFrame;
            public ulong cFrameSubmitted;
            public uint cDXPresentSubmitted;
            public ulong cFrameConfirmed;
            public uint cDXPresentConfirmed;
            public ulong cRefreshConfirmed;
            public uint cDXRefreshConfirmed;
            public ulong cFramesLate;
            public uint cFramesOutstanding;
            public ulong cFrameDisplayed;
            public ulong qpcFrameDisplayed;
            public ulong cRefreshFrameDisplayed;
            public ulong cFrameComplete;
            public ulong qpcFrameComplete;
            public ulong cFramePending;
            public ulong qpcFramePending;
            public ulong cFramesDisplayed;
            public ulong cFramesComplete;
            public ulong cFramesPending;
            public ulong cFramesAvailable;
            public ulong cFramesDropped;
            public ulong cFramesMissed;
            public ulong cRefreshNextDisplayed;
            public ulong cRefreshNextPresented;
            public ulong cRefreshesDisplayed;
            public ulong cRefreshesPresented;
            public ulong cRefreshStarted;
            public ulong cPixelsReceived;
            public ulong cPixelsDrawn;
            public ulong cBuffersEmpty;
        }

        [DllImport("dwmapi.dll")]
        private static extern int DwmGetCompositionTimingInfo(IntPtr hwnd, ref DWM_TIMING_INFO pTimingInfo);

        private readonly HardwareService _hw;
        private readonly Action _restoreAction;
        private readonly System.Windows.Forms.Timer _timer;
        private readonly System.Windows.Forms.Timer _holdTimer;
        private readonly Label _lblCpu;
        private readonly Label _lblGpu;
        private readonly Label _lblFps;

        // Long-press drag state (hold 450ms to unlock movement; accidental hover/tap does nothing)
        private bool _mouseDown;
        private bool _dragUnlocked;
        private bool _userMoved;
        private Point _mouseDownScreen;
        private Point _formStartPos;

        // DWM FPS tracking
        private bool _hasPrevFps;
        private ulong _prevFrame;
        private uint _prevDxPresent;
        private readonly Stopwatch _fpsSw = Stopwatch.StartNew();

        protected override CreateParams CreateParams
        {
            get
            {
                var cp = base.CreateParams;
                // WS_EX_TOOLWINDOW (0x80) | WS_EX_NOACTIVATE (0x08000000) — never steals focus from games/apps
                cp.ExStyle |= 0x00000080 | 0x08000000;
                return cp;
            }
        }

        protected override bool ShowWithoutActivation
        {
            get { return true; }
        }

        public TaskbarMonitorForm(HardwareService hw, Action restoreAction)
        {
            _hw = hw;
            _restoreAction = restoreAction;

            FormBorderStyle = FormBorderStyle.None;
            ShowInTaskbar = false;
            TopMost = true;
            StartPosition = FormStartPosition.Manual;
            Size = new Size(576, 36);
            BackColor = Color.FromArgb(14, 21, 30);
            ForeColor = Color.FromArgb(235, 242, 248);
            Opacity = 0.94; // Always clear and legible
            DoubleBuffered = true;

            // Windows 11 rounded corners (DWMWA_WINDOW_CORNER_PREFERENCE = 33, DWMWCP_ROUND = 2)
            try
            {
                int pref = 2;
                DwmSetWindowAttribute(Handle, 33, ref pref, 4);
            }
            catch { }

            var accent = new Panel { Dock = DockStyle.Left, Width = 4, BackColor = Color.FromArgb(77, 163, 255) };
            Controls.Add(accent);

            var font = new Font("Consolas", 9.5f, FontStyle.Bold);
            _lblCpu = MakeStatLabel(12, 224, Color.FromArgb(110, 190, 255), font);
            _lblGpu = MakeStatLabel(244, 226, Color.FromArgb(245, 186, 74), font);
            _lblFps = MakeStatLabel(478, 88, Color.FromArgb(62, 218, 148), font);
            _lblFps.TextAlign = ContentAlignment.MiddleRight;

            // Right-click menu
            var ctx = new ContextMenuStrip();
            var mOpen = new ToolStripMenuItem("Mở cửa sổ LapTool");
            mOpen.Click += (s, e) => { if (_restoreAction != null) _restoreAction(); };
            var mReset = new ToolStripMenuItem("Đặt lại vị trí góc trên phải");
            mReset.Click += (s, e) => { _userMoved = false; DockTopRight(); };
            var mHide = new ToolStripMenuItem("Ẩn thanh nổi");
            mHide.Click += (s, e) => Hide();
            ctx.Items.Add(mOpen);
            ctx.Items.Add(mReset);
            ctx.Items.Add(new ToolStripSeparator());
            ctx.Items.Add(mHide);
            ContextMenuStrip = ctx;

            // Long-press timer (450ms hold unlocks drag)
            _holdTimer = new System.Windows.Forms.Timer { Interval = 450 };
            _holdTimer.Tick += (s, e) =>
            {
                _holdTimer.Stop();
                if (_mouseDown)
                {
                    _dragUnlocked = true;
                    Cursor = Cursors.SizeAll;
                    Invalidate();
                }
            };

            AttachDragHandlers(this);
            AttachDragHandlers(accent);
            AttachDragHandlers(_lblCpu);
            AttachDragHandlers(_lblGpu);
            AttachDragHandlers(_lblFps);

            // Paint border & subtle vertical dividers
            Paint += (s, e) =>
            {
                Color borderCol = _dragUnlocked ? Color.FromArgb(77, 163, 255) : Color.FromArgb(52, 74, 98);
                using (var pen = new Pen(borderCol, _dragUnlocked ? 2 : 1))
                    e.Graphics.DrawRectangle(pen, 0, 0, Width - 1, Height - 1);
                using (var sep = new Pen(Color.FromArgb(40, 58, 78), 1))
                {
                    e.Graphics.DrawLine(sep, 239, 8, 239, Height - 9);
                    e.Graphics.DrawLine(sep, 474, 8, 474, Height - 9);
                }
            };

            _timer = new System.Windows.Forms.Timer { Interval = 600 };
            _timer.Tick += (s, e) => RefreshStats();
            _timer.Start();
        }

        private void AttachDragHandlers(Control ctrl)
        {
            ctrl.MouseDown += (s, e) =>
            {
                if (e.Button != MouseButtons.Left) return;
                _mouseDown = true;
                _dragUnlocked = false;
                _mouseDownScreen = Control.MousePosition;
                _formStartPos = Location;
                _holdTimer.Stop();
                _holdTimer.Start();
            };

            ctrl.MouseMove += (s, e) =>
            {
                if (!_mouseDown) return;
                Point cur = Control.MousePosition;
                if (!_dragUnlocked)
                {
                    // If user accidentally brushes/moves > 10px before holding 450ms, cancel drag unlock
                    if (Math.Abs(cur.X - _mouseDownScreen.X) > 10 || Math.Abs(cur.Y - _mouseDownScreen.Y) > 10)
                    {
                        _holdTimer.Stop();
                        _mouseDown = false;
                    }
                    return;
                }
                int dx = cur.X - _mouseDownScreen.X;
                int dy = cur.Y - _mouseDownScreen.Y;
                Location = new Point(_formStartPos.X + dx, _formStartPos.Y + dy);
                _userMoved = true;
            };

            ctrl.MouseUp += (s, e) =>
            {
                if (e.Button != MouseButtons.Left) return;
                _holdTimer.Stop();
                _mouseDown = false;
                if (_dragUnlocked)
                {
                    _dragUnlocked = false;
                    Cursor = Cursors.Default;
                    Invalidate();
                }
            };
        }

        private Label MakeStatLabel(int x, int w, Color color, Font font)
        {
            var l = new Label
            {
                Location = new Point(x, 0),
                Size = new Size(w, 36),
                TextAlign = ContentAlignment.MiddleLeft,
                ForeColor = color,
                Font = font,
                Text = "…"
            };
            Controls.Add(l);
            return l;
        }

        private void DockTopRight()
        {
            var wa = Screen.PrimaryScreen.WorkingArea;
            Location = new Point(wa.Right - Width - 12, wa.Top + 10);
        }

        public void ShowDocked()
        {
            if (!_userMoved) DockTopRight();
            RefreshStats();
            Show();
        }

        private int SampleDwmFps()
        {
            try
            {
                var info = new DWM_TIMING_INFO();
                info.cbSize = (uint)Marshal.SizeOf(typeof(DWM_TIMING_INFO));
                if (DwmGetCompositionTimingInfo(IntPtr.Zero, ref info) != 0)
                    return -1;

                double sec = _fpsSw.Elapsed.TotalSeconds;
                if (!_hasPrevFps)
                {
                    _prevFrame = info.cFrame;
                    _prevDxPresent = info.cDXPresent;
                    _fpsSw.Restart();
                    _hasPrevFps = true;
                    return 0;
                }
                if (sec < 0.25) return -1;

                ulong dFrame = info.cFrame >= _prevFrame ? (info.cFrame - _prevFrame) : 0;
                uint dDx = info.cDXPresent >= _prevDxPresent ? (info.cDXPresent - _prevDxPresent) : 0;
                ulong delta = Math.Max(dFrame, (ulong)dDx);

                _prevFrame = info.cFrame;
                _prevDxPresent = info.cDXPresent;
                _fpsSw.Restart();

                int fps = (int)Math.Round(delta / sec);
                return Math.Max(0, Math.Min(999, fps));
            }
            catch { return -1; }
        }

        private void RefreshStats()
        {
            if (!Visible) return;
            try
            {
                var lv = _hw.GetLiveSnapshot();
                if (lv == null || lv.Count == 0) return;

                double cpuL = lv.ContainsKey("cpuLoad") ? Convert.ToDouble(lv["cpuLoad"]) : 0;
                double cpuC = lv.ContainsKey("cpuClock") ? Convert.ToDouble(lv["cpuClock"]) : 0;
                double cpuT = lv.ContainsKey("cpuTemp") ? Convert.ToDouble(lv["cpuTemp"]) : 0;
                bool hasT = lv.ContainsKey("hasCpuTemp") && Convert.ToBoolean(lv["hasCpuTemp"]);

                double gpuL = lv.ContainsKey("gpuLoad") ? Convert.ToDouble(lv["gpuLoad"]) : 0;
                double gpuC = lv.ContainsKey("gpuClock") ? Convert.ToDouble(lv["gpuClock"]) : 0;
                double gpuT = lv.ContainsKey("gpuTemp") ? Convert.ToDouble(lv["gpuTemp"]) : 0;

                string cpuTempStr = (hasT && cpuT > 0) ? string.Format("{0:0}°C", cpuT) : "N/A";
                string gpuClkStr = gpuC > 0 ? string.Format("{0:0}MHz", gpuC) : "--MHz";
                string gpuTempStr = gpuT > 0 ? string.Format("{0:0}°C", gpuT) : "N/A";

                _lblCpu.Text = string.Format("CPU {0,2:0}% {1:0.00}GHz {2}", cpuL, cpuC, cpuTempStr);
                _lblGpu.Text = string.Format("GPU {0,2:0}% {1} {2}", gpuL, gpuClkStr, gpuTempStr);

                int fps = SampleDwmFps();
                if (fps >= 0)
                    _lblFps.Text = fps > 0 ? string.Format("FPS {0,3}", fps) : "FPS  --";
            }
            catch { }
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                if (_timer != null) _timer.Dispose();
                if (_holdTimer != null) _holdTimer.Dispose();
            }
            base.Dispose(disposing);
        }
    }
}
