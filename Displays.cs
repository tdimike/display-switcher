using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;

namespace DisplaySwitcher
{
    public class Mode { public int W, H, Hz; }

    public class Monitor
    {
        public string Device;      // \\.\DISPLAY1
        public string Name;
        public bool Primary;
        public int X;
        public Mode Current;
        public List<Mode> Modes = new List<Mode>();
        public int Zoom;           // percent, 0 if Windows did not report it
        public int RecommendedZoom;
        public List<int> Zooms = new List<int>();
        internal Native.LUID Adapter;
        internal uint SourceId;
    }

    // Display state captured before a trial change, so it can be put back.
    public class Snapshot { internal Dictionary<string, Native.DEVMODE> Modes = new Dictionary<string, Native.DEVMODE>(); }

    public static class Displays
    {
        // Windows only offers these steps; the API works in offsets from the recommended one.
        static readonly int[] Steps = { 100, 125, 150, 175, 200, 225, 250, 300, 350, 400, 450, 500 };

        public static List<Monitor> GetAll()
        {
            var result = new List<Monitor>();
            foreach (var p in ActivePaths())
            {
                var src = new Native.SOURCE_NAME();
                src.header = Native.Header(1, Marshal.SizeOf(typeof(Native.SOURCE_NAME)), p.srcAdapter, p.srcId);
                if (Native.DisplayConfigGetDeviceInfo(ref src) != 0) continue;

                var tgt = new Native.TARGET_NAME();
                tgt.header = Native.Header(2, Marshal.SizeOf(typeof(Native.TARGET_NAME)), p.tgtAdapter, p.tgtId);
                string name = Native.DisplayConfigGetDeviceInfo(ref tgt) == 0 ? tgt.friendlyName : "";
                if (string.IsNullOrEmpty(name)) name = "Built-in or generic display";

                var same = result.FirstOrDefault(m => m.Device == src.gdiName);
                if (same != null) { same.Name += " + " + name; continue; } // duplicated screens share one source

                Native.DEVMODE dm;
                if (!Current(src.gdiName, out dm)) continue;
                var mon = new Monitor
                {
                    Device = src.gdiName, Name = name, X = dm.x, Primary = dm.x == 0 && dm.y == 0,
                    Current = new Mode { W = dm.width, H = dm.height, Hz = dm.hz },
                    Adapter = p.srcAdapter, SourceId = p.srcId
                };
                ReadModes(mon);
                ReadZoom(mon);
                result.Add(mon);
            }
            return result.OrderBy(m => m.X).ToList();
        }

        public static bool SetZoom(Monitor m, int percent)
        {
            int rec = Array.IndexOf(Steps, m.RecommendedZoom), want = Array.IndexOf(Steps, percent);
            if (rec < 0 || want < 0) return false;
            var s = new Native.DPI_SET();
            s.header = Native.Header(-4, Marshal.SizeOf(typeof(Native.DPI_SET)), m.Adapter, m.SourceId);
            s.rel = want - rec;
            return Native.DisplayConfigSetDeviceInfo(ref s) == 0;
        }

        public static Snapshot Capture()
        {
            var s = new Snapshot();
            foreach (var m in GetAll()) { Native.DEVMODE dm; if (Current(m.Device, out dm)) s.Modes[m.Device] = dm; }
            return s;
        }

        // Applies only; Keep() saves it, so it also survives a restart.
        public static bool TryMode(Monitor m, Mode mode)
        {
            Native.DEVMODE dm;
            if (!Current(m.Device, out dm)) return false;
            dm.width = mode.W; dm.height = mode.H; dm.hz = mode.Hz;
            dm.fields = Native.DM_WIDTH | Native.DM_HEIGHT | Native.DM_HZ;
            if (Native.ChangeDisplaySettingsEx(m.Device, ref dm, IntPtr.Zero, Native.CDS_TEST, IntPtr.Zero) != 0) return false;
            return Native.ChangeDisplaySettingsEx(m.Device, ref dm, IntPtr.Zero, 0, IntPtr.Zero) == 0;
        }

        public static bool Keep() { return Save(Capture()); }

        public static bool Revert(Snapshot s)
        {
            Save(s);
            return Matches(s);
        }

        static bool Save(Snapshot s)
        {
            bool ok = true;
            foreach (var kv in s.Modes)
            {
                var dm = kv.Value;
                dm.fields = Native.DM_WIDTH | Native.DM_HEIGHT | Native.DM_HZ | Native.DM_POSITION;
                ok &= Native.ChangeDisplaySettingsEx(kv.Key, ref dm, IntPtr.Zero,
                    Native.CDS_UPDATEREGISTRY | Native.CDS_NORESET, IntPtr.Zero) == 0;
            }
            // Reset loads the saved settings, so after a failed save it would bring back the old resolution.
            if (ok) ok = Native.ResetDisplaySettings(null, IntPtr.Zero, IntPtr.Zero, 0, IntPtr.Zero) == 0;
            if (Matches(s)) return ok;
            // Not saved, or Windows put something else back: at least show what was asked for.
            foreach (var kv in s.Modes)
            {
                var dm = kv.Value;
                dm.fields = Native.DM_WIDTH | Native.DM_HEIGHT | Native.DM_HZ | Native.DM_POSITION;
                Native.ChangeDisplaySettingsEx(kv.Key, ref dm, IntPtr.Zero, 0, IntPtr.Zero);
            }
            return false;
        }

        static bool Matches(Snapshot s)
        {
            return s.Modes.All(kv =>
            {
                Native.DEVMODE c;
                return Current(kv.Key, out c) && c.width == kv.Value.width && c.height == kv.Value.height
                    && c.hz == kv.Value.hz && c.x == kv.Value.x && c.y == kv.Value.y;
            });
        }

        static bool Current(string device, out Native.DEVMODE dm)
        {
            dm = Native.NewMode();
            return Native.EnumDisplaySettings(device, -1, ref dm);
        }

        static void ReadModes(Monitor m)
        {
            var seen = new HashSet<string>();
            var dm = Native.NewMode();
            for (int i = 0; Native.EnumDisplaySettings(m.Device, i, ref dm); i++)
            {
                bool interlaced = (dm.displayFlags & 2) != 0;
                if (dm.bpp == 32 && !interlaced && seen.Add(dm.width + "x" + dm.height + "@" + dm.hz))
                    m.Modes.Add(new Mode { W = dm.width, H = dm.height, Hz = dm.hz });
            }
        }

        static void ReadZoom(Monitor m)
        {
            var g = new Native.DPI_GET();
            g.header = Native.Header(-3, Marshal.SizeOf(typeof(Native.DPI_GET)), m.Adapter, m.SourceId);
            if (Native.DisplayConfigGetDeviceInfo(ref g) != 0) return;
            int rec = -g.min, last = rec + g.max, cur = Math.Max(0, Math.Min(last, rec + g.cur));
            if (rec < 0 || last >= Steps.Length || last < rec) return;
            m.RecommendedZoom = Steps[rec];
            m.Zoom = Steps[cur];
            m.Zooms = Steps.Take(last + 1).ToList();
        }

        static IEnumerable<Native.PATH> ActivePaths()
        {
            for (int attempt = 0; attempt < 3; attempt++)
            {
                uint np, nm;
                if (Native.GetDisplayConfigBufferSizes(2, out np, out nm) != 0) break;
                var paths = new Native.PATH[np];
                var modes = new byte[nm * 64];
                int r = Native.QueryDisplayConfig(2, ref np, paths, ref nm, modes, IntPtr.Zero);
                if (r == 0) return paths.Take((int)np).ToArray();
                if (r != 122) break; // 122: layout changed between the two calls, so ask again
            }
            return new Native.PATH[0];
        }
    }

    static class Native
    {
        public const int DM_POSITION = 0x20, DM_WIDTH = 0x80000, DM_HEIGHT = 0x100000, DM_HZ = 0x400000;
        public const int CDS_UPDATEREGISTRY = 1, CDS_TEST = 2, CDS_NORESET = 0x10000000;

        [StructLayout(LayoutKind.Sequential)] public struct LUID { public uint lo; public int hi; }
        [StructLayout(LayoutKind.Sequential)] public struct HEADER { public int type; public int size; public LUID adapter; public uint id; }
        [StructLayout(LayoutKind.Sequential)] public struct PATH
        {
            public LUID srcAdapter; public uint srcId, srcMode, srcStatus;
            public LUID tgtAdapter; public uint tgtId, tgtMode, tech, rotation, scaling, hzNum, hzDen, scan, available, tgtStatus;
            public uint flags;
        }
        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)] public struct SOURCE_NAME
        { public HEADER header; [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string gdiName; }
        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)] public struct TARGET_NAME
        {
            public HEADER header; public uint flags, tech; public ushort mfg, product; public uint connector;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 64)] public string friendlyName;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string path;
        }
        // Types -3/-4 are undocumented, but are what the Windows Settings page itself relies on.
        [StructLayout(LayoutKind.Sequential)] public struct DPI_GET { public HEADER header; public int min, cur, max; }
        [StructLayout(LayoutKind.Sequential)] public struct DPI_SET { public HEADER header; public int rel; }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)] public struct DEVMODE
        {
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string deviceName;
            public short specVersion, driverVersion, size, driverExtra;
            public int fields, x, y, orientation, fixedOutput;
            public short color, duplex, yRes, ttOption, collate;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string formName;
            public short logPixels;
            public int bpp, width, height, displayFlags, hz, icmMethod, icmIntent, mediaType, ditherType, r1, r2, panW, panH;
        }

        public static HEADER Header(int type, int size, LUID a, uint id)
        { return new HEADER { type = type, size = size, adapter = a, id = id }; }
        public static DEVMODE NewMode()
        { var d = new DEVMODE(); d.size = (short)Marshal.SizeOf(typeof(DEVMODE)); return d; }

        [DllImport("user32")] public static extern int GetDisplayConfigBufferSizes(uint flags, out uint paths, out uint modes);
        [DllImport("user32")] public static extern int QueryDisplayConfig(uint flags, ref uint np, [Out] PATH[] p, ref uint nm, [Out] byte[] m, IntPtr topology);
        [DllImport("user32")] public static extern int DisplayConfigGetDeviceInfo(ref SOURCE_NAME n);
        [DllImport("user32")] public static extern int DisplayConfigGetDeviceInfo(ref TARGET_NAME n);
        [DllImport("user32")] public static extern int DisplayConfigGetDeviceInfo(ref DPI_GET n);
        [DllImport("user32")] public static extern int DisplayConfigSetDeviceInfo(ref DPI_SET n);
        [DllImport("user32", CharSet = CharSet.Unicode)] public static extern bool EnumDisplaySettings(string dev, int n, ref DEVMODE dm);
        [DllImport("user32", CharSet = CharSet.Unicode)] public static extern int ChangeDisplaySettingsEx(string dev, ref DEVMODE dm, IntPtr h, int flags, IntPtr l);
        [DllImport("user32", CharSet = CharSet.Unicode, EntryPoint = "ChangeDisplaySettingsExW")] public static extern int ResetDisplaySettings(string dev, IntPtr dm, IntPtr h, int flags, IntPtr l);

        [StructLayout(LayoutKind.Sequential)] public struct RECT { public int l, t, r, b; }
        [DllImport("user32")] public static extern bool GetWindowRect(IntPtr h, out RECT r);
        [DllImport("user32")] public static extern bool SetWindowPos(IntPtr h, IntPtr after, int x, int y, int w, int hh, uint flags);
        [DllImport("dwmapi")] public static extern int DwmSetWindowAttribute(IntPtr h, int attr, ref int v, int size);
    }
}
