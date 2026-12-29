use std::ffi::c_void;
use std::path::{Path, PathBuf};
use std::ptr::null_mut;
use std::sync::{Arc, Mutex, OnceLock};

use windows_sys::Win32::Foundation::{ERROR_ALREADY_EXISTS, HANDLE, INVALID_HANDLE_VALUE};
use windows_sys::Win32::System::Threading::{
    CreateEventW, CreateMutexW, INFINITE, RegisterWaitForSingleObject, ReleaseMutex, SetEvent,
    UnregisterWaitEx, WT_EXECUTEDEFAULT,
};

use crate::crypto::{format_hex_dashed, sha256_bytes};
use crate::logger;
use crate::util::{OwnedHandle, last_win32_error, normalize_full_path, to_wide_null};

pub const APP_FOLDER_NAME: &str = "PetitPlanetFpsUnlocker";
pub const CONFIG_FILE_NAME: &str = "config.ini";
pub const GATE_FAILURE_MESSAGE: &str = "无法确认或唤醒已有实例，请检查系统托盘及两次启动的权限。";

struct LifetimeState {
    offline: bool,
    test_root: Option<PathBuf>,
}

fn state() -> &'static Mutex<LifetimeState> {
    static STATE: OnceLock<Mutex<LifetimeState>> = OnceLock::new();
    STATE.get_or_init(|| {
        Mutex::new(LifetimeState {
            offline: false,
            test_root: None,
        })
    })
}

pub fn init_from_args() {
    let offline = std::env::args().any(|a| a == "--offline-ui-test");
    if offline {
        let root = std::env::temp_dir().join("PP-UI-103");
        isolate(&root, true);
    }
}

pub fn isolate(root: &Path, offline: bool) {
    let full = normalize_full_path(root);
    let _ = std::fs::create_dir_all(&full);
    let mut s = state().lock().unwrap_or_else(|e| e.into_inner());
    s.offline = offline;
    s.test_root = Some(full.clone());
    drop(s);
    logger::set_log_file_path_for_testing(Some(full.join("diagnostics.log")));
}

pub fn reset_isolation_for_test() {
    let mut s = state().lock().unwrap_or_else(|e| e.into_inner());
    s.offline = false;
    s.test_root = None;
    drop(s);
    logger::set_log_file_path_for_testing(None);
}

pub fn is_offline() -> bool {
    state().lock().unwrap_or_else(|e| e.into_inner()).offline
}

pub fn is_isolated() -> bool {
    state()
        .lock()
        .unwrap_or_else(|e| e.into_inner())
        .test_root
        .is_some()
}

pub fn test_root() -> Option<PathBuf> {
    state()
        .lock()
        .unwrap_or_else(|e| e.into_inner())
        .test_root
        .clone()
}

pub fn exe_dir() -> PathBuf {
    std::env::current_exe()
        .ok()
        .and_then(|p| p.parent().map(|d| d.to_path_buf()))
        .unwrap_or_else(|| PathBuf::from("."))
}

pub fn default_config_file_path() -> PathBuf {
    if let Some(root) = test_root() {
        root.join(CONFIG_FILE_NAME)
    } else {
        exe_dir().join(CONFIG_FILE_NAME)
    }
}

pub fn local_app_data_dir() -> Result<PathBuf, std::io::Error> {
    if let Some(root) = test_root() {
        return Ok(root.join("shared"));
    }
    let base = std::env::var("LOCALAPPDATA")
        .ok()
        .filter(|s| !s.trim().is_empty())
        .ok_or_else(|| std::io::Error::other("无法确定当前用户的配置目录。"))?;
    Ok(PathBuf::from(base).join(APP_FOLDER_NAME))
}

pub fn local_app_data_config_path() -> Result<PathBuf, std::io::Error> {
    Ok(local_app_data_dir()?.join(CONFIG_FILE_NAME))
}

struct WaitContext {
    callback: Mutex<Option<Box<dyn Fn() + Send + Sync>>>,
    // If unregister fails, Windows may still reference the event and context.
    _event: Arc<OwnedHandle>,
}

struct WaitRegistration {
    wait_handle: HANDLE,
    callback_box: *mut WaitContext,
}

// SAFETY: `wait_handle` is a Win32 thread-pool wait registration owned exclusively by `SingleInstanceGate`,
// and `callback_box` is freed strictly after `UnregisterWaitEx(..., INVALID_HANDLE_VALUE)` guarantees
// zero callbacks remain in flight.
unsafe impl Send for WaitRegistration {}

unsafe extern "system" fn activate_wait_callback(ctx: *mut c_void, timer_or_wait_fired: u8) {
    if timer_or_wait_fired != 0 || ctx.is_null() {
        return;
    }
    // SAFETY: only a successful synchronous unregister frees this context.
    let ctx = unsafe { &*ctx.cast::<WaitContext>() };
    let guard = ctx.callback.lock().unwrap_or_else(|e| e.into_inner());
    if let Some(cb) = guard.as_ref() {
        let _ = std::panic::catch_unwind(std::panic::AssertUnwindSafe(cb));
    }
}

pub struct SingleInstanceGate {
    mutex: Option<OwnedHandle>,
    activate: Option<Arc<OwnedHandle>>,
    wait_reg: Option<WaitRegistration>,
    is_owner: bool,
}

impl SingleInstanceGate {
    pub fn acquire() -> (Option<Self>, bool) {
        let mut name = String::from("PetitPlanetFpsUnlocker_SingleInstance_Mutex");
        if is_isolated()
            && let Ok(cfg_path) = local_app_data_config_path()
        {
            let upper = cfg_path.to_string_lossy().to_uppercase();
            if let Ok(digest) = sha256_bytes(upper.as_bytes()) {
                name.push_str("_ui_");
                name.push_str(&format_hex_dashed(&digest));
            }
        }

        let evt_name = to_wide_null(&format!("{name}_Activate"));
        let mtx_name = to_wide_null(&name);

        // SAFETY: Standard Win32 named auto-reset event & named mutex creation with valid UTF-16 names.
        let (activate, new_event) = unsafe {
            let h = CreateEventW(null_mut(), 0, 0, evt_name.as_ptr());
            let err = last_win32_error();
            let Some(owned) = OwnedHandle::from_raw(h) else {
                return (None, false);
            };
            (owned, err as u32 != ERROR_ALREADY_EXISTS)
        };

        // SAFETY: Standard Win32 named mutex creation with initial ownership requested.
        let (mutex, owner) = unsafe {
            let h = CreateMutexW(null_mut(), 1, mtx_name.as_ptr());
            let err = last_win32_error();
            let Some(owned) = OwnedHandle::from_raw(h) else {
                return (None, false);
            };
            (owned, err as u32 != ERROR_ALREADY_EXISTS)
        };

        if !owner {
            // Release non-owner mutex handle immediately (before any duplicate-instance UI)
            // so closing the owner is never kept alive by a lingering non-owner handle.
            drop(mutex);
            if new_event {
                return (None, false);
            }
            // SAFETY: Signaling existing instance's activation event.
            let ok = unsafe { SetEvent(activate.raw()) != 0 };
            if !ok {
                return (None, false);
            }
            return (
                Some(Self {
                    mutex: None,
                    activate: None,
                    wait_reg: None,
                    is_owner: false,
                }),
                false,
            );
        }

        (
            Some(Self {
                mutex: Some(mutex),
                activate: Some(Arc::new(activate)),
                wait_reg: None,
                is_owner: true,
            }),
            true,
        )
    }

    pub fn is_owner(&self) -> bool {
        self.is_owner
    }

    /// Returns the raw auto-reset activation event handle so a Win32 GUI loop can wait on it
    /// directly via `MsgWaitForMultipleObjects` without spawning a background watcher thread.
    pub fn activate_raw_handle(&self) -> Option<windows_sys::Win32::Foundation::HANDLE> {
        self.activate.as_ref().map(|h| h.raw())
    }

    /// Registers a zero-dedicated-thread OS thread-pool wait on the single-instance activation event
    /// (`RegisterWaitForSingleObject`). Unregistering via `unlisten()` uses `UnregisterWaitEx` with
    /// `INVALID_HANDLE_VALUE` so any in-flight callback drains completely before freeing the closure.
    pub fn listen<F>(&mut self, on_activate: F)
    where
        F: Fn() + Send + Sync + 'static,
    {
        if !self.is_owner || self.wait_reg.is_some() {
            return;
        }
        let Some(ref activate) = self.activate else {
            return;
        };
        let boxed = Box::new(WaitContext {
            callback: Mutex::new(Some(Box::new(on_activate))),
            _event: activate.clone(),
        });
        let ctx_ptr = Box::into_raw(boxed);
        let mut wait_handle: HANDLE = null_mut();
        // SAFETY: `activate` handle outlives `wait_reg` (unregistered before `activate` drops);
        // `ctx_ptr` stays valid until `UnregisterWaitEx(wait_handle, INVALID_HANDLE_VALUE)` returns.
        let ok = unsafe {
            RegisterWaitForSingleObject(
                &mut wait_handle,
                activate.raw(),
                Some(activate_wait_callback),
                ctx_ptr.cast::<c_void>(),
                INFINITE,
                WT_EXECUTEDEFAULT,
            )
        };
        if ok != 0 && !wait_handle.is_null() {
            self.wait_reg = Some(WaitRegistration {
                wait_handle,
                callback_box: ctx_ptr,
            });
        } else {
            // SAFETY: Registration failed; reclaim closure immediately.
            unsafe {
                drop(Box::from_raw(ctx_ptr));
            }
        }
    }

    pub fn unlisten(&mut self) -> bool {
        // SAFETY: synchronous unregister drains callbacks on success.
        self.unregister_with(|h| unsafe { UnregisterWaitEx(h, INVALID_HANDLE_VALUE) != 0 })
    }

    fn unregister_with(&mut self, unregister: impl FnOnce(HANDLE) -> bool) -> bool {
        let Some(reg) = self.wait_reg.as_ref() else {
            return true;
        };
        if !unregister(reg.wait_handle) {
            // Drain the host callback even on failure. Drop retries unregister.
            // If it also fails, retain only the disabled context and event.
            let ctx = unsafe { &*reg.callback_box };
            ctx.callback
                .lock()
                .unwrap_or_else(|e| e.into_inner())
                .take();
            return false;
        }
        let reg = self.wait_reg.take().unwrap();
        // SAFETY: no callback remains in flight.
        unsafe {
            drop(Box::from_raw(reg.callback_box));
        }
        true
    }
}

impl Drop for SingleInstanceGate {
    fn drop(&mut self) {
        self.unlisten();
        if self.is_owner
            && let Some(ref m) = self.mutex
        {
            // SAFETY: We acquired initial ownership on creation.
            unsafe {
                ReleaseMutex(m.raw());
            }
        }
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    use std::sync::atomic::{AtomicU32, Ordering};
    use std::time::Duration;

    #[test]
    fn threadpool_wait_fires_and_unlistens_cleanly() {
        let dir = std::env::temp_dir().join(format!("pp-gate-{}", crate::util::random_hex_id(10)));
        isolate(&dir, true);
        let (gate_opt, owner) = SingleInstanceGate::acquire();
        assert!(owner);
        let mut gate = gate_opt.expect("owner gate");
        let hits = Arc::new(AtomicU32::new(0));
        let hits_cb = Arc::clone(&hits);
        gate.listen(move || {
            hits_cb.fetch_add(1, Ordering::AcqRel);
        });

        // Second acquire signals activation event without becoming owner
        let (dup_opt, dup_owner) = SingleInstanceGate::acquire();
        assert!(!dup_owner);
        drop(dup_opt);

        for _ in 0..40 {
            if hits.load(Ordering::Acquire) > 0 {
                break;
            }
            std::thread::sleep(Duration::from_millis(15));
        }
        assert_eq!(hits.load(Ordering::Acquire), 1);

        // Unlisten stops callbacks while keeping mutex ownership alive
        assert!(!gate.unregister_with(|_| false));
        let ctx = gate.wait_reg.as_ref().unwrap().callback_box;
        // Simulate an already queued late callback after failed unregister.
        unsafe { activate_wait_callback(ctx.cast(), 0) };
        assert_eq!(hits.load(Ordering::Acquire), 1);
        assert!(gate.unlisten());
        assert!(gate.unlisten());
        let (dup2_opt, dup2_owner) = SingleInstanceGate::acquire();
        assert!(!dup2_owner);
        drop(dup2_opt);
        std::thread::sleep(Duration::from_millis(40));
        assert_eq!(hits.load(Ordering::Acquire), 1);

        drop(gate);
        reset_isolation_for_test();
        let _ = std::fs::remove_dir_all(&dir);
    }
}
