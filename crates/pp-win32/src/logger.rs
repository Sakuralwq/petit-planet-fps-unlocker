use std::fs::{self, OpenOptions};
use std::io::{Read, Write};
use std::os::windows::fs::OpenOptionsExt;
use std::path::{Path, PathBuf};
use std::sync::{Mutex, OnceLock};

use pp_core::PRODUCT_VERSION;
use pp_core::redact::{
    clean_log_body, is_safe_log_category, parse_log_header, sanitize_log_single_line,
};
use windows_sys::Win32::Storage::FileSystem::{
    FILE_SHARE_DELETE, FILE_SHARE_READ, FILE_SHARE_WRITE,
};

use crate::lifetime;
use crate::util::{normalize_full_path, redact_sensitive_paths, utc_timestamp_iso8601};

pub const MAX_LOG_FILE_BYTES: u64 = 256 * 1024;
const READER_LIMIT: usize = 512 * 1024;

struct LoggerState {
    path_override: Option<PathBuf>,
}

fn log_mutex() -> &'static Mutex<LoggerState> {
    static LOG_LOCK: OnceLock<Mutex<LoggerState>> = OnceLock::new();
    LOG_LOCK.get_or_init(|| {
        Mutex::new(LoggerState {
            path_override: None,
        })
    })
}

pub fn default_log_file_path() -> PathBuf {
    if let Some(root) = lifetime::test_root() {
        return root.join("diagnostics.log");
    }
    if let Ok(local) = std::env::var("LOCALAPPDATA")
        && !local.trim().is_empty()
    {
        return PathBuf::from(local)
            .join(lifetime::APP_FOLDER_NAME)
            .join("diagnostics.log");
    }
    lifetime::exe_dir().join("diagnostics.log")
}

pub fn get_log_file_path() -> PathBuf {
    let guard = log_mutex().lock().unwrap_or_else(|e| e.into_inner());
    guard
        .path_override
        .clone()
        .unwrap_or_else(default_log_file_path)
}

pub fn set_log_file_path_for_testing(path: Option<PathBuf>) {
    let mut guard = log_mutex().lock().unwrap_or_else(|e| e.into_inner());
    guard.path_override = path;
}

pub fn snapshot_logs<T, F>(f: F) -> T
where
    F: FnOnce() -> T,
{
    let _guard = log_mutex().lock().unwrap_or_else(|e| e.into_inner());
    f()
}

pub fn log_info(category: &str, message: &str) {
    write_entry("INFO", category, message, 0);
}

pub fn log_warning(category: &str, message: &str) {
    write_entry("WARN", category, message, 0);
}

pub fn log_error(category: &str, message: &str, win32_error: i32) {
    write_entry("ERROR", category, message, win32_error);
}

pub fn log_unity_inspection(
    unity_version: &str,
    is_verified: bool,
    pe_valid: bool,
    resolved_rva: u32,
    error: Option<&str>,
) {
    let ver = if unity_version.trim().is_empty() {
        "unknown"
    } else {
        unity_version
    };
    let mut msg = format!(
        "UnityVersion={}; Verified={}; PeValid={}; Rva=0x{:X}",
        ver, is_verified, pe_valid, resolved_rva
    );
    if let Some(err) = error
        && !err.trim().is_empty()
    {
        msg.push_str("; Detail=");
        msg.push_str(err);
    }
    write_entry(if pe_valid { "INFO" } else { "WARN" }, "PE", &msg, 0);
}

pub fn log_runtime_module(base_address: u64, image_size: u32, status: &str) {
    let st = if status.trim().is_empty() {
        "unknown"
    } else {
        status
    };
    let msg = format!("ModuleBase=0x{base_address:X}; ModuleSize=0x{image_size:X}; Status={st}");
    write_entry("INFO", "Module", &msg, 0);
}

pub fn log_process_lifecycle(event_name: &str, pid: u32, details: &str, win32_error: i32) {
    let ev = if event_name.trim().is_empty() {
        "Unknown"
    } else {
        event_name
    };
    let mut msg = format!("Event={ev}; PID={pid}");
    if !details.trim().is_empty() {
        msg.push_str("; ");
        msg.push_str(details);
    }
    write_entry(
        if win32_error != 0 { "ERROR" } else { "INFO" },
        "Process",
        &msg,
        win32_error,
    );
}

pub fn log_monitoring_failure(reason: &str, win32_error: i32) {
    let msg = if reason.trim().is_empty() {
        "Monitoring failed"
    } else {
        reason
    };
    write_entry("ERROR", "Monitor", msg, win32_error);
}

pub fn log_config_event(action: &str, success: bool, details: &str) {
    let act = if action.trim().is_empty() {
        "Config"
    } else {
        action
    };
    let mut msg = format!("Action={act}; Success={success}");
    if !details.trim().is_empty() {
        msg.push_str("; ");
        msg.push_str(details);
    }
    write_entry(if success { "INFO" } else { "WARN" }, "Config", &msg, 0);
}

fn private_field(message: &str) -> String {
    let lower = message.to_ascii_lowercase();
    if lower.contains("launchargs")
        || lower.contains("commandline")
        || message.contains("启动参数=")
    {
        return "[redacted]".into();
    }
    if message.contains('\\')
        || message.contains("//")
        || message.contains(":/")
        || lower.contains("/users/")
    {
        return "%USERPROFILE% [path field hidden]".into();
    }
    sanitize_log_single_line(message)
}
#[test]
fn hide_ambiguous_fields() {
    for s in [
        concat!("C:", r"\Users\Alice Bob,中文\X"),
        r"\\Host\Share\User",
        concat!("C:", "/Users/AliceBeta/x"),
        "launchArgs=secret",
    ] {
        assert!(!private_field(s).contains(s));
        assert!(!private_field(s).contains("Alice"));
    }
}
#[test]
fn v2_private_fields_bounded_cases() {
    for user in ["Alice", "Alice B", "AliceBeta", "中 文", "A,B"] {
        for slash in ["/", "\\"] {
            for prefix in ["", "path=", "x\n", "启动参数="] {
                for tail in ["", " report.log", " 共享", ",quoted"] {
                    let msg = format!("{prefix}Q:{slash}Users{slash}{user}{slash}data{tail}");
                    let safe = private_field(&msg);
                    assert!(!safe.contains(user) && !safe.contains("data"), "{msg}");
                }
            }
        }
    }
}
pub fn write_entry(level: &str, category: &str, message: &str, win32_error: i32) {
    let safe_cat = sanitize_log_single_line(if category.trim().is_empty() {
        "General"
    } else {
        category
    });
    let safe_msg = if category == "Module" && message.starts_with("ms=") {
        clean_log_body(message)
    } else {
        private_field(message)
    };
    let safe_cat = private_field(&safe_cat);
    let level = private_field(level);
    let ts = utc_timestamp_iso8601();
    let line = if win32_error != 0 {
        format!(
            "[{ts}] [v{PRODUCT_VERSION}] [{level}] [{safe_cat}] {safe_msg} (Win32={win32_error}/0x{:08X})\n",
            win32_error as u32
        )
    } else {
        format!("[{ts}] [v{PRODUCT_VERSION}] [{level}] [{safe_cat}] {safe_msg}\n")
    };
    let bytes = line.as_bytes();

    let guard = log_mutex().lock().unwrap_or_else(|e| e.into_inner());
    let log_path = guard
        .path_override
        .clone()
        .unwrap_or_else(default_log_file_path);

    rotate_if_needed(&log_path, bytes.len() as u64);

    let open_log = || {
        OpenOptions::new()
            .create(true)
            .append(true)
            .share_mode(FILE_SHARE_READ)
            .open(&log_path)
    };
    let file = match open_log() {
        Ok(f) => Ok(f),
        Err(e) if e.kind() == std::io::ErrorKind::NotFound => {
            if let Some(dir) = log_path.parent()
                && !dir.as_os_str().is_empty()
            {
                let _ = fs::create_dir_all(dir);
            }
            open_log()
        }
        Err(e) => Err(e),
    };
    if let Ok(mut file) = file {
        let _ = file.write_all(bytes);
    }
}

fn rotate_if_needed(log_path: &Path, incoming_len: u64) {
    let Ok(meta) = fs::metadata(log_path) else {
        return;
    };
    let current_len = meta.len();
    if current_len < MAX_LOG_FILE_BYTES
        && current_len.saturating_add(incoming_len) <= MAX_LOG_FILE_BYTES
    {
        return;
    }
    let backup = PathBuf::from(format!("{}.1", log_path.display()));
    let _ = fs::remove_file(&backup);
    let _ = fs::rename(log_path, &backup);
}

/// Emit only sanitized fields into the existing tab-separated ABI. Keep one
/// file snapshot at a time, with no intermediate collection of owned strings.
pub fn load_redacted_log_rows(log_path: &Path, source_mode: u32) -> String {
    let mut out = String::new();
    let rotated = PathBuf::from(format!("{}.1", log_path.display()));
    let candidates = [(rotated.as_path(), true), (log_path, false)];

    for (file_path, is_old) in candidates {
        if source_mode == if is_old { 1 } else { 2 } {
            continue;
        }
        let label = if is_old { "轮转" } else { "当前" };
        let push_notice = |out: &mut String, note: &str| {
            out.push_str("N\t");
            out.push_str(label);
            out.push('\t');
            out.push_str(note);
            out.push('\n');
        };

        let snap_result = snapshot_logs(|| -> Result<(Vec<u8>, bool), std::io::Error> {
            let mut file = OpenOptions::new()
                .read(true)
                .share_mode(FILE_SHARE_READ | FILE_SHARE_WRITE | FILE_SHARE_DELETE)
                .open(file_path)?;
            let file_len = file.metadata()?.len();
            let to_read = (file_len.min(READER_LIMIT as u64)) as usize;
            let mut buf = vec![0u8; to_read];
            let mut total = 0;
            while total < to_read {
                let n = file.read(&mut buf[total..])?;
                if n == 0 {
                    break;
                }
                total += n;
            }
            buf.truncate(total);
            let truncated = file_len > to_read as u64 || total < to_read;
            Ok((buf, truncated))
        });

        let (bytes, truncated) = match snap_result {
            Ok(v) => v,
            Err(e) if e.kind() == std::io::ErrorKind::NotFound => continue,
            Err(_) => {
                push_notice(&mut out, "无法读取，请检查占用或访问权限");
                continue;
            }
        };

        let lossy = String::from_utf8_lossy(&bytes);
        let trimmed = lossy.strip_prefix('\u{FEFF}').unwrap_or(&lossy);
        let mut number = 0usize;
        for raw in trimmed.lines() {
            number += 1;
            if number > 4096 {
                push_notice(&mut out, "条目过多，已截断");
                break;
            }
            if raw.chars().count() > 4096 {
                push_notice(&mut out, "超长行已隐藏");
                continue;
            }
            if raw.contains('\u{FFFD}') {
                push_notice(&mut out, "编码异常，已隐藏");
                continue;
            }
            let Some(h) = parse_log_header(raw) else {
                push_notice(&mut out, "格式异常，已隐藏");
                continue;
            };
            let safe_cat = if is_safe_log_category(h.category) {
                h.category
            } else {
                "[已隐藏]"
            };
            let safe_body = clean_log_body(h.body);
            out.push('R');
            for field in [label, h.date, h.version, h.level, safe_cat, &safe_body] {
                out.push('\t');
                out.push_str(field);
            }
            out.push('\n');
        }
        if truncated {
            push_notice(&mut out, "文件过大或已变化，请刷新");
        }
    }

    out
}

pub fn export_log_safe(dest: &Path, log_path: &Path, text: &str) -> Result<(), String> {
    let dest_full = normalize_full_path(dest);
    let log_full = normalize_full_path(log_path);
    let rot_path = PathBuf::from(format!("{}.1", log_path.display()));
    let rot_full = normalize_full_path(&rot_path);

    let eq_ci = |a: &Path, b: &Path| {
        a.to_string_lossy()
            .eq_ignore_ascii_case(&b.to_string_lossy())
    };
    if eq_ci(&dest_full, &log_full) || eq_ci(&dest_full, &rot_full) {
        return Err("请选择新文件".to_string());
    }

    let mut file = OpenOptions::new()
        .create_new(true)
        .write(true)
        .share_mode(0)
        .open(dest)
        .map_err(|e| {
            if e.kind() == std::io::ErrorKind::AlreadyExists {
                "文件已存在，请改用新文件名。".to_string()
            } else {
                redact_sensitive_paths(&e.to_string())
            }
        })?;
    file.write_all(text.as_bytes())
        .and_then(|_| file.flush())
        .map_err(|e| redact_sensitive_paths(&e.to_string()))
}
