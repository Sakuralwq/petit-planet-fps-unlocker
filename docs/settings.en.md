# Migration, FPS and logs

[Home](../README.en.md) · [All guides](README.en.md) · [简体中文](settings.md)

Open `%LOCALAPPDATA%\PetitPlanetFpsUnlocker` in File Explorer. To back up your settings, exit the tool via the tray and copy the entire folder.

| File | Purpose |
| --- | --- |
| `config.ini` | Shared game path and FPS target, separate language preferences |
| `hud.ini` | Standard only. Stores the HUD shortcut (`HudHotkeyVk` and `HudHotkeyMods`). Visibility resets for each game process. |
| `diagnostics.log` | Local diagnostic log. Rotates to `diagnostics.log.1` above 256 KB. |
| `display-recovery.dat` | Recovery record for temporary desktop mode changes |

<a id="migrate"></a>

## Migrate from v1.0.2

1. Exit the old version. Copy its `config.ini` beside the new executable and keep the original.
2. Launch the new version. It imports valid settings if the shared file is missing.
3. If both copies conflict, keep the shared settings or exit and compare the files before merging. Invalid fields fall back to defaults. Preserve unknown keys and use an absolute game path.

<a id="fps"></a>

## Adjust FPS

The six fixed v1.1.1 presets are 60, 90, 120, 240, 360 and 480 FPS. While playing, switch via the tray or enter an integer from 1 to 1000. Press Enter or leave the field to confirm. Esc restores the last valid value. Each arrow changes the cap by 1 FPS. The displayed value is the cap.

The built-in FPS agent is enabled by default in both editions. Turn it off in settings to use external process monitoring instead. A transient IPC disconnect recreates the agent session using the latest FPS target; stopping management restores the original value.

Standard starts with multi-account launching off and one client selected (range 1–10). Use different accounts. You can adjust or close clients individually. Attach and auto-attach are unavailable in this mode.

Show or hide the main HUD with the game in the foreground. The shortcut only controls the primary client and never transfers to a secondary client. Restore the HUD before quitting if you want it visible.

Cancellation or a partial failure only requests closure of verified, directly created clients in that batch. A request does not confirm exit. Check pending clients and close them manually if needed. Processes of uncertain ownership are left alone. Stopping single-client management or quitting the tool leaves the game running.

Multi-account mode preserves validated user arguments and skips automatic display, resolution, exclusive mode and monitor arguments. It does not change desktop, window or priority settings. Each numbered client follows the global target by default. You can save a separate 1–1000 FPS target on the Frame Rate page. Lowering the instance count keeps the hidden presets. Standard loads PetitPlanetMultiAgent.dll for multi-account launches and PetitPlanetHudAgent.dll on HUD connection. Check package integrity and permissions if loading fails. Background calls into the game can still cause HUD instability.

<a id="save"></a>

## Automatic saving and conflicts

Standard saves background FPS, display and automation settings when you select an option or confirm a number. The tool checks for external changes before replacing the file. If saving fails, keep editing or save a draft in Lite. Standard lets you save a copy on exit. Compare the files before reopening the tool and merging edits.

<a id="display"></a>

## Restore display settings

If a recovery record remains, exit the original game normally, reconnect the original monitor and reopen the tool. Keep any deliberate desktop changes. Back up unreadable records before reporting them. Check display warnings and FPS monitoring status separately.

<a id="logs"></a>

## Share diagnostic logs

Local logs include versions, file checks, module boundaries and error codes. The tool masks common local paths and omits raw launch arguments. Standard can filter and export logs to a new file. Check for personal details before sharing relevant excerpts.

Agent logs in %ProgramData%\PetitPlanetMultiAgent\logs are limited to 64 KiB per file. Startup cleanup targets 32 files and only removes matching files at least one hour old. Recent files, concurrent launches and deletion failures can temporarily exceed the target.

FPS agent status is recorded as `Agent/Apply`, `Agent/Heartbeat` and `Agent/StopRestore`; diagnostics distinguish `Active`, `Retry`, `Fallback` and `Restored`.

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
| `FpsAgent` | bool | `True` | Built-in FPS agent in both editions; off uses external process monitoring |
| `BackgroundFps` | int | 30 | Background cap, 1–1000 |
| `WindowMode` / `MonitorId` / `Priority` | mixed | Unchanged, primary, preserve priority | Display and priority |
| `CustomMode` / `ChangeDesktop` | bool | `False` | Custom size and temporary desktop mode |
| `Width` / `Height` / `Refresh` | int | 1920 / 1080 / 60 | Used for custom modes |
| `MainLanguage` / `LiteLanguage` | string | Empty | Language for Standard and Lite respectively. Empty follows the system. |
| `UnlockMultiInstance` | bool | `False` | Standard only. Enables multi-account launching. Invalid values default to off. Lite preserves this setting without applying it |
| `MultiInstanceCount` | int | `1` | Number of clients to launch when multi-instance is on, `1`–`10`. Standard falls back to `1` for invalid values. Lite also only preserves the raw value without interpreting or executing it |
