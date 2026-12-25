using System;
using System.Collections.Generic;
using System.Management;
using System.Runtime.InteropServices;
using System.Threading;
using Microsoft.Win32.SafeHandles;

namespace MegaJockey
{
    enum LinkState { Searching, Missing, RawMode, OldDriver, Ready }

    class Status
    {
        public LinkState State;
        public string Version = "";
        public bool AppHasLights;
        public int Step = 255;              // start-up step being played, 255 = finished
        public int[] Lamps = new int[42];   // by lamp number, 0..15
        public ulong Controls;              // bit n = Controls.Names[n] is on
        public int[] Axes = { 0x8000, 0x8000, 0x8000, 0x8000, 0x8000, 0, 0, 0 }; // calibrated, 0..65535, levers rest at 8000h
        public int[] Raw = { 0x8000, 0x8000, 0x8000, 0x8000, 0x8000, 0, 0, 0 };  // as measured, before calibration
        public uint Reports;                // USB reports so far, 4 ms each
        public bool NeedsRestart;           // the controls only take full effect after one
        public bool SecondSet, MouseOn;     // in use right now
        public bool SeparatePad;            // the Xbox controller is a device of its own, so nothing lists it twice
    }

    /// <summary>Talks to the driver's control interface on a thread of its own, so
    /// that the window never waits for USB.</summary>
    class Link : IDisposable
    {
        const int FeatureLength = 255;

        public event Action<Status> StatusChanged = delegate { };
        public event Action<Lights, Controls, Calibration> Loaded = delegate { };
        public event Action<string> Failed = delegate { };

        readonly object gate = new object();
        readonly Dictionary<byte, byte[]> pending = new Dictionary<byte, byte[]>();
        readonly Thread thread;
        volatile bool stop;
        SafeFileHandle handle;
        Calibration calibration;

        public Link() { thread = new Thread(Run) { IsBackground = true, Name = "Controller" }; }
        public void Start() { thread.Start(); }

        public void Dispose()
        {
            stop = true;
            if (thread.IsAlive) thread.Join(1000);
        }

        /// <summary>Queues a report. While a slider moves only the newest values matter,
        /// but a request to save or restart is never dropped.</summary>
        public void Send(byte[] report)
        {
            lock (gate)
            {
                byte[] old;
                if ((report[0] == 3 || report[0] == 4 || report[0] == 6 || report[0] == 15 || report[0] == 16) && pending.TryGetValue(report[0], out old)) report[1] |= old[1];
                pending[report[0]] = report;
            }
        }

        void Run()
        {
            int wait = 0;
            while (!stop)
            {
                if (handle == null)
                {
                    lock (gate) pending.Clear();
                    LinkState state = Open();
                    if (state != LinkState.Ready)
                    {
                        StatusChanged(new Status { State = state });
                        for (wait = 0; wait < 10 && !stop; wait++) Thread.Sleep(100);
                        continue;
                    }
                }
                if (!Flush() || !Poll()) { handle.Dispose(); handle = null; }
                else Thread.Sleep(25);
            }
            if (handle != null) { Flush(); handle.Dispose(); }
        }

        bool Flush()
        {
            List<byte[]> work;
            lock (gate) { work = new List<byte[]>(pending.Values); pending.Clear(); }
            foreach (var r in work)
            {
                bool ok;
                if (r[0] == 2 || r[0] == 17 || r[0] == 18)
                {
                    var b = new byte[22]; // Windows wants the length of the longest
                    r.CopyTo(b, 0);
                    uint n; ok = WriteFile(handle, b, (uint)b.Length, out n, IntPtr.Zero);
                }
                else
                {
                    var b = new byte[FeatureLength];
                    r.CopyTo(b, 0);
                    ok = HidD_SetFeature(handle, b, b.Length);
                }
                if (ok && r[0] == 4) calibration = Calibration.Decode(r);
                if (ok) continue;
                int e = Marshal.GetLastWin32Error();
                if (e != 87) return false;                 // gone, most likely unplugged
                Failed("The driver did not accept that setting."); // ERROR_INVALID_PARAMETER
            }
            return true;
        }

        byte[] Feature(byte id)
        {
            var b = new byte[FeatureLength];
            b[0] = id;
            return HidD_GetFeature(handle, b, b.Length) ? b : null;
        }

        bool Poll()
        {
            var b = Feature(5);
            if (b == null) return false;
            var s = new Status { State = LinkState.Ready, Version = b[1] + "." + b[2], AppHasLights = b[3] != 0, Step = b[4] };
            for (int i = 0; i < 5; i++) s.Controls |= (ulong)b[11 + i] << (8 * i);
            s.Controls &= (1UL << MegaJockey.Controls.FirstGear) - 1;
            s.Reports = BitConverter.ToUInt32(b, 5);
            for (int i = 0; i < 8; i++) s.Axes[i] = calibration.Apply(i, s.Raw[i] = (b[17 + 2 * i] | b[18 + 2 * i] << 8) ^ (i >= 2 && i <= 4 ? 0x8000 : 0)); // these three are signed
            int gear = (sbyte)b[34];
            if (gear < 0 || gear > 0 && gear <= 5) s.Controls |= 1UL << (MegaJockey.Controls.FirstGear + (gear < 0 ? gear + 2 : gear + 1));
            s.Controls |= 1UL << (MegaJockey.Controls.FirstTuner + (b[33] & 15));
            s.NeedsRestart = b[57] != 0;
            s.SecondSet = (b[58] & 1) != 0; s.MouseOn = (b[58] & 2) != 0; s.SeparatePad = (b[58] & 8) != 0;
            for (int lamp = 4; lamp < 42; lamp++) s.Lamps[lamp] = b[35 + lamp / 2 - 2] >> (lamp % 2 * 4) & 15;
            StatusChanged(s);
            return true;
        }

        LinkState Open()
        {
            bool old = false;
            Guid guid;
            HidD_GetHidGuid(out guid);
            IntPtr set = SetupDiGetClassDevs(ref guid, null, IntPtr.Zero, 0x12);
            try
            {
                var itf = new InterfaceData { Size = Marshal.SizeOf(typeof(InterfaceData)) };
                for (uint i = 0; SetupDiEnumDeviceInterfaces(set, IntPtr.Zero, ref guid, i, ref itf); i++)
                {
                    var detail = new InterfaceDetail { Size = IntPtr.Size == 8 ? 8 : 6 };
                    if (!SetupDiGetDeviceInterfaceDetail(set, ref itf, ref detail, Marshal.SizeOf(detail), IntPtr.Zero, IntPtr.Zero)) continue;
                    if (detail.Path.IndexOf("vid_0a7b&pid_d000", StringComparison.OrdinalIgnoreCase) < 0) continue;
                    var h = CreateFile(detail.Path, 0xC0000000, 3, IntPtr.Zero, 3, 0, IntPtr.Zero);
                    if (h.IsInvalid) { h.Dispose(); continue; }
                    Caps caps;
                    if (!GetCaps(h, out caps) || caps.UsagePage != 0xFF00) { h.Dispose(); continue; }
                    if (caps.FeatureLength != FeatureLength) { h.Dispose(); old = true; continue; }
                    handle = h;
                    byte[] settings = Feature(3), profile = Feature(6), map = Feature(8), travel = Feature(4), layer = Feature(11), macros = Feature(12), curves = Feature(15), show = Feature(16);
                    if (travel != null && settings != null && profile != null && map != null && layer != null && macros != null && curves != null && show != null)
                    {
                        calibration = Calibration.Decode(travel);
                        Loaded(Lights.Decode(settings, profile, show), Controls.Decode(map, layer, macros, curves), calibration.Clone());
                        return LinkState.Ready;
                    }
                    old |= map != null && layer == null; // driver 0.4 or older
                    handle.Dispose();
                    handle = null;
                }
            }
            finally { SetupDiDestroyDeviceInfoList(set); }
            return old ? LinkState.OldDriver : IsRaw() ? LinkState.RawMode : LinkState.Missing;
        }

        static bool IsRaw()
        {
            try
            {
                using (var q = new ManagementObjectSearcher("SELECT Service FROM Win32_PnPEntity WHERE DeviceID LIKE 'USB\\\\VID_0A7B&PID[_]D000%'"))
                using (var found = q.Get())
                    foreach (var o in found) return "WinUSB".Equals(o["Service"] as string, StringComparison.OrdinalIgnoreCase);
            }
            catch (ManagementException) { }
            catch (COMException) { }
            return false;
        }

        static bool GetCaps(SafeFileHandle h, out Caps caps)
        {
            IntPtr pre;
            caps = new Caps();
            if (!HidD_GetPreparsedData(h, out pre)) return false;
            HidP_GetCaps(pre, out caps);
            HidD_FreePreparsedData(pre);
            return true;
        }

        [StructLayout(LayoutKind.Sequential)]
        struct InterfaceData { public int Size; public Guid Class; public int Flags; public IntPtr Reserved; }
        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode, Pack = 1)]
        struct InterfaceDetail { public int Size; [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 512)] public string Path; }
        [StructLayout(LayoutKind.Sequential)]
        struct Caps
        {
            public ushort Usage, UsagePage, InputLength, OutputLength, FeatureLength;
            [MarshalAs(UnmanagedType.ByValArray, SizeConst = 27)] public ushort[] Rest;
        }
        [DllImport("hid.dll")] static extern void HidD_GetHidGuid(out Guid g);
        [DllImport("hid.dll", SetLastError = true)] static extern bool HidD_GetFeature(SafeFileHandle h, byte[] b, int n);
        [DllImport("hid.dll", SetLastError = true)] static extern bool HidD_SetFeature(SafeFileHandle h, byte[] b, int n);
        [DllImport("hid.dll")] static extern bool HidD_GetPreparsedData(SafeFileHandle h, out IntPtr p);
        [DllImport("hid.dll")] static extern bool HidD_FreePreparsedData(IntPtr p);
        [DllImport("hid.dll")] static extern int HidP_GetCaps(IntPtr p, out Caps c);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        static extern SafeFileHandle CreateFile(string name, uint access, uint share, IntPtr sec, uint how, uint flags, IntPtr template);
        [DllImport("kernel32.dll", SetLastError = true)]
        static extern bool WriteFile(SafeFileHandle h, byte[] b, uint n, out uint written, IntPtr overlapped);
        [DllImport("setupapi.dll", CharSet = CharSet.Unicode)]
        static extern IntPtr SetupDiGetClassDevs(ref Guid g, string e, IntPtr w, int flags);
        [DllImport("setupapi.dll")]
        static extern bool SetupDiEnumDeviceInterfaces(IntPtr set, IntPtr dev, ref Guid g, uint i, ref InterfaceData d);
        [DllImport("setupapi.dll", CharSet = CharSet.Unicode)]
        static extern bool SetupDiGetDeviceInterfaceDetail(IntPtr set, ref InterfaceData d, ref InterfaceDetail detail, int n, IntPtr need, IntPtr info);
        [DllImport("setupapi.dll")] static extern bool SetupDiDestroyDeviceInfoList(IntPtr set);
    }
}
