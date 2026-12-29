//! Minimal native Win32 UI helper wrappers (DPI, fonts, controls, tooltips, MessageBox).

use std::ptr::{null, null_mut};

use pp_win32::util::{from_wide_slice, to_wide_null};
use windows_sys::Win32::Foundation::{HWND, LPARAM, RECT, WPARAM};
use windows_sys::Win32::Graphics::Gdi::{
    CreateFontIndirectW, DeleteObject, GetMonitorInfoW, HFONT, LOGFONTW, MONITOR_DEFAULTTONEAREST,
    MONITORINFO, MonitorFromWindow,
};
use windows_sys::Win32::System::LibraryLoader::GetModuleHandleW;
use windows_sys::Win32::UI::Controls::{
    TOOLTIPS_CLASSW, TTF_IDISHWND, TTF_SUBCLASS, TTM_ADDTOOLW, TTM_SETMAXTIPWIDTH,
    TTM_UPDATETIPTEXTW, TTTOOLINFOW,
};
use windows_sys::Win32::UI::HiDpi::{GetDpiForWindow, SystemParametersInfoForDpi};
use windows_sys::Win32::UI::Input::KeyboardAndMouse::EnableWindow;
use windows_sys::Win32::UI::WindowsAndMessaging::{
    BM_GETCHECK, BM_SETCHECK, CB_ADDSTRING, CB_DELETESTRING, CB_GETCURSEL, CB_INSERTSTRING,
    CB_RESETCONTENT, CB_SETCURSEL, CreateWindowExW, DestroyWindow, GetWindowRect,
    GetWindowTextLengthW, GetWindowTextW, HMENU, IDYES, MB_DEFBUTTON2, MB_ICONINFORMATION,
    MB_ICONWARNING, MB_OK, MB_YESNO, MessageBoxW, MoveWindow, NONCLIENTMETRICSW,
    SPI_GETNONCLIENTMETRICS, SW_HIDE, SW_SHOW, SendMessageW, SetWindowTextW, ShowWindow,
    WM_SETFONT, WS_POPUP,
};

pub const BST_UNCHECKED: usize = 0;
pub const BST_CHECKED: usize = 1;

pub fn scale_dpi(px_at_96: i32, dpi: u32) -> i32 {
    let d = if dpi == 0 { 96 } else { dpi as i32 };
    (((px_at_96 as i64 * d as i64) + 48) / 96) as i32
}

pub fn window_dpi(hwnd: HWND) -> u32 {
    if hwnd.is_null() {
        return 96;
    }
    // SAFETY: GetDpiForWindow accepts any valid HWND.
    let dpi = unsafe { GetDpiForWindow(hwnd) };
    if dpi == 0 { 96 } else { dpi }
}

pub struct UiFonts {
    pub normal: HFONT,
    pub bold: HFONT,
    pub small: HFONT,
}

impl UiFonts {
    pub fn create_for_dpi(dpi: u32) -> Self {
        let dpi = if dpi == 0 { 96 } else { dpi };
        let mut ncm: NONCLIENTMETRICSW = unsafe { std::mem::zeroed() };
        ncm.cbSize = std::mem::size_of::<NONCLIENTMETRICSW>() as u32;
        // SAFETY: properly sized NONCLIENTMETRICSW.
        let ok = unsafe {
            SystemParametersInfoForDpi(
                SPI_GETNONCLIENTMETRICS,
                ncm.cbSize,
                &mut ncm as *mut _ as *mut _,
                0,
                dpi,
            ) != 0
        };
        let mut lf: LOGFONTW = if ok {
            ncm.lfMessageFont
        } else {
            let mut fallback: LOGFONTW = unsafe { std::mem::zeroed() };
            fallback.lfHeight = -scale_dpi(13, dpi);
            fallback.lfWeight = 400;
            fallback
        };
        // Normal font ~9.5pt
        lf.lfHeight = -scale_dpi(13, dpi);
        lf.lfWeight = 400;
        let normal = unsafe { CreateFontIndirectW(&lf) };

        let mut lf_bold = lf;
        lf_bold.lfHeight = -scale_dpi(14, dpi);
        lf_bold.lfWeight = 700;
        let bold = unsafe { CreateFontIndirectW(&lf_bold) };

        let mut lf_small = lf;
        lf_small.lfHeight = -scale_dpi(12, dpi);
        lf_small.lfWeight = 400;
        let small = unsafe { CreateFontIndirectW(&lf_small) };

        Self {
            normal,
            bold,
            small,
        }
    }

    pub fn destroy(&mut self) {
        unsafe {
            if !self.normal.is_null() {
                DeleteObject(self.normal as _);
                self.normal = null_mut();
            }
            if !self.bold.is_null() {
                DeleteObject(self.bold as _);
                self.bold = null_mut();
            }
            if !self.small.is_null() {
                DeleteObject(self.small as _);
                self.small = null_mut();
            }
        }
    }
}

impl Drop for UiFonts {
    fn drop(&mut self) {
        self.destroy();
    }
}

/// Encodes `s` as NUL-terminated UTF-16 into `stack` when it fits (< 256 UTF-16 units),
/// falling back to `heap` only for long strings. Non-generic to avoid monomorphization bloat.
fn wide_null_ptr(s: &str, stack: &mut [u16; 256], heap: &mut Vec<u16>) -> *mut u16 {
    let mut len = 0usize;
    let mut overflow = false;
    for u in s.encode_utf16() {
        if len + 1 >= stack.len() {
            overflow = true;
            break;
        }
        stack[len] = u;
        len += 1;
    }
    if !overflow {
        stack[len] = 0;
        stack.as_mut_ptr()
    } else {
        *heap = to_wide_null(s);
        heap.as_mut_ptr()
    }
}

pub fn create_child(
    parent: HWND,
    class: &str,
    text: &str,
    ex_style: u32,
    style: u32,
    id: u16,
    font: HFONT,
) -> HWND {
    let mut cls_stack = [0u16; 256];
    let mut cls_heap = Vec::new();
    let cls_ptr = wide_null_ptr(class, &mut cls_stack, &mut cls_heap);
    let mut txt_stack = [0u16; 256];
    let mut txt_heap = Vec::new();
    let txt_ptr = wide_null_ptr(text, &mut txt_stack, &mut txt_heap);
    // SAFETY: valid class/text pointers and parent handle.
    unsafe {
        let hinst = GetModuleHandleW(null());
        let hwnd = CreateWindowExW(
            ex_style,
            cls_ptr,
            txt_ptr,
            style,
            0,
            0,
            10,
            10,
            parent,
            id as usize as HMENU,
            hinst,
            null(),
        );
        if !hwnd.is_null() && !font.is_null() {
            SendMessageW(hwnd, WM_SETFONT, font as usize, 1);
        }
        hwnd
    }
}

pub fn set_font(hwnd: HWND, font: HFONT) {
    if !hwnd.is_null() && !font.is_null() {
        // SAFETY: valid HWND and HFONT.
        unsafe {
            SendMessageW(hwnd, WM_SETFONT, font as usize, 1);
        }
    }
}

pub fn set_text(hwnd: HWND, text: &str) {
    if hwnd.is_null() {
        return;
    }
    let mut stack = [0u16; 256];
    let mut heap = Vec::new();
    let ptr = wide_null_ptr(text, &mut stack, &mut heap);
    // SAFETY: valid HWND and null-terminated UTF-16 string.
    unsafe {
        SetWindowTextW(hwnd, ptr);
    }
}

pub fn get_text(hwnd: HWND) -> String {
    if hwnd.is_null() {
        return String::new();
    }
    // SAFETY: valid HWND.
    unsafe {
        let len = GetWindowTextLengthW(hwnd);
        if len <= 0 {
            return String::new();
        }
        let mut buf = vec![0u16; len as usize + 1];
        let copied = GetWindowTextW(hwnd, buf.as_mut_ptr(), buf.len() as i32);
        from_wide_slice(&buf[..(copied.max(0) as usize)])
    }
}

pub fn place_dpi(hwnd: HWND, x: i32, y: i32, w: i32, h: i32, dpi: u32) {
    if hwnd.is_null() {
        return;
    }
    // SAFETY: MoveWindow on valid child HWND.
    unsafe {
        MoveWindow(
            hwnd,
            scale_dpi(x, dpi),
            scale_dpi(y, dpi),
            scale_dpi(w, dpi),
            scale_dpi(h, dpi),
            1,
        );
    }
}

pub fn set_enabled(hwnd: HWND, enabled: bool) {
    if !hwnd.is_null() {
        // SAFETY: valid HWND.
        unsafe {
            EnableWindow(hwnd, i32::from(enabled));
        }
    }
}

pub fn set_visible(hwnd: HWND, visible: bool) {
    if !hwnd.is_null() {
        // SAFETY: valid HWND.
        unsafe {
            ShowWindow(hwnd, if visible { SW_SHOW } else { SW_HIDE });
        }
    }
}

pub fn is_checked(hwnd: HWND) -> bool {
    if hwnd.is_null() {
        return false;
    }
    // SAFETY: BM_GETCHECK on checkbox HWND.
    unsafe { SendMessageW(hwnd, BM_GETCHECK, 0, 0) as usize == BST_CHECKED }
}

pub fn set_checked(hwnd: HWND, checked: bool) {
    if !hwnd.is_null() {
        // SAFETY: BM_SETCHECK on checkbox HWND.
        unsafe {
            SendMessageW(
                hwnd,
                BM_SETCHECK,
                if checked { BST_CHECKED } else { BST_UNCHECKED },
                0,
            );
        }
    }
}

pub fn combo_clear(hwnd: HWND) {
    if !hwnd.is_null() {
        unsafe {
            SendMessageW(hwnd, CB_RESETCONTENT, 0, 0);
        }
    }
}

pub fn combo_add(hwnd: HWND, text: &str) {
    if hwnd.is_null() {
        return;
    }
    let mut stack = [0u16; 256];
    let mut heap = Vec::new();
    let ptr = wide_null_ptr(text, &mut stack, &mut heap);
    unsafe {
        SendMessageW(hwnd, CB_ADDSTRING, 0, ptr as LPARAM);
    }
}

pub fn combo_get_sel(hwnd: HWND) -> i32 {
    if hwnd.is_null() {
        return -1;
    }
    unsafe { SendMessageW(hwnd, CB_GETCURSEL, 0, 0) as i32 }
}

pub fn combo_set_sel(hwnd: HWND, idx: i32) {
    if !hwnd.is_null() {
        unsafe {
            SendMessageW(hwnd, CB_SETCURSEL, idx as WPARAM, 0);
        }
    }
}

pub fn combo_replace_item(hwnd: HWND, idx: i32, text: &str) {
    if hwnd.is_null() {
        return;
    }
    let sel = combo_get_sel(hwnd);
    let mut stack = [0u16; 256];
    let mut heap = Vec::new();
    let ptr = wide_null_ptr(text, &mut stack, &mut heap);
    unsafe {
        SendMessageW(hwnd, CB_DELETESTRING, idx as WPARAM, 0);
        SendMessageW(hwnd, CB_INSERTSTRING, idx as WPARAM, ptr as LPARAM);
    }
    if sel == idx {
        combo_set_sel(hwnd, idx);
    }
}

pub struct Tooltip {
    hwnd: HWND,
    registered: std::cell::RefCell<Vec<HWND>>,
}

impl Tooltip {
    pub fn create(owner: HWND) -> Self {
        // SAFETY: standard Win32 tooltip window creation.
        let hwnd = unsafe {
            let hinst = GetModuleHandleW(null());
            let tip = CreateWindowExW(
                0,
                TOOLTIPS_CLASSW,
                null(),
                WS_POPUP | 0x01 | 0x02, // TTS_ALWAYSTIP | TTS_NOPREFIX
                0,
                0,
                0,
                0,
                owner,
                null_mut(),
                hinst,
                null(),
            );
            if !tip.is_null() {
                SendMessageW(tip, TTM_SETMAXTIPWIDTH, 0, 420);
            }
            tip
        };
        Self {
            hwnd,
            registered: std::cell::RefCell::new(Vec::new()),
        }
    }

    pub fn set(&self, owner: HWND, target: HWND, text: &str) {
        if self.hwnd.is_null() || target.is_null() {
            return;
        }
        let mut stack = [0u16; 256];
        let mut heap = Vec::new();
        let ptr = wide_null_ptr(text, &mut stack, &mut heap);
        let mut ti: TTTOOLINFOW = unsafe { std::mem::zeroed() };
        ti.cbSize = std::mem::size_of::<TTTOOLINFOW>() as u32;
        ti.uFlags = TTF_IDISHWND | TTF_SUBCLASS;
        ti.hwnd = owner;
        ti.uId = target as usize;
        ti.lpszText = ptr;
        let mut reg = self.registered.borrow_mut();
        let already = reg.contains(&target);
        unsafe {
            if !already {
                SendMessageW(self.hwnd, TTM_ADDTOOLW, 0, &ti as *const _ as LPARAM);
                reg.push(target);
            } else {
                SendMessageW(self.hwnd, TTM_UPDATETIPTEXTW, 0, &ti as *const _ as LPARAM);
            }
        }
    }
}

impl Drop for Tooltip {
    fn drop(&mut self) {
        if !self.hwnd.is_null() {
            unsafe {
                DestroyWindow(self.hwnd);
            }
            self.hwnd = null_mut();
        }
    }
}

pub fn msg_confirm_warn(owner: HWND, title: &str, text: &str) -> bool {
    let t = to_wide_null(title);
    let m = to_wide_null(text);
    // SAFETY: valid UTF-16 strings.
    unsafe {
        MessageBoxW(
            owner,
            m.as_ptr(),
            t.as_ptr(),
            MB_YESNO | MB_ICONWARNING | MB_DEFBUTTON2,
        ) == IDYES
    }
}

pub fn msg_info(owner: HWND, title: &str, text: &str) {
    let t = to_wide_null(title);
    let m = to_wide_null(text);
    unsafe {
        MessageBoxW(owner, m.as_ptr(), t.as_ptr(), MB_OK | MB_ICONINFORMATION);
    }
}

pub fn center_over(hwnd: HWND, parent: HWND) {
    unsafe {
        let mut rc: RECT = std::mem::zeroed();
        GetWindowRect(hwnd, &mut rc);
        let w = rc.right - rc.left;
        let h = rc.bottom - rc.top;

        let ref_hwnd = if !parent.is_null() { parent } else { hwnd };
        let hmon = MonitorFromWindow(ref_hwnd, MONITOR_DEFAULTTONEAREST);
        let mut mi: MONITORINFO = std::mem::zeroed();
        mi.cbSize = std::mem::size_of::<MONITORINFO>() as u32;
        let work = if !hmon.is_null() && GetMonitorInfoW(hmon, &mut mi) != 0 {
            mi.rcWork
        } else {
            RECT {
                left: 0,
                top: 0,
                right: windows_sys::Win32::UI::WindowsAndMessaging::GetSystemMetrics(0),
                bottom: windows_sys::Win32::UI::WindowsAndMessaging::GetSystemMetrics(1),
            }
        };

        let (raw_x, raw_y) = if !parent.is_null() {
            let mut prc: RECT = std::mem::zeroed();
            GetWindowRect(parent, &mut prc);
            (
                prc.left + ((prc.right - prc.left) - w) / 2,
                prc.top + ((prc.bottom - prc.top) - h) / 2,
            )
        } else {
            (
                work.left + ((work.right - work.left) - w) / 2,
                work.top + ((work.bottom - work.top) - h) / 2,
            )
        };
        let max_x = (work.right - w).max(work.left);
        let max_y = (work.bottom - h).max(work.top);
        let x = raw_x.clamp(work.left, max_x);
        let y = raw_y.clamp(work.top, max_y);
        MoveWindow(hwnd, x, y, w, h, 0);
    }
}
