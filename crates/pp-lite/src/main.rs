#![windows_subsystem = "windows"]
//! PetitPlanetFpsUnlocker Lite (v1.1.1) — Pure Rust + windows-sys + native Win32 UI.
//! Zero .NET, zero C#, zero WinForms, zero third-party GUI crates, zero HUD code.

mod i18n;
mod main_window;
mod options_dialog;
mod tray;
mod ui_helpers;

use std::ptr::null_mut;

use pp_win32::lifetime::{self, GATE_FAILURE_MESSAGE, SingleInstanceGate};
use pp_win32::logger;
use windows_sys::Win32::System::LibraryLoader::{
    LOAD_LIBRARY_SEARCH_APPLICATION_DIR, LOAD_LIBRARY_SEARCH_SYSTEM32, SetDefaultDllDirectories,
};
use windows_sys::Win32::UI::Controls::{
    ICC_LINK_CLASS, ICC_STANDARD_CLASSES, INITCOMMONCONTROLSEX, InitCommonControlsEx,
};
use windows_sys::Win32::UI::HiDpi::{
    DPI_AWARENESS_CONTEXT_PER_MONITOR_AWARE_V2, SetProcessDpiAwarenessContext,
};

use crate::main_window::{APP_TITLE, run_main_window};
use crate::ui_helpers::msg_info;

fn main() {
    // Defense-in-depth against CWD DLL hijacking.
    unsafe {
        let _ = SetDefaultDllDirectories(
            LOAD_LIBRARY_SEARCH_APPLICATION_DIR | LOAD_LIBRARY_SEARCH_SYSTEM32,
        );
        let _ = SetProcessDpiAwarenessContext(DPI_AWARENESS_CONTEXT_PER_MONITOR_AWARE_V2);
        let icc = INITCOMMONCONTROLSEX {
            dwSize: std::mem::size_of::<INITCOMMONCONTROLSEX>() as u32,
            dwICC: ICC_STANDARD_CLASSES | ICC_LINK_CLASS,
        };
        let _ = InitCommonControlsEx(&icc);
    }

    lifetime::init_from_args();
    let lang = i18n::resolve_current("");

    let (maybe_gate, is_owner) = SingleInstanceGate::acquire();
    let Some(gate) = maybe_gate else {
        logger::log_warning("Lifetime", GATE_FAILURE_MESSAGE);
        msg_info(null_mut(), APP_TITLE, &i18n::t(lang, GATE_FAILURE_MESSAGE));
        return;
    };
    if !is_owner {
        // Non-owner mutex handle is already released; drop gate before modal notice
        // so a subsequent launch after the primary instance exits is never blocked.
        drop(gate);
        msg_info(
            null_mut(),
            &i18n::t(lang, "提示"),
            &i18n::t(
                lang,
                "PetitPlanetFpsUnlocker 已在运行中，请检查右下角系统托盘图标。",
            ),
        );
        return;
    }

    let code = run_main_window(gate);
    if code != 0 {
        std::process::exit(code);
    }
}
