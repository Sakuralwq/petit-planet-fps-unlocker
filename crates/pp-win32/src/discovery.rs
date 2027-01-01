use std::collections::HashSet;
use std::fs::OpenOptions;
use std::os::windows::fs::OpenOptionsExt;
use std::path::Path;
use std::ptr::{null, null_mut};
use std::sync::OnceLock;

use pp_core::config::{try_normalize_game_path, try_normalize_unity_path};
use pp_core::state::{GameCandidate, ModuleResult, ModuleState, RunningInstanceCheckResult};
use pp_core::trust::EXPECTED_EXE_PUBLISHERS;
use windows_sys::Win32::Foundation::{FILETIME, HANDLE, WAIT_FAILED, WAIT_TIMEOUT};
use windows_sys::Win32::Storage::FileSystem::{
    FILE_SHARE_DELETE, FILE_SHARE_READ, FILE_SHARE_WRITE, GetDriveTypeW,
};
use windows_sys::Win32::System::Diagnostics::ToolHelp::{
    CreateToolhelp32Snapshot, PROCESSENTRY32W, Process32FirstW, Process32NextW, TH32CS_SNAPPROCESS,
};
use windows_sys::Win32::System::Registry::{
    HKEY, HKEY_CURRENT_USER, HKEY_LOCAL_MACHINE, KEY_ENUMERATE_SUB_KEYS, KEY_QUERY_VALUE,
    KEY_WOW64_32KEY, KEY_WOW64_64KEY, REG_SZ, RegCloseKey, RegEnumKeyExW, RegOpenKeyExW,
    RegQueryValueExW,
};
use windows_sys::Win32::System::Threading::{
    GetCurrentProcessId, GetProcessId, GetProcessTimes, OpenProcess, PROCESS_QUERY_INFORMATION,
    PROCESS_QUERY_LIMITED_INFORMATION, PROCESS_SYNCHRONIZE, PROCESS_VM_OPERATION, PROCESS_VM_READ,
    PROCESS_VM_WRITE, QueryFullProcessImageNameW, WaitForSingleObject,
};

#[link(name = "kernel32")]
unsafe extern "system" {
    fn ProcessIdToSessionId(dwProcessId: u32, pSessionId: *mut u32) -> i32;
}

use crate::crypto::verify_file_authenticode;
use crate::engine::validate_protected_target;
use crate::launch_files::same_file;
use crate::logger;
use crate::module_query;
use crate::util::{
    OwnedHandle, from_wide_nul, from_wide_slice, last_win32_error, to_wide_null,
    wide_nul_eq_ascii_ignore_case,
};

const DRIVE_REMOVABLE: u32 = 2;
const DRIVE_FIXED: u32 = 3;
const DRIVE_RAMDISK: u32 = 6;

const LAUNCHER_REG_KEY: &str = r"SOFTWARE\miHoYo\HYP\1_1";
const APPS_REG_KEY: &str = r"SOFTWARE\Microsoft\Windows\CurrentVersion\";

pub fn filetime_to_i64(ft: FILETIME) -> i64 {
    ((ft.dwHighDateTime as u64) << 32 | (ft.dwLowDateTime as u64)) as i64
}

pub fn get_process_creation_time(process: HANDLE) -> Result<i64, i32> {
    // SAFETY: `FILETIME` is POD; `GetProcessTimes` initializes all four structs on success.
    let mut create: FILETIME = unsafe { std::mem::zeroed() };
    let mut exit: FILETIME = unsafe { std::mem::zeroed() };
    let mut kernel: FILETIME = unsafe { std::mem::zeroed() };
    let mut user: FILETIME = unsafe { std::mem::zeroed() };
    if unsafe { GetProcessTimes(process, &mut create, &mut exit, &mut kernel, &mut user) } == 0 {
        return Err(last_win32_error());
    }
    Ok(filetime_to_i64(create))
}

pub fn validate_target_path(raw: &str, is_unity_dll: bool) -> Result<String, String> {
    let expected = if is_unity_dll {
        pp_core::EXPECTED_UNITY_DLL_NAME
    } else {
        pp_core::DEFAULT_GAME_EXE_NAME
    };
    let path = if is_unity_dll {
        try_normalize_unity_path(raw)?
    } else {
        try_normalize_game_path(raw)?
    };
    let drive_slice = if let Some(s) = path.strip_prefix(r"\\?\") {
        &s[..3]
    } else {
        &path[..3]
    };
    let wide_drive = to_wide_null(drive_slice);
    // SAFETY: `wide_drive` is a valid NUL-terminated UTF-16 drive root like `C:\`.
    let dtype = unsafe { GetDriveTypeW(wide_drive.as_ptr()) };
    if matches!(dtype, DRIVE_FIXED | DRIVE_REMOVABLE | DRIVE_RAMDISK) && Path::new(&path).is_file()
    {
        Ok(path)
    } else {
        Err(format!("{expected} 不存在或未位于可用的本地磁盘。"))
    }
}

pub fn validate_game_executable_path(raw: &str) -> Result<String, String> {
    validate_target_path(raw, false)
}

pub fn validate_unity_player_path(raw: &str) -> Result<String, String> {
    validate_target_path(raw, true)
}

pub fn current_session_id() -> u32 {
    static SID: OnceLock<u32> = OnceLock::new();
    *SID.get_or_init(|| {
        let mut session: u32 = 0;
        // SAFETY: Current process ID always resolves to its session ID.
        unsafe {
            let pid = GetCurrentProcessId();
            ProcessIdToSessionId(pid, &mut session);
        }
        session
    })
}

pub fn is_current(process: HANDLE, pid: u32, created: i64) -> Result<(), ModuleResult> {
    // SAFETY: Valid process handle queried for PID, creation time, and wait status.
    let actual = unsafe { GetProcessId(process) };
    if actual == 0 {
        return Err(ModuleResult::fail(
            ModuleState::CheckFailed,
            "GetProcessId",
            last_win32_error(),
        ));
    }
    let start = match get_process_creation_time(process) {
        Ok(t) => t,
        Err(e) => {
            return Err(ModuleResult::fail(
                ModuleState::CheckFailed,
                "GetProcessTimes",
                e,
            ));
        }
    };
    if actual != pid || start != created {
        return Err(ModuleResult::fail(
            ModuleState::IdentityFailed,
            "PID/CreationTime",
            0,
        ));
    }
    // SAFETY: Zero-timeout poll on process handle.
    let wait = unsafe { WaitForSingleObject(process, 0) };
    if wait == WAIT_TIMEOUT {
        return Ok(());
    }
    Err(ModuleResult::fail(
        if wait == 0 {
            ModuleState::Exited
        } else {
            ModuleState::CheckFailed
        },
        "WaitForSingleObject",
        if wait == WAIT_FAILED {
            last_win32_error()
        } else {
            0
        },
    ))
}

pub fn open_candidate(candidate: &GameCandidate) -> Result<OwnedHandle, ModuleResult> {
    let access = PROCESS_SYNCHRONIZE
        | PROCESS_QUERY_INFORMATION
        | PROCESS_VM_OPERATION
        | PROCESS_VM_READ
        | PROCESS_VM_WRITE;
    // SAFETY: Standard Win32 `OpenProcess` with explicit least-privilege FPS access mask.
    let raw = unsafe { OpenProcess(access, 0, candidate.pid) };
    let Some(handle) = OwnedHandle::from_raw(raw) else {
        return Err(ModuleResult::fail(
            ModuleState::CheckFailed,
            "OpenProcess",
            last_win32_error(),
        ));
    };
    is_current(handle.raw(), candidate.pid, candidate.created)?;
    Ok(handle)
}

pub fn find_single() -> Result<Option<GameCandidate>, (String, Option<ModuleResult>)> {
    let session = current_session_id();
    // SAFETY: Toolhelp32 process snapshot.
    let raw_snap = unsafe { CreateToolhelp32Snapshot(TH32CS_SNAPPROCESS, 0) };
    let Some(snap) = OwnedHandle::from_raw(raw_snap) else {
        let f = ModuleResult::fail(
            ModuleState::EnumerationFailed,
            "CreateToolhelp32Snapshot/Processes",
            last_win32_error(),
        );
        let msg = f.message();
        return Err((msg, Some(f)));
    };

    // SAFETY: `PROCESSENTRY32W` is POD with `dwSize` set before `Process32FirstW`.
    let mut entry: PROCESSENTRY32W = unsafe { std::mem::zeroed() };
    entry.dwSize = std::mem::size_of::<PROCESSENTRY32W>() as u32;
    let mut more = unsafe { Process32FirstW(snap.raw(), &mut entry) != 0 };
    if !more {
        let f = ModuleResult::fail(
            ModuleState::EnumerationFailed,
            "Process32FirstW",
            last_win32_error(),
        );
        let msg = f.message();
        return Err((msg, Some(f)));
    }

    let mut found: Option<GameCandidate> = None;
    while more {
        if wide_nul_eq_ascii_ignore_case(&entry.szExeFile, pp_core::DEFAULT_GAME_EXE_NAME) {
            let mut owner: u32 = 0;
            // SAFETY: Query session ID for enumerated PID.
            if unsafe { ProcessIdToSessionId(entry.th32ProcessID, &mut owner) } == 0 {
                let f = ModuleResult::fail(
                    ModuleState::EnumerationFailed,
                    "ProcessIdToSessionId",
                    last_win32_error(),
                );
                let msg = f.message();
                return Err((msg, Some(f)));
            }
            if owner == session {
                if found.is_some() {
                    return Err(("检测到多个游戏进程，请仅保留一个再接管。".to_string(), None));
                }
                // SAFETY: Limited query handle to read process creation time.
                let raw_h = unsafe {
                    OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION, 0, entry.th32ProcessID)
                };
                let Some(h) = OwnedHandle::from_raw(raw_h) else {
                    let f = ModuleResult::fail(
                        ModuleState::EnumerationFailed,
                        "OpenProcess",
                        last_win32_error(),
                    );
                    let msg = f.message();
                    return Err((msg, Some(f)));
                };
                let start = match get_process_creation_time(h.raw()) {
                    Ok(t) => t,
                    Err(e) => {
                        let f = ModuleResult::fail(
                            ModuleState::EnumerationFailed,
                            "GetProcessTimes",
                            e,
                        );
                        let msg = f.message();
                        return Err((msg, Some(f)));
                    }
                };
                found = Some(GameCandidate {
                    pid: entry.th32ProcessID,
                    parent_pid: entry.th32ParentProcessID,
                    created: start,
                });
            }
        }
        // SAFETY: Advances snapshot enumeration.
        more = unsafe { Process32NextW(snap.raw(), &mut entry) != 0 };
    }

    let code = last_win32_error();
    if code != 18 {
        let f = ModuleResult::fail(ModuleState::Incomplete, "Process32NextW", code);
        let msg = f.message();
        return Err((msg, Some(f)));
    }
    Ok(found)
}

pub fn inspect_module(candidate: &GameCandidate) -> ModuleResult {
    let access = PROCESS_SYNCHRONIZE | PROCESS_QUERY_INFORMATION | PROCESS_VM_READ;
    // SAFETY: Open process for read-only module enumeration.
    let raw = unsafe { OpenProcess(access, 0, candidate.pid) };
    let Some(h) = OwnedHandle::from_raw(raw) else {
        return ModuleResult::fail(
            ModuleState::EnumerationFailed,
            "OpenProcess",
            last_win32_error(),
        );
    };
    if let Err(failure) = is_current(h.raw(), candidate.pid, candidate.created) {
        return failure;
    }
    module_query::query_module(h.raw(), candidate.pid, pp_core::EXPECTED_UNITY_DLL_NAME)
}

struct RegKeyGuard(HKEY);
impl Drop for RegKeyGuard {
    fn drop(&mut self) {
        if !self.0.is_null() {
            // SAFETY: Valid HKEY opened by `RegOpenKeyExW`.
            unsafe {
                RegCloseKey(self.0);
            }
        }
    }
}

fn read_reg_string(
    root: HKEY,
    subkey: &str,
    value_name: Option<&str>,
    wow64_flag: u32,
) -> Option<String> {
    let sub_w = to_wide_null(subkey);
    let mut hkey: HKEY = null_mut();
    // SAFETY: Read-only registry open with explicit WOW64 view flag.
    let st = unsafe {
        RegOpenKeyExW(
            root,
            sub_w.as_ptr(),
            0,
            KEY_QUERY_VALUE | wow64_flag,
            &mut hkey,
        )
    };
    if st != 0 || hkey.is_null() {
        return None;
    }
    let _guard = RegKeyGuard(hkey);
    let val_w = value_name.map(to_wide_null);
    let val_ptr = val_w.as_ref().map(|v| v.as_ptr()).unwrap_or(null());
    let mut reg_type: u32 = 0;
    let mut byte_len: u32 = 0;
    // SAFETY: Query required byte size.
    if unsafe {
        RegQueryValueExW(
            hkey,
            val_ptr,
            null_mut(),
            &mut reg_type,
            null_mut(),
            &mut byte_len,
        )
    } != 0
        || reg_type != REG_SZ
        || byte_len == 0
        || byte_len > 65536
    {
        return None;
    }
    let mut buf = vec![0u16; (byte_len as usize).div_ceil(2) + 1];
    // SAFETY: Buffer is large enough for `byte_len` bytes.
    if unsafe {
        RegQueryValueExW(
            hkey,
            val_ptr,
            null_mut(),
            &mut reg_type,
            buf.as_mut_ptr().cast(),
            &mut byte_len,
        )
    } != 0
    {
        return None;
    }
    Some(from_wide_nul(&buf))
}

fn add_install_candidate(paths: &mut Vec<String>, raw: Option<String>) {
    let Some(value) = raw else {
        return;
    };
    let mut path = value.trim().trim_matches('"').to_string();
    if path.is_empty() || !pp_core::config::is_safe_path_string(&path) {
        return;
    }
    if !path.to_ascii_lowercase().ends_with(".exe") {
        let joined = Path::new(&path).join(pp_core::DEFAULT_GAME_EXE_NAME);
        path = joined.to_string_lossy().into_owned();
    }
    if let Ok(selected) = validate_game_executable_path(&path)
        && let Some(dir) = Path::new(&selected).parent()
    {
        let dll = dir.join(pp_core::EXPECTED_UNITY_DLL_NAME);
        if validate_unity_player_path(&dll.to_string_lossy()).is_ok() {
            paths.push(selected);
        }
    }
}

fn collect_install_paths(root: HKEY, wow64_flag: u32) -> Vec<String> {
    let mut paths = Vec::new();
    add_install_candidate(
        &mut paths,
        read_reg_string(
            root,
            &format!(r"{LAUNCHER_REG_KEY}\hyg_cn"),
            Some("GameInstallPath"),
            wow64_flag,
        ),
    );
    add_install_candidate(
        &mut paths,
        read_reg_string(
            root,
            &format!(r"{APPS_REG_KEY}App Paths\PetitPlanet.exe"),
            None,
            wow64_flag,
        ),
    );

    let uninstall_key = format!(r"{APPS_REG_KEY}Uninstall");
    let uninst_w = to_wide_null(&uninstall_key);
    let mut hkey: HKEY = null_mut();
    // SAFETY: Read-only enumeration of Uninstall subkeys.
    if unsafe {
        RegOpenKeyExW(
            root,
            uninst_w.as_ptr(),
            0,
            KEY_ENUMERATE_SUB_KEYS | KEY_QUERY_VALUE | wow64_flag,
            &mut hkey,
        )
    } == 0
        && !hkey.is_null()
    {
        let _guard = RegKeyGuard(hkey);
        let mut index = 0u32;
        let mut name_buf = [0u16; 260];
        loop {
            let mut name_len = name_buf.len() as u32;
            // SAFETY: Enumerates subkeys into fixed 260-u16 buffer.
            let st = unsafe {
                RegEnumKeyExW(
                    hkey,
                    index,
                    name_buf.as_mut_ptr(),
                    &mut name_len,
                    null_mut(),
                    null_mut(),
                    null_mut(),
                    null_mut(),
                )
            };
            if st != 0 {
                break;
            }
            index += 1;
            let key_name = from_wide_slice(&name_buf[..name_len as usize]);
            let lower = key_name.to_ascii_lowercase();
            if !lower.starts_with("hyg_") && !lower.starts_with("petitplanet") {
                continue;
            }
            add_install_candidate(
                &mut paths,
                read_reg_string(
                    root,
                    &format!(r"{uninstall_key}\{key_name}"),
                    Some("InstallLocation"),
                    wow64_flag,
                ),
            );
        }
    }
    paths
}

pub fn find_installation() -> Option<String> {
    let mut seen = HashSet::<String>::new();
    for &hive in &[HKEY_CURRENT_USER, HKEY_LOCAL_MACHINE] {
        for &view in &[KEY_WOW64_64KEY, KEY_WOW64_32KEY] {
            for path in collect_install_paths(hive, view) {
                let key = path.to_ascii_lowercase();
                if !seen.insert(key) {
                    continue;
                }
                if let Ok(validated) = validate_protected_target(&path, None) {
                    return Some(validated.canonical_exe_path);
                }
            }
        }
    }
    None
}

pub fn check_launcher(candidate: &GameCandidate) -> (bool, String) {
    let default_detail = "启动器已退出，按已验签安装目录核对。".to_string();
    // SAFETY: Limited query on parent PID.
    let raw = unsafe { OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION, 0, candidate.parent_pid) };
    let Some(parent) = OwnedHandle::from_raw(raw) else {
        return (last_win32_error() == 87, default_detail);
    };
    let Ok(parent_created) = get_process_creation_time(parent.raw()) else {
        return (false, default_detail);
    };
    if parent_created > candidate.created {
        return (true, default_detail);
    }
    let mut buf = vec![0u16; 32768];
    let mut count = buf.len() as u32;
    // SAFETY: Valid parent handle and buffer.
    if unsafe { QueryFullProcessImageNameW(parent.raw(), 0, buf.as_mut_ptr(), &mut count) } == 0 {
        return (false, default_detail);
    }
    let parent_path = from_wide_slice(&buf[..count as usize]);
    let Some(install) = read_reg_string(
        HKEY_CURRENT_USER,
        LAUNCHER_REG_KEY,
        Some("InstallPath"),
        KEY_WOW64_64KEY,
    )
    .or_else(|| {
        read_reg_string(
            HKEY_CURRENT_USER,
            LAUNCHER_REG_KEY,
            Some("InstallPath"),
            KEY_WOW64_32KEY,
        )
    }) else {
        return (false, default_detail);
    };
    let expected = Path::new(&install).join("launcher.exe");
    if !parent_path.eq_ignore_ascii_case(&expected.to_string_lossy()) {
        return (false, default_detail);
    }
    let (auth_ok, _, _, _) = verify_file_authenticode(&parent_path, EXPECTED_EXE_PUBLISHERS);
    if !auth_ok {
        return (false, default_detail);
    }
    (true, "已核对启动器路径、创建时间和签名。".to_string())
}

pub fn same_executable(selected: &str, candidate: &str) -> Result<bool, String> {
    let share = FILE_SHARE_READ | FILE_SHARE_WRITE | FILE_SHARE_DELETE;
    let left = OpenOptions::new()
        .read(true)
        .share_mode(share)
        .open(selected)
        .map_err(|e| e.to_string())?;
    let right = OpenOptions::new()
        .read(true)
        .share_mode(share)
        .open(candidate)
        .map_err(|e| e.to_string())?;
    same_file(&left, &right)
}

pub fn check_game_already_running(
    canonical_exe_path: &str,
) -> (RunningInstanceCheckResult, Option<String>) {
    let selected = match validate_game_executable_path(canonical_exe_path) {
        Ok(p) => p,
        Err(e) => return (RunningInstanceCheckResult::CheckFailed, Some(e)),
    };
    let target_name = Path::new(&selected)
        .file_name()
        .and_then(|s| s.to_str())
        .unwrap_or(pp_core::DEFAULT_GAME_EXE_NAME);

    // SAFETY: Enumerating processes via Toolhelp32 snapshot.
    let raw_snap = unsafe { CreateToolhelp32Snapshot(TH32CS_SNAPPROCESS, 0) };
    let Some(snap) = OwnedHandle::from_raw(raw_snap) else {
        let err = last_win32_error();
        logger::log_error("Process", "CreateToolhelp32Snapshot failed", err);
        return (
            RunningInstanceCheckResult::CheckFailed,
            Some(format!(
                "无法枚举系统运行进程以确认是否已有游戏实例 (Win32={err})。"
            )),
        );
    };

    // SAFETY: POD struct initialization.
    let mut entry: PROCESSENTRY32W = unsafe { std::mem::zeroed() };
    entry.dwSize = std::mem::size_of::<PROCESSENTRY32W>() as u32;
    let mut more = unsafe { Process32FirstW(snap.raw(), &mut entry) != 0 };
    while more {
        let exe_name = from_wide_nul(&entry.szExeFile);
        if exe_name.eq_ignore_ascii_case(target_name) {
            let pid = entry.th32ProcessID;
            // SAFETY: Query process image name with limited rights.
            let raw_h = unsafe {
                OpenProcess(
                    PROCESS_QUERY_LIMITED_INFORMATION | PROCESS_SYNCHRONIZE,
                    0,
                    pid,
                )
            };
            let Some(h) = OwnedHandle::from_raw(raw_h) else {
                let err = last_win32_error();
                if err == 87 {
                    // Process exited during enumeration
                    more = unsafe { Process32NextW(snap.raw(), &mut entry) != 0 };
                    continue;
                }
                return (
                    RunningInstanceCheckResult::CheckFailed,
                    Some("无法确认同名进程的实际映像路径，请检查进程权限。".to_string()),
                );
            };
            let mut buf = vec![0u16; 32768];
            let mut len = buf.len() as u32;
            let ok = unsafe { QueryFullProcessImageNameW(h.raw(), 0, buf.as_mut_ptr(), &mut len) };
            if ok == 0 {
                // Check if process exited
                if unsafe { WaitForSingleObject(h.raw(), 0) } == 0 {
                    more = unsafe { Process32NextW(snap.raw(), &mut entry) != 0 };
                    continue;
                }
                return (
                    RunningInstanceCheckResult::CheckFailed,
                    Some("无法确认同名进程的实际映像路径，请检查进程权限。".to_string()),
                );
            }
            let cand_path = from_wide_slice(&buf[..len as usize]);
            match same_executable(&selected, &cand_path) {
                Ok(true) => {
                    return (
                        RunningInstanceCheckResult::AlreadyRunning,
                        Some(format!("所选游戏已在运行 (PID: {pid})，请先关闭该实例。")),
                    );
                }
                Ok(false) => {}
                Err(_) => {
                    return (
                        RunningInstanceCheckResult::CheckFailed,
                        Some("无法核对同名进程的文件标识，已中止启动。".to_string()),
                    );
                }
            }
        }
        more = unsafe { Process32NextW(snap.raw(), &mut entry) != 0 };
    }
    enumeration_end(last_win32_error())
}
fn enumeration_end(code: i32) -> (RunningInstanceCheckResult, Option<String>) {
    if code == 18 {
        (RunningInstanceCheckResult::NotRunning, None)
    } else {
        (
            RunningInstanceCheckResult::CheckFailed,
            Some(format!("进程枚举中断 (Win32={code})，请重试。")),
        )
    }
}
#[test]
fn only_no_more_files_is_success() {
    for code in [0, 5, 6, 87, 299] {
        assert!(matches!(
            enumeration_end(code).0,
            RunningInstanceCheckResult::CheckFailed
        ));
    }
    assert!(matches!(
        enumeration_end(18).0,
        RunningInstanceCheckResult::NotRunning
    ));
}
