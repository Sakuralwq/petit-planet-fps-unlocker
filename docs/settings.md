# 配置迁移、帧率与日志

[项目首页](../README.md) · [文档目录](README.md) · [English](settings.en.md)

在文件资源管理器地址栏输入 `%LOCALAPPDATA%\PetitPlanetFpsUnlocker`。备份时先从托盘退出工具，再复制整个文件夹。

| 文件 | 用途 |
| --- | --- |
| `config.ini` | 两版共享游戏路径和帧率，界面语言分别保存 |
| `hud.ini` | 标准版实验性游戏界面的快捷键 `HudHotkeyVk` 和 `HudHotkeyMods`。隐藏状态不随文件保存 |
| `diagnostics.log` | 本地诊断日志，超过 256 KB 后旧日志转存至 `diagnostics.log.1` |
| `display-recovery.dat` | 临时更改桌面显示模式后的恢复记录 |

<a id="migrate"></a>

## 从 v1.0.2 迁移

1. 退出旧版，将旧版 `config.ini` 复制到新版 EXE 旁，保留原件。
2. 启动新版。共享配置尚不存在时，工具会导入有效配置。
3. 若两份配置冲突，可保留共享配置，或退出后对照备份手动合并。异常字段会回退到默认值，请保留未知键值，游戏路径须为绝对路径。

<a id="fps"></a>

## 调整帧率

v1.0.4 默认预设为 60、90、120、240、360、480 FPS。标准版可编辑预设。运行中可右键托盘图标切换，或输入 1–1000 的整数。按 Enter 或移开焦点确认，Esc 恢复上次有效值，箭头每次调整 1 FPS。界面显示的是帧率上限。

<a id="save"></a>

## 自动保存与冲突

标准版在选择后台降帧、显示与窗口、自动化选项或确认数值后保存。写入前会检查配置是否已被其他程序修改。保存失败时，Lite 可继续编辑或另存草稿，标准版可在退出时另存副本。先核对差异，再重新打开工具合并修改。

<a id="display"></a>

## 恢复显示模式

若仍有恢复记录，请正常退出原游戏，重新连接原显示器，再打开工具。保留自己主动调整的桌面设置。若记录无法读取，请备份后反馈。显示警告与帧率监控状态可分别查看。

<a id="logs"></a>

## 分享诊断日志

日志记录版本、文件校验结果、模块边界及错误码，自动遮盖常见本地路径。原始启动参数不写入日志。日志保存在本机，标准版可筛选并导出到新文件。分享前请检查路径和个人信息，仅附相关片段。

<a id="keys"></a>

## 常用配置项

| 配置项 | 类型 | 默认值 | 说明 |
| --- | --- | --- | --- |
| `GamePath` | string | 自动检测同目录或空 | `PetitPlanet.exe` 的本地规范路径（支持中文与空格） |
| `TargetFps` | int | `120` | 目标帧率，有效范围 `1` ~ `1000` |
| `MinimizeOnLaunch` | bool | `True` | 启动游戏后是否自动最小化到系统托盘 |
| `MinimizeToTrayOnClose` | bool | `True` | 点击右上角关闭按钮时是否隐藏到托盘（完全退出请右键托盘菜单选择「退出程序」） |
| `LaunchArgs` | string | 空 | 透传给游戏主程序的可选启动参数（例如 `-popupwindow`；禁止换行符/空字符与未闭合引号） |
| `AutoAttach` / `AutoClose` / `ReduceBackground` | bool | `False` | 自动接管、退出和不可见时降帧 |
| `BackgroundFps` | int | 30 | 后台上限，范围 1～1000 |
| `WindowMode` / `MonitorId` / `Priority` | 多项 | 保持原样、主屏、保持原优先级 | 显示和优先级 |
| `CustomMode` / `ChangeDesktop` | bool | `False` | 指定模式、临时调整桌面 |
| `Width` / `Height` / `Refresh` | int | 1920 / 1080 / 60 | 指定模式时使用 |
| `MainLanguage` / `LiteLanguage` | string | 空 | 分别设置标准版和 Lite 的语言，空值跟随系统 |
