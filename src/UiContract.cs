using System;
using System.Diagnostics;
using System.Globalization;
using System.Threading.Tasks;

namespace PetitPlanetFpsUnlocker
{
    internal static class UiContract
    {
        internal static void OpenRepository(Action<string> error)
        {
            try
            {
                Process.Start(new ProcessStartInfo("https://github.com/Sakuralwq/petit-planet-fps-unlocker")
                    { UseShellExecute = true });
            }
            catch (Exception) { error("无法打开 GitHub，请检查默认浏览器。"); }
        }

        private static int sequence;
        internal static void Trace(string phase, int model, string ui)
        {
            if (!AppLifetime.Offline) return;
            int value;
            try
            {
                System.IO.File.AppendAllText(System.IO.Path.Combine(AppLifetime.TestRoot, "ui.trace"),
                    string.Format("{0} seq={1} {2} model={3} UI={4}\n", Stopwatch.GetTimestamp(), ++sequence,
                        phase, model, Integer(ui, 1, 1000, out value) ? value : -1));
            }
            catch (System.IO.IOException) { Debug.WriteLine("trace unavailable"); }
        }

        internal enum Tick { None, TrackExit, Visibility, Discover }
        internal static Tick NextTick(EngineState state, bool auto, bool paused, bool blocked) =>
            NextTick(state, auto, paused, blocked, false, false);

        internal static Tick NextTick(EngineState state, bool auto, bool paused, bool blocked,
            bool multiInstance, bool hasTrackedErrors, bool trackVisibility = true)
        {
            if (state == EngineState.Monitoring)
            {
                if (trackVisibility) return Tick.Visibility;
                return hasTrackedErrors ? Tick.TrackExit : Tick.None;
            }
            if (state == EngineState.MonitoringError || hasTrackedErrors) return Tick.TrackExit;
            if (multiInstance) return Tick.None;
            return auto && !paused && !blocked ? Tick.Discover : Tick.None;
        }

        // Only Home ("Seen") and Rate ("RateVisibility") display live game visibility, and Rust only
        // tracks visibility when the session enabled background FPS limiting.
        internal static bool ShouldTrackVisibility(bool demoP201, bool windowHidden, string pageKey, int sessionBackground) =>
            demoP201 || (!windowHidden && (pageKey == "Home" || pageKey == "Rate") && sessionBackground > 0);

        internal enum HudPollAction { Stop, PauseForVisibility, Poll }

        // Keep Initializing active even when hidden/off-page so pending hotkeys flush;
        // once Connected, pause 2s pipe polling while hidden or off PageGame, and stop on disconnect/error.
        internal static HudPollAction ComputeHudPollAction(bool connected, bool initializing, bool windowHidden, string pageKey)
        {
            if (initializing) return HudPollAction.Poll;
            if (!connected) return HudPollAction.Stop;
            return windowHidden || pageKey != "Game" ? HudPollAction.PauseForVisibility : HudPollAction.Poll;
        }

        internal static int ComputeVisibleMultiRowCount(int configured, int lastOccupiedIndex)
        {
            int clamped = Math.Clamp(configured, 1, 10);
            int occupiedCount = lastOccupiedIndex >= 0 ? lastOccupiedIndex + 1 : 0;
            return Math.Min(10, Math.Max(clamped, occupiedCount));
        }

        internal static bool CanEditSessionInputs(bool primaryCanEdit, bool multiInstance,
            bool anyOccupied, bool stopping, bool pending) =>
            primaryCanEdit && !(multiInstance && anyOccupied) && !stopping && !pending;

        // WorkArea is relative to OuterBounds. Persisted coordinates and AppWindow use screen pixels.
        internal static (int X,int Y,int Width,int Height) RestoreBounds(
            int originX,int originY,int workX,int workY,int width,int height,double scale,
            (int X,int Y,int Width,int Height)? saved)
        {
            int left=originX+workX,top=originY+workY;
            if(saved is { } rect)
            {
                int w=Math.Min(width,Math.Max((int)(650*scale),rect.Width));
                int h=Math.Min(height,Math.Max((int)(450*scale),rect.Height));
                return (Math.Clamp(rect.X,left,left+width-w),Math.Clamp(rect.Y,top,top+height-h),w,h);
            }
            int cw=Math.Min(width,(int)(900*scale)),ch=Math.Min(height,(int)(720*scale));
            return (left+(width-cw)/2,top+(height-ch)/2,cw,ch);
        }

        internal static bool CanResolveSave(bool external, bool blocked, bool pending, bool dirty,
            int failedRows, bool[] pendingApply) =>
            !external && !blocked && !pending && !dirty && failedRows == 0 && !Array.Exists(pendingApply, x => x);

        internal static bool ShouldShowRetryLaunch(bool multiInstance, bool primaryFailed, bool primaryCanLaunch) =>
            !multiInstance && primaryFailed && primaryCanLaunch;

        internal static bool ShouldAutoQuit(EngineState state, bool closeAfterExit,
            bool anyOccupied, bool busy, bool stopping, bool pending) =>
            state == EngineState.GameExited && closeAfterExit && !anyOccupied && !busy && !stopping && !pending;

        internal static bool ShouldDeferAutoQuitDuringStop(EngineState state, bool closeAfterExit,
            bool stopping, bool pending, bool closing) =>
            state == EngineState.GameExited && closeAfterExit && stopping && !pending && !closing;

        internal static bool ShouldCompleteDeferredStopAutoQuit(bool deferred, bool closeSucceeded,
            bool anyOccupied, bool busy, bool stopping, bool pending, bool closing, bool hasAutoCloseExit) =>
            deferred && closeSucceeded && !anyOccupied && !busy && !stopping && !pending && !closing && hasAutoCloseExit;

        internal static bool CanRunDeferredQuit(bool inQuit, bool pendingQuit,
            bool busy, bool stopping, bool pending, Func<bool> anyOccupied) =>
            !inQuit && pendingQuit && !busy && !stopping && !pending && !(anyOccupied?.Invoke() ?? false);

        internal static bool CommitRow(string text, bool dirty, long current, long expected,
            Func<int,bool> persist, Action invalid)
        {
            if(current!=expected || !dirty)return true;
            if(!Integer(text,1,1000,out int value)){invalid();return false;}
            return persist(value);
        }

        internal static bool ShouldKeepMultiInputError(EngineState state, long currentGeneration, long errorGeneration) =>
            (state == EngineState.Monitoring || state == EngineState.Initializing) && currentGeneration == errorGeneration;

        // A pending preset draft/error on a row above the configured count must keep a visible
        // correction entry and must never be silently dropped by reducing the multi count.
        internal static bool HasHiddenPendingRow(int configuredCount, bool dirty, string inputError, int rowIndex) =>
            rowIndex >= Math.Max(0, configuredCount) && (dirty || inputError != null);

        internal sealed class VisibilityTracker
        {
            private bool initialized;
            private WindowVisibility lastState;
            private int lastBackground;
            private bool lastActive;

            // Compare untranslated engine state, never localized UI text.
            internal bool Observe(bool active, int backgroundLimit, WindowVisibility state)
            {
                if (initialized && lastActive == active && lastBackground == backgroundLimit && lastState == state)
                    return false;
                initialized = true;
                lastActive = active;
                lastBackground = backgroundLimit;
                lastState = state;
                return true;
            }
        }

        internal static bool Integer(string text, int min, int max, out int value)
        {
            value = 0;
            return !string.IsNullOrEmpty(text) && text.Length <= 10 &&
                int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out value) &&
                value >= min && value <= max;
        }

        internal static async Task<bool> DrainAsync(Func<bool> pending, int timeout)
        {
            var watch = Stopwatch.StartNew();
            while (pending())
            {
                if (watch.ElapsedMilliseconds >= timeout) return false;
                await Task.Delay(40);
            }
            return true;
        }
    }

    internal enum RetryTarget { None, Display, Background, Automation, AutoAttach, Preferences, Draft }

    // Stores only the option fields whose save failed, never a full stale AppConfig snapshot or revision.
    internal sealed class PendingOptionPatch
    {
        private string monitorId;
        private WindowMode? windowMode;
        private bool? customMode;
        private int? width, height, refresh;
        private bool? changeDesktop;

        private bool? reduceBackground;
        private int? backgroundFps;

        private int? priority;
        private bool? autoClose;
        private bool? fpsAgent;

        private bool? autoAttach;

        private bool? minimizeOnLaunch, minimizeToTrayOnClose;

        private bool hasDraft;

        internal bool HasDisplay { get { return monitorId != null || windowMode.HasValue || customMode.HasValue || width.HasValue || height.HasValue || refresh.HasValue || changeDesktop.HasValue; } }
        internal bool HasBackground { get { return reduceBackground.HasValue || backgroundFps.HasValue; } }
        internal bool HasAutomation { get { return priority.HasValue || autoClose.HasValue || fpsAgent.HasValue; } }
        internal bool HasAutoAttach { get { return autoAttach.HasValue; } }
        internal bool HasPreferences { get { return minimizeOnLaunch.HasValue || minimizeToTrayOnClose.HasValue; } }
        internal bool HasDraft { get { return hasDraft; } }
        internal bool HasAny { get { return HasDisplay || HasBackground || HasAutomation || HasAutoAttach || HasPreferences || HasDraft; } }

        internal RetryTarget NextTarget
        {
            get
            {
                if (HasAutomation) return RetryTarget.Automation;
                if (HasBackground) return RetryTarget.Background;
                if (HasDisplay) return RetryTarget.Display;
                if (HasAutoAttach) return RetryTarget.AutoAttach;
                if (HasPreferences) return RetryTarget.Preferences;
                if (HasDraft) return RetryTarget.Draft;
                return RetryTarget.None;
            }
        }

        internal void RecordDisplay(AppConfig baseline, AppConfig desired)
        {
            if (desired.MonitorId != baseline.MonitorId) monitorId = desired.MonitorId ?? string.Empty;
            if (desired.WindowMode != baseline.WindowMode) windowMode = desired.WindowMode;
            if (desired.CustomMode != baseline.CustomMode) customMode = desired.CustomMode;
            if (desired.Width != baseline.Width) width = desired.Width;
            if (desired.Height != baseline.Height) height = desired.Height;
            if (desired.Refresh != baseline.Refresh) refresh = desired.Refresh;
            if (desired.ChangeDesktop != baseline.ChangeDesktop) changeDesktop = desired.ChangeDesktop;
        }

        internal void RecordBackground(AppConfig baseline, AppConfig desired)
        {
            if (desired.ReduceBackground != baseline.ReduceBackground) reduceBackground = desired.ReduceBackground;
            if (desired.BackgroundFps != baseline.BackgroundFps) backgroundFps = desired.BackgroundFps;
        }

        internal void RecordAutomation(AppConfig baseline, AppConfig desired)
        {
            if (desired.Priority != baseline.Priority) priority = desired.Priority;
            if (desired.AutoClose != baseline.AutoClose) autoClose = desired.AutoClose;
            if (desired.FpsAgent != baseline.FpsAgent) fpsAgent = desired.FpsAgent;
        }

        internal void RecordAutoAttach(bool desired) { autoAttach = desired; }

        internal void RecordPreferences(bool baselineMinLaunch, bool baselineMinTray, bool desiredMinLaunch, bool desiredMinTray)
        {
            if (desiredMinLaunch != baselineMinLaunch) minimizeOnLaunch = desiredMinLaunch;
            if (desiredMinTray != baselineMinTray) minimizeToTrayOnClose = desiredMinTray;
        }

        internal void RecordDraft() { hasDraft = true; }

        internal void Clear(RetryTarget target)
        {
            switch (target)
            {
                case RetryTarget.Display:
                    monitorId = null; windowMode = null; customMode = null;
                    width = null; height = null; refresh = null; changeDesktop = null;
                    break;
                case RetryTarget.Background:
                    reduceBackground = null; backgroundFps = null;
                    break;
                case RetryTarget.Automation:
                    priority = null; fpsAgent = autoClose = null;
                    break;
                case RetryTarget.AutoAttach:
                    autoAttach = null;
                    break;
                case RetryTarget.Preferences:
                    minimizeOnLaunch = null; minimizeToTrayOnClose = null;
                    break;
                case RetryTarget.Draft:
                    hasDraft = false;
                    break;
            }
        }

        internal bool ClearGroupChanges(RetryTarget target, AppConfig baseline, AppConfig saved)
        {
            bool cleared = false;
            if (target == RetryTarget.Display)
            {
                if (saved.MonitorId != baseline.MonitorId && monitorId != null) { monitorId = null; cleared = true; }
                if (saved.WindowMode != baseline.WindowMode && windowMode.HasValue) { windowMode = null; cleared = true; }
                if (saved.CustomMode != baseline.CustomMode && customMode.HasValue) { customMode = null; cleared = true; }
                if (saved.Width != baseline.Width && width.HasValue) { width = null; cleared = true; }
                if (saved.Height != baseline.Height && height.HasValue) { height = null; cleared = true; }
                if (saved.Refresh != baseline.Refresh && refresh.HasValue) { refresh = null; cleared = true; }
                if (saved.ChangeDesktop != baseline.ChangeDesktop && changeDesktop.HasValue) { changeDesktop = null; cleared = true; }
                return cleared;
            }
            if (target == RetryTarget.Background)
            {
                if (saved.ReduceBackground != baseline.ReduceBackground && reduceBackground.HasValue) { reduceBackground = null; cleared = true; }
                if (saved.BackgroundFps != baseline.BackgroundFps && backgroundFps.HasValue) { backgroundFps = null; cleared = true; }
                return cleared;
            }
            if (target == RetryTarget.Automation)
            {
                if (saved.Priority != baseline.Priority && priority.HasValue) { priority = null; cleared = true; }
                if (saved.AutoClose != baseline.AutoClose && autoClose.HasValue) { autoClose = null; cleared = true; }
                if (saved.FpsAgent != baseline.FpsAgent && fpsAgent.HasValue) { fpsAgent = null; cleared = true; }
                return cleared;
            }
            Clear(target);
            return true;
        }

        // Revokes pending retry fields ONLY when the user explicitly edited them, validation succeeded,
        // and the committed value matches the trusted current configuration. Untouched siblings stay queued.
        internal bool ClearMatchingLiveFields(
            RetryTarget target,
            LiveOptionEdits live,
            AppConfig committed,
            AppConfig trusted,
            bool includeCustomDims = true,
            bool includeBackgroundFps = true)
        {
            if (live == null || committed == null || trusted == null) return false;
            bool cleared = false;
            if (target == RetryTarget.Display)
            {
                if (live.HasMonitorId && committed.MonitorId == trusted.MonitorId && monitorId != null) { monitorId = null; cleared = true; }
                if (live.HasWindowMode && committed.WindowMode == trusted.WindowMode && windowMode.HasValue) { windowMode = null; cleared = true; }
                if (live.HasCustomMode && committed.CustomMode == trusted.CustomMode && customMode.HasValue) { customMode = null; cleared = true; }
                if (includeCustomDims)
                {
                    if (live.HasWidth && committed.Width == trusted.Width && width.HasValue) { width = null; cleared = true; }
                    if (live.HasHeight && committed.Height == trusted.Height && height.HasValue) { height = null; cleared = true; }
                    if (live.HasRefresh && committed.Refresh == trusted.Refresh && refresh.HasValue) { refresh = null; cleared = true; }
                    if (live.HasChangeDesktop && committed.ChangeDesktop == trusted.ChangeDesktop && changeDesktop.HasValue) { changeDesktop = null; cleared = true; }
                }
                return cleared;
            }
            if (target == RetryTarget.Background)
            {
                if (live.HasReduceBackground && committed.ReduceBackground == trusted.ReduceBackground && reduceBackground.HasValue) { reduceBackground = null; cleared = true; }
                if (includeBackgroundFps && live.HasBackgroundFps && committed.BackgroundFps == trusted.BackgroundFps && backgroundFps.HasValue) { backgroundFps = null; cleared = true; }
                return cleared;
            }
            if (target == RetryTarget.Automation)
            {
                if (live.HasPriority && committed.Priority == trusted.Priority && priority.HasValue) { priority = null; cleared = true; }
                if (live.HasAutoClose && committed.AutoClose == trusted.AutoClose && autoClose.HasValue) { autoClose = null; cleared = true; }
                if (live.HasFpsAgent && committed.FpsAgent == trusted.FpsAgent && fpsAgent.HasValue) { fpsAgent = null; cleared = true; }
                return cleared;
            }
            return false;
        }

        internal void ClearPreferencesChanges(bool baselineMinLaunch, bool baselineMinTray, bool savedMinLaunch, bool savedMinTray)
        {
            if (savedMinLaunch != baselineMinLaunch) minimizeOnLaunch = null;
            if (savedMinTray != baselineMinTray) minimizeToTrayOnClose = null;
        }

        internal void ClearAll()
        {
            Clear(RetryTarget.Display);
            Clear(RetryTarget.Background);
            Clear(RetryTarget.Automation);
            Clear(RetryTarget.AutoAttach);
            Clear(RetryTarget.Preferences);
            Clear(RetryTarget.Draft);
        }

        internal bool TryBuildCandidate(RetryTarget target, AppConfig current, out AppConfig candidate, out string error)
        {
            candidate = current.Snapshot();
            error = null;
            if (target == RetryTarget.Display)
            {
                string targetMon = monitorId ?? candidate.MonitorId;
                int mode = (int)(windowMode ?? candidate.WindowMode);
                bool custom = customMode ?? candidate.CustomMode;
                int w = width ?? candidate.Width;
                int h = height ?? candidate.Height;
                int r = refresh ?? candidate.Refresh;
                bool desktop = changeDesktop ?? candidate.ChangeDesktop;
                error = SessionCommands.ApplyOptions(candidate, string.IsNullOrEmpty(targetMon) ? null : targetMon,
                    mode, custom, w, h, r, desktop, candidate.Priority, candidate.AutoClose,
                    candidate.ReduceBackground, candidate.BackgroundFps);
                return error == null;
            }
            if (target == RetryTarget.Background)
            {
                bool lower = reduceBackground ?? candidate.ReduceBackground;
                int fps = backgroundFps ?? candidate.BackgroundFps;
                if (lower && !AppConfig.IsValidFps(fps))
                {
                    error = "后台帧率请输入 1–1000 的整数。";
                    return false;
                }
                if (!AppConfig.IsValidFps(fps))
                {
                    error = "设置超出允许范围。";
                    return false;
                }
                candidate.ReduceBackground = lower;
                candidate.BackgroundFps = fps;
                return true;
            }
            if (target == RetryTarget.Automation)
            {
                int pri = priority ?? candidate.Priority;
                if (pri < -1 || pri > 1)
                {
                    error = "设置超出允许范围。";
                    return false;
                }
                candidate.Priority = pri;
                candidate.AutoClose = autoClose ?? candidate.AutoClose;
                candidate.FpsAgent = fpsAgent ?? candidate.FpsAgent;
                return true;
            }
            if (target == RetryTarget.AutoAttach)
            {
                if (!autoAttach.HasValue) return false;
                candidate.AutoAttach = autoAttach.Value;
                return true;
            }
            if (target == RetryTarget.Preferences)
            {
                candidate.MinimizeOnLaunch = minimizeOnLaunch ?? candidate.MinimizeOnLaunch;
                candidate.MinimizeToTrayOnClose = minimizeToTrayOnClose ?? candidate.MinimizeToTrayOnClose;
                return true;
            }
            return false;
        }

        // Merges every valid pending option patch onto target (leaving unrelated fields untouched).
        // Reports any patch groups that fail validation without dropping the other valid groups.
        internal void ApplyAll(AppConfig target, out string invalidSummary)
        {
            var errors = new System.Collections.Generic.List<string>();
            RetryTarget[] groups = new[]
            {
                RetryTarget.Display,
                RetryTarget.Background,
                RetryTarget.Automation,
                RetryTarget.AutoAttach,
                RetryTarget.Preferences
            };
            for (int i = 0; i < groups.Length; i++)
            {
                RetryTarget g = groups[i];
                bool hasGroup = (g == RetryTarget.Display && HasDisplay) ||
                    (g == RetryTarget.Background && HasBackground) ||
                    (g == RetryTarget.Automation && HasAutomation) ||
                    (g == RetryTarget.AutoAttach && HasAutoAttach) ||
                    (g == RetryTarget.Preferences && HasPreferences);
                if (!hasGroup) continue;
                AppConfig merged;
                string err;
                bool ok = TryBuildCandidate(g, target, out merged, out err);
                using (merged)
                {
                if (ok)
                {
                    if (g == RetryTarget.Display)
                    {
                        target.MonitorId = merged.MonitorId;
                        target.WindowMode = merged.WindowMode;
                        target.CustomMode = merged.CustomMode;
                        target.Width = merged.Width;
                        target.Height = merged.Height;
                        target.Refresh = merged.Refresh;
                        target.ChangeDesktop = merged.ChangeDesktop;
                    }
                    else if (g == RetryTarget.Background)
                    {
                        target.ReduceBackground = merged.ReduceBackground;
                        target.BackgroundFps = merged.BackgroundFps;
                    }
                    else if (g == RetryTarget.Automation)
                    {
                        target.Priority = merged.Priority;
                        target.AutoClose = merged.AutoClose;
                        target.FpsAgent = merged.FpsAgent;
                    }
                    else if (g == RetryTarget.AutoAttach)
                    {
                        target.AutoAttach = merged.AutoAttach;
                    }
                    else if (g == RetryTarget.Preferences)
                    {
                        target.MinimizeOnLaunch = merged.MinimizeOnLaunch;
                        target.MinimizeToTrayOnClose = merged.MinimizeToTrayOnClose;
                    }
                }
                else
                {
                    errors.Add(string.IsNullOrEmpty(err) ? "设置超出允许范围。" : err);
                }
                }
            }
            invalidSummary = errors.Count == 0 ? null : string.Join("\n", errors.ToArray());
        }
    }

    // Tracks individual option controls edited in the current uncommitted session so
    // draft construction overrides only explicitly edited fields, never stale siblings.
    internal sealed class LiveOptionEdits
    {
        private bool hasMonitorId;
        private string monitorId;
        private bool hasWindowMode;
        private int windowMode;
        private bool hasCustomMode;
        private bool customMode;
        private bool hasWidth;
        private string widthText;
        private bool hasHeight;
        private string heightText;
        private bool hasRefresh;
        private string refreshText;
        private bool hasChangeDesktop;
        private bool changeDesktop;

        private bool hasReduceBackground;
        private bool reduceBackground;
        private bool hasBackgroundFps;
        private string backgroundFpsText;

        private bool hasPriority;
        private int priority;
        private bool hasAutoClose;
        private bool hasFpsAgent;
        private bool autoClose;
        private bool fpsAgent;

        internal bool HasMonitorId { get { return hasMonitorId; } }
        internal bool HasWindowMode { get { return hasWindowMode; } }
        internal bool HasCustomMode { get { return hasCustomMode; } }
        internal bool HasWidth { get { return hasWidth; } }
        internal bool HasHeight { get { return hasHeight; } }
        internal bool HasRefresh { get { return hasRefresh; } }
        internal bool HasChangeDesktop { get { return hasChangeDesktop; } }
        internal bool HasReduceBackground { get { return hasReduceBackground; } }
        internal bool HasBackgroundFps { get { return hasBackgroundFps; } }
        internal bool HasPriority { get { return hasPriority; } }
        internal bool HasAutoClose { get { return hasAutoClose; } }
        internal bool HasFpsAgent { get { return hasFpsAgent; } }
        internal bool HasDisplay { get { return hasMonitorId || hasWindowMode || hasCustomMode || hasWidth || hasHeight || hasRefresh || hasChangeDesktop; } }
        internal bool HasBackground { get { return hasReduceBackground || hasBackgroundFps; } }
        internal bool HasAutomation { get { return hasPriority || hasAutoClose || hasFpsAgent; } }
        internal bool HasAny { get { return HasDisplay || HasBackground || HasAutomation; } }

        internal void EditMonitorId(string value) { hasMonitorId = true; monitorId = value; }
        internal void EditWindowMode(int index) { hasWindowMode = true; windowMode = index; }
        internal void EditCustomMode(bool value) { hasCustomMode = true; customMode = value; }
        internal void EditWidth(string text) { hasWidth = true; widthText = text; }
        internal void EditHeight(string text) { hasHeight = true; heightText = text; }
        internal void EditRefresh(string text) { hasRefresh = true; refreshText = text; }
        internal void EditChangeDesktop(bool value) { hasChangeDesktop = true; changeDesktop = value; }

        internal void EditReduceBackground(bool value) { hasReduceBackground = true; reduceBackground = value; }
        internal void EditBackgroundFps(string text) { hasBackgroundFps = true; backgroundFpsText = text; }

        internal void EditPriority(int value) { hasPriority = true; priority = value; }
        internal void EditAutoClose(bool value) { hasAutoClose = true; autoClose = value; }
        internal void EditFpsAgent(bool value) { hasFpsAgent = true; fpsAgent = value; }

        internal void ClearGroup(RetryTarget target)
        {
            if (target == RetryTarget.Display)
            {
                hasMonitorId = hasWindowMode = hasCustomMode = hasWidth = hasHeight = hasRefresh = hasChangeDesktop = false;
                monitorId = widthText = heightText = refreshText = null;
            }
            else if (target == RetryTarget.Background)
            {
                hasReduceBackground = hasBackgroundFps = false;
                backgroundFpsText = null;
            }
            else if (target == RetryTarget.Automation)
            {
                hasPriority = hasFpsAgent = hasAutoClose = false;
            }
        }

        internal delegate string DisplayValidator(
            AppConfig candidate,
            string id,
            int mode,
            bool custom,
            int width,
            int height,
            int hz,
            bool desktop,
            int priority,
            bool close,
            bool lower,
            int background);

        internal void ApplyTo(AppConfig draft, out string invalidSummary, string fallbackMonitorId = null, DisplayValidator validateDisplay = null)
        {
            var errors = new System.Collections.Generic.List<string>();

            if (HasBackground)
            {
                if (hasReduceBackground) draft.ReduceBackground = reduceBackground;
                if (hasBackgroundFps)
                {
                    int bgLimit;
                    if (UiContract.Integer(backgroundFpsText, 1, 1000, out bgLimit))
                        draft.BackgroundFps = bgLimit;
                    else
                        errors.Add("后台帧率请输入 1–1000 的整数。");
                }
                if (draft.ReduceBackground && !AppConfig.IsValidFps(draft.BackgroundFps))
                    errors.Add("后台帧率请输入 1–1000 的整数。");
            }

            if (HasAutomation)
            {
                if (hasPriority)
                {
                    if (priority >= -1 && priority <= 1) draft.Priority = priority;
                    else errors.Add("设置超出允许范围。");
                }
                if (hasAutoClose) draft.AutoClose = autoClose;
                if (hasFpsAgent) draft.FpsAgent = fpsAgent;
            }

            if (HasDisplay)
            {
                string targetMon = hasMonitorId ? monitorId : (string.IsNullOrEmpty(draft.MonitorId) ? fallbackMonitorId : draft.MonitorId);
                int mode = hasWindowMode ? windowMode : (int)draft.WindowMode;
                bool custom = hasCustomMode ? customMode : draft.CustomMode;
                bool desktop = hasChangeDesktop ? changeDesktop : draft.ChangeDesktop;
                int w = draft.Width;
                int h = draft.Height;
                int hz = draft.Refresh;
                bool dimInvalid = false;

                if (hasWidth)
                {
                    int parsedW;
                    if (UiContract.Integer(widthText, 640, 32768, out parsedW)) w = parsedW;
                    else dimInvalid = true;
                }
                if (hasHeight)
                {
                    int parsedH;
                    if (UiContract.Integer(heightText, 480, 32768, out parsedH)) h = parsedH;
                    else dimInvalid = true;
                }
                if (hasRefresh)
                {
                    int parsedHz;
                    if (UiContract.Integer(refreshText, 2, 2000, out parsedHz)) hz = parsedHz;
                    else dimInvalid = true;
                }

                if (dimInvalid)
                {
                    errors.Add("请填写整数。宽 640–32768，高 480–32768，Hz 2–2000。");
                }
                else
                {
                    using var candidate = draft.Snapshot();
                    var validator = validateDisplay ?? SessionCommands.ApplyOptions;
                    string dispErr = validator(
                        candidate,
                        string.IsNullOrEmpty(targetMon) ? null : targetMon,
                        mode,
                        custom,
                        w,
                        h,
                        hz,
                        desktop,
                        candidate.Priority,
                        candidate.AutoClose,
                        candidate.ReduceBackground,
                        candidate.BackgroundFps);
                    if (dispErr != null)
                    {
                        errors.Add(dispErr);
                    }
                    else
                    {
                        if (hasMonitorId) draft.MonitorId = candidate.MonitorId;
                        draft.WindowMode = candidate.WindowMode;
                        draft.CustomMode = candidate.CustomMode;
                        draft.ChangeDesktop = candidate.ChangeDesktop;
                        draft.Width = candidate.Width;
                        draft.Height = candidate.Height;
                        draft.Refresh = candidate.Refresh;
                    }
                }
            }

            invalidSummary = errors.Count == 0 ? null : string.Join("\n", errors.ToArray());
        }
    }

    internal struct SessionView
    {
        internal string Title, Limit, Pid, Visibility, Background;
        internal WindowVisibility VisibilityState;
        internal int EffectiveBackgroundLimit;
        internal bool Working, Running, Failed, CanLaunch, CanAttach, CanEnd, CanEdit;
        internal static SessionView FromSnapshot(in FpsUnlockerEngine.EngineStateSnapshot eng,
            bool configured,bool ready,bool busy,int global) =>
            Map(eng.State,configured,ready,busy,eng.IsRunning,eng.CanRetryMonitoring,
                eng.EffectiveFps,eng.ActivePid,eng.Visibility,eng.SessionBackground,
                eng.IsRunning ? eng.TargetFps : global);

        internal static SessionView Map(EngineState state, bool configured, bool ready, bool busy,
            bool running, bool retry, int confirmed, uint pid, WindowVisibility visibility, int background, int target)
        {
            bool active = state == EngineState.Monitoring && running;
            bool failed = state == EngineState.MonitoringError;
            bool pending = state == EngineState.Launching || state == EngineState.Initializing;
            bool working = pending || busy || state == EngineState.Disposing;
            bool free = !working && !running && !failed && state != EngineState.Disposed && !active;
            string title;
            switch (state)
            {
                case EngineState.Launching: title = "正在启动"; break;
                case EngineState.Initializing: title = "正在核验"; break;
                case EngineState.Monitoring: title = active ? "监控中" : "正在结束"; break;
                case EngineState.MonitoringError: title = "监控异常"; break;
                case EngineState.UserStopped: title = "已停止"; break;
                case EngineState.GameExited: title = "游戏已退出"; break;
                case EngineState.Disposing: title = "正在退出"; break;
                case EngineState.Disposed: title = "已退出"; break;
                default: title = !configured ? "未配置" : ready ? "就绪" : "待核验"; break;
            }
            return new SessionView
            {
                Title = title, Working = working, Running = active, Failed = failed,
                Limit = active && AppConfig.IsValidFps(confirmed) ? confirmed + " FPS" : "未核验",
                Pid = (active || pending) && pid > 0 ? pid.ToString() : "—",
                Visibility = !active || background == 0 ? "—" : visibility == WindowVisibility.Visible ?
                    "可见" : visibility == WindowVisibility.NotVisible ? "不可见" : "未知",
                VisibilityState = visibility,
                EffectiveBackgroundLimit = active ? background : 0,
                Background = active && background > 0 && AppConfig.IsValidFps(target) ? Math.Min(target, background) + " FPS" : "—",
                CanLaunch = free && configured || failed && retry && !working,
                CanAttach = free, CanEnd = (failed || running || pending) && state != EngineState.Disposing,
                CanEdit = free
            };
        }
    }
}
