using System;
using System.IO;
using System.Text;

namespace PetitPlanetFpsUnlocker
{
    /// <summary>
    /// Lightweight, thread-safe, exception-isolated local diagnostic logger.
    /// Writes UTF-8 (no BOM) logs to %LOCALAPPDATA%\PetitPlanetFpsUnlocker\diagnostics.log
    /// with 256 KB max size and single-backup (.1) rotation.
    /// </summary>
    public static class DiagLogger
    {
        public const string ToolVersion = ProductInfo.Display;
        internal const long MaxLogFileBytes = 256 * 1024;

        private static readonly object _logLock = new object();
        private static readonly UTF8Encoding Utf8NoBom = new UTF8Encoding(false);
        private static string _logFilePathOverride;

        public static string DefaultLogFilePath
        {
            get
            {
                try
                {
                    if (AppLifetime.Isolated) return Path.Combine(AppLifetime.TestRoot, "diagnostics.log");
                    string localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
                    if (!string.IsNullOrWhiteSpace(localAppData))
                    {
                        return Path.Combine(
                            Path.Combine(localAppData, "PetitPlanetFpsUnlocker"),
                            "diagnostics.log");
                    }
                }
                catch
                {
                    // Fall back to base directory below.
                }

                try
                {
                    return Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "diagnostics.log");
                }
                catch
                {
                    return "diagnostics.log";
                }
            }
        }

        // Keep local rotation and a bounded reader snapshot mutually exclusive.
        internal static T SnapshotLogs<T>(Func<T> read)
        {
            lock (_logLock) return read();
        }

        internal static string GetLogFilePath()
        {
            lock (_logLock)
            {
                return string.IsNullOrWhiteSpace(_logFilePathOverride)
                    ? DefaultLogFilePath
                    : _logFilePathOverride;
            }
        }

        internal static void SetLogFilePathForTesting(string path)
        {
            lock (_logLock)
            {
                _logFilePathOverride = string.IsNullOrWhiteSpace(path) ? null : path;
            }
        }

        public static void LogInfo(string category, string message)
        {
            WriteEntry("INFO", category, message, 0);
        }

        public static void LogWarning(string category, string message)
        {
            WriteEntry("WARN", category, message, 0);
        }

        public static void LogError(string category, string message, int win32Error = 0)
        {
            WriteEntry("ERROR", category, message, win32Error);
        }

        public static void LogUnityInspection(
            string unityVersion,
            bool isVerifiedVersion,
            bool peValid,
            uint resolvedRva,
            string error)
        {
            string ver = string.IsNullOrWhiteSpace(unityVersion) ? "unknown" : unityVersion;
            string rvaText = resolvedRva != 0 ? string.Format("0x{0:X}", resolvedRva) : "0x0";
            string msg = string.Format(
                "UnityVersion={0}; Verified={1}; PeValid={2}; Rva={3}",
                ver,
                isVerifiedVersion ? "true" : "false",
                peValid ? "true" : "false",
                rvaText);
            if (!string.IsNullOrWhiteSpace(error))
                msg += "; Detail=" + error;

            WriteEntry(peValid ? "INFO" : "WARN", "PE", msg, 0);
        }

        public static void LogRuntimeModule(ulong baseAddress, uint imageSize, string status)
        {
            string msg = string.Format(
                "ModuleBase=0x{0:X}; ModuleSize=0x{1:X}; Status={2}",
                baseAddress,
                imageSize,
                string.IsNullOrWhiteSpace(status) ? "unknown" : status);
            WriteEntry("INFO", "Module", msg, 0);
        }

        public static void LogProcessLifecycle(string eventName, uint pid, string details, int win32Error = 0)
        {
            string msg = string.Format(
                "Event={0}; PID={1}",
                string.IsNullOrWhiteSpace(eventName) ? "Unknown" : eventName,
                pid);
            if (!string.IsNullOrWhiteSpace(details))
                msg += "; " + details;

            WriteEntry(win32Error != 0 ? "ERROR" : "INFO", "Process", msg, win32Error);
        }

        public static void LogMonitoringFailure(string reason, int win32Error = 0)
        {
            string msg = string.IsNullOrWhiteSpace(reason) ? "Monitoring failed" : reason;
            WriteEntry("ERROR", "Monitor", msg, win32Error);
        }

        public static void LogConfigEvent(string action, bool success, string details)
        {
            string msg = string.Format(
                "Action={0}; Success={1}",
                string.IsNullOrWhiteSpace(action) ? "Config" : action,
                success ? "true" : "false");
            if (!string.IsNullOrWhiteSpace(details))
                msg += "; " + details;

            WriteEntry(success ? "INFO" : "WARN", "Config", msg, 0);
        }

        public static void LogException(string category, string context, Exception ex)
        {
            string exType = ex != null ? ex.GetType().Name : "UnknownException";
            string exMsg = ex != null ? ex.Message : "No message";
            string msg = string.Format(
                "{0}: [{1}] {2}",
                string.IsNullOrWhiteSpace(context) ? "UnhandledException" : context,
                exType,
                exMsg);
            WriteEntry("ERROR", category, msg, 0);
        }

        internal static string RedactSensitivePaths(string text)
        {
            if (string.IsNullOrEmpty(text))
                return string.Empty;

            string result = text;

            try
            {
                string userProfile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
                result = ReplaceOrdinalIgnoreCase(result, userProfile, "%USERPROFILE%");

                string envUserProfile = Environment.GetEnvironmentVariable("USERPROFILE");
                result = ReplaceOrdinalIgnoreCase(result, envUserProfile, "%USERPROFILE%");
            }
            catch
            {
                // Ignore environment lookup failures.
            }

            try
            {
                result = RedactWindowsUsersSegment(result);
                result = RedactLocalDriveDirectories(result);
            }
            catch
            {
                // Ignore redaction fallback failures.
            }

            return result;
        }

        private static string RedactLocalDriveDirectories(string input)
        {
            if (string.IsNullOrEmpty(input) || input.Length < 4)
                return input;

            var sb = new StringBuilder(input.Length);
            int i = 0;
            while (i < input.Length)
            {
                bool isDriveRoot = i + 2 < input.Length &&
                                   char.IsLetter(input[i]) &&
                                   input[i + 1] == ':' &&
                                   (input[i + 2] == '\\' || input[i + 2] == '/') &&
                                   (i == 0 || !char.IsLetterOrDigit(input[i - 1]));

                int rootSeparator = isDriveRoot ? i + 2 : -1;
                const string volumePrefix = @"\\?\Volume{";
                if (!isDriveRoot && input[i] == '\\' &&
                    string.Compare(input, i, volumePrefix, 0, volumePrefix.Length, StringComparison.OrdinalIgnoreCase) == 0)
                {
                    int close = input.IndexOf(@"}\", i + volumePrefix.Length, StringComparison.Ordinal);
                    Guid volume;
                    if (close == i + volumePrefix.Length + 36 &&
                        Guid.TryParse(input.Substring(i + volumePrefix.Length, 36), out volume))
                        rootSeparator = close + 1;
                }

                if (rootSeparator < 0)
                {
                    sb.Append(input[i++]);
                    continue;
                }

                int end = rootSeparator + 1;
                int lastSep = rootSeparator;
                while (end < input.Length)
                {
                    char c = input[end];
                    if (c == '"' || c == '\'' || c == ';' || c == ',' || c == '\r' || c == '\n' || c == ')' || c == ']' ||
                        c == '\u201C' || c == '\u201D' || c == '\u2018' || c == '\u2019' ||
                        c == '\uFF08' || c == '\uFF09' || c == '\uFF0C' || c == '\uFF1B' || c == '\u3002' || c == '\u3011')
                        break;

                    // A diagnostic suffix may follow an unquoted path. Its slash is not part of the filename.
                    if ((c == 'W' || c == 'w') && end + 6 < input.Length && char.IsDigit(input[end + 6]) &&
                        (char.IsWhiteSpace(input[end - 1]) || input[end - 1] == '(') &&
                        string.Compare(input, end, "Win32=", 0, 6, StringComparison.OrdinalIgnoreCase) == 0)
                        break;

                    if (end > i + 3 &&
                        char.IsLetter(c) &&
                        end + 2 < input.Length &&
                        input[end + 1] == ':' &&
                        (input[end + 2] == '\\' || input[end + 2] == '/') &&
                        !char.IsLetterOrDigit(input[end - 1]))
                        break;

                    if (c == '\\' || c == '/')
                        lastSep = end;
                    end++;
                }

                string fullSegment = input.Substring(i, end - i).TrimEnd();
                if (lastSep > rootSeparator && lastSep + 1 < i + fullSegment.Length)
                {
                    string fileName = input.Substring(lastSep + 1, (i + fullSegment.Length) - (lastSep + 1));
                    sb.Append("<local-path>\\");
                    sb.Append(fileName);
                }
                else
                {
                    sb.Append("<local-path>");
                }

                // Preserve any trailing spaces before the delimiter
                int trailingSpaces = (end - i) - fullSegment.Length;
                if (trailingSpaces > 0)
                    sb.Append(' ', trailingSpaces);

                i = end;
            }
            return sb.ToString();
        }

        internal static string ReplaceOrdinalIgnoreCase(string input, string pattern, string replacement)
        {
            if (string.IsNullOrEmpty(input) || string.IsNullOrEmpty(pattern))
                return input;

            string trimmedPattern = pattern.TrimEnd('\\', '/');
            if (string.IsNullOrEmpty(trimmedPattern))
                return input;

            int idx = input.IndexOf(trimmedPattern, StringComparison.OrdinalIgnoreCase);
            if (idx < 0)
                return input;

            var sb = new StringBuilder(input.Length);
            int pos = 0;
            while (idx >= 0)
            {
                sb.Append(input, pos, idx - pos);
                sb.Append(replacement);
                pos = idx + trimmedPattern.Length;
                idx = input.IndexOf(trimmedPattern, pos, StringComparison.OrdinalIgnoreCase);
            }
            sb.Append(input, pos, input.Length - pos);
            return sb.ToString();
        }

        private static string RedactWindowsUsersSegment(string input)
        {
            if (string.IsNullOrEmpty(input))
                return input;

            const string marker = ":\\Users\\";
            int searchStart = 0;
            int idx = input.IndexOf(marker, searchStart, StringComparison.OrdinalIgnoreCase);
            if (idx < 0)
                return input;

            var sb = new StringBuilder(input.Length);
            int copyPos = 0;
            while (idx >= 0)
            {
                int driveStart = idx - 1;
                if (driveStart >= 0 && char.IsLetter(input[driveStart]))
                {
                    int nameStart = idx + marker.Length;
                    int nameEnd = nameStart;
                    while (nameEnd < input.Length &&
                           input[nameEnd] != '\\' &&
                           input[nameEnd] != '/' &&
                           input[nameEnd] != ' ' &&
                           input[nameEnd] != '"' &&
                           input[nameEnd] != '\'' &&
                           input[nameEnd] != ';' &&
                           input[nameEnd] != ',')
                    {
                        nameEnd++;
                    }

                    if (nameEnd > nameStart)
                    {
                        sb.Append(input, copyPos, driveStart - copyPos);
                        sb.Append("%USERPROFILE%");
                        copyPos = nameEnd;
                        searchStart = nameEnd;
                    }
                    else
                    {
                        searchStart = nameStart;
                    }
                }
                else
                {
                    searchStart = idx + marker.Length;
                }

                idx = input.IndexOf(marker, searchStart, StringComparison.OrdinalIgnoreCase);
            }

            sb.Append(input, copyPos, input.Length - copyPos);
            return sb.ToString();
        }

        private static string SanitizeSingleLine(string value)
        {
            if (string.IsNullOrEmpty(value))
                return string.Empty;

            return value.Replace('\r', ' ').Replace('\n', ' ').Replace('\0', ' ').Trim();
        }

        private static void WriteEntry(string level, string category, string message, int win32Error)
        {
            try
            {
                string safeCat = SanitizeSingleLine(string.IsNullOrWhiteSpace(category) ? "General" : category);
                string safeMsg = SanitizeSingleLine(RedactSensitivePaths(message));
                string timestamp = DateTime.UtcNow.ToString("yyyy-MM-ddTHH:mm:ss.fffZ");

                string line;
                if (win32Error != 0)
                {
                    line = string.Format(
                        "[{0}] [v{1}] [{2}] [{3}] {4} (Win32={5}/0x{5:X8}){6}",
                        timestamp,
                        ToolVersion,
                        level,
                        safeCat,
                        safeMsg,
                        win32Error,
                        "\n");
                }
                else
                {
                    line = string.Format(
                        "[{0}] [v{1}] [{2}] [{3}] {4}{5}",
                        timestamp,
                        ToolVersion,
                        level,
                        safeCat,
                        safeMsg,
                        "\n");
                }

                byte[] entryBytes = Utf8NoBom.GetBytes(line);

                lock (_logLock)
                {
                    string logPath = string.IsNullOrWhiteSpace(_logFilePathOverride)
                        ? DefaultLogFilePath
                        : _logFilePathOverride;

                    if (string.IsNullOrWhiteSpace(logPath))
                        return;

                    string dir = Path.GetDirectoryName(logPath);
                    if (!string.IsNullOrWhiteSpace(dir) && !Directory.Exists(dir))
                        Directory.CreateDirectory(dir);

                    RotateIfNeeded(logPath, entryBytes.Length);

                    using (var fs = new FileStream(logPath, FileMode.Append, FileAccess.Write, FileShare.Read))
                    {
                        fs.Write(entryBytes, 0, entryBytes.Length);
                        fs.Flush();
                    }
                }
            }
            catch
            {
                // Diagnostic logging must never throw or disrupt application execution.
            }
        }

        private static void RotateIfNeeded(string logPath, int incomingByteCount)
        {
            var info = new FileInfo(logPath);
            if (!info.Exists)
                return;

            long currentLen = info.Length;
            if (currentLen < MaxLogFileBytes && currentLen + incomingByteCount <= MaxLogFileBytes)
                return;

            string backupPath = logPath + ".1";
            if (File.Exists(backupPath))
                File.Delete(backupPath);

            File.Move(logPath, backupPath);
        }
    }
}
