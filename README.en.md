# PetitPlanet FPS Unlocker

<p align="center">
  <a href="README.md">简体中文</a> | <strong>English</strong>
</p>

A **free, open-source (MIT License)**, lightweight, zero-dependency Windows PC utility (current version: **`v1.0.2`**) that unlocks the frame rate cap in **Petit Planet (星布谷地)**, featuring real-time `1–1000 FPS` adjustment and system tray support.

## Features

- **Free, Open Source & Zero Dependencies**: Single x64 executable (with embedded `1.0.2` version metadata) powered by Windows 10/11 built-in .NET Framework 4.8 — no extra runtime required.
- **Real-Time FPS Control**: Adjust your target frame rate anywhere from `1` to `1000 FPS` using the slider, numeric input, or one-click presets (`30 / 60 / 90 / 120 / 144 / 165 / 240 / 360 / 480 / 600 / 1000`), even while the game is running.
- **Controlled Elevation & Authenticode-First Dual Gate (Authenticode Before PE Parsing; FileVersionInfo Auxiliary Only)**: Retains UAC Administrator elevation to match `PetitPlanet.exe`, while independently running Windows Authenticode verification on canonical local `PetitPlanet.exe` and sibling `UnityPlayer.dll` **before** parsing PE32+ x64 headers, reading `FileVersionInfo`, or scanning patterns (neither binary vouches for the other). Auto-allow is based on verified publisher identity: in the inspected CN official PC package both binaries are signed by `miHoYo Co.,Ltd.`, and `UnityPlayer.dll` also allows legitimate Unity publisher signatures (`Unity Technologies ApS` / `Unity Technologies`). Revocation checks use the local cache (`WTD_CACHE_ONLY_URL_RETRIEVAL = 0x00001000`) without making online chain-revocation network calls on the launch path; note that when no usable revocation record exists in the local cache, Windows `WinVerifyTrust` may still return success directly without producing `RevocationUnknown` (local cache checking is not equivalent to live online revocation verification). Tampering, bad digests, confirmed revocations, expired certificates, untrusted chains, and verification errors are hard-rejected and cannot be bypassed by user confirmation; unsigned binaries, other valid publishers, and the separate `RevocationUnknown` state (meaning neither revoked nor revocation-verified) are never auto-trusted and only permit explicit **single-launch in-memory confirmation** (never bypassing subsequent PE/RVA/memory bounds checks), alongside duplicate-instance and process-enumeration-failure protection.
- **Portable-First Config & Safe Redacted Backup Fallback**: Saves to `<ExeDir>\config.ini` via same-volume `File.Replace` with 400 ms debounced writes (using a non-atomic backup-then-copy fallback on cross-volume/unsupported filesystems that preserves `.bak` and reports its redacted path if restore fails; all user-facing config error notices redact `%USERPROFILE%`, `Users` segments, and local drive directories); if `<ExeDir>` is read-only, falls back cleanly (with non-overwriting one-way migration) to `%LOCALAPPDATA%\PetitPlanetFpsUnlocker\config.ini`.
- **System Tray Support**: Automatically minimizes to the system tray on launch or window close, with a right-click menu for quick FPS switching or exiting.
- **Strict Pattern Validation & Runtime Bounds**: The development build scans previews asynchronously and rescans the verified DLL handle before `CreateProcessW`, requiring valid PE32+ x64 layout, a **unique** pattern match, `.data` raw-file bounds, and `-1` initial value; runtime checks cross-validate module `SizeOfImage` against on-disk PE headers, strictly distinguish `WAIT_OBJECT_0` / `WAIT_TIMEOUT` / `WAIT_FAILED`, and require `GetProcessTimes` identity verification before any memory write.
- **Local Diagnostic Log**: Records diagnostics to `%LOCALAPPDATA%\PetitPlanetFpsUnlocker\diagnostics.log` (256 KB `.1` rotation, redacting `%USERPROFILE%`, `Users` segments, and local drive directory paths; omits raw `LaunchArgs` and performs zero network activity).

## Requirements & Compatibility Scope

- **Platform**: Windows 10 / Windows 11 (64-bit) with built-in `.NET Framework 4.8`.
- **Privileges**: Controlled `requireAdministrator` manifest (`PetitPlanet.exe` itself requires elevation, so matching elevation is needed to launch it and read/write its target frame rate, guarded by strict target executable verification).
- **Tested Scope**: The current dynamic pattern has been verified offline against **Unity `2022.3.43f1`** `UnityPlayer.dll`. If a future game update changes the engine binary, the tool refuses to write and reports a mismatch — compatibility with untested future game versions is **not guaranteed**.

## Development build controls

- Rescan checks launcher records, App Paths and uninstall entries. It validates both files and the unique pattern before saving a discovered installation. Browse remains available.
- Attach adopts a running game. Optional automatic discovery polls once per second in the current Windows session. Multiple candidates block selection. A live launcher parent must pass path, time and signer checks. When it is gone, automatic adoption still requires the registered installation and trusted files. Stop management leaves the game running. Automatic discovery waits for a new process. You can manually reattach to the current one.
- Display and automation settings select a monitor, supported width, height and refresh rate, a centered window, a borderless window or a full-monitor borderless window. Desktop mode changes require explicit opt-in. Exclusive mode sends a Unity launch request only. Select a different mode for attachment. Actual DXGI exclusivity requires in-game verification.
- Priority 0 preserves the original priority. Only an explicit below-normal or above-normal selection requests optional access. Failure leaves monitoring active. A local recovery journal precedes changes. Session cleanup restores managed state. After a crash, recovery checks the old process has ended and the current display still matches the applied mode. Failures preserve the journal.
- Visibility limiting is off by default. When minimized, hidden, off-screen or fully covered, the cap is the lower of the live target and the background limit (default 30 FPS). Partial visibility retains the normal target, even without focus. Revealing the game restores the latest target. Uncertain transparency, rounded edges or compositor effects favor the normal target. Display and automation options take effect on the next launch or attachment. The target FPS remains live. Optional automatic exit follows confirmed game exit and cleanup.

### Verification scope

Launch holds the files before process creation. Attachment starts protection at adoption and cannot reconstruct earlier changes. Both paths check PID and creation time, same-volume native paths and aliases, MEM_IMAGE, headers, sections, image size and comparable executable bytes. The comparison accounts for x64 relocations and excludes the loader-populated IAT and dynamic fothk forwarders. Monitoring rechecks the module and target instruction, then reads back writes. File IDs identify on-disk files and aliases. Remote checks cannot directly establish kernel FILE_OBJECT equality or exclude changes between checks.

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

The build produces `dist\PetitPlanetFpsUnlocker.exe`. A controlled child exercises scanning, writing and readback. A user verified rapid reduction and recovery in game, with no reduction while partly visible. Sustained operation across scene changes in [Issue #1](https://github.com/Sakuralwq/petit-planet-fps-unlocker/issues/1) remains unconfirmed.

## Usage

1. Double-click `PetitPlanetFpsUnlocker.exe` (accept the UAC Administrator prompt).
2. On first run, click **Browse (`浏览...`)** and select `PetitPlanet.exe` inside your local game directory (confirm the bottom status shows the Unity version and pattern ready; before launching, the tool independently completes Windows Authenticode verification on **both** `PetitPlanet.exe` and `UnityPlayer.dll` **before** parsing PE32+ headers or reading auxiliary `FileVersionInfo` — neither file vouches for the other; CN official binaries are signed by `miHoYo Co.,Ltd.` and `UnityPlayer.dll` also allows legitimate Unity publisher signatures; unsigned binaries, other valid publishers, or the independent `RevocationUnknown` state are never auto-trusted and prompt explicitly for single-launch confirmation, which never bypasses hard rejects or PE/pattern/memory bounds checks).
3. Choose your desired target FPS (`1–1000 FPS`; for G-Sync / FreeSync monitors, `Refresh Rate - 3` is recommended).
4. Launch from the main button or choose Attach for an existing game.
5. In-game, open **Settings → Graphics** and **turn OFF VSync** so Unity honors the unlocked frame rate.

## Configuration & Diagnostics

Settings follow a **portable-first** strategy: they are saved to `<ExeDir>\config.ini` (UTF-8) when the application directory is writable, and automatically fall back to `%LOCALAPPDATA%\PetitPlanetFpsUnlocker\config.ini` (with safe one-time migration when missing) if `<ExeDir>` is read-only. If individual entries are corrupted, valid entries are preserved while invalid ones fall back safely to defaults:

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

## FAQ

### 1. Why is my FPS still capped at 60 or my monitor's refresh rate?
Please verify two things:
- **VSync is turned OFF** in the game's Graphics settings (Unity ignores `Application.targetFrameRate` whenever `vSyncCount > 0`).
- The tool is monitoring the correct process. For a game started by the launcher, choose Attach or enable automatic discovery and check the status and target FPS.

### 2. How do I avoid screen tearing with VSync disabled?
- **G-Sync / FreeSync monitors**: Disable in-game VSync, enable G-Sync/FreeSync in your GPU control panel, and set Target FPS to `Refresh Rate - 3` (e.g., `141` for 144Hz).
- **Standard monitors**: Disable in-game VSync; if tearing is noticeable, enable **Fast Sync** (NVIDIA) or driver-level sync for `PetitPlanet.exe` in your GPU driver panel.

### 3. Why does it ask for Administrator privileges / trigger antivirus warnings?
Because `PetitPlanet.exe` itself requires Administrator privileges, the unlocker needs matching elevation to launch it and read/write Unity's `targetFrameRate` memory. Pre-launch checks restrict execution to a canonical local `PetitPlanet.exe` and independently verify Authenticode signatures on `PetitPlanet.exe` (expected `miHoYo Co.,Ltd.`) and sibling `UnityPlayer.dll` (expected `miHoYo Co.,Ltd.` or legitimate Unity publisher) before parsing PE structures or version metadata. Because cross-process `WriteProcessMemory` can still trigger heuristic antivirus alerts, the entire codebase is open source under `src/`, and every release includes a `.sha256` checksum so you can verify downloads or compile from source via `scripts/build.ps1`.

### 4. What if a game update reports a missing or ambiguous pattern?
That means the game updated its `UnityPlayer.dll` engine binary and the tool aborted to avoid writing to an unverified memory address. Please open an issue with the new Unity version shown in the status bar (optionally attaching sanitized lines from `%LOCALAPPDATA%\PetitPlanetFpsUnlocker\diagnostics.log`), or submit a PR following [CONTRIBUTING.md](CONTRIBUTING.md).

### 5. How can I recover from a monitoring error?
Monitoring errors stop writes. Retry uses the original process handle and revalidates the files and images.

## Contributing

Bug reports, feature suggestions, and Pull Requests are very welcome! See [CONTRIBUTING.md](CONTRIBUTING.md) for development setup, testing, coding conventions, and PR guidelines.

## License & Disclaimer

- Free and open source under the [MIT License](LICENSE).
- This tool only modifies Unity's local `Application.targetFrameRate` integer in memory. It does not modify game files on disk and does not bypass or tamper with any security/anti-cheat systems.
- Using any third-party memory utility with online games carries inherent risk under game Terms of Service. Use at your own discretion.
