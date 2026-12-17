using System;
using System.IO;

namespace PetitPlanetFpsUnlocker.Tests
{
    internal static partial class SelfTests
    {
        private static void TestR3DisplacedEdit()
        {
            string path = Path.Combine(AppLifetime.TestRoot, "race.ini"), message;
            File.WriteAllText(path, "TargetFps=120");
            var editor = AppConfig.OpenShared(path, out message);
            string stage = path + ".tmp";
            File.WriteAllText(stage, "TargetFps=144");
            // Inject a non-cooperating edit after the final optimistic check.
            File.WriteAllText(path, "TargetFps=165");
            bool conflict = false;
            try { editor.ReplaceShared(stage, path); }
            catch (IOException ex)
            {
                var backup = Directory.GetFiles(AppLifetime.TestRoot, "race.ini.*.bak");
                conflict = backup.Length == 1 && ex.Message.Contains(Path.GetFileName(backup[0]))
                    && File.ReadAllText(backup[0]) == "TargetFps=165";
            }
            Assert(conflict && File.ReadAllText(path) == "TargetFps=144", "Displaced bytes must survive");
            Assert(!editor.SaveShared(path, out message), "Stale editor cannot silently retry");
        }

        private static void TestR3InterruptedSave()
        {
            string path = Path.Combine(AppLifetime.TestRoot, "interrupted.ini"), message;
            File.WriteAllText(path, "TargetFps=120");
            File.WriteAllText(path + ".abandoned.tmp", "TargetFps=");
            File.WriteAllText(path + ".prior.bak", "TargetFps=60");
            var editor = AppConfig.OpenShared(path, out message);
            Assert(editor.TargetFps == 120, "Staging is never authoritative");
            editor.TargetFps = 240;
            using (File.Open(path + ".lock", FileMode.CreateNew, FileAccess.Write, FileShare.None))
                Assert(!editor.SaveShared(path, out message) && File.ReadAllText(path) == "TargetFps=120", "Lock conflict");
            Assert(editor.SaveShared(path, out message) && AppConfig.OpenShared(path, out message).TargetFps == 240
                && File.ReadAllText(path + ".prior.bak") == "TargetFps=60", "Restart and preserve unrelated recovery");
        }

        private static SessionView R3View(EngineState state)
        {
            return SessionView.Map(state, true, true, false, false, false, 144, 42,
                WindowVisibility.Visible, 30, 144);
        }

        private static void TestR3StaleLimit()
        {
            var v = R3View(EngineState.Monitoring);
            Assert(!v.Running && v.Limit == "未核验" && v.Visibility == "—", "Missing session invalidates readback");
        }

        private static void TestR3Detached()
        {
            var v = R3View(EngineState.UserStopped);
            Assert(v.Pid == "—" && !v.CanEnd && v.CanAttach && v.Limit == "未核验", "Detached state");
        }

        private static void TestR3Rejected()
        {
            var v = R3View(EngineState.MonitoringError);
            Assert(v.Failed && !v.CanLaunch && !v.CanAttach && v.Limit == "未核验", "Rejected state");
        }

        private static void TestR3MissingInstall()
        {
            var v = SessionView.Map(EngineState.Idle, false, false, false, false, false,
                0, 0, WindowVisibility.Unknown, 0, 120);
            Assert(!v.CanLaunch && v.CanEdit && v.Title == "未配置", "Absent installation data");
        }
    }
}
