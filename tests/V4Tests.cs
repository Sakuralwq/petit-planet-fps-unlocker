using System.Diagnostics;
using System;
using System.IO;
using System.Text;
using System.Runtime.InteropServices;
using System.Threading;

namespace PetitPlanetFpsUnlocker.Tests
{
    public static class ControlledProbe
    {
        public static int Run(string[] args)
        {
            if (args.Length == 2 && args[0] == "--window-probe") return SelfTests.WindowProbe(args[1]);
            if (args.Length != 2 || (args[0] != "--fps-probe" && args[0] != "--other-module-probe")) return 4;
            return SelfTests.RunFpsProbe(args[1], args[0] == "--other-module-probe");
        }
    }

    internal static partial class SelfTests
    {
        private sealed class ModuleFixture : ModuleQuery
        {
            internal string Case;
            internal int Calls, Snapshots, Closed;
            internal ModuleResult Execute(string test)
            {
                Case = test;
                Calls = 0;
                var result = Query(new IntPtr(42), 17, "UnityPlayer.dll");
                if (result.State != ModuleState.Found)
                    Assert(result.Base == IntPtr.Zero && result.Size == 0, "No partial address " + test);
                return result;
            }

            internal override int? Enumerate(IntPtr p, IntPtr[] items, out uint bytes)
            {
                Calls++;
                if (Case.StartsWith("snap")) throw new EntryPointNotFoundException();
                bytes = (uint)(2 * IntPtr.Size);
                if (Case == "denied") return 5;
                if (Case == "unknown") return 0;
                if (Case == "allbits") return -1;
                if (Case == "empty") bytes = 0;
                if (Case == "odd") bytes++;
                if (Case == "limit") bytes = (uint)(65537 * IntPtr.Size);
                if (Case == "truncated" || (Case == "growth" && Calls == 1)) bytes = (uint)((items.Length + 1) * IntPtr.Size);
                items[0] = new IntPtr(1);
                items[1] = new IntPtr(2);
                return null;
            }

            internal override uint Name(IntPtr p, IntPtr module, StringBuilder name, out int error)
            {
                error = 0;
                if (module.ToInt32() == 2 && Case == "late") { error = 299; return 0; }
                if (Case == "long") return (uint)name.Capacity;
                name.Append(Case == "missing" || (module.ToInt32() == 2 && Case != "duplicate") ? "Other.dll" : "unityplayer.DLL");
                return (uint)name.Length;
            }

            internal override int? Information(IntPtr p, IntPtr module, out NativeMethods.MODULEINFO info)
            {
                info = new NativeMethods.MODULEINFO { lpBaseOfDll = module, SizeOfImage = 1024 };
                return Case == "info" ? 6 : (int?)null;
            }

            internal override IntPtr OpenSnapshot(uint pid, out int error)
            {
                Snapshots++;
                error = Case == "snap-denied" ? 5 : 24;
                return Case == "snap-denied" || Case == "snap-retry" ? NativeMethods.INVALID_HANDLE_VALUE : new IntPtr(9);
            }

            internal override int? Next(IntPtr handle, bool first, ref NativeMethods.MODULEENTRY32W item)
            {
                if (first && Case == "snap-first") return 6;
                if (!first && Case != "snap-duplicate") return Case == "snap-late" ? 5 : 18;
                item.th32ProcessID = 17;
                item.szModule = Case == "snap-missing" ? "Other.dll" : "UnityPlayer.dll";
                item.modBaseSize = 1024;
                item.hModule = item.modBaseAddr = new IntPtr(1);
                return null;
            }

            internal override void Close(IntPtr handle) { Closed++; }
        }

        private static void TestEnumeration()
        {
            var q = new ModuleFixture();
            Assert(q.Execute("growth").State == ModuleState.Found && q.Calls == 2, "Grow once");
            foreach (string test in new[] { "truncated", "limit", "odd", "long" })
                AssertEqual(ModuleState.Incomplete, q.Execute(test).State, test);
            AssertEqual(ModuleState.Empty, q.Execute("empty").State, "Loader list uninitialized");
            AssertEqual(ModuleState.Absent, q.Execute("missing").State, "Complete missing");
            AssertEqual(ModuleState.Duplicate, q.Execute("duplicate").State, "Ambiguous target");
            var late = q.Execute("late");
            Assert(late.State == ModuleState.NameFailed && late.Error == 299 && late.Api == "GetModuleBaseNameW", "Later module name failed");
            var info = q.Execute("info");
            Assert(info.State == ModuleState.InfoFailed && info.Error == 6 && info.Api == "GetModuleInformation", "Info error");
            AssertEqual(ModuleState.AccessDenied, q.Execute("denied").State, "Access denied");
            Assert(q.Execute("allbits").Error == -1,"Preserve all bits of native error");
            Assert(q.Execute("unknown").Code == "未知" && q.Snapshots == 0, "No fallback on a real API failure");
        }

        private static void TestSnapshot()
        {
            var q = new ModuleFixture();
            AssertEqual(ModuleState.Found, q.Execute("snap").State, "Normal traversal");
            AssertEqual(ModuleState.Absent, q.Execute("snap-missing").State, "Complete absence");
            AssertEqual(ModuleState.Duplicate, q.Execute("snap-duplicate").State, "Duplicate");
            var first = q.Execute("snap-first");
            var late = q.Execute("snap-late");
            Assert(first.Error == 6 && first.Api.EndsWith("Module32FirstW") &&
                late.Error == 5 && late.Api.EndsWith("Module32NextW") && late.State == ModuleState.AccessDenied,
                "Distinguish first and next failures");
            Assert(q.Execute("snap-denied").State == ModuleState.AccessDenied &&
                q.Execute("snap-retry").State == ModuleState.Transient && q.Closed == 5, "Close valid snapshots exactly once");
        }

        private static void StartFake(FpsUnlockerEngine e, FakeProcessBackend b)
        {
            e.TargetFps = 240;
            e.FpsPollIntervalMs = 10;
            string error;
            Assert(e.StartGameAndUnlock(@"C:\Fake\PetitPlanet.exe", "", out error), error);
            Assert(WaitUntil(() => e.EffectiveFps == 240 && b.CurrentMemoryFps == 240, 3000), "Initial readback");
        }

        private static void TestLateModuleFaults()
        {
            foreach (var fault in new[] {
                ModuleResult.Fail(ModuleState.EnumerationFailed, "EnumProcessModulesEx", 5),
                ModuleResult.Fail(ModuleState.EnumerationFailed, "EnumProcessModulesEx", 299),
                ModuleResult.Fail(ModuleState.Absent, "EnumProcessModulesEx"),
                ModuleResult.Fail(ModuleState.Empty, "EnumProcessModulesEx"),
                ModuleResult.Fail(ModuleState.Duplicate, "GetModuleBaseNameW"),
                ModuleResult.Fail(ModuleState.NameFailed, "GetModuleBaseNameW", 299),
                ModuleResult.Fail(ModuleState.InfoFailed, "GetModuleInformation", 6),
                ModuleResult.Fail(ModuleState.EnumerationFailed, "EnumProcessModulesEx"),
                ModuleResult.Found(new IntPtr(0x100000), 0x2000000, "GetModuleInformation") })
            {
                var b = new FakeProcessBackend();
                using (var e = new FpsUnlockerEngine(b))
                {
                    int exits = 0, calls = 0;
                    long clock = 0;
                    string status = "";
                    e.ElapsedForTest = () => Interlocked.Read(ref clock);
                    e.GameExited += () => Interlocked.Increment(ref exits);
                    e.StatusChanged += (message, failed) => { if (failed) status = message; };
                    e.Options = new AppConfig { AutoClose = true };
                    StartFake(e,b);
                    Interlocked.Exchange(ref clock,85047);
                    b.QueryOverride = delegate { Interlocked.Increment(ref calls); return fault; };
                    Assert(WaitUntil(() => e.State == EngineState.MonitoringError,3000), "Must stop " + fault.State);
                    Interlocked.Exchange(ref clock,129000);
                    b.CurrentMemoryFps = 60;
                    e.TargetFps = 360;
                    Thread.Sleep(40);
                    Assert(calls == 1 && b.WriteCallCount == 1 && b.CurrentMemoryFps == 60 && e.EffectiveFps == 0 &&
                        exits == 0 && !e.CloseAfterExit, "Zero subsequent writes, no false exit or automatic restart");
                    if (fault.State != ModuleState.Found)
                    {
                        Assert(status.Contains(fault.Api) && status.Contains(fault.Code), "UI error lost " + status);
                        string logs = File.ReadAllText(DiagLogger.GetLogFilePath());
                        string entry = "ms=85047 mode=Launch stage=Runtime api=" + fault.Api + " error=" + fault.Code +
                            " process=Running class=" + fault.State + " retries=0 result=Stop";
                        Assert(logs.Contains(entry), "Missing module diagnostics " + entry);
                        Console.WriteLine(entry + " | " + status + " | +129s=60, writesAfterFault=0");
                    }
                    if (fault.Error == 5)
                    {
                        string error;
                        Assert(!e.CanRetryMonitoring && !e.RetryMonitoring(out error) && b.CreateProcessCallCount == 1,
                            "Denial cannot be retried");
                    }
                }
            }
        }

        private static void TestModuleRetry()
        {
            foreach (string outcome in new[] { "recover", "exhaust", "deadline", "cancel", "exit", "check" })
            {
                var b = new FakeProcessBackend();
                using (var e = new FpsUnlockerEngine(b))
                using (var fault = new ManualResetEvent(false))
                {
                    long now = 85047;
                    int calls = 0, exits = 0;
                    e.ElapsedForTest = () => Interlocked.Read(ref now);
                    e.GameExited += () => Interlocked.Increment(ref exits);
                    StartFake(e,b);
                    b.QueryOverride = delegate
                    {
                        int index = Interlocked.Increment(ref calls);
                        if (index == 1)
                        {
                            b.CurrentMemoryFps = 60;
                            if (outcome == "exit") b.ProcessExited = true;
                            if (outcome == "check") b.CheckProcessStatusFunc = h => ProcessCheckStatus.CheckFailed;
                            if (outcome == "deadline") Interlocked.Add(ref now, 1001);
                            fault.Set();
                        }
                        if (index >= 2 && outcome == "recover")
                        {
                            b.QueryOverride = null;
                            return ModuleResult.Found(b.ModuleBase, b.ModuleSize, "GetModuleInformation");
                        }
                        return ModuleResult.Fail(ModuleState.Transient, "EnumProcessModulesEx", 24);
                    };
                    Assert(fault.WaitOne(2000) && b.WriteCallCount == 1, "No write during retry " + outcome);
                    if (outcome == "cancel") Assert(e.StopMonitoring(), "Cancel retry");
                    if (outcome == "recover")
                    {
                        Assert(WaitUntil(() => b.WriteCallCount == 2 && b.CurrentMemoryFps == 240,2000) && calls == 2, "Recovery");
                        continue;
                    }
                    Assert(WaitUntil(() => !e.IsRunning && (outcome != "exit" || exits == 1),3000), "Cleanup " + outcome);
                    Assert(calls == (outcome == "exhaust" ? 3 : 1) && b.WriteCallCount == 1 && exits == (outcome == "exit" ? 1 : 0),
                        "Budget, cancellation and process exit " + outcome);
                    AssertEqual(outcome == "exit" ? EngineState.GameExited : outcome == "cancel" ?
                        EngineState.UserStopped : EngineState.MonitoringError, e.State, "Terminal state");
                }
            }
        }

        private static void TestImageRegions()
        {
            IntPtr image = new IntPtr(4096), address = new IntPtr(8180);
            uint second = 0x20;
            int count = 0, error;
            bool foreign = false;
            ImageVerifier.RegionQuery query = delegate(IntPtr process, IntPtr at, out NativeMethods.MemoryRegion region, UIntPtr size)
            {
                count++;
                bool next = at.ToInt64() >= 8192;
                region = new NativeMethods.MemoryRegion {
                    BaseAddress = next ? new IntPtr(8192) : image, AllocationBase = next && foreign ? IntPtr.Zero : image,
                    State = 0x1000, Type = 0x1000000, Protect = next ? second : 0x20, RegionSize = (UIntPtr)4096
                };
                return size;
            };
            Assert(ImageVerifier.CheckRange(image,image,address,24,ImageVerifier.RegionAccess.Code,out error,query)
                && count == 2, "Validate both executable regions");
            foreach (uint bad in new uint[] { 0, 1, 2, 4, 8, 0x10, 0x40, 0x80, 0x120 })
            {
                second = bad;
                Assert(!ImageVerifier.CheckRange(image,image,address,24,ImageVerifier.RegionAccess.Code,out error,query),
                    "Bad second region protection " + bad);
            }
            second = 0x20;
            foreign = true;
            Assert(!ImageVerifier.CheckRange(image,image,address,24,ImageVerifier.RegionAccess.Code,out error,query), "Foreign page");
            Assert(!ImageVerifier.CheckRange(image,image,new IntPtr(long.MaxValue-1),4,ImageVerifier.RegionAccess.Code,out error,query),
                "End overflow");
            Assert(!ImageVerifier.CheckRange(image,image,address,0,ImageVerifier.RegionAccess.Header,out error,query), "Empty read");
            Assert(!ImageVerifier.CheckRange(image,image,address,4,ImageVerifier.RegionAccess.Data,out error,query), "Executable data blocked");
        }

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern IntPtr CreateFileMappingW(Microsoft.Win32.SafeHandles.SafeFileHandle file,
            IntPtr security, uint protection, uint high, uint low, IntPtr name);
        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern IntPtr MapViewOfFile(IntPtr map, uint access, uint high, uint low, UIntPtr length);
        [DllImport("kernel32.dll")]
        private static extern bool UnmapViewOfFile(IntPtr view);

        private static void TestLoaderView()
        {
            string path = Path.Combine(Path.GetTempPath(),Guid.NewGuid() + ".dll");
            File.WriteAllBytes(path,BuildLoadableFixture());
            try
            {
                using (var self = Process.GetCurrentProcess())
                using (var file = File.OpenRead(path))
                {
                    IntPtr process = self.Handle;
                    uint pid = (uint)self.Id;
                    var query = ModuleQuery.SystemQuery;
                    var name = Path.GetFileName(path);
                    NativeMethods.MODULEINFO info;
                    uint size = (uint)Marshal.SizeOf(typeof(NativeMethods.MODULEINFO));
                    IntPtr map = CreateFileMappingW(file.SafeFileHandle,IntPtr.Zero,0x11000002,0,0,IntPtr.Zero);
                    Assert(map != IntPtr.Zero,"Create SEC_IMAGE_NO_EXECUTE view");
                    try
                    {
                        IntPtr view = MapViewOfFile(map,4,0,0,UIntPtr.Zero);
                        Assert(view != IntPtr.Zero,"Map image");
                        try
                        {
                            bool ok = NativeMethods.GetModuleInformation(process,view,out info,size);
                            int code = ok ? 0 : Marshal.GetLastWin32Error();
                            var state = query.Query(process,pid,name).State;
                            Console.WriteLine("SEC_IMAGE_NO_EXECUTE: enumeration={0}, GetModuleInformation={1}, error={2}",state,ok,code);
                            Assert(!ok && state == ModuleState.Absent,"View alone is not a loader module");
                        }
                        finally { UnmapViewOfFile(view); }
                    }
                    finally { NativeMethods.CloseHandle(map); }
                    IntPtr module = LoadLibraryW(path);
                    Assert(module != IntPtr.Zero,"Load same controlled DLL");
                    try
                    {
                        var result = query.Query(process,pid,name);
                        Assert(result.State == ModuleState.Found && result.Base == module && result.Size > 0,"Loader entry");
                        Console.WriteLine("LoadLibraryW: enumeration=Found, GetModuleInformation=True, size={0}",result.Size);
                    }
                    finally { FreeLibrary(module); }
                }
            }
            finally { File.Delete(path); }
        }

        private static void TestRecoveryIdentity()
        {
            string path = Path.Combine(Path.GetTempPath(), Guid.NewGuid()+".dat");
            using (var owner = Process.GetCurrentProcess())
            using (var window = new System.Windows.Forms.Form { ShowInTaskbar=false, Opacity=0 })
            {
                window.Show();
                var manager = new DisplayManager(path);
                long created = owner.StartTime.ToFileTimeUtc();
                try
                {
                    manager.Apply(new AppConfig { WindowMode=WindowMode.Borderless },
                        (uint)owner.Id,created,owner.Handle,window.Handle,true);
                    using (var locked = File.Open(path,FileMode.Open,FileAccess.Read,FileShare.None))
                        Assert(manager.Restore(owner.Handle).Contains("保留") && File.Exists(path),"Delete failure retains journal");
                    Assert(new DisplayManager(path).Recover().Contains("保留"),"Live process blocks recovery");
                    using (var stream = File.Open(path,FileMode.Open,FileAccess.ReadWrite))
                    using (var reader = new BinaryReader(stream))
                    {
                        Assert(reader.ReadString()=="PP-display-1" && reader.ReadUInt32()==owner.Id,"Journal identity");
                        var replacement = BitConverter.GetBytes(created-1);
                        stream.Write(replacement,0,replacement.Length);
                    }
                    var bounds = window.Bounds;
                    Assert(new DisplayManager(path).Recover().Contains("已清理") && !File.Exists(path)
                        && window.Bounds == bounds,"PID reuse must not alter new process window");
                }
                finally { manager.Restore(owner.Handle); File.Delete(path); }
            }
        }

        private static void TestImageSampling()
        {
            string dir = Path.Combine(Path.GetTempPath(),Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            string path = Path.Combine(dir,"UnityPlayer.dll");
            File.WriteAllBytes(path,BuildLoadableFixture());
            IntPtr module = LoadLibraryW(path);
            try
            {
                Assert(module != IntPtr.Zero,"Load no-entry fixture");
                using (var self = Process.GetCurrentProcess())
                using (var file = File.OpenRead(path))
                {
                    var name = new StringBuilder(32768);
                    Assert(NativeMethods.GetMappedFileNameW(self.Handle,module,name,(uint)name.Capacity)>0,"Get mapped name");
                    foreach (string fault in new[] {"changed","short","denied"})
                    {
                        bool inject = false;
                        ImageVerifier.MemoryReader reader = delegate(IntPtr proc,IntPtr at,byte[] bytes,int length,out IntPtr read,out int error)
                        {
                            bool ok = ImageVerifier.ReadNative(proc,at,bytes,length,out read,out error);
                            if (ok && inject && at.ToInt64() >= module.ToInt64()+4096)
                            {
                                if (fault == "changed") bytes[5] ^= 1; // corrupt the local read buffer only
                                if (fault == "short") read = new IntPtr(length-1);
                                if (fault == "denied") { error = 5; return false; }
                            }
                            return ok;
                        };
                        var verifier = new ImageVerifier(file,name.ToString(),path,reader);
                        Assert(verifier.VerifyLoadedModuleIdentity(self.Handle,module) &&
                            verifier.VerifyLoadedModuleIdentity(self.Handle,module),"Real full check and sample");
                        inject = true;
                        Assert(!verifier.VerifyLoadedModuleIdentity(self.Handle,module), "Reject later " + fault);
                        if (fault == "denied") AssertEqual(ModuleState.AccessDenied,verifier.Failure.State,"Read error retained");
                    }
                }
            }
            finally { if (module != IntPtr.Zero) FreeLibrary(module); TryDeleteDirectory(dir); }
        }

        private static void TestExternalChanges()
        {
            string path = Path.Combine(Path.GetTempPath(), Guid.NewGuid()+".dat");
            using (var owner = Process.GetCurrentProcess())
            using (var window = new System.Windows.Forms.Form { ShowInTaskbar=false, Opacity=0 })
            {
                window.Show();
                var initial = owner.PriorityClass;
                var manager = new DisplayManager(path);
                try
                {
                    manager.Apply(new AppConfig { WindowMode=WindowMode.Borderless, Priority=-1 },
                        (uint)owner.Id,owner.StartTime.ToFileTimeUtc(),owner.Handle,window.Handle,true);
                    window.Bounds = DisplayManager.Fit(System.Windows.Forms.Screen.PrimaryScreen.WorkingArea,380,270);
                    var external = window.Bounds;
                    owner.PriorityClass = ProcessPriorityClass.Normal;
                    Assert(manager.Restore(owner.Handle)==null,"Restore after external change");
                    owner.Refresh();
                    AssertEqual(ProcessPriorityClass.Normal,owner.PriorityClass,"Keep external priority");
                    AssertEqual(external,window.Bounds,"Keep external position");
                    Assert(!File.Exists(path),"Journal resolved");
                }
                finally { owner.PriorityClass=initial; }
            }
        }

        private static void TestSlowUi()
        {
            using (var form = new MainForm(new AppConfig { GamePath = "" }))
            using (var entered = new ManualResetEvent(false))
            using (var release = new ManualResetEvent(false))
            {
                Assert(form.Handle != IntPtr.Zero, "Window created");
                int calls = 0;
                Func<string> slow = delegate {
                    Interlocked.Increment(ref calls);
                    entered.Set();
                    release.WaitOne(3000);
                    return "Never apply a result to a disposed window";
                };
                var pending = form.ScanAsync(false,slow);
                Assert(entered.WaitOne(1000) && !pending.IsCompleted, "Slow work off the UI thread");
                var duplicate = form.ScanAsync(false,slow);
                bool responsive = false;
                form.BeginInvoke((Action)(() => responsive = true));
                System.Windows.Forms.Application.DoEvents();
                Assert(responsive && calls == 1 && duplicate.IsCompleted, "UI pumps without duplicate jobs");
                form.Dispose();
                release.Set();
                Assert(WaitUntil(delegate { System.Windows.Forms.Application.DoEvents(); return pending.IsCompleted; },2000) &&
                    !pending.IsFaulted, "Safe completion after close");
            }
        }

        private static void TestAutoSuppression()
        {
            var policy = new DiscoveryWindow();
            var game = new GameCandidate { Pid=808, Created=901 };
            int attempts = 0;
            for(int i=0;i<120;i++)
            {
                if (policy.BeginObservation(game) != DiscoveryWindow.Decision.Attach) continue;
                attempts++;
                policy.Handled(game);
            }
            AssertEqual(1,attempts,"Denied identity cannot loop");
            policy.Reset(false);
            Assert(policy.Ignored(game),"Display settings cannot re-enable a rejected identity");
            using (var form = new MainForm(new AppConfig { AutoAttach=true, GamePath="" }))
            {
                Assert(form.Handle != IntPtr.Zero,"Create real UI");
                SessionCommands.FindCandidate find = delegate(out string reason, out ModuleResult failure) {
                    reason = null; failure = new ModuleResult(); return game;
                };
                int probes = 0;
                Func<GameCandidate,ModuleResult> inspect = candidate => {
                    Interlocked.Increment(ref probes);
                    return ModuleResult.Fail(ModuleState.EnumerationFailed,"EnumProcessModulesEx",5);
                };
                for (int tick=0; tick<8; tick++)
                {
                    var pending = form.DiscoverAsync(false,false,find,inspect);
                    Assert(WaitUntil(delegate { System.Windows.Forms.Application.DoEvents(); return pending.IsCompleted; },2000)
                        && !pending.IsFaulted,"Discovery tick");
                }
                bool denied = false;
                foreach (System.Windows.Forms.Control item in form.Controls)
                    if (item.Text.Contains("访问被拒绝") && item.Text.Contains("错误码 5")) denied = true;
                Assert(probes==1 && denied && form.Engine.State==EngineState.Idle,"One denied inspection, no automatic retry");
            }
            using (var e = new FpsUnlockerEngine())
            {
                string prompt,error;
                Assert(!e.Attach(game,"",true,null,out prompt,out error,() => true) && e.State == EngineState.Idle,
                    "Cancellation precedes opening a process");
            }
        }

        private static void TestStartupDenied()
        {
            var b = new FakeProcessBackend();
            int calls = 0;
            b.QueryOverride = delegate { calls++; return ModuleResult.Fail(ModuleState.EnumerationFailed,"EnumProcessModulesEx",5); };
            using (var e = new FpsUnlockerEngine(b))
            {
                string error;
                Assert(e.StartGameAndUnlock(@"C:\Fake\PetitPlanet.exe", "", out error), error);
                Assert(WaitUntil(() => e.State == EngineState.MonitoringError, 2000) &&
                    !e.CanRetryMonitoring && calls == 1 && b.ReadCallCount == 0 && b.WriteCallCount == 0, "Stop before FPS I/O");
            }
            Assert(b.IsHandleClosed(b.LastCreatedHandle), "Original handle released");
            b = new FakeProcessBackend();
            calls = 0;
            b.QueryOverride = delegate { calls++; return ModuleResult.Fail(ModuleState.EnumerationFailed,"EnumProcessModulesEx",299); };
            using (var e = new FpsUnlockerEngine(b))
            {
                string error;
                Assert(e.StartGameAndUnlock(@"C:\Fake\PetitPlanet.exe", "", out error), error);
                Assert(WaitUntil(() => e.State == EngineState.MonitoringError, 2000) &&
                    calls == 1 && b.ReadCallCount == 0 && b.WriteCallCount == 0, "Partial copy cannot be retried");
            }
        }
    }
}
