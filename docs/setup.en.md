# Setup, runtimes and permissions

## 1.1.0

Verify each file against SHA256SUMS.txt before running it. Exit any instance using its tray menu first.

<a id="upgrade"></a>

- Run **PetitPlanetFpsUnlocker-v1.1.0-Setup-x64.exe** for a per-user installation (the setup wizard and formal UI display `PetitPlanetFpsUnlocker · 1.1.0`). Choose an empty local directory outside the game. The default is %LOCALAPPDATA%\Programs\PetitPlanetFpsUnlocker. Desktop shortcuts are optional. Upgrades reuse the existing directory; to move to another drive or folder, uninstall normally first via Windows Installed apps. Do not overwrite an extracted ZIP directory.
- Extract **PetitPlanetFpsUnlocker-v1.1.0-x64.zip** into its own directory. Run PetitPlanetFpsUnlocker.exe with all adjacent files intact.
- Run **PetitPlanetFpsUnlocker-v1.1.0-Lite-x64.exe** directly on x64 Windows. No .NET installation is required.

<a id="requirements"></a>

The main app targets Windows 10 build 19041 or newer on x64. Setup probes x64 .NET 10 Core Runtime (via hostfxr against the matching runtimeconfig) and Windows App Runtime 2.7.2 for the current user. When .NET is missing, Setup currently still downloads the pinned .NET 10 Desktop Runtime installer (which includes Core) after explicit user confirmation; download URLs and hashes are unchanged pending clean-VM validation. Disk space used by shared runtimes varies by machine. If detection fails or the machine is offline, use the [pinned installers](../installer/Dependencies.md) on a connected machine, verify hashes and signatures, install manually, then retry. Restart first if prompted.

<a id="recovery"></a>

### Normal uninstall and recovery after moving or deleting the install folder

- **Normal uninstall**: exit from the system tray, then remove `PetitPlanetFpsUnlocker` in Windows Settings → Apps → Installed apps. Shared runtimes, personal settings, logs, display recovery records, and user-created files remain. See [settings and recovery](settings.en.md).
- **Moved or deleted folder with leftover registration**: if the previous record remains but the original folder no longer exists or is genuinely empty, running Setup interactively offers **Reinstall / Cancel**. After confirming Reinstall, you may pick the original path, the default location, or a safe empty folder on another fixed drive without manually editing the registry. Silent installs never auto-confirm orphan states and fail explicitly with a logged reason code.
- **Incomplete folder, offline drive, access denied, or reparse point**: Setup protects existing files and keeps the registration intact without overwriting or deleting keys. Restore the folder, uninstall normally, reconnect the drive, or fix permissions; if moving to a separate folder, inspect and back up remaining files first.
- **If the tray icon cannot be created**: the main app keeps the window or taskbar entry accessible with bounded retries instead of hiding invisibly.

<a id="verify"></a>

## Downloads and checksums

[« Home](../README.en.md) · [简体中文](setup.md)

Choose one edition from [GitHub Releases](https://github.com/Sakuralwq/petit-planet-fps-unlocker/releases/tag/v1.1.0) and download its matching `SHA256SUMS.txt`.

- **Standard**: For category navigation and a built-in log viewer, extract all of `PetitPlanetFpsUnlocker-v1.1.0-x64.zip` into a new folder and start `PetitPlanetFpsUnlocker.exe`. Keep Assets, DLLs and all other files together. Do not mix executables and DLLs from different releases.
- **Lite** runs from `PetitPlanetFpsUnlocker-v1.1.0-Lite-x64.exe`. Both editions share settings. Exit the active instance before switching.

Standard requires Windows 10 build 19041+ x64, [.NET 10 Runtime x64 (also included in Desktop Runtime)](https://dotnet.microsoft.com/en-us/download/dotnet/10.0) and [Windows App Runtime x64](https://learn.microsoft.com/en-us/windows/apps/windows-app-sdk/downloads) (validated with 2.7.2, minimum patch unknown). Lite requires Windows x64 and no longer needs .NET. Missing runtimes can prevent Standard startup.

Check the checksum with `Get-FileHash -Algorithm SHA256 filename` in PowerShell. Start normally. Error 5 means access denied, which can involve permissions or system protection. Error 740 requires elevation. Stop and check provenance and permissions first. Only choose Run as administrator manually if you trust the files and need elevation. The app never elevates automatically. Elevation cannot resolve every denial.

Open PowerShell in the download folder. Replace the installer name below with the file you downloaded.

```powershell
Get-FileHash -Algorithm SHA256 .\PetitPlanetFpsUnlocker-v1.1.0-Setup-x64.exe
```

Compare the full `Hash` with the entry for that filename in `SHA256SUMS.txt`. Run the file only if they match. If they differ, check the version and download it again.
