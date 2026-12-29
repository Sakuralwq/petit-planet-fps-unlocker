use std::fs::File;
use std::os::windows::io::AsRawHandle;
use std::path::Path;
use std::ptr::{null, null_mut};
use std::sync::atomic::{AtomicBool, AtomicI32, AtomicU32, Ordering};
use std::sync::{Arc, Mutex};
use std::thread::{self, JoinHandle};
use std::time::Instant;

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
    CreateEventW, CreateProcessW, OpenProcess, PROCESS_INFORMATION,
    PROCESS_QUERY_LIMITED_INFORMATION, STARTUPINFOW, SetEvent, TerminateProcess,
    WaitForMultipleObjects, WaitForSingleObject,
};

#[cfg(feature = "launch-extensions")]
use windows_sys::Win32::System::Threading::{CREATE_SUSPENDED, ResumeThread};

use crate::crypto::{AuthenticodeRawResult, read_auxiliary_file_version_info};
use crate::discovery;
use crate::display::{self, DisplayManager};
use crate::launch_files::{FileByteSource, LaunchFiles};
use crate::logger;
use crate::module_query;
use crate::util::{OwnedHandle, last_win32_error, redact_sensitive_paths, to_wide_null};
use crate::visibility::WindowVisibilityTracker;

const DEFAULT_MODULE_WAIT_TIMEOUT_MS: u64 = 60_000;
const DEFAULT_MODULE_POLL_INTERVAL_MS: u32 = 250;
const DEFAULT_FPS_POLL_INTERVAL_MS: u32 = 1000;
const DEFAULT_JOIN_TIMEOUT_MS: u64 = 3000;
const DEFAULT_MAX_CONSECUTIVE_READ_ERRORS: u32 = 30;
const DEFAULT_MAX_CONSECUTIVE_INVALID_VALUES: u32 = 15;

/// Standard-edition-only launch extensions (suspended injection, log gate, policy overrides).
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
    last_tracked_pid: u32,
    last_tracked_created: Option<i64>,
    retry_meta: Option<RetryMeta>,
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
            last_tracked_pid: 0,
            last_tracked_created: None,
            retry_meta: None,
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
}

#[derive(Clone, Copy, PartialEq, Eq)]
enum SessionEndReason {
    ConfirmedGameExit,
    UserStopped,
    MonitoringError,
}

impl FpsUnlockerEngine {
    pub fn new(sink: Option<Arc<dyn EngineEventSink>>) -> Self {
        Self {
            inner: Arc::new(Mutex::new(EngineInner::new())),
            target_fps: Arc::new(AtomicI32::new(pp_core::config::DEFAULT_FPS)),
            effective_fps: Arc::new(AtomicI32::new(0)),
            sink: sink.unwrap_or_else(|| Arc::new(NoopSink)),
        }
    }

    pub fn target_fps(&self) -> i32 {
        self.target_fps.load(Ordering::Acquire)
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

        let (proc_handle, pid, created_opt, time_err, setup_error) =
            match create_game_process(&image_path, &command_line, &work_dir, hooks, is_cancelled) {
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

        let proc_handle = Arc::new(proc_handle);
        // A failed handoff must remain addressable by the initiating batch. Never
        // reconstruct a handle by PID or let a failed worker spawn drop the last one.
        let failed_handoff = |message| {
            if hooks.is_some() {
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
            request_options,
            false,
            false,
            false,
            apply_display_settings,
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
            request_options,
            true,
            automatic,
            false,
            true,
            is_cancelled,
        ) {
            Ok(session_id) => {
                self.raise_state_if_active(session_id, EngineState::Initializing);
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
            meta.options,
            meta.attached,
            meta.automatic,
            true,
            meta.apply_display_settings,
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
        options: Option<AppConfig>,
        attached: bool,
        automatic: bool,
        is_retry: bool,
        apply_display_settings: bool,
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
        let (session_id, handle_to_join) = {
            let mut g = self.inner.lock().unwrap_or_else(|e| e.into_inner());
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
                return (true, rec);
            }
        };

        let Some(handle) = handle_to_join else {
            let g = self.inner.lock().unwrap_or_else(|e| e.into_inner());
            let rec = if g.last_recovery_session_id == session_id {
                g.last_recovery_failure.clone()
            } else {
                None
            };
            return (true, rec);
        };

        // SAFETY: JoinHandle owns the native thread handle until join/drop.
        // Block once instead of waking every 10 ms during teardown.
        if unsafe { WaitForSingleObject(handle.as_raw_handle(), DEFAULT_JOIN_TIMEOUT_MS as u32) }
            == WAIT_OBJECT_0
        {
            let _ = handle.join();
            let g = self.inner.lock().unwrap_or_else(|e| e.into_inner());
            let rec = if g.last_recovery_session_id == session_id {
                g.last_recovery_failure.clone()
            } else {
                None
            };
            return (true, rec);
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
        (false, None)
    }

    /// Only a direct CreateProcess handle confers ownership. Serialize the
    /// decision with stop/dispose and keep the kernel object alive while waiting.
    pub fn close_game_checked(&self, expected: u64) -> CloseResult {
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
            if g.close_requested {
                return CloseResult::Requested;
            }
            // SAFETY: the original process handle is pinned and never re-opened by PID.
            if unsafe { TerminateProcess(raw, 1) } == 0 {
                return close_outcome(
                    false,
                    check_process_handle_status(raw).0 == ProcessCheckStatus::Exited,
                );
            }
            g.close_requested = true;
            process
        };
        // SAFETY: Arc outlives the wait even if the worker and owner both release.
        close_outcome(
            true,
            unsafe { WaitForSingleObject(process.raw(), 1500) } == WAIT_OBJECT_0,
        )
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

type CreatedProcessOk = (OwnedHandle, u32, Option<i64>, i32, Option<String>);

fn create_game_process(
    canonical_exe: &str,
    command_line: &str,
    working_dir: &str,
    hooks: Option<&dyn LaunchHooks>,
    is_cancelled: &dyn Fn() -> bool,
) -> Result<CreatedProcessOk, (i32, String)> {
    let app_w = to_wide_null(canonical_exe);
    let mut cmd_w = to_wide_null(command_line);
    let dir_w = to_wide_null(working_dir);
    // SAFETY: `STARTUPINFOW` and `PROCESS_INFORMATION` are POD; `cmd_w` is mutable per Win32 spec.
    let mut si: STARTUPINFOW = unsafe { std::mem::zeroed() };
    si.cb = std::mem::size_of::<STARTUPINFOW>() as u32;
    let mut pi: PROCESS_INFORMATION = unsafe { std::mem::zeroed() };

    #[cfg(not(feature = "launch-extensions"))]
    let flags = {
        let _ = is_cancelled;
        if hooks.is_some() {
            return Err((0, "Unsupported launch options".into()));
        }
        0
    };
    #[cfg(feature = "launch-extensions")]
    let flags: i32 = if hooks.is_some() {
        CREATE_SUSPENDED as i32
    } else {
        0
    };
    let ok = unsafe {
        CreateProcessW(
            app_w.as_ptr(),
            cmd_w.as_mut_ptr(),
            null(),
            null(),
            flags,
            0,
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
    #[cfg(feature = "launch-extensions")]
    let setup = || -> Result<(), String> {
        if let Some(ext) = hooks {
            ext.prepare_suspended(proc_h.raw(), pi.dwProcessId, is_cancelled)?;
            // SAFETY: pi.hThread is the primary thread of our own child.
            if unsafe { ResumeThread(pi.hThread) } == u32::MAX {
                return Err(format!(
                    "恢复启动失败（Win32 Error {}）。",
                    last_win32_error()
                ));
            }
            ext.after_resume(proc_h.raw(), pi.dwProcessId, is_cancelled)?;
        }
        Ok(())
    };
    #[cfg(feature = "launch-extensions")]
    let error = setup().err();
    #[cfg(not(feature = "launch-extensions"))]
    let error = None;
    Ok((proc_h, pi.dwProcessId, created, time_err, error))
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
    let mut denied = false;
    let mut end_reason = SessionEndReason::MonitoringError;
    let mut failure_reason: Option<String> = None;
    let mut failure_win32: i32 = 0;
    let mut handle_invalidated = false;
    let mut display_mgr: Option<DisplayManager> = None;
    let mut tracker: Option<WindowVisibilityTracker> = None;
    let mut window_attempts = 0u32;
    let mut restored = true;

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

    let stop_signaled = |a: &WorkerArgs| -> bool {
        a.stop_requested.load(Ordering::Acquire)
            || unsafe { WaitForSingleObject(a.stop_event.raw(), 0) } == WAIT_OBJECT_0
    };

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
        if !args.attached
            && unsafe { WaitForSingleObject(args.stop_event.raw(), 75) } == WAIT_OBJECT_0
        {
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

            let (q, proc_st, proc_err, was_denied) = query_session_with_retry(
                &args,
                true,
                mode_str,
                &runtime,
                &mut next_recovery_log_ms,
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
                if stop_signaled(&args) {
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

            if unsafe {
                WaitForSingleObject(args.stop_event.raw(), DEFAULT_MODULE_POLL_INTERVAL_MS)
            } == WAIT_OBJECT_0
            {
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
            tracker = Some(WindowVisibilityTracker::start(
                args.process_id,
                args.fps_changed_event.clone(),
            ));
        }
        sink.on_state_changed(EngineState::Monitoring);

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
                let msg = check.message();
                raise_status(&msg, StatusSeverity::Error);
                failure_reason = Some(msg);
                break 'session;
            }

            let (q, q_proc_st, _, was_denied) = query_session_with_retry(
                &args,
                false,
                mode_str,
                &runtime,
                &mut next_recovery_log_ms,
            );
            if was_denied {
                denied = true;
            }
            if q.state != ModuleState::Found {
                if q_proc_st == ProcessCheckStatus::Exited {
                    end_reason = SessionEndReason::ConfirmedGameExit;
                    raise_status("游戏已退出，等待下次启动。", StatusSeverity::Info);
                    break 'session;
                }
                handle_invalidated = q_proc_st == ProcessCheckStatus::CheckFailed;
                failure_win32 = q.error;
                let msg = q.message();
                raise_status(&msg, StatusSeverity::Error);
                failure_reason = Some(msg);
                break 'session;
            }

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
                let msg = f.message();
                raise_status(&msg, StatusSeverity::Error);
                failure_reason = Some(msg);
                break 'session;
            }

            let Some(new_addr) =
                try_compute_target_address(cur_base as i64, cur_size, args.fps_rva)
            else {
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
                let msg = f.message();
                raise_status(&msg, StatusSeverity::Error);
                failure_reason = Some(msg);
                break 'session;
            }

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

            if let Some(ref mut dm) = display_mgr {
                match dm.refresh_topology(runtime.elapsed().as_millis() as i64) {
                    Ok(Some(change)) => report_display(&change, StatusSeverity::Info),
                    Ok(None) => {}
                    Err(e) => {
                        let rec = dm.restore(args.process_handle.raw()).unwrap_or_default();
                        report_display(&format!("窗口调整失败：{e}{rec}"), StatusSeverity::Error);
                    }
                }
            }

            // Compute desired FPS considering window occlusion
            let mut desired_fps = target_fps.load(Ordering::Acquire);
            if let Some(ref tr) = tracker {
                let vis = tr.state();
                args.visibility_state.store(vis as u32, Ordering::Release);
                if vis == WindowVisibility::NotVisible
                    && let Err(identity) = discovery::is_current(
                        args.process_handle.raw(),
                        args.process_id,
                        created_ft,
                    )
                {
                    failure_win32 = identity.error;
                    if identity.state == ModuleState::Exited {
                        end_reason = SessionEndReason::ConfirmedGameExit;
                    }
                    let msg = identity.message();
                    raise_status(&msg, StatusSeverity::Error);
                    failure_reason = Some(msg);
                    break 'session;
                }
                if let Some(ref opts) = args.options {
                    desired_fps = limit_fps(desired_fps, opts.background_fps, vis);
                }
            }

            if !AppConfig::is_valid_fps(desired_fps) {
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
                            let msg = format!(
                                "读取到的帧率内存值异常 ({current_val})，为防止误写已停止解锁。"
                            );
                            raise_status(&msg, StatusSeverity::Error);
                            failure_reason = Some(msg);
                            break 'session;
                        }
                    } else {
                        consecutive_invalid_values = 0;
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
                                if pid_fail.state == ModuleState::Exited {
                                    end_reason = SessionEndReason::ConfirmedGameExit;
                                }
                                let msg = pid_fail.message();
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
                                let msg = f.message();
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
                                        let msg = "写入帧率后回读不一致，已停止监控。".to_string();
                                        raise_status(&msg, StatusSeverity::Error);
                                        failure_reason = Some(msg);
                                        break 'session;
                                    }
                                    Err(read_err) => {
                                        failure_win32 = read_err;
                                        let msg = if read_err == 5 {
                                            ModuleResult::fail(
                                                ModuleState::AccessDenied,
                                                "ReadProcessMemory/Readback",
                                                read_err,
                                            )
                                            .message()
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
                                        ModuleResult::fail(
                                            ModuleState::AccessDenied,
                                            "WriteProcessMemory",
                                            write_err,
                                        )
                                        .message()
                                    } else {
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
                        let msg = ModuleResult::fail(
                            ModuleState::AccessDenied,
                            "ReadProcessMemory",
                            read_err,
                        )
                        .message();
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
                        let msg = format_memory_error("读取游戏内存失败", read_err);
                        raise_status(&msg, StatusSeverity::Error);
                        failure_reason = Some(msg);
                        break 'session;
                    }
                    if after_st == ProcessCheckStatus::CheckFailed {
                        handle_invalidated = true;
                        failure_win32 = after_err;
                        let msg = format_process_check_error(after_err);
                        raise_status(&msg, StatusSeverity::Error);
                        failure_reason = Some(msg);
                        break 'session;
                    }
                    consecutive_read_errors += 1;
                    if consecutive_read_errors >= DEFAULT_MAX_CONSECUTIVE_READ_ERRORS {
                        failure_win32 = read_err;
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
            if signaled == WAIT_OBJECT_0 || args.stop_requested.load(Ordering::Acquire) {
                end_reason = SessionEndReason::UserStopped;
                break 'session;
            }
        }
        end_reason = SessionEndReason::UserStopped;
    }

    // === Finally cleanup (runs unconditionally on all exit paths) ===
    if let Some(mut tr) = tracker.take() {
        tr.stop();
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
                g.display_status = None;
            }
        }
    }
    // B5: If monitoring ended in a retryable error and SHA-256 identity was deferred on a trusted
    // launch, materialize the exact full SHA-256 identity NOW while `args.files` still holds
    // continuous `FILE_SHARE_READ` locks on both binaries. Fail closed (no retry_meta) on error.
    let retry_identity = if end_reason == SessionEndReason::MonitoringError
        && !args.stop_requested.load(Ordering::Acquire)
        && !handle_invalidated
        && !denied
        && failure_win32 != 5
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

    drop(args.files);

    let (is_current, state_to_notify, fire_game_exited) = {
        let mut g = inner.lock().unwrap_or_else(|e| e.into_inner());
        let is_cur = g.current.as_ref().is_some_and(|c| c.id == args.session_id)
            && g.active_session_id == args.session_id;
        if is_cur {
            g.current = None;
            effective_fps.store(0, Ordering::Release);
            g.active_session_id = 0;
            g.active_fps_rva = 0;
            if g.is_disposed {
                g.state = EngineState::Disposed;
                (true, None, false)
            } else if args.stop_requested.load(Ordering::Acquire)
                || end_reason == SessionEndReason::UserStopped
            {
                g.state = EngineState::UserStopped;
                (true, Some(EngineState::UserStopped), false)
            } else if end_reason == SessionEndReason::ConfirmedGameExit {
                g.tracked_handle = None;
                g.retry_meta = None;
                g.last_tracked_pid = 0;
                g.last_tracked_created = None;
                g.state = EngineState::GameExited;
                g.close_after_exit =
                    restored && args.options.as_ref().is_some_and(|o| o.auto_close);
                (true, Some(EngineState::GameExited), true)
            } else {
                g.tracked_handle = None;
                g.retry_meta = None;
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
                g.close_when_tracked_exits =
                    restored && args.options.as_ref().is_some_and(|o| o.auto_close);
                g.last_tracked_pid = args.process_id;
                g.last_tracked_created = args.process_created;
                g.state = EngineState::MonitoringError;
                (true, Some(EngineState::MonitoringError), false)
            }
        } else {
            (false, None, false)
        }
    };

    if end_reason == SessionEndReason::ConfirmedGameExit {
        logger::log_process_lifecycle("Exited", args.process_id, "Confirmed process exit", 0);
    } else if end_reason == SessionEndReason::MonitoringError
        && !args.stop_requested.load(Ordering::Acquire)
    {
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

fn query_session_with_retry(
    args: &WorkerArgs,
    loading: bool,
    mode: &str,
    runtime: &Instant,
    next_recovery_log_ms: &mut i64,
) -> (ModuleResult, ProcessCheckStatus, i32, bool) {
    let stage = if loading { "Startup" } else { "Runtime" };
    let start_ms = runtime.elapsed().as_millis() as i64;
    let mut denied = false;

    for retry in 0..=2 {
        let mut res = module_query::query_module(
            args.process_handle.raw(),
            args.process_id,
            pp_core::EXPECTED_UNITY_DLL_NAME,
        );
        let now = runtime.elapsed().as_millis() as i64;
        if res.state == ModuleState::Found && retry == 0 {
            return (res, ProcessCheckStatus::Running, 0, denied);
        }
        if res.state == ModuleState::AccessDenied {
            denied = true;
        }
        let (st, proc_err) = check_process_handle_status(args.process_handle.raw());
        let should_log = now >= *next_recovery_log_ms;
        if st != ProcessCheckStatus::Running {
            let st_str = if st == ProcessCheckStatus::Exited {
                "Exited"
            } else {
                "CheckFailed"
            };
            logger::log_info(
                "Module",
                &res.format_log(mode, stage, now, retry, st_str, "Stop"),
            );
            let check = ModuleResult::fail(
                if st == ProcessCheckStatus::Exited {
                    ModuleState::Exited
                } else {
                    ModuleState::CheckFailed
                },
                "WaitForSingleObject",
                proc_err,
            );
            return (check, st, proc_err, denied);
        }
        if retry > 0 && now - start_ms >= 1000 && res.state == ModuleState::Found {
            res = ModuleResult::fail(ModuleState::Timeout, res.api, 0);
        }
        if res.state == ModuleState::Found {
            if should_log {
                logger::log_info(
                    "Module",
                    &res.format_log(mode, stage, now, retry, "Running", "Revalidate"),
                );
                *next_recovery_log_ms = now + 30_000;
            }
            return (res, ProcessCheckStatus::Running, 0, denied);
        }
        if loading && res.state == ModuleState::Absent {
            return (res, ProcessCheckStatus::Running, 0, denied);
        }
        let initializing = loading && !args.attached && res.state == ModuleState::Empty;
        if (!initializing && res.state != ModuleState::Transient)
            || retry == 2
            || now - start_ms >= 900
        {
            logger::log_info(
                "Module",
                &res.format_log(mode, stage, now, retry, "Running", "Stop"),
            );
            return (res, ProcessCheckStatus::Running, 0, denied);
        }
        if should_log {
            logger::log_info(
                "Module",
                &res.format_log(mode, stage, now, retry, "Running", "Retry"),
            );
        }
        if unsafe { WaitForSingleObject(args.stop_event.raw(), 75) } == WAIT_OBJECT_0
            || args.stop_requested.load(Ordering::Acquire)
        {
            return (
                ModuleResult::fail(ModuleState::Cancelled, res.api, 0),
                ProcessCheckStatus::Running,
                0,
                denied,
            );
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
            return (check, st2, proc_err2, denied);
        }
        if runtime.elapsed().as_millis() as i64 - start_ms >= 1000 {
            return (
                ModuleResult::fail(ModuleState::Timeout, res.api, res.error),
                ProcessCheckStatus::Running,
                0,
                denied,
            );
        }
    }
    unreachable!()
}

fn close_outcome(requested: bool, signalled: bool) -> CloseResult {
    if signalled {
        CloseResult::Confirmed
    } else if requested {
        CloseResult::Requested
    } else {
        CloseResult::Failed
    }
}

#[cfg(test)]
mod ownership_tests {
    use super::*;

    #[test]
    fn denied_timeout_and_natural_exit_are_distinct() {
        assert_eq!(close_outcome(false, false), CloseResult::Failed);
        assert_eq!(close_outcome(true, false), CloseResult::Requested);
        assert_eq!(close_outcome(false, true), CloseResult::Confirmed);
        assert_eq!(close_outcome(true, true), CloseResult::Confirmed);
    }

    #[test]
    fn pinned_child_and_stale_or_unowned_sessions() {
        use std::os::windows::io::IntoRawHandle;
        use std::os::windows::process::CommandExt;
        let engine = FpsUnlockerEngine::new(None);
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
            g.state = EngineState::MonitoringError;
            g.next_session_id = 2;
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
        assert_eq!(engine.close_game_checked(2), CloseResult::Confirmed);
        assert!(engine.check_tracked_process_exited());
        assert_eq!(engine.close_game_checked(2), CloseResult::Confirmed);
        engine.dispose();
        assert_eq!(engine.close_game_checked(2), CloseResult::Unknown);
    }
}
