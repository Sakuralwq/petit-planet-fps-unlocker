use std::fs::{self, File, OpenOptions};
use std::io::{ErrorKind, Write};
use std::os::windows::fs::OpenOptionsExt;
use std::path::{Path, PathBuf};
use std::ptr::null_mut;
use std::sync::{Mutex, OnceLock};

use pp_core::config::{AppConfig, SaveOutcome, is_safe_path_string};
use windows_sys::Win32::Storage::FileSystem::{REPLACEFILE_IGNORE_MERGE_ERRORS, ReplaceFileW};

use crate::crypto::{format_hex_dashed, sha256_bytes, sha256_file_hex_dashed};
use crate::discovery;
use crate::lifetime;
use crate::util::{
    format_io_error, last_win32_error, move_file_no_overwrite, path_to_wide_null, random_hex_id,
    redact_user_path,
};

fn active_path_lock() -> &'static Mutex<Option<PathBuf>> {
    static LOCK: OnceLock<Mutex<Option<PathBuf>>> = OnceLock::new();
    LOCK.get_or_init(|| Mutex::new(None))
}

pub fn active_config_file_path() -> PathBuf {
    let mut guard = active_path_lock().lock().unwrap_or_else(|e| e.into_inner());
    if guard.is_none() {
        *guard = Some(lifetime::default_config_file_path());
    }
    guard.clone().unwrap()
}

pub fn set_active_config_file_path(path: PathBuf) {
    let mut guard = active_path_lock().lock().unwrap_or_else(|e| e.into_inner());
    *guard = Some(path);
}

fn fingerprint_bytes(data: &[u8]) -> String {
    match sha256_bytes(data) {
        Ok(d) => format_hex_dashed(&d),
        Err(_) => String::new(),
    }
}

fn fingerprint_file(path: &Path) -> Result<String, std::io::Error> {
    match sha256_file_hex_dashed(path) {
        Ok(h) => Ok(h),
        Err(e) if e.kind() == ErrorKind::NotFound => Ok(String::new()),
        Err(e) => Err(e),
    }
}

fn try_fingerprint(path: &Path) -> Result<String, String> {
    fingerprint_file(path).map_err(|e| format_io_error(&e))
}

fn file_name_str(path: &Path) -> String {
    path.file_name()
        .map(|s| s.to_string_lossy().into_owned())
        .unwrap_or_else(|| path.to_string_lossy().into_owned())
}

fn write_atomic_new(path: &Path, bytes: &[u8]) -> Result<(), std::io::Error> {
    let mut f = OpenOptions::new()
        .create_new(true)
        .write(true)
        .share_mode(0)
        .open(path)?;
    f.write_all(bytes)?;
    f.sync_all()?;
    Ok(())
}

fn try_write_copy(path: &Path, bytes: &[u8]) -> bool {
    if write_atomic_new(path, bytes).is_err() {
        let _ = fs::remove_file(path);
        return false;
    }
    matches!(fingerprint_file(path), Ok(h) if h == fingerprint_bytes(bytes))
}

fn win32_replace_file(
    source: &Path,
    dest: &Path,
    backup: Option<&Path>,
) -> Result<(), std::io::Error> {
    let dst_w = path_to_wide_null(dest);
    let src_w = path_to_wide_null(source);
    let bak_w = backup.map(path_to_wide_null);
    let bak_ptr = bak_w
        .as_ref()
        .map(|v| v.as_ptr())
        .unwrap_or(std::ptr::null());
    // SAFETY: All pointers are NUL-terminated UTF-16 paths alive across `ReplaceFileW`.
    let ok = unsafe {
        ReplaceFileW(
            dst_w.as_ptr(),
            src_w.as_ptr(),
            bak_ptr,
            REPLACEFILE_IGNORE_MERGE_ERRORS,
            null_mut(),
            null_mut(),
        )
    };
    if ok != 0 {
        Ok(())
    } else {
        Err(std::io::Error::from_raw_os_error(last_win32_error()))
    }
}

fn open_lock_file(target: &Path) -> Result<File, std::io::Error> {
    let lock_path = PathBuf::from(format!("{}.lock", target.display()));
    if let Some(parent) = lock_path.parent() {
        fs::create_dir_all(parent)?;
    }
    OpenOptions::new()
        .create(true)
        .write(true)
        .truncate(false)
        .share_mode(0)
        .open(lock_path)
}

fn detect_local_game_exe() -> String {
    if lifetime::is_isolated() {
        return String::new();
    }
    let candidate = lifetime::exe_dir().join(pp_core::DEFAULT_GAME_EXE_NAME);
    discovery::validate_game_executable_path(&candidate.to_string_lossy()).unwrap_or_default()
}

pub fn default_app_config() -> AppConfig {
    AppConfig {
        game_path: detect_local_game_exe(),
        ..Default::default()
    }
}

pub fn load_from_path(path: &Path) -> (AppConfig, Option<String>) {
    let mut cfg = default_app_config();
    if path.as_os_str().is_empty() {
        return (cfg, None);
    }
    if !path.exists() {
        return (cfg, None);
    }
    let bytes = match fs::read(path) {
        Ok(b) => b,
        Err(e) => {
            return (
                cfg,
                Some(format!(
                    "读取 config.ini 失败，已恢复默认设置：{}",
                    format_io_error(&e)
                )),
            );
        }
    };
    let text = String::from_utf8_lossy(&bytes);
    let (mut parsed, has_invalid, count) = AppConfig::parse_ini(&text);
    if parsed.game_path.is_empty() {
        parsed.game_path = cfg.game_path;
    }
    parsed.known_entries = count;
    cfg = parsed;
    let warn = if has_invalid {
        Some("config.ini 中包含异常项，已保留有效配置并对异常项恢复默认值。".to_string())
    } else {
        None
    };
    (cfg, warn)
}

pub fn open_shared(path: &Path) -> Result<(AppConfig, Option<String>), String> {
    let before = try_fingerprint(path)?;
    let (mut cfg, mut warning) = load_from_path(path);
    let after = try_fingerprint(path)?;
    if after != before {
        return Err("读取期间配置已改变，请重新打开。".to_string());
    }
    cfg.revision = Some(before.clone());
    if !before.is_empty() && (cfg.known_entries == 0 || warning.is_some()) {
        let backup = PathBuf::from(format!("{}.{}.bak", path.display(), before));
        if !backup.exists() {
            fs::copy(path, &backup).map_err(|_| "无法保留原配置。".to_string())?;
        }
        if try_fingerprint(&backup)? != before {
            return Err("无法保留原配置。".to_string());
        }
        let base = warning.unwrap_or_else(|| "未找到有效设置。".to_string());
        warning = Some(format!("{base} 已保留原配置备份。"));
    }
    Ok((cfg, warning))
}

fn write_receipt(source: &Path, target: &Path, old: &str, current: &str) -> Result<(), String> {
    let marker = PathBuf::from(format!("{}.import", target.display()));
    let stage = PathBuf::from(format!("{}.{}.tmp", marker.display(), random_hex_id(32)));
    let res = (|| -> Result<(), String> {
        write_atomic_new(&stage, old.as_bytes()).map_err(|e| format_io_error(&e))?;
        if try_fingerprint(source)? != old || try_fingerprint(target)? != current {
            return Err("核对期间配置已改变，两份文件均保留。".to_string());
        }
        if marker.exists() {
            win32_replace_file(&stage, &marker, None).map_err(|e| format_io_error(&e))?;
        } else {
            move_file_no_overwrite(&stage, &marker).map_err(|e| format_io_error(&e))?;
        }
        Ok(())
    })();
    let _ = fs::remove_file(&stage);
    res
}

pub fn import_legacy(source: &Path, target: &Path) -> Result<Option<String>, String> {
    if source
        .to_string_lossy()
        .eq_ignore_ascii_case(&target.to_string_lossy())
    {
        return Ok(None);
    }
    let old = try_fingerprint(source)?;
    if old.is_empty() {
        return Ok(None);
    }
    if let Some(parent) = target.parent() {
        fs::create_dir_all(parent).map_err(|e| format_io_error(&e))?;
    }
    let _lock = open_lock_file(target).map_err(|e| format_io_error(&e))?;
    let prior = try_fingerprint(target)?;
    let marker = PathBuf::from(format!("{}.import", target.display()));

    if !prior.is_empty() && prior != old {
        if marker.exists()
            && fs::read_to_string(&marker)
                .map(|s| s == old)
                .unwrap_or(false)
        {
            return Ok(None);
        }
        return Err("程序旁的配置与共享配置不同。两份文件均已保留。".to_string());
    }
    if prior == old
        && marker.exists()
        && fs::read_to_string(&marker)
            .map(|s| s == old)
            .unwrap_or(false)
    {
        return Ok(None);
    }
    let (val, ignored) = load_from_path(source);
    if val.known_entries == 0 || ignored.is_some() || try_fingerprint(source)? != old {
        return Err("原配置有异常或已变动，未迁移。".to_string());
    }
    if prior.is_empty() {
        let stage = PathBuf::from(format!("{}.{}.tmp", target.display(), random_hex_id(32)));
        let copy_res = (|| -> Result<(), String> {
            fs::copy(source, &stage).map_err(|e| format_io_error(&e))?;
            if try_fingerprint(&stage)? != old || try_fingerprint(source)? != old {
                return Err("迁移期间配置已改变。".to_string());
            }
            move_file_no_overwrite(&stage, target).map_err(|e| format_io_error(&e))?;
            Ok(())
        })();
        let _ = fs::remove_file(&stage);
        copy_res?;
    }
    write_receipt(source, target, &old, &old)?;
    Ok(Some(if prior == old {
        "已恢复迁移记录。".to_string()
    } else {
        "已复制配置，原文件已保留。".to_string()
    }))
}

fn combine_warnings(a: Option<String>, b: Option<String>) -> Option<String> {
    match (a, b) {
        (None, x) | (x, None) => x,
        (Some(x), Some(y)) => Some(format!("{x} {y}")),
    }
}

pub fn load_shared() -> Result<(AppConfig, Option<String>), String> {
    let resolved = lifetime::local_app_data_config_path().map_err(|e| format_io_error(&e))?;
    let portable = lifetime::default_config_file_path();
    let migration_warn = import_legacy(&portable, &resolved)?;
    set_active_config_file_path(resolved.clone());
    let (cfg, load_warn) = open_shared(&resolved)?;
    Ok((cfg, combine_warnings(migration_warn, load_warn)))
}

#[derive(Debug)]
pub enum InteractiveLoadError {
    Cancelled,
    Io(String),
}

pub fn load_interactive<F>(
    prefer_shared: F,
) -> Result<(AppConfig, Option<String>), InteractiveLoadError>
where
    F: FnOnce(&str) -> bool,
{
    match load_shared() {
        Ok(res) => Ok(res),
        Err(err_msg) => {
            let path = lifetime::local_app_data_config_path()
                .map_err(|e| InteractiveLoadError::Io(format_io_error(&e)))?;
            let original = lifetime::default_config_file_path();
            let a = fingerprint_file(&original).unwrap_or_default();
            let b = fingerprint_file(&path).unwrap_or_default();
            if a.is_empty() || b.is_empty() || a == b {
                return Err(InteractiveLoadError::Io(err_msg));
            }
            let prompt = format!(
                "{}\n使用用户目录中的共享配置？程序旁的 config.ini 会保留不变。选择“否”安全退出。",
                redact_user_path(&err_msg)
            );
            if !prefer_shared(&prompt) {
                return Err(InteractiveLoadError::Cancelled);
            }
            let _lock =
                open_lock_file(&path).map_err(|e| InteractiveLoadError::Io(format_io_error(&e)))?;
            let (cfg, warn) = open_shared(&path).map_err(InteractiveLoadError::Io)?;
            if warn.is_some() || cfg.revision.as_deref() != Some(b.as_str()) {
                return Err(InteractiveLoadError::Io(
                    "共享配置异常或已变化，未应用。".to_string(),
                ));
            }
            write_receipt(&original, &path, &a, &b).map_err(InteractiveLoadError::Io)?;
            set_active_config_file_path(path);
            Ok((
                cfg,
                Some("已使用共享配置，程序旁的原文件未改动。".to_string()),
            ))
        }
    }
}

fn describe_active_config(path: &Path) -> String {
    let Ok(fp) = fingerprint_file(path) else {
        return "unreadable".to_string();
    };
    if fp.is_empty() {
        return "missing".to_string();
    }
    let Ok(bytes) = fs::read(path) else {
        return "unreadable".to_string();
    };
    let text = String::from_utf8_lossy(&bytes);
    for raw in text.lines() {
        let line = raw.trim();
        let bytes = line.as_bytes();
        if bytes.len() > 10
            && bytes[..10].eq_ignore_ascii_case(b"TargetFps=")
            && let Ok(fps) = line[10..].trim().parse::<i32>()
            && AppConfig::is_valid_fps(fps)
        {
            return format!("TargetFps={fps}");
        }
    }
    let compact: String = fp.chars().filter(|&c| c != '-').take(12).collect();
    format!("SHA256={compact}")
}

fn replace_shared_core(
    cfg: &mut AppConfig,
    stage: &Path,
    path: &Path,
    stage_hash: &str,
    stage_bytes: &[u8],
) -> (SaveOutcome, Option<String>) {
    let prior = PathBuf::from(format!("{}.{}.bak", path.display(), random_hex_id(32)));
    if let Err(e) = win32_replace_file(stage, path, Some(&prior)) {
        return (
            SaveOutcome::NotWritten,
            Some(format!("保存共享配置失败：{}", format_io_error(&e))),
        );
    }

    let prior_hash = match try_fingerprint(&prior) {
        Ok(h) if !h.is_empty() => h,
        _ => {
            let ours_draft =
                PathBuf::from(format!("{}.{}.draft", path.display(), random_hex_id(32)));
            let saved = try_write_copy(&ours_draft, stage_bytes);
            cfg.write_blocked = true;
            cfg.last_conflict_backup_path =
                prior.exists().then(|| prior.to_string_lossy().into_owned());
            cfg.last_conflict_draft_path = saved.then(|| ours_draft.to_string_lossy().into_owned());
            let prior_note = if cfg.last_conflict_backup_path.is_some() {
                format!("；原外部版本保存在 {}", file_name_str(&prior))
            } else {
                String::new()
            };
            let draft_note = if saved {
                format!("；本次编辑保存在 {}", file_name_str(&ours_draft))
            } else {
                "；本次编辑副本写入失败".to_string()
            };
            let msg = format!(
                "配置替换已执行，但无法核验原备份，结果待核实。当前活动值：{}{}{}。已停止自动写入，请核对后重新打开。",
                describe_active_config(path),
                prior_note,
                draft_note
            );
            cfg.write_blocked_reason = Some(msg.clone());
            return (SaveOutcome::VerificationPending, Some(msg));
        }
    };

    if cfg.revision.as_deref() == Some(prior_hash.as_str()) {
        let next = match try_fingerprint(path) {
            Ok(h) if !h.is_empty() => h,
            _ => {
                let ours_draft =
                    PathBuf::from(format!("{}.{}.draft", path.display(), random_hex_id(32)));
                let saved = try_write_copy(&ours_draft, stage_bytes);
                cfg.write_blocked = true;
                cfg.last_conflict_backup_path =
                    prior.exists().then(|| prior.to_string_lossy().into_owned());
                cfg.last_conflict_draft_path =
                    saved.then(|| ours_draft.to_string_lossy().into_owned());
                let prior_note = if cfg.last_conflict_backup_path.is_some() {
                    format!("；原外部版本保存在 {}", file_name_str(&prior))
                } else {
                    String::new()
                };
                let draft_note = if saved {
                    format!("；本次编辑保存在 {}", file_name_str(&ours_draft))
                } else {
                    "；本次编辑副本写入失败".to_string()
                };
                let msg = format!(
                    "配置替换已执行，但保存后无法核验活动文件，结果待核实。当前活动值：{}{}{}。已停止自动写入，请核对后重新打开。",
                    describe_active_config(path),
                    prior_note,
                    draft_note
                );
                cfg.write_blocked_reason = Some(msg.clone());
                return (SaveOutcome::VerificationPending, Some(msg));
            }
        };
        if next != stage_hash {
            let ours_draft =
                PathBuf::from(format!("{}.{}.draft", path.display(), random_hex_id(32)));
            let saved = try_write_copy(&ours_draft, stage_bytes);
            cfg.write_blocked = true;
            cfg.last_conflict_backup_path =
                prior.exists().then(|| prior.to_string_lossy().into_owned());
            cfg.last_conflict_draft_path = saved.then(|| ours_draft.to_string_lossy().into_owned());
            let prior_note = if cfg.last_conflict_backup_path.is_some() {
                format!("；原外部版本保存在 {}", file_name_str(&prior))
            } else {
                String::new()
            };
            let draft_note = if saved {
                format!("；本次编辑保存在 {}", file_name_str(&ours_draft))
            } else {
                "；本次编辑副本写入失败".to_string()
            };
            let msg = format!(
                "替换时检测到外部更改，且活动文件已被第三方再次修改，未回写覆盖。当前活动值：{}{}{}。已停止自动写入，请核对后重新打开。",
                describe_active_config(path),
                prior_note,
                draft_note
            );
            cfg.write_blocked_reason = Some(msg.clone());
            return (SaveOutcome::DisplacedConflictUnrestored, Some(msg));
        }

        cfg.revision = Some(next);
        if let Err(e) = fs::remove_file(&prior) {
            let msg = format!(
                "配置已保存，但清理临时备份失败：{}（{}）。",
                file_name_str(&prior),
                format_io_error(&e)
            );
            return (SaveOutcome::CommittedCleanupFailed, Some(msg));
        }
        return (SaveOutcome::Committed, None);
    }

    // Displaced conflict: external edit moved to `prior`. Preserve our edit first.
    let ours_draft = PathBuf::from(format!("{}.{}.draft", path.display(), random_hex_id(32)));
    let draft_saved = try_write_copy(&ours_draft, stage_bytes);
    cfg.write_blocked = true;
    cfg.last_conflict_draft_path = draft_saved.then(|| ours_draft.to_string_lossy().into_owned());

    let current_hash = match try_fingerprint(path) {
        Ok(h) if !h.is_empty() => h,
        _ => {
            cfg.last_conflict_backup_path =
                prior.exists().then(|| prior.to_string_lossy().into_owned());
            let prior_note = if cfg.last_conflict_backup_path.is_some() {
                format!("；原外部版本保存在 {}", file_name_str(&prior))
            } else {
                String::new()
            };
            let draft_note = if draft_saved {
                format!("；本次编辑保存在 {}", file_name_str(&ours_draft))
            } else {
                "；本次编辑副本写入失败".to_string()
            };
            let msg = format!(
                "配置替换已执行，但无法核验当前活动文件，结果待核实。当前活动值：{}{}{}。已停止自动写入，请核对后重新打开。",
                describe_active_config(path),
                prior_note,
                draft_note
            );
            cfg.write_blocked_reason = Some(msg.clone());
            return (SaveOutcome::VerificationPending, Some(msg));
        }
    };

    if current_hash != stage_hash {
        cfg.last_conflict_backup_path = Some(prior.to_string_lossy().into_owned());
        let msg = format!(
            "替换时检测到外部更改，且活动文件已被第三方再次修改，未回写覆盖。当前活动值：{}；原外部版本保存在 {}{}。已停止自动写入，请核对后重新打开。",
            describe_active_config(path),
            file_name_str(&prior),
            if draft_saved {
                format!("；本次编辑保存在 {}", file_name_str(&ours_draft))
            } else {
                "；本次编辑副本写入失败".to_string()
            }
        );
        cfg.write_blocked_reason = Some(msg.clone());
        return (SaveOutcome::DisplacedConflictUnrestored, Some(msg));
    }

    let displaced_by_restore = PathBuf::from(format!(
        "{}.{}.displaced.bak",
        path.display(),
        random_hex_id(32)
    ));
    if let Err(restore_err) = win32_replace_file(&prior, path, Some(&displaced_by_restore)) {
        cfg.last_conflict_backup_path = Some(prior.to_string_lossy().into_owned());
        let msg = format!(
            "替换时检测到外部更改，但无法安全恢复外部版本（{}）。当前活动值：{}；原外部版本保存在 {}{}。已停止自动写入，请核对后重新打开。",
            format_io_error(&restore_err),
            describe_active_config(path),
            file_name_str(&prior),
            if draft_saved {
                format!("；本次编辑保存在 {}", file_name_str(&ours_draft))
            } else {
                "；本次编辑副本写入失败".to_string()
            }
        );
        cfg.write_blocked_reason = Some(msg.clone());
        return (SaveOutcome::DisplacedConflictUnrestored, Some(msg));
    }

    let displaced_hash = match try_fingerprint(&displaced_by_restore) {
        Ok(h) if !h.is_empty() => h,
        _ => {
            cfg.last_conflict_backup_path = displaced_by_restore
                .exists()
                .then(|| displaced_by_restore.to_string_lossy().into_owned());
            let disp_note = if cfg.last_conflict_backup_path.is_some() {
                format!(
                    "；被替换的备份副本保存在 {}",
                    file_name_str(&displaced_by_restore)
                )
            } else {
                String::new()
            };
            let draft_note = if draft_saved {
                format!("；本次编辑保存在 {}", file_name_str(&ours_draft))
            } else {
                "；本次编辑副本写入失败".to_string()
            };
            let msg = format!(
                "配置替换已执行，但恢复后无法核验备份副本，结果待核实。当前活动值：{}{}{}。已停止自动写入，请核对后重新打开。",
                describe_active_config(path),
                disp_note,
                draft_note
            );
            cfg.write_blocked_reason = Some(msg.clone());
            return (SaveOutcome::VerificationPending, Some(msg));
        }
    };

    if displaced_hash == stage_hash {
        if draft_saved {
            let _ = fs::remove_file(&displaced_by_restore);
        }
        let backup_draft_exists = !draft_saved && displaced_by_restore.exists();
        if !draft_saved {
            cfg.last_conflict_draft_path =
                backup_draft_exists.then(|| displaced_by_restore.to_string_lossy().into_owned());
        }
        let edit_note = if draft_saved {
            format!("；本次编辑保存在 {}", file_name_str(&ours_draft))
        } else if backup_draft_exists {
            format!("；本次编辑保存在 {}", file_name_str(&displaced_by_restore))
        } else {
            "；本次编辑副本写入失败".to_string()
        };
        let Ok(restored_hash) = try_fingerprint(path) else {
            cfg.last_conflict_backup_path =
                backup_draft_exists.then(|| displaced_by_restore.to_string_lossy().into_owned());
            let msg = format!(
                "配置替换已执行，但恢复后无法核验活动文件，结果待核实。当前活动值：{}{}。已停止自动写入，请核对后重新打开。",
                describe_active_config(path),
                edit_note
            );
            cfg.write_blocked_reason = Some(msg.clone());
            return (SaveOutcome::VerificationPending, Some(msg));
        };
        if restored_hash == prior_hash {
            cfg.last_conflict_backup_path = None;
            let msg = format!(
                "替换时检测到外部更改，已恢复外部版本为活动配置，未覆盖。当前活动值：{}{}。已停止自动写入，请核对后重新打开。",
                describe_active_config(path),
                edit_note
            );
            cfg.write_blocked_reason = Some(msg.clone());
            return (SaveOutcome::DisplacedConflictRestored, Some(msg));
        }
        cfg.last_conflict_backup_path =
            backup_draft_exists.then(|| displaced_by_restore.to_string_lossy().into_owned());
        let msg = format!(
            "替换时检测到外部更改，恢复后活动文件再次发生变化。当前活动值：{}{}。已停止自动写入，请核对后重新打开。",
            describe_active_config(path),
            edit_note
        );
        cfg.write_blocked_reason = Some(msg.clone());
        return (SaveOutcome::DisplacedConflictUnrestored, Some(msg));
    }

    cfg.last_conflict_backup_path = Some(displaced_by_restore.to_string_lossy().into_owned());
    let msg = format!(
        "替换时检测到外部更改，恢复期间出现第三次并发写入，未再次回写。当前活动值：{}；第三次写入保存在 {}{}。已停止自动写入，请核对后重新打开。",
        describe_active_config(path),
        file_name_str(&displaced_by_restore),
        if draft_saved {
            format!("；本次编辑保存在 {}", file_name_str(&ours_draft))
        } else {
            "；本次编辑副本写入失败".to_string()
        }
    );
    cfg.write_blocked_reason = Some(msg.clone());
    (SaveOutcome::DisplacedConflictUnrestored, Some(msg))
}

pub fn save(cfg: &mut AppConfig) -> Result<(), String> {
    let target = active_config_file_path();
    if cfg.revision.is_none() {
        save_standalone(cfg, &target)
    } else {
        save_shared(cfg, &target)
    }
}

pub fn save_shared(cfg: &mut AppConfig, path: &Path) -> Result<(), String> {
    let _guard = active_path_lock().lock().unwrap_or_else(|e| e.into_inner());
    if cfg.write_blocked {
        return Err(cfg.write_blocked_reason.clone().unwrap_or_else(|| {
            "共享配置发生并发冲突，已停止自动写入，请核对后重新打开。".to_string()
        }));
    }
    cfg.reset_save_result();

    if let Some(dir) = path.parent() {
        fs::create_dir_all(dir).map_err(|e| {
            cfg.last_save_outcome = SaveOutcome::NotWritten;
            format!("保存共享配置失败：{}", format_io_error(&e))
        })?;
    }
    let _lock = open_lock_file(path).map_err(|e| {
        cfg.last_save_outcome = SaveOutcome::NotWritten;
        format!("保存共享配置失败：{}", format_io_error(&e))
    })?;

    let current_fp = try_fingerprint(path).map_err(|e| {
        cfg.last_save_outcome = SaveOutcome::NotWritten;
        format!("保存共享配置失败：{e}")
    })?;
    if cfg.revision.as_deref() != Some(current_fp.as_str()) {
        return Err("共享配置已从外部更改，未覆盖。可保留编辑或另存副本后重新打开。".to_string());
    }

    let serialized = cfg.serialize_to_ini();
    let stage_bytes = serialized.as_bytes();
    let stage_hash = fingerprint_bytes(stage_bytes);
    let stage = PathBuf::from(format!("{}.{}.tmp", path.display(), random_hex_id(32)));

    let res = (|| -> Result<(), String> {
        write_atomic_new(&stage, stage_bytes)
            .map_err(|e| format!("保存共享配置失败：{}", format_io_error(&e)))?;
        let recheck = try_fingerprint(path).map_err(|e| format!("保存共享配置失败：{e}"))?;
        if cfg.revision.as_deref() != Some(recheck.as_str()) {
            return Err("写入期间共享配置已变化，未覆盖。".to_string());
        }
        if cfg.revision.as_deref().unwrap_or("").is_empty() {
            move_file_no_overwrite(&stage, path)
                .map_err(|e| format!("保存共享配置失败：{}", format_io_error(&e)))?;
            match try_fingerprint(path) {
                Ok(next) if !next.is_empty() && next == stage_hash => {
                    cfg.revision = Some(next);
                    cfg.last_save_outcome = SaveOutcome::Committed;
                    return Ok(());
                }
                _ => {
                    let ours_draft =
                        PathBuf::from(format!("{}.{}.draft", path.display(), random_hex_id(32)));
                    let saved = try_write_copy(&ours_draft, stage_bytes);
                    cfg.write_blocked = true;
                    cfg.last_conflict_backup_path = None;
                    cfg.last_conflict_draft_path =
                        saved.then(|| ours_draft.to_string_lossy().into_owned());
                    cfg.last_save_outcome = SaveOutcome::VerificationPending;
                    let err = format!(
                        "配置创建已执行，但保存后无法核验活动文件，结果待核实。当前活动值：{}{}。已停止自动写入，请核对后重新打开。",
                        describe_active_config(path),
                        if saved {
                            format!("；本次编辑保存在 {}", file_name_str(&ours_draft))
                        } else {
                            "；本次编辑副本写入失败".to_string()
                        }
                    );
                    cfg.write_blocked_reason = Some(err.clone());
                    return Err(err);
                }
            }
        }

        let (outcome, msg) = replace_shared_core(cfg, &stage, path, &stage_hash, stage_bytes);
        cfg.last_save_outcome = outcome;
        match outcome {
            SaveOutcome::Committed => {
                cfg.last_cleanup_warning = None;
                Ok(())
            }
            SaveOutcome::CommittedCleanupFailed => {
                cfg.last_cleanup_warning = msg;
                Ok(())
            }
            _ => Err(msg.unwrap_or_else(|| "保存共享配置失败。".to_string())),
        }
    })();

    let _ = fs::remove_file(&stage);
    res
}

pub fn save_standalone(cfg: &mut AppConfig, path: &Path) -> Result<(), String> {
    let path_str = path.to_string_lossy();
    if path_str.trim().is_empty() || !is_safe_path_string(&path_str) {
        return Err("配置文件路径为空或无效。".to_string());
    }
    let content = cfg.serialize_to_ini();
    if let Some(dir) = path.parent() {
        fs::create_dir_all(dir).map_err(|e| format!("保存配置失败：{}", format_io_error(&e)))?;
    }
    let temp = PathBuf::from(format!("{}.{}.tmp", path.display(), random_hex_id(8)));
    let backup = PathBuf::from(format!("{}.{}.bak", path.display(), random_hex_id(8)));
    let mut delete_backup = false;

    let res = (|| -> Result<(), String> {
        write_atomic_new(&temp, content.as_bytes())
            .map_err(|e| format!("保存配置失败：{}", format_io_error(&e)))?;
        if path.exists() {
            match win32_replace_file(&temp, path, Some(&backup)) {
                Ok(()) => {
                    delete_backup = true;
                    cfg.last_save_outcome = SaveOutcome::Committed;
                    Ok(())
                }
                Err(replace_err) => {
                    if !path.exists() && backup.exists() {
                        if move_file_no_overwrite(&backup, path).is_ok() {
                            delete_backup = true;
                            return Err(format!(
                                "保存配置失败（已从备份恢复原配置）：{}",
                                format_io_error(&replace_err)
                            ));
                        }
                        return Err(format!(
                            "保存配置失败（{}），且从备份恢复失败；原配置备份已保留在：{}",
                            format_io_error(&replace_err),
                            redact_user_path(&backup.to_string_lossy())
                        ));
                    }
                    delete_backup = path.exists();
                    Err(format!("保存配置失败：{}", format_io_error(&replace_err)))
                }
            }
        } else {
            move_file_no_overwrite(&temp, path)
                .map_err(|e| format!("保存配置失败：{}", format_io_error(&e)))?;
            cfg.last_save_outcome = SaveOutcome::Committed;
            Ok(())
        }
    })();

    let _ = fs::remove_file(&temp);
    if delete_backup && path.exists() {
        let _ = fs::remove_file(&backup);
    }
    res
}

pub fn save_options(owner: &mut AppConfig, draft: &mut AppConfig) -> Result<(), String> {
    if owner.write_blocked {
        return Err(owner.write_blocked_reason.clone().unwrap_or_else(|| {
            "共享配置发生并发冲突，已停止自动写入，请核对后重新打开。".to_string()
        }));
    }
    let res = save(draft);
    owner.propagate_save_result(draft);
    res?;
    owner.revision = draft.revision.clone();
    owner.monitor_id = draft.monitor_id.clone();
    owner.window_mode = draft.window_mode;
    owner.width = draft.width;
    owner.height = draft.height;
    owner.refresh = draft.refresh;
    owner.priority = draft.priority;
    owner.custom_mode = draft.custom_mode;
    owner.change_desktop = draft.change_desktop;
    owner.auto_close = draft.auto_close;
    owner.reduce_background = draft.reduce_background;
    owner.background_fps = draft.background_fps;
    Ok(())
}

pub fn save_language(
    owner: &mut AppConfig,
    lite: bool,
    tag: &str,
    open_draft: Option<&mut AppConfig>,
) -> Result<(), String> {
    if !AppConfig::valid_language(lite, tag) {
        return Err("无效的语言标签。".to_string());
    }
    let mut next = owner.snapshot();
    if lite {
        next.lite_language = tag.to_string();
    } else {
        next.main_language = tag.to_string();
    }
    let res = save(&mut next);
    owner.propagate_save_result(&next);
    res?;
    owner.revision = next.revision.clone();
    owner.main_language = next.main_language.clone();
    owner.lite_language = next.lite_language.clone();
    if let Some(d) = open_draft {
        d.revision = owner.revision.clone();
        d.main_language = owner.main_language.clone();
        d.lite_language = owner.lite_language.clone();
        d.propagate_save_result(&next);
    }
    Ok(())
}

pub fn preserve_draft(cfg: &AppConfig) -> Result<(String, PathBuf), String> {
    let active = active_config_file_path();
    let draft_path = PathBuf::from(format!("{}.{}.draft", active.display(), random_hex_id(32)));
    let content = cfg.serialize_to_ini_immutable();
    if let Some(dir) = draft_path.parent() {
        let _ = fs::create_dir_all(dir);
    }
    write_atomic_new(&draft_path, content.as_bytes()).map_err(|e| format_io_error(&e))?;
    let verify = fs::read_to_string(&draft_path).map_err(|e| format_io_error(&e))?;
    if verify != content {
        let _ = fs::remove_file(&draft_path);
        return Err("副本核对失败。".to_string());
    }
    let feedback = format!("本次设置已另存到配置目录：{}", file_name_str(&draft_path));
    Ok((feedback, draft_path))
}

pub fn matches_existing_copy(cfg: &AppConfig, existing_path: &str) -> Option<(bool, String)> {
    if existing_path.is_empty() {
        return None;
    }
    let p = Path::new(existing_path);
    if !p.exists() {
        return None;
    }
    let name = file_name_str(p);
    let expected = fingerprint_bytes(cfg.serialize_to_ini_immutable().as_bytes());
    let actual = fingerprint_file(p).ok()?;
    Some((actual == expected, name))
}
