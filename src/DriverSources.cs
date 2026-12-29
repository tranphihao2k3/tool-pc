using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace LapDoctor
{
    public partial class DriverService
    {
        private static IEnumerable<string> ReadModelIds(string path)
        {
            // Only consider models referenced by Manufacturer. Windows still
            // determines applicability and signature acceptance during install.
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

        // Index only IDs present on this machine. A tie at the best rank
        // requires manual selection, even if a generic ID has a unique match.
        private void ScanDriverFolder(List<DriverDeviceItem> devices, string folder)
        {
            var targets = devices.Where(x => x.ErrorCode == 28 && !x.HasOnlinePackage).ToList();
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
                    int rank = target.HardwareIds.FindIndex(id => index[id] != "");
                    if (rank < 0) continue;
                    string file = index[target.HardwareIds[rank]];
                    if (file == null) continue;
                    target.MatchRank = rank;
                    target.Source = "offline";
                    target.OfflinePath = file;
                    target.UpdateTitle = file;
                    target.HasOnlinePackage = true;
                    found++;
                }
                _prog.ScanPct = 100;
                _prog.OnlineNote = targets.Count == 0 ? "Không có thiết bị Code 28 cần tìm gói offline."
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
                if (!item.MissingOffer || !File.Exists(path) ||
                    !ReadModelIds(path).Contains(item.HardwareIds[item.MatchRank], StringComparer.OrdinalIgnoreCase))
                {
                    error = "Tệp INF không còn khớp hoặc USB đã ngắt kết nối.";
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
    }
}
