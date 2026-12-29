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
            "同一账号重复登录会被强制下线。使用第三方组件可能带来账号风险。",
            "游戏界面",
            "隐藏或恢复主 HUD。快捷键仅在游戏前台生效，多开时仅控制主实例。",
            "启用时会加载第三方组件，可能带来账号风险。",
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

    private static int Main()
    {
        string tempRoot = Path.Combine(Path.GetTempPath(), "pp-ui-tests-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempRoot);
        try
        {
            NativeCore.InitializeProcessSecurity();
            TestP103TickContract();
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
