use super::*;

/// Environment fields reused from existing state only (no new telemetry collection surface).
/// Declared here so the portable retry/trace replay can compile `trace.rs` standalone.
pub struct ProbeEnv {
    pub edition: &'static str,
    pub is_admin: bool,
    pub hud_enabled: bool,
    pub multi_enabled: bool,
    pub unity_version: String,
}

#[derive(Default)]
pub(super) struct Trace {
    id: u32,
    age: Option<i64>,
    queries: u64,
    query_us: u64,
    polls: u64,
    ok: Option<i64>,
    first: Option<i64>,
    verified: Option<(i64, i32, i32, WindowVisibility, bool)>,
    stopped_at: Option<i64>,
    probe_ms: u64,
    pub(super) stopped: bool,
    pub(super) pending_retries: i32,
    #[cfg(test)]
    last_line: String,
}

fn number(n: Option<i64>) -> String {
    n.map_or_else(|| "Unknown".into(), |x| x.to_string())
}

fn process_name(process: ProcessCheckStatus) -> &'static str {
    match process {
        ProcessCheckStatus::Running => "Running",
        ProcessCheckStatus::Exited => "Exited",
        ProcessCheckStatus::CheckFailed => "CheckFailed",
    }
}

impl Trace {
    pub(super) fn new(created: Option<i64>) -> Self {
        static NEXT: AtomicU32 = AtomicU32::new(1);
        let age = created.and_then(|ft| {
            let now = std::time::SystemTime::now()
                .duration_since(std::time::UNIX_EPOCH)
                .ok()?
                .as_millis() as i64;
            let age = now + 11644473600000 - ft / 10000;
            (ft > 0 && (0..1_000_000_000_000).contains(&age)).then_some(age)
        });
        Self {
            id: NEXT.fetch_add(1, Ordering::Relaxed),
            age,
            ..Self::default()
        }
    }

    pub(super) fn query(&mut self, now: i64, us: u64, first_try: bool, found: bool) {
        self.queries += 1;
        self.polls += u64::from(first_try);
        self.query_us += us;
        if found {
            self.ok = Some(now);
        }
    }

    pub(super) fn verified(
        &mut self,
        now: i64,
        target: i32,
        cap: i32,
        vis: WindowVisibility,
        own: bool,
    ) {
        self.verified = Some((now, target, cap, vis, own));
    }

    pub(super) fn add_probe_ms(&mut self, ms: u64) {
        self.probe_ms = self.probe_ms.saturating_add(ms);
    }

    fn fields(&self, now: i64) -> String {
        let (time, target, cap, vis, source) = match self.verified {
            Some((t, fg, v, vis, own)) => (
                Some(t),
                Some(fg as i64),
                Some(v as i64),
                vis,
                if own { "Own" } else { "Observed" },
            ),
            None => (None, None, None, WindowVisibility::Unknown, "Unknown"),
        };
        // gapMs is frozen when result=Stop is emitted: it is exactly lastOkMs -> Stop.
        let gap_now = self.stopped_at.unwrap_or(now);
        format!(
            "session={} ageMs={} queries={} polls={} queryUs={} lastOkMs={} firstFailMs={} gapMs={} verifiedMs={} target={} cap={} visibility={vis:?} source={source} probeMs={}",
            self.id,
            number(self.age.map(|age| age + now)),
            self.queries,
            self.polls,
            self.query_us,
            number(self.ok),
            number(self.first),
            number(self.ok.map(|t| gap_now - t)),
            number(time),
            number(target),
            number(cap),
            self.probe_ms
        )
    }

    pub(super) fn event(&mut self, base: String, now: i64, action: &str) -> String {
        if action != "Revalidate" {
            self.first.get_or_insert(now);
        }
        if action == "Stop" {
            if self.stopped_at.is_none() {
                self.stopped_at = Some(now);
            }
            self.stopped = true;
        }
        let retry = if self.stopped && base.contains(" error=5 ") {
            " retryAllowed=No"
        } else {
            ""
        };
        format!("{base} {}{retry}", self.fields(now))
    }

    pub(super) fn summary(&self, now: i64, retry: bool, display_ok: bool, restore: u32) -> String {
        format!(
            "ms={now} stage=Cleanup result=Summary {} retryAllowed={} display={} restore={}",
            self.fields(now),
            if retry { "Yes" } else { "No" },
            if display_ok { "Clear" } else { "Pending" },
            match restore {
                1 => "Verified",
                2 => "Failed",
                _ => "None",
            }
        )
    }

    /// Emits the single terminal `result=Stop` line for a session. Later failure paths are
    /// suppressed, so retry/query details must be carried by this exact record.
    pub(super) fn stop_line(
        &mut self,
        r: &ModuleResult,
        mode: &str,
        stage: &str,
        now: i64,
        retries: i32,
        process: ProcessCheckStatus,
    ) -> String {
        if self.stopped {
            return String::new();
        }
        let line = self.event(
            r.format_log(mode, stage, now, retries, process_name(process), "Stop"),
            now,
            "Stop",
        );
        logger::log_info("Module", &line);
        self.pending_retries = 0;
        #[cfg(test)]
        {
            self.last_line = line.clone();
        }
        line
    }

    pub(super) fn record(
        &mut self,
        r: &ModuleResult,
        mode: &str,
        stage: &str,
        runtime: &Instant,
        process: ProcessCheckStatus,
    ) {
        let now = runtime.elapsed().as_millis() as i64;
        let retries = self.pending_retries;
        self.stop_line(r, mode, stage, now, retries, process);
    }

    #[cfg(test)]
    pub(super) fn stop_line_at_for_test(
        &mut self,
        r: &ModuleResult,
        mode: &str,
        stage: &str,
        now: i64,
        retries: i32,
        process: ProcessCheckStatus,
    ) -> String {
        if self.stopped {
            return String::new();
        }
        let line = self.event(
            r.format_log(mode, stage, now, retries, process_name(process), "Stop"),
            now,
            "Stop",
        );
        self.last_line = line.clone();
        line
    }

    #[cfg(test)]
    pub(super) fn record_at(
        &mut self,
        r: &ModuleResult,
        mode: &str,
        stage: &str,
        now: i64,
        process: ProcessCheckStatus,
    ) {
        let retries = self.pending_retries;
        self.stop_line_at_for_test(r, mode, stage, now, retries, process);
    }

    #[cfg(test)]
    pub(super) fn last_line_for_test(&self) -> String {
        self.last_line.clone()
    }

    pub(super) fn failure(
        &mut self,
        r: &ModuleResult,
        mode: &str,
        stage: &str,
        runtime: &Instant,
        process: ProcessCheckStatus,
    ) -> String {
        self.record(r, mode, stage, runtime, process);
        self.message(r, process)
    }

    pub(super) fn probe_granted(
        &self,
        mode: &str,
        now: i64,
        event: &str,
        api: &str,
        granted: Result<u32, i32>,
    ) -> String {
        let (error, mask) = match granted {
            Ok(v) => (0, format!("0x{v:08X}")),
            Err(err) => (err, "0x00000000".to_string()),
        };
        format!(
            "ms={now} mode={mode} stage=Probe event={event} api={api} error={error} session={} granted={mask} result=Probe probeMs={}",
            self.id, self.probe_ms
        )
    }

    pub(super) fn probe_api(
        &self,
        mode: &str,
        now: i64,
        event: &str,
        api: &str,
        error: i32,
    ) -> String {
        format!(
            "ms={now} mode={mode} stage=Probe event={event} api={api} error={error} session={} result=Probe probeMs={}",
            self.id, self.probe_ms
        )
    }

    pub(super) fn probe_env(&self, mode: &str, now: i64, env: &ProbeEnv) -> String {
        format!(
            "ms={now} mode={mode} stage=Probe event=Env edition={} admin={} hud={} multi={} UnityVersion={} session={} result=Probe probeMs={}",
            env.edition,
            if env.is_admin { "Yes" } else { "No" },
            if env.hud_enabled { "On" } else { "Off" },
            if env.multi_enabled { "On" } else { "Off" },
            // File version resources may append space-separated build metadata such as
            // "2022.3.43f1 (0)"; keep only the Unity version token so structured logs survive.
            env.unity_version
                .split_whitespace()
                .next()
                .filter(|s| !s.is_empty())
                .unwrap_or("unknown"),
            self.id,
            self.probe_ms
        )
    }

    pub(super) fn probe_verdict(&self, mode: &str, now: i64, verdict: &str) -> String {
        format!(
            "ms={now} mode={mode} stage=Probe event=Verdict verdict={verdict} session={} result=Probe probeMs={}",
            self.id, self.probe_ms
        )
    }

    pub(super) fn message(&self, r: &ModuleResult, process: ProcessCheckStatus) -> String {
        if process == ProcessCheckStatus::Exited {
            return "游戏已退出，等待下次启动。".into();
        }
        let mut msg = if r.error == 5 {
            let fact = if process == ProcessCheckStatus::Running {
                "运行时访问被拒。游戏仍在运行，监控和调帧已停止，无法重试本次会话。"
            } else {
                "运行时访问被拒。进程状态未知，监控和调帧已停止，无法重试本次会话。"
            };
            format!("{fact}\n{} (5)", r.api)
        } else {
            r.message()
        };
        if let Some((_, target, cap, WindowVisibility::NotVisible, true)) = self.verified
            && cap < target
        {
            msg.push_str(&format!(
                "\n上次核验的后台上限为 {cap} FPS，返回前台后可能仍受限。"
            ));
        }
        msg.push_str("\n当前上限无法确认，请检查游戏内帧率设置。");
        msg
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    use pp_core::redact::clean_log_body;
    #[test]
    fn v3_replay_and_cleanup() {
        for now in [85293, 86097, 85622, 1, 45000, 180000] {
            let mut t = Trace::new(None);
            t.query(now - 1, 1, true, true);
            let ok = ModuleResult::found(1, 1, "GetModuleInformation");
            assert_eq!(ok.code_text(), "0");
            let denied =
                ModuleResult::fail(ModuleState::EnumerationFailed, "EnumProcessModulesEx", 5);
            let transient = ModuleResult::fail(ModuleState::Transient, "EnumProcessModulesEx", 24);
            assert!(retry_query(&transient, false, 0, 0));
            assert!(!retry_query(&denied, false, 1, 75));
            assert!(!retry_query(&denied, false, 0, 0));
            t.query(now, 2, true, false);
            let raw = t.event(
                denied.format_log("Launch", "Runtime", now, 0, "Running", "Stop"),
                now,
                "Stop",
            );
            assert!(raw.starts_with(&format!("ms={now} mode=Launch stage=Runtime api=EnumProcessModulesEx error=5 process=Running class=AccessDenied retries=0 result=Stop ")));
            assert_eq!(clean_log_body(&raw), raw);
            println!("{raw}");
            assert!(raw.contains("gapMs=1"));
            assert!(t.stopped);
            let message = t.message(&denied, ProcessCheckStatus::Running);
            assert!(!message.contains("管理员") && !message.contains("后台上限"));
            assert!(
                t.message(&denied, ProcessCheckStatus::CheckFailed)
                    .contains("状态未知")
            );
            assert!(
                !t.message(&denied, ProcessCheckStatus::Exited)
                    .contains("仍在运行")
            );
            for stopped in [true, false] {
                let mut inner = EngineInner::new();
                inner.active_session_id = 2;
                let effective = AtomicI32::new(30);
                let reason = SessionEndReason::MonitoringError.resolve(true, 5, stopped);
                assert!(
                    reason != SessionEndReason::UserStopped && !reason.retryable(true, 5, false)
                );
                assert_eq!(
                    inner.finish_session(1, &effective, reason, true),
                    (false, None, false)
                );
                assert_eq!(effective.load(Ordering::Acquire), 30);
                assert_eq!(
                    inner.finish_session(2, &effective, reason, true),
                    (true, Some(EngineState::MonitoringError), false)
                );
                assert_eq!(effective.load(Ordering::Acquire), 0);
                assert!(inner.retry_meta.is_none());
                let summary = t.summary(now, false, true, 0);
                assert_eq!(clean_log_body(&summary), summary);
                assert!(summary.contains("retryAllowed=No display=Clear restore=None"));
            }
        }
        assert!(
            SessionEndReason::UserStopped.resolve(false, 0, true) == SessionEndReason::UserStopped
        );
        assert_eq!(restore_decision(30, 240, Some(30)), Ok(true));
    }

    #[test]
    fn v4_gap_is_frozen_at_stop_and_terminal_process_is_real() {
        let mut t = Trace::new(None);
        let found = ModuleResult::found(1, 1, "GetModuleInformation");
        t.query(1_000, 1, true, true);
        assert_eq!(
            clean_log_body(&t.summary(85_000, false, true, 0)),
            t.summary(85_000, false, true, 0)
        );
        t.query(85_000, 1, true, true);
        t.event(
            found
                .format_log("Launch", "Runtime", 85_000, 0, "Running", "Revalidate")
                .to_string(),
            85_000,
            "Revalidate",
        );
        t.event(
            ModuleResult::fail(ModuleState::AccessDenied, "EnumProcessModulesEx", 5)
                .format_log("Launch", "Runtime", 86_000, 0, "Running", "Stop")
                .to_string(),
            86_000,
            "Stop",
        );
        let cleanup = t.summary(89_000, false, true, 0);
        assert!(
            cleanup.contains("gapMs=1000"),
            "gap drifted during cleanup: {cleanup}"
        );

        let mut t = Trace::new(None);
        t.query(1_000, 1, true, true);
        let failed = ModuleResult::fail(ModuleState::CheckFailed, "WaitForSingleObject", 6);
        t.record_at(
            &failed,
            "Launch",
            "Runtime",
            86_000,
            ProcessCheckStatus::CheckFailed,
        );
        let line = t.last_line_for_test();
        assert!(
            line.contains("api=WaitForSingleObject error=6 process=CheckFailed class=CheckFailed"),
            "{line}"
        );
        assert!(
            line.contains("class=CheckFailed retries=0 result=Stop "),
            "{line}"
        );
        assert_eq!(clean_log_body(&line), line);
    }

    #[test]
    fn v4_probe_env_and_granted_lines_survive_cleaner() {
        let t = Trace::new(None);
        for edition in ["Standard", "Lite"] {
            for admin in [true, false] {
                for hud in [true, false] {
                    for multi in [true, false] {
                        let env = ProbeEnv {
                            edition,
                            is_admin: admin,
                            hud_enabled: hud,
                            multi_enabled: multi,
                            unity_version: "2022.3.43f1 (0)".to_string(),
                        };
                        let line = t.probe_env("Launch", 196, &env);
                        assert!(line.contains("UnityVersion=2022.3.43f1 session="), "{line}");
                        assert_eq!(clean_log_body(&line), line, "{line}");
                        let granted = t.probe_granted(
                            "Launch",
                            196,
                            "Baseline",
                            "NtQueryObject",
                            Ok(0x001F_FFFF),
                        );
                        assert_eq!(clean_log_body(&granted), granted, "{granted}");
                        let denied =
                            t.probe_api("Launch", 196, "OldHandle", "EnumProcessModulesEx", 5);
                        assert_eq!(clean_log_body(&denied), denied, "{denied}");
                    }
                }
            }
        }
    }

    #[test]
    fn v3_cap_ownership() {
        let denied = ModuleResult::fail(ModuleState::AccessDenied, "EnumProcessModulesEx", 5);
        let other = Trace::new(None);
        for fg in [20, 30, 240, 1000] {
            for cap in [1, 20, 30, 240, 1000] {
                for vis in [
                    WindowVisibility::Visible,
                    WindowVisibility::Unknown,
                    WindowVisibility::NotVisible,
                ] {
                    for own in [false, true] {
                        let mut t = Trace::new(None);
                        t.verified(10, fg, cap, vis, own);
                        let msg = t.message(&denied, ProcessCheckStatus::Running);
                        assert_eq!(
                            msg.contains(&format!("后台上限为 {cap} FPS")),
                            own && vis == WindowVisibility::NotVisible && cap < fg
                        );
                        let line = t.summary(11, false, false, 0);
                        assert_eq!(clean_log_body(&line), line);
                        t.verified(12, fg, fg, WindowVisibility::Visible, true);
                        for x in [&t, &other] {
                            assert!(
                                !x.message(&denied, ProcessCheckStatus::Running)
                                    .contains("后台上限")
                            );
                        }
                    }
                }
            }
        }
    }
}
