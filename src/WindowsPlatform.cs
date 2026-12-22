using System;
using System.Collections.Generic;
using System.Drawing;
using System.Runtime.InteropServices;
#if !DISABLE_XAML_GENERATED_MAIN
using System.Windows.Forms;
#endif

namespace PetitPlanetFpsUnlocker
{
#if !DISABLE_XAML_GENERATED_MAIN
    // Keep WinForms types behind the Windows platform boundary.
    internal sealed class MonitorScreen
    {
        internal readonly string DeviceName;
        internal readonly bool Primary;
        internal readonly Rectangle Bounds, WorkingArea;
        private MonitorScreen(Screen s)
        {
            DeviceName = s.DeviceName;
            Primary = s.Primary;
            Bounds = s.Bounds;
            WorkingArea = s.WorkingArea;
        }
        internal static MonitorScreen[] AllScreens
        {
            get { return Array.ConvertAll(Screen.AllScreens, s => new MonitorScreen(s)); }
        }
        internal static MonitorScreen PrimaryScreen { get { return new MonitorScreen(Screen.PrimaryScreen); } }
        internal static MonitorScreen FromHandle(IntPtr handle) { return new MonitorScreen(Screen.FromHandle(handle)); }
    }

    internal static class WindowsPlatform
    {
        internal static void RunLoop() { Application.Run(); }
        internal static void ExitLoop() { Application.ExitThread(); }
        internal static Timer Periodic(int interval) { return new Timer { Interval = interval }; }

        // Reuse one HWND. Starting/stopping a WinForms timer for each batch emits
        // create/destroy events that can keep other accessibility observers busy.
        internal sealed class EventPump : NativeWindow, IDisposable
        {
            [DllImport("user32.dll")] private static extern bool PostMessageW(IntPtr h, int msg, IntPtr w, IntPtr l);
            internal EventPump() { CreateHandle(new CreateParams { Parent = new IntPtr(-3) }); }
            internal void Stop() { PostMessageW(Handle, 0x8011, IntPtr.Zero, IntPtr.Zero); }
            [DllImport("user32.dll")] private static extern UIntPtr SetTimer(IntPtr window, UIntPtr id, uint ms, IntPtr callback);
            [DllImport("user32.dll")] private static extern bool KillTimer(IntPtr window, UIntPtr id);
            private static readonly UIntPtr TimerId = new UIntPtr(1);
            internal Action Tick;
            internal bool Pending { get; private set; }

            internal void Schedule()
            {
                if (!Pending)
                    Pending = SetTimer(Handle, TimerId, 10, IntPtr.Zero) != UIntPtr.Zero;
            }

            protected override void WndProc(ref Message message)
            {
                if (message.Msg == 0x8011) { ExitLoop(); return; }
                if (message.Msg == 0x0113 && message.WParam == new IntPtr(1)) // WM_TIMER
                {
                    if (Pending)
                    {
                        KillTimer(Handle, TimerId);
                        Pending = false;
                        Tick();
                    }
                    return;
                }
                base.WndProc(ref message);
            }

            public void Dispose()
            {
                if (Pending) KillTimer(Handle, TimerId);
                Pending = false;
                DestroyHandle();
            }
        }
    }
#else
    internal sealed class MonitorScreen
    {
        [StructLayout(LayoutKind.Sequential)]
        private struct RECT { public int Left, Top, Right, Bottom; }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct MONITORINFOEXW
        {
            public uint cbSize;
            public RECT rcMonitor;
            public RECT rcWork;
            public uint dwFlags;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)]
            public string szDevice;
        }

        private delegate bool MonitorEnumProc(IntPtr hMonitor, IntPtr hdcMonitor, ref RECT lprcMonitor, IntPtr dwData);

        [DllImport("user32.dll")]
        private static extern bool EnumDisplayMonitors(IntPtr hdc, IntPtr lprcClip, MonitorEnumProc lpfnEnum, IntPtr dwData);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern bool GetMonitorInfoW(IntPtr hMonitor, ref MONITORINFOEXW lpmi);
        [DllImport("user32.dll")]
        private static extern IntPtr MonitorFromWindow(IntPtr hwnd, uint dwFlags);

        internal readonly string DeviceName;
        internal readonly bool Primary;
        internal readonly Rectangle Bounds, WorkingArea;

        private MonitorScreen(string deviceName, bool primary, Rectangle bounds, Rectangle workingArea)
        {
            DeviceName = deviceName;
            Primary = primary;
            Bounds = bounds;
            WorkingArea = workingArea;
        }

        private static MonitorScreen FromMonitor(IntPtr hMonitor)
        {
            if (hMonitor == IntPtr.Zero) return null;
            var info = new MONITORINFOEXW { cbSize = (uint)Marshal.SizeOf<MONITORINFOEXW>() };
            if (!GetMonitorInfoW(hMonitor, ref info)) return null;
            var b = Rectangle.FromLTRB(info.rcMonitor.Left, info.rcMonitor.Top, info.rcMonitor.Right, info.rcMonitor.Bottom);
            var w = Rectangle.FromLTRB(info.rcWork.Left, info.rcWork.Top, info.rcWork.Right, info.rcWork.Bottom);
            return new MonitorScreen(info.szDevice ?? string.Empty, (info.dwFlags & 1u) != 0, b, w);
        }

        internal static MonitorScreen[] AllScreens
        {
            get
            {
                var list = new List<MonitorScreen>();
                EnumDisplayMonitors(IntPtr.Zero, IntPtr.Zero, (IntPtr hMon, IntPtr _, ref RECT _, IntPtr _) =>
                {
                    var s = FromMonitor(hMon);
                    if (s != null) list.Add(s);
                    return true;
                }, IntPtr.Zero);
                return list.ToArray();
            }
        }

        internal static MonitorScreen PrimaryScreen
        {
            get
            {
                var all = AllScreens;
                foreach (var s in all)
                    if (s.Primary) return s;
                return all.Length > 0 ? all[0] : new MonitorScreen(string.Empty, true, Rectangle.Empty, Rectangle.Empty);
            }
        }

        internal static MonitorScreen FromHandle(IntPtr handle)
        {
            IntPtr hMon = MonitorFromWindow(handle, 2u); // MONITOR_DEFAULTTONEAREST
            return FromMonitor(hMon) ?? PrimaryScreen;
        }
    }

    internal static class WindowsPlatform
    {
        [StructLayout(LayoutKind.Sequential)]
        private struct MSG
        {
            public IntPtr hwnd;
            public uint message;
            public nuint wParam;
            public nint lParam;
            public uint time;
            public int ptX;
            public int ptY;
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct WNDCLASSEXW
        {
            public uint cbSize;
            public uint style;
            public WndProcDelegate lpfnWndProc;
            public int cbClsExtra;
            public int cbWndExtra;
            public IntPtr hInstance;
            public IntPtr hIcon;
            public IntPtr hCursor;
            public IntPtr hbrBackground;
            public string lpszMenuName;
            public string lpszClassName;
            public IntPtr hIconSm;
        }

        private delegate nint WndProcDelegate(IntPtr hWnd, uint msg, nuint wParam, nint lParam);
        private delegate void TimerProcDelegate(IntPtr hWnd, uint msg, nuint idEvent, uint dwTime);

        [DllImport("user32.dll")] private static extern int GetMessageW(out MSG lpMsg, IntPtr hWnd, uint min, uint max);
        [DllImport("user32.dll")] private static extern bool TranslateMessage(ref MSG lpMsg);
        [DllImport("user32.dll")] private static extern nint DispatchMessageW(ref MSG lpMsg);
        [DllImport("user32.dll")] private static extern void PostQuitMessage(int nExitCode);
        [DllImport("user32.dll")] private static extern nint DefWindowProcW(IntPtr hWnd, uint msg, nuint wp, nint lp);
        [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern ushort RegisterClassExW(ref WNDCLASSEXW lpwcx);
        [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern IntPtr CreateWindowExW(uint exStyle, string className, string windowName, uint style,
            int x, int y, int width, int height, IntPtr parent, IntPtr menu, IntPtr instance, IntPtr param);
        [DllImport("user32.dll")] private static extern bool DestroyWindow(IntPtr hWnd);
        [DllImport("user32.dll")] private static extern bool PostMessageW(IntPtr h, uint msg, nuint w, nint l);
        [DllImport("user32.dll")] private static extern nuint SetTimer(IntPtr window, nuint id, uint ms, IntPtr callback);
        [DllImport("user32.dll")] private static extern bool KillTimer(IntPtr window, nuint id);
        [DllImport("user32.dll")] private static extern nuint SetTimer(IntPtr window, nuint id, uint ms, TimerProcDelegate callback);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr GetModuleHandleW(string name);

        private const string PumpClassName = "PetitPlanetEventPumpWindow";
        private static readonly object ClassLock = new();
        private static bool ClassRegistered;
        private static readonly WndProcDelegate SharedProc = PumpWndProc;
        private static readonly Dictionary<IntPtr, EventPump> Pumps = new();

        internal static void RunLoop()
        {
            while (GetMessageW(out var msg, IntPtr.Zero, 0, 0) > 0)
            {
                TranslateMessage(ref msg);
                DispatchMessageW(ref msg);
            }
        }

        internal static void ExitLoop() => PostQuitMessage(0);

        internal static PeriodicTimer Periodic(int interval) => new(interval);

        internal sealed class PeriodicTimer : IDisposable
        {
            private readonly int intervalMs;
            private readonly TimerProcDelegate proc;
            private nuint timerId;
            private bool disposed;
            internal event EventHandler Tick;

            internal PeriodicTimer(int interval)
            {
                intervalMs = Math.Max(1, interval);
                proc = (_, _, _, _) =>
                {
                    if (!disposed) Tick?.Invoke(this, EventArgs.Empty);
                };
            }

            internal void Start()
            {
                if (disposed || timerId != 0) return;
                timerId = SetTimer(IntPtr.Zero, 0, (uint)intervalMs, proc);
            }

            public void Dispose()
            {
                if (disposed) return;
                disposed = true;
                if (timerId != 0)
                {
                    KillTimer(IntPtr.Zero, timerId);
                    timerId = 0;
                }
                GC.KeepAlive(proc);
            }
        }

        private static void EnsureClass()
        {
            lock (ClassLock)
            {
                if (ClassRegistered) return;
                var wc = new WNDCLASSEXW
                {
                    cbSize = (uint)Marshal.SizeOf<WNDCLASSEXW>(),
                    lpfnWndProc = SharedProc,
                    hInstance = GetModuleHandleW(null),
                    lpszClassName = PumpClassName
                };
                ushort atom = RegisterClassExW(ref wc);
                if (atom == 0)
                {
                    int err = Marshal.GetLastWin32Error();
                    if (err != 1410) // ERROR_CLASS_ALREADY_EXISTS
                        throw new InvalidOperationException("RegisterClassExW failed: " + err);
                }
                ClassRegistered = true;
            }
        }

        private static nint PumpWndProc(IntPtr hWnd, uint msg, nuint wp, nint lp)
        {
            if (msg == 0x8011) { ExitLoop(); return 0; }
            if (msg == 0x0113 && wp == 1) // WM_TIMER
            {
                EventPump target;
                lock (Pumps) Pumps.TryGetValue(hWnd, out target);
                if (target != null) target.OnTimer();
                return 0;
            }
            return DefWindowProcW(hWnd, msg, wp, lp);
        }

        internal sealed class EventPump : IDisposable
        {
            private static readonly nuint TimerId = 1;
            internal IntPtr Handle { get; private set; }
            internal Action Tick;
            internal bool Pending { get; private set; }

            internal EventPump()
            {
                EnsureClass();
                Handle = CreateWindowExW(0, PumpClassName, string.Empty, 0, 0, 0, 0, 0,
                    new IntPtr(-3), IntPtr.Zero, GetModuleHandleW(null), IntPtr.Zero); // HWND_MESSAGE
                if (Handle == IntPtr.Zero)
                    throw new InvalidOperationException("CreateWindowExW failed: " + Marshal.GetLastWin32Error());
                lock (Pumps) Pumps[Handle] = this;
            }

            internal void Stop()
            {
                if (Handle != IntPtr.Zero) PostMessageW(Handle, 0x8011, 0, 0);
            }

            internal void Schedule()
            {
                if (!Pending && Handle != IntPtr.Zero)
                    Pending = SetTimer(Handle, TimerId, 10, IntPtr.Zero) != 0;
            }

            internal void OnTimer()
            {
                if (!Pending) return;
                KillTimer(Handle, TimerId);
                Pending = false;
                Tick?.Invoke();
            }

            public void Dispose()
            {
                if (Handle == IntPtr.Zero) return;
                if (Pending) KillTimer(Handle, TimerId);
                Pending = false;
                IntPtr h = Handle;
                Handle = IntPtr.Zero;
                lock (Pumps) Pumps.Remove(h);
                DestroyWindow(h);
            }
        }
    }
#endif
}
