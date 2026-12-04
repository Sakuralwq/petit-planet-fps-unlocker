## PetitPlanet FPS Unlocker / 星布谷地帧率解锁工具

A lightweight, zero-dependency Windows x64 utility for unlocking the frame rate cap in **Petit Planet (星布谷地)** on PC.
一款轻量、零依赖的《星布谷地》（Petit Planet）PC 端帧率解锁工具，开箱即用。

### Highlights / 主要功能

- **Custom Target FPS (`30–360 FPS`) / 自定义目标帧率**：自由滑动或输入目标帧率，内置 `60 / 90 / 120 / 144 / 165 / 240` 一键预设，**游戏运行中也可实时修改**。
- **One-Click Launch & Auto-Save / 一键启动与路径记忆**：自动保存游戏路径、目标帧率与启动参数至同目录 `config.ini`，无需重复配置。
- **System Tray Support / 系统托盘常驻**：支持启动后自动最小化到托盘、关闭窗口隐藏到托盘，右键托盘可快捷切换帧率。
- **Dynamic Pattern Scan + Safety Check / 动态特征码扫描与安全校验**：自动解析 `UnityPlayer.dll` 中的 `Application.targetFrameRate` RVA 并校验初始值为 `-1`（实测适配 Unity `2022.3.43f1`）。
- **Zero Dependencies / 零额外依赖**：单文件原生 x64 程序（约 28 KB），基于 Windows 自带 .NET Framework 4.8 运行。

### Quick Start / 快速上手

1. Download **`PetitPlanetFpsUnlocker.exe`** from **Assets** below. / 在下方 **Assets** 下载 `PetitPlanetFpsUnlocker.exe`。
2. Run as Administrator and select your `PetitPlanet.exe` on first launch. / 双击运行并首次选择游戏目录下的 `PetitPlanet.exe`。
3. Set your target FPS and launch the game directly from this tool. / 设定目标帧率并通过本工具直接启动游戏。
4. Turn **OFF VSync** in the game's **Settings → Graphics**. / 进入游戏后在 **设置 → 图像** 中**关闭垂直同步**。

> **Note / 注意**：This tool only modifies Unity's local `Application.targetFrameRate` value in memory without altering game files on disk. Use at your own discretion.
