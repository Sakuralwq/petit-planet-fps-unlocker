# How it works and how to build

[« Home](../README.en.md) · [简体中文](technical.md)

- Exit via the tray before switching editions. A second launch requests that the original window be shown and displays a prompt. The WinUI 3 interface uses a responsive session view with a fixed action bar. A verified cap does not measure rendering speed.
- **Real-Time FPS Control**: Adjust your target frame rate anywhere from `1` to `1000 FPS` using the slider, numeric input, or one-click presets (`30 / 60 / 90 / 120 / 144 / 165 / 240 / 360 / 480 / 600 / 1000`), even while the game is running.
- **Authenticode-First Dual Gate (Authenticode Before PE Parsing; FileVersionInfo Auxiliary Only)**: Independently runs Windows Authenticode verification on canonical local `PetitPlanet.exe` and sibling `UnityPlayer.dll` **before** parsing PE32+ x64 headers, reading `FileVersionInfo`, or scanning patterns (neither binary vouches for the other). Auto-allow is based on verified publisher identity: in the inspected CN official PC package both binaries are signed by `miHoYo Co.,Ltd.`, and `UnityPlayer.dll` also allows legitimate Unity publisher signatures (`Unity Technologies ApS` / `Unity Technologies`). Revocation checks use the local cache (`WTD_CACHE_ONLY_URL_RETRIEVAL = 0x00001000`) without making online chain-revocation network calls on the launch path; note that when no usable revocation record exists in the local cache, Windows `WinVerifyTrust` may still return success directly without producing `RevocationUnknown` (local cache checking is not equivalent to live online revocation verification). Tampering, bad digests, confirmed revocations, expired certificates, untrusted chains, and verification errors are hard-rejected and cannot be bypassed by user confirmation; unsigned binaries, other valid publishers, and the separate `RevocationUnknown` state (meaning neither revoked nor revocation-verified) are never auto-trusted and only permit explicit **single-launch in-memory confirmation** (never bypassing subsequent PE/RVA/memory bounds checks), alongside duplicate-instance and process-enumeration-failure protection.
- **Strict Pattern Validation & Runtime Bounds**: The app scans previews asynchronously and rescans the verified DLL handle before `CreateProcessW`, requiring valid PE32+ x64 layout, a **unique** pattern match, `.data` raw-file bounds, and `-1` initial value; runtime checks cross-validate module `SizeOfImage` against on-disk PE headers, strictly distinguish `WAIT_OBJECT_0` / `WAIT_TIMEOUT` / `WAIT_FAILED`, and require `GetProcessTimes` identity verification before any memory write.

## Local build

Use Windows x64, PowerShell 7, .NET Framework 4.8 compiler and .NET 10 SDK. Choose a new output directory. Run the full tests only in an authorized isolated environment.
```powershell
./scripts/package.ps1 -Product ./dist/release
./scripts/release-draft.ps1 -Product ./dist/release -VerifyOnly
./scripts/test.ps1
```

## Contributing

Bug reports, feature suggestions, and Pull Requests are very welcome! See [CONTRIBUTING.md](../CONTRIBUTING.md) for development setup, testing, coding conventions, and PR guidelines.

## Packaging and verification

The package script creates two downloads and SHA256SUMS.txt in a new dist/release directory. Lite uses the system compiler. The WinUI project restores locked dependencies. The manual workflow runs the same packaging script and tests and uploads build artifacts only. Publication requires separate review. See [Contributing](../CONTRIBUTING.md).
