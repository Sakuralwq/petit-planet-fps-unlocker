use std::path::Path;
use std::ptr::{null, null_mut};
use std::sync::Mutex;
use std::thread;
use std::time::{Duration, Instant};

use pp_core::hud_proto::{
    HudConnectionState, HudStatusSnapshot, HudVisibility, has_end_marker, parse_game_key,
};
use windows_sys::Win32::Foundation::{
    ERROR_IO_PENDING, ERROR_PIPE_BUSY, GENERIC_READ, GENERIC_WRITE, WAIT_OBJECT_0,
};
use windows_sys::Win32::Storage::FileSystem::{
    CreateFileW, FILE_FLAG_OVERLAPPED, OPEN_EXISTING, ReadFile, WriteFile,
};
use windows_sys::Win32::System::Diagnostics::Debug::WriteProcessMemory;
use windows_sys::Win32::System::Diagnostics::ToolHelp::{
    CreateToolhelp32Snapshot, MODULEENTRY32W, Module32FirstW, Module32NextW, TH32CS_SNAPMODULE,
    TH32CS_SNAPMODULE32,
};
use windows_sys::Win32::System::IO::{CancelIoEx, GetOverlappedResult, OVERLAPPED};
use windows_sys::Win32::System::LibraryLoader::{GetModuleHandleW, GetProcAddress};
use windows_sys::Win32::System::Memory::{
    MEM_COMMIT, MEM_RELEASE, MEM_RESERVE, PAGE_READWRITE, VirtualAllocEx, VirtualFreeEx,
};
use windows_sys::Win32::System::Pipes::{GetNamedPipeServerProcessId, WaitNamedPipeW};
use windows_sys::Win32::System::Threading::{
    CreateEventW, CreateRemoteThread, GetExitCodeThread, OpenProcess, PROCESS_CREATE_THREAD,
    PROCESS_QUERY_INFORMATION, PROCESS_VM_OPERATION, PROCESS_VM_READ, PROCESS_VM_WRITE,
    QueryFullProcessImageNameW, ResetEvent, WaitForSingleObject,
};

use crate::discovery;
use crate::util::{
    OwnedHandle, from_wide_slice, is_valid_x64_dll_file, last_win32_error, normalize_full_path,
    to_wide_null, wide_nul_eq_ascii_ignore_case,
};

const MAX_RESPONSE_BYTES: usize = 16 * 1024;

pub struct HudSessionManager {
    pipe_prefix: String,
    op_gate: Mutex<()>,
    state: Mutex<HudInner>,
}

struct HudInner {
    active_pid: u32,
    active_created: u64,
    session_gen: u64,
    pending_hotkey: Option<(i32, i32)>,
    connection_state: HudConnectionState,
    last_status: Option<HudStatusSnapshot>,
    last_error_key: Option<String>,
    disposed: bool,
}

impl HudInner {
    fn reset(&mut self) {
        self.session_gen = self.session_gen.wrapping_add(1);
        self.active_pid = 0;
        self.active_created = 0;
        self.pending_hotkey = None;
        self.last_status = None;
        self.connection_state = HudConnectionState::Disconnected;
        self.last_error_key = None;
    }

    fn is_current(&self, session_gen: u64, pid: u32, created: u64) -> bool {
        !self.disposed
            && self.session_gen == session_gen
            && self.active_pid == pid
            && self.active_created == created
    }
}

#[derive(Debug, Clone)]
pub struct HudManagerStateView {
    pub connection_state: HudConnectionState,
    pub active_pid: u32,
    pub active_created: u64,
    pub last_status: Option<HudStatusSnapshot>,
    pub last_error_key: Option<String>,
}

impl HudSessionManager {
    pub fn new(pipe_prefix: Option<&str>) -> Self {
        let prefix = pipe_prefix
            .filter(|s| !s.trim().is_empty())
            .unwrap_or("PetitPlanetHudAgent")
            .to_string();
        Self {
            pipe_prefix: prefix,
            op_gate: Mutex::new(()),
            state: Mutex::new(HudInner {
                active_pid: 0,
                active_created: 0,
                session_gen: 0,
                pending_hotkey: None,
                connection_state: HudConnectionState::Disconnected,
                last_status: None,
                last_error_key: None,
                disposed: false,
            }),
        }
    }

    fn pipe_name(&self, pid: u32, created: u64) -> String {
        format!(r"\\.\pipe\{}.{}.{}", self.pipe_prefix, pid, created)
    }

    pub fn sync_session_identity(&self, game_key: Option<&str>) {
        let mut s = self.state.lock().unwrap_or_else(|e| e.into_inner());
        let Some(key) = game_key else {
            if s.active_pid != 0
                || s.connection_state != HudConnectionState::Disconnected
                || s.last_status.is_some()
            {
                s.reset();
            }
            return;
        };
        let Some((pid, created)) = parse_game_key(key) else {
            if s.active_pid != 0
                || s.connection_state != HudConnectionState::Disconnected
                || s.last_status.is_some()
            {
                s.reset();
            }
            return;
        };
        if pid != s.active_pid || created != s.active_created {
            s.reset();
            s.active_pid = pid;
            s.active_created = created;
        }
    }

    /// Local disconnect only — NEVER sends SHOW or modifies the game's HUD.
    pub fn detach_local(&self) {
        let mut s = self.state.lock().unwrap_or_else(|e| e.into_inner());
        s.reset();
    }

    pub fn state_view(&self) -> HudManagerStateView {
        let s = self.state.lock().unwrap_or_else(|e| e.into_inner());
        HudManagerStateView {
            connection_state: s.connection_state,
            active_pid: s.active_pid,
            active_created: s.active_created,
            last_status: s.last_status.clone(),
            last_error_key: s.last_error_key.clone(),
        }
    }

    pub fn connect_or_sync(
        &self,
        game_key: &str,
        dll_path: &str,
        hotkey_vk: i32,
        hotkey_mods: i32,
        allow_inject: bool,
        is_cancelled: &dyn Fn() -> bool,
    ) -> bool {
        let Some((pid, created)) = parse_game_key(game_key) else {
            let mut s = self.state.lock().unwrap_or_else(|e| e.into_inner());
            s.reset();
            s.last_error_key = Some("请先启动或接管游戏会话。".to_string());
            return false;
        };
        self.sync_session_identity(Some(game_key));
        let session_gen = {
            let mut s = self.state.lock().unwrap_or_else(|e| e.into_inner());
            if s.disposed {
                return false;
            }
            s.pending_hotkey = Some((hotkey_vk, hotkey_mods));
            s.session_gen
        };

        let _op = self.op_gate.lock().unwrap_or_else(|e| e.into_inner());
        {
            let mut s = self.state.lock().unwrap_or_else(|e| e.into_inner());
            if !s.is_current(session_gen, pid, created) {
                return false;
            }
            s.connection_state = HudConnectionState::Connecting;
            s.last_error_key = None;
        }

        // Step 1: Probe existing pipe first (reconnect without double injection)
        if self.execute_command_locked(pid, created, session_gen, "STATUS", 350, true, is_cancelled)
        {
            return self.flush_pending_hotkey_locked(pid, created, session_gen, is_cancelled);
        }

        {
            let s = self.state.lock().unwrap_or_else(|e| e.into_inner());
            if !s.is_current(session_gen, pid, created)
                || s.connection_state == HudConnectionState::Error
            {
                return false;
            }
        }
        if !allow_inject {
            let mut s = self.state.lock().unwrap_or_else(|e| e.into_inner());
            if s.is_current(session_gen, pid, created) {
                s.connection_state = HudConnectionState::Disconnected;
                s.last_error_key = Some("未检测到已连接的 HUD 模块。".to_string());
            }
            return false;
        }

        // Step 2: Validate x64 DLL & explicit opt-in injection into verified session
        if dll_path.trim().is_empty() || !is_valid_x64_dll_file(Path::new(dll_path)) {
            let mut s = self.state.lock().unwrap_or_else(|e| e.into_inner());
            if s.is_current(session_gen, pid, created) {
                s.connection_state = HudConnectionState::Error;
                s.last_error_key =
                    Some("缺少有效的 PetitPlanetHudAgent.dll，无法连接游戏界面。".to_string());
            }
            return false;
        }

        let (inject_res, win32) = inject_verified_process(pid, created, dll_path);
        {
            let mut s = self.state.lock().unwrap_or_else(|e| e.into_inner());
            if !s.is_current(session_gen, pid, created) {
                return false;
            }
            if inject_res == 5 || win32 == 5 {
                s.connection_state = HudConnectionState::AccessDenied;
                s.last_error_key = Some(
                    "访问被拒绝（错误码 5）。游戏权限高于当前工具，请按需手动以管理员身份运行后再试。"
                        .to_string(),
                );
                return false;
            }
            if inject_res != 0 {
                s.connection_state = HudConnectionState::Error;
                s.last_error_key = Some(
                    if inject_res == -2 {
                        "目标进程身份已变化，已取消加载 HUD 模块。"
                    } else {
                        "加载 HUD 模块失败，请检查权限与进程状态。"
                    }
                    .to_string(),
                );
                return false;
            }
        }

        // Step 3: Wait briefly for agent pipe
        for _ in 0..16 {
            if is_cancelled() {
                return false;
            }
            thread::sleep(Duration::from_millis(250));
            {
                let s = self.state.lock().unwrap_or_else(|e| e.into_inner());
                if !s.is_current(session_gen, pid, created) {
                    return false;
                }
            }
            if self.execute_command_locked(
                pid,
                created,
                session_gen,
                "STATUS",
                500,
                true,
                is_cancelled,
            ) {
                return self.flush_pending_hotkey_locked(pid, created, session_gen, is_cancelled);
            }
        }

        let mut s = self.state.lock().unwrap_or_else(|e| e.into_inner());
        if s.is_current(session_gen, pid, created) {
            s.connection_state = HudConnectionState::Error;
            s.last_error_key = Some("HUD 模块未在预期时间内响应，请重试状态同步。".to_string());
        }
        false
    }

    pub fn refresh_status(&self, is_cancelled: &dyn Fn() -> bool) -> bool {
        let (pid, created, session_gen) = {
            let mut s = self.state.lock().unwrap_or_else(|e| e.into_inner());
            if s.disposed || s.active_pid == 0 || s.active_created == 0 {
                s.reset();
                return false;
            }
            (s.active_pid, s.active_created, s.session_gen)
        };
        let _op = self.op_gate.lock().unwrap_or_else(|e| e.into_inner());
        let ok = self.execute_command_locked(
            pid,
            created,
            session_gen,
            "STATUS",
            500,
            true,
            is_cancelled,
        );
        if ok {
            let should_push = {
                let s = self.state.lock().unwrap_or_else(|e| e.into_inner());
                s.is_current(session_gen, pid, created)
                    && s.connection_state == HudConnectionState::Connected
                    && s.pending_hotkey.is_some()
            };
            if should_push {
                let _ = self.flush_pending_hotkey_locked(pid, created, session_gen, is_cancelled);
            }
        }
        ok
    }

    pub fn set_hidden(&self, hide: bool, is_cancelled: &dyn Fn() -> bool) -> bool {
        let (pid, created, session_gen) = {
            let mut s = self.state.lock().unwrap_or_else(|e| e.into_inner());
            if s.disposed
                || s.active_pid == 0
                || s.active_created == 0
                || s.connection_state != HudConnectionState::Connected
            {
                s.last_error_key = Some("请先连接有效的 HUD 会话。".to_string());
                return false;
            }
            let Some(ref snap) = s.last_status else {
                s.last_error_key = Some("当前游戏版本未通过自检，已禁止写入。".to_string());
                return false;
            };
            if !snap.self_check_ok {
                s.last_error_key = Some("当前游戏版本未通过自检，已禁止写入。".to_string());
                return false;
            }
            if hide && snap.observed == HudVisibility::Unknown {
                s.last_error_key =
                    Some("当前 HUD 状态未知，请先重新同步状态，避免盲目切换。".to_string());
                return false;
            }
            (s.active_pid, s.active_created, s.session_gen)
        };
        let _op = self.op_gate.lock().unwrap_or_else(|e| e.into_inner());
        let cmd = if hide { "HIDE" } else { "SHOW" };
        self.execute_command_locked(pid, created, session_gen, cmd, 1500, false, is_cancelled)
    }

    pub fn toggle_safe(&self, is_cancelled: &dyn Fn() -> bool) -> bool {
        let observed = {
            let mut s = self.state.lock().unwrap_or_else(|e| e.into_inner());
            if s.disposed || s.connection_state != HudConnectionState::Connected {
                s.last_error_key = Some("请先连接有效的 HUD 会话。".to_string());
                return false;
            }
            match s.last_status.as_ref() {
                Some(snap) => snap.observed,
                None => {
                    s.last_error_key = Some("请先连接有效的 HUD 会话。".to_string());
                    return false;
                }
            }
        };
        if observed == HudVisibility::Unknown {
            let mut s = self.state.lock().unwrap_or_else(|e| e.into_inner());
            s.last_error_key =
                Some("当前 HUD 状态未知，请先重新同步状态，避免盲目切换。".to_string());
            return false;
        }
        self.set_hidden(observed == HudVisibility::Shown, is_cancelled)
    }

    pub fn push_hotkey(&self, vk: i32, mods: i32, is_cancelled: &dyn Fn() -> bool) -> bool {
        let (pid, created, session_gen) = {
            let mut s = self.state.lock().unwrap_or_else(|e| e.into_inner());
            if s.disposed || s.active_pid == 0 || s.active_created == 0 {
                return false;
            }
            if s.connection_state == HudConnectionState::Initializing {
                s.pending_hotkey = Some((vk, mods));
                return true;
            }
            if s.connection_state != HudConnectionState::Connected {
                return false;
            }
            s.pending_hotkey = Some((vk, mods));
            (s.active_pid, s.active_created, s.session_gen)
        };
        let _op = self.op_gate.lock().unwrap_or_else(|e| e.into_inner());
        {
            let s = self.state.lock().unwrap_or_else(|e| e.into_inner());
            if !s.is_current(session_gen, pid, created) {
                return false;
            }
            if s.connection_state == HudConnectionState::Initializing {
                return true;
            }
            if s.connection_state != HudConnectionState::Connected {
                return false;
            }
        }
        let ok = self.execute_command_locked(
            pid,
            created,
            session_gen,
            &format!("HOTKEY {vk} {mods}"),
            800,
            false,
            is_cancelled,
        );
        if ok {
            let mut s = self.state.lock().unwrap_or_else(|e| e.into_inner());
            if s.is_current(session_gen, pid, created) && s.pending_hotkey == Some((vk, mods)) {
                s.pending_hotkey = None;
            }
        }
        ok
    }

    fn flush_pending_hotkey_locked(
        &self,
        pid: u32,
        created: u64,
        session_gen: u64,
        is_cancelled: &dyn Fn() -> bool,
    ) -> bool {
        let hk = {
            let s = self.state.lock().unwrap_or_else(|e| e.into_inner());
            if !s.is_current(session_gen, pid, created) {
                return false;
            }
            if s.connection_state != HudConnectionState::Connected {
                return true;
            }
            s.pending_hotkey
        };
        let Some((vk, mods)) = hk else {
            return true;
        };
        let ok = self.execute_command_locked(
            pid,
            created,
            session_gen,
            &format!("HOTKEY {vk} {mods}"),
            800,
            false,
            is_cancelled,
        );
        if ok {
            let mut s = self.state.lock().unwrap_or_else(|e| e.into_inner());
            if s.is_current(session_gen, pid, created) && s.pending_hotkey == Some((vk, mods)) {
                s.pending_hotkey = None;
            }
        }
        ok
    }

    #[allow(clippy::too_many_arguments)]
    fn execute_command_locked(
        &self,
        pid: u32,
        created: u64,
        session_gen: u64,
        cmd: &str,
        timeout_ms: u32,
        reset_only_if_active: bool,
        is_cancelled: &dyn Fn() -> bool,
    ) -> bool {
        let pipe = self.pipe_name(pid, created);
        match send_pipe_command_verified(&pipe, cmd, timeout_ms, Some(pid), is_cancelled) {
            Ok(raw) => {
                let mut s = self.state.lock().unwrap_or_else(|e| e.into_inner());
                if !s.is_current(session_gen, pid, created) {
                    return false;
                }
                let Some(snap) = HudStatusSnapshot::try_parse(&raw, pid, created) else {
                    s.connection_state = HudConnectionState::Error;
                    s.last_status = None;
                    s.last_error_key = Some("HUD 返回的会话身份不匹配或格式无效。".to_string());
                    return false;
                };
                apply_snapshot_locked(&mut s, snap);
                true
            }
            Err(PipeCommandError::ServerPidMismatch) => {
                let mut s = self.state.lock().unwrap_or_else(|e| e.into_inner());
                if s.is_current(session_gen, pid, created) {
                    s.connection_state = HudConnectionState::Error;
                    s.last_status = None;
                    s.last_error_key =
                        Some("HUD 管道服务端进程身份不匹配，已拒绝连接。".to_string());
                }
                false
            }
            Err(PipeCommandError::Other(_)) => {
                let mut s = self.state.lock().unwrap_or_else(|e| e.into_inner());
                if s.is_current(session_gen, pid, created)
                    && (!reset_only_if_active
                        || matches!(
                            s.connection_state,
                            HudConnectionState::Connected | HudConnectionState::Initializing
                        ))
                {
                    s.connection_state = HudConnectionState::Disconnected;
                    s.last_status = None;
                    s.last_error_key = Some("HUD 连接已断开，游戏界面保持当前状态。".to_string());
                }
                false
            }
        }
    }
}

impl Drop for HudSessionManager {
    fn drop(&mut self) {
        let mut s = self.state.lock().unwrap_or_else(|e| e.into_inner());
        s.disposed = true;
        s.reset();
    }
}

fn apply_snapshot_locked(s: &mut HudInner, snap: HudStatusSnapshot) {
    let phase = snap.phase.clone();
    let self_check_ok = snap.self_check_ok;
    let err = snap.error.clone();
    s.last_status = Some(snap);
    if phase == "initializing" {
        s.connection_state = HudConnectionState::Initializing;
        s.last_error_key = None;
    } else if phase == "error" {
        s.connection_state = HudConnectionState::Error;
        s.last_error_key = Some(format!(
            "HUD 模块报告错误（{}）。",
            if err.is_empty() { "unspecified" } else { &err }
        ));
    } else if phase == "unsupported" || !self_check_ok {
        s.connection_state = HudConnectionState::Unsupported;
        s.last_error_key = Some(format!(
            "当前游戏版本未通过 HUD 自检，已禁用写入（{}）。",
            if err.is_empty() { "unspecified" } else { &err }
        ));
    } else {
        s.connection_state = HudConnectionState::Connected;
        if err == "rewrite_limit" {
            s.last_error_key = Some("游戏持续重写 HUD 透明度，看门狗已停止自动重写。".to_string());
        } else if err == "no_targets" {
            s.last_error_key =
                Some("当前画面未识别到主 HUD 元素，请进入游戏世界后重试。".to_string());
        } else {
            s.last_error_key = None;
        }
    }
}

#[derive(Debug)]
enum PipeCommandError {
    ServerPidMismatch,
    Other(String),
}

/// Sends a line-delimited command over a local Win32 Named Pipe using OVERLAPPED I/O with strict timeout & cancellation.
pub fn send_pipe_command(
    pipe_name: &str,
    command: &str,
    timeout_ms: u32,
    is_cancelled: &dyn Fn() -> bool,
) -> Result<String, String> {
    send_pipe_command_verified(pipe_name, command, timeout_ms, None, is_cancelled).map_err(|e| {
        match e {
            PipeCommandError::ServerPidMismatch => "HUD pipe server PID mismatch.".to_string(),
            PipeCommandError::Other(msg) => msg,
        }
    })
}

fn send_pipe_command_verified(
    pipe_name: &str,
    command: &str,
    timeout_ms: u32,
    expected_server_pid: Option<u32>,
    is_cancelled: &dyn Fn() -> bool,
) -> Result<String, PipeCommandError> {
    let bounded = timeout_ms.max(250);
    let wide = to_wide_null(pipe_name);
    let mut last_err = String::from("HUD pipe unavailable.");

    for attempt in 0..2 {
        if is_cancelled() {
            return Err(PipeCommandError::Other("Cancelled".to_string()));
        }
        let deadline = Instant::now() + Duration::from_millis(bounded as u64);
        let pipe = loop {
            if is_cancelled() {
                return Err(PipeCommandError::Other("Cancelled".to_string()));
            }
            // SAFETY: Opens existing local named pipe with `FILE_FLAG_OVERLAPPED`.
            let raw = unsafe {
                CreateFileW(
                    wide.as_ptr(),
                    GENERIC_READ | GENERIC_WRITE,
                    0,
                    null(),
                    OPEN_EXISTING,
                    FILE_FLAG_OVERLAPPED,
                    null_mut(),
                )
            };
            if let Some(h) = OwnedHandle::from_raw(raw) {
                break Some(h);
            }
            let err = last_win32_error() as u32;
            if err != ERROR_PIPE_BUSY {
                last_err = format!("CreateFileW pipe error {err}");
                break None;
            }
            let rem = deadline.saturating_duration_since(Instant::now());
            if rem.is_zero() {
                last_err = "HUD pipe timed out.".to_string();
                break None;
            }
            let wait_slice = rem.as_millis().min(100) as u32;
            // SAFETY: Bounded wait for busy named pipe instance.
            unsafe {
                WaitNamedPipeW(wide.as_ptr(), wait_slice);
            }
        };

        let Some(pipe) = pipe else {
            if attempt == 0 {
                thread::sleep(Duration::from_millis(50));
                continue;
            }
            return Err(PipeCommandError::Other(last_err));
        };

        // Defense-in-depth (R1-D10): verify the kernel-reported pipe server PID matches the
        // target game session BEFORE writing any command bytes, preventing same-user pipe squatting.
        if let Some(expected_pid) = expected_server_pid {
            let mut server_pid: u32 = 0;
            // SAFETY: `pipe` is a valid named pipe handle; `server_pid` is a valid out pointer.
            let ok = unsafe { GetNamedPipeServerProcessId(pipe.raw(), &mut server_pid) };
            if ok == 0 || server_pid != expected_pid {
                return Err(PipeCommandError::ServerPidMismatch);
            }
        }

        // SAFETY: Unnamed manual-reset event for OVERLAPPED pipe I/O.
        let Some(io_evt) =
            (unsafe { OwnedHandle::from_raw(CreateEventW(null_mut(), 1, 0, null_mut())) })
        else {
            return Err(PipeCommandError::Other("CreateEventW failed".to_string()));
        };

        let payload = format!("{}\n", command.trim());
        let write_ok = overlapped_write(&pipe, &io_evt, payload.as_bytes(), deadline, is_cancelled);
        if let Err(e) = write_ok {
            last_err = e;
            if attempt == 0 {
                thread::sleep(Duration::from_millis(50));
                continue;
            }
            return Err(PipeCommandError::Other(last_err));
        }

        let mut resp = Vec::with_capacity(1024);
        let mut chunk = [0u8; 1024];
        let mut read_failed = None;
        while resp.len() < MAX_RESPONSE_BYTES {
            let max_chunk = chunk.len().min(MAX_RESPONSE_BYTES - resp.len());
            match overlapped_read(
                &pipe,
                &io_evt,
                &mut chunk[..max_chunk],
                deadline,
                is_cancelled,
            ) {
                Ok(0) => break,
                Ok(n) => {
                    resp.extend_from_slice(&chunk[..n]);
                    if has_end_marker(&resp) {
                        return String::from_utf8(resp).map_err(|_| {
                            PipeCommandError::Other("Invalid UTF-8 HUD response".into())
                        });
                    }
                }
                Err(e) => {
                    read_failed = Some(e);
                    break;
                }
            }
        }
        if let Some(e) = read_failed {
            last_err = e;
            if attempt == 0 {
                thread::sleep(Duration::from_millis(50));
                continue;
            }
            return Err(PipeCommandError::Other(last_err));
        }
        return Err(PipeCommandError::Other("Incomplete HUD response".into()));
    }
    Err(PipeCommandError::Other(last_err))
}

fn overlapped_write(
    pipe: &OwnedHandle,
    evt: &OwnedHandle,
    mut data: &[u8],
    deadline: Instant,
    is_cancelled: &dyn Fn() -> bool,
) -> Result<(), String> {
    while !data.is_empty() {
        unsafe { ResetEvent(evt.raw()) };
        let mut ov: OVERLAPPED = unsafe { std::mem::zeroed() };
        ov.hEvent = evt.raw();
        let mut written: u32 = 0;
        // SAFETY: `ov` stays pinned on stack until I/O finishes or is cancelled via `CancelIoEx`.
        let ok = unsafe {
            WriteFile(
                pipe.raw(),
                data.as_ptr(),
                data.len() as u32,
                &mut written,
                &mut ov,
            )
        };
        if ok != 0 {
            let n = written as usize;
            if n == 0 {
                return Err("WriteFile wrote 0 bytes".to_string());
            }
            data = &data[n..];
            continue;
        }
        let err = last_win32_error() as u32;
        if err != ERROR_IO_PENDING {
            return Err(format!("WriteFile error {err}"));
        }
        let n = wait_overlapped(pipe, evt, &mut ov, deadline, is_cancelled)?;
        if n == 0 {
            return Err("WriteFile completed with 0 bytes".to_string());
        }
        data = &data[n..];
    }
    Ok(())
}

fn overlapped_read(
    pipe: &OwnedHandle,
    evt: &OwnedHandle,
    buf: &mut [u8],
    deadline: Instant,
    is_cancelled: &dyn Fn() -> bool,
) -> Result<usize, String> {
    unsafe { ResetEvent(evt.raw()) };
    let mut ov: OVERLAPPED = unsafe { std::mem::zeroed() };
    ov.hEvent = evt.raw();
    let mut read_n: u32 = 0;
    // SAFETY: `ov` and `buf` stay alive until completion or `CancelIoEx` + wait finishes.
    let ok = unsafe {
        ReadFile(
            pipe.raw(),
            buf.as_mut_ptr(),
            buf.len() as u32,
            &mut read_n,
            &mut ov,
        )
    };
    if ok != 0 {
        return Ok(read_n as usize);
    }
    let err = last_win32_error() as u32;
    if err != ERROR_IO_PENDING {
        if err == 109 || err == 233 {
            // ERROR_BROKEN_PIPE / ERROR_PIPE_NOT_CONNECTED: EOF
            return Ok(0);
        }
        return Err(format!("ReadFile error {err}"));
    }
    wait_overlapped(pipe, evt, &mut ov, deadline, is_cancelled)
}

fn wait_overlapped(
    pipe: &OwnedHandle,
    evt: &OwnedHandle,
    ov: &mut OVERLAPPED,
    deadline: Instant,
    is_cancelled: &dyn Fn() -> bool,
) -> Result<usize, String> {
    loop {
        if is_cancelled() {
            unsafe {
                CancelIoEx(pipe.raw(), ov);
                let mut dummy: u32 = 0;
                GetOverlappedResult(pipe.raw(), ov, &mut dummy, 1);
            }
            return Err("Cancelled".to_string());
        }
        let rem = deadline.saturating_duration_since(Instant::now());
        if rem.is_zero() {
            unsafe {
                CancelIoEx(pipe.raw(), ov);
                let mut dummy: u32 = 0;
                GetOverlappedResult(pipe.raw(), ov, &mut dummy, 1);
            }
            return Err("HUD pipe timed out.".to_string());
        }
        let slice = rem.as_millis().min(50) as u32;
        let w = unsafe { WaitForSingleObject(evt.raw(), slice) };
        if w == WAIT_OBJECT_0 {
            let mut transferred: u32 = 0;
            let ok = unsafe { GetOverlappedResult(pipe.raw(), ov, &mut transferred, 0) };
            if ok != 0 {
                return Ok(transferred as usize);
            }
            let err = last_win32_error();
            if err == 109 || err == 233 {
                return Ok(0);
            }
            return Err(format!("GetOverlappedResult error {err}"));
        }
    }
}

fn is_module_loaded(pid: u32, file_name: &str) -> bool {
    let raw = unsafe { CreateToolhelp32Snapshot(TH32CS_SNAPMODULE | TH32CS_SNAPMODULE32, pid) };
    let Some(snap) = OwnedHandle::from_raw(raw) else {
        return false;
    };
    let mut me: MODULEENTRY32W = unsafe { std::mem::zeroed() };
    me.dwSize = std::mem::size_of::<MODULEENTRY32W>() as u32;
    if unsafe { Module32FirstW(snap.raw(), &mut me) } == 0 {
        return false;
    }
    loop {
        if wide_nul_eq_ascii_ignore_case(&me.szModule, file_name) {
            return true;
        }
        if unsafe { Module32NextW(snap.raw(), &mut me) } == 0 {
            return false;
        }
    }
}

fn inject_verified_process(pid: u32, expected_created: u64, dll_path: &str) -> (i32, i32) {
    let access = PROCESS_CREATE_THREAD
        | PROCESS_VM_OPERATION
        | PROCESS_VM_READ
        | PROCESS_VM_WRITE
        | PROCESS_QUERY_INFORMATION;
    // SAFETY: Explicit opt-in Main-only injection into verified target PID.
    let raw = unsafe { OpenProcess(access, 0, pid) };
    let Some(proc_h) = OwnedHandle::from_raw(raw) else {
        let err = last_win32_error();
        return (if err == 5 { 5 } else { -1 }, err);
    };

    let Ok(created) = discovery::get_process_creation_time(proc_h.raw()) else {
        return (-2, last_win32_error());
    };
    if (created as u64) != expected_created {
        return (-2, 0);
    }

    let mut image_buf = [0u16; 1024];
    let mut cap = image_buf.len() as u32;
    if unsafe { QueryFullProcessImageNameW(proc_h.raw(), 0, image_buf.as_mut_ptr(), &mut cap) } == 0
    {
        return (-2, last_win32_error());
    }
    let img_str = from_wide_slice(&image_buf[..cap as usize]);
    let exe_name = Path::new(&img_str)
        .file_name()
        .and_then(|s| s.to_str())
        .unwrap_or("");
    if !exe_name.eq_ignore_ascii_case(pp_core::DEFAULT_GAME_EXE_NAME) {
        return (-2, 0);
    }

    let full_dll = normalize_full_path(Path::new(dll_path))
        .to_string_lossy()
        .into_owned();
    let wide = to_wide_null(&full_dll);
    let byte_len = wide.len() * 2;

    // SAFETY: Allocate remote buffer for DLL path string.
    let remote = unsafe {
        VirtualAllocEx(
            proc_h.raw(),
            null(),
            byte_len,
            MEM_COMMIT | MEM_RESERVE,
            PAGE_READWRITE,
        )
    };
    if remote.is_null() {
        let err = last_win32_error();
        return (if err == 5 { 5 } else { -3 }, err);
    }

    let mut written: usize = 0;
    let w_ok = unsafe {
        WriteProcessMemory(
            proc_h.raw(),
            remote,
            wide.as_ptr().cast(),
            byte_len,
            &mut written,
        )
    };
    if w_ok == 0 || written != byte_len {
        let err = last_win32_error();
        unsafe { VirtualFreeEx(proc_h.raw(), remote, 0, MEM_RELEASE) };
        return (if err == 5 { 5 } else { -4 }, err);
    }

    let k32_name = to_wide_null("kernel32.dll");
    let load_lib = unsafe {
        let k32 = GetModuleHandleW(k32_name.as_ptr());
        GetProcAddress(k32, c"LoadLibraryW".as_ptr().cast())
    };
    let Some(load_lib_fn) = load_lib else {
        let err = last_win32_error();
        unsafe { VirtualFreeEx(proc_h.raw(), remote, 0, MEM_RELEASE) };
        return (-5, err);
    };

    // SAFETY: `LoadLibraryW` matches `LPTHREAD_START_ROUTINE` signature on Windows x64.
    let start_fn: unsafe extern "system" fn(*mut core::ffi::c_void) -> u32 =
        unsafe { std::mem::transmute(load_lib_fn) };
    let raw_thread = unsafe {
        CreateRemoteThread(
            proc_h.raw(),
            null(),
            0,
            Some(start_fn),
            remote,
            0,
            null_mut(),
        )
    };
    let Some(thread_h) = OwnedHandle::from_raw(raw_thread) else {
        let err = last_win32_error();
        unsafe { VirtualFreeEx(proc_h.raw(), remote, 0, MEM_RELEASE) };
        return (if err == 5 { 5 } else { -6 }, err);
    };

    let wait = unsafe { WaitForSingleObject(thread_h.raw(), 15_000) };
    if wait != WAIT_OBJECT_0 {
        // Keep remote string alive while LoadLibraryW may still read it
        return (-7, 0);
    }
    unsafe { VirtualFreeEx(proc_h.raw(), remote, 0, MEM_RELEASE) };

    let mut exit_code: u32 = 0;
    let dll_name = Path::new(&full_dll)
        .file_name()
        .and_then(|s| s.to_str())
        .unwrap_or("PetitPlanetHudAgent.dll");
    if unsafe { GetExitCodeThread(thread_h.raw(), &mut exit_code) } == 0
        || (exit_code == 0 && !is_module_loaded(pid, dll_name))
    {
        return (-8, 0);
    }
    (0, 0)
}
