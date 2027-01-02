#![cfg_attr(all(not(test), feature = "minimal"), no_std)]
#![allow(non_snake_case)]
#![allow(clippy::missing_safety_doc)]

//! Minimal in-process frame-rate maintenance agent.
//!
//! Injected once into a freshly created (or already running) game process. It proves its own
//! identity through the host-provided SHA-256 of the module file and exposes a per-PID named
//! pipe. The host sends the verified RVA and target/background values; this module re-verifies
//! the loaded UnityPlayer.dll image size, maintains the target int32 in-process, and restores
//! the original game value on stop or host disconnect. It does not hide itself or hook engine
//! code.

#[cfg(all(not(test), feature = "minimal"))]
use core::panic::PanicInfo;

use core::ffi::c_void;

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
pub const RESTORE_ALREADY_ORIGINAL: u32 = 2;
pub const RESTORE_SKIPPED_CHANGED: u32 = 3;
pub const RESTORE_FAILED: u32 = 4;

pub const MIN_FPS: i32 = 1;
pub const MAX_FPS: i32 = 1000;
const INVALID_TIMEOUT_MS: u64 = 5000;

#[repr(C)]
#[derive(Clone, Copy)]
pub struct AgentRequest {
    pub magic: u32,
    pub version: u32,
    pub kind: u32,
    pub seq: u32,
    pub target_fps: i32,
    pub desired_fps: i32,
    pub background_fps: i32,
    pub rva: u32,
    pub expected_size: u32,
    pub flags: u32,
}

#[repr(C)]
#[derive(Clone, Copy)]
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

impl AgentReply {
    fn new(seq: u32) -> Self {
        Self {
            magic: MAGIC,
            version: PROTOCOL_VERSION,
            seq,
            state: STATE_WAITING,
            effective_fps: 0,
            original_fps: 0,
            last_error: 0,
            restore: RESTORE_NONE,
            base_low: 0,
            base_high: 0,
        }
    }
}

pub fn valid_fps(v: i32) -> bool {
    (MIN_FPS..=MAX_FPS).contains(&v)
}

pub fn sane_observed(v: i32) -> bool {
    v == -1 || valid_fps(v)
}

#[derive(Clone, Copy, PartialEq, Eq, Debug)]
pub enum Step {
    Unchanged,
    Write(i32),
    Invalid(i32),
    ReadError(i32),
    WriteError(i32),
    ReadbackMismatch(i32),
    TooManyInvalid,
}

/// Pure target-value maintenance and restore policy. Kept independent of Win32 for synthetic
/// tests covering resets, invalid values, target updates and safe restore decisions.
#[derive(Clone, Copy, Debug)]
pub struct Maintainer {
    pub original: i32,
    pub desired: i32,
    pub last_written: Option<i32>,
    pub effective: i32,
    invalid_since: Option<u64>,
    pub active: bool,
}

impl Maintainer {
    pub fn start(original: i32, desired: i32) -> Result<Self, i32> {
        if !sane_observed(original) {
            return Err(299);
        }
        if !valid_fps(desired) {
            return Err(87);
        }
        Ok(Self {
            original,
            desired,
            last_written: None,
            effective: original,
            invalid_since: None,
            active: true,
        })
    }

    /// Decides what to do after reading `current`. Writes are always to `desired`; values outside
    /// the game-safe range are never propagated back.
    fn observe_at(&mut self, current: i32, now_ms: u64) -> Step {
        if !sane_observed(current) {
            let since = *self.invalid_since.get_or_insert(now_ms);
            if now_ms.saturating_sub(since) >= INVALID_TIMEOUT_MS {
                self.active = false;
                return Step::TooManyInvalid;
            }
            return Step::Invalid(current);
        }
        self.invalid_since = None;
        self.effective = current;
        if current != self.desired {
            Step::Write(self.desired)
        } else {
            Step::Unchanged
        }
    }

    pub fn record_write(&mut self, value: i32) {
        self.last_written = Some(value);
        self.effective = value;
    }

    pub fn set_desired(&mut self, desired: i32) -> bool {
        if valid_fps(desired) {
            self.desired = desired;
            true
        } else {
            false
        }
    }

    /// Restore only the value this agent itself wrote. If the game or user changed the target
    /// after our last write, leave it untouched and report `RESTORE_SKIPPED_CHANGED`.
    pub fn restore_plan(&self, current: i32) -> (Option<i32>, u32) {
        if !self.active {
            return (None, RESTORE_NONE);
        }
        if current == self.original {
            return (None, RESTORE_ALREADY_ORIGINAL);
        }
        if self.last_written == Some(current) && current != self.original {
            (Some(self.original), RESTORE_VERIFIED)
        } else {
            (None, RESTORE_SKIPPED_CHANGED)
        }
    }
}

#[cfg(all(not(test), feature = "minimal", windows))]
#[panic_handler]
fn panic(_info: &PanicInfo) -> ! {
    // Close any active pipe and exit only the agent thread so the host sees a bounded broken
    // pipe instead of a self-spinning panic loop that never releases the pipe.
    win::abort_current_thread()
}

#[cfg(all(not(test), feature = "minimal", not(windows)))]
#[panic_handler]
fn panic(_info: &PanicInfo) -> ! {
    loop {}
}

#[cfg(windows)]
mod win {
    use super::*;

    pub type Handle = *mut c_void;
    type Bool = i32;

    #[repr(C)]
    pub struct FileTime {
        pub low: u32,
        pub high: u32,
    }

    #[link(name = "kernel32")]
    unsafe extern "system" {
        pub fn GetCurrentProcess() -> Handle;
        pub fn GetCurrentProcessId() -> u32;
        pub fn OpenProcess(access: u32, inherit: i32, pid: u32) -> Handle;
        pub fn GetExitCodeProcess(process: Handle, exit_code: *mut u32) -> Bool;
        #[allow(dead_code)]
        pub fn ExitThread(exit_code: u32) -> !;
        pub fn GetProcessTimes(
            process: Handle,
            creation: *mut FileTime,
            exit: *mut FileTime,
            kernel: *mut FileTime,
            user: *mut FileTime,
        ) -> Bool;
        pub fn CreateThread(
            attrs: *const c_void,
            stack: usize,
            start: Option<unsafe extern "system" fn(*mut c_void) -> u32>,
            param: *mut c_void,
            flags: u32,
            tid: *mut u32,
        ) -> Handle;
        pub fn CloseHandle(handle: Handle) -> Bool;
        pub fn DisableThreadLibraryCalls(module: Handle) -> Bool;
        pub fn CreateNamedPipeW(
            name: *const u16,
            open_mode: u32,
            pipe_mode: u32,
            max_instances: u32,
            out_size: u32,
            in_size: u32,
            timeout: u32,
            security: *const c_void,
        ) -> Handle;
        pub fn ConnectNamedPipe(pipe: Handle, overlapped: *mut c_void) -> Bool;
        pub fn DisconnectNamedPipe(pipe: Handle) -> Bool;
        pub fn GetNamedPipeClientProcessId(pipe: Handle, client_pid: *mut u32) -> Bool;
        pub fn LocalFree(mem: *mut c_void) -> *mut c_void;
        pub fn PeekNamedPipe(
            pipe: Handle,
            buffer: *mut c_void,
            buffer_size: u32,
            bytes_read: *mut u32,
            total_available: *mut u32,
            bytes_left: *mut u32,
        ) -> Bool;
        pub fn ReadFile(
            file: Handle,
            buffer: *mut c_void,
            bytes: u32,
            read: *mut u32,
            overlapped: *mut c_void,
        ) -> Bool;
        pub fn WriteFile(
            file: Handle,
            buffer: *const c_void,
            bytes: u32,
            written: *mut u32,
            overlapped: *mut c_void,
        ) -> Bool;
        pub fn GetLastError() -> u32;
        pub fn Sleep(ms: u32);
        fn GetTickCount64() -> u64;
        pub fn GetModuleHandleW(name: *const u16) -> Handle;
        pub fn ReadProcessMemory(
            process: Handle,
            base: *const c_void,
            buffer: *mut c_void,
            size: usize,
            read: *mut usize,
        ) -> Bool;
        pub fn WriteProcessMemory(
            process: Handle,
            base: *mut c_void,
            buffer: *const c_void,
            size: usize,
            written: *mut usize,
        ) -> Bool;
    }

    #[link(name = "advapi32")]
    unsafe extern "system" {
        fn OpenProcessToken(process: Handle, access: u32, token: *mut Handle) -> Bool;
        fn GetTokenInformation(
            token: Handle,
            class: u32,
            info: *mut c_void,
            len: u32,
            ret_len: *mut u32,
        ) -> Bool;
        fn ConvertSidToStringSidW(sid: *mut c_void, sid_str: *mut *mut u16) -> Bool;
        fn ConvertStringSecurityDescriptorToSecurityDescriptorW(
            sddl: *const u16,
            revision: u32,
            sd: *mut *mut c_void,
            sd_size: *mut u32,
        ) -> Bool;
    }

    #[repr(C)]
    struct SecurityAttributes {
        length: u32,
        descriptor: *mut c_void,
        inherit: i32,
    }

    const ERROR_PIPE_CONNECTED: u32 = 535;
    const PIPE_ACCESS_DUPLEX: u32 = 0x0000_0003;
    const FILE_FLAG_FIRST_PIPE_INSTANCE: u32 = 0x0008_0000;
    const PIPE_REJECT_REMOTE_CLIENTS: u32 = 0x0000_0008;
    const TOKEN_QUERY: u32 = 0x0000_0008;
    const TOKEN_USER_CLASS: u32 = 1;
    const SDDL_REVISION_1: u32 = 1;

    static CURRENT_PIPE: core::sync::atomic::AtomicUsize = core::sync::atomic::AtomicUsize::new(0);
    static HOST_PID: core::sync::atomic::AtomicU32 = core::sync::atomic::AtomicU32::new(0);
    static WORKER_STARTED: core::sync::atomic::AtomicBool =
        core::sync::atomic::AtomicBool::new(false);

    /// Closes the active pipe (if any) and exits only this agent thread. Called from the
    /// no_std panic handler and never unwinds through game code.
    #[allow(dead_code)]
    pub fn abort_current_thread() -> ! {
        let raw = CURRENT_PIPE.swap(0, core::sync::atomic::Ordering::AcqRel) as Handle;
        if !raw.is_null() {
            unsafe {
                CloseHandle(raw);
            }
        }
        unsafe { ExitThread(70) }
    }

    fn append_ascii(out: &mut [u16; 256], pos: &mut usize, text: &[u8]) -> bool {
        for &b in text {
            if *pos + 1 >= out.len() {
                return false;
            }
            out[*pos] = b as u16;
            *pos += 1;
        }
        true
    }

    /// Builds the same fail-closed DACL shape as the HUD pipe: LocalSystem, Administrators, and
    /// the current user only. Any failure returns None and the caller refuses to create a pipe.
    fn build_pipe_security() -> Option<*mut c_void> {
        let mut token: Handle = core::ptr::null_mut();
        if unsafe { OpenProcessToken(GetCurrentProcess(), TOKEN_QUERY, &mut token) } == 0
            || token.is_null()
        {
            return None;
        }
        // 384 bytes, 8-byte aligned: enough for TOKEN_USER + any SID returned by TokenUser.
        let mut token_buf = [0u64; 48];
        let mut len: u32 = 0;
        let ok = unsafe {
            GetTokenInformation(
                token,
                TOKEN_USER_CLASS,
                token_buf.as_mut_ptr().cast(),
                core::mem::size_of_val(&token_buf) as u32,
                &mut len,
            )
        };
        unsafe {
            CloseHandle(token);
        }
        if ok == 0 || (len as usize) < core::mem::size_of::<usize>() {
            return None;
        }
        // TOKEN_USER starts with SID_AND_ATTRIBUTES whose first field is PSID.
        let sid = unsafe { *(token_buf.as_ptr() as *const *mut c_void) };
        if sid.is_null() {
            return None;
        }
        let mut sid_str: *mut u16 = core::ptr::null_mut();
        if unsafe { ConvertSidToStringSidW(sid, &mut sid_str) } == 0 || sid_str.is_null() {
            return None;
        }
        let mut sddl = [0u16; 256];
        let mut pos = 0usize;
        let mut built = append_ascii(&mut sddl, &mut pos, b"D:P(A;;GA;;;SY)(A;;GA;;;BA)(A;;GA;;;");
        let mut i = 0usize;
        if built {
            loop {
                let ch = unsafe { *sid_str.add(i) };
                if ch == 0 {
                    break;
                }
                if pos + 1 >= sddl.len() {
                    built = false;
                    break;
                }
                sddl[pos] = ch;
                pos += 1;
                i += 1;
            }
        }
        unsafe {
            LocalFree(sid_str.cast());
        }
        if !built || !append_ascii(&mut sddl, &mut pos, b")") || pos >= sddl.len() {
            return None;
        }
        sddl[pos] = 0;
        let mut descriptor: *mut c_void = core::ptr::null_mut();
        let ok = unsafe {
            ConvertStringSecurityDescriptorToSecurityDescriptorW(
                sddl.as_ptr(),
                SDDL_REVISION_1,
                &mut descriptor,
                core::ptr::null_mut(),
            )
        };
        if ok == 0 || descriptor.is_null() {
            None
        } else {
            Some(descriptor)
        }
    }

    const fn zero_u16() -> [u16; 128] {
        [0u16; 128]
    }

    fn push_ascii(buf: &mut [u16; 128], pos: &mut usize, text: &[u8]) -> bool {
        for &b in text {
            if *pos + 1 >= buf.len() {
                return false;
            }
            buf[*pos] = b as u16;
            *pos += 1;
        }
        true
    }

    fn push_decimal(buf: &mut [u16; 128], pos: &mut usize, mut value: u32) -> bool {
        let mut digits = [0u8; 10];
        let mut n = 0usize;
        if value == 0 {
            digits[0] = b'0';
            n = 1;
        } else {
            while value > 0 && n < digits.len() {
                digits[n] = b'0' + (value % 10) as u8;
                value /= 10;
                n += 1;
            }
        }
        while n > 0 {
            n -= 1;
            if *pos + 1 >= buf.len() {
                return false;
            }
            buf[*pos] = digits[n] as u16;
            *pos += 1;
        }
        true
    }

    fn push_hex16(buf: &mut [u16; 128], pos: &mut usize, value: u64) -> bool {
        const HEX: &[u8; 16] = b"0123456789ABCDEF";
        for shift in (0..16).rev() {
            if *pos + 1 >= buf.len() {
                return false;
            }
            buf[*pos] = HEX[((value >> (shift * 4)) & 0xF) as usize] as u16;
            *pos += 1;
        }
        true
    }

    pub fn build_pipe_name(buf: &mut [u16; 128]) -> Option<usize> {
        let mut pos = 0usize;
        let mut created = FileTime { low: 0, high: 0 };
        let mut e = FileTime { low: 0, high: 0 };
        let mut k = FileTime { low: 0, high: 0 };
        let mut u = FileTime { low: 0, high: 0 };
        let ok =
            unsafe { GetProcessTimes(GetCurrentProcess(), &mut created, &mut e, &mut k, &mut u) };
        let created = if ok != 0 {
            ((created.high as u64) << 32) | created.low as u64
        } else {
            0
        };
        let prefix = b"\\\\.\\pipe\\PetitPlanetFpsAgent.";
        if !push_ascii(buf, &mut pos, prefix)
            || !push_decimal(buf, &mut pos, unsafe { GetCurrentProcessId() })
            || !push_ascii(buf, &mut pos, b".")
            || !push_hex16(buf, &mut pos, created)
            || pos >= buf.len()
        {
            return None;
        }
        buf[pos] = 0;
        Some(pos)
    }

    fn wide(name: &[u8]) -> [u16; 32] {
        let mut out = [0u16; 32];
        let mut i = 0usize;
        while i < name.len() && i + 1 < out.len() {
            out[i] = name[i] as u16;
            i += 1;
        }
        out[i] = 0;
        out
    }

    fn read_u32_mem(process: Handle, addr: u64) -> Result<i32, i32> {
        let mut buf = [0u8; 4];
        let mut read: usize = 0;
        let ok = unsafe {
            ReadProcessMemory(
                process,
                addr as *const c_void,
                buf.as_mut_ptr().cast(),
                buf.len(),
                &mut read,
            )
        };
        if ok != 0 && read == 4 {
            Ok(i32::from_le_bytes(buf))
        } else {
            Err(if ok == 0 {
                unsafe { GetLastError() as i32 }
            } else {
                299
            })
        }
    }

    fn write_u32_mem(process: Handle, addr: u64, value: i32) -> Result<(), i32> {
        let buf = value.to_le_bytes();
        let mut written: usize = 0;
        let ok = unsafe {
            WriteProcessMemory(
                process,
                addr as *mut c_void,
                buf.as_ptr().cast(),
                buf.len(),
                &mut written,
            )
        };
        if ok != 0 && written == 4 {
            Ok(())
        } else {
            Err(if ok == 0 {
                unsafe { GetLastError() as i32 }
            } else {
                299
            })
        }
    }

    fn read_self(addr: u64, out: &mut [u8]) -> bool {
        let mut read: usize = 0;
        let ok = unsafe {
            ReadProcessMemory(
                GetCurrentProcess(),
                addr as *const c_void,
                out.as_mut_ptr().cast(),
                out.len(),
                &mut read,
            )
        };
        ok != 0 && read == out.len()
    }

    fn u16_at(base: u64, off: u64, ok: &mut bool) -> u16 {
        let mut b = [0u8; 2];
        if !read_self(base + off, &mut b) {
            *ok = false;
            return 0;
        }
        u16::from_le_bytes(b)
    }

    fn u32_at(base: u64, off: u64, ok: &mut bool) -> u32 {
        let mut b = [0u8; 4];
        if !read_self(base + off, &mut b) {
            *ok = false;
            return 0;
        }
        u32::from_le_bytes(b)
    }

    struct Session {
        base: u64,
        target_addr: u64,
        maintainer: Maintainer,
        background_fps: i32,
        last_error: i32,
    }

    impl Session {
        fn tick(&mut self, process: Handle) -> Step {
            if !self.maintainer.active {
                return Step::TooManyInvalid;
            }
            let current = match read_u32_mem(process, self.target_addr) {
                Ok(v) => v,
                Err(e) => {
                    self.last_error = e;
                    return Step::ReadError(e);
                }
            };
            // Valid observations reset the interval without needing a clock read.
            let now = if sane_observed(current) {
                0
            } else {
                // SAFETY: monotonic system uptime, no parameters or preconditions.
                unsafe { GetTickCount64() }
            };
            match self.maintainer.observe_at(current, now) {
                Step::Write(desired) => {
                    if let Err(e) = write_u32_mem(process, self.target_addr, desired) {
                        self.last_error = e;
                        return Step::WriteError(e);
                    }
                    match read_u32_mem(process, self.target_addr) {
                        Ok(rb) if rb == desired => {
                            self.maintainer.record_write(desired);
                            self.last_error = 0;
                            Step::Unchanged
                        }
                        Ok(rb) => {
                            self.last_error = 299;
                            Step::ReadbackMismatch(rb)
                        }
                        Err(e) => {
                            self.last_error = e;
                            Step::ReadError(e)
                        }
                    }
                }
                Step::TooManyInvalid => {
                    self.last_error = 299;
                    Step::TooManyInvalid
                }
                other => {
                    if matches!(other, Step::Unchanged) {
                        self.last_error = 0;
                    }
                    other
                }
            }
        }

        fn restore(&mut self, process: Handle) -> u32 {
            if !self.maintainer.active {
                return RESTORE_NONE;
            }
            let current = match read_u32_mem(process, self.target_addr) {
                Ok(v) => v,
                Err(_) => return RESTORE_FAILED,
            };
            let (plan, code) = self.maintainer.restore_plan(current);
            let result = match plan {
                None => code,
                Some(original) => {
                    if write_u32_mem(process, self.target_addr, original).is_err() {
                        RESTORE_FAILED
                    } else if read_u32_mem(process, self.target_addr) == Ok(original) {
                        RESTORE_VERIFIED
                    } else {
                        RESTORE_FAILED
                    }
                }
            };
            self.maintainer.active = false;
            result
        }
    }

    fn write_reply(pipe: Handle, reply: &AgentReply) -> bool {
        let mut written: u32 = 0;
        let ok = unsafe {
            WriteFile(
                pipe,
                (reply as *const AgentReply).cast(),
                core::mem::size_of::<AgentReply>() as u32,
                &mut written,
                core::ptr::null_mut(),
            )
        };
        ok != 0 && written as usize == core::mem::size_of::<AgentReply>()
    }

    fn read_request(pipe: Handle) -> Option<AgentRequest> {
        let mut req = AgentRequest {
            magic: 0,
            version: 0,
            kind: 0,
            seq: 0,
            target_fps: 0,
            desired_fps: 0,
            background_fps: 0,
            rva: 0,
            expected_size: 0,
            flags: 0,
        };
        let mut read: u32 = 0;
        let ok = unsafe {
            ReadFile(
                pipe,
                (&mut req as *mut AgentRequest).cast(),
                core::mem::size_of::<AgentRequest>() as u32,
                &mut read,
                core::ptr::null_mut(),
            )
        };
        if ok != 0 && read as usize == core::mem::size_of::<AgentRequest>() {
            Some(req)
        } else {
            None
        }
    }

    fn fill_reply(reply: &mut AgentReply, session: &Option<Session>, state: u32) {
        reply.state = state;
        if let Some(s) = session {
            reply.effective_fps = s.maintainer.effective;
            reply.original_fps = s.maintainer.original;
            reply.last_error = s.last_error;
            reply.base_low = s.base as u32;
            reply.base_high = (s.base >> 32) as u32;
        }
    }

    fn handle_request(
        req: &AgentRequest,
        session: &mut Option<Session>,
        process: Handle,
    ) -> (AgentReply, bool) {
        let mut reply = AgentReply::new(req.seq);
        if req.magic != MAGIC || req.version != PROTOCOL_VERSION {
            reply.last_error = 87;
            fill_reply(&mut reply, session, STATE_ERROR);
            return (reply, false);
        }
        match req.kind {
            KIND_APPLY => {
                *session = None;
                if req.expected_size == 0 || req.rva >= req.expected_size {
                    reply.last_error = 87;
                    fill_reply(&mut reply, session, STATE_ERROR);
                    return (reply, false);
                }
                let name = wide(b"UnityPlayer.dll");
                let base = unsafe { GetModuleHandleW(name.as_ptr()) };
                if base.is_null() {
                    reply.last_error = 2;
                    fill_reply(&mut reply, session, STATE_ERROR);
                    return (reply, false);
                }
                let base_addr = base as usize as u64;
                let mut ok = true;
                if u16_at(base_addr, 0, &mut ok) != 0x5A4D || !ok {
                    reply.last_error = 11;
                    fill_reply(&mut reply, session, STATE_ERROR);
                    return (reply, false);
                }
                let lfanew = u32_at(base_addr, 0x3C, &mut ok);
                if !ok || lfanew > 0x1000 {
                    reply.last_error = 11;
                    fill_reply(&mut reply, session, STATE_ERROR);
                    return (reply, false);
                }
                let nt = base_addr + lfanew as u64;
                if u32_at(nt, 0, &mut ok) != 0x0000_4550 || !ok {
                    reply.last_error = 11;
                    fill_reply(&mut reply, session, STATE_ERROR);
                    return (reply, false);
                }
                if u16_at(nt, 4, &mut ok) != 0x8664 || !ok {
                    reply.last_error = 11;
                    fill_reply(&mut reply, session, STATE_ERROR);
                    return (reply, false);
                }
                if u16_at(nt, 24, &mut ok) != 0x020B || !ok {
                    reply.last_error = 11;
                    fill_reply(&mut reply, session, STATE_ERROR);
                    return (reply, false);
                }
                let size_of_image = u32_at(nt, 24 + 56, &mut ok);
                if !ok || size_of_image != req.expected_size {
                    reply.last_error = 11;
                    fill_reply(&mut reply, session, STATE_ERROR);
                    return (reply, false);
                }
                let target_addr = base_addr.wrapping_add(req.rva as u64);
                if req.rva as u64 + 4 > size_of_image as u64 {
                    reply.last_error = 87;
                    fill_reply(&mut reply, session, STATE_ERROR);
                    return (reply, false);
                }
                // The host retries WAITING; never sleep inside an Apply request.
                let original = match read_u32_mem(process, target_addr) {
                    Ok(v) if sane_observed(v) => v,
                    result => {
                        reply.last_error = result.err().unwrap_or(299);
                        reply.base_low = base_addr as u32;
                        reply.base_high = (base_addr >> 32) as u32;
                        reply.state = STATE_WAITING;
                        return (reply, false);
                    }
                };
                let m = match Maintainer::start(original, req.desired_fps) {
                    Ok(m) => m,
                    Err(e) => {
                        reply.last_error = e;
                        fill_reply(&mut reply, session, STATE_ERROR);
                        return (reply, false);
                    }
                };
                let mut s = Session {
                    base: base_addr,
                    target_addr,
                    maintainer: m,
                    background_fps: req.background_fps,
                    last_error: 0,
                };
                let step = s.tick(process);
                let state = if s.maintainer.active {
                    STATE_ACTIVE
                } else {
                    STATE_ERROR
                };
                if matches!(
                    step,
                    Step::ReadError(_) | Step::WriteError(_) | Step::ReadbackMismatch(_)
                ) {
                    s.last_error = match step {
                        Step::ReadError(e) | Step::WriteError(e) => e,
                        _ => 299,
                    };
                }
                fill_reply(&mut reply, &Some(s.clone_for_reply()), state);
                reply.last_error = s.last_error;
                reply.effective_fps = s.maintainer.effective;
                reply.original_fps = s.maintainer.original;
                reply.base_low = s.base as u32;
                reply.base_high = (s.base >> 32) as u32;
                *session = Some(s);
                (reply, false)
            }
            KIND_SET_DESIRED | KIND_HEARTBEAT => {
                if req.kind == KIND_SET_DESIRED
                    && let Some(s) = session.as_mut()
                    && !s.maintainer.set_desired(req.desired_fps)
                {
                    s.last_error = 87;
                }
                let state = if let Some(s) = session.as_mut() {
                    if req.background_fps >= 0 {
                        s.background_fps = req.background_fps;
                    }
                    let step = s.tick(process);
                    if matches!(
                        step,
                        Step::ReadError(_) | Step::WriteError(_) | Step::ReadbackMismatch(_)
                    ) {
                        s.last_error = match step {
                            Step::ReadError(e) | Step::WriteError(e) => e,
                            _ => 299,
                        };
                    }
                    if s.maintainer.active {
                        STATE_ACTIVE
                    } else {
                        STATE_ERROR
                    }
                } else {
                    STATE_ERROR
                };
                fill_reply(&mut reply, session, state);
                (reply, false)
            }
            KIND_STOP_RESTORE => {
                let restore = session
                    .as_mut()
                    .map_or(RESTORE_NONE, |s| s.restore(process));
                reply.restore = restore;
                fill_reply(&mut reply, session, STATE_RESTORED);
                reply.restore = restore;
                if let Some(s) = session.as_mut() {
                    s.maintainer.active = false;
                    reply.effective_fps = s.maintainer.effective;
                    reply.original_fps = s.maintainer.original;
                }
                *session = None;
                (reply, true)
            }
            _ => {
                reply.last_error = 87;
                fill_reply(&mut reply, session, STATE_ERROR);
                (reply, false)
            }
        }
    }

    impl Session {
        fn clone_for_reply(&self) -> Session {
            Session {
                base: self.base,
                target_addr: self.target_addr,
                maintainer: self.maintainer,
                background_fps: self.background_fps,
                last_error: self.last_error,
            }
        }
    }

    fn serve(pipe: Handle, process: Handle, mut session: Option<Session>) {
        loop {
            let mut available: u32 = 0;
            let peek = unsafe {
                PeekNamedPipe(
                    pipe,
                    core::ptr::null_mut(),
                    0,
                    core::ptr::null_mut(),
                    &mut available,
                    core::ptr::null_mut(),
                )
            };
            if peek == 0 {
                if let Some(s) = session.as_mut() {
                    let _ = s.restore(process);
                }
                return;
            }
            if available as usize >= core::mem::size_of::<AgentRequest>() {
                let Some(req) = read_request(pipe) else {
                    if let Some(s) = session.as_mut() {
                        let _ = s.restore(process);
                    }
                    return;
                };
                let (reply, disconnect) = handle_request(&req, &mut session, process);
                if !write_reply(pipe, &reply) {
                    if let Some(s) = session.as_mut() {
                        let _ = s.restore(process);
                    }
                    return;
                }
                if disconnect {
                    return;
                }
            } else {
                if let Some(s) = session.as_mut() {
                    let _ = s.tick(process);
                }
                unsafe {
                    Sleep(30);
                }
            }
        }
    }

    unsafe extern "system" fn worker(_param: *mut c_void) -> u32 {
        use core::sync::atomic::Ordering;
        let process = unsafe { GetCurrentProcess() };
        let mut name = zero_u16();
        let Some(_) = build_pipe_name(&mut name) else {
            return 1;
        };
        // FAIL CLOSED: never create an unauthenticated pipe if the SDDL descriptor fails.
        let Some(descriptor) = build_pipe_security() else {
            return 2;
        };
        let security = SecurityAttributes {
            length: core::mem::size_of::<SecurityAttributes>() as u32,
            descriptor,
            inherit: 0,
        };
        loop {
            let pipe = unsafe {
                CreateNamedPipeW(
                    name.as_ptr(),
                    PIPE_ACCESS_DUPLEX | FILE_FLAG_FIRST_PIPE_INSTANCE,
                    PIPE_REJECT_REMOTE_CLIENTS,
                    1,
                    4096,
                    4096,
                    0,
                    &security as *const SecurityAttributes as *const c_void,
                )
            };
            if pipe.is_null() || pipe == (-1isize) as Handle {
                unsafe {
                    Sleep(200);
                }
                continue;
            }
            let connected = unsafe { ConnectNamedPipe(pipe, core::ptr::null_mut()) };
            if connected == 0 && unsafe { GetLastError() } != ERROR_PIPE_CONNECTED {
                unsafe {
                    CloseHandle(pipe);
                }
                continue;
            }
            // Only the host tool process that injected/initialized this agent may send APPLY.
            // Verify kernel-reported client PID before reading any request bytes.
            let expected = HOST_PID.load(Ordering::Acquire);
            let mut client_pid: u32 = 0;
            let ok = unsafe { GetNamedPipeClientProcessId(pipe, &mut client_pid) };
            if ok == 0 || expected == 0 || client_pid != expected {
                unsafe {
                    DisconnectNamedPipe(pipe);
                    CloseHandle(pipe);
                    Sleep(20);
                }
                continue;
            }
            CURRENT_PIPE.store(pipe as usize, Ordering::Release);
            serve(pipe, process, None);
            CURRENT_PIPE.store(0, Ordering::Release);
            unsafe {
                DisconnectNamedPipe(pipe);
                CloseHandle(pipe);
            }
        }
    }

    /// True only when `pid` names a live process (same-user check is implicit: OpenProcess uses
    /// the caller's token; a protected process that denies query is treated as not alive).
    fn process_is_alive(pid: u32) -> bool {
        if pid == 0 || pid == unsafe { GetCurrentProcessId() } {
            return false;
        }
        // PROCESS_QUERY_LIMITED_INFORMATION = 0x1000
        let handle = unsafe { OpenProcess(0x1000, 0, pid) };
        if handle.is_null() {
            return false;
        }
        let mut code: u32 = 0;
        let ok = unsafe { GetExitCodeProcess(handle, &mut code) };
        unsafe {
            CloseHandle(handle);
        }
        ok != 0 && code == 259 // STILL_ACTIVE
    }

    pub unsafe fn init_agent(host_pid: u32) -> u32 {
        use core::sync::atomic::Ordering;
        if host_pid == 0 || host_pid == unsafe { GetCurrentProcessId() } {
            return 0;
        }
        if !process_is_alive(host_pid) {
            return 0;
        }
        // Re-init is an ownership handover, not an unauthenticated write. The current owner must
        // have exited (e.g., tool restart after crash/close); while the recorded owner process is
        // still alive only that same PID may refresh its own init. This denies a third-party
        // same-user process any seizure window while a legitimate host owns the agent.
        let current_owner = HOST_PID.load(Ordering::Acquire);
        if current_owner != 0 && current_owner != host_pid && process_is_alive(current_owner) {
            return 0;
        }
        HOST_PID.store(host_pid, Ordering::Release);
        if WORKER_STARTED.swap(true, Ordering::AcqRel) {
            return 1;
        }
        let thread = unsafe {
            CreateThread(
                core::ptr::null(),
                0,
                Some(worker),
                core::ptr::null_mut(),
                0,
                core::ptr::null_mut(),
            )
        };
        if thread.is_null() {
            WORKER_STARTED.store(false, Ordering::Release);
            HOST_PID.store(0, Ordering::Release);
            return 0;
        }
        unsafe {
            CloseHandle(thread);
        }
        1
    }

    pub unsafe extern "system" fn dll_main(
        module: Handle,
        reason: u32,
        _reserved: *mut c_void,
    ) -> i32 {
        const DLL_PROCESS_ATTACH: u32 = 1;
        if reason == DLL_PROCESS_ATTACH {
            unsafe {
                DisableThreadLibraryCalls(module);
            }
        }
        1
    }
}

#[cfg(windows)]
#[unsafe(no_mangle)]
pub unsafe extern "system" fn PetitPlanetFpsAgentInit(host_pid: u32) -> u32 {
    unsafe { win::init_agent(host_pid) }
}

#[cfg(windows)]
#[unsafe(no_mangle)]
pub unsafe extern "system" fn DllMain(
    module: *mut c_void,
    reason: u32,
    reserved: *mut c_void,
) -> i32 {
    unsafe { win::dll_main(module, reason, reserved) }
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn v112_initial_and_restore_minus_one() {
        assert!(!valid_fps(-1));
        for bad in [-2, 0, 1001] {
            assert!(!sane_observed(bad));
        }
        for original in [-1, 1, 60, 1000] {
            let mut m = Maintainer::start(original, 144).unwrap();
            assert_eq!(m.observe_at(original, 0), Step::Write(144));
            m.record_write(144);
            assert_eq!(m.restore_plan(144), (Some(original), RESTORE_VERIFIED));
            for t in (100..=1100).step_by(20) {
                assert_eq!(m.observe_at(-1, t), Step::Write(144));
            }
            assert_eq!(m.observe_at(60, 1120), Step::Write(144));
            assert!(m.active);
        }
    }

    #[test]
    fn v112_only_continuous_invalid_time_counts() {
        for interval in [1, 30, 499, 4500, 6000] {
            let mut m = Maintainer::start(60, 120).unwrap();
            for t in (0..4900).step_by(interval) {
                assert_eq!(m.observe_at(0, t), Step::Invalid(0));
            }
            assert_eq!(m.observe_at(120, 4999), Step::Unchanged);
            assert_eq!(m.observe_at(0, 5500), Step::Invalid(0));
            assert_eq!(m.observe_at(-2, 10499), Step::Invalid(-2));
            assert_eq!(m.observe_at(1001, 10500), Step::TooManyInvalid);
            assert!(!m.active);
            let mut next = Maintainer::start(60, 120).unwrap();
            assert_eq!(next.observe_at(0, 12000), Step::Invalid(0));
            assert_eq!(next.observe_at(0, 17250), Step::TooManyInvalid);
        }
    }

    #[test]
    fn maintains_target_across_game_resets_and_target_changes() {
        let mut m = Maintainer::start(60, 144).unwrap();
        assert_eq!(m.observe_at(60, 0), Step::Write(144));
        m.record_write(144);
        assert_eq!(m.observe_at(144, 0), Step::Unchanged);
        assert_eq!(m.effective, 144);
        // Game rewrites 60 after a scene/login transition: agent writes the target again.
        assert_eq!(m.observe_at(60, 0), Step::Write(144));
        m.record_write(144);
        assert!(m.set_desired(240));
        assert_eq!(m.observe_at(144, 0), Step::Write(240));
        m.record_write(240);
        assert_eq!(m.observe_at(30, 0), Step::Write(240));
        assert!(!m.set_desired(0));
        assert!(!m.set_desired(1001));
        assert_eq!(m.desired, 240);
    }

    #[test]
    fn invalid_values_never_write_and_stop_after_bounded_failures() {
        let mut m = Maintainer::start(60, 120).unwrap();
        for i in 0..5000 {
            assert_eq!(m.observe_at(0, i), Step::Invalid(0));
            assert!(m.active, "should stay active at failure {i}");
        }
        assert_eq!(m.observe_at(9999, 5000), Step::TooManyInvalid);
        assert!(!m.active);
        assert!(m.last_written.is_none());
    }

    #[test]
    fn restore_only_touches_own_last_written_value() {
        let mut m = Maintainer::start(60, 240).unwrap();
        let _ = m.observe_at(60, 0);
        m.record_write(240);
        assert_eq!(m.restore_plan(240), (Some(60), RESTORE_VERIFIED));
        assert_eq!(m.restore_plan(60), (None, RESTORE_ALREADY_ORIGINAL));
        // User changed the in-game value to 120: never overwrite it with 60.
        assert_eq!(m.restore_plan(120), (None, RESTORE_SKIPPED_CHANGED));
        let mut clean = Maintainer::start(60, 60).unwrap();
        assert_eq!(clean.observe_at(60, 0), Step::Unchanged);
        assert_eq!(clean.restore_plan(60), (None, RESTORE_ALREADY_ORIGINAL));
        m.active = false;
        assert_eq!(m.restore_plan(240), (None, RESTORE_NONE));
    }

    #[test]
    fn protocol_layout_is_stable() {
        assert_eq!(core::mem::size_of::<AgentRequest>(), 40);
        assert_eq!(core::mem::size_of::<AgentReply>(), 40);
    }
}
