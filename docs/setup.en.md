# Setup, runtimes and permissions

[« Home](../README.en.md) · [简体中文](setup.md)

Choose one edition from [GitHub Releases](https://github.com/Sakuralwq/petit-planet-fps-unlocker/releases) and download its matching `SHA256SUMS.txt`.

- **ZIP**: For category navigation and a built-in log viewer, extract all of `PetitPlanetFpsUnlocker-v1.0.3-x64.zip` into a new folder and start `PetitPlanetFpsUnlocker.exe`. Keep Assets, DLLs and all other files together.
- **Lite** runs from `PetitPlanetFpsUnlocker-v1.0.3-Lite-x64.exe`. Both editions share settings. Exit the active instance before switching.

The app in the ZIP requires Windows 10 build 19041+ x64, [.NET 10 Desktop Runtime x64](https://dotnet.microsoft.com/en-us/download/dotnet/10.0) and [Windows App Runtime x64](https://learn.microsoft.com/en-us/windows/apps/windows-app-sdk/downloads) (validated with 2.7.2, minimum patch unknown). Lite requires Windows x64 and [.NET Framework 4.8](https://dotnet.microsoft.com/en-us/download/dotnet-framework/net48). Missing runtimes can prevent startup.

Check the checksum with `Get-FileHash -Algorithm SHA256 filename` in PowerShell. Start normally. Error 5 means access denied, which can involve permissions or system protection. Error 740 requires elevation. Stop and check provenance and permissions first. Only choose Run as administrator manually if you trust the files and need elevation. The app never elevates automatically. Elevation cannot resolve every denial.
