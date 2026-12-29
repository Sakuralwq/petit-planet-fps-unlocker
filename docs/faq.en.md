# Troubleshooting

[« Home](../README.en.md) · [简体中文](faq.md)

<a id="fps"></a>

### 1. Why is my FPS still capped at 60 or my monitor's refresh rate?
Please verify two things:
- **VSync is turned OFF** in the game's Graphics settings (Unity ignores `Application.targetFrameRate` whenever `vSyncCount > 0`).
- The tool is monitoring the correct process. Attach and automatic discovery are unavailable in multi-account mode. Otherwise, for a game started by the launcher, choose Attach or enable automatic discovery and check the status and target FPS.

### 2. How do I avoid screen tearing with VSync disabled?
- **G-Sync / FreeSync monitors**: Disable in-game VSync, enable G-Sync/FreeSync in your GPU control panel, and set Target FPS to `Refresh Rate - 3` (e.g., `141` for 144Hz).
- **Standard monitors**: Disable in-game VSync; if tearing is noticeable, enable **Fast Sync** (NVIDIA) or driver-level sync for `PetitPlanet.exe` in your GPU driver panel.

<a id="launch"></a>

### No window appears?

Check the tray first. Launching again requests the existing window. If the tray icon is unavailable, Standard retries registration and keeps a window or taskbar entry accessible. On first launch, check the [runtimes](setup.en.md#requirements) and extract the full ZIP if applicable.

### 3. Access denied or elevation required?

Check the checksum with `Get-FileHash -Algorithm SHA256 filename` in PowerShell. Start normally. Error 5 means access denied, which can involve permissions or system protection. Error 740 requires elevation. Stop and check provenance and permissions first. Only choose Run as administrator manually if you trust the files and need elevation. The app never elevates automatically. Elevation cannot resolve every denial.

<a id="monitor"></a>

### 4. What if a game update reports a missing or ambiguous pattern?
That means the game updated its `UnityPlayer.dll` engine binary and the tool aborted to avoid writing to an unverified memory address. Please open an issue with the new Unity version shown in the status bar (optionally attaching sanitized lines from `%LOCALAPPDATA%\PetitPlanetFpsUnlocker\diagnostics.log`), or submit a PR following [CONTRIBUTING.md](../CONTRIBUTING.md).

### 5. How can I recover from a monitoring error?
Monitoring errors stop writes. Retry uses the original process handle and revalidates the files and images.

<a id="limits"></a>

## Known limitations and pending checks

- Multi-monitor setups and exclusive fullscreen in v1.0.2 still need verification. [Issue #1](https://github.com/Sakuralwq/petit-planet-fps-unlocker/issues/1) tracks the interruption after about 85 seconds and monitoring across scenes.
- Long-term resource usage, permission combinations and official multi-instance support (error 0100) remain unverified.
