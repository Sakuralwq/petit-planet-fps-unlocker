# 贡献指南 (Contributing)

感谢你关注并愿意参与 **PetitPlanetFpsUnlocker** 的开发与维护！无论是提交 Bug 反馈、建议新功能，还是直接提交 Pull Request，我们都非常欢迎。

## 1. 开发环境搭建

本项目刻意保持**零第三方依赖**，直接利用 Windows 10/11 系统自带的 64 位 `.NET Framework 4.8` 编译器（`csc.exe`）构建与测试，无需安装 Visual Studio 或额外的 .NET SDK。

- **操作系统**：Windows 10 / Windows 11（64 位）
- **工具**：PowerShell 5.1+（系统自带）、Git、任意文本编辑器（推荐 VS Code）

### 本地编译与测试

```powershell
git clone https://github.com/Sakuralwq/petit-planet-fps-unlocker.git
cd petit-planet-fps-unlocker
powershell -ExecutionPolicy Bypass -File .\scripts\build.ps1
powershell -ExecutionPolicy Bypass -File .\scripts\test.ps1
```

编译产物默认输出在 `dist\PetitPlanetFpsUnlocker.exe`（已在 `.gitignore` 中排除）。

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
│   └── app.manifest           # UAC 管理员清单与高 DPI 适配
├── tests/
│   └── SelfTests.cs           # 零依赖离线单元测试（PE 解析、边界与配置恢复）
├── scripts/
│   ├── build.ps1              # 一键编译脚本
│   └── test.ps1               # 一键运行自动化测试脚本
└── .github/                   # Issue/PR 模板与 手动 CI 构建配置
```

## 3. 代码风格与规范

- 遵循仓库根目录的 `.editorconfig`（UTF-8、4 空格缩进、LF 换行）。
- 由于使用系统自带的 `.NET Framework 4.8 csc.exe` 编译，请保持源码兼容 **C# 5.0 语法**（例如：避免使用 C# 6+ 的字符串插值 `$"..."` 或自动属性初始化器 `= ...`），确保所有人都能零依赖一键编译通过。
- 请勿在代码中硬编码任何个人本机路径、账号信息、固定游戏 RVA 偏移或第三方非开源代码。

## 4. 游戏引擎更新后如何适配特征码

如果游戏大版本更新后提示「未匹配到帧率特征码」或「签名不唯一」，通常是因为 `UnityPlayer.dll` 升级了 Unity 版本导致汇编特征变化：

1. 分析新版本 `UnityPlayer.dll` 中 `Application.targetFrameRate` 的引用指令序列（可通过初始值为 `-1` 且被 `1.0f / targetFrameRate` 计算引用的全局变量快速确认）。
2. 更新 `src/FpsUnlockerEngine.cs` 中的 `PrimaryPattern`（保持唯一性校验、`.data` 原始文件边界校验及 `-1` 初始值校验，不得硬编码静态 RVA）。
3. 运行 `.\scripts\build.ps1` 与 `.\scripts\test.ps1`，并在本地游戏环境中确认生效后提交 PR，说明适配的 Unity 版本号。

## 5. 分支与提交规范

- 从主分支切出功能或修复分支，命名建议：`feat/xxx`、`fix/xxx`、`docs/xxx`。
- 提交信息请遵循 [Conventional Commits](https://www.conventionalcommits.org/zh-hans/) 规范：
  - `feat: 添加开机自启动选项`
  - `fix: 修复高 DPI 缩放下按钮文字裁切问题`
  - `docs: 补充常见问题中的垂直同步配置说明`
  - `chore: 更新 GitHub Actions 构建配置`

## 6. Pull Request 流程

1. Fork 本仓库并创建你的开发分支。
2. 完成修改后，在本地运行 `.\scripts\build.ps1` 和 `.\scripts\test.ps1` 确认编译与自动化测试全部通过。
3. 确认 `git status` 中未包含 `config.ini`、`*.exe` 等本地产物或个人路径。
4. 提交 PR 并按模板填写变更说明与测试结果，等待维护者审查和构建、测试通过后合并。

## 发布核验

1. 审核目标提交及工作流。仅在本地运行经审核的源码。执行 `pwsh -File scripts/build.ps1` 和 `pwsh -File scripts/test.ps1`，保留日志并确认全部通过。验证构建与已验收文件分目录保存。Actions 仅允许在获得托管执行授权后手动触发，只有只读构建验证，无发布权限。禁止在个人 Runner 执行不受信任的 PR。
2. 复核源码快照、版本、已验收 EXE 的大小和独立记录的 SHA256。确认远程没有同名标签或 Release，获得授权后推送提交和对应标签。
3. 在干净工作树运行 `pwsh -File scripts/release-draft.ps1 -Tag $tag -Product $folder -ExpectedHash $hash -ExpectedSize $bytes`，参数使用验收记录。脚本仅上传 EXE 和校验文件并创建草稿。查询失败或同名版本存在时停止，不覆盖。
4. 将草稿附件下载到空目录，核对两项文件名、大小、SHA256、版本及标签指向。确认无误并取得发布授权后，使用 `gh release edit $tag --draft=false` 公开，再次下载并核验。任何异常均停止并报告。
