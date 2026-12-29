using System;
using System.Buffers;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;

namespace PetitPlanetFpsUnlocker
{
    internal enum HudConnectionState : uint
    {
        Disconnected = 0,
        Connecting = 1,
        Initializing = 2,
        Connected = 3,
        Unsupported = 4,
        AccessDenied = 5,
        Error = 6
    }

    internal enum HudVisibility : uint
    {
        Unknown = 0,
        Shown = 1,
        Hidden = 2,
        Partial = 3
    }

    internal sealed class HudStatusSnapshot
    {
        internal uint SessionPid { get; init; }
        internal ulong SessionCreated { get; init; }
        internal bool SelfCheckOk { get; init; }
        internal HudVisibility Desired { get; init; } = HudVisibility.Unknown;
        internal HudVisibility Observed { get; init; } = HudVisibility.Unknown;
        internal int HudTargets { get; init; }
        internal int ValidTargets { get; init; }
        internal int ZeroAlpha { get; init; }
        internal ulong Rewrites { get; init; }
        internal int HotkeyVk { get; init; }
        internal int HotkeyMods { get; init; }
    }

    // Main-edition-only thin adapter backed by Rust `petit_planet_core.dll` (`pp_hud_manager_*`).
    internal sealed class HudSessionManager : IDisposable
    {
        internal const string AgentDllName = "PetitPlanetHudAgent.dll";
        private readonly PpHudManagerSafeHandle handle;
        private bool disposed;

        internal HudSessionManager(string pipePrefix = null)
        {
            int st = NativeCore.pp_hud_manager_create(NativeCore.ToUtf8Null(pipePrefix), out IntPtr ptr);
            if (st != NativeCore.PP_OK || ptr == IntPtr.Zero)
                throw new InvalidOperationException($"Failed to create native HUD manager (status={st}).");
            handle = new PpHudManagerSafeHandle(ptr);
        }

        internal readonly struct HudStateSnapshot
        {
            internal HudConnectionState ConnectionState { get; init; }
            internal uint ActivePid { get; init; }
            internal ulong ActiveCreated { get; init; }
            internal string LastErrorKey { get; init; }
            internal HudStatusSnapshot LastStatus { get; init; }
        }

        internal HudStateSnapshot CaptureState()
        {
            var (s, err) = ReadState();
            HudStatusSnapshot status = s.has_snapshot == 0
                ? null
                : new HudStatusSnapshot
                {
                    SessionPid = s.active_pid,
                    SessionCreated = s.active_created,
                    SelfCheckOk = s.self_check_ok != 0,
                    Desired = (HudVisibility)s.desired,
                    Observed = (HudVisibility)s.observed,
                    HudTargets = s.hud_targets,
                    ValidTargets = s.valid_targets,
                    ZeroAlpha = s.zero_alpha,
                    Rewrites = s.rewrites,
                    HotkeyVk = s.hotkey_vk,
                    HotkeyMods = s.hotkey_mods
                };
            return new HudStateSnapshot
            {
                ConnectionState = (HudConnectionState)s.connection_state,
                ActivePid = s.active_pid,
                ActiveCreated = s.active_created,
                LastErrorKey = err,
                LastStatus = status
            };
        }

        private (NativeCore.PpHudState state, string err) ReadState()
        {
            var s = new NativeCore.PpHudState { struct_size = (uint)Marshal.SizeOf<NativeCore.PpHudState>() };
            if (disposed || handle.IsInvalid || handle.IsClosed) return (s, null);
            byte[] errBuf = ArrayPool<byte>.Shared.Rent(1024);
            try
            {
                if (NativeCore.pp_hud_manager_get_state(handle, ref s, errBuf, (uint)errBuf.Length, out uint eLen) != NativeCore.PP_OK)
                    return (s, null);
                return (s, eLen > 0 ? NativeCore.DecodeUtf8(errBuf, eLen) : null);
            }
            finally
            {
                ArrayPool<byte>.Shared.Return(errBuf);
            }
        }

        internal HudConnectionState ConnectionState => (HudConnectionState)ReadState().state.connection_state;
        internal uint ActivePid => ReadState().state.active_pid;
        internal ulong ActiveCreated => ReadState().state.active_created;
        internal string LastErrorKey => ReadState().err;

        internal HudStatusSnapshot LastStatus
        {
            get
            {
                var (s, _) = ReadState();
                if (s.has_snapshot == 0) return null;
                return new HudStatusSnapshot
                {
                    SessionPid = s.active_pid,
                    SessionCreated = s.active_created,
                    SelfCheckOk = s.self_check_ok != 0,
                    Desired = (HudVisibility)s.desired,
                    Observed = (HudVisibility)s.observed,
                    HudTargets = s.hud_targets,
                    ValidTargets = s.valid_targets,
                    ZeroAlpha = s.zero_alpha,
                    Rewrites = s.rewrites,
                    HotkeyVk = s.hotkey_vk,
                    HotkeyMods = s.hotkey_mods
                };
            }
        }

        internal void SyncSessionIdentity(string gameKey)
        {
            if (disposed || handle.IsInvalid) return;
            NativeCore.pp_hud_manager_sync_session(handle, NativeCore.ToUtf8Null(gameKey));
        }

        internal void DetachLocal()
        {
            if (disposed || handle.IsInvalid) return;
            NativeCore.pp_hud_manager_detach_local(handle);
        }

        private Task<bool> RunWithCancelAsync(CancellationToken ct, Func<IntPtr, int> call)
        {
            return Task.Run(() =>
            {
                if (disposed || handle.IsInvalid) return false;
                var cancelBuf = new uint[1];
                var pin = GCHandle.Alloc(cancelBuf, GCHandleType.Pinned);
                try
                {
                    CancellationTokenRegistration reg = default;
                    if (ct.IsCancellationRequested)
                    {
                        Volatile.Write(ref cancelBuf[0], 1u);
                    }
                    else if (ct.CanBeCanceled)
                    {
                        try { reg = ct.Register(() => Volatile.Write(ref cancelBuf[0], 1u)); }
                        catch (ObjectDisposedException) { Volatile.Write(ref cancelBuf[0], 1u); }
                    }
                    using var _regGuard = reg;
                    if (ct.IsCancellationRequested) Volatile.Write(ref cancelBuf[0], 1u);
                    return call(pin.AddrOfPinnedObject()) == NativeCore.PP_OK;
                }
                finally
                {
                    pin.Free();
                }
            }, ct);
        }

        internal Task<bool> ConnectOrSyncAsync(string gameKey, string dllPath, int hotkeyVk, int hotkeyMods, bool allowInject, CancellationToken ct) =>
            RunWithCancelAsync(ct, cancelPtr => NativeCore.pp_hud_manager_connect_or_sync(
                handle, NativeCore.ToUtf8Null(gameKey), NativeCore.ToUtf8Null(dllPath),
                hotkeyVk, hotkeyMods, allowInject ? 1u : 0u, cancelPtr));

        internal Task<bool> RefreshStatusAsync(CancellationToken ct) =>
            RunWithCancelAsync(ct, cancelPtr => NativeCore.pp_hud_manager_refresh(handle, cancelPtr));

        internal Task<bool> SetHiddenAsync(bool hide, CancellationToken ct) =>
            RunWithCancelAsync(ct, cancelPtr => NativeCore.pp_hud_manager_set_hidden(handle, hide ? 1u : 0u, cancelPtr));

        internal Task<bool> ToggleSafeAsync(CancellationToken ct) =>
            RunWithCancelAsync(ct, cancelPtr => NativeCore.pp_hud_manager_toggle_safe(handle, cancelPtr));

        internal Task<bool> PushHotkeyAsync(int vk, int mods, CancellationToken ct) =>
            RunWithCancelAsync(ct, cancelPtr => NativeCore.pp_hud_manager_push_hotkey(handle, vk, mods, cancelPtr));

        public void Dispose()
        {
            if (disposed) return;
            disposed = true;
            handle.Dispose();
        }
    }
}
