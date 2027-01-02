using System;
using System.Collections.Generic;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Windows.System;

namespace PetitPlanetFpsUnlocker;

public sealed partial class StandardWindow
{
    private enum OptionGroup { Display, Background, Automation }
    private List<MonitorTarget> monitors;
    private bool fillingOptions;
    private string displayErrorRaw, backgroundErrorRaw, automationErrorRaw;
    private readonly PendingOptionPatch pendingRetry = new();
    private readonly LiveOptionEdits liveEdits = new();
    private readonly Dictionary<TextBox, string> suppressedResetText = new();
    private bool failedExternalConflict;
    private int failedRows; // One bit per instance; independent of transient input messages.
    private bool displayPending => displayErrorRaw != null || liveEdits.HasDisplay;
    private bool backgroundPending => backgroundErrorRaw != null || liveEdits.HasBackground;
    private bool automationPending => automationErrorRaw != null || liveEdits.HasAutomation;
    private bool editingOptions => displayPending || backgroundPending || automationPending;

    private static RetryTarget ToRetryTarget(OptionGroup group) => group switch
    {
        OptionGroup.Display => RetryTarget.Display,
        OptionGroup.Background => RetryTarget.Background,
        _ => RetryTarget.Automation
    };

    private static OptionGroup ToOptionGroup(RetryTarget target) => target switch
    {
        RetryTarget.Display => OptionGroup.Display,
        RetryTarget.Background => OptionGroup.Background,
        _ => OptionGroup.Automation
    };

    private static bool IsExternalConflict(AppConfig target, string error)
    {
        return target.WriteBlocked ||
            target.LastSaveOutcome == AppConfig.SaveOutcome.DisplacedConflictRestored ||
            target.LastSaveOutcome == AppConfig.SaveOutcome.DisplacedConflictUnrestored ||
            target.LastSaveOutcome == AppConfig.SaveOutcome.VerificationPending ||
            (error != null && (error.Contains("外部更改") || error.Contains("已变化，未覆盖") || error.Contains("并发冲突") || error.Contains("结果待核实")));
    }

    private void InitOptions()
    {
        // Defer DisplayManager.Monitors() until PageDisplay is visited so startup skips display enumeration.
        ResetOptions(OptionGroup.Display);
        ResetOptions(OptionGroup.Background);
        ResetOptions(OptionGroup.Automation);
        foreach(var field in new[]{PixelsX,PixelsY,Hz,BackgroundValue})
        {
            var group=field==BackgroundValue?OptionGroup.Background:OptionGroup.Display;
            field.TextChanged+=(_,_)=>{
                if(suppressedResetText.TryGetValue(field,out string expected))
                {
                    suppressedResetText.Remove(field);
                    if(field.Text==expected)return;
                }
                if(!ready||fillingOptions||closing)return;
                if(field==PixelsX)liveEdits.EditWidth(field.Text);
                else if(field==PixelsY)liveEdits.EditHeight(field.Text);
                else if(field==Hz)liveEdits.EditRefresh(field.Text);
                else liveEdits.EditBackgroundFps(field.Text);
                // Validate the complete mode only at commit, never on each keystroke.
            };
            field.KeyDown+=(_,e)=>{
                if(e.Key!=VirtualKey.Enter)return;
                e.Handled=true;
                SavePage(group);
            };
            field.LostFocus+=(_,_)=>{
                if(group==OptionGroup.Display?displayPending:backgroundPending)SavePage(group);
            };
        }
        foreach(var box in new[]{Custom,Desktop,Lower,AutoClose,FpsAgent})
            box.Click+=(_,_)=>{
                if(!ready||closing||closed||fillingOptions)return;
                if(box==Custom)liveEdits.EditCustomMode(box.IsChecked==true);
                else if(box==Desktop)liveEdits.EditChangeDesktop(box.IsChecked==true);
                else if(box==Lower)liveEdits.EditReduceBackground(box.IsChecked==true);
                else if(box==FpsAgent)liveEdits.EditFpsAgent(box.IsChecked==true);
                else if(box==AutoClose)liveEdits.EditAutoClose(box.IsChecked==true);
                SavePage(box==Lower?OptionGroup.Background:(box==Custom||box==Desktop?OptionGroup.Display:OptionGroup.Automation));
            };
        foreach(var list in new[]{Mode,Screen,Priority})
            list.SelectionChanged+=(_,_)=>{
                if(!ready||closing||closed||fillingOptions)return;
                if(list==Mode)liveEdits.EditWindowMode(list.SelectedIndex);
                else if(list==Screen)liveEdits.EditMonitorId(list.SelectedIndex>=0&&monitors!=null&&list.SelectedIndex<monitors.Count?monitors[list.SelectedIndex].Id:null);
                else liveEdits.EditPriority(list.SelectedIndex-1);
                SavePage(list==Priority?OptionGroup.Automation:OptionGroup.Display);
            };
    }

    private void RefreshMonitors()
    {
        string preferredId = Screen.SelectedIndex >= 0 && monitors != null && Screen.SelectedIndex < monitors.Count
            ? monitors[Screen.SelectedIndex].Id
            : config.MonitorId;
        monitors = DisplayManager.Monitors() ?? new List<MonitorTarget>();
        RefreshMonitorLabels(preferredId);
    }

    private void RefreshMonitorLabels(string preferredId = null)
    {
        if (monitors == null) return;
        string targetId = preferredId ?? (Screen.SelectedIndex >= 0 && Screen.SelectedIndex < monitors.Count
            ? monitors[Screen.SelectedIndex].Id
            : config.MonitorId);
        bool previous = fillingOptions;
        fillingOptions = true;
        try
        {
            int targetIdx = DisplayManager.ResolveMonitorIndex(monitors, targetId);
            bool same = Screen.Items.Count == monitors.Count;
            if (same)
            {
                for (int i = 0; i < monitors.Count; i++)
                {
                    var item = monitors[i];
                    string label = item.Screen.DeviceName + (item.Screen.Primary ? Localization.T("（主） ") : " ") + item.Current;
                    if (!string.Equals(Screen.Items[i] as string, label, StringComparison.Ordinal))
                    {
                        same = false;
                        break;
                    }
                }
            }
            if (!same)
            {
                Screen.Items.Clear();
                foreach (var item in monitors)
                    Screen.Items.Add(item.Screen.DeviceName + (item.Screen.Primary ? Localization.T("（主） ") : " ") + item.Current);
            }
            if (Screen.SelectedIndex != targetIdx)
                Screen.SelectedIndex = targetIdx;
            UpdateOptionControls();
        }
        finally { fillingOptions = previous; }
    }

    private void ResetOptions(OptionGroup group)
    {
        fillingOptions=true;
        try
        {
            if(group==OptionGroup.Display)
            {
                Screen.SelectedIndex=monitors==null?-1:monitors.FindIndex(m=>config.MonitorId==""?m.Screen.Primary:m.Id==config.MonitorId);
                Mode.SelectedIndex=(int)config.WindowMode;
                Custom.IsChecked=config.CustomMode;
                Desktop.IsChecked=config.ChangeDesktop;
                SetResetText(PixelsX,config.Width.ToString());
                SetResetText(PixelsY,config.Height.ToString());
                SetResetText(Hz,config.Refresh.ToString());
            }
            else if(group==OptionGroup.Background)
            {
                Lower.IsChecked=config.ReduceBackground;
                SetResetText(BackgroundValue,config.BackgroundFps.ToString());
            }
            else
            {
                AppConfig queued=null;
                if(pendingRetry.HasAutomation)
                    pendingRetry.TryBuildCandidate(RetryTarget.Automation,config,out queued,out _);
                using(queued)
                {
                    var shown=queued??config;
                    Priority.SelectedIndex=shown.Priority+1;
                    AutoClose.IsChecked=shown.AutoClose;
                    FpsAgent.IsChecked=shown.FpsAgent;
                }
            }
            UpdateOptionControls();
            liveEdits.ClearGroup(ToRetryTarget(group));
            OptionError(group,null);
        }
        finally { fillingOptions=false; }
    }

    private void SetResetText(TextBox field, string value)
    {
        // WinUI 3 TextBox may deliver TextChanged asynchronously after fillingOptions clears.
        if (field.Text != value)
        {
            if (ready) suppressedResetText[field] = value;
            else suppressedResetText.Remove(field);
            field.Text = value;
        }
        else
        {
            suppressedResetText.Remove(field);
        }
    }

    private void UpdateOptionControls()
    {
        bool custom=Custom.IsChecked==true;
        PixelsX.IsEnabled=PixelsY.IsEnabled=Hz.IsEnabled=Desktop.IsEnabled=custom;
        Native.IsEnabled=custom&&Screen.SelectedIndex>=0;
        BackgroundValue.IsEnabled=Lower.IsChecked==true;
    }

    private void OptionError(OptionGroup group,string error)
    {
        if(group==OptionGroup.Display)displayErrorRaw=error;
        else if(group==OptionGroup.Background)backgroundErrorRaw=error;
        else automationErrorRaw=error;
        var label=group==OptionGroup.Display?DisplayError:(group==OptionGroup.Background?BackgroundError:AutomationError);
        label.Text=error==null?"":Localization.T(error);
        label.Visibility=error==null?Visibility.Collapsed:Visibility.Visible;
    }

    private void RefreshOptionErrors()
    {
        DisplayError.Text=displayErrorRaw==null?"":Localization.T(displayErrorRaw);
        DisplayError.Visibility=displayErrorRaw==null?Visibility.Collapsed:Visibility.Visible;
        BackgroundError.Text=backgroundErrorRaw==null?"":Localization.T(backgroundErrorRaw);
        BackgroundError.Visibility=backgroundErrorRaw==null?Visibility.Collapsed:Visibility.Visible;
        AutomationError.Text=automationErrorRaw==null?"":Localization.T(automationErrorRaw);
        AutomationError.Visibility=automationErrorRaw==null?Visibility.Collapsed:Visibility.Visible;
    }

    private string ValidateOptions(AppConfig value,OptionGroup group)
    {
        if(group==OptionGroup.Background)
        {
            int limit=config.BackgroundFps;
            if(Lower.IsChecked==true && !UiContract.Integer(BackgroundValue.Text,1,1000,out limit))
                return "后台帧率请输入 1–1000 的整数。";
            value.BackgroundFps=limit;
            value.ReduceBackground=Lower.IsChecked==true;
            return null;
        }
        if(group==OptionGroup.Automation)
        {
            if(Priority.SelectedIndex is <0 or >2)return "设置超出允许范围。";
            value.Priority=Priority.SelectedIndex-1;
            value.AutoClose=AutoClose.IsChecked==true;
            value.FpsAgent=FpsAgent.IsChecked==true;
            return null;
        }
        int w=config.Width,h=config.Height,rate=config.Refresh;
        bool custom=Custom.IsChecked==true;
        if(custom && (!UiContract.Integer(PixelsX.Text,640,32768,out w)||
           !UiContract.Integer(PixelsY.Text,480,32768,out h)||
           !UiContract.Integer(Hz.Text,2,2000,out rate)))
            return "请填写整数。宽 640–32768，高 480–32768，Hz 2–2000。";
        return SessionCommands.ApplyOptions(value,Screen.SelectedIndex<0||monitors==null||Screen.SelectedIndex>=monitors.Count?null:monitors[Screen.SelectedIndex].Id,
            Mode.SelectedIndex,custom,w,h,rate,Desktop.IsChecked==true,value.Priority,
            value.AutoClose,value.ReduceBackground,value.BackgroundFps);
    }

    private void SavePage(OptionGroup group)
    {
        if(!ready||closing||closed||fillingOptions)return;
        UpdateOptionControls();
        using var draft=config.Snapshot();
        string error=ValidateOptions(draft,group);
        OptionError(group,error);
        if(error!=null)return;
        bool includeCustomDims = group == OptionGroup.Display && Custom.IsChecked == true;
        bool includeBgFps = group == OptionGroup.Background && Lower.IsChecked == true;
        RetryTarget target = ToRetryTarget(group);
        // Do not write on Enter + blur, reselecting a value, or editing another page.
        if(draft.MonitorId!=config.MonitorId||draft.WindowMode!=config.WindowMode||
           draft.Width!=config.Width||draft.Height!=config.Height||draft.Refresh!=config.Refresh||
           draft.CustomMode!=config.CustomMode||draft.ChangeDesktop!=config.ChangeDesktop||
           draft.Priority!=config.Priority||draft.ReduceBackground!=config.ReduceBackground||
           draft.AutoClose!=config.AutoClose||draft.BackgroundFps!=config.BackgroundFps||
           draft.FpsAgent!=config.FpsAgent)
        {
            using var before=config.Snapshot();
            Trace("options-request");
            if(!config.SaveOptions(draft,out error))
            {
                if(group==OptionGroup.Display) pendingRetry.RecordDisplay(config,draft);
                else if(group==OptionGroup.Background) pendingRetry.RecordBackground(config,draft);
                else
                {
                    pendingRetry.ClearMatchingLiveFields(target,liveEdits,draft,config);
                    pendingRetry.RecordAutomation(config,draft);
                }
                if(IsExternalConflict(config,error))
                {
                    failedExternalConflict=true;
                }
                ResetOptions(group);
                OptionFailure(error);
                return;
            }
            Trace("options-saved");
            pendingRetry.ClearGroupChanges(target,before,config);
            pendingRetry.ClearMatchingLiveFields(target,liveEdits,draft,config,includeCustomDims,includeBgFps);
            liveEdits.ClearGroup(target);
            if(group==OptionGroup.Display)commands.Reset(false);
            OptionsSaved(RetryTarget.None);
            if(config.LastSaveOutcome==AppConfig.SaveOutcome.CommittedCleanupFailed && !string.IsNullOrEmpty(config.LastCleanupWarning))
                Status(config.LastCleanupWarning,false,true);
        }
        else
        {
            bool cleared=pendingRetry.ClearMatchingLiveFields(target,liveEdits,draft,config,includeCustomDims,includeBgFps);
            liveEdits.ClearGroup(target);
            if(cleared) OptionsSaved(RetryTarget.None);
        }
        // Disabled numeric inputs cannot strand an invalid draft.
        if(group==OptionGroup.Display && Custom.IsChecked!=true)ResetOptions(OptionGroup.Display);
        else if(group==OptionGroup.Background && Lower.IsChecked!=true)ResetOptions(OptionGroup.Background);
    }

    private void OptionFailure(string error)
    {
        if(!dirty) save.Stop();
        conflict=true;
        failure=error;
        Draft.Visibility=(dirty||pendingRetry.HasAny)?Visibility.Visible:Visibility.Collapsed;
        Status(error,false,true);
    }

    private void OptionsSaved(RetryTarget resolved)
    {
        if(resolved!=RetryTarget.None) pendingRetry.Clear(resolved);
        if(!dirty) save.Stop();
        if(UiContract.CanResolveSave(failedExternalConflict,config.WriteBlocked,pendingRetry.HasAny,
            dirty || multiRows.Exists(row=>row.Dirty),failedRows,commands.PendingApply))
        {
            if(conflict){Draft.Visibility=Visibility.Collapsed;Notice.IsOpen=false;noticeShowingConflict=false;}
            conflict=false;
            failure=null;
        }
        else if(conflict)
        {
            Draft.Visibility=(dirty||pendingRetry.HasAny)?Visibility.Visible:Visibility.Collapsed;
            ShowConflictNotice();
        }
        Render();
    }

    private void UseCurrent(object sender,RoutedEventArgs e)
    {
        if(Screen.SelectedIndex<0||monitors==null||Screen.SelectedIndex>=monitors.Count)return;
        var monitor=DisplayManager.Find(monitors[Screen.SelectedIndex].Id);
        if(monitor==null){RefreshMonitors();OptionError(OptionGroup.Display,"显示器已断开，请重新打开设置并选择。");return;}
        var m=monitor.Current;
        PixelsX.Text=m.Width.ToString(); PixelsY.Text=m.Height.ToString(); Hz.Text=m.Hz.ToString();
        SavePage(OptionGroup.Display);
    }
}
