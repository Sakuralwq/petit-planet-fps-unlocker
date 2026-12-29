use std::fs::File;
use std::io::{Read, Seek, SeekFrom};

use pp_core::state::{ModuleResult, ModuleState};
use windows_sys::Win32::Foundation::{ERROR_INSUFFICIENT_BUFFER, HANDLE};
use windows_sys::Win32::System::Diagnostics::Debug::ReadProcessMemory;
use windows_sys::Win32::System::Memory::{
    MEM_COMMIT, MEM_IMAGE, MEMORY_BASIC_INFORMATION, PAGE_EXECUTE_READ, PAGE_GUARD, PAGE_NOACCESS,
    PAGE_READONLY, PAGE_READWRITE, PAGE_WRITECOPY, VirtualQueryEx,
};
use windows_sys::Win32::System::ProcessStatus::{
    EnumProcessModulesEx, GetMappedFileNameW, GetModuleBaseNameW, GetModuleInformation,
    LIST_MODULES_64BIT, MODULEINFO,
};
use windows_sys::Win32::System::Threading::{PROCESS_NAME_NATIVE, QueryFullProcessImageNameW};

use crate::launch_files::same_file;
use crate::util::{from_wide_slice, last_win32_error, wide_eq_ascii_ignore_case};

const MODULE_LIMIT: usize = 65536;

/// Queries a 64-bit loaded module in `process` via PSAPI (`EnumProcessModulesEx`).
/// (On Windows 10 19041+ x64, PSAPI exports are inbox kernel32/psapi APIs; `query_psapi`
/// exhaustively classifies every outcome without returning `ModuleState::Unknown`.)
pub fn query_module(process: HANDLE, _pid: u32, target: &str) -> ModuleResult {
    query_psapi(process, target)
}

fn query_psapi(process: HANDLE, target: &str) -> ModuleResult {
    const API: &str = "EnumProcessModulesEx";
    let mut stack_modules: [*mut core::ffi::c_void; 256] = [std::ptr::null_mut(); 256];
    let mut heap_modules: Vec<*mut core::ffi::c_void> = Vec::new();
    let mut bytes_needed: u32 = 0;
    let ptr_size = std::mem::size_of::<*mut core::ffi::c_void>();

    for pass in 0..=1 {
        let slice: &mut [*mut core::ffi::c_void] = if heap_modules.is_empty() {
            &mut stack_modules
        } else {
            &mut heap_modules
        };
        // SAFETY: Valid process handle and aligned module handle array.
        let ok = unsafe {
            EnumProcessModulesEx(
                process,
                slice.as_mut_ptr(),
                std::mem::size_of_val(slice) as u32,
                &mut bytes_needed,
                LIST_MODULES_64BIT,
            )
        };
        if ok == 0 {
            let err = last_win32_error();
            return ModuleResult::fail(
                if err == 24 {
                    ModuleState::Transient
                } else {
                    ModuleState::EnumerationFailed
                },
                API,
                err,
            );
        }
        if bytes_needed == 0 {
            return ModuleResult::fail(ModuleState::Empty, API, 0);
        }
        let needed = bytes_needed as usize;
        if !needed.is_multiple_of(ptr_size) || needed / ptr_size > MODULE_LIMIT {
            return ModuleResult::fail(ModuleState::Incomplete, API, 0);
        }
        if needed <= std::mem::size_of_val(slice) {
            break;
        }
        if pass != 0 {
            return ModuleResult::fail(ModuleState::Incomplete, "EnumProcessModulesEx/resize", 0);
        }
        heap_modules.resize(needed / ptr_size, std::ptr::null_mut());
    }

    let count = (bytes_needed as usize) / ptr_size;
    let modules: &[*mut core::ffi::c_void] = if heap_modules.is_empty() {
        &stack_modules[..count]
    } else {
        &heap_modules[..count]
    };
    let mut name_buf = [0u16; 512];
    let mut candidate: *mut core::ffi::c_void = std::ptr::null_mut();

    for &hmod in modules {
        if hmod.is_null() {
            return ModuleResult::fail(ModuleState::Incomplete, API, 0);
        }
        // SAFETY: Valid process handle, enumerated module handle, and 512-u16 buffer.
        let len = unsafe {
            GetModuleBaseNameW(process, hmod, name_buf.as_mut_ptr(), name_buf.len() as u32)
        };
        if len == 0 {
            return ModuleResult::fail(
                ModuleState::NameFailed,
                "GetModuleBaseNameW",
                last_win32_error(),
            );
        }
        if (len as usize) >= name_buf.len() - 1 {
            return ModuleResult::fail(ModuleState::Incomplete, "GetModuleBaseNameW", 0);
        }
        if !wide_eq_ascii_ignore_case(&name_buf[..len as usize], target) {
            continue;
        }
        if !candidate.is_null() {
            return ModuleResult::fail(ModuleState::Duplicate, "GetModuleBaseNameW", 0);
        }
        candidate = hmod;
    }

    if candidate.is_null() {
        return ModuleResult::fail(ModuleState::Absent, API, 0);
    }

    // SAFETY: `MODULEINFO` is POD; `GetModuleInformation` fills all fields on success.
    let mut info: MODULEINFO = unsafe { std::mem::zeroed() };
    let ok = unsafe {
        GetModuleInformation(
            process,
            candidate,
            &mut info,
            std::mem::size_of::<MODULEINFO>() as u32,
        )
    };
    if ok == 0 {
        return ModuleResult::fail(
            ModuleState::InfoFailed,
            "GetModuleInformation",
            last_win32_error(),
        );
    }
    if info.lpBaseOfDll != candidate {
        return ModuleResult::fail(ModuleState::IdentityFailed, "GetModuleInformation", 0);
    }
    ModuleResult::found(
        candidate as usize as u64,
        info.SizeOfImage,
        "GetModuleInformation",
    )
}

#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub enum RegionAccess {
    Header,
    Code,
    Data,
}

impl RegionAccess {
    fn name(self) -> &'static str {
        match self {
            Self::Header => "Header",
            Self::Code => "Code",
            Self::Data => "Data",
        }
    }
}

/// Validates memory protection, state (`MEM_COMMIT`), type (`MEM_IMAGE`), and `AllocationBase == image` across `[address, address + bytes)`.
pub fn check_range(
    process: HANDLE,
    image: u64,
    address: u64,
    bytes: usize,
    access: RegionAccess,
) -> Result<(), i32> {
    if image == 0 || address < image || bytes == 0 {
        return Err(0);
    }
    let Some(end) = address.checked_add(bytes as u64) else {
        return Err(0);
    };
    let mut current = address;
    let region_size_expected = std::mem::size_of::<MEMORY_BASIC_INFORMATION>();
    while current < end {
        // SAFETY: `MEMORY_BASIC_INFORMATION` is POD; `VirtualQueryEx` validates remote VA range.
        let mut mbi: MEMORY_BASIC_INFORMATION = unsafe { std::mem::zeroed() };
        let ret =
            unsafe { VirtualQueryEx(process, current as *const _, &mut mbi, region_size_expected) };
        if ret == 0 {
            return Err(last_win32_error());
        }
        if ret != region_size_expected
            || (mbi.AllocationBase as usize as u64) != image
            || mbi.State != MEM_COMMIT
            || mbi.Type != MEM_IMAGE
            || (mbi.Protect & (PAGE_NOACCESS | PAGE_GUARD)) != 0
        {
            return Err(0);
        }
        let prot = mbi.Protect & 0xFF;
        match access {
            RegionAccess::Code => {
                if prot != PAGE_EXECUTE_READ {
                    return Err(0);
                }
            }
            RegionAccess::Data => {
                if prot != PAGE_READWRITE && prot != PAGE_WRITECOPY {
                    return Err(0);
                }
            }
            RegionAccess::Header => {
                if prot != PAGE_READONLY
                    && prot != PAGE_READWRITE
                    && prot != PAGE_WRITECOPY
                    && prot != PAGE_EXECUTE_READ
                {
                    return Err(0);
                }
            }
        }
        let start = mbi.BaseAddress as usize as u64;
        let size = mbi.RegionSize as u64;
        if start < image || start > current {
            return Err(0);
        }
        let Some(next) = start.checked_add(size) else {
            return Err(0);
        };
        if next <= current {
            return Err(0);
        }
        current = next;
        // A single 4-byte write must stay within one validated region.
        if access == RegionAccess::Data && current < end {
            return Err(0);
        }
    }
    Ok(())
}

struct CodeSample {
    rva: u32,
    expected: Vec<u8>,
}

/// Verifies a running process's mapped EXE or DLL image against the pinned on-disk file,
/// including PE headers, executable sections with x64 DIR64 relocations, and rotating 512B rechecks.
pub struct ImageVerifier {
    file: File,
    file_len: u64,
    nt_name: String,
    nt_name_w: Vec<u16>,
    volume_name: String,
    path_buf: Vec<u16>,
    headers: Vec<u8>,
    remote_headers: Vec<u8>,
    image_size: u32,
    optional: usize,
    section_start: usize,
    verified_base: u64,
    verified_process: usize,
    samples: Vec<CodeSample>,
    scratch: [u8; 512],
    cursor: usize,
    pub failure: ModuleResult,
}

impl ImageVerifier {
    pub fn new(file: File, nt_name: String, volume_name: String) -> Self {
        let file_len = file.metadata().map(|m| m.len()).unwrap_or(0);
        let nt_name_w: Vec<u16> = nt_name.encode_utf16().collect();
        Self {
            file,
            file_len,
            nt_name,
            nt_name_w,
            volume_name,
            path_buf: vec![0u16; 1024],
            headers: Vec::new(),
            remote_headers: Vec::new(),
            image_size: 0,
            optional: 0,
            section_start: 0,
            verified_base: 0,
            verified_process: 0,
            samples: Vec::new(),
            scratch: [0u8; 512],
            cursor: 0,
            failure: ModuleResult::default(),
        }
    }

    fn failed(&mut self, api: &str, code: i32) -> bool {
        self.failure = ModuleResult::fail(ModuleState::IdentityFailed, api, code);
        self.verified_base = 0;
        self.verified_process = 0;
        self.samples.clear();
        false
    }

    fn matches_name(&self, actual: &str) -> bool {
        if actual == self.nt_name {
            return true;
        }
        let Some(rel_root) = self.volume_name.get(4..).and_then(|s| s.find('\\')) else {
            return false;
        };
        let root = 4 + rel_root;
        let suffix = &self.volume_name[root..];
        let Some(nt_split) = self.nt_name.len().checked_sub(suffix.len()) else {
            return false;
        };
        if !self.nt_name.is_char_boundary(nt_split)
            || !self.nt_name[nt_split..].eq_ignore_ascii_case(suffix)
        {
            return false;
        }
        let device = &self.nt_name[..nt_split];
        let prefix = format!(r"{device}\");
        if actual.len() < prefix.len()
            || !actual.is_char_boundary(prefix.len())
            || !actual[..prefix.len()].eq_ignore_ascii_case(&prefix)
        {
            return false;
        }
        let relative = &actual[prefix.len()..];
        for part in relative.split('\\') {
            if part.is_empty()
                || part == "."
                || part == ".."
                || part.chars().any(|c| {
                    (c as u32) < 32 || matches!(c, '<' | '>' | ':' | '"' | '/' | '|' | '?' | '*')
                })
            {
                return false;
            }
        }
        let full_alias = format!("{}{}", &self.volume_name[..root + 1], relative);
        let Ok(alias_file) = File::open(&full_alias) else {
            return false;
        };
        same_file(&self.file, &alias_file).unwrap_or(false)
    }

    pub fn verify_running_process_image_identity(&mut self, process: HANDLE) -> bool {
        let len = loop {
            let mut cap = self.path_buf.len() as u32;
            // SAFETY: Valid process handle and reusable UTF-16 buffer; `PROCESS_NAME_NATIVE` returns NT path.
            let ok = unsafe {
                QueryFullProcessImageNameW(
                    process,
                    PROCESS_NAME_NATIVE,
                    self.path_buf.as_mut_ptr(),
                    &mut cap,
                )
            };
            if ok != 0 {
                if cap == 0 || (cap as usize) >= self.path_buf.len() {
                    if self.path_buf.len() < 32768 {
                        self.path_buf.resize(32768, 0);
                        continue;
                    }
                    return self.failed("QueryFullProcessImageNameW/Path", 0);
                }
                break cap as usize;
            }
            let err = last_win32_error();
            if err as u32 == ERROR_INSUFFICIENT_BUFFER && self.path_buf.len() < 32768 {
                self.path_buf.resize(32768, 0);
                continue;
            }
            return self.failed("QueryFullProcessImageNameW", err);
        };
        if self.path_buf[..len] != self.nt_name_w[..] {
            let actual = from_wide_slice(&self.path_buf[..len]);
            if !self.matches_name(&actual) {
                return self.failed("QueryFullProcessImageNameW/Path", 0);
            }
        }
        let mut main_mod: [*mut core::ffi::c_void; 1] = [std::ptr::null_mut()];
        let mut needed: u32 = 0;
        let ptr_sz = std::mem::size_of::<*mut core::ffi::c_void>() as u32;
        // SAFETY: Queries only the first (main EXE) module handle.
        let enum_ok = unsafe {
            EnumProcessModulesEx(
                process,
                main_mod.as_mut_ptr(),
                ptr_sz,
                &mut needed,
                LIST_MODULES_64BIT,
            )
        };
        if enum_ok == 0 {
            return self.failed("EnumProcessModulesEx/Main", last_win32_error());
        }
        if needed < ptr_sz || !needed.is_multiple_of(ptr_sz) {
            return self.failed("EnumProcessModulesEx/MainSize", 0);
        }
        self.verify_loaded_module_identity(process, main_mod[0] as usize as u64)
    }

    fn read_image_raw(
        process: HANDLE,
        image: u64,
        address: u64,
        data: &mut [u8],
        access: RegionAccess,
    ) -> Result<(), (String, i32)> {
        if let Err(err) = check_range(process, image, address, data.len(), access) {
            return Err((format!("VirtualQueryEx/{}", access.name()), err));
        }
        let mut read_bytes: usize = 0;
        // SAFETY: Valid process handle and writable slice `data`.
        let ok = unsafe {
            ReadProcessMemory(
                process,
                address as *const _,
                data.as_mut_ptr().cast(),
                data.len(),
                &mut read_bytes,
            )
        };
        if ok == 0 {
            return Err((
                format!("ReadProcessMemory/{}", access.name()),
                last_win32_error(),
            ));
        }
        if read_bytes != data.len() {
            return Err(("ReadProcessMemory/Short".to_string(), 0));
        }
        Ok(())
    }

    fn read_image(
        &mut self,
        process: HANDLE,
        image: u64,
        address: u64,
        data: &mut [u8],
        access: RegionAccess,
    ) -> bool {
        match Self::read_image_raw(process, image, address, data, access) {
            Ok(()) => true,
            Err((api, err)) => self.failed(&api, err),
        }
    }

    fn read_file(&mut self, offset: u64, buf: &mut [u8]) -> bool {
        if offset.saturating_add(buf.len() as u64) > self.file_len {
            return false;
        }
        if self.file.seek(SeekFrom::Start(offset)).is_err() {
            return false;
        }
        self.file.read_exact(buf).is_ok()
    }

    fn load_headers(&mut self) -> bool {
        let mut prefix = [0u8; 64];
        if !self.read_file(0, &mut prefix) || u16::from_le_bytes([prefix[0], prefix[1]]) != 0x5A4D {
            return false;
        }
        let pe = i32::from_le_bytes([prefix[60], prefix[61], prefix[62], prefix[63]]);
        if !(64..=65536).contains(&pe) {
            return false;
        }
        if !self.read_file(pe as u64, &mut prefix)
            || u32::from_le_bytes([prefix[0], prefix[1], prefix[2], prefix[3]]) != 0x4550
            || u16::from_le_bytes([prefix[4], prefix[5]]) != 0x8664
            || u16::from_le_bytes([prefix[24], prefix[25]]) != 0x20B
        {
            return false;
        }
        let sections = u16::from_le_bytes([prefix[6], prefix[7]]) as usize;
        let opt_size = u16::from_le_bytes([prefix[20], prefix[21]]) as usize;
        if sections == 0 || sections > 96 || opt_size < 240 {
            return false;
        }
        let optional = pe as usize + 24;
        let section_start = optional + opt_size;
        let total = section_start + 40 * sections;
        let mut data = vec![0u8; total];
        if !self.read_file(0, &mut data) {
            return false;
        }
        let size_of_headers =
            u32::from_le_bytes(data[optional + 60..optional + 64].try_into().unwrap());
        if total as u32 > size_of_headers {
            return false;
        }
        let image_size = u32::from_le_bytes(data[optional + 56..optional + 60].try_into().unwrap());
        if (image_size as usize) < total || image_size > i32::MAX as u32 {
            return false;
        }
        self.optional = optional;
        self.section_start = section_start;
        self.image_size = image_size;
        self.remote_headers = vec![0u8; total];
        self.headers = data;
        true
    }

    fn field_u32(&self, off: usize) -> u32 {
        u32::from_le_bytes(self.headers[off..off + 4].try_into().unwrap())
    }

    fn read_rva(&mut self, rva: u32, buf: &mut [u8]) -> bool {
        let mut s = self.section_start;
        while s < self.headers.len() {
            let va = self.field_u32(s + 12) as i64;
            let raw_size = self.field_u32(s + 16) as i64;
            let raw_off = self.field_u32(s + 20) as u64;
            let delta = (rva as i64) - va;
            if delta >= 0 && delta + (buf.len() as i64) <= raw_size {
                return self.read_file(raw_off + delta as u64, buf);
            }
            s += 40;
        }
        false
    }

    fn read_relocations(&mut self) -> Option<Vec<u32>> {
        if self.field_u32(self.optional + 108) <= 5 {
            return Some(Vec::new());
        }
        let size = self.field_u32(self.optional + 156);
        if size == 0 {
            return Some(Vec::new());
        }
        if size > 8 * 1024 * 1024 {
            return None;
        }
        let rva = self.field_u32(self.optional + 152);
        let mut table = vec![0u8; size as usize];
        if !self.read_rva(rva, &mut table) {
            return None;
        }
        let mut sorted: Vec<u32> = Vec::with_capacity((size as usize) / 2);
        let mut pos = 0usize;
        while pos < table.len() {
            if table.len() - pos < 8 {
                return None;
            }
            let page = u32::from_le_bytes(table[pos..pos + 4].try_into().unwrap());
            let block = i32::from_le_bytes(table[pos + 4..pos + 8].try_into().unwrap());
            if block < 8
                || (block as usize) > table.len() - pos
                || (block & 1) != 0
                || page >= self.image_size
            {
                return None;
            }
            let mut entry = pos + 8;
            while entry < pos + block as usize {
                let fixup = u16::from_le_bytes([table[entry], table[entry + 1]]);
                let kind = fixup >> 12;
                if kind != 0 {
                    if kind != 10 {
                        return None;
                    }
                    sorted.push(page + u32::from(fixup & 4095));
                }
                entry += 2;
            }
            pos += block as usize;
        }
        sorted.sort_unstable();
        if sorted.windows(2).any(|w| w[0] == w[1]) {
            return None;
        }
        Some(sorted)
    }

    fn remember(
        &mut self,
        rva: u32,
        expected: &[u8],
        imports: u32,
        import_size: u32,
        primary: bool,
    ) {
        let mut start = 0usize;
        let end = expected.len();
        while start < end && self.samples.len() < 256 {
            let first = start;
            while start < end && (rva + start as u32).wrapping_sub(imports) >= import_size {
                start += 1;
            }
            if start > first {
                let sample = CodeSample {
                    rva: rva + first as u32,
                    expected: expected[first..start].to_vec(),
                };
                if primary {
                    self.samples.insert(0, sample);
                } else {
                    self.samples.push(sample);
                }
            }
            while start < end && (rva + start as u32).wrapping_sub(imports) < import_size {
                start += 1;
            }
        }
    }

    fn recheck(&mut self, process: HANDLE, image: u64, sample_idx: usize) -> bool {
        let rva = self.samples[sample_idx].rva;
        let len = self.samples[sample_idx].expected.len();
        let mut buf = [0u8; 512];
        if !self.read_image(
            process,
            image,
            image + rva as u64,
            &mut buf[..len],
            RegionAccess::Code,
        ) {
            return false;
        }
        if buf[..len] != self.samples[sample_idx].expected[..] {
            return self.failed("Code/Window", 0);
        }
        true
    }

    fn verify_code(&mut self, process: HANDLE, image: u64) -> bool {
        self.samples.clear();
        self.cursor = 0;
        let Some(sorted_relocs) = self.read_relocations() else {
            return false;
        };
        let image_base = i64::from_le_bytes(
            self.headers[self.optional + 24..self.optional + 32]
                .try_into()
                .unwrap(),
        );
        let delta = (image as i64).wrapping_sub(image_base);
        let num_dirs = self.field_u32(self.optional + 108);
        let imports = if num_dirs > 12 {
            self.field_u32(self.optional + 208)
        } else {
            0
        };
        let import_size = if num_dirs > 12 {
            self.field_u32(self.optional + 212)
        } else {
            0
        };

        const CHUNK_SIZE: usize = 65536;
        let mut remote = vec![0u8; CHUNK_SIZE];
        let mut expected = vec![0u8; CHUNK_SIZE];
        let mut fixup_bytes = [0u8; 8];
        let mut compared = 0usize;
        let mut has_text = false;

        let section_count = (self.headers.len() - self.section_start) / 40;
        for idx in 0..section_count {
            let s = self.section_start + idx * 40;
            let chars = self.field_u32(s + 36);
            if (chars & 0x2000_0000) == 0 {
                continue;
            }
            let mut name_raw = [0u8; 8];
            name_raw.copy_from_slice(&self.headers[s..s + 8]);
            let name_len = name_raw.iter().position(|&b| b == 0).unwrap_or(8);
            let sec_name = &name_raw[..name_len];
            if sec_name == b"fothk" {
                continue;
            }
            if sec_name == b".text" {
                has_text = true;
            }
            let rva = self.field_u32(s + 12);
            let length = self.field_u32(s + 8).min(self.field_u32(s + 16));
            let raw_offset = self.field_u32(s + 20);
            if (chars & 0x8000_0000) != 0
                || length == 0
                || length > 128 * 1024 * 1024
                || (rva as u64) + (length as u64) > (self.image_size as u64)
                || (raw_offset as u64) + (length as u64) > self.file_len
            {
                return false;
            }

            let mut rel_start = 0usize;
            while rel_start < sorted_relocs.len() && sorted_relocs[rel_start] < rva {
                rel_start += 1;
            }
            let sec_end = rva + length;
            let mut rel_end = rel_start;
            while rel_end < sorted_relocs.len() && sorted_relocs[rel_end] < sec_end {
                if (sorted_relocs[rel_end] as u64) + 8 > (sec_end as u64) {
                    return false;
                }
                rel_end += 1;
            }

            let total_len = length as usize;
            let window = self.scratch.len().min(total_len);
            let windows = 8usize.min(total_len.div_ceil(window));
            let mut win_starts = Vec::with_capacity(windows);
            let mut win_bufs = Vec::with_capacity(windows);
            for k in 0..windows {
                let ws = (total_len - window) * k / (windows - 1).max(1);
                win_starts.push(ws);
                win_bufs.push(vec![0u8; window]);
            }

            let mut rel_cursor = rel_start;
            let mut i = 0usize;
            while i < total_len {
                let count = CHUNK_SIZE.min(total_len - i);
                if !self.read_file(raw_offset as u64 + i as u64, &mut expected[..count]) {
                    return false;
                }
                let chunk_rva = rva + i as u32;
                let chunk_end_rva = chunk_rva + count as u32;
                let mut next_cursor = rel_cursor;
                let mut prev_fixup_end: u32 = 0;
                for (r, &fixup) in sorted_relocs
                    .iter()
                    .enumerate()
                    .take(rel_end)
                    .skip(rel_cursor)
                {
                    if fixup >= chunk_end_rva {
                        break;
                    }
                    if fixup + 8 <= chunk_rva {
                        next_cursor = r + 1;
                        continue;
                    }
                    // Fast path: non-overlapping fixup wholly inside the already-loaded chunk avoids
                    // a Seek + 8-byte ReadFile syscall per relocation while preserving exact disk bytes.
                    if fixup >= chunk_rva && fixup + 8 <= chunk_end_rva && fixup >= prev_fixup_end {
                        let off = (fixup - chunk_rva) as usize;
                        fixup_bytes.copy_from_slice(&expected[off..off + 8]);
                    } else {
                        let file_pos = (raw_offset as u64) + (fixup - rva) as u64;
                        if !self.read_file(file_pos, &mut fixup_bytes) {
                            return false;
                        }
                    }
                    prev_fixup_end = prev_fixup_end.max(fixup + 8);
                    let relocated = i64::from_le_bytes(fixup_bytes).wrapping_add(delta);
                    let rel_bytes = relocated.to_le_bytes();
                    for (b, &rb) in rel_bytes.iter().enumerate() {
                        let byte_rva = fixup + b as u32;
                        if byte_rva >= chunk_rva && byte_rva < chunk_end_rva {
                            expected[(byte_rva - chunk_rva) as usize] = rb;
                        }
                    }
                }
                rel_cursor = next_cursor;

                for k in 0..windows {
                    let ws = win_starts[k];
                    let we = ws + window;
                    let os = i.max(ws);
                    let oe = (i + count).min(we);
                    if os < oe {
                        win_bufs[k][os - ws..oe - ws].copy_from_slice(&expected[os - i..oe - i]);
                    }
                }

                if !self.read_image(
                    process,
                    image,
                    image + chunk_rva as u64,
                    &mut remote[..count],
                    RegionAccess::Code,
                ) {
                    return false;
                }
                if import_size == 0
                    || chunk_end_rva <= imports
                    || chunk_rva >= imports.saturating_add(import_size)
                {
                    if remote[..count] != expected[..count] {
                        return false;
                    }
                    compared += count;
                } else {
                    for j in 0..count {
                        let cur = chunk_rva + j as u32;
                        if cur >= imports && cur - imports < import_size {
                            continue;
                        }
                        if remote[j] != expected[j] {
                            return false;
                        }
                        compared += 1;
                    }
                }
                i += CHUNK_SIZE;
            }

            let previous = self.samples.len();
            let is_text = sec_name == b".text";
            for k in 0..windows {
                self.remember(
                    rva + win_starts[k] as u32,
                    &win_bufs[k],
                    imports,
                    import_size,
                    is_text && k == 0,
                );
            }
            if is_text && self.samples.len() == previous {
                return false;
            }
        }

        has_text && compared > 0 && !self.samples.is_empty()
    }

    pub fn verify_loaded_module_identity(&mut self, process: HANDLE, image: u64) -> bool {
        self.failure = ModuleResult::default();
        if image == 0 || process.is_null() {
            return self.failed("PE/Headers", 0);
        }
        if self.headers.is_empty() && !self.load_headers() {
            return self.failed("PE/Headers", 0);
        }
        if self.verified_base != 0
            && (self.verified_process != process as usize || self.verified_base != image)
        {
            return self.failed("Image/BaseChanged", 0);
        }
        let len = loop {
            // SAFETY: Valid process handle, mapped base address, and reusable UTF-16 buffer.
            let got = unsafe {
                GetMappedFileNameW(
                    process,
                    image as *mut _,
                    self.path_buf.as_mut_ptr(),
                    self.path_buf.len() as u32,
                )
            };
            if got == 0 {
                return self.failed("GetMappedFileNameW", last_win32_error());
            }
            if (got as usize) >= self.path_buf.len() {
                if self.path_buf.len() < 32768 {
                    self.path_buf.resize(32768, 0);
                    continue;
                }
                return self.failed("GetMappedFileNameW/Path", 0);
            }
            break got as usize;
        };
        if self.path_buf[..len] != self.nt_name_w[..] {
            let mapped = from_wide_slice(&self.path_buf[..len]);
            if !self.matches_name(&mapped) {
                return self.failed("GetMappedFileNameW/Path", 0);
            }
        }

        // SAFETY: `MODULEINFO` is POD.
        let mut info: MODULEINFO = unsafe { std::mem::zeroed() };
        let ok = unsafe {
            GetModuleInformation(
                process,
                image as *mut _,
                &mut info,
                std::mem::size_of::<MODULEINFO>() as u32,
            )
        };
        if ok == 0 {
            return self.failed("GetModuleInformation", last_win32_error());
        }
        if info.lpBaseOfDll as usize as u64 != image || info.SizeOfImage != self.image_size {
            return self.failed("GetModuleInformation/Image", 0);
        }

        let header_len = self.headers.len();
        if self.remote_headers.len() != header_len {
            self.remote_headers.resize(header_len, 0);
        }
        if let Err((api, err)) = Self::read_image_raw(
            process,
            image,
            image,
            &mut self.remote_headers,
            RegionAccess::Header,
        ) {
            return self.failed(&api, err);
        }
        let base_off = self.optional + 24;
        if self.headers[..base_off] != self.remote_headers[..base_off] {
            return self.failed("PE/Headers", 0);
        }
        let mapped_base = i64::from_le_bytes(
            self.remote_headers[base_off..base_off + 8]
                .try_into()
                .unwrap(),
        );
        let file_base =
            i64::from_le_bytes(self.headers[base_off..base_off + 8].try_into().unwrap());
        if mapped_base != image as i64 && mapped_base != file_base {
            return self.failed("PE/ImageBase", 0);
        }
        if self.headers[base_off + 8..header_len] != self.remote_headers[base_off + 8..header_len] {
            return self.failed("PE/Headers", 0);
        }

        if self.verified_base != 0 {
            if !self.recheck(process, image, 0) {
                return false;
            }
            if self.samples.len() == 1 {
                return true;
            }
            self.cursor = self.cursor % (self.samples.len() - 1) + 1;
            let idx = self.cursor;
            return self.recheck(process, image, idx);
        }

        if !self.verify_code(process, image) {
            if self.failure.state == ModuleState::Unknown {
                self.failed("Code/Full", 0);
            }
            return false;
        }
        self.verified_process = process as usize;
        self.verified_base = image;
        true
    }
}
