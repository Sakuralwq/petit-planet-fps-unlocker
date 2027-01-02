# 更新日志 (Changelog)

本项目遵循 [Keep a Changelog](https://keepachangelog.com/zh-CN/1.1.0/) 规范，版本号遵循 [语义化版本 (Semantic Versioning)](https://semver.org/lang/zh-CN/)。

## [1.1.2](https://github.com/Sakuralwq/petit-planet-fps-unlocker/releases/tag/v1.1.2) - 2027-01-02

- 标准版保留帧率代理开关的重试和草稿；逐实例设置重试成功后，若无其他冲突或待处理项，恢复启动。
- 修正原始帧率值为 -1 时的处理和最小化、恢复事件订阅。连续异常读数按实际经过时间判断。约 85 秒监控中断（#1/#2）待受影响环境复测确认。
- Lite 合并连续步进保存，管理期间暂停自动发现。两版在核对修订和内容后跳过未变化的共享配置写入。
- 标准版复用已核实的异常 HUD 配置备份，合并日志重载和搜索；修正多屏窗口恢复、主实例后台上限显示和重复路径键清空。

**English**

- Standard retains the FPS agent toggle for retries and drafts. Retrying a per-client save restores launch when no other conflicts or pending edits remain.
- Corrected handling of the original -1 FPS value and minimize/restore event subscriptions. Continuous invalid readings now use elapsed time. The interruption after about 85 seconds (#1/#2) still awaits retesting in affected environments.
- Lite combines consecutive FPS steps into one save and pauses auto-discovery while managing a game. Both editions skip unchanged shared settings after checking the revision and file contents.
- Standard reuses verified backups of damaged HUD settings and combines log reloads and searches. Fixed window placement across displays, the primary client's background cap display and clearing duplicate game paths.

## [1.1.1](https://github.com/Sakuralwq/petit-planet-fps-unlocker/releases/tag/v1.1.1) - 2027-01-01

- 针对约 85 秒监控停止问题（#1/#2）修复：两版内置帧率代理默认开启、设置可关；IPC 重连后按最新目标重建代理会话，停止管理恢复原值。待受影响环境复测确认。
- 标准版将逐实例设置与关闭操作移至「帧率控制」，可在启动前按序号保存独立目标或跟随全局。批量关闭时先请求正常退出。
- 加强组件一致性检查，调整显示恢复、配置保存、长路径与托盘重建处理。
- 缩减 Lite 可执行文件和标准版 Windows SDK 投影程序集的体积。

**English**

- Targeted the monitoring stop after about 85 seconds (#1/#2). The built-in FPS agent is enabled by default in both editions and configurable in settings. IPC reconnection rebuilds its session using the latest target; stopping management restores the original value. Confirmation in affected environments is pending.
- Standard moves per-client settings and closure controls to Frame Rate. Save a separate target by client number before launch or follow the global target. Batch closure requests normal exit first.
- Strengthened component consistency checks and improved display recovery, settings persistence, long paths and tray reconstruction.
- Reduced the Lite executable and Standard Windows SDK projection assembly sizes.

## [1.1.0](https://github.com/Sakuralwq/petit-planet-fps-unlocker/releases/tag/v1.1.0) - 2026-12-30

- 两版改用 Rust 核心。Lite 改为原生 Win32 单文件，无需安装 .NET。
- 标准版新增多账号多开，可分别调整帧率或关闭客户端。调整页面布局，游戏界面选项直接显示。Lite 不包含多开和游戏界面隐藏功能。
- 减少日志内容未变时的重复刷新。修复读取会话状态失败时自动退出判断异常的问题。

**English**

- Both editions use a Rust core. Lite is now a native Win32 executable and no longer requires .NET.
- Standard adds support for multiple accounts with separate FPS caps and controls to close individual clients. The updated layout keeps HUD controls visible. Lite omits both features.
- Reduced unnecessary log refreshes when entries have not changed. Fixed an error when checking whether to exit automatically if session status could not be read.

## [1.0.4](https://github.com/Sakuralwq/petit-planet-fps-unlocker/releases/tag/v1.0.4) - 2026-12-22

- 新增主版安装包，保留便携 ZIP 和 Lite 单文件。
- 两版提供 60、90、120、240、360、480 FPS 六档固定预设和 1–1000 FPS 精确输入。
- 标准版支持多语言和设置自动保存。
- 实验性游戏界面隐藏（HUD）：仅标准版支持，可通过快捷键隐藏或恢复游戏主界面。手动启用时会向游戏进程加载实验性 DLL。

**English**

- Choose a per-user installer, portable ZIP or standalone Lite executable. Both editions support exact FPS input and six presets.
- Standard adds language selection and automatic saving.
- Experimental HUD visibility (Standard only): use a hotkey to hide or restore the main game UI. Manually enabling this feature loads an experimental DLL into the game process.

## [1.0.3] - 2026-12-18

- 采用 WinUI 3 界面，提供分类导航、帧率预设、诊断日志筛选和脱敏导出。Lite 保留 WinForms 单文件形式。
- 两版共享 1–1000 FPS 设置和配置冲突保护。修复 Lite 非法输入回滚和设置保存失败时的编辑保留，支持另存草稿。
- 改进窄窗布局、方向键焦点、标题栏主题和会话结束时的草稿恢复。按调用者权限运行。
- WinUI 3 界面采用 .NET 10 和 Windows App SDK 2.7.2，Lite 需要 .NET Framework 4.8。
- Issue #1 的跨场景监控、长期资源趋势及不同权限组合仍需验证。未确认错误 0100 的官方多实例支持。

## [1.0.2] - 2026-12-13

- 用户实机确认局部可见时保持目标，完全遮挡和重新露出时响应迅速。多屏和独占全屏仍待专项验证。
- 构建验证与发布分离。Actions 仅手动触发，发布时从本地上传已验收产物，校验草稿和正式附件。

- 使用进程外窗口事件和可见区域计算，兼顾多个遮挡窗口与显示器间隙。不确定时保留正常目标。
- 默认保持原进程优先级，可选权限独立申请。启动与接管使用请求时的配置。异常时可结束管理而不关闭游戏。
- 保留模块查询阶段、错误码与会话时间。拒绝访问和身份异常安全停写。国服跨场景持续解锁仍需实机确认。

- 启动时同时保护 EXE 和 DLL，将打开的文件句柄交给 WinVerifyTrust。需要当次确认时显示两份文件的 CN 和 SHA-256，确认后重新打开、验签并核对文件标识。
- 移除按路径、大小和时间戳保存的预览缓存。正式启动从已验证的 DLL 重新扫描，并比对运行映像路径、映射类型、PE 结构、可比代码及目标指令。受控进程已验证实际写入、回读和动态调整。
- 提前按文件身份检查已有游戏实例。监控异常后可通过原进程句柄重试身份核验，退出轮询与句柄关闭互斥。
- 配置和界面先校验所选游戏路径，再探测文件或提取图标。编辑框输入非法路径时保留已保存的选择，并拒绝本次启动，支持本地驱动器的长路径写法。
- 状态栏、托盘、弹窗和异常提示复用日志路径脱敏，保留 Win32 错误码。缺少首选字体时使用系统消息框字体。
- 发版工作流使用自定义说明。新增文件共享、受控子进程加载、确认期间文件替换、重新扫描和会话恢复等回归测试。
- 支持手动接管和可选启动器自动发现，按进程创建时间与 PID 区分会话。新增只读注册表识别，自动选择须通过双文件验证。
- 目标范围扩展到 1～1000 FPS，增加不可见时降帧、重新可见时恢复最新目标及退出后自动关闭选项。失焦或部分遮挡时保持目标。
- 显示设置支持显示器选择、窗口尺寸、无边框窗口与全屏、模式枚举、优先级和恢复记录。可向 Unity 请求启动时独占模式。官方游戏实际独占、桌面模式切换和真实启动器联动仍待实机确认。

## [1.0.1] - 2026-12-05

### 新增与安全强化 (Added & Security Hardening)
- **受控管理员启动与先验签后解析的双文件 Authenticode 校验（A1 / P0-1 / P0-2）**：保持 UAC `requireAdministrator` 清单以匹配游戏权限；启动前先对 `PetitPlanet.exe` 与同目录 `UnityPlayer.dll` **各自独立**执行 Windows Authenticode 校验（互不背书），仅在两文件均通过身份策略后才解析 PE32+ x64 结构与辅助 `FileVersionInfo`（绝不以版本资源作为信任依据）。国服官方包两者签名发布者均为 `miHoYo Co.,Ltd.`，`UnityPlayer.dll` 另兼容合法 Unity 原厂签名（`Unity Technologies ApS` / `Unity Technologies`）。每次调用 `WinVerifyTrust` 前执行 `kernel32!SetLastError(0)` 清零线程残留错误码，独立保存并按 4 级优先级分类 `HRESULT` 与 `LastError`（防止残留错误码导致无签名误判或污染成功结果）；修正 `WTD_CACHE_ONLY_URL_RETRIEVAL` 为官方值 `0x00001000` 并开启本地缓存整链吊销检查（`WTD_REVOKE_WHOLECHAIN` + `WTD_REVOCATION_CHECK_CHAIN_EXCLUDE_ROOT | WTD_CACHE_ONLY_URL_RETRIEVAL`，启动路径不联网拉取吊销列表；注：当本地缓存无可用吊销记录时 Windows `WinVerifyTrust` 仍可能直接返回成功，不必然产生 `RevocationUnknown`）。建立 9 类 `AuthenticodeTrustStatus` 枚举：摘要错误/篡改、已确认吊销、证书过期、信任链失败及未知 HRESULT 硬拒绝不可绕过；无签名、其他有效发布者与独立状态 `RevocationUnknown` 不自动信任，仅提供当次内存确认（绝不绕过 PE/RVA/内存边界校验）。
- **防重复启动、进程退出精确判定与身份防降级（C1/C2/C3 / P0-3 / P1-1）**：进程枚举失败时明确中止启动（不再静默放行）；引入 `ProcessCheckStatus` 严格区分 `WAIT_OBJECT_0`（已退出）、`WAIT_TIMEOUT`（运行中）与 `WAIT_FAILED`（检查失败，停写且绝不误触发 `GameExited`）；`GetProcessTimes` 获取 `StartTimeUtc` 失败时立即拒绝任何内存读写并优先保留原始进程句柄追踪退出，禁止退化为仅凭 PID 判定；`CreateProcessW` 后会话构造完整包入 `try/catch` 回滚；旧会话锁外派发退出事件前二次核对会话序号。
- **便携优先与配置备份脱敏保护（B1 / P1-6）**：继续优先使用同目录 `<ExeDir>\config.ini`（同卷 `File.Replace` 替换，跨卷采用非原子先备份后复制回退，恢复失败时严格保留 `.bak` 并回报脱敏路径；`AppConfig` 面向用户的错误与备份路径提示复用 `DiagLogger.RedactSensitivePaths` 统一脱敏 `%USERPROFILE%`、`Users` 目录及非用户本地盘符目录，且不影响实际文件 I/O 路径），只读目录自动安全回退并单向非覆盖迁移至 `%LOCALAPPDATA%\PetitPlanetFpsUnlocker\config.ini`。
- **本地诊断日志与版本元数据（R7）**：新增线程安全的本地诊断日志（`%LOCALAPPDATA%\PetitPlanetFpsUnlocker\diagnostics.log`，256 KB 滚动轮转，脱敏 `%USERPROFILE%`、`Users` 目录及本地盘符目录路径，不记录 `LaunchArgs` 且无网络功能）；新增 `AssemblyInfo` 版本元数据（`1.0.1.0`）及长状态文本 `AutoEllipsis` + `ToolTip` 悬浮提示；删除仓库根目录旧版 `PetitPlanetFpsUnlocker.exe`。

### 修复 (Fixed)
- **P0 修复**：修复 `FpsUnlockerEngine.ResolveFpsRva` 中 `.data` 区段、文件偏移与初始值 `-1` 校验在未命中条件时被跳过并错误返回 `true` 的严重缺陷；补齐 PE32+（`Machine == 0x8664`、`Magic == 0x020B`）、节数上限（`<= 96`）、重复 `.text`/`.data` 节拒绝、`.data` 虚拟边界校验及零溢出边界计算，并增加 `2022.3.43f1` 已验证 Unity 版本标识与提示。
- **P0 修复**：为特征码扫描补齐唯一性校验（`FindUniquePattern`），存在多处匹配时拒绝自动选择首个匹配项。
- **P0 修复**：运行时每个监控周期重新校验已加载 `UnityPlayer.dll` 的模块基址与大小，并在首次加载时将其 `SizeOfImage` 与磁盘 PE `OptionalHeader.SizeOfImage` 交叉核验（不一致即停止写入）；遇到 `ERROR_INVALID_HANDLE` 或 `WAIT_FAILED` 停止读写且不误报游戏退出；分离读/写/异常值错误计数，避免错误写入或误报成功。
- **P1 修复**：重构进程监控会话生命周期，引入会话 ID 隔离、`Join(3000)` 超时保护与工作线程 `finally` 独占资源释放，避免旧会话回调污染或提前释放句柄导致竞争与崩溃。
- **P1 修复**：`MainForm` 界面预览改为异步扫描 `UnityPlayer.dll` 并通过独立锁缓存（`DllScanCache`）避免重复扫描 33 MB 模块或阻塞引擎状态锁（启动时执行启动前复核）；FPS 滑块与数字输入改为 `400 ms` 防抖保存并在失焦/启动/关闭时立即落盘，统一 `Dispose(bool)` 释放顺序与 `BeginInvoke` 退出安全检查。
- **P1 修复**：修正 `CreateProcessW` 命令行参数为可变 `StringBuilder`，按 Windows `CommandLineToArgvW` 规则严格转义空格、引号与尾随反斜杠，并直接拒绝含 `\r`、`\n`、`\0` 或未闭合引号的启动参数。
- **P1 修复**：`AppConfig.Save` 改为同卷校验 + `File.Replace` 原子替换写入（仅在跨卷或平台不支持时先备份再安全回退），写入失败时完整保留原有 `config.ini` 并清理临时文件；读取损坏配置时保留其余有效项并给出恢复提示。

### 安全与工程改进 (Security & Engineering)
- 强化 `.github/workflows/build.yml`：全部第三方 Action 固定为完整 commit SHA 与版本注释，配置工作流 `concurrency` 防并发竞态，默认 `contents: read`（仅 `release` Job 授予 `contents: write`），构建产物校验非空后自动生成并上传 `PetitPlanetFpsUnlocker.exe.sha256` 校验文件，发布前校验哈希一致性并防止覆盖已有 Release。
- 扩充零依赖离线自动化测试套件（`tests/SelfTests.cs` 与 `scripts/test.ps1`）至 **56 项离线自检**（含 4 项真实 Windows API 离线测试与 52 项单元/Mock 测试，覆盖 PE32/非 AMD64/重复节/边界 fuzzing、`WinVerifyTrust` 调用前 `SetLastError(0)` 清零与 4 级分类优先级、先验签后 PE/FVI 调用顺序、会话隔离与 `Join` 超时句柄保护、`WAIT_FAILED` 与 `GetProcessTimes` 身份防降级、`AppConfig` 原子替换/备份恢复与面向用户路径脱敏、只读迁移及命令行注入防护等场景；不包含真实游戏运行期内存写入实测）。
- 新增 `.gitattributes` 统一源码与脚本换行规范，并更新中英文 README、Release 说明中的 `v1.0.1` 能力说明与 SHA256 校验指南。

## [1.0.0] - 2026-12-04

### 新增 (Added)
- 基于 Windows 原生 WinForms（.NET Framework 4.8）的独立 x64 图形界面工具，零额外运行时依赖。
- 通过扫描本地 `UnityPlayer.dll` `.text` 段特征码动态定位 Unity `Application.targetFrameRate` RVA，并校验 `.data` 段初始值为 `-1` 后再应用写入（实测适配 Unity `2022.3.43f1`）。
- 支持 `30 ~ 360 FPS` 自由滑动/输入以及 `60 / 90 / 120 / 144 / 165 / 240` 一键预设，游戏运行中也可实时调整帧率。
- 支持记住游戏路径、目标帧率、可选启动参数与托盘偏好（持久化至同目录 `config.ini`）。
- 支持启动游戏后自动最小化到系统托盘、点关闭隐藏到托盘，以及右键托盘快捷切换帧率。
- 提供 `scripts/build.ps1` 一键编译脚本与 GitHub Actions 自动构建工作流。
