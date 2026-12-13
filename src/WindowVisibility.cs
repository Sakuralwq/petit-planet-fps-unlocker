using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Windows.Forms;

namespace PetitPlanetFpsUnlocker
{
    internal enum WindowVisibility { Unknown, Visible, NotVisible }

    internal static class Occlusion
    {
        internal static int Limit(int target, int background, WindowVisibility state)
        {
            return state == WindowVisibility.NotVisible ? Math.Min(target, background) : target;
        }

        // Half-open physical pixels. No bounding box around gaps between monitors.
        internal static WindowVisibility Evaluate(Rectangle content, List<Rectangle> screens, List<Rectangle> above)
        {
            if (!Valid(content) || screens.Count == 0) return WindowVisibility.Unknown;
            var remaining = new List<Rectangle>();
            foreach (var screen in screens)
            {
                if (!Valid(screen)) return WindowVisibility.Unknown;
                if (content.IntersectsWith(screen)) remaining.Add(Rectangle.Intersect(content, screen));
            }
            foreach (var cover in above)
            {
                if (!Valid(cover)) return WindowVisibility.Unknown;
                for (int i = remaining.Count - 1; i >= 0; --i)
                {
                    Rectangle r = remaining[i];
                    if (!cover.IntersectsWith(r)) continue;
                    Rectangle cut = Rectangle.Intersect(cover, r);
                    remaining.RemoveAt(i);
                    if (cut.Top > r.Top) remaining.Add(Rectangle.FromLTRB(r.Left,r.Top,r.Right,cut.Top));
                    if (cut.Bottom < r.Bottom) remaining.Add(Rectangle.FromLTRB(r.Left,cut.Bottom,r.Right,r.Bottom));
                    if (cut.Left > r.Left) remaining.Add(Rectangle.FromLTRB(r.Left,cut.Top,cut.Left,cut.Bottom));
                    if (cut.Right < r.Right) remaining.Add(Rectangle.FromLTRB(cut.Right,cut.Top,r.Right,cut.Bottom));
                    if (remaining.Count > 512) return WindowVisibility.Unknown;
                }
                if (remaining.Count == 0) break;
            }
            return remaining.Count == 0 ? WindowVisibility.NotVisible : WindowVisibility.Visible;
        }

        internal static bool Valid(Rectangle rect)
        {
            return rect.Width > 0 && rect.Height > 0 && rect.Right > rect.Left && rect.Bottom > rect.Top;
        }
    }

    // Used only on the session's STA. All geometry is in physical screen coordinates.
    internal sealed class WindowScene : IDisposable
    {
        [StructLayout(LayoutKind.Sequential)]
        private struct Box
        {
            internal int L,T,R,B;
            internal Rectangle Bounds { get { return Rectangle.FromLTRB(L,T,R,B); } }
        }

        [ComImport, Guid("A5CD92FF-29BE-454C-8D04-D82879FB3F1B"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IDesktop
        {
            [PreserveSig] int IsWindowOnCurrentVirtualDesktop(IntPtr window, out int current);
        }
        private delegate bool WindowProc(IntPtr window, IntPtr data);
        private delegate bool ScreenProc(IntPtr monitor, IntPtr dc, ref Box area, IntPtr data);
        [DllImport("user32.dll")] private static extern bool EnumWindows(WindowProc callback, IntPtr data);
        [DllImport("user32.dll")] private static extern bool EnumDisplayMonitors(IntPtr dc, IntPtr clip, ScreenProc callback, IntPtr data);
        [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr hwnd);
        [DllImport("user32.dll")] private static extern bool GetClientRect(IntPtr hwnd, out Box rect);
        [DllImport("user32.dll")] private static extern bool ClientToScreen(IntPtr hwnd, ref Point pt);
        [DllImport("user32.dll")] private static extern bool IsZoomed(IntPtr hwnd);
        [DllImport("user32.dll")] private static extern IntPtr GetWindow(IntPtr hwnd, int cmd);
        [DllImport("user32.dll", CharSet=CharSet.Unicode)] private static extern int GetClassNameW(IntPtr hwnd, StringBuilder text, int size);
        [DllImport("user32.dll")] private static extern int GetWindowRgn(IntPtr hwnd, IntPtr region);
        [DllImport("gdi32.dll")] private static extern IntPtr CreateRectRgn(int l,int t,int r,int b);
        [DllImport("gdi32.dll")] private static extern bool DeleteObject(IntPtr obj);
        [DllImport("dwmapi.dll")] private static extern int DwmGetWindowAttribute(IntPtr hwnd,int key,out Box value,int bytes);
        [DllImport("dwmapi.dll")] private static extern int DwmGetWindowAttribute(IntPtr hwnd,int key,out int value,int bytes);
        [DllImport("user32.dll")] internal static extern IntPtr SetThreadDpiAwarenessContext(IntPtr context);

        internal readonly HashSet<uint> AboveProcesses = new HashSet<uint>();
        private readonly List<Rectangle> screens = new List<Rectangle>(), above = new List<Rectangle>();
        private readonly StringBuilder name = new StringBuilder(256);
        private readonly uint pid;
        private readonly IntPtr region;
        private readonly IDesktop desktop;
        private readonly WindowProc visit;
        private readonly ScreenProc screen;
        private bool found, visible, uncertain, failed;
        internal string Reason { get; private set; }

        internal WindowScene(uint process)
        {
            pid = process;
            visit = Visit;
            screen = Monitor;
            try
            {
                desktop = (IDesktop)Activator.CreateInstance(Type.GetTypeFromCLSID(
                    new Guid("AA509086-5CA9-4C25-8F95-589D3C07B48A")));
            }
            catch (COMException) { }
            region = CreateRectRgn(0,0,0,0);
        }

        private bool Monitor(IntPtr monitor, IntPtr dc, ref Box area, IntPtr data)
        {
            screens.Add(area.Bounds);
            return true;
        }

        internal WindowVisibility Read()
        {
            screens.Clear();
            above.Clear();
            AboveProcesses.Clear();
            found = visible = uncertain = failed = false;
            Reason = "NoWindow";
            if (!EnumDisplayMonitors(IntPtr.Zero,IntPtr.Zero,screen,IntPtr.Zero) || screens.Count == 0)
                return WindowVisibility.Unknown;
            bool complete = EnumWindows(visit,IntPtr.Zero);
            if (visible) return WindowVisibility.Visible; // Deliberate early stop at the first exposed renderer.
            if (!complete || failed || !found || uncertain) return WindowVisibility.Unknown;
            return WindowVisibility.NotVisible;
        }

        private bool Visit(IntPtr hwnd, IntPtr data)
        {
            try
            {
                uint owner;
                if (DisplayManager.GetWindowThreadProcessId(hwnd,out owner) == 0) { failed = true; return false; }
                bool target = owner == pid;
                bool shown = IsWindowVisible(hwnd), minimized = DisplayManager.IsIconic(hwnd);
                if (!target && (!shown || minimized)) return true;
                int style = DisplayManager.ReadStyle(hwnd,-16);
                int ex = DisplayManager.ReadStyle(hwnd,-20);
                if ((style & 0x40000000) != 0 || (ex & 0x80) != 0) return true;
                name.Clear();
                if (GetClassNameW(hwnd,name,name.Capacity) == 0) { if (target) uncertain = true; return true; }
                string kind = name.ToString();
                if (target)
                {
                    // A hidden helper is not evidence that the renderer is hidden.
                    if (GetWindow(hwnd,4) != IntPtr.Zero && kind != "UnityWndClass") return true;
                    if (kind != "UnityWndClass" && !kind.StartsWith("WindowsForms10.Window.",StringComparison.Ordinal))
                    {
                        if (shown) uncertain = true;
                        return true;
                    }
                    found = true;
                    if (!shown || minimized) { Reason = minimized ? "Minimized" : "Hidden"; return true; }
                }
                else if (kind == "Progman" || kind == "WorkerW" || kind.StartsWith("Shell_",StringComparison.Ordinal) ||
                    kind.Contains("TaskSwitcher") || kind.Contains("CoreWindow") || kind == "ApplicationFrameWindow" ||
                    kind == "XamlExplorerHostIslandWindow" || kind == "#32768") return true;

                // Include nonintersecting windows too: their next move can change visibility.
                if (!target) AboveProcesses.Add(owner);
                int cloak, current;
                if (DwmGetWindowAttribute(hwnd,14,out cloak,4) != 0)
                {
                    if (target) uncertain = true;
                    return true;
                }
                if (cloak != 0)
                {
                    if (target)
                    {
                        if ((cloak & 2) != 0 && desktop != null && desktop.IsWindowOnCurrentVirtualDesktop(hwnd,out current)==0 && current==0)
                            Reason = "OtherDesktop";
                        else uncertain = true;
                    }
                    return true;
                }
                if (!target && ((ex & 0x00280020) != 0 || region == IntPtr.Zero || GetWindowRgn(hwnd,region) != 0))
                    return true; // layered, transparent, no redirection or custom shape
                Box client, frame;
                var origin = new Point();
                if (!GetClientRect(hwnd,out client) || !ClientToScreen(hwnd,ref origin) ||
                    DwmGetWindowAttribute(hwnd,9,out frame,16)!=0 || !Occlusion.Valid(frame.Bounds))
                {
                    if (target) uncertain = true;
                    return true;
                }
                var content = new Rectangle(origin,client.Bounds.Size);
                if (!Occlusion.Valid(content)) { if (target) uncertain = true; return true; }
                if (target)
                {
                    // Recheck ownership after cross-thread queries and possible HWND reuse.
                    uint currentPid;
                    if (DisplayManager.GetWindowThreadProcessId(hwnd,out currentPid)==0 || currentPid!=pid)
                    { uncertain = true; return true; }
                    if (!frame.Bounds.Contains(content)) { uncertain = true; return true; }
                    WindowVisibility state = Occlusion.Evaluate(content,screens,above);
                    if (state == WindowVisibility.Visible) visible = true;
                    if (state == WindowVisibility.Unknown) uncertain = true;
                    Reason = visible ? "Exposed" : "CoveredOrOffscreen";
                    if (visible) return false;
                }
                else
                {
                    Rectangle area = Rectangle.Intersect(content,frame.Bounds);
                    if (!Occlusion.Valid(area)) return true;
                    if (desktop == null || desktop.IsWindowOnCurrentVirtualDesktop(hwnd,out current)!=0 || current==0) return true;
                    int corner;
                    if (!IsZoomed(hwnd) && DwmGetWindowAttribute(hwnd,33,out corner,4)==0 &&
                        (corner > 1 || (corner == 0 && (style & 0x00c40000) != 0)))
                    {
                        // Never count the potentially rounded corners as opaque.
                        var inner = frame.Bounds;
                        inner.Inflate(-32,-32);
                        if (inner.Width > 0) above.Add(Rectangle.Intersect(area,new Rectangle(inner.X,area.Y,inner.Width,area.Height)));
                        if (inner.Height > 0) above.Add(Rectangle.Intersect(area,new Rectangle(area.X,inner.Y,area.Width,inner.Height)));
                    }
                    else above.Add(area);
                }
                return true;
            }
            catch (Exception) { failed = true; return false; }
        }

        public void Dispose()
        {
            if (region != IntPtr.Zero) DeleteObject(region);
            if (desktop != null) Marshal.ReleaseComObject(desktop);
        }
    }
    internal sealed class WindowVisibilityTracker : IDisposable
    {
        private delegate void WinEvent(IntPtr hook,uint evt,IntPtr hwnd,int objectId,int child,uint tid,uint time);
        [DllImport("user32.dll", SetLastError=true)]
        private static extern IntPtr SetWinEventHook(uint first,uint last,IntPtr module,WinEvent callback,uint process,uint thread,uint flags);
        [DllImport("user32.dll")] private static extern bool UnhookWinEvent(IntPtr hook);
        private readonly List<IntPtr> hooks = new List<IntPtr>();
        private readonly WinEvent callback;
        private readonly uint pid;
        private readonly AutoResetEvent wake;
        private readonly Thread thread;
        private readonly object gate = new object();
        // Reuse one HWND. Starting/stopping a WinForms timer for each batch emits
        // create/destroy events that can keep other accessibility observers busy.
        private sealed class EventPump : Control
        {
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

            protected override void OnHandleDestroyed(EventArgs e)
            {
                if (Pending) KillTimer(Handle, TimerId);
                Pending = false;
                base.OnHandleDestroyed(e);
            }
        }
        private EventPump pump;
        private volatile bool stopping;
        private bool pendingHidden;
        private long firstEvent;
        private volatile WindowVisibility state;
        internal readonly long SessionId;
        internal WindowVisibility State { get { return state; } }
        internal string Reason { get; private set; }
        internal IntPtr TraceWindow { get; set; }
        internal long LocationTick, Observed, Decided;
        internal int Events, Calculations, HookCount;
        internal bool FallbackOnly { get; private set; }

        internal WindowVisibilityTracker(uint process, long sessionId, AutoResetEvent signal, bool fallbackOnly = false)
        {
            pid = process;
            SessionId = sessionId;
            wake = signal;
            callback = Event;
            FallbackOnly = fallbackOnly;
            thread = new Thread(Run) { IsBackground = true, Name = "WindowVisibility" };
            thread.SetApartmentState(ApartmentState.STA);
            thread.Start();
        }

        private readonly Dictionary<uint,IntPtr> covers = new Dictionary<uint,IntPtr>();
        private readonly List<uint> removed = new List<uint>();
        internal int CoverHookCount;

        private void Hook(uint first, uint last, uint process = 0)
        {
            // OUTOFCONTEXT | SKIPOWNTHREAD. Include all other threads, including our UI.
            IntPtr hook = SetWinEventHook(first,last,IntPtr.Zero,callback,process,0,1);
            if (hook != IntPtr.Zero) hooks.Add(hook);
            else DiagLogger.LogWarning("Visibility","WinEvent unavailable, error=" + Marshal.GetLastWin32Error());
        }

        // Global LOCATIONCHANGE also delivers every cursor movement. Scope this
        // one event to the target and every potential cover above the renderer.
        // Global create/show/reorder and move events refresh the set on Z changes.
        private void WatchCovers(HashSet<uint> current)
        {
            removed.Clear();
            foreach (var item in covers)
                if (!current.Contains(item.Key) && UnhookWinEvent(item.Value)) removed.Add(item.Key);
            foreach (uint owner in removed) covers.Remove(owner);
            foreach (uint owner in current)
            {
                if (owner == 0 || covers.ContainsKey(owner)) continue;
                IntPtr hook = SetWinEventHook(0x800B,0x800B,IntPtr.Zero,callback,owner,0,1);
                if (hook != IntPtr.Zero) covers.Add(owner,hook);
                else DiagLogger.LogWarning("Visibility","Location event unavailable, error=" + Marshal.GetLastWin32Error());
            }
            CoverHookCount = covers.Count;
            HookCount = hooks.Count + CoverHookCount;
        }

        private void Event(IntPtr hook,uint evt,IntPtr hwnd,int objectId,int child,uint tid,uint time)
        {
            if (stopping || (evt >= 0x8000 && (child != 0 || (objectId != 0 && evt != 0x8004)))) return;
            Events++;
            if (evt == 0x800B && hwnd == TraceWindow)
                Interlocked.Exchange(ref LocationTick, Stopwatch.GetTimestamp());
            if (pump.Pending) return;
            firstEvent = Stopwatch.GetTimestamp();
            pump.Schedule();
        }

        private void Evaluate(WindowScene scene, bool fallback)
        {
            if (stopping) return;
            long start = fallback || firstEvent == 0 ? Stopwatch.GetTimestamp() : firstEvent;
            firstEvent = 0;
            Calculations++;
            WindowVisibility next = scene.Read();
            if (!FallbackOnly && !stopping) WatchCovers(scene.AboveProcesses);
            if (next == WindowVisibility.NotVisible && state != next && !pendingHidden)
            {
                // Require a second observation to avoid a transient Z-order snapshot.
                pendingHidden = true;
                firstEvent = start;
                pump.Schedule();
                return;
            }
            pendingHidden = false;
            Reason = next == WindowVisibility.Unknown ? "Indeterminate" : scene.Reason;
            Publish(next,start);
        }

        private void Publish(WindowVisibility next,long start)
        {
            lock (gate)
            {
                if (stopping || next == state) return;
                Interlocked.Exchange(ref Observed,start);
                Interlocked.Exchange(ref Decided,Stopwatch.GetTimestamp());
                bool changed = (state == WindowVisibility.NotVisible) != (next == WindowVisibility.NotVisible);
                state = next;
                if (changed) wake.Set();
            }
        }

        private void Run()
        {
            try
            {
                if (WindowScene.SetThreadDpiAwarenessContext(new IntPtr(-4)) == IntPtr.Zero) return;
                using (var scene = new WindowScene(pid))
                using (var control = new EventPump())
                using (var periodic = new System.Windows.Forms.Timer { Interval = 750 })
                {
                    IntPtr handle = control.Handle;
                    lock (gate) { if (stopping) return; pump = control; }
                    try
                    {
                        if (!FallbackOnly)
                        {
                            Hook(3,3); Hook(10,11); Hook(16,17); Hook(32,32);
                            Hook(0x8000,0x8004); Hook(0x800B,0x800B,pid); Hook(0x8017,0x8018);
                            HookCount = hooks.Count;
                        }
                        control.Tick = delegate { Evaluate(scene,false); };
                        periodic.Tick += delegate
                        {
                            if (stopping) Application.ExitThread();
                            else if (!pump.Pending) Evaluate(scene,true);
                        };
                        periodic.Start();
                        Evaluate(scene,true);
                        if (!stopping) Application.Run();
                    }
                    finally
                    {
                        stopping = true;
                        hooks.AddRange(covers.Values);
                        foreach (IntPtr h in hooks)
                        {
                            if (UnhookWinEvent(h)) HookCount--;
                            else DiagLogger.LogWarning("Visibility","WinEvent cleanup failed");
                        }
                        lock (gate) pump = null;
                        GC.KeepAlive(callback);
                    }
                }
            }
            catch (Exception ex)
            {
                DiagLogger.LogWarning("Visibility",ex.GetType().Name);
            }
            finally
            {
                lock (gate)
                {
                    bool restore = state == WindowVisibility.NotVisible && !disposed;
                    state = WindowVisibility.Unknown;
                    if (restore) wake.Set();
                }
            }
        }

        private bool disposed;
        public void Dispose()
        {
            lock (gate)
            {
                if (disposed) return;
                disposed = stopping = true;
                if (pump != null)
                {
                    try { pump.BeginInvoke((Action)Application.ExitThread); }
                    catch (InvalidOperationException) { }
                }
            }
            if (!thread.Join(1500)) DiagLogger.LogWarning("Visibility","Thread cleanup pending");
        }
    }
}
