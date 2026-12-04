# PetitPlanet FPS Unlocker

<p align="center">
  <strong>English</strong> | <a href="README.zh-CN.md">简体中文</a>
</p>

A lightweight, zero-dependency Windows utility that unlocks the frame rate cap in **Petit Planet (星布谷地)** on PC, featuring real-time `30–360 FPS` adjustment and system tray support.

## Features

- **Zero Dependencies & Tiny Footprint**: Single native x64 executable (~28 KB) powered by Windows built-in .NET Framework 4.8 — no extra runtime required.
- **Real-Time FPS Control**: Adjust your target frame rate anywhere from `30` to `360 FPS` using the slider, numeric input, or one-click presets (`60 / 90 / 120 / 144 / 165 / 240`), even while the game is running.
- **One-Click Launch & Saved Config**: Remembers your game path, target FPS, optional launch arguments, and tray preferences in a local `config.ini`.
- **System Tray Support**: Automatically minimizes to the system tray on launch or window close, with a right-click menu for quick FPS switching.
- **Dynamic Pattern Scanning & Safety Guard**: Scans your local `UnityPlayer.dll` to dynamically locate Unity's `Application.targetFrameRate` RVA and verifies its `.data` initial value is `-1` before writing.

## Interface Preview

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
|  Engine: Unity 2022.3.43f1 (0) | Pattern Ready (RVA: 0x1E01E60)    |
+------------------------------------------------------------------+
```

## Installation

### Option 1: Download Prebuilt Binary (Recommended)

1. Download the latest `PetitPlanetFpsUnlocker.exe` from the [Releases](https://github.com/Sakuralwq/petit-planet-fps-unlocker/releases) page.
2. Place it in any folder (or directly inside your game installation folder to auto-detect `PetitPlanet.exe`).

### Option 2: Build from Source

No Visual Studio or extra .NET SDK is required — Windows 10/11 includes the 64-bit C# compiler out of the box:

```powershell
git clone https://github.com/Sakuralwq/petit-planet-fps-unlocker.git
cd petit-planet-fps-unlocker
powershell -ExecutionPolicy Bypass -File .\scripts\build.ps1
```

The compiled executable will be generated at `dist\PetitPlanetFpsUnlocker.exe`.

## Usage

1. Double-click `PetitPlanetFpsUnlocker.exe` (accept the UAC Administrator prompt).
2. On first run, click **Browse (`浏览...`)** and select `PetitPlanet.exe` inside your game directory (confirm the bottom status shows the Unity version and pattern ready).
3. Choose your desired target FPS (for G-Sync / FreeSync monitors, setting `Refresh Rate - 3` is recommended).
4. **Do not launch the game from the official launcher first** — click the main launch button inside this tool instead.
5. In-game, open **Settings → Graphics** and **turn OFF VSync** so Unity honors the unlocked frame rate.

## Configuration

Settings are automatically saved to `config.ini` (UTF-8) next to the executable:

| Key | Type | Default | Description |
| --- | --- | --- | --- |
| `GamePath` | string | Auto-detected or empty | Full path to `PetitPlanet.exe` |
| `TargetFps` | int | `120` | Target frame rate (`30`–`360`) |
| `MinimizeOnLaunch` | bool | `True` | Automatically hide to the system tray after launching the game |
| `MinimizeToTrayOnClose` | bool | `True` | Hide to tray when clicking the window close button (exit via tray menu) |
| `LaunchArgs` | string | Empty | Optional command-line arguments passed to the game (e.g., `-popupwindow`) |

## FAQ

### 1. Why is my FPS still capped at 60 or my monitor's refresh rate?
Please verify two things:
- **VSync is turned OFF** in the game's Graphics settings (Unity ignores `Application.targetFrameRate` whenever `vSyncCount > 0`).
- You **launched the game through this tool** rather than attaching to an already running instance.

### 2. How do I avoid screen tearing with VSync disabled?
- **G-Sync / FreeSync monitors**: Disable in-game VSync, enable G-Sync/FreeSync in your GPU control panel, and set Target FPS to `Refresh Rate - 3` (e.g., `141` for 144Hz).
- **Standard monitors**: Disable in-game VSync; if tearing is noticeable, enable **Fast Sync** (NVIDIA) or driver-level sync for `PetitPlanet.exe` in your GPU driver panel.

### 3. Why does it ask for Administrator privileges / trigger antivirus warnings?
Launching the game and reading/writing Unity's `targetFrameRate` memory across processes requires elevated privileges, which some antivirus tools may flag heuristically. The entire codebase is concise and open source under `src/` — you are welcome to inspect it and compile it yourself via `scripts/build.ps1`.

### 4. What if a game update breaks pattern matching?
If the game upgrades its Unity engine version and the tool reports a pattern mismatch, please open an issue with the new Unity version shown in the status bar, or submit a PR following [CONTRIBUTING.md](CONTRIBUTING.md).

## Contributing

Bug reports, feature suggestions, and Pull Requests are very welcome! See [CONTRIBUTING.md](CONTRIBUTING.md) for development setup, coding conventions, and PR guidelines.

## License & Disclaimer

- Released under the [MIT License](LICENSE).
- This tool only modifies Unity's local `Application.targetFrameRate` integer in memory. It does not modify game files on disk and does not bypass or tamper with any security/anti-cheat systems.
- Using any third-party memory utility with online games carries inherent risk under game Terms of Service. Use at your own discretion.
