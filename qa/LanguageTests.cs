using System;
using System.IO;
using System.Collections.Generic;
using System.Text.RegularExpressions;
using PetitPlanetFpsUnlocker;

internal static class LanguageTests
{
    private static void Require(bool ok, string message)
    {
        if (!ok) throw new InvalidDataException(message);
        Console.WriteLine("PASS " + message);
    }

    internal static void Run()
    {
        string path = Path.Combine(AppLifetime.TestRoot, "languages.ini");
        var active = typeof(AppConfig).GetProperty("ActiveConfigFilePath");
        var old = AppConfig.ActiveConfigFilePath;
        active.SetValue(null, path, null);
        try
        {
            File.WriteAllText(path, "TargetFps=165\nFutureField=retain\n");
            string error;
            var main = AppConfig.OpenShared(path, out error);
            Require(error == null && main.TargetFps == 165 && main.LiteLanguage == "" && main.MainLanguage == "",
                "old target, system locale defaults");
            Require(main.SaveLanguage(false, "ja", null, out error), "save main language");
            var lite = AppConfig.OpenShared(path, out error);
            var draft = lite.Snapshot();
            draft.Priority = 1;
            Require(lite.SaveLanguage(true, "en", draft, out error) && lite.Priority == 0 && draft.Priority == 1,
                "language change leaves Lite option draft intact");
            Require(lite.SaveOptions(draft, out error), "Lite draft keeps new revision");
            var again = AppConfig.OpenShared(path, out error);
            Require(error == null && again.MainLanguage == "ja" && again.LiteLanguage == "en" &&
                again.TargetFps == 165 && again.Priority == 1 && File.ReadAllText(path).Contains("FutureField=retain"),
                "shared options, independent languages and unknown field survive");
            var external = "TargetFps=600\nLiteLanguage=bad\nMainLanguage=ko";
            File.WriteAllText(path, external);
            Require(!again.SaveLanguage(false, "en", null, out error) && again.MainLanguage == "ja" &&
                File.ReadAllText(path) == external, "external edit wins over stale language change");
            var damaged = AppConfig.OpenShared(path, out error);
            var backups = Directory.GetFiles(AppLifetime.TestRoot, "languages.ini.*.bak");
            Require(error != null && damaged.LiteLanguage == "" && damaged.MainLanguage == "ko" &&
                damaged.TargetFps == 600 && backups.Length == 1 && File.ReadAllText(backups[0]) == external,
                "invalid locale warns, backs up and preserves unrelated settings");
            Localization.Use(lite);
            Require(Localization.T("语言") == "Language" && Localization.T("unknown") == "unknown" &&
                Localization.Resolve("", "zh-Hant-TW") == 1 && Localization.Resolve("", "fr-CA") == 2 &&
                Localization.T("（主） ") == " (primary) " &&
                Localization.T("显示与优先级：OK") == "Display and priority: OK" &&
                Localization.T("保存配置失败：disk") == "Could not save settings. disk" &&
                Localization.T("保存配置失败：disk\n另存本次设置并退出？选择“否”返回编辑。") ==
                "Could not save settings. disk\nSave a copy and quit? Choose No to keep editing." &&
                Localization.T("保存共享配置失败：disk\r\n另存本次设置并退出？选择“否”返回编辑。") ==
                "Could not save shared settings. disk\nSave a copy and quit? Choose No to keep editing." &&
                Localization.T("保存配置失败：disk\r另存本次设置并退出？选择“否”返回编辑。") ==
                "Could not save settings. disk\nSave a copy and quit? Choose No to keep editing." &&
                Localization.T("保存共享配置失败：写入期间共享配置已变化，未覆盖。") ==
                "Could not save shared settings. Settings changed during save. Nothing was overwritten." &&
                Localization.T("恢复未完成，已保留记录。原显示器已断开，请重新连接原屏后重开工具。\r\n记录未解决前，显示、窗口或优先级调整可能无法应用。帧率监控状态请查看当前会话。") ==
                "Recovery incomplete. Record retained. Reconnect the original display and restart this app.\nDisplay, window and priority changes may be blocked until recovery. Check the session for FPS monitoring status." &&
                Localization.T("写入期间共享配置已变化，未覆盖。\r\n另存本次设置并退出？选择“否”返回编辑。") ==
                "Settings changed during save. Nothing was overwritten.\nSave a copy and quit? Choose No to keep editing." &&
                Localization.T("引擎信息：Unity 6000.0.0f1（已登记版本）| 特征码已就绪 (RVA: 0x1234)") ==
                "Engine: Unity 6000.0.0f1 (registered version) | signature ready (RVA: 0x1234)" &&
                Localization.T("引擎信息：Unity 6000.0.0f1（未登记版本）| 特征码已就绪 (RVA: 0x1234)") ==
                "Engine: Unity 6000.0.0f1 (unregistered version) | signature ready (RVA: 0x1234)" &&
                Localization.T("引擎信息：err") == "Engine: err" &&
                Localization.T("引擎信息：引擎信息：test") == "Engine: 引擎信息：test" &&
                Localization.T("帧率上限已核对为 144 FPS") == "FPS limit verified at 144 FPS" &&
                Localization.T("后台上限已核对为 30 FPS") == "Background FPS limit verified at 30 FPS" &&
                Localization.T("正在核验游戏 PID 1234") == "Verifying game PID 1234" &&
                Localization.T("发现游戏 PID 1234，即将验证并接管。可取消自动接管。") == "Found game PID 1234; verifying and attaching soon. You can cancel auto attach." &&
                Localization.T("正在等待 PID 1234 加载 UnityPlayer.dll…") == "Waiting for PID 1234 to load UnityPlayer.dll…" &&
                Localization.T("显示与优先级：优先级调整失败或不受支持，帧率监控继续。已保留配置，将在下次启动或接管时重试。") == "Display and priority: Priority adjustment failed or is unsupported. FPS monitoring continues. Your setting is saved and will retry on the next launch or attach." &&
                Localization.T("已停止管理，游戏将继续运行。\n恢复未完成，已保留记录。拒绝访问。\n记录未解决前，显示、窗口或优先级调整可能无法应用。帧率监控状态请查看当前会话。") ==
                "Management stopped. The game will continue running.\nRecovery incomplete. Record retained. 拒绝访问。\nDisplay, window and priority changes may be blocked until recovery. Check the session for FPS monitoring status." &&
                Localization.T("帧率上限已核对为 144 FPS\n优先级调整失败或不受支持，帧率监控继续。已保留配置，将在下次启动或接管时重试。") ==
                "FPS limit verified at 144 FPS\nPriority adjustment failed or is unsupported. FPS monitoring continues. Your setting is saved and will retry on the next launch or attach." &&
                Localization.T("替换时检测到外部更改，已恢复外部版本为活动配置，未覆盖。当前活动值：TargetFps=165；本次编辑保存在 race.ini.abc.draft。已停止自动写入，请核对后重新打开。") ==
                "External change detected during replace; external version restored without overwrite. Active: TargetFps=165; your edit copy: race.ini.abc.draft. Auto-save stopped; review copies and reopen." &&
                Localization.T("替换时检测到外部更改，且活动文件已被第三方再次修改，未回写覆盖。当前活动值：TargetFps=240；原外部版本保存在 race.ini.x.bak；本次编辑保存在 race.ini.y.draft。已停止自动写入，请核对后重新打开。") ==
                "External change detected during replace; active file was modified again by another writer and not overwritten. Active: TargetFps=240; prior external copy: race.ini.x.bak; your edit copy: race.ini.y.draft. Auto-save stopped; review copies and reopen." &&
                Localization.T("共享配置发生并发冲突，已停止自动写入，请核对后重新打开。") ==
                "Concurrent conflict in shared settings. Auto-save stopped; review copies and reopen." &&
                Localization.T("引擎信息：保存配置失败：disk") == "Engine: 保存配置失败：disk" &&
                Localization.T("本次设置已另存到配置目录：a.draft") == "Saved a copy to the settings folder: a.draft" &&
                Localization.T("保存共享配置失败：disk") + Localization.T(" 可继续编辑、重试或另存草稿。") ==
                "Could not save shared settings. disk Keep editing, retry or save a copy.",
                "Lite resources, culture, dynamic prefix, multiline prompt and fallback");
            var primaryMonitor = new MonitorTarget {
                Label = "Display",
                Screen = MonitorScreen.PrimaryScreen,
                Current = new DisplayManager.Mode { Width = 1920, Height = 1080, Hz = 60 }
            };
            Require(primaryMonitor.ToString() == "Display " + primaryMonitor.Screen.DeviceName + "（主） 1920 × 1080 · 60 Hz",
                "MonitorTarget.ToString primary trailing space");
            File.WriteAllText(path, "TargetFps=165\nMainLanguage=ko\nLiteLanguage=en");
            var live = AppConfig.OpenShared(path, out error);
            using (var form = new MainForm(live))
            using (var dialog = new OptionsForm(live.Snapshot(), form.Font, live))
            {
                dialog.Owner = form;
                const System.Reflection.BindingFlags nf = System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic;
                var updateStatus = typeof(MainForm).GetMethod("UpdateStatus", nf);
                var updateDynamic = typeof(MainForm).GetMethod("UpdateStatusDynamic", nf);
                var trayIcon = (System.Windows.Forms.NotifyIcon)typeof(MainForm).GetField("_trayIcon", nf).GetValue(form);
                var lblStatus = (System.Windows.Forms.Label)typeof(MainForm).GetField("_lblStatus", nf).GetValue(form);
                var lblDisplay = (System.Windows.Forms.Label)typeof(MainForm).GetField("_lblDisplay", nf).GetValue(form);
                var monitors = (System.Windows.Forms.ComboBox)dialog.Controls["Monitor"];
                var picker = (System.Windows.Forms.ComboBox)dialog.Controls["Language"];
                var commit = typeof(System.Windows.Forms.ComboBox).GetMethod("OnSelectionChangeCommitted", nf);
                updateStatus.Invoke(form, new object[] { "未找到运行中的游戏。", false, false });
                foreach (int index in new[] { 1, 2 })
                {
                    picker.SelectedIndex = index;
                    commit.Invoke(picker, new object[] { EventArgs.Empty });
                    var saved = AppConfig.OpenShared(path, out error);
                    string monitorText = monitors.Items.Count > 0 ? monitors.GetItemText(monitors.Items[0]) : "";
                    Require(saved.LiteLanguage == Localization.Tags[index] && saved.MainLanguage == "ko" &&
                        saved.TargetFps == 165 && form.Controls["Settings"].Text == (index == 1 ? "显示与自动化" : "Settings") &&
                        lblStatus.Text == (index == 1 ? "状态：未找到运行中的游戏。" : "Status: No running game found.") &&
                        trayIcon.Text.EndsWith(index == 1 ? "未找到运行中的游戏。" : "No running game found.") &&
                        lblDisplay.Text.StartsWith(index == 1 ? "使用提示：" : "Turn off VSync") &&
                        (!monitorText.Contains("（主）") || monitorText.Contains("（主） ")) &&
                        (!monitorText.Contains("(primary)") || monitorText.Contains(" (primary) ")),
                        "Lite language refresh, status, tray, tip, monitor space, persistence and target " + index);
                }
                Func<string> liveFpsText = () =>
                    string.Format(Localization.T("目标 {0} FPS"), 240) +
                    string.Format(Localization.T("，上次核验 {0} FPS。"), 120);
                updateDynamic.Invoke(form, new object[] { liveFpsText, false, false });
                Require(lblStatus.Text == "Status: Target: 240 FPS, last verified 120 FPS.", "Lite dynamic FPS status in en");
                picker.SelectedIndex = 1;
                commit.Invoke(picker, new object[] { EventArgs.Empty });
                Require(lblStatus.Text == "状态：目标 240 FPS，上次核验 120 FPS。", "Lite dynamic FPS status round-trip en->zh-CN");
                picker.SelectedIndex = 2;
                commit.Invoke(picker, new object[] { EventArgs.Empty });
                Require(lblStatus.Text == "Status: Target: 240 FPS, last verified 120 FPS.", "Lite dynamic FPS status round-trip zh-CN->en");
                var saveBtn = (System.Windows.Forms.Button)dialog.Controls["ApplyOptions"];
                using (File.Open(path, FileMode.Open, FileAccess.Read, FileShare.Read))
                    typeof(OptionsForm).GetMethod("SaveOptions", nf).Invoke(dialog, new object[] { saveBtn, EventArgs.Empty });
                var feedback = (System.Windows.Forms.Label)typeof(OptionsForm).GetField("feedback", nf).GetValue(dialog);
                Require(feedback.Text.Contains("Could not save shared settings.") && feedback.Text.Contains("Keep editing, retry or save a copy."),
                    "Lite OptionsForm save-failure feedback in en");
                picker.SelectedIndex = 1;
                commit.Invoke(picker, new object[] { EventArgs.Empty });
                Require(feedback.Text.Contains("保存共享配置失败：") && feedback.Text.Contains("可继续编辑、重试或另存草稿。"),
                    "Lite OptionsForm save-failure feedback round-trip en->zh-CN");
            }
            VerifyResources();
        }
        finally
        {
            active.SetValue(null, old, null);
            Localization.Use(new AppConfig());
        }
    }

    // Check the source for both build targets, even when the shared suite uses Framework.
    private static void VerifyResources()
    {
        bool main = false;
        bool table = false;
        var keys = new HashSet<string>();
        foreach (var raw in File.ReadAllLines("src/Localization.cs"))
        {
            string line = raw.Trim();
            if (line == "private static Dictionary<string,string[]> BuildTable()") table = true;
            if (!table) continue;
            if (line.StartsWith("#if")) main = true;
            if (line == "#else") main = false;
            if (line == "#endif") break;
            if (!line.StartsWith("Add(")) continue;
            var fields = Regex.Matches(line, "\"([^\"]+)\"");
            if (fields.Count != (main ? 5 : 2)) throw new InvalidDataException(line);
            string key = fields[0].Groups[1].Value;
            if (!keys.Add((main ? "M" : "L") + key)) throw new InvalidDataException(key);
            for (int i = 1; i < fields.Count; ++i)
                if (Regex.Matches(key, @"\{\d+\}").Count != Regex.Matches(fields[i].Value, @"\{\d+\}").Count)
                    throw new InvalidDataException(key);
        }
        Require(keys.Contains("L语言") && keys.Contains("M侧栏") && !keys.Contains("L侧栏"),
            "resource arity, format tokens, uniqueness and Lite pruning");
        foreach (var file in new[] { "src/WinUI/StandardWindow.xaml", "src/WinUI/LogView.xaml" })
            foreach (Match text in Regex.Matches(File.ReadAllText(file), "\"([^\"\n]*[一-鿿][^\"\n]*)\""))
                if (!keys.Contains("M" + text.Groups[1].Value))
                    throw new InvalidDataException("Missing XAML key " + text.Groups[1].Value);
        Require(true, "all Chinese XAML labels present in main language table");
    }
}
