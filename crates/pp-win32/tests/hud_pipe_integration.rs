#![cfg(feature = "hud")]
use std::ptr::null_mut;
use std::sync::atomic::{AtomicU32, Ordering};
use std::thread;
use std::time::Duration;

use pp_core::hud_proto::HudConnectionState;
use pp_win32::hud_client::HudSessionManager;
use pp_win32::util::to_wide_null;
use windows_sys::Win32::Foundation::{
    CloseHandle, GENERIC_READ, GENERIC_WRITE, HANDLE, INVALID_HANDLE_VALUE,
};
use windows_sys::Win32::Storage::FileSystem::{CreateFileW, OPEN_EXISTING, ReadFile, WriteFile};
use windows_sys::Win32::System::Pipes::{
    ConnectNamedPipe, CreateNamedPipeW, DisconnectNamedPipe, PIPE_READMODE_BYTE,
    PIPE_REJECT_REMOTE_CLIENTS, PIPE_TYPE_BYTE, PIPE_WAIT,
};

static SEQ: AtomicU32 = AtomicU32::new(1);

fn status_for(pid: u32, created: u64, phase: &str, error: &str) -> String {
    format!(
        "agent=PetitPlanetHudAgent-1.1.2\n\
         session_pid={pid}\n\
         session_created={created}\n\
         phase={phase}\n\
         selfCheck={}\n\
         clientStamp=0x00000000\n\
         clientImageSize=0x0\n\
         gcHandleMode=none\n\
         desired=shown\n\
         observed=shown\n\
         hudTargets=0\n\
         validTargets=0\n\
         zeroAlpha=0\n\
         rewrites=0\n\
         hotkeyVk=121\n\
         hotkeyMods=0\n\
         lastCmd=init\n\
         error={error}\n\
         initTid=1\nlastTid=1\ninvalidated=0\ncleanupCount=0\nupdatedTickMs=1\n\
         END\n",
        if phase == "ready" { "ok" } else { "failed" }
    )
}

fn spawn_server(
    pipe_name: String,
    status: String,
    mode: u32,
) -> thread::JoinHandle<Result<(), String>> {
    thread::spawn(move || {
        let wide = to_wide_null(&pipe_name);
        // SAFETY: named pipe creation with a unique per-test name.
        let raw = unsafe {
            CreateNamedPipeW(
                wide.as_ptr(),
                3, // PIPE_ACCESS_DUPLEX
                PIPE_TYPE_BYTE | PIPE_READMODE_BYTE | PIPE_WAIT | PIPE_REJECT_REMOTE_CLIENTS,
                1,
                4096,
                4096,
                0,
                null_mut(),
            )
        };
        if raw == INVALID_HANDLE_VALUE || raw.is_null() {
            return Err("CreateNamedPipeW failed".into());
        }
        let connected = unsafe { ConnectNamedPipe(raw, null_mut()) };
        if connected == 0 && unsafe { windows_sys::Win32::Foundation::GetLastError() } != 535 {
            unsafe { CloseHandle(raw) };
            return Err("ConnectNamedPipe failed".into());
        }
        let mut buf = [0u8; 256];
        let mut read: u32 = 0;
        // SAFETY: server reads the host STATUS request.
        let ok = unsafe {
            ReadFile(
                raw,
                buf.as_mut_ptr().cast(),
                buf.len() as u32,
                &mut read,
                null_mut(),
            )
        };
        if ok == 0 || read == 0 {
            unsafe {
                DisconnectNamedPipe(raw);
                CloseHandle(raw);
            }
            return Err("ReadFile failed".into());
        }
        match mode {
            0 => {
                let bytes = status.as_bytes();
                let mut written: u32 = 0;
                unsafe {
                    WriteFile(
                        raw,
                        bytes.as_ptr().cast(),
                        bytes.len() as u32,
                        &mut written,
                        null_mut(),
                    );
                }
                thread::sleep(Duration::from_millis(80));
                unsafe {
                    DisconnectNamedPipe(raw);
                    CloseHandle(raw);
                }
            }
            1 => {
                // Abrupt disconnect while the host still believes it is connected.
                unsafe {
                    DisconnectNamedPipe(raw);
                    CloseHandle(raw);
                }
            }
            _ => unsafe {
                CloseHandle(raw);
            },
        }
        Ok(())
    })
}

#[test]
fn v4_host_sees_terminal_unsupported_and_error_reasons_over_real_pipe() {
    for (phase, error, expected_state, expected_reason) in [
        (
            "unsupported",
            "unsupported_game_build",
            HudConnectionState::Unsupported,
            "unsupported_game_build",
        ),
        (
            "error",
            "game_assembly_missing",
            HudConnectionState::Error,
            "game_assembly_missing",
        ),
        (
            "error",
            "pipe_shutdown_timeout",
            HudConnectionState::Error,
            "pipe_shutdown_timeout",
        ),
    ] {
        let pid = std::process::id();
        let created = 123_456_789u64 + u64::from(SEQ.fetch_add(1, Ordering::Relaxed));
        let prefix = format!("pp-v4-hud-test-{}", SEQ.fetch_add(1, Ordering::Relaxed));
        let pipe = format!(r"\\.\pipe\{prefix}.{pid}.{created}");
        let server = spawn_server(pipe, status_for(pid, created, phase, error), 0);
        let manager = HudSessionManager::new(Some(&prefix));
        let key = format!("{pid}/{created}");
        let _ = manager.connect_or_sync(&key, "", 0, 0, false, &|| false);
        let state = manager.state_view();
        assert_eq!(
            state.connection_state, expected_state,
            "phase={phase} error={error}"
        );
        assert!(
            state
                .last_error_key
                .as_deref()
                .is_some_and(|s| s.contains(expected_reason)),
            "reason {expected_reason} missing from {:?}",
            state.last_error_key
        );
        assert!(
            state.last_status.is_some(),
            "terminal snapshot must be retained"
        );
        server.join().unwrap().unwrap();
    }
}

#[test]
fn v4_host_distinguishes_pipe_disconnect_after_connection() {
    let pid = std::process::id();
    let created = 987_654_321u64 + u64::from(SEQ.fetch_add(1, Ordering::Relaxed));
    let prefix = format!(
        "pp-v4-hud-disconnect-{}",
        SEQ.fetch_add(1, Ordering::Relaxed)
    );
    // First a normal ready STATUS response, then the pipe disappears.
    let pipe = format!(r"\\.\pipe\{prefix}.{pid}.{created}");
    let server = spawn_server(pipe, status_for(pid, created, "ready", ""), 0);
    let manager = HudSessionManager::new(Some(&prefix));
    let key = format!("{pid}/{created}");
    let _ = manager.connect_or_sync(&key, "", 0, 0, false, &|| false);
    server.join().unwrap().unwrap();
    // Server has disconnected; refresh must report a distinct disconnect, not Initializing/Ready.
    let _ = manager.refresh_status(&|| false);
    let state = manager.state_view();
    assert_eq!(state.connection_state, HudConnectionState::Disconnected);
    assert!(
        state
            .last_error_key
            .as_deref()
            .is_some_and(|s| s.contains("断开"))
    );
}

#[test]
fn v4_host_pipe_abrupt_disconnect_is_not_silent() {
    let pid = std::process::id();
    let created = 555_555_555u64 + u64::from(SEQ.fetch_add(1, Ordering::Relaxed));
    let prefix = format!("pp-v4-hud-abrupt-{}", SEQ.fetch_add(1, Ordering::Relaxed));
    let pipe = format!(r"\\.\pipe\{prefix}.{pid}.{created}");
    let server = spawn_server(pipe, String::new(), 1);
    let manager = HudSessionManager::new(Some(&prefix));
    let key = format!("{pid}/{created}");
    let _ = manager.connect_or_sync(&key, "", 0, 0, false, &|| false);
    let state = manager.state_view();
    assert!(
        matches!(
            state.connection_state,
            HudConnectionState::Disconnected | HudConnectionState::Error
        ),
        "unexpected state {:?}",
        state.connection_state
    );
    assert!(
        state.last_error_key.is_some(),
        "abrupt pipe failure must be visible"
    );
    server.join().unwrap().unwrap();
}

// Keep unused imports meaningful if a future server test uses client handles directly.
#[allow(dead_code)]
fn open_pipe(name: &str) -> HANDLE {
    let wide = to_wide_null(name);
    unsafe {
        CreateFileW(
            wide.as_ptr(),
            GENERIC_READ | GENERIC_WRITE,
            0,
            null_mut(),
            OPEN_EXISTING,
            0,
            null_mut(),
        )
    }
}
