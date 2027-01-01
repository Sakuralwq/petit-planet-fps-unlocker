# Troubleshooting

[Home](../README.en.md) · [All guides](README.en.md) · [简体中文](faq.md)

[FPS and tearing](#fps) · [Permissions and startup](#launch) · [Monitoring errors](#monitor) · [Known limitations](#limits)

<a id="fps"></a>

## FPS and tearing

### Stuck at 60 FPS or the monitor refresh rate?

1. Disable VSync in the game's graphics settings.
2. Check the process and target FPS in the status bar. If you used the official launcher, attach to the running game or enable automatic attachment. Attach and auto-attach are unavailable in multi-account mode.
3. Check the [FPS cap](settings.en.md#fps) and background settings. Hardware and graphics quality also affect actual FPS.

### Tearing after disabling VSync?

If supported, enable G-Sync or FreeSync in your GPU control panel. Try a cap three frames below the refresh rate, such as 141 FPS for 144 Hz. For other monitors, try a driver sync option specific to `PetitPlanet.exe`.

<a id="launch"></a>

## Permissions and startup

### No window appears?

Check the tray first. Launching again requests the existing window. If the tray icon is unavailable, Standard retries registration and keeps a window or taskbar entry accessible. On first launch, check the [runtimes](setup.en.md#requirements) and extract the full ZIP if applicable.

### What do errors 5 and 740 mean?

Error 5 means access denied. Error 740 requires elevation. Stop and check [file provenance and checksums](setup.en.md#verify) and permissions. Start normally and only run as administrator if you trust the file and need elevation. System protection can also block access. With the built-in FPS agent enabled, it maintains the cap inside the game process. With it disabled, runtime access denial stops external FPS writes.

<a id="monitor"></a>

## Monitoring errors

### Missing or ambiguous pattern after a game update?

The tool stopped because it could not verify the target address. Include the Unity version from the status bar and [redacted log excerpts](settings.en.md#logs) in an [issue](https://github.com/Sakuralwq/petit-planet-fps-unlocker/issues).

### How do I resume monitoring?

Retry the original session only when Retry monitoring is available; the tool rechecks process identity. With the FPS agent disabled, runtime access denial (error 5) immediately stops external FPS writes and the original session is not retried. End management and check file provenance and actual permissions. If the game restarted, attach to the new instance.

After monitoring stops, the current cap is unknown. If the last verified background cap was low, it may remain low after returning to the foreground; check the in-game FPS setting. The verified cap and actual rendered FPS are separate measurements. Record launch, monitoring stop, scene changes, minimization and FPS changes separately, and include redacted logs.

<a id="limits"></a>

## Known limitations and pending checks

- The interruption after about 85 seconds reported in [Issue #1](https://github.com/Sakuralwq/petit-planet-fps-unlocker/issues/1) / [Issue #2](https://github.com/Sakuralwq/petit-planet-fps-unlocker/issues/2) has been specifically addressed in 1.1.1; confirmation by retesting in affected environments is pending. Multi-monitor setups, exclusive fullscreen and monitoring across scenes remain pending checks.
- Long-term resource usage, permission combinations and official multi-instance support (error 0100) remain unverified.
