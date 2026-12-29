//! Standard-edition-only suspended injection, log gate.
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
const MAX_GUARD_LINE_BYTES: usize = 512;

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

fn read_agent_log(pid: u32) -> Option<String> {
    fs::read_to_string(agent_log_path(pid)).ok()
}

#[derive(Debug)]
pub struct MultiLaunchHook {
    dll: PathBuf,
}

impl MultiLaunchHook {
    pub fn new() -> Result<Self, String> {
        Ok(Self {
            dll: resolve_agent_dll()?,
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
        inject_agent_suspended(process, pid, &self.dll, cancelled)
    }

    fn after_resume(
        &self,
        process: HANDLE,
        pid: u32,
        cancelled: &dyn Fn() -> bool,
    ) -> Result<(), String> {
        match wait_for_guard_isolated(pid, process, GATE_TIMEOUT, cancelled) {
            Ok(()) => {
                logger::log_info(
                    "MultiInstance",
                    &format!(
                        "Multi-instance gate passed for PID {pid}: agent confirmed guard-event isolated (err=0)."
                    ),
                );
                Ok(())
            }
            Err(message) => Err(message),
        }
    }
}

fn inject_agent_suspended(
    process: HANDLE,
    pid: u32,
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
    let marker = format!("notify-register pid={pid}");
    let arm_started = Instant::now();
    loop {
        if cancelled() {
            return Err("已取消多开启动（等待代理初始化）。".to_string());
        }
        if let Some(text) = read_agent_log(pid)
            && text.contains(&marker)
        {
            return Ok(());
        }
        if arm_started.elapsed() > AGENT_ARM_TIMEOUT {
            return Err(format!(
                "多开代理已加载但未在 {} 秒内完成初始化（缺少日志标记 {marker}）。已取消启动。",
                AGENT_ARM_TIMEOUT.as_secs()
            ));
        }
        std::thread::sleep(Duration::from_millis(15));
    }
}

/// Success gate for one exact PID. Any ERROR line, cancellation, timeout or premature exit fails.
fn wait_for_guard_isolated(
    pid: u32,
    process: HANDLE,
    timeout: Duration,
    cancelled: &dyn Fn() -> bool,
) -> Result<(), String> {
    let started = Instant::now();
    let pid_marker = format!("guard-event isolated pid={pid} ");
    let err_marker = format!("ERROR pid={pid} ");
    loop {
        if cancelled() {
            return Err("已取消多开启动（等待 guard-event isolated 门控）。".to_string());
        }
        if let Some(text) = read_agent_log(pid) {
            for line in text.lines().take(64) {
                if line.len() > MAX_GUARD_LINE_BYTES {
                    continue;
                }
                if line.starts_with(&err_marker) {
                    return Err(format!("多开代理报告失败：{line}"));
                }
                if line.starts_with(&pid_marker)
                    && line.contains("requested_present=true")
                    && line.contains("err=0")
                    && !line.contains("private_handle=0x0")
                {
                    return Ok(());
                }
            }
        }
        // SAFETY: Zero-timeout liveness check on the pinned game process handle.
        if unsafe { WaitForSingleObject(process, 0) } == WAIT_OBJECT_0 {
            return Err(
                "多开代理门控失败：游戏进程在确认 guard-event isolated 之前已退出。".to_string(),
            );
        }
        if started.elapsed() > timeout {
            return Err(format!(
                "多开代理门控超时：{} 秒内未确认 guard-event isolated（PID {pid}）。关闭结果以本批次结算为准。",
                timeout.as_secs()
            ));
        }
        std::thread::sleep(Duration::from_millis(40));
    }
}

#[cfg(test)]
mod tests {
    use super::*;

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
        };
        assert!(hook.allow_existing_instance());
        assert!(!hook.allow_display_changes());
    }
}
