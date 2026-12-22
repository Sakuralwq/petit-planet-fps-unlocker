# 迁移、配置与日志

[« 返回首页](../README.md) · [English](settings.en.md)

两版共用 %LOCALAPPDATA%\PetitPlanetFpsUnlocker\config.ini。首次使用前可将 v1.0.2 的 config.ini 复制到任一新版 EXE 旁，再启动该版。共享文件不存在时导入有效文件，保留旧文件供回滚。两处冲突时，可选择使用共享文件并保留原文件，也可安全退出核对。异常字段回退默认值，保留未知键值，拒绝相对游戏路径。

| 配置项 | 类型 | 默认值 | 说明 |
| --- | --- | --- | --- |
| `GamePath` | string | 自动检测同目录或空 | `PetitPlanet.exe` 的本地规范路径（支持中文与空格） |
| `TargetFps` | int | `120` | 目标帧率，有效范围 `1` ~ `1000` |
| `MinimizeOnLaunch` | bool | `True` | 启动游戏后是否自动最小化到系统托盘 |
| `MinimizeToTrayOnClose` | bool | `True` | 点击右上角关闭按钮时是否隐藏到托盘（完全退出请右键托盘菜单选择「退出程序」） |
| `LaunchArgs` | string | 空 | 透传给游戏主程序的可选启动参数（例如 `-popupwindow`；禁止换行符/空字符与未闭合引号） |
| AutoAttach / AutoClose / ReduceBackground | bool | False | 自动接管、退出和不可见时降帧 |
| BackgroundFps | int | 30 | 后台上限，范围 1～1000 |
| WindowMode / MonitorId / Priority | 多项 | 保持原样、主屏、保持原优先级 | 显示和优先级 |
| CustomMode / ChangeDesktop | bool | False | 指定模式、临时调整桌面 |
| Width / Height / Refresh | int | 1920 / 1080 / 60 | 指定模式时使用 |

- **本地诊断日志**：位于 `%LOCALAPPDATA%\PetitPlanetFpsUnlocker\diagnostics.log`（超过 256 KB 自动轮转至 `.1` 备份），仅记录工具版本、Unity 版本与校验状态、PE 解析结果、RVA/模块边界信息及错误码；会对 `%USERPROFILE%`、`Users` 目录及本地盘符目录路径执行脱敏，**不记录原始 `LaunchArgs` 启动参数**，也绝不联网上传。

- 共享配置先写入同目录临时文件，再次核对版本后替换。若发现外部修改或无法替换，保存会停止。Lite 设置保存失败时可继续编辑或另存草稿，使用 WinUI 3 界面时可在退出时另存副本。请先核对内容再手动合并。
- **系统托盘常驻**：支持启动游戏后自动最小化到托盘、关闭窗口时隐藏到托盘，右键托盘图标即可快捷切换帧率或退出程序。

## 1.0.4

MainLanguage 和 LiteLanguage 独立保存，空值跟随系统。游戏路径和整数目标帧率继续共享。主版「帧率控制」（后台降帧）、「显示与窗口」「自动化」在选择选项或确认数值后保存。冲突时先核对外部修改，重开后再编辑。显示警告与帧率监控状态请分别查看。

先备份 %LOCALAPPDATA%\PetitPlanetFpsUnlocker。若 display-recovery.dat 未清理，请正常退出旧游戏，重新连接原屏后再打开工具。保留用户主动调整的桌面模式。记录不可读时保留备份并反馈。导出脱敏日志时使用新文件名，分享前再次核对内容。

主版实验性「游戏界面」仅保存快捷键偏好至独立的 `%LOCALAPPDATA%\PetitPlanetFpsUnlocker\hud.ini`（`HudHotkeyVk` / `HudHotkeyMods`，不保存隐藏意图），Lite 不读取或不写入该文件。
