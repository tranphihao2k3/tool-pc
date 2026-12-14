// DiskHealthEngine.cs - Bo doc SMART cap thap (NVMe + ATA/SATA/M.2 SATA + USB/SCSI SAT + fallback smartctl)
// va tinh Health % theo huong HD Sentinel (tich hop tu bo ma nguon da xet duyet trong idea/, tuong thich .NET Framework 4.x / C# 5).
using System;
using System.Collections;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Web.Script.Serialization;
using Microsoft.Win32.SafeHandles;

namespace DiskHealthLib
{
    internal static class MathCompat
    {
        public static double Clamp(double v, double lo, double hi)
        {
            if (v < lo) return lo;
            if (v > hi) return hi;
            return v;
        }

        public static bool IsFinite(double v)
        {
            return !double.IsNaN(v) && !double.IsInfinity(v);
        }
    }

    internal static class Native
    {
        public const uint GENERIC_READ = 0x80000000;
        public const uint GENERIC_WRITE = 0x40000000;
        public const uint FILE_SHARE_READ = 1;
        public const uint FILE_SHARE_WRITE = 2;
        public const uint OPEN_EXISTING = 3;

        public const uint IOCTL_STORAGE_QUERY_PROPERTY = 0x002D1400;
        public const uint IOCTL_ATA_PASS_THROUGH = 0x0004D02C;
        public const uint IOCTL_SCSI_MINIPORT = 0x0004D008;
        public const uint IOCTL_SCSI_GET_ADDRESS = 0x00041018;
        public const uint IOCTL_DISK_GET_LENGTH_INFO = 0x0007405C;
        public const uint SMART_RCV_DRIVE_DATA = 0x0007C088;

        [ThreadStatic]
        public static string LastError;

        [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        public static extern SafeFileHandle CreateFile(
            string name, uint access, uint share, IntPtr sa,
            uint disp, uint flags, IntPtr tmpl);

        [DllImport("kernel32.dll", SetLastError = true)]
        public static extern bool DeviceIoControl(
            SafeFileHandle h, uint code, byte[] inBuf, int inSize,
            byte[] outBuf, int outSize, out int returned, IntPtr ovl);

        public static void Note(string op, string extra = null)
        {
            int e = Marshal.GetLastWin32Error();
            LastError = extra != null
                ? (op + ": " + extra)
                : string.Format("{0}: Win32 {1} ({2})", op, e, Describe(e));
        }

        public static string Describe(int e)
        {
            switch (e)
            {
                case 5: return "bị từ chối - cần chạy quyền Administrator";
                case 1: return "driver không hỗ trợ lệnh này";
                case 50: return "không hỗ trợ";
                case 87: return "tham số/buffer sai";
                case 2:
                case 3: return "không tìm thấy thiết bị";
                case 21: return "thiết bị chưa sẵn sàng";
                case 31: return "thiết bị lỗi";
                default: return "lỗi khác";
            }
        }

        public static SafeFileHandle OpenDrive(int index, bool rw)
        {
            SafeFileHandle h = CreateFile(
                @"\\.\PhysicalDrive" + index,
                rw ? (GENERIC_READ | GENERIC_WRITE) : 0u,
                FILE_SHARE_READ | FILE_SHARE_WRITE,
                IntPtr.Zero, OPEN_EXISTING, 0, IntPtr.Zero);
            if (h.IsInvalid)
                Note(string.Format("CreateFile PhysicalDrive{0} ({1})", index, rw ? "RW" : "query"));
            return h;
        }

        public static SafeFileHandle OpenDriveReadOnly(int index)
        {
            return CreateFile(
                @"\\.\PhysicalDrive" + index,
                GENERIC_READ,
                FILE_SHARE_READ | FILE_SHARE_WRITE,
                IntPtr.Zero, OPEN_EXISTING, 0, IntPtr.Zero);
        }
    }

    // ===================== NVMe =====================
    public class NvmeLog
    {
        public byte CriticalWarning;
        public double? TempC;                                  // null khi cam bien tra gia tri khong hop le
        public int AvailableSpare, SpareThreshold, PercentUsed;
        public BigInteger DataUnitsRead, DataUnitsWritten;     // don vi 512*1000 byte
        public BigInteger HostReadCommands, HostWriteCommands, ControllerBusyTime;
        public BigInteger PowerCycles, PowerOnHours, UnsafeShutdowns, MediaErrors, ErrorLogEntries;

        // Mo rong Log Page 02h (byte 192..231) phuc vu bang SMART chi tiet & canh bao giam xung nhiet
        public uint WarningTempMinutes, CriticalTempMinutes;
        public double?[] TempSensorsC = new double?[8];
        public uint ThermalT1Count, ThermalT2Count;
        public uint ThermalT1Seconds, ThermalT2Seconds;

        public double TbWritten { get { return UnitsToTb(DataUnitsWritten); } }
        public double TbRead { get { return UnitsToTb(DataUnitsRead); } }

        private static double UnitsToTb(BigInteger units)
        {
            if (units <= 0) return 0;
            double v = (double)units * 512000.0 / 1e12;
            return MathCompat.IsFinite(v) ? v : 0;
        }
    }

    public static class NvmeSmart
    {
        private const int QueryHdr = 8;          // STORAGE_PROPERTY_QUERY (PropertyId + QueryType)
        private const int ProtoSize = 40;        // STORAGE_PROTOCOL_SPECIFIC_DATA (Win10 SDK)
        private const int LogLen = 512;

        public static bool IsValid(NvmeLog l)
        {
            if (l == null) return false;
            // Theo dac ta NVMe 5.14.1.2: AvailableSpare va SpareThreshold nam trong 0..100%.
            // Gia tri > 100 (vd 255 / 0xFF tu buffer CSMI RAID bi loi) la du lieu rac, khong duoc tinh 0% health!
            if (l.AvailableSpare < 0 || l.AvailableSpare > 100) return false;
            if (l.SpareThreshold < 0 || l.SpareThreshold > 100) return false;
            bool allCountersZero = l.PowerOnHours == 0 && l.PowerCycles == 0
                                && l.DataUnitsRead == 0 && l.DataUnitsWritten == 0;
            if (allCountersZero && l.AvailableSpare == 0 && (l.PercentUsed == 0 || l.PercentUsed >= 200))
                return false;
            if (l.PercentUsed >= 255 && l.AvailableSpare == 0 && l.PowerOnHours == 0)
                return false;
            return true;
        }

        public static NvmeLog Read(int driveIndex)
        {
            // Thu RW truoc (mot so driver NVMe / Intel VMD yeu cau RW), neu khong doc duoc thu tiep query-only
            using (SafeFileHandle hRw = Native.OpenDrive(driveIndex, true))
            {
                if (!hRw.IsInvalid)
                {
                    NvmeLog r = Read(hRw);
                    if (r != null) return r;
                }
            }
            using (SafeFileHandle hRo = Native.OpenDrive(driveIndex, false))
            {
                return hRo.IsInvalid ? null : Read(hRo);
            }
        }

        private static void W32(byte[] buf, int off, uint v)
        {
            BitConverter.GetBytes(v).CopyTo(buf, off);
        }

        private static bool HasNonZero(byte[] d, int offset, int count)
        {
            if (d == null || offset < 0 || offset + count > d.Length) return false;
            for (int i = 0; i < count; i++)
                if (d[offset + i] != 0) return true;
            return false;
        }

        public static NvmeLog Read(SafeFileHandle h)
        {
            // 1. StorageAdapterProtocolSpecificProperty (49) - chuan stornvme.sys
            // 2. StorageDeviceProtocolSpecificProperty  (50) - chuan Intel VMD (iaStorVD.sys) & driver hang thu ba
            // Thu ca SubValue = 0 va SubValue = 0xFFFFFFFF (NVME_NAMESPACE_ALL), voi buffer 512B va 4096B (page-aligned)
            uint[] propIds = new uint[] { 49, 50 };
            uint[] subVals = new uint[] { 0, 0xFFFFFFFFu };
            int[] bufLens = new int[] { 512, 4096 };
            foreach (uint propId in propIds)
            {
                foreach (uint subVal in subVals)
                {
                    foreach (int reqLen in bufLens)
                    {
                        NvmeLog log = QueryProtocolLog(h, propId, subVal, reqLen);
                        if (IsValid(log))
                        {
                            Native.LastError = null;
                            return log;
                        }
                    }
                }
            }

            byte portNum = 0, pathId = 0, targetId = 0, lun = 0;
            bool hasScsiAddr = TryGetScsiAddress(h, out portNum, out pathId, out targetId, out lun);

            // 3. Intel RST NVMe Miniport Passthrough ("IntelNvm", ControlCode = 0xF0002808)
            NvmeLog intelRst = ReadIntelRstNvmeMiniport(h, pathId, targetId, lun);
            if (IsValid(intelRst))
            {
                Native.LastError = null;
                return intelRst;
            }

            // 4. Intel VMD / VROC NVMe RAID Miniport Passthrough ("NvmeRAID", ControlCode = 0xE0002000)
            if (hasScsiAddr)
            {
                NvmeLog intelVroc = ReadIntelVrocNvmeMiniport(h, pathId, targetId, lun);
                if (IsValid(intelVroc))
                {
                    Native.LastError = null;
                    return intelVroc;
                }
            }

            // 5. Fallback qua handle \\.\Scsi{PortNumber}: (mot so ban driver Intel RST/VMD chi nhan IOCTL_SCSI_MINIPORT tren ScsiPort)
            if (hasScsiAddr)
            {
                try
                {
                    using (SafeFileHandle hScsi = Native.CreateFile(
                        @"\\.\Scsi" + portNum + ":",
                        Native.GENERIC_READ | Native.GENERIC_WRITE,
                        Native.FILE_SHARE_READ | Native.FILE_SHARE_WRITE,
                        IntPtr.Zero, Native.OPEN_EXISTING, 0, IntPtr.Zero))
                    {
                        if (!hScsi.IsInvalid)
                        {
                            NvmeLog scsiRst = ReadIntelRstNvmeMiniport(hScsi, pathId, targetId, lun);
                            if (IsValid(scsiRst)) { Native.LastError = null; return scsiRst; }

                            NvmeLog scsiVroc = ReadIntelVrocNvmeMiniport(hScsi, pathId, targetId, lun);
                            if (IsValid(scsiVroc)) { Native.LastError = null; return scsiVroc; }
                        }
                    }
                }
                catch { }
            }

            // 6. Generic NVMe Miniport Passthrough ("NvmeMini", ControlCode = 0xE0002000)
            NvmeLog miniLog = ReadNvmeMiniport(h);
            if (IsValid(miniLog))
            {
                Native.LastError = null;
                return miniLog;
            }

            return null;
        }

        private static bool TryGetScsiAddress(SafeFileHandle h, out byte portNum, out byte pathId, out byte targetId, out byte lun)
        {
            portNum = pathId = targetId = lun = 0;
            try
            {
                byte[] addrBuf = new byte[8];
                int addrRet;
                if (Native.DeviceIoControl(h, Native.IOCTL_SCSI_GET_ADDRESS, null, 0, addrBuf, addrBuf.Length, out addrRet, IntPtr.Zero) && addrRet >= 8)
                {
                    portNum = addrBuf[4];
                    pathId = addrBuf[5];
                    targetId = addrBuf[6];
                    lun = addrBuf[7];
                    return true;
                }
            }
            catch { }
            return false;
        }

        private static NvmeLog QueryProtocolLog(SafeFileHandle h, uint propertyId, uint subValue, int reqLen)
        {
            byte[] inBuf = new byte[QueryHdr + ProtoSize + reqLen];
            byte[] outBuf = new byte[inBuf.Length];

            W32(inBuf, 0, propertyId);         // 49 = StorageAdapterProtocolSpecificProperty, 50 = StorageDeviceProtocolSpecificProperty
            W32(inBuf, 4, 0);                  // PropertyStandardQuery
            int p = QueryHdr;
            W32(inBuf, p + 0, 3);              // ProtocolTypeNvme
            W32(inBuf, p + 4, 2);              // NVMeDataTypeLogPage
            W32(inBuf, p + 8, 2);              // ProtocolDataRequestValue = log page 02h (SMART/Health)
            W32(inBuf, p + 12, subValue);      // SubValue (0 or 0xFFFFFFFF)
            W32(inBuf, p + 16, ProtoSize);     // ProtocolDataOffset
            W32(inBuf, p + 20, (uint)reqLen);  // ProtocolDataLength

            int ret;
            if (!Native.DeviceIoControl(h, Native.IOCTL_STORAGE_QUERY_PROPERTY, inBuf, inBuf.Length,
                    outBuf, outBuf.Length, out ret, IntPtr.Zero))
            {
                Native.Note("NVMe SMART (IOCTL_STORAGE_QUERY_PROPERTY)");
                return null;
            }

            // Output: STORAGE_PROTOCOL_DATA_DESCRIPTOR (8 byte) + PROTOCOL_SPECIFIC_DATA + du lieu
            uint dataOff = BitConverter.ToUInt32(outBuf, 8 + 16);
            uint dataLen = BitConverter.ToUInt32(outBuf, 8 + 20);
            int start = 8 + (int)dataOff;
            if (dataOff > (uint)outBuf.Length || start < 8 || start + LogLen > outBuf.Length
                || (dataLen > 0 && dataLen < LogLen) || (ret > 0 && start + LogLen > ret))
            {
                Native.Note("NVMe SMART", string.Format("Offset/Length bất thường (off={0}, len={1}, ret={2})", dataOff, dataLen, ret));
                return null;
            }
            if (!HasNonZero(outBuf, start, LogLen)) return null;

            byte[] d = new byte[LogLen];
            Array.Copy(outBuf, start, d, 0, LogLen);
            return Parse(d);
        }

        private static NvmeLog ReadIntelRstNvmeMiniport(SafeFileHandle h, byte pathId, byte targetId, byte lun)
        {
            try
            {
                // SRB_IO_CONTROL (28B) + INTEL_NVME_PAYLOAD (136B) + DataBuffer (4096B) = 4260B
                const int srbLen = 28;
                const int payloadLen = 136;
                const int dataLen = 4096;
                byte[] buf = new byte[srbLen + payloadLen + dataLen];

                W32(buf, 0, srbLen);                                       // HeaderLength = 28
                Encoding.ASCII.GetBytes("IntelNvm").CopyTo(buf, 4);        // Signature = "IntelNvm"
                W32(buf, 12, 10);                                          // Timeout (s)
                W32(buf, 16, 0xF0002808u);                                 // IOCTL_INTEL_NVME_PASS_THROUGH
                W32(buf, 20, 0);                                           // ReturnCode
                W32(buf, 24, (uint)(payloadLen + dataLen));                // Length = sizeof(struct) - sizeof(SRB)

                buf[28] = 1;                                               // Payload.Version = 1
                buf[29] = pathId;                                          // Payload.PathId
                buf[30] = 0;                                               // Payload.TargetID (Intel RST convention)
                buf[31] = 0;                                               // Payload.Lun
                W32(buf, 32 + 0, 0x02u);                                   // CDW0: Opcode 0x02 (Get Log Page)
                W32(buf, 32 + 4, 0xFFFFFFFFu);                             // NSID = NVME_NAMESPACE_ALL
                W32(buf, 32 + 40, ((512u / 4u - 1u) << 16) | 0x02u);       // CDW10: NUMD=127, LID=02h
                W32(buf, 28 + 84, 0);                                      // QueueId = 0 (Admin)
                W32(buf, 28 + 88, (uint)(srbLen + payloadLen));            // ParamBufLen = 164 (SRB + Payload)
                W32(buf, 28 + 92, dataLen);                                // ReturnBufferLen = 4096

                int ret;
                if (!Native.DeviceIoControl(h, Native.IOCTL_SCSI_MINIPORT, buf, buf.Length, buf, buf.Length, out ret, IntPtr.Zero))
                    return null;
                if (!HasNonZero(buf, srbLen + payloadLen, LogLen))
                    return null;

                byte[] d = new byte[LogLen];
                Array.Copy(buf, srbLen + payloadLen, d, 0, LogLen);
                return Parse(d);
            }
            catch { return null; }
        }

        private static NvmeLog ReadIntelVrocNvmeMiniport(SafeFileHandle h, byte pathId, byte targetId, byte lun)
        {
            try
            {
                // Intel VMD / VROC ("NvmeRAID"): NVME_PASS_THROUGH_IOCTL (152B header + 4096B DataBuffer = 4248B)
                const int srbLen = 28;
                const int hdrLen = 152;
                const int dataLen = 4096;
                int totalLen = hdrLen + dataLen;
                byte[] buf = new byte[totalLen];

                uint vmdAddr = 0x86000000u + ((uint)pathId << 16) + ((uint)targetId << 8) + lun;

                W32(buf, 0, srbLen);                                       // HeaderLength = 28
                Encoding.ASCII.GetBytes("NvmeRAID").CopyTo(buf, 4);        // Signature = "NvmeRAID"
                W32(buf, 12, 40);                                          // Timeout = 40s
                W32(buf, 16, 0xE0002000u);                                 // NVME_PASS_THROUGH_SRB_IO_CODE
                W32(buf, 20, vmdAddr);                                     // ReturnCode = VMD bus/target/lun tag
                W32(buf, 24, (uint)(totalLen - srbLen));                   // Length = sizeof(struct) - sizeof(SRB)

                W32(buf, 52 + 0, 0x02u);                                   // NVMeCmd[0]: Opcode 0x02 (Get Log Page)
                W32(buf, 52 + 4, 0xFFFFFFFFu);                             // NVMeCmd[1]: NSID = -1
                W32(buf, 52 + 40, ((512u / 4u - 1u) << 16) | 0x02u);       // NVMeCmd[10]: NUMD=127, LID=02h
                W32(buf, 132, 2);                                          // Direction = NVME_FROM_DEV_TO_HOST
                W32(buf, 136, 0);                                          // QueueId = 0
                W32(buf, 140, dataLen);                                    // DataBufferLen = 4096
                W32(buf, 144, 0);                                          // MetaDataLen = 0
                W32(buf, 148, (uint)totalLen);                             // ReturnBufferLen = sizeof(NVME_PASS_THROUGH_IOCTL) = 4248
                buf[hdrLen] = 1;                                           // DataBuffer[0] = 1 (required by Intel VROC/VMD)

                int ret;
                if (!Native.DeviceIoControl(h, Native.IOCTL_SCSI_MINIPORT, buf, buf.Length, buf, buf.Length, out ret, IntPtr.Zero))
                    return null;
                // Kiem tra co du lieu khac ngoai byte DataBuffer[0]=1 ban dau
                if (!HasNonZero(buf, hdrLen + 1, LogLen - 1))
                    return null;

                byte[] d = new byte[LogLen];
                Array.Copy(buf, hdrLen, d, 0, LogLen);
                return Parse(d);
            }
            catch { return null; }
        }

        private static NvmeLog ReadNvmeMiniport(SafeFileHandle h)
        {
            try
            {
                // SRB_IO_CONTROL (28B) + VendorSpecific (24B) + NVMeCmd (64B) + CplEntry (16B) + Dir/Q/Lens (20B) = 152B + DataBuffer (4096B)
                const int srbLen = 28;
                const int hdrLen = 152;
                const int dataLen = 4096;
                int totalLen = hdrLen + dataLen;
                byte[] buf = new byte[totalLen];

                W32(buf, 0, srbLen);
                Encoding.ASCII.GetBytes("NvmeMini").CopyTo(buf, 4);
                W32(buf, 12, 40);
                W32(buf, 16, 0xE0002000u);                                 // NVME_PASS_THROUGH_SRB_IO_CODE
                W32(buf, 20, 0);
                W32(buf, 24, (uint)(totalLen - srbLen));

                W32(buf, 52 + 0, 0x02u);                                   // CDW0: Opcode 0x02 (Get Log Page)
                W32(buf, 52 + 4, 0xFFFFFFFFu);                             // NSID
                W32(buf, 52 + 40, ((512u / 4u - 1u) << 16) | 0x02u);       // CDW10: NUMD=127, LID=02h
                W32(buf, 132, 2);                                          // Direction = NVME_FROM_DEV_TO_HOST
                W32(buf, 136, 0);                                          // QueueId = 0
                W32(buf, 140, dataLen);                                    // DataBufferLen = 4096
                W32(buf, 144, 0);                                          // MetaDataLen = 0
                W32(buf, 148, (uint)totalLen);                             // ReturnBufferLen = sizeof(NVME_PASS_THROUGH_IOCTL) = 4248

                int ret;
                if (!Native.DeviceIoControl(h, Native.IOCTL_SCSI_MINIPORT, buf, buf.Length, buf, buf.Length, out ret, IntPtr.Zero))
                    return null;
                if (!HasNonZero(buf, hdrLen, LogLen))
                    return null;

                byte[] d = new byte[LogLen];
                Array.Copy(buf, hdrLen, d, 0, LogLen);
                return Parse(d);
            }
            catch { return null; }
        }

        private static BigInteger U128(byte[] d, int off)
        {
            // Mang 17 byte voi byte cuoi = 0 dam bao BigInteger(byte[]) hieu la so nguyen duong 128-bit little-endian
            byte[] tmp = new byte[17];
            if (d != null && off >= 0 && off + 16 <= d.Length)
                Buffer.BlockCopy(d, off, tmp, 0, 16);
            return new BigInteger(tmp);
        }

        public static NvmeLog Parse(byte[] d)
        {
            if (d == null || d.Length < 192) return null;
            int kelvin = d[1] | (d[2] << 8);
            NvmeLog log = new NvmeLog
            {
                CriticalWarning = d[0],
                TempC = (kelvin >= 200 && kelvin <= 450) ? (double?)Math.Round(kelvin - 273.15, 1) : null,
                AvailableSpare = d[3],
                SpareThreshold = d[4],
                PercentUsed = d[5],                 // co the > 100
                DataUnitsRead = U128(d, 32),
                DataUnitsWritten = U128(d, 48),
                HostReadCommands = U128(d, 64),
                HostWriteCommands = U128(d, 80),
                ControllerBusyTime = U128(d, 96),
                PowerCycles = U128(d, 112),
                PowerOnHours = U128(d, 128),
                UnsafeShutdowns = U128(d, 144),
                MediaErrors = U128(d, 160),
                ErrorLogEntries = U128(d, 176),
            };

            if (d.Length >= 232)
            {
                log.WarningTempMinutes = BitConverter.ToUInt32(d, 192);
                log.CriticalTempMinutes = BitConverter.ToUInt32(d, 196);
                for (int s = 0; s < 8; s++)
                {
                    int sk = d[200 + s * 2] | (d[200 + s * 2 + 1] << 8);
                    log.TempSensorsC[s] = (sk >= 200 && sk <= 450) ? (double?)Math.Round(sk - 273.15, 1) : null;
                }
                log.ThermalT1Count = BitConverter.ToUInt32(d, 216);
                log.ThermalT2Count = BitConverter.ToUInt32(d, 220);
                log.ThermalT1Seconds = BitConverter.ToUInt32(d, 224);
                log.ThermalT2Seconds = BitConverter.ToUInt32(d, 228);
            }
            return log;
        }
    }

    // ===================== SATA (HDD / SATA SSD / M.2 SATA) =====================
    public class AtaAttr
    {
        public byte Id, Current, Worst, Threshold;
        public ushort Flags;
        public byte[] Raw = new byte[6];

        public long Raw48
        {
            get
            {
                long v = 0;
                for (int i = 5; i >= 0; i--) v = (v << 8) | Raw[i];
                return v;
            }
        }

        public long Raw32
        {
            get { return (long)Raw[0] | ((long)Raw[1] << 8) | ((long)Raw[2] << 16) | ((long)Raw[3] << 24); }
        }

        public long Raw16
        {
            get { return Raw[0] | (Raw[1] << 8); }
        }
    }

    public static class AtaSmart
    {
        public static List<AtaAttr> Read(int driveIndex)
        {
            using (SafeFileHandle h = Native.OpenDrive(driveIndex, true))
            {
                return h.IsInvalid ? null : Read(h, driveIndex);
            }
        }

        public static List<AtaAttr> Read(SafeFileHandle h, int driveIndex = 0)
        {
            byte[] vals = SmartCmd(h, 0xD0, driveIndex);   // READ DATA
            if (vals == null) return null;

            // READ THRESHOLDS (0xD1) la tuy chon (nhieu SSD bo ho tro) -> khong de ghi de LastError
            string prevErr = Native.LastError;
            byte[] thr = SmartCmd(h, 0xD1, driveIndex);
            Native.LastError = prevErr;

            return ParseAttrs(vals, thr);
        }

        internal static List<AtaAttr> ParseAttrs(byte[] vals, byte[] thr)
        {
            List<AtaAttr> list = new List<AtaAttr>();
            if (vals == null || vals.Length < 362) return list;

            HashSet<byte> seen = new HashSet<byte>();
            for (int i = 0; i < 30; i++)
            {
                int o = 2 + i * 12;
                byte id = vals[o];
                if (id == 0 || id == 0xFF || !seen.Add(id)) continue;
                AtaAttr a = new AtaAttr
                {
                    Id = id,
                    Flags = (ushort)(vals[o + 1] | (vals[o + 2] << 8)),
                    Current = vals[o + 3],
                    Worst = vals[o + 4],
                };
                Array.Copy(vals, o + 5, a.Raw, 0, 6);
                list.Add(a);
            }
            if (thr != null && thr.Length >= 362)
            {
                for (int i = 0; i < 30; i++)
                {
                    int o = 2 + i * 12;
                    byte id = thr[o];
                    if (id == 0 || id == 0xFF) continue;
                    AtaAttr a = list.FirstOrDefault(x => x.Id == id);
                    if (a != null) a.Threshold = thr[o + 1];
                }
            }
            return list;
        }

        private static byte[] SmartCmd(SafeFileHandle h, byte feature, int driveIndex)
        {
            return Ata(h, 0xB0, feature, 1, 0x4F, 0xC2, driveIndex);
        }

        /// <summary>
        /// ATA_PASS_THROUGH_EX: Length(0) AtaFlags(2) PathId(4) TargetId(5) Lun(6) Reserved(7)
        /// DataTransferLength(8) TimeOutValue(12) ReservedAsUlong(16) DataBufferOffset(20 x86 / 24 x64)
        /// PreviousTaskFile(8B) CurrentTaskFile(8B) => tong 40 byte (x86) / 48 byte (x64).
        /// </summary>
        internal static byte[] Ata(SafeFileHandle h, byte command, byte feature, byte lbaLow, byte lbaMid, byte lbaHigh, int driveIndex = 0)
        {
            int ptr = IntPtr.Size;
            int offBuf = ptr == 8 ? 24 : 20;
            int offPrev = offBuf + ptr;
            int offCur = offPrev + 8;
            int hdr = offCur + 8;
            byte[] buf = new byte[hdr + 512];

            BitConverter.GetBytes((ushort)hdr).CopyTo(buf, 0);        // Length
            BitConverter.GetBytes((ushort)0x02).CopyTo(buf, 2);       // ATA_FLAGS_DATA_IN
            BitConverter.GetBytes(512).CopyTo(buf, 8);                // DataTransferLength
            BitConverter.GetBytes(5).CopyTo(buf, 12);                 // TimeOutValue (s)
            if (ptr == 8) BitConverter.GetBytes((long)hdr).CopyTo(buf, offBuf);
            else BitConverter.GetBytes(hdr).CopyTo(buf, offBuf);      // DataBufferOffset

            buf[offCur + 0] = feature;
            buf[offCur + 1] = (byte)(command == 0xEC ? 0 : 1);        // sector count
            buf[offCur + 2] = lbaLow;
            buf[offCur + 3] = lbaMid;   // SMART: 0x4F
            buf[offCur + 4] = lbaHigh;  // SMART: 0xC2
            buf[offCur + 5] = 0xA0;     // device
            buf[offCur + 6] = command;  // SMART = 0xB0, IDENTIFY = 0xEC

            int ret;
            if (!Native.DeviceIoControl(h, Native.IOCTL_ATA_PASS_THROUGH, buf, buf.Length,
                    buf, buf.Length, out ret, IntPtr.Zero))
            {
                Native.Note(string.Format("ATA pass-through cmd 0x{0:X2}/feature 0x{1:X2}", command, feature));
                // Fallback sang SMART_RCV_DRIVE_DATA cho mot so driver AHCI/IDE cu tren Windows
                byte[] legacy = SmartRcvDriveDataFallback(h, command, feature, lbaLow, lbaMid, lbaHigh, driveIndex);
                if (legacy != null) return legacy;
                return null;
            }

            // Kiem tra Status tra ve (bit 0 = ERR, bit 5 = DF). Bo qua neu driver khong ghi de byte command.
            byte status = buf[offCur + 6];
            if (status != command && (status & 0x21) != 0)
            {
                Native.Note(string.Format("ATA cmd 0x{0:X2}", command),
                    string.Format("ổ báo lỗi, Status=0x{0:X2} (ERR/DF) - SMART có thể đang tắt", status));
                return null;
            }

            byte[] data = new byte[512];
            Array.Copy(buf, hdr, data, 0, 512);
            bool anyNonZero = false;
            for (int i = 0; i < 512; i++) { if (data[i] != 0) { anyNonZero = true; break; } }
            if (!anyNonZero)
            {
                byte[] legacy = SmartRcvDriveDataFallback(h, command, feature, lbaLow, lbaMid, lbaHigh, driveIndex);
                if (legacy != null) return legacy;
            }
            return data;
        }

        private static byte[] SmartRcvDriveDataFallback(SafeFileHandle h, byte command, byte feature, byte lbaLow, byte lbaMid, byte lbaHigh, int driveIndex)
        {
            if (command != 0xB0 && command != 0xEC) return null;
            string savedErr = Native.LastError;
            try
            {
                byte[] inBuf = new byte[32];
                byte[] outBuf = new byte[544];
                BitConverter.GetBytes(512).CopyTo(inBuf, 0);
                inBuf[4] = feature;
                inBuf[5] = 1;
                inBuf[6] = lbaLow == 0 ? (byte)1 : lbaLow;
                inBuf[7] = lbaMid;
                inBuf[8] = lbaHigh;
                inBuf[9] = 0xA0;
                inBuf[10] = command;
                inBuf[12] = (byte)(driveIndex & 0xFF);

                int ret;
                if (Native.DeviceIoControl(h, Native.SMART_RCV_DRIVE_DATA, inBuf, 32, outBuf, outBuf.Length, out ret, IntPtr.Zero) && ret >= 528)
                {
                    byte[] data = new byte[512];
                    Array.Copy(outBuf, 16, data, 0, 512);
                    Native.LastError = null;
                    return data;
                }
            }
            catch { }
            Native.LastError = savedErr;
            return null;
        }
    }

    // ===================== DriveDetector & SAT =====================
    public enum StorageBus
    {
        Unknown = 0, Scsi = 1, Atapi = 2, Ata = 3, Usb = 7, Raid = 8, Sas = 10,
        Sata = 11, Sd = 12, Mmc = 13, Virtual = 14, Nvme = 17
    }

    public enum DriveKind
    {
        Unknown, Hdd, SataSsd, M2Sata, SataUnknown, NvmeSsd, UsbBridge, ScsiHba, Raid, Virtual
    }

    public class PhysicalDriveInfo
    {
        public int Index;
        public string Model = "";
        public string Serial = "";
        public string Firmware = "";
        public StorageBus Bus;
        public bool? IsSsd;           // null = khong biet
        public int? FormFactorCode;   // ATA IDENTIFY word 168 (5 = < 1.8", thuong la M.2)
        public int RotationRpm;       // ATA IDENTIFY word 217 (>0 neu HDD bao RPM)
        public int SataCurGen;        // ATA IDENTIFY word 77 (1/2/3 => SATA I/II/III)
        public int SataMaxGen;        // ATA IDENTIFY word 76 (1/2/3 => SATA I/II/III)
        public long TotalBytes;
        public bool? TrimSupported;
        public bool Removable;
        public DriveKind Kind;

        public override string ToString()
        {
            return string.Format("#{0} {1} [{2}/{3}]", Index, Model, Bus, Kind);
        }
    }

    public static class DriveDetector
    {
        public static bool UsesSat(StorageBus b)
        {
            return b == StorageBus.Usb || b == StorageBus.Scsi || b == StorageBus.Sas;
        }

        public static List<PhysicalDriveInfo> Enumerate(int max = 64)
        {
            List<PhysicalDriveInfo> l = new List<PhysicalDriveInfo>();
            int misses = 0;
            for (int i = 0; i < max; i++)
            {
                PhysicalDriveInfo d = Probe(i);
                if (d != null) { l.Add(d); misses = 0; }
                else if (++misses >= 12 && l.Count > 0) break;
            }
            return l;
        }

        private static SafeFileHandle OpenBest(int index, out bool openedRw)
        {
            openedRw = true;
            SafeFileHandle h = Native.OpenDrive(index, true);
            if (!h.IsInvalid) return h;
            h.Dispose();

            openedRw = false;
            h = Native.OpenDrive(index, false);
            if (!h.IsInvalid) return h;
            h.Dispose();
            return null;
        }

        public static PhysicalDriveInfo Probe(int index)
        {
            bool openedRw;
            using (SafeFileHandle h = OpenBest(index, out openedRw))
            {
                if (h == null) return null;

                byte[] q = new byte[12];
                byte[] o = new byte[2048];
                int ret;
                if (!Native.DeviceIoControl(h, Native.IOCTL_STORAGE_QUERY_PROPERTY, q, q.Length, o, o.Length, out ret, IntPtr.Zero))
                {
                    Native.Note("StorageDeviceProperty PhysicalDrive" + index);
                    return null;
                }

                PhysicalDriveInfo d = new PhysicalDriveInfo
                {
                    Index = index,
                    Removable = o[10] != 0,
                    Bus = (StorageBus)BitConverter.ToInt32(o, 28),
                };
                string vendor = Ascii(o, BitConverter.ToInt32(o, 12));
                string product = Ascii(o, BitConverter.ToInt32(o, 16));
                d.Firmware = Ascii(o, BitConverter.ToInt32(o, 20));
                d.Serial = Ascii(o, BitConverter.ToInt32(o, 24));
                d.Model = (string.IsNullOrEmpty(vendor) || vendor.Equals("ATA", StringComparison.OrdinalIgnoreCase))
                    ? product : (vendor + " " + product).Trim();

                d.IsSsd = QuerySeekPenalty(h);
                d.TrimSupported = QueryTrimProperty(h);
                d.TotalBytes = QueryLengthBytes(h, index, openedRw);

                switch (d.Bus)
                {
                    case StorageBus.Nvme:
                        d.IsSsd = true;
                        d.Kind = DriveKind.NvmeSsd;
                        break;

                    case StorageBus.Sata:
                    case StorageBus.Ata:
                        if (openedRw)
                            ApplyIdentify(AtaSmart.Ata(h, 0xEC, 0, 0, 0, 0, index), d, false);
                        if (d.IsSsd.HasValue)
                            d.Kind = d.IsSsd.Value ? (d.FormFactorCode == 5 ? DriveKind.M2Sata : DriveKind.SataSsd) : DriveKind.Hdd;
                        else
                            d.Kind = DriveKind.SataUnknown;
                        break;

                    case StorageBus.Usb:
                    case StorageBus.Scsi:
                    case StorageBus.Sas:
                        if (openedRw)
                            ApplyIdentify(SatSmart.Cmd(h, index, 0xEC, 0, 0, 0, 0), d, true);
                        d.Kind = d.Bus == StorageBus.Usb ? DriveKind.UsbBridge : DriveKind.ScsiHba;
                        break;

                    case StorageBus.Raid:
                        d.Kind = DriveKind.Raid;
                        break;
                    case StorageBus.Virtual:
                        d.Kind = DriveKind.Virtual;
                        break;
                    default:
                        d.Kind = DriveKind.Unknown;
                        break;
                }
                return d;
            }
        }

        private static bool? QuerySeekPenalty(SafeFileHandle h)
        {
            byte[] q = new byte[12];
            BitConverter.GetBytes(7).CopyTo(q, 0);      // StorageDeviceSeekPenaltyProperty
            byte[] o = new byte[32];
            int ret;
            if (!Native.DeviceIoControl(h, Native.IOCTL_STORAGE_QUERY_PROPERTY, q, q.Length, o, o.Length, out ret, IntPtr.Zero))
                return null;
            return o[8] == 0;                           // IncursSeekPenalty == false => SSD
        }

        private static bool? QueryTrimProperty(SafeFileHandle h)
        {
            byte[] q = new byte[12];
            BitConverter.GetBytes(8).CopyTo(q, 0);      // StorageDeviceTrimProperty
            byte[] o = new byte[32];
            int ret;
            if (!Native.DeviceIoControl(h, Native.IOCTL_STORAGE_QUERY_PROPERTY, q, q.Length, o, o.Length, out ret, IntPtr.Zero) || ret < 9)
                return null;
            return o[8] != 0;                           // TrimEnabled != 0
        }

        private static long QueryLengthBytes(SafeFileHandle h, int index, bool hasReadAccess)
        {
            byte[] o = new byte[16];
            int ret;
            if (hasReadAccess && Native.DeviceIoControl(h, Native.IOCTL_DISK_GET_LENGTH_INFO, null, 0, o, o.Length, out ret, IntPtr.Zero) && ret >= 8)
                return BitConverter.ToInt64(o, 0);

            using (SafeFileHandle hRead = Native.OpenDriveReadOnly(index))
            {
                if (!hRead.IsInvalid && Native.DeviceIoControl(hRead, Native.IOCTL_DISK_GET_LENGTH_INFO, null, 0, o, o.Length, out ret, IntPtr.Zero) && ret >= 8)
                    return BitConverter.ToInt64(o, 0);
            }
            return 0;
        }

        private static void ApplyIdentify(byte[] id, PhysicalDriveInfo d, bool replaceNames)
        {
            if (id == null || id.Length < 512) return;
            int rpm = id[434] | (id[435] << 8);
            if (rpm == 1)
            {
                d.IsSsd = true;
                d.RotationRpm = 0;
            }
            else if (rpm >= 0x0401 && rpm <= 0xFFFE)
            {
                d.IsSsd = false;
                if (rpm >= 3600 && rpm <= 20000) d.RotationRpm = rpm;
            }
            d.FormFactorCode = (id[336] | (id[337] << 8)) & 0x0F;

            // ATA IDENTIFY Word 76 (SATA Max Gen) & Word 77 (SATA Current Negotiated Gen)
            int w76 = id[152] | (id[153] << 8);
            int w77 = id[154] | (id[155] << 8);
            if (w76 != 0 && w76 != 0xFFFF)
            {
                if ((w76 & 0x08) != 0) d.SataMaxGen = 3;
                else if ((w76 & 0x04) != 0) d.SataMaxGen = 2;
                else if ((w76 & 0x02) != 0) d.SataMaxGen = 1;

                int cur = (w77 >> 1) & 0x07;
                if (cur >= 1 && cur <= 3) d.SataCurGen = cur;
            }

            string model = IdStr(id, 27, 20);
            string sn = IdStr(id, 10, 10);
            string fw = IdStr(id, 23, 4);
            if (replaceNames)
            {
                if (model.Length > 0)
                {
                    d.Model = model;
                    if (sn.Length > 0) d.Serial = sn;
                    if (fw.Length > 0) d.Firmware = fw;
                }
            }
            else
            {
                if (string.IsNullOrEmpty(d.Model) && model.Length > 0) d.Model = model;
                if (string.IsNullOrEmpty(d.Serial) && sn.Length > 0) d.Serial = sn;
                if (string.IsNullOrEmpty(d.Firmware) && fw.Length > 0) d.Firmware = fw;
            }
        }

        private static string IdStr(byte[] id, int word, int words)
        {
            StringBuilder sb = new StringBuilder(words * 2);
            for (int i = 0; i < words; i++)
            {
                char hi = (char)id[(word + i) * 2 + 1];
                char lo = (char)id[(word + i) * 2];
                if (hi >= 0x20 && hi <= 0x7E) sb.Append(hi);
                if (lo >= 0x20 && lo <= 0x7E) sb.Append(lo);
            }
            return sb.ToString().Trim();
        }

        private static string Ascii(byte[] b, int off)
        {
            if (off <= 0 || off >= b.Length) return "";
            int e = off;
            while (e < b.Length && b[e] != 0) e++;
            return Encoding.ASCII.GetString(b, off, e - off).Trim();
        }
    }

    internal enum SatVariant { Sat12, Sat16, Sat12DevA0 }

    public static class SatSmart
    {
        private const uint IOCTL_SCSI_PASS_THROUGH = 0x0004D004;
        private static readonly SatVariant[] All = { SatVariant.Sat12, SatVariant.Sat16, SatVariant.Sat12DevA0 };
        private static readonly ConcurrentDictionary<int, SatVariant> Preferred = new ConcurrentDictionary<int, SatVariant>();

        private static int Align(int n, int a) { return (n + a - 1) / a * a; }

        public static List<AtaAttr> Read(int driveIndex)
        {
            using (SafeFileHandle h = Native.OpenDrive(driveIndex, true))
            {
                return h.IsInvalid ? null : Read(h, driveIndex);
            }
        }

        public static List<AtaAttr> Read(SafeFileHandle h, int driveIndex = -1)
        {
            byte[] vals = Cmd(h, driveIndex, 0xB0, 0xD0, 1, 0x4F, 0xC2);
            if (vals == null) return null;

            string prevErr = Native.LastError;
            byte[] thr = Cmd(h, driveIndex, 0xB0, 0xD1, 1, 0x4F, 0xC2);
            Native.LastError = prevErr;

            return AtaSmart.ParseAttrs(vals, thr);
        }

        internal static byte[] Cmd(SafeFileHandle h, int driveIndex, byte command, byte feature, byte lbaLow, byte lbaMid, byte lbaHigh)
        {
            SatVariant pref;
            SatVariant[] order = (driveIndex >= 0 && Preferred.TryGetValue(driveIndex, out pref))
                ? (new[] { pref }).Concat(All.Where(v => v != pref)).ToArray()
                : All;

            string lastErr = null;
            foreach (SatVariant v in order)
            {
                byte[] data = Send(h, v, command, feature, lbaLow, lbaMid, lbaHigh);
                if (data != null)
                {
                    if (driveIndex >= 0) Preferred[driveIndex] = v;
                    return data;
                }
                lastErr = Native.LastError;
            }
            Native.LastError = "SAT thất bại với mọi biến thể (SAT-12, SAT-16, SAT-12 dev=A0). Lỗi cuối: " + lastErr;
            return null;
        }

        private static byte[] Send(SafeFileHandle h, SatVariant v, byte command, byte feature, byte lbaLow, byte lbaMid, byte lbaHigh)
        {
            int ptr = IntPtr.Size;
            int offBuf = Align(20, ptr);               // 20 (x86) | 24 (x64)
            int offSense = offBuf + ptr;               // 24 (x86) | 32 (x64)
            int offCdb = offSense + 4;                 // 28 (x86) | 36 (x64)
            int size = Align(offCdb + 16, ptr);        // 44 (x86) | 56 (x64)
            const int dataLen = 512;
            const int senseLen = 32;
            byte[] buf = new byte[size + dataLen + senseLen];

            byte[] cdb = v == SatVariant.Sat16
                ? new byte[] { 0x85, 0x08, 0x0E, 0, feature, 0, 1, 0, lbaLow, 0, lbaMid, 0, lbaHigh, 0x00, command, 0 }
                : new byte[] { 0xA1, 0x08, 0x0E, feature, 1, lbaLow, lbaMid, lbaHigh,
                               (byte)(v == SatVariant.Sat12DevA0 ? 0xA0 : 0x00), command, 0, 0 };

            BitConverter.GetBytes((ushort)size).CopyTo(buf, 0);   // Length
            buf[6] = (byte)cdb.Length;                            // CdbLength
            buf[7] = senseLen;                                    // SenseInfoLength
            buf[8] = 1;                                           // SCSI_IOCTL_DATA_IN
            BitConverter.GetBytes(dataLen).CopyTo(buf, 12);       // DataTransferLength
            BitConverter.GetBytes(5).CopyTo(buf, 16);             // TimeOutValue (s)
            if (ptr == 8) BitConverter.GetBytes((long)size).CopyTo(buf, offBuf);
            else BitConverter.GetBytes(size).CopyTo(buf, offBuf);
            BitConverter.GetBytes(size + dataLen).CopyTo(buf, offSense);
            Array.Copy(cdb, 0, buf, offCdb, cdb.Length);

            int ret;
            if (!Native.DeviceIoControl(h, IOCTL_SCSI_PASS_THROUGH, buf, buf.Length, buf, buf.Length, out ret, IntPtr.Zero))
            {
                Native.Note("SCSI_PASS_THROUGH " + v);
                return null;
            }
            if (buf[2] != 0)
            {
                Native.Note("SAT " + v, string.Format("ScsiStatus=0x{0:X2}", buf[2]));
                return null;
            }
            byte[] data = new byte[dataLen];
            Array.Copy(buf, size, data, 0, dataLen);
            return data;
        }
    }

    // ===================== QuirkTable =====================
    public enum WearMode
    {
        NormalizedRemaining,   // normalized = % con lai (Samsung #177, Intel #233, Kingston #231...)
        NormalizedUsed,        // normalized = % da dung
        RawUsedPercent,        // raw = % da dung (Crucial/Micron #202)
        RawRemainingPercent,   // raw = % con lai
    }

    public class WearRule
    {
        public int AttrId { get; set; }
        public WearMode Mode { get; set; }
        public string Name { get; set; }
        public WearRule() { Name = ""; }
    }

    public class WriteRule
    {
        public int AttrId { get; set; }
        public double BytesPerUnit { get; set; }   // vd 512 (LBA), 1073741824 (GiB), 33554432 (32 MiB)
        public string Name { get; set; }
        public bool? Verified { get; set; }        // null => ke thua Quirk.Verified
        public WriteRule() { Name = ""; }
    }

    public class Quirk
    {
        public string Name { get; set; }
        public string ModelRegex { get; set; }
        public bool Verified { get; set; }
        public string Notes { get; set; }
        public List<WearRule> WearRules { get; set; }
        public WriteRule Written { get; set; }

        public Quirk()
        {
            Name = "";
            ModelRegex = "";
            Notes = "";
            WearRules = new List<WearRule>();
        }
    }

    public static class QuirkTable
    {
        private static volatile List<Quirk> _list = Seed();
        private static volatile bool _overridesChecked = false;
        private static readonly object _sync = new object();

        public static IReadOnlyList<Quirk> All { get { return _list; } }

        private static List<Quirk> Seed()
        {
            return new List<Quirk>
            {
                new Quirk
                {
                    Name = "Crucial / Micron SATA SSD",
                    ModelRegex = @"^(CT\d+(MX|BX)\d+|Crucial_CT|Micron_|MTFD)",
                    Verified = true,
                    Notes = "#202 raw = % lifetime USED. Written: #246 x 512B (can doi chieu them theo dong).",
                    WearRules = { new WearRule { AttrId = 202, Mode = WearMode.RawUsedPercent, Name = "Percentage Of The Rated Lifetime Used" } },
                    Written = new WriteRule { AttrId = 246, BytesPerUnit = 512, Name = "Total_LBAs_Written", Verified = false },
                },
                new Quirk
                {
                    Name = "Samsung SATA SSD",
                    ModelRegex = @"^(Samsung SSD|SAMSUNG MZ)",
                    Verified = true,
                    Notes = "#177 normalized = % P/E con lai; #241 = LBA 512B.",
                    WearRules = { new WearRule { AttrId = 177, Mode = WearMode.NormalizedRemaining, Name = "Wear Leveling Count" } },
                    Written = new WriteRule { AttrId = 241, BytesPerUnit = 512, Name = "Total_LBAs_Written", Verified = true },
                },
                new Quirk
                {
                    Name = "Intel SATA SSD",
                    ModelRegex = @"^INTEL SSD",
                    Verified = false,
                    Notes = "#233 Media Wearout Indicator, #232 Available Reserved Space; #241 = 32MiB.",
                    WearRules =
                    {
                        new WearRule { AttrId = 233, Mode = WearMode.NormalizedRemaining, Name = "Media Wearout Indicator" },
                        new WearRule { AttrId = 232, Mode = WearMode.NormalizedRemaining, Name = "Available Reserved Space" },
                    },
                    Written = new WriteRule { AttrId = 241, BytesPerUnit = 33554432, Name = "Host_Writes_32MiB", Verified = false },
                },
                new Quirk
                {
                    Name = "Kingston SATA SSD (SA400/SKC/SV300...)",
                    ModelRegex = @"^(KINGSTON (SA400|SUV|SKC|SEDC|SNS|SHFS|SHSS|SV300|RBU-SNS)|SA400)",
                    Verified = false,
                    Notes = "#231 SSD Life Left; #241 thuong la Lifetime_Writes_GiB.",
                    WearRules = { new WearRule { AttrId = 231, Mode = WearMode.NormalizedRemaining, Name = "SSD Life Left" } },
                    Written = new WriteRule { AttrId = 241, BytesPerUnit = 1073741824, Name = "Lifetime_Writes_GiB", Verified = false },
                },
                new Quirk
                {
                    Name = "WD / SanDisk SATA SSD",
                    ModelRegex = @"^(WDC WDS|WD Blue SA|WD Green|SanDisk (SD|SSD PLUS|Ultra|X\d00|Z\d00))",
                    Verified = false,
                    Notes = "#169/#233 Remaining Lifetime hoac #230 Media Wearout; #241 = Total_GB_Written.",
                    WearRules =
                    {
                        new WearRule { AttrId = 169, Mode = WearMode.NormalizedRemaining, Name = "Remaining Lifetime Percentage" },
                        new WearRule { AttrId = 233, Mode = WearMode.NormalizedRemaining, Name = "Media Wearout Indicator" },
                    },
                    Written = new WriteRule { AttrId = 241, BytesPerUnit = 1073741824, Name = "Total_GB_Written", Verified = false },
                },
            };
        }

        public static void EnsureDefaultOverridesLoaded()
        {
            if (_overridesChecked) return;
            lock (_sync)
            {
                if (_overridesChecked) return;
                _overridesChecked = true;
                try
                {
                    string baseDir = AppDomain.CurrentDomain.BaseDirectory;
                    string p1 = Path.Combine(baseDir, "quirks.json");
                    if (File.Exists(p1)) LoadOverrides(p1);
                }
                catch { }
            }
        }

        public static Quirk Match(string model)
        {
            EnsureDefaultOverridesLoaded();
            if (string.IsNullOrWhiteSpace(model)) return null;
            string m = model.Trim();
            foreach (Quirk q in _list)
            {
                if (string.IsNullOrWhiteSpace(q.ModelRegex)) continue;
                try
                {
                    if (Regex.IsMatch(m, q.ModelRegex, RegexOptions.IgnoreCase, TimeSpan.FromMilliseconds(200)))
                        return q;
                }
                catch (ArgumentException) { }
                catch (RegexMatchTimeoutException) { }
            }
            return null;
        }

        private static object GetPropCI(IDictionary<string, object> d, string key)
        {
            if (d == null) return null;
            object v;
            if (d.TryGetValue(key, out v)) return v;
            foreach (KeyValuePair<string, object> kv in d)
            {
                if (string.Equals(kv.Key, key, StringComparison.OrdinalIgnoreCase))
                    return kv.Value;
            }
            return null;
        }

        public static string LoadOverrides(string path)
        {
            if (!File.Exists(path)) return null;
            try
            {
                JavaScriptSerializer jss = new JavaScriptSerializer { MaxJsonLength = int.MaxValue };
                object rootObj = jss.DeserializeObject(File.ReadAllText(path, Encoding.UTF8));
                IEnumerable arr = rootObj as IEnumerable;
                if (arr == null) return null;

                List<Quirk> ok = new List<Quirk>();
                List<string> bad = new List<string>();
                foreach (object item in arr)
                {
                    IDictionary<string, object> d = item as IDictionary<string, object>;
                    if (d == null) continue;

                    string name = Convert.ToString(GetPropCI(d, "name") ?? "");
                    string regex = Convert.ToString(GetPropCI(d, "modelRegex") ?? "");
                    if (string.IsNullOrWhiteSpace(regex))
                    {
                        bad.Add((string.IsNullOrEmpty(name) ? "(không tên)" : name) + " (thiếu modelRegex)");
                        continue;
                    }

                    Quirk q = new Quirk
                    {
                        Name = name,
                        ModelRegex = regex,
                        Verified = Convert.ToBoolean(GetPropCI(d, "verified") ?? false),
                        Notes = Convert.ToString(GetPropCI(d, "notes") ?? "")
                    };

                    IEnumerable wrArr = GetPropCI(d, "wearRules") as IEnumerable;
                    if (wrArr != null)
                    {
                        foreach (object wrObj in wrArr)
                        {
                            IDictionary<string, object> wd = wrObj as IDictionary<string, object>;
                            if (wd == null) continue;
                            WearMode wm = WearMode.NormalizedRemaining;
                            object modeObj = GetPropCI(wd, "mode");
                            if (modeObj != null)
                            {
                                try { wm = (WearMode)Enum.Parse(typeof(WearMode), modeObj.ToString(), true); }
                                catch { }
                            }
                            q.WearRules.Add(new WearRule
                            {
                                AttrId = Convert.ToInt32(GetPropCI(wd, "attrId") ?? 0, CultureInfo.InvariantCulture),
                                Mode = wm,
                                Name = Convert.ToString(GetPropCI(wd, "name") ?? "")
                            });
                        }
                    }

                    IDictionary<string, object> writtenDict = GetPropCI(d, "written") as IDictionary<string, object>;
                    if (writtenDict != null)
                    {
                        object verObj = GetPropCI(writtenDict, "verified");
                        q.Written = new WriteRule
                        {
                            AttrId = Convert.ToInt32(GetPropCI(writtenDict, "attrId") ?? 0, CultureInfo.InvariantCulture),
                            BytesPerUnit = Convert.ToDouble(GetPropCI(writtenDict, "bytesPerUnit") ?? 0, CultureInfo.InvariantCulture),
                            Name = Convert.ToString(GetPropCI(writtenDict, "name") ?? ""),
                            Verified = verObj != null ? (bool?)Convert.ToBoolean(verObj) : null
                        };
                    }

                    try
                    {
                        new Regex(q.ModelRegex, RegexOptions.IgnoreCase, TimeSpan.FromMilliseconds(200));
                        ok.Add(q);
                    }
                    catch (ArgumentException) { bad.Add(q.Name); }
                }

                _list = ok.Concat(Seed()).ToList();
                _overridesChecked = true;
                return bad.Count > 0 ? ("quirks.json: bỏ qua mục lỗi: " + string.Join(", ", bad)) : null;
            }
            catch (Exception ex)
            {
                return "quirks.json không đọc được: " + ex.Message;
            }
        }

        public static double? WrittenBytes(Quirk q, List<AtaAttr> attrs, out bool verified)
        {
            verified = false;
            if (q == null || q.Written == null || q.Written.BytesPerUnit <= 0 || attrs == null)
                return null;
            AtaAttr a = attrs.FirstOrDefault(x => x.Id == q.Written.AttrId);
            if (a == null) return null;
            double bytes = a.Raw48 * q.Written.BytesPerUnit;
            if (!MathCompat.IsFinite(bytes) || bytes <= 0) return null;
            verified = q.Written.Verified.HasValue ? q.Written.Verified.Value : q.Verified;
            return bytes;
        }
    }

    // ===================== Health calculation (HD Sentinel calibrated) =====================
    public class HealthResult
    {
        public double Health;                 // 0..100
        public string Source;
        public string Confidence;             // drive-reported | model-verified | model-unverified | generic | error-attributes
        public double? WearHealth;            // % tuoi tho SSD con lai (neu doc duoc tu Quirk/Generic)

        public HealthResult()
        {
            Source = "";
            Confidence = "";
        }
    }

    public static class HealthCalc
    {
        public static HealthResult Nvme(NvmeLog l)
        {
            double wear = Math.Max(0, 100 - l.PercentUsed);       // PercentUsed co the > 100
            double spare = Math.Min(100, l.AvailableSpare);
            double h = Math.Min(wear, spare);
            string src = wear <= spare ? "Percentage Used" : "Available Spare";

            // Critical Warning: bit0 spare < threshold, bit1 temp, bit2 reliability, bit3 read-only, bit4 volatile backup
            List<string> cwList = new List<string>();
            if ((l.CriticalWarning & 0x08) != 0) { h = 0; cwList.Add("read-only"); }
            if ((l.CriticalWarning & 0x04) != 0) { h = Math.Min(h, 10); cwList.Add("reliability degraded"); }
            if ((l.CriticalWarning & 0x01) != 0) { h = Math.Min(h, 10); cwList.Add("available spare < threshold"); }
            if ((l.CriticalWarning & 0x02) != 0) cwList.Add("temperature warning");
            if ((l.CriticalWarning & 0x10) != 0) cwList.Add("volatile memory backup failed");
            if (cwList.Count > 0) src = "Critical Warning: " + string.Join(", ", cwList);

            if (l.MediaErrors > 0)
            {
                double errs = (double)BigInteger.Min(l.MediaErrors, 100);
                double cap = 100 - Math.Min(50, errs * 2);
                if (cap < h) { h = cap; src += " + Media errors"; }
            }
            return new HealthResult
            {
                Health = Math.Round(MathCompat.Clamp(h, 0, 100)),
                Source = src,
                Confidence = "drive-reported"
            };
        }

        /// <summary>Suy luan SSD/HDD tu danh sach thuoc tinh SMART khi thieu IDENTIFY/seek-penalty.</summary>
        public static bool? InferSsd(List<AtaAttr> a)
        {
            if (a == null || a.Count == 0) return null;
            // Loai tru HDD truoc (nhieu HDD Samsung/Seagate dung #231 cho nhiet do)
            if (a.Any(x => (x.Id == 3 && x.Raw16 > 0) || x.Id == 2 || x.Id == 220 || x.Id == 222))
                return false;
            if (a.Any(x => x.Id == 169 || x.Id == 173 || x.Id == 177 || x.Id == 202 || x.Id == 209
                        || x.Id == 230 || x.Id == 231 || x.Id == 232 || x.Id == 233 || x.Id == 245))
                return true;
            return null;
        }

        public static HealthResult Sata(List<AtaAttr> attrs, bool isSsd, bool strict = false, Quirk quirk = null, string model = null)
        {
            double cond = 1.0;
            List<string> errIds = new List<string>();

            foreach (AtaAttr a in attrs)
            {
                double deg = 0;
                // #188 (Command Timeout) thuong bi Seagate dong goi 3x16-bit -> dung Raw16; cac bo dem khac dung Raw32 tranh wrap 65535
                long cnt = a.Id == 188 ? a.Raw16 : a.Raw32;
                switch (a.Id)
                {
                    case 5:   // Reallocated sector / block
                    case 196: // Reallocation event
                    case 197: // Current pending
                    case 198: // Offline uncorrectable
                        deg = Math.Min(strict ? 100 : 90, cnt * (strict ? 5.0 : 1.0));
                        break;
                    case 187:
                    case 184: // reported uncorrect / end-to-end
                        deg = Math.Min(strict ? 100 : 40, cnt * (strict ? 5.0 : 0.5));
                        break;
                    case 188: // Command Timeout (theo chuan HD Sentinel: chi phat Health khi strict, binh thuong canh bao o Performance)
                        if (strict) deg = Math.Min(100, cnt * 5.0);
                        break;
                    case 199: // UDMA CRC (theo chuan HD Sentinel: loi lich su cap SATA khong tru % Health, chi tru khi strict)
                        if (strict) deg = Math.Min(20, cnt * 0.2);
                        break;
                    case 10:  // Spin retry
                        deg = Math.Min(50, cnt * 5.0);
                        break;
                }

                // Kiem tra Normalized (WORST) vs Threshold:
                // - Luon bat vi pham nguong hong nha san xuat (Worst < Threshold hoac Current < Threshold -> deg = 100).
                // - Tranh phat oan khi cnt == 0 tren firmware dung gia tri khoi tao 252/253 (vd Toshiba #10: Current=253, Worst=100, Raw=0; Samsung #5/#10: 252/252, Raw=0).
                if (IsErrorAttr(a.Id) && a.Threshold > 0 && (a.Current > 0 || a.Worst == 0))
                {
                    if (a.Worst < a.Threshold || (a.Current > 0 && a.Current < a.Threshold))
                    {
                        deg = 100; // vi pham nguong hong cua nha san xuat
                    }
                    else if (cnt > 0)
                    {
                        // Neu Current = 253 (sentinel chua khoi tao) nhung Worst <= 100, thang do thuc la 100
                        int scaleRef = (a.Current >= 252 && a.Worst <= 100) ? (int)a.Worst : Math.Max((int)a.Current, (int)a.Worst);
                        double top = StartScale(scaleRef);
                        if (a.Worst == a.Threshold)
                        {
                            if (a.Worst < top) deg = Math.Max(deg, strict ? 90 : 50);
                        }
                        else if (top > a.Threshold)
                        {
                            double c = MathCompat.Clamp((a.Worst - a.Threshold) / (top - a.Threshold), 0, 1);
                            deg = Math.Max(deg, (1 - c) * 100);
                        }
                    }
                }

                deg = MathCompat.Clamp(deg, 0, 100);
                if (deg > 0) errIds.Add("#" + a.Id);
                cond *= (100 - deg) / 100.0;
            }
            double healthErr = cond * 100;

            string wsrc = "", conf = "";
            double? wear = null;
            if (isSsd)
            {
                if (quirk != null && quirk.WearRules != null && quirk.WearRules.Count > 0)
                {
                    wear = WearFromQuirk(attrs, quirk, out wsrc);
                    conf = quirk.Verified ? "model-verified" : "model-unverified";
                }
                // Neu Quirk chua xac thuc (model-unverified) ma Current giu co dinh 100%, doi chieu them GenericWear
                // de khong bo sot % hao mon that nam trong Raw16 hoac thuoc tinh phu (#230/#169/#231/#173)
                if (!wear.HasValue || ((quirk == null || !quirk.Verified) && wear.Value >= 100))
                {
                    string gwSrc;
                    double? gw = GenericWear(attrs, out gwSrc, model);
                    if (gw.HasValue && (!wear.HasValue || gw.Value < wear.Value))
                    {
                        wear = gw;
                        wsrc = gwSrc;
                        conf = (quirk != null && !quirk.Verified) ? "model-unverified" : "generic";
                    }
                }
            }

            double h = healthErr;
            string errDetail = errIds.Count > 0 ? (" (" + string.Join(", ", errIds) + ")") : "";
            string src = (isSsd && !wear.HasValue)
                ? ("Error attributes" + errDetail + " (không thấy thuộc tính mòn SSD)")
                : ("Error attributes" + errDetail);
            string confidence = "error-attributes";

            if (wear.HasValue)
            {
                if (wear.Value <= h)
                {
                    h = wear.Value;
                    src = wsrc;
                    confidence = conf;
                }
                else
                {
                    // Khi ca mon NAND va loi giao tiep/sector cung ton tai, hien thi minh bach ca hai nguon
                    src = string.Format("{0} ({1:0}%) + {2}", wsrc, wear.Value, src);
                }
            }
            return new HealthResult
            {
                Health = Math.Round(MathCompat.Clamp(h, 0, 100)),
                Source = src,
                Confidence = confidence,
                WearHealth = wear
            };
        }

        private static double StartScale(int v)
        {
            if (v <= 100) return 100;
            if (v <= 200) return 200;
            if (v == 252) return 252;
            return 253;
        }

        internal static bool IsErrorAttr(byte id)
        {
            return id == 5 || id == 10 || id == 184 || id == 187 || id == 196 || id == 197 || id == 198;
        }

        private static double? WearFromQuirk(List<AtaAttr> a, Quirk q, out string src)
        {
            src = "";
            List<KeyValuePair<double, string>> cands = new List<KeyValuePair<double, string>>();
            foreach (WearRule r in q.WearRules)
            {
                AtaAttr at = a.FirstOrDefault(x => x.Id == r.AttrId);
                if (at == null) continue;
                double v;
                switch (r.Mode)
                {
                    case WearMode.NormalizedRemaining: v = at.Current; break;
                    case WearMode.NormalizedUsed: v = 100 - at.Current; break;
                    case WearMode.RawUsedPercent: v = 100 - at.Raw16; break;
                    case WearMode.RawRemainingPercent: v = at.Raw16; break;
                    default: v = at.Current; break;
                }
                cands.Add(new KeyValuePair<double, string>(MathCompat.Clamp(v, 0, 100), "#" + r.AttrId + " " + r.Name));
            }
            if (cands.Count == 0) return null;
            KeyValuePair<double, string> best = cands.OrderBy(c => c.Key).First();
            src = best.Value;
            return best.Key;
        }

        private static bool RawHighZero(AtaAttr at)
        {
            return at.Raw[2] == 0 && at.Raw[3] == 0 && at.Raw[4] == 0 && at.Raw[5] == 0;
        }

        private static double? GenericWear(List<AtaAttr> a, out string src, string model = null)
        {
            src = "";
            if (a == null || a.Count == 0) return null;
            string mUp = (model ?? "").ToUpperInvariant();
            bool isWdSanDisk = mUp.Contains("WD") || mUp.Contains("WDC") || mUp.Contains("SANDISK");
            bool isSkHynix = mUp.Contains("HYNIX") || mUp.StartsWith("HFS") || mUp.StartsWith("HFM");
            List<KeyValuePair<double, string>> cands = new List<KeyValuePair<double, string>>();

            // 1. #231 (0xE7) SSD Life Left (Kingston / Phison / Maxio / Realtek / JMicron / Transcend / ADATA / OEM)
            AtaAttr a231 = a.FirstOrDefault(x => x.Id == 231);
            if (a231 != null)
            {
                if (a231.Current <= 100 && ((a231.Current >= 1 && a231.Current < 100) || (a231.Current == 0 && a231.Worst == 0)))
                    cands.Add(new KeyValuePair<double, string>(a231.Current, "#231 SSD Life Left"));
                else if (a231.Current == 100 && RawHighZero(a231) && a231.Raw16 >= 1 && a231.Raw16 <= 99)
                    cands.Add(new KeyValuePair<double, string>(a231.Raw16, "#231 SSD Life Left"));
                else if (a231.Current == 100)
                    cands.Add(new KeyValuePair<double, string>(100, "#231 SSD Life Left"));
            }

            // 2. #233 (0xE9) Media Wearout Indicator (Intel / Micron / SK Hynix / LiteOn / WD)
            AtaAttr a233 = a.FirstOrDefault(x => x.Id == 233);
            if (a233 != null && a233.Current <= 100 && (a233.Current >= 1 || a233.Worst == 0))
                cands.Add(new KeyValuePair<double, string>(a233.Current, "#233 Media Wearout Indicator"));

            // 3. #209 (0xD1) Remaining Drive Life
            AtaAttr a209 = a.FirstOrDefault(x => x.Id == 209);
            if (a209 != null && a209.Current <= 100 && (a209.Current >= 1 || a209.Worst == 0))
                cands.Add(new KeyValuePair<double, string>(a209.Current, "#209 Remaining Drive Life"));

            // 4. #169 (0xA9) Remaining Lifetime Percentage (Silicon Motion SM2258XT/SM2259XT / Realtek / Phison / Maxio / Eekoo / KingSpec)
            // Luu y: Tren SK Hynix (#168 = Min Erase <= #169 = Max Erase), #169 khong phai la % Remain Life.
            // Tren SMI/Realtek/OEM, Current thuong giu 100 co dinh va ghi % con lai thuc te vao Raw16 / Raw[0] (ke ca khi Raw[2..5] != 0)!
            AtaAttr a169 = a.FirstOrDefault(x => x.Id == 169);
            if (a169 != null && !isSkHynix)
            {
                AtaAttr a168 = a.FirstOrDefault(x => x.Id == 168);
                bool looksLikeSkHynixMaxErase = (a168 != null && a168.Raw32 > 0 && a168.Raw32 <= a169.Raw32 && a.Any(x => x.Id == 233 || x.Id == 231));
                if (!looksLikeSkHynixMaxErase)
                {
                    if (a169.Current <= 100 && ((a169.Current >= 1 && a169.Current < 100) || (a169.Current == 0 && a169.Worst == 0)))
                        cands.Add(new KeyValuePair<double, string>(a169.Current, "#169 Remaining Lifetime Percentage"));
                    else if (a169.Raw16 >= 1 && a169.Raw16 <= 99)
                        cands.Add(new KeyValuePair<double, string>(a169.Raw16, "#169 Remaining Lifetime Percentage"));
                    else if (a169.Current == 100 && a169.Raw[0] >= 1 && a169.Raw[0] <= 99)
                        cands.Add(new KeyValuePair<double, string>(a169.Raw[0], "#169 Remaining Lifetime Percentage"));
                    else if (a169.Current == 100)
                        cands.Add(new KeyValuePair<double, string>(100, "#169 Remaining Lifetime Percentage"));
                }
            }

            // 5. #202 (0xCA) Percent Lifetime Used / SSD Life Left (Crucial / Micron / SiliconMotionCVC / Maxio / OEM)
            AtaAttr a202 = a.FirstOrDefault(x => x.Id == 202);
            if (a202 != null)
            {
                if (a202.Current <= 100 && ((a202.Current >= 1 && a202.Current < 100) || (a202.Current == 0 && a202.Worst == 0)))
                    cands.Add(new KeyValuePair<double, string>(a202.Current, "#202 Percent Lifetime Remaining"));
                else if (a202.Raw48 >= 1 && a202.Raw48 <= 100)
                    cands.Add(new KeyValuePair<double, string>(Math.Max(0, 100 - a202.Raw48), "#202 Percent Lifetime Used"));
                else if (a202.Current == 100 && a202.Raw[1] == 0 && a202.Raw[0] >= 1 && a202.Raw[0] <= 100)
                    cands.Add(new KeyValuePair<double, string>(Math.Max(0, 100 - a202.Raw[0]), "#202 Percent Lifetime Used"));
                else if (a202.Current == 100)
                    cands.Add(new KeyValuePair<double, string>(100, "#202 Percent Lifetime Remaining"));
            }

            // 6. #177 (0xB1) Wear Leveling Count (Samsung / SK Hynix / LiteOn / OEM)
            AtaAttr a177 = a.FirstOrDefault(x => x.Id == 177);
            if (a177 != null && a177.Current <= 100 && ((a177.Current >= 1 && a177.Current < 100) || (a177.Current == 0 && a177.Worst == 0)))
                cands.Add(new KeyValuePair<double, string>(a177.Current, "#177 Wear Leveling Count"));

            // 7. #173 (0xAD) Average Block Erase / Wear Leveling Count (SMI / Phison / ADATA / Eekoo / Lexar)
            AtaAttr a173 = a.FirstOrDefault(x => x.Id == 173);
            if (a173 != null && a173.Current <= 100 && ((a173.Current >= 1 && a173.Current < 100) || (a173.Current == 0 && a173.Worst == 0)))
                cands.Add(new KeyValuePair<double, string>(a173.Current, "#173 Wear Leveling / Avg Erase Count"));

            // 8. #230 (0xE6) Media Wearout Indicator (WD Green/Blue & SanDisk FlagLifeSanDisk1 [Raw[1]=%used] / FlagLifeSanDisk0_1 [Raw16=0.01%])
            AtaAttr a230 = a.FirstOrDefault(x => x.Id == 230);
            if (a230 != null)
            {
                bool hasSanDisk1Sig = a.Any(x => x.Id == 238 || (isWdSanDisk && x.Id == 165));
                if (a230.Current <= 100 && ((a230.Current >= 1 && a230.Current < 100) || (a230.Current == 0 && a230.Worst == 0)))
                    cands.Add(new KeyValuePair<double, string>(a230.Current, "#230 Media Wearout Indicator"));
                else if (hasSanDisk1Sig && a230.Raw[1] >= 1 && a230.Raw[1] <= 100)
                    cands.Add(new KeyValuePair<double, string>(100 - a230.Raw[1], "#230 Media Wearout Indicator"));
                else if (RawHighZero(a230) && a230.Raw16 >= 100 && a230.Raw16 <= 10000)
                    cands.Add(new KeyValuePair<double, string>(MathCompat.Clamp(100.0 - Math.Round(a230.Raw16 / 100.0), 0, 100), "#230 Media Wearout Indicator"));
                else if (isWdSanDisk && a230.Raw[1] >= 1 && a230.Raw[1] <= 100 && !RawHighZero(a230))
                    cands.Add(new KeyValuePair<double, string>(100 - a230.Raw[1], "#230 Media Wearout Indicator"));
                else if (isWdSanDisk && RawHighZero(a230) && a230.Raw16 >= 1 && a230.Raw16 <= 99)
                    cands.Add(new KeyValuePair<double, string>(100 - a230.Raw16, "#230 Media Wearout Indicator"));
            }

            // 9. #245 (0xF5) Remaining Drive Life (SMI / Maxio / Yeestor / SanDiskCloud - bo qua khi co #231 vi Kingston dung #245 cho Max Erase Count)
            if (a231 == null)
            {
                AtaAttr a245 = a.FirstOrDefault(x => x.Id == 245);
                if (a245 != null && a245.Current <= 100 && ((a245.Current >= 1 && a245.Current < 100) || (a245.Current == 0 && a245.Worst == 0)))
                    cands.Add(new KeyValuePair<double, string>(a245.Current, "#245 Remaining Drive Life"));
            }

            // 10. Silicon Motion (#167 Average Erase Count / #168 Max Erase Count of Spec) fallback khi firmware giu #169 = 100
            if (!isSkHynix && (cands.Count == 0 || cands.All(c => c.Key >= 100)))
            {
                AtaAttr a167 = a.FirstOrDefault(x => x.Id == 167);
                AtaAttr a168 = a.FirstOrDefault(x => x.Id == 168);
                if (a167 != null && a168 != null && a168.Raw32 >= 300 && a168.Raw32 <= 100000 && a167.Raw32 > 0 && a167.Raw32 <= a168.Raw32 * 2)
                {
                    double smiLife = Math.Round(MathCompat.Clamp(100.0 - (a167.Raw32 * 100.0 / a168.Raw32), 0, 100));
                    cands.Add(new KeyValuePair<double, string>(smiLife, "#167/#168 Avg/Max P/E Erase Count"));
                }
            }

            // 11. #232 (0xE8) Available Reserved Space / Endurance Remaining (fallback khi chua co thuoc tinh nao < 100)
            if (cands.Count == 0 || cands.All(c => c.Key >= 100))
            {
                AtaAttr a232 = a.FirstOrDefault(x => x.Id == 232);
                if (a232 != null && a232.Current <= 100 && ((a232.Current >= 1 && a232.Current < 100) || (a232.Current == 0 && a232.Worst == 0)))
                    cands.Add(new KeyValuePair<double, string>(a232.Current, "#232 Available Reserved Space"));
            }

            if (cands.Count == 0) return null;
            KeyValuePair<double, string> best = cands.OrderBy(c => c.Key).First();
            src = best.Value;
            return best.Key;
        }
    }

    // ===================== DiskReport & DiskService =====================
    public class DiskReport
    {
        public int Index { get; set; }
        public string Model { get; set; }
        public string Serial { get; set; }
        public string Firmware { get; set; }
        public string Bus { get; set; }
        public string Kind { get; set; }
        public bool? IsSsd { get; set; }

        public double Health { get; set; }
        public string HealthSource { get; set; }
        public string HealthConfidence { get; set; }   // drive-reported | model-verified | model-unverified | generic | error-attributes

        public double? TempC { get; set; }
        public double? TbWritten { get; set; }
        public bool TbwApprox { get; set; }
        public double? TbRead { get; set; }
        public long? PowerOnHours { get; set; }
        public long? PowerCycles { get; set; }
        public double? LifeDaysLeftByWear { get; set; }

        // Chi tiet SMART cua NVMe (null voi o SATA)
        public int? CriticalWarning { get; set; }
        public int? AvailableSpare { get; set; }
        public int? AvailableSpareThreshold { get; set; }
        public int? PercentUsed { get; set; }
        public long? MediaErrors { get; set; }
        public long? UnsafeShutdowns { get; set; }
        public long? ErrorLogEntries { get; set; }

        public string DataSource { get; set; }         // native | smartctl | csmi-raid
        public string Diagnostics { get; set; }
        public string Error { get; set; }
        public List<object> Attributes { get; set; }

        // Du lieu goc de UI render bang SMART day du ma khong mat thong tin
        internal NvmeLog NvmeDetail;
        internal List<AtaAttr> AtaAttrs;

        public DiskReport()
        {
            Model = "";
            Serial = "";
            Firmware = "";
            Bus = "";
            Kind = "";
            HealthSource = "";
            HealthConfidence = "";
            DataSource = "native";
            Attributes = new List<object>();
        }
    }

    public static class DiskService
    {
        public static List<DiskReport> ReadAll(bool strict = false, IEnumerable<string> smartctlArgs = null)
        {
            return DriveDetector.Enumerate().Select(d => Read(d, strict, smartctlArgs)).ToList();
        }

        public static DiskReport Read(PhysicalDriveInfo d, bool strict = false, IEnumerable<string> smartctlArgs = null)
        {
            DiskReport r = new DiskReport
            {
                Index = d.Index,
                Model = d.Model,
                Serial = d.Serial,
                Firmware = d.Firmware,
                Bus = d.Bus.ToString(),
                Kind = d.Kind.ToString(),
                IsSsd = d.IsSsd,
            };
            Native.LastError = null;
            try
            {
                switch (d.Kind)
                {
                    case DriveKind.NvmeSsd:
                    {
                        NvmeLog n = NvmeSmart.Read(d.Index);
                        if (n != null) { FillNvme(r, n); return r; }
                        break;
                    }
                    case DriveKind.Hdd:
                    case DriveKind.SataSsd:
                    case DriveKind.M2Sata:
                    case DriveKind.SataUnknown:
                    {
                        List<AtaAttr> attrs = AtaSmart.Read(d.Index);
                        if (attrs != null && attrs.Count > 0) { FillAta(r, d, attrs, d.IsSsd, strict); return r; }
                        break;
                    }
                    case DriveKind.UsbBridge:
                    case DriveKind.ScsiHba:
                    {
                        List<AtaAttr> attrs = SatSmart.Read(d.Index);
                        if (attrs != null && attrs.Count > 0) { FillAta(r, d, attrs, d.IsSsd, strict); return r; }
                        string satErr = Native.LastError;
                        // Mot so box USB-NVMe UASP / SCSI-NVMe ho tro doc NVMe Log Page 02h truc tiep
                        NvmeLog nv = NvmeSmart.Read(d.Index);
                        if (nv != null) { FillNvme(r, nv); return r; }
                        Native.LastError = satErr;
                        break;
                    }
                    case DriveKind.Raid:
                    case DriveKind.Unknown:
                    {
                        // Thu native NVMe -> SAT -> ATA truoc khi goi fallback smartctl
                        NvmeLog nv = NvmeSmart.Read(d.Index);
                        if (nv != null) { FillNvme(r, nv); return r; }
                        List<AtaAttr> sat = SatSmart.Read(d.Index);
                        if (sat != null && sat.Count > 0) { FillAta(r, d, sat, d.IsSsd, strict); return r; }
                        List<AtaAttr> ata = AtaSmart.Read(d.Index);
                        if (ata != null && ata.Count > 0) { FillAta(r, d, ata, d.IsSsd, strict); return r; }
                        break;
                    }
                    case DriveKind.Virtual:
                        r.Error = "Ổ ảo (Virtual): không có SMART.";
                        return r;
                }
                return Fallback(d, r, strict, smartctlArgs, Native.LastError);
            }
            catch (Exception ex)
            {
                r.Error = ex.Message;
                return r;
            }
        }

        internal static long ToLong(BigInteger b)
        {
            if (b < 0) return 0;
            if (b > long.MaxValue) return long.MaxValue;
            return (long)b;
        }

        internal static void FillNvme(DiskReport r, NvmeLog n)
        {
            HealthResult h = HealthCalc.Nvme(n);
            r.NvmeDetail = n;
            r.IsSsd = true;
            r.Health = h.Health;
            r.HealthSource = h.Source;
            r.HealthConfidence = h.Confidence;
            r.TempC = n.TempC;
            r.TbWritten = Math.Round(n.TbWritten, 3);
            r.TbRead = Math.Round(n.TbRead, 3);
            r.PowerOnHours = ToLong(n.PowerOnHours);
            r.PowerCycles = ToLong(n.PowerCycles);
            r.LifeDaysLeftByWear = LifeDays(n.PercentUsed, r.PowerOnHours ?? 0);

            r.CriticalWarning = n.CriticalWarning;
            r.AvailableSpare = n.AvailableSpare;
            r.AvailableSpareThreshold = n.SpareThreshold;
            r.PercentUsed = n.PercentUsed;
            r.MediaErrors = ToLong(n.MediaErrors);
            r.UnsafeShutdowns = ToLong(n.UnsafeShutdowns);
            r.ErrorLogEntries = ToLong(n.ErrorLogEntries);
        }

        internal static void FillAta(DiskReport r, PhysicalDriveInfo d, List<AtaAttr> attrs, bool? ssdHint, bool strict)
        {
            bool isSsd = ssdHint ?? HealthCalc.InferSsd(attrs) ?? false;
            r.AtaAttrs = attrs;
            r.IsSsd = isSsd;
            if (d.Kind == DriveKind.SataUnknown)
                r.Kind = isSsd ? (d.FormFactorCode == 5 ? DriveKind.M2Sata : DriveKind.SataSsd).ToString() : DriveKind.Hdd.ToString();

            Quirk q = QuirkTable.Match(r.Model);
            HealthResult h = HealthCalc.Sata(attrs, isSsd, strict, q, r.Model);
            r.Health = h.Health;
            r.HealthSource = h.Source;
            r.HealthConfidence = h.Confidence;

            r.TempC = AtaTemp(attrs);
            AtaAttr poh = attrs.FirstOrDefault(a => a.Id == 9);
            if (poh != null) r.PowerOnHours = poh.Raw48 & 0xFFFFFFL;
            AtaAttr pc = attrs.FirstOrDefault(a => a.Id == 12);
            if (pc != null) r.PowerCycles = pc.Raw48 & 0xFFFFFFFFL;

            bool verified;
            double? bytes = QuirkTable.WrittenBytes(q, attrs, out verified);
            if (bytes.HasValue)
            {
                r.TbWritten = Math.Round(bytes.Value / 1e12, 3);
                r.TbwApprox = !verified;
            }
            else if (isSsd)
            {
                // Generic SATA SSD TBW fallback (#241 / #246): >= 2,000,000 la don vi LBA 512B; < 200,000 tren SMI/Phison/Maxio/Realtek la GiB
                AtaAttr wAttr = attrs.FirstOrDefault(a => a.Id == 241) ?? attrs.FirstOrDefault(a => a.Id == 246);
                if (wAttr != null && wAttr.Raw48 > 0)
                {
                    if (wAttr.Raw48 >= 2000000L)
                    {
                        r.TbWritten = Math.Round((wAttr.Raw48 * 512.0) / 1e12, 3);
                        r.TbwApprox = true;
                    }
                    else if (wAttr.Id == 241 && wAttr.Raw48 < 200000L && attrs.Any(a => a.Id == 231 || a.Id == 169 || a.Id == 230) && !attrs.Any(a => a.Id == 233))
                    {
                        r.TbWritten = Math.Round((wAttr.Raw48 * 1073741824.0) / 1e12, 3);
                        r.TbwApprox = true;
                    }
                }
            }
            AtaAttr lbaRead = attrs.FirstOrDefault(a => a.Id == 242);
            if (lbaRead != null && lbaRead.Raw48 > 0)
            {
                if (q != null && q.Written != null && q.Written.AttrId == 241 && q.Written.BytesPerUnit > 0)
                {
                    double rBytes = lbaRead.Raw48 * q.Written.BytesPerUnit;
                    if (MathCompat.IsFinite(rBytes) && rBytes > 0)
                        r.TbRead = Math.Round(rBytes / 1e12, 3);
                }
                else if (isSsd && lbaRead.Raw48 >= 2000000L)
                {
                    r.TbRead = Math.Round((lbaRead.Raw48 * 512.0) / 1e12, 3);
                }
                else if (isSsd && lbaRead.Raw48 < 200000L && attrs.Any(a => a.Id == 231 || a.Id == 169 || a.Id == 230) && !attrs.Any(a => a.Id == 233))
                {
                    r.TbRead = Math.Round((lbaRead.Raw48 * 1073741824.0) / 1e12, 3);
                }
            }

            if (isSsd && h.WearHealth.HasValue)
                r.LifeDaysLeftByWear = LifeDays((int)Math.Round(100 - h.WearHealth.Value), r.PowerOnHours ?? 0);

            r.Attributes = attrs.Select(a => (object)new Dictionary<string, object>
            {
                { "id", (int)a.Id },
                { "current", (int)a.Current },
                { "worst", (int)a.Worst },
                { "threshold", (int)a.Threshold },
                { "raw", a.Raw48 }
            }).ToList();
        }

        // Nhiet do SATA: xu ly ca dinh dang 0.1C (2 byte), 1 byte do C (ke ca khi Raw[1..5] chua Min/Max), va #190 fallback
        public static double? AtaTemp(List<AtaAttr> attrs)
        {
            if (attrs == null) return null;
            int[] tempIds = new[] { 194, 190 };
            foreach (int id in tempIds)
            {
                AtaAttr a = attrs.FirstOrDefault(x => x.Id == id);
                if (a == null) continue;

                bool highBytesZero = a.Raw[2] == 0 && a.Raw[3] == 0 && a.Raw[4] == 0 && a.Raw[5] == 0;
                if (highBytesZero && a.Raw[1] >= 1 && a.Raw[1] <= 4 && a.Raw16 >= 100 && a.Raw16 <= 1200)
                    return Math.Round(a.Raw16 / 10.0, 1);

                if (a.Raw[0] >= 1 && a.Raw[0] <= 120)
                    return a.Raw[0];

                if (id == 190 && a.Current >= 1 && a.Current <= 99)
                    return 100 - a.Current;
            }
            return null;
        }

        internal static double? LifeDays(int usedPercent, long powerOnHours)
        {
            if (usedPercent <= 0 || powerOnHours <= 0 || usedPercent >= 100) return null;
            double ratePerHour = (double)usedPercent / powerOnHours;
            double days = (100 - usedPercent) / ratePerHour / 24.0;
            return MathCompat.IsFinite(days) ? (double?)Math.Round(days, 1) : null;
        }

        private static void ApplySmartctlIdentity(PhysicalDriveInfo d, DiskReport r, IDictionary<string, object> root)
        {
            // Cau noi USB/SCSI/RAID thuong bao ten chip cau noi -> uu tien ten model that tu smartctl
            bool mayHaveBridgeName = d.Kind == DriveKind.UsbBridge || d.Kind == DriveKind.ScsiHba
                                  || d.Kind == DriveKind.Raid || d.Kind == DriveKind.Unknown;
            string scModel = Smartctl.Model(root);
            if (!string.IsNullOrEmpty(scModel) && (string.IsNullOrEmpty(r.Model) || mayHaveBridgeName))
                r.Model = scModel;

            string scSerial = Smartctl.Serial(root);
            if (!string.IsNullOrEmpty(scSerial) && (string.IsNullOrEmpty(r.Serial) || mayHaveBridgeName))
                r.Serial = scSerial;

            string scFw = Smartctl.Firmware(root);
            if (!string.IsNullOrEmpty(scFw) && (string.IsNullOrEmpty(r.Firmware) || mayHaveBridgeName))
                r.Firmware = scFw;
        }

        private static DiskReport Fallback(PhysicalDriveInfo d, DiskReport r, bool strict, IEnumerable<string> userArgs, string nativeErr)
        {
            r.Diagnostics = nativeErr;

            string smartctlBin = Smartctl.ResolveExePath();
            string lastErr = "Không tìm thấy smartctl.exe";

            if (smartctlBin != null)
            {
                List<string[]> tries = new List<string[]>();
                HashSet<string> seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                Action<string[]> addTry = delegate(string[] a)
                {
                    string key = string.Join(" ", a);
                    if (seen.Add(key)) tries.Add(a);
                };

                addTry(userArgs != null ? userArgs.ToArray() : new string[0]);
                if (d.Kind == DriveKind.NvmeSsd || d.Bus == StorageBus.Raid || d.Bus == StorageBus.Scsi || d.Bus == StorageBus.Unknown)
                    addTry(new[] { "-d", "nvme" });   // Intel VMD / RST hoac driver NVMe hang thu ba
                if (d.Kind != DriveKind.NvmeSsd)
                    addTry(new[] { "-d", "sat" });
                if (d.Kind == DriveKind.UsbBridge && !d.Removable)
                {
                    // Vo box USB-NVMe pho bien (Realtek RTL9210, JMicron JMS583, ASMedia ASM236x)
                    addTry(new[] { "-d", "sntrealtek" });
                    addTry(new[] { "-d", "sntjmicron" });
                    addTry(new[] { "-d", "sntasmedia" });
                }

                foreach (string[] args in tries)
                {
                    try
                    {
                        IDictionary<string, object> root = Smartctl.ParseJsonRoot(Smartctl.RunJson(d.Index, args, smartctlBin));
                        if (root != null)
                        {
                            NvmeLog n = Smartctl.ToNvmeLog(root);
                            if (n != null)
                            {
                                r.DataSource = "smartctl";
                                ApplySmartctlIdentity(d, r, root);
                                FillNvme(r, n);
                                return r;
                            }
                            List<AtaAttr> attrs = Smartctl.ToAttrs(root);
                            if (attrs.Count > 0)
                            {
                                r.DataSource = "smartctl";
                                ApplySmartctlIdentity(d, r, root);
                                FillAta(r, d, attrs, Smartctl.IsSsd(root) ?? d.IsSsd, strict);
                                return r;
                            }
                        }
                        lastErr = "smartctl không trả về dữ liệu SMART với tham số: " + (args.Length == 0 ? "(mặc định)" : string.Join(" ", args));
                    }
                    catch (Exception ex) { lastErr = ex.Message; }
                }
            }

            if (TryDiskInfoToolkitFallback(d, r, strict))
                return r;

            r.Error = string.Format("Native: {0} | smartctl: {1}", nativeErr ?? "(không có thông tin)", lastErr);
            return r;
        }

        private static readonly object _ditLock = new object();
        private static bool _ditLoaded = false;

        private static bool TryDiskInfoToolkitFallback(PhysicalDriveInfo d, DiskReport r, bool strict)
        {
            // Chi goi khi ca Native IOCTL va smartctl deu khong doc duoc (vd Intel RST CSMI RAID khong co smartctl.exe),
            // nhung van dua du lieu tho qua HealthCalc + QuirkTable cua DiskHealthLib!
            try
            {
                DiskInfoToolkit.Storage matched = null;
                lock (_ditLock)
                {
                    if (!_ditLoaded)
                    {
                        DiskInfoToolkit.StorageManager.ReloadStorages();
                        _ditLoaded = true;
                    }
                    var list = DiskInfoToolkit.StorageManager.Storages;
                    if (list != null)
                    {
                        foreach (var st in list)
                        {
                            if (st != null && st.DriveNumber == d.Index) { matched = st; break; }
                        }
                    }
                }
                if (matched == null) return false;
                try { matched.Update(); } catch { }
                var sm = matched.Smart;
                if (sm == null || sm.SmartAttributes == null || sm.SmartAttributes.Count == 0) return false;

                if (!string.IsNullOrWhiteSpace(matched.Model) && (string.IsNullOrEmpty(r.Model) || d.Kind == DriveKind.Raid || d.Kind == DriveKind.UsbBridge))
                    r.Model = matched.Model.Trim('\0', ' ');
                if (!string.IsNullOrWhiteSpace(matched.SerialNumber) && string.IsNullOrEmpty(r.Serial))
                    r.Serial = matched.SerialNumber.Trim('\0', ' ');
                if (!string.IsNullOrWhiteSpace(matched.Firmware) && string.IsNullOrEmpty(r.Firmware))
                    r.Firmware = matched.Firmware.Trim('\0', ' ');

                if (matched.IsNVMe)
                {
                    NvmeLog nv = new NvmeLog();
                    foreach (var sa in sm.SmartAttributes)
                    {
                        string nm = (sa.Info != null ? (sa.Info.Name ?? "") : "").Trim();
                        ulong rv = sa.Attribute.RawValueULong;
                        switch (nm)
                        {
                            case "Critical Warning": nv.CriticalWarning = (byte)(rv & 0xFF); break;
                            case "Composite Temperature":
                                if (rv >= 200 && rv <= 450) nv.TempC = Math.Round(rv - 273.15, 1);
                                else if (rv >= 1 && rv <= 125) nv.TempC = rv;
                                break;
                            case "Available Spare": nv.AvailableSpare = (int)rv; break;
                            case "Available Spare Threshold": nv.SpareThreshold = (int)rv; break;
                            case "Percentage Used": nv.PercentUsed = (int)rv; break;
                            case "Data Units Read": nv.DataUnitsRead = new BigInteger(rv); break;
                            case "Data Units Written": nv.DataUnitsWritten = new BigInteger(rv); break;
                            case "Host Read Commands": nv.HostReadCommands = new BigInteger(rv); break;
                            case "Host Write Commands": nv.HostWriteCommands = new BigInteger(rv); break;
                            case "Controller Busy Time": nv.ControllerBusyTime = new BigInteger(rv); break;
                            case "Power Cycles": nv.PowerCycles = new BigInteger(rv); break;
                            case "Power On Hours": nv.PowerOnHours = new BigInteger(rv); break;
                            case "Unsafe Shutdowns": nv.UnsafeShutdowns = new BigInteger(rv); break;
                            case "Media and Data Integrity Errors": nv.MediaErrors = new BigInteger(rv); break;
                            case "Number of Error Information Log Entries": nv.ErrorLogEntries = new BigInteger(rv); break;
                            case "Warning Composite Temperature Time": nv.WarningTempMinutes = (uint)rv; break;
                            case "Critical Composite Temperature Time": nv.CriticalTempMinutes = (uint)rv; break;
                        }
                    }
                    if (!nv.TempC.HasValue && sm.Temperature.HasValue && sm.Temperature.Value >= 1 && sm.Temperature.Value <= 115)
                        nv.TempC = sm.Temperature.Value;
                    // Chan buffer SMART loi/rac tu DiskInfoToolkit tren Intel VMD/CSMI (vd Spare=0, Threshold=255, Used=255)
                    if (!NvmeSmart.IsValid(nv))
                        return false;
                    r.DataSource = "csmi-raid";
                    FillNvme(r, nv);
                    return true;
                }
                else
                {
                    List<AtaAttr> attrs = new List<AtaAttr>();
                    HashSet<byte> seen = new HashSet<byte>();
                    foreach (var sa in sm.SmartAttributes)
                    {
                        byte id = sa.Attribute.ID;
                        if (id == 0 || !seen.Add(id)) continue;
                        AtaAttr at = new AtaAttr
                        {
                            Id = id,
                            Current = sa.Attribute.CurrentValue,
                            Worst = sa.Attribute.WorstValue,
                            Threshold = sa.Attribute.Threshold
                        };
                        ulong rv = sa.Attribute.RawValueULong;
                        for (int i = 0; i < 6; i++)
                            at.Raw[i] = (byte)(rv >> (8 * i));
                        attrs.Add(at);
                    }
                    if (attrs.Count == 0) return false;
                    r.DataSource = "csmi-raid";
                    FillAta(r, d, attrs, matched.IsSSD ? (bool?)true : d.IsSsd, strict);
                    return true;
                }
            }
            catch { return false; }
        }

        public static string ToJson(IEnumerable<DiskReport> reports)
        {
            List<Dictionary<string, object>> list = new List<Dictionary<string, object>>();
            if (reports != null)
            {
                foreach (DiskReport r in reports)
                {
                    list.Add(new Dictionary<string, object>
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
            }
            return LapDoctor.JsonLite.Serialize(list);
        }
    }

    // ===================== Smartctl Fallback, Compare & HD Sentinel Calibration =====================
    public enum DiffLevel { Ok, Warn, Fail }

    public class Diff
    {
        public string Field { get; private set; }
        public string NativeVal { get; private set; }
        public string SmartctlVal { get; private set; }
        public DiffLevel Level { get; private set; }

        public Diff(string field, string nativeVal, string smartctlVal, DiffLevel level)
        {
            Field = field;
            NativeVal = nativeVal;
            SmartctlVal = smartctlVal;
            Level = level;
        }
    }

    public static class Smartctl
    {
        public static string ExePath = "smartctl.exe";
        public static Func<int, string> DeviceName = delegate(int i) { return "/dev/pd" + i; };

        public static string ResolveExePath()
        {
            try
            {
                if (!string.IsNullOrWhiteSpace(ExePath) && Path.IsPathRooted(ExePath) && File.Exists(ExePath))
                    return ExePath;

                string baseDir = AppDomain.CurrentDomain.BaseDirectory;
                string[] localCandidates = new[]
                {
                    Path.Combine(baseDir, @"tools\smartctl\smartctl.exe"),
                    Path.Combine(baseDir, @"tools\smartctl.exe"),
                    Path.Combine(baseDir, "smartctl.exe"),
                    @"C:\Program Files\smartmontools\bin\smartctl.exe",
                    @"C:\Program Files (x86)\smartmontools\bin\smartctl.exe"
                };
                foreach (string c in localCandidates)
                {
                    if (File.Exists(c)) return c;
                }

                string pathEnv = Environment.GetEnvironmentVariable("PATH") ?? "";
                foreach (string dir in pathEnv.Split(new[] { ';' }, StringSplitOptions.RemoveEmptyEntries))
                {
                    try
                    {
                        string p = Path.Combine(dir.Trim().Trim('"'), "smartctl.exe");
                        if (File.Exists(p)) return p;
                    }
                    catch { }
                }
            }
            catch { }
            return null;
        }

        private static string QuoteArg(string a)
        {
            if (string.IsNullOrEmpty(a)) return "\"\"";
            if (a.IndexOfAny(new[] { ' ', '\t', '"' }) < 0) return a;
            return "\"" + a.Replace("\"", "\\\"") + "\"";
        }

        public static string RunJson(int driveIndex, IEnumerable<string> extraArgs = null, string resolvedExe = null)
        {
            string exe = resolvedExe ?? ResolveExePath() ?? ExePath;
            List<string> argParts = new List<string> { "-a", "-j" };
            if (extraArgs != null)
            {
                foreach (string a in extraArgs)
                    if (!string.IsNullOrEmpty(a)) argParts.Add(a);
            }
            argParts.Add(DeviceName(driveIndex));

            ProcessStartInfo psi = new ProcessStartInfo(exe, string.Join(" ", argParts.Select(QuoteArg)))
            {
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true,
                StandardOutputEncoding = Encoding.UTF8,
                StandardErrorEncoding = Encoding.UTF8
            };

            using (Process p = Process.Start(psi))
            {
                if (p == null) throw new InvalidOperationException("Không khởi chạy được smartctl.");
                var outTask = p.StandardOutput.ReadToEndAsync();
                var errTask = p.StandardError.ReadToEndAsync();

                if (!p.WaitForExit(30000))
                {
                    try { p.Kill(); } catch { }
                    throw new TimeoutException("smartctl chạy quá 30 giây.");
                }

                string stdout = outTask.GetAwaiter().GetResult();
                string stderr = errTask.GetAwaiter().GetResult();
                if (string.IsNullOrWhiteSpace(stdout))
                    throw new InvalidOperationException("smartctl không trả về JSON: " + (stderr ?? "").Trim());
                return stdout;
            }
        }

        public static IDictionary<string, object> ParseJsonRoot(string json)
        {
            if (string.IsNullOrWhiteSpace(json)) return null;
            JavaScriptSerializer jss = new JavaScriptSerializer { MaxJsonLength = int.MaxValue };
            return jss.DeserializeObject(json) as IDictionary<string, object>;
        }

        private static long L(IDictionary<string, object> e, string n)
        {
            object v;
            if (e == null || !e.TryGetValue(n, out v) || v == null) return 0;
            long res;
            if (v is int) return (int)v;
            if (v is long) return (long)v;
            if (long.TryParse(Convert.ToString(v, CultureInfo.InvariantCulture), NumberStyles.Integer, CultureInfo.InvariantCulture, out res))
                return res;
            return 0;
        }

        private static BigInteger B(IDictionary<string, object> e, string n)
        {
            object v;
            if (e == null || !e.TryGetValue(n, out v) || v == null) return BigInteger.Zero;
            if (v is int) return new BigInteger((int)v);
            if (v is long) return new BigInteger((long)v);
            if (v is decimal) return new BigInteger((decimal)v);
            BigInteger res;
            if (BigInteger.TryParse(Convert.ToString(v, CultureInfo.InvariantCulture), NumberStyles.Integer, CultureInfo.InvariantCulture, out res))
                return res;
            return BigInteger.Zero;
        }

        private static string S(IDictionary<string, object> e, string n)
        {
            object v;
            if (e == null || !e.TryGetValue(n, out v) || v == null) return "";
            return Convert.ToString(v).Trim();
        }

        public static bool IsNvme(IDictionary<string, object> root)
        {
            return root != null && root.ContainsKey("nvme_smart_health_information_log");
        }

        public static string Model(IDictionary<string, object> root) { return S(root, "model_name"); }
        public static string Serial(IDictionary<string, object> root) { return S(root, "serial_number"); }
        public static string Firmware(IDictionary<string, object> root) { return S(root, "firmware_version"); }

        public static bool? IsSsd(IDictionary<string, object> root)
        {
            if (IsNvme(root)) return true;
            object r;
            if (root != null && root.TryGetValue("rotation_rate", out r) && r != null)
            {
                long rate;
                if (long.TryParse(Convert.ToString(r, CultureInfo.InvariantCulture), out rate))
                    return rate == 0;
            }
            return null;
        }

        public static NvmeLog ToNvmeLog(IDictionary<string, object> root)
        {
            object nObj;
            if (root == null || !root.TryGetValue("nvme_smart_health_information_log", out nObj)) return null;
            IDictionary<string, object> n = nObj as IDictionary<string, object>;
            if (n == null) return null;

            double? temp = null;
            object tObj;
            if (n.TryGetValue("temperature", out tObj) && tObj != null)
            {
                double tv;
                if (double.TryParse(Convert.ToString(tObj, CultureInfo.InvariantCulture), NumberStyles.Float, CultureInfo.InvariantCulture, out tv))
                    temp = tv;
            }

            NvmeLog log = new NvmeLog
            {
                CriticalWarning = (byte)L(n, "critical_warning"),
                TempC = temp,
                AvailableSpare = (int)L(n, "available_spare"),
                SpareThreshold = (int)L(n, "available_spare_threshold"),
                PercentUsed = (int)L(n, "percentage_used"),
                DataUnitsRead = B(n, "data_units_read"),
                DataUnitsWritten = B(n, "data_units_written"),
                HostReadCommands = B(n, "host_reads"),
                HostWriteCommands = B(n, "host_writes"),
                ControllerBusyTime = B(n, "controller_busy_time"),
                PowerCycles = B(n, "power_cycles"),
                PowerOnHours = B(n, "power_on_hours"),
                UnsafeShutdowns = B(n, "unsafe_shutdowns"),
                MediaErrors = B(n, "media_errors"),
                ErrorLogEntries = B(n, "num_err_log_entries"),
                WarningTempMinutes = (uint)Math.Max(0, L(n, "warning_temp_time")),
                CriticalTempMinutes = (uint)Math.Max(0, L(n, "critical_comp_time")),
            };

            object tsObj;
            if (n.TryGetValue("temperature_sensors", out tsObj) && tsObj is IEnumerable)
            {
                int idx = 0;
                foreach (object sv in (IEnumerable)tsObj)
                {
                    if (idx >= 8) break;
                    double sc;
                    if (sv != null && double.TryParse(Convert.ToString(sv, CultureInfo.InvariantCulture), NumberStyles.Float, CultureInfo.InvariantCulture, out sc)
                        && sc >= -50 && sc <= 175)
                        log.TempSensorsC[idx] = sc;
                    idx++;
                }
            }
            return log;
        }

        public static List<AtaAttr> ToAttrs(IDictionary<string, object> root)
        {
            List<AtaAttr> list = new List<AtaAttr>();
            object aObj, tObj;
            if (root == null || !root.TryGetValue("ata_smart_attributes", out aObj)) return list;
            IDictionary<string, object> a = aObj as IDictionary<string, object>;
            if (a == null || !a.TryGetValue("table", out tObj) || !(tObj is IEnumerable)) return list;

            foreach (object item in (IEnumerable)tObj)
            {
                IDictionary<string, object> e = item as IDictionary<string, object>;
                if (e == null) continue;
                byte id = (byte)L(e, "id");
                if (id == 0) continue;
                AtaAttr at = new AtaAttr
                {
                    Id = id,
                    Current = (byte)L(e, "value"),
                    Worst = (byte)L(e, "worst"),
                    Threshold = (byte)L(e, "thresh"),
                };
                object rawObj;
                if (e.TryGetValue("raw", out rawObj) && rawObj is IDictionary<string, object>)
                {
                    long v = L((IDictionary<string, object>)rawObj, "value");
                    for (int i = 0; i < 6; i++)
                        at.Raw[i] = (byte)((ulong)v >> (8 * i));
                }
                list.Add(at);
            }
            return list;
        }

        // ---------- So sanh live voi smartctl ----------
        public static string CompareLive(PhysicalDriveInfo d)
        {
            StringBuilder sb = new StringBuilder("== " + d + " ==\n");
            if (d.Kind == DriveKind.Virtual) return sb.AppendLine("Bỏ qua ổ ảo (Virtual).").ToString();

            try
            {
                IDictionary<string, object> root = ParseJsonRoot(RunJson(d.Index));
                List<Diff> diffs;

                if (d.Kind == DriveKind.NvmeSsd)
                {
                    NvmeLog nat = NvmeSmart.Read(d.Index);
                    NvmeLog sc = ToNvmeLog(root);
                    if (nat == null || sc == null)
                        return sb.AppendLine(string.Format("Không đọc được một trong hai nguồn (native={0}, smartctl={1}).",
                            nat != null ? "ok" : Native.LastError, sc != null ? "ok" : "fail")).ToString();
                    diffs = CompareNvme(nat, sc);
                }
                else
                {
                    List<AtaAttr> nat = DriveDetector.UsesSat(d.Bus) ? SatSmart.Read(d.Index) : AtaSmart.Read(d.Index);
                    List<AtaAttr> sc = ToAttrs(root);
                    if (nat == null || sc.Count == 0)
                        return sb.AppendLine(string.Format("Không đọc được một trong hai nguồn (native={0}, smartctl={1}).",
                            nat != null ? "ok" : Native.LastError, sc.Count > 0 ? "ok" : "fail")).ToString();
                    diffs = CompareAta(nat, sc);
                }

                foreach (Diff x in diffs.Where(x => x.Level != DiffLevel.Ok))
                    sb.AppendLine(string.Format("[{0}] {1}: native={2} smartctl={3}", x.Level, x.Field, x.NativeVal, x.SmartctlVal));
                sb.AppendLine(string.Format("Tổng: {0} ok / {1} warn / {2} fail",
                    diffs.Count(x => x.Level == DiffLevel.Ok),
                    diffs.Count(x => x.Level == DiffLevel.Warn),
                    diffs.Count(x => x.Level == DiffLevel.Fail)));
                return sb.ToString();
            }
            catch (Exception ex)
            {
                return sb.AppendLine("Lỗi khi so sánh: " + ex.Message).ToString();
            }
        }

        private static Diff Num(string f, BigInteger a, BigInteger b, BigInteger tol)
        {
            BigInteger delta = BigInteger.Abs(a - b);
            return new Diff(f, a.ToString(), b.ToString(), delta <= tol ? DiffLevel.Ok : DiffLevel.Fail);
        }

        public static List<Diff> CompareNvme(NvmeLog n, NvmeLog s)
        {
            return new List<Diff>
            {
                Num("critical_warning", n.CriticalWarning, s.CriticalWarning, 0),
                Num("temperature(C)", (int)Math.Round(n.TempC ?? 0), (int)Math.Round(s.TempC ?? 0), 3),
                Num("available_spare", n.AvailableSpare, s.AvailableSpare, 0),
                Num("available_spare_threshold", n.SpareThreshold, s.SpareThreshold, 0),
                Num("percentage_used", n.PercentUsed, s.PercentUsed, 0),
                Num("data_units_read", n.DataUnitsRead, s.DataUnitsRead, 5000),
                Num("data_units_written", n.DataUnitsWritten, s.DataUnitsWritten, 5000),
                Num("power_cycles", n.PowerCycles, s.PowerCycles, 0),
                Num("power_on_hours", n.PowerOnHours, s.PowerOnHours, 1),
                Num("unsafe_shutdowns", n.UnsafeShutdowns, s.UnsafeShutdowns, 0),
                Num("media_errors", n.MediaErrors, s.MediaErrors, 0),
                Num("error_log_entries", n.ErrorLogEntries, s.ErrorLogEntries, 0),
            };
        }

        private static readonly HashSet<int> Volatile = new HashSet<int> { 1, 7, 9, 190, 194, 195, 241, 242, 246, 247, 248, 249 };

        public static List<Diff> CompareAta(List<AtaAttr> n, List<AtaAttr> s)
        {
            List<Diff> r = new List<Diff>();
            foreach (AtaAttr sa in s)
            {
                AtaAttr na = n.FirstOrDefault(x => x.Id == sa.Id);
                if (na == null) { r.Add(new Diff("#" + sa.Id, "(thiếu)", "có", DiffLevel.Fail)); continue; }

                r.Add(Num("#" + sa.Id + " thresh", na.Threshold, sa.Threshold, 0));
                bool vol = Volatile.Contains(sa.Id);
                r.Add(Num("#" + sa.Id + " value", na.Current, sa.Current, vol ? 3 : 0));
                r.Add(Num("#" + sa.Id + " worst", na.Worst, sa.Worst, vol ? 3 : 0));

                if (na.Raw48 == sa.Raw48)
                    r.Add(new Diff("#" + sa.Id + " raw", na.Raw48.ToString(), sa.Raw48.ToString(), DiffLevel.Ok));
                else if (vol && Math.Abs(na.Raw48 - sa.Raw48) <= 5000)
                    r.Add(new Diff("#" + sa.Id + " raw", na.Raw48.ToString(), sa.Raw48.ToString(), DiffLevel.Ok));
                else
                    r.Add(new Diff("#" + sa.Id + " raw", na.Raw48.ToString(), sa.Raw48.ToString(),
                        na.Raw16 == sa.Raw16 ? DiffLevel.Warn : DiffLevel.Fail));
            }
            return r;
        }

        private class CalRow
        {
            public string FileName;
            public double Hds;
            public double Mine;
            public string Src;
            public string Model;
        }

        // ---------- Hieu chinh Health % voi HD Sentinel ----------
        public static string Calibrate(string folder, bool strict = false, double tolerance = 1.0)
        {
            StringBuilder sb = new StringBuilder();
            string csv = Path.Combine(folder, "expected.csv");
            if (!File.Exists(csv)) return "Thiếu expected.csv (mỗi dòng: ten_file.json,health_HDS)";

            List<CalRow> rows = new List<CalRow>();
            foreach (string line in File.ReadAllLines(csv))
            {
                string[] p = line.Split(',');
                double hds;
                if (p.Length < 2 || !double.TryParse(p[1].Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out hds))
                    continue;
                string fname = p[0].Trim();
                string f = Path.Combine(folder, fname);
                if (!File.Exists(f)) { sb.AppendLine("(bỏ qua, không thấy " + fname + ")"); continue; }

                try
                {
                    IDictionary<string, object> root = ParseJsonRoot(File.ReadAllText(f, Encoding.UTF8));
                    string model = Model(root);
                    HealthResult h;
                    if (IsNvme(root))
                        h = HealthCalc.Nvme(ToNvmeLog(root));
                    else
                    {
                        List<AtaAttr> attrs = ToAttrs(root);
                        bool ssd = IsSsd(root) ?? HealthCalc.InferSsd(attrs) ?? false;
                        h = HealthCalc.Sata(attrs, ssd, strict, QuirkTable.Match(model), model);
                    }
                    rows.Add(new CalRow { FileName = fname, Hds = hds, Mine = h.Health, Src = h.Source, Model = model });
                }
                catch (Exception ex)
                {
                    sb.AppendLine("(bỏ qua " + fname + ": lỗi parse - " + ex.Message + ")");
                }
            }
            if (rows.Count == 0) return sb.Append("Không có mẫu hợp lệ.").ToString();

            sb.AppendLine("file | model | HDS | tool | lech | nguon");
            foreach (CalRow r in rows)
                sb.AppendLine(string.Format("{0} | {1} | {2:0} | {3:0} | {4:+0;-0;0} | {5}",
                    r.FileName, r.Model, r.Hds, r.Mine, r.Mine - r.Hds, r.Src));

            double mae = rows.Average(r => Math.Abs(r.Mine - r.Hds));
            int within = rows.Count(r => Math.Abs(r.Mine - r.Hds) <= tolerance);
            sb.AppendLine(string.Format("\nSai số tuyệt đối trung bình: {0:0.00}  |  Trong +-{1}%: {2}/{3} ({4:0}%)",
                mae, tolerance, within, rows.Count, 100.0 * within / rows.Count));
            return sb.ToString();
        }
    }
}
