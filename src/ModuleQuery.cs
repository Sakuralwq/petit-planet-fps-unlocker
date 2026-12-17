using System;
using System.Runtime.InteropServices;
using System.Text;

namespace PetitPlanetFpsUnlocker
{
    internal enum ModuleState
    {
        Unknown, Found, Empty, Absent, Duplicate, Incomplete, EnumerationFailed, NameFailed,
        InfoFailed, Transient, AccessDenied, IdentityFailed, Exited, CheckFailed, Cancelled, Timeout
    }

    internal struct ModuleResult
    {
        internal ModuleState State;
        internal string Api;
        internal int Error;
        internal IntPtr Base;
        internal uint Size;

        internal static ModuleResult Fail(ModuleState state, string api, int error = 0)
        {
            if (error == 5 && api != "WaitForSingleObject") state = ModuleState.AccessDenied;
            return new ModuleResult { State = state, Api = api, Error = error };
        }

        internal static ModuleResult Found(IntPtr address, uint size, string api)
        {
            if (address == IntPtr.Zero || size == 0) return Fail(ModuleState.Incomplete, api);
            return new ModuleResult { State = ModuleState.Found, Base = address, Size = size, Api = api };
        }

        internal string Code { get { return Error == 0 ? "未知" : Error.ToString(); } }
        internal string Message
        {
            get
            {
                string cause;
                switch (State)
                {
                    case ModuleState.Absent: cause = "完整枚举未找到 UnityPlayer.dll"; break;
                    case ModuleState.Duplicate: cause = "发现多个同名模块"; break;
                    case ModuleState.AccessDenied: cause = "访问被拒绝，无法继续核验"; break;
                    case ModuleState.Incomplete: cause = "模块枚举不完整"; break;
                    case ModuleState.IdentityFailed: cause = "映像身份、基址或大小核验失败"; break;
                    case ModuleState.CheckFailed: cause = "无法确认进程状态"; break;
                    case ModuleState.Exited: cause = "进程已退出"; break;
                    case ModuleState.Cancelled: cause = "已取消"; break;
                    case ModuleState.Timeout: cause = "模块查询超时"; break;
                    default: cause = "无法查询模块"; break;
                }
                return "监控已停止：" + cause + "（" + Api + "，错误码 " + Code + "）" + FpsUnlockerEngine.PermissionHint(Error);
            }
        }

        internal void Log(string mode, string stage, long ms, int retry, string process, string outcome)
        {
            DiagLogger.LogInfo("Module", string.Format(
                "ms={0} mode={1} stage={2} api={3} error={4} process={5} class={6} retries={7} result={8}",
                ms, mode, stage, Api, Code, process, State, retry, outcome));
        }
    }

    // Native calls are isolated here so a short buffer or a late traversal failure
    // can be reproduced without changing the production enumeration algorithm.
    internal class ModuleQuery
    {
        internal static readonly ModuleQuery SystemQuery = new ModuleQuery();
        private const int Limit = 65536;
        [ThreadStatic] private static IntPtr[] buffer;
        [ThreadStatic] private static StringBuilder name;

        // null denotes success. Preserve all 32 bits of even an unusual last-error value.
        internal virtual int? Enumerate(IntPtr process, IntPtr[] items, out uint bytes)
        {
            return NativeMethods.EnumProcessModulesEx(process, items, (uint)(items.Length * IntPtr.Size),
                out bytes, NativeMethods.LIST_MODULES_64BIT) ? (int?)null : Marshal.GetLastWin32Error();
        }

        internal virtual uint Name(IntPtr process, IntPtr module, StringBuilder text, out int error)
        {
            uint length = NativeMethods.GetModuleBaseNameW(process, module, text, (uint)text.Capacity);
            error = length == 0 ? Marshal.GetLastWin32Error() : 0;
            return length;
        }

        internal virtual int? Information(IntPtr process, IntPtr module, out NativeMethods.MODULEINFO info)
        {
            return NativeMethods.GetModuleInformation(process, module, out info,
                (uint)Marshal.SizeOf(typeof(NativeMethods.MODULEINFO))) ? (int?)null : Marshal.GetLastWin32Error();
        }

        internal ModuleResult Query(IntPtr process, uint pid, string target)
        {
            try { return Psapi(process, target); }
            catch (DllNotFoundException) { return Snapshot(pid, target); }
            catch (EntryPointNotFoundException) { return Snapshot(pid, target); }
        }

        private ModuleResult Psapi(IntPtr process, string target)
        {
            const string api = "EnumProcessModulesEx";
            if (buffer == null) buffer = new IntPtr[256];
            if (name == null) name = new StringBuilder(512);
            uint bytes;
            for (int pass = 0; ; pass++)
            {
                int? err = Enumerate(process, buffer, out bytes);
                if (err.HasValue) return ModuleResult.Fail(err == 24 ? ModuleState.Transient : ModuleState.EnumerationFailed, api, err.Value);
                if (bytes == 0) return ModuleResult.Fail(ModuleState.Empty, api);
                if (bytes % IntPtr.Size != 0 || bytes / IntPtr.Size > Limit)
                    return ModuleResult.Fail(ModuleState.Incomplete, api);
                if (bytes <= buffer.Length * IntPtr.Size) break;
                if (pass != 0) return ModuleResult.Fail(ModuleState.Incomplete, api + "/resize");
                buffer = new IntPtr[bytes / IntPtr.Size];
            }
            IntPtr candidate = IntPtr.Zero;
            for (int i = 0; i < bytes / IntPtr.Size; i++)
            {
                if (buffer[i] == IntPtr.Zero) return ModuleResult.Fail(ModuleState.Incomplete, api);
                name.Clear();
                int error;
                uint length = Name(process, buffer[i], name, out error);
                if (length == 0) return ModuleResult.Fail(ModuleState.NameFailed, "GetModuleBaseNameW", error);
                if (length >= name.Capacity - 1 || length != name.Length)
                    return ModuleResult.Fail(ModuleState.Incomplete, "GetModuleBaseNameW");
                if (length != target.Length || !string.Equals(name.ToString(), target, StringComparison.OrdinalIgnoreCase)) continue;
                if (candidate != IntPtr.Zero) return ModuleResult.Fail(ModuleState.Duplicate, "GetModuleBaseNameW");
                candidate = buffer[i];
            }
            if (candidate == IntPtr.Zero) return ModuleResult.Fail(ModuleState.Absent, api);
            NativeMethods.MODULEINFO info;
            int? code = Information(process, candidate, out info);
            if (code.HasValue) return ModuleResult.Fail(ModuleState.InfoFailed, "GetModuleInformation", code.Value);
            if (info.lpBaseOfDll != candidate) return ModuleResult.Fail(ModuleState.IdentityFailed, "GetModuleInformation");
            return ModuleResult.Found(candidate, info.SizeOfImage, "GetModuleInformation");
        }

        internal virtual IntPtr OpenSnapshot(uint pid, out int error)
        {
            IntPtr handle = NativeMethods.CreateToolhelp32Snapshot(
                NativeMethods.TH32CS_SNAPMODULE | NativeMethods.TH32CS_SNAPMODULE32, pid);
            error = Marshal.GetLastWin32Error();
            return handle;
        }

        internal virtual int? Next(IntPtr handle, bool first, ref NativeMethods.MODULEENTRY32W item)
        {
            bool ok = first ? NativeMethods.Module32FirstW(handle, ref item) : NativeMethods.Module32NextW(handle, ref item);
            return ok ? (int?)null : Marshal.GetLastWin32Error();
        }

        internal virtual void Close(IntPtr handle) { NativeMethods.CloseHandle(handle); }

        private ModuleResult Snapshot(uint pid, string target)
        {
            const string prefix = "PSAPI-unavailable/";
            int error;
            IntPtr handle = OpenSnapshot(pid, out error);
            if (handle == IntPtr.Zero || handle == NativeMethods.INVALID_HANDLE_VALUE)
                return ModuleResult.Fail(error == 24 ? ModuleState.Transient : ModuleState.EnumerationFailed,
                    prefix + "CreateToolhelp32Snapshot", error);
            try
            {
                var item = new NativeMethods.MODULEENTRY32W();
                item.dwSize = (uint)Marshal.SizeOf(item);
                var result = ModuleResult.Fail(ModuleState.Absent, prefix + "Module32NextW");
                for (int i = 0; i <= Limit; i++)
                {
                    string api = i == 0 ? prefix + "Module32FirstW" : prefix + "Module32NextW";
                    int? step = Next(handle, i == 0, ref item);
                    if (step == 18 && i != 0) return result;
                    if (step.HasValue) return ModuleResult.Fail(i == 0 ? ModuleState.EnumerationFailed :
                        ModuleState.Incomplete, api, step.Value);
                    if (i == Limit || item.th32ProcessID != pid || string.IsNullOrEmpty(item.szModule) ||
                        item.szModule.Length >= 255 || item.modBaseAddr == IntPtr.Zero || item.modBaseSize == 0 ||
                        item.hModule != item.modBaseAddr) return ModuleResult.Fail(ModuleState.Incomplete, api);
                    if (!string.Equals(item.szModule, target, StringComparison.OrdinalIgnoreCase)) continue;
                    if (result.State == ModuleState.Found) return ModuleResult.Fail(ModuleState.Duplicate, api);
                    result = ModuleResult.Found(item.modBaseAddr, item.modBaseSize, api);
                }
                return ModuleResult.Fail(ModuleState.Incomplete, prefix + "Module32NextW");
            }
            finally { Close(handle); }
        }
    }
}
