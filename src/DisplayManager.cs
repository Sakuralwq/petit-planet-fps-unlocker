using System;
using Microsoft.Win32.SafeHandles;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Runtime.InteropServices;
using Screen = PetitPlanetFpsUnlocker.MonitorScreen;

namespace PetitPlanetFpsUnlocker
{
    internal enum WindowMode { Unchanged, Windowed, Borderless, FullWindow, Exclusive }

    internal sealed class MonitorTarget
    {
        internal string Id, Label;
        internal Screen Screen;
        internal DisplayManager.Mode Current;
        public override string ToString()
        {
            return Label + " " + Screen.DeviceName + (Screen.Primary ? "（主） " : " ") + Current;
        }
    }

    internal sealed class DisplayManager
    {
        [StructLayout(LayoutKind.Explicit, Size = 220, CharSet = CharSet.Unicode)]
        internal struct Mode
        {
            [FieldOffset(68)] internal ushort Size;
            [FieldOffset(72)] internal uint Fields;
            [FieldOffset(168)] internal int Bits;
            [FieldOffset(172)] internal int Width;
            [FieldOffset(176)] internal int Height;
            [FieldOffset(180)] internal int Flags;
            [FieldOffset(184)] internal int Hz;
            internal bool Same(Mode other)
            {
                return Width == other.Width && Height == other.Height && Hz == other.Hz && Bits == other.Bits && Flags == other.Flags;
            }
            public override string ToString() { return Width + " × " + Height + " · " + Hz + " Hz"; }
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct Device
        {
            internal int Size;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] internal string Name;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] internal string Label;
            internal int Flags;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] internal string Id;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] internal string Key;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct Rect
        {
            internal int Left, Top, Right, Bottom;
            internal Rectangle Bounds { get { return Rectangle.FromLTRB(Left, Top, Right, Bottom); } }
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct Placement
        {
            internal int Length, Flags, Show;
            internal Point MinPosition, MaxPosition;
            internal Rect Normal;
        }

        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool GetWindowPlacement(IntPtr hwnd, ref Placement placement);
        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool SetWindowPlacement(IntPtr hwnd, ref Placement placement);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern bool EnumDisplayDevicesW(string name, int index, ref Device device, int flags);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern bool EnumDisplaySettingsW(string name, int index, ref Mode mode);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern int ChangeDisplaySettingsExW(string name, ref Mode mode, IntPtr window, int flags, IntPtr data);
        [DllImport("user32.dll", SetLastError = true)]
        private static extern int GetWindowLongW(IntPtr hwnd, int index);
        [DllImport("user32.dll", SetLastError = true)]
        private static extern int SetWindowLongW(IntPtr hwnd, int index, int value);
        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool GetWindowRect(IntPtr hwnd, out Rect rect);
        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool SetWindowPos(IntPtr hwnd, IntPtr after, int x, int y, int width, int height, uint flags);
        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool AdjustWindowRectExForDpi(ref Rect rect, int style, bool menu, int extended, uint dpi);
        [DllImport("user32.dll")] private static extern uint GetDpiForWindow(IntPtr window);
        [DllImport("user32.dll")] internal static extern uint GetWindowThreadProcessId(IntPtr hwnd, out uint pid);
        [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();

        internal static bool IsForeground(uint pid)
        {
            IntPtr foreground = GetForegroundWindow();
            uint owner;
            return foreground != IntPtr.Zero && GetWindowThreadProcessId(foreground, out owner) != 0 &&
                owner == pid && !IsIconic(foreground);
        }

        [DllImport("user32.dll")] internal static extern bool IsIconic(IntPtr hwnd);
        [DllImport("kernel32.dll", SetLastError = true)] private static extern uint GetPriorityClass(IntPtr process);
        [DllImport("kernel32.dll", SetLastError = true)] private static extern bool SetPriorityClass(IntPtr process, uint priority);

        internal static List<MonitorTarget> Monitors()
        {
            var list = new List<MonitorTarget>();
            foreach (Screen screen in Screen.AllScreens)
            {
                var device = new Device { Size = Marshal.SizeOf(typeof(Device)) };
                var current = new Mode { Size = 220 };
                if (!EnumDisplaySettingsW(screen.DeviceName, -1, ref current)) continue;
                bool known = EnumDisplayDevicesW(screen.DeviceName, 0, ref device, 1);
                list.Add(new MonitorTarget { Screen = screen, Current = current, Label = known ? device.Label : "显示器",
                    Id = known && !string.IsNullOrEmpty(device.Id) ? device.Id : screen.DeviceName });
            }
            return list;
        }

        internal static int ResolveMonitorIndex(List<MonitorTarget> list, string preferredId)
        {
            if (list == null || list.Count == 0) return -1;
            var ids = new List<string>(list.Count);
            var primaries = new List<bool>(list.Count);
            for (int i = 0; i < list.Count; i++)
            {
                ids.Add(list[i].Id);
                primaries.Add(list[i].Screen.Primary);
            }
            return ResolveMonitorIdIndex(ids, primaries, preferredId);
        }

        internal static int ResolveMonitorIdIndex(IList<string> ids, IList<bool> primaries, string preferredId)
        {
            if (ids == null || ids.Count == 0) return -1;
            if (string.IsNullOrEmpty(preferredId))
            {
                for (int i = 0; i < ids.Count; i++)
                    if (primaries != null && i < primaries.Count && primaries[i]) return i;
                return -1;
            }
            for (int i = 0; i < ids.Count; i++)
                if (ids[i] == preferredId) return i;
            return -1;
        }

        internal static MonitorTarget Find(string id)
        {
            return Monitors().Find(m => string.IsNullOrEmpty(id) ? m.Screen.Primary : m.Id == id);
        }

        internal static List<Mode> Modes(MonitorTarget monitor)
        {
            var list = new List<Mode>();
            if (monitor == null) return list;
            for (int index = 0; index < 65536; index++)
            {
                var value = new Mode { Size = 220 };
                if (!EnumDisplaySettingsW(monitor.Screen.DeviceName, index, ref value)) break;
                if (value.Width >= 640 && value.Height >= 480 && value.Hz > 1 && value.Bits == 32 &&
                    (value.Flags & 2) == 0 && !list.Exists(m => m.Same(value))) list.Add(value);
            }
            return list;
        }

        internal static Rectangle Fit(Rectangle work, int width, int height)
        {
            width = Math.Min(work.Width, Math.Max(1, width));
            height = Math.Min(work.Height, Math.Max(1, height));
            return new Rectangle(work.Left + (work.Width - width) / 2, work.Top + (work.Height - height) / 2, width, height);
        }

        internal static string LaunchArguments(AppConfig config)
        {
            if (config.CustomMode || config.WindowMode != WindowMode.Unchanged)
            {
                MonitorTarget monitor = Find(config.MonitorId);
                if (monitor == null) throw new IOException("目标显示器已断开。");
                if (config.CustomMode && !Modes(monitor).Exists(m => m.Width == config.Width &&
                    m.Height == config.Height && m.Hz == config.Refresh)) throw new IOException("不支持指定的显示模式。");
            }
            if (config.WindowMode == WindowMode.Unchanged) return "";
            string args = config.WindowMode == WindowMode.Exclusive ? " -screen-fullscreen 1 -window-mode exclusive" : " -screen-fullscreen 0";
            if (config.WindowMode == WindowMode.Exclusive && !string.IsNullOrEmpty(config.MonitorId))
            {
                int index = Monitors().FindIndex(m => m.Id == config.MonitorId);
                if (index < 0) throw new IOException("目标显示器已断开。");
                args += " -monitor " + (index + 1);
            }
            if (config.CustomMode) args += " -screen-width " + config.Width + " -screen-height " + config.Height;
            return args;
        }

        private static string RecoveryPath
        {
            get { return Path.Combine(Path.GetDirectoryName(AppConfig.LocalAppDataConfigFilePath), "display-recovery.dat"); }
        }

        private readonly string journal;
        private uint pid, originalPriority, requestedPriority;
        private SafeProcessHandle priorityHandle;
        internal Func<uint,bool,uint,SafeProcessHandle> OpenPriority = NativeMethods.OpenProcess;
        internal Func<IntPtr,uint,bool> SetPriority = SetPriorityClass;
        private long created;
        private IntPtr window;
        private int style, extended, newStyle, newExtended;
        private Rectangle original, applied;
        private Rect originalNormal, appliedNormal;
        private string monitorId, originalMonitor;
        private Mode before, requested;
        private bool changeMode;
        private bool pending;
        private bool fullscreen;
        private bool disconnected;
        private Rectangle lastWorkArea, lastBounds;
        private long nextTopologyCheck;

        internal DisplayManager(string path = null) { journal = path ?? RecoveryPath; }

        private static void SaveMode(BinaryWriter writer, Mode mode)
        {
            writer.Write(mode.Width);
            writer.Write(mode.Height);
            writer.Write(mode.Hz);
            writer.Write(mode.Bits);
            writer.Write(mode.Flags);
        }

        private static Mode ReadMode(BinaryReader reader)
        {
            return new Mode { Size = 220, Width = reader.ReadInt32(), Height = reader.ReadInt32(),
                Hz = reader.ReadInt32(), Bits = reader.ReadInt32(), Flags = reader.ReadInt32() };
        }

        private void Persist()
        {
            Directory.CreateDirectory(Path.GetDirectoryName(journal));
            string temp = journal + "." + Guid.NewGuid().ToString("N");
            try
            {
                using (var file = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                using (var writer = new BinaryWriter(file))
                {
                    writer.Write("PP-display-1");
                    writer.Write(pid);
                    writer.Write(created);
                    writer.Write(monitorId);
                    writer.Write(changeMode);
                    SaveMode(writer, before);
                    SaveMode(writer, requested);
                    writer.Write(originalMonitor);
                    writer.Write(window.ToInt64());
                    writer.Write(originalPriority);
                    writer.Write(requestedPriority);
                    writer.Write(style);
                    writer.Write(extended);
                    writer.Write(newStyle);
                    writer.Write(newExtended);
                    foreach (Rectangle bounds in new[] { original, applied })
                    {
                        writer.Write(bounds.X);
                        writer.Write(bounds.Y);
                        writer.Write(bounds.Width);
                        writer.Write(bounds.Height);
                    }
                    writer.Flush();
                    file.Flush(true);
                }
                File.Move(temp, journal);
                pending = true;
            }
            finally { if (File.Exists(temp)) File.Delete(temp); }
        }

        internal static Mode TestMode(MonitorTarget monitor, Mode mode)
        {
            Mode native = Modes(monitor).Find(m => m.Same(mode));
            if (native.Width == 0) throw new IOException("目标显示器不支持该分辨率或刷新率。");
            native.Fields = 0x80000 | 0x100000 | 0x400000; // width, height, frequency
            // CDS_TEST validates the request without changing the desktop.
            if (ChangeDisplaySettingsExW(monitor.Screen.DeviceName, ref native, IntPtr.Zero, 2, IntPtr.Zero) != 0)
                throw new IOException("Windows 显示模式预检失败。");
            return native;
        }

        private static void Change(MonitorTarget monitor, Mode mode)
        {
            Mode native = TestMode(monitor, mode);
            if (ChangeDisplaySettingsExW(monitor.Screen.DeviceName, ref native, IntPtr.Zero, 4, IntPtr.Zero) != 0)
                throw new IOException("Windows 拒绝切换临时显示模式。");
            Mode current = new Mode { Size = 220 };
            if (!EnumDisplaySettingsW(monitor.Screen.DeviceName, -1, ref current) || !current.Same(mode))
                throw new IOException("Windows 显示模式回读失败。");
        }

        private void RestoreMode()
        {
            if (!changeMode) return;
            MonitorTarget monitor = Find(monitorId);
            if (monitor == null) throw new IOException(Disconnected);
            if (monitor.Current.Same(before)) return;
            if (!monitor.Current.Same(requested)) throw new IOException(ChangedMode);
            Change(monitor, before);
        }

        private const string Disconnected = "原显示器已断开，请重新连接原屏后重开工具。";
        private const string ChangedMode = "显示模式已更改，保留当前桌面。请核对显示设置，确认后再恢复原模式并重开工具。";

        internal string Recover()
        {
            if (!File.Exists(journal)) return null;
            string guidance = @"恢复记录损坏或不可读。请备份 %LOCALAPPDATA%\PetitPlanetFpsUnlocker\display-recovery.dat 并反馈。";
            try
            {
                using (var reader = new BinaryReader(File.OpenRead(journal)))
                {
                    if (reader.BaseStream.Length > 16384 || reader.ReadString() != "PP-display-1") throw new InvalidDataException();
                    pid = reader.ReadUInt32();
                    created = reader.ReadInt64();
                    monitorId = reader.ReadString();
                    changeMode = reader.ReadBoolean();
                    before = ReadMode(reader);
                    requested = ReadMode(reader);
                    reader.ReadString(); // original monitor; the old window is gone once its process exits
                    if (pid == 0 || created <= 0 || string.IsNullOrEmpty(monitorId) ||
                        reader.BaseStream.Length - reader.BaseStream.Position != 64)
                        throw new InvalidDataException();
                }
                guidance = "旧游戏仍在运行或无法确认已退出，请退出旧游戏后重开工具。";
                using (var process = NativeMethods.OpenProcess(0x1000 | 0x100000, false, pid))
                {
                    if (process.IsInvalid && Marshal.GetLastWin32Error() != 87) throw new IOException("无法确认旧进程是否退出。");
                    if (!process.IsInvalid)
                    {
                        long start, end, kernel, user;
                        if (!NativeMethods.GetProcessTimes(process.DangerousGetHandle(), out start, out end, out kernel, out user))
                            throw new IOException("无法确认旧会话。");
                        if (start == created && NativeMethods.WaitForSingleObject(process.DangerousGetHandle(), 0) != 0)
                            throw new IOException("旧游戏仍在运行或无法确认退出，请退出游戏后重试恢复。");
                    }
                }
                guidance = "请核对原显示器、显示模式及记录访问权限后重开工具。";
                RestoreMode();
                File.Delete(journal);
                return "已清理上次会话并核对原显示配置。";
            }
            catch (Exception ex)
            {
                if (ex.Message == Disconnected || ex.Message == ChangedMode) guidance = ex.Message;
                return "恢复未完成，已保留记录。" + guidance +
                    "\n记录未解决前，显示、窗口或优先级调整可能无法应用。帧率监控状态请查看当前会话。";
            }
        }

        internal static int ReadStyle(IntPtr hwnd, int index)
        {
            NativeMethods.SetLastError(0);
            int value = GetWindowLongW(hwnd, index);
            if (value == 0 && Marshal.GetLastWin32Error() != 0) throw new Win32Exception();
            return value;
        }

        private void RestoreStyle(int index, int previous, int desired)
        {
            int changed = previous ^ desired;
            if (changed == 0) return;
            int current = ReadStyle(window, index);
            // Only restore bits changed by this session. Preserve runtime changes such as visibility.
            int restored = (current & ~changed) | (previous & changed);
            if (current != restored) SetStyle(window, index, restored);
            if (((ReadStyle(window, index) ^ previous) & changed) != 0)
                throw new IOException("窗口样式恢复回读不一致。");
        }

        private static void SetStyle(IntPtr hwnd, int index, int value)
        {
            NativeMethods.SetLastError(0);
            if (SetWindowLongW(hwnd, index, value) == 0 && Marshal.GetLastWin32Error() != 0)
                throw new Win32Exception();
        }

        private Placement PlacementOfWindow()
        {
            var placement = new Placement { Length = Marshal.SizeOf(typeof(Placement)) };
            if (!OwnsWindow() || !GetWindowPlacement(window, ref placement))
                throw new IOException("无法确认窗口的还原位置。");
            return placement;
        }

        private void RestorePosition()
        {
            if (IsIconic(window))
            {
                // Placement uses workspace coordinates. Never feed the minimized
                // screen rectangle to SetWindowPos or bring a hidden window on screen.
                Placement current = PlacementOfWindow();
                if (current.Normal.Bounds == appliedNormal.Bounds && current.Normal.Bounds != originalNormal.Bounds)
                {
                    // Some window frameworks cache their client size when minimized and
                    // overwrite rcNormalPosition on the next restore. Give them a normal
                    // size notification without activation, then re-minimize even on error.
                    if ((ReadStyle(window, -16) & 0x10000000) == 0)
                        throw new IOException("窗口已隐藏，无法安全恢复其还原位置。");
                    current.Normal = originalNormal;
                    try
                    {
                        current.Show = 4; // SW_SHOWNOACTIVATE
                        if (!SetWindowPlacement(window, ref current)) throw new Win32Exception();
                        if (PlacementOfWindow().Normal.Bounds != originalNormal.Bounds &&
                            !SetWindowPlacement(window, ref current)) throw new Win32Exception();
                        if (PlacementOfWindow().Normal.Bounds != originalNormal.Bounds)
                            throw new IOException("窗口未接受原始尺寸。");
                    }
                    finally
                    {
                        current.Show = 7; // SW_SHOWMINNOACTIVE
                        if (OwnsWindow() && !SetWindowPlacement(window, ref current)) throw new Win32Exception();
                    }
                }
                if (!IsIconic(window) || PlacementOfWindow().Normal.Bounds != current.Normal.Bounds)
                    throw new IOException("最小化窗口的还原位置回读不一致。");
                return;
            }
            Rect rect;
            if (!GetWindowRect(window, out rect)) throw new Win32Exception();
            Rectangle restore = rect.Bounds == applied ? original : rect.Bounds;
            if (!Array.Exists(Screen.AllScreens, item => item.Bounds.IntersectsWith(restore)))
                restore = Fit(Screen.PrimaryScreen.WorkingArea, restore.Width, restore.Height);
            Position(restore);
            if (!GetWindowRect(window, out rect) || rect.Bounds != restore)
                throw new IOException("恢复窗口位置后回读不一致。");
        }

        private void Position(Rectangle bounds)
        {
            if (!SetWindowPos(window, IntPtr.Zero, bounds.X, bounds.Y, bounds.Width, bounds.Height, 0x34))
                throw new Win32Exception();
        }

        private bool OwnsWindow()
        {
            uint owner;
            return window != IntPtr.Zero && GetWindowThreadProcessId(window, out owner) != 0 && owner == pid;
        }

        internal static IntPtr GameWindow(uint processId, long start)
        {
            using (var process = Process.GetProcessById((int)processId))
            {
                if (process.StartTime.ToFileTimeUtc() != start) return IntPtr.Zero;
                IntPtr handle = process.MainWindowHandle;
                uint owner;
                return GetWindowThreadProcessId(handle, out owner) != 0 && owner == processId ? handle : IntPtr.Zero;
            }
        }

        internal bool LastApplyPriorityFailed { get; private set; }

        internal string Apply(AppConfig config, uint processId, long start, IntPtr handle, IntPtr hwnd, bool attached)
        {
            LastApplyPriorityFailed = false;
            if (!GameDiscovery.IsCurrent(handle, processId, start)) throw new IOException("游戏进程已变化。");
            pid = processId;
            created = start;
            var monitor = Find(config.MonitorId);
            if (monitor == null) throw new IOException("目标显示器已断开，请重新选择。");
            monitorId = monitor.Id;
            before = requested = monitor.Current;
            if (config.CustomMode)
            {
                requested = Modes(monitor).Find(m => m.Width == config.Width && m.Height == config.Height && m.Hz == config.Refresh);
                if (requested.Width == 0) throw new IOException("显示器不支持选定模式。");
            }
            changeMode = config.CustomMode && config.ChangeDesktop && !requested.Same(before);
            if (changeMode && !Modes(monitor).Exists(m => m.Same(before))) throw new IOException("原始模式无法可靠恢复。");
            if (config.WindowMode == WindowMode.Exclusive && attached) throw new IOException("接管时无法请求原生独占全屏。");
            // Priority 0 keeps the process's own setting. Do not open a setter by default.
            originalPriority = config.Priority == 0 ? 0 : GetPriorityClass(handle);
            requestedPriority = config.Priority == 1 ? 0x8000U : config.Priority == -1 ? 0x4000U : 0x20U;
            originalMonitor = "";
            if (config.WindowMode != WindowMode.Unchanged && config.WindowMode != WindowMode.Exclusive)
            {
                window = hwnd;
                Rect rect;
                if (!OwnsWindow() || !GetWindowRect(window, out rect)) throw new IOException("无法确认游戏窗口。");
                original = rect.Bounds;
                originalNormal = appliedNormal = PlacementOfWindow().Normal;
                originalMonitor = Screen.FromHandle(window).DeviceName;
                style = ReadStyle(window, -16);
                extended = ReadStyle(window, -20);
                if (style == 0) throw new Win32Exception();
                bool framed = config.WindowMode == WindowMode.Windowed;
                newStyle = framed ? (style & 0x7fffffff) | 0xcf0000 : (style & ~0xcf0000) | unchecked((int)0x80000000);
                newExtended = framed ? extended : extended & ~0x20301;
                int width = config.CustomMode ? requested.Width : original.Width;
                int height = config.CustomMode ? requested.Height : original.Height;
                if (framed && config.CustomMode)
                {
                    var client = new Rect { Right = width, Bottom = height };
                    if (!AdjustWindowRectExForDpi(ref client, newStyle, false, newExtended, GetDpiForWindow(window)))
                        throw new Win32Exception();
                    width = client.Bounds.Width;
                    height = client.Bounds.Height;
                }
                applied = config.WindowMode == WindowMode.FullWindow ? monitor.Screen.Bounds : Fit(monitor.Screen.WorkingArea, width, height);
            }
            fullscreen = config.WindowMode == WindowMode.FullWindow;
            lastWorkArea = monitor.Screen.WorkingArea;
            lastBounds = monitor.Screen.Bounds;
            Persist();
            if (changeMode) Change(monitor, requested);
            if (window != IntPtr.Zero)
            {
                if (!OwnsWindow()) throw new IOException("窗口已消失。");
                SetStyle(window, -16, newStyle);
                SetStyle(window, -20, newExtended);
                if (changeMode)
                {
                    MonitorTarget updated = Find(monitorId);
                    if (updated == null) throw new IOException("显示器已断开。");
                    applied = config.WindowMode == WindowMode.FullWindow ? updated.Screen.Bounds :
                        Fit(updated.Screen.WorkingArea, applied.Width, applied.Height);
                }
                Position(applied);
                appliedNormal = PlacementOfWindow().Normal;
                Rect actual;
                if (!OwnsWindow() || ((ReadStyle(window, -16) ^ newStyle) & unchecked((int)0x80cf0000)) != 0 ||
                    ((ReadStyle(window, -20) ^ newExtended) & 0x20301) != 0)
                    throw new IOException("游戏未接受指定窗口样式。");
                if (!GetWindowRect(window, out actual) || (fullscreen && actual.Bounds != applied) ||
                    (!fullscreen && !Screen.FromHandle(window).WorkingArea.Contains(actual.Bounds)))
                    throw new IOException("游戏未接受指定窗口位置或尺寸。");
                applied = actual.Bounds;
            }
            if (config.Priority != 0 && !ApplyPriority())
            {
                LastApplyPriorityFailed = true;
                const string message = "优先级调整失败或不受支持，帧率监控继续。已保留配置，将在下次启动或接管时重试。";
                DiagLogger.LogWarning("Priority", message);
                return message;
            }
            return config.WindowMode == WindowMode.Exclusive ? "已请求 Unity 独占全屏，实际模式需在游戏中确认。" : "已应用所选设置。";
        }

        private bool ApplyPriority()
        {
            if (originalPriority == 0 || originalPriority == 0x100) return false;
            if (originalPriority == requestedPriority) return true;
            // A separate optional capability, requested once and never used for FPS operations.
            SafeProcessHandle setter = OpenPriority(0x100000 | 0x1000 | 0x200, false, pid);
            try
            {
                if (setter.IsInvalid) return false;
                IntPtr h = setter.DangerousGetHandle();
                if (!GameDiscovery.IsCurrent(h,pid,created) || GetPriorityClass(h) != originalPriority ||
                    !SetPriority(h,requestedPriority)) return false;
                priorityHandle = setter;
                return GetPriorityClass(h) == requestedPriority;
            }
            finally { if (priorityHandle != setter) setter.Dispose(); }
        }

        internal string RefreshTopology(long elapsed)
        {
            if (!pending || window == IntPtr.Zero || elapsed < nextTopologyCheck || !OwnsWindow() || IsIconic(window)) return null;
            nextTopologyCheck = elapsed + 3000;
            MonitorTarget target = Find(monitorId);
            bool missing = target == null;
            if (missing) target = Find("");
            if (target == null) return "无法确认可用显示器，已暂停窗口调整。";
            if (missing == disconnected && target.Screen.Bounds == lastBounds && target.Screen.WorkingArea == lastWorkArea)
                return null;
            Rectangle next = fullscreen ? target.Screen.Bounds : Fit(target.Screen.WorkingArea, applied.Width, applied.Height);
            Position(next);
            appliedNormal = PlacementOfWindow().Normal;
            Rect actual;
            if (!GetWindowRect(window, out actual) || (fullscreen ? actual.Bounds != next :
                !target.Screen.WorkingArea.Contains(actual.Bounds)))
                throw new IOException("窗口未能移到目标显示区域。");
            applied = actual.Bounds;
            disconnected = missing;
            lastBounds = target.Screen.Bounds;
            lastWorkArea = target.Screen.WorkingArea;
            return missing ? "目标显示器断开，窗口已移到主显示器。" : "已按新的显示器布局调整游戏窗口。";
        }

        internal string Restore(IntPtr handle)
        {
            if (!pending) return null;
            var issues = new List<string>();
            try { RestoreMode(); }
            catch (Exception ex) { issues.Add(ex.Message); }
            if (GameDiscovery.IsCurrent(handle, pid, created))
            {
                if (OwnsWindow())
                {
                    try
                    {
                        RestoreStyle(-16, style, newStyle);
                        RestoreStyle(-20, extended, newExtended);
                        RestorePosition();
                    }
                    catch (Exception ex) { issues.Add(ex.Message); }
                }
                if (priorityHandle != null)
                {
                    IntPtr h = priorityHandle.DangerousGetHandle();
                    uint current = GameDiscovery.IsCurrent(h,pid,created) ? GetPriorityClass(h) : 0;
                    if (current == 0 || (current == requestedPriority && (!SetPriority(h,originalPriority) ||
                        GetPriorityClass(h) != originalPriority)))
                        issues.Add("无法恢复原进程优先级。");
                }
            }
            else if (NativeMethods.WaitForSingleObject(handle, 0) != 0) issues.Add("无法确认会话退出。");
            if (priorityHandle != null) { priorityHandle.Dispose(); priorityHandle = null; }
            if (issues.Count == 0)
            {
                try { File.Delete(journal); pending = false; }
                catch (Exception ex) { issues.Add(DiagLogger.RedactSensitivePaths(ex.Message)); }
            }
            return issues.Count == 0 ? null : "恢复未完成，已保留记录。" +
                DiagLogger.RedactSensitivePaths(string.Join(" ", issues)) +
                "\n记录未解决前，显示、窗口或优先级调整可能无法应用。帧率监控状态请查看当前会话。";
        }
    }
}
