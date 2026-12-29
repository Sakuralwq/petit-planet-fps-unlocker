using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using Windows.System;

namespace PetitPlanetFpsUnlocker;

// Multi-account launch controls (opt-in, default off) and per-instance session rows.
// The frozen native HUD module is never modified; HUD code continues to bind only to `engine`
// (instance 1). Extra instances have their own native FPS engines and never receive HUD commands.
public sealed partial class StandardWindow
{
    private sealed class MultiRow
    {
        internal int Index;
        internal StackPanel Root;
        internal TextBlock Title;
        internal TextBlock Status;
        internal TextBlock TargetLabel;
        internal TextBox Target;
        internal Button Apply;
        internal Button Close;
        internal Button EndManagement;
        internal string InputError;
        internal long InputErrorGeneration;
    }

    private sealed class ExtraBinding
    {
        internal Action<EngineState> OnState;
        internal Action<string, FpsUnlockerEngine.StatusSeverity, long> OnStatus;
        internal Action OnExited;
        internal int PendingCallbacks;
        internal bool Detached;
    }

    private readonly List<MultiRow> multiRows = new();
    private readonly Dictionary<FpsUnlockerEngine, (long Generation, string Text, FpsUnlockerEngine.StatusSeverity Severity)> extraMessages = new();
    private readonly Dictionary<FpsUnlockerEngine, ExtraBinding> extraBindings = new();
    private readonly List<(FpsUnlockerEngine Engine, long Generation)> pendingExits = new();
    // Invalidated on any thread. The list and pendingEpoch belong to the dispatcher.
    private int exitEpoch;
    private int pendingEpoch;
    private bool fillingMulti;
    private bool extraTrimDeferred;

    private void InitMulti(in AppConfig.ConfigFieldsSnapshot initial)
    {
        fillingMulti = true;
        try
        {
            for (int i = 1; i <= 10; i++) MultiCount.Items.Add(i.ToString());
            MultiUnlock.IsOn = initial.UnlockMultiInstance;
            int configured = Math.Clamp(initial.MultiInstanceCount, 1, 10);
            MultiCount.SelectedIndex = configured - 1;
        }
        finally { fillingMulti = false; }
        MultiUnlock.Toggled += MultiToggleChanged;
        MultiCount.SelectionChanged += MultiCountChanged;
        commands.ExtraEngineCreated = AttachExtraEngine;
        commands.ExtraEngineRemoving = DetachExtraEngine;
        commands.StopCompleted = OnStopCompleted;
    }

    private void MultiToggleChanged(object sender, RoutedEventArgs e)
    {
        if (!ready || closed || closing || fillingMulti || Demo) return;
        bool previous = config.UnlockMultiInstance;
        bool desired = MultiUnlock.IsOn;
        if (desired == previous) return;
        if (commands.AnyOccupied() || commands.Busy)
        {
            fillingMulti = true; MultiUnlock.IsOn = previous; fillingMulti = false;
            Status("实例运行期间不可更改多开设置。", false, true);
            return;
        }
        config.UnlockMultiInstance = desired;
        if (!config.Save(out string error))
        {
            config.UnlockMultiInstance = previous;
            fillingMulti = true; MultiUnlock.IsOn = previous; fillingMulti = false;
            if (IsExternalConflict(config, error)) failedExternalConflict = true;
            OptionFailure(error);
            return;
        }
        commands.Cancel();
        commands.Reset(true);
        paused = false;
        pendingExits.Clear();
        if (!desired) commands.TrimIdleExtraEngines(1, CanDisposeExtraEngine);
        OptionsSaved(RetryTarget.None);
        if (config.LastSaveOutcome == AppConfig.SaveOutcome.CommittedCleanupFailed && !string.IsNullOrEmpty(config.LastCleanupWarning))
            Status(config.LastCleanupWarning, false, true);
    }

    private void MultiCountChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!ready || closed || closing || fillingMulti || Demo) return;
        if (MultiCount.SelectedIndex < 0) return;
        int previous = config.MultiInstanceCount;
        int desired = MultiCount.SelectedIndex + 1;
        if (desired == previous) return;
        if (commands.AnyOccupied() || commands.Busy)
        {
            fillingMulti = true; MultiCount.SelectedIndex = Math.Clamp(previous, 1, 10) - 1; fillingMulti = false;
            Status("实例运行期间不可更改多开数量。", false, true);
            return;
        }
        config.MultiInstanceCount = desired;
        if (!config.Save(out string error))
        {
            config.MultiInstanceCount = previous;
            fillingMulti = true; MultiCount.SelectedIndex = Math.Clamp(previous, 1, 10) - 1; fillingMulti = false;
            if (IsExternalConflict(config, error)) failedExternalConflict = true;
            OptionFailure(error);
            return;
        }
        pendingExits.Clear();
        if (desired < previous) commands.TrimIdleExtraEngines(desired, CanDisposeExtraEngine);
        OptionsSaved(RetryTarget.None);
        if (config.LastSaveOutcome == AppConfig.SaveOutcome.CommittedCleanupFailed && !string.IsNullOrEmpty(config.LastCleanupWarning))
            Status(config.LastCleanupWarning, false, true);
    }

    private bool CanDisposeExtraEngine(FpsUnlockerEngine extra)
    {
        if (extraBindings.TryGetValue(extra, out var binding) &&
            System.Threading.Volatile.Read(ref binding.PendingCallbacks) > 0)
        {
            extraTrimDeferred = true;
            return false;
        }
        return true;
    }

    private void TryTrimIdleExtraEngines(in AppConfig.ConfigFieldsSnapshot cfg)
    {
        if (Demo || closed || closing) return;
        int desired = cfg.UnlockMultiInstance ? Math.Clamp(cfg.MultiInstanceCount, 1, 10) : 1;
        if (commands.InstanceCount > desired)
            commands.TrimIdleExtraEngines(desired, CanDisposeExtraEngine);
        if (commands.InstanceCount <= desired)
            extraTrimDeferred = false;
    }

    private void PostForExtra(ExtraBinding binding, Action action)
    {
        System.Threading.Interlocked.Increment(ref binding.PendingCallbacks);
        bool enqueued = queue.TryEnqueue(() =>
        {
            try
            {
                if (closed || closing || binding.Detached) return;
                action();
            }
            catch (NativeStateReadException ex) { RejectUnknownExit(ex); }
            finally
            {
                if (System.Threading.Interlocked.Decrement(ref binding.PendingCallbacks) == 0 &&
                    extraTrimDeferred && !closed && !closing && !binding.Detached)
                {
                    extraTrimDeferred = false;
                    try
                    {
                        var cfg = config.ReadFieldsSnapshot();
                        TryTrimIdleExtraEngines(in cfg);
                    }
                    catch (NativeStateReadException ex) { RejectUnknownExit(ex); }
                }
            }
        });
        if (!enqueued) System.Threading.Interlocked.Decrement(ref binding.PendingCallbacks);
    }

    private void AttachExtraEngine(int index, FpsUnlockerEngine extra)
    {
        var binding = new ExtraBinding();
        binding.OnState = newState => PostForExtra(binding, () =>
        {
            if (extra.State != newState) return;
            if (newState is EngineState.Launching or EngineState.Idle or EngineState.GameExited or EngineState.UserStopped)
                extraMessages.Remove(extra);
            ScheduleRender();
        });
        binding.OnStatus = (text, severity, generation) => PostForExtra(binding, () =>
        {
            var st = extra.CaptureStatus();
            if (st.State == EngineState.Disposed || generation != st.SessionGeneration) return;
            if (severity == FpsUnlockerEngine.StatusSeverity.Error ||
                (severity == FpsUnlockerEngine.StatusSeverity.Info && st.State == EngineState.Monitoring))
            {
                extraMessages[extra] = (generation, text, severity);
            }
            ScheduleRender();
        });
        binding.OnExited = () =>
        {
            if (!TryReadExitIdentity(extra, out long generation, out int epoch)) return;
            PostForExtra(binding, () =>
            {
                if (extraMessages.TryGetValue(extra, out var message) && message.Generation == generation)
                    extraMessages.Remove(extra);
                ScheduleRender();
                MaybeAutoQuit(extra, generation, epoch);
            });
        };
        extraBindings[extra] = binding;
        extra.StateChanged += binding.OnState;
        extra.StatusReported += binding.OnStatus;
        extra.GameExited += binding.OnExited;
    }

    private void DetachExtraEngine(FpsUnlockerEngine extra)
    {
        if (extra == null) return;
        extraMessages.Remove(extra);
        for (int i = pendingExits.Count - 1; i >= 0; i--)
            if (ReferenceEquals(pendingExits[i].Engine, extra))
                pendingExits.RemoveAt(i);
        if (extraBindings.TryGetValue(extra, out var binding))
        {
            binding.Detached = true;
            extra.StateChanged -= binding.OnState;
            extra.StatusReported -= binding.OnStatus;
            extra.GameExited -= binding.OnExited;
            extraBindings.Remove(extra);
        }
    }

    // Capture identity before posting. A later exit on the same engine is a different request.
    private bool TryReadExitIdentity(FpsUnlockerEngine source, out long generation, out int epoch)
    {
        epoch = System.Threading.Volatile.Read(ref exitEpoch);
        try
        {
            generation = source.SessionGeneration;
            return generation > 0;
        }
        catch (NativeStateReadException ex)
        {
            generation = 0;
            // A modal loop can finish before the dispatcher processes this failure.
            System.Threading.Interlocked.Increment(ref exitEpoch);
            Post(DiscardStaleExits);
            DiagLogger.LogException("UI", "ExitIdentity", ex);
            return false;
        }
    }

    private void DiscardStaleExits()
    {
        if (pendingEpoch != System.Threading.Volatile.Read(ref exitEpoch)) pendingExits.Clear();
    }

    private void RejectUnknownExit(NativeStateReadException ex)
    {
        System.Threading.Interlocked.Increment(ref exitEpoch);
        pendingExits.Clear();
        DiagLogger.LogException("UI", "ExitStatus", ex);
    }

    private void MaybeAutoQuit(FpsUnlockerEngine source, long generation, int epoch)
    {
        if (closed || closing || inQuit || epoch != System.Threading.Volatile.Read(ref exitEpoch) || generation <= 0 ||
            commands.IsAutoQuitSuppressed(source, generation)) return;
        FpsUnlockerEngine.EngineStateSnapshot st;
        try { st = source.CaptureStatus(); }
        catch (NativeStateReadException ex) { RejectUnknownExit(ex); return; }
        if (st.SessionGeneration != generation || st.State != EngineState.GameExited || !st.CloseAfterExit) return;
        if (commands.Stopping)
        {
            if (!UiContract.ShouldDeferAutoQuitDuringStop(st.State, st.CloseAfterExit,
                commands.Stopping, commands.Pending, commands.Closing)) return;
        }
        else if (!UiContract.ShouldAutoQuit(st.State, st.CloseAfterExit, false,
            commands.Busy, commands.Stopping, commands.Pending)) return;

        if (pendingEpoch != epoch)
        {
            pendingExits.Clear();
            pendingEpoch = epoch;
        }
        if (!pendingExits.Contains((source, generation))) pendingExits.Add((source, generation));
        if (commands.Stopping) { ScheduleRender(); return; }
        TryCompleteAutoQuit();
    }

    private void OnStopCompleted(bool closeSucceeded)
    {
        if (!closeSucceeded) System.Threading.Interlocked.Increment(ref exitEpoch);
        TryCompleteAutoQuit(closeSucceeded);
    }

    private bool TryCompleteAutoQuit(bool closeSucceeded = true)
    {
        if (pendingExits.Count == 0) return false;
        if (!closed && !inQuit && !closing && closeSucceeded && !commands.Busy && !commands.Pending)
        {
            bool confirmed;
            try
            {
                var cfg = config.ReadFieldsSnapshot();
                confirmed = commands.HasConfirmedDeferredAutoCloseExit(pendingExits, cfg.UnlockMultiInstance, cfg.MultiInstanceCount);
            }
            catch (NativeStateReadException ex) { RejectUnknownExit(ex); return false; }
            if (confirmed && pendingEpoch == System.Threading.Volatile.Read(ref exitEpoch))
            {
                // Keep the identities, never just a boolean, across nested modal loops.
                if (modal) return false;
                pendingExits.Clear();
                Quit();
                return true;
            }
        }
        pendingExits.Clear();
        return false;
    }

    private static void ApplyMultiRowLanguage(MultiRow row)
    {
        SetText(row.TargetLabel, Localization.T("目标帧率"));
        SetContent(row.Apply, Localization.T("设定帧率"));
        SetContent(row.Close, Localization.T("关闭此实例"));
        SetContent(row.EndManagement, Localization.T("结束管理"));
        int n = row.Index + 1;
        AutomationProperties.SetName(row.Target, string.Format(Localization.T("实例 {0} 目标帧率"), n));
        AutomationProperties.SetName(row.Apply, string.Format(Localization.T("实例 {0} 设定帧率"), n));
        AutomationProperties.SetName(row.Close, string.Format(Localization.T("实例 {0} 关闭此实例"), n));
        AutomationProperties.SetName(row.EndManagement, string.Format(Localization.T("实例 {0} 结束管理"), n));
    }

    private void RefreshMultiLanguage()
    {
        foreach (var row in multiRows) ApplyMultiRowLanguage(row);
    }

    private void TrimMultiRows(int targetCount)
    {
        int desired = Math.Max(0, targetCount);
        while (multiRows.Count > desired)
        {
            int last = multiRows.Count - 1;
            var row = multiRows[last];
            multiRows.RemoveAt(last);
            MultiRowsPanel.Children.Remove(row.Root);
        }
    }

    private MultiRow CreateMultiRow(int index)
    {
        var root = new StackPanel { Spacing = 4, Visibility = Visibility.Collapsed };
        var title = new TextBlock { FontWeight = Microsoft.UI.Text.FontWeights.SemiBold };
        AutomationProperties.SetAutomationId(title, "MultiRowTitle" + (index + 1));
        var status = new TextBlock { TextWrapping = TextWrapping.Wrap };
        AutomationProperties.SetAutomationId(status, "MultiRowStatus" + (index + 1));
        AutomationProperties.SetLiveSetting(status, AutomationLiveSetting.Polite);
        var controls = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        var targetLabel = new TextBlock { Text = "目标帧率", VerticalAlignment = VerticalAlignment.Center };
        AutomationProperties.SetAutomationId(targetLabel, "MultiTargetLabel" + (index + 1));
        var target = new TextBox { Width = 96, VerticalAlignment = VerticalAlignment.Center };
        AutomationProperties.SetAutomationId(target, "MultiTarget" + (index + 1));
        var apply = new Button { Content = "设定帧率" };
        AutomationProperties.SetAutomationId(apply, "MultiApply" + (index + 1));
        var close = new Button { Content = "关闭此实例" };
        AutomationProperties.SetAutomationId(close, "MultiClose" + (index + 1));
        var endMgmt = new Button { Content = "结束管理", Visibility = Visibility.Collapsed };
        AutomationProperties.SetAutomationId(endMgmt, "MultiEnd" + (index + 1));
        controls.Children.Add(targetLabel);
        controls.Children.Add(target);
        controls.Children.Add(apply);
        controls.Children.Add(close);
        controls.Children.Add(endMgmt);
        root.Children.Add(title);
        root.Children.Add(status);
        root.Children.Add(controls);
        MultiRowsPanel.Children.Add(root);
        int captured = index;
        apply.Click += (_, _) => ApplyInstanceTarget(captured);
        close.Click += async (_, _) => await CloseInstanceRowAsync(captured);
        endMgmt.Click += (_, _) => EndFailedInstanceRow(captured);
        target.KeyDown += (_, e) =>
        {
            if (e.Key != VirtualKey.Enter) return;
            e.Handled = true;
            ApplyInstanceTarget(captured);
        };
        var row = new MultiRow
        {
            Index = index,
            Root = root,
            Title = title,
            Status = status,
            TargetLabel = targetLabel,
            Target = target,
            Apply = apply,
            Close = close,
            EndManagement = endMgmt
        };
        ApplyMultiRowLanguage(row);
        multiRows.Add(row);
        return row;
    }

    private void ApplyInstanceTarget(int index)
    {
        if (!ready || closed || closing || commands.Busy || Demo) return;
        if (index < 0 || index >= multiRows.Count || index >= commands.InstanceCount) return;
        var row = multiRows[index];
        var eng = commands.EngineAt(index);
        if (!UiContract.Integer(row.Target.Text, 1, 1000, out int value))
        {
            row.InputError = "目标帧率请输入 1–1000 的整数。";
            row.InputErrorGeneration = eng.SessionGeneration;
            Render();
            return;
        }
        row.InputError = null;
        extraMessages.Remove(eng);
        if (index == 0)
        {
            // Instance 1 stays the primary/config-bound engine: existing global rate controls keep
            // working unchanged. Setting here also persists the default used at next launch.
            Target(value);
        }
        else
        {
            eng.TargetFps = value;
            Render();
        }
    }

    private async Task CloseInstanceRowAsync(int index)
    {
        if (!ready || closed || closing || commands.Busy || commands.Pending || commands.Stopping || Demo) return;
        if (index < 0 || index >= commands.InstanceCount) return;
        var st = commands.EngineAt(index).CaptureStatus();
        if (!SessionCommands.IsOccupied(in st)) return;
        int rowNum = index + 1;
        StatusDynamic(() => string.Format(Localization.T("正在关闭实例 {0}…"), rowNum), false, false);
        var summary = await commands.CloseInstanceAsync(index);
        if (closed || closing) return;
        if (summary.Confirmed + summary.Failed + summary.Pending > 0)
        {
            StatusDynamic(
                () => string.Format(Localization.T("实例 {0}："), rowNum) + summary.Describe(),
                summary.Failed > 0,
                summary.Pending > 0 || !summary.AllConfirmed);
        }
        Render();
    }

    private void EndFailedInstanceRow(int index)
    {
        if (!ready || closed || closing || commands.Busy || commands.Pending || commands.Stopping || Demo) return;
        if (index < 0 || index >= commands.InstanceCount) return;
        var eng = commands.EngineAt(index);
        if (commands.EndFailedManagement(index))
        {
            extraMessages.Remove(eng);
            if (index < multiRows.Count) multiRows[index].InputError = null;
            Status("已结束本次管理，游戏是否退出尚未确认。", false, true);
        }
        else
        {
            Status("会话尚未完成清理，请稍后重试。", true, false);
        }
        Render();
    }

    private string MultiHeadline(in AppConfig.ConfigFieldsSnapshot cfg, int live, bool anyOccupied)
    {
        if (!cfg.UnlockMultiInstance || Demo) return null;
        int configured = Math.Clamp(cfg.MultiInstanceCount, 1, 10);
        if (commands.Pending) return string.Format(Localization.T("多开：正在启动 {0} 个实例…"), configured);
        if (live > 0) return string.Format(Localization.T("多开：{0}/{1} 个实例受管"), live, configured);
        if (anyOccupied) return Localization.T("多开：存在需处理的实例");
        return string.Format(Localization.T("多开已就绪（{0} 个客户端）"), configured);
    }

    private void RenderMulti(
        in AppConfig.ConfigFieldsSnapshot cfg,
        FpsUnlockerEngine.EngineStateSnapshot[] snapshots,
        int existing,
        int live,
        bool occupied)
    {
        if (!ready || closed || MultiUnlock == null) return;
        bool multi = cfg.UnlockMultiInstance;
        bool busy = commands.Busy || commands.Pending || closing || commands.Stopping;
        bool canConfigure = !busy && !occupied && !Demo;
        SetEnabled(MultiUnlock, canConfigure);
        SetEnabled(MultiCount, canConfigure);
        if (!multi)
        {
            if (!busy && !occupied && multiRows.Count > 0) TrimMultiRows(0);
            SetVisibility(MultiRowsPanel, Visibility.Collapsed);
            SetText(MultiStatusText, Localization.T("多开已关闭"));
            return;
        }
        int configured = Math.Clamp(cfg.MultiInstanceCount, 1, 10);
        int lastOccupiedIndex = -1;
        for (int i = existing - 1; i >= 0; i--)
        {
            if (SessionCommands.IsOccupied(in snapshots[i]))
            {
                lastOccupiedIndex = i;
                break;
            }
        }
        int shown = UiContract.ComputeVisibleMultiRowCount(configured, lastOccupiedIndex);
        if (!busy && multiRows.Count > shown) TrimMultiRows(shown);
        SetVisibility(MultiRowsPanel, shown > 0 ? Visibility.Visible : Visibility.Collapsed);
        while (multiRows.Count < shown) CreateMultiRow(multiRows.Count);
        for (int i = 0; i < multiRows.Count; i++)
        {
            var row = multiRows[i];
            bool visible = i < shown;
            SetVisibility(row.Root, visible ? Visibility.Visible : Visibility.Collapsed);
            if (!visible) continue;
            string titleText = string.Format(Localization.T(i == 0 ? "实例 {0}（主实例）" : "实例 {0}"), i + 1);
            SetText(row.Title, titleText);
            if (i >= existing)
            {
                row.InputError = null;
                int defaultFps = AppConfig.ClampFps(cfg.TargetFps);
                SetText(row.Status, string.Format(Localization.T("未启动。启动时将使用 {0} FPS。"), defaultFps));
                string defaultFpsText = defaultFps.ToString();
                if (row.Target.FocusState == FocusState.Unfocused && row.Target.Text != defaultFpsText)
                    row.Target.Text = defaultFpsText;
                SetEnabled(row.Apply, false);
                SetEnabled(row.Close, false);
                SetEnabled(row.Target, false);
                SetVisibility(row.EndManagement, Visibility.Collapsed);
                SetEnabled(row.EndManagement, false);
                continue;
            }
            var eng = commands.EngineAt(i);
            ref readonly var snap = ref snapshots[i];

            if (row.InputError != null && !UiContract.ShouldKeepMultiInputError(snap.State, snap.SessionGeneration, row.InputErrorGeneration))
                row.InputError = null;

            int targetFps = snap.TargetFps > 0 ? snap.TargetFps : cfg.TargetFps;
            string targetFpsText = targetFps.ToString();
            if (row.Target.FocusState == FocusState.Unfocused && row.InputError == null && row.Target.Text != targetFpsText)
                row.Target.Text = targetFpsText;

            string text;
            if ((snap.State == EngineState.Monitoring || snap.State == EngineState.Initializing) && row.InputError != null)
            {
                text = Localization.T(row.InputError);
            }
            else if (snap.State == EngineState.Monitoring && row.Target.FocusState != FocusState.Unfocused)
            {
                text = string.Format(Localization.T("PID {0}：运行中，已核验上限 {1} FPS，目标输入待确认。"), snap.ActivePid, snap.EffectiveFps);
            }
            else
            {
                switch (snap.State)
                {
                    case EngineState.Launching:
                        text = Localization.T("正在启动…");
                        break;
                    case EngineState.Initializing:
                        text = string.Format(Localization.T("PID {0}：正在初始化；目标 {1} FPS。"), snap.ActivePid, targetFps);
                        break;
                    case EngineState.Monitoring:
                        text = string.Format(Localization.T("PID {0}：运行中，已核验上限 {1} FPS，目标 {2} FPS。"), snap.ActivePid, snap.EffectiveFps, targetFps);
                        break;
                    case EngineState.MonitoringError:
                        text = Localization.T("监控异常，已停止帧率写入；可关闭该实例或结束管理。");
                        break;
                    case EngineState.GameExited:
                        text = Localization.T("已退出。");
                        break;
                    case EngineState.UserStopped:
                        text = Localization.T("已停止管理（游戏可能仍在运行）。");
                        break;
                    default:
                        text = string.Format(Localization.T("未启动。启动时将使用 {0} FPS。"), AppConfig.ClampFps(cfg.TargetFps));
                        break;
                }
                if (extraMessages.TryGetValue(eng, out var msg))
                {
                    bool keep = msg.Generation == snap.SessionGeneration &&
                        snap.State is EngineState.Initializing or EngineState.Monitoring or EngineState.MonitoringError;
                    if (!keep) extraMessages.Remove(eng);
                    else if (!string.IsNullOrEmpty(msg.Text))
                        text += " " + DiagLogger.RedactSensitivePaths(Localization.T(msg.Text));
                }
            }
            SetText(row.Status, text);

            bool isError = snap.State == EngineState.MonitoringError;
            bool liveForControls = snap.IsRunning || snap.State is EngineState.Initializing or EngineState.Monitoring;
            SetEnabled(row.Target, liveForControls && !busy && !Demo);
            SetEnabled(row.Apply, liveForControls && !busy && !Demo);
            SetEnabled(row.Close, (liveForControls || isError) && !busy && !closing && !Demo);
            SetVisibility(row.EndManagement, isError ? Visibility.Visible : Visibility.Collapsed);
            SetEnabled(row.EndManagement, isError && !busy && !closing && !Demo);
        }
        string summary;
        if (busy && commands.Pending) summary = string.Format(Localization.T("多开已开启：正在启动 {0} 个实例，请稍候…"), configured);
        else if (live > 0) summary = string.Format(Localization.T("多开已开启：当前 {0} 个实例由工具管理（配置 {1} 个）。每个实例的帧率目标独立，可单独调整或关闭。"), live, configured);
        else if (occupied) summary = Localization.T("多开已开启：存在监控异常的实例，可关闭或结束管理后重试。");
        else summary = string.Format(Localization.T("多开已开启：点击「启动并解锁」将依次拉起 {0} 个客户端。"), configured);
        SetText(MultiStatusText, summary);
    }
}
