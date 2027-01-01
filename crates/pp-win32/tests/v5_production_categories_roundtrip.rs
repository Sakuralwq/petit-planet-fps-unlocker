use pp_win32::logger::*;
use std::collections::BTreeSet;
use std::path::PathBuf;

fn collect_rs(dir: &std::path::Path, out: &mut Vec<PathBuf>) {
    let Ok(entries) = std::fs::read_dir(dir) else {
        return;
    };
    for entry in entries.flatten() {
        let path = entry.path();
        if path.is_dir() {
            collect_rs(&path, out);
        } else if path.extension().and_then(|e| e.to_str()) == Some("rs") {
            out.push(path);
        }
    }
}

/// Scans production Rust sources for literal categories passed to `log_info`/`log_warning`/
/// `log_error`. This is intentionally source-driven so a new production category cannot be
/// forgotten by the roundtrip test.
fn production_categories() -> BTreeSet<String> {
    let root = std::path::Path::new(env!("CARGO_MANIFEST_DIR")).join("..");
    let mut files = Vec::new();
    for crate_dir in [
        "pp-core",
        "pp-win32",
        "pp-ffi",
        "pp-hud-agent",
        "pp-multi-agent",
        "pp-multi-host",
        "pp-lite",
    ] {
        collect_rs(&root.join(crate_dir).join("src"), &mut files);
    }
    let mut out = BTreeSet::new();
    for path in files {
        let Ok(text) = std::fs::read_to_string(&path) else {
            continue;
        };
        for marker in ["log_info(", "log_warning(", "log_error("] {
            let mut rest = text.as_str();
            while let Some(pos) = rest.find(marker) {
                let mut tail = &rest[pos + marker.len()..];
                tail = tail.trim_start();
                if let Some(stripped) = tail.strip_prefix('"')
                    && let Some(end) = stripped.find('"')
                {
                    let cat = &stripped[..end];
                    if !cat.is_empty()
                        && cat.len() <= 32
                        && cat
                            .bytes()
                            .all(|b| b.is_ascii_alphanumeric() || b == b'_' || b == b'-')
                    {
                        out.insert(cat.to_string());
                    }
                }
                rest = &rest[pos + marker.len()..];
            }
        }
    }
    out
}

/// v5 F7: every production log category must survive disk write, redacted UI read, and safe
/// export. The allowlist must not be Agent-only; forged categories and body suffixes stay hidden.
#[test]
fn v5_f7_every_production_log_category_roundtrips_and_forged_suffixes_are_hidden() {
    let categories = production_categories();
    for required in [
        "Agent",
        "Config",
        "Display",
        "HUD",
        "Identity",
        "Lifetime",
        "Module",
        "MultiInstance",
        "Priority",
        "Process",
        "Session",
        "SessionDraft",
    ] {
        assert!(
            categories.contains(required),
            "production category scan missed {required}; found={categories:?}"
        );
    }

    let dir = std::env::temp_dir().join(format!("pp-log-v5-cat-{}", std::process::id()));
    let _ = std::fs::remove_dir_all(&dir);
    std::fs::create_dir_all(&dir).unwrap();
    let file = dir.join("categories.log");
    let dest = dir.join("categories-export.txt");
    set_log_file_path_for_testing(Some(file.clone()));

    for cat in &categories {
        log_info(cat, "Application started.");
    }
    // Forged categories: wrong case, appended token, semicolon/private suffix, and unknown name.
    for bad in [
        "agent",
        "AgentPRIVATE123",
        "Agent;PRIVATE123",
        "Lifetime/PRIVATE123",
        "UnknownCategory",
    ] {
        log_info(bad, "Application started.");
    }
    log_info("Agent", "ms=1 result=ProbePRIVATE123");
    set_log_file_path_for_testing(None);

    let raw = std::fs::read_to_string(&file).unwrap();
    let ui = load_redacted_log_rows(&file, 0);
    export_log_safe(&dest, &file, &ui).unwrap();
    let exported = std::fs::read_to_string(&dest).unwrap();

    for cat in &categories {
        assert!(
            raw.contains(&format!("[{cat}] Application started.")),
            "category {cat} missing from raw log"
        );
        let needle = format!("\t{cat}\t");
        assert!(
            ui.lines().any(|line| line.contains(&needle)),
            "category {cat} hidden in UI read:\n{ui}"
        );
        assert!(
            exported.lines().any(|line| line.contains(&needle)),
            "category {cat} hidden in safe export"
        );
    }
    for secret in [
        "AgentPRIVATE123",
        "Agent;PRIVATE123",
        "Lifetime/PRIVATE123",
        "ProbePRIVATE123",
        "PRIVATE123",
    ] {
        assert!(!ui.contains(secret), "UI leaked {secret}:\n{ui}");
        assert!(!exported.contains(secret), "export leaked {secret}");
    }
    // The forged lowercase `agent` category is not an allowlisted category and must be hidden.
    assert!(
        !ui.lines()
            .any(|line| line.starts_with('R') && line.contains("\tagent\t")),
        "forged lowercase category survived UI read"
    );
    std::fs::remove_dir_all(dir).unwrap();
}
