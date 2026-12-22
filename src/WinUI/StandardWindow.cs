using System;
using System.Linq;
using System.IO;
using System.Threading.Tasks;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Media;
using Windows.Foundation;

namespace PetitPlanetFpsUnlocker;

public sealed partial class PresetPanel : Panel
{
    public PresetPanel() => PreviewKeyDown += MoveFocus;
    private static readonly Windows.System.VirtualKey[] Modifiers = {
        Windows.System.VirtualKey.Control, Windows.System.VirtualKey.Shift,
        Windows.System.VirtualKey.Menu, Windows.System.VirtualKey.LeftWindows,
        Windows.System.VirtualKey.RightWindows
    };
    private void MoveFocus(object sender, Microsoft.UI.Xaml.Input.KeyRoutedEventArgs e)
    {
        if(e.Handled)return;
        foreach(var modifier in Modifiers)
            if((Microsoft.UI.Input.InputKeyboardSource.GetKeyStateForCurrentThread(modifier)&Windows.UI.Core.CoreVirtualKeyStates.Down)!=0)return;
        int count=Count;
        for(int i=0;i<Children.Count;i++)
        {
            if(Children[i] is not ToggleButton b||b.FocusState==FocusState.Unfocused)continue;
            int next=i;
            switch(e.Key)
            {
                case Windows.System.VirtualKey.Left: if(i%count!=0)next--;break;
                case Windows.System.VirtualKey.Right: if(i%count!=count-1)next++;break;
                case Windows.System.VirtualKey.Up: next-=count;break;
                case Windows.System.VirtualKey.Down: next+=count;break;
                default:return;
            }
            e.Handled=true;
            if(next!=i&&next>=0&&next<Children.Count)((Control)Children[next]).Focus(FocusState.Keyboard);
            return;
        }
    }
    private const int Gap = 6;
    private static int Count => SessionCommands.Presets.Length;
    protected override Size MeasureOverride(Size size)
    {
        double width=double.IsFinite(size.Width)?size.Width:400;
        double cell=Math.Max(0,(width+Gap)/Count-Gap);
        foreach(var child in Children) child.Measure(new Size(cell,double.PositiveInfinity));
        return new Size(width,Children.Count==0?0:Children.Max(x=>x.DesiredSize.Height));
    }
    protected override Size ArrangeOverride(Size size)
    {
        double cell=(size.Width+Gap)/Count;
        for(int i=0;i<Children.Count;i++)
            Children[i].Arrange(new Rect(i*cell,0,Math.Max(0,cell-Gap),size.Height));
        return size;
    }
}

public sealed partial class StandardWindow : Window
{
    internal static nint CurrentHandle { get; private set; }
    private readonly AppConfig config;
    private readonly FpsUnlockerEngine engine = new();
    private readonly SessionCommands commands;
    private bool trayWarningActive;
    private Win32TrayHost tray;
    private Win32TrayItem trayStatus;
    private Win32TrayItem trayLaunch;
    private Win32TrayItem trayQuick;
    private Win32TrayItem trayExit;
    private readonly DispatcherTimer poll = new() { Interval=TimeSpan.FromSeconds(1) };
    private readonly DispatcherTimer save = new() { Interval=TimeSpan.FromMilliseconds(450) };
    private readonly UiContract.VisibilityTracker visibilityTracker = new();
    private readonly Microsoft.UI.Dispatching.DispatcherQueue queue;
    private bool ready, closed, closing, updating, dirty, conflict, pathReady, polling, quitPending, inQuit;
    private int modalDepth;
    private bool modal => modalDepth > 0;
    private int scanId;
    private bool paused;
    private UiContract.Tick PendingTick => UiContract.NextTick(DemoP201?demo:engine.State,config.AutoAttach,paused,
        modal||conflict||commands.Busy);
    private void Trace(string step)=>UiContract.Trace(step,config.TargetFps,fps.Text);
    private string failure, lastMessage, lastRawMessage;
    private string activeRecoveryWarning;
    private long activeRecoveryGeneration;
    private string activePriorityWarning;
    private long activePriorityGeneration;
    private Func<string> lastStatusProvider;
    private bool lastNoticeError, lastNoticeWarn;
    private EngineState demo;
    private WindowVisibility demoVisibility = WindowVisibility.Visible;
    private int demoRenderCount;
    private bool Demo => AppLifetime.Offline;
    private bool DemoP201 => Demo && Environment.GetEnvironmentVariable("PP_UI_P201_TEST")=="1";

    internal StandardWindow()
    {
        queue=DispatcherQueue;
        config=AppConfig.LoadInteractive(m=>Win32Desktop.ShowMessage(0,Localization.T(m),Localization.T("配置冲突"),Win32MessageButtons.YesNo,
            Win32MessageIcon.Warning,Win32MessageDefault.Button2)==Win32DialogResult.Yes,out var warning);
        Localization.Use(config);
        InitializeComponent();
        Title=ProductInfo.Title;
        Version.Text=ProductInfo.Title+"   ·   MIT License";
        InitChrome();
        engine.Options=config;
        engine.TargetFps=config.TargetFps;
        commands=new SessionCommands(config,engine) {
            Closed=()=>closed, Active=()=>!modal&&!closing&&!conflict, PathText=()=>path.Text, Arguments=()=>args.Text,
            Status=Status, Refresh=_=>Render(), Changed=Render, Pause=()=>{paused=true;Render();}, Installed=Install,
            Commit=Commit, Save=SaveNow, Hide=()=>HideToTray(false), Restore=Restore, Confirm=Prompt,
            CanSubmit=()=>ValidInput()&&!conflict, Notify=(t,m)=>{
                SetModal(true);
                try{Win32Desktop.ShowMessage(windowHandle,Localization.T(m),Localization.T(t));}
                finally{SetModal(false);}
            }
        };
        path.Text=config.GamePath??"";
        args.Text=config.LaunchArgs??"";
        Auto.IsOn=config.AutoAttach;
        Minimize.IsChecked=config.MinimizeOnLaunch;
        ToTray.IsChecked=config.MinimizeToTrayOnClose;
        path.TextChanged+=(_,_)=>{
            commands.Cancel(); scanId++; pathReady=false;
            EngineInfo.Text="尚未读取引擎信息。"; Render();
        };
        path.LostFocus+=(_,_)=>ReadInfo();
        args.LostFocus+=(_,_)=>{if(config.LaunchArgs!=args.Text.Trim())SaveNow();};
        if(Demo && int.TryParse(Environment.GetEnvironmentVariable("PP_TEST_SAVE_DELAY_MS"), out int delayMs) && delayMs is >= 450 and <= 10000)
            save.Interval=TimeSpan.FromMilliseconds(delayMs);
        save.Tick+=(_,_)=>SaveNow();
        poll.Tick+=async (_,_)=>{
            if(polling||closed||closing||(Demo&&!DemoP201))return;
            polling=true;
            try
            {
                switch(PendingTick)
                {
                    case UiContract.Tick.TrackExit: engine.CheckTrackedProcessExited(); break;
                    case UiContract.Tick.Visibility:
                        var snap=Snapshot();
                        bool visChanged=visibilityTracker.Observe(snap.Running,snap.EffectiveBackgroundLimit,snap.VisibilityState);
                        if(DemoP201)Trace($"p201-tick-{snap.VisibilityState}-{visChanged}-{demoRenderCount}");
                        if(visChanged){if(DemoP201)Trace("p201-render");Render();}
                        break;
                    case UiContract.Tick.Discover: await Discover(false); break;
                }
            }
            finally{polling=false;}
        };
        engine.StateChanged+=_=>Post(Render);
        engine.StatusReported+=(text,severity)=>{
            long generation=engine.SessionGeneration;
            Post(()=>{
                if(generation!=engine.SessionGeneration)return;
                if(severity==FpsUnlockerEngine.StatusSeverity.Warning)
                {
                    if(engine.LastRecoveryFailure!=null && engine.LastRecoverySessionId==generation && text==engine.LastRecoveryFailure)
                    {
                        activeRecoveryWarning=text;
                        activeRecoveryGeneration=generation;
                        string combined=engine.State==EngineState.UserStopped
                            ? "已停止管理，游戏将继续运行。\n"+text
                            : text;
                        Status(combined,false,true);
                        return;
                    }
                    if(engine.LastPriorityWarning!=null && engine.LastPrioritySessionId==generation && text==engine.LastPriorityWarning)
                    {
                        activePriorityWarning=text;
                        activePriorityGeneration=generation;
                        Status(text,false,true);
                        return;
                    }
                    Status(text,false,true);
                    return;
                }
                if(engine.State==EngineState.UserStopped)return;
                bool isError=severity==FpsUnlockerEngine.StatusSeverity.Error;
                if(isError && text!=null && (text.StartsWith("显示设置未应用：",StringComparison.Ordinal) ||
                    text.StartsWith("窗口调整失败：",StringComparison.Ordinal) || text=="未找到可管理的游戏窗口。"))
                {
                    string rawText=text;
                    StatusDynamic(()=>Localization.T("显示设置未完全应用。已保留配置，下次启动或接管时重试。")+"\n"+Localization.T(rawText),false,true);
                    return;
                }
                if(isError || engine.State!=EngineState.MonitoringError)Status(text,isError,false);
            });
        };
        engine.GameExited+=()=>Post(()=>{if(engine.State==EngineState.GameExited&&engine.CloseAfterExit)
            {
                if(modal)quitPending=true;
                else Quit();
            }});
        sessionProc=SessionMessage;
        windowHandle=WinRT.Interop.WindowNative.GetWindowHandle(this);
        CurrentHandle=windowHandle;
        if(!SetWindowSubclass(windowHandle,sessionProc,1,0))
            throw new InvalidOperationException("无法注册系统会话通知。");
        AppWindow.Closing+=(_,e)=>{
            if(closed||ending)return;
            e.Cancel=true;
            if(closing||modal)return;
            if(config.MinimizeToTrayOnClose)HideToTray(true);
            else Quit();
        };
        Closed+=(_,_)=>{
            UnbindSidebar();
            RemoveWindowSubclass(windowHandle,sessionProc,1);
            Shell.ActualThemeChanged-=CaptionColors;
            Shell.Loaded-=CaptionColors;
            AppLifetime.Unlisten();
            logs?.SetActive(false);
            tray?.Dispose();
            if(CurrentHandle==windowHandle)CurrentHandle=0;
            poll.Stop();save.Stop();
        };
        InitTray();
        AppLifetime.Listen(()=>Post(Restore));
        Target(config.TargetFps);
        EngineInfo.Text="尚未读取引擎信息。";
        InitOptions();
        Pages.Children.Clear();
        Nav.DisplayModeChanged+=(_,_)=>{AdaptHeader();UpdateSidebarLabel();};
        Nav.PaneOpened+=(_,_)=>UpdateSidebarLabel();
        Nav.PaneClosed+=(_,_)=>UpdateSidebarLabel();
        Nav.Loaded+=(_,_)=>{
            UpdateSidebarLabel();
            AdaptHeader();
            if(Nav.DisplayMode==NavigationViewDisplayMode.Expanded)Nav.IsPaneOpen=true;
        };
        Nav.SelectionChanged+=Navigate;
        Nav.SelectedItem=NavHome;
        AppWindow.Changed+=(_,e)=>{if(!closed&&(e.DidVisibilityChange||e.DidPresenterChange))RefreshLogs();};
        InitLanguage();
        InitHud();
        ready=true;
        if(Demo)SetFixture();
        if(Demo)Shell.KeyDown+=(_,e)=>{
            if(e.Key==Windows.System.VirtualKey.F8)
                Shell.RequestedTheme=Shell.RequestedTheme==ElementTheme.Default?
                    (Shell.ActualTheme==ElementTheme.Light?ElementTheme.Dark:ElementTheme.Light):ElementTheme.Default;
        };
        fps.GotFocus+=(_,_)=>Trace("focus");
        Choices.Loaded+=(_,_)=>Trace("loaded");
        Render();
        if(warning!=null)Status(warning,false,true);
        Shell.Loaded+=Startup;
        SizeWindow();
    }

    private static string BoundsFile => Path.Combine(Path.GetDirectoryName(AppLifetime.ConfigPath), "winui.bounds");

    private void SaveBounds()
    {
        if(AppWindow.Presenter is not OverlappedPresenter { State: OverlappedPresenterState.Restored })return;
        try
        {
            var p=AppWindow.Position;
            var s=AppWindow.Size;
            string path=BoundsFile;
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            string temp=path+"."+Guid.NewGuid().ToString("N");
            File.WriteAllText(temp,FormattableString.Invariant($"1,{p.X},{p.Y},{s.Width},{s.Height}"));
            File.Move(temp,path,true);
        }
        catch(Exception ex){DiagLogger.LogException("Window","SaveBounds",ex);}
    }

    private static Windows.Graphics.RectInt32? ReadBounds()
    {
        try
        {
            var file=new FileInfo(BoundsFile);
            if(!file.Exists||file.Length>128)return null;
            var parts=File.ReadAllText(file.FullName).Split(',');
            if(parts.Length==5 && parts[0]=="1" &&
                int.TryParse(parts[1],out int x) && Math.Abs((long)x)<=1000000 &&
                int.TryParse(parts[2],out int y) && Math.Abs((long)y)<=1000000 &&
                int.TryParse(parts[3],out int w) && w is >=650 and <=65535 &&
                int.TryParse(parts[4],out int h) && h is >=450 and <=65535)
                return new Windows.Graphics.RectInt32(x,y,w,h);
        }
        catch(Exception ex){DiagLogger.LogException("Window","ReadBounds",ex);}
        return null;
    }

    private void SizeWindow()
    {
        var saved=ReadBounds();
        var display=saved.HasValue ? DisplayArea.GetFromRect(saved.Value,DisplayAreaFallback.None) : null;
        var area=(display??DisplayArea.GetFromWindowId(AppWindow.Id,DisplayAreaFallback.Primary)).WorkArea;
        double scale=GetDpiForWindow(WinRT.Interop.WindowNative.GetWindowHandle(this))/96.0;
        if(AppWindow.Presenter is OverlappedPresenter p)
        {
            p.PreferredMinimumWidth=Math.Min(area.Width,(int)(650*scale));
            p.PreferredMinimumHeight=Math.Min(area.Height,(int)(450*scale));
        }
        int w=Math.Min(area.Width,(int)(900*scale)), h=Math.Min(area.Height,(int)(720*scale));
        if(display!=null && saved is { } rect)
        {
            w=Math.Min(area.Width,Math.Max((int)(650*scale),rect.Width));
            h=Math.Min(area.Height,Math.Max((int)(450*scale),rect.Height));
            AppWindow.MoveAndResize(new Windows.Graphics.RectInt32(
                Math.Clamp(rect.X,area.X,area.X+area.Width-w),
                Math.Clamp(rect.Y,area.Y,area.Y+area.Height-h),w,h));
        }
        else AppWindow.MoveAndResize(new Windows.Graphics.RectInt32(area.X+(area.Width-w)/2,area.Y+(area.Height-h)/2,w,h));
    }
    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern uint GetDpiForWindow(IntPtr hwnd);

    private async void Startup(object sender,RoutedEventArgs e)
    {
        Shell.Loaded-=Startup;
        if(Demo||closed)return;
        var recovery=new DisplayManager().Recover();
        if(recovery!=null)
        {
            SetModal(true);
            try{Win32Desktop.ShowMessage(windowHandle,Localization.T(DiagLogger.RedactSensitivePaths(recovery)),Localization.T("显示配置恢复"));}
            finally{SetModal(false);}
        }
        ReadInfo();
        await commands.ScanAsync(true);
        if(!closed&&!closing){Render();if(!conflict&&!paused)await Discover(true);}
    }

    private void InitChrome()
    {
        try
        {
            var icon=Path.Combine(AppContext.BaseDirectory,"Assets","Farm.ico");
            AppWindow.SetIcon(icon);
            if(!AppWindowTitleBar.IsCustomizationSupported())return;
            if(Microsoft.UI.Composition.SystemBackdrops.MicaController.IsSupported())
            {
                SystemBackdrop=new MicaBackdrop { Kind=Microsoft.UI.Composition.SystemBackdrops.MicaKind.Base };
                Shell.Background=null;
            }
            ExtendsContentIntoTitleBar=true;
            Bar.Visibility=Visibility.Visible;
            Bar.Title=Title;
            SetTitleBar(Bar);
            Shell.Loaded+=CaptionColors;
            Shell.ActualThemeChanged+=CaptionColors;
        }
        catch(Exception ex)
        {
            DiagLogger.LogException("UI","Chrome",ex);
            Bar.Visibility=Visibility.Collapsed;
            ExtendsContentIntoTitleBar=false;
            SystemBackdrop=null;
            Shell.Background=(Brush)Application.Current.Resources["ApplicationPageBackgroundThemeBrush"];
            if(AppWindowTitleBar.IsCustomizationSupported())AppWindow.TitleBar.ResetToDefault();
        }
    }
    private void AdaptHeader()
    {
        PageHeader.Margin=new Thickness(Nav.DisplayMode==NavigationViewDisplayMode.Minimal?58:20,10,20,0);
    }

    private void CaptionColors(object element,object args)
    {
        if(!ExtendsContentIntoTitleBar||closed)return;
        var bar=AppWindow.TitleBar;
        bool contrast;
        try { contrast=new Windows.UI.ViewManagement.AccessibilitySettings().HighContrast; }
        catch(System.Runtime.InteropServices.COMException){contrast=Win32Desktop.IsHighContrast();}
        bar.PreferredTheme=contrast?TitleBarTheme.Legacy:Shell.ActualTheme switch {
            ElementTheme.Dark=>TitleBarTheme.Dark,
            ElementTheme.Light=>TitleBarTheme.Light,
            _=>TitleBarTheme.UseDefaultAppMode
        };
        bar.ButtonBackgroundColor=bar.ButtonInactiveBackgroundColor=contrast?null:Microsoft.UI.Colors.Transparent;
        if(Demo)Trace("theme-"+bar.PreferredTheme);
    }

    private delegate nint SessionProc(nint h,uint msg,nuint wp,nint lp,nuint id,nuint data);
    private readonly SessionProc sessionProc;
    private readonly nint windowHandle;
    private bool ending;
    [System.Runtime.InteropServices.DllImport("comctl32.dll")]
    private static extern bool SetWindowSubclass(nint h,SessionProc proc,nuint id,nuint data);
    [System.Runtime.InteropServices.DllImport("comctl32.dll")]
    private static extern bool RemoveWindowSubclass(nint h,SessionProc proc,nuint id);
    [System.Runtime.InteropServices.DllImport("comctl32.dll")]
    private static extern nint DefSubclassProc(nint h,uint msg,nuint wp,nint lp);
    private nint SessionMessage(nint h,uint msg,nuint wp,nint lp,nuint id,nuint data)
    {
        if(tray!=null&&tray.HandleWindowMessage(msg,lp))return 0;
        // Desktop settings and theme changes arrive on our own window.
        if((msg==0x1a||msg==0x31a)&&!closed&&!ending)Post(()=>CaptionColors(Shell,null));
        // Offline-only test hooks to drive real tray menu items and P2-01 visibility state switches.
        if(Demo&&!closed&&!ending)
        {
            if(msg==0x8068)
            {
                int targetFps=(int)wp;
                Post(()=>{
                    if(trayQuick?.Children==null)return;
                    string label=targetFps+" FPS";
                    foreach(var item in trayQuick.Children)
                    {
                        if(item.Text==label){Trace("tray-preset-"+targetFps);item.OnClick?.Invoke();return;}
                    }
                });
                return 0;
            }
            if(msg==0x8069)
            {
                Post(()=>{Trace("tray-exit");trayExit?.OnClick?.Invoke();});
                return 0;
            }
            if(msg==0x806A&&DemoP201)
            {
                if(wp==0)Post(()=>{demoVisibility=demoVisibility==WindowVisibility.Visible?WindowVisibility.NotVisible:WindowVisibility.Visible;Trace("p201-flip-"+demoVisibility);});
                else if(wp==1)Post(()=>Trace($"p201-snap-{demoRenderCount}-{Seen.Text}"));
                return 0;
            }
        }
        if(msg==0x11)return 1; // QUERYENDSESSION is provisional. Another app may cancel.
        if(msg!=0x16)return DefSubclassProc(h,msg,wp,lp);
        if(wp==0||ending||closed)return 0;
        ending=closing=true;
        poll.Stop();
        save.Stop();
        hudPoll.Stop();
        try { hudCts?.Cancel(); } catch { }
        commands.Cancel();
        tray?.SetVisible(false);
        try
        {
            bool pendingFps=UiContract.Integer(fps.Text,1,1000,out int requested) && requested!=config.TargetFps;
            if(pendingFps||dirty||conflict||editingOptions||pendingRetry.HasAny||args.Text.Trim()!=config.LaunchArgs)
            {
                var draft=BuildDraftSnapshot(true,true,out string invalidNotes);
                if(!draft.PreserveDraft(out _))
                    DiagLogger.LogWarning("UI","Action=Save; Success=false");
                if(!string.IsNullOrEmpty(invalidNotes))
                    DiagLogger.LogWarning("UI","Action=Save");
            }
        }
        catch(Exception ex){DiagLogger.LogException("UI","SessionDraft",ex);}
        try{engine.Dispose();}
        catch(Exception ex){DiagLogger.LogException("UI","SessionStop",ex);}
        if(Demo)Trace("session-end-"+poll.IsEnabled+"-"+save.IsEnabled+"-False");
        closed=true;
        queue.TryEnqueue(Close);
        return 0;
    }
    // The native NavigationView refreshes its own tooltip when the pane changes.
    private Button sidebarToggle;
    private long sidebarNameToken, sidebarTipToken;
    private void UnbindSidebar()
    {
        if(sidebarToggle==null)return;
        sidebarToggle.UnregisterPropertyChangedCallback(AutomationProperties.NameProperty,sidebarNameToken);
        sidebarToggle.UnregisterPropertyChangedCallback(ToolTipService.ToolTipProperty,sidebarTipToken);
        sidebarToggle=null;
    }
    private void RestoreSidebarLabel(DependencyObject sender, DependencyProperty property)
    {
        if(closed || ending || sender!=sidebarToggle)return;
        string label=Localization.T("侧栏");
        if(sender.GetValue(property) as string!=label)sender.SetValue(property,label);
    }
    private void UpdateSidebarLabel()
    {
        static Button FindToggle(DependencyObject root)
        {
            if(root is Button { Name:"TogglePaneButton" } button)return button;
            int count=VisualTreeHelper.GetChildrenCount(root);
            for(int i=0;i<count;i++)
            {
                var target=FindToggle(VisualTreeHelper.GetChild(root,i));
                if(target!=null)return target;
            }
            return null;
        }
        var toggle=FindToggle(Nav);
        if(toggle==null)return;
        if(closed || ending)return;
        if(toggle!=sidebarToggle)
        {
            UnbindSidebar();
            sidebarToggle=toggle;
            sidebarNameToken=toggle.RegisterPropertyChangedCallback(AutomationProperties.NameProperty,RestoreSidebarLabel);
            sidebarTipToken=toggle.RegisterPropertyChangedCallback(ToolTipService.ToolTipProperty,RestoreSidebarLabel);
        }
        RestoreSidebarLabel(toggle,ToolTipService.ToolTipProperty);
        RestoreSidebarLabel(toggle,AutomationProperties.NameProperty);
    }

    private void EditTarget(object sender,RoutedEventArgs e)=>Nav.SelectedItem=NavRate;
    private void Repository(object sender,RoutedEventArgs e)=>UiContract.OpenRepository(m=>Status(m,true,false));
    private LogView logs;
    private void EnsureLogs()
    {
        if(logs!=null)return;
        logs=new LogView { ModalChanged=SetModal };
        PageLogs.Children.Add(logs);
        BindLazyElementLanguage(logs);
    }
    private void RefreshLogs(){logs?.SetActive(!closing&&ReferenceEquals(Nav.SelectedItem,NavLogs)&&AppWindow.IsVisible&&
        AppWindow.Presenter is not OverlappedPresenter { State: OverlappedPresenterState.Minimized });}
    private void Navigate(NavigationView sender,NavigationViewSelectionChangedEventArgs e)
    {
        if(e.SelectedItem is not NavigationViewItem item)return;
        string key=item.Tag as string;
        PageTitle.Text=item.Content.ToString();
        if(key=="Display" && ready) RefreshMonitors();
        if(key=="Logs") EnsureLogs();
        Body.Content=key switch {
            "Rate"=>PageRate, "Game"=>PageGame, "Display"=>PageDisplay,
            "Perf"=>PagePerf, "Logs"=>PageLogs, "Prefs"=>PagePrefs, _=>PageHome
        };
        Body.ChangeView(null,0,null,true);
        if(sender.DisplayMode!=NavigationViewDisplayMode.Expanded)sender.IsPaneOpen=false;
        if(ready&&item.Visibility==Visibility.Visible)item.Focus(FocusState.Programmatic);
        RefreshLogs();
        Trace(key);
    }

    private void SetFixture()
    {
        Fixture.Text="模拟界面 · 未连接游戏";
        Fixture.Visibility=Visibility.Visible;
        if(Environment.GetEnvironmentVariable("PP_UI_THEME")=="dark")Shell.RequestedTheme=ElementTheme.Dark;
        else if(Environment.GetEnvironmentVariable("PP_UI_THEME")=="light")Shell.RequestedTheme=ElementTheme.Light;
        string scene=Environment.GetEnvironmentVariable("PP_UI_SCENE");
        if(scene=="ready"||scene=="busy"||scene=="active"||scene=="error")
        {
            path.Text=@"C:\示例目录\"+(scene=="error"?string.Concat(Enumerable.Repeat("用于长路径展示的受控样例目录\\",12)):"")+"PetitPlanet.exe";
            pathReady=true;
            EngineInfo.Text="模拟引擎信息 · 未进行文件校验或签名检查。";
        }
        demo=DemoP201?EngineState.Monitoring:scene switch { "busy"=>EngineState.Initializing, "active"=>EngineState.Monitoring,
            "error"=>EngineState.MonitoringError, _=>EngineState.Idle };
        if(demo==EngineState.MonitoringError) ShowFixtureError();
    }
    private void ShowFixtureError()=>
        StatusDynamic(()=>Localization.T("访问被拒绝，已停止监控。")+string.Concat(Enumerable.Repeat(Localization.T("受控错误详情，未执行真实进程操作。"),10)),true,false);

    private SessionView Snapshot()
    {
        bool configured=!string.IsNullOrWhiteSpace(path.Text);
        if(Demo)return SessionView.Map(demo,configured,pathReady,closing,demo==EngineState.Monitoring,
            false,30,1234,DemoP201?demoVisibility:WindowVisibility.NotVisible,30,config.TargetFps);
        return SessionView.Map(engine.State,configured,pathReady,commands.Busy,engine.IsRunning,engine.CanRetryMonitoring,
            engine.EffectiveFps,engine.ActivePid,engine.Tracker?.State??WindowVisibility.Unknown,engine.SessionBackground,config.TargetFps);
    }
    private static void SetText(TextBlock block, string value)
    {
        if (block.Text != value) block.Text = value;
    }
    private static void SetContent(ContentControl control, string value)
    {
        if (control.Content as string != value) control.Content = value;
    }
    private static void SetEnabled(Control control, bool value)
    {
        if (control.IsEnabled != value) control.IsEnabled = value;
    }
    private static void SetVisibility(UIElement element, Visibility value)
    {
        if (element.Visibility != value) element.Visibility = value;
    }
    private static void SetTip(DependencyObject target, string value)
    {
        if (ToolTipService.GetToolTip(target) as string != value) ToolTipService.SetToolTip(target, value);
    }
    private static void SetForeground(TextBlock block, Brush value)
    {
        if (!ReferenceEquals(block.Foreground, value)) block.Foreground = value;
    }

    private void Render()
    {
        if(!ready||closed)return;
        if(Demo)demoRenderCount++;
        var view=Snapshot();
        visibilityTracker.Observe(view.Running,view.EffectiveBackgroundLimit,view.VisibilityState);
        string label=closing?"正在退出":commands.Stopping?"正在停止":view.Title;
        label=Localization.T(label);
        if(StateLine.Text!=label)
        {
            StateLine.Text=label;
            FrameworkElementAutomationPeer.FromElement(StateLine)?.RaiseAutomationEvent(AutomationEvents.LiveRegionChanged);
        }
        SetText(SessionState,label);
        if(Progress.IsActive!=view.Working)Progress.IsActive=view.Working;
        SetVisibility(Progress,view.Working?Visibility.Visible:Visibility.Collapsed);
        SetText(Hint,view.Running?"目标调整后，请以最新核验上限为准。":view.Failed?"本次管理已暂停。":
            view.Working?"正在处理，请稍候…":"");
        SetText(Limit,view.Limit);
        SetText(Pid,view.Pid);
        SetText(Seen,view.Visibility);
        SetText(BackgroundLimit,view.Background);
        RefreshSessionLanguage();
        SetTip(path,path.Text);
        bool valid=ValidInput()&&!closing&&!conflict;
        string launchText=view.Failed&&view.CanLaunch?"重新监控":"启动并解锁";
        SetContent(Launch,launchText);
        if(trayLaunch.SourceText!=launchText)tray.SetItemText(trayLaunch,launchText);
        bool launchEnabled=view.CanLaunch&&valid;
        SetEnabled(Launch,launchEnabled);
        if(trayLaunch.Enabled!=launchEnabled)trayLaunch.Enabled=launchEnabled;
        SetEnabled(Attach,view.CanAttach&&valid&&config.WindowMode!=WindowMode.Exclusive);
        SetVisibility(Stop,view.CanEnd||commands.Pending&&commands.Busy?Visibility.Visible:Visibility.Collapsed);
        SetContent(Stop,view.Failed?"结束管理":view.Working?"取消":"停止管理");
        SetEnabled(Stop,!commands.Stopping&&!closing);
        bool canEditPath=view.CanEdit&&!Demo;
        SetEnabled(path,canEditPath);
        SetEnabled(BrowseButton,canEditPath);
        SetEnabled(ScanButton,canEditPath);
        SetEnabled(args,view.CanEdit);
        SetText(HomeValue,config.TargetFps+" FPS");
        SetText(Footnote,conflict?"保存冲突 · 请查看诊断":view.Failed?"核验已停止，未绕过权限检查。":
            !view.CanEdit?"会话期间路径和启动参数不可改。":config.WindowMode==WindowMode.Exclusive?
            "独占全屏仅可启动，不能接管。":!valid?"请先修正输入。":dirty?"等待保存…":"");
        SetText(DisplayInfo,engine.DisplayStatus==null?"":Localization.T(DiagLogger.RedactSensitivePaths(engine.DisplayStatus)));
        RefreshHudSessionState();
        if((!Demo||DemoP201)&&!closing)
        {
            if(PendingTick==UiContract.Tick.None)poll.Stop();
            else if(!poll.IsEnabled)poll.Start();
        }
    }

    private bool ValidInput()=>UiContract.Integer(fps.Text,1,1000,out _);
    private void ExactChanged(object sender,TextChangedEventArgs e)
    {
        if(!ready||updating)return;
        bool valid=ValidInput();
        bool wasInvalid=Invalid.Visibility==Visibility.Visible;
        if(valid==wasInvalid)
        {
            SetVisibility(Invalid,valid?Visibility.Collapsed:Visibility.Visible);
            Render();
        }
    }
    private void ExactBlur(UIElement sender,Microsoft.UI.Xaml.Input.LosingFocusEventArgs e)
    {
        // The editor, step buttons and presets are one editing group. Do not
        // commit a draft on pointer down before the button click consumes it.
        var next=e.NewFocusedElement;
        if(next==fps||next==FpsUp||next==FpsDown||next is ToggleButton b&&Choices.Children.Contains(b))return;
        Trace("blur");
        Commit();
    }
    private void ExactKey(object sender,Microsoft.UI.Xaml.Input.KeyRoutedEventArgs e)
    {
        if(e.Key==Windows.System.VirtualKey.Escape)Target(config.TargetFps);
        else if(e.Key==Windows.System.VirtualKey.Enter)Commit();
        else if(e.Key==Windows.System.VirtualKey.Up)Step(1);
        else if(e.Key==Windows.System.VirtualKey.Down)Step(-1);
        else return;
        e.Handled=true;
    }
    private void Commit()
    {
        if(!ready||updating||closing)return;
        if(UiContract.Integer(fps.Text,1,1000,out int value))
        {
            if(value!=config.TargetFps||fps.Text!=value.ToString())Target(value);
        }
        else Invalid.Visibility=Visibility.Visible;
    }
    private void StepTarget(object sender,RoutedEventArgs e)=>Step(ReferenceEquals(sender,FpsUp)?1:-1);
    private void Step(int delta)
    {
        if(SessionCommands.TryStep(fps.Text,delta,out int value))Target(value);
        else
        {
            Invalid.Visibility=Visibility.Visible;
            fps.Focus(FocusState.Programmatic);
        }
    }
    private void ChooseTarget(object sender,RoutedEventArgs e)
    {
        string id=(string)((ToggleButton)sender).Tag;
        Trace("Preset"+id);
        Target(int.Parse(id));
    }
    private void Target(int value)
    {
        if(updating||closing)return;
        updating=true;
        bool changed=value!=config.TargetFps&&commands.SetTarget(value);
        fps.Text=TargetValue.Text=value.ToString();
        Invalid.Visibility=Visibility.Collapsed;
        foreach(ToggleButton b in Choices.Children)b.IsChecked=(string)b.Tag==fps.Text;
        updating=false;
        if(changed)Trace("target");
        if(ready&&(changed||dirty)){dirty=true;save.Stop();save.Start();}
        Render();
    }

    private void Status(string text,bool error,bool warn)
    {
        if(!Demo && activeRecoveryGeneration!=engine.SessionGeneration)
            activeRecoveryWarning=null;
        if(!Demo && text!=null && text.Contains("恢复未完成，已保留记录。"))
        {
            int idx=text.IndexOf("恢复未完成，已保留记录。",StringComparison.Ordinal);
            activeRecoveryWarning=text.Substring(idx);
            activeRecoveryGeneration=engine.SessionGeneration;
        }
        lastStatusProvider=null;
        lastRawMessage=text;
        ApplyStatus(Localization.T(DiagLogger.RedactSensitivePaths(text??"")),error,warn);
    }
    private void StatusDynamic(Func<string> provider,bool error,bool warn)
    {
        if(!Demo && activeRecoveryGeneration!=engine.SessionGeneration)
            activeRecoveryWarning=null;
        if(!Demo && activePriorityGeneration!=engine.SessionGeneration)
            activePriorityWarning=null;
        lastStatusProvider=provider;
        lastRawMessage=null;
        ApplyStatus(DiagLogger.RedactSensitivePaths(provider()??""),error,warn);
    }
    private void ApplyStatus(string message,bool error,bool warn)
    {
        if(!Demo && activeRecoveryGeneration!=engine.SessionGeneration)
            activeRecoveryWarning=null;
        if(!Demo && activePriorityGeneration!=engine.SessionGeneration)
            activePriorityWarning=null;
        bool hasRecovery=!Demo && !string.IsNullOrEmpty(activeRecoveryWarning) && activeRecoveryGeneration==engine.SessionGeneration;
        bool hasPriority=!Demo && !string.IsNullOrEmpty(activePriorityWarning) && activePriorityGeneration==engine.SessionGeneration;
        string display=message;
        if(hasRecovery && !error && !display.Contains(Localization.T("恢复未完成，已保留记录。")))
            display=display+"\n"+Localization.T(DiagLogger.RedactSensitivePaths(activeRecoveryWarning));
        if(hasPriority && !error && !warn && !display.Contains(Localization.T(activePriorityWarning)))
            display=display+"\n"+Localization.T(DiagLogger.RedactSensitivePaths(activePriorityWarning));
        bool effectiveWarn=warn || hasRecovery || hasPriority;
        lastNoticeError=error;
        lastNoticeWarn=warn;
        lastMessage=display;
        DetailText.Text=lastMessage;
        trayStatus.Text=lastMessage.Length>65?lastMessage[..64]+"…":lastMessage;
        Notice.Severity=error?InfoBarSeverity.Error:effectiveWarn?InfoBarSeverity.Warning:InfoBarSeverity.Informational;
        Notice.Title=Localization.T(error?"错误":effectiveWarn?"提示":"");
        string recPrefix=Localization.T("恢复未完成，已保留记录。");
        string noticeMsg=lastMessage.Length>48?lastMessage[..47]+"…":lastMessage;
        if(hasRecovery && !noticeMsg.Contains(recPrefix))
        {
            int nl=lastMessage.IndexOf('\n');
            string head=nl>0?lastMessage[..nl]:lastMessage;
            if(head.Length>28)head=head[..27]+"…";
            noticeMsg=head+" — "+recPrefix;
        }
        Notice.Message=noticeMsg;
        Notice.IsOpen=error||effectiveWarn;
        if(conflict && !error && !effectiveWarn)
        {
            Notice.Severity=InfoBarSeverity.Warning;
            Notice.Title=Localization.T("配置未保存");
            Notice.Message=Localization.T(failure);
            Notice.IsOpen=true;
        }
        if(!Notice.IsOpen&&lastMessage.Length>0)ToolTipService.SetToolTip(StateLine,trayStatus.Text);
        Render();
        if(!error&&!effectiveWarn&&lastMessage.Length>0&&!commands.Busy)
            Hint.Text=lastMessage.Length>24?lastMessage[..23]+"…":lastMessage;
    }
    private void RefreshStatusLanguage()
    {
        if(lastStatusProvider!=null)StatusDynamic(lastStatusProvider,lastNoticeError,lastNoticeWarn);
        else if(lastRawMessage!=null)Status(lastRawMessage,lastNoticeError,lastNoticeWarn);
    }
    private void ShowDetails(object sender,RoutedEventArgs e)
    {
        Nav.SelectedItem=NavLogs;
        Details.IsExpanded=true;
        // Measure expanded content before choosing the scroll offset. Scrolling the
        // header alone can leave the actual error below the fold on the first click.
        queue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low,()=>{
            if(closed||closing||!Details.IsExpanded)return;
            Body.UpdateLayout();
            double top=Details.TransformToVisual(Body).TransformPoint(new Point()).Y;
            Body.ChangeView(null,Math.Max(0,Math.Min(Body.ScrollableHeight,Body.VerticalOffset+top)),null,true);
        });
    }
    private void Preferences(object sender,RoutedEventArgs e)
    {
        if(!ValidInput())
        {
            Minimize.IsChecked=config.MinimizeOnLaunch;
            ToTray.IsChecked=config.MinimizeToTrayOnClose;
            return;
        }
        var previous=(config.MinimizeOnLaunch,config.MinimizeToTrayOnClose);
        var desired=(Minimize.IsChecked==true,ToTray.IsChecked==true);
        if(previous==desired)return;
        config.MinimizeOnLaunch=desired.Item1;
        config.MinimizeToTrayOnClose=desired.Item2;
        if(!config.Save(out string error))
        {
            pendingRetry.RecordPreferences(previous.Item1,previous.Item2,desired.Item1,desired.Item2);
            if(IsExternalConflict(config,error))
            {
                failedExternalConflict=true;
            }
            (config.MinimizeOnLaunch,config.MinimizeToTrayOnClose)=previous;
            Minimize.IsChecked=config.MinimizeOnLaunch;
            ToTray.IsChecked=config.MinimizeToTrayOnClose;
            OptionFailure(error);
            return;
        }
        pendingRetry.ClearPreferencesChanges(previous.Item1,previous.Item2,config.MinimizeOnLaunch,config.MinimizeToTrayOnClose);
        OptionsSaved(RetryTarget.None);
        if(config.LastSaveOutcome==AppConfig.SaveOutcome.CommittedCleanupFailed && !string.IsNullOrEmpty(config.LastCleanupWarning))
            Status(config.LastCleanupWarning,false,true);
    }
    private void AutomationChanged(object sender,RoutedEventArgs e)
    {
        if(!ready||closing||Auto.IsOn==config.AutoAttach)return;
        bool previous=config.AutoAttach;
        bool desired=Auto.IsOn;
        config.AutoAttach=desired;
        if(!config.Save(out string error))
        {
            pendingRetry.RecordAutoAttach(desired);
            if(IsExternalConflict(config,error))
            {
                failedExternalConflict=true;
            }
            config.AutoAttach=previous;
            Auto.IsOn=previous;
            OptionFailure(error);
            return;
        }
        commands.Cancel();
        commands.Reset(true);
        paused=false;
        OptionsSaved(RetryTarget.AutoAttach);
        if(config.LastSaveOutcome==AppConfig.SaveOutcome.CommittedCleanupFailed && !string.IsNullOrEmpty(config.LastCleanupWarning))
            Status(config.LastCleanupWarning,false,true);
    }
    private void Retry(object sender,RoutedEventArgs e)
    {
        if(editingOptions){Nav.SelectedItem=displayPending?NavDisplay:backgroundPending?NavRate:NavPerf;return;}
        if(failedExternalConflict || config.WriteBlocked)
        {
            string blockedMsg=!string.IsNullOrEmpty(config.WriteBlockedReason)
                ? config.WriteBlockedReason
                : "外部配置已更改，请核对副本后重新打开工具，不会自动覆盖。";
            Status(blockedMsg,false,true);
            return;
        }
        var target=pendingRetry.NextTarget;
        if(target is RetryTarget.Display or RetryTarget.Background or RetryTarget.Automation or RetryTarget.AutoAttach or RetryTarget.Preferences)
        {
            if(!RetryOneTarget(target,out string retryErr,out string cleanupWarn))
            {
                if(retryErr!=null)Status(retryErr,false,true);
                return;
            }
            if(!string.IsNullOrEmpty(cleanupWarn))Status(cleanupWarn,false,true);
            return;
        }
        if(target==RetryTarget.Draft || dirty){SaveNow();return;}
        if(conflict)Status("当前没有待重试的修改，请重新选择需要更改的选项。",false,true);
    }
    private bool RetryOneTarget(RetryTarget target,out string retryError,out string cleanupWarning)
    {
        retryError=null;
        cleanupWarning=null;
        if(target is RetryTarget.Display or RetryTarget.Background or RetryTarget.Automation)
        {
            if(!pendingRetry.TryBuildCandidate(target,config,out var candidate,out string valError))
            {
                OptionError(ToOptionGroup(target),valError);
                OptionFailure(valError);
                retryError=valError;
                return false;
            }
            Trace("options-request");
            if(!config.SaveOptions(candidate,out string error))
            {
                if(IsExternalConflict(config,error))failedExternalConflict=true;
                OptionFailure(error);
                retryError=error;
                return false;
            }
            Trace("options-saved");
            var retryGroup=ToOptionGroup(target);
            ResetOptions(retryGroup);
            if(retryGroup==OptionGroup.Display)commands.Reset(false);
            OptionsSaved(target);
            if(config.LastSaveOutcome==AppConfig.SaveOutcome.CommittedCleanupFailed && !string.IsNullOrEmpty(config.LastCleanupWarning))
                cleanupWarning=config.LastCleanupWarning;
            return true;
        }
        if(target==RetryTarget.AutoAttach)
        {
            if(!pendingRetry.TryBuildCandidate(target,config,out var candidate,out _))
            {
                retryError="设置超出允许范围。";
                return false;
            }
            bool previous=config.AutoAttach;
            config.AutoAttach=candidate.AutoAttach;
            if(!config.Save(out string error))
            {
                if(IsExternalConflict(config,error))failedExternalConflict=true;
                config.AutoAttach=previous;
                Auto.IsOn=previous;
                OptionFailure(error);
                retryError=error;
                return false;
            }
            Auto.IsOn=config.AutoAttach;
            commands.Cancel();
            commands.Reset(true);
            paused=false;
            OptionsSaved(target);
            if(config.LastSaveOutcome==AppConfig.SaveOutcome.CommittedCleanupFailed && !string.IsNullOrEmpty(config.LastCleanupWarning))
                cleanupWarning=config.LastCleanupWarning;
            return true;
        }
        if(target==RetryTarget.Preferences)
        {
            if(!pendingRetry.TryBuildCandidate(target,config,out var candidate,out _))
            {
                retryError="设置超出允许范围。";
                return false;
            }
            var previous=(config.MinimizeOnLaunch,config.MinimizeToTrayOnClose);
            config.MinimizeOnLaunch=candidate.MinimizeOnLaunch;
            config.MinimizeToTrayOnClose=candidate.MinimizeToTrayOnClose;
            if(!config.Save(out string error))
            {
                if(IsExternalConflict(config,error))failedExternalConflict=true;
                (config.MinimizeOnLaunch,config.MinimizeToTrayOnClose)=previous;
                OptionFailure(error);
                retryError=error;
                return false;
            }
            Minimize.IsChecked=config.MinimizeOnLaunch;
            ToTray.IsChecked=config.MinimizeToTrayOnClose;
            OptionsSaved(target);
            if(config.LastSaveOutcome==AppConfig.SaveOutcome.CommittedCleanupFailed && !string.IsNullOrEmpty(config.LastCleanupWarning))
                cleanupWarning=config.LastCleanupWarning;
            return true;
        }
        return false;
    }
    private void SaveNow()
    {
        save.Stop();
        dirty=true;
        config.LaunchArgs=args.Text.Trim();
        if(!ValidInput()){Render();return;}
        Trace("save-request");
        if(!config.Save(out string saveError))
        {
            failure=saveError;
            if(IsExternalConflict(config,saveError))
            {
                failedExternalConflict=true;
            }
            else
            {
                pendingRetry.RecordDraft();
            }
            conflict=true;
            Draft.Visibility=Visibility.Visible;
            Status(saveError,false,true);
            Render();
            return;
        }
        Trace("saved");
        dirty=false;
        pendingRetry.Clear(RetryTarget.Draft);
        if(!failedExternalConflict && !config.WriteBlocked && !pendingRetry.HasAny)
        {
            if(conflict){Draft.Visibility=Visibility.Collapsed;Notice.IsOpen=false;}
            conflict=false;
            failure=null;
        }
        else if(conflict)
        {
            Draft.Visibility=pendingRetry.HasAny?Visibility.Visible:Visibility.Collapsed;
            Notice.Severity=InfoBarSeverity.Warning;
            Notice.Title=Localization.T("配置未保存");
            Notice.Message=Localization.T(failure??"保存配置失败。");
            Notice.IsOpen=true;
        }
        if(config.LastSaveOutcome==AppConfig.SaveOutcome.CommittedCleanupFailed && !string.IsNullOrEmpty(config.LastCleanupWarning))
            Status(config.LastCleanupWarning,false,true);
        Render();
    }
    private AppConfig BuildDraftSnapshot(bool includePendingFps,bool includeEditingOptions,out string invalidSummary)
    {
        var draft=config.Snapshot();
        var invalidList=new System.Collections.Generic.List<string>();
        if(includePendingFps)
        {
            if(UiContract.Integer(fps.Text,1,1000,out int requested))
                draft.TargetFps=requested;
            else
                invalidList.Add("目标帧率请输入 1–1000 的整数。");
        }
        draft.LaunchArgs=args.Text.Trim();
        // Apply older queued retry patches first so newer valid live edits win over stale queued values.
        pendingRetry.ApplyAll(draft,out string patchInvalid);
        if(!string.IsNullOrEmpty(patchInvalid))
            invalidList.AddRange(patchInvalid.Split('\n'));
        if(includeEditingOptions && liveEdits.HasAny)
        {
            string fallbackMon=Screen.SelectedIndex>=0&&monitors!=null&&Screen.SelectedIndex<monitors.Count
                ? monitors[Screen.SelectedIndex].Id
                : null;
            liveEdits.ApplyTo(draft,out string liveInvalid,fallbackMon);
            if(!string.IsNullOrEmpty(liveInvalid))
                invalidList.AddRange(liveInvalid.Split('\n'));
        }
        invalidSummary=invalidList.Count==0?null:string.Join("\n",invalidList);
        return draft;
    }
    private string lastSavedDraftPath;
    private bool SaveMergedDraft(bool includeEditingOptions,out string feedback)
    {
        var draft=BuildDraftSnapshot(true,includeEditingOptions,out string invalidSummary);
        string conflictPath=config.LastConflictDraftPath;
        string conflictName=null;
        bool hasMatchingConflict=draft.MatchesExistingCopy(conflictPath,out conflictName);
        bool hasDifferentConflict=!hasMatchingConflict && !string.IsNullOrEmpty(conflictName);
        string savedName=null;
        bool hasMatchingSaved=!hasMatchingConflict && draft.MatchesExistingCopy(lastSavedDraftPath,out savedName);
        bool ok;
        if(hasMatchingConflict)
        {
            feedback=Localization.T("已存在内容相同的可用副本：")+conflictName;
            ok=true;
        }
        else if(hasMatchingSaved)
        {
            feedback=Localization.T("已存在内容相同的可用副本：")+savedName;
            if(hasDifferentConflict)
                feedback=feedback+"\n"+Localization.T("先前的冲突副本仍保留：")+conflictName;
            ok=true;
        }
        else
        {
            ok=draft.PreserveDraft(out feedback,out string savedPath);
            if(ok)
            {
                lastSavedDraftPath=savedPath;
                feedback=Localization.T(feedback);
                if(hasDifferentConflict)
                    feedback=feedback+"\n"+Localization.T("先前的冲突副本仍保留：")+conflictName;
            }
        }
        if(ok && !string.IsNullOrEmpty(invalidSummary))
        {
            var translatedInvalid=string.Join("\n",Array.ConvertAll(invalidSummary.Split('\n'),Localization.T));
            feedback=feedback+"\n"+Localization.T("以下改动未通过校验，未写入副本：")+"\n"+translatedInvalid;
        }
        return ok;
    }
    private void KeepDraft(object sender,RoutedEventArgs e)
    {
        bool ok=SaveMergedDraft(editingOptions,out string result);
        Status(result,!ok,ok);
    }
    private void Quit()
    {
        if(closing||closed||modal||inQuit)return;
        inQuit=true;
        try
        {
        quitPending=false;
        Commit();
        if(!ValidInput()){Restore();Nav.SelectedItem=NavRate;fps.Focus(FocusState.Programmatic);return;}
        if(editingOptions&&!Prompt("未保存的设置","放弃未保存的帧率、显示与自动化编辑并退出？")){Restore();return;}
        if(dirty||config.LaunchArgs!=args.Text.Trim())SaveNow();
        if((conflict&&dirty)||pendingRetry.HasAny)
        {
            if(!failedExternalConflict && !config.WriteBlocked && pendingRetry.HasAny && !dirty)
            {
                bool proceed=Win32Desktop.TryResolveUnsavedQuit(
                    ()=>PromptYesNoCancel("设置未保存",failure??"存在尚未保存的选项修改。","是：重试保存并退出\n否：放弃改动并退出\n取消：返回编辑"),
                    ()=>{
                        var cleanupWarnings=new System.Collections.Generic.List<string>();
                        for(int step=0;step<8 && !failedExternalConflict && !config.WriteBlocked && pendingRetry.HasAny;step++)
                        {
                            var nextTarget=pendingRetry.NextTarget;
                            if(nextTarget is RetryTarget.None or RetryTarget.Draft)break;
                            if(!RetryOneTarget(nextTarget,out string retryErr,out string cleanupWarn))
                            {
                                if(retryErr!=null)Status(retryErr,false,true);
                                return false;
                            }
                            if(!string.IsNullOrEmpty(cleanupWarn))cleanupWarnings.Add(cleanupWarn);
                        }
                        if(pendingRetry.HasAny||dirty||failedExternalConflict||config.WriteBlocked)
                            return false;
                        if(cleanupWarnings.Count>0)
                        {
                            SetModal(true);
                            try{Win32Desktop.ShowMessage(windowHandle,string.Join("\n",cleanupWarnings.ConvertAll(Localization.T)),Localization.T("提示"));}
                            finally{SetModal(false);}
                        }
                        return true;
                    },
                    out bool restoreWindow);
                if(!proceed)
                {
                    if(restoreWindow)Restore();
                    return;
                }
            }
            else
            {
                bool proceed=Win32Desktop.TryResolveUnsavedQuit(
                    ()=>PromptYesNoCancel("设置未保存",failure??"存在尚未保存的设置。","是：另存本次设置副本并退出\n否：放弃改动并退出\n取消：返回编辑"),
                    ()=>{
                        bool ok=SaveMergedDraft(false,out string feedback);
                        SetModal(true);
                        try{Win32Desktop.ShowMessage(windowHandle,feedback,Localization.T("另存副本"));}
                        finally{SetModal(false);}
                        if(!ok)Status(feedback,false,true);
                        return ok;
                    },
                    out bool restoreWindow);
                if(!proceed)
                {
                    if(restoreWindow)Restore();
                    return;
                }
            }
        }
        closing=true;RefreshLogs();
        poll.Stop();save.Stop();
        tray.MenuEnabled=Nav.IsEnabled=false;
        queue.TryEnqueue(async ()=>{
            if(!await commands.ShutdownAsync())
            {
                closing=false;tray.MenuEnabled=Nav.IsEnabled=true;Restore();Render();RefreshLogs();return;
            }
            SaveBounds();
            closed=true;
            Close();
        });
        }
        finally{inQuit=false;}
    }
    private async void ReadInfo()
    {
        if(Demo||closing||closed)return;
        int id=++scanId;
        string file=path.Text;
        if(string.IsNullOrWhiteSpace(file))return;
        try
        {
            int severity=2;
            var result=await Task.Run(()=>SessionCommands.DescribeEngine(file,out severity));
            if(closed||closing||id!=scanId)return;
            EngineInfo.Text=DiagLogger.RedactSensitivePaths(result);
            string previous=config.GamePath;
            if(config.TryApplyEditedGamePath(file))
            {
                pathReady=true;
                if(previous!=config.GamePath)SaveNow();
            }
            if(severity!=0&&!conflict)Status(result,severity==2,severity==1);
            else Render();
        }
        catch(Exception ex){if(!closed&&!closing&&id==scanId)Status(ex.Message,true,false);}
    }
    private void Install(string file)
    {
        if(file==null){Status("未识别到安装路径，请手动浏览。",false,true);return;}
        path.Text=file;ReadInfo();
    }
    private void SetModal(bool open)
    {
        if(open){modalDepth++;return;}
        if(modalDepth>0)modalDepth--;
        if(modalDepth==0)
        {
            bool pendingQuit=quitPending;
            quitPending=false;
            if(!inQuit&&pendingQuit&&engine.State==EngineState.GameExited&&engine.CloseAfterExit)Quit();
            else Render();
        }
    }
    private void ChooseFile(object sender,RoutedEventArgs e)
    {
        if(Demo)return;
        SetModal(true);
        try { if(Win32Desktop.PickOpenFile(windowHandle,"PetitPlanet.exe\0PetitPlanet.exe\0\0",out string chosen))Install(chosen); }
        finally { SetModal(false); }
    }
    private async void Scan(object sender,RoutedEventArgs e)=>await commands.ScanAsync(false);
    private Task Discover(bool startup)=>commands.DiscoverAsync(false,startup,GameDiscovery.FindSingle,GameDiscovery.InspectModule);
    private async void StartSession(object sender,RoutedEventArgs e)
    {
        if(Demo){demo=EngineState.Initializing;Render();return;}
        await commands.Launch();
    }
    private void Adopt(object sender,RoutedEventArgs e)
    {
        if(Demo){demo=EngineState.Monitoring;Render();return;}
        commands.Toggle();
    }
    private void EndSession(object sender,RoutedEventArgs e)
    {
        if(Demo){demo=EngineState.UserStopped;Notice.IsOpen=false;Render();return;}
        commands.Toggle();
    }
    private void Post(Action action)=>queue.TryEnqueue(()=>{if(!closed&&!closing)action();});
    private void Restore()
    {
        Trace("restore");
        AppWindow.Show();
        if(AppWindow.Presenter is OverlappedPresenter p&&p.State==OverlappedPresenterState.Minimized)p.Restore();
        Activate();
        if(conflict)ShowDetails(null,null);
    }
    private bool Prompt(string title,string text)=>PromptLines(title,text);
    private bool PromptLines(string title,params string[] lines)
    {
        Restore();
        SetModal(true);
        try
        {
            string body=string.Join("\n",Array.ConvertAll(lines,line=>Localization.T(line??"")));
            return Win32Desktop.ShowMessage(windowHandle,body,Localization.T(title),Win32MessageButtons.YesNo,Win32MessageIcon.Warning,
                Win32MessageDefault.Button2)==Win32DialogResult.Yes;
        }
        finally{SetModal(false);}
    }
    private Win32DialogResult PromptYesNoCancel(string title,params string[] lines)
    {
        Restore();
        SetModal(true);
        try
        {
            string body=string.Join("\n",Array.ConvertAll(lines,line=>Localization.T(line??"")));
            return Win32Desktop.ShowMessage(windowHandle,body,Localization.T(title),Win32MessageButtons.YesNoCancel,Win32MessageIcon.Warning,
                Win32MessageDefault.Button3);
        }
        catch(Exception ex){DiagLogger.LogException("UI","PromptYesNoCancel",ex);return Win32DialogResult.None;}
        finally{SetModal(false);}
    }
    private const string TrayFallbackWarning = "无法创建系统托盘图标，已保留窗口和任务栏入口。";
    private void HideToTray(bool isCloseToTray)
    {
        bool ok = tray != null && tray.EnsureVisible();
        if (Win32Desktop.ShouldHideToTray(ok, isCloseToTray, out bool minimizeInstead))
        {
            AppWindow.Hide();
            return;
        }
        HandleTrayRegistrationChanged(false);
        if (minimizeInstead && AppWindow.Presenter is OverlappedPresenter p)
            p.Minimize();
        else
            Restore();
    }
    private void HandleTrayRegistrationChanged(bool ok)
    {
        if (closed || closing) return;
        if (!ok)
        {
            if (!AppWindow.IsVisible) Restore();
            trayWarningActive = true;
            if (Demo) Trace("tray-fallback");
            Status(TrayFallbackWarning, false, true);
        }
        else if (trayWarningActive)
        {
            trayWarningActive = false;
            if (lastRawMessage == TrayFallbackWarning)
                Status(string.Empty, false, false);
        }
    }
    private void InitTray()
    {
        var iconPath=Path.Combine(AppContext.BaseDirectory,"Assets","Farm.ico");
        Win32TrayHost.NotifyIconSender testSender = (Demo && Environment.GetEnvironmentVariable("PP_UI_FORCE_TRAY_FAIL") == "1")
            ? (uint _, ref Win32TrayHost.NOTIFYICONDATAW _) => false
            : null;
        tray=new Win32TrayHost(windowHandle,iconPath,Title,testSender) { DoubleClicked=Restore };
        tray.RegistrationChanged+=ok=>Post(()=>HandleTrayRegistrationChanged(ok));
        trayStatus=tray.AddItem(string.Empty,false,null,false);
        tray.AddItem("显示主窗口",true,Restore);
        trayLaunch=tray.AddItem("启动并解锁",true,()=>StartSession(this,null));
        trayQuick=tray.AddSubmenu("快捷切换帧率");
        foreach(int v in SessionCommands.Presets)tray.AddChild(trayQuick,v+" FPS",()=>Target(v));
        trayExit=tray.AddItem("退出程序",true,Quit);
        if(!tray.SetVisible(true))
            HandleTrayRegistrationChanged(false);
    }
}
