use crate::config::{AppConfig, MAX_FPS, MIN_FPS};
use crate::trust::permission_hint;
use alloc::format;
use alloc::string::{String, ToString};

#[derive(Debug, Clone, Copy, PartialEq, Eq)]
#[repr(u32)]
pub enum EngineState {
    Idle = 0,
    Launching = 1,
    Initializing = 2,
    Monitoring = 3,
    MonitoringError = 4,
    UserStopped = 5,
    GameExited = 6,
    Disposing = 7,
    Disposed = 8,
}

impl EngineState {
    pub fn from_u32(v: u32) -> Option<Self> {
        match v {
            0 => Some(Self::Idle),
            1 => Some(Self::Launching),
            2 => Some(Self::Initializing),
            3 => Some(Self::Monitoring),
            4 => Some(Self::MonitoringError),
            5 => Some(Self::UserStopped),
            6 => Some(Self::GameExited),
            7 => Some(Self::Disposing),
            8 => Some(Self::Disposed),
            _ => None,
        }
    }
}

#[derive(Debug, Clone, Copy, PartialEq, Eq)]
#[repr(i32)]
pub enum WindowMode {
    Unchanged = 0,
    Windowed = 1,
    Borderless = 2,
    FullWindow = 3,
    Exclusive = 4,
}

impl WindowMode {
    pub fn from_i32(v: i32) -> Option<Self> {
        match v {
            0 => Some(Self::Unchanged),
            1 => Some(Self::Windowed),
            2 => Some(Self::Borderless),
            3 => Some(Self::FullWindow),
            4 => Some(Self::Exclusive),
            _ => None,
        }
    }

    pub fn as_ini_str(self) -> &'static str {
        match self {
            Self::Unchanged => "Unchanged",
            Self::Windowed => "Windowed",
            Self::Borderless => "Borderless",
            Self::FullWindow => "FullWindow",
            Self::Exclusive => "Exclusive",
        }
    }

    pub fn from_ini_str(s: &str) -> Option<Self> {
        if let Ok(n) = s.parse::<i32>() {
            return Self::from_i32(n);
        }
        match s {
            "Unchanged" => Some(Self::Unchanged),
            "Windowed" => Some(Self::Windowed),
            "Borderless" => Some(Self::Borderless),
            "FullWindow" => Some(Self::FullWindow),
            "Exclusive" => Some(Self::Exclusive),
            _ => None,
        }
    }
}

#[derive(Debug, Clone, Copy, PartialEq, Eq)]
#[repr(u32)]
pub enum WindowVisibility {
    Unknown = 0,
    Visible = 1,
    NotVisible = 2,
}

#[derive(Debug, Clone, Copy, PartialEq, Eq)]
#[repr(u32)]
pub enum StatusSeverity {
    Info = 0,
    Warning = 1,
    Error = 2,
}

#[derive(Debug, Clone, Copy, PartialEq, Eq)]
#[repr(u32)]
pub enum ProcessCheckStatus {
    Running = 0,
    Exited = 1,
    CheckFailed = 2,
}

#[derive(Debug, Clone, Copy, PartialEq, Eq)]
#[repr(u32)]
pub enum RunningInstanceCheckResult {
    NotRunning = 0,
    AlreadyRunning = 1,
    CheckFailed = 2,
}

#[derive(Debug, Clone, Copy, PartialEq, Eq)]
#[repr(u32)]
pub enum ModuleState {
    Unknown = 0,
    Found = 1,
    Empty = 2,
    Absent = 3,
    Duplicate = 4,
    Incomplete = 5,
    EnumerationFailed = 6,
    NameFailed = 7,
    InfoFailed = 8,
    Transient = 9,
    AccessDenied = 10,
    IdentityFailed = 11,
    Exited = 12,
    CheckFailed = 13,
    Cancelled = 14,
    Timeout = 15,
}

impl ModuleState {
    pub fn as_str(self) -> &'static str {
        match self {
            Self::Unknown => "Unknown",
            Self::Found => "Found",
            Self::Empty => "Empty",
            Self::Absent => "Absent",
            Self::Duplicate => "Duplicate",
            Self::Incomplete => "Incomplete",
            Self::EnumerationFailed => "EnumerationFailed",
            Self::NameFailed => "NameFailed",
            Self::InfoFailed => "InfoFailed",
            Self::Transient => "Transient",
            Self::AccessDenied => "AccessDenied",
            Self::IdentityFailed => "IdentityFailed",
            Self::Exited => "Exited",
            Self::CheckFailed => "CheckFailed",
            Self::Cancelled => "Cancelled",
            Self::Timeout => "Timeout",
        }
    }
}

#[derive(Debug, Clone, PartialEq, Eq)]
pub struct ModuleResult {
    pub state: ModuleState,
    pub api: String,
    pub error: i32,
    pub base: u64,
    pub size: u32,
}

impl Default for ModuleResult {
    fn default() -> Self {
        Self {
            state: ModuleState::Unknown,
            api: String::new(),
            error: 0,
            base: 0,
            size: 0,
        }
    }
}

impl ModuleResult {
    pub fn fail(mut state: ModuleState, api: impl Into<String>, error: i32) -> Self {
        let api_str = api.into();
        if error == 5 && api_str != "WaitForSingleObject" {
            state = ModuleState::AccessDenied;
        }
        Self {
            state,
            api: api_str,
            error,
            base: 0,
            size: 0,
        }
    }

    pub fn found(base: u64, size: u32, api: impl Into<String>) -> Self {
        let api_str = api.into();
        if base == 0 || size == 0 {
            return Self::fail(ModuleState::Incomplete, api_str, 0);
        }
        Self {
            state: ModuleState::Found,
            api: api_str,
            error: 0,
            base,
            size,
        }
    }

    pub fn code_text(&self) -> String {
        if self.error == 0 && self.state != ModuleState::Found {
            "未知".to_string()
        } else {
            self.error.to_string()
        }
    }

    pub fn message(&self) -> String {
        if self.error == 5 {
            return format!(
                "启动或接管时访问被拒，请核对文件来源和实际权限。\n{} (5)",
                self.api
            );
        }
        let cause = match self.state {
            ModuleState::Absent => "完整枚举未找到 UnityPlayer.dll",
            ModuleState::Duplicate => "发现多个同名模块",
            ModuleState::AccessDenied => "访问被拒绝，无法继续核验",
            ModuleState::Incomplete => "模块枚举不完整",
            ModuleState::IdentityFailed => "映像身份、基址或大小核验失败",
            ModuleState::CheckFailed => "无法确认进程状态",
            ModuleState::Exited => "进程已退出",
            ModuleState::Cancelled => "已取消",
            ModuleState::Timeout => "模块查询超时",
            _ => "无法查询模块",
        };
        format!(
            "监控已停止：{}（{}，错误码 {}）{}",
            cause,
            self.api,
            self.code_text(),
            permission_hint(self.error)
        )
    }

    pub fn format_log(
        &self,
        mode: &str,
        stage: &str,
        ms: i64,
        retry: i32,
        process: &str,
        outcome: &str,
    ) -> String {
        format!(
            "ms={} mode={} stage={} api={} error={} process={} class={} retries={} result={}",
            ms,
            mode,
            stage,
            self.api,
            self.code_text(),
            process,
            self.state.as_str(),
            retry,
            outcome
        )
    }
}

#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub struct Rect {
    pub x: i32,
    pub y: i32,
    pub width: i32,
    pub height: i32,
}

impl Rect {
    pub const fn new(x: i32, y: i32, width: i32, height: i32) -> Self {
        Self {
            x,
            y,
            width,
            height,
        }
    }

    pub const fn from_ltrb(left: i32, top: i32, right: i32, bottom: i32) -> Self {
        Self {
            x: left,
            y: top,
            width: right.saturating_sub(left),
            height: bottom.saturating_sub(top),
        }
    }

    pub const fn left(self) -> i32 {
        self.x
    }
    pub const fn top(self) -> i32 {
        self.y
    }
    pub const fn right(self) -> i64 {
        (self.x as i64) + (self.width as i64)
    }
    pub const fn bottom(self) -> i64 {
        (self.y as i64) + (self.height as i64)
    }

    pub const fn is_valid(self) -> bool {
        self.width > 0
            && self.height > 0
            && self.right() > (self.x as i64)
            && self.bottom() > (self.y as i64)
            && self.right() <= (i32::MAX as i64)
            && self.bottom() <= (i32::MAX as i64)
    }

    pub const fn intersects(self, other: Self) -> bool {
        (self.x as i64) < other.right()
            && (other.x as i64) < self.right()
            && (self.y as i64) < other.bottom()
            && (other.y as i64) < self.bottom()
    }

    pub fn intersect(self, other: Self) -> Self {
        let l = self.x.max(other.x);
        let t = self.y.max(other.y);
        let r = self.right().min(other.right());
        let b = self.bottom().min(other.bottom());
        if r <= (l as i64) || b <= (t as i64) {
            Self::new(0, 0, 0, 0)
        } else {
            Self::new(l, t, (r - l as i64) as i32, (b - t as i64) as i32)
        }
    }

    pub const fn contains_rect(self, inner: Self) -> bool {
        inner.x >= self.x
            && inner.y >= self.y
            && inner.right() <= self.right()
            && inner.bottom() <= self.bottom()
    }

    pub fn fit_centered(work: Self, width: i32, height: i32) -> Self {
        let w = work.width.min(width.max(1));
        let h = work.height.min(height.max(1));
        Self::new(
            work.x + (work.width - w) / 2,
            work.y + (work.height - h) / 2,
            w,
            h,
        )
    }

    pub fn inflate(self, dx: i32, dy: i32) -> Self {
        Self::new(
            self.x.saturating_sub(dx),
            self.y.saturating_sub(dy),
            self.width.saturating_add(dx.saturating_mul(2)),
            self.height.saturating_add(dy.saturating_mul(2)),
        )
    }
}

#[derive(Debug, Clone, Copy, PartialEq, Eq, Default)]
pub struct DisplayMode {
    pub width: i32,
    pub height: i32,
    pub hz: i32,
    pub bits: i32,
    pub flags: i32,
}

impl DisplayMode {
    pub const fn same(self, other: Self) -> bool {
        self.width == other.width
            && self.height == other.height
            && self.hz == other.hz
            && self.bits == other.bits
            && self.flags == other.flags
    }

    pub fn label(self) -> String {
        format!("{} × {} · {} Hz", self.width, self.height, self.hz)
    }
}

#[derive(Debug, Clone, PartialEq, Eq)]
pub struct GameCandidate {
    pub pid: u32,
    pub parent_pid: u32,
    pub created: i64,
}

impl GameCandidate {
    pub fn key(&self) -> String {
        format!("{}/{}", self.pid, self.created)
    }
}

#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub enum DiscoveryDecision {
    Ignore,
    Debounce,
    WaitForModule,
    Timeout,
    Attach,
}

#[derive(Debug, Default)]
pub struct DiscoveryWindow {
    seen: Option<String>,
    handled: Option<String>,
    stopped: Option<String>,
    ticks: i32,
}

impl DiscoveryWindow {
    pub fn observe<F>(&mut self, game: Option<&GameCandidate>, mut ready: F) -> DiscoveryDecision
    where
        F: FnMut(&GameCandidate) -> bool,
    {
        let result = self.begin_observation(game);
        if result == DiscoveryDecision::Attach
            && let Some(g) = game
            && !ready(g)
        {
            return self.wait_for_module(g);
        }
        result
    }

    pub fn begin_observation(&mut self, game: Option<&GameCandidate>) -> DiscoveryDecision {
        let Some(g) = game else {
            self.seen = None;
            return DiscoveryDecision::Ignore;
        };
        if self.is_ignored(g) {
            return DiscoveryDecision::Ignore;
        }
        let k = g.key();
        if self.seen.as_deref() != Some(k.as_str()) {
            self.seen = Some(k);
            self.ticks = 0;
        }
        self.ticks += 1;
        if self.ticks < 3 {
            DiscoveryDecision::Debounce
        } else {
            DiscoveryDecision::Attach
        }
    }

    pub fn wait_for_module(&mut self, game: &GameCandidate) -> DiscoveryDecision {
        if self.ticks < 60 {
            DiscoveryDecision::WaitForModule
        } else {
            self.handled = Some(game.key());
            DiscoveryDecision::Timeout
        }
    }

    pub fn is_ignored(&self, game: &GameCandidate) -> bool {
        let k = game.key();
        self.stopped.as_deref() == Some(k.as_str()) || self.handled.as_deref() == Some(k.as_str())
    }

    pub fn mark_handled(&mut self, game: &GameCandidate) {
        self.handled = Some(game.key());
    }

    pub fn mark_stopped(&mut self, key: Option<String>) {
        self.stopped = key;
    }

    pub fn reset(&mut self, resume: bool) {
        self.seen = None;
        if resume {
            self.handled = None;
            self.stopped = None;
        }
    }
}

/// Strictly parses an unsigned ASCII decimal integer in `[min, max]` with length `<= 10` (matches `UiContract.Integer`).
pub fn parse_strict_int(text: &str, min: i32, max: i32) -> Option<i32> {
    if text.is_empty() || text.len() > 10 {
        return None;
    }
    if !text.bytes().all(|b| b.is_ascii_digit()) {
        return None;
    }
    let val = text.parse::<i32>().ok()?;
    if val >= min && val <= max {
        Some(val)
    } else {
        None
    }
}

/// Matches `SessionCommands.TryStep`: validate raw draft first, step by +1 or -1, clamp at boundary.
pub fn try_step_fps(text: &str, delta: i32) -> Option<i32> {
    if delta != -1 && delta != 1 {
        return None;
    }
    let cur = parse_strict_int(text, MIN_FPS, MAX_FPS)?;
    Some(AppConfig::clamp_fps(cur + delta))
}

#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub enum PollTick {
    None,
    TrackExit,
    Visibility,
    Discover,
}

pub fn next_poll_tick(
    state: EngineState,
    auto_attach: bool,
    paused: bool,
    blocked: bool,
) -> PollTick {
    if state == EngineState::MonitoringError {
        PollTick::TrackExit
    } else if state == EngineState::Monitoring {
        PollTick::Visibility
    } else if auto_attach && !paused && !blocked {
        PollTick::Discover
    } else {
        PollTick::None
    }
}

pub fn resolve_monitor_id_index(
    ids: &[&str],
    primaries: &[bool],
    preferred_id: &str,
) -> Option<usize> {
    if ids.is_empty() {
        return None;
    }
    if preferred_id.is_empty() {
        for (i, &p) in primaries.iter().enumerate() {
            if i < ids.len() && p {
                return Some(i);
            }
        }
        return None;
    }
    ids.iter().position(|&id| id == preferred_id)
}

pub fn interpret_wait_result(wait_result: u32, win32_error: i32) -> (ProcessCheckStatus, i32) {
    const WAIT_OBJECT_0: u32 = 0x0000_0000;
    const WAIT_TIMEOUT: u32 = 0x0000_0102;
    if wait_result == WAIT_OBJECT_0 {
        (ProcessCheckStatus::Exited, 0)
    } else if wait_result == WAIT_TIMEOUT {
        (ProcessCheckStatus::Running, 0)
    } else {
        (ProcessCheckStatus::CheckFailed, win32_error)
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn strict_int_and_step_edges() {
        assert_eq!(parse_strict_int("120", 1, 1000), Some(120));
        assert_eq!(parse_strict_int(" 120", 1, 1000), None);
        assert_eq!(parse_strict_int("+120", 1, 1000), None);
        assert_eq!(parse_strict_int("0", 1, 1000), None);
        assert_eq!(parse_strict_int("1001", 1, 1000), None);
        assert_eq!(try_step_fps("1", -1), Some(1));
        assert_eq!(try_step_fps("1000", 1), Some(1000));
        assert_eq!(try_step_fps("120", 1), Some(121));
        assert_eq!(try_step_fps("abc", 1), None);
        assert_eq!(try_step_fps("120", 2), None);
    }

    #[test]
    fn discovery_window_debounce_and_timeout() {
        let mut w = DiscoveryWindow::default();
        let g = GameCandidate {
            pid: 100,
            parent_pid: 50,
            created: 12345,
        };
        assert_eq!(w.begin_observation(Some(&g)), DiscoveryDecision::Debounce);
        assert_eq!(w.begin_observation(Some(&g)), DiscoveryDecision::Debounce);
        assert_eq!(w.begin_observation(Some(&g)), DiscoveryDecision::Attach);
        assert_eq!(w.wait_for_module(&g), DiscoveryDecision::WaitForModule);
        for _ in 0..56 {
            let _ = w.begin_observation(Some(&g));
            assert_eq!(w.wait_for_module(&g), DiscoveryDecision::WaitForModule);
        }
        let _ = w.begin_observation(Some(&g));
        assert_eq!(w.wait_for_module(&g), DiscoveryDecision::Timeout);
        assert!(w.is_ignored(&g));
        // New process with same PID but different creation time is NOT ignored
        let g2 = GameCandidate {
            pid: 100,
            parent_pid: 50,
            created: 99999,
        };
        assert!(!w.is_ignored(&g2));
    }

    #[test]
    fn wait_result_never_treats_failed_as_exited() {
        assert_eq!(interpret_wait_result(0, 0), (ProcessCheckStatus::Exited, 0));
        assert_eq!(
            interpret_wait_result(0x102, 0),
            (ProcessCheckStatus::Running, 0)
        );
        assert_eq!(
            interpret_wait_result(0xFFFF_FFFF, 6),
            (ProcessCheckStatus::CheckFailed, 6)
        );
    }
}
