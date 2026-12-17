using System;
using System.IO;

namespace PetitPlanetFpsUnlocker.Tests
{
    internal static partial class SelfTests
    {
        private static void TemporaryConfig(Action<string, string> action)
        {
            string root = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(root);
            try { action(Path.Combine(root, "old.ini"), Path.Combine(root, "shared.ini")); }
            finally { TryDeleteDirectory(root); }
        }

        private static void TestImportShared()
        {
            TemporaryConfig(delegate(string legacy, string shared)
            {
                string msg;
                const string original = "TargetFps=240\nUnknownOption=保留=1\nBackgroundFps=1\nReduceBackground=True";
                File.WriteAllText(legacy, original);
                AppConfig.ImportLegacy(legacy, shared, out msg);
                Assert(msg != null && File.ReadAllText(shared) == original, "Import preserves bytes and signals migration");
                var loaded = AppConfig.OpenShared(shared, out msg);
                Assert(loaded.TargetFps == 240 && loaded.BackgroundFps == 1 && loaded.ReduceBackground, "Legacy settings");
                loaded.TargetFps = 1000;
                Assert(loaded.SaveShared(shared, out msg), msg);
                AppConfig.ImportLegacy(legacy, shared, out msg);
                Assert(AppConfig.Load(shared,out msg).TargetFps == 1000 && File.ReadAllText(legacy) == original,
                    "Never reimport unchanged portable over newer shared config");
                Assert(File.ReadAllText(shared).Contains("UnknownOption=保留=1"), "Keep unknown keys");
            });
        }

        private static void TestConflictShared()
        {
            TemporaryConfig(delegate(string legacy, string shared)
            {
                string msg;
                File.WriteAllText(legacy, "FutureField=1");
                bool rejected = false;
                try { AppConfig.ImportLegacy(legacy,shared,out msg); } catch (IOException) { rejected = true; }
                Assert(rejected && !File.Exists(shared), "No migration with zero understood keys");
                File.WriteAllText(legacy, "TargetFps=60");
                File.WriteAllText(shared, "TargetFps=120");
                rejected = false;
                try { AppConfig.ImportLegacy(legacy,shared,out msg); } catch (IOException) { rejected = true; }
                Assert(rejected && File.ReadAllText(shared)=="TargetFps=120" && File.ReadAllText(legacy)=="TargetFps=60",
                    "Conflict must be visible and non-destructive");
            });
        }

        private static void TestSharedRevision()
        {
            TemporaryConfig(delegate(string legacy, string shared)
            {
                string msg;
                var first = AppConfig.OpenShared(shared,out msg);
                var other = AppConfig.OpenShared(shared,out msg);
                first.TargetFps = 165;
                Assert(first.SaveShared(shared,out msg),msg);
                other.TargetFps = 30;
                Assert(!other.SaveShared(shared,out msg) && !string.IsNullOrEmpty(msg), "Reject stale editor");
                using (File.Open(shared+".lock",FileMode.Open,FileAccess.ReadWrite,FileShare.None))
                    Assert(!first.SaveShared(shared,out msg) && msg != null, "Locked path fails");
                Assert(AppConfig.Load(shared,out msg).TargetFps==165, "Original unchanged");
                File.WriteAllText(shared,"TargetFps=360");
                Assert(!first.SaveShared(shared,out msg) && File.ReadAllText(shared)=="TargetFps=360", "Preserve external edit");
            });
        }

        private static void TestSharedRecovery()
        {
            TemporaryConfig(delegate(string legacy, string shared)
            {
                string msg;
                const string data = "TargetFps=9999\nBackgroundFps=60\nGamePath=.\\PetitPlanet.exe\n";
                File.WriteAllText(shared,data);
                var value = AppConfig.OpenShared(shared,out msg);
                Assert(msg!=null && value.TargetFps==120 && value.BackgroundFps==60 &&
                    string.IsNullOrEmpty(value.GamePath), "Partial recovery rejects relative path");
                Assert(value.SaveShared(shared,out msg),msg);
                string[] files = Directory.GetFiles(Path.GetDirectoryName(shared),"*.bak");
                Assert(files.Length==1 && File.ReadAllText(files[0])==data, "Keep exact damaged copy");
            });
        }

        private static void TestSharedSessions()
        {
            TemporaryConfig(delegate(string legacy, string shared)
            {
                string msg;
                var value = AppConfig.OpenShared(shared,out msg);
                value.TargetFps=240;
                value.BackgroundFps=20;
                Assert(value.SaveShared(shared,out msg),msg);
                var a=AppConfig.OpenShared(shared,out msg);
                var b=AppConfig.OpenShared(shared,out msg);
                using(var second=new FpsUnlockerEngine { Options=b,TargetFps=b.TargetFps })
                {
                    using(var first=new FpsUnlockerEngine { Options=a,TargetFps=a.TargetFps })
                        Assert(first.TargetFps==second.TargetFps && a.BackgroundFps==b.BackgroundFps,"Same global contract");
                    Assert(second.TargetFps==240 && AppConfig.Load(shared,out msg).TargetFps==240,"Independent disposal");
                }
            });
        }

        private static void TestSharedOptions()
        {
            var c=new AppConfig();
            Assert(SessionCommands.ApplyOptions(c,null,0,false,640,480,60,false,2,false,false,30)!=null &&
                c.Priority==0,"No unsupported priority");
            Assert(SessionCommands.ApplyOptions(c,null,0,false,640,480,60,false,0,false,true,1001)!=null &&
                !c.ReduceBackground && c.BackgroundFps==30,"No invalid limit applied");
            using(var e=new FpsUnlockerEngine())
            {
                var cmd=new SessionCommands(c,e);
                cmd.SetTarget(0);
                Assert(e.TargetFps==1 && c.TargetFps==1 && e.EffectiveFps==0,"Target is not a readback");
                cmd.SetTarget(1001);
                Assert(e.TargetFps==1000 && c.TargetFps==1000 && e.EffectiveFps==0,"Clamped and still idle");
            }
        }
    }
}
