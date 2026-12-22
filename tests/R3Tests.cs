using System;
using System.IO;

namespace PetitPlanetFpsUnlocker.Tests
{
    internal static partial class SelfTests
    {
        private static void TestR3DisplacedEdit()
        {
            string dir = Path.Combine(AppLifetime.TestRoot, "p101-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            try
            {
                string path = Path.Combine(dir, "race.ini"), message;
                File.WriteAllText(path, "TargetFps=120");
                var editor = AppConfig.OpenShared(path, out message);
                string stage = path + ".tmp";
                File.WriteAllText(stage, "TargetFps=144");
                // Inject a non-cooperating edit after the final optimistic check.
                File.WriteAllText(path, "TargetFps=165");
                bool conflict = false;
                string errText = "";
                try { editor.ReplaceShared(stage, path); }
                catch (IOException ex)
                {
                    errText = ex.Message;
                    var drafts = Directory.GetFiles(dir, "race.ini.*.draft");
                    conflict = drafts.Length == 1 && errText.Contains(Path.GetFileName(drafts[0]))
                        && errText.Contains("TargetFps=165")
                        && File.ReadAllText(drafts[0]) == "TargetFps=144";
                }
                Assert(conflict && File.ReadAllText(path) == "TargetFps=165",
                    "Displaced edit must restore external 165 as active and preserve our 144 draft");
                Assert(editor.LastSaveOutcome == AppConfig.SaveOutcome.DisplacedConflictRestored && editor.WriteBlocked,
                    "Displaced conflict must block automatic retry");
                Assert(AppConfig.OpenShared(path, out message).TargetFps == 165,
                    "Reopening after displaced conflict must read external 165");
                Assert(!editor.SaveShared(path, out message) && File.ReadAllText(path) == "TargetFps=165",
                    "Stale editor cannot silently retry");

                // Third edit injected BEFORE restore must NOT be overwritten.
                string path2 = Path.Combine(dir, "race-third.ini");
                File.WriteAllText(path2, "TargetFps=120");
                var editor2 = AppConfig.OpenShared(path2, out message);
                string stage2 = path2 + ".tmp";
                File.WriteAllText(stage2, "TargetFps=144");
                File.WriteAllText(path2, "TargetFps=165");
                editor2.BeforeConflictRestoreForTest = delegate(string p) { File.WriteAllText(p, "TargetFps=240"); };
                bool thirdProtected = false;
                try { editor2.ReplaceShared(stage2, path2); }
                catch (IOException ex)
                {
                    var baks = Directory.GetFiles(dir, "race-third.ini.*.bak");
                    var drafts = Directory.GetFiles(dir, "race-third.ini.*.draft");
                    thirdProtected = baks.Length == 1 && drafts.Length == 1
                        && File.ReadAllText(baks[0]) == "TargetFps=165"
                        && File.ReadAllText(drafts[0]) == "TargetFps=144"
                        && ex.Message.Contains("TargetFps=240")
                        && ex.Message.Contains(Path.GetFileName(baks[0]))
                        && ex.Message.Contains(Path.GetFileName(drafts[0]));
                }
                Assert(thirdProtected && File.ReadAllText(path2) == "TargetFps=240" &&
                    editor2.LastSaveOutcome == AppConfig.SaveOutcome.DisplacedConflictUnrestored &&
                    editor2.WriteBlocked && AppConfig.OpenShared(path2, out message).TargetFps == 240,
                    "Third edit before restore must remain active with both prior and draft preserved");

                // Before-last-check conflict via SaveShared must leave external 165 untouched.
                string pathBefore = Path.Combine(dir, "race-before.ini");
                File.WriteAllText(pathBefore, "TargetFps=120");
                var editorBefore = AppConfig.OpenShared(pathBefore, out message);
                editorBefore.TargetFps = 144;
                File.WriteAllText(pathBefore, "TargetFps=165");
                Assert(!editorBefore.SaveShared(pathBefore, out message) &&
                    File.ReadAllText(pathBefore) == "TargetFps=165" &&
                    editorBefore.LastSaveOutcome == AppConfig.SaveOutcome.NotWritten &&
                    AppConfig.OpenShared(pathBefore, out message).TargetFps == 165,
                    "External edit before final check must be preserved without overwriting");

                // SaveLanguage must update active file without disturbing target FPS and respect WriteBlocked.
                var activeProp = typeof(AppConfig).GetProperty("ActiveConfigFilePath");
                string oldActive = AppConfig.ActiveConfigFilePath;
                try
                {
                    string pathLang = Path.Combine(dir, "lang-cleanup.ini");
                    File.WriteAllText(pathLang, "TargetFps=120\nMainLanguage=zh-CN\nLiteLanguage=zh-CN\n");
                    activeProp.SetValue(null, pathLang, null);
                    var editorLang = AppConfig.OpenShared(pathLang, out message);
                    Assert(editorLang.SaveLanguage(false, "en", null, out message) &&
                        editorLang.MainLanguage == "en" && editorLang.TargetFps == 120 &&
                        AppConfig.OpenShared(pathLang, out message).MainLanguage == "en",
                        "SaveLanguage updates language without disturbing target FPS");
                    Assert(!editor2.SaveLanguage(false, "ja", null, out message) &&
                        editor2.WriteBlocked && AppConfig.OpenShared(pathLang, out message).MainLanguage == "en",
                        "WriteBlocked editor refuses SaveLanguage");
                }
                finally { activeProp.SetValue(null, oldActive, null); }

                // Real post-restore mutation test: third writer modifies active file right after restore File.Replace.
                string pathPost = Path.Combine(dir, "race-post-restore.ini");
                File.WriteAllText(pathPost, "TargetFps=120");
                var editorPost = AppConfig.OpenShared(pathPost, out message);
                string stagePost = pathPost + ".tmp";
                File.WriteAllText(stagePost, "TargetFps=144");
                File.WriteAllText(pathPost, "TargetFps=165");
                editorPost.AfterConflictRestoreForTest = delegate(string p) { File.WriteAllText(p, "TargetFps=300"); };
                bool postMutated = false;
                try { editorPost.ReplaceShared(stagePost, pathPost); }
                catch (IOException ex)
                {
                    postMutated = ex.Message.Contains("恢复后活动文件再次发生变化") &&
                        ex.Message.Contains("TargetFps=300") &&
                        editorPost.LastSaveOutcome == AppConfig.SaveOutcome.DisplacedConflictUnrestored &&
                        editorPost.WriteBlocked;
                }
                Assert(postMutated && File.ReadAllText(pathPost) == "TargetFps=300" &&
                    AppConfig.OpenShared(pathPost, out message).TargetFps == 300,
                    "Post-restore mutation must be classified as DisplacedConflictUnrestored and preserve 300");

                // Already-blocked editor refuses subsequent SaveShared.
                Assert(editor2.WriteBlocked && !editor2.SaveShared(path2, out message) &&
                    File.ReadAllText(path2) == "TargetFps=240",
                    "WriteBlocked editor refuses subsequent SaveShared");

                // Priority Fix B1: First creation (File.Move) followed by unreadable active file -> VerificationPending (NOT NotWritten).
                string pathFirst = Path.Combine(dir, "first-unreadable.ini");
                var editorFirst = AppConfig.OpenShared(pathFirst, out message);
                editorFirst.TargetFps = 144;
                FileStream lockFirst = null;
                editorFirst.BeforeVerifyAfterMoveForTest = delegate(string p)
                {
                    lockFirst = new FileStream(p, FileMode.Open, FileAccess.Read, FileShare.None);
                };
                try
                {
                    Assert(!editorFirst.SaveShared(pathFirst, out message) &&
                        editorFirst.LastSaveOutcome == AppConfig.SaveOutcome.VerificationPending &&
                        editorFirst.WriteBlocked &&
                        message.Contains("结果待核实") &&
                        !string.IsNullOrEmpty(editorFirst.LastConflictDraftPath) &&
                        File.ReadAllText(editorFirst.LastConflictDraftPath).Contains("TargetFps=144"),
                        "First creation unreadable after Move must report VerificationPending and preserve draft");
                }
                finally { if (lockFirst != null) lockFirst.Dispose(); }
                // Once readable, refusing overwrite remains until resync, and repeated SaveShared/SaveLanguage/SaveOptions must preserve outcome & draft path without writing disk.
                var activePropFirst = typeof(AppConfig).GetProperty("ActiveConfigFilePath");
                string oldActiveFirst = AppConfig.ActiveConfigFilePath;
                try
                {
                    activePropFirst.SetValue(null, pathFirst, null);
                    string savedDraftFirst = editorFirst.LastConflictDraftPath;
                    string savedReasonFirst = editorFirst.WriteBlockedReason;
                    byte[] diskBytesBefore = File.ReadAllBytes(pathFirst);
                    int filesBefore = Directory.GetFiles(dir, "first-unreadable.ini*").Length;
                    Assert(!editorFirst.SaveShared(pathFirst, out message) &&
                        editorFirst.WriteBlocked &&
                        editorFirst.LastSaveOutcome == AppConfig.SaveOutcome.VerificationPending &&
                        editorFirst.WriteBlockedReason == savedReasonFirst &&
                        message == savedReasonFirst &&
                        editorFirst.LastConflictDraftPath == savedDraftFirst &&
                        File.Exists(savedDraftFirst),
                        "Blocked SaveShared after first-create VerificationPending preserves outcome, reason, and draft path");
                    Assert(!editorFirst.SaveLanguage(false, "en", null, out message) &&
                        editorFirst.WriteBlocked &&
                        editorFirst.LastSaveOutcome == AppConfig.SaveOutcome.VerificationPending &&
                        editorFirst.WriteBlockedReason == savedReasonFirst &&
                        message == savedReasonFirst &&
                        editorFirst.LastConflictDraftPath == savedDraftFirst,
                        "Blocked SaveLanguage after first-create VerificationPending preserves outcome, reason, and draft path");
                    var optDraftFirst = editorFirst.Snapshot();
                    optDraftFirst.AutoClose = true;
                    Assert(optDraftFirst.WriteBlocked &&
                        optDraftFirst.LastSaveOutcome == AppConfig.SaveOutcome.VerificationPending &&
                        optDraftFirst.LastConflictDraftPath == savedDraftFirst &&
                        !editorFirst.SaveOptions(optDraftFirst, out message) &&
                        editorFirst.WriteBlocked &&
                        editorFirst.LastSaveOutcome == AppConfig.SaveOutcome.VerificationPending &&
                        editorFirst.WriteBlockedReason == savedReasonFirst &&
                        message == savedReasonFirst &&
                        editorFirst.LastConflictDraftPath == savedDraftFirst,
                        "Blocked SaveOptions after first-create VerificationPending preserves outcome, reason, and draft path");
                    Assert(BytesEqual(File.ReadAllBytes(pathFirst), diskBytesBefore) &&
                        Directory.GetFiles(dir, "first-unreadable.ini*").Length == filesBefore,
                        "Blocked repeated saves after first-create VerificationPending never write disk");
                }
                finally { activePropFirst.SetValue(null, oldActiveFirst, null); }
                Assert(editorFirst.TryResyncFromActive(pathFirst, out message) && !editorFirst.WriteBlocked &&
                    editorFirst.TargetFps == 144 && AppConfig.OpenShared(pathFirst, out message).TargetFps == 144,
                    "TryResyncFromActive syncs to actual active file after unlock");

                // Priority Fix B2: Replace followed by unreadable prior backup -> VerificationPending, prior & draft kept.
                string pathBakUnr = Path.Combine(dir, "bak-unreadable.ini");
                File.WriteAllText(pathBakUnr, "TargetFps=120\nMainLanguage=zh-CN\nLiteLanguage=en\n");
                var editorBakUnr = AppConfig.OpenShared(pathBakUnr, out message);
                var staleOptBak = editorBakUnr.Snapshot();
                staleOptBak.AutoClose = !editorBakUnr.AutoClose;
                editorBakUnr.TargetFps = 165;
                FileStream lockPrior = null;
                editorBakUnr.BeforeVerifyPriorBackupForTest = delegate(string bakPath)
                {
                    lockPrior = new FileStream(bakPath, FileMode.Open, FileAccess.Read, FileShare.None);
                };
                try
                {
                    Assert(!editorBakUnr.SaveShared(pathBakUnr, out message) &&
                        editorBakUnr.LastSaveOutcome == AppConfig.SaveOutcome.VerificationPending &&
                        editorBakUnr.WriteBlocked &&
                        message.Contains("结果待核实") &&
                        !string.IsNullOrEmpty(editorBakUnr.LastConflictBackupPath) &&
                        !string.IsNullOrEmpty(editorBakUnr.LastConflictDraftPath),
                        "Replace with unreadable prior backup must report VerificationPending and keep copies");
                }
                finally { if (lockPrior != null) lockPrior.Dispose(); }
                // Repeated blocked SaveShared/SaveLanguage/SaveOptions after replace VerificationPending must preserve outcome & both copy paths.
                var activePropBak = typeof(AppConfig).GetProperty("ActiveConfigFilePath");
                string oldActiveBak = AppConfig.ActiveConfigFilePath;
                try
                {
                    activePropBak.SetValue(null, pathBakUnr, null);
                    string savedBak = editorBakUnr.LastConflictBackupPath;
                    string savedDraft = editorBakUnr.LastConflictDraftPath;
                    string savedReason = editorBakUnr.WriteBlockedReason;
                    byte[] diskBefore = File.ReadAllBytes(pathBakUnr);
                    int countBefore = Directory.GetFiles(dir, "bak-unreadable.ini*").Length;
                    var optBak = editorBakUnr.Snapshot();
                    optBak.AutoClose = true;
                    Assert(!editorBakUnr.SaveShared(pathBakUnr, out message) &&
                        editorBakUnr.LastSaveOutcome == AppConfig.SaveOutcome.VerificationPending &&
                        !editorBakUnr.SaveLanguage(false, "ja", null, out message) &&
                        editorBakUnr.LastSaveOutcome == AppConfig.SaveOutcome.VerificationPending &&
                        !editorBakUnr.SaveOptions(optBak, out message) &&
                        editorBakUnr.LastSaveOutcome == AppConfig.SaveOutcome.VerificationPending &&
                        editorBakUnr.WriteBlockedReason == savedReason &&
                        editorBakUnr.LastConflictBackupPath == savedBak &&
                        editorBakUnr.LastConflictDraftPath == savedDraft &&
                        File.Exists(savedBak) && File.Exists(savedDraft) &&
                        BytesEqual(File.ReadAllBytes(pathBakUnr), diskBefore) &&
                        Directory.GetFiles(dir, "bak-unreadable.ini*").Length == countBefore,
                        "Blocked SaveShared/SaveLanguage/SaveOptions after replace prior-backup VerificationPending preserve outcome and copy paths without disk writes");
                    // Even a stale snapshot captured BEFORE WriteBlocked (with matching disk content) must NOT bypass WriteBlocked.
                    byte[] savedDisk = File.ReadAllBytes(pathBakUnr);
                    try
                    {
                        File.WriteAllText(pathBakUnr, "TargetFps=120\nMainLanguage=en\nLiteLanguage=zh-CN\n");
                        Assert(!editorBakUnr.SaveOptions(staleOptBak, out message) &&
                            editorBakUnr.LastSaveOutcome == AppConfig.SaveOutcome.VerificationPending &&
                            editorBakUnr.WriteBlockedReason == savedReason &&
                            editorBakUnr.LastConflictBackupPath == savedBak &&
                            editorBakUnr.LastConflictDraftPath == savedDraft &&
                            !File.ReadAllText(pathBakUnr).Contains("AutoClose="),
                            "Stale pre-block snapshot passed to SaveOptions cannot bypass WriteBlocked or overwrite blocked state");
                    }
                    finally { File.WriteAllBytes(pathBakUnr, savedDisk); }
                }
                finally { activePropBak.SetValue(null, oldActiveBak, null); }
                Assert(File.ReadAllText(editorBakUnr.LastConflictBackupPath).Contains("TargetFps=120") &&
                    AppConfig.OpenShared(pathBakUnr, out message).TargetFps == 165 &&
                    editorBakUnr.TryResyncFromActive(pathBakUnr, out message) && editorBakUnr.TargetFps == 165,
                    "Both prior backup and active file survive unreadable backup check and resync succeeds");

                // Priority Fix B3: Replace followed by third modification of active file (even when prior == revision).
                string pathThirdAfter = Path.Combine(dir, "third-after-replace.ini");
                File.WriteAllText(pathThirdAfter, "TargetFps=120\nMainLanguage=en\nLiteLanguage=zh-CN\n");
                var editorThirdAfter = AppConfig.OpenShared(pathThirdAfter, out message);
                editorThirdAfter.TargetFps = 165;
                editorThirdAfter.BeforeVerifyActiveAfterReplaceForTest = delegate(string p)
                {
                    File.WriteAllText(p, "TargetFps=240\nMainLanguage=ja\nLiteLanguage=en\n");
                };
                Assert(!editorThirdAfter.SaveShared(pathThirdAfter, out message) &&
                    editorThirdAfter.LastSaveOutcome == AppConfig.SaveOutcome.DisplacedConflictUnrestored &&
                    editorThirdAfter.WriteBlocked &&
                    message.Contains("TargetFps=240") &&
                    !string.IsNullOrEmpty(editorThirdAfter.LastConflictBackupPath) &&
                    !string.IsNullOrEmpty(editorThirdAfter.LastConflictDraftPath),
                    "Third write after Replace must not report NotWritten and must retain prior + draft");
                Assert(AppConfig.OpenShared(pathThirdAfter, out message).TargetFps == 240 &&
                    AppConfig.OpenShared(pathThirdAfter, out message).MainLanguage == "ja" &&
                    AppConfig.OpenShared(pathThirdAfter, out message).LiteLanguage == "en",
                    "Both editions reopen the third modification after Replace");

                // Priority Fix B3b: Replace followed by unreadable active file (even when prior == revision) -> VerificationPending.
                string pathActiveUnr = Path.Combine(dir, "active-unreadable-after-replace.ini");
                File.WriteAllText(pathActiveUnr, "TargetFps=120\nMainLanguage=en\nLiteLanguage=zh-CN\n");
                var editorActiveUnr = AppConfig.OpenShared(pathActiveUnr, out message);
                editorActiveUnr.TargetFps = 155;
                FileStream lockActive = null;
                editorActiveUnr.BeforeVerifyActiveAfterReplaceForTest = delegate(string p)
                {
                    lockActive = new FileStream(p, FileMode.Open, FileAccess.Read, FileShare.None);
                };
                try
                {
                    Assert(!editorActiveUnr.SaveShared(pathActiveUnr, out message) &&
                        editorActiveUnr.LastSaveOutcome == AppConfig.SaveOutcome.VerificationPending &&
                        editorActiveUnr.WriteBlocked &&
                        message.Contains("结果待核实") &&
                        !string.IsNullOrEmpty(editorActiveUnr.LastConflictBackupPath) &&
                        !string.IsNullOrEmpty(editorActiveUnr.LastConflictDraftPath),
                        "Replace with unreadable active file must report VerificationPending and keep copies");
                }
                finally { if (lockActive != null) lockActive.Dispose(); }
                // Repeated blocked calls after active-file unreadable post-replace must preserve VerificationPending & both copies.
                var activePropAct = typeof(AppConfig).GetProperty("ActiveConfigFilePath");
                string oldActiveAct = AppConfig.ActiveConfigFilePath;
                try
                {
                    activePropAct.SetValue(null, pathActiveUnr, null);
                    string savedBak = editorActiveUnr.LastConflictBackupPath;
                    string savedDraft = editorActiveUnr.LastConflictDraftPath;
                    byte[] diskBefore = File.ReadAllBytes(pathActiveUnr);
                    var optAct = editorActiveUnr.Snapshot();
                    optAct.Priority = 1;
                    Assert(!editorActiveUnr.SaveShared(pathActiveUnr, out message) &&
                        !editorActiveUnr.SaveLanguage(false, "ko", null, out message) &&
                        !editorActiveUnr.SaveOptions(optAct, out message) &&
                        editorActiveUnr.LastSaveOutcome == AppConfig.SaveOutcome.VerificationPending &&
                        editorActiveUnr.LastConflictBackupPath == savedBak &&
                        editorActiveUnr.LastConflictDraftPath == savedDraft &&
                        BytesEqual(File.ReadAllBytes(pathActiveUnr), diskBefore),
                        "Blocked calls after active-unreadable-after-replace preserve VerificationPending and copy paths");
                }
                finally { activePropAct.SetValue(null, oldActiveAct, null); }
                Assert(AppConfig.OpenShared(pathActiveUnr, out message).TargetFps == 155 &&
                    editorActiveUnr.TryResyncFromActive(pathActiveUnr, out message) && editorActiveUnr.TargetFps == 155,
                    "Active file unreadable after Replace resyncs once unlocked");

                // Priority Fix B4: Draft write failure during VerificationPending must report failure honestly.
                string pathDraftFail = Path.Combine(dir, "first-draft-fail.ini");
                var editorDraftFail = AppConfig.OpenShared(pathDraftFail, out message);
                editorDraftFail.TargetFps = 180;
                FileStream lockFirst2 = null;
                editorDraftFail.BeforeVerifyAfterMoveForTest = delegate(string p)
                {
                    lockFirst2 = new FileStream(p, FileMode.Open, FileAccess.Read, FileShare.None);
                };
                editorDraftFail.WriteDraftOverrideForTest = delegate(string fp, byte[] b) { return false; };
                try
                {
                    Assert(!editorDraftFail.SaveShared(pathDraftFail, out message) &&
                        editorDraftFail.LastSaveOutcome == AppConfig.SaveOutcome.VerificationPending &&
                        editorDraftFail.LastConflictDraftPath == null &&
                        message.Contains("本次编辑副本写入失败") &&
                        !message.Contains("本次编辑保存在"),
                        "VerificationPending reports draft write failure accurately");
                }
                finally { if (lockFirst2 != null) lockFirst2.Dispose(); }

                // Priority Fix B5: Unreadable displacedByRestore after restore must NOT label it as a third write.
                string pathDispUnr = Path.Combine(dir, "displaced-unreadable.ini");
                File.WriteAllText(pathDispUnr, "TargetFps=120");
                var editorDispUnr = AppConfig.OpenShared(pathDispUnr, out message);
                string stageDispUnr = pathDispUnr + ".tmp";
                File.WriteAllText(stageDispUnr, "TargetFps=144");
                File.WriteAllText(pathDispUnr, "TargetFps=165");
                FileStream lockDisp = null;
                editorDispUnr.AfterConflictRestoreForTest = delegate(string p)
                {
                    string[] displaced = Directory.GetFiles(dir, "displaced-unreadable.ini.*.displaced.bak");
                    if (displaced.Length == 1)
                        lockDisp = new FileStream(displaced[0], FileMode.Open, FileAccess.Read, FileShare.None);
                };
                bool dispUnrOk = false;
                try
                {
                    try { editorDispUnr.ReplaceShared(stageDispUnr, pathDispUnr); }
                    catch (IOException ex)
                    {
                        dispUnrOk = editorDispUnr.LastSaveOutcome == AppConfig.SaveOutcome.VerificationPending &&
                            ex.Message.Contains("被替换的备份副本保存在 ") &&
                            !ex.Message.Contains("第三次写入保存在 ");
                    }
                }
                finally { if (lockDisp != null) lockDisp.Dispose(); }
                Assert(dispUnrOk, "Unreadable displaced backup must not mislabel it as a third write");

                // Priority Fix B6: !draftSaved + missing displacedByRestore after restore must NOT claim draft was saved.
                string pathDispMiss = Path.Combine(dir, "displaced-missing.ini");
                File.WriteAllText(pathDispMiss, "TargetFps=120");
                var editorDispMiss = AppConfig.OpenShared(pathDispMiss, out message);
                string stageDispMiss = pathDispMiss + ".tmp";
                File.WriteAllText(stageDispMiss, "TargetFps=144");
                File.WriteAllText(pathDispMiss, "TargetFps=165");
                editorDispMiss.WriteDraftOverrideForTest = delegate(string fp, byte[] b) { return false; };
                editorDispMiss.AfterConflictRestoreForTest = delegate(string p)
                {
                    string[] displaced = Directory.GetFiles(dir, "displaced-missing.ini.*.displaced.bak");
                    if (displaced.Length == 1) File.Delete(displaced[0]);
                };
                bool dispMissOk = false;
                try { editorDispMiss.ReplaceShared(stageDispMiss, pathDispMiss); }
                catch (IOException ex)
                {
                    dispMissOk = editorDispMiss.LastSaveOutcome == AppConfig.SaveOutcome.VerificationPending &&
                        editorDispMiss.LastConflictDraftPath == null &&
                        ex.Message.Contains("本次编辑副本写入失败") &&
                        !ex.Message.Contains("本次编辑保存在 ");
                }
                Assert(dispMissOk, "Missing displaced backup when draft write failed must report failure honestly");

                // Backup deletion failure after commit must still report write committed!
                string path3 = Path.Combine(dir, "cleanup.ini");
                File.WriteAllText(path3, "TargetFps=120\nMainLanguage=en\nLiteLanguage=zh-CN\n");
                var editor3 = AppConfig.OpenShared(path3, out message);
                editor3.TargetFps = 144;
                FileStream lockBak = null;
                editor3.BeforeBackupDeleteForTest = delegate(string bakPath)
                {
                    lockBak = new FileStream(bakPath, FileMode.Open, FileAccess.Read, FileShare.None);
                };
                try
                {
                    Assert(editor3.SaveShared(path3, out message) && message == null &&
                        editor3.LastSaveOutcome == AppConfig.SaveOutcome.CommittedCleanupFailed &&
                        !string.IsNullOrEmpty(editor3.LastCleanupWarning) &&
                        !editor3.WriteBlocked,
                        "Backup cleanup failure must not report committed write as failed");
                }
                finally { if (lockBak != null) lockBak.Dispose(); }
                var reopenedMain = AppConfig.OpenShared(path3, out message);
                var reopenedLite = AppConfig.OpenShared(path3, out message);
                Assert(reopenedMain.TargetFps == 144 && reopenedLite.TargetFps == 144 &&
                    reopenedMain.MainLanguage == "en" && reopenedLite.LiteLanguage == "zh-CN",
                    "Both editions reopen committed 144 with independent languages intact");
            }
            finally { TryDeleteDirectory(dir); }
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

        private static void TestP103RecoveryWarningPreserved()
        {
            // Verify DisplayManager.Restore returns unified prefix + redacted error + guidance when journal deletion fails.
            string dir = Path.Combine(AppLifetime.TestRoot, "p103-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            try
            {
                string journal = Path.Combine(dir, "display-recovery.dat");
                byte[] sentinel = System.Text.Encoding.UTF8.GetBytes("KEEP_ORIGINAL_JOURNAL_BYTES");
                File.WriteAllBytes(journal, sentinel);
                using (var config = new System.IO.MemoryStream()) { }
                // Simulate locked journal during DisplayManager.Recover()
                using (var lockStream = new FileStream(journal, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
                {
                    string rec = new DisplayManager(journal).Recover();
                    Assert(rec != null && rec.StartsWith("恢复未完成，已保留记录。", StringComparison.Ordinal) &&
                        rec.Contains("记录未解决前") && !rec.Contains(dir),
                        "Recover guidance must use unified prefix and redact local directory");
                }
                Assert(BytesEqual(File.ReadAllBytes(journal), sentinel), "Locked journal bytes must remain untouched");

                // Simulate MainForm callback ordering: recovery failure warning stays visible even when state is UserStopped
                // and even after an ordinary informational "stopped" status arrives.
                var cfg = new AppConfig();
                using (var form = new MainForm(cfg))
                {
                    var flags = System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic;
                    var onStatus = typeof(MainForm).GetMethod("OnEngineStatusReported", flags);
                    var onState = typeof(MainForm).GetMethod("OnEngineStateChanged", flags);
                    var updateStatus = typeof(MainForm).GetMethod("UpdateStatus", flags);
                    var lblStatus = (System.Windows.Forms.Label)typeof(MainForm).GetField("_lblStatus", flags).GetValue(form);
                    var stateField = typeof(FpsUnlockerEngine).GetField("_state", flags);
                    var genField = typeof(FpsUnlockerEngine).GetField("_nextSessionId", flags);
                    var recField = typeof(FpsUnlockerEngine).GetField("_lastRecoveryFailure", flags);
                    var recSessionField = typeof(FpsUnlockerEngine).GetField("_lastRecoverySessionId", flags);
                    var priField = typeof(FpsUnlockerEngine).GetField("_lastPriorityWarning", flags);
                    var priSessionField = typeof(FpsUnlockerEngine).GetField("_lastPrioritySessionId", flags);
                    var handle = form.Handle;
                    genField.SetValue(form.Engine, 7L);
                    stateField.SetValue(form.Engine, EngineState.UserStopped);

                    string recoveryMsg = "恢复未完成，已保留记录。无法删除记录。\n记录未解决前，显示、窗口或优先级调整可能无法应用。帧率监控状态请查看当前会话。";
                    recField.SetValue(form.Engine, recoveryMsg);
                    recSessionField.SetValue(form.Engine, 7L);
                    onStatus.Invoke(form, new object[] { recoveryMsg, FpsUnlockerEngine.StatusSeverity.Warning });
                    System.Windows.Forms.Application.DoEvents();
                    Assert(lblStatus.Text.Contains("已停止管理") && lblStatus.Text.Contains("恢复未完成，已保留记录。"),
                        "Recovery warning arriving after UserStopped must stay visible alongside stop message");

                    // Ordinary stop/info message must NOT clear the recovery warning for the same session.
                    updateStatus.Invoke(form, new object[] { "已停止管理，游戏将继续运行。", false, false });
                    Assert(lblStatus.Text.Contains("恢复未完成，已保留记录。"),
                        "Ordinary status must not overwrite unresolved recovery warning");

                    // Non-recovery warning must ALSO keep unresolved recovery warning visible.
                    updateStatus.Invoke(form, new object[] { "保存配置失败：disk", false, true });
                    Assert(lblStatus.Text.Contains("保存配置失败：disk") && lblStatus.Text.Contains("恢复未完成，已保留记录。"),
                        "Non-recovery warning must not hide unresolved recovery warning");

                    // P2-02: Priority warning stays yellow even after ordinary FPS verification info arrives.
                    string priMsg = "优先级调整失败或不受支持，帧率监控继续。已保留配置，将在下次启动或接管时重试。";
                    recField.SetValue(form.Engine, null);
                    genField.SetValue(form.Engine, 8L);
                    onState.Invoke(form, new object[] { EngineState.Monitoring });
                    stateField.SetValue(form.Engine, EngineState.Monitoring);
                    priField.SetValue(form.Engine, priMsg);
                    priSessionField.SetValue(form.Engine, 8L);
                    onStatus.Invoke(form, new object[] { priMsg, FpsUnlockerEngine.StatusSeverity.Warning });
                    System.Windows.Forms.Application.DoEvents();
                    Assert(lblStatus.Text.Contains("优先级调整失败") && lblStatus.Text.Contains("重试") &&
                        lblStatus.ForeColor == System.Drawing.Color.FromArgb(180, 83, 9),
                        "Priority warning must be surfaced as yellow warning with retry timing");
                    updateStatus.Invoke(form, new object[] { "帧率上限已核对为 144 FPS", false, false });
                    Assert(lblStatus.Text.Contains("优先级调整失败") && lblStatus.Text.Contains("144 FPS"),
                        "Ordinary FPS status must not clear unresolved priority warning");
                    var updateDynamic = typeof(MainForm).GetMethod("UpdateStatusDynamic", flags);
                    updateDynamic.Invoke(form, new object[] { (Func<string>)(() => "动态状态"), false, false });
                    Assert(lblStatus.Text.Contains("优先级调整失败") && lblStatus.Text.Contains("动态状态") &&
                        lblStatus.ForeColor == System.Drawing.Color.FromArgb(180, 83, 9),
                        "Dynamic info status must not clear unresolved priority warning");

                    // Next session generation must clear both stale warnings.
                    genField.SetValue(form.Engine, 9L);
                    onState.Invoke(form, new object[] { EngineState.Initializing });
                    updateStatus.Invoke(form, new object[] { "监控中", false, false });
                    System.Windows.Forms.Application.DoEvents();
                    Assert(!lblStatus.Text.Contains("恢复未完成，已保留记录。") && !lblStatus.Text.Contains("优先级调整失败"),
                        "New session generation must clear prior warnings");

                    // Section 3 #4: RaiseStatus (launcher source) & RaiseFinalExitEventsIfNoNewSession must fire StatusReported once for Main and StatusChanged once for Lite (no duplicates).
                    int mainSourceCount = 0, liteSourceCount = 0;
                    int mainExitCount = 0, liteExitCount = 0;
                    var eng2 = new FpsUnlockerEngine();
                    try
                    {
                        var engFlags = System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic;
                        eng2.StatusReported += delegate(string m, FpsUnlockerEngine.StatusSeverity s)
                        {
                            if (m == "source-notice" && s == FpsUnlockerEngine.StatusSeverity.Info) mainSourceCount++;
                            if (m == "游戏已退出，等待下次启动。" && s == FpsUnlockerEngine.StatusSeverity.Info) mainExitCount++;
                        };
                        eng2.StatusChanged += delegate(string m, bool err)
                        {
                            if (m == "source-notice" && !err) liteSourceCount++;
                            if (m == "游戏已退出，等待下次启动。" && !err) liteExitCount++;
                        };
                        typeof(FpsUnlockerEngine).GetMethod("RaiseStatus", engFlags).Invoke(eng2, new object[] { "source-notice", false });
                        typeof(FpsUnlockerEngine).GetField("_nextSessionId", engFlags).SetValue(eng2, 5L);
                        typeof(FpsUnlockerEngine).GetField("_state", engFlags).SetValue(eng2, EngineState.GameExited);
                        typeof(FpsUnlockerEngine).GetMethod("RaiseFinalExitEventsIfNoNewSession", engFlags)
                            .Invoke(eng2, new object[] { 5L, EngineState.GameExited, true, "游戏已退出，等待下次启动。" });
                        Assert(mainSourceCount == 1 && liteSourceCount == 1 && mainExitCount == 1 && liteExitCount == 1,
                            "Unified StatusReported/StatusChanged fires once per edition (main=" + mainSourceCount + "/" + mainExitCount + ", lite=" + liteSourceCount + "/" + liteExitCount + ")");
                    }
                    finally { eng2.Dispose(); }

                    // Also verify MainForm (Lite) itself renders source-notice and post-MonitoringError exit exactly once (Info ignored by OnEngineStatusReported).
                    int liteRenderCount = 0;
                    var engLite = form.Engine;
                    typeof(FpsUnlockerEngine).GetField("_nextSessionId", flags).SetValue(engLite, 10L);
                    typeof(FpsUnlockerEngine).GetField("_state", flags).SetValue(engLite, EngineState.GameExited);
                    onState.Invoke(form, new object[] { EngineState.GameExited });
                    EventHandler countHandler = delegate { if (lblStatus.Text.Contains("游戏已退出，等待下次启动。")) liteRenderCount++; };
                    lblStatus.TextChanged += countHandler;
                    try
                    {
                        typeof(FpsUnlockerEngine).GetMethod("RaiseFinalExitEventsIfNoNewSession", flags)
                            .Invoke(engLite, new object[] { 10L, EngineState.GameExited, true, "游戏已退出，等待下次启动。" });
                        System.Windows.Forms.Application.DoEvents();
                        Assert(liteRenderCount == 1 && lblStatus.Text.Contains("游戏已退出，等待下次启动。"),
                            "Lite MainForm displays final exit notice exactly once (count=" + liteRenderCount + ")");
                    }
                    finally { lblStatus.TextChanged -= countHandler; }
                }
            }
            finally { TryDeleteDirectory(dir); }
        }

        private static bool BytesEqual(byte[] a, byte[] b)
        {
            if (a.Length != b.Length) return false;
            for (int i = 0; i < a.Length; i++) if (a[i] != b[i]) return false;
            return true;
        }

        private static void TestP206LiteCancelClose()
        {
            var flags = System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic;
            var cfg = new AppConfig { MinimizeToTrayOnClose = true, AutoAttach = true };
            using (var form = new MainForm(cfg))
            {
                var h = form.Handle;
                var forceField = typeof(MainForm).GetField("_forceExit", flags);
                var restoreField = typeof(MainForm).GetField("_restoreDiscoveryOnCancel", flags);
                var timerField = typeof(MainForm).GetField("_discoveryTimer", flags);
                var numField = (System.Windows.Forms.Control)typeof(MainForm).GetField("_numFps", flags).GetValue(form);
                var onClosing = typeof(MainForm).GetMethod("OnFormClosing", flags);
                var timer = (System.Windows.Forms.Timer)timerField.GetValue(form);
                var restoreMethod = typeof(MainForm).GetMethod("RestoreDiscoveryIfPending", flags);

                // 1. Tray/auto-close exit aborted on invalid FPS resets _forceExit immediately and keeps discovery rule.
                numField.Text = "9999";
                forceField.SetValue(form, true);
                restoreField.SetValue(form, true);
                var args1 = new System.Windows.Forms.FormClosingEventArgs(System.Windows.Forms.CloseReason.UserClosing, false);
                onClosing.Invoke(form, new object[] { args1 });
                Assert(args1.Cancel && !(bool)forceField.GetValue(form) && !(bool)restoreField.GetValue(form),
                    "Aborted forced exit on invalid FPS must clear _forceExit and consume restore flag");

                // 2. Subsequent normal close with valid FPS hides to tray instead of exiting.
                numField.Text = "120";
                var args2 = new System.Windows.Forms.FormClosingEventArgs(System.Windows.Forms.CloseReason.UserClosing, false);
                onClosing.Invoke(form, new object[] { args2 });
                Assert(args2.Cancel && !form.Visible && !form.IsDisposed,
                    "Next normal close must still hide to tray after cancelled exit");

                // 3. Paused discovery stays paused when cancelled (resumeDiscovery=false), and active discovery resumes when true.
                timer.Enabled = false;
                restoreMethod.Invoke(form, new object[] { false });
                Assert(!timer.Enabled, "Previously paused discovery timer must stay paused on cancel");
                restoreMethod.Invoke(form, new object[] { true });
                Assert(timer.Enabled == !AppLifetime.Offline, "Previously active discovery timer resumes on cancel when not offline");
                timer.Enabled = false;

                // 4. Conflict save + PreserveDraft failure leaves target config untouched and retains draft values.
                string tmpRoot = Path.Combine(AppLifetime.TestRoot, "p206-" + Guid.NewGuid().ToString("N"));
                Directory.CreateDirectory(tmpRoot);
                var activeProp = typeof(AppConfig).GetProperty("ActiveConfigFilePath");
                string oldActive = AppConfig.ActiveConfigFilePath;
                try
                {
                    string ini = Path.Combine(tmpRoot, "cfg.ini");
                    File.WriteAllText(ini, "TargetFps=120\n");
                    activeProp.SetValue(null, ini, null);
                    string msg;
                    var conflictCfg = AppConfig.OpenShared(ini, out msg);
                    conflictCfg.TargetFps = 144;
                    File.WriteAllText(ini, "TargetFps=180\n");
                    Assert(!conflictCfg.Save(out msg) && File.ReadAllText(ini) == "TargetFps=180\n",
                        "P2-06 conflict refuses overwrite");
                    // Redirect to missing directory to force PreserveDraft failure deterministically.
                    activeProp.SetValue(null, Path.Combine(tmpRoot, "missing-dir", "cfg.ini"), null);
                    string draftFb;
                    Assert(!conflictCfg.PreserveDraft(out draftFb) && conflictCfg.TargetFps == 144 &&
                        !string.IsNullOrEmpty(draftFb) && File.ReadAllText(ini) == "TargetFps=180\n",
                        "P2-06 PreserveDraft failure keeps in-memory 144 and leaves external 180 untouched");
                }
                finally
                {
                    activeProp.SetValue(null, oldActive, null);
                    TryDeleteDirectory(tmpRoot);
                }
            }
        }
    }
}
