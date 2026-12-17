using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;
using Microsoft.Win32.SafeHandles;

namespace PetitPlanetFpsUnlocker.Tests
{
    internal static partial class SelfTests
    {
        private static void TestRegions()
        {
            var screens = new List<Rectangle> { new Rectangle(-1280,-100,1280,1024), new Rectangle(100,0,2560,1440) };
            var above = new List<Rectangle>();
            var r = new Rectangle(-100,10,300,200);
            AssertEqual(WindowVisibility.Visible,Occlusion.Evaluate(r,screens,above),"Negative monitor");
            above.Add(screens[0]);
            AssertEqual(WindowVisibility.Visible,Occlusion.Evaluate(r,screens,above),"Other screen exposed");
            above.Add(new Rectangle(100,0,99,320));
            AssertEqual(WindowVisibility.Visible,Occlusion.Evaluate(r,screens,above),"One physical pixel column still visible");
            above.Add(new Rectangle(199,10,1,200));
            AssertEqual(WindowVisibility.NotVisible,Occlusion.Evaluate(r,screens,above),"Union covers both screens");
            above.Clear();
            AssertEqual(WindowVisibility.NotVisible,Occlusion.Evaluate(new Rectangle(1,0,98,10),screens,above),"Monitor gap");
            AssertEqual(WindowVisibility.NotVisible,Occlusion.Evaluate(new Rectangle(9999,0,10,10),screens,above),"Offscreen");
            AssertEqual(WindowVisibility.Unknown,Occlusion.Evaluate(new Rectangle(int.MaxValue,0,10,2),screens,above),"Overflow");
            AssertEqual(WindowVisibility.Unknown,Occlusion.Evaluate(r,new List<Rectangle>(),above),"Missing topology");
        }

        private sealed class ProbeForm : Form
        {
            internal bool Passive { get; set; }
            protected override CreateParams CreateParams
            {
                get
                {
                    var cp = base.CreateParams;
                    if (Passive) cp.ExStyle |= 0x08000000; // WS_EX_NOACTIVATE
                    return cp;
                }
            }
            protected override bool ShowWithoutActivation { get { return Passive; } }
            internal void Rebuild() { RecreateHandle(); }
            internal ProbeForm()
            {
                Text = "PetitPlanet · controlled window";
                StartPosition = FormStartPosition.Manual;
                FormBorderStyle = FormBorderStyle.None;
                TopMost = true;
                var area = Screen.PrimaryScreen.WorkingArea;
                Bounds = new Rectangle(area.Left+60,area.Top+80,176,96);
                BackColor = Color.SteelBlue;
            }
        }

        internal static int WindowProbe(string key)
        {
            IntPtr module = LoadLibraryW(Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"UnityPlayer.dll"));
            if (module == IntPtr.Zero) return 2;
            try
            {
                using (var window = new ProbeForm { Passive=true })
                using (var stop = EventWaitHandle.OpenExisting(key+"_stop"))
                {
                    window.Show();
                    EventWaitHandle ready;
                    if (EventWaitHandle.TryOpenExisting(key+"_-1",out ready))
                        using(ready) ready.Set();
                    var timer = Stopwatch.StartNew();
                    int last = int.MinValue;
                    while (timer.Elapsed.TotalMinutes < 15)
                    {
                        Application.DoEvents();
                        int value = Marshal.ReadInt32(module,0x2010);
                        if (value != last && value > 0)
                        {
                            using (var observed = EventWaitHandle.OpenExisting(key+"_"+value)) observed.Set();
                            last = value;
                        }
                        if (stop.WaitOne(5)) return 0;
                    }
                    return 3;
                }
            }
            finally { FreeLibrary(module); }
        }

        private static bool PumpUntil(Func<bool> done, int timeout)
        {
            var time = Stopwatch.StartNew();
            do
            {
                Application.DoEvents();
                if (done()) return true;
                Thread.Sleep(2);
            } while (time.ElapsedMilliseconds < timeout);
            return done();
        }

        private static void PumpFor(int ms) { PumpUntil(() => false,ms); }
        [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
        [DllImport("user32.dll")] private static extern bool ShowWindowAsync(IntPtr hwnd, int command);
        [DllImport("user32.dll")] private static extern bool SetWindowPos(IntPtr hwnd, IntPtr after, int x, int y, int w, int h, uint flags);

        private static void TestWindows()
        {
            string root = Path.Combine(Path.GetTempPath(),Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(root);
            string path = Path.Combine(root,"PetitPlanet.exe");
            string key = "v5_"+Guid.NewGuid().ToString("N");
            string log = Environment.GetEnvironmentVariable("PP_V5_EVIDENCE");
            if (string.IsNullOrEmpty(log)) log = root;
            try
            {
                PrepareProbe(path);
                File.WriteAllBytes(Path.Combine(root,"UnityPlayer.dll"),BuildLoadableFixture());
                using (var stop = new EventWaitHandle(false,EventResetMode.ManualReset,key+"_stop"))
                using (var normal = new EventWaitHandle(false,EventResetMode.ManualReset,key+"_120"))
                using (var low = new EventWaitHandle(false,EventResetMode.ManualReset,key+"_30"))
                using (var updated = new EventWaitHandle(false,EventResetMode.ManualReset,key+"_240"))
                using (var cover = new ProbeForm {BackColor=Color.DimGray})
                using (var e = new FpsUnlockerEngine { Options = new AppConfig { ReduceBackground=true, BackgroundFps=30 } })
                using (var csv = new StreamWriter(Path.Combine(log,"latency.csv")) { AutoFlush=true })
                using (var matrix = new StreamWriter(Path.Combine(log,"visibility-matrix.csv")) { AutoFlush=true })
                {
                    csv.WriteLine("scenario,direction,t0,t1,t2,t3,t4,frequency,success,reason");
                    matrix.WriteLine("utc,scenario,expected,confirmed,visibility,reason,passed");
                    e.TargetFps = 120;
                    string error;
                    bool confirm;
                    string args = ProbeArgs("--window-probe",key);
                    Assert(!e.StartGameAndUnlock(path,args,false,out confirm,out error) && confirm,"Protected probe confirmation");
                    e.Options = new AppConfig { ReduceBackground=false, BackgroundFps=17 };
                    Assert(e.StartGameAndUnlock(path,args,true,out confirm,out error),error);
                    Assert(e.SessionBackground==30,"Confirmation retained the original settings");
                    try
                    {
                        Assert(PumpUntil(()=>normal.WaitOne(0)&&e.Tracker!=null&&e.Tracker.State==WindowVisibility.Visible,5000),
                            "Initial window "+e.State+" "+(e.Tracker==null?"no tracker":e.Tracker.Reason));
                        var tracker = e.Tracker;
                        var hwnd = DisplayManager.GameWindow(e.ActivePid,ProcessStart(e.ActivePid));
                        Assert(hwnd!=IntPtr.Zero && tracker.HookCount==7+tracker.CoverHookCount,"Hook and target");
                        Action<string,int> check = (scenario,expected) => {
                            bool ok = PumpUntil(()=>e.EffectiveFps==expected,1500);
                            matrix.WriteLine(string.Join(",",DateTime.UtcNow.ToString("o"),scenario,expected,e.EffectiveFps,tracker.State,tracker.Reason,ok));
                            Assert(ok,scenario+" actual "+e.EffectiveFps+" "+tracker.State+" "+tracker.Reason+" callbacks="+tracker.Events);
                        };
                        Rectangle full = cover.Bounds;
                        var partial = new Rectangle(full.X+1,full.Y,full.Width,full.Height);
                        cover.Bounds=partial;
                        cover.Show();
                        cover.Activate();
                        tracker.TraceWindow = cover.Handle;
                        PumpFor(140);
                        check("one-pixel",120);
                        Assert(tracker.CoverHookCount>0 && tracker.HookCount==7+tracker.CoverHookCount,
                            "All global, target and upper-window location hooks registered");
                        Assert(!low.WaitOne(0),"Partial visibility never reduces FPS");
                        int failures = 0;
                        for(int i=0;i<64;i++)
                        {
                            bool down = i%2==0;
                            EventWaitHandle observed = down ? low : normal;
                            PumpFor(60);
                            observed.Reset();
                            Interlocked.Exchange(ref tracker.LocationTick,0);
                            long start = Stopwatch.GetTimestamp();
                            cover.Bounds = down ? full : partial;
                            bool ok = PumpUntil(()=>observed.WaitOne(0) && e.EffectiveFps==(down?30:120),1300);
                            long end = Stopwatch.GetTimestamp();
                            csv.WriteLine(string.Join(",","move-"+i,down?"lower":"restore",start,Interlocked.Read(ref tracker.LocationTick),tracker.Decided,
                                e.LastVisibilityWork,end,Stopwatch.Frequency,ok,tracker.Reason));
                            if (!ok)
                            {
                                failures++;
                                check("move-"+i,down?30:120);
                                break;
                            }
                        }
                        Assert(failures==0,"Controlled child saw each change");
                        Console.WriteLine("Controlled windows target={0} cover={1} foregroundIsChild={2}",hwnd,cover.Handle,GetForegroundWindow()==hwnd);
                        Assert(GetForegroundWindow()!=hwnd,"Re-exposed child does not require input focus");
                        check("unfocused",120);
                        low.Reset();
                        for (int i=0;i<50;i++) { cover.Left=full.Left+1+i; PumpFor(3); }
                        PumpFor(100);
                        Assert(!low.WaitOne(0),"No false lowering while dragging across partial visibility");
                        check("partial-drag",120);
                        cover.Bounds=full;
                        check("full",30);
                        e.TargetFps=240;
                        PumpFor(90);
                        check("new-target-while-hidden",30);
                        cover.Left++;
                        Assert(PumpUntil(()=>updated.WaitOne(0),1200),"Restore most recent target");
                        check("reveal-while-dragging",240);
                        e.TargetFps=120;
                        check("manual-update",120);
                        for(int i=0;i<50;i++) { cover.Bounds=i%2==0?full:partial; PumpFor(5); }
                        PumpFor(120);
                        check("rapid-50",120);
                        cover.Bounds=full;
                        check("covered-again",30);
                        cover.Opacity=0.5;
                        check("transparent",120);
                        cover.Opacity=1;
                        using (var shape = new Region(new Rectangle(0,0,full.Width-2,full.Height)))
                        {
                            cover.Region = shape.Clone();
                            PumpFor(100);
                            check("custom-shape",120);
                            cover.Region = null;
                        }
                        using (var ellipse = new System.Drawing.Drawing2D.GraphicsPath())
                        {
                            ellipse.AddEllipse(cover.ClientRectangle);
                            cover.Region = new Region(ellipse);
                            PumpFor(150);
                            check("rounded-cutouts",120);
                            cover.Region = null;
                        }
                        using(var second = new ProbeForm())
                        {
                            cover.Bounds=new Rectangle(full.Left,full.Top,full.Width/2,full.Height);
                            second.Bounds=new Rectangle(full.Left+full.Width/2,full.Top,full.Width/2,full.Height);
                            second.Show();
                            check("union",30);
                            second.Close();
                            check("upper-close",120);
                        }
                        cover.Bounds=full;
                        cover.WindowState=FormWindowState.Maximized;
                        check("maximized",30);
                        cover.WindowState=FormWindowState.Normal;
                        cover.Left=full.Right+10;
                        check("adjacent",120);
                        cover.Bounds=full;
                        check("full-before-minimize",30);
                        cover.WindowState=FormWindowState.Minimized;
                        check("upper-minimized",120);
                        cover.WindowState=FormWindowState.Normal;
                        cover.Hide();
                        ShowWindowAsync(hwnd,6);
                        check("minimized",30);
                        ShowWindowAsync(hwnd,4);
                        check("restore-no-focus",120);
                        ShowWindowAsync(hwnd,0);
                        check("hidden",30);
                        ShowWindowAsync(hwnd,4);
                        check("shown",120);
                        Assert(SetWindowPos(hwnd,IntPtr.Zero,-20000,-20000,0,0,0x15),"Move controlled window off screen");
                        check("off-screen",30);
                        Assert(SetWindowPos(hwnd,IntPtr.Zero,full.Left,full.Top,0,0,0x15),"Return to primary monitor");
                        check("return-to-monitor",120);
                        using (var signal=new AutoResetEvent(false))
                        using (var fallback=new WindowVisibilityTracker(e.ActivePid,99,signal,true))
                        {
                            Assert(PumpUntil(()=>fallback.State==WindowVisibility.Visible,2000),"Fallback starts");
                            Assert(fallback.HookCount==0,"No WinEvent hook in fallback test");
                            for (int i=0;i<3;i++)
                            {
                                var clock=Stopwatch.StartNew();
                                cover.Bounds=full;
                                cover.Show();
                                Assert(PumpUntil(()=>fallback.State==WindowVisibility.NotVisible,2000),"Lost event compensated");
                                Console.WriteLine("Fallback only lower ms="+clock.ElapsedMilliseconds);
                                clock.Restart();
                                cover.Hide();
                                Assert(PumpUntil(()=>fallback.State==WindowVisibility.Visible,2000),"Lost reveal compensated");
                                Console.WriteLine("Fallback only restore ms="+clock.ElapsedMilliseconds);
                            }
                        }
                        check("final-visible",120);
                        stop.Set();
                        Assert(PumpUntil(()=>e.State==EngineState.GameExited,4000) && tracker.HookCount==0 && e.Tracker==null,"Unhook on exit");
                    }
                    finally { stop.Set(); PumpUntil(()=>!e.IsRunning,3000); }
                }
            }
            finally { TryDeleteDirectory(root); }
        }

        private static void TestRenderers()
        {
            using (var process=Process.GetCurrentProcess())
            using (var scene=new WindowScene((uint)process.Id))
            using (var missing=new WindowScene(uint.MaxValue))
            using (var a=new ProbeForm {Passive=true})
            using (var b=new ProbeForm {Passive=true})
            {
                AssertEqual(WindowVisibility.Unknown,missing.Read(),"No window must not imply hidden");
                a.Show();
                b.Left+=250;
                b.Show();
                PumpFor(100);
                AssertEqual(WindowVisibility.Visible,scene.Read(),"Multiple renderers");
                a.Hide();
                PumpFor(80);
                AssertEqual(WindowVisibility.Visible,scene.Read(),"One visible renderer is sufficient");
                IntPtr original=b.Handle;
                b.Rebuild();
                PumpFor(100);
                Assert(b.Handle!=original && scene.Read()==WindowVisibility.Visible,"Recreated renderer detected");
                Console.WriteLine("Recreated HWND {0} -> {1}, exposed second renderer",original,b.Handle);
            }
        }

        private static void TestVisibilityDenial()
        {
            using (var process=Process.GetCurrentProcess())
            using (var window=new ProbeForm {Passive=true})
            {
                window.Show();
                var b=new FakeProcessBackend { NextProcessId=(uint)process.Id };
                using (var e=new FpsUnlockerEngine(b){Options=new AppConfig {ReduceBackground=true,BackgroundFps=30}})
                {
                    e.FpsPollIntervalMs=1000;
                    e.TargetFps=30;
                    string error;
                    Assert(e.StartGameAndUnlock(@"C:\Fake\PetitPlanet.exe","",out error),error);
                    Assert(PumpUntil(()=>e.EffectiveFps==30 && e.Tracker!=null && e.Tracker.State==WindowVisibility.Visible,3000),"Visible at cap");
                    var tracker=e.Tracker;
                    window.Hide();
                    Assert(PumpUntil(()=>tracker.State==WindowVisibility.NotVisible,2000),"Real hide signal");
                    e.TargetFps=120;
                    PumpFor(120);
                    Assert(b.WriteCallCount==1 && e.EffectiveFps==30,"Equal limit no-op");
                    Console.WriteLine("No-op hidden request 30 -> 120 at cap 30, extra writes=0");
                    int calls=0;
                    e.ElapsedForTest=()=>85047;
                    b.QueryOverride=delegate {
                        Interlocked.Increment(ref calls);
                        return ModuleResult.Fail(ModuleState.EnumerationFailed,"EnumProcessModulesEx",5);
                    };
                    window.Show();
                    Assert(PumpUntil(()=>e.State==EngineState.MonitoringError,2000),"Denied on reveal");
                    int count=tracker.Calculations;
                    b.CurrentMemoryFps=60;
                    window.Hide();
                    window.Show();
                    e.TargetFps=360;
                    PumpFor(150);
                    Assert(calls==1 && tracker.HookCount==0 && e.Tracker==null && tracker.Calculations==count &&
                        b.WriteCallCount==1 && b.CurrentMemoryFps==60 && !e.CanRetryMonitoring && e.EffectiveFps==0,
                        "No stale work or write after denial");
                    Console.WriteLine("Denied with visibility active, error=5 queries={0} writesAfterFault=0 hooks={1}",calls,tracker.HookCount);
                }
            }
        }

        private static void TestLateRequests()
        {
            foreach (bool close in new[]{false,true})
            using (var entered=new ManualResetEvent(false))
            using (var release=new ManualResetEvent(false))
            {
                var b=new FakeProcessBackend();
                using (var e=new FpsUnlockerEngine(b))
                {
                    b.OnValidate=delegate {entered.Set();release.WaitOne(5000);};
                    bool cancelled=false,ok=false;
                    string token=null,error=null;
                    var thread=new Thread(()=>ok=e.StartLaunchAttempt(@"C:\Fake\PetitPlanet.exe","",null,
                        out token,out error,new AppConfig(),()=>cancelled));
                    thread.Start();
                    try
                    {
                        Assert(entered.WaitOne(2000),"Validation barrier");
                        if (close) e.Dispose(); else cancelled=true;
                    }
                    finally { release.Set(); }
                    Assert(thread.Join(3000) && !ok && b.CreateProcessCallCount==0 && e.Tracker==null,"Cancellation before process creation");
                }
                entered.Reset();
                release.Reset();
                using (var form=new MainForm(new AppConfig {AutoAttach=true,GamePath=""}))
                {
                    Assert(form.Handle!=IntPtr.Zero,"Real UI context");
                    int calls=0;
                    SessionCommands.FindCandidate find=delegate(out string error,out ModuleResult failure) {
                        Interlocked.Increment(ref calls);
                        entered.Set();
                        release.WaitOne(5000);
                        error="stale candidate";
                        failure=new ModuleResult();
                        return null;
                    };
                    var pending=form.DiscoverAsync(false,false,find,null);
                    try
                    {
                        Assert(entered.WaitOne(2000),"Discovery barrier");
                        Assert(form.DiscoverAsync(true,false,find,null).IsCompleted,"Repeat ignored");
                        if (close) form.Dispose();
                        else
                        {
                            var input=(TextBox)form.GetType().GetField("_txtGamePath",
                                System.Reflection.BindingFlags.NonPublic|System.Reflection.BindingFlags.Instance).GetValue(form);
                            input.Text=@"C:\Replaced\PetitPlanet.exe";
                        }
                    }
                    finally { release.Set(); }
                    Assert(PumpUntil(()=>pending.IsCompleted,2500) && !pending.IsFaulted && calls==1,"Late result discarded");
                    if (!close)
                        foreach (Control item in form.Controls) Assert(!item.Text.Contains("stale candidate"),"Old path result leaked");
                }
            }
        }

        private static long ProcessStart(uint pid)
        {
            using (var process = Process.GetProcessById((int)pid)) return process.StartTime.ToFileTimeUtc();
        }

        private static void TestCapabilities()
        {
            int calls=0;
            uint access=0;
            ModuleResult failure;
            var game=new GameCandidate { Pid=777,Created=1 };
            var rejected=GameDiscovery.OpenCandidate(game,out failure,delegate(uint rights,bool inherit,uint id,out int error) {
                calls++; access=rights; error=5; return IntPtr.Zero;
            });
            Assert(rejected==IntPtr.Zero && calls==1 && (access&0x200)==0 && failure.State==ModuleState.AccessDenied,
                "No setter right or fallback on denied core");
            string path=Path.Combine(Path.GetTempPath(),Guid.NewGuid()+".dat");
            using (var owner=Process.GetCurrentProcess())
            {
                uint pid=(uint)owner.Id;
                long start=owner.StartTime.ToFileTimeUtc();
                var display=new DisplayManager(path);
                calls=0;
                display.OpenPriority=(mask,inherit,id)=> {
                    calls++; access=mask; return new SafeProcessHandle(IntPtr.Zero,true);
                };
                display.Apply(new AppConfig(),pid,start,owner.Handle,IntPtr.Zero,true);
                Assert(calls==0 && display.Restore(owner.Handle)==null,"Default uses no optional capability");
                var initial=owner.PriorityClass;
                try
                {
                    owner.PriorityClass=ProcessPriorityClass.Normal;
                    var config=new AppConfig {Priority=-1};
                    Assert(display.Apply(config,pid,start,owner.Handle,IntPtr.Zero,true).Contains("失败") &&
                        calls==1 && access==0x101200 && display.Restore(owner.Handle)==null,"Optional failure isolated");
                    owner.Refresh();
                    AssertEqual(ProcessPriorityClass.Normal,owner.PriorityClass,"No priority change");
                    bool refused=false;
                    try { display.Apply(config,pid,start-1,owner.Handle,IntPtr.Zero,true); }
                    catch(IOException){refused=true;}
                    Assert(refused && calls==1,"Recycled PID cannot request setter");
                    display=new DisplayManager(path);
                    display.Apply(config,pid,start,owner.Handle,IntPtr.Zero,true);
                    display.SetPriority=(h,value)=>false;
                    Assert(display.Restore(owner.Handle).Contains("保留")&&File.Exists(path),"Failed priority restore retains evidence");
                }
                finally {owner.PriorityClass=initial;File.Delete(path);}
            }
        }

        private static void TestRequest()
        {
            foreach(bool cancel in new[]{false,true})
            using(var entered=new ManualResetEvent(false))
            using(var resume=new ManualResetEvent(false))
            {
                var backend=new FakeProcessBackend();
                var options=new AppConfig {BackgroundFps=30,ReduceBackground=true};
                using(var engine=new FpsUnlockerEngine(backend){Options=options})
                {
                    bool cancelled=false,ok=false;
                    string identity=null,error=null;
                    backend.OnCreateProcessCallback=delegate {entered.Set();resume.WaitOne(4000);};
                    var start=new Thread(()=>ok=engine.StartLaunchAttempt(@"C:\Fake\PetitPlanet.exe","",null,
                        out identity,out error,options,()=>cancelled));
                    start.Start();
                    try
                    {
                        Assert(entered.WaitOne(2000),"In-flight request reached barrier");
                        options.BackgroundFps=12;
                        options.ReduceBackground=false;
                        engine.TargetFps=240;
                        cancelled=cancel;
                    }
                    finally {resume.Set();}
                    Assert(start.Join(3000),"Operation completed");
                    if(cancel) Assert(!ok && backend.WriteCallCount==0 && backend.IsHandleClosed(backend.LastCreatedHandle),"Late completion released");
                    else Assert(ok && WaitUntil(()=>engine.EffectiveFps==240,2500) && engine.SessionBackground==30,
                        "Live target but original options");
                }
            }
        }

        private static void TestAbandon()
        {
            var b=new FakeProcessBackend();
            b.CheckProcessStatusFunc=h=>ProcessCheckStatus.CheckFailed;
            using(var e=new FpsUnlockerEngine(b){Options=new AppConfig {AutoClose=true}})
            {
                int exits=0;
                e.GameExited+=()=>exits++;
                string error,key;
                Assert(e.StartGameAndUnlock(@"C:\Fake\PetitPlanet.exe","",out error),error);
                Assert(WaitUntil(()=>e.State==EngineState.MonitoringError,2500) && !e.CheckTrackedProcessExited(),"Cannot confirm exit");
                b.ProcessExited=true;
                Assert(!e.CheckTrackedProcessExited(),"No proof without original handle");
                Assert(e.EndFailedManagement(out key) && key!=null && exits==0 && !e.CloseAfterExit &&
                    e.State==EngineState.UserStopped,"User stops, no game exit");
                b.AlreadyRunningResult=RunningInstanceCheckResult.AlreadyRunning;
                Assert(!e.StartGameAndUnlock(@"C:\Fake\PetitPlanet.exe","",out error)&&b.CreateProcessCallCount==1,"Duplicate check remains");
            }
        }
    }
}
