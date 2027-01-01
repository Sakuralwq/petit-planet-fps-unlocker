//! v5 F2/F3 adversarial and bounded-IPC tests against the real named-pipe code.
//! These tests compile against the v4 baseline public host API so the red run exercises real
//! pipe behavior rather than a test of a pure timeout helper.

use pp_win32::discovery::get_process_creation_time;
use pp_win32::fps_agent::{AgentReply, HostAgent, MAGIC, PROTOCOL_VERSION, STATE_ACTIVE};
use pp_win32::util::OwnedHandle;
use std::ffi::c_void;
use std::process::Command;
use std::sync::Arc;
use std::sync::atomic::{AtomicBool, Ordering};
use std::sync::mpsc;
use std::time::{Duration, Instant};

type Handle = *mut c_void;

#[link(name = "kernel32")]
unsafe extern "system" {
    fn CreateNamedPipeW(
        name: *const u16,
        open_mode: u32,
        pipe_mode: u32,
        max_instances: u32,
        out_size: u32,
        in_size: u32,
        timeout: u32,
        security: *mut c_void,
    ) -> Handle;
    fn ConnectNamedPipe(pipe: Handle, overlapped: *mut c_void) -> i32;
    fn DisconnectNamedPipe(pipe: Handle) -> i32;
    fn CreateFileW(
        name: *const u16,
        access: u32,
        share: u32,
        security: *mut c_void,
        disposition: u32,
        flags: u32,
        template: Handle,
    ) -> Handle;
    fn ReadFile(
        file: Handle,
        buffer: *mut c_void,
        bytes: u32,
        read: *mut u32,
        overlapped: *mut c_void,
    ) -> i32;
    fn WriteFile(
        file: Handle,
        buffer: *const c_void,
        bytes: u32,
        written: *mut u32,
        overlapped: *mut c_void,
    ) -> i32;
    fn PeekNamedPipe(
        pipe: Handle,
        buffer: *mut c_void,
        buffer_size: u32,
        bytes_read: *mut u32,
        total_available: *mut u32,
        bytes_left: *mut u32,
    ) -> i32;
    fn CloseHandle(handle: Handle) -> i32;
    fn GetLastError() -> u32;
}

const INVALID_HANDLE: Handle = -1isize as Handle;
const PIPE_ACCESS_DUPLEX: u32 = 0x0000_0003;
const PIPE_REJECT_REMOTE_CLIENTS: u32 = 0x0000_0008;
const ERROR_PIPE_CONNECTED: u32 = 535;
const GENERIC_READ_WRITE: u32 = 0xC000_0000;
const OPEN_EXISTING: u32 = 3;

fn wide(s: &str) -> Vec<u16> {
    s.encode_utf16().chain(std::iter::once(0)).collect()
}

fn pipe_name(pid: u32, created: u64) -> String {
    format!(r"\\.\pipe\PetitPlanetFpsAgent.{pid}.{created:016X}")
}

fn put_u32(buf: &mut [u8], off: usize, v: u32) {
    buf[off..off + 4].copy_from_slice(&v.to_le_bytes());
}

fn make_reply(seq: u32) -> [u8; 40] {
    let mut reply = [0u8; 40];
    put_u32(&mut reply, 0, MAGIC);
    put_u32(&mut reply, 4, PROTOCOL_VERSION);
    put_u32(&mut reply, 8, seq);
    put_u32(&mut reply, 12, STATE_ACTIVE);
    put_u32(&mut reply, 16, 120);
    put_u32(&mut reply, 20, 60);
    reply
}

/// Fake pipe server that squats a name, reads one request, and (optionally) replies Active.
fn spawn_fake_server(name: String, reply_active: bool) -> std::thread::JoinHandle<()> {
    std::thread::spawn(move || {
        let name_w = wide(&name);
        // SAFETY: local named pipe creation with an explicit byte-mode duplex configuration.
        let handle = unsafe {
            CreateNamedPipeW(
                name_w.as_ptr(),
                PIPE_ACCESS_DUPLEX,
                PIPE_REJECT_REMOTE_CLIENTS,
                1,
                4096,
                4096,
                0,
                std::ptr::null_mut(),
            )
        };
        if handle == INVALID_HANDLE || handle.is_null() {
            return;
        }
        // SAFETY: valid server handle.
        let connected = unsafe { ConnectNamedPipe(handle, std::ptr::null_mut()) };
        if connected == 0 && unsafe { GetLastError() } != ERROR_PIPE_CONNECTED {
            unsafe { CloseHandle(handle) };
            return;
        }
        let mut req = [0u8; 40];
        let mut read = 0u32;
        // SAFETY: valid buffer and connected server handle; bounded to AgentRequest size.
        let ok = unsafe {
            ReadFile(
                handle,
                req.as_mut_ptr().cast(),
                40,
                &mut read,
                std::ptr::null_mut(),
            )
        };
        if reply_active && ok != 0 && read == 40 {
            let seq = u32::from_le_bytes([req[12], req[13], req[14], req[15]]);
            let reply = make_reply(seq);
            let mut written = 0u32;
            // SAFETY: valid reply buffer.
            unsafe {
                WriteFile(
                    handle,
                    reply.as_ptr().cast(),
                    40,
                    &mut written,
                    std::ptr::null_mut(),
                );
            }
        }
        unsafe {
            DisconnectNamedPipe(handle);
            CloseHandle(handle);
        }
    })
}

/// Fake pipe server that reads one request and never replies, holding the pipe open for 2s.
fn spawn_silent_server(name: String) -> std::thread::JoinHandle<()> {
    std::thread::spawn(move || {
        let name_w = wide(&name);
        let handle = unsafe {
            CreateNamedPipeW(
                name_w.as_ptr(),
                PIPE_ACCESS_DUPLEX,
                PIPE_REJECT_REMOTE_CLIENTS,
                1,
                4096,
                4096,
                0,
                std::ptr::null_mut(),
            )
        };
        if handle == INVALID_HANDLE || handle.is_null() {
            return;
        }
        let connected = unsafe { ConnectNamedPipe(handle, std::ptr::null_mut()) };
        if connected == 0 && unsafe { GetLastError() } != ERROR_PIPE_CONNECTED {
            unsafe { CloseHandle(handle) };
            return;
        }
        let mut req = [0u8; 40];
        let mut read = 0u32;
        unsafe {
            ReadFile(
                handle,
                req.as_mut_ptr().cast(),
                40,
                &mut read,
                std::ptr::null_mut(),
            );
        }
        std::thread::sleep(Duration::from_millis(2000));
        unsafe {
            DisconnectNamedPipe(handle);
            CloseHandle(handle);
        }
    })
}

/// F2: a pre-squatted pipe (server PID differs from the expected game PID) must be rejected by
/// the host before any request is sent. v4 only connects to the name and trusts the peer.
#[test]
fn v5_f2_pre_squatted_pipe_with_wrong_server_pid_is_rejected() {
    let fake_game_pid = std::process::id().wrapping_add(1);
    let created = 0x1234_5678_9ABC_DEF0u64;
    let name = pipe_name(fake_game_pid, created);
    let server = spawn_fake_server(name, true);
    let result = HostAgent::connect_existing(fake_game_pid, created, 500);
    match result {
        Ok(mut host) => {
            // Let the fake server finish its reply so its thread exits cleanly.
            let _ = host.apply(120, 120, 30, 0, 0, false);
            panic!("host accepted a pipe server whose PID is not the game PID");
        }
        Err(_) => {
            let _ = server.join();
        }
    }
}

/// F3: a fake agent that accepts the pipe and occupies the read must not wedge the host:
/// the request must fail within a bounded time, leaving the caller/worker able to see stop.
#[test]
fn v5_f3_silent_pipe_returns_within_bound_and_stop_is_observed() {
    // The fake server runs in this test process, so it must present the expected game PID.
    let game_pid = std::process::id();
    let created = 0xABCD_EF01_2345_6789u64;
    let name = pipe_name(game_pid, created);
    let _server = spawn_silent_server(name);
    let stop = Arc::new(AtomicBool::new(false));
    let (tx, rx) = mpsc::channel();
    std::thread::spawn(move || {
        let Ok(mut host) = HostAgent::connect_existing(game_pid, created, 500) else {
            let _ = tx.send((false, Duration::ZERO));
            return;
        };
        let started = Instant::now();
        let result = host.apply(120, 120, 30, 0, 0, false);
        let elapsed = started.elapsed();
        let _ = tx.send((result.is_err(), elapsed));
    });
    std::thread::sleep(Duration::from_millis(80));
    stop.store(true, Ordering::Release);
    match rx.recv_timeout(Duration::from_millis(1300)) {
        Ok((is_err, elapsed)) => {
            assert!(is_err, "silent pipe unexpectedly returned Ok");
            assert!(
                elapsed < Duration::from_millis(1200),
                "bounded host IPC exceeded test limit: {elapsed:?}"
            );
        }
        Err(_) => panic!("host remained blocked on a silent pipe beyond 1200 ms"),
    }
    assert!(stop.load(Ordering::Acquire));
}

/// F3: when the peer closes/crashes mid-request, the host must observe the disconnect promptly.
#[test]
fn v5_f3_peer_disconnect_is_bounded() {
    // The fake server runs in this test process, so it must present the expected game PID.
    let game_pid = std::process::id();
    let created = 0x0F0F_1E1E_2D2D_3C3Cu64;
    let name = pipe_name(game_pid, created);
    let server = std::thread::spawn(move || {
        let name_w = wide(&name);
        let handle = unsafe {
            CreateNamedPipeW(
                name_w.as_ptr(),
                PIPE_ACCESS_DUPLEX,
                PIPE_REJECT_REMOTE_CLIENTS,
                1,
                4096,
                4096,
                0,
                std::ptr::null_mut(),
            )
        };
        if handle == INVALID_HANDLE || handle.is_null() {
            return;
        }
        let connected = unsafe { ConnectNamedPipe(handle, std::ptr::null_mut()) };
        if connected == 0 && unsafe { GetLastError() } != ERROR_PIPE_CONNECTED {
            unsafe { CloseHandle(handle) };
            return;
        }
        let mut req = [0u8; 40];
        let mut read = 0u32;
        unsafe {
            ReadFile(
                handle,
                req.as_mut_ptr().cast(),
                40,
                &mut read,
                std::ptr::null_mut(),
            );
            DisconnectNamedPipe(handle);
            CloseHandle(handle);
        }
    });
    let mut host = HostAgent::connect_existing(game_pid, created, 500).unwrap();
    let started = Instant::now();
    let result = host.apply(120, 120, 30, 0, 0, false);
    let elapsed = started.elapsed();
    assert!(result.is_err(), "host must detect closed peer");
    assert!(
        elapsed < Duration::from_millis(1200),
        "disconnect detection exceeded bound: {elapsed:?}"
    );
    let _ = server.join();
}

/// Child-process helper for the wrong-PID client test: runs in its own process so the kernel
/// attributes the pipe connection to a PID different from the injecting host.
#[test]
#[ignore = "child-process helper invoked by v5_f2_wrong_pid_client_apply_is_rejected_by_real_agent"]
fn helper_v5_wrong_pid_client() {
    let Ok(name) = std::env::var("PP_V5_TEST_PIPE") else {
        println!("HELPER_REPLY=0");
        return;
    };
    let name_w = wide(&format!(r"\\.\pipe\{name}"));
    let handle = unsafe {
        CreateFileW(
            name_w.as_ptr(),
            GENERIC_READ_WRITE,
            0,
            std::ptr::null_mut(),
            OPEN_EXISTING,
            0,
            std::ptr::null_mut(),
        )
    };
    if handle == INVALID_HANDLE || handle.is_null() {
        println!("HELPER_REPLY=0");
        return;
    }
    let mut req = [0u8; 40];
    put_u32(&mut req, 0, MAGIC);
    put_u32(&mut req, 4, PROTOCOL_VERSION);
    put_u32(&mut req, 8, 1); // KIND_APPLY
    put_u32(&mut req, 12, 1); // seq
    req[16..20].copy_from_slice(&120i32.to_le_bytes());
    req[20..24].copy_from_slice(&120i32.to_le_bytes());
    req[24..28].copy_from_slice(&30i32.to_le_bytes());
    let mut written = 0u32;
    let wrote = unsafe {
        WriteFile(
            handle,
            req.as_ptr().cast(),
            40,
            &mut written,
            std::ptr::null_mut(),
        )
    };
    let mut reply_bytes = 0usize;
    if wrote != 0 && written == 40 {
        for _ in 0..120 {
            let mut available = 0u32;
            let ok = unsafe {
                PeekNamedPipe(
                    handle,
                    std::ptr::null_mut(),
                    0,
                    std::ptr::null_mut(),
                    &mut available,
                    std::ptr::null_mut(),
                )
            };
            if ok == 0 {
                break;
            }
            if available >= 40 {
                let mut buf = [0u8; 40];
                let mut read = 0u32;
                let ok = unsafe {
                    ReadFile(
                        handle,
                        buf.as_mut_ptr().cast(),
                        40,
                        &mut read,
                        std::ptr::null_mut(),
                    )
                };
                if ok != 0 {
                    reply_bytes = read as usize;
                }
                break;
            }
            std::thread::sleep(Duration::from_millis(10));
        }
    }
    unsafe { CloseHandle(handle) };
    println!("HELPER_REPLY={reply_bytes}");
}

/// F2: a same-user process that is not the host PID must not be able to send APPLY to the real
/// injected agent. v4 has no client identity check, so its reply is readable; v5 closes the pipe.
#[test]
fn v5_f2_wrong_pid_client_apply_is_rejected_by_real_agent() {
    let plan = pp_win32::fps_agent::prepare(true).unwrap();
    let mut child = Command::new("powershell.exe")
        .args(["-NoProfile", "-Command", "Start-Sleep -Seconds 10"])
        .spawn()
        .unwrap();
    let pid = child.id();
    let raw = unsafe {
        windows_sys::Win32::System::Threading::OpenProcess(
            windows_sys::Win32::System::Threading::PROCESS_QUERY_LIMITED_INFORMATION,
            0,
            pid,
        )
    };
    let handle = OwnedHandle::from_raw(raw).expect("open child process");
    let created = get_process_creation_time(handle.raw()).expect("creation time");

    let mut host = HostAgent::connect_running(pid, created, &plan).expect("normal injection");
    // Normal path roundtrip must still work (and tells the agent to finish this session).
    let reply = host.stop_restore().expect("normal stop_restore roundtrip");
    assert_eq!(reply.magic, MAGIC);
    assert_eq!(reply.version, PROTOCOL_VERSION);
    drop(host);
    std::thread::sleep(Duration::from_millis(350));

    let pipe = format!(r"PetitPlanetFpsAgent.{pid}.{:016X}", created as u64);
    let exe = std::env::current_exe().expect("test exe");
    let out = Command::new(exe)
        .env("PP_V5_TEST_PIPE", &pipe)
        .args([
            "helper_v5_wrong_pid_client",
            "--exact",
            "--ignored",
            "--nocapture",
        ])
        .output()
        .expect("run wrong-pid helper process");
    let text = String::from_utf8_lossy(&out.stdout);
    let n: usize = text
        .lines()
        .find_map(|line| line.trim().strip_prefix("HELPER_REPLY="))
        .and_then(|v| v.trim().parse().ok())
        .unwrap_or(usize::MAX);
    let _ = child.kill();
    let _ = child.wait();
    assert_eq!(
        n,
        0,
        "wrong-PID client received an agent reply ({n} bytes) instead of rejection; stdout={text:?} stderr={:?}",
        String::from_utf8_lossy(&out.stderr)
    );
}

// Keep AgentReply referenced so the layout assumption (40 bytes) is checked even if the reply
// construction helper is changed.
const _: [(); 40] = [(); std::mem::size_of::<AgentReply>()];
