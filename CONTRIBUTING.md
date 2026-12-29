# 贡献指南 (Contributing)

感谢你关注并愿意参与 **PetitPlanetFpsUnlocker** 的开发与维护！无论是提交 Bug 反馈、建议新功能，还是直接提交 Pull Request，我们都非常欢迎。

## 1. 开发环境搭建

在 Windows x64 使用 Git、PowerShell 7 与 Rust stable 工具链（Edition 2024，`x86_64-pc-windows-msvc`，MSVC Build Tools 与 Windows 11 SDK，含 `rustfmt` 与 `clippy`）。构建标准版（WinUI 3）还需要 .NET 10 SDK 和项目锁定的 NuGet 依赖；构建安装器需要 Inno Setup 6.7.4（`ISCC.exe`）和 .NET Framework x64 编译器。

```powershell
git clone https://github.com/Sakuralwq/petit-planet-fps-unlocker.git
cd petit-planet-fps-unlocker
./scripts/package.ps1 -Product ./dist/candidate -Iscc $env:ISCC
./scripts/test-all.ps1
```

选择新输出目录，保留原有验收文件。只构建纯原生 Lite 可运行 `./scripts/build.ps1`，默认生成 `dist/PetitPlanetFpsUnlocker-Lite.exe`。只运行 Rust 工作区检查与单测可运行 `./scripts/test.ps1`。完整测试使用 `./scripts/test-all.ps1`（涵盖 `cargo fmt`、`cargo clippy`、`pp-core --no-default-features` 检查、Rust 单元/集成测试以及 `LogTests`、`Win32Tests`、`AbiInteropTests`），须在隔离环境执行。

## 2. 目录结构

```text
├── crates/
│   ├── pp-core/               # 纯 Rust 核心业务逻辑（支持 no_std + alloc）：配置、PE32+ 扫描、验签分类、遮挡、脱敏、HUD 协议
│   ├── pp-win32/              # Win32 平台实现（仅依赖 windows-sys）：CNG SHA-256、WinVerifyTrust、进程/模块校验、显示与恢复日志、引擎与主版 HUD 客户端
│   ├── pp-ffi/                # 稳定 C ABI 动态库（petit_planet_core.dll），供 WinUI 3 标准版调用
│   ├── pp-hud-agent/          # 标准版专属 HUD 模块（PetitPlanetHudAgent.dll，绝不编入 Lite）
│   ├── pp-multi-host/         # 标准版多开设置与启动管理
│   ├── pp-multi-agent/        # 标准版多开组件（PetitPlanetMultiAgent.dll）
│   └── pp-lite/               # 纯 Rust + windows-sys 原生 Win32 Lite 单文件前端
├── include/
│   └── petit_planet_core.h    # C ABI 契约头文件（PP_ABI_VERSION = 2）
├── src/
│   ├── WinUI/                 # WinUI 3 标准版前端及薄 P/Invoke 适配层（NativeCore.cs 等）
│   ├── AssemblyInfo.cs        # 程序集版本与产品信息
│   └── app.manifest           # asInvoker 清单与高 DPI 适配
├── qa/                        # C# <-> Rust ABI 互操作、日志脱敏与 Win32 自动化测试
├── scripts/                   # 构建、测试、打包与发行校验脚本
└── .github/                   # Issue/PR 模板与手动 CI 构建配置
```

## 3. 代码风格与规范

- 遵循仓库根目录的 `.editorconfig`（UTF-8、4 空格缩进、LF 换行），Rust 代码必须通过 `cargo fmt --all -- --check` 与 `cargo clippy --workspace --all-targets -- -D warnings`。
- 严格控制 `unsafe` 与第三方依赖；非 UI 业务逻辑全部收敛在 Rust 共享核心，禁止维护双引擎或重复实现。
- 请勿在代码中硬编码任何个人本机路径、账号信息、固定游戏 RVA 偏移或第三方非开源代码。

## 4. 兼容性反馈

遇到不匹配或签名不唯一时停止操作。提供脱敏后的版本、错误码和最短复现步骤。不要提交游戏文件、账号信息、完整配置或原始日志。保留现有身份、签名、唯一性及边界检查。

## 5. 分支与提交规范

- 从主分支切出功能或修复分支，命名建议：`feat/xxx`、`fix/xxx`、`docs/xxx`。
- 提交信息请遵循 [Conventional Commits](https://www.conventionalcommits.org/zh-hans/) 规范：
  - `feat: 添加开机自启动选项`
  - `fix: 修复高 DPI 缩放下按钮文字裁切问题`
  - `docs: 补充常见问题中的垂直同步配置说明`
  - `chore: 更新 GitHub Actions 构建配置`

## 6. Pull Request 流程

1. Fork 本仓库并创建你的开发分支。
2. 在符合条件的本地环境验证对应构建与测试，列出未运行项和失败原因。
3. 确认 `git status` 中未包含 `config.ini`、`*.exe` 等本地产物或个人路径。
4. 提交 PR 并按模板填写变更说明与测试结果，等待维护者审查和构建、测试通过后合并。

## 双前端

运行 `pwsh -File scripts/build-standard.ps1` 构建 x64 的 WinUI 3 标准版（正式打包时使用 `-RequireHudAgent`，包含 `petit_planet_core.dll`、`PetitPlanetHudAgent.dll` 和 `PetitPlanetMultiAgent.dll`）；运行 `pwsh -File scripts/build.ps1` 构建纯原生 Rust + Win32 Lite 单文件。WinUI 3 锁文件固定 WinUI 3 投影与 Windows App Runtime 2.7.2 依赖。程序使用系统桌面运行时，请保留完整目录。双版本打包使用 `scripts/package.ps1`。手动工作流不负责公开发布。

标准版前端仅通过 `NativeCore.cs` 薄 P/Invoke 适配层（`SafeHandle` + `DefaultDllImportSearchPaths`）调用 Rust 共享核心；Lite 直接静态链接 `pp-core` 与 `pp-win32`（不启用 `hud` feature），无 .NET / WinForms 依赖。请保留两版清单中的 `asInvoker`。

隔离界面测试使用独立进程级 TEMP/TMP 和 --offline-ui-test，数据写入该临时目录下的 PP-UI-103。每组使用新根目录。只有测试共享配置和互斥时才让两版使用同一测试目录。不要把离线界面测试计入正式入口验证。完整回归包含宿主安装信息查询和同名进程发现，须先确认测试机隔离边界。

## 手动工作流

.github/workflows/build.yml 只接受 workflow_dispatch。经授权后在 Windows 托管环境打包、测试并再次验包，上传 ZIP、Lite EXE 和 SHA256SUMS.txt。推送与标签不会触发自动发布。

## 正式版发布核验

使用 package.ps1 在新目录生成发行制品。正式便携包使用 `-DenseZip`，需要 Python 3.12 和 zopfli 0.4.3。发布前请确认授权。

1. 审核源码、工作流和测试记录。仅在授权的隔离环境运行完整回归。验证构建与已验收产物分开保存。
2. 确认工作树干净，核对目标提交、标签和远程发布状态。校验目录中的 Setup、ZIP、Lite EXE 与 SHA256SUMS.txt。下列变量分别取自正式版本和独立验收记录。$sumHash 是 SHA256SUMS.txt 自身的小写 SHA256，$folder 仅含四份附件。

```powershell
./scripts/release-draft.ps1 -Product $folder -ExpectedHash $sumHash -VerifyOnly -IncludeSetup
# 取得发布授权且远端标签指向当前提交后创建草稿
./scripts/release-draft.ps1 -Tag $tag -Product $folder -ExpectedHash $sumHash -ExpectedLiteSize $liteBytes -ExpectedZipSize $zipBytes
```

3. 从草稿重新下载四个附件，逐一比对名称、大小和 SHA256。经授权公开后再次下载核验。不要覆盖已有标签或替换已发布文件。
