use std::collections::{HashMap, HashSet};
use std::ffi::c_void;
use std::ptr::{null, null_mut};
use std::sync::atomic::{AtomicBool, AtomicU32, Ordering};
use std::sync::{Arc, Mutex};
use std::thread::{self, JoinHandle};

use pp_core::occlusion::evaluate_occlusion;
use pp_core::state::{Rect, WindowVisibility};
use windows_sys::Win32::Foundation::{HWND, LPARAM, LRESULT, POINT, RECT, WPARAM};
use windows_sys::Win32::Graphics::Dwm::{
    DWMWA_CLOAKED, DWMWA_EXTENDED_FRAME_BOUNDS, DWMWA_WINDOW_CORNER_PREFERENCE,
    DwmGetWindowAttribute,
};
use windows_sys::Win32::Graphics::Gdi::{
    ClientToScreen, CreateRectRgn, DeleteObject, EnumDisplayMonitors, GetWindowRgn, HDC, HMONITOR,
    HRGN,
};
use windows_sys::Win32::System::Com::{
    CLSCTX_INPROC_SERVER, COINIT_APARTMENTTHREADED, CoCreateInstance, CoInitializeEx,
    CoUninitialize,
};
use windows_sys::Win32::System::LibraryLoader::GetModuleHandleW;
use windows_sys::Win32::System::Threading::SetEvent;
use windows_sys::Win32::UI::Accessibility::{HWINEVENTHOOK, SetWinEventHook, UnhookWinEvent};
use windows_sys::Win32::UI::HiDpi::{
    DPI_AWARENESS_CONTEXT_PER_MONITOR_AWARE_V2, SetThreadDpiAwarenessContext,
};
use windows_sys::Win32::UI::WindowsAndMessaging::{
    CreateWindowExW, DefWindowProcW, DestroyWindow, DispatchMessageW, EnumWindows, GW_OWNER,
    GWL_EXSTYLE, GWL_STYLE, GetClassNameW, GetClientRect, GetMessageW, GetWindow,
    GetWindowThreadProcessId, HWND_MESSAGE, IsWindowVisible, IsZoomed, KillTimer, MSG,
    PostMessageW, PostQuitMessage, RegisterClassExW, SetTimer, TranslateMessage, WM_TIMER,
    WNDCLASSEXW,
};
use windows_sys::core::GUID;

use crate::display::{is_iconic_hwnd, read_style};
use crate::logger;
use crate::util::{
    OwnedHandle, last_win32_error, to_wide_null, wide_contains_ascii, wide_eq_ascii,
    wide_starts_with_ascii,
};

const WM_STOP_PUMP: u32 = 0x8011;
const TIMER_COALESCE: usize = 1;
const TIMER_FALLBACK: usize = 2;

const CLSID_VIRTUAL_DESKTOP_MANAGER: GUID = GUID {
    data1: 0xAA50_9086,
    data2: 0x5CA9,
    data3: 0x4C25,
    data4: [0x8F, 0x95, 0x58, 0x9D, 0x3C, 0x07, 0xB4, 0x8A],
};

const IID_IVIRTUAL_DESKTOP_MANAGER: GUID = GUID {
    data1: 0xA5CD_92FF,
    data2: 0x29BE,
    data3: 0x454C,
    data4: [0x8D, 0x04, 0xD8, 0x28, 0x79, 0xFB, 0x3F, 0x1B],
};

#[repr(C)]
struct IVirtualDesktopManagerVtbl {
    query_interface: unsafe extern "system" fn(*mut c_void, *const GUID, *mut *mut c_void) -> i32,
    add_ref: unsafe extern "system" fn(*mut c_void) -> u32,
    release: unsafe extern "system" fn(*mut c_void) -> u32,
    is_window_on_current_virtual_desktop:
        unsafe extern "system" fn(*mut c_void, HWND, *mut i32) -> i32,
}

#[repr(C)]
struct IVirtualDesktopManagerRaw {
    vtbl: *const IVirtualDesktopManagerVtbl,
}

struct VirtualDesktopMgr(*mut IVirtualDesktopManagerRaw);

impl VirtualDesktopMgr {
    fn create() -> Option<Self> {
        let mut ptr: *mut c_void = null_mut();
        // SAFETY: Called on STA thread after `CoInitializeEx`; IID matches `IVirtualDesktopManagerVtbl`.
        let hr = unsafe {
            CoCreateInstance(
                &CLSID_VIRTUAL_DESKTOP_MANAGER,
                null_mut(),
                CLSCTX_INPROC_SERVER,
                &IID_IVIRTUAL_DESKTOP_MANAGER,
                &mut ptr,
            )
        };
        if hr >= 0 && !ptr.is_null() {
            Some(Self(ptr.cast()))
        } else {
            None
        }
    }

    fn is_on_current_desktop(&self, hwnd: HWND) -> Option<bool> {
        let mut current: i32 = 0;
        // SAFETY: Valid COM interface pointer obtained from `CoCreateInstance` on this STA thread.
        let hr = unsafe {
            ((*(*self.0).vtbl).is_window_on_current_virtual_desktop)(
                self.0.cast(),
                hwnd,
                &mut current,
            )
        };
        if hr == 0 { Some(current != 0) } else { None }
    }
}

impl Drop for VirtualDesktopMgr {
    fn drop(&mut self) {
        if !self.0.is_null() {
            // SAFETY: Releases COM reference count owned by `Self`.
            unsafe {
                ((*(*self.0).vtbl).release)(self.0.cast());
            }
            self.0 = null_mut();
        }
    }
}

struct WindowScene {
    pid: u32,
    region: HRGN,
    desktop: Option<VirtualDesktopMgr>,
    screens: Vec<Rect>,
    above: Vec<Rect>,
    above_processes: HashSet<u32>,
    found: bool,
    visible: bool,
    uncertain: bool,
    failed: bool,
    reason: &'static str,
}

impl WindowScene {
    fn new(pid: u32) -> Self {
        // SAFETY: Allocates reusable GDI rect region freed on Drop.
        let region = unsafe { CreateRectRgn(0, 0, 0, 0) };
        Self {
            pid,
            region,
            desktop: VirtualDesktopMgr::create(),
            screens: Vec::with_capacity(4),
            above: Vec::with_capacity(32),
            above_processes: HashSet::with_capacity(32),
            found: false,
            visible: false,
            uncertain: false,
            failed: false,
            reason: "NoWindow",
        }
    }

    fn read(&mut self) -> WindowVisibility {
        self.screens.clear();
        self.above.clear();
        self.above_processes.clear();
        self.found = false;
        self.visible = false;
        self.uncertain = false;
        self.failed = false;
        self.reason = "NoWindow";

        unsafe extern "system" fn mon_cb(
            _mon: HMONITOR,
            _dc: HDC,
            rect: *mut RECT,
            data: LPARAM,
        ) -> i32 {
            let scene = unsafe { &mut *(data as *mut WindowScene) };
            let r = unsafe { *rect };
            scene
                .screens
                .push(Rect::from_ltrb(r.left, r.top, r.right, r.bottom));
            1
        }
        // SAFETY: Synchronous monitor enumeration writing into `self.screens`.
        let mon_ok = unsafe {
            EnumDisplayMonitors(
                null_mut(),
                null(),
                Some(mon_cb),
                (self as *mut WindowScene) as LPARAM,
            )
        };
        if mon_ok == 0 || self.screens.is_empty() {
            return WindowVisibility::Unknown;
        }

        unsafe extern "system" fn win_cb(hwnd: HWND, data: LPARAM) -> i32 {
            let scene = unsafe { &mut *(data as *mut WindowScene) };
            i32::from(scene.visit(hwnd))
        }
        // SAFETY: Synchronous Z-order top-to-bottom enumeration.
        let complete =
            unsafe { EnumWindows(Some(win_cb), (self as *mut WindowScene) as LPARAM) != 0 };
        if self.visible {
            return WindowVisibility::Visible;
        }
        if !complete || self.failed || !self.found || self.uncertain {
            return WindowVisibility::Unknown;
        }
        WindowVisibility::NotVisible
    }

    fn visit(&mut self, hwnd: HWND) -> bool {
        let mut owner: u32 = 0;
        // SAFETY: Read-only window owner query.
        if unsafe { GetWindowThreadProcessId(hwnd, &mut owner) } == 0 {
            self.failed = true;
            return false;
        }
        let target = owner == self.pid;
        let shown = unsafe { IsWindowVisible(hwnd) != 0 };
        let minimized = is_iconic_hwnd(hwnd);
        if !target && (!shown || minimized) {
            return true;
        }
        let Ok(style) = read_style(hwnd, GWL_STYLE) else {
            if target {
                self.uncertain = true;
            }
            return true;
        };
        let Ok(ex) = read_style(hwnd, GWL_EXSTYLE) else {
            if target {
                self.uncertain = true;
            }
            return true;
        };
        if (style & 0x4000_0000) != 0 || (ex & 0x80) != 0 {
            return true;
        }
        let mut cls_buf = [0u16; 256];
        // SAFETY: Reads class name into 256-u16 stack buffer.
        let cls_len = unsafe { GetClassNameW(hwnd, cls_buf.as_mut_ptr(), cls_buf.len() as i32) };
        if cls_len <= 0 {
            if target {
                self.uncertain = true;
            }
            return true;
        }
        let kind = &cls_buf[..cls_len as usize];

        if target {
            if TLS_STOPPING.with(|c| c.get()) {
                return false;
            }
            let is_unity = wide_eq_ascii(kind, "UnityWndClass");
            if unsafe { !GetWindow(hwnd, GW_OWNER).is_null() } && !is_unity {
                return true;
            }
            if !is_unity && !wide_starts_with_ascii(kind, "WindowsForms10.Window.") {
                if shown {
                    self.uncertain = true;
                }
                return true;
            }
            self.found = true;
            if !shown || minimized {
                self.reason = if minimized { "Minimized" } else { "Hidden" };
                return true;
            }
        } else if wide_eq_ascii(kind, "Progman")
            || wide_eq_ascii(kind, "WorkerW")
            || wide_starts_with_ascii(kind, "Shell_")
            || wide_contains_ascii(kind, "TaskSwitcher")
            || wide_contains_ascii(kind, "CoreWindow")
            || wide_eq_ascii(kind, "ApplicationFrameWindow")
            || wide_eq_ascii(kind, "XamlExplorerHostIslandWindow")
            || wide_eq_ascii(kind, "#32768")
        {
            return true;
        }

        if !target {
            self.above_processes.insert(owner);
        }

        let mut cloak: i32 = 0;
        // SAFETY: `DWMWA_CLOAKED` outputs a 4-byte i32.
        if unsafe {
            DwmGetWindowAttribute(
                hwnd,
                DWMWA_CLOAKED as u32,
                (&mut cloak as *mut i32).cast(),
                4,
            )
        } != 0
        {
            if target {
                self.uncertain = true;
            }
            return true;
        }
        if cloak != 0 {
            if target {
                if (cloak & 2) != 0
                    && self
                        .desktop
                        .as_ref()
                        .and_then(|d| d.is_on_current_desktop(hwnd))
                        == Some(false)
                {
                    self.reason = "OtherDesktop";
                } else {
                    self.uncertain = true;
                }
            }
            return true;
        }

        if !target
            && ((ex & 0x0028_0020) != 0
                || self.region.is_null()
                || unsafe { GetWindowRgn(hwnd, self.region) } != 0)
        {
            return true;
        }

        let mut client = RECT {
            left: 0,
            top: 0,
            right: 0,
            bottom: 0,
        };
        let mut frame = RECT {
            left: 0,
            top: 0,
            right: 0,
            bottom: 0,
        };
        let mut origin = POINT { x: 0, y: 0 };
        // SAFETY: Standard Win32 client/frame geometry queries.
        let geom_ok = unsafe {
            GetClientRect(hwnd, &mut client) != 0
                && ClientToScreen(hwnd, &mut origin) != 0
                && DwmGetWindowAttribute(
                    hwnd,
                    DWMWA_EXTENDED_FRAME_BOUNDS as u32,
                    (&mut frame as *mut RECT).cast(),
                    16,
                ) == 0
        };
        if !geom_ok {
            if target {
                self.uncertain = true;
            }
            return true;
        }
        let frame_rect = Rect::from_ltrb(frame.left, frame.top, frame.right, frame.bottom);
        if !frame_rect.is_valid() {
            if target {
                self.uncertain = true;
            }
            return true;
        }
        let content = Rect::new(
            origin.x,
            origin.y,
            client.right - client.left,
            client.bottom - client.top,
        );
        if !content.is_valid() {
            if target {
                self.uncertain = true;
            }
            return true;
        }

        if target {
            let mut cur_pid: u32 = 0;
            if unsafe { GetWindowThreadProcessId(hwnd, &mut cur_pid) } == 0 || cur_pid != self.pid {
                self.uncertain = true;
                return true;
            }
            if !frame_rect.contains_rect(content) {
                self.uncertain = true;
                return true;
            }
            let st = evaluate_occlusion(content, &self.screens, &self.above);
            if st == WindowVisibility::Visible {
                self.visible = true;
            }
            if st == WindowVisibility::Unknown {
                self.uncertain = true;
            }
            self.reason = if self.visible {
                "Exposed"
            } else {
                "CoveredOrOffscreen"
            };
            if self.visible {
                return false;
            }
        } else {
            let area = content.intersect(frame_rect);
            if !area.is_valid() {
                return true;
            }
            if self
                .desktop
                .as_ref()
                .and_then(|d| d.is_on_current_desktop(hwnd))
                != Some(true)
            {
                return true;
            }
            let mut corner: i32 = 0;
            let zoomed = unsafe { IsZoomed(hwnd) != 0 };
            let got_corner = unsafe {
                DwmGetWindowAttribute(
                    hwnd,
                    DWMWA_WINDOW_CORNER_PREFERENCE as u32,
                    (&mut corner as *mut i32).cast(),
                    4,
                ) == 0
            };
            if !zoomed && got_corner && (corner > 1 || (corner == 0 && (style & 0x00C4_0000) != 0))
            {
                let inner = frame_rect.inflate(-32, -32);
                if inner.width > 0 {
                    let h_strip =
                        area.intersect(Rect::new(inner.x, area.y, inner.width, area.height));
                    if h_strip.is_valid() {
                        self.above.push(h_strip);
                    }
                }
                if inner.height > 0 {
                    let v_strip =
                        area.intersect(Rect::new(area.x, inner.y, area.width, inner.height));
                    if v_strip.is_valid() {
                        self.above.push(v_strip);
                    }
                }
            } else {
                self.above.push(area);
            }
        }
        true
    }
}

impl Drop for WindowScene {
    fn drop(&mut self) {
        if !self.region.is_null() {
            // SAFETY: Deletes GDI region created in `WindowScene::new`.
            unsafe {
                DeleteObject(self.region.cast());
            }
        }
    }
}

struct TrackerShared {
    stopping: AtomicBool,
    state: AtomicU32,
    wake_event: Arc<OwnedHandle>,
    pump_hwnd: Mutex<isize>,
}

thread_local! {
    static TLS_PUMP_HWND: std::cell::Cell<HWND> = const { std::cell::Cell::new(null_mut()) };
    static TLS_PENDING: std::cell::Cell<bool> = const { std::cell::Cell::new(false) };
    static TLS_STOPPING: std::cell::Cell<bool> = const { std::cell::Cell::new(false) };
    static TLS_REENTERED_EVAL: std::cell::Cell<bool> = const { std::cell::Cell::new(false) };
}

unsafe extern "system" fn win_event_proc(
    _hook: HWINEVENTHOOK,
    evt: u32,
    _hwnd: HWND,
    object_id: i32,
    child: i32,
    _tid: u32,
    _time: u32,
) {
    if TLS_STOPPING.with(|c| c.get()) {
        return;
    }
    if evt >= 0x8000 && (child != 0 || (object_id != 0 && evt != 0x8004)) {
        return;
    }
    if !TLS_PENDING.with(|c| c.get()) {
        let h = TLS_PUMP_HWND.with(|c| c.get());
        if !h.is_null() {
            // SAFETY: Coalesces burst WinEvents on the STA message-only HWND with a 10ms timer.
            if unsafe { SetTimer(h, TIMER_COALESCE, 10, None) } != 0 {
                TLS_PENDING.with(|c| c.set(true));
            }
        }
    }
}

struct PumpState {
    scene: WindowScene,
    shared: Arc<TrackerShared>,
    covers: HashMap<u32, HWINEVENTHOOK>,
    pending_hidden: bool,
}

impl PumpState {
    fn evaluate(&mut self, hwnd: HWND, fallback: bool) {
        if self.shared.stopping.load(Ordering::Acquire) {
            return;
        }
        let next = self.scene.read();
        if !self.shared.stopping.load(Ordering::Acquire) {
            self.watch_covers();
        }
        let cur_state = match self.shared.state.load(Ordering::Acquire) {
            1 => WindowVisibility::Visible,
            2 => WindowVisibility::NotVisible,
            _ => WindowVisibility::Unknown,
        };
        if next == WindowVisibility::NotVisible && cur_state != next && !self.pending_hidden {
            self.pending_hidden = true;
            if !TLS_PENDING.with(|c| c.get())
                && unsafe { SetTimer(hwnd, TIMER_COALESCE, 10, None) } != 0
            {
                TLS_PENDING.with(|c| c.set(true));
            }
            return;
        }
        let _ = fallback;
        self.pending_hidden = false;
        let prev_hidden = cur_state == WindowVisibility::NotVisible;
        let next_hidden = next == WindowVisibility::NotVisible;
        self.shared.state.store(next as u32, Ordering::Release);
        if prev_hidden != next_hidden {
            // SAFETY: Wakes the FPS monitoring thread immediately via its owned event handle.
            unsafe {
                SetEvent(self.shared.wake_event.raw());
            }
        }
    }

    fn watch_covers(&mut self) {
        let above = &self.scene.above_processes;
        self.covers.retain(|pid, &mut hook| {
            if above.contains(pid) {
                true
            } else {
                // SAFETY: Unhooking cover hook owned by this STA thread; retain on failure.
                unsafe { UnhookWinEvent(hook) == 0 }
            }
        });
        for &owner in &self.scene.above_processes {
            if owner == 0 || self.covers.contains_key(&owner) {
                continue;
            }
            // SAFETY: Out-of-context scoped `EVENT_OBJECT_LOCATIONCHANGE` hook.
            let hook = unsafe {
                SetWinEventHook(
                    0x800B,
                    0x800B,
                    null_mut(),
                    Some(win_event_proc),
                    owner,
                    0,
                    1,
                )
            };
            if !hook.is_null() {
                self.covers.insert(owner, hook);
            }
        }
    }
}

thread_local! {
    static TLS_STATE: std::cell::RefCell<Option<PumpState>> = const { std::cell::RefCell::new(None) };
}

fn run_coalesced_eval(hwnd: HWND, fallback: bool) {
    // COM STA RPCs (`IVirtualDesktopManager::IsWindowOnCurrentVirtualDesktop`) can pump
    // pending `WM_TIMER` messages re-entrantly on this thread via `CCliModalLoop`.
    // Use `try_borrow_mut()` so a re-entrant timer tick never triggers a `RefCell`
    // `BorrowMutError` panic (which would abort Lite under `panic = "abort"`).
    let mut is_fallback = fallback;
    loop {
        if TLS_STOPPING.with(|c| c.get()) {
            TLS_REENTERED_EVAL.with(|c| c.set(false));
            return;
        }
        let borrowed = TLS_STATE.with(|cell| {
            let Ok(mut guard) = cell.try_borrow_mut() else {
                TLS_REENTERED_EVAL.with(|c| c.set(true));
                return false;
            };
            if let Some(st) = guard.as_mut() {
                st.evaluate(hwnd, is_fallback);
            }
            true
        });
        if !borrowed {
            return;
        }
        if TLS_STOPPING.with(|c| c.get()) {
            TLS_REENTERED_EVAL.with(|c| c.set(false));
            return;
        }
        if !TLS_REENTERED_EVAL.with(|c| c.replace(false)) {
            return;
        }
        is_fallback = false;
    }
}

unsafe extern "system" fn pump_wnd_proc(
    hwnd: HWND,
    msg: u32,
    wparam: WPARAM,
    lparam: LPARAM,
) -> LRESULT {
    if msg == WM_STOP_PUMP {
        TLS_STOPPING.with(|c| c.set(true));
        unsafe { PostQuitMessage(0) };
        return 0;
    }
    if msg == WM_TIMER {
        if wparam == TIMER_COALESCE {
            if TLS_PENDING.with(|c| c.get()) {
                unsafe { KillTimer(hwnd, TIMER_COALESCE) };
                TLS_PENDING.with(|c| c.set(false));
                run_coalesced_eval(hwnd, false);
            }
            return 0;
        }
        if wparam == TIMER_FALLBACK {
            let stopping = TLS_STOPPING.with(|c| c.get());
            if stopping {
                unsafe { PostQuitMessage(0) };
            } else if !TLS_PENDING.with(|c| c.get()) {
                run_coalesced_eval(hwnd, true);
            }
            return 0;
        }
    }
    unsafe { DefWindowProcW(hwnd, msg, wparam, lparam) }
}

pub struct WindowVisibilityTracker {
    shared: Arc<TrackerShared>,
    thread: Option<JoinHandle<()>>,
}

impl WindowVisibilityTracker {
    pub fn start(pid: u32, wake_event: Arc<OwnedHandle>) -> Self {
        let shared = Arc::new(TrackerShared {
            stopping: AtomicBool::new(false),
            state: AtomicU32::new(WindowVisibility::Unknown as u32),
            wake_event,
            pump_hwnd: Mutex::new(0),
        });
        let shared_bg = shared.clone();
        let thread = thread::Builder::new()
            .name("WindowVisibility".to_string())
            .spawn(move || run_visibility_sta(pid, shared_bg))
            .ok();
        Self { shared, thread }
    }

    pub fn started(&self) -> bool {
        self.thread.is_some()
    }
    pub fn state(&self) -> WindowVisibility {
        match self.shared.state.load(Ordering::Acquire) {
            1 => WindowVisibility::Visible,
            2 => WindowVisibility::NotVisible,
            _ => WindowVisibility::Unknown,
        }
    }

    pub fn stop(&mut self) {
        self.shared.stopping.store(true, Ordering::Release);
        let hwnd_val = *self
            .shared
            .pump_hwnd
            .lock()
            .unwrap_or_else(|e| e.into_inner());
        if hwnd_val != 0 {
            // SAFETY: Posts custom quit trigger to the STA message-only window.
            unsafe {
                PostMessageW(hwnd_val as HWND, WM_STOP_PUMP, 0, 0);
            }
        }
        if let Some(h) = self.thread.take() {
            let _ = h.join();
        }
    }
}

impl Drop for WindowVisibilityTracker {
    fn drop(&mut self) {
        self.stop();
    }
}

fn register_events(pid: u32, mut add_hook: impl FnMut(u32, u32, u32)) {
    use windows_sys::Win32::UI::WindowsAndMessaging::{
        EVENT_OBJECT_CLOAKED, EVENT_OBJECT_CREATE, EVENT_OBJECT_LOCATIONCHANGE,
        EVENT_OBJECT_REORDER, EVENT_OBJECT_UNCLOAKED, EVENT_SYSTEM_DESKTOPSWITCH,
        EVENT_SYSTEM_FOREGROUND, EVENT_SYSTEM_MINIMIZEEND, EVENT_SYSTEM_MINIMIZESTART,
        EVENT_SYSTEM_MOVESIZEEND, EVENT_SYSTEM_MOVESIZESTART,
    };
    add_hook(EVENT_SYSTEM_FOREGROUND, EVENT_SYSTEM_FOREGROUND, 0);
    add_hook(EVENT_SYSTEM_MOVESIZESTART, EVENT_SYSTEM_MOVESIZEEND, 0);
    add_hook(EVENT_SYSTEM_MINIMIZESTART, EVENT_SYSTEM_MINIMIZEEND, 0);
    add_hook(EVENT_SYSTEM_DESKTOPSWITCH, EVENT_SYSTEM_DESKTOPSWITCH, 0);
    add_hook(EVENT_OBJECT_CREATE, EVENT_OBJECT_REORDER, 0);
    add_hook(
        EVENT_OBJECT_LOCATIONCHANGE,
        EVENT_OBJECT_LOCATIONCHANGE,
        pid,
    );
    add_hook(EVENT_OBJECT_CLOAKED, EVENT_OBJECT_UNCLOAKED, 0);
}

fn run_visibility_sta(pid: u32, shared: Arc<TrackerShared>) {
    // SAFETY: STA COM + PerMonitorV2 DPI context for accurate physical-pixel occlusion.
    let com_hr = unsafe { CoInitializeEx(null(), COINIT_APARTMENTTHREADED as u32) };
    let com_init = com_hr >= 0;

    let dpi_ok = unsafe {
        !SetThreadDpiAwarenessContext(DPI_AWARENESS_CONTEXT_PER_MONITOR_AWARE_V2).is_null()
    };
    if !dpi_ok {
        if com_init {
            unsafe { CoUninitialize() };
        }
        return;
    }

    let class_name = to_wide_null("PetitPlanetRustVisPump");
    // SAFETY: Register message-only window class once per process.
    let hinst = unsafe { GetModuleHandleW(null()) };
    let wc = WNDCLASSEXW {
        cbSize: std::mem::size_of::<WNDCLASSEXW>() as u32,
        style: 0,
        lpfnWndProc: Some(pump_wnd_proc),
        cbClsExtra: 0,
        cbWndExtra: 0,
        hInstance: hinst,
        hIcon: null_mut(),
        hCursor: null_mut(),
        hbrBackground: null_mut(),
        lpszMenuName: null(),
        lpszClassName: class_name.as_ptr(),
        hIconSm: null_mut(),
    };
    unsafe {
        RegisterClassExW(&wc);
    }

    // SAFETY: Creates hidden message-only window on this STA thread.
    let hwnd = unsafe {
        CreateWindowExW(
            0,
            class_name.as_ptr(),
            null(),
            0,
            0,
            0,
            0,
            0,
            HWND_MESSAGE,
            null_mut(),
            hinst,
            null(),
        )
    };
    if hwnd.is_null() {
        logger::log_warning(
            "Visibility",
            &format!("CreateWindowExW failed error={}", last_win32_error()),
        );
        if com_init {
            unsafe { CoUninitialize() };
        }
        return;
    }

    TLS_PUMP_HWND.with(|c| c.set(hwnd));
    TLS_PENDING.with(|c| c.set(false));
    TLS_STOPPING.with(|c| c.set(false));
    TLS_REENTERED_EVAL.with(|c| c.set(false));

    {
        let mut lock = shared.pump_hwnd.lock().unwrap_or_else(|e| e.into_inner());
        if shared.stopping.load(Ordering::Acquire) {
            unsafe { DestroyWindow(hwnd) };
            if com_init {
                unsafe { CoUninitialize() };
            }
            return;
        }
        *lock = hwnd as isize;
    }

    let mut hooks: Vec<HWINEVENTHOOK> = Vec::with_capacity(8);
    let add_hook = |first: u32, last: u32, proc_pid: u32| {
        // SAFETY: Out-of-context WinEvent hook installed and later unhooked on this STA thread.
        let h = unsafe {
            SetWinEventHook(
                first,
                last,
                null_mut(),
                Some(win_event_proc),
                proc_pid,
                0,
                1,
            )
        };
        if !h.is_null() {
            hooks.push(h);
        } else {
            logger::log_warning(
                "Visibility",
                &format!("WinEvent unavailable, error={}", last_win32_error()),
            );
        }
    };
    register_events(pid, add_hook);

    TLS_STATE.with(|cell| {
        *cell.borrow_mut() = Some(PumpState {
            scene: WindowScene::new(pid),
            shared: shared.clone(),
            covers: HashMap::new(),
            pending_hidden: false,
        });
    });

    // Initial evaluation + 750ms fallback timer
    run_coalesced_eval(hwnd, true);
    // SAFETY: Periodic fallback timer on our message-only HWND.
    unsafe {
        SetTimer(hwnd, TIMER_FALLBACK, 750, None);
    }

    if !shared.stopping.load(Ordering::Acquire) {
        // SAFETY: Standard Win32 message loop for WinEvent delivery.
        let mut msg: MSG = unsafe { std::mem::zeroed() };
        while unsafe { GetMessageW(&mut msg, null_mut(), 0, 0) } > 0 {
            unsafe {
                TranslateMessage(&msg);
                DispatchMessageW(&msg);
            }
        }
    }

    TLS_STOPPING.with(|c| c.set(true));
    TLS_REENTERED_EVAL.with(|c| c.set(false));
    // Unhook all WinEvents & cover hooks
    TLS_STATE.with(|cell| {
        if let Ok(mut guard) = cell.try_borrow_mut()
            && let Some(st) = guard.take()
        {
            for (_, h) in st.covers {
                unsafe { UnhookWinEvent(h) };
            }
        }
    });
    for h in hooks {
        unsafe { UnhookWinEvent(h) };
    }
    unsafe {
        KillTimer(hwnd, TIMER_COALESCE);
        KillTimer(hwnd, TIMER_FALLBACK);
        DestroyWindow(hwnd);
    }
    TLS_PUMP_HWND.with(|c| c.set(null_mut()));
    {
        let mut lock = shared.pump_hwnd.lock().unwrap_or_else(|e| e.into_inner());
        *lock = 0;
    }
    if com_init {
        unsafe { CoUninitialize() };
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn v112_event_registration_routes_minimize_not_dialogs() {
        let mut calls = Vec::new();
        register_events(42, |lo, hi, pid| calls.push((lo, hi, pid)));
        let global = |id| {
            calls
                .iter()
                .any(|&(lo, hi, pid)| pid == 0 && (lo..=hi).contains(&id))
        };
        assert!(global(0x16) && global(0x17), "{calls:?}");
        assert!(!global(0x10) && !global(0x11));
        assert!(calls.contains(&(0x800B, 0x800B, 42)));
        assert_eq!(calls.len(), 7);
    }

    #[test]
    fn reentrant_timer_while_tls_state_borrowed_does_not_panic() {
        TLS_STOPPING.with(|c| c.set(false));
        TLS_PENDING.with(|c| c.set(true));
        TLS_REENTERED_EVAL.with(|c| c.set(false));

        // Hold an active mutable borrow on TLS_STATE to simulate an out-of-proc COM STA RPC
        // pumping WM_TIMER re-entrantly into pump_wnd_proc on the same thread.
        TLS_STATE.with(|cell| {
            let _active_borrow = cell.borrow_mut();
            let res_coalesce = unsafe { pump_wnd_proc(null_mut(), WM_TIMER, TIMER_COALESCE, 0) };
            assert_eq!(res_coalesce, 0);
            assert!(TLS_REENTERED_EVAL.with(|c| c.get()));

            TLS_REENTERED_EVAL.with(|c| c.set(false));
            TLS_PENDING.with(|c| c.set(false));
            let res_fallback = unsafe { pump_wnd_proc(null_mut(), WM_TIMER, TIMER_FALLBACK, 0) };
            assert_eq!(res_fallback, 0);
            assert!(TLS_REENTERED_EVAL.with(|c| c.get()));
        });

        TLS_REENTERED_EVAL.with(|c| c.set(false));
        TLS_PENDING.with(|c| c.set(false));
    }
}
