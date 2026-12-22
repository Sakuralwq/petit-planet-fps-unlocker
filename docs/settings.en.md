# Migration, FPS and logs

[Home](../README.en.md) · [All guides](README.en.md) · [简体中文](settings.md)

Open `%LOCALAPPDATA%\PetitPlanetFpsUnlocker` in File Explorer. To back up your settings, exit the tool via the tray and copy the entire folder.

| File | Purpose |
| --- | --- |
| `config.ini` | Shared game path and FPS target, separate language preferences |
| `hud.ini` | Standard only. Stores the experimental HUD shortcut (`HudHotkeyVk` and `HudHotkeyMods`). Visibility resets for each game process. |
| `diagnostics.log` | Local diagnostic log. Rotates to `diagnostics.log.1` above 256 KB. |
| `display-recovery.dat` | Recovery record for temporary desktop mode changes |

<a id="migrate"></a>

## Migrate from v1.0.2

1. Exit the old version. Copy its `config.ini` beside the new executable and keep the original.
2. Launch the new version. It imports valid settings if the shared file is missing.
3. If both copies conflict, keep the shared settings or exit and compare the files before merging. Invalid fields fall back to defaults. Preserve unknown keys and use an absolute game path.

<a id="fps"></a>

## Adjust FPS

The default v1.0.4 presets are 60, 90, 120, 240, 360 and 480 FPS. Standard lets you edit presets. While playing, switch via the tray or enter an integer from 1 to 1000. Press Enter or leave the field to confirm. Esc restores the last valid value. Each arrow changes the cap by 1 FPS. The displayed value is the cap.

<a id="save"></a>

## Automatic saving and conflicts

Standard saves background FPS, display and automation settings when you select an option or confirm a number. The tool checks for external changes before replacing the file. If saving fails, keep editing or save a draft in Lite. Standard lets you save a copy on exit. Compare the files before reopening the tool and merging edits.

<a id="display"></a>

## Restore display settings

If a recovery record remains, exit the original game normally, reconnect the original monitor and reopen the tool. Keep any deliberate desktop changes. Back up unreadable records before reporting them. Check display warnings and FPS monitoring status separately.

<a id="logs"></a>

## Share diagnostic logs

Local logs include versions, file checks, module boundaries and error codes. The tool masks common local paths and omits raw launch arguments. Standard can filter and export logs to a new file. Check for personal details before sharing relevant excerpts.

<a id="keys"></a>

## Common settings

| Key | Type | Default | Description |
| --- | --- | --- | --- |
| `GamePath` | string | Auto-detected or empty | Canonical local path to `PetitPlanet.exe` (supports Unicode & spaces) |
| `TargetFps` | int | `120` | Target frame rate (`1`–`1000`) |
| `MinimizeOnLaunch` | bool | `True` | Automatically hide to the system tray after launching the game |
| `MinimizeToTrayOnClose` | bool | `True` | Hide to tray when clicking the window close button (exit via tray menu) |
| `LaunchArgs` | string | `Empty` | Optional command-line arguments passed to the game (e.g., `-popupwindow`; CR/LF/NUL and unmatched quotes are rejected) |
| `AutoAttach` / `AutoClose` / `ReduceBackground` | bool | `False` | Discovery, automatic exit, background limit |
| `BackgroundFps` | int | 30 | Background cap, 1–1000 |
| `WindowMode` / `MonitorId` / `Priority` | mixed | Unchanged, primary, preserve priority | Display and priority |
| `CustomMode` / `ChangeDesktop` | bool | `False` | Custom size and temporary desktop mode |
| `Width` / `Height` / `Refresh` | int | 1920 / 1080 / 60 | Used for custom modes |
| `MainLanguage` / `LiteLanguage` | string | Empty | Language for Standard and Lite respectively. Empty follows the system. |
