//! Pure Rust native Win32 main window for PetitPlanetFpsUnlocker Lite.
//! Replaces WinForms `MainForm.cs` completely using `windows-sys` + native Win32 controls
//! and an event-driven message loop (no polling threads, no third-party GUI crates).

use std::cell::{Cell, RefCell};
use std::collections::VecDeque;
use std::fs::OpenOptions;
use std::io::Write as _;
use std::path::Path;
use std::ptr::{null, null_mut};
use std::sync::atomic::{AtomicU64, Ordering};
use std::sync::{Arc, Mutex};
use std::time::{Duration, Instant};

use pp_core::config::{AppConfig, SaveOutcome, try_normalize_game_path};
use pp_core::state::{
    DiscoveryDecision, DiscoveryWindow, EngineState, GameCandidate, ModuleResult, ModuleState,
    StatusSeverity, WindowMode, parse_strict_int, try_step_fps,
};
use pp_win32::config_store::{self, InteractiveLoadError};
use pp_win32::discovery;
use pp_win32::display::{self, DisplayManager};
use pp_win32::engine::{self, EngineEventSink, FpsUnlockerEngine, LaunchAttemptError};
use pp_win32::lifetime::{self, SingleInstanceGate};
use pp_win32::logger;
use pp_win32::util::{from_wide_nul, redact_sensitive_paths, to_wide_null};
use windows_sys::Win32::Foundation::{
    COLORREF, HANDLE, HWND, LPARAM, LRESULT, RECT, WAIT_OBJECT_0, WPARAM,
};
use windows_sys::Win32::Graphics::Gdi::{
    COLOR_BTNFACE, COLOR_BTNTEXT, COLOR_GRAYTEXT, COLOR_HIGHLIGHT, COLOR_HIGHLIGHTTEXT,
    COLOR_WINDOWTEXT, CreateSolidBrush, DT_CENTER, DT_SINGLELINE, DT_VCENTER, DeleteObject,
    DrawEdge, DrawFocusRect, DrawTextW, EDGE_RAISED, FillRect, FrameRect, GetSysColor,
    GetSysColorBrush, HBRUSH, HDC, HFONT, InvalidateRect, SelectObject, SetBkMode, SetTextColor,
    TRANSPARENT,
};
use windows_sys::Win32::System::LibraryLoader::GetModuleHandleW;
use windows_sys::Win32::UI::Accessibility::{HCF_HIGHCONTRASTON, HIGHCONTRASTW};
use windows_sys::Win32::UI::Controls::Dialogs::{
    GetOpenFileNameW, OFN_FILEMUSTEXIST, OFN_HIDEREADONLY, OFN_NOCHANGEDIR, OFN_PATHMUSTEXIST,
    OPENFILENAMEW,
};
use windows_sys::Win32::UI::Controls::{DRAWITEMSTRUCT, NM_CLICK, NM_RETURN, NMHDR, WC_LINK};
use windows_sys::Win32::UI::HiDpi::AdjustWindowRectExForDpi;
use windows_sys::Win32::UI::Input::KeyboardAndMouse::{
    SetFocus, VK_DOWN, VK_ESCAPE, VK_RETURN, VK_UP,
};
use windows_sys::Win32::UI::Shell::ShellExecuteW;
use windows_sys::Win32::UI::WindowsAndMessaging::{
    BN_CLICKED, BS_AUTOCHECKBOX, BS_GROUPBOX, BS_OWNERDRAW, BS_PUSHBUTTON, CS_HREDRAW, CS_VREDRAW,
    CallWindowProcW, CreateWindowExW, DefWindowProcW, DestroyWindow, DispatchMessageW, EN_CHANGE,
    EN_KILLFOCUS, ES_AUTOHSCROLL, GWLP_USERDATA, GWLP_WNDPROC, GetClientRect, GetParent,
    GetWindowLongPtrW, HICON, IDC_ARROW, IDI_APPLICATION, IMAGE_ICON, IsDialogMessageW, KillTimer,
    LR_DEFAULTSIZE, LR_SHARED, LoadCursorW, LoadIconW, LoadImageW, MSG, MsgWaitForMultipleObjects,
    PM_REMOVE, PeekMessageW, PostMessageW, PostQuitMessage, QS_ALLINPUT, RegisterClassExW,
    SPI_GETHIGHCONTRAST, SW_HIDE, SW_RESTORE, SW_SHOW, SWP_NOACTIVATE, SWP_NOZORDER,
    SetForegroundWindow, SetTimer, SetWindowLongPtrW, SetWindowPos, ShowWindow,
    SystemParametersInfoW, TranslateMessage, WM_APP, WM_CLOSE, WM_COMMAND, WM_CONTEXTMENU,
    WM_CTLCOLORBTN, WM_CTLCOLORSTATIC, WM_DESTROY, WM_DPICHANGED, WM_DRAWITEM, WM_ENDSESSION,
    WM_ERASEBKGND, WM_KEYDOWN, WM_LBUTTONDBLCLK, WM_NOTIFY, WM_QUERYENDSESSION, WM_QUIT,
    WM_RBUTTONUP, WM_SIZE, WM_SYSCOLORCHANGE, WM_SYSCOMMAND, WM_TIMER, WNDCLASSEXW, WNDPROC,
    WS_CAPTION, WS_CHILD, WS_EX_CLIENTEDGE, WS_MINIMIZEBOX, WS_OVERLAPPED, WS_SYSMENU, WS_TABSTOP,
    WS_VISIBLE,
};

use crate::i18n::{self, Lang};
use crate::options_dialog::{OptionsResult, show_options_dialog};
use crate::tray::{
    IDM_TRAY_EXIT, IDM_TRAY_FPS_BASE, IDM_TRAY_LAUNCH, IDM_TRAY_SHOW, PRESETS, TrayIcon,
    WM_TRAY_CALLBACK, show_tray_context_menu,
};
use crate::ui_helpers::{
    Tooltip, UiFonts, center_over, create_child, get_text, is_checked, msg_confirm_warn, msg_info,
    place_dpi, scale_dpi, set_checked, set_enabled, set_font, set_text, set_visible, window_dpi,
};

pub const APP_NAME: &str = "PetitPlanetFpsUnlocker Lite";
pub const APP_TITLE: &str = concat!("PetitPlanetFpsUnlocker Lite · ", env!("CARGO_PKG_VERSION"));
const REPO_URL: &str = "https://github.com/Sakuralwq/petit-planet-fps-unlocker";
const USAGE_TIP: &str = "使用提示：请在游戏「设置 → 图像」中关闭垂直同步，再启动或接管游戏。";
const CLASS_NAME: &str = "PP_Lite_MainWindow";

const SS_LEFT: u32 = 0x0000_0000;
const SS_ENDELLIPSIS: u32 = 0x0000_4000;

// Exact control IDs matching v1.0.4 Lite automation
const IDC_BTN_SETTINGS: u16 = 3001;
const IDC_EDT_FPS: u16 = 3002;
const IDC_CHK_MIN_CLOSE: u16 = 3004;
const IDC_BTN_LAUNCH: u16 = 3005;
const IDC_BTN_ATTACH: u16 = 3006;
const IDC_BTN_FPS_UP: u16 = 3007;
const IDC_BTN_FPS_DOWN: u16 = 3008;
const IDC_EDT_PATH: u16 = 3010;
const IDC_CLEAR_PATH: u16 = 3017;
const IDC_BTN_BROWSE: u16 = 3011;
const IDC_BTN_SCAN: u16 = 3012;
const IDC_CHK_AUTO_ATTACH: u16 = 3013;
const IDC_EDT_ARGS: u16 = 3014;
const IDC_CHK_MIN_LAUNCH: u16 = 3015;
const IDC_LINK_GITHUB: u16 = 3016;
const IDC_PRESET_BASE: u16 = 4000;

const WM_APP_QUEUE: u32 = WM_APP + 1;
const WM_APP_RESTORE: u32 = WM_APP + 2;
const WM_APP_FPS_KEY: u32 = WM_APP + 3;

// Reserve odd/even generations above the fixed timer IDs. KillTimer does
// not remove WM_TIMER messages already queued for an older registration.
const TIMER_FPS_SAVE: usize = 7;
const TIMER_DISCOVERY: usize = 8;
const TIMER_POLL_EXIT: usize = 3;
const TIMER_TRAY_RETRY: usize = 4;
const TIMER_SHUTDOWN_DRAIN: usize = 5;

const SHUTDOWN_DRAIN_TIMEOUT_MS: u64 = 5000;

const SIZE_MINIMIZED: usize = 1;
const SC_CLOSE_CMD: usize = 0xF060;
const ODS_SELECTED: u32 = 0x0001;
const ODS_DISABLED: u32 = 0x0004;
const ODS_FOCUS: u32 = 0x0010;

fn rgb(r: u8, g: u8, b: u8) -> COLORREF {
    (r as u32) | ((g as u32) << 8) | ((b as u32) << 16)
}

fn is_high_contrast() -> bool {
    let mut hc: HIGHCONTRASTW = unsafe { std::mem::zeroed() };
    hc.cbSize = std::mem::size_of::<HIGHCONTRASTW>() as u32;
    let ok = unsafe {
        SystemParametersInfoW(
            SPI_GETHIGHCONTRAST,
            hc.cbSize,
            &mut hc as *mut _ as *mut _,
            0,
        ) != 0
    };
    ok && (hc.dwFlags & HCF_HIGHCONTRASTON) != 0
}

#[derive(Clone, Copy)]
enum StatusTone {
    Normal,
    Success,
    Warning,
    Error,
}

enum UiEvent {
    EngineInfoReady {
        seq: u64,
        text: String,
        severity: i32,
    },
    EngineStatus {
        generation: u64,
        message: String,
        severity: StatusSeverity,
    },
    EngineStateChanged,
    EngineGameExited,
    ScanDone {
        epoch: u64,
        input_path: String,
        found: Option<String>,
        unchanged: bool,
    },
    DiscoverStage1 {
        epoch: u64,
        manual: bool,
        startup: bool,
        elapsed_ms: u64,
        candidate: Option<GameCandidate>,
        error: Option<String>,
        failure: Option<ModuleResult>,
        request: AppConfig,
        path_text: String,
    },
    DiscoverProbeDone {
        epoch: u64,
        candidate: GameCandidate,
        probe: ModuleResult,
        elapsed_ms: u64,
        request: AppConfig,
        path_text: String,
    },
    AttachAttemptDone {
        epoch: u64,
        manual: bool,
        candidate: GameCandidate,
        request: AppConfig,
        path_text: String,
        result: Result<(), LaunchAttemptError>,
        confirmed_retry: bool,
    },
    LaunchAttemptDone {
        epoch: u64,
        selected_path: String,
        arguments: String,
        request: AppConfig,
        result: Result<bool, LaunchAttemptError>,
        confirmed_retry: bool,
    },
    RetryMonitorDone {
        ok: bool,
        error: Option<String>,
    },
    StopToggleDone {
        stopped: bool,
        recovery_failure: Option<String>,
    },
    ShutdownDone {
        stopped: bool,
        error: Option<String>,
    },
}

struct EventQueue {
    hwnd: AtomicU64,
    queue: Mutex<VecDeque<UiEvent>>,
}

impl EventQueue {
    fn new() -> Self {
        Self {
            hwnd: AtomicU64::new(0),
            queue: Mutex::new(VecDeque::new()),
        }
    }

    fn set_hwnd(&self, hwnd: HWND) {
        self.hwnd.store(hwnd as usize as u64, Ordering::Release);
    }

    fn post(&self, ev: UiEvent) {
        if let Ok(mut q) = self.queue.lock() {
            q.push_back(ev);
        }
        let h = self.hwnd.load(Ordering::Acquire) as usize as HWND;
        if !h.is_null() {
            unsafe {
                PostMessageW(h, WM_APP_QUEUE, 0, 0);
            }
        }
    }

    fn drain(&self) -> Vec<UiEvent> {
        let mut out = Vec::new();
        if let Ok(mut q) = self.queue.lock() {
            while let Some(ev) = q.pop_front() {
                out.push(ev);
            }
        }
        out
    }
}

struct QueueSink(Arc<EventQueue>);

impl EngineEventSink for QueueSink {
    fn on_state_changed(&self, _state: EngineState) {
        self.0.post(UiEvent::EngineStateChanged);
    }

    fn on_status_reported(&self, message: &str, severity: StatusSeverity, generation: u64) {
        self.0.post(UiEvent::EngineStatus {
            generation,
            message: message.to_string(),
            severity,
        });
    }

    fn on_game_exited(&self) {
        self.0.post(UiEvent::EngineGameExited);
    }
}

struct PendingStatus {
    target: i32,
    bg_limit: i32,
    confirmed: i32,
}

/// Modal dialogs deferred until `RefCell<LiteApp>` is dropped in `main_wndproc`,
/// ensuring Win32 nested modal loops NEVER block `WM_ENDSESSION`, `TaskbarCreated`,
/// `WM_DPICHANGED`, `WM_SYSCOLORCHANGE`, or timer messages (R1-D02 / R1-D08).
enum PendingModal {
    Info {
        title: String,
        text: String,
    },
    UnsavedCloseConfirm {
        prompt: String,
        resume_discovery: bool,
    },
    StartupAttachConfirm {
        epoch: u64,
        candidate: GameCandidate,
        request: AppConfig,
        path_text: String,
        prompt: String,
    },
    AttachTrustConfirm {
        epoch: u64,
        candidate: GameCandidate,
        request: AppConfig,
        path_text: String,
        prompt_identity: String,
        msg: String,
    },
    LaunchTrustConfirm {
        epoch: u64,
        selected_path: String,
        arguments: String,
        request: AppConfig,
        prompt_identity: String,
        prompt: String,
    },
}

/// Re-entrancy-safe paint & window-lifecycle state read directly by Win32 paint/syscommand
/// callbacks without borrowing `RefCell<LiteApp>`, eliminating `&mut LiteApp` aliasing UB.
struct PaintState {
    bg_brush: Cell<HBRUSH>,
    status_color: Cell<COLORREF>,
    engine_info_color: Cell<COLORREF>,
    active_preset: Cell<i32>,
    font_normal: Cell<HFONT>,
    font_bold: Cell<HFONT>,
    lbl_status: Cell<HWND>,
    lbl_engine_info: Cell<HWND>,
    lbl_fps_err: Cell<HWND>,
    lbl_display: Cell<HWND>,
    user_closing: Cell<bool>,
    pending_queue_drain: Cell<bool>,
    modal_active: Cell<bool>,
}

impl PaintState {
    fn new(bg_brush: HBRUSH, font_normal: HFONT, font_bold: HFONT) -> Self {
        Self {
            bg_brush: Cell::new(bg_brush),
            status_color: Cell::new(rgb(37, 99, 235)),
            engine_info_color: Cell::new(rgb(100, 110, 125)),
            active_preset: Cell::new(60),
            font_normal: Cell::new(font_normal),
            font_bold: Cell::new(font_bold),
            lbl_status: Cell::new(null_mut()),
            lbl_engine_info: Cell::new(null_mut()),
            lbl_fps_err: Cell::new(null_mut()),
            lbl_display: Cell::new(null_mut()),
            user_closing: Cell::new(false),
            pending_queue_drain: Cell::new(false),
            modal_active: Cell::new(false),
        }
    }

    fn draw_owner_button(&self, dis: &DRAWITEMSTRUCT) {
        let id = dis.CtlID as u16;
        let hdc = dis.hDC;
        let mut rc = dis.rcItem;
        let disabled = (dis.itemState & ODS_DISABLED) != 0;
        let selected = (dis.itemState & ODS_SELECTED) != 0;
        let focused = (dis.itemState & ODS_FOCUS) != 0;
        let hc = is_high_contrast();

        let (bg_color, fg_color, border_color) = unsafe {
            if id == IDC_BTN_LAUNCH {
                if hc {
                    if disabled {
                        (
                            GetSysColor(COLOR_BTNFACE),
                            GetSysColor(COLOR_GRAYTEXT),
                            GetSysColor(COLOR_WINDOWTEXT),
                        )
                    } else {
                        (
                            GetSysColor(COLOR_HIGHLIGHT),
                            GetSysColor(COLOR_HIGHLIGHTTEXT),
                            GetSysColor(COLOR_WINDOWTEXT),
                        )
                    }
                } else if disabled {
                    (rgb(100, 116, 139), rgb(255, 255, 255), rgb(100, 116, 139))
                } else if selected {
                    (rgb(29, 78, 216), rgb(255, 255, 255), rgb(29, 78, 216))
                } else {
                    (rgb(37, 99, 235), rgb(255, 255, 255), rgb(37, 99, 235))
                }
            } else {
                let preset_val = (id.saturating_sub(IDC_PRESET_BASE)) as i32;
                let active = preset_val == self.active_preset.get();
                if hc {
                    if active {
                        (
                            GetSysColor(COLOR_HIGHLIGHT),
                            GetSysColor(COLOR_HIGHLIGHTTEXT),
                            GetSysColor(COLOR_WINDOWTEXT),
                        )
                    } else {
                        (
                            GetSysColor(COLOR_BTNFACE),
                            GetSysColor(COLOR_BTNTEXT),
                            GetSysColor(COLOR_WINDOWTEXT),
                        )
                    }
                } else if active {
                    (rgb(219, 234, 254), rgb(37, 99, 235), rgb(37, 99, 235))
                } else if selected {
                    (rgb(241, 245, 249), rgb(45, 50, 60), rgb(148, 163, 184))
                } else {
                    (rgb(255, 255, 255), rgb(45, 50, 60), rgb(203, 213, 225))
                }
            }
        };

        unsafe {
            let bg_brush = CreateSolidBrush(bg_color);
            FillRect(hdc, &rc, bg_brush);
            DeleteObject(bg_brush as _);

            let border_brush = CreateSolidBrush(border_color);
            FrameRect(hdc, &rc, border_brush);
            DeleteObject(border_brush as _);

            if hc && !selected {
                DrawEdge(hdc, &mut rc, EDGE_RAISED, 0x000F);
            }

            let font = if id == IDC_BTN_LAUNCH {
                self.font_bold.get()
            } else {
                self.font_normal.get()
            };
            let old_font = SelectObject(hdc, font as _);
            SetBkMode(hdc, TRANSPARENT as i32);
            SetTextColor(hdc, fg_color);

            let text = get_text(dis.hwndItem);
            let mut w = to_wide_null(&text);
            DrawTextW(
                hdc,
                w.as_mut_ptr(),
                (w.len() - 1) as i32,
                &mut rc,
                DT_CENTER | DT_VCENTER | DT_SINGLELINE,
            );
            SelectObject(hdc, old_font);

            if focused {
                let mut focus_rc = dis.rcItem;
                focus_rc.left += 3;
                focus_rc.top += 3;
                focus_rc.right -= 3;
                focus_rc.bottom -= 3;
                DrawFocusRect(hdc, &focus_rc);
            }
        }
    }
}

struct LiteHost {
    paint: PaintState,
    app: RefCell<LiteApp>,
}

pub struct LiteApp {
    hwnd: HWND,
    dpi: u32,
    fonts: UiFonts,
    bg_brush: HBRUSH,
    app_icon: HICON,
    tray: Option<TrayIcon>,
    tooltip: Option<Tooltip>,

    config: AppConfig,
    engine: Arc<FpsUnlockerEngine>,
    events: Arc<EventQueue>,
    discovery: DiscoveryWindow,
    discovery_epoch: Arc<AtomicU64>,
    engine_info_seq: AtomicU64,
    lang: Lang,

    offline: bool,
    loading_ui: bool,
    updating_fps: bool,
    input_error: bool,
    save_error: bool,
    config_dirty: bool,
    force_exit: bool,
    options_open: bool,
    deferred_exit: Option<u64>,
    closing: bool,
    finished: bool,
    stopping: bool,
    scanning: bool,
    startup_scan_pending: bool,
    discovering: bool,
    manual_discovery: bool,
    is_launching: bool,
    discovery_timer_on: bool,
    discovery_paused: bool,
    discovery_timer_id: usize,
    fps_timer_id: usize,
    poll_exit_timer_on: bool,
    poll_exit_timer_failed: bool,
    restore_discovery_on_cancel: bool,
    stop_attempted_offline: bool,
    shutdown_drain_start: Option<Instant>,

    active_recovery_warning: Option<String>,
    active_recovery_gen: u64,
    active_priority_warning: Option<String>,
    active_priority_gen: u64,
    last_status_raw: Option<String>,
    last_status_pending: Option<PendingStatus>,
    last_status_tone: StatusTone,
    status_display_text: String,
    engine_info_color: COLORREF,
    status_color: COLORREF,
    launch_enabled: bool,
    tray_launch_text: String,
    active_preset: i32,
    tray_menu_enabled: bool,
    pending_modals: VecDeque<PendingModal>,
    unsaved_close_confirm_pending: bool,

    lbl_path: HWND,
    edt_path: HWND,
    btn_clear: HWND,
    btn_browse: HWND,
    grp_fps: HWND,
    lbl_exact: HWND,
    edt_fps: HWND,
    btn_fps_up: HWND,
    btn_fps_down: HWND,
    lbl_fps_err: HWND,
    preset_btns: [(i32, HWND); 6],
    btn_scan: HWND,
    btn_attach: HWND,
    chk_auto_attach: HWND,
    btn_settings: HWND,
    lbl_args: HWND,
    edt_args: HWND,
    chk_min_launch: HWND,
    chk_min_close: HWND,
    btn_launch: HWND,
    lbl_display: HWND,
    lbl_status: HWND,
    lbl_engine_info: HWND,
    lnk_github: HWND,
}

static FPS_ORIG_WNDPROC: AtomicU64 = AtomicU64::new(0);

unsafe extern "system" fn fps_edit_subclass(
    hwnd: HWND,
    msg: u32,
    wparam: WPARAM,
    lparam: LPARAM,
) -> LRESULT {
    if msg == WM_KEYDOWN {
        let vk = wparam as u16;
        if vk == VK_RETURN || vk == VK_ESCAPE || vk == VK_UP || vk == VK_DOWN {
            let parent = unsafe { GetParent(hwnd) };
            if !parent.is_null() {
                unsafe {
                    PostMessageW(parent, WM_APP_FPS_KEY, vk as WPARAM, 0);
                }
            }
            return 0;
        }
    }
    let orig = FPS_ORIG_WNDPROC.load(Ordering::Acquire) as usize;
    if orig != 0 {
        let proc: WNDPROC = unsafe { std::mem::transmute(orig) };
        unsafe { CallWindowProcW(proc, hwnd, msg, wparam, lparam) }
    } else {
        unsafe { DefWindowProcW(hwnd, msg, wparam, lparam) }
    }
}

fn register_main_class(icon: HICON) {
    static ONCE: std::sync::Once = std::sync::Once::new();
    ONCE.call_once(|| unsafe {
        let hinst = GetModuleHandleW(null());
        let cls = to_wide_null(CLASS_NAME);
        let wc = WNDCLASSEXW {
            cbSize: std::mem::size_of::<WNDCLASSEXW>() as u32,
            style: CS_HREDRAW | CS_VREDRAW,
            lpfnWndProc: Some(main_wndproc),
            cbClsExtra: 0,
            cbWndExtra: 0,
            hInstance: hinst,
            hIcon: icon,
            hCursor: LoadCursorW(null_mut(), IDC_ARROW),
            hbrBackground: GetSysColorBrush(COLOR_BTNFACE),
            lpszMenuName: null(),
            lpszClassName: cls.as_ptr(),
            hIconSm: icon,
        };
        RegisterClassExW(&wc);
    });
}

fn load_app_icon() -> HICON {
    unsafe {
        let hinst = GetModuleHandleW(null());
        // Resource ID 1 matches `1 ICON "../../../src/WinUI/Assets/Farm.ico"` in `resources/lite.rc`.
        // (`std::ptr::dangling::<u16>()` has address 2 because align_of::<u16>() == 2, which would miss ID 1!)
        let h = LoadImageW(
            hinst,
            std::ptr::without_provenance::<u16>(1),
            IMAGE_ICON,
            0,
            0,
            LR_DEFAULTSIZE | LR_SHARED,
        );
        if !h.is_null() {
            h as HICON
        } else {
            LoadIconW(null_mut(), IDI_APPLICATION)
        }
    }
}

pub fn run_main_window(gate: SingleInstanceGate) -> i32 {
    let offline = lifetime::is_offline();
    let initial_lang = i18n::resolve_current("");

    let (config, config_warning) = match config_store::load_interactive(|msg| {
        msg_confirm_warn(
            null_mut(),
            &i18n::t(initial_lang, "配置冲突"),
            &i18n::t(initial_lang, msg),
        )
    }) {
        Ok(res) => res,
        Err(InteractiveLoadError::Cancelled) => return 0,
        Err(InteractiveLoadError::Io(err)) => {
            logger::log_error("Config", &err, 0);
            msg_info(
                null_mut(),
                &i18n::t(initial_lang, "配置冲突"),
                &i18n::t(initial_lang, &err),
            );
            return 1;
        }
    };

    let lang = i18n::resolve_current(&config.lite_language);
    let events = Arc::new(EventQueue::new());
    let sink: Arc<dyn EngineEventSink> = Arc::new(QueueSink(Arc::clone(&events)));
    let engine = Arc::new(FpsUnlockerEngine::new(Some(sink)));
    engine.set_runtime_context("Lite", true, false, false);
    engine.set_target_fps(config.target_fps);

    let app_icon = load_app_icon();
    register_main_class(app_icon);

    let initial_dpi = 96u32;
    let style = WS_OVERLAPPED | WS_CAPTION | WS_SYSMENU | WS_MINIMIZEBOX;
    let mut rc = RECT {
        left: 0,
        top: 0,
        right: scale_dpi(520, initial_dpi),
        bottom: scale_dpi(451, initial_dpi),
    };
    unsafe {
        AdjustWindowRectExForDpi(&mut rc, style, 0, 0, initial_dpi);
    }

    let bg_brush = if is_high_contrast() {
        null_mut()
    } else {
        unsafe { CreateSolidBrush(rgb(248, 249, 252)) }
    };

    let initial_fonts = UiFonts::create_for_dpi(initial_dpi);
    let paint = PaintState::new(bg_brush, initial_fonts.normal, initial_fonts.bold);
    let host = Box::new(LiteHost {
        paint,
        app: RefCell::new(LiteApp {
            hwnd: null_mut(),
            dpi: initial_dpi,
            fonts: initial_fonts,
            bg_brush,
            app_icon,
            tray: None,
            tooltip: None,
            config,
            engine,
            events,
            discovery: DiscoveryWindow::default(),
            discovery_epoch: Arc::new(AtomicU64::new(0)),
            engine_info_seq: AtomicU64::new(0),
            lang,
            offline,
            loading_ui: false,
            updating_fps: false,
            input_error: false,
            save_error: false,
            config_dirty: false,
            force_exit: false,
            options_open: false,
            deferred_exit: None,
            closing: false,
            finished: false,
            stopping: false,
            scanning: false,
            startup_scan_pending: false,
            discovering: false,
            manual_discovery: false,
            is_launching: false,
            discovery_timer_on: false,
            discovery_paused: false,
            discovery_timer_id: TIMER_DISCOVERY,
            fps_timer_id: TIMER_FPS_SAVE,
            poll_exit_timer_on: false,
            poll_exit_timer_failed: false,
            restore_discovery_on_cancel: false,
            stop_attempted_offline: false,
            shutdown_drain_start: None,
            active_recovery_warning: None,
            active_recovery_gen: 0,
            active_priority_warning: None,
            active_priority_gen: 0,
            last_status_raw: None,
            last_status_pending: None,
            last_status_tone: StatusTone::Normal,
            status_display_text: String::new(),
            engine_info_color: rgb(100, 110, 125),
            status_color: rgb(37, 99, 235),
            launch_enabled: !offline,
            tray_launch_text: String::new(),
            active_preset: 60,
            tray_menu_enabled: true,
            pending_modals: VecDeque::new(),
            unsaved_close_confirm_pending: false,
            lbl_path: null_mut(),
            edt_path: null_mut(),
            btn_clear: null_mut(),
            btn_browse: null_mut(),
            grp_fps: null_mut(),
            lbl_exact: null_mut(),
            edt_fps: null_mut(),
            btn_fps_up: null_mut(),
            btn_fps_down: null_mut(),
            lbl_fps_err: null_mut(),
            preset_btns: [(60, null_mut()); 6],
            btn_scan: null_mut(),
            btn_attach: null_mut(),
            chk_auto_attach: null_mut(),
            btn_settings: null_mut(),
            lbl_args: null_mut(),
            edt_args: null_mut(),
            chk_min_launch: null_mut(),
            chk_min_close: null_mut(),
            btn_launch: null_mut(),
            lbl_display: null_mut(),
            lbl_status: null_mut(),
            lbl_engine_info: null_mut(),
            lnk_github: null_mut(),
        }),
    });

    let hinst = unsafe { GetModuleHandleW(null()) };
    let cls_w = to_wide_null(CLASS_NAME);
    let title_w = to_wide_null(APP_TITLE);

    let hwnd = unsafe {
        CreateWindowExW(
            0,
            cls_w.as_ptr(),
            title_w.as_ptr(),
            style,
            0,
            0,
            rc.right - rc.left,
            rc.bottom - rc.top,
            null_mut(),
            null_mut(),
            hinst,
            null(),
        )
    };
    if hwnd.is_null() {
        return 1;
    }

    {
        let mut app = host.app.borrow_mut();
        app.hwnd = hwnd;
        app.events.set_hwnd(hwnd);
        app.dpi = window_dpi(hwnd);
        if app.dpi != initial_dpi {
            let fonts = UiFonts::create_for_dpi(app.dpi);
            let _previous = std::mem::replace(&mut app.fonts, fonts);
            host.paint.font_normal.set(app.fonts.normal);
            host.paint.font_bold.set(app.fonts.bold);
            let mut rc2 = RECT {
                left: 0,
                top: 0,
                right: scale_dpi(520, app.dpi),
                bottom: scale_dpi(451, app.dpi),
            };
            unsafe {
                AdjustWindowRectExForDpi(&mut rc2, style, 0, 0, app.dpi);
                SetWindowPos(
                    hwnd,
                    null_mut(),
                    0,
                    0,
                    rc2.right - rc2.left,
                    rc2.bottom - rc2.top,
                    SWP_NOZORDER | SWP_NOACTIVATE,
                );
            }
        }

        app.build_controls();
        host.paint.lbl_status.set(app.lbl_status);
        host.paint.lbl_engine_info.set(app.lbl_engine_info);
        host.paint.lbl_fps_err.set(app.lbl_fps_err);
        host.paint.lbl_display.set(app.lbl_display);
        app.layout_controls();
        app.init_tray();
        app.load_config_to_ui();
        app.refresh_language();

        if let Some(warn) = config_warning {
            logger::log_config_event("Load", true, &warn);
            app.update_status(&warn, StatusTone::Warning);
        }
        app.sync_paint(&host.paint);
    }

    let host_ptr = &*host as *const LiteHost;
    unsafe {
        SetWindowLongPtrW(hwnd, GWLP_USERDATA, host_ptr as isize);
    }

    center_over(hwnd, null_mut());
    unsafe {
        ShowWindow(hwnd, SW_SHOW);
    }

    // Run startup display recovery notice (if any) outside RefCell borrow, then trigger initial scan.
    let recovery_notice = {
        let app = host.app.borrow();
        if app.offline {
            None
        } else {
            DisplayManager::new(None).recover().map(|r| {
                (
                    i18n::t(app.lang, "显示配置恢复"),
                    i18n::t(app.lang, &redact_sensitive_paths(&r)),
                )
            })
        }
    };
    if let Some((title, msg)) = recovery_notice {
        msg_info(hwnd, &title, &msg);
    }
    {
        let mut app = host.app.borrow_mut();
        app.on_shown();
        app.sync_paint(&host.paint);
    }

    // Event-driven Win32 message loop integrated with single-instance activation handle via
    // MsgWaitForMultipleObjects — zero idle CPU and zero extra watcher thread.
    let activate_handle: Option<HANDLE> = gate.activate_raw_handle();
    unsafe {
        let mut msg: MSG = std::mem::zeroed();
        'pump: loop {
            while PeekMessageW(&mut msg, null_mut(), 0, 0, PM_REMOVE) != 0 {
                if msg.message == WM_QUIT {
                    break 'pump;
                }
                if IsDialogMessageW(hwnd, &msg) == 0 {
                    TranslateMessage(&msg);
                    DispatchMessageW(&msg);
                }
            }
            let wait_res = if let Some(h) = activate_handle {
                let handles = [h];
                MsgWaitForMultipleObjects(1, handles.as_ptr(), 0, 0xFFFF_FFFF, QS_ALLINPUT)
            } else {
                MsgWaitForMultipleObjects(0, null(), 0, 0xFFFF_FFFF, QS_ALLINPUT)
            };
            if activate_handle.is_some() && wait_res == WAIT_OBJECT_0 {
                PostMessageW(hwnd, WM_APP_RESTORE, 0, 0);
            }
        }
    }

    drop(gate);
    unsafe {
        SetWindowLongPtrW(hwnd, GWLP_USERDATA, 0);
    }
    host.app.borrow_mut().cleanup_resources();
    0
}

fn restore_hwnd(hwnd: HWND) {
    if !hwnd.is_null() {
        unsafe {
            ShowWindow(hwnd, SW_SHOW);
            ShowWindow(hwnd, SW_RESTORE);
            SetForegroundWindow(hwnd);
        }
    }
}

fn discovery_idle(state: EngineState, running: bool) -> bool {
    !running
        && matches!(
            state,
            EngineState::Idle | EngineState::GameExited | EngineState::UserStopped
        )
}

/// Copies the options-dialog result into the live in-memory owner config. This is the same
/// writeback layer used by `LiteApp::apply_options_result`; keeping it as a pure function lets
/// the UI-layer regression test verify both toggle directions without constructing windows.
fn apply_options_writeback(owner: &mut AppConfig, cfg_copy: &AppConfig, res: &OptionsResult) {
    owner.lite_language = cfg_copy.lite_language.clone();
    if res.lang_changed || res.saved {
        owner.revision = cfg_copy.revision.clone();
        owner.known_entries = cfg_copy.known_entries;
        owner.extra = cfg_copy.extra.clone();
        owner.last_save_outcome = cfg_copy.last_save_outcome;
        owner.last_cleanup_warning = cfg_copy.last_cleanup_warning.clone();
        owner.last_conflict_backup_path = cfg_copy.last_conflict_backup_path.clone();
        owner.last_conflict_draft_path = cfg_copy.last_conflict_draft_path.clone();
        owner.write_blocked = cfg_copy.write_blocked;
        owner.write_blocked_reason = cfg_copy.write_blocked_reason.clone();
    }
    if res.saved {
        owner.monitor_id = cfg_copy.monitor_id.clone();
        owner.window_mode = cfg_copy.window_mode;
        owner.width = cfg_copy.width;
        owner.height = cfg_copy.height;
        owner.refresh = cfg_copy.refresh;
        owner.priority = cfg_copy.priority;
        owner.custom_mode = cfg_copy.custom_mode;
        owner.change_desktop = cfg_copy.change_desktop;
        owner.auto_close = cfg_copy.auto_close;
        owner.reduce_background = cfg_copy.reduce_background;
        owner.background_fps = cfg_copy.background_fps;
        owner.fps_agent = cfg_copy.fps_agent;
    }
}

impl LiteApp {
    fn sync_paint(&self, paint: &PaintState) {
        paint.bg_brush.set(self.bg_brush);
        paint.status_color.set(self.status_color);
        paint.engine_info_color.set(self.engine_info_color);
        paint.active_preset.set(self.active_preset);
        paint.font_normal.set(self.fonts.normal);
        paint.font_bold.set(self.fonts.bold);
    }
    fn busy(&self) -> bool {
        self.is_launching || self.manual_discovery || self.scanning || self.stopping || self.closing
    }

    fn pending(&self) -> bool {
        self.is_launching || self.scanning || self.discovering
    }

    fn ui_active(&self) -> bool {
        !self.closing && !self.finished && !self.input_error && !self.save_error
    }

    fn build_controls(&mut self) {
        let p = self.hwnd;
        let f = self.fonts.normal;
        let f_bold = self.fonts.bold;
        let f_small = self.fonts.small;
        let st_lbl = WS_CHILD | WS_VISIBLE | SS_LEFT;
        let st_lbl_ellip = WS_CHILD | WS_VISIBLE | SS_LEFT | SS_ENDELLIPSIS;
        let st_edt = WS_CHILD | WS_VISIBLE | WS_TABSTOP | ES_AUTOHSCROLL as u32;
        let st_btn = WS_CHILD | WS_VISIBLE | WS_TABSTOP | BS_PUSHBUTTON as u32;
        let st_chk = WS_CHILD | WS_VISIBLE | WS_TABSTOP | BS_AUTOCHECKBOX as u32;
        let st_owner = WS_CHILD | WS_VISIBLE | WS_TABSTOP | BS_OWNERDRAW as u32;

        self.lbl_path = create_child(p, "STATIC", "", 0, st_lbl, 0, f);
        self.edt_path = create_child(p, "EDIT", "", WS_EX_CLIENTEDGE, st_edt, IDC_EDT_PATH, f);
        self.btn_clear = create_child(p, "BUTTON", "", 0, st_btn, IDC_CLEAR_PATH, f);
        self.btn_browse = create_child(p, "BUTTON", "", 0, st_btn, IDC_BTN_BROWSE, f);

        self.grp_fps = create_child(
            p,
            "BUTTON",
            "",
            0,
            WS_CHILD | WS_VISIBLE | BS_GROUPBOX as u32,
            0,
            f,
        );
        self.lbl_exact = create_child(p, "STATIC", "", 0, st_lbl, 0, f);
        self.edt_fps = create_child(p, "EDIT", "", WS_EX_CLIENTEDGE, st_edt, IDC_EDT_FPS, f);
        unsafe {
            let orig = SetWindowLongPtrW(
                self.edt_fps,
                GWLP_WNDPROC,
                fps_edit_subclass as *const () as usize as isize,
            );
            FPS_ORIG_WNDPROC.store(orig as u64, Ordering::Release);
        }
        self.btn_fps_up = create_child(p, "BUTTON", "↑", 0, st_btn, IDC_BTN_FPS_UP, f);
        self.btn_fps_down = create_child(p, "BUTTON", "↓", 0, st_btn, IDC_BTN_FPS_DOWN, f);
        self.lbl_fps_err = create_child(p, "STATIC", "", 0, WS_CHILD | SS_LEFT, 0, f_small);

        for (idx, fps) in PRESETS.iter().enumerate() {
            let btn = create_child(
                p,
                "BUTTON",
                &fps.to_string(),
                0,
                st_owner,
                IDC_PRESET_BASE + *fps as u16,
                f,
            );
            self.preset_btns[idx] = (*fps, btn);
        }

        self.btn_scan = create_child(p, "BUTTON", "", 0, st_btn, IDC_BTN_SCAN, f);
        self.btn_attach = create_child(p, "BUTTON", "", 0, st_btn, IDC_BTN_ATTACH, f);
        self.chk_auto_attach = create_child(p, "BUTTON", "", 0, st_chk, IDC_CHK_AUTO_ATTACH, f);
        self.btn_settings = create_child(p, "BUTTON", "", 0, st_btn, IDC_BTN_SETTINGS, f);

        self.lbl_args = create_child(p, "STATIC", "", 0, st_lbl, 0, f);
        self.edt_args = create_child(p, "EDIT", "", WS_EX_CLIENTEDGE, st_edt, IDC_EDT_ARGS, f);

        self.chk_min_launch = create_child(p, "BUTTON", "", 0, st_chk, IDC_CHK_MIN_LAUNCH, f);
        self.chk_min_close = create_child(p, "BUTTON", "", 0, st_chk, IDC_CHK_MIN_CLOSE, f);

        self.btn_launch = create_child(p, "BUTTON", "", 0, st_owner, IDC_BTN_LAUNCH, f_bold);

        self.lbl_display = create_child(p, "STATIC", "", 0, st_lbl_ellip, 0, f_small);
        self.lbl_status = create_child(p, "STATIC", "", 0, st_lbl_ellip, 0, f);
        self.lbl_engine_info = create_child(p, "STATIC", "", 0, st_lbl_ellip, 0, f_small);

        let link_text = format!("<a href=\"{REPO_URL}\">GitHub</a>");
        let link_cls = unsafe {
            let mut len = 0;
            while *WC_LINK.add(len) != 0 {
                len += 1;
            }
            from_wide_nul(std::slice::from_raw_parts(WC_LINK, len + 1))
        };
        self.lnk_github = create_child(
            p,
            &link_cls,
            &link_text,
            0,
            WS_CHILD | WS_VISIBLE | WS_TABSTOP,
            IDC_LINK_GITHUB,
            f_small,
        );

        self.tooltip = Some(Tooltip::create(p));
    }

    fn apply_fonts(&self) {
        let f = self.fonts.normal;
        let f_bold = self.fonts.bold;
        let f_small = self.fonts.small;
        for h in [
            self.lbl_path,
            self.edt_path,
            self.btn_clear,
            self.btn_browse,
            self.grp_fps,
            self.lbl_exact,
            self.edt_fps,
            self.btn_fps_up,
            self.btn_fps_down,
            self.btn_scan,
            self.btn_attach,
            self.chk_auto_attach,
            self.btn_settings,
            self.lbl_args,
            self.edt_args,
            self.chk_min_launch,
            self.chk_min_close,
            self.lbl_status,
        ] {
            set_font(h, f);
        }
        for (_, b) in self.preset_btns {
            set_font(b, f);
        }
        set_font(self.btn_launch, f_bold);
        for h in [
            self.lbl_fps_err,
            self.lbl_display,
            self.lbl_engine_info,
            self.lnk_github,
        ] {
            set_font(h, f_small);
        }
    }

    fn layout_controls(&self) {
        let d = self.dpi;
        let pad = 18;
        let content_w = 520 - pad * 2;
        let mut y = 16;

        place_dpi(self.lbl_path, pad, y, content_w, 20, d);
        y += 24;
        place_dpi(self.edt_path, pad, y, content_w - 156, 26, d);
        place_dpi(self.btn_clear, pad + content_w - 148, y - 1, 62, 28, d);
        place_dpi(self.btn_browse, pad + content_w - 80, y - 1, 80, 28, d);
        y += 38;

        let grp_y = y;
        place_dpi(self.grp_fps, pad, grp_y, content_w, 106, d);
        place_dpi(self.lbl_exact, pad + 14, grp_y + 29, 76, 20, d);
        place_dpi(self.edt_fps, pad + 94, grp_y + 26, 74, 26, d);
        place_dpi(self.btn_fps_up, pad + 169, grp_y + 25, 32, 28, d);
        place_dpi(self.btn_fps_down, pad + 202, grp_y + 25, 32, 28, d);
        place_dpi(self.lbl_fps_err, pad + 240, grp_y + 21, 232, 38, d);

        let btn_w = 68;
        let btn_gap = 10;
        for (i, (_, b)) in self.preset_btns.iter().enumerate() {
            place_dpi(
                *b,
                pad + 13 + (i as i32) * (btn_w + btn_gap),
                grp_y + 64,
                btn_w,
                28,
                d,
            );
        }
        y += 116;

        place_dpi(self.btn_scan, pad, y, 105, 29, d);
        place_dpi(self.btn_attach, pad + 112, y, 120, 29, d);
        place_dpi(self.chk_auto_attach, pad + 240, y + 4, 118, 22, d);
        place_dpi(self.btn_settings, pad + 362, y, 122, 29, d);
        y += 40;

        place_dpi(self.lbl_args, pad, y + 3, 102, 20, d);
        place_dpi(self.edt_args, pad + 106, y, content_w - 106, 25, d);
        y += 34;

        place_dpi(self.chk_min_launch, pad, y, 255, 22, d);
        place_dpi(self.chk_min_close, pad + 265, y, 220, 22, d);
        y += 34;

        place_dpi(self.btn_launch, pad, y, content_w, 42, d);
        y += 50;

        place_dpi(self.lbl_display, pad, y, content_w, 20, d);
        y += 22;

        place_dpi(self.lbl_status, pad, y, content_w, 22, d);
        y += 24;

        place_dpi(self.lbl_engine_info, pad, y, content_w - 60, 22, d);
        place_dpi(self.lnk_github, pad + content_w - 52, y, 52, 22, d);
    }

    fn init_tray(&mut self) {
        let mut tray = TrayIcon::new(self.hwnd, self.app_icon, APP_TITLE);
        if !tray.register() {
            unsafe {
                SetTimer(self.hwnd, TIMER_TRAY_RETRY, 1000, None);
            }
        }
        self.tray = Some(tray);
    }

    fn load_config_to_ui(&mut self) {
        self.loading_ui = true;
        set_text(self.edt_path, &self.config.game_path);
        set_text(self.edt_args, &self.config.launch_args);
        set_checked(self.chk_auto_attach, self.config.auto_attach);
        set_checked(self.chk_min_launch, self.config.minimize_on_launch);
        set_checked(self.chk_min_close, self.config.minimize_to_tray_on_close);
        self.set_target_fps(self.config.target_fps, false);
        self.loading_ui = false;
    }

    fn on_shown(&mut self) {
        // Startup refresh_language already requested the engine label for this path.
        // A changed path from the initial scan still refreshes it in apply_game_path.
        if self.offline {
            for h in [
                self.btn_launch,
                self.btn_attach,
                self.btn_clear,
                self.btn_browse,
                self.btn_scan,
                self.edt_path,
            ] {
                set_enabled(h, false);
            }
            self.launch_enabled = false;
            self.update_status("隔离测试 · 不操作游戏", StatusTone::Warning);
            return;
        }

        self.startup_scan_pending = true;
        self.start_scan(true);
    }

    fn refresh_language(&mut self) {
        self.lang = i18n::resolve_current(&self.config.lite_language);
        let l = self.lang;
        set_text(
            self.lbl_path,
            &i18n::t(l, "游戏主程序路径（PetitPlanet.exe）："),
        );
        set_text(self.btn_clear, &i18n::t(l, "清空"));
        set_text(self.btn_browse, &i18n::t(l, "浏览..."));
        set_text(
            self.grp_fps,
            &i18n::format_fps_group(l, self.config.target_fps),
        );
        set_text(self.lbl_exact, &i18n::t(l, "精确输入"));
        set_text(
            self.lbl_fps_err,
            &i18n::t(l, "请输入 1–1000 的整数，按 Esc 取消。"),
        );
        set_text(self.btn_scan, &i18n::t(l, "重新识别路径"));
        set_text(self.chk_auto_attach, &i18n::t(l, "自动接管"));
        set_text(self.btn_settings, &i18n::t(l, "显示与自动化"));
        set_text(self.lbl_args, &i18n::t(l, "可选启动参数："));
        set_text(
            self.chk_min_launch,
            &i18n::t(l, "启动游戏后自动最小化到系统托盘"),
        );
        set_text(self.chk_min_close, &i18n::t(l, "点关闭按钮时隐藏到托盘"));

        self.reapply_last_status();
        self.apply_engine_state();
        self.refresh_engine_info();
    }

    fn sync_discovery(&mut self, state: EngineState, running: bool) {
        let enabled = !self.offline
            && self.config.auto_attach
            && !self.discovery_paused
            && self.ui_active()
            && !self.config.write_blocked
            && !self.busy()
            && !self.options_open
            && discovery_idle(state, running);
        self.set_discovery_timer(enabled);
    }

    fn refresh_discovery(&mut self) {
        if self.offline {
            return;
        }
        let snap = self.engine.snapshot_with_text(false);
        self.sync_discovery(snap.state, snap.is_running);
    }

    fn set_discovery_timer(&mut self, enable: bool) {
        if enable && !self.discovery_timer_on {
            self.discovery_timer_id += 2;
            self.discovery_timer_on =
                unsafe { SetTimer(self.hwnd, self.discovery_timer_id, 1000, None) != 0 };
            if !self.discovery_timer_on {
                self.discovery_paused = true;
                self.update_status(
                    "自动发现计时器启动失败，请重新开启自动接管。",
                    StatusTone::Warning,
                );
            }
        } else if !enable && self.discovery_timer_on {
            unsafe {
                KillTimer(self.hwnd, self.discovery_timer_id);
            }
            self.discovery_timer_on = false;
        }
    }

    fn set_poll_exit_timer(&mut self, enable: bool) {
        if !enable {
            self.poll_exit_timer_failed = false;
        }
        if enable && !self.poll_exit_timer_on && !self.poll_exit_timer_failed {
            self.poll_exit_timer_on =
                unsafe { SetTimer(self.hwnd, TIMER_POLL_EXIT, 2000, None) != 0 };
            if !self.poll_exit_timer_on {
                self.poll_exit_timer_failed = true;
                self.update_status(
                    "退出跟踪计时器启动失败，请手动结束管理。",
                    StatusTone::Warning,
                );
            }
        } else if !enable && self.poll_exit_timer_on {
            unsafe {
                KillTimer(self.hwnd, TIMER_POLL_EXIT);
            }
            self.poll_exit_timer_on = false;
        }
    }

    fn cancel_discovery(&self) {
        self.discovery_epoch.fetch_add(1, Ordering::AcqRel);
    }

    fn save_config_safely(&mut self) -> bool {
        self.config_dirty = true;
        if self.input_error {
            return false;
        }
        self.trace_ui("save-request");
        match config_store::save(&mut self.config) {
            Ok(()) => {
                self.trace_ui("saved");
                self.config_dirty = false;
                if self.save_error {
                    self.save_error = false;
                    self.refresh_discovery();
                }
                if self.config.last_save_outcome == SaveOutcome::CommittedCleanupFailed
                    && let Some(warn) = self.config.last_cleanup_warning.clone()
                {
                    logger::log_config_event("Cleanup", false, &warn);
                    self.update_status(&warn, StatusTone::Warning);
                }
                true
            }
            Err(err) => {
                let msg = if err.is_empty() {
                    "保存配置失败。".to_string()
                } else {
                    err
                };
                self.save_error = true;
                self.set_discovery_timer(false);
                logger::log_config_event("Save", false, &msg);
                self.update_status(&msg, StatusTone::Warning);
                false
            }
        }
    }

    fn flush_pending_config_save(&mut self) -> bool {
        unsafe {
            KillTimer(self.hwnd, self.fps_timer_id);
        }
        if !self.config_dirty {
            return true;
        }
        self.save_config_safely()
    }

    fn apply_game_path(&mut self, path: &str) {
        if self.offline {
            return;
        }
        if path.trim().is_empty() {
            set_text(self.edt_path, &self.config.game_path);
            return;
        }
        let path = match discovery::validate_game_executable_path(path) {
            Ok(v) => v,
            Err(e) => {
                self.update_status(&e, StatusTone::Error);
                return;
            }
        };
        let path = path.as_str();
        set_text(self.edt_path, path);
        let prev = self.config.game_path.clone();
        if self.config.set_game_path(path) && prev != self.config.game_path {
            self.save_config_safely();
        }
        self.refresh_engine_info();
    }

    fn set_target_fps(&mut self, fps: i32, save: bool) {
        if self.input_error {
            self.input_error = false;
            self.refresh_discovery();
        }
        let clamped = AppConfig::clamp_fps(fps);
        self.updating_fps = true;
        set_text(self.edt_fps, &clamped.to_string());
        set_visible(self.lbl_fps_err, false);
        self.updating_fps = false;

        self.active_preset = clamped;
        set_text(self.grp_fps, &i18n::format_fps_group(self.lang, clamped));
        for (_, b) in self.preset_btns {
            unsafe {
                InvalidateRect(b, null(), 1);
            }
        }

        let snap = self.engine.snapshot_with_text(false);
        if self.config.target_fps == clamped && snap.target_fps == clamped {
            return;
        }
        self.config.target_fps = clamped;
        self.engine.set_target_fps(clamped);
        self.trace_ui("target");

        if save {
            self.config_dirty = true;
            unsafe {
                KillTimer(self.hwnd, self.fps_timer_id);
            }
            self.fps_timer_id += 2;
            if unsafe { SetTimer(self.hwnd, self.fps_timer_id, 400, None) == 0 } {
                self.flush_pending_config_save();
            }
        }

        if snap.is_running && snap.is_initialized {
            self.set_pending_status(PendingStatus {
                target: clamped,
                bg_limit: snap.session_background_fps,
                confirmed: snap.effective_fps,
            });
        }
    }

    fn commit_pending_fps_input(&mut self) {
        let raw = get_text(self.edt_fps);
        match parse_strict_int(&raw, 1, 1000) {
            Some(target) => {
                if self.input_error || target != self.config.target_fps || raw != target.to_string()
                {
                    self.set_target_fps(target, true);
                }
            }
            None => {
                self.input_error = true;
                set_visible(self.lbl_fps_err, true);
            }
        }
    }

    fn step_fps(&mut self, delta: i32) {
        let raw = get_text(self.edt_fps);
        match try_step_fps(&raw, delta) {
            Some(target) => {
                self.set_target_fps(target, true);
            }
            None => {
                self.input_error = true;
                set_visible(self.lbl_fps_err, true);
                unsafe {
                    SetFocus(self.edt_fps);
                }
            }
        }
    }

    fn update_engine_info_label(&mut self, raw: &str, severity: i32) {
        let redacted = redact_sensitive_paths(raw);
        let localized = i18n::t(self.lang, &redacted);
        self.engine_info_color = match severity {
            0 => rgb(22, 128, 61),
            1 => rgb(180, 83, 9),
            2 => rgb(185, 28, 28),
            _ => rgb(100, 110, 125),
        };
        set_text(self.lbl_engine_info, &localized);
        unsafe {
            InvalidateRect(self.lbl_engine_info, null(), 1);
        }
        if let Some(tip) = &self.tooltip {
            tip.set(self.hwnd, self.lbl_engine_info, &localized);
        }
    }

    fn refresh_engine_info(&mut self) {
        if self.offline {
            self.update_engine_info_label("引擎信息：等待选择游戏路径...", 3);
            return;
        }
        let seq = self.engine_info_seq.fetch_add(1, Ordering::AcqRel) + 1;
        let game_path = get_text(self.edt_path);
        if game_path.is_empty() {
            self.update_engine_info_label(
                "引擎信息：首次使用请点击右上角「浏览...」选择 PetitPlanet.exe",
                1,
            );
            return;
        }
        if try_normalize_game_path(&game_path).is_err() {
            self.update_engine_info_label(
                "引擎信息：路径包含非法字符，请重新选择 PetitPlanet.exe",
                2,
            );
            return;
        }
        self.update_engine_info_label("引擎信息：正在检查游戏引擎与特征码...", 3);

        let events = Arc::clone(&self.events);
        std::thread::spawn(move || {
            let (text, severity) = engine::describe_engine(&game_path);
            events.post(UiEvent::EngineInfoReady {
                seq,
                text,
                severity,
            });
        });
    }

    fn refresh_display_status(&mut self, status: Option<&str>) {
        let text = match status {
            Some(s) => format!(
                "{}{}",
                i18n::t(self.lang, "显示与优先级："),
                i18n::t(self.lang, &redact_sensitive_paths(s))
            ),
            None => i18n::t(self.lang, USAGE_TIP),
        };
        set_text(self.lbl_display, &text);
        if let Some(tip) = &self.tooltip {
            tip.set(self.hwnd, self.lbl_display, &text);
        }
    }

    fn set_pending_status(&mut self, pending: PendingStatus) {
        self.last_status_raw = None;
        self.last_status_pending = Some(pending);
        self.last_status_tone = StatusTone::Success;
        self.reapply_last_status();
    }

    fn update_status(&mut self, message: &str, tone: StatusTone) {
        let session_gen = self.engine.session_generation();
        if self.active_recovery_gen != session_gen {
            self.active_recovery_warning = None;
        }
        if self.active_priority_gen != session_gen {
            self.active_priority_warning = None;
        }
        if let Some(idx) = message.find("恢复未完成，已保留记录。") {
            self.active_recovery_warning = Some(message[idx..].to_string());
            self.active_recovery_gen = session_gen;
        }

        let is_err = matches!(tone, StatusTone::Error);
        let is_warn = matches!(tone, StatusTone::Warning);
        let mut effective = message.to_string();
        let has_rec =
            self.active_recovery_warning.is_some() && self.active_recovery_gen == session_gen;
        let has_prio =
            self.active_priority_warning.is_some() && self.active_priority_gen == session_gen;
        if has_rec
            && !is_err
            && !effective.contains("恢复未完成，已保留记录。")
            && let Some(r) = &self.active_recovery_warning
        {
            effective.push('\n');
            effective.push_str(r);
        }
        if has_prio
            && !is_err
            && !is_warn
            && let Some(p) = &self.active_priority_warning
            && !effective.contains(p.as_str())
        {
            effective.push('\n');
            effective.push_str(p);
        }
        let eff_tone = if is_err {
            StatusTone::Error
        } else if is_warn || has_rec || has_prio {
            StatusTone::Warning
        } else {
            tone
        };
        self.last_status_pending = None;
        self.last_status_raw = Some(effective);
        self.last_status_tone = eff_tone;
        self.reapply_last_status();
    }

    fn reapply_last_status(&mut self) {
        let localized = if let Some(pending) = &self.last_status_pending {
            let mut txt = i18n::format_pending_target(
                self.lang,
                pending.target,
                pending.bg_limit,
                pending.confirmed,
            );
            let session_gen = if self.active_recovery_warning.is_some()
                || self.active_priority_warning.is_some()
            {
                self.engine.session_generation()
            } else {
                0
            };
            if let Some(r) = &self.active_recovery_warning
                && self.active_recovery_gen == session_gen
            {
                txt.push('\n');
                txt.push_str(&i18n::t(self.lang, &redact_sensitive_paths(r)));
            }
            if let Some(p) = &self.active_priority_warning
                && self.active_priority_gen == session_gen
            {
                txt.push('\n');
                txt.push_str(&i18n::t(self.lang, &redact_sensitive_paths(p)));
            }
            txt
        } else if let Some(raw) = &self.last_status_raw {
            i18n::t(self.lang, &redact_sensitive_paths(raw))
        } else {
            let ready = i18n::t(self.lang, "状态：就绪");
            self.status_display_text = ready;
            self.status_color = rgb(37, 99, 235);
            set_text(self.lbl_status, &self.status_display_text);
            return;
        };

        if self.status_display_text.capacity() > 1024 {
            self.status_display_text = String::new();
        }
        self.status_display_text.clear();
        self.status_display_text
            .push_str(&i18n::t(self.lang, "状态："));
        self.status_display_text.push_str(&localized);
        self.status_color = match self.last_status_tone {
            StatusTone::Normal => rgb(37, 99, 235),
            StatusTone::Success => rgb(22, 128, 61),
            StatusTone::Warning => rgb(180, 83, 9),
            StatusTone::Error => rgb(185, 28, 28),
        };
        set_text(self.lbl_status, &self.status_display_text);
        unsafe {
            InvalidateRect(self.lbl_status, null(), 1);
        }
        if let Some(tip) = &self.tooltip {
            tip.set(self.hwnd, self.lbl_status, &self.status_display_text);
        }
        if let Some(tray) = &mut self.tray {
            let mut tip_text = format!("{APP_NAME} - {localized}");
            if let Some((end, _)) = tip_text.char_indices().nth(63) {
                tip_text.truncate(end);
            }
            tray.update_tip(tip_text);
        }
    }

    fn set_launch_controls(&mut self, can_launch: bool, label: &str, state: EngineState) {
        self.launch_enabled = can_launch;
        set_enabled(self.btn_launch, can_launch);
        set_text(self.btn_launch, label);
        unsafe {
            InvalidateRect(self.btn_launch, null(), 1);
        }
        self.tray_launch_text = if state == EngineState::MonitoringError {
            label.to_string()
        } else {
            i18n::t(self.lang, "启动游戏并解锁")
        };
    }

    fn apply_engine_state(&mut self) {
        let snap = self.engine.display_snapshot();
        self.sync_discovery(snap.state, snap.is_running);
        if self.active_recovery_gen != snap.session_generation {
            self.active_recovery_warning = None;
        }
        if self.active_priority_gen != snap.session_generation {
            self.active_priority_warning = None;
        }
        self.refresh_display_status(snap.display_status.as_deref());
        let l = self.lang;
        if self.offline {
            set_enabled(self.btn_launch, false);
            set_enabled(self.btn_attach, false);
            set_enabled(self.btn_scan, false);
            self.launch_enabled = false;
            set_text(self.btn_launch, &i18n::t(l, "启动《星布谷地》并解锁帧率"));
            set_text(self.btn_attach, &i18n::t(l, "接管已运行游戏"));
            return;
        }
        if self.busy() {
            let attach_txt = if self.pending() {
                i18n::t(l, "取消")
            } else {
                i18n::t(l, "正在清理")
            };
            set_text(self.btn_attach, &attach_txt);
            set_enabled(self.btn_attach, self.pending() && !self.closing);
            set_enabled(self.btn_scan, false);
            let btn_txt = if self.stopping {
                i18n::t(l, "正在停止…")
            } else {
                i18n::t(l, "操作处理中…")
            };
            self.set_launch_controls(false, &btn_txt, snap.state);
            return;
        }

        let attach_key = if snap.state == EngineState::MonitoringError {
            "结束本次管理"
        } else if snap.is_running {
            "停止管理"
        } else {
            "接管已运行游戏"
        };
        set_text(self.btn_attach, &i18n::t(l, attach_key));
        set_enabled(self.btn_attach, snap.state != EngineState::Launching);
        set_enabled(self.btn_scan, !snap.is_running);

        match snap.state {
            EngineState::Launching | EngineState::Initializing | EngineState::Monitoring => {
                self.set_poll_exit_timer(false);
                let txt = format!(
                    "{} · PID {} · {}",
                    i18n::t(
                        l,
                        if snap.is_attached {
                            "已接管"
                        } else {
                            "已启动"
                        }
                    ),
                    snap.active_pid,
                    i18n::t(
                        l,
                        if snap.state == EngineState::Monitoring {
                            "监控中"
                        } else {
                            "核验中"
                        }
                    )
                );
                self.set_launch_controls(false, &txt, snap.state);
            }
            EngineState::MonitoringError => {
                let can_retry = snap.can_retry;
                let txt = i18n::t(
                    l,
                    if can_retry {
                        "重新监控当前游戏"
                    } else {
                        "监控已停止，可结束本次管理"
                    },
                );
                self.set_launch_controls(can_retry, &txt, snap.state);
                self.set_poll_exit_timer(true);
            }
            EngineState::Idle | EngineState::UserStopped | EngineState::GameExited => {
                self.set_poll_exit_timer(false);
                let txt = i18n::t(l, "启动《星布谷地》并解锁帧率");
                self.set_launch_controls(true, &txt, snap.state);
            }
            EngineState::Disposing | EngineState::Disposed => {
                self.set_poll_exit_timer(false);
            }
        }
    }

    fn hide_to_tray(&mut self, show_balloon: bool) {
        if let Some(tray) = &self.tray
            && !tray.is_registered()
        {
            self.update_status(
                "系统托盘图标注册失败，最小化时将保留在任务栏。",
                StatusTone::Warning,
            );
            return;
        }
        unsafe {
            ShowWindow(self.hwnd, SW_HIDE);
        }
        if show_balloon && let Some(tray) = &self.tray {
            tray.show_balloon(
                APP_NAME,
                &i18n::t(
                    self.lang,
                    "已最小化到系统托盘，双击恢复窗口或右键快捷切换帧率。",
                ),
            );
        }
    }

    fn trace_ui(&self, phase: &str) {
        if !self.offline {
            return;
        }
        let Some(root) = lifetime::test_root() else {
            return;
        };
        static TRACE_SEQ: AtomicU64 = AtomicU64::new(0);
        let seq = TRACE_SEQ.fetch_add(1, Ordering::Relaxed) + 1;
        let ticks = std::time::SystemTime::now()
            .duration_since(std::time::UNIX_EPOCH)
            .map(|d| d.as_micros())
            .unwrap_or(0);
        let ui_val = parse_strict_int(&get_text(self.edt_fps), 1, 1000).unwrap_or(-1);
        let line = format!(
            "{ticks} seq={seq} {phase} model={} UI={ui_val}\n",
            self.config.target_fps
        );
        if let Ok(mut f) = OpenOptions::new()
            .create(true)
            .append(true)
            .open(root.join("ui.trace"))
        {
            let _ = f.write_all(line.as_bytes());
        }
    }

    fn restore_from_tray(&self) {
        self.trace_ui("restore");
        restore_hwnd(self.hwnd);
    }

    fn start_scan(&mut self, initial: bool) {
        if self.offline || self.closing || self.stopping {
            return;
        }
        if self.scanning
            || self.discovering
            || self.is_launching
            || self.engine.snapshot_with_text(false).is_running
        {
            return;
        }
        self.scanning = true;
        self.apply_engine_state();
        let epoch = self.discovery_epoch.load(Ordering::Acquire);
        let input = get_text(self.edt_path);
        let events = Arc::clone(&self.events);
        std::thread::spawn(move || {
            if initial && discovery::validate_game_executable_path(&input).is_ok() {
                events.post(UiEvent::ScanDone {
                    epoch,
                    input_path: input,
                    found: None,
                    unchanged: true,
                });
                return;
            }
            let found = discovery::find_installation();
            events.post(UiEvent::ScanDone {
                epoch,
                input_path: input,
                found,
                unchanged: false,
            });
        });
    }

    fn start_discover(&mut self, manual: bool, startup: bool) {
        let snap = self.engine.snapshot_with_text(false);
        if self.offline || self.closing || self.stopping {
            return;
        }
        if !self.ui_active()
            || self.scanning
            || self.discovering
            || self.is_launching
            || snap.is_running
            || snap.state == EngineState::MonitoringError
            || (!manual && !startup && !self.config.auto_attach)
        {
            return;
        }
        self.discovering = true;
        self.manual_discovery = manual;
        if manual {
            self.apply_engine_state();
        }
        let epoch = self.discovery_epoch.load(Ordering::Acquire);
        let request = self.config.snapshot();
        let path_text = get_text(self.edt_path);
        let events = Arc::clone(&self.events);
        std::thread::spawn(move || {
            let started = Instant::now();
            let (candidate, error, failure) = match discovery::find_single() {
                Ok(c) => (c, None, None),
                Err((err, fail)) => (None, Some(err), fail),
            };
            events.post(UiEvent::DiscoverStage1 {
                epoch,
                manual,
                startup,
                elapsed_ms: started.elapsed().as_millis() as u64,
                candidate,
                error,
                failure,
                request,
                path_text,
            });
        });
    }

    #[allow(clippy::too_many_arguments)]
    fn begin_attach_worker(
        &mut self,
        epoch: u64,
        manual: bool,
        candidate: GameCandidate,
        request: AppConfig,
        path_text: String,
        approved_identity: Option<String>,
        confirmed_retry: bool,
    ) {
        if !self.manual_discovery {
            self.manual_discovery = true;
            self.apply_engine_state();
        }
        self.update_status(
            &format!("正在核验游戏 PID {}", candidate.pid),
            StatusTone::Normal,
        );
        let engine = Arc::clone(&self.engine);
        let events = Arc::clone(&self.events);
        let epoch_arc = Arc::clone(&self.discovery_epoch);
        std::thread::spawn(move || {
            let cancelled = move || epoch != epoch_arc.load(Ordering::Acquire);
            let result = engine.attach(
                &candidate,
                &path_text,
                !manual,
                approved_identity.as_deref(),
                Some(request.clone()),
                &cancelled,
            );
            events.post(UiEvent::AttachAttemptDone {
                epoch,
                manual,
                candidate,
                request,
                path_text,
                result,
                confirmed_retry,
            });
        });
    }

    fn on_toggle_attach(&mut self) {
        if self.offline || self.closing || self.stopping {
            return;
        }
        if self.pending() {
            if self.discovering && !self.manual_discovery {
                self.update_status("自动检查正在进行，请稍后操作。", StatusTone::Warning);
                return;
            }
            self.cancel_discovery();
            self.update_status("已请求取消，等待当前操作结束。", StatusTone::Warning);
            return;
        }
        let snap = self.engine.snapshot();
        if snap.state == EngineState::MonitoringError {
            match self.engine.end_failed_management() {
                Some(key) => {
                    let has_key = key.is_some();
                    self.discovery.mark_stopped(key);
                    if !has_key {
                        self.discovery_paused = true;
                        self.set_discovery_timer(false);
                    }
                    self.cancel_discovery();
                    self.apply_engine_state();
                    self.update_status(
                        "已结束本次管理，未确认游戏退出，未关闭游戏。",
                        StatusTone::Warning,
                    );
                }
                None => {
                    self.update_status("会话尚未完成清理，请稍后重试。", StatusTone::Error);
                }
            }
        } else if snap.is_running {
            self.discovery.mark_stopped(snap.active_game_key);
            self.stopping = true;
            self.apply_engine_state();
            self.update_status("正在停止管理…", StatusTone::Normal);
            let engine = Arc::clone(&self.engine);
            let events = Arc::clone(&self.events);
            std::thread::spawn(move || {
                let (stopped, recovery_failure) = engine.stop_monitoring();
                events.post(UiEvent::StopToggleDone {
                    stopped,
                    recovery_failure,
                });
            });
        } else {
            self.start_discover(true, false);
        }
    }

    fn on_launch_click(&mut self) {
        if self.offline || self.closing || self.stopping {
            return;
        }
        if self.scanning || self.discovering {
            self.update_status("正在核验安装路径或进程，请稍后再试。", StatusTone::Warning);
            return;
        }
        if self.input_error || self.save_error {
            return;
        }
        let snap = self.engine.snapshot_with_text(false);
        if self.is_launching
            || snap.is_running
            || matches!(
                snap.state,
                EngineState::Launching | EngineState::Initializing | EngineState::Monitoring
            )
        {
            self.restore_from_tray();
            self.pending_modals.push_back(PendingModal::Info {
                title: i18n::t(self.lang, "提示"),
                text: i18n::t(self.lang, "游戏已经在运行中，可以实时修改目标帧率。"),
            });
            return;
        }

        if snap.state == EngineState::MonitoringError {
            self.is_launching = true;
            self.apply_engine_state();
            let engine = Arc::clone(&self.engine);
            let events = Arc::clone(&self.events);
            std::thread::spawn(move || {
                if engine.check_tracked_process_exited() {
                    events.post(UiEvent::RetryMonitorDone {
                        ok: true,
                        error: None,
                    });
                } else {
                    match engine.retry_monitoring() {
                        Ok(()) => events.post(UiEvent::RetryMonitorDone {
                            ok: true,
                            error: None,
                        }),
                        Err(e) => events.post(UiEvent::RetryMonitorDone {
                            ok: false,
                            error: Some(e),
                        }),
                    }
                }
            });
            return;
        }

        self.commit_pending_fps_input();
        let path_text = get_text(self.edt_path);
        let selected_path = match discovery::validate_game_executable_path(&path_text) {
            Ok(p) => p,
            Err(e) => {
                self.update_status(&e, StatusTone::Error);
                return;
            }
        };
        self.config.game_path = selected_path.clone();
        self.config.launch_args = get_text(self.edt_args).trim().to_string();
        self.config_dirty = true;
        self.flush_pending_config_save();
        if self.input_error || self.save_error {
            return;
        }

        let request = self.config.snapshot();
        let display_args = match display::launch_arguments(&request) {
            Ok(a) => a,
            Err(e) => {
                self.update_status(&e, StatusTone::Error);
                return;
            }
        };
        let arguments = format!("{}{}", request.launch_args, display_args);
        self.is_launching = true;
        self.apply_engine_state();
        let epoch = self.discovery_epoch.load(Ordering::Acquire);
        self.spawn_launch_worker(epoch, selected_path, arguments, request, None, false);
    }

    fn spawn_launch_worker(
        &self,
        epoch: u64,
        selected_path: String,
        arguments: String,
        request: AppConfig,
        approved_identity: Option<String>,
        confirmed_retry: bool,
    ) {
        let engine = Arc::clone(&self.engine);
        let events = Arc::clone(&self.events);
        let epoch_arc = Arc::clone(&self.discovery_epoch);
        std::thread::spawn(move || {
            let cancelled = move || epoch != epoch_arc.load(Ordering::Acquire);
            let result = engine.start_launch_attempt(
                &selected_path,
                &arguments,
                approved_identity.as_deref(),
                Some(request.clone()),
                &cancelled,
            );
            events.post(UiEvent::LaunchAttemptDone {
                epoch,
                selected_path,
                arguments,
                request,
                result,
                confirmed_retry,
            });
        });
    }

    fn apply_options_result(&mut self, cfg_copy: AppConfig, res: OptionsResult) {
        apply_options_writeback(&mut self.config, &cfg_copy, &res);
        if res.lang_changed {
            self.refresh_language();
        }
        if res.saved {
            self.config_dirty = false;
            self.save_error = false;
            self.discovery.reset(false);
            if let Some(warn) = res.cleanup_warning {
                self.update_status(&warn, StatusTone::Warning);
            } else {
                self.update_status("设置将在下次启动或接管时应用。", StatusTone::Normal);
            }
        }
    }

    fn on_close_requested(&mut self, user_closing: bool) {
        if self.finished {
            unsafe {
                DestroyWindow(self.hwnd);
            }
            return;
        }
        if self.closing {
            return;
        }
        let forced = self.force_exit;
        self.force_exit = false;
        let resume_discovery = self.restore_discovery_on_cancel;
        self.restore_discovery_on_cancel = false;

        // Match v1.0.4 Lite (`MainForm.cs` `CloseReason.UserClosing`):
        // clicking X / Alt+F4 / SysMenu Close (`WM_SYSCOMMAND(SC_CLOSE)`) hides to tray when configured;
        // external `WM_CLOSE` (Task Manager / `Process.CloseMainWindow()`) or Tray Exit exits cleanly.
        if !forced && user_closing && self.config.minimize_to_tray_on_close {
            if resume_discovery && !self.offline && self.config.auto_attach {
                self.refresh_discovery();
            }
            self.hide_to_tray(!self.offline);
            return;
        }

        if parse_strict_int(&get_text(self.edt_fps), 1, 1000).is_none() {
            if resume_discovery && !self.offline && self.config.auto_attach {
                self.refresh_discovery();
            }
            self.restore_from_tray();
            unsafe {
                SetFocus(self.edt_fps);
            }
            self.update_status(
                "请输入有效整数或按 Esc 取消输入，再退出。",
                StatusTone::Error,
            );
            return;
        }
        self.commit_pending_fps_input();
        let trimmed_args = get_text(self.edt_args).trim().to_string();
        if self.config.launch_args != trimmed_args {
            self.config.launch_args = trimmed_args;
            self.config_dirty = true;
        }
        if !self.flush_pending_config_save() {
            self.restore_from_tray();
            if self.unsaved_close_confirm_pending {
                return;
            }
            self.unsaved_close_confirm_pending = true;
            let prompt = format!(
                "{}\n{}",
                self.status_display_text,
                i18n::t(self.lang, "另存本次设置并退出？选择“否”返回编辑。")
            );
            self.pending_modals
                .push_back(PendingModal::UnsavedCloseConfirm {
                    prompt,
                    resume_discovery,
                });
            return;
        }

        self.begin_shutdown_sequence(resume_discovery);
    }

    fn begin_shutdown_sequence(&mut self, resume_discovery: bool) {
        if self.finished || self.closing {
            return;
        }
        self.closing = true;
        self.cancel_discovery();
        set_enabled(self.hwnd, false);
        self.tray_menu_enabled = false;
        self.restore_discovery_on_cancel = self.discovery_timer_on || resume_discovery;
        self.set_discovery_timer(false);
        self.set_poll_exit_timer(false);
        self.apply_engine_state();

        // Match v1.0.4 `SessionCommands.ShutdownAsync`: wait up to 5000ms for in-flight
        // scanning / discovery / launch / stop operations to drain before stopping the engine.
        if self.pending() || self.stopping {
            self.shutdown_drain_start = Some(Instant::now());
            unsafe {
                SetTimer(self.hwnd, TIMER_SHUTDOWN_DRAIN, 40, None);
            }
            return;
        }
        self.spawn_shutdown_stop();
    }

    fn spawn_shutdown_stop(&mut self) {
        self.shutdown_drain_start = None;
        unsafe {
            KillTimer(self.hwnd, TIMER_SHUTDOWN_DRAIN);
        }
        let offline = self.offline;
        let stop_attempted = self.stop_attempted_offline;
        self.stop_attempted_offline = true;
        let engine = Arc::clone(&self.engine);
        let events = Arc::clone(&self.events);
        std::thread::spawn(move || {
            if offline
                && !stop_attempted
                && let Ok(mode) = std::env::var("PP_UI_STOP")
            {
                if mode == "timeout" {
                    events.post(UiEvent::ShutdownDone {
                        stopped: false,
                        error: None,
                    });
                    return;
                }
                if mode == "throw" {
                    events.post(UiEvent::ShutdownDone {
                        stopped: false,
                        error: Some("模拟清理异常".to_string()),
                    });
                    return;
                }
            }
            let (stopped, error) = engine.stop_monitoring();
            events.post(UiEvent::ShutdownDone {
                stopped: stopped && error.is_none(),
                error,
            });
        });
    }

    fn on_shutdown_drain_tick(&mut self) {
        if !self.closing || self.finished {
            self.shutdown_drain_start = None;
            unsafe {
                KillTimer(self.hwnd, TIMER_SHUTDOWN_DRAIN);
            }
            return;
        }
        if !self.pending() && !self.stopping {
            self.spawn_shutdown_stop();
            return;
        }
        let timed_out = self
            .shutdown_drain_start
            .is_some_and(|t| t.elapsed() >= Duration::from_millis(SHUTDOWN_DRAIN_TIMEOUT_MS));
        if timed_out {
            self.shutdown_drain_start = None;
            unsafe {
                KillTimer(self.hwnd, TIMER_SHUTDOWN_DRAIN);
            }
            self.closing = false;
            set_enabled(self.hwnd, true);
            self.tray_menu_enabled = true;
            self.restore_discovery_on_cancel = false;
            self.set_poll_exit_timer(
                self.engine.snapshot_with_text(false).state == EngineState::MonitoringError,
            );
            self.update_status(
                "取消操作超时，仍在等待清理。请稍后再次退出。",
                StatusTone::Error,
            );
            self.apply_engine_state();
            self.restore_from_tray();
        }
    }

    fn on_end_session(&mut self, ending: bool) {
        if !ending || self.finished {
            return;
        }
        self.finished = true;
        self.closing = true;
        self.cancel_discovery();
        self.set_discovery_timer(false);
        self.set_poll_exit_timer(false);
        unsafe {
            KillTimer(self.hwnd, self.fps_timer_id);
        }
        if let Some(tray) = &mut self.tray {
            tray.remove();
        }
        // Commit a pending valid step; on failure keep the existing session draft path.
        if self.config_dirty && !self.input_error && !self.save_error {
            self.flush_pending_config_save();
        }
        let parsed = parse_strict_int(&get_text(self.edt_fps), 1, 1000);
        let trimmed_args = get_text(self.edt_args).trim().to_string();
        if self.config_dirty
            || self.save_error
            || parsed.is_some_and(|v| v != self.config.target_fps)
            || self.config.launch_args != trimmed_args
        {
            let mut draft = self.config.snapshot();
            if let Some(v) = parsed {
                draft.target_fps = v;
            }
            draft.launch_args = trimmed_args;
            if let Err(feedback) = config_store::preserve_draft(&draft) {
                logger::log_warning("SessionDraft", &feedback);
            }
        }
        self.engine.dispose();
        unsafe {
            DestroyWindow(self.hwnd);
        }
    }

    fn drain_events(&mut self) {
        let items = self.events.drain();
        for ev in items {
            self.handle_event(ev);
        }
    }

    fn handle_event(&mut self, ev: UiEvent) {
        match ev {
            UiEvent::EngineInfoReady {
                seq,
                text,
                severity,
            } => {
                if seq == self.engine_info_seq.load(Ordering::Acquire) {
                    self.update_engine_info_label(&text, severity);
                }
            }
            UiEvent::EngineStatus {
                generation,
                message,
                severity,
            } => {
                let snap = self.engine.display_snapshot();
                if generation != snap.session_generation {
                    return;
                }
                match severity {
                    StatusSeverity::Warning => {
                        let (rec_gen, rec_msg, prio_gen, prio_msg) = self.engine.last_warnings();
                        if rec_msg.as_deref() == Some(message.as_str()) && rec_gen == generation {
                            self.active_recovery_warning = rec_msg;
                            self.active_recovery_gen = generation;
                            self.refresh_display_status(snap.display_status.as_deref());
                            let combined = if snap.state == EngineState::UserStopped {
                                format!("已停止管理，游戏将继续运行。\n{message}")
                            } else {
                                message
                            };
                            self.update_status(&combined, StatusTone::Warning);
                            return;
                        }
                        if prio_msg.as_deref() == Some(message.as_str()) && prio_gen == generation {
                            self.active_priority_warning = prio_msg;
                            self.active_priority_gen = generation;
                            self.refresh_display_status(snap.display_status.as_deref());
                            self.update_status(&message, StatusTone::Warning);
                            return;
                        }
                        self.refresh_display_status(snap.display_status.as_deref());
                        self.update_status(&message, StatusTone::Warning);
                    }
                    StatusSeverity::Info | StatusSeverity::Error => {
                        let is_err = severity == StatusSeverity::Error;
                        if is_err && message.starts_with("恢复未完成，已保留记录。") {
                            return;
                        }
                        if !is_err {
                            let (_, _, prio_gen, prio_msg) = self.engine.last_warnings();
                            if prio_gen == generation
                                && prio_msg.as_deref() == Some(message.as_str())
                            {
                                return;
                            }
                        }
                        if (!is_err && snap.state == EngineState::MonitoringError)
                            || snap.state == EngineState::UserStopped
                        {
                            return;
                        }
                        self.refresh_display_status(snap.display_status.as_deref());
                        self.update_status(
                            &message,
                            if is_err {
                                StatusTone::Error
                            } else {
                                StatusTone::Success
                            },
                        );
                    }
                }
            }
            UiEvent::EngineStateChanged => self.apply_engine_state(),
            UiEvent::EngineGameExited => {
                let snap = self.engine.snapshot_with_text(false);
                if snap.state != EngineState::GameExited {
                    return;
                }
                self.apply_engine_state();
                if snap.close_after_exit && self.options_open {
                    self.deferred_exit = Some(snap.session_generation);
                    return;
                }
                if snap.close_after_exit
                    && !self.save_error
                    && self.active_recovery_warning.is_none()
                {
                    self.restore_discovery_on_cancel = self.discovery_timer_on;
                    self.set_discovery_timer(false);
                    self.force_exit = true;
                    self.on_close_requested(false);
                }
            }
            UiEvent::ScanDone {
                epoch,
                input_path,
                found,
                unchanged,
            } => {
                self.scanning = false;
                let was_startup = self.startup_scan_pending;
                self.startup_scan_pending = false;
                self.apply_engine_state();
                if self.finished || self.closing {
                    return;
                }
                if epoch == self.discovery_epoch.load(Ordering::Acquire)
                    && input_path == get_text(self.edt_path)
                    && !unchanged
                    && !self.engine.snapshot_with_text(false).is_running
                {
                    match found {
                        Some(p) => {
                            self.apply_game_path(&p);
                            self.update_status("已识别并验证游戏安装路径。", StatusTone::Success);
                        }
                        None => {
                            self.update_status(
                                "未识别到通过验证的安装路径，请手动浏览。",
                                StatusTone::Warning,
                            );
                        }
                    }
                }
                // Chain startup running-game detection AFTER initial scan completes (matches v1.0.4 MainForm.cs).
                if was_startup && !self.offline && !self.closing && !self.finished {
                    self.start_discover(false, true);
                }
            }
            UiEvent::DiscoverStage1 {
                epoch,
                manual,
                startup,
                elapsed_ms,
                candidate,
                mut error,
                failure,
                request,
                path_text,
            } => {
                if self.finished
                    || epoch != self.discovery_epoch.load(Ordering::Acquire)
                    || !self.ui_active()
                    || self.engine.snapshot_with_text(false).is_running
                {
                    self.finish_discover();
                    return;
                }
                let Some(game) = candidate else {
                    self.discovery.begin_observation(None);
                    if let Some(fail) = failure
                        && fail.state != ModuleState::Unknown
                    {
                        let pause = self.config.auto_attach;
                        if pause {
                            self.discovery_paused = true;
                            self.set_discovery_timer(false);
                        }
                        let line = fail.format_log(
                            if manual { "Attach" } else { "AutoAttach" },
                            "Discovery",
                            elapsed_ms as i64,
                            0,
                            "Unknown",
                            if pause { "Paused" } else { "Rejected" },
                        );
                        logger::log_warning("Module", &line);
                        if pause && let Some(ref mut e) = error {
                            e.push_str(" 自动发现已暂停，请手动重新开启。");
                        }
                    }
                    if let Some(err) = error {
                        self.update_status(&err, StatusTone::Error);
                    } else if manual {
                        self.update_status("未找到运行中的游戏。", StatusTone::Normal);
                    }
                    self.finish_discover();
                    return;
                };

                if !manual && self.discovery.is_ignored(&game) {
                    self.finish_discover();
                    return;
                }
                if request.window_mode == WindowMode::Exclusive {
                    self.discovery.mark_handled(&game);
                    self.update_status(
                        "接管不支持独占全屏，请先在显示设置中更改模式。",
                        StatusTone::Warning,
                    );
                    self.finish_discover();
                    return;
                }
                if startup && !self.config.auto_attach {
                    let prompt = i18n::t(
                        self.lang,
                        &format!("游戏已启动，是否接管？ PID {}", game.pid),
                    );
                    self.pending_modals
                        .push_back(PendingModal::StartupAttachConfirm {
                            epoch,
                            candidate: game,
                            request,
                            path_text,
                            prompt,
                        });
                    return;
                }
                if !manual {
                    let decision = self.discovery.begin_observation(Some(&game));
                    match decision {
                        DiscoveryDecision::Attach => {
                            let events = Arc::clone(&self.events);
                            let g2 = game.clone();
                            std::thread::spawn(move || {
                                let probe = discovery::inspect_module(&g2);
                                events.post(UiEvent::DiscoverProbeDone {
                                    epoch,
                                    candidate: g2,
                                    probe,
                                    elapsed_ms,
                                    request,
                                    path_text,
                                });
                            });
                            return;
                        }
                        DiscoveryDecision::Debounce => {
                            self.update_status(
                                &format!(
                                    "发现游戏 PID {}，即将验证并接管。可取消自动接管。",
                                    game.pid
                                ),
                                StatusTone::Normal,
                            );
                            self.finish_discover();
                            return;
                        }
                        DiscoveryDecision::WaitForModule => {
                            self.update_status(
                                &format!("正在等待 PID {} 加载 UnityPlayer.dll…", game.pid),
                                StatusTone::Normal,
                            );
                            self.finish_discover();
                            return;
                        }
                        DiscoveryDecision::Timeout => {
                            self.update_status(
                                "等待游戏模块超时或权限不足，请手动接管。",
                                StatusTone::Error,
                            );
                            self.finish_discover();
                            return;
                        }
                        DiscoveryDecision::Ignore => {
                            self.finish_discover();
                            return;
                        }
                    }
                }
                self.discovery.mark_handled(&game);
                self.begin_attach_worker(epoch, manual, game, request, path_text, None, false);
            }
            UiEvent::DiscoverProbeDone {
                epoch,
                candidate,
                probe,
                elapsed_ms,
                request,
                path_text,
            } => {
                if self.finished
                    || epoch != self.discovery_epoch.load(Ordering::Acquire)
                    || !self.ui_active()
                    || !self.config.auto_attach
                {
                    self.finish_discover();
                    return;
                }
                if probe.state == ModuleState::Absent {
                    match self.discovery.wait_for_module(&candidate) {
                        DiscoveryDecision::WaitForModule => {
                            self.update_status(
                                &format!("正在等待 PID {} 加载 UnityPlayer.dll…", candidate.pid),
                                StatusTone::Normal,
                            );
                        }
                        DiscoveryDecision::Timeout => {
                            self.update_status(
                                "等待游戏模块超时或权限不足，请手动接管。",
                                StatusTone::Error,
                            );
                        }
                        _ => {}
                    }
                    self.finish_discover();
                    return;
                }
                if probe.state != ModuleState::Found {
                    self.discovery.mark_handled(&candidate);
                    let line = probe.format_log(
                        "AutoAttach",
                        "Discovery",
                        elapsed_ms as i64,
                        0,
                        "Unknown",
                        "Rejected",
                    );
                    logger::log_warning("Module", &line);
                    self.update_status(&probe.message(), StatusTone::Error);
                    self.finish_discover();
                    return;
                }
                self.discovery.mark_handled(&candidate);
                self.begin_attach_worker(epoch, false, candidate, request, path_text, None, false);
            }
            UiEvent::AttachAttemptDone {
                epoch,
                manual,
                candidate,
                request,
                path_text,
                result,
                confirmed_retry,
            } => {
                let cancelled = epoch != self.discovery_epoch.load(Ordering::Acquire);
                if self.finished || cancelled {
                    self.finish_discover();
                    return;
                }
                match result {
                    Ok(()) => {
                        self.apply_engine_state();
                        self.finish_discover();
                    }
                    Err(LaunchAttemptError::NeedsConfirmation {
                        prompt_identity,
                        message,
                    }) if !confirmed_retry && manual => {
                        let err_txt = redact_sensitive_paths(&message);
                        let msg = format!(
                            "{}\n{}",
                            i18n::t(self.lang, &err_txt),
                            i18n::t(self.lang, "仅在信任这两个文件时确认接管。")
                        );
                        self.pending_modals
                            .push_back(PendingModal::AttachTrustConfirm {
                                epoch,
                                candidate,
                                request,
                                path_text,
                                prompt_identity,
                                msg,
                            });
                    }
                    Err(LaunchAttemptError::NeedsConfirmation { message, .. })
                    | Err(LaunchAttemptError::Failed { message, .. }) => {
                        self.update_status(
                            if message.is_empty() {
                                "已取消接管。"
                            } else {
                                &message
                            },
                            StatusTone::Error,
                        );
                        self.finish_discover();
                    }
                }
            }
            UiEvent::LaunchAttemptDone {
                epoch,
                selected_path,
                arguments,
                request,
                result,
                confirmed_retry,
            } => {
                let cancelled = epoch != self.discovery_epoch.load(Ordering::Acquire);
                if self.finished || self.closing {
                    self.is_launching = false;
                    self.apply_engine_state();
                    return;
                }
                if cancelled {
                    self.is_launching = false;
                    match result {
                        Ok(true) => self.apply_engine_state(),
                        Err(LaunchAttemptError::Failed { created: true, .. }) => {
                            let st = self.engine.snapshot_with_text(false).state;
                            if matches!(
                                st,
                                EngineState::Idle
                                    | EngineState::GameExited
                                    | EngineState::UserStopped
                            ) {
                                self.update_status(
                                    "游戏进程已创建，工具未接管。若游戏仍在运行，可选择‘接管已运行游戏’。",
                                    StatusTone::Warning,
                                );
                            }
                        }
                        _ => {}
                    }
                    self.apply_engine_state();
                    return;
                }
                match result {
                    Ok(_) => {
                        self.is_launching = false;
                        self.apply_engine_state();
                        if request.minimize_on_launch {
                            self.hide_to_tray(true);
                        }
                    }
                    Err(LaunchAttemptError::NeedsConfirmation {
                        prompt_identity,
                        message,
                    }) if !confirmed_retry => {
                        self.restore_from_tray();
                        let err_redacted = redact_sensitive_paths(&message);
                        let prompt = format!(
                            "{}\n\n{}",
                            i18n::t(self.lang, &err_redacted),
                            i18n::t(
                                self.lang,
                                "说明：仅当您确认 PetitPlanet.exe 与 UnityPlayer.dll 均为可信原版文件时选择“是”继续（此确认仅对本次启动有效，不会写入配置文件，且不会跳过 PE、特征码、初始值及内存边界校验）。"
                            )
                        );
                        self.pending_modals
                            .push_back(PendingModal::LaunchTrustConfirm {
                                epoch,
                                selected_path,
                                arguments,
                                request,
                                prompt_identity,
                                prompt,
                            });
                    }
                    Err(LaunchAttemptError::NeedsConfirmation { message, .. })
                    | Err(LaunchAttemptError::Failed { message, .. }) => {
                        self.is_launching = false;
                        let err_str = if message.is_empty() {
                            "未知错误".to_string()
                        } else {
                            message
                        };
                        self.update_status(&format!("错误：{err_str}"), StatusTone::Error);
                        self.pending_modals.push_back(PendingModal::Info {
                            title: i18n::t(self.lang, "启动失败"),
                            text: i18n::t(self.lang, &redact_sensitive_paths(&err_str)),
                        });
                        self.apply_engine_state();
                    }
                }
            }
            UiEvent::RetryMonitorDone { ok, error } => {
                self.is_launching = false;
                if !ok && let Some(e) = error {
                    self.update_status(&e, StatusTone::Error);
                }
                self.apply_engine_state();
            }
            UiEvent::StopToggleDone {
                stopped,
                recovery_failure,
            } => {
                self.stopping = false;
                self.apply_engine_state();
                if !stopped {
                    self.update_status("停止超时，请等待现有会话清理。", StatusTone::Error);
                } else if let Some(rf) = recovery_failure {
                    self.update_status(
                        &format!("已停止管理，游戏将继续运行。\n{rf}"),
                        StatusTone::Warning,
                    );
                } else {
                    self.update_status("已停止管理，游戏将继续运行。", StatusTone::Success);
                }
            }
            UiEvent::ShutdownDone { stopped, error } => {
                if self.finished {
                    return;
                }
                if !stopped {
                    self.closing = false;
                    set_enabled(self.hwnd, true);
                    self.tray_menu_enabled = true;
                    if let Some(err) = error {
                        if err.contains("恢复未完成") {
                            let mut manager = pp_win32::display::DisplayManager::new(None);
                            let _ = manager.recover();
                            if matches!(
                                pp_win32::display::recovery_journal_path().try_exists(),
                                Ok(false)
                            ) {
                                if let Some(tray) = &mut self.tray {
                                    tray.remove();
                                }
                                self.finished = true;
                                self.engine.dispose();
                                unsafe {
                                    DestroyWindow(self.hwnd);
                                }
                                return;
                            }
                        }
                        self.update_status(&err, StatusTone::Error);
                    } else {
                        self.update_status(
                            "停止超时，后台清理尚未完成。请稍后再次退出。",
                            StatusTone::Error,
                        );
                    }
                    self.restore_discovery_on_cancel = false;
                    self.set_poll_exit_timer(
                        self.engine.snapshot_with_text(false).state == EngineState::MonitoringError,
                    );
                    self.apply_engine_state();
                    self.restore_from_tray();
                    return;
                }
                self.finished = true;
                if let Some(tray) = &mut self.tray {
                    tray.remove();
                }
                self.engine.dispose();
                unsafe {
                    DestroyWindow(self.hwnd);
                }
            }
        }
    }

    fn finish_discover(&mut self) {
        let update = self.manual_discovery || self.closing;
        self.discovering = false;
        self.manual_discovery = false;
        if update {
            self.apply_engine_state();
        }
    }

    fn cleanup_resources(&mut self) {
        self.set_discovery_timer(false);
        self.set_poll_exit_timer(false);
        unsafe {
            if !self.hwnd.is_null() {
                KillTimer(self.hwnd, TIMER_SHUTDOWN_DRAIN);
            }
        }
        if let Some(tray) = &mut self.tray {
            tray.remove();
        }
        self.engine.dispose();
        unsafe {
            if !self.bg_brush.is_null() {
                DeleteObject(self.bg_brush as _);
                self.bg_brush = null_mut();
            }
        }
        self.app_icon = null_mut();
    }
}

fn browse_game_exe_modal(owner: HWND, lang: Lang, current_path: &str) -> Option<String> {
    let mut file_buf = vec![0u16; 32768];
    let filter_src = match lang {
        Lang::ZhCn => {
            "游戏主程序 (PetitPlanet.exe)\0PetitPlanet.exe\0可执行文件 (*.exe)\0*.exe\0\0"
        }
        Lang::En => {
            "PetitPlanet executable (PetitPlanet.exe)\0PetitPlanet.exe\0Executables (*.exe)\0*.exe\0\0"
        }
    };
    let filter_w: Vec<u16> = filter_src.encode_utf16().collect();
    let title_w = to_wide_null(&i18n::t(lang, "选择《星布谷地》主程序 PetitPlanet.exe"));

    let init_dir_w = discovery::validate_game_executable_path(current_path)
        .ok()
        .and_then(|p| {
            Path::new(&p)
                .parent()
                .map(|d| to_wide_null(&d.to_string_lossy()))
        });

    let mut ofn: OPENFILENAMEW = unsafe { std::mem::zeroed() };
    ofn.lStructSize = std::mem::size_of::<OPENFILENAMEW>() as u32;
    ofn.hwndOwner = owner;
    ofn.lpstrFilter = filter_w.as_ptr();
    ofn.lpstrFile = file_buf.as_mut_ptr();
    ofn.nMaxFile = file_buf.len() as u32;
    ofn.lpstrTitle = title_w.as_ptr();
    if let Some(dir) = &init_dir_w {
        ofn.lpstrInitialDir = dir.as_ptr();
    }
    ofn.Flags = OFN_FILEMUSTEXIST | OFN_PATHMUSTEXIST | OFN_HIDEREADONLY | OFN_NOCHANGEDIR;

    let ok = unsafe { GetOpenFileNameW(&mut ofn) != 0 };
    if ok {
        let chosen = from_wide_nul(&file_buf);
        if !chosen.is_empty() {
            return Some(chosen);
        }
    }
    None
}

unsafe extern "system" fn main_wndproc(
    hwnd: HWND,
    msg: u32,
    wparam: WPARAM,
    lparam: LPARAM,
) -> LRESULT {
    let ptr = unsafe { GetWindowLongPtrW(hwnd, GWLP_USERDATA) as *const LiteHost };
    if ptr.is_null() {
        return unsafe { DefWindowProcW(hwnd, msg, wparam, lparam) };
    }
    let host = unsafe { &*ptr };

    // 1. Re-entrancy-safe messages that read ONLY `PaintState` (zero RefCell borrow).
    match msg {
        WM_DRAWITEM => {
            let dis = unsafe { &*(lparam as *const DRAWITEMSTRUCT) };
            host.paint.draw_owner_button(dis);
            return 1;
        }
        WM_ERASEBKGND => {
            let hdc = wparam as HDC;
            let hc = is_high_contrast();
            unsafe {
                let mut rc: RECT = std::mem::zeroed();
                GetClientRect(hwnd, &mut rc);
                let brush = if !host.paint.bg_brush.get().is_null() && !hc {
                    host.paint.bg_brush.get()
                } else {
                    GetSysColorBrush(COLOR_BTNFACE)
                };
                FillRect(hdc, &rc, brush);
            }
            return 1;
        }
        WM_CTLCOLORSTATIC | WM_CTLCOLORBTN => {
            let hdc = wparam as HDC;
            let ctrl = lparam as HWND;
            let hc = is_high_contrast();
            unsafe {
                SetBkMode(hdc, TRANSPARENT as i32);
                let color = if hc {
                    GetSysColor(COLOR_WINDOWTEXT)
                } else if ctrl == host.paint.lbl_status.get() {
                    host.paint.status_color.get()
                } else if ctrl == host.paint.lbl_engine_info.get() {
                    host.paint.engine_info_color.get()
                } else if ctrl == host.paint.lbl_fps_err.get() {
                    rgb(185, 28, 28)
                } else if ctrl == host.paint.lbl_display.get() {
                    rgb(100, 110, 125)
                } else {
                    rgb(45, 50, 60)
                };
                SetTextColor(hdc, color);
                let bg = host.paint.bg_brush.get();
                return if !bg.is_null() && !hc {
                    bg as LRESULT
                } else {
                    GetSysColorBrush(COLOR_BTNFACE) as LRESULT
                };
            }
        }
        WM_SYSCOMMAND => {
            if (wparam & 0xFFF0) == SC_CLOSE_CMD {
                host.paint.user_closing.set(true);
                let res = unsafe { DefWindowProcW(hwnd, msg, wparam, lparam) };
                host.paint.user_closing.set(false);
                return res;
            }
            return unsafe { DefWindowProcW(hwnd, msg, wparam, lparam) };
        }
        WM_QUERYENDSESSION => return 1,
        WM_DESTROY => {
            unsafe {
                PostQuitMessage(0);
            }
            return 0;
        }
        _ => {}
    }

    // 2. Modal tray context menu: snapshot under short borrow, release borrow, then run TrackPopupMenuEx.
    if msg == WM_TRAY_CALLBACK {
        let event = (lparam & 0xFFFF) as u32;
        if event == WM_LBUTTONDBLCLK {
            unsafe {
                PostMessageW(hwnd, WM_APP_RESTORE, 0, 0);
            }
            return 0;
        }
        if event == WM_RBUTTONUP || event == WM_CONTEXTMENU {
            let menu_snap = host.app.try_borrow().ok().and_then(|app| {
                app.tray.as_ref().map(|_| {
                    (
                        app.lang,
                        app.status_display_text.clone(),
                        app.tray_launch_text.clone(),
                        app.launch_enabled,
                        app.tray_menu_enabled,
                    )
                })
            });
            if let Some((lang, status, launch_txt, launch_en, menu_en)) = menu_snap {
                show_tray_context_menu(hwnd, lang, &status, &launch_txt, launch_en, menu_en);
            }
        }
        return 0;
    }

    // 3. Modal file browse & options dialogs: guard `modal_active` across the entire nested loop
    // so `drain_pending_modals` can never stack a `MessageBoxW` over Browse/Settings or prematurely
    // re-enable the tray menu mid-dialog (R1-D02 / R1-D03). Drain any queued modals after closing.
    if msg == WM_COMMAND {
        let id = (wparam & 0xFFFF) as u16;
        let code = ((wparam >> 16) & 0xFFFF) as u32;
        if id == IDC_BTN_BROWSE && code == BN_CLICKED {
            if host.paint.modal_active.replace(true) {
                return 0;
            }
            let has_modals = {
                let _modal_guard = ModalGuard(&host.paint.modal_active);
                let browse_ctx = host.app.try_borrow_mut().ok().and_then(|mut app| {
                    if app.offline || app.closing || app.finished {
                        None
                    } else {
                        app.tray_menu_enabled = false;
                        app.sync_paint(&host.paint);
                        Some((app.lang, get_text(app.edt_path)))
                    }
                });
                if let Some((lang, cur)) = browse_ctx {
                    let chosen = browse_game_exe_modal(hwnd, lang, &cur);
                    host.app
                        .try_borrow_mut()
                        .ok()
                        .map(|mut app| {
                            app.tray_menu_enabled = !app.closing && !app.finished;
                            if !app.closing
                                && !app.finished
                                && let Some(ref p) = chosen
                            {
                                app.apply_game_path(p);
                            }
                            app.sync_paint(&host.paint);
                            !app.pending_modals.is_empty()
                        })
                        .unwrap_or(false)
                } else {
                    false
                }
            };
            if has_modals {
                drain_pending_modals(hwnd, host);
            }
            return 0;
        }
        if id == IDC_BTN_SETTINGS && code == BN_CLICKED {
            if host.paint.modal_active.replace(true) {
                return 0;
            }
            let has_modals = {
                let _modal_guard = ModalGuard(&host.paint.modal_active);
                let opts_ctx = host.app.try_borrow_mut().ok().and_then(|mut app| {
                    if app.closing || app.finished {
                        return None;
                    }
                    if app.input_error {
                        unsafe {
                            SetFocus(app.edt_fps);
                        }
                        return None;
                    }
                    // Flush pending FPS/args edits and disable tray quick-FPS menu before snapshotting
                    // so the on-disk config revision cannot advance behind the options dialog (R1-D03).
                    app.commit_pending_fps_input();
                    if app.input_error {
                        unsafe {
                            SetFocus(app.edt_fps);
                        }
                        app.sync_paint(&host.paint);
                        return None;
                    }
                    let trimmed_args = get_text(app.edt_args).trim().to_string();
                    if app.config.launch_args != trimmed_args {
                        app.config.launch_args = trimmed_args;
                        app.config_dirty = true;
                    }
                    app.flush_pending_config_save();
                    app.tray_menu_enabled = false;
                    app.sync_paint(&host.paint);
                    app.options_open = true;
                    app.set_discovery_timer(false);
                    Some(app.config.snapshot())
                });
                if let Some(mut cfg_copy) = opts_ctx {
                    let res = show_options_dialog(hwnd, &mut cfg_copy);
                    host.app
                        .try_borrow_mut()
                        .ok()
                        .map(|mut app| {
                            app.tray_menu_enabled = !app.closing && !app.finished;
                            if !app.finished {
                                app.options_open = false;
                                let safe = !res.failed && res.cleanup_warning.is_none();
                                app.apply_options_result(cfg_copy, res);
                                app.refresh_discovery();
                                if let Some(id) = app.deferred_exit.take() {
                                    let now = app.engine.snapshot_with_text(false);
                                    if safe
                                        && now.session_generation == id
                                        && now.state == EngineState::GameExited
                                        && now.close_after_exit
                                        && !app.save_error
                                        && !app.config_dirty
                                        && !app.input_error
                                    {
                                        app.handle_event(UiEvent::EngineGameExited);
                                    } else if !app.closing {
                                        app.restore_from_tray();
                                    }
                                }
                            }
                            app.sync_paint(&host.paint);
                            !app.pending_modals.is_empty()
                        })
                        .unwrap_or(false)
                } else {
                    false
                }
            };
            if has_modals {
                drain_pending_modals(hwnd, host);
            }
            return 0;
        }
    }

    // 4. All other stateful messages acquire `RefCell::try_borrow_mut()` (guaranteed zero aliasing UB).
    let Ok(mut app) = host.app.try_borrow_mut() else {
        if msg == WM_APP_QUEUE {
            host.paint.pending_queue_drain.set(true);
            return 0;
        }
        return unsafe { DefWindowProcW(hwnd, msg, wparam, lparam) };
    };

    let leaving = app.closing || app.finished;
    if let Some(tray) = &mut app.tray {
        let tb_msg = tray.taskbar_created_msg();
        if tb_msg != 0 && msg == tb_msg {
            if leaving {
                return 0;
            }
            if !tray.register() {
                unsafe {
                    SetTimer(hwnd, TIMER_TRAY_RETRY, 1000, None);
                }
            }
            return 0;
        }
    }

    let mut fallback_defproc = false;
    match msg {
        WM_APP_QUEUE => {
            app.drain_events();
        }
        WM_APP_RESTORE => {
            app.restore_from_tray();
        }
        WM_APP_FPS_KEY => {
            let vk = wparam as u16;
            if vk == VK_ESCAPE {
                let target = app.config.target_fps;
                app.set_target_fps(target, false);
            } else if vk == VK_RETURN {
                app.commit_pending_fps_input();
                app.flush_pending_config_save();
            } else if vk == VK_UP {
                app.step_fps(1);
            } else if vk == VK_DOWN {
                app.step_fps(-1);
            }
        }
        WM_COMMAND => {
            let id = (wparam & 0xFFFF) as u16;
            let code = ((wparam >> 16) & 0xFFFF) as u32;
            if (IDC_PRESET_BASE..IDC_PRESET_BASE + 1000).contains(&id) && code == BN_CLICKED {
                let fps = (id - IDC_PRESET_BASE) as i32;
                app.set_target_fps(fps, true);
                app.commit_pending_fps_input();
                app.flush_pending_config_save();
            } else if (IDM_TRAY_FPS_BASE..IDM_TRAY_FPS_BASE + 1000).contains(&id) {
                let fps = (id - IDM_TRAY_FPS_BASE) as i32;
                app.set_target_fps(fps, true);
                app.commit_pending_fps_input();
                app.flush_pending_config_save();
            } else {
                match (id, code) {
                    (IDM_TRAY_SHOW, _) => app.restore_from_tray(),
                    (IDM_TRAY_LAUNCH, _) | (IDC_BTN_LAUNCH, BN_CLICKED) => app.on_launch_click(),
                    (IDM_TRAY_EXIT, _) => {
                        app.force_exit = true;
                        app.on_close_requested(false);
                    }
                    (IDC_CLEAR_PATH, BN_CLICKED) if !app.offline && !app.closing => {
                        app.cancel_discovery();
                        app.config.game_path.clear();
                        set_text(app.edt_path, "");
                        app.save_config_safely();
                        app.refresh_engine_info();
                    }
                    (IDC_BTN_SCAN, BN_CLICKED) => app.start_scan(false),
                    (IDC_BTN_ATTACH, BN_CLICKED) => app.on_toggle_attach(),
                    (IDC_BTN_FPS_UP, BN_CLICKED) => app.step_fps(1),
                    (IDC_BTN_FPS_DOWN, BN_CLICKED) => app.step_fps(-1),
                    (IDC_CHK_AUTO_ATTACH, BN_CLICKED) if !app.loading_ui => {
                        app.cancel_discovery();
                        let checked = is_checked(app.chk_auto_attach);
                        app.config.auto_attach = checked;
                        app.discovery_paused = false;
                        app.discovery.reset(true);
                        if app.save_config_safely() {
                            app.update_status(
                                if checked {
                                    "等待启动器启动游戏…"
                                } else {
                                    "已关闭自动接管。"
                                },
                                StatusTone::Normal,
                            );
                        }
                        app.refresh_discovery();
                    }
                    (IDC_CHK_MIN_LAUNCH, BN_CLICKED) if !app.loading_ui => {
                        app.config.minimize_on_launch = is_checked(app.chk_min_launch);
                        app.save_config_safely();
                    }
                    (IDC_CHK_MIN_CLOSE, BN_CLICKED) if !app.loading_ui => {
                        app.config.minimize_to_tray_on_close = is_checked(app.chk_min_close);
                        app.save_config_safely();
                    }
                    (IDC_EDT_PATH, EN_CHANGE) if !app.loading_ui => {
                        app.cancel_discovery();
                    }
                    (IDC_EDT_PATH, EN_KILLFOCUS) if !app.loading_ui => {
                        let path = get_text(app.edt_path);
                        app.apply_game_path(&path);
                    }
                    (IDC_EDT_FPS, EN_CHANGE) if !app.updating_fps && !app.loading_ui => {
                        let raw = get_text(app.edt_fps);
                        let invalid = parse_strict_int(&raw, 1, 1000).is_none();
                        if app.input_error != invalid {
                            app.input_error = invalid;
                            app.refresh_discovery();
                        }
                        set_visible(app.lbl_fps_err, app.input_error);
                    }
                    (IDC_EDT_FPS, EN_KILLFOCUS) if !app.updating_fps && !app.loading_ui => {
                        app.commit_pending_fps_input();
                        app.flush_pending_config_save();
                    }
                    (IDC_EDT_ARGS, EN_KILLFOCUS) if !app.loading_ui => {
                        let trimmed = get_text(app.edt_args).trim().to_string();
                        if app.config.launch_args != trimmed {
                            app.config.launch_args = trimmed;
                            app.save_config_safely();
                        }
                    }
                    _ => {}
                }
            }
        }
        WM_NOTIFY => {
            let hdr = unsafe { &*(lparam as *const NMHDR) };
            if hdr.idFrom == IDC_LINK_GITHUB as usize
                && (hdr.code == NM_CLICK || hdr.code == NM_RETURN)
            {
                let open_w = to_wide_null("open");
                let url_w = to_wide_null(REPO_URL);
                let rc = unsafe {
                    ShellExecuteW(
                        hwnd,
                        open_w.as_ptr(),
                        url_w.as_ptr(),
                        null(),
                        null(),
                        SW_SHOW,
                    ) as isize
                };
                if rc <= 32 {
                    app.update_status("无法打开 GitHub，请检查默认浏览器。", StatusTone::Error);
                }
            }
        }
        WM_TIMER => match wparam {
            id if id == app.fps_timer_id => {
                app.flush_pending_config_save();
            }
            id if app.discovery_timer_on && id == app.discovery_timer_id => {
                app.start_discover(false, false);
            }
            TIMER_POLL_EXIT if app.poll_exit_timer_on => {
                if app.engine.check_tracked_process_exited() {
                    app.set_poll_exit_timer(false);
                }
            }
            TIMER_SHUTDOWN_DRAIN => {
                app.on_shutdown_drain_tick();
            }
            TIMER_TRAY_RETRY => {
                let mut stop_retry = false;
                let mut failed_final = false;
                if let Some(tray) = &mut app.tray {
                    if tray.register() {
                        stop_retry = true;
                    } else if tray.retries() >= 5 {
                        stop_retry = true;
                        failed_final = true;
                    }
                } else {
                    stop_retry = true;
                }
                if stop_retry {
                    unsafe {
                        KillTimer(hwnd, TIMER_TRAY_RETRY);
                    }
                }
                if failed_final && !app.closing && !app.finished {
                    app.restore_from_tray();
                    app.update_status(
                        "系统托盘图标注册失败，最小化时将保留在任务栏。",
                        StatusTone::Warning,
                    );
                }
            }
            _ => {}
        },
        WM_SIZE => {
            if wparam == SIZE_MINIMIZED {
                app.hide_to_tray(false);
            }
        }
        WM_SYSCOLORCHANGE => unsafe {
            if !app.bg_brush.is_null() {
                DeleteObject(app.bg_brush as _);
                app.bg_brush = null_mut();
            }
            if !is_high_contrast() {
                app.bg_brush = CreateSolidBrush(rgb(248, 249, 252));
            }
            host.paint.bg_brush.set(app.bg_brush);
            InvalidateRect(hwnd, null(), 1);
        },
        WM_DPICHANGED => {
            let new_dpi = (wparam & 0xFFFF) as u32;
            app.dpi = if new_dpi == 0 { 96 } else { new_dpi };
            let fonts = UiFonts::create_for_dpi(app.dpi);
            let _previous = std::mem::replace(&mut app.fonts, fonts);
            app.apply_fonts();
            app.sync_paint(&host.paint);
            let rect = unsafe { &*(lparam as *const RECT) };
            unsafe {
                SetWindowPos(
                    hwnd,
                    null_mut(),
                    rect.left,
                    rect.top,
                    rect.right - rect.left,
                    rect.bottom - rect.top,
                    SWP_NOZORDER | SWP_NOACTIVATE,
                );
            }
            app.layout_controls();
        }
        WM_ENDSESSION => {
            app.on_end_session(wparam != 0);
        }
        WM_CLOSE => {
            app.on_close_requested(host.paint.user_closing.get());
        }
        _ => {
            fallback_defproc = true;
        }
    }

    if host.paint.pending_queue_drain.replace(false) {
        app.drain_events();
    }
    app.sync_paint(&host.paint);
    let has_modals = !app.pending_modals.is_empty();
    drop(app);

    if has_modals {
        drain_pending_modals(hwnd, host);
    }

    if fallback_defproc {
        unsafe { DefWindowProcW(hwnd, msg, wparam, lparam) }
    } else {
        0
    }
}

struct ModalGuard<'a>(&'a Cell<bool>);
impl Drop for ModalGuard<'_> {
    fn drop(&mut self) {
        self.0.set(false);
    }
}

/// Runs deferred modal dialogs with `host.app` UNBORROWED so OS messages (`WM_ENDSESSION`,
/// `TaskbarCreated`, `WM_DPICHANGED`, `WM_SYSCOLORCHANGE`, timers) are never silently dropped
/// during nested `MessageBoxW` loops (R1-D02) and post-modal state guards are enforced (R1-D08).
fn drain_pending_modals(hwnd: HWND, host: &LiteHost) {
    if host.paint.modal_active.replace(true) {
        return;
    }
    let _guard = ModalGuard(&host.paint.modal_active);

    loop {
        let next = host.app.try_borrow_mut().ok().and_then(|mut app| {
            if app.finished {
                app.pending_modals.clear();
                app.unsaved_close_confirm_pending = false;
                return None;
            }
            let item = app.pending_modals.pop_front();
            if item.is_some() {
                app.tray_menu_enabled = false;
            }
            item.map(|m| (m, app.lang))
        });
        let Some((modal, lang)) = next else {
            break;
        };

        match modal {
            PendingModal::Info { title, text } => {
                msg_info(hwnd, &title, &text);
            }
            PendingModal::UnsavedCloseConfirm {
                prompt,
                resume_discovery,
            } => {
                let confirmed = msg_confirm_warn(hwnd, &i18n::t(lang, "配置未保存"), &prompt);
                let draft_result = if confirmed {
                    host.app.try_borrow_mut().ok().and_then(|app| {
                        if app.finished || app.closing {
                            return None;
                        }
                        let (ok, msg) = match config_store::preserve_draft(&app.config) {
                            Ok((m, _)) => (true, m),
                            Err(m) => (false, m),
                        };
                        Some((ok, i18n::t(app.lang, "另存副本"), i18n::t(app.lang, &msg)))
                    })
                } else {
                    None
                };

                let proceed = if let Some((ok, title, msg)) = draft_result {
                    msg_info(hwnd, &title, &msg);
                    ok
                } else {
                    false
                };

                if let Ok(mut app) = host.app.try_borrow_mut() {
                    app.unsaved_close_confirm_pending = false;
                    if !app.finished && !app.closing {
                        if proceed {
                            app.begin_shutdown_sequence(resume_discovery);
                        } else if resume_discovery && !app.offline && app.config.auto_attach {
                            app.refresh_discovery();
                        }
                    }
                    app.sync_paint(&host.paint);
                }
            }
            PendingModal::StartupAttachConfirm {
                epoch,
                candidate,
                request,
                path_text,
                prompt,
            } => {
                let approved = msg_confirm_warn(hwnd, &i18n::t(lang, "接管游戏"), &prompt);
                if let Ok(mut app) = host.app.try_borrow_mut() {
                    if app.finished
                        || app.closing
                        || epoch != app.discovery_epoch.load(Ordering::Acquire)
                        || !app.ui_active()
                        || !approved
                    {
                        app.finish_discover();
                    } else {
                        app.discovery.mark_handled(&candidate);
                        app.begin_attach_worker(
                            epoch, true, candidate, request, path_text, None, false,
                        );
                    }
                    app.sync_paint(&host.paint);
                }
            }
            PendingModal::AttachTrustConfirm {
                epoch,
                candidate,
                request,
                path_text,
                prompt_identity,
                msg,
            } => {
                let approved = msg_confirm_warn(hwnd, &i18n::t(lang, "核实签名"), &msg);
                if let Ok(mut app) = host.app.try_borrow_mut() {
                    // Post-modal guard (R1-D08): never launch attach retry if window closed/cancelled.
                    if app.finished
                        || app.closing
                        || epoch != app.discovery_epoch.load(Ordering::Acquire)
                    {
                        app.finish_discover();
                    } else if approved {
                        app.begin_attach_worker(
                            epoch,
                            true,
                            candidate,
                            request,
                            path_text,
                            Some(prompt_identity),
                            true,
                        );
                    } else {
                        app.update_status("已取消接管。", StatusTone::Error);
                        app.finish_discover();
                    }
                    app.sync_paint(&host.paint);
                }
            }
            PendingModal::LaunchTrustConfirm {
                epoch,
                selected_path,
                arguments,
                request,
                prompt_identity,
                prompt,
            } => {
                let approved = msg_confirm_warn(hwnd, &i18n::t(lang, "数字签名状态确认"), &prompt);
                if let Ok(mut app) = host.app.try_borrow_mut() {
                    if app.finished
                        || app.closing
                        || epoch != app.discovery_epoch.load(Ordering::Acquire)
                    {
                        app.is_launching = false;
                        app.apply_engine_state();
                    } else if !approved {
                        app.is_launching = false;
                        app.apply_engine_state();
                        app.update_status(
                            "已取消启动未确认数字签名状态的程序。",
                            StatusTone::Warning,
                        );
                    } else {
                        app.spawn_launch_worker(
                            epoch,
                            selected_path,
                            arguments,
                            request,
                            Some(prompt_identity),
                            true,
                        );
                    }
                    app.sync_paint(&host.paint);
                }
            }
        }

        if let Ok(mut app) = host.app.try_borrow_mut() {
            app.tray_menu_enabled = !app.closing && !app.finished;
            app.sync_paint(&host.paint);
        }
    }
}

#[cfg(test)]
mod v5_lite_option_tests {
    use super::*;

    #[test]
    fn v112_discovery_only_while_idle() {
        for state in [
            EngineState::Idle,
            EngineState::GameExited,
            EngineState::UserStopped,
        ] {
            assert!(discovery_idle(state, false));
            assert!(!discovery_idle(state, true));
        }
        for state in [
            EngineState::Monitoring,
            EngineState::MonitoringError,
            EngineState::Launching,
            EngineState::Initializing,
            EngineState::Disposing,
            EngineState::Disposed,
        ] {
            assert!(!discovery_idle(state, false));
        }
    }

    /// F1: exercises the actual UI writeback routine (not INI serialization). Toggling the agent
    /// option must update the in-memory owner immediately so the same session's next launch or
    /// attach snapshot resolves to fps_agent=false and performs zero injection.
    #[test]
    fn v5_f1_lite_options_writeback_updates_memory_both_directions_and_disables_same_session_injection()
     {
        for (initial, chosen) in [(true, false), (false, true), (true, true), (false, false)] {
            let mut owner = AppConfig {
                fps_agent: initial,
                ..AppConfig::default()
            };
            let mut cfg_copy = owner.snapshot();
            cfg_copy.fps_agent = chosen;
            let res = OptionsResult {
                failed: false,
                saved: true,
                lang_changed: false,
                cleanup_warning: None,
            };
            apply_options_writeback(&mut owner, &cfg_copy, &res);
            assert_eq!(owner.fps_agent, chosen, "in-memory fps_agent not updated");
            let request = owner.snapshot();
            assert_eq!(
                pp_win32::engine::fps_agent_requested(Some(&request)),
                chosen,
                "same-session request would inject the wrong agent state"
            );
        }
        assert!(!pp_win32::engine::fps_agent_requested(None));
    }
}
