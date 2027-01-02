using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using Windows.System;

namespace PetitPlanetFpsUnlocker;

// Wrap whole control groups at their measured width, including localized button labels.
internal sealed partial class InstanceControls : Panel
{
    private Windows.Foundation.Size Layout(double width,bool arrange)
    {
        double x=0,y=0,height=0,used=0;
        foreach(var element in Children)
        {
            if(element.Visibility==Visibility.Collapsed)continue;
            if(!arrange) element.Measure(new Windows.Foundation.Size(width,double.PositiveInfinity));
            var size=element.DesiredSize;
            if(x>0 && x+size.Width>width) {y+=height+4; x=height=0;}
            if(arrange) element.Arrange(new Windows.Foundation.Rect(x,y,size.Width,size.Height));
            height=Math.Max(height,size.Height);
            used=Math.Max(used,x+size.Width);
            x+=size.Width+12;
        }
        return new Windows.Foundation.Size(used,y+height);
    }
    protected override Windows.Foundation.Size MeasureOverride(Windows.Foundation.Size size)=>Layout(size.Width,false);
    protected override Windows.Foundation.Size ArrangeOverride(Windows.Foundation.Size size){ Layout(size.Width,true);return size;}
}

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
        internal CheckBox Follow;
        internal bool Dirty, Filling;
        internal long Edit, ErrorGeneration;
        internal TextBlock Hint;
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
        MultiUnlock.Toggled += (s,e)=>GuardState(()=>MultiToggleChanged(s,e));
        MultiCount.SelectionChanged += (s,e)=>GuardState(()=>MultiCountChanged(s,e));
        GoToRate.Click += (_,_)=>{
            Nav.SelectedItem=NavRate;
            Post(()=>{
                if(currentPageKey!="Rate" || MultiManagement.Visibility!=Visibility.Visible) return;
                Body.UpdateLayout();
                if(multiRows.Count!=0) multiRows[0].Target.Focus(FocusState.Keyboard);
                MultiHeading.StartBringIntoView(new BringIntoViewOptions { VerticalAlignmentRatio=0,AnimationDesired=false });
            });
        };
        ResetInstances.Click += (_,_)=>GuardState(()=>SaveInstance(-1,0));
        StopInstances.Click += async (_,_)=>{
            try{ await commands.StopAllAsync(); }
            catch(NativeStateReadException ex){RejectUnknownExit(ex);}
        };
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
            OptionFailure(Localization.T("未保存，请重新选择。")+" "+Localization.T(error));
            return;
        }
        commands.Cancel();
        commands.Reset(true);
        commands.ApplySaved(0,commands.InstanceCount);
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
            OptionFailure(Localization.T("未保存，请重新选择。")+" "+Localization.T(error));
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
        if (pendingEpoch != epoch)
        {
            pendingExits.Clear();
            pendingEpoch = epoch;
        }
        if (!pendingExits.Contains((source, generation))) pendingExits.Add((source, generation));
        if (commands.Busy || commands.Pending) { ScheduleRender(); return; }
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
        if (closeSucceeded && (commands.Busy || commands.Pending || modal)) return false;
        if (conflict || pendingRetry.HasAny || Array.Exists(commands.PendingApply,x=>x) || multiRows.Exists(r=>r.Dirty)) {pendingExits.Clear();return false;}
        if (!closed && !inQuit && !closing && closeSucceeded && !commands.Busy && !commands.Pending)
        {
            bool confirmed;
            try
            {
                var cfg = config.ReadFieldsSnapshot();
                confirmed = commands.HasConfirmedDeferredAutoCloseExit(pendingExits, cfg.UnlockMultiInstance, cfg.MultiInstanceCount);
            }
            catch (NativeStateReadException ex) { RejectUnknownExit(ex); return false; }
            if (UiContract.ShouldCompleteDeferredStopAutoQuit(true,closeSucceeded,false,commands.Busy,commands.Stopping,commands.Pending,closing,confirmed) && pendingEpoch == System.Threading.Volatile.Read(ref exitEpoch))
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
        SetContent(row.Follow,Localization.T("跟随全局"));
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
        var actions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        var follow = new CheckBox { MinWidth=0 };
        AutomationProperties.SetAutomationId(follow,"MultiFollow"+(index+1));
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
        actions.Children.Add(close);
        actions.Children.Add(endMgmt);
        root.Children.Add(title);
        root.Children.Add(status);
        var hint=new TextBlock{TextWrapping=TextWrapping.Wrap,Visibility=Visibility.Collapsed};
        AutomationProperties.SetAutomationId(hint,"MultiInputHint"+(index+1));
        AutomationProperties.SetLiveSetting(hint,AutomationLiveSetting.Polite);
        root.Children.Add(hint);
        var line = new InstanceControls();
        line.Children.Add(follow);
        line.Children.Add(controls);
        line.Children.Add(actions);
        root.Children.Add(line);
        MultiRowsPanel.Children.Add(root);
        int captured = index;
        var row = new MultiRow
        {
            Index = index,
            Root = root,
            Title = title,
            Status = status, Hint=hint,
            TargetLabel = targetLabel,
            Target = target,
            Follow = follow,
            Apply = apply,
            Close = close,
            EndManagement = endMgmt
        };
        target.TextChanging+=(_,_)=>{
            if(!row.Filling) {row.Edit++;row.Dirty=true;row.InputError=null;row.Hint.Visibility=Visibility.Collapsed;}
        };
        target.KeyDown+=(_,e)=>{
            if(e.Key==VirtualKey.Escape) {
                e.Handled=true;
                row.Edit++; row.Dirty=false; row.InputError=null;row.Hint.Visibility=Visibility.Collapsed;
                GuardState(()=>{
                    ShowPreset(row,config.Preset(index),config.TargetFps);
                    failedRows&=~(1<<index);
                    if(conflict)OptionsSaved(RetryTarget.None);
                });
            } else if(e.Key==VirtualKey.Enter) {
                e.Handled=true;
                GuardState(()=>ApplyInstanceTarget(index));
            }
        };
        target.LostFocus+=(_,_)=>{
            var version=row.Edit;
            Post(()=>{
                if(row.Dirty && version==row.Edit && row.InputError==null && index<multiRows.Count && multiRows[index]==row)
                    ApplyInstanceTarget(index);
            });
        };
        apply.Click+=(_,_)=>GuardState(()=>ApplyInstanceTarget(captured));
        follow.Click+=(_,_)=>GuardState(()=>SaveInstance(index,follow.IsChecked==true?0:config.TargetFps));
        close.Click+=async (_,_)=>{
            try {await CloseInstanceRowAsync(captured);} catch(NativeStateReadException ex){RejectUnknownExit(ex);}
        };
        endMgmt.Click+=(_,_)=>GuardState(()=>EndFailedInstanceRow(captured));
        ApplyMultiRowLanguage(row);
        multiRows.Add(row);
        return row;
    }

    private static void ShowPreset(MultiRow row,int preset,int global)
    {
        row.Follow.IsChecked=preset==0;
        if(row.Dirty) return;
        string value=(preset==0?global:preset).ToString();
        if(row.Target.Text==value) return;
        row.Filling=true;
        try {row.Target.Text=value;} finally {row.Filling=false;}
    }

    private bool SaveInstance(int index,int value)
    {
        if(!ready || closed || closing || commands.Busy || commands.Pending || Demo) return false;
        int start=index<0?0:index,end=index<0?10:index+1;
        var original=new int[10];
        for(int i=start;i<end;i++) original[i]=config.Preset(i);
        for(int i=start;i<end;i++) config.Preset(i,value);
        if(!config.Save(out string error))
        {
            for(int i=start;i<end;i++) config.Preset(i,original[i]);
            for(int i=start;i<end;i++)
                if(index>=0 || original[i]!=value) failedRows|=1<<i;
            if(index>=0){
                var failed=multiRows[index];
                failed.InputError=error;
                failed.ErrorGeneration=index<commands.InstanceCount?commands.EngineAt(index).SessionGeneration:0;
            }
            if(IsExternalConflict(config,error)) failedExternalConflict=true;
            OptionFailure(error);
            Render();
            return false;
        }
        for(int i=start;i<end;i++) {
            failedRows&=~(1<<i);
            if(i<multiRows.Count){
                var row=multiRows[i];
                row.Edit++; row.Dirty=false;
                row.InputError=null;
                ShowPreset(row,value,config.TargetFps);
            }
        }
        bool applied=commands.ApplySaved(start,end);
        OptionsSaved(RetryTarget.None);
        if(config.LastSaveOutcome==AppConfig.SaveOutcome.CommittedCleanupFailed) Status(config.LastCleanupWarning,false,true);
        return applied;
    }

    private bool ApplyInstanceTarget(int index)
    {
        if(!ready || closed || closing || commands.Busy || Demo || (uint)index>=multiRows.Count) return false;
        var row=multiRows[index];
        if(!row.Dirty && commands.PendingApply[index]){
            bool ok=commands.ApplySaved(index,index+1);
            OptionsSaved(RetryTarget.None);
            return ok;
        }
        return UiContract.CommitRow(row.Target.Text,row.Dirty,row.Edit,row.Edit,
            n=>SaveInstance(index,n),()=>{
                row.Edit++;row.Dirty=false;
                row.InputError="目标帧率请输入 1–1000 的整数。";
                row.ErrorGeneration=index<commands.InstanceCount ? commands.EngineAt(index).SessionGeneration : 0;
                ShowPreset(row,config.Preset(index),config.TargetFps);
                Render();
            });
    }

    private bool CommitRows()
    {
        for(int i=0;i<multiRows.Count;i++){
            var row=multiRows[i];
            if((!row.Dirty && !commands.PendingApply[i]) || ApplyInstanceTarget(i))continue;
            Restore();
            Nav.SelectedItem=NavRate;
            row.Target.Focus(FocusState.Programmatic);
            row.Target.StartBringIntoView();
            return false;
        }
        return true;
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
        SetVisibility(GoToRate, multi ? Visibility.Visible : Visibility.Collapsed);
        int needed=Math.Max(multiRows.FindLastIndex(r=>r.Dirty || r.InputError!=null),
            Array.FindLastIndex(commands.PendingApply,x=>x))+1;
        // A failed "follow" or reset can survive row trimming or a new session.
        if(failedRows!=0)needed=Math.Max(needed,int.Log2(failedRows)+1);
        SetVisibility(MultiManagement,multi || needed>0 ? Visibility.Visible : Visibility.Collapsed);
        SetVisibility(StopInstances,occupied && multi ? Visibility.Visible : Visibility.Collapsed);
        SetEnabled(StopInstances,!busy && !Demo);
        SetEnabled(ResetInstances,!busy && !Demo);
        if (!multi && needed==0)
        {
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
        int shown = Math.Max(needed,multi ? UiContract.ComputeVisibleMultiRowCount(configured, lastOccupiedIndex) : 0);
        if (!busy && multiRows.Count > shown && !multiRows.Exists(r=>r.Dirty)) TrimMultiRows(shown);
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
            int preset=config.Preset(i);
            int targetFps=preset==0?cfg.TargetFps:preset;
            ShowPreset(row,preset,cfg.TargetFps);
            SetEnabled(row.Follow,!busy&&!Demo);
            SetEnabled(row.Apply,!busy&&!Demo);
            SetEnabled(row.Target,!busy&&!Demo);
            if(row.InputError!=null && i<existing && !row.Dirty &&
                (snapshots[i].SessionGeneration!=row.ErrorGeneration ||
                (snapshots[i].State!=EngineState.Idle && !UiContract.ShouldKeepMultiInputError(snapshots[i].State,snapshots[i].SessionGeneration,row.ErrorGeneration))))
                row.InputError=null;
            string hint=row.InputError ?? (commands.PendingApply[i]?"已保存，尚未应用。请重试应用。":null);
            SetVisibility(row.Hint,hint==null?Visibility.Collapsed:Visibility.Visible);
            SetText(row.Hint,hint==null?"":Localization.T(hint));
            if(i>=existing)
            {
                SetText(row.Status,string.Format(Localization.T("未启动。启动时将使用 {0} FPS。"),targetFps));
                SetEnabled(row.Close,false);
                SetVisibility(row.EndManagement,Visibility.Collapsed);
                continue;
            }
            var eng=commands.EngineAt(i);
            ref readonly var snap=ref snapshots[i];

            if(commands.PendingApply[i]) targetFps=snap.TargetFps;
            string text;
            if (snap.State == EngineState.Monitoring && row.Target.FocusState != FocusState.Unfocused)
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
                        text = string.Format(Localization.T("未启动。启动时将使用 {0} FPS。"), targetFps);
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

            SetEnabled(row.Close, (liveForControls || isError) && !busy && !closing && !Demo);
            SetVisibility(row.EndManagement, isError ? Visibility.Visible : Visibility.Collapsed);
            SetEnabled(row.EndManagement, isError && !busy && !closing && !Demo);
        }
        string summary;
        if (!multi) summary=Localization.T("多开已关闭");
        else if (busy && commands.Pending) summary = string.Format(Localization.T("多开已开启：正在启动 {0} 个实例，请稍候…"), configured);
        else if (live > 0) summary = string.Format(Localization.T("多开已开启：当前 {0} 个实例由工具管理（配置 {1} 个）。每个实例的帧率目标独立，可单独调整或关闭。"), live, configured);
        else if (occupied) summary = Localization.T("多开已开启：存在监控异常的实例，可关闭或结束管理后重试。");
        else summary = string.Format(Localization.T("多开已开启：点击「启动并解锁」将依次拉起 {0} 个客户端。"), configured);
        SetText(MultiStatusText, summary);
    }
}
