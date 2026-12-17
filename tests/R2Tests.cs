using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace PetitPlanetFpsUnlocker.Tests
{
    internal static partial class SelfTests
    {
        private static void TestR2ImportReceipt()
        {
            TemporaryConfig(delegate(string legacy, string shared)
            {
                string message;
                File.WriteAllText(legacy,"TargetFps=240");
                File.Copy(legacy,shared);
                AppConfig.ImportLegacy(legacy,shared,out message);
                Assert(message!=null && File.Exists(shared+".import"),"Interrupted publication is repaired");
                var loaded=AppConfig.OpenShared(shared,out message);
                loaded.TargetFps=600;
                Assert(loaded.SaveShared(shared,out message),message);
                AppConfig.ImportLegacy(legacy,shared,out message);
                Assert(AppConfig.Load(shared,out message).TargetFps==600,"No conflict after receipt repair");
                File.WriteAllText(legacy,"TargetFps=144");
                bool conflict=false;
                try { AppConfig.ImportLegacy(legacy,shared,out message); } catch(IOException) { conflict=true; }
                Assert(conflict && File.ReadAllText(legacy)=="TargetFps=144" &&
                       AppConfig.Load(shared,out message).TargetFps==600,"New edit of legacy copy detected");
            });
        }

        private static void TestR2InterruptedStage()
        {
            TemporaryConfig(delegate(string legacy,string shared)
            {
                string message;
                File.WriteAllText(legacy,"TargetFps=90");
                File.WriteAllText(shared+".abandoned.tmp","TargetFps=1");
                AppConfig.ImportLegacy(legacy,shared,out message);
                Assert(File.ReadAllText(shared)=="TargetFps=90","Do not publish stale stage");
                File.WriteAllText(shared+".import","partial");
                AppConfig.ImportLegacy(legacy,shared,out message);
                Assert(message!=null && File.ReadAllText(shared+".import").Length==95,"Repair corrupt marker");
                Assert(File.ReadAllText(shared+".abandoned.tmp")=="TargetFps=1","Unowned temp left intact");
            });
        }

        private static void TestR2ConflictChoice()
        {
            string path=AppLifetime.ConfigPath, old=AppConfig.DefaultConfigFilePath, warning;
            Assert(AppLifetime.Isolated && path.StartsWith(AppLifetime.TestRoot) &&
                old.StartsWith(AppLifetime.TestRoot) && DiagLogger.GetLogFilePath().StartsWith(AppLifetime.TestRoot),
                "All paths must use test root");
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            File.WriteAllText(old,"TargetFps=120");
            File.WriteAllText(path,"TargetFps=240");
            bool cancel=false;
            try { AppConfig.LoadInteractive(_=>false,out warning); } catch(OperationCanceledException) { cancel=true; }
            Assert(cancel && !File.Exists(path+".import"),"Cancel creates no consent");
            int count=0;
            var selected=AppConfig.LoadInteractive(s=>{count++;return true;},out warning);
            Assert(count==1 && selected.TargetFps==240 && File.ReadAllText(old)=="TargetFps=120","Keep shared");
            Assert(AppConfig.Load(out warning).TargetFps==240,"Choice survives restart");
            var candidate=selected.Snapshot();
            candidate.BackgroundFps=11;
            File.WriteAllText(path,"TargetFps=60");
            Assert(!selected.SaveOptions(candidate,out warning) && selected.BackgroundFps==30,"Rejected settings not applied");
            Assert(candidate.PreserveDraft(out warning),"Save independent draft");
            var copies=Directory.GetFiles(Path.GetDirectoryName(path),"*.draft");
            Assert(copies.Length==1 && AppConfig.Load(copies[0],out warning).BackgroundFps==11 &&
                File.ReadAllText(path)=="TargetFps=60","Draft never overwrites external changes");
        }

        private static void TestR2StrictInput()
        {
            int result;
            foreach(var text in new[]{""," ","1.0","10,0"," 10","+120","-9","9999999999999999","0","1001","120 "})
                Assert(!UiContract.Integer(text,1,1000,out result),"Reject: "+text);
            foreach(var n in new[]{1,2,30,60,90,120,144,165,240,360,480,600,1000})
                Assert(UiContract.Integer(n.ToString(),1,1000,out result) && result==n,"Exact integer "+n);
            Assert(UiContract.Integer("32768",640,32768,out result) &&
                !UiContract.Integer("639",640,32768,out result) &&
                !UiContract.Integer("1",2,2000,out result),"Display limits");
        }

        private static void TestR2Projection()
        {
            foreach(EngineState state in Enum.GetValues(typeof(EngineState)))
            {
                bool running=state==EngineState.Monitoring;
                var view=SessionView.Map(state,true,true,false,running,false,30,100,WindowVisibility.NotVisible,30,144);
                Assert(!string.IsNullOrEmpty(view.Title),"State title "+state);
                Assert((view.Limit=="30 FPS")==running,"No stale limits in "+state);
                if(state==EngineState.MonitoringError) Assert(!view.CanLaunch&&!view.CanAttach&&view.CanEnd,"No implicit retry");
                if(running) Assert(!view.CanAttach && !view.CanLaunch && view.CanEnd && view.Background=="30 FPS" &&
                    view.Visibility=="不可见" && view.Pid=="100","Actual active summary");
            }
            var empty=SessionView.Map(EngineState.Idle,false,false,false,false,false,0,0,WindowVisibility.Unknown,0,1);
            Assert(!empty.CanLaunch && empty.CanAttach && empty.Pid=="—","Unconfigured");
            var busy=SessionView.Map(EngineState.Idle,true,true,true,false,false,240,0,WindowVisibility.Unknown,0,1);
            Assert(!busy.CanLaunch&&!busy.CanAttach&&busy.Working,"Busy disables duplicate actions");
            var noReadback=SessionView.Map(EngineState.Monitoring,true,true,false,true,false,0,10,WindowVisibility.Unknown,60,30);
            Assert(noReadback.Limit=="未核验" && noReadback.Background=="30 FPS","Do not invent a readback");
        }

        private static bool PumpTask(Task task)
        {
            return WaitUntil(delegate{Application.DoEvents();return task.IsCompleted;},3000) && !task.IsFaulted;
        }
        private static void TestR2Drain()
        {
            var wait=UiContract.DrainAsync(()=>true,90);
            Assert(!wait.IsCompleted && PumpTask(wait) && !wait.Result,"Asynchronous timeout");
            var ready=UiContract.DrainAsync(()=>false,90);
            Assert(ready.Result,"No needless wait");
        }
        private static void TestR2CancelledScan()
        {
            using(var engine=new FpsUnlockerEngine())
            using(var started=new ManualResetEvent(false))
            using(var release=new ManualResetEvent(false))
            {
                int applied=0;
                var commands=new SessionCommands(new AppConfig(),engine) {
                    Closed=()=>false, PathText=()=>"", Installed=_=>applied++, Status=(s,a,b)=>{}
                };
                var scan=commands.ScanAsync(false,()=>{started.Set();release.WaitOne(2000);return "late";});
                Assert(started.WaitOne(1000) && commands.Pending,"Scanner running");
                var close=commands.ShutdownAsync();
                Assert(!close.IsCompleted && !commands.ShutdownAsync().Result,"Duplicate exit suppressed");
                release.Set();
                Assert(PumpTask(scan)&&PumpTask(close)&&close.Result&&applied==0&&engine.State==EngineState.Disposed,
                    "Dismiss invalidated callback and dispose after drain");
            }
        }
        private static void TestR2LiteCloseState()
        {
            using(var engine=new FpsUnlockerEngine())
            {
                var commands=new SessionCommands(new AppConfig(),engine) { Closed=()=>false };
                var stop=commands.ShutdownAsync(false);
                Assert(PumpTask(stop) && stop.Result && engine.State==EngineState.Idle,
                    "FormClosed observes state before Lite disposes");
            }
        }
        private static void TestR2AsyncStop()
        {
            var backend=new FakeProcessBackend();
            using(var gate=new ManualResetEvent(false))
            using(var entered=new ManualResetEvent(false))
            using(var engine=new FpsUnlockerEngine(backend))
            using(var ui=new Form())
            {
                Assert(ui.Handle!=IntPtr.Zero,"Dispatcher ready");
                backend.BlockReadGate=gate;
                backend.ReadEnteredSignal=entered;
                engine.JoinTimeoutMs=350;
                string error;
                Assert(engine.StartGameAndUnlock(@"C:\FakeGame\PetitPlanet.exe","",out error),error);
                try
                {
                    Assert(entered.WaitOne(3000),"Fake worker blocked");
                    int requests=0;
                    bool timedOut=false, responsive=false;
                    var commands=new SessionCommands(new AppConfig(),engine) {
                        Closed=()=>false,
                        Status=(s,e,w)=>{ if(e && s.Contains("超时")) timedOut=true; else requests++; }
                    };
                    commands.Toggle();
                    commands.Toggle();
                    ui.BeginInvoke((Action)(()=>responsive=commands.Stopping));
                    Application.DoEvents();
                    Assert(responsive && requests==1,"UI processes messages while only one stop is in flight");
                    Assert(WaitUntil(delegate{Application.DoEvents();return timedOut&&!commands.Stopping;},2500),
                        "Timeout surfaced without freezing UI");
                    Assert(!backend.IsHandleClosed(backend.LastCreatedHandle),"Preserve worker ownership");
                    gate.Set();
                    Assert(WaitUntil(()=>!engine.IsRunning,2500),"Worker finished after release");
                    var close=commands.ShutdownAsync();
                    Assert(PumpTask(close)&&close.Result,"Exit after timeout");
                }
                finally { gate.Set(); }
            }
        }

        private static void TestR2ConflictRace()
        {
            string shared=AppLifetime.ConfigPath, legacy=AppConfig.DefaultConfigFilePath, message;
            File.WriteAllText(legacy,"TargetFps=360");
            File.WriteAllText(shared,"TargetFps=120");
            bool rejected=false;
            try
            {
                AppConfig.LoadInteractive(delegate(string text)
                {
                    File.WriteAllText(shared,"TargetFps=480");
                    return true;
                },out message);
            }
            catch(IOException){rejected=true;}
            Assert(rejected && File.ReadAllText(shared)=="TargetFps=480" && File.ReadAllText(legacy)=="TargetFps=360",
                "A concurrent change invalidates consent");
        }

        private static void TestR2OptionsInvalid()
        {
            var cfg=new AppConfig();
            using(var dialog=new OptionsForm(cfg,System.Drawing.SystemFonts.MessageBoxFont))
            {
                var number=(ExactNumber)dialog.Controls["WidthInput"];
                Assert(number!=null,"Stable settings ID");
                int value;
                foreach(var bad in new[]{"","0","640.2","70000","-50"})
                {
                    number.Text=bad;
                    Assert(!number.Read(out value) && cfg.Width==1920,"Reject without application: "+bad);
                }
            }
        }
    }
}
