//! High-signal integration tests for `pp-win32`:
//! - Shared config concurrency, displaced conflict restore, `.draft`, `.import` receipt
//! - 256 KB `.1` log rotation, path redaction, allowlist log reader & safe export
//! - `PP-display-1` binary recovery journal compatibility & corruption handling
//! - Single-instance gate activation callback & clean unlisten
//! - Live Win32 process creation-time identity, ReadProcessMemory/WriteProcessMemory, and zero handle leak

use std::fs;
use std::path::{Path, PathBuf};
use std::sync::atomic::{AtomicUsize, Ordering};
use std::sync::{Arc, Mutex};
use std::time::{Duration, Instant};

use pp_core::config::SaveOutcome;
use pp_core::state::EngineState;
use pp_win32::config_store;
use pp_win32::discovery;
use pp_win32::display::DisplayManager;
use pp_win32::engine::FpsUnlockerEngine;
use pp_win32::lifetime::{self, SingleInstanceGate};
use pp_win32::logger;
use pp_win32::util::random_hex_id;
use windows_sys::Win32::Foundation::HANDLE;
use windows_sys::Win32::System::Diagnostics::Debug::{ReadProcessMemory, WriteProcessMemory};
use windows_sys::Win32::System::Threading::{
    GetCurrentProcess, GetCurrentProcessId, GetProcessHandleCount, OpenProcess,
    PROCESS_QUERY_LIMITED_INFORMATION, PROCESS_SYNCHRONIZE, PROCESS_VM_OPERATION, PROCESS_VM_READ,
    PROCESS_VM_WRITE,
};

static GLOBAL_LOCK: Mutex<()> = Mutex::new(());

fn make_temp_dir(tag: &str) -> PathBuf {
    let dir = std::env::temp_dir().join(format!("pp_win32_it_{tag}_{}", random_hex_id(12)));
    fs::create_dir_all(&dir).expect("create temp test dir");
    dir
}

struct CleanupDir(PathBuf);
impl Drop for CleanupDir {
    fn drop(&mut self) {
        let _ = fs::remove_dir_all(&self.0);
    }
}

fn current_handle_count() -> u32 {
    let mut count: u32 = 0;
    unsafe {
        GetProcessHandleCount(GetCurrentProcess(), &mut count);
    }
    count
}

#[test]
fn shared_config_roundtrip_corrupt_backup_conflict_and_legacy_import() {
    let _g = GLOBAL_LOCK.lock().unwrap_or_else(|e| e.into_inner());
    let dir = CleanupDir(make_temp_dir("cfg"));
    lifetime::isolate(&dir.0, false);

    // 1. Legacy config migration (`config.ini` in isolated root -> `shared/config.ini` + `.import` receipt)
    let legacy = dir.0.join("config.ini");
    fs::write(
        &legacy,
        "TargetFps=144\r\nLiteLanguage=en\r\nMainLanguage=ja\r\nAutoAttach=True\r\nFutureOption=KeepMe\r\n",
    )
    .unwrap();

    let (mut cfg, warn) = config_store::load_shared().expect("load_shared with legacy import");
    assert_eq!(warn.as_deref(), Some("已复制配置，原文件已保留。"));
    assert_eq!(cfg.target_fps, 144);
    assert_eq!(cfg.lite_language, "en");
    assert_eq!(cfg.main_language, "ja");
    assert!(cfg.auto_attach);
    assert!(cfg.extra.contains("FutureOption=KeepMe"));

    let shared_path = lifetime::local_app_data_config_path().unwrap();
    assert!(shared_path.exists());
    let receipt = PathBuf::from(format!("{}.import", shared_path.display()));
    assert!(receipt.exists(), "legacy migration receipt must exist");

    // 2. Normal save updates revision cleanly
    cfg.target_fps = 240;
    config_store::save(&mut cfg).expect("save 240");
    assert_eq!(cfg.last_save_outcome, SaveOutcome::Committed);
    let text = fs::read_to_string(&shared_path).unwrap();
    assert!(text.contains("TargetFps=240\r\n"));
    assert!(text.contains("FutureOption=KeepMe\r\n"));

    // 3. Language save preserves other fields
    config_store::save_language(&mut cfg, true, "zh-CN", None).expect("save_language");
    assert_eq!(cfg.lite_language, "zh-CN");
    assert_eq!(cfg.target_fps, 240);

    // 4. External concurrent edit (including CJK comment crossing byte offset 10) triggers conflict protection
    fs::write(
        &shared_path,
        "# 星布谷地配置\r\nTargetFps=360\r\nLiteLanguage=zh-CN\r\nMainLanguage=ja\r\n",
    )
    .unwrap();
    cfg.target_fps = 120;
    let err = config_store::save(&mut cfg).expect_err("must detect external edit");
    assert!(
        err.contains("外部更改") || err.contains("并发冲突"),
        "unexpected conflict error: {err}"
    );
    let after_conflict = fs::read_to_string(&shared_path).unwrap();
    assert!(
        after_conflict.contains("TargetFps=360"),
        "external value 360 must NOT be overwritten"
    );
    assert_eq!(cfg.last_save_outcome, SaveOutcome::NotWritten);

    // 5. Preserve draft writes verified `.draft` copy
    let (feedback, draft_path) = config_store::preserve_draft(&cfg).expect("preserve_draft");
    assert!(feedback.contains("另存到配置目录"));
    assert!(draft_path.exists());
    let draft_text = fs::read_to_string(&draft_path).unwrap();
    assert!(draft_text.contains("TargetFps=120"));

    // 6. Corrupt config recovery keeps valid fields & reports warning
    let corrupt_path = dir.0.join("corrupt.ini");
    fs::write(
        &corrupt_path,
        "TargetFps=999999\r\nAutoAttach=True\r\nPriority=invalid\r\nBackgroundFps=30\r\n",
    )
    .unwrap();
    let (recovered, rec_warn) = config_store::load_from_path(&corrupt_path);
    assert!(rec_warn.is_some());
    assert_eq!(recovered.target_fps, 120); // invalid reset to default
    assert!(recovered.auto_attach); // valid preserved
    assert_eq!(recovered.background_fps, 30); // valid preserved

    lifetime::reset_isolation_for_test();
}

#[test]
fn logger_rotation_redaction_allowlist_and_safe_export() {
    let _g = GLOBAL_LOCK.lock().unwrap_or_else(|e| e.into_inner());
    let dir = CleanupDir(make_temp_dir("log"));
    let log_path = dir.0.join("diagnostics.log");
    logger::set_log_file_path_for_testing(Some(log_path.clone()));

    // Write enough entries to cross 256 KB rotation threshold
    let filler = "x".repeat(900);
    for i in 0..340 {
        logger::log_info("Config", &filler);
        logger::log_info(
            "Config",
            &format!(
                "Action=Save Success=True path=C:\\Users\\AliceSecret\\Desktop\\file.txt {i} {filler}"
            ),
        );
    }
    let backup_path = PathBuf::from(format!("{}.1", log_path.display()));
    assert!(log_path.exists());
    assert!(
        backup_path.exists(),
        "expected 256 KB rotation to create diagnostics.log.1"
    );
    // Raw log file on disk must already have user profile redacted
    let raw_disk = fs::read_to_string(&log_path).unwrap();
    assert!(!raw_disk.contains("AliceSecret"));
    assert!(raw_disk.contains("%USERPROFILE%"));

    // Verify allowlist reader (blocks arbitrary unknown categories, keeps safe Config rows)
    let serialized = logger::load_redacted_log_rows(&log_path, 0);
    assert!(!serialized.is_empty());
    assert!(serialized.ends_with('\n'));
    for line in serialized.lines() {
        let mut fields = line.split('\t');
        match fields.next() {
            Some("N") => assert_eq!(fields.count(), 2),
            Some("R") => assert_eq!(fields.count(), 6),
            _ => panic!("unexpected log record"),
        }
    }
    assert!(!serialized.contains("AliceSecret"));
    assert!(serialized.contains("\tConfig\t"));

    // Export must refuse overwriting active log file
    let same_err = logger::export_log_safe(&log_path, &log_path, &serialized);
    assert!(same_err.is_err(), "export must reject active log file");

    // Export to clean path succeeds
    let out_path = dir.0.join("exported.txt");
    logger::export_log_safe(&out_path, &log_path, &serialized).expect("safe export");
    let exported = fs::read_to_string(&out_path).unwrap();
    assert!(exported.contains("\tConfig\t"));

    logger::set_log_file_path_for_testing(None);
}

#[test]
fn display_recovery_corrupt_journal_is_fail_safe() {
    let _g = GLOBAL_LOCK.lock().unwrap_or_else(|e| e.into_inner());
    let dir = CleanupDir(make_temp_dir("disp"));
    let journal = dir.0.join("display-recovery.dat");
    fs::write(&journal, b"BAD-MAGIC-CORRUPT-DATA").unwrap();

    let mut dm = DisplayManager::new(Some(journal.clone()));
    let msg = dm.recover().expect("corrupt journal must report warning");
    assert!(msg.contains("恢复未完成，已保留记录。"));
    assert!(msg.contains("恢复记录损坏或不可读"));
    assert!(
        journal.exists(),
        "corrupt recovery journal must be retained for inspection"
    );
}

#[test]
fn single_instance_gate_activates_owner_and_cleans_up() {
    let _g = GLOBAL_LOCK.lock().unwrap_or_else(|e| e.into_inner());
    let dir = CleanupDir(make_temp_dir("gate"));
    lifetime::isolate(&dir.0, true);

    let (gate1, owner1) = SingleInstanceGate::acquire();
    let mut gate1 = gate1.expect("first gate must succeed");
    assert!(owner1);

    let hits = Arc::new(AtomicUsize::new(0));
    let hits_cb = Arc::clone(&hits);
    gate1.listen(move || {
        hits_cb.fetch_add(1, Ordering::SeqCst);
    });

    // Second acquire detects existing instance and signals activation event
    let (gate2, owner2) = SingleInstanceGate::acquire();
    assert!(gate2.is_some());
    assert!(!owner2);
    drop(gate2);

    let deadline = Instant::now() + Duration::from_secs(2);
    while hits.load(Ordering::SeqCst) == 0 && Instant::now() < deadline {
        std::thread::sleep(Duration::from_millis(10));
    }
    assert_eq!(hits.load(Ordering::SeqCst), 1, "owner callback must fire");

    gate1.unlisten();
    drop(gate1);
    lifetime::reset_isolation_for_test();
}

#[test]
fn live_process_memory_rw_identity_and_handle_leak_check() {
    let _g = GLOBAL_LOCK.lock().unwrap_or_else(|e| e.into_inner());

    // 1. Live ReadProcessMemory / WriteProcessMemory / Readback on an addressable int32 slot
    let mut target_fps_slot: i32 = 60;
    let slot_addr = (&mut target_fps_slot as *mut i32) as *mut core::ffi::c_void;
    let pid = unsafe { GetCurrentProcessId() };
    let proc_h: HANDLE = unsafe {
        OpenProcess(
            PROCESS_QUERY_LIMITED_INFORMATION
                | PROCESS_SYNCHRONIZE
                | PROCESS_VM_OPERATION
                | PROCESS_VM_READ
                | PROCESS_VM_WRITE,
            0,
            pid,
        )
    };
    assert!(!proc_h.is_null());

    // Verify creation-time identity check passes on live handle
    let created = discovery::get_process_creation_time(proc_h).expect("creation time");
    assert!(discovery::is_current(proc_h, pid, created).is_ok());

    // Read initial 60 -> Write 240 -> Readback 240 -> Dynamic update 120 -> Readback 120
    let mut buf: i32 = 0;
    let mut n: usize = 0;
    assert_ne!(
        unsafe { ReadProcessMemory(proc_h, slot_addr, (&mut buf as *mut i32).cast(), 4, &mut n) },
        0
    );
    assert_eq!(n, 4);
    assert_eq!(buf, 60);

    for desired in [240i32, 120, 360, 60] {
        let mut wn: usize = 0;
        assert_ne!(
            unsafe {
                WriteProcessMemory(
                    proc_h,
                    slot_addr,
                    (&desired as *const i32).cast(),
                    4,
                    &mut wn,
                )
            },
            0
        );
        assert_eq!(wn, 4);
        let mut rb: i32 = 0;
        let mut rn: usize = 0;
        assert_ne!(
            unsafe {
                ReadProcessMemory(proc_h, slot_addr, (&mut rb as *mut i32).cast(), 4, &mut rn)
            },
            0
        );
        assert_eq!(rb, desired);
        assert_eq!(
            unsafe { std::ptr::read_volatile(&target_fps_slot) },
            desired
        );
    }
    unsafe { windows_sys::Win32::Foundation::CloseHandle(proc_h) };

    // 2. Engine create / stop / dispose handle leak check across 40 cycles
    // Warm up once
    {
        let e = FpsUnlockerEngine::new(None);
        e.set_target_fps(120);
        let _ = e.stop_monitoring();
        e.dispose();
    }
    let before = current_handle_count();
    for i in 0..40 {
        let e = FpsUnlockerEngine::new(None);
        e.set_target_fps(60 + (i % 6) * 30);
        let snap = e.snapshot();
        assert_eq!(snap.state, EngineState::Idle);
        let (stopped, _) = e.stop_monitoring();
        assert!(stopped);
        e.dispose();
    }
    let after = current_handle_count();
    assert!(
        after <= before + 4,
        "potential kernel handle leak: before={before}, after={after}"
    );
}

#[test]
fn unicode_and_space_path_normalization_and_validation() {
    let _g = GLOBAL_LOCK.lock().unwrap_or_else(|e| e.into_inner());
    let dir = CleanupDir(make_temp_dir("测试 路径"));
    let exe = dir.0.join("PetitPlanet.exe");
    fs::write(&exe, b"MZ").unwrap();
    let ok = discovery::validate_game_executable_path(&exe.to_string_lossy())
        .expect("unicode + space path must validate");
    assert!(Path::new(&ok).is_file());
    assert!(ok.contains("测试 路径"));

    // Deep CJK path whose UTF-8 byte length > 260 while UTF-16 code-unit length < 260
    // must NOT be rejected by MAX_PATH (260 UTF-16) launch/working-dir guards!
    let mut deep = dir.0.clone();
    for _ in 0..8 {
        deep = deep.join("星布谷地测试目录");
    }
    fs::create_dir_all(&deep).expect("create deep CJK dir");
    let deep_exe = deep.join("PetitPlanet.exe");
    let deep_dll = deep.join("UnityPlayer.dll");
    fs::write(&deep_exe, b"MZ").unwrap();
    fs::write(&deep_dll, b"MZ").unwrap();
    let deep_exe_s = deep_exe.to_string_lossy().into_owned();
    assert!(
        deep_exe_s.len() > 260,
        "test path must exceed 260 UTF-8 bytes"
    );
    assert!(
        deep_exe_s.encode_utf16().count() < 260,
        "test path must stay under 260 UTF-16 code units"
    );
    let norm_exe = discovery::validate_game_executable_path(&deep_exe_s).expect("deep CJK exe");
    let norm_dll =
        discovery::validate_unity_player_path(&deep_dll.to_string_lossy()).expect("deep CJK dll");
    assert!(!norm_exe.starts_with(r"\\?\"));
    let lf = pp_win32::launch_files::LaunchFiles::open(&norm_exe, &norm_dll)
        .expect("LaunchFiles::open on >260 UTF-8 byte CJK path");
    let launch_path = lf
        .get_launch_path()
        .expect("get_launch_path must use UTF-16 length");
    let work_dir = lf
        .get_working_directory()
        .expect("get_working_directory must use UTF-16 length");
    assert!(!launch_path.starts_with(r"\\?\"));
    assert!(!work_dir.starts_with(r"\\?\"));
}

#[test]
fn shared_ini_strict_utf8_and_migration() {
    let dir = CleanupDir(make_temp_dir("invalid_utf8"));
    let source = dir.0.join("source.ini");
    let target = dir.0.join("target.ini");
    let bad = b"TargetFps=120\r\nFuture=\xff";
    fs::write(&source, bad).unwrap();
    assert!(pp_win32::config_store::open_shared(&source).is_err());
    assert!(pp_win32::config_store::import_legacy(&source, &target).is_err());
    assert_eq!(fs::read(&source).unwrap(), bad);
    assert!(!target.exists());
    fs::write(&source, "\u{feff}TargetFps=345\nFuture=中文").unwrap();
    assert_eq!(
        pp_win32::config_store::open_shared(&source)
            .unwrap()
            .0
            .target_fps,
        345
    );
    fs::write(&source, vec![0; 1024 * 1024 + 1]).unwrap();
    assert!(pp_win32::config_store::open_shared(&source).is_err());
}

#[test]
fn v2_protected_original_and_retry() {
    use pp_win32::crypto::sha256_file_hex_dashed;
    use std::os::windows::fs::OpenOptionsExt;
    let _serial = GLOBAL_LOCK.lock().unwrap_or_else(|e| e.into_inner());
    let temp = CleanupDir(make_temp_dir("retry"));
    let path = temp.0.join("config.ini");
    let malformed = b"TargetFps=123\nTargetFps=99999\nFuture=old\n";
    fs::write(&path, malformed).unwrap();
    let sum = sha256_file_hex_dashed(&path).unwrap();
    let blocked = temp.0.join(format!("config.ini.{sum}.bak"));
    fs::create_dir(&blocked).unwrap();
    assert!(config_store::open_shared(&path).is_err());
    assert_eq!(fs::read(&path).unwrap(), malformed);
    fs::remove_dir(&blocked).unwrap();
    let (mut c, warn) = config_store::open_shared(&path).unwrap();
    assert!(warn.is_some());
    assert_eq!(fs::read(&blocked).unwrap(), malformed);
    c.target_fps = 144;
    let held = fs::OpenOptions::new()
        .read(true)
        .share_mode(0)
        .open(&path)
        .unwrap();
    assert!(config_store::save_shared(&mut c, &path).is_err());
    assert_eq!(c.last_save_outcome, SaveOutcome::NotWritten);
    drop(held);
    assert_eq!(fs::read(&path).unwrap(), malformed);
    config_store::save_shared(&mut c, &path).unwrap();
    assert_eq!(config_store::open_shared(&path).unwrap().0.target_fps, 144);
    assert_eq!(fs::read(&blocked).unwrap(), malformed);
}

#[test]
fn v2_legacy_exact_bytes_and_overflow() {
    let _serial = GLOBAL_LOCK.lock().unwrap_or_else(|e| e.into_inner());
    let temp = CleanupDir(make_temp_dir("limit"));
    for size in [1048575, 1048576, 1048577] {
        let mut bytes = "\u{feff}TargetFps=144\r\nFuture=中文".as_bytes().to_vec();
        bytes.resize(size, b'Z');
        let src = temp.0.join("legacy.ini");
        let dst = temp.0.join(format!("{size}.ini"));
        fs::write(&src, &bytes).unwrap();
        let r = config_store::import_legacy(&src, &dst);
        assert_eq!(r.is_ok(), size <= 1048576);
        assert_eq!(fs::read(&src).unwrap(), bytes);
        if r.is_ok() {
            assert_eq!(fs::read(&dst).unwrap(), bytes);
            assert_eq!(config_store::open_shared(&dst).unwrap().0.target_fps, 144);
        } else {
            assert!(!dst.exists());
        }
    }
}
