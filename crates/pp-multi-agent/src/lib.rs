//! PetitPlanet local multi-instance isolation agent.
//!
//! Scope (verified on 国服 1.0.0 / mhypbase.dll SHA-256 fc45c8c1…9c9ca6, 2026-12-27):
//! The client's engine-base module `mhypbase.dll` asks the kernel for a named manual-reset event
//! `HoYoG-<token>-MSG::5_0` while booting. A second process receives the same object with
//! `ERROR_ALREADY_EXISTS` and takes the hard-error path (`Multiple games are detected`, Error Code
//! (3,0,0)). Interposing only `CreateEventW` and giving each instance a private anonymous event
//! for that guard name removes the *local* restriction. Nothing on disk is modified.
//!
//! This does NOT lift the server-side single-active-session rule for an account: once a second
//! session enters the world, the service can evict the first one.
//!
//! Design constraints:
//! - default-off: nothing happens unless the unlocker explicitly injects this DLL into a game;
//! - process-private: only the importing process' IAT slot for KERNEL32!CreateEventW is changed;
//! - minimal: every other API and every other event name passes straight through;
//! - fail-closed reporting: the patch result is written to a log for the caller to verify.

#![allow(clippy::missing_safety_doc)]
#![allow(non_snake_case)]

use std::ffi::c_void;
use std::fs::{File, OpenOptions};
use std::io::Write;
use std::path::PathBuf;
use std::sync::atomic::{AtomicBool, AtomicPtr, Ordering};
use std::sync::{Mutex, OnceLock};
use std::time::{Duration, Instant, SystemTime};

use windows_sys::Win32::Foundation::{CloseHandle, GetLastError, HANDLE, HMODULE, SetLastError};
use windows_sys::Win32::System::LibraryLoader::{
    DisableThreadLibraryCalls, GetModuleHandleW, GetProcAddress,
};
use windows_sys::Win32::System::Memory::{PAGE_READWRITE, VirtualProtect};
use windows_sys::Win32::System::Threading::CreateThread;

type CreateEventWFn = unsafe extern "system" fn(*mut c_void, i32, i32, *const u16) -> HANDLE;

static REAL_CREATE_EVENT_W: AtomicPtr<c_void> = AtomicPtr::new(std::ptr::null_mut());
static STARTED: AtomicBool = AtomicBool::new(false);
/// 0 = not yet, 1 = patch in progress, 2 = patched.
static PATCH_STATE: std::sync::atomic::AtomicU32 = std::sync::atomic::AtomicU32::new(0);
/// Hard bounds for per-instance audit logs. No resident pruning thread: cleanup runs once in the
/// existing worker during initialization and only touches old files with our exact name.
const MAX_LOG_FILES: usize = 32;
const MAX_LOG_FILE_BYTES: u64 = 64 * 1024;
const MIN_PRUNE_AGE: Duration = Duration::from_secs(60 * 60);
struct AgentLog {
    file: File,
    bytes: u64,
}
static LOG: OnceLock<Option<Mutex<AgentLog>>> = OnceLock::new();

fn wide(s: &str) -> Vec<u16> {
    s.encode_utf16().chain(std::iter::once(0)).collect()
}

fn log_line(line: &str) {
    if line.len() > 512 {
        return;
    }
    if let Some(Some(log)) = LOG.get()
        && let Ok(mut state) = log.lock()
    {
        let need = line.len() as u64 + 1;
        if state.bytes.saturating_add(need) > MAX_LOG_FILE_BYTES {
            return;
        }
        if state.file.write_all(line.as_bytes()).is_ok() && state.file.write_all(b"\n").is_ok() {
            state.bytes += need;
        }
    }
}

fn default_log_path(pid: u32) -> PathBuf {
    let base = std::env::var_os("ProgramData")
        .map(PathBuf::from)
        .unwrap_or_else(|| PathBuf::from(r"C:\ProgramData"));
    base.join("PetitPlanetMultiAgent")
        .join("logs")
        .join(format!("agent-{pid}.log"))
}

fn managed_log_pid(name: &str) -> Option<u32> {
    let digits = name.strip_prefix("agent-")?.strip_suffix(".log")?;
    if digits.is_empty() || !digits.bytes().all(|b| b.is_ascii_digit()) {
        return None;
    }
    digits.parse().ok()
}

/// Best-effort bounded history: at most `max_files - 1` old regular `agent-<digits>.log` files are
/// kept to reserve the current slot, and only files older than `min_age` are removed so
/// concurrently starting instances never delete each other's live logs. Errors are ignored.
fn prune_logs_at(dir: &std::path::Path, now: SystemTime, max_files: usize, min_age: Duration) {
    let Ok(read_dir) = std::fs::read_dir(dir) else {
        return;
    };
    let mut managed: Vec<(SystemTime, PathBuf)> = Vec::new();
    for entry in read_dir.flatten() {
        let path = entry.path();
        let Some(name) = path.file_name().and_then(|n| n.to_str()) else {
            continue;
        };
        if managed_log_pid(name).is_none() {
            continue;
        }
        let Ok(meta) = std::fs::symlink_metadata(&path) else {
            continue;
        };
        if meta.file_type().is_symlink() || !meta.file_type().is_file() {
            continue;
        }
        let modified = meta.modified().unwrap_or(SystemTime::UNIX_EPOCH);
        managed.push((modified, path));
    }
    let keep_existing = max_files.saturating_sub(1);
    if managed.len() <= keep_existing {
        return;
    }
    managed.sort_by_key(|(t, _)| *t);
    let remove_count = managed.len() - keep_existing;
    for (modified, path) in managed.into_iter().take(remove_count) {
        let age = now.duration_since(modified).unwrap_or(Duration::ZERO);
        if age >= min_age {
            let _ = std::fs::remove_file(path);
        }
    }
}

fn init_log() {
    let _ = LOG.get_or_init(|| {
        let pid = std::process::id();
        let path = default_log_path(pid);
        if let Some(parent) = path.parent() {
            let _ = std::fs::create_dir_all(parent);
            prune_logs_at(parent, SystemTime::now(), MAX_LOG_FILES, MIN_PRUNE_AGE);
        }
        OpenOptions::new()
            .write(true)
            .create(true)
            .truncate(true)
            .open(&path)
            .ok()
            .map(|file| Mutex::new(AgentLog { file, bytes: 0 }))
    });
}
/// Narrow name predicate: the engine-base guard event observed at mhypbase.dll+0x1326D6.
/// `HoYoG-<opaque token>-MSG::<major>_<minor>`; the opaque token may change between builds.
fn is_guard_event_name(name: *const u16) -> bool {
    if name.is_null() {
        return false;
    }
    // SAFETY: Win32 NUL-terminated UTF-16 string supplied by the caller of CreateEventW.
    let mut len = 0usize;
    while unsafe { *name.add(len) } != 0 {
        len += 1;
        if len > 1024 {
            return false;
        }
    }
    let slice = unsafe { std::slice::from_raw_parts(name, len) };
    let Ok(s) = String::from_utf16(slice) else {
        return false;
    };
    s.starts_with("HoYoG-") && s.contains("-MSG::")
}

unsafe extern "system" fn hook_create_event_w(
    attributes: *mut c_void,
    manual_reset: i32,
    initial_state: i32,
    name: *const u16,
) -> HANDLE {
    let real_ptr = REAL_CREATE_EVENT_W.load(Ordering::Acquire);
    if real_ptr.is_null() {
        unsafe {
            SetLastError(1);
        }
        return std::ptr::null_mut();
    }
    // SAFETY: pointer was read from the target module's own CreateEventW slot.
    let real: CreateEventWFn = unsafe { std::mem::transmute(real_ptr) };
    if is_guard_event_name(name) {
        // Isolate the session namespace: create an unnamed event owned only by this process.
        // The engine-base module still gets a valid manual-reset event and ERROR_SUCCESS.
        let private = unsafe { real(attributes, manual_reset, initial_state, std::ptr::null()) };
        let err = unsafe { GetLastError() };
        log_line(&format!(
            "guard-event isolated pid={} requested_present={} private_handle={:?} err={}",
            std::process::id(),
            !name.is_null(),
            private,
            err
        ));
        return private;
    }
    unsafe { real(attributes, manual_reset, initial_state, name) }
}

#[repr(C)]
struct ImageDosHeader {
    e_magic: u16,
    _pad: [u16; 29],
    e_lfanew: i32,
}

#[repr(C)]
struct ImageFileHeader {
    machine: u16,
    number_of_sections: u16,
    time_date_stamp: u32,
    pointer_to_symbol_table: u32,
    number_of_symbols: u32,
    size_of_optional_header: u16,
    characteristics: u16,
}

#[repr(C)]
struct ImageOptionalHeader64Prefix {
    magic: u16,
    major_linker: u8,
    minor_linker: u8,
    size_of_code: u32,
    size_of_initialized_data: u32,
    size_of_uninitialized_data: u32,
    address_of_entry_point: u32,
    base_of_code: u32,
    image_base: u64,
    section_alignment: u32,
    file_alignment: u32,
    major_os: u16,
    minor_os: u16,
    major_image: u16,
    minor_image: u16,
    major_subsystem: u16,
    minor_subsystem: u16,
    win32_version: u32,
    size_of_image: u32,
    size_of_headers: u32,
    checksum: u32,
    subsystem: u16,
    dll_characteristics: u16,
    size_of_stack_reserve: u64,
    size_of_stack_commit: u64,
    size_of_heap_reserve: u64,
    size_of_heap_commit: u64,
    loader_flags: u32,
    number_of_rva_and_sizes: u32,
    data_directory: [ImageDataDirectory; 16],
}

#[repr(C)]
#[derive(Clone, Copy)]
struct ImageDataDirectory {
    virtual_address: u32,
    size: u32,
}

#[repr(C)]
struct ImageImportDescriptor {
    original_first_thunk: u32,
    time_date_stamp: u32,
    forwarder_chain: u32,
    name: u32,
    first_thunk: u32,
}

#[repr(C)]
struct ImageNtHeaders64Prefix {
    signature: u32,
    file_header: ImageFileHeader,
    optional_header: ImageOptionalHeader64Prefix,
}

const IMAGE_DIRECTORY_ENTRY_IMPORT: usize = 1;

fn read_cstr(bytes: *const u8) -> Vec<u8> {
    let mut out = Vec::new();
    if bytes.is_null() {
        return out;
    }
    for i in 0..256 {
        // SAFETY: caller guarantees mapped module memory covers the NUL-terminated import name.
        let b = unsafe { *bytes.add(i) };
        if b == 0 {
            break;
        }
        out.push(b);
    }
    out
}

unsafe fn patch_slot(slot: *mut *mut c_void, new_value: *mut c_void) -> bool {
    let mut old_protect = 0u32;
    // SAFETY: slot lies in the target module's writable-in-this-process IAT page.
    let ok = unsafe {
        VirtualProtect(
            slot.cast(),
            std::mem::size_of::<*mut c_void>(),
            PAGE_READWRITE,
            &mut old_protect,
        )
    };
    if ok == 0 {
        return false;
    }
    unsafe {
        *slot = new_value;
    }
    let mut ignored = 0u32;
    unsafe {
        VirtualProtect(
            slot.cast(),
            std::mem::size_of::<*mut c_void>(),
            old_protect,
            &mut ignored,
        );
    }
    true
}

/// Patch only mhypbase.dll's IAT slot(s) for KERNEL32!CreateEventW. Returns number patched.
unsafe fn patch_mhypbase(base: *mut c_void) -> Result<u32, String> {
    let base_bytes = base.cast::<u8>();
    let dos = unsafe { &*(base_bytes.cast::<ImageDosHeader>()) };
    if dos.e_magic != 0x5A4D || dos.e_lfanew < 0 || dos.e_lfanew > 0x1000 {
        return Err("bad DOS header".into());
    }
    let nt = unsafe {
        &*(base_bytes
            .add(dos.e_lfanew as usize)
            .cast::<ImageNtHeaders64Prefix>())
    };
    if nt.signature != 0x0000_4550 || nt.optional_header.magic != 0x020B {
        return Err("not PE32+ x64".into());
    }
    if nt.optional_header.number_of_rva_and_sizes as usize <= IMAGE_DIRECTORY_ENTRY_IMPORT {
        return Err("no import directory".into());
    }
    let dir = nt.optional_header.data_directory[IMAGE_DIRECTORY_ENTRY_IMPORT];
    if dir.virtual_address == 0 || dir.size == 0 {
        return Err("empty import directory".into());
    }
    let kernel32 = unsafe { GetModuleHandleW(wide("kernel32.dll").as_ptr()) };
    if kernel32.is_null() {
        return Err("kernel32 not loaded".into());
    }
    let expected = unsafe { GetProcAddress(kernel32, c"CreateEventW".as_ptr().cast()) };
    let Some(expected_fn) = expected else {
        return Err("CreateEventW not exported".into());
    };
    let expected_addr = expected_fn as *const () as *mut c_void;
    let mut patched = 0u32;
    let mut desc_idx = 0usize;
    loop {
        let desc = unsafe {
            &*base_bytes
                .add(dir.virtual_address as usize)
                .cast::<ImageImportDescriptor>()
                .add(desc_idx)
        };
        if desc.name == 0 {
            break;
        }
        desc_idx += 1;
        if desc_idx > 512 {
            return Err("import descriptor walk runaway".into());
        }
        let dll_name = read_cstr(unsafe { base_bytes.add(desc.name as usize) });
        if !dll_name.eq_ignore_ascii_case(b"KERNEL32.dll")
            && !dll_name.eq_ignore_ascii_case(b"KERNEL32.DLL")
        {
            continue;
        }
        let lookup_rva = if desc.original_first_thunk != 0 {
            desc.original_first_thunk
        } else {
            desc.first_thunk
        };
        let mut idx = 0usize;
        loop {
            let thunk = unsafe { *(base_bytes.add(lookup_rva as usize).cast::<u64>().add(idx)) };
            if thunk == 0 {
                break;
            }
            idx += 1;
            if idx > 8192 {
                return Err("thunk walk runaway".into());
            }
            if thunk & (1u64 << 63) != 0 {
                continue; // imported by ordinal
            }
            let by_name = unsafe { base_bytes.add(thunk as usize).add(2) };
            let fn_name = read_cstr(by_name);
            if fn_name != b"CreateEventW" {
                continue;
            }
            let slot = unsafe {
                base_bytes
                    .add(desc.first_thunk as usize)
                    .cast::<*mut c_void>()
                    .add(idx - 1)
            };
            let original: *mut c_void = unsafe { *slot };
            if original == expected_addr {
                REAL_CREATE_EVENT_W.store(original, Ordering::Release);
                let hook_addr = hook_create_event_w as *const () as *mut c_void;
                if unsafe { patch_slot(slot, hook_addr) } {
                    patched += 1;
                    log_line(&format!(
                        "patched pid={} module=mhypbase.dll base={:?} iat_slot_rva=0x{:X} original={:?} hook={:?}",
                        std::process::id(),
                        base,
                        desc.first_thunk.wrapping_add(((idx - 1) as u32) * 8),
                        original,
                        hook_addr
                    ));
                } else {
                    return Err(format!(
                        "VirtualProtect failed at slot rva 0x{:X}",
                        desc.first_thunk
                    ));
                }
            } else if original == hook_create_event_w as *const () as *mut c_void {
                patched += 1; // already ours
            } else {
                log_line(&format!(
                    "skip pid={} slot points to unexpected {:?} (expected {:?})",
                    std::process::id(),
                    original,
                    expected_addr
                ));
            }
        }
    }
    Ok(patched)
}

// ---- Early patch: LdrRegisterDllNotification fires when mhypbase.dll is mapped, before its
// entry point executes. Polling GetModuleHandleW alone was measured to succeed only ~7.2 s after
// injection, leaving a very narrow margin before the guard event call; this path removes the race.
#[repr(C)]
struct LdrUstr {
    length: u16,
    maximum_length: u16,
    buffer: *const u16,
}

#[repr(C)]
struct LdrNotificationData {
    flags: u32,
    full_dll_name: *const LdrUstr,
    base_dll_name: *const LdrUstr,
    dll_base: *mut c_void,
    size_of_image: u32,
}

type LdrNotifyFn = unsafe extern "system" fn(u32, *const LdrNotificationData, *mut c_void);
type LdrRegisterFn =
    unsafe extern "system" fn(u32, LdrNotifyFn, *mut c_void, *mut *mut c_void) -> i32;

unsafe extern "system" fn dll_notify(
    reason: u32,
    data: *const LdrNotificationData,
    _ctx: *mut c_void,
) {
    const LDR_DLL_NOTIFICATION_REASON_LOADED: u32 = 1;
    if reason != LDR_DLL_NOTIFICATION_REASON_LOADED || data.is_null() {
        return;
    }
    let data = unsafe { &*data };
    if data.base_dll_name.is_null() || data.dll_base.is_null() {
        return;
    }
    let ustr = unsafe { &*data.base_dll_name };
    if ustr.buffer.is_null() || ustr.length == 0 || ustr.length > 256 {
        return;
    }
    let name = unsafe { std::slice::from_raw_parts(ustr.buffer, (ustr.length / 2) as usize) };
    let Ok(name) = String::from_utf16(name) else {
        return;
    };
    if !name.eq_ignore_ascii_case("mhypbase.dll") {
        return;
    }
    if PATCH_STATE
        .compare_exchange(0, 1, Ordering::AcqRel, Ordering::Acquire)
        .is_err()
    {
        return;
    }
    log_line(&format!(
        "notify pid={} mhypbase mapped base={:?}",
        std::process::id(),
        data.dll_base
    ));
    match unsafe { patch_mhypbase(data.dll_base) } {
        Ok(n) if n > 0 => {
            PATCH_STATE.store(2, Ordering::Release);
            log_line(&format!(
                "ready pid={} patched_slots={} via=loader-notification",
                std::process::id(),
                n
            ));
        }
        Ok(_) => {
            PATCH_STATE.store(0, Ordering::Release);
        }
        Err(e) => {
            log_line(&format!(
                "ERROR pid={} notification patch failed: {e}",
                std::process::id()
            ));
        }
    }
}
unsafe extern "system" fn worker(_param: *mut c_void) -> u32 {
    init_log();
    log_line(&format!(
        "== PetitPlanetMultiAgent start pid={} ==",
        std::process::id()
    ));
    // Register the loader notification first. The ntdll export is resolved dynamically so the
    // import table stays minimal.
    if let Some(ntdll) = NonNullModule::get("ntdll.dll")
        && let Some(reg_addr) = unsafe {
            GetProcAddress(
                ntdll.as_ptr(),
                c"LdrRegisterDllNotification".as_ptr().cast(),
            )
        }
    {
        // SAFETY: signature matches the documented ntdll export on Windows 10/11 x64.
        let reg: LdrRegisterFn = unsafe { std::mem::transmute(reg_addr) };
        let mut cookie: *mut c_void = std::ptr::null_mut();
        let status = unsafe { reg(0, dll_notify, std::ptr::null_mut(), &mut cookie) };
        log_line(&format!(
            "notify-register pid={} status=0x{:08X} cookie={:?}",
            std::process::id(),
            status as u32,
            cookie
        ));
    }
    let start = Instant::now();
    loop {
        if PATCH_STATE.load(Ordering::Acquire) == 2 {
            return 0;
        }
        let module = unsafe { GetModuleHandleW(wide("mhypbase.dll").as_ptr()) };
        if !module.is_null()
            && PATCH_STATE
                .compare_exchange(0, 1, Ordering::AcqRel, Ordering::Acquire)
                .is_ok()
        {
            match unsafe { patch_mhypbase(module) } {
                Ok(n) if n > 0 => {
                    PATCH_STATE.store(2, Ordering::Release);
                    log_line(&format!(
                        "ready pid={} patched_slots={} waited_ms={} via=poll",
                        std::process::id(),
                        n,
                        start.elapsed().as_millis()
                    ));
                    return 0;
                }
                Ok(_) => {
                    PATCH_STATE.store(0, Ordering::Release);
                }
                Err(e) => {
                    log_line(&format!(
                        "ERROR pid={} patch failed: {e}",
                        std::process::id()
                    ));
                    PATCH_STATE.store(0, Ordering::Release);
                    return 1;
                }
            }
        }
        if start.elapsed() > Duration::from_secs(30) {
            log_line(&format!(
                "ERROR pid={} timed out waiting for mhypbase.dll",
                std::process::id()
            ));
            return 2;
        }
        std::thread::sleep(Duration::from_millis(1));
    }
}

/// Tiny non-owning module-handle wrapper so the worker can resolve ntdll exports without
/// pulling in additional windows-sys feature areas.
struct NonNullModule(std::ptr::NonNull<c_void>);
impl NonNullModule {
    fn get(name: &str) -> Option<Self> {
        let m = unsafe { GetModuleHandleW(wide(name).as_ptr()) };
        std::ptr::NonNull::new(m).map(Self)
    }
    fn as_ptr(&self) -> HMODULE {
        self.0.as_ptr() as HMODULE
    }
}
/// # Safety
/// Called by the Windows loader. Only minimal Win32 calls run under the loader lock; all Rust
/// allocation/logging happens on the worker thread.
#[unsafe(no_mangle)]
pub unsafe extern "system" fn DllMain(hinst: HMODULE, reason: u32, _reserved: *mut c_void) -> i32 {
    const DLL_PROCESS_ATTACH: u32 = 1;
    if reason == DLL_PROCESS_ATTACH {
        unsafe {
            DisableThreadLibraryCalls(hinst);
        }
        if !STARTED.swap(true, Ordering::AcqRel) {
            let th = unsafe {
                CreateThread(
                    std::ptr::null(),
                    0,
                    Some(worker),
                    std::ptr::null_mut(),
                    0,
                    std::ptr::null_mut(),
                )
            };
            if !th.is_null() {
                unsafe {
                    CloseHandle(th);
                }
            }
        }
    }
    1
}

#[cfg(test)]
mod tests {
    fn utf16(s: &str) -> Vec<u16> {
        s.encode_utf16().chain(std::iter::once(0)).collect()
    }
    #[test]
    fn guard_name_matches_only_engine_message_namespace() {
        let good = utf16("HoYoG-LGd2lXEMa6B-MSG::5_0");
        assert!(super::is_guard_event_name(good.as_ptr()));
        let changed_token = utf16("HoYoG-ABCDEF012345-MSG::9_9");
        assert!(super::is_guard_event_name(changed_token.as_ptr()));
        for bad in [
            "",
            "HoYoG-",
            "Local\\HoYoG-abc-MSG::1_0",
            "HoYoG-abc-OTHER::1_0",
            "UnityCrashHandler_1",
        ] {
            let s = utf16(bad);
            assert!(!super::is_guard_event_name(s.as_ptr()), "{bad}");
        }
        assert!(!super::is_guard_event_name(std::ptr::null()));
    }

    #[test]
    fn logs_are_bounded_oldest_owned_only_and_never_delete_live_or_foreign_files() {
        use std::time::{Duration, SystemTime};
        let dir = std::env::temp_dir().join(format!(
            "pp-multi-agent-log-test-{}-{}",
            std::process::id(),
            SystemTime::now()
                .duration_since(SystemTime::UNIX_EPOCH)
                .unwrap()
                .as_nanos()
        ));
        std::fs::create_dir_all(&dir).unwrap();
        let now = SystemTime::now();
        let old = now - Duration::from_secs(7200);
        // 40 managed files: 39 old + 1 fresh (a concurrently starting instance).
        for i in 0..40u32 {
            let p = dir.join(format!("agent-{}.log", 1000 + i));
            let f = std::fs::File::create(&p).unwrap();
            let mtime = if i == 39 {
                now
            } else {
                old - Duration::from_secs(u64::from(40 - i))
            };
            f.set_times(std::fs::FileTimes::new().set_modified(mtime))
                .unwrap();
        }
        for foreign in [
            "notes.txt",
            "agent-abc.log",
            "agent-12.log.bak",
            "agent-.log",
        ] {
            let p = dir.join(foreign);
            let f = std::fs::File::create(&p).unwrap();
            f.set_times(std::fs::FileTimes::new().set_modified(old))
                .unwrap();
        }
        let foreign_dir = dir.join("agent-9999.log");
        std::fs::create_dir(&foreign_dir).unwrap();
        super::prune_logs_at(&dir, now, 32, Duration::from_secs(3600));
        let mut managed = Vec::new();
        for e in std::fs::read_dir(&dir).unwrap().flatten() {
            let name = e.file_name().to_string_lossy().into_owned();
            if super::managed_log_pid(&name).is_some() {
                if e.file_type().unwrap().is_file() {
                    managed.push(name);
                } else {
                    assert_eq!(
                        name, "agent-9999.log",
                        "pruner must ignore directory lookalike"
                    );
                }
            }
        }
        assert_eq!(managed.len(), 31, "keep_existing = max_files - 1");
        // Newest managed file (fresh concurrent instance) is never removed.
        assert!(dir.join("agent-1039.log").exists());
        // Oldest managed files were the only deletions.
        assert!(!dir.join("agent-1000.log").exists());
        assert!(!dir.join("agent-1008.log").exists());
        // Foreign names and directory-shaped lookalikes remain untouched.
        for keep in [
            "notes.txt",
            "agent-abc.log",
            "agent-12.log.bak",
            "agent-.log",
        ] {
            assert!(dir.join(keep).exists(), "{keep}");
        }
        assert!(foreign_dir.is_dir());
        assert_eq!(super::MAX_LOG_FILES, 32);
        assert_eq!(super::MAX_LOG_FILE_BYTES, 65_536);
        let _ = std::fs::remove_dir_all(&dir);
    }
}
