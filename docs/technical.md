# 工作原理与构建

[« 返回首页](../README.md) · [English](technical.en.md)

- 切换版本前请从托盘退出当前工具。重复启动会提示并请求显示已有窗口。WinUI 3 界面按可用宽度调整布局，底栏始终保留会话操作。界面中的核验值表示上限，不能用于测量游戏渲染帧率。
- 六档为 60、90、120、240、360、480 FPS。输入 1～1000 的整数，按 Enter 或离开输入框确认，Esc 回到上次有效值。并排箭头每次调整 1 FPS，运行中仍可调帧。
- **先验签后解析的双文件安全校验（Authenticode 为主，PE32+ 结构校验次之，版本资源仅作辅助）**：启动前先对规范化本地路径的 `PetitPlanet.exe` 与同目录 `UnityPlayer.dll` **各自独立**执行 Windows Authenticode 数字签名校验（互不背书），仅在两文件均通过身份策略后才进入 PE32+ x64 解析、版本资源读取与特征码扫描。自动放行以有效预期发布者身份为准（国服预期发布者为 `miHoYo Co.,Ltd.`，`UnityPlayer.dll` 另允许合法的 Unity 原厂发布者签名 `Unity Technologies ApS` / `Unity Technologies`）。吊销检查使用本地缓存模式（`WTD_CACHE_ONLY_URL_RETRIEVAL = 0x00001000`），启动路径不联网拉取整链吊销信息；需注意当本地缓存缺少可用吊销记录时，Windows `WinVerifyTrust` 仍可能直接返回成功，而不必然产生 `RevocationUnknown`（本地缓存检查不等同于实时在线吊销验证）。文件被篡改、摘要错误、已确认吊销、证书过期、信任链失败或校验错误一律硬拒绝且不可由用户确认绕过；无签名、其他有效发布者以及独立状态 `RevocationUnknown`（既不代表已吊销，也不代表已通过吊销验证）均不自动信任，仅在明确提示后提供**当次内存确认**（且绝不绕过后续 PE/RVA/内存边界校验）。单开时，在检测到游戏已运行或无法枚举进程时阻止重复启动。
- **严格特征码校验与运行时边界保护**：界面预览异步扫描本地 `UnityPlayer.dll`；本版在启动时从已验签的 DLL 句柄重新扫描，仅在 PE32+ x64 结构有效、特征码**唯一匹配**、目标地址严格位于 `.data` 原始文件范围内且初始值为 `-1` 时才允许执行；运行时交叉核验模块 `SizeOfImage` 与磁盘 PE 一致性、严格区分 `WAIT_OBJECT_0`/`WAIT_TIMEOUT`/`WAIT_FAILED` 并要求 `GetProcessTimes` 身份校验通过，任何状态不确定即立即停止写入。

<a id="build"></a>

## 本地构建

将 ISCC 指向 Inno Setup 6.7.4 编译器。

使用 Windows x64、PowerShell 7、Rust stable（x86_64-pc-windows-msvc）、MSVC Build Tools、Windows SDK 和 .NET 10 SDK。安装器探测程序还需要 .NET Framework x64 编译器。输出到全新目录。完整测试只在获准的隔离环境运行。
```powershell
./scripts/package.ps1 -Product ./dist/release -Iscc $env:ISCC
./scripts/release-draft.ps1 -Product ./dist/release -VerifyOnly -IncludeSetup
./scripts/test-all.ps1
```

## 参与贡献

欢迎通过 Issue 反馈问题、提出功能建议，或直接提交 Pull Request！详细开发与提交流程请查看 [贡献指南 (CONTRIBUTING.md)](../CONTRIBUTING.md)。

## 打包与核验

请用 PowerShell 7，将环境变量 ISCC 指向 Inno Setup 6.7.4 的 ISCC.exe。本地脚本各构建一次主版与 Lite。主版安装包与便携包共用只读目录，打包时逐文件比对摘要。使用 -KeepWork 可在临时构建目录保留 Payload.csv。手动工作流仍用 -PortableOnly 验证两件便携产物。标准版包含 Rust 核心、游戏界面和多开组件。Lite 为 Rust 和 Win32 单文件，不包含游戏界面隐藏和多开功能。可选的 -DenseZip 参数需要在打包时使用 Python 和 zopfli。
