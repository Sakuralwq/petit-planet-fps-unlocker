# Migration, settings and logs

[« Home](../README.en.md) · [简体中文](settings.md)

<a id="migrate"></a>

Both editions share %LOCALAPPDATA%\PetitPlanetFpsUnlocker\config.ini. A valid v1.0.2 config.ini next to the executable is copied once if the destination is missing. If you move the app, bring the old file to the new folder before first launch. Keep the original to roll back. On an import conflict, keep the shared settings with the portable original intact, or exit and review both copies. Invalid fields fall back to defaults. Keep unknown key=value entries. Relative game paths are rejected.

<a id="keys"></a>

| Key | Type | Default | Description |
| --- | --- | --- | --- |
| `GamePath` | string | Auto-detected or empty | Canonical local path to `PetitPlanet.exe` (supports Unicode & spaces) |
| `TargetFps` | int | `120` | Target frame rate (`1`–`1000`) |
| `MinimizeOnLaunch` | bool | `True` | Automatically hide to the system tray after launching the game |
| `MinimizeToTrayOnClose` | bool | `True` | Hide to tray when clicking the window close button (exit via tray menu) |
| `LaunchArgs` | string | Empty | Optional command-line arguments passed to the game (e.g., `-popupwindow`; CR/LF/NUL and unmatched quotes are rejected) |
| AutoAttach / AutoClose / ReduceBackground | bool | False | Discovery, automatic exit, background limit |
| BackgroundFps | int | 30 | Background cap, 1–1000 |
| WindowMode / MonitorId / Priority | mixed | Unchanged, primary, preserve priority | Display and priority |
| CustomMode / ChangeDesktop | bool | False | Custom size and temporary desktop mode |
| Width / Height / Refresh | int | 1920 / 1080 / 60 | Used for custom modes |
| `UnlockMultiInstance` | bool | `False` | Standard only. Enables multi-account launching. Invalid values default to off. Lite preserves this setting without applying it |
| `MultiInstanceCount` | int | `1` | Number of clients to launch when multi-instance is on, `1`–`10`. Standard falls back to `1` for invalid values. Lite also only preserves the raw value without interpreting or executing it |
| `MainLanguage` / `LiteLanguage` | string | Empty | Language for Standard and Lite respectively. Empty follows the system. |

<a id="logs"></a>

- **Local Diagnostic Log**: Stored at `%LOCALAPPDATA%\PetitPlanetFpsUnlocker\diagnostics.log` (rotated to `.1` at 256 KB). It records tool version, Unity version and verification status, PE parse results, RVA/module bounds, and error codes while redacting `%USERPROFILE%`, `Users` segments, and local drive directory paths, omitting `LaunchArgs`, and never making network requests.

<a id="save"></a>

- Both editions stage changes beside the shared file and recheck its revision before replacement. If the file changed or replacement fails, Lite lets you keep editing or export a draft in the settings dialog. In the WinUI 3 interface, you can save a draft on exit.
- **System Tray Support**: Automatically minimizes to the system tray on launch or window close, with a right-click menu for quick FPS switching or exiting.

<a id="fps"></a>

## 1.1.0

The six fixed v1.1.0 presets are 60, 90, 120, 240, 360 and 480 FPS. While playing, switch via the tray or enter an integer from 1 to 1000. Press Enter or leave the field to confirm. Esc restores the last valid value. Each arrow changes the cap by 1 FPS. The displayed value is the cap.

MainLanguage and LiteLanguage are independent. Empty follows the system. The game path and integer FPS target remain shared. Background FPS options under Frame rate, and options under Display and Automation in the main app save on selection or numeric confirmation. When settings change externally, reopen the tool and reconcile edits before retrying. A display warning can coexist with an active FPS session.

<a id="display"></a>

Back up %LOCALAPPDATA%\PetitPlanetFpsUnlocker before troubleshooting. If display-recovery.dat is pending, exit the previous game normally, reconnect the original monitor and reopen the tool. Preserve any deliberate desktop changes. Keep an unreadable record for diagnostics. Export redacted logs to a new filename and review the result before sharing.

The main edition's Game HUD stores only hotkey preferences in a separate `%LOCALAPPDATA%\PetitPlanetFpsUnlocker\hud.ini` (`HudHotkeyVk` / `HudHotkeyMods`; hidden intent is never persisted). Lite never reads or writes this file.

Standard starts with multi-account launching off and one client selected (range 1–10). Use different accounts. Reusing an account may force a logout. You can adjust or close clients individually. Attach and auto-attach are unavailable in this mode. Both multi-account launching and HUD controls load third-party components and may put your account at risk.

Show or hide the main HUD with the game in the foreground. The shortcut only controls the primary client and never transfers to a secondary client. Restore the HUD before quitting if you want it visible.

Cancellation or a partial failure only requests closure of verified, directly created clients in that batch. A request does not confirm exit. Check pending clients and close them manually if needed. Processes of uncertain ownership are left alone. Stopping single-client management or quitting the tool leaves the game running.

Multi-account mode preserves validated user arguments and skips automatic display, resolution, exclusive mode and monitor arguments. It does not change desktop, window or priority settings. Each new client starts at TargetFps. Standard loads PetitPlanetMultiAgent.dll for multi-account launches and PetitPlanetHudAgent.dll on HUD connection. Check package integrity and permissions if loading fails. Background calls into the game can still cause HUD instability.

Agent logs in %ProgramData%\PetitPlanetMultiAgent\logs are limited to 64 KiB per file. Startup cleanup targets 32 files and only removes matching files at least one hour old. Recent files, concurrent launches and deletion failures can temporarily exceed the target.
