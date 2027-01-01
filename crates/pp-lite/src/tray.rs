//! Native Win32 system tray (`Shell_NotifyIconW`) with Explorer-restart recovery.

use pp_win32::util::to_wide_null;
use windows_sys::Win32::Foundation::{HWND, POINT};
use windows_sys::Win32::UI::Shell::{
    NIF_ICON, NIF_INFO, NIF_MESSAGE, NIF_TIP, NIIF_INFO, NIM_ADD, NIM_DELETE, NIM_MODIFY,
    NOTIFYICONDATAW, Shell_NotifyIconW,
};
use windows_sys::Win32::UI::WindowsAndMessaging::{
    AppendMenuW, CreatePopupMenu, DestroyMenu, GetCursorPos, HICON, MF_DISABLED, MF_GRAYED,
    MF_POPUP, MF_SEPARATOR, MF_STRING, PostMessageW, RegisterWindowMessageW, SetForegroundWindow,
    SetMenuDefaultItem, TPM_BOTTOMALIGN, TPM_LEFTALIGN, TPM_RIGHTBUTTON, TrackPopupMenuEx, WM_APP,
    WM_NULL,
};

use crate::i18n::{self, Lang};

pub const WM_TRAY_CALLBACK: u32 = WM_APP + 10;
pub const TRAY_ICON_ID: u32 = 1;

pub const IDM_TRAY_SHOW: u16 = 5001;
pub const IDM_TRAY_LAUNCH: u16 = 5002;
pub const IDM_TRAY_EXIT: u16 = 5003;
pub const IDM_TRAY_FPS_BASE: u16 = 5100; // + fps value (60..480)

pub const PRESETS: [i32; 6] = [60, 90, 120, 240, 360, 480];

pub struct TrayIcon {
    hwnd: HWND,
    icon: HICON,
    taskbar_created_msg: u32,
    registered: bool,
    retries: u32,
    tip: String,
}

fn copy_wide_fixed<const N: usize>(dst: &mut [u16; N], text: &str) {
    dst.fill(0);
    for (i, unit) in text.encode_utf16().enumerate() {
        if i + 1 >= N {
            break;
        }
        dst[i] = unit;
    }
}

impl TrayIcon {
    pub fn new(hwnd: HWND, icon: HICON, initial_tip: &str) -> Self {
        let msg_name = to_wide_null("TaskbarCreated");
        // SAFETY: valid null-terminated UTF-16 string.
        let taskbar_created_msg = unsafe { RegisterWindowMessageW(msg_name.as_ptr()) };
        Self {
            hwnd,
            icon,
            taskbar_created_msg,
            registered: false,
            retries: 0,
            tip: initial_tip.to_string(),
        }
    }

    pub fn taskbar_created_msg(&self) -> u32 {
        self.taskbar_created_msg
    }

    pub fn is_registered(&self) -> bool {
        self.registered
    }

    pub fn retries(&self) -> u32 {
        self.retries
    }

    fn base_nid(&self) -> NOTIFYICONDATAW {
        let mut nid: NOTIFYICONDATAW = unsafe { std::mem::zeroed() };
        nid.cbSize = std::mem::size_of::<NOTIFYICONDATAW>() as u32;
        nid.hWnd = self.hwnd;
        nid.uID = TRAY_ICON_ID;
        nid.uCallbackMessage = WM_TRAY_CALLBACK;
        nid.hIcon = self.icon;
        nid.uFlags = NIF_MESSAGE | NIF_ICON | NIF_TIP;
        copy_wide_fixed(&mut nid.szTip, &self.tip);
        nid
    }

    pub fn register(&mut self) -> bool {
        let nid = self.base_nid();
        // SAFETY: properly sized NOTIFYICONDATAW with live window handle.
        let ok = unsafe { Shell_NotifyIconW(NIM_ADD, &nid) != 0 };
        if ok {
            self.registered = true;
            self.retries = 0;
        } else {
            self.registered = false;
            self.retries = self.retries.saturating_add(1);
        }
        ok
    }

    pub fn update_tip(&mut self, text: String) {
        self.tip = text;
        if !self.registered {
            return;
        }
        let mut nid = self.base_nid();
        nid.uFlags = NIF_TIP;
        // SAFETY: properly sized NOTIFYICONDATAW.
        unsafe {
            let _ = Shell_NotifyIconW(NIM_MODIFY, &nid);
        }
    }

    pub fn show_balloon(&self, title: &str, body: &str) {
        if !self.registered {
            return;
        }
        let mut nid = self.base_nid();
        nid.uFlags = NIF_INFO;
        nid.dwInfoFlags = NIIF_INFO;
        copy_wide_fixed(&mut nid.szInfoTitle, title);
        copy_wide_fixed(&mut nid.szInfo, body);
        // SAFETY: properly sized NOTIFYICONDATAW.
        unsafe {
            let _ = Shell_NotifyIconW(NIM_MODIFY, &nid);
        }
    }

    pub fn remove(&mut self) {
        if !self.registered {
            return;
        }
        let mut nid: NOTIFYICONDATAW = unsafe { std::mem::zeroed() };
        nid.cbSize = std::mem::size_of::<NOTIFYICONDATAW>() as u32;
        nid.hWnd = self.hwnd;
        nid.uID = TRAY_ICON_ID;
        // SAFETY: valid NOTIFYICONDATAW.
        unsafe {
            let _ = Shell_NotifyIconW(NIM_DELETE, &nid);
        }
        self.registered = false;
    }
}

/// Shows the tray popup menu without borrowing `LiteApp` across the modal `TrackPopupMenuEx` loop.
pub fn show_tray_context_menu(
    hwnd: HWND,
    lang: Lang,
    status_text: &str,
    launch_text: &str,
    launch_enabled: bool,
    menu_enabled: bool,
) {
    if !menu_enabled || hwnd.is_null() {
        return;
    }
    // SAFETY: standard Win32 popup menu construction and cleanup.
    unsafe {
        let hmenu = CreatePopupMenu();
        if hmenu.is_null() {
            return;
        }
        let status_w = to_wide_null(status_text);
        AppendMenuW(
            hmenu,
            MF_STRING | MF_DISABLED | MF_GRAYED,
            0,
            status_w.as_ptr(),
        );
        AppendMenuW(hmenu, MF_SEPARATOR, 0, std::ptr::null());

        let show_w = to_wide_null(&i18n::t(lang, "显示主窗口"));
        AppendMenuW(hmenu, MF_STRING, IDM_TRAY_SHOW as usize, show_w.as_ptr());
        SetMenuDefaultItem(hmenu, IDM_TRAY_SHOW as u32, 0);

        let launch_w = to_wide_null(launch_text);
        let launch_flags = if launch_enabled {
            MF_STRING
        } else {
            MF_STRING | MF_DISABLED | MF_GRAYED
        };
        AppendMenuW(
            hmenu,
            launch_flags,
            IDM_TRAY_LAUNCH as usize,
            launch_w.as_ptr(),
        );

        let sub = CreatePopupMenu();
        if !sub.is_null() {
            for fps in PRESETS {
                let item = to_wide_null(&format!("{fps} FPS"));
                AppendMenuW(
                    sub,
                    MF_STRING,
                    (IDM_TRAY_FPS_BASE + fps as u16) as usize,
                    item.as_ptr(),
                );
            }
            let quick_w = to_wide_null(&i18n::t(lang, "快捷切换帧率"));
            if AppendMenuW(hmenu, MF_POPUP, sub as usize, quick_w.as_ptr()) == 0 {
                DestroyMenu(sub);
            }
        }

        AppendMenuW(hmenu, MF_SEPARATOR, 0, std::ptr::null());
        let exit_w = to_wide_null(&i18n::t(lang, "退出程序"));
        AppendMenuW(hmenu, MF_STRING, IDM_TRAY_EXIT as usize, exit_w.as_ptr());

        let mut pt = POINT { x: 0, y: 0 };
        GetCursorPos(&mut pt);
        SetForegroundWindow(hwnd);
        TrackPopupMenuEx(
            hmenu,
            TPM_LEFTALIGN | TPM_BOTTOMALIGN | TPM_RIGHTBUTTON,
            pt.x,
            pt.y,
            hwnd,
            std::ptr::null(),
        );
        PostMessageW(hwnd, WM_NULL, 0, 0);
        DestroyMenu(hmenu);
    }
}

impl Drop for TrayIcon {
    fn drop(&mut self) {
        self.remove();
    }
}
