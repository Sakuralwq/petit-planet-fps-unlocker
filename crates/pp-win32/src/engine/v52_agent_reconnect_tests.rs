//! Stateful agent-session model over a real Windows named pipe, not a canned Active responder.
//! Like pp-fps-agent::serve, disconnect restores 60 and destroys the session. A new connection
//! starts empty; Heartbeat/SetDesired without Apply returns STATE_ERROR. The real HostAgent and
//! the worker's real heartbeat classifier decide whether to retain the agent or fall back.

use super::{AgentBeatDecision, classify_agent_heartbeat};
use crate::fps_agent::{
    HostAgent, KIND_APPLY, KIND_HEARTBEAT, KIND_SET_DESIRED, KIND_STOP_RESTORE, MAGIC,
    PROTOCOL_VERSION, STATE_ACTIVE, STATE_ERROR, STATE_RESTORED,
};
use std::sync::atomic::{AtomicBool, AtomicI32, AtomicU64, Ordering};
use std::sync::{Arc, Mutex, mpsc};
use std::thread::JoinHandle;
use std::time::{Duration, Instant};
use windows_sys::Win32::Foundation::{CloseHandle, HANDLE, INVALID_HANDLE_VALUE};
use windows_sys::Win32::Storage::FileSystem::{PIPE_ACCESS_DUPLEX, ReadFile, WriteFile};
use windows_sys::Win32::System::Pipes::{
    ConnectNamedPipe, CreateNamedPipeW, DisconnectNamedPipe, PIPE_NOWAIT,
    PIPE_REJECT_REMOTE_CLIENTS, PeekNamedPipe,
};

#[derive(Clone, Copy, Debug, PartialEq, Eq)]
enum Fault {
    Timeout,
    Disconnect,
    WrongSequence,
}

#[derive(Clone, Copy, Debug, PartialEq, Eq)]
struct Request {
    kind: u32,
    seq: u32,
    target: i32,
    desired: i32,
    background: i32,
    rva: u32,
    size: u32,
    flags: u32,
}

impl Request {
    fn parse(b: &[u8; 40]) -> Self {
        let u = |i| u32::from_le_bytes(b[i..i + 4].try_into().unwrap());
        assert_eq!((u(0), u(4)), (MAGIC, PROTOCOL_VERSION));
        Self {
            kind: u(8),
            seq: u(12),
            target: u(16) as i32,
            desired: u(20) as i32,
            background: u(24) as i32,
            rva: u(28),
            size: u(32),
            flags: u(36),
        }
    }
}

struct Model {
    created: u64,
    stop: Arc<AtomicBool>,
    thread: Option<JoinHandle<()>>,
    events: Arc<Mutex<Vec<String>>>,
    requests: Arc<Mutex<Vec<(u32, Request)>>>,
    fps: Arc<AtomicI32>,
}

impl Model {
    fn start(fault: Fault, fail_reapply: bool, fault_on_set: bool) -> Self {
        static NEXT: AtomicU64 = AtomicU64::new(0x5200_0000_0000_0001);
        let created = NEXT.fetch_add(1, Ordering::Relaxed);
        let stop = Arc::new(AtomicBool::new(false));
        let events = Arc::new(Mutex::new(Vec::new()));
        let requests = Arc::new(Mutex::new(Vec::new()));
        let fps = Arc::new(AtomicI32::new(60));
        let (quit, trace, seen, value) =
            (stop.clone(), events.clone(), requests.clone(), fps.clone());
        let (ready_tx, ready_rx) = mpsc::channel();
        let thread =
            std::thread::spawn(move || {
                let name = format!(
                    r"\\.\pipe\PetitPlanetFpsAgent.{}.{created:016X}",
                    std::process::id()
                );
                let wide: Vec<_> = name.encode_utf16().chain(Some(0)).collect();
                let pipe = unsafe {
                    CreateNamedPipeW(
                        wide.as_ptr(),
                        PIPE_ACCESS_DUPLEX | 0x0008_0000, // FIRST_PIPE_INSTANCE
                        PIPE_NOWAIT | PIPE_REJECT_REMOTE_CLIENTS,
                        1,
                        4096,
                        4096,
                        0,
                        std::ptr::null(),
                    )
                };
                assert!(pipe != INVALID_HANDLE_VALUE && !pipe.is_null());
                ready_tx.send(()).unwrap();
                let mut connection = 0;
                let mut injected = false;
                while !quit.load(Ordering::Acquire) {
                    let ok = unsafe { ConnectNamedPipe(pipe, std::ptr::null_mut()) };
                    if ok == 0 && crate::util::last_win32_error() != 535 {
                        std::thread::sleep(Duration::from_millis(2));
                        continue;
                    }
                    connection += 1;
                    trace.lock().unwrap().push(format!(
                        "connected={connection} session=None fps={}",
                        value.load(Ordering::Acquire)
                    ));
                    let mut session: Option<Request> = None;
                    while !quit.load(Ordering::Acquire) {
                        // Equivalent to the real agent's periodic Session::tick: only a live
                        // session can reassert the desired value after an external value drift.
                        if let Some(s) = session {
                            value.store(s.desired, Ordering::Release);
                        }
                        let mut available = 0;
                        let ok = unsafe {
                            PeekNamedPipe(
                                pipe,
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
                        if available < 40 {
                            std::thread::sleep(Duration::from_millis(2));
                            continue;
                        }
                        let mut raw = [0u8; 40];
                        let mut n = 0;
                        let ok = unsafe {
                            ReadFile(pipe, raw.as_mut_ptr(), 40, &mut n, std::ptr::null_mut())
                        };
                        assert!(ok != 0 && n == 40);
                        let req = Request::parse(&raw);
                        seen.lock().unwrap().push((connection, req));
                        let trigger = if fault_on_set {
                            req.kind == KIND_SET_DESIRED
                        } else {
                            req.kind == KIND_HEARTBEAT
                        };
                        if !injected && trigger {
                            injected = true;
                            trace
                                .lock()
                                .unwrap()
                                .push(format!("fault={fault:?} seq={}", req.seq));
                            match fault {
                                Fault::Timeout => {
                                    // Host's 500 ms read deadline expires and closes the client.
                                    std::thread::sleep(Duration::from_millis(700));
                                    let _ = reply(pipe, req.seq, STATE_ACTIVE, req.desired);
                                }
                                Fault::WrongSequence => {
                                    let _ = reply(pipe, req.seq + 99, STATE_ACTIVE, req.desired);
                                }
                                Fault::Disconnect => {}
                            }
                            break;
                        }
                        let state = match req.kind {
                            KIND_APPLY if !(fail_reapply && connection > 1) => {
                                assert_eq!(
                                    (req.target, req.rva, req.size, req.flags),
                                    (120, 0x1000, 0x2000, 1)
                                );
                                session = Some(req);
                                value.store(req.desired, Ordering::Release);
                                STATE_ACTIVE
                            }
                            KIND_SET_DESIRED | KIND_HEARTBEAT if session.is_some() => {
                                if req.kind == KIND_SET_DESIRED {
                                    let s = session.as_mut().unwrap();
                                    s.desired = req.desired;
                                    s.background = req.background;
                                    value.store(req.desired, Ordering::Release);
                                }
                                STATE_ACTIVE
                            }
                            KIND_STOP_RESTORE => {
                                session = None;
                                value.store(60, Ordering::Release);
                                STATE_RESTORED
                            }
                            _ => STATE_ERROR,
                        };
                        trace.lock().unwrap().push(format!(
                        "connection={connection} kind={} seq={} session={} state={state} fps={}",
                        req.kind, req.seq, session.is_some(), value.load(Ordering::Acquire)
                    ));
                        if !reply(pipe, req.seq, state, value.load(Ordering::Acquire)) {
                            break;
                        }
                        if req.kind == KIND_STOP_RESTORE {
                            break;
                        }
                    }
                    value.store(60, Ordering::Release);
                    trace
                        .lock()
                        .unwrap()
                        .push(format!("disconnect={connection} restore=60 session=None"));
                    unsafe { DisconnectNamedPipe(pipe) };
                }
                unsafe { CloseHandle(pipe) };
            });
        ready_rx.recv_timeout(Duration::from_secs(3)).unwrap();
        Self {
            created,
            stop,
            thread: Some(thread),
            events,
            requests,
            fps,
        }
    }

    fn host(&self) -> HostAgent {
        HostAgent::connect_existing(std::process::id(), self.created, 3000).unwrap()
    }

    fn dump(&self) {
        for event in self.events.lock().unwrap().iter() {
            println!("MODEL {event}");
        }
        for (connection, req) in self.requests.lock().unwrap().iter() {
            println!("WIRE connection={connection} {req:?}");
        }
    }
}

impl Drop for Model {
    fn drop(&mut self) {
        self.stop.store(true, Ordering::Release);
        self.thread.take().unwrap().join().unwrap();
    }
}

fn reply(pipe: HANDLE, seq: u32, state: u32, effective: i32) -> bool {
    let fields = [
        MAGIC,
        PROTOCOL_VERSION,
        seq,
        state,
        effective as u32,
        60,
        0,
        0,
        0,
        0,
    ];
    let mut raw = [0u8; 40];
    for (i, field) in fields.iter().enumerate() {
        raw[i * 4..i * 4 + 4].copy_from_slice(&field.to_le_bytes());
    }
    let mut n = 0;
    unsafe { WriteFile(pipe, raw.as_ptr(), 40, &mut n, std::ptr::null_mut()) != 0 && n == 40 }
}

fn recover(fault: Fault, changed_before: bool, changed_during_fault: bool) {
    let model = Model::start(fault, false, changed_during_fault);
    let mut host = model.host();
    assert_eq!(
        host.apply(120, 120, 30, 0x1000, 0x2000, true)
            .unwrap()
            .state,
        STATE_ACTIVE
    );
    if changed_before {
        assert_eq!(host.poll(240, 45).unwrap().state, STATE_ACTIVE);
    }
    let mut failures = 0;
    let fault_desired = if changed_before || changed_during_fault {
        240
    } else {
        120
    };
    let fault_bg = if fault_desired == 240 { 45 } else { 30 };
    let started = Instant::now();
    let first = classify_agent_heartbeat(host.poll(fault_desired, fault_bg), &mut failures);
    println!(
        "FAULT decision={first:?} failures={failures} elapsed={:?}",
        started.elapsed()
    );
    assert!(matches!(first, AgentBeatDecision::Retry(_)));
    let desired = if changed_during_fault {
        300
    } else {
        fault_desired
    };
    let bg = if changed_during_fault { 15 } else { fault_bg };
    let mut decisions = Vec::new();
    for _ in 0..2 {
        let decision = classify_agent_heartbeat(host.poll(desired, bg), &mut failures);
        println!("RECOVERY decision={decision:?} failures={failures}");
        decisions.push(decision);
        if matches!(decision, AgentBeatDecision::Fallback(_)) {
            break;
        }
    }
    model.dump();
    assert_eq!(
        decisions,
        vec![AgentBeatDecision::Active, AgentBeatDecision::Active],
        "one transient fault must retain the session, recover Active and never fall back externally"
    );
    assert_eq!(failures, 0);
    assert_eq!(model.fps.load(Ordering::Acquire), desired);
    model.fps.store(60, Ordering::Release);
    std::thread::sleep(Duration::from_millis(50));
    assert_eq!(
        model.fps.load(Ordering::Acquire),
        desired,
        "rebuilt session must maintain the target after drift"
    );
    println!("MAINTAIN drift=60 recovered={desired} session_retained=true external_fallback=false");
    let seen = model.requests.lock().unwrap();
    let next: Vec<_> = seen
        .iter()
        .filter(|(c, _)| *c == 2)
        .map(|(_, r)| *r)
        .collect();
    assert_eq!(next.len(), 2);
    assert_eq!(
        next[0].kind, KIND_APPLY,
        "first request after reconnect must rebuild session"
    );
    assert_eq!(
        (
            next[0].target,
            next[0].desired,
            next[0].background,
            next[0].rva,
            next[0].size,
            next[0].flags
        ),
        (120, desired, bg, 0x1000, 0x2000, 1)
    );
    assert_eq!(next[1].kind, KIND_HEARTBEAT);
    drop(seen);
    assert_eq!(host.stop_restore().unwrap().state, STATE_RESTORED);
}

#[test]
fn v52_h1_timeout_rebuilds_session_and_recovers_active_without_fallback() {
    recover(Fault::Timeout, false, false);
}

#[test]
fn v52_h1_disconnect_replays_successful_setdesired_not_original_apply() {
    recover(Fault::Disconnect, true, false);
}

#[test]
fn v52_h1_failed_setdesired_reconnect_uses_latest_intent() {
    recover(Fault::Disconnect, false, true);
}

#[test]
fn v52_h1_sequence_error_reconnect_rebuilds_session() {
    recover(Fault::WrongSequence, false, false);
}

#[test]
fn v52_h1_reapply_failures_reach_existing_three_failure_fallback() {
    let model = Model::start(Fault::Disconnect, true, false);
    let mut host = model.host();
    assert_eq!(
        host.apply(120, 120, 30, 0x1000, 0x2000, true)
            .unwrap()
            .state,
        STATE_ACTIVE
    );
    let mut failures = 0;
    let mut decisions = Vec::new();
    for _ in 0..3 {
        let decision = classify_agent_heartbeat(host.poll(120, 30), &mut failures);
        println!("THRESHOLD decision={decision:?} failures={failures}");
        decisions.push(decision);
    }
    model.dump();
    assert!(matches!(
        decisions.as_slice(),
        [
            AgentBeatDecision::Retry(_),
            AgentBeatDecision::Retry(299),
            AgentBeatDecision::Fallback(299)
        ]
    ));
    let seen = model.requests.lock().unwrap();
    let replay: Vec<_> = seen
        .iter()
        .filter(|(c, _)| *c == 2)
        .map(|(_, r)| r.kind)
        .collect();
    assert_eq!(
        replay,
        vec![KIND_APPLY, KIND_APPLY],
        "failed re-Apply stays pending but gets no internal/infinite retries"
    );
}

#[test]
fn v52_h1_stop_after_disconnect_never_reapplies() {
    let model = Model::start(Fault::Disconnect, false, false);
    let mut host = model.host();
    assert_eq!(
        host.apply(120, 120, 30, 0x1000, 0x2000, true)
            .unwrap()
            .state,
        STATE_ACTIVE
    );
    assert!(host.poll(120, 30).is_err());
    assert_eq!(host.stop_restore().unwrap().state, STATE_RESTORED);
    model.dump();
    let seen = model.requests.lock().unwrap();
    let next: Vec<_> = seen
        .iter()
        .filter(|(c, _)| *c == 2)
        .map(|(_, r)| r.kind)
        .collect();
    assert_eq!(next, vec![KIND_STOP_RESTORE]);
}

#[test]
fn v52_h1_reconnect_deadline_includes_connect_and_preserves_os_error() {
    let model = Model::start(Fault::Disconnect, false, false);
    let mut host = model.host();
    assert_eq!(
        host.apply(120, 120, 30, 0x1000, 0x2000, true)
            .unwrap()
            .state,
        STATE_ACTIVE
    );
    assert!(host.poll(120, 30).is_err());
    drop(model); // No server: CreateFileW returns ERROR_FILE_NOT_FOUND (2).
    let started = Instant::now();
    let code = host.poll(120, 30).unwrap_err();
    let elapsed = started.elapsed();
    println!(
        "RECONNECT code={code} elapsed={elapsed:?} configured_connect_wait=3000ms request_deadline=500ms"
    );
    assert!(
        elapsed < Duration::from_millis(900),
        "connect must share request deadline: {elapsed:?}"
    );
    assert_eq!(
        code, 2,
        "retain actual reconnect error; do not collapse errors into broken-pipe 109"
    );
}
