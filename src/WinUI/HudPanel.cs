using System;
using System.IO;
using System.Threading;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Input;
using Windows.System;

namespace PetitPlanetFpsUnlocker
{
    public sealed partial class StandardWindow
    {
        private HudSettings hudSettings;
        private readonly HudSessionManager hudManager = new HudSessionManager();
        private readonly DispatcherTimer hudPoll = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
        private CancellationTokenSource hudCts;
        private bool hudBusy;
        private bool hudPolling;
        private string hudHotkeyWarningKey;
        private string hudHotkeyWarningDetail = string.Empty;
        private string hudHotkeySecondaryWarningKey;
        private string hudHotkeyErrorKey;
        private string hudHotkeyErrorDetail = string.Empty;
        private int hudHotkeyPushSeq;

        private static string HudAgentDllPath =>
            Path.Combine(AppContext.BaseDirectory, HudSessionManager.AgentDllName);

        private void InitHud()
        {
            hudSettings = HudSettings.Load(HudSettings.DefaultFilePath, out string warning);
            if (warning != null) hudHotkeyWarningKey = warning;
            hudPoll.Tick += async (_, _) =>
            {
                if (closed || closing || Demo || hudBusy || hudPolling) return;
                if (hudManager.ConnectionState != HudConnectionState.Connected &&
                    hudManager.ConnectionState != HudConnectionState.Initializing)
                {
                    hudPoll.Stop();
                    return;
                }
                string key = engine.IsRunning ? engine.ActiveGameKey : null;
                if (key == null)
                {
                    hudManager.DetachLocal();
                    hudPoll.Stop();
                    RenderHud();
                    return;
                }
                hudPolling = true;
                try
                {
                    hudManager.SyncSessionIdentity(key);
                    await hudManager.RefreshStatusAsync(CancellationToken.None);
                    RenderHud();
                }
                finally { hudPolling = false; }
            };
            Closed += (_, _) =>
            {
                hudPoll.Stop();
                try { hudCts?.Cancel(); } catch { }
                hudCts?.Dispose();
                hudCts = null;
                // Explicitly leave the game's HUD state untouched on tool exit.
                hudManager.Dispose();
            };
            RenderHud();
        }

        private void RefreshHudSessionState()
        {
            if (hudSettings == null || closed || closing) return;
            if (Demo)
            {
                RenderHud();
                return;
            }
            string key = engine.IsRunning ? engine.ActiveGameKey : null;
            uint prevPid = hudManager.ActivePid;
            ulong prevCreated = hudManager.ActiveCreated;
            hudManager.SyncSessionIdentity(key);
            if (hudManager.ActivePid != prevPid || hudManager.ActiveCreated != prevCreated)
            {
                if (hudManager.ActivePid == 0) hudPoll.Stop();
            }
            RenderHud();
        }

        private void RenderHud()
        {
            if (hudSettings == null || HudStatusText == null) return;
            string connLabel = hudManager.ConnectionState switch
            {
                HudConnectionState.Connecting => Localization.T("正在连接…"),
                HudConnectionState.Initializing => Localization.T("正在初始化…"),
                HudConnectionState.Connected => Localization.T("已连接"),
                HudConnectionState.Unsupported => Localization.T("版本未通过自检"),
                HudConnectionState.AccessDenied => Localization.T("权限不足"),
                HudConnectionState.Error => Localization.T("连接异常"),
                _ => Localization.T("未连接")
            };
            var snap = hudManager.LastStatus;
            string obsLabel = snap == null ? Localization.T("未知") : snap.Observed switch
            {
                HudVisibility.Shown => Localization.T("显示"),
                HudVisibility.Hidden => Localization.T("隐藏"),
                HudVisibility.Partial => Localization.T("部分隐藏"),
                _ => Localization.T("未知")
            };
            string statusLine = $"{Localization.T("模块状态：")}{connLabel}  ·  {Localization.T("实际 HUD：")}{obsLabel}";
            if (snap != null && snap.HudTargets > 0)
            {
                statusLine += $"  ({snap.ZeroAlpha}/{snap.ValidTargets} · {Localization.T("重写")} {snap.Rewrites})";
            }
            if (!string.IsNullOrEmpty(hudManager.LastErrorKey))
            {
                statusLine += "\n" + Localization.T(hudManager.LastErrorKey);
            }
            SetText(HudStatusText, statusLine);

            bool hasSession = !Demo && engine.IsRunning && engine.ActiveGameKey != null;
            bool connected = hudManager.ConnectionState == HudConnectionState.Connected && snap != null && snap.SelfCheckOk;
            bool canToggle = connected && !hudBusy && snap.Observed != HudVisibility.Unknown;
            bool canRestore = connected && !hudBusy && snap.HudTargets > 0;

            SetEnabled(HudConnect, hasSession && !hudBusy);
            SetContent(HudConnect, Localization.T(connected ? "重新同步状态" : "连接并同步"));
            SetEnabled(HudToggle, canToggle);
            SetContent(HudToggle, Localization.T(
                snap?.Observed is HudVisibility.Hidden or HudVisibility.Partial ? "恢复主 HUD" : "隐藏主 HUD"));
            SetEnabled(HudRestore, canRestore);

            string hotkeyText = HudSettings.FormatHotkey(hudSettings.HotkeyVk, hudSettings.HotkeyMods);
            if (HudHotkeyBox.Text != hotkeyText) HudHotkeyBox.Text = hotkeyText;
            if (!string.IsNullOrEmpty(hudHotkeyErrorKey))
            {
                SetText(HudHotkeyStatus, Localization.T(hudHotkeyErrorKey) + hudHotkeyErrorDetail);
                SetForeground(HudHotkeyStatus, (Microsoft.UI.Xaml.Media.Brush)Application.Current.Resources["SystemFillColorCriticalBrush"]);
            }
            else if (!string.IsNullOrEmpty(hudHotkeyWarningKey))
            {
                string warnText = Localization.T(hudHotkeyWarningKey) + hudHotkeyWarningDetail;
                if (!string.IsNullOrEmpty(hudHotkeySecondaryWarningKey))
                    warnText += " " + Localization.T(hudHotkeySecondaryWarningKey);
                SetText(HudHotkeyStatus, warnText);
                SetForeground(HudHotkeyStatus, (Microsoft.UI.Xaml.Media.Brush)Application.Current.Resources["SystemFillColorCautionBrush"]);
            }
            else
            {
                SetText(HudHotkeyStatus, Localization.T("仅游戏前台有效。聚焦输入框后按新快捷键即可修改。"));
                SetForeground(HudHotkeyStatus, (Microsoft.UI.Xaml.Media.Brush)Application.Current.Resources["TextFillColorSecondaryBrush"]);
            }
        }

        private async void HudConnectClick(object sender, RoutedEventArgs e)
        {
            if (Demo || hudBusy || closed || closing) return;
            string key = engine.IsRunning ? engine.ActiveGameKey : null;
            if (key == null)
            {
                RenderHud();
                return;
            }
            hudBusy = true;
            hudCts?.Cancel();
            hudCts?.Dispose();
            hudCts = new CancellationTokenSource();
            RenderHud();
            try
            {
                bool ok = await hudManager.ConnectOrSyncAsync(
                    key, HudAgentDllPath, hudSettings.HotkeyVk, hudSettings.HotkeyMods, true, hudCts.Token);
                if (ok && (hudManager.ConnectionState == HudConnectionState.Connected ||
                           hudManager.ConnectionState == HudConnectionState.Initializing))
                {
                    if (!hudPoll.IsEnabled) hudPoll.Start();
                }
            }
            catch (OperationCanceledException) { }
            finally
            {
                hudBusy = false;
                RenderHud();
            }
        }

        private async void HudToggleClick(object sender, RoutedEventArgs e)
        {
            if (Demo || hudBusy || closed || closing) return;
            hudBusy = true;
            RenderHud();
            try
            {
                await hudManager.ToggleSafeAsync(CancellationToken.None);
            }
            finally
            {
                hudBusy = false;
                RenderHud();
            }
        }

        private async void HudRestoreClick(object sender, RoutedEventArgs e)
        {
            if (Demo || hudBusy || closed || closing) return;
            hudBusy = true;
            RenderHud();
            try
            {
                await hudManager.SetHiddenAsync(false, CancellationToken.None);
            }
            finally
            {
                hudBusy = false;
                RenderHud();
            }
        }

        private void HudHotkeyKeyDown(object sender, KeyRoutedEventArgs e)
        {
            int vk = (int)e.Key;
            if (vk is 0x10 or 0x11 or 0x12 or 0xA0 or 0xA1 or 0xA2 or 0xA3 or 0xA4 or 0xA5 or 0x5B or 0x5C)
                return;
            int mods = 0;
            if ((Microsoft.UI.Input.InputKeyboardSource.GetKeyStateForCurrentThread(VirtualKey.Menu) & Windows.UI.Core.CoreVirtualKeyStates.Down) != 0)
                mods |= HudSettings.ModAlt;
            if ((Microsoft.UI.Input.InputKeyboardSource.GetKeyStateForCurrentThread(VirtualKey.Control) & Windows.UI.Core.CoreVirtualKeyStates.Down) != 0)
                mods |= HudSettings.ModCtrl;
            if ((Microsoft.UI.Input.InputKeyboardSource.GetKeyStateForCurrentThread(VirtualKey.Shift) & Windows.UI.Core.CoreVirtualKeyStates.Down) != 0)
                mods |= HudSettings.ModShift;
            if (vk == (int)VirtualKey.Tab && (mods == 0 || mods == HudSettings.ModShift || (mods & HudSettings.ModAlt) != 0))
                return;
            e.Handled = true;
            SaveHudHotkey(vk, mods);
        }

        private void HudHotkeyClearClick(object sender, RoutedEventArgs e) => SaveHudHotkey(0, 0);

        private void HudHotkeyResetClick(object sender, RoutedEventArgs e) => SaveHudHotkey(HudSettings.DefaultHotkeyVk, 0);

        private async void SaveHudHotkey(int vk, int mods)
        {
            hudHotkeyErrorKey = null;
            hudHotkeyErrorDetail = string.Empty;
            hudHotkeyWarningKey = null;
            hudHotkeyWarningDetail = string.Empty;
            hudHotkeySecondaryWarningKey = null;
            string invalid = HudSettings.ValidateHotkey(vk, mods, out string warning,
                (testVk, testMods) => HudSettings.ProbeGlobalHotkeyAvailable(windowHandle, testVk, testMods));
            if (invalid != null)
            {
                hudHotkeyErrorKey = invalid;
                RenderHud();
                return;
            }
            if (!hudSettings.SaveHotkey(vk, mods, out string saveErrorKey, out string saveErrorDetail))
            {
                hudHotkeyErrorKey = saveErrorKey;
                hudHotkeyErrorDetail = saveErrorDetail;
                RenderHud();
                return;
            }
            int seq = Interlocked.Increment(ref hudHotkeyPushSeq);
            if (!string.IsNullOrEmpty(hudSettings.LastCleanupWarningKey))
            {
                hudHotkeyWarningKey = hudSettings.LastCleanupWarningKey;
                hudHotkeyWarningDetail = hudSettings.LastCleanupWarningDetail ?? string.Empty;
                hudHotkeySecondaryWarningKey = warning;
            }
            else
            {
                hudHotkeyWarningKey = warning;
                hudHotkeyWarningDetail = string.Empty;
                hudHotkeySecondaryWarningKey = null;
            }
            RenderHud();
            if (!Demo && (hudManager.ConnectionState == HudConnectionState.Connected ||
                          hudManager.ConnectionState == HudConnectionState.Initializing))
            {
                if (seq != Volatile.Read(ref hudHotkeyPushSeq)) return;
                await hudManager.PushHotkeyAsync(vk, mods, CancellationToken.None);
                if (seq == Volatile.Read(ref hudHotkeyPushSeq)) RenderHud();
            }
        }
    }
}
