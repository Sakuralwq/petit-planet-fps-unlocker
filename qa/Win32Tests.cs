using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Threading;
using PetitPlanetFpsUnlocker;

internal static class Win32Tests
{
    private const uint NIM_ADD = 0x00000000;
    private const uint NIM_MODIFY = 0x00000001;
    private const uint NIM_DELETE = 0x00000002;
    private const uint WM_LBUTTONDBLCLK = 0x0203;
    private const uint WM_RBUTTONUP = 0x0205;

    private static int passed;
    private static int failed;

    private static void Check(bool cond, string name, string detail = null)
    {
        if (cond)
        {
            passed++;
            Console.WriteLine("PASS " + name);
        }
        else
        {
            failed++;
            Console.WriteLine("FAIL " + name + (string.IsNullOrEmpty(detail) ? "" : " :: " + detail));
        }
    }

    private static void TestP22QuitDecisions()
    {
        string temp = Path.Combine(Path.GetTempPath(), "pp-w32-p22-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(temp);
        string activeFile = Path.Combine(temp, "config.ini");
        byte[] origBytes = System.Text.Encoding.UTF8.GetBytes("TargetFps=165\r\nAutoClose=True\r\n");
        File.WriteAllBytes(activeFile, origBytes);
        try
        {
            foreach (string branch in new[] { "RetryExit", "SaveCopyExit" })
            {
                // Yes + save succeeds -> exit
                bool saveCalled = false;
                bool proceed = Win32Desktop.TryResolveUnsavedQuit(() => Win32DialogResult.Yes, () => { saveCalled = true; return true; }, out bool restore);
                Check(proceed && !restore && saveCalled, $"P2-2 {branch} Yes+saveOK exits");

                // Yes + save fails -> keep editing & restore, active file untouched
                proceed = Win32Desktop.TryResolveUnsavedQuit(() => Win32DialogResult.Yes, () => false, out restore);
                Check(!proceed && restore && BytesEqual(activeFile, origBytes), $"P2-2 {branch} Yes+saveFail keeps editing & restores");

                // Yes + save throws -> keep editing & restore
                proceed = Win32Desktop.TryResolveUnsavedQuit(() => Win32DialogResult.Yes, () => throw new IOException("disk full"), out restore);
                Check(!proceed && restore && BytesEqual(activeFile, origBytes), $"P2-2 {branch} Yes+saveThrow keeps editing & restores");

                // Explicit No -> discard & exit
                saveCalled = false;
                proceed = Win32Desktop.TryResolveUnsavedQuit(() => Win32DialogResult.No, () => { saveCalled = true; return true; }, out restore);
                Check(proceed && !restore && !saveCalled && BytesEqual(activeFile, origBytes), $"P2-2 {branch} No discards & exits without modifying file");

                // Cancel, None (0), Ok (1), unknown (99) -> ALL must keep editing & restore
                foreach (var bad in new[] { Win32DialogResult.Cancel, Win32DialogResult.None, Win32DialogResult.Ok, (Win32DialogResult)99 })
                {
                    saveCalled = false;
                    proceed = Win32Desktop.TryResolveUnsavedQuit(() => bad, () => { saveCalled = true; return true; }, out restore);
                    Check(!proceed && restore && !saveCalled && BytesEqual(activeFile, origBytes),
                        $"P2-2 {branch} result={(int)bad} ({bad}) keeps editing & restores");
                }

                // Dialog exception -> keep editing & restore
                saveCalled = false;
                proceed = Win32Desktop.TryResolveUnsavedQuit(() => throw new InvalidOperationException("dialog failed"), () => { saveCalled = true; return true; }, out restore);
                Check(!proceed && restore && !saveCalled && BytesEqual(activeFile, origBytes), $"P2-2 {branch} dialogThrow keeps editing & restores");
            }
        }
        finally
        {
            if (Directory.Exists(temp)) Directory.Delete(temp, true);
        }
    }

    private static bool BytesEqual(string path, byte[] expected)
    {
        byte[] actual = File.ReadAllBytes(path);
        if (actual.Length != expected.Length) return false;
        for (int i = 0; i < actual.Length; i++)
            if (actual[i] != expected[i]) return false;
        return true;
    }

    private static void TestP23TrayHost()
    {
        // Hide policy helper
        bool h1 = Win32Desktop.ShouldHideToTray(true, true, out bool m1);
        Check(h1 && !m1, "P2-3 hide policy registered+close hides to tray");
        bool h2 = Win32Desktop.ShouldHideToTray(false, true, out bool m2);
        Check(!h2 && !m2, "P2-3 hide policy failed+close keeps window visible");
        bool h3 = Win32Desktop.ShouldHideToTray(false, false, out bool m3);
        Check(!h3 && m3, "P2-3 hide policy failed+launch minimizes to taskbar");

        int[] fast = { 15, 20, 25, 30, 35 };

        // 1. First failure -> delayed recovery on retry #2 -> stops retrying
        int adds = 0, dels = 0;
        var events = new List<bool>();
        var recovered = new ManualResetEventSlim(false);
        using (var host = new Win32TrayHost(0, null, "tip", (uint msg, ref Win32TrayHost.NOTIFYICONDATAW _) =>
        {
            if (msg == NIM_ADD)
            {
                int n = Interlocked.Increment(ref adds);
                return n >= 3; // fail initial + retry 1, succeed retry 2
            }
            if (msg == NIM_DELETE) Interlocked.Increment(ref dels);
            return true;
        }, fast, true))
        {
            host.RegistrationChanged += ok => { lock (events) events.Add(ok); if (ok) recovered.Set(); };
            bool initial = host.SetVisible(true);
            Check(!initial && !host.IsIconRegistered, "P2-3 initial NIM_ADD failure returns false");
            Check(recovered.Wait(2000), "P2-3 bounded retry recovers registration");
            Thread.Sleep(150);
            Check(host.IsIconRegistered && adds == 3 && !host.IsRetryScheduled, "P2-3 stops retrying once recovered", $"adds={adds}");
            lock (events)
            {
                Check(events.Count == 2 && !events[0] && events[1], "P2-3 RegistrationChanged fired false -> true", $"events={string.Join(",", events)}");
            }
        }
        Check(dels == 1, "P2-3 Dispose sends NIM_DELETE once after recovery", $"dels={dels}");

        // 2. Permanent failure exhausts bounded retry (1 initial + 5 retries = 6) and stops polling
        int permAdds = 0;
        using (var host = new Win32TrayHost(0, null, "tip", (uint msg, ref Win32TrayHost.NOTIFYICONDATAW _) =>
        {
            if (msg == NIM_ADD) Interlocked.Increment(ref permAdds);
            return false;
        }, fast, true))
        {
            Check(!host.SetVisible(true), "P2-3 permanent failure initial false");
            Thread.Sleep(450);
            int afterExhaust = Volatile.Read(ref permAdds);
            Check(afterExhaust == 6 && !host.IsIconRegistered && !host.IsRetryScheduled, "P2-3 permanent failure stops after bounded retries", $"adds={afterExhaust}");
            // SetTooltip while unregistered must NOT spam NIM_ADD
            host.SetTooltip("updated-tip");
            Thread.Sleep(80);
            Check(Volatile.Read(ref permAdds) == 6, "P2-3 SetTooltip while unregistered does not spam NIM_ADD", $"adds={permAdds}");
        }

        using (var entered = new ManualResetEventSlim())
        using (var release = new ManualResetEventSlim())
        {
            int raceAdds = 0;
            using var host = new Win32TrayHost(0, null, "tip", (uint msg, ref Win32TrayHost.NOTIFYICONDATAW _) =>
            {
                if (msg != NIM_ADD || Interlocked.Increment(ref raceAdds) > 1) return true;
                entered.Set();
                release.Wait(3000);
                return false;
            }, fast, true);
            var worker = new Thread(() => host.SetVisible(true));
            worker.Start();
            Check(entered.Wait(2000), "P2-3 initial request pending");
            host.HandleWindowMessage(Win32TrayHost.RegisterTaskbarCreatedMessage(), 0);
            release.Set();
            Check(worker.Join(3000) && host.IsIconRegistered && !host.IsRetryScheduled,
                "P2-3 stale failure cannot undo newer Explorer registration");
        }

        // 3. TaskbarCreated repeated rebuilds (fail -> recover -> fail -> recover)
        int tbAdds = 0;
        bool allowAdd = true;
        var tbEvents = new List<bool>();
        var tbDone = new ManualResetEventSlim(false);
        using (var host = new Win32TrayHost(0, null, "tip", (uint msg, ref Win32TrayHost.NOTIFYICONDATAW _) =>
        {
            if (msg == NIM_ADD)
            {
                Interlocked.Increment(ref tbAdds);
                return allowAdd;
            }
            if (msg == NIM_MODIFY) return false; // simulate shell disappearance on tooltip modify
            return true;
        }, fast, true))
        {
            host.RegistrationChanged += ok => { lock (tbEvents) tbEvents.Add(ok); if (ok) tbDone.Set(); };
            Check(host.SetVisible(true) && host.IsIconRegistered, "P2-3 tb initial register succeeds");
            // Simulate Explorer restart where first NIM_ADD fails, then allowAdd becomes true
            allowAdd = false;
            tbDone.Reset();
            uint tbMsg = Win32TrayHost.RegisterTaskbarCreatedMessage();
            host.HandleWindowMessage(tbMsg, 0);
            Check(!host.IsIconRegistered && host.IsRetryScheduled, "P2-3 TaskbarCreated failure clears registered flag & schedules retry");
            allowAdd = true;
            Check(tbDone.Wait(2000) && host.IsIconRegistered, "P2-3 TaskbarCreated recovers on retry");
            // Repeat rebuild immediately
            host.HandleWindowMessage(tbMsg, 0);
            Check(host.IsIconRegistered && !host.IsRetryScheduled, "P2-3 repeated TaskbarCreated rebuild succeeds");
            // NIM_MODIFY failure triggers unregistered + bounded retry recovery
            tbDone.Reset();
            host.SetTooltip("trigger-modify-fail");
            Check(tbDone.Wait(2000) && host.IsIconRegistered, "P2-3 NIM_MODIFY failure triggers re-add");
        }

        // 4. Double-click & right-click safe handling
        int dblCount = 0;
        using (var host = new Win32TrayHost(0, null, "tip", (uint msg, ref Win32TrayHost.NOTIFYICONDATAW _) => true, fast, true))
        {
            host.DoubleClicked = () => dblCount++;
            host.SetVisible(true);
            Check(host.HandleWindowMessage(Win32TrayHost.TrayCallbackMessage, (nint)WM_LBUTTONDBLCLK) && dblCount == 1, "P2-3 WM_LBUTTONDBLCLK invokes DoubleClicked");
            host.MenuEnabled = false;
            Check(host.HandleWindowMessage(Win32TrayHost.TrayCallbackMessage, (nint)WM_RBUTTONUP), "P2-3 WM_RBUTTONUP safe no-op when MenuEnabled=false");
        }

        // 5. Dispose cancels pending retry immediately & is idempotent
        int dispAdds = 0;
        var hostDisp = new Win32TrayHost(0, null, "tip", (uint msg, ref Win32TrayHost.NOTIFYICONDATAW _) =>
        {
            if (msg == NIM_ADD) Interlocked.Increment(ref dispAdds);
            return false;
        }, new[] { 200, 200, 200 }, true);
        hostDisp.SetVisible(true);
        int beforeDispose = Volatile.Read(ref dispAdds);
        hostDisp.Dispose();
        hostDisp.Dispose(); // idempotent
        Thread.Sleep(350);
        Check(Volatile.Read(ref dispAdds) == beforeDispose, "P2-3 Dispose cancels pending retry timer immediately", $"before={beforeDispose} after={dispAdds}");

        // 6. Handle stability across 50 create/fail/rebuild/dispose cycles
        uint tb = Win32TrayHost.RegisterTaskbarCreatedMessage();
        for (int warm = 0; warm < 5; warm++)
        {
            using var h = new Win32TrayHost(0, null, "w", (uint msg, ref Win32TrayHost.NOTIFYICONDATAW _) => msg != NIM_ADD, fast, true);
            h.SetVisible(true);
            h.HandleWindowMessage(tb, 0);
        }
        int handlesStart = Process.GetCurrentProcess().HandleCount;
        for (int i = 0; i < 50; i++)
        {
            using var h = new Win32TrayHost(0, null, "c" + i, (uint msg, ref Win32TrayHost.NOTIFYICONDATAW _) => (i % 2 == 0), fast, true);
            h.SetVisible(true);
            h.HandleWindowMessage(tb, 0);
            h.SetVisible(false);
        }
        Thread.Sleep(150);
        int handlesEnd = Process.GetCurrentProcess().HandleCount;
        int delta = handlesEnd - handlesStart;
        Check(delta <= 10, "P2-3 50x create/fail/rebuild/dispose handle delta bounded", $"start={handlesStart} end={handlesEnd} delta={delta}");
    }

    private static int Main()
    {
        var root = Directory.CreateTempSubdirectory("pp-win32-");
        try
        {
            AppLifetime.Isolate(root.FullName);
            TestP22QuitDecisions();
            TestP23TrayHost();
            var path = Path.Combine(root.FullName, "diagnostics.log");
            Check(File.Exists(path) && File.ReadAllText(path).Contains("QuitPrompt") &&
                File.ReadAllText(path).Contains("QuitSave"), "P2-2 errors logged only to fixture");
        }
        finally
        {
            root.Delete(true);
        }
        Console.WriteLine($"SUMMARY: passed={passed} failed={failed}");
        return failed == 0 ? 0 : 1;
    }
}
