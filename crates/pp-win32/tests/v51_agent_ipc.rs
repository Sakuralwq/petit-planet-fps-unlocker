//! v5.1 G3: host IPC timeout must discard the timed-out connection so a late reply can never
//! desynchronize the next request; the next request reconnects under the existing server-PID
//! identity check and receives its own reply.

use pp_win32::fps_agent::{HostAgent, MAGIC, PROTOCOL_VERSION, STATE_ACTIVE};
use std::ffi::c_void;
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
    fn CloseHandle(handle: Handle) -> i32;
    fn GetLastError() -> u32;
}

const INVALID: Handle = -1isize as Handle;
const ERROR_PIPE_CONNECTED: u32 = 535;

fn wide(s: &str) -> Vec<u16> {
    s.encode_utf16().chain(std::iter::once(0)).collect()
}

fn create_pipe(name_w: &[u16]) -> Handle {
    for _ in 0..300 {
        let handle = unsafe {
            CreateNamedPipeW(
                name_w.as_ptr(),
                0x0000_0003,
                0x0000_0008,
                1,
                4096,
                4096,
                0,
                std::ptr::null_mut(),
            )
        };
        if handle != INVALID && !handle.is_null() {
            return handle;
        }
        std::thread::sleep(Duration::from_millis(10));
    }
    std::ptr::null_mut()
}

fn accept(handle: Handle) -> bool {
    let connected = unsafe { ConnectNamedPipe(handle, std::ptr::null_mut()) };
    connected != 0 || unsafe { GetLastError() } == ERROR_PIPE_CONNECTED
}

fn read_request(handle: Handle) -> Option<[u8; 40]> {
    let mut req = [0u8; 40];
    let mut n = 0u32;
    let ok = unsafe {
        ReadFile(
            handle,
            req.as_mut_ptr().cast(),
            40,
            &mut n,
            std::ptr::null_mut(),
        )
    };
    (ok != 0 && n == 40).then_some(req)
}

fn write_reply(handle: Handle, seq: u32, state: u32) -> bool {
    let mut reply = [0u8; 40];
    reply[0..4].copy_from_slice(&MAGIC.to_le_bytes());
    reply[4..8].copy_from_slice(&PROTOCOL_VERSION.to_le_bytes());
    reply[8..12].copy_from_slice(&seq.to_le_bytes());
    reply[12..16].copy_from_slice(&state.to_le_bytes());
    reply[16..20].copy_from_slice(&120i32.to_le_bytes());
    reply[20..24].copy_from_slice(&60i32.to_le_bytes());
    let mut written = 0u32;
    let ok = unsafe {
        WriteFile(
            handle,
            reply.as_ptr().cast(),
            40,
            &mut written,
            std::ptr::null_mut(),
        )
    };
    ok != 0 && written == 40
}

#[test]
fn v51_g3_timed_out_connection_is_closed_and_next_request_gets_its_own_reply() {
    let game_pid = std::process::id();
    let created = 0x5130_0001_0000_0001u64;
    let pipe = format!(r"\\.\pipe\PetitPlanetFpsAgent.{game_pid}.{created:016X}");
    let name_w = wide(&pipe);
    let server = std::thread::spawn(move || {
        // Connection 1: accept request 1, hold it past the 500 ms host deadline, then send a
        // late reply for request 1 and close. If the host wrongly reuses this connection, its
        // next request will read this stale frame.
        let first = create_pipe(&name_w);
        if first.is_null() {
            return;
        }
        if accept(first)
            && let Some(req) = read_request(first)
        {
            let seq1 = u32::from_le_bytes([req[12], req[13], req[14], req[15]]);
            std::thread::sleep(Duration::from_millis(900));
            let _ = write_reply(first, seq1, STATE_ACTIVE);
        }
        unsafe {
            DisconnectNamedPipe(first);
            CloseHandle(first);
        }
        // Connection 2: accept the reconnected host request and answer with its own seq.
        let second = create_pipe(&name_w);
        if second.is_null() {
            return;
        }
        if accept(second)
            && let Some(req) = read_request(second)
        {
            let seq2 = u32::from_le_bytes([req[12], req[13], req[14], req[15]]);
            let _ = write_reply(second, seq2, STATE_ACTIVE);
        }
        unsafe {
            DisconnectNamedPipe(second);
            CloseHandle(second);
        }
    });

    let mut host = HostAgent::connect_existing(game_pid, created, 3000).expect("connect fake");
    let started = Instant::now();
    let first = host.apply(120, 120, 30, 0x1000, 0x2000, false);
    let elapsed = started.elapsed();
    assert!(first.is_err(), "first request must time out, got {first:?}");
    assert!(
        elapsed >= Duration::from_millis(400) && elapsed < Duration::from_millis(1200),
        "timeout bound unexpected: {elapsed:?}"
    );

    let second = host.apply(120, 120, 30, 0x1000, 0x2000, false);
    match second {
        Ok(reply) => {
            assert_eq!(
                reply.seq, 2,
                "must receive request 2's reply, not stale frame 1"
            );
            assert_eq!(reply.state, STATE_ACTIVE);
        }
        Err(e) => panic!("second request after timeout failed (stale-frame desync?): {e}"),
    }
    let _ = server.join();
}
