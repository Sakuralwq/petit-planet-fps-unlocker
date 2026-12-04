using System;
using System.IO;
using System.Security;
using System.Text;

namespace PetitPlanetFpsUnlocker
{
    /// <summary>
    /// Stores and persists user preferences in config.ini (portable next to executable, with %LOCALAPPDATA% fallback).
    /// </summary>
    public sealed class AppConfig
    {
        public const int MinFps = 30;
        public const int MaxFps = 360;
        public const int DefaultFps = 120;
        public const string DefaultGameExeName = "PetitPlanet.exe";

        private const string AppFolderName = "PetitPlanetFpsUnlocker";
        private const string ConfigFileName = "config.ini";
        private const int HrErrorNotSameDevice = unchecked((int)0x80070011);

        private static readonly UTF8Encoding Utf8NoBom = new UTF8Encoding(false);
        private static readonly object _activePathLock = new object();
        private static string _activeConfigFilePath;

        internal delegate void FileReplaceFunc(string sourceFileName, string destinationFileName, string destinationBackupFileName);

        internal interface IConfigFileOps
        {
            bool Exists(string path);
            void EnsureDirectory(string dir);
            void WriteTempFile(string tempPath, string content);
            void Replace(string sourceFileName, string destinationFileName, string destinationBackupFileName);
            void Copy(string sourceFileName, string destinationFileName, bool overwrite);
            void Move(string sourceFileName, string destinationFileName);
            void Delete(string path);
            string GetPathRoot(string path);
        }

        private sealed class RealConfigFileOps : IConfigFileOps
        {
            public static readonly RealConfigFileOps Instance = new RealConfigFileOps();

            private RealConfigFileOps()
            {
            }

            public bool Exists(string path)
            {
                return File.Exists(path);
            }

            public void EnsureDirectory(string dir)
            {
                if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir))
                    Directory.CreateDirectory(dir);
            }

            public void WriteTempFile(string tempPath, string content)
            {
                using (var fs = new FileStream(tempPath, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                using (var writer = new StreamWriter(fs, Utf8NoBom))
                {
                    writer.Write(content);
                    writer.Flush();
                    fs.Flush(true);
                }
            }

            public void Replace(string sourceFileName, string destinationFileName, string destinationBackupFileName)
            {
                File.Replace(sourceFileName, destinationFileName, destinationBackupFileName, true);
            }

            public void Copy(string sourceFileName, string destinationFileName, bool overwrite)
            {
                File.Copy(sourceFileName, destinationFileName, overwrite);
            }

            public void Move(string sourceFileName, string destinationFileName)
            {
                File.Move(sourceFileName, destinationFileName);
            }

            public void Delete(string path)
            {
                if (File.Exists(path))
                    File.Delete(path);
            }

            public string GetPathRoot(string path)
            {
                return Path.GetPathRoot(path);
            }
        }

        private sealed class CustomReplaceConfigFileOps : IConfigFileOps
        {
            private readonly FileReplaceFunc _replaceFunc;

            public CustomReplaceConfigFileOps(FileReplaceFunc replaceFunc)
            {
                _replaceFunc = replaceFunc ?? DefaultFileReplace;
            }

            public bool Exists(string path) { return RealConfigFileOps.Instance.Exists(path); }
            public void EnsureDirectory(string dir) { RealConfigFileOps.Instance.EnsureDirectory(dir); }
            public void WriteTempFile(string tempPath, string content) { RealConfigFileOps.Instance.WriteTempFile(tempPath, content); }
            public void Replace(string s, string d, string b) { _replaceFunc(s, d, b); }
            public void Copy(string s, string d, bool o) { RealConfigFileOps.Instance.Copy(s, d, o); }
            public void Move(string s, string d) { RealConfigFileOps.Instance.Move(s, d); }
            public void Delete(string path) { RealConfigFileOps.Instance.Delete(path); }
            public string GetPathRoot(string path) { return RealConfigFileOps.Instance.GetPathRoot(path); }
        }

        public string GamePath { get; set; }
        public int TargetFps { get; set; }
        public bool MinimizeOnLaunch { get; set; }
        public bool MinimizeToTrayOnClose { get; set; }
        public string LaunchArgs { get; set; }

        public AppConfig()
        {
            GamePath = DetectLocalGameExe();
            TargetFps = DefaultFps;
            MinimizeOnLaunch = true;
            MinimizeToTrayOnClose = true;
            LaunchArgs = string.Empty;
        }

        public static string DefaultConfigFilePath
        {
            get { return Path.Combine(AppDomain.CurrentDomain.BaseDirectory, ConfigFileName); }
        }

        public static string LocalAppDataConfigFilePath
        {
            get
            {
                string localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
                if (string.IsNullOrWhiteSpace(localAppData))
                    localAppData = Environment.GetEnvironmentVariable("LOCALAPPDATA");
                if (string.IsNullOrWhiteSpace(localAppData))
                    localAppData = Path.GetTempPath();

                return Path.Combine(Path.Combine(localAppData, AppFolderName), ConfigFileName);
            }
        }

        public static string ActiveConfigFilePath
        {
            get
            {
                lock (_activePathLock)
                {
                    if (string.IsNullOrEmpty(_activeConfigFilePath))
                        _activeConfigFilePath = DefaultConfigFilePath;
                    return _activeConfigFilePath;
                }
            }
            private set
            {
                lock (_activePathLock)
                {
                    _activeConfigFilePath = value;
                }
            }
        }

        public static bool IsValidFps(int fps)
        {
            return fps >= MinFps && fps <= MaxFps;
        }

        public static int ClampFps(int fps)
        {
            if (fps < MinFps)
                return MinFps;
            if (fps > MaxFps)
                return MaxFps;
            return fps;
        }

        public static bool IsSafePathString(string path)
        {
            if (string.IsNullOrWhiteSpace(path))
                return true;

            if (path.IndexOf('\r') >= 0 || path.IndexOf('\n') >= 0 || path.IndexOf('\0') >= 0)
                return false;

            char[] invalidChars = Path.GetInvalidPathChars();
            for (int i = 0; i < invalidChars.Length; i++)
            {
                if (path.IndexOf(invalidChars[i]) >= 0)
                    return false;
            }

            try
            {
                // Verify Path.GetDirectoryName does not throw on malformed drive/colon syntax
                Path.GetDirectoryName(path);
                return true;
            }
            catch (ArgumentException)
            {
                return false;
            }
            catch (PathTooLongException)
            {
                return false;
            }
        }

        private static string SanitizeSingleLine(string value)
        {
            if (string.IsNullOrEmpty(value))
                return string.Empty;

            return value.Replace("\r", string.Empty).Replace("\n", string.Empty).Trim();
        }

        internal static string RedactUserPath(string text)
        {
            if (string.IsNullOrEmpty(text))
                return text;

            string result = text.Replace('\r', ' ').Replace('\n', ' ').Replace('\0', ' ');

            try
            {
                string localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
                result = ReplaceOrdinalIgnoreCase(result, TrimTrailingSeparator(localAppData), "%LOCALAPPDATA%");
            }
            catch (Exception)
            {
                // Best-effort redaction
            }

            try
            {
                string appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
                result = ReplaceOrdinalIgnoreCase(result, TrimTrailingSeparator(appData), "%APPDATA%");
            }
            catch (Exception)
            {
                // Best-effort redaction
            }

            try
            {
                string userProfile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
                result = ReplaceOrdinalIgnoreCase(result, TrimTrailingSeparator(userProfile), "%USERPROFILE%");
            }
            catch (Exception)
            {
                // Best-effort redaction
            }

            // Reuse DiagLogger redaction so arbitrary X:\Users\<Name>\... and non-user local drive directories (e.g. D:\Games\...)
            // are consistently redacted in all user-facing errors and backup path notices.
            result = DiagLogger.RedactSensitivePaths(result);
            return result.Trim();
        }

        private static string TrimTrailingSeparator(string path)
        {
            if (string.IsNullOrEmpty(path))
                return path;
            return path.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        }

        private static string ReplaceOrdinalIgnoreCase(string input, string oldValue, string newValue)
        {
            if (string.IsNullOrEmpty(input) || string.IsNullOrEmpty(oldValue))
                return input;

            int index = input.IndexOf(oldValue, StringComparison.OrdinalIgnoreCase);
            if (index < 0)
                return input;

            var sb = new StringBuilder(input.Length);
            int start = 0;
            while (index >= 0)
            {
                sb.Append(input, start, index - start);
                sb.Append(newValue);
                start = index + oldValue.Length;
                index = input.IndexOf(oldValue, start, StringComparison.OrdinalIgnoreCase);
            }
            sb.Append(input, start, input.Length - start);
            return sb.ToString();
        }

        /// <summary>
        /// If the tool is placed directly inside the game directory, automatically pick up PetitPlanet.exe.
        /// </summary>
        private static string DetectLocalGameExe()
        {
            try
            {
                string localCandidate = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, DefaultGameExeName);
                if (File.Exists(localCandidate))
                    return localCandidate;
            }
            catch (IOException)
            {
                // Ignore transient filesystem errors
            }
            catch (UnauthorizedAccessException)
            {
                // Ignore inaccessible base directory
            }
            return string.Empty;
        }

        public static string ResolveDefaultConfigPath(out string migrationWarning)
        {
            string resolved = ResolveConfigPath(DefaultConfigFilePath, LocalAppDataConfigFilePath, out migrationWarning);
            ActiveConfigFilePath = resolved;
            return resolved;
        }

        internal static string ResolveConfigPath(string portablePath, string localAppDataPath, out string migrationWarning)
        {
            migrationWarning = null;

            if (IsConfigTargetWritable(portablePath))
                return portablePath;

            if (string.IsNullOrWhiteSpace(localAppDataPath))
                return portablePath;

            try
            {
                if (File.Exists(portablePath) && !File.Exists(localAppDataPath))
                {
                    bool migrated;
                    string warn;
                    TryMigrateConfig(portablePath, localAppDataPath, out migrated, out warn);
                    if (!string.IsNullOrEmpty(warn))
                        migrationWarning = warn;
                }
            }
            catch (Exception ex)
            {
                migrationWarning = "检查配置迁移状态失败：" + RedactUserPath(ex.Message);
            }

            return localAppDataPath;
        }

        private static bool IsConfigTargetWritable(string targetPath)
        {
            if (string.IsNullOrWhiteSpace(targetPath) || !IsSafePathString(targetPath))
                return false;

            string fullPath;
            string dir;
            try
            {
                fullPath = Path.GetFullPath(targetPath);
                dir = Path.GetDirectoryName(fullPath);
            }
            catch (Exception)
            {
                return false;
            }

            if (string.IsNullOrEmpty(dir) || !Directory.Exists(dir))
                return false;

            try
            {
                if (File.Exists(fullPath))
                {
                    FileAttributes attrs = File.GetAttributes(fullPath);
                    if ((attrs & FileAttributes.ReadOnly) != 0 || (attrs & FileAttributes.Directory) != 0)
                        return false;

                    using (var existingStream = new FileStream(fullPath, FileMode.Open, FileAccess.ReadWrite, FileShare.ReadWrite))
                    {
                        // Verified target file itself is writable
                    }
                }
            }
            catch (Exception)
            {
                return false;
            }

            string probePath = Path.Combine(dir, ".pp_write_probe_" + Guid.NewGuid().ToString("N").Substring(0, 8) + ".tmp");
            try
            {
                using (var fs = new FileStream(probePath, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                {
                    // Verified directory allows creating sibling temp files for atomic saves
                }
                return true;
            }
            catch (UnauthorizedAccessException)
            {
                return false;
            }
            catch (IOException)
            {
                return false;
            }
            catch (SecurityException)
            {
                return false;
            }
            catch (NotSupportedException)
            {
                return false;
            }
            finally
            {
                TryDeleteFile(probePath);
            }
        }

        public static bool TryMigrateConfig(string sourcePath, string destinationPath, out bool migrated, out string warning)
        {
            migrated = false;
            warning = null;

            if (string.IsNullOrWhiteSpace(sourcePath) || string.IsNullOrWhiteSpace(destinationPath) ||
                !IsSafePathString(sourcePath) || !IsSafePathString(destinationPath))
            {
                warning = "配置迁移路径无效。";
                return false;
            }

            string srcFull;
            string dstFull;
            try
            {
                srcFull = Path.GetFullPath(sourcePath);
                dstFull = Path.GetFullPath(destinationPath);
            }
            catch (Exception ex)
            {
                warning = "解析配置迁移路径失败：" + RedactUserPath(ex.Message);
                return false;
            }

            if (string.Equals(srcFull, dstFull, StringComparison.OrdinalIgnoreCase))
                return true;

            try
            {
                if (File.Exists(dstFull))
                    return true;

                if (!File.Exists(srcFull))
                    return true;
            }
            catch (Exception ex)
            {
                warning = "检查配置文件是否存在失败：" + RedactUserPath(ex.Message);
                return false;
            }

            string[] lines;
            try
            {
                lines = File.ReadAllLines(srcFull, Encoding.UTF8);
            }
            catch (Exception ex)
            {
                warning = "读取旧配置文件失败，已跳过迁移：" + RedactUserPath(ex.Message);
                return false;
            }

            var parsedConfig = new AppConfig();
            bool hasInvalidEntries;
            int validKeyCount;
            ParseLines(lines, parsedConfig, out hasInvalidEntries, out validKeyCount);

            if (hasInvalidEntries && validKeyCount == 0)
            {
                warning = "旧配置文件内容无效，已跳过迁移。";
                return false;
            }

            string tempPath = dstFull + "." + Guid.NewGuid().ToString("N").Substring(0, 8) + ".tmp";
            try
            {
                string dstDir = Path.GetDirectoryName(dstFull);
                if (!string.IsNullOrEmpty(dstDir) && !Directory.Exists(dstDir))
                    Directory.CreateDirectory(dstDir);

                if (File.Exists(dstFull))
                    return true;

                string serialized = parsedConfig.SerializeToIni();
                using (var fs = new FileStream(tempPath, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                using (var writer = new StreamWriter(fs, Utf8NoBom))
                {
                    writer.Write(serialized);
                    writer.Flush();
                    fs.Flush(true);
                }

                if (File.Exists(dstFull))
                    return true;

                File.Move(tempPath, dstFull);
                migrated = true;

                if (hasInvalidEntries)
                    warning = "旧 config.ini 中包含异常项，迁移时已保留有效配置并对异常项恢复默认值。";

                return true;
            }
            catch (Exception ex)
            {
                try
                {
                    if (File.Exists(dstFull))
                        return true;
                }
                catch (Exception)
                {
                    // Ignore secondary check failure
                }

                warning = "迁移配置到用户目录失败：" + RedactUserPath(ex.Message);
                return false;
            }
            finally
            {
                TryDeleteFile(tempPath);
            }
        }

        public static AppConfig Load()
        {
            string warning;
            return Load(out warning);
        }

        public static AppConfig Load(out string warning)
        {
            string migrationWarning;
            string resolvedPath = ResolveDefaultConfigPath(out migrationWarning);

            string loadWarning;
            AppConfig cfg = Load(resolvedPath, out loadWarning);
            warning = CombineWarnings(migrationWarning, loadWarning);
            return cfg;
        }

        public static AppConfig Load(string filePath, out string warning)
        {
            warning = null;
            var cfg = new AppConfig();

            if (string.IsNullOrWhiteSpace(filePath))
                return cfg;

            bool exists;
            try
            {
                exists = File.Exists(filePath);
            }
            catch (Exception ex)
            {
                warning = "检查配置文件失败，已使用默认设置：" + RedactUserPath(ex.Message);
                return cfg;
            }

            if (!exists)
                return cfg;

            string[] lines;
            try
            {
                lines = File.ReadAllLines(filePath, Encoding.UTF8);
            }
            catch (Exception ex)
            {
                warning = "读取 config.ini 失败，已恢复默认设置：" + RedactUserPath(ex.Message);
                return cfg;
            }

            bool hasInvalidEntries;
            int validKeyCount;
            ParseLines(lines, cfg, out hasInvalidEntries, out validKeyCount);

            if (hasInvalidEntries)
                warning = "config.ini 中包含异常项，已保留有效配置并对异常项恢复默认值。";

            return cfg;
        }

        private static string CombineWarnings(string first, string second)
        {
            if (string.IsNullOrEmpty(first))
                return second;
            if (string.IsNullOrEmpty(second))
                return first;
            return first + " " + second;
        }

        private static void ParseLines(string[] lines, AppConfig cfg, out bool hasInvalidEntries, out int validKeyCount)
        {
            hasInvalidEntries = false;
            validKeyCount = 0;

            if (lines == null)
                return;

            foreach (string rawLine in lines)
            {
                if (rawLine == null)
                    continue;

                string line = rawLine.Trim();
                if (string.IsNullOrEmpty(line) || line.StartsWith("#") || line.StartsWith(";"))
                    continue;

                if (line.IndexOf('\0') >= 0)
                {
                    hasInvalidEntries = true;
                    continue;
                }

                int eq = line.IndexOf('=');
                if (eq <= 0)
                {
                    hasInvalidEntries = true;
                    continue;
                }

                string key = line.Substring(0, eq).Trim();
                string val = line.Substring(eq + 1).Trim();

                switch (key)
                {
                    case "GamePath":
                        if (string.IsNullOrEmpty(val))
                        {
                            // Keep auto-detected or empty default
                            validKeyCount++;
                        }
                        else if (IsSafePathString(val))
                        {
                            cfg.GamePath = val;
                            validKeyCount++;
                        }
                        else
                        {
                            hasInvalidEntries = true;
                        }
                        break;

                    case "TargetFps":
                        int fps;
                        if (int.TryParse(val, out fps) && IsValidFps(fps))
                        {
                            cfg.TargetFps = fps;
                            validKeyCount++;
                        }
                        else
                        {
                            hasInvalidEntries = true;
                        }
                        break;

                    case "MinimizeOnLaunch":
                        bool minOnLaunch;
                        if (bool.TryParse(val, out minOnLaunch))
                        {
                            cfg.MinimizeOnLaunch = minOnLaunch;
                            validKeyCount++;
                        }
                        else
                        {
                            hasInvalidEntries = true;
                        }
                        break;

                    case "MinimizeToTrayOnClose":
                        bool minOnClose;
                        if (bool.TryParse(val, out minOnClose))
                        {
                            cfg.MinimizeToTrayOnClose = minOnClose;
                            validKeyCount++;
                        }
                        else
                        {
                            hasInvalidEntries = true;
                        }
                        break;

                    case "LaunchArgs":
                        cfg.LaunchArgs = SanitizeSingleLine(val);
                        validKeyCount++;
                        break;
                }
            }
        }

        private string SerializeToIni()
        {
            int safeFps = ClampFps(TargetFps);
            TargetFps = safeFps;

            string safeGamePath = SanitizeSingleLine(GamePath);
            if (!IsSafePathString(safeGamePath))
                safeGamePath = string.Empty;

            string safeArgs = SanitizeSingleLine(LaunchArgs);

            var sb = new StringBuilder();
            sb.AppendLine("# PetitPlanet FPS Unlocker Configuration");
            sb.AppendLine("GamePath=" + safeGamePath);
            sb.AppendLine("TargetFps=" + safeFps);
            sb.AppendLine("MinimizeOnLaunch=" + MinimizeOnLaunch);
            sb.AppendLine("MinimizeToTrayOnClose=" + MinimizeToTrayOnClose);
            sb.AppendLine("LaunchArgs=" + safeArgs);
            return sb.ToString();
        }

        public bool Save()
        {
            string error;
            return Save(out error);
        }

        public bool Save(out string error)
        {
            return Save(ActiveConfigFilePath, out error);
        }

        /// <summary>
        /// Persists config.ini via a sibling temp file + same-volume File.Replace, or a backup-then-copy fallback
        /// (non-atomic) when File.Replace is unsupported/cross-volume. Preserves .bak if restore fails.
        /// </summary>
        public bool Save(string filePath, out string error)
        {
            return Save(filePath, RealConfigFileOps.Instance, out error);
        }

        internal static bool SaveToPath(AppConfig config, string filePath, FileReplaceFunc replaceFunc, out string error)
        {
            if (config == null)
            {
                error = "配置对象为空。";
                return false;
            }
            return config.Save(filePath, replaceFunc, out error);
        }

        internal bool Save(string filePath, FileReplaceFunc replaceFunc, out string error)
        {
            IConfigFileOps ops = replaceFunc == null
                ? (IConfigFileOps)RealConfigFileOps.Instance
                : new CustomReplaceConfigFileOps(replaceFunc);
            return Save(filePath, ops, out error);
        }

        internal bool Save(string filePath, IConfigFileOps ops, out string error)
        {
            string preservedBackupPath;
            return Save(filePath, ops, out preservedBackupPath, out error);
        }

        internal bool Save(string filePath, IConfigFileOps ops, out string preservedBackupPath, out string error)
        {
            error = null;
            preservedBackupPath = null;

            if (string.IsNullOrWhiteSpace(filePath) || !IsSafePathString(filePath))
            {
                error = "配置文件路径为空或无效。";
                return false;
            }

            IConfigFileOps effectiveOps = ops ?? RealConfigFileOps.Instance;

            string fullTarget;
            try
            {
                fullTarget = Path.GetFullPath(filePath);
            }
            catch (Exception ex)
            {
                error = "解析配置文件路径失败：" + RedactUserPath(ex.Message);
                return false;
            }

            string content = SerializeToIni();
            string tempPath = fullTarget + "." + Guid.NewGuid().ToString("N").Substring(0, 8) + ".tmp";
            string backupPath = null;
            bool deleteBackupInFinally = false;

            try
            {
                string dir = Path.GetDirectoryName(fullTarget);
                effectiveOps.EnsureDirectory(dir);
                effectiveOps.WriteTempFile(tempPath, content);

                bool sameVolume = string.Equals(
                    effectiveOps.GetPathRoot(fullTarget),
                    effectiveOps.GetPathRoot(tempPath),
                    StringComparison.OrdinalIgnoreCase);

                if (effectiveOps.Exists(fullTarget))
                {
                    backupPath = fullTarget + "." + Guid.NewGuid().ToString("N").Substring(0, 8) + ".bak";

                    if (sameVolume)
                    {
                        try
                        {
                            effectiveOps.Replace(tempPath, fullTarget, backupPath);
                            // Replacement succeeded: safe to delete the .bak created by File.Replace
                            deleteBackupInFinally = true;
                            return true;
                        }
                        catch (Exception replaceEx)
                        {
                            // Check if target disappeared while backup was created; restore BEFORE deciding whether .bak can be deleted
                            bool targetPresent = SafeFileExists(effectiveOps, fullTarget);
                            bool backupPresent = SafeFileExists(effectiveOps, backupPath);

                            bool restoredFromBackup = false;
                            if (!targetPresent && backupPresent)
                            {
                                string restoreErr;
                                if (TryRestoreBackup(effectiveOps, backupPath, fullTarget, out restoreErr))
                                {
                                    // Backup was moved/copied back cleanly; target is restored
                                    deleteBackupInFinally = true;
                                    restoredFromBackup = true;
                                }
                                else
                                {
                                    // CRITICAL: Restore failed — KEEP .bak as the last valid copy and report its path!
                                    deleteBackupInFinally = false;
                                    preservedBackupPath = backupPath;
                                    error = string.Format(
                                        "保存配置失败（{0}），且从备份恢复失败（{1}）；原配置备份已保留在：{2}",
                                        RedactUserPath(replaceEx.Message),
                                        RedactUserPath(restoreErr),
                                        RedactUserPath(backupPath));
                                    return false;
                                }
                            }
                            else if (targetPresent)
                            {
                                // Target remained intact; any leftover backup can be cleaned unless fallback uses it
                                deleteBackupInFinally = true;
                            }

                            bool allowFallback = (replaceEx is PlatformNotSupportedException) ||
                                (replaceEx is IOException && replaceEx.HResult == HrErrorNotSameDevice);

                            if (!allowFallback)
                            {
                                error = restoredFromBackup
                                    ? "保存配置失败（已从备份恢复原配置）：" + RedactUserPath(replaceEx.Message)
                                    : "保存配置失败：" + RedactUserPath(replaceEx.Message);
                                return false;
                            }

                            // Non-atomic backup-then-copy fallback when File.Replace is unsupported or cross-volume
                            deleteBackupInFinally = false;
                            bool fallbackOk = TryCopyFallbackWithBackup(
                                effectiveOps,
                                tempPath,
                                fullTarget,
                                backupPath,
                                out deleteBackupInFinally,
                                out preservedBackupPath,
                                out error);
                            return fallbackOk;
                        }
                    }

                    // Cross-volume non-atomic backup-then-copy fallback
                    return TryCopyFallbackWithBackup(
                        effectiveOps,
                        tempPath,
                        fullTarget,
                        backupPath,
                        out deleteBackupInFinally,
                        out preservedBackupPath,
                        out error);
                }
                else
                {
                    effectiveOps.Move(tempPath, fullTarget);
                    return true;
                }
            }
            catch (Exception ex)
            {
                error = "保存配置失败：" + RedactUserPath(ex.Message);
                return false;
            }
            finally
            {
                // Always clean up the temporary staging file (never the original config)
                TryDeleteFile(effectiveOps, tempPath);

                // Delete .bak ONLY when explicitly authorized (save succeeded or restore succeeded)
                // AND the target file is verified present on disk. NEVER delete the last surviving .bak!
                if (deleteBackupInFinally &&
                    !string.IsNullOrEmpty(backupPath) &&
                    SafeFileExists(effectiveOps, fullTarget))
                {
                    TryDeleteFile(effectiveOps, backupPath);
                }
            }
        }

        private static void DefaultFileReplace(string sourceFileName, string destinationFileName, string destinationBackupFileName)
        {
            File.Replace(sourceFileName, destinationFileName, destinationBackupFileName, true);
        }

        private static bool SafeFileExists(IConfigFileOps ops, string path)
        {
            if (string.IsNullOrEmpty(path))
                return false;
            try
            {
                return ops.Exists(path);
            }
            catch (Exception)
            {
                return false;
            }
        }

        private static bool TryRestoreBackup(IConfigFileOps ops, string backupPath, string fullTarget, out string restoreError)
        {
            restoreError = null;
            if (string.IsNullOrEmpty(backupPath) || !SafeFileExists(ops, backupPath))
            {
                restoreError = "备份文件不存在。";
                return false;
            }

            try
            {
                if (!SafeFileExists(ops, fullTarget))
                {
                    ops.Move(backupPath, fullTarget);
                    return true;
                }

                ops.Copy(backupPath, fullTarget, true);
                return true;
            }
            catch (Exception ex)
            {
                restoreError = ex.Message;
                return false;
            }
        }

        /// <summary>
        /// Non-atomic fallback for filesystems where File.Replace is unsupported or target/temp are cross-volume:
        /// copies current valid config to .bak first, overwrites target, and attempts restore on failure.
        /// Keeps .bak intact whenever backup restore fails.
        /// </summary>
        private static bool TryCopyFallbackWithBackup(
            IConfigFileOps ops,
            string tempPath,
            string fullTarget,
            string backupPath,
            out bool allowDeleteBackup,
            out string preservedBackupPath,
            out string error)
        {
            allowDeleteBackup = false;
            preservedBackupPath = null;
            error = null;

            // Step 1: Create backup BEFORE modifying fullTarget
            try
            {
                ops.Copy(fullTarget, backupPath, true);
            }
            catch (Exception backupEx)
            {
                // Original fullTarget was never modified; safe to clean any partial .bak
                allowDeleteBackup = SafeFileExists(ops, fullTarget);
                error = "保存配置失败（创建备份失败）：" + RedactUserPath(backupEx.Message);
                return false;
            }

            // Step 2: Copy new content over fullTarget (non-atomic)
            try
            {
                ops.Copy(tempPath, fullTarget, true);
                allowDeleteBackup = true;
                return true;
            }
            catch (Exception copyEx)
            {
                string restoreErr;
                if (TryRestoreBackup(ops, backupPath, fullTarget, out restoreErr))
                {
                    // Restore succeeded -> original config is back in place; safe to remove .bak
                    allowDeleteBackup = true;
                    error = "保存配置失败（已从备份恢复原配置）：" + RedactUserPath(copyEx.Message);
                    return false;
                }

                // Restore FAILED -> MUST preserve .bak and inform user of its exact path
                allowDeleteBackup = false;
                preservedBackupPath = backupPath;
                error = string.Format(
                    "保存配置失败（{0}），且从备份恢复失败（{1}）；原配置备份已保留在：{2}",
                    RedactUserPath(copyEx.Message),
                    RedactUserPath(restoreErr),
                    RedactUserPath(backupPath));
                return false;
            }
        }

        private static void TryDeleteFile(string path)
        {
            TryDeleteFile(RealConfigFileOps.Instance, path);
        }

        private static void TryDeleteFile(IConfigFileOps ops, string path)
        {
            if (string.IsNullOrEmpty(path))
                return;

            try
            {
                if (ops.Exists(path))
                    ops.Delete(path);
            }
            catch (IOException)
            {
                // Best-effort cleanup
            }
            catch (UnauthorizedAccessException)
            {
                // Best-effort cleanup
            }
        }
    }
}
