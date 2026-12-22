# 安装依赖清单

只用于主版 Setup，组件不打入应用、ZIP 和 Lite。最低系统 Windows 10 x64 build 19041。安装器通过 .NET Framework x64 临时探测器读取同源 runtimeconfig 并调用 hostfxr，以及应用自身的 Windows App Runtime Bootstrap。退出码 0 满足，10 缺失，11 不兼容，12 无法判断。探测失败先核对权限、运行库架构、DOTNET_ROOT_X64 / DOTNET_ROOT 覆盖和当前用户 AppX 注册状态，必要时手动修复后重试。探测器不保留在安装目录。

| 组件 | 条件与证据 | 可选下载文件 | SHA-256 与 Authenticode 签名主体 |
|---|---|---|---|
| .NET Runtime x64（安装器沿用含 Core 的 Desktop 安装包） | 主版 runtimeconfig 仅要求 Microsoft.NETCore.App 10.0.0（已移除 Microsoft.WindowsDesktop.App 依赖），按 x64 hostfxr 解析结果判断；当前缺依赖时经确认仍可能下载含 Core 的 Desktop Runtime 安装包 | [10.0.16，60025416 字节](https://builds.dotnet.microsoft.com/dotnet/WindowsDesktop/10.0.16/windowsdesktop-runtime-10.0.16-win-x64.exe) | CB64D47D25E65B95D9A33ACACABC8742BF432DB2CC687E0642765566FC3A3FD3，CN=.NET, O=Microsoft Corporation, L=Redmond, S=Washington, C=US |
| Windows App Runtime x64 | Microsoft.WindowsAppSDK.Foundation 2.7.2 的 MddBootstrapAutoInitializer.cs 采用 Runtime.Version.UInt64。对应 Runtime 2.7.2 的 WindowsAppSDK-VersionInfo.cs 指定 stable 0x00020007 和 0x0002000700020000，即 2.7.2.0。仅适用于此锁定构建，干净系统最低边界仍需实测 | [2.7.2，125485368 字节](https://download.microsoft.com/download/5ac018bb-e41f-46bc-a070-1d2b1672caf6/WindowsAppRuntimeInstall-x64.exe) | 868F590FB7C3D714F00DE4131B2C2B7108147FE3F52E4C6CB00A343918305F4F，CN=Microsoft Corporation, O=Microsoft Corporation, L=Redmond, S=Washington, C=US |

构建准备时从 [.NET 发布元数据](https://builds.dotnet.microsoft.com/dotnet/release-metadata/10.0/releases.json) 核对首项 SHA-512，经 [Windows App SDK 官方下载表](https://learn.microsoft.com/windows/apps/windows-app-sdk/downloads) 的 2.7.2 x64 链接取得第二项固定地址。两份文件本机 Get-AuthenticodeSignature 均为 Valid。用户确认后单独处理缺失或不兼容项，下载校验后再次锁文件检查 SHA-256、WinVerifyTrust 与主体。[.NET 安装选项](https://learn.microsoft.com/dotnet/core/install/windows) 使用 /install /quiet /norestart 并请求 UAC，[Windows App SDK 安装选项](https://learn.microsoft.com/windows/apps/windows-app-sdk/deploy-unpackaged-apps) 使用 --quiet。仅 0 后复检通过才继续。3010、1641 停止并提示重启，超时或其他错误停止，禁止自动重启。更新版本时应同步核对 RuntimeCheck.cs、安装脚本、签名及摘要。

应用与便携版共享配置和日志，无安装专用个人数据可供清理，卸载保留共享数据及运行库。处于托盘时先退出工具。安装脚本拒绝非空新目录、游戏目录、降级和迁移式覆盖，使用固定 AppId。升级前建议保留旧安装程序，以便失败后复装。故障回滚与干净系统依赖矩阵以验收报告为准。

## 编译器与翻译

本轮使用 [Inno Setup 6.7.4](https://jrsoftware.org/isdl.php) 便携编译器。英语、日语及韩语用其自带资源。简体和繁体采用 [Inno Setup 官方语言目录](https://github.com/jrsoftware/issrc/tree/is-7_1_1/Files/Languages) 的 6.5.0+ 语言文件，保留作者署名及 Languages/LICENSE.txt。编译器不进入应用载荷。构建调用见 scripts/package.ps1。
