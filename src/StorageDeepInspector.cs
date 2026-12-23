using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Management;
using System.Runtime.InteropServices;
using Microsoft.Win32;
using Microsoft.Win32.SafeHandles;

namespace LapDoctor
{
    public class PcieLinkInfo
    {
        public bool Found;
        public int CurGen;     // 1..5
        public int MaxGen;     // 1..5
        public int CurWidth;   // 1, 2, 4, 8, 16
        public int MaxWidth;   // 1, 2, 4, 8, 16
        public string ControllerHwId = "";
        public string FormattedCurrent = "";
        public string FormattedMax = "";
        public double TheoreticalMaxGBs;
    }

    public class DiskLowLevelExtras
    {
        public PcieLinkInfo Pcie = new PcieLinkInfo();
        public bool WriteCacheEnabled = true;
        public bool OsTrimEnabled = true;
        public bool Is4KAligned = true;
        public long FirstPartitionOffsetBytes = 1048576;
        public string PartitionStyle = "GPT";
        public int LogicalSectorBytes = 512;
        public int PhysicalSectorBytes = 4096;
        public int RotationRpm = 0; // 0 = SSD, >0 = HDD RPM if reported
        public Dictionary<byte, byte> AtaThresholds = new Dictionary<byte, byte>();
    }

    public class DiskBenchRowResult
    {
        public string Id = "";
        public string Label = "";      // e.g. "SEQ1M Q8T1"
        public string Subtitle = "";   // e.g. "Tuần tự 1 MiB · Queue 8 · Thread 1"
        public bool IsRandom;
        public int BlockKiB;
        public int Queues;
        public int Threads;
        public double ReadMBs;
        public double ReadIops;
        public double ReadLatencyUs;
        public bool ReadDone;
        public bool ReadRunning;
        public double WriteMBs;
        public double WriteIops;
        public double WriteLatencyUs;
        public bool WriteDone;
        public bool WriteRunning;

        public Dictionary<string, object> ToDict()
        {
            return new Dictionary<string, object>
            {
                { "id", Id },
                { "label", Label },
                { "sub", Subtitle },
                { "rnd", IsRandom },
                { "bsKiB", BlockKiB },
                { "q", Queues },
                { "t", Threads },
                { "rMBs", Math.Round(ReadMBs, 2) },
                { "rGBs", Math.Round(ReadMBs / 1000.0, 3) },
                { "rIops", Math.Round(ReadIops, 1) },
                { "rLatUs", Math.Round(ReadLatencyUs, 2) },
                { "rDone", ReadDone },
                { "rRun", ReadRunning },
                { "wMBs", Math.Round(WriteMBs, 2) },
                { "wGBs", Math.Round(WriteMBs / 1000.0, 3) },
                { "wIops", Math.Round(WriteIops, 1) },
                { "wLatUs", Math.Round(WriteLatencyUs, 2) },
                { "wDone", WriteDone },
                { "wRun", WriteRunning }
            };
        }
    }

    public class DiskBenchResult
    {
        public bool Ok;
        public string DriveLetter;
        public string Preset = "standard";   // "nvme" | "standard"
        public string Mode = "rw";           // "rw" | "read"
        public int FileSizeMiB = 1024;
        public int Loops = 2;
        public double SeqReadMBs;
        public double SeqWriteMBs;
        public double Rand4KReadMBs;
        public double Rand4KWriteMBs;
        public int Rand4KReadIops;
        public int Rand4KWriteIops;
        public double Rand4KReadLatUs;
        public double Rand4KWriteLatUs;
        public List<DiskBenchRowResult> Rows = new List<DiskBenchRowResult>();
        public string TestedAt;
        public string Message;

        public Dictionary<string, object> ToDict()
        {
            var rowList = new List<Dictionary<string, object>>();
            foreach (var r in Rows) rowList.Add(r.ToDict());
            return new Dictionary<string, object>
            {
                { "ok", Ok },
                { "letter", DriveLetter ?? "" },
                { "preset", Preset ?? "standard" },
                { "mode", Mode ?? "rw" },
                { "fileSizeMiB", FileSizeMiB },
                { "loops", Loops },
                { "seqRead", Math.Round(SeqReadMBs, 1) },
                { "seqWrite", Math.Round(SeqWriteMBs, 1) },
                { "r4kRead", Math.Round(Rand4KReadMBs, 2) },
                { "r4kWrite", Math.Round(Rand4KWriteMBs, 2) },
                { "r4kReadIops", Rand4KReadIops },
                { "r4kWriteIops", Rand4KWriteIops },
                { "r4kReadLatUs", Math.Round(Rand4KReadLatUs, 1) },
                { "r4kWriteLatUs", Math.Round(Rand4KWriteLatUs, 1) },
                { "rows", rowList },
                { "testedAt", TestedAt ?? "" },
                { "message", Message ?? "" }
            };
        }
    }

    public static class StorageDeepInspector
    {
        // ===================== 1. CFGMGR32 NATIVE PCIE LINK SPEED & WIDTH READER =====================
        [StructLayout(LayoutKind.Sequential)]
        private struct DEVPROPKEY
        {
            public Guid fmtid;
            public uint pid;
            public DEVPROPKEY(Guid g, uint p) { fmtid = g; pid = p; }
        }

        private static readonly Guid PciDevPropGuid = new Guid("3ab22e31-8264-4b4e-9af5-a8d2d8e33e62");
        private static DEVPROPKEY DEVPKEY_PciDevice_CurrentLinkSpeed = new DEVPROPKEY(PciDevPropGuid, 9);
        private static DEVPROPKEY DEVPKEY_PciDevice_CurrentLinkWidth = new DEVPROPKEY(PciDevPropGuid, 10);
        private static DEVPROPKEY DEVPKEY_PciDevice_MaxLinkSpeed     = new DEVPROPKEY(PciDevPropGuid, 11);
        private static DEVPROPKEY DEVPKEY_PciDevice_MaxLinkWidth     = new DEVPROPKEY(PciDevPropGuid, 12);

        [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)]
        private static extern int CM_Locate_DevNodeW(out uint pdnDevInst, string pDeviceID, uint ulFlags);

        [DllImport("cfgmgr32.dll")]
        private static extern int CM_Get_Parent(out uint pdnDevInst, uint dnDevInst, uint ulFlags);

        [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)]
        private static extern int CM_Get_Device_IDW(uint dnDevInst, IntPtr Buffer, int BufferLen, uint ulFlags);

        [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)]
        private static extern int CM_Get_DevNode_PropertyW(
            uint dnDevInst,
            ref DEVPROPKEY PropertyKey,
            out uint PropertyType,
            IntPtr PropertyBuffer,
            ref uint PropertyBufferSize,
            uint ulFlags);

        public static PcieLinkInfo QueryNvmePcieLink(string diskPnpDeviceId, string modelName)
        {
            var info = new PcieLinkInfo();
            if (string.IsNullOrWhiteSpace(diskPnpDeviceId)) return info;

            try
            {
                uint devInst;
                if (CM_Locate_DevNodeW(out devInst, diskPnpDeviceId.Trim(), 0) == 0 && devInst != 0)
                {
                    uint cur = devInst;
                    for (int hop = 0; hop < 4; hop++)
                    {
                        uint parent;
                        if (CM_Get_Parent(out parent, cur, 0) != 0 || parent == 0) break;
                        cur = parent;

                        string hwId = GetDevNodeId(cur);
                        if (hwId.StartsWith("PCI\\", StringComparison.OrdinalIgnoreCase))
                        {
                            int curSpd = ReadDevNodeIntProp(cur, ref DEVPKEY_PciDevice_CurrentLinkSpeed);
                            int maxSpd = ReadDevNodeIntProp(cur, ref DEVPKEY_PciDevice_MaxLinkSpeed);
                            int curWid = ReadDevNodeIntProp(cur, ref DEVPKEY_PciDevice_CurrentLinkWidth);
                            int maxWid = ReadDevNodeIntProp(cur, ref DEVPKEY_PciDevice_MaxLinkWidth);

                            if (curSpd > 0 && curWid > 0)
                            {
                                info.Found = true;
                                info.ControllerHwId = hwId;
                                info.CurGen = curSpd;
                                info.CurWidth = curWid;
                                info.MaxGen = Math.Max(curSpd, maxSpd);
                                info.MaxWidth = Math.Max(curWid, maxWid);

                                // Detect known Gen4 / Gen5 SSD models installed in older Gen3 motherboard M.2 slots
                                // (Some BIOSes report the Root Port's MaxLinkSpeed=3 instead of the endpoint's Gen4 capability)
                                int knownModelGen = InferKnownNvmeGenFromModel(modelName);
                                if (knownModelGen > info.MaxGen)
                                    info.MaxGen = knownModelGen;
                                if (info.MaxWidth < 4 && IsStandardX4Nvme(modelName))
                                    info.MaxWidth = 4;

                                info.FormattedCurrent = "PCIe " + info.CurGen + ".0 x" + info.CurWidth;
                                info.FormattedMax = "PCIe " + info.MaxGen + ".0 x" + info.MaxWidth;
                                info.TheoreticalMaxGBs = CalcPcieBandwidthGBs(info.CurGen, info.CurWidth);
                                break;
                            }
                        }
                    }
                }
            }
            catch { }
            return info;
        }

        private static string GetDevNodeId(uint devInst)
        {
            IntPtr buf = Marshal.AllocHGlobal(512);
            try
            {
                if (CM_Get_Device_IDW(devInst, buf, 256, 0) == 0)
                    return Marshal.PtrToStringUni(buf) ?? "";
            }
            finally { Marshal.FreeHGlobal(buf); }
            return "";
        }

        private static int ReadDevNodeIntProp(uint devInst, ref DEVPROPKEY key)
        {
            IntPtr buf = Marshal.AllocHGlobal(16);
            try
            {
                uint propType;
                uint size = 16;
                if (CM_Get_DevNode_PropertyW(devInst, ref key, out propType, buf, ref size, 0) == 0 && size > 0)
                {
                    if (size == 1) return Marshal.ReadByte(buf);
                    if (size == 2) return Marshal.ReadInt16(buf);
                    if (size >= 4) return Marshal.ReadInt32(buf);
                }
            }
            finally { Marshal.FreeHGlobal(buf); }
            return 0;
        }

        private static double CalcPcieBandwidthGBs(int gen, int lanes)
        {
            double perLane = gen == 1 ? 0.25
                           : gen == 2 ? 0.50
                           : gen == 3 ? 0.985
                           : gen == 4 ? 1.969
                           : gen >= 5 ? 3.938 : 0.985;
            return Math.Round(perLane * lanes, 2);
        }

        private static int InferKnownNvmeGenFromModel(string model)
        {
            string m = (model ?? "").ToUpperInvariant();
            // Common PCIe 5.0 models
            if (m.Contains("T700") || m.Contains("T705") || m.Contains("9100 PRO") || m.Contains("MP700"))
                return 5;
            // Common PCIe 4.0 models (Samsung PM9A1/980 PRO/990 PRO, Crucial P3 Plus/P5 Plus/T500, WD SN770/SN850/SN580, Kingston NV2/NV3/KC3000/Fury, SK Hynix PC801/P41)
            if (m.Contains("P3PSSD8") || m.Contains("P5PSSD8") || m.Contains("T500") ||
                m.Contains("PM9A1") || m.Contains("PM9B1") || m.Contains("980 PRO") || m.Contains("990 PRO") || m.Contains("990 EVO") ||
                m.Contains("SN770") || m.Contains("SN850") || m.Contains("SN580") || m.Contains("SN740") ||
                m.Contains("KC3000") || m.Contains("SNV2S") || m.Contains("SNV3S") || m.Contains("OM8PGP4") ||
                m.Contains("PC801") || m.Contains("SHPP41") || m.Contains("S70 BLADE"))
                return 4;
            return 0;
        }

        private static bool IsStandardX4Nvme(string model)
        {
            string m = (model ?? "").ToUpperInvariant();
            if (m.Contains("BC711") || m.Contains("BG4") || m.Contains("BG5")) return false; // Known x2 OEM drives
            return true;
        }

        // ===================== 2. DISK ALIGNMENT, CACHE, SECTOR SIZE, RPM & ATA THRESHOLDS =====================
        [DllImport("kernel32.dll", CharSet = CharSet.Auto, SetLastError = true)]
        private static extern SafeFileHandle CreateFile(
            string lpFileName, uint dwDesiredAccess, uint dwShareMode,
            IntPtr lpSecurityAttributes, uint dwCreationDisposition, uint dwFlagsAndAttributes, IntPtr hTemplateFile);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool DeviceIoControl(
            SafeFileHandle hDevice, uint dwIoControlCode,
            IntPtr lpInBuffer, uint nInBufferSize,
            IntPtr lpOutBuffer, uint nOutBufferSize,
            out uint lpBytesReturned, IntPtr lpOverlapped);

        private const uint IOCTL_DISK_GET_CACHE_INFORMATION = 0x000740D4;
        private const uint IOCTL_DISK_GET_DRIVE_LAYOUT_EX   = 0x00070050;
        private const uint IOCTL_STORAGE_QUERY_PROPERTY     = 0x002D1400;
        private const uint SMART_RCV_DRIVE_DATA             = 0x0007C088;

        public static bool QueryOsGlobalTrimEnabled()
        {
            try
            {
                using (var rk = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Control\FileSystem"))
                {
                    if (rk != null)
                    {
                        object v = rk.GetValue("DisableDeleteNotify");
                        if (v != null) return Convert.ToInt32(v) == 0;
                    }
                }
            }
            catch { }
            return true;
        }

        public static DiskLowLevelExtras InspectPhysicalDrive(int driveNumber, string pnpDeviceId, string model, bool isNvme, bool isSsd)
        {
            var ex = new DiskLowLevelExtras();
            ex.OsTrimEnabled = QueryOsGlobalTrimEnabled();

            if (isNvme)
                ex.Pcie = QueryNvmePcieLink(pnpDeviceId, model);

            string path = @"\\.\PhysicalDrive" + driveNumber;
            try
            {
                // Try opening with GENERIC_READ | GENERIC_WRITE (needed for SMART_RCV_DRIVE_DATA), fallback to GENERIC_READ or 0
                SafeFileHandle h = CreateFile(path, 0xC0000000u, 3, IntPtr.Zero, 3, 0, IntPtr.Zero);
                bool canSmart = !h.IsInvalid;
                if (h.IsInvalid)
                    h = CreateFile(path, 0x80000000u, 3, IntPtr.Zero, 3, 0, IntPtr.Zero);

                using (h)
                {
                    if (!h.IsInvalid)
                    {
                        QueryAlignmentSectorSize(h, ex);
                        QueryWriteCache(h, ex);
                        QueryPartitionLayoutAnd4KAlign(h, ex);
                        if (canSmart && !isNvme)
                        {
                            ReadAtaSmartThresholds(h, driveNumber, ex.AtaThresholds);
                            if (!isSsd)
                                ex.RotationRpm = ReadAtaNominalRotationRate(h, driveNumber);
                        }
                    }
                }
            }
            catch { }

            // Fallback WMI partition offset check if IOCTL_DISK_GET_DRIVE_LAYOUT_EX didn't populate
            if (ex.FirstPartitionOffsetBytes <= 0)
            {
                try
                {
                    using (var s = new ManagementObjectSearcher("SELECT StartingOffset, Type FROM Win32_DiskPartition WHERE DiskIndex=" + driveNumber))
                    {
                        foreach (ManagementObject mo in s.Get())
                        {
                            long off = (long)LowLevelHardware.ToULong(mo["StartingOffset"]);
                            if (off > 0)
                            {
                                ex.FirstPartitionOffsetBytes = off;
                                if ((off % 4096) != 0) ex.Is4KAligned = false;
                                string tp = Convert.ToString(mo["Type"] ?? "");
                                if (tp.IndexOf("GPT", StringComparison.OrdinalIgnoreCase) >= 0) ex.PartitionStyle = "GPT";
                                break;
                            }
                        }
                    }
                }
                catch { }
            }

            return ex;
        }

        private static void QueryAlignmentSectorSize(SafeFileHandle h, DiskLowLevelExtras ex)
        {
            // STORAGE_PROPERTY_QUERY: PropertyId = 6 (StorageAccessAlignmentProperty), QueryType = 0
            IntPtr pIn = Marshal.AllocHGlobal(12);
            IntPtr pOut = Marshal.AllocHGlobal(64);
            try
            {
                for (int i = 0; i < 12; i++) Marshal.WriteByte(pIn, i, 0);
                Marshal.WriteInt32(pIn, 0, 6); // StorageAccessAlignmentProperty
                uint ret;
                if (DeviceIoControl(h, IOCTL_STORAGE_QUERY_PROPERTY, pIn, 12, pOut, 64, out ret, IntPtr.Zero) && ret >= 24)
                {
                    int logBytes = Marshal.ReadInt32(pOut, 16); // BytesPerLogicalSector
                    int physBytes = Marshal.ReadInt32(pOut, 20); // BytesPerPhysicalSector
                    if (logBytes >= 512) ex.LogicalSectorBytes = logBytes;
                    if (physBytes >= 512) ex.PhysicalSectorBytes = physBytes;
                }
            }
            catch { }
            finally
            {
                Marshal.FreeHGlobal(pIn);
                Marshal.FreeHGlobal(pOut);
            }
        }

        private static void QueryWriteCache(SafeFileHandle h, DiskLowLevelExtras ex)
        {
            IntPtr pOut = Marshal.AllocHGlobal(32);
            try
            {
                uint ret;
                if (DeviceIoControl(h, IOCTL_DISK_GET_CACHE_INFORMATION, IntPtr.Zero, 0, pOut, 32, out ret, IntPtr.Zero) && ret >= 12)
                {
                    // DISK_CACHE_INFORMATION: byte 0 ParametersSavable, byte 1 ReadCacheEnabled, byte 2 WriteCacheEnabled
                    ex.WriteCacheEnabled = Marshal.ReadByte(pOut, 2) != 0;
                }
            }
            catch { }
            finally { Marshal.FreeHGlobal(pOut); }
        }

        private static void QueryPartitionLayoutAnd4KAlign(SafeFileHandle h, DiskLowLevelExtras ex)
        {
            IntPtr pOut = Marshal.AllocHGlobal(4096);
            try
            {
                uint ret;
                if (DeviceIoControl(h, IOCTL_DISK_GET_DRIVE_LAYOUT_EX, IntPtr.Zero, 0, pOut, 4096, out ret, IntPtr.Zero) && ret >= 48)
                {
                    int style = Marshal.ReadInt32(pOut, 0); // 0 = MBR, 1 = GPT, 2 = RAW
                    int count = Marshal.ReadInt32(pOut, 4);
                    ex.PartitionStyle = style == 1 ? "GPT (UEFI)" : (style == 0 ? "MBR (Legacy)" : "RAW");

                    // PARTITION_INFORMATION_EX array starts at offset 48; each struct is 144 bytes; StartingOffset is at +8 (Int64), PartitionLength at +16 (Int64)
                    bool allAligned = true;
                    long firstOff = 0;
                    int maxCheck = Math.Min(count, 16);
                    for (int i = 0; i < maxCheck; i++)
                    {
                        int entryPos = 48 + i * 144;
                        if (entryPos + 36 > 4096) break;
                        long off = Marshal.ReadInt64(pOut, entryPos + 8);
                        long len = Marshal.ReadInt64(pOut, entryPos + 16);
                        if (len <= 0 || off <= 0) continue;
                        // Skip standard GPT LBA-34 Microsoft Reserved Partition (MSR, starts at byte 17408, has no volume/filesystem)
                        if (style == 1 && off == 17408) continue;
                        if (firstOff == 0) firstOff = off;
                        if ((off % 4096) != 0) allAligned = false;
                    }
                    if (firstOff > 0) ex.FirstPartitionOffsetBytes = firstOff;
                    ex.Is4KAligned = allAligned;
                }
            }
            catch { }
            finally { Marshal.FreeHGlobal(pOut); }
        }

        private static void ReadAtaSmartThresholds(SafeFileHandle h, int driveNum, Dictionary<byte, byte> dict)
        {
            // SENDCMDINPARAMS (32 bytes) -> SMART_RCV_DRIVE_DATA with bFeaturesReg = 0xD1 (READ THRESHOLDS), bCommandReg = 0xB0 (SMART_CMD)
            IntPtr pIn = Marshal.AllocHGlobal(64);
            IntPtr pOut = Marshal.AllocHGlobal(544);
            try
            {
                for (int i = 0; i < 64; i++) Marshal.WriteByte(pIn, i, 0);
                for (int i = 0; i < 544; i++) Marshal.WriteByte(pOut, i, 0);

                Marshal.WriteInt32(pIn, 0, 512);         // cBufferSize
                Marshal.WriteByte(pIn, 4, 0xD1);         // irDriveRegs.bFeaturesReg = READ_THRESHOLDS
                Marshal.WriteByte(pIn, 5, 1);            // bSectorCountReg
                Marshal.WriteByte(pIn, 6, 1);            // bSectorNumberReg
                Marshal.WriteByte(pIn, 7, 0x4F);         // bCylLowReg = SMART_CYL_LOW
                Marshal.WriteByte(pIn, 8, 0xC2);         // bCylHighReg = SMART_CYL_HI
                Marshal.WriteByte(pIn, 9, 0xA0);         // bDriveHeadReg
                Marshal.WriteByte(pIn, 10, 0xB0);        // bCommandReg = SMART_CMD
                Marshal.WriteByte(pIn, 12, (byte)(driveNum & 0xFF));

                uint ret;
                if (DeviceIoControl(h, SMART_RCV_DRIVE_DATA, pIn, 32, pOut, 544, out ret, IntPtr.Zero) && ret >= 380)
                {
                    // SENDCMDOUTPARAMS header is 16 bytes; bBuffer starts at offset 16; thresholds start at bBuffer + 2 (30 entries * 12 bytes)
                    int baseOff = 16 + 2;
                    for (int slot = 0; slot < 30; slot++)
                    {
                        int off = baseOff + slot * 12;
                        byte id = Marshal.ReadByte(pOut, off);
                        byte thr = Marshal.ReadByte(pOut, off + 1);
                        if (id != 0 && id != 0xFF)
                            dict[id] = thr;
                    }
                }
            }
            catch { }
            finally
            {
                Marshal.FreeHGlobal(pIn);
                Marshal.FreeHGlobal(pOut);
            }
        }

        private static int ReadAtaNominalRotationRate(SafeFileHandle h, int driveNum)
        {
            // ATA IDENTIFY DEVICE (0xEC) via SMART_RCV_DRIVE_DATA: Word 217 = Nominal Media Rotation Rate (1 = Non-rotating SSD, 5400/7200/10000 = RPM)
            IntPtr pIn = Marshal.AllocHGlobal(64);
            IntPtr pOut = Marshal.AllocHGlobal(544);
            try
            {
                for (int i = 0; i < 64; i++) Marshal.WriteByte(pIn, i, 0);
                for (int i = 0; i < 544; i++) Marshal.WriteByte(pOut, i, 0);

                Marshal.WriteInt32(pIn, 0, 512);
                Marshal.WriteByte(pIn, 5, 1);
                Marshal.WriteByte(pIn, 6, 1);
                Marshal.WriteByte(pIn, 9, 0xA0);
                Marshal.WriteByte(pIn, 10, 0xEC); // ID_CMD (IDENTIFY DEVICE)
                Marshal.WriteByte(pIn, 12, (byte)(driveNum & 0xFF));

                uint ret;
                if (DeviceIoControl(h, SMART_RCV_DRIVE_DATA, pIn, 32, pOut, 544, out ret, IntPtr.Zero) && ret >= 528)
                {
                    int word217Off = 16 + 217 * 2;
                    ushort rpm = (ushort)Marshal.ReadInt16(pOut, word217Off);
                    if (rpm >= 3600 && rpm <= 20000) return rpm;
                }
            }
            catch { }
            finally
            {
                Marshal.FreeHGlobal(pIn);
                Marshal.FreeHGlobal(pOut);
            }
            return 0;
        }

        // ===================== 3. KDISKMARK / FIO NATIVE WIN32 IOCP BENCHMARK & RAW READ ENGINE =====================
        // Mô phỏng trực tiếp thuật toán KDiskMark (JonMagon/KDiskMark + FIO libaio):
        // - Tạo trước & ghi đầy tệp đo bằng dữ liệu ngẫu nhiên không nén được (--create_only=1 --zero_buffers=0)
        //   để NTFS mở hết ValidDataLength, tránh đọc số 0 ảo hoặc nghẽn khóa metadata NTFS khi đo RND4K.
        // - Thực thi Direct I/O (FILE_FLAG_NO_BUFFERING | FILE_FLAG_OVERLAPPED) qua Win32 I/O Completion Port (IOCP)
        //   tương đương FIO --ioengine=libaio --direct=1 --time_based --randrepeat=0 --end_fsync=1.
        // - Đo chính xác 4 tầng chuẩn KDiskMark (Standard & NVMe SSD):
        //     Standard: SEQ1M Q8T1 · SEQ1M Q1T1    · RND4K Q32T1  · RND4K Q1T1
        //     NVMe SSD: SEQ1M Q8T1 · SEQ128K Q32T1 · RND4K Q32T16 · RND4K Q1T1
        // - Thu thập đủ 4 đại lượng: MB/s (10^6 B/s chuẩn KDiskMark/CDM), GB/s, IOPS và Độ trễ hoàn tất trung bình (μs).

        private const uint FILE_FLAG_NO_BUFFERING    = 0x20000000;
        private const uint FILE_FLAG_OVERLAPPED      = 0x40000000;
        private const uint FILE_FLAG_SEQUENTIAL_SCAN = 0x08000000;
        private const uint FILE_FLAG_RANDOM_ACCESS   = 0x10000000;
        private const uint IOCTL_DISK_GET_LENGTH_INFO = 0x0007405C;
        private const int  ERROR_IO_PENDING          = 997;
        private const int  OV_STRIDE                 = 64; // 64-byte cache-line aligned OVERLAPPED slot

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool WriteFile(SafeFileHandle hFile, IntPtr lpBuffer, uint nNumberOfBytesToWrite, out uint lpNumberOfBytesWritten, IntPtr lpOverlapped);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool ReadFile(SafeFileHandle hFile, IntPtr lpBuffer, uint nNumberOfBytesToRead, out uint lpNumberOfBytesRead, IntPtr lpOverlapped);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool SetFilePointerEx(SafeFileHandle hFile, long liDistanceToMove, out long lpNewFilePointer, uint dwMoveMethod);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool FlushFileBuffers(SafeFileHandle hFile);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool CloseHandle(IntPtr hObject);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern IntPtr CreateIoCompletionPort(IntPtr FileHandle, IntPtr ExistingCompletionPort, UIntPtr CompletionKey, uint NumberOfConcurrentThreads);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern IntPtr CreateIoCompletionPort(SafeFileHandle FileHandle, IntPtr ExistingCompletionPort, UIntPtr CompletionKey, uint NumberOfConcurrentThreads);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool GetQueuedCompletionStatus(IntPtr CompletionPort, out uint lpNumberOfBytesTransferred, out UIntPtr lpCompletionKey, out IntPtr lpOverlapped, uint dwMilliseconds);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool PostQueuedCompletionStatus(IntPtr CompletionPort, uint dwNumberOfBytesTransferred, UIntPtr dwCompletionKey, IntPtr lpOverlapped);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool CancelIoEx(SafeFileHandle hFile, IntPtr lpOverlapped);

        public struct IocpPassMetrics
        {
            public double BandwidthMBs; // Decimal MB/s (bytes / 1,000,000 / sec) — chuẩn KDiskMark / CrystalDiskMark
            public double Iops;
            public double MeanLatencyUs;
            public long TotalBytes;
            public long TotalOps;
            public long Errors;
        }

        public static long QueryPhysicalDriveLengthBytes(SafeFileHandle h, int driveNumber)
        {
            if (h != null && !h.IsInvalid)
            {
                IntPtr pOut = Marshal.AllocHGlobal(16);
                try
                {
                    uint ret;
                    if (DeviceIoControl(h, IOCTL_DISK_GET_LENGTH_INFO, IntPtr.Zero, 0, pOut, 16, out ret, IntPtr.Zero) && ret >= 8)
                    {
                        long len = Marshal.ReadInt64(pOut, 0);
                        if (len > 0) return len;
                    }
                }
                catch { }
                finally { Marshal.FreeHGlobal(pOut); }
            }

            try
            {
                using (var s = new ManagementObjectSearcher("SELECT Size FROM Win32_DiskDrive WHERE Index=" + driveNumber))
                {
                    foreach (ManagementObject mo in s.Get())
                    {
                        long sz = (long)LowLevelHardware.ToULong(mo["Size"]);
                        if (sz > 0) return sz;
                    }
                }
            }
            catch { }
            return 0;
        }

        private static void FillRandomBuffer(IntPtr target, int length, ulong seed)
        {
            byte[] tmp = new byte[Math.Min(length, 65536)];
            ulong x = seed != 0 ? seed : 0x9E3779B97F4A7C15UL;
            for (int i = 0; i < tmp.Length; i += 8)
            {
                x ^= x >> 12;
                x ^= x << 25;
                x ^= x >> 27;
                ulong v = x * 2685821657736338717UL;
                int rem = Math.Min(8, tmp.Length - i);
                for (int b = 0; b < rem; b++)
                    tmp[i + b] = (byte)((v >> (b * 8)) & 0xFF);
            }
            for (int off = 0; off < length; off += tmp.Length)
            {
                int copyLen = Math.Min(tmp.Length, length - off);
                Marshal.Copy(tmp, 0, IntPtr.Add(target, off), copyLen);
            }
        }

        private static void WriteOverlappedOffset(IntPtr ovPtr, long byteOffset)
        {
            // OVERLAPPED layout on x64 (32 bytes): Internal(0,8), InternalHigh(8,8), Offset(16,4), OffsetHigh(20,4), hEvent(24,8)
            // OVERLAPPED layout on x86 (20 bytes): Internal(0,4), InternalHigh(4,4), Offset(8,4),  OffsetHigh(12,4), hEvent(16,4)
            if (IntPtr.Size == 8)
            {
                Marshal.WriteInt64(ovPtr, 0, 0L);
                Marshal.WriteInt64(ovPtr, 8, 0L);
                Marshal.WriteInt32(ovPtr, 16, unchecked((int)(byteOffset & 0xFFFFFFFFL)));
                Marshal.WriteInt32(ovPtr, 20, unchecked((int)((byteOffset >> 32) & 0xFFFFFFFFL)));
                Marshal.WriteInt64(ovPtr, 24, 0L);
            }
            else
            {
                Marshal.WriteInt32(ovPtr, 0, 0);
                Marshal.WriteInt32(ovPtr, 4, 0);
                Marshal.WriteInt32(ovPtr, 8, unchecked((int)(byteOffset & 0xFFFFFFFFL)));
                Marshal.WriteInt32(ovPtr, 12, unchecked((int)((byteOffset >> 32) & 0xFFFFFFFFL)));
                Marshal.WriteInt32(ovPtr, 16, 0);
            }
        }

        /// <summary>
        /// Chạy 1 lượt đo IOCP Time-Based chuẩn FIO (--ioengine=libaio --direct=1 --time_based --end_fsync=1).
        /// Có 140ms làm nóng hàng đợi (Warm-up) trước khi bấm giờ để loại bỏ sai số khởi tạo Queue Depth.
        /// </summary>
        public static IocpPassMetrics RunIocpTimeBasedPass(
            SafeFileHandle handle,
            long spanBytes,
            int blockBytes,
            int queueDepthPerThread,
            int threadCount,
            bool isRandom,
            bool isWrite,
            int measureMs,
            Func<bool> isCancelled)
        {
            Func<bool> checkCancel = isCancelled ?? (() => false);
            var result = new IocpPassMetrics();
            if (handle == null || handle.IsInvalid || spanBytes < blockBytes || blockBytes < 4096)
                return result;

            int threads = Math.Max(1, Math.Min(16, threadCount));
            int qPerThread = Math.Max(1, Math.Min(64, queueDepthPerThread));
            int totalSlots = threads * qPerThread;
            long totalBlocks = Math.Max(1L, spanBytes / blockBytes);

            IntPtr iocp = CreateIoCompletionPort(new IntPtr(-1), IntPtr.Zero, UIntPtr.Zero, (uint)threads);
            if (iocp == IntPtr.Zero) return result;

            IntPtr rawBufMem = IntPtr.Zero;
            IntPtr rawOvMem = IntPtr.Zero;

            try
            {
                IntPtr bound = CreateIoCompletionPort(handle, iocp, UIntPtr.Zero, (uint)threads);
                if (bound == IntPtr.Zero) return result;

                // Cấp phát toàn bộ bộ đệm 4K-aligned cho các slot trong 1 vùng nhớ liên tục (giảm phân mảnh TLB)
                long totalBufAlloc = (long)totalSlots * blockBytes + 4096L;
                rawBufMem = Marshal.AllocHGlobal(new IntPtr(totalBufAlloc));
                long alignedBaseBuf = (rawBufMem.ToInt64() + 4095L) & ~4095L;

                // Chỉ cần điền dữ liệu ngẫu nhiên nếu là lượt Ghi
                if (isWrite)
                {
                    int initFill = Math.Min((int)Math.Min(totalBufAlloc - 4096L, 4L * 1048576L), totalSlots * blockBytes);
                    FillRandomBuffer(new IntPtr(alignedBaseBuf), initFill, 0xD1B54A32D192ED03UL);
                    for (int copied = initFill; copied < totalSlots * blockBytes; copied += initFill)
                    {
                        int chunk = Math.Min(initFill, totalSlots * blockBytes - copied);
                        byte[] mirror = new byte[Math.Min(chunk, 65536)];
                        for (int m = 0; m < chunk; m += mirror.Length)
                        {
                            int c = Math.Min(mirror.Length, chunk - m);
                            Marshal.Copy(new IntPtr(alignedBaseBuf + m), mirror, 0, c);
                            Marshal.Copy(mirror, 0, new IntPtr(alignedBaseBuf + copied + m), c);
                        }
                    }
                }

                rawOvMem = Marshal.AllocHGlobal(totalSlots * OV_STRIDE + 64);
                long baseOvAddr = (rawOvMem.ToInt64() + 63L) & ~63L;

                long[] submitTicks = new long[totalSlots];
                long seqCursor = 0;
                int inFlight = 0;
                int draining = 0;

                long freq = Stopwatch.Frequency;
                long warmTicks = (totalBlocks <= 64 || blockBytes >= 1048576 && qPerThread == 1) ? (freq * 60L / 1000L) : (freq * 140L / 1000L);
                long runTicks = freq * Math.Max(400, measureMs) / 1000L;
                long startTick = Stopwatch.GetTimestamp();
                long measureStartTick = startTick + warmTicks;
                long measureEndTick = measureStartTick + runTicks;

                long sumBytes = 0;
                long sumOps = 0;
                long sumLatTicks = 0;
                long sumErrors = 0;
                long lastMeasuredCompletionTick = measureStartTick;

                // Hàm nạp 1 slot vào hàng đợi phần cứng NVMe/AHCI
                Func<int, ulong, ulong> submitSlot = (slot, rngState) =>
                {
                    long blockIdx;
                    if (isRandom)
                    {
                        rngState ^= rngState >> 12;
                        rngState ^= rngState << 25;
                        rngState ^= rngState >> 27;
                        ulong r = rngState * 2685821657736338717UL;
                        blockIdx = (long)(r % (ulong)totalBlocks);
                    }
                    else
                    {
                        long seq = System.Threading.Interlocked.Increment(ref seqCursor) - 1L;
                        blockIdx = seq % totalBlocks;
                    }

                    long byteOff = blockIdx * blockBytes;
                    IntPtr ovPtr = new IntPtr(baseOvAddr + (long)slot * OV_STRIDE);
                    IntPtr bufPtr = new IntPtr(alignedBaseBuf + (long)slot * blockBytes);
                    WriteOverlappedOffset(ovPtr, byteOff);

                    submitTicks[slot] = Stopwatch.GetTimestamp();
                    System.Threading.Interlocked.Increment(ref inFlight);

                    uint xfer;
                    bool ok = isWrite
                        ? WriteFile(handle, bufPtr, (uint)blockBytes, out xfer, ovPtr)
                        : ReadFile(handle, bufPtr, (uint)blockBytes, out xfer, ovPtr);

                    if (!ok)
                    {
                        int err = Marshal.GetLastWin32Error();
                        if (err != ERROR_IO_PENDING)
                        {
                            System.Threading.Interlocked.Decrement(ref inFlight);
                            System.Threading.Interlocked.Increment(ref sumErrors);
                        }
                    }
                    return rngState;
                };

                // Bơm đầy toàn bộ Queue Depth ban đầu
                ulong seed0 = (ulong)Environment.TickCount ^ 0xA5A55A5AA5A55A5AUL;
                for (int s = 0; s < totalSlots && !checkCancel(); s++)
                {
                    seed0 = submitSlot(s, seed0 + (ulong)(s * 7919));
                }

                // Khởi chạy T luồng thu nhận IOCP (T=1 chạy trực tiếp trên luồng hiện tại, T>1 mở worker song song)
                var workers = new System.Threading.Thread[Math.Max(0, threads - 1)];
                System.Threading.ParameterizedThreadStart workerBody = obj =>
                {
                    int tid = (int)obj;
                    ulong localRng = 0x9E3779B97F4A7C15UL ^ ((ulong)(tid + 1) * 0xBF58476D1CE4E5B9UL) ^ (ulong)Stopwatch.GetTimestamp();
                    long locBytes = 0, locOps = 0, locLat = 0, locErr = 0, locLastTick = 0;

                    while (true)
                    {
                        if (System.Threading.Interlocked.CompareExchange(ref inFlight, 0, 0) <= 0 &&
                            System.Threading.Interlocked.CompareExchange(ref draining, 0, 0) != 0)
                        {
                            break;
                        }

                        uint xfer;
                        UIntPtr key;
                        IntPtr ovPtr;
                        bool dqOk = GetQueuedCompletionStatus(iocp, out xfer, out key, out ovPtr, 1500);
                        bool cancelled = checkCancel();

                        if (ovPtr == IntPtr.Zero)
                        {
                            if (key == new UIntPtr(0xDEADu)) break;
                            if (cancelled || Stopwatch.GetTimestamp() >= measureEndTick)
                            {
                                System.Threading.Interlocked.Exchange(ref draining, 1);
                                if (System.Threading.Interlocked.CompareExchange(ref inFlight, 0, 0) <= 0) break;
                            }
                            continue;
                        }

                        long now = Stopwatch.GetTimestamp();
                        int slot = (int)((ovPtr.ToInt64() - baseOvAddr) / OV_STRIDE);
                        long subTick = (slot >= 0 && slot < totalSlots) ? submitTicks[slot] : now;
                        long rem = System.Threading.Interlocked.Decrement(ref inFlight);

                        if (dqOk && xfer > 0)
                        {
                            if (now >= measureStartTick && !cancelled)
                            {
                                locBytes += xfer;
                                locOps++;
                                if (now > subTick) locLat += (now - subTick);
                                locLastTick = now;
                            }
                        }
                        else if (!dqOk)
                        {
                            int err = Marshal.GetLastWin32Error();
                            if (err != 995 /*ERROR_OPERATION_ABORTED*/ && !cancelled)
                                locErr++;
                        }

                        if (!cancelled && now < measureEndTick && System.Threading.Interlocked.CompareExchange(ref draining, 0, 0) == 0)
                        {
                            localRng = submitSlot(slot, localRng);
                        }
                        else
                        {
                            if (System.Threading.Interlocked.Exchange(ref draining, 1) == 0 && cancelled)
                            {
                                try { CancelIoEx(handle, IntPtr.Zero); } catch { }
                            }
                            if (rem <= 0)
                            {
                                for (int k = 0; k < threads; k++)
                                    PostQueuedCompletionStatus(iocp, 0, new UIntPtr(0xDEADu), IntPtr.Zero);
                                break;
                            }
                        }
                    }

                    if (locBytes > 0) System.Threading.Interlocked.Add(ref sumBytes, locBytes);
                    if (locOps > 0) System.Threading.Interlocked.Add(ref sumOps, locOps);
                    if (locLat > 0) System.Threading.Interlocked.Add(ref sumLatTicks, locLat);
                    if (locErr > 0) System.Threading.Interlocked.Add(ref sumErrors, locErr);
                    if (locLastTick > 0)
                    {
                        long curMax;
                        do
                        {
                            curMax = System.Threading.Interlocked.Read(ref lastMeasuredCompletionTick);
                            if (locLastTick <= curMax) break;
                        }
                        while (System.Threading.Interlocked.CompareExchange(ref lastMeasuredCompletionTick, locLastTick, curMax) != curMax);
                    }
                };

                for (int w = 0; w < workers.Length; w++)
                {
                    workers[w] = new System.Threading.Thread(workerBody)
                    {
                        IsBackground = true,
                        Name = "LapTool_KdmIocp_" + w
                    };
                    workers[w].Start(w + 1);
                }

                // Luồng 0 chạy ngay tại đây
                workerBody(0);

                for (int w = 0; w < workers.Length; w++)
                {
                    try { workers[w].Join(3000); } catch { }
                }

                // FIO --end_fsync=1: đẩy sạch bộ đệm ghi xuống NAND/đĩa trước khi chốt thời gian ghi
                if (isWrite && !checkCancel())
                {
                    FlushFileBuffers(handle);
                    lastMeasuredCompletionTick = Stopwatch.GetTimestamp();
                }

                long endTick = Math.Max(lastMeasuredCompletionTick, Stopwatch.GetTimestamp());
                double measuredSec = (endTick - measureStartTick) / (double)freq;
                if (measuredSec < 0.02) measuredSec = Math.Max(0.02, (endTick - startTick) / (double)freq);

                result.TotalBytes = sumBytes;
                result.TotalOps = sumOps;
                result.Errors = sumErrors;
                if (sumOps > 0 && measuredSec > 0)
                {
                    // KDiskMark / CrystalDiskMark chuẩn: 1 MB/s = 1,000,000 bytes/s (10^6 B/s)
                    result.BandwidthMBs = (sumBytes / 1000000.0) / measuredSec;
                    result.Iops = sumOps / measuredSec;
                    result.MeanLatencyUs = ((sumLatTicks * 1000000.0) / freq) / sumOps;
                }
            }
            finally
            {
                if (rawOvMem != IntPtr.Zero) Marshal.FreeHGlobal(rawOvMem);
                if (rawBufMem != IntPtr.Zero) Marshal.FreeHGlobal(rawBufMem);
                if (iocp != IntPtr.Zero) CloseHandle(iocp);
            }

            return result;
        }

        // ===================== 4. ASYNC KDISKMARK SESSION MANAGER (CHO TAB THÔNG SỐ -> Ổ CỨNG) =====================
        private static readonly object _benchLock = new object();
        private static bool _benchRunning = false;
        private static bool _benchCancel = false;
        private static string _benchLetter = "";
        private static string _benchStage = "";
        private static int _benchPct = 0;
        private static int _benchStep = 0;
        private static int _benchTotalSteps = 8;
        private static string _benchActiveTestFile = "";
        private static DiskBenchResult _benchCurrent = null;
        private static readonly Dictionary<string, DiskBenchResult> _benchCompletedByLetter =
            new Dictionary<string, DiskBenchResult>(StringComparer.OrdinalIgnoreCase);

        public static List<DiskBenchRowResult> BuildKdmRows(string preset)
        {
            bool nvme = string.Equals(preset, "nvme", StringComparison.OrdinalIgnoreCase);
            if (nvme)
            {
                return new List<DiskBenchRowResult>
                {
                    new DiskBenchRowResult { Id = "t1", Label = "SEQ1M Q8T1",   Subtitle = "Tuần tự 1 MiB · Queue 8 · Thread 1",    IsRandom = false, BlockKiB = 1024, Queues = 8,  Threads = 1 },
                    new DiskBenchRowResult { Id = "t2", Label = "SEQ128K Q32T1",Subtitle = "Tuần tự 128 KiB · Queue 32 · Thread 1", IsRandom = false, BlockKiB = 128,  Queues = 32, Threads = 1 },
                    new DiskBenchRowResult { Id = "t3", Label = "RND4K Q32T16", Subtitle = "Ngẫu nhiên 4 KiB · Queue 32 · Thread 16",IsRandom = true,  BlockKiB = 4,    Queues = 32, Threads = Math.Min(16, Math.Max(4, Environment.ProcessorCount)) },
                    new DiskBenchRowResult { Id = "t4", Label = "RND4K Q1T1",   Subtitle = "Ngẫu nhiên 4 KiB · Queue 1 · Thread 1", IsRandom = true,  BlockKiB = 4,    Queues = 1,  Threads = 1 }
                };
            }
            return new List<DiskBenchRowResult>
            {
                new DiskBenchRowResult { Id = "t1", Label = "SEQ1M Q8T1",  Subtitle = "Tuần tự 1 MiB · Queue 8 · Thread 1",    IsRandom = false, BlockKiB = 1024, Queues = 8,  Threads = 1 },
                new DiskBenchRowResult { Id = "t2", Label = "SEQ1M Q1T1",  Subtitle = "Tuần tự 1 MiB · Queue 1 · Thread 1",    IsRandom = false, BlockKiB = 1024, Queues = 1,  Threads = 1 },
                new DiskBenchRowResult { Id = "t3", Label = "RND4K Q32T1", Subtitle = "Ngẫu nhiên 4 KiB · Queue 32 · Thread 1",IsRandom = true,  BlockKiB = 4,    Queues = 32, Threads = 1 },
                new DiskBenchRowResult { Id = "t4", Label = "RND4K Q1T1",  Subtitle = "Ngẫu nhiên 4 KiB · Queue 1 · Thread 1", IsRandom = true,  BlockKiB = 4,    Queues = 1,  Threads = 1 }
            };
        }

        public static Dictionary<string, object> GetAsyncBenchmarkStatus()
        {
            lock (_benchLock)
            {
                var completed = new Dictionary<string, object>();
                foreach (var kv in _benchCompletedByLetter)
                {
                    completed[kv.Key] = kv.Value.ToDict();
                }

                return new Dictionary<string, object>
                {
                    { "ok", true },
                    { "running", _benchRunning },
                    { "letter", _benchLetter ?? "" },
                    { "stage", _benchStage ?? "" },
                    { "pct", _benchPct },
                    { "step", _benchStep },
                    { "totalSteps", _benchTotalSteps },
                    { "current", _benchCurrent != null ? _benchCurrent.ToDict() : null },
                    { "completed", completed }
                };
            }
        }

        public static Dictionary<string, object> StopAsyncBenchmark()
        {
            lock (_benchLock)
            {
                _benchCancel = true;
                if (_benchRunning)
                    _benchStage = "Đang dừng & dọn tệp đo tạm…";
            }
            return new Dictionary<string, object> { { "ok", true }, { "message", "Đã gửi lệnh dừng đo tốc độ ổ cứng." } };
        }

        public static Dictionary<string, object> StartAsyncBenchmark(string driveLetter, string preset, string mode, int fileSizeMiB, int loops)
        {
            string letter = (driveLetter ?? "C").Trim(':', ' ', '\\', '/').ToUpperInvariant();
            if (letter.Length > 1) letter = letter.Substring(0, 1);

            lock (_benchLock)
            {
                if (_benchRunning)
                {
                    return new Dictionary<string, object>
                    {
                        { "ok", false },
                        { "message", "Đang chạy bài đo trên ổ " + _benchLetter + ": — vui lòng chờ hoàn tất hoặc bấm Dừng trước." }
                    };
                }

                if (fileSizeMiB < 128) fileSizeMiB = 512;
                if (fileSizeMiB > 4096) fileSizeMiB = 4096;
                if (loops < 1) loops = 1;
                if (loops > 5) loops = 5;

                string cleanMode = string.Equals(mode, "read", StringComparison.OrdinalIgnoreCase) ? "read" : "rw";
                string cleanPreset = string.Equals(preset, "nvme", StringComparison.OrdinalIgnoreCase) ? "nvme" : "standard";

                _benchRunning = true;
                _benchCancel = false;
                _benchLetter = letter + ":";
                _benchPct = 3;
                _benchStep = 0;
                _benchTotalSteps = cleanMode == "read" ? 4 : 8;
                _benchStage = "Đang chuẩn bị tệp dữ liệu ngẫu nhiên " + (fileSizeMiB >= 1024 ? ((fileSizeMiB / 1024) + " GiB") : (fileSizeMiB + " MiB")) + "…";
                _benchCurrent = new DiskBenchResult
                {
                    Ok = true,
                    DriveLetter = letter + ":",
                    Preset = cleanPreset,
                    Mode = cleanMode,
                    FileSizeMiB = fileSizeMiB,
                    Loops = loops,
                    Rows = BuildKdmRows(cleanPreset),
                    TestedAt = DateTime.Now.ToString("HH:mm:ss")
                };

                var worker = new System.Threading.Thread(() =>
                {
                    ExecuteKdmBenchmarkSession(letter, cleanPreset, cleanMode, fileSizeMiB, loops);
                })
                {
                    IsBackground = true,
                    Name = "LapTool_KdmSession_" + letter
                };
                worker.Start();
            }

            return GetAsyncBenchmarkStatus();
        }

        private static void ExecuteKdmBenchmarkSession(string letter, string preset, string mode, int requestedMiB, int loops)
        {
            string root = letter + @":\";
            string benchDir = "";
            string testFile = "";

            try
            {
                if (!Directory.Exists(root))
                    throw new IOException("Ổ đĩa " + letter + ": không tồn tại hoặc chưa gắn ký tự phân vùng.");

                var di = new DriveInfo(root);
                long freeBytes = di.AvailableFreeSpace;
                long minRequired = 300L * 1048576L;
                if (freeBytes < minRequired)
                    throw new IOException("Ổ " + letter + ": cần còn trống ít nhất 300 MB để tạo tệp đo tốc độ an toàn.");

                // Tự co tệp đo nếu ổ còn ít dung lượng trống (luôn chừa tối thiểu 256 MB trống an toàn)
                long maxSafeMiB = Math.Max(128L, (freeBytes - 256L * 1048576L) / 1048576L);
                int actualMiB = (int)Math.Min(requestedMiB, maxSafeMiB);
                if (actualMiB < 128) actualMiB = 128;
                long totalFileBytes = (long)actualMiB * 1048576L;

                lock (_benchLock)
                {
                    if (_benchCurrent != null) _benchCurrent.FileSizeMiB = actualMiB;
                }

                benchDir = Path.Combine(root, "LapDoctor_TempBench");
                try
                {
                    Directory.CreateDirectory(benchDir);
                }
                catch
                {
                    benchDir = Path.Combine(Path.GetTempPath(), "LapDoctor_TempBench");
                    if (!benchDir.StartsWith(letter + ":", StringComparison.OrdinalIgnoreCase))
                        throw new IOException("Cần quyền Administrator để tạo tệp đo trực tiếp trên ổ " + letter + ":.");
                    Directory.CreateDirectory(benchDir);
                }

                testFile = Path.Combine(benchDir, "kdm_" + Guid.NewGuid().ToString("N") + ".tmp");
                _benchActiveTestFile = testFile;

                // Bước 0 (Chuẩn KDiskMark prepareBenchmarkFile): Tạo và ghi đầy dữ liệu ngẫu nhiên không nén được (1 MiB chunks)
                // giúp mở hoàn toàn NTFS ValidDataLength để cả Đọc lẫn Ghi RND4K đều đạt tốc độ phần cứng thật!
                const int prepChunk = 4 * 1048576; // 4 MiB chunk cho tốc độ tạo tệp nhanh
                IntPtr rawPrep = Marshal.AllocHGlobal(prepChunk + 4096);
                IntPtr alignedPrep = new IntPtr((rawPrep.ToInt64() + 4095L) & ~4095L);
                double prepWriteMBs = 0;
                try
                {
                    FillRandomBuffer(alignedPrep, prepChunk, 0x517CC1B727220A95UL);
                    var swPrep = Stopwatch.StartNew();
                    using (var hPrep = CreateFile(testFile, 0xC0000000u, 0, IntPtr.Zero, 2 /*CREATE_ALWAYS*/, FILE_FLAG_NO_BUFFERING | FILE_FLAG_SEQUENTIAL_SCAN, IntPtr.Zero))
                    {
                        if (hPrep.IsInvalid)
                            throw new IOException("Không thể tạo tệp đo Direct I/O (Win32 Error " + Marshal.GetLastWin32Error() + ").");

                        long written = 0;
                        while (written < totalFileBytes && !_benchCancel)
                        {
                            uint toWrite = (uint)Math.Min(prepChunk, totalFileBytes - written);
                            uint wr;
                            if (!WriteFile(hPrep, alignedPrep, toWrite, out wr, IntPtr.Zero) || wr == 0)
                                throw new IOException("Lỗi ghi khởi tạo tệp đo (Win32 Error " + Marshal.GetLastWin32Error() + ").");
                            written += wr;

                            lock (_benchLock)
                            {
                                _benchPct = 3 + (int)((written * 12L) / totalFileBytes); // 3% -> 15%
                                _benchStage = string.Format("Đang khởi tạo tệp đo ngẫu nhiên ({0}/{1} MiB)…", written / 1048576L, actualMiB);
                            }
                        }
                        FlushFileBuffers(hPrep);
                    }
                    swPrep.Stop();
                    prepWriteMBs = (totalFileBytes / 1000000.0) / Math.Max(0.01, swPrep.Elapsed.TotalSeconds);
                }
                finally
                {
                    Marshal.FreeHGlobal(rawPrep);
                }

                if (_benchCancel) throw new OperationCanceledException("Đã hủy bài đo theo yêu cầu.");

                // Điều chỉnh thời gian đo thông minh theo tốc độ thực của ổ (SSD chạy đủ 2 lượt chuẩn KDiskMark; HDD chậm tránh treo lâu)
                bool isSlowHdd = prepWriteMBs < 190.0;
                int effLoops = isSlowHdd ? 1 : loops;
                int seqMeasureMs = isSlowHdd ? 1800 : 1700;
                int rndMeasureMs = isSlowHdd ? 1500 : 1700;

                List<DiskBenchRowResult> rows;
                lock (_benchLock)
                {
                    _benchCurrent.Loops = effLoops;
                    rows = _benchCurrent.Rows;
                }

                int totalSteps = (mode == "read") ? rows.Count : (rows.Count * 2);
                int doneSteps = 0;

                // Giai đoạn 1: Đo Tốc độ Đọc (4 hàng theo thứ tự KDiskMark: Test 1 -> Test 2 -> Test 3 -> Test 4)
                for (int i = 0; i < rows.Count && !_benchCancel; i++)
                {
                    var row = rows[i];
                    lock (_benchLock)
                    {
                        row.ReadRunning = true;
                        _benchStep = doneSteps + 1;
                    }

                    double bestMBs = 0, bestIops = 0, bestLatUs = 0;
                    for (int lp = 0; lp < effLoops && !_benchCancel; lp++)
                    {
                        lock (_benchLock)
                        {
                            _benchStage = string.Format("Đang đo ĐỌC {0} (Lượt {1}/{2})…", row.Label, lp + 1, effLoops);
                        }

                        uint flags = FILE_FLAG_NO_BUFFERING | FILE_FLAG_OVERLAPPED | (row.IsRandom ? FILE_FLAG_RANDOM_ACCESS : FILE_FLAG_SEQUENTIAL_SCAN);
                        using (var hRead = CreateFile(testFile, 0x80000000u, 1, IntPtr.Zero, 3 /*OPEN_EXISTING*/, flags, IntPtr.Zero))
                        {
                            if (hRead.IsInvalid)
                                throw new IOException("Không mở được tệp đo Đọc (Win32 Error " + Marshal.GetLastWin32Error() + ").");

                            var m = RunIocpTimeBasedPass(
                                hRead,
                                totalFileBytes,
                                row.BlockKiB * 1024,
                                row.Queues,
                                row.Threads,
                                row.IsRandom,
                                false,
                                row.IsRandom ? rndMeasureMs : seqMeasureMs,
                                () => _benchCancel);

                            // Giống Peak/Default của KDiskMark: cập nhật giá trị tốt nhất qua các lượt để khử nhiễu OS nền
                            if (m.BandwidthMBs >= bestMBs)
                            {
                                bestMBs = m.BandwidthMBs;
                                bestIops = m.Iops;
                                bestLatUs = m.MeanLatencyUs;
                            }
                        }
                    }

                    doneSteps++;
                    lock (_benchLock)
                    {
                        row.ReadRunning = false;
                        if (!_benchCancel)
                        {
                            row.ReadMBs = bestMBs;
                            row.ReadIops = bestIops;
                            row.ReadLatencyUs = bestLatUs;
                            row.ReadDone = true;
                        }
                        _benchPct = 15 + (int)((doneSteps * 83L) / Math.Max(1, totalSteps));
                    }
                }

                // Giai đoạn 2: Đo Tốc độ Ghi (nếu chọn chế độ Đọc & Ghi)
                if (mode != "read" && !_benchCancel)
                {
                    for (int i = 0; i < rows.Count && !_benchCancel; i++)
                    {
                        var row = rows[i];
                        lock (_benchLock)
                        {
                            row.WriteRunning = true;
                            _benchStep = doneSteps + 1;
                        }

                        double bestMBs = 0, bestIops = 0, bestLatUs = 0;
                        for (int lp = 0; lp < effLoops && !_benchCancel; lp++)
                        {
                            lock (_benchLock)
                            {
                                _benchStage = string.Format("Đang đo GHI {0} (Lượt {1}/{2})…", row.Label, lp + 1, effLoops);
                            }

                            uint flags = FILE_FLAG_NO_BUFFERING | FILE_FLAG_OVERLAPPED | (row.IsRandom ? FILE_FLAG_RANDOM_ACCESS : FILE_FLAG_SEQUENTIAL_SCAN);
                            using (var hWrite = CreateFile(testFile, 0xC0000000u, 0, IntPtr.Zero, 3 /*OPEN_EXISTING*/, flags, IntPtr.Zero))
                            {
                                if (hWrite.IsInvalid)
                                    throw new IOException("Không mở được tệp đo Ghi (Win32 Error " + Marshal.GetLastWin32Error() + ").");

                                var m = RunIocpTimeBasedPass(
                                    hWrite,
                                    totalFileBytes,
                                    row.BlockKiB * 1024,
                                    row.Queues,
                                    row.Threads,
                                    row.IsRandom,
                                    true,
                                    row.IsRandom ? rndMeasureMs : seqMeasureMs,
                                    () => _benchCancel);

                                if (m.BandwidthMBs >= bestMBs)
                                {
                                    bestMBs = m.BandwidthMBs;
                                    bestIops = m.Iops;
                                    bestLatUs = m.MeanLatencyUs;
                                }
                            }
                        }

                        doneSteps++;
                        lock (_benchLock)
                        {
                            row.WriteRunning = false;
                            if (!_benchCancel)
                            {
                                row.WriteMBs = bestMBs;
                                row.WriteIops = bestIops;
                                row.WriteLatencyUs = bestLatUs;
                                row.WriteDone = true;
                            }
                            _benchPct = 15 + (int)((doneSteps * 83L) / Math.Max(1, totalSteps));
                        }
                    }
                }

                if (_benchCancel) throw new OperationCanceledException("Đã dừng bài đo tốc độ.");

                lock (_benchLock)
                {
                    var cur = _benchCurrent;
                    if (cur != null && cur.Rows.Count >= 4)
                    {
                        cur.SeqReadMBs = cur.Rows[0].ReadMBs;
                        cur.SeqWriteMBs = cur.Rows[0].WriteMBs;
                        cur.Rand4KReadMBs = cur.Rows[3].ReadMBs;
                        cur.Rand4KWriteMBs = cur.Rows[3].WriteMBs;
                        cur.Rand4KReadIops = (int)Math.Round(cur.Rows[3].ReadIops);
                        cur.Rand4KWriteIops = (int)Math.Round(cur.Rows[3].WriteIops);
                        cur.Rand4KReadLatUs = cur.Rows[3].ReadLatencyUs;
                        cur.Rand4KWriteLatUs = cur.Rows[3].WriteLatencyUs;
                        cur.Ok = true;
                        cur.TestedAt = DateTime.Now.ToString("HH:mm:ss");
                        cur.Message = mode == "read"
                            ? string.Format("Ổ {0}: SEQ1M Q8T1 Đọc {1:0.0} MB/s · RND4K Q32 Đọc {2:N0} IOPS",
                                letter, cur.SeqReadMBs, cur.Rows[2].ReadIops)
                            : string.Format("Ổ {0}: SEQ1M Đọc {1:0.0} / Ghi {2:0.0} MB/s · RND4K Q32 {3:N0} IOPS",
                                letter, cur.SeqReadMBs, cur.SeqWriteMBs, cur.Rows[2].ReadIops);
                        _benchCompletedByLetter[letter + ":"] = cur;
                    }
                    _benchPct = 100;
                    _benchStage = "Hoàn tất";
                }
            }
            catch (OperationCanceledException)
            {
                lock (_benchLock)
                {
                    _benchStage = "Đã hủy bài đo.";
                    if (_benchCurrent != null)
                    {
                        _benchCurrent.Ok = false;
                        _benchCurrent.Message = "Đã dừng bài đo theo yêu cầu.";
                    }
                }
            }
            catch (Exception ex)
            {
                lock (_benchLock)
                {
                    _benchStage = "Lỗi: " + ex.Message;
                    if (_benchCurrent != null)
                    {
                        _benchCurrent.Ok = false;
                        _benchCurrent.Message = ex.Message;
                    }
                }
            }
            finally
            {
                _benchActiveTestFile = "";
                try { if (!string.IsNullOrEmpty(testFile) && File.Exists(testFile)) File.Delete(testFile); } catch { }
                try { if (!string.IsNullOrEmpty(benchDir) && Directory.Exists(benchDir) && Directory.GetFileSystemEntries(benchDir).Length == 0) Directory.Delete(benchDir); } catch { }
                lock (_benchLock)
                {
                    _benchRunning = false;
                }
            }
        }

        public static void CleanupTempBenchmarkFiles()
        {
            lock (_benchLock) { _benchCancel = true; }
            try
            {
                string f = _benchActiveTestFile;
                if (!string.IsNullOrEmpty(f) && File.Exists(f)) File.Delete(f);
            }
            catch { }
        }

        public static DiskBenchResult RunLiveDiskBenchmark(string driveLetter)
        {
            string letter = (driveLetter ?? "C").Trim(':', ' ', '\\', '/').ToUpperInvariant();
            if (letter.Length > 1) letter = letter.Substring(0, 1);
            ExecuteKdmBenchmarkSession(letter, "standard", "rw", 1024, 1);
            lock (_benchLock)
            {
                DiskBenchResult done;
                if (_benchCompletedByLetter.TryGetValue(letter + ":", out done))
                    return done;
                return _benchCurrent ?? new DiskBenchResult { Ok = false, DriveLetter = letter + ":", Message = "Không thể đo ổ " + letter + ":" };
            }
        }
    }
}
