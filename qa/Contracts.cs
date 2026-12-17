using System;
using System.IO;
using System.Threading;
using PetitPlanetFpsUnlocker;
class Contracts
{
    static void Test(bool ok,string name)
    {
        if(!ok)throw new Exception(name);
        Console.WriteLine("PASS "+name);
    }
    static void Main()
    {
        AppLifetime.Isolate(Path.Combine(Path.GetTempPath(),"qa4"));
        Test(UiContract.NextTick(EngineState.Idle,true,false,true)==UiContract.Tick.None,"conflict no discovery");
        Test(UiContract.NextTick(EngineState.MonitoringError,true,true,true)==UiContract.Tick.TrackExit,"conflict cleanup");
        Test(UiContract.NextTick(EngineState.GameExited,true,false,true)==UiContract.Tick.None,"exit stays blocked");
        Test(UiContract.NextTick(EngineState.Idle,true,true,false)==UiContract.Tick.None,"pause persists");
        Test(UiContract.NextTick(EngineState.Idle,true,false,false)==UiContract.Tick.Discover,"resume");
        Test(UiContract.NextTick(EngineState.Monitoring,false,true,true)==UiContract.Tick.Visibility,"refresh independent");
        foreach(WindowVisibility state in new[]{WindowVisibility.Visible,WindowVisibility.NotVisible})
        {
            var v=SessionView.Map(EngineState.Monitoring,true,true,false,true,false,30,1,state,30,30);
            Test(v.Visibility==(state==WindowVisibility.Visible?"可见":"不可见"),"30=30 "+state);
        }
        using(var engine=new FpsUnlockerEngine())
        {
            var c=new SessionCommands(new AppConfig(),engine);
            string input="old";
            bool installed=false;
            c.PathText=()=>input;
            c.Closed=()=>false;
            c.Installed=v=>installed=true;
            using(var gate=new ManualResetEventSlim()){
                var pending=c.ScanAsync(false,()=>{gate.Wait();return "stale";});
                input="new";
                c.Cancel();
                gate.Set();
                pending.Wait();
                Test(!installed&&!c.Busy,"stale scan rejected");
            }
        }
        string path=Path.Combine(AppLifetime.TestRoot,"replace.ini"),error;
        File.WriteAllText(path,"TargetFps=165");
        var draft=AppConfig.OpenShared(path,out error);
        draft.TargetFps=144;
        using(var locked=File.Open(path,FileMode.Open,FileAccess.Read,FileShare.Read))
            Test(!draft.SaveShared(path,out error),"replacement blocked");
        Test(File.ReadAllText(path)=="TargetFps=165"&&draft.TargetFps==144,"both values preserved");
        Test(draft.SaveShared(path,out error),"retry");
        string missing=Path.Combine(AppLifetime.TestRoot,"no-folder","settings.ini");
        typeof(AppConfig).GetProperty("ActiveConfigFilePath").SetValue(null,missing,null);
        Test(!draft.PreserveDraft(out error)&&draft.TargetFps==144&&!string.IsNullOrEmpty(error),"draft failure retains value");
        Directory.CreateDirectory(Path.GetDirectoryName(missing));
        Test(draft.PreserveDraft(out error)&&File.ReadAllText(Directory.GetFiles(Path.GetDirectoryName(missing),"*.draft")[0]).Contains("TargetFps=144"),"draft retry verified");
    }
}
