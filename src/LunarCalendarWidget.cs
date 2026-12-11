using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Forms;
using Microsoft.Win32;

namespace LapDoctor
{
    // Accurate Vietnamese Lunar Calendar (UTC+7) + Glass 5D Desktop Widget
    internal class LunarCalendarWidgetForm : Form
    {
        [DllImport("dwmapi.dll")]
        private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int attrValue, int attrSize);

        private int _viewYear = DateTime.Today.Year;
        private int _viewMonth = DateTime.Today.Month;
        private DateTime _selectedDate = DateTime.Today;

        private readonly Label _lblHeader;
        private readonly Label _lblLunarBig;
        private readonly Label _lblCountdown;
        private readonly Panel _gridPanel;
        private readonly TextBox _txtNote;
        private readonly Dictionary<string, string> _notes = new Dictionary<string, string>();
        private readonly string _notesFile;

        private bool _dragging;
        private Point _dragStartMouse;
        private Point _dragStartForm;

        protected override CreateParams CreateParams
        {
            get
            {
                var cp = base.CreateParams;
                cp.ExStyle |= 0x00000080; // WS_EX_TOOLWINDOW
                return cp;
            }
        }

        public LunarCalendarWidgetForm()
        {
            _notesFile = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "lunar_notes.txt");
            LoadNotes();

            FormBorderStyle = FormBorderStyle.None;
            ShowInTaskbar = false;
            StartPosition = FormStartPosition.Manual;
            Size = new Size(340, 446);
            BackColor = Color.FromArgb(15, 22, 32);
            ForeColor = Color.FromArgb(234, 241, 248);
            Opacity = 0.92;
            DoubleBuffered = true;

            try { int pref = 2; DwmSetWindowAttribute(Handle, 33, ref pref, 4); } catch { }

            var wa = Screen.PrimaryScreen.WorkingArea;
            Location = new Point(wa.Right - Width - 18, wa.Bottom - Height - 18);

            // Top Header Bar (draggable)
            var topBar = new Panel { Dock = DockStyle.Top, Height = 42, BackColor = Color.FromArgb(21, 31, 44) };
            _lblHeader = new Label
            {
                Location = new Point(12, 0), Size = new Size(190, 42),
                TextAlign = ContentAlignment.MiddleLeft,
                Font = new Font("Segoe UI", 10.5f, FontStyle.Bold),
                ForeColor = Color.FromArgb(77, 163, 255)
            };
            var btnPrev = MakeMiniBtn("<", 206, 8, (s, e) => { ChangeMonth(-1); });
            var btnToday = MakeMiniBtn("Nay", 236, 8, (s, e) => { _selectedDate = DateTime.Today; _viewYear = DateTime.Today.Year; _viewMonth = DateTime.Today.Month; RenderCalendar(); });
            btnToday.Width = 38;
            var btnNext = MakeMiniBtn(">", 278, 8, (s, e) => { ChangeMonth(1); });
            var btnClose = MakeMiniBtn("×", 308, 8, (s, e) => Hide());
            topBar.Controls.AddRange(new Control[] { _lblHeader, btnPrev, btnToday, btnNext, btnClose });
            AttachDrag(topBar);
            AttachDrag(_lblHeader);

            // Lunar Date Banner
            _lblLunarBig = new Label
            {
                Location = new Point(12, 48), Size = new Size(316, 40),
                Font = new Font("Segoe UI", 9.5f, FontStyle.Bold),
                ForeColor = Color.FromArgb(62, 207, 142)
            };
            _lblCountdown = new Label
            {
                Location = new Point(12, 86), Size = new Size(316, 20),
                Font = new Font("Segoe UI", 8.5f, FontStyle.Regular),
                ForeColor = Color.FromArgb(240, 180, 69)
            };

            // Month Grid
            _gridPanel = new Panel { Location = new Point(10, 110), Size = new Size(320, 232), BackColor = Color.Transparent };

            // Daily Note Box
            var lblNote = new Label
            {
                Text = "Ghi chú ngày đang chọn (tự lưu):",
                Location = new Point(12, 346), Size = new Size(210, 18),
                Font = new Font("Segoe UI", 8.5f, FontStyle.Bold),
                ForeColor = Color.FromArgb(140, 158, 178)
            };
            var chkAuto = new CheckBox
            {
                Text = "Chạy cùng Win",
                Location = new Point(222, 344), Size = new Size(110, 20),
                Font = new Font("Segoe UI", 8.0f),
                ForeColor = Color.FromArgb(170, 185, 202),
                Checked = IsAutoStartEnabled()
            };
            chkAuto.CheckedChanged += (s, e) => SetAutoStart(chkAuto.Checked);

            _txtNote = new TextBox
            {
                Location = new Point(12, 368), Size = new Size(316, 66),
                Multiline = true,
                BackColor = Color.FromArgb(11, 17, 23),
                ForeColor = Color.FromArgb(234, 241, 248),
                BorderStyle = BorderStyle.FixedSingle,
                Font = new Font("Segoe UI", 9.0f)
            };
            _txtNote.TextChanged += (s, e) =>
            {
                string key = _selectedDate.ToString("yyyy-MM-dd");
                if (string.IsNullOrWhiteSpace(_txtNote.Text)) _notes.Remove(key);
                else _notes[key] = _txtNote.Text.Trim();
                SaveNotes();
            };

            Controls.AddRange(new Control[] { topBar, _lblLunarBig, _lblCountdown, _gridPanel, lblNote, chkAuto, _txtNote });

            Paint += (s, e) =>
            {
                using (var pen = new Pen(Color.FromArgb(52, 74, 98), 1))
                    e.Graphics.DrawRectangle(pen, 0, 0, Width - 1, Height - 1);
            };

            RenderCalendar();
        }

        private Button MakeMiniBtn(string txt, int x, int y, EventHandler click)
        {
            var b = new Button
            {
                Text = txt, Location = new Point(x, y), Size = new Size(26, 26),
                FlatStyle = FlatStyle.Flat, BackColor = Color.FromArgb(28, 40, 56),
                ForeColor = Color.White, Font = new Font("Segoe UI", 8.5f, FontStyle.Bold),
                Cursor = Cursors.Hand
            };
            b.FlatAppearance.BorderColor = Color.FromArgb(50, 70, 92);
            b.Click += click;
            return b;
        }

        private void AttachDrag(Control c)
        {
            c.MouseDown += (s, e) => { if (e.Button == MouseButtons.Left) { _dragging = true; _dragStartMouse = Control.MousePosition; _dragStartForm = Location; } };
            c.MouseMove += (s, e) => { if (_dragging) { var cur = Control.MousePosition; Location = new Point(_dragStartForm.X + cur.X - _dragStartMouse.X, _dragStartForm.Y + cur.Y - _dragStartMouse.Y); } };
            c.MouseUp += (s, e) => { _dragging = false; };
        }

        private void ChangeMonth(int delta)
        {
            var dt = new DateTime(_viewYear, _viewMonth, 1).AddMonths(delta);
            _viewYear = dt.Year; _viewMonth = dt.Month;
            RenderCalendar();
        }

        private void RenderCalendar()
        {
            _lblHeader.Text = string.Format("Lịch Âm 5D · Tháng {0}/{1}", _viewMonth, _viewYear);
            int ld, lm, ly; bool leap;
            SolarToLunar(_selectedDate.Day, _selectedDate.Month, _selectedDate.Year, out ld, out lm, out ly, out leap);
            _lblLunarBig.Text = string.Format("Dương: {0:dd/MM/yyyy}  |  Âm: {1}/{2}{3}\r\nNăm {4}",
                _selectedDate, ld, lm, leap ? " (Nhuận)" : "", GetCanChiYear(ly));

            // Countdown to next Tet (Lunar 1/1)
            DateTime nextTet = FindNextTet(DateTime.Today);
            int daysLeft = Math.Max(0, (int)(nextTet - DateTime.Today).TotalDays);
            _lblCountdown.Text = daysLeft == 0 ? "🎉 Chúc Mừng Năm Mới Tết Nguyên Đán!" : string.Format("⏳ Còn {0} ngày đến Tết Nguyên Đán ({1:dd/MM/yyyy})", daysLeft, nextTet);

            string noteKey = _selectedDate.ToString("yyyy-MM-dd");
            string curNote;
            _txtNote.Text = _notes.TryGetValue(noteKey, out curNote) ? curNote : "";

            _gridPanel.SuspendLayout();
            _gridPanel.Controls.Clear();

            string[] dows = new[] { "T2", "T3", "T4", "T5", "T6", "T7", "CN" };
            int cw = 45, ch = 32;
            for (int c = 0; c < 7; c++)
            {
                _gridPanel.Controls.Add(new Label
                {
                    Text = dows[c], Location = new Point(c * cw, 0), Size = new Size(cw, 20),
                    TextAlign = ContentAlignment.MiddleCenter,
                    Font = new Font("Segoe UI", 8.0f, FontStyle.Bold),
                    ForeColor = c >= 5 ? Color.FromArgb(240, 180, 69) : Color.FromArgb(138, 154, 172)
                });
            }

            var first = new DateTime(_viewYear, _viewMonth, 1);
            int startCol = ((int)first.DayOfWeek + 6) % 7; // Monday = 0
            int daysInMonth = DateTime.DaysInMonth(_viewYear, _viewMonth);

            for (int d = 1; d <= daysInMonth; d++)
            {
                int idx = startCol + (d - 1);
                int col = idx % 7;
                int row = idx / 7;
                var dt = new DateTime(_viewYear, _viewMonth, d);
                int lDay, lMon, lYr; bool lLeap;
                SolarToLunar(d, _viewMonth, _viewYear, out lDay, out lMon, out lYr, out lLeap);

                bool isToday = dt == DateTime.Today;
                bool isSel = dt == _selectedDate;
                bool hasNote = _notes.ContainsKey(dt.ToString("yyyy-MM-dd"));

                var cell = new Label
                {
                    Location = new Point(col * cw + 1, 22 + row * ch + 1),
                    Size = new Size(cw - 2, ch - 2),
                    TextAlign = ContentAlignment.MiddleCenter,
                    Font = new Font("Segoe UI", 8.0f, isToday || isSel ? FontStyle.Bold : FontStyle.Regular),
                    Text = string.Format("{0}{1}\n{2}", d, hasNote ? "•" : "", lDay == 1 ? (lDay + "/" + lMon) : lDay.ToString()),
                    BackColor = isSel ? Color.FromArgb(40, 102, 180) : (isToday ? Color.FromArgb(24, 62, 50) : Color.FromArgb(20, 29, 40)),
                    ForeColor = (lDay == 1 || lDay == 15) ? Color.FromArgb(245, 190, 80) : Color.FromArgb(228, 235, 242),
                    Cursor = Cursors.Hand
                };
                var captured = dt;
                cell.Click += (s, e) => { _selectedDate = captured; RenderCalendar(); };
                _gridPanel.Controls.Add(cell);
            }
            _gridPanel.ResumeLayout();
        }

        private void LoadNotes()
        {
            try
            {
                if (!File.Exists(_notesFile)) return;
                foreach (var ln in File.ReadAllLines(_notesFile, Encoding.UTF8))
                {
                    int sep = ln.IndexOf('|');
                    if (sep > 0) _notes[ln.Substring(0, sep)] = ln.Substring(sep + 1).Replace("\\n", "\r\n");
                }
            }
            catch { }
        }

        private void SaveNotes()
        {
            try
            {
                var lines = new List<string>();
                foreach (var kv in _notes)
                    lines.Add(kv.Key + "|" + kv.Value.Replace("\r\n", "\\n").Replace("\n", "\\n"));
                File.WriteAllLines(_notesFile, lines, Encoding.UTF8);
            }
            catch { }
        }

        public static bool IsAutoStartEnabled()
        {
            try
            {
                using (var k = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Run"))
                    return k != null && k.GetValue("LapTool_Lunar5D") != null;
            }
            catch { return false; }
        }

        public static void SetAutoStart(bool enable)
        {
            try
            {
                using (var k = Registry.CurrentUser.CreateSubKey(@"Software\Microsoft\Windows\CurrentVersion\Run"))
                {
                    if (k == null) return;
                    if (enable) k.SetValue("LapTool_Lunar5D", "\"" + Application.ExecutablePath + "\" --lunar");
                    else k.DeleteValue("LapTool_Lunar5D", false);
                }
            }
            catch { }
        }

        // ===== Vietnamese Astronomical Solar -> Lunar Calendar (UTC+7, Ho Ngoc Duc) =====
        private static int JdFromDate(int dd, int mm, int yy)
        {
            int a = (14 - mm) / 12;
            int y = yy + 4800 - a;
            int m = mm + 12 * a - 3;
            int jd = dd + (153 * m + 2) / 5 + 365 * y + y / 4 - y / 100 + y / 400 - 32045;
            return jd;
        }

        private static double NewMoon(int k)
        {
            double T = k / 1236.85;
            double T2 = T * T, T3 = T2 * T;
            double dr = Math.PI / 180.0;
            double Jd1 = 2415020.75933 + 29.53058868 * k + 0.0001178 * T2 - 0.000000155 * T3;
            Jd1 += 0.00033 * Math.Sin((166.56 + 132.87 * T - 0.009173 * T2) * dr);
            double M = 359.2242 + 29.10535608 * k - 0.0000333 * T2 - 0.00000347 * T3;
            double Mpr = 306.0253 + 385.81691806 * k + 0.0107306 * T2 + 0.00001236 * T3;
            double F = 21.2964 + 390.67050646 * k - 0.0016528 * T2 - 0.00000239 * T3;
            double C1 = (0.1734 - 0.000393 * T) * Math.Sin(M * dr) + 0.0021 * Math.Sin(2 * dr * M)
                - 0.4068 * Math.Sin(Mpr * dr) + 0.0161 * Math.Sin(dr * 2 * Mpr) - 0.0004 * Math.Sin(dr * 3 * Mpr)
                + 0.0104 * Math.Sin(dr * 2 * F) - 0.0051 * Math.Sin(dr * (M + Mpr)) - 0.0074 * Math.Sin(dr * (M - Mpr))
                + 0.0004 * Math.Sin(dr * (2 * F + M)) - 0.0004 * Math.Sin(dr * (2 * F - M)) - 0.0006 * Math.Sin(dr * (2 * F + Mpr))
                + 0.0010 * Math.Sin(dr * (2 * F - Mpr)) + 0.0005 * Math.Sin(dr * (2 * Mpr + M));
            double deltat = T < -11 ? (0.001 + 0.000839 * T + 0.0002261 * T2 - 0.00000845 * T3 - 0.000000081 * T * T3) : (-0.000278 + 0.000265 * T + 0.000262 * T2);
            return Jd1 + C1 - deltat;
        }

        private static double SunLongitude(double jdn)
        {
            double T = (jdn - 2451545.0) / 36525.0;
            double T2 = T * T;
            double dr = Math.PI / 180.0;
            double M = 357.52910 + 35999.05030 * T - 0.0001559 * T2 - 0.00000048 * T * T2;
            double L0 = 280.46645 + 36000.76983 * T + 0.0003032 * T2;
            double DL = (1.914600 - 0.004817 * T - 0.000014 * T2) * Math.Sin(dr * M)
                + (0.019993 - 0.000101 * T) * Math.Sin(dr * 2 * M) + 0.000290 * Math.Sin(dr * 3 * M);
            double L = (L0 + DL) * dr;
            L -= Math.PI * 2 * Math.Floor(L / (Math.PI * 2));
            return L;
        }

        private static int GetLunarMonth11(int yy)
        {
            int off = JdFromDate(31, 12, yy) - 2415021;
            int k = (int)(off / 29.530588853);
            int nm = (int)Math.Floor(NewMoon(k) + 0.5 + 7.0 / 24.0);
            int sunLong = (int)Math.Floor(SunLongitude(nm - 0.5 - 7.0 / 24.0) / Math.PI * 6.0);
            if (sunLong >= 9) nm = (int)Math.Floor(NewMoon(k - 1) + 0.5 + 7.0 / 24.0);
            return nm;
        }

        private static int GetLeapMonthOffset(int a11)
        {
            int k = (int)((a11 - 2415021.076998695) / 29.530588853 + 0.5);
            int last = 0, i = 1;
            int arc = (int)Math.Floor(SunLongitude((int)Math.Floor(NewMoon(k + i) + 0.5 + 7.0 / 24.0) - 0.5 - 7.0 / 24.0) / Math.PI * 6.0);
            do
            {
                last = arc; i++;
                arc = (int)Math.Floor(SunLongitude((int)Math.Floor(NewMoon(k + i) + 0.5 + 7.0 / 24.0) - 0.5 - 7.0 / 24.0) / Math.PI * 6.0);
            } while (arc != last && i < 14);
            return i - 1;
        }

        public static void SolarToLunar(int dd, int mm, int yy, out int lunarDay, out int lunarMonth, out int lunarYear, out bool lunarLeap)
        {
            int dayNumber = JdFromDate(dd, mm, yy);
            int k = (int)((dayNumber - 2415021.076998695) / 29.530588853);
            int monthStart = (int)Math.Floor(NewMoon(k + 1) + 0.5 + 7.0 / 24.0);
            if (monthStart > dayNumber) monthStart = (int)Math.Floor(NewMoon(k) + 0.5 + 7.0 / 24.0);

            int a11 = GetLunarMonth11(yy);
            int b11 = a11;
            if (a11 >= monthStart) { lunarYear = yy; a11 = GetLunarMonth11(yy - 1); }
            else { lunarYear = yy + 1; b11 = GetLunarMonth11(yy + 1); }

            lunarDay = dayNumber - monthStart + 1;
            int diff = (int)((monthStart - a11) / 29.0);
            lunarLeap = false;
            lunarMonth = diff + 11;
            if (b11 - a11 > 365)
            {
                int leapMonthDiff = GetLeapMonthOffset(a11);
                if (diff >= leapMonthDiff)
                {
                    lunarMonth = diff + 10;
                    if (diff == leapMonthDiff) lunarLeap = true;
                }
            }
            if (lunarMonth > 12) lunarMonth -= 12;
            if (lunarMonth >= 11 && diff < 4) lunarYear -= 1;
        }

        private static string GetCanChiYear(int year)
        {
            string[] can = new[] { "Canh", "Tân", "Nhâm", "Quý", "Giáp", "Ất", "Bính", "Đinh", "Mậu", "Kỷ" };
            string[] chi = new[] { "Thân", "Dậu", "Tuất", "Hợi", "Tý", "Sửu", "Dần", "Mão", "Thìn", "Tỵ", "Ngọ", "Mùi" };
            return can[year % 10] + " " + chi[year % 12];
        }

        private static DateTime FindNextTet(DateTime from)
        {
            for (int i = 0; i < 400; i++)
            {
                var d = from.AddDays(i);
                int ld, lm, ly; bool lp;
                SolarToLunar(d.Day, d.Month, d.Year, out ld, out lm, out ly, out lp);
                if (ld == 1 && lm == 1 && !lp) return d;
            }
            return from;
        }
    }
}
