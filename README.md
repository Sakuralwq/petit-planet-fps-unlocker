<p align="center">
  <img src="src/WinUI/Assets/Farm.png" width="112" alt="">
</p>

<h1 align="center">星布谷地帧率解锁工具</h1>

![Release](https://img.shields.io/github/v/release/Sakuralwq/petit-planet-fps-unlocker) ![Platform](https://img.shields.io/badge/Platform-Windows%2010%2F11-brightgreen) ![Language](https://img.shields.io/badge/Language-C%23-68217A) ![License](https://img.shields.io/badge/License-MIT-orange)

简体中文 · [English](README.en.md) · [v1.1.1](https://github.com/Sakuralwq/petit-planet-fps-unlocker/releases/tag/v1.1.1)

[标准版 x64 Setup](https://github.com/Sakuralwq/petit-planet-fps-unlocker/releases/download/v1.1.1/PetitPlanetFpsUnlocker-v1.1.1-Setup-x64.exe) · [Lite x64 EXE](https://github.com/Sakuralwq/petit-planet-fps-unlocker/releases/download/v1.1.1/PetitPlanetFpsUnlocker-v1.1.1-Lite-x64.exe) · [标准版 x64 ZIP](https://github.com/Sakuralwq/petit-planet-fps-unlocker/releases/download/v1.1.1/PetitPlanetFpsUnlocker-v1.1.1-x64.zip)

- **帧率解锁** · 支持 1–1000 FPS 实时调节，可手动或自动接管已运行的游戏。
- **内置帧率代理** · 两版默认开启，设置可关；向游戏进程加载 DLL，在进程内维持目标帧率。
- **后台降帧** · 游戏最小化、隐藏或完全遮挡时自动降低帧率，重新可见时恢复。
- **显示与窗口** · 支持窗口、无边框模式及启动时请求独占全屏，可指定显示器、窗口位置和尺寸，并自定义分辨率。
- **游戏界面隐藏（HUD）** · 仅标准版支持，通过快捷键隐藏或恢复游戏主界面；手动启用时会向游戏进程加载 DLL。
- **多账号多开** · 仅标准版支持，使用不同账号启动 1–10 个客户端，可分别调整帧率或关闭。启用时会向游戏进程加载 DLL，不支持接管或自动接管已运行的游戏。

## 怎么用

1. 打开工具，点击「浏览」，选择游戏目录里的 `PetitPlanet.exe`。
2. 选择一个帧率预设，例如 **120 FPS**，也可以直接输入数值。
3. 点击「启动并解锁」。如果游戏已经打开，选择「接管已运行游戏」。

**还是只有 60 帧？** 先在游戏的「设置 → 图像」中检查垂直同步。工具设置的是帧率上限，实际帧率还取决于硬件和画质。[更多常见问题](docs/faq.md)

### 兼容性与运行环境

| 版本 | 运行环境 |
|---|---|
| Lite | Windows x64 · Rust + Win32 原生单文件，无需安装 .NET |
| 标准版（WinUI 3） | Windows 10 x64（内部版本 19041 及以上） · [.NET 10 运行时 x64](https://dotnet.microsoft.com/en-us/download/dotnet/10.0) · [Windows 应用运行时 x64](https://learn.microsoft.com/en-us/windows/apps/windows-app-sdk/downloads)（已测试版本 2.7.2） |

## 进一步了解

[文档目录](docs/README.md) · [从旧版迁移设置与查看日志](docs/settings.md) · [工作原理与文件校验](docs/technical.md) · [更新记录](CHANGELOG.md) · [反馈问题](https://github.com/Sakuralwq/petit-planet-fps-unlocker/issues) · [MIT 许可](LICENSE)

> 本项目仅供学习与技术交流使用，请自行评估风险。
