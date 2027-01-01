using System;
using System.Buffers;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using Microsoft.Win32.SafeHandles;

// Defense-in-depth: restrict unmanaged P/Invoke search strictly to ApplicationDirectory and System32
// (never CWD or PATH) so a rogue DLL in CWD can never hijack loading while OS system DLLs resolve cleanly.
[assembly: DefaultDllImportSearchPaths(DllImportSearchPath.ApplicationDirectory | DllImportSearchPath.System32)]

namespace PetitPlanetFpsUnlocker
{
    internal enum EngineState : uint
    {
        Idle = 0,
        Launching = 1,
        Initializing = 2,
        Monitoring = 3,
        MonitoringError = 4,
        UserStopped = 5,
        GameExited = 6,
        Disposing = 7,
        Disposed = 8
    }

    internal enum WindowMode
    {
        Unchanged = 0,
        Windowed = 1,
        Borderless = 2,
        FullWindow = 3,
        Exclusive = 4
    }

    internal enum WindowVisibility : uint
    {
        Unknown = 0,
        Visible = 1,
        NotVisible = 2
    }

    // Must match `pp_core::state::ModuleState` (`#[repr(u32)]`) exactly.
    internal enum ModuleState : uint
    {
        Unknown = 0,
        Found = 1,
        Empty = 2,
        Absent = 3,
        Duplicate = 4,
        Incomplete = 5,
        EnumerationFailed = 6,
        NameFailed = 7,
        InfoFailed = 8,
        Transient = 9,
        AccessDenied = 10,
        IdentityFailed = 11,
        Exited = 12,
        CheckFailed = 13,
        Cancelled = 14,
        Timeout = 15
    }

    internal sealed class GameCandidate
    {
        internal uint Pid;
        internal uint ParentPid;
        internal long Created;
        internal string Key => Pid + "/" + Created;
    }

    internal struct ModuleResult
    {
        internal ModuleState State;
        internal int Error;
        internal uint Size;
        internal ulong BaseAddress;
        internal string Message;

        internal void Log(string mode, string stage, long elapsedMs, int retries, string processState, string result)
        {
            string line = $"mode={mode} stage={stage} class={State} error={Error} ms={elapsedMs} retries={retries} process={processState} result={result}";
            DiagLogger.LogWarning("Module", line);
        }
    }

    internal readonly struct DisplayMode
    {
        internal readonly int Width, Height, Hz, Bits, Flags;
        internal DisplayMode(int width, int height, int hz, int bits, int flags)
        {
            Width = width; Height = height; Hz = hz; Bits = bits; Flags = flags;
        }
        public override string ToString() => $"{Width}×{Height} @ {Hz}Hz";
    }

    internal sealed class MonitorScreen
    {
        internal string DeviceName { get; init; } = string.Empty;
        internal bool Primary { get; init; }
    }

    internal sealed class MonitorTarget
    {
        internal string Id { get; init; } = string.Empty;
        internal string Label { get; init; } = string.Empty;
        internal MonitorScreen Screen { get; init; } = new MonitorScreen();
        internal DisplayMode Current { get; init; }
    }

    internal sealed class DiscoveryWindow
    {
        internal enum Decision { Ignore, Debounce, WaitForModule, Timeout, Attach }
        private string seen, handled, stopped;
        private int ticks;

        internal Decision BeginObservation(GameCandidate game)
        {
            if (game == null) { seen = null; return Decision.Ignore; }
            if (Ignored(game)) return Decision.Ignore;
            string key = game.Key;
            if (seen != key) { seen = key; ticks = 0; }
            ticks++;
            return ticks < 3 ? Decision.Debounce : Decision.Attach;
        }

        internal Decision WaitForModule(GameCandidate game)
        {
            if (game == null) return Decision.Ignore;
            if (ticks < 60) return Decision.WaitForModule;
            handled = game.Key;
            return Decision.Timeout;
        }

        internal bool Ignored(GameCandidate game) => game == null || game.Key == handled || game.Key == stopped;
        internal void Handled(GameCandidate game) { if (game != null) handled = game.Key; }
        internal void Stop(string key) { if (key != null) stopped = key; }
        internal void Reset(bool resume) { seen = null; if (resume) { handled = null; stopped = null; } }
    }

    #region SafeHandles

    internal sealed class PpGateSafeHandle : SafeHandleZeroOrMinusOneIsInvalid
    {
        internal PpGateSafeHandle() : base(true) { }
        internal PpGateSafeHandle(IntPtr ptr) : base(true) { SetHandle(ptr); }
        protected override bool ReleaseHandle()
        {
            NativeCore.pp_lifetime_release_gate(handle);
            return true;
        }
    }

    internal sealed class PpConfigSafeHandle : SafeHandleZeroOrMinusOneIsInvalid
    {
        internal PpConfigSafeHandle() : base(true) { }
        internal PpConfigSafeHandle(IntPtr ptr) : base(true) { SetHandle(ptr); }
        protected override bool ReleaseHandle()
        {
            NativeCore.pp_config_free(handle);
            return true;
        }
    }

    internal sealed class PpEngineSafeHandle : SafeHandleZeroOrMinusOneIsInvalid
    {
        // Keep unmanaged callback delegates rooted on the SafeHandle itself so they cannot be
        // garbage-collected if `FpsUnlockerEngine.Dispose()` runs while a background P/Invoke
        // call still holds a SafeHandle refcount (deferring `ReleaseHandle()`).
        private readonly NativeCore.PpStateCallback stateCb;
        private readonly NativeCore.PpStatusCallback statusCb;
        private readonly NativeCore.PpVoidCallback exitedCb;

        internal PpEngineSafeHandle() : base(true) { }
        internal PpEngineSafeHandle(
            IntPtr ptr,
            NativeCore.PpStateCallback stateCb = null,
            NativeCore.PpStatusCallback statusCb = null,
            NativeCore.PpVoidCallback exitedCb = null) : base(true)
        {
            this.stateCb = stateCb;
            this.statusCb = statusCb;
            this.exitedCb = exitedCb;
            SetHandle(ptr);
        }
        protected override bool ReleaseHandle()
        {
            NativeCore.pp_engine_destroy(handle);
            GC.KeepAlive(stateCb);
            GC.KeepAlive(statusCb);
            GC.KeepAlive(exitedCb);
            return true;
        }
    }

    internal sealed class PpHudSettingsSafeHandle : SafeHandleZeroOrMinusOneIsInvalid
    {
        internal PpHudSettingsSafeHandle() : base(true) { }
        internal PpHudSettingsSafeHandle(IntPtr ptr) : base(true) { SetHandle(ptr); }
        protected override bool ReleaseHandle()
        {
            NativeCore.pp_hud_settings_free(handle);
            return true;
        }
    }

    internal sealed class PpHudManagerSafeHandle : SafeHandleZeroOrMinusOneIsInvalid
    {
        internal PpHudManagerSafeHandle() : base(true) { }
        internal PpHudManagerSafeHandle(IntPtr ptr) : base(true) { SetHandle(ptr); }
        protected override bool ReleaseHandle()
        {
            NativeCore.pp_hud_manager_destroy(handle);
            return true;
        }
    }

    #endregion

    internal static class NativeCore
    {
        internal const string DllName = "petit_planet_core.dll";
        // v2: PpConfigFields gained the trailing 32-bit multi_instance_count (36 -> 40 bytes).
        internal const uint ExpectedAbiVersion = 2u;

        internal const int PP_OK = 0;
        internal const int PP_ERR_INVALID_ARG = -1;
        internal const int PP_ERR_NULL_PTR = -2;
        internal const int PP_ERR_BUFFER_TOO_SMALL = -3;
        internal const int PP_ERR_STRUCT_SIZE = -4;
        internal const int PP_ERR_IO = -5;
        internal const int PP_ERR_CANCELLED = -6;
        internal const int PP_ERR_NOT_FOUND = -7;
        internal const int PP_ERR_CONFLICT = -8;
        internal const int PP_ERR_ACCESS_DENIED = -9;
        internal const int PP_ERR_INVALID_STATE = -10;
        internal const int PP_ERR_NEEDS_CONFIRM = -11;
        internal const int PP_ERR_FAILED = -12;
        internal const int PP_ERR_PANIC = -99;

        internal const uint PP_CFG_STR_GAME_PATH = 0u;
        internal const uint PP_CFG_STR_LAUNCH_ARGS = 1u;
        internal const uint PP_CFG_STR_MONITOR_ID = 2u;
        internal const uint PP_CFG_STR_MAIN_LANGUAGE = 3u;
        internal const uint PP_CFG_STR_LITE_LANGUAGE = 4u;

        internal const uint PP_CFG_FLAG_CUSTOM_MODE = 1u << 0;
        internal const uint PP_CFG_FLAG_CHANGE_DESKTOP = 1u << 1;
        internal const uint PP_CFG_FLAG_AUTO_CLOSE = 1u << 2;
        internal const uint PP_CFG_FLAG_REDUCE_BG = 1u << 3;
        internal const uint PP_CFG_FLAG_AUTO_ATTACH = 1u << 4;
        internal const uint PP_CFG_FLAG_MIN_ON_LAUNCH = 1u << 5;
        internal const uint PP_CFG_FLAG_MIN_TO_TRAY = 1u << 6;
        internal const uint PP_CFG_FLAG_UNLOCK_MULTI_INSTANCE = 1u << 7;
        // Opt-out: clear means the built-in in-process FPS agent is enabled (default).
        internal const uint PP_CFG_FLAG_FPS_AGENT_DISABLED = 1u << 8;
        internal static bool HudRuntimeActive;

        private const uint LOAD_LIBRARY_SEARCH_APPLICATION_DIR = 0x00000200;
        private const uint LOAD_LIBRARY_SEARCH_SYSTEM32 = 0x00000800;

        [DllImport("kernel32.dll", SetLastError = true)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        private static extern bool SetDefaultDllDirectories(uint directoryFlags);

        internal static void InitializeProcessSecurity()
        {
            SetDefaultDllDirectories(LOAD_LIBRARY_SEARCH_APPLICATION_DIR | LOAD_LIBRARY_SEARCH_SYSTEM32);
            uint abi = pp_abi_version();
            if (CallUtf8(pp_product_version, out string version, 32) != PP_OK || version != ProductInfo.Version)
                throw new InvalidOperationException("Native core product version mismatch.");
            // Older releases used the same config layout but lacked generation-bound close.
            // A no-op null probe rejects that combination before touching configuration.
            if (abi == ExpectedAbiVersion && ProbeClose(IntPtr.Zero, 0, out _) != PP_ERR_NULL_PTR)
                throw new InvalidOperationException("Native session contract mismatch.");
            if (abi != ExpectedAbiVersion)
                throw new InvalidOperationException($"Native core ABI version mismatch: expected {ExpectedAbiVersion}, got {abi}.");
        }

        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        internal delegate void PpVoidCallback(IntPtr userData);

        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        internal delegate uint PpConfirmCallback(IntPtr messageUtf8, uint messageLen, IntPtr userData);

        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        internal delegate void PpStateCallback(uint newState, IntPtr userData);

        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        internal delegate void PpStatusCallback(IntPtr messageUtf8, uint messageLen, uint severity, ulong generation, IntPtr userData);

        [StructLayout(LayoutKind.Sequential)]
        internal struct PpEngineCallbacks
        {
            public uint struct_size;
            public uint reserved;
            public IntPtr on_state_changed;
            public IntPtr on_status_reported;
            public IntPtr on_game_exited;
            public IntPtr user_data;
        }

        [StructLayout(LayoutKind.Sequential)]
        internal struct PpConfigFields
        {
            public uint struct_size;
            public int target_fps;
            public int window_mode;
            public int width;
            public int height;
            public int refresh;
            public int priority;
            public int background_fps;
            public uint flags;
            public int multi_instance_count;
        }

        [StructLayout(LayoutKind.Sequential)]
        internal struct PpSaveInfo
        {
            public uint struct_size;
            public uint outcome;
            public uint write_blocked;
            public uint reserved;
        }

        [StructLayout(LayoutKind.Sequential)]
        internal struct PpMonitorInfo
        {
            public uint struct_size;
            public uint primary;
            public int bounds_x;
            public int bounds_y;
            public int bounds_w;
            public int bounds_h;
            public int work_x;
            public int work_y;
            public int work_w;
            public int work_h;
            public int current_width;
            public int current_height;
            public int current_hz;
            public int current_bits;
            public int current_flags;
            [MarshalAs(UnmanagedType.ByValArray, SizeConst = 256)]
            public byte[] id;
            [MarshalAs(UnmanagedType.ByValArray, SizeConst = 64)]
            public byte[] device_name;
            [MarshalAs(UnmanagedType.ByValArray, SizeConst = 256)]
            public byte[] label;
        }

        [StructLayout(LayoutKind.Sequential)]
        internal struct PpGameCandidate
        {
            public uint struct_size;
            public uint pid;
            public uint parent_pid;
            public uint reserved;
            public long created_filetime;
        }

        [StructLayout(LayoutKind.Sequential)]
        internal struct PpModuleResult
        {
            public uint struct_size;
            public uint state;
            public int win32_error;
            public uint module_size;
            public ulong base_address;
        }

        [StructLayout(LayoutKind.Sequential)]
        internal struct PpEngineSnapshot
        {
            public uint struct_size;
            public uint state;
            public uint is_running;
            public uint is_initialized;
            public uint is_attached;
            public uint can_retry;
            public uint close_after_exit;
            public uint active_pid;
            public uint active_fps_rva;
            public int target_fps;
            public int effective_fps;
            public int session_background_fps;
            public uint visibility_state;
            public uint reserved;
            public ulong session_generation;
        }

        [StructLayout(LayoutKind.Sequential)]
        internal struct PpHudState
        {
            public uint struct_size;
            public uint connection_state;
            public uint has_snapshot;
            public uint self_check_ok;
            public uint active_pid;
            public uint desired;
            public uint observed;
            public int hud_targets;
            public int valid_targets;
            public int zero_alpha;
            public int hotkey_vk;
            public int hotkey_mods;
            public ulong active_created;
            public ulong rewrites;
        }

        internal static byte[] ToUtf8Null(string value)
        {
            if (value == null) return null;
            int count = Encoding.UTF8.GetByteCount(value);
            var bytes = new byte[count + 1];
            Encoding.UTF8.GetBytes(value, 0, value.Length, bytes, 0);
            bytes[count] = 0;
            return bytes;
        }

        internal static string DecodeUtf8(byte[] buf, uint len)
        {
            if (buf == null || len == 0) return string.Empty;
            int actual = (int)Math.Min(len, (uint)buf.Length);
            int nul = Array.IndexOf(buf, (byte)0, 0, actual);
            if (nul >= 0) actual = nul;
            return Encoding.UTF8.GetString(buf, 0, actual);
        }

        internal static string DecodeFixedUtf8(byte[] buf)
        {
            if (buf == null) return string.Empty;
            int idx = Array.IndexOf(buf, (byte)0);
            int len = idx >= 0 ? idx : buf.Length;
            return Encoding.UTF8.GetString(buf, 0, len);
        }

        internal static string DecodePtrUtf8(IntPtr ptr, uint len)
        {
            if (ptr == IntPtr.Zero || len == 0) return string.Empty;
            return Marshal.PtrToStringUTF8(ptr, (int)len) ?? string.Empty;
        }

        internal delegate int Utf8BufferCall(byte[] buf, uint cap, out uint outLen);

        internal static int CallUtf8(Utf8BufferCall call, out string result, int initialCap = 512) =>
            CallUtf8Buffer(call, DecodeUtf8, out result, initialCap);

        internal static int CallUtf8AlwaysDecode(Utf8BufferCall call, out string text, int initialCap = 1024) =>
            CallUtf8Buffer(call, DecodeUtf8, out text, initialCap, true);

        // Consume bytes before returning them to the pool. The decoder may not retain the array.
        internal static int CallUtf8Buffer<T>(Utf8BufferCall call, Func<byte[], uint, T> decode,
            out T result, int initialCap, bool alwaysDecode = false)
        {
            byte[] buf = ArrayPool<byte>.Shared.Rent(initialCap);
            try
            {
                int st = call(buf, (uint)buf.Length, out uint needed);
                bool retry = alwaysDecode ? needed >= buf.Length : st == PP_ERR_BUFFER_TOO_SMALL && needed > 0;
                if (retry && needed <= 8 * 1024 * 1024)
                {
                    // Rent first so an allocation failure cannot return the same array twice.
                    var old = buf;
                    buf = ArrayPool<byte>.Shared.Rent((int)needed + 1);
                    ArrayPool<byte>.Shared.Return(old);
                    st = call(buf, (uint)buf.Length, out needed);
                }
                result = decode(buf, alwaysDecode || st == PP_OK ? needed : 0);
                return st;
            }
            finally
            {
                ArrayPool<byte>.Shared.Return(buf);
            }
        }

        // === ABI & Version ===
        [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
        internal static extern uint pp_abi_version();

        [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
        internal static extern int pp_product_version(byte[] out_buf, uint cap, out uint out_len);

        // === Lifetime & Single-Instance Gate ===
        [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
        internal static extern int pp_lifetime_init_isolated(byte[] test_root_utf8);

        [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
        internal static extern uint pp_lifetime_is_isolated();

        [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
        internal static extern int pp_lifetime_config_path(byte[] out_buf, uint cap, out uint out_len);

        [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
        internal static extern int pp_lifetime_acquire_gate(out IntPtr out_gate, out uint out_is_owner);

        [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
        internal static extern int pp_lifetime_listen_activate(PpGateSafeHandle gate, PpVoidCallback cb, IntPtr user_data);

        [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
        internal static extern int pp_lifetime_unlisten_activate(PpGateSafeHandle gate);

        [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
        internal static extern void pp_lifetime_release_gate(IntPtr gate);

        // === Logging, Redaction & Log Reader ===
        [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
        internal static extern int pp_log_get_path(byte[] out_buf, uint cap, out uint out_len);

        [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
        internal static extern int pp_log_set_path_for_test(byte[] path_utf8);

        [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
        internal static extern void pp_log_write(uint level, byte[] category_utf8, byte[] message_utf8, int win32_error);

        [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
        internal static extern int pp_redact_paths(byte[] input_utf8, byte[] out_buf, uint cap, out uint out_len);

        [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
        internal static extern int pp_log_clean_body(byte[] input_utf8, byte[] out_buf, uint cap, out uint out_len);

        [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
        internal static extern int pp_log_load_rows(byte[] log_path_utf8, uint source_mode, byte[] out_buf, uint cap, out uint out_len);

        [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
        internal static extern int pp_log_export_safe(byte[] dest_path_utf8, byte[] log_path_utf8, byte[] text_utf8,
            byte[] err_buf, uint err_cap, out uint err_len);

        // === Configuration ===
        [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
        internal static extern int pp_config_load_interactive(PpConfirmCallback prefer_shared_cb, IntPtr user_data,
            out IntPtr out_cfg,
            byte[] warn_buf, uint warn_cap, out uint warn_len,
            byte[] err_buf, uint err_cap, out uint err_len);

        [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
        internal static extern int pp_config_load_path(byte[] path_utf8, out IntPtr out_cfg,
            byte[] warn_buf, uint warn_cap, out uint warn_len);

        [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
        internal static extern IntPtr pp_config_snapshot(PpConfigSafeHandle cfg);

        [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
        internal static extern void pp_config_free(IntPtr cfg);

        [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
        internal static extern int pp_config_get_fields(PpConfigSafeHandle cfg, ref PpConfigFields out_fields);

        [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
        internal static extern int pp_config_set_fields(PpConfigSafeHandle cfg, ref PpConfigFields fields);

        [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
        internal static extern int pp_config_get_string(PpConfigSafeHandle cfg, uint field_id,
            byte[] out_buf, uint cap, out uint out_len);

        [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
        internal static extern int pp_config_set_string(PpConfigSafeHandle cfg, uint field_id, byte[] val_utf8);

        [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
        internal static extern int pp_config_try_apply_game_path(PpConfigSafeHandle cfg, byte[] input_utf8, out uint out_applied);

        [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
        internal static extern int pp_config_save(PpConfigSafeHandle cfg, ref PpSaveInfo out_info,
            byte[] err_buf, uint err_cap, out uint err_len);

        [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
        internal static extern int pp_config_save_options(PpConfigSafeHandle owner, PpConfigSafeHandle draft, ref PpSaveInfo out_info,
            byte[] err_buf, uint err_cap, out uint err_len);

        [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
        internal static extern int pp_config_save_language(PpConfigSafeHandle owner, uint is_lite, byte[] tag_utf8,
            IntPtr open_draft, ref PpSaveInfo out_info,
            byte[] err_buf, uint err_cap, out uint err_len);

        [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
        internal static extern int pp_config_preserve_draft(PpConfigSafeHandle cfg,
            byte[] feedback_buf, uint feedback_cap, out uint feedback_len,
            byte[] path_buf, uint path_cap, out uint path_len);

        [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
        internal static extern int pp_config_matches_existing_copy(PpConfigSafeHandle cfg, byte[] existing_path_utf8,
            out uint out_matches, byte[] name_buf, uint name_cap, out uint name_len);

        [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
        internal static extern int pp_config_get_last_save_info(PpConfigSafeHandle cfg, ref PpSaveInfo out_info,
            byte[] cleanup_buf, uint cleanup_cap, out uint cleanup_len,
            byte[] reason_buf, uint reason_cap, out uint reason_len,
            byte[] draft_buf, uint draft_cap, out uint draft_len,
            byte[] backup_buf, uint backup_cap, out uint backup_len);

        [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
        internal static extern int pp_config_apply_options(PpConfigSafeHandle cfg, byte[] monitor_id_utf8,
            int mode, uint custom, int width, int height, int hz,
            uint desktop, int priority, uint auto_close, uint reduce_bg, int bg_fps,
            byte[] err_buf, uint err_cap, out uint err_len);

        // === Display & Discovery ===
        [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
        internal static extern int pp_display_recover(byte[] msg_buf, uint msg_cap, out uint msg_len);

        [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
        internal static extern int pp_display_list_monitors([In, Out] PpMonitorInfo[] out_items, uint max_items, out uint out_count);

        [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
        internal static extern int pp_display_launch_args(PpConfigSafeHandle cfg,
            byte[] out_buf, uint cap, out uint out_len,
            byte[] err_buf, uint err_cap, out uint err_len);

        [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
        internal static extern int pp_validate_game_path(byte[] raw_utf8,
            byte[] out_buf, uint cap, out uint out_len,
            byte[] err_buf, uint err_cap, out uint err_len);

        [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
        internal static extern int pp_describe_engine(byte[] game_path_utf8, out int out_severity,
            byte[] out_buf, uint cap, out uint out_len);

        [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
        internal static extern int pp_discover_installation(byte[] out_buf, uint cap, out uint out_len);

        [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
        internal static extern int pp_discover_find_single(ref PpGameCandidate out_candidate, out uint out_found,
            out uint out_module_state, byte[] err_buf, uint err_cap, out uint err_len);

        [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
        internal static extern int pp_discover_inspect_module(ref PpGameCandidate candidate, ref PpModuleResult out_result,
            byte[] msg_buf, uint msg_cap, out uint msg_len);

        [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
        internal static extern int pp_session_try_step(byte[] text_utf8, int delta, out int out_target);

        [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
        internal static extern int pp_session_parse_int(byte[] text_utf8, int min_val, int max_val, out int out_val);

        // === FPS Unlocker Engine ===
        [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
        internal static extern int pp_engine_create(ref PpEngineCallbacks callbacks, out IntPtr out_engine);

        [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
        internal static extern void pp_engine_destroy(IntPtr engine);

        [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
        internal static extern int pp_engine_set_target_fps(PpEngineSafeHandle engine, int fps);

        [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
        internal static extern int pp_engine_set_runtime_context(PpEngineSafeHandle engine,
            uint edition, uint hudEnabled, uint multiEnabled);

        [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
        internal static extern int pp_engine_get_snapshot(PpEngineSafeHandle engine, ref PpEngineSnapshot out_snap,
            byte[] display_buf, uint display_cap, out uint display_len,
            byte[] game_key_buf, uint key_cap, out uint key_len);

        [DllImport(DllName, EntryPoint = "pp_engine_get_snapshot", CallingConvention = CallingConvention.Cdecl)]
        internal static extern int ReadStatus(PpEngineSafeHandle engine, ref PpEngineSnapshot snapshot,
            IntPtr display, uint displayCap, IntPtr displayLen, IntPtr key, uint keyCap, IntPtr keyLen);

        [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
        internal static extern int pp_engine_get_last_warnings(PpEngineSafeHandle engine,
            out ulong out_rec_gen, byte[] rec_buf, uint rec_cap, out uint rec_len,
            out ulong out_pri_gen, byte[] pri_buf, uint pri_cap, out uint pri_len);

        [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
        internal static extern int pp_engine_start_launch(PpEngineSafeHandle engine,
            byte[] game_path_utf8, byte[] launch_args_utf8, byte[] approved_identity_utf8,
            IntPtr request_cfg, IntPtr cancel_flag, out uint out_created,
            byte[] prompt_id_buf, uint prompt_id_cap, out uint prompt_id_len,
            byte[] err_buf, uint err_cap, out uint err_len);

        [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
        internal static extern int pp_engine_attach(PpEngineSafeHandle engine,
            ref PpGameCandidate candidate, byte[] selected_path_utf8, uint automatic,
            byte[] approval_utf8, IntPtr request_cfg, IntPtr cancel_flag,
            byte[] prompt_id_buf, uint prompt_id_cap, out uint prompt_id_len,
            byte[] err_buf, uint err_cap, out uint err_len);

        [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
        internal static extern int pp_engine_retry_monitoring(PpEngineSafeHandle engine,
            byte[] err_buf, uint err_cap, out uint err_len);

        [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
        internal static extern int pp_engine_check_tracked_exited(PpEngineSafeHandle engine, out uint out_exited);

        [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
        internal static extern int pp_engine_end_failed(PpEngineSafeHandle engine,
            byte[] key_buf, uint key_cap, out uint key_len);

        [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
        internal static extern int pp_engine_end_failed_generation(PpEngineSafeHandle engine,
            ulong generation, out uint out_ended, byte[] key_buf, uint key_cap, out uint key_len);

        [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
        internal static extern int pp_engine_stop_monitoring(PpEngineSafeHandle engine, out uint out_stopped,
            byte[] rec_buf, uint rec_cap, out uint rec_len);

        [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
        internal static extern int pp_engine_stop_monitoring_generation(PpEngineSafeHandle engine, ulong generation,
            out uint out_matched, out uint out_stopped, byte[] rec_buf, uint rec_cap, out uint rec_len);

        [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
        internal static extern int pp_engine_decline_force(PpEngineSafeHandle engine, ulong generation);
        [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
        internal static extern int pp_engine_restoration(PpEngineSafeHandle engine,ulong generation,out uint outcome);
        [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
        internal static extern int pp_engine_force_confirmed(PpEngineSafeHandle engine, ulong generation, out uint result);
        [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
        internal static extern int pp_engine_close_session(PpEngineSafeHandle engine, ulong generation, out uint result);

        [DllImport(DllName, EntryPoint = "pp_engine_close_session", CallingConvention = CallingConvention.Cdecl)]
        private static extern int ProbeClose(IntPtr engine, ulong generation, out uint result);

        // === Main-Only HUD Settings & Manager ===
        [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
        internal static extern int pp_hud_settings_load(byte[] path_utf8, out IntPtr out_settings,
            byte[] warn_buf, uint warn_cap, out uint warn_len);

        [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
        internal static extern void pp_hud_settings_free(IntPtr settings);

        [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
        internal static extern int pp_hud_settings_get(PpHudSettingsSafeHandle settings,
            out int out_vk, out int out_mods, out uint out_blocked);

        [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
        internal static extern int pp_hud_settings_save(PpHudSettingsSafeHandle settings, int vk, int mods,
            byte[] err_key_buf, uint err_key_cap, out uint err_key_len,
            byte[] err_detail_buf, uint err_detail_cap, out uint err_detail_len,
            byte[] cleanup_key_buf, uint cleanup_key_cap, out uint cleanup_key_len,
            byte[] cleanup_detail_buf, uint cleanup_detail_cap, out uint cleanup_detail_len);

        [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
        internal static extern int pp_hud_validate_hotkey(int vk, int mods, IntPtr hwnd,
            byte[] err_buf, uint err_cap, out uint err_len,
            byte[] warn_buf, uint warn_cap, out uint warn_len);

        [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
        internal static extern int pp_hud_manager_create(byte[] pipe_prefix_utf8, out IntPtr out_mgr);

        [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
        internal static extern void pp_hud_manager_destroy(IntPtr mgr);

        [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
        internal static extern void pp_hud_manager_sync_session(PpHudManagerSafeHandle mgr, byte[] game_key_utf8);

        [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
        internal static extern void pp_hud_manager_detach_local(PpHudManagerSafeHandle mgr);

        [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
        internal static extern int pp_hud_manager_get_state(PpHudManagerSafeHandle mgr, ref PpHudState out_state,
            byte[] err_buf, uint err_cap, out uint err_len);

        [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
        internal static extern int pp_hud_manager_connect_or_sync(PpHudManagerSafeHandle mgr,
            byte[] game_key_utf8, byte[] dll_path_utf8, int hotkey_vk, int hotkey_mods,
            uint allow_inject, IntPtr cancel_flag);

        [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
        internal static extern int pp_hud_manager_refresh(PpHudManagerSafeHandle mgr, IntPtr cancel_flag);

        [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
        internal static extern int pp_hud_manager_set_hidden(PpHudManagerSafeHandle mgr, uint hide, IntPtr cancel_flag);

        [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
        internal static extern int pp_hud_manager_toggle_safe(PpHudManagerSafeHandle mgr, IntPtr cancel_flag);

        [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
        internal static extern int pp_hud_manager_push_hotkey(PpHudManagerSafeHandle mgr, int vk, int mods, IntPtr cancel_flag);
    }

    #region Thin Rust-Backed C# Facades (Zero Core Logic Duplication)

    internal static class AppLifetime
    {
        internal const string GateFailure = "无法确认或唤醒已有实例，请检查系统托盘及两次启动的权限。";
        private static PpGateSafeHandle activeGate;
        private static Action activeRestore;
        private static readonly NativeCore.PpVoidCallback pinnedActivateCb = _ => Volatile.Read(ref activeRestore)?.Invoke();

        internal static bool Offline { get; private set; }
        internal static string TestRoot { get; private set; }
        internal static bool Isolated => TestRoot != null || NativeCore.pp_lifetime_is_isolated() != 0;

        internal static void Initialize()
        {
            string[] args = Environment.GetCommandLineArgs();
            Offline = Array.IndexOf(args, "--offline-ui-test") >= 0;
            if (Offline) Isolate(Path.Combine(Path.GetTempPath(), "PP-UI-103"));
        }

        internal static void Isolate(string root)
        {
            TestRoot = Path.GetFullPath(root);
            Directory.CreateDirectory(TestRoot);
            NativeCore.pp_lifetime_init_isolated(NativeCore.ToUtf8Null(TestRoot));
        }

        internal static string ConfigPath
        {
            get
            {
                NativeCore.CallUtf8(NativeCore.pp_lifetime_config_path, out string p, 512);
                return p;
            }
        }

        internal static IDisposable Acquire(out bool owner)
        {
            owner = false;
            int st = NativeCore.pp_lifetime_acquire_gate(out IntPtr ptr, out uint isOwner);
            if (st != NativeCore.PP_OK || ptr == IntPtr.Zero) return null;
            owner = isOwner != 0;
            var handle = new PpGateSafeHandle(ptr);
            if (owner) activeGate = handle;
            return handle;
        }

        internal static void Listen(Action restore)
        {
            if (activeGate == null || activeGate.IsInvalid || activeGate.IsClosed) return;
            Volatile.Write(ref activeRestore, restore);
            NativeCore.pp_lifetime_listen_activate(activeGate, pinnedActivateCb, IntPtr.Zero);
        }

        internal static void Unlisten()
        {
            Volatile.Write(ref activeRestore, null);
            var gate = activeGate;
            activeGate = null;
            // Unregister activation listener without disposing the gate handle itself;
            // `StandardApp.Main` retains single-instance mutex ownership until process exit (R1-D05).
            if (gate != null && !gate.IsInvalid && !gate.IsClosed)
            {
                NativeCore.pp_lifetime_unlisten_activate(gate);
            }
        }
    }

    internal static class DiagLogger
    {
        internal const string ToolVersion = ProductInfo.Version;

        internal static string GetLogFilePath()
        {
            NativeCore.CallUtf8(NativeCore.pp_log_get_path, out string p, 512);
            return p;
        }

        internal static void SetLogFilePathForTesting(string path)
        {
            NativeCore.pp_log_set_path_for_test(NativeCore.ToUtf8Null(path));
        }

        internal static void LogInfo(string category, string message) =>
            NativeCore.pp_log_write(0, NativeCore.ToUtf8Null(category ?? "General"), NativeCore.ToUtf8Null(message ?? ""), 0);

        internal static void LogWarning(string category, string message) =>
            NativeCore.pp_log_write(1, NativeCore.ToUtf8Null(category ?? "General"), NativeCore.ToUtf8Null(message ?? ""), 0);

        internal static void LogError(string category, string message, int win32Error = 0) =>
            NativeCore.pp_log_write(2, NativeCore.ToUtf8Null(category ?? "General"), NativeCore.ToUtf8Null(message ?? ""), win32Error);

        internal static void LogException(string category, string context, Exception ex)
        {
            string msg = $"{context}: {ex?.GetType().Name}: {ex?.Message}";
            LogError(category, msg, ex?.HResult ?? 0);
        }

        internal static void LogConfigEvent(string action, bool success, string details) =>
            LogInfo("Config", $"Action={action}; Success={(success ? "true" : "false")}; {details}");

        internal static string RedactSensitivePaths(string text)
        {
            if (string.IsNullOrEmpty(text)) return text ?? string.Empty;
            var input = NativeCore.ToUtf8Null(text);
            int st = NativeCore.CallUtf8((byte[] buf, uint cap, out uint len) =>
                NativeCore.pp_redact_paths(input, buf, cap, out len), out string res, Math.Max(256, input.Length + 64));
            return st == NativeCore.PP_OK ? res : text;
        }
    }

    internal sealed class AppConfig : IDisposable
    {
        internal const int MinFps = 1;
        internal const int MaxFps = 1000;

        internal enum SaveOutcome : uint
        {
            NotWritten = 0,
            Committed = 1,
            CommittedCleanupFailed = 2,
            DisplacedConflictRestored = 3,
            DisplacedConflictUnrestored = 4,
            VerificationPending = 5
        }

        internal PpConfigSafeHandle Handle { get; }

        private AppConfig(PpConfigSafeHandle handle)
        {
            Handle = handle ?? throw new ArgumentNullException(nameof(handle));
        }

        internal static bool IsValidFps(int fps) => fps >= MinFps && fps <= MaxFps;
        internal static int ClampFps(int fps) => Math.Clamp(fps, MinFps, MaxFps);

        internal readonly struct ConfigFieldsSnapshot
        {
            internal int TargetFps { get; init; }
            internal WindowMode WindowMode { get; init; }
            internal int Width { get; init; }
            internal int Height { get; init; }
            internal int Refresh { get; init; }
            internal int Priority { get; init; }
            internal int BackgroundFps { get; init; }
            internal bool CustomMode { get; init; }
            internal bool ChangeDesktop { get; init; }
            internal bool AutoClose { get; init; }
            internal bool ReduceBackground { get; init; }
            internal bool AutoAttach { get; init; }
            internal bool MinimizeOnLaunch { get; init; }
            internal bool MinimizeToTrayOnClose { get; init; }
            internal bool UnlockMultiInstance { get; init; }
            internal bool FpsAgent { get; init; }
            internal int MultiInstanceCount { get; init; }
        }

        internal ConfigFieldsSnapshot ReadFieldsSnapshot()
        {
            var f = ReadFields();
            return new ConfigFieldsSnapshot
            {
                TargetFps = f.target_fps,
                WindowMode = (WindowMode)f.window_mode,
                Width = f.width,
                Height = f.height,
                Refresh = f.refresh,
                Priority = f.priority,
                BackgroundFps = f.background_fps,
                CustomMode = (f.flags & NativeCore.PP_CFG_FLAG_CUSTOM_MODE) != 0,
                ChangeDesktop = (f.flags & NativeCore.PP_CFG_FLAG_CHANGE_DESKTOP) != 0,
                AutoClose = (f.flags & NativeCore.PP_CFG_FLAG_AUTO_CLOSE) != 0,
                ReduceBackground = (f.flags & NativeCore.PP_CFG_FLAG_REDUCE_BG) != 0,
                AutoAttach = (f.flags & NativeCore.PP_CFG_FLAG_AUTO_ATTACH) != 0,
                MinimizeOnLaunch = (f.flags & NativeCore.PP_CFG_FLAG_MIN_ON_LAUNCH) != 0,
                MinimizeToTrayOnClose = (f.flags & NativeCore.PP_CFG_FLAG_MIN_TO_TRAY) != 0,
                UnlockMultiInstance = (f.flags & NativeCore.PP_CFG_FLAG_UNLOCK_MULTI_INSTANCE) != 0,
                FpsAgent = (f.flags & NativeCore.PP_CFG_FLAG_FPS_AGENT_DISABLED) == 0,
                MultiInstanceCount = f.multi_instance_count
            };
        }

        private NativeCore.PpConfigFields ReadFields()
        {
            var f = new NativeCore.PpConfigFields { struct_size = (uint)Marshal.SizeOf<NativeCore.PpConfigFields>() };
            int st = NativeCore.pp_config_get_fields(Handle, ref f);
            if (st == NativeCore.PP_ERR_STRUCT_SIZE)
                throw new InvalidOperationException("原生核心配置结构大小不匹配（ABI 不兼容），已拒绝使用无效配置。");
            if (st != NativeCore.PP_OK)
                throw new NativeStateReadException($"读取原生配置字段失败（status={st}）。");
            return f;
        }

        private void WriteFields(NativeCore.PpConfigFields f)
        {
            f.struct_size = (uint)Marshal.SizeOf<NativeCore.PpConfigFields>();
            int st = NativeCore.pp_config_set_fields(Handle, ref f);
            if (st == NativeCore.PP_ERR_STRUCT_SIZE)
                throw new InvalidOperationException("原生核心配置结构大小不匹配（ABI 不兼容），已拒绝写入配置。");
            if (st != NativeCore.PP_OK)
                throw new InvalidOperationException($"写入原生配置字段失败（status={st}）。");
        }

        private bool GetFlag(uint mask) => (ReadFields().flags & mask) != 0;
        private void SetFlag(uint mask, bool value)
        {
            var f = ReadFields();
            if (value) f.flags |= mask; else f.flags &= ~mask;
            WriteFields(f);
        }

        private string GetStr(uint id)
        {
            int st=NativeCore.CallUtf8((byte[] b, uint c, out uint l) => NativeCore.pp_config_get_string(Handle, id, b, c, out l), out string s, 512);
            if(st!=NativeCore.PP_OK) throw new NativeStateReadException($"Config string read failed ({st}).");
            return s;
        }

        private void SetStr(uint id, string value)
        {
            NativeCore.pp_config_set_string(Handle, id, NativeCore.ToUtf8Null(value ?? string.Empty));
        }

        internal int Preset(int index)
        {
            if ((uint)index>=10) throw new ArgumentOutOfRangeException(nameof(index));
            return int.TryParse(GetStr(100u+(uint)index),out int n) && n is >=1 and <=1000 ? n : 0;
        }
        internal void Preset(int index,int value)
        {
            if ((uint)index>=10 || (uint)value>1000) throw new ArgumentOutOfRangeException();
            int st=NativeCore.pp_config_set_string(Handle,100u+(uint)index,NativeCore.ToUtf8Null(value==0?"":value.ToString()));
            if(st!=NativeCore.PP_OK) throw new NativeStateReadException($"Preset write failed ({st}).");
        }
        internal int TargetFor(int index,int global) => UnlockMultiInstance && Preset(index) is >0 and var n ? n : global;

        internal string GamePath { get => GetStr(NativeCore.PP_CFG_STR_GAME_PATH); set => SetStr(NativeCore.PP_CFG_STR_GAME_PATH, value); }
        internal string LaunchArgs { get => GetStr(NativeCore.PP_CFG_STR_LAUNCH_ARGS); set => SetStr(NativeCore.PP_CFG_STR_LAUNCH_ARGS, value); }
        internal string MonitorId { get => GetStr(NativeCore.PP_CFG_STR_MONITOR_ID); set => SetStr(NativeCore.PP_CFG_STR_MONITOR_ID, value); }
        internal string MainLanguage { get => GetStr(NativeCore.PP_CFG_STR_MAIN_LANGUAGE); set => SetStr(NativeCore.PP_CFG_STR_MAIN_LANGUAGE, value); }
        internal string LiteLanguage { get => GetStr(NativeCore.PP_CFG_STR_LITE_LANGUAGE); set => SetStr(NativeCore.PP_CFG_STR_LITE_LANGUAGE, value); }

        internal int TargetFps { get => ReadFields().target_fps; set { var f = ReadFields(); f.target_fps = ClampFps(value); WriteFields(f); } }
        internal WindowMode WindowMode { get => (WindowMode)ReadFields().window_mode; set { var f = ReadFields(); f.window_mode = (int)value; WriteFields(f); } }
        internal int Width { get => ReadFields().width; set { var f = ReadFields(); f.width = value; WriteFields(f); } }
        internal int Height { get => ReadFields().height; set { var f = ReadFields(); f.height = value; WriteFields(f); } }
        internal int Refresh { get => ReadFields().refresh; set { var f = ReadFields(); f.refresh = value; WriteFields(f); } }
        internal int Priority { get => ReadFields().priority; set { var f = ReadFields(); f.priority = value; WriteFields(f); } }
        internal int BackgroundFps { get => ReadFields().background_fps; set { var f = ReadFields(); f.background_fps = value; WriteFields(f); } }

        internal bool CustomMode { get => GetFlag(NativeCore.PP_CFG_FLAG_CUSTOM_MODE); set => SetFlag(NativeCore.PP_CFG_FLAG_CUSTOM_MODE, value); }
        internal bool ChangeDesktop { get => GetFlag(NativeCore.PP_CFG_FLAG_CHANGE_DESKTOP); set => SetFlag(NativeCore.PP_CFG_FLAG_CHANGE_DESKTOP, value); }
        internal bool AutoClose { get => GetFlag(NativeCore.PP_CFG_FLAG_AUTO_CLOSE); set => SetFlag(NativeCore.PP_CFG_FLAG_AUTO_CLOSE, value); }
        internal bool ReduceBackground { get => GetFlag(NativeCore.PP_CFG_FLAG_REDUCE_BG); set => SetFlag(NativeCore.PP_CFG_FLAG_REDUCE_BG, value); }
        internal bool AutoAttach { get => GetFlag(NativeCore.PP_CFG_FLAG_AUTO_ATTACH); set => SetFlag(NativeCore.PP_CFG_FLAG_AUTO_ATTACH, value); }
        internal bool MinimizeOnLaunch { get => GetFlag(NativeCore.PP_CFG_FLAG_MIN_ON_LAUNCH); set => SetFlag(NativeCore.PP_CFG_FLAG_MIN_ON_LAUNCH, value); }
        internal bool MinimizeToTrayOnClose { get => GetFlag(NativeCore.PP_CFG_FLAG_MIN_TO_TRAY); set => SetFlag(NativeCore.PP_CFG_FLAG_MIN_TO_TRAY, value); }
        internal bool UnlockMultiInstance { get => GetFlag(NativeCore.PP_CFG_FLAG_UNLOCK_MULTI_INSTANCE); set => SetFlag(NativeCore.PP_CFG_FLAG_UNLOCK_MULTI_INSTANCE, value); }
        internal bool FpsAgent { get => !GetFlag(NativeCore.PP_CFG_FLAG_FPS_AGENT_DISABLED); set => SetFlag(NativeCore.PP_CFG_FLAG_FPS_AGENT_DISABLED, !value); }
        internal int MultiInstanceCount
        {
            get => ReadFields().multi_instance_count;
            set { var f = ReadFields(); f.multi_instance_count = Math.Clamp(value, 1, 10); WriteFields(f); }
        }

        internal SaveOutcome LastSaveOutcome { get; private set; }
        internal bool WriteBlocked { get; private set; }
        internal string WriteBlockedReason { get; private set; }
        internal string LastCleanupWarning { get; private set; }
        internal string LastConflictDraftPath { get; private set; }
        internal string LastConflictBackupPath { get; private set; }

        private void RefreshSaveInfo()
        {
            var info = new NativeCore.PpSaveInfo { struct_size = (uint)Marshal.SizeOf<NativeCore.PpSaveInfo>() };
            byte[] cleanup = ArrayPool<byte>.Shared.Rent(2048);
            byte[] reason = ArrayPool<byte>.Shared.Rent(4096);
            byte[] draft = ArrayPool<byte>.Shared.Rent(2048);
            byte[] backup = ArrayPool<byte>.Shared.Rent(2048);
            try
            {
                int st = NativeCore.pp_config_get_last_save_info(
                    Handle, ref info,
                    cleanup, (uint)cleanup.Length, out uint cLen,
                    reason, (uint)reason.Length, out uint rLen,
                    draft, (uint)draft.Length, out uint dLen,
                    backup, (uint)backup.Length, out uint bLen);
                if (st == NativeCore.PP_OK || st == NativeCore.PP_ERR_BUFFER_TOO_SMALL)
                {
                    LastSaveOutcome = (SaveOutcome)info.outcome;
                    WriteBlocked = info.write_blocked != 0;
                    LastCleanupWarning = cLen > 0 ? NativeCore.DecodeUtf8(cleanup, cLen) : null;
                    WriteBlockedReason = rLen > 0 ? NativeCore.DecodeUtf8(reason, rLen) : null;
                    LastConflictDraftPath = dLen > 0 ? NativeCore.DecodeUtf8(draft, dLen) : null;
                    LastConflictBackupPath = bLen > 0 ? NativeCore.DecodeUtf8(backup, bLen) : null;
                }
            }
            finally
            {
                ArrayPool<byte>.Shared.Return(cleanup);
                ArrayPool<byte>.Shared.Return(reason);
                ArrayPool<byte>.Shared.Return(draft);
                ArrayPool<byte>.Shared.Return(backup);
            }
        }

        internal static AppConfig LoadInteractive(Func<string, bool> preferShared, out string warning)
        {
            warning = null;
            NativeCore.PpConfirmCallback cb = null;
            if (preferShared != null)
            {
                cb = (ptr, len, _) => {try{return preferShared(NativeCore.DecodePtrUtf8(ptr, len)) ? 1u : 0u;}catch(Exception){return 0u;}};
            }
            var warnBuf = new byte[2048];
            var errBuf = new byte[2048];
            int st = NativeCore.pp_config_load_interactive(
                cb, IntPtr.Zero, out IntPtr cfgPtr,
                warnBuf, (uint)warnBuf.Length, out uint wLen,
                errBuf, (uint)errBuf.Length, out uint eLen);
            GC.KeepAlive(cb);
            if (st == NativeCore.PP_ERR_CANCELLED)
                throw new OperationCanceledException();
            if (st != NativeCore.PP_OK || cfgPtr == IntPtr.Zero)
            {
                string err = eLen > 0 ? NativeCore.DecodeUtf8(errBuf, eLen) : "加载配置失败。";
                throw new IOException(err);
            }
            warning = wLen > 0 ? NativeCore.DecodeUtf8(warnBuf, wLen) : null;
            return new AppConfig(new PpConfigSafeHandle(cfgPtr));
        }

        internal AppConfig Snapshot()
        {
            IntPtr ptr = NativeCore.pp_config_snapshot(Handle);
            if (ptr == IntPtr.Zero) throw new InvalidOperationException("Failed to snapshot native config.");
            var copy = new AppConfig(new PpConfigSafeHandle(ptr));
            copy.RefreshSaveInfo();
            return copy;
        }

        internal bool TryApplyEditedGamePath(string input)
        {
            int st = NativeCore.pp_config_try_apply_game_path(Handle, NativeCore.ToUtf8Null(input ?? string.Empty), out uint applied);
            return st == NativeCore.PP_OK && applied != 0;
        }

        internal bool Save(out string error)
        {
            var info = new NativeCore.PpSaveInfo { struct_size = (uint)Marshal.SizeOf<NativeCore.PpSaveInfo>() };
            var errBuf = new byte[2048];
            int st = NativeCore.pp_config_save(Handle, ref info, errBuf, (uint)errBuf.Length, out uint eLen);
            RefreshSaveInfo();
            if (st == NativeCore.PP_OK) { error = null; return true; }
            error = eLen > 0 ? NativeCore.DecodeUtf8(errBuf, eLen) : "保存配置失败。";
            return false;
        }

        internal bool SaveOptions(AppConfig draft, out string error)
        {
            var info = new NativeCore.PpSaveInfo { struct_size = (uint)Marshal.SizeOf<NativeCore.PpSaveInfo>() };
            var errBuf = new byte[2048];
            int st = NativeCore.pp_config_save_options(Handle, draft.Handle, ref info, errBuf, (uint)errBuf.Length, out uint eLen);
            RefreshSaveInfo();
            if (st == NativeCore.PP_OK) { error = null; return true; }
            error = eLen > 0 ? NativeCore.DecodeUtf8(errBuf, eLen) : "保存配置失败。";
            return false;
        }

        internal bool SaveLanguage(bool isLite, string tag, AppConfig openDraft, out string error)
        {
            var info = new NativeCore.PpSaveInfo { struct_size = (uint)Marshal.SizeOf<NativeCore.PpSaveInfo>() };
            var errBuf = new byte[2048];
            bool draftRefAdded = false;
            IntPtr draftPtr = IntPtr.Zero;
            try
            {
                if (openDraft != null)
                {
                    openDraft.Handle.DangerousAddRef(ref draftRefAdded);
                    draftPtr = openDraft.Handle.DangerousGetHandle();
                }
                int st = NativeCore.pp_config_save_language(Handle, isLite ? 1u : 0u, NativeCore.ToUtf8Null(tag ?? string.Empty),
                    draftPtr, ref info, errBuf, (uint)errBuf.Length, out uint eLen);
                RefreshSaveInfo();
                if (st == NativeCore.PP_OK) { error = null; return true; }
                error = eLen > 0 ? NativeCore.DecodeUtf8(errBuf, eLen) : "保存语言失败。";
                return false;
            }
            finally
            {
                if (draftRefAdded) openDraft.Handle.DangerousRelease();
            }
        }

        internal bool PreserveDraft(out string feedback) => PreserveDraft(out feedback, out _);

        internal bool PreserveDraft(out string feedback, out string savedPath)
        {
            var fbBuf = new byte[2048];
            var pathBuf = new byte[32768 * 4 + 1]; // mutating export: never retry
            int st = NativeCore.pp_config_preserve_draft(Handle, fbBuf, (uint)fbBuf.Length, out uint fbLen,
                pathBuf, (uint)pathBuf.Length, out uint pLen);
            feedback = NativeCore.DecodeUtf8(fbBuf, fbLen);
            savedPath = pLen > 0 ? NativeCore.DecodeUtf8(pathBuf, pLen) : null;
            return st == NativeCore.PP_OK;
        }

        internal bool MatchesExistingCopy(string existingPath, out string fileName)
        {
            fileName = null;
            if (string.IsNullOrEmpty(existingPath)) return false;
            var nameBuf = new byte[512];
            int st = NativeCore.pp_config_matches_existing_copy(Handle, NativeCore.ToUtf8Null(existingPath),
                out uint matches, nameBuf, (uint)nameBuf.Length, out uint nLen);
            fileName = nLen > 0 ? NativeCore.DecodeUtf8(nameBuf, nLen) : null;
            return st == NativeCore.PP_OK && matches != 0;
        }

        public void Dispose() => Handle.Dispose();
    }

    internal sealed class DisplayManager
    {
        internal string Recover()
        {
            int st = NativeCore.CallUtf8(NativeCore.pp_display_recover, out string msg, 1024);
            return st == NativeCore.PP_OK && !string.IsNullOrEmpty(msg) ? msg : null;
        }

        internal static List<MonitorTarget> Monitors()
        {
            uint structSize = (uint)Marshal.SizeOf<NativeCore.PpMonitorInfo>();
            var raw = new NativeCore.PpMonitorInfo[16];
            for (int i = 0; i < raw.Length; i++) raw[i].struct_size = structSize;
            int st = NativeCore.pp_display_list_monitors(raw, (uint)raw.Length, out uint count);
            if (st == NativeCore.PP_ERR_BUFFER_TOO_SMALL && count > 0 && count <= 64)
            {
                raw = new NativeCore.PpMonitorInfo[count];
                for (int i = 0; i < raw.Length; i++) raw[i].struct_size = structSize;
                st = NativeCore.pp_display_list_monitors(raw, count, out count);
            }
            var list = new List<MonitorTarget>();
            if (st != NativeCore.PP_OK) return list;
            for (int i = 0; i < (int)Math.Min(count, (uint)raw.Length); i++)
            {
                var m = raw[i];
                list.Add(new MonitorTarget
                {
                    Id = NativeCore.DecodeFixedUtf8(m.id),
                    Label = NativeCore.DecodeFixedUtf8(m.label),
                    Screen = new MonitorScreen
                    {
                        DeviceName = NativeCore.DecodeFixedUtf8(m.device_name),
                        Primary = m.primary != 0
                    },
                    Current = new DisplayMode(m.current_width, m.current_height, m.current_hz, m.current_bits, m.current_flags)
                });
            }
            return list;
        }

        internal static MonitorTarget Find(string id)
        {
            if (string.IsNullOrEmpty(id)) return null;
            return Monitors().Find(m => string.Equals(m.Id, id, StringComparison.Ordinal));
        }

        internal static int ResolveMonitorIndex(List<MonitorTarget> list, string preferredId)
        {
            if (list == null || list.Count == 0) return -1;
            if (!string.IsNullOrEmpty(preferredId))
            {
                int exact = list.FindIndex(m => string.Equals(m.Id, preferredId, StringComparison.Ordinal));
                if (exact >= 0) return exact;
            }
            int primary = list.FindIndex(m => m.Screen.Primary);
            return primary >= 0 ? primary : 0;
        }

        internal static string LaunchArguments(AppConfig config)
        {
            var errBuf = new byte[4096];
            uint errLen = 0;
            int st = NativeCore.CallUtf8((byte[] b, uint cap, out uint len) =>
                NativeCore.pp_display_launch_args(config.Handle,b,cap,out len,errBuf,(uint)errBuf.Length,out errLen), out string args,1024);
            if (st == NativeCore.PP_OK) return args;
            throw new IOException(errLen > 0 ? NativeCore.DecodeUtf8(errBuf, errLen) : "显示设置无效。");
        }
    }

    internal static class GameDiscovery
    {
        internal static string FindInstallation()
        {
            int st = NativeCore.CallUtf8(NativeCore.pp_discover_installation, out string path, 1024);
            return st == NativeCore.PP_OK && !string.IsNullOrEmpty(path) ? path : null;
        }

        internal static GameCandidate FindSingle(out string error, out ModuleResult failure)
        {
            error = null;
            failure = new ModuleResult { State = ModuleState.Unknown };
            var cand = new NativeCore.PpGameCandidate { struct_size = (uint)Marshal.SizeOf<NativeCore.PpGameCandidate>() };
            byte[] errBuf = ArrayPool<byte>.Shared.Rent(1024);
            try
            {
                int st = NativeCore.pp_discover_find_single(ref cand, out uint found, out uint modState,
                    errBuf, (uint)errBuf.Length, out uint errLen);
                if (st == NativeCore.PP_OK && found != 0)
                {
                    return new GameCandidate
                    {
                        Pid = cand.pid,
                        ParentPid = cand.parent_pid,
                        Created = cand.created_filetime
                    };
                }
                if (errLen > 0) error = NativeCore.DecodeUtf8(errBuf, errLen);
                if (modState != 0)
                {
                    failure = new ModuleResult
                    {
                        State = (ModuleState)modState,
                        Message = error ?? string.Empty
                    };
                }
                return null;
            }
            finally
            {
                ArrayPool<byte>.Shared.Return(errBuf);
            }
        }

        internal static ModuleResult InspectModule(GameCandidate candidate)
        {
            if (candidate == null) return new ModuleResult { State = ModuleState.Unknown };
            var cand = new NativeCore.PpGameCandidate
            {
                struct_size = (uint)Marshal.SizeOf<NativeCore.PpGameCandidate>(),
                pid = candidate.Pid,
                parent_pid = candidate.ParentPid,
                created_filetime = candidate.Created
            };
            var res = new NativeCore.PpModuleResult { struct_size = (uint)Marshal.SizeOf<NativeCore.PpModuleResult>() };
            byte[] msgBuf = ArrayPool<byte>.Shared.Rent(1024);
            try
            {
                NativeCore.pp_discover_inspect_module(ref cand, ref res, msgBuf, (uint)msgBuf.Length, out uint msgLen);
                return new ModuleResult
                {
                    State = (ModuleState)res.state,
                    Error = res.win32_error,
                    Size = res.module_size,
                    BaseAddress = res.base_address,
                    Message = NativeCore.DecodeUtf8(msgBuf, msgLen)
                };
            }
            finally
            {
                ArrayPool<byte>.Shared.Return(msgBuf);
            }
        }
    }

    internal sealed class NativeStateReadException(string message) : InvalidOperationException(message) { }

    internal sealed class FpsUnlockerEngine : IDisposable
    {
        internal enum StatusSeverity : uint
        {
            Info = 0,
            Warning = 1,
            Error = 2
        }

        internal sealed class LaunchOutcome
        {
            internal bool Created;
        }

        internal readonly struct TrackerView
        {
            internal WindowVisibility State { get; }
            internal TrackerView(WindowVisibility state) { State = state; }
        }

        private readonly PpEngineSafeHandle handle;
        private readonly NativeCore.PpStateCallback stateCb;
        private readonly NativeCore.PpStatusCallback statusCb;
        private readonly NativeCore.PpVoidCallback exitedCb;
        private bool disposed;

        internal AppConfig Options { get; set; }

        internal event Action<EngineState> StateChanged;
        internal event Action<string, StatusSeverity, long> StatusReported;
        internal event Action GameExited;

        internal FpsUnlockerEngine()
        {
            stateCb = (s, _) => StateChanged?.Invoke((EngineState)s);
            statusCb = (ptr, len, sev, generation, _) => StatusReported?.Invoke(NativeCore.DecodePtrUtf8(ptr, len), (StatusSeverity)sev, (long)generation);
            exitedCb = _ => GameExited?.Invoke();

            var cbs = new NativeCore.PpEngineCallbacks
            {
                struct_size = (uint)Marshal.SizeOf<NativeCore.PpEngineCallbacks>(),
                on_state_changed = Marshal.GetFunctionPointerForDelegate(stateCb),
                on_status_reported = Marshal.GetFunctionPointerForDelegate(statusCb),
                on_game_exited = Marshal.GetFunctionPointerForDelegate(exitedCb),
                user_data = IntPtr.Zero
            };
            int st = NativeCore.pp_engine_create(ref cbs, out IntPtr ptr);
            if (st != NativeCore.PP_OK || ptr == IntPtr.Zero)
                throw new InvalidOperationException($"Failed to create native engine (status={st}).");
            handle = new PpEngineSafeHandle(ptr, stateCb, statusCb, exitedCb);
        }

        internal readonly struct EngineStateSnapshot
        {
            internal EngineState State { get; init; }
            internal bool IsRunning { get; init; }
            internal bool IsInitialized { get; init; }
            internal bool IsAttached { get; init; }
            internal bool CanRetryMonitoring { get; init; }
            internal bool CloseAfterExit { get; init; }
            internal uint ActivePid { get; init; }
            internal int TargetFps { get; init; }
            internal int EffectiveFps { get; init; }
            internal int SessionBackground { get; init; }
            internal WindowVisibility Visibility { get; init; }
            internal long SessionGeneration { get; init; }
            internal string DisplayStatus { get; init; }
            internal string ActiveGameKey { get; init; }
        }

        internal EngineStateSnapshot CaptureStatus() => CaptureSnapshot(false);
        internal EngineStateSnapshot CaptureSnapshot() => CaptureSnapshot(true);

        private EngineStateSnapshot CaptureSnapshot(bool text)
        {
            var (snap, disp, key) = ReadSnapshot(text);
            return new EngineStateSnapshot
            {
                State = (EngineState)snap.state,
                IsRunning = snap.is_running != 0,
                IsInitialized = snap.is_initialized != 0,
                IsAttached = snap.is_attached != 0,
                CanRetryMonitoring = snap.can_retry != 0,
                CloseAfterExit = snap.close_after_exit != 0,
                ActivePid = snap.active_pid,
                TargetFps = snap.target_fps,
                EffectiveFps = snap.effective_fps,
                SessionBackground = snap.session_background_fps,
                Visibility = (WindowVisibility)snap.visibility_state,
                SessionGeneration = (long)snap.session_generation,
                DisplayStatus = disp,
                ActiveGameKey = key
            };
        }

        private (NativeCore.PpEngineSnapshot snap, string displayStatus, string gameKey) ReadSnapshot(bool text = true)
        {
            try { return ReadLiveSnapshot(text); }
            catch (ObjectDisposedException) when (disposed || handle.IsClosed)
            {
                return (new NativeCore.PpEngineSnapshot { state = (uint)EngineState.Disposed }, null, null);
            }
        }

        private (NativeCore.PpEngineSnapshot snap, string displayStatus, string gameKey) ReadLiveSnapshot(bool text)
        {
            var snap = new NativeCore.PpEngineSnapshot { struct_size = (uint)Marshal.SizeOf<NativeCore.PpEngineSnapshot>() };
            if (disposed || handle.IsInvalid || handle.IsClosed)
            {
                snap.state = (uint)EngineState.Disposed;
                return (snap, null, null);
            }
            if (!text)
            {
                int status = NativeCore.ReadStatus(handle, ref snap, IntPtr.Zero, 0, IntPtr.Zero, IntPtr.Zero, 0, IntPtr.Zero);
                if (status != NativeCore.PP_OK) throw new NativeStateReadException($"Engine snapshot failed ({status}).");
                return (snap, null, null);
            }
            byte[] dispBuf = ArrayPool<byte>.Shared.Rent(1024);
            byte[] keyBuf = ArrayPool<byte>.Shared.Rent(128);
            try
            {
                int st = NativeCore.pp_engine_get_snapshot(handle, ref snap,
                    dispBuf, (uint)dispBuf.Length, out uint dLen,
                    keyBuf, (uint)keyBuf.Length, out uint kLen);
                if (st != NativeCore.PP_OK) throw new NativeStateReadException($"Engine snapshot failed ({st}).");
                return (snap, dLen > 0 ? NativeCore.DecodeUtf8(dispBuf, dLen) : null, kLen > 0 ? NativeCore.DecodeUtf8(keyBuf, kLen) : null);
            }
            finally
            {
                ArrayPool<byte>.Shared.Return(dispBuf);
                ArrayPool<byte>.Shared.Return(keyBuf);
            }
        }

        internal (long recGen, string recMsg, long priGen, string priMsg) ReadWarnings()
        {
            if (disposed || handle.IsInvalid || handle.IsClosed) return (0, null, 0, null);
            byte[] recBuf = ArrayPool<byte>.Shared.Rent(1024);
            byte[] priBuf = ArrayPool<byte>.Shared.Rent(1024);
            try
            {
                if (NativeCore.pp_engine_get_last_warnings(handle,
                    out ulong recGen, recBuf, (uint)recBuf.Length, out uint recLen,
                    out ulong priGen, priBuf, (uint)priBuf.Length, out uint priLen) != NativeCore.PP_OK)
                    return (0, null, 0, null);
                return ((long)recGen, recLen > 0 ? NativeCore.DecodeUtf8(recBuf, recLen) : null,
                        (long)priGen, priLen > 0 ? NativeCore.DecodeUtf8(priBuf, priLen) : null);
            }
            finally
            {
                ArrayPool<byte>.Shared.Return(recBuf);
                ArrayPool<byte>.Shared.Return(priBuf);
            }
        }

        internal int TargetFps
        {
            get => ReadSnapshot(false).snap.target_fps;
            set { if (disposed || handle.IsInvalid || NativeCore.pp_engine_set_target_fps(handle, value)!=NativeCore.PP_OK) throw new NativeStateReadException("Target update failed"); }
        }

        internal EngineState State => (EngineState)ReadSnapshot(false).snap.state;
        internal bool IsRunning => ReadSnapshot(false).snap.is_running != 0;
        internal bool IsInitialized => ReadSnapshot(false).snap.is_initialized != 0;
        internal bool IsAttached => ReadSnapshot(false).snap.is_attached != 0;
        internal bool CanRetryMonitoring => ReadSnapshot(false).snap.can_retry != 0;
        internal bool CloseAfterExit => ReadSnapshot(false).snap.close_after_exit != 0;
        internal uint ActivePid => ReadSnapshot(false).snap.active_pid;
        internal int EffectiveFps => ReadSnapshot(false).snap.effective_fps;
        internal int SessionBackground => ReadSnapshot(false).snap.session_background_fps;
        internal long SessionGeneration => (long)ReadSnapshot(false).snap.session_generation;
        internal string DisplayStatus => ReadSnapshot().displayStatus;
        internal string ActiveGameKey => ReadSnapshot().gameKey;
        internal TrackerView? Tracker => new TrackerView((WindowVisibility)ReadSnapshot(false).snap.visibility_state);

        internal bool HasRecoveryFailure(long generation)
        {
            if (generation <= 0) return false;
            // The ABI reports full lengths even when no text buffers are supplied.
            if (disposed || handle.IsClosed || handle.IsInvalid) return true;
            int result = NativeCore.pp_engine_get_last_warnings(handle,
                out ulong recGen, null, 0, out uint len, out _, null, 0, out _);
            return result != NativeCore.PP_OK || (recGen == (ulong)generation && len != 0);
        }

        internal static bool ValidateGameExecutablePath(string raw, out string fullPath, out string error)
        {
            var input = NativeCore.ToUtf8Null(raw ?? string.Empty);
            var errBuf = new byte[4096];
            uint eLen = 0;
            int st = NativeCore.CallUtf8((byte[] b, uint cap, out uint len) =>
                NativeCore.pp_validate_game_path(input, b, cap, out len, errBuf, (uint)errBuf.Length, out eLen), out string canonical, 1024);
            if (st == NativeCore.PP_ERR_BUFFER_TOO_SMALL) {
                fullPath = null;
                error = "路径超出缓冲区容量。";
                return false;
            }
            if (st == NativeCore.PP_OK)
            {
                fullPath = canonical;
                error = null;
                return true;
            }
            fullPath = null;
            error = eLen > 0 ? NativeCore.DecodeUtf8(errBuf, eLen) : "路径无效。";
            return false;
        }

        private static CancellationTokenRegistration RegisterCancelFlag(CancellationToken cancellationToken, uint[] cancelBuf)
        {
            if (cancellationToken.IsCancellationRequested)
            {
                Volatile.Write(ref cancelBuf[0], 1u);
                return default;
            }
            if (!cancellationToken.CanBeCanceled) return default;
            try
            {
                return cancellationToken.Register(() => Volatile.Write(ref cancelBuf[0], 1u));
            }
            catch (ObjectDisposedException)
            {
                Volatile.Write(ref cancelBuf[0], 1u);
                return default;
            }
        }

        internal bool StartLaunchAttempt(string gamePath, string arguments, string approvedIdentity,
            out string promptIdentity, out string error, AppConfig request, CancellationToken cancellationToken, LaunchOutcome outcome)
        {
            promptIdentity = null;
            error = null;
            var cancelBuf = new uint[1];
            var pin = GCHandle.Alloc(cancelBuf, GCHandleType.Pinned);
            bool cfgRefAdded = false;
            IntPtr cfgPtr = IntPtr.Zero;
            var cfg = request ?? Options;
            try
            {
                using var reg = RegisterCancelFlag(cancellationToken, cancelBuf);
                if (cfg != null && !cfg.Handle.IsInvalid && !cfg.Handle.IsClosed)
                {
                    cfg.Handle.DangerousAddRef(ref cfgRefAdded);
                    cfgPtr = cfg.Handle.DangerousGetHandle();
                }
                if (cancellationToken.IsCancellationRequested) Volatile.Write(ref cancelBuf[0], 1u);
                int ctxSt = NativeCore.pp_engine_set_runtime_context(handle, 0u,
                    NativeCore.HudRuntimeActive ? 1u : 0u,
                    cfg != null && cfg.UnlockMultiInstance ? 1u : 0u);
                if (ctxSt != NativeCore.PP_OK) { error = "无法设置运行时探测环境。"; return false; }
                var pidBuf = new byte[8192];
                var errBuf = new byte[8192];
                int st = NativeCore.pp_engine_start_launch(
                    handle,
                    NativeCore.ToUtf8Null(gamePath ?? string.Empty),
                    NativeCore.ToUtf8Null(arguments ?? string.Empty),
                    NativeCore.ToUtf8Null(approvedIdentity),
                    cfgPtr,
                    pin.AddrOfPinnedObject(),
                    out uint created,
                    pidBuf, (uint)pidBuf.Length, out uint pLen,
                    errBuf, (uint)errBuf.Length, out uint eLen);
                if (outcome != null) outcome.Created = created != 0;
                if (st == NativeCore.PP_OK) return true;
                if (st == NativeCore.PP_ERR_NEEDS_CONFIRM)
                {
                    promptIdentity = pLen > 0 ? NativeCore.DecodeUtf8(pidBuf, pLen) : null;
                    error = eLen > 0 ? NativeCore.DecodeUtf8(errBuf, eLen) : null;
                    return false;
                }
                error = eLen > 0 ? NativeCore.DecodeUtf8(errBuf, eLen) : "启动失败。";
                return false;
            }
            finally
            {
                if (cfgRefAdded) cfg.Handle.DangerousRelease();
                pin.Free();
            }
        }

        internal bool Attach(GameCandidate candidate, string path, bool automatic, string approval,
            out string promptIdentity, out string error, CancellationToken cancellationToken, AppConfig request)
        {
            promptIdentity = null;
            error = null;
            var cancelBuf = new uint[1];
            var pin = GCHandle.Alloc(cancelBuf, GCHandleType.Pinned);
            bool cfgRefAdded = false;
            IntPtr cfgPtr = IntPtr.Zero;
            var cfg = request ?? Options;
            try
            {
                using var reg = RegisterCancelFlag(cancellationToken, cancelBuf);
                if (cfg != null && !cfg.Handle.IsInvalid && !cfg.Handle.IsClosed)
                {
                    cfg.Handle.DangerousAddRef(ref cfgRefAdded);
                    cfgPtr = cfg.Handle.DangerousGetHandle();
                }
                if (cancellationToken.IsCancellationRequested) Volatile.Write(ref cancelBuf[0], 1u);
                int ctxSt = NativeCore.pp_engine_set_runtime_context(handle, 0u,
                    NativeCore.HudRuntimeActive ? 1u : 0u,
                    cfg != null && cfg.UnlockMultiInstance ? 1u : 0u);
                if (ctxSt != NativeCore.PP_OK) { error = "无法设置运行时探测环境。"; return false; }
                var cand = new NativeCore.PpGameCandidate
                {
                    struct_size = (uint)Marshal.SizeOf<NativeCore.PpGameCandidate>(),
                    pid = candidate.Pid,
                    parent_pid = candidate.ParentPid,
                    created_filetime = candidate.Created
                };
                var pidBuf = new byte[8192];
                var errBuf = new byte[8192];
                int st = NativeCore.pp_engine_attach(
                    handle, ref cand,
                    NativeCore.ToUtf8Null(path ?? string.Empty),
                    automatic ? 1u : 0u,
                    NativeCore.ToUtf8Null(approval),
                    cfgPtr,
                    pin.AddrOfPinnedObject(),
                    pidBuf, (uint)pidBuf.Length, out uint pLen,
                    errBuf, (uint)errBuf.Length, out uint eLen);
                if (st == NativeCore.PP_OK) return true;
                if (st == NativeCore.PP_ERR_NEEDS_CONFIRM)
                {
                    promptIdentity = pLen > 0 ? NativeCore.DecodeUtf8(pidBuf, pLen) : null;
                    error = eLen > 0 ? NativeCore.DecodeUtf8(errBuf, eLen) : null;
                    return false;
                }
                error = eLen > 0 ? NativeCore.DecodeUtf8(errBuf, eLen) : "接管失败。";
                return false;
            }
            finally
            {
                if (cfgRefAdded) cfg.Handle.DangerousRelease();
                pin.Free();
            }
        }

        internal bool RetryMonitoring(out string error)
        {
            var errBuf = new byte[1024];
            int st = NativeCore.pp_engine_retry_monitoring(handle, errBuf, (uint)errBuf.Length, out uint eLen);
            if (st == NativeCore.PP_OK) { error = null; return true; }
            error = eLen > 0 ? NativeCore.DecodeUtf8(errBuf, eLen) : "重新监控失败。";
            return false;
        }

        internal bool CheckTrackedProcessExited()
        {
            if (disposed || handle.IsInvalid) return false;
            return NativeCore.pp_engine_check_tracked_exited(handle, out uint exited) == NativeCore.PP_OK && exited != 0;
        }

        internal bool EndFailedManagement(out string key)
        {
            key = null;
            var keyBuf = new byte[128];
            int st = NativeCore.pp_engine_end_failed(handle, keyBuf, (uint)keyBuf.Length, out uint kLen);
            if (st != NativeCore.PP_OK) return false;
            key = kLen > 0 ? NativeCore.DecodeUtf8(keyBuf, kLen) : null;
            return true;
        }

        // Generation-bound variant for batch stop: never ends a newer session.
        internal bool EndFailedManagement(long generation, out string key)
        {
            key = null;
            if (generation <= 0) return false;
            var keyBuf = new byte[128];
            int st = NativeCore.pp_engine_end_failed_generation(handle, (ulong)generation, out uint ended,
                keyBuf, (uint)keyBuf.Length, out uint kLen);
            if (st != NativeCore.PP_OK || ended == 0) return false;
            key = kLen > 0 ? NativeCore.DecodeUtf8(keyBuf, kLen) : null;
            return true;
        }

        internal bool StopMonitoring() => StopMonitoring(out _);

        internal bool StopMonitoring(long generation, out string recoveryFailure, out bool matched)
        {
            recoveryFailure = null;
            matched = false;
            if (disposed || handle.IsInvalid) { matched = false; return false; }
            var recBuf = new byte[1024];
            int st = NativeCore.pp_engine_stop_monitoring_generation(handle, (ulong)generation,
                out uint m, out uint stopped, recBuf, (uint)recBuf.Length, out uint rLen);
            matched = st == NativeCore.PP_OK && m != 0;
            if (rLen > 0) recoveryFailure = NativeCore.DecodeUtf8(recBuf, rLen);
            return matched && stopped != 0;
        }

        internal bool StopMonitoring(out string recoveryFailure)
        {
            recoveryFailure = null;
            if (disposed || handle.IsInvalid) return true;
            var recBuf = new byte[1024];
            int st = NativeCore.pp_engine_stop_monitoring(handle, out uint stopped, recBuf, (uint)recBuf.Length, out uint rLen);
            if (rLen > 0) recoveryFailure = NativeCore.DecodeUtf8(recBuf, rLen);
            return st == NativeCore.PP_OK && stopped != 0;
        }

        internal enum CloseResult : uint { Unknown, Confirmed, Requested, Failed }

        internal void DeclineForce(long generation) => NativeCore.pp_engine_decline_force(handle,(ulong)generation);
        internal uint Restoration(long generation) => NativeCore.pp_engine_restoration(handle,(ulong)generation,out uint status)==NativeCore.PP_OK ? status : 0;
        internal CloseResult CloseSession(long generation, bool force=false)
        {
            if (disposed || handle.IsInvalid || handle.IsClosed) return CloseResult.Unknown;
            uint result;
            int st=force ? NativeCore.pp_engine_force_confirmed(handle,(ulong)generation,out result)
                         : NativeCore.pp_engine_close_session(handle,(ulong)generation,out result);
            if (st != NativeCore.PP_OK)
                return CloseResult.Unknown;
            if (result == (uint)CloseResult.Confirmed) CheckTrackedProcessExited();
            return (CloseResult)result;
        }


        public void Dispose()
        {
            if (disposed) return;
            disposed = true;
            // Dispose handle BEFORE releasing delegate references so Rust cannot invoke a collected delegate.
            handle.Dispose();
            GC.KeepAlive(stateCb);
            GC.KeepAlive(statusCb);
            GC.KeepAlive(exitedCb);
        }
    }

    #endregion
}
