# 安装、运行库与权限

## 兼容性与运行环境

| 版本 | 运行环境 |
|---|---|
| Lite（v1.0.3 和 v1.0.4） | Windows x64、[.NET Framework 4.8](https://dotnet.microsoft.com/en-us/download/dotnet-framework/net48) |
| 标准版（v1.0.3） | Windows 10 build 19041 或更高版本的 x64 系统、[.NET 10 Desktop Runtime x64](https://dotnet.microsoft.com/en-us/download/dotnet/10.0)、[Windows App Runtime x64](https://learn.microsoft.com/en-us/windows/apps/windows-app-sdk/downloads) |
| 标准版 Setup 和 ZIP（v1.0.4） | Windows 10 build 19041 或更高版本的 x64 系统、[.NET 10 Runtime x64](https://dotnet.microsoft.com/en-us/download/dotnet/10.0)、[Windows App Runtime x64](https://learn.microsoft.com/en-us/windows/apps/windows-app-sdk/downloads) |

Windows App Runtime 已验证版本为 2.7.2，最低补丁版本尚未确定。

## 1.0.4

安装器异常恢复流程尚未完成实机验收。

先用同目录 SHA256SUMS.txt 核对文件，再从托盘退出正在运行的工具。

- **安装版**运行 PetitPlanetFpsUnlocker-v1.0.4-Setup-x64.exe（安装向导与正式界面显示 `PetitPlanetFpsUnlocker · 1.0.4`）。默认装在 %LOCALAPPDATA%\Programs\PetitPlanetFpsUnlocker。可选游戏目录之外的本地空文件夹，桌面快捷方式默认关闭。升级沿用原目录；如需更换盘符或目录，请先通过 Windows「已安装的应用」正常卸载后再重新安装。请勿覆盖旧 ZIP 解压目录。
- **便携版**将 PetitPlanetFpsUnlocker-v1.0.4-x64.zip 完整解压到独立目录，然后运行 PetitPlanetFpsUnlocker.exe。
- **Lite** 直接运行 PetitPlanetFpsUnlocker-v1.0.4-Lite-x64.exe，需要 x64 Windows 和 .NET Framework 4.8。

主版面向 Windows 10 build 19041 及以上 x64。安装器按当前用户探测 x64 .NET 10 Core Runtime（按同源 runtimeconfig 的 hostfxr 解析）与 Windows App Runtime 2.7.2；当前缺 .NET 依赖时，经用户确认后仍可能下载含 Core 的 .NET 10 Desktop Runtime 安装包（暂未更换下载来源和固定摘要）。因此不能把单一测试机上移除共享组件 `Microsoft.WindowsDesktop.App` 的 `94.37 MiB` 直接算作每台机器的安装节省。检测异常或离线时，在联网机器按[固定版本清单](../installer/Dependencies.md)获取文件，核对摘要与签名，手动安装缺少的运行库后重试。若提示重启，先完成重启。

### 正常卸载与目录移动/删除后的恢复

- **正常卸载**：先从系统托盘退出工具，再到 Windows「设置 → 应用 → 已安装的应用」卸载 `PetitPlanetFpsUnlocker`。共享运行库、个人配置、日志、桌面恢复记录与用户自建文件均保留，无单独的安装版个人数据（详见[配置与恢复](settings.md)）。
- **手动移动或删除原安装目录后的恢复**：若旧版安装记录仍在，但原安装目录已不存在或确实为空，交互运行本安装包时会提示「重新安装 / 取消」；确认「重新安装」后，可直接选择原位置、默认目录或其他固定磁盘上的安全空文件夹重新安装，无需手动修改注册表。静默安装遇到此类残留不会自动确认，会明确失败并记录原因码。
- **目录仍有文件但安装不完整、盘符离线、无权限或含链接**：为保护现存文件与记录，安装器不会覆盖或自动删键。请按提示恢复原目录、通过「已安装的应用」正常卸载、重连磁盘或检查权限后重试；如需改用独立新目录，请先核验并备份原有文件。
- **系统托盘不可用时**：若托盘图标注册失败或 Explorer 重建失败，主版会保留可见窗口或任务栏入口并有限重试，避免后台失联。

## 下载与校验

[« 返回首页](../README.md) · [English](setup.en.md)

从 [GitHub Releases](https://github.com/Sakuralwq/petit-planet-fps-unlocker/releases/tag/v1.0.4) 选择一个版本，并下载同一发布的 `SHA256SUMS.txt`。

- **标准版**：需要分类设置和内置日志查看器时，下载 `PetitPlanetFpsUnlocker-v1.0.4-x64.zip`，完整解压到新目录，运行根目录的 `PetitPlanetFpsUnlocker.exe`。保留 Assets、DLL 和其他文件。
- **Lite** 适合希望直接运行单文件的用户。下载并运行 `PetitPlanetFpsUnlocker-v1.0.4-Lite-x64.exe`。两版共享配置，切换前先完全退出当前实例。

标准版需要 Windows 10 build 19041+ x64、[.NET 10 Runtime x64（含 Desktop Runtime）](https://dotnet.microsoft.com/en-us/download/dotnet/10.0) 和 [Windows App Runtime x64](https://learn.microsoft.com/en-us/windows/apps/windows-app-sdk/downloads)（验证版本 2.7.2，最低补丁未确定）。Lite 需要 Windows x64 和 [.NET Framework 4.8](https://dotnet.microsoft.com/en-us/download/dotnet-framework/net48)。缺少依赖时可能无法打开窗口。

运行前可用 PowerShell 的 `Get-FileHash -Algorithm SHA256 文件名` 核对摘要。默认普通启动。错误 5 表示访问被拒，原因可能是权限或系统保护。740 表示操作需要提升权限。请先停止并核对来源和权限，仅确认可信且确有需要时手动选择以管理员身份运行。工具不会自动提升，管理员权限也不保证解决拒绝问题。
