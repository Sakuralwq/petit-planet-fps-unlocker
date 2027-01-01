use pp_win32::logger::*;

#[test]
fn v3_structured_log_roundtrip() {
    use pp_core::state::{ModuleResult, ModuleState};
    let dir = std::env::temp_dir().join(format!("pp-log-v3-{}", std::process::id()));
    std::fs::create_dir(&dir).unwrap();
    let file = dir.join("test.log");
    let dest = dir.join("export.txt");
    set_log_file_path_for_testing(Some(file.clone()));
    let mut expected = Vec::new();
    for stage in ["Startup/EXE", "Startup/DLL", "Admission", "Runtime"] {
        for process in ["Running", "Unverified", "Unknown", "Exited"] {
            for api in [
                "EnumProcessModulesEx",
                "GetMappedFileNameW",
                "VirtualQueryEx/Data",
                "ReadProcessMemory/Instruction",
            ] {
                for (result, action) in [
                    (
                        ModuleResult::fail(ModuleState::IdentityFailed, api, 0),
                        "Stop",
                    ),
                    (
                        ModuleResult::fail(ModuleState::AccessDenied, api, 5),
                        "Stop",
                    ),
                    (ModuleResult::fail(ModuleState::Transient, api, 24), "Retry"),
                    (ModuleResult::found(1, 1, api), "Revalidate"),
                ] {
                    let row = result.format_log("Launch", stage, 85293, 1, process, action);
                    log_info("Module", &row);
                    expected.push(row);
                }
            }
        }
    }
    for field in [
        "api=GetMappedFileNameW",
        "error=未知",
        "class=Found",
        "stage=Admission",
        "ms=85",
        "target=1000",
        "result=Revalidate",
        "source=Own",
    ] {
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
        assert!(!text.contains("PRIVATE123"));
        for line in &expected {
            assert!(text.contains(line), "{line} missing");
        }
    }
    std::fs::remove_dir_all(dir).unwrap();
}
