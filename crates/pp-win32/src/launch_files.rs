use std::fs::{File, OpenOptions};
use std::io::{Read, Seek, SeekFrom};
use std::os::windows::fs::OpenOptionsExt;
use std::os::windows::io::AsRawHandle;
use std::path::Path;
use std::ptr::null_mut;

use pp_core::pe::{ByteSource, PRIMARY_PATTERN, resolve_fps_rva_from_source, verify_pe64_header};
use pp_core::state::{ModuleResult, ModuleState};
use pp_core::trust::TargetIdentityInfo;
use windows_sys::Win32::Foundation::{HANDLE, INVALID_HANDLE_VALUE};
use windows_sys::Win32::Storage::FileSystem::{
    BY_HANDLE_FILE_INFORMATION, CreateFileW, FILE_ATTRIBUTE_DIRECTORY,
    FILE_ATTRIBUTE_REPARSE_POINT, FILE_FLAG_BACKUP_SEMANTICS, FILE_FLAG_OPEN_REPARSE_POINT,
    FILE_ID_INFO, FILE_READ_ATTRIBUTES, FILE_SHARE_READ, FILE_SHARE_WRITE, FILE_TRAVERSE,
    FileIdInfo, GetFileInformationByHandle, GetFileInformationByHandleEx,
    GetFinalPathNameByHandleW, GetShortPathNameW, OPEN_EXISTING, VOLUME_NAME_DOS, VOLUME_NAME_GUID,
    VOLUME_NAME_NT,
};
use windows_sys::Win32::System::Diagnostics::Debug::ReadProcessMemory;

use crate::crypto::{
    AuthenticodeRawResult, read_auxiliary_file_version_info, sha256_open_file_hex_upper,
    verify_open_file_authenticode_raw,
};
use crate::module_query::{ImageVerifier, RegionAccess, check_range};
use crate::util::{OwnedHandle, from_wide_slice, last_win32_error, to_wide_null, utf16_len};

pub struct FileByteSource<'a>(&'a mut File, u64);

impl<'a> FileByteSource<'a> {
    pub fn new(file: &'a mut File) -> Result<Self, std::io::Error> {
        let len = file.metadata()?.len();
        Ok(Self(file, len))
    }
}

impl ByteSource for FileByteSource<'_> {
    fn len(&self) -> u64 {
        self.1
    }

    fn read_exact_at(&mut self, offset: u64, buf: &mut [u8]) -> bool {
        if offset.saturating_add(buf.len() as u64) > self.1 {
            return false;
        }
        if self.0.seek(SeekFrom::Start(offset)).is_err() {
            return false;
        }
        self.0.read_exact(buf).is_ok()
    }
}

/// Holds pinned file handles and ancestor directory handles against swap/rename/junction attacks.
pub struct LaunchFiles {
    _directories: Vec<OwnedHandle>,
    exe: File,
    dll: File,
    exe_path: String,
    dll_path: String,
    pub image_path: String,
    physical_image_path: String,
    directory_path: String,
    pub identity: String,
    pub display_identity: String,
    exe_signer_cn: String,
    dll_signer_cn: String,
    exe_trust_cls: &'static str,
    dll_trust_cls: &'static str,
    instruction_rva: u32,
    displacement: i32,
    process_image: Option<ImageVerifier>,
    unity_image: Option<ImageVerifier>,
    pub failure: ModuleResult,
}

impl LaunchFiles {
    pub fn open(exe_path: &str, unity_path: &str) -> Result<Self, String> {
        let exe = OpenOptions::new()
            .read(true)
            .share_mode(FILE_SHARE_READ)
            .open(exe_path)
            .map_err(|e| format!("无法打开游戏主程序：{e}"))?;
        let dll = OpenOptions::new()
            .read(true)
            .share_mode(FILE_SHARE_READ)
            .open(unity_path)
            .map_err(|e| format!("无法打开 UnityPlayer.dll：{e}"))?;

        let physical_image_path = final_name(&exe, VOLUME_NAME_GUID)?;
        let directory_path = Path::new(&physical_image_path)
            .parent()
            .map(|p| p.to_string_lossy().into_owned())
            .ok_or_else(|| "未能确认游戏目录。".to_string())?;
        let mut image_path = final_name(&exe, VOLUME_NAME_DOS)?;
        if let Some(stripped) = image_path.strip_prefix(r"\\?\")
            && utf16_len(stripped) < 260
        {
            image_path = stripped.to_string();
        }
        let img_name = Path::new(&image_path)
            .file_name()
            .and_then(|s| s.to_str())
            .unwrap_or("");
        let sel_name = Path::new(exe_path)
            .file_name()
            .and_then(|s| s.to_str())
            .unwrap_or("");
        if !img_name.eq_ignore_ascii_case(sel_name) {
            return Err("实际 EXE 文件名与所选目标不一致。".to_string());
        }

        let directories = pin_directories(&physical_image_path)?;
        let files = Self {
            _directories: directories,
            exe,
            dll,
            exe_path: exe_path.to_string(),
            dll_path: unity_path.to_string(),
            image_path,
            physical_image_path,
            directory_path,
            identity: String::new(),
            display_identity: String::new(),
            exe_signer_cn: String::new(),
            dll_signer_cn: String::new(),
            exe_trust_cls: "VerificationError",
            dll_trust_cls: "VerificationError",
            instruction_rva: 0,
            displacement: 0,
            process_image: None,
            unity_image: None,
            failure: ModuleResult::default(),
        };
        files.check_names()?;
        Ok(files)
    }

    pub fn get_launch_path(&self) -> Result<String, String> {
        let plain = self
            .image_path
            .strip_prefix(r"\\?\")
            .unwrap_or(&self.image_path);
        if utf16_len(plain) < 260 {
            return Ok(plain.to_string());
        }
        let wide = to_wide_null(&self.image_path);
        let mut buf = vec![0u16; 32768];
        // SAFETY: `wide` is NUL-terminated UTF-16; `buf` has 32768 u16 slots.
        let len = unsafe { GetShortPathNameW(wide.as_ptr(), buf.as_mut_ptr(), buf.len() as u32) };
        if len == 0 || (len as usize) >= buf.len() {
            return Err("无法取得游戏 EXE 的短路径。".to_string());
        }
        let cand_raw = from_wide_slice(&buf[..len as usize]);
        let cand = cand_raw.strip_prefix(r"\\?\").unwrap_or(&cand_raw);
        if utf16_len(cand) >= 260 {
            return Err("游戏 EXE 短路径仍达到或超过 260 个字符，已拒绝创建进程。".to_string());
        }
        check_file_id(&format!(r"\\?\{cand}"), &self.exe)?;
        Ok(cand.to_string())
    }

    pub fn get_working_directory(&self) -> Result<String, String> {
        let directory = Path::new(&self.image_path)
            .parent()
            .map(|p| p.to_string_lossy().into_owned())
            .ok_or_else(|| "无法解析游戏工作目录。".to_string())?;
        if let Some(stripped) = directory.strip_prefix(r"\\?\")
            && utf16_len(stripped) < 260
        {
            return Ok(stripped.to_string());
        }
        if utf16_len(&directory) < 260 {
            return Ok(directory);
        }
        let wide = to_wide_null(&directory);
        let mut buf = vec![0u16; 32768];
        // SAFETY: Valid UTF-16 path and output buffer.
        let count = unsafe { GetShortPathNameW(wide.as_ptr(), buf.as_mut_ptr(), buf.len() as u32) };
        if count > 0 && (count as usize) < buf.len() {
            let s_raw = from_wide_slice(&buf[..count as usize]);
            let s = s_raw.strip_prefix(r"\\?\").unwrap_or(&s_raw);
            if utf16_len(s) < 260 {
                let exe_name = Path::new(&self.image_path)
                    .file_name()
                    .and_then(|n| n.to_str())
                    .unwrap_or(pp_core::DEFAULT_GAME_EXE_NAME);
                check_file_id(&format!(r"\\?\{s}\{exe_name}"), &self.exe)?;
                return Ok(s.to_string());
            }
        }
        Err("游戏工作目录过长，Windows 未提供可用于启动的同目录短路径。".to_string())
    }

    pub fn check_names(&self) -> Result<(), String> {
        let expected_dll = format!(r"{}\UnityPlayer.dll", self.directory_path);
        let cur_exe = final_name(&self.exe, VOLUME_NAME_GUID)?;
        let cur_dll = final_name(&self.dll, VOLUME_NAME_GUID)?;
        if cur_exe != self.physical_image_path || !cur_dll.eq_ignore_ascii_case(&expected_dll) {
            return Err("验证期间文件位置已变化，或两个文件未位于同一实际目录。".to_string());
        }
        check_file_id(&self.exe_path, &self.exe)?;
        check_file_id(&self.dll_path, &self.dll)?;
        check_file_id(&self.image_path, &self.exe)?;
        check_file_id(&self.physical_image_path, &self.exe)?;
        check_file_id(&expected_dll, &self.dll)?;
        Ok(())
    }

    pub fn verify_exe_authenticode(&self) -> Result<AuthenticodeRawResult, String> {
        let path = final_name(&self.exe, VOLUME_NAME_GUID)?;
        Ok(verify_open_file_authenticode_raw(&path, &self.exe))
    }

    pub fn verify_dll_authenticode(&self) -> Result<AuthenticodeRawResult, String> {
        let path = final_name(&self.dll, VOLUME_NAME_GUID)?;
        Ok(verify_open_file_authenticode_raw(&path, &self.dll))
    }

    pub fn verify_exe_pe64(&mut self) -> Result<(), String> {
        let mut src = FileByteSource::new(&mut self.exe)
            .map_err(|e| format!("校验目标 PE 文件头失败：{e}"))?;
        verify_pe64_header(&mut src)
    }

    pub fn verify_dll_pe64(&mut self) -> Result<(), String> {
        let mut src = FileByteSource::new(&mut self.dll)
            .map_err(|e| format!("校验目标 PE 文件头失败：{e}"))?;
        verify_pe64_header(&mut src)
    }

    pub fn read_exe_fvi(&self, info: &mut TargetIdentityInfo) {
        if let Ok(p) = final_name(&self.exe, VOLUME_NAME_GUID) {
            read_auxiliary_file_version_info(&p, info);
        }
    }

    pub fn read_dll_fvi(&self, info: &mut TargetIdentityInfo) {
        if let Ok(p) = final_name(&self.dll, VOLUME_NAME_GUID) {
            read_auxiliary_file_version_info(&p, info);
        }
    }

    /// Records verified Authenticode metadata so full SHA-256 identity can be computed
    /// either immediately (when confirmation/retry comparison is required) or lazily from
    /// the continuously pinned `FILE_SHARE_READ` handles before closing them on `MonitoringError` (B5).
    pub fn record_trust_metadata(
        &mut self,
        exe_info: &TargetIdentityInfo,
        dll_info: &TargetIdentityInfo,
    ) {
        self.exe_signer_cn = exe_info.signer_common_name.clone();
        self.dll_signer_cn = dll_info.signer_common_name.clone();
        self.exe_trust_cls = exe_info
            .trust_classification
            .map(|c| c.as_str())
            .unwrap_or("VerificationError");
        self.dll_trust_cls = dll_info
            .trust_classification
            .map(|c| c.as_str())
            .unwrap_or("VerificationError");
    }

    /// Computes full SHA-256 identity from the pinned `FILE_SHARE_READ` handles if not already captured.
    /// Because `self.exe` and `self.dll` are held with `FILE_SHARE_READ` (no write/delete sharing)
    /// continuously from `LaunchFiles::open`, deferred computation produces the bit-for-bit identical
    /// full SHA-256 identity as upfront computation without any security semantic change.
    pub fn ensure_identity(&mut self) -> Result<&str, String> {
        if !self.identity.is_empty() {
            return Ok(&self.identity);
        }
        let exe_hash = sha256_open_file_hex_upper(&mut self.exe)
            .map_err(|e| format!("无法计算 EXE 哈希：{e}"))?;
        let dll_hash = sha256_open_file_hex_upper(&mut self.dll)
            .map_err(|e| format!("无法计算 DLL 哈希：{e}"))?;
        let describe = |name: &str, signer_cn: &str, hash: &str| {
            let cn = if signer_cn.is_empty() {
                "（无可用发布者）"
            } else {
                signer_cn
            };
            format!("{name}  CN={cn}\nSHA-256={hash}")
        };
        self.display_identity = format!(
            "{}\n{}",
            describe("PetitPlanet.exe", &self.exe_signer_cn, &exe_hash),
            describe("UnityPlayer.dll", &self.dll_signer_cn, &dll_hash)
        );
        let exe_id = file_id(&self.exe)?;
        let dll_id = file_id(&self.dll)?;
        self.identity = format!(
            "{}\n{}{}\n{}\n{}\n{}",
            self.physical_image_path,
            exe_id,
            dll_id,
            self.exe_trust_cls,
            self.dll_trust_cls,
            self.display_identity
        );
        Ok(&self.identity)
    }

    pub fn capture_identity(
        &mut self,
        exe_info: &TargetIdentityInfo,
        dll_info: &TargetIdentityInfo,
    ) -> Result<(), String> {
        self.record_trust_metadata(exe_info, dll_info);
        self.identity.clear();
        self.ensure_identity().map(|_| ())
    }

    pub fn scan(&mut self) -> Result<(u32, u32), String> {
        let mut src = FileByteSource::new(&mut self.dll)
            .map_err(|e| format!("读取 UnityPlayer.dll 失败：{e}"))?;
        let res = resolve_fps_rva_from_source(&mut src)?;
        self.instruction_rva = res.instruction_rva;
        let disp = (res.fps_rva as i64) - (res.instruction_rva as i64) - 6;
        self.displacement = i32::try_from(disp).map_err(|_| "位移超出 i32 范围。".to_string())?;
        Ok((res.fps_rva, res.image_size))
    }

    pub fn matches_process(&mut self, process: HANDLE) -> bool {
        if process.is_null() || process == INVALID_HANDLE_VALUE {
            return false;
        }
        if self.process_image.is_none() {
            let Ok(nt) = final_name(&self.exe, VOLUME_NAME_NT) else {
                self.failure = ModuleResult::fail(ModuleState::IdentityFailed, "FinalName/EXE", 0);
                return false;
            };
            let Ok(cloned) = self.exe.try_clone() else {
                self.failure = ModuleResult::fail(ModuleState::IdentityFailed, "Clone/EXE", 0);
                return false;
            };
            self.process_image = Some(ImageVerifier::new(
                cloned,
                nt,
                self.physical_image_path.clone(),
            ));
        }
        let verifier = self.process_image.as_mut().unwrap();
        let ok = verifier.verify_running_process_image_identity(process);
        self.failure = verifier.failure.clone();
        ok
    }

    pub fn matches_module(&mut self, process: HANDLE, module_base: u64) -> bool {
        if self.unity_image.is_none() {
            let Ok(nt) = final_name(&self.dll, VOLUME_NAME_NT) else {
                self.failure = ModuleResult::fail(ModuleState::IdentityFailed, "FinalName/DLL", 0);
                return false;
            };
            let Ok(vol) = final_name(&self.dll, VOLUME_NAME_GUID) else {
                self.failure = ModuleResult::fail(ModuleState::IdentityFailed, "FinalVol/DLL", 0);
                return false;
            };
            let Ok(cloned) = self.dll.try_clone() else {
                self.failure = ModuleResult::fail(ModuleState::IdentityFailed, "Clone/DLL", 0);
                return false;
            };
            self.unity_image = Some(ImageVerifier::new(cloned, nt, vol));
        }
        let verifier = self.unity_image.as_mut().unwrap();
        let ok = verifier.verify_loaded_module_identity(process, module_base);
        self.failure = verifier.failure.clone();
        ok
    }

    pub fn can_access_target(&mut self, process: HANDLE, module_base: u64, address: u64) -> bool {
        self.failure = ModuleResult::fail(ModuleState::IdentityFailed, "Target/Instruction", 0);
        if self.instruction_rva == 0 || self.instruction_rva > i32::MAX as u32 {
            return false;
        }
        if let Err(err) = check_range(process, module_base, address, 4, RegionAccess::Data) {
            self.failure =
                ModuleResult::fail(ModuleState::IdentityFailed, "VirtualQueryEx/Data", err);
            return false;
        }
        let Some(code_addr) = module_base.checked_add(self.instruction_rva as u64) else {
            return false;
        };
        if let Err(err) = check_range(
            process,
            module_base,
            code_addr,
            PRIMARY_PATTERN.len(),
            RegionAccess::Code,
        ) {
            self.failure = ModuleResult::fail(
                ModuleState::IdentityFailed,
                "VirtualQueryEx/Instruction",
                err,
            );
            return false;
        }
        let mut instruction = [0u8; PRIMARY_PATTERN.len()];
        let mut read_bytes: usize = 0;
        // SAFETY: Valid process handle and destination buffer sized to `PRIMARY_PATTERN.len()`.
        let ok = unsafe {
            ReadProcessMemory(
                process,
                code_addr as *const _,
                instruction.as_mut_ptr().cast(),
                instruction.len(),
                &mut read_bytes,
            )
        };
        if ok == 0 {
            self.failure = ModuleResult::fail(
                ModuleState::IdentityFailed,
                "ReadProcessMemory/Instruction",
                last_win32_error(),
            );
            return false;
        }
        if read_bytes != instruction.len() {
            return false;
        }
        let disp = i32::from_le_bytes([
            instruction[2],
            instruction[3],
            instruction[4],
            instruction[5],
        ]);
        let target_calc = (code_addr as i64).wrapping_add(6).wrapping_add(disp as i64);
        if disp != self.displacement || target_calc != address as i64 {
            return false;
        }
        for (i, pat) in PRIMARY_PATTERN.iter().enumerate() {
            if let Some(exp) = pat
                && instruction[i] != *exp
            {
                return false;
            }
        }
        self.failure = ModuleResult::default();
        true
    }
}

pub fn final_name(file: &File, volume_flags: u32) -> Result<String, String> {
    let mut buf = vec![0u16; 32768];
    let h = file.as_raw_handle() as HANDLE;
    // SAFETY: `h` is a valid open file handle; `buf` has 32768 u16 slots.
    let count =
        unsafe { GetFinalPathNameByHandleW(h, buf.as_mut_ptr(), buf.len() as u32, volume_flags) };
    if count == 0 || (count as usize) >= buf.len() {
        return Err(format!(
            "无法确认本地文件的最终路径 (Win32={})。",
            last_win32_error()
        ));
    }
    Ok(from_wide_slice(&buf[..count as usize]))
}

fn pin_directories(physical_image_path: &str) -> Result<Vec<OwnedHandle>, String> {
    if !physical_image_path.starts_with(r"\\?\Volume{") {
        return Err("未能确认本地卷。".to_string());
    }
    let Some(rel_root_end) = physical_image_path[4..].find('\\') else {
        return Err("未能确认本地卷。".to_string());
    };
    let root_end = 4 + rel_root_end;
    let mut handles = Vec::new();
    let bytes = physical_image_path.as_bytes();
    let mut idx = root_end + 1;
    while idx < bytes.len() {
        if bytes[idx] == b'\\' {
            let dir_slice = &physical_image_path[..idx];
            let wide = to_wide_null(dir_slice);
            // SAFETY: Opens ancestor directory with `OPEN_REPARSE_POINT` to detect/reject junctions without following them.
            let h = unsafe {
                CreateFileW(
                    wide.as_ptr(),
                    FILE_TRAVERSE | FILE_READ_ATTRIBUTES,
                    FILE_SHARE_READ | FILE_SHARE_WRITE,
                    null_mut(),
                    OPEN_EXISTING,
                    FILE_FLAG_BACKUP_SEMANTICS | FILE_FLAG_OPEN_REPARSE_POINT,
                    null_mut(),
                )
            };
            let Some(owned) = OwnedHandle::from_raw(h) else {
                return Err(format!(
                    "无法保护游戏目录的实际位置 (Win32={})。",
                    last_win32_error()
                ));
            };
            // SAFETY: `BY_HANDLE_FILE_INFORMATION` is POD; `owned.raw()` is a valid directory handle.
            let mut info: BY_HANDLE_FILE_INFORMATION = unsafe { std::mem::zeroed() };
            let ok = unsafe { GetFileInformationByHandle(owned.raw(), &mut info) };
            let mask = FILE_ATTRIBUTE_DIRECTORY | FILE_ATTRIBUTE_REPARSE_POINT;
            if ok == 0 || (info.dwFileAttributes & mask) != FILE_ATTRIBUTE_DIRECTORY {
                return Err("无法保护游戏目录的实际位置（检测到符号链接或联接点）。".to_string());
            }
            handles.push(owned);
        }
        idx += 1;
    }
    Ok(handles)
}

pub fn file_id(file: &File) -> Result<String, String> {
    let h = file.as_raw_handle() as HANDLE;
    // SAFETY: `FILE_ID_INFO` is POD, 24 bytes; `GetFileInformationByHandleEx` writes full struct.
    let mut id: FILE_ID_INFO = unsafe { std::mem::zeroed() };
    let ok = unsafe {
        GetFileInformationByHandleEx(
            h,
            FileIdInfo,
            (&mut id as *mut FILE_ID_INFO).cast(),
            std::mem::size_of::<FILE_ID_INFO>() as u32,
        )
    };
    if ok != 0 {
        let low = u64::from_le_bytes(id.FileId.Identifier[0..8].try_into().unwrap());
        let high = u64::from_le_bytes(id.FileId.Identifier[8..16].try_into().unwrap());
        if high == 0 && low == 0 {
            return Err("卷未提供有效的文件标识。".to_string());
        }
        return Ok(format!(
            "{:016X}:{:016X}{:016X}",
            id.VolumeSerialNumber, high, low
        ));
    }
    let err = last_win32_error();
    if err != 1 && err != 50 && err != 87 {
        return Err(format!("无法读取文件标识 (Win32={err})。"));
    }
    // SAFETY: Fallback for volumes without `FileIdInfo`.
    let mut info: BY_HANDLE_FILE_INFORMATION = unsafe { std::mem::zeroed() };
    if unsafe { GetFileInformationByHandle(h, &mut info) } == 0
        || (info.nFileIndexHigh == 0 && info.nFileIndexLow == 0)
    {
        return Err("无法确认文件标识。".to_string());
    }
    Ok(format!(
        "{:08X}{:08X}{:08X}",
        info.dwVolumeSerialNumber, info.nFileIndexHigh, info.nFileIndexLow
    ))
}

pub fn same_file(first: &File, second: &File) -> Result<bool, String> {
    Ok(file_id(first)? == file_id(second)?)
}

fn check_file_id(path: &str, expected: &File) -> Result<(), String> {
    let current = OpenOptions::new()
        .read(true)
        .share_mode(FILE_SHARE_READ)
        .open(path)
        .map_err(|e| format!("无法重新打开文件进行身份核对：{e}"))?;
    if !same_file(&current, expected)? {
        return Err("文件身份在验证期间已改变，已中止。".to_string());
    }
    Ok(())
}

#[cfg(test)]
mod tests {
    use super::*;
    use pp_core::trust::AuthenticodeTrustStatus;

    #[test]
    fn lazy_ensure_identity_matches_upfront_capture_after_file_seeks() {
        let dir = std::env::temp_dir().join(format!("pp-lf-b5-{}", crate::util::random_hex_id(10)));
        std::fs::create_dir_all(&dir).unwrap();
        let exe_path = dir.join("PetitPlanet.exe");
        let dll_path = dir.join("UnityPlayer.dll");
        std::fs::write(&exe_path, b"MZ-fake-exe-payload-0123456789").unwrap();
        std::fs::write(&dll_path, b"MZ-fake-dll-payload-abcdef").unwrap();

        let exe_info = TargetIdentityInfo {
            signer_common_name: "miHoYo Co.,Ltd.".to_string(),
            trust_classification: Some(AuthenticodeTrustStatus::ValidExpectedPublisher),
            ..Default::default()
        };
        let dll_info = TargetIdentityInfo {
            signer_common_name: "Unity Technologies ApS".to_string(),
            trust_classification: Some(AuthenticodeTrustStatus::ValidExpectedPublisher),
            ..Default::default()
        };

        let mut upfront =
            LaunchFiles::open(exe_path.to_str().unwrap(), dll_path.to_str().unwrap()).unwrap();
        upfront.capture_identity(&exe_info, &dll_info).unwrap();

        let mut lazy =
            LaunchFiles::open(exe_path.to_str().unwrap(), dll_path.to_str().unwrap()).unwrap();
        lazy.record_trust_metadata(&exe_info, &dll_info);
        assert!(lazy.identity.is_empty());
        // Simulate arbitrary file pointer movement during PE checks/scans before deferred hashing
        let mut scratch = [0u8; 8];
        lazy.exe.read_exact(&mut scratch).unwrap();
        lazy.dll.read_exact(&mut scratch).unwrap();

        let lazy_id = lazy.ensure_identity().unwrap().to_string();
        assert_eq!(lazy_id, upfront.identity);
        assert_eq!(lazy.display_identity, upfront.display_identity);

        drop(upfront);
        drop(lazy);
        let _ = std::fs::remove_dir_all(&dir);
    }
}
