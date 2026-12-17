using System;
using System.Collections.Generic;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace PetitPlanetFpsUnlocker;

public sealed partial class StandardWindow
{
    private List<MonitorTarget> monitors;
    private bool editingOptions;
    private void InitOptions()
    {
        monitors=DisplayManager.Monitors();
        foreach(var item in monitors)Screen.Items.Add(item.Screen.DeviceName+(item.Screen.Primary?"（主） ":" ")+item.Current);
        ResetOptions();
        foreach(var box in new[]{PixelsX,PixelsY,Hz,BackgroundValue})box.TextChanged+=(_,_)=>Check();
        foreach(var box in new[]{Custom,Desktop,Lower,AutoClose})box.Click+=(_,_)=>Check();
        foreach(var list in new[]{Mode,Screen,Priority})list.SelectionChanged+=(_,_)=>Check();
    }

    private void ResetOptions()
    {
        Screen.SelectedIndex=monitors.FindIndex(m=>config.MonitorId==""?m.Screen.Primary:m.Id==config.MonitorId);
        Mode.SelectedIndex=(int)config.WindowMode;
        Priority.SelectedIndex=config.Priority+1;
        Custom.IsChecked=config.CustomMode;
        Desktop.IsChecked=config.ChangeDesktop;
        Lower.IsChecked=config.ReduceBackground;
        AutoClose.IsChecked=config.AutoClose;
        PixelsX.Text=config.Width.ToString();
        PixelsY.Text=config.Height.ToString();
        Hz.Text=config.Refresh.ToString();
        BackgroundValue.Text=config.BackgroundFps.ToString();
        Check();
        editingOptions=false;
    }
    private void Cancel(object sender,RoutedEventArgs e)=>ResetOptions();
    private void ExportDraft(object sender,RoutedEventArgs e)
    {
        var draft=config.Snapshot();
        string error=ValidateOptions(draft);
        if(error==null)draft.PreserveDraft(out error);
        Feedback.Text=error;
        Feedback.Visibility=Visibility.Visible;
    }
    private void Confirm(object sender,RoutedEventArgs e)
    {
        if(closing||commands.Busy||!ValidInput())return;
        var draft=config.Snapshot();
        string error=ValidateOptions(draft);
        if(error==null)
        {
            save.Stop();
            draft.LaunchArgs=args.Text.Trim();
            if(config.SaveOptions(draft,out error))
            {
                config.LaunchArgs=draft.LaunchArgs;
                conflict=dirty=editingOptions=false;
                Draft.Visibility=Feedback.Visibility=Visibility.Collapsed;
                commands.Reset(false);
                Status("设置已保存，下次启动或接管时应用。",false,true);
                Render();
                return;
            }
            conflict=true; failure=error;
            Draft.Visibility=Visibility.Visible;
            Status(error,true,false);
            Render();
        }
        Feedback.Text=error;
        Feedback.Visibility=Visibility.Visible;
    }
    private void UseCurrent(object sender,RoutedEventArgs e)
    {
        if(Screen.SelectedIndex<0)return;
        var m=monitors[Screen.SelectedIndex].Current;
        PixelsX.Text=m.Width.ToString(); PixelsY.Text=m.Height.ToString(); Hz.Text=m.Hz.ToString();
    }
    private void Check()
    {
        editingOptions=true;
        bool custom=Custom.IsChecked==true;
        PixelsX.IsEnabled=PixelsY.IsEnabled=Hz.IsEnabled=Desktop.IsEnabled=custom;
        Native.IsEnabled=custom&&Screen.SelectedIndex>=0;
        BackgroundValue.IsEnabled=Lower.IsChecked==true;
        string error=ValidateOptions(config.Snapshot());
        Apply.IsEnabled=error==null;
        Feedback.Text=error??"";
        Feedback.Visibility=error==null?Visibility.Collapsed:Visibility.Visible;
    }
    private string ValidateOptions(AppConfig value)
    {
        if(!UiContract.Integer(PixelsX.Text,640,32768,out int w)||
           !UiContract.Integer(PixelsY.Text,480,32768,out int h)||
           !UiContract.Integer(Hz.Text,2,2000,out int rate)||
           !UiContract.Integer(BackgroundValue.Text,1,1000,out int limit))
            return "请填写整数。宽 640–32768，高 480–32768，Hz 2–2000，后台帧率 1–1000。";
        return SessionCommands.ApplyOptions(value,Screen.SelectedIndex<0?null:monitors[Screen.SelectedIndex].Id,
            Mode.SelectedIndex,Custom.IsChecked==true,w,h,rate,Desktop.IsChecked==true,Priority.SelectedIndex-1,
            AutoClose.IsChecked==true,Lower.IsChecked==true,limit);
    }
}
