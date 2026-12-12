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

    public class DiskBenchResult
    {
        public bool Ok;
        public string DriveLetter;
        public double SeqReadMBs;
        public double SeqWriteMBs;
        public double Rand4KReadMBs;
        public double Rand4KWriteMBs;
        public int Rand4KReadIops;
        public int Rand4KWriteIops;
        public string TestedAt;
        public string Message;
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

        // ===================== 3. CRYSTALDISKMARK-GRADE SEQ1M Q8T1 + RND4K BENCHMARK =====================
        private const uint FILE_FLAG_NO_BUFFERING  = 0x20000000;
        private const uint FILE_FLAG_OVERLAPPED    = 0x40000000;
        private const uint FILE_FLAG_WRITE_THROUGH = 0x80000000;
        private const int  ERROR_IO_PENDING        = 997;

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool WriteFile(SafeFileHandle hFile, IntPtr lpBuffer, uint nNumberOfBytesToWrite, out uint lpNumberOfBytesWritten, IntPtr lpOverlapped);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool ReadFile(SafeFileHandle hFile, IntPtr lpBuffer, uint nNumberOfBytesToRead, out uint lpNumberOfBytesRead, IntPtr lpOverlapped);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool SetFilePointerEx(SafeFileHandle hFile, long liDistanceToMove, out long lpNewFilePointer, uint dwMoveMethod);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool SetEndOfFile(SafeFileHandle hFile);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool FlushFileBuffers(SafeFileHandle hFile);

        [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        private static extern IntPtr CreateEvent(IntPtr lpEventAttributes, bool bManualReset, bool bInitialState, string lpName);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool ResetEvent(IntPtr hEvent);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool CloseHandle(IntPtr hObject);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern uint WaitForMultipleObjects(uint nCount, IntPtr[] lpHandles, bool bWaitAll, uint dwMilliseconds);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool GetOverlappedResult(SafeFileHandle hFile, IntPtr lpOverlapped, out uint lpNumberOfBytesTransferred, bool bWait);

        private static double RunSeq1MQ8T1Pass(SafeFileHandle handle, IntPtr[] bufs, int blockSize, int totalBlocks, bool isWrite)
        {
            const int qd = 8;
            int ovSize = Marshal.SizeOf(typeof(System.Threading.NativeOverlapped));
            IntPtr[] ovPtrs = new IntPtr[qd];
            IntPtr[] events = new IntPtr[qd];
            bool[] active = new bool[qd];

            try
            {
                for (int i = 0; i < qd; i++)
                {
                    ovPtrs[i] = Marshal.AllocHGlobal(ovSize);
                    events[i] = CreateEvent(IntPtr.Zero, true, false, null);
                }

                int nextBlock = 0;
                int inFlight = 0;
                long totalBytes = 0;
                var sw = Stopwatch.StartNew();

                // Khởi chạy 8 yêu cầu I/O 1 MiB song song (Queue Depth 8)
                Func<int, bool> dispatch = slot =>
                {
                    if (nextBlock >= totalBlocks) return false;
                    long offset = (long)nextBlock * blockSize;
                    nextBlock++;

                    ResetEvent(events[slot]);
                    var ov = new System.Threading.NativeOverlapped
                    {
                        OffsetLow = (int)(offset & 0xFFFFFFFFL),
                        OffsetHigh = (int)((offset >> 32) & 0xFFFFFFFFL),
                        EventHandle = events[slot]
                    };
                    Marshal.StructureToPtr(ov, ovPtrs[slot], false);

                    uint xfer;
                    bool ok = isWrite
                        ? WriteFile(handle, bufs[slot], (uint)blockSize, out xfer, ovPtrs[slot])
                        : ReadFile(handle, bufs[slot], (uint)blockSize, out xfer, ovPtrs[slot]);

                    if (ok)
                    {
                        totalBytes += xfer;
                        active[slot] = false;
                        return true; // Hoàn thành đồng bộ ngay, có thể nạp tiếp
                    }
                    int err = Marshal.GetLastWin32Error();
                    if (err == ERROR_IO_PENDING)
                    {
                        active[slot] = true;
                        inFlight++;
                        return false;
                    }
                    active[slot] = false;
                    return false;
                };

                for (int i = 0; i < qd && nextBlock < totalBlocks; i++)
                {
                    while (dispatch(i)) { }
                }

                while (inFlight > 0)
                {
                    // Gom danh sách handle đang chờ hoàn tất
                    var waitList = new List<IntPtr>(inFlight);
                    var slotMap = new List<int>(inFlight);
                    for (int i = 0; i < qd; i++)
                    {
                        if (active[i]) { waitList.Add(events[i]); slotMap.Add(i); }
                    }
                    if (waitList.Count == 0) break;

                    uint w = WaitForMultipleObjects((uint)waitList.Count, waitList.ToArray(), false, 15000);
                    if (w >= (uint)waitList.Count) break;

                    int slot = slotMap[(int)w];
                    uint xfer;
                    if (GetOverlappedResult(handle, ovPtrs[slot], out xfer, true))
                        totalBytes += xfer;
                    active[slot] = false;
                    inFlight--;

                    // Bơm ngay block 1 MiB tiếp theo vào slot vừa trống để luôn giữ đủ Q8
                    while (dispatch(slot)) { }
                }

                if (isWrite) FlushFileBuffers(handle);
                sw.Stop();
                return Math.Round((totalBytes / 1048576.0) / Math.Max(0.005, sw.Elapsed.TotalSeconds), 1);
            }
            finally
            {
                for (int i = 0; i < qd; i++)
                {
                    if (events[i] != IntPtr.Zero) CloseHandle(events[i]);
                    if (ovPtrs[i] != IntPtr.Zero) Marshal.FreeHGlobal(ovPtrs[i]);
                }
            }
        }

        public static DiskBenchResult RunLiveDiskBenchmark(string driveLetter)
        {
            string letter = (driveLetter ?? "C").Trim(':', ' ', '\\', '/').ToUpperInvariant();
            if (letter.Length > 1) letter = letter.Substring(0, 1);
            string root = letter + @":\";

            var res = new DiskBenchResult { DriveLetter = letter + ":" };
            if (!Directory.Exists(root))
            {
                res.Ok = false;
                res.Message = "Ổ đĩa " + letter + ": không tồn tại hoặc chưa gắn ký tự phân vùng.";
                return res;
            }

            var di = new DriveInfo(root);
            if (di.AvailableFreeSpace < 350L * 1048576L)
            {
                res.Ok = false;
                res.Message = "Ổ " + letter + ": cần còn trống ít nhất 350 MB để tạo tệp đo tốc độ tạm thời.";
                return res;
            }

            string benchDir = Path.Combine(root, "LapDoctor_TempBench");
            try
            {
                Directory.CreateDirectory(benchDir);
            }
            catch
            {
                benchDir = Path.Combine(Path.GetTempPath(), "LapDoctor_TempBench");
                if (!benchDir.StartsWith(letter + ":", StringComparison.OrdinalIgnoreCase))
                {
                    res.Ok = false;
                    res.Message = "Cần chạy quyền Admin để ghi tệp đo tốc độ trực tiếp lên ổ " + letter + ":";
                    return res;
                }
                Directory.CreateDirectory(benchDir);
            }

            string testFile = Path.Combine(benchDir, "bench_" + Guid.NewGuid().ToString("N") + ".tmp");
            const int blockSize = 1 * 1024 * 1024; // 1 MiB — đúng chuẩn SEQ1M của CrystalDiskMark
            const int qd = 8;                      // Queue Depth 8 (Q8T1) để đạt tốc độ tối đa của SSD NVMe
            int seqBlocks = di.AvailableFreeSpace > 1600L * 1048576L ? 1024
                : (di.AvailableFreeSpace > 800L * 1048576L ? 512 : 256); // 1 GiB đúng chuẩn mặc định CrystalDiskMark
            long totalFileBytes = (long)seqBlocks * blockSize;

            // Cấp phát 8 bộ đệm 1 MiB căn chỉnh 4K (bắt buộc cho FILE_FLAG_NO_BUFFERING)
            IntPtr[] rawAllocs = new IntPtr[qd];
            IntPtr[] alignedBufs = new IntPtr[qd];
            for (int i = 0; i < qd; i++)
            {
                rawAllocs[i] = Marshal.AllocHGlobal(blockSize + 4096);
                long addr = rawAllocs[i].ToInt64();
                alignedBufs[i] = new IntPtr((addr + 4095L) & ~4095L);
            }
            IntPtr alignedBuf = alignedBufs[0];

            try
            {
                // Nạp dữ liệu ngẫu nhiên không nén được (tránh controller SSD ăn gian nén toàn số 0)
                byte[] seedArr = new byte[65536];
                uint rng = 0xA55AA55Au;
                for (int i = 0; i < seedArr.Length; i++)
                {
                    rng ^= rng << 13; rng ^= rng >> 17; rng ^= rng << 5;
                    seedArr[i] = (byte)(rng & 0xFF);
                }
                for (int q = 0; q < qd; q++)
                {
                    for (int off = 0; off < blockSize; off += seedArr.Length)
                        Marshal.Copy(seedArr, 0, IntPtr.Add(alignedBufs[q], off), seedArr.Length);
                }

                // 0. Cấp phát trước dung lượng tệp (Pre-allocate) để không tính thời gian mở rộng NTFS vào tốc độ ghi
                using (var hPre = CreateFile(testFile, 0xC0000000u, 0, IntPtr.Zero, 2 /*CREATE_ALWAYS*/, FILE_FLAG_NO_BUFFERING, IntPtr.Zero))
                {
                    if (hPre.IsInvalid)
                        throw new IOException("Không thể tạo tệp đo trực tiếp (mã lỗi " + Marshal.GetLastWin32Error() + ").");
                    long outPos;
                    SetFilePointerEx(hPre, totalFileBytes, out outPos, 0);
                    SetEndOfFile(hPre);
                }

                // 1. SEQ1M Q8T1 Write (2 lượt, lấy đỉnh cao nhất giống CrystalDiskMark)
                using (var hWrite = CreateFile(testFile, 0xC0000000u, 0, IntPtr.Zero, 3 /*OPEN_EXISTING*/, FILE_FLAG_NO_BUFFERING | FILE_FLAG_OVERLAPPED, IntPtr.Zero))
                {
                    if (hWrite.IsInvalid)
                        throw new IOException("Không thể mở tệp đo ghi Q8T1 (mã lỗi " + Marshal.GetLastWin32Error() + ").");

                    double w1 = RunSeq1MQ8T1Pass(hWrite, alignedBufs, blockSize, seqBlocks, true);
                    double w2 = w1 > 220 ? RunSeq1MQ8T1Pass(hWrite, alignedBufs, blockSize, seqBlocks, true) : w1;
                    res.SeqWriteMBs = Math.Max(w1, w2);
                }

                // 2. SEQ1M Q8T1 Read (2 lượt, NO_BUFFERING bỏ qua hoàn toàn RAM cache Windows)
                using (var hRead = CreateFile(testFile, 0x80000000u, 1, IntPtr.Zero, 3 /*OPEN_EXISTING*/, FILE_FLAG_NO_BUFFERING | FILE_FLAG_OVERLAPPED, IntPtr.Zero))
                {
                    if (!hRead.IsInvalid)
                    {
                        double r1 = RunSeq1MQ8T1Pass(hRead, alignedBufs, blockSize, seqBlocks, false);
                        double r2 = r1 > 220 ? RunSeq1MQ8T1Pass(hRead, alignedBufs, blockSize, seqBlocks, false) : r1;
                        res.SeqReadMBs = Math.Max(r1, r2);
                    }
                }

                // 3. RND4K Q1T1 Read & Write (Direct I/O, giới hạn 0.8s để HDD không bị treo)
                using (var hRnd = CreateFile(testFile, 0xC0000000u, 0, IntPtr.Zero, 3 /*OPEN_EXISTING*/, FILE_FLAG_NO_BUFFERING, IntPtr.Zero))
                {
                    if (!hRnd.IsInvalid)
                    {
                        int maxPages = (int)(totalFileBytes / 4096L);
                        var sw4w = Stopwatch.StartNew();
                        int ops4w = 0;
                        uint posRng = 0x13579BDFu;
                        while (ops4w < 1200 && sw4w.ElapsedMilliseconds < 800)
                        {
                            posRng ^= posRng << 13; posRng ^= posRng >> 17; posRng ^= posRng << 5;
                            long pageOffset = (long)(posRng % (uint)maxPages) * 4096L;
                            long newPos;
                            SetFilePointerEx(hRnd, pageOffset, out newPos, 0);
                            uint wr4;
                            if (!WriteFile(hRnd, alignedBuf, 4096, out wr4, IntPtr.Zero) || wr4 == 0) break;
                            ops4w++;
                        }
                        sw4w.Stop();
                        double sec4w = Math.Max(0.005, sw4w.Elapsed.TotalSeconds);
                        res.Rand4KWriteIops = (int)Math.Round(ops4w / sec4w);
                        res.Rand4KWriteMBs = Math.Round((ops4w * 4096.0 / 1048576.0) / sec4w, 2);

                        var sw4r = Stopwatch.StartNew();
                        int ops4r = 0;
                        posRng = 0x2468ACE1u;
                        while (ops4r < 1600 && sw4r.ElapsedMilliseconds < 800)
                        {
                            posRng ^= posRng << 13; posRng ^= posRng >> 17; posRng ^= posRng << 5;
                            long pageOffset = (long)(posRng % (uint)maxPages) * 4096L;
                            long newPos;
                            SetFilePointerEx(hRnd, pageOffset, out newPos, 0);
                            uint rd4;
                            if (!ReadFile(hRnd, alignedBuf, 4096, out rd4, IntPtr.Zero) || rd4 == 0) break;
                            ops4r++;
                        }
                        sw4r.Stop();
                        double sec4r = Math.Max(0.005, sw4r.Elapsed.TotalSeconds);
                        res.Rand4KReadIops = (int)Math.Round(ops4r / sec4r);
                        res.Rand4KReadMBs = Math.Round((ops4r * 4096.0 / 1048576.0) / sec4r, 2);
                    }
                }

                res.Ok = true;
                res.TestedAt = DateTime.Now.ToString("HH:mm:ss");
                res.Message = string.Format("SEQ1M Q8T1 ổ {0} — Đọc {1:0.0} MB/s · Ghi {2:0.0} MB/s",
                    res.DriveLetter, res.SeqReadMBs, res.SeqWriteMBs);
            }
            catch (Exception ex)
            {
                res.Ok = false;
                res.Message = "Lỗi đo tốc độ ổ " + letter + ": " + ex.Message;
            }
            finally
            {
                for (int i = 0; i < qd; i++)
                {
                    if (rawAllocs[i] != IntPtr.Zero) Marshal.FreeHGlobal(rawAllocs[i]);
                }
                try { if (File.Exists(testFile)) File.Delete(testFile); } catch { }
                try { if (Directory.Exists(benchDir) && Directory.GetFileSystemEntries(benchDir).Length == 0) Directory.Delete(benchDir); } catch { }
            }

            return res;
        }
    }
}
