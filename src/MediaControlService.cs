using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Management;
using System.Runtime.InteropServices;
using System.ServiceProcess;
using Microsoft.Win32;

namespace LapDoctor
{
    public class MediaControlService
    {
        private readonly bool _isAdmin;

        public MediaControlService(bool isAdmin)
        {
            _isAdmin = isAdmin;
        }

        // ===================== CORE AUDIO & POLICY CONFIG COM INTEROP =====================

        [DllImport("ole32.dll")]
        private static extern int PropVariantClear(ref PROPVARIANT pvar);

        [StructLayout(LayoutKind.Sequential)]
        private struct PROPERTYKEY
        {
            public Guid fmtid;
            public uint pid;

            public PROPERTYKEY(Guid id, uint p)
            {
                fmtid = id;
                pid = p;
            }
        }

        [StructLayout(LayoutKind.Explicit, Size = 24)]
        private struct PROPVARIANT
        {
            [FieldOffset(0)] public ushort vt;
            [FieldOffset(2)] public ushort wReserved1;
            [FieldOffset(4)] public ushort wReserved2;
            [FieldOffset(6)] public ushort wReserved3;
            [FieldOffset(8)] public IntPtr ptrVal;
            [FieldOffset(8)] public uint blobSize;
            [FieldOffset(16)] public IntPtr blobPtr;
        }

        private static readonly PROPERTYKEY PKEY_Device_FriendlyName =
            new PROPERTYKEY(new Guid(0xa45c254e, 0xdf1c, 0x4efd, 0x80, 0x20, 0x67, 0xd1, 0x46, 0xa8, 0x50, 0xe0), 14);

        private static readonly PROPERTYKEY PKEY_Device_DeviceDesc =
            new PROPERTYKEY(new Guid(0xa45c254e, 0xdf1c, 0x4efd, 0x80, 0x20, 0x67, 0xd1, 0x46, 0xa8, 0x50, 0xe0), 2);

        private static readonly PROPERTYKEY PKEY_DeviceInterface_FriendlyName =
            new PROPERTYKEY(new Guid(0x026e516e, 0xb814, 0x414b, 0x83, 0xcd, 0x85, 0x6d, 0x6f, 0xef, 0x48, 0x22), 2);

        private static readonly PROPERTYKEY PKEY_AudioEngine_DeviceFormat =
            new PROPERTYKEY(new Guid(0xf19f064d, 0x082c, 0x4e27, 0xbc, 0x73, 0x68, 0x82, 0xa1, 0xbb, 0x8e, 0x4c), 0);

        [ComImport, Guid("BCDE0395-E52F-467C-8E3D-C4579291692E")]
        private class MMDeviceEnumeratorCom { }

        [ComImport, Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IMMDeviceEnumerator
        {
            [PreserveSig]
            int EnumAudioEndpoints(int dataFlow, uint dwStateMask, out IMMDeviceCollection ppDevices);
            [PreserveSig]
            int GetDefaultAudioEndpoint(int dataFlow, int role, out IMMDevice ppEndpoint);
            [PreserveSig]
            int GetDevice([MarshalAs(UnmanagedType.LPWStr)] string pwstrId, out IMMDevice ppDevice);
            int RegisterEndpointNotificationCallback(IntPtr pClient);
            int UnregisterEndpointNotificationCallback(IntPtr pClient);
        }

        [ComImport, Guid("0BD7A1BE-7A1A-44DB-8397-CC5392387B5E"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IMMDeviceCollection
        {
            [PreserveSig]
            int GetCount(out uint pcDevices);
            [PreserveSig]
            int Item(uint nDevice, out IMMDevice ppDevice);
        }

        [ComImport, Guid("D666063F-1587-4E43-81F1-B948E807363F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IMMDevice
        {
            [PreserveSig]
            int Activate(ref Guid iid, uint dwClsCtx, IntPtr pActivationParams, [MarshalAs(UnmanagedType.IUnknown)] out object ppInterface);
            [PreserveSig]
            int OpenPropertyStore(uint stgmAccess, out IPropertyStore ppProperties);
            [PreserveSig]
            int GetId([MarshalAs(UnmanagedType.LPWStr)] out string ppstrId);
            [PreserveSig]
            int GetState(out uint pdwState);
        }

        [ComImport, Guid("886D8EEB-8CF2-4446-8D02-CDBA1DBDCF99"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IPropertyStore
        {
            [PreserveSig]
            int GetCount(out uint cProps);
            [PreserveSig]
            int GetAt(uint iProp, out PROPERTYKEY pkey);
            [PreserveSig]
            int GetValue(ref PROPERTYKEY key, out PROPVARIANT pv);
            int SetValue(ref PROPERTYKEY key, ref PROPVARIANT propvar);
            int Commit();
        }

        [ComImport, Guid("5CDF2C82-841E-4546-9722-0CF74078229A"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IAudioEndpointVolume
        {
            int RegisterControlChangeNotify(IntPtr pNotify);
            int UnregisterControlChangeNotify(IntPtr pNotify);
            [PreserveSig] int GetChannelCount(out uint pnChannelCount);
            int SetMasterVolumeLevel(float fLevelDB, ref Guid pguidEventContext);
            [PreserveSig] int SetMasterVolumeLevelScalar(float fLevel, ref Guid pguidEventContext);
            int GetMasterVolumeLevel(out float pfLevelDB);
            [PreserveSig] int GetMasterVolumeLevelScalar(out float pfLevel);
            int SetChannelVolumeLevel(uint nChannel, float fLevelDB, ref Guid pguidEventContext);
            [PreserveSig] int SetChannelVolumeLevelScalar(uint nChannel, float fLevel, ref Guid pguidEventContext);
            int GetChannelVolumeLevel(uint nChannel, out float pfLevelDB);
            [PreserveSig] int GetChannelVolumeLevelScalar(uint nChannel, out float pfLevel);
            [PreserveSig] int SetMute([MarshalAs(UnmanagedType.Bool)] bool bMute, ref Guid pguidEventContext);
            [PreserveSig] int GetMute([MarshalAs(UnmanagedType.Bool)] out bool pbMute);
            int GetVolumeStepInfo(out uint pnStep, out uint pnStepCount);
            int VolumeStepUp(ref Guid pguidEventContext);
            int VolumeStepDown(ref Guid pguidEventContext);
            int QueryHardwareSupport(out uint pdwHardwareSupportMask);
            int GetVolumeRange(out float pflVolumeMindB, out float pflVolumeMaxdB, out float pflVolumeIncrementdB);
        }

        [ComImport, Guid("C02216F6-8C67-4B5B-9D00-D008E73E0064"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IAudioMeterInformation
        {
            [PreserveSig]
            int GetPeakValue(out float pfPeak);
        }

        [ComImport, Guid("870af99c-171d-4f9e-af0d-e63df40c2bc9")]
        private class PolicyConfigClientCom { }

        [ComImport, Guid("f8679f50-850a-41cf-9c72-430f290290c8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IPolicyConfig
        {
            int GetMixFormat([MarshalAs(UnmanagedType.LPWStr)] string pszDeviceName, IntPtr ppFormat);
            int GetDeviceFormat([MarshalAs(UnmanagedType.LPWStr)] string pszDeviceName, bool bDefault, IntPtr ppFormat);
            int ResetDeviceFormat([MarshalAs(UnmanagedType.LPWStr)] string pszDeviceName);
            int SetDeviceFormat([MarshalAs(UnmanagedType.LPWStr)] string pszDeviceName, IntPtr pEndpointFormat, IntPtr MixFormat);
            int GetProcessingPeriod([MarshalAs(UnmanagedType.LPWStr)] string pszDeviceName, bool bDefault, IntPtr pmftDefaultPeriod, IntPtr pmftMinimumPeriod);
            int SetProcessingPeriod([MarshalAs(UnmanagedType.LPWStr)] string pszDeviceName, IntPtr pmftPeriod);
            int GetShareMode([MarshalAs(UnmanagedType.LPWStr)] string pszDeviceName, IntPtr pMode);
            int SetShareMode([MarshalAs(UnmanagedType.LPWStr)] string pszDeviceName, IntPtr mode);
            int GetPropertyValue([MarshalAs(UnmanagedType.LPWStr)] string pszDeviceName, bool bFxStore, IntPtr key, IntPtr pv);
            int SetPropertyValue([MarshalAs(UnmanagedType.LPWStr)] string pszDeviceName, bool bFxStore, IntPtr key, IntPtr pv);
            [PreserveSig]
            int SetDefaultEndpoint([MarshalAs(UnmanagedType.LPWStr)] string pszDeviceName, int role);
            int SetEndpointVisibility([MarshalAs(UnmanagedType.LPWStr)] string pszDeviceName, bool bVisible);
        }

        [ComImport, Guid("568b9108-44bf-40b4-9006-86afe5b5a620"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IPolicyConfigVista
        {
            int GetMixFormat([MarshalAs(UnmanagedType.LPWStr)] string pszDeviceName, IntPtr ppFormat);
            int GetDeviceFormat([MarshalAs(UnmanagedType.LPWStr)] string pszDeviceName, int bDefault, IntPtr ppFormat);
            int SetDeviceFormat([MarshalAs(UnmanagedType.LPWStr)] string pszDeviceName, IntPtr pEndpointFormat, IntPtr MixFormat);
            int GetProcessingPeriod([MarshalAs(UnmanagedType.LPWStr)] string pszDeviceName, int bDefault, IntPtr pmftDefaultPeriod, IntPtr pmftMinimumPeriod);
            int SetProcessingPeriod([MarshalAs(UnmanagedType.LPWStr)] string pszDeviceName, IntPtr pmftPeriod);
            int GetShareMode([MarshalAs(UnmanagedType.LPWStr)] string pszDeviceName, IntPtr pMode);
            int SetShareMode([MarshalAs(UnmanagedType.LPWStr)] string pszDeviceName, IntPtr mode);
            int GetPropertyValue([MarshalAs(UnmanagedType.LPWStr)] string pszDeviceName, ref PROPERTYKEY key, out PROPVARIANT pv);
            int SetPropertyValue([MarshalAs(UnmanagedType.LPWStr)] string pszDeviceName, ref PROPERTYKEY key, ref PROPVARIANT pv);
            [PreserveSig]
            int SetDefaultEndpoint([MarshalAs(UnmanagedType.LPWStr)] string pszDeviceName, int role);
            int SetEndpointVisibility([MarshalAs(UnmanagedType.LPWStr)] string pszDeviceName, int bVisible);
        }

        // ===================== SNAPSHOT & ENUMERATION =====================

        public Dictionary<string, object> GetMediaState()
        {
            var res = new Dictionary<string, object>();
            res["ok"] = true;
            res["speakers"] = EnumerateAudioDevices(0); // eRender
            res["mics"] = EnumerateAudioDevices(1);     // eCapture
            res["cameras"] = EnumerateCameras();
            res["monoAudio"] = ReadMonoAudioEnabled();
            res["micPrivacyAllowed"] = ReadPrivacyAllowed("microphone");
            res["camPrivacyAllowed"] = ReadPrivacyAllowed("webcam");
            res["isAdmin"] = _isAdmin;
            return res;
        }

        private static List<Dictionary<string, object>> EnumerateAudioDevices(int dataFlow)
        {
            var list = new List<Dictionary<string, object>>();
            try
            {
                var enumerator = (IMMDeviceEnumerator)(new MMDeviceEnumeratorCom());

                string defaultMultiId = GetDefaultEndpointId(enumerator, dataFlow, 1); // eMultimedia
                string defaultConsoleId = GetDefaultEndpointId(enumerator, dataFlow, 0); // eConsole
                string defaultCommId = GetDefaultEndpointId(enumerator, dataFlow, 2); // eCommunications
                if (string.IsNullOrEmpty(defaultMultiId)) defaultMultiId = defaultConsoleId;

                IMMDeviceCollection col;
                int hr = enumerator.EnumAudioEndpoints(dataFlow, 1 /* DEVICE_STATE_ACTIVE */, out col);
                if (hr != 0 || col == null) return list;

                uint count = 0;
                col.GetCount(out count);
                for (uint i = 0; i < count; i++)
                {
                    IMMDevice dev;
                    if (col.Item(i, out dev) != 0 || dev == null) continue;

                    string id = "";
                    dev.GetId(out id);
                    if (string.IsNullOrEmpty(id)) continue;

                    string friendlyName = "";
                    string adapterName = "";
                    string descName = "";
                    int channels = 0;
                    int sampleRate = 0;
                    int bitsPerSample = 0;

                    IPropertyStore store;
                    if (dev.OpenPropertyStore(0 /* STGM_READ */, out store) == 0 && store != null)
                    {
                        friendlyName = ReadPropString(store, PKEY_Device_FriendlyName);
                        adapterName = ReadPropString(store, PKEY_DeviceInterface_FriendlyName);
                        descName = ReadPropString(store, PKEY_Device_DeviceDesc);
                        ReadAudioFormat(store, out channels, out sampleRate, out bitsPerSample);
                    }

                    if (string.IsNullOrWhiteSpace(friendlyName))
                        friendlyName = !string.IsNullOrWhiteSpace(descName) ? descName : ("Thiết bị âm thanh #" + (i + 1));

                    int masterPct = 100;
                    int leftPct = 100;
                    int rightPct = 100;
                    bool muted = false;
                    uint epChannels = 0;

                    IAudioEndpointVolume ep = ActivateVolume(dev);
                    if (ep != null)
                    {
                        float master = 1f;
                        ep.GetMasterVolumeLevelScalar(out master);
                        masterPct = ClampPct(master);

                        bool m = false;
                        ep.GetMute(out m);
                        muted = m;

                        ep.GetChannelCount(out epChannels);
                        if (epChannels >= 2)
                        {
                            float cL = master, cR = master;
                            ep.GetChannelVolumeLevelScalar(0, out cL);
                            ep.GetChannelVolumeLevelScalar(1, out cR);
                            leftPct = ClampPct(cL);
                            rightPct = ClampPct(cR);
                        }
                        else
                        {
                            leftPct = masterPct;
                            rightPct = masterPct;
                        }
                    }

                    int peakPct = 0;
                    IAudioMeterInformation meter = ActivateMeter(dev);
                    if (meter != null)
                    {
                        float pk = 0f;
                        if (meter.GetPeakValue(out pk) == 0)
                            peakPct = ClampPct(pk);
                    }

                    if (channels <= 0) channels = epChannels > 0 ? (int)epChannels : (dataFlow == 0 ? 2 : 1);
                    string chLabel = channels == 1 ? "Mono (1 kênh)" : (channels == 2 ? "Stereo (2 kênh)" : (channels + " kênh"));
                    string fmtText = sampleRate > 0
                        ? string.Format("{0} · {1}-bit · {2:0.#} kHz", chLabel, bitsPerSample > 0 ? bitsPerSample : 24, sampleRate / 1000.0)
                        : chLabel;

                    bool isDef = string.Equals(id, defaultMultiId, StringComparison.OrdinalIgnoreCase);
                    bool isComm = string.Equals(id, defaultCommId, StringComparison.OrdinalIgnoreCase);

                    var item = new Dictionary<string, object>
                    {
                        { "id", id },
                        { "name", friendlyName },
                        { "adapter", adapterName ?? "" },
                        { "desc", descName ?? "" },
                        { "isDefault", isDef },
                        { "isCommDefault", isComm },
                        { "volume", masterPct },
                        { "left", leftPct },
                        { "right", rightPct },
                        { "muted", muted },
                        { "peak", peakPct },
                        { "channels", channels },
                        { "sampleRate", sampleRate },
                        { "bitsPerSample", bitsPerSample },
                        { "formatText", fmtText }
                    };
                    list.Add(item);
                }

                // Put Default device first for immediate clarity
                list.Sort((a, b) =>
                {
                    bool ad = Convert.ToBoolean(a["isDefault"]);
                    bool bd = Convert.ToBoolean(b["isDefault"]);
                    if (ad != bd) return ad ? -1 : 1;
                    return string.Compare(Convert.ToString(a["name"]), Convert.ToString(b["name"]), StringComparison.CurrentCultureIgnoreCase);
                });
            }
            catch { }
            return list;
        }

        private static List<Dictionary<string, object>> EnumerateCameras()
        {
            var cams = new List<Dictionary<string, object>>();
            try
            {
                using (var searcher = new ManagementObjectSearcher(
                    "SELECT Name, Manufacturer, Status, PNPDeviceID, PNPClass FROM Win32_PnPEntity WHERE PNPClass='Camera' OR PNPClass='Image'"))
                {
                    foreach (ManagementObject mo in searcher.Get())
                    {
                        string name = Convert.ToString(mo["Name"] ?? "").Trim();
                        string pnpClass = Convert.ToString(mo["PNPClass"] ?? "").Trim();
                        string pnpId = Convert.ToString(mo["PNPDeviceID"] ?? "").Trim();
                        if (string.IsNullOrEmpty(name)) continue;

                        // Exclude scanners/printers under Image class
                        if (string.Equals(pnpClass, "Image", StringComparison.OrdinalIgnoreCase))
                        {
                            string low = name.ToLowerInvariant();
                            if (low.Contains("scanner") || low.Contains("printer") || low.Contains("wia") || low.Contains("fax"))
                                continue;
                        }

                        string maker = Convert.ToString(mo["Manufacturer"] ?? "").Trim();
                        string status = Convert.ToString(mo["Status"] ?? "OK").Trim();
                        bool isIr = name.IndexOf("IR ", StringComparison.OrdinalIgnoreCase) >= 0
                                 || name.IndexOf("Infrared", StringComparison.OrdinalIgnoreCase) >= 0
                                 || name.IndexOf("Hello", StringComparison.OrdinalIgnoreCase) >= 0;

                        cams.Add(new Dictionary<string, object>
                        {
                            { "name", name },
                            { "manufacturer", string.IsNullOrEmpty(maker) ? "Chuẩn UVC Windows" : maker },
                            { "status", status },
                            { "ok", string.Equals(status, "OK", StringComparison.OrdinalIgnoreCase) },
                            { "isIr", isIr },
                            { "connection", pnpId.StartsWith("USB\\", StringComparison.OrdinalIgnoreCase) ? "USB / UVC" : "Internal Bus" }
                        });
                    }
                }
            }
            catch { }
            return cams;
        }

        // ===================== ACTIONS: DEFAULT DEVICE, SPEAKER L/R, MIC VOLUME/MUTE =====================

        public Dictionary<string, object> SetDefaultDevice(Dictionary<string, string> args)
        {
            string id = args != null && args.ContainsKey("id") ? (args["id"] ?? "").Trim() : "";
            string flow = args != null && args.ContainsKey("flow") ? (args["flow"] ?? "render").Trim() : "render";
            if (string.IsNullOrEmpty(id))
                return Fail("Thiếu mã thiết bị âm thanh.");

            try
            {
                object rawPolicy = new PolicyConfigClientCom();
                var pc = rawPolicy as IPolicyConfig;
                if (pc != null)
                {
                    pc.SetDefaultEndpoint(id, 0); // eConsole
                    pc.SetDefaultEndpoint(id, 1); // eMultimedia
                    pc.SetDefaultEndpoint(id, 2); // eCommunications
                }
                else
                {
                    var pcv = rawPolicy as IPolicyConfigVista;
                    if (pcv == null) return Fail("Windows không hỗ trợ giao diện chuyển thiết bị PolicyConfig.");
                    pcv.SetDefaultEndpoint(id, 0);
                    pcv.SetDefaultEndpoint(id, 1);
                    pcv.SetDefaultEndpoint(id, 2);
                }

                var state = GetMediaState();
                state["message"] = flow == "capture"
                    ? "✔ Đã chuyển Microphone thu âm mặc định!"
                    : "✔ Đã chuyển Loa / Thiết bị phát âm thanh mặc định!";
                return state;
            }
            catch (Exception ex)
            {
                return Fail("Không thể đổi thiết bị mặc định: " + ex.Message);
            }
        }

        public Dictionary<string, object> SetSpeakerVolume(Dictionary<string, string> args)
        {
            if (args == null) return Fail("Thiếu tham số điều chỉnh loa.");
            string id = args.ContainsKey("id") ? (args["id"] ?? "").Trim() : "";

            try
            {
                IMMDevice dev = ResolveDevice(0 /* eRender */, id);
                if (dev == null) return Fail("Không tìm thấy thiết bị Loa đang hoạt động.");

                IAudioEndpointVolume ep = ActivateVolume(dev);
                if (ep == null) return Fail("Không mở được bộ điều khiển âm lượng Loa.");

                Guid ctx = Guid.Empty;
                uint chCount = 0;
                ep.GetChannelCount(out chCount);

                if (args.ContainsKey("muted") && !string.IsNullOrEmpty(args["muted"]))
                {
                    bool wantMute = args["muted"] == "1" || string.Equals(args["muted"], "true", StringComparison.OrdinalIgnoreCase);
                    ep.SetMute(wantMute, ref ctx);
                }

                bool hasLeft = args.ContainsKey("left") && !string.IsNullOrEmpty(args["left"]);
                bool hasRight = args.ContainsKey("right") && !string.IsNullOrEmpty(args["right"]);
                bool hasMaster = args.ContainsKey("volume") && !string.IsNullOrEmpty(args["volume"]);
                bool balanceBoth = args.ContainsKey("balanceBoth") && (args["balanceBoth"] == "1" || args["balanceBoth"] == "true");

                if (balanceBoth)
                {
                    float master = 0.8f;
                    ep.GetMasterVolumeLevelScalar(out master);
                    if (hasMaster)
                    {
                        int v;
                        if (int.TryParse(args["volume"], out v))
                            master = ClampScalar(v);
                    }
                    if (chCount >= 2)
                    {
                        ep.SetChannelVolumeLevelScalar(0, master, ref ctx);
                        ep.SetChannelVolumeLevelScalar(1, master, ref ctx);
                    }
                    else
                    {
                        ep.SetMasterVolumeLevelScalar(master, ref ctx);
                    }
                }
                else if (hasLeft || hasRight)
                {
                    float curL = 0.8f, curR = 0.8f;
                    if (chCount >= 2)
                    {
                        ep.GetChannelVolumeLevelScalar(0, out curL);
                        ep.GetChannelVolumeLevelScalar(1, out curR);
                    }
                    else
                    {
                        ep.GetMasterVolumeLevelScalar(out curL);
                        curR = curL;
                    }

                    int lVal, rVal;
                    if (hasLeft && int.TryParse(args["left"], out lVal)) curL = ClampScalar(lVal);
                    if (hasRight && int.TryParse(args["right"], out rVal)) curR = ClampScalar(rVal);

                    if (chCount >= 2)
                    {
                        ep.SetChannelVolumeLevelScalar(0, curL, ref ctx);
                        ep.SetChannelVolumeLevelScalar(1, curR, ref ctx);
                    }
                    else
                    {
                        ep.SetMasterVolumeLevelScalar(Math.Max(curL, curR), ref ctx);
                    }
                }
                else if (hasMaster)
                {
                    int v;
                    if (int.TryParse(args["volume"], out v))
                    {
                        float target = ClampScalar(v);
                        float prevMaster = 0f;
                        ep.GetMasterVolumeLevelScalar(out prevMaster);
                        if (prevMaster < 0.005f && chCount >= 2 && target > 0f)
                        {
                            // If previously zeroed out on both channels, restore balanced L/R
                            ep.SetChannelVolumeLevelScalar(0, target, ref ctx);
                            ep.SetChannelVolumeLevelScalar(1, target, ref ctx);
                        }
                        else
                        {
                            ep.SetMasterVolumeLevelScalar(target, ref ctx);
                        }
                    }
                }

                float outMaster = 0f, outL = 0f, outR = 0f;
                bool outMuted = false;
                ep.GetMasterVolumeLevelScalar(out outMaster);
                ep.GetMute(out outMuted);
                if (chCount >= 2)
                {
                    ep.GetChannelVolumeLevelScalar(0, out outL);
                    ep.GetChannelVolumeLevelScalar(1, out outR);
                }
                else
                {
                    outL = outMaster;
                    outR = outMaster;
                }

                return new Dictionary<string, object>
                {
                    { "ok", true },
                    { "volume", ClampPct(outMaster) },
                    { "left", ClampPct(outL) },
                    { "right", ClampPct(outR) },
                    { "muted", outMuted }
                };
            }
            catch (Exception ex)
            {
                return Fail("Lỗi chỉnh âm lượng Loa: " + ex.Message);
            }
        }

        public Dictionary<string, object> SetMicVolume(Dictionary<string, string> args)
        {
            if (args == null) return Fail("Thiếu tham số điều chỉnh Mic.");
            string id = args.ContainsKey("id") ? (args["id"] ?? "").Trim() : "";

            try
            {
                IMMDevice dev = ResolveDevice(1 /* eCapture */, id);
                if (dev == null) return Fail("Không tìm thấy thiết bị Microphone đang hoạt động.");

                IAudioEndpointVolume ep = ActivateVolume(dev);
                if (ep == null) return Fail("Không mở được bộ điều khiển âm lượng Microphone.");

                Guid ctx = Guid.Empty;
                if (args.ContainsKey("muted") && !string.IsNullOrEmpty(args["muted"]))
                {
                    bool wantMute = args["muted"] == "1" || string.Equals(args["muted"], "true", StringComparison.OrdinalIgnoreCase);
                    ep.SetMute(wantMute, ref ctx);
                }

                if (args.ContainsKey("volume") && !string.IsNullOrEmpty(args["volume"]))
                {
                    int v;
                    if (int.TryParse(args["volume"], out v))
                        ep.SetMasterVolumeLevelScalar(ClampScalar(v), ref ctx);
                }

                float outMaster = 0f;
                bool outMuted = false;
                ep.GetMasterVolumeLevelScalar(out outMaster);
                ep.GetMute(out outMuted);

                return new Dictionary<string, object>
                {
                    { "ok", true },
                    { "volume", ClampPct(outMaster) },
                    { "muted", outMuted }
                };
            }
            catch (Exception ex)
            {
                return Fail("Lỗi chỉnh Microphone: " + ex.Message);
            }
        }

        // ===================== MONO AUDIO, PRIVACY & SYSTEM APPLETS =====================

        public Dictionary<string, object> SetMonoAudio(Dictionary<string, string> args)
        {
            bool on = args != null && args.ContainsKey("on") && (args["on"] == "1" || string.Equals(args["on"], "true", StringComparison.OrdinalIgnoreCase));
            try
            {
                using (var k = Registry.CurrentUser.CreateSubKey(@"Software\Microsoft\Multimedia\Audio"))
                {
                    if (k != null)
                        k.SetValue("AccessibilityMonoMixState", on ? 1 : 0, RegistryValueKind.DWord);
                }
                return new Dictionary<string, object>
                {
                    { "ok", true },
                    { "monoAudio", on },
                    { "message", on ? "✔ Đã bật Âm thanh Mono (Gộp chung kênh Trái + Phải)." : "✔ Đã chuyển về Âm thanh Stereo (Tách riêng Trái / Phải)." }
                };
            }
            catch (Exception ex)
            {
                return Fail("Không đổi được chế độ Mono Audio: " + ex.Message);
            }
        }

        public Dictionary<string, object> SetDevicePrivacy(Dictionary<string, string> args)
        {
            string target = args != null && args.ContainsKey("target") ? (args["target"] ?? "").Trim().ToLowerInvariant() : "";
            bool allow = args != null && args.ContainsKey("allow") && (args["allow"] == "1" || string.Equals(args["allow"], "true", StringComparison.OrdinalIgnoreCase));
            string cap = target == "mic" ? "microphone" : (target == "cam" ? "webcam" : "");
            if (string.IsNullOrEmpty(cap))
                return Fail("Mục quyền riêng tư không hợp lệ.");

            string val = allow ? "Allow" : "Deny";
            string subPath = @"Software\Microsoft\Windows\CurrentVersion\CapabilityAccessManager\ConsentStore\" + cap;
            try
            {
                using (var cu = Registry.CurrentUser.CreateSubKey(subPath))
                {
                    if (cu != null) cu.SetValue("Value", val, RegistryValueKind.String);
                }
                if (_isAdmin)
                {
                    try
                    {
                        using (var lm = Registry.LocalMachine.CreateSubKey(subPath))
                        {
                            if (lm != null) lm.SetValue("Value", val, RegistryValueKind.String);
                        }
                    }
                    catch { }
                }

                string label = target == "mic" ? "Microphone" : "Camera / Webcam";
                return new Dictionary<string, object>
                {
                    { "ok", true },
                    { "allowed", ReadPrivacyAllowed(cap) },
                    { "message", allow
                        ? ("✔ Đã CHO PHÉP các ứng dụng Windows & Trình duyệt sử dụng " + label + "!")
                        : ("🔒 Đã KHÓA quyền truy cập " + label + " trên Windows.") }
                };
            }
            catch (Exception ex)
            {
                return Fail("Không cập nhật được quyền truy cập: " + ex.Message);
            }
        }

        public Dictionary<string, object> OpenMediaSetting(Dictionary<string, string> args)
        {
            string target = args != null && args.ContainsKey("target") ? (args["target"] ?? "").Trim().ToLowerInvariant() : "";
            try
            {
                switch (target)
                {
                    case "sound":
                        StartShell("ms-settings:sound", null);
                        return Ok("Đã mở Cài đặt Âm thanh Windows.");
                    case "mixer":
                        try { StartShell("ms-settings:apps-volume", null); }
                        catch { StartShell("sndvol.exe", null); }
                        return Ok("Đã mở Bộ trộn âm lượng ứng dụng (Volume Mixer).");
                    case "sndvol":
                        StartShell("sndvol.exe", null);
                        return Ok("Đã mở Volume Mixer cổ điển.");
                    case "mmsys_playback":
                        StartShell("control.exe", "mmsys.cpl,,0");
                        return Ok("Đã mở Sound Control Panel (Tab Loa / Playback — chỉnh Bass, Loudness, Spatial Sound).");
                    case "mmsys_recording":
                        StartShell("control.exe", "mmsys.cpl,,1");
                        return Ok("Đã mở Sound Control Panel (Tab Mic / Recording — chỉnh Microphone Boost +10/+20/+30 dB).");
                    case "ease_audio":
                        StartShell("ms-settings:easeofaccess-audio", null);
                        return Ok("Đã mở Cài đặt Trợ năng Âm thanh (Mono Audio).");
                    case "privacy_mic":
                        StartShell("ms-settings:privacy-microphone", null);
                        return Ok("Đã mở Quyền riêng tư Microphone trên Windows.");
                    case "privacy_cam":
                        StartShell("ms-settings:privacy-webcam", null);
                        return Ok("Đã mở Quyền riêng tư Camera trên Windows.");
                    case "camera_settings":
                        try { StartShell("ms-settings:camera", null); }
                        catch { StartShell("ms-settings:privacy-webcam", null); }
                        return Ok("Đã mở Cài đặt Camera Windows.");
                    case "restart_audio":
                        return RestartWindowsAudioService();
                    default:
                        return Fail("Không rõ mục cài đặt cần mở: " + target);
                }
            }
            catch (Exception ex)
            {
                return Fail("Không mở được cài đặt Windows: " + ex.Message);
            }
        }

        private Dictionary<string, object> RestartWindowsAudioService()
        {
            if (!_isAdmin)
                return Fail("Cần chạy quyền Admin (nút góc trên phải) để khởi động lại dịch vụ Windows Audio.");

            try
            {
                using (var sc = new ServiceController("Audiosrv"))
                {
                    if (sc.Status == ServiceControllerStatus.Running)
                    {
                        sc.Stop();
                        sc.WaitForStatus(ServiceControllerStatus.Stopped, TimeSpan.FromSeconds(8));
                    }
                    sc.Start();
                    sc.WaitForStatus(ServiceControllerStatus.Running, TimeSpan.FromSeconds(8));
                }
                return Ok("✔ Đã khởi động lại dịch vụ Âm thanh Windows (Audiosrv) thành công!");
            }
            catch (Exception ex)
            {
                return Fail("Không khởi động lại được dịch vụ Audiosrv: " + ex.Message);
            }
        }

        // ===================== INTERNAL HELPERS =====================

        private static bool ReadMonoAudioEnabled()
        {
            try
            {
                using (var k = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Multimedia\Audio"))
                {
                    if (k != null)
                    {
                        object v = k.GetValue("AccessibilityMonoMixState");
                        if (v != null) return Convert.ToInt32(v) == 1;
                    }
                }
            }
            catch { }
            return false;
        }

        private static bool ReadPrivacyAllowed(string capability)
        {
            string subPath = @"Software\Microsoft\Windows\CurrentVersion\CapabilityAccessManager\ConsentStore\" + capability;
            try
            {
                using (var lm = Registry.LocalMachine.OpenSubKey(subPath))
                {
                    if (lm != null)
                    {
                        string v = Convert.ToString(lm.GetValue("Value") ?? "");
                        if (string.Equals(v, "Deny", StringComparison.OrdinalIgnoreCase))
                            return false;
                    }
                }
                using (var cu = Registry.CurrentUser.OpenSubKey(subPath))
                {
                    if (cu != null)
                    {
                        string v = Convert.ToString(cu.GetValue("Value") ?? "");
                        if (string.Equals(v, "Deny", StringComparison.OrdinalIgnoreCase))
                            return false;
                    }
                }
            }
            catch { }
            return true;
        }

        private static void StartShell(string file, string arguments)
        {
            var psi = new ProcessStartInfo(file) { UseShellExecute = true };
            if (!string.IsNullOrEmpty(arguments))
                psi.Arguments = arguments;
            Process.Start(psi);
        }

        private static IMMDevice ResolveDevice(int dataFlow, string id)
        {
            var enumerator = (IMMDeviceEnumerator)(new MMDeviceEnumeratorCom());
            IMMDevice dev = null;
            if (!string.IsNullOrEmpty(id))
            {
                if (enumerator.GetDevice(id, out dev) == 0 && dev != null)
                    return dev;
            }
            if (enumerator.GetDefaultAudioEndpoint(dataFlow, 1 /* eMultimedia */, out dev) == 0 && dev != null)
                return dev;
            if (enumerator.GetDefaultAudioEndpoint(dataFlow, 0 /* eConsole */, out dev) == 0 && dev != null)
                return dev;
            return null;
        }

        private static string GetDefaultEndpointId(IMMDeviceEnumerator enumerator, int dataFlow, int role)
        {
            try
            {
                IMMDevice dev;
                if (enumerator.GetDefaultAudioEndpoint(dataFlow, role, out dev) == 0 && dev != null)
                {
                    string id;
                    if (dev.GetId(out id) == 0)
                        return id ?? "";
                }
            }
            catch { }
            return "";
        }

        private static IAudioEndpointVolume ActivateVolume(IMMDevice dev)
        {
            try
            {
                Guid iid = new Guid("5CDF2C82-841E-4546-9722-0CF74078229A");
                object obj;
                if (dev.Activate(ref iid, 23 /* CLSCTX_ALL */, IntPtr.Zero, out obj) == 0 && obj != null)
                    return (IAudioEndpointVolume)obj;
            }
            catch { }
            return null;
        }

        private static IAudioMeterInformation ActivateMeter(IMMDevice dev)
        {
            try
            {
                Guid iid = new Guid("C02216F6-8C67-4B5B-9D00-D008E73E0064");
                object obj;
                if (dev.Activate(ref iid, 23 /* CLSCTX_ALL */, IntPtr.Zero, out obj) == 0 && obj != null)
                    return (IAudioMeterInformation)obj;
            }
            catch { }
            return null;
        }

        private static string ReadPropString(IPropertyStore store, PROPERTYKEY key)
        {
            PROPVARIANT pv = new PROPVARIANT();
            try
            {
                if (store.GetValue(ref key, out pv) == 0 && pv.vt == 31 /* VT_LPWSTR */ && pv.ptrVal != IntPtr.Zero)
                    return Marshal.PtrToStringUni(pv.ptrVal) ?? "";
            }
            catch { }
            finally
            {
                try { PropVariantClear(ref pv); } catch { }
            }
            return "";
        }

        private static void ReadAudioFormat(IPropertyStore store, out int channels, out int sampleRate, out int bitsPerSample)
        {
            channels = 0;
            sampleRate = 0;
            bitsPerSample = 0;
            PROPVARIANT pv = new PROPVARIANT();
            try
            {
                PROPERTYKEY key = PKEY_AudioEngine_DeviceFormat;
                if (store.GetValue(ref key, out pv) == 0 && pv.vt == 65 /* VT_BLOB */ && pv.blobSize >= 16 && pv.blobPtr != IntPtr.Zero)
                {
                    ushort tag = (ushort)Marshal.ReadInt16(pv.blobPtr, 0);
                    channels = (ushort)Marshal.ReadInt16(pv.blobPtr, 2);
                    sampleRate = Marshal.ReadInt32(pv.blobPtr, 4);
                    bitsPerSample = (ushort)Marshal.ReadInt16(pv.blobPtr, 14);
                    if (tag == 0xFFFE && pv.blobSize >= 20)
                    {
                        ushort validBits = (ushort)Marshal.ReadInt16(pv.blobPtr, 18);
                        if (validBits > 0 && validBits <= bitsPerSample)
                            bitsPerSample = validBits;
                    }
                }
            }
            catch { }
            finally
            {
                try { PropVariantClear(ref pv); } catch { }
            }
        }

        private static int ClampPct(float scalar)
        {
            int v = (int)Math.Round(scalar * 100.0);
            if (v < 0) return 0;
            if (v > 100) return 100;
            return v;
        }

        private static float ClampScalar(int pct)
        {
            if (pct <= 0) return 0f;
            if (pct >= 100) return 1f;
            return pct / 100f;
        }

        private static Dictionary<string, object> Ok(string msg)
        {
            return new Dictionary<string, object> { { "ok", true }, { "message", msg } };
        }

        private static Dictionary<string, object> Fail(string msg)
        {
            return new Dictionary<string, object> { { "ok", false }, { "message", msg } };
        }
    }
}
