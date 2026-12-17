## v1.0.3 · 选择一个版本下载

只想快速调帧率，下载 **[Lite x64 EXE](https://github.com/Sakuralwq/petit-planet-fps-unlocker/releases/download/v1.0.3/PetitPlanetFpsUnlocker-v1.0.3-Lite-x64.exe)** 直接运行。需要分类设置和日志查看器，下载 **[WinUI x64 ZIP](https://github.com/Sakuralwq/petit-planet-fps-unlocker/releases/download/v1.0.3/PetitPlanetFpsUnlocker-v1.0.3-WinUI-x64.zip)**，完整解压后运行 `PetitPlanetFpsUnlocker.exe`。两版共用设置，切换前请从托盘退出。

## 本次更新

- 标准版提供 WinUI 3 分类导航、帧率预设、诊断日志筛选和脱敏导出。Lite 保留 WinForms 单文件形式。
- 两版共享 1–1000 FPS 设置和配置冲突保护。修复 Lite 非法输入回滚和设置保存失败时的编辑保留，支持另存草稿。
- 改进标准版窄窗布局、方向键焦点、标题栏主题和会话结束时的草稿恢复。按调用者权限运行。

## 运行环境与迁移

标准版需要 Windows 10 build 19041+ x64、[.NET 10 Desktop Runtime x64](https://dotnet.microsoft.com/en-us/download/dotnet/10.0) 和 [Windows App Runtime x64](https://learn.microsoft.com/en-us/windows/apps/windows-app-sdk/downloads)（验证版本 2.7.2，最低补丁未确定）。Lite 需要 Windows x64 和 [.NET Framework 4.8](https://dotnet.microsoft.com/en-us/download/dotnet-framework/net48)。缺少依赖时可能无法打开窗口。

运行前可用 PowerShell 的 `Get-FileHash -Algorithm SHA256 文件名` 核对摘要。默认普通启动。错误 5 表示访问被拒，原因可能是权限或系统保护。740 表示操作需要提升权限。请先停止并核对来源和权限，仅确认可信且确有需要时手动选择以管理员身份运行。工具不会自动提升，管理员权限也不保证解决拒绝问题。

首次启动前，可把 v1.0.2 的 config.ini 复制到新版 EXE 旁。没有共享配置时会导入有效设置，原文件保留。

## 已知限制

Issue #1 的跨场景监控、长期资源趋势及不同权限组合仍需验证。未确认错误 0100 的官方多实例支持。

[使用指南与配置迁移](https://github.com/Sakuralwq/petit-planet-fps-unlocker/blob/v1.0.3/docs/settings.md) · [常见问题](https://github.com/Sakuralwq/petit-planet-fps-unlocker/blob/v1.0.3/docs/faq.md)

请使用[SHA256SUMS.txt](https://github.com/Sakuralwq/petit-planet-fps-unlocker/releases/download/v1.0.3/SHA256SUMS.txt) 核对下载文件。第三方工具可能触发游戏风控，请自行评估风险。
