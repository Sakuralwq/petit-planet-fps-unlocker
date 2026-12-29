use std::ffi::c_void;
use std::fs::File;
use std::io::{Read, Seek, SeekFrom};
use std::os::windows::io::AsRawHandle;
use std::path::Path;
use std::ptr::{null, null_mut};

use pp_core::trust::{
    AuthenticodeTrustStatus, CERT_E_REVOCATION_FAILURE, CRYPT_E_NO_REVOCATION_CHECK,
    CRYPT_E_REVOCATION_OFFLINE, TRUST_E_FAIL, TargetIdentityInfo, classify_trust_result,
};
use windows_sys::Win32::Foundation::{HANDLE, INVALID_HANDLE_VALUE, SetLastError};
use windows_sys::Win32::Security::Cryptography::{
    BCRYPT_HASH_HANDLE, BCRYPT_SHA256_ALG_HANDLE, BCryptCreateHash, BCryptDestroyHash,
    BCryptFinishHash, BCryptHashData, CERT_CONTEXT, CERT_NAME_SIMPLE_DISPLAY_TYPE,
    CERT_NAME_STR_ENABLE_PUNYCODE_FLAG, CERT_X500_NAME_STR, CertGetNameStringW, CertNameToStrW,
    X509_ASN_ENCODING,
};
use windows_sys::Win32::Security::WinTrust::{
    WINTRUST_DATA, WINTRUST_DATA_0, WINTRUST_FILE_INFO, WTD_CACHE_ONLY_URL_RETRIEVAL,
    WTD_CHOICE_FILE, WTD_REVOCATION_CHECK_CHAIN_EXCLUDE_ROOT, WTD_REVOKE_WHOLECHAIN,
    WTD_STATEACTION_CLOSE, WTD_STATEACTION_VERIFY, WTD_UI_NONE, WTD_UICONTEXT_EXECUTE,
    WTHelperGetProvCertFromChain, WTHelperGetProvSignerFromChain, WTHelperProvDataFromStateData,
    WinVerifyTrust,
};
use windows_sys::core::GUID;

use crate::util::{from_wide_nul, last_win32_error, to_wide_null};

const WINTRUST_ACTION_GENERIC_VERIFY_V2: GUID = GUID {
    data1: 0x00AA_C56B,
    data2: 0xCD44,
    data3: 0x11D0,
    data4: [0x8C, 0xC2, 0x00, 0xC0, 0x4F, 0xC2, 0x95, 0xEE],
};

struct HashHandle(BCRYPT_HASH_HANDLE);
impl Drop for HashHandle {
    fn drop(&mut self) {
        if !self.0.is_null() {
            // SAFETY: Valid CNG hash handle created by `BCryptCreateHash`.
            unsafe {
                BCryptDestroyHash(self.0);
            }
        }
    }
}

/// Computes SHA-256 via Windows CNG (`bcrypt.dll`) using the OS built-in SHA-256 pseudo-handle
/// (`BCRYPT_SHA256_ALG_HANDLE`, supported on Windows 10 1607+; our minimum OS is Windows 10 19041)
/// to avoid repeated `BCryptOpenAlgorithmProvider`/`BCryptCloseAlgorithmProvider` calls.
pub fn sha256_bytes(data: &[u8]) -> Result<[u8; 32], i32> {
    let mut hash: BCRYPT_HASH_HANDLE = null_mut();
    // SAFETY: `BCRYPT_SHA256_ALG_HANDLE` is a permanent OS pseudo-handle; CNG allocates internal
    // hash object when `pbHashObject` is null. Must never be passed to `BCryptCloseAlgorithmProvider`.
    let st = unsafe {
        BCryptCreateHash(
            BCRYPT_SHA256_ALG_HANDLE,
            &mut hash,
            null_mut(),
            0,
            null(),
            0,
            0,
        )
    };
    if st != 0 {
        return Err(st);
    }
    let _hash = HashHandle(hash);

    if !data.is_empty() {
        for chunk in data.chunks(1024 * 1024) {
            // SAFETY: Valid hash handle and readable chunk buffer.
            let st = unsafe { BCryptHashData(hash, chunk.as_ptr(), chunk.len() as u32, 0) };
            if st != 0 {
                return Err(st);
            }
        }
    }

    let mut digest = [0u8; 32];
    // SAFETY: Valid hash handle and 32-byte output buffer for SHA-256.
    let st = unsafe { BCryptFinishHash(hash, digest.as_mut_ptr(), digest.len() as u32, 0) };
    if st != 0 {
        return Err(st);
    }
    Ok(digest)
}

pub fn sha256_reader<R: Read>(mut reader: R) -> Result<[u8; 32], std::io::Error> {
    let mut hash: BCRYPT_HASH_HANDLE = null_mut();
    // SAFETY: `BCRYPT_SHA256_ALG_HANDLE` is a permanent OS pseudo-handle on Windows 10 1607+.
    let st = unsafe {
        BCryptCreateHash(
            BCRYPT_SHA256_ALG_HANDLE,
            &mut hash,
            null_mut(),
            0,
            null(),
            0,
            0,
        )
    };
    if st != 0 {
        return Err(std::io::Error::other(format!(
            "BCryptCreateHash failed: 0x{:08X}",
            st as u32
        )));
    }
    let _hash = HashHandle(hash);

    let mut buf = [0u8; 65536];
    loop {
        let n = reader.read(&mut buf)?;
        if n == 0 {
            break;
        }
        // SAFETY: Valid hash handle and initialized buffer slice of length `n`.
        let st = unsafe { BCryptHashData(hash, buf.as_ptr(), n as u32, 0) };
        if st != 0 {
            return Err(std::io::Error::other(format!(
                "BCryptHashData failed: 0x{:08X}",
                st as u32
            )));
        }
    }

    let mut digest = [0u8; 32];
    // SAFETY: Valid hash handle and 32-byte digest output.
    let st = unsafe { BCryptFinishHash(hash, digest.as_mut_ptr(), digest.len() as u32, 0) };
    if st != 0 {
        return Err(std::io::Error::other(format!(
            "BCryptFinishHash failed: 0x{:08X}",
            st as u32
        )));
    }
    Ok(digest)
}

pub fn sha256_file_hex_dashed(path: &Path) -> Result<String, std::io::Error> {
    let file = File::open(path)?;
    let digest = sha256_reader(file)?;
    Ok(format_hex_dashed(&digest))
}

pub fn sha256_file_hex_upper(path: &Path) -> Result<String, std::io::Error> {
    let file = File::open(path)?;
    let digest = sha256_reader(file)?;
    Ok(format_hex_upper(&digest))
}

pub fn sha256_open_file_hex_upper(file: &mut File) -> Result<String, std::io::Error> {
    file.seek(SeekFrom::Start(0))?;
    let digest = sha256_reader(file)?;
    Ok(format_hex_upper(&digest))
}

pub fn format_hex_dashed(bytes: &[u8]) -> String {
    let mut out = String::with_capacity(bytes.len() * 3);
    for (i, b) in bytes.iter().enumerate() {
        use std::fmt::Write as _;
        if i > 0 {
            out.push('-');
        }
        let _ = write!(out, "{b:02X}");
    }
    out
}

pub fn format_hex_upper(bytes: &[u8]) -> String {
    let mut out = String::with_capacity(bytes.len() * 2);
    for b in bytes {
        use std::fmt::Write as _;
        let _ = write!(out, "{b:02X}");
    }
    out
}

#[derive(Debug, Clone)]
pub struct AuthenticodeRawResult {
    pub call_ok: bool,
    pub trust_hr: i32,
    pub last_win32_error: i32,
    pub signer_cn: String,
    pub signer_subject: String,
}

pub fn verify_file_authenticode_raw(file_path: &str) -> AuthenticodeRawResult {
    let Ok(file) = File::open(file_path) else {
        return AuthenticodeRawResult {
            call_ok: false,
            trust_hr: TRUST_E_FAIL,
            last_win32_error: last_win32_error(),
            signer_cn: String::new(),
            signer_subject: String::new(),
        };
    };
    verify_open_file_authenticode_raw(file_path, &file)
}

pub fn verify_open_file_authenticode_raw(file_path: &str, file: &File) -> AuthenticodeRawResult {
    let handle = file.as_raw_handle() as HANDLE;
    if handle.is_null() || handle == INVALID_HANDLE_VALUE {
        return AuthenticodeRawResult {
            call_ok: false,
            trust_hr: TRUST_E_FAIL,
            last_win32_error: 6,
            signer_cn: String::new(),
            signer_subject: String::new(),
        };
    }

    let wide_path = to_wide_null(file_path);
    let mut file_info = WINTRUST_FILE_INFO {
        cbStruct: std::mem::size_of::<WINTRUST_FILE_INFO>() as u32,
        pcwszFilePath: wide_path.as_ptr(),
        hFile: handle,
        pgKnownSubject: null_mut(),
    };

    let mut wvt_data = WINTRUST_DATA {
        cbStruct: std::mem::size_of::<WINTRUST_DATA>() as u32,
        pPolicyCallbackData: null_mut(),
        pSIPClientData: null_mut(),
        dwUIChoice: WTD_UI_NONE,
        fdwRevocationChecks: WTD_REVOKE_WHOLECHAIN,
        dwUnionChoice: WTD_CHOICE_FILE,
        Anonymous: WINTRUST_DATA_0 {
            pFile: &mut file_info,
        },
        dwStateAction: WTD_STATEACTION_VERIFY,
        hWVTStateData: null_mut(),
        pwszURLReference: null_mut(),
        dwProvFlags: WTD_REVOCATION_CHECK_CHAIN_EXCLUDE_ROOT | WTD_CACHE_ONLY_URL_RETRIEVAL,
        dwUIContext: WTD_UICONTEXT_EXECUTE,
        pSignatureSettings: null_mut(),
    };

    let mut action = WINTRUST_ACTION_GENERIC_VERIFY_V2;
    // SAFETY: Clear thread-local LastError before WinVerifyTrust per v1.0.4 security invariant;
    // structs have exact Win32 layout and lifetimes outlive both VERIFY and CLOSE calls.
    // Extract leaf signer certificate directly from `hWVTStateData` BEFORE `WTD_STATEACTION_CLOSE`
    // so signer extraction stays bound to the pinned `hFile` (zero path re-open / zero TOCTOU)
    // while strictly preserving `WTD_CHOICE_FILE` embedded-signature trust semantics.
    let (trust_hr, last_err, signer_cn, signer_subject) = unsafe {
        SetLastError(0);
        let hr = WinVerifyTrust(
            INVALID_HANDLE_VALUE,
            &mut action,
            (&mut wvt_data as *mut WINTRUST_DATA).cast::<c_void>(),
        );
        let err = last_win32_error();

        let (cn, subj) = if !wvt_data.hWVTStateData.is_null()
            && (hr == 0
                || hr == CERT_E_REVOCATION_FAILURE
                || hr == CRYPT_E_REVOCATION_OFFLINE
                || hr == CRYPT_E_NO_REVOCATION_CHECK)
        {
            extract_signer_from_wvt_state(wvt_data.hWVTStateData).unwrap_or_default()
        } else {
            (String::new(), String::new())
        };

        if !wvt_data.hWVTStateData.is_null() {
            wvt_data.dwStateAction = WTD_STATEACTION_CLOSE;
            SetLastError(0);
            WinVerifyTrust(
                INVALID_HANDLE_VALUE,
                &mut action,
                (&mut wvt_data as *mut WINTRUST_DATA).cast::<c_void>(),
            );
        }
        (hr, err, cn, subj)
    };

    AuthenticodeRawResult {
        call_ok: true,
        trust_hr,
        last_win32_error: last_err,
        signer_cn,
        signer_subject,
    }
}

pub fn verify_file_authenticode(
    file_path: &str,
    expected_publishers: &[&str],
) -> (bool, AuthenticodeTrustStatus, i32, String) {
    let raw = verify_file_authenticode_raw(file_path);
    if !raw.call_ok {
        return (
            false,
            AuthenticodeTrustStatus::VerificationError,
            raw.trust_hr,
            String::new(),
        );
    }
    let (status, _) = classify_trust_result(
        raw.trust_hr,
        raw.last_win32_error,
        &raw.signer_cn,
        expected_publishers,
    );
    (
        status == AuthenticodeTrustStatus::ValidExpectedPublisher,
        status,
        raw.trust_hr,
        raw.signer_cn,
    )
}

/// Extracts leaf Authenticode signer SimpleName (CN) and Subject X.500 string directly from
/// a live `WinVerifyTrust` state handle (`hWVTStateData`) before `WTD_STATEACTION_CLOSE`.
///
/// # Safety
/// `state_data` must be a non-null `hWVTStateData` returned by `WinVerifyTrust(WTD_STATEACTION_VERIFY)`
/// that has not yet been closed.
unsafe fn extract_signer_from_wvt_state(state_data: HANDLE) -> Option<(String, String)> {
    let prov_data = unsafe { WTHelperProvDataFromStateData(state_data) };
    if prov_data.is_null() {
        return None;
    }
    let signer = unsafe { WTHelperGetProvSignerFromChain(prov_data, 0, 0, 0) };
    if signer.is_null() {
        return None;
    }
    let prov_cert = unsafe { WTHelperGetProvCertFromChain(signer, 0) };
    if prov_cert.is_null() {
        return None;
    }
    let cert_ctx: *const CERT_CONTEXT = unsafe { (*prov_cert).pCert };
    if cert_ctx.is_null() {
        return None;
    }

    let mut cn_buf = [0u16; 512];
    let cn_len = unsafe {
        CertGetNameStringW(
            cert_ctx,
            CERT_NAME_SIMPLE_DISPLAY_TYPE,
            0,
            null_mut(),
            cn_buf.as_mut_ptr(),
            cn_buf.len() as u32,
        )
    };
    let cn = if cn_len > 1 {
        from_wide_nul(&cn_buf)
    } else {
        String::new()
    };

    let mut subj_buf = [0u16; 1024];
    let subj_len = unsafe {
        let info = (*cert_ctx).pCertInfo;
        if info.is_null() {
            0
        } else {
            CertNameToStrW(
                X509_ASN_ENCODING,
                &(*info).Subject,
                CERT_X500_NAME_STR | CERT_NAME_STR_ENABLE_PUNYCODE_FLAG,
                subj_buf.as_mut_ptr(),
                subj_buf.len() as u32,
            )
        }
    };
    let subject = if subj_len > 1 {
        from_wide_nul(&subj_buf)
    } else {
        String::new()
    };

    Some((cn, subject))
}

#[link(name = "version")]
unsafe extern "system" {
    fn GetFileVersionInfoSizeW(lptstrfilename: *const u16, lpdwhandle: *mut u32) -> u32;
    fn GetFileVersionInfoW(
        lptstrfilename: *const u16,
        dwhandle: u32,
        dwlen: u32,
        lpdata: *mut c_void,
    ) -> i32;
    fn VerQueryValueW(
        pblock: *const c_void,
        lpsubblock: *const u16,
        lplpbuffer: *mut *mut c_void,
        pulen: *mut u32,
    ) -> i32;
}

/// Reads auxiliary PE FileVersionInfo strings via `version.dll` (never establishes trust).
pub fn read_auxiliary_file_version_info(file_path: &str, info: &mut TargetIdentityInfo) {
    let wide_path = to_wide_null(file_path);
    let mut handle: u32 = 0;
    // SAFETY: `wide_path` is NUL-terminated UTF-16; `handle` is valid out pointer.
    let size = unsafe { GetFileVersionInfoSizeW(wide_path.as_ptr(), &mut handle) };
    if size == 0 {
        return;
    }
    let mut data = vec![0u8; size as usize];
    // SAFETY: `data` has `size` bytes matching `GetFileVersionInfoSizeW`.
    if unsafe {
        GetFileVersionInfoW(
            wide_path.as_ptr(),
            0,
            size,
            data.as_mut_ptr().cast::<c_void>(),
        )
    } == 0
    {
        return;
    }

    let query_str = |subblock: &str| -> Option<String> {
        let sub = to_wide_null(subblock);
        let mut ptr: *mut c_void = null_mut();
        let mut len: u32 = 0;
        // SAFETY: `data` is a valid version resource block; `VerQueryValueW` returns pointer inside `data`.
        let ok = unsafe {
            VerQueryValueW(
                data.as_ptr().cast::<c_void>(),
                sub.as_ptr(),
                &mut ptr,
                &mut len,
            )
        };
        if ok == 0 || ptr.is_null() || len == 0 {
            return None;
        }
        // SAFETY: `ptr` points to `len` UTF-16 code units inside `data`.
        let slice = unsafe { std::slice::from_raw_parts(ptr.cast::<u16>(), len as usize) };
        Some(from_wide_nul(slice))
    };

    // Determine translation (lang, codepage), defaulting to 040904B0
    let mut lang_cp = String::from("040904b0");
    {
        let sub = to_wide_null(r"\VarFileInfo\Translation");
        let mut ptr: *mut c_void = null_mut();
        let mut len: u32 = 0;
        // SAFETY: `VerQueryValueW` yields a pointer to `(u16, u16)` translation pair.
        if unsafe {
            VerQueryValueW(
                data.as_ptr().cast::<c_void>(),
                sub.as_ptr(),
                &mut ptr,
                &mut len,
            )
        } != 0
            && !ptr.is_null()
            && len >= 4
        {
            let pair = unsafe { std::slice::from_raw_parts(ptr.cast::<u16>(), 2) };
            lang_cp = format!("{:04x}{:04x}", pair[0], pair[1]);
        }
    }

    let get_field = |field: &str| -> String {
        query_str(&format!(r"\StringFileInfo\{lang_cp}\{field}"))
            .or_else(|| query_str(&format!(r"\StringFileInfo\040904b0\{field}")))
            .or_else(|| query_str(&format!(r"\StringFileInfo\040904e4\{field}")))
            .unwrap_or_default()
    };

    info.product_version = get_field("ProductVersion");
    info.file_version = get_field("FileVersion");
    info.product_name = get_field("ProductName");
    info.company_name = get_field("CompanyName");
    info.legal_copyright = get_field("LegalCopyright");
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn sha256_matches_known_vector() {
        let empty = sha256_bytes(b"").unwrap();
        assert_eq!(
            format_hex_upper(&empty),
            "E3B0C44298FC1C149AFBF4C8996FB92427AE41E4649B934CA495991B7852B855"
        );
        let digest = sha256_bytes(b"abc").unwrap();
        assert_eq!(
            format_hex_upper(&digest),
            "BA7816BF8F01CFEA414140DE5DAE2223B00361A396177A9CB410FF61F20015AD"
        );
        let reader_digest = sha256_reader(&b"abc"[..]).unwrap();
        assert_eq!(reader_digest, digest);
    }

    #[test]
    fn verify_system_signed_binary_notepad() {
        let sys_exe = r"C:\Windows\System32\notepad.exe";
        if Path::new(sys_exe).exists() {
            let raw = verify_file_authenticode_raw(sys_exe);
            assert!(raw.call_ok);
            // Catalog-only Windows binaries must NOT be unconditionally treated as ValidExpectedPublisher.
            let (status, _) = classify_trust_result(
                raw.trust_hr,
                raw.last_win32_error,
                &raw.signer_cn,
                pp_core::trust::EXPECTED_EXE_PUBLISHERS,
            );
            assert_ne!(status, AuthenticodeTrustStatus::ValidExpectedPublisher);
            let mut info = TargetIdentityInfo::default();
            read_auxiliary_file_version_info(sys_exe, &mut info);
            assert!(!info.product_version.is_empty() || !info.file_version.is_empty());
        }
    }

    #[test]
    fn verify_embedded_signed_pe_via_volume_guid_extracts_signer_cn() {
        use windows_sys::Win32::Storage::FileSystem::VOLUME_NAME_GUID;
        let candidates = [
            r"C:\Program Files\dotnet\dotnet.exe",
            r"C:\Program Files\PowerShell\7\pwsh.exe",
            r"C:\Windows\System32\WindowsPowerShell\v1.0\powershell.exe",
        ];
        for cand in candidates {
            if !Path::new(cand).is_file() {
                continue;
            }
            let file = File::open(cand).expect("open signed binary");
            let vol_path =
                crate::launch_files::final_name(&file, VOLUME_NAME_GUID).expect("volume path");
            let raw = verify_open_file_authenticode_raw(&vol_path, &file);
            if raw.call_ok && raw.trust_hr == 0 && !raw.signer_cn.is_empty() {
                let (cls_other, hard_other) = classify_trust_result(
                    raw.trust_hr,
                    raw.last_win32_error,
                    &raw.signer_cn,
                    pp_core::trust::EXPECTED_EXE_PUBLISHERS,
                );
                assert_eq!(cls_other, AuthenticodeTrustStatus::ValidOtherPublisher);
                assert!(!hard_other);

                let expected = [raw.signer_cn.as_str()];
                let (cls_ok, hard_ok) = classify_trust_result(
                    raw.trust_hr,
                    raw.last_win32_error,
                    &raw.signer_cn,
                    &expected,
                );
                assert_eq!(cls_ok, AuthenticodeTrustStatus::ValidExpectedPublisher);
                assert!(!hard_ok);
                return;
            }
        }
        panic!(
            "expected at least one embedded-signed system PE binary to verify with non-empty CN"
        );
    }
}
