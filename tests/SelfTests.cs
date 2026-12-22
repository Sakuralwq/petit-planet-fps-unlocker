using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;

namespace PetitPlanetFpsUnlocker.Tests
{
    internal static partial class SelfTests
    {
        private static int _passed;
        private static int _failed;

        [STAThread]
        private static int Main(string[] args)
        {
            AppContext.SetSwitch("Switch.System.IO.UseLegacyPathHandling", false);
            AppContext.SetSwitch("Switch.System.IO.BlockLongPaths", false);
            if (args.Length == 2 && args[0] == "--fps-probe")
                return RunFpsProbe(args[1], false);
            if (args.Length == 2 && args[0] == "--other-module-probe")
                return RunFpsProbe(args[1], true);
            if (args.Length == 4 && args[0] == "--module-probe")
                return RunModuleProbe(args);
            Console.WriteLine("=== PetitPlanetFpsUnlocker Automated Self-Tests ===");
            Console.WriteLine("Scope: Offline PE parsing, signature uniqueness, memory bounds, FPS clamping,");
            Console.WriteLine("       process/thread lifecycle, session isolation, config I/O, and launch args.");
            Console.WriteLine("Note : Runtime writes use only synthetic test children. The official game is never launched or modified.");
            Console.WriteLine();

            string testLogDir = Path.Combine(Path.GetTempPath(), "pp_fps_diag_" + Guid.NewGuid().ToString("N"));
            AppLifetime.Isolate(testLogDir);

            try
            {
                RunTest("[104] Cancel before and after launch handoff", TestLaunchCancellation);
                RunTest("[103] ImportShared", TestImportShared);
                RunTest("[103] ConflictShared", TestConflictShared);
                RunTest("[103] SharedRevision", TestSharedRevision);
                RunTest("[103] SharedRecovery", TestSharedRecovery);
                RunTest("[103] SharedSessions", TestSharedSessions);
                RunTest("[103] SharedOptions", TestSharedOptions);
                RunTest("[v5 Unit] Unions, negative origins, mixed displays, gaps and overflow", TestRegions);
                RunTest("[v5 Windows] Real window events, no focus, fallback and geometry", TestWindows);
                RunTest("[v5 Windows] Multiple renderers, recreation and missing HWND", TestRenderers);
                RunTest("[v5 Integration] Visibility wake, denial and stale hooks", TestVisibilityDenial);
                RunTest("[v5 Integration] Validation and late discovery barriers", TestLateRequests);
                RunTest("[v5] Optional priority capability isolation and restoration", TestCapabilities);
                RunTest("[v5] Request barrier, cancellation and live target", TestRequest);
                RunTest("[v5] End invalid wait, deny new launch and no synthetic exit", TestAbandon);
                RunTest("[v4] Complete PSAPI enumeration and native error propagation", TestEnumeration);
                RunTest("[v4] Toolhelp completion and failed traversal", TestSnapshot);
                RunTest("[v4] Issue 1 at 85 seconds, deny and scene reset", TestLateModuleFaults);
                RunTest("[v4] Retry recovery, exhaustion, deadline, cancel and exit", TestModuleRetry);
                RunTest("[v4] Startup access denial and state cleanup", TestStartupDenied);
                RunTest("[v4] Cross-region coverage and image protection", TestImageRegions);
                RunTest("[v4 Win32] Same DLL as image view and loader module", TestLoaderView);
                RunTest("[v4 Win32] Journal deletion failure and PID reuse", TestRecoveryIdentity);
                RunTest("[v4] Loaded code recheck and post-verification short read", TestImageSampling);
                RunTest("[v4] Preserve external window and priority changes", TestExternalChanges);
                RunTest("[v4] Slow install scan, cancellation, duplicate prevention and close", TestSlowUi);
                RunTest("[v4] Rejected automatic candidate stays suppressed", TestAutoSuppression);
                // Existing 17 baseline tests
                RunTest("FPS range validation & clamping", TestFpsBounds);
                RunTest("FindUniquePattern bounds & duplicate detection", TestFindUniquePattern);
                RunTest("PE valid unique signature in .data with init -1", TestPeValid);
                RunTest("PE missing signature rejected", TestPeMissingSignature);
                RunTest("PE duplicate signature rejected", TestPeDuplicateSignature);
                RunTest("PE candidate RVA outside .data rejected", TestPeRvaOutsideData);
                RunTest("PE missing .data section rejected", TestPeMissingDataSection);
                RunTest("PE candidate RVA in uninitialized BSS rejected", TestPeRvaInBss);
                RunTest("PE non-(-1) initial value rejected", TestPeInvalidInitialValue);
                RunTest("PE negative/overflowing displacement rejected", TestPeOverflowingDisp);
                RunTest("PE truncated or invalid header rejected", TestPeInvalidHeader);
                RunTest("Failed scan/start does not leak stale RVA or initialized state", TestNoStaleStateOnFailure);
                RunTest("TryComputeTargetAddress strict bounds & overflow checks", TestComputeTargetAddress);
                RunTest("AppConfig missing file defaults", TestConfigMissingFile);
                RunTest("AppConfig round-trip with Chinese, spaces, and special chars", TestConfigRoundTripSpecialChars);
                RunTest("AppConfig corrupted/out-of-range recovery preserves valid fields", TestConfigCorruptedRecovery);
                RunTest("AppConfig newline sanitization and illegal path rejection", TestConfigSanitization);

                // New 26 tests (Tests 1-12: PE Parsing)
                RunTest("[New 01] PE32 (0x010B) rejected", TestPe32Rejected);
                RunTest("[New 02] Non-AMD64 Machine (x86/ARM64) rejected", TestPeNonAmd64MachineRejected);
                RunTest("[New 03] Invalid Optional Header Magic rejected", TestPeInvalidOptionalMagicRejected);
                RunTest("[New 04] Duplicate .text section rejected", TestPeDuplicateTextSectionRejected);
                RunTest("[New 05] Duplicate .data section rejected", TestPeDuplicateDataSectionRejected);
                RunTest("[New 06] Abnormal section count (0, 97, 0xFFFF) rejected", TestPeAbnormalSectionCountRejected);
                RunTest("[New 07] Out-of-bounds Section Table rejected", TestPeOutOfBoundsSectionTableRejected);
                RunTest("[New 08] .data virtual range & overlapping .text/.data bounds rejected", TestPeDataVirtualRangeExceedsImageRejected);
                RunTest("[New 09] Signature at exact end of .text accepted, 1 byte past rejected", TestPeSignatureAtTextEndBoundary);
                RunTest("[New 10] .data target flush against EOF accepted, 1 byte shorter rejected", TestPeDataFlushAgainstEofBoundary);
                RunTest("[New 11] Negative/overflow RVA rejected", TestPeNegativeAndOverflowRvaRejected);
                RunTest("[New 12] Random malformed PE inputs cause no unhandled exceptions", TestPeRandomMalformedFuzz);

                // New 26 tests (Tests 13-18: Process & Thread Lifecycle)
                RunTest("[New 13] Abnormal worker exit does not fire GameExited", TestLifecycleAbnormalWorkerExitNoGameExited);
                RunTest("[New 14] User stop (StopMonitoring) does not fire GameExited", TestLifecycleUserStopNoGameExited);
                RunTest("[New 15] Confirmed process exit fires GameExited & PID+StartTimeUtc check", TestLifecycleConfirmedProcessExit);
                RunTest("[New 16] Rapid Stop -> Start restart (5 cycles) succeeds cleanly", TestLifecycleRapidStopStartCycles);
                RunTest("[New 17] Old session callbacks cannot modify new session state", TestLifecycleOldSessionCannotMutateNewSession);
                RunTest("[New 18] Resources are not prematurely freed on Join timeout", TestLifecycleResourcesNotFreedOnJoinTimeout);

                // New 26 tests (Tests 19-26: Config & Launch)
                RunTest("[New 19] AppConfig File.Replace success path", TestConfigFileReplaceSuccess);
                RunTest("[New 20] AppConfig File.Replace failure path & cleanup", TestConfigFileReplaceFailure);
                RunTest("[New 21] AppConfig original config preserved 100% on save failure", TestConfigOriginalPreservedOnFailure);
                RunTest("[New 22] AppConfig migration & read-only fallback handling", TestConfigMigrationAndReadOnlyFallback);
                RunTest("[New 23] Invalid, relative, device, and UNC target paths rejected", TestLaunchInvalidAndUncPathsRejected);
                RunTest("[New 24] Chinese paths & spaces handled cleanly", TestLaunchChinesePathsAndSpaces);
                RunTest("[New 25] Launch argument quotes & trailing backslashes handled", TestLaunchArgsQuotesAndBackslashes);
                RunTest("[New 26] CR/LF and NUL injection in launch arguments rejected", TestLaunchArgsCrLfNulInjectionRejected);

                // Round 3 Security Hardening Tests (clearly tagged: [Win32 API] vs [Mock/Unit])
                RunTest("[R3-01 Win32 API] WinTrust constants & x64 struct layout self-test", TestR3WinTrustConstantsAndLayout);
                RunTest("[R3-02 Win32 API] Real WinVerifyTrust on unsigned, valid signed, and tampered PE", TestR3RealWinVerifyTrustUnsignedSignedTampered);
                RunTest("[R3-03 Win32 API] Real WaitForSingleObject, GetProcessTimes & PID+StartTimeUtc check", TestR3RealWaitAndGetProcessTimes);
                RunTest("[R3-04 Mock/Unit] Authenticode classification matrix (9 states & fail-closed)", TestR3AuthenticodeClassificationMatrix);
                RunTest("[R3-05 Mock/Unit] Dual EXE+DLL Authenticode policy & zero CreateProcess on rejection", TestR3DualExeDllAuthenticodePolicy);
                RunTest("[R3-06 Mock/Unit] WAIT_FAILED stops writes, never fires GameExited, cleans handles", TestR3WaitFailedNoGameExited);
                RunTest("[R3-07 Mock/Unit] GetProcessTimes failure refuses memory I/O & never degrades to PID-only", TestR3StartTimeNullRefusesMemoryIoAndNoPidDowngrade);
                RunTest("[R3-08 Mock/Unit] Running-check fail, runtime SizeOfImage mismatch, old-session race & redaction", TestR3SupplementHardeningChecks);
                RunTest("[R3-09 Mock/Unit] AppConfig backup & restore failure preserves .bak and reports path", TestR3ConfigBackupRestoreSafety);

                // Round 4 Pre-Release Targeted Patch Tests (clearly tagged: [Win32 API] vs [Mock/Unit])
                RunTest("[R4-01 Mock/Unit] WinVerifyTrust 4-level priority & unsigned/LastError classification", TestR4WinVerifyTrustPriorityAndUnsignedClassification);
                RunTest("[R4-02 Win32 API] Real WinVerifyTrust clears LastError(0) before each native call", TestR4RealWinVerifyTrustClearsLastErrorBeforeCall);
                RunTest("[R4-03 Mock/Unit] Launch verification order: Authenticode strictly before PE & FileVersionInfo", TestR4VerificationOrderAuthenticodeBeforePeAndFvi);
                RunTest("[R4-04 Mock/Unit] AppConfig user-facing error & backup path redaction", TestR4AppConfigUserFacingPathRedaction);
                RunTest("[Windows integration] Protected CreateProcessW and DLL mapping", () => TestProtectedLoader(false));
                RunTest("[Windows integration] Long path CreateProcessW and DLL mapping", () => TestProtectedLoader(true));
                RunTest("[Windows integration] Protected scan, write and independent readback", TestLiveFps);
                RunTest("[Windows integration] Adopt independent child, reject reuse and detach", TestAttachment);
                RunTest("[Windows integration] Different mapping stops before FPS update", TestOtherMapping);
                if (Environment.GetEnvironmentVariable("PP_SKIP_HOST_REGISTRY") == "1")
                    Console.WriteLine("SKIP host registry views");
                else RunTest("[Windows API] Four read-only registry views", TestRegistryViews);
                RunTest("[Filesystem] Missing, stale and malformed registry candidates", TestRegistryCandidates);
                RunTest("[Windows API] Read-only display enumeration and requests", TestDisplayChoices);
                RunTest("[Windows integration] Controlled window, journal and priority", TestWindowRecovery);
                RunTest("[Windows integration] Restore window while minimized", TestMinimizedRestore);
                RunTest("[UI] Options round trip and invalid recovery", TestOptions);
                RunTest("[UI] Main form FPS bounds and presets", TestMainControls);
                RunTest("[Unit] Automatic adoption debounce, stop, timeout and PID reuse", TestDiscoveryWindow);
                RunTest("[Unit] Visibility, background and limits", TestFocus);
                RunTest("[Mock] Exit requests close after resource cleanup", TestCloseOnExit);
                RunTest("[Mock] Failed readback prevents further writes", TestBadReadback);
                RunTest("[Config] Legacy migration, unknown FPS and boundaries", TestLegacyOptions);
                RunTest("[Windows API] WinTrust handle through close and concurrent Dispose", TestWinTrustHandleLifetime);
                RunTest("[Windows API] EXE alias remains too long", TestUnusableAlias);
                RunTest("[Filesystem + unit] Invalid path edit preserves saved selection", TestInvalidEdit);
                RunTest("[Filesystem + mock process] Confirmation binds both files and expires", TestConfirmationReplacement);
                RunTest("[Filesystem + mock process] Launch rescans same-size same-time DLL", TestFreshLaunchScan);
                RunTest("[Windows API] Signer and share denial after verification", TestSignedOpenFiles);
                RunTest("[Filesystem + unit] Local target paths and stale selection", TestGamePathSelection);
                RunTest("[Mock + file identity] Duplicate check precedes trust", TestDuplicateBeforeTrust);
                RunTest("[Mock] Retry attaches only to original process", TestRetryMonitoring);
                RunTest("[Mock concurrency] Tracked wait excludes disposal", TestTrackedWaitLifetime);
                RunTest("[Unit] Error redaction preserves Win32 text", TestRedactionDiagnosticSuffix);
                RunTest("[R2] ImportReceipt", TestR2ImportReceipt);
                RunTest("[R2] InterruptedStage", TestR2InterruptedStage);
                RunTest("[R2] ConflictChoice", TestR2ConflictChoice);
                RunTest("[R2] StrictInput", TestR2StrictInput);
                RunTest("[R2] Projection", TestR2Projection);
                RunTest("[R2] Drain", TestR2Drain);
                RunTest("[R2] CancelledScan", TestR2CancelledScan);
                RunTest("[R2] LiteCloseState", TestR2LiteCloseState);
                RunTest("[R2] OptionsInvalid", TestR2OptionsInvalid);
                RunTest("[R2] AsyncStop", TestR2AsyncStop);
                RunTest("[R2] ConflictRace", TestR2ConflictRace);
                RunTest("[R3] DisplacedEdit", TestR3DisplacedEdit);
                RunTest("[R3] InterruptedSave", TestR3InterruptedSave);
                RunTest("[R3] StaleLimit", TestR3StaleLimit);
                RunTest("[R3] Detached", TestR3Detached);
                RunTest("[R3] Rejected", TestR3Rejected);
                RunTest("[R3] MissingInstall", TestR3MissingInstall);
                RunTest("[R2-P1-03] RecoveryWarningPreserved", TestP103RecoveryWarningPreserved);
                RunTest("[R2-P2-06] LiteCancelClose", TestP206LiteCancelClose);
            }
            finally
            {
                DiagLogger.SetLogFilePathForTesting(null);
                TryDeleteDirectory(testLogDir);
            }

            Console.WriteLine();
            Console.WriteLine(string.Format("Results: {0} passed, {1} failed.", _passed, _failed));
            return _failed == 0 ? 0 : 1;
        }

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
        private static extern IntPtr LoadLibraryW(string path);

        [DllImport("kernel32.dll")]
        private static extern bool FreeLibrary(IntPtr module);

        // A data-only, no-entry-point x64 DLL. Its synthetic signature is never executed.
        private static byte[] BuildLoadableFixture()
        {
            byte[] pe = BuildSyntheticPe(true, 1, 0x2010, 0x400, 0x400, -1, 0, false);
            const int opt = 0x98;
            WriteUInt16(pe, opt - 2, 0x2022);
            WriteUInt32(pe, opt + 28, 3);
            WriteUInt32(pe, opt + 32, 4096);
            WriteUInt32(pe, opt + 36, 512);
            WriteUInt16(pe, opt + 40, 6);
            WriteUInt16(pe, opt + 48, 6);
            WriteUInt32(pe, opt + 56, 0x3000);
            WriteUInt16(pe, opt + 68, 3);
            WriteUInt32(pe, opt + 108, 16);
            WriteUInt32(pe, opt + 240 + 36, 0x60000020);
            WriteUInt32(pe, opt + 240 + 76, 0xc0000040);
            return pe;
        }

        // The x64 entry stub is built alongside the tests by Framework ilasm.
        internal static void PrepareProbe(string path)
        {
            string host = Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"Fixture.exe");
            File.Copy(host, path);
            File.Copy(typeof(SelfTests).Assembly.Location, Path.Combine(Path.GetDirectoryName(path), "PetitPlanetFpsUnlocker.Tests.exe"));
        }

        private static string ProbeArgs(params string[] args)
        {
            return string.Join(" ", args.Select(a => "\"" + a + "\""));
        }

        internal static int RunFpsProbe(string key, bool differentModule)
        {
            string root = AppDomain.CurrentDomain.BaseDirectory;
            string dll = Path.Combine(differentModule ? Path.Combine(root, "other") : root, "UnityPlayer.dll");
            IntPtr module = LoadLibraryW(dll);
            if (module == IntPtr.Zero) return 2;
            try
            {
                using (var stop = EventWaitHandle.OpenExisting(key + "_stop"))
                {
                    int last = int.MinValue;
                    var timer = Stopwatch.StartNew();
                    do
                    {
                        // Independent fixture layout, never supplied to the engine.
                        int value = Marshal.ReadInt32(module, 0x2010);
                        if (last != value)
                        {
                            using (var observed = EventWaitHandle.OpenExisting(key + "_" + value)) observed.Set();
                            last = value;
                        }
                        if (stop.WaitOne(10)) return 0;
                    } while (timer.ElapsedMilliseconds < 20000);
                }
                return 3;
            }
            finally { FreeLibrary(module); }
        }

        private static void TestLiveFps()
        {
            string key = "pp_fps_" + Guid.NewGuid().ToString("N");
            string dir = Path.Combine(Path.GetTempPath(), key);
            Directory.CreateDirectory(dir);
            string path = Path.Combine(dir, "PetitPlanet.exe");
            string args = ProbeArgs("--fps-probe",key);
            try
            {
                PrepareProbe(path);
                File.WriteAllBytes(Path.Combine(dir, "UnityPlayer.dll"), BuildLoadableFixture());
                using (var initial = new EventWaitHandle(false, EventResetMode.ManualReset, key + "_-1"))
                using (var first = new EventWaitHandle(false, EventResetMode.ManualReset, key + "_120"))
                using (var second = new EventWaitHandle(false, EventResetMode.ManualReset, key + "_240"))
                using (var minimum = new EventWaitHandle(false, EventResetMode.ManualReset, key + "_1"))
                using (var maximum = new EventWaitHandle(false, EventResetMode.ManualReset, key + "_1000"))
                using (var stop = new EventWaitHandle(false, EventResetMode.ManualReset, key + "_stop"))
                using (var form = new MainForm(new AppConfig { GamePath = "", LaunchArgs = "", AutoClose = true, MinimizeToTrayOnClose = true }))
                {
                    var engine = form.Engine;
                    bool closedAfterCleanup = false;
                    form.FormClosed += delegate
                    {
                        closedAfterCleanup = engine.State == EngineState.GameExited && !engine.IsRunning &&
                            engine.ActivePid == 0 && engine.EffectiveFps == 0 && engine.CloseAfterExit;
                    };
                    Assert(form.Handle != IntPtr.Zero, "Create hidden UI handle for genuine BeginInvoke delivery");
                    engine.StatusChanged += (message, failed) => Console.WriteLine("Probe worker: " + message);
                    string error;
                    bool confirm;
                    Assert(!engine.StartGameAndUnlock(path, args, false, out confirm, out error) && confirm,
                        "Unsigned fixture must require confirmation: " + error);
                    Assert(engine.StartGameAndUnlock(path, args, true, out confirm, out error), "Launch fixture: " + error);
                    try
                    {
                        Assert(first.WaitOne(5000) && engine.State == EngineState.Monitoring, "Child must observe 120 FPS");
                        engine.TargetFps = 240;
                        Assert(second.WaitOne(3000), "Child must observe updated 240 FPS");
                        engine.TargetFps = 1;
                        Assert(minimum.WaitOne(3000), "Child must observe 1 FPS");
                        engine.TargetFps = 1000;
                        Assert(maximum.WaitOne(3000) && WaitUntil(() => engine.EffectiveFps == 1000, 1000), "Child and parent read back 1000 FPS");
                    }
                    finally
                    {
                        stop.Set();
                        WaitUntil(() => engine.State == EngineState.GameExited || engine.CheckTrackedProcessExited(), 3000);
                    }
                    Assert(WaitUntil(() => engine.State == EngineState.GameExited && !engine.IsRunning, 3000), "Stop on exit");
                    Assert(WaitUntil(delegate
                    {
                        System.Windows.Forms.Application.DoEvents();
                        return form.IsDisposed;
                    }, 3000) && closedAfterCleanup, "Confirmed exit closes the form despite minimize-to-tray preference");
                }
            }
            finally { TryDeleteDirectory(dir); }
        }

        private static void TestOtherMapping()
        {
            string key = "pp_other_" + Guid.NewGuid().ToString("N");
            string dir = Path.Combine(Path.GetTempPath(), key);
            string other = Path.Combine(dir, "other");
            Directory.CreateDirectory(other);
            try
            {
                string exe = Path.Combine(dir, "PetitPlanet.exe");
                PrepareProbe(exe);
                File.WriteAllBytes(Path.Combine(dir, "UnityPlayer.dll"), BuildLoadableFixture());
                File.Copy(Path.Combine(dir, "UnityPlayer.dll"), Path.Combine(other, "UnityPlayer.dll"));
                using (var ready = new EventWaitHandle(false, EventResetMode.ManualReset, key + "_-1"))
                using (var changed = new EventWaitHandle(false, EventResetMode.ManualReset, key + "_120"))
                using (var stop = new EventWaitHandle(false, EventResetMode.ManualReset, key + "_stop"))
                using (var engine = new FpsUnlockerEngine())
                {
                    string error, args = ProbeArgs("--other-module-probe",key);
                    bool prompt;
                    Assert(!engine.StartGameAndUnlock(exe, args, false, out prompt, out error) && prompt, "Prompt for test pair");
                    Assert(engine.StartGameAndUnlock(exe, args, true, out prompt, out error), "Launch other mapping: " + error);
                    try
                    {
                        Assert(ready.WaitOne(5000) && WaitUntil(() => engine.CanRetryMonitoring, 4000), "Stop at module mismatch");
                        Assert(!changed.WaitOne(100) && engine.EffectiveFps == 0, "Child still reports original value");
                    }
                    finally { stop.Set(); }
                    Assert(WaitUntil(() => engine.CheckTrackedProcessExited(), 3000), "Release tracked fixture");
                }
            }
            finally { TryDeleteDirectory(dir); }
        }

        private static void TestAttachment()
        {
            string key = "pp_attach_" + Guid.NewGuid().ToString("N");
            string dir = Path.Combine(Path.GetTempPath(), key);
            Directory.CreateDirectory(dir);
            try
            {
                string path = Path.Combine(dir, "PetitPlanet.exe");
                PrepareProbe(path);
                File.WriteAllBytes(Path.Combine(dir, "UnityPlayer.dll"), BuildLoadableFixture());
                using (var ready = new EventWaitHandle(false, EventResetMode.ManualReset, key + "_-1"))
                using (var written = new EventWaitHandle(false, EventResetMode.ManualReset, key + "_120"))
                using (var reduced = new EventWaitHandle(false, EventResetMode.ManualReset, key + "_30"))
                using (var stop = new EventWaitHandle(false, EventResetMode.ManualReset, key + "_stop"))
                using (var child = Process.Start(new ProcessStartInfo(path, ProbeArgs("--window-probe",key))
                    { UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = dir }))
                using (var engine = new FpsUnlockerEngine())
                {
                    try
                    {
                        Assert(ready.WaitOne(5000), "Independent fixture initialized");
                        var game = new GameCandidate { Pid = (uint)child.Id, Created = child.StartTime.ToFileTimeUtc() };
                        string prompt, error;
                        string discoveryError;
                        var detected = GameDiscovery.FindSingle(out discoveryError);
                        Assert(detected != null && detected.Key == game.Key && GameDiscovery.InspectModule(detected).State == ModuleState.Found,
                            "Discover the independent fixture by PID and time: " + discoveryError);
                        Assert(!engine.Attach(detected, path, true, null, out prompt, out error) && prompt == null &&
                            !child.HasExited && !written.WaitOne(0), "Untrusted parent cannot auto-attach the fixture");
                        using (var secondReady = new EventWaitHandle(false, EventResetMode.ManualReset, key + "b_-1"))
                        using (var secondStop = new EventWaitHandle(false, EventResetMode.ManualReset, key + "b_stop"))
                        using (var another = Process.Start(new ProcessStartInfo(path, ProbeArgs("--fps-probe",key + "b"))
                            { UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = dir }))
                        {
                            Assert(secondReady.WaitOne(5000) && GameDiscovery.FindSingle(out discoveryError) == null && discoveryError != null,
                                "Multiple same-name processes must be rejected");
                            secondStop.Set();
                            Assert(another.WaitForExit(5000) && !child.HasExited, "Independent fixture shutdown");
                        }
                        game.Created++;
                        Assert(!engine.Attach(game, path, false, null, out prompt, out error) && prompt == null,
                            "Creation-time mismatch must stop before verification");
                        game.Created--;
                        Assert(!engine.Attach(game, path, false, null, out prompt, out error) && prompt != null,
                            "Manual attachment must verify both unsigned fixtures: " + error);
                        engine.Options = new AppConfig { ReduceBackground = true, BackgroundFps = 30 };
                        Assert(engine.Attach(game, path, false, prompt, out prompt, out error), "Attach: " + error);
                        Assert(written.WaitOne(3000) && engine.IsAttached && engine.ActivePid == game.Pid, "Attached child observed 120");
                        Assert(!reduced.WaitOne(200), "Visible independent window is not reduced");
                        Assert(ShowWindowAsync(DisplayManager.GameWindow(game.Pid,game.Created),6),"Minimize controlled game");
                        Assert(reduced.WaitOne(4000) && engine.TargetFps == 120, "Background fixture receives 30 without changing configured FPS");
                        Assert(!engine.Attach(game, path, false, null, out prompt, out error), "No duplicate adoption");
                        AssertEqual(game.Key, engine.ActiveGameKey, "Stop identity uses PID and exact creation time");
                        Assert(engine.StopMonitoring() && !child.HasExited, "Detach leaves independent game running");
                        AssertEqual(EngineState.UserStopped, engine.State, "Attached session cleaned up");
                        // Simulate a lost owner with a journal for the still-running fixture.
                        var abandoned = new DisplayManager(Path.Combine(dir, "interrupted.dat"));
                        abandoned.Apply(new AppConfig(), game.Pid, game.Created, child.Handle, IntPtr.Zero, true);
                        Assert(abandoned.Recover().Contains("保留"), "Live game defers crash recovery");
                    }
                    finally
                    {
                        stop.Set();
                        Assert(child.WaitForExit(5000) && child.ExitCode == 0, "Fixture exits on its own signal");
                    }
                    string interrupted = Path.Combine(dir, "interrupted.dat");
                    Assert(new DisplayManager(interrupted).Recover().Contains("已清理") && !File.Exists(interrupted),
                        "Recover interrupted session after confirmed child exit");
                }
            }
            finally { TryDeleteDirectory(dir); }
        }

        private static void TestRegistryCandidates()
        {
            string dir = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
            string other = Path.Combine(dir, "other");
            Directory.CreateDirectory(other);
            try
            {
                var paths = new List<string>();
                string exe = Path.Combine(dir, "PetitPlanet.exe");
                foreach (string value in new[] { null, "", dir, "bad\0path", "relative", other })
                    GameDiscovery.AddPath(paths, value);
                File.WriteAllText(exe, "invalid");
                File.WriteAllText(Path.Combine(other, "UnityPlayer.dll"), "other");
                GameDiscovery.AddPath(paths, exe);
                AssertEqual(0, paths.Count, "Missing or mismatched pairs cannot be offered");
                string wrong = Path.Combine(dir, "Other.exe");
                File.WriteAllText(wrong, "other");
                File.WriteAllText(Path.Combine(dir, "UnityPlayer.dll"), "invalid");
                GameDiscovery.AddPath(paths, wrong);
                AssertEqual(0, paths.Count, "Reject wrong EXE name");
                GameDiscovery.AddPath(paths, "\"" + dir + "\"");
                AssertEqual(1, paths.Count, "Candidate still requires signed-file validation");
                LaunchFiles pair = null;
                try
                {
                    string selected, parent, version, error;
                    bool known, prompt;
                    uint rva, size;
                    Assert(!FpsUnlockerEngine.ValidateProtectedTarget(paths[0], null, out pair, out selected,
                        out parent, out rva, out size, out version, out known, out prompt, out error),
                        "Invalid files must never be automatically accepted");
                }
                finally { if (pair != null) pair.Dispose(); }
                File.Delete(exe);
                GameDiscovery.AddPath(paths, dir);
                AssertEqual(1, paths.Count, "Stale record adds no new selection");
            }
            finally { TryDeleteDirectory(dir); }
        }

        private static void TestRegistryViews()
        {
            foreach (Microsoft.Win32.RegistryHive hive in new[] { Microsoft.Win32.RegistryHive.CurrentUser, Microsoft.Win32.RegistryHive.LocalMachine })
            foreach (Microsoft.Win32.RegistryView view in new[] { Microsoft.Win32.RegistryView.Registry32, Microsoft.Win32.RegistryView.Registry64 })
            using (var root = Microsoft.Win32.RegistryKey.OpenBaseKey(hive, view))
            {
                int count = 0;
                foreach (string path in GameDiscovery.InstallPaths(root))
                {
                    string canonical, error;
                    Assert(FpsUnlockerEngine.ValidateGameExecutablePath(path, out canonical, out error), "Valid registry candidate");
                    count++;
                }
                Console.WriteLine("Registry {0} {1}: {2} candidate(s)", hive, view, count);
            }
            string detected = GameDiscovery.FindInstallation();
            Console.WriteLine("Read-only verified installation: " + (detected != null));
            if (detected != null)
                Assert(File.Exists(Path.Combine(Path.GetDirectoryName(detected), "UnityPlayer.dll")), "DLL must exist");
        }

        private static void TestDisplayChoices()
        {
            var primary = DisplayManager.Find("");
            Assert(primary != null && primary.Screen.Primary, "Identify current primary display");
            Assert(DisplayManager.Modes(primary).Count > 0, "Enumerate supported display modes");
            var supported = DisplayManager.Modes(primary)[0];
            Assert(DisplayManager.TestMode(primary, supported).Same(supported), "Windows accepts CDS_TEST for an enumerated mode");
            Assert(DisplayManager.Find(primary.Id).Current.Same(primary.Current), "CDS_TEST leaves desktop unchanged");
            var work = new System.Drawing.Rectangle(-1920, -100, 1920, 1040);
            AssertEqual(work, DisplayManager.Fit(work, 4000, 5000), "Fit to negative-coordinate work area");
            Assert(DisplayManager.Find("missing-" + Guid.NewGuid()) == null, "Do not silently switch monitors");
            var config = new AppConfig { WindowMode = WindowMode.Exclusive, MonitorId = primary.Id };
            string args = DisplayManager.LaunchArguments(config);
            Assert(args.Contains("-window-mode exclusive") && args.Contains("-screen-fullscreen 1"), "Native exclusive request");
            config.CustomMode = true;
            config.Refresh = 1973;
            bool rejected = false;
            try { DisplayManager.LaunchArguments(config); }
            catch (IOException) { rejected = true; }
            Assert(rejected, "Unsupported mode must fail before launch");
        }

        private static void TestMinimizedRestore()
        {
            string journal = Path.Combine(Path.GetTempPath(), Guid.NewGuid() + ".dat");
            using (var owner = Process.GetCurrentProcess())
            using (var form = new System.Windows.Forms.Form { ShowInTaskbar = false, Opacity = 0, Text = "Minimized restore" })
            {
                form.Show();
                System.Windows.Forms.Application.DoEvents();
                var initial = form.Bounds;
                int style = DisplayManager.ReadStyle(form.Handle, -16);
                bool activated = false;
                var manager = new DisplayManager(journal);
                try
                {
                    manager.Apply(new AppConfig { WindowMode = WindowMode.FullWindow }, (uint)owner.Id,
                        owner.StartTime.ToFileTimeUtc(), owner.Handle, form.Handle, true);
                    System.Windows.Forms.Application.DoEvents();
                    Assert(form.Bounds != initial, "Applied different geometry before minimizing");
                    form.WindowState = System.Windows.Forms.FormWindowState.Minimized;
                    Assert(DisplayManager.IsIconic(form.Handle) && !DisplayManager.IsForeground((uint)owner.Id),
                        "Minimized application is in the background");
                    form.Activated += delegate { activated = true; };
                }
                finally
                {
                    string failure = manager.Restore(owner.Handle);
                    Assert(failure == null, "Detach while minimized: " + failure);
                }
                Assert(DisplayManager.IsIconic(form.Handle), "Detach must not activate the window");
                Assert(!activated, "Detach must not steal focus");
                form.WindowState = System.Windows.Forms.FormWindowState.Normal;
                AssertEqual(initial, form.Bounds, "Restore normal bounds after detach while minimized");
                AssertEqual(style, DisplayManager.ReadStyle(form.Handle, -16), "Recover original frame after minimize");
                Assert(!File.Exists(journal), "Restoration completed");
            }
        }

        private static void TestWindowRecovery()
        {
            string journal = Path.Combine(Path.GetTempPath(), Guid.NewGuid() + ".dat");
            using (var owner = Process.GetCurrentProcess())
            using (var window = new System.Windows.Forms.Form { ShowInTaskbar = false, Opacity = 0, Text = "Display test" })
            {
                window.Show();
                var initial = window.Bounds;
                int style = DisplayManager.ReadStyle(window.Handle, -16);
                int extended = DisplayManager.ReadStyle(window.Handle, -20);
                var priority = owner.PriorityClass;
                File.WriteAllText(journal, "pending");
                try
                {
                    var blocked = new DisplayManager(journal);
                    bool rejected = false;
                    try
                    {
                        blocked.Apply(new AppConfig { WindowMode = WindowMode.FullWindow, Priority = -1 },
                            (uint)owner.Id, owner.StartTime.ToFileTimeUtc(), owner.Handle, window.Handle, true);
                    }
                    catch (IOException) { rejected = true; }
                    owner.Refresh();
                    Assert(rejected && File.ReadAllText(journal) == "pending", "Never replace an unresolved journal");
                    Assert(initial == window.Bounds && priority == owner.PriorityClass &&
                        style == DisplayManager.ReadStyle(window.Handle, -16), "No mutation if journal commit fails");
                }
                finally { File.Delete(journal); }
                foreach (WindowMode mode in new[] { WindowMode.Borderless, WindowMode.FullWindow, WindowMode.Windowed })
                {
                    var config = new AppConfig { WindowMode = mode, Priority = -1 };
                    var manager = new DisplayManager(journal);
                    try
                    {
                        manager.Apply(config, (uint)owner.Id, owner.StartTime.ToFileTimeUtc(), owner.Handle, window.Handle, false);
                        Assert(File.Exists(journal), "Persisted before changes");
                        AssertEqual(mode == WindowMode.Windowed ? 0xcf0000 : 0,
                            DisplayManager.ReadStyle(window.Handle, -16) & 0xcf0000, "Read back actual window frame");
                        var originalBytes = File.ReadAllBytes(journal);
                        string guidance = new DisplayManager(journal).Recover();
                        Assert(guidance.Contains("保留") && guidance.Contains("退出旧游戏") && guidance.Contains("帧率监控") &&
                            File.Exists(journal) && File.ReadAllBytes(journal).SequenceEqual(originalBytes), "Do not recover a live session");
                        if (mode == WindowMode.FullWindow)
                            AssertEqual(DisplayManager.Find("").Screen.Bounds, window.Bounds, "Borderless fullscreen covers primary");
                        owner.Refresh();
                        AssertEqual(ProcessPriorityClass.BelowNormal, owner.PriorityClass, "Priority applied");
                    }
                    finally { Assert(manager.Restore(owner.Handle) == null, "Restore succeeds"); }
                    owner.Refresh();
                    AssertEqual(priority, owner.PriorityClass, "Original priority restored");
                    AssertEqual(initial, window.Bounds, "Original window bounds restored");
                    AssertEqual(style, DisplayManager.ReadStyle(window.Handle, -16), "Original window style restored");
                    AssertEqual(extended, DisplayManager.ReadStyle(window.Handle, -20), "Original extended style restored");
                    Assert(!File.Exists(journal), "Completed journal removed");
                }
                var interrupted = new DisplayManager(journal);
                try
                {
                    interrupted.Apply(new AppConfig { WindowMode = WindowMode.Borderless },
                        (uint)owner.Id, owner.StartTime.ToFileTimeUtc(), owner.Handle, window.Handle, true);
                    Assert(interrupted.Restore(IntPtr.Zero) != null && File.Exists(journal),
                        "Failed process check keeps recovery journal");
                }
                finally { Assert(interrupted.Restore(owner.Handle) == null, "Retry recovery with the original live handle"); }
                Assert(!File.Exists(journal) && initial == window.Bounds, "Successful recovery removes only its own journal");
            }
        }

        private static void TestOptions()
        {
            var config = new AppConfig { Width = 1280, Height = 720, Refresh = 60, WindowMode = WindowMode.Borderless,
                AutoAttach = true, AutoClose = true, ReduceBackground = true, BackgroundFps = 12, Priority = -1 };
            using (var dialog = new OptionsForm(config, System.Drawing.SystemFonts.MessageBoxFont))
                Assert(dialog.Controls.Count > 10 && dialog.AcceptButton != null, "Options UI has usable settings and save");
            string dir = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            try
            {
                string ini = Path.Combine(dir, "prefs.ini"), message;
                Assert(config.Save(ini, out message), "Save options " + message);
                var saved = AppConfig.Load(ini, out message);
                Assert(saved.Width == 1280 && saved.Height == 720 && saved.WindowMode == WindowMode.Borderless &&
                    saved.AutoAttach && saved.AutoClose && saved.ReduceBackground && saved.BackgroundFps == 12 &&
                    saved.Priority == -1, "Options persisted");
                string journal = Path.Combine(dir, "invalid.dat");
                File.WriteAllText(journal, "corrupt");
                Assert(new DisplayManager(journal).Recover() != null && File.Exists(journal), "Preserve unreadable journal");
            }
            finally { TryDeleteDirectory(dir); }
        }

        private static void TestDiscoveryWindow()
        {
            var policy = new DiscoveryWindow();
            var game = new GameCandidate { Pid = 245, Created = 100 };
            int calls = 0;
            Func<GameCandidate, bool> ready = candidate => ++calls >= 2;
            AssertEqual(DiscoveryWindow.Decision.Debounce, policy.Observe(game, ready), "First observation");
            policy.Observe(null, ready);
            policy.Observe(game, ready);
            AssertEqual(DiscoveryWindow.Decision.Debounce, policy.Observe(game, ready), "Disappearance resets observations");
            AssertEqual(0, calls, "No module checks before debounce");
            AssertEqual(DiscoveryWindow.Decision.WaitForModule, policy.Observe(game, ready), "Module not yet ready");
            AssertEqual(DiscoveryWindow.Decision.Attach, policy.Observe(game, ready), "Ready for identity checks");
            policy.Handled(game);
            AssertEqual(DiscoveryWindow.Decision.Ignore, policy.Observe(game, ready), "No duplicate checks");
            policy.Stop(game.Key);
            policy.Reset(false);
            AssertEqual(DiscoveryWindow.Decision.Ignore, policy.Observe(game, ready), "Changing display settings cannot undo stop");
            game.Created++;
            for (int i = 1; i <= 60; i++)
                AssertEqual(i < 3 ? DiscoveryWindow.Decision.Debounce :
                    i < 60 ? DiscoveryWindow.Decision.WaitForModule : DiscoveryWindow.Decision.Timeout,
                    policy.Observe(game, item => false), "New process with recycled PID, tick " + i);
            AssertEqual(DiscoveryWindow.Decision.Ignore, policy.Observe(game, ready), "No retry loop after timeout");
            policy.Reset(true);
            AssertEqual(DiscoveryWindow.Decision.Debounce, policy.Observe(game, ready), "Explicit toggle permits fresh check");
        }

        private static void TestMainControls()
        {
            var config = new AppConfig { GamePath = "", TargetFps = 1000 };
            using (var form = new MainForm(config))
            {
                var group = form.Controls.OfType<System.Windows.Forms.GroupBox>().Single();
                Assert(!group.Controls.OfType<System.Windows.Forms.TrackBar>().Any(), "No target slider or tab stop");
                var number = (System.Windows.Forms.TextBox)group.Controls["ExactFps"];
                Assert(number.Text == "1000" && config.TargetFps == 1000, "Restore the maximum");
                Assert(group.Text.Contains("1000 FPS") && DiagLogger.ToolVersion == ProductInfo.Display && DiagLogger.ToolVersion == "1.0.4" && form.Text == "PetitPlanetFpsUnlocker Lite · 1.0.4", "Title and group keep units and version");
                var fixedTargets = new[] { 60, 90, 120, 240, 360, 480 };
                var presets = group.Controls.OfType<System.Windows.Forms.Button>()
                    .Where(b => b.Name.StartsWith("Preset")).OrderBy(b => b.Left).ToArray();
                Assert(fixedTargets.SequenceEqual(SessionCommands.Presets) &&
                       presets.Select(b => b.Text).SequenceEqual(fixedTargets.Select(n => n.ToString())) &&
                       presets.Select(b => b.Top).Distinct().Count() == 1, "One fixed row, matching the shared tray menu");
                var up = group.Controls["FpsUp"];
                var down = group.Controls["FpsDown"];
                Assert(number.Right <= up.Left && up.Right <= down.Left && up.Top == down.Top &&
                    up.TabStop && down.TabStop && !up.CausesValidation && !down.CausesValidation &&
                    !string.IsNullOrEmpty(up.AccessibleName) && !string.IsNullOrEmpty(down.AccessibleName),
                    "Accessible inline step buttons, no premature validation");
                foreach (int fps in fixedTargets)
                {
                    var button = group.Controls.OfType<System.Windows.Forms.Button>().Single(
                        item => item.Text == fps.ToString());
                    Assert(group.ClientRectangle.Contains(button.Bounds), "Preset fits: " + fps);
                    var size = System.Windows.Forms.TextRenderer.MeasureText(button.Text, button.Font);
                    Assert(size.Width <= button.Width - 4 && size.Height <= button.Height - 2, "No hidden suffix or clipping " + fps);
                }
                foreach (int target in new[] { 165, 144, 180, 600, 1000, 1, 90 })
                {
                    number.Text = target.ToString();
                    form.CommitPendingFpsInput();
                    Assert(config.TargetFps == target && form.Engine.TargetFps == target, "Typed FPS " + target);
                    AssertEqual(target==90 ? 1 : 0, presets.Count(b => b.BackColor != System.Drawing.Color.White),
                        "Only exact matches highlighted");
                }
                int stepped;
                Assert(SessionCommands.TryStep("1", -1, out stepped) && stepped == 1 &&
                    SessionCommands.TryStep("1000", 1, out stepped) && stepped == 1000 &&
                    SessionCommands.TryStep("239", 1, out stepped) && stepped == 240 &&
                    SessionCommands.TryStep("90", 1, out stepped) && stepped == 91 &&
                    SessionCommands.TryStep("91", -1, out stepped) && stepped == 90, "Shared one-step bounds");
                foreach (string invalid in new[] { "", " ", "0", "-1", "1.2", "1001", "99999999999999999999999999999999999999", "abc" })
                {
                    number.Text = invalid;
                    form.CommitPendingFpsInput();
                    Assert(!SessionCommands.TryStep(invalid, 1, out stepped) && number.Text == invalid &&
                        config.TargetFps == 90 && form.Engine.TargetFps == 90, "Retain invalid draft without applying it: " + invalid);
                }
            }
        }

        private static void TestFocus()
        {
            AssertEqual(120, Occlusion.Limit(120,30,WindowVisibility.Visible), "Short focus loss while visible");
            AssertEqual(120, Occlusion.Limit(120,30,WindowVisibility.Unknown), "A switch alone proves nothing");
            AssertEqual(30, Occlusion.Limit(120,30,WindowVisibility.NotVisible), "Background target");
            AssertEqual(1, Occlusion.Limit(1,30,WindowVisibility.NotVisible), "Background never increases target");
            AssertEqual(240, Occlusion.Limit(240,30,WindowVisibility.Visible), "Immediate restore without focus");
            AssertEqual(1000, Occlusion.Limit(1000,30,WindowVisibility.Unknown), "Restore latest target if uncertain");
            Assert(!DisplayManager.IsForeground(0), "No null foreground identity");
        }

        private static void TestCloseOnExit()
        {
            var backend = new FakeProcessBackend();
            using (var engine = new FpsUnlockerEngine(backend))
            using (var done = new ManualResetEvent(false))
            {
                engine.Options = new AppConfig { AutoClose = true };
                engine.FpsPollIntervalMs = 10;
                bool cleaned = false;
                engine.GameExited += delegate
                {
                    cleaned = engine.CloseAfterExit && !engine.IsRunning && backend.IsHandleClosed(backend.LastWriteHandle);
                    done.Set();
                };
                string error;
                Assert(engine.StartGameAndUnlock(@"C:\FakeGame\PetitPlanet.exe", "", out error), "Start: " + error);
                Assert(WaitUntil(() => engine.EffectiveFps == 120, 3000), "Readback complete");
                backend.ProcessExited = true;
                Assert(done.WaitOne(3000) && cleaned && engine.EffectiveFps == 0, "Cleanup precedes automatic close");
                int writes = backend.WriteCallCount;
                engine.TargetFps = 480;
                AssertEqual(writes, backend.WriteCallCount, "No writes after confirmed exit");
            }
        }

        private static void TestBadReadback()
        {
            var backend = new FakeProcessBackend { IgnoreWrite = true };
            using (var engine = new FpsUnlockerEngine(backend))
            {
                string error;
                Assert(engine.StartGameAndUnlock(@"C:\FakeGame\PetitPlanet.exe", "", out error), "Start: " + error);
                Assert(WaitUntil(() => engine.State == EngineState.MonitoringError, 3000), "Mismatched readback stops worker");
                AssertEqual(1, backend.WriteCallCount, "No repeat writes on readback failure");
                AssertEqual(2, backend.ReadCallCount, "Read before and after write");
            }
        }

        private static void TestLegacyOptions()
        {
            string dir = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            try
            {
                string path = Path.Combine(dir, "config.ini");
                string warning;
                File.WriteAllLines(path, new[] { @"GamePath=C:\Games\PetitPlanet.exe", "TargetFps=165",
                    "MinimizeOnLaunch=False", "MinimizeToTrayOnClose=True", "LaunchArgs=-popupwindow" });
                var config = AppConfig.Load(path, out warning);
                Assert(config.TargetFps == 165 && !config.MinimizeOnLaunch && config.MinimizeToTrayOnClose &&
                    config.LaunchArgs == "-popupwindow" && config.GamePath == @"C:\Games\PetitPlanet.exe", "Preserve v1.0.1");
                Assert(!config.AutoAttach && !config.AutoClose && !config.ReduceBackground && !config.ChangeDesktop &&
                    config.BackgroundFps == 30 && config.WindowMode == WindowMode.Unchanged, "Safe defaults");
                foreach (string invalid in new[] { "0", "1001", "-1", "9999999999999", "invalid" })
                {
                    File.WriteAllText(path, "MinimizeOnLaunch=True\nTargetFps=" + invalid + "\nBackgroundFps=" + invalid);
                    config = AppConfig.Load(path, out warning);
                    Assert(config.TargetFps == 120 && config.BackgroundFps == 30 && !string.IsNullOrEmpty(warning),
                        "Invalid FPS values: " + invalid);
                }
            }
            finally { TryDeleteDirectory(dir); }
        }

        private static int RunModuleProbe(string[] args)
        {
            using (var ready = EventWaitHandle.OpenExisting(args[2]))
            using (var done = EventWaitHandle.OpenExisting(args[3]))
            {
                IntPtr module = LoadLibraryW(args[1]);
                if (module == IntPtr.Zero) return 2;
                try
                {
                    ready.Set();
                    return done.WaitOne(15000) ? 0 : 3;
                }
                finally { FreeLibrary(module); }
            }
        }

        private static void AssertSharingViolation(Action action)
        {
            try { action(); }
            catch (IOException ex)
            {
                AssertEqual(32, ex.HResult & 0xffff, "Expected ERROR_SHARING_VIOLATION");
                return;
            }
            throw new Exception("Expected Windows to deny the conflicting operation");
        }

        private static void TestWinTrustHandleLifetime()
        {
            string temp = Path.Combine(Path.GetTempPath(), "trust-" + Guid.NewGuid().ToString("N") + ".exe");
            try
            {
                foreach (string mode in new[] { "signed", "unsigned", "exception" })
                {
                    if (mode == "unsigned") File.WriteAllBytes(temp, BuildMinimalPe64Stub());
                    else File.Copy(typeof(object).Assembly.Location, temp, true);
                    using (var file = File.OpenRead(temp))
                    using (var observed = new Microsoft.Win32.SafeHandles.SafeFileHandle(file.SafeFileHandle.DangerousGetHandle(), false))
                    {
                        bool heldAtClose = false, disposed = false;
                        FpsUnlockerEngine.WinTrustAuthenticodeVerifier.OnAfterClearLastErrorBeforeWinVerifyTrustForTest = delegate
                        {
                            var thread = new Thread(file.Dispose);
                            thread.Start();
                            disposed = thread.Join(3000);
                        };
                        FpsUnlockerEngine.WinTrustAuthenticodeVerifier.OnAfterWinVerifyTrustForTest = delegate
                        {
                            if (mode == "exception") throw new IOException("injected after verification");
                        };
                        FpsUnlockerEngine.WinTrustAuthenticodeVerifier.AfterWinTrustStateClosedForTest = delegate
                        {
                            NativeMethods.FileInformation info;
                            heldAtClose = NativeMethods.GetFileInformationByHandle(observed, out info);
                        };
                        int hr, gle; string cn, subject;
                        bool ok = FpsUnlockerEngine.WinTrustAuthenticodeVerifier.VerifyOpenFile(temp, file,
                            out hr, out gle, out cn, out subject);
                        Assert(disposed && heldAtClose, "Original native handle must survive concurrent Dispose through state close: " + mode);
                        AssertEqual(mode != "exception", ok, "Verifier exception propagation: " + mode);
                        if (mode == "unsigned") AssertEqual(NativeMethods.TRUST_E_NOSIGNATURE, hr, "Unsigned classification preserved");
                        if (mode == "signed") AssertEqual(0, hr, "Signed validation succeeds");
                        using (File.Open(temp, FileMode.Open, FileAccess.Write, FileShare.None)) { }
                    }
                }
            }
            finally
            {
                FpsUnlockerEngine.WinTrustAuthenticodeVerifier.OnAfterClearLastErrorBeforeWinVerifyTrustForTest = null;
                FpsUnlockerEngine.WinTrustAuthenticodeVerifier.OnAfterWinVerifyTrustForTest = null;
                FpsUnlockerEngine.WinTrustAuthenticodeVerifier.AfterWinTrustStateClosedForTest = null;
                File.Delete(temp);
            }
        }

        private static void TestUnusableAlias()
        {
            string root = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
            string dir = @"\\?\" + root;
            while (dir.Length < 650) dir = Path.Combine(dir, "abcdefgh");
            Directory.CreateDirectory(dir);
            try
            {
                string exe = Path.Combine(dir, "Game.exe"), dll = Path.Combine(dir, "UnityPlayer.dll");
                File.WriteAllBytes(exe, new byte[1]);
                File.WriteAllBytes(dll, new byte[1]);
                using (var pair = LaunchFiles.Open(exe, dll))
                {
                    bool refused = false;
                    try { pair.GetLaunchPath(); }
                    catch (IOException ex)
                    {
                        Assert(ex.Message.Contains("短路径"), "Specific launch conversion error: " + ex.Message);
                        Console.WriteLine("Pre-create refusal: " + ex.Message);
                        refused = true;
                    }
                    Assert(refused, "Unusable EXE alias must be rejected before launch");
                }
            }
            finally { Directory.Delete(@"\\?\" + root, true); }
        }

        private static void TestInvalidEdit()
        {
            var config = new AppConfig();
            string saved = @"C:\games\PetitPlanet.exe";
            config.GamePath = saved;
            string input = @"\\server\other\PetitPlanet.exe";
            Assert(!config.TryApplyEditedGamePath(input) && config.GamePath == saved, "Invalid edit preserves saved selection");
            string missing = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"), "PetitPlanet.exe");
            Assert(!config.TryApplyEditedGamePath(missing) && config.GamePath == saved, "Missing EXE preserves saved selection");
            string canonical, error;
            Assert(!FpsUnlockerEngine.ValidateGameExecutablePath(input, out canonical, out error) && canonical == null,
                "The same edit has no launch authorization");
        }

        private static void TestProtectedLoader(bool extended)
        {
            string root = Path.Combine(Path.GetTempPath(), "pp_loader_" + Guid.NewGuid().ToString("N"));
            string dir = root;
            if (extended)
            {
                while (dir.Length < 270) dir = Path.Combine(dir, "长路径 abcdefghijklmnop");
                dir = @"\\?\" + dir;
            }
            string signal = "pp_loader_" + Guid.NewGuid().ToString("N");
            string exe = Path.Combine(dir, "IdentityProbe.exe"), dll = Path.Combine(dir, "UnityPlayer.dll");
            var backend = FpsUnlockerEngine.Win32ProcessBackend.Instance;
            Directory.CreateDirectory(dir);
            try
            {
                PrepareProbe(exe);
                File.Copy(Path.Combine(Environment.SystemDirectory, "version.dll"), dll);
                string other = Path.Combine(dir, "other");
                Directory.CreateDirectory(other);
                File.Copy(exe, Path.Combine(other, "IdentityProbe.exe"));
                File.Copy(dll, Path.Combine(other, "UnityPlayer.dll"));
                using (var files = LaunchFiles.Open(exe, dll))
                using (var different = LaunchFiles.Open(Path.Combine(other, "IdentityProbe.exe"), Path.Combine(other, "UnityPlayer.dll")))
                using (var ready = new EventWaitHandle(false, EventResetMode.ManualReset, signal))
                using (var done = new EventWaitHandle(false, EventResetMode.ManualReset, signal + "_done"))
                {
                    using (var rename = NativeMethods.CreateFileW(dir, 0x10000, 7, IntPtr.Zero, 3, 0x02000000, IntPtr.Zero))
                    {
                        int renameError = Marshal.GetLastWin32Error();
                        Assert(rename.IsInvalid && renameError == 32, "Protected directory must deny DELETE access: " + renameError);
                    }
                    foreach (string path in new string[] { exe, dll })
                    {
                        AssertSharingViolation(delegate { using (File.Open(path, FileMode.Open, FileAccess.Write, FileShare.ReadWrite)) { } });
                        AssertSharingViolation(delegate { File.Move(path, path + ".moved"); });
                        AssertSharingViolation(delegate { File.Delete(path); });
                    }
                    IntPtr process;
                    uint pid;
                    DateTime? start;
                    int timeErr, winErr;
                    string error;
                    Console.WriteLine("Loader probe: inputLength={0}, extended={1}", exe.Length, extended);
                    string loaderDll = Path.Combine(files.GetWorkingDirectory(), "UnityPlayer.dll");
                    string cmd = "\"" + files.GetLaunchPath() + "\" " + ProbeArgs("--module-probe",loaderDll,signal,signal+"_done");
                    Console.WriteLine("Launch path resolved; length={0}", files.GetLaunchPath().Length);
                    Assert(backend.CreateProcess(files.GetLaunchPath(), cmd, files.GetWorkingDirectory(), out process, out pid, out start, out timeErr,
                        out winErr, out error), "CreateProcessW under both locks: " + error);
                    try
                    {
                        Assert(ready.WaitOne(8000), "Controlled child must actually load the DLL");
                        var query = backend.QueryModule(process, pid, "UnityPlayer.dll");
                        Assert(query.State == ModuleState.Found, "Locate the loaded test DLL: " + query.State);
                        IntPtr module = query.Base;
                        Assert(query.Size > 0, "Valid loaded size");
                        bool exeMatch = files.MatchesProcess(process);
                        bool dllMatch = files.MatchesModule(process, module);
                        Console.WriteLine("CreateProcessW succeeded; DLL loaded; EXE image checks={0}; DLL image checks={1}",
                            exeMatch ? "verified" : "unproven", dllMatch ? "verified" : "unproven");
                        Assert(!different.MatchesProcess(process) && !different.MatchesModule(process, module),
                            "Byte-identical copies elsewhere must not vouch for the loaded images");
                        Assert(start.HasValue && exeMatch, "Check actual child image under lock");
                        Assert(dllMatch, "Check actual mapped DLL under lock");
                    }
                    finally
                    {
                        done.Set();
                        uint wait = NativeMethods.WaitForSingleObject(process, 5000);
                        backend.CloseProcessHandle(process);
                        AssertEqual(NativeMethods.WAIT_OBJECT_0, wait, "Controlled child must exit");
                    }
                }
                using (File.Open(dll, FileMode.Open, FileAccess.Write, FileShare.None)) { }
            }
            finally { Directory.Delete(extended ? @"\\?\" + root : root, true); }
        }

        private static void TestConfirmationReplacement()
        {
            string dir = Path.Combine(Path.GetTempPath(), "pp_consent_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            try
            {
                string exe = Path.Combine(dir, "PetitPlanet.exe"), dll = Path.Combine(dir, "UnityPlayer.dll");
                File.WriteAllBytes(exe, BuildMinimalPe64Stub());
                File.WriteAllBytes(dll, BuildSyntheticPe(true, 1, 0x2010U, 0x400U, 0x400U, -1, 0, false));
                var backend = new FakeProcessBackend { UseRealLaunchValidation = true };
                using (var engine = new FpsUnlockerEngine(backend))
                {
                    bool prompt;
                    string error;
                    Assert(!engine.StartGameAndUnlock(exe, "", false, out prompt, out error) && prompt, "Unsigned pair prompts: " + error);
                    Assert(error.Split(new string[] { "SHA-256=" }, StringSplitOptions.None).Length == 3 &&
                        error.Split(new string[] { "CN=" }, StringSplitOptions.None).Length == 3, "Both identities displayed");
                    string replacement = dll + ".new";
                    File.Copy(dll, replacement);
                    File.Move(dll, dll + ".old");
                    File.Move(replacement, dll);
                    Assert(!engine.StartGameAndUnlock(exe, "", true, out prompt, out error) && !prompt &&
                        error.Contains("变化"), "Even byte-identical replacement invalidates approval: " + error);
                    AssertEqual(0, backend.CreateProcessCallCount, "Replacement must prevent process creation");
                    Assert(!engine.StartGameAndUnlock(exe, "", true, out prompt, out error) && prompt, "Approval is single-use");
                    engine.CancelConfirmation();
                    Assert(!engine.StartGameAndUnlock(exe, "", true, out prompt, out error) && prompt, "Canceled confirmation expires");
                    Assert(engine.StartGameAndUnlock(exe, "", true, out prompt, out error), "Unchanged confirmed pair proceeds: " + error);
                    Assert(WaitUntil(() => engine.CanRetryMonitoring && engine.State == EngineState.MonitoringError, 3000),
                        "Unproven image identity stops the worker");
                    Assert(!engine.StartGameAndUnlock(exe, "", true, out prompt, out error), "Reject duplicate launch while tracked");
                    Assert(engine.RetryMonitoring(out error), "Retry uses the retained mock process: " + error);
                    Assert(WaitUntil(() => engine.CanRetryMonitoring && engine.State == EngineState.MonitoringError, 3000),
                        "Retry still requires image identity");
                    AssertEqual(0, backend.ReadCallCount, "Unproven identity prevents reads");
                    AssertEqual(0, backend.WriteCallCount, "Unproven identity prevents writes");
                    AssertEqual(1, backend.CreateProcessCallCount, "Exactly one mock launch");
                }
            }
            finally { TryDeleteDirectory(dir); }
        }

        private static void TestFreshLaunchScan()
        {
            string dir = Path.Combine(Path.GetTempPath(), "pp_scan_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            try
            {
                string exe = Path.Combine(dir, "PetitPlanet.exe"), dll = Path.Combine(dir, "UnityPlayer.dll");
                File.WriteAllBytes(exe, BuildMinimalPe64Stub());
                File.WriteAllBytes(dll, BuildSyntheticPe(true, 1, 0x2010U, 0x400U, 0x400U, -1, 0, false));
                DateTime stamp = File.GetLastWriteTimeUtc(dll);
                long length = new FileInfo(dll).Length;
                uint rva, size;
                string version, error, canonical, gameDir;
                bool verified, prompt;
                Assert(FpsUnlockerEngine.ResolveFpsRva(dll, out rva, out size, out version, out verified, out error) &&
                    rva == 0x2010U, "Read preview before changing the DLL");
                var verifier = new FakeAuthenticodeVerifier();
                var valid = new FakeAuthenticodeVerifier.Entry { TrustHResult = 0, SignerCommonName = "miHoYo Co.,Ltd." };
                verifier.Set("PetitPlanet.exe", valid);
                verifier.Set("UnityPlayer.dll", valid);
                foreach (int count in new int[] { 1, 0, 2 })
                {
                    File.WriteAllBytes(dll, BuildSyntheticPe(true, count, 0x2020U, 0x400U, 0x400U, -1, 0, false));
                    File.SetLastWriteTimeUtc(dll, stamp);
                    AssertEqual(stamp, File.GetLastWriteTimeUtc(dll), "Preview timestamp retained");
                    AssertEqual(length, new FileInfo(dll).Length, "Preview length retained");
                    LaunchFiles files;
                    bool ok = FpsUnlockerEngine.ValidateProtectedTarget(exe, null, out files, out canonical, out gameDir,
                        out rva, out size, out version, out verified, out prompt, out error, verifier);
                    using (files)
                    {
                        AssertEqual(count == 1, ok, "Fresh unique match required: " + error);
                        AssertEqual(count == 1 ? 0x2020U : 0U, rva, "No stale RVA");
                        if (!ok) AssertEqual(0U, size, "No stale SizeOfImage");
                    }
                }
            }
            finally { TryDeleteDirectory(dir); }
        }

        private static void TestSignedOpenFiles()
        {
            string dir = Path.Combine(Path.GetTempPath(), "pp_signed_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            try
            {
                string exe = Path.Combine(dir, "PetitPlanet.exe"), dll = Path.Combine(dir, "UnityPlayer.dll");
                File.Copy(typeof(object).Assembly.Location, exe);
                File.Copy(exe, dll);
                using (var files = LaunchFiles.Open(exe, dll))
                {
                    int hr, gle;
                    string cn, subject;
                    Assert(files.VerifyFile(exe, out hr, out gle, out cn, out subject) && hr == 0 &&
                        cn.IndexOf("Microsoft", StringComparison.OrdinalIgnoreCase) >= 0, "Bound signer: " + cn + ", HR=" + hr);
                    Assert(files.VerifyFile(dll, out hr, out gle, out cn, out subject) && hr == 0,
                        "Second protected signature under both locks");
                    AssertSharingViolation(delegate { File.Move(exe, exe + ".moved"); });
                    AssertSharingViolation(delegate { File.Move(dll, dll + ".moved"); });
                }
                // Production trust calls, confirmed files, injected conflicting change between trust and scan.
                File.WriteAllBytes(exe, BuildMinimalPe64Stub());
                File.WriteAllBytes(dll, BuildSyntheticPe(true, 1, 0x2010U, 0x400U, 0x400U, -1, 0, false));
                var backend = new FakeProcessBackend { UseRealLaunchValidation = true };
                using (var engine = new FpsUnlockerEngine(backend))
                {
                    string error;
                    bool prompt, attempted = false;
                    Assert(!engine.StartGameAndUnlock(exe, "", false, out prompt, out error) && prompt, "Initial prompt");
                    backend.OnBeforeResolveFpsRva = delegate(string path) { attempted = true; File.Move(path, path + ".new"); };
                    Assert(!engine.StartGameAndUnlock(exe, "", true, out prompt, out error) && !prompt && attempted,
                        "Conflicting replacement before scan must abort the attempt");
                    AssertEqual(0, backend.CreateProcessCallCount, "No process created after conflict");
                }
                using (File.Open(exe, FileMode.Open, FileAccess.Write, FileShare.None)) { }
                using (File.Open(dll, FileMode.Open, FileAccess.Write, FileShare.None)) { }
            }
            finally { TryDeleteDirectory(dir); }
        }

        private static void TestGamePathSelection()
        {
            string dir = Path.Combine(Path.GetTempPath(), "pp_path_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            try
            {
                var cfg = new AppConfig();
                string selected, error;
                foreach (string bad in new string[] { @"\\server\share\PetitPlanet.exe", @"\\?\UNC\server\share\PetitPlanet.exe",
                    @"\\.\C:\example\PetitPlanet.exe", @"\\?\GLOBALROOT\Device\example\PetitPlanet.exe",
                    @"C:relative\PetitPlanet.exe", @"C:\NUL\PetitPlanet.exe", @"C:\data:stream\PetitPlanet.exe",
                    @"C:\Games\Other.exe", "C:\\Games\\PetitPlanet.exe\r" })
                {
                    cfg.GamePath = @"D:\游戏 安装\PetitPlanet.exe";
                    Assert(!cfg.SetGamePath(bad) && cfg.GamePath == string.Empty, "Invalid selection clears old path");
                    Assert(!FpsUnlockerEngine.TryNormalizeGamePath(bad, out selected, out error) && selected == null,
                        "Reject before any file probe");
                }
                string ini = Path.Combine(dir, "config.ini");
                File.WriteAllText(ini, "GamePath=C:\\Games\\PetitPlanet.exe\nGamePath=\\\\server\\share\\PetitPlanet.exe\nTargetFps=90");
                cfg = AppConfig.Load(ini, out error);
                Assert(cfg.GamePath == string.Empty && cfg.TargetFps == 90 && !string.IsNullOrEmpty(error), "Loaded invalid path clears previous key");
                string deep = dir;
                while (deep.Length < 270) deep = Path.Combine(deep, "中文 路径 abcdefghijklmnop");
                deep = @"\\?\" + deep;
                Directory.CreateDirectory(deep);
                string exe = Path.Combine(deep, "PetitPlanet.exe");
                File.WriteAllBytes(exe, BuildMinimalPe64Stub());
                Assert(FpsUnlockerEngine.ValidateGameExecutablePath(exe, out selected, out error) && File.Exists(selected),
                    "Real extended local path over MAX_PATH: " + error);
                Assert(cfg.SetGamePath(exe) && cfg.GamePath == selected, "Configuration preserves local long path");
            }
            finally { Directory.Delete(@"\\?\" + dir, true); }
        }

        private static void TestDuplicateBeforeTrust()
        {
            var backend = new FakeProcessBackend { UseRealLaunchValidation = true,
                AlreadyRunningResult = RunningInstanceCheckResult.AlreadyRunning, AlreadyRunningReason = "already running" };
            using (var engine = new FpsUnlockerEngine(backend))
            {
                string error;
                Assert(!engine.StartGameAndUnlock(@"C:\Fake\PetitPlanet.exe", "", out error) && error == "already running",
                    "Duplicate check must run before expensive validation");
                AssertEqual(0, backend.ValidateCallCount, "No signature verification");
                AssertEqual(0, backend.CreateProcessCallCount, "No duplicate process");
            }
            string dir = Path.Combine(Path.GetTempPath(), "pp_duplicate_" + Guid.NewGuid().ToString("N"));
            try
            {
                string other = Path.Combine(dir, "other");
                Directory.CreateDirectory(other);
                string exe = Path.Combine(dir, "PetitPlanet.exe"), second = Path.Combine(other, "PetitPlanet.exe");
                File.WriteAllBytes(exe, new byte[1]);
                File.Copy(exe, second);
                Assert(FpsUnlockerEngine.Win32ProcessBackend.SameExecutable(exe, exe), "Same file matches");
                Assert(!FpsUnlockerEngine.Win32ProcessBackend.SameExecutable(exe, second), "Same name and bytes elsewhere must not match");
            }
            finally { TryDeleteDirectory(dir); }
        }

        private static void TestRetryMonitoring()
        {
            var backend = new FakeProcessBackend { ReadSucceeds = false, ReadWin32Error = 299 };
            using (var engine = new FpsUnlockerEngine(backend))
            {
                engine.MaxConsecutiveReadErrors = 1;
                engine.FpsPollIntervalMs = 5;
                string error;
                Assert(engine.StartGameAndUnlock(@"C:\Fake\PetitPlanet.exe", "", out error), "Start monitoring");
                Assert(WaitUntil(() => engine.State == EngineState.MonitoringError, 3000), "Reach monitoring error");
                IntPtr original = backend.LastCreatedHandle;
                Assert(engine.CanRetryMonitoring && !backend.IsHandleClosed(original), "Original handle available");
                engine.BeforeSessionStartForTest = delegate { throw new IOException("controlled initialization failure"); };
                Assert(!engine.RetryMonitoring(out error) && engine.CanRetryMonitoring && !backend.IsHandleClosed(original),
                    "Failed retry must retain original process ownership");
                engine.BeforeSessionStartForTest = null;
                backend.ReadSucceeds = true;
                Assert(engine.RetryMonitoring(out error), "Retry the tracked game: " + error);
                Assert(WaitUntil(() => backend.WriteCallCount > 0, 3000), "New session resumes simulated FPS update");
                Assert(!engine.RetryMonitoring(out error), "No concurrent second monitor");
                AssertEqual(1, backend.CreateProcessCallCount, "A retry never calls CreateProcess");
                AssertEqual(original, backend.LastWriteHandle, "Resumed worker uses original handle");
                backend.ProcessExited = true;
                Assert(WaitUntil(() => engine.State == EngineState.GameExited, 3000), "Retry still detects exit");
                Assert(!engine.RetryMonitoring(out error), "No retry after exit");
            }
        }

        private static void TestTrackedWaitLifetime()
        {
            var backend = new FakeProcessBackend { ReadSucceeds = false, ReadWin32Error = 299 };
            using (var engine = new FpsUnlockerEngine(backend))
            using (var entered = new ManualResetEvent(false))
            using (var release = new ManualResetEvent(false))
            using (var disposing = new ManualResetEvent(false))
            {
                engine.MaxConsecutiveReadErrors = 1;
                string error;
                int exits = 0;
                engine.GameExited += delegate { Interlocked.Increment(ref exits); };
                Assert(engine.StartGameAndUnlock(@"C:\Fake\PetitPlanet.exe", "", out error), "Start tracked process");
                Assert(WaitUntil(() => engine.CanRetryMonitoring, 3000), "Worker handed off its handle");
                IntPtr original = backend.LastCreatedHandle;
                bool touchedClosed = false, reportedExit = true;
                backend.CheckProcessStatusFunc = delegate(IntPtr handle)
                {
                    entered.Set();
                    release.WaitOne(3000);
                    touchedClosed = backend.IsHandleClosed(handle);
                    return ProcessCheckStatus.Running;
                };
                var poll = new Thread(() => { reportedExit = engine.CheckTrackedProcessExited(); });
                var close = new Thread(() => { disposing.Set(); engine.Dispose(); });
                poll.Start();
                Assert(entered.WaitOne(2000), "Entered tracked wait");
                close.Start();
                try
                {
                    Assert(disposing.WaitOne(2000) && !close.Join(100), "Dispose must wait for the in-flight handle check");
                    Assert(!backend.IsHandleClosed(original), "Original handle stays valid during wait");
                }
                finally { release.Set(); poll.Join(3000); close.Join(3000); }
                Assert(!poll.IsAlive && !close.IsAlive && !touchedClosed && !reportedExit && exits == 0,
                    "No use after close, deadlock or false GameExited");
                AssertEqual(1, backend.CloseCallCount, "Exactly one process close");
            }
        }

        private static void TestRedactionDiagnosticSuffix()
        {
            string input = @"读取 D:\Games\Private Path\data.bin Win32=5/0x5 后续说明";
            string redacted = DiagLogger.RedactSensitivePaths(input);
            AssertEqual(@"读取 <local-path>\data.bin Win32=5/0x5 后续说明", redacted, "Preserve filename and complete Win32 suffix");
            AssertEqual(@"<local-path>\data.bin Win32=5/0x5", DiagLogger.RedactSensitivePaths(
                @"\\?\Volume{01234567-89ab-cdef-0123-456789abcdef}\Private\data.bin Win32=5/0x5"), "Physical volume path");
            AssertEqual(@"<local-path>\data.bin", DiagLogger.RedactSensitivePaths(
                @"D:\Private\Win32=5\Secret\data.bin"), "A directory containing Win32= is still redacted");
            AssertEqual("Win32=5/0x5", DiagLogger.RedactSensitivePaths("Win32=5/0x5"), "Standalone error code");
        }

        private static void RunTest(string name, Action test)
        {
            try
            {
                test();
                _passed++;
                Console.WriteLine("[PASS] " + name);
            }
            catch (Exception ex)
            {
                _failed++;
                Console.WriteLine("[FAIL] " + name + " -> " + ex);
            }
        }

        private static void Assert(bool condition, string message)
        {
            if (!condition)
                throw new InvalidOperationException(message);
        }

        private static void AssertEqual<T>(T expected, T actual, string message)
        {
            if (!Equals(expected, actual))
                throw new InvalidOperationException(string.Format("{0} (expected={1}, actual={2})", message, expected, actual));
        }

        private static void TryDeleteDirectory(string path)
        {
            try
            {
                if (!string.IsNullOrEmpty(path) && Directory.Exists(path))
                {
                    foreach (string file in Directory.GetFiles(path, "*", SearchOption.AllDirectories))
                    {
                        FileAttributes attrs = File.GetAttributes(file);
                        if ((attrs & FileAttributes.ReadOnly) != 0)
                            File.SetAttributes(file, attrs & ~FileAttributes.ReadOnly);
                    }
                    Directory.Delete(path, true);
                }
            }
            catch
            {
                // Best-effort test cleanup
            }
        }

        // Builds a minimal valid PE32+ AMD64 image with .text (VA 0x1000, Raw 0x400, Size 0x400)
        // and optional .data (VA 0x2000, Raw 0x800, RawSize customizable, VSize customizable).
        private static byte[] BuildSyntheticPe(
            bool includeDataSection,
            int patternCopies,
            uint targetRva,
            uint dataVSize,
            uint dataRawSize,
            int dataInitValue,
            int dispOverride,
            bool useDispOverride)
        {
            const uint textVa = 0x1000;
            const uint textRaw = 0x400;
            const uint textSize = 0x400;
            const uint dataVa = 0x2000;
            const uint dataRaw = 0x800;
            const uint imageSize = 0x4000;

            int totalFileSize = (int)(includeDataSection ? dataRaw + Math.Max(dataRawSize, 0x200U) : textRaw + textSize);
            byte[] pe = new byte[totalFileSize];

            // DOS header
            pe[0] = (byte)'M';
            pe[1] = (byte)'Z';
            WriteUInt32(pe, 0x3C, 0x80);

            // PE header at 0x80
            int peOff = 0x80;
            pe[peOff] = (byte)'P';
            pe[peOff + 1] = (byte)'E';
            WriteUInt16(pe, peOff + 4, 0x8664); // AMD64 Machine
            ushort numSections = (ushort)(includeDataSection ? 2 : 1);
            WriteUInt16(pe, peOff + 6, numSections);
            ushort optHeaderSize = 0xF0; // Standard PE32+ optional header size
            WriteUInt16(pe, peOff + 20, optHeaderSize);

            // Optional header at peOff + 24
            int optOff = peOff + 24;
            WriteUInt16(pe, optOff, 0x020B); // PE32+
            WriteUInt32(pe, optOff + 0x38, imageSize); // SizeOfImage
            WriteUInt32(pe, optOff + 0x3C, 0x400); // SizeOfHeaders

            // Section table
            int secOff = optOff + optHeaderSize;
            WriteSectionHeader(pe, secOff, ".text", textSize, textVa, textSize, textRaw);
            if (includeDataSection)
                WriteSectionHeader(pe, secOff + 40, ".data", dataVSize, dataVa, dataRawSize, dataRaw);

            // Write pattern copies into .text
            int[] pat = FpsUnlockerEngine.PrimaryPattern;
            for (int copy = 0; copy < patternCopies; copy++)
            {
                int offsetInText = 0x20 + copy * 0x80;
                int rawPos = (int)textRaw + offsetInText;
                for (int j = 0; j < pat.Length; j++)
                    pe[rawPos + j] = pat[j] == -1 ? (byte)0x11 : (byte)pat[j];

                int disp = useDispOverride
                    ? dispOverride
                    : (int)((long)targetRva - ((long)textVa + offsetInText + 6L));
                WriteInt32(pe, rawPos + 2, disp);
            }

            // Write initial int32 value in .data if targetRva lies within .data raw bounds
            if (includeDataSection && targetRva >= dataVa)
            {
                ulong offInData = (ulong)(targetRva - dataVa);
                if (offInData + 4UL <= dataRawSize && dataRaw + offInData + 4UL <= (ulong)pe.Length)
                    WriteInt32(pe, (int)(dataRaw + offInData), dataInitValue);
            }

            return pe;
        }

        private static void WritePatternAt(byte[] pe, int rawPos, uint textVa, uint textRaw, uint targetRva)
        {
            int[] pat = FpsUnlockerEngine.PrimaryPattern;
            for (int j = 0; j < pat.Length; j++)
                pe[rawPos + j] = pat[j] == -1 ? (byte)0x11 : (byte)pat[j];

            long matchRva = (long)textVa + ((long)rawPos - (long)textRaw);
            int disp = (int)((long)targetRva - (matchRva + 6L));
            WriteInt32(pe, rawPos + 2, disp);
        }

        private static void WriteSectionHeader(byte[] buf, int off, string name, uint vSize, uint vAddr, uint rSize, uint rAddr)
        {
            Array.Clear(buf, off, 40);
            byte[] nameBytes = Encoding.ASCII.GetBytes(name);
            Array.Copy(nameBytes, 0, buf, off, Math.Min(8, nameBytes.Length));
            WriteUInt32(buf, off + 8, vSize);
            WriteUInt32(buf, off + 12, vAddr);
            WriteUInt32(buf, off + 16, rSize);
            WriteUInt32(buf, off + 20, rAddr);
        }

        private static void WriteUInt16(byte[] buf, int off, ushort val)
        {
            byte[] b = BitConverter.GetBytes(val);
            Array.Copy(b, 0, buf, off, 2);
        }

        private static void WriteUInt32(byte[] buf, int off, uint val)
        {
            byte[] b = BitConverter.GetBytes(val);
            Array.Copy(b, 0, buf, off, 4);
        }

        private static void WriteInt32(byte[] buf, int off, int val)
        {
            byte[] b = BitConverter.GetBytes(val);
            Array.Copy(b, 0, buf, off, 4);
        }

        private static bool WaitUntil(Func<bool> condition, int timeoutMs)
        {
            DateTime deadline = DateTime.UtcNow.AddMilliseconds(timeoutMs);
            while (DateTime.UtcNow < deadline)
            {
                if (condition())
                    return true;
                Thread.Sleep(5);
            }
            return condition();
        }

        // =====================================================================
        // Existing 17 Baseline Tests
        // =====================================================================

        private static void TestFpsBounds()
        {
            foreach (int value in new[] { 1, 30, 60, 90, 120, 144, 165, 240, 360, 480, 600, 999, 1000 })
                Assert(AppConfig.IsValidFps(value) && AppConfig.ClampFps(value) == value, "Valid FPS: " + value);
            Assert(!AppConfig.IsValidFps(1001) && !AppConfig.IsValidFps(int.MaxValue), "Reject upper overflow");
            Assert(AppConfig.IsValidFps(30), "30 FPS should be valid");
            Assert(AppConfig.IsValidFps(120), "120 FPS should be valid");
            Assert(AppConfig.IsValidFps(360), "360 FPS should be valid");
            Assert(AppConfig.IsValidFps(29), "29 FPS now supported");
            Assert(!AppConfig.IsValidFps(0), "0 FPS should be invalid");
            Assert(!AppConfig.IsValidFps(-1), "-1 FPS should be invalid");
            Assert(AppConfig.IsValidFps(361), "361 FPS now supported");
            Assert(!AppConfig.IsValidFps(9999), "9999 FPS should be invalid");

            AssertEqual(1, AppConfig.ClampFps(-100), "Clamp low");
            AssertEqual(29, AppConfig.ClampFps(29), "Clamp boundary low");
            AssertEqual(144, AppConfig.ClampFps(144), "Clamp in range");
            AssertEqual(361, AppConfig.ClampFps(361), "Clamp boundary high");
            AssertEqual(1000, AppConfig.ClampFps(9999), "Clamp high");

            using (var engine = new FpsUnlockerEngine())
            {
                engine.TargetFps = 0;
                AssertEqual(1, engine.TargetFps, "Engine clamps below MinFps");
                engine.TargetFps = 1001;
                AssertEqual(1000, engine.TargetFps, "Engine clamps above MaxFps");
            }
        }

        private static void TestFindUniquePattern()
        {
            byte[] data = new byte[] { 0x01, 0x02, 0xAA, 0xBB, 0x03, 0x04, 0xAA, 0xBB };
            int[] pat = new int[] { 0xAA, 0xBB };
            int count;

            // Out-of-bounds checks
            AssertEqual(-1, FpsUnlockerEngine.FindUniquePattern(null, 0, 4, pat, out count), "Null data");
            AssertEqual(0, count, "Null data count");
            AssertEqual(-1, FpsUnlockerEngine.FindUniquePattern(data, -1, 4, pat, out count), "Negative start");
            AssertEqual(-1, FpsUnlockerEngine.FindUniquePattern(data, 0, 100, pat, out count), "Length overflow");
            AssertEqual(-1, FpsUnlockerEngine.FindUniquePattern(data, 0, 1, pat, out count), "Length < pattern");

            // Unique slice
            AssertEqual(2, FpsUnlockerEngine.FindUniquePattern(data, 0, 6, pat, out count), "Single match index");
            AssertEqual(1, count, "Single match count");

            // Duplicate slice
            AssertEqual(-1, FpsUnlockerEngine.FindUniquePattern(data, 0, data.Length, pat, out count), "Duplicate rejected");
            AssertEqual(2, count, "Duplicate count stops at 2");
        }

        private static void TestPeValid()
        {
            byte[] pe = BuildSyntheticPe(true, 1, 0x2010, 0x200, 0x200, -1, 0, false);
            uint rva, imgSize;
            string err;
            bool ok = FpsUnlockerEngine.ResolveFpsRvaFromBytes(pe, out rva, out imgSize, out err);
            Assert(ok, "Valid PE should succeed, err=" + err);
            AssertEqual(0x2010U, rva, "Resolved RVA");
            AssertEqual(0x4000U, imgSize, "Resolved SizeOfImage");
        }

        private static void TestPeMissingSignature()
        {
            byte[] pe = BuildSyntheticPe(true, 0, 0x2010, 0x200, 0x200, -1, 0, false);
            uint rva, imgSize;
            string err;
            bool ok = FpsUnlockerEngine.ResolveFpsRvaFromBytes(pe, out rva, out imgSize, out err);
            Assert(!ok, "Missing signature must fail");
            AssertEqual(0U, rva, "RVA must be 0 on failure");
            Assert(!string.IsNullOrEmpty(err), "Error message must be provided");
        }

        private static void TestPeDuplicateSignature()
        {
            byte[] pe = BuildSyntheticPe(true, 2, 0x2010, 0x200, 0x200, -1, 0, false);
            uint rva, imgSize;
            string err;
            bool ok = FpsUnlockerEngine.ResolveFpsRvaFromBytes(pe, out rva, out imgSize, out err);
            Assert(!ok, "Duplicate signature must fail");
            AssertEqual(0U, rva, "RVA must be 0 on duplicate");
            Assert(err != null && err.Contains("不唯一"), "Error should mention ambiguity: " + err);
        }

        private static void TestPeRvaOutsideData()
        {
            // Target RVA points into .text (0x1200) instead of .data (0x2000..0x2200)
            byte[] pe = BuildSyntheticPe(true, 1, 0x1200, 0x200, 0x200, -1, 0, false);
            uint rva, imgSize;
            string err;
            bool ok = FpsUnlockerEngine.ResolveFpsRvaFromBytes(pe, out rva, out imgSize, out err);
            Assert(!ok, "RVA outside .data must fail");
            AssertEqual(0U, rva, "RVA must be 0 when outside .data");
            Assert(err != null && err.Contains(".data"), "Error should mention .data: " + err);
        }

        private static void TestPeMissingDataSection()
        {
            byte[] pe = BuildSyntheticPe(false, 1, 0x2010, 0, 0, -1, 0, false);
            uint rva, imgSize;
            string err;
            bool ok = FpsUnlockerEngine.ResolveFpsRvaFromBytes(pe, out rva, out imgSize, out err);
            Assert(!ok, "Missing .data section must fail");
            AssertEqual(0U, rva, "RVA must be 0 when .data is missing");
        }

        private static void TestPeRvaInBss()
        {
            // .data virtual size is 0x400, raw size is only 0x100; target RVA 0x2200 is inside VSize (BSS) but outside RawSize
            byte[] pe = BuildSyntheticPe(true, 1, 0x2200, 0x400, 0x100, -1, 0, false);
            uint rva, imgSize;
            string err;
            bool ok = FpsUnlockerEngine.ResolveFpsRvaFromBytes(pe, out rva, out imgSize, out err);
            Assert(!ok, "RVA in BSS (outside raw file bounds) must fail");
            AssertEqual(0U, rva, "RVA must be 0 when in BSS");
        }

        private static void TestPeInvalidInitialValue()
        {
            foreach (int badVal in new int[] { 0, 60, 120, -2 })
            {
                byte[] pe = BuildSyntheticPe(true, 1, 0x2010, 0x200, 0x200, badVal, 0, false);
                uint rva, imgSize;
                string err;
                bool ok = FpsUnlockerEngine.ResolveFpsRvaFromBytes(pe, out rva, out imgSize, out err);
                Assert(!ok, "Initial value " + badVal + " must be rejected");
                AssertEqual(0U, rva, "RVA must be 0 on invalid initial value");
                Assert(err != null && err.Contains("预期 -1"), "Error should report unexpected initial value: " + err);
            }
        }

        private static void TestPeOverflowingDisp()
        {
            byte[] peNeg = BuildSyntheticPe(true, 1, 0x2010, 0x200, 0x200, -1, -0x50000, true);
            uint rva, imgSize;
            string err;
            Assert(!FpsUnlockerEngine.ResolveFpsRvaFromBytes(peNeg, out rva, out imgSize, out err), "Negative RVA must fail");
            AssertEqual(0U, rva, "RVA must be 0 on negative RVA");

            byte[] peHuge = BuildSyntheticPe(true, 1, 0x2010, 0x200, 0x200, -1, 0x70000000, true);
            Assert(!FpsUnlockerEngine.ResolveFpsRvaFromBytes(peHuge, out rva, out imgSize, out err), "Out-of-image RVA must fail");
            AssertEqual(0U, rva, "RVA must be 0 on out-of-image RVA");
        }

        private static void TestPeInvalidHeader()
        {
            uint rva, imgSize;
            string err;
            Assert(!FpsUnlockerEngine.ResolveFpsRvaFromBytes(new byte[16], out rva, out imgSize, out err), "Truncated buffer");
            AssertEqual(0U, rva, "RVA 0");
            Assert(!FpsUnlockerEngine.ResolveFpsRvaFromBytes(new byte[0x400], out rva, out imgSize, out err), "Zeroed buffer");
            AssertEqual(0U, rva, "RVA 0");
        }

        private static void TestNoStaleStateOnFailure()
        {
            byte[] validPe = BuildSyntheticPe(true, 1, 0x2010, 0x200, 0x200, -1, 0, false);
            byte[] invalidPe = BuildSyntheticPe(true, 1, 0x2010, 0x200, 0x200, 60, 0, false);

            uint rva, imgSize;
            string err;
            Assert(FpsUnlockerEngine.ResolveFpsRvaFromBytes(validPe, out rva, out imgSize, out err), "First scan succeeds");
            AssertEqual(0x2010U, rva, "First scan RVA");

            // Passing the same out variable into a failing scan must clear it back to 0
            Assert(!FpsUnlockerEngine.ResolveFpsRvaFromBytes(invalidPe, out rva, out imgSize, out err), "Second scan fails");
            AssertEqual(0U, rva, "Failed scan must not preserve prior RVA");
            AssertEqual(0U, imgSize, "Failed scan must not preserve prior imageSize");

            using (var engine = new FpsUnlockerEngine())
            {
                string startErr;
                bool started = engine.StartGameAndUnlock(@"Z:\nonexistent\PetitPlanet.exe", "", out startErr);
                Assert(!started, "Invalid path start must fail");
                Assert(!engine.IsInitialized, "Engine must not be marked initialized on failure");
                AssertEqual(0U, engine.ActiveFpsRva, "ActiveFpsRva must remain 0 on failure");
            }
        }

        private static void TestComputeTargetAddress()
        {
            IntPtr addr;
            Assert(FpsUnlockerEngine.TryComputeTargetAddress(0x180000000L, 0x2000000U, 0x1E01E60U, out addr), "Valid address");
            AssertEqual(0x181E01E60L, addr.ToInt64(), "Computed address value");

            // Exact upper boundary (rva + 4 == moduleSize) succeeds; rva + 4 > moduleSize fails
            Assert(FpsUnlockerEngine.TryComputeTargetAddress(0x100000L, 0x1000U, 0xFFCU, out addr), "Exact upper boundary");
            Assert(!FpsUnlockerEngine.TryComputeTargetAddress(0x100000L, 0x1000U, 0xFFDU, out addr), "Past upper boundary");
            AssertEqual(IntPtr.Zero, addr, "Zero addr on out of bounds");

            // Zero/negative base or zero size
            Assert(!FpsUnlockerEngine.TryComputeTargetAddress(0L, 0x1000U, 0x100U, out addr), "Zero base");
            Assert(!FpsUnlockerEngine.TryComputeTargetAddress(-1L, 0x1000U, 0x100U, out addr), "Negative base");
            Assert(!FpsUnlockerEngine.TryComputeTargetAddress(0x100000L, 0U, 0x100U, out addr), "Zero moduleSize");

            // 64-bit signed overflow
            Assert(!FpsUnlockerEngine.TryComputeTargetAddress(long.MaxValue - 2L, 0x1000U, 0x100U, out addr), "Address overflow");
            AssertEqual(IntPtr.Zero, addr, "Zero addr on overflow");
        }

        private static void TestConfigMissingFile()
        {
            string tempDir = Path.Combine(Path.GetTempPath(), "pp_fps_test_" + Guid.NewGuid().ToString("N"));
            try
            {
                string cfgPath = Path.Combine(tempDir, "config.ini");
                string warn;
                AppConfig cfg = AppConfig.Load(cfgPath, out warn);
                AssertEqual(AppConfig.DefaultFps, cfg.TargetFps, "Default FPS");
                Assert(cfg.MinimizeOnLaunch, "Default MinimizeOnLaunch");
                Assert(cfg.MinimizeToTrayOnClose, "Default MinimizeToTrayOnClose");
                Assert(warn == null, "Missing config should not warn");
            }
            finally
            {
                TryDeleteDirectory(tempDir);
            }
        }

        private static void TestConfigRoundTripSpecialChars()
        {
            string tempDir = Path.Combine(Path.GetTempPath(), "pp_fps_test_" + Guid.NewGuid().ToString("N"));
            try
            {
                string cfgPath = Path.Combine(tempDir, "config.ini");
                string specialPath = @"C:\测试目录 (星布谷地) [PC]\PetitPlanet Game\PetitPlanet.exe";
                string specialArgs = "-popupwindow -screen-width 1920";

                var cfg = new AppConfig
                {
                    GamePath = specialPath,
                    TargetFps = 165,
                    MinimizeOnLaunch = false,
                    MinimizeToTrayOnClose = true,
                    LaunchArgs = specialArgs
                };

                string err;
                Assert(cfg.Save(cfgPath, out err), "Save should succeed: " + err);
                Assert(File.Exists(cfgPath), "config.ini should exist");
                Assert(!File.Exists(cfgPath + ".tmp"), "No leftover .tmp file after atomic save");

                string warn;
                AppConfig loaded = AppConfig.Load(cfgPath, out warn);
                Assert(warn == null, "Clean config should have no warning: " + warn);
                AssertEqual(specialPath, loaded.GamePath, "GamePath round-trip");
                AssertEqual(165, loaded.TargetFps, "TargetFps round-trip");
                AssertEqual(false, loaded.MinimizeOnLaunch, "MinimizeOnLaunch round-trip");
                AssertEqual(true, loaded.MinimizeToTrayOnClose, "MinimizeToTrayOnClose round-trip");
                AssertEqual(specialArgs, loaded.LaunchArgs, "LaunchArgs round-trip");
            }
            finally
            {
                TryDeleteDirectory(tempDir);
            }
        }

        private static void TestConfigCorruptedRecovery()
        {
            string tempDir = Path.Combine(Path.GetTempPath(), "pp_fps_test_" + Guid.NewGuid().ToString("N"));
            try
            {
                Directory.CreateDirectory(tempDir);
                string cfgPath = Path.Combine(tempDir, "config.ini");
                string validPath = @"C:\Games\星布谷地\PetitPlanet.exe";

                File.WriteAllText(cfgPath,
                    "# Corrupted config test\n" +
                    "NOT_A_KEY_VALUE_LINE\n" +
                    "GamePath=" + validPath + "\n" +
                    "TargetFps=9999\n" +
                    "MinimizeOnLaunch=notabool\n" +
                    "MinimizeToTrayOnClose=False\n" +
                    "LaunchArgs=-popupwindow\n",
                    Encoding.UTF8);

                string warn;
                AppConfig loaded = AppConfig.Load(cfgPath, out warn);
                Assert(!string.IsNullOrEmpty(warn), "Corrupted config should produce recovery warning");
                AssertEqual(validPath, loaded.GamePath, "Valid GamePath must be preserved");
                AssertEqual(AppConfig.DefaultFps, loaded.TargetFps, "Out-of-range FPS must fall back to default");
                AssertEqual(true, loaded.MinimizeOnLaunch, "Invalid bool must fall back to default");
                AssertEqual(false, loaded.MinimizeToTrayOnClose, "Valid MinimizeToTrayOnClose must be preserved");
                AssertEqual("-popupwindow", loaded.LaunchArgs, "Valid LaunchArgs must be preserved");
            }
            finally
            {
                TryDeleteDirectory(tempDir);
            }
        }

        private static void TestConfigSanitization()
        {
            Assert(!AppConfig.IsSafePathString("C:\\bad\npath\\a.exe"), "Newline path rejected");
            Assert(!AppConfig.IsSafePathString("C:\\bad|path\\a.exe"), "Illegal char '|' rejected");
            Assert(AppConfig.IsSafePathString(@"D:\游戏目录\星布谷地 (PC)\PetitPlanet.exe"), "Valid Chinese/space path accepted");

            string tempDir = Path.Combine(Path.GetTempPath(), "pp_fps_test_" + Guid.NewGuid().ToString("N"));
            try
            {
                string cfgPath = Path.Combine(tempDir, "config.ini");
                var cfg = new AppConfig
                {
                    GamePath = "C:\\Games\\PetitPlanet.exe\r\nTargetFps=999",
                    TargetFps = 1001,
                    LaunchArgs = "-arg1\n-arg2"
                };

                string err;
                Assert(cfg.Save(cfgPath, out err), "Save succeeds with sanitization: " + err);
                string warn;
                AppConfig loaded = AppConfig.Load(cfgPath, out warn);
                AssertEqual(AppConfig.MaxFps, loaded.TargetFps, "Saved FPS clamped to MaxFps");
                AssertEqual("-arg1-arg2", loaded.LaunchArgs, "Newlines stripped from LaunchArgs");
            }
            finally
            {
                TryDeleteDirectory(tempDir);
            }
        }

        // =====================================================================
        // New Tests 1-12: PE Parsing
        // =====================================================================

        private static void TestPe32Rejected()
        {
            byte[] pe = BuildSyntheticPe(true, 1, 0x2010, 0x200, 0x200, -1, 0, false);
            WriteUInt16(pe, 0x80 + 24, 0x010B); // PE32 magic instead of PE32+ (0x020B)

            uint rva, imgSize;
            string err;
            bool ok = FpsUnlockerEngine.ResolveFpsRvaFromBytes(pe, out rva, out imgSize, out err);
            Assert(!ok, "PE32 (0x010B) must be rejected");
            AssertEqual(0U, rva, "RVA must be 0");
            AssertEqual(0U, imgSize, "imageSize must be 0");
            Assert(!string.IsNullOrEmpty(err), "Error must be non-empty");
        }

        private static void TestPeNonAmd64MachineRejected()
        {
            foreach (ushort badMachine in new ushort[] { 0x014C, 0xAA64, 0x0000 })
            {
                byte[] pe = BuildSyntheticPe(true, 1, 0x2010, 0x200, 0x200, -1, 0, false);
                WriteUInt16(pe, 0x80 + 4, badMachine);

                uint rva, imgSize;
                string err;
                bool ok = FpsUnlockerEngine.ResolveFpsRvaFromBytes(pe, out rva, out imgSize, out err);
                Assert(!ok, string.Format("Machine 0x{0:X4} must be rejected", badMachine));
                AssertEqual(0U, rva, "RVA must be 0");
                AssertEqual(0U, imgSize, "imageSize must be 0");
                Assert(!string.IsNullOrEmpty(err), "Error must be non-empty");
            }
        }

        private static void TestPeInvalidOptionalMagicRejected()
        {
            foreach (ushort badMagic in new ushort[] { 0x1234, 0x0000, 0x0107 })
            {
                byte[] pe = BuildSyntheticPe(true, 1, 0x2010, 0x200, 0x200, -1, 0, false);
                WriteUInt16(pe, 0x80 + 24, badMagic);

                uint rva, imgSize;
                string err;
                bool ok = FpsUnlockerEngine.ResolveFpsRvaFromBytes(pe, out rva, out imgSize, out err);
                Assert(!ok, string.Format("Optional magic 0x{0:X4} must be rejected", badMagic));
                AssertEqual(0U, rva, "RVA must be 0");
                AssertEqual(0U, imgSize, "imageSize must be 0");
                Assert(!string.IsNullOrEmpty(err), "Error must be non-empty");
            }
        }

        private static void TestPeDuplicateTextSectionRejected()
        {
            byte[] pe = BuildSyntheticPe(true, 1, 0x2010, 0x200, 0x200, -1, 0, false);
            // Add a 3rd section named ".text"
            WriteUInt16(pe, 0x80 + 6, 3);
            int secOff = 0x80 + 24 + 0xF0;
            WriteSectionHeader(pe, secOff + 80, ".text", 0x100, 0x3000, 0x100, 0x900);

            uint rva, imgSize;
            string err;
            bool ok = FpsUnlockerEngine.ResolveFpsRvaFromBytes(pe, out rva, out imgSize, out err);
            Assert(!ok, "Duplicate .text section must be rejected");
            AssertEqual(0U, rva, "RVA must be 0");
            AssertEqual(0U, imgSize, "imageSize must be 0");
            Assert(!string.IsNullOrEmpty(err), "Error must be non-empty");
        }

        private static void TestPeDuplicateDataSectionRejected()
        {
            byte[] pe = BuildSyntheticPe(true, 1, 0x2010, 0x200, 0x200, -1, 0, false);
            // Add a 3rd section named ".data"
            WriteUInt16(pe, 0x80 + 6, 3);
            int secOff = 0x80 + 24 + 0xF0;
            WriteSectionHeader(pe, secOff + 80, ".data", 0x100, 0x3000, 0x100, 0x900);

            uint rva, imgSize;
            string err;
            bool ok = FpsUnlockerEngine.ResolveFpsRvaFromBytes(pe, out rva, out imgSize, out err);
            Assert(!ok, "Duplicate .data section must be rejected");
            AssertEqual(0U, rva, "RVA must be 0");
            AssertEqual(0U, imgSize, "imageSize must be 0");
            Assert(!string.IsNullOrEmpty(err), "Error must be non-empty");
        }

        private static void TestPeAbnormalSectionCountRejected()
        {
            foreach (ushort badCount in new ushort[] { 0, 97, 0xFFFF })
            {
                byte[] pe = BuildSyntheticPe(true, 1, 0x2010, 0x200, 0x200, -1, 0, false);
                WriteUInt16(pe, 0x80 + 6, badCount);

                uint rva, imgSize;
                string err;
                bool ok = FpsUnlockerEngine.ResolveFpsRvaFromBytes(pe, out rva, out imgSize, out err);
                Assert(!ok, string.Format("Section count {0} must be rejected", badCount));
                AssertEqual(0U, rva, "RVA must be 0");
                AssertEqual(0U, imgSize, "imageSize must be 0");
                Assert(!string.IsNullOrEmpty(err), "Error must be non-empty");
            }
        }

        private static void TestPeOutOfBoundsSectionTableRejected()
        {
            // Case 1: secTableEnd > data.Length (numSections = 50 -> secTableEnd = 0x188 + 2000 > pe.Length)
            byte[] pe1 = BuildSyntheticPe(true, 1, 0x2010, 0x200, 0x200, -1, 0, false);
            WriteUInt16(pe1, 0x80 + 6, 50);
            uint rva, imgSize;
            string err;
            Assert(!FpsUnlockerEngine.ResolveFpsRvaFromBytes(pe1, out rva, out imgSize, out err), "secTableEnd > data.Length must fail");
            AssertEqual(0U, rva, "RVA 0");
            AssertEqual(0U, imgSize, "imgSize 0");
            Assert(!string.IsNullOrEmpty(err), "Error must be non-empty");

            // Case 2: optHeaderSize < 0x70
            byte[] pe2 = BuildSyntheticPe(true, 1, 0x2010, 0x200, 0x200, -1, 0, false);
            WriteUInt16(pe2, 0x80 + 20, 0x60);
            Assert(!FpsUnlockerEngine.ResolveFpsRvaFromBytes(pe2, out rva, out imgSize, out err), "optHeaderSize < 0x70 must fail");
            AssertEqual(0U, rva, "RVA 0");
            AssertEqual(0U, imgSize, "imgSize 0");
            Assert(!string.IsNullOrEmpty(err), "Error must be non-empty");
        }

        private static void TestPeDataVirtualRangeExceedsImageRejected()
        {
            // Case 1: dataVa = 0x2000, imageSize = 0x4000; set dataVSize = 0x2001 so dataVa + dataVSize = 0x4001 > 0x4000
            byte[] pe = BuildSyntheticPe(true, 1, 0x2010, 0x2001, 0x200, -1, 0, false);

            uint rva, imgSize;
            string err;
            bool ok = FpsUnlockerEngine.ResolveFpsRvaFromBytes(pe, out rva, out imgSize, out err);
            Assert(!ok, ".data virtual range exceeding SizeOfImage must be rejected");
            AssertEqual(0U, rva, "RVA must be 0");
            AssertEqual(0U, imgSize, "imageSize must be 0");
            Assert(!string.IsNullOrEmpty(err), "Error must be non-empty");

            // Case 2: Overlapping .text and .data in virtual address space (textVa + textVSize > dataVa)
            byte[] peVirtOverlap = BuildSyntheticPe(true, 1, 0x2010, 0x200, 0x200, -1, 0, false);
            int secOff = 0x80 + 24 + 0xF0;
            WriteSectionHeader(peVirtOverlap, secOff, ".text", 0x1200, 0x1000, 0x400, 0x400);
            Assert(!FpsUnlockerEngine.ResolveFpsRvaFromBytes(peVirtOverlap, out rva, out imgSize, out err),
                "Overlapping .text/.data virtual ranges must be rejected");
            AssertEqual(0U, rva, "RVA must be 0 on virtual overlap");
            AssertEqual(0U, imgSize, "imageSize must be 0 on virtual overlap");
            Assert(!string.IsNullOrEmpty(err), "Error must be non-empty on virtual overlap");

            // Case 3: Identical virtual address space (.text and .data both at VA 0x1000) with -1 in shared range
            byte[] peSameVa = BuildSyntheticPe(true, 1, 0x1100, 0x400, 0x200, -1, 0, false);
            WriteSectionHeader(peSameVa, secOff + 40, ".data", 0x400, 0x1000, 0x200, 0x800);
            WriteInt32(peSameVa, 0x900, -1);
            Assert(!FpsUnlockerEngine.ResolveFpsRvaFromBytes(peSameVa, out rva, out imgSize, out err),
                "Shared .text/.data virtual range must be rejected");
            AssertEqual(0U, rva, "RVA must be 0 on shared virtual range");
            AssertEqual(0U, imgSize, "imageSize must be 0 on shared virtual range");
            Assert(!string.IsNullOrEmpty(err), "Error must be non-empty on shared virtual range");

            // Case 4: Overlapping .text and .data in raw file space (textRaw + textRawSize > dataRaw)
            byte[] peRawOverlap = BuildSyntheticPe(true, 1, 0x2010, 0x200, 0x200, -1, 0, false);
            WriteSectionHeader(peRawOverlap, secOff, ".text", 0x400, 0x1000, 0x480, 0x400);
            Assert(!FpsUnlockerEngine.ResolveFpsRvaFromBytes(peRawOverlap, out rva, out imgSize, out err),
                "Overlapping .text/.data raw file ranges must be rejected");
            AssertEqual(0U, rva, "RVA must be 0 on raw overlap");
            AssertEqual(0U, imgSize, "imageSize must be 0 on raw overlap");
            Assert(!string.IsNullOrEmpty(err), "Error must be non-empty on raw overlap");
        }

        private static void TestPeSignatureAtTextEndBoundary()
        {
            const uint textVa = 0x1000;
            const uint textRaw = 0x400;
            const uint textSize = 0x400;
            int patLen = FpsUnlockerEngine.PrimaryPattern.Length;

            // Exact end of .text: match starts at textRaw + scanLength - patLen -> ACCEPTED
            byte[] peAccept = BuildSyntheticPe(true, 0, 0x2010, 0x200, 0x200, -1, 0, false);
            int exactRawPos = (int)textRaw + (int)textSize - patLen;
            WritePatternAt(peAccept, exactRawPos, textVa, textRaw, 0x2010);

            uint rva, imgSize;
            string err;
            bool okAccept = FpsUnlockerEngine.ResolveFpsRvaFromBytes(peAccept, out rva, out imgSize, out err);
            Assert(okAccept, "Signature flush at end of .text must be ACCEPTED, err=" + err);
            AssertEqual(0x2010U, rva, "Exact RVA on boundary accept");
            AssertEqual(0x4000U, imgSize, "SizeOfImage on boundary accept");

            // 1 byte past .text raw/virtual boundary: starts at textRaw + scanLength - patLen + 1 -> REJECTED
            // (We ensure .data starts further away at 0x900 so writing 1 byte past .text does not touch .data)
            byte[] peReject = new byte[0xB00];
            Array.Copy(peAccept, 0, peReject, 0, 0x400);
            int secOff = 0x80 + 24 + 0xF0;
            WriteSectionHeader(peReject, secOff, ".text", textSize, textVa, textSize, textRaw);
            WriteSectionHeader(peReject, secOff + 40, ".data", 0x200, 0x2000, 0x200, 0x900);
            WriteInt32(peReject, 0x910, -1);
            WritePatternAt(peReject, exactRawPos + 1, textVa, textRaw, 0x2010);

            bool okReject = FpsUnlockerEngine.ResolveFpsRvaFromBytes(peReject, out rva, out imgSize, out err);
            Assert(!okReject, "Signature 1 byte past .text end must be REJECTED");
            AssertEqual(0U, rva, "RVA must be 0 when 1 byte past .text");
            AssertEqual(0U, imgSize, "imageSize must be 0 when 1 byte past .text");
            Assert(!string.IsNullOrEmpty(err), "Error must be non-empty");

            // Also verify 1 byte past VirtualSize when RawSize > VirtualSize (FileAlignment padding)
            byte[] peVSizeReject = BuildSyntheticPe(true, 0, 0x2010, 0x200, 0x200, -1, 0, false);
            WriteSectionHeader(peVSizeReject, secOff, ".text", textSize - 1, textVa, textSize, textRaw);
            WritePatternAt(peVSizeReject, exactRawPos, textVa, textRaw, 0x2010);
            Assert(!FpsUnlockerEngine.ResolveFpsRvaFromBytes(peVSizeReject, out rva, out imgSize, out err),
                "Signature 1 byte past .text VirtualSize must be REJECTED");
            AssertEqual(0U, rva, "RVA 0 when past VirtualSize");
        }

        private static void TestPeDataFlushAgainstEofBoundary()
        {
            // .data Raw = 0x800, RawSize = 0x200, file length = 0xA00 (flush against EOF)
            uint targetAtEof = 0x2000U + 0x200U - 4U; // 0x21FC -> file offset 0x9FC..0x9FF
            byte[] peAccept = BuildSyntheticPe(true, 1, targetAtEof, 0x200, 0x200, -1, 0, false);
            AssertEqual(0xA00, peAccept.Length, "Test fixture assumes .data ends exactly at EOF");

            uint rva, imgSize;
            string err;
            bool okAccept = FpsUnlockerEngine.ResolveFpsRvaFromBytes(peAccept, out rva, out imgSize, out err);
            Assert(okAccept, "Target 4 bytes flush against .data EOF must be ACCEPTED, err=" + err);
            AssertEqual(targetAtEof, rva, "Exact RVA at EOF");
            AssertEqual(0x4000U, imgSize, "SizeOfImage at EOF");

            // 1 byte shorter: either file truncated by 1 byte OR target shifted +1 past EOF/dataRawSize
            byte[] peTruncated = new byte[peAccept.Length - 1];
            Array.Copy(peAccept, peTruncated, peTruncated.Length);
            bool okTruncated = FpsUnlockerEngine.ResolveFpsRvaFromBytes(peTruncated, out rva, out imgSize, out err);
            Assert(!okTruncated, "PE 1 byte shorter than .data end must be REJECTED");
            AssertEqual(0U, rva, "RVA must be 0 when truncated");
            AssertEqual(0U, imgSize, "imageSize must be 0 when truncated");
            Assert(!string.IsNullOrEmpty(err), "Error must be non-empty");

            // Target 1 byte past .data raw end (within virtual .data size 0x204) -> REJECTED
            byte[] peOnePast = BuildSyntheticPe(true, 1, targetAtEof + 1U, 0x204, 0x200, -1, 0, false);
            bool okOnePast = FpsUnlockerEngine.ResolveFpsRvaFromBytes(peOnePast, out rva, out imgSize, out err);
            Assert(!okOnePast, "Target 1 byte past .data raw EOF must be REJECTED");
            AssertEqual(0U, rva, "RVA must be 0 when 1 byte past .data raw");
            AssertEqual(0U, imgSize, "imageSize must be 0");
            Assert(!string.IsNullOrEmpty(err), "Error must be non-empty");
        }

        private static void TestPeNegativeAndOverflowRvaRejected()
        {
            uint rva, imgSize;
            string err;

            // Negative displacement leading to candidateRvaSigned <= 0
            byte[] peNeg = BuildSyntheticPe(true, 1, 0x2010, 0x200, 0x200, -1, -0x5000, true);
            Assert(!FpsUnlockerEngine.ResolveFpsRvaFromBytes(peNeg, out rva, out imgSize, out err), "Negative RVA rejected");
            AssertEqual(0U, rva, "RVA 0");
            AssertEqual(0U, imgSize, "imgSize 0");
            Assert(!string.IsNullOrEmpty(err), "Non-empty error");

            // Maximum positive disp (int.MaxValue -> uint overflow if unchecked)
            byte[] peMaxDisp = BuildSyntheticPe(true, 1, 0x2010, 0x200, 0x200, -1, int.MaxValue, true);
            Assert(!FpsUnlockerEngine.ResolveFpsRvaFromBytes(peMaxDisp, out rva, out imgSize, out err), "int.MaxValue disp rejected");
            AssertEqual(0U, rva, "RVA 0");
            AssertEqual(0U, imgSize, "imgSize 0");
            Assert(!string.IsNullOrEmpty(err), "Non-empty error");

            // candidateRva + 4 > SizeOfImage (SizeOfImage = 0x2200, dataVa = 0x2000, dataVSize = 0x200, target = 0x21FD)
            byte[] peEdge = BuildSyntheticPe(true, 1, 0x21FD, 0x200, 0x200, -1, 0, false);
            WriteUInt32(peEdge, 0x80 + 24 + 0x38, 0x2200);
            Assert(!FpsUnlockerEngine.ResolveFpsRvaFromBytes(peEdge, out rva, out imgSize, out err), "candidateRva + 4 > SizeOfImage rejected");
            AssertEqual(0U, rva, "RVA 0");
            AssertEqual(0U, imgSize, "imgSize 0");
            Assert(!string.IsNullOrEmpty(err), "Non-empty error");
        }

        private static void TestPeRandomMalformedFuzz()
        {
            var rng = new Random(12345);
            byte[] baseValid = BuildSyntheticPe(true, 1, 0x2010, 0x200, 0x200, -1, 0, false);

            // 150 completely random buffers of sizes 0..2048
            for (int i = 0; i < 150; i++)
            {
                int len = i == 0 ? 0 : rng.Next(1, 2049);
                byte[] buf = new byte[len];
                rng.NextBytes(buf);

                uint rva, imgSize;
                string err;
                bool ok = FpsUnlockerEngine.ResolveFpsRvaFromBytes(buf, out rva, out imgSize, out err);
                Assert(!ok, "Random buffer #" + i + " should not succeed");
                AssertEqual(0U, rva, "Random buffer RVA must be 0");
                AssertEqual(0U, imgSize, "Random buffer imageSize must be 0");
                Assert(!string.IsNullOrEmpty(err), "Random buffer must produce non-empty error");
            }

            // 100 header/section-mutated buffers based on a valid PE
            for (int i = 0; i < 100; i++)
            {
                byte[] mutated = (byte[])baseValid.Clone();
                int mutations = rng.Next(1, 8);
                for (int m = 0; m < mutations; m++)
                {
                    int pos = rng.Next(0, mutated.Length);
                    mutated[pos] = (byte)rng.Next(0, 256);
                }

                uint rva, imgSize;
                string err;
                bool ok = FpsUnlockerEngine.ResolveFpsRvaFromBytes(mutated, out rva, out imgSize, out err);
                if (!ok)
                {
                    AssertEqual(0U, rva, "Failed mutated PE RVA must be 0");
                    AssertEqual(0U, imgSize, "Failed mutated PE imageSize must be 0");
                    Assert(!string.IsNullOrEmpty(err), "Failed mutated PE must provide non-empty error");
                }
            }
        }

        // =====================================================================
        // New Tests 13-18: Process & Thread Lifecycle
        // =====================================================================

        private sealed class FakeProcessBackend : IProcessBackend
        {
            private int _nextHandle = 1000;
            private readonly object _sync = new object();
            private readonly Dictionary<IntPtr, bool> _closedHandles = new Dictionary<IntPtr, bool>();

            public uint NextProcessId = 50000;
            public DateTime? NextStartTimeUtc = new DateTime(2026, 12, 4, 12, 0, 0, DateTimeKind.Utc);
            public int StartTimeWin32Error = 0;
            public IntPtr ModuleBase = new IntPtr(0x180000000L);
            public uint ModuleSize = 0x2000000U;
            public uint ExpectedImageSize = 0x2000000U;
            public bool ModuleLoaded = true;
            public volatile bool ProcessExited = false;
            public volatile bool ReadSucceeds = true;
            public volatile bool WriteSucceeds = true;
            public bool IgnoreWrite;
            public int ReadWin32Error = 5;
            public int WriteWin32Error = 5;
            public int CurrentMemoryFps = -1;
            public Exception ReadException = null;
            public ManualResetEvent BlockReadGate = null;
            public ManualResetEvent ReadEnteredSignal = null;
            public int ReadCallCount;
            public int WriteCallCount;
            public int CreateProcessCallCount, ValidateCallCount, CloseCallCount;
            public IntPtr LastWriteHandle;
            public int LastWrittenFps;
            public IntPtr LastCreatedHandle = IntPtr.Zero;

            public RunningInstanceCheckResult AlreadyRunningResult = RunningInstanceCheckResult.NotRunning;
            public string AlreadyRunningReason = null;

            public bool UseRealLaunchValidation = false;
            public IAuthenticodeVerifier AuthenticodeVerifier = null;
            public IBinaryContentInspector ContentInspector = null;
            public Action<string> OnBeforeResolveFpsRva = null;
            public Action<string> OnCreateProcessCallback = null;
            public Action OnValidate;

            public uint LastCheckedPid;
            public DateTime? LastCheckedStartTimeUtc;
            public int CheckProcessStatusByPidCallCount;
            public Func<uint, DateTime?, bool> IsProcessExitedByPidFunc;
            public Func<uint, DateTime?, ProcessCheckStatus> CheckProcessStatusByPidFunc = null;
            public Func<IntPtr, ProcessCheckStatus> CheckProcessStatusFunc;
            public int CheckProcessStatusWin32Error = NativeMethods.ERROR_INVALID_HANDLE;

            public bool ValidateLaunchTarget(
                string rawGameExePath,
                string approvedIdentity,
                out LaunchFiles files,
                out string canonicalExePath,
                out string gameDir,
                out uint fpsRva,
                out uint expectedImageSize,
                out string unityVersion,
                out bool isVerifiedUnityVersion,
                out bool requiresConfirmation,
                out string error)
            {
                Interlocked.Increment(ref ValidateCallCount);
                if (OnValidate != null) OnValidate();
                files = null;
                if (UseRealLaunchValidation)
                    return FpsUnlockerEngine.ValidateProtectedTarget(rawGameExePath, approvedIdentity, out files,
                        out canonicalExePath, out gameDir, out fpsRva, out expectedImageSize, out unityVersion,
                        out isVerifiedUnityVersion, out requiresConfirmation, out error, AuthenticodeVerifier,
                        ContentInspector, OnBeforeResolveFpsRva);

                canonicalExePath = string.IsNullOrEmpty(rawGameExePath)
                    ? @"C:\FakeGame\PetitPlanet.exe"
                    : rawGameExePath;
                gameDir = @"C:\FakeGame";
                fpsRva = 0x2010U;
                expectedImageSize = ExpectedImageSize;
                unityVersion = "2022.3.43f1 (0)";
                isVerifiedUnityVersion = true;
                requiresConfirmation = false;
                error = null;
                return true;
            }

            public RunningInstanceCheckResult CheckGameAlreadyRunning(string canonicalExePath, out string reason)
            {
                reason = AlreadyRunningReason;
                return AlreadyRunningResult;
            }

            public bool CreateProcess(
                string canonicalExePath,
                string commandLine,
                string workingDir,
                out IntPtr processHandle,
                out uint processId,
                out DateTime? processStartTimeUtc,
                out int startTimeWin32Error,
                out int win32Error,
                out string error)
            {
                Interlocked.Increment(ref CreateProcessCallCount);
                Action<string> onCreate = OnCreateProcessCallback;
                if (onCreate != null)
                    onCreate(canonicalExePath);
                int h = Interlocked.Increment(ref _nextHandle);
                processHandle = new IntPtr(h);
                lock (_sync)
                {
                    _closedHandles[processHandle] = false;
                    LastCreatedHandle = processHandle;
                }
                processId = NextProcessId++;
                processStartTimeUtc = NextStartTimeUtc;
                startTimeWin32Error = StartTimeWin32Error;
                win32Error = 0;
                error = null;
                return true;
            }

            public ProcessCheckStatus CheckProcessStatus(IntPtr processHandle, out int win32Error)
            {
                win32Error = 0;
                Func<IntPtr, ProcessCheckStatus> fn = CheckProcessStatusFunc;
                if (fn != null)
                {
                    ProcessCheckStatus res = fn(processHandle);
                    if (res == ProcessCheckStatus.CheckFailed)
                        win32Error = CheckProcessStatusWin32Error;
                    return res;
                }

                return ProcessExited ? ProcessCheckStatus.Exited : ProcessCheckStatus.Running;
            }

            public Func<ModuleResult> QueryOverride { get; set; }
            public ModuleResult QueryModule(IntPtr processHandle, uint processId, string moduleName)
            {
                var query = QueryOverride;
                if (query != null) return query();
                return ModuleLoaded ? ModuleResult.Found(ModuleBase, ModuleSize, "Fake") :
                    ModuleResult.Fail(ModuleState.Absent, "Fake");
            }

            public bool ReadMemory(
                IntPtr processHandle,
                IntPtr address,
                byte[] buffer,
                int size,
                out int bytesRead,
                out int win32Error)
            {
                Interlocked.Increment(ref ReadCallCount);

                ManualResetEvent entered = ReadEnteredSignal;
                if (entered != null)
                    entered.Set();

                ManualResetEvent gate = BlockReadGate;
                if (gate != null)
                    gate.WaitOne();

                Exception ex = ReadException;
                if (ex != null)
                    throw ex;

                if (!ReadSucceeds)
                {
                    bytesRead = 0;
                    win32Error = ReadWin32Error;
                    return false;
                }

                byte[] valBytes = BitConverter.GetBytes(CurrentMemoryFps);
                Array.Copy(valBytes, 0, buffer, 0, 4);
                bytesRead = 4;
                win32Error = 0;
                return true;
            }

            public bool WriteMemory(
                IntPtr processHandle,
                IntPtr address,
                byte[] buffer,
                int size,
                out int bytesWritten,
                out int win32Error)
            {
                LastWriteHandle = processHandle;
                Interlocked.Increment(ref WriteCallCount);
                if (!WriteSucceeds)
                {
                    bytesWritten = 0;
                    win32Error = WriteWin32Error;
                    return false;
                }

                int val = BitConverter.ToInt32(buffer, 0);
                if (!IgnoreWrite) CurrentMemoryFps = val;
                LastWrittenFps = val;
                bytesWritten = 4;
                win32Error = 0;
                return true;
            }

            public void CloseProcessHandle(IntPtr processHandle)
            {
                lock (_sync)
                {
                    Interlocked.Increment(ref CloseCallCount);
                    _closedHandles[processHandle] = true;
                }
            }

            public bool IsHandleClosed(IntPtr processHandle)
            {
                lock (_sync)
                {
                    bool closed;
                    return _closedHandles.TryGetValue(processHandle, out closed) && closed;
                }
            }

            public ProcessCheckStatus CheckProcessStatusByPid(uint processId, DateTime? expectedStartTimeUtc, out int win32Error)
            {
                win32Error = 0;
                Interlocked.Increment(ref CheckProcessStatusByPidCallCount);
                LastCheckedPid = processId;
                LastCheckedStartTimeUtc = expectedStartTimeUtc;

                if (CheckProcessStatusByPidFunc != null)
                    return CheckProcessStatusByPidFunc(processId, expectedStartTimeUtc);

                if (IsProcessExitedByPidFunc != null)
                    return IsProcessExitedByPidFunc(processId, expectedStartTimeUtc)
                        ? ProcessCheckStatus.Exited
                        : ProcessCheckStatus.Running;

                return ProcessExited ? ProcessCheckStatus.Exited : ProcessCheckStatus.Running;
            }
        }

        private static void TestLifecycleAbnormalWorkerExitNoGameExited()
        {
            // Subcase 1: consecutive read failures while process is still running
            {
                var backend = new FakeProcessBackend();
                backend.ReadSucceeds = false;
                backend.ReadWin32Error = 5;
                backend.ProcessExited = false;

                using (var engine = new FpsUnlockerEngine(backend))
                {
                    engine.FpsPollIntervalMs = 5;
                    engine.MaxConsecutiveReadErrors = 3;

                    int gameExitedCount = 0;
                    engine.GameExited += () => Interlocked.Increment(ref gameExitedCount);

                    string err;
                    Assert(engine.StartGameAndUnlock(@"C:\FakeGame\PetitPlanet.exe", "", out err), "Start should succeed: " + err);
                    Assert(WaitUntil(() => !engine.IsRunning && engine.State == EngineState.MonitoringError, 3000),
                        "Engine must reach MonitoringError on read errors");

                    AssertEqual(1, backend.ReadCallCount, "Access denied stops on first read");
                    Assert(!engine.CanRetryMonitoring && backend.WriteCallCount == 0, "Read denial cannot be retried");
                    AssertEqual(0, gameExitedCount, "GameExited must NOT fire on read failure while alive");
                    AssertEqual(EngineState.MonitoringError, engine.State, "State must be MonitoringError");
                    Assert(!engine.IsInitialized, "IsInitialized must be false");
                    AssertEqual(0U, engine.ActiveFpsRva, "ActiveFpsRva must be cleared");

                    // Launch must stay blocked while tracked game is still alive
                    backend.IsProcessExitedByPidFunc = (pid, st) => false;
                    string dupErr;
                    Assert(!engine.StartGameAndUnlock(@"C:\FakeGame\PetitPlanet.exe", "", out dupErr),
                        "Relaunch must be blocked while process is alive after MonitoringError");
                }
            }

            // Subcase 2: consecutive write failures while process is still running
            {
                var backend = new FakeProcessBackend();
                backend.WriteSucceeds = false;
                backend.WriteWin32Error = 5;
                backend.ProcessExited = false;

                using (var engine = new FpsUnlockerEngine(backend))
                {
                    engine.FpsPollIntervalMs = 5;

                    int gameExitedCount = 0;
                    engine.GameExited += () => Interlocked.Increment(ref gameExitedCount);

                    string err;
                    Assert(engine.StartGameAndUnlock(@"C:\FakeGame\PetitPlanet.exe", "", out err), "Start should succeed: " + err);
                    Assert(WaitUntil(() => !engine.IsRunning && engine.State == EngineState.MonitoringError, 3000),
                        "Engine must reach MonitoringError on write errors");
                    AssertEqual(1, backend.WriteCallCount, "Stop immediately after a failed write");
                    AssertEqual(0, gameExitedCount, "GameExited must NOT fire on write failure while alive");
                    AssertEqual(EngineState.MonitoringError, engine.State, "State must be MonitoringError");
                }
            }

            // Subcase 3: unhandled worker exception while process is still running
            {
                var backend = new FakeProcessBackend();
                backend.ReadException = new InvalidOperationException("Simulated worker fault");
                backend.ProcessExited = false;

                using (var engine = new FpsUnlockerEngine(backend))
                {
                    engine.FpsPollIntervalMs = 5;

                    int gameExitedCount = 0;
                    engine.GameExited += () => Interlocked.Increment(ref gameExitedCount);

                    string err;
                    Assert(engine.StartGameAndUnlock(@"C:\FakeGame\PetitPlanet.exe", "", out err), "Start should succeed: " + err);
                    Assert(WaitUntil(() => !engine.IsRunning && engine.State == EngineState.MonitoringError, 3000),
                        "Engine must reach MonitoringError on worker exception");
                    AssertEqual(0, gameExitedCount, "GameExited must NOT fire on worker exception");
                    AssertEqual(EngineState.MonitoringError, engine.State, "State must be MonitoringError");
                }
            }
        }

        private static void TestLifecycleUserStopNoGameExited()
        {
            var backend = new FakeProcessBackend();
            using (var engine = new FpsUnlockerEngine(backend))
            {
                engine.FpsPollIntervalMs = 20;
                int gameExitedCount = 0;
                engine.GameExited += () => Interlocked.Increment(ref gameExitedCount);

                string err;
                Assert(engine.StartGameAndUnlock(@"C:\FakeGame\PetitPlanet.exe", "", out err), "Start should succeed: " + err);
                Assert(WaitUntil(() => engine.State == EngineState.Monitoring, 3000), "Should reach Monitoring");

                bool stopped = engine.StopMonitoring();
                Assert(stopped, "StopMonitoring should join cleanly");
                AssertEqual(0, gameExitedCount, "StopMonitoring must NOT fire GameExited");
                AssertEqual(EngineState.UserStopped, engine.State, "State must be UserStopped");
                Assert(!engine.IsRunning, "Engine must not be running after StopMonitoring");
                Assert(!engine.IsInitialized, "IsInitialized must be false after StopMonitoring");
            }
        }

        private static void AssertValidSessionStateOrder(List<EngineState> transitions, EngineState finalEngineState, string context)
        {
            Assert(transitions.Count > 0, context + ": expected at least one StateChanged event");

            bool seenTerminal = false;
            for (int i = 0; i < transitions.Count; i++)
            {
                EngineState s = transitions[i];
                if (seenTerminal)
                {
                    Assert(s != EngineState.Initializing && s != EngineState.Monitoring,
                        string.Format("{0}: out-of-order state {1} appeared after terminal state (sequence: {2})",
                            context, s, FormatStateSequence(transitions)));
                }

                if (s == EngineState.GameExited || s == EngineState.UserStopped || s == EngineState.MonitoringError)
                    seenTerminal = true;
            }

            EngineState lastEventState = transitions[transitions.Count - 1];
            AssertEqual(finalEngineState, lastEventState, context + ": final engine.State must match last StateChanged event");
        }

        private static string FormatStateSequence(List<EngineState> transitions)
        {
            var sb = new StringBuilder();
            for (int i = 0; i < transitions.Count; i++)
            {
                if (i > 0)
                    sb.Append(" -> ");
                sb.Append(transitions[i]);
            }
            return sb.ToString();
        }

        private static void TestLifecycleConfirmedProcessExit()
        {
            // Subcase 1: confirmed exit detected inside active WorkerLoop
            {
                var backend = new FakeProcessBackend();
                using (var engine = new FpsUnlockerEngine(backend))
                {
                    engine.FpsPollIntervalMs = 10;
                    int gameExitedCount = 0;
                    var exitedEventSignal = new ManualResetEvent(false);
                    engine.GameExited += () =>
                    {
                        Interlocked.Increment(ref gameExitedCount);
                        exitedEventSignal.Set();
                    };

                    string err;
                    Assert(engine.StartGameAndUnlock(@"C:\FakeGame\PetitPlanet.exe", "", out err), "Start should succeed");
                    Assert(WaitUntil(() => engine.State == EngineState.Monitoring, 3000), "Should reach Monitoring");

                    backend.ProcessExited = true;
                    Assert(exitedEventSignal.WaitOne(3000), "GameExited should fire when process exit is confirmed");
                    Assert(WaitUntil(() => !engine.IsRunning, 3000), "Worker thread should finish");
                    AssertEqual(1, gameExitedCount, "GameExited must fire exactly once");
                    AssertEqual(EngineState.GameExited, engine.State, "State must be GameExited");
                    exitedEventSignal.Dispose();
                }
            }

            // Subcase 2: CheckTrackedProcessExited after MonitoringError verifying PID + StartTimeUtc
            {
                DateTime startUtc = new DateTime(2026, 12, 4, 15, 0, 0, DateTimeKind.Utc);
                var backend = new FakeProcessBackend();
                backend.NextProcessId = 77777;
                backend.NextStartTimeUtc = startUtc;
                backend.ReadSucceeds = false;
                backend.ProcessExited = false;

                using (var engine = new FpsUnlockerEngine(backend))
                {
                    engine.FpsPollIntervalMs = 5;
                    engine.MaxConsecutiveReadErrors = 2;

                    int gameExitedCount = 0;
                    engine.GameExited += () => Interlocked.Increment(ref gameExitedCount);

                    string err;
                    Assert(engine.StartGameAndUnlock(@"C:\FakeGame\PetitPlanet.exe", "", out err), "Start should succeed");
                    Assert(WaitUntil(() => !engine.IsRunning && engine.State == EngineState.MonitoringError, 3000),
                        "Should reach MonitoringError");
                    AssertEqual(0, gameExitedCount, "No GameExited yet");

                    // Simulate handle check failure so CheckTrackedProcessExited exercises PID + StartTimeUtc fallback
                    backend.CheckProcessStatusFunc = h => ProcessCheckStatus.CheckFailed;

                    // Simulate still running / Win32Exception -> returns false, stays MonitoringError
                    backend.IsProcessExitedByPidFunc = (pid, st) => false;
                    Assert(!engine.CheckTrackedProcessExited(), "Should return false when process still running");
                    AssertEqual(77777U, backend.LastCheckedPid, "Tracked PID passed to backend");
                    AssertEqual(startUtc, backend.LastCheckedStartTimeUtc.Value, "Tracked StartTimeUtc passed to backend");
                    AssertEqual(EngineState.MonitoringError, engine.State, "State remains MonitoringError");
                    AssertEqual(0, gameExitedCount, "GameExited still 0");

                    // PID reuse by itself cannot turn a failed wait into an exit notification.
                    backend.IsProcessExitedByPidFunc = (pid, st) => true;
                    Assert(!engine.CheckTrackedProcessExited() && gameExitedCount == 0 && !engine.CloseAfterExit,
                        "Require a signal from the original process even if PID lookup suggests exit");
                    backend.CheckProcessStatusWin32Error = 5;
                    int queries = backend.CheckProcessStatusByPidCallCount;
                    Assert(!engine.CheckTrackedProcessExited() && backend.CheckProcessStatusByPidCallCount == queries,
                        "No PID lookup after denied wait");
                    backend.CheckProcessStatusWin32Error = 6;
                    backend.IsProcessExitedByPidFunc = (pid, st) => {
                        backend.CheckProcessStatusFunc = h => ProcessCheckStatus.Exited;
                        return true;
                    };
                    Assert(engine.CheckTrackedProcessExited(), "Should return true on confirmed exit / StartTimeUtc mismatch");
                    AssertEqual(EngineState.GameExited, engine.State, "State transitions to GameExited");
                    AssertEqual(1, gameExitedCount, "GameExited fires once");

                    // Subsequent poll is idempotent and does not re-fire
                    Assert(engine.CheckTrackedProcessExited(), "Subsequent check returns true");
                    AssertEqual(1, gameExitedCount, "GameExited must not fire twice");
                }
            }

            // Subcase 3: Immediate exit right after launch must never emit Initializing/Monitoring after GameExited
            for (int run = 0; run < 20; run++)
            {
                var backend = new FakeProcessBackend();
                backend.ProcessExited = true;
                backend.ModuleLoaded = false;

                using (var engine = new FpsUnlockerEngine(backend))
                {
                    engine.ModulePollIntervalMs = 1;
                    engine.FpsPollIntervalMs = 1;

                    var stateLock = new object();
                    var transitions = new List<EngineState>();
                    var exitedSignal = new ManualResetEvent(false);
                    int gameExitedCount = 0;

                    engine.StateChanged += s =>
                    {
                        lock (stateLock)
                        {
                            transitions.Add(s);
                        }
                    };
                    engine.GameExited += () =>
                    {
                        Interlocked.Increment(ref gameExitedCount);
                        exitedSignal.Set();
                    };

                    string err;
                    Assert(engine.StartGameAndUnlock(@"C:\FakeGame\PetitPlanet.exe", "", out err),
                        "Immediate exit run " + run + " start failed: " + err);
                    Assert(exitedSignal.WaitOne(3000), "Immediate exit run " + run + " GameExited did not fire");
                    Assert(WaitUntil(() => !engine.IsRunning, 3000), "Immediate exit run " + run + " worker still alive");
                    AssertEqual(1, gameExitedCount, "Immediate exit run " + run + " GameExited count");
                    AssertEqual(EngineState.GameExited, engine.State, "Immediate exit run " + run + " final state");

                    lock (stateLock)
                    {
                        AssertValidSessionStateOrder(transitions, engine.State, "ImmediateExit#" + run);
                    }

                    exitedSignal.Dispose();
                }
            }
        }

        private static void TestLifecycleRapidStopStartCycles()
        {
            var backend = new FakeProcessBackend();
            using (var engine = new FpsUnlockerEngine(backend))
            {
                engine.FpsPollIntervalMs = 10;
                engine.ModulePollIntervalMs = 5;
                int gameExitedCount = 0;
                var stateLock = new object();
                var cycleTransitions = new List<EngineState>();

                engine.GameExited += () => Interlocked.Increment(ref gameExitedCount);
                engine.StateChanged += s =>
                {
                    lock (stateLock)
                    {
                        cycleTransitions.Add(s);
                    }
                };

                for (int cycle = 0; cycle < 5; cycle++)
                {
                    lock (stateLock)
                    {
                        cycleTransitions.Clear();
                    }

                    string err;
                    Assert(engine.StartGameAndUnlock(@"C:\FakeGame\PetitPlanet.exe", "", out err),
                        "Cycle " + cycle + " start failed: " + err);

                    if ((cycle % 2) == 0)
                        Assert(WaitUntil(() => engine.State == EngineState.Monitoring, 3000), "Cycle " + cycle + " monitoring");

                    bool stopped = engine.StopMonitoring();
                    Assert(stopped, "Cycle " + cycle + " StopMonitoring failed");
                    Assert(!engine.IsRunning, "Cycle " + cycle + " still running after Stop");
                    AssertEqual(EngineState.UserStopped, engine.State, "Cycle " + cycle + " state");

                    lock (stateLock)
                    {
                        AssertValidSessionStateOrder(cycleTransitions, engine.State, "RapidCycle#" + cycle);
                    }
                }

                // Final session must start and apply FPS normally
                lock (stateLock)
                {
                    cycleTransitions.Clear();
                }

                engine.TargetFps = 165;
                string finalErr;
                Assert(engine.StartGameAndUnlock(@"C:\FakeGame\PetitPlanet.exe", "", out finalErr),
                    "Final start after 5 rapid cycles failed: " + finalErr);
                Assert(WaitUntil(() => engine.State == EngineState.Monitoring && backend.LastWrittenFps == 165, 3000),
                    "Final session did not apply TargetFps");
                Assert(engine.IsInitialized, "Final session must be initialized");
                Assert(engine.StopMonitoring(), "Final StopMonitoring failed");
                AssertEqual(0, gameExitedCount, "User stops must never fire GameExited");

                lock (stateLock)
                {
                    AssertValidSessionStateOrder(cycleTransitions, engine.State, "RapidFinalCycle");
                }
            }
        }

        private static void TestLifecycleOldSessionCannotMutateNewSession()
        {
            var backend = new FakeProcessBackend();
            using (var blockGate = new ManualResetEvent(false))
            using (var readEntered = new ManualResetEvent(false))
            using (var engine = new FpsUnlockerEngine(backend))
            {
                engine.JoinTimeoutMs = 50;
                engine.FpsPollIntervalMs = 10;

                int gameExitedCount = 0;
                int errorStatusCount = 0;
                engine.GameExited += () => Interlocked.Increment(ref gameExitedCount);
                engine.StatusChanged += (msg, isErr) =>
                {
                    if (isErr)
                        Interlocked.Increment(ref errorStatusCount);
                };

                backend.BlockReadGate = blockGate;
                backend.ReadEnteredSignal = readEntered;

                string err;
                Assert(engine.StartGameAndUnlock(@"C:\FakeGame\PetitPlanet.exe", "", out err), "Session 1 start failed");
                Assert(readEntered.WaitOne(3000), "Session 1 did not enter ReadMemory");
                Assert(WaitUntil(() => engine.State == EngineState.Monitoring, 3000), "Session 1 did not enter Monitoring");

                // StopMonitoring times out while Session 1 is dangling in ReadMemory
                bool joined = engine.StopMonitoring();
                Assert(!joined, "StopMonitoring should time out while ReadMemory is blocked");
                AssertEqual(EngineState.UserStopped, engine.State, "State should be UserStopped on timeout");

                // Cannot start Session 2 while Session 1 dangling thread is still alive
                string overlapErr;
                Assert(!engine.StartGameAndUnlock(@"C:\FakeGame\PetitPlanet.exe", "", out overlapErr),
                    "Must refuse Session 2 while dangling Session 1 thread is alive");

                // Unblock Session 1 and make it look like its process exited -> stale finally must NOT fire GameExited or mutate state
                backend.BlockReadGate = null;
                backend.ReadEnteredSignal = null;
                backend.ProcessExited = true;
                blockGate.Set();

                Assert(WaitUntil(() => !engine.IsRunning, 3000), "Dangling Session 1 should finish after unblock");
                Thread.Sleep(50);
                AssertEqual(0, gameExitedCount, "Stale Session 1 must NOT fire GameExited after timeout invalidation");
                AssertEqual(EngineState.UserStopped, engine.State, "Stale Session 1 must NOT overwrite UserStopped state");

                // Start Session 2 cleanly
                backend.ProcessExited = false;
                backend.CurrentMemoryFps = -1;
                engine.TargetFps = 144;
                Assert(engine.StartGameAndUnlock(@"C:\FakeGame\PetitPlanet.exe", "", out err), "Session 2 start failed: " + err);
                Assert(WaitUntil(() => engine.State == EngineState.Monitoring && backend.LastWrittenFps == 144, 3000),
                    "Session 2 must reach Monitoring and apply FPS");

                // Simulated stale Session 1 status callback (id=1) cannot fire StatusChanged while Session 2 (id=2) is active
                int errBefore = Thread.VolatileRead(ref errorStatusCount);
                engine.RaiseStatusIfSessionActive(1L, "Stale session 1 error", true);
                AssertEqual(errBefore, Thread.VolatileRead(ref errorStatusCount), "Stale Session 1 callback must be ignored");
                AssertEqual(EngineState.Monitoring, engine.State, "Session 2 state must remain Monitoring");
                AssertEqual(0x2010U, engine.ActiveFpsRva, "Session 2 ActiveFpsRva must remain intact");

                Assert(engine.StopMonitoring(), "Session 2 stop failed");
            }
        }

        private static void TestLifecycleResourcesNotFreedOnJoinTimeout()
        {
            var backend = new FakeProcessBackend();
            using (var blockGate = new ManualResetEvent(false))
            using (var readEntered = new ManualResetEvent(false))
            using (var engine = new FpsUnlockerEngine(backend))
            {
                engine.JoinTimeoutMs = 50;
                engine.FpsPollIntervalMs = 10;
                backend.BlockReadGate = blockGate;
                backend.ReadEnteredSignal = readEntered;

                string err;
                Assert(engine.StartGameAndUnlock(@"C:\FakeGame\PetitPlanet.exe", "", out err), "Start should succeed");
                Assert(readEntered.WaitOne(3000), "Worker should enter ReadMemory");
                Assert(WaitUntil(() => engine.State == EngineState.Monitoring, 3000), "Should reach Monitoring");

                ManualResetEvent stopEvent = engine.LastStopEventForTest;
                AutoResetEvent fpsEvent = engine.LastFpsChangedEventForTest;
                IntPtr procHandle = backend.LastCreatedHandle;
                Assert(stopEvent != null && fpsEvent != null && procHandle != IntPtr.Zero, "Session handles captured");

                bool joined = engine.StopMonitoring();
                Assert(!joined, "Join must time out");
                AssertEqual(0, engine.PrematureObjectDisposedCountForTest, "No ObjectDisposedException on timeout");
                Assert(!backend.IsHandleClosed(procHandle), "ProcessHandle must NOT be closed by caller on Join timeout");
                Assert(!stopEvent.SafeWaitHandle.IsClosed, "StopEvent must NOT be disposed by caller on Join timeout");
                Assert(!fpsEvent.SafeWaitHandle.IsClosed, "FpsChangedEvent must NOT be disposed by caller on Join timeout");

                // Mutating TargetFps while dangling must not cause premature disposal errors
                engine.TargetFps = 144;
                AssertEqual(0, engine.PrematureObjectDisposedCountForTest, "Still no ObjectDisposedException");

                // Unblock worker so its own finally cleans up all session resources
                backend.BlockReadGate = null;
                blockGate.Set();

                Assert(WaitUntil(() => !engine.IsRunning, 3000), "Worker must exit after unblock");
                Thread.Sleep(30);
                AssertEqual(0, engine.PrematureObjectDisposedCountForTest, "Worker exited with zero ObjectDisposedExceptions");
                Assert(backend.IsHandleClosed(procHandle), "Worker finally must close ProcessHandle");
                Assert(stopEvent.SafeWaitHandle.IsClosed, "Worker finally must dispose StopEvent");
                Assert(fpsEvent.SafeWaitHandle.IsClosed, "Worker finally must dispose FpsChangedEvent");
            }
        }

        // =====================================================================
        // New Tests 19-26: Config & Launch
        // =====================================================================

        private static void TestConfigFileReplaceSuccess()
        {
            string tempDir = Path.Combine(Path.GetTempPath(), "pp_fps_test_" + Guid.NewGuid().ToString("N"));
            try
            {
                string cfgPath = Path.Combine(tempDir, "config.ini");
                var cfg1 = new AppConfig { TargetFps = 60, GamePath = @"D:\Games\PetitPlanet.exe" };
                string err;
                Assert(cfg1.Save(cfgPath, out err), "Initial save failed: " + err);

                bool replaceInvoked = false;
                var cfg2 = new AppConfig { TargetFps = 144, GamePath = @"D:\Games\PetitPlanet.exe", LaunchArgs = "-popupwindow" };
                bool ok = AppConfig.SaveToPath(
                    cfg2,
                    cfgPath,
                    (src, dst, bak) =>
                    {
                        replaceInvoked = true;
                        File.Replace(src, dst, bak, true);
                    },
                    out err);

                Assert(ok, "File.Replace save should succeed: " + err);
                Assert(replaceInvoked, "FileReplaceFunc seam should be invoked when target exists");
                Assert(err == null, "Error should be null on success");
                AssertEqual(0, Directory.GetFiles(tempDir, "*.tmp").Length, "No leftover .tmp files");
                AssertEqual(0, Directory.GetFiles(tempDir, "*.bak").Length, "No leftover .bak files");

                string warn;
                AppConfig loaded = AppConfig.Load(cfgPath, out warn);
                Assert(warn == null, "Reload should have no warning: " + warn);
                AssertEqual(144, loaded.TargetFps, "Updated TargetFps persisted");
                AssertEqual("-popupwindow", loaded.LaunchArgs, "Updated LaunchArgs persisted");
            }
            finally
            {
                TryDeleteDirectory(tempDir);
            }
        }

        private static void TestConfigFileReplaceFailure()
        {
            string tempDir = Path.Combine(Path.GetTempPath(), "pp_fps_test_" + Guid.NewGuid().ToString("N"));
            try
            {
                string cfgPath = Path.Combine(tempDir, "config.ini");
                var cfg1 = new AppConfig { TargetFps = 60 };
                string err;
                Assert(cfg1.Save(cfgPath, out err), "Initial save failed: " + err);

                var cfg2 = new AppConfig { TargetFps = 240 };

                // Case 1: FileReplaceFunc throws IOException (not cross-volume)
                bool ok1 = AppConfig.SaveToPath(
                    cfg2,
                    cfgPath,
                    (src, dst, bak) => { throw new IOException("Simulated replace I/O failure"); },
                    out err);
                Assert(!ok1, "Failing FileReplaceFunc must return false");
                Assert(!string.IsNullOrEmpty(err), "Failing replace must report error");
                AssertEqual(0, Directory.GetFiles(tempDir, "*.tmp").Length, "No leftover .tmp after FileReplace failure");
                AssertEqual(0, Directory.GetFiles(tempDir, "*.bak").Length, "No leftover .bak after FileReplace failure");

                // Case 2: Read-only target file fails save
                FileAttributes oldAttrs = File.GetAttributes(cfgPath);
                try
                {
                    File.SetAttributes(cfgPath, oldAttrs | FileAttributes.ReadOnly);
                    bool ok2 = cfg2.Save(cfgPath, out err);
                    Assert(!ok2, "Read-only config.ini must fail Save");
                    Assert(!string.IsNullOrEmpty(err), "Read-only failure must report error");
                    AssertEqual(0, Directory.GetFiles(tempDir, "*.tmp").Length, "No leftover .tmp after read-only failure");
                    AssertEqual(0, Directory.GetFiles(tempDir, "*.bak").Length, "No leftover .bak after read-only failure");
                }
                finally
                {
                    File.SetAttributes(cfgPath, oldAttrs & ~FileAttributes.ReadOnly);
                }

                // Case 3: Locked target file fails save
                using (var lockStream = new FileStream(cfgPath, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
                {
                    bool ok3 = cfg2.Save(cfgPath, out err);
                    Assert(!ok3, "Locked config.ini must fail Save");
                    Assert(!string.IsNullOrEmpty(err), "Locked file failure must report error");
                    AssertEqual(0, Directory.GetFiles(tempDir, "*.tmp").Length, "No leftover .tmp after lock failure");
                }
            }
            finally
            {
                TryDeleteDirectory(tempDir);
            }
        }

        private static void TestConfigOriginalPreservedOnFailure()
        {
            string tempDir = Path.Combine(Path.GetTempPath(), "pp_fps_test_" + Guid.NewGuid().ToString("N"));
            try
            {
                string cfgPath = Path.Combine(tempDir, "config.ini");
                var original = new AppConfig
                {
                    GamePath = @"D:\Games\PetitPlanet.exe",
                    TargetFps = 90,
                    MinimizeOnLaunch = false,
                    MinimizeToTrayOnClose = true,
                    LaunchArgs = "-popupwindow"
                };

                string err;
                Assert(original.Save(cfgPath, out err), "Initial save failed: " + err);
                string originalText = File.ReadAllText(cfgPath, Encoding.UTF8);

                var updated = new AppConfig
                {
                    GamePath = @"E:\Other\PetitPlanet.exe",
                    TargetFps = 360,
                    MinimizeOnLaunch = true,
                    MinimizeToTrayOnClose = false,
                    LaunchArgs = "-changed"
                };

                // Failure 1: UnauthorizedAccessException before replace
                Assert(!AppConfig.SaveToPath(updated, cfgPath, (s, d, b) => { throw new UnauthorizedAccessException("Denied"); }, out err),
                    "Should fail on UnauthorizedAccessException");
                AssertEqual(originalText, File.ReadAllText(cfgPath, Encoding.UTF8), "Original config must be preserved 100% (case 1)");

                // Failure 2: Target moved to backup then exception thrown -> backup must restore original
                Assert(!AppConfig.SaveToPath(updated, cfgPath, (s, d, b) =>
                {
                    File.Move(d, b);
                    throw new IOException("Simulated mid-replace failure");
                }, out err), "Should fail on mid-replace exception");
                Assert(File.Exists(cfgPath), "Original config file must exist after backup restore");
                AssertEqual(originalText, File.ReadAllText(cfgPath, Encoding.UTF8), "Original config must be preserved 100% (case 2)");

                // Failure 3: Read-only file
                FileAttributes attrs = File.GetAttributes(cfgPath);
                try
                {
                    File.SetAttributes(cfgPath, attrs | FileAttributes.ReadOnly);
                    Assert(!updated.Save(cfgPath, out err), "Should fail on read-only file");
                }
                finally
                {
                    File.SetAttributes(cfgPath, attrs & ~FileAttributes.ReadOnly);
                }
                AssertEqual(originalText, File.ReadAllText(cfgPath, Encoding.UTF8), "Original config must be preserved 100% (case 3)");
            }
            finally
            {
                TryDeleteDirectory(tempDir);
            }
        }

        private static void TestConfigMigrationAndReadOnlyFallback()
        {
            string tempDir = Path.Combine(Path.GetTempPath(), "pp_fps_test_" + Guid.NewGuid().ToString("N"));
            try
            {
                Directory.CreateDirectory(tempDir);
                string srcPath = Path.Combine(tempDir, "portable", "config.ini");
                string dstPath = Path.Combine(tempDir, "localappdata", "config.ini");

                string err;
                var srcCfg = new AppConfig
                {
                    GamePath = @"D:\Games\PetitPlanet.exe",
                    TargetFps = 165,
                    MinimizeOnLaunch = false,
                    LaunchArgs = "-popupwindow"
                };
                Assert(srcCfg.Save(srcPath, out err), "Create source config failed: " + err);

                // 1. Migrates when destination missing
                bool migrated;
                string warn;
                Assert(AppConfig.TryMigrateConfig(srcPath, dstPath, out migrated, out warn), "Migration should succeed: " + warn);
                Assert(migrated, "migrated should be true when destination was missing");
                Assert(File.Exists(dstPath), "Destination config must exist after migration");
                Assert(File.Exists(srcPath), "Source config must remain intact");

                string loadWarn;
                AppConfig migratedCfg = AppConfig.Load(dstPath, out loadWarn);
                AssertEqual(165, migratedCfg.TargetFps, "Migrated TargetFps");
                AssertEqual("-popupwindow", migratedCfg.LaunchArgs, "Migrated LaunchArgs");

                // 2. Never overwrites existing destination
                var newerSrc = new AppConfig { TargetFps = 240 };
                Assert(newerSrc.Save(srcPath, out err), "Update source failed");
                Assert(AppConfig.TryMigrateConfig(srcPath, dstPath, out migrated, out warn), "Existing dest check should return true");
                Assert(!migrated, "migrated must be false when destination already exists");
                AppConfig destAfter = AppConfig.Load(dstPath, out loadWarn);
                AssertEqual(165, destAfter.TargetFps, "Existing destination config must never be overwritten");

                // 3. Missing source does not fail or create dest
                string missingSrc = Path.Combine(tempDir, "missing", "config.ini");
                string newDst = Path.Combine(tempDir, "newdst", "config.ini");
                Assert(AppConfig.TryMigrateConfig(missingSrc, newDst, out migrated, out warn), "Missing source returns true");
                Assert(!migrated, "Missing source does not migrate");
                Assert(!File.Exists(newDst), "Destination not created on missing source");

                // 4. Inaccessible/locked source under %TEMP% (inside user profile) does not leak user profile path
                string lockedSrc = Path.Combine(tempDir, "locked.ini");
                File.WriteAllText(lockedSrc, "TargetFps=120\n", Encoding.UTF8);
                using (var lockFs = new FileStream(lockedSrc, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
                {
                    string dstForLocked = Path.Combine(tempDir, "dst_locked", "config.ini");
                    bool okLocked = AppConfig.TryMigrateConfig(lockedSrc, dstForLocked, out migrated, out warn);
                    Assert(!okLocked, "Locked source must return false");
                    Assert(!migrated, "Locked source must not migrate");
                    Assert(!string.IsNullOrEmpty(warn), "Locked source must emit warning");
                    string userProfile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
                    if (!string.IsNullOrEmpty(userProfile))
                        Assert(warn.IndexOf(userProfile, StringComparison.OrdinalIgnoreCase) < 0, "Warning must redact user profile path: " + warn);
                }

                // 5. ResolveConfigPath: read-only portable file falls back to localAppDataPath and triggers migration
                string roPortable = Path.Combine(tempDir, "ro_portable", "config.ini");
                string fallbackDst = Path.Combine(tempDir, "fallback", "config.ini");
                Assert(new AppConfig { TargetFps = 144 }.Save(roPortable, out err), "Save roPortable failed");
                FileAttributes attrs = File.GetAttributes(roPortable);
                try
                {
                    File.SetAttributes(roPortable, attrs | FileAttributes.ReadOnly);
                    string migWarn;
                    string resolved = AppConfig.ResolveConfigPath(roPortable, fallbackDst, out migWarn);
                    AssertEqual(fallbackDst, resolved, "Read-only portable config must fall back to localAppDataPath");
                    Assert(File.Exists(fallbackDst), "Fallback should migrate existing readable portable config");
                    AssertEqual(144, AppConfig.Load(fallbackDst, out loadWarn).TargetFps, "Fallback migrated TargetFps");
                }
                finally
                {
                    File.SetAttributes(roPortable, attrs & ~FileAttributes.ReadOnly);
                }
            }
            finally
            {
                TryDeleteDirectory(tempDir);
            }
        }

        private static void TestLaunchInvalidAndUncPathsRejected()
        {
            string tempDir = Path.Combine(Path.GetTempPath(), "pp_fps_test_" + Guid.NewGuid().ToString("N"));
            try
            {
                Directory.CreateDirectory(tempDir);
                string wrongNamePath = Path.Combine(tempDir, "OtherGame.exe");
                File.WriteAllBytes(wrongNamePath, new byte[256]);

                string[] badPaths = new string[]
                {
                    null,
                    "",
                    "   ",
                    "PetitPlanet.exe",
                    @".\PetitPlanet.exe",
                    @"..\PetitPlanet.exe",
                    @"C:PetitPlanet.exe",
                    @"\\server\share\PetitPlanet.exe",
                    @"//server/share/PetitPlanet.exe",
                    @"\\.\C:\Games\PetitPlanet.exe",
                    @"\\?\C:\Games\PetitPlanet.exe",
                    "C:\\Games\\PetitPlanet.exe\r",
                    "C:\\Games\\PetitPlanet.exe\n",
                    "C:\\Games\\PetitPlanet.exe\0",
                    "C:\\Games\\bad|dir\\PetitPlanet.exe",
                    wrongNamePath
                };

                for (int i = 0; i < badPaths.Length; i++)
                {
                    string canonical, err;
                    bool ok = FpsUnlockerEngine.ValidateGameExecutablePath(badPaths[i], out canonical, out err);
                    Assert(!ok, "Bad path #" + i + " should be rejected: " + (badPaths[i] ?? "<null>"));
                    Assert(canonical == null, "canonicalPath must be null on rejection");
                    Assert(!string.IsNullOrEmpty(err), "Rejection must return non-empty error");
                }
            }
            finally
            {
                TryDeleteDirectory(tempDir);
            }
        }

        private static void TestLaunchChinesePathsAndSpaces()
        {
            const string sampleChinesePath = @"D:\游戏目录\星布谷地 (测试)\PetitPlanet.exe";
            Assert(AppConfig.IsSafePathString(sampleChinesePath), "IsSafePathString must accept Chinese path with spaces");

            string cmd, err;
            Assert(FpsUnlockerEngine.TryBuildCommandLine(sampleChinesePath, "-popupwindow", out cmd, out err),
                "TryBuildCommandLine must accept Chinese path with spaces: " + err);
            AssertEqual("\"" + sampleChinesePath + "\" -popupwindow", cmd, "CommandLine with Chinese path and spaces");

            // Also verify ValidateGameExecutablePath against a real temporary directory containing Chinese chars & spaces
            string tempDir = Path.Combine(Path.GetTempPath(), "pp_fps_中文 测试_" + Guid.NewGuid().ToString("N"));
            try
            {
                string subDir = Path.Combine(tempDir, "星布谷地 (测试)");
                Directory.CreateDirectory(subDir);
                string exePath = Path.Combine(subDir, "PetitPlanet.exe");
                File.WriteAllBytes(exePath, new byte[64]);

                string canonical;
                bool ok = FpsUnlockerEngine.ValidateGameExecutablePath("  " + exePath.Replace('\\', '/') + "  ", out canonical, out err);
                Assert(ok, "ValidateGameExecutablePath should accept Chinese/space path: " + err);
                AssertEqual(Path.GetFullPath(exePath), canonical, "Canonicalized Chinese/space path");
            }
            finally
            {
                TryDeleteDirectory(tempDir);
            }
        }

        private static void TestLaunchArgsQuotesAndBackslashes()
        {
            // Direct QuoteCommandLineArgument tests
            AssertEqual("\"\"", FpsUnlockerEngine.QuoteCommandLineArgument(""), "Empty arg quoted");
            AssertEqual("-popupwindow", FpsUnlockerEngine.QuoteCommandLineArgument("-popupwindow"), "Simple arg unquoted");
            AssertEqual("\"hello world\"", FpsUnlockerEngine.QuoteCommandLineArgument("hello world"), "Space arg quoted");
            AssertEqual("\"C:\\My Logs\\\\\"", FpsUnlockerEngine.QuoteCommandLineArgument(@"C:\My Logs\"), "Trailing backslash doubled");
            AssertEqual("\"a\\\"b\"", FpsUnlockerEngine.QuoteCommandLineArgument("a\"b"), "Embedded quote escaped");
            AssertEqual("\"a\\\\\\\"b\"", FpsUnlockerEngine.QuoteCommandLineArgument(@"a\""b".Replace("\"\"", "\"")), "Backslash before quote escaped");

            // TryBuildCommandLine multi-arg, spaces, trailing backslashes, embedded quotes
            string exePath = @"D:\Games\PetitPlanet Game\PetitPlanet.exe";
            string cmd, err;

            Assert(FpsUnlockerEngine.TryBuildCommandLine(exePath, "-popupwindow -screen-width 1920", out cmd, out err),
                "Multi-arg command line failed: " + err);
            AssertEqual("\"" + exePath + "\" -popupwindow -screen-width 1920", cmd, "Multi-arg command line");

            Assert(FpsUnlockerEngine.TryBuildCommandLine(exePath, "-log \"C:\\My Logs\\\\\"", out cmd, out err),
                "Trailing backslash inside quoted arg failed: " + err);
            AssertEqual("\"" + exePath + "\" -log \"C:\\My Logs\\\\\"", cmd, "Trailing backslash preserved");

            Assert(FpsUnlockerEngine.TryBuildCommandLine(exePath, "-title \"Hello \\\"World\\\"\"", out cmd, out err),
                "Embedded quote inside quoted arg failed: " + err);
            AssertEqual("\"" + exePath + "\" -title \"Hello \\\"World\\\"\"", cmd, "Embedded quote preserved");

            // Unmatched double quote must be rejected
            Assert(!FpsUnlockerEngine.TryBuildCommandLine(exePath, "-popupwindow \"unclosed", out cmd, out err),
                "Unmatched double quote must be rejected");
            Assert(cmd == null, "commandLine must be null on unmatched quote");
            Assert(!string.IsNullOrEmpty(err), "Error must be non-empty on unmatched quote");
        }

        private static void TestLaunchArgsCrLfNulInjectionRejected()
        {
            string exePath = @"D:\Games\PetitPlanet.exe";
            string[] maliciousArgs = new string[]
            {
                "-popupwindow\r-evil",
                "-popupwindow\n-evil",
                "-popupwindow\r\n-evil",
                "-popupwindow\0-evil",
                "\r",
                "\n",
                "\0"
            };

            for (int i = 0; i < maliciousArgs.Length; i++)
            {
                string cmd, err;
                bool ok = FpsUnlockerEngine.TryBuildCommandLine(exePath, maliciousArgs[i], out cmd, out err);
                Assert(!ok, "Injection payload #" + i + " must be rejected");
                Assert(cmd == null, "commandLine must be null on injection rejection");
                Assert(!string.IsNullOrEmpty(err), "Error must be non-empty on injection rejection");
            }

            // Also reject control chars in exePath
            foreach (string badExe in new string[] { exePath + "\r", exePath + "\n", exePath + "\0" })
            {
                string cmd, err;
                bool ok = FpsUnlockerEngine.TryBuildCommandLine(badExe, "", out cmd, out err);
                Assert(!ok, "Control chars in exePath must be rejected");
                Assert(cmd == null, "commandLine must be null");
                Assert(!string.IsNullOrEmpty(err), "Error must be non-empty");
            }
        }

        // =====================================================================
        // Round 3 Security Hardening Tests (Win32 API + Mock/Unit)
        // =====================================================================

        private sealed class FakeAuthenticodeVerifier : IAuthenticodeVerifier
        {
            public sealed class Entry
            {
                public bool CallOk = true;
                public int TrustHResult;
                public int LastWin32Error;
                public string SignerCommonName = string.Empty;
                public string SignerSubject = string.Empty;
            }

            private readonly Dictionary<string, Entry> _byFileName = new Dictionary<string, Entry>(StringComparer.OrdinalIgnoreCase);

            public void Set(string fileName, Entry entry)
            {
                _byFileName[fileName] = entry;
            }

            public bool VerifyFile(
                string filePath,
                out int trustHResult,
                out int lastWin32Error,
                out string signerCommonName,
                out string signerSubject)
            {
                string name = Path.GetFileName(filePath) ?? string.Empty;
                Entry entry;
                if (_byFileName.TryGetValue(name, out entry) && entry != null)
                {
                    trustHResult = entry.TrustHResult;
                    lastWin32Error = entry.LastWin32Error;
                    signerCommonName = entry.SignerCommonName ?? string.Empty;
                    signerSubject = entry.SignerSubject ?? string.Empty;
                    return entry.CallOk;
                }

                trustHResult = NativeMethods.TRUST_E_NOSIGNATURE;
                lastWin32Error = NativeMethods.TRUST_E_NOSIGNATURE;
                signerCommonName = string.Empty;
                signerSubject = string.Empty;
                return true;
            }
        }

        private sealed class FaultInjectingConfigFileOps : AppConfig.IConfigFileOps
        {
            public Func<string, string> GetPathRootFunc;
            public Action<string, string, string> ReplaceAction;
            public Action<string, string, bool> CopyAction;
            public Action<string, string> MoveAction;
            public Action<string, string> WriteTempAction = null;

            public bool Exists(string path) { return File.Exists(path); }

            public void EnsureDirectory(string dir)
            {
                if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir))
                    Directory.CreateDirectory(dir);
            }

            public void WriteTempFile(string tempPath, string content)
            {
                if (WriteTempAction != null)
                {
                    WriteTempAction(tempPath, content);
                    return;
                }
                File.WriteAllText(tempPath, content, new UTF8Encoding(false));
            }

            public void Replace(string sourceFileName, string destinationFileName, string destinationBackupFileName)
            {
                if (ReplaceAction != null)
                {
                    ReplaceAction(sourceFileName, destinationFileName, destinationBackupFileName);
                    return;
                }
                File.Replace(sourceFileName, destinationFileName, destinationBackupFileName, true);
            }

            public void Copy(string sourceFileName, string destinationFileName, bool overwrite)
            {
                if (CopyAction != null)
                {
                    CopyAction(sourceFileName, destinationFileName, overwrite);
                    return;
                }
                File.Copy(sourceFileName, destinationFileName, overwrite);
            }

            public void Move(string sourceFileName, string destinationFileName)
            {
                if (MoveAction != null)
                {
                    MoveAction(sourceFileName, destinationFileName);
                    return;
                }
                File.Move(sourceFileName, destinationFileName);
            }

            public void Delete(string path)
            {
                if (File.Exists(path))
                    File.Delete(path);
            }

            public string GetPathRoot(string path)
            {
                if (GetPathRootFunc != null)
                    return GetPathRootFunc(path);
                return Path.GetPathRoot(path);
            }
        }

        private static byte[] BuildMinimalPe64Stub()
        {
            byte[] pe = new byte[0x400];
            pe[0] = (byte)'M';
            pe[1] = (byte)'Z';
            WriteInt32(pe, 0x3C, 0x80);
            pe[0x80] = (byte)'P';
            pe[0x81] = (byte)'E';
            WriteUInt16(pe, 0x84, 0x8664); // AMD64
            WriteUInt16(pe, 0x86, 1);      // 1 section
            WriteUInt16(pe, 0x94, 0xF0);   // SizeOfOptionalHeader
            WriteUInt16(pe, 0x98, 0x020B); // PE32+
            return pe;
        }

        private static void TestR3WinTrustConstantsAndLayout()
        {
            AssertEqual(0x00001000U, NativeMethods.WTD_CACHE_ONLY_URL_RETRIEVAL,
                "WTD_CACHE_ONLY_URL_RETRIEVAL must equal official WinTrust.h value 0x00001000");
            Assert(NativeMethods.WTD_CACHE_ONLY_URL_RETRIEVAL != 0x00100000U,
                "WTD_CACHE_ONLY_URL_RETRIEVAL must NOT be buggy 0x00100000");
            AssertEqual(1U, NativeMethods.WTD_REVOKE_WHOLECHAIN, "WTD_REVOKE_WHOLECHAIN");
            AssertEqual(0x00000080U, NativeMethods.WTD_REVOCATION_CHECK_CHAIN_EXCLUDE_ROOT,
                "WTD_REVOCATION_CHECK_CHAIN_EXCLUDE_ROOT");

            AssertEqual(8, IntPtr.Size, "Tests must execute on 64-bit x64 process");
            AssertEqual(88, Marshal.SizeOf(typeof(NativeMethods.WINTRUST_DATA)),
                "x64 WINTRUST_DATA size must be 88 bytes including pSignatureSettings");
            AssertEqual(32, Marshal.SizeOf(typeof(NativeMethods.WINTRUST_FILE_INFO)),
                "x64 WINTRUST_FILE_INFO size must be 32 bytes");

            AssertEqual(0x00000000U, NativeMethods.WAIT_OBJECT_0, "WAIT_OBJECT_0");
            AssertEqual(0x00000102U, NativeMethods.WAIT_TIMEOUT, "WAIT_TIMEOUT");
            AssertEqual(0xFFFFFFFFU, NativeMethods.WAIT_FAILED, "WAIT_FAILED");
        }

        private static void TestR3RealWinVerifyTrustUnsignedSignedTampered()
        {
            string tempDir = Path.Combine(Path.GetTempPath(), "pp_fps_wvt_" + Guid.NewGuid().ToString("N"));
            try
            {
                Directory.CreateDirectory(tempDir);

                // 1. Real WinVerifyTrust on an unsigned synthetic PE32+ x64 file
                string unsignedExe = Path.Combine(tempDir, "PetitPlanet.exe");
                File.WriteAllBytes(unsignedExe, BuildMinimalPe64Stub());

                AuthenticodeTrustStatus status;
                int hr;
                string cn;
                string err;
                bool okUnsigned = FpsUnlockerEngine.VerifyFileAuthenticode(
                    unsignedExe,
                    FpsUnlockerEngine.ExpectedExePublishers,
                    out status,
                    out hr,
                    out cn,
                    out err);
                Assert(!okUnsigned, "Unsigned PE must not pass as ValidExpectedPublisher");
                AssertEqual(AuthenticodeTrustStatus.Unsigned, status, "Real WinVerifyTrust must classify unsigned PE as Unsigned");
                AssertEqual(NativeMethods.TRUST_E_NOSIGNATURE, hr, "Real WinVerifyTrust HRESULT for unsigned PE");

                TargetIdentityInfo unsignedInfo;
                bool requiresConfirm;
                string idErr;
                Assert(!FpsUnlockerEngine.VerifyGameExecutableIdentity(unsignedExe, false, out unsignedInfo, out requiresConfirm, out idErr),
                    "Unsigned PetitPlanet.exe must not auto-pass without confirmation");
                Assert(requiresConfirm, "Unsigned PetitPlanet.exe must request user confirmation");
                AssertEqual(AuthenticodeTrustStatus.Unsigned, unsignedInfo.TrustClassification, "Identity classification Unsigned");

                // 2. Real WinVerifyTrust on a real embedded-signed Microsoft x64 binary, then 1-byte tamper
                string winDir = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
                string[] embeddedSignedCandidates = new string[]
                {
                    Path.Combine(winDir, @"Microsoft.NET\Framework64\v4.0.30319\csc.exe"),
                    Path.Combine(winDir, @"System32\wintrust.dll"),
                    Path.Combine(winDir, @"explorer.exe")
                };

                string realSignedSource = null;
                for (int i = 0; i < embeddedSignedCandidates.Length; i++)
                {
                    if (File.Exists(embeddedSignedCandidates[i]))
                    {
                        realSignedSource = embeddedSignedCandidates[i];
                        break;
                    }
                }

                Assert(realSignedSource != null, "Expected an inbox embedded-signed Windows x64 binary to exist");

                string signedCopy = Path.Combine(tempDir, "signed_copy.bin");
                File.Copy(realSignedSource, signedCopy, true);

                bool okOther = FpsUnlockerEngine.VerifyFileAuthenticode(
                    signedCopy,
                    FpsUnlockerEngine.ExpectedExePublishers,
                    out status,
                    out hr,
                    out cn,
                    out err);
                Assert(!okOther, "Microsoft-signed Windows binary must not match miHoYo allowlist");
                AssertEqual(AuthenticodeTrustStatus.ValidOtherPublisher, status,
                    string.Format("Real WinVerifyTrust on {0} expected ValidOtherPublisher (HR=0x{1:X8})", Path.GetFileName(realSignedSource), hr));
                AssertEqual(0, hr, "Real WinVerifyTrust HRESULT on valid embedded-signed Windows binary");
                Assert(!string.IsNullOrWhiteSpace(cn) && cn.IndexOf("Microsoft", StringComparison.OrdinalIgnoreCase) >= 0,
                    "Expected Microsoft signer CN on real Windows binary, actual=" + cn);

                // 3. Tamper 1 byte inside the PE code/header body (outside cert table) -> MUST return InvalidDigest & hard-reject!
                byte[] tamperedBytes = File.ReadAllBytes(signedCopy);
                Assert(tamperedBytes.Length > 0x200, "Signed binary too small");
                tamperedBytes[0x44] = (byte)(tamperedBytes[0x44] ^ 0xFF); // DOS stub region is hashed by Authenticode
                string tamperedExe = Path.Combine(tempDir, "tampered_dir", "PetitPlanet.exe");
                Directory.CreateDirectory(Path.GetDirectoryName(tamperedExe));
                File.WriteAllBytes(tamperedExe, tamperedBytes);

                bool okTampered = FpsUnlockerEngine.VerifyFileAuthenticode(
                    tamperedExe,
                    FpsUnlockerEngine.ExpectedExePublishers,
                    out status,
                    out hr,
                    out cn,
                    out err);
                Assert(!okTampered, "Tampered signed binary must fail VerifyFileAuthenticode");
                AssertEqual(AuthenticodeTrustStatus.InvalidDigest, status,
                    string.Format("Tampered signed binary must classify as InvalidDigest (HR=0x{0:X8})", hr));

                // Even with userConfirmedUnverified == true, tampered binary MUST be hard-rejected!
                TargetIdentityInfo tamperedInfo;
                Assert(!FpsUnlockerEngine.VerifyGameExecutableIdentity(tamperedExe, true, out tamperedInfo, out requiresConfirm, out idErr),
                    "Tampered binary must be hard-rejected even when userConfirmedUnverified == true");
                Assert(!requiresConfirm, "Tampered binary must NEVER offer user confirmation bypass");
                AssertEqual(AuthenticodeTrustStatus.InvalidDigest, tamperedInfo.TrustClassification, "Tampered classification");
            }
            finally
            {
                TryDeleteDirectory(tempDir);
            }
        }

        private static void TestR3RealWaitAndGetProcessTimes()
        {
            // 1. Real WaitForSingleObject on unsignaled, signaled, and invalid handles
            using (var ev = new ManualResetEvent(false))
            {
                IntPtr h = ev.SafeWaitHandle.DangerousGetHandle();
                int win32Err;
                ProcessCheckStatus stRunning = FpsUnlockerEngine.Win32ProcessBackend.Instance.CheckProcessStatus(h, out win32Err);
                AssertEqual(ProcessCheckStatus.Running, stRunning, "Unsignaled handle must map to Running (WAIT_TIMEOUT)");
                AssertEqual(0, win32Err, "Running wait should report win32Error=0");

                ev.Set();
                ProcessCheckStatus stExited = FpsUnlockerEngine.Win32ProcessBackend.Instance.CheckProcessStatus(h, out win32Err);
                AssertEqual(ProcessCheckStatus.Exited, stExited, "Signaled handle must map to Exited (WAIT_OBJECT_0)");
                AssertEqual(0, win32Err, "Exited wait should report win32Error=0");
            }

            int invalidErr;
            ProcessCheckStatus stInvalid = FpsUnlockerEngine.Win32ProcessBackend.Instance.CheckProcessStatus(new IntPtr(0x1234), out invalidErr);
            AssertEqual(ProcessCheckStatus.CheckFailed, stInvalid, "Invalid handle must map to CheckFailed (WAIT_FAILED), NEVER Exited");
            AssertEqual(NativeMethods.ERROR_INVALID_HANDLE, invalidErr, "Invalid handle must capture ERROR_INVALID_HANDLE (6)");

            // 2. Real GetProcessTimes on current process vs invalid handle
            using (Process self = Process.GetCurrentProcess())
            {
                long createFt, exitFt, kernelFt, userFt;
                Assert(NativeMethods.GetProcessTimes(self.Handle, out createFt, out exitFt, out kernelFt, out userFt),
                    "GetProcessTimes on current process must succeed");
                DateTime ftUtc = DateTime.FromFileTimeUtc(createFt);
                DateTime managedUtc = self.StartTime.ToUniversalTime();
                Assert(Math.Abs((ftUtc - managedUtc).TotalSeconds) <= 2.0,
                    "GetProcessTimes creation time must match Process.StartTime.ToUniversalTime() within 2s");

                Assert(!NativeMethods.GetProcessTimes(new IntPtr(0x1234), out createFt, out exitFt, out kernelFt, out userFt),
                    "GetProcessTimes on invalid handle must fail");
                AssertEqual(NativeMethods.ERROR_INVALID_HANDLE, Marshal.GetLastWin32Error(),
                    "GetProcessTimes on invalid handle must set ERROR_INVALID_HANDLE");

                // 3. Real Win32ProcessBackend.CheckProcessStatusByPid against current process
                uint selfPid = (uint)self.Id;
                int pidErr;
                AssertEqual(
                    ProcessCheckStatus.CheckFailed,
                    FpsUnlockerEngine.Win32ProcessBackend.Instance.CheckProcessStatusByPid(selfPid, null, out pidErr),
                    "CheckProcessStatusByPid with null StartTimeUtc must return CheckFailed (no PID-only downgrade)");

                AssertEqual(
                    ProcessCheckStatus.Running,
                    FpsUnlockerEngine.Win32ProcessBackend.Instance.CheckProcessStatusByPid(selfPid, ftUtc, out pidErr),
                    "CheckProcessStatusByPid with matching PID+StartTimeUtc must return Running");

                AssertEqual(
                    ProcessCheckStatus.Exited,
                    FpsUnlockerEngine.Win32ProcessBackend.Instance.CheckProcessStatusByPid(selfPid, ftUtc.AddHours(-2), out pidErr),
                    "CheckProcessStatusByPid with mismatched StartTimeUtc (PID reuse) must return Exited");
            }
        }

        private static void TestR3AuthenticodeClassificationMatrix()
        {
            bool isHard;

            // Expected publisher with whitespace normalization
            AssertEqual(
                AuthenticodeTrustStatus.ValidExpectedPublisher,
                FpsUnlockerEngine.ClassifyTrustResult(0, 0, "  miHoYo   Co.,Ltd. ", FpsUnlockerEngine.ExpectedExePublishers, out isHard),
                "Normalized miHoYo publisher on EXE");
            Assert(!isHard, "ValidExpectedPublisher must not be hard reject");

            // Unity Technologies ApS allowed for UnityPlayer.dll, treated as ValidOtherPublisher for EXE
            AssertEqual(
                AuthenticodeTrustStatus.ValidExpectedPublisher,
                FpsUnlockerEngine.ClassifyTrustResult(0, 0, "Unity Technologies ApS", FpsUnlockerEngine.ExpectedUnityDllPublishers, out isHard),
                "Unity Technologies ApS allowed for UnityPlayer.dll");
            AssertEqual(
                AuthenticodeTrustStatus.ValidOtherPublisher,
                FpsUnlockerEngine.ClassifyTrustResult(0, 0, "Unity Technologies ApS", FpsUnlockerEngine.ExpectedExePublishers, out isHard),
                "Unity Technologies ApS is ValidOtherPublisher for PetitPlanet.exe");
            Assert(!isHard, "ValidOtherPublisher is user-confirmable");

            // HR=0 with empty signer CN -> fail-closed VerificationError
            AssertEqual(
                AuthenticodeTrustStatus.VerificationError,
                FpsUnlockerEngine.ClassifyTrustResult(0, 0, "", FpsUnlockerEngine.ExpectedExePublishers, out isHard),
                "Empty signer CN on HR=0 must fail closed");
            Assert(isHard, "Empty signer CN must be hard reject");

            // TRUST_E_NOSIGNATURE with clean GLE -> Unsigned; with bad digest GLE -> InvalidDigest;
            // with residual/non-digest GLE -> still Unsigned (never misclassified as VerificationError).
            AssertEqual(
                AuthenticodeTrustStatus.Unsigned,
                FpsUnlockerEngine.ClassifyTrustResult(NativeMethods.TRUST_E_NOSIGNATURE, NativeMethods.TRUST_E_NOSIGNATURE, "", FpsUnlockerEngine.ExpectedExePublishers, out isHard),
                "TRUST_E_NOSIGNATURE clean");
            Assert(!isHard, "Unsigned is user-confirmable");

            AssertEqual(
                AuthenticodeTrustStatus.InvalidDigest,
                FpsUnlockerEngine.ClassifyTrustResult(NativeMethods.TRUST_E_NOSIGNATURE, NativeMethods.TRUST_E_BAD_DIGEST, "", FpsUnlockerEngine.ExpectedExePublishers, out isHard),
                "TRUST_E_NOSIGNATURE with BAD_DIGEST GLE");
            Assert(isHard, "Bad digest GLE must be hard reject");

            AssertEqual(
                AuthenticodeTrustStatus.Unsigned,
                FpsUnlockerEngine.ClassifyTrustResult(NativeMethods.TRUST_E_NOSIGNATURE, unchecked((int)0x80092003), "", FpsUnlockerEngine.ExpectedExePublishers, out isHard),
                "TRUST_E_NOSIGNATURE with unrelated residual GLE must remain Unsigned");
            Assert(!isHard, "Unsigned with unrelated residual GLE must not be hard reject");

            // Hard reject statuses
            AssertEqual(AuthenticodeTrustStatus.InvalidDigest,
                FpsUnlockerEngine.ClassifyTrustResult(NativeMethods.TRUST_E_BAD_DIGEST, 0, "miHoYo Co.,Ltd.", FpsUnlockerEngine.ExpectedExePublishers, out isHard), "TRUST_E_BAD_DIGEST");
            Assert(isHard, "InvalidDigest hard reject");

            AssertEqual(AuthenticodeTrustStatus.Revoked,
                FpsUnlockerEngine.ClassifyTrustResult(NativeMethods.CERT_E_REVOKED, 0, "miHoYo Co.,Ltd.", FpsUnlockerEngine.ExpectedExePublishers, out isHard), "CERT_E_REVOKED");
            Assert(isHard, "Revoked hard reject");

            AssertEqual(AuthenticodeTrustStatus.Expired,
                FpsUnlockerEngine.ClassifyTrustResult(NativeMethods.CERT_E_EXPIRED, 0, "miHoYo Co.,Ltd.", FpsUnlockerEngine.ExpectedExePublishers, out isHard), "CERT_E_EXPIRED");
            Assert(isHard, "Expired hard reject");

            AssertEqual(AuthenticodeTrustStatus.UntrustedChain,
                FpsUnlockerEngine.ClassifyTrustResult(NativeMethods.CERT_E_UNTRUSTEDROOT, 0, "miHoYo Co.,Ltd.", FpsUnlockerEngine.ExpectedExePublishers, out isHard), "CERT_E_UNTRUSTEDROOT");
            Assert(isHard, "UntrustedChain hard reject");

            // RevocationUnknown: NOT auto-trusted, NOT conflated with Revoked, user-confirmable
            int[] revUnknownCodes = new int[]
            {
                NativeMethods.CERT_E_REVOCATION_FAILURE,
                NativeMethods.CRYPT_E_REVOCATION_OFFLINE,
                NativeMethods.CRYPT_E_NO_REVOCATION_CHECK
            };
            for (int i = 0; i < revUnknownCodes.Length; i++)
            {
                AuthenticodeTrustStatus st = FpsUnlockerEngine.ClassifyTrustResult(
                    revUnknownCodes[i], 0, "miHoYo Co.,Ltd.", FpsUnlockerEngine.ExpectedExePublishers, out isHard);
                AssertEqual(AuthenticodeTrustStatus.RevocationUnknown, st, "Offline revocation code #" + i);
                Assert(!isHard, "RevocationUnknown must NOT be hard reject");
                Assert(FpsUnlockerEngine.IsUserConfirmableTrustStatus(st), "RevocationUnknown must be user-confirmable");
            }

            // Unknown HRESULT: fail-closed hard reject
            AssertEqual(
                AuthenticodeTrustStatus.VerificationError,
                FpsUnlockerEngine.ClassifyTrustResult(unchecked((int)0x800B9999), 0, "miHoYo Co.,Ltd.", FpsUnlockerEngine.ExpectedExePublishers, out isHard),
                "Unknown HRESULT must fail closed as VerificationError");
            Assert(isHard, "Unknown HRESULT must be hard reject");
            Assert(!FpsUnlockerEngine.IsUserConfirmableTrustStatus(AuthenticodeTrustStatus.VerificationError),
                "VerificationError must NEVER be user-confirmable");
        }

        private static void TestR3DualExeDllAuthenticodePolicy()
        {
            string tempDir = Path.Combine(Path.GetTempPath(), "pp_fps_dual_" + Guid.NewGuid().ToString("N"));
            try
            {
                Directory.CreateDirectory(tempDir);
                string exePath = Path.Combine(tempDir, "PetitPlanet.exe");
                string dllPath = Path.Combine(tempDir, "UnityPlayer.dll");
                File.WriteAllBytes(exePath, BuildMinimalPe64Stub());
                File.WriteAllBytes(dllPath, BuildSyntheticPe(true, 1, 0x2010U, 0x400U, 0x400U, -1, 0, false));

                var validMiHoYo = new FakeAuthenticodeVerifier.Entry { TrustHResult = 0, SignerCommonName = "miHoYo Co.,Ltd." };
                var validUnity = new FakeAuthenticodeVerifier.Entry { TrustHResult = 0, SignerCommonName = "Unity Technologies ApS" };
                var unsignedEntry = new FakeAuthenticodeVerifier.Entry
                {
                    TrustHResult = NativeMethods.TRUST_E_NOSIGNATURE,
                    LastWin32Error = NativeMethods.TRUST_E_NOSIGNATURE
                };
                var revUnknownEntry = new FakeAuthenticodeVerifier.Entry
                {
                    TrustHResult = NativeMethods.CERT_E_REVOCATION_FAILURE,
                    SignerCommonName = "miHoYo Co.,Ltd."
                };

                // Case 1: Both valid (miHoYo EXE + miHoYo DLL, and miHoYo EXE + Unity DLL) -> auto-pass
                foreach (var dllSigner in new FakeAuthenticodeVerifier.Entry[] { validMiHoYo, validUnity })
                {
                    var verifier = new FakeAuthenticodeVerifier();
                    verifier.Set("PetitPlanet.exe", validMiHoYo);
                    verifier.Set("UnityPlayer.dll", dllSigner);

                    string cExe, cDll, err;
                    TargetIdentityInfo exeInfo, dllInfo;
                    bool reqConfirm;
                    Assert(FpsUnlockerEngine.VerifyLaunchBinariesInternal(
                        exePath, false, verifier, out cExe, out cDll, out exeInfo, out dllInfo, out reqConfirm, out err),
                        "Valid EXE + expected DLL should auto-pass: " + err);
                    Assert(!reqConfirm, "Should not require confirmation");
                    AssertEqual(AuthenticodeTrustStatus.ValidExpectedPublisher, exeInfo.TrustClassification, "EXE valid");
                    AssertEqual(AuthenticodeTrustStatus.ValidExpectedPublisher, dllInfo.TrustClassification, "DLL valid");
                }

                // Case 2: Valid EXE + Unsigned DLL -> requires confirmation, names UnityPlayer.dll, ZERO CreateProcess!
                {
                    var verifier = new FakeAuthenticodeVerifier();
                    verifier.Set("PetitPlanet.exe", validMiHoYo);
                    verifier.Set("UnityPlayer.dll", unsignedEntry);

                    var backend = new FakeProcessBackend();
                    backend.UseRealLaunchValidation = true;
                    backend.AuthenticodeVerifier = verifier;

                    using (var engine = new FpsUnlockerEngine(backend))
                    {
                        bool reqConfirm;
                        string err;
                        Assert(!engine.StartGameAndUnlock(exePath, "", false, out reqConfirm, out err),
                            "Valid EXE + Unsigned DLL must not auto-launch");
                        Assert(reqConfirm, "Unsigned DLL must require confirmation");
                        Assert(err.IndexOf("UnityPlayer.dll", StringComparison.OrdinalIgnoreCase) >= 0,
                            "Prompt must identify UnityPlayer.dll: " + err);
                        AssertEqual(0, backend.CreateProcessCallCount, "CreateProcess must NOT be called when DLL is unverified");
                    }
                }

                // Case 3: Unsigned EXE + Valid DLL -> requires confirmation, names PetitPlanet.exe, ZERO CreateProcess!
                {
                    var verifier = new FakeAuthenticodeVerifier();
                    verifier.Set("PetitPlanet.exe", unsignedEntry);
                    verifier.Set("UnityPlayer.dll", validMiHoYo);

                    var backend = new FakeProcessBackend();
                    backend.UseRealLaunchValidation = true;
                    backend.AuthenticodeVerifier = verifier;

                    using (var engine = new FpsUnlockerEngine(backend))
                    {
                        bool reqConfirm;
                        string err;
                        Assert(!engine.StartGameAndUnlock(exePath, "", false, out reqConfirm, out err),
                            "Unsigned EXE + Valid DLL must not auto-launch");
                        Assert(reqConfirm, "Unsigned EXE must require confirmation");
                        Assert(err.IndexOf("PetitPlanet.exe", StringComparison.OrdinalIgnoreCase) >= 0,
                            "Prompt must identify PetitPlanet.exe: " + err);
                        AssertEqual(0, backend.CreateProcessCallCount, "CreateProcess must NOT be called when EXE is unverified");
                    }
                }

                // Case 4: Valid EXE + RevocationUnknown DLL -> NOT auto-trusted, prompts confirmation, succeeds when confirmed
                {
                    var verifier = new FakeAuthenticodeVerifier();
                    verifier.Set("PetitPlanet.exe", validMiHoYo);
                    verifier.Set("UnityPlayer.dll", revUnknownEntry);

                    string cExe, cDll, err;
                    TargetIdentityInfo exeInfo, dllInfo;
                    bool reqConfirm;
                    Assert(!FpsUnlockerEngine.VerifyLaunchBinariesInternal(
                        exePath, false, verifier, out cExe, out cDll, out exeInfo, out dllInfo, out reqConfirm, out err),
                        "RevocationUnknown must NOT auto-pass");
                    Assert(reqConfirm, "RevocationUnknown must request single-launch confirmation");
                    AssertEqual(AuthenticodeTrustStatus.RevocationUnknown, dllInfo.TrustClassification, "Classified as RevocationUnknown");

                    Assert(FpsUnlockerEngine.VerifyLaunchBinariesInternal(
                        exePath, true, verifier, out cExe, out cDll, out exeInfo, out dllInfo, out reqConfirm, out err),
                        "RevocationUnknown should proceed after explicit single-launch confirmation: " + err);
                }

                // Case 5: ALL hard-reject HRESULTs on EITHER EXE or DLL must hard-reject EVEN when userConfirmedUnverified == true!
                int[] hardRejectCodes = new int[]
                {
                    NativeMethods.TRUST_E_BAD_DIGEST,
                    NativeMethods.CERT_E_REVOKED,
                    NativeMethods.CERT_E_EXPIRED,
                    NativeMethods.CERT_E_UNTRUSTEDROOT,
                    unchecked((int)0x800B9999)
                };
                for (int i = 0; i < hardRejectCodes.Length; i++)
                {
                    var badEntry = new FakeAuthenticodeVerifier.Entry
                    {
                        TrustHResult = hardRejectCodes[i],
                        SignerCommonName = "miHoYo Co.,Ltd."
                    };

                    // 5a: Bad DLL with valid EXE
                    var vDll = new FakeAuthenticodeVerifier();
                    vDll.Set("PetitPlanet.exe", validMiHoYo);
                    vDll.Set("UnityPlayer.dll", badEntry);

                    var bDll = new FakeProcessBackend { UseRealLaunchValidation = true, AuthenticodeVerifier = vDll };
                    using (var engine = new FpsUnlockerEngine(bDll))
                    {
                        bool reqConfirm;
                        string err;
                        Assert(!engine.StartGameAndUnlock(exePath, "", true, out reqConfirm, out err),
                            "Hard-rejected DLL (HR=0x" + hardRejectCodes[i].ToString("X8") + ") must fail even when confirmed");
                        Assert(!reqConfirm, "Hard-rejected DLL must NEVER offer confirmation");
                        AssertEqual(0, bDll.CreateProcessCallCount, "CreateProcess must NOT be called on hard-rejected DLL");
                    }

                    // 5b: Bad EXE with valid DLL
                    var vExe = new FakeAuthenticodeVerifier();
                    vExe.Set("PetitPlanet.exe", badEntry);
                    vExe.Set("UnityPlayer.dll", validMiHoYo);

                    var bExe = new FakeProcessBackend { UseRealLaunchValidation = true, AuthenticodeVerifier = vExe };
                    using (var engine = new FpsUnlockerEngine(bExe))
                    {
                        bool reqConfirm;
                        string err;
                        Assert(!engine.StartGameAndUnlock(exePath, "", true, out reqConfirm, out err),
                            "Hard-rejected EXE (HR=0x" + hardRejectCodes[i].ToString("X8") + ") must fail even when confirmed");
                        Assert(!reqConfirm, "Hard-rejected EXE must NEVER offer confirmation");
                        AssertEqual(0, bExe.CreateProcessCallCount, "CreateProcess must NOT be called on hard-rejected EXE");
                    }
                }

                // Case 6: User confirmation NEVER bypasses PE/RVA/initial-value validation
                {
                    string badInitDir = Path.Combine(tempDir, "bad_init");
                    Directory.CreateDirectory(badInitDir);
                    string badExe = Path.Combine(badInitDir, "PetitPlanet.exe");
                    string badDll = Path.Combine(badInitDir, "UnityPlayer.dll");
                    File.WriteAllBytes(badExe, BuildMinimalPe64Stub());
                    File.WriteAllBytes(badDll, BuildSyntheticPe(true, 1, 0x2010U, 0x400U, 0x400U, 60, 0, false)); // initial value != -1

                    var verifier = new FakeAuthenticodeVerifier();
                    verifier.Set("PetitPlanet.exe", unsignedEntry);
                    verifier.Set("UnityPlayer.dll", unsignedEntry);

                    var backend = new FakeProcessBackend { UseRealLaunchValidation = true, AuthenticodeVerifier = verifier };
                    using (var engine = new FpsUnlockerEngine(backend))
                    {
                        bool reqConfirm;
                        string err;
                        Assert(!engine.StartGameAndUnlock(badExe, "", false, out reqConfirm, out err) && reqConfirm,
                            "Prompt before retrying the invalid initial value");
                        Assert(!engine.StartGameAndUnlock(badExe, "", true, out reqConfirm, out err),
                            "User confirmation must NOT bypass PE initial value != -1 check");
                        Assert(!reqConfirm, "PE validation error must not loop confirmation");
                        AssertEqual(0, backend.CreateProcessCallCount, "CreateProcess must NOT run when PE check fails");
                    }
                }
            }
            finally
            {
                TryDeleteDirectory(tempDir);
            }
        }

        private static void TestR3WaitFailedNoGameExited()
        {
            // Direct InterpretWaitResult checks
            int failErr;
            AssertEqual(ProcessCheckStatus.Exited, FpsUnlockerEngine.InterpretWaitResult(NativeMethods.WAIT_OBJECT_0, 0, out failErr), "WAIT_OBJECT_0");
            AssertEqual(ProcessCheckStatus.Running, FpsUnlockerEngine.InterpretWaitResult(NativeMethods.WAIT_TIMEOUT, 0, out failErr), "WAIT_TIMEOUT");
            AssertEqual(ProcessCheckStatus.CheckFailed, FpsUnlockerEngine.InterpretWaitResult(NativeMethods.WAIT_FAILED, 6, out failErr), "WAIT_FAILED");
            AssertEqual(6, failErr, "WAIT_FAILED captures Win32 error");
            AssertEqual(ProcessCheckStatus.CheckFailed, FpsUnlockerEngine.InterpretWaitResult(0x00000080U, 0, out failErr), "Unexpected wait code -> CheckFailed");

            // Subcase 1: WAIT_FAILED during WaitForUnityModule -> MonitoringError, 0 GameExited, 0 memory writes, clean handles
            {
                var backend = new FakeProcessBackend();
                backend.ModuleLoaded = false;
                backend.CheckProcessStatusFunc = h => ProcessCheckStatus.CheckFailed;
                backend.CheckProcessStatusWin32Error = NativeMethods.ERROR_INVALID_HANDLE;

                using (var engine = new FpsUnlockerEngine(backend))
                {
                    engine.ModulePollIntervalMs = 5;
                    int gameExitedCount = 0;
                    engine.GameExited += () => Interlocked.Increment(ref gameExitedCount);

                    string err;
                    Assert(engine.StartGameAndUnlock(@"C:\FakeGame\PetitPlanet.exe", "", out err), "Start should succeed");
                    Assert(WaitUntil(() => !engine.IsRunning && engine.State == EngineState.MonitoringError, 3000),
                        "WAIT_FAILED in WaitForUnityModule must enter MonitoringError");

                    AssertEqual(0, gameExitedCount, "WAIT_FAILED must NEVER fire GameExited");
                    AssertEqual(0, backend.WriteCallCount, "No memory writes after WAIT_FAILED");
                    Assert(backend.IsHandleClosed(backend.LastCreatedHandle), "Invalidated handle closed on exit");
                    Assert(engine.LastStopEventForTest.SafeWaitHandle.IsClosed, "StopEvent disposed cleanly");
                    Assert(engine.LastFpsChangedEventForTest.SafeWaitHandle.IsClosed, "FpsChangedEvent disposed cleanly");
                }
            }

            // Subcase 2: WAIT_FAILED during active Monitoring -> stops writes immediately, MonitoringError, 0 GameExited
            {
                var backend = new FakeProcessBackend();
                int checks = 0;
                backend.CheckProcessStatusFunc = h =>
                {
                    int n = Interlocked.Increment(ref checks);
                    return n >= 3 ? ProcessCheckStatus.CheckFailed : ProcessCheckStatus.Running;
                };

                using (var engine = new FpsUnlockerEngine(backend))
                {
                    engine.FpsPollIntervalMs = 5;
                    int gameExitedCount = 0;
                    engine.GameExited += () => Interlocked.Increment(ref gameExitedCount);

                    string err;
                    Assert(engine.StartGameAndUnlock(@"C:\FakeGame\PetitPlanet.exe", "", out err), "Start should succeed");
                    Assert(WaitUntil(() => !engine.IsRunning && engine.State == EngineState.MonitoringError, 3000),
                        "WAIT_FAILED during Monitoring must enter MonitoringError");

                    int writesAtStop = backend.WriteCallCount;
                    Thread.Sleep(40);
                    AssertEqual(writesAtStop, backend.WriteCallCount, "No memory writes after WAIT_FAILED");
                    AssertEqual(0, gameExitedCount, "WAIT_FAILED during Monitoring must NEVER fire GameExited");
                    Assert(backend.IsHandleClosed(backend.LastCreatedHandle), "Invalidated handle closed cleanly");
                }
            }
        }

        private static void TestR3StartTimeNullRefusesMemoryIoAndNoPidDowngrade()
        {
            var backend = new FakeProcessBackend();
            backend.NextStartTimeUtc = null;
            backend.StartTimeWin32Error = 5;
            backend.ProcessExited = false;

            using (var engine = new FpsUnlockerEngine(backend))
            {
                engine.FpsPollIntervalMs = 5;
                int gameExitedCount = 0;
                engine.GameExited += () => Interlocked.Increment(ref gameExitedCount);

                string err;
                Assert(engine.StartGameAndUnlock(@"C:\FakeGame\PetitPlanet.exe", "", out err), "Start should succeed");
                Assert(WaitUntil(() => !engine.IsRunning && engine.State == EngineState.MonitoringError, 3000),
                    "Missing StartTimeUtc must enter MonitoringError immediately");

                // MUST perform 0 memory reads and 0 memory writes!
                AssertEqual(0, backend.ReadCallCount, "GetProcessTimes failure must perform 0 memory reads");
                AssertEqual(0, backend.WriteCallCount, "GetProcessTimes failure must perform 0 memory writes");
                AssertEqual(0, gameExitedCount, "GetProcessTimes failure must NOT fire GameExited");

                // Original kernel handle MUST be retained for exit detection immune to PID reuse
                IntPtr retainedHandle = backend.LastCreatedHandle;
                Assert(!backend.IsHandleClosed(retainedHandle), "Original process handle must be retained in MonitoringError");

                // While retained handle is Running -> CheckTrackedProcessExited returns false and never calls PID fallback
                Assert(!engine.CheckTrackedProcessExited(), "Still running via retained handle");
                AssertEqual(0, backend.CheckProcessStatusByPidCallCount, "Must not use PID fallback when handle is Running");

                // Even if retained handle returns CheckFailed, missing StartTimeUtc MUST NOT degrade to PID-only!
                backend.CheckProcessStatusFunc = h => ProcessCheckStatus.CheckFailed;
                Assert(!engine.CheckTrackedProcessExited(), "Missing StartTimeUtc must fail closed when handle check fails");
                AssertEqual(0, backend.CheckProcessStatusByPidCallCount, "Must NEVER degrade to PID-only when StartTimeUtc is null");
                AssertEqual(EngineState.MonitoringError, engine.State, "State stays MonitoringError");

                // When retained handle reports Exited -> transitions cleanly to GameExited and closes retained handle!
                backend.CheckProcessStatusFunc = h => ProcessCheckStatus.Exited;
                Assert(engine.CheckTrackedProcessExited(), "Retained handle Exited must transition to GameExited");
                AssertEqual(EngineState.GameExited, engine.State, "State transitions to GameExited");
                AssertEqual(1, gameExitedCount, "GameExited fires once");
                Assert(backend.IsHandleClosed(retainedHandle), "Retained handle closed after confirmed exit");
            }
        }

        private static void TestR3SupplementHardeningChecks()
        {
            // 1. Running-instance enumeration failure blocks launch (never silently returns NotRunning)
            {
                var backend = new FakeProcessBackend();
                backend.AlreadyRunningResult = RunningInstanceCheckResult.CheckFailed;
                backend.AlreadyRunningReason = "Simulated enumeration failure";

                using (var engine = new FpsUnlockerEngine(backend))
                {
                    string err;
                    Assert(!engine.StartGameAndUnlock(@"C:\FakeGame\PetitPlanet.exe", "", out err),
                        "CheckGameAlreadyRunning failure must block launch");
                    AssertEqual(0, backend.CreateProcessCallCount, "CreateProcess must not be called on enumeration failure");
                }
            }

            // 2. Runtime UnityPlayer.dll SizeOfImage mismatch against on-disk PE SizeOfImage stops writes immediately
            {
                var backend = new FakeProcessBackend();
                backend.ExpectedImageSize = 0x3000000U;
                backend.ModuleSize = 0x2000000U;

                using (var engine = new FpsUnlockerEngine(backend))
                {
                    int gameExitedCount = 0;
                    engine.GameExited += () => Interlocked.Increment(ref gameExitedCount);

                    string err;
                    Assert(engine.StartGameAndUnlock(@"C:\FakeGame\PetitPlanet.exe", "", out err), "Start should succeed");
                    Assert(WaitUntil(() => !engine.IsRunning && engine.State == EngineState.MonitoringError, 3000),
                        "Runtime SizeOfImage mismatch must enter MonitoringError");
                    AssertEqual(0, backend.ReadCallCount, "SizeOfImage mismatch must perform 0 reads");
                    AssertEqual(0, backend.WriteCallCount, "SizeOfImage mismatch must perform 0 writes");
                    AssertEqual(0, gameExitedCount, "SizeOfImage mismatch must NOT fire GameExited");
                }
            }

            // 3. Old-session post-finally GameExited/StateChanged race cannot clobber newly started Session 2
            {
                var backend = new FakeProcessBackend();
                using (var session1PausedBeforeEvents = new ManualResetEvent(false))
                using (var allowSession1Events = new ManualResetEvent(false))
                using (var engine = new FpsUnlockerEngine(backend))
                {
                    engine.FpsPollIntervalMs = 5;
                    int gameExitedCount = 0;
                    int hookFired = 0;
                    engine.GameExited += () => Interlocked.Increment(ref gameExitedCount);

                    engine.BeforePostFinallyEventsForTest = () =>
                    {
                        if (Interlocked.Increment(ref hookFired) == 1)
                        {
                            session1PausedBeforeEvents.Set();
                            allowSession1Events.WaitOne(5000);
                        }
                    };

                    string err;
                    Assert(engine.StartGameAndUnlock(@"C:\FakeGame\PetitPlanet.exe", "", out err), "Session 1 start");
                    Assert(WaitUntil(() => engine.State == EngineState.Monitoring, 3000), "Session 1 Monitoring");

                    // Trigger Session 1 exit; Session 1 will release _stateLock in finally and pause before raising events
                    backend.ProcessExited = true;
                    Assert(session1PausedBeforeEvents.WaitOne(3000), "Session 1 must reach post-finally hook");

                    // Start Session 2 while Session 1 is paused before event dispatch!
                    backend.ProcessExited = false;
                    backend.CurrentMemoryFps = -1;
                    Assert(engine.StartGameAndUnlock(@"C:\FakeGame\PetitPlanet.exe", "", out err), "Session 2 start: " + err);
                    Assert(WaitUntil(() => engine.State == EngineState.Monitoring, 3000), "Session 2 Monitoring");

                    // Resume Session 1 event dispatch -> MUST be suppressed because Session 2 has superseded epoch!
                    allowSession1Events.Set();
                    Thread.Sleep(60);

                    AssertEqual(EngineState.Monitoring, engine.State, "Session 2 must remain Monitoring after stale Session 1 resumes");
                    AssertEqual(0, gameExitedCount, "Stale Session 1 must NOT fire GameExited after Session 2 started");
                    Assert(engine.StopMonitoring(), "Clean stop of Session 2");
                }
            }

            // 4. Post-CreateProcess session-init failure closes procHandle, restores state, and allows subsequent start
            {
                var backend = new FakeProcessBackend();
                using (var engine = new FpsUnlockerEngine(backend))
                {
                    bool injected = false;
                    engine.BeforeSessionStartForTest = () =>
                    {
                        if (!injected)
                        {
                            injected = true;
                            throw new OutOfMemoryException("Simulated worker thread start failure");
                        }
                    };

                    string err;
                    Assert(!engine.StartGameAndUnlock(@"C:\FakeGame\PetitPlanet.exe", "", out err),
                        "Post-CreateProcess init failure must return false");
                    Assert(!string.IsNullOrEmpty(err), "Error message must be populated");
                    AssertEqual(EngineState.Idle, engine.State, "Engine must restore previousState (Idle) on init failure");
                    Assert(!engine.IsRunning, "Engine must not be running after init failure");
                    Assert(backend.IsHandleClosed(backend.LastCreatedHandle),
                        "Created process handle must be closed on post-CreateProcess init failure");

                    // Engine remains healthy for subsequent launch
                    Assert(engine.StartGameAndUnlock(@"C:\FakeGame\PetitPlanet.exe", "", out err),
                        "Engine must remain usable after cleaned-up init failure: " + err);
                    Assert(WaitUntil(() => engine.State == EngineState.Monitoring, 3000), "Subsequent launch reaches Monitoring");
                    Assert(engine.StopMonitoring(), "Clean stop");
                }
            }

            // 5. DiagLogger.RedactSensitivePaths redacts local drive paths like D:\...\PetitPlanet.exe
            {
                string redacted = DiagLogger.RedactSensitivePaths(@"Path=D:\miHoYo Launcher\games\PetitPlanet Game\PetitPlanet.exe failed");
                Assert(redacted.IndexOf("miHoYo Launcher", StringComparison.OrdinalIgnoreCase) < 0,
                    "Local drive directory must be redacted: " + redacted);
                Assert(redacted.IndexOf(@"<local-path>\PetitPlanet.exe", StringComparison.OrdinalIgnoreCase) >= 0,
                    "Filename should remain readable as <local-path>\\PetitPlanet.exe: " + redacted);
            }
        }

        private static void TestLaunchCancellation()
        {
            string path=Path.Combine(AppLifetime.TestRoot,"PetitPlanet.exe");
            File.WriteAllText(path,"fixture for path validation only");
            try
            {
                foreach(string stage in new[]{"before","handoff","closed","after"})
                {
                    var backend=new FakeProcessBackend();
                    using(var engine=new FpsUnlockerEngine(backend))
                    {
                        string message=null;
                        bool closed=false, refreshed=false;
                        var commands=new SessionCommands(new AppConfig { MinimizeOnLaunch=false }, engine)
                        {
                            PathText=()=>path, Arguments=()=>"", Closed=()=>closed, Save=()=>{}, Commit=()=>{},
                            Status=(text,error,warning)=>message=text, Refresh=s=>refreshed=true
                        };
                        engine.StateChanged+=state=>{
                            if(stage=="before" && state==EngineState.Launching ||
                               stage=="after" && state==EngineState.Initializing)commands.Cancel();
                        };
                        engine.BeforeSessionStartForTest=()=>{
                            if(stage=="closed")closed=true;
                            if(stage=="handoff"||closed)commands.Cancel();
                        };
                        Assert(System.Threading.Tasks.Task.Run(()=>commands.Launch()).Wait(5000),"launch completed");
                        Assert(backend.CreateProcessCallCount==(stage=="before"?0:1),"single creation at "+stage);
                        if(stage=="after")
                        {
                            Assert(WaitUntil(()=>engine.IsRunning,3000) && refreshed && message==null,"handed-off session remains manageable");
                            Assert(engine.StopMonitoring(),"session stopped");
                            continue;
                        }
                        Assert(backend.WriteCallCount==0 && !engine.IsRunning && !commands.Busy,"no monitoring "+stage);
                        if(stage!="before")
                            Assert(backend.IsHandleClosed(backend.LastCreatedHandle) && backend.CloseCallCount==1,"close once");
                        if(stage=="handoff")
                            Assert(message!=null && message.Contains("游戏进程已创建，工具未接管") && message.Contains("若游戏仍在运行"),
                                "post-create cancellation must warn: "+(message??"<silent>"));
                        else Assert(message==null,"suppress inapplicable notice");
                    }
                }
            }
            finally { File.Delete(path); }
        }

        private static void TestR3ConfigBackupRestoreSafety()
        {
            string tempDir = Path.Combine(Path.GetTempPath(), "pp_fps_bak_" + Guid.NewGuid().ToString("N"));
            try
            {
                Directory.CreateDirectory(tempDir);
                string cfgPath = Path.Combine(tempDir, "config.ini");

                var original = new AppConfig
                {
                    GamePath = @"D:\Games\PetitPlanet.exe",
                    TargetFps = 144,
                    MinimizeOnLaunch = false,
                    MinimizeToTrayOnClose = true,
                    LaunchArgs = "-popupwindow"
                };

                string err;
                Assert(original.Save(cfgPath, out err), "Initial config save: " + err);
                string originalText = File.ReadAllText(cfgPath, Encoding.UTF8);

                var updated = new AppConfig { GamePath = @"E:\Other\PetitPlanet.exe", TargetFps = 240 };

                // Case 0: WriteTempFile failure leaves original config untouched and leaves no stray files
                {
                    var ops = new FaultInjectingConfigFileOps();
                    ops.WriteTempAction = (tmp, content) => { throw new IOException("Simulated disk full during temp write"); };

                    string preservedBak;
                    Assert(!updated.Save(cfgPath, ops, out preservedBak, out err), "WriteTempFile failure must return false");
                    Assert(preservedBak == null, "No backup created when temp write fails");
                    AssertEqual(originalText, File.ReadAllText(cfgPath, Encoding.UTF8), "Original config intact on temp write failure");
                    AssertEqual(0, Directory.GetFiles(tempDir, "*.tmp").Length, "No leftover .tmp");
                    AssertEqual(0, Directory.GetFiles(tempDir, "*.bak").Length, "No leftover .bak");
                }

                // Case 1: Cross-volume fallback where backup copy fails -> original config untouched
                {
                    var ops = new FaultInjectingConfigFileOps();
                    ops.GetPathRootFunc = p => p.EndsWith(".tmp", StringComparison.OrdinalIgnoreCase) ? @"Z:\" : @"C:\";
                    ops.CopyAction = (s, d, o) => { throw new IOException("Simulated backup copy failure"); };

                    string preservedBak;
                    Assert(!updated.Save(cfgPath, ops, out preservedBak, out err), "Backup copy failure must return false");
                    Assert(preservedBak == null, "No preserved backup when backup creation failed");
                    AssertEqual(originalText, File.ReadAllText(cfgPath, Encoding.UTF8), "Original config intact on backup failure");
                    AssertEqual(0, Directory.GetFiles(tempDir, "*.tmp").Length, "No leftover .tmp");
                }

                // Case 2: Cross-volume fallback where overwrite fails AND restore succeeds -> original intact, .bak cleaned
                {
                    int copyCount = 0;
                    var ops = new FaultInjectingConfigFileOps();
                    ops.GetPathRootFunc = p => p.EndsWith(".tmp", StringComparison.OrdinalIgnoreCase) ? @"Z:\" : @"C:\";
                    ops.CopyAction = (s, d, o) =>
                    {
                        copyCount++;
                        if (copyCount == 2)
                            throw new IOException("Simulated overwrite failure");
                        File.Copy(s, d, o);
                    };

                    string preservedBak;
                    Assert(!updated.Save(cfgPath, ops, out preservedBak, out err), "Overwrite failure must return false");
                    Assert(preservedBak == null, "Backup cleaned after successful restore");
                    AssertEqual(originalText, File.ReadAllText(cfgPath, Encoding.UTF8), "Original restored 100%");
                    AssertEqual(0, Directory.GetFiles(tempDir, "*.bak").Length, ".bak removed after successful restore");
                }

                // Case 3: Cross-volume fallback where overwrite fails AND restore fails -> .bak MUST BE PRESERVED and reported!
                {
                    int copyCount = 0;
                    var ops = new FaultInjectingConfigFileOps();
                    ops.GetPathRootFunc = p => p.EndsWith(".tmp", StringComparison.OrdinalIgnoreCase) ? @"Z:\" : @"C:\";
                    ops.CopyAction = (s, d, o) =>
                    {
                        copyCount++;
                        if (copyCount == 1)
                        {
                            File.Copy(s, d, o); // backup creation succeeds
                            return;
                        }
                        if (copyCount == 2)
                        {
                            File.WriteAllText(d, "CORRUPTED_PARTIAL", Encoding.UTF8);
                            throw new IOException("Simulated partial overwrite failure");
                        }
                        throw new IOException("Simulated restore failure");
                    };

                    string preservedBak;
                    Assert(!updated.Save(cfgPath, ops, out preservedBak, out err), "Double failure must return false");
                    Assert(!string.IsNullOrEmpty(preservedBak) && File.Exists(preservedBak),
                        "CRITICAL: .bak MUST remain on disk when restore fails!");
                    Assert(err != null && err.IndexOf(Path.GetFileName(preservedBak), StringComparison.OrdinalIgnoreCase) >= 0,
                        "Error message must report exact .bak filename to user: " + err);

                    string loadWarn;
                    AppConfig recovered = AppConfig.Load(preservedBak, out loadWarn);
                    AssertEqual(144, recovered.TargetFps, "Preserved .bak recovers original TargetFps");
                    AssertEqual("-popupwindow", recovered.LaunchArgs, "Preserved .bak recovers original LaunchArgs");

                    // Clean up and restore original for Case 4
                    File.Copy(preservedBak, cfgPath, true);
                    File.Delete(preservedBak);
                }

                // Case 4: Same-volume File.Replace moves target to .bak and throws, AND restore Move fails -> .bak MUST BE PRESERVED!
                {
                    var ops = new FaultInjectingConfigFileOps();
                    ops.ReplaceAction = (s, d, b) =>
                    {
                        File.Move(d, b);
                        throw new IOException("Simulated replace crash after moving target to .bak");
                    };
                    ops.MoveAction = (s, d) => { throw new IOException("Simulated restore move failure"); };

                    string preservedBak;
                    Assert(!updated.Save(cfgPath, ops, out preservedBak, out err), "Replace+restore failure must return false");
                    Assert(!File.Exists(cfgPath), "Target missing after simulated mid-replace crash");
                    Assert(!string.IsNullOrEmpty(preservedBak) && File.Exists(preservedBak),
                        "CRITICAL: .bak MUST NOT be deleted in finally when target is missing and restore failed!");
                    Assert(err != null && err.IndexOf(Path.GetFileName(preservedBak), StringComparison.OrdinalIgnoreCase) >= 0,
                        "Error message must report preserved .bak path: " + err);

                    string loadWarn;
                    AppConfig recovered = AppConfig.Load(preservedBak, out loadWarn);
                    AssertEqual(144, recovered.TargetFps, "Preserved .bak recovers original TargetFps after Replace failure");
                    AssertEqual("-popupwindow", recovered.LaunchArgs, "Preserved .bak recovers original LaunchArgs after Replace failure");
                }
            }
            finally
            {
                TryDeleteDirectory(tempDir);
            }
        }

        // =====================================================================
        // Round 4 Pre-Release Targeted Patch Tests
        // =====================================================================

        [DllImport("kernel32.dll", EntryPoint = "GetLastError", ExactSpelling = true)]
        private static extern uint GetLastErrorForTest();

        private sealed class RecordingAuthenticodeVerifier : IAuthenticodeVerifier
        {
            private readonly IAuthenticodeVerifier _inner;
            private readonly List<string> _log;

            public RecordingAuthenticodeVerifier(IAuthenticodeVerifier inner, List<string> log)
            {
                _inner = inner;
                _log = log;
            }

            public bool VerifyFile(
                string filePath,
                out int trustHResult,
                out int lastWin32Error,
                out string signerCommonName,
                out string signerSubject)
            {
                _log.Add("Auth:" + Path.GetFileName(filePath));
                return _inner.VerifyFile(filePath, out trustHResult, out lastWin32Error, out signerCommonName, out signerSubject);
            }
        }

        private sealed class RecordingBinaryContentInspector : IBinaryContentInspector
        {
            private readonly List<string> _log;
            private readonly Func<string, bool> _peOverride;

            public RecordingBinaryContentInspector(List<string> log, Func<string, bool> peOverride)
            {
                _log = log;
                _peOverride = peOverride;
            }

            public bool VerifyPe64Header(string filePath, out string error)
            {
                string name = Path.GetFileName(filePath);
                _log.Add("PE64:" + name);
                if (_peOverride != null && !_peOverride(filePath))
                {
                    error = "Simulated PE64 rejection for " + name;
                    return false;
                }

                // Perform genuine PE32+ x64 verification on the file bytes
                byte[] bytes = File.ReadAllBytes(filePath);
                if (bytes.Length < 0x100 || bytes[0] != (byte)'M' || bytes[1] != (byte)'Z')
                {
                    error = "Invalid DOS header";
                    return false;
                }
                int peOff = BitConverter.ToInt32(bytes, 0x3C);
                if (peOff < 0x40 || peOff + 26 > bytes.Length ||
                    bytes[peOff] != (byte)'P' || bytes[peOff + 1] != (byte)'E' ||
                    BitConverter.ToUInt16(bytes, peOff + 4) != 0x8664 ||
                    BitConverter.ToUInt16(bytes, peOff + 24) != 0x020B)
                {
                    error = "Not a PE32+ AMD64 binary";
                    return false;
                }

                error = null;
                return true;
            }

            public void ReadAuxiliaryFileVersionInfo(string filePath, TargetIdentityInfo info, string displayName)
            {
                _log.Add("FVI:" + Path.GetFileName(filePath));
                try
                {
                    FileVersionInfo fvi = FileVersionInfo.GetVersionInfo(filePath);
                    info.ProductVersion = fvi.ProductVersion ?? string.Empty;
                    info.FileVersion = fvi.FileVersion ?? string.Empty;
                    info.ProductName = fvi.ProductName ?? string.Empty;
                    info.CompanyName = fvi.CompanyName ?? string.Empty;
                    info.LegalCopyright = fvi.LegalCopyright ?? string.Empty;
                }
                catch
                {
                    // Auxiliary only
                }
            }
        }

        private static void TestR4WinVerifyTrustPriorityAndUnsignedClassification()
        {
            bool isHard;

            // 1. HRESULT = TRUST_E_NOSIGNATURE, LastError = 0 -> Unsigned
            AssertEqual(
                AuthenticodeTrustStatus.Unsigned,
                FpsUnlockerEngine.ClassifyTrustResult(NativeMethods.TRUST_E_NOSIGNATURE, 0, "", FpsUnlockerEngine.ExpectedExePublishers, out isHard),
                "Case 1: TRUST_E_NOSIGNATURE + LastError=0 => Unsigned");
            Assert(!isHard, "Case 1 must not be hard reject");

            // 2. HRESULT = TRUST_E_NOSIGNATURE, LastError = unrelated residual error codes -> still Unsigned
            int[] residualErrors = new int[] { 2, 5, 6, 87, 183, unchecked((int)0x80092003), unchecked((int)0x80070005) };
            for (int i = 0; i < residualErrors.Length; i++)
            {
                AssertEqual(
                    AuthenticodeTrustStatus.Unsigned,
                    FpsUnlockerEngine.ClassifyTrustResult(NativeMethods.TRUST_E_NOSIGNATURE, residualErrors[i], "", FpsUnlockerEngine.ExpectedExePublishers, out isHard),
                    "Case 2: TRUST_E_NOSIGNATURE + residual LastError=0x" + residualErrors[i].ToString("X8") + " => Unsigned");
                Assert(!isHard, "Case 2 must not be hard reject");
            }

            // 3. HRESULT = TRUST_E_NOSIGNATURE, LastError = TRUST_E_SUBJECT_FORM_UNKNOWN -> Unsigned
            AssertEqual(
                AuthenticodeTrustStatus.Unsigned,
                FpsUnlockerEngine.ClassifyTrustResult(NativeMethods.TRUST_E_NOSIGNATURE, NativeMethods.TRUST_E_SUBJECT_FORM_UNKNOWN, "", FpsUnlockerEngine.ExpectedExePublishers, out isHard),
                "Case 3: TRUST_E_NOSIGNATURE + TRUST_E_SUBJECT_FORM_UNKNOWN => Unsigned");
            Assert(!isHard, "Case 3 must not be hard reject");

            // 4. HRESULT = TRUST_E_NOSIGNATURE, LastError = TRUST_E_PROVIDER_UNKNOWN -> Unsigned
            AssertEqual(
                AuthenticodeTrustStatus.Unsigned,
                FpsUnlockerEngine.ClassifyTrustResult(NativeMethods.TRUST_E_NOSIGNATURE, NativeMethods.TRUST_E_PROVIDER_UNKNOWN, "", FpsUnlockerEngine.ExpectedExePublishers, out isHard),
                "Case 4: TRUST_E_NOSIGNATURE + TRUST_E_PROVIDER_UNKNOWN => Unsigned");
            Assert(!isHard, "Case 4 must not be hard reject");

            // 5. HRESULT = TRUST_E_NOSIGNATURE, LastError = TRUST_E_BAD_DIGEST -> InvalidDigest (hard reject)
            AssertEqual(
                AuthenticodeTrustStatus.InvalidDigest,
                FpsUnlockerEngine.ClassifyTrustResult(NativeMethods.TRUST_E_NOSIGNATURE, NativeMethods.TRUST_E_BAD_DIGEST, "", FpsUnlockerEngine.ExpectedExePublishers, out isHard),
                "Case 5: TRUST_E_NOSIGNATURE + TRUST_E_BAD_DIGEST => InvalidDigest");
            Assert(isHard, "Case 5 must be hard reject");

            // 6. HRESULT = TRUST_E_NOSIGNATURE, LastError = CRYPT_E_HASH_VALUE -> InvalidDigest (hard reject)
            AssertEqual(
                AuthenticodeTrustStatus.InvalidDigest,
                FpsUnlockerEngine.ClassifyTrustResult(NativeMethods.TRUST_E_NOSIGNATURE, NativeMethods.CRYPT_E_HASH_VALUE, "", FpsUnlockerEngine.ExpectedExePublishers, out isHard),
                "Case 6: TRUST_E_NOSIGNATURE + CRYPT_E_HASH_VALUE => InvalidDigest");
            Assert(isHard, "Case 6 must be hard reject");

            // 7. Priority 1: HRESULT itself is TRUST_E_BAD_DIGEST or CRYPT_E_HASH_VALUE -> InvalidDigest regardless of LastError
            AssertEqual(
                AuthenticodeTrustStatus.InvalidDigest,
                FpsUnlockerEngine.ClassifyTrustResult(NativeMethods.TRUST_E_BAD_DIGEST, 0, "miHoYo Co.,Ltd.", FpsUnlockerEngine.ExpectedExePublishers, out isHard),
                "Case 7a: HR=TRUST_E_BAD_DIGEST => InvalidDigest");
            Assert(isHard, "Case 7a hard reject");

            AssertEqual(
                AuthenticodeTrustStatus.InvalidDigest,
                FpsUnlockerEngine.ClassifyTrustResult(NativeMethods.CRYPT_E_HASH_VALUE, NativeMethods.TRUST_E_NOSIGNATURE, "miHoYo Co.,Ltd.", FpsUnlockerEngine.ExpectedExePublishers, out isHard),
                "Case 7b: HR=CRYPT_E_HASH_VALUE => InvalidDigest");
            Assert(isHard, "Case 7b hard reject");

            // 8. Priority 3: HRESULT == 0 MUST remain success even if LastError is non-zero or equals a digest error!
            int[] pollutedSuccessLastErrors = new int[]
            {
                5,
                NativeMethods.TRUST_E_BAD_DIGEST,
                NativeMethods.CRYPT_E_HASH_VALUE,
                NativeMethods.CERT_E_REVOKED
            };
            for (int i = 0; i < pollutedSuccessLastErrors.Length; i++)
            {
                AssertEqual(
                    AuthenticodeTrustStatus.ValidExpectedPublisher,
                    FpsUnlockerEngine.ClassifyTrustResult(0, pollutedSuccessLastErrors[i], "miHoYo Co.,Ltd.", FpsUnlockerEngine.ExpectedExePublishers, out isHard),
                    "Case 8a: HR=0 + polluted LastError=0x" + pollutedSuccessLastErrors[i].ToString("X8") + " must remain ValidExpectedPublisher");
                Assert(!isHard, "Case 8a must not be hard reject");

                AssertEqual(
                    AuthenticodeTrustStatus.ValidOtherPublisher,
                    FpsUnlockerEngine.ClassifyTrustResult(0, pollutedSuccessLastErrors[i], "Other Publisher Inc.", FpsUnlockerEngine.ExpectedExePublishers, out isHard),
                    "Case 8b: HR=0 + polluted LastError must remain ValidOtherPublisher");
                Assert(!isHard, "Case 8b must not be hard reject");
            }

            // 10. Priority 4: Other HRESULTs must NEVER be overridden by LastError
            AssertEqual(
                AuthenticodeTrustStatus.Revoked,
                FpsUnlockerEngine.ClassifyTrustResult(NativeMethods.CERT_E_REVOKED, NativeMethods.TRUST_E_BAD_DIGEST, "miHoYo Co.,Ltd.", FpsUnlockerEngine.ExpectedExePublishers, out isHard),
                "Case 10a: HR=CERT_E_REVOKED must not be overridden by BAD_DIGEST LastError");
            Assert(isHard, "Case 10a hard reject");

            AssertEqual(
                AuthenticodeTrustStatus.Expired,
                FpsUnlockerEngine.ClassifyTrustResult(NativeMethods.CERT_E_EXPIRED, NativeMethods.TRUST_E_NOSIGNATURE, "miHoYo Co.,Ltd.", FpsUnlockerEngine.ExpectedExePublishers, out isHard),
                "Case 10b: HR=CERT_E_EXPIRED must not be overridden by NOSIGNATURE LastError");
            Assert(isHard, "Case 10b hard reject");

            AssertEqual(
                AuthenticodeTrustStatus.UntrustedChain,
                FpsUnlockerEngine.ClassifyTrustResult(NativeMethods.CERT_E_UNTRUSTEDROOT, 0, "miHoYo Co.,Ltd.", FpsUnlockerEngine.ExpectedExePublishers, out isHard),
                "Case 10c: HR=CERT_E_UNTRUSTEDROOT remains UntrustedChain");
            Assert(isHard, "Case 10c hard reject");

            AssertEqual(
                AuthenticodeTrustStatus.RevocationUnknown,
                FpsUnlockerEngine.ClassifyTrustResult(NativeMethods.CERT_E_REVOCATION_FAILURE, NativeMethods.TRUST_E_BAD_DIGEST, "miHoYo Co.,Ltd.", FpsUnlockerEngine.ExpectedExePublishers, out isHard),
                "Case 10d: HR=CERT_E_REVOCATION_FAILURE must not be overridden by LastError");
            Assert(!isHard, "Case 10d confirmable");

            AssertEqual(
                AuthenticodeTrustStatus.VerificationError,
                FpsUnlockerEngine.ClassifyTrustResult(unchecked((int)0x800B9999), NativeMethods.TRUST_E_NOSIGNATURE, "miHoYo Co.,Ltd.", FpsUnlockerEngine.ExpectedExePublishers, out isHard),
                "Case 10e: Unknown HR must remain VerificationError hard reject even with NOSIGNATURE LastError");
            Assert(isHard, "Case 10e hard reject");

            // 9. Digest error via TRUST_E_NOSIGNATURE + BAD_DIGEST / CRYPT_E_HASH_VALUE cannot be bypassed by user confirmation
            string tempDir = Path.Combine(Path.GetTempPath(), "pp_fps_r4_digest_" + Guid.NewGuid().ToString("N"));
            try
            {
                Directory.CreateDirectory(tempDir);
                string exePath = Path.Combine(tempDir, "PetitPlanet.exe");
                string dllPath = Path.Combine(tempDir, "UnityPlayer.dll");
                File.WriteAllBytes(exePath, BuildMinimalPe64Stub());
                File.WriteAllBytes(dllPath, BuildSyntheticPe(true, 1, 0x2010U, 0x400U, 0x400U, -1, 0, false));

                int[] digestLastErrors = new int[] { NativeMethods.TRUST_E_BAD_DIGEST, NativeMethods.CRYPT_E_HASH_VALUE };
                for (int i = 0; i < digestLastErrors.Length; i++)
                {
                    var v = new FakeAuthenticodeVerifier();
                    v.Set("PetitPlanet.exe", new FakeAuthenticodeVerifier.Entry
                    {
                        TrustHResult = NativeMethods.TRUST_E_NOSIGNATURE,
                        LastWin32Error = digestLastErrors[i]
                    });
                    v.Set("UnityPlayer.dll", new FakeAuthenticodeVerifier.Entry
                    {
                        TrustHResult = 0,
                        SignerCommonName = "miHoYo Co.,Ltd."
                    });

                    string cExe, cDll, err;
                    TargetIdentityInfo exeInfo, dllInfo;
                    bool reqConfirm;
                    Assert(!FpsUnlockerEngine.VerifyLaunchBinariesInternal(
                        exePath, true, v, out cExe, out cDll, out exeInfo, out dllInfo, out reqConfirm, out err),
                        "Case 9: Digest LastError 0x" + digestLastErrors[i].ToString("X8") + " must hard reject even when userConfirmed=true");
                    Assert(!reqConfirm, "Case 9 must never offer confirmation bypass");
                    AssertEqual(AuthenticodeTrustStatus.InvalidDigest, exeInfo.TrustClassification, "Case 9 classification");
                }
            }
            finally
            {
                TryDeleteDirectory(tempDir);
            }
        }

        private static void TestR4RealWinVerifyTrustClearsLastErrorBeforeCall()
        {
            string tempDir = Path.Combine(Path.GetTempPath(), "pp_fps_r4_wvt_" + Guid.NewGuid().ToString("N"));
            var events = new List<string>();
            var observedPreCallErrors = new List<uint>();

            try
            {
                Directory.CreateDirectory(tempDir);
                string unsignedFile = Path.Combine(tempDir, "unsigned_sample.exe");
                File.WriteAllBytes(unsignedFile, BuildMinimalPe64Stub());

                FpsUnlockerEngine.WinTrustAuthenticodeVerifier.OnAfterClearLastErrorBeforeWinVerifyTrustForTest = () =>
                {
                    uint currentOsLastErr = GetLastErrorForTest();
                    observedPreCallErrors.Add(currentOsLastErr);
                    events.Add("ClearLastError:" + currentOsLastErr);
                };
                FpsUnlockerEngine.WinTrustAuthenticodeVerifier.OnAfterWinVerifyTrustForTest = (hr, gle) =>
                {
                    events.Add(string.Format("WinVerifyTrust:HR=0x{0:X8}", hr));
                };

                // Call 1: Deliberately pollute OS thread LastError with TRUST_E_BAD_DIGEST right before verifying unsigned PE
                NativeMethods.SetLastError(unchecked((uint)NativeMethods.TRUST_E_BAD_DIGEST));
                AssertEqual(unchecked((uint)NativeMethods.TRUST_E_BAD_DIGEST), GetLastErrorForTest(),
                    "Precondition: thread LastError should be polluted before call 1");

                AuthenticodeTrustStatus status1;
                int hr1;
                string cn1;
                string err1;
                FpsUnlockerEngine.VerifyFileAuthenticode(
                    unsignedFile,
                    FpsUnlockerEngine.ExpectedExePublishers,
                    out status1,
                    out hr1,
                    out cn1,
                    out err1);

                AssertEqual(AuthenticodeTrustStatus.Unsigned, status1,
                    "Unsigned PE must classify as Unsigned even when thread LastError was previously polluted with TRUST_E_BAD_DIGEST");
                AssertEqual(NativeMethods.TRUST_E_NOSIGNATURE, hr1, "Real WinVerifyTrust HRESULT on unsigned PE");
                AssertEqual(1, observedPreCallErrors.Count, "Pre-WinVerifyTrust hook must run on call 1");
                AssertEqual(0U, observedPreCallErrors[0], "SetLastError(0) must have cleared thread LastError to 0 BEFORE WinVerifyTrust");
                AssertEqual(2, events.Count, "Call 1 must record ClearLastError then WinVerifyTrust");
                AssertEqual("ClearLastError:0", events[0], "Call 1 step 1 must be ClearLastError:0");
                Assert(events[1].StartsWith("WinVerifyTrust:", StringComparison.Ordinal), "Call 1 step 2 must be WinVerifyTrust");

                // Call 2: Pollute OS thread LastError again with CRYPT_E_HASH_VALUE before verifying a real embedded-signed Microsoft binary
                string winDir = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
                string cscPath = Path.Combine(winDir, @"Microsoft.NET\Framework64\v4.0.30319\csc.exe");
                if (File.Exists(cscPath))
                {
                    string signedCopy = Path.Combine(tempDir, "signed_sample.exe");
                    File.Copy(cscPath, signedCopy, true);

                    NativeMethods.SetLastError(unchecked((uint)NativeMethods.CRYPT_E_HASH_VALUE));
                    AuthenticodeTrustStatus status2;
                    int hr2;
                    string cn2;
                    string err2;
                    FpsUnlockerEngine.VerifyFileAuthenticode(
                        signedCopy,
                        FpsUnlockerEngine.ExpectedExePublishers,
                        out status2,
                        out hr2,
                        out cn2,
                        out err2);

                    AssertEqual(0, hr2, "Real WinVerifyTrust HRESULT on embedded-signed Windows binary");
                    AssertEqual(AuthenticodeTrustStatus.ValidOtherPublisher, status2,
                        "Valid signed binary must remain ValidOtherPublisher even when prior thread LastError was CRYPT_E_HASH_VALUE");
                    AssertEqual(2, observedPreCallErrors.Count, "Pre-WinVerifyTrust hook must run on call 2");
                    AssertEqual(0U, observedPreCallErrors[1], "SetLastError(0) must clear thread LastError to 0 before call 2 as well");
                    AssertEqual("ClearLastError:0", events[2], "Call 2 step 1 must be ClearLastError:0");
                    Assert(events[3].StartsWith("WinVerifyTrust:", StringComparison.Ordinal), "Call 2 step 2 must be WinVerifyTrust");
                }
            }
            finally
            {
                FpsUnlockerEngine.WinTrustAuthenticodeVerifier.OnAfterClearLastErrorBeforeWinVerifyTrustForTest = null;
                FpsUnlockerEngine.WinTrustAuthenticodeVerifier.OnAfterWinVerifyTrustForTest = null;
                TryDeleteDirectory(tempDir);
            }
        }

        private static void TestR4VerificationOrderAuthenticodeBeforePeAndFvi()
        {
            string tempDir = Path.Combine(Path.GetTempPath(), "pp_fps_r4_order_" + Guid.NewGuid().ToString("N"));
            try
            {
                Directory.CreateDirectory(tempDir);
                string exePath = Path.Combine(tempDir, "PetitPlanet.exe");
                string dllPath = Path.Combine(tempDir, "UnityPlayer.dll");
                File.WriteAllBytes(exePath, BuildMinimalPe64Stub());
                File.WriteAllBytes(dllPath, BuildSyntheticPe(true, 1, 0x2010U, 0x400U, 0x400U, -1, 0, false));

                var validMiHoYo = new FakeAuthenticodeVerifier.Entry { TrustHResult = 0, SignerCommonName = "miHoYo Co.,Ltd." };
                var unsignedEntry = new FakeAuthenticodeVerifier.Entry
                {
                    TrustHResult = NativeMethods.TRUST_E_NOSIGNATURE,
                    LastWin32Error = 0
                };
                var badDigestEntry = new FakeAuthenticodeVerifier.Entry
                {
                    TrustHResult = NativeMethods.TRUST_E_BAD_DIGEST,
                    SignerCommonName = "miHoYo Co.,Ltd."
                };

                // Subcase A: Full happy path — BOTH Authenticode calls must finish BEFORE ANY PE64 / FVI / ResolveFpsRva / CreateProcess!
                {
                    var callLog = new List<string>();
                    var innerV = new FakeAuthenticodeVerifier();
                    innerV.Set("PetitPlanet.exe", validMiHoYo);
                    innerV.Set("UnityPlayer.dll", validMiHoYo);

                    var backend = new FakeProcessBackend();
                    backend.UseRealLaunchValidation = true;
                    backend.AuthenticodeVerifier = new RecordingAuthenticodeVerifier(innerV, callLog);
                    backend.ContentInspector = new RecordingBinaryContentInspector(callLog, null);
                    backend.OnBeforeResolveFpsRva = p => callLog.Add("ResolveFpsRva:" + Path.GetFileName(p));
                    backend.OnCreateProcessCallback = p => callLog.Add("CreateProcess:" + Path.GetFileName(p));
                    backend.ModuleSize = 0x4000U; // Match BuildSyntheticPe SizeOfImage = 0x4000

                    using (var engine = new FpsUnlockerEngine(backend))
                    {
                        bool reqConfirm;
                        string err;
                        Assert(engine.StartGameAndUnlock(exePath, "", false, out reqConfirm, out err),
                            "Subcase A happy path should launch cleanly: " + err);
                        Assert(engine.StopMonitoring(), "Clean stop");
                    }

                    int idxAuthExe = callLog.IndexOf("Auth:PetitPlanet.exe");
                    int idxAuthDll = callLog.IndexOf("Auth:UnityPlayer.dll");
                    int idxPeExe = callLog.IndexOf("PE64:PetitPlanet.exe");
                    int idxFviExe = callLog.IndexOf("FVI:PetitPlanet.exe");
                    int idxPeDll = callLog.IndexOf("PE64:UnityPlayer.dll");
                    int idxFviDll = callLog.IndexOf("FVI:UnityPlayer.dll");
                    int idxRva = callLog.IndexOf("ResolveFpsRva:UnityPlayer.dll");
                    int idxCreate = callLog.IndexOf("CreateProcess:PetitPlanet.exe");

                    Assert(idxAuthExe >= 0 && idxAuthDll >= 0 && idxPeExe >= 0 && idxFviExe >= 0 &&
                           idxPeDll >= 0 && idxFviDll >= 0 && idxRva >= 0 && idxCreate >= 0,
                        "Subcase A must execute full pipeline; log=" + string.Join(" -> ", callLog.ToArray()));
                    Assert(idxAuthExe < idxPeExe && idxAuthExe < idxFviExe, "EXE Authenticode must run before EXE PE & FVI");
                    Assert(idxAuthDll < idxPeDll && idxAuthDll < idxFviDll, "DLL Authenticode must run before DLL PE & FVI");
                    Assert(idxAuthDll < idxPeExe, "BOTH binaries must complete Authenticode BEFORE any PE parsing begins");
                    Assert(idxPeExe < idxFviExe, "EXE PE check runs before EXE FVI");
                    Assert(idxPeDll < idxFviDll, "DLL PE check runs before DLL FVI");
                    Assert(idxFviDll < idxRva && idxRva < idxCreate, "ResolveFpsRva runs after identity+PE checks and before CreateProcess");
                }

                // Subcase B: EXE hard-rejected -> stops IMMEDIATELY after Auth:PetitPlanet.exe (no DLL Auth, no PE, no FVI, no RVA, no CreateProcess)
                {
                    var callLog = new List<string>();
                    var innerV = new FakeAuthenticodeVerifier();
                    innerV.Set("PetitPlanet.exe", badDigestEntry);
                    innerV.Set("UnityPlayer.dll", validMiHoYo);

                    var backend = new FakeProcessBackend();
                    backend.UseRealLaunchValidation = true;
                    backend.AuthenticodeVerifier = new RecordingAuthenticodeVerifier(innerV, callLog);
                    backend.ContentInspector = new RecordingBinaryContentInspector(callLog, null);
                    backend.OnBeforeResolveFpsRva = p => callLog.Add("ResolveFpsRva:" + Path.GetFileName(p));
                    backend.OnCreateProcessCallback = p => callLog.Add("CreateProcess:" + Path.GetFileName(p));

                    using (var engine = new FpsUnlockerEngine(backend))
                    {
                        bool reqConfirm;
                        string err;
                        Assert(!engine.StartGameAndUnlock(exePath, "", true, out reqConfirm, out err),
                            "Subcase B EXE hard reject must fail");
                        Assert(!reqConfirm, "Subcase B must not offer confirmation");
                    }

                    AssertEqual(1, callLog.Count, "Subcase B must stop immediately after EXE Auth; log=" + string.Join(" -> ", callLog.ToArray()));
                    AssertEqual("Auth:PetitPlanet.exe", callLog[0], "Only Auth:PetitPlanet.exe may execute on EXE hard reject");
                }

                // Subcase C: EXE valid, DLL hard-rejected -> ONLY Auth:EXE then Auth:DLL; ZERO PE, FVI, RVA, or CreateProcess!
                {
                    var callLog = new List<string>();
                    var innerV = new FakeAuthenticodeVerifier();
                    innerV.Set("PetitPlanet.exe", validMiHoYo);
                    innerV.Set("UnityPlayer.dll", badDigestEntry);

                    var backend = new FakeProcessBackend();
                    backend.UseRealLaunchValidation = true;
                    backend.AuthenticodeVerifier = new RecordingAuthenticodeVerifier(innerV, callLog);
                    backend.ContentInspector = new RecordingBinaryContentInspector(callLog, null);
                    backend.OnBeforeResolveFpsRva = p => callLog.Add("ResolveFpsRva:" + Path.GetFileName(p));
                    backend.OnCreateProcessCallback = p => callLog.Add("CreateProcess:" + Path.GetFileName(p));

                    using (var engine = new FpsUnlockerEngine(backend))
                    {
                        bool reqConfirm;
                        string err;
                        Assert(!engine.StartGameAndUnlock(exePath, "", true, out reqConfirm, out err),
                            "Subcase C DLL hard reject must fail");
                        Assert(!reqConfirm, "Subcase C must not offer confirmation");
                    }

                    AssertEqual(2, callLog.Count, "Subcase C must NOT parse any PE/FVI on DLL hard reject; log=" + string.Join(" -> ", callLog.ToArray()));
                    AssertEqual("Auth:PetitPlanet.exe", callLog[0], "Subcase C step 1");
                    AssertEqual("Auth:UnityPlayer.dll", callLog[1], "Subcase C step 2");
                }

                // Subcase D: DLL unsigned (unconfirmed) -> prompts confirmation BEFORE any PE/FVI parsing!
                {
                    var callLog = new List<string>();
                    var innerV = new FakeAuthenticodeVerifier();
                    innerV.Set("PetitPlanet.exe", validMiHoYo);
                    innerV.Set("UnityPlayer.dll", unsignedEntry);

                    var backend = new FakeProcessBackend();
                    backend.UseRealLaunchValidation = true;
                    backend.AuthenticodeVerifier = new RecordingAuthenticodeVerifier(innerV, callLog);
                    backend.ContentInspector = new RecordingBinaryContentInspector(callLog, null);
                    backend.OnBeforeResolveFpsRva = p => callLog.Add("ResolveFpsRva:" + Path.GetFileName(p));
                    backend.OnCreateProcessCallback = p => callLog.Add("CreateProcess:" + Path.GetFileName(p));

                    using (var engine = new FpsUnlockerEngine(backend))
                    {
                        bool reqConfirm;
                        string err;
                        Assert(!engine.StartGameAndUnlock(exePath, "", false, out reqConfirm, out err),
                            "Subcase D unconfirmed unsigned DLL must pause for confirmation");
                        Assert(reqConfirm, "Subcase D must request confirmation");
                    }

                    AssertEqual(2, callLog.Count, "Subcase D must NOT parse PE/FVI prior to user confirmation; log=" + string.Join(" -> ", callLog.ToArray()));
                    AssertEqual("Auth:PetitPlanet.exe", callLog[0], "Subcase D step 1");
                    AssertEqual("Auth:UnityPlayer.dll", callLog[1], "Subcase D step 2");
                }

                // Subcase E: Both unsigned & user confirms, but EXE fails PE64 check -> PE64 runs AFTER Auth and blocks CreateProcess!
                {
                    var callLog = new List<string>();
                    var innerV = new FakeAuthenticodeVerifier();
                    innerV.Set("PetitPlanet.exe", unsignedEntry);
                    innerV.Set("UnityPlayer.dll", unsignedEntry);

                    var backend = new FakeProcessBackend();
                    backend.UseRealLaunchValidation = true;
                    backend.AuthenticodeVerifier = new RecordingAuthenticodeVerifier(innerV, callLog);
                    backend.ContentInspector = new RecordingBinaryContentInspector(
                        callLog,
                        p => !string.Equals(Path.GetFileName(p), "PetitPlanet.exe", StringComparison.OrdinalIgnoreCase));
                    backend.OnBeforeResolveFpsRva = p => callLog.Add("ResolveFpsRva:" + Path.GetFileName(p));
                    backend.OnCreateProcessCallback = p => callLog.Add("CreateProcess:" + Path.GetFileName(p));

                    using (var engine = new FpsUnlockerEngine(backend))
                    {
                        bool reqConfirm;
                        string err;
                        Assert(!engine.StartGameAndUnlock(exePath, "", false, out reqConfirm, out err) && reqConfirm,
                            "Subcase E requires the initial prompt before confirmation");
                        callLog.Clear();
                        Assert(!engine.StartGameAndUnlock(exePath, "", true, out reqConfirm, out err),
                            "Subcase E must reject bad EXE PE64 even after user confirmation");
                        Assert(!reqConfirm, "PE failure must not ask for confirmation");
                        AssertEqual(0, backend.CreateProcessCallCount, "CreateProcess must not be invoked on PE64 failure");
                    }

                    AssertEqual(3, callLog.Count, "Subcase E runs Auth:EXE -> Auth:DLL -> PE64:EXE then stops; log=" + string.Join(" -> ", callLog.ToArray()));
                    AssertEqual("Auth:PetitPlanet.exe", callLog[0], "Subcase E step 1");
                    AssertEqual("Auth:UnityPlayer.dll", callLog[1], "Subcase E step 2");
                    AssertEqual("PE64:PetitPlanet.exe", callLog[2], "Subcase E step 3");
                }
            }
            finally
            {
                TryDeleteDirectory(tempDir);
            }
        }

        private static void TestR4AppConfigUserFacingPathRedaction()
        {
            string tempDir = Path.Combine(Path.GetTempPath(), "pp_fps_r4_redact_" + Guid.NewGuid().ToString("N"));
            try
            {
                Directory.CreateDirectory(tempDir);
                string cfgPath = Path.Combine(tempDir, "config.ini");

                var original = new AppConfig
                {
                    GamePath = @"D:\Games\PetitPlanet.exe",
                    TargetFps = 120,
                    LaunchArgs = "-popupwindow"
                };
                string err;
                Assert(original.Save(cfgPath, out err), "Initial config save failed: " + err);
                var updated = new AppConfig { TargetFps = 240 };

                // 1. C:\Users\Someone\... in File.Replace failure message is redacted in final user-facing error
                {
                    var ops = new FaultInjectingConfigFileOps();
                    ops.ReplaceAction = (s, d, b) =>
                    {
                        throw new UnauthorizedAccessException(@"Access to the path 'C:\Users\Someone\AppData\Local\PetitPlanetFpsUnlocker\config.ini' is denied.");
                    };

                    string preservedBak;
                    Assert(!updated.Save(cfgPath, ops, out preservedBak, out err), "Replace failure must return false");
                    Assert(err != null && err.IndexOf("Someone", StringComparison.OrdinalIgnoreCase) < 0,
                        "User-facing error must NOT expose C:\\Users\\Someone username: " + err);
                    Assert(err.IndexOf(@"C:\Users\", StringComparison.OrdinalIgnoreCase) < 0,
                        "User-facing error must NOT expose C:\\Users\\ prefix: " + err);
                    Assert(err.IndexOf("%USERPROFILE%", StringComparison.Ordinal) >= 0,
                        "User-facing error should replace C:\\Users\\Someone with %USERPROFILE%: " + err);
                }

                // 2. D:\Games\... and Chinese multi-path exception message are redacted in final user-facing error
                {
                    var ops = new FaultInjectingConfigFileOps();
                    ops.ReplaceAction = (s, d, b) =>
                    {
                        throw new IOException("无法将“D:\\Games\\PrivateFolder\\config.ini.tmp”替换为“D:\\Games\\PrivateFolder\\config.ini”。");
                    };

                    string preservedBak;
                    Assert(!updated.Save(cfgPath, ops, out preservedBak, out err), "Chinese path replace failure must return false");
                    Assert(err != null && err.IndexOf("PrivateFolder", StringComparison.OrdinalIgnoreCase) < 0,
                        "Non-user local drive directory must be redacted: " + err);
                    Assert(err.IndexOf(@"D:\Games\", StringComparison.OrdinalIgnoreCase) < 0,
                        "Drive directory D:\\Games\\ must not leak: " + err);
                    Assert(err.IndexOf(@"<local-path>\config.ini.tmp", StringComparison.Ordinal) >= 0 &&
                           err.IndexOf(@"<local-path>\config.ini", StringComparison.Ordinal) >= 0,
                        "Both paths in Chinese exception message should preserve filenames cleanly: " + err);
                }

                // 3. D:\Users\Someone\Games\...\config.ini.bak and non-user D:\Games\...\config.ini.bak redaction
                {
                    string redactedUsersD = AppConfig.RedactUserPath(@"D:\Users\Someone\Games\PetitPlanet\config.ini.deadbeef.bak");
                    Assert(redactedUsersD.IndexOf("Someone", StringComparison.OrdinalIgnoreCase) < 0 &&
                           redactedUsersD.IndexOf(@"D:\Users\", StringComparison.OrdinalIgnoreCase) < 0,
                        "D:\\Users\\Someone path must be redacted: " + redactedUsersD);
                    Assert(redactedUsersD.IndexOf("config.ini.deadbeef.bak", StringComparison.OrdinalIgnoreCase) >= 0,
                        "Backup filename must remain readable: " + redactedUsersD);

                    string redactedLocalD = AppConfig.RedactUserPath(@"D:\Games\SecretDir\PetitPlanet\config.ini.deadbeef.bak");
                    Assert(redactedLocalD.IndexOf("SecretDir", StringComparison.OrdinalIgnoreCase) < 0 &&
                           redactedLocalD.IndexOf(@"D:\Games\", StringComparison.OrdinalIgnoreCase) < 0,
                        "D:\\Games\\SecretDir path must be redacted: " + redactedLocalD);
                    AssertEqual(@"<local-path>\config.ini.deadbeef.bak", redactedLocalD,
                        "Non-user drive .bak path must redact to <local-path>\\<filename>");
                }

                // 4. Backup restore failure (cross-volume): user-facing error redacts BOTH exception paths AND .bak path,
                //    while actual filesystem operations still use raw unredacted paths and preserve the real .bak on disk!
                {
                    int copyCount = 0;
                    string actualBakWritten = null;
                    var ops = new FaultInjectingConfigFileOps();
                    ops.GetPathRootFunc = p => p.EndsWith(".tmp", StringComparison.OrdinalIgnoreCase) ? @"Z:\" : @"C:\";
                    ops.CopyAction = (s, d, o) =>
                    {
                        copyCount++;
                        if (copyCount == 1)
                        {
                            actualBakWritten = d;
                            File.Copy(s, d, o);
                            return;
                        }
                        if (copyCount == 2)
                        {
                            throw new IOException(@"Failed writing D:\Games\PersonalDrive\config.ini");
                        }
                        throw new IOException(@"Failed restoring from D:\Users\Someone\Games\PetitPlanet\config.ini.bak");
                    };

                    string preservedBak;
                    Assert(!updated.Save(cfgPath, ops, out preservedBak, out err), "Double failure must return false");

                    // Raw filesystem path MUST be intact and real .bak MUST exist on disk!
                    AssertEqual(actualBakWritten, preservedBak, "Actual filesystem backup path must remain untouched by redaction");
                    Assert(File.Exists(preservedBak), "Real .bak file must survive on disk");

                    // User-facing error MUST redact current user profile, Someone, and D:\Games\PersonalDrive!
                    string userProfile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
                    if (!string.IsNullOrEmpty(userProfile))
                        Assert(err.IndexOf(userProfile, StringComparison.OrdinalIgnoreCase) < 0, "User profile leaked in error: " + err);
                    Assert(err.IndexOf("PersonalDrive", StringComparison.OrdinalIgnoreCase) < 0, "Local drive folder leaked in error: " + err);
                    Assert(err.IndexOf("Someone", StringComparison.OrdinalIgnoreCase) < 0, "Other username leaked in error: " + err);
                    Assert(err.IndexOf(Path.GetFileName(preservedBak), StringComparison.OrdinalIgnoreCase) >= 0,
                        "User-facing error must still tell user the .bak filename: " + err);
                    Assert(err.IndexOf("备份已保留", StringComparison.Ordinal) >= 0,
                        "User-facing error must explicitly state backup is preserved: " + err);

                    string loadWarn;
                    AppConfig recovered = AppConfig.Load(preservedBak, out loadWarn);
                    AssertEqual(120, recovered.TargetFps, "Preserved real .bak reloads original TargetFps");
                    File.Delete(preservedBak);
                }

                // 5. Same-volume File.Replace + restore failure: user-facing error redacts temp/bak/profile paths while preserving real .bak
                {
                    var ops = new FaultInjectingConfigFileOps();
                    ops.ReplaceAction = (s, d, b) =>
                    {
                        File.Move(d, b);
                        throw new IOException(@"Replace failed on C:\Users\Someone\Private\config.ini");
                    };
                    ops.MoveAction = (s, d) =>
                    {
                        throw new IOException(@"Restore move failed for D:\Games\SecretBak\config.ini.bak");
                    };

                    string preservedBak;
                    Assert(!updated.Save(cfgPath, ops, out preservedBak, out err), "Replace+restore failure must return false");
                    Assert(File.Exists(preservedBak), "Real .bak must survive on disk after replace+restore failure");

                    string userProfile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
                    if (!string.IsNullOrEmpty(userProfile))
                        Assert(err.IndexOf(userProfile, StringComparison.OrdinalIgnoreCase) < 0, "User profile leaked: " + err);
                    Assert(err.IndexOf("Someone", StringComparison.OrdinalIgnoreCase) < 0, "Username leaked: " + err);
                    Assert(err.IndexOf("SecretBak", StringComparison.OrdinalIgnoreCase) < 0, "Local drive folder leaked: " + err);
                    Assert(err.IndexOf(Path.GetFileName(preservedBak), StringComparison.OrdinalIgnoreCase) >= 0,
                        "User-facing error must include redacted .bak filename: " + err);
                }

                // 6. Existing DiagLogger redaction remains fully intact (including multi-path & user paths)
                {
                    string logMulti = DiagLogger.RedactSensitivePaths(
                        @"Copy C:\Users\Someone\Secret\a.tmp to D:\Games\MyFolder\b.ini failed");
                    Assert(logMulti.IndexOf("Someone", StringComparison.OrdinalIgnoreCase) < 0, "Log redacts C:\\Users\\Someone: " + logMulti);
                    Assert(logMulti.IndexOf("MyFolder", StringComparison.OrdinalIgnoreCase) < 0, "Log redacts D:\\Games\\MyFolder: " + logMulti);
                    Assert(logMulti.IndexOf(@"%USERPROFILE%\Secret\a.tmp", StringComparison.Ordinal) >= 0, "Log keeps relative subpath: " + logMulti);
                    Assert(logMulti.IndexOf(@"<local-path>\b.ini", StringComparison.Ordinal) >= 0, "Log keeps local filename: " + logMulti);
                }
            }
            finally
            {
                TryDeleteDirectory(tempDir);
            }
        }
    }
}
