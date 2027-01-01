//! Stable C ABI (`petit_planet_core.dll`) for the Main WinUI 3 edition.
//!
//! Safety invariants:
//! - Matches `include/petit_planet_core.h` (`PP_ABI_VERSION = 2`).
//! - All structs are `#[repr(C)]` with `struct_size` validation.
//! - Zero panics cross the FFI boundary (`std::panic::catch_unwind`).
//! - Zero Rust types (`String`, `Vec`, `bool`) cross the boundary; UTF-8 buffers are caller-owned.
//! - Opaque handles are allocated and freed strictly on the Rust side.
// Every exported `extern "C"` function shares the C ABI safety contract documented in
// `include/petit_planet_core.h` and the crate header above (null-pointer guards, `struct_size` checks,
// caller-owned UTF-8 buffers, and `catch_unwind`).
#![allow(clippy::missing_safety_doc)]

use std::ffi::{CStr, c_char, c_void};
use std::panic::{AssertUnwindSafe, catch_unwind};
use std::path::Path;
use std::sync::atomic::{AtomicU32, Ordering};
use std::sync::{Arc, RwLock};

use pp_core::PRODUCT_VERSION;
use pp_core::config::AppConfig;
use pp_core::hud_proto::{HudVisibility, validate_hud_hotkey};
use pp_core::state::{
    EngineState, GameCandidate, StatusSeverity, WindowMode, parse_strict_int, try_step_fps,
};
use pp_multi_host::{MultiLaunchHook, MultiSettings};
use pp_win32::config_store::{self, InteractiveLoadError};
use pp_win32::discovery;
use pp_win32::display;
use pp_win32::engine::{
    EngineEventSink, FpsUnlockerEngine, LaunchAttemptError, LaunchHooks, describe_engine,
};
use pp_win32::hud_client::HudSessionManager;
use pp_win32::hud_store::{HudSettingsStore, probe_global_hotkey_available};
use pp_win32::lifetime::{self, SingleInstanceGate};
use pp_win32::logger;
use pp_win32::util;
use windows_sys::Win32::Foundation::HWND;

/// v2: PpConfigFields grew from 36 to 40 bytes (standard-only multi-instance count appended).
/// New host/old DLL and old host/new DLL are rejected at initialization instead of silently
/// misreading the config block.
pub const PP_ABI_VERSION: u32 = 2;

pub type PpStatus = i32;
pub const PP_OK: PpStatus = 0;
pub const PP_ERR_INVALID_ARG: PpStatus = -1;
pub const PP_ERR_NULL_PTR: PpStatus = -2;
pub const PP_ERR_BUFFER_TOO_SMALL: PpStatus = -3;
pub const PP_ERR_STRUCT_SIZE: PpStatus = -4;
pub const PP_ERR_IO: PpStatus = -5;
pub const PP_ERR_CANCELLED: PpStatus = -6;
pub const PP_ERR_NOT_FOUND: PpStatus = -7;
pub const PP_ERR_CONFLICT: PpStatus = -8;
pub const PP_ERR_ACCESS_DENIED: PpStatus = -9;
pub const PP_ERR_INVALID_STATE: PpStatus = -10;
pub const PP_ERR_NEEDS_CONFIRM: PpStatus = -11;
pub const PP_ERR_FAILED: PpStatus = -12;
pub const PP_ERR_PANIC: PpStatus = -99;

pub const PP_CFG_STR_GAME_PATH: u32 = 0;
pub const PP_CFG_STR_LAUNCH_ARGS: u32 = 1;
pub const PP_CFG_STR_MONITOR_ID: u32 = 2;
pub const PP_CFG_STR_MAIN_LANGUAGE: u32 = 3;
pub const PP_CFG_STR_LITE_LANGUAGE: u32 = 4;
fn preset(extra: &str, id: u32) -> &str {
    let key = format!("InstanceFps{}", id - 99);
    extra
        .lines()
        .rev()
        .filter_map(|s| s.split_once('='))
        .find(|(k, _)| k.trim().eq_ignore_ascii_case(&key))
        .map(|(_, v)| v.trim())
        .filter(|v| {
            v.bytes().all(|c| c.is_ascii_digit())
                && v.parse::<i32>().is_ok_and(AppConfig::is_valid_fps)
        })
        .unwrap_or("")
}
fn set_preset(extra: &mut String, id: u32, value: &str) {
    let key = format!("InstanceFps{}", id - 99);
    let mut updated = String::new();
    for s in extra.lines() {
        if !s
            .split_once('=')
            .is_some_and(|(k, _)| k.trim().eq_ignore_ascii_case(&key))
        {
            updated.push_str(s);
            updated.push_str("\r\n");
        }
    }
    if !value.is_empty() {
        updated.push_str(&format!("{key}={value}\r\n"));
    }
    *extra = updated;
}
#[test]
fn v2_requested_component_identity() {
    let exe = std::env::current_exe().unwrap();
    let name = exe.file_name().unwrap().to_str().unwrap();
    let digest = pp_win32::crypto::sha256_file_hex_upper(&exe).unwrap();
    let alternate = exe.with_file_name(name.to_ascii_uppercase());
    let check = |s: &std::path::Path| {
        check_component(name, Some(&digest), Some(s.to_str().unwrap())).is_some()
    };
    assert!(check(&alternate) && check(&exe.canonicalize().unwrap()));
    let dir = exe
        .parent()
        .unwrap()
        .join(format!("fixture-{}", std::process::id()));
    std::fs::create_dir(&dir).unwrap();
    let foreign = dir.join(name);
    std::fs::copy(&exe, &foreign).unwrap();
    assert!(!check(&foreign));
    std::fs::remove_file(&foreign).unwrap();
    std::fs::hard_link(&exe, &foreign).unwrap();
    assert!(!check(&foreign));
    std::fs::remove_file(foreign).unwrap();
    std::fs::remove_dir(dir).unwrap();
}
#[test]
fn independent_presets_survive_lite() {
    let (mut c, _, _) = AppConfig::parse_ini(
        "TargetFps=240\nInstanceFps1=240\nINSTANCEFPS1=\nInstanceFps2=120\nInstanceFps3=20\nInstanceFps10=1001\nFuture=abc",
    );
    assert_eq!(preset(&c.extra, 100), "");
    assert_eq!(preset(&c.extra, 109), "");
    set_preset(&mut c.extra, 109, "240");
    c.target_fps = 360;
    let (d, _, _) = AppConfig::parse_ini(&c.serialize_to_ini());
    assert_eq!(
        [100, 101, 102, 109].map(|i| preset(&d.extra, i)),
        ["", "120", "20", "240"]
    );
    assert!(d.extra.contains("Future=abc"));
}

pub const PP_CFG_FLAG_CUSTOM_MODE: u32 = 1 << 0;
pub const PP_CFG_FLAG_CHANGE_DESKTOP: u32 = 1 << 1;
pub const PP_CFG_FLAG_AUTO_CLOSE: u32 = 1 << 2;
pub const PP_CFG_FLAG_REDUCE_BG: u32 = 1 << 3;
pub const PP_CFG_FLAG_AUTO_ATTACH: u32 = 1 << 4;
pub const PP_CFG_FLAG_MIN_ON_LAUNCH: u32 = 1 << 5;
pub const PP_CFG_FLAG_MIN_TO_TRAY: u32 = 1 << 6;
/// Opt-in multi-account launch: each launched client is created suspended, injected with
/// `PetitPlanetMultiAgent.dll`, gated on `guard-event isolated`, then monitored independently.
pub const PP_CFG_FLAG_UNLOCK_MULTI_INSTANCE: u32 = 1 << 7;
/// Opt-out bit: when clear, the built-in in-process FPS agent is enabled by default.
/// Uses the existing flags field so C ABI v2 and PP_CONFIG_FIELDS_V2_SIZE remain unchanged.
pub const PP_CFG_FLAG_FPS_AGENT_DISABLED: u32 = 1 << 8;

pub struct PpGateHandle(SingleInstanceGate);
pub struct PpConfigHandle {
    inner: AppConfig,
    multi: MultiSettings,
}

impl PpConfigHandle {
    fn from_inner(mut inner: AppConfig) -> Self {
        let multi = MultiSettings::from_extra(&inner.extra);
        multi.write_into_extra(&mut inner.extra);
        Self { inner, multi }
    }

    fn sync_multi_extra(&mut self) {
        self.multi.write_into_extra(&mut self.inner.extra);
    }
}
pub struct PpEngineHandle {
    engine: FpsUnlockerEngine,
    sink: Option<Arc<FfiEngineSink>>,
}
pub struct PpHudSettingsHandle(HudSettingsStore);
pub struct PpHudManagerHandle(HudSessionManager);

pub type PpVoidCallback = Option<unsafe extern "C" fn(user_data: *mut c_void)>;
pub type PpConfirmCallback = Option<
    unsafe extern "C" fn(
        message_utf8: *const c_char,
        message_len: u32,
        user_data: *mut c_void,
    ) -> u32,
>;
pub type PpStateCallback = Option<unsafe extern "C" fn(new_state: u32, user_data: *mut c_void)>;
pub type PpStatusCallback = Option<
    unsafe extern "C" fn(
        message_utf8: *const c_char,
        message_len: u32,
        severity: u32,
        generation: u64,
        user_data: *mut c_void,
    ),
>;

#[repr(C)]
#[derive(Clone, Copy)]
pub struct PpEngineCallbacks {
    pub struct_size: u32,
    pub reserved: u32,
    pub on_state_changed: PpStateCallback,
    pub on_status_reported: PpStatusCallback,
    pub on_game_exited: PpVoidCallback,
    pub user_data: *mut c_void,
}

#[repr(C)]
#[derive(Clone, Copy)]
pub struct PpConfigFields {
    pub struct_size: u32,
    pub target_fps: i32,
    pub window_mode: i32,
    pub width: i32,
    pub height: i32,
    pub refresh: i32,
    pub priority: i32,
    pub background_fps: i32,
    pub flags: u32,
    pub multi_instance_count: i32,
}

#[repr(C)]
#[derive(Clone, Copy)]
pub struct PpSaveInfo {
    pub struct_size: u32,
    pub outcome: u32,
    pub write_blocked: u32,
    pub reserved: u32,
}

#[repr(C)]
#[derive(Clone, Copy)]
pub struct PpMonitorInfo {
    pub struct_size: u32,
    pub primary: u32,
    pub bounds_x: i32,
    pub bounds_y: i32,
    pub bounds_w: i32,
    pub bounds_h: i32,
    pub work_x: i32,
    pub work_y: i32,
    pub work_w: i32,
    pub work_h: i32,
    pub current_width: i32,
    pub current_height: i32,
    pub current_hz: i32,
    pub current_bits: i32,
    pub current_flags: i32,
    pub id: [u8; 256],
    pub device_name: [u8; 64],
    pub label: [u8; 256],
}

#[repr(C)]
#[derive(Clone, Copy)]
pub struct PpGameCandidate {
    pub struct_size: u32,
    pub pid: u32,
    pub parent_pid: u32,
    pub reserved: u32,
    pub created_filetime: i64,
}

#[repr(C)]
#[derive(Clone, Copy)]
pub struct PpModuleResult {
    pub struct_size: u32,
    pub state: u32,
    pub win32_error: i32,
    pub module_size: u32,
    pub base_address: u64,
}

#[repr(C)]
#[derive(Clone, Copy)]
pub struct PpEngineSnapshot {
    pub struct_size: u32,
    pub state: u32,
    pub is_running: u32,
    pub is_initialized: u32,
    pub is_attached: u32,
    pub can_retry: u32,
    pub close_after_exit: u32,
    pub active_pid: u32,
    pub active_fps_rva: u32,
    pub target_fps: i32,
    pub effective_fps: i32,
    pub session_background_fps: i32,
    pub visibility_state: u32,
    pub reserved: u32,
    pub session_generation: u64,
}

#[repr(C)]
#[derive(Clone, Copy)]
pub struct PpHudState {
    pub struct_size: u32,
    pub connection_state: u32,
    pub has_snapshot: u32,
    pub self_check_ok: u32,
    pub active_pid: u32,
    pub desired: u32,
    pub observed: u32,
    pub hud_targets: i32,
    pub valid_targets: i32,
    pub zero_alpha: i32,
    pub hotkey_vk: i32,
    pub hotkey_mods: i32,
    pub active_created: u64,
    pub rewrites: u64,
}

fn guard<F: FnOnce() -> PpStatus>(f: F) -> PpStatus {
    match catch_unwind(AssertUnwindSafe(f)) {
        Ok(st) => st,
        Err(_) => PP_ERR_PANIC,
    }
}

unsafe fn read_cstr<'a>(ptr: *const c_char) -> Option<&'a str> {
    if ptr.is_null() {
        return None;
    }
    // SAFETY: Caller guarantees valid NUL-terminated UTF-8 string.
    unsafe { CStr::from_ptr(ptr) }.to_str().ok()
}

unsafe fn write_utf8_buf(s: &str, out_buf: *mut c_char, cap: u32, out_len: *mut u32) -> PpStatus {
    let bytes = s.as_bytes();
    let req = bytes.len() as u32;
    if !out_len.is_null() {
        unsafe { *out_len = req };
    }
    if out_buf.is_null() || cap == 0 {
        return if bytes.is_empty() {
            PP_OK
        } else {
            PP_ERR_BUFFER_TOO_SMALL
        };
    }
    if (cap as usize) <= bytes.len() {
        // Truncate safely on a UTF-8 char boundary with NUL terminator and report required size
        let mut copy_n = (cap as usize) - 1;
        while copy_n > 0 && !s.is_char_boundary(copy_n) {
            copy_n -= 1;
        }
        unsafe {
            std::ptr::copy_nonoverlapping(bytes.as_ptr(), out_buf.cast::<u8>(), copy_n);
            *out_buf.add(copy_n) = 0;
        }
        return PP_ERR_BUFFER_TOO_SMALL;
    }
    unsafe {
        std::ptr::copy_nonoverlapping(bytes.as_ptr(), out_buf.cast::<u8>(), bytes.len());
        *out_buf.add(bytes.len()) = 0;
    }
    PP_OK
}

fn write_fixed_utf8<const N: usize>(dst: &mut [u8; N], s: &str) {
    dst.fill(0);
    let bytes = s.as_bytes();
    let mut n = bytes.len().min(N - 1);
    while n > 0 && !s.is_char_boundary(n) {
        n -= 1;
    }
    dst[..n].copy_from_slice(&bytes[..n]);
}

fn is_cancel_flag_set(flag: *const u32) -> bool {
    if flag.is_null() {
        return false;
    }
    // SAFETY: Caller pins a 4-byte aligned `uint32_t` cancel flag for the duration of the FFI call.
    let atomic = unsafe { &*(flag.cast::<AtomicU32>()) };
    atomic.load(Ordering::Acquire) != 0
}

// SAFETY: callers supply at least the u32 header. Reject shorter ABI layouts
// before creating a full reference or committing a save.
unsafe fn valid_header<T>(ptr: *const T) -> bool {
    !ptr.is_null()
        && ptr.is_aligned()
        && unsafe { ptr.cast::<u32>().read_unaligned() } == size_of::<T>() as u32
}

fn fill_save_info(cfg: &AppConfig, out_info: *mut PpSaveInfo) -> PpStatus {
    if out_info.is_null() {
        return PP_OK;
    }
    if !unsafe { valid_header(out_info) } {
        return PP_ERR_STRUCT_SIZE;
    }
    let info = unsafe { &mut *out_info };
    info.outcome = cfg.last_save_outcome as u32;
    info.write_blocked = u32::from(cfg.write_blocked);
    info.reserved = 0;
    PP_OK
}

struct FfiEngineSink {
    // Read-locked during callback invocation; write-locked and cleared in `pp_engine_destroy`
    // so no callback can be in-flight or ever fire after `pp_engine_destroy` returns (even if
    // a worker thread timed out on join and remains detached).
    alive: RwLock<bool>,
    on_state_changed: PpStateCallback,
    on_status_reported: PpStatusCallback,
    on_game_exited: PpVoidCallback,
    user_data: usize,
}

impl FfiEngineSink {
    fn deactivate(&self) {
        let mut guard = self.alive.write().unwrap_or_else(|e| e.into_inner());
        *guard = false;
    }
}

// SAFETY: Callback function pointers and opaque user_data token are provided by the host and valid
// until `pp_engine_destroy` drains `alive` and returns.
unsafe impl Send for FfiEngineSink {}
unsafe impl Sync for FfiEngineSink {}

impl EngineEventSink for FfiEngineSink {
    fn on_state_changed(&self, state: EngineState) {
        let guard = self.alive.read().unwrap_or_else(|e| e.into_inner());
        if !*guard {
            return;
        }
        if let Some(cb) = self.on_state_changed {
            unsafe { cb(state as u32, self.user_data as *mut c_void) };
        }
    }

    fn on_status_reported(&self, message: &str, severity: StatusSeverity, generation: u64) {
        let guard = self.alive.read().unwrap_or_else(|e| e.into_inner());
        if !*guard {
            return;
        }
        if let Some(cb) = self.on_status_reported {
            let bytes = message.as_bytes();
            let mut stack_buf = [0u8; 512];
            let mut heap_buf;
            let ptr = if bytes.len() < stack_buf.len() {
                stack_buf[..bytes.len()].copy_from_slice(bytes);
                stack_buf[bytes.len()] = 0;
                stack_buf.as_ptr()
            } else {
                heap_buf = Vec::with_capacity(bytes.len() + 1);
                heap_buf.extend_from_slice(bytes);
                heap_buf.push(0);
                heap_buf.as_ptr()
            };
            unsafe {
                cb(
                    ptr.cast::<c_char>(),
                    bytes.len() as u32,
                    severity as u32,
                    generation,
                    self.user_data as *mut c_void,
                );
            }
        }
    }

    fn on_game_exited(&self) {
        let guard = self.alive.read().unwrap_or_else(|e| e.into_inner());
        if !*guard {
            return;
        }
        if let Some(cb) = self.on_game_exited {
            unsafe { cb(self.user_data as *mut c_void) };
        }
    }
}

// === ABI & Version ===

#[unsafe(no_mangle)]
pub extern "C" fn pp_abi_version() -> u32 {
    PP_ABI_VERSION
}

#[unsafe(no_mangle)]
pub unsafe extern "C" fn pp_product_version(
    out_buf: *mut c_char,
    cap: u32,
    out_len: *mut u32,
) -> PpStatus {
    guard(|| unsafe { write_utf8_buf(PRODUCT_VERSION, out_buf, cap, out_len) })
}

// === Lifetime & Single-Instance Gate ===

#[unsafe(no_mangle)]
pub unsafe extern "C" fn pp_lifetime_init_isolated(test_root_utf8: *const c_char) -> PpStatus {
    guard(|| {
        let Some(root) = (unsafe { read_cstr(test_root_utf8) }) else {
            return PP_ERR_NULL_PTR;
        };
        if root.is_empty() {
            return PP_ERR_INVALID_ARG;
        }
        lifetime::isolate(Path::new(root), true);
        PP_OK
    })
}

#[unsafe(no_mangle)]
pub extern "C" fn pp_lifetime_is_isolated() -> u32 {
    u32::from(lifetime::is_isolated())
}

#[unsafe(no_mangle)]
pub unsafe extern "C" fn pp_lifetime_config_path(
    out_buf: *mut c_char,
    cap: u32,
    out_len: *mut u32,
) -> PpStatus {
    guard(|| match lifetime::local_app_data_config_path() {
        Ok(p) => unsafe { write_utf8_buf(&p.to_string_lossy(), out_buf, cap, out_len) },
        Err(_) => PP_ERR_IO,
    })
}

#[unsafe(no_mangle)]
pub unsafe extern "C" fn pp_lifetime_acquire_gate(
    out_gate: *mut *mut PpGateHandle,
    out_is_owner: *mut u32,
) -> PpStatus {
    guard(|| {
        if out_gate.is_null() || out_is_owner.is_null() {
            return PP_ERR_NULL_PTR;
        }
        unsafe {
            *out_gate = std::ptr::null_mut();
            *out_is_owner = 0;
        }
        let (gate_opt, is_owner) = SingleInstanceGate::acquire();
        unsafe { *out_is_owner = u32::from(is_owner) };
        if let Some(gate) = gate_opt {
            unsafe { *out_gate = Box::into_raw(Box::new(PpGateHandle(gate))) };
        }
        PP_OK
    })
}

#[unsafe(no_mangle)]
pub unsafe extern "C" fn pp_lifetime_listen_activate(
    gate: *mut PpGateHandle,
    cb: PpVoidCallback,
    user_data: *mut c_void,
) -> PpStatus {
    guard(|| {
        if gate.is_null() {
            return PP_ERR_NULL_PTR;
        }
        let Some(func) = cb else {
            return PP_ERR_INVALID_ARG;
        };
        let ud = user_data as usize;
        let g = unsafe { &mut *gate };
        g.0.listen(move || unsafe {
            func(ud as *mut c_void);
        });
        PP_OK
    })
}

#[unsafe(no_mangle)]
pub unsafe extern "C" fn pp_lifetime_unlisten_activate(gate: *mut PpGateHandle) -> PpStatus {
    guard(|| {
        if gate.is_null() {
            return PP_ERR_NULL_PTR;
        }
        let g = unsafe { &mut *gate };
        if g.0.unlisten() { PP_OK } else { PP_ERR_FAILED }
    })
}

#[unsafe(no_mangle)]
pub unsafe extern "C" fn pp_lifetime_release_gate(gate: *mut PpGateHandle) {
    let _ = guard(|| {
        if !gate.is_null() {
            unsafe {
                drop(Box::from_raw(gate));
            }
        }
        PP_OK
    });
}

// === Logging, Redaction & Log Reader ===

#[unsafe(no_mangle)]
pub unsafe extern "C" fn pp_log_get_path(
    out_buf: *mut c_char,
    cap: u32,
    out_len: *mut u32,
) -> PpStatus {
    guard(|| {
        let p = logger::get_log_file_path();
        unsafe { write_utf8_buf(&p.to_string_lossy(), out_buf, cap, out_len) }
    })
}

#[unsafe(no_mangle)]
pub unsafe extern "C" fn pp_log_set_path_for_test(path_utf8: *const c_char) -> PpStatus {
    guard(|| {
        if path_utf8.is_null() {
            logger::set_log_file_path_for_testing(None);
            return PP_OK;
        }
        let Some(p) = (unsafe { read_cstr(path_utf8) }) else {
            return PP_ERR_INVALID_ARG;
        };
        if p.trim().is_empty() {
            logger::set_log_file_path_for_testing(None);
        } else {
            logger::set_log_file_path_for_testing(Some(Path::new(p).to_path_buf()));
        }
        PP_OK
    })
}

#[unsafe(no_mangle)]
pub unsafe extern "C" fn pp_log_write(
    level: u32,
    category_utf8: *const c_char,
    message_utf8: *const c_char,
    win32_error: i32,
) {
    let _ = guard(|| {
        let cat = unsafe { read_cstr(category_utf8) }.unwrap_or("General");
        let msg = unsafe { read_cstr(message_utf8) }.unwrap_or("");
        let lvl = match level {
            1 => "WARN",
            2 => "ERROR",
            _ => "INFO",
        };
        logger::write_entry(lvl, cat, msg, win32_error);
        PP_OK
    });
}

#[unsafe(no_mangle)]
pub unsafe extern "C" fn pp_redact_paths(
    input_utf8: *const c_char,
    out_buf: *mut c_char,
    cap: u32,
    out_len: *mut u32,
) -> PpStatus {
    guard(|| {
        let Some(input) = (unsafe { read_cstr(input_utf8) }) else {
            return PP_ERR_NULL_PTR;
        };
        let redacted = util::redact_sensitive_paths(input);
        unsafe { write_utf8_buf(&redacted, out_buf, cap, out_len) }
    })
}

#[unsafe(no_mangle)]
pub unsafe extern "C" fn pp_log_clean_body(
    input_utf8: *const c_char,
    out_buf: *mut c_char,
    cap: u32,
    out_len: *mut u32,
) -> PpStatus {
    guard(|| {
        let Some(input) = (unsafe { read_cstr(input_utf8) }) else {
            return PP_ERR_NULL_PTR;
        };
        let cleaned = pp_core::redact::clean_log_body(input);
        unsafe { write_utf8_buf(&cleaned, out_buf, cap, out_len) }
    })
}

#[unsafe(no_mangle)]
pub unsafe extern "C" fn pp_log_load_rows(
    log_path_utf8: *const c_char,
    source_mode: u32,
    out_buf: *mut c_char,
    cap: u32,
    out_len: *mut u32,
) -> PpStatus {
    guard(|| {
        let Some(p) = (unsafe { read_cstr(log_path_utf8) }) else {
            return PP_ERR_NULL_PTR;
        };
        let serialized = logger::load_redacted_log_rows(Path::new(p), source_mode);
        unsafe { write_utf8_buf(&serialized, out_buf, cap, out_len) }
    })
}

#[unsafe(no_mangle)]
pub unsafe extern "C" fn pp_log_export_safe(
    dest_path_utf8: *const c_char,
    log_path_utf8: *const c_char,
    text_utf8: *const c_char,
    err_buf: *mut c_char,
    err_cap: u32,
    err_len: *mut u32,
) -> PpStatus {
    guard(|| {
        let (Some(dest), Some(log), Some(text)) = (
            unsafe { read_cstr(dest_path_utf8) },
            unsafe { read_cstr(log_path_utf8) },
            unsafe { read_cstr(text_utf8) },
        ) else {
            return PP_ERR_NULL_PTR;
        };
        match logger::export_log_safe(Path::new(dest), Path::new(log), text) {
            Ok(()) => PP_OK,
            Err(e) => {
                let _ = unsafe { write_utf8_buf(&e, err_buf, err_cap, err_len) };
                PP_ERR_IO
            }
        }
    })
}

// === Configuration ===

#[unsafe(no_mangle)]
pub unsafe extern "C" fn pp_config_load_interactive(
    prefer_shared_cb: PpConfirmCallback,
    user_data: *mut c_void,
    out_cfg: *mut *mut PpConfigHandle,
    warn_buf: *mut c_char,
    warn_cap: u32,
    warn_len: *mut u32,
    err_buf: *mut c_char,
    err_cap: u32,
    err_len: *mut u32,
) -> PpStatus {
    guard(|| {
        if out_cfg.is_null() {
            return PP_ERR_NULL_PTR;
        }
        unsafe { *out_cfg = std::ptr::null_mut() };
        let res = config_store::load_interactive(|prompt| {
            if let Some(cb) = prefer_shared_cb {
                let mut b = prompt.as_bytes().to_vec();
                b.push(0);
                unsafe { cb(b.as_ptr().cast(), prompt.len() as u32, user_data) != 0 }
            } else {
                false
            }
        });
        match res {
            Ok((cfg, warn)) => {
                if let Some(w) = warn {
                    let _ = unsafe { write_utf8_buf(&w, warn_buf, warn_cap, warn_len) };
                } else {
                    let _ = unsafe { write_utf8_buf("", warn_buf, warn_cap, warn_len) };
                }
                unsafe { *out_cfg = Box::into_raw(Box::new(PpConfigHandle::from_inner(cfg))) };
                PP_OK
            }
            Err(InteractiveLoadError::Cancelled) => PP_ERR_CANCELLED,
            Err(InteractiveLoadError::Io(msg)) => {
                let _ = unsafe { write_utf8_buf(&msg, err_buf, err_cap, err_len) };
                PP_ERR_IO
            }
        }
    })
}

#[unsafe(no_mangle)]
pub unsafe extern "C" fn pp_config_load_path(
    path_utf8: *const c_char,
    out_cfg: *mut *mut PpConfigHandle,
    warn_buf: *mut c_char,
    warn_cap: u32,
    warn_len: *mut u32,
) -> PpStatus {
    guard(|| {
        if out_cfg.is_null() {
            return PP_ERR_NULL_PTR;
        }
        let Some(p) = (unsafe { read_cstr(path_utf8) }) else {
            return PP_ERR_NULL_PTR;
        };
        let (cfg, warn) = config_store::load_from_path(Path::new(p));
        let _ =
            unsafe { write_utf8_buf(warn.as_deref().unwrap_or(""), warn_buf, warn_cap, warn_len) };
        unsafe { *out_cfg = Box::into_raw(Box::new(PpConfigHandle::from_inner(cfg))) };
        PP_OK
    })
}

#[unsafe(no_mangle)]
pub unsafe extern "C" fn pp_config_snapshot(cfg: *const PpConfigHandle) -> *mut PpConfigHandle {
    match catch_unwind(AssertUnwindSafe(|| {
        if cfg.is_null() {
            return std::ptr::null_mut();
        }
        let src = unsafe { &*cfg };
        // from_inner and changed multi fields already canonicalize the opaque keys.
        Box::into_raw(Box::new(PpConfigHandle {
            inner: src.inner.snapshot(),
            multi: src.multi,
        }))
    })) {
        Ok(ptr) => ptr,
        Err(_) => std::ptr::null_mut(),
    }
}

#[unsafe(no_mangle)]
pub unsafe extern "C" fn pp_config_free(cfg: *mut PpConfigHandle) {
    let _ = guard(|| {
        if !cfg.is_null() {
            unsafe { drop(Box::from_raw(cfg)) };
        }
        PP_OK
    });
}

#[unsafe(no_mangle)]
pub unsafe extern "C" fn pp_config_get_fields(
    cfg: *const PpConfigHandle,
    out_fields: *mut PpConfigFields,
) -> PpStatus {
    guard(|| {
        if cfg.is_null() || out_fields.is_null() {
            return PP_ERR_NULL_PTR;
        }
        // Only the u32 header is readable for a mismatched ABI. A matching
        // caller guarantees aligned storage for the entire repr(C) object.
        if unsafe { out_fields.cast::<u32>().read_unaligned() }
            != size_of::<PpConfigFields>() as u32
        {
            return PP_ERR_STRUCT_SIZE;
        }
        let f = unsafe { &mut *out_fields };
        let handle = unsafe { &*cfg };
        let c = &handle.inner;
        f.target_fps = c.target_fps;
        f.window_mode = c.window_mode as i32;
        f.width = c.width;
        f.height = c.height;
        f.refresh = c.refresh;
        f.priority = c.priority;
        f.background_fps = c.background_fps;
        let mut flags = 0u32;
        if c.custom_mode {
            flags |= PP_CFG_FLAG_CUSTOM_MODE;
        }
        if c.change_desktop {
            flags |= PP_CFG_FLAG_CHANGE_DESKTOP;
        }
        if c.auto_close {
            flags |= PP_CFG_FLAG_AUTO_CLOSE;
        }
        if c.reduce_background {
            flags |= PP_CFG_FLAG_REDUCE_BG;
        }
        if c.auto_attach {
            flags |= PP_CFG_FLAG_AUTO_ATTACH;
        }
        if c.minimize_on_launch {
            flags |= PP_CFG_FLAG_MIN_ON_LAUNCH;
        }
        if c.minimize_to_tray_on_close {
            flags |= PP_CFG_FLAG_MIN_TO_TRAY;
        }
        if handle.multi.unlock {
            flags |= PP_CFG_FLAG_UNLOCK_MULTI_INSTANCE;
        }
        if !c.fps_agent {
            flags |= PP_CFG_FLAG_FPS_AGENT_DISABLED;
        }
        f.flags = flags;
        f.multi_instance_count = handle.multi.count;
        PP_OK
    })
}

#[unsafe(no_mangle)]
pub unsafe extern "C" fn pp_config_set_fields(
    cfg: *mut PpConfigHandle,
    fields: *const PpConfigFields,
) -> PpStatus {
    guard(|| {
        if cfg.is_null() || fields.is_null() {
            return PP_ERR_NULL_PTR;
        }
        // Only the u32 header is readable for a mismatched ABI. A matching
        // caller guarantees aligned storage for the entire repr(C) object.
        if unsafe { fields.cast::<u32>().read_unaligned() } != size_of::<PpConfigFields>() as u32 {
            return PP_ERR_STRUCT_SIZE;
        }
        let f = unsafe { &*fields };
        let Some(wm) = WindowMode::from_i32(f.window_mode) else {
            return PP_ERR_INVALID_ARG;
        };
        let handle = unsafe { &mut *cfg };
        let c = &mut handle.inner;
        c.target_fps = AppConfig::clamp_fps(f.target_fps);
        c.window_mode = wm;
        c.width = f.width;
        c.height = f.height;
        c.refresh = f.refresh;
        c.priority = f.priority;
        c.background_fps = f.background_fps;
        c.custom_mode = (f.flags & PP_CFG_FLAG_CUSTOM_MODE) != 0;
        c.change_desktop = (f.flags & PP_CFG_FLAG_CHANGE_DESKTOP) != 0;
        c.auto_close = (f.flags & PP_CFG_FLAG_AUTO_CLOSE) != 0;
        c.reduce_background = (f.flags & PP_CFG_FLAG_REDUCE_BG) != 0;
        c.auto_attach = (f.flags & PP_CFG_FLAG_AUTO_ATTACH) != 0;
        c.minimize_on_launch = (f.flags & PP_CFG_FLAG_MIN_ON_LAUNCH) != 0;
        c.minimize_to_tray_on_close = (f.flags & PP_CFG_FLAG_MIN_TO_TRAY) != 0;
        c.fps_agent = (f.flags & PP_CFG_FLAG_FPS_AGENT_DISABLED) == 0;
        let multi = MultiSettings {
            unlock: f.flags & PP_CFG_FLAG_UNLOCK_MULTI_INSTANCE != 0,
            count: MultiSettings::clamp_count(f.multi_instance_count),
        };
        if handle.multi != multi {
            handle.multi = multi;
            handle.sync_multi_extra();
        }
        PP_OK
    })
}

#[unsafe(no_mangle)]
pub unsafe extern "C" fn pp_config_get_string(
    cfg: *const PpConfigHandle,
    field_id: u32,
    out_buf: *mut c_char,
    cap: u32,
    out_len: *mut u32,
) -> PpStatus {
    guard(|| {
        if cfg.is_null() {
            return PP_ERR_NULL_PTR;
        }
        let c = &unsafe { &*cfg }.inner;
        let s = match field_id {
            100..=109 => {
                return unsafe {
                    write_utf8_buf(preset(&c.extra, field_id), out_buf, cap, out_len)
                };
            }
            PP_CFG_STR_GAME_PATH => &c.game_path,
            PP_CFG_STR_LAUNCH_ARGS => &c.launch_args,
            PP_CFG_STR_MONITOR_ID => &c.monitor_id,
            PP_CFG_STR_MAIN_LANGUAGE => &c.main_language,
            PP_CFG_STR_LITE_LANGUAGE => &c.lite_language,
            _ => return PP_ERR_INVALID_ARG,
        };
        unsafe { write_utf8_buf(s, out_buf, cap, out_len) }
    })
}

#[unsafe(no_mangle)]
pub unsafe extern "C" fn pp_config_set_string(
    cfg: *mut PpConfigHandle,
    field_id: u32,
    val_utf8: *const c_char,
) -> PpStatus {
    guard(|| {
        if cfg.is_null() {
            return PP_ERR_NULL_PTR;
        }
        let val = unsafe { read_cstr(val_utf8) }.unwrap_or("");
        let c = &mut unsafe { &mut *cfg }.inner;
        match field_id {
            100..=109 => {
                if !val.is_empty()
                    && (!val.bytes().all(|b| b.is_ascii_digit())
                        || !val.parse::<i32>().is_ok_and(AppConfig::is_valid_fps))
                {
                    return PP_ERR_INVALID_ARG;
                }
                set_preset(&mut c.extra, field_id, val);
            }
            PP_CFG_STR_GAME_PATH => c.game_path = val.to_string(),
            PP_CFG_STR_LAUNCH_ARGS => c.launch_args = val.to_string(),
            PP_CFG_STR_MONITOR_ID => c.monitor_id = val.to_string(),
            PP_CFG_STR_MAIN_LANGUAGE => {
                if !AppConfig::valid_language(false, val) {
                    return PP_ERR_INVALID_ARG;
                }
                c.main_language = val.to_string();
            }
            PP_CFG_STR_LITE_LANGUAGE => {
                if !AppConfig::valid_language(true, val) {
                    return PP_ERR_INVALID_ARG;
                }
                c.lite_language = val.to_string();
            }
            _ => return PP_ERR_INVALID_ARG,
        }
        PP_OK
    })
}

#[unsafe(no_mangle)]
pub unsafe extern "C" fn pp_config_try_apply_game_path(
    cfg: *mut PpConfigHandle,
    input_utf8: *const c_char,
    out_applied: *mut u32,
) -> PpStatus {
    guard(|| {
        if cfg.is_null() || out_applied.is_null() {
            return PP_ERR_NULL_PTR;
        }
        let input = unsafe { read_cstr(input_utf8) }.unwrap_or("");
        let c = &mut unsafe { &mut *cfg }.inner;
        match discovery::validate_game_executable_path(input) {
            Ok(norm) => {
                c.game_path = norm;
                unsafe { *out_applied = 1 };
            }
            Err(_) => {
                unsafe { *out_applied = 0 };
            }
        }
        PP_OK
    })
}

#[unsafe(no_mangle)]
pub unsafe extern "C" fn pp_config_save(
    cfg: *mut PpConfigHandle,
    out_info: *mut PpSaveInfo,
    err_buf: *mut c_char,
    err_cap: u32,
    err_len: *mut u32,
) -> PpStatus {
    guard(|| {
        if cfg.is_null() {
            return PP_ERR_NULL_PTR;
        }
        let c = &mut unsafe { &mut *cfg }.inner;
        if !out_info.is_null() && !unsafe { valid_header(out_info) } {
            return PP_ERR_STRUCT_SIZE;
        }
        let res = config_store::save(c);
        let st = fill_save_info(c, out_info);
        if st != PP_OK {
            return st;
        }
        match res {
            Ok(()) => PP_OK,
            Err(e) => {
                let _ = unsafe { write_utf8_buf(&e, err_buf, err_cap, err_len) };
                if c.write_blocked {
                    PP_ERR_CONFLICT
                } else {
                    PP_ERR_IO
                }
            }
        }
    })
}

#[unsafe(no_mangle)]
pub unsafe extern "C" fn pp_config_save_options(
    owner: *mut PpConfigHandle,
    draft: *mut PpConfigHandle,
    out_info: *mut PpSaveInfo,
    err_buf: *mut c_char,
    err_cap: u32,
    err_len: *mut u32,
) -> PpStatus {
    guard(|| {
        if owner.is_null() || draft.is_null() {
            return PP_ERR_NULL_PTR;
        }
        let o = &mut unsafe { &mut *owner }.inner;
        let d = &mut unsafe { &mut *draft }.inner;
        if !out_info.is_null() && !unsafe { valid_header(out_info) } {
            return PP_ERR_STRUCT_SIZE;
        }
        let res = config_store::save_options(o, d);
        let st = fill_save_info(o, out_info);
        if st != PP_OK {
            return st;
        }
        match res {
            Ok(()) => PP_OK,
            Err(e) => {
                let _ = unsafe { write_utf8_buf(&e, err_buf, err_cap, err_len) };
                if o.write_blocked {
                    PP_ERR_CONFLICT
                } else {
                    PP_ERR_IO
                }
            }
        }
    })
}

#[unsafe(no_mangle)]
pub unsafe extern "C" fn pp_config_save_language(
    owner: *mut PpConfigHandle,
    is_lite: u32,
    tag_utf8: *const c_char,
    open_draft: *mut PpConfigHandle,
    out_info: *mut PpSaveInfo,
    err_buf: *mut c_char,
    err_cap: u32,
    err_len: *mut u32,
) -> PpStatus {
    guard(|| {
        if owner.is_null() || tag_utf8.is_null() {
            return PP_ERR_NULL_PTR;
        }
        let Some(tag) = (unsafe { read_cstr(tag_utf8) }) else {
            return PP_ERR_INVALID_ARG;
        };
        let o = &mut unsafe { &mut *owner }.inner;
        let d = if open_draft.is_null() {
            None
        } else {
            Some(&mut unsafe { &mut *open_draft }.inner)
        };
        if !out_info.is_null() && !unsafe { valid_header(out_info) } {
            return PP_ERR_STRUCT_SIZE;
        }
        let res = config_store::save_language(o, is_lite != 0, tag, d);
        let st = fill_save_info(o, out_info);
        if st != PP_OK {
            return st;
        }
        match res {
            Ok(()) => PP_OK,
            Err(e) => {
                let _ = unsafe { write_utf8_buf(&e, err_buf, err_cap, err_len) };
                if o.write_blocked {
                    PP_ERR_CONFLICT
                } else {
                    PP_ERR_IO
                }
            }
        }
    })
}

#[unsafe(no_mangle)]
pub unsafe extern "C" fn pp_config_preserve_draft(
    cfg: *const PpConfigHandle,
    feedback_buf: *mut c_char,
    feedback_cap: u32,
    feedback_len: *mut u32,
    path_buf: *mut c_char,
    path_cap: u32,
    path_len: *mut u32,
) -> PpStatus {
    guard(|| {
        if cfg.is_null() {
            return PP_ERR_NULL_PTR;
        }
        let c = &unsafe { &*cfg }.inner;
        match config_store::preserve_draft(c) {
            Ok((fb, p)) => {
                let _ = unsafe { write_utf8_buf(&fb, feedback_buf, feedback_cap, feedback_len) };
                let _ =
                    unsafe { write_utf8_buf(&p.to_string_lossy(), path_buf, path_cap, path_len) };
                PP_OK
            }
            Err(e) => {
                let _ = unsafe { write_utf8_buf(&e, feedback_buf, feedback_cap, feedback_len) };
                PP_ERR_IO
            }
        }
    })
}

#[unsafe(no_mangle)]
pub unsafe extern "C" fn pp_config_matches_existing_copy(
    cfg: *const PpConfigHandle,
    existing_path_utf8: *const c_char,
    out_matches: *mut u32,
    name_buf: *mut c_char,
    name_cap: u32,
    name_len: *mut u32,
) -> PpStatus {
    guard(|| {
        if cfg.is_null() || out_matches.is_null() {
            return PP_ERR_NULL_PTR;
        }
        unsafe { *out_matches = 0 };
        let existing = unsafe { read_cstr(existing_path_utf8) }.unwrap_or("");
        let c = &unsafe { &*cfg }.inner;
        if let Some((matched, name)) = config_store::matches_existing_copy(c, existing) {
            unsafe { *out_matches = u32::from(matched) };
            let _ = unsafe { write_utf8_buf(&name, name_buf, name_cap, name_len) };
        }
        PP_OK
    })
}

#[unsafe(no_mangle)]
pub unsafe extern "C" fn pp_config_get_last_save_info(
    cfg: *const PpConfigHandle,
    out_info: *mut PpSaveInfo,
    cleanup_buf: *mut c_char,
    cleanup_cap: u32,
    cleanup_len: *mut u32,
    reason_buf: *mut c_char,
    reason_cap: u32,
    reason_len: *mut u32,
    draft_buf: *mut c_char,
    draft_cap: u32,
    draft_len: *mut u32,
    backup_buf: *mut c_char,
    backup_cap: u32,
    backup_len: *mut u32,
) -> PpStatus {
    guard(|| {
        if cfg.is_null() {
            return PP_ERR_NULL_PTR;
        }
        let c = &unsafe { &*cfg }.inner;
        let st = fill_save_info(c, out_info);
        if st != PP_OK {
            return st;
        }
        let _ = unsafe {
            write_utf8_buf(
                c.last_cleanup_warning.as_deref().unwrap_or(""),
                cleanup_buf,
                cleanup_cap,
                cleanup_len,
            )
        };
        let _ = unsafe {
            write_utf8_buf(
                c.write_blocked_reason.as_deref().unwrap_or(""),
                reason_buf,
                reason_cap,
                reason_len,
            )
        };
        let _ = unsafe {
            write_utf8_buf(
                c.last_conflict_draft_path.as_deref().unwrap_or(""),
                draft_buf,
                draft_cap,
                draft_len,
            )
        };
        let _ = unsafe {
            write_utf8_buf(
                c.last_conflict_backup_path.as_deref().unwrap_or(""),
                backup_buf,
                backup_cap,
                backup_len,
            )
        };
        PP_OK
    })
}

#[unsafe(no_mangle)]
pub unsafe extern "C" fn pp_config_apply_options(
    cfg: *mut PpConfigHandle,
    monitor_id_utf8: *const c_char,
    mode: i32,
    custom: u32,
    width: i32,
    height: i32,
    hz: i32,
    desktop: u32,
    priority: i32,
    auto_close: u32,
    reduce_bg: u32,
    bg_fps: i32,
    err_buf: *mut c_char,
    err_cap: u32,
    err_len: *mut u32,
) -> PpStatus {
    guard(|| {
        if cfg.is_null() {
            return PP_ERR_NULL_PTR;
        }
        let mon_id = unsafe { read_cstr(monitor_id_utf8) };
        let c = &mut unsafe { &mut *cfg }.inner;
        match display::apply_options_to_config(
            c,
            mon_id,
            mode,
            custom != 0,
            width,
            height,
            hz,
            desktop != 0,
            priority,
            auto_close != 0,
            reduce_bg != 0,
            bg_fps,
        ) {
            Ok(()) => PP_OK,
            Err(e) => {
                let _ = unsafe { write_utf8_buf(&e, err_buf, err_cap, err_len) };
                PP_ERR_INVALID_ARG
            }
        }
    })
}

// === Display & Discovery ===

#[unsafe(no_mangle)]
pub unsafe extern "C" fn pp_display_recover(
    msg_buf: *mut c_char,
    msg_cap: u32,
    msg_len: *mut u32,
) -> PpStatus {
    guard(|| {
        let mut dm = display::DisplayManager::new(None);
        match dm.recover() {
            Some(msg) => unsafe { write_utf8_buf(&msg, msg_buf, msg_cap, msg_len) },
            None => unsafe { write_utf8_buf("", msg_buf, msg_cap, msg_len) },
        }
    })
}

// Only read the caller-initialized size fields. Other bytes may be uninitialized.
unsafe fn check_monitor_array(items: *const PpMonitorInfo, n: usize) -> PpStatus {
    if !(items as usize).is_multiple_of(std::mem::align_of::<PpMonitorInfo>()) {
        return PP_ERR_INVALID_ARG;
    }
    for i in 0..n {
        if unsafe { items.add(i).cast::<u32>().read() }
            != std::mem::size_of::<PpMonitorInfo>() as u32
        {
            return PP_ERR_STRUCT_SIZE;
        }
    }
    PP_OK
}

#[test]
fn monitor_later_size_error_preserves_first_entry() {
    let mut records: [PpMonitorInfo; 2] = unsafe { std::mem::zeroed() };
    records[0].primary = 77;
    let size = std::mem::size_of::<PpMonitorInfo>() as u32;
    for (a, b, want) in [
        (0, size, PP_ERR_STRUCT_SIZE),
        (size, size - 1, PP_ERR_STRUCT_SIZE),
        (size, size, PP_OK),
    ] {
        records[0].struct_size = a;
        records[1].struct_size = b;
        assert_eq!(unsafe { check_monitor_array(records.as_ptr(), 2) }, want);
        assert_eq!(records[0].primary, 77);
    }
}

#[unsafe(no_mangle)]
pub unsafe extern "C" fn pp_display_list_monitors(
    out_items: *mut PpMonitorInfo,
    max_items: u32,
    out_count: *mut u32,
) -> PpStatus {
    guard(|| {
        if out_count.is_null() {
            return PP_ERR_NULL_PTR;
        }
        let list = display::monitors();
        unsafe { *out_count = list.len() as u32 };
        if out_items.is_null() || max_items == 0 {
            return if list.is_empty() {
                PP_OK
            } else {
                PP_ERR_BUFFER_TOO_SMALL
            };
        }
        let expected_size = std::mem::size_of::<PpMonitorInfo>() as u32;
        let n = list.len().min(max_items as usize);
        let validation = unsafe { check_monitor_array(out_items, n) };
        if validation != PP_OK {
            return validation;
        }
        if n < list.len() {
            return PP_ERR_BUFFER_TOO_SMALL;
        }
        let slice = unsafe { std::slice::from_raw_parts_mut(out_items, n) };
        for (dst, src) in slice[..n].iter_mut().zip(list.iter()) {
            dst.struct_size = expected_size;
            dst.primary = u32::from(src.screen.primary);
            dst.bounds_x = src.screen.bounds.x;
            dst.bounds_y = src.screen.bounds.y;
            dst.bounds_w = src.screen.bounds.width;
            dst.bounds_h = src.screen.bounds.height;
            dst.work_x = src.screen.working_area.x;
            dst.work_y = src.screen.working_area.y;
            dst.work_w = src.screen.working_area.width;
            dst.work_h = src.screen.working_area.height;
            dst.current_width = src.current.width;
            dst.current_height = src.current.height;
            dst.current_hz = src.current.hz;
            dst.current_bits = src.current.bits;
            dst.current_flags = src.current.flags;
            write_fixed_utf8(&mut dst.id, &src.id);
            write_fixed_utf8(&mut dst.device_name, &src.screen.device_name);
            write_fixed_utf8(&mut dst.label, &src.label);
        }
        if list.len() > slice.len() {
            PP_ERR_BUFFER_TOO_SMALL
        } else {
            PP_OK
        }
    })
}

#[unsafe(no_mangle)]
pub unsafe extern "C" fn pp_display_launch_args(
    cfg: *const PpConfigHandle,
    out_buf: *mut c_char,
    cap: u32,
    out_len: *mut u32,
    err_buf: *mut c_char,
    err_cap: u32,
    err_len: *mut u32,
) -> PpStatus {
    guard(|| {
        if cfg.is_null() {
            return PP_ERR_NULL_PTR;
        }
        let config = unsafe { &*cfg };
        if config.multi.unlock {
            return unsafe { write_utf8_buf("", out_buf, cap, out_len) };
        }
        match display::launch_arguments(&config.inner) {
            Ok(args) => unsafe { write_utf8_buf(&args, out_buf, cap, out_len) },
            Err(e) => {
                let _ = unsafe { write_utf8_buf(&e, err_buf, err_cap, err_len) };
                PP_ERR_IO
            }
        }
    })
}

#[unsafe(no_mangle)]
pub unsafe extern "C" fn pp_validate_game_path(
    raw_utf8: *const c_char,
    out_buf: *mut c_char,
    cap: u32,
    out_len: *mut u32,
    err_buf: *mut c_char,
    err_cap: u32,
    err_len: *mut u32,
) -> PpStatus {
    guard(|| {
        let raw = unsafe { read_cstr(raw_utf8) }.unwrap_or("");
        match discovery::validate_game_executable_path(raw) {
            Ok(p) => unsafe { write_utf8_buf(&p, out_buf, cap, out_len) },
            Err(e) => {
                let _ = unsafe { write_utf8_buf(&e, err_buf, err_cap, err_len) };
                PP_ERR_INVALID_ARG
            }
        }
    })
}

#[unsafe(no_mangle)]
pub unsafe extern "C" fn pp_describe_engine(
    game_path_utf8: *const c_char,
    out_severity: *mut i32,
    out_buf: *mut c_char,
    cap: u32,
    out_len: *mut u32,
) -> PpStatus {
    guard(|| {
        let raw = unsafe { read_cstr(game_path_utf8) }.unwrap_or("");
        let (msg, sev) = describe_engine(raw);
        if !out_severity.is_null() {
            unsafe { *out_severity = sev };
        }
        unsafe { write_utf8_buf(&msg, out_buf, cap, out_len) }
    })
}

#[unsafe(no_mangle)]
pub unsafe extern "C" fn pp_discover_installation(
    out_buf: *mut c_char,
    cap: u32,
    out_len: *mut u32,
) -> PpStatus {
    guard(|| match discovery::find_installation() {
        Some(p) => unsafe { write_utf8_buf(&p, out_buf, cap, out_len) },
        None => {
            let _ = unsafe { write_utf8_buf("", out_buf, cap, out_len) };
            PP_ERR_NOT_FOUND
        }
    })
}

#[unsafe(no_mangle)]
pub unsafe extern "C" fn pp_discover_find_single(
    out_candidate: *mut PpGameCandidate,
    out_found: *mut u32,
    out_module_state: *mut u32,
    err_buf: *mut c_char,
    err_cap: u32,
    err_len: *mut u32,
) -> PpStatus {
    guard(|| {
        if out_candidate.is_null() || out_found.is_null() {
            return PP_ERR_NULL_PTR;
        }
        if !unsafe { valid_header(out_candidate) } {
            return PP_ERR_STRUCT_SIZE;
        }
        let cand = unsafe { &mut *out_candidate };
        unsafe { *out_found = 0 };
        if !out_module_state.is_null() {
            unsafe { *out_module_state = 0 };
        }
        match discovery::find_single() {
            Ok(Some(g)) => {
                cand.pid = g.pid;
                cand.parent_pid = g.parent_pid;
                cand.created_filetime = g.created;
                unsafe { *out_found = 1 };
                PP_OK
            }
            Ok(None) => PP_OK,
            Err((msg, mod_res)) => {
                if let Some(m) = mod_res
                    && !out_module_state.is_null()
                {
                    unsafe { *out_module_state = m.state as u32 };
                }
                let _ = unsafe { write_utf8_buf(&msg, err_buf, err_cap, err_len) };
                PP_ERR_FAILED
            }
        }
    })
}

#[unsafe(no_mangle)]
pub unsafe extern "C" fn pp_discover_inspect_module(
    candidate: *const PpGameCandidate,
    out_result: *mut PpModuleResult,
    msg_buf: *mut c_char,
    msg_cap: u32,
    msg_len: *mut u32,
) -> PpStatus {
    guard(|| {
        if candidate.is_null() || out_result.is_null() {
            return PP_ERR_NULL_PTR;
        }
        if !unsafe { valid_header(candidate) && valid_header(out_result) } {
            return PP_ERR_STRUCT_SIZE;
        }
        let c = unsafe { &*candidate };
        let r = unsafe { &mut *out_result };
        let gc = GameCandidate {
            pid: c.pid,
            parent_pid: c.parent_pid,
            created: c.created_filetime,
        };
        let res = discovery::inspect_module(&gc);
        r.state = res.state as u32;
        r.win32_error = res.error;
        r.module_size = res.size;
        r.base_address = res.base;
        let _ = unsafe { write_utf8_buf(&res.message(), msg_buf, msg_cap, msg_len) };
        PP_OK
    })
}

#[unsafe(no_mangle)]
pub unsafe extern "C" fn pp_session_try_step(
    text_utf8: *const c_char,
    delta: i32,
    out_target: *mut i32,
) -> PpStatus {
    guard(|| {
        if out_target.is_null() {
            return PP_ERR_NULL_PTR;
        }
        let text = unsafe { read_cstr(text_utf8) }.unwrap_or("");
        match try_step_fps(text, delta) {
            Some(t) => {
                unsafe { *out_target = t };
                PP_OK
            }
            None => PP_ERR_INVALID_ARG,
        }
    })
}

#[unsafe(no_mangle)]
pub unsafe extern "C" fn pp_session_parse_int(
    text_utf8: *const c_char,
    min_val: i32,
    max_val: i32,
    out_val: *mut i32,
) -> PpStatus {
    guard(|| {
        if out_val.is_null() {
            return PP_ERR_NULL_PTR;
        }
        let text = unsafe { read_cstr(text_utf8) }.unwrap_or("");
        match parse_strict_int(text, min_val, max_val) {
            Some(v) => {
                unsafe { *out_val = v };
                PP_OK
            }
            None => PP_ERR_INVALID_ARG,
        }
    })
}

// === FPS Unlocker Engine ===

#[unsafe(no_mangle)]
pub unsafe extern "C" fn pp_engine_create(
    callbacks: *const PpEngineCallbacks,
    out_engine: *mut *mut PpEngineHandle,
) -> PpStatus {
    guard(|| {
        if out_engine.is_null() {
            return PP_ERR_NULL_PTR;
        }
        unsafe { *out_engine = std::ptr::null_mut() };
        let ffi_sink: Option<Arc<FfiEngineSink>> = if callbacks.is_null() {
            None
        } else {
            if !unsafe { valid_header(callbacks) } {
                return PP_ERR_STRUCT_SIZE;
            }
            let cb = unsafe { &*callbacks };
            Some(Arc::new(FfiEngineSink {
                alive: RwLock::new(true),
                on_state_changed: cb.on_state_changed,
                on_status_reported: cb.on_status_reported,
                on_game_exited: cb.on_game_exited,
                user_data: cb.user_data as usize,
            }))
        };
        let dyn_sink = ffi_sink
            .as_ref()
            .map(|s| Arc::clone(s) as Arc<dyn EngineEventSink>);
        let eng = FpsUnlockerEngine::new(dyn_sink);
        unsafe {
            *out_engine = Box::into_raw(Box::new(PpEngineHandle {
                engine: eng,
                sink: ffi_sink,
            }))
        };
        PP_OK
    })
}

#[unsafe(no_mangle)]
pub unsafe extern "C" fn pp_engine_destroy(engine: *mut PpEngineHandle) {
    let _ = guard(|| {
        if !engine.is_null() {
            let boxed = unsafe { Box::from_raw(engine) };
            // First disarm and drain any in-flight callbacks before dropping the engine,
            // guaranteeing zero callbacks can ever invoke freed host pointers after destroy returns.
            if let Some(ref sink) = boxed.sink {
                sink.deactivate();
            }
            drop(boxed);
        }
        PP_OK
    });
}

#[unsafe(no_mangle)]
pub unsafe extern "C" fn pp_engine_set_target_fps(
    engine: *mut PpEngineHandle,
    fps: i32,
) -> PpStatus {
    guard(|| {
        if engine.is_null() {
            return PP_ERR_NULL_PTR;
        }
        unsafe { &*engine }.engine.set_target_fps(fps);
        PP_OK
    })
}

/// Additive ABI v2 helper: edition=1 selects Lite (embedded agent), 0 selects Standard (sibling
/// validated DLL). hud/multi flags are probe-only environment fields.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn pp_engine_set_runtime_context(
    engine: *mut PpEngineHandle,
    edition: u32,
    hud_enabled: u32,
    multi_enabled: u32,
) -> PpStatus {
    guard(|| {
        if engine.is_null() {
            return PP_ERR_NULL_PTR;
        }
        let (name, embedded) = if edition == 1 {
            ("Lite", true)
        } else {
            ("Standard", false)
        };
        unsafe { &*engine }.engine.set_runtime_context(
            name,
            embedded,
            hud_enabled != 0,
            multi_enabled != 0,
        );
        PP_OK
    })
}

#[unsafe(no_mangle)]
pub unsafe extern "C" fn pp_engine_get_snapshot(
    engine: *const PpEngineHandle,
    out_snap: *mut PpEngineSnapshot,
    display_buf: *mut c_char,
    display_cap: u32,
    display_len: *mut u32,
    game_key_buf: *mut c_char,
    key_cap: u32,
    key_len: *mut u32,
) -> PpStatus {
    guard(|| {
        if engine.is_null() || out_snap.is_null() {
            return PP_ERR_NULL_PTR;
        }
        if !unsafe { valid_header(out_snap) } {
            return PP_ERR_STRUCT_SIZE;
        }
        let s = unsafe { &mut *out_snap };
        let include_text = !display_buf.is_null()
            || !game_key_buf.is_null()
            || !display_len.is_null()
            || !key_len.is_null();
        let snap = unsafe { &*engine }.engine.snapshot_with_text(include_text);
        s.state = snap.state as u32;
        s.is_running = u32::from(snap.is_running);
        s.is_initialized = u32::from(snap.is_initialized);
        s.is_attached = u32::from(snap.is_attached);
        s.can_retry = u32::from(snap.can_retry);
        s.close_after_exit = u32::from(snap.close_after_exit);
        s.active_pid = snap.active_pid;
        s.active_fps_rva = snap.active_fps_rva;
        s.target_fps = snap.target_fps;
        s.effective_fps = snap.effective_fps;
        s.session_background_fps = snap.session_background_fps;
        s.visibility_state = snap.visibility_state as u32;
        s.reserved = 0;
        s.session_generation = snap.session_generation;
        let _ = unsafe {
            write_utf8_buf(
                snap.display_status.as_deref().unwrap_or(""),
                display_buf,
                display_cap,
                display_len,
            )
        };
        let _ = unsafe {
            write_utf8_buf(
                snap.active_game_key.as_deref().unwrap_or(""),
                game_key_buf,
                key_cap,
                key_len,
            )
        };
        PP_OK
    })
}

#[unsafe(no_mangle)]
pub unsafe extern "C" fn pp_engine_get_last_warnings(
    engine: *const PpEngineHandle,
    out_rec_gen: *mut u64,
    rec_buf: *mut c_char,
    rec_cap: u32,
    rec_len: *mut u32,
    out_pri_gen: *mut u64,
    pri_buf: *mut c_char,
    pri_cap: u32,
    pri_len: *mut u32,
) -> PpStatus {
    guard(|| {
        if engine.is_null() {
            return PP_ERR_NULL_PTR;
        }
        let (rg, rec, pg, pri) = unsafe { &*engine }.engine.last_warnings();
        if !out_rec_gen.is_null() {
            unsafe { *out_rec_gen = rg };
        }
        if !out_pri_gen.is_null() {
            unsafe { *out_pri_gen = pg };
        }
        let _ = unsafe { write_utf8_buf(rec.as_deref().unwrap_or(""), rec_buf, rec_cap, rec_len) };
        let _ = unsafe { write_utf8_buf(pri.as_deref().unwrap_or(""), pri_buf, pri_cap, pri_len) };
        PP_OK
    })
}

#[unsafe(no_mangle)]
pub unsafe extern "C" fn pp_engine_start_launch(
    engine: *mut PpEngineHandle,
    game_path_utf8: *const c_char,
    launch_args_utf8: *const c_char,
    approved_identity_utf8: *const c_char,
    request_cfg: *const PpConfigHandle,
    cancel_flag: *const u32,
    out_created: *mut u32,
    prompt_id_buf: *mut c_char,
    prompt_id_cap: u32,
    prompt_id_len: *mut u32,
    err_buf: *mut c_char,
    err_cap: u32,
    err_len: *mut u32,
) -> PpStatus {
    guard(|| {
        if engine.is_null() || game_path_utf8.is_null() {
            return PP_ERR_NULL_PTR;
        }
        if !out_created.is_null() {
            unsafe { *out_created = 0 };
        }
        let path = unsafe { read_cstr(game_path_utf8) }.unwrap_or("");
        let args = unsafe { read_cstr(launch_args_utf8) }.unwrap_or("");
        let approved = unsafe { read_cstr(approved_identity_utf8) }.filter(|s| !s.is_empty());
        let (opts, multi) = if request_cfg.is_null() {
            (None, MultiSettings::default())
        } else {
            let h = unsafe { &*request_cfg };
            (Some(h.inner.snapshot()), h.multi)
        };
        // Standard-only host preflight: missing/invalid/untrusted sibling agent is rejected
        // before any process is created. Lite never links this path.
        let _bound = if multi.unlock {
            let Some(f) = check_component(
                "PetitPlanetMultiAgent.dll",
                option_env!("PP_BOUND_MULTI"),
                None,
            ) else {
                let _ = unsafe {
                    write_utf8_buf(
                        "无法加载多开组件，请检查安装文件是否完整。",
                        err_buf,
                        err_cap,
                        err_len,
                    )
                };
                return PP_ERR_FAILED;
            };
            Some(f)
        } else {
            None
        };
        let hook = if multi.unlock {
            match MultiLaunchHook::new() {
                Ok(h) => Some(h),
                Err(message) => {
                    logger::log_error("MultiInstance", &message, 0);
                    let _ = unsafe {
                        write_utf8_buf(
                            "无法加载多开组件，请检查安装文件是否完整。",
                            err_buf,
                            err_cap,
                            err_len,
                        )
                    };
                    return PP_ERR_FAILED;
                }
            }
        } else {
            None
        };
        let eng = &unsafe { &*engine }.engine;
        let cancel_fn = || is_cancel_flag_set(cancel_flag);
        let hooks = hook.as_ref().map(|h| h as &dyn LaunchHooks);
        match eng.start_launch_attempt_with_hooks(path, args, approved, opts, &cancel_fn, hooks) {
            Ok(created) => {
                if !out_created.is_null() {
                    unsafe { *out_created = u32::from(created) };
                }
                PP_OK
            }
            Err(LaunchAttemptError::NeedsConfirmation {
                prompt_identity,
                message,
            }) => {
                let _ = unsafe {
                    write_utf8_buf(
                        &prompt_identity,
                        prompt_id_buf,
                        prompt_id_cap,
                        prompt_id_len,
                    )
                };
                let _ = unsafe { write_utf8_buf(&message, err_buf, err_cap, err_len) };
                PP_ERR_NEEDS_CONFIRM
            }
            Err(LaunchAttemptError::Failed { created, message }) => {
                // A launch failure does not prove termination. The batch owner
                // reports the independently observed close result for each handle.
                let message = if multi.unlock && created {
                    logger::log_error("MultiInstance", &message, 0);
                    if message.contains("超时") {
                        "多开初始化超时，请检查客户端状态后重试。"
                    } else {
                        "多开初始化失败，请检查权限和客户端状态后重试。"
                    }
                } else {
                    message.as_str()
                };
                if !out_created.is_null() {
                    unsafe { *out_created = u32::from(created) };
                }
                let _ = unsafe { write_utf8_buf(message, err_buf, err_cap, err_len) };
                PP_ERR_FAILED
            }
        }
    })
}

#[unsafe(no_mangle)]
pub unsafe extern "C" fn pp_engine_attach(
    engine: *mut PpEngineHandle,
    candidate: *const PpGameCandidate,
    selected_path_utf8: *const c_char,
    automatic: u32,
    approval_utf8: *const c_char,
    request_cfg: *const PpConfigHandle,
    cancel_flag: *const u32,
    prompt_id_buf: *mut c_char,
    prompt_id_cap: u32,
    prompt_id_len: *mut u32,
    err_buf: *mut c_char,
    err_cap: u32,
    err_len: *mut u32,
) -> PpStatus {
    guard(|| {
        if engine.is_null() || candidate.is_null() {
            return PP_ERR_NULL_PTR;
        }
        if !unsafe { valid_header(candidate) } {
            return PP_ERR_STRUCT_SIZE;
        }
        let c = unsafe { &*candidate };
        let gc = GameCandidate {
            pid: c.pid,
            parent_pid: c.parent_pid,
            created: c.created_filetime,
        };
        let path = unsafe { read_cstr(selected_path_utf8) }.unwrap_or("");
        let approval = unsafe { read_cstr(approval_utf8) }.filter(|s| !s.is_empty());
        let opts = if request_cfg.is_null() {
            None
        } else {
            Some(unsafe { &*request_cfg }.inner.snapshot())
        };
        let eng = &unsafe { &*engine }.engine;
        let cancel_fn = || is_cancel_flag_set(cancel_flag);
        match eng.attach(&gc, path, automatic != 0, approval, opts, &cancel_fn) {
            Ok(()) => PP_OK,
            Err(LaunchAttemptError::NeedsConfirmation {
                prompt_identity,
                message,
            }) => {
                let _ = unsafe {
                    write_utf8_buf(
                        &prompt_identity,
                        prompt_id_buf,
                        prompt_id_cap,
                        prompt_id_len,
                    )
                };
                let _ = unsafe { write_utf8_buf(&message, err_buf, err_cap, err_len) };
                PP_ERR_NEEDS_CONFIRM
            }
            Err(LaunchAttemptError::Failed { message, .. }) => {
                let _ = unsafe { write_utf8_buf(&message, err_buf, err_cap, err_len) };
                PP_ERR_FAILED
            }
        }
    })
}

#[unsafe(no_mangle)]
pub unsafe extern "C" fn pp_engine_retry_monitoring(
    engine: *mut PpEngineHandle,
    err_buf: *mut c_char,
    err_cap: u32,
    err_len: *mut u32,
) -> PpStatus {
    guard(|| {
        if engine.is_null() {
            return PP_ERR_NULL_PTR;
        }
        match unsafe { &*engine }.engine.retry_monitoring() {
            Ok(()) => PP_OK,
            Err(e) => {
                let _ = unsafe { write_utf8_buf(&e, err_buf, err_cap, err_len) };
                PP_ERR_FAILED
            }
        }
    })
}

#[unsafe(no_mangle)]
pub unsafe extern "C" fn pp_engine_check_tracked_exited(
    engine: *mut PpEngineHandle,
    out_exited: *mut u32,
) -> PpStatus {
    guard(|| {
        if engine.is_null() || out_exited.is_null() {
            return PP_ERR_NULL_PTR;
        }
        let exited = unsafe { &*engine }.engine.check_tracked_process_exited();
        unsafe { *out_exited = u32::from(exited) };
        PP_OK
    })
}

#[unsafe(no_mangle)]
pub unsafe extern "C" fn pp_engine_end_failed_generation(
    engine: *mut PpEngineHandle,
    generation: u64,
    out_ended: *mut u32,
    key_buf: *mut c_char,
    key_cap: u32,
    key_len: *mut u32,
) -> PpStatus {
    guard(|| {
        if engine.is_null() || out_ended.is_null() {
            return PP_ERR_NULL_PTR;
        }
        let result = unsafe { &*engine }
            .engine
            .end_failed_management_for_generation(generation);
        match result {
            Some(key) => {
                unsafe { *out_ended = 1 };
                let _ = unsafe {
                    write_utf8_buf(key.as_deref().unwrap_or(""), key_buf, key_cap, key_len)
                };
                PP_OK
            }
            None => {
                unsafe { *out_ended = 0 };
                let _ = unsafe { write_utf8_buf("", key_buf, key_cap, key_len) };
                PP_OK
            }
        }
    })
}

#[unsafe(no_mangle)]
pub unsafe extern "C" fn pp_engine_end_failed(
    engine: *mut PpEngineHandle,
    key_buf: *mut c_char,
    key_cap: u32,
    key_len: *mut u32,
) -> PpStatus {
    guard(|| {
        if engine.is_null() {
            return PP_ERR_NULL_PTR;
        }
        match unsafe { &*engine }.engine.end_failed_management() {
            Some(key_opt) => {
                let _ = unsafe {
                    write_utf8_buf(key_opt.as_deref().unwrap_or(""), key_buf, key_cap, key_len)
                };
                PP_OK
            }
            None => PP_ERR_INVALID_STATE,
        }
    })
}

#[unsafe(no_mangle)]
pub unsafe extern "C" fn pp_engine_stop_monitoring_generation(
    engine: *mut PpEngineHandle,
    generation: u64,
    out_matched: *mut u32,
    out_stopped: *mut u32,
    rec_buf: *mut c_char,
    rec_cap: u32,
    rec_len: *mut u32,
) -> PpStatus {
    guard(|| {
        if engine.is_null() || out_matched.is_null() || out_stopped.is_null() {
            return PP_ERR_NULL_PTR;
        }
        let (matched, stopped, rec) = unsafe { &*engine }
            .engine
            .stop_monitoring_generation(generation);
        unsafe {
            *out_matched = u32::from(matched);
            *out_stopped = u32::from(stopped);
        }
        let _ = unsafe { write_utf8_buf(rec.as_deref().unwrap_or(""), rec_buf, rec_cap, rec_len) };
        PP_OK
    })
}

#[unsafe(no_mangle)]
pub unsafe extern "C" fn pp_engine_stop_monitoring(
    engine: *mut PpEngineHandle,
    out_stopped: *mut u32,
    rec_buf: *mut c_char,
    rec_cap: u32,
    rec_len: *mut u32,
) -> PpStatus {
    guard(|| {
        if engine.is_null() || out_stopped.is_null() {
            return PP_ERR_NULL_PTR;
        }
        let (stopped, rec) = unsafe { &*engine }.engine.stop_monitoring();
        unsafe { *out_stopped = u32::from(stopped) };
        let _ = unsafe { write_utf8_buf(rec.as_deref().unwrap_or(""), rec_buf, rec_cap, rec_len) };
        PP_OK
    })
}

/// Legacy v2 bool output is true only on confirmed root exit.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn pp_engine_close_game(
    engine: *mut PpEngineHandle,
    out_closed: *mut u32,
) -> PpStatus {
    guard(|| {
        if engine.is_null() || out_closed.is_null() {
            return PP_ERR_NULL_PTR;
        }
        let eng = &unsafe { &*engine }.engine;
        let result = eng.close_game_checked(eng.snapshot().session_generation);
        unsafe { *out_closed = u32::from(result == pp_win32::engine::CloseResult::Confirmed) };
        PP_OK
    })
}

/// Pin the sibling file with read-only sharing. Digests are embedded at release build time.
fn check_component(
    name: &str,
    expected: Option<&str>,
    requested: Option<&str>,
) -> Option<std::fs::File> {
    use std::os::windows::fs::{MetadataExt, OpenOptionsExt};
    let exe = std::env::current_exe().ok()?;
    let path = exe.parent()?.join(name);
    let mut file = std::fs::OpenOptions::new()
        .read(true)
        .share_mode(1)
        .custom_flags(0x00200000)
        .open(&path)
        .ok()?;
    let meta = file.metadata().ok()?;
    if !meta.is_file()
        || meta.file_attributes() & 0x400 != 0
        || !(4096..=4194304).contains(&meta.len())
    {
        return None;
    }
    let id = pp_win32::launch_files::file_id(&file).ok()?;
    if let Some(s) = requested {
        let supplied = std::path::Path::new(s);
        if !supplied.is_absolute()
            || !supplied.file_name()?.to_str()?.eq_ignore_ascii_case(name)
            || supplied
                .components()
                .any(|c| matches!(c, std::path::Component::ParentDir))
            || supplied.parent()?.canonicalize().ok()? != path.parent()?.canonicalize().ok()?
        {
            return None;
        }
        let checked = std::fs::OpenOptions::new()
            .read(true)
            .share_mode(1)
            .custom_flags(0x00200000)
            .open(supplied)
            .ok()?;
        if checked.metadata().ok()?.file_attributes() & 0x400 != 0
            || pp_win32::launch_files::file_id(&checked).ok()? != id
        {
            return None;
        }
    }
    if pp_win32::crypto::sha256_open_file_hex_upper(&mut file).ok()? != expected? {
        return None;
    }
    Some(file)
}

/// Offline check for the two optional sibling components. Does not load them.
#[unsafe(no_mangle)]
pub extern "C" fn pp_component_verify(kind: u32) -> PpStatus {
    guard(|| {
        let ok = match kind {
            1 => check_component(
                "PetitPlanetMultiAgent.dll",
                option_env!("PP_BOUND_MULTI"),
                None,
            )
            .is_some(),
            2 => check_component("PetitPlanetHudAgent.dll", option_env!("PP_BOUND_HUD"), None)
                .is_some(),
            3 => pp_win32::fps_agent::prepare(false).is_ok(),
            _ => return PP_ERR_INVALID_ARG,
        };
        if ok { PP_OK } else { PP_ERR_FAILED }
    })
}

#[unsafe(no_mangle)]
pub unsafe extern "C" fn pp_engine_decline_force(
    engine: *mut PpEngineHandle,
    generation: u64,
) -> PpStatus {
    guard(|| {
        if engine.is_null() {
            return PP_ERR_NULL_PTR;
        }
        unsafe { &*engine }.engine.decline_force(generation);
        PP_OK
    })
}
#[unsafe(no_mangle)]
pub unsafe extern "C" fn pp_engine_restoration(
    engine: *mut PpEngineHandle,
    generation: u64,
    outcome: *mut u32,
) -> PpStatus {
    guard(|| {
        if engine.is_null() || outcome.is_null() {
            return PP_ERR_NULL_PTR;
        }
        unsafe {
            *outcome = (&*engine).engine.restoration(generation);
        }
        PP_OK
    })
}

/// Generation-bound close, additive to ABI v2. No descendant traversal.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn pp_engine_close_session(
    engine: *mut PpEngineHandle,
    generation: u64,
    out_result: *mut u32,
) -> PpStatus {
    guard(|| {
        if engine.is_null() || out_result.is_null() {
            return PP_ERR_NULL_PTR;
        }
        let result = unsafe { &*engine }.engine.close_game_checked(generation);
        unsafe { *out_result = result as u32 };
        PP_OK
    })
}

#[unsafe(no_mangle)]
pub unsafe extern "C" fn pp_engine_force_confirmed(
    engine: *mut PpEngineHandle,
    generation: u64,
    out_result: *mut u32,
) -> PpStatus {
    guard(|| {
        if engine.is_null() || out_result.is_null() {
            return PP_ERR_NULL_PTR;
        }
        unsafe { *out_result = (&*engine).engine.force_close_confirmed(generation) as u32 };
        PP_OK
    })
}

// === Main-Edition-Only HUD Settings & Session Manager ===

#[unsafe(no_mangle)]
pub unsafe extern "C" fn pp_hud_settings_load(
    path_utf8: *const c_char,
    out_settings: *mut *mut PpHudSettingsHandle,
    warn_buf: *mut c_char,
    warn_cap: u32,
    warn_len: *mut u32,
) -> PpStatus {
    guard(|| {
        if out_settings.is_null() || path_utf8.is_null() {
            return PP_ERR_NULL_PTR;
        }
        let Some(p) = (unsafe { read_cstr(path_utf8) }) else {
            return PP_ERR_INVALID_ARG;
        };
        let (store, warn) = HudSettingsStore::load(Path::new(p));
        let _ =
            unsafe { write_utf8_buf(warn.as_deref().unwrap_or(""), warn_buf, warn_cap, warn_len) };
        unsafe { *out_settings = Box::into_raw(Box::new(PpHudSettingsHandle(store))) };
        PP_OK
    })
}

#[unsafe(no_mangle)]
pub unsafe extern "C" fn pp_hud_settings_free(settings: *mut PpHudSettingsHandle) {
    let _ = guard(|| {
        if !settings.is_null() {
            unsafe { drop(Box::from_raw(settings)) };
        }
        PP_OK
    });
}

#[unsafe(no_mangle)]
pub unsafe extern "C" fn pp_hud_settings_get(
    settings: *const PpHudSettingsHandle,
    out_vk: *mut i32,
    out_mods: *mut i32,
    out_blocked: *mut u32,
) -> PpStatus {
    guard(|| {
        if settings.is_null() {
            return PP_ERR_NULL_PTR;
        }
        let s = &unsafe { &*settings }.0;
        if !out_vk.is_null() {
            unsafe { *out_vk = s.hotkey_vk };
        }
        if !out_mods.is_null() {
            unsafe { *out_mods = s.hotkey_mods };
        }
        if !out_blocked.is_null() {
            unsafe { *out_blocked = u32::from(s.save_blocked) };
        }
        PP_OK
    })
}

#[unsafe(no_mangle)]
pub unsafe extern "C" fn pp_hud_settings_save(
    settings: *mut PpHudSettingsHandle,
    vk: i32,
    mods: i32,
    err_key_buf: *mut c_char,
    err_key_cap: u32,
    err_key_len: *mut u32,
    err_detail_buf: *mut c_char,
    err_detail_cap: u32,
    err_detail_len: *mut u32,
    cleanup_key_buf: *mut c_char,
    cleanup_key_cap: u32,
    cleanup_key_len: *mut u32,
    cleanup_detail_buf: *mut c_char,
    cleanup_detail_cap: u32,
    cleanup_detail_len: *mut u32,
) -> PpStatus {
    guard(|| {
        if settings.is_null() {
            return PP_ERR_NULL_PTR;
        }
        let s = &mut unsafe { &mut *settings }.0;
        match s.save_hotkey(vk, mods) {
            Ok(()) => {
                let _ = unsafe {
                    write_utf8_buf(
                        s.last_cleanup_warning_key.as_deref().unwrap_or(""),
                        cleanup_key_buf,
                        cleanup_key_cap,
                        cleanup_key_len,
                    )
                };
                let _ = unsafe {
                    write_utf8_buf(
                        &s.last_cleanup_warning_detail,
                        cleanup_detail_buf,
                        cleanup_detail_cap,
                        cleanup_detail_len,
                    )
                };
                PP_OK
            }
            Err((k, d)) => {
                let _ = unsafe { write_utf8_buf(&k, err_key_buf, err_key_cap, err_key_len) };
                let _ =
                    unsafe { write_utf8_buf(&d, err_detail_buf, err_detail_cap, err_detail_len) };
                if s.save_blocked {
                    PP_ERR_CONFLICT
                } else {
                    PP_ERR_IO
                }
            }
        }
    })
}

#[unsafe(no_mangle)]
pub unsafe extern "C" fn pp_hud_validate_hotkey(
    vk: i32,
    mods: i32,
    hwnd: isize,
    err_buf: *mut c_char,
    err_cap: u32,
    err_len: *mut u32,
    warn_buf: *mut c_char,
    warn_cap: u32,
    warn_len: *mut u32,
) -> PpStatus {
    guard(|| {
        let global_ok = if hwnd != 0 && vk > 0 {
            Some(probe_global_hotkey_available(hwnd as HWND, vk, mods))
        } else {
            None
        };
        let (err, warn) = validate_hud_hotkey(vk, mods, global_ok);
        let _ = unsafe { write_utf8_buf(err.unwrap_or(""), err_buf, err_cap, err_len) };
        let _ = unsafe { write_utf8_buf(warn.unwrap_or(""), warn_buf, warn_cap, warn_len) };
        if err.is_some() {
            PP_ERR_INVALID_ARG
        } else {
            PP_OK
        }
    })
}

#[unsafe(no_mangle)]
pub unsafe extern "C" fn pp_hud_manager_create(
    pipe_prefix_utf8: *const c_char,
    out_mgr: *mut *mut PpHudManagerHandle,
) -> PpStatus {
    guard(|| {
        if out_mgr.is_null() {
            return PP_ERR_NULL_PTR;
        }
        let prefix = unsafe { read_cstr(pipe_prefix_utf8) };
        let mgr = HudSessionManager::new(prefix);
        unsafe { *out_mgr = Box::into_raw(Box::new(PpHudManagerHandle(mgr))) };
        PP_OK
    })
}

#[unsafe(no_mangle)]
pub unsafe extern "C" fn pp_hud_manager_destroy(mgr: *mut PpHudManagerHandle) {
    let _ = guard(|| {
        if !mgr.is_null() {
            unsafe { drop(Box::from_raw(mgr)) };
        }
        PP_OK
    });
}

#[unsafe(no_mangle)]
pub unsafe extern "C" fn pp_hud_manager_sync_session(
    mgr: *mut PpHudManagerHandle,
    game_key_utf8: *const c_char,
) {
    let _ = guard(|| {
        if !mgr.is_null() {
            let key = unsafe { read_cstr(game_key_utf8) }.filter(|s| !s.is_empty());
            unsafe { &*mgr }.0.sync_session_identity(key);
        }
        PP_OK
    });
}

#[unsafe(no_mangle)]
pub unsafe extern "C" fn pp_hud_manager_detach_local(mgr: *mut PpHudManagerHandle) {
    let _ = guard(|| {
        if !mgr.is_null() {
            unsafe { &*mgr }.0.detach_local();
        }
        PP_OK
    });
}

#[unsafe(no_mangle)]
pub unsafe extern "C" fn pp_hud_manager_get_state(
    mgr: *const PpHudManagerHandle,
    out_state: *mut PpHudState,
    err_buf: *mut c_char,
    err_cap: u32,
    err_len: *mut u32,
) -> PpStatus {
    guard(|| {
        if mgr.is_null() || out_state.is_null() {
            return PP_ERR_NULL_PTR;
        }
        if !unsafe { valid_header(out_state) } {
            return PP_ERR_STRUCT_SIZE;
        }
        let st = unsafe { &mut *out_state };
        let view = unsafe { &*mgr }.0.state_view();
        st.connection_state = view.connection_state as u32;
        st.active_pid = view.active_pid;
        st.active_created = view.active_created;
        if let Some(snap) = view.last_status {
            st.has_snapshot = 1;
            st.self_check_ok = u32::from(snap.self_check_ok);
            st.desired = snap.desired as u32;
            st.observed = snap.observed as u32;
            st.hud_targets = snap.hud_targets;
            st.valid_targets = snap.valid_targets;
            st.zero_alpha = snap.zero_alpha;
            st.hotkey_vk = snap.hotkey_vk;
            st.hotkey_mods = snap.hotkey_mods;
            st.rewrites = snap.rewrites;
        } else {
            st.has_snapshot = 0;
            st.self_check_ok = 0;
            st.desired = HudVisibility::Unknown as u32;
            st.observed = HudVisibility::Unknown as u32;
            st.hud_targets = 0;
            st.valid_targets = 0;
            st.zero_alpha = 0;
            st.hotkey_vk = 0;
            st.hotkey_mods = 0;
            st.rewrites = 0;
        }
        let _ = unsafe {
            write_utf8_buf(
                view.last_error_key.as_deref().unwrap_or(""),
                err_buf,
                err_cap,
                err_len,
            )
        };
        PP_OK
    })
}

#[unsafe(no_mangle)]
pub unsafe extern "C" fn pp_hud_manager_connect_or_sync(
    mgr: *mut PpHudManagerHandle,
    game_key_utf8: *const c_char,
    dll_path_utf8: *const c_char,
    hotkey_vk: i32,
    hotkey_mods: i32,
    allow_inject: u32,
    cancel_flag: *const u32,
) -> PpStatus {
    guard(|| {
        if mgr.is_null() {
            return PP_ERR_NULL_PTR;
        }
        let key = unsafe { read_cstr(game_key_utf8) }.unwrap_or("");
        let dll = unsafe { read_cstr(dll_path_utf8) }.unwrap_or("");
        let cancel_fn = || is_cancel_flag_set(cancel_flag);
        let _bound = if allow_inject != 0 {
            let Some(f) = check_component(
                "PetitPlanetHudAgent.dll",
                option_env!("PP_BOUND_HUD"),
                Some(dll),
            ) else {
                logger::log_error("HUD", "HUD integrity check failed", 0);
                return PP_ERR_FAILED;
            };
            Some(f)
        } else {
            None
        };
        let ok = unsafe { &*mgr }.0.connect_or_sync(
            key,
            dll,
            hotkey_vk,
            hotkey_mods,
            allow_inject != 0,
            &cancel_fn,
        );
        if ok { PP_OK } else { PP_ERR_FAILED }
    })
}

#[unsafe(no_mangle)]
pub unsafe extern "C" fn pp_hud_manager_refresh(
    mgr: *mut PpHudManagerHandle,
    cancel_flag: *const u32,
) -> PpStatus {
    guard(|| {
        if mgr.is_null() {
            return PP_ERR_NULL_PTR;
        }
        let cancel_fn = || is_cancel_flag_set(cancel_flag);
        if unsafe { &*mgr }.0.refresh_status(&cancel_fn) {
            PP_OK
        } else {
            PP_ERR_FAILED
        }
    })
}

#[unsafe(no_mangle)]
pub unsafe extern "C" fn pp_hud_manager_set_hidden(
    mgr: *mut PpHudManagerHandle,
    hide: u32,
    cancel_flag: *const u32,
) -> PpStatus {
    guard(|| {
        if mgr.is_null() {
            return PP_ERR_NULL_PTR;
        }
        let cancel_fn = || is_cancel_flag_set(cancel_flag);
        if unsafe { &*mgr }.0.set_hidden(hide != 0, &cancel_fn) {
            PP_OK
        } else {
            PP_ERR_FAILED
        }
    })
}

#[unsafe(no_mangle)]
pub unsafe extern "C" fn pp_hud_manager_toggle_safe(
    mgr: *mut PpHudManagerHandle,
    cancel_flag: *const u32,
) -> PpStatus {
    guard(|| {
        if mgr.is_null() {
            return PP_ERR_NULL_PTR;
        }
        let cancel_fn = || is_cancel_flag_set(cancel_flag);
        if unsafe { &*mgr }.0.toggle_safe(&cancel_fn) {
            PP_OK
        } else {
            PP_ERR_FAILED
        }
    })
}

#[unsafe(no_mangle)]
pub unsafe extern "C" fn pp_hud_manager_push_hotkey(
    mgr: *mut PpHudManagerHandle,
    vk: i32,
    mods: i32,
    cancel_flag: *const u32,
) -> PpStatus {
    guard(|| {
        if mgr.is_null() {
            return PP_ERR_NULL_PTR;
        }
        let cancel_fn = || is_cancel_flag_set(cancel_flag);
        if unsafe { &*mgr }.0.push_hotkey(vk, mods, &cancel_fn) {
            PP_OK
        } else {
            PP_ERR_FAILED
        }
    })
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn ffi_abi_version_null_guards_and_struct_sizes() {
        assert_eq!(pp_abi_version(), 2);
        assert_eq!(std::mem::size_of::<PpConfigFields>(), 40);
        let mut buf = [0i8; 16];
        let mut len = 0u32;
        assert_eq!(
            unsafe { pp_product_version(buf.as_mut_ptr(), 16, &mut len) },
            PP_OK
        );
        assert_eq!(len, PRODUCT_VERSION.len() as u32);
        // Buffer too small reports exact length and preserves valid UTF-8 boundary
        let mut small = [0i8; 2];
        assert_eq!(
            unsafe { pp_product_version(small.as_mut_ptr(), 2, &mut len) },
            PP_ERR_BUFFER_TOO_SMALL
        );
        assert_eq!(len, PRODUCT_VERSION.len() as u32);
        let mut uni_buf = [0i8; 5]; // 4 usable bytes; "中文测试" is 3+3+3+3=12 bytes -> must truncate cleanly to 3 bytes ("中")
        let mut uni_len = 0u32;
        assert_eq!(
            unsafe { write_utf8_buf("中文测试", uni_buf.as_mut_ptr(), 5, &mut uni_len) },
            PP_ERR_BUFFER_TOO_SMALL
        );
        assert_eq!(uni_len, 12);
        let cstr = unsafe { CStr::from_ptr(uni_buf.as_ptr()) };
        assert_eq!(cstr.to_str().unwrap(), "中");
        // Null pointers rejected safely
        assert_eq!(
            unsafe { pp_config_get_fields(std::ptr::null(), std::ptr::null_mut()) },
            PP_ERR_NULL_PTR
        );
        // Invalid struct_size rejected safely
        let mut eng: *mut PpEngineHandle = std::ptr::null_mut();
        let bad_cb = PpEngineCallbacks {
            struct_size: 4,
            reserved: 0,
            on_state_changed: None,
            on_status_reported: None,
            on_game_exited: None,
            user_data: std::ptr::null_mut(),
        };
        assert_eq!(
            unsafe { pp_engine_create(&bad_cb, &mut eng) },
            PP_ERR_STRUCT_SIZE
        );
        // Valid create, stop, double-safe destroy
        assert_eq!(
            unsafe { pp_engine_create(std::ptr::null(), &mut eng) },
            PP_OK
        );
        assert!(!eng.is_null());
        let mut snap = PpEngineSnapshot {
            struct_size: std::mem::size_of::<PpEngineSnapshot>() as u32,
            state: 0,
            is_running: 0,
            is_initialized: 0,
            is_attached: 0,
            can_retry: 0,
            close_after_exit: 0,
            active_pid: 0,
            active_fps_rva: 0,
            target_fps: 0,
            effective_fps: 0,
            session_background_fps: 0,
            visibility_state: 0,
            reserved: 0,
            session_generation: 0,
        };
        assert_eq!(
            unsafe {
                pp_engine_get_snapshot(
                    eng,
                    &mut snap,
                    std::ptr::null_mut(),
                    0,
                    std::ptr::null_mut(),
                    std::ptr::null_mut(),
                    0,
                    std::ptr::null_mut(),
                )
            },
            PP_OK
        );
        let mut header = 4u32;
        assert_eq!(
            unsafe {
                pp_engine_get_snapshot(
                    eng,
                    std::ptr::addr_of_mut!(header).cast(),
                    std::ptr::null_mut(),
                    0,
                    std::ptr::null_mut(),
                    std::ptr::null_mut(),
                    0,
                    std::ptr::null_mut(),
                )
            },
            PP_ERR_STRUCT_SIZE
        );
        assert_eq!(header, 4);
        assert_eq!(snap.target_fps, 120);
        unsafe {
            pp_engine_destroy(eng);
            pp_engine_destroy(std::ptr::null_mut());
        }
    }

    #[test]
    fn config_fields_reject_old_size_and_keep_standard_only_keys_in_opaque_extra() {
        let base = AppConfig {
            target_fps: 240,
            extra: "StandardLanguage=zh-Hans\r\nMainFpsPresets=abc;def\r\nFutureKey=Keep\r\n"
                .to_string(),
            ..AppConfig::default()
        };
        let handle = Box::into_raw(Box::new(PpConfigHandle::from_inner(base)));
        // A genuinely shorter allocation, never a reference to a v2 value.
        let mut old = Box::new([0xababababu32; 9]);
        assert_eq!(size_of_val(&*old), 36);
        assert_eq!(
            unsafe {
                pp_config_save(
                    handle,
                    old.as_mut_ptr().cast(),
                    std::ptr::null_mut(),
                    0,
                    std::ptr::null_mut(),
                )
            },
            PP_ERR_STRUCT_SIZE
        );
        let ptr = old.as_mut_ptr().cast::<PpConfigFields>();
        for size in [0, 4, 35, 36, 39, 41, u32::MAX] {
            old[0] = size;
            let before = *old;
            assert_eq!(
                unsafe { pp_config_get_fields(handle, ptr) },
                PP_ERR_STRUCT_SIZE
            );
            assert_eq!(*old, before);
            assert_eq!(
                unsafe { pp_config_set_fields(handle, ptr) },
                PP_ERR_STRUCT_SIZE
            );
            assert_eq!(unsafe { &*handle }.inner.target_fps, 240);
            assert!(!unsafe { &*handle }.multi.unlock);
        }
        unsafe {
            assert_eq!(
                pp_config_get_fields(handle, std::ptr::null_mut()),
                PP_ERR_NULL_PTR
            );
            assert_eq!(
                pp_config_set_fields(handle, std::ptr::null()),
                PP_ERR_NULL_PTR
            );
            assert_eq!(pp_config_get_fields(std::ptr::null(), ptr), PP_ERR_NULL_PTR);
            assert_eq!(
                pp_config_set_fields(std::ptr::null_mut(), ptr),
                PP_ERR_NULL_PTR
            );
        }
        let mut fields = PpConfigFields {
            struct_size: 40,
            ..unsafe { std::mem::zeroed() }
        };
        assert_eq!(size_of_val(&fields), 40);
        assert_eq!(unsafe { pp_config_get_fields(handle, &mut fields) }, PP_OK);
        assert_eq!(fields.target_fps, 240);
        assert_eq!(fields.multi_instance_count, 1);
        assert_eq!(fields.flags & PP_CFG_FLAG_UNLOCK_MULTI_INSTANCE, 0);
        fields.flags |= PP_CFG_FLAG_UNLOCK_MULTI_INSTANCE;
        fields.multi_instance_count = 3;
        assert_eq!(unsafe { pp_config_set_fields(handle, &fields) }, PP_OK);
        let inner = unsafe { &*handle };
        assert!(inner.multi.unlock);
        assert_eq!(inner.multi.count, 3);
        assert!(inner.inner.extra.contains("UnlockMultiInstance=True\r\n"));
        assert!(inner.inner.extra.contains("MultiInstanceCount=3\r\n"));
        assert!(inner.inner.extra.contains("MainFpsPresets=abc;def\r\n"));
        assert!(inner.inner.extra.contains("FutureKey=Keep\r\n"));

        // Clamp count edge values; snapshot keeps settings and opaque fields.
        fields.multi_instance_count = 99;
        assert_eq!(unsafe { pp_config_set_fields(handle, &fields) }, PP_OK);
        assert_eq!(unsafe { &*handle }.multi.count, 10);
        fields.multi_instance_count = -7;
        assert_eq!(unsafe { pp_config_set_fields(handle, &fields) }, PP_OK);
        assert_eq!(unsafe { &*handle }.multi.count, 1);
        let snap = unsafe { pp_config_snapshot(handle) };
        assert!(!snap.is_null());
        assert_eq!(unsafe { &*snap }.multi, unsafe { &*handle }.multi);
        assert!(unsafe { &*snap }.inner.extra.contains("FutureKey=Keep\r\n"));
        unsafe { pp_config_free(snap) };
        unsafe { pp_config_free(handle) };
    }
}

#[test]
fn v2_all_presets_roundtrip() {
    for i in 100..110 {
        let mut extra = String::from("Future=200\r\n");
        for n in 1..=1000 {
            let v = n.to_string();
            set_preset(&mut extra, i, &v);
            let (cfg, _, _) = AppConfig::parse_ini(&extra);
            assert_eq!(preset(&cfg.extra, i), v);
            assert_eq!(preset(&cfg.extra, 100 + (i - 99) % 10), "");
            set_preset(&mut extra, i, "");
            assert_eq!(extra, "Future=200\r\n");
        }
    }
}
