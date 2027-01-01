针对约 85 秒监控停止问题（#1/#2）的修复，待受影响环境复测确认。This release targets the monitoring stop after about 85 seconds (#1/#2); confirmation in affected environments is pending.

[标准版 x64 Setup](https://github.com/Sakuralwq/petit-planet-fps-unlocker/releases/download/v1.1.1/PetitPlanetFpsUnlocker-v1.1.1-Setup-x64.exe) · [Lite x64 EXE](https://github.com/Sakuralwq/petit-planet-fps-unlocker/releases/download/v1.1.1/PetitPlanetFpsUnlocker-v1.1.1-Lite-x64.exe) · [标准版 x64 ZIP](https://github.com/Sakuralwq/petit-planet-fps-unlocker/releases/download/v1.1.1/PetitPlanetFpsUnlocker-v1.1.1-x64.zip)

## 中文

- **内置帧率代理** · 两版默认开启、设置可关，向游戏进程加载 DLL 维持目标帧率。临时 IPC 断连后按最新目标重建会话，停止管理恢复原值。
- **逐实例帧率** · 标准版在「帧率控制」按序号保存独立目标或跟随全局，并集中调整、关闭客户端。
- **组件一致性** · 加强组件校验，改进显示恢复、配置保存、长路径与托盘重建处理。
- **体积** · 缩减 Lite 与标准版 Windows SDK 投影程序集；Lite 保持原生单文件。

## English

- **Built-in FPS agent** · Enabled by default in both editions and configurable in settings. Loads a DLL into the game process to maintain the target. A transient IPC disconnect rebuilds the session using the latest target; stopping management restores the original value.
- **Per-client FPS** · Standard saves a separate target by client number or follows the global target, with adjustment and closure controls on Frame Rate.
- **Component consistency** · Strengthened component checks and improved display recovery, settings persistence, long paths and tray reconstruction.
- **Size** · Reduced Lite and the Standard Windows SDK projection assembly. Lite remains a native single executable.

[配置迁移 · Migration](https://github.com/Sakuralwq/petit-planet-fps-unlocker/blob/main/docs/settings.md) · [常见问题 · FAQ](https://github.com/Sakuralwq/petit-planet-fps-unlocker/blob/main/docs/faq.md)
