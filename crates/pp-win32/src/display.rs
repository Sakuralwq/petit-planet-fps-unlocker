use std::fs::{self, OpenOptions};
use std::io::{Cursor, Read, Write};
use std::os::windows::fs::OpenOptionsExt;
use std::path::PathBuf;
use std::ptr::{null, null_mut};

use pp_core::config::AppConfig;
use pp_core::state::{DisplayMode, Rect, WindowMode};
use windows_sys::Win32::Foundation::{HANDLE, HWND, LPARAM, RECT, SetLastError};
use windows_sys::Win32::Graphics::Gdi::{
    CDS_FULLSCREEN, CDS_TEST, ChangeDisplaySettingsExW, DEVMODEW, DISP_CHANGE_SUCCESSFUL,
    DISPLAY_DEVICEW, DM_DISPLAYFREQUENCY, DM_PELSHEIGHT, DM_PELSWIDTH, ENUM_CURRENT_SETTINGS,
    EnumDisplayDevicesW, EnumDisplayMonitors, EnumDisplaySettingsW, GetMonitorInfoW, HDC, HMONITOR,
    MONITOR_DEFAULTTONEAREST, MONITORINFOEXW, MonitorFromWindow,
};
use windows_sys::Win32::System::Threading::{
    ABOVE_NORMAL_PRIORITY_CLASS, BELOW_NORMAL_PRIORITY_CLASS, GetPriorityClass,
    NORMAL_PRIORITY_CLASS, OpenProcess, PROCESS_QUERY_LIMITED_INFORMATION, PROCESS_SET_INFORMATION,
    PROCESS_SYNCHRONIZE, SetPriorityClass, WaitForSingleObject,
};
use windows_sys::Win32::UI::HiDpi::{AdjustWindowRectExForDpi, GetDpiForWindow};
use windows_sys::Win32::UI::WindowsAndMessaging::{
    EnumWindows, GW_OWNER, GWL_EXSTYLE, GWL_STYLE, GetForegroundWindow, GetWindow, GetWindowLongW,
    GetWindowPlacement, GetWindowRect, GetWindowThreadProcessId, IsIconic, IsWindowVisible,
    SW_SHOWMINNOACTIVE, SW_SHOWNOACTIVATE, SWP_FRAMECHANGED, SWP_NOACTIVATE, SWP_NOZORDER,
    SetWindowLongW, SetWindowPlacement, SetWindowPos, WINDOWPLACEMENT,
};

use crate::discovery;
use crate::lifetime;
use crate::logger;
use crate::util::{
    OwnedHandle, from_wide_nul, last_win32_error, move_file_no_overwrite, random_hex_id,
    redact_sensitive_paths, to_wide_null,
};

const DISCONNECTED_MSG: &str = "原显示器已断开，请重新连接原屏后重开工具。";
const CHANGED_MODE_MSG: &str =
    "显示模式已更改，保留当前桌面。请核对显示设置，确认后再恢复原模式并重开工具。";

#[derive(Debug, Clone)]
pub struct MonitorScreen {
    pub device_name: String,
    pub primary: bool,
    pub bounds: Rect,
    pub working_area: Rect,
}

#[derive(Debug, Clone)]
pub struct MonitorTarget {
    pub id: String,
    pub label: String,
    pub screen: MonitorScreen,
    pub current: DisplayMode,
}

impl MonitorTarget {
    pub fn display_label(&self) -> String {
        format!(
            "{} {}{}{}",
            self.label,
            self.screen.device_name,
            if self.screen.primary {
                "（主） "
            } else {
                " "
            },
            self.current.label()
        )
    }
}

fn monitor_screen_from_hmonitor(hmon: HMONITOR) -> Option<MonitorScreen> {
    if hmon.is_null() {
        return None;
    }
    // SAFETY: `MONITORINFOEXW` is POD with `cbSize` set.
    let mut info: MONITORINFOEXW = unsafe { std::mem::zeroed() };
    info.monitorInfo.cbSize = std::mem::size_of::<MONITORINFOEXW>() as u32;
    if unsafe { GetMonitorInfoW(hmon, &mut info.monitorInfo) } == 0 {
        return None;
    }
    let m = info.monitorInfo.rcMonitor;
    let w = info.monitorInfo.rcWork;
    Some(MonitorScreen {
        device_name: from_wide_nul(&info.szDevice),
        primary: (info.monitorInfo.dwFlags & 1) != 0,
        bounds: Rect::from_ltrb(m.left, m.top, m.right, m.bottom),
        working_area: Rect::from_ltrb(w.left, w.top, w.right, w.bottom),
    })
}

pub fn all_screens() -> Vec<MonitorScreen> {
    unsafe extern "system" fn enum_proc(
        hmon: HMONITOR,
        _hdc: HDC,
        _rect: *mut RECT,
        data: LPARAM,
    ) -> i32 {
        // SAFETY: `data` points to `Vec<MonitorScreen>` on caller stack during `EnumDisplayMonitors`.
        let list = unsafe { &mut *(data as *mut Vec<MonitorScreen>) };
        if let Some(s) = monitor_screen_from_hmonitor(hmon) {
            list.push(s);
        }
        1
    }
    let mut list = Vec::new();
    // SAFETY: Callback writes only into `list` while `EnumDisplayMonitors` runs synchronously.
    unsafe {
        EnumDisplayMonitors(
            null_mut(),
            null(),
            Some(enum_proc),
            (&mut list as *mut Vec<MonitorScreen>) as LPARAM,
        );
    }
    list
}

pub fn primary_screen() -> MonitorScreen {
    let all = all_screens();
    if let Some(p) = all.iter().find(|s| s.primary) {
        return p.clone();
    }
    all.into_iter().next().unwrap_or(MonitorScreen {
        device_name: String::new(),
        primary: true,
        bounds: Rect::new(0, 0, 0, 0),
        working_area: Rect::new(0, 0, 0, 0),
    })
}

pub fn screen_from_hwnd(hwnd: HWND) -> MonitorScreen {
    // SAFETY: `MonitorFromWindow` returns nearest monitor handle or null.
    let hmon = unsafe { MonitorFromWindow(hwnd, MONITOR_DEFAULTTONEAREST) };
    monitor_screen_from_hmonitor(hmon).unwrap_or_else(primary_screen)
}

fn devmode_to_mode(dm: &DEVMODEW) -> DisplayMode {
    // SAFETY: `dmDisplayFlags` is the active union field for display DEVMODEW.
    let flags = unsafe { dm.Anonymous2.dmDisplayFlags as i32 };
    DisplayMode {
        width: dm.dmPelsWidth as i32,
        height: dm.dmPelsHeight as i32,
        hz: dm.dmDisplayFrequency as i32,
        bits: dm.dmBitsPerPel as i32,
        flags,
    }
}

fn enum_display_mode(device_name: &str, mode_num: u32) -> Option<DEVMODEW> {
    let dev_w = to_wide_null(device_name);
    // SAFETY: `DEVMODEW` is POD with `dmSize` initialized.
    let mut dm: DEVMODEW = unsafe { std::mem::zeroed() };
    dm.dmSize = std::mem::size_of::<DEVMODEW>() as u16;
    if unsafe { EnumDisplaySettingsW(dev_w.as_ptr(), mode_num, &mut dm) } == 0 {
        None
    } else {
        Some(dm)
    }
}

pub fn monitors() -> Vec<MonitorTarget> {
    let mut list = Vec::new();
    for screen in all_screens() {
        let Some(dm) = enum_display_mode(&screen.device_name, ENUM_CURRENT_SETTINGS) else {
            continue;
        };
        let dev_w = to_wide_null(&screen.device_name);
        // SAFETY: `DISPLAY_DEVICEW` is POD with `cb` initialized.
        let mut device: DISPLAY_DEVICEW = unsafe { std::mem::zeroed() };
        device.cb = std::mem::size_of::<DISPLAY_DEVICEW>() as u32;
        let known = unsafe { EnumDisplayDevicesW(dev_w.as_ptr(), 0, &mut device, 1) } != 0;
        let label = if known {
            from_wide_nul(&device.DeviceString)
        } else {
            "显示器".to_string()
        };
        let dev_id = if known {
            let s = from_wide_nul(&device.DeviceID);
            if s.is_empty() {
                screen.device_name.clone()
            } else {
                s
            }
        } else {
            screen.device_name.clone()
        };
        list.push(MonitorTarget {
            id: dev_id,
            label,
            screen,
            current: devmode_to_mode(&dm),
        });
    }
    list
}

pub fn find_monitor(id: &str) -> Option<MonitorTarget> {
    monitors().into_iter().find(|m| {
        if id.is_empty() {
            m.screen.primary
        } else {
            m.id == id
        }
    })
}

pub fn modes(monitor: &MonitorTarget) -> Vec<DisplayMode> {
    let mut list = Vec::new();
    for index in 0..65536u32 {
        let Some(dm) = enum_display_mode(&monitor.screen.device_name, index) else {
            break;
        };
        let mode = devmode_to_mode(&dm);
        if mode.width >= 640
            && mode.height >= 480
            && mode.hz > 1
            && mode.bits == 32
            && (mode.flags & 2) == 0
            && !list.iter().any(|m: &DisplayMode| m.same(mode))
        {
            list.push(mode);
        }
    }
    list
}

#[allow(clippy::too_many_arguments)]
pub fn apply_options_to_config(
    config: &mut AppConfig,
    monitor_id: Option<&str>,
    mode: i32,
    custom: bool,
    width: i32,
    height: i32,
    hz: i32,
    desktop: bool,
    priority: i32,
    auto_close: bool,
    reduce_bg: bool,
    background_fps: i32,
) -> Result<(), String> {
    let Some(win_mode) = WindowMode::from_i32(mode) else {
        return Err("设置超出允许范围。".to_string());
    };
    if !(-1..=1).contains(&priority)
        || !(640..=32768).contains(&width)
        || !(480..=32768).contains(&height)
        || !(2..=2000).contains(&hz)
        || !AppConfig::is_valid_fps(background_fps)
    {
        return Err("设置超出允许范围。".to_string());
    }
    let Some(mon_id) = monitor_id else {
        return Err("显示器已断开，请重新打开设置并选择。".to_string());
    };
    let Some(monitor) = find_monitor(mon_id) else {
        return Err("显示器已断开，请重新打开设置并选择。".to_string());
    };
    if custom
        && !modes(&monitor)
            .iter()
            .any(|m| m.width == width && m.height == height && m.hz == hz)
    {
        return Err("不支持此显示模式，请检查尺寸和刷新率。".to_string());
    }
    if custom
        && !desktop
        && (win_mode == WindowMode::Unchanged || win_mode == WindowMode::FullWindow)
    {
        return Err("请选择窗口或独占模式，或允许临时切换系统显示模式。".to_string());
    }
    config.window_mode = win_mode;
    config.monitor_id = monitor.id;
    config.custom_mode = custom;
    config.change_desktop = custom && desktop;
    config.width = width;
    config.height = height;
    config.refresh = hz;
    config.priority = priority;
    config.auto_close = auto_close;
    config.reduce_background = reduce_bg;
    config.background_fps = background_fps;
    Ok(())
}

pub fn launch_arguments(config: &AppConfig) -> Result<String, String> {
    if config.custom_mode || config.window_mode != WindowMode::Unchanged {
        let Some(monitor) = find_monitor(&config.monitor_id) else {
            return Err("目标显示器已断开。".to_string());
        };
        if config.custom_mode
            && !modes(&monitor).iter().any(|m| {
                m.width == config.width && m.height == config.height && m.hz == config.refresh
            })
        {
            return Err("不支持指定的显示模式。".to_string());
        }
    }
    if config.window_mode == WindowMode::Unchanged {
        return Ok(String::new());
    }
    let mut args = if config.window_mode == WindowMode::Exclusive {
        " -screen-fullscreen 1 -window-mode exclusive".to_string()
    } else {
        " -screen-fullscreen 0".to_string()
    };
    if config.window_mode == WindowMode::Exclusive && !config.monitor_id.is_empty() {
        let idx = monitors()
            .iter()
            .position(|m| m.id == config.monitor_id)
            .ok_or_else(|| "目标显示器已断开。".to_string())?;
        args.push_str(&format!(" -monitor {}", idx + 1));
    }
    if config.custom_mode {
        args.push_str(&format!(
            " -screen-width {} -screen-height {}",
            config.width, config.height
        ));
    }
    Ok(args)
}

pub fn is_foreground(pid: u32) -> bool {
    // SAFETY: `GetForegroundWindow` and `GetWindowThreadProcessId` are read-only UI queries.
    unsafe {
        let fg = GetForegroundWindow();
        if fg.is_null() {
            return false;
        }
        let mut owner: u32 = 0;
        GetWindowThreadProcessId(fg, &mut owner) != 0 && owner == pid && IsIconic(fg) == 0
    }
}

pub fn is_iconic_hwnd(hwnd: HWND) -> bool {
    // SAFETY: Win32 window state query.
    unsafe { IsIconic(hwnd) != 0 }
}

pub fn read_style(hwnd: HWND, index: i32) -> Result<i32, i32> {
    // SAFETY: Clear LastError before `GetWindowLongW` per Win32 docs.
    unsafe {
        SetLastError(0);
        let val = GetWindowLongW(hwnd, index);
        let err = last_win32_error();
        if val == 0 && err != 0 {
            Err(err)
        } else {
            Ok(val)
        }
    }
}

fn set_style(hwnd: HWND, index: i32, value: i32) -> Result<(), String> {
    // SAFETY: Clear LastError before `SetWindowLongW`.
    unsafe {
        SetLastError(0);
        let prev = SetWindowLongW(hwnd, index, value);
        let err = last_win32_error();
        if prev == 0 && err != 0 {
            return Err(format!("SetWindowLongW 失败 (Win32={err})。"));
        }
    }
    Ok(())
}

/// Finds the primary top-level visible unowned window belonging to `process_id` with verified `start` time.
pub fn game_window(process_id: u32, start: i64) -> HWND {
    // SAFETY: Open process with limited query rights to confirm creation time.
    let raw = unsafe { OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION, 0, process_id) };
    let Some(proc_h) = OwnedHandle::from_raw(raw) else {
        return null_mut();
    };
    if discovery::get_process_creation_time(proc_h.raw()).ok() != Some(start) {
        return null_mut();
    }

    struct FindCtx {
        pid: u32,
        found: HWND,
    }
    unsafe extern "system" fn visit(hwnd: HWND, lparam: LPARAM) -> i32 {
        let ctx = unsafe { &mut *(lparam as *mut FindCtx) };
        let mut owner_pid: u32 = 0;
        unsafe {
            if GetWindowThreadProcessId(hwnd, &mut owner_pid) == 0 || owner_pid != ctx.pid {
                return 1;
            }
            if GetWindow(hwnd, GW_OWNER).is_null() && IsWindowVisible(hwnd) != 0 {
                ctx.found = hwnd;
                return 0;
            }
        }
        1
    }

    let mut ctx = FindCtx {
        pid: process_id,
        found: null_mut(),
    };
    // SAFETY: `ctx` lives on the stack for the synchronous `EnumWindows` traversal.
    unsafe {
        EnumWindows(Some(visit), (&mut ctx as *mut FindCtx) as LPARAM);
    }
    ctx.found
}

pub fn recovery_journal_path() -> PathBuf {
    lifetime::local_app_data_dir()
        .unwrap_or_else(|_| lifetime::exe_dir())
        .join("display-recovery.dat")
}

// === C# BinaryWriter / BinaryReader 7-bit-length UTF-8 string compatibility ===
fn write_7bit_string(buf: &mut Vec<u8>, s: &str) {
    let bytes = s.as_bytes();
    let mut len = bytes.len();
    while len >= 0x80 {
        buf.push(((len & 0x7F) | 0x80) as u8);
        len >>= 7;
    }
    buf.push(len as u8);
    buf.extend_from_slice(bytes);
}

fn read_7bit_string(cur: &mut Cursor<&[u8]>) -> Result<String, ()> {
    let mut len: usize = 0;
    let mut shift = 0u32;
    loop {
        if shift >= 35 {
            return Err(());
        }
        let mut b = [0u8; 1];
        cur.read_exact(&mut b).map_err(|_| ())?;
        len |= ((b[0] & 0x7F) as usize) << shift;
        if (b[0] & 0x80) == 0 {
            break;
        }
        shift += 7;
    }
    if len > 4096 {
        return Err(());
    }
    let mut bytes = vec![0u8; len];
    cur.read_exact(&mut bytes).map_err(|_| ())?;
    String::from_utf8(bytes).map_err(|_| ())
}

fn write_mode_bin(buf: &mut Vec<u8>, m: DisplayMode) {
    buf.extend_from_slice(&m.width.to_le_bytes());
    buf.extend_from_slice(&m.height.to_le_bytes());
    buf.extend_from_slice(&m.hz.to_le_bytes());
    buf.extend_from_slice(&m.bits.to_le_bytes());
    buf.extend_from_slice(&m.flags.to_le_bytes());
}

fn read_mode_bin(cur: &mut Cursor<&[u8]>) -> Result<DisplayMode, ()> {
    let mut b = [0u8; 20];
    cur.read_exact(&mut b).map_err(|_| ())?;
    Ok(DisplayMode {
        width: i32::from_le_bytes(b[0..4].try_into().unwrap()),
        height: i32::from_le_bytes(b[4..8].try_into().unwrap()),
        hz: i32::from_le_bytes(b[8..12].try_into().unwrap()),
        bits: i32::from_le_bytes(b[12..16].try_into().unwrap()),
        flags: i32::from_le_bytes(b[16..20].try_into().unwrap()),
    })
}

pub struct DisplayManager {
    journal: PathBuf,
    pid: u32,
    original_priority: u32,
    requested_priority: u32,
    priority_handle: Option<OwnedHandle>,
    created: i64,
    window: HWND,
    style: i32,
    extended: i32,
    new_style: i32,
    new_extended: i32,
    original: Rect,
    applied: Rect,
    original_normal: RECT,
    applied_normal: RECT,
    monitor_id: String,
    original_monitor: String,
    before: DisplayMode,
    requested: DisplayMode,
    change_mode: bool,
    pending: bool,
    fullscreen: bool,
    disconnected: bool,
    last_work_area: Rect,
    last_bounds: Rect,
    next_topology_check: i64,
    pub last_apply_priority_failed: bool,
}

// SAFETY: `DisplayManager` is owned exclusively by a single monitoring worker thread at a time.
unsafe impl Send for DisplayManager {}

impl DisplayManager {
    pub fn new(journal_path: Option<PathBuf>) -> Self {
        Self {
            journal: journal_path.unwrap_or_else(recovery_journal_path),
            pid: 0,
            original_priority: 0,
            requested_priority: 0,
            priority_handle: None,
            created: 0,
            window: null_mut(),
            style: 0,
            extended: 0,
            new_style: 0,
            new_extended: 0,
            original: Rect::new(0, 0, 0, 0),
            applied: Rect::new(0, 0, 0, 0),
            original_normal: RECT {
                left: 0,
                top: 0,
                right: 0,
                bottom: 0,
            },
            applied_normal: RECT {
                left: 0,
                top: 0,
                right: 0,
                bottom: 0,
            },
            monitor_id: String::new(),
            original_monitor: String::new(),
            before: DisplayMode::default(),
            requested: DisplayMode::default(),
            change_mode: false,
            pending: false,
            fullscreen: false,
            disconnected: false,
            last_work_area: Rect::new(0, 0, 0, 0),
            last_bounds: Rect::new(0, 0, 0, 0),
            next_topology_check: 0,
            last_apply_priority_failed: false,
        }
    }

    fn persist(&mut self) -> Result<(), String> {
        if let Some(dir) = self.journal.parent() {
            fs::create_dir_all(dir).map_err(|e| e.to_string())?;
        }
        let temp = PathBuf::from(format!("{}.{}", self.journal.display(), random_hex_id(32)));
        let mut buf = Vec::with_capacity(256);
        write_7bit_string(&mut buf, "PP-display-1");
        buf.extend_from_slice(&self.pid.to_le_bytes());
        buf.extend_from_slice(&self.created.to_le_bytes());
        write_7bit_string(&mut buf, &self.monitor_id);
        buf.push(u8::from(self.change_mode));
        write_mode_bin(&mut buf, self.before);
        write_mode_bin(&mut buf, self.requested);
        write_7bit_string(&mut buf, &self.original_monitor);
        buf.extend_from_slice(&(self.window as isize as i64).to_le_bytes());
        buf.extend_from_slice(&self.original_priority.to_le_bytes());
        buf.extend_from_slice(&self.requested_priority.to_le_bytes());
        buf.extend_from_slice(&self.style.to_le_bytes());
        buf.extend_from_slice(&self.extended.to_le_bytes());
        buf.extend_from_slice(&self.new_style.to_le_bytes());
        buf.extend_from_slice(&self.new_extended.to_le_bytes());
        for b in [self.original, self.applied] {
            buf.extend_from_slice(&b.x.to_le_bytes());
            buf.extend_from_slice(&b.y.to_le_bytes());
            buf.extend_from_slice(&b.width.to_le_bytes());
            buf.extend_from_slice(&b.height.to_le_bytes());
        }

        let res = (|| -> Result<(), String> {
            let mut f = OpenOptions::new()
                .create_new(true)
                .write(true)
                .share_mode(0)
                .open(&temp)
                .map_err(|e| e.to_string())?;
            f.write_all(&buf).map_err(|e| e.to_string())?;
            f.sync_all().map_err(|e| e.to_string())?;
            drop(f);
            move_file_no_overwrite(&temp, &self.journal).map_err(|e| e.to_string())?;
            self.pending = true;
            Ok(())
        })();
        let _ = fs::remove_file(&temp);
        res
    }

    fn test_mode(monitor: &MonitorTarget, mode: DisplayMode) -> Result<DEVMODEW, String> {
        let mut matched_dm = None;
        for index in 0..65536u32 {
            let Some(dm) = enum_display_mode(&monitor.screen.device_name, index) else {
                break;
            };
            if devmode_to_mode(&dm).same(mode) {
                matched_dm = Some(dm);
                break;
            }
        }
        let mut native =
            matched_dm.ok_or_else(|| "目标显示器不支持该分辨率或刷新率。".to_string())?;
        native.dmFields = DM_PELSWIDTH | DM_PELSHEIGHT | DM_DISPLAYFREQUENCY;
        let dev_w = to_wide_null(&monitor.screen.device_name);
        // SAFETY: `CDS_TEST` validates mode without modifying desktop.
        if unsafe {
            ChangeDisplaySettingsExW(dev_w.as_ptr(), &native, null_mut(), CDS_TEST, null_mut())
        } != DISP_CHANGE_SUCCESSFUL
        {
            return Err("Windows 显示模式预检失败。".to_string());
        }
        Ok(native)
    }

    fn change_mode(monitor: &MonitorTarget, mode: DisplayMode) -> Result<(), String> {
        let native = Self::test_mode(monitor, mode)?;
        let dev_w = to_wide_null(&monitor.screen.device_name);
        // SAFETY: Validated `DEVMODEW` applied with `CDS_FULLSCREEN` (temporary).
        if unsafe {
            ChangeDisplaySettingsExW(
                dev_w.as_ptr(),
                &native,
                null_mut(),
                CDS_FULLSCREEN,
                null_mut(),
            )
        } != DISP_CHANGE_SUCCESSFUL
        {
            return Err("Windows 拒绝切换临时显示模式。".to_string());
        }
        let cur = enum_display_mode(&monitor.screen.device_name, ENUM_CURRENT_SETTINGS)
            .map(|dm| devmode_to_mode(&dm));
        if cur != Some(mode) {
            return Err("Windows 显示模式回读失败。".to_string());
        }
        Ok(())
    }

    fn restore_mode(&self) -> Result<(), String> {
        if !self.change_mode {
            return Ok(());
        }
        let Some(monitor) = find_monitor(&self.monitor_id) else {
            return Err(DISCONNECTED_MSG.to_string());
        };
        if monitor.current.same(self.before) {
            return Ok(());
        }
        if !monitor.current.same(self.requested) {
            return Err(CHANGED_MODE_MSG.to_string());
        }
        Self::change_mode(&monitor, self.before)
    }

    pub fn recover(&mut self) -> Option<String> {
        if matches!(self.journal.try_exists(), Ok(false)) {
            return None;
        }
        let mut guidance =
            r"恢复记录损坏或不可读。请备份 %LOCALAPPDATA%\PetitPlanetFpsUnlocker\display-recovery.dat 并反馈。"
                .to_string();
        let res = (|| -> Result<(), String> {
            let mut bytes = Vec::new();
            fs::File::open(&self.journal)
                .and_then(|f| f.take(16385).read_to_end(&mut bytes))
                .map_err(|e| e.to_string())?;
            if bytes.len() > 16384 {
                return Err("corrupt".to_string());
            }
            let mut cur = Cursor::new(bytes.as_slice());
            let magic = read_7bit_string(&mut cur).map_err(|_| "corrupt".to_string())?;
            if magic != "PP-display-1" {
                return Err("corrupt".to_string());
            }
            let mut b4 = [0u8; 4];
            let mut b8 = [0u8; 8];
            let mut b1 = [0u8; 1];
            cur.read_exact(&mut b4).map_err(|_| "corrupt".to_string())?;
            self.pid = u32::from_le_bytes(b4);
            cur.read_exact(&mut b8).map_err(|_| "corrupt".to_string())?;
            self.created = i64::from_le_bytes(b8);
            self.monitor_id = read_7bit_string(&mut cur).map_err(|_| "corrupt".to_string())?;
            cur.read_exact(&mut b1).map_err(|_| "corrupt".to_string())?;
            self.change_mode = b1[0] != 0;
            self.before = read_mode_bin(&mut cur).map_err(|_| "corrupt".to_string())?;
            self.requested = read_mode_bin(&mut cur).map_err(|_| "corrupt".to_string())?;
            let _orig_mon = read_7bit_string(&mut cur).map_err(|_| "corrupt".to_string())?;
            let rem = bytes.len().saturating_sub(cur.position() as usize);
            if self.pid == 0 || self.created <= 0 || self.monitor_id.is_empty() || rem != 64 {
                return Err("corrupt".to_string());
            }

            guidance = "旧游戏仍在运行或无法确认已退出，请退出旧游戏后重开工具。".to_string();
            // SAFETY: Check if old process is still running.
            let raw = unsafe {
                OpenProcess(
                    PROCESS_QUERY_LIMITED_INFORMATION | PROCESS_SYNCHRONIZE,
                    0,
                    self.pid,
                )
            };
            if let Some(h) = OwnedHandle::from_raw(raw) {
                let start = discovery::get_process_creation_time(h.raw())
                    .map_err(|_| "无法确认旧会话。".to_string())?;
                if start == self.created && unsafe { WaitForSingleObject(h.raw(), 0) } != 0 {
                    return Err("旧游戏仍在运行或无法确认退出，请退出游戏后重试恢复。".to_string());
                }
            } else if last_win32_error() != 87 {
                return Err("无法确认旧进程是否退出。".to_string());
            }

            guidance = "请核对原显示器、显示模式及记录访问权限后重开工具。".to_string();
            self.restore_mode()?;
            fs::remove_file(&self.journal).map_err(|e| e.to_string())?;
            Ok(())
        })();

        match res {
            Ok(()) => Some("已清理上次会话并核对原显示配置。".to_string()),
            Err(err) => {
                if err == DISCONNECTED_MSG || err == CHANGED_MODE_MSG {
                    guidance = err;
                }
                Some(format!(
                    "恢复未完成，已保留记录。{guidance}\n记录未解决前，显示、窗口或优先级调整可能无法应用。帧率监控状态请查看当前会话。"
                ))
            }
        }
    }

    fn owns_window(&self) -> bool {
        if self.window.is_null() {
            return false;
        }
        let mut owner: u32 = 0;
        // SAFETY: Read-only window owner PID check.
        unsafe { GetWindowThreadProcessId(self.window, &mut owner) != 0 && owner == self.pid }
    }

    fn placement_of_window(&self) -> Result<WINDOWPLACEMENT, String> {
        // SAFETY: `WINDOWPLACEMENT` is POD with `length` initialized.
        let mut wp: WINDOWPLACEMENT = unsafe { std::mem::zeroed() };
        wp.length = std::mem::size_of::<WINDOWPLACEMENT>() as u32;
        if !self.owns_window() || unsafe { GetWindowPlacement(self.window, &mut wp) } == 0 {
            return Err("无法确认窗口的还原位置。".to_string());
        }
        Ok(wp)
    }

    fn position(&self, bounds: Rect) -> Result<(), String> {
        // SAFETY: Moves/resizes game window without activating or changing Z-order.
        if unsafe {
            SetWindowPos(
                self.window,
                null_mut(),
                bounds.x,
                bounds.y,
                bounds.width,
                bounds.height,
                SWP_NOZORDER | SWP_NOACTIVATE | SWP_FRAMECHANGED,
            )
        } == 0
        {
            return Err(format!(
                "SetWindowPos 失败 (Win32={})。",
                last_win32_error()
            ));
        }
        Ok(())
    }

    fn get_window_rect(&self) -> Result<Rect, String> {
        let mut r = RECT {
            left: 0,
            top: 0,
            right: 0,
            bottom: 0,
        };
        // SAFETY: Valid `RECT` out pointer.
        if unsafe { GetWindowRect(self.window, &mut r) } == 0 {
            return Err(format!(
                "GetWindowRect 失败 (Win32={})。",
                last_win32_error()
            ));
        }
        Ok(Rect::from_ltrb(r.left, r.top, r.right, r.bottom))
    }

    fn restore_style(&self, index: i32, previous: i32, desired: i32) -> Result<(), String> {
        let changed = previous ^ desired;
        if changed == 0 {
            return Ok(());
        }
        let current = read_style(self.window, index)
            .map_err(|e| format!("读取窗口样式失败 (Win32={e})。"))?;
        let restored = (current & !changed) | (previous & changed);
        if current != restored {
            set_style(self.window, index, restored)?;
        }
        let after = read_style(self.window, index)
            .map_err(|e| format!("回读窗口样式失败 (Win32={e})。"))?;
        if ((after ^ previous) & changed) != 0 {
            return Err("窗口样式恢复回读不一致。".to_string());
        }
        Ok(())
    }

    fn restore_position(&self) -> Result<(), String> {
        if is_iconic_hwnd(self.window) {
            let mut current = self.placement_of_window()?;
            let cur_norm = Rect::from_ltrb(
                current.rcNormalPosition.left,
                current.rcNormalPosition.top,
                current.rcNormalPosition.right,
                current.rcNormalPosition.bottom,
            );
            let app_norm = Rect::from_ltrb(
                self.applied_normal.left,
                self.applied_normal.top,
                self.applied_normal.right,
                self.applied_normal.bottom,
            );
            let orig_norm = Rect::from_ltrb(
                self.original_normal.left,
                self.original_normal.top,
                self.original_normal.right,
                self.original_normal.bottom,
            );
            if cur_norm == app_norm && cur_norm != orig_norm {
                let st = read_style(self.window, GWL_STYLE).unwrap_or(0);
                if (st & 0x1000_0000) == 0 {
                    return Err("窗口已隐藏，无法安全恢复其还原位置。".to_string());
                }
                current.rcNormalPosition = self.original_normal;
                let restore_res = (|| -> Result<(), String> {
                    current.showCmd = SW_SHOWNOACTIVATE as u32;
                    if unsafe { SetWindowPlacement(self.window, &current) } == 0 {
                        return Err("SetWindowPlacement 失败。".to_string());
                    }
                    let check = self.placement_of_window()?;
                    let chk_rect = Rect::from_ltrb(
                        check.rcNormalPosition.left,
                        check.rcNormalPosition.top,
                        check.rcNormalPosition.right,
                        check.rcNormalPosition.bottom,
                    );
                    if chk_rect != orig_norm
                        && unsafe { SetWindowPlacement(self.window, &current) } == 0
                    {
                        return Err("SetWindowPlacement 重试失败。".to_string());
                    }
                    let check2 = self.placement_of_window()?;
                    let chk_rect2 = Rect::from_ltrb(
                        check2.rcNormalPosition.left,
                        check2.rcNormalPosition.top,
                        check2.rcNormalPosition.right,
                        check2.rcNormalPosition.bottom,
                    );
                    if chk_rect2 != orig_norm {
                        return Err("窗口未接受原始尺寸。".to_string());
                    }
                    Ok(())
                })();
                current.showCmd = SW_SHOWMINNOACTIVE as u32;
                let remin_ok = !self.owns_window()
                    || unsafe { SetWindowPlacement(self.window, &current) } != 0;
                restore_res?;
                if !remin_ok {
                    return Err("重新最小化窗口失败。".to_string());
                }
            }
            let after = self.placement_of_window()?;
            let after_norm = Rect::from_ltrb(
                after.rcNormalPosition.left,
                after.rcNormalPosition.top,
                after.rcNormalPosition.right,
                after.rcNormalPosition.bottom,
            );
            let want_norm = Rect::from_ltrb(
                current.rcNormalPosition.left,
                current.rcNormalPosition.top,
                current.rcNormalPosition.right,
                current.rcNormalPosition.bottom,
            );
            if !is_iconic_hwnd(self.window) || after_norm != want_norm {
                return Err("最小化窗口的还原位置回读不一致。".to_string());
            }
            return Ok(());
        }

        let current_rect = self.get_window_rect()?;
        let mut restore = if current_rect == self.applied {
            self.original
        } else {
            current_rect
        };
        if !all_screens().iter().any(|s| s.bounds.intersects(restore)) {
            restore =
                Rect::fit_centered(primary_screen().working_area, restore.width, restore.height);
        }
        self.position(restore)?;
        let actual = self.get_window_rect()?;
        if actual != restore {
            return Err("恢复窗口位置后回读不一致。".to_string());
        }
        Ok(())
    }

    pub fn apply(
        &mut self,
        config: &AppConfig,
        process_id: u32,
        start: i64,
        handle: HANDLE,
        hwnd: HWND,
        attached: bool,
    ) -> Result<String, String> {
        self.last_apply_priority_failed = false;
        if discovery::is_current(handle, process_id, start).is_err() {
            return Err("游戏进程已变化。".to_string());
        }
        self.pid = process_id;
        self.created = start;
        let Some(monitor) = find_monitor(&config.monitor_id) else {
            return Err("目标显示器已断开，请重新选择。".to_string());
        };
        self.monitor_id = monitor.id.clone();
        self.before = monitor.current;
        self.requested = monitor.current;
        if config.custom_mode {
            let Some(found) = modes(&monitor).into_iter().find(|m| {
                m.width == config.width && m.height == config.height && m.hz == config.refresh
            }) else {
                return Err("显示器不支持选定模式。".to_string());
            };
            self.requested = found;
        }
        self.change_mode =
            config.custom_mode && config.change_desktop && !self.requested.same(self.before);
        if self.change_mode && !modes(&monitor).iter().any(|m| m.same(self.before)) {
            return Err("原始模式无法可靠恢复。".to_string());
        }
        if config.window_mode == WindowMode::Exclusive && attached {
            return Err("接管时无法请求原生独占全屏。".to_string());
        }
        self.original_priority = if config.priority == 0 {
            0
        } else {
            // SAFETY: Read-only priority class query on valid handle.
            unsafe { GetPriorityClass(handle) }
        };
        self.requested_priority = match config.priority {
            1 => ABOVE_NORMAL_PRIORITY_CLASS,
            -1 => BELOW_NORMAL_PRIORITY_CLASS,
            _ => NORMAL_PRIORITY_CLASS,
        };
        self.original_monitor.clear();

        if config.window_mode != WindowMode::Unchanged
            && config.window_mode != WindowMode::Exclusive
        {
            self.window = hwnd;
            if !self.owns_window() {
                return Err("无法确认游戏窗口。".to_string());
            }
            self.original = self.get_window_rect()?;
            let wp = self.placement_of_window()?;
            self.original_normal = wp.rcNormalPosition;
            self.applied_normal = wp.rcNormalPosition;
            self.original_monitor = screen_from_hwnd(hwnd).device_name;
            self.style =
                read_style(hwnd, GWL_STYLE).map_err(|e| format!("读取样式失败 ({e})。"))?;
            self.extended =
                read_style(hwnd, GWL_EXSTYLE).map_err(|e| format!("读取扩展样式失败 ({e})。"))?;
            if self.style == 0 {
                return Err("无法读取窗口样式。".to_string());
            }
            let framed = config.window_mode == WindowMode::Windowed;
            self.new_style = if framed {
                (self.style & 0x7FFF_FFFF) | 0x00CF_0000
            } else {
                (self.style & !0x00CF_0000) | (0x8000_0000u32 as i32)
            };
            self.new_extended = if framed {
                self.extended
            } else {
                self.extended & !0x0002_0301
            };
            let mut width = if config.custom_mode {
                self.requested.width
            } else {
                self.original.width
            };
            let mut height = if config.custom_mode {
                self.requested.height
            } else {
                self.original.height
            };
            if framed && config.custom_mode {
                let mut client = RECT {
                    left: 0,
                    top: 0,
                    right: width,
                    bottom: height,
                };
                // SAFETY: Adjusts client rect for DPI window chrome.
                let dpi = unsafe { GetDpiForWindow(hwnd) };
                if unsafe {
                    AdjustWindowRectExForDpi(
                        &mut client,
                        self.new_style as u32,
                        0,
                        self.new_extended as u32,
                        dpi,
                    )
                } == 0
                {
                    return Err("AdjustWindowRectExForDpi 失败。".to_string());
                }
                width = client.right - client.left;
                height = client.bottom - client.top;
            }
            self.applied = if config.window_mode == WindowMode::FullWindow {
                monitor.screen.bounds
            } else {
                Rect::fit_centered(monitor.screen.working_area, width, height)
            };
        }

        self.fullscreen = config.window_mode == WindowMode::FullWindow;
        self.last_work_area = monitor.screen.working_area;
        self.last_bounds = monitor.screen.bounds;
        self.persist()?;

        if self.change_mode {
            Self::change_mode(&monitor, self.requested)?;
        }
        if !self.window.is_null() {
            if !self.owns_window() {
                return Err("窗口已消失。".to_string());
            }
            set_style(self.window, GWL_STYLE, self.new_style)?;
            set_style(self.window, GWL_EXSTYLE, self.new_extended)?;
            if self.change_mode {
                let Some(updated) = find_monitor(&self.monitor_id) else {
                    return Err("显示器已断开。".to_string());
                };
                self.applied = if self.fullscreen {
                    updated.screen.bounds
                } else {
                    Rect::fit_centered(
                        updated.screen.working_area,
                        self.applied.width,
                        self.applied.height,
                    )
                };
            }
            self.position(self.applied)?;
            self.applied_normal = self.placement_of_window()?.rcNormalPosition;
            let st_now = read_style(self.window, GWL_STYLE).unwrap_or(0);
            let ex_now = read_style(self.window, GWL_EXSTYLE).unwrap_or(0);
            if !self.owns_window()
                || ((st_now ^ self.new_style) & (0x80CF_0000u32 as i32)) != 0
                || ((ex_now ^ self.new_extended) & 0x0002_0301) != 0
            {
                return Err("游戏未接受指定窗口样式。".to_string());
            }
            let actual = self.get_window_rect()?;
            if (self.fullscreen && actual != self.applied)
                || (!self.fullscreen
                    && !screen_from_hwnd(self.window)
                        .working_area
                        .contains_rect(actual))
            {
                return Err("游戏未接受指定窗口位置或尺寸。".to_string());
            }
            self.applied = actual;
        }

        if config.priority != 0 && !self.apply_priority() {
            self.last_apply_priority_failed = true;
            let msg =
                "优先级调整失败或不受支持，帧率监控继续。已保留配置，将在下次启动或接管时重试。"
                    .to_string();
            logger::log_warning("Priority", &msg);
            return Ok(msg);
        }

        Ok(if config.window_mode == WindowMode::Exclusive {
            "已请求 Unity 独占全屏，实际模式需在游戏中确认。".to_string()
        } else {
            "已应用所选设置。".to_string()
        })
    }

    fn apply_priority(&mut self) -> bool {
        if self.original_priority == 0 || self.original_priority == 0x100 {
            return false;
        }
        if self.original_priority == self.requested_priority {
            return true;
        }
        let access =
            PROCESS_SYNCHRONIZE | PROCESS_QUERY_LIMITED_INFORMATION | PROCESS_SET_INFORMATION;
        // SAFETY: Opens optional separate process handle strictly for priority adjustment.
        let raw = unsafe { OpenProcess(access, 0, self.pid) };
        let Some(setter) = OwnedHandle::from_raw(raw) else {
            return false;
        };
        if discovery::is_current(setter.raw(), self.pid, self.created).is_err() {
            return false;
        }
        // SAFETY: Valid handle verified against PID + creation time.
        unsafe {
            if GetPriorityClass(setter.raw()) != self.original_priority {
                return false;
            }
            if SetPriorityClass(setter.raw(), self.requested_priority) == 0 {
                return false;
            }
            if GetPriorityClass(setter.raw()) != self.requested_priority {
                return false;
            }
        }
        self.priority_handle = Some(setter);
        true
    }

    pub fn refresh_topology(&mut self, elapsed_ms: i64) -> Result<Option<String>, String> {
        if !self.pending
            || self.window.is_null()
            || elapsed_ms < self.next_topology_check
            || !self.owns_window()
            || is_iconic_hwnd(self.window)
        {
            return Ok(None);
        }
        self.next_topology_check = elapsed_ms + 3000;
        let mut missing = false;
        let target = match find_monitor(&self.monitor_id) {
            Some(m) => m,
            None => {
                missing = true;
                match find_monitor("") {
                    Some(p) => p,
                    None => {
                        return Ok(Some("无法确认可用显示器，已暂停窗口调整。".to_string()));
                    }
                }
            }
        };
        if missing == self.disconnected
            && target.screen.bounds == self.last_bounds
            && target.screen.working_area == self.last_work_area
        {
            return Ok(None);
        }
        let next = if self.fullscreen {
            target.screen.bounds
        } else {
            Rect::fit_centered(
                target.screen.working_area,
                self.applied.width,
                self.applied.height,
            )
        };
        self.position(next)?;
        self.applied_normal = self.placement_of_window()?.rcNormalPosition;
        let actual = self.get_window_rect()?;
        if (self.fullscreen && actual != next)
            || (!self.fullscreen && !target.screen.working_area.contains_rect(actual))
        {
            return Err("窗口未能移到目标显示区域。".to_string());
        }
        self.applied = actual;
        self.disconnected = missing;
        self.last_bounds = target.screen.bounds;
        self.last_work_area = target.screen.working_area;
        Ok(Some(if missing {
            "目标显示器断开，窗口已移到主显示器。".to_string()
        } else {
            "已按新的显示器布局调整游戏窗口。".to_string()
        }))
    }

    pub fn restore(&mut self, handle: HANDLE) -> Option<String> {
        if !self.pending {
            return None;
        }
        let mut issues = Vec::new();
        if let Err(e) = self.restore_mode() {
            issues.push(e);
        }
        if discovery::is_current(handle, self.pid, self.created).is_ok() {
            if self.owns_window() {
                if let Err(e) = self.restore_style(GWL_STYLE, self.style, self.new_style) {
                    issues.push(e);
                }
                if let Err(e) = self.restore_style(GWL_EXSTYLE, self.extended, self.new_extended) {
                    issues.push(e);
                }
                if let Err(e) = self.restore_position() {
                    issues.push(e);
                }
            }
            if let Some(ref ph) = self.priority_handle {
                let cur = if discovery::is_current(ph.raw(), self.pid, self.created).is_ok() {
                    unsafe { GetPriorityClass(ph.raw()) }
                } else {
                    0
                };
                if cur == 0
                    || (cur == self.requested_priority
                        && unsafe {
                            SetPriorityClass(ph.raw(), self.original_priority) == 0
                                || GetPriorityClass(ph.raw()) != self.original_priority
                        })
                {
                    issues.push("无法恢复原进程优先级。".to_string());
                }
            }
        } else if unsafe { WaitForSingleObject(handle, 0) } != 0 {
            issues.push("无法确认会话退出。".to_string());
        }

        if issues.is_empty() {
            self.priority_handle = None;
            match fs::remove_file(&self.journal) {
                Ok(()) => self.pending = false,
                Err(e) => issues.push(redact_sensitive_paths(&e.to_string())),
            }
        }
        if issues.is_empty() {
            None
        } else {
            Some(format!(
                "恢复未完成，已保留记录。{}\n记录未解决前，显示、窗口或优先级调整可能无法应用。帧率监控状态请查看当前会话。",
                redact_sensitive_paths(&issues.join(" "))
            ))
        }
    }
}

#[cfg(test)]
mod recovery_tests {
    use super::*;
    use std::os::windows::fs::OpenOptionsExt;
    #[test]
    fn partial_apply_and_delete_failure_keep_recovery_until_success() {
        let path = std::env::temp_dir().join(format!("pp-{}.journal", random_hex_id(12)));
        let lock = fs::OpenOptions::new()
            .create_new(true)
            .write(true)
            .share_mode(1)
            .open(&path)
            .unwrap();
        let mut dm = DisplayManager::new(Some(path.clone()));
        // Synthetic post-apply state only. No mode switch or window manipulation.
        let h = unsafe { windows_sys::Win32::System::Threading::GetCurrentProcess() };
        dm.pid = std::process::id();
        dm.created = discovery::get_process_creation_time(h).unwrap();
        dm.pending = true;
        dm.change_mode = true;
        dm.monitor_id = "deliberately-absent-monitor".into();
        assert!(dm.restore(h).is_some() && dm.pending && path.exists());
        dm.change_mode = false;
        assert!(dm.restore(h).is_some() && dm.pending && path.exists());
        drop(lock);
        assert!(dm.restore(h).is_none() && !dm.pending && !path.exists());
        assert!(dm.restore(h).is_none());
    }
}
