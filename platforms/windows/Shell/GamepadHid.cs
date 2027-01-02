// MIT License - Copyright (c) 2026 Psylaunch contributors
// Clean-room Windows XInput (1.4 -> 1.3 -> 9.1.0) and overlapped Sony/Nintendo HID reader.
using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Threading;
using Microsoft.Win32.SafeHandles;

namespace Psylaunch.Shell
{
    static class GamepadHid
    {
        [StructLayout(LayoutKind.Sequential)]
        struct XINPUT_STATE
        {
            public uint dwPacketNumber;
            public ushort wButtons;
            public byte bLeftTrigger, bRightTrigger;
            public short sThumbLX, sThumbLY, sThumbRX, sThumbRY;
        }

        [StructLayout(LayoutKind.Sequential)]
        struct SP_DEVICE_INTERFACE_DATA
        {
            public int cbSize;
            public Guid InterfaceClassGuid;
            public int Flags;
            public IntPtr Reserved;
        }

        [StructLayout(LayoutKind.Sequential)]
        struct HIDP_CAPS
        {
            public ushort Usage;
            public ushort UsagePage;
            public ushort InputReportByteLength;
            public ushort OutputReportByteLength;
            public ushort FeatureReportByteLength;
            [MarshalAs(UnmanagedType.ByValArray, SizeConst = 17)]
            public ushort[] Reserved;
            public ushort NumberLinkCollectionNodes;
            public ushort NumberInputButtonCaps;
            public ushort NumberInputValueCaps;
            public ushort NumberInputDataIndices;
            public ushort NumberOutputButtonCaps;
            public ushort NumberOutputValueCaps;
            public ushort NumberOutputDataIndices;
            public ushort NumberFeatureButtonCaps;
            public ushort NumberFeatureValueCaps;
            public ushort NumberFeatureDataIndices;
        }

        [StructLayout(LayoutKind.Sequential)]
        struct HIDD_ATTRIBUTES
        {
            public int Size;
            public ushort VendorID;
            public ushort ProductID;
            public ushort VersionNumber;
        }

        const int DIGCF_PRESENT = 0x02;
        const int DIGCF_DEVICEINTERFACE = 0x10;
        const uint GENERIC_READ = 0x80000000;
        const uint GENERIC_WRITE = 0x40000000;
        const uint FILE_SHARE_READ = 1;
        const uint FILE_SHARE_WRITE = 2;
        const uint OPEN_EXISTING = 3;
        const uint FILE_FLAG_OVERLAPPED = 0x40000000;
        const int ERROR_IO_PENDING = 997;
        const long HID_STALE_MS = 3000;

        [DllImport("xinput1_4.dll", EntryPoint = "XInputGetState")]
        static extern uint XInputGetState14(uint index, out XINPUT_STATE state);

        [DllImport("xinput1_3.dll", EntryPoint = "XInputGetState")]
        static extern uint XInputGetState13(uint index, out XINPUT_STATE state);

        [DllImport("xinput9_1_0.dll", EntryPoint = "XInputGetState")]
        static extern uint XInputGetState91(uint index, out XINPUT_STATE state);

        [DllImport("hid.dll")]
        static extern void HidD_GetHidGuid(out Guid hidGuid);

        [DllImport("hid.dll")]
        static extern bool HidD_GetAttributes(SafeFileHandle hidDeviceObject, ref HIDD_ATTRIBUTES attributes);

        [DllImport("hid.dll")]
        static extern bool HidD_GetPreparsedData(SafeFileHandle hidDeviceObject, out IntPtr preparsedData);

        [DllImport("hid.dll")]
        static extern bool HidD_FreePreparsedData(IntPtr preparsedData);

        [DllImport("hidparse.dll")]
        static extern int HidP_GetCaps(IntPtr preparsedData, out HIDP_CAPS capabilities);

        [DllImport("setupapi.dll", CharSet = CharSet.Ansi, SetLastError = true)]
        static extern IntPtr SetupDiGetClassDevsA(ref Guid classGuid, IntPtr enumerator, IntPtr hwndParent, int flags);

        [DllImport("setupapi.dll", SetLastError = true)]
        static extern bool SetupDiEnumDeviceInterfaces(IntPtr deviceInfoSet, IntPtr deviceInfoData, ref Guid interfaceClassGuid, uint memberIndex, ref SP_DEVICE_INTERFACE_DATA deviceInterfaceData);

        [DllImport("setupapi.dll", CharSet = CharSet.Ansi, SetLastError = true)]
        static extern bool SetupDiGetDeviceInterfaceDetailA(IntPtr deviceInfoSet, ref SP_DEVICE_INTERFACE_DATA deviceInterfaceData, IntPtr deviceInterfaceDetailData, int deviceInterfaceDetailDataSize, out int requiredSize, IntPtr deviceInfoData);

        [DllImport("setupapi.dll", SetLastError = true)]
        static extern bool SetupDiDestroyDeviceInfoList(IntPtr deviceInfoSet);

        [DllImport("kernel32.dll", CharSet = CharSet.Ansi, SetLastError = true)]
        static extern SafeFileHandle CreateFileA(string fileName, uint desiredAccess, uint shareMode, IntPtr securityAttributes, uint creationDisposition, uint flagsAndAttributes, IntPtr templateFile);

        [DllImport("kernel32.dll", SetLastError = true)]
        static extern bool ReadFile(SafeFileHandle handle, IntPtr buffer, uint bytesToRead, out uint bytesRead, ref NativeOverlapped overlapped);

        [DllImport("kernel32.dll", SetLastError = true)]
        static extern bool WriteFile(SafeFileHandle handle, IntPtr buffer, uint bytesToWrite, out uint bytesWritten, ref NativeOverlapped overlapped);

        [DllImport("kernel32.dll", SetLastError = true)]
        static extern bool GetOverlappedResult(SafeFileHandle handle, ref NativeOverlapped overlapped, out uint bytesTransferred, bool wait);

        [DllImport("kernel32.dll", SetLastError = true)]
        static extern bool CancelIo(SafeFileHandle handle);

        static readonly object _lock = new object();
        static Thread _hidThread;
        static volatile bool _stop;
        static volatile bool _started;
        static bool _hidConnected;
        static bool _hidIsEventDriven;
        static long _hidLastReportMs;
        static string _hidStyle = "none";
        static string _hidName = "";
        static HashSet<string> _hidNavButtons = new HashSet<string>(StringComparer.Ordinal);
        static List<string> _hidCanonicalButtons = new List<string>();
        static float _hidLX;
        static float _hidLY;

        public static void Start()
        {
            lock (_lock)
            {
                if (_started) return;
                _started = true;
                _stop = false;
                _hidThread = new Thread(HidReaderLoop) { IsBackground = true, Name = "PsylaunchHidReader" };
                _hidThread.Start();
            }
        }

        public static void Stop()
        {
            lock (_lock)
            {
                _stop = true;
                _started = false;
            }
        }

        static bool TryGetXInputState(uint index, out XINPUT_STATE state)
        {
            try
            {
                return XInputGetState14(index, out state) == 0;
            }
            catch (DllNotFoundException) { }
            catch (EntryPointNotFoundException) { }
            catch (Exception)
            {
                state = default(XINPUT_STATE);
                return false;
            }

            try
            {
                return XInputGetState13(index, out state) == 0;
            }
            catch (DllNotFoundException) { }
            catch (EntryPointNotFoundException) { }
            catch (Exception)
            {
                state = default(XINPUT_STATE);
                return false;
            }

            try
            {
                return XInputGetState91(index, out state) == 0;
            }
            catch (Exception)
            {
                state = default(XINPUT_STATE);
                return false;
            }
        }

        public static bool TryPollXInput(out ControllerState navState, out List<string> canonicalButtons)
        {
            var nav = new HashSet<string>(StringComparer.Ordinal);
            var canon = new List<string>();
            double lx = 0.0;
            double ly = 0.0;
            bool connected = false;
            uint firstSlot = 0;

            for (uint i = 0; i < 4; i++)
            {
                XINPUT_STATE st;
                if (!TryGetXInputState(i, out st)) continue;
                if (!connected) firstSlot = i;
                connected = true;

                ushort b = st.wButtons;
                if ((b & 0x0001) != 0) { nav.Add("up"); AddUnique(canon, "GamepadDpadUp"); }
                if ((b & 0x0002) != 0) { nav.Add("down"); AddUnique(canon, "GamepadDpadDown"); }
                if ((b & 0x0004) != 0) { nav.Add("left"); AddUnique(canon, "GamepadDpadLeft"); }
                if ((b & 0x0008) != 0) { nav.Add("right"); AddUnique(canon, "GamepadDpadRight"); }
                if ((b & 0x0010) != 0) { nav.Add("start"); AddUnique(canon, "GamepadStart"); }
                if ((b & 0x0020) != 0) { nav.Add("select"); AddUnique(canon, "GamepadSelect"); }
                if ((b & 0x0040) != 0) AddUnique(canon, "GamepadL3");
                if ((b & 0x0080) != 0) AddUnique(canon, "GamepadR3");
                if ((b & 0x0100) != 0) { nav.Add("lb"); AddUnique(canon, "GamepadL1"); }
                if ((b & 0x0200) != 0) { nav.Add("rb"); AddUnique(canon, "GamepadR1"); }
                if ((b & 0x1000) != 0) { nav.Add("a"); AddUnique(canon, "GamepadSouth"); }
                if ((b & 0x2000) != 0) { nav.Add("b"); AddUnique(canon, "GamepadEast"); }
                if ((b & 0x4000) != 0) AddUnique(canon, "GamepadWest");
                if ((b & 0x8000) != 0) AddUnique(canon, "GamepadNorth");
                if (st.bLeftTrigger > 30) AddUnique(canon, "GamepadL2");
                if (st.bRightTrigger > 30) AddUnique(canon, "GamepadR2");

                double nx = st.sThumbLX / 32768.0;
                double ny = -st.sThumbLY / 32768.0;
                if (Math.Abs(nx) > Math.Abs(lx)) lx = nx;
                if (Math.Abs(ny) > Math.Abs(ly)) ly = ny;
            }

            if (!connected)
            {
                navState = null;
                canonicalButtons = null;
                return false;
            }

            string name = "Xbox Controller (Slot " + (firstSlot + 1) + ")";
            navState = new ControllerState(true, nav, lx, ly, "xbox", name);
            canonicalButtons = canon;
            return true;
        }

        public static bool TryPollHid(out ControllerState navState, out List<string> canonicalButtons)
        {
            if (!_started) Start();
            lock (_lock)
            {
                if (_hidConnected)
                {
                    long ageMs = unchecked((uint)Environment.TickCount - (uint)_hidLastReportMs);
                    if (!_hidIsEventDriven && ageMs > HID_STALE_MS)
                    {
                        ClearHidLocked();
                    }
                    else
                    {
                        navState = new ControllerState(
                            true,
                            new HashSet<string>(_hidNavButtons, StringComparer.Ordinal),
                            _hidLX,
                            _hidLY,
                            _hidStyle,
                            _hidName);
                        canonicalButtons = new List<string>(_hidCanonicalButtons);
                        return true;
                    }
                }
            }
            navState = null;
            canonicalButtons = null;
            return false;
        }

        static void AddUnique(List<string> list, string value)
        {
            if (!list.Contains(value)) list.Add(value);
        }

        static void ClearHidLocked()
        {
            _hidConnected = false;
            _hidIsEventDriven = false;
            _hidStyle = "none";
            _hidName = "";
            _hidNavButtons = new HashSet<string>(StringComparer.Ordinal);
            _hidCanonicalButtons = new List<string>();
            _hidLX = 0f;
            _hidLY = 0f;
        }

        static bool IsGamePadHandle(SafeFileHandle handle, out ushort inputReportLength, out bool capsKnown)
        {
            inputReportLength = 0;
            capsKnown = false;
            IntPtr ppd = IntPtr.Zero;
            try
            {
                if (!HidD_GetPreparsedData(handle, out ppd) || ppd == IntPtr.Zero)
                    return false;
                HIDP_CAPS caps;
                if (HidP_GetCaps(ppd, out caps) != 0x00110000)
                    return false;
                capsKnown = true;
                inputReportLength = caps.InputReportByteLength;
                return ControllerHid.IsGamepadUsage(caps.UsagePage, caps.Usage);
            }
            catch (Exception) { return false; }
            finally
            {
                if (ppd != IntPtr.Zero)
                {
                    try { HidD_FreePreparsedData(ppd); } catch (Exception) { }
                }
            }
        }

        static List<string> FindSupportedDevicePaths()
        {
            var results = new List<string>();
            var nintendo = new List<string>();
            IntPtr devs = IntPtr.Zero;
            try
            {
                Guid hidGuid;
                HidD_GetHidGuid(out hidGuid);
                devs = SetupDiGetClassDevsA(ref hidGuid, IntPtr.Zero, IntPtr.Zero, DIGCF_PRESENT | DIGCF_DEVICEINTERFACE);
                if (devs == IntPtr.Zero || devs == new IntPtr(-1)) return results;

                var ifdata = new SP_DEVICE_INTERFACE_DATA();
                ifdata.cbSize = Marshal.SizeOf(typeof(SP_DEVICE_INTERFACE_DATA));
                int detailSize = 2048;
                IntPtr detailBuf = Marshal.AllocHGlobal(detailSize);
                try
                {
                    for (uint i = 0; SetupDiEnumDeviceInterfaces(devs, IntPtr.Zero, ref hidGuid, i, ref ifdata); i++)
                    {
                        Marshal.WriteInt32(detailBuf, IntPtr.Size == 8 ? 8 : 5);
                        int required;
                        if (!SetupDiGetDeviceInterfaceDetailA(devs, ref ifdata, detailBuf, detailSize, out required, IntPtr.Zero))
                            continue;
                        string devPath = Marshal.PtrToStringAnsi(IntPtr.Add(detailBuf, 4));
                        if (ControllerHid.IsSonyDevicePath(devPath))
                            results.Add(devPath);
                        else if (ControllerHid.IsNintendoDevicePath(devPath))
                            nintendo.Add(devPath);
                    }
                }
                finally
                {
                    Marshal.FreeHGlobal(detailBuf);
                }
            }
            catch (Exception) { }
            finally
            {
                if (devs != IntPtr.Zero && devs != new IntPtr(-1))
                    SetupDiDestroyDeviceInfoList(devs);
            }
            results.AddRange(nintendo);
            return results;
        }

        static SafeFileHandle OpenSupportedDevice(out string chosenPath, out ushort chosenVid, out ushort chosenPid, out ushort chosenInputLen)
        {
            chosenPath = null;
            chosenVid = 0;
            chosenPid = 0;
            chosenInputLen = 0;

            var paths = FindSupportedDevicePaths();
            SafeFileHandle fallback = null;
            string fallbackPath = null;
            ushort fallbackVid = 0;
            ushort fallbackPid = 0;
            ushort fallbackInputLen = 0;

            foreach (string path in paths)
            {
                SafeFileHandle probe = null;
                ushort vid = ControllerHid.IsNintendoDevicePath(path) ? ControllerHid.VendorNintendo : ControllerHid.VendorSony;
                ushort pid = 0;
                try
                {
                    probe = CreateFileA(path, 0, FILE_SHARE_READ | FILE_SHARE_WRITE, IntPtr.Zero, OPEN_EXISTING, 0, IntPtr.Zero);
                    if (probe != null && !probe.IsInvalid)
                    {
                        var attr = new HIDD_ATTRIBUTES { Size = Marshal.SizeOf(typeof(HIDD_ATTRIBUTES)) };
                        if (HidD_GetAttributes(probe, ref attr))
                        {
                            bool isDs;
                            bool validSony = attr.VendorID == ControllerHid.VendorSony && ControllerHid.IsKnownSonyPid(attr.ProductID, out isDs);
                            bool validNintendo = attr.VendorID == ControllerHid.VendorNintendo && ControllerHid.IsKnownNintendoPid(attr.ProductID);
                            if (!validSony && !validNintendo)
                            {
                                probe.Dispose();
                                continue;
                            }
                            vid = attr.VendorID;
                            pid = attr.ProductID;
                        }
                    }
                }
                catch (Exception) { }
                finally
                {
                    if (probe != null) probe.Dispose();
                }

                SafeFileHandle handle = null;
                try
                {
                    handle = CreateFileA(path, GENERIC_READ | GENERIC_WRITE, FILE_SHARE_READ | FILE_SHARE_WRITE, IntPtr.Zero, OPEN_EXISTING, FILE_FLAG_OVERLAPPED, IntPtr.Zero);
                    if (handle == null || handle.IsInvalid)
                    {
                        if (handle != null) handle.Dispose();
                        handle = CreateFileA(path, GENERIC_READ, FILE_SHARE_READ | FILE_SHARE_WRITE, IntPtr.Zero, OPEN_EXISTING, FILE_FLAG_OVERLAPPED, IntPtr.Zero);
                    }
                    if (handle == null || handle.IsInvalid)
                    {
                        if (handle != null) handle.Dispose();
                        continue;
                    }
                    ushort inputLen;
                    bool capsKnown;
                    if (IsGamePadHandle(handle, out inputLen, out capsKnown))
                    {
                        if (fallback != null) fallback.Dispose();
                        chosenPath = path;
                        chosenVid = vid;
                        chosenPid = pid;
                        chosenInputLen = inputLen;
                        return handle;
                    }
                    if (capsKnown)
                    {
                        handle.Dispose();
                        continue;
                    }
                    if (fallback == null)
                    {
                        fallback = handle;
                        fallbackPath = path;
                        fallbackVid = vid;
                        fallbackPid = pid;
                        fallbackInputLen = inputLen;
                    }
                    else
                    {
                        handle.Dispose();
                    }
                }
                catch (Exception)
                {
                    if (handle != null) handle.Dispose();
                }
            }

            chosenPath = fallbackPath;
            chosenVid = fallbackVid;
            chosenPid = fallbackPid;
            chosenInputLen = fallbackInputLen;
            return fallback;
        }

        static void SendUsbPacketBestEffort(SafeFileHandle handle, ManualResetEvent ev, byte[] packet)
        {
            IntPtr mem = Marshal.AllocHGlobal(packet.Length);
            try
            {
                Marshal.Copy(packet, 0, mem, packet.Length);
                ev.Reset();
                var ov = new NativeOverlapped { EventHandle = ev.SafeWaitHandle.DangerousGetHandle() };
                uint written;
                if (!WriteFile(handle, mem, (uint)packet.Length, out written, ref ov))
                {
                    int err = Marshal.GetLastWin32Error();
                    if (err == ERROR_IO_PENDING)
                    {
                        if (!ev.WaitOne(50))
                        {
                            CancelIo(handle);
                            uint dummy;
                            GetOverlappedResult(handle, ref ov, out dummy, true);
                        }
                        else
                        {
                            uint dummy;
                            GetOverlappedResult(handle, ref ov, out dummy, false);
                        }
                    }
                }
            }
            catch (Exception) { }
            finally
            {
                Marshal.FreeHGlobal(mem);
            }
        }

        static void HidReaderLoop()
        {
            var buf = new byte[1024];
            IntPtr rawBuf = Marshal.AllocHGlobal(buf.Length);
            try
            {
                using (var ev = new ManualResetEvent(false))
                {
                    while (!_stop)
                    {
                        string path;
                        ushort vid;
                        ushort pid;
                        ushort inputLen;
                        SafeFileHandle handle = OpenSupportedDevice(out path, out vid, out pid, out inputLen);
                        if (handle == null || handle.IsInvalid || string.IsNullOrEmpty(path))
                        {
                            if (handle != null) handle.Dispose();
                            lock (_lock) ClearHidLocked();
                            for (int i = 0; i < 4 && !_stop; i++) Thread.Sleep(250);
                            continue;
                        }

                        try
                        {
                            bool isNintendo = vid == ControllerHid.VendorNintendo || ControllerHid.IsNintendoDevicePath(path);
                            bool isBt = ControllerHid.IsBluetoothPath(path);
                            bool isDs = !isNintendo && (pid != 0 ? (pid == 0x0CE6 || pid == 0x0DF2) : ControllerHid.IsDualSensePath(path));
                            string name = isNintendo ? ControllerHid.NintendoDeviceName(path) : ControllerHid.SonyDeviceName(path);

                            if (isNintendo && pid == 0x2009 && !isBt)
                            {
                                var hs1 = new byte[64]; hs1[0] = 0x80; hs1[1] = 0x02;
                                var hs2 = new byte[64]; hs2[0] = 0x80; hs2[1] = 0x04;
                                SendUsbPacketBestEffort(handle, ev, hs1);
                                SendUsbPacketBestEffort(handle, ev, hs2);
                            }

                            uint readLen = (inputLen > 0 && inputLen <= buf.Length) ? (uint)inputLen : (uint)buf.Length;
                            int lastReportTick = Environment.TickCount;
                            bool eventDriven = false;

                            while (!_stop)
                            {
                                ev.Reset();
                                var ov = new NativeOverlapped { EventHandle = ev.SafeWaitHandle.DangerousGetHandle() };
                                uint read;
                                bool okIo = ReadFile(handle, rawBuf, readLen, out read, ref ov);
                                if (!okIo)
                                {
                                    int err = Marshal.GetLastWin32Error();
                                    if (err == ERROR_IO_PENDING)
                                    {
                                        bool signaled = false;
                                        while (!_stop)
                                        {
                                            if (ev.WaitOne(250)) { signaled = true; break; }
                                            if (!eventDriven)
                                            {
                                                long idleMs = unchecked((uint)Environment.TickCount - (uint)lastReportTick);
                                                if (idleMs >= HID_STALE_MS) break;
                                            }
                                        }
                                        if (!signaled)
                                        {
                                            CancelIo(handle);
                                            uint dummy;
                                            GetOverlappedResult(handle, ref ov, out dummy, true);
                                            if (_stop) break;
                                            if (!eventDriven)
                                            {
                                                long idleMs = unchecked((uint)Environment.TickCount - (uint)lastReportTick);
                                                if (idleMs >= HID_STALE_MS) break;
                                            }
                                            continue;
                                        }
                                        if (!GetOverlappedResult(handle, ref ov, out read, false) || read == 0)
                                            break;
                                    }
                                    else
                                    {
                                        break;
                                    }
                                }
                                else if (read == 0)
                                {
                                    break;
                                }

                                int count = (int)Math.Min(read, (uint)buf.Length);
                                Marshal.Copy(rawBuf, buf, 0, count);
                                HidPadReport report;
                                bool parsed = isNintendo
                                    ? ControllerHid.ParseNintendoReport(buf, count, out report)
                                    : ControllerHid.ParseSonyReport(buf, count, isDs, isBt, out report);
                                if (parsed && report != null)
                                {
                                    lastReportTick = Environment.TickCount;
                                    // Switch simple HID report 0x3F only fires on state changes, so do not expire idle connections.
                                    eventDriven = isNintendo && count > 0 && buf[0] == 0x3F;
                                    lock (_lock)
                                    {
                                        _hidConnected = true;
                                        _hidIsEventDriven = eventDriven;
                                        _hidLastReportMs = lastReportTick;
                                        _hidStyle = report.Style;
                                        _hidName = name;
                                        _hidNavButtons = report.NavButtons;
                                        _hidCanonicalButtons = report.CanonicalButtons;
                                        _hidLX = report.LX;
                                        _hidLY = report.LY;
                                    }
                                }
                            }
                        }
                        catch (Exception) { }
                        finally
                        {
                            handle.Dispose();
                            lock (_lock) ClearHidLocked();
                        }
                        for (int i = 0; i < 2 && !_stop; i++) Thread.Sleep(250);
                    }
                }
            }
            finally
            {
                Marshal.FreeHGlobal(rawBuf);
            }
        }
    }
}
