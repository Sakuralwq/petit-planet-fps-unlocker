use crate::state::WindowMode;
use alloc::format;
use alloc::string::{String, ToString};
use alloc::vec::Vec;

pub const MIN_FPS: i32 = 1;
pub const MAX_FPS: i32 = 1000;
pub const DEFAULT_FPS: i32 = 120;

#[derive(Debug, Clone, Copy, PartialEq, Eq)]
#[repr(u32)]
pub enum SaveOutcome {
    NotWritten = 0,
    Committed = 1,
    CommittedCleanupFailed = 2,
    DisplacedConflictRestored = 3,
    DisplacedConflictUnrestored = 4,
    VerificationPending = 5,
}

#[derive(Debug, Clone, PartialEq, Eq)]
pub struct AppConfig {
    pub game_path: String,
    pub target_fps: i32,
    pub main_language: String,
    pub lite_language: String,
    pub monitor_id: String,
    pub window_mode: WindowMode,
    pub width: i32,
    pub height: i32,
    pub refresh: i32,
    pub priority: i32,
    pub custom_mode: bool,
    pub change_desktop: bool,
    pub auto_close: bool,
    pub reduce_background: bool,
    pub background_fps: i32,
    pub auto_attach: bool,
    pub fps_agent: bool,
    pub minimize_on_launch: bool,
    pub minimize_to_tray_on_close: bool,
    pub launch_args: String,
    pub extra: String,
    pub known_entries: i32,
    pub revision: Option<String>,
    pub last_save_outcome: SaveOutcome,
    pub last_cleanup_warning: Option<String>,
    pub last_conflict_backup_path: Option<String>,
    pub last_conflict_draft_path: Option<String>,
    pub write_blocked: bool,
    pub write_blocked_reason: Option<String>,
}

impl Default for AppConfig {
    fn default() -> Self {
        Self {
            game_path: String::new(),
            target_fps: DEFAULT_FPS,
            main_language: String::new(),
            lite_language: String::new(),
            monitor_id: String::new(),
            window_mode: WindowMode::Unchanged,
            width: 1920,
            height: 1080,
            refresh: 60,
            priority: 0,
            custom_mode: false,
            change_desktop: false,
            auto_close: false,
            reduce_background: false,
            background_fps: 30,
            auto_attach: false,
            fps_agent: true,
            minimize_on_launch: true,
            minimize_to_tray_on_close: true,
            launch_args: String::new(),
            extra: String::new(),
            known_entries: 0,
            revision: None,
            last_save_outcome: SaveOutcome::NotWritten,
            last_cleanup_warning: None,
            last_conflict_backup_path: None,
            last_conflict_draft_path: None,
            write_blocked: false,
            write_blocked_reason: None,
        }
    }
}

impl AppConfig {
    pub const fn is_valid_fps(fps: i32) -> bool {
        fps >= MIN_FPS && fps <= MAX_FPS
    }

    pub const fn clamp_fps(fps: i32) -> i32 {
        if fps < MIN_FPS {
            MIN_FPS
        } else if fps > MAX_FPS {
            MAX_FPS
        } else {
            fps
        }
    }

    pub fn valid_language(lite: bool, tag: &str) -> bool {
        tag.is_empty()
            || tag == "zh-CN"
            || tag == "en"
            || (!lite && (tag == "zh-TW" || tag == "ja" || tag == "ko"))
    }

    pub fn reset_save_result(&mut self) {
        self.last_save_outcome = SaveOutcome::NotWritten;
        self.last_cleanup_warning = None;
        self.last_conflict_backup_path = None;
        self.last_conflict_draft_path = None;
    }

    pub fn propagate_save_result(&mut self, source: &AppConfig) {
        if self.write_blocked {
            return;
        }
        self.last_save_outcome = source.last_save_outcome;
        self.last_cleanup_warning = source.last_cleanup_warning.clone();
        self.last_conflict_backup_path = source.last_conflict_backup_path.clone();
        self.last_conflict_draft_path = source.last_conflict_draft_path.clone();
        if source.write_blocked {
            self.write_blocked = true;
            self.write_blocked_reason = source.write_blocked_reason.clone();
        }
    }

    pub fn snapshot(&self) -> Self {
        let mut copy = self.clone();
        if !copy.write_blocked {
            copy.reset_save_result();
        }
        copy
    }

    pub fn set_game_path(&mut self, input: &str) -> bool {
        match try_normalize_game_path(input) {
            Ok(norm) => {
                self.game_path = norm;
                true
            }
            Err(_) => {
                self.game_path.clear();
                false
            }
        }
    }

    pub fn parse_ini(content: &str) -> (Self, bool, i32) {
        let mut cfg = Self::default();
        let trimmed_bom = content.trim_start_matches('\u{FEFF}');
        let (has_invalid, valid_count) = parse_lines(trimmed_bom, &mut cfg);
        cfg.known_entries = valid_count;
        (cfg, has_invalid, valid_count)
    }

    pub fn serialize_to_ini(&mut self) -> String {
        let safe_fps = Self::clamp_fps(self.target_fps);
        self.target_fps = safe_fps;
        let mut safe_game_path = sanitize_single_line(&self.game_path);
        if !is_safe_path_string(&safe_game_path) {
            safe_game_path.clear();
        }
        let safe_args = sanitize_single_line(&self.launch_args);
        let safe_mon = sanitize_single_line(&self.monitor_id);

        let mut out = String::with_capacity(512);
        out.push_str("# PetitPlanet FPS Unlocker Configuration\r\n");
        out.push_str(&format!("GamePath={safe_game_path}\r\n"));
        out.push_str(&format!("TargetFps={safe_fps}\r\n"));
        out.push_str(&format!("MainLanguage={}\r\n", self.main_language));
        out.push_str(&format!("LiteLanguage={}\r\n", self.lite_language));
        out.push_str(&format!(
            "MinimizeOnLaunch={}\r\n",
            fmt_dotnet_bool(self.minimize_on_launch)
        ));
        out.push_str(&format!(
            "MinimizeToTrayOnClose={}\r\n",
            fmt_dotnet_bool(self.minimize_to_tray_on_close)
        ));
        out.push_str(&format!("MonitorId={safe_mon}\r\n"));
        out.push_str(&format!("WindowMode={}\r\n", self.window_mode.as_ini_str()));
        out.push_str(&format!("Width={}\r\n", self.width));
        out.push_str(&format!("Height={}\r\n", self.height));
        out.push_str(&format!("Refresh={}\r\n", self.refresh));
        out.push_str(&format!("Priority={}\r\n", self.priority));
        out.push_str(&format!(
            "CustomMode={}\r\n",
            fmt_dotnet_bool(self.custom_mode)
        ));
        out.push_str(&format!(
            "ChangeDesktop={}\r\n",
            fmt_dotnet_bool(self.change_desktop)
        ));
        out.push_str(&format!(
            "AutoClose={}\r\n",
            fmt_dotnet_bool(self.auto_close)
        ));
        out.push_str(&format!(
            "ReduceBackground={}\r\n",
            fmt_dotnet_bool(self.reduce_background)
        ));
        out.push_str(&format!("BackgroundFps={}\r\n", self.background_fps));
        out.push_str(&format!(
            "AutoAttach={}\r\n",
            fmt_dotnet_bool(self.auto_attach)
        ));
        out.push_str(&format!("FpsAgent={}\r\n", fmt_dotnet_bool(self.fps_agent)));
        out.push_str(&format!("LaunchArgs={safe_args}\r\n"));
        out.push_str(&self.extra);
        out
    }

    pub fn serialize_to_ini_immutable(&self) -> String {
        let mut copy = self.clone();
        copy.serialize_to_ini()
    }
}

fn fmt_dotnet_bool(v: bool) -> &'static str {
    if v { "True" } else { "False" }
}

fn parse_bool_ci(s: &str) -> Option<bool> {
    if s.eq_ignore_ascii_case("true") {
        Some(true)
    } else if s.eq_ignore_ascii_case("false") {
        Some(false)
    } else {
        None
    }
}

pub fn sanitize_single_line(value: &str) -> String {
    if value.is_empty() {
        return String::new();
    }
    let mut out = String::with_capacity(value.len());
    for c in value.chars() {
        if c != '\r' && c != '\n' {
            out.push(c);
        }
    }
    out.trim().to_string()
}

pub fn is_safe_path_string(path: &str) -> bool {
    if path.trim().is_empty() {
        return true;
    }
    for c in path.chars() {
        let code = c as u32;
        if code < 32 || matches!(c, '|' | '<' | '>' | '"') {
            return false;
        }
    }
    true
}

fn is_invalid_filename_char(c: char) -> bool {
    let code = c as u32;
    code < 32 || matches!(c, '<' | '>' | ':' | '"' | '/' | '\\' | '|' | '?' | '*')
}

pub fn is_reserved_windows_device_name(part: &str) -> bool {
    // Matches ^(CON|PRN|AUX|NUL|CONIN\$|CONOUT\$|(?:COM|LPT)[1-9¹²³]) *(?:\.|$)
    let stem = part.split('.').next().unwrap_or("").trim_end_matches(' ');
    if stem.is_empty() {
        return false;
    }
    let upper = stem.to_ascii_uppercase();
    if matches!(
        upper.as_str(),
        "CON" | "PRN" | "AUX" | "NUL" | "CONIN$" | "CONOUT$"
    ) {
        return true;
    }
    let rest = if let Some(r) = upper.strip_prefix("COM") {
        r
    } else if let Some(r) = upper.strip_prefix("LPT") {
        r
    } else {
        return false;
    };
    let mut chars = rest.chars();
    match (chars.next(), chars.next()) {
        (Some(d), None) => matches!(d, '1'..='9' | '\u{00B9}' | '\u{00B2}' | '\u{00B3}'),
        _ => false,
    }
}

pub fn try_normalize_game_path(raw: &str) -> Result<String, String> {
    try_normalize_target_path(raw, crate::DEFAULT_GAME_EXE_NAME)
}

pub fn try_normalize_unity_path(raw: &str) -> Result<String, String> {
    try_normalize_target_path(raw, crate::EXPECTED_UNITY_DLL_NAME)
}

pub fn try_normalize_target_path(raw: &str, expected_name: &str) -> Result<String, String> {
    let default_err = || format!("请提供本地磁盘上有效的 {expected_name} 完整路径。");
    if raw.trim().is_empty() || !is_safe_path_string(raw) {
        return Err(default_err());
    }
    let mut value = raw.trim().replace('/', "\\");
    let extended = value.starts_with(r"\\?\");
    if extended {
        value = value[4..].to_string();
    }
    let bytes = value.as_bytes();
    if bytes.len() < 3 || !bytes[0].is_ascii_alphabetic() || bytes[1] != b':' || bytes[2] != b'\\' {
        return Err(default_err());
    }
    let drive_prefix = &value[..3];
    let rest = &value[3..];
    let mut raw_last: Option<&str> = None;
    let mut resolved: Vec<&str> = Vec::new();
    for part in rest.split('\\') {
        raw_last = Some(part);
        if !extended && part == "." {
            continue;
        }
        if !extended && part == ".." {
            resolved.pop();
            continue;
        }
        if part.is_empty()
            || part.ends_with('.')
            || part.ends_with(' ')
            || part.chars().any(is_invalid_filename_char)
            || is_reserved_windows_device_name(part)
        {
            return Err(default_err());
        }
        resolved.push(part);
    }
    // Match v1.0.4 `Path.GetFileName(value)`: check the raw final segment before `..` resolution
    // so paths like `C:\Games\PetitPlanet.exe\sub\..` are rejected.
    let Some(raw_file_name) = raw_last else {
        return Err(default_err());
    };
    if !raw_file_name.eq_ignore_ascii_case(expected_name) {
        return Err(default_err());
    }
    let Some(&file_name) = resolved.last() else {
        return Err(default_err());
    };
    if !file_name.eq_ignore_ascii_case(expected_name) {
        return Err(default_err());
    }
    let mut full = String::with_capacity(value.len() + 4);
    full.push_str(drive_prefix);
    for (idx, seg) in resolved.iter().enumerate() {
        if idx > 0 {
            full.push('\\');
        }
        full.push_str(seg);
    }
    if extended || full.encode_utf16().count() >= 260 {
        Ok(format!(r"\\?\{full}"))
    } else {
        Ok(full)
    }
}

pub fn parse_lines(content: &str, cfg: &mut AppConfig) -> (bool, i32) {
    let mut has_invalid = false;
    let mut valid_count = 0;

    for raw_line in content.split('\n') {
        let line = raw_line.trim_end_matches('\r').trim();
        if line.is_empty() || line.starts_with('#') || line.starts_with(';') {
            continue;
        }
        if line.contains('\0') {
            if line.starts_with("GamePath=") {
                cfg.game_path.clear();
            }
            has_invalid = true;
            continue;
        }
        let Some(eq) = line.find('=') else {
            has_invalid = true;
            continue;
        };
        if eq == 0 {
            has_invalid = true;
            continue;
        }
        let key = line[..eq].trim();
        let val = line[eq + 1..].trim();
        match key {
            "GamePath" => {
                if val.is_empty() {
                    cfg.game_path.clear();
                    valid_count += 1;
                } else if cfg.set_game_path(val) {
                    valid_count += 1;
                } else {
                    has_invalid = true;
                }
            }
            "MainLanguage" => {
                if AppConfig::valid_language(false, val) {
                    cfg.main_language = val.to_string();
                    valid_count += 1;
                } else {
                    has_invalid = true;
                }
            }
            "LiteLanguage" => {
                if AppConfig::valid_language(true, val) {
                    cfg.lite_language = val.to_string();
                    valid_count += 1;
                } else {
                    has_invalid = true;
                }
            }
            "TargetFps" => {
                if let Ok(fps) = val.parse::<i32>()
                    && AppConfig::is_valid_fps(fps)
                {
                    cfg.target_fps = fps;
                    valid_count += 1;
                } else {
                    has_invalid = true;
                }
            }
            "MinimizeOnLaunch" => {
                if let Some(b) = parse_bool_ci(val) {
                    cfg.minimize_on_launch = b;
                    valid_count += 1;
                } else {
                    has_invalid = true;
                }
            }
            "MinimizeToTrayOnClose" => {
                if let Some(b) = parse_bool_ci(val) {
                    cfg.minimize_to_tray_on_close = b;
                    valid_count += 1;
                } else {
                    has_invalid = true;
                }
            }
            "MonitorId" => {
                cfg.monitor_id = sanitize_single_line(val);
                valid_count += 1;
            }
            "WindowMode" => {
                if let Some(m) = WindowMode::from_ini_str(val) {
                    cfg.window_mode = m;
                    valid_count += 1;
                } else {
                    has_invalid = true;
                }
            }
            "Width" => {
                if let Ok(w) = val.parse::<i32>()
                    && (640..=32768).contains(&w)
                {
                    cfg.width = w;
                    valid_count += 1;
                } else {
                    has_invalid = true;
                }
            }
            "Height" => {
                if let Ok(h) = val.parse::<i32>()
                    && (480..=32768).contains(&h)
                {
                    cfg.height = h;
                    valid_count += 1;
                } else {
                    has_invalid = true;
                }
            }
            "Refresh" => {
                if let Ok(r) = val.parse::<i32>()
                    && (2..=2000).contains(&r)
                {
                    cfg.refresh = r;
                    valid_count += 1;
                } else {
                    has_invalid = true;
                }
            }
            "Priority" => {
                if let Ok(p) = val.parse::<i32>()
                    && (-1..=1).contains(&p)
                {
                    cfg.priority = p;
                    valid_count += 1;
                } else {
                    has_invalid = true;
                }
            }
            "CustomMode" => {
                if let Some(b) = parse_bool_ci(val) {
                    cfg.custom_mode = b;
                    valid_count += 1;
                } else {
                    has_invalid = true;
                }
            }
            "ChangeDesktop" => {
                if let Some(b) = parse_bool_ci(val) {
                    cfg.change_desktop = b;
                    valid_count += 1;
                } else {
                    has_invalid = true;
                }
            }
            "AutoClose" => {
                if let Some(b) = parse_bool_ci(val) {
                    cfg.auto_close = b;
                    valid_count += 1;
                } else {
                    has_invalid = true;
                }
            }
            "ReduceBackground" => {
                if let Some(b) = parse_bool_ci(val) {
                    cfg.reduce_background = b;
                    valid_count += 1;
                } else {
                    has_invalid = true;
                }
            }
            "BackgroundFps" => {
                if let Ok(fps) = val.parse::<i32>()
                    && AppConfig::is_valid_fps(fps)
                {
                    cfg.background_fps = fps;
                    valid_count += 1;
                } else {
                    has_invalid = true;
                }
            }
            "AutoAttach" => {
                if let Some(b) = parse_bool_ci(val) {
                    cfg.auto_attach = b;
                    valid_count += 1;
                } else {
                    has_invalid = true;
                }
            }
            "FpsAgent" => {
                if let Some(b) = parse_bool_ci(val) {
                    cfg.fps_agent = b;
                    valid_count += 1;
                } else {
                    has_invalid = true;
                }
            }
            "LaunchArgs" => {
                cfg.launch_args = sanitize_single_line(val);
                valid_count += 1;
            }
            _ => {
                cfg.extra.push_str(line);
                cfg.extra.push_str("\r\n");
            }
        }
    }

    (has_invalid, valid_count)
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn parse_and_roundtrip_golden_ini() {
        let ini = "\u{FEFF}# Comment\r\nGamePath=C:\\Games\\PetitPlanet\\PetitPlanet.exe\r\nTargetFps=240\r\nMainLanguage=ja\r\nLiteLanguage=en\r\nWindowMode=Borderless\r\nCustomMode=True\r\nWidth=2560\r\nHeight=1440\r\nRefresh=144\r\nPriority=1\r\nAutoAttach=True\r\nReduceBackground=True\r\nBackgroundFps=30\r\nFutureKey=KeepValue\r\n";
        let (mut cfg, invalid, count) = AppConfig::parse_ini(ini);
        assert!(!invalid);
        assert_eq!(count, 13);
        assert_eq!(cfg.game_path, r"C:\Games\PetitPlanet\PetitPlanet.exe");
        assert_eq!(cfg.target_fps, 240);
        assert_eq!(cfg.main_language, "ja");
        assert_eq!(cfg.lite_language, "en");
        assert_eq!(cfg.window_mode, WindowMode::Borderless);
        assert!(cfg.custom_mode);
        assert_eq!(cfg.priority, 1);
        assert_eq!(cfg.extra, "FutureKey=KeepValue\r\n");
        let serialized = cfg.serialize_to_ini();
        assert!(serialized.contains("FutureKey=KeepValue\r\n"));
        assert!(serialized.contains("TargetFps=240\r\n"));
        let (reloaded, inv2, _) = AppConfig::parse_ini(&serialized);
        assert!(!inv2);
        assert_eq!(reloaded.target_fps, 240);
        assert_eq!(reloaded.window_mode, WindowMode::Borderless);
        assert_eq!(reloaded.extra, "FutureKey=KeepValue\r\n");
    }

    #[test]
    fn v112_duplicate_path_last_value_wins() {
        let good = r"C:\Game\PetitPlanet.exe";
        for (first, last, expected, invalid) in [
            (good, "", "", false),
            ("", good, good, false),
            (good, "wrong", "", true),
            (good, "   ", "", false),
        ] {
            let text = format!("\u{FEFF}GamePath={first}\nFutureKey=Keep\nGamePath={last}\n");
            let (mut cfg, bad, _) = AppConfig::parse_ini(&text);
            assert_eq!((cfg.game_path.as_str(), bad), (expected, invalid));
            assert!(cfg.serialize_to_ini().contains("FutureKey=Keep"));
        }
    }

    #[test]
    fn path_normalization_rejects_bad_and_device_names() {
        assert_eq!(
            try_normalize_game_path(r"X:/Example/PP/PetitPlanet.exe").unwrap(),
            r"X:\Example\PP\PetitPlanet.exe"
        );
        assert!(try_normalize_game_path(r"\\server\share\PetitPlanet.exe").is_err());
        assert!(try_normalize_game_path(r"C:\CON\PetitPlanet.exe").is_err());
        assert!(try_normalize_game_path(r"C:\COM1.txt\PetitPlanet.exe").is_err());
        assert!(try_normalize_game_path(r"C:\Dir\Other.exe").is_err());
        assert!(try_normalize_game_path(r"C:\Dir \PetitPlanet.exe").is_err());
        assert!(try_normalize_game_path(r"C:\Games\PetitPlanet.exe\sub\..").is_err());

        // 95-char CJK path (>260 UTF-8 bytes, <260 UTF-16 code units) must NOT get \\?\ prefix
        let cjk_seg = "星布谷地测试目录"; // 8 UTF-16 chars, 24 UTF-8 bytes
        let cjk_path = format!(
            r"D:\{s}\{s}\{s}\{s}\{s}\{s}\{s}\{s}\{s}\{s}\PetitPlanet.exe",
            s = cjk_seg
        );
        assert!(cjk_path.len() > 260);
        assert!(cjk_path.encode_utf16().count() < 260);
        let norm_cjk = try_normalize_game_path(&cjk_path).unwrap();
        assert!(!norm_cjk.starts_with(r"\\?\"), "got {norm_cjk}");

        // >=260 UTF-16 code units DOES get \\?\ prefix
        let long_ascii = format!(r"D:\{}\PetitPlanet.exe", "a".repeat(250));
        assert!(long_ascii.encode_utf16().count() >= 260);
        assert!(
            try_normalize_game_path(&long_ascii)
                .unwrap()
                .starts_with(r"\\?\")
        );
    }

    #[test]
    fn fps_agent_defaults_on_and_roundtrips_opt_out() {
        assert!(AppConfig::default().fps_agent);
        let (missing, invalid, _) = AppConfig::parse_ini("TargetFps=120\n");
        assert!(
            !invalid && missing.fps_agent,
            "missing key must keep agent enabled by default"
        );
        let (mut cfg, invalid, _) = AppConfig::parse_ini("FpsAgent=False\n");
        assert!(!invalid && !cfg.fps_agent);
        let text = cfg.serialize_to_ini();
        assert!(text.contains("FpsAgent=False\r\n"), "{text}");
        let (reloaded, invalid, _) = AppConfig::parse_ini(&text);
        assert!(!invalid && !reloaded.fps_agent);
        cfg.fps_agent = true;
        assert!(cfg.serialize_to_ini().contains("FpsAgent=True\r\n"));
    }

    #[test]
    fn corrupt_entries_keep_valid_and_flag_invalid() {
        let ini = "TargetFps=9999\nLiteLanguage=ja\nAutoAttach=True\nBadLineWithoutEq\n";
        let (cfg, invalid, count) = AppConfig::parse_ini(ini);
        assert!(invalid);
        assert_eq!(count, 1);
        assert_eq!(cfg.target_fps, DEFAULT_FPS);
        assert!(cfg.lite_language.is_empty());
        assert!(cfg.auto_attach);
    }
}
