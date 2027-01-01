//! Opt-in real-game harness (ignored by default). Never runs in CI or ordinary test passes.
//! Usage:
//!   set PP_REAL_GAME_EXE=<full path to PetitPlanet.exe>
//!   set PP_REAL_GAME_MODE=launch|attach
//!   set PP_REAL_GAME_SECONDS=100
//!   set PP_REAL_GAME_LOG=<engine log path>
//!   set PP_REAL_GAME_RESULT=<emitted result path (also required when launched elevated)>
//!   cargo test -p pp-win32 --test real_game_harness -- --ignored --nocapture
use std::io::Write;
use std::sync::atomic::{AtomicU32, Ordering};
use std::sync::{Arc, Mutex};
use std::time::{Duration, Instant};

use pp_core::config::AppConfig;
use pp_core::state::{EngineState, StatusSeverity};
use pp_win32::discovery;
use pp_win32::engine::{EngineEventSink, FpsUnlockerEngine};
use pp_win32::logger;

static RESULT_SEQ: AtomicU32 = AtomicU32::new(0);

fn result_path() -> Option<String> {
    std::env::var("PP_REAL_GAME_RESULT").ok()
}

fn emit(msg: &str) {
    println!("{msg}");
    if let Some(path) = result_path() {
        let seq = RESULT_SEQ.fetch_add(1, Ordering::Relaxed);
        let _ = std::fs::OpenOptions::new()
            .create(true)
            .append(true)
            .open(path)
            .and_then(|mut f| writeln!(f, "[{seq}] {msg}"));
    }
}

#[derive(Default)]
struct Sink {
    events: Mutex<Vec<String>>,
}

impl EngineEventSink for Sink {
    fn on_state_changed(&self, state: EngineState) {
        let line = format!("state={state:?}");
        emit(&line);
        self.events.lock().unwrap().push(line);
    }
    fn on_status_reported(&self, message: &str, severity: StatusSeverity, generation: u64) {
        let line = format!(
            "status={severity:?} gen={generation}: {}",
            message.replace('\n', " | ")
        );
        emit(&line);
        self.events.lock().unwrap().push(line);
    }
    fn on_game_exited(&self) {
        emit("game_exited");
        self.events.lock().unwrap().push("game_exited".into());
    }
}

fn load_config_file() {
    // Elevated test runs may not inherit modified caller environment variables reliably; a
    // per-user temp config file supplies the same options without embedding local paths in source.
    let path = std::env::temp_dir().join("pp-real-game-harness.txt");
    let Ok(text) = std::fs::read_to_string(path) else {
        return;
    };
    for line in text.lines() {
        let Some((k, v)) = line.split_once('=') else {
            continue;
        };
        if k.starts_with("PP_REAL_GAME_") && std::env::var_os(k).is_none() {
            // SAFETY: this ignored harness is single-threaded while loading configuration.
            unsafe { std::env::set_var(k, v.trim()) };
        }
    }
}

fn run_harness() -> Result<(), String> {
    load_config_file();
    let exe =
        std::env::var("PP_REAL_GAME_EXE").map_err(|_| "PP_REAL_GAME_EXE missing".to_string())?;
    let mode = std::env::var("PP_REAL_GAME_MODE").unwrap_or_else(|_| "launch".into());
    let seconds: u64 = std::env::var("PP_REAL_GAME_SECONDS")
        .ok()
        .and_then(|s| s.parse().ok())
        .unwrap_or(100);
    let log_path = std::env::var("PP_REAL_GAME_LOG").unwrap_or_else(|_| {
        std::env::temp_dir()
            .join("pp-real-game.log")
            .to_string_lossy()
            .into_owned()
    });
    let _ = std::fs::remove_file(&log_path);
    logger::set_log_file_path_for_testing(Some(log_path.clone().into()));
    let cfg = AppConfig {
        target_fps: 120,
        fps_agent: true,
        auto_attach: false,
        reduce_background: false,
        auto_close: false,
        window_mode: pp_core::state::WindowMode::Unchanged,
        minimize_on_launch: false,
        minimize_to_tray_on_close: false,
        ..AppConfig::default()
    };

    let sink = Arc::new(Sink::default());
    let engine = FpsUnlockerEngine::new(Some(sink.clone()));
    let embedded = std::env::var("PP_REAL_GAME_EMBEDDED")
        .map(|v| v != "0")
        .unwrap_or(true);
    engine.set_runtime_context("Standard", embedded, false, false);
    engine.set_target_fps(cfg.target_fps);
    let cancel = || false;
    let start = Instant::now();
    if mode == "attach" {
        let candidate = discovery::find_single()
            .ok()
            .flatten()
            .ok_or_else(|| "no running PetitPlanet candidate".to_string())?;
        engine
            .attach(&candidate, &exe, false, None, Some(cfg), &cancel)
            .map_err(|e| format!("attach failed: {e:?}"))?;
        emit(&format!("attach=ok pid={}", candidate.pid));
    } else {
        let v = engine
            .start_launch_attempt(&exe, "", None, Some(cfg), &cancel)
            .map_err(|e| format!("launch failed: {e:?}"))?;
        emit(&format!("launch=ok handed_off={v}"));
    }
    let mut changes = 0usize;
    let mut last_state = EngineState::Idle;
    while start.elapsed() < Duration::from_secs(seconds) {
        std::thread::sleep(Duration::from_millis(500));
        let snap = engine.snapshot();
        if snap.state != last_state {
            last_state = snap.state;
            changes += 1;
            emit(&format!(
                "t={:.1}s state={:?} running={} effective={} target={} pid={}",
                start.elapsed().as_secs_f64(),
                snap.state,
                snap.is_running,
                snap.effective_fps,
                snap.target_fps,
                snap.active_pid
            ));
        }
    }
    let snap = engine.snapshot();
    emit(&format!(
        "FINAL t={:.1}s state={:?} effective={} target={} changes={} events={} log={}",
        start.elapsed().as_secs_f64(),
        snap.state,
        snap.effective_fps,
        snap.target_fps,
        changes,
        sink.events.lock().unwrap().len(),
        log_path
    ));
    let _ = engine.stop_monitoring();
    // Do not close the game: the caller decides whether to keep or terminate it.
    Ok(())
}

#[test]
#[ignore = "requires an installed real game and PP_REAL_GAME_EXE"]
fn real_game_harness() {
    load_config_file();
    if let Some(path) = result_path() {
        let _ = std::fs::remove_file(path);
    }
    let outcome = std::panic::catch_unwind(run_harness);
    let msg = match outcome {
        Ok(Ok(())) => "RESULT=OK".to_string(),
        Ok(Err(e)) => format!("RESULT=ERROR {e}"),
        Err(payload) => {
            let detail = payload
                .downcast_ref::<String>()
                .cloned()
                .or_else(|| payload.downcast_ref::<&str>().map(|s| (*s).to_string()))
                .unwrap_or_else(|| "panic".to_string());
            format!("RESULT=PANIC {detail}")
        }
    };
    emit(&msg);
}
