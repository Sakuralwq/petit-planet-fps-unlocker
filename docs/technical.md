# 工作原理与本地构建

[项目首页](../README.md) · [文档目录](README.md) · [English](technical.en.md)

[启动校验](#checks) · [构建与验包](#build) · [贡献指南](../CONTRIBUTING.md)

<a id="checks"></a>

## 启动前检查什么？

工具分别验证 `PetitPlanet.exe` 和同目录 `UnityPlayer.dll` 的 Authenticode 签名。单开时，发现已有游戏进程或无法枚举进程时，工具会阻止重复启动。

| 校验结果 | 处理方式 |
| --- | --- |
| 有效签名且发布者符合预期 | 继续检查文件结构。国服预期发布者为 `miHoYo Co.,Ltd.`，Unity 模块也接受 `Unity Technologies ApS` 或 `Unity Technologies` |
| 无签名、其他有效发布者或 `RevocationUnknown` | 提示用户确认，确认只对本次启动有效 |
| 摘要不符、证书已吊销或过期、信任链失败、校验出错 | 停止启动 |

吊销检查使用本地缓存（`WTD_CACHE_ONLY_URL_RETRIEVAL`）。缺少缓存记录时，`WinVerifyTrust` 仍可能返回成功，因此结果有时无法反映最新吊销状态。

## 运行时如何校验？

界面异步预览扫描结果。启动时重新检查已验签的 DLL，核对 PE32+ x64 结构、匹配唯一性、`.data` 文件边界和初始值 `-1`。运行期间核对进程创建时间、等待状态和模块 `SizeOfImage`。无法确认身份或边界时停止写入。参见[监控中断](faq.md#monitor)。

两版启动时加载内置帧率代理，在游戏进程内维持目标帧率，停止管理时核验并恢复原值。工具与代理通过本地命名管道通信并校验进程身份，临时重连后重新建立代理会话；关闭代理后使用进程外监控。

<a id="build"></a>

## 构建与验包

在 Windows x64 上准备 PowerShell 7、Rust stable（`x86_64-pc-windows-msvc`）、MSVC Build Tools、Windows 11 SDK、.NET Framework 4.8 编译器与 .NET 10 SDK。将 `ISCC` 指向 Inno Setup 6.7.4 的 `ISCC.exe`。

从仓库根目录运行以下命令。每次打包请选择新目录，验包时使用同一路径。

```powershell
./scripts/package.ps1 -Product ./dist/release -Iscc $env:ISCC
./scripts/release-draft.ps1 -Product ./dist/release -VerifyOnly -IncludeSetup
```

安装包和 ZIP 共用同一份只读载荷，打包时逐文件比对摘要。标准版包含 `petit_planet_core.dll`、`PetitPlanetFpsAgent.dll`、`PetitPlanetHudAgent.dll` 和 `PetitPlanetMultiAgent.dll`，Lite 内嵌压缩帧率代理，仍提供单文件程序。

- **查看清单** · 打包时加 `-KeepWork`，在临时构建目录查看 `Payload.csv`。
- **仅打包便携版** · 手动工作流使用 `-PortableOnly` 生成 ZIP、Lite 和校验清单。验包时省略 `-IncludeSetup`。
- **完整回归** · 在获准的隔离环境中运行 `./scripts/test-all.ps1`。提交前请阅读[贡献指南](../CONTRIBUTING.md)。
- **ZIP 压缩** · 可选的 `-DenseZip` 参数需要在打包时使用 Python 和 zopfli。
