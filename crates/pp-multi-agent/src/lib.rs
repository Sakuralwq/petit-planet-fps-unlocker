//! PetitPlanet local multi-instance isolation agent.
//!
//! Scope (verified on 国服 1.0.0 / mhypbase.dll SHA-256 fc45c8c1…9c9ca6, 2026-12-27):
//! The client's engine-base module `mhypbase.dll` asks the kernel for a named manual-reset event
//! `HoYoG-<token>-MSG::5_0` while booting. A second process receives the same object with
//! `ERROR_ALREADY_EXISTS` and takes the hard-error path (`Multiple games are detected`, Error Code
//! (3,0,0)). Interposing only `CreateEventW` and giving each instance a private anonymous event
//! for that guard name removes the *local* restriction. Nothing on disk is modified.
//!
//!
//! Design constraints:
//! - default-off: nothing happens unless the unlocker explicitly injects this DLL into a game;
//! - process-private: only the importing process' IAT slot for KERNEL32!CreateEventW is changed;
//! - minimal: every other API and every other event name passes straight through;
//! - session events report initialization status. Files are diagnostic only.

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
use windows_sys::Win32::System::Memory::{
    MEM_COMMIT, MEMORY_BASIC_INFORMATION, PAGE_EXECUTE_READ, PAGE_EXECUTE_READWRITE,
    PAGE_EXECUTE_WRITECOPY, PAGE_GUARD, PAGE_NOACCESS, PAGE_READONLY, PAGE_READWRITE,
    PAGE_WRITECOPY, VirtualProtect, VirtualQuery,
};
use windows_sys::Win32::System::ProcessStatus::{GetModuleInformation, MODULEINFO};
use windows_sys::Win32::System::Threading::{CreateThread, GetCurrentProcess};

type CreateEventWFn = unsafe extern "system" fn(*mut c_void, i32, i32, *const u16) -> HANDLE;

static REAL_CREATE_EVENT_W: AtomicPtr<c_void> = AtomicPtr::new(std::ptr::null_mut());
// Worker owns the reporting handles. Callbacks publish only a sticky atomic
// result. A late failure always wins while the worker is observing startup.
static RESULT: std::sync::atomic::AtomicU32 = std::sync::atomic::AtomicU32::new(0);
struct Reporter([HANDLE; 6]);
impl Drop for Reporter {
    fn drop(&mut self) {
        for h in self.0 {
            if !h.is_null() {
                unsafe {
                    CloseHandle(h);
                }
            }
        }
    }
}
impl Reporter {
    fn open() -> Option<Self> {
        use windows_sys::Win32::System::Threading::{
            EVENT_MODIFY_STATE, GetCurrentProcess, GetProcessTimes, OpenEventW,
        };
        let mut created = unsafe { std::mem::zeroed::<windows_sys::Win32::Foundation::FILETIME>() };
        let (mut exit, mut kernel, mut user) = (created, created, created);
        if unsafe {
            GetProcessTimes(
                GetCurrentProcess(),
                &mut created,
                &mut exit,
                &mut kernel,
                &mut user,
            )
        } == 0
        {
            return None;
        }
        let time = ((created.dwHighDateTime as u64) << 32) | created.dwLowDateTime as u64;
        let mut events = Self([std::ptr::null_mut(); 6]);
        for (slot, tag) in events.0.iter_mut().zip([
            "armed",
            "ready",
            "failed",
            "cleanup-ok",
            "cleanup-failed",
            "cleanup-notrun",
        ]) {
            let name = wide(&format!(
                r"Local\PP.Health.1.{}.{time}.{tag}",
                std::process::id()
            ));
            *slot = unsafe { OpenEventW(EVENT_MODIFY_STATE, 0, name.as_ptr()) };
            if slot.is_null() {
                return None;
            }
        }
        Some(events)
    }
    fn send(&self, i: usize) {
        unsafe {
            windows_sys::Win32::System::Threading::SetEvent(self.0[i]);
        }
    }
}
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
        if private.is_null() || err != 0 {
            RESULT.store(2, Ordering::Release);
        } else {
            let _ = RESULT.compare_exchange(0, 1, Ordering::AcqRel, Ordering::Acquire);
        }
        unsafe {
            SetLastError(err);
        }
        return private;
    }
    unsafe { real(attributes, manual_reset, initial_state, name) }
}

const IMAGE_DIRECTORY_ENTRY_IMPORT: usize = 1;

trait PeView {
    fn image_size(&self) -> u64;
    fn read(&self, offset: u64, out: &mut [u8]) -> bool;
}

fn view_span(view: &dyn PeView, offset: u64, len: usize) -> bool {
    let Ok(len) = u64::try_from(len) else {
        return false;
    };
    match offset.checked_add(len) {
        Some(end) => end <= view.image_size(),
        None => false,
    }
}

fn view_u16(view: &dyn PeView, offset: u64) -> Option<u16> {
    if !view_span(view, offset, 2) {
        return None;
    }
    let mut bytes = [0u8; 2];
    view.read(offset, &mut bytes)
        .then(|| u16::from_le_bytes(bytes))
}

fn view_u32(view: &dyn PeView, offset: u64) -> Option<u32> {
    if !view_span(view, offset, 4) {
        return None;
    }
    let mut bytes = [0u8; 4];
    view.read(offset, &mut bytes)
        .then(|| u32::from_le_bytes(bytes))
}

fn view_u64(view: &dyn PeView, offset: u64) -> Option<u64> {
    if !view_span(view, offset, 8) {
        return None;
    }
    let mut bytes = [0u8; 8];
    view.read(offset, &mut bytes)
        .then(|| u64::from_le_bytes(bytes))
}

/// Bounded, NUL-terminated C string read from an RVA. Fails if the RVA is outside the image,
/// if no NUL appears within `max_len`, or if any page in the span is unreadable.
fn view_cstr(view: &dyn PeView, rva: u64, max_len: usize) -> Option<Vec<u8>> {
    if rva == 0 || max_len == 0 || rva >= view.image_size() {
        return None;
    }
    let mut out = Vec::new();
    for i in 0..max_len {
        let off = rva.checked_add(i as u64)?;
        if off >= view.image_size() {
            return None;
        }
        let mut b = [0u8; 1];
        if !view.read(off, &mut b) {
            return None;
        }
        if b[0] == 0 {
            return Some(out);
        }
        out.push(b[0]);
    }
    None
}

fn readable_protect(protect: u32) -> bool {
    matches!(
        protect & 0xFF,
        PAGE_READONLY
            | PAGE_READWRITE
            | PAGE_WRITECOPY
            | PAGE_EXECUTE_READ
            | PAGE_EXECUTE_READWRITE
            | PAGE_EXECUTE_WRITECOPY
    )
}

/// Live module view: every read is bounded by SizeOfImage and verified page-by-page with
/// VirtualQuery for committed, readable, non-guard memory before copying.
struct ProcessImage {
    base: *const u8,
    size: u64,
}

impl PeView for ProcessImage {
    fn image_size(&self) -> u64 {
        self.size
    }

    fn read(&self, offset: u64, out: &mut [u8]) -> bool {
        if out.is_empty() {
            return offset <= self.size;
        }
        if self.base.is_null() {
            return false;
        }
        let Some(end) = offset.checked_add(out.len() as u64) else {
            return false;
        };
        if end > self.size {
            return false;
        }
        let base_addr = self.base as usize;
        let Some(abs_end) = base_addr.checked_add(end as usize) else {
            return false;
        };
        if abs_end <= base_addr {
            return false;
        }
        let mut cur = offset;
        while cur < end {
            let mut mbi: MEMORY_BASIC_INFORMATION = unsafe { std::mem::zeroed() };
            let addr = unsafe { self.base.add(cur as usize) };
            let want = std::mem::size_of::<MEMORY_BASIC_INFORMATION>();
            // SAFETY: Query only; address lies inside the mapped module range bounded above.
            let got = unsafe { VirtualQuery(addr.cast(), &mut mbi, want) };
            if got != want
                || mbi.State != MEM_COMMIT
                || (mbi.Protect & (PAGE_NOACCESS | PAGE_GUARD)) != 0
                || !readable_protect(mbi.Protect)
            {
                return false;
            }
            let region_start = mbi.BaseAddress as usize;
            let Some(region_end) = region_start.checked_add(mbi.RegionSize) else {
                return false;
            };
            let addr_usize = addr as usize;
            if region_start > addr_usize || region_end <= addr_usize {
                return false;
            }
            let next_abs = region_end.min(abs_end);
            let next_off = (next_abs - base_addr) as u64;
            if next_off <= cur {
                return false;
            }
            cur = next_off;
        }
        // SAFETY: the full span was bounded and verified readable above.
        unsafe {
            std::ptr::copy_nonoverlapping(
                self.base.add(offset as usize),
                out.as_mut_ptr(),
                out.len(),
            );
        }
        true
    }
}

unsafe fn patch_slot(slot: *mut *mut c_void, new_value: *mut c_void) -> bool {
    let mut old_protect = 0u32;
    // SAFETY: slot lies in the target module's IAT page, validated by the bounded reader.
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

/// Bounded import-directory walk that locates mhypbase.dll's IAT slot(s) for
/// KERNEL32!CreateEventW. Every header, descriptor, thunk array, and C string access is
/// range/overflow checked and returns an error on truncation or missing terminators.
fn find_patch_slots(
    view: &dyn PeView,
    expected_addr: *mut c_void,
) -> Result<Vec<(u64, *mut c_void)>, String> {
    if view.image_size() < 0x100 {
        return Err("image too small".into());
    }
    if view_u16(view, 0) != Some(0x5A4D) {
        return Err("bad DOS header".into());
    }
    let lfanew = view_u32(view, 0x3C).ok_or("truncated DOS header")? as u64;
    if !(0x40..=0x1000).contains(&lfanew) {
        return Err("bad NT header offset".into());
    }
    if view_u32(view, lfanew) != Some(0x0000_4550)
        || view_u16(view, lfanew + 4) != Some(0x8664)
        || view_u16(view, lfanew + 24) != Some(0x020B)
    {
        return Err("not PE32+ x64".into());
    }
    let directories =
        view_u32(view, lfanew + 24 + 108).ok_or("truncated optional header")? as usize;
    if directories <= IMAGE_DIRECTORY_ENTRY_IMPORT {
        return Err("no import directory".into());
    }
    let dir_off = lfanew + 24 + 112 + 8 * IMAGE_DIRECTORY_ENTRY_IMPORT as u64;
    let dir_rva = view_u32(view, dir_off).ok_or("truncated import directory")? as u64;
    let dir_size = view_u32(view, dir_off + 4).ok_or("truncated import directory")? as u64;
    if dir_rva == 0 || dir_size < 20 {
        return Err("empty import directory".into());
    }
    let dir_end = dir_rva
        .checked_add(dir_size)
        .ok_or("import directory overflow")?;
    if dir_end > view.image_size() {
        return Err("import directory out of bounds".into());
    }
    let max_desc = ((dir_size as usize) / 20).min(512);
    if max_desc == 0 {
        return Err("empty import directory".into());
    }
    let image_size = view.image_size();
    let mut slots = Vec::new();
    let mut terminated = false;
    for desc_idx in 0..max_desc {
        let desc_off = dir_rva
            .checked_add((desc_idx as u64).saturating_mul(20))
            .ok_or("import descriptor overflow")?;
        if desc_off
            .checked_add(20)
            .is_none_or(|end| end > dir_end || end > image_size)
        {
            return Err("import descriptor out of bounds".into());
        }
        let original_first_thunk =
            view_u32(view, desc_off).ok_or("import descriptor unreadable")? as u64;
        let name_rva = view_u32(view, desc_off + 12).ok_or("import descriptor unreadable")? as u64;
        let first_thunk =
            view_u32(view, desc_off + 16).ok_or("import descriptor unreadable")? as u64;
        if name_rva == 0 {
            terminated = true;
            break;
        }
        let dll_name =
            view_cstr(view, name_rva, 256).ok_or("invalid or unterminated import DLL name")?;
        if !dll_name.eq_ignore_ascii_case(b"KERNEL32.dll") {
            continue;
        }
        let lookup_rva = if original_first_thunk != 0 {
            original_first_thunk
        } else {
            first_thunk
        };
        if lookup_rva == 0 || first_thunk == 0 {
            continue;
        }
        if lookup_rva >= image_size || first_thunk >= image_size {
            return Err("thunk table out of bounds".into());
        }
        let max_thunks = ((image_size - lookup_rva) / 8).min(8192) as usize;
        if max_thunks == 0 {
            return Err("thunk table out of bounds".into());
        }
        let mut thunk_terminated = false;
        for idx in 0..max_thunks {
            let thunk_off = lookup_rva
                .checked_add((idx as u64).saturating_mul(8))
                .ok_or("thunk offset overflow")?;
            let thunk = view_u64(view, thunk_off).ok_or("thunk table out of bounds")?;
            if thunk == 0 {
                thunk_terminated = true;
                break;
            }
            if thunk & (1u64 << 63) != 0 {
                continue; // imported by ordinal
            }
            if thunk >= image_size {
                return Err("import name RVA out of bounds".into());
            }
            let hint_name_rva = thunk.checked_add(2).ok_or("import hint/name overflow")?;
            let fn_name =
                view_cstr(view, hint_name_rva, 256).ok_or("invalid or unterminated import name")?;
            if fn_name != b"CreateEventW" {
                continue;
            }
            let slot_rva = first_thunk
                .checked_add((idx as u64).saturating_mul(8))
                .ok_or("import slot overflow")?;
            if slot_rva.checked_add(8).is_none_or(|end| end > image_size) {
                return Err("import slot out of bounds".into());
            }
            let original = view_u64(view, slot_rva).ok_or("import slot unreadable")?;
            let original_ptr = original as usize as *mut c_void;
            let hook_ptr = hook_create_event_w as *const () as *mut c_void;
            if original_ptr == expected_addr || original_ptr == hook_ptr {
                slots.push((slot_rva, original_ptr));
            } else {
                return Err("unexpected component state".into());
            }
        }
        if !thunk_terminated {
            return Err("thunk table has no terminator within bounds".into());
        }
    }
    if !terminated {
        return Err("import descriptor has no terminator within bounds".into());
    }
    Ok(slots)
}

/// Patch only mhypbase.dll's IAT slot(s) for KERNEL32!CreateEventW. Returns number patched.
unsafe fn patch_mhypbase(base: *mut c_void) -> Result<u32, String> {
    let mut info: MODULEINFO = unsafe { std::mem::zeroed() };
    let want = std::mem::size_of::<MODULEINFO>() as u32;
    // SAFETY: base is the module handle of the just-loaded mhypbase.dll in this process.
    let got = unsafe { GetModuleInformation(GetCurrentProcess(), base, &mut info, want) };
    if got == 0 || info.lpBaseOfDll != base || info.SizeOfImage < 0x100 {
        return Err("module bounds unavailable".into());
    }
    let view = ProcessImage {
        base: base.cast::<u8>(),
        size: info.SizeOfImage as u64,
    };
    let kernel32 = unsafe { GetModuleHandleW(wide("kernel32.dll").as_ptr()) };
    if kernel32.is_null() {
        return Err("kernel32 not loaded".into());
    }
    let expected = unsafe { GetProcAddress(kernel32, c"CreateEventW".as_ptr().cast()) };
    let Some(expected_fn) = expected else {
        return Err("CreateEventW not exported".into());
    };
    let expected_addr = expected_fn as *const () as *mut c_void;
    let slots = find_patch_slots(&view, expected_addr)?;
    if slots.is_empty() {
        return Ok(0);
    }
    let hook_addr = hook_create_event_w as *const () as *mut c_void;
    let mut patched = 0u32;
    for (slot_rva, original) in slots {
        if original == hook_addr {
            patched += 1;
            continue;
        }
        REAL_CREATE_EVENT_W.store(original, Ordering::Release);
        let slot_ptr = unsafe { base.cast::<u8>().add(slot_rva as usize) }.cast::<*mut c_void>();
        if unsafe { patch_slot(slot_ptr, hook_addr) } {
            patched += 1;
        } else {
            return Err(format!("VirtualProtect failed at slot rva 0x{slot_rva:X}"));
        }
    }
    Ok(patched)
}

// Loader notifications have no ownership of image memory. Never parse, queue,
// retain or modify the supplied image inside a loader callback.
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

// The notification contains borrowed pointers, not a validated readable span.
// Count events only. No pointer is followed or retained, even on malformed input.
static NOTIFICATIONS: std::sync::atomic::AtomicU32 = std::sync::atomic::AtomicU32::new(CLOSED);
const CLOSED: u32 = 1 << 31;
/// Sentinel for "unregister notification never ran": registration failed, the worker returned
/// before `Registration` existed, or cleanup was never reached. Never treat this as success.
const UNREGISTER_NEVER: i32 = i32::MIN;
static UNREGISTER_STATUS: std::sync::atomic::AtomicI32 =
    std::sync::atomic::AtomicI32::new(UNREGISTER_NEVER);

/// Event index in `Reporter`: 3 = cleanup-ok, 4 = cleanup-failed, 5 = cleanup-notrun.
fn cleanup_event_index(status: i32) -> usize {
    if status == UNREGISTER_NEVER {
        5
    } else if status >= 0 {
        3
    } else {
        4
    }
}

fn send_cleanup_event(report: &Reporter, status: i32) {
    report.send(cleanup_event_index(status));
}
fn count_notification() {
    let _ = NOTIFICATIONS.try_update(Ordering::AcqRel, Ordering::Acquire, |n| {
        (n < CLOSED - 1).then(|| n + 1)
    });
}
unsafe extern "system" fn dll_notify(
    reason: u32,
    data: *const LdrNotificationData,
    _ctx: *mut c_void,
) {
    if reason == 1 && !data.is_null() {
        count_notification();
    }
}
type Unregister = unsafe extern "system" fn(*mut c_void) -> i32;
struct Registration {
    cookie: *mut c_void,
    unregister: Unregister,
}
impl Drop for Registration {
    fn drop(&mut self) {
        NOTIFICATIONS.fetch_or(CLOSED, Ordering::AcqRel);
        // No callback owns a reference to this stack object.
        let status = unsafe { (self.unregister)(self.cookie) };
        UNREGISTER_STATUS.store(status, Ordering::Release);
        if status < 0 {
            RESULT.store(2, Ordering::Release);
            #[cfg(not(test))]
            log_line(&format!("notification cleanup failed status={status:#x}"));
        }
    }
}

unsafe extern "system" fn worker(_param: *mut c_void) -> u32 {
    let Some(report) = Reporter::open() else {
        return 1;
    };
    let outcome = std::panic::catch_unwind(std::panic::AssertUnwindSafe(|| run_startup(&report)))
        .unwrap_or(1);
    let outcome = if RESULT.load(Ordering::Acquire) == 2 {
        1
    } else {
        outcome
    };
    let unregister_status = UNREGISTER_STATUS.load(Ordering::Acquire);
    // Three distinct outcomes: cleanup-ok only when unregister actually ran and returned >= 0;
    // cleanup-failed for a negative NTSTATUS; cleanup-notrun when registration never happened
    // (including registration failure). The host never labels the latter two as confirmed.
    send_cleanup_event(&report, unregister_status);
    report.send(if outcome == 0 { 1 } else { 2 });
    outcome
}
fn run_startup(report: &Reporter) -> u32 {
    init_log();
    log_line(&format!(
        "== PetitPlanetMultiAgent start pid={} ==",
        std::process::id()
    ));
    // Register the loader notification first. The ntdll export is resolved dynamically so the
    // import table stays minimal.
    let _registration = if let Some(ntdll) = NonNullModule::get("ntdll.dll")
        && let Some(reg_addr) = unsafe {
            GetProcAddress(
                ntdll.as_ptr(),
                c"LdrRegisterDllNotification".as_ptr().cast(),
            )
        } {
        // SAFETY: signature matches the documented ntdll export on Windows 10/11 x64.
        let reg: LdrRegisterFn = unsafe { std::mem::transmute(reg_addr) };
        let Some(end) = (unsafe {
            GetProcAddress(
                ntdll.as_ptr(),
                c"LdrUnregisterDllNotification".as_ptr().cast(),
            )
        }) else {
            return 1;
        };
        let unregister: Unregister = unsafe { std::mem::transmute(end) };
        let mut cookie: *mut c_void = std::ptr::null_mut();
        let status = unsafe { reg(0, dll_notify, std::ptr::null_mut(), &mut cookie) };
        if status < 0 || cookie.is_null() {
            log_line(&format!(
                "notification registration failed status={status:#x}"
            ));
            return 1;
        }
        let owner = Registration { cookie, unregister };
        NOTIFICATIONS.store(0, Ordering::Release);
        report.send(0);
        owner
    } else {
        return 1;
    };
    let start = Instant::now();
    loop {
        if RESULT.load(Ordering::Acquire) == 2 {
            return 1;
        }
        if PATCH_STATE.load(Ordering::Acquire) == 2 {
            if RESULT.load(Ordering::Acquire) == 1 {
                return 0;
            }
            if start.elapsed() > Duration::from_secs(35) {
                return 2;
            }
            std::thread::sleep(Duration::from_millis(40));
            continue;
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
                    continue;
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
        std::thread::sleep(Duration::from_millis(40));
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
            if th.is_null() {
                STARTED.store(false, Ordering::Release);
                return 0;
            }
            {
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
    struct SliceView<'a> {
        data: &'a [u8],
        declared: u64,
    }
    impl super::PeView for SliceView<'_> {
        fn image_size(&self) -> u64 {
            self.declared
        }
        fn read(&self, offset: u64, out: &mut [u8]) -> bool {
            if out.is_empty() {
                return offset <= self.declared;
            }
            let Some(end) = offset.checked_add(out.len() as u64) else {
                return false;
            };
            if end > self.declared || end as usize > self.data.len() {
                return false;
            }
            out.copy_from_slice(&self.data[offset as usize..end as usize]);
            true
        }
    }

    fn put_u16(buf: &mut [u8], off: usize, value: u16) {
        buf[off..off + 2].copy_from_slice(&value.to_le_bytes());
    }
    fn put_u32(buf: &mut [u8], off: usize, value: u32) {
        buf[off..off + 4].copy_from_slice(&value.to_le_bytes());
    }
    fn put_u64(buf: &mut [u8], off: usize, value: u64) {
        buf[off..off + 8].copy_from_slice(&value.to_le_bytes());
    }

    fn synthetic_pe() -> Vec<u8> {
        let mut b = vec![0u8; 0x400];
        put_u16(&mut b, 0, 0x5A4D);
        put_u32(&mut b, 0x3C, 0x80);
        put_u32(&mut b, 0x80, 0x0000_4550);
        put_u16(&mut b, 0x84, 0x8664);
        put_u16(&mut b, 0x80 + 24, 0x020B);
        put_u32(&mut b, 0x80 + 24 + 108, 16);
        let dd = 0x80 + 24 + 112;
        put_u32(&mut b, dd + 8, 0x200); // import directory RVA
        put_u32(&mut b, dd + 12, 40); // two descriptors: KERNEL32 + terminator
        // Descriptor 0
        put_u32(&mut b, 0x200, 0x240); // OriginalFirstThunk
        put_u32(&mut b, 0x200 + 12, 0x280); // Name RVA
        put_u32(&mut b, 0x200 + 16, 0x260); // FirstThunk
        // Descriptor 1 is all zero (terminator)
        b[0x280..0x280 + 12].copy_from_slice(b"KERNEL32.dll");
        put_u64(&mut b, 0x240, 0x2A0);
        put_u64(&mut b, 0x250, 0);
        put_u64(&mut b, 0x260, 0x1000);
        put_u64(&mut b, 0x270, 0);
        put_u16(&mut b, 0x2A0, 0);
        b[0x2A2..0x2A2 + 13].copy_from_slice(b"CreateEventW\0");
        b
    }

    #[test]
    fn v4_p0_2_bounded_metadata_reader_rejects_truncation_and_bad_rvas() {
        use super::*;
        let good = synthetic_pe();
        let expected = 0x1000usize as *mut c_void;
        let view = SliceView {
            data: &good,
            declared: good.len() as u64,
        };
        let slots = find_patch_slots(&view, expected).unwrap();
        assert_eq!(slots.len(), 1);
        assert_eq!(slots[0].0, 0x260);

        // Declared SizeOfImage larger than the readable slice: every read must fail closed.
        let short = SliceView {
            data: &good[..0x100],
            declared: good.len() as u64,
        };
        assert!(find_patch_slots(&short, expected).is_err());

        for cut in [0x10usize, 0x40, 0x90, 0x110, 0x210, 0x282, 0x2A5] {
            let truncated = SliceView {
                data: &good[..cut],
                declared: good.len() as u64,
            };
            assert!(find_patch_slots(&truncated, expected).is_err(), "cut={cut}");
        }

        // e_lfanew far beyond the image.
        let mut huge = good.clone();
        put_u32(&mut huge, 0x3C, 0x7FFF_FFFF);
        assert!(
            find_patch_slots(
                &SliceView {
                    data: &huge,
                    declared: huge.len() as u64
                },
                expected
            )
            .is_err()
        );

        // Import directory RVA huge / overflowing.
        let mut huge_dir = good.clone();
        put_u32(&mut huge_dir, 0x80 + 24 + 112 + 8, 0xFFFF_FFF0);
        assert!(
            find_patch_slots(
                &SliceView {
                    data: &huge_dir,
                    declared: huge_dir.len() as u64
                },
                expected
            )
            .is_err()
        );

        // Thunk lookup RVA out of range.
        let mut huge_thunk = good.clone();
        put_u32(&mut huge_thunk, 0x200, 0x0000_0FF0);
        put_u32(&mut huge_thunk, 0x200 + 16, 0x0000_0FE0);
        assert!(
            find_patch_slots(
                &SliceView {
                    data: &huge_thunk,
                    declared: huge_thunk.len() as u64
                },
                expected
            )
            .is_err()
        );

        // FirstThunk slot outside image.
        let mut huge_slot = good.clone();
        put_u32(&mut huge_slot, 0x200 + 16, 0x0000_03F8);
        assert!(
            find_patch_slots(
                &SliceView {
                    data: &huge_slot,
                    declared: huge_slot.len() as u64
                },
                expected
            )
            .is_err()
        );

        // No NUL terminator in DLL name within 256 bytes.
        let mut long_name = vec![0x41u8; 0x400];
        long_name[..good.len()].copy_from_slice(&good);
        for byte in &mut long_name[0x280..0x280 + 256] {
            *byte = b'A';
        }
        assert!(
            find_patch_slots(
                &SliceView {
                    data: &long_name,
                    declared: long_name.len() as u64
                },
                expected
            )
            .is_err()
        );

        // No terminator in thunk array: fill all remaining slots with a valid name RVA.
        let mut no_thunk_term = good.clone();
        for off in (0x240..0x260).step_by(8) {
            put_u64(&mut no_thunk_term, off, 0x2A0);
        }
        let end_view = SliceView {
            data: &no_thunk_term,
            declared: 0x260,
        };
        assert!(find_patch_slots(&end_view, expected).is_err());

        // Import descriptor without terminator (one descriptor fills the whole table).
        let mut no_desc_term = good.clone();
        put_u32(&mut no_desc_term, 0x80 + 24 + 112 + 8 + 4, 20);
        // Directory size 20 means max_desc == 1; descriptor 0 is non-zero so no terminator fits.
        assert!(
            find_patch_slots(
                &SliceView {
                    data: &no_desc_term,
                    declared: no_desc_term.len() as u64
                },
                expected
            )
            .is_err()
        );

        // Unterminated function name within 256 bytes.
        let mut long_fn = vec![0u8; 0x600];
        long_fn[..good.len()].copy_from_slice(&good);
        for byte in &mut long_fn[0x2A2..0x2A2 + 256] {
            *byte = b'B';
        }
        assert!(
            find_patch_slots(
                &SliceView {
                    data: &long_fn,
                    declared: long_fn.len() as u64
                },
                expected
            )
            .is_err()
        );
    }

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

#[test]
fn v2_notification_teardown_never_dereferences_data() {
    use std::sync::atomic::AtomicU32;
    static RELEASED: AtomicU32 = AtomicU32::new(0);
    unsafe extern "system" fn release(_: *mut c_void) -> i32 {
        RELEASED.fetch_add(1, Ordering::Relaxed);
        0
    }
    for round in 1..=64 {
        let reg = Registration {
            cookie: std::ptr::dangling_mut(),
            unregister: release,
        };
        NOTIFICATIONS.store(0, Ordering::Release);
        let other = std::thread::spawn(|| {
            for _ in 0..32 {
                unsafe {
                    dll_notify(1, std::ptr::dangling(), std::ptr::null_mut());
                }
            }
        });
        drop(reg);
        other.join().unwrap();
        let count = NOTIFICATIONS.load(Ordering::Acquire);
        unsafe {
            dll_notify(1, std::ptr::dangling(), std::ptr::null_mut());
        }
        assert_eq!(NOTIFICATIONS.load(Ordering::Acquire), count);
        assert_eq!(RELEASED.load(Ordering::Relaxed), round);
    }
    // Hold the mock unregister open until another thread has sent late notifications.
    static SYNC: std::sync::OnceLock<std::sync::Barrier> = std::sync::OnceLock::new();
    unsafe extern "system" fn pending_release(_: *mut c_void) -> i32 {
        let barrier = SYNC.get().unwrap();
        barrier.wait();
        barrier.wait();
        0
    }
    let gate = SYNC.get_or_init(|| std::sync::Barrier::new(2));
    NOTIFICATIONS.store(CLOSED - 2, Ordering::Release);
    count_notification();
    count_notification();
    assert_eq!(NOTIFICATIONS.load(Ordering::Acquire), CLOSED - 1);
    let sender = std::thread::spawn(move || {
        gate.wait();
        for reason in [1, 2, 0, u32::MAX, 1] {
            unsafe { dll_notify(reason, std::ptr::dangling(), std::ptr::null_mut()) };
        }
        gate.wait();
    });
    drop(Registration {
        cookie: std::ptr::dangling_mut(),
        unregister: pending_release,
    });
    sender.join().unwrap();
    assert_eq!(NOTIFICATIONS.load(Ordering::Acquire), u32::MAX);
    assert_eq!(UNREGISTER_STATUS.load(Ordering::Acquire), 0);
    println!("barrier: 5 notifications during pending unregister, count saturated, gate closed");
    // Fixed interleaving: release while the callback has observed an open gate.
    unsafe extern "system" fn fail(_: *mut c_void) -> i32 {
        unsafe {
            dll_notify(1, std::ptr::dangling(), std::ptr::null_mut());
        }
        -7
    }
    NOTIFICATIONS.store(0, Ordering::Release);
    unsafe {
        dll_notify(1, std::ptr::null(), std::ptr::null_mut());
    }
    assert_eq!(NOTIFICATIONS.load(Ordering::Acquire), 0);
    count_notification();
    let observed = NOTIFICATIONS.load(Ordering::Acquire);
    drop(Registration {
        cookie: std::ptr::dangling_mut(),
        unregister: fail,
    });
    assert!(
        NOTIFICATIONS
            .compare_exchange(observed, observed + 1, Ordering::AcqRel, Ordering::Acquire)
            .is_err()
    );
    count_notification();
    assert_eq!(NOTIFICATIONS.load(Ordering::Acquire), CLOSED | 1);
    assert_eq!(UNREGISTER_STATUS.load(Ordering::Acquire), -7);
    assert_eq!(RESULT.load(Ordering::Acquire), 2);
    println!("64 registrations released, simulated unregister=-7 late notifications rejected");
}

#[test]
fn v5_f8_cleanup_events_cover_never_unregistered_failure_and_success() {
    use std::ptr::null;
    use windows_sys::Win32::System::Threading::{CreateEventW, ResetEvent, WaitForSingleObject};
    let mut handles = [std::ptr::null_mut(); 6];
    for h in handles.iter_mut() {
        *h = unsafe { CreateEventW(null(), 1, 0, null()) };
        assert!(!h.is_null(), "create unnamed event failed");
    }
    let report = Reporter(handles);
    // Registration failure / never-unregistered cleanup must signal the distinct not-run event,
    // never cleanup-ok. Negative NTSTATUS is cleanup-failed; non-negative is cleanup-ok.
    for (status, expected_index, label) in [
        (UNREGISTER_NEVER, 5usize, "never-unregistered"),
        (-7, 4usize, "unregister-failed"),
        (0, 3usize, "unregister-success"),
    ] {
        for &h in &report.0 {
            unsafe { ResetEvent(h) };
        }
        send_cleanup_event(&report, status);
        for (index, &h) in report.0.iter().enumerate() {
            let signaled = unsafe { WaitForSingleObject(h, 0) } == 0;
            assert_eq!(
                signaled,
                index == expected_index,
                "{label}: status={status:#x} signaled index {index}, expected {expected_index}"
            );
        }
    }
}
