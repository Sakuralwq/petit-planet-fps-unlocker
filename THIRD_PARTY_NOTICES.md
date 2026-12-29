# Third-Party Notices

PetitPlanet FPS Unlocker v1.1.0 is licensed under the MIT License (see [LICENSE](LICENSE)).
The release binaries incorporate or depend on the following third-party components:

## Rust Workspace Dependencies (Embedded / Statically Linked)

| Crate | Version | License | Source | Used By |
|---|---|---|---|---|
| `windows-sys` | `0.101.0` | MIT OR Apache-2.0 | https://github.com/microsoft/windows-rs | `pp-win32`, `pp-ffi`, `pp-hud-agent`, `pp-lite`, `pp-multi-host`, `pp-multi-agent` |
| `windows-link` | `0.101.0` | MIT OR Apache-2.0 | https://github.com/microsoft/windows-rs | Transitive via `windows-sys` |

See the [MIT license for windows-sys and windows-link](licenses/windows-rs-MIT.txt). No additional third-party Rust crates are included in the workspace (`Cargo.lock`). Cryptographic hashing (SHA-256), Authenticode verification, PE/version inspection, COM virtual-desktop queries, and Lite's GUI all use Windows OS-inbox APIs directly.

## Main (Standard WinUI 3) Edition Dependencies

| Component | Version | License | Notes |
|---|---|---|---|
| Microsoft Windows App SDK (`Microsoft.WindowsAppSDK.Runtime` / `WinUI`) | `2.7.2` | Microsoft Software License Terms for Microsoft Windows App SDK | Main (Standard) edition only; Lite has zero .NET / WinUI / WinForms dependencies |
| .NET 10 Runtime (`net10.0-windows10.0.19041.0`) | `10.0.x` | MIT | Main (Standard) edition only |
| Inno Setup | `6.7.4` | Inno Setup License | Per-user installer wrapper (`Setup-x64.exe`). See the [Inno Setup license](installer/Languages/LICENSE.txt) |
