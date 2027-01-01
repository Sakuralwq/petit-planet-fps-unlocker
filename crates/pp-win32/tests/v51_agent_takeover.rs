//! v5.1 G1: attaching to a game that still has the v5 agent loaded from a previous host must
//! transfer ownership (re-init the exported init with the new host PID) so Apply/Heartbeat/
//! StopRestore work again. A third-party same-user process must not be able to seize the agent
//! via re-init while the legitimate host is alive.

use pp_win32::discovery::get_process_creation_time;
use pp_win32::fps_agent::{self, HostAgent, RESTORE_VERIFIED, STATE_RESTORED};
use std::ffi::c_void;
use std::fs;
use std::path::{Path, PathBuf};
use std::process::{Child, Command};
use std::time::{Duration, Instant};

struct ChildGuard(Child);

impl Drop for ChildGuard {
    fn drop(&mut self) {
        let _ = self.0.kill();
        let _ = self.0.wait();
    }
}

fn minimal_fake_unity_player() -> Vec<u8> {
    let mut buf = vec![0u8; 0x600];
    buf[0..2].copy_from_slice(b"MZ");
    buf[0x3c..0x40].copy_from_slice(&0x80u32.to_le_bytes());
    let lfanew = 0x80usize;
    buf[lfanew..lfanew + 4].copy_from_slice(b"PE\0\0");
    // COFF header: AMD64, 1 section, optional header size 0xF0, DLL | EXECUTABLE_IMAGE.
    buf[lfanew + 4..lfanew + 6].copy_from_slice(&0x8664u16.to_le_bytes());
    buf[lfanew + 6..lfanew + 8].copy_from_slice(&1u16.to_le_bytes());
    buf[lfanew + 20..lfanew + 22].copy_from_slice(&0xF0u16.to_le_bytes());
    buf[lfanew + 22..lfanew + 24].copy_from_slice(&0x2022u16.to_le_bytes());
    let opt = lfanew + 24;
    buf[opt..opt + 2].copy_from_slice(&0x20Bu16.to_le_bytes());
    buf[opt + 20..opt + 24].copy_from_slice(&0x1000u32.to_le_bytes());
    buf[opt + 24..opt + 32].copy_from_slice(&0x1_8000_0000u64.to_le_bytes());
    buf[opt + 32..opt + 36].copy_from_slice(&0x1000u32.to_le_bytes());
    buf[opt + 36..opt + 40].copy_from_slice(&0x200u32.to_le_bytes());
    buf[opt + 56..opt + 60].copy_from_slice(&0x2000u32.to_le_bytes());
    buf[opt + 60..opt + 64].copy_from_slice(&0x200u32.to_le_bytes());
    buf[opt + 68..opt + 70].copy_from_slice(&3u16.to_le_bytes());
    buf[opt + 70..opt + 72].copy_from_slice(&0x0160u16.to_le_bytes());
    buf[opt + 108..opt + 112].copy_from_slice(&16u32.to_le_bytes());
    let sec = opt + 0xF0;
    buf[sec..sec + 5].copy_from_slice(b".data");
    buf[sec + 8..sec + 12].copy_from_slice(&0x100u32.to_le_bytes());
    buf[sec + 12..sec + 16].copy_from_slice(&0x1000u32.to_le_bytes());
    buf[sec + 16..sec + 20].copy_from_slice(&0x200u32.to_le_bytes());
    buf[sec + 20..sec + 24].copy_from_slice(&0x400u32.to_le_bytes());
    buf[sec + 36..sec + 40].copy_from_slice(&0xC000_0040u32.to_le_bytes());
    buf[0x400..0x404].copy_from_slice(&60i32.to_le_bytes());
    buf
}

fn temp_dir(tag: &str) -> PathBuf {
    let dir = std::env::temp_dir().join(format!("pp-v51-{tag}-{}", std::process::id()));
    let _ = fs::remove_dir_all(&dir);
    fs::create_dir_all(&dir).unwrap();
    dir
}

fn wait_for_file(path: &Path, timeout: Duration) -> bool {
    let start = Instant::now();
    while start.elapsed() < timeout {
        if path.exists() {
            return true;
        }
        std::thread::sleep(Duration::from_millis(20));
    }
    false
}

fn spawn_helper(name: &str, envs: &[(&str, String)]) -> Child {
    let exe = std::env::current_exe().unwrap();
    let mut cmd = Command::new(exe);
    cmd.args([name, "--exact", "--ignored", "--nocapture"]);
    for (k, v) in envs {
        cmd.env(k, v);
    }
    cmd.spawn().expect("spawn helper process")
}

#[link(name = "kernel32")]
unsafe extern "system" {
    fn LoadLibraryW(name: *const u16) -> *mut c_void;
    fn GetModuleHandleW(name: *const u16) -> *mut c_void;
    fn Sleep(ms: u32);
}

#[test]
#[ignore = "child-process helper: fake game process with UnityPlayer.dll loaded"]
fn helper_v51_fake_game() {
    let Ok(dll) = std::env::var("PP_V51_FAKE_DLL") else {
        return;
    };
    let Ok(marker) = std::env::var("PP_V51_READY_FILE") else {
        return;
    };
    let wide: Vec<u16> = dll.encode_utf16().chain(std::iter::once(0)).collect();
    let loaded = unsafe { LoadLibraryW(wide.as_ptr()) };
    let unity_w: Vec<u16> = "UnityPlayer.dll"
        .encode_utf16()
        .chain(std::iter::once(0))
        .collect();
    let module = unsafe { GetModuleHandleW(unity_w.as_ptr()) };
    if loaded.is_null() || module.is_null() {
        fs::write(&marker, "FAILED").unwrap();
        return;
    }
    fs::write(&marker, "READY").unwrap();
    unsafe {
        Sleep(30_000);
    }
}

#[test]
#[ignore = "child-process helper: previous host A injects agent, applies, then exits"]
fn helper_v51_host_a() {
    let game_pid: u32 = std::env::var("PP_V51_GAME_PID").unwrap().parse().unwrap();
    let created: i64 = std::env::var("PP_V51_CREATED").unwrap().parse().unwrap();
    let marker = std::env::var("PP_V51_A_MARKER").unwrap();
    let plan = fps_agent::prepare(true).expect("prepare agent");
    let mut host = match HostAgent::connect_running(game_pid, created, &plan) {
        Ok(h) => h,
        Err(e) => {
            fs::write(&marker, format!("CONNECT_FAIL:{e}")).unwrap();
            return;
        }
    };
    match host.apply(120, 120, 30, 0x1000, 0x2000, false) {
        Ok(reply) if fps_agent::is_active(&reply) => {
            fs::write(&marker, "ACTIVE").unwrap();
        }
        Ok(reply) => {
            fs::write(
                &marker,
                format!("APPLY_BAD:state={} err={}", reply.state, reply.last_error),
            )
            .unwrap();
            return;
        }
        Err(e) => {
            fs::write(&marker, format!("APPLY_ERR:{e}")).unwrap();
            return;
        }
    }
    // Exit without StopRestore: the OS closes the pipe, simulating host A dying/restarting.
    std::process::exit(0);
}

#[test]
#[ignore = "child-process helper: third-party tries to seize agent via re-init"]
fn helper_v51_third_party() {
    let game_pid: u32 = std::env::var("PP_V51_GAME_PID").unwrap().parse().unwrap();
    let created: i64 = std::env::var("PP_V51_CREATED").unwrap().parse().unwrap();
    let marker = std::env::var("PP_V51_C_MARKER").unwrap();
    let Ok(plan) = fps_agent::prepare(true) else {
        fs::write(&marker, "REINIT_OK=0\nAPPLY_OK=0\n").unwrap();
        return;
    };
    match HostAgent::reinit_existing(game_pid, created, 500, &plan) {
        Ok(mut host) => {
            let apply_ok = host
                .apply(120, 120, 30, 0x1000, 0x2000, false)
                .is_ok_and(|r| fps_agent::is_active(&r));
            fs::write(
                &marker,
                format!("REINIT_OK=1\nAPPLY_OK={}\n", i32::from(apply_ok)),
            )
            .unwrap();
        }
        Err(_) => {
            fs::write(&marker, "REINIT_OK=0\nAPPLY_OK=0\n").unwrap();
        }
    }
}

#[test]
fn v51_g1_host_b_reclaims_agent_after_host_a_exit_and_third_party_cannot_seize() {
    let dir = temp_dir("g1");
    let dll_path = dir.join("UnityPlayer.dll");
    fs::write(&dll_path, minimal_fake_unity_player()).unwrap();
    let ready = dir.join("game-ready.txt");
    let game = ChildGuard(spawn_helper(
        "helper_v51_fake_game",
        &[
            ("PP_V51_FAKE_DLL", dll_path.to_string_lossy().into_owned()),
            ("PP_V51_READY_FILE", ready.to_string_lossy().into_owned()),
        ],
    ));
    assert!(
        wait_for_file(&ready, Duration::from_secs(8)),
        "fake game did not initialize"
    );
    let game_pid = game.0.id();
    let raw = unsafe {
        windows_sys::Win32::System::Threading::OpenProcess(
            windows_sys::Win32::System::Threading::PROCESS_QUERY_LIMITED_INFORMATION,
            0,
            game_pid,
        )
    };
    let process = pp_win32::util::OwnedHandle::from_raw(raw).expect("open fake game");
    let created = get_process_creation_time(process.raw()).expect("creation time");

    // Host A injects the agent into the already-running fake game and becomes Active.
    let a_marker = dir.join("host-a.txt");
    let mut host_a = ChildGuard(spawn_helper(
        "helper_v51_host_a",
        &[
            ("PP_V51_GAME_PID", game_pid.to_string()),
            ("PP_V51_CREATED", created.to_string()),
            ("PP_V51_A_MARKER", a_marker.to_string_lossy().into_owned()),
        ],
    ));
    assert!(
        wait_for_file(&a_marker, Duration::from_secs(15)),
        "host A did not finish injection/apply"
    );
    let a_text = fs::read_to_string(&a_marker).unwrap();
    assert_eq!(a_text, "ACTIVE", "host A must be Active before exiting");
    let _ = host_a.0.wait();
    drop(host_a);
    // Let the agent notice the closed pipe, restore the original 60, and recreate its pipe.
    std::thread::sleep(Duration::from_millis(350));

    // Host B (this test process) attaches to the existing agent and takes ownership.
    let plan = fps_agent::prepare(true).expect("prepare agent for host B");
    let mut host_b = match HostAgent::reinit_existing(game_pid, created, 3000, &plan) {
        Ok(h) => h,
        Err(e) => panic!("host B re-init attach failed: {e}"),
    };
    match host_b.apply(120, 120, 30, 0x1000, 0x2000, false) {
        Ok(reply) if fps_agent::is_active(&reply) => assert_eq!(reply.effective_fps, 120),
        Ok(reply) => panic!(
            "host B first Apply not Active: state={} err={}",
            reply.state, reply.last_error
        ),
        Err(e) => panic!("host B first Apply IPC failed: {e}"),
    }
    match host_b.poll(120, 30) {
        Ok(reply) if fps_agent::is_active(&reply) => assert_eq!(reply.effective_fps, 120),
        Ok(reply) => panic!(
            "host B heartbeat not Active: state={} err={}",
            reply.state, reply.last_error
        ),
        Err(e) => panic!("host B heartbeat IPC failed: {e}"),
    }

    // A third-party same-user process tries re-init while host B is still alive: it must fail
    // closed, and host B must remain in control afterwards.
    let c_marker = dir.join("third-party.txt");
    let mut host_c = ChildGuard(spawn_helper(
        "helper_v51_third_party",
        &[
            ("PP_V51_GAME_PID", game_pid.to_string()),
            ("PP_V51_CREATED", created.to_string()),
            ("PP_V51_C_MARKER", c_marker.to_string_lossy().into_owned()),
        ],
    ));
    assert!(
        wait_for_file(&c_marker, Duration::from_secs(15)),
        "third-party helper did not finish"
    );
    let _ = host_c.0.wait();
    drop(host_c);
    let c_text = fs::read_to_string(&c_marker).unwrap();
    assert!(
        c_text.contains("REINIT_OK=0"),
        "third party must not seize re-init while host B is alive: {c_text}"
    );

    // Host B must still own the agent after the failed seizure attempt.
    match host_b.poll(120, 30) {
        Ok(reply) if fps_agent::is_active(&reply) => {}
        other => panic!("host B lost ownership after third-party attempt: {other:?}"),
    }
    match host_b.stop_restore() {
        Ok(reply) => {
            assert_eq!(reply.state, STATE_RESTORED, "state={}", reply.state);
            assert_eq!(reply.restore, RESTORE_VERIFIED, "restore={}", reply.restore);
        }
        Err(e) => panic!("host B StopRestore failed: {e}"),
    }
    drop(host_b);
    drop(game);
    let _ = fs::remove_dir_all(&dir);
}
