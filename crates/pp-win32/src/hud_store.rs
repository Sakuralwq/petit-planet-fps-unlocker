use std::fs::{self, File, OpenOptions};
use std::io::Write;
use std::os::windows::fs::OpenOptionsExt;
use std::path::{Path, PathBuf};
use std::ptr::null_mut;

use pp_core::hud_proto::{
    DEFAULT_HUD_HOTKEY_VK, HUD_MOD_ALT, HUD_MOD_CTRL, HUD_MOD_SHIFT, parse_hud_ini,
    serialize_hud_ini,
};
use windows_sys::Win32::Foundation::HWND;
use windows_sys::Win32::Storage::FileSystem::{REPLACEFILE_IGNORE_MERGE_ERRORS, ReplaceFileW};
use windows_sys::Win32::UI::Input::KeyboardAndMouse::{
    MOD_ALT, MOD_CONTROL, MOD_NOREPEAT, MOD_SHIFT, RegisterHotKey, UnregisterHotKey,
};

use crate::crypto::{format_hex_upper, sha256_bytes, sha256_file_hex_upper};
use crate::util::{
    format_io_error, last_win32_error, move_file_no_overwrite, path_to_wide_null, random_hex_id,
    utc_timestamp_compact,
};

pub struct HudSettingsStore {
    pub file_path: PathBuf,
    pub hotkey_vk: i32,
    pub hotkey_mods: i32,
    revision: String,
    needs_backup: bool,
    extra: String,
    pub save_blocked: bool,
    pub save_blocked_key: Option<String>,
    pub save_blocked_detail: String,
    pub last_cleanup_warning_key: Option<String>,
    pub last_cleanup_warning_detail: String,
    pub last_conflict_backup_path: Option<String>,
    pub last_conflict_draft_path: Option<String>,
    pub last_verification_pending: bool,
    pub last_restore_completed: bool,
}

fn rev_str(content: &str) -> String {
    sha256_bytes(content.as_bytes())
        .map(|d| format_hex_upper(&d))
        .unwrap_or_default()
}

fn file_rev(path: &Path) -> Result<String, String> {
    sha256_file_hex_upper(path).map_err(|e| format_io_error(&e))
}

// Compare raw bytes (including BOM and invalid UTF-8), not the parser's lossy text.
// Do not truncate an existing backup, even when its name happens to match.
fn protect_invalid(path: &Path, original: &[u8]) -> bool {
    let prefix = format!("{}.", fname(path));
    let parent = path
        .parent()
        .filter(|p| !p.as_os_str().is_empty())
        .unwrap_or(Path::new("."));
    let reusable = fs::read_dir(parent).is_ok_and(|entries| {
        entries.flatten().any(|entry| {
            let name = entry.file_name();
            let name = name.to_string_lossy();
            name.starts_with(&prefix)
                && name.ends_with(".bak")
                && entry.file_type().is_ok_and(|t| t.is_file())
                && entry
                    .metadata()
                    .is_ok_and(|m| m.len() == original.len() as u64)
                && fs::read(entry.path()).is_ok_and(|bytes| bytes == original)
        })
    });
    if !reusable {
        let backup = PathBuf::from(format!(
            "{}.{}.{}.bak",
            path.display(),
            utc_timestamp_compact(),
            random_hex_id(6)
        ));
        if write_new_file(&backup, original).is_err()
            || !fs::read(backup).is_ok_and(|bytes| bytes == original)
        {
            return false;
        }
    }
    fs::read(path).is_ok_and(|bytes| bytes == original)
}

fn write_new_file(path: &Path, bytes: &[u8]) -> Result<(), std::io::Error> {
    let mut f = OpenOptions::new()
        .create_new(true)
        .write(true)
        .share_mode(0)
        .open(path)?;
    f.write_all(bytes)?;
    f.sync_all()?;
    Ok(())
}

fn try_write_draft(path: &Path, content: &str) -> bool {
    if write_new_file(path, content.as_bytes()).is_err() {
        let _ = fs::remove_file(path);
        return false;
    }
    file_rev(path).ok().as_deref() == Some(rev_str(content.trim_start_matches('\u{FEFF}')).as_str())
}

fn replace_file(src: &Path, dst: &Path, bak: &Path) -> Result<(), std::io::Error> {
    let dst_w = path_to_wide_null(dst);
    let src_w = path_to_wide_null(src);
    let bak_w = path_to_wide_null(bak);
    // SAFETY: All pointers are NUL-terminated UTF-16 paths valid for the call duration.
    let ok = unsafe {
        ReplaceFileW(
            dst_w.as_ptr(),
            src_w.as_ptr(),
            bak_w.as_ptr(),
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

fn fname(p: &Path) -> String {
    p.file_name()
        .map(|s| s.to_string_lossy().into_owned())
        .unwrap_or_else(|| p.to_string_lossy().into_owned())
}

fn open_lock_file(target: &Path) -> Result<File, std::io::Error> {
    let lock_path = PathBuf::from(format!("{}.lock", target.display()));
    if let Some(parent) = lock_path.parent()
        && !parent.as_os_str().is_empty()
    {
        fs::create_dir_all(parent)?;
    }
    OpenOptions::new()
        .create(true)
        .write(true)
        .truncate(false)
        .share_mode(0)
        .open(lock_path)
}

impl HudSettingsStore {
    pub fn load(path: &Path) -> (Self, Option<String>) {
        let mut s = Self {
            file_path: path.to_path_buf(),
            hotkey_vk: DEFAULT_HUD_HOTKEY_VK,
            hotkey_mods: 0,
            revision: String::new(),
            needs_backup: false,
            extra: String::new(),
            save_blocked: false,
            save_blocked_key: None,
            save_blocked_detail: String::new(),
            last_cleanup_warning_key: None,
            last_cleanup_warning_detail: String::new(),
            last_conflict_backup_path: None,
            last_conflict_draft_path: None,
            last_verification_pending: false,
            last_restore_completed: false,
        };
        if !path.exists() {
            return (s, None);
        }
        let raw_bytes = match fs::read(path) {
            Ok(b) => b,
            Err(_) => {
                s.save_blocked = true;
                s.save_blocked_key = Some("无法读取现有 HUD 配置，已禁止覆盖原文件。".to_string());
                return (s, Some("无法读取 HUD 配置，已使用默认快捷键。".to_string()));
            }
        };
        let content_lossy = String::from_utf8_lossy(&raw_bytes);
        let content = content_lossy.trim_start_matches('\u{FEFF}');
        s.revision = sha256_bytes(&raw_bytes)
            .map(|d| format_hex_upper(&d))
            .unwrap_or_default();
        if s.revision.is_empty() {
            s.save_blocked = true;
            s.save_blocked_key = Some("无法读取现有 HUD 配置，已禁止覆盖原文件。".to_string());
            return (s, Some("无法读取 HUD 配置，已使用默认快捷键。".to_string()));
        }
        let parsed = parse_hud_ini(content);
        s.hotkey_vk = parsed.hotkey_vk;
        s.hotkey_mods = parsed.hotkey_mods;
        s.extra = parsed.extra;

        let mut warning = None;
        if parsed.invalid_line || parsed.reset_vk || parsed.reset_mods {
            s.needs_backup = true;
            let backup_ok = protect_invalid(path, &raw_bytes);
            let any_reset = parsed.reset_vk || parsed.reset_mods;
            if !backup_ok {
                s.save_blocked = true;
                s.save_blocked_key = Some("HUD 配置未备份成功，已禁止覆盖原文件。".to_string());
                warning = Some(
                    if any_reset {
                        "HUD 配置含异常项，已恢复异常项为默认快捷键，但备份失败（已保留原件并禁止覆盖）。"
                    } else {
                        "HUD 配置含无效行，已保留有效快捷键，但备份失败（已保留原件并禁止覆盖）。"
                    }
                    .to_string(),
                );
            } else if any_reset && !parsed.kept_valid_custom {
                warning = Some("HUD 配置含异常项，已恢复默认快捷键并保留备份。".to_string());
            } else if any_reset {
                warning =
                    Some("HUD 配置含异常项，已仅对异常项恢复默认快捷键并保留备份。".to_string());
            } else {
                warning = Some("HUD 配置含无效行，已保留有效快捷键并保留备份。".to_string());
            }
        }
        (s, warning)
    }

    pub fn save_hotkey(&mut self, vk: i32, mut mods: i32) -> Result<(), (String, String)> {
        if self.save_blocked {
            return Err((
                self.save_blocked_key
                    .clone()
                    .unwrap_or_else(|| "HUD 配置处于保护状态，未覆盖原文件。".to_string()),
                self.save_blocked_detail.clone(),
            ));
        }
        self.last_cleanup_warning_key = None;
        self.last_cleanup_warning_detail.clear();
        self.last_conflict_backup_path = None;
        self.last_conflict_draft_path = None;
        self.last_verification_pending = false;
        self.last_restore_completed = false;

        if vk == 0 {
            mods = 0;
        }
        if !(0..=0xFE).contains(&vk) || !(0..=7).contains(&mods) {
            return Err(("快捷键参数无效。".to_string(), String::new()));
        }

        if let Some(dir) = self.file_path.parent()
            && !dir.as_os_str().is_empty()
        {
            fs::create_dir_all(dir)
                .map_err(|e| ("保存 HUD 配置失败：".to_string(), format_io_error(&e)))?;
        }

        let _lock = open_lock_file(&self.file_path)
            .map_err(|e| ("保存 HUD 配置失败：".to_string(), format_io_error(&e)))?;

        let existed = self.file_path.exists();
        let current_file_hash = if existed {
            let bytes = fs::read(&self.file_path)
                .map_err(|e| ("保存 HUD 配置失败：".to_string(), format_io_error(&e)))?;
            let fh = sha256_bytes(&bytes)
                .map(|d| format_hex_upper(&d))
                .map_err(|e| {
                    (
                        "保存 HUD 配置失败：".to_string(),
                        format!("CNG error 0x{:08X}", e as u32),
                    )
                })?;
            if fh != self.revision {
                return Err((
                    "写入期间 HUD 配置已变化，未覆盖。".to_string(),
                    String::new(),
                ));
            }
            if self.needs_backup && !protect_invalid(&self.file_path, &bytes) {
                return Err((
                    "HUD 配置未备份成功，已禁止覆盖原文件。".to_string(),
                    String::new(),
                ));
            }
            fh
        } else if self.revision.is_empty() {
            String::new()
        } else {
            return Err((
                "写入期间 HUD 配置已变化，未覆盖。".to_string(),
                String::new(),
            ));
        };

        let payload = serialize_hud_ini(vk, mods, &self.extra);
        let payload_rev = rev_str(&payload);
        let temp = PathBuf::from(format!(
            "{}.{}.tmp",
            self.file_path.display(),
            random_hex_id(32)
        ));
        write_new_file(&temp, payload.as_bytes())
            .map_err(|e| ("保存 HUD 配置失败：".to_string(), format_io_error(&e)))?;
        let stage_hash = match file_rev(&temp) {
            Ok(h) if !h.is_empty() => h,
            Ok(_) => {
                let _ = fs::remove_file(&temp);
                return Err((
                    "保存 HUD 配置失败：".to_string(),
                    "staged digest empty".to_string(),
                ));
            }
            Err(e) => {
                let _ = fs::remove_file(&temp);
                return Err(("保存 HUD 配置失败：".to_string(), e));
            }
        };

        if self.file_path.exists() {
            // Fail closed: if file did not exist when revision was checked, or cannot be read now,
            // refuse to overwrite instead of collapsing `Err` to `""`.
            if !existed {
                let _ = fs::remove_file(&temp);
                return Err((
                    "写入期间 HUD 配置已变化，未覆盖。".to_string(),
                    String::new(),
                ));
            }
            let recheck = match file_rev(&self.file_path) {
                Ok(h) if !h.is_empty() => h,
                _ => {
                    let _ = fs::remove_file(&temp);
                    return Err((
                        "写入期间 HUD 配置已变化，未覆盖。".to_string(),
                        String::new(),
                    ));
                }
            };
            if recheck != current_file_hash {
                let _ = fs::remove_file(&temp);
                return Err((
                    "写入期间 HUD 配置已变化，未覆盖。".to_string(),
                    String::new(),
                ));
            }
            let prior = PathBuf::from(format!(
                "{}.{}.bak",
                self.file_path.display(),
                random_hex_id(32)
            ));
            if let Err(e) = replace_file(&temp, &self.file_path, &prior) {
                let _ = fs::remove_file(&temp);
                return Err(("保存 HUD 配置失败：".to_string(), format_io_error(&e)));
            }

            let prior_hash = match file_rev(&prior) {
                Ok(h) => h,
                Err(_) => {
                    let draft = PathBuf::from(format!(
                        "{}.{}.draft",
                        self.file_path.display(),
                        random_hex_id(32)
                    ));
                    let saved = try_write_draft(&draft, &payload);
                    self.save_blocked = true;
                    self.last_verification_pending = true;
                    self.last_conflict_backup_path =
                        prior.exists().then(|| prior.to_string_lossy().into_owned());
                    self.last_conflict_draft_path =
                        saved.then(|| draft.to_string_lossy().into_owned());
                    let k = "HUD 配置替换已执行，但无法核验原备份，已停止覆盖。".to_string();
                    let d = format!(" ({})", fname(&prior));
                    self.save_blocked_key = Some(k.clone());
                    self.save_blocked_detail = d.clone();
                    return Err((k, d));
                }
            };

            if prior_hash != current_file_hash {
                // Concurrent external edit displaced into `prior`; preserve our draft and restore if unchanged.
                let draft = PathBuf::from(format!(
                    "{}.{}.draft",
                    self.file_path.display(),
                    random_hex_id(32)
                ));
                let saved = try_write_draft(&draft, &payload);
                self.save_blocked = true;
                self.last_conflict_draft_path = saved.then(|| draft.to_string_lossy().into_owned());
                let active_hash = file_rev(&self.file_path).ok();
                if active_hash.as_deref() == Some(stage_hash.as_str()) {
                    let displaced = PathBuf::from(format!(
                        "{}.{}.displaced.bak",
                        self.file_path.display(),
                        random_hex_id(32)
                    ));
                    if replace_file(&prior, &self.file_path, &displaced).is_ok() {
                        // Re-verify target file hash matches `prior_hash` before reporting restored.
                        if file_rev(&self.file_path).ok().as_deref() == Some(prior_hash.as_str()) {
                            self.last_restore_completed = true;
                            if saved
                                && file_rev(&displaced).ok().as_deref() == Some(stage_hash.as_str())
                            {
                                let _ = fs::remove_file(&displaced);
                            }
                            let k = if saved {
                                "替换时检测到外部更改，已恢复外部版本并保留本次副本。"
                            } else {
                                "替换时检测到外部更改，已恢复外部版本（本次副本写入失败）。"
                            }
                            .to_string();
                            let d = if saved {
                                format!(" ({})", fname(&draft))
                            } else {
                                String::new()
                            };
                            self.save_blocked_key = Some(k.clone());
                            self.save_blocked_detail = d.clone();
                            return Err((k, d));
                        }
                        self.last_verification_pending = true;
                        self.last_conflict_backup_path = displaced
                            .exists()
                            .then(|| displaced.to_string_lossy().into_owned());
                        let k = "替换时检测到外部更改，但恢复后无法核验目标文件，已停止覆盖。"
                            .to_string();
                        let d = if saved {
                            format!(" ({})", fname(&draft))
                        } else {
                            String::new()
                        };
                        self.save_blocked_key = Some(k.clone());
                        self.save_blocked_detail = d.clone();
                        return Err((k, d));
                    }
                }
                self.last_conflict_backup_path =
                    prior.exists().then(|| prior.to_string_lossy().into_owned());
                let k = "写入期间 HUD 配置出现并发冲突，已停止覆盖并保留副本。".to_string();
                let d = format!(" ({})", fname(&prior));
                self.save_blocked_key = Some(k.clone());
                self.save_blocked_detail = d.clone();
                return Err((k, d));
            }

            if file_rev(&self.file_path).ok().as_deref() != Some(stage_hash.as_str()) {
                self.save_blocked = true;
                self.last_verification_pending = true;
                let k = "HUD 配置替换已执行，但保存后无法核验活动文件，已停止覆盖。".to_string();
                self.save_blocked_key = Some(k.clone());
                return Err((k, String::new()));
            }

            self.hotkey_vk = vk;
            self.hotkey_mods = mods;
            self.revision = payload_rev;
            self.needs_backup = false;
            if let Err(e) = fs::remove_file(&prior) {
                self.last_cleanup_warning_key =
                    Some("HUD 快捷键已保存，但清理临时备份失败：".to_string());
                self.last_cleanup_warning_detail =
                    format!("{} ({})", fname(&prior), format_io_error(&e));
            }
            Ok(())
        } else {
            if let Err(e) = move_file_no_overwrite(&temp, &self.file_path) {
                let _ = fs::remove_file(&temp);
                return Err(("保存 HUD 配置失败：".to_string(), format_io_error(&e)));
            }
            if file_rev(&self.file_path).ok().as_deref() != Some(stage_hash.as_str()) {
                self.save_blocked = true;
                self.last_verification_pending = true;
                let k = "HUD 配置创建已执行，但保存后无法核验活动文件，已停止覆盖。".to_string();
                self.save_blocked_key = Some(k.clone());
                return Err((k, String::new()));
            }
            self.hotkey_vk = vk;
            self.hotkey_mods = mods;
            self.revision = payload_rev;
            self.needs_backup = false;
            Ok(())
        }
    }
}

pub fn probe_global_hotkey_available(hwnd: HWND, vk: i32, mods: i32) -> bool {
    if hwnd.is_null() || vk <= 0 {
        return true;
    }
    const PROBE_ID: i32 = 0x5F10;
    let mut win_mods = MOD_NOREPEAT;
    if (mods & HUD_MOD_ALT) != 0 {
        win_mods |= MOD_ALT;
    }
    if (mods & HUD_MOD_CTRL) != 0 {
        win_mods |= MOD_CONTROL;
    }
    if (mods & HUD_MOD_SHIFT) != 0 {
        win_mods |= MOD_SHIFT;
    }
    // SAFETY: Probes hotkey registration and immediately unregisters it on success.
    unsafe {
        if RegisterHotKey(hwnd, PROBE_ID, win_mods, vk as u32) != 0 {
            UnregisterHotKey(hwnd, PROBE_ID);
            true
        } else {
            last_win32_error() != 1409
        }
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn v112_reuse_only_intact_hud_backups() {
        let dir = std::env::temp_dir().join(format!("pp-hud-reuse-{}", random_hex_id(12)));
        fs::create_dir_all(&dir).unwrap();
        let path = dir.join("hud.ini");
        let backups = || {
            fs::read_dir(&dir)
                .unwrap()
                .flatten()
                .map(|e| e.path())
                .filter(|p| p.extension().is_some_and(|x| x == "bak"))
                .collect::<Vec<_>>()
        };
        let raw = b"bad line\r\n";
        fs::write(&path, raw).unwrap();
        for _ in 0..10 {
            assert!(!HudSettingsStore::load(&path).0.save_blocked);
        }
        assert_eq!(backups().len(), 1);
        assert_eq!(fs::read(&backups()[0]).unwrap(), raw);
        fs::write(&backups()[0], b"bad LINE\r\n").unwrap();
        let (mut store, _) = HudSettingsStore::load(&path);
        assert_eq!(backups().len(), 2);
        for b in backups() {
            fs::remove_file(b).unwrap();
        }
        assert!(store.save_hotkey(0x7A, 0).is_ok());
        assert_eq!(fs::read(&backups()[0]).unwrap(), raw);
        assert!(HudSettingsStore::load(&path).1.is_none());
        assert_eq!(backups().len(), 1);
        fs::write(&path, b"new bad line\n").unwrap();
        assert!(!protect_invalid(&path, raw));
        assert!(store.save_hotkey(0x7B, 0).is_err());
        assert_eq!(fs::read(&path).unwrap(), b"new bad line\n");
        assert!(!HudSettingsStore::load(&path).0.save_blocked);
        assert_eq!(backups().len(), 2);
        fs::remove_dir_all(dir).unwrap();
    }

    #[test]
    fn hud_store_lock_and_external_creation_fail_closed() {
        let dir = std::env::temp_dir().join(format!("pp-hud-store-{}", random_hex_id(12)));
        fs::create_dir_all(&dir).unwrap();
        let path = dir.join("hud.ini");

        // Load when absent -> revision is empty.
        let (mut store, warn) = HudSettingsStore::load(&path);
        assert!(warn.is_none());

        // Hold exclusive `.lock` externally -> save must fail cleanly without creating hud.ini.
        let lock_file = open_lock_file(&path).unwrap();
        assert!(store.save_hotkey(0x7A, 0).is_err());
        assert!(!path.exists());
        drop(lock_file);

        // External file appears after load with unreadable/locked handle -> must fail closed.
        fs::write(&path, "HudHotkeyVk=122\nHudHotkeyMods=0\n").unwrap();
        let _exclusive = OpenOptions::new()
            .read(true)
            .write(true)
            .share_mode(0)
            .open(&path)
            .unwrap();
        assert!(store.save_hotkey(0x7B, 0).is_err());
        drop(_exclusive);
        assert_eq!(
            fs::read_to_string(&path).unwrap(),
            "HudHotkeyVk=122\nHudHotkeyMods=0\n"
        );

        let _ = fs::remove_dir_all(&dir);
    }
}
