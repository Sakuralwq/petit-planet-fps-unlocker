# How it works and how to build

[Home](../README.en.md) · [All guides](README.en.md) · [简体中文](technical.md)

[Startup checks](#checks) · [Build and verify](#build) · [Contributing](../CONTRIBUTING.md)

<a id="checks"></a>

## What happens before launch?

The tool checks the Authenticode signatures of `PetitPlanet.exe` and the adjacent `UnityPlayer.dll` independently. In single-client mode it blocks duplicate launches if the game is already running or process enumeration fails.

| Result | Action |
| --- | --- |
| Valid signature from an expected publisher | Continue with file checks. The expected CN publisher is `miHoYo Co.,Ltd.`. The Unity module also accepts `Unity Technologies ApS` or `Unity Technologies`. |
| Unsigned file, another valid publisher or `RevocationUnknown` | Ask for confirmation for this launch only. |
| Digest mismatch, revoked or expired certificate, untrusted chain or verification failure | Stop the launch. |

Revocation checks use the local cache (`WTD_CACHE_ONLY_URL_RETRIEVAL`). With missing cache entries, `WinVerifyTrust` may still return success. The result can lag behind current revocation information.

## What happens at runtime?

The preview runs asynchronously. At launch the tool rechecks the verified DLL for a valid x64 PE32+ structure, a unique match, `.data` file bounds and the initial value `-1`. Runtime checks cover process creation time, wait status and module `SizeOfImage`. Writes stop if identity or bounds become uncertain. See [monitoring errors](faq.en.md#monitor).

Both editions load the built-in FPS agent at launch and maintain the target inside the game process. Stopping management verifies and restores the original value. The tool and agent communicate over a local named pipe with process identity checks; reconnecting recreates the agent session. Disabling the agent uses external process monitoring instead.

<a id="build"></a>

## Build and verify

On Windows x64, prepare PowerShell 7, Rust stable (`x86_64-pc-windows-msvc`), MSVC Build Tools, the Windows 11 SDK, the .NET Framework 4.8 compiler and .NET 10 SDK. Set `ISCC` to Inno Setup 6.7.4's `ISCC.exe`.

Run these commands from the repository root. Package into a new folder each time and verify that same folder.

```powershell
./scripts/package.ps1 -Product ./dist/release -Iscc $env:ISCC
./scripts/release-draft.ps1 -Product ./dist/release -VerifyOnly -IncludeSetup
```

Setup and ZIP share a read-only payload. Packaging compares each file's digest. Standard includes `petit_planet_core.dll`, `PetitPlanetFpsAgent.dll`, `PetitPlanetHudAgent.dll` and `PetitPlanetMultiAgent.dll`. Lite embeds the compressed FPS agent and still ships as a single executable.

- **Inspect the manifest** · Add `-KeepWork` when packaging to retain `Payload.csv` in the temporary build folder.
- **Portable packages** · The manual workflow uses `-PortableOnly` to produce ZIP, Lite and the checksum manifest. Omit `-IncludeSetup` when verifying these outputs.
- **Full regression** · Run `./scripts/test-all.ps1` in an authorized isolated environment. See [Contributing](../CONTRIBUTING.md) before submitting changes.
- **ZIP compression** · The optional `-DenseZip` switch requires Python and zopfli at build time.
