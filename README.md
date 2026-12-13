# 星布谷地帧率解锁工具 (PetitPlanet FPS Unlocker)

<p align="center">
  <strong>简体中文</strong> | <a href="README.en.md">English</a>
</p>

一款**免费开源（MIT License）**、轻量零依赖的 Windows PC 小工具（当前版本：**`v1.0.2`**），用于解锁《星布谷地》（Petit Planet）PC 端的默认帧率上限，支持 `1 ~ 1000 FPS` 自由调节、游戏运行中实时切换与系统托盘常驻。

## 功能特性

- **免费开源，零依赖**：单文件 x64 程序（内嵌 `1.0.2` 版本元数据），直接基于 Windows 10/11 自带的 .NET Framework 4.8 运行，无需安装额外运行时。
- **实时调节帧率**：支持 `1 ~ 1000 FPS` 滑块、数字输入与 `30 / 60 / 90 / 120 / 144 / 165 / 240 / 360 / 480 / 600 / 1000` 一键预设，**游戏运行中也可实时调整**。
- **受控提权与先验签后解析的双文件安全校验（Authenticode 为主，PE32+ 结构校验次之，版本资源仅作辅助）**：保持 UAC 管理员权限以匹配游戏进程，启动前先对规范化本地路径的 `PetitPlanet.exe` 与同目录 `UnityPlayer.dll` **各自独立**执行 Windows Authenticode 数字签名校验（互不背书），仅在两文件均通过身份策略后才进入 PE32+ x64 解析、版本资源读取与特征码扫描。自动放行以有效预期发布者身份为准（当前本机国服官方包中两者签名发布者均为 `miHoYo Co.,Ltd.`，`UnityPlayer.dll` 另允许合法的 Unity 原厂发布者签名 `Unity Technologies ApS` / `Unity Technologies`）。吊销检查使用本地缓存模式（`WTD_CACHE_ONLY_URL_RETRIEVAL = 0x00001000`），启动路径不联网拉取整链吊销信息；需注意当本地缓存缺少可用吊销记录时，Windows `WinVerifyTrust` 仍可能直接返回成功，而不必然产生 `RevocationUnknown`（本地缓存检查不等同于实时在线吊销验证）。文件被篡改、摘要错误、已确认吊销、证书过期、信任链失败或校验错误一律硬拒绝且不可由用户确认绕过；无签名、其他有效发布者以及独立状态 `RevocationUnknown`（既不代表已吊销，也不代表已通过吊销验证）均不自动信任，仅在明确提示后提供**当次内存确认**（且绝不绕过后续 PE/RVA/内存边界校验）。同时在检测到游戏已运行或无法枚举进程时阻止重复启动。
- **便携优先与只读目录回退**：默认使用同目录 `<ExeDir>\config.ini` 保存设置（同卷使用 `File.Replace` 替换，跨卷/不支持环境采用先备份后复制的非原子回退，恢复失败时严格保留 `.bak` 并以脱敏路径提示用户；面向用户的错误提示均对 `%USERPROFILE%`、`Users` 目录及本地盘符目录脱敏；支持 400 ms 防抖落盘）；若程序所在目录只读，则自动安全回退（并按需单向非覆盖迁移）至 `%LOCALAPPDATA%\PetitPlanetFpsUnlocker\config.ini`。
- **系统托盘常驻**：支持启动游戏后自动最小化到托盘、关闭窗口时隐藏到托盘，右键托盘图标即可快捷切换帧率或退出程序。
- **严格特征码校验与运行时边界保护**：界面预览异步扫描本地 `UnityPlayer.dll`；当前开发版在启动时从已验签的 DLL 句柄重新扫描，仅在 PE32+ x64 结构有效、特征码**唯一匹配**、目标地址严格位于 `.data` 原始文件范围内且初始值为 `-1` 时才允许执行；运行时交叉核验模块 `SizeOfImage` 与磁盘 PE 一致性、严格区分 `WAIT_OBJECT_0`/`WAIT_TIMEOUT`/`WAIT_FAILED` 并要求 `GetProcessTimes` 身份校验通过，任何状态不确定即立即停止写入。
- **本地诊断日志**：自动将诊断信息记录至 `%LOCALAPPDATA%\PetitPlanetFpsUnlocker\diagnostics.log`（256 KB 自动轮转，脱敏 `%USERPROFILE%`、`Users` 目录及本地盘符目录路径，不记录原始 `LaunchArgs` 启动参数，绝不联网上传）。

## 运行前提与适用范围

- **适用平台**：Windows 10 / Windows 11（64 位），系统自带 `.NET Framework 4.8`。
- **运行权限**：程序清单配置为受控的 `requireAdministrator`（`PetitPlanet.exe` 本身要求管理员权限，工具需同等权限以启动并读写其帧率参数，并在启动前严格校验目标可执行文件身份）。
- **已适配范围**：当前动态特征码针对 **Unity `2022.3.43f1`** 版本的 `UnityPlayer.dll` 完成离线解析验证；若后续游戏大版本升级引擎导致特征码变化，工具将主动拒绝写入并提示更新，**不承诺兼容未经测试的未来游戏版本**。

## 开发版使用说明

- 选择「重新识别路径」可从启动器注册表、App Paths 和卸载记录查找安装目录。程序验证 EXE、同目录 DLL 和特征码后才保存自动识别结果。识别失败时可手动浏览。
- 已在运行的游戏可通过「接管已运行游戏」管理。「自动接管」默认关闭，开启后每秒检查一次当前会话。多实例需先关闭多余进程。父进程仍可核实时会检查启动器路径、创建时间与签名；父进程已退出时仍要求注册表安装位置和双文件验证通过。停止管理只结束本工具的会话。自动接管仍会等待新进程，当前进程可手动再次接管。
- 「显示与自动化」可设置显示器、窗口、无边框窗口或无边框全屏，以及受支持的宽、高和刷新率。窗口自动居中并限制在工作区内。勾选临时切换系统显示模式才会调用 Windows 切换桌面模式。独占全屏仅在启动时向 Unity 发送参数，接管时请先选择其他模式。实际 DXGI 独占状态待实机确认。
- 进程优先级默认保持原样（配置值 0）。只有明确选择低于正常或高于正常时才请求可选权限。失败时保留帧率监控。窗口、桌面与优先级调整前先保存恢复记录。停止管理、游戏退出或监控异常会尝试恢复。异常退出后，下次启动会核实旧进程已退出并比对当前显示模式。若目标屏幕断开、模式已被改动或恢复失败，程序会保留恢复记录并提示。
- 游戏不可见时降帧默认关闭。启用后，最小化、隐藏、完全离屏或确认完全遮挡时限制为目标与后台上限（默认 30 FPS）中较低者。只要仍有部分可见，即使失焦，也保持目标。重新可见时恢复最新目标。复杂透明、圆角或系统合成窗口无法判定时保守保持目标。显示与自动化设置在下次启动或接管时应用，目标 FPS 可实时修改。可选游戏退出并完成清理后自动关闭解锁器。

### 验证范围

自行启动时先持锁，再创建进程。接管从接管时开始保护文件，无法追溯启动前状态。两条路径核对 PID 与创建时间、同卷 NT 路径及短名、MEM_IMAGE、映像头、节表、映像大小和可比代码。代码比对处理 x64 重定位，排除加载器填充的 IAT 和动态转发跳板节 fothk。每轮复核模块和目标指令，每次写入后回读。FileId 用于磁盘对象和别名核验。远程核验无法直接取得原始映射的 FILE_OBJECT，也无法排除两次检查之间的改动。

## 安装方法

### 方式一：直接下载与 SHA256 校验（推荐）

1. 前往本仓库的 [Releases](https://github.com/Sakuralwq/petit-planet-fps-unlocker/releases) 页面下载最新版本的 `PetitPlanetFpsUnlocker.exe` 与对应的 `PetitPlanetFpsUnlocker.exe.sha256`。
2. 建议在运行前通过 PowerShell 校验文件完整性（确认与 `.sha256` 文件中的 64 位小写哈希完全一致）：

```powershell
(Get-FileHash .\PetitPlanetFpsUnlocker.exe -Algorithm SHA256).Hash.ToLowerInvariant()
Get-Content .\PetitPlanetFpsUnlocker.exe.sha256
```

3. 放在任意本地文件夹（或直接放入游戏安装目录即可自动识别 `PetitPlanet.exe`）。

### 方式二：从源码编译与运行测试

无需安装 Visual Studio 或额外 SDK，Windows 10/11 自带的 64 位编译器即可完成构建与离线自检：

```powershell
git clone https://github.com/Sakuralwq/petit-planet-fps-unlocker.git
cd petit-planet-fps-unlocker
powershell -ExecutionPolicy Bypass -File .\scripts\build.ps1
powershell -ExecutionPolicy Bypass -File .\scripts\test.ps1
```

构建产物位于 `dist\PetitPlanetFpsUnlocker.exe`。受控子进程测试覆盖真实扫描、写入和回读，用户实机验收确认部分可见时保持目标，完全遮挡后降帧，重新露出时快速恢复。[Issue #1](https://github.com/Sakuralwq/petit-planet-fps-unlocker/issues/1) 涉及的跨场景持续运行仍待确认。

## 使用方法

1. 双击运行 `PetitPlanetFpsUnlocker.exe`（程序会弹出 UAC 提示以受控管理员身份运行）。
2. 首次使用时点击 **「浏览...」** 选择本地游戏安装目录下的 `PetitPlanet.exe`（底部显示「特征码已就绪」即可；启动前工具会**先分别独立完成** `PetitPlanet.exe` 与同目录 `UnityPlayer.dll` 的 Windows Authenticode 验签，两者互不背书，通过身份策略后再执行 PE32+ 结构校验、辅助版本资源读取与特征码扫描；国服官方包中两者发布者均为 `miHoYo Co.,Ltd.`，`UnityPlayer.dll` 另兼容合法 Unity 原厂签名；若遇无签名、其他有效发布者或独立状态 `RevocationUnknown`，不会自动信任，仅弹出明确警告供单次确认，且确认绝不会绕过任何硬拒绝或 PE/特征码/内存边界校验）。
3. 拖动滑块、输入数值或点击预设按钮设置目标帧率（范围 `1 ~ 1000 FPS`，G-Sync/FreeSync 显示器建议设为「刷新率 - 3」）。
4. 通过主按钮自行启动游戏，或对已运行的游戏选择「接管已运行游戏」。
5. 进入游戏后，在 **设置 → 图像** 中**关闭垂直同步（VSync）**，即可让自定义帧率生效。

## 配置与诊断日志说明

程序采用**便携优先**的配置存储策略：默认读取和写入同目录下的 `<ExeDir>\config.ini`（UTF-8 编码）；如果所在目录不可写（例如只读文件夹），会自动回退到 `%LOCALAPPDATA%\PetitPlanetFpsUnlocker\config.ini`，并在目标配置尚不存在时安全迁移原有有效配置。即使个别配置行损坏，也会保留有效配置并自动恢复异常项为默认值：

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

## 常见问题 (FAQ)

### 1. 解锁后帧率还是停在 60 或显示器刷新率？
请检查以下两项：
- 游戏内 **设置 → 图像 → 垂直同步** 是否已**关闭**（Unity 在开启垂直同步时会忽略 `targetFrameRate`）。
- 工具是否已进入帧率监控。若先通过官方启动器打开游戏，请选择「接管已运行游戏」或打开自动接管，核对状态栏中的进程和目标帧率。

### 2. 关闭垂直同步后担心画面撕裂怎么办？
- **有 G-Sync / FreeSync 显示器**：游戏内关闭垂直同步 + 显卡控制面板开启 G-Sync/FreeSync + 本工具目标帧率设为「刷新率 - 3」（如 144Hz 设 `141`）。
- **普通显示器**：游戏内关闭垂直同步；若撕裂明显，可在 NVIDIA 控制面板 / AMD 驱动中单独为 `PetitPlanet.exe` 开启快速同步（Fast Sync）。

### 3. 为什么需要管理员权限？杀毒软件误报怎么办？
因为目标游戏 `PetitPlanet.exe` 本身需要管理员权限启动，工具也必须具备同等权限才能拉起进程并在内存中读写 Unity 的 `targetFrameRate` 数值。工具在启动前严格限定目标为规范化本地 `PetitPlanet.exe`，并先于任何 PE/版本解析独立验证 `PetitPlanet.exe`（预期 `miHoYo Co.,Ltd.`）与同目录 `UnityPlayer.dll`（预期 `miHoYo Co.,Ltd.` 或合法 Unity 原厂签名）的数字签名；由于涉及跨进程 `WriteProcessMemory`，部分杀毒软件可能会产生启发式误报。本项目完全免费开源且代码简短，你可以核对发布页的 `.sha256` 校验文件，或直接审阅 `src/` 下的全部源码并自行通过 `scripts/build.ps1` 编译。

### 4. 游戏版本更新后提示「未匹配到帧率特征码」或「签名不唯一」？
说明游戏更新了 `UnityPlayer.dll` 引擎版本，为防止误写其他内存区域，工具已主动中止操作。请前往 Issues 反馈新的 Unity 版本号（可附带脱敏后的 `%LOCALAPPDATA%\PetitPlanetFpsUnlocker\diagnostics.log` 片段），或参考 [CONTRIBUTING.md](CONTRIBUTING.md) 提交特征码适配 PR。

### 5. 监控出错后如何恢复？
监控出错后会停止写入。选择「重新监控当前游戏」可使用原进程句柄重新验证并尝试恢复。

## 参与贡献

欢迎通过 Issue 反馈问题、提出功能建议，或直接提交 Pull Request！详细开发与提交流程请查看 [贡献指南 (CONTRIBUTING.md)](CONTRIBUTING.md)。

## 许可证与免责声明

- 本项目基于 [MIT License](LICENSE) 免费开源。
- 本工具仅修改 Unity 引擎本地 `Application.targetFrameRate` 整数参数，不修改磁盘上的游戏文件，也不包含任何绕过安全保护机制的逻辑。
- 任何第三方辅助工具在联网游戏中均可能存在触发风控的风险，请自行评估并承担使用责任。
