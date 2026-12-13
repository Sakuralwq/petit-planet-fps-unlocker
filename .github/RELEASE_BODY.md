# 星布谷地帧率解锁工具 v1.0.2

适用于 Windows x64，使用系统 .NET Framework 4.8。下载 PetitPlanetFpsUnlocker.exe 和同名 .sha256 后，可用 PowerShell 的 `Get-FileHash .\PetitPlanetFpsUnlocker.exe -Algorithm SHA256` 对照校验。

- 支持 1–1000 FPS、11 个数字预设、实时目标调整、托盘管理及已运行游戏接管。
- 可选“游戏不可见时降至”默认关闭。并排、局部露出或另一屏仍可见时保持正常目标。最小化、隐藏或确认完全遮挡时使用较低上限，重新可见即恢复最新目标，无需重新获得焦点。
- 显示与自动化设置在下次启动或接管时生效。进程优先级默认保持原值。可选优先级设置失败时仍可按原权限监控。
- 强化启动、模块枚举、运行时代码和数据页检查。访问被拒或身份不明时停止写入，提示失败阶段及错误码。异常时可结束管理，游戏不会因此被关闭。

复杂透明、异形、圆角及系统预览窗口可能无法确认完整遮挡，此时保留正常目标。目标上限不代表实际渲染帧率。国服约 85 秒后的监控中断及切换场景问题尚待实机确认，无法保证持续解锁。出现拒绝访问请停止操作，不要尝试绕过保护。

本地验证覆盖 Windows 受控窗口和模拟游戏子进程。部分合成窗口即使位于上层，也可能无法确认完全遮挡。长时间测试曾遇到可见性判断争议，以及启动时模块名称查询返回错误 6 的安全停止。用户实机确认自动降帧和恢复迅速，局部可见时没有误降帧，未发现既有功能回归。多屏与独占全屏仍待专项验证。计入异常组和复测后，稳定监控单核 CPU 中位数较v4 测试基线增加 0.5165 个百分点，略超 0.5 的目标，已接受该偏差。

## English

Windows x64, .NET Framework 4.8. The optional visibility limit keeps the latest target whenever the game is partly visible, even without focus. Minimized, hidden or fully covered windows use the lower cap. Ambiguous composition favors normal FPS. Display and automation settings apply at the next launch or attachment. Process priority is preserved by default.

Verification failures and denied access stop updates. You can end management without closing the game. The frame limit is not measured rendering performance. Sustained operation across the reported scene transition in Issue #1 still needs official-client validation.

Local validation covers controlled Windows fixtures. One extended run reported an unexpected low cap, and a separate test launch stopped safely on module-name query error 6. A user confirmed fast reduction and recovery in game, no false reduction while partly visible and no observed regressions. Multiple displays and exclusive fullscreen remain unverified. Median single-core CPU usage increased by 0.5165 percentage points over the prior test baseline including the anomalous run and retest, slightly above the 0.5 target.

SHA256  ·  PetitPlanetFpsUnlocker.exe  ·  176128 bytes

`fb2a42e1a467aa5379304e59d9c0e7de28baa57b31777f3a42c89675d00bf94e`
