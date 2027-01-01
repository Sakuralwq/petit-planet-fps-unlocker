pub(crate) mod trace;
use std::fs::File;
use std::os::windows::io::AsRawHandle;
use std::path::Path;
use std::ptr::{null, null_mut};
use std::sync::atomic::{AtomicBool, AtomicI32, AtomicU32, Ordering};
use std::sync::{Arc, Mutex};
use std::thread::{self, JoinHandle};
use std::time::Instant;
use trace::Trace;

use pp_core::cmdline::try_build_command_line;
use pp_core::config::AppConfig;
use pp_core::occlusion::limit_fps;
use pp_core::pe::{
    EXPECTED_INITIAL_TARGET_FRAME_RATE, SANE_MAX_READ_FPS, is_verified_unity_version,
    resolve_fps_rva_from_source, try_compute_target_address,
};
use pp_core::state::{
    EngineState, GameCandidate, ModuleResult, ModuleState, ProcessCheckStatus,
    RunningInstanceCheckResult, StatusSeverity, WindowMode, WindowVisibility,
    interpret_wait_result,
};
use pp_core::trust::{
    AuthenticodeTrustStatus, EXPECTED_EXE_PUBLISHERS, EXPECTED_UNITY_DLL_PUBLISHERS,
    TargetIdentityInfo, classify_trust_result, format_confirmable_trust_prompt,
    format_hard_rejected_trust_error, is_user_confirmable_trust_status, normalize_publisher_name,
    permission_hint,
};
use windows_sys::Win32::Foundation::{
    ERROR_ACCESS_DENIED, ERROR_INVALID_HANDLE, HANDLE, WAIT_FAILED, WAIT_OBJECT_0,
};
use windows_sys::Win32::System::Diagnostics::Debug::{ReadProcessMemory, WriteProcessMemory};
use windows_sys::Win32::System::Threading::{
    CREATE_SUSPENDED, CreateEventW, CreateProcessW, OpenProcess, PROCESS_INFORMATION,
    PROCESS_QUERY_LIMITED_INFORMATION, ResumeThread, STARTUPINFOW, SetEvent, TerminateProcess,
    WaitForMultipleObjects, WaitForSingleObject,
};

use crate::crypto::{AuthenticodeRawResult, read_auxiliary_file_version_info};
use crate::discovery;
use crate::display::{self, DisplayManager};
use crate::fps_agent::{self, HostAgent};
use crate::launch_files::{FileByteSource, LaunchFiles};
use crate::logger;
use crate::module_query;
use crate::probe;
use crate::util::{OwnedHandle, last_win32_error, redact_sensitive_paths, to_wide_null};
use crate::visibility::WindowVisibilityTracker;
use trace::ProbeEnv;

const DEFAULT_MODULE_WAIT_TIMEOUT_MS: u64 = 60_000;
const DEFAULT_MODULE_POLL_INTERVAL_MS: u32 = 250;
const DEFAULT_FPS_POLL_INTERVAL_MS: u32 = 1000;
const DEFAULT_JOIN_TIMEOUT_MS: u64 = 3000;
const DEFAULT_MAX_CONSECUTIVE_READ_ERRORS: u32 = 30;
const DEFAULT_MAX_CONSECUTIVE_INVALID_VALUES: u32 = 15;
/// F4: three consecutive failed IPC/agent rounds (each bounded by the 500 ms host IPC timeout)
/// are required before declaring the agent lost and falling back to the external route.
const AGENT_CONSECUTIVE_FAILURE_LIMIT: u32 = 3;
/// F4: while the agent reports WAITING, retry Apply on a 500 ms cadence with no total deadline.
const AGENT_WAITING_RETRY_INTERVAL_MS: u32 = 500;

/// Single source of truth for whether the current launch/attach request opts into the in-process
/// FPS agent. A false value guarantees no agent preparation/injection is attempted.
pub fn fps_agent_requested(options: Option<&AppConfig>) -> bool {
    options.is_some_and(|o| o.fps_agent)
}

#[cfg(test)]
thread_local! {
    static AGENT_PREPARE_CALLS: std::cell::Cell<u32> = const { std::cell::Cell::new(0) };
}

fn prepare_agent_for_options(
    embedded_agent: bool,
    options: Option<&AppConfig>,
) -> Result<Option<fps_agent::PreparedAgent>, String> {
    if !fps_agent_requested(options) {
        return Ok(None);
    }
    #[cfg(test)]
    AGENT_PREPARE_CALLS.with(|c| c.set(c.get() + 1));
    fps_agent::prepare(embedded_agent).map(Some)
}

/// Connection/fallback policy for attach mode. Existing-pipe connection is tried first (the pipe
/// server PID must be the game PID); on any failure injection is attempted at most once. Every
/// failure returns an explicit Warning string and leaves `agent` None so the caller uses the
/// external route — never a silent success or a retry loop.
fn connect_attach_agent(
    pid: u32,
    created: i64,
    embedded_agent: bool,
    request_options: Option<&AppConfig>,
) -> (Option<HostAgent>, Option<String>) {
    if !fps_agent_requested(request_options) {
        return (None, None);
    }
    let mut agent = None;
    let mut warning = None;
    match HostAgent::connect_existing(pid, created as u64, 150) {
        Ok(existing) => {
            // G1: an agent from a previous host session is already loaded in the game. Transfer
            // ownership unconditionally via the verified init export (no pipe command, no
            // weakening of the client-PID check); fail-closed to external if transfer fails.
            drop(existing);
            let result = match prepare_agent_for_options(embedded_agent, request_options) {
                Ok(Some(plan)) => HostAgent::reinit_existing(pid, created, 150, &plan),
                Ok(None) => Err("内置帧率代理未启用".to_string()),
                Err(e) => Err(e),
            };
            match result {
                Ok(host) => agent = Some(host),
                Err(e) => {
                    warning = Some(format!(
                        "内置帧率代理重接管失败，已回退外部监控（不会重试注入）：{e}"
                    ));
                }
            }
        }
        Err(_) => {
            let result = match prepare_agent_for_options(embedded_agent, request_options) {
                Ok(Some(plan)) => HostAgent::connect_running(pid, created, &plan),
                Ok(None) => Err("内置帧率代理未启用".to_string()),
                Err(e) => Err(e),
            };
            match result {
                Ok(connected) => agent = Some(connected),
                Err(e) => {
                    warning = Some(format!(
                        "本次会话无法启用内置帧率代理（需由工具启动游戏）；已回退外部监控：{e}"
                    ));
                }
            }
        }
    }
    (agent, warning)
}

/// Standard-edition-only launch extensions (launch coordination, session status, policy overrides).
/// Lite never supplies hooks: these are plain generic plumbing with no multi-instance
/// identifiers, paths, logging or host implementation linked into it. Implementations live in
/// the standard-only `pp-multi-host` crate.
pub trait LaunchHooks {
    /// Allow launching while other local clients already exist (opt-in multi-account mode only).
    fn allow_existing_instance(&self) -> bool;
    /// Whether this session may mutate shared display/window/priority state. Legacy = true.
    fn allow_display_changes(&self) -> bool;
    /// Called while the freshly created child is still suspended.
    fn prepare_suspended(
        &self,
        process: HANDLE,
        pid: u32,
        cancelled: &dyn Fn() -> bool,
    ) -> Result<(), String>;
    /// Called immediately after ResumeThread. Must confirm the launch gate or return error.
    fn after_resume(
        &self,
        process: HANDLE,
        pid: u32,
        cancelled: &dyn Fn() -> bool,
    ) -> Result<(), String>;
}

pub struct ValidatedTarget {
    pub files: LaunchFiles,
    pub canonical_exe_path: String,
    pub game_dir: String,
    pub fps_rva: u32,
    pub expected_image_size: u32,
    pub unity_version: String,
    pub is_verified_unity: bool,
}

pub enum TargetValidationFailure {
    NeedsConfirmation {
        prompt_identity: String,
        message: String,
    },
    Rejected(String),
}

fn verify_binary_authenticode_only(
    raw: &AuthenticodeRawResult,
    validated_path: &str,
    display_name: &str,
    expected_publishers: &[&str],
    user_confirmed: bool,
) -> (bool, bool, TargetIdentityInfo, Option<String>) {
    let mut info = TargetIdentityInfo {
        canonical_exe_path: validated_path.to_string(),
        trust_status_code: raw.trust_hr,
        trust_win32_last_error: raw.last_win32_error,
        signer_common_name: raw.signer_cn.clone(),
        signer_subject: raw.signer_subject.clone(),
        trust_classification: Some(AuthenticodeTrustStatus::VerificationError),
        ..TargetIdentityInfo::default()
    };

    if !raw.call_ok {
        let err =
            format!("对 {display_name} 调用系统数字签名校验 (WinVerifyTrust) 失败，已拒绝启动。");
        logger::log_error("Identity", &err, 0);
        return (false, false, info, Some(err));
    }

    let (classification, is_hard_reject) = classify_trust_result(
        raw.trust_hr,
        raw.last_win32_error,
        &raw.signer_cn,
        expected_publishers,
    );
    info.trust_classification = Some(classification);
    info.is_signed = classification != AuthenticodeTrustStatus::Unsigned;
    info.is_trust_verified = matches!(
        classification,
        AuthenticodeTrustStatus::ValidExpectedPublisher
            | AuthenticodeTrustStatus::ValidOtherPublisher
    );
    info.is_publisher_verified = classification == AuthenticodeTrustStatus::ValidExpectedPublisher;

    if classification == AuthenticodeTrustStatus::ValidExpectedPublisher {
        logger::log_info(
            "Identity",
            &format!(
                "{display_name} Authenticode verified (Publisher={}).",
                normalize_publisher_name(&raw.signer_cn)
            ),
        );
        return (true, false, info, None);
    }

    if is_hard_reject || !is_user_confirmable_trust_status(classification) {
        let err = format_hard_rejected_trust_error(
            display_name,
            classification,
            raw.trust_hr,
            raw.last_win32_error,
        );
        logger::log_error("Identity", &err, raw.trust_hr);
        return (false, false, info, Some(err));
    }

    if !user_confirmed {
        let err = format_confirmable_trust_prompt(
            display_name,
            classification,
            &raw.signer_cn,
            expected_publishers,
            raw.trust_hr,
        );
        logger::log_warning(
            "Identity",
            &format!(
                "{display_name} requires user confirmation (Status={}, HR=0x{:08X}).",
                classification.as_str(),
                raw.trust_hr as u32
            ),
        );
        return (false, true, info, Some(err));
    }

    logger::log_warning(
        "Identity",
        &format!(
            "User confirmed launch despite {display_name} Authenticode status={} (HR=0x{:08X}).",
            classification.as_str(),
            raw.trust_hr as u32
        ),
    );
    (true, false, info, None)
}

pub fn validate_protected_target(
    raw_game_exe_path: &str,
    approved_identity: Option<&str>,
) -> Result<ValidatedTarget, TargetValidationFailure> {
    let canonical_exe_path = discovery::validate_game_executable_path(raw_game_exe_path)
        .map_err(TargetValidationFailure::Rejected)?;
    let game_dir = Path::new(&canonical_exe_path)
        .parent()
        .map(|p| p.to_string_lossy().into_owned())
        .ok_or_else(|| TargetValidationFailure::Rejected("无法解析游戏所在根目录。".to_string()))?;
    let raw_dll_path = format!(r"{game_dir}\{}", pp_core::EXPECTED_UNITY_DLL_NAME);
    let canonical_dll_path = discovery::validate_unity_player_path(&raw_dll_path)
        .map_err(TargetValidationFailure::Rejected)?;

    let mut files = LaunchFiles::open(&canonical_exe_path, &canonical_dll_path)
        .map_err(|e| TargetValidationFailure::Rejected(format!("无法确认启动文件身份：{e}")))?;

    let user_confirmed = approved_identity.is_some();

    // Independent Authenticode verification on PetitPlanet.exe BEFORE PE/FVI
    let exe_raw = files
        .verify_exe_authenticode()
        .map_err(TargetValidationFailure::Rejected)?;
    let (exe_ok, exe_confirm, mut exe_info, exe_err) = verify_binary_authenticode_only(
        &exe_raw,
        &canonical_exe_path,
        pp_core::DEFAULT_GAME_EXE_NAME,
        EXPECTED_EXE_PUBLISHERS,
        user_confirmed,
    );
    if !exe_ok && !exe_confirm {
        return Err(TargetValidationFailure::Rejected(
            exe_err.unwrap_or_else(|| "EXE 签名校验失败。".to_string()),
        ));
    }

    // Independent Authenticode verification on UnityPlayer.dll BEFORE PE/FVI
    let dll_raw = files
        .verify_dll_authenticode()
        .map_err(TargetValidationFailure::Rejected)?;
    let (dll_ok, dll_confirm, mut dll_info, dll_err) = verify_binary_authenticode_only(
        &dll_raw,
        &canonical_dll_path,
        pp_core::EXPECTED_UNITY_DLL_NAME,
        EXPECTED_UNITY_DLL_PUBLISHERS,
        user_confirmed,
    );
    if !dll_ok && !dll_confirm {
        return Err(TargetValidationFailure::Rejected(
            dll_err.unwrap_or_else(|| "UnityPlayer.dll 签名校验失败。".to_string()),
        ));
    }

    // B5: Always record verified Authenticode metadata on the pinned FILE_SHARE_READ handles.
    // Compute full SHA-256 immediately whenever confirmation or retry identity comparison is needed;
    // on normal trusted sessions (`!exe_confirm && !dll_confirm && approved_identity.is_none()`),
    // defer SHA-256 until `MonitoringError` while both FILE_SHARE_READ handles stay continuously pinned,
    // preserving 100% identical full SHA-256 security semantics while eliminating ~35 MB I/O on normal
    // discovery scans and trusted launches.
    files.record_trust_metadata(&exe_info, &dll_info);
    if exe_confirm || dll_confirm || approved_identity.is_some() {
        files
            .ensure_identity()
            .map_err(TargetValidationFailure::Rejected)?;
    }
    if let Some(approved) = approved_identity
        && approved != files.identity
    {
        return Err(TargetValidationFailure::Rejected(
            "文件或签名状态自上次确认后已变化，请重新开始。".to_string(),
        ));
    }

    if exe_confirm || dll_confirm {
        let mut msg = match (exe_confirm, dll_confirm) {
            (true, true) => format!(
                "{}\n{}",
                exe_err.unwrap_or_default(),
                dll_err.unwrap_or_default()
            ),
            (true, false) => exe_err.unwrap_or_default(),
            (false, true) => dll_err.unwrap_or_default(),
            _ => String::new(),
        };
        msg.push_str("\n\n");
        msg.push_str(&files.display_identity);
        return Err(TargetValidationFailure::NeedsConfirmation {
            prompt_identity: files.identity.clone(),
            message: msg,
        });
    }

    // Only after BOTH binaries pass Authenticode policy: PE32+ x64 + auxiliary FVI + signature scan
    files
        .verify_exe_pe64()
        .map_err(TargetValidationFailure::Rejected)?;
    files.read_exe_fvi(&mut exe_info);
    files
        .verify_dll_pe64()
        .map_err(TargetValidationFailure::Rejected)?;
    files.read_dll_fvi(&mut dll_info);

    let (fps_rva, expected_image_size) = files.scan().map_err(TargetValidationFailure::Rejected)?;
    let unity_version = if !dll_info.product_version.is_empty() {
        dll_info.product_version.clone()
    } else if !dll_info.file_version.is_empty() {
        dll_info.file_version.clone()
    } else {
        "未知版本".to_string()
    };
    let is_verified_unity = is_verified_unity_version(&unity_version);

    Ok(ValidatedTarget {
        files,
        canonical_exe_path,
        game_dir,
        fps_rva,
        expected_image_size,
        unity_version,
        is_verified_unity,
    })
}

/// UI preview helper matching `SessionCommands.DescribeEngine`. Returns `(message, severity)` where 0=ok, 1=warn, 2=err.
pub fn describe_engine(game_path: &str) -> (String, i32) {
    let full = match discovery::validate_game_executable_path(game_path) {
        Ok(p) => p,
        Err(e) => return (format!("引擎信息：{}", redact_sensitive_paths(&e)), 2),
    };
    let Some(dir) = Path::new(&full).parent() else {
        return ("引擎信息：无法解析游戏目录。".to_string(), 2);
    };
    let dll_path = dir.join(pp_core::EXPECTED_UNITY_DLL_NAME);
    let dll_str = dll_path.to_string_lossy().into_owned();
    if !dll_path.is_file() {
        return (
            "引擎信息：未找到 UnityPlayer.dll，请确认所选路径位于游戏根目录。".to_string(),
            2,
        );
    }
    let mut info = TargetIdentityInfo::default();
    read_auxiliary_file_version_info(&dll_str, &mut info);
    let unity_ver = if !info.product_version.is_empty() {
        info.product_version
    } else if !info.file_version.is_empty() {
        info.file_version
    } else {
        "未知版本".to_string()
    };
    let registered = is_verified_unity_version(&unity_ver);

    let mut file = match File::open(&dll_path) {
        Ok(f) => f,
        Err(e) => {
            let msg = format!("读取 UnityPlayer.dll 失败：{e}");
            logger::log_unity_inspection(&unity_ver, registered, false, 0, Some(&msg));
            return (format!("引擎信息：{}", redact_sensitive_paths(&msg)), 2);
        }
    };
    let mut src = match FileByteSource::new(&mut file) {
        Ok(s) => s,
        Err(e) => {
            let msg = format!("读取 UnityPlayer.dll 失败：{e}");
            logger::log_unity_inspection(&unity_ver, registered, false, 0, Some(&msg));
            return (format!("引擎信息：{}", redact_sensitive_paths(&msg)), 2);
        }
    };
    match resolve_fps_rva_from_source(&mut src) {
        Ok(scan) => {
            logger::log_unity_inspection(&unity_ver, registered, true, scan.fps_rva, None);
            let sev = if registered { 0 } else { 1 };
            let tag = if registered {
                "已登记版本"
            } else {
                "未登记版本"
            };
            (
                format!(
                    "引擎信息：Unity {}（{}）| 特征码已就绪 (RVA: 0x{:X})",
                    unity_ver, tag, scan.fps_rva
                ),
                sev,
            )
        }
        Err(e) => {
            logger::log_unity_inspection(&unity_ver, registered, false, 0, Some(&e));
            (format!("引擎信息：{}", redact_sensitive_paths(&e)), 2)
        }
    }
}

pub trait EngineEventSink: Send + Sync + 'static {
    fn on_state_changed(&self, state: EngineState);
    fn on_status_reported(&self, message: &str, severity: StatusSeverity, generation: u64);
    fn on_game_exited(&self);
}

#[derive(Debug, Clone)]
pub struct EngineSnapshot {
    pub state: EngineState,
    pub is_running: bool,
    pub is_initialized: bool,
    pub is_attached: bool,
    pub can_retry: bool,
    pub close_after_exit: bool,
    pub active_pid: u32,
    pub active_fps_rva: u32,
    pub target_fps: i32,
    pub effective_fps: i32,
    pub session_background_fps: i32,
    pub visibility_state: WindowVisibility,
    pub session_generation: u64,
    pub display_status: Option<String>,
    pub active_game_key: Option<String>,
}

#[derive(Clone)]
struct RetryMeta {
    game_path: String,
    identity: String,
    fps_rva: u32,
    expected_image_size: u32,
    options: Option<AppConfig>,
    attached: bool,
    automatic: bool,
    process_id: u32,
    process_created: i64,
    apply_display_settings: bool,
}

#[repr(u32)]
#[derive(Clone, Copy, Debug, PartialEq, Eq)]
pub enum CloseResult {
    Unknown = 0,
    Confirmed = 1,
    Requested = 2,
    Failed = 3,
}

struct ActiveSessionControl {
    process: Arc<OwnedHandle>,
    id: u64,
    stop_event: Arc<OwnedHandle>,
    fps_changed_event: Arc<OwnedHandle>,
    stop_requested: Arc<AtomicBool>,
    process_id: u32,
    process_created: i64,
    attached: bool,
    options: Option<AppConfig>,
    worker: Option<JoinHandle<()>>,
    visibility_state: Arc<AtomicU32>,
}

struct EngineInner {
    state: EngineState,
    is_disposed: bool,
    next_session_id: u64,
    active_session_id: u64,
    active_fps_rva: u32,
    close_after_exit: bool,
    close_when_tracked_exits: bool,
    display_status: Option<String>,
    last_recovery_failure: Option<String>,
    last_recovery_session_id: u64,
    last_priority_warning: Option<String>,
    last_priority_session_id: u64,
    current: Option<ActiveSessionControl>,
    dangling_worker: Option<JoinHandle<()>>,
    tracked_handle: Option<Arc<OwnedHandle>>,
    tracked_owned: bool,
    close_requested: bool,
    restoration: (u64, u32),
    last_tracked_pid: u32,
    last_tracked_created: Option<i64>,
    retry_meta: Option<RetryMeta>,
    edition: &'static str,
    embedded_agent: bool,
    hud_enabled: bool,
    multi_enabled: bool,
}

impl EngineInner {
    fn new() -> Self {
        Self {
            state: EngineState::Idle,
            is_disposed: false,
            next_session_id: 0,
            active_session_id: 0,
            active_fps_rva: 0,
            close_after_exit: false,
            close_when_tracked_exits: false,
            display_status: None,
            last_recovery_failure: None,
            last_recovery_session_id: 0,
            last_priority_warning: None,
            last_priority_session_id: 0,
            current: None,
            dangling_worker: None,
            tracked_handle: None,
            tracked_owned: false,
            close_requested: false,
            restoration: (0, 0),
            last_tracked_pid: 0,
            last_tracked_created: None,
            retry_meta: None,
            edition: "Standard",
            embedded_agent: false,
            hud_enabled: false,
            multi_enabled: false,
        }
    }

    fn is_worker_running(&self) -> bool {
        // `self.current` stays `Some` until the worker exits (or is detached to `dangling_worker`
        // on timeout), so `stop_monitoring()` taking `cur.worker` never falsely clears `is_running`.
        self.current.is_some()
            || self
                .dangling_worker
                .as_ref()
                .is_some_and(|h| !h.is_finished())
    }
}

pub struct FpsUnlockerEngine {
    stop_lock: Mutex<()>,
    inner: Arc<Mutex<EngineInner>>,
    target_fps: Arc<AtomicI32>,
    effective_fps: Arc<AtomicI32>,
    sink: Arc<dyn EngineEventSink>,
}

struct NoopSink;
impl EngineEventSink for NoopSink {
    fn on_state_changed(&self, _: EngineState) {}
    fn on_status_reported(&self, _: &str, _: StatusSeverity, _: u64) {}
    fn on_game_exited(&self) {}
}

struct WorkerArgs {
    session_id: u64,
    stop_event: Arc<OwnedHandle>,
    fps_changed_event: Arc<OwnedHandle>,
    stop_requested: Arc<AtomicBool>,
    visibility_state: Arc<AtomicU32>,
    process_handle: Arc<OwnedHandle>,
    process_id: u32,
    process_created: Option<i64>,
    start_time_err: i32,
    files: LaunchFiles,
    game_path: String,
    identity: String,
    fps_rva: u32,
    expected_image_size: u32,
    options: Option<AppConfig>,
    attached: bool,
    automatic: bool,
    apply_display_settings: bool,
    agent: Option<HostAgent>,
    probe_env: ProbeEnv,
}

#[derive(Clone, Copy, PartialEq, Eq)]
enum SessionEndReason {
    ConfirmedGameExit,
    UserStopped,
    MonitoringError,
}

impl EngineInner {
    // Called under the generation lock. Publish a terminal state only for this worker.
    fn finish_session(
        &mut self,
        generation: u64,
        effective: &AtomicI32,
        reason: SessionEndReason,
        auto_close: bool,
    ) -> (bool, Option<EngineState>, bool) {
        if self.active_session_id != generation || generation == 0 {
            return (false, None, false);
        }
        self.current = None;
        self.active_session_id = 0;
        self.active_fps_rva = 0;
        effective.store(0, Ordering::Release);
        if self.is_disposed {
            self.state = EngineState::Disposed;
            return (true, None, false);
        }
        self.state = match reason {
            SessionEndReason::UserStopped => EngineState::UserStopped,
            SessionEndReason::ConfirmedGameExit => {
                self.tracked_handle = None;
                self.retry_meta = None;
                self.last_tracked_pid = 0;
                self.last_tracked_created = None;
                self.close_after_exit = auto_close;
                EngineState::GameExited
            }
            SessionEndReason::MonitoringError => {
                self.retry_meta = None;
                self.tracked_handle = None;
                self.close_when_tracked_exits = auto_close;
                EngineState::MonitoringError
            }
        };
        (
            true,
            Some(self.state),
            self.state == EngineState::GameExited,
        )
    }
}

impl SessionEndReason {
    fn resolve(self, denied: bool, error: i32, stopped: bool) -> Self {
        if self == Self::ConfirmedGameExit {
            self
        } else if denied || error == 5 {
            Self::MonitoringError
        } else if stopped {
            Self::UserStopped
        } else {
            self
        }
    }
    fn retryable(self, denied: bool, error: i32, invalid: bool) -> bool {
        self == Self::MonitoringError && !denied && error != 5 && !invalid
    }
}

impl FpsUnlockerEngine {
    pub fn new(sink: Option<Arc<dyn EngineEventSink>>) -> Self {
        Self {
            stop_lock: Mutex::new(()),
            inner: Arc::new(Mutex::new(EngineInner::new())),
            target_fps: Arc::new(AtomicI32::new(pp_core::config::DEFAULT_FPS)),
            effective_fps: Arc::new(AtomicI32::new(0)),
            sink: sink.unwrap_or_else(|| Arc::new(NoopSink)),
        }
    }

    pub fn target_fps(&self) -> i32 {
        self.target_fps.load(Ordering::Acquire)
    }

    /// Runtime facts reused by the read-only probe: edition, agent delivery mode, and whether
    /// HUD / multi-instance are active for this launch. No new telemetry is collected here.
    pub fn set_runtime_context(
        &self,
        edition: &'static str,
        embedded_agent: bool,
        hud_enabled: bool,
        multi_enabled: bool,
    ) {
        let mut g = self.inner.lock().unwrap_or_else(|e| e.into_inner());
        g.edition = edition;
        g.embedded_agent = embedded_agent;
        g.hud_enabled = hud_enabled;
        g.multi_enabled = multi_enabled;
    }

    pub fn set_target_fps(&self, value: i32) {
        let clamped = AppConfig::clamp_fps(value);
        let prev = self.target_fps.swap(clamped, Ordering::AcqRel);
        if prev != clamped {
            let guard = self.inner.lock().unwrap_or_else(|e| e.into_inner());
            if !guard.is_disposed
                && let Some(ref cur) = guard.current
            {
                // SAFETY: Signals auto-reset wake event owned by active session.
                unsafe {
                    SetEvent(cur.fps_changed_event.raw());
                }
            }
        }
    }

    pub fn snapshot(&self) -> EngineSnapshot {
        self.snapshot_with_text(true)
    }

    pub fn snapshot_with_text(&self, include_text: bool) -> EngineSnapshot {
        self.read_snapshot(include_text, include_text)
    }

    pub fn display_snapshot(&self) -> EngineSnapshot {
        self.read_snapshot(true, false)
    }

    pub fn session_generation(&self) -> u64 {
        self.inner
            .lock()
            .unwrap_or_else(|e| e.into_inner())
            .next_session_id
    }

    fn read_snapshot(&self, include_text: bool, include_key: bool) -> EngineSnapshot {
        let g = self.inner.lock().unwrap_or_else(|e| e.into_inner());
        let is_running = g.is_worker_running();
        let active_pid = g.current.as_ref().map(|c| c.process_id).unwrap_or(0);
        let is_attached = g.current.as_ref().is_some_and(|c| c.attached);
        let session_background_fps = g
            .current
            .as_ref()
            .and_then(|c| c.options.as_ref())
            .filter(|o| o.reduce_background)
            .map(|o| o.background_fps)
            .unwrap_or(0);
        let vis_raw = g
            .current
            .as_ref()
            .map(|c| c.visibility_state.load(Ordering::Acquire))
            .unwrap_or(0);
        let visibility_state = match vis_raw {
            1 => WindowVisibility::Visible,
            2 => WindowVisibility::NotVisible,
            _ => WindowVisibility::Unknown,
        };
        let active_game_key = g.current.as_ref().and_then(|c| {
            if include_key && c.process_created > 0 {
                Some(format!("{}/{}", c.process_id, c.process_created))
            } else {
                None
            }
        });
        let can_retry = !g.is_disposed
            && g.state == EngineState::MonitoringError
            && g.retry_meta.is_some()
            && g.tracked_handle.is_some()
            && g.last_tracked_created.is_some();
        let active_fps_rva =
            if matches!(g.state, EngineState::Initializing | EngineState::Monitoring) {
                g.active_fps_rva
            } else {
                0
            };
        EngineSnapshot {
            state: g.state,
            is_running,
            is_initialized: g.state == EngineState::Monitoring,
            is_attached,
            can_retry,
            close_after_exit: g.close_after_exit,
            active_pid,
            active_fps_rva,
            target_fps: self.target_fps.load(Ordering::Acquire),
            effective_fps: self.effective_fps.load(Ordering::Acquire),
            session_background_fps,
            visibility_state,
            session_generation: g.next_session_id,
            display_status: if include_text {
                g.display_status.clone()
            } else {
                None
            },
            active_game_key,
        }
    }

    pub fn last_warnings(&self) -> (u64, Option<String>, u64, Option<String>) {
        let g = self.inner.lock().unwrap_or_else(|e| e.into_inner());
        (
            g.last_recovery_session_id,
            g.last_recovery_failure.clone(),
            g.last_priority_session_id,
            g.last_priority_warning.clone(),
        )
    }

    pub fn check_tracked_process_exited(&self) -> bool {
        let (pid, created_opt, epoch) = {
            let g = self.inner.lock().unwrap_or_else(|e| e.into_inner());
            if g.is_disposed {
                return true;
            }
            if g.is_worker_running() {
                return false;
            }
            if g.state != EngineState::MonitoringError
                || (g.last_tracked_pid == 0 && g.tracked_handle.is_none())
            {
                return true;
            }
            let Some(ref h) = g.tracked_handle else {
                return false;
            };
            let (st, err) = check_process_handle_status(h.raw());
            if st == ProcessCheckStatus::Running || err == ERROR_ACCESS_DENIED as i32 {
                return false;
            }
            if st == ProcessCheckStatus::Exited {
                (
                    g.last_tracked_pid,
                    g.last_tracked_created,
                    g.next_session_id,
                )
            } else {
                // Corroborate via PID + creation time, then re-verify original handle
                let Some(cr) = g.last_tracked_created else {
                    return false;
                };
                if check_process_status_by_pid(g.last_tracked_pid, cr) != ProcessCheckStatus::Exited
                {
                    return false;
                }
                if check_process_handle_status(h.raw()).0 != ProcessCheckStatus::Exited {
                    return false;
                }
                (g.last_tracked_pid, Some(cr), g.next_session_id)
            }
        };
        let _ = created_opt;

        let fire = {
            let mut g = self.inner.lock().unwrap_or_else(|e| e.into_inner());
            if !g.is_disposed
                && g.state == EngineState::MonitoringError
                && g.last_tracked_pid == pid
                && g.next_session_id == epoch
                && g.active_session_id == 0
            {
                g.retry_meta = None;
                g.tracked_handle = None;
                g.tracked_owned = false;
                g.close_requested = false;
                g.last_tracked_pid = 0;
                g.last_tracked_created = None;
                g.state = EngineState::GameExited;
                g.close_after_exit = g.close_when_tracked_exits;
                true
            } else {
                false
            }
        };

        if fire {
            logger::log_process_lifecycle(
                "Exited",
                pid,
                "Confirmed tracked process exit after MonitoringError",
                0,
            );
            self.raise_final_exit_if_current(
                epoch,
                EngineState::GameExited,
                true,
                Some("游戏已退出，等待下次启动。"),
            );
        }
        fire
    }

    /// Generation-bound "keep the game, end management" for a row that failed while running.
    /// Returns None when the generation changed or cleanup is still active; never touches a new
    /// session and never sends a close request to the game.
    pub fn end_failed_management_for_generation(
        &self,
        expected_generation: u64,
    ) -> Option<Option<String>> {
        let key = {
            let mut g = self.inner.lock().unwrap_or_else(|e| e.into_inner());
            if expected_generation == 0
                || g.next_session_id != expected_generation
                || g.is_disposed
                || g.state != EngineState::MonitoringError
                || g.current.is_some()
                || g.dangling_worker.as_ref().is_some_and(|w| !w.is_finished())
            {
                return None;
            }
            let k = g
                .last_tracked_created
                .map(|c| format!("{}/{}", g.last_tracked_pid, c));
            g.tracked_handle = None;
            g.tracked_owned = false;
            g.close_requested = false;
            g.retry_meta = None;
            g.last_tracked_pid = 0;
            g.last_tracked_created = None;
            g.close_when_tracked_exits = false;
            g.close_after_exit = false;
            g.state = EngineState::UserStopped;
            k
        };
        self.sink.on_state_changed(EngineState::UserStopped);
        Some(key)
    }

    pub fn end_failed_management(&self) -> Option<Option<String>> {
        let key = {
            let mut g = self.inner.lock().unwrap_or_else(|e| e.into_inner());
            if g.is_disposed
                || g.state != EngineState::MonitoringError
                || g.current.is_some()
                || g.dangling_worker.as_ref().is_some_and(|w| !w.is_finished())
            {
                return None;
            }
            let k = g
                .last_tracked_created
                .map(|c| format!("{}/{}", g.last_tracked_pid, c));
            g.tracked_handle = None;
            g.tracked_owned = false;
            g.close_requested = false;
            g.retry_meta = None;
            g.last_tracked_pid = 0;
            g.last_tracked_created = None;
            g.close_when_tracked_exits = false;
            g.close_after_exit = false;
            g.state = EngineState::UserStopped;
            k
        };
        self.sink.on_state_changed(EngineState::UserStopped);
        Some(key)
    }

    pub fn start_launch_attempt(
        &self,
        game_exe_path: &str,
        launch_args: &str,
        approved_identity: Option<&str>,
        request_options: Option<AppConfig>,
        is_cancelled: &dyn Fn() -> bool,
    ) -> Result<bool, LaunchAttemptError> {
        self.start_launch_attempt_with_hooks(
            game_exe_path,
            launch_args,
            approved_identity,
            request_options,
            is_cancelled,
            None,
        )
    }

    /// Generic launch path used by Standard's opt-in multi-account host. Lite only calls the
    /// hook-less wrapper above, so no host implementation is reachable or linked there.
    #[allow(clippy::too_many_arguments)]
    pub fn start_launch_attempt_with_hooks(
        &self,
        game_exe_path: &str,
        launch_args: &str,
        approved_identity: Option<&str>,
        request_options: Option<AppConfig>,
        is_cancelled: &dyn Fn() -> bool,
        hooks: Option<&dyn LaunchHooks>,
    ) -> Result<bool, LaunchAttemptError> {
        if is_cancelled() {
            return Err(LaunchAttemptError::Failed {
                created: false,
                message: "已取消启动。".to_string(),
            });
        }
        let allow_existing = hooks.is_some_and(|h| h.allow_existing_instance());
        let apply_display_settings = hooks.is_none_or(|h| h.allow_display_changes());

        let need_check_err = {
            let g = self.inner.lock().unwrap_or_else(|e| e.into_inner());
            if g.is_disposed || matches!(g.state, EngineState::Disposing | EngineState::Disposed) {
                return Err(LaunchAttemptError::Failed {
                    created: false,
                    message: "解锁引擎已释放，无法启动。".to_string(),
                });
            }
            if g.state == EngineState::Launching || g.is_worker_running() {
                return Err(LaunchAttemptError::Failed {
                    created: false,
                    message: "游戏已在通过本工具运行中。".to_string(),
                });
            }
            g.state == EngineState::MonitoringError
        };
        if need_check_err && !self.check_tracked_process_exited() {
            return Err(LaunchAttemptError::Failed {
                created: false,
                message: "上次启动的游戏进程仍在运行（监控已停止），请先关闭游戏后再重新启动。"
                    .to_string(),
            });
        }

        if !AppConfig::is_valid_fps(self.target_fps()) {
            return Err(LaunchAttemptError::Failed {
                created: false,
                message: format!(
                    "目标帧率无效（允许范围 {}~{} FPS）。",
                    pp_core::config::MIN_FPS,
                    pp_core::config::MAX_FPS
                ),
            });
        }

        let selected = pp_core::config::try_normalize_game_path(game_exe_path).map_err(|e| {
            LaunchAttemptError::Failed {
                created: false,
                message: e,
            }
        })?;
        check_no_running(&selected, allow_existing).map_err(|e| LaunchAttemptError::Failed {
            created: false,
            message: e,
        })?;

        let validated = match validate_protected_target(game_exe_path, approved_identity) {
            Ok(v) => v,
            Err(TargetValidationFailure::NeedsConfirmation {
                prompt_identity,
                message,
            }) => {
                return Err(LaunchAttemptError::NeedsConfirmation {
                    prompt_identity,
                    message,
                });
            }
            Err(TargetValidationFailure::Rejected(message)) => {
                return Err(LaunchAttemptError::Failed {
                    created: false,
                    message,
                });
            }
        };

        let image_path =
            validated
                .files
                .get_launch_path()
                .map_err(|e| LaunchAttemptError::Failed {
                    created: false,
                    message: e,
                })?;
        let command_line = try_build_command_line(&image_path, launch_args).map_err(|e| {
            LaunchAttemptError::Failed {
                created: false,
                message: e,
            }
        })?;
        let work_dir =
            validated
                .files
                .get_working_directory()
                .map_err(|e| LaunchAttemptError::Failed {
                    created: false,
                    message: e,
                })?;

        let previous_state = {
            let mut g = self.inner.lock().unwrap_or_else(|e| e.into_inner());
            if g.is_disposed || matches!(g.state, EngineState::Disposing | EngineState::Disposed) {
                return Err(LaunchAttemptError::Failed {
                    created: false,
                    message: "解锁引擎已释放，无法启动。".to_string(),
                });
            }
            if g.state == EngineState::Launching || g.is_worker_running() {
                return Err(LaunchAttemptError::Failed {
                    created: false,
                    message: "游戏已在通过本工具运行中。".to_string(),
                });
            }
            if g.state == EngineState::MonitoringError {
                return Err(LaunchAttemptError::Failed {
                    created: false,
                    message: "上次启动的游戏进程仍在运行（监控已停止），请先关闭游戏后再重新启动。"
                        .to_string(),
                });
            }
            let prev = g.state;
            g.active_fps_rva = 0;
            g.state = EngineState::Launching;
            prev
        };

        self.sink.on_state_changed(EngineState::Launching);
        let restore_state = || {
            let restore = {
                let mut g = self.inner.lock().unwrap_or_else(|e| e.into_inner());
                if !g.is_disposed && g.state == EngineState::Launching {
                    g.state = previous_state;
                    true
                } else {
                    false
                }
            };
            if restore {
                self.sink.on_state_changed(previous_state);
            }
        };

        if let Err(e) = check_no_running(&validated.canonical_exe_path, allow_existing) {
            restore_state();
            return Err(LaunchAttemptError::Failed {
                created: false,
                message: e,
            });
        }
        if let Err(e) = validated.files.check_names() {
            restore_state();
            return Err(LaunchAttemptError::Failed {
                created: false,
                message: e,
            });
        }
        if is_cancelled() {
            restore_state();
            return Err(LaunchAttemptError::Failed {
                created: false,
                message: "已取消启动。".to_string(),
            });
        }

        let (embedded_agent, _hud_enabled, _multi_enabled) = {
            let g = self.inner.lock().unwrap_or_else(|e| e.into_inner());
            (g.embedded_agent, g.hud_enabled, g.multi_enabled)
        };
        let mut agent_plan = None;
        let mut agent_warning = None;
        match prepare_agent_for_options(embedded_agent, request_options.as_ref()) {
            Ok(Some(plan)) => agent_plan = Some(plan),
            Ok(None) => {}
            Err(e) => {
                agent_warning = Some(format!(
                    "内置帧率代理准备失败，已回退外部监控（不会重试注入）：{e}"
                ));
            }
        }

        let created = match create_game_process(
            &image_path,
            &command_line,
            &work_dir,
            hooks,
            agent_plan.as_ref(),
            is_cancelled,
        ) {
            Ok(v) => v,
            Err((w32, msg)) => {
                logger::log_process_lifecycle("LaunchFailed", 0, &msg, w32);
                restore_state();
                return Err(LaunchAttemptError::Failed {
                    created: false,
                    message: msg,
                });
            }
        };
        let CreatedProcess {
            handle: proc_handle,
            pid,
            created: created_opt,
            time_err,
            setup_error,
            agent,
            agent_warning: injection_warning,
        } = created;
        if injection_warning.is_some() {
            agent_warning = injection_warning;
        }

        let proc_handle = Arc::new(proc_handle);
        // A failed handoff must remain addressable by the initiating batch. Never
        // reconstruct a handle by PID or let a failed worker spawn drop the last one.
        let failed_handoff = |message| {
            if check_process_handle_status(proc_handle.raw()).0 != ProcessCheckStatus::Exited {
                let mut g = self.inner.lock().unwrap_or_else(|e| e.into_inner());
                if !g.is_disposed && g.state == EngineState::Launching {
                    g.next_session_id += 1;
                    g.tracked_handle = Some(proc_handle.clone());
                    g.tracked_owned = true;
                    g.close_requested = false;
                    g.last_tracked_pid = pid;
                    g.last_tracked_created = created_opt;
                    g.close_when_tracked_exits = false;
                    g.close_after_exit = false;
                    g.retry_meta = None;
                    g.state = EngineState::MonitoringError;
                    drop(g);
                    self.sink.on_state_changed(EngineState::MonitoringError);
                }
            } else {
                restore_state();
            }
            LaunchAttemptError::Failed {
                created: true,
                message,
            }
        };
        if let Some(message) = setup_error {
            return Err(failed_handoff(message));
        }
        let identity = validated.files.identity.clone();
        let fps_rva = validated.fps_rva;
        let unity_ver = validated.unity_version.clone();
        let is_verified = validated.is_verified_unity;

        let session_id = match self.spawn_monitoring_session(
            proc_handle.clone(),
            pid,
            created_opt,
            time_err,
            validated.files,
            validated.canonical_exe_path,
            identity,
            fps_rva,
            validated.expected_image_size,
            unity_ver.clone(),
            request_options,
            false,
            false,
            false,
            apply_display_settings,
            agent,
            is_cancelled,
        ) {
            Ok(id) => id,
            Err(msg) => return Err(failed_handoff(msg)),
        };

        logger::log_process_lifecycle(
            "Launched",
            pid,
            &format!("Unity={unity_ver}; VerifiedUnity={is_verified}; Rva=0x{fps_rva:X}"),
            0,
        );
        self.raise_state_if_active(session_id, EngineState::Initializing);
        let status_msg = if is_verified {
            format!("游戏已启动 (PID: {pid})，正在等待 UnityPlayer.dll 加载...")
        } else {
            format!(
                "游戏已启动 (PID: {pid})，Unity {unity_ver} 为未登记版本，正在等待 UnityPlayer.dll 加载..."
            )
        };
        self.raise_status_if_active(session_id, &status_msg, StatusSeverity::Info);
        if let Some(warning) = agent_warning {
            logger::log_warning("Agent", &warning);
            self.raise_status_if_active(session_id, &warning, StatusSeverity::Warning);
        }
        Ok(true)
    }

    #[allow(clippy::too_many_arguments)]
    pub fn attach(
        &self,
        candidate: &GameCandidate,
        selected_path_input: &str,
        automatic: bool,
        approval: Option<&str>,
        request_options: Option<AppConfig>,
        is_cancelled: &dyn Fn() -> bool,
    ) -> Result<(), LaunchAttemptError> {
        if is_cancelled() || candidate.created <= 0 || candidate.pid == 0 {
            return Err(LaunchAttemptError::Failed {
                created: false,
                message: "无法接管当前进程。".to_string(),
            });
        }
        let attach_start = Instant::now();
        let previous = {
            let mut g = self.inner.lock().unwrap_or_else(|e| e.into_inner());
            if g.is_disposed
                || g.is_worker_running()
                || g.state == EngineState::Launching
                || g.state == EngineState::MonitoringError
            {
                return Err(LaunchAttemptError::Failed {
                    created: false,
                    message: "已有监控会话，请先停止管理。".to_string(),
                });
            }
            let p = g.state;
            g.state = EngineState::Launching;
            p
        };

        let restore_prev = || {
            let mut g = self.inner.lock().unwrap_or_else(|e| e.into_inner());
            if !g.is_disposed && g.state == EngineState::Launching {
                g.state = previous;
            }
        };

        let mut selected_path = selected_path_input.to_string();
        let effective_approval = if automatic {
            let (ok, source_msg) = discovery::check_launcher(candidate);
            if !ok {
                restore_prev();
                return Err(LaunchAttemptError::Failed {
                    created: false,
                    message: "未能验证启动器来源，请手动核实后接管。".to_string(),
                });
            }
            let session_gen = self.session_generation();
            self.sink
                .on_status_reported(&source_msg, StatusSeverity::Info, session_gen);
            match discovery::find_installation() {
                Some(p) => selected_path = p,
                None => {
                    restore_prev();
                    return Err(LaunchAttemptError::Failed {
                        created: false,
                        message: "未识别到可信的游戏安装目录。".to_string(),
                    });
                }
            }
            None
        } else {
            approval
        };

        if is_cancelled() {
            restore_prev();
            return Err(LaunchAttemptError::Failed {
                created: false,
                message: "已取消接管。".to_string(),
            });
        }

        let handle = match discovery::open_candidate(candidate) {
            Ok(h) => h,
            Err(f) => {
                logger::log_info(
                    "Module",
                    &f.format_log(
                        if automatic { "AutoAttach" } else { "Attach" },
                        "Admission",
                        attach_start.elapsed().as_millis() as i64,
                        0,
                        "Unknown",
                        "Rejected",
                    ),
                );
                restore_prev();
                return Err(LaunchAttemptError::Failed {
                    created: false,
                    message: f.message(),
                });
            }
        };

        let mut validated = match validate_protected_target(&selected_path, effective_approval) {
            Ok(v) => v,
            Err(TargetValidationFailure::NeedsConfirmation {
                prompt_identity,
                message,
            }) => {
                restore_prev();
                if automatic {
                    return Err(LaunchAttemptError::Failed {
                        created: false,
                        message,
                    });
                }
                return Err(LaunchAttemptError::NeedsConfirmation {
                    prompt_identity,
                    message,
                });
            }
            Err(TargetValidationFailure::Rejected(message)) => {
                restore_prev();
                return Err(LaunchAttemptError::Failed {
                    created: false,
                    message,
                });
            }
        };

        if is_cancelled() {
            restore_prev();
            return Err(LaunchAttemptError::Failed {
                created: false,
                message: "已取消接管。".to_string(),
            });
        }

        let mut query = module_query::query_module(
            handle.raw(),
            candidate.pid,
            pp_core::EXPECTED_UNITY_DLL_NAME,
        );
        if query.state == ModuleState::Found
            && (query.size != validated.expected_image_size
                || !validated.files.matches_process(handle.raw())
                || !validated.files.matches_module(handle.raw(), query.base))
        {
            query = if validated.files.failure.state != ModuleState::Unknown {
                validated.files.failure.clone()
            } else {
                ModuleResult::fail(ModuleState::IdentityFailed, "Attach/Images", 0)
            };
        }
        if query.state == ModuleState::Found
            && let Err(open_fail) =
                discovery::is_current(handle.raw(), candidate.pid, candidate.created)
        {
            query = open_fail;
        }
        if query.state != ModuleState::Found {
            let (status, check_err) = check_process_handle_status(handle.raw());
            let mode = if automatic { "AutoAttach" } else { "Attach" };
            let status_str = match status {
                ProcessCheckStatus::Running => "Running",
                ProcessCheckStatus::Exited => "Exited",
                ProcessCheckStatus::CheckFailed => "CheckFailed",
            };
            logger::log_info(
                "Module",
                &query.format_log(
                    mode,
                    "Admission",
                    attach_start.elapsed().as_millis() as i64,
                    0,
                    status_str,
                    "Rejected",
                ),
            );
            let mut msg = query.message();
            if status == ProcessCheckStatus::CheckFailed {
                let fail =
                    ModuleResult::fail(ModuleState::CheckFailed, "WaitForSingleObject", check_err);
                msg.push(' ');
                msg.push_str(&fail.message());
            }
            restore_prev();
            return Err(LaunchAttemptError::Failed {
                created: false,
                message: msg,
            });
        }

        if let Err(e) = validated.files.check_names() {
            restore_prev();
            return Err(LaunchAttemptError::Failed {
                created: false,
                message: e,
            });
        }

        let (embedded_agent, _hud_enabled, _multi_enabled) = {
            let g = self.inner.lock().unwrap_or_else(|e| e.into_inner());
            (g.embedded_agent, g.hud_enabled, g.multi_enabled)
        };
        let (agent, agent_warning) = connect_attach_agent(
            candidate.pid,
            candidate.created,
            embedded_agent,
            request_options.as_ref(),
        );

        let unity_version = validated.unity_version.clone();
        let identity = validated.files.identity.clone();
        match self.spawn_monitoring_session(
            Arc::new(handle),
            candidate.pid,
            Some(candidate.created),
            0,
            validated.files,
            validated.canonical_exe_path,
            identity,
            validated.fps_rva,
            validated.expected_image_size,
            unity_version,
            request_options,
            true,
            automatic,
            false,
            true,
            agent,
            is_cancelled,
        ) {
            Ok(session_id) => {
                self.raise_state_if_active(session_id, EngineState::Initializing);
                if let Some(warning) = agent_warning {
                    logger::log_warning("Agent", &warning);
                    self.raise_status_if_active(session_id, &warning, StatusSeverity::Warning);
                }
                Ok(())
            }
            Err(msg) => {
                restore_prev();
                Err(LaunchAttemptError::Failed {
                    created: false,
                    message: msg,
                })
            }
        }
    }

    pub fn retry_monitoring(&self) -> Result<(), String> {
        let meta = {
            let g = self.inner.lock().unwrap_or_else(|e| e.into_inner());
            if g.is_disposed
                || g.state != EngineState::MonitoringError
                || g.tracked_handle.is_none()
                || g.last_tracked_created.is_none()
            {
                return Err("无法确认原游戏进程身份，不能恢复监控。".to_string());
            }
            match g.retry_meta.clone() {
                Some(m) => m,
                None => return Err("无法确认原游戏进程身份，不能恢复监控。".to_string()),
            }
        };

        let validated = validate_protected_target(&meta.game_path, Some(&meta.identity)).map_err(
            |e| match e {
                TargetValidationFailure::NeedsConfirmation { message, .. }
                | TargetValidationFailure::Rejected(message) => message,
            },
        )?;
        let _ = validated.files.get_launch_path()?;
        if validated.fps_rva != meta.fps_rva
            || validated.expected_image_size != meta.expected_image_size
        {
            return Err("游戏文件的扫描结果已改变，不能恢复监控。".to_string());
        }

        let tracked = {
            let g = self.inner.lock().unwrap_or_else(|e| e.into_inner());
            if g.is_disposed
                || g.state != EngineState::MonitoringError
                || g.close_requested
                || g.last_tracked_pid != meta.process_id
                || g.last_tracked_created != Some(meta.process_created)
            {
                return Err("当前监控会话已变化。".to_string());
            }
            let Some(ref h) = g.tracked_handle else {
                return Err("无法确认此前启动的游戏仍在运行。".to_string());
            };
            if check_process_handle_status(h.raw()).0 != ProcessCheckStatus::Running {
                return Err("无法确认此前启动的游戏仍在运行。".to_string());
            }
            h.clone()
        };

        let no_cancel = || false;
        let unity_version = validated.unity_version.clone();
        let session_id = self.spawn_monitoring_session(
            tracked,
            meta.process_id,
            Some(meta.process_created),
            0,
            validated.files,
            validated.canonical_exe_path,
            meta.identity,
            validated.fps_rva,
            validated.expected_image_size,
            unity_version,
            meta.options,
            meta.attached,
            meta.automatic,
            true,
            meta.apply_display_settings,
            None,
            &no_cancel,
        )?;
        self.raise_state_if_active(session_id, EngineState::Initializing);
        Ok(())
    }

    #[allow(clippy::too_many_arguments)]
    fn spawn_monitoring_session(
        &self,
        process_handle: Arc<OwnedHandle>,
        process_id: u32,
        process_created: Option<i64>,
        start_time_err: i32,
        files: LaunchFiles,
        game_path: String,
        identity: String,
        fps_rva: u32,
        expected_image_size: u32,
        unity_version: String,
        options: Option<AppConfig>,
        attached: bool,
        automatic: bool,
        is_retry: bool,
        apply_display_settings: bool,
        agent: Option<HostAgent>,
        is_cancelled: &dyn Fn() -> bool,
    ) -> Result<u64, String> {
        // SAFETY: Unnamed manual-reset stop event and auto-reset wake event.
        let stop_event = unsafe {
            OwnedHandle::from_raw(CreateEventW(null_mut(), 1, 0, null_mut()))
                .ok_or_else(|| "创建停止事件失败。".to_string())?
        };
        let fps_changed_event = unsafe {
            OwnedHandle::from_raw(CreateEventW(null_mut(), 0, 0, null_mut()))
                .ok_or_else(|| "创建帧率事件失败。".to_string())?
        };
        let stop_arc = Arc::new(stop_event);
        let fps_arc = Arc::new(fps_changed_event);
        let stop_req = Arc::new(AtomicBool::new(false));
        let vis_state = Arc::new(AtomicU32::new(WindowVisibility::Unknown as u32));

        let mut g = self.inner.lock().unwrap_or_else(|e| e.into_inner());
        if g.is_disposed
            || is_cancelled()
            || (!is_retry && g.state != EngineState::Launching)
            || (is_retry
                && (g.state != EngineState::MonitoringError
                    || g.close_requested
                    || !g
                        .tracked_handle
                        .as_ref()
                        .is_some_and(|h| Arc::ptr_eq(h, &process_handle))))
        {
            return Err("当前监控会话已变化。".to_string());
        }

        let session_id = g.next_session_id + 1;
        let probe_env =
            ProbeEnv::collect(g.edition, g.hud_enabled, g.multi_enabled, &unity_version);
        let args = WorkerArgs {
            session_id,
            stop_event: stop_arc.clone(),
            fps_changed_event: fps_arc.clone(),
            stop_requested: stop_req.clone(),
            visibility_state: vis_state.clone(),
            process_handle: process_handle.clone(),
            process_id,
            process_created,
            start_time_err,
            files,
            game_path,
            identity,
            fps_rva,
            expected_image_size,
            options: options.clone(),
            attached,
            automatic,
            apply_display_settings,
            agent,
            probe_env,
        };

        let inner_bg = self.inner.clone();
        let target_bg = self.target_fps.clone();
        let eff_bg = self.effective_fps.clone();
        let sink_bg = self.sink.clone();

        let worker = thread::Builder::new()
            .name("FpsUnlockerWorker".to_string())
            .spawn(move || worker_loop(args, inner_bg, target_bg, eff_bg, sink_bg))
            .map_err(|e| format!("初始化后台监控会话失败：{e}"))?;

        g.next_session_id = session_id;
        g.tracked_handle = None;
        g.retry_meta = None;
        g.last_tracked_pid = 0;
        g.last_tracked_created = None;
        g.close_after_exit = false;
        g.display_status = None;
        g.last_recovery_failure = None;
        g.last_recovery_session_id = 0;
        g.last_priority_warning = None;
        g.last_priority_session_id = 0;
        g.active_session_id = session_id;
        g.active_fps_rva = fps_rva;
        g.state = EngineState::Initializing;
        g.close_requested = false;
        g.current = Some(ActiveSessionControl {
            process: process_handle,
            id: session_id,
            stop_event: stop_arc,
            fps_changed_event: fps_arc,
            stop_requested: stop_req,
            process_id,
            process_created: process_created.unwrap_or(0),
            attached,
            options,
            worker: Some(worker),
            visibility_state: vis_state,
        });
        Ok(session_id)
    }

    pub fn stop_monitoring(&self) -> (bool, Option<String>) {
        let (_matched, stopped, rec) = self.stop_monitoring_inner(None);
        (stopped, rec)
    }

    /// Generation-bound stop used by batch stop. Returns (matched, stopped, recovery_failure).
    /// If a newer session generation exists, nothing is signalled or joined.
    pub fn stop_monitoring_generation(&self, expected: u64) -> (bool, bool, Option<String>) {
        self.stop_monitoring_inner(Some(expected))
    }

    fn stop_monitoring_inner(&self, expected: Option<u64>) -> (bool, bool, Option<String>) {
        let _stop = self.stop_lock.lock().unwrap_or_else(|e| e.into_inner());
        let (session_id, handle_to_join) = {
            let mut g = self.inner.lock().unwrap_or_else(|e| e.into_inner());
            if let Some(exp) = expected
                && (exp == 0 || g.next_session_id != exp)
            {
                return (false, false, None);
            }
            if let Some(ref mut cur) = g.current {
                let sid = cur.id;
                cur.stop_requested.store(true, Ordering::Release);
                // SAFETY: Signals manual-reset stop event to wake worker immediately.
                unsafe {
                    SetEvent(cur.stop_event.raw());
                }
                (sid, cur.worker.take())
            } else if g.dangling_worker.is_some() {
                (g.next_session_id, g.dangling_worker.take())
            } else {
                let rec = if g.last_recovery_session_id == g.next_session_id {
                    g.last_recovery_failure.clone()
                } else {
                    None
                };
                return (true, true, rec);
            }
        };

        let Some(handle) = handle_to_join else {
            let g = self.inner.lock().unwrap_or_else(|e| e.into_inner());
            let rec = if g.last_recovery_session_id == session_id {
                g.last_recovery_failure.clone()
            } else {
                None
            };
            return (true, true, rec);
        };

        // SAFETY: JoinHandle owns the native thread handle until join/drop.
        // Block once instead of waking every 10 ms during teardown.
        if unsafe { WaitForSingleObject(handle.as_raw_handle(), DEFAULT_JOIN_TIMEOUT_MS as u32) }
            == WAIT_OBJECT_0
        {
            let joined = handle.join().is_ok();
            let g = self.inner.lock().unwrap_or_else(|e| e.into_inner());
            let rec = if g.last_recovery_session_id == session_id {
                g.last_recovery_failure.clone()
            } else {
                None
            };
            return (true, joined, rec);
        }

        // Timed out: detach into dangling_worker; worker owns all resources and frees them on exit
        let notify_state = {
            let mut g = self.inner.lock().unwrap_or_else(|e| e.into_inner());
            g.dangling_worker = Some(handle);
            if g.current.as_ref().is_some_and(|c| c.id == session_id) {
                g.active_session_id = 0;
                g.current = None;
                g.active_fps_rva = 0;
                self.effective_fps.store(0, Ordering::Release);
                if g.is_disposed {
                    g.state = EngineState::Disposing;
                    None
                } else {
                    g.state = EngineState::UserStopped;
                    Some(EngineState::UserStopped)
                }
            } else {
                None
            }
        };
        logger::log_warning(
            "Thread",
            &format!(
                "StopMonitoring Join({DEFAULT_JOIN_TIMEOUT_MS}ms) timed out; worker detached."
            ),
        );
        if let Some(st) = notify_state {
            self.sink.on_state_changed(st);
        }
        (true, false, None)
    }

    /// Only a direct CreateProcess handle confers ownership. Serialize the
    /// decision with stop/dispose and keep the kernel object alive while waiting.
    pub fn restoration(&self, generation: u64) -> u32 {
        let g = self.inner.lock().unwrap_or_else(|e| e.into_inner());
        if g.restoration.0 == generation {
            g.restoration.1
        } else {
            0
        }
    }
    pub fn decline_force(&self, generation: u64) {
        let mut g = self.inner.lock().unwrap_or_else(|e| e.into_inner());
        if generation == g.next_session_id {
            g.close_requested = false;
        }
    }
    pub fn close_game_checked(&self, expected: u64) -> CloseResult {
        self.close_owned(expected, false)
    }
    pub fn force_close_confirmed(&self, expected: u64) -> CloseResult {
        self.close_owned(expected, true)
    }
    fn close_owned(&self, expected: u64, force: bool) -> CloseResult {
        let process = {
            let mut g = self.inner.lock().unwrap_or_else(|e| e.into_inner());
            if g.is_disposed || expected == 0 || g.next_session_id != expected {
                return CloseResult::Unknown;
            }
            if g.state == EngineState::GameExited {
                return CloseResult::Confirmed;
            }
            let (process, created) = if let Some(cur) = &g.current {
                if cur.attached || cur.id != expected || cur.stop_requested.load(Ordering::Acquire)
                {
                    return CloseResult::Unknown;
                }
                (cur.process.clone(), Some(cur.process_created))
            } else if g.state == EngineState::MonitoringError
                && g.tracked_owned
                && let Some(h) = &g.tracked_handle
            {
                (h.clone(), g.last_tracked_created)
            } else {
                return CloseResult::Unknown;
            };
            let raw = process.raw();
            match check_process_handle_status(raw).0 {
                ProcessCheckStatus::Exited => return CloseResult::Confirmed,
                ProcessCheckStatus::Running => (),
                _ => return CloseResult::Unknown,
            }
            if !created.is_some_and(|c| c > 0 && discovery::get_process_creation_time(raw) == Ok(c))
            {
                return CloseResult::Unknown;
            }
            let authorized = std::mem::take(&mut g.close_requested);
            if force {
                if !authorized || unsafe { TerminateProcess(raw, 1) } == 0 {
                    return CloseResult::Unknown;
                }
            } else {
                use windows_sys::Win32::UI::WindowsAndMessaging::{
                    GetWindowThreadProcessId, PostMessageW, WM_CLOSE,
                };
                let pid = unsafe { windows_sys::Win32::System::Threading::GetProcessId(raw) };
                let hwnd = display::game_window(pid, created.unwrap());
                if hwnd.is_null() {
                    return match check_process_handle_status(raw).0 {
                        ProcessCheckStatus::Exited => CloseResult::Confirmed,
                        ProcessCheckStatus::Running => CloseResult::Failed,
                        _ => CloseResult::Unknown,
                    };
                }
                {
                    let mut owner = 0;
                    unsafe {
                        GetWindowThreadProcessId(hwnd, &mut owner);
                    }
                    if owner != pid || discovery::is_current(raw, pid, created.unwrap()).is_err() {
                        return CloseResult::Unknown;
                    }
                    if unsafe { PostMessageW(hwnd, WM_CLOSE, 0, 0) } == 0 {
                        let error = last_win32_error();
                        logger::log_error("Session", "Close not delivered", error);
                        return if check_process_handle_status(raw).0 == ProcessCheckStatus::Exited {
                            CloseResult::Confirmed
                        } else {
                            CloseResult::Failed
                        };
                    }
                }
            }
            process
        };
        let signal = unsafe { WaitForSingleObject(process.raw(), if force { 1500 } else { 5000 }) };
        let err = if signal == WAIT_FAILED {
            last_win32_error()
        } else {
            0
        };
        let result = close_outcome(!force, signal, err);
        if result == CloseResult::Unknown {
            logger::log_error("Session", "Close wait failed", err);
        }
        if result != CloseResult::Requested {
            return result;
        }
        let mut g = self.inner.lock().unwrap_or_else(|e| e.into_inner());
        if g.is_disposed || g.next_session_id != expected {
            return CloseResult::Unknown;
        }
        match check_process_handle_status(process.raw()).0 {
            ProcessCheckStatus::Exited => CloseResult::Confirmed,
            ProcessCheckStatus::Running
                if g.current.as_ref().is_some_and(|s| {
                    s.id == expected
                        && Arc::ptr_eq(&s.process, &process)
                        && !s.attached
                        && !s.stop_requested.load(Ordering::Acquire)
                }) || (g.tracked_owned
                    && g.state == EngineState::MonitoringError
                    && g.tracked_handle
                        .as_ref()
                        .is_some_and(|h| Arc::ptr_eq(h, &process))) =>
            {
                g.close_requested = true;
                CloseResult::Requested
            }
            _ => CloseResult::Unknown,
        }
    }

    pub fn dispose(&self) {
        {
            let mut g = self.inner.lock().unwrap_or_else(|e| e.into_inner());
            if g.is_disposed {
                return;
            }
            g.is_disposed = true;
            g.state = EngineState::Disposing;
        }
        let _ = self.stop_monitoring();
        let mut g = self.inner.lock().unwrap_or_else(|e| e.into_inner());
        g.retry_meta = None;
        g.tracked_handle = None;
        g.state = EngineState::Disposed;
    }

    fn raise_state_if_active(&self, session_id: u64, expected: EngineState) {
        let should = {
            let g = self.inner.lock().unwrap_or_else(|e| e.into_inner());
            !g.is_disposed
                && session_id != 0
                && g.active_session_id == session_id
                && g.state == expected
        };
        if should {
            self.sink.on_state_changed(expected);
        }
    }

    fn raise_status_if_active(&self, session_id: u64, msg: &str, severity: StatusSeverity) {
        let should = {
            let g = self.inner.lock().unwrap_or_else(|e| e.into_inner());
            !g.is_disposed && session_id != 0 && g.active_session_id == session_id
        };
        if should {
            self.sink.on_status_reported(msg, severity, session_id);
        }
    }

    fn raise_final_exit_if_current(
        &self,
        epoch: u64,
        expected: EngineState,
        fire_game_exited: bool,
        status_msg: Option<&str>,
    ) {
        let valid = {
            let g = self.inner.lock().unwrap_or_else(|e| e.into_inner());
            !g.is_disposed
                && g.next_session_id == epoch
                && g.active_session_id == 0
                && g.state == expected
        };
        if !valid {
            return;
        }
        self.sink.on_state_changed(expected);
        if let Some(m) = status_msg {
            self.sink.on_status_reported(m, StatusSeverity::Info, epoch);
        }
        if fire_game_exited {
            let still_valid = {
                let g = self.inner.lock().unwrap_or_else(|e| e.into_inner());
                !g.is_disposed
                    && g.next_session_id == epoch
                    && g.active_session_id == 0
                    && g.state == expected
            };
            if still_valid {
                self.sink.on_game_exited();
            }
        }
    }
}

impl Drop for FpsUnlockerEngine {
    fn drop(&mut self) {
        self.dispose();
    }
}

#[derive(Debug)]
pub enum LaunchAttemptError {
    NeedsConfirmation {
        prompt_identity: String,
        message: String,
    },
    Failed {
        created: bool,
        message: String,
    },
}

fn check_no_running(selected_path: &str, allow_existing_for_multi: bool) -> Result<(), String> {
    if allow_existing_for_multi {
        // Opt-in multi-account launch: other instances launched by the tool (or existing local
        // clients) are expected. Identity, signature and memory-boundary validation still run for
        // every new process.
        return Ok(());
    }
    let (res, reason) = discovery::check_game_already_running(selected_path);
    if res == RunningInstanceCheckResult::NotRunning {
        return Ok(());
    }
    let msg = reason.unwrap_or_else(|| "无法排除游戏已运行，已中止本次启动。".to_string());
    logger::log_warning("Process", &msg);
    Err(msg)
}

#[cfg(test)]
thread_local! { static LAUNCH_RECORD:std::cell::Cell<Option<(i32,u32)>>=const{std::cell::Cell::new(None)}; }
struct CreatedProcess {
    handle: OwnedHandle,
    pid: u32,
    created: Option<i64>,
    time_err: i32,
    setup_error: Option<String>,
    agent: Option<HostAgent>,
    agent_warning: Option<String>,
}

fn create_game_process(
    canonical_exe: &str,
    command_line: &str,
    working_dir: &str,
    hooks: Option<&dyn LaunchHooks>,
    agent_plan: Option<&fps_agent::PreparedAgent>,
    is_cancelled: &dyn Fn() -> bool,
) -> Result<CreatedProcess, (i32, String)> {
    let app_w = to_wide_null(canonical_exe);
    let mut cmd_w = to_wide_null(command_line);
    let dir_w = to_wide_null(working_dir);
    // SAFETY: `STARTUPINFOW` and `PROCESS_INFORMATION` are POD; `cmd_w` is mutable per Win32 spec.
    let mut si: STARTUPINFOW = unsafe { std::mem::zeroed() };
    si.cb = std::mem::size_of::<STARTUPINFOW>() as u32;
    let mut pi: PROCESS_INFORMATION = unsafe { std::mem::zeroed() };

    #[cfg(not(feature = "launch-extensions"))]
    if hooks.is_some() {
        let _ = (is_cancelled, agent_plan);
        return Err((0, "Unsupported launch options".into()));
    }
    let need_suspend = hooks.is_some() || agent_plan.is_some();
    let flags: u32 = if need_suspend { CREATE_SUSPENDED } else { 0 };
    let inherit_handles = 0;
    #[cfg(test)]
    LAUNCH_RECORD.with(|v| v.set(Some((inherit_handles, flags))));
    let ok = unsafe {
        CreateProcessW(
            app_w.as_ptr(),
            cmd_w.as_mut_ptr(),
            null(),
            null(),
            inherit_handles, // bInheritHandles
            flags,           // dwCreationFlags
            null(),
            dir_w.as_ptr(),
            &si,
            &mut pi,
        )
    };
    if ok == 0 {
        let err = last_win32_error();
        return Err((err, format_create_process_error(err)));
    }
    let _thread = OwnedHandle::from_raw(pi.hThread);
    let Some(proc_h) = OwnedHandle::from_raw(pi.hProcess) else {
        return Err((0, "未能获取有效的游戏进程句柄。".to_string()));
    };
    let (created, time_err) = match discovery::get_process_creation_time(proc_h.raw()) {
        Ok(created) => (Some(created), 0),
        Err(e) => (None, e),
    };
    let mut agent = None;
    let mut agent_warning = None;
    let mut fatal: Option<String> = None;
    if created.is_none() || is_cancelled() {
        fatal = Some("无法确认新进程身份或启动已取消。".into());
    }
    #[cfg(feature = "launch-extensions")]
    if fatal.is_none()
        && let Some(ext) = hooks
        && let Err(e) = ext.prepare_suspended(proc_h.raw(), pi.dwProcessId, is_cancelled)
    {
        fatal = Some(e);
    }
    if fatal.is_none()
        && let Some(plan) = agent_plan
    {
        match HostAgent::connect_suspended(
            proc_h.raw(),
            pi.dwProcessId,
            created.unwrap_or(0) as u64,
            plan,
            is_cancelled,
        ) {
            Ok(host) => agent = Some(host),
            Err(e) => {
                agent_warning = Some(format!(
                    "内置帧率代理注入失败，已回退外部监控（不会重试注入）：{e}"
                ));
            }
        }
    }
    if fatal.is_none() && need_suspend {
        // SAFETY: pi.hThread is the primary thread of our own freshly created child.
        if is_cancelled() {
            fatal = Some("已取消启动。".into());
        } else if unsafe { ResumeThread(pi.hThread) } != 1 {
            fatal = Some(format!(
                "恢复启动失败（Win32 Error {}）。",
                last_win32_error()
            ));
        }
    }
    #[cfg(feature = "launch-extensions")]
    if fatal.is_none()
        && let Some(ext) = hooks
        && let Err(e) = ext.after_resume(proc_h.raw(), pi.dwProcessId, is_cancelled)
    {
        fatal = Some(e);
    }
    let error = fatal;
    // Never look up a child by PID. Before handoff the creation handle is ours alone.
    if let Some(ref msg) = error {
        unsafe {
            if WaitForSingleObject(proc_h.raw(), 0) == WAIT_OBJECT_0
                || (TerminateProcess(proc_h.raw(), 1) != 0
                    && WaitForSingleObject(proc_h.raw(), 3000) == WAIT_OBJECT_0)
            {
                return Err((time_err, msg.clone()));
            }
        }
    }
    Ok(CreatedProcess {
        handle: proc_h,
        pid: pi.dwProcessId,
        created,
        time_err,
        setup_error: error,
        agent,
        agent_warning,
    })
}

fn format_create_process_error(err: i32) -> String {
    match err {
        2 | 3 => "启动游戏失败：找不到指定的游戏主程序或目录。".to_string(),
        5 | 740 => format!("启动游戏失败（错误 {err}）。{}", permission_hint(err)),
        _ => format!("启动游戏失败（错误码 {err}），请确认游戏路径正确并已以管理员身份运行。"),
    }
}

fn format_memory_error(action: &str, err: i32) -> String {
    match err {
        5 | 740 => format!(
            "{action}：权限不足或受系统保护限制（Error {err}）。{}",
            permission_hint(err)
        ),
        6 => format!("{action}：游戏进程句柄已失效（Error 6）。"),
        299 => format!("{action}：游戏内存区域不可访问或进程正在退出（Error 299）。"),
        _ => format!("{action}（Win32 Error {err}）。"),
    }
}

fn format_process_check_error(err: i32) -> String {
    if err != 0 {
        format!(
            "进程状态检查失败 (WAIT_FAILED, Win32 Error {err})，无法确认游戏状态，已停止内存读写。{}",
            permission_hint(err)
        )
    } else {
        "进程状态检查失败 (WAIT_FAILED)，无法确认游戏状态，已停止内存读写。".to_string()
    }
}

fn check_process_handle_status(handle: HANDLE) -> (ProcessCheckStatus, i32) {
    if handle.is_null() {
        return (ProcessCheckStatus::CheckFailed, ERROR_INVALID_HANDLE as i32);
    }
    // SAFETY: Zero-timeout poll on valid process handle.
    let wait = unsafe { WaitForSingleObject(handle, 0) };
    let err = if wait == WAIT_FAILED {
        last_win32_error()
    } else {
        0
    };
    interpret_wait_result(wait, err)
}

fn check_process_status_by_pid(pid: u32, expected_created: i64) -> ProcessCheckStatus {
    if pid == 0 || expected_created <= 0 {
        return ProcessCheckStatus::CheckFailed;
    }
    // SAFETY: Limited query handle to check whether original PID still exists.
    let raw = unsafe { OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION, 0, pid) };
    let Some(h) = OwnedHandle::from_raw(raw) else {
        return if last_win32_error() == 87 {
            ProcessCheckStatus::Exited
        } else {
            ProcessCheckStatus::CheckFailed
        };
    };
    let Ok(actual) = discovery::get_process_creation_time(h.raw()) else {
        return ProcessCheckStatus::CheckFailed;
    };
    // 2 seconds in 100ns FILETIME units = 20_000_000
    if (actual - expected_created).abs() > 20_000_000 {
        return ProcessCheckStatus::Exited;
    }
    ProcessCheckStatus::Running
}

fn read_u32_mem(handle: HANDLE, addr: u64) -> Result<i32, i32> {
    let mut buf = [0u8; 4];
    let mut read_bytes: usize = 0;
    // SAFETY: Reading 4 bytes from verified target process address.
    let ok = unsafe {
        ReadProcessMemory(
            handle,
            addr as *const _,
            buf.as_mut_ptr().cast(),
            4,
            &mut read_bytes,
        )
    };
    if ok != 0 && read_bytes == 4 {
        Ok(i32::from_le_bytes(buf))
    } else {
        Err(last_win32_error())
    }
}

fn write_i32_mem(handle: HANDLE, addr: u64, val: i32) -> Result<(), i32> {
    let buf = val.to_le_bytes();
    let mut written: usize = 0;
    // SAFETY: Writing 4 bytes to verified `.data` target address.
    let ok =
        unsafe { WriteProcessMemory(handle, addr as *mut _, buf.as_ptr().cast(), 4, &mut written) };
    if ok != 0 && written == 4 {
        Ok(())
    } else {
        Err(last_win32_error())
    }
}

fn checked_session_wait(signal: u32, error: impl FnOnce() -> i32) -> Result<u32, i32> {
    if signal == WAIT_FAILED {
        Err(error())
    } else {
        Ok(signal)
    }
}

fn agent_log(now: i64, mode: &str, api: &str, error: i32, result: &str) {
    logger::log_info(
        "Agent",
        &format!("ms={now} mode={mode} stage=Agent api={api} error={error} result={result}"),
    );
}

fn agent_result_label(fallback: bool) -> &'static str {
    if fallback { "Fallback" } else { "Retry" }
}

#[cfg(test)]
#[path = "engine/v52_agent_reconnect_tests.rs"]
mod v52_agent_reconnect_tests;

#[derive(Clone, Copy, PartialEq, Eq, Debug)]
enum AgentBeatDecision {
    Active,
    Retry(i32),
    Fallback(i32),
}

#[derive(Clone, Copy, PartialEq, Eq, Debug)]
enum AgentWaitDecision {
    Active,
    Waiting,
    Retry(i32),
    Fallback(i32),
}

fn agent_failure_code(reply: &fps_agent::AgentReply) -> i32 {
    if reply.last_error == 0 {
        299
    } else {
        reply.last_error
    }
}

fn record_agent_failure(failures: &mut u32) -> bool {
    *failures = failures.saturating_add(1);
    if *failures >= AGENT_CONSECUTIVE_FAILURE_LIMIT {
        *failures = 0;
        true
    } else {
        false
    }
}

fn classify_agent_heartbeat(
    result: Result<fps_agent::AgentReply, i32>,
    failures: &mut u32,
) -> AgentBeatDecision {
    match result {
        Ok(reply) if fps_agent::is_active(&reply) => {
            *failures = 0;
            AgentBeatDecision::Active
        }
        Ok(reply) => {
            let code = agent_failure_code(&reply);
            if record_agent_failure(failures) {
                AgentBeatDecision::Fallback(code)
            } else {
                AgentBeatDecision::Retry(code)
            }
        }
        Err(code) => {
            if record_agent_failure(failures) {
                AgentBeatDecision::Fallback(code)
            } else {
                AgentBeatDecision::Retry(code)
            }
        }
    }
}

fn classify_agent_waiting(
    result: Result<fps_agent::AgentReply, i32>,
    failures: &mut u32,
) -> AgentWaitDecision {
    match result {
        Ok(reply) if fps_agent::is_active(&reply) => {
            *failures = 0;
            AgentWaitDecision::Active
        }
        Ok(reply) if reply.state == fps_agent::STATE_WAITING => {
            *failures = 0;
            AgentWaitDecision::Waiting
        }
        Ok(reply) => {
            let code = agent_failure_code(&reply);
            if record_agent_failure(failures) {
                AgentWaitDecision::Fallback(code)
            } else {
                AgentWaitDecision::Retry(code)
            }
        }
        Err(code) => {
            if record_agent_failure(failures) {
                AgentWaitDecision::Fallback(code)
            } else {
                AgentWaitDecision::Retry(code)
            }
        }
    }
}

/// Result of one worker-path agent request (`host.apply` over real IPC) under the consecutive
/// failure policy. Shared by the initial Apply and the WAITING retry path so tests exercise the
/// exact decision path used by the worker.
#[derive(Clone, Copy, PartialEq, Eq, Debug)]
enum AgentApplyAttempt {
    Active(fps_agent::AgentReply),
    Waiting,
    Retry(i32),
    Fallback(i32),
}

/// v5.1 G2: every worker Apply (initial and WAITING retry) uses the same 3-consecutive-failure
/// policy as heartbeats. WAITING never counts as a failure and resets the streak; a healthy
/// Active reply resets it too. The `HostAgent::apply` call is real IPC, so tests injecting pipe
/// disconnects/replies exercise the worker's actual decision path rather than a pure helper.
#[allow(clippy::too_many_arguments)]
fn apply_agent_attempt(
    host: &mut HostAgent,
    foreground: i32,
    desired: i32,
    background_fps: i32,
    rva: u32,
    expected_size: u32,
    reduce_background: bool,
    failures: &mut u32,
) -> AgentApplyAttempt {
    let result = host.apply(
        foreground,
        desired,
        background_fps,
        rva,
        expected_size,
        reduce_background,
    );
    let reply = result.as_ref().ok().copied();
    match classify_agent_waiting(result, failures) {
        AgentWaitDecision::Active => AgentApplyAttempt::Active(reply.unwrap_or_default()),
        AgentWaitDecision::Waiting => AgentApplyAttempt::Waiting,
        AgentWaitDecision::Retry(code) => AgentApplyAttempt::Retry(code),
        AgentWaitDecision::Fallback(code) => AgentApplyAttempt::Fallback(code),
    }
}

/// Tracks the session's single read-only probe. It is consumed only when the session is ending
/// in a denial; transient denials that recover never consume it and never emit probe records.
#[derive(Default)]
struct ProbeGate {
    fired: bool,
}

impl ProbeGate {
    fn terminal_denial(&mut self, terminal: bool, denied: bool) -> bool {
        if terminal && denied && !self.fired {
            self.fired = true;
            true
        } else {
            false
        }
    }
}

/// Read-only, single-shot probe matrix at the terminal runtime AccessDenied. Logs independent
/// `stage=Probe` records (never a second `result=Stop`) and adds its duration to Trace.
#[allow(clippy::too_many_arguments)]
fn run_probe_once(
    trace: &mut Trace,
    args: &WorkerArgs,
    mode: &str,
    runtime: &Instant,
    cached_base: u64,
    fps_addr: u64,
) {
    let started = Instant::now();
    let data = probe::collect_old_handle(
        args.process_handle.raw(),
        args.process_id,
        cached_base,
        fps_addr,
    );
    trace.add_probe_ms(started.elapsed().as_millis() as u64);
    let now = runtime.elapsed().as_millis() as i64;
    let emit = |line: String| logger::log_info("Module", &line);
    emit(trace.probe_granted(
        mode,
        now,
        "Denied",
        "NtQueryObject",
        data.granted.unwrap_or(Err(-1)),
    ));
    emit(trace.probe_env(mode, now, &args.probe_env));
    let err_u32 = |r: &Option<probe::ProbeResult<u32>>| {
        r.as_ref()
            .map_or(-1, |x| x.as_ref().err().copied().unwrap_or(0))
    };
    emit(trace.probe_api(
        mode,
        now,
        "OldHandle",
        "EnumProcessModulesEx",
        err_u32(&data.enum_modules),
    ));
    emit(trace.probe_api(
        mode,
        now,
        "OldHandle",
        "GetModuleInformation",
        err_u32(&data.module_info),
    ));
    emit(trace.probe_api(
        mode,
        now,
        "OldHandle",
        "VirtualQueryEx",
        err_u32(&data.virtual_query),
    ));
    emit(
        trace.probe_api(
            mode,
            now,
            "OldHandle",
            "ReadProcessMemory",
            data.read_memory
                .as_ref()
                .map_or(-1, |x| x.as_ref().err().copied().unwrap_or(0)),
        ),
    );
    emit(trace.probe_api(
        mode,
        now,
        "OldHandle",
        "QueryFullProcessImageNameW",
        err_u32(&data.image_name),
    ));
    emit(trace.probe_api(
        mode,
        now,
        "OldHandle",
        "WaitForSingleObject",
        err_u32(&data.wait),
    ));
    let err_unit = |r: &Option<probe::ProbeResult<()>>| {
        r.as_ref()
            .map_or(-1, |x| x.as_ref().err().copied().unwrap_or(0))
    };
    emit(trace.probe_api(
        mode,
        now,
        "NewHandle",
        "OpenProcess/QueryLimited",
        err_unit(&data.open_limited),
    ));
    emit(trace.probe_api(
        mode,
        now,
        "NewHandle",
        "OpenProcess/VmRead",
        err_unit(&data.open_vm_read),
    ));
    emit(trace.probe_api(
        mode,
        now,
        "NewHandle",
        "OpenProcess/VmWrite",
        err_unit(&data.open_vm_write),
    ));
    emit(trace.probe_verdict(mode, now, probe::classify(&data)));
}

fn worker_loop(
    mut args: WorkerArgs,
    inner: Arc<Mutex<EngineInner>>,
    target_fps: Arc<AtomicI32>,
    effective_fps: Arc<AtomicI32>,
    sink: Arc<dyn EngineEventSink>,
) {
    let runtime = Instant::now();
    let mode_str = if !args.attached {
        "Launch"
    } else if args.automatic {
        "AutoAttach"
    } else {
        "Attach"
    };
    let mut next_recovery_log_ms: i64 = 0;
    let mut trace = Trace::new(args.process_created);
    let mut restore_result = 0;
    let mut denied = false;
    let mut end_reason = SessionEndReason::MonitoringError;
    let mut failure_reason: Option<String> = None;
    let mut failure_win32: i32 = 0;
    let mut handle_invalidated = false;
    let mut display_mgr: Option<DisplayManager> = None;
    let mut tracker: Option<WindowVisibilityTracker> = None;
    let mut window_attempts = 0u32;
    let mut restored = true;
    let mut recovery_pending = false;
    let mut validated_target = None;
    let mut last_own_write = None;
    let mut agent = args.agent.take();
    let mut agent_active = false;
    let mut agent_waiting = false;
    let mut agent_failures = 0u32;
    let mut probe_gate = ProbeGate::default();

    let raise_status = |msg: &str, sev: StatusSeverity| {
        let should = {
            let g = inner.lock().unwrap_or_else(|e| e.into_inner());
            !g.is_disposed && g.active_session_id == args.session_id
        };
        if should {
            sink.on_status_reported(msg, sev, args.session_id);
        }
    };

    let report_display = |msg: &str, sev: StatusSeverity| {
        {
            let mut g = inner.lock().unwrap_or_else(|e| e.into_inner());
            if !g.is_disposed && g.active_session_id == args.session_id {
                g.display_status = Some(msg.to_string());
            }
        }
        raise_status(msg, sev);
    };

    // Every stop signals both the flag and the event. Never poll a failed event in a busy loop.
    let stop_signaled = |a: &WorkerArgs| -> bool { a.stop_requested.load(Ordering::Acquire) };

    'session: {
        // Refuse any memory access when GetProcessTimes failed (never degrade to PID-only identity)
        let Some(created_ft) = args.process_created else {
            failure_win32 = args.start_time_err;
            let msg = if failure_win32 != 0 {
                format!(
                    "无法获取游戏进程启动时间 (GetProcessTimes 失败, Win32 Error {failure_win32})，进程身份验证失败，已停止内存读写。"
                )
            } else {
                "无法获取游戏进程启动时间 (GetProcessTimes 失败)，进程身份验证失败，已停止内存读写。"
                    .to_string()
            };
            raise_status(&msg, StatusSeverity::Error);
            failure_reason = Some(msg);
            break 'session;
        };

        // Defer first probe for freshly created process (avoids t=0 ERROR_PARTIAL_COPY)
        let initial_wait = if !args.attached {
            unsafe { WaitForSingleObject(args.stop_event.raw(), 75) }
        } else {
            258
        };
        if initial_wait == WAIT_FAILED {
            failure_win32 = last_win32_error();
            failure_reason = Some(format_process_check_error(failure_win32));
            break 'session;
        }
        if initial_wait == WAIT_OBJECT_0 {
            end_reason = SessionEndReason::UserStopped;
            break 'session;
        }

        // WaitForUnityModule
        let wait_start = Instant::now();
        let mut unity_base: u64 = 0;
        let mut unity_size: u32 = 0;
        let mut found_module = false;

        while !stop_signaled(&args)
            && (wait_start.elapsed().as_millis() as u64) < DEFAULT_MODULE_WAIT_TIMEOUT_MS
        {
            let (st, chk_err) = check_process_handle_status(args.process_handle.raw());
            if st == ProcessCheckStatus::Exited {
                end_reason = SessionEndReason::ConfirmedGameExit;
                raise_status("游戏进程已退出。", StatusSeverity::Info);
                break 'session;
            }
            if st == ProcessCheckStatus::CheckFailed {
                handle_invalidated = true;
                failure_win32 = chk_err;
                let check =
                    ModuleResult::fail(ModuleState::CheckFailed, "WaitForSingleObject", chk_err);
                logger::log_info(
                    "Module",
                    &check.format_log(
                        mode_str,
                        "Startup",
                        runtime.elapsed().as_millis() as i64,
                        0,
                        "CheckFailed",
                        "Stop",
                    ),
                );
                let msg = check.message();
                raise_status(&msg, StatusSeverity::Error);
                failure_reason = Some(msg);
                break 'session;
            }

            let QueryOutcome {
                result: q,
                proc: proc_st,
                proc_err,
                denied: was_denied,
            } = query_session_with_retry(
                &args,
                true,
                mode_str,
                &runtime,
                &mut next_recovery_log_ms,
                &mut trace,
            );
            if was_denied {
                denied = true;
            }
            if q.state == ModuleState::Found {
                unity_base = q.base;
                unity_size = q.size;
                found_module = true;
                break;
            }
            if q.state != ModuleState::Absent {
                if !denied && stop_signaled(&args) {
                    end_reason = SessionEndReason::UserStopped;
                    break 'session;
                }
                if proc_st == ProcessCheckStatus::Exited {
                    end_reason = SessionEndReason::ConfirmedGameExit;
                    raise_status("游戏进程已退出。", StatusSeverity::Info);
                    break 'session;
                }
                if proc_st == ProcessCheckStatus::CheckFailed {
                    handle_invalidated = true;
                    failure_win32 = proc_err;
                } else {
                    failure_win32 = q.error;
                }
                let mut msg = q.message();
                if failure_win32 == 299 {
                    msg.push_str(" 启动时模块信息读取不完整，未继续重试。请确认游戏状态。");
                }
                raise_status(&msg, StatusSeverity::Error);
                failure_reason = Some(msg);
                break 'session;
            }

            let wait = unsafe {
                WaitForSingleObject(args.stop_event.raw(), DEFAULT_MODULE_POLL_INTERVAL_MS)
            };
            if wait == WAIT_FAILED {
                failure_win32 = last_win32_error();
                failure_reason = Some(format_process_check_error(failure_win32));
                break 'session;
            }
            if wait == WAIT_OBJECT_0 {
                end_reason = SessionEndReason::UserStopped;
                break 'session;
            }
        }

        if !found_module {
            if stop_signaled(&args) {
                end_reason = SessionEndReason::UserStopped;
                break 'session;
            }
            let timeout = ModuleResult::fail(ModuleState::Timeout, "WaitForUnityModule", 0);
            logger::log_info(
                "Module",
                &timeout.format_log(
                    mode_str,
                    "Startup",
                    runtime.elapsed().as_millis() as i64,
                    0,
                    "Running",
                    "Timeout",
                ),
            );
            let msg = timeout.message();
            raise_status(&msg, StatusSeverity::Error);
            failure_reason = Some(msg);
            break 'session;
        }

        // Verify EXE and UnityPlayer.dll mapped images
        if !args.files.matches_process(args.process_handle.raw()) {
            let f = if args.files.failure.state != ModuleState::Unknown {
                args.files.failure.clone()
            } else {
                ModuleResult::fail(ModuleState::IdentityFailed, "Startup/EXE", 0)
            };
            denied = f.state == ModuleState::AccessDenied;
            failure_win32 = f.error;
            logger::log_info(
                "Module",
                &f.format_log(
                    mode_str,
                    "Startup/EXE",
                    runtime.elapsed().as_millis() as i64,
                    0,
                    "Unverified",
                    "Stop",
                ),
            );
            let msg = f.message();
            raise_status(&msg, StatusSeverity::Error);
            failure_reason = Some(msg);
            break 'session;
        }

        if !args
            .files
            .matches_module(args.process_handle.raw(), unity_base)
        {
            let f = if args.files.failure.state != ModuleState::Unknown {
                args.files.failure.clone()
            } else {
                ModuleResult::fail(ModuleState::IdentityFailed, "Startup/DLL", 0)
            };
            denied = f.state == ModuleState::AccessDenied;
            failure_win32 = f.error;
            logger::log_info(
                "Module",
                &f.format_log(
                    mode_str,
                    "Startup/DLL",
                    runtime.elapsed().as_millis() as i64,
                    0,
                    "Unverified",
                    "Stop",
                ),
            );
            let msg = f.message();
            raise_status(&msg, StatusSeverity::Error);
            failure_reason = Some(msg);
            break 'session;
        }

        logger::log_runtime_module(unity_base, unity_size, "Loaded");

        if args.expected_image_size > 0 && unity_size != args.expected_image_size {
            let msg = format!(
                "运行时 UnityPlayer.dll 模块大小 (0x{:X}) 与磁盘 PE 映像 (0x{:X}) 不一致，已停止写入。",
                unity_size, args.expected_image_size
            );
            logger::log_runtime_module(unity_base, unity_size, "DiskSizeMismatch");
            raise_status(&msg, StatusSeverity::Error);
            failure_reason = Some(msg);
            break 'session;
        }

        let Some(_) = try_compute_target_address(unity_base as i64, unity_size, args.fps_rva)
        else {
            let msg = format!(
                "目标地址越界（RVA: 0x{:X}，模块大小: 0x{:X}），已中止写入。",
                args.fps_rva, unity_size
            );
            raise_status(&msg, StatusSeverity::Error);
            failure_reason = Some(msg);
            break 'session;
        };

        let transitioned = {
            let mut g = inner.lock().unwrap_or_else(|e| e.into_inner());
            if !g.is_disposed
                && g.active_session_id == args.session_id
                && !args.stop_requested.load(Ordering::Acquire)
            {
                g.state = EngineState::Monitoring;
                true
            } else {
                false
            }
        };
        if !transitioned {
            end_reason = if args.stop_requested.load(Ordering::Acquire) {
                SessionEndReason::UserStopped
            } else {
                SessionEndReason::MonitoringError
            };
            break 'session;
        }

        if args.options.as_ref().is_some_and(|o| o.reduce_background) {
            let tr =
                WindowVisibilityTracker::start(args.process_id, args.fps_changed_event.clone());
            if tr.started() {
                tracker = Some(tr);
            } else {
                raise_status(
                    "可见性监控启动失败，已保留前台目标。",
                    StatusSeverity::Warning,
                );
            }
        }
        sink.on_state_changed(EngineState::Monitoring);

        // Baseline GrantedAccess is captured once for the live session, independent of outcome.
        let baseline_granted = probe::query_granted_access(args.process_handle.raw());
        let baseline_now = runtime.elapsed().as_millis() as i64;
        logger::log_info(
            "Module",
            &trace.probe_granted(
                mode_str,
                baseline_now,
                "Baseline",
                "NtQueryObject",
                baseline_granted,
            ),
        );
        let raw_env_line = trace.probe_env(mode_str, baseline_now, &args.probe_env);
        logger::log_info("Module", &raw_env_line);

        // Agent fast path: the host never enumerates or reads/writes target memory again.
        if let Some(ref mut host) = agent {
            let fg = target_fps.load(Ordering::Acquire);
            let (bg, reduce) = args
                .options
                .as_ref()
                .map_or((30, false), |o| (o.background_fps, o.reduce_background));
            match apply_agent_attempt(
                host,
                fg,
                fg,
                bg,
                args.fps_rva,
                args.expected_image_size,
                reduce,
                &mut agent_failures,
            ) {
                AgentApplyAttempt::Active(reply) => {
                    agent_active = true;
                    agent_failures = 0;
                    effective_fps.store(reply.effective_fps, Ordering::Release);
                    agent_log(baseline_now, mode_str, "Agent/Apply", 0, "Active");
                }
                AgentApplyAttempt::Waiting => {
                    // Target frame-rate global is not initialized yet. Keep the injected agent
                    // and retry Apply over IPC only; there is no total waiting deadline.
                    agent_waiting = true;
                    agent_failures = 0;
                    raise_status(
                        "内置帧率代理已注入，等待游戏帧率变量就绪…",
                        StatusSeverity::Info,
                    );
                }
                AgentApplyAttempt::Retry(code) => {
                    agent_log(baseline_now, mode_str, "Agent/Apply", code, "Retry");
                    agent_waiting = true;
                    raise_status(
                        "内置帧率代理首次通信失败，正在等待重试…",
                        StatusSeverity::Warning,
                    );
                }
                AgentApplyAttempt::Fallback(code) => {
                    agent_log(baseline_now, mode_str, "Agent/Apply", code, "Fallback");
                    raise_status(
                        "内置帧率代理初始化未通过，已回退外部监控。",
                        StatusSeverity::Warning,
                    );
                    agent = None;
                }
            }
        }

        let initial_base = unity_base;
        let initial_size = unity_size;
        let mut last_applied_fps: i32 = -999;
        let mut consecutive_read_errors = 0u32;
        let mut consecutive_invalid_values = 0u32;
        let wait_handles = [
            args.stop_event.raw(),
            args.fps_changed_event.raw(),
            args.process_handle.raw(),
        ];

        let record = |trace: &mut Trace, api: &str, error: i32, process| {
            trace.record(
                &ModuleResult::fail(ModuleState::CheckFailed, api, error),
                mode_str,
                "Runtime",
                &runtime,
                process,
            );
        };
        while !stop_signaled(&args) {
            let (proc_st, proc_err) = check_process_handle_status(args.process_handle.raw());
            if proc_st == ProcessCheckStatus::Exited {
                end_reason = SessionEndReason::ConfirmedGameExit;
                raise_status("游戏已退出，等待下次启动。", StatusSeverity::Info);
                break 'session;
            }
            if proc_st == ProcessCheckStatus::CheckFailed {
                handle_invalidated = true;
                failure_win32 = proc_err;
                let check =
                    ModuleResult::fail(ModuleState::CheckFailed, "WaitForSingleObject", proc_err);
                let msg = trace.failure(
                    &check,
                    mode_str,
                    "Runtime",
                    &runtime,
                    ProcessCheckStatus::CheckFailed,
                );
                raise_status(&msg, StatusSeverity::Error);
                failure_reason = Some(msg);
                break 'session;
            }

            // Shared display / visibility / desired-FPS tick for both agent and external routes.
            // Apply Display / Window / Priority settings once game window appears
            let mut slow_display_op = false;
            if args.apply_display_settings
                && display_mgr.is_none()
                && window_attempts < 60
                && let Some(ref opts) = args.options
                && (opts.window_mode != WindowMode::Unchanged
                    || opts.change_desktop
                    || opts.priority != 0)
            {
                window_attempts += 1;
                let hwnd = display::game_window(args.process_id, created_ft);
                if !hwnd.is_null() && !display::is_iconic_hwnd(hwnd) {
                    slow_display_op = true;
                    let mut dm = DisplayManager::new(None);
                    match dm.apply(
                        opts,
                        args.process_id,
                        created_ft,
                        args.process_handle.raw(),
                        hwnd,
                        args.attached,
                    ) {
                        Ok(status) => {
                            if dm.last_apply_priority_failed {
                                {
                                    let mut g = inner.lock().unwrap_or_else(|e| e.into_inner());
                                    g.last_priority_warning = Some(status.clone());
                                    g.last_priority_session_id = args.session_id;
                                }
                                report_display(&status, StatusSeverity::Warning);
                            } else {
                                report_display(&status, StatusSeverity::Info);
                            }
                            display_mgr = Some(dm);
                        }
                        Err(e) => {
                            window_attempts = 60;
                            let rec = dm.restore(args.process_handle.raw()).unwrap_or_default();
                            if !rec.is_empty() {
                                recovery_pending = true;
                                display_mgr = Some(dm);
                            }
                            report_display(
                                &format!("显示设置未应用：{e}{rec}"),
                                StatusSeverity::Error,
                            );
                        }
                    }
                } else if window_attempts == 60 {
                    report_display("未找到可管理的游戏窗口。", StatusSeverity::Error);
                }
            }

            if !recovery_pending && let Some(ref mut dm) = display_mgr {
                match dm.refresh_topology(runtime.elapsed().as_millis() as i64) {
                    Ok(Some(change)) => report_display(&change, StatusSeverity::Info),
                    Ok(None) => {}
                    Err(e) => {
                        let rec = dm.restore(args.process_handle.raw()).unwrap_or_default();
                        recovery_pending = !rec.is_empty();
                        report_display(&format!("窗口调整失败：{e}{rec}"), StatusSeverity::Error);
                    }
                }
            }

            // Compute desired FPS considering window occlusion
            let foreground = target_fps.load(Ordering::Acquire);
            let mut desired_fps = foreground;
            let mut visibility = WindowVisibility::Unknown;
            if let Some(ref tr) = tracker {
                let vis = tr.state();
                visibility = vis;
                args.visibility_state.store(vis as u32, Ordering::Release);
                if vis == WindowVisibility::NotVisible
                    && let Err(identity) = discovery::is_current(
                        args.process_handle.raw(),
                        args.process_id,
                        created_ft,
                    )
                {
                    failure_win32 = identity.error;
                    let (check_st, check_err) =
                        check_process_handle_status(args.process_handle.raw());
                    if identity.state == ModuleState::Exited
                        || check_st == ProcessCheckStatus::Exited
                    {
                        end_reason = SessionEndReason::ConfirmedGameExit;
                    }
                    if check_st == ProcessCheckStatus::CheckFailed && failure_win32 == 0 {
                        failure_win32 = check_err;
                    }
                    let msg = trace.failure(&identity, mode_str, "Visibility", &runtime, check_st);
                    raise_status(&msg, StatusSeverity::Error);
                    failure_reason = Some(msg);
                    break 'session;
                }
                if let Some(ref opts) = args.options {
                    desired_fps = limit_fps(desired_fps, opts.background_fps, vis);
                }
            }

            if agent_waiting {
                let now = runtime.elapsed().as_millis() as i64;
                let bg_fps = args.options.as_ref().map_or(30, |o| o.background_fps);
                let reduce = args.options.as_ref().is_some_and(|o| o.reduce_background);
                let foreground = target_fps.load(Ordering::Acquire);
                let attempt = match agent.as_mut() {
                    Some(host) => apply_agent_attempt(
                        host,
                        foreground,
                        desired_fps,
                        bg_fps,
                        args.fps_rva,
                        args.expected_image_size,
                        reduce,
                        &mut agent_failures,
                    ),
                    None => AgentApplyAttempt::Fallback(6),
                };
                match attempt {
                    AgentApplyAttempt::Active(reply) => {
                        agent_waiting = false;
                        agent_active = true;
                        effective_fps.store(reply.effective_fps, Ordering::Release);
                        last_applied_fps = desired_fps;
                        agent_log(now, mode_str, "Agent/Apply", 0, "Active");
                        trace.verified(now, foreground, desired_fps, visibility, true);
                        let tag = if desired_fps < foreground {
                            "后台"
                        } else {
                            "帧率"
                        };
                        raise_status(
                            &format!("{tag}上限已核对为 {desired_fps} FPS"),
                            StatusSeverity::Info,
                        );
                    }
                    AgentApplyAttempt::Waiting => {
                        // Keep the connection and retry Apply indefinitely while the process is
                        // alive; no total deadline discards slow-starting machines.
                    }
                    AgentApplyAttempt::Retry(code) => {
                        agent_log(
                            now,
                            mode_str,
                            "Agent/Apply",
                            code,
                            agent_result_label(false),
                        );
                    }
                    AgentApplyAttempt::Fallback(code) => {
                        agent_log(now, mode_str, "Agent/Apply", code, agent_result_label(true));
                        raise_status(
                            "内置帧率代理连续通信失败，已回退外部监控。",
                            StatusSeverity::Warning,
                        );
                        // Drop the connection (closes the pipe; agent restores on disconnect)
                        // and continue into the external route in this same loop tick.
                        agent = None;
                        agent_waiting = false;
                    }
                }
                if agent_waiting {
                    // SAFETY: all three handles are owned by args.
                    let signaled = unsafe {
                        WaitForMultipleObjects(
                            3,
                            wait_handles.as_ptr(),
                            0,
                            AGENT_WAITING_RETRY_INTERVAL_MS,
                        )
                    };
                    if let Err(error) = checked_session_wait(signaled, last_win32_error) {
                        failure_win32 = error;
                        record(
                            &mut trace,
                            "WaitForMultipleObjects",
                            failure_win32,
                            ProcessCheckStatus::CheckFailed,
                        );
                        let msg = format_process_check_error(failure_win32);
                        raise_status(&msg, StatusSeverity::Error);
                        failure_reason = Some(msg);
                        break 'session;
                    }
                    if signaled == WAIT_OBJECT_0 || args.stop_requested.load(Ordering::Acquire) {
                        end_reason = SessionEndReason::UserStopped;
                        break 'session;
                    }
                    continue;
                }
            }

            if agent_active {
                let now = runtime.elapsed().as_millis() as i64;
                let bg_fps = args.options.as_ref().map_or(30, |o| o.background_fps);
                let result = match agent.as_mut() {
                    Some(host) => host.poll(desired_fps, bg_fps),
                    None => Err(6),
                };
                let effective = match &result {
                    Ok(reply) => reply.effective_fps,
                    Err(_) => 0,
                };
                match classify_agent_heartbeat(result, &mut agent_failures) {
                    AgentBeatDecision::Active => {
                        effective_fps.store(effective, Ordering::Release);
                        trace.verified(now, foreground, desired_fps, visibility, true);
                        if last_applied_fps != desired_fps {
                            last_applied_fps = desired_fps;
                            let tag = if desired_fps < target_fps.load(Ordering::Acquire) {
                                "后台"
                            } else {
                                "帧率"
                            };
                            raise_status(
                                &format!("{tag}上限已核对为 {desired_fps} FPS"),
                                StatusSeverity::Info,
                            );
                        }
                    }
                    AgentBeatDecision::Retry(code) => {
                        // A transient IPC/agent error must not end the session. Keep the
                        // connection; only consecutive failures reaching the threshold fall back.
                        agent_log(
                            now,
                            mode_str,
                            "Agent/Heartbeat",
                            code,
                            agent_result_label(false),
                        );
                    }
                    AgentBeatDecision::Fallback(code) => {
                        agent_log(
                            now,
                            mode_str,
                            "Agent/Heartbeat",
                            code,
                            agent_result_label(true),
                        );
                        raise_status(
                            "内置帧率代理连续通信失败，已回退外部监控。",
                            StatusSeverity::Warning,
                        );
                        // Truly switch back to the external route: drop the agent connection,
                        // then this same iteration falls through to query/write externally. If
                        // external access is already cut by error 5, the normal terminal denial
                        // path runs the probe and stops safely.
                        agent = None;
                        agent_active = false;
                    }
                }
                if agent_active {
                    // SAFETY: all three handles are owned by args.
                    let signaled = unsafe {
                        WaitForMultipleObjects(
                            3,
                            wait_handles.as_ptr(),
                            0,
                            DEFAULT_FPS_POLL_INTERVAL_MS,
                        )
                    };
                    if let Err(error) = checked_session_wait(signaled, last_win32_error) {
                        failure_win32 = error;
                        record(
                            &mut trace,
                            "WaitForMultipleObjects",
                            failure_win32,
                            ProcessCheckStatus::CheckFailed,
                        );
                        let msg = format_process_check_error(failure_win32);
                        raise_status(&msg, StatusSeverity::Error);
                        failure_reason = Some(msg);
                        break 'session;
                    }
                    if signaled == WAIT_OBJECT_0 || args.stop_requested.load(Ordering::Acquire) {
                        end_reason = SessionEndReason::UserStopped;
                        break 'session;
                    }
                    continue;
                }
            }

            let QueryOutcome {
                result: q,
                proc: q_proc_st,
                denied: was_denied,
                ..
            } = query_session_with_retry(
                &args,
                false,
                mode_str,
                &runtime,
                &mut next_recovery_log_ms,
                &mut trace,
            );
            if q.state != ModuleState::Found {
                // Only a terminal state may consume the single probe. A transient denial that
                // recovered into Found never reaches this branch and never emits probe records.
                denied = was_denied;
                if probe_gate.terminal_denial(true, was_denied) {
                    let addr = validated_target
                        .map(|(_, address, _)| address)
                        .filter(|address| *address != 0)
                        .unwrap_or_else(|| {
                            try_compute_target_address(
                                initial_base as i64,
                                initial_size,
                                args.fps_rva,
                            )
                            .unwrap_or(0)
                        });
                    run_probe_once(&mut trace, &args, mode_str, &runtime, initial_base, addr);
                }
                if q_proc_st == ProcessCheckStatus::Exited {
                    end_reason = SessionEndReason::ConfirmedGameExit;
                    raise_status("游戏已退出，等待下次启动。", StatusSeverity::Info);
                    break 'session;
                }
                handle_invalidated = q_proc_st == ProcessCheckStatus::CheckFailed;
                failure_win32 = q.error;
                if q.state == ModuleState::Cancelled && !denied {
                    end_reason = SessionEndReason::UserStopped;
                    break 'session;
                }
                let msg = trace.failure(&q, mode_str, "Runtime", &runtime, q_proc_st);
                raise_status(&msg, StatusSeverity::Error);
                failure_reason = Some(msg);
                break 'session;
            }
            // Recovered/healthy query: clear any sticky transient denial from this tick.
            denied = false;

            let cur_base = q.base;
            let cur_size = q.size;
            if cur_base != initial_base
                || cur_size != initial_size
                || !args.files.matches_process(args.process_handle.raw())
                || !args
                    .files
                    .matches_module(args.process_handle.raw(), cur_base)
            {
                let f = if args.files.failure.state != ModuleState::Unknown {
                    args.files.failure.clone()
                } else {
                    ModuleResult::fail(ModuleState::IdentityFailed, "Runtime/Images", 0)
                };
                denied = f.state == ModuleState::AccessDenied;
                failure_win32 = f.error;
                logger::log_runtime_module(cur_base, cur_size, "ReloadedMismatch");
                let (check_st, check_err) = check_process_handle_status(args.process_handle.raw());
                if probe_gate.terminal_denial(true, denied) {
                    let probe_addr =
                        try_compute_target_address(cur_base as i64, cur_size, args.fps_rva)
                            .unwrap_or(0);
                    run_probe_once(&mut trace, &args, mode_str, &runtime, cur_base, probe_addr);
                }
                if check_st == ProcessCheckStatus::Exited {
                    end_reason = SessionEndReason::ConfirmedGameExit;
                } else if check_st == ProcessCheckStatus::CheckFailed && failure_win32 == 0 {
                    failure_win32 = check_err;
                }
                let msg = trace.failure(&f, mode_str, "Runtime", &runtime, check_st);
                raise_status(&msg, StatusSeverity::Error);
                failure_reason = Some(msg);
                break 'session;
            }

            let Some(new_addr) =
                try_compute_target_address(cur_base as i64, cur_size, args.fps_rva)
            else {
                record(&mut trace, "Target/Range", 0, ProcessCheckStatus::Running);
                let msg = format!(
                    "目标地址越界（RVA: 0x{:X}，模块大小: 0x{:X}），已停止写入。",
                    args.fps_rva, cur_size
                );
                raise_status(&msg, StatusSeverity::Error);
                failure_reason = Some(msg);
                break 'session;
            };
            let fps_addr = new_addr;

            if !args
                .files
                .can_access_target(args.process_handle.raw(), cur_base, fps_addr)
            {
                let f = args.files.failure.clone();
                denied = f.state == ModuleState::AccessDenied;
                failure_win32 = f.error;
                let (check_st, _) = check_process_handle_status(args.process_handle.raw());
                if probe_gate.terminal_denial(true, denied) {
                    run_probe_once(&mut trace, &args, mode_str, &runtime, cur_base, fps_addr);
                }
                let msg = trace.failure(&f, mode_str, "Runtime", &runtime, check_st);
                raise_status(&msg, StatusSeverity::Error);
                failure_reason = Some(msg);
                break 'session;
            }

            validated_target = Some((cur_base, fps_addr, created_ft));
            if !AppConfig::is_valid_fps(desired_fps) {
                record(&mut trace, "Target/Limit", 0, ProcessCheckStatus::Running);
                let msg = format!(
                    "目标帧率超出合法范围 ({}~{})，已拒绝写入。",
                    pp_core::config::MIN_FPS,
                    pp_core::config::MAX_FPS
                );
                raise_status(&msg, StatusSeverity::Error);
                failure_reason = Some(msg);
                break 'session;
            }

            match read_u32_mem(args.process_handle.raw(), fps_addr) {
                Ok(current_val) => {
                    consecutive_read_errors = 0;
                    let sane = current_val == EXPECTED_INITIAL_TARGET_FRAME_RATE
                        || (1..=SANE_MAX_READ_FPS).contains(&current_val);
                    if !sane {
                        consecutive_invalid_values += 1;
                        if consecutive_invalid_values >= DEFAULT_MAX_CONSECUTIVE_INVALID_VALUES {
                            record(&mut trace, "Target/Value", 0, ProcessCheckStatus::Running);
                            let msg = format!(
                                "读取到的帧率内存值异常 ({current_val})，为防止误写已停止解锁。"
                            );
                            raise_status(&msg, StatusSeverity::Error);
                            failure_reason = Some(msg);
                            break 'session;
                        }
                    } else {
                        consecutive_invalid_values = 0;
                        if last_own_write != Some((cur_base, fps_addr, current_val)) {
                            last_own_write = None;
                        }
                        if current_val == desired_fps {
                            trace.verified(
                                runtime.elapsed().as_millis() as i64,
                                foreground,
                                desired_fps,
                                visibility,
                                last_own_write.is_some(),
                            );
                        }
                        if current_val != desired_fps {
                            if stop_signaled(&args) {
                                end_reason = SessionEndReason::UserStopped;
                                break 'session;
                            }
                            if let Err(pid_fail) = discovery::is_current(
                                args.process_handle.raw(),
                                args.process_id,
                                created_ft,
                            ) {
                                failure_win32 = pid_fail.error;
                                let (check_st, check_err) =
                                    check_process_handle_status(args.process_handle.raw());
                                if pid_fail.state == ModuleState::Exited
                                    || check_st == ProcessCheckStatus::Exited
                                {
                                    end_reason = SessionEndReason::ConfirmedGameExit;
                                }
                                if check_st == ProcessCheckStatus::CheckFailed && failure_win32 == 0
                                {
                                    failure_win32 = check_err;
                                }
                                let msg = trace.failure(
                                    &pid_fail,
                                    mode_str,
                                    "BeforeWrite",
                                    &runtime,
                                    check_st,
                                );
                                raise_status(&msg, StatusSeverity::Error);
                                failure_reason = Some(msg);
                                break 'session;
                            }
                            // Identity (`matches_process`, `matches_module`, `can_access_target`)
                            // was already verified at the start of this tick on the pinned kernel HANDLE;
                            // only re-run full image/module verification if a slow display apply ran
                            // earlier in the same tick (A6). Always keep `discovery::is_current`.
                            if slow_display_op
                                && (!args.files.matches_process(args.process_handle.raw())
                                    || !args
                                        .files
                                        .matches_module(args.process_handle.raw(), cur_base)
                                    || !args.files.can_access_target(
                                        args.process_handle.raw(),
                                        cur_base,
                                        fps_addr,
                                    ))
                            {
                                let f = args.files.failure.clone();
                                denied = f.state == ModuleState::AccessDenied;
                                failure_win32 = f.error;
                                let (check_st, _) =
                                    check_process_handle_status(args.process_handle.raw());
                                if probe_gate.terminal_denial(true, denied) {
                                    run_probe_once(
                                        &mut trace, &args, mode_str, &runtime, cur_base, fps_addr,
                                    );
                                }
                                let msg =
                                    trace.failure(&f, mode_str, "BeforeWrite", &runtime, check_st);
                                raise_status(&msg, StatusSeverity::Error);
                                failure_reason = Some(msg);
                                break 'session;
                            }
                            if stop_signaled(&args) {
                                end_reason = SessionEndReason::UserStopped;
                                break 'session;
                            }
                            // Re-read latest target in case user or visibility changed during verification
                            let mut latest = target_fps.load(Ordering::Acquire);
                            if let (Some(tr), Some(opts)) = (&tracker, &args.options) {
                                latest = limit_fps(latest, opts.background_fps, tr.state());
                            }
                            if latest != desired_fps {
                                continue;
                            }

                            match write_i32_mem(args.process_handle.raw(), fps_addr, desired_fps) {
                                Ok(()) => match read_u32_mem(args.process_handle.raw(), fps_addr) {
                                    Ok(rb) if rb == desired_fps => {
                                        last_own_write = Some((cur_base, fps_addr, desired_fps));
                                        trace.verified(
                                            runtime.elapsed().as_millis() as i64,
                                            foreground,
                                            desired_fps,
                                            visibility,
                                            true,
                                        );
                                        effective_fps.store(desired_fps, Ordering::Release);
                                        if last_applied_fps != desired_fps {
                                            last_applied_fps = desired_fps;
                                            let tag = if desired_fps
                                                < target_fps.load(Ordering::Acquire)
                                            {
                                                "后台"
                                            } else {
                                                "帧率"
                                            };
                                            raise_status(
                                                &format!("{tag}上限已核对为 {desired_fps} FPS"),
                                                StatusSeverity::Info,
                                            );
                                        }
                                    }
                                    Ok(_) => {
                                        record(
                                            &mut trace,
                                            "Target/Readback",
                                            0,
                                            ProcessCheckStatus::Running,
                                        );
                                        let msg = "写入帧率后回读不一致，已停止监控。".to_string();
                                        raise_status(&msg, StatusSeverity::Error);
                                        failure_reason = Some(msg);
                                        break 'session;
                                    }
                                    Err(read_err) => {
                                        failure_win32 = read_err;
                                        if probe_gate.terminal_denial(true, read_err == 5) {
                                            run_probe_once(
                                                &mut trace, &args, mode_str, &runtime, cur_base,
                                                fps_addr,
                                            );
                                        }
                                        record(
                                            &mut trace,
                                            "ReadProcessMemory/Readback",
                                            read_err,
                                            ProcessCheckStatus::Running,
                                        );
                                        let msg = if read_err == 5 {
                                            trace.failure(
                                                &ModuleResult::fail(
                                                    ModuleState::AccessDenied,
                                                    "ReadProcessMemory/Readback",
                                                    read_err,
                                                ),
                                                mode_str,
                                                "Runtime",
                                                &runtime,
                                                ProcessCheckStatus::Running,
                                            )
                                        } else {
                                            "写入帧率后回读不一致，已停止监控。".to_string()
                                        };
                                        raise_status(&msg, StatusSeverity::Error);
                                        failure_reason = Some(msg);
                                        break 'session;
                                    }
                                },
                                Err(write_err) => {
                                    let (after_st, _) =
                                        check_process_handle_status(args.process_handle.raw());
                                    if after_st == ProcessCheckStatus::Exited {
                                        end_reason = SessionEndReason::ConfirmedGameExit;
                                        raise_status(
                                            "游戏已退出，等待下次启动。",
                                            StatusSeverity::Info,
                                        );
                                        break 'session;
                                    }
                                    handle_invalidated = after_st
                                        == ProcessCheckStatus::CheckFailed
                                        || write_err == ERROR_INVALID_HANDLE as i32;
                                    failure_win32 = write_err;
                                    let msg = if write_err == 5 {
                                        if probe_gate.terminal_denial(true, true) {
                                            run_probe_once(
                                                &mut trace, &args, mode_str, &runtime, cur_base,
                                                fps_addr,
                                            );
                                        }
                                        trace.failure(
                                            &ModuleResult::fail(
                                                ModuleState::AccessDenied,
                                                "WriteProcessMemory",
                                                write_err,
                                            ),
                                            mode_str,
                                            "Runtime",
                                            &runtime,
                                            after_st,
                                        )
                                    } else {
                                        record(
                                            &mut trace,
                                            "WriteProcessMemory",
                                            write_err,
                                            after_st,
                                        );
                                        format_memory_error("写入帧率失败", write_err)
                                    };
                                    raise_status(&msg, StatusSeverity::Error);
                                    failure_reason = Some(msg);
                                    break 'session;
                                }
                            }
                        } else if last_applied_fps != desired_fps {
                            effective_fps.store(desired_fps, Ordering::Release);
                            last_applied_fps = desired_fps;
                            let tag = if desired_fps < target_fps.load(Ordering::Acquire) {
                                "后台"
                            } else {
                                "帧率"
                            };
                            raise_status(
                                &format!("{tag}上限已核对为 {desired_fps} FPS"),
                                StatusSeverity::Info,
                            );
                        }
                    }
                }
                Err(read_err) => {
                    if read_err == ERROR_ACCESS_DENIED as i32 {
                        failure_win32 = read_err;
                        if probe_gate.terminal_denial(true, true) {
                            run_probe_once(
                                &mut trace, &args, mode_str, &runtime, cur_base, fps_addr,
                            );
                        }
                        let msg = trace.failure(
                            &ModuleResult::fail(
                                ModuleState::AccessDenied,
                                "ReadProcessMemory",
                                read_err,
                            ),
                            mode_str,
                            "Runtime",
                            &runtime,
                            ProcessCheckStatus::Running,
                        );
                        raise_status(&msg, StatusSeverity::Error);
                        failure_reason = Some(msg);
                        break 'session;
                    }
                    let (after_st, after_err) =
                        check_process_handle_status(args.process_handle.raw());
                    if after_st == ProcessCheckStatus::Exited {
                        end_reason = SessionEndReason::ConfirmedGameExit;
                        raise_status("游戏已退出，等待下次启动。", StatusSeverity::Info);
                        break 'session;
                    }
                    if read_err == ERROR_INVALID_HANDLE as i32 {
                        handle_invalidated = true;
                        failure_win32 = read_err;
                        record(&mut trace, "ReadProcessMemory", read_err, after_st);
                        let msg = format_memory_error("读取游戏内存失败", read_err);
                        raise_status(&msg, StatusSeverity::Error);
                        failure_reason = Some(msg);
                        break 'session;
                    }
                    if after_st == ProcessCheckStatus::CheckFailed {
                        handle_invalidated = true;
                        failure_win32 = after_err;
                        record(
                            &mut trace,
                            "WaitForSingleObject",
                            after_err,
                            ProcessCheckStatus::CheckFailed,
                        );
                        let msg = format_process_check_error(after_err);
                        raise_status(&msg, StatusSeverity::Error);
                        failure_reason = Some(msg);
                        break 'session;
                    }
                    consecutive_read_errors += 1;
                    if consecutive_read_errors >= DEFAULT_MAX_CONSECUTIVE_READ_ERRORS {
                        failure_win32 = read_err;
                        record(&mut trace, "ReadProcessMemory", read_err, after_st);
                        let msg = format_memory_error("读取游戏内存失败", read_err);
                        raise_status(&msg, StatusSeverity::Error);
                        failure_reason = Some(msg);
                        break 'session;
                    }
                }
            }

            // Event-driven wait: wakes immediately on Stop, TargetFps/Visibility change, or Game Exit.
            // SAFETY: All three handles are owned by `args` (process handle opened with SYNCHRONIZE).
            let signaled = unsafe {
                WaitForMultipleObjects(3, wait_handles.as_ptr(), 0, DEFAULT_FPS_POLL_INTERVAL_MS)
            };
            if let Err(error) = checked_session_wait(signaled, last_win32_error) {
                failure_win32 = error;
                record(
                    &mut trace,
                    "WaitForMultipleObjects",
                    failure_win32,
                    ProcessCheckStatus::CheckFailed,
                );
                let msg = format_process_check_error(failure_win32);
                raise_status(&msg, StatusSeverity::Error);
                failure_reason = Some(msg);
                break 'session;
            }
            if signaled == WAIT_OBJECT_0 || args.stop_requested.load(Ordering::Acquire) {
                end_reason = SessionEndReason::UserStopped;
                break 'session;
            }
        }
        end_reason = SessionEndReason::UserStopped;
    }

    end_reason = end_reason.resolve(
        denied,
        failure_win32,
        args.stop_requested.load(Ordering::Acquire) && failure_reason.is_none(),
    );
    // === Finally cleanup (runs unconditionally on all exit paths) ===
    if let Some(mut tr) = tracker.take() {
        tr.stop();
    }
    let was_agent_active = agent_active;
    if let Some(mut host) = agent.take()
        && was_agent_active
    {
        let now = runtime.elapsed().as_millis() as i64;
        match host.stop_restore() {
            Ok(reply) => {
                let code = reply.restore;
                restore_result = if matches!(code, 1 | 2) { 1 } else { 2 };
                let error = if restore_result == 2 { code as i32 } else { 0 };
                agent_log(
                    now,
                    mode_str,
                    "Agent/StopRestore",
                    error,
                    if restore_result == 2 {
                        "Fallback"
                    } else {
                        "Restored"
                    },
                );
                if restore_result == 2 {
                    logger::log_warning(
                        "Session",
                        &format!(
                            "内置帧率代理未能恢复原值（{code}，{}）",
                            fps_agent::describe_restore(&reply)
                        ),
                    );
                }
                if end_reason == SessionEndReason::UserStopped {
                    let mut g = inner.lock().unwrap_or_else(|e| e.into_inner());
                    if g.next_session_id == args.session_id {
                        g.restoration = (args.session_id, restore_result);
                    }
                }
            }
            Err(err) => {
                restore_result = 2;
                agent_log(now, mode_str, "Agent/StopRestore", err, "Fallback");
                logger::log_warning(
                    "Session",
                    "内置帧率代理通信中断，无法恢复游戏原值，停止管理后需手动核对游戏内帧率。",
                );
                if end_reason == SessionEndReason::UserStopped {
                    let mut g = inner.lock().unwrap_or_else(|e| e.into_inner());
                    if g.next_session_id == args.session_id {
                        g.restoration = (args.session_id, restore_result);
                    }
                }
            }
        }
    }
    if end_reason == SessionEndReason::UserStopped && !was_agent_active {
        let raw = args.process_handle.raw();
        let target = target_fps.load(Ordering::Acquire);
        let mut restore = || -> Result<(), &'static str> {
            let (base, addr, created) = validated_target.ok_or("尚未验证目标")?;
            if !AppConfig::is_valid_fps(target)
                || discovery::is_current(raw, args.process_id, created).is_err()
            {
                return Err("进程已退出或身份变化");
            }
            if !args.files.matches_process(raw)
                || !args.files.matches_module(raw, base)
                || !args.files.can_access_target(raw, base, addr)
            {
                return Err("映像或目标状态变化");
            }
            let current = read_u32_mem(raw, addr).map_err(|_| "读取失败")?;
            let known = last_own_write
                .filter(|&(b, a, _)| b == base && a == addr)
                .map(|(_, _, v)| v);
            if !restore_decision(current, target, known)? {
                return Ok(());
            }
            if discovery::is_current(raw, args.process_id, created).is_err()
                || read_u32_mem(raw, addr) != Ok(current)
            {
                return Err("恢复前身份或目标已改变");
            }
            write_i32_mem(raw, addr, target).map_err(|_| "恢复写入失败")?;
            if read_u32_mem(raw, addr) != Ok(target) {
                return Err("恢复核验失败");
            }
            Ok(())
        };
        let outcome = restore();
        if let Err(reason) = outcome {
            logger::log_warning("Session", &format!("未恢复前台目标：{reason}"));
        }
        let mut g = inner.lock().unwrap_or_else(|e| e.into_inner());
        if g.next_session_id == args.session_id {
            restore_result = if outcome.is_ok() { 1 } else { 2 };
            g.restoration = (args.session_id, restore_result);
        }
    }
    if let Some(ref mut dm) = display_mgr {
        if let Some(recovery) = dm.restore(args.process_handle.raw()) {
            restored = false;
            {
                let mut g = inner.lock().unwrap_or_else(|e| e.into_inner());
                g.last_recovery_failure = Some(recovery.clone());
                g.last_recovery_session_id = args.session_id;
            }
            logger::log_warning("Display", &recovery);
            report_display(&recovery, StatusSeverity::Warning);
        } else {
            let mut g = inner.lock().unwrap_or_else(|e| e.into_inner());
            if g.active_session_id == args.session_id {
                g.last_recovery_failure = None;
                g.last_recovery_session_id = 0;
                g.display_status = None;
            }
        }
    }
    // B5: If monitoring ended in a retryable error and SHA-256 identity was deferred on a trusted
    // launch, materialize the exact full SHA-256 identity NOW while `args.files` still holds
    // continuous `FILE_SHARE_READ` locks on both binaries. Fail closed (no retry_meta) on error.
    let retry_identity = if end_reason.retryable(denied, failure_win32, handle_invalidated)
        && !args.stop_requested.load(Ordering::Acquire)
        && args.process_created.is_some()
    {
        if !args.identity.is_empty() {
            Some(args.identity.clone())
        } else {
            args.files.ensure_identity().ok().map(str::to_string)
        }
    } else {
        None
    };

    logger::log_info(
        "Module",
        &trace.summary(
            runtime.elapsed().as_millis() as i64,
            retry_identity.is_some(),
            restored,
            restore_result,
        ),
    );
    drop(args.files);

    let (is_current, state_to_notify, fire_game_exited) = {
        let mut g = inner.lock().unwrap_or_else(|e| e.into_inner());
        let is_cur = g.current.as_ref().is_some_and(|c| c.id == args.session_id)
            && g.active_session_id == args.session_id;
        if is_cur {
            let result = g.finish_session(
                args.session_id,
                &effective_fps,
                end_reason,
                restored && args.options.as_ref().is_some_and(|o| o.auto_close),
            );
            if result.1 == Some(EngineState::MonitoringError) {
                if !handle_invalidated {
                    if !denied
                        && failure_win32 != 5
                        && let Some(cr) = args.process_created
                        && let Some(id_str) = retry_identity
                    {
                        g.retry_meta = Some(RetryMeta {
                            game_path: args.game_path,
                            identity: id_str,
                            fps_rva: args.fps_rva,
                            expected_image_size: args.expected_image_size,
                            options: args.options.clone(),
                            attached: args.attached,
                            automatic: args.automatic,
                            process_id: args.process_id,
                            process_created: cr,
                            apply_display_settings: args.apply_display_settings,
                        });
                    }
                    g.tracked_owned = !args.attached;
                    g.tracked_handle = Some(args.process_handle);
                }
                g.last_tracked_pid = args.process_id;
                g.last_tracked_created = args.process_created;
            }
            result
        } else {
            (false, None, false)
        }
    };

    if end_reason == SessionEndReason::ConfirmedGameExit {
        logger::log_process_lifecycle("Exited", args.process_id, "Confirmed process exit", 0);
    } else if end_reason == SessionEndReason::MonitoringError {
        logger::log_monitoring_failure(
            failure_reason.as_deref().unwrap_or("Monitoring error"),
            failure_win32,
        );
    } else {
        logger::log_process_lifecycle("Stopped", args.process_id, "Monitoring stopped", 0);
    }

    if is_current && let Some(st) = state_to_notify {
        let valid = {
            let g = inner.lock().unwrap_or_else(|e| e.into_inner());
            !g.is_disposed
                && g.next_session_id == args.session_id
                && g.active_session_id == 0
                && g.state == st
        };
        if valid {
            sink.on_state_changed(st);
            if fire_game_exited {
                let still_valid = {
                    let g = inner.lock().unwrap_or_else(|e| e.into_inner());
                    !g.is_disposed
                        && g.next_session_id == args.session_id
                        && g.active_session_id == 0
                        && g.state == st
                };
                if still_valid {
                    sink.on_game_exited();
                }
            }
        }
    }
}

fn retry_query(r: &ModuleResult, initializing: bool, retry: i32, elapsed: i64) -> bool {
    r.error != 5
        && (initializing || r.state == ModuleState::Transient)
        && retry < 2
        && elapsed < 900
}

struct QueryOutcome {
    result: ModuleResult,
    proc: ProcessCheckStatus,
    proc_err: i32,
    denied: bool,
}

fn is_denial_result(r: &ModuleResult) -> bool {
    r.state == ModuleState::AccessDenied || (r.error == 5 && r.api != "WaitForSingleObject")
}

/// Selects the terminal record for a process-check failure. A previously observed error 5 keeps
/// priority and its real API/code even if a later query in the same call reported Found.
fn select_terminal_result(
    denied: Option<&ModuleResult>,
    res: ModuleResult,
    check: ModuleResult,
) -> ModuleResult {
    if let Some(d) = denied {
        d.clone()
    } else if is_denial_result(&res) {
        res
    } else {
        check
    }
}

fn query_session_with_retry(
    args: &WorkerArgs,
    loading: bool,
    mode: &str,
    runtime: &Instant,
    next_recovery_log_ms: &mut i64,
    trace: &mut Trace,
) -> QueryOutcome {
    let stage = if loading { "Startup" } else { "Runtime" };
    let start_ms = runtime.elapsed().as_millis() as i64;
    let mut denied_result: Option<ModuleResult> = None;

    for retry in 0..=2 {
        let started = runtime.elapsed();
        let mut res = module_query::query_module(
            args.process_handle.raw(),
            args.process_id,
            pp_core::EXPECTED_UNITY_DLL_NAME,
        );
        let elapsed = runtime.elapsed();
        let now = elapsed.as_millis() as i64;
        if retry > 0 && now - start_ms >= 1000 && res.state == ModuleState::Found {
            res = ModuleResult::fail(ModuleState::Timeout, res.api, 0);
        }
        trace.query(
            now,
            (elapsed - started).as_micros() as u64,
            retry == 0,
            res.state == ModuleState::Found,
        );
        if res.state == ModuleState::Found && retry == 0 {
            return QueryOutcome {
                result: res,
                proc: ProcessCheckStatus::Running,
                proc_err: 0,
                denied: false,
            };
        }
        if denied_result.is_none() && is_denial_result(&res) {
            denied_result = Some(res.clone());
        }
        let (st, proc_err) = check_process_handle_status(args.process_handle.raw());
        let should_log = now >= *next_recovery_log_ms;
        if st != ProcessCheckStatus::Running {
            let check = ModuleResult::fail(
                if st == ProcessCheckStatus::Exited {
                    ModuleState::Exited
                } else {
                    ModuleState::CheckFailed
                },
                "WaitForSingleObject",
                proc_err,
            );
            // One terminal record only. A real prior error 5 keeps priority and its original
            // API/code (never replaced by a Found result) while still reporting the real process
            // state and retry count.
            let terminal = select_terminal_result(denied_result.as_ref(), res, check);
            trace.stop_line(&terminal, mode, stage, now, retry, st);
            let denied = denied_result.is_some() && is_denial_result(&terminal);
            return QueryOutcome {
                result: terminal,
                proc: st,
                proc_err,
                denied,
            };
        }
        if res.state == ModuleState::Found {
            if should_log {
                logger::log_info(
                    "Module",
                    &trace.event(
                        res.format_log(mode, stage, now, retry, "Running", "Revalidate"),
                        now,
                        "Revalidate",
                    ),
                );
                *next_recovery_log_ms = now + 30_000;
            }
            // A transient denial followed by Found continues monitoring; it neither consumes
            // the single terminal probe nor leaves a sticky denied flag.
            return QueryOutcome {
                result: res,
                proc: ProcessCheckStatus::Running,
                proc_err: 0,
                denied: false,
            };
        }
        if loading && res.state == ModuleState::Absent {
            return QueryOutcome {
                result: res,
                proc: ProcessCheckStatus::Running,
                proc_err: 0,
                denied: false,
            };
        }
        let initializing = loading && !args.attached && res.state == ModuleState::Empty;
        if !retry_query(&res, initializing, retry, now - start_ms) {
            let terminal = denied_result.clone().unwrap_or_else(|| res.clone());
            trace.stop_line(
                &terminal,
                mode,
                stage,
                now,
                retry,
                ProcessCheckStatus::Running,
            );
            let denied = denied_result.is_some() && is_denial_result(&terminal);
            return QueryOutcome {
                result: terminal,
                proc: ProcessCheckStatus::Running,
                proc_err: 0,
                denied,
            };
        }
        if should_log {
            logger::log_info(
                "Module",
                &trace.event(
                    res.format_log(mode, stage, now, retry, "Running", "Retry"),
                    now,
                    "Retry",
                ),
            );
        }
        let wait = unsafe { WaitForSingleObject(args.stop_event.raw(), 75) };
        if wait == WAIT_FAILED {
            let err = last_win32_error();
            let check = ModuleResult::fail(ModuleState::CheckFailed, "WaitForSingleObject", err);
            let now2 = runtime.elapsed().as_millis() as i64;
            let terminal = select_terminal_result(denied_result.as_ref(), res, check);
            trace.stop_line(
                &terminal,
                mode,
                stage,
                now2,
                retry,
                ProcessCheckStatus::CheckFailed,
            );
            let denied = denied_result.is_some() && is_denial_result(&terminal);
            return QueryOutcome {
                result: terminal,
                proc: ProcessCheckStatus::CheckFailed,
                proc_err: err,
                denied,
            };
        }
        if wait == WAIT_OBJECT_0 || args.stop_requested.load(Ordering::Acquire) {
            return QueryOutcome {
                result: ModuleResult::fail(ModuleState::Cancelled, res.api, 0),
                proc: ProcessCheckStatus::Running,
                proc_err: 0,
                denied: false,
            };
        }
        let (st2, proc_err2) = check_process_handle_status(args.process_handle.raw());
        if st2 != ProcessCheckStatus::Running {
            let check = ModuleResult::fail(
                if st2 == ProcessCheckStatus::Exited {
                    ModuleState::Exited
                } else {
                    ModuleState::CheckFailed
                },
                "WaitForSingleObject",
                proc_err2,
            );
            let terminal = select_terminal_result(denied_result.as_ref(), res, check);
            let now2 = runtime.elapsed().as_millis() as i64;
            trace.stop_line(&terminal, mode, stage, now2, retry, st2);
            let denied = denied_result.is_some() && is_denial_result(&terminal);
            return QueryOutcome {
                result: terminal,
                proc: st2,
                proc_err: proc_err2,
                denied,
            };
        }
        if runtime.elapsed().as_millis() as i64 - start_ms >= 1000 {
            trace.pending_retries = retry;
            return QueryOutcome {
                result: ModuleResult::fail(ModuleState::Timeout, res.api, res.error),
                proc: ProcessCheckStatus::Running,
                proc_err: 0,
                denied: false,
            };
        }
    }
    unreachable!()
}

fn close_outcome(delivered: bool, signal: u32, err: i32) -> CloseResult {
    match interpret_wait_result(signal, err).0 {
        ProcessCheckStatus::Exited => CloseResult::Confirmed,
        ProcessCheckStatus::Running if delivered => CloseResult::Requested,
        ProcessCheckStatus::Running => CloseResult::Failed,
        _ => CloseResult::Unknown,
    }
}
fn restore_decision(current: i32, target: i32, known: Option<i32>) -> Result<bool, &'static str> {
    if current == target {
        return Ok(false);
    }
    if !(1..=SANE_MAX_READ_FPS).contains(&current) || known != Some(current) {
        return Err("目标已改变或来源不明");
    }
    Ok(true)
}

#[cfg(test)]
mod ownership_tests {
    use super::*;

    #[test]
    fn v4_r2_terminal_matrix_retry_process_and_denied_priority() {
        use pp_core::redact::clean_log_body;
        use trace::Trace;
        let found = ModuleResult::found(1, 1, "GetModuleInformation");
        let transient = ModuleResult::fail(ModuleState::Transient, "EnumProcessModulesEx", 24);
        let denied = ModuleResult::fail(ModuleState::EnumerationFailed, "EnumProcessModulesEx", 5);

        // Error 24 (retry) -> successful query -> process check error 6: one Stop with real API.
        let mut t = Trace::new(None);
        t.query(0, 1, true, false);
        let retry_line = t.event(
            transient.format_log("Launch", "Runtime", 75, 0, "Running", "Retry"),
            75,
            "Retry",
        );
        assert!(retry_line.contains("class=Transient retries=0 result=Retry"));
        let check = ModuleResult::fail(ModuleState::CheckFailed, "WaitForSingleObject", 6);
        let terminal = select_terminal_result(None, found.clone(), check);
        let line = t.stop_line_at_for_test(
            &terminal,
            "Launch",
            "Runtime",
            100,
            1,
            ProcessCheckStatus::CheckFailed,
        );
        assert!(line.contains("api=WaitForSingleObject error=6 process=CheckFailed class=CheckFailed retries=1 result=Stop"), "{line}");
        assert_eq!(
            t.stop_line_at_for_test(
                &terminal,
                "Launch",
                "Runtime",
                101,
                1,
                ProcessCheckStatus::CheckFailed
            ),
            ""
        );
        assert_eq!(clean_log_body(&line), line);

        // Error 24 -> query recovered -> process exited.
        let mut t = Trace::new(None);
        t.query(0, 1, true, false);
        let exited = ModuleResult::fail(ModuleState::Exited, "WaitForSingleObject", 0);
        let line = t.stop_line_at_for_test(
            &select_terminal_result(None, found.clone(), exited),
            "Attach",
            "Runtime",
            200,
            1,
            ProcessCheckStatus::Exited,
        );
        assert!(line.contains("mode=Attach stage=Runtime api=WaitForSingleObject error=未知 process=Exited class=Exited retries=1 result=Stop"), "{line}");

        // Error 5 wins over process state but reports the real state and forbids session retry.
        for (st, name, err) in [
            (ProcessCheckStatus::Running, "Running", 0),
            (ProcessCheckStatus::Exited, "Exited", 0),
            (ProcessCheckStatus::CheckFailed, "CheckFailed", 6),
        ] {
            let mut t = Trace::new(None);
            t.query(0, 1, true, false);
            let chk = ModuleResult::fail(
                if st == ProcessCheckStatus::Exited {
                    ModuleState::Exited
                } else {
                    ModuleState::CheckFailed
                },
                "WaitForSingleObject",
                err,
            );
            let terminal = select_terminal_result(Some(&denied), denied.clone(), chk);
            let line = t.stop_line_at_for_test(&terminal, "AutoAttach", "Runtime", 85_000, 0, st);
            assert!(
                line.contains(&format!(
                    "api=EnumProcessModulesEx error=5 process={name} class=AccessDenied"
                )),
                "{line}"
            );
            assert!(
                line.ends_with("retryAllowed=No") || line.contains("result=Stop retryAllowed=No"),
                "{line}"
            );
            assert!(!line.contains("message"));
        }

        // Identity rechecks at Visibility / BeforeWrite keep real Exited / CheckFailed states.
        for stage in ["Visibility", "BeforeWrite"] {
            for (st, name) in [
                (ProcessCheckStatus::Exited, "Exited"),
                (ProcessCheckStatus::CheckFailed, "CheckFailed"),
                (ProcessCheckStatus::Running, "Running"),
            ] {
                let mut t = Trace::new(None);
                let err = if st == ProcessCheckStatus::CheckFailed {
                    6
                } else {
                    0
                };
                let r = ModuleResult::fail(ModuleState::IdentityFailed, "PID/CreationTime", err);
                let line = t.stop_line_at_for_test(&r, "Launch", stage, 86_000, 0, st);
                let code_text = if err == 0 { "未知" } else { "6" };
                assert!(line.contains(&format!("stage={stage} api=PID/CreationTime error={code_text} process={name} class=IdentityFailed")), "{line}");
                assert_eq!(clean_log_body(&line), line);
            }
        }

        // A recovered query returning Found continues without a Stop record.
        let mut t = Trace::new(None);
        let rev = t.event(
            found.format_log("Launch", "Runtime", 300, 1, "Running", "Revalidate"),
            300,
            "Revalidate",
        );
        assert!(rev.contains("api=GetModuleInformation error=0 process=Running class=Found retries=1 result=Revalidate"), "{rev}");
        assert!(!t.stopped);
    }

    #[test]
    fn v5_f6_terminal_result_preserves_prior_error5_after_recovered_query() {
        // Synthetic sequence: a prior error 5 is followed by a query that reports Found, then
        // the process check fails. The terminal record must keep the real error-5 API/code and
        // retryAllowed=No instead of turning into class=Found or losing retry semantics.
        let denied = ModuleResult::fail(ModuleState::AccessDenied, "EnumProcessModulesEx", 5);
        let found = ModuleResult::found(0x1000, 0x2000, "GetModuleInformation");
        let check = ModuleResult::fail(ModuleState::CheckFailed, "WaitForSingleObject", 6);
        let terminal = select_terminal_result(Some(&denied), found, check);
        assert_eq!(terminal.state, ModuleState::AccessDenied);
        assert_eq!(terminal.api, "EnumProcessModulesEx");
        assert_eq!(terminal.error, 5);
        let mut trace = Trace::new(None);
        let line = trace.stop_line_at_for_test(
            &terminal,
            "Attach",
            "Runtime",
            85_000,
            0,
            ProcessCheckStatus::CheckFailed,
        );
        assert!(
            line.contains(
                "api=EnumProcessModulesEx error=5 process=CheckFailed class=AccessDenied"
            ),
            "{line}"
        );
        assert!(line.contains("result=Stop"), "{line}");
        assert!(line.ends_with("retryAllowed=No"), "{line}");
    }

    #[test]
    fn v5_f4_transient_heartbeat_retries_and_threshold_falls_back() {
        use crate::fps_agent::{AgentReply, STATE_ACTIVE, STATE_ERROR};
        let active = AgentReply {
            state: STATE_ACTIVE,
            effective_fps: 120,
            original_fps: 60,
            ..AgentReply::default()
        };
        let mut failures = 0u32;
        assert!(matches!(
            classify_agent_heartbeat(Err(1460), &mut failures),
            AgentBeatDecision::Retry(1460)
        ));
        assert_eq!(failures, 1);
        assert!(matches!(
            classify_agent_heartbeat(Ok(active), &mut failures),
            AgentBeatDecision::Active
        ));
        assert_eq!(
            failures, 0,
            "successful heartbeat resets consecutive failures"
        );
        for _ in 0..(AGENT_CONSECUTIVE_FAILURE_LIMIT - 1) {
            assert!(matches!(
                classify_agent_heartbeat(Err(1460), &mut failures),
                AgentBeatDecision::Retry(1460)
            ));
        }
        assert!(matches!(
            classify_agent_heartbeat(Err(1460), &mut failures),
            AgentBeatDecision::Fallback(1460)
        ));
        assert_eq!(failures, 0, "fallback consumes/reset the failure streak");
        let mut failures = 0u32;
        let bad_reply = AgentReply {
            state: STATE_ERROR,
            last_error: 5,
            ..AgentReply::default()
        };
        assert!(matches!(
            classify_agent_heartbeat(Ok(bad_reply), &mut failures),
            AgentBeatDecision::Retry(5)
        ));
        assert_eq!(agent_result_label(false), "Retry");
        assert_eq!(agent_result_label(true), "Fallback");
    }

    #[test]
    fn v5_f4_waiting_past_45s_keeps_agent_and_becomes_active() {
        use crate::fps_agent::{AgentReply, STATE_ACTIVE, STATE_WAITING};
        let waiting = AgentReply {
            state: STATE_WAITING,
            last_error: 299,
            ..AgentReply::default()
        };
        let active = AgentReply {
            state: STATE_ACTIVE,
            effective_fps: 120,
            original_fps: 60,
            ..AgentReply::default()
        };
        let mut failures = 0u32;
        // Synthetic timing: 100 polls × 500ms = 50s > the old 45s discard deadline.
        for _ in 0..100 {
            assert!(matches!(
                classify_agent_waiting(Ok(waiting), &mut failures),
                AgentWaitDecision::Waiting
            ));
            assert_eq!(failures, 0);
        }
        assert!(matches!(
            classify_agent_waiting(Ok(active), &mut failures),
            AgentWaitDecision::Active
        ));
        assert_eq!(failures, 0);
        // A single transient IPC error while waiting is retried, not discarded.
        assert!(matches!(
            classify_agent_waiting(Err(1460), &mut failures),
            AgentWaitDecision::Retry(1460)
        ));
        assert_eq!(failures, 1);
        // A healthy WAITING reply resets the streak, so one blip never accumulates to fallback.
        assert!(matches!(
            classify_agent_waiting(Ok(waiting), &mut failures),
            AgentWaitDecision::Waiting
        ));
        assert_eq!(failures, 0);
        for _ in 0..(AGENT_CONSECUTIVE_FAILURE_LIMIT - 1) {
            assert!(matches!(
                classify_agent_waiting(Err(1460), &mut failures),
                AgentWaitDecision::Retry(1460)
            ));
        }
        assert!(matches!(
            classify_agent_waiting(Err(1460), &mut failures),
            AgentWaitDecision::Fallback(1460)
        ));
    }

    #[test]
    fn v5_f2_attach_pre_squatted_pipe_is_rejected_with_explicit_fallback_warning() {
        use std::ffi::c_void;
        use std::ptr::null_mut;
        use std::sync::mpsc;
        use std::time::Duration;
        type RawHandle = *mut c_void;
        #[link(name = "kernel32")]
        unsafe extern "system" {
            fn CreateNamedPipeW(
                name: *const u16,
                open_mode: u32,
                pipe_mode: u32,
                max_instances: u32,
                out_size: u32,
                in_size: u32,
                timeout: u32,
                security: *mut c_void,
            ) -> RawHandle;
            fn ConnectNamedPipe(pipe: RawHandle, overlapped: *mut c_void) -> i32;
            fn DisconnectNamedPipe(pipe: RawHandle) -> i32;
            fn CloseHandle(handle: RawHandle) -> i32;
        }
        const INVALID: RawHandle = -1isize as RawHandle;
        let fake_pid = std::process::id().wrapping_add(60_000);
        let created = 0x1111_2222_3333_4444i64;
        let name = format!(
            r"\\.\pipe\PetitPlanetFpsAgent.{fake_pid}.{:016X}",
            created as u64
        );
        let name_w: Vec<u16> = name.encode_utf16().chain(std::iter::once(0)).collect();
        let (ready_tx, ready_rx) = mpsc::channel();
        let server = std::thread::spawn(move || {
            // SAFETY: local named pipe server used as a wrong-PID squatter fixture.
            let handle = unsafe {
                CreateNamedPipeW(
                    name_w.as_ptr(),
                    0x0000_0003,
                    0x0000_0008,
                    1,
                    4096,
                    4096,
                    0,
                    null_mut(),
                )
            };
            if handle == INVALID || handle.is_null() {
                let _ = ready_tx.send(false);
                return;
            }
            let _ = ready_tx.send(true);
            unsafe {
                ConnectNamedPipe(handle, null_mut());
            }
            std::thread::sleep(Duration::from_millis(250));
            unsafe {
                DisconnectNamedPipe(handle);
                CloseHandle(handle);
            }
        });
        assert!(ready_rx.recv_timeout(Duration::from_secs(1)).unwrap());
        let cfg = AppConfig {
            fps_agent: true,
            ..AppConfig::default()
        };
        // The squatter runs in this test process, so its server PID differs from fake_pid;
        // existing-pipe connect fails, single-shot injection fails, and the caller gets None
        // plus an explicit warning for external fallback.
        let (agent, warning) = connect_attach_agent(fake_pid, created, true, Some(&cfg));
        assert!(agent.is_none());
        let warning = warning.expect("pre-squat rejection must produce a warning");
        assert!(warning.contains("已回退外部监控"), "{warning}");
        let _ = server.join();
    }

    #[test]
    fn v5_f1_engine_gate_skips_prepare_when_config_off_and_prepares_when_on() {
        let mut cfg = AppConfig {
            fps_agent: false,
            ..AppConfig::default()
        };
        AGENT_PREPARE_CALLS.with(|c| c.set(0));
        assert!(
            prepare_agent_for_options(true, Some(&cfg))
                .unwrap()
                .is_none()
        );
        assert_eq!(AGENT_PREPARE_CALLS.with(std::cell::Cell::get), 0);
        assert!(prepare_agent_for_options(true, None).unwrap().is_none());
        assert_eq!(AGENT_PREPARE_CALLS.with(std::cell::Cell::get), 0);
        cfg.fps_agent = true;
        let plan = prepare_agent_for_options(true, Some(&cfg))
            .unwrap()
            .expect("fps_agent=true must prepare the embedded agent");
        assert!(plan.dll_path.is_file());
        assert_eq!(AGENT_PREPARE_CALLS.with(std::cell::Cell::get), 1);
    }

    #[test]
    fn v5_f5_transient_denial_does_not_consume_probe_terminal_fires_once() {
        let mut gate = ProbeGate::default();
        // Transient/recovered denial: not terminal, must not consume the single probe.
        assert!(!gate.terminal_denial(false, true));
        assert!(!gate.terminal_denial(false, true));
        assert!(!gate.fired);
        // Terminal non-denial (e.g., process check failure) must not probe either.
        assert!(!gate.terminal_denial(true, false));
        assert!(!gate.fired);
        // First terminal denial fires exactly once.
        assert!(gate.terminal_denial(true, true));
        assert!(gate.fired);
        assert!(!gate.terminal_denial(true, true));
        // A session with no terminal denial never fires.
        let mut clean = ProbeGate::default();
        for _ in 0..10 {
            assert!(!clean.terminal_denial(false, true));
        }
        assert!(!clean.fired);
    }

    #[test]
    fn v4_r1_end_failed_management_is_generation_bound() {
        let engine = FpsUnlockerEngine::new(None);
        {
            let mut g = engine.inner.lock().unwrap();
            g.state = EngineState::MonitoringError;
            g.next_session_id = 5;
            g.last_tracked_pid = 4242;
            g.last_tracked_created = Some(99);
            g.retry_meta = None;
            g.tracked_handle = None;
        }
        assert!(engine.end_failed_management_for_generation(4).is_none());
        assert_eq!(
            engine.inner.lock().unwrap().state,
            EngineState::MonitoringError
        );
        assert_eq!(
            engine.end_failed_management_for_generation(5),
            Some(Some("4242/99".to_string()))
        );
        assert_eq!(engine.inner.lock().unwrap().state, EngineState::UserStopped);
        assert!(engine.end_failed_management_for_generation(5).is_none());
    }

    #[test]
    fn session_wait_reports_first_error_and_accepts_all_wakes() {
        for value in [0, 1, 2, 258] {
            assert_eq!(
                checked_session_wait(value, || panic!("error queried on success")),
                Ok(value)
            );
        }
        let mut calls = 0;
        for code in [5, 6, 6] {
            assert_eq!(
                checked_session_wait(WAIT_FAILED, || {
                    calls += 1;
                    code
                }),
                Err(code)
            );
        }
        assert_eq!(calls, 3);
    }

    #[test]
    fn denied_timeout_and_natural_exit_are_distinct() {
        for delivered in [false, true] {
            assert_eq!(close_outcome(delivered, 0, 0), CloseResult::Confirmed);
            assert_eq!(
                close_outcome(delivered, WAIT_FAILED, 5),
                CloseResult::Unknown
            );
            assert_eq!(
                close_outcome(delivered, 258, 0),
                if delivered {
                    CloseResult::Requested
                } else {
                    CloseResult::Failed
                }
            );
        }
    }
    #[test]
    fn v2_front_target_changes_scene_and_late_cleanup() {
        for n in 1..=1000 {
            assert_eq!(restore_decision(n, n, None), Ok(false));
            assert_eq!(restore_decision(30, n, Some(30)), Ok(n != 30));
            if n != 60 {
                assert!(restore_decision(60, n, Some(30)).is_err());
            }
            if n != 30 {
                assert!(restore_decision(30, n, None).is_err());
            }
        }
    }

    #[test]
    #[cfg(feature = "launch-extensions")]
    fn own_child_creation_options_and_failed_handoff() {
        struct Recorder(u32);
        impl LaunchHooks for Recorder {
            fn allow_display_changes(&self) -> bool {
                false
            }
            fn allow_existing_instance(&self) -> bool {
                true
            }
            fn prepare_suspended(
                &self,
                _: HANDLE,
                _: u32,
                _: &dyn Fn() -> bool,
            ) -> Result<(), String> {
                if self.0 == 1 {
                    Err("fixture rejected".into())
                } else {
                    Ok(())
                }
            }
            fn after_resume(&self, _: HANDLE, _: u32, _: &dyn Fn() -> bool) -> Result<(), String> {
                if self.0 == 2 {
                    Err("fixture timeout".into())
                } else {
                    Ok(())
                }
            }
        }
        let exe = std::env::current_exe().unwrap();
        let app = exe.to_str().unwrap();
        let dir = exe.parent().unwrap().to_str().unwrap();
        // Only run the test harness itself, with no selected test and no game dependencies.
        let cmd = format!(r#""{app}" --exact child_fixture_empty"#);
        let run = |hook: Option<&dyn LaunchHooks>, cancel: bool| {
            create_game_process(app, &cmd, dir, hook, None, &|| cancel)
        };
        for count in [0, 1, 2] {
            for _ in 0..count.max(1) {
                let hook = Recorder(0);
                let result = run(if count == 0 { None } else { Some(&hook) }, false).unwrap();
                assert_eq!(
                    LAUNCH_RECORD.with(|v| v.get()),
                    Some((0, if count == 0 { 0 } else { CREATE_SUSPENDED }))
                );
                assert!(result.created.is_some() && result.setup_error.is_none());
                assert_eq!(
                    unsafe { WaitForSingleObject(result.handle.raw(), 3000) },
                    WAIT_OBJECT_0
                );
            }
        }
        for kind in [1, 2, 3] {
            assert!(run(Some(&Recorder(kind)), kind == 3).is_err());
        }
    }

    // ---- v5.1 G2: real-IPC first-Apply failure threshold tests (worker decision path) ----

    #[derive(Clone, Copy)]
    enum FakeStep {
        CloseNoReply,
        Reply { state: u32, last_error: i32 },
    }

    fn spawn_scripted_agent_server(
        pipe: String,
        script: Vec<FakeStep>,
    ) -> std::thread::JoinHandle<()> {
        use std::ffi::c_void;
        use std::sync::mpsc;
        use std::time::Duration;
        type RawHandle = *mut c_void;
        #[link(name = "kernel32")]
        unsafe extern "system" {
            fn CreateNamedPipeW(
                name: *const u16,
                open_mode: u32,
                pipe_mode: u32,
                max_instances: u32,
                out_size: u32,
                in_size: u32,
                timeout: u32,
                security: *mut c_void,
            ) -> RawHandle;
            fn ConnectNamedPipe(pipe: RawHandle, overlapped: *mut c_void) -> i32;
            fn DisconnectNamedPipe(pipe: RawHandle) -> i32;
            fn ReadFile(
                file: RawHandle,
                buffer: *mut c_void,
                bytes: u32,
                read: *mut u32,
                overlapped: *mut c_void,
            ) -> i32;
            fn WriteFile(
                file: RawHandle,
                buffer: *const c_void,
                bytes: u32,
                written: *mut u32,
                overlapped: *mut c_void,
            ) -> i32;
            fn CloseHandle(handle: RawHandle) -> i32;
            fn GetLastError() -> u32;
        }
        const INVALID: RawHandle = -1isize as RawHandle;
        let (ready_tx, ready_rx) = mpsc::channel();
        let handle = std::thread::spawn(move || {
            let name_w: Vec<u16> = pipe.encode_utf16().chain(std::iter::once(0)).collect();
            let mut ready = ready_tx;
            let script = script;
            let mut idx = 0usize;
            let mut first = true;
            while idx < script.len() {
                let mut server = std::ptr::null_mut();
                for _ in 0..200 {
                    // SAFETY: local named-pipe fixture; byte mode duplex.
                    server = unsafe {
                        CreateNamedPipeW(
                            name_w.as_ptr(),
                            0x0000_0003,
                            0x0000_0008,
                            1,
                            4096,
                            4096,
                            0,
                            std::ptr::null_mut(),
                        )
                    };
                    if server != INVALID && !server.is_null() {
                        break;
                    }
                    std::thread::sleep(Duration::from_millis(10));
                }
                if server == INVALID || server.is_null() {
                    return;
                }
                if first {
                    first = false;
                    let _ = ready.send(true);
                }
                // SAFETY: valid server handle.
                let connected = unsafe { ConnectNamedPipe(server, std::ptr::null_mut()) };
                if connected == 0 && unsafe { GetLastError() } != 535 {
                    unsafe {
                        CloseHandle(server);
                    }
                    return;
                }
                // Serve steps on this connection until one asks for a disconnect or the script ends.
                let mut last_was_reply = false;
                while idx < script.len() {
                    let mut req = [0u8; 40];
                    let mut read = 0u32;
                    let ok = unsafe {
                        ReadFile(
                            server,
                            req.as_mut_ptr().cast(),
                            40,
                            &mut read,
                            std::ptr::null_mut(),
                        )
                    };
                    if ok == 0 || read != 40 {
                        break;
                    }
                    match script[idx] {
                        FakeStep::CloseNoReply => {
                            idx += 1;
                            last_was_reply = false;
                            break;
                        }
                        FakeStep::Reply { state, last_error } => {
                            idx += 1;
                            last_was_reply = true;
                            let seq = u32::from_le_bytes([req[12], req[13], req[14], req[15]]);
                            let mut reply = [0u8; 40];
                            reply[0..4].copy_from_slice(&fps_agent::MAGIC.to_le_bytes());
                            reply[4..8].copy_from_slice(&fps_agent::PROTOCOL_VERSION.to_le_bytes());
                            reply[8..12].copy_from_slice(&seq.to_le_bytes());
                            reply[12..16].copy_from_slice(&state.to_le_bytes());
                            reply[16..20].copy_from_slice(&120i32.to_le_bytes());
                            reply[20..24].copy_from_slice(&60i32.to_le_bytes());
                            reply[24..28].copy_from_slice(&last_error.to_le_bytes());
                            let mut written = 0u32;
                            unsafe {
                                WriteFile(
                                    server,
                                    reply.as_ptr().cast(),
                                    40,
                                    &mut written,
                                    std::ptr::null_mut(),
                                );
                            }
                        }
                    }
                }
                if last_was_reply {
                    // Let the client consume the final reply before DisconnectNamedPipe discards
                    // any unread pipe data.
                    std::thread::sleep(Duration::from_millis(40));
                }
                unsafe {
                    DisconnectNamedPipe(server);
                    CloseHandle(server);
                }
                let _ = &mut ready;
            }
        });
        // Wait only for the first pipe instance to be ready; later instances are created as the
        // host reconnects. Wait briefly for initial creation.
        let _ = ready_rx.recv_timeout(Duration::from_millis(1500));
        handle
    }

    fn fake_pipe_name(created: u64) -> String {
        format!(
            r"\\.\pipe\PetitPlanetFpsAgent.{}.{:016X}",
            std::process::id(),
            created
        )
    }

    #[test]
    fn v51_g2_first_apply_retries_two_real_ipc_failures_then_activates() {
        let created = 0x5120_0001_0000_0001u64;
        let script = vec![
            FakeStep::CloseNoReply,
            FakeStep::CloseNoReply,
            FakeStep::Reply {
                state: fps_agent::STATE_ACTIVE,
                last_error: 0,
            },
        ];
        let _server = spawn_scripted_agent_server(fake_pipe_name(created), script);
        let mut host = HostAgent::connect_existing(std::process::id(), created, 2000)
            .expect("connect fake agent");
        let mut failures = 0u32;
        for expected_failures in 1..=2u32 {
            match apply_agent_attempt(
                &mut host,
                120,
                120,
                30,
                0x1000,
                0x2000,
                false,
                &mut failures,
            ) {
                AgentApplyAttempt::Retry(code) => assert!(code != 0, "retry must carry real error"),
                other => panic!("attempt {expected_failures}: expected Retry, got {other:?}"),
            }
            assert_eq!(failures, expected_failures);
        }
        match apply_agent_attempt(
            &mut host,
            120,
            120,
            30,
            0x1000,
            0x2000,
            false,
            &mut failures,
        ) {
            AgentApplyAttempt::Active(reply) => assert_eq!(reply.effective_fps, 120),
            other => panic!("third attempt must become Active, got {other:?}"),
        }
        assert_eq!(failures, 0, "Active resets consecutive failures");
    }

    #[test]
    fn v51_g2_first_apply_three_real_ipc_failures_fall_back() {
        let created = 0x5120_0002_0000_0002u64;
        let script = vec![
            FakeStep::CloseNoReply,
            FakeStep::CloseNoReply,
            FakeStep::CloseNoReply,
        ];
        let _server = spawn_scripted_agent_server(fake_pipe_name(created), script);
        let mut host = HostAgent::connect_existing(std::process::id(), created, 2000)
            .expect("connect fake agent");
        let mut failures = 0u32;
        assert!(matches!(
            apply_agent_attempt(
                &mut host,
                120,
                120,
                30,
                0x1000,
                0x2000,
                false,
                &mut failures
            ),
            AgentApplyAttempt::Retry(_)
        ));
        assert!(matches!(
            apply_agent_attempt(
                &mut host,
                120,
                120,
                30,
                0x1000,
                0x2000,
                false,
                &mut failures
            ),
            AgentApplyAttempt::Retry(_)
        ));
        match apply_agent_attempt(
            &mut host,
            120,
            120,
            30,
            0x1000,
            0x2000,
            false,
            &mut failures,
        ) {
            AgentApplyAttempt::Fallback(code) => assert!(code != 0),
            other => panic!("third consecutive failure must fall back, got {other:?}"),
        }
        assert_eq!(failures, 0, "fallback consumes the failure streak");
    }

    #[test]
    fn v51_g2_waiting_not_counted_and_error_zero_code_is_unified_299() {
        let created = 0x5120_0003_0000_0003u64;
        let script = vec![
            FakeStep::Reply {
                state: fps_agent::STATE_WAITING,
                last_error: 299,
            },
            FakeStep::CloseNoReply,
            FakeStep::Reply {
                state: fps_agent::STATE_ERROR,
                last_error: 0,
            },
            FakeStep::Reply {
                state: fps_agent::STATE_WAITING,
                last_error: 0,
            },
            FakeStep::Reply {
                state: fps_agent::STATE_ACTIVE,
                last_error: 0,
            },
        ];
        let _server = spawn_scripted_agent_server(fake_pipe_name(created), script);
        let mut host = HostAgent::connect_existing(std::process::id(), created, 2000)
            .expect("connect fake agent");
        let mut failures = 0u32;
        let first = apply_agent_attempt(
            &mut host,
            120,
            120,
            30,
            0x1000,
            0x2000,
            false,
            &mut failures,
        );
        assert!(
            matches!(first, AgentApplyAttempt::Waiting),
            "first WAITING reply mismatch: {first:?}"
        );
        assert_eq!(failures, 0, "WAITING is not a failure");
        let second = apply_agent_attempt(
            &mut host,
            120,
            120,
            30,
            0x1000,
            0x2000,
            false,
            &mut failures,
        );
        assert!(
            matches!(second, AgentApplyAttempt::Retry(_)),
            "second (real IPC error) mismatch: {second:?}"
        );
        assert_eq!(failures, 1);
        let third = apply_agent_attempt(
            &mut host,
            120,
            120,
            30,
            0x1000,
            0x2000,
            false,
            &mut failures,
        );
        match third {
            AgentApplyAttempt::Retry(299) => {}
            other => {
                panic!("STATE_ERROR with last_error=0 must log/classify as 299, got {other:?}")
            }
        }
        assert_eq!(failures, 2);
        let fourth = apply_agent_attempt(
            &mut host,
            120,
            120,
            30,
            0x1000,
            0x2000,
            false,
            &mut failures,
        );
        assert!(
            matches!(fourth, AgentApplyAttempt::Waiting),
            "fourth healthy WAITING mismatch: {fourth:?}"
        );
        assert_eq!(failures, 0, "healthy WAITING resets the streak");
        let fifth = apply_agent_attempt(
            &mut host,
            120,
            120,
            30,
            0x1000,
            0x2000,
            false,
            &mut failures,
        );
        assert!(
            matches!(fifth, AgentApplyAttempt::Active(_)),
            "fifth Active mismatch: {fifth:?}"
        );
    }

    #[test]
    fn v2_pinned_child_and_stale_or_unowned_sessions() {
        use std::os::windows::io::IntoRawHandle;
        use std::os::windows::process::CommandExt;
        struct ExitCount(AtomicU32);
        impl EngineEventSink for ExitCount {
            fn on_state_changed(&self, _: EngineState) {}
            fn on_status_reported(&self, _: &str, _: StatusSeverity, _: u64) {}
            fn on_game_exited(&self) {
                self.0.fetch_add(1, Ordering::Relaxed);
            }
        }
        let exits = Arc::new(ExitCount(AtomicU32::new(0)));
        let engine = FpsUnlockerEngine::new(Some(exits.clone()));
        assert_eq!(engine.close_game_checked(1), CloseResult::Unknown);
        let child = std::process::Command::new("powershell.exe")
            .args(["-NoProfile", "-Command", "Start-Sleep -Seconds 8"])
            .creation_flags(0x08000000)
            .spawn()
            .unwrap();
        let pid = child.id();
        let h = Arc::new(OwnedHandle::from_raw(child.into_raw_handle()).unwrap());
        let created = discovery::get_process_creation_time(h.raw()).unwrap();
        {
            let mut g = engine.inner.lock().unwrap();
            g.next_session_id = 2;
            g.active_session_id = 2;
            let denied = SessionEndReason::UserStopped.resolve(true, 5, true);
            let result = g.finish_session(2, &engine.effective_fps, denied, false);
            assert_eq!(result, (true, Some(EngineState::MonitoringError), false));
            g.last_tracked_pid = pid;
            g.last_tracked_created = Some(created);
            g.tracked_handle = Some(h.clone());
        }
        assert_eq!(engine.close_game_checked(2), CloseResult::Unknown);
        {
            let mut g = engine.inner.lock().unwrap();
            g.tracked_owned = true;
            g.last_tracked_created = Some(created - 1);
        }
        assert_eq!(engine.close_game_checked(2), CloseResult::Unknown);
        engine.inner.lock().unwrap().last_tracked_created = Some(created);
        assert_eq!(engine.close_game_checked(1), CloseResult::Unknown);
        assert!(check_process_handle_status(h.raw()).0 == ProcessCheckStatus::Running);
        assert_eq!(engine.force_close_confirmed(2), CloseResult::Unknown);
        assert_eq!(engine.close_game_checked(2), CloseResult::Failed);
        assert!(check_process_handle_status(h.raw()).0 == ProcessCheckStatus::Running);
        assert_eq!(engine.force_close_confirmed(2), CloseResult::Unknown);
        assert_eq!(
            unsafe { WaitForSingleObject(h.raw(), 12000) },
            WAIT_OBJECT_0
        );
        assert_eq!(exits.0.load(Ordering::Acquire), 0);
        assert!(engine.check_tracked_process_exited());
        assert!(engine.check_tracked_process_exited());
        assert_eq!(exits.0.load(Ordering::Acquire), 1);
        println!("denied cleanup 0 exit events, confirmed child exit polled twice 1 event");
        assert_eq!(engine.close_game_checked(2), CloseResult::Confirmed);
        engine.dispose();
        assert_eq!(engine.close_game_checked(2), CloseResult::Unknown);
    }
}
