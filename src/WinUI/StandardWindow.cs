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
using Forms = System.Windows.Forms;

namespace PetitPlanetFpsUnlocker;

public sealed partial class PresetPanel : Panel
{
    public PresetPanel() => PreviewKeyDown += MoveFocus;
    private void MoveFocus(object sender, Microsoft.UI.Xaml.Input.KeyRoutedEventArgs e)
    {
        if(e.Handled)return;
        foreach(var modifier in new[]{Windows.System.VirtualKey.Control,Windows.System.VirtualKey.Shift,Windows.System.VirtualKey.Menu,Windows.System.VirtualKey.LeftWindows,Windows.System.VirtualKey.RightWindows})
            if((Microsoft.UI.Input.InputKeyboardSource.GetKeyStateForCurrentThread(modifier)&Windows.UI.Core.CoreVirtualKeyStates.Down)!=0)return;
        int count=Count(ActualWidth);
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
    private static int Count(double width) => double.IsInfinity(width) ? 6 : Math.Clamp((int)((width+Gap)/62),1,6);
    protected override Size MeasureOverride(Size size)
    {
        int count=Count(size.Width);
        double width=double.IsFinite(size.Width)?size.Width:400;
        double cell=Math.Max(0,(width+Gap)/count-Gap);
        foreach(var child in Children) child.Measure(new Size(cell,double.PositiveInfinity));
        double row=Children.Max(x=>x.DesiredSize.Height);
        return new Size(width,Math.Ceiling((double)Children.Count/count)*(row+Gap)-Gap);
    }
    protected override Size ArrangeOverride(Size size)
    {
        int count=Count(size.Width);
        double cell=(size.Width+Gap)/count, row=(size.Height+Gap)/Math.Ceiling((double)Children.Count/count);
        for(int i=0;i<Children.Count;i++)
            Children[i].Arrange(new Rect(i%count*cell,i/count*row,Math.Max(0,cell-Gap),Math.Max(0,row-Gap)));
        return size;
    }
}

public sealed partial class StandardWindow : Window
{
    private readonly AppConfig config;
    private readonly FpsUnlockerEngine engine = new();
    private readonly SessionCommands commands;
    private readonly Forms.NotifyIcon tray = new();
    private readonly Forms.ContextMenuStrip menu = new();
    private readonly Forms.ToolStripMenuItem trayStatus = new() { Enabled=false };
    private readonly Forms.ToolStripMenuItem trayLaunch = new();
    private readonly DispatcherTimer poll = new() { Interval=TimeSpan.FromSeconds(1) };
    private readonly DispatcherTimer save = new() { Interval=TimeSpan.FromMilliseconds(450) };
    private readonly Microsoft.UI.Dispatching.DispatcherQueue queue;
    private bool ready, closed, closing, updating, modal, dirty, conflict, pathReady, polling, quitPending;
    private int scanId;
    private bool paused;
    private UiContract.Tick PendingTick => UiContract.NextTick(engine.State,config.AutoAttach,paused,
        modal||conflict||commands.Busy);
    private void Trace(string step)=>UiContract.Trace(step,config.TargetFps,fps.Text);
    private string failure, lastMessage;
    private EngineState demo;
    private bool Demo => AppLifetime.Offline;

    internal StandardWindow()
    {
        queue=DispatcherQueue;
        config=AppConfig.LoadInteractive(m=>Forms.MessageBox.Show(m,"配置冲突",Forms.MessageBoxButtons.YesNo,
            Forms.MessageBoxIcon.Warning,Forms.MessageBoxDefaultButton.Button2)==Forms.DialogResult.Yes,out var warning);
        InitializeComponent();
        Title="星布谷地 · 标准版  "+DiagLogger.ToolVersion;
        Version.Text="标准版   ·   "+DiagLogger.ToolVersion+"   ·   MIT License";
        InitChrome();
        engine.Options=config;
        engine.TargetFps=config.TargetFps;
        commands=new SessionCommands(config,engine) {
            Closed=()=>closed, Active=()=>!modal&&!closing&&!conflict, PathText=()=>path.Text, Arguments=()=>args.Text,
            Status=Status, Refresh=_=>Render(), Changed=Render, Pause=()=>{paused=true;Render();}, Installed=Install,
            Commit=Commit, Save=SaveNow, Hide=AppWindow.Hide, Restore=Restore, Confirm=Prompt,
            CanSubmit=()=>ValidInput()&&!conflict, Notify=(t,m)=>Forms.MessageBox.Show(m,t)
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
        save.Tick+=(_,_)=>SaveNow();
        poll.Tick+=async (_,_)=>{
            if(polling||closed||closing||Demo)return;
            polling=true;
            try
            {
                switch(PendingTick)
                {
                    case UiContract.Tick.TrackExit: engine.CheckTrackedProcessExited(); break;
                    case UiContract.Tick.Visibility:
                        string current=Snapshot().Visibility;
                        if(Seen.Text!=current) Render();
                        break;
                    case UiContract.Tick.Discover: await Discover(false); break;
                }
            }
            finally{polling=false;}
        };
        engine.StateChanged+=_=>Post(Render);
        engine.StatusChanged+=(text,error)=>{
            long generation=engine.SessionGeneration;
            Post(()=>{
                if(generation==engine.SessionGeneration && engine.State!=EngineState.UserStopped &&
                    (error || engine.State!=EngineState.MonitoringError))Status(text,error,false);
            });
        };
        engine.GameExited+=()=>Post(()=>{if(engine.State==EngineState.GameExited&&engine.CloseAfterExit)
            {
                if(modal)quitPending=true;
                else Quit();
            }});
        sessionProc=SessionMessage;
        windowHandle=WinRT.Interop.WindowNative.GetWindowHandle(this);
        if(!SetWindowSubclass(windowHandle,sessionProc,1,0))
            throw new InvalidOperationException("无法注册系统会话通知。");
        AppWindow.Closing+=(_,e)=>{
            if(closed||ending)return;
            e.Cancel=true;
            if(closing||modal)return;
            if(config.MinimizeToTrayOnClose)AppWindow.Hide();
            else Quit();
        };
        Closed+=(_,_)=>{
            RemoveWindowSubclass(windowHandle,sessionProc,1);
            Shell.ActualThemeChanged-=CaptionColors;
            Shell.Loaded-=CaptionColors;
            AppLifetime.Unlisten();
            Logs.SetActive(false);
            tray.Visible=false;tray.Dispose();menu.Dispose();farm?.Dispose();
            poll.Stop();save.Stop();
        };
        InitTray();
        AppLifetime.Listen(()=>Post(Restore));
        Target(config.TargetFps);
        EngineInfo.Text="尚未读取引擎信息。";
        InitOptions();
        Pages.Children.Clear();
        Nav.DisplayModeChanged+=(_,_)=>AdaptHeader();
        Nav.Loaded+=(_,_)=>{
            AdaptHeader();
            if(Nav.DisplayMode==NavigationViewDisplayMode.Expanded)Nav.IsPaneOpen=true;
        };
        Nav.SelectionChanged+=Navigate;
        Nav.SelectedItem=NavHome;
        AppWindow.Changed+=(_,e)=>{if(!closed&&(e.DidVisibilityChange||e.DidPresenterChange))RefreshLogs();};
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
        if(recovery!=null)Forms.MessageBox.Show(DiagLogger.RedactSensitivePaths(recovery),"显示配置恢复");
        ReadInfo();
        await commands.ScanAsync(true);
        if(!closed&&!closing){Render();if(!conflict&&!paused)await Discover(true);}
    }

    private System.Drawing.Icon farm;
    private void InitChrome()
    {
        try
        {
            var icon=Path.Combine(AppContext.BaseDirectory,"Assets","Farm.ico");
            AppWindow.SetIcon(icon);
            farm=new System.Drawing.Icon(icon,32,32);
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
        catch(System.Runtime.InteropServices.COMException){contrast=Forms.SystemInformation.HighContrast;}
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
        // Desktop settings and theme changes arrive on our own window.
        if((msg==0x1a||msg==0x31a)&&!closed&&!ending)Post(()=>CaptionColors(Shell,null));
        if(msg==0x11)return 1; // QUERYENDSESSION is provisional. Another app may cancel.
        if(msg!=0x16)return DefSubclassProc(h,msg,wp,lp);
        if(wp==0||ending||closed)return 0;
        ending=closing=true;
        poll.Stop();
        save.Stop();
        commands.Cancel();
        tray.Visible=false;
        try
        {
            bool pendingFps=UiContract.Integer(fps.Text,1,1000,out int requested) && requested!=config.TargetFps;
            if(pendingFps||dirty||conflict||editingOptions||args.Text.Trim()!=config.LaunchArgs)
            {
                var draft=config.Snapshot();
                if(pendingFps)draft.TargetFps=requested;
                draft.LaunchArgs=args.Text.Trim();
                if(editingOptions)ValidateOptions(draft);
                draft.PreserveDraft(out _);
            }
        }
        catch(Exception ex){DiagLogger.LogException("UI","SessionDraft",ex);}
        try{engine.Dispose();}
        catch(Exception ex){DiagLogger.LogException("UI","SessionStop",ex);}
        if(Demo)Trace("session-end-"+poll.IsEnabled+"-"+save.IsEnabled+"-"+tray.Visible);
        closed=true;
        queue.TryEnqueue(Close);
        return 0;
    }
    private void EditTarget(object sender,RoutedEventArgs e)=>Nav.SelectedItem=NavRate;
    private void Repository(object sender,RoutedEventArgs e)=>UiContract.OpenRepository(m=>Status(m,true,false));
    private void RefreshLogs()=>Logs.SetActive(!closing&&ReferenceEquals(Nav.SelectedItem,NavLogs)&&AppWindow.IsVisible&&
        AppWindow.Presenter is not OverlappedPresenter { State: OverlappedPresenterState.Minimized });
    private void Navigate(NavigationView sender,NavigationViewSelectionChangedEventArgs e)
    {
        if(e.SelectedItem is not NavigationViewItem item)return;
        string key=item.Tag as string;
        PageTitle.Text=item.Content.ToString();
        Body.Content=key switch {
            "Rate"=>PageRate, "Game"=>PageGame, "Display"=>PageDisplay,
            "Perf"=>PagePerf, "Logs"=>PageLogs, "Prefs"=>PagePrefs, _=>PageHome
        };
        Body.ChangeView(null,0,null,true);
        OptionsBar.Visibility=key is "Display" or "Perf"?Visibility.Visible:Visibility.Collapsed;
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
        demo=scene switch { "busy"=>EngineState.Initializing, "active"=>EngineState.Monitoring,
            "error"=>EngineState.MonitoringError, _=>EngineState.Idle };
        if(demo==EngineState.MonitoringError)
            Status("访问被拒绝，已停止监控。"+string.Concat(Enumerable.Repeat("受控错误详情，未执行真实进程操作。",10)),true,false);
    }

    private SessionView Snapshot()
    {
        bool configured=!string.IsNullOrWhiteSpace(path.Text);
        if(Demo)return SessionView.Map(demo,configured,pathReady,closing,demo==EngineState.Monitoring,
            false,30,1234,WindowVisibility.NotVisible,30,config.TargetFps);
        return SessionView.Map(engine.State,configured,pathReady,commands.Busy,engine.IsRunning,engine.CanRetryMonitoring,
            engine.EffectiveFps,engine.ActivePid,engine.Tracker?.State??WindowVisibility.Unknown,engine.SessionBackground,config.TargetFps);
    }
    private void Render()
    {
        if(!ready||closed)return;
        var view=Snapshot();
        string label=closing?"正在退出":commands.Stopping?"正在停止":view.Title;
        if(StateLine.Text!=label)
        {
            StateLine.Text=label;
            FrameworkElementAutomationPeer.FromElement(StateLine)?.RaiseAutomationEvent(AutomationEvents.LiveRegionChanged);
        }
        SessionState.Text=label;
        Progress.IsActive=view.Working;
        Progress.Visibility=view.Working?Visibility.Visible:Visibility.Collapsed;
        Hint.Text=view.Running?"目标调整后，请以最新核验上限为准。":view.Failed?"本次管理已暂停。":
            view.Working?"正在处理，请稍候…":"";
        Limit.Text=view.Limit;
        Pid.Text=view.Pid;
        Seen.Text=view.Visibility;
        BackgroundLimit.Text=view.Background;
        PathState.Text=(pathReady?"路径已识别":path.Text.Length==0?"请选择路径":"路径待检查")+"  ·  文件信任按会话核验";
        ToolTipService.SetToolTip(path,path.Text);
        bool valid=ValidInput()&&!closing&&!conflict;
        Launch.Content=trayLaunch.Text=view.Failed&&view.CanLaunch?"重新监控":"启动并解锁";
        Launch.IsEnabled=trayLaunch.Enabled=view.CanLaunch&&valid;
        Attach.IsEnabled=view.CanAttach&&valid&&config.WindowMode!=WindowMode.Exclusive;
        Stop.Visibility=view.CanEnd||commands.Pending&&commands.Busy?Visibility.Visible:Visibility.Collapsed;
        Stop.Content=view.Failed?"结束管理":view.Working?"取消":"停止管理";
        Stop.IsEnabled=!commands.Stopping&&!closing;
        path.IsEnabled=BrowseButton.IsEnabled=ScanButton.IsEnabled=view.CanEdit&&!Demo;
        args.IsEnabled=view.CanEdit;
        OptionsBar.IsHitTestVisible=!closing&&!view.Working&&ValidInput();
        HomeValue.Text=config.TargetFps+" FPS";
        RateVisibility.Text="游戏可见性   "+view.Visibility+"     ·     后台上限   "+view.Background;
        Footnote.Text=conflict?"保存冲突 · 请查看诊断":view.Failed?"核验已停止，未绕过权限检查。":
            !view.CanEdit?"会话期间路径和启动参数不可改。":config.WindowMode==WindowMode.Exclusive?
            "独占全屏仅可启动，不能接管。":!valid?"请先修正输入。":dirty?"等待保存…":"设置自动保存";
        DisplayInfo.Text=DiagLogger.RedactSensitivePaths(engine.DisplayStatus??"");
        if(!Demo&&!closing)
        {
            if(PendingTick==UiContract.Tick.None)poll.Stop();
            else if(!poll.IsEnabled)poll.Start();
        }
    }

    private bool ValidInput()=>UiContract.Integer(fps.Text,1,1000,out _);
    private void ExactChanged(object sender,TextChangedEventArgs e)
    {
        if(!ready||updating)return;
        Invalid.Visibility=ValidInput()?Visibility.Collapsed:Visibility.Visible;
        Render();
    }
    private void ExactBlur(object sender,RoutedEventArgs e){Trace("blur");Commit();}
    private void ExactKey(object sender,Microsoft.UI.Xaml.Input.KeyRoutedEventArgs e)
    {
        if(e.Key==Windows.System.VirtualKey.Escape)Target(config.TargetFps);
        else if(e.Key==Windows.System.VirtualKey.Enter)Commit();
        else return;
        e.Handled=true;
    }
    private void Commit()
    {
        if(!ready||updating||closing)return;
        if(UiContract.Integer(fps.Text,1,1000,out int value))Target(value);
        else Invalid.Visibility=Visibility.Visible;
    }
    private void Slide(object sender,RangeBaseValueChangedEventArgs e)
    {
        if(ready&&!updating)Target((int)e.NewValue);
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
        bool changed=commands.SetTarget(value);
        fps.Text=TargetValue.Text=value.ToString();
        Invalid.Visibility=Visibility.Collapsed;
        slider.Value=value;
        foreach(ToggleButton b in Choices.Children)b.IsChecked=(string)b.Tag==fps.Text;
        updating=false;
        Trace("target");
        if(ready&&(changed||dirty)){dirty=true;save.Stop();save.Start();}
        Render();
    }

    private void Status(string text,bool error,bool warn)
    {
        lastMessage=DiagLogger.RedactSensitivePaths(text??"");
        DetailText.Text=lastMessage;
        trayStatus.Text=lastMessage.Length>65?lastMessage[..64]+"…":lastMessage;
        Notice.Severity=error?InfoBarSeverity.Error:warn?InfoBarSeverity.Warning:InfoBarSeverity.Informational;
        Notice.Title=error?"错误":warn?"提示":"";
        Notice.Message=lastMessage.Length>48?lastMessage[..47]+"…":lastMessage;
        Notice.IsOpen=error||warn;
        if(conflict && !error && !warn)
        {
            Notice.Severity=InfoBarSeverity.Error;
            Notice.Title="配置未保存";
            Notice.Message=failure;
            Notice.IsOpen=true;
        }
        if(!Notice.IsOpen&&lastMessage.Length>0)ToolTipService.SetToolTip(StateLine,trayStatus.Text);
        Render();
        if(!error&&!warn&&lastMessage.Length>0&&!commands.Busy)
            Hint.Text=lastMessage.Length>24?lastMessage[..23]+"…":lastMessage;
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
        var previous=(config.MinimizeOnLaunch,config.MinimizeToTrayOnClose);
        config.MinimizeOnLaunch=Minimize.IsChecked==true;
        config.MinimizeToTrayOnClose=ToTray.IsChecked==true;
        SaveNow();
        if(conflict||!ValidInput())
        {
            (config.MinimizeOnLaunch,config.MinimizeToTrayOnClose)=previous;
            Minimize.IsChecked=config.MinimizeOnLaunch;
            ToTray.IsChecked=config.MinimizeToTrayOnClose;
        }
    }
    private void AutomationChanged(object sender,RoutedEventArgs e)
    {
        if(!ready||closing)return;
        commands.Cancel();
        bool previous=config.AutoAttach;
        config.AutoAttach=Auto.IsOn;
        if(!ValidInput()||!config.Save(out failure))
        {
            config.AutoAttach=previous;
            ready=false;
            Auto.IsOn=previous;
            ready=true;
            if(!ValidInput()){Nav.SelectedItem=NavRate;return;}
            conflict=true;
            Draft.Visibility=Visibility.Visible;
            Status(failure,true,false);
            return;
        }
        commands.Reset(true);
        paused=false;
        save.Stop();
        conflict=dirty=false;
        Draft.Visibility=Visibility.Collapsed;
        if(!conflict)Status(Auto.IsOn?"已启用自动接管":"自动接管已关闭",false,false);
    }
    private void Retry(object sender,RoutedEventArgs e)
    {
        if(editingOptions)Nav.SelectedItem=NavPerf;
        else if(conflict||dirty)SaveNow();
    }
    private void SaveNow()
    {
        save.Stop();
        dirty=true;
        config.LaunchArgs=args.Text.Trim();
        if(!ValidInput()){Render();return;}
        Trace("save-request");
        if(!config.Save(out failure))
        {
            conflict=true;
            Draft.Visibility=Visibility.Visible;
            Status(failure,true,false);
            Render();
            return;
        }
        if(conflict){Draft.Visibility=Visibility.Collapsed;Notice.IsOpen=false;}
        Trace("saved");
        dirty=conflict=false;
        Render();
    }
    private void KeepDraft(object sender,RoutedEventArgs e)
    {
        bool ok=config.PreserveDraft(out string result);
        Status(result,!ok,ok);
    }
    private void Quit()
    {
        if(closing||closed||modal)return;
        quitPending=false;
        Commit();
        if(!ValidInput()){Restore();Nav.SelectedItem=NavRate;fps.Focus(FocusState.Programmatic);return;}
        if(editingOptions&&!Prompt("未保存的设置","放弃未保存的显示和性能编辑并退出？"))return;
        if(dirty||config.LaunchArgs!=args.Text.Trim())SaveNow();
        if(conflict)
        {
            if(!Prompt("设置未保存",failure+"\n另存本次设置并退出？选择“否”返回编辑。"))return;
            bool ok=config.PreserveDraft(out string feedback);
            Forms.MessageBox.Show(feedback,"另存副本");
            if(!ok)return;
        }
        closing=true;RefreshLogs();
        poll.Stop();save.Stop();
        menu.Enabled=Nav.IsEnabled=false;
        queue.TryEnqueue(async ()=>{
            if(!await commands.ShutdownAsync())
            {
                closing=false;menu.Enabled=Nav.IsEnabled=true;Restore();Render();RefreshLogs();return;
            }
            SaveBounds();
            closed=true;
            Close();
        });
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
    private void ChooseFile(object sender,RoutedEventArgs e)
    {
        if(Demo)return;
        using var dialog=new Forms.OpenFileDialog{Filter="PetitPlanet.exe|PetitPlanet.exe"};
        modal=true;
        try { if(dialog.ShowDialog()==Forms.DialogResult.OK)Install(dialog.FileName); }
        finally
        {
            modal=false;
            if(quitPending&&engine.State==EngineState.GameExited&&engine.CloseAfterExit)Quit();
            else Render();
        }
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
    private bool Prompt(string title,string text)
    {
        Restore();
        return Forms.MessageBox.Show(text,title,Forms.MessageBoxButtons.YesNo,Forms.MessageBoxIcon.Warning,
            Forms.MessageBoxDefaultButton.Button2)==Forms.DialogResult.Yes;
    }
    private void InitTray()
    {
        menu.Items.Add(trayStatus);menu.Items.Add("显示主窗口",null,(_,_)=>Restore());
        trayLaunch.Click+=(_,_)=>StartSession(this,null);menu.Items.Add(trayLaunch);
        var quick=new Forms.ToolStripMenuItem("快捷切换帧率");
        foreach(int v in SessionCommands.Presets)quick.DropDownItems.Add(v+" FPS",null,(_,_)=>Target(v));
        menu.Items.Add(quick);menu.Items.Add("退出程序",null,(_,_)=>Quit());
        tray.Text=Title;tray.Icon=farm??System.Drawing.SystemIcons.Application;tray.ContextMenuStrip=menu;
        tray.DoubleClick+=(_,_)=>Restore();tray.Visible=true;
        System.Threading.SynchronizationContext.SetSynchronizationContext(
            new Microsoft.UI.Dispatching.DispatcherQueueSynchronizationContext(queue));
    }
}
