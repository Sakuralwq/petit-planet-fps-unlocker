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

public sealed partial class ColumnPanel : Panel
{
    public double MaxColumnWidth { get; set; } = 920;

    // HeaderHost has one child. BodyHost owns the current page and any visited siblings.
    private FrameworkElement current;

    internal void ShowPage(FrameworkElement page)
    {
        if (ReferenceEquals(current, page)) return;
        if (current != null) current.Visibility = Visibility.Collapsed;
        current = page;
        if (page.Parent == null) Children.Add(page);
        else page.Visibility = Visibility.Visible;
    }

    private UIElement ActiveChild => current ?? (Children.Count == 0 ? null : Children[0]);

    protected override Size MeasureOverride(Size availableSize)
    {
        double availW = double.IsFinite(availableSize.Width) ? availableSize.Width : MaxColumnWidth;
        double colW = Math.Min(availW, MaxColumnWidth);
        var child = ActiveChild;
        child?.Measure(new Size(colW, availableSize.Height));
        double height = child?.DesiredSize.Height ?? 0;
        return new Size(double.IsFinite(availableSize.Width) ? availableSize.Width : colW, height);
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        double colW = Math.Min(finalSize.Width, MaxColumnWidth);
        // Split the unused physical pixels evenly before returning to layout units.
        double scale = XamlRoot?.RasterizationScale ?? 1.0;
        double spare = Math.Round(Math.Max(0, finalSize.Width - colW) * scale);
        double x = Math.Floor(spare / 2) / scale;
        ActiveChild?.Arrange(new Rect(x, 0, colW, finalSize.Height));
        return finalSize;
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
    private bool ready, closed, closing, updating, dirty, conflict, pathReady, polling, inQuit;
    private int renderPending;
    private string currentPageKey = "Home";
    private bool windowHidden, deferredRenderWhileHidden, lastPrimaryRunning;
    private bool gamePageDirty = true, homePageDirty = true, ratePageDirty = true, logsPageDirty = true;
    private double lastHeaderRightInset;
    private FpsUnlockerEngine.EngineStateSnapshot[] renderSnapshots = new FpsUnlockerEngine.EngineStateSnapshot[1];
    private int modalDepth;
    private bool modal => modalDepth > 0;
    private int scanId;
    private bool paused;
    private void Trace(string step) { if(Demo) UiContract.Trace(step,config.TargetFps,fps.Text); }
    private string failure, lastMessage, lastRawMessage;
    private string activeRecoveryWarning;
    private long activeRecoveryGeneration;
    private string activePriorityWarning;
    private long activePriorityGeneration;
    private Func<string> lastStatusProvider;
    private bool lastNoticeError, lastNoticeWarn, noticeShowingConflict;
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
        commands=new SessionCommands(config,engine) {
            Closed=()=>closed, Active=()=>!modal&&!closing&&!conflict, PathText=()=>path.Text, Arguments=()=>args.Text,
            Status=Status, DynamicStatus=StatusDynamic, Refresh=_=>Render(), Changed=()=>{if(!TryCompleteAutoQuit())Render();}, Pause=()=>{paused=true;Render();}, Installed=Install,
            CommitInstances=CommitRows, Commit=Commit, Save=SaveNow, Hide=()=>HideToTray(false), Restore=Restore, Confirm=Prompt,
            CanSubmit=()=>ValidInput()&&!conflict, Notify=(t,m)=>{
                SetModal(true);
                try{Win32Desktop.ShowMessage(windowHandle,Localization.T(m),Localization.T(t));}
                finally{SetModal(false);}
            }
        };
        var initial=config.ReadFieldsSnapshot();
        path.Text=config.GamePath??"";
        args.Text=config.LaunchArgs??"";
        engine.TargetFps=config.TargetFor(0,initial.TargetFps);
        Auto.IsOn=initial.AutoAttach;
        Minimize.IsChecked=initial.MinimizeOnLaunch;
        ToTray.IsChecked=initial.MinimizeToTrayOnClose;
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
                var cfg=config.ReadFieldsSnapshot();
                var primarySnap=Demo?default:engine.CaptureStatus();
                bool hasSecondaryErrors=!Demo&&cfg.UnlockMultiInstance&&HasSecondaryTrackedErrors();
                bool hasErrors=!Demo&&(primarySnap.State==EngineState.MonitoringError||hasSecondaryErrors);
                var primaryState=DemoP201?demo:primarySnap.State;
                bool trackVis=UiContract.ShouldTrackVisibility(DemoP201,windowHidden,currentPageKey,primarySnap.SessionBackground);
                var tick=UiContract.NextTick(primaryState,cfg.AutoAttach,paused,
                    modal||conflict||commands.Busy,cfg.UnlockMultiInstance,hasErrors,
                    trackVisibility:trackVis);
                switch(tick)
                {
                    case UiContract.Tick.None:
                        poll.Stop();
                        break;
                    case UiContract.Tick.TrackExit:
                        if(!Demo&&primaryState==EngineState.MonitoringError) engine.CheckTrackedProcessExited();
                        break;
                    case UiContract.Tick.Visibility:
                        // This branch always represents Monitoring. No page strings or XAML reads needed.
                        bool active=DemoP201||primarySnap.IsRunning;
                        var visibility=DemoP201?demoVisibility:primarySnap.Visibility;
                        int background=DemoP201?30:active?primarySnap.SessionBackground:0;
                        bool visChanged=visibilityTracker.Observe(active,background,visibility);
                        if(DemoP201)Trace($"p201-tick-{visibility}-{visChanged}-{demoRenderCount}");
                        if(visChanged){if(DemoP201)Trace("p201-render");Render();}
                        break;
                    case UiContract.Tick.Discover: await Discover(false); break;
                }
                if(hasSecondaryErrors)
                {
                    bool anyChanged=false;
                    foreach (var extra in commands.ExtraEngines)
                        if (extra.State == EngineState.MonitoringError && extra.CheckTrackedProcessExited())
                            anyChanged = true;
                    if (anyChanged) ScheduleRender();
                }
            }
            catch(NativeStateReadException ex){RejectUnknownExit(ex);}
            finally{polling=false;}
        };
        engine.StateChanged+=_=>ScheduleRender();
        engine.StatusReported+=(text,severity,generation)=>{
            Post(()=>{
                FpsUnlockerEngine.EngineStateSnapshot status;
                try { status=engine.CaptureStatus(); }
                catch(NativeStateReadException ex) { RejectUnknownExit(ex); return; }
                if(generation!=status.SessionGeneration)return;
                if(severity==FpsUnlockerEngine.StatusSeverity.Warning)
                {
                    var warning=engine.ReadWarnings();
                    if(warning.recMsg!=null && warning.recGen==generation && text==warning.recMsg)
                    {
                        activeRecoveryWarning=text;
                        activeRecoveryGeneration=generation;
                        string combined=status.State==EngineState.UserStopped
                            ? "已停止管理，游戏将继续运行。\n"+text
                            : text;
                        Status(combined,false,true);
                        return;
                    }
                    if(warning.priMsg!=null && warning.priGen==generation && text==warning.priMsg)
                    {
                        activePriorityWarning=text;
                        activePriorityGeneration=generation;
                        Status(text,false,true);
                        return;
                    }
                    Status(text,false,true);
                    return;
                }
                if(status.State==EngineState.UserStopped)return;
                bool isError=severity==FpsUnlockerEngine.StatusSeverity.Error;
                if(isError && text!=null && (text.StartsWith("显示设置未应用：",StringComparison.Ordinal) ||
                    text.StartsWith("窗口调整失败：",StringComparison.Ordinal) || text=="未找到可管理的游戏窗口。"))
                {
                    string rawText=text;
                    StatusDynamic(()=>Localization.T("显示设置未完全应用。已保留配置，下次启动或接管时重试。")+"\n"+Localization.T(rawText),false,true);
                    return;
                }
                if(isError || status.State!=EngineState.MonitoringError)Status(text,isError,false);
            });
        };
        engine.GameExited+=()=>{
            if(!TryReadExitIdentity(engine,out long generation,out int epoch))return;
            Post(()=>MaybeAutoQuit(engine,generation,epoch));
        };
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
            closed=true;
            poll.Stop();save.Stop();
            AppLifetime.Unlisten();
            UnbindSidebar();
            RemoveWindowSubclass(windowHandle,sessionProc,1);
            Shell.ActualThemeChanged-=CaptionColors;
            Shell.Loaded-=CaptionColors;
            logs?.SetActive(false);
            tray?.Dispose();
            commands?.Dispose();
            try{engine?.Dispose();}catch(Exception ex){DiagLogger.LogException("Window","CloseEngine",ex);}
            config?.Dispose();
            if(CurrentHandle==windowHandle)CurrentHandle=0;
        };
        InitTray();
        AppLifetime.Listen(()=>Post(Restore));
        Target(initial.TargetFps);
        EngineInfo.Text="尚未读取引擎信息。";
        InitOptions();
        InitMulti(in initial);
        Pages.Children.Clear();
        Nav.DisplayModeChanged+=(_,_)=>{AdaptHeader();UpdateSidebarLabel();};
        Nav.PaneOpened+=(_,_)=>UpdateSidebarLabel();
        Nav.PaneClosed+=(_,_)=>UpdateSidebarLabel();
        Nav.Loaded+=(_,_)=>{
            UpdateSidebarLabel();
            AdaptHeader();
            SyncHeaderViewport();
            if(Nav.DisplayMode==NavigationViewDisplayMode.Expanded)Nav.IsPaneOpen=true;
        };
        Body.SizeChanged+=(_,_)=>SyncHeaderViewport();
        BodyHost.SizeChanged+=(_,_)=>SyncHeaderViewport();
        Nav.SelectionChanged+=(s,e)=>GuardState(()=>Navigate(s,e));
        Nav.SelectedItem=NavHome;
        AppWindow.Changed+=(_,e)=>{
            if(closed)return;
            if(e.DidVisibilityChange||e.DidPresenterChange)
            {
                RefreshLogs();
                bool nowHidden=!AppWindow.IsVisible||AppWindow.Presenter is OverlappedPresenter { State: OverlappedPresenterState.Minimized };
                if(windowHidden && !nowHidden)
                {
                    windowHidden=false;
                    if(deferredRenderWhileHidden)
                    {
                        deferredRenderWhileHidden=false;
                        Render();
                    }
                    else
                    {
                        if(lastPrimaryRunning && (currentPageKey=="Home" || currentPageKey=="Rate"))
                        {
                            if(currentPageKey=="Home")homePageDirty=true;
                            else ratePageDirty=true;
                        }
                        if(!FlushVisiblePage(currentPageKey) && (lastPrimaryRunning || poll.IsEnabled))
                            SyncPollTimer();
                    }
                    SyncHudPollForVisibility();
                }
                else if(windowHidden != nowHidden)
                {
                    windowHidden=nowHidden;
                    if(lastPrimaryRunning || poll.IsEnabled) SyncPollTimer();
                    SyncHudPollForVisibility();
                }
            }
        };
        InitLanguage();
        InitHud();
        ready=true;
        if(Demo)SetFixture();
        if(Demo)Shell.KeyDown+=(_,e)=>{
            if(e.Key==Windows.System.VirtualKey.F8)
                Shell.RequestedTheme=Shell.RequestedTheme==ElementTheme.Default?
                    (Shell.ActualTheme==ElementTheme.Light?ElementTheme.Dark:ElementTheme.Light):ElementTheme.Default;
        };
        if(Demo)
        {
            fps.GotFocus+=(_,_)=>Trace("focus");
            Choices.Loaded+=(_,_)=>Trace("loaded");
        }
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
            IntPtr bigIcon=Win32Desktop.LoadEmbeddedAppIcon(small:false,shared:true,hwnd:windowHandle);
            if(bigIcon!=IntPtr.Zero)AppWindow.SetIcon(Microsoft.UI.Win32Interop.GetIconIdFromIcon(bigIcon));
            IntPtr smallIcon=Win32Desktop.LoadEmbeddedAppIcon(small:true,shared:true,hwnd:windowHandle);
            if(smallIcon!=IntPtr.Zero)Win32Desktop.SetWindowSmallIcon(windowHandle,smallIcon);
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

    private void SyncHeaderViewport()
    {
        if(closed||HeaderHost==null||Body==null||BodyHost==null)return;
        double bodyW=Body.ActualWidth;
        double contentW=BodyHost.ActualWidth;
        if(bodyW<=0||contentW<=0)return;
        double inset=Math.Max(0,Math.Round(bodyW-contentW));
        if(inset>64)inset=0;
        if(Math.Abs(inset-lastHeaderRightInset)>=0.5)
        {
            lastHeaderRightInset=inset;
            HeaderHost.Margin=new Thickness(0,0,inset,0);
        }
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
            if(multiRows.Exists(r=>r.Dirty)||pendingFps||dirty||conflict||editingOptions||pendingRetry.HasAny||args.Text.Trim()!=config.LaunchArgs)
            {
                using var draft=BuildDraftSnapshot(true,true,out string invalidNotes);
                if(!draft.PreserveDraft(out _))
                    DiagLogger.LogWarning("UI","Action=Save; Success=false");
                if(!string.IsNullOrEmpty(invalidNotes))
                    DiagLogger.LogWarning("UI","Action=Save");
            }
        }
        catch(Exception ex){DiagLogger.LogException("UI","SessionDraft",ex);}
        try{commands.Dispose();}
        catch(Exception ex){DiagLogger.LogException("UI","SessionExtras",ex);}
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
        string key=item.Tag as string ?? "Home";
        currentPageKey=key;
        PageTitle.Text=item.Content.ToString();
        if(key=="Display" && ready) RefreshMonitors();
        if(key=="Logs") EnsureLogs();
        var targetPage=key switch {
            "Rate"=>PageRate, "Game"=>PageGame, "Display"=>PageDisplay,
            "Perf"=>PagePerf, "Logs"=>PageLogs, "Prefs"=>PagePrefs, _=>PageHome
        };
        BodyHost.ShowPage(targetPage);
        Body.ChangeView(null,0,null,true);
        if(ready)
        {
            if(lastPrimaryRunning && (key=="Home" || key=="Rate"))
            {
                if(key=="Home")homePageDirty=true;
                else ratePageDirty=true;
            }
            if(!FlushVisiblePage(key) && (lastPrimaryRunning || poll.IsEnabled))
                SyncPollTimer();
            SyncHudPollForVisibility();
        }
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

    private bool HasSecondaryTrackedErrors()
    {
        foreach (var extra in commands.ExtraEngines)
            if (extra.State == EngineState.MonitoringError) return true;
        return false;
    }

    private SessionView Snapshot(in FpsUnlockerEngine.EngineStateSnapshot eng, in AppConfig.ConfigFieldsSnapshot cfg)
    {
        bool configured=!string.IsNullOrWhiteSpace(path.Text);
        if(Demo)return SessionView.Map(demo,configured,pathReady,closing,demo==EngineState.Monitoring,
            false,30,1234,DemoP201?demoVisibility:WindowVisibility.NotVisible,30,cfg.TargetFps);
        return SessionView.Map(eng.State,configured,pathReady,commands.Busy,eng.IsRunning,eng.CanRetryMonitoring,
            eng.EffectiveFps,eng.ActivePid,eng.Visibility,eng.SessionBackground,cfg.TargetFps);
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

    private void ScheduleRender()
    {
        if(closed||closing)return;
        if(System.Threading.Interlocked.Exchange(ref renderPending,1)!=0)return;
        queue.TryEnqueue(()=>{
            System.Threading.Volatile.Write(ref renderPending,0);
            if(!closed&&!closing)Render();
        });
    }

    private void MarkAllPagesDirty()
    {
        homePageDirty=ratePageDirty=gamePageDirty=logsPageDirty=true;
    }

    private void CaptureRenderSnapshots(in AppConfig.ConfigFieldsSnapshot cfg, out int totalEngines, out int liveCount, out bool anyOccupied, out bool hasTrackedErrors)
    {
        TryTrimIdleExtraEngines(in cfg);
        totalEngines=Demo||!cfg.UnlockMultiInstance?1:commands.InstanceCount;
        if(renderSnapshots.Length!=totalEngines)
            renderSnapshots=new FpsUnlockerEngine.EngineStateSnapshot[totalEngines];

        FpsUnlockerEngine.EngineStateSnapshot eng;
        if(Demo)
        {
            eng=default;
        }
        else
        {
            bool needPrimaryText=currentPageKey=="Logs"||lastPrimaryRunning||!hudKnownIdleDisconnected;
            eng=needPrimaryText?engine.CaptureSnapshot():engine.CaptureStatus();
            if(!needPrimaryText&&eng.IsRunning)
                eng=engine.CaptureSnapshot();
            lastPrimaryRunning=eng.IsRunning;
        }
        renderSnapshots[0]=eng;

        liveCount=0;
        anyOccupied=false;
        hasTrackedErrors=false;
        if(!Demo)
        {
            if(SessionCommands.HasLiveSession(in eng))liveCount++;
            if(SessionCommands.IsOccupied(in eng))anyOccupied=true;
            if(eng.State==EngineState.MonitoringError)hasTrackedErrors=true;
            for(int i=1;i<totalEngines;i++)
            {
                var st=commands.EngineAt(i).CaptureStatus();
                renderSnapshots[i]=st;
                if(SessionCommands.HasLiveSession(in st))liveCount++;
                if(SessionCommands.IsOccupied(in st))anyOccupied=true;
                if(st.State==EngineState.MonitoringError)hasTrackedErrors=true;
            }
        }
    }

    private bool FlushVisiblePage(string key)
    {
        if(!ready||closed||windowHidden)return false;
        bool need=key switch {
            "Home"=>homePageDirty,
            "Rate"=>ratePageDirty,
            "Game"=>gamePageDirty,
            "Logs"=>logsPageDirty,
            _=>false
        };
        if(!need)return false;
        var cfg=config.ReadFieldsSnapshot();
        CaptureRenderSnapshots(in cfg,out int totalEngines,out int liveCount,out bool anyOccupied,out bool hasTrackedErrors);
        ref readonly var eng=ref renderSnapshots[0];
        if(key=="Logs") RenderDisplayInfo(in eng);
        else
        {
            var view=Snapshot(in eng,in cfg);
            RenderPage(key,in cfg,in eng,in view,totalEngines,liveCount,anyOccupied);
        }
        SyncPollTimer(in cfg,in eng,hasTrackedErrors);
        return true;
    }

    private string SessionLabel(in SessionView view,in AppConfig.ConfigFieldsSnapshot cfg,int liveCount,bool anyOccupied)
    {
        if(!Demo&&cfg.UnlockMultiInstance)
        {
            string headline=MultiHeadline(in cfg,liveCount,anyOccupied);
            if(headline!=null)return headline;
        }
        return Localization.T(closing?"正在退出":commands.Stopping?"正在停止":view.Title);
    }

    private void RenderDisplayInfo(in FpsUnlockerEngine.EngineStateSnapshot eng)
    {
        SetText(DisplayInfo,eng.DisplayStatus==null?"":Localization.T(DiagLogger.RedactSensitivePaths(eng.DisplayStatus)));
        logsPageDirty=false;
    }

    private void RenderPage(string key,in AppConfig.ConfigFieldsSnapshot cfg,
        in FpsUnlockerEngine.EngineStateSnapshot eng,in SessionView view,int totalEngines,
        int liveCount,bool anyOccupied,string label=null)
    {
        if(key=="Home")
        {
            if(label==null)visibilityTracker.Observe(view.Running,view.EffectiveBackgroundLimit,view.VisibilityState);
            SetText(SessionState,label??SessionLabel(in view,in cfg,liveCount,anyOccupied));
            SetText(Limit,Localization.T(view.Limit));
            SetText(Pid,view.Pid);
            SetText(Seen,Localization.T(view.Visibility));
            SetText(BackgroundLimit,view.Background);
            SetText(HomeValue,cfg.TargetFps+" FPS");
            homePageDirty=false;
        }
        else if(key=="Rate")
        {
            if(label==null)visibilityTracker.Observe(view.Running,view.EffectiveBackgroundLimit,view.VisibilityState);
            string seenText=Localization.T(view.Visibility);
            SetText(Seen,seenText);
            SetText(BackgroundLimit,view.Background);
            SetText(RateVisibility,Localization.T("游戏可见性   ")+seenText+"     ·     "+Localization.T("后台上限")+"   "+view.Background);
            RenderMulti(in cfg,renderSnapshots,totalEngines,liveCount,anyOccupied);
            ratePageDirty=false;
        }
        else if(key=="Game")
        {
            bool canEditSession=UiContract.CanEditSessionInputs(view.CanEdit,!Demo&&cfg.UnlockMultiInstance,anyOccupied,commands.Stopping,commands.Pending);
            bool canEditPath=canEditSession&&!Demo;
            SetEnabled(path,canEditPath);
            SetEnabled(BrowseButton,canEditPath);
            SetEnabled(ScanButton,canEditPath);
            SetEnabled(args,canEditSession);
            SetTip(path,path.Text);
            SetText(PathState,Localization.T(pathReady?"路径已识别":path.Text.Length==0?"请选择路径":"路径待检查")
                +Localization.T("  ·  文件信任按会话核验"));
            RefreshHudSessionState(in eng,updateUi:true);
            RenderMulti(in cfg,renderSnapshots,totalEngines,liveCount,anyOccupied);
            gamePageDirty=false;
        }
        else if(key=="Logs") RenderDisplayInfo(in eng);
    }

    private void Render()
    {
        try { RenderChecked(); }
        catch(NativeStateReadException ex){RejectUnknownExit(ex);}
    }
    private void RenderChecked()
    {
        if(!ready||closed)return;
        if(Demo)demoRenderCount++;
        // Capture consistent config + per-engine snapshots ONCE per Render() cycle:
        // zero torn reads, zero redundant cross-ABI snapshot loops, zero cross-session caching.
        AppConfig.ConfigFieldsSnapshot cfg;
        int totalEngines,liveCount;
        bool anyOccupied,hasTrackedErrors;
        try
        {
            cfg=config.ReadFieldsSnapshot();
            CaptureRenderSnapshots(in cfg,out totalEngines,out liveCount,out anyOccupied,out hasTrackedErrors);
        }
        catch(NativeStateReadException ex) { RejectUnknownExit(ex); return; }
        ref readonly var eng=ref renderSnapshots[0];
        var view=Snapshot(in eng,in cfg);
        visibilityTracker.Observe(view.Running,view.EffectiveBackgroundLimit,view.VisibilityState);

        bool valid=ValidInput()&&!closing&&!conflict;
        string launchText=UiContract.ShouldShowRetryLaunch(cfg.UnlockMultiInstance,view.Failed,view.CanLaunch)?"重新监控":"启动并解锁";
        if(trayLaunch.SourceText!=launchText)tray.SetItemText(trayLaunch,launchText);
        bool launchEnabled=view.CanLaunch&&valid&&!(cfg.UnlockMultiInstance&&anyOccupied);
        if(trayLaunch.Enabled!=launchEnabled)trayLaunch.Enabled=launchEnabled;

        bool visibleGamePage=!windowHidden&&currentPageKey=="Game";
        // Always sync HUD session teardown immediately (never defer disconnect/poll stop when hidden).
        if(!visibleGamePage)RefreshHudSessionState(in eng,updateUi:false);

        if(windowHidden)
        {
            deferredRenderWhileHidden=true;
            MarkAllPagesDirty();
        }
        else
        {
            string label=SessionLabel(in view,in cfg,liveCount,anyOccupied);
            if(StateLine.Text!=label)
            {
                StateLine.Text=label;
                FrameworkElementAutomationPeer.FromElement(StateLine)?.RaiseAutomationEvent(AutomationEvents.LiveRegionChanged);
            }
            if(Progress.IsActive!=view.Working)Progress.IsActive=view.Working;
            SetVisibility(Progress,view.Working?Visibility.Visible:Visibility.Collapsed);
            SetText(Hint,Localization.T(view.Running?"目标调整后，请以最新核验上限为准。":view.Failed?"本次管理已暂停。":
                view.Working?"正在处理，请稍候…":""));
            if(Nav.SelectedItem is NavigationViewItem item && PageTitle.Text!=item.Content.ToString())
                PageTitle.Text=item.Content.ToString();

            SetContent(Launch,Localization.T(launchText));
            SetEnabled(Launch,launchEnabled);
            SetEnabled(Attach,view.CanAttach&&valid&&cfg.WindowMode!=WindowMode.Exclusive&&!cfg.UnlockMultiInstance);
            bool multiActive=!Demo&&cfg.UnlockMultiInstance&&(liveCount>0||anyOccupied);
            bool stopVisible=multiActive||view.CanEnd||(commands.Pending&&commands.Busy);
            string stopText=multiActive
                ?(commands.Pending?"取消":"全部关闭")
                :(view.Failed?"结束管理":view.Working?"取消":"停止管理");
            SetVisibility(Stop,stopVisible?Visibility.Visible:Visibility.Collapsed);
            SetContent(Stop,Localization.T(stopText));
            SetEnabled(Stop,!commands.Stopping&&!closing);
            bool canEditSession=UiContract.CanEditSessionInputs(view.CanEdit,!Demo&&cfg.UnlockMultiInstance,anyOccupied,commands.Stopping,commands.Pending);
            bool anyFailed=view.Failed||(!Demo&&cfg.UnlockMultiInstance&&hasTrackedErrors);
            SetText(Footnote,Localization.T(conflict?"保存冲突 · 请查看诊断":anyFailed?"核验已停止，未绕过权限检查。":
                !canEditSession?"会话期间路径和启动参数不可改。":cfg.WindowMode==WindowMode.Exclusive?
                "独占全屏仅可启动，不能接管。":!valid?"请先修正输入。":dirty?"等待保存…":""));

            MarkAllPagesDirty();
            RenderPage(currentPageKey,in cfg,in eng,in view,totalEngines,liveCount,anyOccupied,label);
        }

        SyncPollTimer(in cfg,in eng,hasTrackedErrors);
    }

    private void SyncPollTimer(in AppConfig.ConfigFieldsSnapshot cfg, in FpsUnlockerEngine.EngineStateSnapshot eng, bool hasTrackedErrors)
    {
        if((!Demo||DemoP201)&&!closing&&!closed)
        {
            bool trackVis=UiContract.ShouldTrackVisibility(DemoP201,windowHidden,currentPageKey,eng.SessionBackground);
            var tick=UiContract.NextTick(DemoP201?demo:eng.State,cfg.AutoAttach,paused,
                modal||conflict||commands.Busy,cfg.UnlockMultiInstance,hasTrackedErrors,
                trackVisibility:trackVis);
            if(tick==UiContract.Tick.None) { if(poll.IsEnabled) poll.Stop(); }
            else if(!poll.IsEnabled) poll.Start();
        }
    }

    private void SyncPollTimer()
    {
        if(!ready||closed||closing||(Demo&&!DemoP201))return;
        var cfg=config.ReadFieldsSnapshot();
        var eng=Demo?default:engine.CaptureStatus();
        bool hasErrors=!Demo&&(eng.State==EngineState.MonitoringError||(cfg.UnlockMultiInstance&&HasSecondaryTrackedErrors()));
        SyncPollTimer(in cfg,in eng,hasErrors);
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
    private bool Commit()
    {
        if(!ready||updating||closing)return false;
        if(UiContract.Integer(fps.Text,1,1000,out int value))
            return (value==config.TargetFps && fps.Text==value.ToString()) || Target(value);
        Invalid.Visibility=Visibility.Visible;
        return false;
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
        if(Demo)Trace("Preset"+id);
        Target(int.Parse(id));
    }
    private bool Target(int value)
    {
        if(updating||closing)return false;
        updating=true;
        bool changed;
        try{
        changed=ready && commands.SetTarget(value);
        string text=value.ToString();
        fps.Text=TargetValue.Text=text;
        Invalid.Visibility=Visibility.Collapsed;
        foreach(ToggleButton b in Choices.Children)b.IsChecked=(string)b.Tag==text;
        } catch(NativeStateReadException ex){RejectUnknownExit(ex);return false;}
        finally {updating=false;}
        if(changed)Trace("target");
        if(ready&&(changed||dirty)){dirty=true;save.Stop();save.Start();}
        Render();
        return true;
    }

    private void Status(string text,bool error,bool warn)=>ApplyStatusRaw(text,error,warn,true,true);
    private void ApplyStatusRaw(string text,bool error,bool warn,bool updateNotice,bool openNotice)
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
        ApplyStatus(Localization.T(DiagLogger.RedactSensitivePaths(text??"")),error,warn,updateNotice,openNotice);
    }
    private void StatusDynamic(Func<string> provider,bool error,bool warn)=>ApplyStatusDynamic(provider,error,warn,true,true);
    private void ApplyStatusDynamic(Func<string> provider,bool error,bool warn,bool updateNotice,bool openNotice)
    {
        if(!Demo && activeRecoveryGeneration!=engine.SessionGeneration)
            activeRecoveryWarning=null;
        if(!Demo && activePriorityGeneration!=engine.SessionGeneration)
            activePriorityWarning=null;
        lastStatusProvider=provider;
        lastRawMessage=null;
        ApplyStatus(DiagLogger.RedactSensitivePaths(provider()??""),error,warn,updateNotice,openNotice);
    }
    private void ApplyStatus(string message,bool error,bool warn,bool updateNotice=true,bool openNotice=true)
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
        if(updateNotice)
        {
            noticeShowingConflict=false;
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
            Notice.IsOpen=openNotice&&(error||effectiveWarn);
            if(conflict && !error && !effectiveWarn)
                ShowConflictNotice(openNotice);
        }
        if(!Notice.IsOpen&&lastMessage.Length>0)ToolTipService.SetToolTip(StateLine,trayStatus.Text);
        Render();
        if(!error&&!effectiveWarn&&lastMessage.Length>0&&!commands.Busy)
            Hint.Text=lastMessage.Length>24?lastMessage[..23]+"…":lastMessage;
    }
    private void ShowConflictNotice(bool open=true)
    {
        noticeShowingConflict=open;
        Notice.Severity=InfoBarSeverity.Warning;
        Notice.Title=Localization.T("配置未保存");
        Notice.Message=Localization.T(failure??"保存配置失败。");
        Notice.IsOpen=open;
    }
    private bool RefreshStatusLanguage()
    {
        bool wasOpen=Notice.IsOpen;
        bool showingConflict=noticeShowingConflict&&conflict;
        bool rendered=false;
        if(lastStatusProvider!=null)
        {
            ApplyStatusDynamic(lastStatusProvider,lastNoticeError,lastNoticeWarn,!showingConflict,wasOpen);
            rendered=true;
        }
        else if(lastRawMessage!=null)
        {
            ApplyStatusRaw(lastRawMessage,lastNoticeError,lastNoticeWarn,!showingConflict,wasOpen);
            rendered=true;
        }
        if(showingConflict||(conflict&&!rendered))
            ShowConflictNotice(wasOpen);
        return rendered;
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
            bool built=pendingRetry.TryBuildCandidate(target,config,out var candidate,out string valError);
            using var _cand=candidate;
            if(!built)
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
            bool built=pendingRetry.TryBuildCandidate(target,config,out var candidate,out _);
            using var _cand=candidate;
            if(!built)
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
            bool built=pendingRetry.TryBuildCandidate(target,config,out var candidate,out _);
            using var _cand=candidate;
            if(!built)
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
            if(conflict){Draft.Visibility=Visibility.Collapsed;Notice.IsOpen=false;noticeShowingConflict=false;}
            conflict=false;
            failure=null;
        }
        else if(conflict)
        {
            Draft.Visibility=pendingRetry.HasAny?Visibility.Visible:Visibility.Collapsed;
            ShowConflictNotice();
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
        foreach(var row in multiRows){
            if(!row.Dirty)continue;
            if(UiContract.Integer(row.Target.Text,1,1000,out int preset))draft.Preset(row.Index,preset);
            else invalidList.Add(SessionCommands.Label(row.Index+1)+Localization.T("目标帧率请输入 1–1000 的整数。"));
        }
        invalidSummary=invalidList.Count==0?null:string.Join("\n",invalidList);
        return draft;
    }
    private string lastSavedDraftPath;
    private bool SaveMergedDraft(bool includeEditingOptions,out string feedback)
    {
        using var draft=BuildDraftSnapshot(true,includeEditingOptions,out string invalidSummary);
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
        if(commands.Stopping){Status("正在停止操作，请稍后再退出。",false,true);return;}
        inQuit=true;
        try
        {
        pendingExits.Clear();
        if(multiRows.Exists(r=>r.Dirty) && !CommitRows()){
            if(!SaveMergedDraft(true,out var message)){
                bool retry=Win32Desktop.TryResolveUnsavedQuit(
                    ()=>PromptYesNoCancel("设置未保存",message,"是：重试保存并退出\n否：放弃改动并退出\n取消：返回编辑"),
                    CommitRows,out bool restore);
                if(!retry||restore){Restore();return;}
            }
            else if(!Prompt("未保存的设置",message+"\n"+Localization.T("放弃未保存的帧率、显示与自动化编辑并退出？"))){Restore();return;}
        }
        if(!Commit()){Restore();Nav.SelectedItem=NavRate;fps.Focus(FocusState.Programmatic);return;}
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
        poll.Stop();save.Stop();hudPoll.Stop();
        tray.MenuEnabled=Nav.IsEnabled=false;
        queue.TryEnqueue(async ()=>{
            if(!await commands.ShutdownAsync())
            {
                closing=false;tray.MenuEnabled=Nav.IsEnabled=true;Restore();Render();RefreshLogs();
                if(!Demo&&hudSettings!=null)SyncHudPollTimerState(hudManager.ConnectionState);
                return;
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
        if(open){modalDepth++;if(poll.IsEnabled)SyncPollTimer();return;}
        if(modalDepth>0)modalDepth--;
        if(modalDepth==0)
        {
            if(commands.Stopping || !TryCompleteAutoQuit())Render();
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
        pendingExits.Clear();
        try{await commands.Launch();}catch(NativeStateReadException ex){RejectUnknownExit(ex);}
    }
    private void Adopt(object sender,RoutedEventArgs e)
    {
        if(Demo){demo=EngineState.Monitoring;Render();return;}
        if(config.UnlockMultiInstance)return;
        pendingExits.Clear();
        commands.Toggle();
    }
    private async void EndSession(object sender,RoutedEventArgs e)
    {
        try {await EndSessionCore();} catch(NativeStateReadException ex){RejectUnknownExit(ex);}
    }
    private async Task EndSessionCore()
    {
        if(Demo){demo=EngineState.UserStopped;Notice.IsOpen=false;noticeShowingConflict=false;Render();return;}
        if(config.UnlockMultiInstance&&!commands.Pending)
        {
            if(commands.Busy||commands.Stopping||closing)return;
            if(!commands.AnyOccupied())return;
            Status("正在关闭全部实例…",false,false);
            var summary=await commands.CloseInstancesAsync();
            if(closed||closing)return;
            if(summary.Confirmed+summary.Failed+summary.Pending>0)
                StatusDynamic(()=>summary.Describe(),summary.Failed>0,summary.Pending>0||!summary.AllConfirmed);
            Render();
            return;
        }
        commands.Toggle();
    }
    private void Post(Action action)=>queue.TryEnqueue(()=>{
        if(!closed&&!closing) GuardState(action);
    });
    private void GuardState(Action action)
    {
        try {action();} catch(NativeStateReadException ex){RejectUnknownExit(ex);}
    }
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
        Win32TrayHost.NotifyIconSender testSender = (Demo && Environment.GetEnvironmentVariable("PP_UI_FORCE_TRAY_FAIL") == "1")
            ? (uint _, ref Win32TrayHost.NOTIFYICONDATAW _) => false
            : null;
        tray=new Win32TrayHost(windowHandle,null,Title,testSender) { DoubleClicked=Restore };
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
