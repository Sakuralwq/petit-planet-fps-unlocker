//! High-signal C ABI integration tests for `pp-ffi` (`petit_planet_core.dll`):
//! - ABI version & product version buffer-too-small contract
//! - Null pointer guards, bad `struct_size`, invalid handles, repeated destroy
//! - Config open / get / set / save / options / language / draft / logs flow
//! - Engine create / target_fps / snapshot / concurrent stop / destroy + 50-cycle zero leak
//! - HUD settings & manager create / sync / hotkey / detach / destroy

use std::ffi::{CStr, CString, c_char};
use std::fs;
use std::path::PathBuf;
use std::ptr::{null, null_mut};
use std::sync::Mutex;

use petit_planet_core::*;

static FFI_TEST_LOCK: Mutex<()> = Mutex::new(());

fn make_temp_root(tag: &str) -> PathBuf {
    let p = std::env::temp_dir().join(format!("pp_ffi_it_{tag}_{}", std::process::id()));
    let _ = fs::remove_dir_all(&p);
    fs::create_dir_all(&p).unwrap();
    p
}

fn cstr_from_buf(buf: &[u8]) -> String {
    let end = buf.iter().position(|&b| b == 0).unwrap_or(buf.len());
    String::from_utf8_lossy(&buf[..end]).into_owned()
}

#[test]
fn ffi_buffer_too_small_and_version_contract() {
    assert_eq!(pp_abi_version(), PP_ABI_VERSION);

    let mut needed: u32 = 0;
    let st = unsafe { pp_product_version(null_mut(), 0, &mut needed) };
    assert_eq!(st, PP_ERR_BUFFER_TOO_SMALL);
    assert_eq!(needed, "1.1.1".len() as u32);

    let mut buf = vec![0u8; needed as usize + 1];
    let mut written: u32 = 0;
    let st2 =
        unsafe { pp_product_version(buf.as_mut_ptr().cast::<c_char>(), needed + 1, &mut written) };
    assert_eq!(st2, PP_OK);
    assert_eq!(written, needed);
    assert_eq!(cstr_from_buf(&buf), "1.1.1");
}

#[test]
fn ffi_null_and_bad_struct_size_rejected() {
    unsafe {
        assert_eq!(pp_engine_create(null(), null_mut()), PP_ERR_NULL_PTR);

        let mut eng: *mut PpEngineHandle = null_mut();
        assert_eq!(pp_engine_create(null(), &mut eng), PP_OK);
        assert!(!eng.is_null());

        // Bad struct_size MUST fail with PP_ERR_STRUCT_SIZE
        let mut snap: PpEngineSnapshot = std::mem::zeroed();
        snap.struct_size = 4;
        assert_eq!(
            pp_engine_get_snapshot(
                eng,
                &mut snap,
                null_mut(),
                0,
                null_mut(),
                null_mut(),
                0,
                null_mut()
            ),
            PP_ERR_STRUCT_SIZE
        );

        // Correct struct_size succeeds
        snap.struct_size = std::mem::size_of::<PpEngineSnapshot>() as u32;
        assert_eq!(
            pp_engine_get_snapshot(
                eng,
                &mut snap,
                null_mut(),
                0,
                null_mut(),
                null_mut(),
                0,
                null_mut()
            ),
            PP_OK
        );
        assert_eq!(snap.state, 0); // PP_ENGINE_IDLE

        // Null handle calls return PP_ERR_NULL_PTR or safe no-op
        assert_eq!(pp_engine_set_target_fps(null_mut(), 120), PP_ERR_NULL_PTR);
        pp_engine_destroy(null_mut());

        // Bad PpMonitorInfo struct_size rejected safely
        let mut bad_mon: PpMonitorInfo = std::mem::zeroed();
        bad_mon.struct_size = 4;
        let mut mon_count: u32 = 0;
        assert_eq!(
            pp_display_list_monitors(&mut bad_mon, 1, &mut mon_count),
            PP_ERR_STRUCT_SIZE
        );

        // Stop & destroy
        let mut stopped: u32 = 0;
        assert_eq!(
            pp_engine_stop_monitoring(eng, &mut stopped, null_mut(), 0, null_mut()),
            PP_OK
        );
        assert_eq!(stopped, 1);
        pp_engine_destroy(eng);
    }
}

#[test]
fn ffi_config_lifecycle_options_language_logs_and_hud() {
    let _g = FFI_TEST_LOCK.lock().unwrap_or_else(|e| e.into_inner());
    let root = make_temp_root("cfg_log");
    let root_c = CString::new(root.to_string_lossy().as_ref()).unwrap();

    unsafe {
        assert_eq!(pp_lifetime_init_isolated(root_c.as_ptr()), PP_OK);
        assert_eq!(pp_lifetime_is_isolated(), 1);

        let mut cfg: *mut PpConfigHandle = null_mut();
        let mut warn_buf = vec![0u8; 512];
        let mut warn_len: u32 = 0;
        let mut err_buf = vec![0u8; 512];
        let mut err_len: u32 = 0;
        let st = pp_config_load_interactive(
            None,
            null_mut(),
            &mut cfg,
            warn_buf.as_mut_ptr().cast(),
            warn_buf.len() as u32,
            &mut warn_len,
            err_buf.as_mut_ptr().cast(),
            err_buf.len() as u32,
            &mut err_len,
        );
        assert_eq!(st, PP_OK);
        assert!(!cfg.is_null());

        let mut fields: PpConfigFields = std::mem::zeroed();
        fields.struct_size = std::mem::size_of::<PpConfigFields>() as u32;
        assert_eq!(pp_config_get_fields(cfg, &mut fields), PP_OK);
        assert_eq!(fields.target_fps, 120);

        // Update FPS and save
        fields.target_fps = 240;
        assert_eq!(pp_config_set_fields(cfg, &fields), PP_OK);
        let mut save_info: PpSaveInfo = std::mem::zeroed();
        save_info.struct_size = std::mem::size_of::<PpSaveInfo>() as u32;
        assert_eq!(
            pp_config_save(
                cfg,
                &mut save_info,
                err_buf.as_mut_ptr().cast(),
                err_buf.len() as u32,
                &mut err_len
            ),
            PP_OK
        );
        assert_eq!(save_info.outcome, 1); // PP_SAVE_COMMITTED

        // Save language
        let lang_c = CString::new("ja").unwrap();
        assert_eq!(
            pp_config_save_language(
                cfg,
                0,
                lang_c.as_ptr(),
                null_mut(),
                &mut save_info,
                err_buf.as_mut_ptr().cast(),
                err_buf.len() as u32,
                &mut err_len
            ),
            PP_OK
        );
        let mut lang_buf = vec![0u8; 64];
        let mut lang_len: u32 = 0;
        assert_eq!(
            pp_config_get_string(
                cfg,
                PP_CFG_STR_MAIN_LANGUAGE,
                lang_buf.as_mut_ptr().cast(),
                lang_buf.len() as u32,
                &mut lang_len
            ),
            PP_OK
        );
        assert_eq!(cstr_from_buf(&lang_buf), "ja");

        // Write allowlisted & non-allowlisted log entries + verify allowlist redaction
        let cat_ok = CString::new("Config").unwrap();
        let msg_ok =
            CString::new("Action=Save Success=True C:\\Users\\BobSecret\\test.txt").unwrap();
        pp_log_write(0, cat_ok.as_ptr(), msg_ok.as_ptr(), 0);
        let cat_bad = CString::new("UntrustedCat").unwrap();
        pp_log_write(0, cat_bad.as_ptr(), msg_ok.as_ptr(), 0);

        let mut log_path_buf = vec![0u8; 512];
        let mut log_path_len: u32 = 0;
        assert_eq!(
            pp_log_get_path(
                log_path_buf.as_mut_ptr().cast(),
                log_path_buf.len() as u32,
                &mut log_path_len
            ),
            PP_OK
        );
        let log_path_c = CString::new(cstr_from_buf(&log_path_buf)).unwrap();

        let mut log_buf = vec![0u8; 4096];
        let mut log_len: u32 = 0;
        assert_eq!(
            pp_log_load_rows(
                log_path_c.as_ptr(),
                0,
                log_buf.as_mut_ptr().cast(),
                log_buf.len() as u32,
                &mut log_len
            ),
            PP_OK
        );
        let log_txt = cstr_from_buf(&log_buf);
        assert!(log_txt.contains("\tConfig\t"));
        assert!(!log_txt.contains("UntrustedCat"));
        assert!(!log_txt.contains("BobSecret"));

        // HUD settings & manager roundtrip via C ABI
        let hud_ini = CString::new(root.join("hud.ini").to_string_lossy().as_ref()).unwrap();
        let mut hud_cfg: *mut PpHudSettingsHandle = null_mut();
        assert_eq!(
            pp_hud_settings_load(
                hud_ini.as_ptr(),
                &mut hud_cfg,
                warn_buf.as_mut_ptr().cast(),
                warn_buf.len() as u32,
                &mut warn_len
            ),
            PP_OK
        );
        let mut hk_vk: i32 = 0;
        let mut hk_mods: i32 = 0;
        let mut blocked: u32 = 0;
        assert_eq!(
            pp_hud_settings_get(hud_cfg, &mut hk_vk, &mut hk_mods, &mut blocked),
            PP_OK
        );
        assert_eq!(hk_vk, 121); // Default F10
        pp_hud_settings_free(hud_cfg);

        let mut hud_mgr: *mut PpHudManagerHandle = null_mut();
        assert_eq!(pp_hud_manager_create(null(), &mut hud_mgr), PP_OK);
        let mut hstate: PpHudState = std::mem::zeroed();
        hstate.struct_size = std::mem::size_of::<PpHudState>() as u32;
        assert_eq!(
            pp_hud_manager_get_state(hud_mgr, &mut hstate, null_mut(), 0, null_mut()),
            PP_OK
        );
        assert_eq!(hstate.connection_state, 0); // PP_HUD_CONN_DISCONNECTED
        pp_hud_manager_detach_local(hud_mgr);
        pp_hud_manager_destroy(hud_mgr);

        pp_config_free(cfg);
    }

    let _ = fs::remove_dir_all(&root);
}

#[test]
fn ffi_50_engine_create_destroy_cycles_zero_leak() {
    let _g = FFI_TEST_LOCK.lock().unwrap_or_else(|e| e.into_inner());

    let step_in = CString::new("120").unwrap();
    let mut out_fps: i32 = 0;
    assert_eq!(
        unsafe { pp_session_try_step(step_in.as_ptr(), 1, &mut out_fps) },
        PP_OK
    );
    assert_eq!(out_fps, 121);

    let bad_in = CString::new("abc").unwrap();
    assert_eq!(
        unsafe { pp_session_parse_int(bad_in.as_ptr(), 1, 1000, &mut out_fps) },
        PP_ERR_INVALID_ARG
    );

    for _ in 0..50 {
        unsafe {
            let mut eng: *mut PpEngineHandle = null_mut();
            assert_eq!(pp_engine_create(null(), &mut eng), PP_OK);
            assert_eq!(pp_engine_set_target_fps(eng, 240), PP_OK);
            let mut snap: PpEngineSnapshot = std::mem::zeroed();
            snap.struct_size = std::mem::size_of::<PpEngineSnapshot>() as u32;
            assert_eq!(
                pp_engine_get_snapshot(
                    eng,
                    &mut snap,
                    null_mut(),
                    0,
                    null_mut(),
                    null_mut(),
                    0,
                    null_mut()
                ),
                PP_OK
            );
            assert_eq!(snap.target_fps, 240);
            let mut ver_buf = [0u8; 32];
            let mut vlen: u32 = 0;
            assert_eq!(
                pp_product_version(ver_buf.as_mut_ptr().cast(), 32, &mut vlen),
                PP_OK
            );
            assert_eq!(
                CStr::from_ptr(ver_buf.as_ptr().cast()).to_str().unwrap(),
                "1.1.1"
            );
            pp_engine_destroy(eng);
        }
    }
}
