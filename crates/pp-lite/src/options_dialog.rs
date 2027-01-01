//! Modal native Win32 Display & Automation Options dialog (replaces `OptionsForm.cs`).

use std::cell::{Cell, RefCell};
use std::ptr::{null, null_mut};

use pp_core::config::{AppConfig, SaveOutcome};
use pp_core::state::{WindowMode, parse_strict_int};
use pp_win32::config_store;
use pp_win32::display::{self, MonitorTarget};
use pp_win32::util::to_wide_null;
use windows_sys::Win32::Foundation::{COLORREF, HWND, LPARAM, LRESULT, RECT, WPARAM};
use windows_sys::Win32::Graphics::Gdi::{
    COLOR_BTNFACE, COLOR_WINDOWTEXT, GetSysColor, GetSysColorBrush, HDC, SetBkMode, SetTextColor,
    TRANSPARENT,
};
use windows_sys::Win32::System::LibraryLoader::GetModuleHandleW;
use windows_sys::Win32::UI::HiDpi::AdjustWindowRectExForDpi;
use windows_sys::Win32::UI::Input::KeyboardAndMouse::EnableWindow;
use windows_sys::Win32::UI::WindowsAndMessaging::{
    BN_CLICKED, BS_AUTOCHECKBOX, BS_DEFPUSHBUTTON, BS_PUSHBUTTON, CBN_SELCHANGE, CBS_DROPDOWNLIST,
    CS_HREDRAW, CS_VREDRAW, CreateWindowExW, DefWindowProcW, DestroyWindow, DispatchMessageW,
    EN_KILLFOCUS, ES_AUTOHSCROLL, ES_NUMBER, ES_READONLY, GWLP_USERDATA, GetMessageW,
    GetWindowLongPtrW, IDC_ARROW, IDOK, IsDialogMessageW, LoadCursorW, MSG, PostQuitMessage,
    RegisterClassExW, SW_SHOW, SWP_NOACTIVATE, SWP_NOZORDER, SetForegroundWindow,
    SetWindowLongPtrW, SetWindowPos, ShowWindow, TranslateMessage, WM_CLOSE, WM_COMMAND,
    WM_CTLCOLORSTATIC, WM_DESTROY, WM_DPICHANGED, WM_ENDSESSION, WM_NCDESTROY, WNDCLASSEXW,
    WS_CAPTION, WS_CHILD, WS_EX_CLIENTEDGE, WS_EX_DLGMODALFRAME, WS_POPUP, WS_SYSMENU, WS_TABSTOP,
    WS_VISIBLE, WS_VSCROLL,
};

use crate::i18n::{self, LANG_NAMES, LANG_TAGS, Lang};
use crate::ui_helpers::{
    Tooltip, UiFonts, center_over, combo_add, combo_clear, combo_get_sel, combo_replace_item,
    combo_set_sel, create_child, get_text, is_checked, place_dpi, scale_dpi, set_checked,
    set_enabled, set_font, set_text, set_visible, window_dpi,
};

const SS_LEFT: u32 = 0x0000_0000;

pub const IDC_OPT_SAVE: u16 = 3101;
pub const IDC_OPT_CANCEL: u16 = 3102;
pub const IDC_OPT_LOWER: u16 = 3103;
pub const IDC_OPT_BG_FPS: u16 = 3104;
pub const IDC_OPT_MODE: u16 = 3105;
pub const IDC_OPT_CUSTOM: u16 = 3106;
pub const IDC_OPT_WIDTH: u16 = 3107;
pub const IDC_OPT_HEIGHT: u16 = 3108;
pub const IDC_OPT_HZ: u16 = 3109;
pub const IDC_OPT_LANG: u16 = 3110;
const IDC_OPT_MONITOR: u16 = 3111;
const IDC_OPT_CURRENT_MODE: u16 = 3112;
const IDC_OPT_DESKTOP: u16 = 3113;
const IDC_OPT_PRIORITY: u16 = 3114;
const IDC_OPT_CLOSE: u16 = 3115;
const IDC_OPT_BACKUP: u16 = 3116;
const IDC_OPT_AGENT: u16 = 3117;

const CLASS_NAME: &str = "PP_Lite_OptionsDialog";

pub struct OptionsResult {
    pub failed: bool,
    pub saved: bool,
    pub lang_changed: bool,
    pub cleanup_warning: Option<String>,
}

struct DialogHost<'a> {
    done: Cell<bool>,
    lbl_feedback: Cell<HWND>,
    state: RefCell<DialogState<'a>>,
}

struct DialogState<'a> {
    hwnd: HWND,
    owner_cfg: &'a mut AppConfig,
    draft: AppConfig,
    monitors: Vec<MonitorTarget>,
    lang: Lang,
    lang_changed: bool,
    failed: bool,
    saved: bool,
    cleanup_warning: Option<String>,
    dpi: u32,
    fonts: UiFonts,
    tooltip: Option<Tooltip>,

    lbl_lang: HWND,
    cmb_lang: HWND,
    lbl_mon: HWND,
    cmb_mon: HWND,
    lbl_mode: HWND,
    cmb_mode: HWND,
    chk_custom: HWND,
    edt_w: HWND,
    lbl_x: HWND,
    edt_h: HWND,
    edt_hz: HWND,
    lbl_hz: HWND,
    btn_native: HWND,
    chk_desktop: HWND,
    lbl_prio: HWND,
    cmb_prio: HWND,
    chk_lower: HWND,
    edt_bg: HWND,
    lbl_bg_tail: HWND,
    chk_close: HWND,
    chk_agent: HWND,
    edt_req: HWND,
    lbl_feedback: HWND,
    btn_backup: HWND,
    btn_save: HWND,
    btn_cancel: HWND,

    feedback_key: String,
    feedback_raw: Option<String>,
    feedback_suffix: Option<&'static str>,
}

fn rgb(r: u8, g: u8, b: u8) -> COLORREF {
    (r as u32) | ((g as u32) << 8) | ((b as u32) << 16)
}

fn register_class() {
    static ONCE: std::sync::Once = std::sync::Once::new();
    ONCE.call_once(|| unsafe {
        let hinst = GetModuleHandleW(null());
        let cls = to_wide_null(CLASS_NAME);
        let wc = WNDCLASSEXW {
            cbSize: std::mem::size_of::<WNDCLASSEXW>() as u32,
            style: CS_HREDRAW | CS_VREDRAW,
            lpfnWndProc: Some(dialog_wndproc),
            cbClsExtra: 0,
            cbWndExtra: 0,
            hInstance: hinst,
            hIcon: null_mut(),
            hCursor: LoadCursorW(null_mut(), IDC_ARROW),
            hbrBackground: GetSysColorBrush(COLOR_BTNFACE),
            lpszMenuName: null(),
            lpszClassName: cls.as_ptr(),
            hIconSm: null_mut(),
        };
        RegisterClassExW(&wc);
    });
}

pub fn show_options_dialog(owner: HWND, owner_cfg: &mut AppConfig) -> OptionsResult {
    register_class();
    let draft = owner_cfg.snapshot();
    let monitors = display::monitors();
    let lang = i18n::resolve_current(&draft.lite_language);
    let dpi = window_dpi(owner);
    let fonts = UiFonts::create_for_dpi(dpi);

    let host = Box::new(DialogHost {
        done: Cell::new(false),
        lbl_feedback: Cell::new(null_mut()),
        state: RefCell::new(DialogState {
            hwnd: null_mut(),
            owner_cfg,
            draft,
            monitors,
            lang,
            lang_changed: false,
            failed: false,
            saved: false,
            cleanup_warning: None,
            dpi,
            fonts,
            tooltip: None,
            lbl_lang: null_mut(),
            cmb_lang: null_mut(),
            lbl_mon: null_mut(),
            cmb_mon: null_mut(),
            lbl_mode: null_mut(),
            cmb_mode: null_mut(),
            chk_custom: null_mut(),
            edt_w: null_mut(),
            lbl_x: null_mut(),
            edt_h: null_mut(),
            edt_hz: null_mut(),
            lbl_hz: null_mut(),
            btn_native: null_mut(),
            chk_desktop: null_mut(),
            lbl_prio: null_mut(),
            cmb_prio: null_mut(),
            chk_lower: null_mut(),
            edt_bg: null_mut(),
            lbl_bg_tail: null_mut(),
            chk_close: null_mut(),
            chk_agent: null_mut(),
            edt_req: null_mut(),
            lbl_feedback: null_mut(),
            btn_backup: null_mut(),
            btn_save: null_mut(),
            btn_cancel: null_mut(),
            feedback_key: String::new(),
            feedback_raw: None,
            feedback_suffix: None,
        }),
    });

    let style = WS_POPUP | WS_CAPTION | WS_SYSMENU;
    let ex_style = WS_EX_DLGMODALFRAME;
    let mut rc = RECT {
        left: 0,
        top: 0,
        right: scale_dpi(496, dpi),
        bottom: scale_dpi(535, dpi),
    };
    unsafe {
        AdjustWindowRectExForDpi(&mut rc, style, 0, ex_style, dpi);
        let hinst = GetModuleHandleW(null());
        let cls = to_wide_null(CLASS_NAME);
        let title = to_wide_null(&i18n::t(lang, "显示与自动化 · 下次启动或接管时应用"));
        let hwnd = CreateWindowExW(
            ex_style,
            cls.as_ptr(),
            title.as_ptr(),
            style,
            0,
            0,
            rc.right - rc.left,
            rc.bottom - rc.top,
            owner,
            null_mut(),
            hinst,
            null(),
        );
        if hwnd.is_null() {
            return OptionsResult {
                failed: false,
                saved: false,
                lang_changed: false,
                cleanup_warning: None,
            };
        }
        {
            let mut st = host.state.borrow_mut();
            st.hwnd = hwnd;
            st.build_controls();
            host.lbl_feedback.set(st.lbl_feedback);
            st.layout_controls();
            st.populate_values();
            st.translate_all();
            st.refresh_options();
        }
        let ptr = &*host as *const DialogHost<'_>;
        SetWindowLongPtrW(hwnd, GWLP_USERDATA, ptr as isize);

        center_over(hwnd, owner);
        EnableWindow(owner, 0);
        ShowWindow(hwnd, SW_SHOW);

        let mut msg: MSG = std::mem::zeroed();
        while !host.done.get() {
            let gm = GetMessageW(&mut msg, null_mut(), 0, 0);
            if gm == 0 {
                // Re-post WM_QUIT so the outer main loop observes shutdown cleanly.
                PostQuitMessage(msg.wParam as i32);
                break;
            }
            if gm < 0 {
                break;
            }
            if IsDialogMessageW(hwnd, &msg) == 0 {
                TranslateMessage(&msg);
                DispatchMessageW(&msg);
            }
        }

        EnableWindow(owner, 1);
        SetForegroundWindow(owner);
        SetWindowLongPtrW(hwnd, GWLP_USERDATA, 0);
        DestroyWindow(hwnd);
        host.state.borrow_mut().hwnd = null_mut();
    }

    let st = host.state.borrow();
    OptionsResult {
        failed: st.failed && !st.saved,
        saved: st.saved,
        lang_changed: st.lang_changed,
        cleanup_warning: st.cleanup_warning.clone(),
    }
}

impl<'a> DialogState<'a> {
    fn build_controls(&mut self) {
        let p = self.hwnd;
        let f = self.fonts.normal;
        let st_lbl = WS_CHILD | WS_VISIBLE | SS_LEFT;
        let st_cmb = WS_CHILD | WS_VISIBLE | WS_TABSTOP | WS_VSCROLL | CBS_DROPDOWNLIST as u32;
        let st_chk = WS_CHILD | WS_VISIBLE | WS_TABSTOP | BS_AUTOCHECKBOX as u32;
        let st_num = WS_CHILD | WS_VISIBLE | WS_TABSTOP | ES_AUTOHSCROLL as u32 | ES_NUMBER as u32;
        let st_btn = WS_CHILD | WS_VISIBLE | WS_TABSTOP | BS_PUSHBUTTON as u32;
        let st_def = WS_CHILD | WS_VISIBLE | WS_TABSTOP | BS_DEFPUSHBUTTON as u32;

        self.lbl_lang = create_child(p, "STATIC", "", 0, st_lbl, 0, f);
        self.cmb_lang = create_child(p, "COMBOBOX", "", 0, st_cmb, IDC_OPT_LANG, f);

        self.lbl_mon = create_child(p, "STATIC", "", 0, st_lbl, 0, f);
        self.cmb_mon = create_child(p, "COMBOBOX", "", 0, st_cmb, IDC_OPT_MONITOR, f);

        self.lbl_mode = create_child(p, "STATIC", "", 0, st_lbl, 0, f);
        self.cmb_mode = create_child(p, "COMBOBOX", "", 0, st_cmb, IDC_OPT_MODE, f);

        self.chk_custom = create_child(p, "BUTTON", "", 0, st_chk, IDC_OPT_CUSTOM, f);
        self.edt_w = create_child(p, "EDIT", "", WS_EX_CLIENTEDGE, st_num, IDC_OPT_WIDTH, f);
        self.lbl_x = create_child(p, "STATIC", "×", 0, st_lbl, 0, f);
        self.edt_h = create_child(p, "EDIT", "", WS_EX_CLIENTEDGE, st_num, IDC_OPT_HEIGHT, f);
        self.edt_hz = create_child(p, "EDIT", "", WS_EX_CLIENTEDGE, st_num, IDC_OPT_HZ, f);
        self.lbl_hz = create_child(p, "STATIC", "Hz", 0, st_lbl, 0, f);
        self.btn_native = create_child(p, "BUTTON", "", 0, st_btn, IDC_OPT_CURRENT_MODE, f);

        self.chk_desktop = create_child(p, "BUTTON", "", 0, st_chk, IDC_OPT_DESKTOP, f);

        self.lbl_prio = create_child(p, "STATIC", "", 0, st_lbl, 0, f);
        self.cmb_prio = create_child(p, "COMBOBOX", "", 0, st_cmb, IDC_OPT_PRIORITY, f);

        self.chk_lower = create_child(p, "BUTTON", "", 0, st_chk, IDC_OPT_LOWER, f);
        self.edt_bg = create_child(p, "EDIT", "", WS_EX_CLIENTEDGE, st_num, IDC_OPT_BG_FPS, f);
        self.lbl_bg_tail = create_child(p, "STATIC", "", 0, st_lbl, 0, f);

        self.chk_close = create_child(p, "BUTTON", "", 0, st_chk, IDC_OPT_CLOSE, f);
        self.chk_agent = create_child(p, "BUTTON", "", 0, st_chk, IDC_OPT_AGENT, f);
        self.edt_req = create_child(
            p,
            "EDIT",
            "Lite · Windows x64 · Native Win32 (Rust)",
            0,
            WS_CHILD | WS_VISIBLE | ES_READONLY as u32,
            0,
            f,
        );
        self.lbl_feedback = create_child(p, "STATIC", "", 0, st_lbl, 0, f);

        self.btn_backup = create_child(
            p,
            "BUTTON",
            "",
            0,
            WS_CHILD | WS_TABSTOP | BS_PUSHBUTTON as u32,
            IDC_OPT_BACKUP,
            f,
        );
        self.btn_save = create_child(p, "BUTTON", "", 0, st_def, IDC_OPT_SAVE, f);
        self.btn_cancel = create_child(p, "BUTTON", "", 0, st_btn, IDC_OPT_CANCEL, f);

        self.tooltip = Some(Tooltip::create(p));
    }

    fn apply_fonts(&self) {
        let f = self.fonts.normal;
        for h in [
            self.lbl_lang,
            self.cmb_lang,
            self.lbl_mon,
            self.cmb_mon,
            self.lbl_mode,
            self.cmb_mode,
            self.chk_custom,
            self.edt_w,
            self.lbl_x,
            self.edt_h,
            self.edt_hz,
            self.lbl_hz,
            self.btn_native,
            self.chk_desktop,
            self.lbl_prio,
            self.cmb_prio,
            self.chk_lower,
            self.edt_bg,
            self.lbl_bg_tail,
            self.chk_close,
            self.chk_agent,
            self.edt_req,
            self.lbl_feedback,
            self.btn_backup,
            self.btn_save,
            self.btn_cancel,
        ] {
            set_font(h, f);
        }
    }

    fn layout_controls(&self) {
        let d = self.dpi;
        place_dpi(self.lbl_lang, 18, 22, 98, 20, d);
        place_dpi(self.cmb_lang, 120, 18, 350, 180, d);

        place_dpi(self.lbl_mon, 18, 67, 98, 20, d);
        place_dpi(self.cmb_mon, 120, 63, 350, 200, d);

        place_dpi(self.lbl_mode, 18, 107, 98, 20, d);
        place_dpi(self.cmb_mode, 120, 103, 350, 200, d);

        place_dpi(self.chk_custom, 18, 147, 300, 22, d);
        place_dpi(self.edt_w, 18, 177, 80, 24, d);
        place_dpi(self.lbl_x, 105, 181, 20, 20, d);
        place_dpi(self.edt_h, 130, 177, 80, 24, d);
        place_dpi(self.edt_hz, 235, 177, 80, 24, d);
        place_dpi(self.lbl_hz, 320, 181, 30, 20, d);
        place_dpi(self.btn_native, 378, 175, 92, 29, d);

        place_dpi(self.chk_desktop, 18, 215, 452, 22, d);

        place_dpi(self.lbl_prio, 18, 257, 98, 20, d);
        place_dpi(self.cmb_prio, 120, 253, 350, 180, d);

        place_dpi(self.chk_lower, 18, 300, 145, 22, d);
        place_dpi(self.edt_bg, 165, 297, 80, 24, d);
        place_dpi(self.lbl_bg_tail, 250, 300, 226, 22, d);

        place_dpi(self.chk_close, 18, 335, 452, 22, d);
        place_dpi(self.chk_agent, 18, 360, 460, 22, d);
        place_dpi(self.edt_req, 18, 388, 460, 20, d);
        place_dpi(self.lbl_feedback, 18, 410, 460, 40, d);

        place_dpi(self.btn_backup, 174, 472, 90, 32, d);
        place_dpi(self.btn_save, 280, 472, 90, 32, d);
        place_dpi(self.btn_cancel, 380, 472, 90, 32, d);
    }

    fn populate_values(&mut self) {
        combo_clear(self.cmb_lang);
        for name in LANG_NAMES {
            combo_add(self.cmb_lang, name);
        }
        combo_set_sel(
            self.cmb_lang,
            i18n::tag_index(&self.draft.lite_language) as i32,
        );

        self.populate_monitors();
        self.populate_modes();
        self.populate_priorities();

        set_checked(self.chk_custom, self.draft.custom_mode);
        set_checked(self.chk_desktop, self.draft.change_desktop);
        set_checked(self.chk_lower, self.draft.reduce_background);
        set_checked(self.chk_close, self.draft.auto_close);
        set_checked(self.chk_agent, self.draft.fps_agent);
        set_text(self.edt_w, &self.draft.width.to_string());
        set_text(self.edt_h, &self.draft.height.to_string());
        set_text(self.edt_hz, &self.draft.refresh.to_string());
        set_text(self.edt_bg, &self.draft.background_fps.to_string());
    }

    fn populate_monitors(&self) {
        let prev = combo_get_sel(self.cmb_mon);
        combo_clear(self.cmb_mon);
        let mut selected = 0i32;
        for (i, m) in self.monitors.iter().enumerate() {
            let tag = if m.screen.primary {
                i18n::t(self.lang, "（主） ")
            } else {
                " ".to_string()
            };
            let label = format!("{}{tag}{}", m.screen.device_name, m.current.label());
            combo_add(self.cmb_mon, &label);
            if prev < 0
                && (m.id == self.draft.monitor_id
                    || (self.draft.monitor_id.is_empty() && m.screen.primary))
            {
                selected = i as i32;
            }
        }
        if prev >= 0 && (prev as usize) < self.monitors.len() {
            combo_set_sel(self.cmb_mon, prev);
        } else if !self.monitors.is_empty() {
            combo_set_sel(self.cmb_mon, selected);
        }
    }

    fn populate_modes(&self) {
        let prev = combo_get_sel(self.cmb_mode);
        combo_clear(self.cmb_mode);
        for key in [
            "保持原样",
            "窗口 · 自动居中",
            "无边框窗口 · 自动居中",
            "无边框全屏",
            "独占全屏请求 · 仅启动时",
        ] {
            combo_add(self.cmb_mode, &i18n::t(self.lang, key));
        }
        let sel = if prev >= 0 {
            prev
        } else {
            self.draft.window_mode as i32
        };
        combo_set_sel(self.cmb_mode, sel);
    }

    fn populate_priorities(&self) {
        let prev = combo_get_sel(self.cmb_prio);
        combo_clear(self.cmb_prio);
        for key in ["低于正常", "保持原优先级", "高于正常"] {
            combo_add(self.cmb_prio, &i18n::t(self.lang, key));
        }
        let sel = if prev >= 0 {
            prev
        } else {
            (self.draft.priority + 1).clamp(0, 2)
        };
        combo_set_sel(self.cmb_prio, sel);
    }

    fn translate_all(&self) {
        let l = self.lang;
        set_text(
            self.hwnd,
            &i18n::t(l, "显示与自动化 · 下次启动或接管时应用"),
        );
        set_text(self.lbl_lang, &i18n::t(l, "语言"));
        combo_replace_item(self.cmb_lang, 0, &i18n::t(l, "跟随系统"));
        set_text(self.lbl_mon, &i18n::t(l, "目标显示器"));
        self.populate_monitors();
        set_text(self.lbl_mode, &i18n::t(l, "窗口模式"));
        self.populate_modes();
        set_text(self.chk_custom, &i18n::t(l, "指定尺寸和刷新率"));
        set_text(self.btn_native, &i18n::t(l, "当前模式"));
        set_text(
            self.chk_desktop,
            &i18n::t(l, "临时切换系统显示模式，结束管理时恢复"),
        );
        set_text(self.lbl_prio, &i18n::t(l, "进程优先级"));
        self.populate_priorities();
        set_text(self.chk_lower, &i18n::t(l, "游戏不可见时降至"));
        set_text(self.lbl_bg_tail, &i18n::t(l, "FPS，重新可见时恢复目标值"));
        set_text(
            self.chk_close,
            &i18n::t(l, "游戏退出并完成恢复后关闭解锁器"),
        );
        set_text(
            self.chk_agent,
            &i18n::t(l, "启用内置帧率代理（默认开启，修改进程，存在风险）"),
        );
        set_text(self.btn_backup, &i18n::t(l, "另存草稿"));
        set_text(self.btn_save, &i18n::t(l, "保存"));
        set_text(self.btn_cancel, &i18n::t(l, "取消"));

        if let Some(tip) = &self.tooltip {
            tip.set(
                self.hwnd,
                self.chk_lower,
                &i18n::t(l, "最小化、隐藏或完全遮挡时才降帧，部分可见不降帧。"),
            );
            tip.set(
                self.hwnd,
                self.chk_agent,
                &i18n::t(l, "默认开启。代理在启动时注入游戏进程并在进程内维持帧率，模块不隐藏；关闭后仅用外部监控，保护收紧时会安全停止调帧。"),
            );
        }
        self.render_feedback();
    }

    fn render_feedback(&self) {
        let mut text = if let Some(raw) = &self.feedback_raw {
            i18n::t(self.lang, raw)
        } else {
            i18n::t(self.lang, &self.feedback_key)
        };
        if let Some(suf) = self.feedback_suffix {
            text.push_str(&i18n::t(self.lang, suf));
        }
        set_text(self.lbl_feedback, &text);
    }

    fn set_feedback_key(&mut self, key: &str) {
        self.feedback_key = key.to_string();
        self.feedback_raw = None;
        self.feedback_suffix = None;
        self.render_feedback();
    }

    fn set_feedback_raw(&mut self, raw: String) {
        self.feedback_raw = Some(raw);
        self.feedback_suffix = None;
        self.render_feedback();
    }

    fn set_feedback_raw_with_suffix(&mut self, raw: String, suffix: &'static str) {
        self.feedback_raw = Some(raw);
        self.feedback_suffix = Some(suffix);
        self.render_feedback();
    }

    fn refresh_options(&mut self) {
        let custom = is_checked(self.chk_custom);
        set_enabled(self.edt_w, custom);
        set_enabled(self.edt_h, custom);
        set_enabled(self.edt_hz, custom);
        set_enabled(self.btn_native, custom && !self.monitors.is_empty());
        set_enabled(self.chk_desktop, custom);
        set_enabled(self.edt_bg, is_checked(self.chk_lower));

        let mode = combo_get_sel(self.cmb_mode);
        let hint = if mode == WindowMode::Exclusive as i32 {
            "仅向 Unity 请求独占模式，实际结果需在游戏中核实。接管时无法切换独占模式。"
        } else {
            "窗口会限制在目标工作区内。仅勾选系统显示模式时切换桌面分辨率和刷新率。"
        };
        self.set_feedback_key(hint);
    }

    fn on_lang_change(&mut self) {
        let idx = combo_get_sel(self.cmb_lang);
        if idx < 0 || (idx as usize) >= LANG_TAGS.len() {
            return;
        }
        let tag = LANG_TAGS[idx as usize];
        if self.draft.lite_language == tag {
            return;
        }
        if let Err(err) =
            config_store::save_language(self.owner_cfg, true, tag, Some(&mut self.draft))
        {
            combo_set_sel(
                self.cmb_lang,
                i18n::tag_index(&self.draft.lite_language) as i32,
            );
            self.set_feedback_raw(err);
            return;
        }
        self.lang = i18n::resolve_current(&self.owner_cfg.lite_language);
        self.lang_changed = true;
        self.translate_all();
        if self.owner_cfg.last_save_outcome == SaveOutcome::CommittedCleanupFailed
            && let Some(warn) = self.owner_cfg.last_cleanup_warning.clone()
        {
            self.set_feedback_raw(warn);
        }
    }

    fn on_current_mode(&mut self) {
        let idx = combo_get_sel(self.cmb_mon);
        let Some(selected_id) = self.monitors.get(idx as usize).map(|m| m.id.clone()) else {
            return;
        };
        let Some(live_mon) = display::find_monitor(&selected_id) else {
            self.monitors = display::monitors();
            self.populate_monitors();
            self.set_feedback_key("显示器已断开，请重新打开设置并选择。");
            return;
        };
        set_text(self.edt_w, &live_mon.current.width.to_string());
        set_text(self.edt_h, &live_mon.current.height.to_string());
        set_text(self.edt_hz, &live_mon.current.hz.max(2).to_string());
    }

    fn on_save(&mut self, is_backup: bool) -> bool {
        let custom = is_checked(self.chk_custom);
        let lower = is_checked(self.chk_lower);
        let (w, h, hz) = if custom {
            let Some(w) = parse_strict_int(&get_text(self.edt_w), 640, 32768) else {
                self.set_feedback_key(
                    "请填写整数。宽 640–32768，高 480–32768，Hz 2–2000，后台帧率 1–1000。",
                );
                return false;
            };
            let Some(h) = parse_strict_int(&get_text(self.edt_h), 480, 32768) else {
                self.set_feedback_key(
                    "请填写整数。宽 640–32768，高 480–32768，Hz 2–2000，后台帧率 1–1000。",
                );
                return false;
            };
            let Some(hz) = parse_strict_int(&get_text(self.edt_hz), 2, 2000) else {
                self.set_feedback_key(
                    "请填写整数。宽 640–32768，高 480–32768，Hz 2–2000，后台帧率 1–1000。",
                );
                return false;
            };
            (w, h, hz)
        } else {
            (self.draft.width, self.draft.height, self.draft.refresh)
        };
        let bg = if lower {
            let Some(bg) = parse_strict_int(&get_text(self.edt_bg), 1, 1000) else {
                self.set_feedback_key(
                    "请填写整数。宽 640–32768，高 480–32768，Hz 2–2000，后台帧率 1–1000。",
                );
                return false;
            };
            bg
        } else {
            self.draft.background_fps
        };

        let mon_idx = combo_get_sel(self.cmb_mon);
        let mon_id = self.monitors.get(mon_idx as usize).map(|m| m.id.as_str());
        if let Err(err) = display::apply_options_to_config(
            &mut self.draft,
            mon_id,
            combo_get_sel(self.cmb_mode),
            custom,
            w,
            h,
            hz,
            is_checked(self.chk_desktop),
            combo_get_sel(self.cmb_prio) - 1,
            is_checked(self.chk_close),
            lower,
            bg,
        ) {
            self.set_feedback_raw(err);
            return false;
        }

        self.draft.fps_agent = is_checked(self.chk_agent);
        if is_backup {
            match config_store::preserve_draft(&self.draft) {
                Ok((msg, _)) => self.set_feedback_raw(msg),
                Err(msg) => self.set_feedback_raw(msg),
            }
            return false;
        }

        if let Err(err) = config_store::save_options(self.owner_cfg, &mut self.draft) {
            self.failed = true;
            self.set_feedback_raw_with_suffix(err, " 可继续编辑、重试或另存草稿。");
            set_visible(self.btn_backup, true);
            return false;
        }

        if self.owner_cfg.last_save_outcome == SaveOutcome::CommittedCleanupFailed {
            self.cleanup_warning = self.owner_cfg.last_cleanup_warning.clone();
        }
        self.saved = true;
        true
    }

    fn on_number_blur(&mut self, id: u16) {
        let (hwnd, min, max) = match id {
            IDC_OPT_WIDTH => (self.edt_w, 640, 32768),
            IDC_OPT_HEIGHT => (self.edt_h, 480, 32768),
            IDC_OPT_HZ => (self.edt_hz, 2, 2000),
            IDC_OPT_BG_FPS => (self.edt_bg, 1, 1000),
            _ => return,
        };
        if parse_strict_int(&get_text(hwnd), min, max).is_none() {
            self.set_feedback_key("请输入范围内的整数，或取消更改。");
        }
    }
}

unsafe extern "system" fn dialog_wndproc(
    hwnd: HWND,
    msg: u32,
    wparam: WPARAM,
    lparam: LPARAM,
) -> LRESULT {
    let ptr = unsafe { GetWindowLongPtrW(hwnd, GWLP_USERDATA) as *const DialogHost<'_> };
    if ptr.is_null() {
        return unsafe { DefWindowProcW(hwnd, msg, wparam, lparam) };
    }
    let host = unsafe { &*ptr };

    match msg {
        WM_CTLCOLORSTATIC => {
            let hdc = wparam as HDC;
            let ctrl = lparam as HWND;
            unsafe {
                SetBkMode(hdc, TRANSPARENT as i32);
                if ctrl == host.lbl_feedback.get() {
                    SetTextColor(hdc, rgb(72, 61, 139));
                } else {
                    SetTextColor(hdc, GetSysColor(COLOR_WINDOWTEXT));
                }
                GetSysColorBrush(COLOR_BTNFACE) as LRESULT
            }
        }
        WM_CLOSE | WM_DESTROY | WM_NCDESTROY => {
            host.done.set(true);
            0
        }
        WM_ENDSESSION => {
            if wparam != 0 {
                host.done.set(true);
            }
            0
        }
        WM_COMMAND => {
            let id = (wparam & 0xFFFF) as u16;
            let code = ((wparam >> 16) & 0xFFFF) as u32;
            if let Ok(mut state) = host.state.try_borrow_mut() {
                match (id, code) {
                    (IDC_OPT_SAVE, BN_CLICKED) | (IDOK_U16, BN_CLICKED) => {
                        if state.on_save(false) {
                            host.done.set(true);
                        }
                    }
                    (IDC_OPT_BACKUP, BN_CLICKED) => {
                        let _ = state.on_save(true);
                    }
                    (IDC_OPT_CANCEL, BN_CLICKED) | (2, BN_CLICKED) => host.done.set(true),
                    (IDC_OPT_CURRENT_MODE, BN_CLICKED) => state.on_current_mode(),
                    (
                        IDC_OPT_CUSTOM | IDC_OPT_DESKTOP | IDC_OPT_LOWER | IDC_OPT_AGENT,
                        BN_CLICKED,
                    ) => state.refresh_options(),
                    (IDC_OPT_MODE, CBN_SELCHANGE) => state.refresh_options(),
                    (IDC_OPT_LANG, CBN_SELCHANGE) => state.on_lang_change(),
                    (
                        IDC_OPT_WIDTH | IDC_OPT_HEIGHT | IDC_OPT_HZ | IDC_OPT_BG_FPS,
                        EN_KILLFOCUS,
                    ) => state.on_number_blur(id),
                    _ => {}
                }
            }
            0
        }
        WM_DPICHANGED => {
            let new_dpi = (wparam & 0xFFFF) as u32;
            let rect = unsafe { *(lparam as *const RECT) };
            if let Ok(mut state) = host.state.try_borrow_mut() {
                state.dpi = if new_dpi == 0 { 96 } else { new_dpi };
                let fonts = UiFonts::create_for_dpi(state.dpi);
                let _previous = std::mem::replace(&mut state.fonts, fonts);
                state.apply_fonts();
                state.layout_controls();
            }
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
            0
        }
        _ => unsafe { DefWindowProcW(hwnd, msg, wparam, lparam) },
    }
}

const IDOK_U16: u16 = IDOK as u16;
