<p align="center">
  <img src="src/WinUI/Assets/Farm.png" width="112" alt="">
</p>

<h1 align="center">星布谷地帧率解锁工具</h1>

简体中文 · [English](README.en.md) · [v1.0.4 发行说明与校验文件](https://github.com/Sakuralwq/petit-planet-fps-unlocker/releases/tag/v1.0.4)

在 Windows 上为《星布谷地》设置帧率上限，支持 **1–1000 FPS**。游戏运行中也能随时调整。

**v1.0.4 · 2026-12-22**　标准版支持编辑预设、多语言和自动保存。手动启用实验性游戏界面隐藏功能会向游戏进程加载 DLL。Lite 不包含这项功能。

## 下载哪个版本？

安装器异常恢复流程尚未完成实机验收。希望免安装使用标准版时，请选择 ZIP。

- **[Setup · x64](https://github.com/Sakuralwq/petit-planet-fps-unlocker/releases/download/v1.0.4/PetitPlanetFpsUnlocker-v1.0.4-Setup-x64.exe)** 为当前用户安装标准版。
- **[下载 Lite · 单文件 EXE](https://github.com/Sakuralwq/petit-planet-fps-unlocker/releases/download/v1.0.4/PetitPlanetFpsUnlocker-v1.0.4-Lite-x64.exe)**　只想调帧率，选这个就够了。下载后直接打开。
- **[下载标准版 · ZIP](https://github.com/Sakuralwq/petit-planet-fps-unlocker/releases/download/v1.0.4/PetitPlanetFpsUnlocker-v1.0.4-x64.zip)**　想按类别调整设置、查看日志，选这个。完整解压后运行 `PetitPlanetFpsUnlocker.exe`。

两版适用于 Windows x64，共用设置。Lite 需要 .NET Framework 4.8，标准版需要 Windows 10 build 19041+、.NET 10 运行时 x64 和 Windows App Runtime。[运行库下载与安装说明](docs/setup.md#requirements)

[SHA256SUMS.txt](https://github.com/Sakuralwq/petit-planet-fps-unlocker/releases/download/v1.0.4/SHA256SUMS.txt) · [校验下载文件](docs/setup.md#verify)

## 三步开始

1. 打开工具，点「浏览」选择游戏目录里的 `PetitPlanet.exe`。
2. 选一个帧率预设，例如 **120 FPS**，也可以直接输入数值。
3. 点击「启动并解锁」。游戏已经打开时，选择「接管已运行游戏」。

**还是只有 60 帧？** 先在游戏的「设置 → 图像」中检查垂直同步。工具设置的是上限，实际帧率还取决于硬件和画质。[更多常见问题](docs/faq.md)

默认关闭窗口会缩到系统托盘。要切换版本，请先右键托盘图标退出。

## 进一步了解

[文档目录](docs/README.md) · [从旧版迁移设置与查看日志](docs/settings.md) · [工作原理与文件校验](docs/technical.md) · [更新记录](CHANGELOG.md) · [反馈问题](https://github.com/Sakuralwq/petit-planet-fps-unlocker/issues)

本工具在运行时修改游戏进程中的帧率参数，不改写游戏文件。联网游戏使用第三方工具可能触发风控，请自行评估风险。[MIT 许可](LICENSE)
