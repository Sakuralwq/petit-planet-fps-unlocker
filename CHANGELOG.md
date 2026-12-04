# 更新日志 (Changelog)

本项目遵循 [Keep a Changelog](https://keepachangelog.com/zh-CN/1.1.0/) 规范，版本号遵循 [语义化版本 (Semantic Versioning)](https://semver.org/lang/zh-CN/)。

## [1.0.0] - 2026-12-04

### 新增 (Added)
- 基于 Windows 原生 WinForms（.NET Framework 4.8）的独立 x64 图形界面工具，零额外运行时依赖。
- 通过扫描本地 `UnityPlayer.dll` `.text` 段特征码动态定位 Unity `Application.targetFrameRate` RVA，并校验 `.data` 段初始值为 `-1` 后再应用写入（实测适配 Unity `2022.3.43f1`）。
- 支持 `30 ~ 360 FPS` 自由滑动/输入以及 `60 / 90 / 120 / 144 / 165 / 240` 一键预设，游戏运行中也可实时调整帧率。
- 支持记住游戏路径、目标帧率、可选启动参数与托盘偏好（持久化至同目录 `config.ini`）。
- 支持启动游戏后自动最小化到系统托盘、点关闭隐藏到托盘，以及右键托盘快捷切换帧率。
- 提供 `scripts/build.ps1` 一键编译脚本与 GitHub Actions 自动构建工作流。
