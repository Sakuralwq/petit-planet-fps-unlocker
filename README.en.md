<p align="center">
  <img src="src/WinUI/Assets/Farm.png" width="112" alt="">
</p>

<h1 align="center">PetitPlanet FPS Unlocker</h1>

![Release](https://img.shields.io/github/v/release/Sakuralwq/petit-planet-fps-unlocker) ![Platform](https://img.shields.io/badge/Platform-Windows%2010%2F11-brightgreen) ![Language](https://img.shields.io/badge/Language-C%23-68217A) ![License](https://img.shields.io/badge/License-MIT-orange)

[简体中文](README.md) · English · [v1.1.1](https://github.com/Sakuralwq/petit-planet-fps-unlocker/releases/tag/v1.1.1)

[Standard x64 Setup](https://github.com/Sakuralwq/petit-planet-fps-unlocker/releases/download/v1.1.1/PetitPlanetFpsUnlocker-v1.1.1-Setup-x64.exe) · [Lite x64 EXE](https://github.com/Sakuralwq/petit-planet-fps-unlocker/releases/download/v1.1.1/PetitPlanetFpsUnlocker-v1.1.1-Lite-x64.exe) · [Standard x64 ZIP](https://github.com/Sakuralwq/petit-planet-fps-unlocker/releases/download/v1.1.1/PetitPlanetFpsUnlocker-v1.1.1-x64.zip)

- **FPS control** · Set a 1–1000 FPS cap, adjust it live and attach to a running game manually or automatically.
- **Built-in FPS agent** · Enabled by default in both editions and configurable in settings. Loads a DLL into the game process to maintain the FPS target.
- **Background FPS** · Lower the cap when the game is minimized, hidden or fully covered. Restore it when the game becomes visible again.
- **Display and window** · Choose windowed or borderless mode, request exclusive fullscreen at launch, select a monitor, position and resize the window, and set a custom resolution.
- **HUD visibility** · Standard only. Use a hotkey to hide or restore the main game UI. Manually enabling this feature loads a DLL into the game process.
- **Multiple accounts** · Standard only. Launch 1–10 clients with different accounts and adjust the FPS cap or close each client separately. This loads a DLL into the game process. Attach and auto-attach are unavailable in this mode.

## How to use

1. Open the tool, click **Browse** and select `PetitPlanet.exe` in your game folder.
2. Choose a preset such as **120 FPS**, or enter a value directly.
3. Click **Launch & unlock**. If the game is already running, click **Attach**.

**Still at 60 FPS?** Check VSync under **Settings → Graphics** in the game. The tool sets an upper limit. Actual FPS also depends on your hardware and graphics settings. [More troubleshooting](docs/faq.en.md)

### Compatibility & Requirements

| Edition | Requirements |
|---|---|
| Lite | Windows x64 · Native Rust and Win32 executable, no .NET required |
| Standard (WinUI 3) | Windows 10 build 19041+ x64 · [.NET 10 Runtime x64](https://dotnet.microsoft.com/en-us/download/dotnet/10.0) · [Windows App Runtime x64](https://learn.microsoft.com/en-us/windows/apps/windows-app-sdk/downloads) (2.7.2 tested) |

## Learn more

[All guides](docs/README.en.md) · [Migration, settings and logs](docs/settings.en.md) · [How it works and file checks](docs/technical.en.md) · [Changelog](CHANGELOG.md) · [Report an issue](https://github.com/Sakuralwq/petit-planet-fps-unlocker/issues) · [MIT license](LICENSE)
