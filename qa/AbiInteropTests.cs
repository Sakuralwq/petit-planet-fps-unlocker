using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using PetitPlanetFpsUnlocker;

internal static class AbiInteropTests
{
    private static int passed;
    private static int failed;

    private static void Check(bool cond, string name, string detail = null)
    {
        if (cond)
        {
            passed++;
            Console.WriteLine("PASS " + name);
        }
        else
        {
            failed++;
            Console.WriteLine("FAIL " + name + (string.IsNullOrEmpty(detail) ? "" : " :: " + detail));
        }
    }

    private sealed class MockPipeAgent : IDisposable
    {
        private readonly string pipeName;
        private readonly uint pid;
        private readonly ulong created;
        private readonly CancellationTokenSource cts = new CancellationTokenSource();
        private readonly Task serverTask;
        private readonly object gate = new object();

        public string Phase = "ready";
        public bool SelfCheckOk = true;
        public string Desired = "shown";
        public string Observed = "shown";
        public int HudTargets = 74;
        public int ValidTargets = 74;
        public int ZeroAlpha = 0;
        public int HotkeyVk = 0x79;
        public int HotkeyMods = 0;
        public uint OverrideReplyPid;
        public List<string> Commands = new List<string>();

        public MockPipeAgent(string pipeName, uint pid, ulong created)
        {
            this.pipeName = pipeName;
            this.pid = pid;
            this.created = created;
            serverTask = Task.Run(ServeAsync);
        }

        private async Task ServeAsync()
        {
            var utf8 = new UTF8Encoding(false);
            while (!cts.IsCancellationRequested)
            {
                try
                {
                    using (var server = new NamedPipeServerStream(pipeName, PipeDirection.InOut, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous))
                    {
                        await server.WaitForConnectionAsync(cts.Token).ConfigureAwait(false);
                        using (var reader = new StreamReader(server, utf8, false, 1024, true))
                        {
                            string line = await reader.ReadLineAsync(cts.Token).ConfigureAwait(false);
                            string reply;
                            lock (gate)
                            {
                                if (!string.IsNullOrEmpty(line))
                                {
                                    Commands.Add(line);
                                    if (line == "HIDE") { Desired = "hidden"; Observed = "hidden"; ZeroAlpha = ValidTargets; }
                                    else if (line == "SHOW") { Desired = "shown"; Observed = "shown"; ZeroAlpha = 0; }
                                    else if (line.StartsWith("HOTKEY ", StringComparison.Ordinal))
                                    {
                                        var p = line.Split(' ');
                                        if (p.Length >= 3) { HotkeyVk = int.Parse(p[1]); HotkeyMods = int.Parse(p[2]); }
                                    }
                                }
                                uint rPid = OverrideReplyPid != 0 ? OverrideReplyPid : pid;
                                reply =
                                    "agent=MockHudAgent\n" +
                                    $"session_pid={rPid}\n" +
                                    $"session_created={created}\n" +
                                    $"phase={Phase}\n" +
                                    $"selfCheck={(SelfCheckOk ? "ok" : "failed")}\n" +
                                    "clientStamp=0x6AF5ED26\n" +
                                    "clientImageSize=0x158A3000\n" +
                                    $"desired={Desired}\n" +
                                    $"observed={Observed}\n" +
                                    $"hudTargets={HudTargets}\n" +
                                    $"validTargets={ValidTargets}\n" +
                                    $"zeroAlpha={ZeroAlpha}\n" +
                                    "rewrites=0\n" +
                                    $"hotkeyVk={HotkeyVk}\n" +
                                    $"hotkeyMods={HotkeyMods}\n" +
                                    $"lastCmd={line ?? ""}\n" +
                                    "error=\n" +
                                    "END\n";
                            }
                            byte[] bytes = utf8.GetBytes(reply);
                            await server.WriteAsync(bytes, 0, bytes.Length, cts.Token).ConfigureAwait(false);
                            await server.FlushAsync(cts.Token).ConfigureAwait(false);
                        }
                    }
                }
                catch (OperationCanceledException) { break; }
                catch (IOException) { }
            }
        }

        public void Dispose()
        {
            cts.Cancel();
            try
            {
                using (var poke = new NamedPipeClientStream(".", pipeName, PipeDirection.InOut))
                    poke.Connect(80);
            }
            catch { }
            try { serverTask.Wait(1000); } catch { }
            cts.Dispose();
        }
    }

    private static void TestAbiVersionAndStructSizes()
    {
        NativeCore.InitializeProcessSecurity();
        Check(NativeCore.pp_abi_version() == 2u, "ABI version == 2");

        // Buffer-too-small contract from C# -> Rust
        var tiny = new byte[2];
        int stTiny = NativeCore.pp_product_version(tiny, 2, out uint needed);
        Check(stTiny == NativeCore.PP_ERR_BUFFER_TOO_SMALL && needed == 5, "ProductVersion tiny buffer reports exact length", $"st={stTiny} needed={needed}");

        int stOk = NativeCore.CallUtf8(NativeCore.pp_product_version, out string ver, 16);
        Check(stOk == NativeCore.PP_OK && ver == "1.1.1", "ProductVersion == 1.1.1", ver);

        // Verify exact C struct layouts matching include/petit_planet_core.h
        Check(Marshal.SizeOf<NativeCore.PpEngineCallbacks>() == 40, "sizeof(PpEngineCallbacks) == 40");
        // v1.1.1 multi-account branch appends int32 multi_instance_count to the config field block.
        Check(Marshal.SizeOf<NativeCore.PpConfigFields>() == 40, "sizeof(PpConfigFields) == 40");
        Check(Marshal.SizeOf<NativeCore.PpSaveInfo>() == 16, "sizeof(PpSaveInfo) == 16");
        Check(Marshal.SizeOf<NativeCore.PpMonitorInfo>() == 636, "sizeof(PpMonitorInfo) == 636");
        Check(Marshal.SizeOf<NativeCore.PpGameCandidate>() == 24, "sizeof(PpGameCandidate) == 24");
        Check(Marshal.SizeOf<NativeCore.PpModuleResult>() == 24, "sizeof(PpModuleResult) == 24");
        Check(Marshal.SizeOf<NativeCore.PpEngineSnapshot>() == 64, "sizeof(PpEngineSnapshot) == 64");
        Check(Marshal.SizeOf<NativeCore.PpHudState>() == 64, "sizeof(PpHudState) == 64");
    }

    private static void TestNullAndBadStructGuards()
    {
        var badCb = new NativeCore.PpEngineCallbacks { struct_size = 4 };
        int stBadCb = NativeCore.pp_engine_create(ref badCb, out IntPtr ptr);
        Check(stBadCb == NativeCore.PP_ERR_STRUCT_SIZE && ptr == IntPtr.Zero, "Bad PpEngineCallbacks struct_size rejected");

        // Repeated free of null pointer is a safe no-op
        NativeCore.pp_engine_destroy(IntPtr.Zero);
        NativeCore.pp_config_free(IntPtr.Zero);
        NativeCore.pp_hud_settings_free(IntPtr.Zero);
        NativeCore.pp_hud_manager_destroy(IntPtr.Zero);
        NativeCore.pp_lifetime_release_gate(IntPtr.Zero);
        Check(true, "Null handle frees are safe no-ops");

        Check(SessionCommands.TryStep("120", 1, out int stepped) && stepped == 121, "TryStep 120+1 == 121");
        Check(SessionCommands.TryStep("1000", 1, out int clamped) && clamped == 1000, "TryStep 1000+1 clamps to 1000");
        Check(!SessionCommands.TryStep("bad", 1, out _), "TryStep rejects invalid input");

        // ModuleState C# <-> Rust discriminant parity (critical for auto-attach Absent/Empty/AccessDenied handling)
        Check((uint)ModuleState.Empty == 2u && (uint)ModuleState.Absent == 3u && (uint)ModuleState.Incomplete == 5u
            && (uint)ModuleState.AccessDenied == 10u && (uint)ModuleState.CheckFailed == 13u && (uint)ModuleState.Timeout == 15u,
            "ModuleState enum discriminants match pp-core");

        // DiscoveryWindow parity with v1.0.4 & pp-core (3-tick debounce, 60-tick module timeout, Reset(false) keeps handled)
        var dw = new DiscoveryWindow();
        var cand = new GameCandidate { Pid = 777, ParentPid = 10, Created = 123456 };
        Check(dw.BeginObservation(cand) == DiscoveryWindow.Decision.Debounce, "DiscoveryWindow tick 1 debounces");
        Check(dw.BeginObservation(cand) == DiscoveryWindow.Decision.Debounce, "DiscoveryWindow tick 2 debounces");
        Check(dw.BeginObservation(cand) == DiscoveryWindow.Decision.Attach, "DiscoveryWindow tick 3 attaches");
        for (int t = 3; t < 60; t++)
        {
            if (dw.WaitForModule(cand) != DiscoveryWindow.Decision.WaitForModule) throw new InvalidOperationException("Unexpected early timeout");
            dw.BeginObservation(cand);
        }
        Check(dw.WaitForModule(cand) == DiscoveryWindow.Decision.Timeout && dw.Ignored(cand), "DiscoveryWindow times out at tick 60 and marks handled");
        dw.Reset(false);
        Check(dw.Ignored(cand), "DiscoveryWindow Reset(false) preserves handled");
        dw.Reset(true);
        Check(!dw.Ignored(cand), "DiscoveryWindow Reset(true) clears handled");

        // Multi-byte UTF-8 boundary-safe truncation in Rust FFI write_utf8_buf & DecodeUtf8 NUL handling
        var smallUtf8 = new byte[5]; // 4 usable bytes; Chinese redaction output must never split a 3-byte UTF-8 char
        smallUtf8[4] = (byte)'X'; // ensure non-zero trailing byte after NUL is ignored by DecodeUtf8
        var samplePath = NativeCore.ToUtf8Null("中文路径错误");
        int stUtf8 = NativeCore.pp_redact_paths(samplePath, smallUtf8, (uint)smallUtf8.Length, out uint reqUtf8);
        string decodedTrunc = NativeCore.DecodeUtf8(smallUtf8, reqUtf8);
        Check(stUtf8 == NativeCore.PP_ERR_BUFFER_TOO_SMALL && reqUtf8 == 18 && decodedTrunc == "中",
            "Rust FFI truncates multi-byte UTF-8 cleanly on char boundary", $"st={stUtf8} req={reqUtf8} dec='{decodedTrunc}'");

        // Multi-byte UTF-8 inside `(Win32=...)` log token must never panic across FFI
        string cleanBadWin32 = LogReader.Clean("(Win32=中文测试中文测试)");
        Check(cleanBadWin32 == "[已隐藏]", "LogReader.Clean handles multi-byte (Win32=...) without panic", cleanBadWin32);

        foreach(int size in new[]{1023,1024,1105}) {
            string expected="中文 "+new string('x',size-7);
            byte[] utf8=System.Text.Encoding.UTF8.GetBytes(expected);
            int result=NativeCore.CallUtf8((byte[] buffer,uint cap,out uint needed)=>{
                needed=(uint)utf8.Length;
                if(cap<=needed)return NativeCore.PP_ERR_BUFFER_TOO_SMALL;
                utf8.CopyTo(buffer,0);
                buffer[needed]=0;
                return NativeCore.PP_OK;
            },out string actual,1024);
            Check(result==NativeCore.PP_OK && expected==actual,$"UTF-8 bytes {size} plus NUL");
        }
        var zeroMon=new NativeCore.PpMonitorInfo[1];
        Check(NativeCore.pp_display_list_monitors(zeroMon,1,out _)==NativeCore.PP_ERR_STRUCT_SIZE,"Zero monitor size rejected");
        // Bad PpMonitorInfo struct_size rejected safely
        var badMon = new NativeCore.PpMonitorInfo[] { new NativeCore.PpMonitorInfo { struct_size = 4 } };
        int stBadMon = NativeCore.pp_display_list_monitors(badMon, 1, out _);
        Check(stBadMon == NativeCore.PP_ERR_STRUCT_SIZE, "Bad PpMonitorInfo struct_size rejected", $"st={stBadMon}");
    }

    private static void TestConfigAndDraftInterop(string root)
    {
        AppLifetime.Isolate(root);
        using (var cfg = AppConfig.LoadInteractive(null, out string warn))
        {
            Check(cfg.TargetFps == 120, "Default TargetFps == 120");
            cfg.TargetFps = 240;
            cfg.LaunchArgs = "-popupwindow";
            using (var request = cfg.Snapshot())
            {
                request.WindowMode = WindowMode.Exclusive;
                request.MonitorId = "offline-display";
                request.CustomMode = true;
                request.ChangeDesktop = true;
                request.UnlockMultiInstance = true;
                Check(DisplayManager.LaunchArguments(request) == "" &&
                    SessionCommands.BuildArguments(request, true) == "-popupwindow", "Multi ignores exclusive, custom and disconnected display");
                request.UnlockMultiInstance = false;
                bool rejected = false;
                try { SessionCommands.BuildArguments(request, false); } catch (IOException) { rejected = true; }
                Check(rejected, "Single still validates disconnected monitor");
                request.CustomMode = false;
                request.MonitorId = "";
                request.WindowMode = WindowMode.Unchanged;
                Check(SessionCommands.BuildArguments(request, false) == "-popupwindow", "Single unchanged keeps user arguments");
            }
            var sessions = new List<SessionCommands.OwnedSession> { new(null, 1), new(null, 2), new(null, 3), new(null, 4) };
            var summary = SessionCommands.Settle(sessions, s => s.Generation switch {
                1 => FpsUnlockerEngine.CloseResult.Requested,
                2 => throw new InvalidOperationException("offline"),
                3 => FpsUnlockerEngine.CloseResult.Failed,
                _ => FpsUnlockerEngine.CloseResult.Confirmed
            });
            Check(!summary.AllConfirmed && summary.Requested == 1 && summary.Pending == 2 &&
                summary.Failed == 1 && summary.Confirmed == 1, "Partial rollback continues after exception and distinguishes pending");
            var error = new FpsUnlockerEngine.EngineStateSnapshot { State = EngineState.MonitoringError };
            var exited = new FpsUnlockerEngine.EngineStateSnapshot { State = EngineState.GameExited };
            Check(!SessionCommands.HasLiveSession(error) && SessionCommands.IsOccupied(error) &&
                !SessionCommands.IsOccupied(exited), "Last failed secondary remains occupied until exit");
            Check(cfg.Save(out string err) && err == null, "AppConfig.Save commits cleanly", err);
            Check(cfg.LastSaveOutcome == AppConfig.SaveOutcome.Committed, "LastSaveOutcome == Committed");

            // Language save (including non-null openDraft SafeHandle synchronization)
            using (var draft = cfg.Snapshot())
            {
                Check(cfg.SaveLanguage(false, "ko", draft, out string langErr) && langErr == null, "SaveLanguage Main=ko with draft succeeds", langErr);
                Check(cfg.MainLanguage == "ko" && draft.MainLanguage == "ko", "MainLanguage == ko synced to both owner and draft");
            }

            // External modification -> conflict protection
            string activePath = AppLifetime.ConfigPath;
            File.WriteAllText(activePath, "TargetFps=360\r\nMainLanguage=ko\r\n", new UTF8Encoding(false));
            cfg.TargetFps = 144;
            bool savedOnConflict = cfg.Save(out string conflictErr);
            Check(!savedOnConflict && !string.IsNullOrEmpty(conflictErr), "External edit blocks overwrite");
            Check(File.ReadAllText(activePath).Contains("TargetFps=360"), "External value 360 preserved on disk");

            // PreserveDraft + MatchesExistingCopy
            bool draftOk = cfg.PreserveDraft(out string fb, out string draftPath);
            Check(draftOk && File.Exists(draftPath) && fb.Contains("另存到配置目录"), "PreserveDraft succeeds");
            Check(cfg.MatchesExistingCopy(draftPath, out string name) && !string.IsNullOrEmpty(name), "MatchesExistingCopy detects identical draft");
        }
    }

    private static void TestEngineLifecycleAndHandleDelta()
    {
        // Warm up once
        using (var warm = new FpsUnlockerEngine())
        {
            warm.TargetFps = 144;
            warm.StopMonitoring();
        }
        int before = Process.GetCurrentProcess().HandleCount;
        for (int i = 0; i < 50; i++)
        {
            using (var eng = new FpsUnlockerEngine())
            {
                eng.TargetFps = 60 + (i % 6) * 30;
                if (eng.State != EngineState.Idle) throw new InvalidOperationException("Expected Idle");
                if (!eng.StopMonitoring()) throw new InvalidOperationException("StopMonitoring failed");
            }
        }
        GC.Collect();
        GC.WaitForPendingFinalizers();
        int after = Process.GetCurrentProcess().HandleCount;
        Check(after <= before + 8, "50x C#->Rust Engine create/stop/dispose handle delta bounded", $"before={before} after={after}");

        // Display monitor enumeration via C ABI
        var mons = DisplayManager.Monitors();
        Check(mons != null && mons.Count >= 1, "DisplayManager.Monitors returns >= 1 monitor", $"count={mons?.Count}");
    }

    private static void TestHudSettingsAndPipeInterop(string root)
    {
        // Hotkey validation via Rust C ABI
        Check(HudSettings.ValidateHotkey(0x73, HudSettings.ModAlt, out _, IntPtr.Zero) != null, "HUD rejects Alt+F4");
        Check(HudSettings.ValidateHotkey(0x09, HudSettings.ModAlt, out _, IntPtr.Zero) != null, "HUD rejects Alt+Tab");
        Check(HudSettings.ValidateHotkey(0x11, 0, out _, IntPtr.Zero) != null, "HUD rejects bare Ctrl");
        Check(HudSettings.ValidateHotkey('H', 0, out _, IntPtr.Zero) != null, "HUD rejects unmodified letter H");
        Check(HudSettings.ValidateHotkey('H', HudSettings.ModCtrl, out _, IntPtr.Zero) == null, "HUD accepts Ctrl+H");
        Check(HudSettings.ValidateHotkey(0x79, 0, out _, IntPtr.Zero) == null, "HUD accepts F10");
        Check(HudSettings.ValidateHotkey(0x77, 0, out string f8Warn, IntPtr.Zero) == null && f8Warn != null, "HUD F8 gives warning");

        // HudSettings load, corrupt recovery, save, and conflict protection
        string hudPath = Path.Combine(root, "hud.ini");
        File.WriteAllText(hudPath, "HudHotkeyVk=bad\nHudHotkeyMods=2\n", new UTF8Encoding(false));
        using (var hs = HudSettings.Load(hudPath, out string loadWarn))
        {
            Check(loadWarn != null && hs.HotkeyVk == HudSettings.DefaultHotkeyVk && hs.HotkeyMods == 2, "HudSettings resets invalid vk and preserves valid mods");
            Check(hs.SaveHotkey('K', HudSettings.ModCtrl, out string ek, out string ed), "HudSettings SaveHotkey Ctrl+K succeeds", ek + ed);
            Check(hs.HotkeyVk == 'K' && hs.HotkeyMods == HudSettings.ModCtrl, "HudSettings reflects saved Ctrl+K");

            // External edit conflict
            File.WriteAllText(hudPath, "HudHotkeyVk=122\nHudHotkeyMods=0\n", new UTF8Encoding(false));
            Check(!hs.SaveHotkey('J', HudSettings.ModCtrl, out _, out _), "HudSettings rejects overwrite after external edit");
            Check(File.ReadAllText(hudPath).Contains("HudHotkeyVk=122"), "HudSettings external edit preserved");
        }

        // Real C# -> Rust -> Named Pipe -> MockPipeAgent roundtrip (server PID must match target PID)
        string prefix = "PPAbiHudTest_" + Guid.NewGuid().ToString("N").Substring(0, 8);
        uint pid = (uint)Environment.ProcessId;
        ulong created = 133900000000000001UL;
        string gameKey = pid + "/" + created;
        using (var agent = new MockPipeAgent($"{prefix}.{pid}.{created}", pid, created))
        using (var mgr = new HudSessionManager(prefix))
        {
            Thread.Sleep(80);
            bool connected = mgr.ConnectOrSyncAsync(gameKey, "", 0x79, 0, false, CancellationToken.None).GetAwaiter().GetResult();
            Check(connected && mgr.ConnectionState == HudConnectionState.Connected, "HUD manager connects via Rust named pipe",
                $"connected={connected} state={mgr.ConnectionState} err={mgr.LastErrorKey}");
            Check(mgr.LastStatus != null && mgr.LastStatus.Observed == HudVisibility.Shown, "HUD initial observed == Shown");

            bool hid = mgr.SetHiddenAsync(true, CancellationToken.None).GetAwaiter().GetResult();
            Check(hid && mgr.LastStatus.Observed == HudVisibility.Hidden, "HUD HIDE transitions to Hidden");

            bool toggled = mgr.ToggleSafeAsync(CancellationToken.None).GetAwaiter().GetResult();
            Check(toggled && mgr.LastStatus.Observed == HudVisibility.Shown, "HUD ToggleSafe restores Shown");

            bool pushed = mgr.PushHotkeyAsync('H', HudSettings.ModCtrl, CancellationToken.None).GetAwaiter().GetResult();
            Check(pushed && agent.HotkeyVk == 'H' && agent.HotkeyMods == HudSettings.ModCtrl, "HUD PushHotkey updates agent");

            // DetachLocal must NEVER send SHOW
            int cmdCountBeforeDetach = agent.Commands.Count;
            mgr.DetachLocal();
            Check(mgr.ConnectionState == HudConnectionState.Disconnected && agent.Commands.Count == cmdCountBeforeDetach,
                "HUD DetachLocal never sends SHOW to game");

            // Session PID mismatch in payload rejected
            agent.OverrideReplyPid = 9999;
            bool badConnect = mgr.ConnectOrSyncAsync(gameKey, "", 0x79, 0, false, CancellationToken.None).GetAwaiter().GetResult();
            Check(!badConnect && mgr.ConnectionState == HudConnectionState.Error, "HUD rejects mismatched session_pid");
        }

        // Defense-in-depth (R1-D10): pipe hosted by a process whose kernel PID != target PID MUST be rejected before writing!
        uint spoofedPid = pid == 4242 ? 4243u : 4242u;
        string spoofedKey = spoofedPid + "/" + created;
        using (var spoofAgent = new MockPipeAgent($"{prefix}.{spoofedPid}.{created}", spoofedPid, created))
        using (var spoofMgr = new HudSessionManager(prefix))
        {
            Thread.Sleep(80);
            bool spoofedConnect = spoofMgr.ConnectOrSyncAsync(spoofedKey, "", 0x79, 0, false, CancellationToken.None).GetAwaiter().GetResult();
            Check(!spoofedConnect && spoofMgr.ConnectionState == HudConnectionState.Error && spoofAgent.Commands.Count == 0,
                "HUD rejects spoofed pipe server PID before transmitting any bytes",
                $"connected={spoofedConnect} state={spoofMgr.ConnectionState} cmds={spoofAgent.Commands.Count}");
        }
    }

    private static void TestRustSourceHygieneAndLiteIsolation()
    {
        string repoRoot = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", ".."));
        string agentRs = Path.Combine(repoRoot, "crates", "pp-hud-agent", "src", "lib.rs");
        string liteToml = Path.Combine(repoRoot, "crates", "pp-lite", "Cargo.toml");
        string liteDir = Path.Combine(repoRoot, "crates", "pp-lite", "src");

        Check(File.Exists(agentRs), "Rust HudAgent source exists");
        string agentSrc = File.ReadAllText(agentRs);
        Check(!agentSrc.Contains("CreateFileA") && !agentSrc.Contains("CreateFileW") && !agentSrc.Contains("fopen("),
            "HudAgent has zero disk write APIs");
        Check(!agentSrc.Contains("C:\\") && !agentSrc.Contains("D:\\") && !agentSrc.Contains("Users\\") && !agentSrc.Contains("AppData"),
            "HudAgent has zero hardcoded local paths");
        Check(!Regex.IsMatch(agentSrc, @"\b[1-9]\d{7,9}\b"), "HudAgent has zero 8-10 digit numeric UIDs");

        string tomlText = File.ReadAllText(liteToml);
        Check(!tomlText.Contains("\"hud\"") && !tomlText.Contains("pp-hud-agent"), "Lite Cargo.toml never enables hud feature");
        bool liteMentionsHud = false;
        foreach (string rs in Directory.GetFiles(liteDir, "*.rs"))
        {
            string txt = File.ReadAllText(rs);
            if (txt.Contains("PetitPlanetHudAgent") || txt.Contains("hud_client") || txt.Contains("hud_store"))
                liteMentionsHud = true;
        }
        Check(!liteMentionsHud, "Lite source contains zero HUD agent/client references");
    }

    private static int Main()
    {
        string root = Path.Combine(Path.GetTempPath(), "pp-abi-it-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            TestAbiVersionAndStructSizes();
            TestNullAndBadStructGuards();
            foreach (int n in new[] {1023,1024,1105}) {
                string dir = @"\\?\" + root + @"\中文 路径\";
                const string tail = @"\PetitPlanet.exe";
                while (n - Encoding.UTF8.GetByteCount(dir + tail) > 200) dir += new string('测',48) + @"\";
                dir += new string('a', n - Encoding.UTF8.GetByteCount(dir + tail));
                Directory.CreateDirectory(dir);
                string file = dir + tail;
                File.WriteAllBytes(file, Array.Empty<byte>());
                Check(FpsUnlockerEngine.ValidateGameExecutablePath(file, out string actual, out string e) &&
                      actual == file && Encoding.UTF8.GetByteCount(actual)==n, "Real long path " + n, e);
                File.Delete(file);
                Check(!FpsUnlockerEngine.ValidateGameExecutablePath(file, out _, out e) && e.Contains("不存在"),
                      "Real missing path " + n, e);
            }
            TestConfigAndDraftInterop(root);
            TestEngineLifecycleAndHandleDelta();
            TestHudSettingsAndPipeInterop(root);
            TestRustSourceHygieneAndLiteIsolation();
        }
        catch (Exception ex)
        {
            failed++;
            Console.WriteLine("UNHANDLED EXCEPTION: " + ex);
        }
        finally
        {
            try { if (Directory.Exists(root)) Directory.Delete(root, true); } catch { }
        }
        Console.WriteLine($"SUMMARY: passed={passed} failed={failed}");
        return failed == 0 ? 0 : 1;
    }
}
