using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Pipes;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using PetitPlanetFpsUnlocker;

internal static class HudTests
{
    private static int passed;

    private static void Require(bool ok, string name)
    {
        if (!ok) throw new InvalidOperationException("FAIL: " + name);
        passed++;
        Console.WriteLine("PASS " + name);
    }

    private sealed class MockPipeAgent : IDisposable
    {
        private readonly string pipeName;
        private readonly uint pid;
        private readonly ulong created;
        private readonly CancellationTokenSource cts = new();
        private readonly Task serverTask;
        private readonly object gate = new();

        public string Phase { get; set; } = "ready";
        public bool SelfCheckOk { get; set; } = true;
        public string Desired { get; set; } = "shown";
        public string Observed { get; set; } = "shown";
        public int HudTargets { get; set; } = 74;
        public int ValidTargets { get; set; } = 74;
        public int ZeroAlpha { get; set; } = 0;
        public ulong Rewrites { get; set; } = 0;
        public int HotkeyVk { get; set; } = 0x79;
        public int HotkeyMods { get; set; } = 0;
        public string Error { get; set; } = "";
        public List<string> Commands { get; } = new();
        public uint OverrideReplyPid { get; set; }
        public ulong OverrideReplyCreated { get; set; }

        public MockPipeAgent(string pipeName, uint pid, ulong created)
        {
            this.pipeName = pipeName;
            this.pid = pid;
            this.created = created;
            serverTask = Task.Run(ServeAsync);
        }

        private async Task ServeAsync()
        {
            var utf8 = new UTF8Encoding(false);
            while (!cts.IsCancellationRequested)
            {
                try
                {
                    using var server = new NamedPipeServerStream(pipeName, PipeDirection.InOut, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous);
                    await server.WaitForConnectionAsync(cts.Token).ConfigureAwait(false);
                    using var reader = new StreamReader(server, utf8, false, 1024, true);
                    string line = await reader.ReadLineAsync(cts.Token).ConfigureAwait(false);
                    string reply;
                    lock (gate)
                    {
                        if (!string.IsNullOrEmpty(line))
                        {
                            Commands.Add(line);
                            if (line == "HIDE")
                            {
                                Desired = "hidden";
                                Observed = "hidden";
                                ZeroAlpha = ValidTargets;
                            }
                            else if (line == "SHOW")
                            {
                                Desired = "shown";
                                Observed = "shown";
                                ZeroAlpha = 0;
                            }
                            else if (line.StartsWith("HOTKEY ", StringComparison.Ordinal))
                            {
                                var p = line.Split(' ');
                                if (p.Length >= 3)
                                {
                                    HotkeyVk = int.Parse(p[1]);
                                    HotkeyMods = int.Parse(p[2]);
                                }
                            }
                        }
                        uint rPid = OverrideReplyPid != 0 ? OverrideReplyPid : pid;
                        ulong rCreated = OverrideReplyCreated != 0 ? OverrideReplyCreated : created;
                        reply =
                            "agent=MockHudAgent\n" +
                            $"session_pid={rPid}\n" +
                            $"session_created={rCreated}\n" +
                            $"phase={Phase}\n" +
                            $"selfCheck={(SelfCheckOk ? "ok" : "failed")}\n" +
                            "clientStamp=0x6AF5ED26\n" +
                            "clientImageSize=0x158A3000\n" +
                            $"desired={Desired}\n" +
                            $"observed={Observed}\n" +
                            $"hudTargets={HudTargets}\n" +
                            $"validTargets={ValidTargets}\n" +
                            $"zeroAlpha={ZeroAlpha}\n" +
                            $"rewrites={Rewrites}\n" +
                            $"hotkeyVk={HotkeyVk}\n" +
                            $"hotkeyMods={HotkeyMods}\n" +
                            $"lastCmd={line ?? ""}\n" +
                            $"error={Error}\n" +
                            "updatedTickMs=12345\n" +
                            "END\n";
                    }
                    byte[] bytes = utf8.GetBytes(reply);
                    await server.WriteAsync(bytes, 0, bytes.Length, cts.Token).ConfigureAwait(false);
                    await server.FlushAsync(cts.Token).ConfigureAwait(false);
                }
                catch (OperationCanceledException) { break; }
                catch (IOException) { }
            }
        }

        public void Dispose()
        {
            cts.Cancel();
            try
            {
                using var poke = new NamedPipeClientStream(".", pipeName, PipeDirection.InOut);
                poke.Connect(50);
            }
            catch { }
            try { serverTask.Wait(1000); } catch { }
            cts.Dispose();
        }
    }

    private static void TestSettings(string root)
    {
        string ini = Path.Combine(root, "hud.ini");
        var def = HudSettings.Load(ini, out string warn);
        Require(warn == null && def.HotkeyVk == HudSettings.DefaultHotkeyVk && def.HotkeyMods == 0,
            "HudSettings default F10 when missing");

        Require(def.SaveHotkey(0x48, HudSettings.ModCtrl | HudSettings.ModShift, out string err) && err == null,
            "HudSettings save Ctrl+Shift+H");
        Require(HudSettings.FormatHotkey(def.HotkeyVk, def.HotkeyMods) == "Ctrl+Shift+H",
            "HudSettings format Ctrl+Shift+H");

        File.AppendAllText(ini, "UnknownFutureKey=keep_me\nHudHidden=true\n");
        var reloaded = HudSettings.Load(ini, out warn);
        Require(warn == null && reloaded.HotkeyVk == 0x48 && reloaded.HotkeyMods == (HudSettings.ModCtrl | HudSettings.ModShift),
            "HudSettings reload keeps hotkey and ignores HudHidden");

        Require(reloaded.SaveHotkey(0, 0, out err) && err == null, "HudSettings clear hotkey");
        Require(File.ReadAllText(ini).Contains("UnknownFutureKey=keep_me") && !File.ReadAllText(ini).Contains("HudHidden"),
            "HudSettings keeps unknown key and never writes HudHidden");

        string extContent = "HudHotkeyVk=122\nHudHotkeyMods=0\n";
        File.WriteAllText(ini, extContent);
        Require(!reloaded.SaveHotkey(0x78, 0, out err) && err != null && File.ReadAllText(ini) == extContent,
            "HudSettings external modification refused without overwrite");

        File.WriteAllText(ini, "HudHotkeyVk=not_a_number\nHudHotkeyMods=99\n");
        var corrupt = HudSettings.Load(ini, out warn);
        var baks = Directory.GetFiles(root, "hud.ini.*.bak");
        Require(warn != null && corrupt.HotkeyVk == HudSettings.DefaultHotkeyVk && corrupt.HotkeyMods == 0 && baks.Length == 1,
            "HudSettings corrupt input warns, backs up and resets defaults");

        Require(HudSettings.ValidateHotkey(0x73, HudSettings.ModAlt, out _) == "Alt+F4 为系统关闭窗口快捷键，请换用其他按键。", "reject Alt+F4 with specific key");
        Require(HudSettings.ValidateHotkey(0x09, HudSettings.ModAlt, out _) == "Alt+Tab 为系统切换窗口快捷键，请换用其他按键。", "reject Alt+Tab with specific key");
        Require(HudSettings.ValidateHotkey(0x1B, HudSettings.ModAlt, out _) == "Alt+Esc 为系统保留快捷键，请换用其他按键。", "reject Alt+Esc with specific key");
        Require(HudSettings.ValidateHotkey(0x1B, HudSettings.ModCtrl, out _) == "Ctrl+Esc 为系统保留快捷键，请换用其他按键。", "reject Ctrl+Esc with specific key");
        Require(HudSettings.ValidateHotkey(0x5B, 0, out _) != null, "reject Win key");
        Require(HudSettings.ValidateHotkey(0x46, 0, out _) != null, "reject bare F");
        Require(HudSettings.ValidateHotkey(0x79, 0, out string f10Warn) == null && f10Warn == null, "accept F10");
        Require(HudSettings.ValidateHotkey(0x79, 0, out string conflictWarn, (_, _) => false) == null && conflictWarn != null,
            "warn on global hotkey conflict");
        Require(HudSettings.ValidateHotkey(0, 0, out _) == null, "accept cleared hotkey");

        // UTF-8 BOM file must not duplicate HudHotkeyVk into unknown keys.
        File.WriteAllText(ini, "HudHotkeyVk=122\nHudHotkeyMods=2\n", new UTF8Encoding(true));
        var bomLoaded = HudSettings.Load(ini, out warn);
        Require(warn == null && bomLoaded.HotkeyVk == 122 && bomLoaded.HotkeyMods == 2, "HudSettings parses UTF-8 BOM");
        Require(bomLoaded.SaveHotkey(121, 0, out string bomKey, out string bomDetail) && bomKey == null && bomDetail == "",
            "HudSettings resaves UTF-8 BOM cleanly");
        Require(File.ReadAllText(ini) == "HudHotkeyVk=121\nHudHotkeyMods=0\n", "HudSettings BOM resave leaves no duplicate key");

        // Read-only failure splits localized error key from exception detail and leaves no temp file.
        var fi = new FileInfo(ini);
        fi.IsReadOnly = true;
        try
        {
            Require(!bomLoaded.SaveHotkey(123, 0, out string failKey, out string failDetail) &&
                failKey == "保存 HUD 配置失败：" && !string.IsNullOrEmpty(failDetail),
                "HudSettings SaveHotkey splits localized key and detail on write failure");
            Require(Directory.GetFiles(root, "hud.ini.*.tmp").Length == 0,
                "HudSettings cleans up temp file on replace failure");
        }
        finally { fi.IsReadOnly = false; }

        // Valid custom hotkey + malformed line keeps custom hotkey and reports accurately.
        string mixedDir = Path.Combine(root, "mixed");
        Directory.CreateDirectory(mixedDir);
        string mixedIni = Path.Combine(mixedDir, "hud.ini");
        File.WriteAllText(mixedIni, "HudHotkeyVk=122\nHudHotkeyMods=2\nGARBAGE_LINE\n");
        var mixed = HudSettings.Load(mixedIni, out warn);
        Require(mixed.HotkeyVk == 122 && mixed.HotkeyMods == 2 && !mixed.BackupFailed &&
            warn == "HUD 配置含无效行，已保留有效快捷键并保留备份。" &&
            Directory.GetFiles(mixedDir, "hud.ini.*.bak").Length == 1,
            "HudSettings valid key + malformed line reports kept hotkey accurately");

        // Backup failure protects original file and blocks overwrite.
        string bfDir = Path.Combine(root, "backup-fail");
        Directory.CreateDirectory(bfDir);
        string bfIni = Path.Combine(bfDir, "hud.ini");
        const string bfContent = "HudHotkeyVk=122\nHudHotkeyMods=2\nBADLINE\n";
        File.WriteAllText(bfIni, bfContent);
        try
        {
            HudSettings.CopyBackupOverrideForTest = (_, _) => throw new IOException("simulated backup denial");
            var bf = HudSettings.Load(bfIni, out warn);
            Require(bf.BackupFailed && bf.SaveBlocked && warn != null && warn.Contains("备份失败") && !warn.Contains("并保留备份"),
                "HudSettings backup failure reports accurately without claiming backup succeeded");
            Require(!bf.SaveHotkey(121, 0, out string blkErr) && File.ReadAllText(bfIni) == bfContent,
                "HudSettings backup failure protects original from overwrite");
        }
        finally { HudSettings.CopyBackupOverrideForTest = null; }

        // Unrelated temp file must NOT be deleted when SaveHotkey fails.
        string keepTmp = mixedIni + ".other.tmp";
        File.WriteAllText(keepTmp, "keep-me");
        var fiMixed = new FileInfo(mixedIni);
        fiMixed.IsReadOnly = true;
        try
        {
            Require(!mixed.SaveHotkey(121, 0, out _) && File.Exists(keepTmp) && File.ReadAllText(keepTmp) == "keep-me",
                "HudSettings only cleans its own temp file");
        }
        finally { fiMixed.IsReadOnly = false; }

        // Backup deletion failure after commit still saves and restarts with new hotkey.
        string cleanDir = Path.Combine(root, "cleanup");
        Directory.CreateDirectory(cleanDir);
        string cleanIni = Path.Combine(cleanDir, "hud.ini");
        File.WriteAllText(cleanIni, "HudHotkeyVk=121\nHudHotkeyMods=0\n");
        var cleanCfg = HudSettings.Load(cleanIni, out warn);
        FileStream bakLock = null;
        cleanCfg.BeforeBackupDeleteForTest = bp => { bakLock = new FileStream(bp, FileMode.Open, FileAccess.Read, FileShare.None); };
        try
        {
            Require(cleanCfg.SaveHotkey(122, 2, out string cErr) && cErr == null &&
                cleanCfg.HotkeyVk == 122 && cleanCfg.HotkeyMods == 2 &&
                !string.IsNullOrEmpty(cleanCfg.LastCleanupWarningKey) &&
                !string.IsNullOrEmpty(cleanCfg.LastCleanupWarningDetail) &&
                cleanCfg.LastCleanupWarningDetail.Contains(".bak"),
                "HudSettings backup cleanup failure keeps committed save and warns with backup filename");
        }
        finally { bakLock?.Dispose(); }
        var cleanReload = HudSettings.Load(cleanIni, out warn);
        Require(cleanReload.HotkeyVk == 122 && cleanReload.HotkeyMods == 2,
            "HudSettings restarts with committed hotkey after cleanup failure");

        // Orphaned HudHotkeyMods without HudHotkeyVk must back up and warn accurately.
        string orphanDir = Path.Combine(root, "orphan-mods");
        Directory.CreateDirectory(orphanDir);
        string orphanIni = Path.Combine(orphanDir, "hud.ini");
        File.WriteAllText(orphanIni, "HudHotkeyMods=2\n");
        var orphan = HudSettings.Load(orphanIni, out warn);
        Require(orphan.HotkeyVk == HudSettings.DefaultHotkeyVk && orphan.HotkeyMods == 0 &&
            !string.IsNullOrEmpty(warn) && Directory.GetFiles(orphanDir, "hud.ini.*.bak").Length == 1,
            "HudSettings orphaned mods backs up and warns");

        // Invalid UTF-8 bytes written concurrently during replace must still be detected as byte conflict.
        string badUtf8Dir = Path.Combine(root, "bad-utf8");
        Directory.CreateDirectory(badUtf8Dir);
        string badUtf8Ini = Path.Combine(badUtf8Dir, "hud.ini");
        File.WriteAllText(badUtf8Ini, "HudHotkeyVk=121\nHudHotkeyMods=0\n");
        var badUtf8Cfg = HudSettings.Load(badUtf8Ini, out warn);
        byte[] rawExternal = new byte[] { 0xFF, 0xFE, 0x48, 0x75, 0x64, 0x80, 0x81 };
        badUtf8Cfg.BeforeReplaceForTest = fp => File.WriteAllBytes(fp, rawExternal);
        Require(!badUtf8Cfg.SaveHotkey(123, 0, out _, out _) && badUtf8Cfg.SaveBlocked &&
            File.ReadAllBytes(badUtf8Ini).AsSpan().SequenceEqual(rawExternal),
            "HudSettings detects and restores non-UTF8 concurrent edits byte-for-byte");

        // Concurrent edit racing after recheck and before File.Replace restores external version and saves draft.
        string raceDir = Path.Combine(root, "race");
        Directory.CreateDirectory(raceDir);
        string raceIni = Path.Combine(raceDir, "hud.ini");
        File.WriteAllText(raceIni, "HudHotkeyVk=121\nHudHotkeyMods=0\n");
        var raceCfg = HudSettings.Load(raceIni, out warn);
        const string externalRace = "HudHotkeyVk=122\nHudHotkeyMods=2\n";
        raceCfg.BeforeReplaceForTest = fp => File.WriteAllText(fp, externalRace);
        Require(!raceCfg.SaveHotkey(123, 0, out string rKey, out _) && raceCfg.SaveBlocked &&
            File.ReadAllText(raceIni) == externalRace &&
            Directory.GetFiles(raceDir, "hud.ini.*.draft").Length == 1 &&
            File.ReadAllText(Directory.GetFiles(raceDir, "hud.ini.*.draft")[0]).Contains("HudHotkeyVk=123"),
            "HudSettings displaced concurrent edit restores external file and preserves draft");

        // Third concurrent edit before restore must NOT be overwritten.
        string race2Dir = Path.Combine(root, "race2");
        Directory.CreateDirectory(race2Dir);
        string race2Ini = Path.Combine(race2Dir, "hud.ini");
        File.WriteAllText(race2Ini, "HudHotkeyVk=121\nHudHotkeyMods=0\n");
        var race2Cfg = HudSettings.Load(race2Ini, out warn);
        const string thirdRace = "HudHotkeyVk=120\nHudHotkeyMods=1\n";
        race2Cfg.BeforeReplaceForTest = fp => File.WriteAllText(fp, externalRace);
        race2Cfg.BeforeConflictRestoreForTest = fp => File.WriteAllText(fp, thirdRace);
        Require(!race2Cfg.SaveHotkey(123, 0, out _, out _) && race2Cfg.SaveBlocked &&
            File.ReadAllText(race2Ini) == thirdRace &&
            Directory.GetFiles(race2Dir, "hud.ini.*.bak").Length == 1 &&
            File.ReadAllText(Directory.GetFiles(race2Dir, "hud.ini.*.bak")[0]) == externalRace &&
            Directory.GetFiles(race2Dir, "hud.ini.*.draft").Length == 1,
            "HudSettings third edit during conflict remains active with both copies preserved");

        // Section 3 #1: Draft write failure + third edit before restore must NOT claim both copies were preserved.
        string race3Dir = Path.Combine(root, "race3-draftfail");
        Directory.CreateDirectory(race3Dir);
        string race3Ini = Path.Combine(race3Dir, "hud.ini");
        File.WriteAllText(race3Ini, "HudHotkeyVk=121\nHudHotkeyMods=0\n");
        var race3Cfg = HudSettings.Load(race3Ini, out warn);
        race3Cfg.WriteDraftOverrideForTest = (_, _) => false;
        race3Cfg.BeforeReplaceForTest = fp => File.WriteAllText(fp, externalRace);
        race3Cfg.BeforeConflictRestoreForTest = fp => File.WriteAllText(fp, thirdRace);
        Require(!race3Cfg.SaveHotkey(123, 0, out string r3Key, out string r3Detail) && race3Cfg.SaveBlocked &&
            race3Cfg.LastConflictDraftPath == null &&
            !string.IsNullOrEmpty(race3Cfg.LastConflictBackupPath) &&
            r3Key.Contains("仅保留外部副本") && !r3Key.Contains("保留双方副本") &&
            !r3Detail.Contains(".draft") && r3Detail.Contains(".bak"),
            "HudSettings draft failure + third edit before restore reports external copy only");

        // Section 3 #1: Draft write failure + third edit racing into restore File.Replace must NOT claim both copies were preserved.
        string race4Dir = Path.Combine(root, "race4-restore-draftfail");
        Directory.CreateDirectory(race4Dir);
        string race4Ini = Path.Combine(race4Dir, "hud.ini");
        File.WriteAllText(race4Ini, "HudHotkeyVk=121\nHudHotkeyMods=0\n");
        var race4Cfg = HudSettings.Load(race4Ini, out warn);
        race4Cfg.WriteDraftOverrideForTest = (_, _) => false;
        race4Cfg.BeforeReplaceForTest = fp => File.WriteAllText(fp, externalRace);
        race4Cfg.BeforeRestoreReplaceForTest = fp => File.WriteAllText(fp, thirdRace);
        Require(!race4Cfg.SaveHotkey(123, 0, out string r4Key, out string r4Detail) && race4Cfg.SaveBlocked &&
            race4Cfg.LastConflictDraftPath == null &&
            !string.IsNullOrEmpty(race4Cfg.LastConflictBackupPath) &&
            r4Key.Contains("仅保留外部副本") && !r4Key.Contains("保留双方副本") &&
            !r4Detail.Contains(".draft") && r4Detail.Contains(".displaced.bak") &&
            File.ReadAllText(race4Cfg.LastConflictBackupPath) == thirdRace &&
            File.ReadAllText(race4Ini) == externalRace,
            "HudSettings draft failure + third edit during restore reports external copy only");

        // Post-restore verification: locking displacedByRestore after File.Replace must report restore completed, NOT "未能恢复", and never cite stale priorBackup.
        string postRestDispDir = Path.Combine(root, "post-restore-disp-lock");
        Directory.CreateDirectory(postRestDispDir);
        string postRestDispIni = Path.Combine(postRestDispDir, "hud.ini");
        File.WriteAllText(postRestDispIni, "HudHotkeyVk=121\nHudHotkeyMods=0\n");
        var postRestDispCfg = HudSettings.Load(postRestDispIni, out warn);
        string capturedPriorName = null;
        FileStream dispLock = null;
        postRestDispCfg.BeforeReplaceForTest = fp => File.WriteAllText(fp, externalRace);
        postRestDispCfg.BeforeRestoreReplaceForTest = fp =>
        {
            var priors = Directory.GetFiles(postRestDispDir, "hud.ini.*.bak");
            if (priors.Length == 1) capturedPriorName = Path.GetFileName(priors[0]);
        };
        postRestDispCfg.AfterRestoreReplaceForTest = fp =>
        {
            var dispFiles = Directory.GetFiles(postRestDispDir, "hud.ini.*.displaced.bak");
            if (dispFiles.Length == 1) dispLock = new FileStream(dispFiles[0], FileMode.Open, FileAccess.Read, FileShare.None);
        };
        string dKey, dDetail;
        try
        {
            Require(!postRestDispCfg.SaveHotkey(123, 0, out dKey, out dDetail) &&
                postRestDispCfg.SaveBlocked &&
                postRestDispCfg.LastRestoreCompleted &&
                postRestDispCfg.LastVerificationPending &&
                !dKey.Contains("未能恢复") &&
                dKey.Contains("已执行外部版本恢复") &&
                (capturedPriorName == null || !dDetail.Contains(capturedPriorName)) &&
                dDetail.Contains(".displaced.bak") &&
                dDetail.Contains("不可读"),
                "HudSettings post-restore locked displaced backup reports restore completed and avoids stale prior backup");
        }
        finally { dispLock?.Dispose(); }
        string savedDispBak = postRestDispCfg.LastConflictBackupPath;
        string savedDispDraft = postRestDispCfg.LastConflictDraftPath;
        Require(!postRestDispCfg.SaveHotkey(124, 0, out string dKey2, out string dDetail2) &&
            dKey2 == dKey && dDetail2 == dDetail &&
            postRestDispCfg.LastRestoreCompleted && postRestDispCfg.LastVerificationPending &&
            postRestDispCfg.LastConflictBackupPath == savedDispBak &&
            postRestDispCfg.LastConflictDraftPath == savedDispDraft,
            "HudSettings blocked SaveHotkey preserves post-restore state and copy details");
        var reopenedAfterDisp = HudSettings.Load(postRestDispIni, out warn);
        Require(reopenedAfterDisp.HotkeyVk == 122 && reopenedAfterDisp.HotkeyMods == 2,
            "HudSettings reopen after locked displaced backup reads restored external hotkey");

        // Post-restore verification: locking active hud.ini after restore must report restore completed, NOT "未能恢复", and never cite stale priorBackup.
        string postRestActDir = Path.Combine(root, "post-restore-active-lock");
        Directory.CreateDirectory(postRestActDir);
        string postRestActIni = Path.Combine(postRestActDir, "hud.ini");
        File.WriteAllText(postRestActIni, "HudHotkeyVk=121\nHudHotkeyMods=0\n");
        var postRestActCfg = HudSettings.Load(postRestActIni, out warn);
        string capturedPriorAct = null;
        FileStream activeLock = null;
        postRestActCfg.BeforeReplaceForTest = fp => File.WriteAllText(fp, externalRace);
        postRestActCfg.BeforeRestoreReplaceForTest = fp =>
        {
            var priors = Directory.GetFiles(postRestActDir, "hud.ini.*.bak");
            if (priors.Length == 1) capturedPriorAct = Path.GetFileName(priors[0]);
        };
        postRestActCfg.AfterRestoreReplaceForTest = fp =>
        {
            activeLock = new FileStream(fp, FileMode.Open, FileAccess.Read, FileShare.None);
        };
        try
        {
            Require(!postRestActCfg.SaveHotkey(123, 0, out string aKey, out string aDetail) &&
                postRestActCfg.SaveBlocked &&
                postRestActCfg.LastRestoreCompleted &&
                postRestActCfg.LastVerificationPending &&
                !aKey.Contains("未能恢复") &&
                aKey.Contains("已执行外部版本恢复") &&
                (capturedPriorAct == null || !aDetail.Contains(capturedPriorAct)) &&
                aDetail.Contains("hud.ini [不可读]"),
                "HudSettings post-restore locked active file reports restore completed and flags active unreadable");
        }
        finally { activeLock?.Dispose(); }
        var reopenedAfterAct = HudSettings.Load(postRestActIni, out warn);
        Require(reopenedAfterAct.HotkeyVk == 122 && reopenedAfterAct.HotkeyMods == 2,
            "HudSettings reopen after locked active file reads restored external hotkey");

        // Normal replace verification: unreadable priorBackup must NOT fall into generic save failure.
        string priUnrDir = Path.Combine(root, "normal-replace-prior-lock");
        Directory.CreateDirectory(priUnrDir);
        string priUnrIni = Path.Combine(priUnrDir, "hud.ini");
        File.WriteAllText(priUnrIni, "HudHotkeyVk=121\nHudHotkeyMods=0\n");
        var priUnrCfg = HudSettings.Load(priUnrIni, out warn);
        FileStream priBakLock = null;
        priUnrCfg.BeforeVerifyPriorBackupForTest = bp => { priBakLock = new FileStream(bp, FileMode.Open, FileAccess.Read, FileShare.None); };
        try
        {
            Require(!priUnrCfg.SaveHotkey(123, 0, out string pKey, out string pDetail) &&
                priUnrCfg.SaveBlocked && priUnrCfg.LastVerificationPending &&
                !pKey.StartsWith("保存 HUD 配置失败", StringComparison.Ordinal) &&
                pKey.Contains("无法核验原备份") &&
                pDetail.Contains(".bak [不可读]") &&
                !string.IsNullOrEmpty(priUnrCfg.LastConflictDraftPath),
                "HudSettings normal replace unreadable prior backup sets verification-pending and blocks overwrite");
        }
        finally { priBakLock?.Dispose(); }
        Require(HudSettings.Load(priUnrIni, out warn).HotkeyVk == 123,
            "HudSettings reopen after unreadable prior backup reads committed hotkey");

        // Normal replace verification: unreadable active file after replace must set verification-pending.
        string normActDir = Path.Combine(root, "normal-replace-active-lock");
        Directory.CreateDirectory(normActDir);
        string normActIni = Path.Combine(normActDir, "hud.ini");
        File.WriteAllText(normActIni, "HudHotkeyVk=121\nHudHotkeyMods=0\n");
        var normActCfg = HudSettings.Load(normActIni, out warn);
        FileStream normActLock = null;
        normActCfg.BeforeVerifyActiveAfterReplaceForTest = fp => { normActLock = new FileStream(fp, FileMode.Open, FileAccess.Read, FileShare.None); };
        try
        {
            Require(!normActCfg.SaveHotkey(123, 0, out string nKey, out string nDetail) &&
                normActCfg.SaveBlocked && normActCfg.LastVerificationPending &&
                nKey.Contains("无法核验活动文件") && nDetail.Contains("hud.ini [不可读]"),
                "HudSettings normal replace unreadable active file sets verification-pending");
        }
        finally { normActLock?.Dispose(); }
        Require(HudSettings.Load(normActIni, out warn).HotkeyVk == 123,
            "HudSettings reopen after normal replace unreadable active file reads committed hotkey");

        // First creation Move verification: unreadable active file after Move must set verification-pending and keep draft.
        string moveDir = Path.Combine(root, "first-move-lock");
        Directory.CreateDirectory(moveDir);
        string moveIni = Path.Combine(moveDir, "hud.ini");
        var moveCfg = HudSettings.Load(moveIni, out warn);
        FileStream moveLock = null;
        moveCfg.BeforeVerifyAfterMoveForTest = fp => { moveLock = new FileStream(fp, FileMode.Open, FileAccess.Read, FileShare.None); };
        try
        {
            Require(!moveCfg.SaveHotkey(123, 0, out string mKey, out string mDetail) &&
                moveCfg.SaveBlocked && moveCfg.LastVerificationPending &&
                mKey.Contains("配置创建已执行") && mDetail.Contains("hud.ini [不可读]") &&
                !string.IsNullOrEmpty(moveCfg.LastConflictDraftPath),
                "HudSettings first create unreadable after Move sets verification-pending and saves draft");
        }
        finally { moveLock?.Dispose(); }
        Require(HudSettings.Load(moveIni, out warn).HotkeyVk == 123,
            "HudSettings reopen after first create lock reads committed hotkey");
    }

    private static void TestSnapshotParser()
    {
        const uint pid = 4242;
        const ulong created = 133000000000000000UL;
        string good =
            $"agent=A\nsession_pid={pid}\nsession_created={created}\nphase=ready\nselfCheck=ok\n" +
            "desired=hidden\nobserved=partial\nhudTargets=74\nvalidTargets=70\nzeroAlpha=35\nrewrites=5\n" +
            "hotkeyVk=121\nhotkeyMods=0\nerror=rewrite_limit\nEND\n";
        Require(HudStatusSnapshot.TryParse(good, pid, created, out var snap) &&
            snap.Observed == HudVisibility.Partial && snap.Desired == HudVisibility.Hidden &&
            snap.Rewrites == 5 && snap.Error == "rewrite_limit",
            "snapshot parses partial & rewrite_limit");
        Require(!HudStatusSnapshot.TryParse(good, pid + 1, created, out _), "snapshot rejects PID mismatch");
        Require(!HudStatusSnapshot.TryParse(good, pid, created + 1, out _), "snapshot rejects creationTime mismatch");
        Require(!HudStatusSnapshot.TryParse(good.Replace("END\n", ""), pid, created, out _), "snapshot rejects truncated message");
        Require(HudSessionManager.ParseGameKey($"{pid}/{created}", out var p2, out var c2) && p2 == pid && c2 == created,
            "ParseGameKey valid");
        Require(!HudSessionManager.ParseGameKey("0/123", out _, out _) &&
            !HudSessionManager.ParseGameKey("bad", out _, out _) &&
            !HudSessionManager.ParseGameKey("+4242/123", out _, out _) &&
            !HudSessionManager.ParseGameKey(" 4242/123", out _, out _),
            "ParseGameKey rejects invalid");
    }

    private static async Task TestSessionLifecycleAsync(string root)
    {
        const uint pid = 55110;
        const ulong created = 133999999999000001UL;
        string gameKey = $"{pid}/{created}";
        string prefix = "PPHudTest_" + Guid.NewGuid().ToString("N").Substring(0, 8);
        string pipeName = $"{prefix}.{pid}.{created}";
        int injectCalls = 0;
        HudInjectFunc mockInject = (uint p, ulong c, string dll, out int w32) =>
        {
            injectCalls++;
            w32 = 0;
            return 0;
        };

        // Create a dummy valid x64 PE header? We only test reconnect-before-inject and invalid DLL rejection.
        string badDll = Path.Combine(root, "bad.dll");
        File.WriteAllText(badDll, "not-a-pe");
        Require(!HudSessionManager.IsValidX64Dll(badDll), "IsValidX64Dll rejects non-PE");

        // 1. Reconnect to already-running hidden agent WITHOUT injecting
        using (var agent = new MockPipeAgent(pipeName, pid, created) { Desired = "hidden", Observed = "hidden", ZeroAlpha = 74 })
        using (var mgr = new HudSessionManager(injector: mockInject, pipePrefix: prefix))
        {
            bool ok = await mgr.ConnectOrSyncAsync(gameKey, badDll, 0x7A, HudSettings.ModCtrl, true, CancellationToken.None);
            Require(ok && injectCalls == 0 && mgr.ConnectionState == HudConnectionState.Connected &&
                mgr.LastStatus.Observed == HudVisibility.Hidden && mgr.LastStatus.ZeroAlpha == 74,
                "reconnects to existing hidden agent without double-injection and syncs real state");
            Require(agent.HotkeyVk == 0x7A && agent.HotkeyMods == HudSettings.ModCtrl,
                "hotkey pushed on connect");

            // Disconnect must NOT send SHOW
            agent.Commands.Clear();
            mgr.DetachLocal();
            Require(mgr.ConnectionState == HudConnectionState.Disconnected && !agent.Commands.Contains("SHOW") &&
                agent.Observed == "hidden",
                "detach leaves game HUD hidden without sending SHOW");

            // Reconnect again: still hidden! Restore explicitly.
            ok = await mgr.ConnectOrSyncAsync(gameKey, badDll, 0x79, 0, false, CancellationToken.None);
            Require(ok && mgr.LastStatus.Observed == HudVisibility.Hidden, "reopen reads still-hidden state");
            ok = await mgr.SetHiddenAsync(false, CancellationToken.None);
            Require(ok && mgr.LastStatus.Observed == HudVisibility.Shown && agent.Commands.Contains("SHOW"),
                "explicit restore transitions hidden->shown");

            // Unknown state must refuse blind hide/toggle
            agent.Observed = "unknown";
            agent.ValidTargets = 0;
            await mgr.RefreshStatusAsync(CancellationToken.None);
            agent.Commands.Clear();
            ok = await mgr.ToggleSafeAsync(CancellationToken.None);
            Require(!ok && !agent.Commands.Contains("HIDE") && !agent.Commands.Contains("SHOW"),
                "unknown observed state refuses blind toggle");

            // Unsupported self-check disables writes
            agent.Phase = "unsupported";
            agent.SelfCheckOk = false;
            await mgr.RefreshStatusAsync(CancellationToken.None);
            Require(mgr.ConnectionState == HudConnectionState.Unsupported, "unsupported phase mapped correctly");
            agent.Commands.Clear();
            ok = await mgr.SetHiddenAsync(true, CancellationToken.None);
            Require(!ok && !agent.Commands.Contains("HIDE"), "unsupported version blocks HIDE");

            // PID reuse / identity mismatch rejected
            agent.Phase = "ready";
            agent.SelfCheckOk = true;
            agent.OverrideReplyCreated = created + 999;
            ok = await mgr.RefreshStatusAsync(CancellationToken.None);
            Require(!ok && mgr.ConnectionState == HudConnectionState.Error, "PID reuse mismatch rejected");
        }

        // 2. Game session change clears old state without sending SHOW
        using (var mgr = new HudSessionManager(injector: mockInject, pipePrefix: prefix))
        {
            mgr.SyncSessionIdentity(gameKey);
            mgr.SyncSessionIdentity($"{pid}/{created + 1}");
            Require(mgr.ActiveCreated == created + 1 && mgr.LastStatus == null && mgr.ConnectionState == HudConnectionState.Disconnected,
                "new creationTime resets session state");
            mgr.SyncSessionIdentity(null);
            Require(mgr.ActivePid == 0 && mgr.ConnectionState == HudConnectionState.Disconnected,
                "null session identity resets state");
        }

        // 3. Access denied (error 5) surfaced cleanly
        string fakeDll = Path.Combine(root, "fake_x64.dll");
        byte[] pe = new byte[256];
        pe[0] = 0x4D; pe[1] = 0x5A;
        BitConverter.GetBytes(0x80).CopyTo(pe, 0x3C);
        pe[0x80] = 0x50; pe[0x81] = 0x45;
        BitConverter.GetBytes((ushort)0x8664).CopyTo(pe, 0x84);
        File.WriteAllBytes(fakeDll, pe);
        Require(HudSessionManager.IsValidX64Dll(fakeDll), "IsValidX64Dll accepts valid x64 PE header");

        HudInjectFunc deniedInject = (uint p, ulong c, string dll, out int w32) => { w32 = 5; return 5; };
        using (var mgr = new HudSessionManager(injector: deniedInject, pipePrefix: prefix + "_none"))
        {
            bool ok = await mgr.ConnectOrSyncAsync(gameKey, fakeDll, 0x79, 0, true, CancellationToken.None);
            Require(!ok && mgr.ConnectionState == HudConnectionState.AccessDenied, "error 5 maps to AccessDenied");
        }

        // 4. Initializing -> Connected auto-pushes saved pending hotkey
        string initPrefix = prefix + "Init";
        using (var agent = new MockPipeAgent($"{initPrefix}.{pid}.{created}", pid, created) { Phase = "initializing", SelfCheckOk = false, HotkeyVk = 0x79, HotkeyMods = 0 })
        using (var mgr = new HudSessionManager(injector: mockInject, pipePrefix: initPrefix))
        {
            bool ok = await mgr.ConnectOrSyncAsync(gameKey, fakeDll, 0x7A, HudSettings.ModCtrl, false, CancellationToken.None);
            Require(ok && mgr.ConnectionState == HudConnectionState.Initializing && agent.HotkeyVk == 0x79,
                "initializing defers hotkey push");
            agent.Phase = "ready";
            agent.SelfCheckOk = true;
            ok = await mgr.RefreshStatusAsync(CancellationToken.None);
            Require(ok && mgr.ConnectionState == HudConnectionState.Connected &&
                agent.HotkeyVk == 0x7A && agent.HotkeyMods == HudSettings.ModCtrl,
                "initializing->connected auto-pushes pending hotkey");
        }

        // 5. In-flight STATUS reply after DetachLocal/session switch does NOT clobber state
        var stallEntered = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var stallRelease = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        var slowTransport = new DelegateTransport(async (pn, cmd, ms, ct) =>
        {
            stallEntered.TrySetResult(true);
            return await stallRelease.Task.ConfigureAwait(false);
        });
        using (var mgr = new HudSessionManager(transport: slowTransport, injector: mockInject, pipePrefix: prefix + "Stale"))
        {
            mgr.SyncSessionIdentity(gameKey);
            var staleTask = mgr.RefreshStatusAsync(CancellationToken.None);
            await stallEntered.Task;
            mgr.DetachLocal();
            stallRelease.SetResult($"agent=A\nsession_pid={pid}\nsession_created={created}\nphase=ready\nselfCheck=ok\ndesired=hidden\nobserved=hidden\nhudTargets=1\nvalidTargets=1\nzeroAlpha=1\nEND\n");
            bool staleOk = await staleTask;
            Require(!staleOk && mgr.ConnectionState == HudConnectionState.Disconnected && mgr.LastStatus == null,
                "stale in-flight STATUS does not clobber detached session");
        }

        // 6. ConnectOrSyncAsync returns false if hotkey push fails and drops connection
        int callNum = 0;
        var dropOnHotkey = new DelegateTransport((pn, cmd, ms, ct) =>
        {
            callNum++;
            if (cmd == "STATUS")
                return Task.FromResult($"agent=A\nsession_pid={pid}\nsession_created={created}\nphase=ready\nselfCheck=ok\ndesired=shown\nobserved=shown\nhudTargets=1\nvalidTargets=1\nzeroAlpha=0\nEND\n");
            return Task.FromException<string>(new IOException("dropped"));
        });
        using (var mgr = new HudSessionManager(transport: dropOnHotkey, injector: mockInject, pipePrefix: prefix + "Drop"))
        {
            bool ok = await mgr.ConnectOrSyncAsync(gameKey, fakeDll, 0x7A, 0, false, CancellationToken.None);
            Require(!ok && mgr.ConnectionState == HudConnectionState.Disconnected && callNum == 2,
                "ConnectOrSyncAsync returns false when hotkey push drops connection");
        }

        // 7. NamedPipeHudTransport enforces read timeout when pipe stalls
        string stallPipe = prefix + "_stall";
        using (var stallCts = new CancellationTokenSource())
        {
            var serverTask = Task.Run(async () =>
            {
                try
                {
                    using var server = new NamedPipeServerStream(stallPipe, PipeDirection.InOut, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous);
                    await server.WaitForConnectionAsync(stallCts.Token).ConfigureAwait(false);
                    await Task.Delay(5000, stallCts.Token).ConfigureAwait(false);
                }
                catch { }
            });
            var sw = System.Diagnostics.Stopwatch.StartNew();
            bool timedOut = false;
            try
            {
                await NamedPipeHudTransport.Instance.SendAsync(stallPipe, "STATUS", 300, CancellationToken.None);
            }
            catch (TimeoutException) { timedOut = true; }
            catch (IOException) { timedOut = true; }
            sw.Stop();
            stallCts.Cancel();
            try { using var poke = new NamedPipeClientStream(".", stallPipe, PipeDirection.InOut); poke.Connect(50); } catch { }
            await Task.WhenAny(serverTask, Task.Delay(500));
            Require(timedOut && sw.ElapsedMilliseconds < 2500, $"NamedPipeHudTransport times out on stalled server ({sw.ElapsedMilliseconds}ms)");
        }
    }

    private sealed class DelegateTransport : IHudTransport
    {
        private readonly Func<string, string, int, CancellationToken, Task<string>> handler;
        public DelegateTransport(Func<string, string, int, CancellationToken, Task<string>> handler) => this.handler = handler;
        public Task<string> SendAsync(string pipeName, string command, int timeoutMs, CancellationToken ct) =>
            handler(pipeName, command, timeoutMs, ct);
    }

    private static void TestRepoHygiene()
    {
        string agentSrc = File.ReadAllText("src/HudAgent/PetitPlanetHudAgent.c");
        foreach (string forbidden in new[] { "C:\\", "D:\\", "Users\\", "AppData", "CreateFileA", "CreateFileW", "fopen(", "Handoff", "Plugins/" })
            Require(!agentSrc.Contains(forbidden, StringComparison.OrdinalIgnoreCase), $"agent source excludes '{forbidden}'");
        Require(!System.Text.RegularExpressions.Regex.IsMatch(agentSrc, @"\b\d{8,10}\b"),
            "agent source excludes long numeric identifiers");

        // Lite build script must never include any HUD source.
        string buildPs1 = File.ReadAllText("scripts/build.ps1");
        Require(!buildPs1.Contains("Hud", StringComparison.OrdinalIgnoreCase), "Lite build script excludes HUD");
    }

    public static int Main()
    {
        string root = Path.Combine(Path.GetTempPath(), "pp-hud-tests-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            PetitPlanetFpsUnlocker.AppLifetime.Isolate(root);
            TestSettings(root);
            TestSnapshotParser();
            TestSessionLifecycleAsync(root).GetAwaiter().GetResult();
            TestRepoHygiene();
            Console.WriteLine($"ALL HUD TESTS PASSED ({passed})");
            return 0;
        }
        finally
        {
            try { Directory.Delete(root, true); } catch { }
        }
    }
}
