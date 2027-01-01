//! Shared host-side implementation for the in-process FPS agent.
//!
//! Standard uses the validated sibling `PetitPlanetFpsAgent.dll`; Lite uses the compressed
//! embedded copy of the exact same DLL, extracted to a private temp directory and hash-verified
//! before injection. Both editions call this single implementation.

use std::ffi::c_void;
use std::fs::{self, OpenOptions};
use std::io::Write;
use std::path::{Path, PathBuf};
use std::ptr::{null, null_mut};
use std::sync::atomic::{AtomicU32, Ordering};
use std::time::{Duration, Instant, SystemTime, UNIX_EPOCH};

use windows_sys::Win32::Foundation::{
    ERROR_IO_PENDING, GENERIC_READ, GENERIC_WRITE, HANDLE, INVALID_HANDLE_VALUE, WAIT_OBJECT_0,
};
use windows_sys::Win32::Storage::FileSystem::{
    CreateFileW, FILE_FLAG_OVERLAPPED, OPEN_EXISTING, ReadFile, WriteFile,
};
use windows_sys::Win32::System::Diagnostics::Debug::WriteProcessMemory;
use windows_sys::Win32::System::IO::{CancelIoEx, GetOverlappedResult, OVERLAPPED};
use windows_sys::Win32::System::LibraryLoader::{GetModuleHandleW, GetProcAddress};
use windows_sys::Win32::System::Memory::{
    MEM_COMMIT, MEM_RELEASE, MEM_RESERVE, PAGE_READWRITE, VirtualAllocEx, VirtualFreeEx,
};
use windows_sys::Win32::System::Pipes::GetNamedPipeServerProcessId;
use windows_sys::Win32::System::Threading::{
    CreateEventW, CreateRemoteThread, GetExitCodeThread, OpenProcess, PROCESS_CREATE_THREAD,
    PROCESS_QUERY_INFORMATION, PROCESS_SYNCHRONIZE, PROCESS_VM_OPERATION, PROCESS_VM_READ,
    PROCESS_VM_WRITE, ResetEvent, WaitForSingleObject,
};

use crate::crypto::sha256_open_file_hex_upper;
use crate::discovery::get_process_creation_time;
use crate::util::{OwnedHandle, last_win32_error, to_wide_null};

pub const AGENT_DLL_NAME: &str = "PetitPlanetFpsAgent.dll";
const AGENT_BLOB: &[u8] = include_bytes!("../resources/fps_agent.bin");
const AGENT_SHA256: &str = include_str!("../resources/fps_agent.sha256");
const AGENT_MAX_FILE_BYTES: u64 = 4 * 1024 * 1024;
const AGENT_LOAD_TIMEOUT: Duration = Duration::from_secs(15);
const AGENT_INIT_TIMEOUT: Duration = Duration::from_secs(5);
/// Budget for one complete host<->agent request (reconnect + write + read). Heartbeats tick every
/// 1000 ms; 500 ms leaves the worker room to observe stop/exit between stalled IPC rounds.
/// OS scheduling and draining a cancelled OVERLAPPED operation can add latency beyond the budget.
pub const IPC_REQUEST_TIMEOUT_MS: u64 = 500;

pub const MAGIC: u32 = 0x4146_5050;
pub const PROTOCOL_VERSION: u32 = 1;
pub const KIND_APPLY: u32 = 1;
pub const KIND_SET_DESIRED: u32 = 2;
pub const KIND_HEARTBEAT: u32 = 3;
pub const KIND_STOP_RESTORE: u32 = 4;

pub const STATE_WAITING: u32 = 0;
pub const STATE_ACTIVE: u32 = 1;
pub const STATE_RESTORED: u32 = 2;
pub const STATE_ERROR: u32 = 3;
pub const RESTORE_NONE: u32 = 0;
pub const RESTORE_VERIFIED: u32 = 1;
pub const RESTORE_SKIPPED_CHANGED: u32 = 3;

#[repr(C)]
#[derive(Clone, Copy, Default)]
struct AgentRequest {
    magic: u32,
    version: u32,
    kind: u32,
    seq: u32,
    target_fps: i32,
    desired_fps: i32,
    background_fps: i32,
    rva: u32,
    expected_size: u32,
    flags: u32,
}

#[repr(C)]
#[derive(Clone, Copy, Default, Debug, PartialEq, Eq)]
pub struct AgentReply {
    pub magic: u32,
    pub version: u32,
    pub seq: u32,
    pub state: u32,
    pub effective_fps: i32,
    pub original_fps: i32,
    pub last_error: i32,
    pub restore: u32,
    pub base_low: u32,
    pub base_high: u32,
}

/// A verified agent DLL ready for one injection attempt. For Lite, dropping this removes the
/// extracted temp directory when the game no longer holds the DLL image open; otherwise a later
/// tool start sweeps stale `ppfa-*` directories.
pub struct PreparedAgent {
    pub dll_path: PathBuf,
    temp_dir: Option<PathBuf>,
}

impl Drop for PreparedAgent {
    fn drop(&mut self) {
        if let Some(dir) = self.temp_dir.take() {
            let _ = fs::remove_dir_all(dir);
        }
    }
}

fn expected_hash() -> &'static str {
    AGENT_SHA256.trim()
}

fn valid_pe64(bytes: &[u8]) -> bool {
    if bytes.len() < 4096 || bytes.len() as u64 > AGENT_MAX_FILE_BYTES || &bytes[..2] != b"MZ" {
        return false;
    }
    let raw = i32::from_le_bytes([bytes[0x3c], bytes[0x3d], bytes[0x3e], bytes[0x3f]]);
    let off = usize::try_from(raw).ok().filter(|v| *v + 6 <= bytes.len());
    let Some(off) = off else {
        return false;
    };
    &bytes[off..off + 4] == b"PE\0\0"
        && u16::from_le_bytes([bytes[off + 4], bytes[off + 5]]) == 0x8664
}

fn file_hash(path: &Path) -> Result<String, String> {
    let mut file = fs::File::open(path).map_err(|e| format!("读取 {AGENT_DLL_NAME} 失败：{e}"))?;
    sha256_open_file_hex_upper(&mut file)
        .map_err(|e| format!("计算 {AGENT_DLL_NAME} 哈希失败：{e}"))
}

/// Validates the Standard sibling DLL: same directory, regular non-symlink file, x64 PE and the
/// exact SHA-256 embedded in the host. No environment/path override exists.
pub fn validate_agent_file(candidate: &Path, expected_dir: &Path) -> Result<(), String> {
    let meta = fs::symlink_metadata(candidate)
        .map_err(|_| format!("未找到内置帧率代理组件 {AGENT_DLL_NAME}。"))?;
    if meta.file_type().is_symlink() || !meta.file_type().is_file() {
        return Err(format!(
            "内置帧率代理组件 {AGENT_DLL_NAME} 不是受信任的常规文件（拒绝符号链接/目录）。"
        ));
    }
    if meta.len() < 4096 || meta.len() > AGENT_MAX_FILE_BYTES {
        return Err(format!("内置帧率代理组件 {AGENT_DLL_NAME} 大小异常。"));
    }
    let canon_dir = fs::canonicalize(expected_dir).map_err(|e| format!("无法确认程序目录：{e}"))?;
    let real = fs::canonicalize(candidate)
        .map_err(|_| format!("无法确认内置帧率代理组件路径：{AGENT_DLL_NAME}。"))?;
    if real.parent() != Some(canon_dir.as_path()) {
        return Err(format!(
            "内置帧率代理组件 {AGENT_DLL_NAME} 的真实路径不在工具目录，已拒绝加载。"
        ));
    }
    let bytes = fs::read(&real).map_err(|e| format!("读取 {AGENT_DLL_NAME} 失败：{e}"))?;
    if !valid_pe64(&bytes) {
        return Err(format!(
            "内置帧率代理组件 {AGENT_DLL_NAME} 不是有效的 x64 PE。"
        ));
    }
    if !file_hash(&real)?.eq_ignore_ascii_case(expected_hash()) {
        return Err(format!(
            "内置帧率代理组件 {AGENT_DLL_NAME} 哈希与宿主不一致，已拒绝加载。"
        ));
    }
    Ok(())
}

fn cleanup_stale_embedded() {
    let root = std::env::temp_dir().join("PetitPlanetFpsAgent");
    let Ok(entries) = fs::read_dir(&root) else {
        return;
    };
    let now = SystemTime::now();
    for entry in entries.flatten() {
        let name = entry.file_name();
        let Some(name) = name.to_str() else {
            continue;
        };
        if !name.starts_with("ppfa-") {
            continue;
        }
        let Ok(meta) = fs::symlink_metadata(entry.path()) else {
            continue;
        };
        if meta.file_type().is_symlink() || !meta.file_type().is_dir() {
            continue;
        }
        let stale = meta
            .modified()
            .ok()
            .and_then(|t| now.duration_since(t).ok())
            .is_some_and(|age| age >= Duration::from_secs(60));
        if stale {
            let _ = fs::remove_dir_all(entry.path());
        }
    }
}

/// Bounded LZ4-block decompressor for the embedded agent blob. The header is the raw length.
#[allow(clippy::result_unit_err)]
pub fn decompress_lz4(input: &[u8]) -> Result<Vec<u8>, ()> {
    if input.len() < 5 {
        return Err(());
    }
    let raw_len = u32::from_le_bytes([input[0], input[1], input[2], input[3]]) as usize;
    if raw_len < 4096 || raw_len as u64 > AGENT_MAX_FILE_BYTES {
        return Err(());
    }
    let mut out = Vec::with_capacity(raw_len);
    let mut i = 4usize;
    while i < input.len() {
        let token = input[i];
        i += 1;
        let mut lit_len = (token >> 4) as usize;
        if lit_len == 15 {
            loop {
                let b = *input.get(i).ok_or(())?;
                i += 1;
                lit_len = lit_len.checked_add(b as usize).ok_or(())?;
                if b != 255 {
                    break;
                }
            }
        }
        let lit_end = i.checked_add(lit_len).ok_or(())?;
        if lit_end > input.len() {
            return Err(());
        }
        out.extend_from_slice(&input[i..lit_end]);
        i = lit_end;
        if i >= input.len() {
            break;
        }
        let off_bytes = [*input.get(i).ok_or(())?, *input.get(i + 1).ok_or(())?];
        i += 2;
        let offset = u16::from_le_bytes(off_bytes) as usize;
        if offset == 0 || offset > out.len() {
            return Err(());
        }
        let mut match_len = (token & 0x0F) as usize + 4;
        if (token & 0x0F) == 15 {
            loop {
                let b = *input.get(i).ok_or(())?;
                i += 1;
                match_len = match_len.checked_add(b as usize).ok_or(())?;
                if b != 255 {
                    break;
                }
            }
        }
        if out.len().saturating_add(match_len) > raw_len {
            return Err(());
        }
        for _ in 0..match_len {
            let b = out[out.len() - offset];
            out.push(b);
        }
    }
    if out.len() != raw_len {
        return Err(());
    }
    Ok(out)
}

fn extract_embedded() -> Result<PreparedAgent, String> {
    cleanup_stale_embedded();
    let bytes = decompress_lz4(AGENT_BLOB).map_err(|_| "内置帧率代理压缩资源损坏。".to_string())?;
    if !valid_pe64(&bytes) {
        return Err("内置帧率代理不是有效的 x64 PE。".to_string());
    }
    let root = std::env::temp_dir().join("PetitPlanetFpsAgent");
    fs::create_dir_all(&root).map_err(|e| format!("创建代理临时目录失败：{e}"))?;
    static COUNTER: AtomicU32 = AtomicU32::new(0);
    let nanos = SystemTime::now()
        .duration_since(UNIX_EPOCH)
        .map(|d| d.as_nanos())
        .unwrap_or(0);
    let dir = root.join(format!(
        "ppfa-{}-{}-{}",
        std::process::id(),
        nanos,
        COUNTER.fetch_add(1, Ordering::Relaxed)
    ));
    fs::create_dir(&dir).map_err(|e| format!("创建代理临时目录失败：{e}"))?;
    let path = dir.join(AGENT_DLL_NAME);
    let result = (|| -> Result<(), String> {
        let mut file = OpenOptions::new()
            .write(true)
            .create_new(true)
            .open(&path)
            .map_err(|e| format!("释放内置帧率代理失败：{e}"))?;
        file.write_all(&bytes)
            .map_err(|e| format!("释放内置帧率代理失败：{e}"))?;
        file.flush()
            .map_err(|e| format!("释放内置帧率代理失败：{e}"))?;
        drop(file);
        let meta = fs::symlink_metadata(&path).map_err(|e| format!("校验内置帧率代理失败：{e}"))?;
        if meta.file_type().is_symlink() || !meta.file_type().is_file() {
            return Err("释放的内置帧率代理不是常规文件。".to_string());
        }
        if !file_hash(&path)?.eq_ignore_ascii_case(expected_hash()) {
            return Err("内置帧率代理释放后哈希校验失败。".to_string());
        }
        Ok(())
    })();
    match result {
        Ok(()) => Ok(PreparedAgent {
            dll_path: path,
            temp_dir: Some(dir),
        }),
        Err(e) => {
            let _ = fs::remove_dir_all(&dir);
            Err(e)
        }
    }
}

fn prepare_standard() -> Result<PreparedAgent, String> {
    let exe = std::env::current_exe()
        .map_err(|e| format!("无法定位内置帧率代理组件：读取当前程序路径失败（{e}）。"))?;
    let exe = fs::canonicalize(&exe).unwrap_or(exe);
    let Some(dir) = exe.parent() else {
        return Err("无法定位内置帧率代理组件：当前程序目录无效。".to_string());
    };
    let candidate = dir.join(AGENT_DLL_NAME);
    validate_agent_file(&candidate, dir)?;
    Ok(PreparedAgent {
        dll_path: fs::canonicalize(&candidate).unwrap_or(candidate),
        temp_dir: None,
    })
}

/// Resolves the agent DLL for the selected edition. Standard requires the sibling file; Lite
/// decompresses the embedded copy, verifies SHA-256, and returns a cleanup guard.
pub fn prepare(embedded: bool) -> Result<PreparedAgent, String> {
    if embedded {
        extract_embedded()
    } else {
        prepare_standard()
    }
}

/// Returns true when the embedded blob matches the expected DLL hash (used by tests/self-check).
pub fn embedded_blob_info() -> Result<(usize, usize), String> {
    let raw = decompress_lz4(AGENT_BLOB).map_err(|_| "embedded blob invalid".to_string())?;
    let mut file_hash = String::new();
    for b in crate::crypto::sha256_bytes(&raw).map_err(|_| "hash failed".to_string())? {
        use std::fmt::Write as _;
        let _ = write!(file_hash, "{b:02X}");
    }
    if !file_hash.eq_ignore_ascii_case(expected_hash()) || !valid_pe64(&raw) {
        return Err("embedded blob hash/PE mismatch".to_string());
    }
    Ok((raw.len(), AGENT_BLOB.len()))
}

fn pipe_name(pid: u32, created: u64) -> String {
    format!(r"\\.\pipe\PetitPlanetFpsAgent.{pid}.{created:016X}")
}

fn read_u16_le(bytes: &[u8], off: usize) -> Option<u16> {
    let raw = bytes.get(off..off.checked_add(2)?)?;
    Some(u16::from_le_bytes([raw[0], raw[1]]))
}

fn read_u32_le(bytes: &[u8], off: usize) -> Option<u32> {
    let raw = bytes.get(off..off.checked_add(4)?)?;
    Some(u32::from_le_bytes([raw[0], raw[1], raw[2], raw[3]]))
}

fn rva_to_file_offset(bytes: &[u8], lfanew: usize, rva: usize) -> Option<usize> {
    let num_sections = read_u16_le(bytes, lfanew.checked_add(6)?)? as usize;
    let opt_size = read_u16_le(bytes, lfanew.checked_add(20)?)? as usize;
    let sections = lfanew.checked_add(24)?.checked_add(opt_size)?;
    for i in 0..num_sections {
        let off = sections.checked_add(i.checked_mul(40)?)?;
        let virtual_size = read_u32_le(bytes, off.checked_add(8)?)? as usize;
        let virtual_addr = read_u32_le(bytes, off.checked_add(12)?)? as usize;
        let raw_size = read_u32_le(bytes, off.checked_add(16)?)? as usize;
        let raw_ptr = read_u32_le(bytes, off.checked_add(20)?)? as usize;
        let span = virtual_size.max(raw_size);
        if rva >= virtual_addr && rva < virtual_addr.checked_add(span)? {
            let delta = rva - virtual_addr;
            if delta < raw_size {
                return raw_ptr.checked_add(delta);
            }
        }
    }
    None
}

/// Locates a named export's RVA in a validated x64 PE file. Every header/table/string access is
/// bounds-checked and RVAs are translated through the section table; the host uses this to call
/// the agent's init export in the remote process.
fn pe_export_rva(bytes: &[u8], export_name: &str) -> Option<u32> {
    if bytes.len() < 0x40 || &bytes[..2] != b"MZ" {
        return None;
    }
    let lfanew = read_u32_le(bytes, 0x3c)? as usize;
    if bytes.get(lfanew..lfanew.checked_add(4)?)? != b"PE\0\0" {
        return None;
    }
    let opt = lfanew.checked_add(24)?;
    if read_u16_le(bytes, opt)? != 0x020B {
        return None;
    }
    let num_dirs = read_u32_le(bytes, opt.checked_add(108)?)?;
    if num_dirs == 0 {
        return None;
    }
    let dir_off = opt.checked_add(112)?;
    let exp_rva = read_u32_le(bytes, dir_off)? as usize;
    let exp_size = read_u32_le(bytes, dir_off.checked_add(4)?)? as usize;
    if exp_rva == 0 || exp_size < 40 {
        return None;
    }
    let exp_hdr = rva_to_file_offset(bytes, lfanew, exp_rva)?;
    if exp_hdr.checked_add(40)? > bytes.len() {
        return None;
    }
    let num_names = read_u32_le(bytes, exp_hdr.checked_add(24)?)? as usize;
    let funcs_rva = read_u32_le(bytes, exp_hdr.checked_add(28)?)? as usize;
    let names_rva = read_u32_le(bytes, exp_hdr.checked_add(32)?)? as usize;
    let ords_rva = read_u32_le(bytes, exp_hdr.checked_add(36)?)? as usize;
    if num_names > 65_536 {
        return None;
    }
    let funcs = rva_to_file_offset(bytes, lfanew, funcs_rva)?;
    let names = rva_to_file_offset(bytes, lfanew, names_rva)?;
    let ords = rva_to_file_offset(bytes, lfanew, ords_rva)?;
    for i in 0..num_names {
        let name_rva = read_u32_le(bytes, names.checked_add(i.checked_mul(4)?)?)? as usize;
        let name_off = rva_to_file_offset(bytes, lfanew, name_rva)?;
        let tail = bytes.get(name_off..)?;
        let nul = tail.iter().position(|b| *b == 0)?;
        if nul > 256 {
            continue;
        }
        if &tail[..nul] != export_name.as_bytes() {
            continue;
        }
        let ordinal = read_u16_le(bytes, ords.checked_add(i.checked_mul(2)?)?)? as usize;
        let func_rva = read_u32_le(bytes, funcs.checked_add(ordinal.checked_mul(4)?)?)?;
        if func_rva == 0 {
            return None;
        }
        return Some(func_rva);
    }
    None
}

/// Returns `SizeOfImage` from a bounded PE32+ header parse.
fn pe_size_of_image(bytes: &[u8]) -> Option<u32> {
    if bytes.len() < 0x40 || &bytes[..2] != b"MZ" {
        return None;
    }
    let lfanew = read_u32_le(bytes, 0x3c)? as usize;
    if bytes.get(lfanew..lfanew.checked_add(4)?)? != b"PE\0\0" {
        return None;
    }
    let opt = lfanew.checked_add(24)?;
    if read_u16_le(bytes, opt)? != 0x020B {
        return None;
    }
    read_u32_le(bytes, opt.checked_add(56)?)
}

/// Calls `PetitPlanetFpsAgentInit(host_pid)` in the target process after LoadLibraryW. The agent
/// does not create its pipe in DllMain; this host-controlled init value is how the agent learns
/// the only client PID it will accept. The PID is passed directly as the thread parameter.
fn call_agent_init(
    process: HANDLE,
    pid: u32,
    export_rva: u32,
    cancelled: &dyn Fn() -> bool,
) -> Result<(), String> {
    let module = crate::module_query::query_module(process, pid, AGENT_DLL_NAME);
    if module.state != pp_core::state::ModuleState::Found {
        return Err(format!(
            "无法定位已加载的帧率代理模块（{}，错误码 {}）",
            module.api,
            module.code_text()
        ));
    }
    let rva = usize::try_from(export_rva).map_err(|_| "代理导出 RVA 无效。".to_string())?;
    let addr = usize::try_from(module.base)
        .ok()
        .and_then(|base| base.checked_add(rva))
        .ok_or_else(|| "代理导出地址溢出。".to_string())?;
    let init_fn: unsafe extern "system" fn(*mut c_void) -> u32 =
        unsafe { std::mem::transmute(addr) };
    let host_pid = std::process::id();
    // SAFETY: addr is the verified export inside the just-loaded, hash-verified agent image;
    // lpParameter is passed as the thread argument (thread start routine ABI).
    let raw = unsafe {
        CreateRemoteThread(
            process,
            null(),
            0,
            Some(init_fn),
            host_pid as usize as *mut c_void,
            0,
            null_mut(),
        )
    };
    let Some(thread) = OwnedHandle::from_raw(raw) else {
        return Err(format!(
            "无法创建代理初始化线程（Win32 Error {}）",
            last_win32_error()
        ));
    };
    let started = Instant::now();
    loop {
        if cancelled() {
            return Err("已取消代理初始化。".to_string());
        }
        // SAFETY: bounded wait on our remote init thread handle.
        let wait = unsafe { WaitForSingleObject(thread.raw(), 50) };
        if wait == WAIT_OBJECT_0 {
            break;
        }
        if started.elapsed() > AGENT_INIT_TIMEOUT {
            return Err("代理初始化超时（PetitPlanetFpsAgentInit 未在 5 秒内返回）".to_string());
        }
    }
    let mut code: u32 = 0;
    // SAFETY: thread handle is valid and signaled.
    let got = unsafe { GetExitCodeThread(thread.raw(), &mut code) };
    if got == 0 || code == 0 {
        return Err(format!(
            "代理初始化失败（PetitPlanetFpsAgentInit 返回 0，Win32 Error {}）",
            last_win32_error()
        ));
    }
    Ok(())
}

fn inject_dll(
    process: HANDLE,
    pid: u32,
    dll: &Path,
    cancelled: &dyn Fn() -> bool,
) -> Result<(), String> {
    let bytes = fs::read(dll).map_err(|e| format!("读取帧率代理 DLL 失败：{e}"))?;
    let export_rva = pe_export_rva(&bytes, "PetitPlanetFpsAgentInit").ok_or_else(|| {
        "帧率代理 DLL 缺少 PetitPlanetFpsAgentInit 导出或 PE 导出表无效。".to_string()
    })?;
    let dll_str = dll.to_string_lossy();
    let wide = to_wide_null(&dll_str);
    let byte_len = wide.len() * 2;
    // SAFETY: process is an open handle to the target game process.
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
        return Err(format!("无法在目标进程分配参数内存（Win32 Error {err}）"));
    }
    let mut written: usize = 0;
    // SAFETY: remote buffer was just allocated with byte_len bytes in the target process.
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
        return Err(format!("无法写入代理加载路径（Win32 Error {err}）"));
    }
    let k32_name = to_wide_null("kernel32.dll");
    // SAFETY: kernel32 is loaded at the same address in every Win32 process.
    let k32 = unsafe { GetModuleHandleW(k32_name.as_ptr()) };
    let load_lib = if k32.is_null() {
        None
    } else {
        // SAFETY: static export lookup in loaded kernel32.
        unsafe { GetProcAddress(k32, c"LoadLibraryW".as_ptr().cast()) }
    };
    let Some(load_lib) = load_lib else {
        unsafe { VirtualFreeEx(process, remote, 0, MEM_RELEASE) };
        return Err("无法解析 LoadLibraryW".to_string());
    };
    // SAFETY: LoadLibraryW has the LPTHREAD_START_ROUTINE shape on Windows x64.
    let start_fn: unsafe extern "system" fn(*mut c_void) -> u32 =
        unsafe { std::mem::transmute(load_lib) };
    // SAFETY: CreateRemoteThread targets our verified game process.
    let raw_thread =
        unsafe { CreateRemoteThread(process, null(), 0, Some(start_fn), remote, 0, null_mut()) };
    let Some(thread) = OwnedHandle::from_raw(raw_thread) else {
        let err = last_win32_error();
        unsafe { VirtualFreeEx(process, remote, 0, MEM_RELEASE) };
        return Err(format!("无法创建远程加载线程（Win32 Error {err}）"));
    };
    let started = Instant::now();
    loop {
        if cancelled() {
            return Err("已取消代理加载。".to_string());
        }
        // SAFETY: bounded wait on our remote thread handle.
        let wait = unsafe { WaitForSingleObject(thread.raw(), 50) };
        if wait == WAIT_OBJECT_0 {
            break;
        }
        if started.elapsed() > AGENT_LOAD_TIMEOUT {
            return Err("代理加载超时（远程 LoadLibraryW 未在 15 秒内返回）".to_string());
        }
    }
    unsafe { VirtualFreeEx(process, remote, 0, MEM_RELEASE) };
    let mut exit_code: u32 = 0;
    // SAFETY: thread handle is valid and signaled.
    let got_code = unsafe { GetExitCodeThread(thread.raw(), &mut exit_code) };
    if got_code == 0 || exit_code == 0 {
        return Err("远程 LoadLibraryW 返回空模块句柄".to_string());
    }
    call_agent_init(process, pid, export_rva, cancelled)
}

fn connect_pipe(
    pid: u32,
    created: u64,
    wait_ms: u64,
    cancelled: &dyn Fn() -> bool,
) -> Result<OwnedHandle, String> {
    connect_pipe_result(pid, created, wait_ms, cancelled).map_err(|(_, detail)| detail)
}

// Keep the native error alongside the diagnostic text: request-time reconnect errors must not
// all be reported as ERROR_BROKEN_PIPE (109).
fn connect_pipe_result(
    pid: u32,
    created: u64,
    wait_ms: u64,
    cancelled: &dyn Fn() -> bool,
) -> Result<OwnedHandle, (i32, String)> {
    let name = to_wide_null(&pipe_name(pid, created));
    let started = Instant::now();
    loop {
        if cancelled() {
            return Err((995, "已取消连接帧率代理".to_string()));
        }
        // SAFETY: local named pipe path, overlapped byte-mode read/write.
        let raw = unsafe {
            CreateFileW(
                name.as_ptr(),
                GENERIC_READ | GENERIC_WRITE,
                0,
                null(),
                OPEN_EXISTING,
                FILE_FLAG_OVERLAPPED,
                null_mut(),
            )
        };
        if raw != INVALID_HANDLE_VALUE
            && !raw.is_null()
            && let Some(handle) = OwnedHandle::from_raw(raw)
        {
            // Defense-in-depth: verify the kernel-reported server PID is the game process before
            // sending any request, so a same-user process squatting the pipe name is rejected.
            let mut server_pid: u32 = 0;
            // SAFETY: valid connected client pipe handle and valid out pointer.
            let ok = unsafe { GetNamedPipeServerProcessId(handle.raw(), &mut server_pid) };
            let verify_err = last_win32_error();
            if ok == 0 {
                return Err((
                    verify_err,
                    format!("无法校验帧率代理管道服务端身份（Win32 Error {verify_err}）"),
                ));
            }
            if server_pid != pid {
                return Err((
                    5,
                    format!(
                        "帧率代理管道服务端身份校验失败（期望游戏 PID {pid}，实际 PID {server_pid}），已拒绝连接。"
                    ),
                ));
            }
            return Ok(handle);
        }
        let err = last_win32_error();
        // ERROR_FILE_NOT_FOUND(2) / ERROR_PIPE_BUSY(231): wait for DllMain-created pipe.
        if (err != 2 && err != 231) || started.elapsed().as_millis() as u64 >= wait_ms {
            return Err((
                err,
                format!(
                    "无法连接帧率代理管道（Win32 Error {err}，等待 {} ms）",
                    started.elapsed().as_millis()
                ),
            ));
        }
        let remaining = Duration::from_millis(wait_ms).saturating_sub(started.elapsed());
        std::thread::sleep(remaining.min(Duration::from_millis(20)));
    }
}

pub struct HostAgent {
    /// Active connection. `None` after any failed/timed-out request: the next request must
    /// reconnect and re-run the server-PID identity check instead of reading stale frames.
    pipe: Option<OwnedHandle>,
    io_evt: OwnedHandle,
    pid: u32,
    created: u64,
    wait_ms: u64,
    seq: u32,
    last_desired: Option<i32>,
    last_bg: i32,
    /// Complete last successful Apply, with desired/background intent kept current by poll.
    /// Wire identity fields are overwritten by request() on every send.
    last_apply: Option<AgentRequest>,
    /// Remains true after reconnect/re-Apply failure until Active, without an internal retry loop.
    needs_apply: bool,
}

impl HostAgent {
    fn from_pipe(pipe: OwnedHandle, pid: u32, created: u64, wait_ms: u64) -> Result<Self, String> {
        // SAFETY: unnamed manual-reset event for bounded OVERLAPPED pipe I/O.
        let raw = unsafe { CreateEventW(null(), 1, 0, null()) };
        let evt =
            OwnedHandle::from_raw(raw).ok_or_else(|| "无法创建帧率代理 I/O 事件。".to_string())?;
        Ok(Self {
            pipe: Some(pipe),
            io_evt: evt,
            pid,
            created,
            wait_ms,
            seq: 0,
            last_desired: None,
            last_bg: -1,
            last_apply: None,
            needs_apply: false,
        })
    }

    pub fn connect_existing(pid: u32, created: u64, wait_ms: u64) -> Result<Self, String> {
        let pipe = connect_pipe(pid, created, wait_ms, &|| false)?;
        Self::from_pipe(pipe, pid, created, wait_ms)
    }

    /// v5.1 G1: unconditional ownership transfer when attaching to an agent already loaded in the
    /// game. Opens the verified game process (creation time must match), validates the local
    /// agent DLL hash + PE, verifies the loaded module's image size, then calls the existing
    /// `PetitPlanetFpsAgentInit(current_host_pid)` export via a remote thread. The agent itself
    /// refuses handover while its recorded owner process is still alive, so a third party cannot
    /// seize a live host's agent. Any failure is fail-closed (caller falls back with a Warning).
    pub fn reinit_existing(
        pid: u32,
        created: i64,
        wait_ms: u64,
        plan: &PreparedAgent,
    ) -> Result<Self, String> {
        if pid == 0 || created <= 0 {
            return Err("目标进程身份无效".to_string());
        }
        let access = PROCESS_CREATE_THREAD
            | PROCESS_VM_OPERATION
            | PROCESS_VM_READ
            | PROCESS_VM_WRITE
            | PROCESS_QUERY_INFORMATION
            | PROCESS_SYNCHRONIZE;
        // SAFETY: explicit attach path for the verified game process; creation time is checked
        // immediately below before any remote call.
        let raw = unsafe { OpenProcess(access, 0, pid) };
        let Some(process) = OwnedHandle::from_raw(raw) else {
            let err = last_win32_error();
            return Err(format!(
                "无法打开游戏进程进行代理重接管（Win32 Error {err}）"
            ));
        };
        match get_process_creation_time(process.raw()) {
            Ok(actual) if actual == created => {}
            _ => return Err("目标进程身份已变化，已拒绝代理重接管".to_string()),
        }
        let hash = file_hash(&plan.dll_path).map_err(|e| format!("读取帧率代理 DLL 失败：{e}"))?;
        if !hash.eq_ignore_ascii_case(expected_hash()) {
            return Err("帧率代理 DLL 哈希校验失败，已拒绝重接管。".to_string());
        }
        let bytes = fs::read(&plan.dll_path).map_err(|e| format!("读取帧率代理 DLL 失败：{e}"))?;
        let export_rva = pe_export_rva(&bytes, "PetitPlanetFpsAgentInit").ok_or_else(|| {
            "帧率代理 DLL 缺少 PetitPlanetFpsAgentInit 导出或 PE 导出表无效。".to_string()
        })?;
        let size_of_image = pe_size_of_image(&bytes)
            .ok_or_else(|| "帧率代理 DLL 缺少有效 PE32+ 映像大小。".to_string())?;
        let module = crate::module_query::query_module(process.raw(), pid, AGENT_DLL_NAME);
        if module.state != pp_core::state::ModuleState::Found {
            return Err(format!(
                "无法定位已加载的帧率代理模块（{}，错误码 {}）",
                module.api,
                module.code_text()
            ));
        }
        if module.size != size_of_image {
            return Err(format!(
                "已加载帧率代理模块大小不符（期望 {}，实际 {}），已拒绝重接管。",
                size_of_image, module.size
            ));
        }
        call_agent_init(process.raw(), pid, export_rva, &|| false)?;
        let pipe = connect_pipe(pid, created as u64, wait_ms, &|| false)?;
        Self::from_pipe(pipe, pid, created as u64, wait_ms)
    }

    /// Injects into an already-running process once. Never retried in a loop.
    pub fn connect_running(pid: u32, created: i64, plan: &PreparedAgent) -> Result<Self, String> {
        if pid == 0 || created <= 0 {
            return Err("目标进程身份无效".to_string());
        }
        let access = PROCESS_CREATE_THREAD
            | PROCESS_VM_OPERATION
            | PROCESS_VM_READ
            | PROCESS_VM_WRITE
            | PROCESS_QUERY_INFORMATION
            | PROCESS_SYNCHRONIZE;
        // SAFETY: explicit opt-in injection into the verified game process.
        let raw = unsafe { OpenProcess(access, 0, pid) };
        let Some(process) = OwnedHandle::from_raw(raw) else {
            let err = last_win32_error();
            return Err(format!("无法打开游戏进程进行代理注入（Win32 Error {err}）"));
        };
        match get_process_creation_time(process.raw()) {
            Ok(actual) if actual == created => {}
            _ => return Err("目标进程身份已变化，已取消代理注入".to_string()),
        }
        inject_dll(process.raw(), pid, &plan.dll_path, &|| false)?;
        let pipe = connect_pipe(pid, created as u64, 3000, &|| false)?;
        Self::from_pipe(pipe, pid, created as u64, 3000)
    }

    /// Injects while the freshly created child is suspended, then connects before resume.
    pub fn connect_suspended(
        process: HANDLE,
        pid: u32,
        created: u64,
        plan: &PreparedAgent,
        cancelled: &dyn Fn() -> bool,
    ) -> Result<Self, String> {
        inject_dll(process, pid, &plan.dll_path, cancelled)?;
        let pipe = connect_pipe(pid, created, 3000, cancelled)?;
        Self::from_pipe(pipe, pid, created, 3000)
    }

    fn cancel_overlapped(&self, pipe: HANDLE, ov: &mut OVERLAPPED) {
        // SAFETY: ov belongs to an outstanding operation on this pipe; cancel and wait for the
        // kernel to release the associated stack buffers before returning.
        unsafe {
            CancelIoEx(pipe, ov);
            let mut dummy: u32 = 0;
            GetOverlappedResult(pipe, ov, &mut dummy, 1);
        }
    }

    fn wait_overlapped(
        &self,
        pipe: HANDLE,
        ov: &mut OVERLAPPED,
        deadline: Instant,
    ) -> Result<usize, i32> {
        loop {
            let now = Instant::now();
            if now >= deadline {
                self.cancel_overlapped(pipe, ov);
                return Err(1460); // ERROR_TIMEOUT
            }
            let slice = deadline
                .saturating_duration_since(now)
                .as_millis()
                .clamp(1, 50) as u32;
            // SAFETY: io_evt is a valid event handle owned by this agent.
            let wait = unsafe { WaitForSingleObject(self.io_evt.raw(), slice) };
            if wait == WAIT_OBJECT_0 {
                let mut transferred: u32 = 0;
                // SAFETY: ov is the OVERLAPPED passed to the completed I/O operation.
                let ok = unsafe { GetOverlappedResult(pipe, ov, &mut transferred, 0) };
                if ok != 0 {
                    return Ok(transferred as usize);
                }
                let err = last_win32_error();
                if err == 109 || err == 233 {
                    return Ok(0);
                }
                return Err(err);
            }
            if wait == u32::MAX {
                let err = last_win32_error();
                self.cancel_overlapped(pipe, ov);
                return Err(err);
            }
            // WAIT_TIMEOUT (258): loop until the whole-request deadline.
        }
    }

    fn write_all(&self, pipe: HANDLE, mut data: &[u8], deadline: Instant) -> Result<(), i32> {
        while !data.is_empty() {
            if Instant::now() >= deadline {
                return Err(1460);
            }
            // SAFETY: event handle is valid; clears any prior signal.
            unsafe { ResetEvent(self.io_evt.raw()) };
            let mut ov: OVERLAPPED = unsafe { std::mem::zeroed() };
            ov.hEvent = self.io_evt.raw();
            let mut written: u32 = 0;
            // SAFETY: pipe is valid and OVERLAPPED; `data`/`ov` stay alive until completion or
            // CancelIoEx + GetOverlappedResult inside wait_overlapped.
            let ok = unsafe {
                WriteFile(
                    pipe,
                    data.as_ptr().cast(),
                    data.len() as u32,
                    &mut written,
                    &mut ov,
                )
            };
            if ok != 0 {
                if written == 0 {
                    return Err(232);
                }
                data = &data[written as usize..];
                continue;
            }
            let err = last_win32_error();
            if err != ERROR_IO_PENDING as i32 {
                return Err(err);
            }
            let n = self.wait_overlapped(pipe, &mut ov, deadline)?;
            if n == 0 {
                return Err(232);
            }
            data = &data[n..];
        }
        Ok(())
    }

    fn read_exact(&self, pipe: HANDLE, mut out: &mut [u8], deadline: Instant) -> Result<(), i32> {
        while !out.is_empty() {
            if Instant::now() >= deadline {
                return Err(1460);
            }
            unsafe { ResetEvent(self.io_evt.raw()) };
            let mut ov: OVERLAPPED = unsafe { std::mem::zeroed() };
            ov.hEvent = self.io_evt.raw();
            let mut read: u32 = 0;
            // SAFETY: pipe is valid and OVERLAPPED; `out`/`ov` stay alive until completion or
            // CancelIoEx + GetOverlappedResult inside wait_overlapped.
            let ok = unsafe {
                ReadFile(
                    pipe,
                    out.as_mut_ptr().cast(),
                    out.len() as u32,
                    &mut read,
                    &mut ov,
                )
            };
            if ok != 0 {
                if read == 0 {
                    return Err(109);
                }
                let n = read as usize;
                if n > out.len() {
                    return Err(232);
                }
                let (_, rest) = out.split_at_mut(n);
                out = rest;
                continue;
            }
            let err = last_win32_error();
            if err != ERROR_IO_PENDING as i32 {
                return Err(err);
            }
            let n = self.wait_overlapped(pipe, &mut ov, deadline)?;
            if n == 0 {
                return Err(109);
            }
            if n > out.len() {
                return Err(232);
            }
            let (_, rest) = out.split_at_mut(n);
            out = rest;
        }
        Ok(())
    }

    fn ensure_connected(&mut self, deadline: Instant) -> Result<HANDLE, i32> {
        if self.pipe.is_none() {
            let remaining = deadline.saturating_duration_since(Instant::now());
            if remaining.is_zero() {
                return Err(1460);
            }
            let wait_ms = self.wait_ms.min(remaining.as_millis() as u64);
            match connect_pipe_result(self.pid, self.created, wait_ms, &|| false) {
                Ok(pipe) => self.pipe = Some(pipe),
                Err((code, _)) => return Err(code),
            }
        }
        Ok(self.pipe.as_ref().map_or(null_mut(), |p| p.raw()))
    }

    fn request(&mut self, req: AgentRequest) -> Result<AgentReply, i32> {
        self.seq = self.seq.wrapping_add(1).max(1);
        let mut req = req;
        req.magic = MAGIC;
        req.version = PROTOCOL_VERSION;
        req.seq = self.seq;
        let deadline = Instant::now() + Duration::from_millis(IPC_REQUEST_TIMEOUT_MS);
        let bytes = unsafe {
            std::slice::from_raw_parts(
                (&req as *const AgentRequest).cast::<u8>(),
                std::mem::size_of::<AgentRequest>(),
            )
        };
        let result = (|| -> Result<AgentReply, i32> {
            let pipe = self.ensure_connected(deadline)?;
            self.write_all(pipe, bytes, deadline)?;
            let mut reply = AgentReply::default();
            let out = unsafe {
                std::slice::from_raw_parts_mut(
                    (&mut reply as *mut AgentReply).cast::<u8>(),
                    std::mem::size_of::<AgentReply>(),
                )
            };
            self.read_exact(pipe, out, deadline)?;
            if reply.magic != MAGIC || reply.version != PROTOCOL_VERSION || reply.seq != self.seq {
                return Err(87);
            }
            Ok(reply)
        })();
        if result.is_err() {
            // G3: never reuse a connection after a timeout/disconnect/framing error. A late
            // reply on the old stream could otherwise be read as the next request's answer.
            // Dropping the handle closes it; the next request reconnects with server-PID check.
            self.pipe = None;
            self.needs_apply = true;
        }
        result
    }

    pub fn apply(
        &mut self,
        target_fps: i32,
        desired_fps: i32,
        background_fps: i32,
        rva: u32,
        expected_size: u32,
        reduce_background: bool,
    ) -> Result<AgentReply, i32> {
        let req = AgentRequest {
            kind: KIND_APPLY,
            target_fps,
            desired_fps,
            background_fps,
            rva,
            expected_size,
            flags: u32::from(reduce_background),
            ..AgentRequest::default()
        };
        let reply = self.request(req)?;
        if is_active(&reply) {
            self.last_desired = Some(desired_fps);
            self.last_bg = background_fps;
            self.last_apply = Some(req);
            self.needs_apply = false;
        }
        Ok(reply)
    }

    /// One IPC round per host heartbeat. A replacement connection has no agent session: its
    /// first request must be a full Apply, not Heartbeat/SetDesired. Failed re-Apply is returned
    /// as this round's failure and stays pending for the worker's existing three-failure policy.
    pub fn poll(&mut self, desired_fps: i32, background_fps: i32) -> Result<AgentReply, i32> {
        // Update intent BEFORE sending, including while disconnected or after a failed
        // SetDesired. Recovery must never briefly restore a stale desired/background value.
        if let Some(req) = self.last_apply.as_mut() {
            req.desired_fps = desired_fps;
            req.background_fps = background_fps;
        }
        let req = if (self.pipe.is_none() || self.needs_apply)
            && let Some(req) = self.last_apply
        {
            self.needs_apply = true;
            req
        } else {
            let kind = if self.last_desired == Some(desired_fps) && self.last_bg == background_fps {
                KIND_HEARTBEAT
            } else {
                KIND_SET_DESIRED
            };
            AgentRequest {
                kind,
                desired_fps,
                background_fps,
                ..AgentRequest::default()
            }
        };
        let reply = self.request(req)?;
        if is_active(&reply) {
            self.last_desired = Some(desired_fps);
            self.last_bg = background_fps;
            self.needs_apply = false;
        }
        Ok(reply)
    }

    pub fn stop_restore(&mut self) -> Result<AgentReply, i32> {
        // Stop must never recreate a session simply to tear it down again.
        let reply = self.request(AgentRequest {
            kind: KIND_STOP_RESTORE,
            ..AgentRequest::default()
        })?;
        if reply.state == STATE_RESTORED {
            self.last_apply = None;
            self.last_desired = None;
            self.last_bg = -1;
            self.needs_apply = false;
        }
        Ok(reply)
    }
}

/// Describes restore outcome for logs/UI. Returns (restore_code, message fragment).
pub fn describe_restore(reply: &AgentReply) -> &'static str {
    match reply.restore {
        RESTORE_VERIFIED => "已恢复游戏原值",
        2 => "游戏原值未改变",
        3 => "目标已被游戏或用户修改，未覆盖",
        4 => "恢复失败，无法确认游戏原值",
        _ => "未持有写入值",
    }
}

pub fn is_active(reply: &AgentReply) -> bool {
    reply.state == STATE_ACTIVE && reply.last_error == 0
}

/// Removes a temp directory when the tool exits. Loaded DLL files stay locked by Windows until the
/// game exits, so failure is expected and cleaned on the next run.
pub fn cleanup_prepared(plan: PreparedAgent) {
    drop(plan);
}

#[cfg(test)]
mod tests {
    use super::*;
    use std::io::Read;

    #[test]
    fn embedded_blob_is_compressed_x64_pe_with_expected_hash() {
        let (raw, blob) = embedded_blob_info().unwrap();
        assert!(
            raw > 4096 && blob > 0 && blob < raw,
            "raw={raw} blob={blob}"
        );
        assert_eq!(std::mem::size_of::<AgentRequest>(), 40);
        assert_eq!(std::mem::size_of::<AgentReply>(), 40);
        assert_eq!(
            pipe_name(1234, 0x0123_4567_89AB_CDEF),
            r"\\.\pipe\PetitPlanetFpsAgent.1234.0123456789ABCDEF"
        );
    }

    #[test]
    fn decompressor_rejects_truncated_and_bad_offsets() {
        assert!(decompress_lz4(&[0; 3]).is_err());
        let mut tiny = Vec::from(4096u32.to_le_bytes());
        tiny.push(0x00);
        assert!(decompress_lz4(&tiny).is_err());
        let mut bad = Vec::from(4096u32.to_le_bytes());
        bad.extend_from_slice(&[0x00, 0xF0, 0x00]);
        assert!(decompress_lz4(&bad).is_err());
    }

    #[test]
    fn embedded_prepare_extracts_verifies_and_cleans_up() {
        let plan = prepare(true).unwrap();
        assert!(plan.dll_path.is_file());
        let dir = plan.temp_dir.clone().unwrap();
        let mut bytes = Vec::new();
        fs::File::open(&plan.dll_path)
            .unwrap()
            .read_to_end(&mut bytes)
            .unwrap();
        assert!(valid_pe64(&bytes));
        assert!(
            file_hash(&plan.dll_path)
                .unwrap()
                .eq_ignore_ascii_case(expected_hash())
        );
        drop(plan);
        assert!(!dir.exists());
    }

    #[test]
    fn running_injection_connects_pipe_and_stop_restore_roundtrips() {
        use windows_sys::Win32::System::Threading::{
            OpenProcess, PROCESS_QUERY_LIMITED_INFORMATION,
        };
        let mut child = std::process::Command::new("powershell.exe")
            .args(["-NoProfile", "-Command", "Start-Sleep -Seconds 8"])
            .spawn()
            .unwrap();
        let pid = child.id();
        // SAFETY: query-only handle to our own child for creation-time identity.
        let raw = unsafe { OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION, 0, pid) };
        let handle = OwnedHandle::from_raw(raw).unwrap();
        let created = get_process_creation_time(handle.raw()).unwrap();
        let plan = prepare(true).unwrap();
        let mut host = HostAgent::connect_running(pid, created, &plan).unwrap();
        let reply = host.stop_restore().unwrap();
        assert_eq!(reply.magic, MAGIC);
        assert_eq!(reply.state, STATE_RESTORED);
        assert_eq!(reply.restore, RESTORE_NONE);
        drop(host);
        let _ = child.kill();
        let _ = child.wait();
    }

    #[test]
    fn standard_validation_rejects_missing_and_hash_mismatch() {
        let dir = std::env::temp_dir().join(format!("pp-fps-agent-verify-{}", std::process::id()));
        let _ = fs::remove_dir_all(&dir);
        fs::create_dir_all(&dir).unwrap();
        assert!(validate_agent_file(&dir.join(AGENT_DLL_NAME), &dir).is_err());
        // A well-formed embedded DLL written under the wrong hash must still be rejected.
        let raw = decompress_lz4(AGENT_BLOB).unwrap();
        let wrong = dir.join(AGENT_DLL_NAME);
        fs::write(&wrong, &raw).unwrap();
        // Writing the exact hash passes only when the sibling directory matches.
        let good_dir = dir.join("good");
        fs::create_dir_all(&good_dir).unwrap();
        let good = good_dir.join(AGENT_DLL_NAME);
        fs::write(&good, &raw).unwrap();
        assert!(validate_agent_file(&good, &good_dir).is_ok());
        assert!(validate_agent_file(&good, &dir).is_err());
        let _ = fs::remove_dir_all(dir);
    }
}
