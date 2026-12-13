using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Management;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32;
using Microsoft.Win32.SafeHandles;

namespace LapDoctor
{
    public class RamSlotInfo
    {
        public string Locator { get; set; }
        public string Bank { get; set; }
        public bool Populated { get; set; }
        public bool IsOnboard { get; set; }
        public string FormFactorName { get; set; }
        public string MemoryTypeName { get; set; }
        public double SizeGB { get; set; }
        public int SpeedMTs { get; set; }
        public int ConfiguredSpeedMTs { get; set; }
        public string Manufacturer { get; set; }
        public string PartNumber { get; set; }
        public string SerialNumber { get; set; }
    }

    public class RamSummary
    {
        public double TotalGB { get; set; }
        public double MaxBoardGB { get; set; }
        public int TotalSlots { get; set; }
        public int UsedSlots { get; set; }
        public int EmptySlots { get; set; }
        public double OnboardGB { get; set; }
        public double RemovableGB { get; set; }
        public string ChannelMode { get; set; }
        public string MemoryGeneration { get; set; }
        public int ActiveSpeedMTs { get; set; }
        public List<RamSlotInfo> Slots { get; set; }
        public RamSummary() { Slots = new List<RamSlotInfo>(); }
    }

    public class BatteryDetail
    {
        public int Index { get; set; }
        public bool HasBattery { get; set; }
        public bool IsCharging { get; set; }
        public bool IsDischarging { get; set; }
        public bool AcOnline { get; set; }
        public int DesignCapacityMwh { get; set; }
        public int FullChargeCapacityMwh { get; set; }
        public int CurrentCapacityMwh { get; set; }
        public double HealthPct { get; set; }
        public double ChargePct { get; set; }
        public int CycleCount { get; set; }
        public double VoltageV { get; set; }
        public double RateWatts { get; set; }
        public string Chemistry { get; set; }
        public string Manufacturer { get; set; }
        public string DeviceName { get; set; }
        public string SerialNumber { get; set; }
        public string StatusText { get; set; }
        public List<BatteryDetail> Units { get; set; }

        public BatteryDetail()
        {
            Units = new List<BatteryDetail>();
        }
    }

    public class DisplayDetail
    {
        public string DeviceName { get; set; }
        public string FriendlyName { get; set; }
        public string EdidCode { get; set; }
        public string Manufacturer { get; set; }
        public string PanelYearWeek { get; set; }
        public bool IsPrimary { get; set; }
        public bool IsInternal { get; set; }
        public int CurrentWidth { get; set; }
        public int CurrentHeight { get; set; }
        public int CurrentHz { get; set; }
        public int MaxWidth { get; set; }
        public int MaxHeight { get; set; }
        public int MaxHz { get; set; }
        public int MaxHzAtNative { get; set; }
        public double DiagonalInches { get; set; }
        public int Ppi { get; set; }
        public int BitDepth { get; set; }
        public int ScalePct { get; set; }
        public int MaxTouchPoints { get; set; }
        public bool HasColorGamut { get; set; }
        public double SrgbCoverage { get; set; }
        public double SrgbVolume { get; set; }
        public double DciP3Coverage { get; set; }
        public double DciP3Volume { get; set; }
        public double AdobeRgbCoverage { get; set; }
        public double NtscCoverage { get; set; }
        public double NtscVolume { get; set; }
        public int WhitePointK { get; set; }
        public string ColorGrade { get; set; }
        public string ChromaticityText { get; set; }
        public double RedX { get; set; }
        public double RedY { get; set; }
        public double GreenX { get; set; }
        public double GreenY { get; set; }
        public double BlueX { get; set; }
        public double BlueY { get; set; }
        public double WhiteX { get; set; }
        public double WhiteY { get; set; }
        public string RegKeyPath { get; set; }
        public bool HasEdidOverride { get; set; }
        public List<string> SupportedModes { get; set; }
        public List<Dictionary<string, object>> AllModes { get; set; }
        public DisplayDetail()
        {
            SupportedModes = new List<string>();
            AllModes = new List<Dictionary<string, object>>();
        }
    }

    public static class LowLevelHardware
    {
        // ===================== 1. SMBIOS RAW PARSER (RAM SLOTS, ONBOARD VS REMOVABLE, BRANDS) =====================
        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern uint GetSystemFirmwareTable(uint FirmwareTableProviderSignature, uint FirmwareTableID, byte[] pFirmwareTableBuffer, uint BufferSize);

        private const uint RSMB = 0x52534D42; // 'RSMB'

        public static RamSummary ReadRamFromSmbiosAndWmi()
        {
            var summary = new RamSummary();
            try
            {
                uint size = GetSystemFirmwareTable(RSMB, 0, null, 0);
                if (size > 8 && size < 1024 * 1024)
                {
                    byte[] buf = new byte[size];
                    if (GetSystemFirmwareTable(RSMB, 0, buf, size) == size)
                    {
                        ParseSmbiosMemory(buf, summary);
                    }
                }
            }
            catch { }

            // Enrich or fallback using WMI Win32_PhysicalMemory & Win32_PhysicalMemoryArray
            try
            {
                if (summary.MaxBoardGB <= 0)
                {
                    using (var s = new ManagementObjectSearcher("SELECT MaxCapacity, MemoryDevices FROM Win32_PhysicalMemoryArray"))
                    {
                        foreach (ManagementObject mo in s.Get())
                        {
                            ulong maxKb = ToULong(mo["MaxCapacity"]);
                            if (maxKb > 0) summary.MaxBoardGB += Math.Round(maxKb / 1048576.0, 0);
                            if (summary.TotalSlots == 0) summary.TotalSlots += (int)ToULong(mo["MemoryDevices"]);
                        }
                    }
                }

                if (summary.Slots.Count == 0)
                {
                    using (var s = new ManagementObjectSearcher("SELECT BankLabel, DeviceLocator, Capacity, Speed, ConfiguredClockSpeed, Manufacturer, PartNumber, SerialNumber, FormFactor, SMBIOSMemoryType FROM Win32_PhysicalMemory"))
                    {
                        foreach (ManagementObject mo in s.Get())
                        {
                            ulong cap = ToULong(mo["Capacity"]);
                            ushort ff = (ushort)ToULong(mo["FormFactor"]);
                            ushort mt = (ushort)ToULong(mo["SMBIOSMemoryType"]);
                            string loc = Convert.ToString(mo["DeviceLocator"] ?? "").Trim();
                            string bank = Convert.ToString(mo["BankLabel"] ?? "").Trim();
                            string mfg = NormalizeRamBrand(Convert.ToString(mo["Manufacturer"] ?? "").Trim(), Convert.ToString(mo["PartNumber"] ?? "").Trim());
                            string part = Convert.ToString(mo["PartNumber"] ?? "").Trim();
                            int spd = (int)ToULong(mo["Speed"]);
                            int cspd = (int)ToULong(mo["ConfiguredClockSpeed"]);
                            if (cspd <= 0) cspd = spd;

                            bool onboard = IsRamOnboard(ff, mt, loc, bank, part, true);
                            summary.Slots.Add(new RamSlotInfo
                            {
                                Locator = string.IsNullOrEmpty(loc) ? ("Slot " + (summary.Slots.Count + 1)) : loc,
                                Bank = bank,
                                Populated = cap > 0,
                                IsOnboard = onboard,
                                FormFactorName = GetWmiFormFactorName(ff, onboard),
                                MemoryTypeName = GetSmbiosMemTypeName((byte)mt),
                                SizeGB = Math.Round(cap / 1073741824.0, 2),
                                SpeedMTs = spd,
                                ConfiguredSpeedMTs = cspd,
                                Manufacturer = mfg,
                                PartNumber = part,
                                SerialNumber = Convert.ToString(mo["SerialNumber"] ?? "").Trim()
                            });
                        }
                    }
                    while (summary.Slots.Count < summary.TotalSlots)
                    {
                        summary.Slots.Add(new RamSlotInfo
                        {
                            Locator = "Slot " + (summary.Slots.Count + 1),
                            Bank = "",
                            Populated = false,
                            IsOnboard = false,
                            FormFactorName = "SODIMM / DIMM",
                            MemoryTypeName = "—",
                            SizeGB = 0
                        });
                    }
                }
            }
            catch { }

            // Compute aggregates
            int used = 0, minSpeed = int.MaxValue;
            double totalGb = 0, onboardGb = 0, remGb = 0;
            string gen = null;
            var distinctChannels = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            foreach (var sl in summary.Slots)
            {
                if (sl.Populated && sl.SizeGB > 0)
                {
                    used++;
                    totalGb += sl.SizeGB;
                    if (sl.IsOnboard) onboardGb += sl.SizeGB;
                    else remGb += sl.SizeGB;
                    int effSpd = sl.ConfiguredSpeedMTs > 0 ? sl.ConfiguredSpeedMTs : sl.SpeedMTs;
                    if (effSpd > 0 && effSpd < minSpeed) minSpeed = effSpd;
                    if (string.IsNullOrEmpty(gen) && !string.IsNullOrEmpty(sl.MemoryTypeName) && sl.MemoryTypeName != "—")
                        gen = sl.MemoryTypeName;

                    string chKey = ExtractChannelKey(sl.Locator, sl.Bank, used);
                    distinctChannels.Add(chKey);
                }
            }

            summary.TotalSlots = summary.Slots.Count;
            summary.UsedSlots = used;
            summary.EmptySlots = Math.Max(0, summary.TotalSlots - used);
            summary.TotalGB = Math.Round(totalGb, 1);
            summary.OnboardGB = Math.Round(onboardGb, 1);
            summary.RemovableGB = Math.Round(remGb, 1);
            summary.MemoryGeneration = gen ?? "DDR";
            summary.ActiveSpeedMTs = minSpeed == int.MaxValue ? 0 : minSpeed;

            if (used <= 1)
                summary.ChannelMode = (onboardGb > 0 && gen != null && gen.StartsWith("LPDDR")) ? "Dual-Channel (Onboard)" : "Single Channel";
            else if (distinctChannels.Count >= 4)
                summary.ChannelMode = "Quad Channel";
            else if (distinctChannels.Count >= 2 || used >= 2)
                summary.ChannelMode = (onboardGb > 0 && remGb > 0) ? "Dual Channel (Flex / Lệch)" : "Dual Channel";
            else
                summary.ChannelMode = "Single Channel";

            return summary;
        }

        private static string ExtractChannelKey(string locator, string bank, int idx)
        {
            string s = (locator + " " + bank).ToUpperInvariant();
            if (s.Contains("CONTROLLER0") || s.Contains("CHA") || s.Contains("CHANNELA") || s.Contains("CHANNEL A") || s.Contains("DIMMA") || s.Contains("A1") || s.Contains("A2"))
                return "A";
            if (s.Contains("CONTROLLER1") || s.Contains("CHB") || s.Contains("CHANNELB") || s.Contains("CHANNEL B") || s.Contains("DIMMB") || s.Contains("B1") || s.Contains("B2"))
                return "B";
            if (s.Contains("CONTROLLER2") || s.Contains("CHC") || s.Contains("DIMMC"))
                return "C";
            if (s.Contains("CONTROLLER3") || s.Contains("CHD") || s.Contains("DIMMD"))
                return "D";
            return "CH" + idx;
        }

        private static void ParseSmbiosMemory(byte[] raw, RamSummary summary)
        {
            // RawSMBIOSData header: byte 0 Used20CallingMethod, 1 Major, 2 Minor, 3 DmiRev, 4..7 Length
            int pos = 8;
            int end = raw.Length;
            while (pos + 4 <= end)
            {
                byte type = raw[pos];
                byte len = raw[pos + 1];
                if (len < 4 || pos + len > end) break;

                // Read string table following formatted section
                var strings = new List<string>();
                int strPos = pos + len;
                while (strPos < end)
                {
                    if (raw[strPos] == 0)
                    {
                        if (strPos + 1 < end && raw[strPos + 1] == 0)
                        {
                            strPos += 2;
                            break;
                        }
                        strPos++;
                        if (strings.Count == 0 && strPos < end && raw[strPos] == 0) { strPos++; break; }
                        continue;
                    }
                    int sStart = strPos;
                    while (strPos < end && raw[strPos] != 0) strPos++;
                    strings.Add(Encoding.ASCII.GetString(raw, sStart, strPos - sStart).Trim());
                    strPos++;
                    if (strPos < end && raw[strPos] == 0)
                    {
                        strPos++;
                        break;
                    }
                }

                if (type == 16 && len >= 0x0F) // Physical Memory Array
                {
                    byte use = raw[pos + 0x05]; // 0x03 = System memory
                    if (use == 0x03)
                    {
                        uint maxCapKb = BitConverter.ToUInt32(raw, pos + 0x07);
                        if (maxCapKb == 0x80000000 && len >= 0x17)
                        {
                            ulong extBytes = BitConverter.ToUInt64(raw, pos + 0x0F);
                            summary.MaxBoardGB += Math.Round(extBytes / 1073741824.0, 0);
                        }
                        else if (maxCapKb > 0)
                        {
                            summary.MaxBoardGB += Math.Round(maxCapKb / 1048576.0, 0);
                        }
                    }
                }
                else if (type == 17 && len >= 0x15) // Memory Device
                {
                    ushort sizeField = BitConverter.ToUInt16(raw, pos + 0x0C);
                    byte formFactor = raw[pos + 0x0E];
                    string devLocator = GetSmbiosString(strings, raw[pos + 0x10]);
                    string bankLocator = GetSmbiosString(strings, raw[pos + 0x11]);
                    byte memType = raw[pos + 0x12];
                    ushort typeDetail = len >= 0x15 ? BitConverter.ToUInt16(raw, pos + 0x13) : (ushort)0;
                    ushort speed = len >= 0x17 ? BitConverter.ToUInt16(raw, pos + 0x15) : (ushort)0;
                    string mfg = len >= 0x18 ? GetSmbiosString(strings, raw[pos + 0x17]) : "";
                    string serial = len >= 0x19 ? GetSmbiosString(strings, raw[pos + 0x18]) : "";
                    string part = len >= 0x1B ? GetSmbiosString(strings, raw[pos + 0x1A]) : "";
                    uint extSizeMb = len >= 0x20 ? BitConverter.ToUInt32(raw, pos + 0x1C) : 0;
                    ushort cfgSpeed = len >= 0x22 ? BitConverter.ToUInt16(raw, pos + 0x20) : speed;
                    byte memTech = len >= 0x29 ? raw[pos + 0x28] : (byte)0;

                    // Skip non-DRAM flash/ROM entries (e.g. BIOS Flash Type 0x07..0x0A)
                    if (memType == 0x09 || memType == 0x0A || devLocator.IndexOf("SYSTEM ROM", StringComparison.OrdinalIgnoreCase) >= 0)
                    {
                        pos = strPos;
                        continue;
                    }

                    double sizeGb = 0;
                    if (sizeField == 0 || sizeField == 0xFFFF)
                        sizeGb = 0;
                    else if (sizeField == 0x7FFF && extSizeMb > 0)
                        sizeGb = Math.Round((extSizeMb & 0x7FFFFFFFu) / 1024.0, 2);
                    else if ((sizeField & 0x8000) != 0) // in KB
                        sizeGb = Math.Round((sizeField & 0x7FFF) / 1048576.0, 2);
                    else // in MB
                        sizeGb = Math.Round(sizeField / 1024.0, 2);

                    bool populated = sizeGb > 0;
                    bool onboard = IsRamOnboard(formFactor, memType, devLocator, bankLocator, part, false);
                    if (cfgSpeed == 0) cfgSpeed = speed;

                    summary.Slots.Add(new RamSlotInfo
                    {
                        Locator = string.IsNullOrEmpty(devLocator) ? ("Slot " + (summary.Slots.Count + 1)) : devLocator,
                        Bank = bankLocator,
                        Populated = populated,
                        IsOnboard = onboard,
                        FormFactorName = GetSmbiosFormFactorName(formFactor, onboard),
                        MemoryTypeName = populated ? GetSmbiosMemTypeName(memType) : "—",
                        SizeGB = sizeGb,
                        SpeedMTs = speed,
                        ConfiguredSpeedMTs = cfgSpeed,
                        Manufacturer = populated ? NormalizeRamBrand(mfg, part) : "—",
                        PartNumber = populated ? CleanField(part) : "—",
                        SerialNumber = populated ? CleanField(serial) : "—"
                    });
                }
                else if (type == 127) // End-of-Table
                {
                    break;
                }

                pos = strPos;
            }
        }

        private static string GetSmbiosString(List<string> strings, byte idx)
        {
            if (idx == 0 || idx > strings.Count) return "";
            return strings[idx - 1];
        }

        private static bool IsRamOnboard(ushort formFactor, ushort memType, string locator, string bank, string part, bool isWmiCode)
        {
            string combined = ((locator ?? "") + " " + (bank ?? "")).ToUpperInvariant();
            if (combined.Contains("ONBOARD") || combined.Contains("ON-BOARD") || combined.Contains("SOLDER") ||
                combined.Contains("MEMORY DOWN") || combined.Contains("SYSTEM BOARD") || combined.Contains("BGA") ||
                combined.Contains("ROW OF CHIPS"))
                return true;

            // SMBIOS Form Factor: 0x0B = Row of chips, 0x05 = Chip, 0x06 = DIP, 0x0C = Proprietary, 0x10 = Die
            // WMI FormFactor uses slightly offset enum: 11 = Row of chips, 12 = SODIMM, 8 = DIMM
            if (!isWmiCode)
            {
                if (formFactor == 0x0B || formFactor == 0x05 || formFactor == 0x10) return true;
                if (formFactor == 0x09 || formFactor == 0x0D) // DIMM or SODIMM
                {
                    // Note: some laptop BIOSes lazily report SODIMM even for LPDDR5 soldered chips!
                    if (memType == 0x1D || memType == 0x1E || memType == 0x23) // LPDDR3, LPDDR4, LPDDR5
                        return true;
                    return false;
                }
            }
            else
            {
                if (formFactor == 11 || formFactor == 2 || formFactor == 5) return true;
                if (memType == 0x1D || memType == 0x1E || memType == 0x23) return true;
            }

            if (memType == 0x1D || memType == 0x1E || memType == 0x23)
                return true;

            return false;
        }

        private static string GetSmbiosFormFactorName(byte ff, bool onboard)
        {
            if (onboard) return "Onboard (BGA hàn main)";
            switch (ff)
            {
                case 0x09: return "DIMM (Rời · PC)";
                case 0x0D: return "SODIMM (Rời · Laptop)";
                case 0x0B: return "Onboard (Row of chips)";
                default: return "Khe cắm rời";
            }
        }

        private static string GetWmiFormFactorName(ushort ff, bool onboard)
        {
            if (onboard) return "Onboard (BGA hàn main)";
            if (ff == 12) return "SODIMM (Rời · Laptop)";
            if (ff == 8) return "DIMM (Rời · PC)";
            return "Khe cắm rời";
        }

        private static string GetSmbiosMemTypeName(byte mt)
        {
            switch (mt)
            {
                case 0x14: return "DDR";
                case 0x15: return "DDR2";
                case 0x18: return "DDR3";
                case 0x1A: return "DDR4";
                case 0x1D: return "LPDDR3";
                case 0x1E: return "LPDDR4 / LPDDR4X";
                case 0x22: return "DDR5";
                case 0x23: return "LPDDR5 / LPDDR5X";
                default: return "DRAM";
            }
        }

        private static string CleanField(string s)
        {
            if (string.IsNullOrWhiteSpace(s)) return "—";
            string t = s.Trim();
            if (t.Equals("Unknown", StringComparison.OrdinalIgnoreCase) ||
                t.Equals("Not Specified", StringComparison.OrdinalIgnoreCase) ||
                t.Equals("To Be Filled By O.E.M.", StringComparison.OrdinalIgnoreCase) ||
                t.Equals("00000000", StringComparison.OrdinalIgnoreCase))
                return "—";
            return t;
        }

        public static string NormalizeRamBrand(string mfg, string part)
        {
            string m = (mfg ?? "").Trim();
            string u = m.ToUpperInvariant().Replace("0X", "");
            // Decode common raw JEDEC Hex IDs reported by BIOSes
            if (u.Contains("80CE") || u.Contains("00CE") || u.Contains("SAMSUNG")) return "Samsung";
            if (u.Contains("80AD") || u.Contains("00AD") || u.Contains("HYNIX")) return "SK Hynix";
            if (u.Contains("802C") || u.Contains("002C") || u.Contains("MICRON")) return "Micron";
            if (u.Contains("859B") || u.Contains("059B") || u.Contains("CRUCIAL")) return "Crucial (Micron)";
            if (u.Contains("0198") || u.Contains("KINGSTON")) return "Kingston";
            if (u.Contains("04CD") || u.Contains("G.SKILL") || u.Contains("G SKILL") || u.Contains("GSKILL")) return "G.Skill";
            if (u.Contains("04CB") || u.Contains("A-DATA") || u.Contains("ADATA")) return "ADATA";
            if (u.Contains("029E") || u.Contains("CORSAIR")) return "Corsair";
            if (u.Contains("04EF") || u.Contains("TEAMGROUP") || u.Contains("TEAM")) return "TeamGroup";
            if (u.Contains("014F") || u.Contains("TRANSCEND")) return "Transcend";
            if (u.Contains("017A") || u.Contains("APACER")) return "Apacer";
            if (u.Contains("8551") || u.Contains("LEXAR")) return "Lexar";
            if (u.Contains("07F7") || u.Contains("CXMT") || u.Contains("CHANGXIN")) return "CXMT";
            if (u.Contains("86F1") || u.Contains("NANYA") || u.Contains("830B")) return "Nanya";
            if (u.Contains("02FE") || u.Contains("ELPIDA")) return "Elpida";
            if (u.Contains("8A94") || u.Contains("PATRIOT") || u.Contains("8502")) return "Patriot";
            if (u.Contains("KINGMAX")) return "Kingmax";
            if (u.Contains("SILICON POWER")) return "Silicon Power";

            // Infer from part number prefix if BIOS left Manufacturer blank/Unknown
            string p = (part ?? "").Trim().ToUpperInvariant();
            if (string.IsNullOrEmpty(m) || u == "UNKNOWN" || u == "0000")
            {
                if (p.StartsWith("M471") || p.StartsWith("M378") || p.StartsWith("M425") || p.StartsWith("K4") || p.StartsWith("K3")) return "Samsung";
                if (p.StartsWith("HMA") || p.StartsWith("HMCG") || p.StartsWith("HMT") || p.StartsWith("H9H") || p.StartsWith("H58")) return "SK Hynix";
                if (p.StartsWith("MTA") || p.StartsWith("MT4") || p.StartsWith("MT5") || p.StartsWith("MT6")) return "Micron";
                if (p.StartsWith("CT")) return "Crucial";
                if (p.StartsWith("KF") || p.StartsWith("KVR") || p.StartsWith("HX")) return "Kingston";
                if (p.StartsWith("F4-") || p.StartsWith("F5-")) return "G.Skill";
                if (p.StartsWith("AX4") || p.StartsWith("AX5") || p.StartsWith("AD4") || p.StartsWith("AD5")) return "ADATA";
                if (p.StartsWith("CMK") || p.StartsWith("CMW") || p.StartsWith("CMH") || p.StartsWith("CMS")) return "Corsair";
            }

            return CleanField(m);
        }

        // ===================== 2. BATTERY WIN32 IOCTL (DESIGN VS FULL CAPACITY, CYCLES, WATTAGE) =====================
        private static Guid GUID_DEVCLASS_BATTERY = new Guid(0x72631e54, 0x78a4, 0x11d0, 0xbc, 0xf7, 0x00, 0xaa, 0x00, 0xb7, 0xb3, 0x2a);
        private const uint DIGCF_PRESENT = 0x02;
        private const uint DIGCF_DEVICEINTERFACE = 0x10;
        private const uint IOCTL_BATTERY_QUERY_TAG = 0x00294040;
        private const uint IOCTL_BATTERY_QUERY_INFORMATION = 0x00294044;
        private const uint IOCTL_BATTERY_QUERY_STATUS = 0x0029404C;

        [StructLayout(LayoutKind.Sequential)]
        private struct SP_DEVICE_INTERFACE_DATA
        {
            public int cbSize;
            public Guid InterfaceClassGuid;
            public int Flags;
            public IntPtr Reserved;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct BATTERY_QUERY_INFORMATION
        {
            public uint BatteryTag;
            public int InformationLevel;
            public int AtRate;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct BATTERY_INFORMATION
        {
            public uint Capabilities;
            public byte Technology;
            [MarshalAs(UnmanagedType.ByValArray, SizeConst = 3)]
            public byte[] Reserved;
            [MarshalAs(UnmanagedType.ByValArray, SizeConst = 4)]
            public byte[] Chemistry;
            public uint DesignedCapacity;
            public uint FullChargedCapacity;
            public uint DefaultAlert1;
            public uint DefaultAlert2;
            public uint CriticalBias;
            public uint CycleCount;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct BATTERY_WAIT_STATUS
        {
            public uint BatteryTag;
            public uint Timeout;
            public uint PowerState;
            public uint LowCapacity;
            public uint HighCapacity;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct BATTERY_STATUS
        {
            public uint PowerState;
            public uint Capacity;
            public uint Voltage;
            public int Rate;
        }

        [StructLayout(LayoutKind.Sequential)]
        public struct SYSTEM_POWER_STATUS
        {
            public byte ACLineStatus;
            public byte BatteryFlag;
            public byte BatteryLifePercent;
            public byte SystemStatusFlag;
            public int BatteryLifeTime;
            public int BatteryFullLifeTime;
        }

        [DllImport("kernel32.dll")]
        public static extern bool GetSystemPowerStatus(out SYSTEM_POWER_STATUS sps);

        [DllImport("setupapi.dll", CharSet = CharSet.Auto, SetLastError = true)]
        private static extern IntPtr SetupDiGetClassDevs(ref Guid ClassGuid, IntPtr Enumerator, IntPtr hwndParent, uint Flags);

        [DllImport("setupapi.dll", SetLastError = true)]
        private static extern bool SetupDiEnumDeviceInterfaces(IntPtr hDevInfo, IntPtr devInfo, ref Guid interfaceClassGuid, uint memberIndex, ref SP_DEVICE_INTERFACE_DATA deviceInterfaceData);

        [DllImport("setupapi.dll", CharSet = CharSet.Auto, SetLastError = true)]
        private static extern bool SetupDiGetDeviceInterfaceDetail(IntPtr hDevInfo, ref SP_DEVICE_INTERFACE_DATA deviceInterfaceData, IntPtr deviceInterfaceDetailData, uint deviceInterfaceDetailDataSize, out uint requiredSize, IntPtr deviceInfoData);

        [DllImport("setupapi.dll", SetLastError = true)]
        private static extern bool SetupDiDestroyDeviceInfoList(IntPtr DeviceInfoSet);

        [DllImport("kernel32.dll", CharSet = CharSet.Auto, SetLastError = true)]
        private static extern SafeFileHandle CreateFile(string lpFileName, uint dwDesiredAccess, uint dwShareMode, IntPtr lpSecurityAttributes, uint dwCreationDisposition, uint dwFlagsAndAttributes, IntPtr hTemplateFile);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool DeviceIoControl(SafeFileHandle hDevice, uint dwIoControlCode, IntPtr lpInBuffer, uint nInBufferSize, IntPtr lpOutBuffer, uint nOutBufferSize, out uint lpBytesReturned, IntPtr lpOverlapped);

        public static BatteryDetail ReadBattery()
        {
            var bat = new BatteryDetail();
            bool sysAcOnline = false;
            SYSTEM_POWER_STATUS sps;
            if (GetSystemPowerStatus(out sps))
            {
                sysAcOnline = sps.ACLineStatus == 1;
                bat.AcOnline = sysAcOnline;
            }

            var units = new List<BatteryDetail>();
            IntPtr hDev = SetupDiGetClassDevs(ref GUID_DEVCLASS_BATTERY, IntPtr.Zero, IntPtr.Zero, DIGCF_PRESENT | DIGCF_DEVICEINTERFACE);
            if (hDev != IntPtr.Zero && hDev != new IntPtr(-1))
            {
                try
                {
                    for (uint idx = 0; idx < 8; idx++)
                    {
                        var did = new SP_DEVICE_INTERFACE_DATA();
                        did.cbSize = Marshal.SizeOf(typeof(SP_DEVICE_INTERFACE_DATA));
                        if (!SetupDiEnumDeviceInterfaces(hDev, IntPtr.Zero, ref GUID_DEVCLASS_BATTERY, idx, ref did))
                            break;

                        uint reqSize = 0;
                        SetupDiGetDeviceInterfaceDetail(hDev, ref did, IntPtr.Zero, 0, out reqSize, IntPtr.Zero);
                        if (reqSize == 0) continue;

                        IntPtr detailBuf = Marshal.AllocHGlobal((int)reqSize);
                        try
                        {
                            // cbSize is 8 on x64, 6 on x86 for SP_DEVICE_INTERFACE_DETAIL_DATA_W
                            Marshal.WriteInt32(detailBuf, IntPtr.Size == 8 ? 8 : (4 + Marshal.SystemDefaultCharSize));
                            if (SetupDiGetDeviceInterfaceDetail(hDev, ref did, detailBuf, reqSize, out reqSize, IntPtr.Zero))
                            {
                                string devPath = Marshal.PtrToStringAuto(IntPtr.Add(detailBuf, 4));
                                var unit = new BatteryDetail { AcOnline = sysAcOnline };
                                if (QuerySingleBatteryDevice(devPath, unit))
                                {
                                    unit.Index = units.Count + 1;
                                    units.Add(unit);
                                }
                            }
                        }
                        finally
                        {
                            Marshal.FreeHGlobal(detailBuf);
                        }
                    }
                }
                finally
                {
                    SetupDiDestroyDeviceInfoList(hDev);
                }
            }

            if (units.Count == 1)
            {
                var u = units[0];
                bat.Index = 1;
                bat.HasBattery = u.HasBattery;
                bat.IsCharging = u.IsCharging;
                bat.IsDischarging = u.IsDischarging;
                bat.AcOnline = u.AcOnline || sysAcOnline;
                bat.DesignCapacityMwh = u.DesignCapacityMwh;
                bat.FullChargeCapacityMwh = u.FullChargeCapacityMwh;
                bat.CurrentCapacityMwh = u.CurrentCapacityMwh;
                bat.HealthPct = u.HealthPct;
                bat.ChargePct = u.ChargePct;
                bat.CycleCount = u.CycleCount;
                bat.VoltageV = u.VoltageV;
                bat.RateWatts = u.RateWatts;
                bat.Chemistry = u.Chemistry;
                bat.Manufacturer = u.Manufacturer;
                bat.DeviceName = u.DeviceName;
                bat.SerialNumber = u.SerialNumber;
                bat.StatusText = u.StatusText;
                bat.Units = units;
            }
            else if (units.Count > 1)
            {
                bat.HasBattery = true;
                bat.Units = units;
                bool anyAc = sysAcOnline;
                bool anyChg = false;
                bool anyDis = false;
                double signedWatts = 0;
                double activeVolt = 0;
                double voltSum = 0;
                int voltCnt = 0;
                int maxCycles = 0;
                var makers = new List<string>();
                var chems = new List<string>();
                var names = new List<string>();
                var serials = new List<string>();

                foreach (var u in units)
                {
                    bat.DesignCapacityMwh += u.DesignCapacityMwh;
                    bat.FullChargeCapacityMwh += u.FullChargeCapacityMwh;
                    bat.CurrentCapacityMwh += u.CurrentCapacityMwh;
                    if (u.AcOnline) anyAc = true;
                    if (u.IsCharging)
                    {
                        anyChg = true;
                        signedWatts += u.RateWatts;
                        if (u.VoltageV > 0 && activeVolt <= 0) activeVolt = u.VoltageV;
                    }
                    else if (u.IsDischarging)
                    {
                        anyDis = true;
                        signedWatts -= u.RateWatts;
                        if (u.VoltageV > 0 && activeVolt <= 0) activeVolt = u.VoltageV;
                    }
                    if (u.VoltageV > 0) { voltSum += u.VoltageV; voltCnt++; }
                    if (u.CycleCount > maxCycles) maxCycles = u.CycleCount;
                    if (!string.IsNullOrWhiteSpace(u.Manufacturer) && u.Manufacturer != "—" && !makers.Contains(u.Manufacturer)) makers.Add(u.Manufacturer);
                    if (!string.IsNullOrWhiteSpace(u.Chemistry) && u.Chemistry != "—" && !chems.Contains(u.Chemistry)) chems.Add(u.Chemistry);
                    if (!string.IsNullOrWhiteSpace(u.DeviceName) && u.DeviceName != "—") names.Add(u.DeviceName);
                    if (!string.IsNullOrWhiteSpace(u.SerialNumber) && u.SerialNumber != "—") serials.Add(u.SerialNumber);
                }

                bat.AcOnline = anyAc;
                bat.IsCharging = anyChg && signedWatts >= 0;
                bat.IsDischarging = anyDis && !bat.IsCharging;
                bat.RateWatts = Math.Round(Math.Abs(signedWatts), 2);
                bat.VoltageV = activeVolt > 0 ? activeVolt : (voltCnt > 0 ? Math.Round(voltSum / voltCnt, 2) : 0);
                bat.CycleCount = maxCycles;
                if (bat.DesignCapacityMwh > 0 && bat.FullChargeCapacityMwh > 0)
                    bat.HealthPct = Math.Round(bat.FullChargeCapacityMwh * 100.0 / bat.DesignCapacityMwh, 1);
                if (bat.FullChargeCapacityMwh > 0)
                    bat.ChargePct = Math.Min(100.0, Math.Round(bat.CurrentCapacityMwh * 100.0 / bat.FullChargeCapacityMwh, 1));

                bat.Manufacturer = makers.Count > 0 ? string.Join(" / ", makers.ToArray()) : "—";
                bat.Chemistry = chems.Count > 0 ? string.Join(" / ", chems.ToArray()) : "—";
                bat.DeviceName = units.Count + " viên pin" + (names.Count > 0 ? " (" + string.Join(" + ", names.ToArray()) + ")" : "");
                bat.SerialNumber = serials.Count > 0 ? string.Join(" / ", serials.ToArray()) : "—";
                bat.StatusText = bat.IsCharging ? ("Đang sạc (AC) · " + units.Count + " pin")
                               : bat.IsDischarging ? ("Đang xả pin · " + units.Count + " pin")
                               : bat.AcOnline ? ("Cắm sạc · Đã đầy / Bảo vệ pin (" + units.Count + " pin)")
                               : ("Đang dùng pin · " + units.Count + " pin");
            }
            else
            {
                bat.StatusText = "Máy bàn (Desktop PC — Nguồn điện trực tiếp AC, không có pin)";
            }
            return bat;
        }

        private static bool QuerySingleBatteryDevice(string path, BatteryDetail bat)
        {
            using (var hFile = CreateFile(path, 0xC0000000u, 3, IntPtr.Zero, 3, 0x80, IntPtr.Zero))
            {
                if (hFile.IsInvalid) return false;

                IntPtr inWait = Marshal.AllocHGlobal(4);
                IntPtr outTag = Marshal.AllocHGlobal(4);
                try
                {
                    Marshal.WriteInt32(inWait, 0);
                    uint ret;
                    if (!DeviceIoControl(hFile, IOCTL_BATTERY_QUERY_TAG, inWait, 4, outTag, 4, out ret, IntPtr.Zero))
                        return false;
                    uint tag = (uint)Marshal.ReadInt32(outTag);
                    if (tag == 0) return false;

                    // Query BATTERY_INFORMATION (Level = 0)
                    var qi = new BATTERY_QUERY_INFORMATION { BatteryTag = tag, InformationLevel = 0, AtRate = 0 };
                    int qiSize = Marshal.SizeOf(typeof(BATTERY_QUERY_INFORMATION));
                    int biSize = Marshal.SizeOf(typeof(BATTERY_INFORMATION));
                    IntPtr pQi = Marshal.AllocHGlobal(qiSize);
                    IntPtr pBi = Marshal.AllocHGlobal(biSize);
                    try
                    {
                        Marshal.StructureToPtr(qi, pQi, false);
                        if (DeviceIoControl(hFile, IOCTL_BATTERY_QUERY_INFORMATION, pQi, (uint)qiSize, pBi, (uint)biSize, out ret, IntPtr.Zero))
                        {
                            var bi = (BATTERY_INFORMATION)Marshal.PtrToStructure(pBi, typeof(BATTERY_INFORMATION));
                            // Bit 31 (0x80000000) SYSTEM_BATTERY
                            if ((bi.Capabilities & 0x80000000u) == 0) return false;

                            bat.HasBattery = true;
                            bat.DesignCapacityMwh = (int)bi.DesignedCapacity;
                            bat.FullChargeCapacityMwh = (int)bi.FullChargedCapacity;
                            bat.CycleCount = (int)bi.CycleCount;
                            string chem = Encoding.ASCII.GetString(bi.Chemistry ?? new byte[0]).Trim('\0', ' ');
                            bat.Chemistry = FormatBatteryChem(chem);
                        }
                    }
                    finally
                    {
                        Marshal.FreeHGlobal(pQi);
                        Marshal.FreeHGlobal(pBi);
                    }

                    if (!bat.HasBattery) return false;

                    // Strings: BatteryDeviceName = 4, BatteryManufactureName = 6, BatterySerialNumber = 8
                    bat.DeviceName = QueryBatteryString(hFile, tag, 4);
                    bat.Manufacturer = QueryBatteryString(hFile, tag, 6);
                    bat.SerialNumber = QueryBatteryString(hFile, tag, 8);

                    // Query BATTERY_STATUS
                    var ws = new BATTERY_WAIT_STATUS { BatteryTag = tag };
                    int wsSize = Marshal.SizeOf(typeof(BATTERY_WAIT_STATUS));
                    int bsSize = Marshal.SizeOf(typeof(BATTERY_STATUS));
                    IntPtr pWs = Marshal.AllocHGlobal(wsSize);
                    IntPtr pBs = Marshal.AllocHGlobal(bsSize);
                    try
                    {
                        Marshal.StructureToPtr(ws, pWs, false);
                        if (DeviceIoControl(hFile, IOCTL_BATTERY_QUERY_STATUS, pWs, (uint)wsSize, pBs, (uint)bsSize, out ret, IntPtr.Zero))
                        {
                            var bs = (BATTERY_STATUS)Marshal.PtrToStructure(pBs, typeof(BATTERY_STATUS));
                            bat.AcOnline = (bs.PowerState & 0x01) != 0 || bat.AcOnline;
                            bat.IsDischarging = (bs.PowerState & 0x02) != 0;
                            bat.IsCharging = (bs.PowerState & 0x04) != 0;
                            if (bs.Capacity != 0xFFFFFFFF) bat.CurrentCapacityMwh = (int)bs.Capacity;
                            if (bs.Voltage != 0xFFFFFFFF) bat.VoltageV = Math.Round(bs.Voltage / 1000.0, 2);
                            if (bs.Rate != unchecked((int)0x80000000))
                                bat.RateWatts = Math.Round(Math.Abs(bs.Rate) / 1000.0, 2);
                        }
                    }
                    finally
                    {
                        Marshal.FreeHGlobal(pWs);
                        Marshal.FreeHGlobal(pBs);
                    }

                    if (bat.DesignCapacityMwh > 0 && bat.FullChargeCapacityMwh > 0)
                        bat.HealthPct = Math.Round(bat.FullChargeCapacityMwh * 100.0 / bat.DesignCapacityMwh, 1);
                    if (bat.FullChargeCapacityMwh > 0)
                        bat.ChargePct = Math.Min(100.0, Math.Round(bat.CurrentCapacityMwh * 100.0 / bat.FullChargeCapacityMwh, 1));

                    bat.StatusText = bat.IsCharging ? "Đang sạc (AC)"
                                   : bat.IsDischarging ? "Đang xả pin"
                                   : bat.AcOnline ? "Cắm sạc · Đã đầy / Bảo vệ pin"
                                   : "Đang dùng pin";
                    return true;
                }
                finally
                {
                    Marshal.FreeHGlobal(inWait);
                    Marshal.FreeHGlobal(outTag);
                }
            }
        }

        private static string QueryBatteryString(SafeFileHandle hFile, uint tag, int level)
        {
            var qi = new BATTERY_QUERY_INFORMATION { BatteryTag = tag, InformationLevel = level, AtRate = 0 };
            int qiSize = Marshal.SizeOf(typeof(BATTERY_QUERY_INFORMATION));
            IntPtr pQi = Marshal.AllocHGlobal(qiSize);
            IntPtr pOut = Marshal.AllocHGlobal(512);
            try
            {
                Marshal.StructureToPtr(qi, pQi, false);
                uint ret;
                if (DeviceIoControl(hFile, IOCTL_BATTERY_QUERY_INFORMATION, pQi, (uint)qiSize, pOut, 512, out ret, IntPtr.Zero) && ret > 2)
                {
                    string s = Marshal.PtrToStringUni(pOut);
                    return string.IsNullOrWhiteSpace(s) ? "—" : s.Trim();
                }
            }
            catch { }
            finally
            {
                Marshal.FreeHGlobal(pQi);
                Marshal.FreeHGlobal(pOut);
            }
            return "—";
        }

        private static string FormatBatteryChem(string c)
        {
            switch ((c ?? "").ToUpperInvariant())
            {
                case "LION":
                case "LI-I": return "Lithium-Ion (Li-ion)";
                case "LIP":
                case "LIPO": return "Lithium-Polymer (Li-Poly)";
                case "PBAC": return "Lead Acid";
                case "NIMH": return "NiMH";
                default: return string.IsNullOrEmpty(c) ? "Lithium-Ion" : c;
            }
        }

        // ===================== 3. DISPLAY ENUMERATION + MAX HZ + RAW EDID PARSER =====================
        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Ansi)]
        private struct DISPLAY_DEVICE
        {
            public int cb;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)]
            public string DeviceName;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)]
            public string DeviceString;
            public int StateFlags;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)]
            public string DeviceID;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)]
            public string DeviceKey;
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Ansi)]
        private struct DEVMODE
        {
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)]
            public string dmDeviceName;
            public short dmSpecVersion;
            public short dmDriverVersion;
            public short dmSize;
            public short dmDriverExtra;
            public int dmFields;
            public int dmPositionX;
            public int dmPositionY;
            public int dmDisplayOrientation;
            public int dmDisplayFixedOutput;
            public short dmColor;
            public short dmDuplex;
            public short dmYResolution;
            public short dmTTOption;
            public short dmCollate;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)]
            public string dmFormName;
            public short dmLogPixels;
            public int dmBitsPerPel;
            public int dmPelsWidth;
            public int dmPelsHeight;
            public int dmDisplayFlags;
            public int dmDisplayFrequency;
            public int dmICMMethod;
            public int dmICMIntent;
            public int dmMediaType;
            public int dmDitherType;
            public int dmReserved1;
            public int dmReserved2;
            public int dmPanningWidth;
            public int dmPanningHeight;
        }

        [DllImport("user32.dll", CharSet = CharSet.Ansi)]
        private static extern bool EnumDisplayDevices(string lpDevice, uint iDevNum, ref DISPLAY_DEVICE lpDisplayDevice, uint dwFlags);

        [DllImport("user32.dll", CharSet = CharSet.Ansi)]
        private static extern bool EnumDisplaySettingsEx(string lpszDeviceName, int iModeNum, ref DEVMODE lpDevMode, uint dwFlags);

        [DllImport("user32.dll", CharSet = CharSet.Ansi)]
        private static extern int ChangeDisplaySettingsEx(string lpszDeviceName, ref DEVMODE lpDevMode, IntPtr hwnd, uint dwflags, IntPtr lParam);

        [DllImport("user32.dll")]
        private static extern int GetSystemMetrics(int nIndex);

        [DllImport("gdi32.dll")]
        private static extern int GetDeviceCaps(IntPtr hdc, int nIndex);

        [DllImport("user32.dll")]
        private static extern IntPtr GetDC(IntPtr hWnd);

        [DllImport("user32.dll")]
        private static extern int ReleaseDC(IntPtr hWnd, IntPtr hDC);

        private const int ENUM_CURRENT_SETTINGS = -1;
        private const int SM_MAXIMUMTOUCHES = 95;

        public static List<DisplayDetail> ReadDisplays()
        {
            var list = new List<DisplayDetail>();
            var edidMap = ReadAllActiveEdids();
            int maxTouches = 0;
            try { maxTouches = GetSystemMetrics(SM_MAXIMUMTOUCHES); } catch { }

            int dpiScale = 100;
            try
            {
                IntPtr hdc = GetDC(IntPtr.Zero);
                if (hdc != IntPtr.Zero)
                {
                    int logPix = GetDeviceCaps(hdc, 88); // LOGPIXELSX
                    if (logPix > 0) dpiScale = (int)Math.Round(logPix * 100.0 / 96.0);
                    ReleaseDC(IntPtr.Zero, hdc);
                }
            }
            catch { }

            for (uint i = 0; i < 16; i++)
            {
                var dd = new DISPLAY_DEVICE { cb = Marshal.SizeOf(typeof(DISPLAY_DEVICE)) };
                if (!EnumDisplayDevices(null, i, ref dd, 0)) break;
                if ((dd.StateFlags & 0x01) == 0) continue; // DISPLAY_DEVICE_ATTACHED_TO_DESKTOP

                var monDev = new DISPLAY_DEVICE { cb = Marshal.SizeOf(typeof(DISPLAY_DEVICE)) };
                EnumDisplayDevices(dd.DeviceName, 0, ref monDev, 0);

                var cur = new DEVMODE { dmSize = (short)Marshal.SizeOf(typeof(DEVMODE)) };
                if (!EnumDisplaySettingsEx(dd.DeviceName, ENUM_CURRENT_SETTINGS, ref cur, 0)) continue;

                int maxW = cur.dmPelsWidth, maxH = cur.dmPelsHeight, maxHz = cur.dmDisplayFrequency;
                long maxPixels = (long)maxW * maxH;
                var modePairs = new Dictionary<string, int>();
                var resHzMap = new Dictionary<string, HashSet<int>>();

                for (int m = 0; m < 2000; m++)
                {
                    var dm = new DEVMODE { dmSize = (short)Marshal.SizeOf(typeof(DEVMODE)) };
                    if (!EnumDisplaySettingsEx(dd.DeviceName, m, ref dm, 0)) break;
                    if (dm.dmPelsWidth < 640 || dm.dmPelsHeight < 480 || dm.dmDisplayFrequency < 23) continue;

                    long px = (long)dm.dmPelsWidth * dm.dmPelsHeight;
                    if (px > maxPixels)
                    {
                        maxPixels = px;
                        maxW = dm.dmPelsWidth;
                        maxH = dm.dmPelsHeight;
                    }
                    if (dm.dmDisplayFrequency > maxHz)
                        maxHz = dm.dmDisplayFrequency;

                    string key = dm.dmPelsWidth + "×" + dm.dmPelsHeight + " @ " + dm.dmDisplayFrequency + " Hz";
                    modePairs[key] = dm.dmDisplayFrequency;

                    string rKey = dm.dmPelsWidth + "x" + dm.dmPelsHeight;
                    HashSet<int> hzSet;
                    if (!resHzMap.TryGetValue(rKey, out hzSet))
                    {
                        hzSet = new HashSet<int>();
                        resHzMap[rKey] = hzSet;
                    }
                    hzSet.Add(dm.dmDisplayFrequency);
                }

                // Ensure current mode is present in map
                string curRKey = cur.dmPelsWidth + "x" + cur.dmPelsHeight;
                if (!resHzMap.ContainsKey(curRKey)) resHzMap[curRKey] = new HashSet<int>();
                resHzMap[curRKey].Add(cur.dmDisplayFrequency);

                var allModes = new List<Dictionary<string, object>>();
                foreach (var kv in resHzMap)
                {
                    var parts = kv.Key.Split('x');
                    int rw = int.Parse(parts[0]);
                    int rh = int.Parse(parts[1]);
                    var hzList = new List<int>(kv.Value);
                    hzList.Sort((a, b) => b.CompareTo(a));
                    allModes.Add(new Dictionary<string, object>
                    {
                        { "w", rw },
                        { "h", rh },
                        { "hz", hzList }
                    });
                }
                allModes.Sort((a, b) =>
                {
                    long pa = (long)(int)a["w"] * (int)a["h"];
                    long pb = (long)(int)b["w"] * (int)b["h"];
                    if (pa != pb) return pb.CompareTo(pa);
                    return ((int)b["w"]).CompareTo((int)a["w"]);
                });

                // Max Hz specifically at native/max resolution
                int maxHzNative = cur.dmDisplayFrequency;
                for (int m = 0; m < 2000; m++)
                {
                    var dm = new DEVMODE { dmSize = (short)Marshal.SizeOf(typeof(DEVMODE)) };
                    if (!EnumDisplaySettingsEx(dd.DeviceName, m, ref dm, 0)) break;
                    if (dm.dmPelsWidth == maxW && dm.dmPelsHeight == maxH && dm.dmDisplayFrequency > maxHzNative)
                        maxHzNative = dm.dmDisplayFrequency;
                }

                // Match EDID by hardware ID token if possible
                EdidParsed edid = MatchEdid(monDev.DeviceID, edidMap, list.Count);

                double diagIn = edid != null ? edid.DiagonalInches : 0;
                int ppi = 0;
                if (diagIn > 4 && maxW > 0)
                    ppi = (int)Math.Round(Math.Sqrt((double)maxW * maxW + (double)maxH * maxH) / diagIn);

                var topModes = new List<string>(modePairs.Keys);
                topModes.Sort((a, b) =>
                {
                    int pa = ParseFirstInt(a), pb = ParseFirstInt(b);
                    if (pa != pb) return pb.CompareTo(pa);
                    return modePairs[b].CompareTo(modePairs[a]);
                });
                if (topModes.Count > 12) topModes.RemoveRange(12, topModes.Count - 12);

                string friendly = (edid != null && !string.IsNullOrEmpty(edid.MonitorName)) ? edid.MonitorName
                                : !string.IsNullOrWhiteSpace(monDev.DeviceString) ? monDev.DeviceString
                                : "Màn hình hiển thị";

                list.Add(new DisplayDetail
                {
                    DeviceName = dd.DeviceName,
                    FriendlyName = friendly,
                    EdidCode = edid != null ? edid.ProductCode : ExtractPnPId(monDev.DeviceID),
                    Manufacturer = edid != null ? edid.Manufacturer : "—",
                    PanelYearWeek = edid != null ? edid.YearWeek : "—",
                    IsPrimary = (dd.StateFlags & 0x04) != 0,
                    IsInternal = (edid != null && edid.IsInternalPanel) || (monDev.DeviceID ?? "").IndexOf("BOE", StringComparison.OrdinalIgnoreCase) >= 0 || (monDev.DeviceID ?? "").IndexOf("AUO", StringComparison.OrdinalIgnoreCase) >= 0 || (monDev.DeviceID ?? "").IndexOf("LGD", StringComparison.OrdinalIgnoreCase) >= 0 || (monDev.DeviceID ?? "").IndexOf("CMN", StringComparison.OrdinalIgnoreCase) >= 0,
                    CurrentWidth = cur.dmPelsWidth,
                    CurrentHeight = cur.dmPelsHeight,
                    CurrentHz = cur.dmDisplayFrequency,
                    MaxWidth = maxW,
                    MaxHeight = maxH,
                    MaxHz = maxHz,
                    MaxHzAtNative = maxHzNative,
                    DiagonalInches = diagIn,
                    Ppi = ppi,
                    BitDepth = (edid != null && edid.BitDepth > 0) ? edid.BitDepth : 8,
                    ScalePct = dpiScale,
                    MaxTouchPoints = maxTouches,
                    HasColorGamut = edid != null && edid.HasColorGamut,
                    SrgbCoverage = edid != null ? edid.SrgbCoverage : 0,
                    SrgbVolume = edid != null ? edid.SrgbVolume : 0,
                    DciP3Coverage = edid != null ? edid.DciP3Coverage : 0,
                    DciP3Volume = edid != null ? edid.DciP3Volume : 0,
                    AdobeRgbCoverage = edid != null ? edid.AdobeRgbCoverage : 0,
                    NtscCoverage = edid != null ? edid.NtscCoverage : 0,
                    NtscVolume = edid != null ? edid.NtscVolume : 0,
                    WhitePointK = edid != null ? edid.WhitePointK : 0,
                    ColorGrade = (edid != null && !string.IsNullOrEmpty(edid.ColorGrade)) ? edid.ColorGrade : "Không khai báo trong EDID",
                    ChromaticityText = edid != null ? edid.ChromaticityText : "",
                    RedX = edid != null ? edid.RedX : 0,
                    RedY = edid != null ? edid.RedY : 0,
                    GreenX = edid != null ? edid.GreenX : 0,
                    GreenY = edid != null ? edid.GreenY : 0,
                    BlueX = edid != null ? edid.BlueX : 0,
                    BlueY = edid != null ? edid.BlueY : 0,
                    WhiteX = edid != null ? edid.WhiteX : 0,
                    WhiteY = edid != null ? edid.WhiteY : 0,
                    RegKeyPath = edid != null ? edid.RegKeyPath : "",
                    HasEdidOverride = edid != null && edid.HasEdidOverride,
                    SupportedModes = topModes,
                    AllModes = allModes
                });
            }
            return list;
        }

        private const uint CDS_UPDATEREGISTRY = 0x00000001u;

        public static bool ApplyDisplayMode(string deviceName, int width, int height, int hz, bool persist, out int prevW, out int prevH, out int prevHz, out string msg)
        {
            prevW = 0; prevH = 0; prevHz = 0; msg = "";
            try
            {
                if (string.IsNullOrWhiteSpace(deviceName))
                {
                    msg = "Thiếu tên thiết bị màn hình.";
                    return false;
                }
                var cur = new DEVMODE { dmSize = (short)Marshal.SizeOf(typeof(DEVMODE)) };
                if (!EnumDisplaySettingsEx(deviceName, ENUM_CURRENT_SETTINGS, ref cur, 0))
                {
                    msg = "Không tìm thấy màn hình " + deviceName;
                    return false;
                }
                prevW = cur.dmPelsWidth;
                prevH = cur.dmPelsHeight;
                prevHz = cur.dmDisplayFrequency;

                DEVMODE matched = new DEVMODE();
                bool found = false;
                for (int m = 0; m < 2500; m++)
                {
                    var dm = new DEVMODE { dmSize = (short)Marshal.SizeOf(typeof(DEVMODE)) };
                    if (!EnumDisplaySettingsEx(deviceName, m, ref dm, 0)) break;
                    if (dm.dmPelsWidth == width && dm.dmPelsHeight == height && dm.dmDisplayFrequency == hz)
                    {
                        if (!found || dm.dmBitsPerPel >= matched.dmBitsPerPel)
                        {
                            matched = dm;
                            found = true;
                        }
                    }
                }
                if (!found)
                {
                    msg = string.Format("Màn hình không hỗ trợ sẵn chế độ {0}×{1} @ {2} Hz. Hãy dùng mục Custom EDID bên dưới nếu muốn thêm chế độ ngoài danh sách.", width, height, hz);
                    return false;
                }

                // Preserve display position & orientation if multi-monitor
                matched.dmPositionX = cur.dmPositionX;
                matched.dmPositionY = cur.dmPositionY;
                matched.dmDisplayOrientation = cur.dmDisplayOrientation;

                int r = ChangeDisplaySettingsEx(deviceName, ref matched, IntPtr.Zero, persist ? CDS_UPDATEREGISTRY : 0u, IntPtr.Zero);
                if (r == 0)
                {
                    msg = string.Format("Đã áp dụng {0}×{1} @ {2} Hz{3}.", width, height, hz, persist ? " (đã lưu cố định)" : " (tạm thời)");
                    return true;
                }
                msg = "Driver màn hình từ chối chuyển chế độ (mã lỗi " + r + ").";
                return false;
            }
            catch (Exception ex)
            {
                msg = ex.Message;
                return false;
            }
        }

        private static byte[] BuildCvtRbDtd(int width, int height, int hz, byte[] origEdid, out double pixelClockMhz, out string err)
        {
            pixelClockMhz = 0;
            err = "";
            if (width < 640 || width > 7680 || height < 480 || height > 4320 || hz < 24 || hz > 360)
            {
                err = "Thông số vượt giới hạn an toàn (Rộng: 640–7680, Cao: 480–4320, Hz: 24–360).";
                return null;
            }
            // EDID horizontal active must be divisible by 8
            width = (width / 8) * 8;

            // Standard VESA CVT-RB (Reduced Blanking) timing
            int hFrontPorch = 48;
            int hSyncWidth = 32;
            int hBlank = 160;
            int hTotal = width + hBlank;

            int vFrontPorch = 3;
            int vSyncWidth = 5;
            int vBlank = Math.Max(31, (int)Math.Ceiling(height * 0.032));
            if (vBlank < vFrontPorch + vSyncWidth + 6) vBlank = vFrontPorch + vSyncWidth + 6;
            int vTotal = height + vBlank;

            pixelClockMhz = ((double)hTotal * vTotal * hz) / 1000000.0;
            int pclk10k = (int)Math.Round(pixelClockMhz * 100.0);
            if (pclk10k <= 0 || pclk10k > 65535)
            {
                err = string.Format("Pixel Clock {0:0.0} MHz vượt giới hạn 655.35 MHz của khối EDID cơ bản. Hãy giảm độ phân giải hoặc Hz.", pixelClockMhz);
                return null;
            }

            byte[] dtd = new byte[18];
            dtd[0] = (byte)(pclk10k & 0xFF);
            dtd[1] = (byte)((pclk10k >> 8) & 0xFF);
            dtd[2] = (byte)(width & 0xFF);
            dtd[3] = (byte)(hBlank & 0xFF);
            dtd[4] = (byte)((((width >> 8) & 0x0F) << 4) | ((hBlank >> 8) & 0x0F));
            dtd[5] = (byte)(height & 0xFF);
            dtd[6] = (byte)(vBlank & 0xFF);
            dtd[7] = (byte)((((height >> 8) & 0x0F) << 4) | ((vBlank >> 8) & 0x0F));
            dtd[8] = (byte)(hFrontPorch & 0xFF);
            dtd[9] = (byte)(hSyncWidth & 0xFF);
            dtd[10] = (byte)(((vFrontPorch & 0x0F) << 4) | (vSyncWidth & 0x0F));
            dtd[11] = (byte)((((hFrontPorch >> 8) & 0x03) << 6)
                           | (((hSyncWidth >> 8) & 0x03) << 4)
                           | (((vFrontPorch >> 4) & 0x03) << 2)
                           | ((vSyncWidth >> 4) & 0x03));

            // Copy physical dimensions (mm) from native DTD #0 if available
            if (origEdid != null && origEdid.Length >= 72)
            {
                dtd[12] = origEdid[66];
                dtd[13] = origEdid[67];
                dtd[14] = origEdid[68];
            }
            dtd[15] = 0;
            dtd[16] = 0;
            dtd[17] = 0x1E; // Non-interlaced, digital separate sync, +H / -V (CVT-RB standard)
            return dtd;
        }

        public static bool AddCustomEdidMode(string regKeyPath, int width, int height, int hz, out string msg)
        {
            msg = "";
            try
            {
                if (string.IsNullOrWhiteSpace(regKeyPath) || !regKeyPath.StartsWith(@"SYSTEM\CurrentControlSet\Enum\DISPLAY\", StringComparison.OrdinalIgnoreCase))
                {
                    msg = "Không xác định được khóa Registry EDID của màn hình này.";
                    return false;
                }

                using (var dpKey = Registry.LocalMachine.OpenSubKey(regKeyPath, true))
                {
                    if (dpKey == null)
                    {
                        msg = "Không thể mở khóa Registry màn hình (cần chạy quyền Administrator).";
                        return false;
                    }
                    byte[] orig = dpKey.GetValue("EDID") as byte[];
                    if (orig == null || orig.Length < 128)
                    {
                        msg = "Windows không lưu EDID gốc cho màn hình này nên không thể tạo EDID Override.";
                        return false;
                    }

                    double pclkMhz;
                    string err;
                    byte[] dtd = BuildCvtRbDtd(width, height, hz, orig, out pclkMhz, out err);
                    if (dtd == null)
                    {
                        msg = err;
                        return false;
                    }

                    byte[] patched = new byte[128];
                    Buffer.BlockCopy(orig, 0, patched, 0, 128);

                    // Pick best descriptor slot among slots 1..3 (offsets 72, 90, 108) — never overwrite slot 0 (native timing) or 0xFC (monitor name)
                    int targetOff = -1;
                    int[] slots = new[] { 72, 90, 108 };
                    foreach (int off in slots)
                    {
                        if (patched[off] == 0 && patched[off + 1] == 0 && patched[off + 2] == 0)
                        {
                            byte tag = patched[off + 3];
                            if (tag == 0x10 || tag == 0x00) { targetOff = off; break; } // Dummy/unused
                        }
                    }
                    if (targetOff < 0)
                    {
                        foreach (int off in slots)
                        {
                            bool isNameOrRange = patched[off] == 0 && patched[off + 1] == 0 && patched[off + 2] == 0 && (patched[off + 3] == 0xFC || patched[off + 3] == 0xFD);
                            if (!isNameOrRange) { targetOff = off; break; }
                        }
                    }
                    if (targetOff < 0) targetOff = 108;

                    Buffer.BlockCopy(dtd, 0, patched, targetOff, 18);

                    // Expand Monitor Range Limits (0xFD) if present so driver accepts higher Hz / Pixel Clock
                    foreach (int off in slots)
                    {
                        if (off == targetOff) continue;
                        if (patched[off] == 0 && patched[off + 1] == 0 && patched[off + 2] == 0 && patched[off + 3] == 0xFD)
                        {
                            if (patched[off + 5] > hz && hz >= 24) patched[off + 5] = (byte)hz;
                            if (patched[off + 6] < hz && hz <= 255) patched[off + 6] = (byte)hz;
                            int maxClk10 = (int)Math.Ceiling(pclkMhz / 10.0);
                            if (maxClk10 <= 255 && patched[off + 9] < maxClk10) patched[off + 9] = (byte)maxClk10;
                        }
                    }

                    // Recalculate EDID 128-byte checksum
                    int sum = 0;
                    for (int i = 0; i < 127; i++) sum += patched[i];
                    patched[127] = (byte)((256 - (sum % 256)) % 256);

                    using (var ovKey = dpKey.CreateSubKey("EDID_OVERRIDE"))
                    {
                        if (ovKey == null)
                        {
                            msg = "Không thể tạo khóa EDID_OVERRIDE (cần quyền Administrator).";
                            return false;
                        }
                        ovKey.SetValue("0", patched, RegistryValueKind.Binary);
                    }

                    msg = string.Format("Đã ghi Custom EDID {0}×{1} @ {2} Hz (CVT-RB · {3:0.1} MHz). Khởi động lại Driver màn hình hoặc khởi động lại máy để Windows nhận chế độ mới.", (width / 8) * 8, height, hz, pclkMhz);
                    return true;
                }
            }
            catch (UnauthorizedAccessException)
            {
                msg = "Từ chối truy cập Registry — hãy chạy LapTool bằng quyền Administrator.";
                return false;
            }
            catch (Exception ex)
            {
                msg = "Lỗi tạo Custom EDID: " + ex.Message;
                return false;
            }
        }

        public static bool ResetCustomEdidOverride(string regKeyPath, out string msg)
        {
            msg = "";
            try
            {
                if (string.IsNullOrWhiteSpace(regKeyPath) || !regKeyPath.StartsWith(@"SYSTEM\CurrentControlSet\Enum\DISPLAY\", StringComparison.OrdinalIgnoreCase))
                {
                    msg = "Không xác định được khóa Registry EDID của màn hình.";
                    return false;
                }
                using (var dpKey = Registry.LocalMachine.OpenSubKey(regKeyPath, true))
                {
                    if (dpKey == null)
                    {
                        msg = "Không thể mở khóa Registry màn hình (cần quyền Administrator).";
                        return false;
                    }
                    dpKey.DeleteSubKeyTree("EDID_OVERRIDE", false);
                }
                msg = "Đã xóa EDID_OVERRIDE và khôi phục EDID gốc của nhà sản xuất!";
                return true;
            }
            catch (UnauthorizedAccessException)
            {
                msg = "Cần chạy quyền Administrator để xóa EDID_OVERRIDE.";
                return false;
            }
            catch (Exception ex)
            {
                msg = "Lỗi khôi phục EDID gốc: " + ex.Message;
                return false;
            }
        }

        public static bool RestartGraphicsDriver(out string msg)
        {
            msg = "";
            try
            {
                string ps = "$d = Get-PnpDevice -Class Display -Status OK -ErrorAction SilentlyContinue; "
                          + "if (-not $d) { exit 2 }; "
                          + "$d | Disable-PnpDevice -Confirm:$false -ErrorAction SilentlyContinue; "
                          + "Start-Sleep -Milliseconds 800; "
                          + "$d | Enable-PnpDevice -Confirm:$false -ErrorAction SilentlyContinue; "
                          + "exit 0";
                var psi = new System.Diagnostics.ProcessStartInfo
                {
                    FileName = "powershell.exe",
                    Arguments = "-NoProfile -ExecutionPolicy Bypass -WindowStyle Hidden -Command \"" + ps + "\"",
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    RedirectStandardError = true
                };
                using (var p = System.Diagnostics.Process.Start(psi))
                {
                    p.WaitForExit(12000);
                    if (p.ExitCode == 0)
                    {
                        msg = "Đã khởi động lại Driver đồ họa để nạp EDID mới.";
                        return true;
                    }
                    msg = "Không thể tự khởi động lại Driver đồ họa (hãy khởi động lại máy để áp dụng).";
                    return false;
                }
            }
            catch (Exception ex)
            {
                msg = "Không thể khởi động lại Driver đồ họa: " + ex.Message;
                return false;
            }
        }

        public static bool ApplyMaxRefreshRate(string deviceName, out string msg)
        {
            msg = "";
            try
            {
                var cur = new DEVMODE { dmSize = (short)Marshal.SizeOf(typeof(DEVMODE)) };
                if (!EnumDisplaySettingsEx(deviceName, ENUM_CURRENT_SETTINGS, ref cur, 0))
                {
                    msg = "Không tìm thấy màn hình " + deviceName;
                    return false;
                }
                DEVMODE best = cur;
                for (int m = 0; m < 2000; m++)
                {
                    var dm = new DEVMODE { dmSize = (short)Marshal.SizeOf(typeof(DEVMODE)) };
                    if (!EnumDisplaySettingsEx(deviceName, m, ref dm, 0)) break;
                    if (dm.dmPelsWidth >= best.dmPelsWidth && dm.dmPelsHeight >= best.dmPelsHeight && dm.dmDisplayFrequency > best.dmDisplayFrequency)
                        best = dm;
                }
                if (best.dmDisplayFrequency <= cur.dmDisplayFrequency && best.dmPelsWidth == cur.dmPelsWidth)
                {
                    msg = "Màn hình đã ở mức tối đa (" + cur.dmPelsWidth + "×" + cur.dmPelsHeight + " @ " + cur.dmDisplayFrequency + " Hz).";
                    return true;
                }
                int r = ChangeDisplaySettingsEx(deviceName, ref best, IntPtr.Zero, 0, IntPtr.Zero);
                if (r == 0)
                {
                    msg = "Đã chuyển thành công lên " + best.dmPelsWidth + "×" + best.dmPelsHeight + " @ " + best.dmDisplayFrequency + " Hz!";
                    return true;
                }
                msg = "Driver màn hình từ chối đổi chế độ trực tiếp (mã " + r + ").";
                return false;
            }
            catch (Exception ex)
            {
                msg = ex.Message;
                return false;
            }
        }

        private class EdidParsed
        {
            public string KeyId;
            public string ProductCode;
            public string Manufacturer;
            public string MonitorName;
            public string YearWeek;
            public double DiagonalInches;
            public int BitDepth;
            public bool IsInternalPanel;
            public bool HasColorGamut;
            public double SrgbCoverage;
            public double SrgbVolume;
            public double DciP3Coverage;
            public double DciP3Volume;
            public double AdobeRgbCoverage;
            public double NtscCoverage;
            public double NtscVolume;
            public int WhitePointK;
            public string ColorGrade;
            public string ChromaticityText;
            public double RedX, RedY, GreenX, GreenY, BlueX, BlueY, WhiteX, WhiteY;
            public string RegKeyPath;
            public bool HasEdidOverride;
        }

        private static List<EdidParsed> ReadAllActiveEdids()
        {
            var res = new List<EdidParsed>();
            try
            {
                using (var dispKey = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Enum\DISPLAY"))
                {
                    if (dispKey == null) return res;
                    foreach (var monId in dispKey.GetSubKeyNames())
                    {
                        using (var monKey = dispKey.OpenSubKey(monId))
                        {
                            if (monKey == null) continue;
                            foreach (var instName in monKey.GetSubKeyNames())
                            {
                                string relDp = instName + @"\Device Parameters";
                                using (var dpKey = monKey.OpenSubKey(relDp))
                                {
                                    if (dpKey == null) continue;
                                    byte[] edid = dpKey.GetValue("EDID") as byte[];
                                    if (edid != null && edid.Length >= 128)
                                    {
                                        var p = ParseEdidBytes(monId, edid);
                                        if (p != null)
                                        {
                                            p.RegKeyPath = @"SYSTEM\CurrentControlSet\Enum\DISPLAY\" + monId + @"\" + relDp;
                                            using (var ov = dpKey.OpenSubKey("EDID_OVERRIDE"))
                                                p.HasEdidOverride = ov != null && ov.GetValue("0") != null;
                                            res.Add(p);
                                        }
                                    }
                                }
                            }
                        }
                    }
                }
            }
            catch { }
            return res;
        }

        private static EdidParsed ParseEdidBytes(string regMonId, byte[] b)
        {
            try
            {
                ushort mfgRaw = (ushort)((b[8] << 8) | b[9]);
                char c1 = (char)(((mfgRaw >> 10) & 0x1F) + 64);
                char c2 = (char)(((mfgRaw >> 5) & 0x1F) + 64);
                char c3 = (char)((mfgRaw & 0x1F) + 64);
                string pnp = new string(new[] { c1, c2, c3 });

                int week = b[16];
                int year = 1990 + b[17];
                byte videoIn = b[20];
                int bitDepth = 8;
                if ((videoIn & 0x80) != 0)
                {
                    int bdCode = (videoIn >> 4) & 0x07;
                    if (bdCode == 1) bitDepth = 6;
                    else if (bdCode == 2) bitDepth = 8;
                    else if (bdCode == 3) bitDepth = 10;
                    else if (bdCode == 4) bitDepth = 12;
                }

                int wCm = b[21];
                int hCm = b[22];
                double diag = 0;
                if (wCm > 0 && hCm > 0)
                    diag = Math.Round(Math.Sqrt(wCm * wCm + hCm * hCm) / 2.54, 1);

                string monName = null, asciiStr = null;
                for (int off = 54; off <= 108; off += 18)
                {
                    if (b[off] == 0 && b[off + 1] == 0 && b[off + 2] == 0)
                    {
                        byte tag = b[off + 3];
                        if (tag == 0xFC) // Monitor name
                            monName = Encoding.ASCII.GetString(b, off + 5, 13).Trim('\0', '\n', '\r', ' ');
                        else if (tag == 0xFE) // Alphanumeric panel string (often AUO/BOE laptop panel code!)
                            asciiStr = Encoding.ASCII.GetString(b, off + 5, 13).Trim('\0', '\n', '\r', ' ');
                    }
                }

                var parsed = new EdidParsed
                {
                    KeyId = regMonId,
                    ProductCode = !string.IsNullOrEmpty(asciiStr) ? (pnp + " " + asciiStr) : regMonId,
                    Manufacturer = DecodePanelMaker(pnp),
                    MonitorName = !string.IsNullOrEmpty(monName) ? monName : (!string.IsNullOrEmpty(asciiStr) ? (DecodePanelMaker(pnp) + " " + asciiStr) : regMonId),
                    YearWeek = week > 0 && week <= 53 ? ("Tuần " + week + " / " + year) : year.ToString(),
                    DiagonalInches = diag,
                    BitDepth = bitDepth,
                    IsInternalPanel = diag > 10 && diag <= 18.5
                };

                ParseEdidColorGamut(b, parsed);
                return parsed;
            }
            catch { return null; }
        }

        private struct CiePt
        {
            public double X;
            public double Y;
            public CiePt(double x, double y) { X = x; Y = y; }
        }

        private static readonly CiePt[] SrgbTri = new[] { new CiePt(0.640, 0.330), new CiePt(0.300, 0.600), new CiePt(0.150, 0.060) };
        private static readonly CiePt[] DciP3Tri = new[] { new CiePt(0.680, 0.320), new CiePt(0.265, 0.690), new CiePt(0.150, 0.060) };
        private static readonly CiePt[] AdobeRgbTri = new[] { new CiePt(0.640, 0.330), new CiePt(0.210, 0.710), new CiePt(0.150, 0.060) };
        private static readonly CiePt[] NtscTri = new[] { new CiePt(0.670, 0.330), new CiePt(0.210, 0.710), new CiePt(0.140, 0.080) };

        private static void ParseEdidColorGamut(byte[] b, EdidParsed target)
        {
            if (b == null || b.Length < 35) return;

            int rxRaw = (b[27] << 2) | ((b[25] >> 6) & 0x03);
            int ryRaw = (b[28] << 2) | ((b[25] >> 4) & 0x03);
            int gxRaw = (b[29] << 2) | ((b[25] >> 2) & 0x03);
            int gyRaw = (b[30] << 2) | (b[25] & 0x03);
            int bxRaw = (b[31] << 2) | ((b[26] >> 6) & 0x03);
            int byRaw = (b[32] << 2) | ((b[26] >> 4) & 0x03);
            int wxRaw = (b[33] << 2) | ((b[26] >> 2) & 0x03);
            int wyRaw = (b[34] << 2) | (b[26] & 0x03);

            double rx = rxRaw / 1024.0, ry = ryRaw / 1024.0;
            double gx = gxRaw / 1024.0, gy = gyRaw / 1024.0;
            double bx = bxRaw / 1024.0, by = byRaw / 1024.0;
            double wx = wxRaw / 1024.0, wy = wyRaw / 1024.0;

            var monTri = EnsureCcw(new[] { new CiePt(rx, ry), new CiePt(gx, gy), new CiePt(bx, by) });
            double monArea = PolygonArea(monTri);
            if (rx <= 0.1 || ry <= 0.05 || gx <= 0.05 || gy <= 0.1 || bx <= 0.01 || by <= 0.005 || monArea < 0.01)
                return;

            double srgbCov, srgbVol, p3Cov, p3Vol, adobeCov, adobeVol, ntscCov, ntscVol;
            ComputeGamutMetrics(monTri, monArea, SrgbTri, out srgbCov, out srgbVol);
            ComputeGamutMetrics(monTri, monArea, DciP3Tri, out p3Cov, out p3Vol);
            ComputeGamutMetrics(monTri, monArea, AdobeRgbTri, out adobeCov, out adobeVol);
            ComputeGamutMetrics(monTri, monArea, NtscTri, out ntscCov, out ntscVol);

            target.HasColorGamut = true;
            target.RedX = Math.Round(rx, 4); target.RedY = Math.Round(ry, 4);
            target.GreenX = Math.Round(gx, 4); target.GreenY = Math.Round(gy, 4);
            target.BlueX = Math.Round(bx, 4); target.BlueY = Math.Round(by, 4);
            target.WhiteX = Math.Round(wx, 4); target.WhiteY = Math.Round(wy, 4);
            target.SrgbCoverage = srgbCov;
            target.SrgbVolume = srgbVol;
            target.DciP3Coverage = p3Cov;
            target.DciP3Volume = p3Vol;
            target.AdobeRgbCoverage = adobeCov;
            target.NtscCoverage = ntscCov;
            target.NtscVolume = ntscVol;
            target.WhitePointK = EstimateWhitePointK(wx, wy);

            var inv = System.Globalization.CultureInfo.InvariantCulture;
            target.ChromaticityText = string.Format(inv,
                "R({0:F3}, {1:F3}) · G({2:F3}, {3:F3}) · B({4:F3}, {5:F3}) · W({6:F3}, {7:F3})",
                rx, ry, gx, gy, bx, by, wx, wy);

            if (p3Cov >= 92.0)
                target.ColorGrade = "Chuẩn Điện Ảnh / Đồ Họa Cao Cấp (DCI-P3)";
            else if (srgbCov >= 95.0 && p3Cov >= 80.0)
                target.ColorGrade = "Dải màu rộng (100% sRGB · Wide Gamut)";
            else if (srgbCov >= 95.0)
                target.ColorGrade = "Chuẩn Đồ Họa (~100% sRGB)";
            else if (srgbCov >= 85.0)
                target.ColorGrade = "Khá tốt (85–94% sRGB)";
            else if (srgbCov >= 68.0)
                target.ColorGrade = "Trung bình (Văn phòng / Giải trí)";
            else
                target.ColorGrade = "Cơ bản (~45% NTSC · Không chuyên màu)";
        }

        private static void ComputeGamutMetrics(CiePt[] monTri, double monArea, CiePt[] refTri, out double coveragePct, out double volumePct)
        {
            double refArea = PolygonArea(refTri);
            if (refArea <= 1e-9)
            {
                coveragePct = 0;
                volumePct = 0;
                return;
            }
            var inter = ClipPolygon(monTri, refTri);
            double interArea = PolygonArea(inter);
            coveragePct = Math.Min(100.0, Math.Round((interArea / refArea) * 100.0, 1));
            volumePct = Math.Round((monArea / refArea) * 100.0, 1);
        }

        private static CiePt[] EnsureCcw(CiePt[] pts)
        {
            if (pts == null || pts.Length < 3) return pts;
            double cross = (pts[1].X - pts[0].X) * (pts[2].Y - pts[0].Y) - (pts[1].Y - pts[0].Y) * (pts[2].X - pts[0].X);
            if (cross < 0)
                return new[] { pts[0], pts[2], pts[1] };
            return pts;
        }

        private static double PolygonArea(IList<CiePt> pts)
        {
            if (pts == null || pts.Count < 3) return 0;
            double sum = 0;
            for (int i = 0; i < pts.Count; i++)
            {
                var a = pts[i];
                var b = pts[(i + 1) % pts.Count];
                sum += a.X * b.Y - b.X * a.Y;
            }
            return Math.Abs(sum) * 0.5;
        }

        private static List<CiePt> ClipPolygon(IList<CiePt> subject, IList<CiePt> clipCcw)
        {
            var output = new List<CiePt>(subject);
            for (int i = 0; i < clipCcw.Count; i++)
            {
                if (output.Count == 0) break;
                var input = output;
                output = new List<CiePt>();
                var c1 = clipCcw[i];
                var c2 = clipCcw[(i + 1) % clipCcw.Count];

                var prev = input[input.Count - 1];
                bool prevIn = IsInsideEdge(c1, c2, prev);

                for (int j = 0; j < input.Count; j++)
                {
                    var cur = input[j];
                    bool curIn = IsInsideEdge(c1, c2, cur);
                    if (curIn)
                    {
                        if (!prevIn) output.Add(IntersectEdge(prev, cur, c1, c2));
                        output.Add(cur);
                    }
                    else if (prevIn)
                    {
                        output.Add(IntersectEdge(prev, cur, c1, c2));
                    }
                    prev = cur;
                    prevIn = curIn;
                }
            }
            return output;
        }

        private static bool IsInsideEdge(CiePt e1, CiePt e2, CiePt p)
        {
            return ((e2.X - e1.X) * (p.Y - e1.Y) - (e2.Y - e1.Y) * (p.X - e1.X)) >= -1e-12;
        }

        private static CiePt IntersectEdge(CiePt a, CiePt b, CiePt c1, CiePt c2)
        {
            double dx1 = b.X - a.X, dy1 = b.Y - a.Y;
            double dx2 = c2.X - c1.X, dy2 = c2.Y - c1.Y;
            double denom = dx1 * dy2 - dy1 * dx2;
            if (Math.Abs(denom) < 1e-12) return b;
            double t = ((c1.X - a.X) * dy2 - (c1.Y - a.Y) * dx2) / denom;
            return new CiePt(a.X + t * dx1, a.Y + t * dy1);
        }

        private static int EstimateWhitePointK(double wx, double wy)
        {
            if (wx < 0.15 || wx > 0.65 || wy < 0.15 || wy > 0.65 || Math.Abs(0.1858 - wy) < 1e-5)
                return 0;
            double n = (wx - 0.3320) / (0.1858 - wy);
            double cct = 449.0 * n * n * n + 3525.0 * n * n + 6823.3 * n + 5520.33;
            if (cct < 2000 || cct > 15000 || double.IsNaN(cct) || double.IsInfinity(cct))
                return 0;
            return (int)(Math.Round(cct / 50.0) * 50.0);
        }

        private static EdidParsed MatchEdid(string deviceId, List<EdidParsed> edids, int indexFallback)
        {
            if (edids == null || edids.Count == 0) return null;
            string pnp = ExtractPnPId(deviceId);
            if (!string.IsNullOrEmpty(pnp))
            {
                foreach (var e in edids)
                {
                    if (string.Equals(e.KeyId, pnp, StringComparison.OrdinalIgnoreCase))
                        return e;
                }
            }
            return indexFallback < edids.Count ? edids[indexFallback] : edids[0];
        }

        private static string ExtractPnPId(string devId)
        {
            if (string.IsNullOrEmpty(devId)) return "";
            var parts = devId.Split('\\');
            return parts.Length >= 2 ? parts[1] : devId;
        }

        private static string DecodePanelMaker(string pnp)
        {
            switch ((pnp ?? "").ToUpperInvariant())
            {
                case "AUO": return "AU Optronics";
                case "BOE": return "BOE Display";
                case "LGD":
                case "GSM": return "LG Display";
                case "SDC":
                case "SAM": return "Samsung";
                case "CMN":
                case "CMO": return "Innolux (Chi Mei)";
                case "SHP": return "Sharp";
                case "CSO": return "CSOT";
                case "IVO": return "IVO";
                case "AOC": return "AOC";
                case "ACI":
                case "AUS": return "ASUS";
                case "ACR": return "Acer";
                case "BNQ": return "BenQ";
                case "DEL": return "Dell";
                case "HWP": return "HP";
                case "LEN": return "Lenovo";
                case "MSI": return "MSI";
                case "GBT": return "Gigabyte";
                case "VSC": return "ViewSonic";
                case "PHL": return "Philips";
                default: return pnp;
            }
        }

        private static int ParseFirstInt(string s)
        {
            int v = 0;
            for (int i = 0; i < s.Length && char.IsDigit(s[i]); i++)
                v = v * 10 + (s[i] - '0');
            return v;
        }

        public static ulong ToULong(object o)
        {
            if (o == null) return 0;
            try { return Convert.ToUInt64(o); } catch { return 0; }
        }
    }
}
