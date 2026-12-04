# 星布谷地帧率解锁工具 (PetitPlanet FPS Unlocker)

<p align="center">
  <strong>简体中文</strong> | <a href="README.en.md">English</a>
</p>

一款轻量、零依赖的 Windows 独立小工具，用于解锁《星布谷地》（Petit Planet）PC 端的默认帧率上限，支持 `30 ~ 360 FPS` 自由调节与系统托盘常驻。

## 功能特性

- **开箱即用，零依赖**：单文件原生 x64 程序（约 28 KB），直接基于 Windows 自带的 .NET Framework 4.8 运行，无需安装额外运行时。
- **实时调节帧率**：支持滑块、数字输入与 `60 / 90 / 120 / 144 / 165 / 240` 一键预设，**游戏运行中也可随时修改**。
- **一键启动与记忆路径**：自动将游戏路径、目标帧率与偏好保存在同目录 `config.ini` 中，下次打开一键启动。
- **系统托盘常驻**：支持启动游戏后自动最小化到托盘、关闭窗口时隐藏到托盘，右键托盘图标即可快捷切换帧率。
- **动态特征码扫描与安全校验**：启动前扫描本地 `UnityPlayer.dll` 动态解析 Unity `Application.targetFrameRate` 偏移，并校验其初始值为 `-1`，避免因版本差异误写内存。

## 界面一览

```text
+------------------------------------------------------------------+
|  星布谷地 帧率解锁工具                                       [_][X] |
+------------------------------------------------------------------+
|  游戏主程序路径（PetitPlanet.exe）：                               |
|  [ <你的游戏安装目录>\PetitPlanet.exe                ] [ 浏览... ] |
|                                                                  |
|  +-- 目标帧率设置（当前：120 FPS，游戏运行中可实时调整）----------+ |
|  |  |========O========================|    [ 120 v ]             | |
|  |  [60 FPS] [90 FPS] [120 FPS] [144 FPS] [165 FPS] [240 FPS]    | |
|  +---------------------------------------------------------------+ |
|  可选启动参数：[                                                ]  |
|  [v] 启动游戏后自动最小化到系统托盘    [v] 点关闭按钮时隐藏到托盘     |
|                                                                  |
|  [                 启动《星布谷地》并解锁帧率                     ] |
|                                                                  |
|  使用提示：请在游戏「设置 → 图像」中关闭垂直同步，并由本工具直接启动游戏。 |
|  状态：就绪                                                       |
|  引擎信息：Unity 2022.3.43f1 (0) | 特征码已就绪 (RVA: 0x1E01E60)   |
+------------------------------------------------------------------+
```

## 安装方法

### 方式一：直接下载（推荐）

1. 前往本仓库的 [Releases](https://github.com/Sakuralwq/petit-planet-fps-unlocker/releases) 页面下载最新版本的 `PetitPlanetFpsUnlocker.exe`。
2. 放在任意文件夹（或者直接放到游戏安装目录下即可自动识别 `PetitPlanet.exe`）。

### 方式二：从源码编译

无需安装 Visual Studio 或额外 SDK，Windows 10/11 系统自带的编译器即可完成构建：

```powershell
git clone https://github.com/Sakuralwq/petit-planet-fps-unlocker.git
cd petit-planet-fps-unlocker
powershell -ExecutionPolicy Bypass -File .\scripts\build.ps1
```

编译完成后，可执行文件位于 `dist\PetitPlanetFpsUnlocker.exe`。

## 使用方法

1. 双击运行 `PetitPlanetFpsUnlocker.exe`（程序会自动弹出 UAC 提示以管理员身份运行）。
2. 首次使用时点击 **「浏览...」** 选择游戏安装目录下的 `PetitPlanet.exe`（状态栏显示「特征码已就绪」即可）。
3. 拖动滑块或点击预设按钮设置目标帧率（推荐设为显示器刷新率，G-Sync/FreeSync 显示器推荐设为「刷新率 - 3」）。
4. **不要先从官方启动器打开游戏**，直接点击 **「启动《星布谷地》并解锁帧率」**。
5. 进入游戏后，在 **设置 → 图像** 中**关闭垂直同步（VSync）**，即可看到帧率突破上限。

## 配置说明

程序会在同目录自动生成并读取 `config.ini`（UTF-8 编码），你也可以手动编辑：

| 配置项 | 类型 | 默认值 | 说明 |
| --- | --- | --- | --- |
| `GamePath` | string | 自动检测同目录或空 | `PetitPlanet.exe` 的完整路径 |
| `TargetFps` | int | `120` | 目标帧率，有效范围 `30` ~ `360` |
| `MinimizeOnLaunch` | bool | `True` | 启动游戏后是否自动最小化到系统托盘 |
| `MinimizeToTrayOnClose` | bool | `True` | 点击右上角关闭按钮时是否隐藏到托盘（完全退出请右键托盘菜单选择「退出程序」） |
| `LaunchArgs` | string | 空 | 透传给游戏主程序的可选启动参数（例如 `-popupwindow`） |

## 常见问题 (FAQ)

### 1. 解锁后帧率还是停在 60 或显示器刷新率？
请检查以下两项：
- 游戏内 **设置 → 图像 → 垂直同步** 是否已**关闭**（Unity 在开启垂直同步时会忽略 `targetFrameRate`）。
- 游戏是否由**本工具直接启动**（如果先通过启动器启动游戏，本工具无法接管已有进程）。

### 2. 关闭垂直同步后担心画面撕裂怎么办？
- **有 G-Sync / FreeSync 显示器**：游戏内关闭垂直同步 + 显卡控制面板开启 G-Sync/FreeSync + 本工具目标帧率设为「显示器刷新率 - 3」（如 144Hz 设 `141`）。
- **普通显示器**：游戏内关闭垂直同步；若撕裂明显，可在 NVIDIA 控制面板 / AMD 驱动中单独为 `PetitPlanet.exe` 开启快速同步（Fast Sync）。

### 3. 为什么需要管理员权限？杀毒软件误报怎么办？
游戏启动及跨进程读取/写入 Unity 的 `targetFrameRate` 数值需要管理员权限。由于工具使用 `WriteProcessMemory` 修改本地帧率参数，部分杀毒软件可能会产生启发式误报；本项目完全开源且代码简短，你可以直接审阅 `src/` 下的全部源码并自行通过 `scripts/build.ps1` 编译。

### 4. 游戏版本更新后提示「未匹配到帧率特征码」？
说明游戏更新了 `UnityPlayer.dll` 引擎版本，当前特征码已失效。请前往 Issues 反馈新的 Unity 版本号，或参考 [CONTRIBUTING.md](CONTRIBUTING.md) 提交特征码适配 PR。

## 参与贡献

欢迎通过 Issue 反馈问题、提出功能建议，或直接提交 Pull Request！详细开发与提交流程请查看 [贡献指南 (CONTRIBUTING.md)](CONTRIBUTING.md)。

## 许可证与免责声明

- 本项目基于 [MIT License](LICENSE) 开源。
- 本工具仅修改 Unity 引擎本地 `Application.targetFrameRate` 整数参数，不修改磁盘上的游戏文件，也不包含任何绕过安全保护机制的逻辑。
- 任何第三方辅助工具在联网游戏中均可能存在触发风控的风险，请自行评估并承担使用责任。
