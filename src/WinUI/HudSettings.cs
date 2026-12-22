using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;

namespace PetitPlanetFpsUnlocker
{
    // Main-edition-only preferences for the experimental HUD module.
    // Stored separately from shared config.ini so Lite never reads, writes, or strips HUD keys.
    // Only hotkey preferences are persisted; hidden/shown state is never saved to disk.
    internal sealed class HudSettings
    {
        internal const int DefaultHotkeyVk = 0x79; // VK_F10
        internal const int ModAlt = 1;
        internal const int ModCtrl = 2;
        internal const int ModShift = 4;
        private const string FileName = "hud.ini";
        private static readonly UTF8Encoding Utf8NoBom = new UTF8Encoding(false);

        internal int HotkeyVk { get; set; } = DefaultHotkeyVk;
        internal int HotkeyMods { get; set; } = 0;

        private string revision;
        private bool saveBlocked;
        private string saveBlockedKey;
        private string saveBlockedDetail = string.Empty;
        private readonly StringBuilder extra = new StringBuilder();
        internal string FilePath { get; }
        internal bool BackupFailed { get; private set; }
        internal bool SaveBlocked => saveBlocked;
        internal bool LastVerificationPending { get; private set; }
        internal bool LastRestoreCompleted { get; private set; }
        internal string LastLoadBackupPath { get; private set; }
        internal string LastConflictBackupPath { get; private set; }
        internal string LastConflictDraftPath { get; private set; }
        internal string LastCleanupWarningKey { get; private set; }
        internal string LastCleanupWarningDetail { get; private set; } = string.Empty;
        internal static Action<string, string> CopyBackupOverrideForTest { get; set; }
        internal Func<string, string, bool> WriteDraftOverrideForTest { get; set; }
        internal Action<string> BeforeReplaceForTest { get; set; }
        internal Action<string> BeforeConflictRestoreForTest { get; set; }
        internal Action<string> BeforeRestoreReplaceForTest { get; set; }
        internal Action<string> AfterRestoreReplaceForTest { get; set; }
        internal Action<string> BeforeVerifyAfterMoveForTest { get; set; }
        internal Action<string> BeforeVerifyPriorBackupForTest { get; set; }
        internal Action<string> BeforeVerifyActiveAfterReplaceForTest { get; set; }
        internal Action<string> BeforeBackupDeleteForTest { get; set; }

        private HudSettings(string filePath)
        {
            FilePath = filePath;
        }

        internal static string DefaultFilePath =>
            Path.Combine(Path.GetDirectoryName(AppLifetime.ConfigPath), FileName);

        internal HudSettings Snapshot()
        {
            var copy = new HudSettings(FilePath)
            {
                HotkeyVk = HotkeyVk,
                HotkeyMods = HotkeyMods,
                revision = revision,
                saveBlocked = saveBlocked,
                saveBlockedKey = saveBlockedKey,
                saveBlockedDetail = saveBlockedDetail,
                LastVerificationPending = LastVerificationPending,
                LastRestoreCompleted = LastRestoreCompleted,
                BackupFailed = BackupFailed,
                LastLoadBackupPath = LastLoadBackupPath,
                LastConflictBackupPath = LastConflictBackupPath,
                LastConflictDraftPath = LastConflictDraftPath
            };
            copy.extra.Append(extra.ToString());
            return copy;
        }

        internal static HudSettings Load(string path, out string warning)
        {
            warning = null;
            var settings = new HudSettings(path);
            try
            {
                if (!File.Exists(path))
                {
                    settings.revision = string.Empty;
                    return settings;
                }
                string content = File.ReadAllText(path, Utf8NoBom).TrimStart('\uFEFF');
                settings.revision = ComputeRevision(content);
                bool invalidLine = false;
                bool resetVk = false;
                bool resetMods = false;
                bool hasVk = false;
                bool hasMods = false;
                bool keptValidCustom = false;
                foreach (string rawLine in content.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n'))
                {
                    string line = rawLine.Trim();
                    if (line.Length == 0 || line.StartsWith("#", StringComparison.Ordinal) || line.StartsWith(";", StringComparison.Ordinal))
                        continue;
                    int eq = line.IndexOf('=');
                    if (eq <= 0)
                    {
                        invalidLine = true;
                        continue;
                    }
                    string key = line.Substring(0, eq).Trim();
                    string val = line.Substring(eq + 1).Trim();
                    if (string.Equals(key, "HudHotkeyVk", StringComparison.OrdinalIgnoreCase))
                    {
                        hasVk = true;
                        if (int.TryParse(val, out int vk) && vk >= 0 && vk <= 0xFE)
                        {
                            settings.HotkeyVk = vk;
                            if (vk != DefaultHotkeyVk) keptValidCustom = true;
                        }
                        else
                        {
                            settings.HotkeyVk = DefaultHotkeyVk;
                            resetVk = true;
                        }
                    }
                    else if (string.Equals(key, "HudHotkeyMods", StringComparison.OrdinalIgnoreCase))
                    {
                        hasMods = true;
                        if (int.TryParse(val, out int mods) && mods >= 0 && mods <= 7)
                        {
                            settings.HotkeyMods = mods;
                            if (mods != 0) keptValidCustom = true;
                        }
                        else
                        {
                            settings.HotkeyMods = 0;
                            resetMods = true;
                        }
                    }
                    else if (string.Equals(key, "HudHidden", StringComparison.OrdinalIgnoreCase) ||
                             string.Equals(key, "DesiredHidden", StringComparison.OrdinalIgnoreCase))
                    {
                        // Never honor persisted hidden intent; ignore silently.
                    }
                    else
                    {
                        settings.extra.Append(rawLine).Append('\n');
                    }
                }
                if (hasVk && settings.HotkeyVk == 0 && settings.HotkeyMods != 0)
                {
                    settings.HotkeyMods = 0;
                    resetMods = true;
                }
                if (!hasVk && hasMods)
                {
                    settings.HotkeyMods = 0;
                    resetMods = true;
                }
                if (invalidLine || resetVk || resetMods)
                {
                    string backup = path + "." + DateTime.UtcNow.ToString("yyyyMMddHHmmssfff") + "." +
                        Guid.NewGuid().ToString("N").Substring(0, 6) + ".bak";
                    bool backupOk = false;
                    try
                    {
                        if (CopyBackupOverrideForTest != null) CopyBackupOverrideForTest(path, backup);
                        else File.Copy(path, backup, false);
                        backupOk = File.Exists(backup) &&
                            string.Equals(ComputeFileRevision(backup), ComputeFileRevision(path), StringComparison.Ordinal);
                    }
                    catch (Exception ex)
                    {
                        DiagLogger.LogException("HUD", "BackupSettings", ex);
                        backupOk = false;
                    }

                    bool anyReset = resetVk || resetMods;
                    if (!backupOk)
                    {
                        settings.BackupFailed = true;
                        settings.saveBlocked = true;
                        settings.saveBlockedKey = "HUD 配置未备份成功，已禁止覆盖原文件。";
                        warning = anyReset
                            ? "HUD 配置含异常项，已恢复异常项为默认快捷键，但备份失败（已保留原件并禁止覆盖）。"
                            : "HUD 配置含无效行，已保留有效快捷键，但备份失败（已保留原件并禁止覆盖）。";
                    }
                    else
                    {
                        settings.LastLoadBackupPath = backup;
                        if (anyReset && !keptValidCustom)
                            warning = "HUD 配置含异常项，已恢复默认快捷键并保留备份。";
                        else if (anyReset)
                            warning = "HUD 配置含异常项，已仅对异常项恢复默认快捷键并保留备份。";
                        else
                            warning = "HUD 配置含无效行，已保留有效快捷键并保留备份。";
                    }
                }
            }
            catch (Exception ex)
            {
                DiagLogger.LogException("HUD", "LoadSettings", ex);
                settings.HotkeyVk = DefaultHotkeyVk;
                settings.HotkeyMods = 0;
                settings.revision = string.Empty;
                if (File.Exists(path))
                {
                    settings.saveBlocked = true;
                    settings.saveBlockedKey = "无法读取现有 HUD 配置，已禁止覆盖原文件。";
                }
                warning = "无法读取 HUD 配置，已使用默认快捷键。";
            }
            return settings;
        }

        internal bool SaveHotkey(int vk, int mods, out string error)
        {
            bool ok = SaveHotkey(vk, mods, out string errorKey, out string errorDetail);
            error = ok ? null : (errorKey + errorDetail);
            return ok;
        }

        internal bool SaveHotkey(int vk, int mods, out string errorKey, out string errorDetail)
        {
            errorKey = null;
            errorDetail = string.Empty;
            if (saveBlocked)
            {
                errorKey = saveBlockedKey ?? "HUD 配置处于保护状态，未覆盖原文件。";
                errorDetail = saveBlockedDetail ?? string.Empty;
                return false;
            }
            LastCleanupWarningKey = null;
            LastCleanupWarningDetail = string.Empty;
            LastConflictBackupPath = null;
            LastConflictDraftPath = null;
            LastVerificationPending = false;
            LastRestoreCompleted = false;
            if (vk == 0) mods = 0;
            if (vk < 0 || vk > 0xFE || mods < 0 || mods > 7)
            {
                errorKey = "快捷键参数无效。";
                return false;
            }
            string temp = null;
            bool tempPending = false;
            try
            {
                string dir = Path.GetDirectoryName(FilePath);
                if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir))
                    Directory.CreateDirectory(dir);

                bool existed = File.Exists(FilePath);
                byte[] currentBytes = existed ? File.ReadAllBytes(FilePath) : null;
                string currentFileHash = existed ? Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(currentBytes)) : string.Empty;
                string currentContent = existed ? Utf8NoBom.GetString(currentBytes).TrimStart('\uFEFF') : string.Empty;
                string currentRev = existed ? ComputeRevision(currentContent) : string.Empty;
                if (revision != null && !string.Equals(currentRev, revision, StringComparison.Ordinal))
                {
                    errorKey = "写入期间 HUD 配置已变化，未覆盖。";
                    return false;
                }

                var sb = new StringBuilder();
                sb.Append("HudHotkeyVk=").Append(vk).Append('\n');
                sb.Append("HudHotkeyMods=").Append(mods).Append('\n');
                if (extra.Length > 0) sb.Append(extra.ToString());
                string payload = sb.ToString();
                string payloadRev = ComputeRevision(payload);

                temp = FilePath + "." + Guid.NewGuid().ToString("N") + ".tmp";
                tempPending = true;
                using (var fs = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                using (var writer = new StreamWriter(fs, Utf8NoBom))
                {
                    writer.Write(payload);
                    writer.Flush();
                    fs.Flush(true);
                }
                string stageFileHash = ComputeFileRevision(temp);
                if (File.Exists(FilePath))
                {
                    string recheckHash = ComputeFileRevision(FilePath);
                    if (!string.Equals(recheckHash, currentFileHash, StringComparison.Ordinal))
                    {
                        errorKey = "写入期间 HUD 配置已变化，未覆盖。";
                        return false;
                    }
                    string priorBackup = FilePath + "." + Guid.NewGuid().ToString("N") + ".bak";
                    BeforeReplaceForTest?.Invoke(FilePath);
                    File.Replace(temp, FilePath, priorBackup, true);
                    tempPending = false;

                    // Once File.Replace returns, mutation succeeded on disk. Any subsequent read error
                    // MUST be classified as verification-pending, never as generic write failure.
                    BeforeVerifyPriorBackupForTest?.Invoke(priorBackup);
                    if (!TryComputeFileRevision(priorBackup, out string priorFileHash, out _))
                    {
                        string oursDraft = FilePath + "." + Guid.NewGuid().ToString("N") + ".draft";
                        bool oursDraftSaved = WriteDraftOverrideForTest != null
                            ? WriteDraftOverrideForTest(oursDraft, payload)
                            : TryWriteDraft(oursDraft, payload);
                        saveBlocked = true;
                        LastVerificationPending = true;
                        LastConflictBackupPath = SafeExists(priorBackup) ? priorBackup : null;
                        LastConflictDraftPath = oursDraftSaved ? oursDraft : null;
                        saveBlockedKey = "HUD 配置替换已执行，但无法核验原备份，已停止覆盖。";
                        saveBlockedDetail = FormatExistingCopies(
                            LastConflictBackupPath, oursDraftSaved ? oursDraft : null,
                            activePath: FilePath, includeActiveReadability: true);
                        errorKey = saveBlockedKey;
                        errorDetail = saveBlockedDetail;
                        return false;
                    }
                    if (!string.Equals(priorFileHash, currentFileHash, StringComparison.Ordinal))
                    {
                        // Concurrent edit displaced into priorBackup! Preserve our edit first.
                        string oursDraft = FilePath + "." + Guid.NewGuid().ToString("N") + ".draft";
                        bool oursDraftSaved = WriteDraftOverrideForTest != null
                            ? WriteDraftOverrideForTest(oursDraft, payload)
                            : TryWriteDraft(oursDraft, payload);
                        LastConflictDraftPath = oursDraftSaved ? oursDraft : null;
                        BeforeConflictRestoreForTest?.Invoke(FilePath);
                        saveBlocked = true;
                        string activeFileHash = null;
                        bool activeReadable = SafeExists(FilePath) && TryComputeFileRevision(FilePath, out activeFileHash, out _);
                        if (!activeReadable)
                        {
                            LastVerificationPending = true;
                            LastConflictBackupPath = SafeExists(priorBackup) ? priorBackup : null;
                            saveBlockedKey = "HUD 配置替换已执行，但无法核验当前活动文件，已停止覆盖。";
                            saveBlockedDetail = FormatExistingCopies(
                                LastConflictBackupPath, oursDraftSaved ? oursDraft : null,
                                activePath: FilePath, includeActiveReadability: true);
                            errorKey = saveBlockedKey;
                            errorDetail = saveBlockedDetail;
                            return false;
                        }
                        if (!string.Equals(activeFileHash, stageFileHash, StringComparison.Ordinal))
                        {
                            LastConflictBackupPath = SafeExists(priorBackup) ? priorBackup : null;
                            saveBlockedKey = oursDraftSaved
                                ? "写入期间 HUD 配置出现并发冲突，已停止覆盖并保留双方副本。"
                                : "写入期间 HUD 配置出现并发冲突，已停止覆盖，仅保留外部副本（本次副本写入失败）。";
                            saveBlockedDetail = FormatExistingCopies(
                                LastConflictBackupPath, oursDraftSaved ? oursDraft : null,
                                activePath: null, includeActiveReadability: false);
                            errorKey = saveBlockedKey;
                            errorDetail = saveBlockedDetail;
                            return false;
                        }
                        string displacedByRestore = FilePath + "." + Guid.NewGuid().ToString("N") + ".displaced.bak";
                        bool restoreReplaced = false;
                        Exception restoreEx = null;
                        try
                        {
                            BeforeRestoreReplaceForTest?.Invoke(FilePath);
                            File.Replace(priorBackup, FilePath, displacedByRestore, true);
                            restoreReplaced = true;
                        }
                        catch (Exception ex)
                        {
                            restoreEx = ex;
                        }
                        if (!restoreReplaced)
                        {
                            LastConflictBackupPath = SafeExists(priorBackup) ? priorBackup : null;
                            saveBlockedKey = "替换时检测到外部更改，未能恢复外部版本，已停止覆盖。";
                            string copyPart = LastConflictBackupPath != null ? Path.GetFileName(LastConflictBackupPath) : string.Empty;
                            string errPart = restoreEx != null ? DiagLogger.RedactSensitivePaths(restoreEx.Message) : string.Empty;
                            saveBlockedDetail = copyPart.Length > 0
                                ? (" (" + copyPart + (errPart.Length > 0 ? "; " + errPart : "") + ")")
                                : (errPart.Length > 0 ? (" (" + errPart + ")") : string.Empty);
                            errorKey = saveBlockedKey;
                            errorDetail = saveBlockedDetail;
                            return false;
                        }
                        // From here on, priorBackup has been moved to FilePath. Never cite priorBackup again.
                        LastRestoreCompleted = true;
                        AfterRestoreReplaceForTest?.Invoke(FilePath);
                        if (!TryComputeFileRevision(displacedByRestore, out string displacedFileHash, out _))
                        {
                            LastVerificationPending = true;
                            LastConflictBackupPath = SafeExists(displacedByRestore) ? displacedByRestore : null;
                            saveBlockedKey = "替换后已执行外部版本恢复，但无法核验被换出的备份副本，已停止覆盖。";
                            saveBlockedDetail = FormatExistingCopies(
                                LastConflictBackupPath, oursDraftSaved ? oursDraft : null,
                                activePath: FilePath, includeActiveReadability: true);
                            errorKey = saveBlockedKey;
                            errorDetail = saveBlockedDetail;
                            return false;
                        }
                        if (string.Equals(displacedFileHash, stageFileHash, StringComparison.Ordinal))
                        {
                            if (oursDraftSaved) TryDeleteQuietly(displacedByRestore);
                            bool backupDraftExists = !oursDraftSaved && SafeExists(displacedByRestore);
                            if (!oursDraftSaved) LastConflictDraftPath = backupDraftExists ? displacedByRestore : null;
                            if (!TryComputeFileRevision(FilePath, out string restoredFileHash, out _))
                            {
                                LastVerificationPending = true;
                                LastConflictBackupPath = backupDraftExists ? displacedByRestore : null;
                                saveBlockedKey = "替换后已执行外部版本恢复，但无法核验活动文件，已停止覆盖。";
                                saveBlockedDetail = FormatExistingCopies(
                                    backupDraftExists ? displacedByRestore : null,
                                    oursDraftSaved ? oursDraft : null,
                                    activePath: FilePath, includeActiveReadability: true);
                                errorKey = saveBlockedKey;
                                errorDetail = saveBlockedDetail;
                                return false;
                            }
                            if (string.Equals(restoredFileHash, priorFileHash, StringComparison.Ordinal))
                            {
                                saveBlockedKey = (oursDraftSaved || backupDraftExists)
                                    ? "替换时检测到外部更改，已恢复外部版本并保留本次副本。"
                                    : "替换时检测到外部更改，已恢复外部版本（本次副本写入失败）。";
                                saveBlockedDetail = oursDraftSaved
                                    ? FormatExistingCopies(null, oursDraft, null, false)
                                    : (backupDraftExists ? FormatExistingCopies(null, displacedByRestore, null, false) : string.Empty);
                                errorKey = saveBlockedKey;
                                errorDetail = saveBlockedDetail;
                                return false;
                            }
                            LastConflictBackupPath = backupDraftExists ? displacedByRestore : null;
                            saveBlockedKey = (oursDraftSaved || backupDraftExists)
                                ? "替换时检测到并发冲突，已停止覆盖，活动文件已变化并保留本次副本。"
                                : "替换时检测到并发冲突，已停止覆盖，活动文件已变化（本次副本写入失败）。";
                            saveBlockedDetail = oursDraftSaved
                                ? FormatExistingCopies(null, oursDraft, null, false)
                                : (backupDraftExists ? FormatExistingCopies(null, displacedByRestore, null, false) : string.Empty);
                            errorKey = saveBlockedKey;
                            errorDetail = saveBlockedDetail;
                            return false;
                        }
                        LastConflictBackupPath = SafeExists(displacedByRestore) ? displacedByRestore : null;
                        saveBlockedKey = oursDraftSaved
                            ? "替换时检测到并发冲突，已停止覆盖并保留双方副本。"
                            : "替换时检测到并发冲突，已停止覆盖，仅保留外部副本（本次副本写入失败）。";
                        saveBlockedDetail = FormatExistingCopies(
                            LastConflictBackupPath, oursDraftSaved ? oursDraft : null,
                            activePath: null, includeActiveReadability: false);
                        errorKey = saveBlockedKey;
                        errorDetail = saveBlockedDetail;
                        return false;
                    }

                    // Prior backup matches baseline: verify the newly replaced active file before committing in-memory state.
                    BeforeVerifyActiveAfterReplaceForTest?.Invoke(FilePath);
                    if (!TryComputeFileRevision(FilePath, out string committedHash, out _) ||
                        !string.Equals(committedHash, stageFileHash, StringComparison.Ordinal))
                    {
                        string oursDraft = FilePath + "." + Guid.NewGuid().ToString("N") + ".draft";
                        bool oursDraftSaved = WriteDraftOverrideForTest != null
                            ? WriteDraftOverrideForTest(oursDraft, payload)
                            : TryWriteDraft(oursDraft, payload);
                        saveBlocked = true;
                        LastVerificationPending = true;
                        LastConflictBackupPath = SafeExists(priorBackup) ? priorBackup : null;
                        LastConflictDraftPath = oursDraftSaved ? oursDraft : null;
                        saveBlockedKey = "HUD 配置替换已执行，但保存后无法核验活动文件，已停止覆盖。";
                        saveBlockedDetail = FormatExistingCopies(
                            LastConflictBackupPath, oursDraftSaved ? oursDraft : null,
                            activePath: FilePath, includeActiveReadability: true);
                        errorKey = saveBlockedKey;
                        errorDetail = saveBlockedDetail;
                        return false;
                    }

                    // Commit succeeded and verified: update in-memory state before best-effort backup cleanup.
                    HotkeyVk = vk;
                    HotkeyMods = mods;
                    revision = payloadRev;
                    try
                    {
                        BeforeBackupDeleteForTest?.Invoke(priorBackup);
                        File.Delete(priorBackup);
                        if (File.Exists(priorBackup)) throw new IOException("backup still exists");
                    }
                    catch (Exception cleanupEx)
                    {
                        LastCleanupWarningKey = "HUD 快捷键已保存，但清理临时备份失败：";
                        LastCleanupWarningDetail = Path.GetFileName(priorBackup) + " (" +
                            DiagLogger.RedactSensitivePaths(cleanupEx.Message) + ")";
                    }
                    return true;
                }
                else
                {
                    File.Move(temp, FilePath);
                    tempPending = false;
                    BeforeVerifyAfterMoveForTest?.Invoke(FilePath);
                    if (!TryComputeFileRevision(FilePath, out string createdHash, out _) ||
                        !string.Equals(createdHash, stageFileHash, StringComparison.Ordinal))
                    {
                        string oursDraft = FilePath + "." + Guid.NewGuid().ToString("N") + ".draft";
                        bool oursDraftSaved = WriteDraftOverrideForTest != null
                            ? WriteDraftOverrideForTest(oursDraft, payload)
                            : TryWriteDraft(oursDraft, payload);
                        saveBlocked = true;
                        LastVerificationPending = true;
                        LastConflictBackupPath = null;
                        LastConflictDraftPath = oursDraftSaved ? oursDraft : null;
                        saveBlockedKey = "HUD 配置创建已执行，但保存后无法核验活动文件，已停止覆盖。";
                        saveBlockedDetail = FormatExistingCopies(
                            null, oursDraftSaved ? oursDraft : null,
                            activePath: FilePath, includeActiveReadability: true);
                        errorKey = saveBlockedKey;
                        errorDetail = saveBlockedDetail;
                        return false;
                    }
                }
                HotkeyVk = vk;
                HotkeyMods = mods;
                revision = payloadRev;
                return true;
            }
            catch (Exception ex)
            {
                DiagLogger.LogException("HUD", "SaveSettings", ex);
                errorKey = "保存 HUD 配置失败：";
                errorDetail = DiagLogger.RedactSensitivePaths(ex.Message);
                return false;
            }
            finally
            {
                if (tempPending && !string.IsNullOrEmpty(temp))
                    TryDeleteQuietly(temp);
            }
        }

        private static bool SafeExists(string path)
        {
            try { return !string.IsNullOrEmpty(path) && File.Exists(path); }
            catch { return false; }
        }

        private static bool TryComputeFileRevision(string path, out string hash, out string readError)
        {
            hash = null;
            readError = null;
            try
            {
                if (!File.Exists(path)) { readError = "missing"; return false; }
                hash = ComputeFileRevision(path);
                return true;
            }
            catch (Exception ex)
            {
                readError = DiagLogger.RedactSensitivePaths(ex.Message);
                return false;
            }
        }

        private static string FormatExistingCopies(string backupPath, string draftPath, string activePath, bool includeActiveReadability)
        {
            var parts = new System.Collections.Generic.List<string>();
            if (!string.IsNullOrEmpty(backupPath) && SafeExists(backupPath))
            {
                bool ok = TryComputeFileRevision(backupPath, out _, out _);
                parts.Add(Path.GetFileName(backupPath) + (ok ? "" : (" [" + Localization.T("不可读") + "]")));
            }
            if (!string.IsNullOrEmpty(draftPath) && SafeExists(draftPath))
            {
                bool ok = TryComputeFileRevision(draftPath, out _, out _);
                parts.Add(Path.GetFileName(draftPath) + (ok ? "" : (" [" + Localization.T("不可读") + "]")));
            }
            if (includeActiveReadability && !string.IsNullOrEmpty(activePath))
            {
                if (!SafeExists(activePath))
                    parts.Add(Path.GetFileName(activePath) + " [" + Localization.T("缺失") + "]");
                else
                {
                    bool ok = TryComputeFileRevision(activePath, out _, out _);
                    parts.Add(Path.GetFileName(activePath) + " [" + Localization.T(ok ? "可读" : "不可读") + "]");
                }
            }
            return parts.Count == 0 ? string.Empty : (" (" + string.Join(", ", parts) + ")");
        }

        private static bool TryWriteDraft(string path, string content)
        {
            try
            {
                using (var fs = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                using (var writer = new StreamWriter(fs, Utf8NoBom))
                {
                    writer.Write(content);
                    writer.Flush();
                    fs.Flush(true);
                }
                return string.Equals(ComputeFileRevision(path), ComputeRevision(content.TrimStart('\uFEFF')), StringComparison.Ordinal);
            }
            catch
            {
                TryDeleteQuietly(path);
                return false;
            }
        }

        private static void TryDeleteQuietly(string path)
        {
            try { if (File.Exists(path)) File.Delete(path); } catch { }
        }

        private static string ComputeFileRevision(string path)
        {
            return Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(path)));
        }

        private static string ComputeRevision(string content)
        {
            return Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(Utf8NoBom.GetBytes(content ?? string.Empty)));
        }

        internal static string FormatHotkey(int vk, int mods)
        {
            if (vk <= 0) return Localization.T("未设置");
            var sb = new StringBuilder();
            if ((mods & ModCtrl) != 0) sb.Append("Ctrl+");
            if ((mods & ModAlt) != 0) sb.Append("Alt+");
            if ((mods & ModShift) != 0) sb.Append("Shift+");
            sb.Append(FormatKeyName(vk));
            return sb.ToString();
        }

        internal static string FormatKeyName(int vk)
        {
            if (vk >= 0x70 && vk <= 0x7B) return "F" + (vk - 0x6F);
            if (vk >= 0x41 && vk <= 0x5A) return ((char)vk).ToString();
            if (vk >= 0x30 && vk <= 0x39) return ((char)vk).ToString();
            return vk switch
            {
                0x09 => "Tab",
                0x1B => "Esc",
                0x20 => "Space",
                0xC0 => "`",
                0xBD => "-",
                0xBB => "=",
                0xDB => "[",
                0xDD => "]",
                _ => "VK_" + vk.ToString("X2")
            };
        }

        // Returns a conflict/rejection error key if invalid, or null if acceptable.
        // Sets warningKey when usable but potentially conflicting with another app or game binding.
        internal static string ValidateHotkey(int vk, int mods, out string warningKey, Func<int, int, bool> globalProbe = null)
        {
            warningKey = null;
            if (vk == 0) return null; // cleared/disabled is valid

            // Disallow bare modifiers, Win keys, Esc, Space, PrintScreen, Pause.
            if (vk is 0x10 or 0x11 or 0x12 or 0xA0 or 0xA1 or 0xA2 or 0xA3 or 0xA4 or 0xA5 or 0x5B or 0x5C)
                return "快捷键不能单独使用修饰键或 Win 键。";
            // OS reserved shortcuts must be checked before generic rejections so specific messages apply.
            if ((mods & ModAlt) != 0 && vk == 0x73) return "Alt+F4 为系统关闭窗口快捷键，请换用其他按键。";
            if ((mods & ModAlt) != 0 && vk == 0x09) return "Alt+Tab 为系统切换窗口快捷键，请换用其他按键。";
            if ((mods & ModAlt) != 0 && vk == 0x1B) return "Alt+Esc 为系统保留快捷键，请换用其他按键。";
            if ((mods & ModCtrl) != 0 && vk == 0x1B) return "Ctrl+Esc 为系统保留快捷键，请换用其他按键。";

            if (vk == 0x1B || vk == 0x20 || vk == 0x09 && mods == 0)
                return "该按键与系统或游戏基础操作冲突，请换用其他按键。";

            bool isFunc = vk >= 0x70 && vk <= 0x7B; // F1..F12
            bool isAlphaNum = (vk >= 0x41 && vk <= 0x5A) || (vk >= 0x30 && vk <= 0x39);
            if (!isFunc && !isAlphaNum)
                return "请使用 F1–F12 或组合键（Ctrl/Alt/Shift + 字母/数字）。";

            // Unmodified letter/number conflicts with in-game controls (WASD/E/F/C/etc.).
            if (!isFunc && (mods & (ModCtrl | ModAlt)) == 0)
                return "字母或数字键须搭配 Ctrl 或 Alt 使用，以免冲突游戏操作。";

            if (mods == 0 && vk == 0x77)
                warningKey = "F8 在模拟界面用于切换深浅主题，游戏前台仍可用作 HUD 热键。";
            else if (mods == 0 && (vk == 0x70 || vk == 0x71 || vk == 0x72 || vk == 0x73))
                warningKey = "部分 F1–F4 键可能与游戏内界面快捷方式冲突。";

            if (globalProbe != null && !globalProbe(vk, mods))
                warningKey = "该快捷键可能已被系统或其他程序占用，建议更换（界面按钮仍可使用）。";

            return null;
        }

        internal static bool ProbeGlobalHotkeyAvailable(IntPtr hwnd, int vk, int mods)
        {
            if (hwnd == IntPtr.Zero || vk <= 0) return true;
            const int probeId = 0x5F10;
            uint winMods = 0x4000; // MOD_NOREPEAT
            if ((mods & ModAlt) != 0) winMods |= 0x0001;
            if ((mods & ModCtrl) != 0) winMods |= 0x0002;
            if ((mods & ModShift) != 0) winMods |= 0x0004;
            bool ok = RegisterHotKey(hwnd, probeId, winMods, (uint)vk);
            if (ok) UnregisterHotKey(hwnd, probeId);
            else if (Marshal.GetLastWin32Error() == 1409) return false; // ERROR_HOTKEY_ALREADY_REGISTERED
            return true;
        }

        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool RegisterHotKey(IntPtr hWnd, int id, uint fsModifiers, uint vk);

        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool UnregisterHotKey(IntPtr hWnd, int id);
    }
}
