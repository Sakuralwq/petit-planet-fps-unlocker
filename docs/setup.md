# 下载、安装与卸载

[项目首页](../README.md) · [文档目录](README.md) · [English](setup.en.md)

从 [v1.1.1 发行页](https://github.com/Sakuralwq/petit-planet-fps-unlocker/releases/tag/v1.1.1) 下载一个程序包和 `SHA256SUMS.txt`。切换版本前，先右键托盘图标退出当前程序。

| 需求 | 下载文件 | 启动方式 |
| --- | --- | --- |
| 为当前用户安装标准版 | `PetitPlanetFpsUnlocker-v1.1.1-Setup-x64.exe` | 运行安装向导，可选桌面快捷方式 |
| 直接运行 Lite | `PetitPlanetFpsUnlocker-v1.1.1-Lite-x64.exe` | 双击单文件 |
| 免安装使用标准版 | `PetitPlanetFpsUnlocker-v1.1.1-x64.zip` | 完整解压到独立目录，保留所有文件，运行 `PetitPlanetFpsUnlocker.exe` |

<a id="requirements"></a>

## 兼容性与运行环境

| 版本 | 运行环境 |
|---|---|
| Lite（v1.0.3 和 v1.0.4） | Windows x64、[.NET Framework 4.8](https://dotnet.microsoft.com/en-us/download/dotnet-framework/net48) |
| Lite（v1.1.0） | Windows x64 · Rust + Win32 原生单文件，无需安装 .NET |
| Lite（v1.1.1） | Windows x64 · Rust + Win32 原生单文件，无需安装 .NET |
| 标准版（v1.0.3） | Windows 10 build 19041 或更高版本的 x64 系统、[.NET 10 Desktop Runtime x64](https://dotnet.microsoft.com/en-us/download/dotnet/10.0)、[Windows App Runtime x64](https://learn.microsoft.com/en-us/windows/apps/windows-app-sdk/downloads) |
| 标准版 Setup 和 ZIP（v1.0.4） | Windows 10 build 19041 或更高版本的 x64 系统、[.NET 10 Runtime x64](https://dotnet.microsoft.com/en-us/download/dotnet/10.0)、[Windows App Runtime x64](https://learn.microsoft.com/en-us/windows/apps/windows-app-sdk/downloads) |
| 标准版 Setup 和 ZIP（v1.1.0） | Windows 10 build 19041 或更高版本的 x64 系统、[.NET 10 Runtime x64](https://dotnet.microsoft.com/en-us/download/dotnet/10.0)、[Windows App Runtime x64](https://learn.microsoft.com/en-us/windows/apps/windows-app-sdk/downloads) |
| 标准版 Setup 和 ZIP（v1.1.1） | Windows 10 build 19041 或更高版本的 x64 系统、[.NET 10 Runtime x64](https://dotnet.microsoft.com/en-us/download/dotnet/10.0)、[Windows App Runtime x64](https://learn.microsoft.com/en-us/windows/apps/windows-app-sdk/downloads) |

Windows App Runtime 已验证版本为 2.7.2，最低补丁版本尚未确定。

安装向导会检测当前用户的运行库。缺少 .NET 时，经确认后可能下载包含所需组件的 Desktop Runtime。离线安装或检测失败时，请在联网设备上按[依赖清单](../installer/Dependencies.md)下载，核对摘要和签名后安装。若提示重启，请先重启再试。

<a id="verify"></a>

## 核对下载文件

在下载目录打开 PowerShell。以下以安装版为例，其他版本请换成对应文件名。

```powershell
Get-FileHash -Algorithm SHA256 .\PetitPlanetFpsUnlocker-v1.1.1-Setup-x64.exe
```

将 `Hash` 与 `SHA256SUMS.txt` 中同名文件的摘要逐位比较。一致后再运行。若不一致，请重新下载并核对版本。

<a id="upgrade"></a>

## 安装、升级与卸载

- **初次安装** · 默认目录为 `%LOCALAPPDATA%\Programs\PetitPlanetFpsUnlocker`。自选目录时，请使用游戏目录之外的本地空文件夹，避开 ZIP 解压目录。
- **升级** · 安装版沿用原目录。升级或更换工具版本前完全退出游戏与旧工具，再启动新版。旧版使用同目录配置文件时，请先阅读[配置迁移](settings.md#migrate)。
- **卸载或迁移目录** · 从托盘退出，在 Windows「设置 → 应用 → 已安装的应用」中卸载。更换目录或磁盘时，再运行安装向导。共享运行库、个人设置、日志、显示恢复记录及自建文件会保留。

<a id="recovery"></a>

## 原安装目录丢失怎么办？

> [!WARNING]
> 请先备份现有文件和[个人设置](settings.md)。

- **目录已删除或为空** · 若安装记录仍在，请交互运行 Setup。出现「重新安装」提示后，选择原位置或其他固定磁盘上的安全空目录。静默安装会停止并记录原因。
- **目录仍有文件、磁盘离线或访问受限** · 先重连磁盘、核对权限或恢复原目录，再尝试正常卸载。遇到链接目录或安装不完整时，请保留原文件和登记信息。

启动失败时请查看[权限与启动问题](faq.md#launch)。
