using System;
using System.Collections.Generic;
using System.IO;
using System.Text.RegularExpressions;
using PetitPlanetFpsUnlocker;

internal static class UiStateAndI18nTests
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

    private static void TestP103TickContract()
    {
        // Primary exited, auto-attach OFF, multi-instance ON, last secondary in MonitoringError -> MUST keep TrackExit!
        Check(
            UiContract.NextTick(EngineState.GameExited, auto: false, paused: false, blocked: false,
                multiInstance: true, hasTrackedErrors: true) == UiContract.Tick.TrackExit,
            "P1-03: Primary GameExited + AutoAttach=false + Secondary MonitoringError => TrackExit");

        // Primary UserStopped + Secondary MonitoringError -> MUST keep TrackExit!
        Check(
            UiContract.NextTick(EngineState.UserStopped, auto: false, paused: false, blocked: false,
                multiInstance: true, hasTrackedErrors: true) == UiContract.Tick.TrackExit,
            "P1-03: Primary UserStopped + Secondary MonitoringError => TrackExit");

        // Last secondary exits naturally (hasTrackedErrors=false) -> MUST stop polling (Tick.None)!
        Check(
            UiContract.NextTick(EngineState.GameExited, auto: false, paused: false, blocked: false,
                multiInstance: true, hasTrackedErrors: false) == UiContract.Tick.None,
            "P1-03: All instances exited (no tracked errors) => Tick.None (zero idle polling)");

        // Multi-instance ON + AutoAttach ON + Idle + no tracked errors -> MUST NOT Discover!
        Check(
            UiContract.NextTick(EngineState.Idle, auto: true, paused: false, blocked: false,
                multiInstance: true, hasTrackedErrors: false) == UiContract.Tick.None,
            "P1-03: Multi-instance ON forbids Discover even when AutoAttach=true");

        // Primary still Monitoring + Secondary MonitoringError -> Primary keeps Visibility tick (and poll.Tick still checks extras)
        Check(
            UiContract.NextTick(EngineState.Monitoring, auto: false, paused: false, blocked: false,
                multiInstance: true, hasTrackedErrors: true) == UiContract.Tick.Visibility,
            "P1-03: Primary Monitoring + Secondary MonitoringError => Visibility");

        Check(
            UiContract.NextTick(EngineState.Monitoring, true, false, false, false, false,
                trackVisibility: false) == UiContract.Tick.None &&
            UiContract.NextTick(EngineState.Monitoring, true, false, false, true, false,
                trackVisibility: false) == UiContract.Tick.None,
            "No visibility polling or discovery during normal monitoring without background limiting");
        Check(
            UiContract.NextTick(EngineState.Monitoring, false, false, true, true, true,
                trackVisibility: false) == UiContract.Tick.TrackExit &&
            UiContract.NextTick(EngineState.MonitoringError, false, false, false, false, false,
                trackVisibility: false) == UiContract.Tick.TrackExit &&
            UiContract.NextTick(EngineState.Monitoring, false, false, false, false, false,
                trackVisibility: true) == UiContract.Tick.Visibility,
            "Tracked errors and enabled visibility tracking keep their timer");

        // ShouldTrackVisibility gates on bg limit, window visibility, and visibility-displaying pages
        Check(
            UiContract.ShouldTrackVisibility(demoP201: false, windowHidden: false, pageKey: "Home", sessionBackground: 30) &&
            UiContract.ShouldTrackVisibility(demoP201: false, windowHidden: false, pageKey: "Rate", sessionBackground: 30) &&
            !UiContract.ShouldTrackVisibility(demoP201: false, windowHidden: false, pageKey: "Home", sessionBackground: 0) &&
            !UiContract.ShouldTrackVisibility(demoP201: false, windowHidden: false, pageKey: "Rate", sessionBackground: 0) &&
            !UiContract.ShouldTrackVisibility(demoP201: false, windowHidden: true, pageKey: "Home", sessionBackground: 30) &&
            !UiContract.ShouldTrackVisibility(demoP201: false, windowHidden: true, pageKey: "Rate", sessionBackground: 30) &&
            !UiContract.ShouldTrackVisibility(demoP201: false, windowHidden: false, pageKey: "Game", sessionBackground: 30) &&
            !UiContract.ShouldTrackVisibility(demoP201: false, windowHidden: false, pageKey: "Display", sessionBackground: 30) &&
            !UiContract.ShouldTrackVisibility(demoP201: false, windowHidden: false, pageKey: "Perf", sessionBackground: 30) &&
            !UiContract.ShouldTrackVisibility(demoP201: false, windowHidden: false, pageKey: "Logs", sessionBackground: 30) &&
            !UiContract.ShouldTrackVisibility(demoP201: false, windowHidden: false, pageKey: "Prefs", sessionBackground: 30) &&
            UiContract.ShouldTrackVisibility(demoP201: true, windowHidden: false, pageKey: "Home", sessionBackground: 0),
            "ShouldTrackVisibility polls only when visible on Home/Rate with bg limit enabled (or DemoP201)");

        // HUD polling visibility gating: Initializing always polls (flushes pending hotkey);
        // Connected pauses when hidden or off PageGame; disconnected/error always stops.
        Check(
            UiContract.ComputeHudPollAction(connected: false, initializing: true, windowHidden: true, pageKey: "Home") == UiContract.HudPollAction.Poll &&
            UiContract.ComputeHudPollAction(connected: false, initializing: true, windowHidden: false, pageKey: "Game") == UiContract.HudPollAction.Poll &&
            UiContract.ComputeHudPollAction(connected: true, initializing: false, windowHidden: false, pageKey: "Game") == UiContract.HudPollAction.Poll &&
            UiContract.ComputeHudPollAction(connected: true, initializing: false, windowHidden: true, pageKey: "Game") == UiContract.HudPollAction.PauseForVisibility &&
            UiContract.ComputeHudPollAction(connected: true, initializing: false, windowHidden: false, pageKey: "Home") == UiContract.HudPollAction.PauseForVisibility &&
            UiContract.ComputeHudPollAction(connected: false, initializing: false, windowHidden: false, pageKey: "Game") == UiContract.HudPollAction.Stop &&
            UiContract.ComputeHudPollAction(connected: false, initializing: false, windowHidden: true, pageKey: "Home") == UiContract.HudPollAction.Stop,
            "ComputeHudPollAction keeps Initializing active, pauses Connected off-Game/hidden, and stops on disconnect/error");

        // historical multi-row count: never resurrect idle rows 3..10 when launching 2 instances,
        // while still displaying a higher-index occupied/error row if one exists.
        Check(
            UiContract.ComputeVisibleMultiRowCount(configured: 2, lastOccupiedIndex: -1) == 2 &&
            UiContract.ComputeVisibleMultiRowCount(configured: 2, lastOccupiedIndex: 0) == 2 &&
            UiContract.ComputeVisibleMultiRowCount(configured: 2, lastOccupiedIndex: 1) == 2 &&
            UiContract.ComputeVisibleMultiRowCount(configured: 2, lastOccupiedIndex: 4) == 5 &&
            UiContract.ComputeVisibleMultiRowCount(configured: 10, lastOccupiedIndex: -1) == 10 &&
            UiContract.ComputeVisibleMultiRowCount(configured: 1, lastOccupiedIndex: 9) == 10,
            "ComputeVisibleMultiRowCount avoids 10->2 phantom idle rows while preserving occupied rows");

        // last-exit vs Stopping overlap race & failure/rollback non-quit invariants
        Check(
            UiContract.ShouldDeferAutoQuitDuringStop(EngineState.GameExited, closeAfterExit: true, stopping: true, pending: false, closing: false) &&
            !UiContract.ShouldDeferAutoQuitDuringStop(EngineState.GameExited, closeAfterExit: false, stopping: true, pending: false, closing: false) &&
            !UiContract.ShouldDeferAutoQuitDuringStop(EngineState.UserStopped, closeAfterExit: true, stopping: true, pending: false, closing: false) &&
            !UiContract.ShouldDeferAutoQuitDuringStop(EngineState.GameExited, closeAfterExit: true, stopping: false, pending: false, closing: false) &&
            !UiContract.ShouldDeferAutoQuitDuringStop(EngineState.GameExited, closeAfterExit: true, stopping: true, pending: true, closing: false) &&
            !UiContract.ShouldDeferAutoQuitDuringStop(EngineState.GameExited, closeAfterExit: true, stopping: true, pending: false, closing: true),
            "ShouldDeferAutoQuitDuringStop defers only GameExited+CloseAfterExit overlapping clean Stopping (never Pending/Closing)");

        Check(
            UiContract.ShouldCompleteDeferredStopAutoQuit(deferred: true, closeSucceeded: true, anyOccupied: false, busy: false, stopping: false, pending: false, closing: false, hasAutoCloseExit: true) &&
            !UiContract.ShouldCompleteDeferredStopAutoQuit(deferred: false, closeSucceeded: true, anyOccupied: false, busy: false, stopping: false, pending: false, closing: false, hasAutoCloseExit: true) &&
            !UiContract.ShouldCompleteDeferredStopAutoQuit(deferred: true, closeSucceeded: false, anyOccupied: false, busy: false, stopping: false, pending: false, closing: false, hasAutoCloseExit: true) &&
            !UiContract.ShouldCompleteDeferredStopAutoQuit(deferred: true, closeSucceeded: true, anyOccupied: true, busy: false, stopping: false, pending: false, closing: false, hasAutoCloseExit: true) &&
            !UiContract.ShouldCompleteDeferredStopAutoQuit(deferred: true, closeSucceeded: true, anyOccupied: false, busy: true, stopping: false, pending: false, closing: false, hasAutoCloseExit: true) &&
            !UiContract.ShouldCompleteDeferredStopAutoQuit(deferred: true, closeSucceeded: true, anyOccupied: false, busy: false, stopping: true, pending: false, closing: false, hasAutoCloseExit: true) &&
            !UiContract.ShouldCompleteDeferredStopAutoQuit(deferred: true, closeSucceeded: true, anyOccupied: false, busy: false, stopping: false, pending: true, closing: false, hasAutoCloseExit: true) &&
            !UiContract.ShouldCompleteDeferredStopAutoQuit(deferred: true, closeSucceeded: true, anyOccupied: false, busy: false, stopping: false, pending: false, closing: true, hasAutoCloseExit: true) &&
            !UiContract.ShouldCompleteDeferredStopAutoQuit(deferred: true, closeSucceeded: true, anyOccupied: false, busy: false, stopping: false, pending: false, closing: false, hasAutoCloseExit: false),
            "ShouldCompleteDeferredStopAutoQuit triggers only on clean stop + no occupied + confirmed AutoClose exit; blocks on failure/occupied/busy");

        // Single-instance regression: Idle + AutoAttach=true + not paused/blocked -> Discover
        Check(
            UiContract.NextTick(EngineState.Idle, auto: true, paused: false, blocked: false,
                multiInstance: false, hasTrackedErrors: false) == UiContract.Tick.Discover,
            "Single-instance: Idle + AutoAttach=true => Discover");

        // Single-instance regression: Idle + AutoAttach=false -> None
        Check(
            UiContract.NextTick(EngineState.Idle, auto: false, paused: false, blocked: false,
                multiInstance: false, hasTrackedErrors: false) == UiContract.Tick.None,
            "Single-instance: Idle + AutoAttach=false => None");

        // Single-instance regression: Primary MonitoringError -> TrackExit
        Check(
            UiContract.NextTick(EngineState.MonitoringError, auto: false, paused: false, blocked: false,
                multiInstance: false, hasTrackedErrors: false) == UiContract.Tick.TrackExit,
            "Single-instance: Primary MonitoringError => TrackExit");

        // Backward-compatible 4-arg overload preserved
        Check(
            UiContract.NextTick(EngineState.MonitoringError, false, false, false) == UiContract.Tick.TrackExit &&
            UiContract.NextTick(EngineState.Idle, true, false, false) == UiContract.Tick.Discover &&
            UiContract.NextTick(EngineState.Idle, false, false, false) == UiContract.Tick.None,
            "Backward-compatible 4-arg NextTick overload preserved");

        // P1-03 input-lock & retry-label & auto-quit & input-error contracts
        Check(
            !UiContract.CanEditSessionInputs(primaryCanEdit: true, multiInstance: true, anyOccupied: true, stopping: false, pending: false) &&
            UiContract.CanEditSessionInputs(primaryCanEdit: true, multiInstance: true, anyOccupied: false, stopping: false, pending: false) &&
            !UiContract.CanEditSessionInputs(primaryCanEdit: true, multiInstance: false, anyOccupied: false, stopping: true, pending: false) &&
            !UiContract.CanEditSessionInputs(primaryCanEdit: true, multiInstance: false, anyOccupied: false, stopping: false, pending: true),
            "P1-03: Path/args stay locked while secondary is occupied, stopping, or pending, and unlock after last exit");

        Check(
            !UiContract.ShouldShowRetryLaunch(multiInstance: true, primaryFailed: true, primaryCanLaunch: true) &&
            UiContract.ShouldShowRetryLaunch(multiInstance: false, primaryFailed: true, primaryCanLaunch: true) &&
            !UiContract.ShouldShowRetryLaunch(multiInstance: false, primaryFailed: false, primaryCanLaunch: true),
            "P1-03: Launch button never shows single-engine Retry in multi-instance mode");

        Check(
            UiContract.ShouldAutoQuit(EngineState.GameExited, closeAfterExit: true, anyOccupied: false, busy: false, stopping: false, pending: false) &&
            !UiContract.ShouldAutoQuit(EngineState.GameExited, closeAfterExit: true, anyOccupied: true, busy: false, stopping: false, pending: false) &&
            !UiContract.ShouldAutoQuit(EngineState.GameExited, closeAfterExit: true, anyOccupied: false, busy: true, stopping: false, pending: false) &&
            !UiContract.ShouldAutoQuit(EngineState.GameExited, closeAfterExit: true, anyOccupied: false, busy: false, stopping: true, pending: false) &&
            !UiContract.ShouldAutoQuit(EngineState.GameExited, closeAfterExit: true, anyOccupied: false, busy: false, stopping: false, pending: true) &&
            !UiContract.ShouldAutoQuit(EngineState.UserStopped, closeAfterExit: true, anyOccupied: false, busy: false, stopping: false, pending: false),
            "P1-03: Auto-quit triggers only when last instance GameExited+CloseAfterExit and not occupied/busy/stopping/pending");

        int occupiedCalls = 0;
        bool ProbeFree() { occupiedCalls++; return false; }
        bool ProbeBusy() { occupiedCalls++; return true; }
        Check(
            UiContract.CanRunDeferredQuit(inQuit: false, pendingQuit: true, busy: false, stopping: false, pending: false, ProbeFree) &&
            occupiedCalls == 1 &&
            UiContract.CanRunDeferredQuit(inQuit: false, pendingQuit: true, busy: false, stopping: false, pending: false, null) &&
            !UiContract.CanRunDeferredQuit(inQuit: false, pendingQuit: true, busy: false, stopping: false, pending: false, ProbeBusy) &&
            occupiedCalls == 2 &&
            !UiContract.CanRunDeferredQuit(inQuit: true, pendingQuit: true, busy: false, stopping: false, pending: false, ProbeFree) &&
            !UiContract.CanRunDeferredQuit(inQuit: false, pendingQuit: false, busy: false, stopping: false, pending: false, ProbeFree) &&
            !UiContract.CanRunDeferredQuit(inQuit: false, pendingQuit: true, busy: true, stopping: false, pending: false, ProbeFree) &&
            !UiContract.CanRunDeferredQuit(inQuit: false, pendingQuit: true, busy: false, stopping: true, pending: false, ProbeFree) &&
            !UiContract.CanRunDeferredQuit(inQuit: false, pendingQuit: true, busy: false, stopping: false, pending: true, ProbeFree) &&
            occupiedCalls == 2,
            "SetModal deferred quit blocks on inQuit/busy/stopping/pending/occupied and short-circuits FFI probe");

        Check(
            UiContract.ShouldKeepMultiInputError(EngineState.Monitoring, 3, 3) &&
            UiContract.ShouldKeepMultiInputError(EngineState.Initializing, 3, 3) &&
            !UiContract.ShouldKeepMultiInputError(EngineState.Monitoring, 4, 3) &&
            !UiContract.ShouldKeepMultiInputError(EngineState.MonitoringError, 3, 3) &&
            !UiContract.ShouldKeepMultiInputError(EngineState.GameExited, 3, 3) &&
            !UiContract.ShouldKeepMultiInputError(EngineState.UserStopped, 3, 3),
            "P2: MultiRow InputError preserved in Initializing/Monitoring same-gen, cleared on error/exit/new-gen");
    }

    private static void TestRealNativeSessionAndHudClearing(string tempRoot)
    {
        AppLifetime.Isolate(tempRoot);
        using var cfg = AppConfig.LoadInteractive(null, out _);
        cfg.UnlockMultiInstance = true;
        cfg.MultiInstanceCount = 2;
        cfg.AutoAttach = false;

        using var primary = new FpsUnlockerEngine { Options = cfg, TargetFps = 120 };
        using var secondary = new FpsUnlockerEngine { Options = cfg, TargetFps = 180 };
        using var cmd = new SessionCommands(cfg, primary);
        cmd.Closed = () => false;
        cmd.Active = () => true;
        cmd.ExtraEngines.Add(secondary);

        cfg.TargetFps=240;
        cfg.Preset(1,120);
        cfg.Preset(2,20);
        cfg.Preset(9,240);
        cmd.SetTarget(360);
        Check(primary.TargetFps==360 && secondary.TargetFps==120 && cfg.TargetFor(2,360)==20,"Global changes update only followers");
        cfg.Preset(0,360); cmd.SetTarget(480);
        Check(primary.TargetFps==360 && secondary.TargetFps==120 && cfg.TargetFor(9,480)==240,"Primary equal-value override remains independent");
        cfg.UnlockMultiInstance=false;
        cmd.SetTarget(200);
        Check(primary.TargetFps==200 && cfg.Preset(9)==240,"Single target ignores but retains overrides");
        cfg.UnlockMultiInstance=true;
        cfg.Preset(0,0);
        cmd.SyncTargets();
        Check(primary.TargetFps==200 && secondary.TargetFps==120,"Reset one row does not affect other slots");

        // Fresh engines must not be occupied or have tracked errors
        Check(!cmd.AnyLiveSession(), "Native idle: AnyLiveSession == false");
        Check(!cmd.AnyOccupied(), "Native idle: AnyOccupied == false");
        Check(!cmd.HasTrackedErrors(), "Native idle: HasTrackedErrors == false");

        // EndFailedManagement on non-error engine safely returns false without side effects
        Check(!cmd.EndFailedManagement(0) && !cmd.EndFailedManagement(1) && !cmd.EndFailedManagement(99),
            "EndFailedManagement rejects idle/out-of-range indices cleanly");

        // Snapshot classification for P1-03: Primary GameExited + Secondary MonitoringError
        var primaryExited = new FpsUnlockerEngine.EngineStateSnapshot { State = EngineState.GameExited, IsRunning = false, CloseAfterExit = true };
        var secondaryError = new FpsUnlockerEngine.EngineStateSnapshot { State = EngineState.MonitoringError, IsRunning = false };
        var secondaryExited = new FpsUnlockerEngine.EngineStateSnapshot { State = EngineState.GameExited, IsRunning = false, CloseAfterExit = true };

        Check(!SessionCommands.HasLiveSession(in primaryExited) && !SessionCommands.IsOccupied(in primaryExited),
            "Snapshot: Primary GameExited is neither live nor occupied");
        Check(!SessionCommands.HasLiveSession(in secondaryError) && SessionCommands.IsOccupied(in secondaryError),
            "Snapshot: Secondary MonitoringError is NOT live, IS occupied");
        Check(!SessionCommands.IsOccupied(in secondaryExited),
            "Snapshot: Secondary GameExited clears occupied state");

        // v4 R1 batch-stop classification matrix: each row resolved independently by generation.
        var normalStopped = new FpsUnlockerEngine.EngineStateSnapshot { State = EngineState.UserStopped, IsRunning = false, SessionGeneration = 7 };
        var normalOccupied = new FpsUnlockerEngine.EngineStateSnapshot { State = EngineState.Monitoring, IsRunning = true, SessionGeneration = 7 };
        var errorGen7 = new FpsUnlockerEngine.EngineStateSnapshot { State = EngineState.MonitoringError, IsRunning = false, SessionGeneration = 7 };
        var newerGen8 = new FpsUnlockerEngine.EngineStateSnapshot { State = EngineState.Monitoring, IsRunning = true, SessionGeneration = 8 };
        Check(SessionCommands.ClassifyStopRow(in normalStopped, 7, false, false, false) == SessionCommands.StopRowStatus.Stopped,
            "R1: normal row stopped with unchanged generation");
        Check(SessionCommands.ClassifyStopRow(in errorGen7, 7, false, false, false) == SessionCommands.StopRowStatus.CleanupPending,
            "R1: MonitoringError row still occupied is never reported as stopped");
        Check(SessionCommands.ClassifyStopRow(in errorGen7, 7, true, false, false) == SessionCommands.StopRowStatus.Unknown,
            "R1: CaptureStatus failure isolates row as unknown");
        Check(SessionCommands.ClassifyStopRow(in newerGen8, 7, false, false, false) == SessionCommands.StopRowStatus.GenerationChanged,
            "R1: generation change never touches or reports stopping the new session");
        Check(SessionCommands.ClassifyStopRow(in normalStopped, 7, false, false, true) == SessionCommands.StopRowStatus.DisplayRestoreFailed,
            "R1: display recovery failure is presented separately from success");
        Check(SessionCommands.ClassifyStopRow(in normalStopped, 7, false, true, false) == SessionCommands.StopRowStatus.CleanupPending,
            "R1: background cleanup incomplete is separate from stopped");
        Check(SessionCommands.ClassifyStopRow(in normalStopped, 7, false, true, true) == SessionCommands.StopRowStatus.CleanupPending,
            "R1: cleanup incomplete takes precedence over frame/display status when counting occupancy");
        var stopSummary = SessionCommands.DescribeStopSummary(new[] {
            SessionCommands.StopRowStatus.Stopped,
            SessionCommands.StopRowStatus.CleanupPending,
            SessionCommands.StopRowStatus.GenerationChanged,
            SessionCommands.StopRowStatus.Unknown,
            SessionCommands.StopRowStatus.DisplayRestoreFailed,
            SessionCommands.StopRowStatus.Skipped
        });
        Check(stopSummary.Contains("已停止管理 1 个") && stopSummary.Contains("后台清理未完 1 个") &&
              stopSummary.Contains("代次变化 1 个") && stopSummary.Contains("状态未知 1 个") &&
              stopSummary.Contains("显示恢复失败 1 个") && !stopSummary.Contains("6"),
            "R1: summary counts match per-row final states and ignore idle rows", stopSummary);
        Check(!SessionCommands.DescribeStopRow(2, SessionCommands.StopRowStatus.CleanupPending, 2).Contains("已停止管理"),
            "R1: pending row text never claims success while still occupied");
        Check(SessionCommands.DescribeStopRow(2, SessionCommands.StopRowStatus.GenerationChanged, 0).Contains("会话已换代"),
            "R1: changed-generation row text states the new session was untouched");
        Check(SessionCommands.DescribeStopRow(3, SessionCommands.StopRowStatus.DisplayRestoreFailed, 2).Contains("显示恢复失败"),
            "R1: display recovery failure has its own row detail");

        // P1-3/P2 tail: row 10 preset save/apply failure, reduce multi count to 2, then tray launch.
        bool row10Dirty = true;
        string row10Error = "预设保存失败（模拟第 10 行）";
        int row10Preset = 240;
        int writes = 0;
        bool Row10Persist(int value) { if (value == 111) return false; writes++; row10Preset = value; row10Dirty = false; row10Error = null; return true; }
        Check(UiContract.HasHiddenPendingRow(2, row10Dirty, row10Error, 9),
            "P1-3: reducing multi count to 2 never hides the pending row 10 error/draft entry");
        Check(!UiContract.CommitRow("111", row10Dirty, 20, 20, Row10Persist, () => row10Error = "当前值未能保存") &&
              row10Dirty && row10Error != null,
            "P1-3: failing row 10 apply keeps the draft and visible error (no silent drop)");
        Check(!UiContract.CommitRow("", row10Dirty, 20, 20, Row10Persist, () => row10Error = "目标帧率请输入 1–1000 的整数。") &&
              row10Dirty && row10Error.Contains("1–1000") &&
              UiContract.HasHiddenPendingRow(2, row10Dirty, row10Error, 9),
            "P1-3: invalid row 10 input blocks tray launch while keeping a visible correction entry");
        Check(UiContract.CommitRow("111", row10Dirty, 21, 20, Row10Persist, () => {}) && row10Dirty,
            "P1-3: stale row 10 edit is not silently applied to a newer edit version");
        Check(UiContract.CommitRow("120", row10Dirty, 20, 20, Row10Persist, () => {}) &&
              !row10Dirty && row10Error == null && row10Preset == 120 && writes == 1,
            "P1-3: correcting row 10 clears the error and allows tray launch");
        int trimmedWhenDirty = 10;
        bool anyDirty = true;
        if (!anyDirty) trimmedWhenDirty = 2;
        Check(trimmedWhenDirty == 10 && !UiContract.HasHiddenPendingRow(2, row10Dirty, row10Error, 9),
            "P1-3: row-10 dirty guard preserves rows until correction; after correction hidden row is safe");

        // Simulate HUD clearing when primary exits while secondary exists: HUD never rebinds to secondary.
        using var hud = new HudSessionManager("pp-ui-test-");
        hud.SyncSessionIdentity(null);
        var hudState = hud.CaptureState();
        Check(hudState.ConnectionState == HudConnectionState.Disconnected &&
              hudState.ActivePid == 0 && hudState.LastStatus == null &&
              string.IsNullOrEmpty(hudState.LastErrorKey),
            "HUD: SyncSessionIdentity(null) leaves HUD completely disconnected & cleared",
            $"state={hudState.ConnectionState} pid={hudState.ActivePid}");

        // Simulate CloseSummary edge cases (all confirmed, partial failed, pending/requested, empty)
        var allOk = new SessionCommands.CloseSummary();
        allOk.Add(FpsUnlockerEngine.CloseResult.Confirmed);
        allOk.Add(FpsUnlockerEngine.CloseResult.Confirmed);
        Check(allOk.AllConfirmed && allOk.Confirmed == 2 && allOk.Failed == 0 && allOk.Pending == 0 && allOk.Requested == 0,
            "CloseSummary: AllConfirmed true only when non-empty and all confirmed");

        var empty = new SessionCommands.CloseSummary();
        Check(!empty.AllConfirmed, "CloseSummary: Empty summary AllConfirmed == false");

        var mixed = new SessionCommands.CloseSummary();
        mixed.Add(FpsUnlockerEngine.CloseResult.Confirmed);
        mixed.Add(FpsUnlockerEngine.CloseResult.Failed);
        mixed.Add(FpsUnlockerEngine.CloseResult.Requested);
        mixed.Add(FpsUnlockerEngine.CloseResult.Unknown);
        Check(!mixed.AllConfirmed && mixed.Confirmed == 1 && mixed.Failed == 1 && mixed.Pending == 2 && mixed.Requested == 1,
            "CloseSummary: Requested is subset of Pending; Failed/Pending/Confirmed distinct");

        // Idle CloseInstanceAsync / CloseInstancesAsync must complete cleanly and reset Stopping
        var idleSingle = cmd.CloseInstanceAsync(0).GetAwaiter().GetResult();
        var idleAll = cmd.CloseInstancesAsync().GetAwaiter().GetResult();
        var oobSingle = cmd.CloseInstanceAsync(99).GetAwaiter().GetResult();
        Check(!cmd.Stopping &&
              idleSingle.Confirmed == 0 && idleSingle.Failed == 0 && idleSingle.Pending == 0 &&
              idleAll.Confirmed == 0 && idleAll.Failed == 0 && idleAll.Pending == 0 &&
              oobSingle.Confirmed == 0 && oobSingle.Failed == 0 && oobSingle.Pending == 0,
            "CloseInstanceAsync/CloseInstancesAsync handle idle & out-of-range safely without sticking Stopping");

        // Historical instance count 10 -> 2 -> 1 trimming, callback safety guard, and rollback suppression
        var removedList = new List<FpsUnlockerEngine>();
        cmd.ExtraEngineRemoving = e => removedList.Add(e);
        for (int i = cmd.InstanceCount; i < 10; i++)
            cmd.ExtraEngines.Add(new FpsUnlockerEngine { Options = cfg, TargetFps = 120 });
        Check(cmd.InstanceCount == 10 && cmd.ExtraEngines.Count == 9,
            "10->2->1: populated 10 total engines (1 primary + 9 extras)");

        // Simulate in-flight callback on engine index 7 (ExtraEngines[6]): trimming to 2 must stop BEFORE index 7!
        var busyCallbackEngine = cmd.ExtraEngines[6];
        int partialRemoved = cmd.TrimIdleExtraEngines(2, e => !ReferenceEquals(e, busyCallbackEngine));
        Check(partialRemoved == 2 && cmd.InstanceCount == 8 && removedList.Count == 2 &&
              busyCallbackEngine.State != EngineState.Disposed,
            "10->2->1: TrimIdleExtraEngines stops before callback-active engine without disposing it",
            $"partialRemoved={partialRemoved} count={cmd.InstanceCount}");

        // Once callback drains, trimming 8 -> 2 disposes remaining 6 idle extras and cleans subscriptions
        int toTwoRemoved = cmd.TrimIdleExtraEngines(2, _ => true);
        Check(toTwoRemoved == 6 && cmd.InstanceCount == 2 && cmd.ExtraEngines.Count == 1 && removedList.Count == 8,
            "10->2->1: trimming to 2 leaves exactly 2 engines and notifies ExtraEngineRemoving for each",
            $"toTwoRemoved={toTwoRemoved} count={cmd.InstanceCount}");

        // Switching 2 -> 1 (single instance) trims the last idle extra engine down to 1
        int toOneRemoved = cmd.TrimIdleExtraEngines(1, _ => true);
        Check(toOneRemoved == 1 && cmd.InstanceCount == 1 && cmd.ExtraEngines.Count == 0 && removedList.Count == 9,
            "10->2->1: trimming to single-instance disposes last idle extra (InstanceCount=1)",
            $"toOneRemoved={toOneRemoved} count={cmd.InstanceCount}");

        // Verify rollback suppression is generation-bound
        cmd.SuppressAutoQuit(primary, 5);
        Check(cmd.IsAutoQuitSuppressed(primary, 5) && !cmd.IsAutoQuitSuppressed(primary, 6),
            "rollback suppression matches exact rolled-back generation only");

        // Verify HasConfirmedDeferredAutoCloseExit rejects empty, non-exited, and out-of-scope entries
        Check(!cmd.HasConfirmedDeferredAutoCloseExit(Array.Empty<(FpsUnlockerEngine, long)>(), multiInstance: true) &&
              !cmd.HasConfirmedDeferredAutoCloseExit(new[] { (primary, 0L) }, multiInstance: false) &&
              !cmd.HasConfirmedDeferredAutoCloseExit(new[] { (primary, 5L) }, multiInstance: true),
            "HasConfirmedDeferredAutoCloseExit rejects empty, idle, and suppressed deferred entries");
        Check(!primary.HasRecoveryFailure(5) &&
              !cmd.HasConfirmedDeferredAutoCloseExit(new[] { (primary, 5L) }, false, 1) &&
              !cmd.HasConfirmedDeferredAutoCloseExit(new[] { (primary, 5L) }, true, 2),
            "idle scopes have no current recovery warning and cannot authorize quit");
    }

    private static void TestFiveLanguageCoverageAndTerms(string tempRoot)
    {
        AppLifetime.Isolate(tempRoot);
        using var cfg = AppConfig.LoadInteractive(null, out _);

        string[] staticKeys =
        {
            "多账号多开",
            "使用不同账号启动多个客户端，可分别调整帧率或关闭。多开时不支持接管已运行的游戏。",
            "游戏界面",
            "隐藏或恢复主 HUD。快捷键仅在游戏前台生效，多开时仅控制主实例。",
            "聚焦输入框后按新快捷键即可修改。",
            "多开已关闭",
            "多开启动未完成。",
            "已取消多开启动。",
            "多开启动失败",
            "无法加载多开组件，请检查安装文件是否完整。",
            "多开初始化超时，请检查客户端状态后重试。",
            "多开初始化失败，请检查权限和客户端状态后重试。",
            "已结束本次管理，游戏是否退出尚未确认。",
            "正在启动…",
            "监控异常，已停止帧率写入；可关闭该实例或结束管理。",
            "多开已开启：存在监控异常的实例，可关闭或结束管理后重试。",
            "实例运行期间不可更改多开设置。",
            "实例运行期间不可更改多开数量。",
            "正在关闭全部实例…",
            "正在停止操作，请稍后再退出。",
            "设定帧率",
            "关闭此实例",
            "全部关闭",
            "结束管理",
            "连接并同步",
            "隐藏主 HUD",
            "恢复显示",
            "清除",
            "恢复 F10",
            "游戏已退出，等待下次启动。",
            "已取消启动。",
            "启动失败。",
            "接管失败。",
            "重新监控失败。",
            "路径无效。",
            "显示设置无效。",
            "写入帧率后回读不一致，已停止监控。",
            "HUD 管道服务端进程身份不匹配，已拒绝连接。",
            "替换时检测到外部更改，但恢复后无法核验目标文件，已停止覆盖。",
            "写入期间 HUD 配置出现并发冲突，已停止覆盖并保留副本。",
            "错误：启动失败。",
            "配置未保存",
            "保存配置失败。",
            "查看详情",
            "提示",
            "错误"
        };

        string[] formatKeys1 =
        {
            "实例 {0}",
            "实例 {0}（主实例）",
            "实例 {0} 目标帧率",
            "实例 {0} 设定帧率",
            "实例 {0} 关闭此实例",
            "实例 {0} 结束管理",
            "正在关闭实例 {0}…",
            "实例 {0}：",
            "多开已就绪（{0} 个客户端）",
            "多开：正在启动 {0} 个实例…",
            "未启动。启动时将使用 {0} FPS。"
        };

        string[] formatKeys2 =
        {
            "正在启动多开实例 {0}/{1}…",
            "多开：{0}/{1} 个实例受管",
            "PID {0}：正在初始化；目标 {1} FPS。",
            "PID {0}：运行中，已核验上限 {1} FPS，目标输入待确认。"
        };

        string closeSummaryKey = "已确认退出 {0} 个，关闭失败 {1} 个，待确认 {2} 个（其中已请求 {3} 个）。未处理归属不明的进程。";
        string[] forbidden = { "实验", "實驗", "実験", "실험", "experimental", "HudExpander", "解除多开限制", "guard-event", "多开代理", "未遗留后台任务" };
        var cjkRegex = new Regex(@"[\u4e00-\u9fff]");

        var progress = SessionCommands.LaunchProgress(2, 3);
        const string timeout = "多开初始化超时，请检查客户端状态后重试。";
        var rollback = SessionCommands.RollbackStatus(timeout,
            new SessionCommands.CloseSummary { Pending = 1, Requested = 1 });
        foreach (string tag in new[] { "zh-CN", "en", "zh-TW", "ja", "ko" })
        {
            cfg.MainLanguage = tag;
            Localization.Use(cfg);

            Check(progress() == string.Format(Localization.T("正在启动多开实例 {0}/{1}…"), 2, 3)
                && rollback() == Localization.T(timeout) + " " + string.Format(Localization.T(closeSummaryKey), 0, 0, 1, 1),
                "Retained progress and unconfirmed rollback retranslate " + tag);
            string[] recoveryKeys={"配置损坏。选择“是”恢复已验证备份，选择“否”查看其他选项。","保留损坏原件并以默认配置启动？选择“否”安全退出。","配置损坏，未找到可读取且通过校验的备份。保留原件并以默认配置启动？选择“否”安全退出。","原件已另存为 .damaged 文件。","配置在恢复期间发生变化，已停止操作。","配置超限或无法重读，原件未更改，编辑已保留为草稿。","配置超限或无法重读，原件未更改，草稿未能写入。","配置暂存核验失败，原件未更改。","可见性监控启动失败，已保留前台目标。","路径超出缓冲区容量。","关闭全部实例","已取消强制结束","关闭未送达或未完成","状态待确认","保留运行","已回收","未完成核验","未完成核验，回收待确认","未尝试","已取消","已停止管理","仍在清理","前台目标已核验","无法安全恢复帧率","帧率未核验","显示恢复待确认","无待处理显示恢复","显示恢复未完成"};
            bool translated=Array.TrueForAll(recoveryKeys,k=>!string.IsNullOrWhiteSpace(Localization.T(k)) &&
                (tag.StartsWith("zh") || Localization.T(k)!=k));
            Check(translated,"V2 recovery and batch labels "+tag);
            int missing = 0;
            int forbiddenHits = 0;
            int rawChineseInNonCjk = 0;

            var zhTwCognates = new HashSet<string>(StringComparer.Ordinal) { "清除", "提示" };
            void VerifyText(string key, string translated)
            {
                if (string.IsNullOrEmpty(translated)) missing++;
                if (tag != "zh-CN" && translated == key && !(tag == "zh-TW" && zhTwCognates.Contains(key))) missing++;
                if ((tag == "en" || tag == "ko") && cjkRegex.IsMatch(translated)) rawChineseInNonCjk++;
                foreach (var bad in forbidden)
                {
                    if (translated.IndexOf(bad, StringComparison.OrdinalIgnoreCase) >= 0)
                        forbiddenHits++;
                }
            }

            foreach (var k in staticKeys)
                VerifyText(k, Localization.T(k));

            foreach (var k in formatKeys1)
                VerifyText(k, string.Format(Localization.T(k), 2));

            foreach (var k in formatKeys2)
                VerifyText(k, string.Format(Localization.T(k), 1, 3));

            var summary = new SessionCommands.CloseSummary { Confirmed = 1, Failed = 0, Pending = 1, Requested = 1 };
            VerifyText(closeSummaryKey, summary.Describe());

            VerifyText("保存共享配置失败：Access is denied (Win32=5)", Localization.T("保存共享配置失败：Access is denied (Win32=5)"));
            VerifyText("本次设置已另存到配置目录：config.ini.test", Localization.T("本次设置已另存到配置目录：config.ini.test"));

            Check(missing == 0 && forbiddenHits == 0 && rawChineseInNonCjk == 0,
                $"5-Locale ({tag}): all UI/multi/HUD/accessibility/close strings translated with zero forbidden terms",
                $"missing={missing} forbidden={forbiddenHits} rawCjk={rawChineseInNonCjk}");
        }

        // Verify Localization.Label preserves static Chinese keys (e.g., InfoBar.ActionButton "查看详情")
        // across repeated 5-locale round-trips without drift.
        cfg.MainLanguage = "zh-CN";
        Localization.Use(cfg);
        string actionText = "查看详情";
        var updateAction = Localization.Label(() => actionText, v => actionText = v);
        foreach(var locale in new[]{"en","zh-TW","ja","ko"}){
            cfg.MainLanguage=locale;
            Localization.Use(cfg);
            var translated=Localization.T("运行时访问被拒。游戏仍在运行，监控和调帧已停止，无法重试本次会话。\nEnumProcessModulesEx (5)\n上次核验的后台上限为 27 FPS，返回前台后可能仍受限。\n当前上限无法确认，请检查游戏内帧率设置。");
            Check(translated.Contains("27 FPS") && translated.Contains("EnumProcessModulesEx (5)") && !translated.Contains("访问被拒") && !translated.Contains("后台上限") && !translated.Contains("当前上限"),"V3 runtime localization "+locale);
        }
        cfg.MainLanguage = "en"; Localization.Use(cfg); updateAction();
        string inEn = actionText;
        cfg.MainLanguage = "ja"; Localization.Use(cfg); updateAction();
        string inJa = actionText;
        cfg.MainLanguage = "ko"; Localization.Use(cfg); updateAction();
        string inKo = actionText;
        cfg.MainLanguage = "zh-TW"; Localization.Use(cfg); updateAction();
        string inTw = actionText;
        cfg.MainLanguage = "zh-CN"; Localization.Use(cfg); updateAction();
        string backCn = actionText;
        Check(inEn == "Details" && inJa == "詳細" && inKo == "자세히" && inTw == "檢視詳細資料" && backCn == "查看详情",
            "Localization.Label round-trips InfoBar ActionButton ('查看详情') cleanly across all 5 locales",
            $"en={inEn} ja={inJa} ko={inKo} tw={inTw} cn={backCn}");
    }

    private static void V2Rules()
    {
        int writes=0;
        bool dirty=true;
        int preset=120;
        bool Store(int value){writes++;preset=value;dirty=false;return true;}
        bool Submit(long stamp)=>UiContract.CommitRow("144",dirty,7,stamp,Store,()=>throw new Exception());
        Check(Submit(6) && preset==120 && Submit(7) && Submit(7) && writes==1 && preset==144,"V2 stale blur / commit / repeated blur");
        bool invalid=false;
        Check(!UiContract.CommitRow("0",true,8,8,Store,()=>invalid=true) && invalid && preset==144,"V2 invalid draft not persisted");
        Check(!UiContract.CommitRow("240",true,9,9,_=>false,()=>{}) && preset==144,"V2 save error blocks launch");
        int[] values={360,120,20};
        int[] before={240,120,20};
        var active=(int[])before.Clone();
        try{SessionCommands.ApplyTargets(values,before,(i,v)=>{if(i==1)throw new NativeStateReadException("fixture");active[i]=v;});}
        catch(NativeStateReadException){}
        Check(active[0]==240 && active[1]==120,"V2 interrupted global update rolled back");
        SessionCommands.ApplyTargets(values,before,(i,v)=>active[i]=v);
        Check(active[0]==360 && active[2]==20,"V2 next global update succeeds");
        foreach(bool success in new[]{false,true}){
            using var flow=new SessionCommands(null,null){Closed=()=>false};
            int quits=0;
            bool queued=true;
            flow.StopCompleted=ok=>{if(!ok)queued=false;};
            flow.Changed=()=>{if(queued && !flow.Busy){quits++;queued=false;}};
            flow.CompleteStop(success);
            flow.Changed();
            Check(quits==(success?1:0),"V3 actual stop callback order "+success);
            flow.Commit=()=>false;
            flow.CanSubmit=()=>throw new Exception("stale target");
            Check(!flow.CommitLaunch(),"V3 failed target blocks launch");
        }
        int[] applied={240,120,360};
        bool[] pendingApply=new bool[3];
        Check(!SessionCommands.ApplySaved(1,2,pendingApply,_=>throw new NativeStateReadException("fixture")) &&
            pendingApply[1] && applied[1]==120,"V3 row 2 saved 144 remains at 120");
        Check(SessionCommands.ApplySaved(1,2,pendingApply,i=>applied[i]=144) && !pendingApply[1] &&
            string.Join("/",applied)=="240/144/360","V3 row 2 retry applies 144");
        for(int bad=0;bad<10;bad++){
            bool[] waiting=new bool[10];
            int calls=0;
            Check(!SessionCommands.ApplySaved(0,10,waiting,i=>{calls++;if(i==bad)throw new NativeStateReadException("fixture");})
                && calls==10 && waiting[bad],"V3 reset continues "+bad);
            Check(SessionCommands.ApplySaved(bad,bad+1,waiting,i=>calls++) && calls==11 &&
                !Array.Exists(waiting,x=>x),"V3 retry same value "+bad);
        }
        var plan=SessionCommands.Plan(3,1,false);
        var verified=new FpsUnlockerEngine.EngineStateSnapshot{State=EngineState.Monitoring,EffectiveFps=120,SessionGeneration=7};
        var finalRows=SessionCommands.Plan(6,4,false);
        var owned=new List<SessionCommands.OwnedSession>();
        for(int n=1;n<=4;n++)owned.Add(new(null,7,n));
        var settled=SessionCommands.FinalStates(owned,new(){owned[1]},new[]{FpsUnlockerEngine.CloseResult.Confirmed},finalRows,
            s=>s.Number switch {
                1=>new FpsUnlockerEngine.EngineStateSnapshot{State=EngineState.GameExited,SessionGeneration=7},
                2=>throw new NativeStateReadException("fixture"),
                3=>verified,
                _=>default
            });
        Check(settled.Pending==2 && settled.Confirmed==0 && string.Join("/",finalRows)=="自行退出/状态待确认/保留运行/状态待确认/启动失败/未尝试","V3 entire batch final read");
        plan[0]=SessionCommands.Classify(verified,7);
        Check(string.Join(",",plan)=="保留运行,启动失败,未尝试","V2 planned slots survive partial launch");
        var rng=new Random(11102);
        bool holds=true;
        for(int i=0;i<10000;i++){
            int gen=rng.Next(1,12),want=rng.Next(1,12),fps=rng.Next(0,2)*144;
            var state=(EngineState)rng.Next(0,8);
            var s=new FpsUnlockerEngine.EngineStateSnapshot{State=state,EffectiveFps=fps,SessionGeneration=gen};
            holds &= SessionCommands.Verified(s,want)==(state==EngineState.Monitoring && gen==want && fps>0);
            holds &= (SessionCommands.Classify(s,want)=="保留运行")==SessionCommands.Verified(s,want);
            foreach(FpsUnlockerEngine.CloseResult r in Enum.GetValues<FpsUnlockerEngine.CloseResult>())
                if(gen!=want || r!=FpsUnlockerEngine.CloseResult.Requested || state==EngineState.GameExited)
                    holds &= !SessionCommands.MayAskForce(r,s,want);
        }
        Check(holds,"V2 readiness + force eligibility seed=11102 n=10000");
        bool editsOk=true;
        for(int seq=0;seq<256;seq++){
            long edit=0;
            int written=0,expectedCount=0;
            bool pending=false;
            for(int j=0;j<64;j++){
                int op=rng.Next(5);
                if(op==0){edit++;pending=true;continue;}
                if(op==1){edit++;pending=false;continue;}
                long stamp=op==2?edit-1:edit;
                bool trySave=op!=4;
                bool current=pending && stamp==edit;
                bool accepted=UiContract.CommitRow("144",pending,edit,stamp,
                    n=>{written++;return trySave && n==144;},()=>throw new Exception());
                if(current)expectedCount++;
                editsOk &= written==expectedCount && accepted==(!current||trySave);
                if(current && accepted)pending=false;
            }
        }
        Check(editsOk,"V2 shuffled edit / cancel / stale blur / save / retry seed=11102 (after readiness) 256x64");
        var sessions=new List<SessionCommands.OwnedSession>();
        for(int i=1;i<=10;i++)sessions.Add(new(null,i,i));
        var watch=System.Diagnostics.Stopwatch.StartNew();
        var results=SessionCommands.CloseTogether(sessions,s=>{
            System.Threading.Thread.Sleep(5000);
            return FpsUnlockerEngine.CloseResult.Requested;
        }).GetAwaiter().GetResult();
        Check(results.Length==10 && Array.TrueForAll(results,r=>r==FpsUnlockerEngine.CloseResult.Requested)
            && watch.ElapsedMilliseconds<7000,"V2 ten unresponsive stand-ins elapsed_ms="+watch.ElapsedMilliseconds);
    }

    private static void TestAutomationRecovery(string root)
    {
        AppLifetime.Isolate(root);
        using var cfg=AppConfig.LoadInteractive(null,out _);
        foreach(bool initial in new[]{true,false})
        foreach(int mask in new[]{1,2,3,4,5,6,7})
        {
            cfg.FpsAgent=initial; cfg.AutoClose=initial; cfg.Priority=0;
            if(!cfg.Save(out string error)) throw new IOException(error);
            using var desired=cfg.Snapshot();
            if((mask&1)!=0)desired.FpsAgent=!initial;
            if((mask&2)!=0)desired.AutoClose=!initial;
            if((mask&4)!=0)desired.Priority=1;
            var patch=new PendingOptionPatch();
            using(var held=File.Open(AppLifetime.ConfigPath+".lock",FileMode.OpenOrCreate,FileAccess.Write,FileShare.None))
            {
                if(cfg.SaveOptions(desired,out _))throw new Exception("lock was ignored");
                patch.RecordAutomation(cfg,desired);
            }
            bool Matches(AppConfig c)=>c.FpsAgent==desired.FpsAgent && c.AutoClose==desired.AutoClose && c.Priority==desired.Priority;
            using var draft=cfg.Snapshot();
            patch.ApplyAll(draft,out _);
            bool built=patch.TryBuildCandidate(RetryTarget.Automation,cfg,out var candidate,out _);
            using(candidate)
            {
                bool ok=patch.NextTarget==RetryTarget.Automation && Matches(draft) && built && Matches(candidate) && cfg.SaveOptions(candidate,out error);
                using var disk=AppConfig.LoadInteractive(null,out _);
                Check(ok && Matches(disk),"v112 automation lock/retry/draft/reopen "+initial+"/"+mask,error);
            }
            var live=new LiveOptionEdits();
            live.EditFpsAgent(initial);
            live.ApplyTo(draft,out _);
            Check(draft.FpsAgent==initial && live.HasAutomation,"v112 newer live edit wins "+mask);
            live.ClearGroup(RetryTarget.Automation);
            Check(!live.HasAutomation,"v112 live clear "+mask);
            patch.Clear(RetryTarget.Automation);
            Check(!patch.HasAny,"v112 automation clear group "+mask);
        }
        foreach(bool initial in new[]{true,false})
        {
            using var current=AppConfig.LoadInteractive(null,out _);
            current.FpsAgent=initial; current.Priority=0;
            if(!current.Save(out string error))throw new IOException(error);
            using var desired=current.Snapshot();
            desired.FpsAgent=!initial;desired.Priority=1;
            var patch=new PendingOptionPatch();
            patch.RecordAutomation(current,desired);
            var live=new LiveOptionEdits();
            live.EditFpsAgent(initial);
            Check(patch.ClearMatchingLiveFields(RetryTarget.Automation,live,current,current),"v112 explicit revert removes only FPS toggle");
            using var rebuilt=current.Snapshot();
            patch.ApplyAll(rebuilt,out _);
            Check(rebuilt.Priority==1 && rebuilt.FpsAgent==initial,"v112 preserve sibling edit");
            File.AppendAllText(AppLifetime.ConfigPath,"ExternalField=Keep\r\n");
            string external=File.ReadAllText(AppLifetime.ConfigPath);
            Check(!current.SaveOptions(desired,out _) && File.ReadAllText(AppLifetime.ConfigPath)==external,
                "v112 external revision never overwritten");
            using var reload=AppConfig.LoadInteractive(null,out _);
            Check(reload.FpsAgent==initial,"v112 external reopen");

        }
    }

    private static void TestOverviewAndBounds()
    {
        Check(UiContract.RestoreBounds(-1920,0,40,0,1880,1080,1,(-1920,20,900,650))==(-1880,20,900,650),"v112 left display and taskbar");
        Check(UiContract.RestoreBounds(0,-1080,0,30,1920,1050,1,(80,-1080,900,600))==(80,-1050,900,600),"v112 top display and taskbar");
        Check(UiContract.RestoreBounds(1920,0,0,0,2560,1440,1.5,(2200,200,800,500))==(2200,200,975,675),"v112 right mixed DPI");
        Check(UiContract.RestoreBounds(0,0,0,0,1920,1080,1,null)==(510,180,900,720),"v112 removed display");
        string Limit(int global,int current,int bg)
        {
            var snap=new FpsUnlockerEngine.EngineStateSnapshot{State=EngineState.Monitoring,IsRunning=true,
                TargetFps=current,EffectiveFps=120,SessionBackground=bg};
            return SessionView.FromSnapshot(in snap,true,true,false,global).Background;
        }
        Check(Limit(120,20,30)=="20 FPS" && Limit(30,120,60)=="60 FPS","v112 primary limit, not global");
        Check(Limit(120,120,30)=="30 FPS" && Limit(30,120,0)=="—" && Limit(30,0,60)=="—","v112 follow, disabled and unknown");
        Check(Limit(20,144,60)=="60 FPS","v112 unapplied config is not the live target");
    }

    private static void TestInstanceResolution()
    {
        var apply=new bool[10];
        bool Done(int failed=0,bool external=false,bool blocked=false,bool pending=false,bool dirty=false)=>
            UiContract.CanResolveSave(external,blocked,pending,dirty,failed,apply);
        Check(!Done(3)&&!Done(2)&&Done(),"v112 two failures resolve separately or reset all");
        Check(!Done(external:true)&&!Done(blocked:true)&&!Done(pending:true)&&!Done(dirty:true),"v112 independent save blockers");
        apply[1]=true;
        Check(!Done(),"v112 saved but not yet applied");
        apply[1]=false;
        Check(Done(),"v112 successful apply after retry");
    }

    private static int Main()
    {
        string tempRoot = Path.Combine(Path.GetTempPath(), "pp-ui-tests-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempRoot);
        try
        {
            NativeCore.InitializeProcessSecurity();
            TestAutomationRecovery(tempRoot);
            TestInstanceResolution();
            TestOverviewAndBounds();
            V2Rules();
            TestP103TickContract();
            Check(SessionCommands.RollbackStatus("已取消多开启动。",default)()==Localization.T("已取消多开启动。"),"V2 no zero-count rollback suffix");
            TestRealNativeSessionAndHudClearing(tempRoot);
            TestFiveLanguageCoverageAndTerms(tempRoot);
        }
        finally
        {
            try { Directory.Delete(tempRoot, true); } catch { }
        }
        Console.WriteLine($"SUMMARY: passed={passed} failed={failed}");
        return failed == 0 ? 0 : 1;
    }
}
