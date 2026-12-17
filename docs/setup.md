# 安装、运行库与权限

[« 返回首页](../README.md) · [English](setup.en.md)

从 [GitHub Releases](https://github.com/Sakuralwq/petit-planet-fps-unlocker/releases) 选择一个版本，并下载同一发布的 `SHA256SUMS.txt`。

- **标准版**适合需要分类设置和内置日志查看器的用户。下载 `PetitPlanetFpsUnlocker-v1.0.3-WinUI-x64.zip`，完整解压到新目录，运行根目录的 `PetitPlanetFpsUnlocker.exe`。保留 Assets、DLL 和其他文件。
- **Lite** 适合希望直接运行单文件的用户。下载并运行 `PetitPlanetFpsUnlocker-v1.0.3-Lite-x64.exe`。两版共享配置，切换前先完全退出当前实例。

标准版需要 Windows 10 build 19041+ x64、[.NET 10 Desktop Runtime x64](https://dotnet.microsoft.com/en-us/download/dotnet/10.0) 和 [Windows App Runtime x64](https://learn.microsoft.com/en-us/windows/apps/windows-app-sdk/downloads)（验证版本 2.7.2，最低补丁未确定）。Lite 需要 Windows x64 和 [.NET Framework 4.8](https://dotnet.microsoft.com/en-us/download/dotnet-framework/net48)。缺少依赖时可能无法打开窗口。

运行前可用 PowerShell 的 `Get-FileHash -Algorithm SHA256 文件名` 核对摘要。默认普通启动。错误 5 表示访问被拒，原因可能是权限或系统保护。740 表示操作需要提升权限。请先停止并核对来源和权限，仅确认可信且确有需要时手动选择以管理员身份运行。工具不会自动提升，管理员权限也不保证解决拒绝问题。
