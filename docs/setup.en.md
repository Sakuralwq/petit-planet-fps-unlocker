# Setup, runtimes and permissions

## Compatibility and requirements

| Edition | Requirements |
|---|---|
| Lite (v1.0.3 and v1.0.4) | Windows x64 and [.NET Framework 4.8](https://dotnet.microsoft.com/en-us/download/dotnet-framework/net48) |
| Standard (v1.0.3) | Windows 10 build 19041+ x64, [.NET 10 Desktop Runtime x64](https://dotnet.microsoft.com/en-us/download/dotnet/10.0) and [Windows App Runtime x64](https://learn.microsoft.com/en-us/windows/apps/windows-app-sdk/downloads) |
| Standard Setup and ZIP (v1.0.4) | Windows 10 build 19041+ x64, [.NET 10 Runtime x64](https://dotnet.microsoft.com/en-us/download/dotnet/10.0) and [Windows App Runtime x64](https://learn.microsoft.com/en-us/windows/apps/windows-app-sdk/downloads) |

Windows App Runtime 2.7.2 was tested. The minimum patch version is unknown.

## 1.0.4

Installer recovery scenarios have not been fully tested on Windows.

Verify each file against SHA256SUMS.txt before running it. Exit any instance using its tray menu first.

- Run **PetitPlanetFpsUnlocker-v1.0.4-Setup-x64.exe** for a per-user installation (the setup wizard and formal UI display `PetitPlanetFpsUnlocker · 1.0.4`). Choose an empty local directory outside the game. The default is %LOCALAPPDATA%\Programs\PetitPlanetFpsUnlocker. Desktop shortcuts are optional. Upgrades reuse the existing directory; to move to another drive or folder, uninstall normally first via Windows Installed apps. Do not overwrite an extracted ZIP directory.
- Extract **PetitPlanetFpsUnlocker-v1.0.4-x64.zip** into its own directory. Run PetitPlanetFpsUnlocker.exe with all adjacent files intact.
- Run **PetitPlanetFpsUnlocker-v1.0.4-Lite-x64.exe** directly on x64 Windows with .NET Framework 4.8.

The main app targets Windows 10 build 19041 or newer on x64. Setup probes x64 .NET 10 Core Runtime (via hostfxr against the matching runtimeconfig) and Windows App Runtime 2.7.2 for the current user. When .NET is missing, Setup currently still downloads the pinned .NET 10 Desktop Runtime installer (which includes Core) after explicit user confirmation; download URLs and hashes are unchanged pending clean-VM validation. Do not count the `94.37 MiB` `Microsoft.WindowsDesktop.App` component removed from the test host as guaranteed disk savings on every machine. If detection fails or the machine is offline, use the [pinned installers](../installer/Dependencies.md) on a connected machine, verify hashes and signatures, install manually, then retry. Restart first if prompted.

### Normal uninstall and recovery after moving or deleting the install folder

- **Normal uninstall**: exit from the system tray, then remove `PetitPlanetFpsUnlocker` in Windows Settings → Apps → Installed apps. Shared runtimes, personal settings, logs, display recovery records, and user-created files remain. See [settings and recovery](settings.en.md).
- **Moved or deleted folder with leftover registration**: if the previous record remains but the original folder no longer exists or is genuinely empty, running Setup interactively offers **Reinstall / Cancel**. After confirming Reinstall, you may pick the original path, the default location, or a safe empty folder on another fixed drive without manually editing the registry. Silent installs never auto-confirm orphan states and fail explicitly with a logged reason code.
- **Incomplete folder, offline drive, access denied, or reparse point**: Setup protects existing files and keeps the registration intact without overwriting or deleting keys. Restore the folder, uninstall normally, reconnect the drive, or fix permissions; if moving to a separate folder, inspect and back up remaining files first.
- **If the tray icon cannot be created**: the main app keeps the window or taskbar entry accessible with bounded retries instead of hiding invisibly.

## Downloads and checksums

[« Home](../README.en.md) · [简体中文](setup.md)

Choose one edition from [GitHub Releases](https://github.com/Sakuralwq/petit-planet-fps-unlocker/releases/tag/v1.0.4) and download its matching `SHA256SUMS.txt`.

- **Standard**: For category navigation and a built-in log viewer, extract all of `PetitPlanetFpsUnlocker-v1.0.4-x64.zip` into a new folder and start `PetitPlanetFpsUnlocker.exe`. Keep Assets, DLLs and all other files together.
- **Lite** runs from `PetitPlanetFpsUnlocker-v1.0.4-Lite-x64.exe`. Both editions share settings. Exit the active instance before switching.

Standard requires Windows 10 build 19041+ x64, [.NET 10 Runtime x64 (also included in Desktop Runtime)](https://dotnet.microsoft.com/en-us/download/dotnet/10.0) and [Windows App Runtime x64](https://learn.microsoft.com/en-us/windows/apps/windows-app-sdk/downloads) (validated with 2.7.2, minimum patch unknown). Lite requires Windows x64 and [.NET Framework 4.8](https://dotnet.microsoft.com/en-us/download/dotnet-framework/net48). Missing runtimes can prevent startup.

Check the checksum with `Get-FileHash -Algorithm SHA256 filename` in PowerShell. Start normally. Error 5 means access denied, which can involve permissions or system protection. Error 740 requires elevation. Stop and check provenance and permissions first. Only choose Run as administrator manually if you trust the files and need elevation. The app never elevates automatically. Elevation cannot resolve every denial.
