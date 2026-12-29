<p align="center">
  <img src="src/WinUI/Assets/Farm.png" width="112" alt="">
</p>

<h1 align="center">PetitPlanet FPS Unlocker</h1>

[简体中文](README.md) · English · [v1.1.0 release notes and checksums](https://github.com/Sakuralwq/petit-planet-fps-unlocker/releases/tag/v1.1.0)

Set a **1–1000 FPS** cap for Petit Planet on Windows. You can change it while playing.

**v1.1.0 · 2026-12-30** · Both editions use a Rust core. Standard adds support for multiple accounts with separate FPS caps and controls to close individual clients. Enabling multi-account launching or HUD controls loads a DLL into the game process. Lite omits both features.

## Choose a download

Choose the ZIP to use Standard without installing it.

- **[Setup · x64](https://github.com/Sakuralwq/petit-planet-fps-unlocker/releases/download/v1.1.0/PetitPlanetFpsUnlocker-v1.1.0-Setup-x64.exe)** Install Standard for the current user.
- **[Lite · single EXE](https://github.com/Sakuralwq/petit-planet-fps-unlocker/releases/download/v1.1.0/PetitPlanetFpsUnlocker-v1.1.0-Lite-x64.exe)** — For quick FPS changes. Open the downloaded file directly.
- **[Standard · ZIP](https://github.com/Sakuralwq/petit-planet-fps-unlocker/releases/download/v1.1.0/PetitPlanetFpsUnlocker-v1.1.0-x64.zip)** — For grouped settings and a built-in log viewer. Extract the entire archive and run `PetitPlanetFpsUnlocker.exe`.

All packages share settings and require Windows x64. Lite is now a native Win32 executable and no longer requires .NET. Standard requires Windows 10 build 19041+, .NET 10 Runtime x64 and Windows App Runtime. [Runtime downloads and setup](docs/setup.en.md)

[SHA256SUMS.txt](https://github.com/Sakuralwq/petit-planet-fps-unlocker/releases/download/v1.1.0/SHA256SUMS.txt) · [Verify your download](docs/setup.en.md)

## Get started

1. Browse to `PetitPlanet.exe` in your game folder.
2. Pick a preset such as **120 FPS**, or enter your own value.
3. Select **Launch & unlock** to launch, or **Attach** if the game is already running with both multi-account launching and exclusive fullscreen off.

**Still at 60 FPS?** Check VSync under the game's graphics settings. The cap is an upper limit. Actual FPS depends on hardware and graphics settings. [More troubleshooting](docs/faq.en.md)

Closing the window hides it in the system tray by default. Exit via the tray before switching editions.

## Learn more

[All guides](docs/README.en.md) · [Migration, settings and logs](docs/settings.en.md) · [How it works and file checks](docs/technical.en.md) · [Changelog](CHANGELOG.md) · [Report an issue](https://github.com/Sakuralwq/petit-planet-fps-unlocker/issues)

This tool changes a frame rate parameter in the running game without editing game files. Third-party tools may trigger enforcement in online games. Use at your own risk. [MIT license](LICENSE)
