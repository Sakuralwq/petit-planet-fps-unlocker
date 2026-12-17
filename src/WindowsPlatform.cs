using System;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace PetitPlanetFpsUnlocker
{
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
}
