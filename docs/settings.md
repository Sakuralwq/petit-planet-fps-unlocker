# 迁移、配置与日志

[« 返回首页](../README.md) · [English](settings.en.md)

<a id="migrate"></a>

两版共用 %LOCALAPPDATA%\PetitPlanetFpsUnlocker\config.ini。首次使用前可将 v1.0.2 的 config.ini 复制到任一新版 EXE 旁，再启动该版。共享文件不存在时导入有效文件，保留旧文件供回滚。两处冲突时，可选择使用共享文件并保留原文件，也可安全退出核对。异常字段回退默认值，保留未知键值，拒绝相对游戏路径。

<a id="keys"></a>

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
| `UnlockMultiInstance` | bool | `False` | 标准版多账号多开开关，非法值回退为关闭。Lite 仅保留此项，不启用多开 |
| `MultiInstanceCount` | int | `1` | 多开开启时每次启动的客户端数量，有效范围 `1` ~ `10`；标准版对越界/非法值回退默认 `1`。Lite 同样只保留原值、不解释也不执行 |
| `MainLanguage` / `LiteLanguage` | string | 空 | 分别设置标准版和 Lite 的语言，空值跟随系统 |

<a id="logs"></a>

- **本地诊断日志**：位于 `%LOCALAPPDATA%\PetitPlanetFpsUnlocker\diagnostics.log`（超过 256 KB 自动轮转至 `.1` 备份），仅记录工具版本、Unity 版本与校验状态、PE 解析结果、RVA/模块边界信息及错误码；会对 `%USERPROFILE%`、`Users` 目录及本地盘符目录路径执行脱敏，**不记录原始 `LaunchArgs` 启动参数**，也绝不联网上传。

<a id="save"></a>

- 共享配置先写入同目录临时文件，再次核对版本后替换。若发现外部修改或无法替换，保存会停止。Lite 设置保存失败时可继续编辑或另存草稿，使用 WinUI 3 界面时可在退出时另存副本。请先核对内容再手动合并。
- **系统托盘常驻**：支持启动游戏后自动最小化到托盘、关闭窗口时隐藏到托盘，右键托盘图标即可快捷切换帧率或退出程序。

<a id="fps"></a>

## 1.1.0

v1.1.0 六档固定预设为 60、90、120、240、360、480 FPS。运行中可右键托盘图标切换，或输入 1–1000 的整数。按 Enter 或移开焦点确认，Esc 恢复上次有效值，箭头每次调整 1 FPS。界面显示的是帧率上限。

MainLanguage 和 LiteLanguage 独立保存，空值跟随系统。游戏路径和整数目标帧率继续共享。主版「帧率控制」（后台降帧）、「显示与窗口」「自动化」在选择选项或确认数值后保存。冲突时先核对外部修改，重开后再编辑。显示警告与帧率监控状态请分别查看。

<a id="display"></a>

先备份 %LOCALAPPDATA%\PetitPlanetFpsUnlocker。若 display-recovery.dat 未清理，请正常退出旧游戏，重新连接原屏后再打开工具。保留用户主动调整的桌面模式。记录不可读时保留备份并反馈。导出脱敏日志时使用新文件名，分享前再次核对内容。

主版「游戏界面」仅保存快捷键偏好至独立的 `%LOCALAPPDATA%\PetitPlanetFpsUnlocker\hud.ini`（`HudHotkeyVk` / `HudHotkeyMods`，不保存隐藏意图），Lite 不读写该文件。

标准版「游戏 → 多账号多开」默认关闭，数量默认为 1，可选 1–10。使用不同账号启动多个客户端，可分别调整帧率或关闭。多开时不支持接管或自动接管已运行的游戏。同一账号重复登录可能导致下线。使用第三方组件可能带来账号风险。

「游戏界面」可隐藏或恢复主 HUD。快捷键仅在游戏前台生效，多开时仅控制主实例。启用时会加载第三方组件，可能带来账号风险。主实例退出后不会改绑其他实例。退出工具前如需恢复显示，请先手动恢复。

取消或部分失败时，工具仅尝试关闭本批直接创建且身份可核验的客户端。已请求关闭不代表已退出。若仍待确认，请检查游戏窗口，必要时手动退出。工具保留归属不明的进程。单开停止管理或正常退出工具会保留游戏。

多开只保留用户明确填写且通过原有校验的启动参数，不追加单开显示器、独占或分辨率参数，也不接管桌面恢复、窗口和优先级。每次启动从 TargetFps 开始。多开使用同目录的 PetitPlanetMultiAgent.dll，HUD 连接使用 PetitPlanetHudAgent.dll。权限不匹配或组件缺失时，请核对整包来源和权限。HUD 仍有后台线程调用游戏接口的风险，出现卡顿或异常请停止使用。

多开日志位于 %ProgramData%\PetitPlanetMultiAgent\logs。每个文件限制为 64 KiB。启动时目标保留 32 份，仅清理至少一小时前生成或更新的匹配文件。近期、并发或无法删除的文件可能暂时超出数量目标。
