//! Lite localization (`Follow System` / `简体中文` / `English`), matching v1.0.4 Final `Localization.cs`.

use windows_sys::Win32::Globalization::GetUserDefaultLocaleName;

#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub enum Lang {
    ZhCn,
    En,
}

pub const LANG_TAGS: [&str; 3] = ["", "zh-CN", "en"];
pub const LANG_NAMES: [&str; 3] = ["跟随系统", "简体中文", "English"];

pub fn tag_index(tag: &str) -> usize {
    LANG_TAGS.iter().position(|t| *t == tag).unwrap_or(0)
}

pub fn system_locale_tag() -> String {
    let mut buf = [0u16; 85];
    // SAFETY: valid writable buffer with exact length.
    let len = unsafe { GetUserDefaultLocaleName(buf.as_mut_ptr(), buf.len() as i32) };
    if len <= 1 {
        return String::from("en-US");
    }
    String::from_utf16_lossy(&buf[..(len as usize - 1)])
}

pub fn resolve(preference: &str, system: &str) -> Lang {
    match preference {
        "zh-CN" => return Lang::ZhCn,
        "en" => return Lang::En,
        _ => {}
    }
    let primary = system.split(['-', '_']).next().unwrap_or("");
    if primary.eq_ignore_ascii_case("zh") {
        Lang::ZhCn
    } else {
        Lang::En
    }
}

pub fn resolve_current(preference: &str) -> Lang {
    resolve(preference, &system_locale_tag())
}

const EXACT_COUNT: usize = 166;

// Readable source-of-truth translation table evaluated strictly at compile time into
// `EXACT_HASHES` + `EXACT_META` + `EXACT_EN_BLOB` (so neither a ~7.1 KiB `.text` match tree
// nor duplicate Chinese key slices / `.reloc` pointers are emitted into the Lite binary).
const EXACT_PAIRS: [(&str, &str); EXACT_COUNT] = [
    (
        " 可继续编辑、重试或另存草稿。",
        " Keep editing, retry or save a copy.",
    ),
    (" 已保留原配置备份。", " Original settings backed up."),
    ("FPS，重新可见时恢复目标值", "FPS. Restore when visible."),
    (
        "PetitPlanetFpsUnlocker 已在运行中，请检查右下角系统托盘图标。",
        "PetitPlanetFpsUnlocker is already running. Check the system tray.",
    ),
    ("[已隐藏]", "[Hidden]"),
    (
        "config.ini 中包含异常项，已保留有效配置并对异常项恢复默认值。",
        "Invalid settings in config.ini were reset. Valid settings were kept.",
    ),
    (
        "。已停止自动写入，请核对后重新打开。",
        ". Auto-save stopped; review copies and reopen.",
    ),
    (
        "不支持此显示模式，请检查尺寸和刷新率。",
        "Unsupported mode. Check the size and refresh rate.",
    ),
    (
        "临时切换系统显示模式，结束管理时恢复",
        "Temporarily change display mode and restore on stop",
    ),
    (
        "仅向 Unity 请求独占模式，实际结果需在游戏中核实。接管时无法切换独占模式。",
        "Check exclusive mode in the game. Unity only receives a request. Exclusive mode is unavailable when attaching.",
    ),
    (
        "仅在信任这两个文件时确认接管。",
        "Confirm only if you trust both files.",
    ),
    (
        "优先级调整失败或不受支持，帧率监控继续。",
        "Priority adjustment failed or is unsupported. FPS monitoring continues.",
    ),
    (
        "优先级调整失败或不受支持，帧率监控继续。已保留配置，将在下次启动或接管时重试。",
        "Priority adjustment failed or is unsupported. FPS monitoring continues. Your setting is saved and will retry on the next launch or attach.",
    ),
    (
        "会话尚未完成清理，请稍后重试。",
        "Session cleanup is still running. Try again later.",
    ),
    ("低于正常", "Below normal"),
    (
        "使用提示：请在游戏「设置 → 图像」中关闭垂直同步，再启动或接管游戏。",
        "Turn off VSync in Settings → Graphics before launching or attaching.",
    ),
    ("保存", "Save"),
    ("保存共享配置失败：", "Could not save shared settings. "),
    ("保存配置失败。", "Could not save settings."),
    ("保存配置失败：", "Could not save settings. "),
    ("保持原优先级", "Unchanged"),
    ("保持原样", "Unchanged"),
    ("停止管理", "Stop"),
    (
        "停止超时，后台清理尚未完成。请稍后再次退出。",
        "Stop timed out. Background cleanup continues. Try exiting later.",
    ),
    (
        "停止超时，请等待现有会话清理。",
        "Stop timed out. Wait for session cleanup.",
    ),
    (
        "共享配置发生并发冲突，已停止自动写入，请核对后重新打开。",
        "Concurrent conflict in shared settings. Auto-save stopped; review copies and reopen.",
    ),
    (
        "共享配置已从外部更改，未覆盖。可保留编辑或另存副本后重新打开。",
        "Shared settings changed elsewhere. Nothing was overwritten. Keep your edits or save a copy and reopen.",
    ),
    (
        "写入期间共享配置已变化，未覆盖。",
        "Settings changed during save. Nothing was overwritten.",
    ),
    (
        "原显示器已断开，请重新连接原屏后重开工具。",
        "Reconnect the original display and restart this app.",
    ),
    ("取消", "Cancel"),
    (
        "取消操作超时，仍在等待清理。请稍后再次退出。",
        "Cancellation timed out. Wait for cleanup before exiting again.",
    ),
    ("另存副本", "Save a copy"),
    (
        "另存本次设置并退出？选择“否”返回编辑。",
        "Save a copy and quit? Choose No to keep editing.",
    ),
    ("另存草稿", "Save copy"),
    ("可选启动参数：", "Launch options"),
    ("后台帧率", "Background FPS"),
    (
        "启动《星布谷地》并解锁帧率",
        "Launch PetitPlanet and unlock FPS",
    ),
    ("启动失败", "Launch failed"),
    ("启动并解锁", "Launch & unlock"),
    (
        "启动游戏后自动最小化到系统托盘",
        "Minimize to tray on launch",
    ),
    ("启动游戏并解锁", "Launch and unlock"),
    (
        "已停止管理，游戏将继续运行。",
        "Management stopped. The game will continue running.",
    ),
    ("已关闭自动接管。", "Auto attach off."),
    (
        "已取消启动未确认数字签名状态的程序。",
        "Launch cancelled because the signature was not confirmed.",
    ),
    ("已取消接管。", "Attach cancelled."),
    ("已启动", "Launched"),
    ("已应用所选设置。", "Selected settings applied."),
    ("已接管", "Attached"),
    (
        "已最小化到系统托盘，双击恢复窗口或右键快捷切换帧率。",
        "Minimized to tray. Double-click to restore or right-click to change FPS.",
    ),
    (
        "已清理上次会话并核对原显示配置。",
        "Previous session cleaned up. Display settings verified.",
    ),
    ("已登记版本", "registered version"),
    (
        "已结束本次管理，未确认游戏退出，未关闭游戏。",
        "Management ended. Game exit was not confirmed. The game was not closed.",
    ),
    ("已识别并验证游戏安装路径。", "Game path verified."),
    (
        "已请求 Unity 独占全屏，实际模式需在游戏中确认。",
        "Requested Unity exclusive full screen. Verify the active mode in the game.",
    ),
    (
        "已请求取消，等待当前操作结束。",
        "Cancellation requested. Waiting for the current operation.",
    ),
    ("引擎信息：", "Engine: "),
    (
        "引擎信息：正在检查游戏引擎与特征码...",
        "Engine: Checking the game engine and signature…",
    ),
    (
        "引擎信息：等待选择游戏路径...",
        "Engine: Waiting for a game path…",
    ),
    (
        "引擎信息：路径包含非法字符，请重新选择 PetitPlanet.exe",
        "Engine: Invalid path. Choose PetitPlanet.exe again.",
    ),
    (
        "引擎信息：首次使用请点击右上角「浏览...」选择 PetitPlanet.exe",
        "Engine: Click Browse to choose PetitPlanet.exe.",
    ),
    ("当前模式", "Current"),
    ("快捷切换帧率", "Quick FPS"),
    (
        "恢复未完成，已保留记录。",
        "Recovery incomplete. Record retained. ",
    ),
    (
        "恢复记录损坏或不可读。请备份 %LOCALAPPDATA%\\PetitPlanetFpsUnlocker\\display-recovery.dat 并反馈。",
        "Recovery data is corrupt or unreadable. Back up %LOCALAPPDATA%\\PetitPlanetFpsUnlocker\\display-recovery.dat and report this issue.",
    ),
    ("指定尺寸和刷新率", "Set size and refresh rate"),
    (
        "接管不支持独占全屏，请先在显示设置中更改模式。",
        "Change the display mode before attaching. Exclusive fullscreen is unsupported.",
    ),
    ("接管已运行游戏", "Attach"),
    ("接管游戏", "Attach to game"),
    ("提示", "Notice"),
    ("操作处理中…", "Working…"),
    ("数字签名状态确认", "Confirm digital signature status"),
    (
        "无法打开 GitHub，请检查默认浏览器。",
        "Cannot open GitHub. Check your default browser.",
    ),
    (
        "无法确认或唤醒已有实例，请检查系统托盘及两次启动的权限。",
        "Unable to check or activate a running instance. Check the system tray and both launch permissions.",
    ),
    ("无边框全屏", "Borderless full screen"),
    ("无边框窗口 · 自动居中", "Borderless window · centered"),
    (
        "旧游戏仍在运行或无法确认已退出，请退出旧游戏后重开工具。",
        "The previous game may still be running. Exit it and reopen this app.",
    ),
    ("显示与优先级：", "Display and priority: "),
    ("显示与自动化", "Settings"),
    (
        "显示与自动化 · 下次启动或接管时应用",
        "Settings · Applies on next launch or attach",
    ),
    ("显示主窗口", "Show window"),
    (
        "显示器已断开，请重新打开设置并选择。",
        "Display disconnected. Reopen settings and select a display.",
    ),
    (
        "显示模式已更改，保留当前桌面。请核对显示设置，确认后再恢复原模式并重开工具。",
        "Display mode changed. Current desktop preserved. Verify the settings before restoring the original mode and reopening the app.",
    ),
    ("显示设置未应用：", "Display settings were not applied. "),
    ("显示配置恢复", "Restore display settings"),
    (
        "替换时检测到外部更改，且活动文件已被第三方再次修改，未回写覆盖。当前活动值：",
        "External change detected during replace; active file was modified again by another writer and not overwritten. Active: ",
    ),
    (
        "替换时检测到外部更改，但无法安全恢复外部版本（",
        "External change detected during replace; could not safely restore external version (",
    ),
    (
        "替换时检测到外部更改，已恢复外部版本为活动配置，未覆盖。当前活动值：",
        "External change detected during replace; external version restored without overwrite. Active: ",
    ),
    (
        "替换时检测到外部更改，恢复后活动文件再次发生变化。当前活动值：",
        "External change detected during replace; active file changed again after restore. Active: ",
    ),
    (
        "替换时检测到外部更改，恢复期间出现第三次并发写入，未再次回写。当前活动值：",
        "External change detected during replace; a third concurrent write occurred during restore. Not overwritten. Active: ",
    ),
    (
        "最小化、隐藏或完全遮挡时才降帧，部分可见不降帧。",
        "Only lowers FPS when minimized, hidden or fully covered.",
    ),
    (
        "未找到可管理的游戏窗口。",
        "No manageable game window found.",
    ),
    ("未找到运行中的游戏。", "No running game found."),
    ("未登记版本", "unregistered version"),
    ("未知错误", "Unknown error"),
    (
        "未识别到通过验证的安装路径，请手动浏览。",
        "No verified install path found. Browse for the game.",
    ),
    (
        "本次设置已另存到配置目录：",
        "Saved a copy to the settings folder: ",
    ),
    ("核实签名", "Verify signatures"),
    ("核验中", "Checking"),
    ("正在停止…", "Stopping…"),
    ("正在停止管理…", "Stopping management…"),
    (
        "正在核验安装路径或进程，请稍后再试。",
        "Verifying installation path or process. Try again later.",
    ),
    ("正在清理", "Cleaning up"),
    ("浏览...", "Browse..."),
    ("游戏不可见时降至", "While hidden, use"),
    (
        "游戏主程序路径（PetitPlanet.exe）：",
        "Game path (PetitPlanet.exe)",
    ),
    (
        "游戏已启动，是否接管？ PID ",
        "Attach to the running game? PID ",
    ),
    (
        "游戏已经在运行中，可以实时修改目标帧率。",
        "The game is running. You can adjust the FPS target now.",
    ),
    (
        "游戏进程已创建，工具未接管。若游戏仍在运行，可选择‘接管已运行游戏’。",
        "Game process created but not attached. If the game is running, select Attach.",
    ),
    (
        "游戏退出并完成恢复后关闭解锁器",
        "Close after game exit and restoration",
    ),
    ("点关闭按钮时隐藏到托盘", "Hide in tray on close"),
    ("特征码已就绪", "signature ready"),
    ("状态：", "Status: "),
    ("状态：就绪", "Status: Ready"),
    ("状态：未启动", "Status: Idle"),
    (
        "独占全屏请求 · 仅启动时",
        "Request exclusive full screen at launch",
    ),
    ("监控中", "Monitoring"),
    (
        "监控已停止，可结束本次管理",
        "Monitoring stopped. End this session.",
    ),
    (
        "目标帧率设置（游戏运行中也可实时调整）",
        "Target FPS (adjustable during play)",
    ),
    ("目标显示器", "Display"),
    ("窗口 · 自动居中", "Windowed · centered"),
    (
        "窗口会限制在目标工作区内。仅勾选系统显示模式时切换桌面分辨率和刷新率。",
        "Window size is limited to the work area. Desktop resolution and refresh rate only change if enabled.",
    ),
    ("窗口模式", "Window mode"),
    ("窗口调整失败：", "Window adjustment failed. "),
    ("等待启动器启动游戏…", "Waiting for the launcher…"),
    (
        "等待游戏模块超时或权限不足，请手动接管。",
        "Game module timed out or access was denied. Attach manually.",
    ),
    ("精确输入", "Exact FPS"),
    (
        "系统托盘图标注册失败，最小化时将保留在任务栏。",
        "System tray registration failed; window stays on the taskbar when minimized.",
    ),
    ("结束本次管理", "End session"),
    ("自动接管", "Auto attach"),
    (
        "自动检查正在进行，请稍后操作。",
        "An automatic check is in progress. Try again shortly.",
    ),
    (
        "记录未解决前，显示、窗口或优先级调整可能无法应用。帧率监控状态请查看当前会话。",
        "Display, window and priority changes may be blocked until recovery. Check the session for FPS monitoring status.",
    ),
    (
        "设置将在下次启动或接管时应用。",
        "Settings apply on next launch or attach.",
    ),
    ("设置超出允许范围。", "Settings out of range."),
    ("语言", "Language"),
    (
        "说明：仅当您确认 PetitPlanet.exe 与 UnityPlayer.dll 均为可信原版文件时选择“是”继续（此确认仅对本次启动有效，不会写入配置文件，且不会跳过 PE、特征码、初始值及内存边界校验）。",
        "Choose Yes only if both PetitPlanet.exe and UnityPlayer.dll are trusted originals. This launch-only confirmation is never saved. PE, pattern, initial value and memory bounds checks still apply.",
    ),
    (
        "请填写整数。宽 640–32768，高 480–32768，Hz 2–2000，后台帧率 1–1000。",
        "Use integers. Width 640–32768, height 480–32768, Hz 2–2000, background FPS 1–1000.",
    ),
    (
        "请核对原显示器、显示模式及记录访问权限后重开工具。",
        "Check the original display, its mode and access to recovery data, then reopen the app.",
    ),
    (
        "请输入 1–1000 的整数，按 Esc 取消。",
        "Enter 1–1000. Esc cancels.",
    ),
    (
        "请输入有效整数或按 Esc 取消输入，再退出。",
        "Enter a valid integer or press Esc to cancel before exiting.",
    ),
    (
        "请输入范围内的整数，或取消更改。",
        "Enter an integer in range or cancel.",
    ),
    (
        "请选择窗口或独占模式，或允许临时切换系统显示模式。",
        "Choose windowed or exclusive mode, or allow temporary display changes.",
    ),
    ("跟随系统", "System default"),
    ("进程优先级", "Priority"),
    ("退出程序", "Exit"),
    (
        "选择《星布谷地》主程序 PetitPlanet.exe",
        "Choose PetitPlanet.exe",
    ),
    ("配置冲突", "Settings conflict"),
    (
        "配置创建已执行，但保存后无法核验活动文件，结果待核实。当前活动值：",
        "Config file creation ran, but post-write verification could not confirm the active file. Outcome pending. Active: ",
    ),
    (
        "配置已保存，但清理临时备份失败：",
        "Settings saved, but cleaning up the temp backup failed: ",
    ),
    (
        "配置替换已执行，但保存后无法核验活动文件，结果待核实。当前活动值：",
        "Config replacement ran, but the active file could not be verified afterward. Outcome pending. Active: ",
    ),
    (
        "配置替换已执行，但恢复后无法核验备份副本，结果待核实。当前活动值：",
        "Config replacement ran, but the restore backup copy could not be verified. Outcome pending. Active: ",
    ),
    (
        "配置替换已执行，但恢复后无法核验活动文件，结果待核实。当前活动值：",
        "Config replacement ran, but the active file could not be verified after restore. Outcome pending. Active: ",
    ),
    (
        "配置替换已执行，但无法核验原备份，结果待核实。当前活动值：",
        "Config replacement ran, but the prior backup could not be verified. Outcome pending. Active: ",
    ),
    (
        "配置替换已执行，但无法核验当前活动文件，结果待核实。当前活动值：",
        "Config replacement ran, but the current active file could not be verified. Outcome pending. Active: ",
    ),
    ("配置未保存", "Settings not saved"),
    ("重新监控当前游戏", "Resume monitoring"),
    ("重新识别路径", "Detect path"),
    ("错误", "Error"),
    ("隔离测试 · 不操作游戏", "Offline test · no game access"),
    ("高于正常", "Above normal"),
    ("（主） ", " (primary) "),
    ("）。当前活动值：", "). Active: "),
    ("；原外部版本保存在 ", "; prior external copy: "),
    ("；本次编辑保存在 ", "; your edit copy: "),
    ("；本次编辑副本写入失败", "; failed to save your edit copy"),
    ("；第三次写入保存在 ", "; third write copy: "),
    ("；被替换的备份副本保存在 ", "; displaced backup copy: "),
];

const fn fnv1a_64(bytes: &[u8]) -> u64 {
    let mut h: u64 = 0xcbf2_9ce4_8422_2325;
    let mut i = 0usize;
    while i < bytes.len() {
        h ^= bytes[i] as u64;
        h = h.wrapping_mul(0x0000_0100_0000_01b3);
        i += 1;
    }
    h
}

const EN_BLOB_LEN: usize = {
    let mut total = 0usize;
    let mut i = 0usize;
    while i < EXACT_COUNT {
        total += EXACT_PAIRS[i].1.len();
        i += 1;
    }
    assert!(total <= u16::MAX as usize);
    total
};

struct ExactIndex {
    hashes: [u64; EXACT_COUNT],
    meta: [(u16, u16, u16); EXACT_COUNT],
    blob: [u8; EN_BLOB_LEN],
}

const EXACT_INDEX: ExactIndex = {
    let mut hashes = [0u64; EXACT_COUNT];
    let mut meta = [(0u16, 0u16, 0u16); EXACT_COUNT];
    let mut blob = [0u8; EN_BLOB_LEN];

    let mut off = 0usize;
    let mut i = 0usize;
    while i < EXACT_COUNT {
        let (zh, en) = EXACT_PAIRS[i];
        let k = zh.as_bytes();
        let v = en.as_bytes();
        hashes[i] = fnv1a_64(k);
        meta[i] = (k.len() as u16, off as u16, v.len() as u16);
        let mut j = 0usize;
        while j < v.len() {
            blob[off + j] = v[j];
            j += 1;
        }
        off += v.len();
        i += 1;
    }
    assert!(off == EN_BLOB_LEN);

    // Insertion sort by hash at compile time for O(log N) lookup and collision assertion.
    let mut a = 1usize;
    while a < EXACT_COUNT {
        let h = hashes[a];
        let m = meta[a];
        let mut b = a;
        while b > 0 && hashes[b - 1] > h {
            hashes[b] = hashes[b - 1];
            meta[b] = meta[b - 1];
            b -= 1;
        }
        hashes[b] = h;
        meta[b] = m;
        a += 1;
    }

    // Fail compilation immediately if any two keys ever share a 64-bit hash.
    let mut c = 1usize;
    while c < EXACT_COUNT {
        assert!(hashes[c - 1] < hashes[c]);
        c += 1;
    }

    ExactIndex { hashes, meta, blob }
};

fn exact_en(key: &str) -> Option<&'static str> {
    let bytes = key.as_bytes();
    let h = fnv1a_64(bytes);
    let idx = EXACT_INDEX.hashes.binary_search(&h).ok()?;
    let (k_len, v_off, v_len) = EXACT_INDEX.meta[idx];
    if bytes.len() != k_len as usize {
        return None;
    }
    let slice = &EXACT_INDEX.blob[v_off as usize..v_off as usize + v_len as usize];
    std::str::from_utf8(slice).ok()
}

pub fn t(lang: Lang, key: &str) -> String {
    if lang == Lang::ZhCn || key.is_empty() {
        return key.to_string();
    }
    if let Some(en) = exact_en(key) {
        return en.to_string();
    }
    if (key.contains('\n') || key.contains('\r')) && !key.starts_with("恢复未完成，已保留记录。")
    {
        return key
            .replace("\r\n", "\n")
            .replace('\r', "\n")
            .split('\n')
            .map(|line| t(lang, line))
            .collect::<Vec<_>>()
            .join("\n");
    }
    if let Some(rest) = key.strip_prefix("引擎信息：") {
        if let Some(ready_idx) = rest.find("）| 特征码已就绪 (RVA: 0x") {
            let prefix = &rest[..ready_idx];
            if prefix.starts_with("Unity ") {
                if let Some(ver) = prefix.strip_suffix("（已登记版本") {
                    return format!(
                        "Engine: {ver} (registered version) | signature ready (RVA: 0x{}",
                        &rest[ready_idx + "）| 特征码已就绪 (RVA: 0x".len()..]
                    );
                }
                if let Some(ver) = prefix.strip_suffix("（未登记版本") {
                    return format!(
                        "Engine: {ver} (unregistered version) | signature ready (RVA: 0x{}",
                        &rest[ready_idx + "）| 特征码已就绪 (RVA: 0x".len()..]
                    );
                }
            }
        }
        return format!("Engine: {}", exact_en(rest).unwrap_or(rest));
    }
    if let Some(head) = key.strip_suffix(" 已保留原配置备份。") {
        return format!("{} Original settings backed up.", t(lang, head));
    }
    if let Some(mid) = key
        .strip_prefix("帧率上限已核对为 ")
        .and_then(|s| s.strip_suffix(" FPS"))
    {
        return format!("FPS limit verified at {mid} FPS");
    }
    if let Some(mid) = key
        .strip_prefix("后台上限已核对为 ")
        .and_then(|s| s.strip_suffix(" FPS"))
    {
        return format!("Background FPS limit verified at {mid} FPS");
    }
    if let Some(pid) = key.strip_prefix("正在核验游戏 PID ") {
        return format!("Verifying game PID {pid}");
    }
    if let Some(pid) = key
        .strip_prefix("发现游戏 PID ")
        .and_then(|s| s.strip_suffix("，即将验证并接管。可取消自动接管。"))
    {
        return format!(
            "Found game PID {pid}; verifying and attaching soon. You can cancel auto attach."
        );
    }
    if let Some(pid) = key
        .strip_prefix("正在等待 PID ")
        .and_then(|s| s.strip_suffix(" 加载 UnityPlayer.dll…"))
    {
        return format!("Waiting for PID {pid} to load UnityPlayer.dll…");
    }

    // Conflict templates
    for prefix in [
        "替换时检测到外部更改，已恢复外部版本为活动配置，未覆盖。当前活动值：",
        "替换时检测到外部更改，恢复后活动文件再次发生变化。当前活动值：",
        "替换时检测到外部更改，且活动文件已被第三方再次修改，未回写覆盖。当前活动值：",
        "替换时检测到外部更改，恢复期间出现第三次并发写入，未再次回写。当前活动值：",
        "替换时检测到外部更改，但无法安全恢复外部版本（",
        "配置创建已执行，但保存后无法核验活动文件，结果待核实。当前活动值：",
        "配置替换已执行，但无法核验原备份，结果待核实。当前活动值：",
        "配置替换已执行，但保存后无法核验活动文件，结果待核实。当前活动值：",
        "配置替换已执行，但无法核验当前活动文件，结果待核实。当前活动值：",
        "配置替换已执行，但恢复后无法核验备份副本，结果待核实。当前活动值：",
        "配置替换已执行，但恢复后无法核验活动文件，结果待核实。当前活动值：",
    ] {
        if let Some(rest) = key.strip_prefix(prefix) {
            let mut out = format!("{}{rest}", exact_en(prefix).unwrap_or(prefix));
            for tok in [
                "）。当前活动值：",
                "；原外部版本保存在 ",
                "；第三次写入保存在 ",
                "；被替换的备份副本保存在 ",
                "；本次编辑保存在 ",
                "；本次编辑副本写入失败",
                "。已停止自动写入，请核对后重新打开。",
            ] {
                if let Some(rep) = exact_en(tok) {
                    out = out.replace(tok, rep);
                }
            }
            return out;
        }
    }

    // Dynamic prefix labels
    for lead in [
        "游戏已启动，是否接管？ PID ",
        "保存共享配置失败：",
        "保存配置失败：",
        "配置已保存，但清理临时备份失败：",
        "本次设置已另存到配置目录：",
        "已存在内容相同的可用副本：",
        "先前的冲突副本仍保留：",
        "窗口调整失败：",
        "显示设置未应用：",
        "显示与优先级：",
    ] {
        if let Some(rest) = key.strip_prefix(lead) {
            let en_lead = exact_en(lead).unwrap_or(lead);
            if matches!(
                lead,
                "本次设置已另存到配置目录："
                    | "已存在内容相同的可用副本："
                    | "先前的冲突副本仍保留："
                    | "游戏已启动，是否接管？ PID "
                    | "配置已保存，但清理临时备份失败："
            ) {
                return format!("{en_lead}{rest}");
            }
            if lead == "显示与优先级：" && rest.starts_with("恢复未完成，已保留记录。")
            {
                return format!("{en_lead}{}", translate_recovery(rest));
            }
            return format!("{en_lead}{}", exact_en(rest).unwrap_or(rest));
        }
    }

    if key.starts_with("恢复未完成，已保留记录。") {
        return translate_recovery(key);
    }

    key.to_string()
}

fn translate_recovery(key: &str) -> String {
    let prefix = "恢复未完成，已保留记录。";
    let rest = &key[prefix.len()..];
    let normalized = rest.replace("\r\n", "\n").replace('\r', "\n");
    let mut parts = normalized.split('\n');
    let first = parts.next().unwrap_or("");
    let head = format!(
        "{}{}",
        exact_en(prefix).unwrap_or(prefix),
        exact_en(first).unwrap_or(first)
    );
    if let Some(second) = parts.next() {
        format!("{head}\n{}", exact_en(second).unwrap_or(second))
    } else {
        head
    }
}

pub fn format_fps_group(lang: Lang, fps: i32) -> String {
    match lang {
        Lang::ZhCn => format!("目标帧率设置（当前：{fps} FPS，游戏运行中可实时调整）"),
        Lang::En => format!("Target: {fps} FPS (adjustable during play)"),
    }
}

pub fn format_pending_target(lang: Lang, target: i32, bg_limit: i32, confirmed: i32) -> String {
    match lang {
        Lang::ZhCn => {
            let mut s = format!("目标 {target} FPS");
            if bg_limit > 0 {
                s.push_str(&format!("，不可见时上限 {} FPS", target.min(bg_limit)));
            }
            if confirmed > 0 {
                s.push_str(&format!("，上次核验 {confirmed} FPS。"));
            } else {
                s.push_str("，等待核验。");
            }
            s
        }
        Lang::En => {
            let mut s = format!("Target: {target} FPS");
            if bg_limit > 0 {
                s.push_str(&format!(", hidden limit {} FPS", target.min(bg_limit)));
            }
            if confirmed > 0 {
                s.push_str(&format!(", last verified {confirmed} FPS."));
            } else {
                s.push_str(", awaiting verification.");
            }
            s
        }
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn exact_en_table_is_strictly_sorted_and_resolvable() {
        assert_eq!(EXACT_INDEX.hashes.len(), EXACT_COUNT);
        for w in EXACT_INDEX.hashes.windows(2) {
            assert!(w[0] < w[1]);
        }
        for &(zh, en) in &EXACT_PAIRS {
            assert_eq!(exact_en(zh), Some(en));
        }
        assert_eq!(exact_en("nonexistent-key"), None);
    }
    #[test]
    fn resolve_system_and_explicit_language() {
        assert_eq!(resolve("", "zh-CN"), Lang::ZhCn);
        assert_eq!(resolve("", "zh-TW"), Lang::ZhCn);
        assert_eq!(resolve("", "en-US"), Lang::En);
        assert_eq!(resolve("", "ja-JP"), Lang::En);
        assert_eq!(resolve("en", "zh-CN"), Lang::En);
        assert_eq!(resolve("zh-CN", "en-US"), Lang::ZhCn);
    }

    #[test]
    fn translates_templates_conflicts_and_engine_info() {
        assert_eq!(
            t(Lang::En, "帧率上限已核对为 240 FPS"),
            "FPS limit verified at 240 FPS"
        );
        assert_eq!(
            t(Lang::En, "后台上限已核对为 30 FPS"),
            "Background FPS limit verified at 30 FPS"
        );
        assert_eq!(
            t(Lang::En, "正在核验游戏 PID 4242"),
            "Verifying game PID 4242"
        );
        assert_eq!(
            t(
                Lang::En,
                "引擎信息：Unity 2022.3.42f1（已登记版本）| 特征码已就绪 (RVA: 0x1A2B3C)"
            ),
            "Engine: Unity 2022.3.42f1 (registered version) | signature ready (RVA: 0x1A2B3C)"
        );
        let rec = t(
            Lang::En,
            "恢复未完成，已保留记录。原显示器已断开，请重新连接原屏后重开工具。\n记录未解决前，显示、窗口或优先级调整可能无法应用。帧率监控状态请查看当前会话。",
        );
        assert!(rec.starts_with("Recovery incomplete. Record retained."));
        assert!(rec.contains("Reconnect the original display"));
    }
}
