# Download, install and uninstall

[Home](../README.en.md) · [All guides](README.en.md) · [简体中文](setup.md)

Download one package and `SHA256SUMS.txt` from the [v1.1.1 release](https://github.com/Sakuralwq/petit-planet-fps-unlocker/releases/tag/v1.1.1). Exit the current instance from the tray before switching editions.

| Goal | File | How to start |
| --- | --- | --- |
| Install Standard for your account | `PetitPlanetFpsUnlocker-v1.1.1-Setup-x64.exe` | Run the wizard. Desktop shortcuts are optional. |
| Run Lite directly | `PetitPlanetFpsUnlocker-v1.1.1-Lite-x64.exe` | Open the single executable. |
| Use portable Standard | `PetitPlanetFpsUnlocker-v1.1.1-x64.zip` | Extract everything into a separate folder. Keep all files together and run `PetitPlanetFpsUnlocker.exe`. |

<a id="requirements"></a>

## Compatibility and requirements

| Edition | Requirements |
|---|---|
| Lite (v1.0.3 and v1.0.4) | Windows x64 and [.NET Framework 4.8](https://dotnet.microsoft.com/en-us/download/dotnet-framework/net48) |
| Lite (v1.1.0) | Windows x64 · Native Rust and Win32 executable, no .NET required |
| Lite (v1.1.1) | Windows x64 · Native Rust and Win32 executable, no .NET required |
| Standard (v1.0.3) | Windows 10 build 19041+ x64, [.NET 10 Desktop Runtime x64](https://dotnet.microsoft.com/en-us/download/dotnet/10.0) and [Windows App Runtime x64](https://learn.microsoft.com/en-us/windows/apps/windows-app-sdk/downloads) |
| Standard Setup and ZIP (v1.0.4) | Windows 10 build 19041+ x64, [.NET 10 Runtime x64](https://dotnet.microsoft.com/en-us/download/dotnet/10.0) and [Windows App Runtime x64](https://learn.microsoft.com/en-us/windows/apps/windows-app-sdk/downloads) |
| Standard Setup and ZIP (v1.1.0) | Windows 10 build 19041+ x64, [.NET 10 Runtime x64](https://dotnet.microsoft.com/en-us/download/dotnet/10.0) and [Windows App Runtime x64](https://learn.microsoft.com/en-us/windows/apps/windows-app-sdk/downloads) |
| Standard Setup and ZIP (v1.1.1) | Windows 10 build 19041+ x64, [.NET 10 Runtime x64](https://dotnet.microsoft.com/en-us/download/dotnet/10.0) and [Windows App Runtime x64](https://learn.microsoft.com/en-us/windows/apps/windows-app-sdk/downloads) |

Windows App Runtime 2.7.2 was tested. The minimum patch version is unknown.

Setup checks runtimes for your account. If .NET is missing, it may offer to download the Desktop Runtime, which includes the required components. For offline setup or failed detection, use a connected device to obtain the [pinned installers](../installer/Dependencies.md). Check their hashes and signatures, install the missing runtimes and restart if prompted.

<a id="verify"></a>

## Verify your download

Open PowerShell in the download folder. Replace the installer name below with the file you downloaded.

```powershell
Get-FileHash -Algorithm SHA256 .\PetitPlanetFpsUnlocker-v1.1.1-Setup-x64.exe
```

Compare the full `Hash` with the entry for that filename in `SHA256SUMS.txt`. Run the file only if they match. If they differ, check the version and download it again.

<a id="upgrade"></a>

## Install, upgrade or uninstall

- **First install** · Setup defaults to `%LOCALAPPDATA%\Programs\PetitPlanetFpsUnlocker`. For a custom location, choose an empty local folder outside the game and separate from any extracted ZIP.
- **Upgrade** · Setup reuses the installation folder. Completely exit the game and old tool before upgrading or switching tool versions, then start the new version. If your old settings sit beside the executable, see [migration](settings.en.md#migrate) first.
- **Uninstall or move** · Exit via the tray and uninstall from Windows Settings → Apps → Installed apps. To move folders or drives, run Setup again. Shared runtimes, personal settings, logs, display recovery records and user files remain.

<a id="recovery"></a>

## What if the installation folder is missing?

> [!WARNING]
> Back up existing files and [personal settings](settings.en.md) first.

- **Missing or empty folder** · If Windows still lists the app, run Setup interactively. If prompted, select Reinstall and choose the original location or a safe empty folder on a fixed drive. Silent setup stops and logs the reason.
- **Remaining files, offline drive or restricted access** · Reconnect the drive, check permissions or restore the original folder before uninstalling normally. Preserve files and registration data if the directory contains links or the installation is incomplete.

For startup errors, see [permissions and startup](faq.en.md#launch).
