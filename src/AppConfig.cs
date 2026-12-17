using System;
using System.IO;
using System.Security;
using System.Text;

namespace PetitPlanetFpsUnlocker
{
    /// <summary>
    /// Stores and persists user preferences in config.ini (shared per user, legacy portable import).
    /// </summary>
    public sealed class AppConfig
    {
        public const int MinFps = 1;
        public const int MaxFps = 1000;
        public const int DefaultFps = 120;
        public const string DefaultGameExeName = "PetitPlanet.exe";

        private const string AppFolderName = "PetitPlanetFpsUnlocker";
        private const string ConfigFileName = "config.ini";
        private const int HrErrorNotSameDevice = unchecked((int)0x80070011);

        private static readonly UTF8Encoding Utf8NoBom = new UTF8Encoding(false);
        private static readonly object _activePathLock = new object();
        private static string _activeConfigFilePath;
        private string revision;
        private readonly StringBuilder extra = new StringBuilder();
        private int knownEntries;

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
        internal string MonitorId { get; set; }
        internal WindowMode WindowMode { get; set; }
        internal int Width { get; set; }
        internal int Height { get; set; }
        internal int Refresh { get; set; }
        internal int Priority { get; set; }
        internal bool CustomMode { get; set; }
        internal bool ChangeDesktop { get; set; }
        internal bool AutoClose { get; set; }
        internal bool ReduceBackground { get; set; }
        internal int BackgroundFps { get; set; }
        internal AppConfig Snapshot() { return (AppConfig)MemberwiseClone(); }

        public bool AutoAttach { get; set; }
        public bool MinimizeOnLaunch { get; set; }
        public bool MinimizeToTrayOnClose { get; set; }
        public string LaunchArgs { get; set; }

        public AppConfig()
        {
            MonitorId = string.Empty;
            WindowMode = WindowMode.Unchanged;
            Width = 1920;
            Height = 1080;
            Refresh = 60;
            Priority = 0;
            CustomMode = false;
            ChangeDesktop = false;
            AutoClose = false;
            ReduceBackground = false;
            BackgroundFps = 30;
            GamePath = AppLifetime.Isolated ? string.Empty : DetectLocalGameExe();
            TargetFps = DefaultFps;
            MinimizeOnLaunch = true;
            MinimizeToTrayOnClose = true;
            LaunchArgs = string.Empty;
        }

        public static string DefaultConfigFilePath
        {
            get { return Path.Combine(AppLifetime.Isolated ? AppLifetime.TestRoot : AppDomain.CurrentDomain.BaseDirectory, ConfigFileName); }
        }

        public static string LocalAppDataConfigFilePath
        {
            get
            {
                if (AppLifetime.Isolated) return Path.Combine(AppLifetime.TestRoot, "shared", ConfigFileName);
                string localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
                if (string.IsNullOrWhiteSpace(localAppData))
                    localAppData = Environment.GetEnvironmentVariable("LOCALAPPDATA");
                if (string.IsNullOrWhiteSpace(localAppData))
                    throw new IOException("无法确定当前用户的配置目录。");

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

        internal bool TryApplyEditedGamePath(string input)
        {
            string normalized, error;
            if (!FpsUnlockerEngine.ValidateGameExecutablePath(input, out normalized, out error)) return false;
            GamePath = normalized;
            return true;
        }

        internal bool SetGamePath(string input)
        {
            string normalized, error;
            bool valid = FpsUnlockerEngine.TryNormalizeGamePath(input, out normalized, out error);
            GamePath = valid ? normalized : string.Empty;
            return valid;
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
                string canonical, error;
                if (FpsUnlockerEngine.ValidateGameExecutablePath(localCandidate, out canonical, out error))
                    return canonical;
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
            string resolved = AppLifetime.ConfigPath;
            migrationWarning = null;
            ImportLegacy(DefaultConfigFilePath, resolved, out migrationWarning);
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

            if (validKeyCount == 0)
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

        private static string Fingerprint(string path)
        {
            try
            {
                using (var hash = System.Security.Cryptography.SHA256.Create())
                using (var file = File.OpenRead(path))
                    return BitConverter.ToString(hash.ComputeHash(file));
            }
            catch (FileNotFoundException) { return ""; }
            catch (DirectoryNotFoundException) { return ""; }
        }

        internal static void ImportLegacy(string source, string target, out string warning)
        {
            warning = null;
            if (string.Equals(source, target, StringComparison.OrdinalIgnoreCase)) return;
            string old = Fingerprint(source);
            if (old.Length == 0) return;
            Directory.CreateDirectory(Path.GetDirectoryName(target));
            using (File.Open(target + ".lock", FileMode.OpenOrCreate, FileAccess.Write, FileShare.None))
            {
                string prior = Fingerprint(target);
                string marker = target + ".import";
                if (prior.Length != 0 && prior != old)
                {
                    if (File.Exists(marker) && File.ReadAllText(marker) == old) return;
                    throw new IOException("程序旁的配置与共享配置不同。两份文件均已保留。");
                }
                if (prior == old && File.Exists(marker) && File.ReadAllText(marker) == old) return;
                string ignored;
                var value = Load(source, out ignored);
                if (value.knownEntries == 0 || ignored != null || Fingerprint(source) != old)
                    throw new IOException("原配置有异常或已变动，未迁移。");
                // Publish a verified copy first. Equal files repair a missing receipt on restart.
                if (prior.Length == 0)
                {
                    string stage = target + "." + Guid.NewGuid().ToString("N") + ".tmp";
                    try
                    {
                        File.Copy(source, stage, false);
                        if (Fingerprint(stage) != old || Fingerprint(source) != old)
                            throw new IOException("迁移期间配置已改变。");
                        File.Move(stage, target);
                    }
                    finally { TryDeleteFile(stage); }
                }
                WriteReceipt(source, target, old, old);
                warning = prior == old ? "已恢复迁移记录。" : "已复制配置，原文件已保留。";
            }
        }

        private static void WriteReceipt(string source, string target, string old, string current)
        {
            string marker = target + ".import";
            string stage = marker + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                File.WriteAllText(stage, old);
                if (Fingerprint(source) != old || Fingerprint(target) != current)
                    throw new IOException("核对期间配置已改变，两份文件均保留。");
                if (File.Exists(marker)) File.Replace(stage, marker, null);
                else File.Move(stage, marker);
            }
            finally { TryDeleteFile(stage); }
        }

        // A user may explicitly prefer the shared copy. Never overwrite either input on conflict.
        internal static AppConfig LoadInteractive(Func<string, bool> preferShared, out string warning)
        {
            try { return Load(out warning); }
            catch (IOException ex)
            {
                string path = AppLifetime.ConfigPath;
                string original = DefaultConfigFilePath;
                string a = Fingerprint(original), b = Fingerprint(path);
                if (a.Length == 0 || b.Length == 0 || a == b) throw;
                if (!preferShared(RedactUserPath(ex.Message) +
                    "\n使用用户目录中的共享配置？程序旁的 config.ini 会保留不变。选择“否”安全退出。"))
                    throw new OperationCanceledException();
                using (File.Open(path + ".lock", FileMode.OpenOrCreate, FileAccess.Write, FileShare.None))
                {
                    var value = OpenShared(path, out warning);
                    if (warning != null || value.revision != b) throw new IOException("共享配置异常或已变化，未应用。");
                    WriteReceipt(original, path, a, b);
                    ActiveConfigFilePath = path;
                    warning = "已使用共享配置，程序旁的原文件未改动。";
                    return value;
                }
            }
        }

        // Do not apply a rejected settings dialog to the running application.
        internal bool SaveOptions(AppConfig draft, out string error)
        {
            if (!draft.Save(out error)) return false;
            revision = draft.revision;
            MonitorId = draft.MonitorId;
            WindowMode = draft.WindowMode;
            Width = draft.Width;
            Height = draft.Height;
            Refresh = draft.Refresh;
            Priority = draft.Priority;
            CustomMode = draft.CustomMode;
            ChangeDesktop = draft.ChangeDesktop;
            AutoClose = draft.AutoClose;
            ReduceBackground = draft.ReduceBackground;
            BackgroundFps = draft.BackgroundFps;
            return true;
        }

        internal bool PreserveDraft(out string feedback)
        {
            string file = ActiveConfigFilePath + "." + Guid.NewGuid().ToString("N") + ".draft";
            try
            {
                using (var stream = new FileStream(file, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                using (var writer = new StreamWriter(stream)) writer.Write(SerializeToIni());
                if (File.ReadAllText(file) != SerializeToIni()) throw new IOException("副本核对失败。");
                feedback = "本次设置已另存到配置目录：" + Path.GetFileName(file);
                return true;
            }
            catch (Exception ex) { feedback = RedactUserPath(ex.Message); return false; }
        }

        internal static AppConfig OpenShared(string path, out string warning)
        {
            string before = Fingerprint(path);
            var config = Load(path, out warning);
            if (Fingerprint(path) != before) throw new IOException("读取期间配置已改变，请重新打开。");
            config.revision = before;
            if (before != "" && (config.knownEntries == 0 || warning != null))
            {
                // Keep the original for manual recovery, even after an automatic UI save.
                string backup = path + "." + before + ".bak";
                if (!File.Exists(backup)) File.Copy(path, backup, false);
                if (Fingerprint(backup) != before) throw new IOException("无法保留原配置。");
                warning = (warning ?? "未找到有效设置。") + " 已保留原配置备份。";
            }
            return config;
        }

        // Inspect the actual displaced file, including edits after the last revision check.
        internal void ReplaceShared(string stage, string path)
        {
            string prior = path + "." + Guid.NewGuid().ToString("N") + ".bak";
            File.Replace(stage, path, prior);
            if (Fingerprint(prior) != revision)
                throw new IOException("替换时检测到外部更改。已写入本次设置，外部版本保存在 " +
                    Path.GetFileName(prior) + "，请核对后重新打开。");
            File.Delete(prior);
        }

        internal bool SaveShared(string path, out string error)
        {
            lock (_activePathLock)
            {
                try
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(path));
                    using (File.Open(path + ".lock", FileMode.OpenOrCreate, FileAccess.Write, FileShare.None))
                    {
                        if (revision != Fingerprint(path))
                        {
                            error = "共享配置已从外部更改，未覆盖。可保留编辑或另存副本后重新打开。";
                            return false;
                        }
                        // Stage and recheck after serialization, immediately before publication.
                        string stage = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
                        try
                        {
                            File.WriteAllText(stage, SerializeToIni(), new UTF8Encoding(false));
                            if (Fingerprint(path) != revision) throw new IOException("写入期间共享配置已变化，未覆盖。");
                            if (revision.Length == 0) File.Move(stage, path);
                            else ReplaceShared(stage, path);
                        }
                        finally { TryDeleteFile(stage); }
                        string next = Fingerprint(path);
                        if (next == "" || File.ReadAllText(path) != SerializeToIni())
                            throw new IOException("保存后的配置核对失败。");
                        error = null;
                        revision = next;
                        return true;
                    }
                }
                catch (Exception ex)
                {
                    error = "保存共享配置失败：" + RedactUserPath(ex.Message);
                    return false;
                }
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
            AppConfig cfg = OpenShared(resolvedPath, out loadWarning);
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
            cfg.knownEntries = validKeyCount;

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
                    if (line.StartsWith("GamePath=", StringComparison.Ordinal)) cfg.GamePath = string.Empty;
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
                        else if (cfg.SetGamePath(val))
                        {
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

                    case "MonitorId":
                        cfg.MonitorId = SanitizeSingleLine(val);
                        validKeyCount++;
                        break;
                    case "WindowMode":
                        WindowMode parsedWindowMode;
                        if (Enum.TryParse(val, out parsedWindowMode) && Enum.IsDefined(typeof(WindowMode), parsedWindowMode))
                        {
                            cfg.WindowMode = parsedWindowMode;
                            validKeyCount++;
                        }
                        else hasInvalidEntries = true;
                        break;
                    case "Width":
                        int parsedWidth;
                        if (int.TryParse(val, out parsedWidth) && parsedWidth >= 640 && parsedWidth <= 32768)
                        {
                            cfg.Width = parsedWidth;
                            validKeyCount++;
                        }
                        else hasInvalidEntries = true;
                        break;
                    case "Height":
                        int parsedHeight;
                        if (int.TryParse(val, out parsedHeight) && parsedHeight >= 480 && parsedHeight <= 32768)
                        {
                            cfg.Height = parsedHeight;
                            validKeyCount++;
                        }
                        else hasInvalidEntries = true;
                        break;
                    case "Refresh":
                        int parsedRefresh;
                        if (int.TryParse(val, out parsedRefresh) && parsedRefresh >= 2 && parsedRefresh <= 2000)
                        {
                            cfg.Refresh = parsedRefresh;
                            validKeyCount++;
                        }
                        else hasInvalidEntries = true;
                        break;
                    case "Priority":
                        int parsedPriority;
                        if (int.TryParse(val, out parsedPriority) && parsedPriority >= -1 && parsedPriority <= 1)
                        {
                            cfg.Priority = parsedPriority;
                            validKeyCount++;
                        }
                        else hasInvalidEntries = true;
                        break;
                    case "CustomMode":
                        bool parsedCustomMode;
                        if (bool.TryParse(val, out parsedCustomMode))
                        {
                            cfg.CustomMode = parsedCustomMode;
                            validKeyCount++;
                        }
                        else hasInvalidEntries = true;
                        break;
                    case "ChangeDesktop":
                        bool parsedChangeDesktop;
                        if (bool.TryParse(val, out parsedChangeDesktop))
                        {
                            cfg.ChangeDesktop = parsedChangeDesktop;
                            validKeyCount++;
                        }
                        else hasInvalidEntries = true;
                        break;
                    case "AutoClose":
                        bool parsedAutoClose;
                        if (bool.TryParse(val, out parsedAutoClose))
                        {
                            cfg.AutoClose = parsedAutoClose;
                            validKeyCount++;
                        }
                        else hasInvalidEntries = true;
                        break;
                    case "ReduceBackground":
                        bool parsedReduceBackground;
                        if (bool.TryParse(val, out parsedReduceBackground))
                        {
                            cfg.ReduceBackground = parsedReduceBackground;
                            validKeyCount++;
                        }
                        else hasInvalidEntries = true;
                        break;
                    case "BackgroundFps":
                        int parsedBackgroundFps;
                        if (int.TryParse(val, out parsedBackgroundFps) && parsedBackgroundFps >= 1 && parsedBackgroundFps <= 1000)
                        {
                            cfg.BackgroundFps = parsedBackgroundFps;
                            validKeyCount++;
                        }
                        else hasInvalidEntries = true;
                        break;
                    case "AutoAttach":
                        bool auto;
                        if (bool.TryParse(val, out auto)) { cfg.AutoAttach = auto; validKeyCount++; }
                        else hasInvalidEntries = true;
                        break;

                    case "LaunchArgs":
                        cfg.LaunchArgs = SanitizeSingleLine(val);
                        validKeyCount++;
                        break;
                    default:
                        cfg.extra.AppendLine(line);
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
            sb.AppendLine("MonitorId=" + SanitizeSingleLine(MonitorId));
            sb.AppendLine("WindowMode=" + WindowMode);
            sb.AppendLine("Width=" + Width);
            sb.AppendLine("Height=" + Height);
            sb.AppendLine("Refresh=" + Refresh);
            sb.AppendLine("Priority=" + Priority);
            sb.AppendLine("CustomMode=" + CustomMode);
            sb.AppendLine("ChangeDesktop=" + ChangeDesktop);
            sb.AppendLine("AutoClose=" + AutoClose);
            sb.AppendLine("ReduceBackground=" + ReduceBackground);
            sb.AppendLine("BackgroundFps=" + BackgroundFps);
            sb.AppendLine("AutoAttach=" + AutoAttach);
            sb.AppendLine("LaunchArgs=" + safeArgs);
            sb.Append(extra.ToString());
            return sb.ToString();
        }

        public bool Save()
        {
            string error;
            return Save(out error);
        }

        public bool Save(out string error)
        {
            return revision == null ? Save(ActiveConfigFilePath, out error) : SaveShared(ActiveConfigFilePath, out error);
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
