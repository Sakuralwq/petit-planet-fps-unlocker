use std::ffi::OsStr;
use std::os::windows::ffi::OsStrExt;
use std::path::{Path, PathBuf};
use std::sync::atomic::{AtomicU64, Ordering};
use windows_sys::Win32::Foundation::{CloseHandle, GetLastError, HANDLE, INVALID_HANDLE_VALUE};
use windows_sys::Win32::Security::Cryptography::{
    BCRYPT_USE_SYSTEM_PREFERRED_RNG, BCryptGenRandom,
};
use windows_sys::Win32::Storage::FileSystem::{GetFullPathNameW, MoveFileExW};
use windows_sys::Win32::System::SystemInformation::GetSystemTime;
use windows_sys::Win32::System::Threading::GetCurrentProcessId;

/// RAII wrapper for Win32 kernel handles (`CloseHandle` on drop).
#[derive(Debug)]
pub struct OwnedHandle(HANDLE);

// SAFETY: Win32 kernel HANDLEs are process-wide handles safe to transfer across threads.
unsafe impl Send for OwnedHandle {}
// SAFETY: Shared read-only access to the raw handle value is safe across threads.
unsafe impl Sync for OwnedHandle {}

impl OwnedHandle {
    pub fn from_raw(h: HANDLE) -> Option<Self> {
        if h.is_null() || h == INVALID_HANDLE_VALUE {
            None
        } else {
            Some(Self(h))
        }
    }

    pub fn raw(&self) -> HANDLE {
        self.0
    }

    pub fn into_raw(self) -> HANDLE {
        let h = self.0;
        std::mem::forget(self);
        h
    }
}

impl Drop for OwnedHandle {
    fn drop(&mut self) {
        if !self.0.is_null() && self.0 != INVALID_HANDLE_VALUE {
            // SAFETY: `self.0` is a valid owned kernel handle not yet closed.
            unsafe {
                CloseHandle(self.0);
            }
            self.0 = std::ptr::null_mut();
        }
    }
}

pub fn to_wide_null(s: &str) -> Vec<u16> {
    let mut v: Vec<u16> = s.encode_utf16().collect();
    v.push(0);
    v
}

pub fn path_to_wide_null(p: &Path) -> Vec<u16> {
    let mut v: Vec<u16> = OsStr::new(p).encode_wide().collect();
    v.push(0);
    v
}

pub fn from_wide_nul(buf: &[u16]) -> String {
    let len = buf.iter().position(|&c| c == 0).unwrap_or(buf.len());
    String::from_utf16_lossy(&buf[..len])
}

pub fn from_wide_slice(buf: &[u16]) -> String {
    String::from_utf16_lossy(buf)
}

/// Zero-allocation exact comparison between a UTF-16 slice and an ASCII string.
#[inline]
pub fn wide_eq_ascii(wide: &[u16], ascii: &str) -> bool {
    let bytes = ascii.as_bytes();
    if wide.len() != bytes.len() {
        return false;
    }
    wide.iter()
        .zip(bytes.iter())
        .all(|(&w, &b)| w == u16::from(b))
}

/// Zero-allocation ASCII case-insensitive comparison between a UTF-16 slice and an ASCII string.
#[inline]
pub fn wide_eq_ascii_ignore_case(wide: &[u16], ascii: &str) -> bool {
    let bytes = ascii.as_bytes();
    if wide.len() != bytes.len() {
        return false;
    }
    wide.iter()
        .zip(bytes.iter())
        .all(|(&w, &b)| w < 128 && (w as u8).eq_ignore_ascii_case(&b))
}

/// Zero-allocation ASCII case-insensitive comparison on a NUL-terminated UTF-16 buffer.
#[inline]
pub fn wide_nul_eq_ascii_ignore_case(buf: &[u16], ascii: &str) -> bool {
    let len = buf.iter().position(|&c| c == 0).unwrap_or(buf.len());
    wide_eq_ascii_ignore_case(&buf[..len], ascii)
}

/// Zero-allocation exact ASCII prefix check on a UTF-16 slice.
#[inline]
pub fn wide_starts_with_ascii(wide: &[u16], prefix: &str) -> bool {
    let bytes = prefix.as_bytes();
    wide.len() >= bytes.len() && wide_eq_ascii(&wide[..bytes.len()], prefix)
}

/// Zero-allocation exact ASCII substring check on a UTF-16 slice.
#[inline]
pub fn wide_contains_ascii(wide: &[u16], needle: &str) -> bool {
    let bytes = needle.as_bytes();
    if bytes.is_empty() {
        return true;
    }
    if wide.len() < bytes.len() {
        return false;
    }
    let first = u16::from(bytes[0]);
    let limit = wide.len() - bytes.len();
    let mut i = 0;
    while i <= limit {
        match wide[i..=limit].iter().position(|&w| w == first) {
            Some(rel) => i += rel,
            None => return false,
        }
        if wide_eq_ascii(&wide[i..i + bytes.len()], needle) {
            return true;
        }
        i += 1;
    }
    false
}

pub fn last_win32_error() -> i32 {
    // SAFETY: `GetLastError` has no preconditions and reads thread-local error state.
    unsafe { GetLastError() as i32 }
}

pub fn utc_timestamp_iso8601() -> String {
    // SAFETY: `SYSTEMTIME` is plain POD zero-initializable; `GetSystemTime` writes all fields.
    let st = unsafe {
        let mut s = std::mem::zeroed();
        GetSystemTime(&mut s);
        s
    };
    format!(
        "{:04}-{:02}-{:02}T{:02}:{:02}:{:02}.{:03}Z",
        st.wYear, st.wMonth, st.wDay, st.wHour, st.wMinute, st.wSecond, st.wMilliseconds
    )
}

pub fn utc_timestamp_compact() -> String {
    // SAFETY: `SYSTEMTIME` is plain POD zero-initializable; `GetSystemTime` writes all fields.
    let st = unsafe {
        let mut s = std::mem::zeroed();
        GetSystemTime(&mut s);
        s
    };
    format!(
        "{:04}{:02}{:02}{:02}{:02}{:02}{:03}",
        st.wYear, st.wMonth, st.wDay, st.wHour, st.wMinute, st.wSecond, st.wMilliseconds
    )
}

static NONCE_COUNTER: AtomicU64 = AtomicU64::new(1);

/// Generates a 16-byte (32 hex char) random identifier using Windows CNG `BCryptGenRandom`.
pub fn random_hex_id(len_chars: usize) -> String {
    let mut bytes = [0u8; 16];
    // SAFETY: `bytes` is a valid writable 16-byte buffer; system RNG requires null algorithm handle.
    let status = unsafe {
        BCryptGenRandom(
            std::ptr::null_mut(),
            bytes.as_mut_ptr(),
            bytes.len() as u32,
            BCRYPT_USE_SYSTEM_PREFERRED_RNG,
        )
    };
    if status != 0 {
        let pid = unsafe { GetCurrentProcessId() } as u64;
        let seq = NONCE_COUNTER.fetch_add(1, Ordering::Relaxed);
        bytes[..8].copy_from_slice(&pid.to_le_bytes());
        bytes[8..].copy_from_slice(&seq.to_le_bytes());
    }
    let mut hex = String::with_capacity(32);
    for b in bytes {
        use std::fmt::Write as _;
        let _ = write!(hex, "{b:02x}");
    }
    hex.truncate(len_chars.min(32));
    hex
}

pub fn redact_sensitive_paths(text: &str) -> String {
    let profile = std::env::var("USERPROFILE").unwrap_or_default();
    if profile.is_empty() {
        pp_core::redact::redact_sensitive_paths_with_profile(text, &[])
    } else {
        pp_core::redact::redact_sensitive_paths_with_profile(text, &[profile.as_str()])
    }
}

pub fn redact_user_path(text: &str) -> String {
    let local = std::env::var("LOCALAPPDATA").unwrap_or_default();
    let appdata = std::env::var("APPDATA").unwrap_or_default();
    let profile = std::env::var("USERPROFILE").unwrap_or_default();
    pp_core::redact::redact_user_path_with_env(text, &local, &appdata, &profile)
}

/// Formats a `std::io::Error` into a concise, locale-independent English diagnostic string so
/// OS-localized `FormatMessageW` text (e.g. zh-CN "拒绝访问") never leaks non-matching language
/// text into English/Japanese/Korean/Traditional-Chinese UI dialogs or diagnostics.
pub fn format_io_error(e: &std::io::Error) -> String {
    if let Some(code) = e.raw_os_error() {
        let label = match code {
            2 => "File not found",
            3 => "Path not found",
            5 => "Access is denied",
            17 => "Cross-device link",
            19 => "Write protected",
            32 => "Sharing violation",
            33 => "Lock violation",
            39 | 112 => "Disk full",
            80 | 183 => "File already exists",
            87 => "Invalid parameter",
            123 => "Invalid path syntax",
            145 => "Directory not empty",
            206 => "Path too long",
            1175..=1178 => "File replacement failed",
            _ => match e.kind() {
                std::io::ErrorKind::NotFound => "Not found",
                std::io::ErrorKind::PermissionDenied => "Access is denied",
                std::io::ErrorKind::AlreadyExists => "Already exists",
                std::io::ErrorKind::InvalidInput => "Invalid input",
                std::io::ErrorKind::WriteZero => "Write failed",
                std::io::ErrorKind::Interrupted => "Operation interrupted",
                std::io::ErrorKind::TimedOut => "Operation timed out",
                _ => "I/O error",
            },
        };
        return format!("{label} (Win32={code})");
    }
    redact_user_path(&e.to_string())
}

pub fn is_valid_x64_dll_file(path: &Path) -> bool {
    let Ok(mut f) = std::fs::File::open(path) else {
        return false;
    };
    use std::io::Read as _;
    let mut buf = [0u8; 512];
    let Ok(n) = f.read(&mut buf) else {
        return false;
    };
    if n < 64 || buf[0] != 0x4D || buf[1] != 0x5A {
        return false;
    }
    let pe_off = i32::from_le_bytes([buf[0x3C], buf[0x3D], buf[0x3E], buf[0x3F]]);
    if pe_off < 0 || (pe_off as usize) + 6 > n {
        return false;
    }
    let p = pe_off as usize;
    buf[p] == b'P'
        && buf[p + 1] == b'E'
        && buf[p + 2] == 0
        && buf[p + 3] == 0
        && u16::from_le_bytes([buf[p + 4], buf[p + 5]]) == 0x8664
}

/// Atomic Win32 file move that FAILS CLOSED (`ERROR_ALREADY_EXISTS`) if `dst` already exists.
/// Unlike `std::fs::rename` on Windows (which passes `ReplaceIfExists = TRUE`), this matches
/// .NET 2-arg `File.Move(src, dst)` and protects unresolved recovery journals and concurrent external edits.
pub fn move_file_no_overwrite(src: &Path, dst: &Path) -> Result<(), std::io::Error> {
    let src_w = path_to_wide_null(src);
    let dst_w = path_to_wide_null(dst);
    // SAFETY: Both paths are valid NUL-terminated UTF-16 strings; flags=0 forbids overwriting `dst`.
    let ok = unsafe { MoveFileExW(src_w.as_ptr(), dst_w.as_ptr(), 0) };
    if ok != 0 {
        Ok(())
    } else {
        Err(std::io::Error::from_raw_os_error(last_win32_error()))
    }
}

pub fn utf16_len(s: &str) -> usize {
    s.encode_utf16().count()
}

/// Resolves a path to its normalized full Win32 path without adding `\\?\` for normal paths,
/// producing identical results whether or not the target already exists on disk.
pub fn normalize_full_path(path: &Path) -> PathBuf {
    let wide = path_to_wide_null(path);
    let mut stack_buf = [0u16; 512];
    // SAFETY: Valid NUL-terminated UTF-16 input and 512-u16 stack output buffer.
    let len = unsafe {
        GetFullPathNameW(
            wide.as_ptr(),
            stack_buf.len() as u32,
            stack_buf.as_mut_ptr(),
            std::ptr::null_mut(),
        )
    };
    let resolved = if len > 0 && (len as usize) < stack_buf.len() {
        from_wide_slice(&stack_buf[..len as usize])
    } else if len == 0 {
        return path.to_path_buf();
    } else {
        let cap = (len as usize).min(32768);
        let mut heap_buf = vec![0u16; cap];
        // SAFETY: Valid NUL-terminated UTF-16 input and heap buffer sized to reported length.
        let len2 = unsafe {
            GetFullPathNameW(
                wide.as_ptr(),
                heap_buf.len() as u32,
                heap_buf.as_mut_ptr(),
                std::ptr::null_mut(),
            )
        };
        if len2 == 0 || (len2 as usize) >= heap_buf.len() {
            return path.to_path_buf();
        }
        from_wide_slice(&heap_buf[..len2 as usize])
    };
    let stripped = resolved.strip_prefix(r"\\?\").unwrap_or(&resolved);
    if utf16_len(stripped) < 260 && !stripped.starts_with("Volume{") {
        PathBuf::from(stripped)
    } else {
        PathBuf::from(resolved)
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn format_io_error_is_locale_independent_ascii_for_win32_codes() {
        let denied = std::io::Error::from_raw_os_error(5);
        let msg = format_io_error(&denied);
        assert_eq!(msg, "Access is denied (Win32=5)");
        assert!(msg.is_ascii());

        let sharing = std::io::Error::from_raw_os_error(32);
        assert_eq!(format_io_error(&sharing), "Sharing violation (Win32=32)");

        let custom = std::io::Error::other("custom internal message");
        assert_eq!(format_io_error(&custom), "custom internal message");
    }

    #[test]
    fn zero_alloc_wide_ascii_helpers_match_utf16_semantics() {
        let unity: Vec<u16> = "UnityPlayer.dll".encode_utf16().collect();
        assert!(wide_eq_ascii(&unity, "UnityPlayer.dll"));
        assert!(!wide_eq_ascii(&unity, "unityplayer.dll"));
        assert!(wide_eq_ascii_ignore_case(&unity, "UNITYPLAYER.DLL"));
        assert!(wide_starts_with_ascii(&unity, "Unity"));
        assert!(wide_contains_ascii(&unity, "Player"));
        assert!(!wide_contains_ascii(&unity, "GameAssembly"));

        let mut nul_buf = [0u16; 32];
        for (dst, ch) in nul_buf.iter_mut().zip("PetitPlanet.exe".encode_utf16()) {
            *dst = ch;
        }
        assert!(wide_nul_eq_ascii_ignore_case(&nul_buf, "petitplanet.exe"));
        assert!(!wide_nul_eq_ascii_ignore_case(&nul_buf, "other.exe"));

        // Non-ASCII UTF-16 must never alias ASCII bytes via truncation.
        let cjk: Vec<u16> = "星布谷地".encode_utf16().collect();
        assert!(!wide_eq_ascii_ignore_case(&cjk, "abcd"));
        assert!(!wide_contains_ascii(&cjk, "a"));
    }
}
