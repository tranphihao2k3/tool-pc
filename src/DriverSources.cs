using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Management;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Xml;

namespace LapDoctor
{
    public class MachineOemProfile
    {
        public string SystemMaker = "";
        public string SystemModel = "";
        public string SystemSku = "";
        public string SystemFamily = "";
        public string BoardMaker = "";
        public string BoardProduct = "";
        public string SerialNumber = "";
        public bool IsLaptop;
        public bool IsWin11;
        public int OsBuild;
        public string BrandKey = "";    // asus | lenovo | dell | hp | acer | msi | gigabyte | surface | samsung | lg | ""
        public string BrandLabel = "";
        public string SupportUrl = "";
        public string CleanBoardTag = "";
    }

    public partial class DriverService
    {
        private MachineOemProfile _oemProfile;
        private readonly object _oemLock = new object();

        public MachineOemProfile GetMachineOemProfile()
        {
            lock (_oemLock)
            {
                if (_oemProfile != null) return _oemProfile;
                _oemProfile = DetectMachineOemProfile();
                return _oemProfile;
            }
        }

        private static MachineOemProfile DetectMachineOemProfile()
        {
            var p = new MachineOemProfile();
            try
            {
                p.OsBuild = Environment.OSVersion.Version.Build;
                p.IsWin11 = p.OsBuild >= 22000;
            }
            catch { }

            try
            {
                using (var s = new ManagementObjectSearcher("SELECT Manufacturer, Model, SystemSKUNumber, SystemFamily, PCSystemType FROM Win32_ComputerSystem"))
                {
                    foreach (ManagementObject mo in s.Get())
                    {
                        p.SystemMaker = SafeStr(mo["Manufacturer"]);
                        p.SystemModel = SafeStr(mo["Model"]);
                        p.SystemSku = SafeStr(mo["SystemSKUNumber"]);
                        p.SystemFamily = SafeStr(mo["SystemFamily"]);
                        try
                        {
                            int pcType = Convert.ToInt32(mo["PCSystemType"]);
                            if (pcType == 2 || pcType == 8) p.IsLaptop = true;
                        }
                        catch { }
                        break;
                    }
                }
            }
            catch { }

            try
            {
                using (var s = new ManagementObjectSearcher("SELECT Manufacturer, Product FROM Win32_BaseBoard"))
                {
                    foreach (ManagementObject mo in s.Get())
                    {
                        p.BoardMaker = SafeStr(mo["Manufacturer"]);
                        p.BoardProduct = SafeStr(mo["Product"]);
                        break;
                    }
                }
            }
            catch { }

            try
            {
                using (var s = new ManagementObjectSearcher("SELECT SerialNumber FROM Win32_BIOS"))
                {
                    foreach (ManagementObject mo in s.Get())
                    {
                        p.SerialNumber = SafeStr(mo["SerialNumber"]);
                        break;
                    }
                }
            }
            catch { }

            if (!p.IsLaptop)
            {
                try
                {
                    using (var s = new ManagementObjectSearcher("SELECT BatteryStatus FROM Win32_Battery"))
                    {
                        foreach (ManagementObject _ in s.Get()) { p.IsLaptop = true; break; }
                    }
                }
                catch { }
            }

            string combined = (p.SystemMaker + " " + p.BoardMaker + " " + p.SystemModel + " " + p.SystemFamily + " " + p.BoardProduct).ToLowerInvariant();
            string cleanSn = IsUsableOemToken(p.SerialNumber) ? Uri.EscapeDataString(p.SerialNumber.Trim()) : "";

            if (combined.Contains("asus"))
            {
                p.BrandKey = "asus"; p.BrandLabel = "ASUS";
                p.SupportUrl = "https://www.asus.com/vn/support/download-center/";
            }
            else if (combined.Contains("lenovo") || combined.Contains("thinkpad") || combined.Contains("ideapad") || combined.Contains("legion"))
            {
                p.BrandKey = "lenovo"; p.BrandLabel = "Lenovo";
                p.SupportUrl = !string.IsNullOrEmpty(cleanSn)
                    ? ("https://pcsupport.lenovo.com/vn/vi/search?query=" + cleanSn)
                    : "https://pcsupport.lenovo.com/vn/vi/";
            }
            else if (combined.Contains("dell") || combined.Contains("alienware"))
            {
                p.BrandKey = "dell"; p.BrandLabel = "Dell";
                p.SupportUrl = !string.IsNullOrEmpty(cleanSn)
                    ? ("https://www.dell.com/support/home/vi-vn/product-support/servicetag/" + cleanSn + "/drivers")
                    : "https://www.dell.com/support/home/vi-vn?app=drivers";
            }
            else if (Regex.IsMatch(combined, @"\bhp\b|hewlett"))
            {
                p.BrandKey = "hp"; p.BrandLabel = "HP";
                p.SupportUrl = "https://support.hp.com/vn-en/drivers";
            }
            else if (combined.Contains("acer") || combined.Contains("predator") || combined.Contains("nitro"))
            {
                p.BrandKey = "acer"; p.BrandLabel = "Acer";
                p.SupportUrl = "https://www.acer.com/vn-vi/support/drivers-and-manuals";
            }
            else if (Regex.IsMatch(combined, @"\bmsi\b|micro-star"))
            {
                p.BrandKey = "msi"; p.BrandLabel = "MSI";
                string msiQ = IsUsableOemToken(p.BoardProduct) ? Regex.Replace(p.BoardProduct, @"\s*\(MS-[A-Z0-9]+\)", "", RegexOptions.IgnoreCase).Trim() : p.SystemModel;
                p.SupportUrl = IsUsableOemToken(msiQ)
                    ? ("https://www.msi.com/search/" + Uri.EscapeDataString(msiQ))
                    : "https://www.msi.com/support/download";
            }
            else if (combined.Contains("gigabyte") || combined.Contains("aorus"))
            {
                p.BrandKey = "gigabyte"; p.BrandLabel = "Gigabyte";
                p.SupportUrl = IsUsableOemToken(p.BoardProduct)
                    ? ("https://www.gigabyte.com/Search?kw=" + Uri.EscapeDataString(p.BoardProduct.Trim()))
                    : "https://www.gigabyte.com/Support";
            }
            else if (combined.Contains("asrock"))
            {
                p.BrandKey = "asrock"; p.BrandLabel = "ASRock";
                p.SupportUrl = "https://www.asrock.com/support/index.asp?cat=Drivers";
            }
            else if (combined.Contains("surface") || (combined.Contains("microsoft") && p.SystemModel.IndexOf("Surface", StringComparison.OrdinalIgnoreCase) >= 0))
            {
                p.BrandKey = "surface"; p.BrandLabel = "Microsoft Surface";
                p.SupportUrl = "https://support.microsoft.com/en-us/surface/download-drivers-and-firmware-for-surface-09bb2e09-2a4b-cb69-0951-078a7739e120";
            }
            else if (combined.Contains("samsung"))
            {
                p.BrandKey = "samsung"; p.BrandLabel = "Samsung";
                p.SupportUrl = "https://www.samsung.com/vn/support/";
            }
            else if (Regex.IsMatch(combined, @"\blg\b"))
            {
                p.BrandKey = "lg"; p.BrandLabel = "LG";
                p.SupportUrl = "https://www.lg.com/vn/tro-giup/phan-mem-va-firmware";
            }

            string rawTag = (!string.IsNullOrEmpty(p.BrandLabel) ? p.BrandLabel : FirstWord(p.BoardMaker, p.SystemMaker))
                + "_" + (IsUsableOemToken(p.BoardProduct) ? p.BoardProduct : p.SystemModel);
            rawTag = Regex.Replace(rawTag, @"[^A-Za-z0-9\-_]+", "_").Trim('_');
            if (string.IsNullOrEmpty(rawTag)) rawTag = Environment.MachineName;
            if (rawTag.Length > 42) rawTag = rawTag.Substring(0, 42).TrimEnd('_');
            p.CleanBoardTag = rawTag.ToUpperInvariant();

            return p;
        }

        private static string FirstWord(string a, string b)
        {
            string s = IsUsableOemToken(a) ? a : b;
            if (string.IsNullOrWhiteSpace(s)) return "PC";
            return s.Trim().Split(new[] { ' ', ',', '.' }, StringSplitOptions.RemoveEmptyEntries)[0];
        }

        private static bool IsUsableOemToken(string s)
        {
            if (string.IsNullOrWhiteSpace(s)) return false;
            string u = s.Trim().ToUpperInvariant();
            if (u == "DEFAULT STRING" || u == "TO BE FILLED BY O.E.M." || u == "SYSTEM PRODUCT NAME" ||
                u == "SYSTEM SERIAL NUMBER" || u == "NONE" || u == "N/A" || u == "UNKNOWN" || u == "INVALID")
                return false;
            return true;
        }

        // =========================================================================
        // 1. ĐỌC & KHỚP THƯ MỤC INF OFFLINE (USB / BACKUP)
        // =========================================================================
        private static IEnumerable<string> ReadModelIds(string path)
        {
            var sections = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            bool manufacturer = false;
            foreach (string raw in File.ReadLines(path))
            {
                string entry = raw.Split(';')[0].Trim();
                if (entry.StartsWith("["))
                {
                    manufacturer = entry.Equals("[Manufacturer]", StringComparison.OrdinalIgnoreCase);
                    continue;
                }
                int split = entry.IndexOf('=');
                if (!manufacturer || split < 1) continue;
                var models = entry.Substring(split + 1).Split(',').Select(x => x.Trim().Trim('"')).ToArray();
                if (models.Length == 1) sections.Add(models[0]);
                foreach (var platform in models.Skip(1))
                {
                    string arch = platform.Split('.')[0];
                    if (arch.Equals("NTamd64", StringComparison.OrdinalIgnoreCase) ||
                        arch.Equals("NT", StringComparison.OrdinalIgnoreCase))
                        sections.Add(models[0] + "." + platform);
                }
            }
            bool inModels = false;
            foreach (string raw in File.ReadLines(path))
            {
                string line = raw.Split(';')[0].Trim();
                if (line.StartsWith("["))
                {
                    inModels = sections.Contains(line.Trim('[', ']'));
                    continue;
                }
                if (!inModels) continue;
                int eq = line.IndexOf('=');
                if (eq < 1) continue;
                var fields = line.Substring(eq + 1).Split(',');
                if (fields.Length < 2) continue;
                string id = fields[1].Trim().Trim('"');
                if (id.Length != 0) yield return id;
            }
        }

        private void ScanDriverFolder(List<DriverDeviceItem> devices, string folder)
        {
            var targets = devices.Where(x => x.Status == "missing" && !x.HasOnlinePackage).ToList();
            var index = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var target in targets)
                foreach (string id in target.HardwareIds) index[id] = "";
            int files = 0, skipped = 0, found = 0;
            lock (_lock) _prog.ScanPhase = "Đang đối chiếu Hardware ID với thư mục INF…";
            var stack = new Stack<string>();
            if (index.Count > 0 && Directory.Exists(folder)) stack.Push(folder);
            while (stack.Count > 0)
            {
                string dir = stack.Pop();
                try
                {
                    foreach (var sub in Directory.GetDirectories(dir))
                        if ((File.GetAttributes(sub) & FileAttributes.ReparsePoint) == 0) stack.Push(sub);
                    foreach (var path in Directory.GetFiles(dir, "*.inf"))
                    {
                        try
                        {
                            if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0) continue;
                            foreach (string id in ReadModelIds(path).Distinct(StringComparer.OrdinalIgnoreCase))
                            {
                                string prior;
                                if (index.TryGetValue(id, out prior)) index[id] = prior == "" ? path : null;
                            }
                            files++;
                            if (files % 100 == 0) lock (_lock) _prog.ScanPhase = "Đã đọc " + files + " tệp INF…";
                        }
                        catch (IOException) { skipped++; }
                        catch (UnauthorizedAccessException) { skipped++; }
                    }
                }
                catch (IOException) { skipped++; }
                catch (UnauthorizedAccessException) { skipped++; }
            }
            lock (_lock)
            {
                foreach (var target in targets)
                {
                    int rank = target.HardwareIds.FindIndex(id => index.ContainsKey(id) && index[id] != "");
                    if (rank < 0) continue;
                    string file = index[target.HardwareIds[rank]];
                    if (file == null) continue;
                    target.MatchRank = rank;
                    target.Source = "offline";
                    target.SourceLabel = "USB / INF Offline";
                    target.OfflinePath = file;
                    target.UpdateTitle = Path.GetFileName(file);
                    target.HasOnlinePackage = true;
                    EvaluateRecommendation(target);
                    found++;
                }
                _prog.ScanPct = 100;
                _prog.OnlineNote = targets.Count == 0 ? "Không có thiết bị thiếu driver cần tìm gói INF offline."
                    : "Đã đọc " + files + " INF · Khớp " + found + "/" + targets.Count + " thiết bị thiếu driver"
                    + (skipped > 0 ? " · Bỏ qua " + skipped + " mục không đọc được" : "");
                _stateVersion++;
            }
        }

        private bool InstallOfflineInf(DriverDeviceItem item, out bool reboot, out string error)
        {
            reboot = false;
            error = null;
            try
            {
                string path = item.OfflinePath;
                if (string.IsNullOrEmpty(path) || !File.Exists(path))
                {
                    error = "Tệp INF không còn tồn tại hoặc USB đã ngắt kết nối.";
                    return false;
                }
                lock (_lock) _prog.ItemStates[item.Id] = "installing";
                string output;
                int code = RunToolProcess("pnputil.exe", "/add-driver \"" + path + "\" /install", 180000, out output);
                reboot = code == 3010;
                if (code == 0 || reboot) return true;
                error = "Windows không áp dụng gói INF (mã " + code + ").";
            }
            catch (Exception ex) { error = ex.Message; }
            return false;
        }

        // =========================================================================
        // 2. NGUỒN CHÍNH HÃNG ASUS (ASUS Support WebAPI — ROG / TUF / Vivobook / Zenbook)
        // =========================================================================
        private void QueryAsusOemDrivers(List<DriverDeviceItem> devices, MachineOemProfile oem, out int foundCount)
        {
            foundCount = 0;
            if (oem == null || oem.BrandKey != "asus") return;

            var modelCandidates = ExtractAsusModelCodes(oem);
            if (modelCandidates.Count == 0) return;

            string osId = oem.IsWin11 ? "52" : "45"; // 52 = Win11 64-bit, 45 = Win10 64-bit
            string json = null;

            foreach (string m in modelCandidates)
            {
                try
                {
                    string url = "https://rog.asus.com/support/webapi/product/GetPDDrivers?website=global&model="
                        + Uri.EscapeDataString(m) + "&cpu=" + Uri.EscapeDataString(m) + "&osid=" + osId;
                    string resp = HttpGetString(url, 8000);
                    if (!string.IsNullOrEmpty(resp) && resp.IndexOf("\"HardwareInfoList\"", StringComparison.OrdinalIgnoreCase) >= 0)
                    {
                        json = resp;
                        break;
                    }
                }
                catch { }
            }

            if (string.IsNullOrEmpty(json)) return;

            // Tách từng object gói file trong JSON (tránh phụ thuộc parser nặng cho chuỗi 3MB)
            var fileBlocks = Regex.Matches(json, @"\{\s*""Id""\s*:\s*""[^""]+""[\s\S]*?""HardwareInfoList""\s*:\s*\[([\s\S]*?)\][\s\S]*?\}", RegexOptions.IgnoreCase);
            int matched = 0;

            foreach (Match fb in fileBlocks)
            {
                string block = fb.Value;
                string hwListRaw = fb.Groups[1].Value;
                if (string.IsNullOrWhiteSpace(hwListRaw)) continue;

                string dlUrl = ExtractJsonField(block, "Global");
                if (string.IsNullOrEmpty(dlUrl) || !dlUrl.StartsWith("https://dlcdnets.asus.com/", StringComparison.OrdinalIgnoreCase))
                    continue;
                if (!dlUrl.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) && dlUrl.IndexOf(".exe?", StringComparison.OrdinalIgnoreCase) < 0)
                    continue;

                string title = ExtractJsonField(block, "Title");
                string rawVer = ExtractJsonField(block, "Version");
                string cleanVer = CleanDriverVersion(rawVer);
                string relDate = NormalizeAnyDate(ExtractJsonField(block, "ReleaseDate"));
                double sizeMb = ParseSizeToMb(ExtractJsonField(block, "FileSize"));
                string exeMod = ExtractJsonField(block, "ExeModule");
                string silentArgs = "/VERYSILENT /NORESTART /SUPPRESSMSGBOXES";
                int sepIdx = exeMod.IndexOf("%%", StringComparison.Ordinal);
                if (sepIdx >= 0 && sepIdx + 2 < exeMod.Length)
                    silentArgs = exeMod.Substring(sepIdx + 2).Trim();

                // Trích xuất tập Hardware ID được ASUS khai báo chính thức cho gói này
                var hwMatches = Regex.Matches(hwListRaw, @"""hardwareid""\s*:\s*""([^""]+)""", RegexOptions.IgnoreCase);
                if (hwMatches.Count == 0) continue;

                var declaredIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (Match hm in hwMatches)
                {
                    string hid = hm.Groups[1].Value.Replace(@"\\", @"\").Replace(@"\u0026", "&").Trim();
                    if (!string.IsNullOrEmpty(hid))
                    {
                        declaredIds.Add(hid);
                        string shortHid = StripRevFromHwId(hid);
                        if (!string.IsNullOrEmpty(shortHid)) declaredIds.Add(shortHid);
                    }
                }

                foreach (var dev in devices)
                {
                    if (dev.ErrorCode == 22 || dev.ErrorCode == 14) continue;
                    int matchRank = MatchDeviceAgainstDeclaredSet(dev, declaredIds);
                    if (matchRank < 0) continue;

                    // Nếu thiết bị đã cài, chỉ nhận gói ASUS nếu phiên bản mới hơn bản hiện tại
                    if (dev.Status != "missing" && !string.IsNullOrEmpty(dev.InstalledVersion) && !string.IsNullOrEmpty(cleanVer))
                    {
                        if (CompareDriverVersions(cleanVer, dev.InstalledVersion) <= 0)
                            continue;
                    }

                    lock (_lock)
                    {
                        if (ShouldReplaceOffer(dev, "asus_oem", cleanVer, relDate, matchRank))
                        {
                            if (!dev.HasOnlinePackage) matched++;
                            dev.HasOnlinePackage = true;
                            dev.MatchRank = matchRank;
                            dev.Source = "asus_oem";
                            dev.SourceLabel = "ASUS Chính hãng";
                            dev.DirectDownloadUrl = dlUrl;
                            dev.SilentInstallArgs = silentArgs;
                            dev.UpdateTitle = string.IsNullOrEmpty(title) ? (dev.Name + " (ASUS OEM)") : title;
                            dev.UpdateVersion = cleanVer;
                            dev.UpdateDate = relDate;
                            dev.UpdateSizeMb = sizeMb;
                            if (dev.Status != "missing") dev.Status = "update";
                            EvaluateRecommendation(dev);
                        }
                    }
                }
            }
            foundCount = matched;
        }

        private static List<string> ExtractAsusModelCodes(MachineOemProfile oem)
        {
            var list = new List<string>();
            foreach (string raw in new[] { oem.BoardProduct, oem.SystemModel, oem.SystemSku })
            {
                if (!IsUsableOemToken(raw)) continue;
                // VD: "ASUS TUF Gaming F15 FX506HC_FX506HC" -> "FX506HC"
                var mCode = Regex.Matches(raw.Trim(), @"\b([A-Z]{1,4}\d{3,4}[A-Z]{1,4})\b", RegexOptions.IgnoreCase);
                foreach (Match m in mCode)
                {
                    string v = m.Groups[1].Value.ToUpperInvariant();
                    if (!list.Contains(v)) list.Add(v);
                }
                string clean = raw.Trim().Split('_')[0].Trim();
                if (!string.IsNullOrEmpty(clean) && clean.Length <= 24 && !list.Contains(clean))
                    list.Add(clean);
            }
            return list;
        }

        // =========================================================================
        // 3. NGUỒN CHÍNH HÃNG LENOVO (Lenovo Official Catalog XML — ThinkPad / Legion / IdeaPad)
        // =========================================================================
        private void QueryLenovoOemDrivers(List<DriverDeviceItem> devices, MachineOemProfile oem, out int foundCount)
        {
            foundCount = 0;
            if (oem == null || oem.BrandKey != "lenovo") return;

            string mtm = "";
            if (IsUsableOemToken(oem.SystemModel) && oem.SystemModel.Trim().Length >= 4)
            {
                string cand = oem.SystemModel.Trim().Substring(0, 4).ToUpperInvariant();
                if (Regex.IsMatch(cand, @"^[A-Z0-9]{4}$")) mtm = cand;
            }
            if (string.IsNullOrEmpty(mtm)) return;

            string osSuffix = oem.IsWin11 ? "Win11" : "Win10";
            string catUrl = "https://download.lenovo.com/catalog/" + mtm + "_" + osSuffix + ".xml";
            string catXml;
            try { catXml = HttpGetString(catUrl, 7000); }
            catch { return; }
            if (string.IsNullOrEmpty(catXml)) return;

            var pkgUrls = new List<string>();
            var matches = Regex.Matches(catXml, @"<location>(https://download\.lenovo\.com/[^<]+?_2_\.xml)</location>\s*<category>([^<]+)</category>", RegexOptions.IgnoreCase);
            foreach (Match m in matches)
            {
                string loc = m.Groups[1].Value.Trim();
                string cat = m.Groups[2].Value.Trim().ToLowerInvariant();
                // Bỏ qua BIOS/Firmware và phần mềm tiện ích rác, chỉ lấy gói Driver phần cứng
                if (cat.Contains("bios") || cat.Contains("firmware") || cat.Contains("software") || cat.Contains("diagnostic") || cat.Contains("recovery"))
                    continue;
                if (!pkgUrls.Contains(loc)) pkgUrls.Add(loc);
                if (pkgUrls.Count >= 28) break;
            }

            if (pkgUrls.Count == 0) return;

            int matched = 0;
            int remaining = pkgUrls.Count;
            using (var doneEvt = new ManualResetEvent(false))
            {
                foreach (string u in pkgUrls)
                {
                    string pkgUrl = u;
                    ThreadPool.QueueUserWorkItem(delegate(object _)
                    {
                        try
                        {
                            string xml = HttpGetString(pkgUrl, 6000);
                            if (!string.IsNullOrEmpty(xml))
                                MatchLenovoPackageXml(xml, pkgUrl, devices, ref matched);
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
                doneEvt.WaitOne(9000);
            }
            foundCount = matched;
        }

        private void MatchLenovoPackageXml(string xml, string xmlUrl, List<DriverDeviceItem> devices, ref int matched)
        {
            var mVer = Regex.Match(xml, @"<Package\b[^>]*\bversion=""([^""]+)""", RegexOptions.IgnoreCase);
            string ver = CleanDriverVersion(mVer.Success ? mVer.Groups[1].Value : "");

            var mTitle = Regex.Match(xml, @"<Title\b[^>]*>\s*<Desc\b[^>]*>([^<]+)</Desc>", RegexOptions.IgnoreCase);
            string title = mTitle.Success ? WebUtility.HtmlDecode(mTitle.Groups[1].Value).Trim() : "";

            var mDate = Regex.Match(xml, @"<ReleaseDate>([^<]+)</ReleaseDate>", RegexOptions.IgnoreCase);
            string relDate = NormalizeAnyDate(mDate.Success ? mDate.Groups[1].Value.Trim() : "");

            var mInst = Regex.Match(xml, @"<Installer>\s*<File>\s*<Name>([^<]+\.exe)</Name>[\s\S]*?<Size>(\d+)</Size>", RegexOptions.IgnoreCase);
            if (!mInst.Success) return;

            string exeName = mInst.Groups[1].Value.Trim();
            long sizeBytes = 0;
            long.TryParse(mInst.Groups[2].Value.Trim(), out sizeBytes);
            double sizeMb = sizeBytes > 0 ? (sizeBytes / (1024.0 * 1024.0)) : 0;

            int lastSlash = xmlUrl.LastIndexOf('/');
            if (lastSlash < 0) return;
            string exeUrl = xmlUrl.Substring(0, lastSlash + 1) + exeName;

            // Đọc lệnh cài ngầm hoặc giải nén chuẩn từ XML Lenovo
            string cmdLine = "";
            var mCmd = Regex.Match(xml, @"<Install\b[^>]*>\s*<Cmdline\b[^>]*>([^<]+)</Cmdline>", RegexOptions.IgnoreCase);
            if (mCmd.Success) cmdLine = WebUtility.HtmlDecode(mCmd.Groups[1].Value).Trim();
            string extractCmd = "";
            var mExt = Regex.Match(xml, @"<ExtractCommand>([^<]+)</ExtractCommand>", RegexOptions.IgnoreCase);
            if (mExt.Success) extractCmd = WebUtility.HtmlDecode(mExt.Groups[1].Value).Trim();

            var declaredIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (Match pm in Regex.Matches(xml, @"<(?:_PnPID|HardwareID)><!\[CDATA\[([^\]]+)\]\]></(?:_PnPID|HardwareID)>", RegexOptions.IgnoreCase))
            {
                string hid = pm.Groups[1].Value.Trim();
                if (!string.IsNullOrEmpty(hid) && !hid.StartsWith("MBFW\\", StringComparison.OrdinalIgnoreCase))
                {
                    declaredIds.Add(hid);
                    string sh = StripRevFromHwId(hid);
                    if (!string.IsNullOrEmpty(sh)) declaredIds.Add(sh);
                }
            }
            if (declaredIds.Count == 0) return;

            // Mã hóa hướng dẫn cài Lenovo: nếu lệnh Install gọi dpinst/pnputil sau khi extract -> lưu dạng "LENOVO_EXTRACT::<extractArgs>"
            string installSpec = "/VERYSILENT /NORESTART /SUPPRESSMSGBOXES";
            if (!string.IsNullOrEmpty(cmdLine) && cmdLine.IndexOf(exeName, StringComparison.OrdinalIgnoreCase) >= 0)
            {
                int idx = cmdLine.IndexOf(exeName, StringComparison.OrdinalIgnoreCase);
                string tail = cmdLine.Substring(idx + exeName.Length).Replace("%PACKAGEPATH%", ".").Trim();
                if (!string.IsNullOrEmpty(tail)) installSpec = tail;
            }
            else if (!string.IsNullOrEmpty(extractCmd) && extractCmd.IndexOf(exeName, StringComparison.OrdinalIgnoreCase) >= 0)
            {
                installSpec = "LENOVO_EXTRACT";
            }

            foreach (var dev in devices)
            {
                if (dev.ErrorCode == 22 || dev.ErrorCode == 14) continue;
                int rank = MatchDeviceAgainstDeclaredSet(dev, declaredIds);
                if (rank < 0) continue;

                if (dev.Status != "missing" && !string.IsNullOrEmpty(dev.InstalledVersion) && !string.IsNullOrEmpty(ver))
                {
                    if (CompareDriverVersions(ver, dev.InstalledVersion) <= 0)
                        continue;
                }

                lock (_lock)
                {
                    if (ShouldReplaceOffer(dev, "lenovo_oem", ver, relDate, rank))
                    {
                        if (!dev.HasOnlinePackage) Interlocked.Increment(ref matched);
                        dev.HasOnlinePackage = true;
                        dev.MatchRank = rank;
                        dev.Source = "lenovo_oem";
                        dev.SourceLabel = "Lenovo Chính hãng";
                        dev.DirectDownloadUrl = exeUrl;
                        dev.SilentInstallArgs = installSpec;
                        dev.UpdateTitle = string.IsNullOrEmpty(title) ? (dev.Name + " (Lenovo OEM)") : title;
                        dev.UpdateVersion = ver;
                        dev.UpdateDate = relDate;
                        dev.UpdateSizeMb = sizeMb;
                        if (dev.Status != "missing") dev.Status = "update";
                        EvaluateRecommendation(dev);
                    }
                }
            }
        }

        // =========================================================================
        // 4. NGUỒN CHÍNH HÃNG NVIDIA (NVIDIA Official WHQL Lookup API — GeForce GTX/RTX PC & Laptop)
        // =========================================================================
        private void QueryNvidiaOfficialDriver(List<DriverDeviceItem> devices, MachineOemProfile oem, out int foundCount)
        {
            foundCount = 0;
            DriverDeviceItem nvGpu = null;
            foreach (var d in devices)
            {
                if (d.Category != "display") continue;
                if (d.HardwareId.IndexOf("VEN_10DE", StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    nvGpu = d;
                    break;
                }
            }
            if (nvGpu == null) return;

            bool isNotebook = (oem != null && oem.IsLaptop) ||
                              nvGpu.Name.IndexOf("Laptop", StringComparison.OrdinalIgnoreCase) >= 0 ||
                              nvGpu.Name.IndexOf("Max-Q", StringComparison.OrdinalIgnoreCase) >= 0 ||
                              Regex.IsMatch(nvGpu.Name, @"\b(MX\d{3}|GTX\s*\d{3,4}M)\b", RegexOptions.IgnoreCase);

            int psid = GuessNvidiaSeriesPsid(nvGpu.Name, isNotebook);
            if (psid <= 0) return;

            try
            {
                string listXml = HttpGetString("https://www.nvidia.com/Download/API/lookupValueSearch.aspx?TypeID=3&ParentID=" + psid, 6500);
                if (string.IsNullOrEmpty(listXml)) return;

                int pfid = MatchNvidiaPfidFromXml(listXml, nvGpu.Name);
                if (pfid <= 0) return;

                int osId = (oem != null && oem.IsWin11) ? 135 : 57; // 135 = Windows 11, 57 = Windows 10 64-bit
                string apiUrl = "https://gfwsl.geforce.com/services_toolkit/services/com/nvidia/services/AjaxDriverService.php"
                    + "?func=DriverManualLookup&psid=" + psid + "&pfid=" + pfid + "&osID=" + osId
                    + "&languageCode=1033&beta=0&isWHQL=1&dltype=-1&dch=1&upCRD=0&qnf=0&sort1=0&numberOfResults=1";

                string json = HttpGetString(apiUrl, 7500);
                if (string.IsNullOrEmpty(json) || json.IndexOf("\"DownloadURL\"", StringComparison.OrdinalIgnoreCase) < 0)
                    return;

                string dlUrl = ExtractJsonField(json, "DownloadURL");
                if (string.IsNullOrEmpty(dlUrl) || !dlUrl.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
                    return;

                string mktVer = ExtractJsonField(json, "Version"); // e.g. "572.16" or "621.47"
                string rawName = Uri.UnescapeDataString(ExtractJsonField(json, "Name") ?? "GeForce Game Ready Driver");
                string sizeStr = ExtractJsonField(json, "DownloadURLFileSize");
                string relDateRaw = ExtractJsonField(json, "ReleaseDateTime");
                string relDate = NormalizeAnyDate(relDateRaw);
                double sizeMb = ParseSizeToMb(sizeStr);

                // Quy đổi phiên bản marketing NVIDIA (VD 566.36 -> đuôi 6.6636) để so sánh chính xác với WDDM Windows (VD 32.0.15.6636)
                int nvInstalledShort = ExtractNvidiaShortBuild(nvGpu.InstalledVersion);
                int nvOnlineShort = ExtractNvidiaShortBuild(mktVer);

                if (nvGpu.Status != "missing" && nvInstalledShort > 0 && nvOnlineShort > 0 && nvOnlineShort <= nvInstalledShort)
                    return;

                lock (_lock)
                {
                    if (!nvGpu.HasOnlinePackage || nvGpu.Source == "catalog" || nvGpu.Source == "wua")
                    {
                        if (!nvGpu.HasOnlinePackage) foundCount = 1;
                        nvGpu.HasOnlinePackage = true;
                        nvGpu.MatchRank = 0;
                        nvGpu.Source = "nvidia_official";
                        nvGpu.SourceLabel = "NVIDIA Official WHQL";
                        nvGpu.DirectDownloadUrl = dlUrl;
                        // Cờ cài đặt ngầm chuẩn của bộ cài NVIDIA Display.Driver (-s -noreboot -noeula)
                        nvGpu.SilentInstallArgs = "-s -noreboot";
                        nvGpu.UpdateTitle = rawName + " WHQL (" + mktVer + ")";
                        nvGpu.UpdateVersion = mktVer;
                        nvGpu.UpdateDate = relDate;
                        nvGpu.UpdateSizeMb = sizeMb;
                        if (nvGpu.Status != "missing") nvGpu.Status = "update";
                        EvaluateRecommendation(nvGpu);
                    }
                }
            }
            catch { }
        }

        private static int GuessNvidiaSeriesPsid(string gpuName, bool isNotebook)
        {
            string n = (gpuName ?? "").ToUpperInvariant();
            if (n.Contains("RTX 50")) return isNotebook ? 133 : 131;
            if (n.Contains("RTX 40")) return isNotebook ? 129 : 127;
            if (n.Contains("RTX 30")) return isNotebook ? 123 : 120;
            if (n.Contains("RTX 20")) return isNotebook ? 111 : 107;
            if (n.Contains("GTX 16")) return isNotebook ? 115 : 112;
            if (n.Contains("GTX 10") || n.Contains("GT 1030")) return isNotebook ? 102 : 101;
            if (n.Contains("MX5")) return 125;
            if (n.Contains("MX4")) return 121;
            if (n.Contains("MX3")) return 117;
            if (n.Contains("MX2")) return 113;
            if (n.Contains("MX1")) return 104;
            if (Regex.IsMatch(n, @"GTX\s*9\d0")) return isNotebook ? 99 : 98;
            if (Regex.IsMatch(n, @"GTX\s*7\d0|GT\s*7\d0")) return isNotebook ? 92 : 95;
            // Trường hợp đang là Microsoft Basic Display Adapter (chưa biết tên RTX mấy): mặc định lấy gói WHQL chung nhánh RTX 40/30 DCH (gói quốc tế NVIDIA chứa chung mọi chip RTX 20/30/40/50 & GTX 16!)
            if (n.Contains("BASIC DISPLAY") || n.Contains("STANDARD VGA") || n.Contains("3D VIDEO") || n.Contains("VIDEO CONTROLLER"))
                return isNotebook ? 129 : 127;
            return 0;
        }

        private static int MatchNvidiaPfidFromXml(string xml, string gpuName)
        {
            var matches = Regex.Matches(xml, @"<LookupValue[^>]*>\s*<Name>([^<]+)</Name>\s*<Value>(\d+)</Value>", RegexOptions.IgnoreCase);
            if (matches.Count == 0) return 0;

            string target = Regex.Replace((gpuName ?? "").ToUpperInvariant(), @"\b(NVIDIA|CORPORATION|GRAPHICS)\b", "").Trim();
            target = Regex.Replace(target, @"\s+", " ");

            int bestPfid = 0;
            int bestScore = -1;
            int firstPfid = 0;

            foreach (Match m in matches)
            {
                string cand = Regex.Replace(m.Groups[1].Value.ToUpperInvariant(), @"\bNVIDIA\b", "").Trim();
                cand = Regex.Replace(cand, @"\s+", " ");
                int val;
                if (!int.TryParse(m.Groups[2].Value, out val)) continue;
                if (firstPfid == 0) firstPfid = val;

                if (string.Equals(cand, target, StringComparison.OrdinalIgnoreCase))
                    return val;

                // Khớp token chính xác (VD RTX 2070 SUPER vs RTX 2070)
                if (target.Contains(cand) || cand.Contains(target))
                {
                    bool superMatch = target.Contains("SUPER") == cand.Contains("SUPER");
                    bool tiMatch = Regex.IsMatch(target, @"\bTI\b") == Regex.IsMatch(cand, @"\bTI\b");
                    int score = cand.Length + (superMatch ? 50 : -40) + (tiMatch ? 50 : -40);
                    if (score > bestScore)
                    {
                        bestScore = score;
                        bestPfid = val;
                    }
                }
            }
            // Với các gói Game Ready WHQL cùng một Series, NVIDIA dùng chung 1 file cài quốc tế duy nhất
            return bestPfid > 0 ? bestPfid : firstPfid;
        }

        private static int ExtractNvidiaShortBuild(string ver)
        {
            if (string.IsNullOrWhiteSpace(ver)) return 0;
            string s = ver.Trim();
            // Trường hợp 1: Phiên bản WDDM trong Device Manager: "32.0.15.6636" -> "56636" (566.36) hoặc "32.0.16.2147" -> "62147" (621.47)
            var parts = s.Split('.');
            if (parts.Length == 4 && parts[2].Length >= 2 && parts[3].Length == 4)
            {
                string lastDigitOfP2 = parts[2].Substring(parts[2].Length - 1);
                int wddmVal;
                if (int.TryParse(lastDigitOfP2 + parts[3], out wddmVal))
                    return wddmVal;
            }
            // Trường hợp 2: Phiên bản Marketing NVIDIA: "566.36" -> 56636, "621.47" -> 62147
            var m = Regex.Match(s, @"^(\d{3})\.(\d{2})\b");
            if (m.Success)
            {
                int v;
                if (int.TryParse(m.Groups[1].Value + m.Groups[2].Value, out v))
                    return v;
            }
            return 0;
        }

        // =========================================================================
        // 5. MICROSOFT UPDATE CATALOG THÔNG MINH (DÒ CẢ KHI ĐÃ TẮT WINDOWS UPDATE)
        // =========================================================================
        private void QuerySmartMicrosoftCatalog(List<DriverDeviceItem> devices, MachineOemProfile oem, bool includeUpdatesForInstalled, out int foundCount)
        {
            bool isWin11 = oem != null ? oem.IsWin11 : (Environment.OSVersion.Version.Build >= 22000);
            var targets = new List<DriverDeviceItem>();

            foreach (var d in devices)
            {
                if (d.ErrorCode == 22 || d.ErrorCode == 14) continue;
                // Không ghi đè nếu đã có gói từ Windows Update hoặc từ chính hãng ASUS/Lenovo/NVIDIA
                if (d.HasOnlinePackage) continue;

                if (d.Status == "missing")
                {
                    if (!string.IsNullOrEmpty(d.HardwareId) && d.HardwareId.Length >= 8)
                        targets.Add(d);
                }
                else if (includeUpdatesForInstalled && d.IsBasic)
                {
                    // Bỏ qua các driver chuẩn inbox của Microsoft (Standard NVM Express, Standard SATA AHCI, USB xHCI...)
                    string prov = (d.InstalledProvider ?? "").Trim();
                    if (string.Equals(prov, "Microsoft", StringComparison.OrdinalIgnoreCase)) continue;
                    // Nếu là VGA NVIDIA đã có hàm QueryNvidiaOfficialDriver riêng tối ưu hơn (gói Catalog NVIDIA >1GB thiếu Control Panel)
                    if (d.Category == "display" && d.HardwareId.IndexOf("VEN_10DE", StringComparison.OrdinalIgnoreCase) >= 0)
                        continue;

                    targets.Add(d);
                }
                if (targets.Count >= 18) break;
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
                            if (TryFindBestCatalogPackageForDevice(d, isWin11))
                                Interlocked.Increment(ref found);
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
                doneEvt.WaitOne(11000);
            }
            foundCount = found;
        }

        private bool TryFindBestCatalogPackageForDevice(DriverDeviceItem d, bool isWin11)
        {
            // Tạo tối đa 2 truy vấn từ đặc thù nhất (kèm SUBSYS bỏ REV) xuống mã VEN_xxxx&DEV_xxxx chuẩn
            var queries = BuildCatalogQueryCandidates(d);
            foreach (var q in queries)
            {
                string url = "https://www.catalog.update.microsoft.com/Search.aspx?q=" + Uri.EscapeDataString(q.Query);
                string html = HttpGetString(url, 6500);
                if (string.IsNullOrEmpty(html)) continue;

                var rows = Regex.Matches(html, @"goToDetails\s*\(\s*""([0-9a-fA-F\-]{36})""\s*\)", RegexOptions.IgnoreCase);
                if (rows.Count == 0) continue;

                var seenGuids = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                string bestGuid = null;
                string bestTitle = null;
                string bestVer = null;
                string bestDate = null;
                double bestSizeMb = 0;
                int bestOsScore = -1;

                foreach (Match rm in rows)
                {
                    string guid = rm.Groups[1].Value;
                    if (!seenGuids.Add(guid)) continue;

                    string title = ExtractCatalogCell(html, @"id=['""]" + Regex.Escape(guid) + @"_link['""][^>]*>([\s\S]*?)</a>");
                    string products = ExtractCatalogCell(html, @"id=['""]" + Regex.Escape(guid) + @"_C2_R\d+['""][^>]*>([\s\S]*?)</td>");
                    string dateRaw = ExtractCatalogCell(html, @"id=['""]" + Regex.Escape(guid) + @"_C4_R\d+['""][^>]*>([\s\S]*?)</td>");
                    string verRaw = ExtractCatalogCell(html, @"id=['""]" + Regex.Escape(guid) + @"_C5_R\d+['""][^>]*>([\s\S]*?)</td>");
                    string sizeRaw = ExtractCatalogCell(html, @"id=['""]" + Regex.Escape(guid) + @"_size['""][^>]*>([\s\S]*?)</span>");

                    // Loại bỏ gói ARM64 hoặc x86 32-bit hoặc Windows Server cũ
                    if (Regex.IsMatch(title + " " + products, @"\b(ARM64|IA64|Windows\s*7|Windows\s*8|Windows\s*XP|Server\s*2008|Server\s*2012)\b", RegexOptions.IgnoreCase))
                        continue;

                    int osScore = ScoreCatalogProductOs(products, isWin11);
                    if (osScore < 0) continue;

                    string cleanVer = CleanDriverVersion(verRaw);
                    if (string.IsNullOrEmpty(cleanVer))
                    {
                        var mTitleVer = Regex.Match(title, @"\((\d+\.\d+\.\d+(?:\.\d+)?)\)");
                        if (mTitleVer.Success) cleanVer = mTitleVer.Groups[1].Value;
                    }
                    string normDate = NormalizeAnyDate(dateRaw);
                    double sizeMb = ParseSizeToMb(sizeRaw);

                    // Không chọn gói extension/component siêu nhỏ (<15 KB) khi cài driver chính cho thiết bị đang cài bản đầy đủ
                    if (d.Status != "missing" && sizeMb > 0 && sizeMb < 0.02 && (d.Category == "display" || d.Category == "audio" || d.Category == "net"))
                        continue;
                    if (title.IndexOf("Extension", StringComparison.OrdinalIgnoreCase) >= 0 ||
                        title.IndexOf("SoftwareComponent", StringComparison.OrdinalIgnoreCase) >= 0)
                        continue;

                    bool isBetter = false;
                    if (bestGuid == null) isBetter = true;
                    else
                    {
                        int vCmp = CompareDriverVersions(cleanVer, bestVer);
                        if (osScore != bestOsScore && Math.Abs(osScore - bestOsScore) >= 20)
                            isBetter = osScore > bestOsScore;
                        else if (vCmp != 0)
                            isBetter = vCmp > 0;
                        else
                            isBetter = string.CompareOrdinal(normDate, bestDate) > 0;
                    }

                    if (isBetter)
                    {
                        bestGuid = guid;
                        bestTitle = string.IsNullOrEmpty(title) ? (d.Name + " (MS Catalog)") : title;
                        bestVer = cleanVer;
                        bestDate = normDate;
                        bestSizeMb = sizeMb;
                        bestOsScore = osScore;
                    }
                }

                if (bestGuid == null) continue;

                // Nếu thiết bị đã có driver ổn định: chỉ đề xuất cập nhật nếu bản trên MS Catalog MỚI HƠN RÕ RÀNG cả về Version và không cũ ngày hơn
                if (d.Status != "missing")
                {
                    if (string.IsNullOrEmpty(bestVer) || string.IsNullOrEmpty(d.InstalledVersion))
                        continue;
                    // Chỉ so sánh khi cùng nhánh Major version (tránh khác hệ số đánh version kiểu Realtek 10.74 vs 1125.31)
                    if (!AreCompatibleVersionFamilies(d.InstalledVersion, bestVer))
                        continue;
                    if (CompareDriverVersions(bestVer, d.InstalledVersion) <= 0)
                        continue;
                    if (!string.IsNullOrEmpty(d.InstalledDate) && !string.IsNullOrEmpty(bestDate) &&
                        string.CompareOrdinal(bestDate, d.InstalledDate) <= 0)
                        continue;
                }

                lock (_lock)
                {
                    d.HasOnlinePackage = true;
                    d.MatchRank = q.Rank;
                    d.Source = "catalog";
                    d.SourceLabel = "MS Update Catalog";
                    d.CatalogUpdateId = bestGuid;
                    d.UpdateTitle = bestTitle;
                    d.UpdateVersion = bestVer;
                    d.UpdateDate = bestDate;
                    d.UpdateSizeMb = bestSizeMb;
                    if (d.Status != "missing") d.Status = "update";
                    EvaluateRecommendation(d);
                }
                return true;
            }
            return false;
        }

        private struct CatalogQueryCandidate
        {
            public string Query;
            public int Rank;
        }

        private static List<CatalogQueryCandidate> BuildCatalogQueryCandidates(DriverDeviceItem d)
        {
            var list = new List<CatalogQueryCandidate>();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            for (int i = 0; i < d.HardwareIds.Count; i++)
            {
                string clean = StripRevFromHwId(d.HardwareIds[i]);
                if (!string.IsNullOrEmpty(clean) && clean.Length >= 12 && seen.Add(clean))
                {
                    list.Add(new CatalogQueryCandidate { Query = clean, Rank = i });
                    break;
                }
            }

            string shortBase = ShortVenDevHwId(d.HardwareId);
            if (!string.IsNullOrEmpty(shortBase) && shortBase.Length >= 12 && seen.Add(shortBase))
            {
                // Đối với thiết bị đã cài đủ driver thuộc nhóm System/Chipset, không truy vấn quá chung để tránh khớp sai biến thể phụ
                if (d.Status == "missing" || d.Category == "net" || d.Category == "audio" || d.Category == "display" || d.Category == "input")
                {
                    int r = d.HardwareIds.FindIndex(x => string.Equals(x, shortBase, StringComparison.OrdinalIgnoreCase));
                    list.Add(new CatalogQueryCandidate { Query = shortBase, Rank = r >= 0 ? r : Math.Max(0, d.HardwareIds.Count - 1) });
                }
            }
            return list;
        }

        private static string StripRevFromHwId(string hwid)
        {
            if (string.IsNullOrEmpty(hwid)) return "";
            return Regex.Replace(hwid.Trim(), @"&REV_[0-9A-F]+$", "", RegexOptions.IgnoreCase);
        }

        private static string ShortVenDevHwId(string hwid)
        {
            if (string.IsNullOrEmpty(hwid)) return "";
            string s = StripRevFromHwId(hwid);
            // HDAUDIO\FUNC_01&VEN_10EC&DEV_0897&SUBSYS_... -> HDAUDIO\FUNC_01&VEN_10EC&DEV_0897
            if (s.StartsWith("HDAUDIO\\", StringComparison.OrdinalIgnoreCase) || s.StartsWith("INTELAUDIO\\", StringComparison.OrdinalIgnoreCase))
            {
                var p = s.Split('&');
                if (p.Length >= 3) return p[0] + "&" + p[1] + "&" + p[2];
            }
            var parts = s.Split('&');
            if (parts.Length >= 2) return parts[0] + "&" + parts[1];
            return s;
        }

        private static int ScoreCatalogProductOs(string products, bool isWin11)
        {
            if (string.IsNullOrWhiteSpace(products)) return 10;
            string p = products.ToLowerInvariant();
            bool has11 = p.Contains("windows 11");
            bool has10 = p.Contains("windows 10") || p.Contains("vibranium") || p.Contains("windows - client");

            if (isWin11)
            {
                if (has11) return p.Contains("24h2") || p.Contains("25h2") ? 100 : 90;
                if (has10) return 60; // Driver WDM/WDF Win10 Vibranium 2004+ tương thích tốt trên Win11 khi chưa có gói riêng
                return -1;
            }
            else
            {
                if (has10) return 100;
                if (has11 && !has10) return -1; // Máy đang chạy Win10 KHÔNG lấy gói chỉ dành cho Windows 11!
                return 10;
            }
        }

        // =========================================================================
        // 6. CÀI ĐẶT GÓI EXE CHÍNH HÃNG (ASUS / LENOVO / NVIDIA)
        // =========================================================================
        private bool InstallViaDirectVendorExe(DriverDeviceItem item, out bool rebootRequired, out string error)
        {
            rebootRequired = false;
            error = null;

            if (string.IsNullOrEmpty(item.DirectDownloadUrl))
            {
                error = "Thiếu đường dẫn tải gói chính hãng.";
                return false;
            }

            try
            {
                string safeId = SanitizeFileName(item.Source + "_" + item.Id);
                string workDir = EnsureDriversDir(Path.Combine("vendor_cache", safeId));
                string fileName = "setup_driver.exe";
                try
                {
                    var uri = new Uri(item.DirectDownloadUrl);
                    string seg = Path.GetFileName(uri.LocalPath);
                    if (!string.IsNullOrEmpty(seg) && seg.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
                        fileName = SanitizeFileName(seg);
                }
                catch { }

                string exePath = Path.Combine(workDir, fileName);
                AddLog("Đang tải gói chính hãng (" + (item.SourceLabel ?? item.Source) + "): " + item.DirectDownloadUrl);
                if (!DownloadFileWithProgress(item.DirectDownloadUrl, exePath, item.Id, out error))
                    return false;

                if (_cancelFlag)
                {
                    error = "Đã hủy.";
                    return false;
                }

                // Kiểm tra chữ ký số Authenticode của file EXE tải về từ hãng để đảm bảo an toàn tuyệt đối
                try
                {
                    var cert = System.Security.Cryptography.X509Certificates.X509Certificate.CreateFromSignedFile(exePath);
                    if (cert == null || string.IsNullOrEmpty(cert.Subject))
                    {
                        error = "Gói cài đặt tải về không có chữ ký số nhà sản xuất hợp lệ.";
                        return false;
                    }
                    AddLog("✓ Đã xác minh chữ ký số nhà phát hành: " + cert.Subject);
                }
                catch
                {
                    error = "Không xác minh được chữ ký số Authenticode trên gói tải về. Đã chặn để bảo vệ máy.";
                    return false;
                }

                lock (_lock)
                {
                    _prog.Phase = "Đang chạy bộ cài chính hãng (" + (item.SourceLabel ?? "OEM") + "): " + item.Name;
                    _prog.ItemStates[item.Id] = "installing";
                    _prog.ItemPcts[item.Id] = 82;
                    _prog.CurrentPct = 82;
                }

                // Trường hợp gói Lenovo dạng tự giải nén INF rồi cài bằng pnputil
                if (item.SilentInstallArgs == "LENOVO_EXTRACT")
                {
                    string extDir = Path.Combine(workDir, "extracted");
                    if (Directory.Exists(extDir)) Directory.Delete(extDir, true);
                    Directory.CreateDirectory(extDir);

                    string extOut;
                    int extCode = RunToolProcess(exePath, "/VERYSILENT /DIR=\"" + extDir + "\" /EXTRACT=\"YES\"", 240000, out extOut);
                    if (extCode != 0 && !Directory.EnumerateFiles(extDir, "*.inf", SearchOption.AllDirectories).Any())
                    {
                        error = "Giải nén gói Lenovo thất bại (mã " + extCode + ").";
                        return false;
                    }

                    string pnpOut;
                    int pnpCode = RunToolProcess("pnputil.exe", "/add-driver \"" + Path.Combine(extDir, "*.inf") + "\" /subdirs /install", 240000, out pnpOut);
                    if (pnpCode == 0 || pnpCode == 3010 || pnpCode == 259)
                    {
                        if (pnpCode == 3010) rebootRequired = true;
                        return true;
                    }
                    error = "pnputil cài gói Lenovo trả về mã " + pnpCode + ".";
                    return false;
                }

                string args = string.IsNullOrWhiteSpace(item.SilentInstallArgs)
                    ? "/VERYSILENT /NORESTART /SUPPRESSMSGBOXES"
                    : item.SilentInstallArgs;

                AddLog("Đang thực thi cài đặt ngầm: " + fileName + " " + args);
                string instOut;
                int code = RunToolProcess(exePath, args, 480000, out instOut);
                if (code == 0 || code == 3010 || code == 1641)
                {
                    if (code == 3010 || code == 1641) rebootRequired = true;
                    return true;
                }

                error = "Bộ cài hãng trả về mã thoát " + code + ".";
                return false;
            }
            catch (Exception ex)
            {
                error = ex.Message;
                return false;
            }
        }

        // =========================================================================
        // 7. ĐÁNH GIÁ MỨC ĐỘ KHUYẾN NGHỊ THÔNG MINH & SO SÁNH PHIÊN BẢN
        // =========================================================================
        internal static void EvaluateRecommendation(DriverDeviceItem d)
        {
            if (d == null) return;

            // Thiết bị USB bị lỗi tiếp xúc phần cứng vật lý (USB\DEVICE_DESCRIPTOR_FAILURE / PORT_RESET_FAILED) -> không phải lỗi thiếu gói driver
            string h = (d.HardwareId ?? "").ToUpperInvariant();
            if (h.Contains("DEVICE_DESCRIPTOR_FAILURE") || h.Contains("PORT_RESET_FAILED") || h.Contains("SET_ADDRESS_FAILED") || h.Contains("ENUMERATION_FAILURE"))
            {
                d.RecommendLevel = "hw_fault";
                d.RecommendLabel = "Lỗi cổng/cáp USB";
                if (string.IsNullOrEmpty(d.ErrorText) || d.ErrorCode == 43)
                    d.ErrorText = "Thiết bị USB không trả lời Descriptor (Code 43) — do lỏng/đứt cáp USB hoặc chạm thiết bị ngoại vi, không phải thiếu driver.";
                return;
            }

            // 1. BẮT BUỘC CÀI: Thiếu driver (Code 28), lỗi driver (Code != 0, 14, 22) hoặc Microsoft Basic Display Adapter
            if (d.Status == "missing")
            {
                d.RecommendLevel = "critical";
                d.RecommendLabel = "Bắt buộc cài";
                return;
            }

            // 2. CÓ BẢN CẬP NHẬT TRỰC TUYẾN: phân tách rõ nhóm Nên cập nhật vs Giữ ổn định (như Chipset/System đang chạy êm)
            if (d.HasOnlinePackage)
            {
                string cat = (d.Category ?? "").ToLowerInvariant();
                if (cat == "display" || cat == "net" || cat == "audio" || cat == "input")
                {
                    d.RecommendLevel = "recommended";
                    d.RecommendLabel = "Nên cập nhật";
                }
                else
                {
                    // Nhóm Chipset / Storage controller đang hoạt động không lỗi -> khuyên giữ ổn định, người dùng muốn vẫn bấm Cài được
                    d.RecommendLevel = "optional";
                    d.RecommendLabel = "Giữ ổn định";
                }
                return;
            }

            d.RecommendLevel = "stable";
            d.RecommendLabel = "Ổn định";
        }

        private static bool ShouldReplaceOffer(DriverDeviceItem dev, string newSource, string newVer, string newDate, int newRank)
        {
            if (!dev.HasOnlinePackage) return true;
            // Ưu tiên gói chính hãng OEM / Vendor hơn Catalog chung
            int curPrio = SourcePriority(dev.Source);
            int newPrio = SourcePriority(newSource);
            if (newPrio > curPrio) return true;
            if (newPrio < curPrio) return false;
            if (newRank < dev.MatchRank) return true;
            int vCmp = CompareDriverVersions(newVer, dev.UpdateVersion);
            if (vCmp != 0) return vCmp > 0;
            return string.CompareOrdinal(newDate ?? "", dev.UpdateDate ?? "") > 0;
        }

        private static int SourcePriority(string src)
        {
            if (src == "asus_oem" || src == "lenovo_oem" || src == "nvidia_official") return 40;
            if (src == "wua") return 30;
            if (src == "catalog") return 20;
            if (src == "offline") return 15;
            return 0;
        }

        private static int MatchDeviceAgainstDeclaredSet(DriverDeviceItem dev, HashSet<string> declaredIds)
        {
            for (int i = 0; i < dev.HardwareIds.Count; i++)
            {
                string h = dev.HardwareIds[i];
                if (declaredIds.Contains(h) || declaredIds.Contains(StripRevFromHwId(h)))
                    return i;
            }
            return -1;
        }

        internal static string CleanDriverVersion(string raw)
        {
            if (string.IsNullOrWhiteSpace(raw)) return "";
            string s = raw.Trim();
            if (s.Equals("n/a", StringComparison.OrdinalIgnoreCase)) return "";
            var m = Regex.Match(s, @"(\d+(?:\.\d+){1,3})");
            return m.Success ? m.Groups[1].Value : "";
        }

        internal static bool AreCompatibleVersionFamilies(string vA, string vB)
        {
            if (string.IsNullOrEmpty(vA) || string.IsNullOrEmpty(vB)) return false;
            int majA, majB;
            if (!int.TryParse(vA.Split('.')[0], out majA) || !int.TryParse(vB.Split('.')[0], out majB))
                return false;
            if (majA == majB) return true;
            // Cho phép bước nhảy thế hệ bình thường (VD Intel Wi-Fi 22.x -> 24.x, Intel GPU 31.0 -> 32.0), chặn nhảy dị biệt (10.x -> 1125.x)
            if (Math.Max(majA, majB) < 100 && Math.Abs(majA - majB) <= 5)
                return true;
            return false;
        }

        internal static int CompareDriverVersions(string a, string b)
        {
            string ca = CleanDriverVersion(a);
            string cb = CleanDriverVersion(b);
            if (string.IsNullOrEmpty(ca) && string.IsNullOrEmpty(cb)) return 0;
            if (string.IsNullOrEmpty(ca)) return -1;
            if (string.IsNullOrEmpty(cb)) return 1;

            var pa = ca.Split('.');
            var pb = cb.Split('.');
            int len = Math.Max(pa.Length, pb.Length);
            for (int i = 0; i < len; i++)
            {
                long na = 0, nb = 0;
                if (i < pa.Length) long.TryParse(pa[i], out na);
                if (i < pb.Length) long.TryParse(pb[i], out nb);
                if (na != nb) return na.CompareTo(nb);
            }
            return 0;
        }

        private static string ExtractCatalogCell(string html, string pattern)
        {
            var m = Regex.Match(html, pattern, RegexOptions.IgnoreCase | RegexOptions.Singleline);
            if (!m.Success) return "";
            string clean = Regex.Replace(m.Groups[1].Value, @"<[^>]+>", " ");
            return Regex.Replace(WebUtility.HtmlDecode(clean), @"\s+", " ").Trim();
        }

        private static string ExtractJsonField(string text, string fieldName)
        {
            var m = Regex.Match(text, @"""" + Regex.Escape(fieldName) + @"""\s*:\s*""([^""]*)""", RegexOptions.IgnoreCase);
            return m.Success ? m.Groups[1].Value.Trim() : "";
        }

        private static string NormalizeAnyDate(string raw)
        {
            if (string.IsNullOrWhiteSpace(raw)) return "";
            DateTime dt;
            if (DateTime.TryParse(raw.Trim(), CultureInfo.InvariantCulture, DateTimeStyles.AllowWhiteSpaces, out dt) && dt.Year >= 1995)
                return dt.ToString("yyyy-MM-dd");
            return raw.Trim();
        }

        public string GetSmartDefaultBackupDirectory()
        {
            var oem = GetMachineOemProfile();
            string folderName = oem.CleanBoardTag + "_" + DateTime.Now.ToString("yyyy-MM-dd");

            // Ưu tiên ổ cứng cố định hoặc USB ngoài ổ C: có còn trống > 2 GB để khi cài lại Win không bị mất bản Backup Driver
            try
            {
                foreach (var drv in DriveInfo.GetDrives())
                {
                    if (!drv.IsReady) continue;
                    if (drv.DriveType != DriveType.Fixed && drv.DriveType != DriveType.Removable) continue;
                    if (drv.Name.StartsWith("C:", StringComparison.OrdinalIgnoreCase)) continue;
                    if (drv.AvailableFreeSpace > 2L * 1024 * 1024 * 1024)
                    {
                        return Path.Combine(drv.RootDirectory.FullName, "LapTool_Drivers_Backup", folderName);
                    }
                }
            }
            catch { }

            return EnsureDriversDir(Path.Combine("Backups", folderName));
        }

        // Tra cứu URL hãng Chip tương ứng cho từng dòng thiết bị (Intel / AMD / NVIDIA / Realtek / MediaTek / Qualcomm)
        internal static void ResolveChipVendorSupport(string hwid, string name, out string vendorName, out string vendorUrl)
        {
            string h = (hwid ?? "").ToUpperInvariant();
            string n = (name ?? "").ToLowerInvariant();
            if (h.Contains("VEN_10DE"))
            {
                vendorName = "NVIDIA";
                vendorUrl = "https://www.nvidia.com/en-us/drivers/";
                return;
            }
            if (h.Contains("VEN_1002") || h.Contains("VEN_1022") || n.Contains("amd ") || n.Contains("radeon") || n.Contains("ryzen"))
            {
                vendorName = "AMD";
                vendorUrl = "https://www.amd.com/en/support/download/drivers.html";
                return;
            }
            if (h.Contains("VEN_8086") || h.Contains("VID_8087") || h.Contains("INTC") || n.Contains("intel"))
            {
                vendorName = "Intel";
                vendorUrl = "https://www.intel.com/content/www/us/en/download-center/home.html";
                return;
            }
            if (h.Contains("VEN_10EC") || h.Contains("VID_0BDA") || n.Contains("realtek"))
            {
                vendorName = "Realtek";
                vendorUrl = "https://www.realtek.com/Download/Index?cate_id=194";
                return;
            }
            if (h.Contains("VEN_14C3") || h.Contains("VID_0E8D") || n.Contains("mediatek") || n.Contains("mt79"))
            {
                vendorName = "MediaTek";
                vendorUrl = "https://www.catalog.update.microsoft.com/Search.aspx?q=" + Uri.EscapeDataString(ShortVenDevHwId(hwid));
                return;
            }
            if (h.Contains("VEN_17CB") || h.Contains("VEN_168C") || n.Contains("qualcomm") || n.Contains("atheros") || n.Contains("killer"))
            {
                vendorName = "Qualcomm / Killer";
                vendorUrl = "https://www.catalog.update.microsoft.com/Search.aspx?q=" + Uri.EscapeDataString(ShortVenDevHwId(hwid));
                return;
            }
            vendorName = "";
            vendorUrl = "";
        }
    }
}
