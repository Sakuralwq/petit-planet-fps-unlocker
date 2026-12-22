<p align="center">
  <img src="src/WinUI/Assets/Farm.png" width="112" alt="">
</p>

<h1 align="center">PetitPlanet FPS Unlocker</h1>

[简体中文](README.md) · English · [v1.0.4 release notes and checksums](https://github.com/Sakuralwq/petit-planet-fps-unlocker/releases/tag/v1.0.4)

Set a **1–1000 FPS** cap for Petit Planet on Windows. You can change it while playing.

**v1.0.4 · 2026-12-22** · Standard adds editable presets, language selection and automatic saving. Enabling experimental HUD controls loads a DLL into the game process. Lite omits this feature.

## Choose a download

Installer recovery scenarios have not been fully tested on Windows. Choose the ZIP to use Standard without installing it.

- **[Setup · x64](https://github.com/Sakuralwq/petit-planet-fps-unlocker/releases/download/v1.0.4/PetitPlanetFpsUnlocker-v1.0.4-Setup-x64.exe)** Install Standard for the current user.
- **[Lite · single EXE](https://github.com/Sakuralwq/petit-planet-fps-unlocker/releases/download/v1.0.4/PetitPlanetFpsUnlocker-v1.0.4-Lite-x64.exe)** — For quick FPS changes. Open the downloaded file directly.
- **[Standard · ZIP](https://github.com/Sakuralwq/petit-planet-fps-unlocker/releases/download/v1.0.4/PetitPlanetFpsUnlocker-v1.0.4-x64.zip)** — For grouped settings and a built-in log viewer. Extract the entire archive and run `PetitPlanetFpsUnlocker.exe`.

All packages share settings and require Windows x64. Lite uses .NET Framework 4.8. Standard requires Windows 10 build 19041+, .NET 10 Runtime x64 and Windows App Runtime. [Runtime downloads and setup](docs/setup.en.md#requirements)

[SHA256SUMS.txt](https://github.com/Sakuralwq/petit-planet-fps-unlocker/releases/download/v1.0.4/SHA256SUMS.txt) · [Verify your download](docs/setup.en.md#verify)

## Get started

1. Browse to `PetitPlanet.exe` in your game folder.
2. Pick a preset such as **120 FPS**, or enter your own value.
3. Select 启动并解锁 to launch, or 接管已运行游戏 if the game is already running.

**Still at 60 FPS?** Check VSync under the game's graphics settings. The cap is an upper limit. Actual FPS depends on hardware and graphics settings. [More troubleshooting](docs/faq.en.md)

Closing the window hides it in the system tray by default. Exit via the tray before switching editions.

## Learn more

[All guides](docs/README.en.md) · [Migration, settings and logs](docs/settings.en.md) · [How it works and file checks](docs/technical.en.md) · [Changelog](CHANGELOG.md) · [Report an issue](https://github.com/Sakuralwq/petit-planet-fps-unlocker/issues)

This tool changes a frame rate parameter in the running game without editing game files. Third-party tools may trigger enforcement in online games. Use at your own risk. [MIT license](LICENSE)
