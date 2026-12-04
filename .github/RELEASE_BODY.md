## PetitPlanet FPS Unlocker v1.0.1 / 星布谷地帧率解锁工具 v1.0.1

A lightweight, zero-dependency Windows x64 utility for unlocking the frame rate cap in **Petit Planet (星布谷地)** on PC.
一款轻量、零依赖的《星布谷地》（Petit Planet）PC 端帧率解锁工具，开箱即用。

### Highlights / 主要功能

- **Custom Target FPS (`30–360 FPS`) / 自定义目标帧率**：自由滑动或输入目标帧率，内置 `60 / 90 / 120 / 144 / 165 / 240` 一键预设，**游戏运行中也可实时修改**。
- **Authenticode-First Dual Binary Verification / 启动前先验签后解析的双文件校验**：启动前先对规范化本地路径的 `PetitPlanet.exe` 与同目录 `UnityPlayer.dll` **各自独立**执行 Windows Authenticode 校验（互不背书；国服官方包两者均为 `miHoYo Co.,Ltd.`，`UnityPlayer.dll` 另兼容合法 Unity 原厂签名），两文件均通过身份策略后才解析 PE32+ x64 结构与辅助 `FileVersionInfo`。吊销校验采用本地缓存模式（`WTD_CACHE_ONLY_URL_RETRIEVAL = 0x00001000`，启动路径不联网；注：本地缓存无可用吊销记录时 Windows `WinVerifyTrust` 仍可能直接返回成功，不必然产生 `RevocationUnknown`）；摘要异常、篡改、已确认吊销、过期或信任链失败一律硬拒绝不可绕过；无签名、其他有效发布者与独立状态 `RevocationUnknown` 不自动信任，仅弹出明确警告供单次确认（绝不绕过 PE/RVA/内存边界校验）。同时在检测到游戏已运行或进程枚举失败时阻止重复启动。
- **Strict PE, Runtime Bounds & Offline Self-Tests / 严格特征码、运行时边界与离线自检**：动态校验 `UnityPlayer.dll` PE32+ x64 结构、唯一特征码、`.data` 区段与 `-1` 初始值（离线回归实测 Unity `2022.3.43f1`），运行时交叉核验模块 `SizeOfImage` 与磁盘 PE 一致性、严格区分 `WAIT_OBJECT_0`/`WAIT_TIMEOUT`/`WAIT_FAILED` 并要求 `GetProcessTimes` 进程身份验证通过；配套 **56 项零依赖离线自动化测试**（含 4 项真实 Windows API 离线测试与 52 项单元/Mock 测试）。
- **Portable-First Config & Redacted Local Diagnostics / 便携优先配置与脱敏诊断**：默认使用同目录 `config.ini`（同卷 `File.Replace` 替换，跨卷采用先备份后复制的非原子回退并在恢复失败时保留 `.bak` 且以脱敏路径提示用户）；目录只读时自动安全回退至 `%LOCALAPPDATA%\PetitPlanetFpsUnlocker\config.ini`。所有用户错误提示与 `%LOCALAPPDATA%\PetitPlanetFpsUnlocker\diagnostics.log` 均对个人用户目录与本地盘符目录脱敏。
- **System Tray Support / 系统托盘常驻**：支持启动后自动最小化到托盘、关闭窗口隐藏到托盘，右键托盘可快捷切换帧率。
- **Zero Dependencies / 零额外依赖**：轻量单文件原生 x64 程序，基于 Windows 自带 .NET Framework 4.8 运行，内嵌版本元数据（`1.0.1`）。

### Quick Start / 快速上手

1. Download **`PetitPlanetFpsUnlocker.exe`** and **`PetitPlanetFpsUnlocker.exe.sha256`** from **Assets** below. / 在下方 **Assets** 下载 `PetitPlanetFpsUnlocker.exe` 与 `PetitPlanetFpsUnlocker.exe.sha256`。
2. Verify the SHA256 checksum before running (recommended). / 建议在运行前先校验 SHA256 哈希值（见下方校验方法）。
3. Run as Administrator and select your `PetitPlanet.exe` on first launch. / 双击运行（同意 UAC 管理员提权）并首次选择游戏目录下的 `PetitPlanet.exe`。
4. Set your target FPS and launch the game directly from this tool. / 设定目标帧率并通过本工具直接启动游戏。
5. Turn **OFF VSync** in the game's **Settings → Graphics**. / 进入游戏后在 **设置 → 图像** 中**关闭垂直同步**。

### SHA256 Verification / SHA256 完整性校验

Run the following PowerShell command in the folder containing both downloaded files:
在存放两个下载文件的目录中执行以下 PowerShell 命令，确认输出与 `PetitPlanetFpsUnlocker.exe.sha256` 中的 64 位十六进制哈希一致：

```powershell
(Get-FileHash .\PetitPlanetFpsUnlocker.exe -Algorithm SHA256).Hash.ToLowerInvariant()
Get-Content .\PetitPlanetFpsUnlocker.exe.sha256
```

> **Note / 注意**：This tool only modifies Unity's local `Application.targetFrameRate` value in memory without altering game files on disk. Use at your own discretion.
