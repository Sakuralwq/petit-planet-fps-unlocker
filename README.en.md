# PetitPlanet FPS Unlocker

<p align="center">
  <a href="README.md">简体中文</a> | <strong>English</strong>
</p>

A **free, open-source (MIT License)**, lightweight, zero-dependency Windows PC utility (current version: **`v1.0.1`**) that unlocks the frame rate cap in **Petit Planet (星布谷地)**, featuring real-time `30–360 FPS` adjustment and system tray support.

## Features

- **Free, Open Source & Zero Dependencies**: Single native x64 executable (with embedded `1.0.1` version metadata) powered by Windows 10/11 built-in .NET Framework 4.8 — no extra runtime required.
- **Real-Time FPS Control**: Adjust your target frame rate anywhere from `30` to `360 FPS` using the slider, numeric input, or one-click presets (`60 / 90 / 120 / 144 / 165 / 240`), even while the game is running.
- **Controlled Elevation & Authenticode-First Dual Gate (Authenticode Before PE Parsing; FileVersionInfo Auxiliary Only)**: Retains UAC Administrator elevation to match `PetitPlanet.exe`, while independently running Windows Authenticode verification on canonical local `PetitPlanet.exe` and sibling `UnityPlayer.dll` **before** parsing PE32+ x64 headers, reading `FileVersionInfo`, or scanning patterns (neither binary vouches for the other). Auto-allow is based on verified publisher identity: in the inspected CN official PC package both binaries are signed by `miHoYo Co.,Ltd.`, and `UnityPlayer.dll` also allows legitimate Unity publisher signatures (`Unity Technologies ApS` / `Unity Technologies`). Revocation checks use the local cache (`WTD_CACHE_ONLY_URL_RETRIEVAL = 0x00001000`) without making online chain-revocation network calls on the launch path; note that when no usable revocation record exists in the local cache, Windows `WinVerifyTrust` may still return success directly without producing `RevocationUnknown` (local cache checking is not equivalent to live online revocation verification). Tampering, bad digests, confirmed revocations, expired certificates, untrusted chains, and verification errors are hard-rejected and cannot be bypassed by user confirmation; unsigned binaries, other valid publishers, and the separate `RevocationUnknown` state (meaning neither revoked nor revocation-verified) are never auto-trusted and only permit explicit **single-launch in-memory confirmation** (never bypassing subsequent PE/RVA/memory bounds checks), alongside duplicate-instance and process-enumeration-failure protection.
- **Portable-First Config & Safe Redacted Backup Fallback**: Saves to `<ExeDir>\config.ini` via same-volume `File.Replace` with 400 ms debounced writes (using a non-atomic backup-then-copy fallback on cross-volume/unsupported filesystems that preserves `.bak` and reports its redacted path if restore fails; all user-facing config error notices redact `%USERPROFILE%`, `Users` segments, and local drive directories); if `<ExeDir>` is read-only, falls back cleanly (with non-overwriting one-way migration) to `%LOCALAPPDATA%\PetitPlanetFpsUnlocker\config.ini`.
- **System Tray Support**: Automatically minimizes to the system tray on launch or window close, with a right-click menu for quick FPS switching or exiting.
- **Strict Pattern Validation & Runtime Bounds**: Preview inspection runs asynchronously with bounded caching (launch performs synchronous pre-launch re-verification before `CreateProcessW`), requiring valid PE32+ x64 layout, a **unique** pattern match, `.data` raw-file bounds, and `-1` initial value; runtime checks cross-validate module `SizeOfImage` against on-disk PE headers, strictly distinguish `WAIT_OBJECT_0` / `WAIT_TIMEOUT` / `WAIT_FAILED`, and require `GetProcessTimes` identity verification before any memory write.
- **Local Diagnostic Log**: Records diagnostics to `%LOCALAPPDATA%\PetitPlanetFpsUnlocker\diagnostics.log` (256 KB `.1` rotation, redacting `%USERPROFILE%`, `Users` segments, and local drive directory paths; omits raw `LaunchArgs` and performs zero network activity).

## Requirements & Compatibility Scope

- **Platform**: Windows 10 / Windows 11 (64-bit) with built-in `.NET Framework 4.8`.
- **Privileges**: Controlled `requireAdministrator` manifest (`PetitPlanet.exe` itself requires elevation, so matching elevation is needed to launch it and read/write its target frame rate, guarded by strict target executable verification).
- **Tested Scope**: The current dynamic pattern has been verified offline against **Unity `2022.3.43f1`** `UnityPlayer.dll`. If a future game update changes the engine binary, the tool refuses to write and reports a mismatch — compatibility with untested future game versions is **not guaranteed**.

## Interface Preview

<!-- Replace with a real screenshot when available: ![Screenshot](docs/screenshot.png) -->

```text
+------------------------------------------------------------------+
|  星布谷地 帧率解锁工具                                       [_][X] |
+------------------------------------------------------------------+
|  Game Executable Path (PetitPlanet.exe):                         |
|  [ <Your Game Folder>\PetitPlanet.exe                ] [Browse...] |
|                                                                  |
|  +-- Target FPS (Current: 120 FPS, adjustable while running) ---+ |
|  |  |========O========================|    [ 120 v ]             | |
|  |  [60 FPS] [90 FPS] [120 FPS] [144 FPS] [165 FPS] [240 FPS]    | |
|  +---------------------------------------------------------------+ |
|  Optional Launch Args: [                                        ]  |
|  [v] Minimize to tray on launch      [v] Hide to tray on close     |
|                                                                  |
|  [               Launch Petit Planet & Unlock FPS                ] |
|                                                                  |
|  Tip: Disable VSync in-game and launch the game via this tool.     |
|  Status: Ready                                                     |
|  Engine: Unity 2022.3.43f1 (0) | Pattern Ready (RVA: 0x...)        |
+------------------------------------------------------------------+
```

## Installation

### Option 1: Download Prebuilt Binary & Verify SHA256 (Recommended)

1. Download the latest `PetitPlanetFpsUnlocker.exe` and `PetitPlanetFpsUnlocker.exe.sha256` from the [Releases](https://github.com/Sakuralwq/petit-planet-fps-unlocker/releases) page.
2. Verify the SHA256 checksum in PowerShell before running (confirm the 64-character lowercase hex hash matches `.sha256`):

```powershell
(Get-FileHash .\PetitPlanetFpsUnlocker.exe -Algorithm SHA256).Hash.ToLowerInvariant()
Get-Content .\PetitPlanetFpsUnlocker.exe.sha256
```

3. Place it in any local folder (or directly inside your game installation folder to auto-detect `PetitPlanet.exe`).

### Option 2: Build from Source & Run Tests

No Visual Studio or extra .NET SDK is required — Windows 10/11 includes the 64-bit C# compiler out of the box:

```powershell
git clone https://github.com/Sakuralwq/petit-planet-fps-unlocker.git
cd petit-planet-fps-unlocker
powershell -ExecutionPolicy Bypass -File .\scripts\build.ps1
powershell -ExecutionPolicy Bypass -File .\scripts\test.ps1
```

The compiled executable will be generated at `dist\PetitPlanetFpsUnlocker.exe`. The zero-dependency offline test suite (`scripts\test.ps1`) currently runs **56 offline automated tests** (4 real Windows API offline tests + 52 unit/mock tests; live game launch and runtime memory writes are not covered by offline tests).

## Usage

1. Double-click `PetitPlanetFpsUnlocker.exe` (accept the UAC Administrator prompt).
2. On first run, click **Browse (`浏览...`)** and select `PetitPlanet.exe` inside your local game directory (confirm the bottom status shows the Unity version and pattern ready; before launching, the tool independently completes Windows Authenticode verification on **both** `PetitPlanet.exe` and `UnityPlayer.dll` **before** parsing PE32+ headers or reading auxiliary `FileVersionInfo` — neither file vouches for the other; CN official binaries are signed by `miHoYo Co.,Ltd.` and `UnityPlayer.dll` also allows legitimate Unity publisher signatures; unsigned binaries, other valid publishers, or the independent `RevocationUnknown` state are never auto-trusted and prompt explicitly for single-launch confirmation, which never bypasses hard rejects or PE/pattern/memory bounds checks).
3. Choose your desired target FPS (`30–360 FPS`; for G-Sync / FreeSync monitors, `Refresh Rate - 3` is recommended).
4. **Do not launch the game from the official launcher first** (the tool refuses to launch a duplicate instance if `PetitPlanet.exe` is already running) — click the main launch button inside this tool instead.
5. In-game, open **Settings → Graphics** and **turn OFF VSync** so Unity honors the unlocked frame rate.

## Configuration & Diagnostics

Settings follow a **portable-first** strategy: they are saved to `<ExeDir>\config.ini` (UTF-8) when the application directory is writable, and automatically fall back to `%LOCALAPPDATA%\PetitPlanetFpsUnlocker\config.ini` (with safe one-time migration when missing) if `<ExeDir>` is read-only. If individual entries are corrupted, valid entries are preserved while invalid ones fall back safely to defaults:

| Key | Type | Default | Description |
| --- | --- | --- | --- |
| `GamePath` | string | Auto-detected or empty | Canonical local path to `PetitPlanet.exe` (supports Unicode & spaces) |
| `TargetFps` | int | `120` | Target frame rate (`30`–`360`) |
| `MinimizeOnLaunch` | bool | `True` | Automatically hide to the system tray after launching the game |
| `MinimizeToTrayOnClose` | bool | `True` | Hide to tray when clicking the window close button (exit via tray menu) |
| `LaunchArgs` | string | Empty | Optional command-line arguments passed to the game (e.g., `-popupwindow`; CR/LF/NUL and unmatched quotes are rejected) |

- **Local Diagnostic Log**: Stored at `%LOCALAPPDATA%\PetitPlanetFpsUnlocker\diagnostics.log` (rotated to `.1` at 256 KB). It records tool version, Unity version and verification status, PE parse results, RVA/module bounds, and error codes while redacting `%USERPROFILE%`, `Users` segments, and local drive directory paths, omitting `LaunchArgs`, and never making network requests.

## FAQ

### 1. Why is my FPS still capped at 60 or my monitor's refresh rate?
Please verify two things:
- **VSync is turned OFF** in the game's Graphics settings (Unity ignores `Application.targetFrameRate` whenever `vSyncCount > 0`).
- You **launched the game through this tool** rather than attaching to an already running instance.

### 2. How do I avoid screen tearing with VSync disabled?
- **G-Sync / FreeSync monitors**: Disable in-game VSync, enable G-Sync/FreeSync in your GPU control panel, and set Target FPS to `Refresh Rate - 3` (e.g., `141` for 144Hz).
- **Standard monitors**: Disable in-game VSync; if tearing is noticeable, enable **Fast Sync** (NVIDIA) or driver-level sync for `PetitPlanet.exe` in your GPU driver panel.

### 3. Why does it ask for Administrator privileges / trigger antivirus warnings?
Because `PetitPlanet.exe` itself requires Administrator privileges, the unlocker needs matching elevation to launch it and read/write Unity's `targetFrameRate` memory. Pre-launch checks restrict execution to a canonical local `PetitPlanet.exe` and independently verify Authenticode signatures on `PetitPlanet.exe` (expected `miHoYo Co.,Ltd.`) and sibling `UnityPlayer.dll` (expected `miHoYo Co.,Ltd.` or legitimate Unity publisher) before parsing PE structures or version metadata. Because cross-process `WriteProcessMemory` can still trigger heuristic antivirus alerts, the entire codebase is open source under `src/`, and every release includes a `.sha256` checksum so you can verify downloads or compile from source via `scripts/build.ps1`.

### 4. What if a game update reports a missing or ambiguous pattern?
That means the game updated its `UnityPlayer.dll` engine binary and the tool aborted to avoid writing to an unverified memory address. Please open an issue with the new Unity version shown in the status bar (optionally attaching sanitized lines from `%LOCALAPPDATA%\PetitPlanetFpsUnlocker\diagnostics.log`), or submit a PR following [CONTRIBUTING.md](CONTRIBUTING.md).

### 5. Why does the Launch button stay disabled after a monitoring error?
If a memory read/write error or module relocation occurs, the tool immediately stops all memory writes without forcefully closing your running game. To prevent accidentally spawning a second game instance, the Launch button stays locked until background polling confirms you have exited `PetitPlanet.exe`.

## Contributing

Bug reports, feature suggestions, and Pull Requests are very welcome! See [CONTRIBUTING.md](CONTRIBUTING.md) for development setup, testing, coding conventions, and PR guidelines.

## License & Disclaimer

- Free and open source under the [MIT License](LICENSE).
- This tool only modifies Unity's local `Application.targetFrameRate` integer in memory. It does not modify game files on disk and does not bypass or tamper with any security/anti-cheat systems.
- Using any third-party memory utility with online games carries inherent risk under game Terms of Service. Use at your own discretion.
