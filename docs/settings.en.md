# Migration, settings and logs

[« Home](../README.en.md) · [简体中文](settings.md)

Both editions share %LOCALAPPDATA%\PetitPlanetFpsUnlocker\config.ini. A valid v1.0.2 config.ini next to the executable is copied once if the destination is missing. If you move the app, bring the old file to the new folder before first launch. Keep the original to roll back. On an import conflict, keep the shared settings with the portable original intact, or exit and review both copies. Invalid fields fall back to defaults. Keep unknown key=value entries. Relative game paths are rejected.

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

- **Local Diagnostic Log**: Stored at `%LOCALAPPDATA%\PetitPlanetFpsUnlocker\diagnostics.log` (rotated to `.1` at 256 KB). It records tool version, Unity version and verification status, PE parse results, RVA/module bounds, and error codes while redacting `%USERPROFILE%`, `Users` segments, and local drive directory paths, omitting `LaunchArgs`, and never making network requests.

- Both editions stage changes beside the shared file and recheck its revision before replacement. If the file changed or replacement fails, Lite lets you keep editing or export a draft in the settings dialog. In the WinUI 3 interface, you can save a draft on exit.
- **System Tray Support**: Automatically minimizes to the system tray on launch or window close, with a right-click menu for quick FPS switching or exiting.

## 1.0.4

MainLanguage and LiteLanguage are independent. Empty follows the system. The game path and integer FPS target remain shared. Background FPS options under Frame rate, and options under Display and Automation in the main app save on selection or numeric confirmation. When settings change externally, reopen the tool and reconcile edits before retrying. A display warning can coexist with an active FPS session.

Back up %LOCALAPPDATA%\PetitPlanetFpsUnlocker before troubleshooting. If display-recovery.dat is pending, exit the previous game normally, reconnect the original monitor and reopen the tool. Preserve any deliberate desktop changes. Keep an unreadable record for diagnostics. Export redacted logs to a new filename and review the result before sharing.

The main edition's experimental Game HUD stores only hotkey preferences in a separate `%LOCALAPPDATA%\PetitPlanetFpsUnlocker\hud.ini` (`HudHotkeyVk` / `HudHotkeyMods`; hidden intent is never persisted). Lite never reads or writes this file.
