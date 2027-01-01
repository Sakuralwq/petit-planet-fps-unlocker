use std::ffi::c_void;

use windows_sys::Win32::Foundation::{CloseHandle, HANDLE, WAIT_FAILED};
use windows_sys::Win32::Security::{GetTokenInformation, TOKEN_QUERY, TokenElevation};
use windows_sys::Win32::System::Diagnostics::Debug::ReadProcessMemory;
use windows_sys::Win32::System::Memory::{MEMORY_BASIC_INFORMATION, VirtualQueryEx};
use windows_sys::Win32::System::ProcessStatus::{
    EnumProcessModulesEx, GetModuleInformation, LIST_MODULES_64BIT, MODULEINFO,
};
use windows_sys::Win32::System::Threading::{
    GetCurrentProcess, OpenProcess, OpenProcessToken, QueryFullProcessImageNameW,
    WaitForSingleObject,
};

use crate::engine::trace::ProbeEnv;
use crate::util::{OwnedHandle, last_win32_error};

pub type ProbeResult<T> = Result<T, i32>;

impl ProbeEnv {
    pub fn collect(
        edition: &'static str,
        hud_enabled: bool,
        multi_enabled: bool,
        unity_version: &str,
    ) -> Self {
        Self {
            edition,
            is_admin: is_process_elevated(),
            hud_enabled,
            multi_enabled,
            unity_version: unity_version.to_string(),
        }
    }
}

pub fn is_process_elevated() -> bool {
    let mut token: HANDLE = std::ptr::null_mut();
    // SAFETY: current process pseudo handle and valid out pointer.
    if unsafe { OpenProcessToken(GetCurrentProcess(), TOKEN_QUERY, &mut token) } == 0 {
        return false;
    }
    let mut elevation: u32 = 0;
    let mut returned: u32 = 0;
    // SAFETY: buffer is four bytes, matching TokenElevation (TOKEN_ELEVATION.TokenIsElevated).
    let ok = unsafe {
        GetTokenInformation(
            token,
            TokenElevation,
            (&mut elevation as *mut u32).cast::<c_void>(),
            std::mem::size_of::<u32>() as u32,
            &mut returned,
        )
    };
    unsafe {
        CloseHandle(token);
    }
    ok != 0 && returned >= 4 && elevation != 0
}

/// `NtQueryObject(handle, ObjectBasicInformation)` GrantedAccess mask.
/// OBJECT_BASIC_INFORMATION: Attributes(0), GrantedAccess(4), HandleCount(8), PointerCount(12),
/// Reserved[10] -> 56 bytes. NTSTATUS >= 0 is success; failure logs the signed status.
pub fn query_granted_access(handle: HANDLE) -> ProbeResult<u32> {
    if handle.is_null() {
        return Err(-1);
    }
    #[link(name = "ntdll")]
    unsafe extern "system" {
        fn NtQueryObject(
            handle: HANDLE,
            object_information_class: u32,
            object_information: *mut c_void,
            object_information_length: u32,
            return_length: *mut u32,
        ) -> i32;
    }
    // NtQueryObject(ObjectBasicInformation) on Windows 11 requires exactly 56 bytes (0x38);
    // a larger buffer returns STATUS_INFO_LENGTH_MISMATCH, so use the exact public struct size.
    let mut basic = [0u32; 14];
    let mut returned: u32 = 0;
    // SAFETY: 56-byte aligned buffer equals sizeof(OBJECT_BASIC_INFORMATION) and handle is valid.
    let status = unsafe {
        NtQueryObject(
            handle,
            0,
            basic.as_mut_ptr().cast::<c_void>(),
            (basic.len() * 4) as u32,
            &mut returned,
        )
    };
    if status < 0 || returned < 8 {
        Err(status)
    } else {
        Ok(basic[1])
    }
}

#[derive(Clone)]
pub struct ProbeData {
    pub granted: Option<ProbeResult<u32>>,
    pub enum_modules: Option<ProbeResult<u32>>,
    pub module_info: Option<ProbeResult<u32>>,
    pub virtual_query: Option<ProbeResult<u32>>,
    pub read_memory: Option<ProbeResult<i32>>,
    pub image_name: Option<ProbeResult<u32>>,
    pub wait: Option<ProbeResult<u32>>,
    pub open_limited: Option<ProbeResult<()>>,
    pub open_vm_read: Option<ProbeResult<()>>,
    pub open_vm_write: Option<ProbeResult<()>>,
}

impl ProbeData {
    pub fn empty() -> Self {
        Self {
            granted: None,
            enum_modules: None,
            module_info: None,
            virtual_query: None,
            read_memory: None,
            image_name: None,
            wait: None,
            open_limited: None,
            open_vm_read: None,
            open_vm_write: None,
        }
    }
}

/// Read-only, single-shot matrix against the still-open old handle and three fresh
/// OpenProcess probes that are closed immediately and never written through.
pub fn collect_old_handle(handle: HANDLE, pid: u32, cached_base: u64, fps_addr: u64) -> ProbeData {
    let mut data = ProbeData::empty();
    data.granted = Some(query_granted_access(handle));

    let mut count: u32 = 0;
    let mut modules = [std::ptr::null_mut::<c_void>(); 256];
    // SAFETY: valid process handle; array has 256 slots and byte length is derived from it.
    let ok = unsafe {
        EnumProcessModulesEx(
            handle,
            modules.as_mut_ptr(),
            (modules.len() * std::mem::size_of::<*mut c_void>()) as u32,
            &mut count,
            LIST_MODULES_64BIT,
        )
    };
    data.enum_modules = Some(if ok != 0 {
        Ok(count)
    } else {
        Err(last_win32_error())
    });

    if cached_base != 0 {
        let mut info: MODULEINFO = unsafe { std::mem::zeroed() };
        // SAFETY: cached module base belongs to this process; GetModuleInformation only reads.
        let ok = unsafe {
            GetModuleInformation(
                handle,
                cached_base as *mut c_void,
                &mut info,
                std::mem::size_of::<MODULEINFO>() as u32,
            )
        };
        data.module_info = Some(if ok != 0 {
            Ok(info.SizeOfImage)
        } else {
            Err(last_win32_error())
        });
    } else {
        data.module_info = Some(Err(87));
    }

    if fps_addr != 0 {
        let mut mbi: MEMORY_BASIC_INFORMATION = unsafe { std::mem::zeroed() };
        let want = std::mem::size_of::<MEMORY_BASIC_INFORMATION>();
        // SAFETY: read-only memory query at the previously validated target address.
        let got = unsafe { VirtualQueryEx(handle, fps_addr as *const c_void, &mut mbi, want) };
        data.virtual_query = Some(if got == 0 {
            Err(last_win32_error())
        } else {
            Ok(mbi.Protect)
        });
    } else {
        data.virtual_query = Some(Err(87));
    }

    if fps_addr != 0 {
        let mut buf = [0u8; 4];
        let mut read: usize = 0;
        // SAFETY: four-byte read-only read from the verified target address.
        let ok = unsafe {
            ReadProcessMemory(
                handle,
                fps_addr as *const c_void,
                buf.as_mut_ptr().cast(),
                buf.len(),
                &mut read,
            )
        };
        data.read_memory = Some(if ok != 0 && read == 4 {
            Ok(i32::from_le_bytes(buf))
        } else {
            Err(last_win32_error())
        });
    } else {
        data.read_memory = Some(Err(87));
    }

    let mut name = [0u16; 512];
    let mut name_len = name.len() as u32;
    // SAFETY: valid handle and 512-u16 output buffer, read-only.
    let ok = unsafe { QueryFullProcessImageNameW(handle, 0, name.as_mut_ptr(), &mut name_len) };
    data.image_name = Some(if ok != 0 {
        Ok(name_len)
    } else {
        Err(last_win32_error())
    });

    // SAFETY: zero-timeout poll on the existing handle; never waits or writes.
    let wait = unsafe { WaitForSingleObject(handle, 0) };
    data.wait = Some(if wait == WAIT_FAILED {
        Err(last_win32_error())
    } else {
        Ok(wait)
    });

    // Desired access tiers (Win32 constants, kept literal to avoid feature surface):
    // PROCESS_QUERY_LIMITED_INFORMATION = 0x1000;
    // PROCESS_QUERY_INFORMATION | PROCESS_VM_READ = 0x400 | 0x10;
    // PROCESS_VM_WRITE | PROCESS_VM_OPERATION = 0x20 | 0x8.
    data.open_limited = Some(open_and_close(0x1000, pid));
    data.open_vm_read = Some(open_and_close(0x0400 | 0x0010, pid));
    data.open_vm_write = Some(open_and_close(0x0020 | 0x0008, pid));
    data
}

fn open_and_close(access: u32, pid: u32) -> ProbeResult<()> {
    // SAFETY: probes ability to open the target process; handle is closed without any read/write.
    let raw = unsafe { OpenProcess(access, 0, pid) };
    match OwnedHandle::from_raw(raw) {
        Some(handle) => {
            drop(handle);
            Ok(())
        }
        None => Err(last_win32_error()),
    }
}

/// Classifies the matrix for incident reports. No single component is inferred beyond the
/// observed external-access results.
pub fn classify(data: &ProbeData) -> &'static str {
    let enum_err = matches!(data.enum_modules, Some(Err(_)));
    let read = data.read_memory.as_ref();
    if read.is_none() {
        return "Inconclusive";
    }
    if enum_err && matches!(read, Some(Ok(_))) {
        return "EnumerationOnly";
    }
    let denied5 = |r: Option<&ProbeResult<()>>| matches!(r, Some(Err(5)));
    if enum_err
        && matches!(read, Some(Err(5)))
        && matches!(data.virtual_query, Some(Err(5)))
        && denied5(data.open_vm_read.as_ref())
        && denied5(data.open_vm_write.as_ref())
    {
        return "ExternalBlocked";
    }
    if data.enum_modules.is_some() && read.is_some() {
        "Partial"
    } else {
        "Inconclusive"
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    fn base(enum_res: ProbeResult<u32>, read: ProbeResult<i32>) -> ProbeData {
        ProbeData {
            granted: Some(Ok(0x001F_FFFF)),
            enum_modules: Some(enum_res),
            module_info: Some(Err(5)),
            virtual_query: Some(if read.is_ok() { Ok(4) } else { Err(5) }),
            read_memory: Some(read),
            image_name: Some(Ok(32)),
            wait: Some(Ok(258)),
            open_limited: Some(Ok(())),
            open_vm_read: Some(if read.is_ok() { Ok(()) } else { Err(5) }),
            open_vm_write: Some(if read.is_ok() { Ok(()) } else { Err(5) }),
        }
    }

    #[test]
    fn nt_query_object_reports_self_granted_access() {
        let pid = std::process::id();
        // SAFETY: query-limited handle to the current test process, closed by OwnedHandle.
        let raw = unsafe { OpenProcess(0x1000, 0, pid) };
        let handle = OwnedHandle::from_raw(raw).expect("OpenProcess self");
        let granted = query_granted_access(handle.raw());
        println!("self granted={granted:?}");
        assert!(granted.is_ok(), "NtQueryObject failed: {granted:?}");
        assert_ne!(granted.unwrap(), 0);
    }

    #[test]
    fn verdict_distinguishes_enumeration_only_from_external_cut() {
        let only_enum = base(Err(5), Ok(60));
        assert_eq!(classify(&only_enum), "EnumerationOnly");
        let cut = base(Err(5), Err(5));
        assert_eq!(classify(&cut), "ExternalBlocked");
        let mut vm_alive = cut.clone();
        vm_alive.open_vm_write = Some(Ok(()));
        assert_eq!(classify(&vm_alive), "Partial");
        let mut wait_only = cut.clone();
        wait_only.read_memory = Some(Err(299));
        assert_eq!(classify(&wait_only), "Partial");
        assert_eq!(classify(&ProbeData::empty()), "Inconclusive");
    }

    #[test]
    fn probe_data_keeps_raw_api_results_for_structured_logs() {
        let d = base(Err(5), Err(5));
        assert_eq!(d.enum_modules, Some(Err(5)));
        assert_eq!(d.virtual_query, Some(Err(5)));
        assert_eq!(d.image_name, Some(Ok(32)));
        assert_eq!(d.wait, Some(Ok(258)));
        assert_eq!(d.open_limited, Some(Ok(())));
        assert_eq!(d.open_vm_read, Some(Err(5)));
        assert_eq!(d.open_vm_write, Some(Err(5)));
    }
}
