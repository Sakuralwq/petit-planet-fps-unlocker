> [!IMPORTANT]
> 本版修正设置重试、帧率原值处理和最小化事件，减少重复写入与后台检查。约 85 秒监控停止问题（#1/#2）待受影响环境复测确认。
> This release fixes settings retries, original FPS handling and minimize events, and reduces redundant writes and background checks. The monitoring stop after about 85 seconds (#1/#2) still awaits retesting in affected environments.

[标准版 x64 Setup](https://github.com/Sakuralwq/petit-planet-fps-unlocker/releases/download/v1.1.2/PetitPlanetFpsUnlocker-v1.1.2-Setup-x64.exe) · [Lite x64 EXE](https://github.com/Sakuralwq/petit-planet-fps-unlocker/releases/download/v1.1.2/PetitPlanetFpsUnlocker-v1.1.2-Lite-x64.exe) · [标准版 x64 ZIP](https://github.com/Sakuralwq/petit-planet-fps-unlocker/releases/download/v1.1.2/PetitPlanetFpsUnlocker-v1.1.2-x64.zip)

## 中文

- 标准版保留帧率代理开关的重试和草稿；逐实例设置重试成功后，若无其他冲突或待处理项，恢复启动。
- 修正原始帧率值为 -1 时的处理和最小化、恢复事件订阅。连续异常读数按实际经过时间判断。约 85 秒监控中断（#1/#2）待受影响环境复测确认。
- Lite 合并连续步进保存，管理期间暂停自动发现。两版在核对修订和内容后跳过未变化的共享配置写入。
- 标准版复用已核实的异常 HUD 配置备份，合并日志重载和搜索；修正多屏窗口恢复、主实例后台上限显示和重复路径键清空。

## English

- Standard retains the FPS agent toggle for retries and drafts. Retrying a per-client save restores launch when no other conflicts or pending edits remain.
- Corrected handling of the original -1 FPS value and minimize/restore event subscriptions. Continuous invalid readings now use elapsed time. The interruption after about 85 seconds (#1/#2) still awaits retesting in affected environments.
- Lite combines consecutive FPS steps into one save and pauses auto-discovery while managing a game. Both editions skip unchanged shared settings after checking the revision and file contents.
- Standard reuses verified backups of damaged HUD settings and combines log reloads and searches. Fixed window placement across displays, the primary client's background cap display and clearing duplicate game paths.

[配置迁移 · Migration](https://github.com/Sakuralwq/petit-planet-fps-unlocker/blob/main/docs/settings.md) · [常见问题 · FAQ](https://github.com/Sakuralwq/petit-planet-fps-unlocker/blob/main/docs/faq.md)
