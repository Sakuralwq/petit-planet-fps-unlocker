//! Standard-edition-only configuration for opt-in multi-account launching.
//!
//! These two keys are stored as opaque `key=value` lines in [`pp_core::config::AppConfig::extra`],
//! exactly where the shared parser keeps unknown fields. Consequences:
//! - Lite (which never links this crate) preserves the lines byte-for-byte without executing them;
//! - older configs simply lack the keys and read as disabled / one client;
//! - all existing known fields, language and preset passthrough remain owned by `pp-core`.
use pp_core::config::sanitize_single_line;

pub const KEY_UNLOCK: &str = "UnlockMultiInstance";
pub const KEY_COUNT: &str = "MultiInstanceCount";
pub const MIN_COUNT: i32 = 1;
pub const MAX_COUNT: i32 = 10;
pub const DEFAULT_COUNT: i32 = 1;

#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub struct MultiSettings {
    pub unlock: bool,
    pub count: i32,
}

impl Default for MultiSettings {
    fn default() -> Self {
        Self {
            unlock: false,
            count: DEFAULT_COUNT,
        }
    }
}

impl MultiSettings {
    pub const fn is_valid_count(count: i32) -> bool {
        count >= MIN_COUNT && count <= MAX_COUNT
    }

    pub const fn clamp_count(count: i32) -> i32 {
        if count < MIN_COUNT {
            MIN_COUNT
        } else if count > MAX_COUNT {
            MAX_COUNT
        } else {
            count
        }
    }

    /// Parse only the two standard-only keys from the opaque extra block.
    /// Missing, malformed or out-of-range values keep safe defaults.
    pub fn from_extra(extra: &str) -> Self {
        let mut out = Self::default();
        for raw in extra.lines() {
            let line = raw.trim_end_matches('\r').trim();
            if line.is_empty() {
                continue;
            }
            let Some((key, val)) = line.split_once('=') else {
                continue;
            };
            let key = key.trim();
            let val = val.trim();
            if key.eq_ignore_ascii_case(KEY_UNLOCK) {
                out.unlock = val.eq_ignore_ascii_case("true");
            } else if key.eq_ignore_ascii_case(KEY_COUNT) {
                out.count = val
                    .parse()
                    .ok()
                    .filter(|n| Self::is_valid_count(*n))
                    .unwrap_or(DEFAULT_COUNT);
            }
        }
        out
    }

    /// Rewrite only our two keys inside the opaque block, preserving every unrelated unknown
    /// field (including comments-like data, language and user preset lines) in original order.
    pub fn write_into_extra(&self, extra: &mut String) {
        let count = Self::clamp_count(self.count);
        let mut kept = String::with_capacity(extra.len() + 64);
        for raw in extra.split('\n') {
            let line = raw.trim_end_matches('\r');
            let key = line.split_once('=').map(|(k, _)| k.trim());
            if key.is_some_and(|k| {
                k.eq_ignore_ascii_case(KEY_UNLOCK) || k.eq_ignore_ascii_case(KEY_COUNT)
            }) {
                continue;
            }
            if line.is_empty() && raw.is_empty() {
                continue;
            }
            kept.push_str(line.trim_end_matches('\r'));
            kept.push_str("\r\n");
        }
        kept.push_str(KEY_UNLOCK);
        kept.push('=');
        kept.push_str(if self.unlock { "True" } else { "False" });
        kept.push_str("\r\n");
        kept.push_str(&format!("{KEY_COUNT}={count}\r\n"));
        *extra = sanitize_extra_tail(&kept);
    }
}

fn sanitize_extra_tail(s: &str) -> String {
    // Keep line structure identical to pp-core's parser (`line.trim()` then CRLF).
    let mut out = String::with_capacity(s.len());
    for raw in s.lines() {
        let line = sanitize_single_line(raw);
        if !line.is_empty() {
            out.push_str(&line);
            out.push_str("\r\n");
        }
    }
    out
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn last_duplicate_wins_even_when_invalid() {
        for tail in ["", "bad", "11"] {
            let mut text = format!(
                "UnlockMultiInstance=true\nMultiInstanceCount=5\nunlockmultiinstance={tail}\nMULTIINSTANCECOUNT={tail}\nX=中文"
            );
            assert_eq!(MultiSettings::from_extra(&text), MultiSettings::default());
            MultiSettings::default().write_into_extra(&mut text);
            assert_eq!(
                text.to_lowercase().matches("multiinstancecount=").count(),
                1
            );
            assert!(text.contains("X=中文"));
        }
    }

    #[test]
    fn missing_invalid_and_bounds_fall_back_safely() {
        assert_eq!(MultiSettings::from_extra(""), MultiSettings::default());
        assert_eq!(
            MultiSettings::from_extra("FutureKey=Keep\r\nUnlockMultiInstance=yes\r\n"),
            MultiSettings::default()
        );
        for bad in ["0", "11", "-1", "abc", "3x", ""] {
            let s =
                MultiSettings::from_extra(&format!("{KEY_UNLOCK}=true\r\n{KEY_COUNT}={bad}\r\n"));
            assert!(s.unlock, "{bad}");
            assert_eq!(s.count, 1, "{bad}");
        }
        assert_eq!(MultiSettings::clamp_count(-5), 1);
        assert_eq!(MultiSettings::clamp_count(99), 10);
        let s = MultiSettings::from_extra("UnlockMultiInstance=TRUE\r\nMultiInstanceCount=10\r\n");
        assert!(s.unlock);
        assert_eq!(s.count, 10);
    }

    #[test]
    fn roundtrip_preserves_unrelated_unknown_fields_and_replaces_only_owned_keys() {
        let mut extra = "StandardLanguage=zh-Hans\r\nMainFpsPresets=abc;def\r\nFutureKey=KeepValue\r\nUnlockMultiInstance=bad\r\nMultiInstanceCount=99\r\n".to_string();
        let before = extra.clone();
        let parsed = MultiSettings::from_extra(&extra);
        assert_eq!(parsed, MultiSettings::default());
        assert_eq!(extra, before, "parsing must not mutate opaque data");
        let chosen = MultiSettings {
            unlock: true,
            count: 10,
        };
        chosen.write_into_extra(&mut extra);
        assert!(extra.contains("StandardLanguage=zh-Hans\r\n"));
        assert!(extra.contains("MainFpsPresets=abc;def\r\n"));
        assert!(extra.contains("FutureKey=KeepValue\r\n"));
        assert!(extra.contains("UnlockMultiInstance=True\r\n"));
        assert!(extra.contains("MultiInstanceCount=10\r\n"));
        assert_eq!(extra.matches("FutureKey=").count(), 1);
        assert_eq!(MultiSettings::from_extra(&extra), chosen);
        let off = MultiSettings::default();
        off.write_into_extra(&mut extra);
        assert!(extra.contains("UnlockMultiInstance=False\r\n"));
        assert!(extra.contains("MultiInstanceCount=1\r\n"));
        assert!(extra.contains("FutureKey=KeepValue\r\n"));
    }

    #[test]
    fn r4_core_parser_treats_standard_keys_as_lossless_opaque_data() {
        use pp_core::config::AppConfig;
        // This is exactly what Lite compiles: the shared parser with no multi semantics.
        let standard_saved = "TargetFps=240\r\nMainLanguage=zh-CN\r\nAutoClose=True\r\nUnlockMultiInstance=True\r\nMultiInstanceCount=3\r\nStandardLanguage=zh-Hans\r\nMainFpsPresets=abc;def\r\nFutureKey=KeepMe\r\n";
        let (mut cfg, invalid, _) = AppConfig::parse_ini(standard_saved);
        assert!(
            !invalid,
            "standard-only keys must not be rejected or alter known fields"
        );
        assert_eq!(cfg.target_fps, 240);
        assert!(cfg.auto_close);
        // Standard host can interpret them...
        let parsed = MultiSettings::from_extra(&cfg.extra);
        assert!(parsed.unlock);
        assert_eq!(parsed.count, 3);
        // ...while Lite merely preserves the exact key lines along with other unknown fields.
        let rewritten = cfg.serialize_to_ini();
        assert!(rewritten.contains("UnlockMultiInstance=True\r\n"));
        assert!(rewritten.contains("MultiInstanceCount=3\r\n"));
        assert!(rewritten.contains("StandardLanguage=zh-Hans\r\n"));
        assert!(rewritten.contains("MainFpsPresets=abc;def\r\n"));
        assert!(rewritten.contains("FutureKey=KeepMe\r\n"));
        let (again, invalid, _) = AppConfig::parse_ini(&rewritten);
        assert!(!invalid);
        assert_eq!(again.target_fps, 240);
        assert_eq!(MultiSettings::from_extra(&again.extra), parsed);
        // A normal Lite option change (target FPS) does not erase the opaque standard keys.
        cfg.target_fps = 120;
        let after_lite_edit = cfg.serialize_to_ini();
        assert!(after_lite_edit.contains("TargetFps=120\r\n"));
        assert!(after_lite_edit.contains("UnlockMultiInstance=True\r\n"));
        assert!(after_lite_edit.contains("MultiInstanceCount=3\r\n"));
    }
}
