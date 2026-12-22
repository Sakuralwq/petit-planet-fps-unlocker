# 贡献指南 (Contributing)

感谢你关注并愿意参与 **PetitPlanetFpsUnlocker** 的开发与维护！无论是提交 Bug 反馈、建议新功能，还是直接提交 Pull Request，我们都非常欢迎。

## 1. 开发环境搭建

在 Windows x64 使用 Git 和 PowerShell 7。Lite 与共享测试使用 .NET Framework 4.8 的 x64 编译器，构建 WinUI 项目还需要 .NET 10 SDK 和项目锁定的 NuGet 依赖。

```powershell
git clone https://github.com/Sakuralwq/petit-planet-fps-unlocker.git
cd petit-planet-fps-unlocker
./scripts/package.ps1 -Product ./dist/candidate -Iscc $env:ISCC
./scripts/test-all.ps1
```

选择新输出目录，保留原有验收文件。只构建 Lite 可运行 ./scripts/build.ps1，默认生成 dist/PetitPlanetFpsUnlocker-Lite.exe。完整测试使用 ./scripts/test-all.ps1，须在授权的隔离环境执行。日志读取测试可单独运行 dotnet run --project qa/LogTests.csproj。

附加配置契约测试可在仓库根目录运行。使用独立临时目录，避免测试间共享状态。

```powershell
$work = New-Item -ItemType Directory -Path (Join-Path $env:TEMP ([guid]::NewGuid().ToString()))
$oldTemp, $oldTmp = $env:TEMP, $env:TMP
try {
    $env:TEMP = $env:TMP = $work.FullName
    $sources = Get-ChildItem src/*.cs -File | Where-Object Name -ne 'Program.cs'
    & "$env:WINDIR/Microsoft.NET/Framework64/v4.0.30319/csc.exe" /platform:x64 "/out:$work/contracts.exe" (Resolve-Path qa/Contracts.cs).Path (Resolve-Path qa/LanguageTests.cs).Path $sources.FullName
    if ($LASTEXITCODE) { throw 'Compilation failed' }
    & "$work/contracts.exe" --offline-ui-test
    if ($LASTEXITCODE) { throw 'Contract check failed' }
} finally {
    $env:TEMP, $env:TMP = $oldTemp, $oldTmp
}
```

## 2. 目录结构

```text
├── src/
│   ├── Program.cs             # 程序入口、单实例互斥锁与未捕获异常兜底
│   ├── MainForm.cs            # 主窗口界面与系统托盘交互
│   ├── FpsUnlockerEngine.cs   # PE 特征码严格扫描、游戏进程启动与帧率同步
│   ├── AppConfig.cs           # config.ini 原子读写与默认配置恢复
│   ├── LaunchFiles.cs         # 启动文件句柄、身份比对与加载映像核对
│   ├── DiagLogger.cs          # 本地诊断日志与路径脱敏
│   ├── AssemblyInfo.cs        # 程序集版本和产品信息
│   ├── NativeMethods.cs       # Win32 API P/Invoke 声明
│   └── app.manifest           # asInvoker 清单与高 DPI 适配
├── tests/
│   └── SelfTests.cs           # 自动化测试入口（PE 解析、边界与配置恢复）
├── scripts/
│   ├── build.ps1              # 一键编译脚本
│   └── test.ps1               # 一键运行自动化测试脚本
└── .github/                   # Issue/PR 模板与 手动 CI 构建配置
```

## 3. 代码风格与规范

- 遵循仓库根目录的 `.editorconfig`（UTF-8、4 空格缩进、LF 换行）。
- Lite 和共享代码须兼容 C# 5，WinUI 项目使用 .NET 10 SDK。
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

运行 pwsh -File scripts/build-standard.ps1 构建 x64 的 WinUI 项目。需要 .NET 10 SDK。锁文件固定 WinUI 3 投影与 Windows App Runtime 2.7.2 依赖。程序使用系统桌面运行时，请保留完整目录。UI 与受控回归分别记录。SessionCommands.cs 负责共享命令，WinUI 子目录不进入 Lite 编译列表。双版本打包使用 scripts/package.ps1。手动工作流不负责公开发布。

应用前端仅通过会话命令和 UI 状态投影管理业务操作。WindowsPlatform.cs 封装显示器和消息循环依赖。WinUI 项目还使用 WinForms 托盘和文件选择器。请保留程序清单中的 asInvoker。

隔离界面测试使用独立进程级 TEMP/TMP 和 --offline-ui-test，数据写入该临时目录下的 PP-UI-103。每组使用新根目录。只有测试共享配置和互斥时才让两版使用同一测试目录。不要把离线界面测试计入正式入口验证。完整回归包含宿主安装信息查询和同名进程发现，须先确认测试机隔离边界。

## 手动工作流

.github/workflows/build.yml 只接受 workflow_dispatch。经授权后在 Windows 托管环境打包、测试并再次验包，上传 ZIP、Lite EXE 和 SHA256SUMS.txt。推送与标签不会触发自动发布。

## 正式版发布核验

使用 package.ps1 在新目录生成发行制品。发布前请确认授权。

1. 审核源码、工作流和测试记录。仅在授权的隔离环境运行完整回归。验证构建与已验收产物分开保存。
2. 确认工作树干净，核对目标提交、标签和远程发布状态。校验目录中的 Setup、ZIP、Lite EXE 与 SHA256SUMS.txt。下列变量分别取自正式版本和独立验收记录。$sumHash 是 SHA256SUMS.txt 自身的小写 SHA256，$folder 仅含四份附件。

```powershell
./scripts/release-draft.ps1 -Product $folder -ExpectedHash $sumHash -VerifyOnly -IncludeSetup
# 取得发布授权且远端标签指向当前提交后创建草稿
./scripts/release-draft.ps1 -Tag $tag -Product $folder -ExpectedHash $sumHash -ExpectedLiteSize $liteBytes -ExpectedZipSize $zipBytes
```

3. 从草稿重新下载四个附件，逐一比对名称、大小和 SHA256。经授权公开后再次下载核验。不要覆盖已有标签或替换已发布文件。
