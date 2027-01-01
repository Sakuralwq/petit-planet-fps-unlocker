#![allow(non_snake_case)]
//! PetitPlanetHudAgent — decoupled HUD visibility module (Windows x64, Rust cdylib)
//!
//! Explicit opt-in only. Loaded exclusively by the Standard (WinUI 3) edition into a verified
//! PetitPlanet.exe session. Communicates over a per-session fail-closed restricted named pipe:
//!   \\.\pipe\PetitPlanetHudAgent.<pid>.<creationFileTime>
//!
//! Hardened v1.1.1 guarantees:
//!   - No files or logs written to disk; no personal paths or UIDs embedded.
//!   - No inline hooks; uses runtime IL2CPP reflection (CanvasRenderer.SetAlpha / GetAlpha).
//!   - Worker-owned state and a bounded request queue (no racy CRITICAL_SECTION init).
//!   - RAII GC handle lifecycle (`il2cpp_gchandle_new_weakref` / `il2cpp_gchandle_new` / `free`) with
//!     immediate dead-target pruning and optional `UnityEngine.Object.op_Implicit` liveness check.
//!   - Fail-closed SDDL named pipe ACL (`PIPE_REJECT_REMOTE_CLIENTS`; never falls back to NULL DACL).
//!   - Interruptible OVERLAPPED pipe I/O with bounded timeouts and `CancelIoEx`.
//!   - PE fingerprint + IL2CPP API table bounds verification of `GameAssembly.dll` & `UnityPlayer.dll`
//!     (without redundant ~395 MB in-game SHA-256 disk reads; executable Authenticode/SHA-256 trust is
//!     enforced externally by `pp-win32` prior to opt-in injection).
//!
//! KNOWN ARCHITECTURAL LIMITATION:
//!   Inherited from v1.0.4, UnityEngine native icalls (`FindObjectsByType`, `Transform`, `CanvasRenderer`)
//!   still execute from attached background threads (`il2cpp_thread_attach` registers with Boehm GC / IL2CPP
//!   VM only, NOT Unity's PlayerLoop main thread). Without live `PetitPlanet.exe` verification and without
//!   violating the zero-inline-hook / anti-cheat boundary, neither synthetic IL2CPP delegates nor Win32
//!   `UnityWndClass` WndProc subclassing can be verified safe offline. This module remains strictly
//!   opt-in (Standard edition only; never loaded by default or by Lite).

use std::ffi::c_void;
use std::panic::{AssertUnwindSafe, catch_unwind};
use std::ptr::{null, null_mut};
use std::sync::Arc;
use std::sync::Mutex;
use std::sync::atomic::{AtomicBool, AtomicI32, AtomicPtr, AtomicU32, Ordering};
use std::sync::mpsc::{self, SyncSender};
use std::time::{Duration, Instant};

use windows_sys::Win32::Foundation::{
    CloseHandle, ERROR_IO_PENDING, ERROR_PIPE_CONNECTED, FILETIME, GetLastError, HANDLE, HMODULE,
    INVALID_HANDLE_VALUE, LocalFree, WAIT_OBJECT_0,
};
use windows_sys::Win32::Security::Authorization::{
    ConvertSidToStringSidW, ConvertStringSecurityDescriptorToSecurityDescriptorW, SDDL_REVISION_1,
};
use windows_sys::Win32::Security::{
    GetTokenInformation, PSECURITY_DESCRIPTOR, SECURITY_ATTRIBUTES, TOKEN_QUERY, TOKEN_USER,
    TokenUser,
};
use windows_sys::Win32::Storage::FileSystem::{
    FILE_FLAG_FIRST_PIPE_INSTANCE, FILE_FLAG_OVERLAPPED, PIPE_ACCESS_DUPLEX, ReadFile, WriteFile,
};
use windows_sys::Win32::System::IO::{CancelIoEx, GetOverlappedResult, OVERLAPPED};
use windows_sys::Win32::System::LibraryLoader::{
    DisableThreadLibraryCalls, GetModuleHandleW, GetProcAddress,
};
use windows_sys::Win32::System::Memory::{
    MEM_COMMIT, MEMORY_BASIC_INFORMATION, PAGE_GUARD, PAGE_NOACCESS, VirtualQuery,
};
use windows_sys::Win32::System::Pipes::{
    ConnectNamedPipe, CreateNamedPipeW, PIPE_READMODE_BYTE, PIPE_REJECT_REMOTE_CLIENTS,
    PIPE_TYPE_BYTE, PIPE_WAIT,
};
use windows_sys::Win32::System::SystemInformation::GetTickCount64;
use windows_sys::Win32::System::Threading::{
    CreateEventW, CreateThread, GetCurrentProcess, GetCurrentProcessId, GetCurrentThreadId,
    GetProcessTimes, OpenProcessToken, ResetEvent, SetEvent, WaitForMultipleObjects,
};
use windows_sys::Win32::UI::Input::KeyboardAndMouse::{
    GetAsyncKeyState, VK_CONTROL, VK_F10, VK_LWIN, VK_MENU, VK_RWIN, VK_SHIFT,
};
use windows_sys::Win32::UI::WindowsAndMessaging::{
    FindWindowW, GetForegroundWindow, GetWindowThreadProcessId,
};

const DLL_PROCESS_ATTACH: u32 = 1;
const DLL_PROCESS_DETACH: u32 = 0;

// IL2CPP API table indices verified on PetitPlanet CN 1.0.0 (236 entries)
const API_GET_CORLIB: usize = 11;
const API_ARRAY_LENGTH: usize = 17;
const API_ASSEMBLY_GET_IMAGE: usize = 24;
const API_CLASS_FROM_NAME: usize = 33;
const API_CLASS_GET_METHOD_FROM_NAME: usize = 45;
const API_CLASS_GET_TYPE: usize = 61;
const API_DOMAIN_GET: usize = 71;
const API_DOMAIN_ASSEMBLY_OPEN: usize = 72;
const API_DOMAIN_GET_ASSEMBLIES: usize = 73;
const API_OBJECT_GET_CLASS: usize = 157;
const API_OBJECT_NEW: usize = 160;
const API_RUNTIME_INVOKE: usize = 170;
const API_STRING_LENGTH: usize = 176;
const API_STRING_CHARS: usize = 177;
const API_THREAD_ATTACH: usize = 185;
const API_TYPE_GET_OBJECT: usize = 198;

const API_TABLE_MIN: usize = 236;
const MAX_TARGETS: usize = 512;
const WATCHDOG_INTERVAL_MS: u64 = 120;
const WATCHDOG_REWRITE_LIMIT: i32 = 20;
const POLL_SLEEP_MS: u64 = 25;
const PIPE_BUF_SIZE: u32 = 4096;
const PIPE_IO_TIMEOUT_MS: u64 = 2000;
const PIPE_THREAD_STACK_BYTES: usize = 512 * 1024;
const STACK_SIZE_PARAM_IS_A_RESERVATION: u32 = 0x0001_0000;
const WAIT_INFINITE: u32 = 0xFFFF_FFFF;

// Verified PE fingerprints for PetitPlanet CN 1.0.0 (Unity 2022.3.43f1)
const VERIFIED_GA_STAMP: u32 = 0x6AF5_ED26;
const VERIFIED_GA_SIZE: u32 = 0x158A_3000;
const VERIFIED_UP_STAMP: u32 = 0x6AF4_45C6;
const VERIFIED_UP_SIZE: u32 = 0x020B_6000;

const HUD_ROOTS: &[&str] = &[
    "/MainPage(Clone)/EntrancePanel(Clone)",
    "/MainPage(Clone)/StrengthBarPanel(Clone)",
    "/MainPage(Clone)/Joystick_WheelPanel(Clone)",
    "/MainPage(Clone)/TrackingMainPanel(Clone)",
    "/MainPage(Clone)/ToolWheelPanel(Clone)",
    "/PlayerControllerScene(Clone)/KeyMouseInput(Clone)",
    "/TopLayer/UIDpage(Clone)",
    "/HUDInfoPage(Clone)",
];

#[derive(Clone, Copy, PartialEq, Eq, Debug)]
#[repr(u32)]
pub enum Phase {
    Initializing = 0,
    Ready = 1,
    Unsupported = 2,
    Error = 3,
}

impl Phase {
    fn as_str(self) -> &'static str {
        match self {
            Self::Initializing => "initializing",
            Self::Ready => "ready",
            Self::Unsupported => "unsupported",
            Self::Error => "error",
        }
    }
}

#[derive(Clone, Copy, PartialEq, Eq, Debug)]
enum Observed {
    Unknown = 0,
    Shown = 1,
    Hidden = 2,
    Partial = 3,
}

impl Observed {
    fn as_str(self) -> &'static str {
        match self {
            Self::Unknown => "unknown",
            Self::Shown => "shown",
            Self::Hidden => "hidden",
            Self::Partial => "partial",
        }
    }
}

#[derive(Clone, Copy, PartialEq, Eq, Debug)]
pub enum GcHandleMode {
    Weak,
    Strong,
    CheckedPtr,
}

impl GcHandleMode {
    pub fn as_str(self) -> &'static str {
        match self {
            Self::Weak => "weak",
            Self::Strong => "strong",
            Self::CheckedPtr => "checked_ptr",
        }
    }
}

struct OwnedKernelHandle(HANDLE);
// SAFETY: Win32 HANDLEs are safe to send/share across threads.
unsafe impl Send for OwnedKernelHandle {}
unsafe impl Sync for OwnedKernelHandle {}

impl OwnedKernelHandle {
    fn from_raw(h: HANDLE) -> Option<Self> {
        if h.is_null() || h == INVALID_HANDLE_VALUE {
            None
        } else {
            Some(Self(h))
        }
    }
    fn raw(&self) -> HANDLE {
        self.0
    }
}

impl Drop for OwnedKernelHandle {
    fn drop(&mut self) {
        if !self.0.is_null() && self.0 != INVALID_HANDLE_VALUE {
            unsafe {
                CloseHandle(self.0);
            }
            self.0 = null_mut();
        }
    }
}

struct OwnedSecurityDescriptor(PSECURITY_DESCRIPTOR);
// SAFETY: Win32 security descriptors allocated by `ConvertStringSecurityDescriptorToSecurityDescriptorW` are immutable once built.
unsafe impl Send for OwnedSecurityDescriptor {}
unsafe impl Sync for OwnedSecurityDescriptor {}

impl Drop for OwnedSecurityDescriptor {
    fn drop(&mut self) {
        if !self.0.is_null() {
            unsafe {
                LocalFree(self.0);
            }
            self.0 = null_mut();
        }
    }
}

/// Abstract IL2CPP runtime bridge so both production (`GameAssembly.dll`) and automated mock hosts
/// share the exact same HUD visibility, GC handle lifecycle, watchdog, and pipe protocol code.
pub trait Il2CppRuntime: Send + Sync {
    fn attach_thread(&self) -> bool;
    fn detach_thread(&self) {}
    fn gc_handle_mode(&self) -> GcHandleMode;
    fn retain_target(&self, obj: usize) -> Option<u32>;
    fn resolve_target(&self, handle: u32, raw_ptr: usize) -> Option<usize>;
    fn release_target(&self, handle: u32);
    fn is_valid_canvas_renderer(&self, obj: usize) -> bool;
    fn find_all_canvas_renderers(&self) -> Vec<usize>;
    fn get_transform_path(&self, comp: usize) -> Option<String>;
    fn get_alpha(&self, comp: usize) -> Option<f32>;
    fn set_alpha(&self, comp: usize, alpha: f32);
}

struct TrackedTarget {
    gc_handle: Option<u32>,
    raw_ptr: usize,
    orig_alpha: f32,
}

/// Lock-free mirror of hot worker-loop control fields plus an auto-reset wake event so the
/// in-game worker thread avoids Mutex contention on idle polls and sleeps `INFINITE` (0 wakeups/s)
/// whenever hotkey is disabled and watchdog is inactive.
pub(crate) struct WorkerWakeState {
    hotkey_vk: AtomicI32,
    hotkey_mods: AtomicI32,
    hotkey_gen: AtomicU32,
    wd_active: AtomicBool,
    wake_event: OwnedKernelHandle,
}

impl WorkerWakeState {
    fn new(hotkey_vk: i32, hotkey_mods: i32) -> Option<Self> {
        let evt =
            unsafe { OwnedKernelHandle::from_raw(CreateEventW(null_mut(), 0, 0, null_mut())) }?;
        Some(Self {
            hotkey_vk: AtomicI32::new(hotkey_vk),
            hotkey_mods: AtomicI32::new(hotkey_mods),
            hotkey_gen: AtomicU32::new(0),
            wd_active: AtomicBool::new(false),
            wake_event: evt,
        })
    }

    fn publish(&self, hotkey_vk: i32, hotkey_mods: i32, wd_active: bool, bump_hotkey_gen: bool) {
        self.hotkey_vk.store(hotkey_vk, Ordering::Release);
        self.hotkey_mods.store(hotkey_mods, Ordering::Release);
        self.wd_active.store(wd_active, Ordering::Release);
        if bump_hotkey_gen {
            self.hotkey_gen.fetch_add(1, Ordering::AcqRel);
        }
        if wd_active || hotkey_vk > 0 || bump_hotkey_gen {
            unsafe {
                SetEvent(self.wake_event.raw());
            }
        }
    }
}

pub struct HudCore {
    pub session_pid: u32,
    pub session_created: u64,
    pub phase: Phase,
    pub self_check_ok: bool,
    pub client_stamp: u32,
    pub client_image_size: u32,
    pub error: String,
    pub last_cmd: String,
    pub hotkey_vk: i32,
    pub hotkey_mods: i32,
    pub prev_hotkey_down: bool,
    hidden: bool,
    observed: Observed,
    zero_alpha: i32,
    valid_count: i32,
    rewrites: u64,
    consec_rewrites: i32,
    watchdog_tripped: bool,
    stopped: bool,
    owner_thread: u32,
    last_thread: u32,
    invalidated: u64,
    cleanup_count: u32,
    targets: Vec<TrackedTarget>,
    runtime: Option<Arc<dyn Il2CppRuntime>>,
    wake: Option<Arc<WorkerWakeState>>,
}

impl HudCore {
    pub fn new(session_pid: u32, session_created: u64) -> Self {
        Self {
            session_pid,
            session_created,
            phase: Phase::Initializing,
            self_check_ok: false,
            client_stamp: 0,
            client_image_size: 0,
            error: "initializing".to_string(),
            last_cmd: "init".to_string(),
            hotkey_vk: VK_F10 as i32,
            hotkey_mods: 0,
            prev_hotkey_down: false,
            hidden: false,
            observed: Observed::Unknown,
            zero_alpha: 0,
            valid_count: 0,
            rewrites: 0,
            consec_rewrites: 0,
            watchdog_tripped: false,
            stopped: false,
            owner_thread: 0,
            last_thread: 0,
            invalidated: 0,
            cleanup_count: 0,
            targets: Vec::new(),
            runtime: None,
            wake: None,
        }
    }

    pub(crate) fn set_wake_state(&mut self, wake: Arc<WorkerWakeState>) {
        let wd = self.is_watchdog_active();
        wake.publish(self.hotkey_vk, self.hotkey_mods, wd, false);
        self.wake = Some(wake);
    }

    #[inline]
    fn is_watchdog_active(&self) -> bool {
        self.self_check_ok && self.hidden && !self.watchdog_tripped
    }

    #[inline]
    fn publish_wake(&self, bump_hotkey_gen: bool) {
        if let Some(ref w) = self.wake {
            w.publish(
                self.hotkey_vk,
                self.hotkey_mods,
                self.is_watchdog_active(),
                bump_hotkey_gen,
            );
        }
    }

    pub fn detach_current_thread(&self) {
        if let Some(ref rt) = self.runtime {
            rt.detach_thread();
        }
    }

    fn release_all_targets(&mut self) {
        if let Some(ref rt) = self.runtime {
            for t in self.targets.drain(..) {
                if let Some(h) = t.gc_handle {
                    rt.release_target(h);
                }
            }
        } else {
            self.targets.clear();
        }
    }

    fn finish(&mut self) {
        if self.stopped {
            return;
        }
        self.stopped = true;
        self.self_check_ok = false;
        self.hotkey_vk = 0;
        self.release_all_targets();
        self.detach_current_thread();
        self.runtime = None;
        self.cleanup_count += 1;
        self.valid_count = 0;
        self.observed = Observed::Unknown;
        self.phase = Phase::Error;
        if self.error.is_empty() {
            self.error = "stopped".into();
        }
        self.publish_wake(true);
    }

    pub fn install_runtime(&mut self, rt: Arc<dyn Il2CppRuntime>) {
        if self.stopped {
            return;
        }
        self.owner_thread = unsafe { GetCurrentThreadId() };
        self.last_thread = self.owner_thread;
        self.watchdog_tripped = false;
        self.hidden = false;
        self.release_all_targets();
        self.runtime = Some(rt);
        self.self_check_ok = true;
        self.phase = Phase::Ready;
        self.error.clear();
        self.rescan_crs();
        self.last_cmd = "ready".to_string();
        self.publish_wake(false);
    }

    pub fn mark_unsupported(&mut self, err: &str) {
        self.release_all_targets();
        self.runtime = None;
        self.self_check_ok = false;
        self.phase = Phase::Unsupported;
        self.error = err.to_string();
        self.publish_wake(false);
    }

    pub fn mark_error(&mut self, err: &str) {
        self.release_all_targets();
        self.runtime = None;
        self.self_check_ok = false;
        self.phase = Phase::Error;
        self.error = err.to_string();
        self.publish_wake(false);
    }

    fn resolve_live_ptr(rt: &dyn Il2CppRuntime, t: &TrackedTarget) -> Option<usize> {
        let ptr = match t.gc_handle {
            Some(h) => rt.resolve_target(h, t.raw_ptr)?,
            None if rt.gc_handle_mode() == GcHandleMode::CheckedPtr => t.raw_ptr,
            None => return None,
        };
        if ptr != 0 && rt.is_valid_canvas_renderer(ptr) {
            Some(ptr)
        } else {
            None
        }
    }

    pub fn refresh_observed(&mut self) {
        let Some(ref rt) = self.runtime else {
            self.valid_count = 0;
            self.zero_alpha = 0;
            self.observed = Observed::Unknown;
            return;
        };
        if !self.self_check_ok {
            self.valid_count = 0;
            self.zero_alpha = 0;
            self.observed = Observed::Unknown;
            return;
        }
        let mut valid = 0;
        let mut zero = 0;
        let mut vis_valid = 0;
        let mut vis_zero = 0;
        // Prune collected or destroyed Unity targets in place (zero heap reallocation) so GC
        // handles do not accumulate across scene transitions.
        self.targets.retain(|t| {
            let Some(ptr) = Self::resolve_live_ptr(rt.as_ref(), t) else {
                self.invalidated += 1;
                if let Some(h) = t.gc_handle {
                    rt.release_target(h);
                }
                return false;
            };
            if let Some(a) = rt.get_alpha(ptr) {
                valid += 1;
                if a < 0.01 {
                    zero += 1;
                }
                if t.orig_alpha >= 0.01 {
                    vis_valid += 1;
                    if a < 0.01 {
                        vis_zero += 1;
                    }
                }
            }
            true
        });
        self.valid_count = valid;
        self.zero_alpha = zero;
        if valid == 0 {
            self.observed = Observed::Unknown;
        } else {
            let chk_valid = if vis_valid > 0 { vis_valid } else { valid };
            let chk_zero = if vis_valid > 0 { vis_zero } else { zero };
            self.observed = if chk_zero == chk_valid {
                Observed::Hidden
            } else if chk_zero == 0 {
                Observed::Shown
            } else {
                Observed::Partial
            };
        }
    }

    pub fn rescan_crs(&mut self) {
        let Some(rt) = self.runtime.clone() else {
            self.targets.clear();
            return;
        };
        let prev: Vec<(usize, f32)> = self
            .targets
            .iter()
            .filter_map(|t| Self::resolve_live_ptr(rt.as_ref(), t).map(|p| (p, t.orig_alpha)))
            .collect();
        self.release_all_targets();
        if !self.self_check_ok {
            return;
        }
        let found = rt.find_all_canvas_renderers();
        for c in found.into_iter().take(5000) {
            if self.targets.len() >= MAX_TARGETS {
                break;
            }
            if !rt.is_valid_canvas_renderer(c) {
                continue;
            }
            let Some(path) = rt.get_transform_path(c) else {
                continue;
            };
            if !is_hud_path(&path) {
                continue;
            }
            let orig = if self.hidden {
                prev.iter()
                    .find(|(p, _)| *p == c)
                    .map(|(_, a)| *a)
                    .unwrap_or_else(|| rt.get_alpha(c).unwrap_or(1.0))
            } else {
                rt.get_alpha(c).unwrap_or(1.0)
            };
            let gc_handle = rt.retain_target(c);
            if gc_handle.is_none() && rt.gc_handle_mode() != GcHandleMode::CheckedPtr {
                continue;
            }
            self.targets.push(TrackedTarget {
                gc_handle,
                raw_ptr: c,
                orig_alpha: orig,
            });
        }
        self.refresh_observed();
    }

    pub fn do_hide(&mut self, src: &str) {
        self.last_cmd = src.to_string();
        if !self.self_check_ok || self.runtime.is_none() {
            self.observed = Observed::Unknown;
            return;
        }
        if !self.hidden || self.valid_count == 0 {
            self.rescan_crs();
        }
        if self.targets.is_empty() || self.valid_count == 0 {
            self.observed = Observed::Unknown;
            self.error = "no_targets".to_string();
            return;
        }
        self.consec_rewrites = 0;
        self.watchdog_tripped = false;
        self.error.clear();
        if let Some(ref rt) = self.runtime {
            for t in &self.targets {
                if t.orig_alpha < 0.01 {
                    continue;
                }
                if let Some(ptr) = Self::resolve_live_ptr(rt.as_ref(), t) {
                    rt.set_alpha(ptr, 0.0);
                }
            }
        }
        self.hidden = true;
        self.refresh_observed();
        self.publish_wake(false);
    }

    pub fn do_show(&mut self, src: &str) {
        self.last_cmd = src.to_string();
        if !self.self_check_ok || self.runtime.is_none() {
            self.observed = Observed::Unknown;
            return;
        }
        self.consec_rewrites = 0;
        self.watchdog_tripped = false;
        self.error.clear();
        if !self.hidden {
            self.refresh_observed();
            self.publish_wake(false);
            return;
        }
        if let Some(ref rt) = self.runtime {
            for t in &self.targets {
                if let Some(ptr) = Self::resolve_live_ptr(rt.as_ref(), t) {
                    rt.set_alpha(ptr, t.orig_alpha);
                }
            }
        }
        self.hidden = false;
        self.refresh_observed();
        self.publish_wake(false);
    }

    pub fn do_toggle_hotkey(&mut self) {
        self.last_thread = unsafe { GetCurrentThreadId() };
        if !self.self_check_ok {
            return;
        }
        if !self.hidden {
            self.rescan_crs();
            if self.observed == Observed::Unknown {
                self.last_cmd = "hotkey:skip_unknown".to_string();
                return;
            }
            self.do_hide("hotkey");
        } else {
            self.do_show("hotkey");
        }
    }

    pub fn run_watchdog_step(&mut self) {
        self.last_thread = unsafe { GetCurrentThreadId() };
        if !self.self_check_ok || !self.hidden || self.watchdog_tripped {
            return;
        }
        let Some(ref rt) = self.runtime else {
            return;
        };
        let mut rewritten = 0;
        let mut valid = 0;
        let mut rewrites_added = 0u64;
        self.targets.retain(|t| {
            let Some(ptr) = Self::resolve_live_ptr(rt.as_ref(), t) else {
                self.invalidated += 1;
                if let Some(h) = t.gc_handle {
                    rt.release_target(h);
                }
                return false;
            };
            valid += 1;
            if t.orig_alpha >= 0.01
                && let Some(a) = rt.get_alpha(ptr)
                && a > 0.01
            {
                rt.set_alpha(ptr, 0.0);
                rewritten += 1;
                rewrites_added += 1;
            }
            true
        });
        self.rewrites += rewrites_added;
        if valid == 0 {
            self.valid_count = 0;
            self.zero_alpha = 0;
            self.watchdog_tripped = true;
            self.publish_wake(false);
            self.observed = Observed::Unknown;
        } else if rewritten > 0 {
            self.consec_rewrites += 1;
            if self.consec_rewrites >= WATCHDOG_REWRITE_LIMIT {
                self.watchdog_tripped = true;
                self.error = "rewrite_limit".to_string();
                self.publish_wake(false);
            }
            self.refresh_observed();
        } else {
            self.consec_rewrites = 0;
        }
    }

    pub fn handle_command(&mut self, raw: &str) -> String {
        if self.stopped || !self.self_check_ok {
            return self.format_status();
        }
        self.last_thread = unsafe { GetCurrentThreadId() };
        if !self.runtime.as_ref().is_some_and(|rt| rt.attach_thread()) {
            self.error = "thread_attach_failed".into();
            return self.format_status();
        }
        let line = raw.lines().next().unwrap_or("").trim_ascii();
        if line == "STATUS" {
            self.refresh_observed();
        } else if line == "RESCAN" {
            self.rescan_crs();
            self.last_cmd = "rescan".to_string();
        } else if line == "HIDE" {
            self.do_hide("pipe:hide");
        } else if line == "SHOW" {
            self.do_show("pipe:show");
        } else if let Some(rest) = line.strip_prefix("HOTKEY ") {
            let mut parts = rest.split_ascii_whitespace();
            if let (Some(p0), Some(p1), None) = (parts.next(), parts.next(), parts.next())
                && let (Ok(vk), Ok(mods)) = (p0.parse::<i32>(), p1.parse::<i32>())
                && (0..=0xFE).contains(&vk)
                && (0..=7).contains(&mods)
                && !(vk == 0 && mods != 0)
            {
                self.hotkey_vk = vk;
                self.hotkey_mods = mods;
                self.prev_hotkey_down = false;
                self.error.clear();
                self.last_cmd = "hotkey_cfg".to_string();
                self.publish_wake(true);
            } else {
                self.error = "bad_hotkey".to_string();
            }
        } else {
            self.error = "unknown_cmd".to_string();
        }
        self.format_status()
    }

    pub fn format_status(&self) -> String {
        let gc_mode = self
            .runtime
            .as_ref()
            .map(|r| r.gc_handle_mode().as_str())
            .unwrap_or("none");
        let tick = unsafe { GetTickCount64() };
        format!(
            "agent=PetitPlanetHudAgent-{}\n\
             session_pid={}\n\
             session_created={}\n\
             phase={}\n\
             selfCheck={}\n\
             clientStamp=0x{:08X}\n\
             clientImageSize=0x{:X}\n\
             gcHandleMode={}\n\
             desired={}\n\
             observed={}\n\
             hudTargets={}\n\
             validTargets={}\n\
             zeroAlpha={}\n\
             rewrites={}\n\
             hotkeyVk={}\n\
             hotkeyMods={}\n\
             lastCmd={}\n\
             error={}\n\
             initTid={}\nlastTid={}\ninvalidated={}\ncleanupCount={}\nupdatedTickMs={}\n\
             END\n",
            env!("CARGO_PKG_VERSION"),
            self.session_pid,
            self.session_created,
            self.phase.as_str(),
            if self.self_check_ok { "ok" } else { "failed" },
            self.client_stamp,
            self.client_image_size,
            gc_mode,
            if self.hidden { "hidden" } else { "shown" },
            self.observed.as_str(),
            self.targets.len(),
            self.valid_count,
            self.zero_alpha,
            self.rewrites,
            self.hotkey_vk,
            self.hotkey_mods,
            self.last_cmd,
            self.error,
            self.owner_thread,
            self.last_thread,
            self.invalidated,
            self.cleanup_count,
            tick
        )
    }
}

impl Drop for HudCore {
    fn drop(&mut self) {
        self.release_all_targets();
    }
}

fn complete_request(bytes: &[u8]) -> Option<&str> {
    let cmd = std::str::from_utf8(bytes).ok()?.strip_suffix('\n')?;
    let cmd = cmd.strip_suffix('\r').unwrap_or(cmd);
    (!cmd.is_empty() && !cmd.contains(['\0', '\n', '\r'])).then_some(cmd)
}

#[test]
fn command_and_root_boundaries() {
    assert!(is_hud_path("/Scene/HUDInfoPage(Clone)/Child"));
    assert!(!is_hud_path("/Scene/HUDInfoPage(Clone)Extra/Child"));
    for bad in [&b"HIDE"[..], b"HIDE\nSHOW\n", b"HIDE\0\n", b"HIDE\xff\n"] {
        assert!(complete_request(bad).is_none());
    }
    assert_eq!(complete_request(b"STATUS\r\n"), Some("STATUS"));
}

fn is_hud_path(path: &str) -> bool {
    HUD_ROOTS.iter().any(|root| {
        path.match_indices(root).any(|(at, _)| {
            let suffix = &path[at + root.len()..];
            suffix.is_empty() || suffix.starts_with('/')
        })
    })
}

fn to_wide_null(s: &str) -> Vec<u16> {
    let mut v: Vec<u16> = s.encode_utf16().collect();
    v.push(0);
    v
}

/// Builds a fail-closed SDDL security descriptor allowing ONLY LocalSystem, Administrators, and current user SID.
/// Returns `None` on ANY failure — callers MUST refuse to create the named pipe.
pub(crate) fn build_fail_closed_pipe_sd() -> Option<OwnedSecurityDescriptor> {
    let mut token_raw: HANDLE = null_mut();
    // SAFETY: Queries current process token for user SID.
    if unsafe { OpenProcessToken(GetCurrentProcess(), TOKEN_QUERY, &mut token_raw) } == 0 {
        return None;
    }
    let token = OwnedKernelHandle::from_raw(token_raw)?;

    let mut len: u32 = 0;
    unsafe {
        GetTokenInformation(token.raw(), TokenUser, null_mut(), 0, &mut len);
    }
    if len == 0 || len > 65536 {
        return None;
    }
    let mut buf = vec![0u8; len as usize];
    if unsafe {
        GetTokenInformation(
            token.raw(),
            TokenUser,
            buf.as_mut_ptr().cast(),
            len,
            &mut len,
        )
    } == 0
    {
        return None;
    }
    if (len as usize) < std::mem::size_of::<TOKEN_USER>() {
        return None;
    }
    // SAFETY: `buf` contains `TOKEN_USER` filled by `GetTokenInformation`.
    let tu = unsafe { &*(buf.as_ptr().cast::<TOKEN_USER>()) };
    let mut sid_ptr: *mut u16 = null_mut();
    if unsafe { ConvertSidToStringSidW(tu.User.Sid, &mut sid_ptr) } == 0 || sid_ptr.is_null() {
        return None;
    }
    let sid_str = {
        let mut n = 0usize;
        while unsafe { *sid_ptr.add(n) } != 0 {
            n += 1;
        }
        let s = String::from_utf16_lossy(unsafe { std::slice::from_raw_parts(sid_ptr, n) });
        unsafe { LocalFree(sid_ptr.cast()) };
        s
    };

    let sddl = format!("D:P(A;;GA;;;SY)(A;;GA;;;BA)(A;;GA;;;{sid_str})");
    let sddl_w = to_wide_null(&sddl);
    let mut sd: PSECURITY_DESCRIPTOR = null_mut();
    // SAFETY: Converts restricted SDDL string into kernel security descriptor.
    if unsafe {
        ConvertStringSecurityDescriptorToSecurityDescriptorW(
            sddl_w.as_ptr(),
            SDDL_REVISION_1,
            &mut sd,
            null_mut(),
        )
    } == 0
        || sd.is_null()
    {
        return None;
    }
    Some(OwnedSecurityDescriptor(sd))
}

fn readable_region_end(ptr: *const c_void, n: usize) -> Option<usize> {
    if ptr.is_null() || n == 0 {
        return None;
    }
    let mut mbi: MEMORY_BASIC_INFORMATION = unsafe { std::mem::zeroed() };
    if unsafe {
        VirtualQuery(
            ptr,
            &mut mbi,
            std::mem::size_of::<MEMORY_BASIC_INFORMATION>(),
        )
    } == 0
    {
        return None;
    }
    if mbi.State != MEM_COMMIT || (mbi.Protect & (PAGE_NOACCESS | PAGE_GUARD)) != 0 {
        return None;
    }
    let start = ptr as usize;
    let end = start.checked_add(n)?;
    let reg_end = (mbi.BaseAddress as usize).saturating_add(mbi.RegionSize);
    (reg_end >= end).then_some(reg_end)
}

fn is_readable(ptr: *const c_void, n: usize) -> bool {
    readable_region_end(ptr, n).is_some()
}

fn read_pe_fingerprint(hmod: HMODULE) -> Option<(u32, u32)> {
    let base = hmod as *const u8;
    if base.is_null() || !is_readable(base.cast(), 64) {
        return None;
    }
    // SAFETY: Verified readable via `VirtualQuery`.
    let dos = unsafe { std::slice::from_raw_parts(base, 64) };
    if dos[0] != b'M' || dos[1] != b'Z' {
        return None;
    }
    let lfanew = i32::from_le_bytes([dos[0x3C], dos[0x3D], dos[0x3E], dos[0x3F]]);
    if lfanew <= 0 || lfanew > 0x1000 {
        return None;
    }
    let nt_ptr = unsafe { base.add(lfanew as usize) };
    if !is_readable(nt_ptr.cast(), 264) {
        return None;
    }
    let nt = unsafe { std::slice::from_raw_parts(nt_ptr, 264) };
    if &nt[0..4] != b"PE\0\0" {
        return None;
    }
    let machine = u16::from_le_bytes([nt[4], nt[5]]);
    let magic = u16::from_le_bytes([nt[24], nt[25]]);
    if machine != 0x8664 || magic != 0x020B {
        return None;
    }
    let stamp = u32::from_le_bytes([nt[8], nt[9], nt[10], nt[11]]);
    let size_of_image = u32::from_le_bytes([nt[24 + 56], nt[24 + 57], nt[24 + 58], nt[24 + 59]]);
    Some((stamp, size_of_image))
}

/// Live IL2CPP runtime wrapper over verified `GameAssembly.dll`.
/// Stores only the 8 post-init IL2CPP API pointers actually used at runtime (64 B inline instead
/// of retaining a 300-entry 2.4 KB heap `Vec<usize>`).
struct LiveIl2CppRuntime {
    ga_base: usize,
    ga_size: usize,
    api_array_length: usize,
    api_class_get_type: usize,
    api_object_get_class: usize,
    api_runtime_invoke: usize,
    api_string_length: usize,
    api_string_chars: usize,
    api_thread_attach: usize,
    api_type_get_object: usize,
    dom: usize,
    cr_klass: usize,
    m_get_go: usize,
    m_get_tr: usize,
    m_get_name: usize,
    m_get_parent: usize,
    m_find: usize,
    m_cr_set_alpha: usize,
    m_cr_get_alpha: usize,
    m_op_implicit: usize,
    gc_mode: GcHandleMode,
    fn_thread_detach: Option<unsafe extern "C" fn(*mut c_void)>,
    fn_gc_new_weak: Option<unsafe extern "C" fn(*mut c_void, bool) -> u32>,
    fn_gc_new: Option<unsafe extern "C" fn(*mut c_void, bool) -> u32>,
    fn_gc_get_target: Option<unsafe extern "C" fn(u32) -> *mut c_void>,
    fn_gc_free: Option<unsafe extern "C" fn(u32)>,
}

// SAFETY: All function pointers reside in `GameAssembly.dll` and IL2CPP calls are serialized under `HudCore` mutex.
unsafe impl Send for LiveIl2CppRuntime {}
unsafe impl Sync for LiveIl2CppRuntime {}

impl LiveIl2CppRuntime {
    fn in_range(&self, addr: usize) -> bool {
        addr >= self.ga_base && addr < self.ga_base.saturating_add(self.ga_size)
    }

    fn invoke_safe(&self, method: usize, obj: usize, args: *mut *mut c_void) -> usize {
        if method == 0 {
            return 0;
        }
        let f: unsafe extern "C" fn(
            *mut c_void,
            *mut c_void,
            *mut *mut c_void,
            *mut *mut c_void,
        ) -> *mut c_void = unsafe { std::mem::transmute(self.api_runtime_invoke) };
        let mut exc: *mut c_void = null_mut();
        let ret = unsafe { f(method as *mut c_void, obj as *mut c_void, args, &mut exc) };
        if exc.is_null() { ret as usize } else { 0 }
    }

    fn append_il2_ascii(&self, il2str: usize, out: &mut String) {
        if il2str == 0 || !is_readable(il2str as *const c_void, 0x18) {
            return;
        }
        let fn_len: unsafe extern "C" fn(*mut c_void) -> u32 =
            unsafe { std::mem::transmute(self.api_string_length) };
        let fn_chars: unsafe extern "C" fn(*mut c_void) -> *const u16 =
            unsafe { std::mem::transmute(self.api_string_chars) };
        let len = unsafe { fn_len(il2str as *mut c_void) } as usize;
        let ch = unsafe { fn_chars(il2str as *mut c_void) };
        if len == 0 || ch.is_null() || !is_readable(ch.cast(), 2) {
            return;
        }
        let max_n = len.min(200);
        out.reserve(max_n);
        for i in 0..max_n {
            let p = unsafe { ch.add(i) };
            if ((p as usize + 1) & 0xFFF) <= 1 && !is_readable(p.cast(), 2) {
                break;
            }
            let c = unsafe { *p };
            out.push(if (32..127).contains(&c) {
                (c as u8) as char
            } else {
                '?'
            });
        }
    }

    fn copy_il2_ascii(&self, il2str: usize) -> String {
        let mut out = String::new();
        self.append_il2_ascii(il2str, &mut out);
        out
    }

    fn build_type_object(&self, klass: usize) -> usize {
        if klass == 0 {
            return 0;
        }
        let fn_get_type: unsafe extern "C" fn(*mut c_void) -> *mut c_void =
            unsafe { std::mem::transmute(self.api_class_get_type) };
        let fn_type_obj: unsafe extern "C" fn(*mut c_void) -> *mut c_void =
            unsafe { std::mem::transmute(self.api_type_get_object) };
        let t = unsafe { fn_get_type(klass as *mut c_void) };
        if t.is_null() {
            0
        } else {
            unsafe { fn_type_obj(t) as usize }
        }
    }
}

thread_local! {
    static IL2CPP_ATTACHED_THREAD: std::cell::Cell<*mut c_void> = const { std::cell::Cell::new(null_mut()) };
}

impl Il2CppRuntime for LiveIl2CppRuntime {
    fn attach_thread(&self) -> bool {
        if IL2CPP_ATTACHED_THREAD.with(|c| c.get().is_null()) {
            let fn_attach: unsafe extern "C" fn(*mut c_void) -> *mut c_void =
                unsafe { std::mem::transmute(self.api_thread_attach) };
            let il2_thread = unsafe { fn_attach(self.dom as *mut c_void) };
            IL2CPP_ATTACHED_THREAD.with(|c| c.set(il2_thread));
        }
        IL2CPP_ATTACHED_THREAD.with(|c| !c.get().is_null())
    }

    fn detach_thread(&self) {
        let il2_thread = IL2CPP_ATTACHED_THREAD.with(|c| c.replace(null_mut()));
        if !il2_thread.is_null()
            && let Some(detach) = self.fn_thread_detach
        {
            unsafe {
                detach(il2_thread);
            }
        }
    }

    fn gc_handle_mode(&self) -> GcHandleMode {
        self.gc_mode
    }

    fn retain_target(&self, obj: usize) -> Option<u32> {
        if obj == 0 {
            return None;
        }
        match self.gc_mode {
            GcHandleMode::Weak => {
                let h = unsafe { (self.fn_gc_new_weak?)(obj as *mut c_void, false) };
                (h != 0).then_some(h)
            }
            GcHandleMode::Strong => {
                let h = unsafe { (self.fn_gc_new?)(obj as *mut c_void, false) };
                (h != 0).then_some(h)
            }
            GcHandleMode::CheckedPtr => None,
        }
    }

    fn resolve_target(&self, handle: u32, raw_ptr: usize) -> Option<usize> {
        match self.gc_mode {
            GcHandleMode::Weak | GcHandleMode::Strong => {
                let p = unsafe { (self.fn_gc_get_target?)(handle) } as usize;
                (p != 0).then_some(p)
            }
            GcHandleMode::CheckedPtr => (raw_ptr != 0).then_some(raw_ptr),
        }
    }

    fn release_target(&self, handle: u32) {
        if let Some(f) = self.fn_gc_free {
            unsafe {
                f(handle);
            }
        }
    }

    fn is_valid_canvas_renderer(&self, obj: usize) -> bool {
        if obj == 0
            || self.cr_klass == 0
            || !self.in_range(self.api_object_get_class)
            || !is_readable(obj as *const c_void, std::mem::size_of::<usize>())
        {
            return false;
        }
        let fn_get_cls: unsafe extern "C" fn(*mut c_void) -> *mut c_void =
            unsafe { std::mem::transmute(self.api_object_get_class) };
        let k = unsafe { fn_get_cls(obj as *mut c_void) } as usize;
        if k != self.cr_klass {
            return false;
        }
        // Check native UnityEngine.Object liveness (`m_CachedPtr != 0`) via `Object.op_Implicit`
        // when present so destroyed C++ CanvasRenderers across scene transitions are skipped cleanly.
        if self.m_op_implicit != 0 {
            let mut args: [*mut c_void; 1] = [obj as *mut c_void];
            let ret = self.invoke_safe(self.m_op_implicit, 0, args.as_mut_ptr());
            if ret == 0 || !is_readable(ret as *const c_void, 0x11) {
                return false;
            }
            let alive = unsafe { *((ret + 0x10) as *const u8) } != 0;
            if !alive {
                return false;
            }
        }
        true
    }

    fn find_all_canvas_renderers(&self) -> Vec<usize> {
        let type_obj = self.build_type_object(self.cr_klass);
        if type_obj == 0 {
            return Vec::new();
        }
        let mut sort_mode: i32 = 0;
        let mut args: [*mut c_void; 2] =
            [type_obj as *mut c_void, (&mut sort_mode as *mut i32).cast()];
        let ret = self.invoke_safe(self.m_find, 0, args.as_mut_ptr());
        if ret == 0 || !is_readable(ret as *const c_void, 0x20) {
            return Vec::new();
        }
        let fn_arr_len: unsafe extern "C" fn(*mut c_void) -> u32 =
            unsafe { std::mem::transmute(self.api_array_length) };
        let n = (unsafe { fn_arr_len(ret as *mut c_void) } as usize).min(5000);
        let vec_ptr = (ret + 0x20) as *const usize;
        let mut out = Vec::with_capacity(n.min(256));
        let mut cached_end: usize = 0;
        for k in 0..n {
            let elem_ptr = unsafe { vec_ptr.add(k) };
            let elem_end = (elem_ptr as usize).saturating_add(std::mem::size_of::<usize>());
            if elem_end > cached_end {
                match readable_region_end(elem_ptr.cast(), std::mem::size_of::<usize>()) {
                    Some(reg_end) => cached_end = reg_end,
                    None => break,
                }
            }
            out.push(unsafe { *elem_ptr });
        }
        out
    }

    fn get_transform_path(&self, comp: usize) -> Option<String> {
        let tr = self.invoke_safe(self.m_get_tr, comp, null_mut());
        if tr == 0 {
            return None;
        }
        // Single scratch buffer + stack range table avoids up to 48 per-segment heap allocations
        // for every CanvasRenderer during HUD rescans.
        let mut scratch = String::with_capacity(128);
        let mut ranges = [(0usize, 0usize); 48];
        let mut count = 0usize;
        let mut cur = tr;
        while count < 48 && cur != 0 {
            let go = self.invoke_safe(self.m_get_go, cur, null_mut());
            let nm = if go != 0 {
                self.invoke_safe(self.m_get_name, go, null_mut())
            } else {
                0
            };
            let start = scratch.len();
            if nm != 0 {
                self.append_il2_ascii(nm, &mut scratch);
            } else {
                scratch.push('?');
            }
            ranges[count] = (start, scratch.len());
            count += 1;
            cur = self.invoke_safe(self.m_get_parent, cur, null_mut());
        }
        let mut path = String::with_capacity(scratch.len() + count);
        for idx in (0..count).rev() {
            if idx + 1 < count {
                path.push('/');
            }
            let (s, e) = ranges[idx];
            path.push_str(&scratch[s..e]);
        }
        Some(path)
    }

    fn get_alpha(&self, comp: usize) -> Option<f32> {
        let r = self.invoke_safe(self.m_cr_get_alpha, comp, null_mut());
        if r != 0 && is_readable(r as *const c_void, 0x14) {
            Some(unsafe { *((r + 0x10) as *const f32) })
        } else {
            None
        }
    }

    fn set_alpha(&self, comp: usize, mut alpha: f32) {
        let mut args: [*mut c_void; 2] = [(&mut alpha as *mut f32).cast(), null_mut()];
        self.invoke_safe(self.m_cr_set_alpha, comp, args.as_mut_ptr());
    }
}

type LiveSelfCheckOk = (Arc<dyn Il2CppRuntime>, u32, u32);
type LiveSelfCheckErr = (&'static str, u32, u32);

fn run_live_self_check(ga: HMODULE, stop: &PipeStop) -> Result<LiveSelfCheckOk, LiveSelfCheckErr> {
    let Some((ga_stamp, ga_size)) = read_pe_fingerprint(ga) else {
        return Err(("bad_pe_header", 0, 0));
    };
    if ga_stamp != VERIFIED_GA_STAMP || ga_size != VERIFIED_GA_SIZE {
        return Err(("version_mismatch", ga_stamp, ga_size));
    }
    let up_name = to_wide_null("UnityPlayer.dll");
    let up = unsafe { GetModuleHandleW(up_name.as_ptr()) };
    let Some((up_stamp, up_size)) = read_pe_fingerprint(up) else {
        return Err(("unity_version_mismatch", ga_stamp, ga_size));
    };
    if up_stamp != VERIFIED_UP_STAMP || up_size != VERIFIED_UP_SIZE {
        return Err(("unity_version_mismatch", ga_stamp, ga_size));
    }

    let ga_base = ga as usize;
    let ga_end = ga_base.saturating_add(ga_size as usize);
    let in_mod = |p: usize| p >= ga_base && p < ga_end;

    let gt_raw = unsafe { GetProcAddress(ga, c"il2cpp_get_api_table".as_ptr().cast()) };
    let Some(gt_fn) = gt_raw else {
        return Err(("missing_api_table", ga_stamp, ga_size));
    };
    if !in_mod(gt_fn as usize) {
        return Err(("missing_api_table", ga_stamp, ga_size));
    }
    let gt: unsafe extern "C" fn(*mut *mut c_void) = unsafe { std::mem::transmute(gt_fn) };

    let mut api_ptrs = [null_mut::<c_void>(); 300];
    unsafe { gt(api_ptrs.as_mut_ptr()) };
    for &p in &api_ptrs[..API_TABLE_MIN] {
        if !in_mod(p as usize) {
            return Err(("api_bounds_failed", ga_stamp, ga_size));
        }
    }
    let api = |idx: usize| api_ptrs[idx] as usize;

    let fn_dom_get: unsafe extern "C" fn() -> *mut c_void =
        unsafe { std::mem::transmute(api(API_DOMAIN_GET)) };
    let mut dom = 0usize;
    for _ in 0..300 {
        if stop.is_stopped() {
            return Err(("stopped", ga_stamp, ga_size));
        }
        dom = unsafe { fn_dom_get() } as usize;
        if dom != 0 {
            break;
        }
        let handles = [stop.event_raw()];
        unsafe { WaitForMultipleObjects(1, handles.as_ptr(), 0, 100) };
    }
    if dom == 0 {
        return Err(("domain_not_ready", ga_stamp, ga_size));
    }

    let fn_attach: unsafe extern "C" fn(*mut c_void) -> *mut c_void =
        unsafe { std::mem::transmute(api(API_THREAD_ATTACH)) };
    let worker_il2_thread = unsafe { fn_attach(dom as *mut c_void) };
    if worker_il2_thread.is_null() {
        return Err(("thread_attach_failed", ga_stamp, ga_size));
    }
    IL2CPP_ATTACHED_THREAD.with(|c| c.set(worker_il2_thread));

    let fn_corlib: unsafe extern "C" fn() -> *mut c_void =
        unsafe { std::mem::transmute(api(API_GET_CORLIB)) };
    let corlib = unsafe { fn_corlib() };
    if corlib.is_null() {
        return Err(("corlib_null", ga_stamp, ga_size));
    }

    let fn_get_asms: unsafe extern "C" fn(*mut c_void, *mut usize) -> *mut c_void =
        unsafe { std::mem::transmute(api(API_DOMAIN_GET_ASSEMBLIES)) };
    let mut asm_count = 0usize;
    unsafe { fn_get_asms(dom as *mut c_void, &mut asm_count) };
    if asm_count < 20 {
        return Err(("assemblies_low", ga_stamp, ga_size));
    }

    let fn_asm_open: unsafe extern "C" fn(*mut c_void, *const u8) -> *mut c_void =
        unsafe { std::mem::transmute(api(API_DOMAIN_ASSEMBLY_OPEN)) };
    let fn_asm_img: unsafe extern "C" fn(*mut c_void) -> *mut c_void =
        unsafe { std::mem::transmute(api(API_ASSEMBLY_GET_IMAGE)) };
    let fn_cls_from: unsafe extern "C" fn(*mut c_void, *const u8, *const u8) -> *mut c_void =
        unsafe { std::mem::transmute(api(API_CLASS_FROM_NAME)) };
    let fn_get_method: unsafe extern "C" fn(*mut c_void, *const u8, i32) -> *mut c_void =
        unsafe { std::mem::transmute(api(API_CLASS_GET_METHOD_FROM_NAME)) };
    let fn_obj_new: unsafe extern "C" fn(*mut c_void) -> *mut c_void =
        unsafe { std::mem::transmute(api(API_OBJECT_NEW)) };

    let get_class =
        |asm_c: &std::ffi::CStr, ns_c: &std::ffi::CStr, nm_c: &std::ffi::CStr| -> usize {
            let a = unsafe { fn_asm_open(dom as *mut c_void, asm_c.as_ptr().cast()) };
            if a.is_null() {
                return 0;
            }
            let img = unsafe { fn_asm_img(a) };
            if img.is_null() {
                return 0;
            }
            unsafe { fn_cls_from(img, ns_c.as_ptr().cast(), nm_c.as_ptr().cast()) as usize }
        };
    let get_method = |klass: usize, nm_c: &std::ffi::CStr, argc: i32| -> usize {
        if klass == 0 {
            return 0;
        }
        unsafe { fn_get_method(klass as *mut c_void, nm_c.as_ptr().cast(), argc) as usize }
    };

    // Resolve optional thread detach & GC handle exports within GameAssembly.dll bounds
    let resolve_export = |sym: &std::ffi::CStr| -> Option<usize> {
        let p = unsafe { GetProcAddress(ga, sym.as_ptr().cast()) }? as usize;
        in_mod(p).then_some(p)
    };
    let fn_thread_detach =
        resolve_export(c"il2cpp_thread_detach").map(|p| unsafe { std::mem::transmute(p) });
    let fn_gc_new_weak =
        resolve_export(c"il2cpp_gchandle_new_weakref").map(|p| unsafe { std::mem::transmute(p) });
    let fn_gc_new =
        resolve_export(c"il2cpp_gchandle_new").map(|p| unsafe { std::mem::transmute(p) });
    let fn_gc_get_target =
        resolve_export(c"il2cpp_gchandle_get_target").map(|p| unsafe { std::mem::transmute(p) });
    let fn_gc_free =
        resolve_export(c"il2cpp_gchandle_free").map(|p| unsafe { std::mem::transmute(p) });
    let gc_mode = if fn_gc_new_weak.is_some() && fn_gc_get_target.is_some() && fn_gc_free.is_some()
    {
        GcHandleMode::Weak
    } else if fn_gc_new.is_some() && fn_gc_get_target.is_some() && fn_gc_free.is_some() {
        GcHandleMode::Strong
    } else {
        GcHandleMode::CheckedPtr
    };

    let obj_u = get_class(c"UnityEngine.CoreModule.dll", c"UnityEngine", c"Object");
    let cr_klass = get_class(
        c"UnityEngine.UIModule.dll",
        c"UnityEngine",
        c"CanvasRenderer",
    );
    let comp_klass = get_class(c"UnityEngine.CoreModule.dll", c"UnityEngine", c"Component");
    let tr_klass = get_class(c"UnityEngine.CoreModule.dll", c"UnityEngine", c"Transform");

    let rt = LiveIl2CppRuntime {
        ga_base,
        ga_size: ga_size as usize,
        api_array_length: api(API_ARRAY_LENGTH),
        api_class_get_type: api(API_CLASS_GET_TYPE),
        api_object_get_class: api(API_OBJECT_GET_CLASS),
        api_runtime_invoke: api(API_RUNTIME_INVOKE),
        api_string_length: api(API_STRING_LENGTH),
        api_string_chars: api(API_STRING_CHARS),
        api_thread_attach: api(API_THREAD_ATTACH),
        api_type_get_object: api(API_TYPE_GET_OBJECT),
        dom,
        cr_klass,
        m_get_go: get_method(comp_klass, c"get_gameObject", 0),
        m_get_tr: get_method(comp_klass, c"get_transform", 0),
        m_get_name: get_method(obj_u, c"get_name", 0),
        m_get_parent: get_method(tr_klass, c"get_parent", 0),
        m_find: get_method(obj_u, c"FindObjectsByType", 2),
        m_cr_set_alpha: get_method(cr_klass, c"SetAlpha", 1),
        m_cr_get_alpha: get_method(cr_klass, c"GetAlpha", 0),
        m_op_implicit: get_method(obj_u, c"op_Implicit", 1),
        gc_mode,
        fn_thread_detach,
        fn_gc_new_weak,
        fn_gc_new,
        fn_gc_get_target,
        fn_gc_free,
    };

    // System.Object.ToString self-check
    let sys_obj =
        unsafe { fn_cls_from(corlib, c"System".as_ptr().cast(), c"Object".as_ptr().cast()) };
    let m_to_str = get_method(sys_obj as usize, c"ToString", 0);
    let inst = if !sys_obj.is_null() {
        unsafe { fn_obj_new(sys_obj) as usize }
    } else {
        0
    };
    let str_ret = if inst != 0 && m_to_str != 0 {
        rt.invoke_safe(m_to_str, inst, null_mut())
    } else {
        0
    };
    if rt.copy_il2_ascii(str_ret) != "System.Object" {
        return Err(("tostring_selfcheck_failed", ga_stamp, ga_size));
    }

    if obj_u == 0
        || rt.cr_klass == 0
        || rt.m_get_go == 0
        || rt.m_get_tr == 0
        || rt.m_get_name == 0
        || rt.m_get_parent == 0
        || rt.m_find == 0
        || rt.m_cr_set_alpha == 0
        || rt.m_cr_get_alpha == 0
    {
        return Err(("unity_method_missing", ga_stamp, ga_size));
    }

    Ok((Arc::new(rt), ga_stamp, ga_size))
}

/// Stop signal shared between `worker_entry` and `run_pipe_server_loop`.
/// Production borrows `GLOBAL_STOP_FLAG` + `GLOBAL_STOP_EVENT` (never prematurely closing the global handle);
/// unit tests own an isolated `Arc<AtomicBool>` + `Arc<OwnedKernelHandle>`.
#[derive(Clone)]
pub(crate) struct PipeStop {
    local_flag: Option<Arc<AtomicBool>>,
    event: HANDLE,
    _owned_event: Option<Arc<OwnedKernelHandle>>,
}

// SAFETY: `HANDLE` is a Win32 kernel event handle safe to share across threads; lifetime is either
// process-static (`GLOBAL_STOP_EVENT`) or kept alive by `_owned_event`.
unsafe impl Send for PipeStop {}
unsafe impl Sync for PipeStop {}

impl PipeStop {
    fn from_global(event: HANDLE) -> Option<Self> {
        if event.is_null() || event == INVALID_HANDLE_VALUE {
            None
        } else {
            Some(Self {
                local_flag: None,
                event,
                _owned_event: None,
            })
        }
    }

    #[cfg(test)]
    fn from_local(flag: Arc<AtomicBool>, event: Arc<OwnedKernelHandle>) -> Self {
        let raw = event.raw();
        Self {
            local_flag: Some(flag),
            event: raw,
            _owned_event: Some(event),
        }
    }

    fn is_stopped(&self) -> bool {
        match &self.local_flag {
            Some(f) => f.load(Ordering::Acquire),
            None => GLOBAL_STOP_FLAG.load(Ordering::Acquire),
        }
    }

    fn event_raw(&self) -> HANDLE {
        self.event
    }
}

/// Runs the fail-closed, interruptible OVERLAPPED named pipe server loop until `stop` is signaled.
fn run_pipe_server_loop(
    pipe_name: &str,
    handle: impl Fn(&str, Instant) -> Option<String>,
    stop: PipeStop,
) {
    let Some(sd) = build_fail_closed_pipe_sd() else {
        // FAIL CLOSED: Never create an unrestricted pipe with NULL DACL!
        if let Some(f) = &stop.local_flag {
            f.store(true, Ordering::Release)
        } else {
            GLOBAL_STOP_FLAG.store(true, Ordering::Release)
        }
        unsafe {
            SetEvent(stop.event_raw());
        }
        PHASE_ATOMIC.store(Phase::Error as u32, Ordering::Release);
        return;
    };

    let pipe_w = to_wide_null(pipe_name);
    let Some(io_evt) =
        (unsafe { OwnedKernelHandle::from_raw(CreateEventW(null_mut(), 1, 0, null_mut())) })
    else {
        return;
    };

    let mut first_instance = true;
    while !stop.is_stopped() {
        let sa = SECURITY_ATTRIBUTES {
            nLength: std::mem::size_of::<SECURITY_ATTRIBUTES>() as u32,
            lpSecurityDescriptor: sd.0,
            bInheritHandle: 0,
        };
        let open_mode = PIPE_ACCESS_DUPLEX
            | FILE_FLAG_OVERLAPPED
            | if first_instance {
                FILE_FLAG_FIRST_PIPE_INSTANCE
            } else {
                0
            };
        // SAFETY: Restricted SDDL security attributes + `PIPE_REJECT_REMOTE_CLIENTS` + `FILE_FLAG_OVERLAPPED`.
        let raw_hp = unsafe {
            CreateNamedPipeW(
                pipe_w.as_ptr(),
                open_mode,
                PIPE_TYPE_BYTE | PIPE_READMODE_BYTE | PIPE_WAIT | PIPE_REJECT_REMOTE_CLIENTS,
                2,
                PIPE_BUF_SIZE,
                PIPE_BUF_SIZE,
                2000,
                &sa,
            )
        };
        let Some(hp) = OwnedKernelHandle::from_raw(raw_hp) else {
            let handles = [stop.event_raw()];
            unsafe { WaitForMultipleObjects(1, handles.as_ptr(), 0, 250) };
            continue;
        };
        first_instance = false;

        if !connect_overlapped(&hp, &io_evt, &stop) {
            continue;
        }

        let deadline = Instant::now() + Duration::from_millis(PIPE_IO_TIMEOUT_MS);
        let mut req = Vec::with_capacity(256);
        let mut chunk = [0u8; 256];
        while req.len() < 255 {
            let max_n = (255 - req.len()).min(chunk.len());
            match read_overlapped(&hp, &io_evt, &stop, &mut chunk[..max_n], deadline) {
                Some(n) if n > 0 => {
                    req.extend_from_slice(&chunk[..n]);
                    if req.contains(&b'\n') {
                        break;
                    }
                }
                _ => break,
            }
        }

        if !stop.is_stopped()
            && let Some(req_str) = complete_request(&req)
        {
            if Instant::now() >= deadline {
                continue;
            }
            let Some(resp) = handle(req_str, deadline) else {
                continue;
            };
            let _ = write_overlapped(
                &hp,
                &io_evt,
                &stop,
                resp.as_bytes(),
                Instant::now() + Duration::from_millis(PIPE_IO_TIMEOUT_MS),
            );
        }
        // Drop `hp` (CloseHandle without DisconnectNamedPipe or blocking FlushFileBuffers):
        // Windows keeps already-written bytes in the pipe buffer for the client to read until
        // clean EOF (ERROR_BROKEN_PIPE), while a stalled client can never hang the server.
        drop(hp);
    }
}

fn connect_overlapped(hp: &OwnedKernelHandle, io_evt: &OwnedKernelHandle, stop: &PipeStop) -> bool {
    unsafe { ResetEvent(io_evt.raw()) };
    let mut ov: OVERLAPPED = unsafe { std::mem::zeroed() };
    ov.hEvent = io_evt.raw();
    let ok = unsafe { ConnectNamedPipe(hp.raw(), &mut ov) };
    if ok != 0 {
        return true;
    }
    let err = unsafe { GetLastError() };
    if err == ERROR_PIPE_CONNECTED {
        return true;
    }
    if err != ERROR_IO_PENDING {
        return false;
    }
    let handles = [io_evt.raw(), stop.event_raw()];
    let w = unsafe { WaitForMultipleObjects(2, handles.as_ptr(), 0, 0xFFFF_FFFF) };
    if w == WAIT_OBJECT_0 && !stop.is_stopped() {
        let mut dummy: u32 = 0;
        return unsafe { GetOverlappedResult(hp.raw(), &ov, &mut dummy, 0) } != 0;
    }
    unsafe {
        CancelIoEx(hp.raw(), &ov);
        let mut dummy: u32 = 0;
        GetOverlappedResult(hp.raw(), &ov, &mut dummy, 1);
    }
    false
}

fn read_overlapped(
    hp: &OwnedKernelHandle,
    io_evt: &OwnedKernelHandle,
    stop: &PipeStop,
    buf: &mut [u8],
    deadline: Instant,
) -> Option<usize> {
    unsafe { ResetEvent(io_evt.raw()) };
    let mut ov: OVERLAPPED = unsafe { std::mem::zeroed() };
    ov.hEvent = io_evt.raw();
    let mut read_n: u32 = 0;
    let ok = unsafe {
        ReadFile(
            hp.raw(),
            buf.as_mut_ptr(),
            buf.len() as u32,
            &mut read_n,
            &mut ov,
        )
    };
    if ok != 0 {
        return Some(read_n as usize);
    }
    if unsafe { GetLastError() } != ERROR_IO_PENDING {
        return None;
    }
    let rem = deadline.saturating_duration_since(Instant::now());
    let wait_ms = rem.as_millis().min(PIPE_IO_TIMEOUT_MS as u128) as u32;
    let handles = [io_evt.raw(), stop.event_raw()];
    let w = unsafe { WaitForMultipleObjects(2, handles.as_ptr(), 0, wait_ms) };
    if w == WAIT_OBJECT_0 {
        let mut transferred: u32 = 0;
        if unsafe { GetOverlappedResult(hp.raw(), &ov, &mut transferred, 0) } != 0 {
            return Some(transferred as usize);
        }
        return None;
    }
    unsafe {
        CancelIoEx(hp.raw(), &ov);
        let mut dummy: u32 = 0;
        GetOverlappedResult(hp.raw(), &ov, &mut dummy, 1);
    }
    None
}

fn write_overlapped(
    hp: &OwnedKernelHandle,
    io_evt: &OwnedKernelHandle,
    stop: &PipeStop,
    mut data: &[u8],
    deadline: Instant,
) -> bool {
    while !data.is_empty() {
        unsafe { ResetEvent(io_evt.raw()) };
        let mut ov: OVERLAPPED = unsafe { std::mem::zeroed() };
        ov.hEvent = io_evt.raw();
        let mut written: u32 = 0;
        let ok = unsafe {
            WriteFile(
                hp.raw(),
                data.as_ptr(),
                data.len() as u32,
                &mut written,
                &mut ov,
            )
        };
        if ok != 0 {
            let n = written as usize;
            if n == 0 {
                return false;
            }
            data = &data[n..];
            continue;
        }
        if unsafe { GetLastError() } != ERROR_IO_PENDING {
            return false;
        }
        let rem = deadline.saturating_duration_since(Instant::now());
        let wait_ms = rem.as_millis().min(PIPE_IO_TIMEOUT_MS as u128) as u32;
        let handles = [io_evt.raw(), stop.event_raw()];
        let w = unsafe { WaitForMultipleObjects(2, handles.as_ptr(), 0, wait_ms) };
        if w == WAIT_OBJECT_0 {
            let mut transferred: u32 = 0;
            if unsafe { GetOverlappedResult(hp.raw(), &ov, &mut transferred, 0) } != 0 {
                let n = transferred as usize;
                if n == 0 {
                    return false;
                }
                data = &data[n..];
                continue;
            }
            return false;
        }
        unsafe {
            CancelIoEx(hp.raw(), &ov);
            let mut dummy: u32 = 0;
            GetOverlappedResult(hp.raw(), &ov, &mut dummy, 1);
        }
        return false;
    }
    true
}

fn is_hotkey_combo_down(vk: i32, mods: i32, session_pid: u32) -> (bool, bool) {
    if vk <= 0 {
        return (false, false);
    }
    let fg = unsafe { GetForegroundWindow() };
    if fg.is_null() {
        return (false, false);
    }
    let mut fpid: u32 = 0;
    unsafe { GetWindowThreadProcessId(fg, &mut fpid) };
    if fpid != session_pid {
        return (false, false);
    }
    let key_down = |k: i32| (unsafe { GetAsyncKeyState(k) } as u16 & 0x8000) != 0;
    // Check the trigger key first so normal idle gameplay ticks issue 1 GetAsyncKeyState syscall
    // instead of 3 (VK_LWIN + VK_RWIN + vk).
    if !key_down(vk) {
        return (false, true);
    }
    if key_down(VK_LWIN as i32) || key_down(VK_RWIN as i32) {
        return (false, true);
    }
    let alt_down = key_down(VK_MENU as i32);
    let ctrl_down = key_down(VK_CONTROL as i32);
    let shift_down = key_down(VK_SHIFT as i32);
    let matched = ((mods & 1) != 0) == alt_down
        && ((mods & 2) != 0) == ctrl_down
        && ((mods & 4) != 0) == shift_down;
    (matched, true)
}

struct Command {
    raw: String,
    deadline: Instant,
    reply: SyncSender<String>,
}
impl Command {
    fn dispatch(self, core: &mut HudCore, stopping: bool) {
        if !stopping && !core.stopped && Instant::now() < self.deadline {
            let _ = self.reply.try_send(core.handle_command(&self.raw));
        }
    }
}
struct PipeThreadArgs {
    pipe_name: String,
    request: SyncSender<Command>,
    wake: Arc<WorkerWakeState>,
    status: Arc<Mutex<String>>,
    stop: PipeStop,
}

fn latest_status(status: &Mutex<String>) -> String {
    status.lock().unwrap_or_else(|e| e.into_inner()).clone()
}

fn publish_status(status: &Mutex<String>, core: &HudCore) {
    *status.lock().unwrap_or_else(|e| e.into_inner()) = core.format_status();
}

unsafe extern "system" fn pipe_thread_trampoline(param: *mut c_void) -> u32 {
    if !param.is_null() {
        let args = unsafe { Box::from_raw(param.cast::<PipeThreadArgs>()) };
        let _ = catch_unwind(AssertUnwindSafe(move || {
            run_pipe_server_loop(
                &args.pipe_name,
                |raw, deadline| {
                    if PHASE_ATOMIC.load(Ordering::Acquire) != Phase::Ready as u32 {
                        // Always answer with the latest published snapshot (including terminal
                        // Unsupported/Error and its reason), never the creation-time initial text.
                        return Some(latest_status(&args.status));
                    }
                    let (reply, rx) = mpsc::sync_channel(1);
                    args.request
                        .try_send(Command {
                            raw: raw.to_owned(),
                            deadline,
                            reply,
                        })
                        .ok()?;
                    unsafe {
                        SetEvent(args.wake.wake_event.raw());
                    }
                    rx.recv_timeout(deadline.saturating_duration_since(Instant::now()))
                        .ok()
                },
                args.stop.clone(),
            );
        }));
    }
    0
}

static STARTED: AtomicBool = AtomicBool::new(false);
static PHASE_ATOMIC: AtomicU32 = AtomicU32::new(0);
static GLOBAL_STOP_FLAG: AtomicBool = AtomicBool::new(false);
static GLOBAL_STOP_EVENT: AtomicPtr<c_void> = AtomicPtr::new(null_mut());

unsafe extern "system" fn worker_thread_trampoline(_param: *mut c_void) -> u32 {
    worker_entry();
    0
}

// Lives only on the worker. DllMain never waits for a lock or thread.
// This guard also runs for initialization failures and unwinding panics.
// The pipe holds no engine state. Only the initializing worker runs commands and teardown.
struct WorkerCleanup(OwnedKernelHandle, HudCore, PipeStop);
static CLEANUP_STATUS: AtomicU32 = AtomicU32::new(0);
impl WorkerCleanup {
    fn shutdown(&mut self, timeout: u32) -> u32 {
        if self.1.stopped {
            return CLEANUP_STATUS.load(Ordering::Acquire);
        }
        unsafe {
            SetEvent(self.2.event_raw());
        }
        let wait = unsafe { WaitForMultipleObjects(1, [self.0.raw()].as_ptr(), 0, timeout) };
        let status = match wait {
            WAIT_OBJECT_0 => 1,
            258 => 2,
            _ => 3,
        };
        if status != 1 {
            self.1.error = if status == 2 {
                "pipe_shutdown_timeout"
            } else {
                "pipe_wait_failed"
            }
            .into();
            PHASE_ATOMIC.store(Phase::Error as u32, Ordering::Release);
        }
        self.1.finish();
        CLEANUP_STATUS.store(status, Ordering::Release);
        status
    }
}
impl Drop for WorkerCleanup {
    fn drop(&mut self) {
        if self.2.local_flag.is_none() {
            GLOBAL_STOP_FLAG.store(true, Ordering::Release);
        }
        self.shutdown(3000);
    }
}
fn terminal_grace(stop: &PipeStop) {
    // Keep the pipe thread alive briefly so a connecting host can read the terminal
    // Unsupported/Error snapshot and its specific reason before WorkerCleanup stops it.
    let deadline = Instant::now() + Duration::from_millis(2500);
    while Instant::now() < deadline {
        if stop.is_stopped() {
            break;
        }
        unsafe {
            WaitForMultipleObjects(1, [stop.event_raw()].as_ptr(), 0, 50);
        }
    }
}

fn worker_entry() {
    let _ = catch_unwind(|| {
        let pid = unsafe { GetCurrentProcessId() };
        let mut ct: FILETIME = unsafe { std::mem::zeroed() };
        let mut et: FILETIME = unsafe { std::mem::zeroed() };
        let mut kt: FILETIME = unsafe { std::mem::zeroed() };
        let mut ut: FILETIME = unsafe { std::mem::zeroed() };
        let created =
            if unsafe { GetProcessTimes(GetCurrentProcess(), &mut ct, &mut et, &mut kt, &mut ut) }
                != 0
            {
                ((ct.dwHighDateTime as u64) << 32) | (ct.dwLowDateTime as u64)
            } else {
                0
            };

        let Some(wake) = WorkerWakeState::new(VK_F10 as i32, 0).map(Arc::new) else {
            return;
        };
        let mut initial_core = HudCore::new(pid, created);
        initial_core.set_wake_state(wake.clone());
        let (request, commands) = mpsc::sync_channel::<Command>(1);
        let Some(stop) = PipeStop::from_global(GLOBAL_STOP_EVENT.load(Ordering::Acquire)) else {
            return;
        };

        let pipe_name = format!(r"\\.\pipe\PetitPlanetHudAgent.{pid}.{created}");
        let shared_status = Arc::new(Mutex::new(initial_core.format_status()));
        let pipe_args = Box::into_raw(Box::new(PipeThreadArgs {
            pipe_name,
            request,
            wake: wake.clone(),
            status: shared_status.clone(),
            stop: stop.clone(),
        }));
        let pipe_th = unsafe {
            CreateThread(
                null(),
                PIPE_THREAD_STACK_BYTES,
                Some(pipe_thread_trampoline),
                pipe_args.cast(),
                STACK_SIZE_PARAM_IS_A_RESERVATION,
                null_mut(),
            )
        };
        let Some(pipe_thread) = OwnedKernelHandle::from_raw(pipe_th) else {
            let _ = unsafe { Box::from_raw(pipe_args) };
            PHASE_ATOMIC.store(Phase::Error as u32, Ordering::Release);
            return;
        };
        let mut owner = WorkerCleanup(pipe_thread, initial_core, stop.clone());

        let ga_w = to_wide_null("GameAssembly.dll");
        let up_w = to_wide_null("UnityPlayer.dll");
        let already_loaded = unsafe { !GetModuleHandleW(ga_w.as_ptr()).is_null() };
        let mut ga: HMODULE = null_mut();
        let mut ready = false;
        for _ in 0..900 {
            if stop.is_stopped() {
                return;
            }
            ga = unsafe { GetModuleHandleW(ga_w.as_ptr()) };
            let up = unsafe { GetModuleHandleW(up_w.as_ptr()) };
            if !ga.is_null() && !up.is_null() {
                ready = true;
                break;
            }
            let handles = [stop.event_raw()];
            unsafe { WaitForMultipleObjects(1, handles.as_ptr(), 0, 100) };
        }
        if !ready {
            let c = &mut owner.1;
            c.mark_error("game_assembly_missing");
            publish_status(&shared_status, c);
            PHASE_ATOMIC.store(Phase::Error as u32, Ordering::Release);
            terminal_grace(&stop);
            return;
        }

        if !already_loaded {
            let cls_w = to_wide_null("UnityWndClass");
            let mut waited = 0u32;
            while waited < 20_000 && !stop.is_stopped() {
                let hwnd = unsafe { FindWindowW(cls_w.as_ptr(), null()) };
                let mut owner = 0u32;
                if !hwnd.is_null()
                    && unsafe { GetWindowThreadProcessId(hwnd, &mut owner) } != 0
                    && owner == pid
                {
                    break;
                }
                let handles = [stop.event_raw()];
                unsafe { WaitForMultipleObjects(1, handles.as_ptr(), 0, 100) };
                waited += 100;
            }
            if !stop.is_stopped() {
                let handles = [stop.event_raw()];
                unsafe { WaitForMultipleObjects(1, handles.as_ptr(), 0, 8000) };
            }
        }
        if stop.is_stopped() {
            return;
        }

        // The pipe can answer initialization status while the worker runs self-check.
        match run_live_self_check(ga, &stop) {
            Ok((rt, stamp, size)) => {
                let c = &mut owner.1;
                c.client_stamp = stamp;
                c.client_image_size = size;
                c.install_runtime(rt);
                publish_status(&shared_status, c);
                PHASE_ATOMIC.store(c.phase as u32, Ordering::Release);
                if !c.self_check_ok {
                    terminal_grace(&stop);
                    return;
                }
            }
            Err((err, stamp, size)) => {
                let c = &mut owner.1;
                c.client_stamp = stamp;
                c.client_image_size = size;
                c.mark_unsupported(err);
                publish_status(&shared_status, c);
                PHASE_ATOMIC.store(Phase::Unsupported as u32, Ordering::Release);
                terminal_grace(&stop);
                return;
            }
        }

        let wait_handles = [stop.event_raw(), wake.wake_event.raw()];
        let mut last_wd = 0u64;
        let mut prev_hotkey_down = false;
        let mut seen_hotkey_gen = wake.hotkey_gen.load(Ordering::Acquire);
        while !stop.is_stopped() {
            if let Ok(command) = commands.try_recv() {
                command.dispatch(&mut owner.1, stop.is_stopped());
            }
            let cur_gen = wake.hotkey_gen.load(Ordering::Acquire);
            if cur_gen != seen_hotkey_gen {
                seen_hotkey_gen = cur_gen;
                prev_hotkey_down = false;
            }
            let vk = wake.hotkey_vk.load(Ordering::Acquire);
            let mods = wake.hotkey_mods.load(Ordering::Acquire);
            let mut wd_active = wake.wd_active.load(Ordering::Acquire);

            // When both hotkey and watchdog are inactive, block indefinitely on stop/wake events
            // (0 wakeups/s, 0 Mutex locks, 0 Win32 polling syscalls inside PetitPlanet.exe).
            if !wd_active && vk <= 0 {
                prev_hotkey_down = false;
                if unsafe { WaitForMultipleObjects(2, wait_handles.as_ptr(), 0, WAIT_INFINITE) }
                    == u32::MAX
                {
                    PHASE_ATOMIC.store(Phase::Error as u32, Ordering::Release);
                    break;
                }
                continue;
            }

            let mut is_fg = false;
            if vk > 0 {
                let (down, fg) = is_hotkey_combo_down(vk, mods, pid);
                is_fg = fg;
                if down && !prev_hotkey_down {
                    let c = &mut owner.1;
                    c.prev_hotkey_down = true;
                    c.do_toggle_hotkey();
                    wd_active = c.is_watchdog_active();
                    if wd_active {
                        last_wd = unsafe { GetTickCount64() };
                    }
                }
                prev_hotkey_down = down;
            } else {
                prev_hotkey_down = false;
            }

            if wd_active {
                let now = unsafe { GetTickCount64() };
                if now.saturating_sub(last_wd) >= WATCHDOG_INTERVAL_MS {
                    last_wd = now;
                    let c = &mut owner.1;
                    c.run_watchdog_step();
                    wd_active = c.is_watchdog_active();
                }
            }

            let cur_vk = wake.hotkey_vk.load(Ordering::Acquire);
            let sleep_ms: u32 = if !wd_active && cur_vk <= 0 {
                WAIT_INFINITE
            } else if !wd_active && !is_fg {
                120
            } else {
                POLL_SLEEP_MS as u32
            };
            if unsafe { WaitForMultipleObjects(2, wait_handles.as_ptr(), 0, sleep_ms) } == u32::MAX
            {
                PHASE_ATOMIC.store(Phase::Error as u32, Ordering::Release);
                break;
            }
        }
    });
}

/// Windows DLL entry point.
///
/// # Safety
/// Called by the Windows loader with a valid module handle `hinst` and standard DLL reason codes.
/// Strictly avoids Rust `std::thread::Builder` / `SetThreadDescription` / `OnceLock` under loader lock,
/// using only minimal Win32 `CreateEventW` + `CreateThread` matching v1.0.4 safety invariants.
#[unsafe(no_mangle)]
pub unsafe extern "system" fn DllMain(hinst: HMODULE, reason: u32, reserved: *mut c_void) -> i32 {
    if reason == DLL_PROCESS_ATTACH {
        unsafe {
            DisableThreadLibraryCalls(hinst);
        }
        if !STARTED.swap(true, Ordering::AcqRel) {
            let evt = unsafe { CreateEventW(null_mut(), 1, 0, null_mut()) };
            if !evt.is_null() {
                GLOBAL_STOP_EVENT.store(evt, Ordering::Release);
                let th = unsafe {
                    CreateThread(
                        null(),
                        0,
                        Some(worker_thread_trampoline),
                        null_mut(),
                        0,
                        null_mut(),
                    )
                };
                if !th.is_null() {
                    unsafe {
                        CloseHandle(th);
                    }
                } else {
                    GLOBAL_STOP_EVENT.store(null_mut(), Ordering::Release);
                    unsafe {
                        CloseHandle(evt);
                    }
                }
            }
        }
    } else if reason == DLL_PROCESS_DETACH && reserved.is_null() {
        GLOBAL_STOP_FLAG.store(true, Ordering::Release);
        let evt = GLOBAL_STOP_EVENT.load(Ordering::Acquire);
        if !evt.is_null() {
            unsafe {
                SetEvent(evt);
            }
        }
    }
    1
}

#[cfg(test)]
mod tests {
    use super::*;
    use std::collections::HashMap;
    use std::io::Read as _;
    use std::thread;

    struct MockRuntime {
        mode: GcHandleMode,
        objects: Mutex<HashMap<usize, (String, f32, bool)>>,
        gc_table: Mutex<HashMap<u32, usize>>,
        next_handle: AtomicU32,
        freed_count: AtomicU32,
    }

    impl MockRuntime {
        fn new(mode: GcHandleMode) -> Self {
            let mut map = HashMap::new();
            map.insert(
                0x1000,
                (
                    "/MainPage(Clone)/EntrancePanel(Clone)/Btn".to_string(),
                    1.0,
                    true,
                ),
            );
            map.insert(
                0x2000,
                ("/TopLayer/UIDpage(Clone)/Label".to_string(), 1.0, true),
            );
            map.insert(
                0x3000,
                (
                    "/MainPage(Clone)/EntrancePanel(Clone)/ZeroFx".to_string(),
                    0.0,
                    true,
                ),
            );
            map.insert(0x4000, ("/OtherScene/Dialog".to_string(), 1.0, true));
            Self {
                mode,
                objects: Mutex::new(map),
                gc_table: Mutex::new(HashMap::new()),
                next_handle: AtomicU32::new(1),
                freed_count: AtomicU32::new(0),
            }
        }

        fn collect_object(&self, obj: usize) {
            if let Some(v) = self.objects.lock().unwrap().get_mut(&obj) {
                v.2 = false;
            }
        }
    }

    impl Il2CppRuntime for MockRuntime {
        fn attach_thread(&self) -> bool {
            true
        }
        fn gc_handle_mode(&self) -> GcHandleMode {
            self.mode
        }
        fn retain_target(&self, obj: usize) -> Option<u32> {
            let h = self.next_handle.fetch_add(1, Ordering::Relaxed);
            self.gc_table.lock().unwrap().insert(h, obj);
            Some(h)
        }
        fn resolve_target(&self, handle: u32, _raw_ptr: usize) -> Option<usize> {
            let ptr = *self.gc_table.lock().unwrap().get(&handle)?;
            let alive = self.objects.lock().unwrap().get(&ptr).is_some_and(|v| v.2);
            alive.then_some(ptr)
        }
        fn release_target(&self, handle: u32) {
            if self.gc_table.lock().unwrap().remove(&handle).is_some() {
                self.freed_count.fetch_add(1, Ordering::Relaxed);
            }
        }
        fn is_valid_canvas_renderer(&self, obj: usize) -> bool {
            self.objects.lock().unwrap().get(&obj).is_some_and(|v| v.2)
        }
        fn find_all_canvas_renderers(&self) -> Vec<usize> {
            self.objects.lock().unwrap().keys().copied().collect()
        }
        fn get_transform_path(&self, comp: usize) -> Option<String> {
            self.objects.lock().unwrap().get(&comp).map(|v| v.0.clone())
        }
        fn get_alpha(&self, comp: usize) -> Option<f32> {
            self.objects.lock().unwrap().get(&comp).map(|v| v.1)
        }
        fn set_alpha(&self, comp: usize, alpha: f32) {
            if let Some(v) = self.objects.lock().unwrap().get_mut(&comp) {
                v.1 = alpha;
            }
        }
    }

    #[test]
    fn v4_shared_status_publishes_terminal_reason_not_initial() {
        let mut c = HudCore::new(1, 2);
        let status = Mutex::new(c.format_status());
        assert!(latest_status(&status).contains("phase=initializing"));
        c.mark_unsupported("fixture_unsupported_reason");
        publish_status(&status, &c);
        let terminal = latest_status(&status);
        assert!(terminal.contains("phase=unsupported"), "{terminal}");
        assert!(
            terminal.contains("error=fixture_unsupported_reason"),
            "{terminal}"
        );
        assert!(terminal.contains("selfCheck=failed"), "{terminal}");
        c.mark_error("fixture_init_error");
        publish_status(&status, &c);
        let error = latest_status(&status);
        assert!(
            error.contains("phase=error") && error.contains("error=fixture_init_error"),
            "{error}"
        );
    }

    #[test]
    fn v3_worker_cleanup() {
        for (joined, init) in [(true, true), (false, true), (true, false)] {
            let event = |signaled| unsafe {
                OwnedKernelHandle::from_raw(CreateEventW(null_mut(), 1, signaled, null_mut()))
                    .unwrap()
            };
            let stop = PipeStop::from_local(Arc::new(AtomicBool::new(false)), Arc::new(event(0)));
            let mut guard = WorkerCleanup(event(joined as i32), HudCore::new(1, 1), stop);
            let rt = Arc::new(MockRuntime::new(GcHandleMode::Weak));
            if init {
                guard.1.install_runtime(rt.clone());
            } else {
                guard.1.mark_error("init_failed");
            }
            let (reply, rx) = mpsc::sync_channel(1);
            let cmd = |deadline| Command {
                raw: "HIDE".into(),
                deadline,
                reply: reply.clone(),
            };
            cmd(Instant::now()).dispatch(&mut guard.1, false);
            assert!(rx.try_recv().is_err());
            if init {
                cmd(Instant::now() + Duration::from_secs(1)).dispatch(&mut guard.1, false);
                assert!(rx.try_recv().is_ok());
                rt.collect_object(0x1000);
                guard.1.run_watchdog_step();
                assert!(guard.1.invalidated > 0);
            }
            assert_eq!(guard.shutdown(1), if joined { 1 } else { 2 });
            cmd(Instant::now() + Duration::from_secs(1)).dispatch(&mut guard.1, false);
            assert!(rx.try_recv().is_err());
            assert_eq!(guard.1.cleanup_count, 1);
            assert!(rt.gc_table.lock().unwrap().is_empty());
            println!(
                "init={init} joined={joined} owner={} last={} cleanup={} error={}",
                guard.1.owner_thread, guard.1.last_thread, guard.1.cleanup_count, guard.1.error
            );
        }
    }
    #[test]
    fn v2_finite_hud_lifecycle() {
        for n in 0..8 {
            let mut c = HudCore::new(1, n);
            let rt = Arc::new(MockRuntime::new(GcHandleMode::Weak));
            c.install_runtime(rt.clone());
            c.handle_command("HIDE");
            rt.collect_object(0x1000);
            c.run_watchdog_step();
            c.handle_command("RESCAN");
            c.finish();
            c.finish();
            assert!(rt.gc_table.lock().unwrap().is_empty());
            let state = c.handle_command("HIDE");
            println!(
                "cycle {n} tid={} invalid={} cleanup={}",
                c.last_thread, c.invalidated, c.cleanup_count
            );
            assert!(state.contains("cleanupCount=1\n") && c.invalidated > 0 && c.runtime.is_none());
        }
    }
    #[test]
    fn v2_late_command_after_failure() {
        let mut c = HudCore::new(123, 1);
        c.mark_error("fixture_init");
        let s = c.handle_command("HOTKEY 122 0");
        assert!(s.contains("error=fixture_init\n"), "{s}");
    }
    #[test]
    fn mock_host_gc_handles_hide_show_watchdog_and_pipe() {
        let rt = Arc::new(MockRuntime::new(GcHandleMode::Weak));
        let core = Arc::new(Mutex::new(HudCore::new(9999, 0x1337_0001)));
        core.lock().unwrap().install_runtime(rt.clone());

        // 3 HUD targets (2 visible + 1 zero-alpha fx), ignoring /OtherScene/Dialog
        let st = core.lock().unwrap().handle_command("STATUS");
        assert!(st.contains("hudTargets=3\n"));
        assert!(st.contains("observed=shown\n"));
        assert!(st.contains("gcHandleMode=weak\n"));
        assert_eq!(rt.gc_table.lock().unwrap().len(), 3);

        // HIDE sets visible targets to 0.0
        let st_hide = core.lock().unwrap().handle_command("HIDE");
        assert!(st_hide.contains("desired=hidden\n"));
        assert!(st_hide.contains("observed=hidden\n"));

        // Watchdog rewrites when game restores alpha
        rt.set_alpha(0x1000, 1.0);
        core.lock().unwrap().run_watchdog_step();
        assert_eq!(rt.get_alpha(0x1000), Some(0.0));
        assert!(
            core.lock()
                .unwrap()
                .format_status()
                .contains("rewrites=1\n")
        );

        // Weak GC collection safely invalidates target without dangling dereference
        // AND prunes the dead target's GC handle immediately on refresh_observed.
        let freed_before_gc = rt.freed_count.load(Ordering::Relaxed);
        rt.collect_object(0x2000);
        let st_after_gc = core.lock().unwrap().handle_command("STATUS");
        assert!(st_after_gc.contains("validTargets=2\n"));
        assert!(st_after_gc.contains("hudTargets=2\n"));
        assert_eq!(rt.gc_table.lock().unwrap().len(), 2);
        assert_eq!(rt.freed_count.load(Ordering::Relaxed), freed_before_gc + 1);

        // SHOW restores original alpha on surviving target
        let st_show = core.lock().unwrap().handle_command("SHOW");
        assert!(st_show.contains("desired=shown\n"));
        assert_eq!(rt.get_alpha(0x1000), Some(1.0));
        assert_eq!(rt.get_alpha(0x3000), Some(0.0));

        // Fail-closed SDDL + OVERLAPPED pipe server + clean interruptible shutdown
        let sd = build_fail_closed_pipe_sd();
        assert!(sd.is_some());

        let stop_flag = Arc::new(AtomicBool::new(false));
        let stop_evt = Arc::new(
            unsafe { OwnedKernelHandle::from_raw(CreateEventW(null_mut(), 1, 0, null_mut())) }
                .unwrap(),
        );
        let pipe_name = format!(r"\\.\pipe\PPHudAgentUnit_{}", unsafe {
            GetCurrentProcessId()
        });
        let srv_pipe = pipe_name.clone();
        let srv_core = core.clone();
        let srv_stop = PipeStop::from_local(stop_flag.clone(), stop_evt.clone());
        let srv = thread::spawn(move || {
            run_pipe_server_loop(
                &srv_pipe,
                |s, _| Some(srv_core.lock().unwrap().handle_command(s)),
                srv_stop,
            );
        });

        thread::sleep(Duration::from_millis(60));
        // Connect via standard std::fs OpenOptions to exercise real SDDL pipe roundtrip
        let mut f = std::fs::OpenOptions::new()
            .read(true)
            .write(true)
            .open(&pipe_name)
            .expect("connect to restricted pipe");
        use std::io::Write as _;
        f.write_all(b"HOTKEY 122 2\n").unwrap();
        f.flush().unwrap();
        let mut resp = String::new();
        f.read_to_string(&mut resp).unwrap();
        assert!(resp.contains("hotkeyVk=122\n"));
        assert!(resp.contains("hotkeyMods=2\n"));
        assert!(resp.contains("END\n"));
        drop(f);

        // Stalled client writes STATUS\n and does NOT read response; server MUST NOT hang
        // and must continue serving subsequent clients and cleanly honor stop_event.
        let mut stalled = std::fs::OpenOptions::new()
            .read(true)
            .write(true)
            .open(&pipe_name)
            .expect("connect stalled client");
        stalled.write_all(b"STATUS\n").unwrap();
        stalled.flush().unwrap();
        // Immediately connect a second normal client while `stalled` is still open and unread!
        thread::sleep(Duration::from_millis(60));
        let mut second = std::fs::OpenOptions::new()
            .read(true)
            .write(true)
            .open(&pipe_name)
            .expect("second client must not be blocked by stalled client");
        second.write_all(b"STATUS\n").unwrap();
        second.flush().unwrap();
        let mut resp2 = String::new();
        second.read_to_string(&mut resp2).unwrap();
        assert!(resp2.contains("END\n"));
        drop(second);
        // Even the stalled client can still read its buffered response cleanly after server closed its handle!
        let mut stalled_resp = String::new();
        stalled.read_to_string(&mut stalled_resp).unwrap();
        assert!(stalled_resp.contains("END\n"));
        drop(stalled);

        // Signal stop_event and verify OVERLAPPED ConnectNamedPipe exits cleanly without hanging!
        stop_flag.store(true, Ordering::Release);
        unsafe { SetEvent(stop_evt.raw()) };
        srv.join().expect("pipe server joined cleanly");

        // Drop core and confirm ALL allocated GC handles are freed (zero leaks)
        drop(core);
        assert_eq!(rt.gc_table.lock().unwrap().len(), 0);
        let allocated = rt.next_handle.load(Ordering::Relaxed) - 1;
        assert!(allocated >= 3);
        assert_eq!(rt.freed_count.load(Ordering::Relaxed), allocated);
    }

    #[test]
    fn worker_wake_state_tracks_hotkey_and_watchdog_idle_transitions() {
        let wake = Arc::new(WorkerWakeState::new(VK_F10 as i32, 0).unwrap());
        let rt = Arc::new(MockRuntime::new(GcHandleMode::Weak));
        let mut core = HudCore::new(4321, 999);
        core.set_wake_state(wake.clone());
        core.install_runtime(rt);

        assert!(!wake.wd_active.load(Ordering::Acquire));
        assert_eq!(wake.hotkey_vk.load(Ordering::Acquire), VK_F10 as i32);

        // Disabling hotkey with HUD shown allows worker to sleep INFINITE (0 wakeups/s).
        let gen0 = wake.hotkey_gen.load(Ordering::Acquire);
        let resp = core.handle_command("HOTKEY 0 0");
        assert!(resp.contains("hotkeyVk=0\n"));
        assert_eq!(wake.hotkey_vk.load(Ordering::Acquire), 0);
        assert!(!wake.wd_active.load(Ordering::Acquire));
        assert_eq!(wake.hotkey_gen.load(Ordering::Acquire), gen0 + 1);
        // Drain auto-reset wake event before testing HIDE wakeup.
        let handles = [wake.wake_event.raw()];
        unsafe { WaitForMultipleObjects(1, handles.as_ptr(), 0, 0) };

        // HIDE activates watchdog and signals wake_event immediately.
        core.handle_command("HIDE");
        assert!(wake.wd_active.load(Ordering::Acquire));
        assert_eq!(
            unsafe { WaitForMultipleObjects(1, handles.as_ptr(), 0, 0) },
            WAIT_OBJECT_0
        );

        // SHOW clears watchdog activity.
        core.handle_command("SHOW");
        assert!(!wake.wd_active.load(Ordering::Acquire));

        // Re-enabling hotkey signals wake_event immediately.
        unsafe { WaitForMultipleObjects(1, handles.as_ptr(), 0, 0) };
        core.handle_command("HOTKEY 121 0");
        assert_eq!(wake.hotkey_vk.load(Ordering::Acquire), 121);
        assert_eq!(
            unsafe { WaitForMultipleObjects(1, handles.as_ptr(), 0, 0) },
            WAIT_OBJECT_0
        );
    }
}
