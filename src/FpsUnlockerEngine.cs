using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Threading;

namespace PetitPlanetFpsUnlocker
{
    public enum EngineState
    {
        Idle = 0,
        Launching = 1,
        Initializing = 2,
        Monitoring = 3,
        MonitoringError = 4,
        UserStopped = 5,
        GameExited = 6,
        Disposing = 7,
        Disposed = 8
    }

    public enum AuthenticodeTrustStatus
    {
        ValidExpectedPublisher = 0,
        ValidOtherPublisher = 1,
        Unsigned = 2,
        InvalidDigest = 3,
        Revoked = 4,
        Expired = 5,
        UntrustedChain = 6,
        RevocationUnknown = 7,
        VerificationError = 8
    }

    public enum ProcessCheckStatus
    {
        Running = 0,
        Exited = 1,
        CheckFailed = 2
    }

    public sealed class TargetIdentityInfo
    {
        public string CanonicalExePath { get; internal set; }
        public string ProductVersion { get; internal set; }
        public string FileVersion { get; internal set; }
        public string ProductName { get; internal set; }
        public string CompanyName { get; internal set; }
        public string LegalCopyright { get; internal set; }
        public bool IsSigned { get; internal set; }
        public bool IsTrustVerified { get; internal set; }
        public bool IsPublisherVerified { get; internal set; }
        public string SignerCommonName { get; internal set; }
        public string SignerSubject { get; internal set; }
        public int TrustStatusCode { get; internal set; }
        public int TrustWin32LastError { get; internal set; }
        public AuthenticodeTrustStatus TrustClassification { get; internal set; }
    }

    internal interface IAuthenticodeVerifier
    {
        bool VerifyFile(
            string filePath,
            out int trustHResult,
            out int lastWin32Error,
            out string signerCommonName,
            out string signerSubject);
    }

    internal interface IBinaryContentInspector
    {
        bool VerifyPe64Header(string filePath, out string error);
        void ReadAuxiliaryFileVersionInfo(string filePath, TargetIdentityInfo info, string displayName);
    }

    public enum RunningInstanceCheckResult
    {
        NotRunning = 0,
        AlreadyRunning = 1,
        CheckFailed = 2
    }

    internal interface IProcessBackend
    {
        bool ValidateLaunchTarget(
            string rawGameExePath,
            string approvedIdentity,
            out LaunchFiles files,
            out string canonicalExePath,
            out string gameDir,
            out uint fpsRva,
            out uint expectedImageSize,
            out string unityVersion,
            out bool isVerifiedUnityVersion,
            out bool requiresConfirmation,
            out string error);

        RunningInstanceCheckResult CheckGameAlreadyRunning(string canonicalExePath, out string reason);

        bool CreateProcess(
            string canonicalExePath,
            string commandLine,
            string workingDir,
            out IntPtr processHandle,
            out uint processId,
            out DateTime? processStartTimeUtc,
            out int startTimeWin32Error,
            out int win32Error,
            out string error);

        ProcessCheckStatus CheckProcessStatus(IntPtr processHandle, out int win32Error);

        ModuleResult QueryModule(IntPtr processHandle, uint processId, string moduleName);

        bool ReadMemory(
            IntPtr processHandle,
            IntPtr address,
            byte[] buffer,
            int size,
            out int bytesRead,
            out int win32Error);

        bool WriteMemory(
            IntPtr processHandle,
            IntPtr address,
            byte[] buffer,
            int size,
            out int bytesWritten,
            out int win32Error);

        void CloseProcessHandle(IntPtr processHandle);

        ProcessCheckStatus CheckProcessStatusByPid(uint processId, DateTime? expectedStartTimeUtc, out int win32Error);
    }

    /// <summary>
    /// Locates Unity's Application.targetFrameRate variable in UnityPlayer.dll via strict PE pattern scanning,
    /// verifies the target executable identity, launches the game process, and keeps the target frame rate applied.
    /// </summary>
    public sealed class FpsUnlockerEngine : IDisposable
    {
        private const int DefaultModuleWaitTimeoutMs = 60000;
        private const int DefaultModulePollIntervalMs = 250;
        private const int DefaultFpsPollIntervalMs = 1000;
        private const int DefaultJoinTimeoutMs = 3000;
        private const int DefaultMaxConsecutiveReadErrors = 30;
        private const int DefaultMaxConsecutiveInvalidValues = 15;
        private const int SaneMaxReadFps = 1000;
        private const int ExpectedInitialTargetFrameRate = -1;
        private const int MaxPeSections = 96;
        private const int MaxCommandLineLength = 32767;
        private const string ExpectedExeFileName = "PetitPlanet.exe";
        private const string ExpectedUnityDllFileName = "UnityPlayer.dll";
        private const string ExpectedPublisherCommonName = "miHoYo Co.,Ltd.";

        // Publisher allowlists determined from read-only inspection of official PC binaries (CN: miHoYo Co.,Ltd.),
        // with standard Unity signers also recognized for UnityPlayer.dll. Whitespace is normalized before matching.
        internal static readonly string[] ExpectedExePublishers = new string[]
        {
            "miHoYo Co.,Ltd."
        };

        internal static readonly string[] ExpectedUnityDllPublishers = new string[]
        {
            "miHoYo Co.,Ltd.",
            "Unity Technologies ApS",
            "Unity Technologies"
        };

        internal static readonly string[] VerifiedUnityVersions = new string[] { "2022.3.43f1" };

        // Byte signature in Unity 2022.3.x UnityPlayer.dll (.text) where Application.targetFrameRate is loaded
        // and divided into 1.0f to compute target frame time. Wildcards are represented by -1.
        //
        // 8B 05 ?? ?? ?? ??       mov eax, [rip + disp32]  ; g_TargetFrameRate
        // 0F 5B C9                cvtdq2ps xmm1, xmm1
        // F3 0F 59 0D ?? ?? ?? ?? mulss xmm1, [rip + ...]
        // F3 0F 58 C8             addss xmm1, xmm0
        // F3 0F 11 4B 1C          movss [rbx+0x1C], xmm1
        // 85 C0                   test eax, eax
        // 7E ??                   jle +??
        // F3 0F 10 0D ?? ?? ?? ?? movss xmm1, [rip + 1.0f]
        // 66 0F 6E C0             movd xmm0, eax
        // 0F 5B C0                cvtdq2ps xmm0, xmm0
        // F3 0F 5E C8             divss xmm1, xmm0         ; 1.0f / targetFrameRate
        internal static readonly int[] PrimaryPattern = new int[]
        {
            0x8B, 0x05, -1, -1, -1, -1,
            0x0F, 0x5B, 0xC9,
            0xF3, 0x0F, 0x59, 0x0D, -1, -1, -1, -1,
            0xF3, 0x0F, 0x58, 0xC8,
            0xF3, 0x0F, 0x11, 0x4B, 0x1C,
            0x85, 0xC0,
            0x7E, -1,
            0xF3, 0x0F, 0x10, 0x0D, -1, -1, -1, -1,
            0x66, 0x0F, 0x6E, 0xC0,
            0x0F, 0x5B, 0xC0,
            0xF3, 0x0F, 0x5E, 0xC8
        };

        private enum SessionEndReason
        {
            Unknown = 0,
            ConfirmedGameExit = 1,
            UserStopped = 2,
            MonitoringError = 3
        }

        internal WindowVisibilityTracker Tracker { get; private set; }
        internal long LastVisibilityWork;
        internal int MonitorPasses;
        internal int SessionBackground
        {
            get
            {
                lock (_stateLock)
                {
                    var settings = _currentSession == null ? null : _currentSession.Options;
                    return settings != null && settings.ReduceBackground ? settings.BackgroundFps : 0;
                }
            }
        }

        private sealed class MonitoringSession
        {
            public long Id;
            public ManualResetEvent StopEvent;
            public AutoResetEvent FpsChangedEvent;
            public IntPtr ProcessHandle;
            public uint ProcessId;
            public Func<bool> Cancelled;
            public bool Attached, Automatic, Denied;
            public readonly Stopwatch Runtime = Stopwatch.StartNew();
            public ModuleResult LastQuery;
            public long NextRecoveryLog;
            public string Mode { get { return !Attached ? "Launch" : Automatic ? "AutoAttach" : "Attach"; } }
            public AppConfig Options;
            public DateTime? ProcessStartTimeUtc;
            public int StartTimeWin32Error;
            public LaunchFiles Files;
            public string GamePath;
            public string Identity;
            public uint FpsRva;
            public uint ExpectedImageSize;
            public Thread WorkerThread;
            public volatile bool StopRequested;
        }

        private readonly object _stateLock = new object();
        private readonly IProcessBackend _backend;
        internal Func<long> ElapsedForTest { get; set; }
        private long RuntimeMs(MonitoringSession session)
        {
            return ElapsedForTest == null ? session.Runtime.ElapsedMilliseconds : ElapsedForTest();
        }

        internal AppConfig Options { get; set; }
        internal bool CloseAfterExit { get; private set; }
        private volatile string _displayStatus;
        internal string DisplayStatus { get { return _displayStatus; } }
        private volatile int _effectiveFps;
        internal int EffectiveFps { get { return _effectiveFps; } }
        private int _targetFps = AppConfig.DefaultFps;
        private sealed class Confirmation
        {
            internal string Identity, Path, Arguments;
            internal AppConfig Settings;
        }
        private Confirmation _pendingIdentity;
        internal long SessionGeneration { get { lock (_stateLock) return _nextSessionId; } }
        private string _lastRecoveryFailure;
        private long _lastRecoverySessionId;
        private string _lastPriorityWarning;
        private long _lastPrioritySessionId;
        internal string LastRecoveryFailure { get { lock (_stateLock) return _lastRecoveryFailure; } }
        internal long LastRecoverySessionId { get { lock (_stateLock) return _lastRecoverySessionId; } }
        internal string LastPriorityWarning { get { lock (_stateLock) return _lastPriorityWarning; } }
        internal long LastPrioritySessionId { get { lock (_stateLock) return _lastPrioritySessionId; } }
        private MonitoringSession _retrySession;
        private bool _closeWhenTrackedExits;
        private int _disposeOnce;
        private volatile bool _isDisposed;
        private EngineState _state = EngineState.Idle;
        private MonitoringSession _currentSession;
        private Thread _danglingWorker;
        private long _nextSessionId;
        private long _activeSessionId;
        private uint _activeFpsRva;
        private IntPtr _trackedProcessHandle = IntPtr.Zero;
        private uint _lastTrackedPid;
        private DateTime? _lastTrackedStartTimeUtc;

        // Internal test-configurable timings & retry thresholds (defaults match production)
        internal int JoinTimeoutMs = DefaultJoinTimeoutMs;
        internal int ModuleWaitTimeoutMs = DefaultModuleWaitTimeoutMs;
        internal int ModulePollIntervalMs = DefaultModulePollIntervalMs;
        internal int FpsPollIntervalMs = DefaultFpsPollIntervalMs;
        internal int MaxConsecutiveReadErrors = DefaultMaxConsecutiveReadErrors;
        internal int MaxConsecutiveInvalidValues = DefaultMaxConsecutiveInvalidValues;

        private int _prematureObjectDisposedCountForTest;
        internal ManualResetEvent LastStopEventForTest;
        internal AutoResetEvent LastFpsChangedEventForTest;
        internal Action BeforePostFinallyEventsForTest { get; set; }
        internal Action BeforeSessionStartForTest { get; set; }

        internal enum StatusSeverity { Info, Warning, Error }
        internal event Action<string, StatusSeverity> StatusReported;
        public event Action<string, bool> StatusChanged;
        public event Action<EngineState> StateChanged;
        public event Action GameExited;

        public FpsUnlockerEngine()
            : this(Win32ProcessBackend.Instance)
        {
        }

        internal FpsUnlockerEngine(IProcessBackend backend)
        {
            _backend = backend ?? Win32ProcessBackend.Instance;
        }

        internal int PrematureObjectDisposedCountForTest
        {
            get { return Volatile.Read(ref _prematureObjectDisposedCountForTest); }
        }

        public EngineState State
        {
            get
            {
                lock (_stateLock)
                {
                    return _state;
                }
            }
        }

        public int TargetFps
        {
            get { return Volatile.Read(ref _targetFps); }
            set
            {
                int clamped = AppConfig.ClampFps(value);
                int prev = Interlocked.Exchange(ref _targetFps, clamped);
                if (prev != clamped && !_isDisposed)
                {
                    lock (_stateLock)
                    {
                        if (_currentSession != null && _currentSession.FpsChangedEvent != null)
                        {
                            try
                            {
                                _currentSession.FpsChangedEvent.Set();
                            }
                            catch (ObjectDisposedException)
                            {
                                // Session already ended
                            }
                        }
                    }
                }
            }
        }

        public bool IsRunning
        {
            get
            {
                lock (_stateLock)
                {
                    return (_currentSession != null && _currentSession.WorkerThread != null && _currentSession.WorkerThread.IsAlive) ||
                           (_danglingWorker != null && _danglingWorker.IsAlive);
                }
            }
        }

        public bool IsInitialized
        {
            get
            {
                lock (_stateLock)
                {
                    return _state == EngineState.Monitoring;
                }
            }
        }

        public uint ActiveFpsRva
        {
            get
            {
                lock (_stateLock)
                {
                    if (_state == EngineState.Initializing || _state == EngineState.Monitoring)
                        return _activeFpsRva;
                    return 0;
                }
            }
        }

        internal static bool TryNormalizeGamePath(string raw, out string path, out string error)
        {
            return TryNormalizeTargetPath(raw, ExpectedExeFileName, out path, out error);
        }

        private static bool TryNormalizeTargetPath(string raw, string expectedName, out string path, out string error)
        {
            path = null;
            error = "请提供本地磁盘上有效的 " + expectedName + " 完整路径。";
            if (string.IsNullOrWhiteSpace(raw) || raw.IndexOfAny(Path.GetInvalidPathChars()) >= 0)
                return false;
            string value = raw.Trim().Replace('/', '\\');
            bool extended = value.StartsWith(@"\\?\", StringComparison.Ordinal);
            if (extended) value = value.Substring(4);
            if (value.Length < 3 || !((value[0] >= 'A' && value[0] <= 'Z') || (value[0] >= 'a' && value[0] <= 'z')) ||
                value[1] != ':' || value[2] != '\\')
                return false;
            try
            {
                foreach (string part in value.Substring(3).Split('\\'))
                {
                    if (!extended && (part == "." || part == "..")) continue;
                    if (part.Length == 0 || part.EndsWith(".", StringComparison.Ordinal) ||
                        part.EndsWith(" ", StringComparison.Ordinal) || part.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 ||
                        System.Text.RegularExpressions.Regex.IsMatch(part, @"^(CON|PRN|AUX|NUL|CONIN\$|CONOUT\$|(?:COM|LPT)[1-9¹²³]) *(?:\.|$)",
                            System.Text.RegularExpressions.RegexOptions.IgnoreCase | System.Text.RegularExpressions.RegexOptions.CultureInvariant))
                        return false;
                }
                if (!string.Equals(Path.GetFileName(value), expectedName, StringComparison.OrdinalIgnoreCase))
                    return false;
                string full = Path.GetFullPath(value);
                path = extended || full.Length >= 260 ? @"\\?\" + full : full;
                error = null;
                return true;
            }
            catch (Exception ex)
            {
                error = "路径格式无效：" + ex.Message;
                return false;
            }
        }

        private static bool ValidateTargetPath(string raw, string expectedName, out string path, out string error)
        {
            if (!TryNormalizeTargetPath(raw, expectedName, out path, out error)) return false;
            try
            {
                string drive = path.StartsWith(@"\\?\", StringComparison.Ordinal) ? path.Substring(4, 3) : path.Substring(0, 3);
                DriveType type = new DriveInfo(drive).DriveType;
                if ((type == DriveType.Fixed || type == DriveType.Removable || type == DriveType.Ram) && File.Exists(path))
                    return true;
                error = expectedName + " 不存在或未位于可用的本地磁盘。";
            }
            catch (Exception ex) { error = "检查本地文件失败：" + ex.Message; }
            path = null;
            return false;
        }

        public static bool ValidateGameExecutablePath(string rawPath, out string canonicalPath, out string error)
        {
            return ValidateTargetPath(rawPath, ExpectedExeFileName, out canonicalPath, out error);
        }

        public static bool ValidateUnityPlayerPath(string rawPath, out string canonicalPath, out string error)
        {
            return ValidateTargetPath(rawPath, ExpectedUnityDllFileName, out canonicalPath, out error);
        }

        internal static string NormalizePublisherName(string name)
        {
            if (string.IsNullOrWhiteSpace(name))
                return string.Empty;

            string trimmed = name.Trim();
            var sb = new StringBuilder(trimmed.Length);
            bool prevWhitespace = false;
            for (int i = 0; i < trimmed.Length; i++)
            {
                char c = trimmed[i];
                if (char.IsWhiteSpace(c))
                {
                    if (!prevWhitespace)
                    {
                        sb.Append(' ');
                        prevWhitespace = true;
                    }
                }
                else
                {
                    sb.Append(c);
                    prevWhitespace = false;
                }
            }
            return sb.ToString();
        }

        internal static bool IsExpectedPublisher(string signerCommonName, string[] expectedPublishers)
        {
            string normalizedSigner = NormalizePublisherName(signerCommonName);
            if (string.IsNullOrEmpty(normalizedSigner) || expectedPublishers == null)
                return false;

            for (int i = 0; i < expectedPublishers.Length; i++)
            {
                string expected = NormalizePublisherName(expectedPublishers[i]);
                if (!string.IsNullOrEmpty(expected) &&
                    string.Equals(normalizedSigner, expected, StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }
            }
            return false;
        }

        /// <summary>
        /// Classifies WinVerifyTrust HRESULT + GetLastError + verified signer CN into explicit AuthenticodeTrustStatus.
        /// Priority order:
        /// 1) Explicit digest HRESULT (TRUST_E_BAD_DIGEST / CRYPT_E_HASH_VALUE) -> InvalidDigest (hard reject).
        /// 2) HRESULT == TRUST_E_NOSIGNATURE -> digest LastError => InvalidDigest; 0 / TRUST_E_NOSIGNATURE /
        ///    TRUST_E_SUBJECT_FORM_UNKNOWN / TRUST_E_PROVIDER_UNKNOWN / any other non-digest LastError => Unsigned.
        /// 3) HRESULT == 0 -> verification succeeded regardless of LastError; classify by publisher CN.
        /// 4) All other HRESULTs -> classify strictly by HRESULT without LastError override (unknown => VerificationError).
        /// </summary>
        public static AuthenticodeTrustStatus ClassifyTrustResult(
            int trustHResult,
            int lastWin32Error,
            string signerCommonName,
            string[] expectedPublishers,
            out bool isHardReject)
        {
            isHardReject = true;

            // Priority 1: HRESULT itself explicitly reports digest/hash mismatch -> hard reject InvalidDigest.
            if (trustHResult == NativeMethods.TRUST_E_BAD_DIGEST ||
                trustHResult == NativeMethods.CRYPT_E_HASH_VALUE)
            {
                isHardReject = true;
                return AuthenticodeTrustStatus.InvalidDigest;
            }

            // Priority 2: HRESULT == TRUST_E_NOSIGNATURE -> inspect LastError ONLY for explicit digest errors.
            // 0, TRUST_E_NOSIGNATURE, TRUST_E_SUBJECT_FORM_UNKNOWN, TRUST_E_PROVIDER_UNKNOWN, and any other
            // non-digest error code (including unrelated Win32 LastError residue) all classify as Unsigned.
            if (trustHResult == NativeMethods.TRUST_E_NOSIGNATURE)
            {
                if (lastWin32Error == NativeMethods.TRUST_E_BAD_DIGEST ||
                    lastWin32Error == NativeMethods.CRYPT_E_HASH_VALUE)
                {
                    isHardReject = true;
                    return AuthenticodeTrustStatus.InvalidDigest;
                }

                if (lastWin32Error == 0 ||
                    lastWin32Error == NativeMethods.TRUST_E_NOSIGNATURE ||
                    lastWin32Error == NativeMethods.TRUST_E_SUBJECT_FORM_UNKNOWN ||
                    lastWin32Error == NativeMethods.TRUST_E_PROVIDER_UNKNOWN)
                {
                    isHardReject = false;
                    return AuthenticodeTrustStatus.Unsigned;
                }

                isHardReject = false;
                return AuthenticodeTrustStatus.Unsigned;
            }

            // Priority 3: HRESULT == 0 -> WinVerifyTrust succeeded; NEVER let LastError override success.
            if (trustHResult == 0)
            {
                string normalizedCn = NormalizePublisherName(signerCommonName);
                if (string.IsNullOrEmpty(normalizedCn))
                {
                    // WinVerifyTrust returned 0 but signer certificate could not be extracted: fail closed.
                    isHardReject = true;
                    return AuthenticodeTrustStatus.VerificationError;
                }

                isHardReject = false;
                if (IsExpectedPublisher(normalizedCn, expectedPublishers))
                    return AuthenticodeTrustStatus.ValidExpectedPublisher;

                return AuthenticodeTrustStatus.ValidOtherPublisher;
            }

            // Priority 4: All other HRESULTs follow strict HRESULT classification without LastError override.
            if (trustHResult == NativeMethods.CRYPT_E_BAD_MSG ||
                trustHResult == NativeMethods.CRYPT_E_FILE_ERROR)
            {
                isHardReject = true;
                return AuthenticodeTrustStatus.InvalidDigest;
            }

            if (trustHResult == NativeMethods.CERT_E_REVOKED)
            {
                isHardReject = true;
                return AuthenticodeTrustStatus.Revoked;
            }

            if (trustHResult == NativeMethods.CERT_E_EXPIRED ||
                trustHResult == NativeMethods.CERT_E_VALIDITYPERIODNESTING ||
                trustHResult == NativeMethods.TRUST_E_TIME_STAMP)
            {
                isHardReject = true;
                return AuthenticodeTrustStatus.Expired;
            }

            if (trustHResult == NativeMethods.CERT_E_UNTRUSTEDROOT ||
                trustHResult == NativeMethods.CERT_E_UNTRUSTEDTESTROOT ||
                trustHResult == NativeMethods.CERT_E_CHAINING ||
                trustHResult == NativeMethods.CERT_E_WRONG_USAGE ||
                trustHResult == NativeMethods.CERT_E_CN_NO_MATCH ||
                trustHResult == NativeMethods.CERT_E_PURPOSE ||
                trustHResult == NativeMethods.CERT_E_MALFORMED ||
                trustHResult == NativeMethods.TRUST_E_EXPLICIT_DISTRUST ||
                trustHResult == NativeMethods.TRUST_E_SUBJECT_NOT_TRUSTED ||
                trustHResult == NativeMethods.TRUST_E_CERT_SIGNATURE ||
                trustHResult == NativeMethods.CRYPT_E_SECURITY_SETTINGS)
            {
                isHardReject = true;
                return AuthenticodeTrustStatus.UntrustedChain;
            }

            if (trustHResult == NativeMethods.CERT_E_REVOCATION_FAILURE ||
                trustHResult == NativeMethods.CRYPT_E_REVOCATION_OFFLINE ||
                trustHResult == NativeMethods.CRYPT_E_NO_REVOCATION_CHECK)
            {
                // Offline/cache-only revocation unknown: NEVER auto-trusted and NEVER conflated with Revoked.
                // Surface explicit warning and require per-launch user confirmation.
                isHardReject = false;
                return AuthenticodeTrustStatus.RevocationUnknown;
            }

            // Fail-closed on any unknown/unrecognized HRESULT.
            isHardReject = true;
            return AuthenticodeTrustStatus.VerificationError;
        }

        public static bool IsUserConfirmableTrustStatus(AuthenticodeTrustStatus status)
        {
            return status == AuthenticodeTrustStatus.Unsigned ||
                   status == AuthenticodeTrustStatus.ValidOtherPublisher ||
                   status == AuthenticodeTrustStatus.RevocationUnknown;
        }

        /// <summary>
        /// Direct real Windows Authenticode verification entry point (cache-only chain revocation check).
        /// </summary>
        public static bool VerifyFileAuthenticode(
            string filePath,
            string[] expectedPublishers,
            out AuthenticodeTrustStatus status,
            out int trustHResult,
            out string signerCommonName,
            out string error)
        {
            return VerifyFileAuthenticodeWithVerifier(
                filePath,
                expectedPublishers,
                WinTrustAuthenticodeVerifier.Instance,
                out status,
                out trustHResult,
                out signerCommonName,
                out error);
        }

        internal static bool VerifyFileAuthenticodeWithVerifier(
            string filePath,
            string[] expectedPublishers,
            IAuthenticodeVerifier verifier,
            out AuthenticodeTrustStatus status,
            out int trustHResult,
            out string signerCommonName,
            out string error)
        {
            status = AuthenticodeTrustStatus.VerificationError;
            trustHResult = 0;
            signerCommonName = string.Empty;
            error = null;

            IAuthenticodeVerifier effectiveVerifier = verifier ?? WinTrustAuthenticodeVerifier.Instance;
            int lastErr;
            string signerSubject;
            bool callOk = effectiveVerifier.VerifyFile(filePath, out trustHResult, out lastErr, out signerCommonName, out signerSubject);
            if (!callOk)
            {
                status = AuthenticodeTrustStatus.VerificationError;
                error = "调用系统数字签名校验 (WinVerifyTrust) 失败。";
                return false;
            }

            bool isHardReject;
            status = ClassifyTrustResult(trustHResult, lastErr, signerCommonName, expectedPublishers, out isHardReject);
            return status == AuthenticodeTrustStatus.ValidExpectedPublisher;
        }

        /// <summary>
        /// Verifies target PetitPlanet.exe: Windows Authenticode FIRST, then PE32+ x64 header and auxiliary FileVersionInfo.
        /// </summary>
        public static bool VerifyGameExecutableIdentity(
            string canonicalExePath,
            bool userConfirmedUnverified,
            out TargetIdentityInfo info,
            out bool requiresConfirmation,
            out string error)
        {
            return VerifyGameExecutableIdentityInternal(
                canonicalExePath,
                userConfirmedUnverified,
                WinTrustAuthenticodeVerifier.Instance,
                RealBinaryContentInspector.Instance,
                out info,
                out requiresConfirmation,
                out error);
        }

        internal static bool VerifyGameExecutableIdentityInternal(
            string canonicalExePath,
            bool userConfirmedUnverified,
            IAuthenticodeVerifier verifier,
            out TargetIdentityInfo info,
            out bool requiresConfirmation,
            out string error)
        {
            return VerifyGameExecutableIdentityInternal(
                canonicalExePath,
                userConfirmedUnverified,
                verifier,
                RealBinaryContentInspector.Instance,
                out info,
                out requiresConfirmation,
                out error);
        }

        internal static bool VerifyGameExecutableIdentityInternal(
            string canonicalExePath,
            bool userConfirmedUnverified,
            IAuthenticodeVerifier verifier,
            IBinaryContentInspector contentInspector,
            out TargetIdentityInfo info,
            out bool requiresConfirmation,
            out string error)
        {
            info = new TargetIdentityInfo();
            requiresConfirmation = false;
            error = null;

            string validatedPath;
            if (!ValidateGameExecutablePath(canonicalExePath, out validatedPath, out error))
                return false;

            if (!VerifyBinaryAuthenticodeOnly(
                validatedPath,
                ExpectedExeFileName,
                ExpectedExePublishers,
                userConfirmedUnverified,
                verifier,
                out info,
                out requiresConfirmation,
                out error))
            {
                return false;
            }

            return VerifyBinaryStructureAndMetadata(validatedPath, ExpectedExeFileName, contentInspector, info, out error);
        }

        /// <summary>
        /// Verifies target UnityPlayer.dll independently: Windows Authenticode FIRST, then PE32+ x64 header and auxiliary FileVersionInfo.
        /// </summary>
        public static bool VerifyUnityPlayerIdentity(
            string unityDllPath,
            bool userConfirmedUnverified,
            out TargetIdentityInfo info,
            out bool requiresConfirmation,
            out string error)
        {
            return VerifyUnityPlayerIdentityInternal(
                unityDllPath,
                userConfirmedUnverified,
                WinTrustAuthenticodeVerifier.Instance,
                RealBinaryContentInspector.Instance,
                out info,
                out requiresConfirmation,
                out error);
        }

        internal static bool VerifyUnityPlayerIdentityInternal(
            string unityDllPath,
            bool userConfirmedUnverified,
            IAuthenticodeVerifier verifier,
            out TargetIdentityInfo info,
            out bool requiresConfirmation,
            out string error)
        {
            return VerifyUnityPlayerIdentityInternal(
                unityDllPath,
                userConfirmedUnverified,
                verifier,
                RealBinaryContentInspector.Instance,
                out info,
                out requiresConfirmation,
                out error);
        }

        internal static bool VerifyUnityPlayerIdentityInternal(
            string unityDllPath,
            bool userConfirmedUnverified,
            IAuthenticodeVerifier verifier,
            IBinaryContentInspector contentInspector,
            out TargetIdentityInfo info,
            out bool requiresConfirmation,
            out string error)
        {
            info = new TargetIdentityInfo();
            requiresConfirmation = false;
            error = null;

            string validatedPath;
            if (!ValidateUnityPlayerPath(unityDllPath, out validatedPath, out error))
                return false;

            if (!VerifyBinaryAuthenticodeOnly(
                validatedPath,
                ExpectedUnityDllFileName,
                ExpectedUnityDllPublishers,
                userConfirmedUnverified,
                verifier,
                out info,
                out requiresConfirmation,
                out error))
            {
                return false;
            }

            return VerifyBinaryStructureAndMetadata(validatedPath, ExpectedUnityDllFileName, contentInspector, info, out error);
        }

        /// <summary>
        /// Independently verifies BOTH PetitPlanet.exe and sibling UnityPlayer.dll via Authenticode BEFORE
        /// parsing PE headers, FileVersionInfo, scanning signatures, or calling CreateProcessW.
        /// Validating one binary NEVER grants trust to the other; hard rejections on either binary abort immediately.
        /// </summary>
        public static bool VerifyLaunchBinaries(
            string rawGameExePath,
            bool userConfirmedUnverified,
            out string canonicalExePath,
            out string canonicalUnityDllPath,
            out TargetIdentityInfo exeInfo,
            out TargetIdentityInfo dllInfo,
            out bool requiresConfirmation,
            out string error)
        {
            return VerifyLaunchBinariesInternal(
                rawGameExePath,
                userConfirmedUnverified,
                WinTrustAuthenticodeVerifier.Instance,
                RealBinaryContentInspector.Instance,
                out canonicalExePath,
                out canonicalUnityDllPath,
                out exeInfo,
                out dllInfo,
                out requiresConfirmation,
                out error);
        }

        internal static bool VerifyLaunchBinariesInternal(
            string rawGameExePath,
            bool userConfirmedUnverified,
            IAuthenticodeVerifier verifier,
            out string canonicalExePath,
            out string canonicalUnityDllPath,
            out TargetIdentityInfo exeInfo,
            out TargetIdentityInfo dllInfo,
            out bool requiresConfirmation,
            out string error)
        {
            return VerifyLaunchBinariesInternal(
                rawGameExePath,
                userConfirmedUnverified,
                verifier,
                RealBinaryContentInspector.Instance,
                out canonicalExePath,
                out canonicalUnityDllPath,
                out exeInfo,
                out dllInfo,
                out requiresConfirmation,
                out error);
        }

        internal static bool VerifyLaunchBinariesInternal(
            string rawGameExePath,
            bool userConfirmedUnverified,
            IAuthenticodeVerifier verifier,
            IBinaryContentInspector contentInspector,
            out string canonicalExePath,
            out string canonicalUnityDllPath,
            out TargetIdentityInfo exeInfo,
            out TargetIdentityInfo dllInfo,
            out bool requiresConfirmation,
            out string error,
            LaunchFiles files = null,
            string approvedIdentity = null)
        {
            canonicalExePath = null;
            canonicalUnityDllPath = null;
            exeInfo = new TargetIdentityInfo();
            dllInfo = new TargetIdentityInfo();
            requiresConfirmation = false;
            error = null;

            // Step 1: Canonical path validation & file existence checks (no PE or FileVersionInfo parsing yet)
            if (!ValidateGameExecutablePath(rawGameExePath, out canonicalExePath, out error))
                return false;

            string gameDir = Path.GetDirectoryName(canonicalExePath);
            if (string.IsNullOrEmpty(gameDir))
            {
                error = "无法解析游戏所在根目录。";
                return false;
            }

            string rawDllPath = Path.Combine(gameDir, ExpectedUnityDllFileName);
            if (!ValidateUnityPlayerPath(rawDllPath, out canonicalUnityDllPath, out error))
                return false;

            // Step 2: Independent Authenticode verification on PetitPlanet.exe BEFORE any PE / FVI parsing
            bool exeRequiresConfirm;
            string exeErr;
            bool exeAuthOk = VerifyBinaryAuthenticodeOnly(
                canonicalExePath,
                ExpectedExeFileName,
                ExpectedExePublishers,
                userConfirmedUnverified,
                verifier,
                out exeInfo,
                out exeRequiresConfirm,
                out exeErr);

            // Hard reject on EXE immediately — do NOT verify DLL, parse PE, read FVI, scan RVA, or CreateProcessW
            if (!exeAuthOk && !exeRequiresConfirm)
            {
                error = exeErr;
                return false;
            }

            // Step 3: Independent Authenticode verification on UnityPlayer.dll BEFORE any PE / FVI parsing
            bool dllRequiresConfirm;
            string dllErr;
            bool dllAuthOk = VerifyBinaryAuthenticodeOnly(
                canonicalUnityDllPath,
                ExpectedUnityDllFileName,
                ExpectedUnityDllPublishers,
                userConfirmedUnverified,
                verifier,
                out dllInfo,
                out dllRequiresConfirm,
                out dllErr);

            // Hard reject on DLL immediately — even if EXE passed or userConfirmedUnverified == true
            if (!dllAuthOk && !dllRequiresConfirm)
            {
                error = dllErr;
                return false;
            }

            if (files != null)
            {
                files.CaptureIdentity(exeInfo, dllInfo);
                if (approvedIdentity != null && !string.Equals(approvedIdentity, files.Identity, StringComparison.Ordinal))
                {
                    error = "文件或签名状态自上次确认后已变化，请重新开始。";
                    return false;
                }
            }

            // Step 4: If either binary requires per-launch user confirmation, stop BEFORE any PE / FVI parsing
            if (exeRequiresConfirm || dllRequiresConfirm)
            {
                requiresConfirmation = true;
                if (exeRequiresConfirm && dllRequiresConfirm)
                    error = exeErr + "\n" + dllErr;
                else
                    error = exeRequiresConfirm ? exeErr : dllErr;
                if (files != null) error += "\n\n" + files.DisplayIdentity;
                return false;
            }

            // Step 5: ONLY after BOTH binaries pass Authenticode policy, proceed to PE32+ header & auxiliary FileVersionInfo checks
            if (!VerifyBinaryStructureAndMetadata(canonicalExePath, ExpectedExeFileName, contentInspector, exeInfo, out error))
                return false;

            if (!VerifyBinaryStructureAndMetadata(canonicalUnityDllPath, ExpectedUnityDllFileName, contentInspector, dllInfo, out error))
                return false;

            return true;
        }

        private static bool VerifyBinaryAuthenticodeOnly(
            string validatedPath,
            string displayName,
            string[] expectedPublishers,
            bool userConfirmedUnverified,
            IAuthenticodeVerifier verifier,
            out TargetIdentityInfo info,
            out bool requiresConfirmation,
            out string error)
        {
            info = new TargetIdentityInfo();
            info.CanonicalExePath = validatedPath;
            info.TrustClassification = AuthenticodeTrustStatus.VerificationError;
            requiresConfirmation = false;
            error = null;

            // Primary trust check FIRST: Windows Authenticode (WinVerifyTrust with cache-only chain revocation)
            IAuthenticodeVerifier effectiveVerifier = verifier ?? WinTrustAuthenticodeVerifier.Instance;
            int trustHResult;
            int lastErr;
            string signerCn;
            string signerSubject;
            bool trustCallOk = effectiveVerifier.VerifyFile(
                validatedPath,
                out trustHResult,
                out lastErr,
                out signerCn,
                out signerSubject);

            info.TrustStatusCode = trustHResult;
            info.TrustWin32LastError = lastErr;
            info.SignerCommonName = signerCn ?? string.Empty;
            info.SignerSubject = signerSubject ?? string.Empty;

            if (!trustCallOk)
            {
                info.TrustClassification = AuthenticodeTrustStatus.VerificationError;
                error = string.Format("对 {0} 调用系统数字签名校验 (WinVerifyTrust) 失败，已拒绝启动。", displayName);
                DiagLogger.LogError("Identity", error);
                return false;
            }

            bool isHardReject;
            AuthenticodeTrustStatus classification = ClassifyTrustResult(
                trustHResult,
                lastErr,
                signerCn,
                expectedPublishers,
                out isHardReject);
            info.TrustClassification = classification;
            info.IsSigned = classification != AuthenticodeTrustStatus.Unsigned;
            info.IsTrustVerified = classification == AuthenticodeTrustStatus.ValidExpectedPublisher ||
                                   classification == AuthenticodeTrustStatus.ValidOtherPublisher;
            info.IsPublisherVerified = classification == AuthenticodeTrustStatus.ValidExpectedPublisher;

            if (classification == AuthenticodeTrustStatus.ValidExpectedPublisher)
            {
                DiagLogger.LogInfo("Identity", string.Format("{0} Authenticode verified (Publisher={1}).", displayName, NormalizePublisherName(signerCn)));
                return true;
            }

            if (isHardReject || !IsUserConfirmableTrustStatus(classification))
            {
                error = FormatHardRejectedTrustError(displayName, classification, trustHResult, lastErr);
                DiagLogger.LogError("Identity", error, trustHResult);
                return false;
            }

            // User-confirmable classifications ONLY: Unsigned, ValidOtherPublisher, RevocationUnknown
            if (!userConfirmedUnverified)
            {
                requiresConfirmation = true;
                error = FormatConfirmableTrustPrompt(displayName, classification, signerCn, expectedPublishers, trustHResult);
                DiagLogger.LogWarning("Identity", string.Format("{0} requires user confirmation (Status={1}, HR=0x{2:X8}).", displayName, classification, trustHResult));
                return false;
            }

            DiagLogger.LogWarning(
                "Identity",
                string.Format("User confirmed launch despite {0} Authenticode status={1} (HR=0x{2:X8}).", displayName, classification, trustHResult));
            return true;
        }

        private static bool VerifyBinaryStructureAndMetadata(
            string validatedPath,
            string displayName,
            IBinaryContentInspector contentInspector,
            TargetIdentityInfo info,
            out string error)
        {
            IBinaryContentInspector effectiveInspector = contentInspector ?? RealBinaryContentInspector.Instance;

            // Structural check: PE32+ x64 header (executed ONLY after Authenticode policy passes)
            if (!effectiveInspector.VerifyPe64Header(validatedPath, out error))
            {
                DiagLogger.LogWarning("Identity", displayName + " PE32+ x64 validation failed: " + error);
                return false;
            }

            // Auxiliary metadata capture (FileVersionInfo is NEVER sufficient to trust a file,
            // and never hard-rejects an Authenticode-verified official binary)
            effectiveInspector.ReadAuxiliaryFileVersionInfo(validatedPath, info, displayName);
            LogAuxiliaryMetadataMismatchIfAny(displayName, info);
            return true;
        }

        internal sealed class RealBinaryContentInspector : IBinaryContentInspector
        {
            public static readonly RealBinaryContentInspector Instance = new RealBinaryContentInspector();

            private RealBinaryContentInspector()
            {
            }

            public bool VerifyPe64Header(string filePath, out string error)
            {
                return VerifyPe64ExecutableHeader(filePath, out error);
            }

            public void ReadAuxiliaryFileVersionInfo(string filePath, TargetIdentityInfo info, string displayName)
            {
                try
                {
                    FileVersionInfo fvi = FileVersionInfo.GetVersionInfo(filePath);
                    info.ProductVersion = fvi.ProductVersion ?? string.Empty;
                    info.FileVersion = fvi.FileVersion ?? string.Empty;
                    info.ProductName = fvi.ProductName ?? string.Empty;
                    info.CompanyName = fvi.CompanyName ?? string.Empty;
                    info.LegalCopyright = fvi.LegalCopyright ?? string.Empty;
                }
                catch (Exception ex)
                {
                    DiagLogger.LogWarning("Identity", string.Format("{0} FileVersionInfo unavailable (auxiliary): {1}", displayName, ex.Message));
                }
            }
        }

        private static void LogAuxiliaryMetadataMismatchIfAny(string displayName, TargetIdentityInfo info)
        {
            if (string.Equals(displayName, ExpectedUnityDllFileName, StringComparison.OrdinalIgnoreCase))
            {
                if (!string.IsNullOrWhiteSpace(info.ProductName) &&
                    !string.Equals(info.ProductName.Trim(), "Unity", StringComparison.OrdinalIgnoreCase))
                {
                    DiagLogger.LogWarning("Identity", "UnityPlayer.dll auxiliary ProductName differs from 'Unity': " + info.ProductName);
                }
            }
        }

        private static string FormatHardRejectedTrustError(
            string displayName,
            AuthenticodeTrustStatus status,
            int trustHResult,
            int lastWin32Error)
        {
            switch (status)
            {
                case AuthenticodeTrustStatus.InvalidDigest:
                    return trustHResult == NativeMethods.TRUST_E_NOSIGNATURE && lastWin32Error != 0
                        ? string.Format("{0} 数字签名摘要不匹配或文件已被篡改 (HR=0x{1:X8}, LastError=0x{2:X8})，已拒绝启动。", displayName, trustHResult, lastWin32Error)
                        : string.Format("{0} 数字签名摘要不匹配或文件已被篡改 (0x{1:X8})，已拒绝启动。", displayName, trustHResult);
                case AuthenticodeTrustStatus.Revoked:
                    return string.Format("{0} 的签名证书已被确认吊销 (0x{1:X8})，已拒绝启动。", displayName, trustHResult);
                case AuthenticodeTrustStatus.Expired:
                    return string.Format("{0} 的签名证书或时间戳已过期 (0x{1:X8})，已拒绝启动。", displayName, trustHResult);
                case AuthenticodeTrustStatus.UntrustedChain:
                    return string.Format("{0} 的数字签名证书链不受系统信任 (0x{1:X8})，已拒绝启动。", displayName, trustHResult);
                default:
                    return string.Format("{0} 数字签名校验失败 (HR=0x{1:X8}, LastError=0x{2:X8})，已拒绝启动。", displayName, trustHResult, lastWin32Error);
            }
        }

        private static string FormatConfirmableTrustPrompt(
            string displayName,
            AuthenticodeTrustStatus status,
            string signerCn,
            string[] expectedPublishers,
            int trustHResult)
        {
            string expectedDisplay = (expectedPublishers != null && expectedPublishers.Length > 0)
                ? string.Join(" / ", expectedPublishers)
                : ExpectedPublisherCommonName;

            switch (status)
            {
                case AuthenticodeTrustStatus.Unsigned:
                    return string.Format("{0} 未包含数字签名，无法自动验证文件来源。", displayName);
                case AuthenticodeTrustStatus.ValidOtherPublisher:
                    return string.Format(
                        "{0} 已签名，但发布者为“{1}”而非预期发布者（{2}）。",
                        displayName,
                        string.IsNullOrWhiteSpace(signerCn) ? "未知发布者" : NormalizePublisherName(signerCn),
                        expectedDisplay);
                case AuthenticodeTrustStatus.RevocationUnknown:
                    return string.Format(
                        "{0} 无法从本地缓存确认证书吊销状态 (0x{1:X8}，离线环境可能缺少吊销缓存，不代表证书已被吊销)。",
                        displayName,
                        trustHResult);
                default:
                    return string.Format("{0} 的数字签名状态无法自动确认 (0x{1:X8})。", displayName, trustHResult);
            }
        }

        internal sealed class WinTrustAuthenticodeVerifier : IAuthenticodeVerifier
        {
            public static readonly WinTrustAuthenticodeVerifier Instance = new WinTrustAuthenticodeVerifier();

            // Minimal test hooks to verify SetLastError(0) runs before every WinVerifyTrust call (null in production)
            internal static Action OnAfterClearLastErrorBeforeWinVerifyTrustForTest { get; set; }
            internal static Action<int, int> OnAfterWinVerifyTrustForTest { get; set; }

            internal static Action AfterWinTrustStateClosedForTest { get; set; }

            private WinTrustAuthenticodeVerifier()
            {
            }

            public bool VerifyFile(
                string filePath,
                out int trustHResult,
                out int lastWin32Error,
                out string signerCommonName,
                out string signerSubject)
            {
                try
                {
                    using (var file = File.Open(filePath, FileMode.Open, FileAccess.Read, FileShare.Read))
                        return VerifyOpenFile(filePath, file, out trustHResult, out lastWin32Error, out signerCommonName, out signerSubject);
                }
                catch (Exception ex)
                {
                    trustHResult = NativeMethods.TRUST_E_FAIL;
                    lastWin32Error = 0;
                    signerCommonName = signerSubject = string.Empty;
                    DiagLogger.LogException("Identity", "Open signature target", ex);
                    return false;
                }
            }

            internal static bool VerifyOpenFile(string filePath, FileStream file, out int trustHResult,
                out int lastWin32Error, out string signerCommonName, out string signerSubject)
            {
                trustHResult = 0;
                lastWin32Error = 0;
                signerCommonName = string.Empty;
                signerSubject = string.Empty;

                IntPtr filePathPtr = IntPtr.Zero;
                IntPtr fileInfoPtr = IntPtr.Zero;
                var wvtData = new NativeMethods.WINTRUST_DATA();
                bool needCloseState = false;
                Microsoft.Win32.SafeHandles.SafeFileHandle safeHandle = null;
                bool addedRef = false;

                try
                {
                    if (file == null) return false;
                    safeHandle = file.SafeFileHandle;
                    if (safeHandle == null || safeHandle.IsClosed || safeHandle.IsInvalid) return false;
                    safeHandle.DangerousAddRef(ref addedRef);
                    filePathPtr = Marshal.StringToCoTaskMemUni(filePath);
                    int fileInfoSize = Marshal.SizeOf(typeof(NativeMethods.WINTRUST_FILE_INFO));
                    fileInfoPtr = Marshal.AllocCoTaskMem(fileInfoSize);

                    var fileInfo = new NativeMethods.WINTRUST_FILE_INFO();
                    fileInfo.cbStruct = (uint)fileInfoSize;
                    fileInfo.pcwszFilePath = filePathPtr;
                    fileInfo.hFile = safeHandle.DangerousGetHandle();
                    fileInfo.pgKnownSubject = IntPtr.Zero;
                    Marshal.StructureToPtr(fileInfo, fileInfoPtr, false);

                    wvtData.cbStruct = (uint)Marshal.SizeOf(typeof(NativeMethods.WINTRUST_DATA));
                    wvtData.pPolicyCallbackData = IntPtr.Zero;
                    wvtData.pSIPClientData = IntPtr.Zero;
                    wvtData.dwUIChoice = NativeMethods.WTD_UI_NONE;
                    wvtData.fdwRevocationChecks = NativeMethods.WTD_REVOKE_WHOLECHAIN;
                    wvtData.dwUnionChoice = NativeMethods.WTD_CHOICE_FILE;
                    wvtData.pFile = fileInfoPtr;
                    wvtData.dwStateAction = NativeMethods.WTD_STATEACTION_VERIFY;
                    wvtData.hWVTStateData = IntPtr.Zero;
                    wvtData.pwszURLReference = IntPtr.Zero;
                    // Local cache-only chain revocation check (official WTD_CACHE_ONLY_URL_RETRIEVAL = 0x00001000)
                    wvtData.dwProvFlags = NativeMethods.WTD_REVOCATION_CHECK_CHAIN_EXCLUDE_ROOT |
                                          NativeMethods.WTD_CACHE_ONLY_URL_RETRIEVAL;
                    wvtData.dwUIContext = NativeMethods.WTD_UICONTEXT_EXECUTE;
                    wvtData.pSignatureSettings = IntPtr.Zero;

                    // Clear Win32 thread LastError immediately before WinVerifyTrust so residual errors
                    // from prior Win32 API calls cannot leak into Marshal.GetLastWin32Error().
                    NativeMethods.SetLastError(0);
                    Action beforeWvtHook = OnAfterClearLastErrorBeforeWinVerifyTrustForTest;
                    if (beforeWvtHook != null)
                        beforeWvtHook();

                    needCloseState = true;
                    trustHResult = NativeMethods.WinVerifyTrust(
                        NativeMethods.INVALID_HANDLE_VALUE,
                        NativeMethods.WINTRUST_ACTION_GENERIC_VERIFY_V2,
                        ref wvtData);
                    lastWin32Error = Marshal.GetLastWin32Error();

                    Action<int, int> afterWvtHook = OnAfterWinVerifyTrustForTest;
                    if (afterWvtHook != null)
                        afterWvtHook(trustHResult, lastWin32Error);

                    if (trustHResult == 0 ||
                        trustHResult == NativeMethods.CERT_E_REVOCATION_FAILURE ||
                        trustHResult == NativeMethods.CRYPT_E_REVOCATION_OFFLINE ||
                        trustHResult == NativeMethods.CRYPT_E_NO_REVOCATION_CHECK)
                    {
                        TryReadSignerInfo(filePath, out signerCommonName, out signerSubject);
                    }

                    return true;
                }
                catch (Exception ex)
                {
                    DiagLogger.LogException("Identity", "WinVerifyTrust", ex);
                    return false;
                }
                finally
                {
                    if (needCloseState && wvtData.hWVTStateData != IntPtr.Zero)
                    {
                        try
                        {
                            wvtData.dwStateAction = NativeMethods.WTD_STATEACTION_CLOSE;
                            NativeMethods.SetLastError(0);
                            NativeMethods.WinVerifyTrust(
                                NativeMethods.INVALID_HANDLE_VALUE,
                                NativeMethods.WINTRUST_ACTION_GENERIC_VERIFY_V2,
                                ref wvtData);
                            Action closed = AfterWinTrustStateClosedForTest;
                            if (closed != null) closed();
                        }
                        catch
                        {
                            // Best-effort WinTrust state handle cleanup
                        }
                    }

                    if (fileInfoPtr != IntPtr.Zero)
                        Marshal.FreeCoTaskMem(fileInfoPtr);
                    if (filePathPtr != IntPtr.Zero)
                        Marshal.FreeCoTaskMem(filePathPtr);
                    if (addedRef) safeHandle.DangerousRelease();
                }
            }

            private static void TryReadSignerInfo(string filePath, out string commonName, out string subject)
            {
                commonName = string.Empty;
                subject = string.Empty;
                try
                {
                    using (X509Certificate baseCert = X509Certificate.CreateFromSignedFile(filePath))
                    using (var cert2 = new X509Certificate2(baseCert))
                    {
                        commonName = cert2.GetNameInfo(X509NameType.SimpleName, false) ?? string.Empty;
                        subject = cert2.Subject ?? string.Empty;
                    }
                }
                catch
                {
                    commonName = string.Empty;
                    subject = string.Empty;
                }
            }
        }

        private static bool VerifyPe64ExecutableHeader(string exePath, out string error)
        {
            error = null;
            try
            {
                using (var fs = new FileStream(exePath, FileMode.Open, FileAccess.Read, FileShare.Read))
                {
                    return VerifyPe64Header(fs, out error);
                }
            }
            catch (Exception ex)
            {
                error = "校验目标 PE 文件头失败：" + ex.Message;
                return false;
            }
        }

        internal static bool VerifyPe64Header(Stream fs, out string error)
        {
            error = null;
            fs.Position = 0;
            if (fs.Length < 0x100)
            {
                error = "目标 PE 文件长度不足，非有效 PE 文件。";
                return false;
            }

            byte[] dosBuf = new byte[0x40];
            if (ReadExact(fs, dosBuf, 0, 0x40) != 0x40 || dosBuf[0] != 'M' || dosBuf[1] != 'Z')
            {
                error = "目标文件缺少有效的 DOS MZ 文件头。";
                return false;
            }

            int peOff = BitConverter.ToInt32(dosBuf, 0x3C);
            if (peOff < 0x40 || (long)peOff + 26L > fs.Length)
            {
                error = "目标 PE 文件头偏移无效。";
                return false;
            }

            fs.Seek(peOff, SeekOrigin.Begin);
            byte[] peBuf = new byte[26];
            if (ReadExact(fs, peBuf, 0, 26) != 26 ||
                peBuf[0] != 'P' || peBuf[1] != 'E' || peBuf[2] != 0 || peBuf[3] != 0)
            {
                error = "目标文件缺少有效的 PE\\0\\0 签名。";
                return false;
            }

            ushort machine = BitConverter.ToUInt16(peBuf, 4);
            if (machine != 0x8664)
            {
                error = "目标文件非 64 位 AMD64 PE 模块。";
                return false;
            }

            ushort numSections = BitConverter.ToUInt16(peBuf, 6);
            ushort optHeaderSize = BitConverter.ToUInt16(peBuf, 20);
            if (numSections == 0 || numSections > MaxPeSections || optHeaderSize < 0x70)
            {
                error = "目标 PE 区段或可选头结构异常。";
                return false;
            }

            long secTableEnd = (long)peOff + 24L + (long)optHeaderSize + (long)numSections * 40L;
            if (secTableEnd > fs.Length)
            {
                error = "目标 PE 区段表超出文件范围。";
                return false;
            }

            ushort optMagic = BitConverter.ToUInt16(peBuf, 24);
            if (optMagic != 0x020B)
            {
                error = "目标文件非 PE32+ (64位) 模块。";
                return false;
            }

            return true;
        }

        internal static int ReadExact(Stream stream, byte[] buffer, int offset, int count)
        {
            int total = 0;
            while (total < count)
            {
                int read = stream.Read(buffer, offset + total, count - total);
                if (read <= 0)
                    break;
                total += read;
            }
            return total;
        }

        internal static string NormalizeUnityVersionToken(string rawVersion)
        {
            if (string.IsNullOrWhiteSpace(rawVersion))
                return string.Empty;

            string trimmed = rawVersion.Trim();
            int stopIdx = trimmed.IndexOfAny(new char[] { ' ', '\t', '(' });
            if (stopIdx > 0)
                return trimmed.Substring(0, stopIdx).Trim();
            return trimmed;
        }

        public static bool IsVerifiedUnityVersion(string unityVersion)
        {
            string token = NormalizeUnityVersionToken(unityVersion);
            if (string.IsNullOrEmpty(token))
                return false;

            for (int i = 0; i < VerifiedUnityVersions.Length; i++)
            {
                if (string.Equals(token, VerifiedUnityVersions[i], StringComparison.OrdinalIgnoreCase))
                    return true;
            }
            return false;
        }

        /// <summary>
        /// Parses UnityPlayer.dll on disk and returns the RVA of Unity's internal targetFrameRate int32.
        /// Preserves the 4-argument signature for backwards compatibility.
        /// </summary>
        public static bool ResolveFpsRva(string unityPlayerDllPath, out uint fpsRva, out string unityVersion, out string error)
        {
            uint imageSize;
            bool isVerifiedVersion;
            return ResolveFpsRva(unityPlayerDllPath, out fpsRva, out imageSize, out unityVersion, out isVerifiedVersion, out error);
        }

        /// <summary>
        /// Parses UnityPlayer.dll on disk (5-argument compatibility overload).
        /// </summary>
        public static bool ResolveFpsRva(
            string unityPlayerDllPath,
            out uint fpsRva,
            out string unityVersion,
            out bool isVerifiedVersion,
            out string error)
        {
            uint imageSize;
            return ResolveFpsRva(unityPlayerDllPath, out fpsRva, out imageSize, out unityVersion, out isVerifiedVersion, out error);
        }

        /// <summary>
        /// Parses UnityPlayer.dll on disk for the UI preview,
        /// returns both targetFrameRate RVA and PE OptionalHeader.SizeOfImage for runtime cross-checking.
        /// FileVersionInfo is treated as auxiliary metadata only (never used to establish trust or hard-kill signed binaries).
        /// </summary>
        public static bool ResolveFpsRva(
            string unityPlayerDllPath,
            out uint fpsRva,
            out uint imageSize,
            out string unityVersion,
            out bool isVerifiedVersion,
            out string error)
        {
            fpsRva = 0;
            imageSize = 0;
            unityVersion = string.Empty;
            isVerifiedVersion = false;
            error = null;

            if (string.IsNullOrWhiteSpace(unityPlayerDllPath))
            {
                error = "未提供 UnityPlayer.dll 路径。";
                return false;
            }

            string normalizedPath;
            try
            {
                normalizedPath = Path.GetFullPath(unityPlayerDllPath.Trim());
                if (!File.Exists(normalizedPath))
                {
                    error = "未找到 UnityPlayer.dll，请确认所选路径位于游戏根目录。";
                    return false;
                }

            }
            catch (Exception ex)
            {
                error = "检查 UnityPlayer.dll 路径失败：" + ex.Message;
                return false;
            }

            try
            {
                FileVersionInfo fvi = FileVersionInfo.GetVersionInfo(normalizedPath);
                unityVersion = string.IsNullOrEmpty(fvi.ProductVersion) ? fvi.FileVersion : fvi.ProductVersion;
                if (string.IsNullOrEmpty(unityVersion))
                    unityVersion = "未知版本";

                // Auxiliary metadata warning only — trust is determined by PE + Authenticode, never FileVersionInfo alone
                if (!string.IsNullOrWhiteSpace(fvi.ProductName) &&
                    !string.Equals(fvi.ProductName.Trim(), "Unity", StringComparison.OrdinalIgnoreCase))
                {
                    DiagLogger.LogWarning("PE", "UnityPlayer.dll auxiliary ProductName mismatch: " + fvi.ProductName);
                }

                if (!string.IsNullOrWhiteSpace(fvi.InternalName) &&
                    !string.Equals(fvi.InternalName.Trim(), "UnityPlayer", StringComparison.OrdinalIgnoreCase))
                {
                    DiagLogger.LogWarning("PE", "UnityPlayer.dll auxiliary InternalName mismatch: " + fvi.InternalName);
                }
            }
            catch (IOException)
            {
                unityVersion = "未知版本";
            }
            catch (UnauthorizedAccessException)
            {
                unityVersion = "未知版本";
            }
            catch (Win32Exception)
            {
                unityVersion = "未知版本";
            }

            isVerifiedVersion = IsVerifiedUnityVersion(unityVersion);

            try
            {
                using (var fs = new FileStream(normalizedPath, FileMode.Open, FileAccess.Read, FileShare.Read, 65536))
                {
                    uint instruction;
                    bool peOk = ResolveFpsRvaFromStream(fs, out fpsRva, out imageSize, out instruction, out error);
                    DiagLogger.LogUnityInspection(unityVersion, isVerifiedVersion, peOk, fpsRva, error);
                    return peOk;
                }
            }
            catch (UnauthorizedAccessException)
            {
                error = "无权限读取 UnityPlayer.dll。" + PermissionHint(5);
                DiagLogger.LogUnityInspection(unityVersion, isVerifiedVersion, false, 0, error);
                return false;
            }
            catch (IOException ex)
            {
                error = "读取 UnityPlayer.dll 失败：" + ex.Message;
                DiagLogger.LogUnityInspection(unityVersion, isVerifiedVersion, false, 0, error);
                return false;
            }
            catch (Exception ex)
            {
                error = "读取 UnityPlayer.dll 发生异常：" + ex.Message;
                DiagLogger.LogUnityInspection(unityVersion, isVerifiedVersion, false, 0, error);
                return false;
            }
        }

        /// <summary>
        /// Pure in-memory PE parser and signature validator for UnityPlayer.dll.
        /// All safety checks are mandatory; any failure resets output values to 0 and returns false without throwing.
        /// </summary>
        public static bool ResolveFpsRvaFromBytes(byte[] data, out uint fpsRva, out uint imageSize, out string error)
        {
            uint instruction;
            return ResolveFpsRvaFromBytes(data, out fpsRva, out imageSize, out instruction, out error);
        }

        internal static bool ResolveFpsRvaFromBytes(byte[] data, out uint fpsRva, out uint imageSize,
            out uint instruction, out string error)
        {
            if (data == null || data.Length < 0x100)
            {
                instruction = 0;
                fpsRva = 0;
                imageSize = 0;
                error = "UnityPlayer.dll 文件异常或长度不足。";
                return false;
            }
            using (var ms = new MemoryStream(data, writable: false))
                return ResolveFpsRvaFromStream(ms, out fpsRva, out imageSize, out instruction, out error);
        }

        internal static bool ResolveFpsRvaFromStream(Stream stream, out uint fpsRva, out uint imageSize,
            out uint instruction, out string error)
        {
            instruction = 0;
            fpsRva = 0;
            imageSize = 0;
            error = null;

            if (stream == null || !stream.CanSeek || !stream.CanRead)
            {
                error = "UnityPlayer.dll 文件异常或长度不足。";
                return false;
            }

            long fileLength = stream.Length;
            if (fileLength < 0x100)
            {
                error = "UnityPlayer.dll 文件异常或长度不足。";
                return false;
            }

            byte[] dos = new byte[0x40];
            stream.Position = 0;
            if (ReadExact(stream, dos, 0, dos.Length) != dos.Length)
            {
                error = "UnityPlayer.dll 文件异常或长度不足。";
                return false;
            }

            // DOS header 'MZ' signature and e_lfanew
            if (dos[0] != 'M' || dos[1] != 'Z')
            {
                error = "无效的 PE 文件（缺少 MZ 文件头）。";
                return false;
            }

            int peOff = BitConverter.ToInt32(dos, 0x3C);
            if (peOff < 0x40 || (long)peOff + 24L > fileLength)
            {
                error = "无效的 PE 文件头。";
                return false;
            }

            byte[] coff = new byte[24];
            stream.Position = peOff;
            if (ReadExact(stream, coff, 0, coff.Length) != coff.Length ||
                coff[0] != 'P' || coff[1] != 'E' || coff[2] != 0 || coff[3] != 0)
            {
                error = "无效的 PE 文件头。";
                return false;
            }

            ushort machine = BitConverter.ToUInt16(coff, 4);
            if (machine != 0x8664)
            {
                error = string.Format("不支持的 PE 架构 (Machine=0x{0:X4})，仅支持 64 位 AMD64。", machine);
                return false;
            }

            ushort numSections = BitConverter.ToUInt16(coff, 6);
            ushort optHeaderSize = BitConverter.ToUInt16(coff, 20);
            if (numSections == 0 || numSections > MaxPeSections)
            {
                error = string.Format("PE 区段数量异常 ({0})，已拒绝解析。", numSections);
                return false;
            }

            long optHeaderOff = (long)peOff + 24L;
            long secTableOff = optHeaderOff + (long)optHeaderSize;
            long secTableEnd = secTableOff + (long)numSections * 40L;
            if (optHeaderSize < 0x70 || secTableEnd > fileLength)
            {
                error = "PE 可选头或区段表超出文件范围。";
                return false;
            }

            byte[] headerRest = new byte[checked((int)(secTableEnd - optHeaderOff))];
            stream.Position = optHeaderOff;
            if (ReadExact(stream, headerRest, 0, headerRest.Length) != headerRest.Length)
            {
                error = "PE 可选头或区段表超出文件范围。";
                return false;
            }

            ushort optMagic = BitConverter.ToUInt16(headerRest, 0);
            if (optMagic != 0x020B)
            {
                error = string.Format("不支持的 PE 可选头格式 (Magic=0x{0:X4})，仅支持 PE32+ (64位)。", optMagic);
                return false;
            }

            // OptionalHeader.SizeOfImage (0x38) and SizeOfHeaders (0x3C)
            uint parsedImageSize = BitConverter.ToUInt32(headerRest, 0x38);
            if (parsedImageSize < 0x1000)
            {
                error = "PE 映像大小 (SizeOfImage) 无效。";
                return false;
            }

            uint sizeOfHeaders = BitConverter.ToUInt32(headerRest, 0x3C);
            if (sizeOfHeaders != 0 && (sizeOfHeaders > parsedImageSize || (long)sizeOfHeaders < secTableEnd))
            {
                error = "PE 头部大小 (SizeOfHeaders) 无效。";
                return false;
            }

            bool hasText = false;
            bool hasData = false;
            uint textVa = 0, textVSize = 0, textRaw = 0, textRawSize = 0;
            uint dataVa = 0, dataVSize = 0, dataRaw = 0, dataRawSize = 0;

            for (int i = 0; i < numSections; i++)
            {
                int off = optHeaderSize + i * 40;
                string name = Encoding.ASCII.GetString(headerRest, off, 8).TrimEnd('\0');
                uint vsize = BitConverter.ToUInt32(headerRest, off + 8);
                uint vaddr = BitConverter.ToUInt32(headerRest, off + 12);
                uint rsize = BitConverter.ToUInt32(headerRest, off + 16);
                uint raddr = BitConverter.ToUInt32(headerRest, off + 20);

                if (name == ".text")
                {
                    if (hasText)
                    {
                        error = "PE 文件包含重复的 .text 区段，已拒绝解析。";
                        return false;
                    }
                    hasText = true;
                    textVa = vaddr;
                    textVSize = vsize;
                    textRaw = raddr;
                    textRawSize = rsize;
                }
                else if (name == ".data")
                {
                    if (hasData)
                    {
                        error = "PE 文件包含重复的 .data 区段，已拒绝解析。";
                        return false;
                    }
                    hasData = true;
                    dataVa = vaddr;
                    dataVSize = vsize;
                    dataRaw = raddr;
                    dataRawSize = rsize;
                }
            }

            if (!hasText ||
                textVa < 0x1000 ||
                textVSize < (uint)PrimaryPattern.Length ||
                (long)textRaw < secTableEnd ||
                textRawSize < (uint)PrimaryPattern.Length ||
                (ulong)textRaw + textRawSize > (ulong)fileLength ||
                (ulong)textVa + textVSize > (ulong)parsedImageSize ||
                textRawSize > int.MaxValue)
            {
                error = "未能解析 UnityPlayer.dll 的有效 .text 区段。";
                return false;
            }

            int scanLength = (int)Math.Min((ulong)textRawSize, (ulong)textVSize);
            if (scanLength < PrimaryPattern.Length)
            {
                error = "UnityPlayer.dll 的 .text 有效扫描长度不足。";
                return false;
            }

            if (!hasData ||
                dataVa < 0x1000 ||
                dataVSize < 4 ||
                (long)dataRaw < secTableEnd ||
                dataRawSize < 4 ||
                (ulong)dataRaw + dataRawSize > (ulong)fileLength ||
                (ulong)dataVa + dataVSize > (ulong)parsedImageSize)
            {
                error = "未能解析 UnityPlayer.dll 的有效 .data 区段，已拒绝写入。";
                return false;
            }

            if (!((ulong)textVa + textVSize <= (ulong)dataVa || (ulong)dataVa + dataVSize <= (ulong)textVa) ||
                !((ulong)textRaw + textRawSize <= (ulong)dataRaw || (ulong)dataRaw + dataRawSize <= (ulong)textRaw))
            {
                error = "PE .text 与 .data 区段存在重叠，已拒绝解析。";
                return false;
            }

            // Stream-scan .text with a 64 KB sliding window to avoid allocating a full-DLL LOH buffer.
            int matchCount;
            int disp;
            long matchIdx = FindUniquePatternInStream(stream, textRaw, scanLength, PrimaryPattern, out matchCount, out disp);
            if (matchCount > 1)
            {
                error = "匹配到多处帧率特征码（签名不唯一），为避免误写内存已拒绝定位。";
                return false;
            }

            if (matchCount == 0 || matchIdx < 0)
            {
                error = "未匹配到帧率特征码（游戏可能已更新引擎版本，请查看仓库更新）。";
                return false;
            }

            // Ensure displacement read is strictly inside .text scan bounds
            if (matchIdx + 6L > (long)textRaw + (long)scanLength)
            {
                error = "特征码指令偏移越界，已拒绝定位。";
                return false;
            }

            // Compute RIP-relative target address from `mov eax, [rip + disp32]` (6-byte instruction)
            ulong matchRvaU = (ulong)textVa + (ulong)(matchIdx - (long)textRaw);
            long candidateRvaSigned = (long)matchRvaU + 6L + (long)disp;
            if (candidateRvaSigned <= 0 || candidateRvaSigned > (long)parsedImageSize - 4L)
            {
                error = "解析出的帧率变量 RVA 越界，已拒绝定位。";
                return false;
            }

            uint candidateRva = (uint)candidateRvaSigned;

            // Mandatory check 1: target 4-byte int32 must lie strictly within .data virtual range
            if (candidateRva < dataVa || (ulong)(candidateRva - dataVa) + 4UL > dataVSize)
            {
                error = string.Format("解析出的地址 0x{0:X} 不在 .data 区段范围内，已拒绝写入。", candidateRva);
                return false;
            }

            // Mandatory check 2: target 4-byte int32 must lie strictly within .data raw file range (not uninitialized BSS)
            ulong offsetInData = (ulong)(candidateRva - dataVa);
            if (offsetInData + 4UL > dataRawSize)
            {
                error = string.Format("解析出的地址 0x{0:X} 超出 .data 原始文件范围，无法校验初始值，已拒绝写入。", candidateRva);
                return false;
            }

            ulong fileOffset = (ulong)dataRaw + offsetInData;
            if (fileOffset + 4UL > (ulong)fileLength || fileOffset > (ulong)(int.MaxValue - 4))
            {
                error = string.Format("解析出的地址 0x{0:X} 对应的文件偏移越界，已拒绝写入。", candidateRva);
                return false;
            }

            // Mandatory check 3: initial value in .data must strictly equal Unity's default (-1)
            byte[] initBytes = new byte[4];
            stream.Position = (long)fileOffset;
            if (ReadExact(stream, initBytes, 0, 4) != 4)
            {
                error = string.Format("解析出的地址 0x{0:X} 对应的文件偏移越界，已拒绝写入。", candidateRva);
                return false;
            }
            int initVal = BitConverter.ToInt32(initBytes, 0);
            if (initVal != ExpectedInitialTargetFrameRate)
            {
                error = string.Format("定位到地址 0x{0:X}，但初始值为 {1}（预期 -1），已中止写入以确保安全。", candidateRva, initVal);
                return false;
            }

            instruction = (uint)matchRvaU;
            fpsRva = candidateRva;
            imageSize = parsedImageSize;
            return true;
        }

        private static long FindUniquePatternInStream(Stream stream, long startOffset, int length, int[] pattern, out int matchCount, out int displacement)
        {
            matchCount = 0;
            displacement = 0;
            if (stream == null || pattern == null || pattern.Length < 6 || startOffset < 0 || length < pattern.Length)
                return -1;

            int patLen = pattern.Length;
            int overlap = patLen - 1;
            int bufSize = Math.Min(65536, Math.Max(4096, length));
            byte[] buffer = new byte[bufSize];
            int firstExpected = pattern[0];
            long firstMatch = -1;
            long remaining = length;
            long windowBase = startOffset;
            int carry = 0;
            stream.Position = startOffset;

            while (remaining > 0)
            {
                int toRead = (int)Math.Min(bufSize - carry, remaining);
                int read = ReadExact(stream, buffer, carry, toRead);
                if (read <= 0) break;
                remaining -= read;
                int valid = carry + read;
                int limit = valid - patLen;
                for (int i = 0; i <= limit; i++)
                {
                    if (firstExpected != -1)
                    {
                        i = Array.IndexOf(buffer, (byte)firstExpected, i, limit - i + 1);
                        if (i < 0) break;
                    }
                    bool matched = true;
                    for (int j = 1; j < patLen; j++)
                    {
                        int expected = pattern[j];
                        if (expected != -1 && buffer[i + j] != (byte)expected)
                        {
                            matched = false;
                            break;
                        }
                    }
                    if (matched)
                    {
                        matchCount++;
                        if (matchCount == 1)
                        {
                            firstMatch = windowBase + i;
                            displacement = BitConverter.ToInt32(buffer, i + 2);
                        }
                        else
                        {
                            return -1;
                        }
                    }
                }
                if (remaining == 0) break;
                if (valid >= overlap)
                {
                    Buffer.BlockCopy(buffer, valid - overlap, buffer, 0, overlap);
                    windowBase += valid - overlap;
                    carry = overlap;
                }
                else
                {
                    carry = valid;
                }
            }
            return matchCount == 1 ? firstMatch : -1;
        }

        /// <summary>
        /// Scans [start, start + length) for pattern and counts matches (up to 2).
        /// Returns the first match index only when matchCount == 1; otherwise returns -1.
        /// </summary>
        internal static int FindUniquePattern(byte[] data, int start, int length, int[] pattern, out int matchCount)
        {
            matchCount = 0;

            if (data == null || pattern == null || pattern.Length == 0 ||
                start < 0 || length < pattern.Length || (long)start + length > data.Length)
            {
                return -1;
            }

            int end = start + length - pattern.Length;
            int firstExpected = pattern[0];
            int firstMatch = -1;

            for (int i = start; i <= end; i++)
            {
                if (firstExpected != -1 && data[i] != (byte)firstExpected)
                    continue;

                bool matched = true;
                for (int j = 1; j < pattern.Length; j++)
                {
                    int expected = pattern[j];
                    if (expected != -1 && data[i + j] != (byte)expected)
                    {
                        matched = false;
                        break;
                    }
                }

                if (matched)
                {
                    matchCount++;
                    if (matchCount == 1)
                    {
                        firstMatch = i;
                    }
                    else
                    {
                        // Duplicate match found; no need to scan further
                        return -1;
                    }
                }
            }

            return matchCount == 1 ? firstMatch : -1;
        }

        /// <summary>
        /// Computes and bounds-checks the runtime virtual address of the 4-byte targetFrameRate integer.
        /// </summary>
        public static bool TryComputeTargetAddress(long moduleBase, uint moduleSize, uint fpsRva, out IntPtr targetAddr)
        {
            targetAddr = IntPtr.Zero;

            if (moduleBase <= 0 || moduleSize < 4 || fpsRva == 0)
                return false;

            if ((ulong)fpsRva + 4UL > moduleSize)
                return false;

            try
            {
                long addr = checked(moduleBase + (long)fpsRva);
                if (addr <= 0)
                    return false;

                // Ensure the end of the 4-byte write does not overflow signed 64-bit address space
                long endAddr = checked(addr + 4L);
                if (endAddr <= addr)
                    return false;

                targetAddr = new IntPtr(addr);
                return true;
            }
            catch (OverflowException)
            {
                return false;
            }
        }

        /// <summary>
        /// Quotes a single Windows command-line argument according to CommandLineToArgvW rules.
        /// </summary>
        public static string QuoteCommandLineArgument(string arg)
        {
            if (arg == null)
                arg = string.Empty;

            if (arg.Length == 0)
                return "\"\"";

            bool needsQuotes = false;
            for (int i = 0; i < arg.Length; i++)
            {
                char c = arg[i];
                if (c == ' ' || c == '\t' || c == '\n' || c == '\v' || c == '"')
                {
                    needsQuotes = true;
                    break;
                }
            }

            if (!needsQuotes)
                return arg;

            var sb = new StringBuilder(arg.Length + 8);
            sb.Append('"');
            int backslashes = 0;

            for (int i = 0; i < arg.Length; i++)
            {
                char c = arg[i];
                if (c == '\\')
                {
                    backslashes++;
                }
                else if (c == '"')
                {
                    sb.Append('\\', backslashes * 2 + 1);
                    sb.Append('"');
                    backslashes = 0;
                }
                else
                {
                    if (backslashes > 0)
                    {
                        sb.Append('\\', backslashes);
                        backslashes = 0;
                    }
                    sb.Append(c);
                }
            }

            if (backslashes > 0)
                sb.Append('\\', backslashes * 2);

            sb.Append('"');
            return sb.ToString();
        }

        /// <summary>
        /// Builds a safe Win32 CreateProcessW command line from an executable path and user launch arguments.
        /// Rejects CR/LF/NUL injection and unmatched double quotes while preserving valid multi-argument syntax.
        /// </summary>
        public static bool TryBuildCommandLine(string exePath, string launchArgs, out string commandLine, out string error)
        {
            commandLine = null;
            error = null;

            if (string.IsNullOrWhiteSpace(exePath) ||
                exePath.IndexOf('\r') >= 0 ||
                exePath.IndexOf('\n') >= 0 ||
                exePath.IndexOf('\0') >= 0)
            {
                error = "可执行文件路径无效或包含非法控制字符。";
                return false;
            }

            if (!string.IsNullOrEmpty(launchArgs) &&
                (launchArgs.IndexOf('\r') >= 0 || launchArgs.IndexOf('\n') >= 0 || launchArgs.IndexOf('\0') >= 0))
            {
                error = "启动参数包含非法的换行、回车或空字符，已拒绝启动。";
                return false;
            }

            var parsedArgs = new List<string>();
            if (!string.IsNullOrWhiteSpace(launchArgs))
            {
                int i = 0;
                int len = launchArgs.Length;
                while (i < len)
                {
                    while (i < len && (launchArgs[i] == ' ' || launchArgs[i] == '\t'))
                        i++;

                    if (i >= len)
                        break;

                    var argSb = new StringBuilder();
                    bool inQuotes = false;

                    while (i < len)
                    {
                        char c = launchArgs[i];
                        if (!inQuotes && (c == ' ' || c == '\t'))
                            break;

                        if (c == '\\')
                        {
                            int bsCount = 0;
                            while (i + bsCount < len && launchArgs[i + bsCount] == '\\')
                                bsCount++;

                            if (i + bsCount < len && launchArgs[i + bsCount] == '"')
                            {
                                argSb.Append('\\', bsCount / 2);
                                if ((bsCount % 2) == 0)
                                {
                                    i += bsCount;
                                    // Handle the delimiter quote in the next block below
                                }
                                else
                                {
                                    argSb.Append('"');
                                    i += bsCount + 1;
                                    continue;
                                }
                            }
                            else
                            {
                                argSb.Append('\\', bsCount);
                                i += bsCount;
                                continue;
                            }
                        }

                        if (launchArgs[i] == '"')
                        {
                            if (!inQuotes)
                            {
                                inQuotes = true;
                                i++;
                            }
                            else if (i + 1 < len && launchArgs[i + 1] == '"')
                            {
                                argSb.Append('"');
                                i += 2;
                            }
                            else
                            {
                                inQuotes = false;
                                i++;
                            }
                        }
                        else
                        {
                            argSb.Append(launchArgs[i]);
                            i++;
                        }
                    }

                    if (inQuotes)
                    {
                        error = "启动参数中存在未闭合的双引号，请检查后重试。";
                        return false;
                    }

                    parsedArgs.Add(argSb.ToString());
                }
            }

            var cmdSb = new StringBuilder();
            cmdSb.Append(QuoteCommandLineArgument(exePath.Trim()));
            for (int j = 0; j < parsedArgs.Count; j++)
            {
                cmdSb.Append(' ');
                cmdSb.Append(QuoteCommandLineArgument(parsedArgs[j]));
            }

            if (cmdSb.Length >= MaxCommandLineLength)
            {
                error = string.Format("启动命令行总长度超出 Windows 上限 ({0} 字符)。", MaxCommandLineLength);
                return false;
            }

            commandLine = cmdSb.ToString();
            return true;
        }

        /// <summary>
        /// Maps raw WaitForSingleObject return values strictly to Running, Exited, or CheckFailed.
        /// WAIT_FAILED is NEVER interpreted as Exited.
        /// </summary>
        public static ProcessCheckStatus InterpretWaitResult(uint waitResult, int win32Error, out int failureWin32Error)
        {
            failureWin32Error = 0;

            if (waitResult == NativeMethods.WAIT_OBJECT_0)
                return ProcessCheckStatus.Exited;

            if (waitResult == NativeMethods.WAIT_TIMEOUT)
                return ProcessCheckStatus.Running;

            failureWin32Error = win32Error;
            return ProcessCheckStatus.CheckFailed;
        }

        internal static string PermissionHint(int code)
        {
            if (code != 5 && code != 740) return string.Empty;
            return (code == 740 ? "操作需要提升权限。" : "访问被拒，可能受权限或系统保护限制。")
                + "请停止并核对来源和权限，仅在确认可信且确有需要时手动选择以管理员身份运行。";
        }

        private static string FormatProcessCheckError(int win32Error)
        {
            if (win32Error != 0)
                return string.Format("进程状态检查失败 (WAIT_FAILED, Win32 Error {0})，无法确认游戏状态，已停止内存读写。", win32Error) + PermissionHint(win32Error);
            return "进程状态检查失败 (WAIT_FAILED)，无法确认游戏状态，已停止内存读写。";
        }

        private void CloseTrackedProcessHandleLocked()
        {
            _retrySession = null;
            if (_trackedProcessHandle != IntPtr.Zero)
            {
                IntPtr h = _trackedProcessHandle;
                _trackedProcessHandle = IntPtr.Zero;
                _backend.CloseProcessHandle(h);
            }
        }

        public bool CheckTrackedProcessExited()
        {
            ProcessCheckStatus status = ProcessCheckStatus.CheckFailed;
            int checkErr = 0;
            uint pid;
            DateTime? startTimeUtc;
            long trackedEpoch;

            lock (_stateLock)
            {
                if (_isDisposed)
                    return true;

                if (_currentSession != null && _currentSession.WorkerThread != null && _currentSession.WorkerThread.IsAlive)
                    return false;

                if (_danglingWorker != null && _danglingWorker.IsAlive)
                    return false;

                if (_state != EngineState.MonitoringError || (_lastTrackedPid == 0 && _trackedProcessHandle == IntPtr.Zero))
                    return true;

                pid = _lastTrackedPid;
                startTimeUtc = _lastTrackedStartTimeUtc;
                trackedEpoch = _nextSessionId;
                if (_trackedProcessHandle != IntPtr.Zero)
                {
                    // Production uses WaitForSingleObject(handle, 0). All detach/close paths take this lock.
                    status = _backend.CheckProcessStatus(_trackedProcessHandle, out checkErr);
                    if (status == ProcessCheckStatus.Running || checkErr == NativeMethods.ERROR_ACCESS_DENIED) return false;
                }
                else return false; // No original wait object: the session cannot be confirmed exited.
            }

            // PID + creation time may corroborate a failed wait, but cannot authorize an exit event.
            if (status != ProcessCheckStatus.Exited)
            {
                if (!startTimeUtc.HasValue)
                    return false;

                status = _backend.CheckProcessStatusByPid(pid, startTimeUtc, out checkErr);
                if (status != ProcessCheckStatus.Exited)
                    return false;
                lock (_stateLock)
                {
                    if (_isDisposed || _nextSessionId != trackedEpoch || _trackedProcessHandle == IntPtr.Zero ||
                        _backend.CheckProcessStatus(_trackedProcessHandle, out checkErr) != ProcessCheckStatus.Exited)
                        return false;
                }
            }

            bool fireEvents = false;
            IntPtr handleToClose = IntPtr.Zero;
            lock (_stateLock)
            {
                if (!_isDisposed &&
                    _state == EngineState.MonitoringError &&
                    _lastTrackedPid == pid &&
                    _nextSessionId == trackedEpoch &&
                    _activeSessionId == 0)
                {
                    _retrySession = null;
                    handleToClose = _trackedProcessHandle;
                    _trackedProcessHandle = IntPtr.Zero;
                    _lastTrackedPid = 0;
                    _lastTrackedStartTimeUtc = null;
                    _state = EngineState.GameExited;
                    CloseAfterExit = _closeWhenTrackedExits;
                    fireEvents = true;
                }
            }

            if (handleToClose != IntPtr.Zero)
                _backend.CloseProcessHandle(handleToClose);

            if (fireEvents)
            {
                DiagLogger.LogProcessLifecycle("Exited", pid, "Confirmed tracked process exit after MonitoringError");
                RaiseFinalExitEventsIfNoNewSession(trackedEpoch, EngineState.GameExited, true, "游戏已退出，等待下次启动。");
            }

            return fireEvents;
        }

        private void RaiseFinalExitEventsIfNoNewSession(long sessionEpoch, EngineState expectedState, bool fireGameExited, string statusMessage)
        {
            Action<EngineState> stateHandler = null;
            Action<string, bool> statusHandler = null;
            Action<string, StatusSeverity> structuredStatusHandler = null;
            Action exitedHandler = null;

            lock (_stateLock)
            {
                if (_isDisposed || _nextSessionId != sessionEpoch || _activeSessionId != 0 || _state != expectedState)
                    return;

                stateHandler = StateChanged;
                if (!string.IsNullOrEmpty(statusMessage))
                {
                    statusHandler = StatusChanged;
                    structuredStatusHandler = StatusReported;
                }
                if (fireGameExited)
                    exitedHandler = GameExited;
            }

            if (stateHandler != null)
                stateHandler(expectedState);

            if (structuredStatusHandler != null)
                structuredStatusHandler(statusMessage, StatusSeverity.Info);

            if (statusHandler != null)
                statusHandler(statusMessage, false);

            if (exitedHandler != null)
            {
                // Re-verify before firing GameExited so a concurrent StartGameAndUnlock cannot be clobbered
                bool stillValid;
                lock (_stateLock)
                {
                    stillValid = !_isDisposed && _nextSessionId == sessionEpoch && _activeSessionId == 0 && _state == expectedState;
                }
                if (stillValid)
                    exitedHandler();
            }
        }

        public bool StartGameAndUnlock(string gameExePath, string launchArgs, out string error)
        {
            bool requiresConfirmation;
            return StartGameAndUnlock(gameExePath, launchArgs, false, out requiresConfirmation, out error);
        }

        public bool StartGameAndUnlock(
            string gameExePath,
            string launchArgs,
            bool userConfirmedUnverified,
            out bool requiresConfirmation,
            out string error)
        {
            var pending = Interlocked.Exchange(ref _pendingIdentity, null);
            if (!userConfirmedUnverified || pending == null || pending.Path != gameExePath || pending.Arguments != launchArgs)
            {
                var options = Options;
                pending = new Confirmation { Path = gameExePath, Arguments = launchArgs,
                    Settings = options == null ? new AppConfig() : options.Snapshot() };
            }
            string promptIdentity;
            bool ok = StartLaunchAttempt(gameExePath, launchArgs, pending.Identity, out promptIdentity, out error, pending.Settings);
            requiresConfirmation = promptIdentity != null;
            if (requiresConfirmation)
            {
                pending.Identity = promptIdentity;
                Interlocked.Exchange(ref _pendingIdentity, pending);
            }
            return ok;
        }

        // Per-attempt evidence only. It neither owns the handle nor implies
        // that the child is still alive when the UI resumes.
        internal sealed class LaunchOutcome { internal bool Created; }

        // The UI holds the identity that belongs to its own dialog. Every attempt
        // releases its streams before control returns to the user.
        internal bool StartLaunchAttempt(string gameExePath, string launchArgs, string approvedIdentity,
            out string promptIdentity, out string error, AppConfig request = null, Func<bool> cancelled = null,
            LaunchOutcome outcome = null)
        {
            LaunchFiles files = null;
            promptIdentity = null;
            try
            {
                bool requiresConfirmation;
                var settings = request ?? Options;
                bool ok = StartGameAndUnlockCore(gameExePath, launchArgs, approvedIdentity,
                    settings == null ? null : settings.Snapshot(), cancelled, outcome,
                    ref files, out requiresConfirmation, out error);
                if (requiresConfirmation && files != null) promptIdentity = files.Identity;
                return ok;
            }
            finally { if (files != null) files.Dispose(); }
        }

        internal void CancelConfirmation()
        {
            Interlocked.Exchange(ref _pendingIdentity, null);
        }

        private bool StartGameAndUnlockCore(string gameExePath, string launchArgs, string approvedIdentity,
            AppConfig request, Func<bool> cancelled, LaunchOutcome outcome,
            ref LaunchFiles files, out bool requiresConfirmation, out string error)
        {
            requiresConfirmation = false;
            error = null;

            if (cancelled != null && cancelled()) { error = "已取消启动。"; return false; }
            bool checkMonitoringError = false;
            lock (_stateLock)
            {
                if (_isDisposed || _state == EngineState.Disposing || _state == EngineState.Disposed)
                {
                    error = "解锁引擎已释放，无法启动。";
                    return false;
                }

                if (_state == EngineState.Launching ||
                    (_currentSession != null && _currentSession.WorkerThread != null && _currentSession.WorkerThread.IsAlive))
                {
                    error = "游戏已在通过本工具运行中。";
                    return false;
                }

                if (_danglingWorker != null && _danglingWorker.IsAlive)
                {
                    error = "后台监控线程仍在退出清理中，请稍后再试。";
                    return false;
                }

                if (_state == EngineState.MonitoringError)
                    checkMonitoringError = true;
            }

            if (checkMonitoringError && !CheckTrackedProcessExited())
            {
                error = "上次启动的游戏进程仍在运行（监控已停止），请先关闭游戏后再重新启动。";
                return false;
            }

            if (!AppConfig.IsValidFps(TargetFps))
            {
                error = string.Format("目标帧率无效（允许范围 {0}~{1} FPS）。", AppConfig.MinFps, AppConfig.MaxFps);
                return false;
            }

            string selectedPath;
            if (!TryNormalizeGamePath(gameExePath, out selectedPath, out error))
                return false;
            if (!CheckNoRunningInstance(selectedPath, out error)) return false;

            string canonicalExePath;
            string gameDir;
            uint fpsRva;
            uint expectedImageSize;
            string unityVer;
            bool isVerifiedUnity;
            if (!_backend.ValidateLaunchTarget(
                gameExePath,
                approvedIdentity,
                out files,
                out canonicalExePath,
                out gameDir,
                out fpsRva,
                out expectedImageSize,
                out unityVer,
                out isVerifiedUnity,
                out requiresConfirmation,
                out error))
            {
                return false;
            }

            string imagePath = canonicalExePath;
            string commandLine;
            try
            {
                if (files != null) imagePath = files.GetLaunchPath();
            }
            catch (IOException ex) { error = ex.Message; return false; }
            if (!TryBuildCommandLine(imagePath, launchArgs, out commandLine, out error))
                return false;

            EngineState previousState = EngineState.Idle;
            lock (_stateLock)
            {
                if (_isDisposed || _state == EngineState.Disposing || _state == EngineState.Disposed)
                {
                    error = "解锁引擎已释放，无法启动。";
                    return false;
                }

                if (_state == EngineState.Launching ||
                    (_currentSession != null && _currentSession.WorkerThread != null && _currentSession.WorkerThread.IsAlive))
                {
                    error = "游戏已在通过本工具运行中。";
                    return false;
                }

                if (_danglingWorker != null && _danglingWorker.IsAlive)
                {
                    error = "后台监控线程仍在退出清理中，请稍后再试。";
                    return false;
                }

                if (_state == EngineState.MonitoringError)
                {
                    error = "上次启动的游戏进程仍在运行（监控已停止），请先关闭游戏后再重新启动。";
                    return false;
                }

                previousState = _state;
                _activeFpsRva = 0;
                _state = EngineState.Launching;
            }

            IntPtr procHandle = IntPtr.Zero;
            uint pid;
            MonitoringSession session;
            bool started = false;
            try
            {
                RaiseStateChanged(EngineState.Launching);
                if (!CheckNoRunningInstance(canonicalExePath, out error)) return false;
                if (files != null) files.CheckNames();
                lock (_stateLock)
                {
                    if (_isDisposed || (cancelled != null && cancelled())) { error = "已取消启动。"; return false; }
                }
                DateTime? startTimeUtc;
                int timeError, createError;
                if (!_backend.CreateProcess(imagePath, commandLine, files != null ? files.GetWorkingDirectory() : gameDir,
                    out procHandle, out pid, out startTimeUtc, out timeError, out createError, out error))
                {
                    DiagLogger.LogProcessLifecycle("LaunchFailed", 0, error, createError);
                    return false;
                }
                if (outcome != null) outcome.Created = true;
                session = new MonitoringSession
                {
                    Options = request, Cancelled = cancelled,
                    ProcessHandle = procHandle, ProcessId = pid, ProcessStartTimeUtc = startTimeUtc,
                    StartTimeWin32Error = timeError, Files = files, GamePath = canonicalExePath,
                    Identity = files != null ? files.Identity : null, FpsRva = fpsRva, ExpectedImageSize = expectedImageSize
                };
                started = StartMonitoringSession(session, null, out error);
                if (!started) return false;
                files = null; // The running worker owns both the process and the files.
            }
            catch (Exception ex)
            {
                error = "核对文件或启动监控失败：" + ex.Message;
                DiagLogger.LogException("Process", "Launch", ex);
                return false;
            }
            finally
            {
                if (!started)
                {
                    if (procHandle != IntPtr.Zero) _backend.CloseProcessHandle(procHandle);
                    bool restore;
                    lock (_stateLock)
                    {
                        restore = !_isDisposed && _state == EngineState.Launching;
                        if (restore) _state = previousState;
                    }
                    if (restore) RaiseStateChanged(previousState);
                }
            }

            DiagLogger.LogProcessLifecycle(
                "Launched",
                pid,
                string.Format("Unity={0}; VerifiedUnity={1}; Rva=0x{2:X}", unityVer, isVerifiedUnity ? "true" : "false", fpsRva));

            RaiseStateChangedIfSessionActive(session.Id, EngineState.Initializing);
            if (!isVerifiedUnity)
            {
                RaiseStatusIfSessionActive(
                    session.Id,
                    string.Format("游戏已启动 (PID: {0})，Unity {1} 为未登记版本，正在等待 UnityPlayer.dll 加载...", pid, unityVer),
                    false);
            }
            else
            {
                RaiseStatusIfSessionActive(
                    session.Id,
                    string.Format("游戏已启动 (PID: {0})，正在等待 UnityPlayer.dll 加载...", pid),
                    false);
            }

            return true;
        }

        private bool CheckNoRunningInstance(string selectedPath, out string error)
        {
            RunningInstanceCheckResult result = _backend.CheckGameAlreadyRunning(selectedPath, out error);
            if (result == RunningInstanceCheckResult.NotRunning) return true;
            if (string.IsNullOrEmpty(error)) error = "无法排除游戏已运行，已中止本次启动。";
            DiagLogger.LogWarning("Process", error);
            return false;
        }

        private bool StartMonitoringSession(MonitoringSession session, MonitoringSession retryFrom, out string error)
        {
            error = null;
            bool started = false;
            try
            {
                session.StopEvent = new ManualResetEvent(false);
                session.FpsChangedEvent = new AutoResetEvent(false);
                session.WorkerThread = new Thread(() => WorkerLoop(session)) { IsBackground = true, Name = "FpsUnlockerWorker" };
                Action hook = BeforeSessionStartForTest;
                if (hook != null) hook();

                lock (_stateLock)
                {
                    if (_isDisposed || (session.Cancelled != null && session.Cancelled()) || (retryFrom == null ? _state != EngineState.Launching :
                        _state != EngineState.MonitoringError || _retrySession != retryFrom))
                    {
                        error = "当前监控会话已变化。";
                        return false;
                    }
                    if (retryFrom != null)
                    {
                        int winErr;
                        if (_trackedProcessHandle == IntPtr.Zero || !session.ProcessStartTimeUtc.HasValue ||
                            _backend.CheckProcessStatus(_trackedProcessHandle, out winErr) != ProcessCheckStatus.Running)
                        {
                            error = "无法确认此前启动的游戏仍在运行。";
                            return false;
                        }
                        session.ProcessHandle = _trackedProcessHandle;
                    }
                    session.Id = _nextSessionId + 1;
                    session.WorkerThread.Start();
                    started = true;
                    _nextSessionId = session.Id;
                    if (retryFrom != null) _trackedProcessHandle = IntPtr.Zero; // ownership transferred, never reopen by PID
                    CloseTrackedProcessHandleLocked();
                    _lastTrackedPid = 0;
                    _lastTrackedStartTimeUtc = null;
                    CloseAfterExit = false;
                    _displayStatus = null;
                    _lastRecoveryFailure = null;
                    _lastRecoverySessionId = 0;
                    _lastPriorityWarning = null;
                    _lastPrioritySessionId = 0;
                    _currentSession = session;
                    _activeSessionId = session.Id;
                    _activeFpsRva = session.FpsRva;
                    LastStopEventForTest = session.StopEvent;
                    LastFpsChangedEventForTest = session.FpsChangedEvent;
                    _state = EngineState.Initializing;
                }
                return true;
            }
            catch (Exception ex)
            {
                error = "初始化后台监控会话失败：" + ex.Message;
                DiagLogger.LogException("Thread", "StartMonitoringSession", ex);
                return false;
            }
            finally
            {
                if (!started)
                {
                    if (session.StopEvent != null) session.StopEvent.Dispose();
                    if (session.FpsChangedEvent != null) session.FpsChangedEvent.Dispose();
                }
            }
        }

        internal uint ActivePid
        {
            get { lock (_stateLock) return _currentSession == null ? 0 : _currentSession.ProcessId; }
        }

        internal string ActiveGameKey
        {
            get
            {
                lock (_stateLock)
                {
                    if (_currentSession == null || !_currentSession.ProcessStartTimeUtc.HasValue) return null;
                    return _currentSession.ProcessId + "/" + _currentSession.ProcessStartTimeUtc.Value.ToFileTimeUtc();
                }
            }
        }

        internal bool IsAttached
        {
            get { lock (_stateLock) return _currentSession != null && _currentSession.Attached; }
        }

        internal bool Attach(GameCandidate candidate, string selectedPath, bool automatic, string approval,
            out string promptIdentity, out string error, Func<bool> cancelled = null, AppConfig request = null)
        {
            var settings = request ?? Options;
            request = settings == null ? null : settings.Snapshot();
            promptIdentity = null;
            error = "无法接管当前进程。";
            if (cancelled != null && cancelled()) return false;
            var attachTime = Stopwatch.StartNew();
            if (candidate == null || candidate.Created <= 0 || candidate.Pid == 0) return false;
            EngineState previous;
            lock (_stateLock)
            {
                if (_isDisposed || IsRunning || _state == EngineState.Launching || _state == EngineState.MonitoringError)
                {
                    error = "已有监控会话，请先停止管理。";
                    return false;
                }
                previous = _state;
                _state = EngineState.Launching;
            }
            LaunchFiles files = null;
            IntPtr handle = IntPtr.Zero;
            bool started = false;
            try
            {
                string path, dir, version;
                bool verified, prompt;
                uint rva, size;
                if (automatic)
                {
                    approval = null;
                    string source;
                    if (!GameDiscovery.CheckLauncher(candidate, out source))
                    {
                        error = "未能验证启动器来源，请手动核实后接管。";
                        return false;
                    }
                    RaiseStatus(source, false);
                    selectedPath = GameDiscovery.FindInstallation();
                    if (selectedPath == null) { error = "未识别到可信的游戏安装目录。"; return false; }
                }
                if (cancelled != null && cancelled()) return false;
                ModuleResult openFailure;
                handle = GameDiscovery.OpenCandidate(candidate, out openFailure);
                if (handle == IntPtr.Zero)
                {
                    openFailure.Log(automatic ? "AutoAttach" : "Attach", "Admission", attachTime.ElapsedMilliseconds,
                        0, "Unknown", "Rejected");
                    error = openFailure.Message;
                    return false;
                }
                if (!ValidateProtectedTarget(selectedPath, approval, out files, out path, out dir,
                    out rva, out size, out version, out verified, out prompt, out error))
                {
                    if (!automatic && prompt && files != null) promptIdentity = files.Identity;
                    return false;
                }
                // No pre-launch protection is implied for an existing process. Check its
                // main image and loaded code against today's pinned files before adoption.
                if (cancelled != null && cancelled()) return false;
                var query = _backend.QueryModule(handle, candidate.Pid, ExpectedUnityDllFileName);
                if (query.State == ModuleState.Found && (query.Size != size || !files.MatchesProcess(handle) ||
                    !files.MatchesModule(handle, query.Base)))
                    query = files.Failure.State != ModuleState.Unknown ? files.Failure :
                        ModuleResult.Fail(ModuleState.IdentityFailed, "Attach/Images");
                if (query.State == ModuleState.Found && !GameDiscovery.IsCurrent(handle, candidate.Pid, candidate.Created, out openFailure))
                    query = openFailure;
                if (query.State != ModuleState.Found)
                {
                    int checkError;
                    var status = _backend.CheckProcessStatus(handle, out checkError);
                    string mode = automatic ? "AutoAttach" : "Attach";
                    query.Log(mode, "Admission", attachTime.ElapsedMilliseconds, 0, status.ToString(), "Rejected");
                    error = query.Message;
                    if (status == ProcessCheckStatus.CheckFailed)
                    {
                        var failure = ModuleResult.Fail(ModuleState.CheckFailed, "WaitForSingleObject", checkError);
                        failure.Log(mode, "Admission", attachTime.ElapsedMilliseconds, 0, status.ToString(), "Rejected");
                        error += " " + failure.Message;
                    }
                    return false;
                }
                files.CheckNames();
                var session = new MonitoringSession
                {
                    Options = request, Cancelled = cancelled, Attached = true, Automatic = automatic, ProcessHandle = handle, ProcessId = candidate.Pid,
                    ProcessStartTimeUtc = DateTime.FromFileTimeUtc(candidate.Created),
                    GamePath = path, Files = files, Identity = files.Identity, FpsRva = rva, ExpectedImageSize = size
                };
                started = StartMonitoringSession(session, null, out error);
                if (started) RaiseStateChangedIfSessionActive(session.Id, EngineState.Initializing);
                return started;
            }
            catch (Exception ex) { error = "接管失败：" + ex.Message; return false; }
            finally
            {
                if (!started)
                {
                    if (handle != IntPtr.Zero) NativeMethods.CloseHandle(handle);
                    if (files != null) files.Dispose();
                    lock (_stateLock) if (!_isDisposed && _state == EngineState.Launching) _state = previous;
                }
            }
        }

        internal bool CanRetryMonitoring
        {
            get
            {
                lock (_stateLock)
                    return !_isDisposed && _state == EngineState.MonitoringError && _retrySession != null &&
                        _trackedProcessHandle != IntPtr.Zero && _lastTrackedStartTimeUtc.HasValue;
            }
        }

        public bool RetryMonitoring(out string error)
        {
            MonitoringSession old;
            lock (_stateLock)
            {
                if (!CanRetryMonitoring)
                {
                    error = "无法确认原游戏进程身份，不能恢复监控。";
                    return false;
                }
                old = _retrySession;
            }
            LaunchFiles files = null;
            try
            {
                uint rva, size;
                string path, dir, version;
                bool verified, prompt;
                if (!_backend.ValidateLaunchTarget(old.GamePath, old.Identity, out files, out path, out dir,
                    out rva, out size, out version, out verified, out prompt, out error))
                    return false;
                // Recheck launch-path compatibility against the newly verified files.
                if (files != null) files.GetLaunchPath();
                if (rva != old.FpsRva || size != old.ExpectedImageSize)
                {
                    error = "游戏文件的扫描结果已改变，不能恢复监控。";
                    return false;
                }
                var session = new MonitoringSession
                {
                    GamePath = path, Identity = old.Identity, Files = files, FpsRva = rva, ExpectedImageSize = size,
                    Options = old.Options, Attached = old.Attached, Automatic = old.Automatic, ProcessId = old.ProcessId, ProcessStartTimeUtc = old.ProcessStartTimeUtc
                };
                if (!StartMonitoringSession(session, old, out error)) return false;
                files = null;
                RaiseStateChangedIfSessionActive(session.Id, EngineState.Initializing);
                return true;
            }
            catch (IOException ex) { error = ex.Message; return false; }
            finally { if (files != null) files.Dispose(); }
        }

        private string IdentityStop(MonitoringSession session, string stage, out int error)
        {
            var failure = session.Files != null ? session.Files.Failure : new ModuleResult();
            if (failure.State == ModuleState.Unknown) failure = ModuleResult.Fail(ModuleState.IdentityFailed, stage);
            error = failure.Error;
            session.Denied = failure.State == ModuleState.AccessDenied;
            failure.Log(session.Mode, stage, RuntimeMs(session), 0, "Unverified", "Stop");
            return failure.Message;
        }

        private void WorkerLoop(MonitoringSession session)
        {
            SessionEndReason endReason = SessionEndReason.MonitoringError;
            string failureReason = null;
            int failureWin32 = 0;
            bool handleInvalidated = false;
            DisplayManager display = null;
            int windowAttempts = 0;
            WindowVisibilityTracker tracker = null;
            var elapsed = Stopwatch.StartNew();
            bool restored = true;

            try
            {
                // P1-1: Refuse any memory access when GetProcessTimes failed (never degrade to PID-only identity)
                if (!session.ProcessStartTimeUtc.HasValue)
                {
                    endReason = SessionEndReason.MonitoringError;
                    failureWin32 = session.StartTimeWin32Error;
                    failureReason = failureWin32 != 0
                        ? string.Format("无法获取游戏进程启动时间 (GetProcessTimes 失败, Win32 Error {0})，进程身份验证失败，已停止内存读写。", failureWin32)
                        : "无法获取游戏进程启动时间 (GetProcessTimes 失败)，进程身份验证失败，已停止内存读写。";
                    RaiseStatusIfSessionActive(session.Id, failureReason, true);
                    return;
                }

                IntPtr unityBase;
                uint unityModuleSize;
                ProcessCheckStatus waitExitStatus;
                int waitExitWin32;
                if (!WaitForUnityModule(session, out unityBase, out unityModuleSize, out waitExitStatus, out waitExitWin32))
                {
                    if (session.StopRequested || session.StopEvent.WaitOne(0))
                    {
                        endReason = SessionEndReason.UserStopped;
                        return;
                    }

                    if (waitExitStatus == ProcessCheckStatus.Exited)
                    {
                        endReason = SessionEndReason.ConfirmedGameExit;
                        RaiseStatusIfSessionActive(session.Id, "游戏进程已退出。", false);
                    }
                    else if (waitExitStatus == ProcessCheckStatus.CheckFailed)
                    {
                        handleInvalidated = true;
                        endReason = SessionEndReason.MonitoringError;
                        failureWin32 = waitExitWin32;
                        var check = ModuleResult.Fail(ModuleState.CheckFailed, "WaitForSingleObject", waitExitWin32);
                        check.Log(session.Mode, "Startup", RuntimeMs(session), 0, "CheckFailed", "Stop");
                        failureReason = check.Message;
                        RaiseStatusIfSessionActive(session.Id, failureReason, true);
                    }
                    else
                    {
                        endReason = SessionEndReason.MonitoringError;
                        failureWin32 = session.LastQuery.Error;
                        failureReason = session.LastQuery.Message;
                        if (failureWin32 == 299) failureReason += " 启动时模块信息读取不完整，未继续重试。请确认游戏状态。";
                        RaiseStatusIfSessionActive(session.Id, failureReason, true);
                    }
                    return;
                }

                // Wait for loader initialization before enumerating the main image.
                if (session.Files != null && !session.Files.MatchesProcess(session.ProcessHandle))
                {
                    failureReason = IdentityStop(session, "Startup/EXE", out failureWin32);
                    RaiseStatusIfSessionActive(session.Id, failureReason, true);
                    return;
                }

                if (session.Files != null && !session.Files.MatchesModule(session.ProcessHandle, unityBase))
                {
                    failureReason = IdentityStop(session, "Startup/DLL", out failureWin32);
                    RaiseStatusIfSessionActive(session.Id, failureReason, true);
                    return;
                }

                DiagLogger.LogRuntimeModule((ulong)unityBase.ToInt64(), unityModuleSize, "Loaded");

                // Cross-validate runtime module SizeOfImage against on-disk PE OptionalHeader.SizeOfImage
                if (session.ExpectedImageSize > 0 && unityModuleSize != session.ExpectedImageSize)
                {
                    endReason = SessionEndReason.MonitoringError;
                    failureReason = string.Format(
                        "运行时 UnityPlayer.dll 模块大小 (0x{0:X}) 与磁盘 PE 映像 (0x{1:X}) 不一致，已停止写入。",
                        unityModuleSize,
                        session.ExpectedImageSize);
                    DiagLogger.LogRuntimeModule((ulong)unityBase.ToInt64(), unityModuleSize, "DiskSizeMismatch");
                    RaiseStatusIfSessionActive(session.Id, failureReason, true);
                    return;
                }

                IntPtr fpsAddr;
                if (!TryComputeTargetAddress(unityBase.ToInt64(), unityModuleSize, session.FpsRva, out fpsAddr))
                {
                    endReason = SessionEndReason.MonitoringError;
                    failureReason = string.Format(
                        "目标地址越界（RVA: 0x{0:X}，模块大小: 0x{1:X}），已中止写入。",
                        session.FpsRva,
                        unityModuleSize);
                    RaiseStatusIfSessionActive(session.Id, failureReason, true);
                    return;
                }

                bool transitionedToMonitoring = false;
                lock (_stateLock)
                {
                    if (_currentSession != null &&
                        _currentSession.Id == session.Id &&
                        session.Id == _activeSessionId &&
                        !_isDisposed &&
                        !session.StopRequested)
                    {
                        _state = EngineState.Monitoring;
                        transitionedToMonitoring = true;
                    }
                }

                if (!transitionedToMonitoring)
                {
                    endReason = session.StopRequested ? SessionEndReason.UserStopped : SessionEndReason.MonitoringError;
                    return;
                }

                if (session.Options != null && session.Options.ReduceBackground)
                {
                    tracker = new WindowVisibilityTracker(session.ProcessId, session.Id, session.FpsChangedEvent);
                    Tracker = tracker;
                }
                RaiseStateChangedIfSessionActive(session.Id, EngineState.Monitoring);

                IntPtr initialUnityBase = unityBase;
                uint initialUnitySize = unityModuleSize;
                int lastAppliedFps = -999;
                int consecutiveReadErrors = 0;
                int consecutiveInvalidValues = 0;
                WaitHandle[] waitHandles = new WaitHandle[] { session.StopEvent, session.FpsChangedEvent };

                while (!session.StopRequested && !session.StopEvent.WaitOne(0))
                {
                    Interlocked.Increment(ref MonitorPasses);
                    if (tracker != null)
                        Interlocked.Exchange(ref LastVisibilityWork, Stopwatch.GetTimestamp());
                    int procCheckErr;
                    ProcessCheckStatus procStatus = _backend.CheckProcessStatus(session.ProcessHandle, out procCheckErr);
                    if (procStatus == ProcessCheckStatus.Exited)
                    {
                        endReason = SessionEndReason.ConfirmedGameExit;
                        RaiseStatusIfSessionActive(session.Id, "游戏已退出，等待下次启动。", false);
                        return;
                    }
                    if (procStatus == ProcessCheckStatus.CheckFailed)
                    {
                        handleInvalidated = true;
                        endReason = SessionEndReason.MonitoringError;
                        failureWin32 = procCheckErr;
                        var check = ModuleResult.Fail(ModuleState.CheckFailed, "WaitForSingleObject", procCheckErr);
                        check.Log(session.Mode, "Runtime", RuntimeMs(session), 0, "CheckFailed", "Stop");
                        failureReason = check.Message;
                        RaiseStatusIfSessionActive(session.Id, failureReason, true);
                        return;
                    }

                    var result = QuerySession(session, false, out procStatus, out procCheckErr);
                    if (result.State != ModuleState.Found)
                    {
                        if (procStatus == ProcessCheckStatus.Exited)
                        {
                            endReason = SessionEndReason.ConfirmedGameExit;
                            RaiseStatusIfSessionActive(session.Id, "游戏已退出，等待下次启动。", false);
                            return;
                        }
                        handleInvalidated = procStatus == ProcessCheckStatus.CheckFailed;
                        failureWin32 = result.Error;
                        failureReason = result.Message;
                        RaiseStatusIfSessionActive(session.Id, failureReason, true);
                        return;
                    }
                    IntPtr curBase = result.Base;
                    uint curSize = result.Size;
                    if (curBase != initialUnityBase || curSize != initialUnitySize ||
                        (session.Files != null && (!session.Files.MatchesProcess(session.ProcessHandle) ||
                            !session.Files.MatchesModule(session.ProcessHandle, curBase))))
                    {
                        endReason = SessionEndReason.MonitoringError;
                        failureReason = IdentityStop(session, "Runtime/Images", out failureWin32);
                        DiagLogger.LogRuntimeModule((ulong)curBase.ToInt64(), curSize, "ReloadedMismatch");
                        RaiseStatusIfSessionActive(session.Id, failureReason, true);
                        return;
                    }

                    if (!TryComputeTargetAddress(curBase.ToInt64(), curSize, session.FpsRva, out fpsAddr))
                    {
                        endReason = SessionEndReason.MonitoringError;
                        failureReason = string.Format(
                            "目标地址越界（RVA: 0x{0:X}，模块大小: 0x{1:X}），已停止写入。",
                            session.FpsRva,
                            curSize);
                        RaiseStatusIfSessionActive(session.Id, failureReason, true);
                        return;
                    }

                    if (session.Files != null && !session.Files.CanAccessTarget(session.ProcessHandle, curBase, fpsAddr))
                    {
                        failureReason = IdentityStop(session, "Runtime/Target", out failureWin32);
                        RaiseStatusIfSessionActive(session.Id, failureReason, true);
                        return;
                    }

                    if (session.Options != null && session.Files != null && display == null && windowAttempts < 60 &&
                        (session.Options.WindowMode != WindowMode.Unchanged || session.Options.ChangeDesktop || session.Options.Priority != 0))
                    {
                        try
                        {
                            windowAttempts++;
                            long start = session.ProcessStartTimeUtc.Value.ToFileTimeUtc();
                            IntPtr hwnd = DisplayManager.GameWindow(session.ProcessId, start);
                            if (hwnd != IntPtr.Zero && !DisplayManager.IsIconic(hwnd))
                            {
                                display = new DisplayManager();
                                string status = display.Apply(session.Options, session.ProcessId, start, session.ProcessHandle, hwnd, session.Attached);
                                if (display.LastApplyPriorityFailed)
                                {
                                    lock (_stateLock)
                                    {
                                        _lastPriorityWarning = status;
                                        _lastPrioritySessionId = session.Id;
                                    }
                                    ReportDisplay(session.Id, status, false, StatusSeverity.Warning);
                                }
                                else
                                {
                                    ReportDisplay(session.Id, status, false, StatusSeverity.Info);
                                }
                            }
                            else if (windowAttempts == 60) ReportDisplay(session.Id, "未找到可管理的游戏窗口。", true);
                        }
                        catch (Exception ex)
                        {
                            windowAttempts = 60;
                            string recovery = display == null ? null : display.Restore(session.ProcessHandle);
                            ReportDisplay(session.Id, "显示设置未应用：" + ex.Message + recovery, true);
                        }
                    }

                    if (display != null)
                    {
                        try
                        {
                            string change = display.RefreshTopology(elapsed.ElapsedMilliseconds);
                            if (change != null) ReportDisplay(session.Id, change, false);
                        }
                        catch (Exception ex)
                        {
                            string recovery = display.Restore(session.ProcessHandle);
                            ReportDisplay(session.Id, "窗口调整失败：" + ex.Message + recovery, true);
                        }
                    }

                    int desiredFps = TargetFps;
                    if (tracker != null)
                    {
                        // Visibility never authorizes access. Bind a reduction to the original process.
                        if (session.Files != null && tracker.State == WindowVisibility.NotVisible)
                        {
                            ModuleResult identity;
                            if (!GameDiscovery.IsCurrent(session.ProcessHandle, session.ProcessId,
                                session.ProcessStartTimeUtc.Value.ToFileTimeUtc(), out identity))
                            {
                                failureReason = identity.Message;
                                failureWin32 = identity.Error;
                                identity.Log(session.Mode,"Visibility",RuntimeMs(session),0,"Unverified","Stop");
                                if (identity.State == ModuleState.Exited) endReason = SessionEndReason.ConfirmedGameExit;
                                RaiseStatusIfSessionActive(session.Id, failureReason, true);
                                return;
                            }
                        }
                        desiredFps = Occlusion.Limit(desiredFps, session.Options.BackgroundFps, tracker.State);
                    }
                    if (!AppConfig.IsValidFps(desiredFps))
                    {
                        endReason = SessionEndReason.MonitoringError;
                        failureReason = string.Format("目标帧率超出合法范围 ({0}~{1})，已拒绝写入。", AppConfig.MinFps, AppConfig.MaxFps);
                        RaiseStatusIfSessionActive(session.Id, failureReason, true);
                        return;
                    }

                    byte[] readBuf = new byte[4];
                    int bytesRead;
                    int readErr;
                    bool readOk = _backend.ReadMemory(session.ProcessHandle, fpsAddr, readBuf, 4, out bytesRead, out readErr);

                    if (readOk && bytesRead == 4)
                    {
                        consecutiveReadErrors = 0;
                        int currentVal = BitConverter.ToInt32(readBuf, 0);
                        bool isSaneFpsValue = currentVal == ExpectedInitialTargetFrameRate ||
                                              (currentVal >= 1 && currentVal <= SaneMaxReadFps);

                        if (!isSaneFpsValue)
                        {
                            consecutiveInvalidValues++;
                            if (consecutiveInvalidValues >= MaxConsecutiveInvalidValues)
                            {
                                endReason = SessionEndReason.MonitoringError;
                                failureReason = string.Format("读取到的帧率内存值异常 ({0})，为防止误写已停止解锁。", currentVal);
                                RaiseStatusIfSessionActive(session.Id, failureReason, true);
                                return;
                            }
                        }
                        else
                        {
                            consecutiveInvalidValues = 0;

                            if (currentVal != desiredFps)
                            {
                                if (session.StopRequested || session.StopEvent.WaitOne(0))
                                {
                                    endReason = SessionEndReason.UserStopped;
                                    return;
                                }
                                ModuleResult pidFailure;
                                if (session.Files != null && !GameDiscovery.IsCurrent(session.ProcessHandle, session.ProcessId,
                                    session.ProcessStartTimeUtc.Value.ToFileTimeUtc(), out pidFailure))
                                {
                                    failureWin32 = pidFailure.Error;
                                    failureReason = pidFailure.Message;
                                    pidFailure.Log(session.Mode, "BeforeWrite", RuntimeMs(session), 0, "Unverified", "Stop");
                                    if (pidFailure.State == ModuleState.Exited) endReason = SessionEndReason.ConfirmedGameExit;
                                    RaiseStatusIfSessionActive(session.Id, failureReason, true);
                                    return;
                                }
                                if (session.Files != null && (!session.Files.MatchesProcess(session.ProcessHandle) ||
                                    !session.Files.MatchesModule(session.ProcessHandle, curBase) ||
                                    !session.Files.CanAccessTarget(session.ProcessHandle, curBase, fpsAddr)))
                                {
                                    failureReason = IdentityStop(session, "BeforeWrite", out failureWin32);
                                    RaiseStatusIfSessionActive(session.Id, failureReason, true);
                                    return;
                                }
                                if (session.StopRequested || session.StopEvent.WaitOne(0))
                                {
                                    endReason = SessionEndReason.UserStopped;
                                    return;
                                }
                                // A newer visibility or user request can arrive during image verification.
                                int latest = TargetFps;
                                if (tracker != null) latest = Occlusion.Limit(latest, session.Options.BackgroundFps, tracker.State);
                                if (latest != desiredFps) continue;
                                byte[] writeBuf = BitConverter.GetBytes(desiredFps);
                                int bytesWritten;
                                int writeErr;
                                bool writeOk = _backend.WriteMemory(session.ProcessHandle, fpsAddr, writeBuf, 4, out bytesWritten, out writeErr);

                                if (writeOk && bytesWritten == 4)
                                {
                                    if (!_backend.ReadMemory(session.ProcessHandle, fpsAddr, readBuf, 4, out bytesRead, out readErr)
                                        || bytesRead != 4 || BitConverter.ToInt32(readBuf, 0) != desiredFps)
                                    {
                                        failureWin32 = readErr;
                                        failureReason = readErr == 5 ? ModuleResult.Fail(ModuleState.AccessDenied,
                                            "ReadProcessMemory/Readback", readErr).Message : "写入帧率后回读不一致，已停止监控。";
                                        RaiseStatusIfSessionActive(session.Id, failureReason, true);
                                        return;
                                    }
                                    _effectiveFps = desiredFps;
                                    if (lastAppliedFps != desiredFps)
                                    {
                                        lastAppliedFps = desiredFps;
                                        RaiseStatusIfSessionActive(
                                            session.Id,
                                            string.Format("{0}上限已核对为 {1} FPS", desiredFps < TargetFps ? "后台" : "帧率", desiredFps),
                                            false);
                                    }
                                }
                                else
                                {
                                    ProcessCheckStatus afterWrite = _backend.CheckProcessStatus(session.ProcessHandle, out procCheckErr);
                                    if (afterWrite == ProcessCheckStatus.Exited)
                                    {
                                        endReason = SessionEndReason.ConfirmedGameExit;
                                        RaiseStatusIfSessionActive(session.Id, "游戏已退出，等待下次启动。", false);
                                        return;
                                    }
                                    handleInvalidated = afterWrite == ProcessCheckStatus.CheckFailed ||
                                        writeErr == NativeMethods.ERROR_INVALID_HANDLE;
                                    failureWin32 = writeErr;
                                    failureReason = writeErr == 5 ? ModuleResult.Fail(ModuleState.AccessDenied,
                                        "WriteProcessMemory", writeErr).Message : FormatMemoryError("写入帧率失败", writeErr);
                                    RaiseStatusIfSessionActive(session.Id, failureReason, true);
                                    return;
                                }
                            }
                            else if (lastAppliedFps != desiredFps)
                            {
                                _effectiveFps = desiredFps;
                                lastAppliedFps = desiredFps;
                                RaiseStatusIfSessionActive(
                                    session.Id,
                                    string.Format("{0}上限已核对为 {1} FPS", desiredFps < TargetFps ? "后台" : "帧率", desiredFps),
                                    false);
                            }
                        }
                    }
                    else
                    {
                        if (readErr == NativeMethods.ERROR_ACCESS_DENIED)
                        {
                            failureWin32 = readErr;
                            failureReason = ModuleResult.Fail(ModuleState.AccessDenied, "ReadProcessMemory", readErr).Message;
                            RaiseStatusIfSessionActive(session.Id, failureReason, true);
                            return;
                        }
                        if (readErr == NativeMethods.ERROR_INVALID_HANDLE)
                        {
                            ProcessCheckStatus afterReadStatus = _backend.CheckProcessStatus(session.ProcessHandle, out procCheckErr);
                            if (afterReadStatus == ProcessCheckStatus.Exited)
                            {
                                endReason = SessionEndReason.ConfirmedGameExit;
                                RaiseStatusIfSessionActive(session.Id, "游戏已退出，等待下次启动。", false);
                            }
                            else
                            {
                                handleInvalidated = true;
                                endReason = SessionEndReason.MonitoringError;
                                failureWin32 = readErr;
                                failureReason = FormatMemoryError("读取游戏内存失败", readErr);
                                RaiseStatusIfSessionActive(session.Id, failureReason, true);
                            }
                            return;
                        }

                        ProcessCheckStatus checkAfterRead = _backend.CheckProcessStatus(session.ProcessHandle, out procCheckErr);
                        if (checkAfterRead == ProcessCheckStatus.Exited)
                        {
                            endReason = SessionEndReason.ConfirmedGameExit;
                            RaiseStatusIfSessionActive(session.Id, "游戏已退出，等待下次启动。", false);
                            return;
                        }

                        if (checkAfterRead == ProcessCheckStatus.CheckFailed)
                        {
                            handleInvalidated = true;
                            endReason = SessionEndReason.MonitoringError;
                            failureWin32 = procCheckErr;
                            failureReason = FormatProcessCheckError(procCheckErr);
                            RaiseStatusIfSessionActive(session.Id, failureReason, true);
                            return;
                        }

                        consecutiveReadErrors++;
                        if (consecutiveReadErrors >= MaxConsecutiveReadErrors)
                        {
                            endReason = SessionEndReason.MonitoringError;
                            failureWin32 = readErr;
                            failureReason = FormatMemoryError("读取游戏内存失败", readErr);
                            RaiseStatusIfSessionActive(session.Id, failureReason, true);
                            return;
                        }
                    }

                    int signaled = WaitHandle.WaitAny(waitHandles, FpsPollIntervalMs);
                    if (signaled == 0 || session.StopRequested)
                    {
                        endReason = SessionEndReason.UserStopped;
                        return;
                    }
                }

                endReason = SessionEndReason.UserStopped;
            }
            catch (ObjectDisposedException ex)
            {
                Interlocked.Increment(ref _prematureObjectDisposedCountForTest);
                DiagLogger.LogException("Worker", "WorkerLoop.ObjectDisposed", ex);
                if (session.StopRequested)
                {
                    endReason = SessionEndReason.UserStopped;
                }
                else
                {
                    endReason = SessionEndReason.MonitoringError;
                    failureReason = "帧率监控句柄异常释放：" + ex.Message;
                    RaiseStatusIfSessionActive(session.Id, failureReason, true);
                }
            }
            catch (Exception ex)
            {
                DiagLogger.LogException("Worker", "WorkerLoop", ex);
                if (session.StopRequested)
                {
                    endReason = SessionEndReason.UserStopped;
                }
                else
                {
                    endReason = SessionEndReason.MonitoringError;
                    failureReason = "帧率监控发生异常：" + ex.Message;
                    RaiseStatusIfSessionActive(session.Id, failureReason, true);
                }
            }
            finally
            {
                if (tracker != null)
                {
                    tracker.Dispose();
                    Tracker = null;
                }
                if (display != null)
                {
                    string recovery = display.Restore(session.ProcessHandle);
                    if (recovery == null)
                    {
                        lock (_stateLock)
                        {
                            if (session.Id == _activeSessionId) _displayStatus = null;
                        }
                    }
                    if (recovery != null)
                    {
                        restored = false;
                        lock (_stateLock)
                        {
                            _lastRecoveryFailure = recovery;
                            _lastRecoverySessionId = session.Id;
                        }
                        DiagLogger.LogWarning("Display", recovery);
                        try { ReportDisplay(session.Id, recovery, true, StatusSeverity.Warning); }
                        catch (Exception ex) { DiagLogger.LogException("Display", "Recovery notification", ex); }
                    }
                }
                if (session.Files != null)
                {
                    session.Files.Dispose();
                    session.Files = null;
                }
                bool fireGameExited = false;
                EngineState? stateToNotify = null;
                bool isCurrentActiveSession = false;
                IntPtr handleToClose = IntPtr.Zero;

                lock (_stateLock)
                {
                    if (ReferenceEquals(_danglingWorker, Thread.CurrentThread))
                        _danglingWorker = null;

                    isCurrentActiveSession = _currentSession != null &&
                                             _currentSession.Id == session.Id &&
                                             session.Id == _activeSessionId;

                    if (isCurrentActiveSession)
                    {
                        _currentSession = null;
                        _effectiveFps = 0;
                        _activeSessionId = 0;
                        _activeFpsRva = 0;

                        if (_isDisposed)
                        {
                            _state = EngineState.Disposed;
                            handleToClose = session.ProcessHandle;
                            session.ProcessHandle = IntPtr.Zero;
                        }
                        else if (session.StopRequested || endReason == SessionEndReason.UserStopped)
                        {
                            _state = EngineState.UserStopped;
                            stateToNotify = EngineState.UserStopped;
                            handleToClose = session.ProcessHandle;
                            session.ProcessHandle = IntPtr.Zero;
                        }
                        else if (endReason == SessionEndReason.ConfirmedGameExit)
                        {
                            CloseTrackedProcessHandleLocked();
                            _lastTrackedPid = 0;
                            _lastTrackedStartTimeUtc = null;
                            _state = EngineState.GameExited;
                            stateToNotify = EngineState.GameExited;
                            CloseAfterExit = restored && session.Options != null && session.Options.AutoClose;
                            fireGameExited = true;
                            handleToClose = session.ProcessHandle;
                            session.ProcessHandle = IntPtr.Zero;
                        }
                        else
                        {
                            // Preserve original kernel process handle when still valid to track exit without PID-reuse risk
                            CloseTrackedProcessHandleLocked();
                            if (session.ProcessHandle != IntPtr.Zero && !handleInvalidated)
                            {
                                _retrySession = session.Denied || failureWin32 == 5 ? null : session;
                                _trackedProcessHandle = session.ProcessHandle;
                                session.ProcessHandle = IntPtr.Zero;
                            }
                            else
                            {
                                handleToClose = session.ProcessHandle;
                                session.ProcessHandle = IntPtr.Zero;
                            }

                            _closeWhenTrackedExits = restored && session.Options != null && session.Options.AutoClose;
                            _lastTrackedPid = session.ProcessId;
                            _lastTrackedStartTimeUtc = session.ProcessStartTimeUtc;
                            _state = EngineState.MonitoringError;
                            stateToNotify = EngineState.MonitoringError;
                        }
                    }
                    else
                    {
                        handleToClose = session.ProcessHandle;
                        session.ProcessHandle = IntPtr.Zero;
                    }
                }

                // Close un-transferred handle and dispose per-session WaitHandles exclusively in WorkerLoop finally
                if (handleToClose != IntPtr.Zero)
                    _backend.CloseProcessHandle(handleToClose);

                if (session.StopEvent != null)
                    session.StopEvent.Dispose();

                if (session.FpsChangedEvent != null)
                    session.FpsChangedEvent.Dispose();

                if (endReason == SessionEndReason.ConfirmedGameExit)
                {
                    DiagLogger.LogProcessLifecycle("Exited", session.ProcessId, "Confirmed process exit");
                }
                else if (endReason == SessionEndReason.MonitoringError && !session.StopRequested)
                {
                    DiagLogger.LogMonitoringFailure(failureReason ?? "Monitoring error", failureWin32);
                }
                else if (session.StopRequested || endReason == SessionEndReason.UserStopped)
                {
                    DiagLogger.LogProcessLifecycle("Stopped", session.ProcessId, "Monitoring stopped");
                }

                Action testHook = BeforePostFinallyEventsForTest;
                if (testHook != null && isCurrentActiveSession)
                    testHook();

                if (isCurrentActiveSession && !_isDisposed && stateToNotify.HasValue)
                {
                    // Re-filter against _nextSessionId & _activeSessionId so an old exit cannot clobber a newly started session
                    RaiseFinalExitEventsIfNoNewSession(session.Id, stateToNotify.Value, fireGameExited, null);
                }
            }
        }

        private ModuleResult QuerySession(MonitoringSession session, bool loading, out ProcessCheckStatus status, out int processError)
        {
            string stage = loading ? "Startup" : "Runtime";
            status = ProcessCheckStatus.Running;
            processError = 0;
            long start = RuntimeMs(session);
            for (int retry = 0; ; retry++)
            {
                var result = _backend.QueryModule(session.ProcessHandle, session.ProcessId, ExpectedUnityDllFileName);
                long now = RuntimeMs(session);
                if (result.State == ModuleState.Found && retry == 0) return result;
                if (result.State == ModuleState.AccessDenied) session.Denied = true;
                status = _backend.CheckProcessStatus(session.ProcessHandle, out processError);
                bool log = now >= session.NextRecoveryLog;
                if (status != ProcessCheckStatus.Running)
                {
                    result.Log(session.Mode, stage, now, retry, status.ToString(), "Stop");
                    var check = ModuleResult.Fail(status == ProcessCheckStatus.Exited ? ModuleState.Exited : ModuleState.CheckFailed,
                        "WaitForSingleObject", processError);
                    check.Log(session.Mode, stage, now, retry, status.ToString(), "Stop");
                    return check;
                }
                if (retry > 0 && now - start >= 1000 && result.State == ModuleState.Found)
                    result = ModuleResult.Fail(ModuleState.Timeout, result.Api);
                if (result.State == ModuleState.Found)
                {
                    if (log) result.Log(session.Mode, stage, now, retry, "Running", "Revalidate");
                    if (log) session.NextRecoveryLog = now + 30000;
                    return result;
                }
                if (loading && result.State == ModuleState.Absent) return result;
                // A freshly created process can report a successful, empty loader list.
                // A running session or an attachment may never use that as a retry signal.
                bool initializing = loading && !session.Attached && result.State == ModuleState.Empty;
                if ((!initializing && result.State != ModuleState.Transient) || retry == 2 || now - start >= 900)
                {
                    result.Log(session.Mode, stage, now, retry, "Running", "Stop");
                    return result;
                }
                if (log) result.Log(session.Mode, stage, now, retry, "Running", "Retry");
                if (session.StopEvent.WaitOne(75) || session.StopRequested)
                {
                    result.Log(session.Mode, stage, RuntimeMs(session), retry, "Running", "Cancelled");
                    return ModuleResult.Fail(ModuleState.Cancelled, result.Api);
                }
                status = _backend.CheckProcessStatus(session.ProcessHandle, out processError);
                if (status != ProcessCheckStatus.Running)
                {
                    var check = ModuleResult.Fail(status == ProcessCheckStatus.Exited ? ModuleState.Exited : ModuleState.CheckFailed,
                        "WaitForSingleObject", processError);
                    check.Log(session.Mode, stage, RuntimeMs(session), retry, status.ToString(), "Stop");
                    return check;
                }
                if (RuntimeMs(session) - start >= 1000)
                {
                    result.Log(session.Mode, stage, RuntimeMs(session), retry, "Running", "Timeout");
                    return ModuleResult.Fail(ModuleState.Timeout, result.Api, result.Error);
                }
            }
        }

        private bool WaitForUnityModule(
            MonitoringSession session,
            out IntPtr moduleBase,
            out uint moduleSize,
            out ProcessCheckStatus exitStatus,
            out int exitWin32Error)
        {
            moduleBase = IntPtr.Zero;
            moduleSize = 0;
            exitStatus = ProcessCheckStatus.Running;
            exitWin32Error = 0;

            var sw = Stopwatch.StartNew();
            // A newly created process may not yet have a loader list (observed
            // ERROR_PARTIAL_COPY at t=0). Defer the first probe, never retry 299.
            if (session.Files != null && !session.Attached && session.StopEvent.WaitOne(75))
                return false;
            while (!session.StopRequested &&
                   !session.StopEvent.WaitOne(0) &&
                   sw.ElapsedMilliseconds < ModuleWaitTimeoutMs)
            {
                int checkErr;
                ProcessCheckStatus status = _backend.CheckProcessStatus(session.ProcessHandle, out checkErr);
                if (status == ProcessCheckStatus.Exited)
                {
                    exitStatus = ProcessCheckStatus.Exited;
                    return false;
                }
                if (status == ProcessCheckStatus.CheckFailed)
                {
                    exitStatus = ProcessCheckStatus.CheckFailed;
                    exitWin32Error = checkErr;
                    return false;
                }

                var result = QuerySession(session, true, out exitStatus, out exitWin32Error);
                session.LastQuery = result;
                if (result.State == ModuleState.Found)
                {
                    moduleBase = result.Base;
                    moduleSize = result.Size;
                    return true;
                }
                if (result.State != ModuleState.Absent) return false;

                if (session.StopEvent.WaitOne(ModulePollIntervalMs))
                    return false;
            }
            session.LastQuery = ModuleResult.Fail(ModuleState.Timeout, "WaitForUnityModule");
            session.LastQuery.Log(session.Mode, "Startup", RuntimeMs(session), 0, "Running", "Timeout");
            return false;
        }

        private void ReportDisplay(long sessionId, string message, bool isError)
        {
            ReportDisplay(sessionId, message, isError, isError ? StatusSeverity.Error : StatusSeverity.Info);
        }

        private void ReportDisplay(long sessionId, string message, bool isError, StatusSeverity severity)
        {
            lock (_stateLock)
            {
                if (_isDisposed || sessionId == 0 || sessionId != _activeSessionId) return;
                _displayStatus = message;
            }
            RaiseStatusIfSessionActive(sessionId, message, isError, severity);
        }

        internal void RaiseStatusIfSessionActive(long sessionId, string message, bool isError)
        {
            RaiseStatusIfSessionActive(sessionId, message, isError, isError ? StatusSeverity.Error : StatusSeverity.Info);
        }

        internal void RaiseStatusIfSessionActive(long sessionId, string message, bool isError, StatusSeverity severity)
        {
            Action<string, bool> handler = null;
            Action<string, StatusSeverity> structured = null;
            lock (_stateLock)
            {
                if (!_isDisposed && sessionId != 0 && sessionId == _activeSessionId)
                {
                    handler = StatusChanged;
                    structured = StatusReported;
                }
            }

            if (structured != null)
                structured(message, severity);
            if (handler != null)
                handler(message, isError);
        }

        private void RaiseStatus(string message, bool isError)
        {
            Action<string, bool> handler = null;
            Action<string, StatusSeverity> structured = null;
            lock (_stateLock)
            {
                if (!_isDisposed)
                {
                    handler = StatusChanged;
                    structured = StatusReported;
                }
            }

            if (structured != null)
                structured(message, isError ? StatusSeverity.Error : StatusSeverity.Info);
            if (handler != null)
                handler(message, isError);
        }

        private void RaiseStateChanged(EngineState newState)
        {
            Action<EngineState> handler = null;
            lock (_stateLock)
            {
                if (!_isDisposed)
                    handler = StateChanged;
            }

            if (handler != null)
                handler(newState);
        }

        private void RaiseStateChangedIfSessionActive(long sessionId, EngineState expectedState)
        {
            Action<EngineState> handler = null;
            lock (_stateLock)
            {
                if (_isDisposed || sessionId == 0 || sessionId != _activeSessionId || _state != expectedState)
                    return;
                handler = StateChanged;
            }

            if (handler != null)
                handler(expectedState);
        }

        private static string FormatCreateProcessError(int win32Error)
        {
            switch (win32Error)
            {
                case 2:
                case 3:
                    return "启动游戏失败：找不到指定的游戏主程序或目录。";
                case 5:
                case 740:
                    return "启动游戏失败（错误 " + win32Error + "）。" + PermissionHint(win32Error);
                default:
                    return string.Format("启动游戏失败（错误码 {0}），请确认游戏路径正确并已以管理员身份运行。", win32Error);
            }
        }

        private static string FormatMemoryError(string action, int win32Error)
        {
            switch (win32Error)
            {
                case 5:
                case 740:
                    return action + "：权限不足或受系统保护限制（Error " + win32Error + "）。" + PermissionHint(win32Error);
                case 6:
                    return action + "：游戏进程句柄已失效（Error 6）。";
                case 299:
                    return action + "：游戏内存区域不可访问或进程正在退出（Error 299）。";
                default:
                    return string.Format("{0}（Win32 Error {1}）。", action, win32Error);
            }
        }

        internal bool EndFailedManagement(out string key)
        {
            key = null;
            lock (_stateLock)
            {
                if (_isDisposed || _state != EngineState.MonitoringError || _currentSession != null ||
                    (_danglingWorker != null && _danglingWorker.IsAlive)) return false;
                if (_lastTrackedStartTimeUtc.HasValue)
                    key = _lastTrackedPid + "/" + _lastTrackedStartTimeUtc.Value.ToFileTimeUtc();
                CloseTrackedProcessHandleLocked();
                _retrySession = null;
                _lastTrackedPid = 0;
                _lastTrackedStartTimeUtc = null;
                _closeWhenTrackedExits = CloseAfterExit = false;
                _state = EngineState.UserStopped;
            }
            RaiseStateChanged(EngineState.UserStopped);
            return true;
        }

        public bool StopMonitoring()
        {
            string ignored;
            return StopMonitoring(out ignored);
        }

        public bool StopMonitoring(out string recoveryFailure)
        {
            recoveryFailure = null;
            MonitoringSession sessionToStop;
            Thread threadToJoin = null;
            long sessionId = 0;

            lock (_stateLock)
            {
                sessionToStop = _currentSession;
                if (sessionToStop != null)
                {
                    sessionId = sessionToStop.Id;
                    sessionToStop.StopRequested = true;
                    if (sessionToStop.StopEvent != null)
                    {
                        try
                        {
                            sessionToStop.StopEvent.Set();
                        }
                        catch (ObjectDisposedException)
                        {
                            // Session already finished
                        }
                    }
                    threadToJoin = sessionToStop.WorkerThread;
                }
                else if (_danglingWorker != null && _danglingWorker.IsAlive)
                {
                    threadToJoin = _danglingWorker;
                }
            }

            if (threadToJoin == null || threadToJoin == Thread.CurrentThread)
            {
                lock (_stateLock)
                {
                    if (_lastRecoveryFailure != null && _lastRecoverySessionId == (sessionId != 0 ? sessionId : _nextSessionId))
                        recoveryFailure = _lastRecoveryFailure;
                }
                return true;
            }

            bool joined = threadToJoin.Join(JoinTimeoutMs);
            if (joined)
            {
                lock (_stateLock)
                {
                    if (_lastRecoveryFailure != null && _lastRecoverySessionId == (sessionId != 0 ? sessionId : _nextSessionId))
                        recoveryFailure = _lastRecoveryFailure;
                }
                return true;
            }

            // Join timed out: NEVER dispose StopEvent/FpsChangedEvent/ProcessHandle here!
            // Invalidate session ID, detach _currentSession into _danglingWorker, and update state.
            EngineState? stateNotify = null;
            lock (_stateLock)
            {
                if (sessionToStop != null && _currentSession != null && _currentSession.Id == sessionId)
                {
                    _activeSessionId = 0;
                    _currentSession = null;
                    _effectiveFps = 0;
                    _danglingWorker = threadToJoin;
                    _activeFpsRva = 0;

                    if (_isDisposed)
                    {
                        _state = EngineState.Disposing;
                    }
                    else
                    {
                        _state = EngineState.UserStopped;
                        stateNotify = EngineState.UserStopped;
                    }
                }
            }

            DiagLogger.LogWarning("Thread", string.Format("StopMonitoring Join({0}ms) timed out; worker detached.", JoinTimeoutMs));
            if (stateNotify.HasValue && !_isDisposed)
                RaiseStateChanged(stateNotify.Value);

            return false;
        }

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposeOnce, 1) != 0)
                return;

            lock (_stateLock)
            {
                _isDisposed = true;
                _state = EngineState.Disposing;
            }

            StopMonitoring();

            IntPtr trackedHandleToClose;
            lock (_stateLock)
            {
                _retrySession = null;
                trackedHandleToClose = _trackedProcessHandle;
                _trackedProcessHandle = IntPtr.Zero;
                _state = EngineState.Disposed;
                StatusChanged = null;
                StatusReported = null;
                StateChanged = null;
                GameExited = null;
            }

            if (trackedHandleToClose != IntPtr.Zero)
                _backend.CloseProcessHandle(trackedHandleToClose);
        }

        internal static bool ValidateProtectedTarget(string rawGameExePath, string approvedIdentity,
            out LaunchFiles files, out string canonicalExePath, out string gameDir, out uint fpsRva,
            out uint expectedImageSize, out string unityVersion, out bool isVerifiedUnityVersion,
            out bool requiresConfirmation, out string error, IAuthenticodeVerifier verifier = null,
            IBinaryContentInspector inspector = null, Action<string> beforeScan = null)
        {
            files = null;
            gameDir = null;
            fpsRva = expectedImageSize = 0;
            unityVersion = string.Empty;
            isVerifiedUnityVersion = requiresConfirmation = false;
            if (!ValidateGameExecutablePath(rawGameExePath, out canonicalExePath, out error))
                return false;
            gameDir = Path.GetDirectoryName(canonicalExePath);
            string dllPath = Path.Combine(gameDir, ExpectedUnityDllFileName);
            try
            {
                // Caller owns files on every return, including a prompt or partial failure.
                files = LaunchFiles.Open(canonicalExePath, dllPath);
                TargetIdentityInfo exeInfo, dllInfo;
                if (!VerifyLaunchBinariesInternal(rawGameExePath, approvedIdentity != null, verifier ?? files,
                    inspector ?? files, out canonicalExePath, out dllPath, out exeInfo, out dllInfo,
                    out requiresConfirmation, out error, files, approvedIdentity))
                    return false;
                if (beforeScan != null) beforeScan(dllPath);
                if (!files.Scan(out fpsRva, out expectedImageSize, out error))
                    return false;
                unityVersion = !string.IsNullOrEmpty(dllInfo.ProductVersion) ? dllInfo.ProductVersion :
                    (!string.IsNullOrEmpty(dllInfo.FileVersion) ? dllInfo.FileVersion : "未知版本");
                isVerifiedUnityVersion = IsVerifiedUnityVersion(unityVersion);
                return true;
            }
            catch (Exception ex)
            {
                error = "无法确认启动文件身份：" + ex.Message;
                return false;
            }
        }

        internal sealed class Win32ProcessBackend : IProcessBackend
        {
            public static readonly Win32ProcessBackend Instance = new Win32ProcessBackend();

            private Win32ProcessBackend()
            {
            }

            public bool ValidateLaunchTarget(
                string rawGameExePath,
                string approvedIdentity,
                out LaunchFiles files,
                out string canonicalExePath,
                out string gameDir,
                out uint fpsRva,
                out uint expectedImageSize,
                out string unityVersion,
                out bool isVerifiedUnityVersion,
                out bool requiresConfirmation,
                out string error)
            {
                return ValidateProtectedTarget(rawGameExePath, approvedIdentity, out files, out canonicalExePath, out gameDir,
                    out fpsRva, out expectedImageSize, out unityVersion, out isVerifiedUnityVersion, out requiresConfirmation, out error);
            }

            public RunningInstanceCheckResult CheckGameAlreadyRunning(string canonicalExePath, out string reason)
            {
                reason = null;

                string selected;
                if (!ValidateGameExecutablePath(canonicalExePath, out selected, out reason))
                    return RunningInstanceCheckResult.CheckFailed;
                string procName = Path.GetFileNameWithoutExtension(selected);
                Process[] processes;
                try
                {
                    processes = Process.GetProcessesByName(procName);
                }
                catch (Exception ex)
                {
                    DiagLogger.LogException("Process", "GetProcessesByName", ex);
                    reason = "无法枚举系统运行进程以确认是否已有游戏实例，为避免重复启动已中止：" + ex.Message;
                    return RunningInstanceCheckResult.CheckFailed;
                }

                if (processes == null || processes.Length == 0)
                    return RunningInstanceCheckResult.NotRunning;

                try
                {
                    for (int i = 0; i < processes.Length; i++)
                    {
                        Process proc = processes[i];
                        if (proc == null)
                            continue;

                        try
                        {
                            if (proc.HasExited)
                                continue;

                            var name = new StringBuilder(32768);
                            int count = name.Capacity;
                            using (var handle = NativeMethods.OpenProcess(0x1000, false, (uint)proc.Id))
                            {
                                if (handle.IsInvalid || !NativeMethods.QueryProcessImageName(handle, 0, name, ref count))
                                {
                                    if (proc.HasExited) continue;
                                    reason = "无法确认同名进程的实际映像路径，请检查进程权限。";
                                    return RunningInstanceCheckResult.CheckFailed;
                                }
                            }
                            string candidate = name.ToString();
                            if (!SameExecutable(selected, candidate)) continue;
                            reason = string.Format("所选游戏已在运行 (PID: {0})，请先关闭该实例。", proc.Id);
                            return RunningInstanceCheckResult.AlreadyRunning;
                        }
                        catch (Win32Exception)
                        {
                            reason = "无法确认同名进程身份，已中止启动。";
                            return RunningInstanceCheckResult.CheckFailed;
                        }
                        catch (UnauthorizedAccessException)
                        {
                            reason = "没有权限核对同名进程的文件标识，已中止启动。";
                            return RunningInstanceCheckResult.CheckFailed;
                        }
                        catch (IOException)
                        {
                            reason = "无法核对同名进程的文件标识，已中止启动。";
                            return RunningInstanceCheckResult.CheckFailed;
                        }
                        catch (InvalidOperationException)
                        {
                            // Process exited during inspection
                        }
                    }
                }
                finally
                {
                    for (int i = 0; i < processes.Length; i++)
                    {
                        if (processes[i] != null)
                            processes[i].Dispose();
                    }
                }

                return RunningInstanceCheckResult.NotRunning;
            }

            internal static bool SameExecutable(string selected, string candidate)
            {
                using (var left = File.Open(selected, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                using (var right = File.Open(candidate, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                    return LaunchFiles.SameFile(left, right);
            }

            public bool CreateProcess(
                string canonicalExePath,
                string commandLine,
                string workingDir,
                out IntPtr processHandle,
                out uint processId,
                out DateTime? processStartTimeUtc,
                out int startTimeWin32Error,
                out int win32Error,
                out string error)
            {
                processHandle = IntPtr.Zero;
                processId = 0;
                processStartTimeUtc = null;
                startTimeWin32Error = 0;
                win32Error = 0;
                error = null;

                var si = new NativeMethods.STARTUPINFO();
                si.cb = (uint)Marshal.SizeOf(typeof(NativeMethods.STARTUPINFO));
                NativeMethods.PROCESS_INFORMATION pi;

                var cmdBuilder = new StringBuilder(commandLine);
                bool created = NativeMethods.CreateProcessW(
                    canonicalExePath,
                    cmdBuilder,
                    IntPtr.Zero,
                    IntPtr.Zero,
                    false,
                    0,
                    IntPtr.Zero,
                    workingDir,
                    ref si,
                    out pi);

                if (!created)
                {
                    win32Error = Marshal.GetLastWin32Error();
                    error = FormatCreateProcessError(win32Error);
                    return false;
                }

                if (pi.hThread != IntPtr.Zero)
                    NativeMethods.CloseHandle(pi.hThread);

                if (pi.hProcess == IntPtr.Zero)
                {
                    error = "未能获取有效的游戏进程句柄。";
                    return false;
                }

                processHandle = pi.hProcess;
                processId = pi.dwProcessId;

                long creationTime, exitTime, kernelTime, userTime;
                if (NativeMethods.GetProcessTimes(pi.hProcess, out creationTime, out exitTime, out kernelTime, out userTime))
                {
                    try
                    {
                        processStartTimeUtc = DateTime.FromFileTimeUtc(creationTime);
                    }
                    catch (ArgumentOutOfRangeException)
                    {
                        processStartTimeUtc = null;
                    }
                }
                else
                {
                    startTimeWin32Error = Marshal.GetLastWin32Error();
                    processStartTimeUtc = null;
                }

                return true;
            }

            public ProcessCheckStatus CheckProcessStatus(IntPtr processHandle, out int win32Error)
            {
                if (processHandle == IntPtr.Zero)
                {
                    win32Error = NativeMethods.ERROR_INVALID_HANDLE;
                    return ProcessCheckStatus.CheckFailed;
                }

                uint waitRes = NativeMethods.WaitForSingleObject(processHandle, 0);
                int lastErr = waitRes == NativeMethods.WAIT_FAILED ? Marshal.GetLastWin32Error() : 0;
                return InterpretWaitResult(waitRes, lastErr, out win32Error);
            }

            public ModuleResult QueryModule(IntPtr processHandle, uint processId, string moduleName)
            {
                return ModuleQuery.SystemQuery.Query(processHandle, processId, moduleName);
            }

            public bool ReadMemory(
                IntPtr processHandle,
                IntPtr address,
                byte[] buffer,
                int size,
                out int bytesRead,
                out int win32Error)
            {
                IntPtr readPtr;
                bool ok = NativeMethods.ReadProcessMemory(processHandle, address, buffer, size, out readPtr);
                win32Error = ok ? 0 : Marshal.GetLastWin32Error();
                long readCount = readPtr.ToInt64();
                bytesRead = (readCount >= 0 && readCount <= int.MaxValue) ? (int)readCount : 0;
                return ok;
            }

            public bool WriteMemory(
                IntPtr processHandle,
                IntPtr address,
                byte[] buffer,
                int size,
                out int bytesWritten,
                out int win32Error)
            {
                IntPtr writtenPtr;
                bool ok = NativeMethods.WriteProcessMemory(processHandle, address, buffer, size, out writtenPtr);
                win32Error = ok ? 0 : Marshal.GetLastWin32Error();
                long writtenCount = writtenPtr.ToInt64();
                bytesWritten = (writtenCount >= 0 && writtenCount <= int.MaxValue) ? (int)writtenCount : 0;
                return ok;
            }

            public void CloseProcessHandle(IntPtr processHandle)
            {
                if (processHandle != IntPtr.Zero)
                    NativeMethods.CloseHandle(processHandle);
            }

            public ProcessCheckStatus CheckProcessStatusByPid(uint processId, DateTime? expectedStartTimeUtc, out int win32Error)
            {
                win32Error = 0;

                // Strictly forbid PID-only fallback when StartTimeUtc is unavailable
                if (processId == 0 || !expectedStartTimeUtc.HasValue)
                    return ProcessCheckStatus.CheckFailed;

                try
                {
                    using (Process proc = Process.GetProcessById(unchecked((int)processId)))
                    {
                        if (proc.HasExited)
                            return ProcessCheckStatus.Exited;

                        DateTime actualStartUtc = proc.StartTime.ToUniversalTime();
                        double diffSeconds = Math.Abs((actualStartUtc - expectedStartTimeUtc.Value).TotalSeconds);
                        if (diffSeconds > 2.0)
                        {
                            // PID was reused by a different process -> original game process has exited
                            return ProcessCheckStatus.Exited;
                        }

                        return ProcessCheckStatus.Running;
                    }
                }
                catch (ArgumentException)
                {
                    // Process with this PID no longer exists
                    return ProcessCheckStatus.Exited;
                }
                catch (InvalidOperationException)
                {
                    // Process exited during inspection
                    return ProcessCheckStatus.Exited;
                }
                catch (Win32Exception ex)
                {
                    win32Error = ex.NativeErrorCode;
                    return ProcessCheckStatus.CheckFailed;
                }
            }
        }
    }
}
