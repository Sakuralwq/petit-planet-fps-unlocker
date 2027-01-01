use pp_win32::logger::*;

/// v4 R3 + R4: every structured token used by production logs (including the read-only probe
/// matrix and environment fields) must survive disk write, redacted UI read and safe export,
/// while arbitrary suffixes must still be redacted.
#[test]
fn v4_probe_and_production_tokens_roundtrip() {
    let dir = std::env::temp_dir().join(format!("pp-log-v4-{}", std::process::id()));
    let _ = std::fs::remove_dir_all(&dir);
    std::fs::create_dir(&dir).unwrap();
    let file = dir.join("v4.log");
    let dest = dir.join("v4-export.txt");
    set_log_file_path_for_testing(Some(file.clone()));

    let lines = [
        "ms=85000 mode=Launch stage=Probe event=Baseline api=NtQueryObject error=0 session=7 granted=0x001FFFFF result=Probe probeMs=0",
        "ms=85002 mode=Launch stage=Probe event=Env edition=Standard admin=Yes hud=Off multi=Off UnityVersion=2022.3.43f1 session=7 result=Probe probeMs=1",
        "ms=85003 mode=Attach stage=Probe event=Denied api=NtQueryObject error=0 session=7 granted=0x00000000 result=Probe probeMs=3",
        "ms=85004 mode=Launch stage=Probe event=OldHandle api=EnumProcessModulesEx error=5 result=Probe probeMs=4",
        "ms=85004 mode=Launch stage=Probe event=OldHandle api=GetModuleInformation error=5 result=Probe probeMs=4",
        "ms=85004 mode=Launch stage=Probe event=OldHandle api=VirtualQueryEx error=5 result=Probe probeMs=4",
        "ms=85004 mode=Launch stage=Probe event=OldHandle api=ReadProcessMemory error=5 result=Probe probeMs=4",
        "ms=85004 mode=Launch stage=Probe event=OldHandle api=QueryFullProcessImageNameW error=5 result=Probe probeMs=4",
        "ms=85004 mode=Launch stage=Probe event=OldHandle api=WaitForSingleObject error=0 result=Probe probeMs=4",
        "ms=85005 mode=Launch stage=Probe event=NewHandle api=OpenProcess/QueryLimited error=0 result=Probe probeMs=5",
        "ms=85005 mode=Launch stage=Probe event=NewHandle api=OpenProcess/VmRead error=5 result=Probe probeMs=5",
        "ms=85005 mode=Launch stage=Probe event=NewHandle api=OpenProcess/VmWrite error=5 result=Probe probeMs=5",
        "ms=85006 mode=Launch stage=Probe event=Verdict verdict=ExternalBlocked result=Probe probeMs=6",
        "ms=85007 mode=Attach stage=Admission api=PID/CreationTime error=未知 process=Running class=IdentityFailed retries=0 result=Rejected",
        "ms=85008 mode=Attach stage=Admission api=Attach/Images error=未知 process=Running class=IdentityFailed retries=0 result=Rejected",
        "ms=85009 mode=Launch stage=Startup api=WaitForUnityModule error=0 process=Running class=Timeout retries=0 result=Timeout",
        "ms=85010 stage=Discovery api=CreateToolhelp32Snapshot/Processes error=5 result=Rejected",
        "ms=85011 stage=Discovery api=Process32FirstW error=5 result=Rejected",
        "ms=85012 stage=Discovery api=ProcessIdToSessionId error=5 result=Rejected",
        "ms=85013 stage=Discovery api=Process32NextW error=5 result=Rejected",
        "ms=85014 mode=AutoAttach stage=Runtime api=EnumProcessModulesEx error=0 process=Running class=Found retries=0 result=Revalidate",
    ];
    for line in lines {
        log_info("Module", line);
    }
    let invalid_tokens = [
        "granted=0x001FFFFF",
        "probeMs=12",
        "api=PID/CreationTime",
        "api=Attach/Images",
        "api=OpenProcess/QueryLimited",
        "result=Probe",
        "event=Verdict",
        "verdict=ExternalBlocked",
        "edition=Lite",
        "admin=No",
        "hud=Off",
        "multi=On",
    ];
    for field in invalid_tokens {
        for suffix in ["PRIVATE123", "/PRIVATE123", "\\PRIVATE123", ";PRIVATE123"] {
            log_info("Module", &format!("ms=1 {field}{suffix}"));
        }
    }
    set_log_file_path_for_testing(None);

    let raw = std::fs::read_to_string(&file).unwrap();
    let ui = load_redacted_log_rows(&file, 0);
    export_log_safe(&dest, &file, &ui).unwrap();
    let exported = std::fs::read_to_string(&dest).unwrap();
    for text in [&raw, &ui, &exported] {
        assert!(!text.contains("PRIVATE123"), "private suffix leaked");
        for line in lines {
            assert!(text.contains(line), "missing structured line: {line}");
        }
    }
    std::fs::remove_dir_all(dir).unwrap();
}

fn collect_rs(dir: &std::path::Path, out: &mut Vec<std::path::PathBuf>) {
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

/// v4 R3: every literal `stage=/api=/process=/class=/result=` token that appears in production
/// Rust source must survive the production log cleaner, and any appended suffix must be hidden.
#[test]
fn v4_all_production_literal_tokens_are_safe_and_suffixes_redacted() {
    use pp_core::redact::clean_log_body;
    use std::collections::BTreeSet;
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
    let fields = ["stage", "api", "process", "class", "result", "mode"];
    let mut tokens = BTreeSet::new();
    for path in files {
        let Ok(text) = std::fs::read_to_string(&path) else {
            continue;
        };
        for line in text.lines() {
            let trimmed = line.trim_start();
            if trimmed.starts_with("//") {
                continue;
            }
            let code = line.split("//").next().unwrap_or("");
            for field in fields {
                let needle = format!("{field}=");
                let mut rest = code;
                while let Some(pos) = rest.find(&needle) {
                    let start = pos + needle.len();
                    let tail = &rest[start..];
                    let end = tail
                        .bytes()
                        .position(|b| {
                            !(b.is_ascii_alphanumeric() || matches!(b, b'_' | b'.' | b'/' | b'-'))
                        })
                        .unwrap_or(tail.len());
                    let value = &tail[..end];
                    if !value.is_empty() && value.bytes().any(|b| b.is_ascii_alphanumeric()) {
                        tokens.insert(format!("{field}={value}"));
                    }
                    rest = &tail[end..];
                }
            }
        }
    }
    assert!(
        tokens.len() >= 80,
        "source scan unexpectedly small: {}",
        tokens.len()
    );
    for token in &tokens {
        let line = format!("ms=1 {token}");
        assert_eq!(
            clean_log_body(&line),
            line,
            "unprotected production token {token}"
        );
        for suffix in ["PRIVATE123", "/PRIVATE123", "\\PRIVATE123", ";PRIVATE123"] {
            let dirty = format!("ms=1 {token}{suffix}");
            assert_ne!(
                clean_log_body(&dirty),
                dirty,
                "suffix not redacted for {token}"
            );
            assert!(!clean_log_body(&dirty).contains("PRIVATE123"));
        }
    }
}
