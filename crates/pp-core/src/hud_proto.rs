use alloc::format;
use alloc::string::{String, ToString};

pub const DEFAULT_HUD_HOTKEY_VK: i32 = 0x79; // VK_F10
pub const HUD_MOD_ALT: i32 = 1;
pub const HUD_MOD_CTRL: i32 = 2;
pub const HUD_MOD_SHIFT: i32 = 4;

#[derive(Debug, Clone, Copy, PartialEq, Eq)]
#[repr(u32)]
pub enum HudConnectionState {
    Disconnected = 0,
    Connecting = 1,
    Initializing = 2,
    Connected = 3,
    Unsupported = 4,
    AccessDenied = 5,
    Error = 6,
}

#[derive(Debug, Clone, Copy, PartialEq, Eq)]
#[repr(u32)]
pub enum HudVisibility {
    Unknown = 0,
    Shown = 1,
    Hidden = 2,
    Partial = 3,
}

impl HudVisibility {
    pub fn parse(s: &str) -> Self {
        match s {
            "shown" => Self::Shown,
            "hidden" => Self::Hidden,
            "partial" => Self::Partial,
            _ => Self::Unknown,
        }
    }
}

#[derive(Debug, Clone, PartialEq, Eq)]
pub struct HudStatusSnapshot {
    pub agent: String,
    pub session_pid: u32,
    pub session_created: u64,
    pub phase: String,
    pub self_check_ok: bool,
    pub client_stamp: String,
    pub client_image_size: String,
    pub desired: HudVisibility,
    pub observed: HudVisibility,
    pub hud_targets: i32,
    pub valid_targets: i32,
    pub zero_alpha: i32,
    pub rewrites: u64,
    pub hotkey_vk: i32,
    pub hotkey_mods: i32,
    pub last_cmd: String,
    pub error: String,
}

impl HudStatusSnapshot {
    pub fn try_parse(raw: &str, expected_pid: u32, expected_created: u64) -> Option<Self> {
        if raw.trim().is_empty() {
            return None;
        }
        let mut agent = String::new();
        let mut phase = String::new();
        let mut stamp = String::new();
        let mut img_size = String::new();
        let mut last_cmd = String::new();
        let mut err = String::new();
        let mut pid = 0u32;
        let mut created = 0u64;
        let mut rewrites = 0u64;
        let mut self_check = false;
        let mut desired = HudVisibility::Unknown;
        let mut observed = HudVisibility::Unknown;
        let mut targets = 0i32;
        let mut valid = 0i32;
        let mut zero = 0i32;
        let mut hk_vk = 0i32;
        let mut hk_mods = 0i32;
        let mut saw_end = false;

        for raw_line in raw.split('\n') {
            let line = raw_line.trim_end_matches('\r').trim();
            if line.is_empty() {
                continue;
            }
            if line == "END" {
                saw_end = true;
                break;
            }
            let Some(eq) = line.find('=') else {
                continue;
            };
            if eq == 0 {
                continue;
            }
            let k = line[..eq].trim();
            let v = line[eq + 1..].trim();
            match k {
                "agent" => agent = v.to_string(),
                "session_pid" => {
                    if let Ok(p) = v.parse() {
                        pid = p;
                    }
                }
                "session_created" => {
                    if let Ok(c) = v.parse() {
                        created = c;
                    }
                }
                "phase" => phase = v.to_string(),
                "selfCheck" => self_check = v.eq_ignore_ascii_case("ok"),
                "clientStamp" => stamp = v.to_string(),
                "clientImageSize" => img_size = v.to_string(),
                "desired" => desired = HudVisibility::parse(v),
                "observed" => observed = HudVisibility::parse(v),
                "hudTargets" => {
                    if let Ok(n) = v.parse() {
                        targets = n;
                    }
                }
                "validTargets" => {
                    if let Ok(n) = v.parse() {
                        valid = n;
                    }
                }
                "zeroAlpha" => {
                    if let Ok(n) = v.parse() {
                        zero = n;
                    }
                }
                "rewrites" => {
                    if let Ok(n) = v.parse() {
                        rewrites = n;
                    }
                }
                "hotkeyVk" => {
                    if let Ok(n) = v.parse() {
                        hk_vk = n;
                    }
                }
                "hotkeyMods" => {
                    if let Ok(n) = v.parse() {
                        hk_mods = n;
                    }
                }
                "lastCmd" => last_cmd = v.to_string(),
                "error" => err = v.to_string(),
                _ => {}
            }
        }

        if !saw_end || pid == 0 || created == 0 {
            return None;
        }
        if expected_pid != 0 && pid != expected_pid {
            return None;
        }
        if expected_created != 0 && created != expected_created {
            return None;
        }

        Some(Self {
            agent,
            session_pid: pid,
            session_created: created,
            phase,
            self_check_ok: self_check,
            client_stamp: stamp,
            client_image_size: img_size,
            desired,
            observed,
            hud_targets: targets,
            valid_targets: valid,
            zero_alpha: zero,
            rewrites,
            hotkey_vk: hk_vk,
            hotkey_mods: hk_mods,
            last_cmd,
            error: err,
        })
    }
}

pub fn parse_game_key(game_key: &str) -> Option<(u32, u64)> {
    let mut parts = game_key.split('/');
    let p_str = parts.next()?;
    let c_str = parts.next()?;
    if parts.next().is_some() {
        return None;
    }
    if p_str.is_empty()
        || c_str.is_empty()
        || !p_str.bytes().all(|b| b.is_ascii_digit())
        || !c_str.bytes().all(|b| b.is_ascii_digit())
    {
        return None;
    }
    let pid: u32 = p_str.parse().ok()?;
    let created: u64 = c_str.parse().ok()?;
    if pid == 0 || created == 0 {
        return None;
    }
    Some((pid, created))
}

pub fn has_end_marker(buf: &[u8]) -> bool {
    buf.ends_with(b"\nEND\n")
        || buf.ends_with(b"\nEND\r\n")
        || buf.ends_with(b"\nEND")
        || buf == b"END\n"
        || buf == b"END\r\n"
}

pub fn validate_hud_hotkey(
    vk: i32,
    mods: i32,
    global_available: Option<bool>,
) -> (Option<&'static str>, Option<&'static str>) {
    if vk == 0 {
        return (None, None);
    }
    if matches!(
        vk,
        0x10 | 0x11 | 0x12 | 0xA0 | 0xA1 | 0xA2 | 0xA3 | 0xA4 | 0xA5 | 0x5B | 0x5C
    ) {
        return (Some("快捷键不能单独使用修饰键或 Win 键。"), None);
    }
    if (mods & HUD_MOD_ALT) != 0 && vk == 0x73 {
        return (Some("Alt+F4 为系统关闭窗口快捷键，请换用其他按键。"), None);
    }
    if (mods & HUD_MOD_ALT) != 0 && vk == 0x09 {
        return (Some("Alt+Tab 为系统切换窗口快捷键，请换用其他按键。"), None);
    }
    if (mods & HUD_MOD_ALT) != 0 && vk == 0x1B {
        return (Some("Alt+Esc 为系统保留快捷键，请换用其他按键。"), None);
    }
    if (mods & HUD_MOD_CTRL) != 0 && vk == 0x1B {
        return (Some("Ctrl+Esc 为系统保留快捷键，请换用其他按键。"), None);
    }
    if vk == 0x1B || vk == 0x20 || (vk == 0x09 && mods == 0) {
        return (
            Some("该按键与系统或游戏基础操作冲突，请换用其他按键。"),
            None,
        );
    }
    let is_func = (0x70..=0x7B).contains(&vk);
    let is_alnum = (0x41..=0x5A).contains(&vk) || (0x30..=0x39).contains(&vk);
    if !is_func && !is_alnum {
        return (
            Some("请使用 F1–F12 或组合键（Ctrl/Alt/Shift + 字母/数字）。"),
            None,
        );
    }
    if !is_func && (mods & (HUD_MOD_CTRL | HUD_MOD_ALT)) == 0 {
        return (
            Some("字母或数字键须搭配 Ctrl 或 Alt 使用，以免冲突游戏操作。"),
            None,
        );
    }
    let mut warning = None;
    if mods == 0 && vk == 0x77 {
        warning = Some("F8 在模拟界面用于切换深浅主题，游戏前台仍可用作 HUD 热键。");
    } else if mods == 0 && (0x70..=0x73).contains(&vk) {
        warning = Some("部分 F1–F4 键可能与游戏内界面快捷方式冲突。");
    }
    if global_available == Some(false) {
        warning = Some("该快捷键可能已被系统或其他程序占用，建议更换（界面按钮仍可使用）。");
    }
    (None, warning)
}

pub fn format_hud_key_name(vk: i32) -> String {
    if (0x70..=0x7B).contains(&vk) {
        return format!("F{}", vk - 0x6F);
    }
    if (0x41..=0x5A).contains(&vk) || (0x30..=0x39).contains(&vk) {
        return ((vk as u8) as char).to_string();
    }
    match vk {
        0x09 => "Tab".to_string(),
        0x1B => "Esc".to_string(),
        0x20 => "Space".to_string(),
        0xC0 => "`".to_string(),
        0xBD => "-".to_string(),
        0xBB => "=".to_string(),
        0xDB => "[".to_string(),
        0xDD => "]".to_string(),
        _ => format!("VK_{vk:02X}"),
    }
}

#[derive(Debug, Clone)]
pub struct ParsedHudIni {
    pub hotkey_vk: i32,
    pub hotkey_mods: i32,
    pub extra: String,
    pub invalid_line: bool,
    pub reset_vk: bool,
    pub reset_mods: bool,
    pub kept_valid_custom: bool,
}

pub fn parse_hud_ini(content: &str) -> ParsedHudIni {
    let trimmed = content.trim_start_matches('\u{FEFF}');
    let mut out = ParsedHudIni {
        hotkey_vk: DEFAULT_HUD_HOTKEY_VK,
        hotkey_mods: 0,
        extra: String::new(),
        invalid_line: false,
        reset_vk: false,
        reset_mods: false,
        kept_valid_custom: false,
    };
    let mut has_vk = false;
    let mut has_mods = false;

    for raw_line in trimmed.split('\n') {
        let clean_raw = raw_line.trim_end_matches('\r');
        let line = clean_raw.trim();
        if line.is_empty() || line.starts_with('#') || line.starts_with(';') {
            continue;
        }
        let Some(eq) = line.find('=') else {
            out.invalid_line = true;
            continue;
        };
        if eq == 0 {
            out.invalid_line = true;
            continue;
        }
        let key = line[..eq].trim();
        let val = line[eq + 1..].trim();
        if key.eq_ignore_ascii_case("HudHotkeyVk") {
            has_vk = true;
            if let Ok(vk) = val.parse::<i32>()
                && (0..=0xFE).contains(&vk)
            {
                out.hotkey_vk = vk;
                if vk != DEFAULT_HUD_HOTKEY_VK {
                    out.kept_valid_custom = true;
                }
            } else {
                out.hotkey_vk = DEFAULT_HUD_HOTKEY_VK;
                out.reset_vk = true;
            }
        } else if key.eq_ignore_ascii_case("HudHotkeyMods") {
            has_mods = true;
            if let Ok(mods) = val.parse::<i32>()
                && (0..=7).contains(&mods)
            {
                out.hotkey_mods = mods;
                if mods != 0 {
                    out.kept_valid_custom = true;
                }
            } else {
                out.hotkey_mods = 0;
                out.reset_mods = true;
            }
        } else if key.eq_ignore_ascii_case("HudHidden") || key.eq_ignore_ascii_case("DesiredHidden")
        {
            // Never honor persisted hidden intent; ignore silently.
        } else {
            out.extra.push_str(clean_raw);
            out.extra.push('\n');
        }
    }

    if has_vk && out.hotkey_vk == 0 && out.hotkey_mods != 0 {
        out.hotkey_mods = 0;
        out.reset_mods = true;
    }
    if !has_vk && has_mods {
        out.hotkey_mods = 0;
        out.reset_mods = true;
    }
    out
}

pub fn serialize_hud_ini(vk: i32, mods: i32, extra: &str) -> String {
    let mut out = format!("HudHotkeyVk={vk}\nHudHotkeyMods={mods}\n");
    out.push_str(extra);
    out
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn hud_proto_parse_and_hotkey() {
        let raw = "agent=A\nsession_pid=42\nsession_created=999\nphase=ready\nselfCheck=ok\ndesired=hidden\nobserved=partial\nhudTargets=10\nvalidTargets=8\nzeroAlpha=4\nrewrites=2\nhotkeyVk=121\nhotkeyMods=0\nerror=rewrite_limit\nEND\n";
        let snap = HudStatusSnapshot::try_parse(raw, 42, 999).unwrap();
        assert_eq!(snap.observed, HudVisibility::Partial);
        assert_eq!(snap.rewrites, 2);
        assert!(HudStatusSnapshot::try_parse(raw, 43, 999).is_none());
        assert_eq!(parse_game_key("42/999"), Some((42, 999)));
        assert_eq!(parse_game_key("+42/999"), None);
        assert!(validate_hud_hotkey(0x73, HUD_MOD_ALT, None).0.is_some());
        assert!(validate_hud_hotkey(0x79, 0, None).0.is_none());
    }
}
