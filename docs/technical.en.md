# How it works and how to build

[« Home](../README.en.md) · [简体中文](technical.md)

- Exit via the tray before switching editions. A second launch requests that the original window be shown and displays a prompt. The WinUI 3 interface uses a responsive session view with a fixed action bar. A verified cap does not measure rendering speed.
- The six one-click targets are 60, 90, 120, 240, 360 and 480 FPS. Enter an integer from 1 to 1000 and press Enter or leave the field to apply it. Esc restores the previous target. The two arrows adjust by one FPS.
- **Authenticode-First Dual Gate (Authenticode Before PE Parsing; FileVersionInfo Auxiliary Only)**: Independently runs Windows Authenticode verification on canonical local `PetitPlanet.exe` and sibling `UnityPlayer.dll` **before** parsing PE32+ x64 headers, reading `FileVersionInfo`, or scanning patterns (neither binary vouches for the other). Auto-allow is based on verified publisher identity: in the inspected CN official PC package both binaries are signed by `miHoYo Co.,Ltd.`, and `UnityPlayer.dll` also allows legitimate Unity publisher signatures (`Unity Technologies ApS` / `Unity Technologies`). Revocation checks use the local cache (`WTD_CACHE_ONLY_URL_RETRIEVAL = 0x00001000`) without making online chain-revocation network calls on the launch path; note that when no usable revocation record exists in the local cache, Windows `WinVerifyTrust` may still return success directly without producing `RevocationUnknown` (local cache checking is not equivalent to live online revocation verification). Tampering, bad digests, confirmed revocations, expired certificates, untrusted chains, and verification errors are hard-rejected and cannot be bypassed by user confirmation; unsigned binaries, other valid publishers, and the separate `RevocationUnknown` state (meaning neither revoked nor revocation-verified) are never auto-trusted and only permit explicit **single-launch in-memory confirmation** (never bypassing subsequent PE/RVA/memory bounds checks), with duplicate-instance and process-enumeration-failure protection in single-client mode.
- **Strict Pattern Validation & Runtime Bounds**: The app scans previews asynchronously and rescans the verified DLL handle before `CreateProcessW`, requiring valid PE32+ x64 layout, a **unique** pattern match, `.data` raw-file bounds, and `-1` initial value; runtime checks cross-validate module `SizeOfImage` against on-disk PE headers, strictly distinguish `WAIT_OBJECT_0` / `WAIT_TIMEOUT` / `WAIT_FAILED`, and require `GetProcessTimes` identity verification before any memory write.

<a id="build"></a>

## Local build

Set ISCC to the Inno Setup 6.7.4 compiler.

Use Windows x64, PowerShell 7, Rust stable (x86_64-pc-windows-msvc), MSVC Build Tools, Windows SDK and .NET 10 SDK. The Setup helper also requires the x64 .NET Framework compiler. Choose a new output directory. Run the full tests only in an authorized isolated environment.
```powershell
./scripts/package.ps1 -Product ./dist/release -Iscc $env:ISCC
./scripts/release-draft.ps1 -Product ./dist/release -VerifyOnly -IncludeSetup
./scripts/test-all.ps1
```

## Contributing

Bug reports, feature suggestions, and Pull Requests are very welcome! See [CONTRIBUTING.md](../CONTRIBUTING.md) for development setup, testing, coding conventions, and PR guidelines.

## Packaging and verification

The local package command builds Lite and the main app once each. A frozen x64 payload supplies both Setup and the portable archive. Use PowerShell 7 and point ISCC at Inno Setup 6.7.4. The manual workflow keeps its two portable outputs with -PortableOnly. The Rust core, HUD and multi-account DLLs ship with Standard. Lite is a standalone Rust and Win32 executable without HUD controls or multi-account launching. The optional -DenseZip switch requires Python and zopfli at build time.
