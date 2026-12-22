using System;
using System.Globalization;
using System.IO;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace PetitPlanetFpsUnlocker
{
    internal enum HudConnectionState
    {
        Disconnected,
        Connecting,
        Initializing,
        Connected,
        Unsupported,
        AccessDenied,
        Error
    }

    internal enum HudVisibility
    {
        Unknown,
        Shown,
        Hidden,
        Partial
    }

    internal sealed class HudStatusSnapshot
    {
        internal string Agent { get; init; } = string.Empty;
        internal uint SessionPid { get; init; }
        internal ulong SessionCreated { get; init; }
        internal string Phase { get; init; } = "unknown";
        internal bool SelfCheckOk { get; init; }
        internal string ClientStamp { get; init; } = string.Empty;
        internal string ClientImageSize { get; init; } = string.Empty;
        internal HudVisibility Desired { get; init; } = HudVisibility.Unknown;
        internal HudVisibility Observed { get; init; } = HudVisibility.Unknown;
        internal int HudTargets { get; init; }
        internal int ValidTargets { get; init; }
        internal int ZeroAlpha { get; init; }
        internal ulong Rewrites { get; init; }
        internal int HotkeyVk { get; init; }
        internal int HotkeyMods { get; init; }
        internal string LastCmd { get; init; } = string.Empty;
        internal string Error { get; init; } = string.Empty;

        internal static bool TryParse(string raw, uint expectedPid, ulong expectedCreated, out HudStatusSnapshot snapshot)
        {
            snapshot = null;
            if (string.IsNullOrWhiteSpace(raw)) return false;
            string agent = "", phase = "", stamp = "", imgSize = "", lastCmd = "", err = "";
            uint pid = 0;
            ulong created = 0, rewrites = 0;
            bool selfCheck = false;
            var desired = HudVisibility.Unknown;
            var observed = HudVisibility.Unknown;
            int targets = 0, valid = 0, zero = 0, hkVk = 0, hkMods = 0;
            bool sawEnd = false;

            foreach (string rawLine in raw.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n'))
            {
                string line = rawLine.Trim();
                if (line.Length == 0) continue;
                if (line == "END") { sawEnd = true; break; }
                int eq = line.IndexOf('=');
                if (eq <= 0) continue;
                string k = line.Substring(0, eq).Trim();
                string v = line.Substring(eq + 1).Trim();
                switch (k)
                {
                    case "agent": agent = v; break;
                    case "session_pid": uint.TryParse(v, out pid); break;
                    case "session_created": ulong.TryParse(v, out created); break;
                    case "phase": phase = v; break;
                    case "selfCheck": selfCheck = string.Equals(v, "ok", StringComparison.OrdinalIgnoreCase); break;
                    case "clientStamp": stamp = v; break;
                    case "clientImageSize": imgSize = v; break;
                    case "desired": desired = ParseVis(v); break;
                    case "observed": observed = ParseVis(v); break;
                    case "hudTargets": int.TryParse(v, out targets); break;
                    case "validTargets": int.TryParse(v, out valid); break;
                    case "zeroAlpha": int.TryParse(v, out zero); break;
                    case "rewrites": ulong.TryParse(v, out rewrites); break;
                    case "hotkeyVk": int.TryParse(v, out hkVk); break;
                    case "hotkeyMods": int.TryParse(v, out hkMods); break;
                    case "lastCmd": lastCmd = v; break;
                    case "error": err = v; break;
                }
            }
            if (!sawEnd || pid == 0 || created == 0) return false;
            if (expectedPid != 0 && pid != expectedPid) return false;
            if (expectedCreated != 0 && created != expectedCreated) return false;
            snapshot = new HudStatusSnapshot
            {
                Agent = agent,
                SessionPid = pid,
                SessionCreated = created,
                Phase = phase,
                SelfCheckOk = selfCheck,
                ClientStamp = stamp,
                ClientImageSize = imgSize,
                Desired = desired,
                Observed = observed,
                HudTargets = targets,
                ValidTargets = valid,
                ZeroAlpha = zero,
                Rewrites = rewrites,
                HotkeyVk = hkVk,
                HotkeyMods = hkMods,
                LastCmd = lastCmd,
                Error = err
            };
            return true;
        }

        private static HudVisibility ParseVis(string value) => value switch
        {
            "shown" => HudVisibility.Shown,
            "hidden" => HudVisibility.Hidden,
            "partial" => HudVisibility.Partial,
            _ => HudVisibility.Unknown
        };
    }

    internal interface IHudTransport
    {
        Task<string> SendAsync(string pipeName, string command, int timeoutMs, CancellationToken ct);
    }

    internal sealed class NamedPipeHudTransport : IHudTransport
    {
        internal static readonly NamedPipeHudTransport Instance = new NamedPipeHudTransport();
        private static readonly UTF8Encoding Utf8NoBom = new UTF8Encoding(false);
        private const int MaxResponseBytes = 16 * 1024;

        public async Task<string> SendAsync(string pipeName, string command, int timeoutMs, CancellationToken ct)
        {
            Exception last = null;
            int boundedMs = Math.Max(250, timeoutMs);
            for (int attempt = 0; attempt < 2; attempt++)
            {
                ct.ThrowIfCancellationRequested();
                using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct);
                linked.CancelAfter(boundedMs);
                try
                {
                    using var client = new NamedPipeClientStream(".", pipeName, PipeDirection.InOut, PipeOptions.Asynchronous);
                    await client.ConnectAsync(boundedMs, linked.Token).ConfigureAwait(false);
                    byte[] payload = Utf8NoBom.GetBytes(command.Trim() + "\n");
                    await client.WriteAsync(payload, 0, payload.Length, linked.Token).ConfigureAwait(false);
                    await client.FlushAsync(linked.Token).ConfigureAwait(false);

                    byte[] buf = new byte[1024];
                    using var ms = new MemoryStream();
                    while (ms.Length < MaxResponseBytes)
                    {
                        int n = await client.ReadAsync(buf, 0, Math.Min(buf.Length, MaxResponseBytes - (int)ms.Length), linked.Token).ConfigureAwait(false);
                        if (n <= 0) break;
                        ms.Write(buf, 0, n);
                        if (HasEndMarkerBytes(ms.GetBuffer(), (int)ms.Length))
                            return Utf8NoBom.GetString(ms.GetBuffer(), 0, (int)ms.Length);
                    }
                    return Utf8NoBom.GetString(ms.GetBuffer(), 0, (int)ms.Length);
                }
                catch (OperationCanceledException) when (!ct.IsCancellationRequested)
                {
                    last = new TimeoutException("HUD pipe timed out.");
                    if (attempt == 0) await Task.Delay(50, ct).ConfigureAwait(false);
                }
                catch (Exception ex) when (attempt == 0 && (ex is TimeoutException || ex is IOException))
                {
                    last = ex;
                    await Task.Delay(50, ct).ConfigureAwait(false);
                }
            }
            if (last != null) throw last;
            throw new IOException("HUD pipe unavailable.");
        }

        private static bool HasEndMarkerBytes(byte[] buffer, int length)
        {
            if (length >= 5 && buffer[length - 5] == '\n' && buffer[length - 4] == 'E' && buffer[length - 3] == 'N' && buffer[length - 2] == 'D' && buffer[length - 1] == '\n') return true;
            if (length >= 6 && buffer[length - 6] == '\n' && buffer[length - 5] == 'E' && buffer[length - 4] == 'N' && buffer[length - 3] == 'D' && buffer[length - 2] == '\r' && buffer[length - 1] == '\n') return true;
            if (length >= 4 && buffer[length - 4] == '\n' && buffer[length - 3] == 'E' && buffer[length - 2] == 'N' && buffer[length - 1] == 'D') return true;
            if (length == 4 && buffer[0] == 'E' && buffer[1] == 'N' && buffer[2] == 'D' && buffer[3] == '\n') return true;
            if (length == 5 && buffer[0] == 'E' && buffer[1] == 'N' && buffer[2] == 'D' && buffer[3] == '\r' && buffer[4] == '\n') return true;
            return false;
        }
    }

    internal delegate int HudInjectFunc(uint pid, ulong expectedCreated, string dllPath, out int win32Error);

    // Decoupled session manager for the experimental HUD agent.
    // Never injects automatically on startup or FPS attach.
    // Never restores HUD state on disconnect or app shutdown.
    internal sealed class HudSessionManager : IDisposable
    {
        internal const string AgentDllName = "PetitPlanetHudAgent.dll";

        private readonly IHudTransport transport;
        private readonly HudInjectFunc injector;
        private readonly string pipePrefix;
        private readonly object sync = new object();
        private readonly SemaphoreSlim opGate = new SemaphoreSlim(1, 1);

        private uint activePid;
        private ulong activeCreated;
        private long sessionGen;
        private (int Vk, int Mods)? pendingHotkey;
        private string lastErrorKey;
        private bool disposed;

        internal HudConnectionState ConnectionState
        {
            get { lock (sync) return connectionState; }
            private set { lock (sync) connectionState = value; }
        }
        private HudConnectionState connectionState = HudConnectionState.Disconnected;
        internal HudStatusSnapshot LastStatus
        {
            get { lock (sync) return lastStatus; }
            private set { lock (sync) lastStatus = value; }
        }
        private HudStatusSnapshot lastStatus;
        internal string LastErrorKey
        {
            get { lock (sync) return lastErrorKey; }
            private set { lock (sync) lastErrorKey = value; }
        }
        internal uint ActivePid { get { lock (sync) return activePid; } }
        internal ulong ActiveCreated { get { lock (sync) return activeCreated; } }

        internal HudSessionManager(IHudTransport transport = null, HudInjectFunc injector = null, string pipePrefix = "PetitPlanetHudAgent")
        {
            this.transport = transport ?? NamedPipeHudTransport.Instance;
            this.injector = injector ?? InjectVerifiedProcess;
            this.pipePrefix = string.IsNullOrWhiteSpace(pipePrefix) ? "PetitPlanetHudAgent" : pipePrefix;
        }

        internal static bool ParseGameKey(string gameKey, out uint pid, out ulong created)
        {
            pid = 0;
            created = 0;
            if (string.IsNullOrWhiteSpace(gameKey)) return false;
            var parts = gameKey.Split('/');
            return parts.Length == 2 &&
                uint.TryParse(parts[0], NumberStyles.None, CultureInfo.InvariantCulture, out pid) && pid != 0 &&
                ulong.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out created) && created != 0;
        }

        internal string GetPipeName(uint pid, ulong created) => $"{pipePrefix}.{pid}.{created}";

        // Updates the tracked game session identity. Any change (exit, new process, PID reuse)
        // clears stale HUD state without sending any command to the previous process.
        internal void SyncSessionIdentity(string gameKey)
        {
            lock (sync)
            {
                if (!ParseGameKey(gameKey, out uint pid, out ulong created))
                {
                    if (activePid != 0 || connectionState != HudConnectionState.Disconnected || lastStatus != null)
                        ResetStateLocked();
                    return;
                }
                if (pid != activePid || created != activeCreated)
                {
                    ResetStateLocked();
                    activePid = pid;
                    activeCreated = created;
                }
            }
        }

        // Disconnect locally only — NEVER sends SHOW or restores the game's HUD.
        internal void DetachLocal()
        {
            lock (sync) ResetStateLocked();
        }

        private void ResetStateLocked()
        {
            sessionGen++;
            activePid = 0;
            activeCreated = 0;
            pendingHotkey = null;
            lastStatus = null;
            connectionState = HudConnectionState.Disconnected;
            lastErrorKey = null;
        }

        private bool IsCurrentLocked(long gen, uint pid, ulong created) =>
            !disposed && sessionGen == gen && activePid == pid && activeCreated == created;

        internal async Task<bool> ConnectOrSyncAsync(string gameKey, string dllPath, int hotkeyVk, int hotkeyMods, bool allowInject, CancellationToken ct)
        {
            if (!ParseGameKey(gameKey, out uint pid, out ulong created))
            {
                lock (sync) ResetStateLocked();
                LastErrorKey = "请先启动或接管游戏会话。";
                return false;
            }
            SyncSessionIdentity(gameKey);
            long gen;
            lock (sync)
            {
                if (disposed) return false;
                pendingHotkey = (hotkeyVk, hotkeyMods);
                gen = sessionGen;
            }

            await opGate.WaitAsync(ct).ConfigureAwait(false);
            try
            {
                lock (sync)
                {
                    if (!IsCurrentLocked(gen, pid, created)) return false;
                    connectionState = HudConnectionState.Connecting;
                    lastErrorKey = null;
                }

                // Step 1: Always probe existing pipe first so reopening the tool reconnects
                // cleanly and reads real game state WITHOUT injecting a second time.
                if (await TryQueryStatusLockedAsync(pid, created, gen, 350, ct).ConfigureAwait(false))
                {
                    return await FlushPendingHotkeyIfConnectedAsync(pid, created, gen, ct).ConfigureAwait(false);
                }

                lock (sync)
                {
                    if (!IsCurrentLocked(gen, pid, created)) return false;
                }
                if (!allowInject)
                {
                    lock (sync)
                    {
                        if (!IsCurrentLocked(gen, pid, created)) return false;
                        connectionState = HudConnectionState.Disconnected;
                        lastErrorKey = "未检测到已连接的 HUD 模块。";
                    }
                    return false;
                }

                // Step 2: Explicit opt-in injection into the verified target session only.
                if (string.IsNullOrWhiteSpace(dllPath) || !IsValidX64Dll(dllPath))
                {
                    lock (sync)
                    {
                        if (!IsCurrentLocked(gen, pid, created)) return false;
                        connectionState = HudConnectionState.Error;
                        lastErrorKey = "缺少有效的 PetitPlanetHudAgent.dll，无法连接游戏界面。";
                    }
                    return false;
                }

                int injectResult = injector(pid, created, dllPath, out int win32);
                lock (sync)
                {
                    if (!IsCurrentLocked(gen, pid, created)) return false;
                    if (injectResult == 5 || win32 == 5)
                    {
                        connectionState = HudConnectionState.AccessDenied;
                        lastErrorKey = "访问被拒绝（错误码 5）。游戏权限高于当前工具，请按需手动以管理员身份运行后再试。";
                        return false;
                    }
                    if (injectResult != 0)
                    {
                        connectionState = HudConnectionState.Error;
                        lastErrorKey = injectResult == -2
                            ? "目标进程身份已变化，已取消加载 HUD 模块。"
                            : "加载 HUD 模块失败，请检查权限与进程状态。";
                        return false;
                    }
                }

                // Step 3: Wait briefly for the agent pipe to come up and read real status.
                for (int i = 0; i < 16; i++)
                {
                    ct.ThrowIfCancellationRequested();
                    await Task.Delay(250, ct).ConfigureAwait(false);
                    lock (sync) { if (!IsCurrentLocked(gen, pid, created)) return false; }
                    if (await TryQueryStatusLockedAsync(pid, created, gen, 500, ct).ConfigureAwait(false))
                    {
                        return await FlushPendingHotkeyIfConnectedAsync(pid, created, gen, ct).ConfigureAwait(false);
                    }
                }
                lock (sync)
                {
                    if (IsCurrentLocked(gen, pid, created))
                    {
                        connectionState = HudConnectionState.Error;
                        lastErrorKey = "HUD 模块未在预期时间内响应，请重试状态同步。";
                    }
                }
                return false;
            }
            finally { opGate.Release(); }
        }

        private async Task<bool> FlushPendingHotkeyIfConnectedAsync(uint pid, ulong created, long gen, CancellationToken ct)
        {
            (int Vk, int Mods)? hk;
            lock (sync)
            {
                if (!IsCurrentLocked(gen, pid, created)) return false;
                if (connectionState != HudConnectionState.Connected) return true;
                hk = pendingHotkey;
            }
            if (!hk.HasValue) return true;
            bool ok = await SendCommandLockedAsync(pid, created, gen, $"HOTKEY {hk.Value.Vk} {hk.Value.Mods}", 800, ct).ConfigureAwait(false);
            if (ok)
            {
                lock (sync)
                {
                    if (IsCurrentLocked(gen, pid, created) && pendingHotkey == hk)
                        pendingHotkey = null;
                }
            }
            return ok;
        }

        internal async Task<bool> RefreshStatusAsync(CancellationToken ct)
        {
            uint pid;
            ulong created;
            long gen;
            lock (sync)
            {
                if (disposed || activePid == 0 || activeCreated == 0)
                {
                    ResetStateLocked();
                    return false;
                }
                pid = activePid;
                created = activeCreated;
                gen = sessionGen;
            }
            await opGate.WaitAsync(ct).ConfigureAwait(false);
            try
            {
                lock (sync) { if (!IsCurrentLocked(gen, pid, created)) return false; }
                bool ok = await TryQueryStatusLockedAsync(pid, created, gen, 500, ct).ConfigureAwait(false);
                if (ok)
                {
                    bool shouldPush;
                    lock (sync)
                    {
                        shouldPush = IsCurrentLocked(gen, pid, created) &&
                            connectionState == HudConnectionState.Connected && pendingHotkey.HasValue;
                    }
                    if (shouldPush)
                        await FlushPendingHotkeyIfConnectedAsync(pid, created, gen, ct).ConfigureAwait(false);
                }
                return ok;
            }
            finally { opGate.Release(); }
        }

        internal async Task<bool> SetHiddenAsync(bool hide, CancellationToken ct)
        {
            uint pid;
            ulong created;
            long gen;
            lock (sync)
            {
                if (disposed || activePid == 0 || activeCreated == 0 || connectionState != HudConnectionState.Connected)
                {
                    lastErrorKey = "请先连接有效的 HUD 会话。";
                    return false;
                }
                if (lastStatus == null || !lastStatus.SelfCheckOk)
                {
                    lastErrorKey = "当前游戏版本未通过自检，已禁止写入。";
                    return false;
                }
                // Refuse blind hide when real state is unknown; allow explicit restore (SHOW).
                if (hide && lastStatus.Observed == HudVisibility.Unknown)
                {
                    lastErrorKey = "当前 HUD 状态未知，请先重新同步状态，避免盲目切换。";
                    return false;
                }
                pid = activePid;
                created = activeCreated;
                gen = sessionGen;
            }
            string cmd = hide ? "HIDE" : "SHOW";
            await opGate.WaitAsync(ct).ConfigureAwait(false);
            try
            {
                lock (sync)
                {
                    if (!IsCurrentLocked(gen, pid, created) || connectionState != HudConnectionState.Connected)
                        return false;
                }
                return await SendCommandLockedAsync(pid, created, gen, cmd, 1500, ct).ConfigureAwait(false);
            }
            finally { opGate.Release(); }
        }

        internal async Task<bool> ToggleSafeAsync(CancellationToken ct)
        {
            HudVisibility observed;
            lock (sync)
            {
                if (disposed || lastStatus == null || connectionState != HudConnectionState.Connected)
                {
                    lastErrorKey = "请先连接有效的 HUD 会话。";
                    return false;
                }
                observed = lastStatus.Observed;
            }
            if (observed == HudVisibility.Unknown)
            {
                LastErrorKey = "当前 HUD 状态未知，请先重新同步状态，避免盲目切换。";
                return false;
            }
            bool shouldHide = observed == HudVisibility.Shown;
            return await SetHiddenAsync(shouldHide, ct).ConfigureAwait(false);
        }

        internal async Task<bool> PushHotkeyAsync(int vk, int mods, CancellationToken ct)
        {
            uint pid;
            ulong created;
            long gen;
            lock (sync)
            {
                if (disposed || activePid == 0 || activeCreated == 0) return false;
                if (connectionState == HudConnectionState.Initializing)
                {
                    pendingHotkey = (vk, mods);
                    return true;
                }
                if (connectionState != HudConnectionState.Connected) return false;
                pid = activePid;
                created = activeCreated;
                gen = sessionGen;
                pendingHotkey = (vk, mods);
            }
            await opGate.WaitAsync(ct).ConfigureAwait(false);
            try
            {
                lock (sync)
                {
                    if (!IsCurrentLocked(gen, pid, created)) return false;
                    if (connectionState == HudConnectionState.Initializing) return true;
                    if (connectionState != HudConnectionState.Connected) return false;
                }
                bool ok = await SendCommandLockedAsync(pid, created, gen, $"HOTKEY {vk} {mods}", 800, ct).ConfigureAwait(false);
                if (ok)
                {
                    lock (sync)
                    {
                        if (IsCurrentLocked(gen, pid, created) && pendingHotkey == (vk, mods))
                            pendingHotkey = null;
                    }
                }
                return ok;
            }
            finally { opGate.Release(); }
        }

        private Task<bool> TryQueryStatusLockedAsync(uint pid, ulong created, long gen, int timeoutMs, CancellationToken ct) =>
            ExecuteCommandLockedAsync(pid, created, gen, "STATUS", timeoutMs, resetOnlyIfActive: true, ct);

        private Task<bool> SendCommandLockedAsync(uint pid, ulong created, long gen, string cmd, int timeoutMs, CancellationToken ct) =>
            ExecuteCommandLockedAsync(pid, created, gen, cmd, timeoutMs, resetOnlyIfActive: false, ct);

        private async Task<bool> ExecuteCommandLockedAsync(uint pid, ulong created, long gen, string cmd, int timeoutMs, bool resetOnlyIfActive, CancellationToken ct)
        {
            try
            {
                string raw = await transport.SendAsync(GetPipeName(pid, created), cmd, timeoutMs, ct).ConfigureAwait(false);
                lock (sync)
                {
                    if (!IsCurrentLocked(gen, pid, created)) return false;
                    if (!HudStatusSnapshot.TryParse(raw, pid, created, out var snap))
                    {
                        connectionState = HudConnectionState.Error;
                        lastStatus = null;
                        lastErrorKey = "HUD 返回的会话身份不匹配或格式无效。";
                        return false;
                    }
                    ApplySnapshotLocked(snap);
                    return true;
                }
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch
            {
                lock (sync)
                {
                    if (IsCurrentLocked(gen, pid, created) &&
                        (!resetOnlyIfActive || connectionState == HudConnectionState.Connected || connectionState == HudConnectionState.Initializing))
                    {
                        connectionState = HudConnectionState.Disconnected;
                        lastStatus = null;
                        lastErrorKey = "HUD 连接已断开，游戏界面保持当前状态。";
                    }
                }
                return false;
            }
        }

        private void ApplySnapshotLocked(HudStatusSnapshot snap)
        {
            lastStatus = snap;
            if (snap.Phase == "initializing")
            {
                connectionState = HudConnectionState.Initializing;
                lastErrorKey = null;
            }
            else if (snap.Phase == "unsupported" || !snap.SelfCheckOk)
            {
                connectionState = HudConnectionState.Unsupported;
                lastErrorKey = "当前游戏版本未通过 HUD 自检，已禁用写入。";
            }
            else if (snap.Phase == "error")
            {
                connectionState = HudConnectionState.Error;
                lastErrorKey = "HUD 模块报告错误。";
            }
            else
            {
                connectionState = HudConnectionState.Connected;
                if (snap.Error == "rewrite_limit")
                    lastErrorKey = "游戏持续重写 HUD 透明度，看门狗已停止自动重写。";
                else if (snap.Error == "no_targets")
                    lastErrorKey = "当前画面未识别到主 HUD 元素，请进入游戏世界后重试。";
                else
                    lastErrorKey = null;
            }
        }

        public void Dispose()
        {
            // Explicitly do NOT restore HUD on dispose/exit.
            lock (sync)
            {
                disposed = true;
                ResetStateLocked();
            }
        }

        internal static bool IsValidX64Dll(string path)
        {
            try
            {
                if (!File.Exists(path)) return false;
                byte[] buf = new byte[512];
                using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
                int read = fs.Read(buf, 0, buf.Length);
                if (read < 64 || buf[0] != 0x4D || buf[1] != 0x5A) return false;
                int peOff = BitConverter.ToInt32(buf, 0x3C);
                if (peOff < 0 || peOff + 6 > read) return false;
                if (buf[peOff] != 0x50 || buf[peOff + 1] != 0x45 || buf[peOff + 2] != 0 || buf[peOff + 3] != 0) return false;
                return BitConverter.ToUInt16(buf, peOff + 4) == 0x8664;
            }
            catch
            {
                return false;
            }
        }

        private const uint ProcessAccessInject = 0x0002 | 0x0008 | 0x0010 | 0x0020 | 0x0400; // CREATE_THREAD | VM_OP | VM_READ | VM_WRITE | QUERY_INFO
        private const uint MemCommitReserve = 0x1000 | 0x2000;
        private const uint MemRelease = 0x8000;
        private const uint PageReadWrite = 0x04;

        private static int InjectVerifiedProcess(uint pid, ulong expectedCreated, string dllPath, out int win32Error)
        {
            win32Error = 0;
            IntPtr hProcess = OpenProcess(ProcessAccessInject, false, pid);
            if (hProcess == IntPtr.Zero)
            {
                win32Error = Marshal.GetLastWin32Error();
                return win32Error == 5 ? 5 : -1;
            }
            try
            {
                // Verify process creation time and executable name before touching memory.
                if (!GetProcessTimes(hProcess, out long created, out _, out _, out _) || (ulong)created != expectedCreated)
                {
                    return -2;
                }
                var imageBuf = new StringBuilder(1024);
                int cap = imageBuf.Capacity;
                if (!QueryFullProcessImageNameW(hProcess, 0, imageBuf, ref cap))
                {
                    win32Error = Marshal.GetLastWin32Error();
                    return -2;
                }
                string exeName = Path.GetFileName(imageBuf.ToString());
                if (!string.Equals(exeName, AppConfig.DefaultGameExeName, StringComparison.OrdinalIgnoreCase))
                {
                    return -2;
                }

                string fullDll = Path.GetFullPath(dllPath);
                byte[] bytes = Encoding.Unicode.GetBytes(fullDll + "\0");
                IntPtr remote = VirtualAllocEx(hProcess, IntPtr.Zero, (UIntPtr)bytes.Length, MemCommitReserve, PageReadWrite);
                if (remote == IntPtr.Zero)
                {
                    win32Error = Marshal.GetLastWin32Error();
                    return win32Error == 5 ? 5 : -3;
                }
                bool freeRemote = false;
                try
                {
                    if (!WriteProcessMemory(hProcess, remote, bytes, (UIntPtr)bytes.Length, out UIntPtr written) ||
                        written.ToUInt64() != (ulong)bytes.Length)
                    {
                        win32Error = Marshal.GetLastWin32Error();
                        freeRemote = true;
                        return win32Error == 5 ? 5 : -4;
                    }
                    IntPtr kernel32 = GetModuleHandleW("kernel32.dll");
                    IntPtr loadLib = GetProcAddress(kernel32, "LoadLibraryW");
                    if (loadLib == IntPtr.Zero)
                    {
                        win32Error = Marshal.GetLastWin32Error();
                        freeRemote = true;
                        return -5;
                    }
                    IntPtr hThread = CreateRemoteThread(hProcess, IntPtr.Zero, UIntPtr.Zero, loadLib, remote, 0, out _);
                    if (hThread == IntPtr.Zero)
                    {
                        win32Error = Marshal.GetLastWin32Error();
                        freeRemote = true;
                        return win32Error == 5 ? 5 : -6;
                    }
                    try
                    {
                        uint wait = WaitForSingleObject(hThread, 15000);
                        if (wait != 0) return -7; // Keep remote string alive while LoadLibraryW thread may still read it.
                        freeRemote = true;
                        if (!GetExitCodeThread(hThread, out uint exitCode) ||
                            (exitCode == 0 && !IsModuleLoaded(pid, Path.GetFileName(fullDll))))
                            return -8;
                        return 0;
                    }
                    finally { CloseHandle(hThread); }
                }
                finally
                {
                    if (freeRemote) VirtualFreeEx(hProcess, remote, UIntPtr.Zero, MemRelease);
                }
            }
            finally { CloseHandle(hProcess); }
        }

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern IntPtr OpenProcess(uint desiredAccess, bool inheritHandle, uint processId);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool CloseHandle(IntPtr handle);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool GetProcessTimes(IntPtr hProcess, out long creation, out long exit, out long kernel, out long user);

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern bool QueryFullProcessImageNameW(IntPtr hProcess, int flags, StringBuilder exeName, ref int size);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern IntPtr VirtualAllocEx(IntPtr hProcess, IntPtr address, UIntPtr size, uint allocationType, uint protect);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool VirtualFreeEx(IntPtr hProcess, IntPtr address, UIntPtr size, uint freeType);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool WriteProcessMemory(IntPtr hProcess, IntPtr baseAddress, byte[] buffer, UIntPtr size, out UIntPtr numberOfBytesWritten);

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern IntPtr GetModuleHandleW(string moduleName);

        [DllImport("kernel32.dll", CharSet = CharSet.Ansi, SetLastError = true)]
        private static extern IntPtr GetProcAddress(IntPtr hModule, string procName);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern IntPtr CreateRemoteThread(IntPtr hProcess, IntPtr attributes, UIntPtr stackSize, IntPtr startAddress, IntPtr parameter, uint creationFlags, out uint threadId);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern uint WaitForSingleObject(IntPtr handle, uint milliseconds);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool GetExitCodeThread(IntPtr hThread, out uint exitCode);

        private const uint Th32csSnapModule = 0x00000008;
        private const uint Th32csSnapModule32 = 0x00000010;

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct ModuleEntry32W
        {
            public uint dwSize;
            public uint th32ModuleID;
            public uint th32ProcessID;
            public uint GlblcntUsage;
            public uint ProccntUsage;
            public IntPtr modBaseAddr;
            public uint modBaseSize;
            public IntPtr hModule;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)]
            public string szModule;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)]
            public string szExePath;
        }

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern IntPtr CreateToolhelp32Snapshot(uint dwFlags, uint th32ProcessID);

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern bool Module32FirstW(IntPtr hSnapshot, ref ModuleEntry32W lpme);

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern bool Module32NextW(IntPtr hSnapshot, ref ModuleEntry32W lpme);

        private static bool IsModuleLoaded(uint pid, string moduleName)
        {
            if (string.IsNullOrEmpty(moduleName)) return false;
            IntPtr snap = CreateToolhelp32Snapshot(Th32csSnapModule | Th32csSnapModule32, pid);
            if (snap == IntPtr.Zero || snap == new IntPtr(-1)) return false;
            try
            {
                var entry = new ModuleEntry32W { dwSize = (uint)Marshal.SizeOf<ModuleEntry32W>() };
                if (!Module32FirstW(snap, ref entry)) return false;
                do
                {
                    if (string.Equals(entry.szModule, moduleName, StringComparison.OrdinalIgnoreCase))
                        return true;
                } while (Module32NextW(snap, ref entry));
                return false;
            }
            finally { CloseHandle(snap); }
        }
    }
}
