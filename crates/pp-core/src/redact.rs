use alloc::format;
use alloc::string::{String, ToString};
use alloc::vec::Vec;

pub fn replace_ascii_ignore_case(input: &str, pattern: &str, replacement: &str) -> String {
    if input.is_empty() || pattern.is_empty() {
        return input.to_string();
    }
    let trimmed = pattern.trim_end_matches(['\\', '/']);
    if trimmed.is_empty() {
        return input.to_string();
    }
    if input.is_ascii() && trimmed.is_ascii() {
        let input_lower = input.to_ascii_lowercase();
        let pat_lower = trimmed.to_ascii_lowercase();
        let mut out = String::with_capacity(input.len());
        let mut pos = 0usize;
        while let Some(rel) = input_lower[pos..].find(&pat_lower) {
            let idx = pos + rel;
            out.push_str(&input[pos..idx]);
            out.push_str(replacement);
            pos = idx + trimmed.len();
        }
        out.push_str(&input[pos..]);
        return out;
    }
    replace_case_insensitive_chars(input, trimmed, replacement)
}

fn replace_case_insensitive_chars(input: &str, pat: &str, replacement: &str) -> String {
    let in_chars: Vec<char> = input.chars().collect();
    let pat_chars: Vec<char> = pat.chars().map(|c| c.to_ascii_lowercase()).collect();
    if pat_chars.is_empty() || in_chars.len() < pat_chars.len() {
        return input.to_string();
    }
    let mut out = String::with_capacity(input.len());
    let mut i = 0;
    while i < in_chars.len() {
        if i + pat_chars.len() <= in_chars.len()
            && in_chars[i..i + pat_chars.len()]
                .iter()
                .zip(pat_chars.iter())
                .all(|(a, b)| a.to_ascii_lowercase() == *b)
        {
            out.push_str(replacement);
            i += pat_chars.len();
        } else {
            out.push(in_chars[i]);
            i += 1;
        }
    }
    out
}

pub fn redact_sensitive_paths_with_profile(text: &str, user_profiles: &[&str]) -> String {
    if text.is_empty() {
        return String::new();
    }
    let mut result = text.to_string();
    for profile in user_profiles {
        if !profile.is_empty() {
            result = replace_ascii_ignore_case(&result, profile, "%USERPROFILE%");
        }
    }
    result = redact_windows_users_segment(&result);
    redact_local_drive_directories(&result)
}

pub fn redact_user_path_with_env(
    text: &str,
    local_app_data: &str,
    app_data: &str,
    user_profile: &str,
) -> String {
    if text.is_empty() {
        return String::new();
    }
    let mut result: String = text
        .chars()
        .map(|c| {
            if matches!(c, '\r' | '\n' | '\0') {
                ' '
            } else {
                c
            }
        })
        .collect();
    if !local_app_data.is_empty() {
        result = replace_ascii_ignore_case(&result, local_app_data, "%LOCALAPPDATA%");
    }
    if !app_data.is_empty() {
        result = replace_ascii_ignore_case(&result, app_data, "%APPDATA%");
    }
    if !user_profile.is_empty() {
        result = replace_ascii_ignore_case(&result, user_profile, "%USERPROFILE%");
    }
    let redacted = redact_sensitive_paths_with_profile(&result, &[user_profile]);
    redacted.trim().to_string()
}

fn redact_windows_users_segment(input: &str) -> String {
    let chars: Vec<char> = input.chars().collect();
    let marker: [char; 8] = [':', '\\', 'u', 's', 'e', 'r', 's', '\\'];
    let mut out = String::with_capacity(input.len());
    let mut i = 0;
    while i < chars.len() {
        if i + 1 + marker.len() <= chars.len()
            && chars[i].is_ascii_alphabetic()
            && chars[i + 1..i + 1 + marker.len()]
                .iter()
                .zip(marker.iter())
                .all(|(a, b)| a.to_ascii_lowercase() == *b)
        {
            let name_start = i + 1 + marker.len();
            let mut name_end = name_start;
            while name_end < chars.len()
                && !matches!(chars[name_end], '\\' | '/' | ' ' | '"' | '\'' | ';' | ',')
            {
                name_end += 1;
            }
            if name_end > name_start {
                out.push_str("%USERPROFILE%");
                i = name_end;
                continue;
            }
        }
        out.push(chars[i]);
        i += 1;
    }
    out
}

fn is_guid_36(chars: &[char]) -> bool {
    if chars.len() != 36 {
        return false;
    }
    for (idx, &c) in chars.iter().enumerate() {
        if matches!(idx, 8 | 13 | 18 | 23) {
            if c != '-' {
                return false;
            }
        } else if !c.is_ascii_hexdigit() {
            return false;
        }
    }
    true
}

fn redact_local_drive_directories(input: &str) -> String {
    let chars: Vec<char> = input.chars().collect();
    if chars.len() < 4 {
        return input.to_string();
    }
    let vol_prefix: Vec<char> = r"\\?\volume{".chars().collect();
    let mut out = String::with_capacity(input.len());
    let mut i = 0usize;
    while i < chars.len() {
        let is_drive_root = i + 2 < chars.len()
            && chars[i].is_ascii_alphabetic()
            && chars[i + 1] == ':'
            && (chars[i + 2] == '\\' || chars[i + 2] == '/')
            && (i == 0 || !chars[i - 1].is_alphanumeric());

        let mut root_sep: Option<usize> = if is_drive_root { Some(i + 2) } else { None };
        if root_sep.is_none()
            && i + vol_prefix.len() + 38 <= chars.len()
            && chars[i..i + vol_prefix.len()]
                .iter()
                .zip(vol_prefix.iter())
                .all(|(a, b)| a.to_ascii_lowercase() == *b)
        {
            let guid_start = i + vol_prefix.len();
            if is_guid_36(&chars[guid_start..guid_start + 36])
                && chars[guid_start + 36] == '}'
                && chars[guid_start + 37] == '\\'
            {
                root_sep = Some(guid_start + 37);
            }
        }

        let Some(root_separator) = root_sep else {
            out.push(chars[i]);
            i += 1;
            continue;
        };

        let mut end = root_separator + 1;
        let mut last_sep = root_separator;
        while end < chars.len() {
            let c = chars[end];
            if matches!(
                c,
                '"' | '\''
                    | ';'
                    | ','
                    | '\r'
                    | '\n'
                    | ')'
                    | ']'
                    | '\u{201C}'
                    | '\u{201D}'
                    | '\u{2018}'
                    | '\u{2019}'
                    | '\u{FF08}'
                    | '\u{FF09}'
                    | '\u{FF0C}'
                    | '\u{FF1B}'
                    | '\u{3002}'
                    | '\u{3011}'
            ) {
                break;
            }
            if (c == 'W' || c == 'w')
                && end + 6 < chars.len()
                && chars[end + 6].is_ascii_digit()
                && (chars[end - 1].is_whitespace() || chars[end - 1] == '(')
                && chars[end..end + 6]
                    .iter()
                    .zip("win32=".chars())
                    .all(|(a, b)| a.to_ascii_lowercase() == b)
            {
                break;
            }
            if end > i + 3
                && c.is_ascii_alphabetic()
                && end + 2 < chars.len()
                && chars[end + 1] == ':'
                && (chars[end + 2] == '\\' || chars[end + 2] == '/')
                && !chars[end - 1].is_alphanumeric()
            {
                break;
            }
            if c == '\\' || c == '/' {
                last_sep = end;
            }
            end += 1;
        }

        let mut trimmed_end = end;
        while trimmed_end > i && chars[trimmed_end - 1].is_whitespace() {
            trimmed_end -= 1;
        }
        if last_sep > root_separator && last_sep + 1 < trimmed_end {
            out.push_str("<local-path>\\");
            for &c in &chars[last_sep + 1..trimmed_end] {
                out.push(c);
            }
        } else {
            out.push_str("<local-path>");
        }
        let trailing_spaces = end - trimmed_end;
        for _ in 0..trailing_spaces {
            out.push(' ');
        }
        i = end;
    }
    out
}

pub fn sanitize_log_single_line(value: &str) -> String {
    if value.is_empty() {
        return String::new();
    }
    let out: String = value
        .chars()
        .map(|c| {
            if matches!(c, '\r' | '\n' | '\0') {
                ' '
            } else {
                c
            }
        })
        .collect();
    out.trim().to_string()
}

// === Strict Allowlist Log Reader Sanitizer (mirrors v1.0.4 LogReader.cs) ===

const SAFE_CATEGORIES: &[&str] = &[
    "App",
    "PE",
    "Module",
    "Process",
    "Monitor",
    "Config",
    "Identity",
    "Worker",
    "Display",
    "Priority",
    "Visibility",
    "Thread",
    "Discovery",
    "UI",
    "Window",
    "Startup",
    "HUD",
    "SessionDraft",
    "Agent",
    "Lifetime",
    "MultiInstance",
    "Session",
    "Test",
    "General",
];

const SAFE_PHRASES: &[&str] = &[
    "Application started.",
    "Confirmed process exit",
    "Monitoring stopped",
    "Monitoring failed",
    "Confirmed tracked process exit after MonitoringError",
];

const SAFE_LITERALS: &[&str] = &[
    "stage=Admission",
    "stage=Startup/EXE",
    "stage=Startup/DLL",
    "stage=Cleanup",
    "error=未知",
    "class=Transient",
    "class=IdentityFailed",
    "class=Found",
    "class=Incomplete",
    "class=Exited",
    "class=Cancelled",
    "class=Timeout",
    "class=Unknown",
    "process=Unknown",
    "process=Unverified",
    "result=Revalidate",
    "result=Summary",
    "source=Own",
    "source=Observed",
    "source=Unknown",
    "visibility=Visible",
    "visibility=NotVisible",
    "visibility=Unknown",
    "retryAllowed=Yes",
    "retryAllowed=No",
    "display=Pending",
    "display=Clear",
    "restore=Verified",
    "restore=Failed",
    "restore=None",
    "api=Startup/EXE",
    "api=Startup/DLL",
    "api=VirtualQueryEx/Header",
    "api=VirtualQueryEx/Code",
    "api=ReadProcessMemory/Header",
    "api=ReadProcessMemory/Code",
    "api=ReadProcessMemory/Data",
    "api=Runtime/Images",
    "api=Startup/Images",
    "api=WaitForMultipleObjects",
    "api=PID/CreationTime",
    "api=Attach/Images",
    "api=WaitForUnityModule",
    "api=CreateToolhelp32Snapshot/Processes",
    "api=Process32FirstW",
    "api=ProcessIdToSessionId",
    "api=Process32NextW",
    "api=NtQueryObject",
    "api=OpenProcess/QueryLimited",
    "api=OpenProcess/VmRead",
    "api=OpenProcess/VmWrite",
    "api=Agent/Apply",
    "api=Agent/Heartbeat",
    "api=Agent/StopRestore",
    "stage=Probe",
    "stage=Agent",
    "result=Probe",
    "result=Timeout",
    "result=Active",
    "result=Restored",
    "result=Retry",
    "result=Fallback",
    "event=Baseline",
    "event=Denied",
    "event=OldHandle",
    "event=NewHandle",
    "event=Env",
    "event=Verdict",
    "verdict=EnumerationOnly",
    "verdict=ExternalBlocked",
    "verdict=Partial",
    "verdict=Inconclusive",
    "edition=Standard",
    "edition=Lite",
    "admin=Yes",
    "admin=No",
    "hud=On",
    "hud=Off",
    "multi=On",
    "multi=Off",
    "api=Target/Range",
    "api=Target/Value",
    "api=Target/Readback",
    "api=Target/Limit",
    "api=QueryFullProcessImageNameW",
    "api=GetMappedFileNameW",
    "api=VirtualQueryEx",
    "api=GetProcessId",
    "api=OpenProcess",
    "api=Clone/DLL",
    "api=Clone/EXE",
    "api=Code/Full",
    "api=Code/Window",
    "api=EnumProcessModulesEx/Main",
    "api=EnumProcessModulesEx/MainSize",
    "api=FinalName/DLL",
    "api=FinalName/EXE",
    "api=FinalVol/DLL",
    "api=GetMappedFileNameW/Path",
    "api=GetModuleInformation/Image",
    "api=Image/BaseChanged",
    "api=PE/Headers",
    "api=PE/ImageBase",
    "api=QueryFullProcessImageNameW/Path",
    "api=ReadProcessMemory/Instruction",
    "api=ReadProcessMemory/Short",
    "api=Target/Instruction",
    "api=VirtualQueryEx/Data",
    "api=VirtualQueryEx/Instruction",
    "stage=Runtime",
    "stage=Startup",
    "stage=BeforeWrite",
    "stage=Visibility",
    "stage=Discovery",
    "api=EnumProcessModulesEx",
    "api=EnumProcessModulesEx/resize",
    "api=GetModuleBaseNameW",
    "api=GetModuleInformation",
    "api=WaitForSingleObject",
    "api=ReadProcessMemory",
    "api=ReadProcessMemory/Readback",
    "api=WriteProcessMemory",
    "api=GetProcessTimes",
    "class=AccessDenied",
    "class=EnumerationFailed",
    "class=Absent",
    "class=Empty",
    "class=Duplicate",
    "class=NameFailed",
    "class=InfoFailed",
    "class=CheckFailed",
    "process=Running",
    "process=Exited",
    "process=CheckFailed",
    "result=Stop",
    "result=Paused",
    "result=Rejected",
    "result=Retry",
    "result=Continue",
    "mode=Launch",
    "mode=Attach",
    "mode=AutoAttach",
    "UserStopped",
    "ConfirmedGameExit",
    "MonitoringError",
    "Loaded",
    "DiskSizeMismatch",
    "ReloadedMismatch",
    "Unverified",
];

pub fn is_safe_log_category(cat: &str) -> bool {
    SAFE_CATEGORIES.contains(&cat)
}

fn unsigned_digits(s: &str, max_len: usize) -> bool {
    !s.is_empty() && s.len() <= max_len && s.bytes().all(|b| b.is_ascii_digit())
}

fn signed_digits(s: &str) -> bool {
    let s = s.strip_prefix('-').unwrap_or(s);
    !s.is_empty() && s.len() <= 10 && s.bytes().all(|b| b.is_ascii_digit())
}

fn hex_digits(s: &str, min_len: usize, max_len: usize) -> bool {
    s.len() >= min_len && s.len() <= max_len && s.bytes().all(|b| b.is_ascii_hexdigit())
}

fn is_unity_ver(s: &str) -> bool {
    if s.is_empty() || s.len() > 24 {
        return false;
    }
    if s == "unknown" {
        return true;
    }
    // \d{1,4}\.\d{1,4}\.\d{1,4}(?:\.\d{1,7}|[abfp]\d{1,3}(?:c\d{1,2})?)?
    let mut parts = s.splitn(3, '.');
    let (Some(a), Some(b), Some(rest)) = (parts.next(), parts.next(), parts.next()) else {
        return false;
    };
    if !unsigned_digits(a, 4) || !unsigned_digits(b, 4) {
        return false;
    }
    let digits_end = rest
        .bytes()
        .position(|c| !c.is_ascii_digit())
        .unwrap_or(rest.len());
    if digits_end == 0 || digits_end > 4 {
        return false;
    }
    let tail = &rest[digits_end..];
    if tail.is_empty() {
        return true;
    }
    if let Some(d4) = tail.strip_prefix('.') {
        return unsigned_digits(d4, 7);
    }
    let tb = tail.as_bytes();
    if !matches!(tb[0], b'a' | b'b' | b'f' | b'p') {
        return false;
    }
    let after_kind = &tail[1..];
    if let Some(c_pos) = after_kind.find('c') {
        unsigned_digits(&after_kind[..c_pos], 3) && unsigned_digits(&after_kind[c_pos + 1..], 2)
    } else {
        unsigned_digits(after_kind, 3)
    }
}

fn known_log_field(token: &str) -> bool {
    if token.is_empty() {
        return false;
    }
    let s = if token.len() > 1 && token.ends_with(';') {
        &token[..token.len() - 1]
    } else {
        token
    };
    if SAFE_LITERALS.contains(&token) || (s.len() != token.len() && SAFE_LITERALS.contains(&s)) {
        return true;
    }
    if let Some(v) = s.strip_prefix("error=") {
        return signed_digits(v);
    }
    if let Some(v) = s.strip_prefix("retries=") {
        return unsigned_digits(v, 3);
    }
    if let Some((name, v)) = s.split_once('=') {
        match name {
            "session" | "queries" | "polls" | "queryUs" | "ageMs" | "lastOkMs" | "firstFailMs"
            | "gapMs" | "verifiedMs" | "probeMs" | "probeUs" => {
                return (v == "Unknown"
                    && matches!(
                        name,
                        "ageMs" | "lastOkMs" | "firstFailMs" | "gapMs" | "verifiedMs"
                    ))
                    || unsigned_digits(v, 12);
            }
            "cap" | "target" => {
                return v == "Unknown"
                    || (unsigned_digits(v, 4)
                        && v.parse::<u16>().is_ok_and(|x| (1..=1000).contains(&x)));
            }
            _ => {}
        }
    }
    if let Some(v) = s.strip_prefix("granted=0x") {
        return hex_digits(v, 1, 16);
    }
    if let Some(v) = s.strip_prefix("ms=") {
        return unsigned_digits(v, 10);
    }
    if let Some(v) = s.strip_prefix("PID=") {
        return unsigned_digits(v, 10);
    }
    if let Some(v) = s.strip_prefix("TargetFps=") {
        return v == "1000"
            || (!v.is_empty()
                && v.len() <= 3
                && (b'1'..=b'9').contains(&v.as_bytes()[0])
                && v.bytes().all(|b| b.is_ascii_digit()));
    }
    if s.is_ascii()
        && s.starts_with("(Win32=")
        && s.len() >= 20
        && s.ends_with(')')
        && &s[s.len() - 12..s.len() - 9] == "/0x"
    {
        return signed_digits(&s[7..s.len() - 12])
            && hex_digits(&s[s.len() - 9..s.len() - 1], 8, 8);
    }
    if let Some(v) = s.strip_prefix("UnityVersion=") {
        return is_unity_ver(v);
    }
    if let Some(v) = s.strip_prefix("Verified=") {
        return v == "true" || v == "false";
    }
    if let Some(v) = s.strip_prefix("PeValid=") {
        return v == "true" || v == "false";
    }
    if let Some(v) = s.strip_prefix("Success=") {
        return v == "true" || v == "false";
    }
    if let Some(v) = s.strip_prefix("Rva=0x") {
        return hex_digits(v, 1, 8);
    }
    if let Some(v) = s.strip_prefix("ModuleBase=0x") {
        return hex_digits(v, 1, 16);
    }
    if let Some(v) = s.strip_prefix("ModuleSize=0x") {
        return hex_digits(v, 1, 8);
    }
    if let Some(v) = s.strip_prefix("Status=") {
        return matches!(
            v,
            "Loaded" | "DiskSizeMismatch" | "ReloadedMismatch" | "unknown"
        );
    }
    if let Some(v) = s.strip_prefix("Event=") {
        return matches!(
            v,
            "Exited" | "Stopped" | "Launched" | "Attached" | "LaunchFailed" | "Unknown"
        );
    }
    if let Some(v) = s.strip_prefix("Action=") {
        return matches!(v, "Load" | "Save" | "Cleanup" | "Config");
    }
    if s.starts_with('-') {
        signed_digits(s)
    } else {
        unsigned_digits(s, 6)
    }
}

fn try_match_lifecycle_phrase(text: &str) -> bool {
    if !text.starts_with("Event=") {
        return false;
    }
    let Some(first_semi) = text.find("; ") else {
        return false;
    };
    let rest = &text[first_semi + 2..];
    let Some(rel_second) = rest.find("; ") else {
        return false;
    };
    let ev_tok = &text[..first_semi];
    let pid_tok = &rest[..rel_second];
    let tail = &rest[rel_second + 2..];
    known_log_field(ev_tok)
        && pid_tok.starts_with("PID=")
        && known_log_field(pid_tok)
        && SAFE_PHRASES.contains(&tail)
}

pub fn clean_log_body(input: &str) -> String {
    if input.is_empty() {
        return "[已隐藏]".to_string();
    }
    let text: String = input
        .chars()
        .map(|c| if c == '\0' || c == '\t' { ' ' } else { c })
        .collect();
    if SAFE_PHRASES.contains(&text.as_str()) || try_match_lifecycle_phrase(&text) {
        return text;
    }
    let mut start = 0usize;
    let mut kept_any = false;
    for token in text.split(' ') {
        let end = start + token.len();
        if token.is_empty() {
            start = end + 1;
            continue;
        }
        if !known_log_field(token) {
            return if kept_any {
                format!("{}[已隐藏]", &text[..start])
            } else {
                "[已隐藏]".to_string()
            };
        }
        kept_any = true;
        start = end + 1;
    }
    if kept_any {
        text
    } else {
        "[已隐藏]".to_string()
    }
}

#[derive(Debug, Clone, PartialEq, Eq)]
pub struct ParsedLogHeader<'a> {
    pub date: &'a str,
    pub version: &'a str,
    pub level: &'a str,
    pub category: &'a str,
    pub body: &'a str,
}

/// Parses `[YYYY-MM-DDTHH:MM:SS.fffZ] [v1.1.0] [INFO] [Cat] body` without regex crate.
pub fn parse_log_header(raw: &str) -> Option<ParsedLogHeader<'_>> {
    let s = raw.strip_prefix('[')?;
    let i1 = s.find("] [")?;
    let date = &s[..i1];
    if !is_utc_timestamp(date) {
        return None;
    }
    let s = &s[i1 + 3..];
    let i2 = s.find("] [")?;
    let version = &s[..i2];
    if !is_version_tag(version) {
        return None;
    }
    let s = &s[i2 + 3..];
    let i3 = s.find("] [")?;
    let level = &s[..i3];
    if !matches!(level, "INFO" | "WARN" | "ERROR") {
        return None;
    }
    let s = &s[i3 + 3..];
    let i4 = s.find("] ")?;
    let category = &s[..i4];
    if category.is_empty() || category.contains(']') {
        return None;
    }
    let body = &s[i4 + 2..];
    Some(ParsedLogHeader {
        date,
        version,
        level,
        category,
        body,
    })
}

fn is_utc_timestamp(s: &str) -> bool {
    let b = s.as_bytes();
    if b.len() < 12 || b[b.len() - 1] != b'Z' {
        return false;
    }
    b[0..4].iter().all(|c| c.is_ascii_digit())
        && b[4] == b'-'
        && b[5..7].iter().all(|c| c.is_ascii_digit())
        && b[7] == b'-'
        && b[8..10].iter().all(|c| c.is_ascii_digit())
        && b[10] == b'T'
        && b[11..b.len() - 1]
            .iter()
            .all(|c| c.is_ascii_digit() || *c == b':' || *c == b'.')
}

fn is_version_tag(s: &str) -> bool {
    let Some(rest) = s.strip_prefix('v') else {
        return false;
    };
    let (main, suffix) = if let Some(m) = rest.strip_suffix("-dev") {
        (m, "")
    } else if let Some(idx) = rest.find(" v") {
        (&rest[..idx], &rest[idx + 2..])
    } else {
        (rest, "")
    };
    if main.is_empty() || !main.bytes().all(|c| c.is_ascii_digit() || c == b'.') {
        return false;
    }
    if !suffix.is_empty() {
        let sb = suffix.as_bytes();
        if !((b'1'..=b'9').contains(&sb[0]) && sb.iter().all(|c| c.is_ascii_digit())) {
            return false;
        }
    }
    true
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn redact_paths_and_volumes() {
        let s = r"Failed opening C:\Users\Alice\AppData\Local\PetitPlanetFpsUnlocker\config.ini and X:\Example\PP\PetitPlanet.exe (Win32=5/0x00000005)";
        let r = redact_sensitive_paths_with_profile(s, &[r"C:\Users\Alice"]);
        assert!(!r.contains("Alice"));
        assert!(!r.contains(r"X:\Example"));
        assert!(r.contains("%USERPROFILE%"));
        assert!(r.contains(r"<local-path>\PetitPlanet.exe"));
        assert!(r.contains("(Win32=5/0x00000005)"));

        // Non-ASCII case-folding characters (e.g. Turkish İ) must never panic on UTF-8 boundaries.
        let unicode_s = "İpath C:\\Users\\İuser\\file.txt";
        let r_uni = replace_ascii_ignore_case(unicode_s, "C:\\Users\\İuser", "%USERPROFILE%");
        assert!(r_uni.contains("%USERPROFILE%"));
    }

    #[test]
    fn clean_log_body_allowlist() {
        assert_eq!(
            clean_log_body("Application started."),
            "Application started."
        );
        assert_eq!(
            clean_log_body("Event=Exited; PID=1234; Confirmed process exit"),
            "Event=Exited; PID=1234; Confirmed process exit"
        );
        assert_eq!(
            clean_log_body("UnityVersion=2022.3.43f1; Verified=true; PeValid=true; Rva=0x1A2B"),
            "UnityVersion=2022.3.43f1; Verified=true; PeValid=true; Rva=0x1A2B"
        );
        assert_eq!(
            clean_log_body("PID=1234 secret_token=abc"),
            "PID=1234 [已隐藏]"
        );
        // Multi-byte UTF-8 inside a `(Win32=...)`-prefixed token must never panic on char boundary.
        assert_eq!(clean_log_body("(Win32=中文测试中文测试)"), "[已隐藏]");
        assert_eq!(
            clean_log_body("PID=42 (Win32=5/0x00000005)"),
            "PID=42 (Win32=5/0x00000005)"
        );
    }

    #[test]
    fn parse_log_header_valid() {
        let line = "[2026-12-25T03:00:00.123Z] [v1.1.0] [INFO] [App] Application started.";
        let h = parse_log_header(line).unwrap();
        assert_eq!(h.date, "2026-12-25T03:00:00.123Z");
        assert_eq!(h.version, "v1.1.0");
        assert_eq!(h.level, "INFO");
        assert_eq!(h.category, "App");
        assert_eq!(h.body, "Application started.");
    }
}
