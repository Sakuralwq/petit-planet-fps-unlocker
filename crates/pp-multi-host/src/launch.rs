//! Standard-edition-only launch coordination, per-child completion events.
//! Never linked into Lite. No release environment-variable overrides are accepted.
use std::ffi::c_void;
use std::fs;
use std::path::{Path, PathBuf};
use std::ptr::{null, null_mut};
use std::time::{Duration, Instant};

use pp_win32::engine::LaunchHooks;
use pp_win32::logger;
use pp_win32::util::{OwnedHandle, last_win32_error, to_wide_null};
use windows_sys::Win32::Foundation::{HANDLE, WAIT_OBJECT_0};
use windows_sys::Win32::System::Diagnostics::Debug::WriteProcessMemory;
use windows_sys::Win32::System::LibraryLoader::{GetModuleHandleW, GetProcAddress};
use windows_sys::Win32::System::Memory::{
    MEM_COMMIT, MEM_RELEASE, MEM_RESERVE, PAGE_READWRITE, VirtualAllocEx, VirtualFreeEx,
};
use windows_sys::Win32::System::Threading::{
    CreateRemoteThread, GetExitCodeThread, WaitForSingleObject,
};

pub const AGENT_DLL_NAME: &str = "PetitPlanetMultiAgent.dll";
pub const GATE_TIMEOUT: Duration = Duration::from_secs(30);
const AGENT_LOAD_TIMEOUT: Duration = Duration::from_secs(15);
const AGENT_ARM_TIMEOUT: Duration = Duration::from_secs(3);

/// Fixed, non-overridable per-process log path shared with the Rust agent.
pub fn agent_log_path(pid: u32) -> PathBuf {
    let base = std::env::var_os("ProgramData")
        .map(PathBuf::from)
        .unwrap_or_else(|| PathBuf::from(r"C:\ProgramData"));
    base.join("PetitPlanetMultiAgent")
        .join("logs")
        .join(format!("agent-{pid}.log"))
}

fn validate_agent_file(path: &Path) -> Result<(), String> {
    let meta = fs::symlink_metadata(path).map_err(|_| {
        format!(
            "未找到多开代理组件 {AGENT_DLL_NAME}。请确认它与解锁工具位于同一目录，已取消本次多开启动。"
        )
    })?;
    if meta.file_type().is_symlink() || !meta.file_type().is_file() {
        return Err(format!(
            "多开代理组件 {AGENT_DLL_NAME} 不是受信任的常规文件（拒绝符号链接/目录）。"
        ));
    }
    if meta.len() < 4096 || meta.len() > 4 * 1024 * 1024 {
        return Err(format!(
            "多开代理组件 {AGENT_DLL_NAME} 大小异常，已取消本次多开启动。"
        ));
    }
    let bytes = fs::read(path).map_err(|e| format!("读取多开代理组件失败：{e}"))?;
    if bytes.len() < 4096 || &bytes[..2] != b"MZ" {
        return Err("多开代理组件不是有效的 x64 DLL（缺少 MZ/PE 头）。".to_string());
    }
    let e_lfanew = i32::from_le_bytes([bytes[0x3c], bytes[0x3d], bytes[0x3e], bytes[0x3f]]);
    let off = usize::try_from(e_lfanew)
        .ok()
        .filter(|v| *v + 6 <= bytes.len());
    let Some(off) = off else {
        return Err("多开代理组件不是有效的 x64 DLL（PE 头损坏）。".to_string());
    };
    if &bytes[off..off + 4] != b"PE\0\0"
        || u16::from_le_bytes([bytes[off + 4], bytes[off + 5]]) != 0x8664
    {
        return Err("多开代理组件架构不匹配（需要 x64 PE）。".to_string());
    }
    Ok(())
}

/// Locate and validate the agent shipped beside the current unlocker executable.
/// Release builds intentionally provide no environment/path override.
pub fn resolve_agent_dll() -> Result<PathBuf, String> {
    let exe = std::env::current_exe()
        .map_err(|e| format!("无法定位多开代理组件：读取当前程序路径失败（{e}）。"))?;
    let exe = fs::canonicalize(&exe).unwrap_or(exe);
    let Some(dir) = exe.parent() else {
        return Err("无法定位多开代理组件：当前程序目录无效。".to_string());
    };
    resolve_agent_in(dir)
}

fn resolve_agent_in(dir: &Path) -> Result<PathBuf, String> {
    let candidate = dir.join(AGENT_DLL_NAME);
    validate_agent_file(&candidate)?;
    // Reject a sibling path that resolves somewhere else (reparse/junction tricks).
    let canon_dir = fs::canonicalize(dir).map_err(|e| format!("无法确认程序目录：{e}"))?;
    let real = fs::canonicalize(&candidate)
        .map_err(|_| format!("无法确认多开代理组件路径：{AGENT_DLL_NAME}。"))?;
    if real.parent() != Some(canon_dir.as_path()) {
        return Err(format!(
            "多开代理组件 {AGENT_DLL_NAME} 的真实路径不在解锁工具目录，已拒绝加载。"
        ));
    }
    Ok(real)
}

// Process creation time + PID bind the result to the exact child. A pre-existing
// object is a conflict, never evidence of success. No file I/O in the wait loop.
#[derive(Debug, Clone, Copy, PartialEq, Eq)]
enum CleanupOutcome {
    Ok,
    Failed,
    NotUnregistered,
}

#[derive(Debug)]
struct Health {
    armed: OwnedHandle,
    ready: OwnedHandle,
    failed: OwnedHandle,
    cleanup_ok: OwnedHandle,
    cleanup_failed: OwnedHandle,
    cleanup_notrun: OwnedHandle,
}
impl Health {
    fn create(pid: u32, process: HANDLE) -> Result<Self, String> {
        use windows_sys::Win32::System::Threading::CreateEventW;
        let created = pp_win32::discovery::get_process_creation_time(process)
            .map_err(|e| format!("无法核实进程创建时间 ({e})"))?;
        let event = |tag: &str| -> Result<OwnedHandle, String> {
            let name = to_wide_null(&format!(r"Local\PP.Health.1.{pid}.{created}.{tag}"));
            let raw = unsafe { CreateEventW(null(), 1, 0, name.as_ptr()) };
            let err = last_win32_error();
            let h =
                OwnedHandle::from_raw(raw).ok_or_else(|| format!("无法创建会话事件 ({err})"))?;
            if err == 183 {
                return Err("会话事件冲突，已取消启动。".into());
            }
            Ok(h)
        };
        Ok(Self {
            armed: event("armed")?,
            ready: event("ready")?,
            failed: event("failed")?,
            cleanup_ok: event("cleanup-ok")?,
            cleanup_failed: event("cleanup-failed")?,
            cleanup_notrun: event("cleanup-notrun")?,
        })
    }

    /// Distinguishes three component cleanup outcomes: unregister succeeded, unregister returned
    /// a negative NTSTATUS, or unregister never ran (registration failure / early return). Only
    /// the first may be described to the user as confirmed cleanup. Used before termination.
    fn confirm_cleanup(&self, process: HANDLE, cancel: &dyn Fn() -> bool) -> String {
        match self.wait_cleanup(process, Duration::from_millis(1200), cancel) {
            Ok(CleanupOutcome::Ok) => {
                "；组件已确认注销清理完成，宿主将终止子进程。".to_string()
            }
            Ok(CleanupOutcome::Failed) => "；组件报告注销返回失败状态（LdrUnregisterDllNotification < 0），宿主未确认清理安全，将终止子进程。".to_string(),
            Ok(CleanupOutcome::NotUnregistered) => "；组件未执行注销（注册失败或未注册），宿主未确认清理安全，将终止子进程。".to_string(),
            Err(e) => format!("；宿主未确认组件注销结果（{e}），将终止子进程。"),
        }
    }

    fn wait_cleanup(
        &self,
        process: HANDLE,
        timeout: Duration,
        cancel: &dyn Fn() -> bool,
    ) -> Result<CleanupOutcome, String> {
        use windows_sys::Win32::System::Threading::WaitForMultipleObjects;
        let handles = [
            process,
            self.cleanup_ok.raw(),
            self.cleanup_failed.raw(),
            self.cleanup_notrun.raw(),
        ];
        let start = Instant::now();
        loop {
            if cancel() {
                return Err("已取消启动".into());
            }
            let Some(left) = timeout.checked_sub(start.elapsed()) else {
                return Err("等待清理事件超时".into());
            };
            let wait = unsafe {
                WaitForMultipleObjects(4, handles.as_ptr(), 0, left.as_millis().clamp(1, 50) as u32)
            };
            match wait {
                258 => continue,
                u32::MAX => {
                    return Err(format!(
                        "WaitForMultipleObjects failed ({})",
                        last_win32_error()
                    ));
                }
                0 => return Err("游戏进程已退出".into()),
                1 => return Ok(CleanupOutcome::Ok),
                2 => return Ok(CleanupOutcome::Failed),
                3 => return Ok(CleanupOutcome::NotUnregistered),
                _ => return Err("清理事件状态未知".into()),
            }
        }
    }

    fn wait(
        &self,
        process: HANDLE,
        ready: bool,
        timeout: Duration,
        cancel: &dyn Fn() -> bool,
    ) -> Result<(), String> {
        use windows_sys::Win32::System::Threading::WaitForMultipleObjects;
        let goal = if ready {
            self.ready.raw()
        } else {
            self.armed.raw()
        };
        let handles = [process, self.failed.raw(), goal];
        let start = Instant::now();
        loop {
            if cancel() {
                return Err("已取消启动。".into());
            }
            let Some(left) = timeout.checked_sub(start.elapsed()) else {
                return Err("多开组件初始化超时。".into());
            };
            let wait = unsafe {
                WaitForMultipleObjects(3, handles.as_ptr(), 0, left.as_millis().clamp(1, 80) as u32)
            };
            match wait {
                258 => continue,
                u32::MAX => return Err(format!("等待失败 ({})", last_win32_error())),
                2 if !cancel()
                    && start.elapsed() < timeout
                    && unsafe { WaitForMultipleObjects(2, handles.as_ptr(), 0, 0) } == 258 =>
                {
                    return Ok(());
                }
                0 => return Err("游戏进程提前退出。".into()),
                _ => return Err("无法确认本次启动状态。".into()),
            }
        }
    }
}

#[derive(Debug)]
pub struct MultiLaunchHook {
    dll: PathBuf,
    health: std::sync::OnceLock<Health>,
}

impl MultiLaunchHook {
    pub fn new() -> Result<Self, String> {
        Ok(Self {
            dll: resolve_agent_dll()?,
            health: Default::default(),
        })
    }
}

impl LaunchHooks for MultiLaunchHook {
    fn allow_existing_instance(&self) -> bool {
        true
    }

    fn allow_display_changes(&self) -> bool {
        // Multi sessions never own shared desktop/refresh/window-priority mutations.
        false
    }

    fn prepare_suspended(
        &self,
        process: HANDLE,
        pid: u32,
        cancelled: &dyn Fn() -> bool,
    ) -> Result<(), String> {
        if cancelled() {
            return Err("已取消多开启动（注入前）。".to_string());
        }
        let health = Health::create(pid, process)?;
        self.health.set(health).map_err(|_| "会话已使用。")?;
        inject_agent_suspended(process, &self.dll, cancelled)?;
        let health = self.health.get().ok_or("会话状态缺失。")?;
        health
            .wait(process, false, AGENT_ARM_TIMEOUT, cancelled)
            .map_err(|e| format!("{e}{}", health.confirm_cleanup(process, cancelled)))
    }

    fn after_resume(
        &self,
        process: HANDLE,
        pid: u32,
        cancelled: &dyn Fn() -> bool,
    ) -> Result<(), String> {
        let health = self.health.get().ok_or("会话状态缺失。")?;
        let result = health.wait(process, true, GATE_TIMEOUT, cancelled);
        match result {
            Ok(()) => {
                logger::log_info(
                    "MultiInstance",
                    &format!(
                        "Multi-instance gate passed for PID {pid}: agent confirmed guard-event isolated (err=0)."
                    ),
                );
                Ok(())
            }
            Err(message) => Err(format!(
                "{message}{}",
                health.confirm_cleanup(process, cancelled)
            )),
        }
    }
}

fn inject_agent_suspended(
    process: HANDLE,
    dll: &Path,
    cancelled: &dyn Fn() -> bool,
) -> Result<(), String> {
    let dll_str = dll.to_string_lossy();
    let wide = to_wide_null(&dll_str);
    let byte_len = wide.len() * 2;
    // SAFETY: `process` is the live handle returned by CreateProcessW(CREATE_SUSPENDED).
    let remote = unsafe {
        VirtualAllocEx(
            process,
            null(),
            byte_len,
            MEM_COMMIT | MEM_RESERVE,
            PAGE_READWRITE,
        )
    };
    if remote.is_null() {
        let err = last_win32_error();
        return Err(format!(
            "多开代理注入失败：无法在目标进程分配参数内存（Win32 Error {err}）。"
        ));
    }
    let mut written: usize = 0;
    // SAFETY: remote is a fresh committed buffer of byte_len bytes in the target process.
    let wrote = unsafe {
        WriteProcessMemory(
            process,
            remote,
            wide.as_ptr().cast(),
            byte_len,
            &mut written,
        )
    };
    if wrote == 0 || written != byte_len {
        let err = last_win32_error();
        unsafe { VirtualFreeEx(process, remote, 0, MEM_RELEASE) };
        return Err(format!(
            "多开代理注入失败：无法写入加载路径（Win32 Error {err}）。"
        ));
    }
    let k32_name = to_wide_null("kernel32.dll");
    // SAFETY: kernel32 is loaded in every Win32 process at the same system address.
    let k32 = unsafe { GetModuleHandleW(k32_name.as_ptr()) };
    let load_lib = if k32.is_null() {
        None
    } else {
        // SAFETY: static export name lookup in the already loaded kernel32.
        unsafe { GetProcAddress(k32, c"LoadLibraryW".as_ptr().cast()) }
    };
    let Some(load_lib) = load_lib else {
        unsafe { VirtualFreeEx(process, remote, 0, MEM_RELEASE) };
        return Err("多开代理注入失败：无法解析 LoadLibraryW。".to_string());
    };
    // SAFETY: LoadLibraryW has the LPTHREAD_START_ROUTINE shape on Windows x64.
    let start_fn: unsafe extern "system" fn(*mut c_void) -> u32 =
        unsafe { std::mem::transmute(load_lib) };
    // SAFETY: Creating a remote thread in our own freshly created suspended child process.
    let raw_thread =
        unsafe { CreateRemoteThread(process, null(), 0, Some(start_fn), remote, 0, null_mut()) };
    let Some(thread) = OwnedHandle::from_raw(raw_thread) else {
        let err = last_win32_error();
        unsafe { VirtualFreeEx(process, remote, 0, MEM_RELEASE) };
        return Err(format!(
            "多开代理注入失败：无法创建远程加载线程（Win32 Error {err}）。{}",
            if err == 5 {
                "请确认解锁工具与游戏以相同的高完整性级别运行。"
            } else {
                ""
            }
        ));
    };
    let started = Instant::now();
    loop {
        if cancelled() {
            return Err("已取消多开启动（代理加载阶段）。".to_string());
        }
        // SAFETY: bounded wait on the remote thread handle we own.
        let wait = unsafe { WaitForSingleObject(thread.raw(), 50) };
        if wait == WAIT_OBJECT_0 {
            break;
        }
        if started.elapsed() > AGENT_LOAD_TIMEOUT {
            return Err("多开代理注入超时：远程 LoadLibraryW 未在 15 秒内返回。".to_string());
        }
    }
    unsafe { VirtualFreeEx(process, remote, 0, MEM_RELEASE) };
    let mut exit_code: u32 = 0;
    // SAFETY: thread handle is valid and the thread has signaled.
    let got_code = unsafe { GetExitCodeThread(thread.raw(), &mut exit_code) };
    if got_code == 0 || exit_code == 0 {
        return Err(
            "多开代理注入失败：远程 LoadLibraryW 返回空模块句柄，请确认代理 DLL 与游戏架构匹配。"
                .to_string(),
        );
    }
    Ok(())
}

#[cfg(test)]
mod tests {
    use super::*;

    // Health event names are bound to the real current PID/creation time, so tests that create
    // them must not overlap each other in the parallel test harness.
    static HEALTH_TEST_LOCK: std::sync::Mutex<()> = std::sync::Mutex::new(());

    #[test]
    fn health_is_per_session_failures_override_success() {
        let _guard = HEALTH_TEST_LOCK.lock().unwrap_or_else(|e| e.into_inner());
        use windows_sys::Win32::System::Threading::{
            OpenProcess, PROCESS_QUERY_LIMITED_INFORMATION, PROCESS_SYNCHRONIZE, SetEvent,
        };
        let pid = std::process::id();
        let handle = OwnedHandle::from_raw(unsafe {
            OpenProcess(
                PROCESS_QUERY_LIMITED_INFORMATION | PROCESS_SYNCHRONIZE,
                0,
                pid,
            )
        })
        .unwrap();
        let p = handle.raw();
        let h = Health::create(pid, p).unwrap();
        assert!(Health::create(pid, p).is_err());
        let timeout = Duration::from_millis(20);
        assert!(h.wait(p, true, timeout, &|| false).is_err());
        unsafe {
            SetEvent(h.armed.raw());
            SetEvent(h.ready.raw());
        }
        h.wait(p, false, timeout, &|| false).unwrap();
        assert!(h.wait(p, true, timeout, &|| false).is_ok());
        assert!(h.wait(p, true, timeout, &|| true).is_err());
        unsafe {
            SetEvent(h.failed.raw());
        }
        assert!(h.wait(p, true, timeout, &|| false).is_err());
        drop(h);
        let h = Health::create(pid, p).unwrap();
        assert!(h.wait(p, true, timeout, &|| false).is_err());
        assert!(
            h.wait_cleanup(p, Duration::from_millis(20), &|| false)
                .is_err()
        );
        unsafe { SetEvent(h.cleanup_failed.raw()) };
        assert_eq!(
            h.wait_cleanup(p, Duration::from_millis(100), &|| false),
            Ok(CleanupOutcome::Failed)
        );
        let msg = h.confirm_cleanup(p, &|| false);
        assert!(msg.contains("失败状态"), "{msg}");
        drop(h);
        let h = Health::create(pid, p).unwrap();
        unsafe { SetEvent(h.cleanup_ok.raw()) };
        assert_eq!(
            h.wait_cleanup(p, Duration::from_millis(100), &|| false),
            Ok(CleanupOutcome::Ok)
        );
        let msg = h.confirm_cleanup(p, &|| false);
        assert!(msg.contains("已确认注销清理完成"), "{msg}");
    }

    #[test]
    fn default_log_path_is_fixed_per_pid_and_ignores_legacy_overrides() {
        // Even if legacy lab variables are present in the environment, release path resolution
        // must ignore them completely (the override code no longer exists in the binary).
        let old_dir = std::env::var_os("PP_MULTI_AGENT_LOG_DIR");
        let old_file = std::env::var_os("PP_MULTI_AGENT_LOG");
        // SAFETY: this unit test is the only one in this crate touching these variables.
        unsafe {
            std::env::set_var("PP_MULTI_AGENT_LOG_DIR", r"C:\untrusted-log-dir");
            std::env::set_var("PP_MULTI_AGENT_LOG", r"C:\untrusted-file.log");
        }
        let p = agent_log_path(4242);
        assert!(p.ends_with(r"PetitPlanetMultiAgent\logs\agent-4242.log"));
        assert!(!p.to_string_lossy().contains("PP_MULTI_AGENT"));
        assert!(!p.to_string_lossy().contains("untrusted"));
        // SAFETY: restore the test process environment.
        unsafe {
            match old_dir {
                Some(v) => std::env::set_var("PP_MULTI_AGENT_LOG_DIR", v),
                None => std::env::remove_var("PP_MULTI_AGENT_LOG_DIR"),
            }
            match old_file {
                Some(v) => std::env::set_var("PP_MULTI_AGENT_LOG", v),
                None => std::env::remove_var("PP_MULTI_AGENT_LOG"),
            }
        }
    }

    #[test]
    fn agent_validation_rejects_missing_and_non_pe_files() {
        let dir = std::env::temp_dir().join(format!("pp-multi-host-test-{}", std::process::id()));
        let _ = fs::remove_dir_all(&dir);
        fs::create_dir_all(&dir).unwrap();
        assert!(resolve_agent_in(&dir).is_err());
        fs::write(dir.join(AGENT_DLL_NAME), b"not a dll").unwrap();
        assert!(resolve_agent_in(&dir).is_err());
        fs::write(dir.join(AGENT_DLL_NAME), vec![0u8; 8192]).unwrap();
        assert!(resolve_agent_in(&dir).is_err());
        let _ = fs::remove_dir_all(&dir);
    }

    #[test]
    fn multi_hook_never_claims_shared_display_ownership() {
        let hook = MultiLaunchHook {
            dll: PathBuf::from("unused-for-policy-check"),
            health: Default::default(),
        };
        assert!(hook.allow_existing_instance());
        assert!(!hook.allow_display_changes());
    }

    #[test]
    fn v5_f8_host_cleanup_wording_matches_three_component_states() {
        let _guard = HEALTH_TEST_LOCK.lock().unwrap_or_else(|e| e.into_inner());
        use windows_sys::Win32::System::Threading::{
            OpenProcess, PROCESS_QUERY_LIMITED_INFORMATION, PROCESS_SYNCHRONIZE, SetEvent,
        };
        let pid = std::process::id();
        let handle = OwnedHandle::from_raw(unsafe {
            OpenProcess(
                PROCESS_QUERY_LIMITED_INFORMATION | PROCESS_SYNCHRONIZE,
                0,
                pid,
            )
        })
        .unwrap();
        let p = handle.raw();
        let h = Health::create(pid, p).unwrap();
        // Never unregistered / registration failed: distinct event, never reported as confirmed.
        unsafe { SetEvent(h.cleanup_notrun.raw()) };
        assert_eq!(
            h.wait_cleanup(p, Duration::from_millis(100), &|| false),
            Ok(CleanupOutcome::NotUnregistered)
        );
        let msg = h.confirm_cleanup(p, &|| false);
        assert!(msg.contains("未执行注销"), "{msg}");
        assert!(!msg.contains("已确认注销清理完成"), "{msg}");
        drop(h);
        let h = Health::create(pid, p).unwrap();
        unsafe { SetEvent(h.cleanup_failed.raw()) };
        assert_eq!(
            h.wait_cleanup(p, Duration::from_millis(100), &|| false),
            Ok(CleanupOutcome::Failed)
        );
        let msg = h.confirm_cleanup(p, &|| false);
        assert!(msg.contains("注销返回失败状态"), "{msg}");
        assert!(!msg.contains("已确认注销清理完成"), "{msg}");
        drop(h);
        let h = Health::create(pid, p).unwrap();
        unsafe { SetEvent(h.cleanup_ok.raw()) };
        assert_eq!(
            h.wait_cleanup(p, Duration::from_millis(100), &|| false),
            Ok(CleanupOutcome::Ok)
        );
        let msg = h.confirm_cleanup(p, &|| false);
        assert!(msg.contains("已确认注销清理完成"), "{msg}");
    }
}
