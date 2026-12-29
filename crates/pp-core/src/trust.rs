use alloc::format;
use alloc::string::{String, ToString};

pub const EXPECTED_EXE_PUBLISHERS: &[&str] = &["miHoYo Co.,Ltd."];
pub const EXPECTED_UNITY_DLL_PUBLISHERS: &[&str] = &[
    "miHoYo Co.,Ltd.",
    "Unity Technologies ApS",
    "Unity Technologies",
];

// WinVerifyTrust / CryptoAPI HRESULTs
pub const TRUST_E_NOSIGNATURE: i32 = 0x800B_0100u32 as i32;
pub const TRUST_E_PROVIDER_UNKNOWN: i32 = 0x800B_0001u32 as i32;
pub const TRUST_E_SUBJECT_FORM_UNKNOWN: i32 = 0x800B_0003u32 as i32;
pub const TRUST_E_SUBJECT_NOT_TRUSTED: i32 = 0x800B_0004u32 as i32;
pub const TRUST_E_FAIL: i32 = 0x800B_010Bu32 as i32;
pub const TRUST_E_EXPLICIT_DISTRUST: i32 = 0x800B_0111u32 as i32;
pub const TRUST_E_CERT_SIGNATURE: i32 = 0x8009_6004u32 as i32;
pub const TRUST_E_TIME_STAMP: i32 = 0x8009_6005u32 as i32;
pub const TRUST_E_BAD_DIGEST: i32 = 0x8009_6010u32 as i32;
pub const CRYPT_E_HASH_VALUE: i32 = 0x8009_1007u32 as i32;
pub const CRYPT_E_FILE_ERROR: i32 = 0x8009_2003u32 as i32;
pub const CRYPT_E_BAD_MSG: i32 = 0x8009_200Du32 as i32;
pub const CRYPT_E_NO_REVOCATION_CHECK: i32 = 0x8009_2012u32 as i32;
pub const CRYPT_E_REVOCATION_OFFLINE: i32 = 0x8009_2013u32 as i32;
pub const CRYPT_E_SECURITY_SETTINGS: i32 = 0x8009_2026u32 as i32;
pub const CERT_E_EXPIRED: i32 = 0x800B_0101u32 as i32;
pub const CERT_E_VALIDITYPERIODNESTING: i32 = 0x800B_0102u32 as i32;
pub const CERT_E_PURPOSE: i32 = 0x800B_0106u32 as i32;
pub const CERT_E_MALFORMED: i32 = 0x800B_0108u32 as i32;
pub const CERT_E_UNTRUSTEDROOT: i32 = 0x800B_0109u32 as i32;
pub const CERT_E_CHAINING: i32 = 0x800B_010Au32 as i32;
pub const CERT_E_REVOKED: i32 = 0x800B_010Cu32 as i32;
pub const CERT_E_UNTRUSTEDTESTROOT: i32 = 0x800B_010Du32 as i32;
pub const CERT_E_REVOCATION_FAILURE: i32 = 0x800B_010Eu32 as i32;
pub const CERT_E_CN_NO_MATCH: i32 = 0x800B_010Fu32 as i32;
pub const CERT_E_WRONG_USAGE: i32 = 0x800B_0110u32 as i32;

#[derive(Debug, Clone, Copy, PartialEq, Eq)]
#[repr(u32)]
pub enum AuthenticodeTrustStatus {
    ValidExpectedPublisher = 0,
    ValidOtherPublisher = 1,
    Unsigned = 2,
    InvalidDigest = 3,
    Revoked = 4,
    Expired = 5,
    UntrustedChain = 6,
    RevocationUnknown = 7,
    VerificationError = 8,
}

impl AuthenticodeTrustStatus {
    pub fn as_str(self) -> &'static str {
        match self {
            Self::ValidExpectedPublisher => "ValidExpectedPublisher",
            Self::ValidOtherPublisher => "ValidOtherPublisher",
            Self::Unsigned => "Unsigned",
            Self::InvalidDigest => "InvalidDigest",
            Self::Revoked => "Revoked",
            Self::Expired => "Expired",
            Self::UntrustedChain => "UntrustedChain",
            Self::RevocationUnknown => "RevocationUnknown",
            Self::VerificationError => "VerificationError",
        }
    }
}

#[derive(Debug, Clone, Default)]
pub struct TargetIdentityInfo {
    pub canonical_exe_path: String,
    pub product_version: String,
    pub file_version: String,
    pub product_name: String,
    pub company_name: String,
    pub legal_copyright: String,
    pub is_signed: bool,
    pub is_trust_verified: bool,
    pub is_publisher_verified: bool,
    pub signer_common_name: String,
    pub signer_subject: String,
    pub trust_status_code: i32,
    pub trust_win32_last_error: i32,
    pub trust_classification: Option<AuthenticodeTrustStatus>,
}

pub fn normalize_publisher_name(name: &str) -> String {
    let trimmed = name.trim();
    if trimmed.is_empty() {
        return String::new();
    }
    let mut out = String::with_capacity(trimmed.len());
    let mut prev_ws = false;
    for c in trimmed.chars() {
        if c.is_whitespace() {
            if !prev_ws {
                out.push(' ');
                prev_ws = true;
            }
        } else {
            out.push(c);
            prev_ws = false;
        }
    }
    out
}

pub fn is_expected_publisher(signer_cn: &str, expected: &[&str]) -> bool {
    let norm = normalize_publisher_name(signer_cn);
    if norm.is_empty() {
        return false;
    }
    expected.iter().any(|&e| {
        let exp = normalize_publisher_name(e);
        !exp.is_empty() && norm.eq_ignore_ascii_case(&exp)
    })
}

/// 4-level priority classification matching v1.0.4 `FpsUnlockerEngine.ClassifyTrustResult`.
/// Returns `(status, is_hard_reject)`.
pub fn classify_trust_result(
    trust_hr: i32,
    last_win32_error: i32,
    signer_cn: &str,
    expected_publishers: &[&str],
) -> (AuthenticodeTrustStatus, bool) {
    // Priority 1: Explicit digest HRESULT
    if trust_hr == TRUST_E_BAD_DIGEST || trust_hr == CRYPT_E_HASH_VALUE {
        return (AuthenticodeTrustStatus::InvalidDigest, true);
    }

    // Priority 2: TRUST_E_NOSIGNATURE -> inspect LastError ONLY for explicit digest errors
    if trust_hr == TRUST_E_NOSIGNATURE {
        if last_win32_error == TRUST_E_BAD_DIGEST || last_win32_error == CRYPT_E_HASH_VALUE {
            return (AuthenticodeTrustStatus::InvalidDigest, true);
        }
        return (AuthenticodeTrustStatus::Unsigned, false);
    }

    // Priority 3: HRESULT == 0 -> never let LastError override success
    if trust_hr == 0 {
        let norm_cn = normalize_publisher_name(signer_cn);
        if norm_cn.is_empty() {
            return (AuthenticodeTrustStatus::VerificationError, true);
        }
        if is_expected_publisher(&norm_cn, expected_publishers) {
            return (AuthenticodeTrustStatus::ValidExpectedPublisher, false);
        }
        return (AuthenticodeTrustStatus::ValidOtherPublisher, false);
    }

    // Priority 4: Strict HRESULT classification
    if trust_hr == CRYPT_E_BAD_MSG || trust_hr == CRYPT_E_FILE_ERROR {
        return (AuthenticodeTrustStatus::InvalidDigest, true);
    }
    if trust_hr == CERT_E_REVOKED {
        return (AuthenticodeTrustStatus::Revoked, true);
    }
    if trust_hr == CERT_E_EXPIRED
        || trust_hr == CERT_E_VALIDITYPERIODNESTING
        || trust_hr == TRUST_E_TIME_STAMP
    {
        return (AuthenticodeTrustStatus::Expired, true);
    }
    if matches!(
        trust_hr,
        CERT_E_UNTRUSTEDROOT
            | CERT_E_UNTRUSTEDTESTROOT
            | CERT_E_CHAINING
            | CERT_E_WRONG_USAGE
            | CERT_E_CN_NO_MATCH
            | CERT_E_PURPOSE
            | CERT_E_MALFORMED
            | TRUST_E_EXPLICIT_DISTRUST
            | TRUST_E_SUBJECT_NOT_TRUSTED
            | TRUST_E_CERT_SIGNATURE
            | CRYPT_E_SECURITY_SETTINGS
    ) {
        return (AuthenticodeTrustStatus::UntrustedChain, true);
    }
    if matches!(
        trust_hr,
        CERT_E_REVOCATION_FAILURE | CRYPT_E_REVOCATION_OFFLINE | CRYPT_E_NO_REVOCATION_CHECK
    ) {
        return (AuthenticodeTrustStatus::RevocationUnknown, false);
    }

    // Fail-closed on unknown HRESULT
    (AuthenticodeTrustStatus::VerificationError, true)
}

pub const fn is_user_confirmable_trust_status(status: AuthenticodeTrustStatus) -> bool {
    matches!(
        status,
        AuthenticodeTrustStatus::Unsigned
            | AuthenticodeTrustStatus::ValidOtherPublisher
            | AuthenticodeTrustStatus::RevocationUnknown
    )
}

pub fn format_hard_rejected_trust_error(
    display_name: &str,
    status: AuthenticodeTrustStatus,
    trust_hr: i32,
    last_win32_error: i32,
) -> String {
    let hr_u = trust_hr as u32;
    let err_u = last_win32_error as u32;
    match status {
        AuthenticodeTrustStatus::InvalidDigest => {
            if trust_hr == TRUST_E_NOSIGNATURE && last_win32_error != 0 {
                format!(
                    "{display_name} 数字签名摘要不匹配或文件已被篡改 (HR=0x{hr_u:08X}, LastError=0x{err_u:08X})，已拒绝启动。"
                )
            } else {
                format!(
                    "{display_name} 数字签名摘要不匹配或文件已被篡改 (0x{hr_u:08X})，已拒绝启动。"
                )
            }
        }
        AuthenticodeTrustStatus::Revoked => {
            format!("{display_name} 的签名证书已被确认吊销 (0x{hr_u:08X})，已拒绝启动。")
        }
        AuthenticodeTrustStatus::Expired => {
            format!("{display_name} 的签名证书或时间戳已过期 (0x{hr_u:08X})，已拒绝启动。")
        }
        AuthenticodeTrustStatus::UntrustedChain => {
            format!("{display_name} 的数字签名证书链不受系统信任 (0x{hr_u:08X})，已拒绝启动。")
        }
        _ => format!(
            "{display_name} 数字签名校验失败 (HR=0x{hr_u:08X}, LastError=0x{err_u:08X})，已拒绝启动。"
        ),
    }
}

pub fn format_confirmable_trust_prompt(
    display_name: &str,
    status: AuthenticodeTrustStatus,
    signer_cn: &str,
    expected_publishers: &[&str],
    trust_hr: i32,
) -> String {
    let expected_display = if expected_publishers.is_empty() {
        "miHoYo Co.,Ltd.".to_string()
    } else {
        expected_publishers.join(" / ")
    };
    let hr_u = trust_hr as u32;
    match status {
        AuthenticodeTrustStatus::Unsigned => {
            format!("{display_name} 未包含数字签名，无法自动验证文件来源。")
        }
        AuthenticodeTrustStatus::ValidOtherPublisher => {
            let norm = normalize_publisher_name(signer_cn);
            let shown = if norm.is_empty() {
                "未知发布者"
            } else {
                &norm
            };
            format!(
                "{display_name} 已签名，但发布者为“{shown}”而非预期发布者（{expected_display}）。"
            )
        }
        AuthenticodeTrustStatus::RevocationUnknown => {
            format!(
                "{display_name} 无法从本地缓存确认证书吊销状态 (0x{hr_u:08X}，离线环境可能缺少吊销缓存，不代表证书已被吊销)。"
            )
        }
        _ => format!("{display_name} 的数字签名状态无法自动确认 (0x{hr_u:08X})。"),
    }
}

pub fn permission_hint(code: i32) -> &'static str {
    match code {
        5 => {
            "访问被拒，可能受权限或系统保护限制。请停止并核对来源和权限，仅在确认可信且确有需要时手动选择以管理员身份运行。"
        }
        740 => {
            "操作需要提升权限。请停止并核对来源和权限，仅在确认可信且确有需要时手动选择以管理员身份运行。"
        }
        _ => "",
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn trust_classification_4_levels() {
        // Success with residual LastError must not be overridden
        assert_eq!(
            classify_trust_result(
                0,
                TRUST_E_BAD_DIGEST,
                "miHoYo  Co.,Ltd.",
                EXPECTED_EXE_PUBLISHERS
            ),
            (AuthenticodeTrustStatus::ValidExpectedPublisher, false)
        );
        // Empty signer CN on HR=0 fails closed
        assert_eq!(
            classify_trust_result(0, 0, "   ", EXPECTED_EXE_PUBLISHERS),
            (AuthenticodeTrustStatus::VerificationError, true)
        );
        // NOSIGNATURE + BAD_DIGEST -> hard reject InvalidDigest
        assert_eq!(
            classify_trust_result(
                TRUST_E_NOSIGNATURE,
                TRUST_E_BAD_DIGEST,
                "",
                EXPECTED_EXE_PUBLISHERS
            ),
            (AuthenticodeTrustStatus::InvalidDigest, true)
        );
        // NOSIGNATURE + unrelated LastError -> Unsigned confirmable
        assert_eq!(
            classify_trust_result(TRUST_E_NOSIGNATURE, 5, "", EXPECTED_EXE_PUBLISHERS),
            (AuthenticodeTrustStatus::Unsigned, false)
        );
        // Revocation offline -> RevocationUnknown confirmable, not Revoked
        assert_eq!(
            classify_trust_result(
                CRYPT_E_REVOCATION_OFFLINE,
                0,
                "miHoYo Co.,Ltd.",
                EXPECTED_EXE_PUBLISHERS
            ),
            (AuthenticodeTrustStatus::RevocationUnknown, false)
        );
        assert!(is_user_confirmable_trust_status(
            AuthenticodeTrustStatus::RevocationUnknown
        ));
        assert!(!is_user_confirmable_trust_status(
            AuthenticodeTrustStatus::Revoked
        ));
    }
}
