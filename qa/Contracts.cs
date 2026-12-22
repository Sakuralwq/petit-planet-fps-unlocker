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
    [System.Runtime.InteropServices.DllImport("user32.dll")]
    static extern IntPtr SendMessage(IntPtr h, uint msg, IntPtr wp, IntPtr lp);

    static void SessionMessages()
    {
        string path=Path.Combine(AppLifetime.TestRoot,"session.ini");
        typeof(AppConfig).GetProperty("ActiveConfigFilePath").SetValue(null,path,null);
        File.WriteAllText(path,"TargetFps=165");
        foreach(string input in new[]{"144",""})
        {
            string warning;
            var config=AppConfig.OpenShared(path,out warning);
            using(var form=new MainForm(config))
            {
                var h=form.Handle;
                const System.Reflection.BindingFlags flags=System.Reflection.BindingFlags.Instance|System.Reflection.BindingFlags.NonPublic;
                var number=(System.Windows.Forms.Control)typeof(MainForm).GetField("_numFps",flags).GetValue(form);
                var closing=typeof(MainForm).GetField("_closing",flags);
                // Represent an exit already pending. No dispatch to any other process.
                closing.SetValue(form,true);
                Test(SendMessage(h,0x11,IntPtr.Zero,IntPtr.Zero)!=IntPtr.Zero,"query permits shutdown during exit");
                SendMessage(h,0x16,IntPtr.Zero,IntPtr.Zero);
                closing.SetValue(form,false);
                number.Text=input;
                File.WriteAllText(path,"TargetFps=180");
                Test(SendMessage(h,0x11,IntPtr.Zero,IntPtr.Zero)!=IntPtr.Zero,"query ignores draft and conflict");
                SendMessage(h,0x16,IntPtr.Zero,IntPtr.Zero);
                Test(!form.IsDisposed && form.Enabled && !form.Visible && number.Text==input &&
                    form.Engine.State==EngineState.Idle && File.ReadAllText(path)=="TargetFps=180","cancel leaves form and external file intact");
                var before=Directory.GetFiles(AppLifetime.TestRoot,"session.ini.*.draft").Length;
                SendMessage(h,0x16,(IntPtr)1,IntPtr.Zero);
                var drafts=Directory.GetFiles(AppLifetime.TestRoot,"session.ini.*.draft");
                Test(form.Engine.State==EngineState.Disposed && File.ReadAllText(path)=="TargetFps=180","end releases engine without overwrite");
                Test(input=="" ? drafts.Length==before : drafts.Length==before+1 && File.ReadAllText(drafts[0]).Contains("TargetFps=144"),
                    "only valid input becomes draft");
            }
        }
    }
    static void InstanceGate()
    {
        string name;
        using(var sha=System.Security.Cryptography.SHA256.Create())
            name="PetitPlanetFpsUnlocker_SingleInstance_Mutex_ui_"+BitConverter.ToString(sha.ComputeHash(
                System.Text.Encoding.UTF8.GetBytes(Path.GetFullPath(AppLifetime.ConfigPath).ToUpperInvariant())));
        bool owner;
        using(new EventWaitHandle(false,EventResetMode.AutoReset,name))
        {
            using(var gate=AppLifetime.Acquire(out owner))
                Test(!owner && gate==null,"mutex type collision fails closed");
            EventWaitHandle leaked;
            Test(!EventWaitHandle.TryOpenExisting(name+"_Activate",out leaked),"activation handle released");
        }
        using(new Mutex(false,name+"_Activate"))
        using(var gate=AppLifetime.Acquire(out owner))
            Test(!owner && gate==null,"activation type collision fails closed");
        using(new Mutex(false,name))
        using(var gate=AppLifetime.Acquire(out owner))
            Test(!owner && gate==null,"missing activation channel fails closed");
        using(var activation=new EventWaitHandle(false,EventResetMode.AutoReset,name+"_Activate"))
        using(new Mutex(false,name))
        using(var gate=AppLifetime.Acquire(out owner))
            Test(!owner && gate!=null && activation.WaitOne(0),"existing instance notified");
        using(var gate=AppLifetime.Acquire(out owner))
        {
            Test(owner && gate!=null,"new owner after clean release");
            AppLifetime.Unlisten();
            gate.ReleaseMutex();
        }
    }
    [STAThread]
    static int Main()
    {
        try { Run(); LanguageTests.Run(); return 0; }
        catch(Exception ex){ Console.Error.WriteLine("FAIL "+ex.GetType().Name+": "+ex.Message); return 1; }
    }

    static void Run()
    {
        AppLifetime.Isolate(Path.Combine(Path.GetTempPath(),"qa4"));
        Test(UiContract.NextTick(EngineState.Idle,true,false,true)==UiContract.Tick.None,"conflict no discovery");
        Test(UiContract.NextTick(EngineState.MonitoringError,true,true,true)==UiContract.Tick.TrackExit,"conflict cleanup");
        Test(UiContract.NextTick(EngineState.GameExited,true,false,true)==UiContract.Tick.None,"exit stays blocked");
        Test(UiContract.NextTick(EngineState.Idle,true,true,false)==UiContract.Tick.None,"pause persists");
        Test(UiContract.NextTick(EngineState.Idle,true,false,false)==UiContract.Tick.Discover,"resume");
        Test(UiContract.NextTick(EngineState.Monitoring,false,true,true)==UiContract.Tick.Visibility,"refresh independent");
        // P2-01: visibility refresh compares untranslated state across all 5 locales over 60 simulated ticks.
        foreach(string locale in new[]{"zh-CN","en","zh-TW","ja","ko"})
        {
            var locCfg=new AppConfig { MainLanguage=locale };
            Localization.Use(locCfg);
            var vtStableVis=new UiContract.VisibilityTracker();
            vtStableVis.Observe(true,30,WindowVisibility.Visible);
            int rVis=0;
            for(int t=0;t<60;t++) if(vtStableVis.Observe(true,30,WindowVisibility.Visible)) rVis++;
            var vtStableHid=new UiContract.VisibilityTracker();
            vtStableHid.Observe(true,30,WindowVisibility.NotVisible);
            int rHid=0;
            for(int t=0;t<60;t++) if(vtStableHid.Observe(true,30,WindowVisibility.NotVisible)) rHid++;
            var vtSwitch=new UiContract.VisibilityTracker();
            vtSwitch.Observe(true,30,WindowVisibility.Visible);
            int rSw=0;
            for(int t=0;t<60;t++) if(vtSwitch.Observe(true,30,t<30?WindowVisibility.Visible:WindowVisibility.NotVisible)) rSw++;
            Test(rVis==0 && rHid==0 && rSw==1,"P2-01 visibility tracker 60s "+locale+" (vis="+rVis+" hid="+rHid+" sw="+rSw+")");
        }
        // P2-04: monitor selection tracks stable IDs across disconnect, plug-in, reorder, and empty list.
        var noIds = new System.Collections.Generic.List<string>();
        var noPrim = new System.Collections.Generic.List<bool>();
        Test(DisplayManager.ResolveMonitorIdIndex(new[] { "ID_A", "ID_B" }, new[] { true, false }, "ID_B") == 1, "P2-04 initial secondary monitor");
        Test(DisplayManager.ResolveMonitorIdIndex(new[] { "ID_C", "ID_B", "ID_A" }, new[] { false, false, true }, "ID_B") == 1, "P2-04 reorder keeps stable ID");
        Test(DisplayManager.ResolveMonitorIdIndex(new[] { "ID_A", "ID_C", "ID_B" }, new[] { true, false, false }, "ID_B") == 2, "P2-04 plug-in shifts index while keeping ID");
        Test(DisplayManager.ResolveMonitorIdIndex(new[] { "ID_A", "ID_C" }, new[] { true, false }, "ID_B") == -1, "P2-04 disconnected ID returns -1 without silent swap");
        Test(DisplayManager.ResolveMonitorIdIndex(noIds, noPrim, "ID_A") == -1, "P2-04 empty list returns -1");
        Test(DisplayManager.ResolveMonitorIdIndex(new[] { "ID_B", "ID_A" }, new[] { false, true }, "") == 1, "P2-04 empty preference selects primary");
        Localization.Use(new AppConfig());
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
        string journal=Path.Combine(AppLifetime.TestRoot,"invalid.dat");
        File.WriteAllText(journal,"corrupt");
        var guidance=new DisplayManager(journal).Recover();
        Test(guidance.Contains(@"%LOCALAPPDATA%\PetitPlanetFpsUnlocker\display-recovery.dat") &&
            guidance.Contains("备份") && !guidance.Contains(AppLifetime.TestRoot) &&
            File.ReadAllText(journal)=="corrupt","corrupt journal retained with actionable guidance");
        using(File.Open(journal,FileMode.Open,FileAccess.ReadWrite,FileShare.None))
            Test(new DisplayManager(journal).Recover().Contains("不可读"),"locked journal has safe fallback");
        InstanceGate();
        SessionMessages();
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
        // Priority Fix C: PendingOptionPatch merges only failed fields onto current trusted config and preserves unrelated saves.
        string p203 = Path.Combine(AppLifetime.TestRoot, "p203-patch.ini");
        typeof(AppConfig).GetProperty("ActiveConfigFilePath").SetValue(null, p203, null);
        File.WriteAllText(p203, "TargetFps=165\nMainLanguage=en\nAutoAttach=False\nAutoClose=True\nPriority=0\n");
        var cur = AppConfig.OpenShared(p203, out error);
        var failedAuto = cur.Snapshot();
        failedAuto.AutoClose = false;
        var patch = new PendingOptionPatch();
        patch.RecordAutomation(cur, failedAuto);
        // Scenario 1: Language switches (updates revision & MainLanguage) before retry.
        Test(cur.SaveLanguage(false, "ja", null, out error), "P2-03c scenario1 language save");
        AppConfig merged1;
        Test(patch.TryBuildCandidate(RetryTarget.Automation, cur, out merged1, out error) &&
            cur.SaveOptions(merged1, out error), "P2-03c scenario1 retry succeeds with new revision");
        var check1 = AppConfig.OpenShared(p203, out error);
        Test(check1.MainLanguage == "ja" && !check1.AutoClose && check1.TargetFps == 165,
            "P2-03c scenario1 preserves new language and applies retried AutoClose=False");
        patch.Clear(RetryTarget.Automation);
        // Scenario 2: Pending TargetFps=240 changed before retry, plus unrelated AutoAttach save doesn't clear patch.
        var failedAuto2 = cur.Snapshot();
        failedAuto2.AutoClose = true;
        patch.RecordAutomation(cur, failedAuto2);
        patch.RecordAutoAttach(true);
        patch.Clear(RetryTarget.AutoAttach);
        Test(patch.HasAutomation && patch.NextTarget == RetryTarget.Automation,
            "P2-03c unrelated save clear preserves pending Automation retry");
        cur.TargetFps = 240;
        AppConfig merged2;
        Test(patch.TryBuildCandidate(RetryTarget.Automation, cur, out merged2, out error) &&
            cur.SaveOptions(merged2, out error), "P2-03c scenario2 retry with pending TargetFps=240");
        var check2 = AppConfig.OpenShared(p203, out error);
        Test(check2.TargetFps == 240 && check2.AutoClose && check2.MainLanguage == "ja",
            "P2-03c scenario2 preserves pending TargetFps=240 and applies retried AutoClose=True");
        // Intra-group: Priority changed after AutoClose failed -> ClearGroupChanges preserves pending AutoClose; retrying AutoClose keeps Priority=1.
        patch.Clear(RetryTarget.Automation);
        var failedAuto3 = cur.Snapshot();
        failedAuto3.AutoClose = false;
        patch.RecordAutomation(cur, failedAuto3);
        var beforePri = cur.Snapshot();
        cur.Priority = 1;
        Test(cur.Save(out error), "P2-03c intra-group Priority=1 saved");
        patch.ClearGroupChanges(RetryTarget.Automation, beforePri, cur);
        Test(patch.HasAutomation && patch.NextTarget == RetryTarget.Automation,
            "P2-03c ClearGroupChanges preserves unresolved AutoClose when only Priority changed");
        AppConfig merged3;
        Test(patch.TryBuildCandidate(RetryTarget.Automation, cur, out merged3, out error) &&
            cur.SaveOptions(merged3, out error), "P2-03c intra-group retry AutoClose=False");
        var check3 = AppConfig.OpenShared(p203, out error);
        Test(!check3.AutoClose && check3.Priority == 1, "P2-03c intra-group retry keeps Priority=1");
        // Preferences intra-group: MinimizeOnLaunch fails -> MinimizeToTrayOnClose saved -> MinimizeOnLaunch remains pending.
        patch.Clear(RetryTarget.Automation);
        patch.RecordPreferences(cur.MinimizeOnLaunch, cur.MinimizeToTrayOnClose, !cur.MinimizeOnLaunch, cur.MinimizeToTrayOnClose);
        bool prevMinL = cur.MinimizeOnLaunch, prevMinT = cur.MinimizeToTrayOnClose;
        cur.MinimizeToTrayOnClose = !prevMinT;
        patch.ClearPreferencesChanges(prevMinL, prevMinT, cur.MinimizeOnLaunch, cur.MinimizeToTrayOnClose);
        Test(patch.HasPreferences, "P2-03c ClearPreferencesChanges preserves unresolved MinimizeOnLaunch");
        // Explicitly changing AutoClose itself clears pending AutoClose.
        patch.Clear(RetryTarget.Preferences);
        var failedAuto3b = cur.Snapshot();
        failedAuto3b.AutoClose = true;
        patch.RecordAutomation(cur, failedAuto3b);
        var beforeExplicit = cur.Snapshot();
        cur.AutoClose = true;
        patch.ClearGroupChanges(RetryTarget.Automation, beforeExplicit, cur);
        Test(!patch.HasAutomation, "P2-03c ClearGroupChanges clears field explicitly saved by user");
        // External edit on disk must still be rejected on retry with a NON-EMPTY pending patch.
        patch.Clear(RetryTarget.Automation);
        var failedAuto4 = cur.Snapshot();
        failedAuto4.AutoClose = !cur.AutoClose;
        patch.RecordAutomation(cur, failedAuto4);
        Test(patch.HasAutomation && patch.NextTarget == RetryTarget.Automation,
            "P2-03c external conflict test has non-empty pending Automation patch");
        const string externalContent = "TargetFps=300\nMainLanguage=ko\nAutoClose=True\nPriority=1\n";
        File.WriteAllText(p203, externalContent);
        AppConfig merged4;
        Test(patch.TryBuildCandidate(RetryTarget.Automation, cur, out merged4, out error) &&
            !merged4.AutoClose &&
            !cur.SaveOptions(merged4, out error) &&
            File.ReadAllText(p203) == externalContent &&
            AppConfig.OpenShared(p203, out error).TargetFps == 300,
            "P2-03c non-empty patch refuses overwrite and preserves exact external content");
        // ApplyAll merges two simultaneously pending groups and reports invalid group without dropping valid group.
        var multiPatch = new PendingOptionPatch();
        var baseCfg = cur.Snapshot();
        baseCfg.AutoClose = true;
        baseCfg.ReduceBackground = false;
        baseCfg.BackgroundFps = 30;
        baseCfg.TargetFps = 165;
        baseCfg.MainLanguage = "zh-CN";
        var failedAuto5 = baseCfg.Snapshot();
        failedAuto5.AutoClose = false;
        var failedBg5 = baseCfg.Snapshot();
        failedBg5.ReduceBackground = true;
        failedBg5.BackgroundFps = 45;
        multiPatch.RecordAutomation(baseCfg, failedAuto5);
        multiPatch.RecordBackground(baseCfg, failedBg5);
        var draftTarget = baseCfg.Snapshot();
        draftTarget.MainLanguage = "ja";
        draftTarget.TargetFps = 240;
        string invalidNotes;
        multiPatch.ApplyAll(draftTarget, out invalidNotes);
        Test(invalidNotes == null && !draftTarget.AutoClose && draftTarget.ReduceBackground &&
            draftTarget.BackgroundFps == 45 && draftTarget.MainLanguage == "ja" && draftTarget.TargetFps == 240,
            "PendingOptionPatch.ApplyAll merges two failed groups onto latest language and target FPS");
        var badBg = baseCfg.Snapshot();
        badBg.ReduceBackground = true;
        badBg.BackgroundFps = 1001;
        multiPatch.RecordBackground(baseCfg, badBg);
        var draftPartial = baseCfg.Snapshot();
        multiPatch.ApplyAll(draftPartial, out invalidNotes);
        Test(!string.IsNullOrEmpty(invalidNotes) && !draftPartial.AutoClose && draftPartial.BackgroundFps == 30,
            "PendingOptionPatch.ApplyAll reports invalid patch group while preserving valid group");
        // P2-2: LiveOptionEdits merges strictly per field without clobbering sibling pendingRetry patches.
        var p22Base = baseCfg.Snapshot();
        p22Base.ReduceBackground = true;
        p22Base.BackgroundFps = 30;
        p22Base.AutoClose = true;
        p22Base.Priority = 0;
        p22Base.CustomMode = true;
        p22Base.ChangeDesktop = false;
        p22Base.WindowMode = WindowMode.Windowed;
        p22Base.MonitorId = "MON_1";
        p22Base.Width = 1920;
        p22Base.Height = 1080;
        p22Base.Refresh = 60;
        var p22Patch = new PendingOptionPatch();
        var p22FailedBg = p22Base.Snapshot();
        p22FailedBg.ReduceBackground = false;
        p22Patch.RecordBackground(p22Base, p22FailedBg);
        var p22Draft = p22Base.Snapshot();
        p22Patch.ApplyAll(p22Draft, out invalidNotes);
        Test(invalidNotes == null && !p22Draft.ReduceBackground && p22Draft.BackgroundFps == 30,
            "P2-2 step1 pendingRetry sets ReduceBackground=False keeping BackgroundFps=30");
        var liveBg = new LiveOptionEdits();
        liveBg.EditBackgroundFps("45");
        liveBg.ApplyTo(p22Draft, out invalidNotes);
        Test(invalidNotes == null && !p22Draft.ReduceBackground && p22Draft.BackgroundFps == 45,
            "P2-2 same-group unfocused BackgroundFps=45 preserves pending ReduceBackground=False");
        // Same field explicitly edited again overrides queued BackgroundFps=45 with 60.
        var p22ReEditPatch = new PendingOptionPatch();
        var p22FailedBg2 = p22Base.Snapshot();
        p22FailedBg2.ReduceBackground = false;
        p22FailedBg2.BackgroundFps = 45;
        p22ReEditPatch.RecordBackground(p22Base, p22FailedBg2);
        var p22ReEditDraft = p22Base.Snapshot();
        p22ReEditPatch.ApplyAll(p22ReEditDraft, out invalidNotes);
        var liveBgSame = new LiveOptionEdits();
        liveBgSame.EditBackgroundFps("60");
        liveBgSame.ApplyTo(p22ReEditDraft, out invalidNotes);
        Test(invalidNotes == null && !p22ReEditDraft.ReduceBackground && p22ReEditDraft.BackgroundFps == 60,
            "P2-2 explicit edit to same field overrides queued BackgroundFps 45 -> 60");
        // Invalid live edit does not clobber queued BackgroundFps=45 or ReduceBackground=False.
        var p22BadDraft = p22Base.Snapshot();
        p22ReEditPatch.ApplyAll(p22BadDraft, out invalidNotes);
        var liveBgBad = new LiveOptionEdits();
        liveBgBad.EditBackgroundFps("1001");
        liveBgBad.ApplyTo(p22BadDraft, out invalidNotes);
        Test(!string.IsNullOrEmpty(invalidNotes) && !p22BadDraft.ReduceBackground && p22BadDraft.BackgroundFps == 45,
            "P2-2 invalid live BackgroundFps=1001 rejected without clobbering queued ReduceBackground=False or BackgroundFps=45");
        // Display group per-field merge (stub display validator to stay hardware-independent).
        LiveOptionEdits.DisplayValidator stubOk = (c, id, mode, custom, w, h, hz, desktop, pri, close, lower, bg) => {
            c.MonitorId = id; c.WindowMode = (WindowMode)mode; c.CustomMode = custom;
            c.Width = w; c.Height = h; c.Refresh = hz; c.ChangeDesktop = custom && desktop;
            return null;
        };
        LiveOptionEdits.DisplayValidator stubReject = (c, id, mode, custom, w, h, hz, desktop, pri, close, lower, bg) =>
            "不支持此显示模式，请检查尺寸和刷新率。";
        var dispPatch = new PendingOptionPatch();
        var dispFailed = p22Base.Snapshot();
        dispFailed.ChangeDesktop = true;
        dispPatch.RecordDisplay(p22Base, dispFailed);
        var dispDraft = p22Base.Snapshot();
        // Simulate already-merged Display pending state (independent of host monitor hardware IDs).
        dispDraft.ChangeDesktop = true;
        var liveDisp = new LiveOptionEdits();
        liveDisp.EditWidth("1280");
        liveDisp.ApplyTo(dispDraft, out invalidNotes, null, stubOk);
        Test(invalidNotes == null && dispDraft.ChangeDesktop && dispDraft.Width == 1280 && dispDraft.Height == 1080 && dispDraft.MonitorId == "MON_1",
            "P2-2 Display live Width=1280 preserves queued ChangeDesktop=True and untouched siblings");
        var dispBadDraft = p22Base.Snapshot();
        dispBadDraft.ChangeDesktop = true;
        var liveDispBad = new LiveOptionEdits();
        liveDispBad.EditWidth("abc");
        liveDispBad.ApplyTo(dispBadDraft, out invalidNotes, null, stubOk);
        Test(!string.IsNullOrEmpty(invalidNotes) && dispBadDraft.ChangeDesktop && dispBadDraft.Width == 1920,
            "P2-2 Display invalid Width leaves queued ChangeDesktop=True and Width=1920 intact");
        var dispRejectDraft = p22Base.Snapshot();
        dispRejectDraft.ChangeDesktop = true;
        var liveDispRej = new LiveOptionEdits();
        liveDispRej.EditWidth("1280");
        liveDispRej.ApplyTo(dispRejectDraft, out invalidNotes, null, stubReject);
        Test(!string.IsNullOrEmpty(invalidNotes) && dispRejectDraft.ChangeDesktop && dispRejectDraft.Width == 1920,
            "P2-2 Display validator rejection preserves queued ChangeDesktop=True and Width=1920");
        // Verify PendingOptionPatch.RecordDisplay stores only the changed ChangeDesktop field.
        Test(dispPatch.HasDisplay && dispPatch.NextTarget == RetryTarget.Display,
            "P2-2 PendingOptionPatch.RecordDisplay retains Display patch");
        // Automation group per-field merge.
        var autoPatch = new PendingOptionPatch();
        var autoFailed = p22Base.Snapshot();
        autoFailed.AutoClose = false;
        autoPatch.RecordAutomation(p22Base, autoFailed);
        var autoDraft = p22Base.Snapshot();
        autoPatch.ApplyAll(autoDraft, out invalidNotes);
        var liveAuto = new LiveOptionEdits();
        liveAuto.EditPriority(1);
        liveAuto.ApplyTo(autoDraft, out invalidNotes);
        Test(invalidNotes == null && !autoDraft.AutoClose && autoDraft.Priority == 1,
            "P2-2 Automation live Priority=1 preserves queued AutoClose=False");
        var autoBadDraft = p22Base.Snapshot();
        autoPatch.ApplyAll(autoBadDraft, out invalidNotes);
        var liveAutoBad = new LiveOptionEdits();
        liveAutoBad.EditPriority(9);
        liveAutoBad.ApplyTo(autoBadDraft, out invalidNotes);
        Test(!string.IsNullOrEmpty(invalidNotes) && !autoBadDraft.AutoClose && autoBadDraft.Priority == 0,
            "P2-2 Automation invalid Priority=9 preserves queued AutoClose=False and Priority=0");
        // ClearGroup clears only targeted group.
        var multiLive = new LiveOptionEdits();
        multiLive.EditBackgroundFps("50");
        multiLive.EditWidth("1280");
        multiLive.ClearGroup(RetryTarget.Background);
        Test(!multiLive.HasBackground && multiLive.HasDisplay,
            "LiveOptionEdits.ClearGroup clears only the target group");
        // P2-1 duplicate backup detection helper.
        string dupCfgPath = Path.Combine(AppLifetime.TestRoot, "dup-check.ini");
        typeof(AppConfig).GetProperty("ActiveConfigFilePath").SetValue(null, dupCfgPath, null);
        var dupA = p22Base.Snapshot();
        string dupFeedback, matchedName;
        Test(dupA.PreserveDraft(out dupFeedback), "P2-1 dup check creates initial draft");
        string savedDupFile = Directory.GetFiles(AppLifetime.TestRoot, "dup-check.ini.*.draft")[0];
        Test(dupA.MatchesExistingCopy(savedDupFile, out matchedName) && matchedName == Path.GetFileName(savedDupFile),
            "P2-1 MatchesExistingCopy detects identical existing draft");
        var dupB = p22Base.Snapshot();
        dupB.AutoClose = false;
        Test(!dupB.MatchesExistingCopy(savedDupFile, out matchedName) && matchedName == Path.GetFileName(savedDupFile),
            "P2-1 MatchesExistingCopy detects differing draft and reports prior filename");
        Test(!dupB.MatchesExistingCopy(Path.Combine(AppLifetime.TestRoot, "missing.draft"), out matchedName) && matchedName == null,
            "P2-1 MatchesExistingCopy handles missing file cleanly");
        string savedPathOut;
        Test(dupB.PreserveDraft(out dupFeedback, out savedPathOut) && !string.IsNullOrEmpty(savedPathOut) && File.Exists(savedPathOut) &&
            dupB.MatchesExistingCopy(savedPathOut, out matchedName) && matchedName == Path.GetFileName(savedPathOut),
            "P2-1 PreserveDraft returns savedPath matching MatchesExistingCopy for repeat-save deduplication");
        // LiveOptionEdits CustomMode toggle interactions with pending Display siblings.
        var customOffDraft = p22Base.Snapshot();
        customOffDraft.CustomMode = true;
        customOffDraft.ChangeDesktop = true;
        customOffDraft.Width = 1280;
        var liveCustomOff = new LiveOptionEdits();
        liveCustomOff.EditCustomMode(false);
        liveCustomOff.ApplyTo(customOffDraft, out invalidNotes, null, stubOk);
        Test(invalidNotes == null && !customOffDraft.CustomMode && !customOffDraft.ChangeDesktop && customOffDraft.Width == 1280,
            "P2-2 Display CustomMode true->false clears ChangeDesktop consistently while preserving queued Width");
        var customOnDraft = p22Base.Snapshot();
        customOnDraft.CustomMode = false;
        customOnDraft.ChangeDesktop = false;
        customOnDraft.WindowMode = WindowMode.FullWindow;
        LiveOptionEdits.DisplayValidator stubNeedWindow = (c, id, mode, custom, w, h, hz, desktop, pri, close, lower, bg) =>
            (custom && !desktop && (mode == 0 || mode == 3)) ? "请选择窗口或独占模式，或允许临时切换系统显示模式。" : null;
        var liveCustomOn = new LiveOptionEdits();
        liveCustomOn.EditCustomMode(true);
        liveCustomOn.ApplyTo(customOnDraft, out invalidNotes, null, stubNeedWindow);
        Test(!string.IsNullOrEmpty(invalidNotes) && !customOnDraft.CustomMode && customOnDraft.WindowMode == WindowMode.FullWindow,
            "P2-2 Display CustomMode false->true rejected for FullWindow without ChangeDesktop preserves queued fields");
        // v3 P2: Explicitly re-entering saved value clears ONLY that pending retry field; untouched siblings/no-edit/disabled stay queued.
        var p2v3Base = p22Base.Snapshot();
        p2v3Base.ReduceBackground = true;
        p2v3Base.BackgroundFps = 30;
        var p2v3Failed = p2v3Base.Snapshot();
        p2v3Failed.ReduceBackground = false;
        p2v3Failed.BackgroundFps = 45;
        var p2v3Patch = new PendingOptionPatch();
        p2v3Patch.RecordBackground(p2v3Base, p2v3Failed);
        // Plain blur / rollback (empty liveEdits) must NOT clear queued fields.
        Test(!p2v3Patch.ClearMatchingLiveFields(RetryTarget.Background, new LiveOptionEdits(), p2v3Base, p2v3Base, true, true) && p2v3Patch.HasBackground,
            "v3 P2 empty liveEdits (rollback/blur) keeps queued Background patch intact");
        // Disabled BackgroundFps control (includeBackgroundFps=false) must NOT clear queued BackgroundFps.
        var liveBgReenter = new LiveOptionEdits();
        liveBgReenter.EditBackgroundFps("30");
        Test(!p2v3Patch.ClearMatchingLiveFields(RetryTarget.Background, liveBgReenter, p2v3Base, p2v3Base, true, false) && p2v3Patch.HasBackground,
            "v3 P2 disabled BackgroundFps does not clear queued BackgroundFps");
        // Explicit re-entry of saved BackgroundFps=30 revokes queued 45 while preserving queued ReduceBackground=False.
        Test(p2v3Patch.ClearMatchingLiveFields(RetryTarget.Background, liveBgReenter, p2v3Base, p2v3Base, true, true) && p2v3Patch.HasBackground,
            "v3 P2 re-entering saved BackgroundFps=30 clears 45 but retains queued ReduceBackground=False");
        var p2v3Merged = p2v3Base.Snapshot();
        p2v3Patch.ApplyAll(p2v3Merged, out invalidNotes);
        Test(invalidNotes == null && !p2v3Merged.ReduceBackground && p2v3Merged.BackgroundFps == 30,
            "v3 P2 merged patch after revoking BackgroundFps applies ReduceBackground=False and keeps 30");
        // Re-entering saved ReduceBackground=True clears the final pending field (HasAny -> false).
        var liveLowerReenter = new LiveOptionEdits();
        liveLowerReenter.EditReduceBackground(true);
        Test(p2v3Patch.ClearMatchingLiveFields(RetryTarget.Background, liveLowerReenter, p2v3Base, p2v3Base, true, true) && !p2v3Patch.HasAny,
            "v3 P2 revoking final field clears HasAny to false");
        // Display group: revoking Width=1920 keeps queued Height/Refresh untouched; disabled custom dims skip clearing.
        var dispV3Base = p22Base.Snapshot();
        var hostMons = DisplayManager.Monitors();
        var hostMon = hostMons != null && hostMons.Count > 0 ? hostMons[0] : null;
        if (hostMon != null)
        {
            dispV3Base.MonitorId = hostMon.Id;
            dispV3Base.WindowMode = WindowMode.Windowed;
            dispV3Base.CustomMode = true;
            dispV3Base.ChangeDesktop = true;
            dispV3Base.Width = hostMon.Current.Width;
            dispV3Base.Height = hostMon.Current.Height;
            dispV3Base.Refresh = hostMon.Current.Hz;
        }
        else
        {
            dispV3Base.CustomMode = true;
            dispV3Base.Width = 1920;
            dispV3Base.Height = 1080;
        }
        var dispV3Failed = dispV3Base.Snapshot();
        dispV3Failed.Width = dispV3Base.Width == 1280 ? 1024 : 1280;
        dispV3Failed.ChangeDesktop = !dispV3Base.ChangeDesktop;
        var dispV3Patch = new PendingOptionPatch();
        dispV3Patch.RecordDisplay(dispV3Base, dispV3Failed);
        var liveWReenter = new LiveOptionEdits();
        liveWReenter.EditWidth(dispV3Base.Width.ToString());
        Test(!dispV3Patch.ClearMatchingLiveFields(RetryTarget.Display, liveWReenter, dispV3Base, dispV3Base, false, true),
            "v3 P2 Display disabled custom dims skip clearing queued Width");
        Test(dispV3Patch.ClearMatchingLiveFields(RetryTarget.Display, liveWReenter, dispV3Base, dispV3Base, true, true) && dispV3Patch.HasDisplay,
            "v3 P2 Display re-entering saved Width keeps queued ChangeDesktop sibling");
        if (hostMon != null)
        {
            var dispV3Merged = dispV3Base.Snapshot();
            dispV3Patch.ApplyAll(dispV3Merged, out invalidNotes);
            Test(invalidNotes == null && dispV3Merged.Width == dispV3Base.Width && dispV3Merged.ChangeDesktop == dispV3Failed.ChangeDesktop,
                "v3 P2 Display merged patch keeps saved Width and applies queued ChangeDesktop sibling");
        }
        // Revoking ChangeDesktop clears final Display pending field (HasDisplay -> false).
        var liveDeskReenter = new LiveOptionEdits();
        liveDeskReenter.EditChangeDesktop(dispV3Base.ChangeDesktop);
        Test(dispV3Patch.ClearMatchingLiveFields(RetryTarget.Display, liveDeskReenter, dispV3Base, dispV3Base, true, true) && !dispV3Patch.HasDisplay,
            "v3 P2 Display revoking final sibling clears HasDisplay to false");
    }
}
