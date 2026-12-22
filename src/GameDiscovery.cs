using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32;

namespace PetitPlanetFpsUnlocker
{
    internal sealed class GameCandidate
    {
        internal uint Pid, ParentPid;
        internal long Created;
        internal string Key { get { return Pid + "/" + Created; } }
    }

    // One observation per discovery tick. A PID alone must never suppress a new process.
    internal sealed class DiscoveryWindow
    {
        private string seen, handled, stopped;
        private int ticks;

        internal enum Decision { Ignore, Debounce, WaitForModule, Timeout, Attach }

        internal Decision Observe(GameCandidate game, Func<GameCandidate, bool> ready)
        {
            var result = BeginObservation(game);
            return result == Decision.Attach && !ready(game) ? WaitForModule(game) : result;
        }

        internal Decision BeginObservation(GameCandidate game)
        {
            if (game == null) { seen = null; return Decision.Ignore; }
            if (Ignored(game)) return Decision.Ignore;
            if (seen != game.Key) { seen = game.Key; ticks = 0; }
            if (++ticks < 3) return Decision.Debounce;
            return Decision.Attach;
        }

        internal Decision WaitForModule(GameCandidate game)
        {
            if (ticks < 60) return Decision.WaitForModule;
            handled = game.Key;
            return Decision.Timeout;
        }

        internal bool Ignored(GameCandidate game) { return game.Key == stopped || game.Key == handled; }
        internal void Handled(GameCandidate game) { handled = game.Key; }
        internal void Stop(string key) { stopped = key; }
        internal void Reset(bool resume)
        {
            seen = null;
            if (resume) handled = stopped = null;
        }
    }

    internal static class GameDiscovery
    {
        private const string Launcher = @"SOFTWARE\miHoYo\HYP\1_1";
        private const string Applications = @"SOFTWARE\Microsoft\Windows\CurrentVersion\";

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct ProcessEntry
        {
            internal uint Size, Usage, Pid;
            internal UIntPtr Heap;
            internal uint Module, Threads, Parent;
            internal int Priority;
            internal uint Flags;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)]
            internal string Name;
        }

        [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        private static extern bool Process32FirstW(IntPtr snapshot, ref ProcessEntry entry);
        [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        private static extern bool Process32NextW(IntPtr snapshot, ref ProcessEntry entry);
        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool ProcessIdToSessionId(uint pid, out uint session);
        [DllImport("kernel32.dll", EntryPoint = "OpenProcess", SetLastError = true)]
        private static extern IntPtr OpenSession(uint access, bool inherit, uint pid);
        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern uint GetProcessId(IntPtr process);

        internal static bool IsCurrent(IntPtr process, uint pid, long created)
        {
            ModuleResult ignored;
            return IsCurrent(process, pid, created, out ignored);
        }

        internal static bool IsCurrent(IntPtr process, uint pid, long created, out ModuleResult failure)
        {
            long start, exit, kernel, user;
            uint actual = GetProcessId(process);
            if (actual == 0)
                failure = ModuleResult.Fail(ModuleState.CheckFailed, "GetProcessId", Marshal.GetLastWin32Error());
            else if (!NativeMethods.GetProcessTimes(process, out start, out exit, out kernel, out user))
                failure = ModuleResult.Fail(ModuleState.CheckFailed, "GetProcessTimes", Marshal.GetLastWin32Error());
            else if (actual != pid || start != created)
                failure = ModuleResult.Fail(ModuleState.IdentityFailed, "PID/CreationTime");
            else
            {
                uint wait = NativeMethods.WaitForSingleObject(process, 0);
                if (wait == NativeMethods.WAIT_TIMEOUT) { failure = new ModuleResult(); return true; }
                failure = ModuleResult.Fail(wait == 0 ? ModuleState.Exited : ModuleState.CheckFailed,
                    "WaitForSingleObject", wait == NativeMethods.WAIT_FAILED ? Marshal.GetLastWin32Error() : 0);
            }
            return false;
        }

        internal delegate IntPtr ProcessOpener(uint access, bool inherit, uint pid, out int error);
        private static IntPtr OpenCore(uint access, bool inherit, uint pid, out int error)
        {
            IntPtr process = OpenSession(access,inherit,pid);
            error = process == IntPtr.Zero ? Marshal.GetLastWin32Error() : 0;
            return process;
        }

        internal static IntPtr OpenCandidate(GameCandidate candidate, out ModuleResult failure, ProcessOpener open = null)
        {
            // Synchronize, query information and the existing FPS read/write operations.
            const uint access = 0x100000 | 0x400 | 0x38;
            int error;
            IntPtr process = (open ?? OpenCore)(access, false, candidate.Pid, out error);
            failure = new ModuleResult();
            if (process == IntPtr.Zero)
            {
                failure = ModuleResult.Fail(ModuleState.CheckFailed, "OpenProcess", error);
                return IntPtr.Zero;
            }
            if (IsCurrent(process, candidate.Pid, candidate.Created, out failure)) return process;
            NativeMethods.CloseHandle(process);
            return IntPtr.Zero;
        }

        internal static GameCandidate FindSingle(out string error)
        {
            ModuleResult ignored;
            return FindSingle(out error, out ignored);
        }

        private static readonly uint CurrentSessionId = GetCurrentSessionId();
        private static uint GetCurrentSessionId()
        {
            using (var current = Process.GetCurrentProcess()) return (uint)current.SessionId;
        }

        internal static GameCandidate FindSingle(out string error, out ModuleResult failure)
        {
            error = null;
            failure = new ModuleResult();
            GameCandidate found = null;
            uint session = CurrentSessionId;
            IntPtr snapshot = NativeMethods.CreateToolhelp32Snapshot(2, 0);
            if (snapshot == NativeMethods.INVALID_HANDLE_VALUE) { failure = ModuleResult.Fail(ModuleState.EnumerationFailed, "CreateToolhelp32Snapshot/Processes", Marshal.GetLastWin32Error()); error = failure.Message; return null; }
            try
            {
                var item = new ProcessEntry { Size = (uint)Marshal.SizeOf(typeof(ProcessEntry)) };
                bool more = Process32FirstW(snapshot, ref item);
                if (!more)
                {
                    failure = ModuleResult.Fail(ModuleState.EnumerationFailed, "Process32FirstW", Marshal.GetLastWin32Error());
                    error = failure.Message;
                    return null;
                }
                while (more)
                {
                    if (string.Equals(item.Name, "PetitPlanet.exe", StringComparison.OrdinalIgnoreCase))
                    {
                        uint owner;
                        if (!ProcessIdToSessionId(item.Pid, out owner)) { failure = ModuleResult.Fail(ModuleState.EnumerationFailed, "ProcessIdToSessionId", Marshal.GetLastWin32Error()); error = failure.Message; return null; }
                        if (owner == session)
                        {
                            if (found != null) { error = "检测到多个游戏进程，请仅保留一个再接管。"; return null; }
                            using (var handle = NativeMethods.OpenProcess(0x1000, false, item.Pid))
                            {
                                long start, end, kernel, user;
                                if (handle.IsInvalid || !NativeMethods.GetProcessTimes(handle.DangerousGetHandle(),
                                    out start, out end, out kernel, out user))
                                { failure = ModuleResult.Fail(ModuleState.EnumerationFailed, handle.IsInvalid ? "OpenProcess" : "GetProcessTimes", Marshal.GetLastWin32Error()); error = failure.Message; return null; }
                                found = new GameCandidate { Pid = item.Pid, ParentPid = item.Parent, Created = start };
                            }
                        }
                    }
                    more = Process32NextW(snapshot, ref item);
                }
                int code = Marshal.GetLastWin32Error();
                if (code != 18)
                {
                    failure = ModuleResult.Fail(ModuleState.Incomplete, "Process32NextW", code);
                    error = failure.Message;
                    return null;
                }
                return found;
            }
            finally { NativeMethods.CloseHandle(snapshot); }
        }

        internal static ModuleResult InspectModule(GameCandidate candidate)
        {
            using (var process = NativeMethods.OpenProcess(0x100000 | 0x410, false, candidate.Pid))
            {
                if (process.IsInvalid) return ModuleResult.Fail(ModuleState.EnumerationFailed, "OpenProcess", Marshal.GetLastWin32Error());
                var handle = process.DangerousGetHandle();
                ModuleResult failure;
                if (!IsCurrent(handle, candidate.Pid, candidate.Created, out failure)) return failure;
                var result = ModuleQuery.SystemQuery.Query(handle, candidate.Pid, "UnityPlayer.dll");
                GC.KeepAlive(process);
                return result;
            }
        }

        private static string ReadValue(RegistryKey root, string key, string name)
        {
            using (var sub = root.OpenSubKey(key, false))
                return sub == null ? null : sub.GetValue(name) as string;
        }

        internal static IEnumerable<string> InstallPaths(RegistryKey root)
        {
            var paths = new List<string>();
            AddPath(paths, ReadValue(root, Launcher + @"\hyg_cn", "GameInstallPath"));
            AddPath(paths, ReadValue(root, Applications + @"App Paths\PetitPlanet.exe", null));
            using (var uninstall = root.OpenSubKey(Applications + "Uninstall", false))
            {
                if (uninstall != null)
                    foreach (string key in uninstall.GetSubKeyNames())
                    {
                        if (!key.StartsWith("hyg_", StringComparison.OrdinalIgnoreCase) &&
                            !key.StartsWith("PetitPlanet", StringComparison.OrdinalIgnoreCase)) continue;
                        AddPath(paths, ReadValue(uninstall, key, "InstallLocation"));
                    }
            }
            return paths;
        }

        internal static void AddPath(List<string> paths, string value)
        {
            if (string.IsNullOrWhiteSpace(value)) return;
            string path = value.Trim().Trim('"');
            if (path.IndexOfAny(Path.GetInvalidPathChars()) >= 0) return;
            if (!path.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) path = Path.Combine(path, "PetitPlanet.exe");
            string selected, dll, error;
            if (FpsUnlockerEngine.ValidateGameExecutablePath(path, out selected, out error) &&
                FpsUnlockerEngine.ValidateUnityPlayerPath(Path.Combine(Path.GetDirectoryName(selected), "UnityPlayer.dll"),
                    out dll, out error)) paths.Add(selected);
        }

        internal static string FindInstallation()
        {
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (RegistryHive hive in new[] { RegistryHive.CurrentUser, RegistryHive.LocalMachine })
            foreach (RegistryView view in new[] { RegistryView.Registry64, RegistryView.Registry32 })
            {
                try
                {
                    using (var root = RegistryKey.OpenBaseKey(hive, view))
                    foreach (string path in InstallPaths(root))
                    {
                        if (!seen.Add(path)) continue;
                        LaunchFiles files = null;
                        try
                        {
                            string exe, dir, version, error;
                            uint rva, size;
                            bool known, prompt;
                            if (FpsUnlockerEngine.ValidateProtectedTarget(path, null, out files, out exe, out dir,
                                out rva, out size, out version, out known, out prompt, out error)) return exe;
                        }
                        finally { if (files != null) files.Dispose(); }
                    }
                }
                catch (Exception ex) { DiagLogger.LogException("Discovery", "Registry", ex); }
            }
            return null;
        }

        // A vanished parent provides no provenance. Automatic attachment still requires
        // a signed, registry-discovered installation and live image verification.
        internal static bool CheckLauncher(GameCandidate candidate, out string detail)
        {
            detail = "启动器已退出，按已验签安装目录核对。";
            using (var parent = NativeMethods.OpenProcess(0x1000, false, candidate.ParentPid))
            {
                if (parent.IsInvalid) return Marshal.GetLastWin32Error() == 87;
                long created, exit, kernel, user;
                if (!NativeMethods.GetProcessTimes(parent.DangerousGetHandle(), out created, out exit, out kernel, out user)) return false;
                if (created > candidate.Created) return true;
                var path = new StringBuilder(32768);
                int count = path.Capacity;
                if (!NativeMethods.QueryProcessImageName(parent, 0, path, ref count)) return false;
                string install = ReadValue(Registry.CurrentUser, Launcher, "InstallPath");
                if (string.IsNullOrWhiteSpace(install) || !string.Equals(path.ToString(),
                    Path.Combine(install, "launcher.exe"), StringComparison.OrdinalIgnoreCase)) return false;
                AuthenticodeTrustStatus status;
                int hr;
                string cn, error;
                if (!FpsUnlockerEngine.VerifyFileAuthenticode(path.ToString(), FpsUnlockerEngine.ExpectedExePublishers,
                    out status, out hr, out cn, out error)) return false;
                detail = "已核对启动器路径、创建时间和签名。";
                return true;
            }
        }
    }
}
