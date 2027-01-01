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
        private bool hudPollPausedForVisibility;
        private bool hudKnownIdleDisconnected;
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
                try
                {
                    var conn = hudManager.ConnectionState;
                    var action = UiContract.ComputeHudPollAction(
                        conn == HudConnectionState.Connected,
                        conn == HudConnectionState.Initializing,
                        windowHidden, currentPageKey);
                    if (action != UiContract.HudPollAction.Poll)
                    {
                        hudPollPausedForVisibility = action == UiContract.HudPollAction.PauseForVisibility;
                        hudPoll.Stop();
                        return;
                    }
                    await RefreshHudTickAsync();
                }
                catch (Exception ex)
                {
                    if (!closed && !closing) DiagLogger.LogException("HUD", "PollTick", ex);
                }
            };
            Closed += (_, _) =>
            {
                hudPoll.Stop();
                try { hudCts?.Cancel(); } catch { }
                hudCts?.Dispose();
                hudCts = null;
                // Explicitly leave the game's HUD state untouched on tool exit.
                hudManager.Dispose();
                hudSettings?.Dispose();
            };
        }

        private void SyncHudPollTimerState(HudConnectionState conn)
        {
            if (closed || closing || Demo || hudSettings == null)
            {
                hudPollPausedForVisibility = false;
                if (hudPoll.IsEnabled) hudPoll.Stop();
                return;
            }
            var action = UiContract.ComputeHudPollAction(
                conn == HudConnectionState.Connected,
                conn == HudConnectionState.Initializing,
                windowHidden, currentPageKey);
            if (action == UiContract.HudPollAction.Poll)
            {
                hudPollPausedForVisibility = false;
                if (!hudPoll.IsEnabled) hudPoll.Start();
            }
            else
            {
                hudPollPausedForVisibility = action == UiContract.HudPollAction.PauseForVisibility;
                if (hudPoll.IsEnabled) hudPoll.Stop();
            }
        }

        private async System.Threading.Tasks.Task RefreshHudTickAsync()
        {
            if (closed || closing || Demo || hudBusy || hudPolling) return;
            var engSnap = engine.CaptureSnapshot();
            string key = engSnap.IsRunning ? engSnap.ActiveGameKey : null;
            if (key == null)
            {
                hudManager.DetachLocal();
                hudPollPausedForVisibility = false;
                hudPoll.Stop();
                hudKnownIdleDisconnected = false;
                if (currentPageKey == "Game" && !windowHidden) RenderHud(false, hudManager.CaptureState());
                else gamePageDirty = true;
                return;
            }
            hudPolling = true;
            try
            {
                hudManager.SyncSessionIdentity(key);
                await hudManager.RefreshStatusAsync(CancellationToken.None);
                if (closed || closing) return;
                var state = hudManager.CaptureState();
                SyncHudPollTimerState(state.ConnectionState);
                if (currentPageKey == "Game" && !windowHidden) RenderHud(true, state);
                else gamePageDirty = true;
            }
            finally { hudPolling = false; }
        }

        private async void SyncHudPollForVisibility()
        {
            if (closed || closing || Demo || hudSettings == null) return;
            // Fast path: zero FFI work during idle page switching / hide-restore when HUD polling is inactive.
            if (!hudPoll.IsEnabled && !hudPollPausedForVisibility) return;
            try
            {
                var conn = hudManager.ConnectionState;
                var action = UiContract.ComputeHudPollAction(
                    conn == HudConnectionState.Connected,
                    conn == HudConnectionState.Initializing,
                    windowHidden, currentPageKey);
                if (action != UiContract.HudPollAction.Poll)
                {
                    if (hudPoll.IsEnabled || action == UiContract.HudPollAction.Stop)
                        hudPollPausedForVisibility = action == UiContract.HudPollAction.PauseForVisibility;
                    hudPoll.Stop();
                    return;
                }
                if (!hudPollPausedForVisibility) return;
                hudPollPausedForVisibility = false;
                if (!hudPoll.IsEnabled) hudPoll.Start();
                await RefreshHudTickAsync();
            }
            catch (Exception ex)
            {
                if (!closed && !closing) DiagLogger.LogException("HUD", "VisibilitySync", ex);
            }
        }

        private void RefreshHudSessionState(in FpsUnlockerEngine.EngineStateSnapshot eng, bool updateUi = true)
        {
            if (hudSettings == null || closed || closing) return;
            if (Demo)
            {
                if (updateUi) RenderHud(false);
                return;
            }
            string key = eng.IsRunning ? eng.ActiveGameKey : null;
            if (key == null && hudKnownIdleDisconnected)
            {
                if (updateUi) RenderHud(false, default);
                return;
            }
            var before = hudManager.CaptureState();
            hudManager.SyncSessionIdentity(key);
            var after = key == null && before.ActivePid == 0 && before.ConnectionState == HudConnectionState.Disconnected
                ? before
                : hudManager.CaptureState();
            if (after.ActivePid != before.ActivePid || after.ActiveCreated != before.ActiveCreated)
            {
                if (after.ActivePid == 0 ||
                    (after.ConnectionState != HudConnectionState.Connected &&
                     after.ConnectionState != HudConnectionState.Initializing))
                {
                    hudPollPausedForVisibility = false;
                    hudPoll.Stop();
                }
            }
            hudKnownIdleDisconnected = key == null &&
                after.ActivePid == 0 &&
                after.ConnectionState == HudConnectionState.Disconnected &&
                after.LastStatus == null &&
                string.IsNullOrEmpty(after.LastErrorKey);
            if (updateUi) RenderHud(key != null, after);
        }

        private void RenderHud()
        {
            if (hudSettings == null || HudStatusText == null) return;
            if (currentPageKey != "Game" || windowHidden) { gamePageDirty = true; return; }
            bool hasSession = false;
            if (!Demo)
            {
                var eng = engine.CaptureStatus();
                hasSession = eng.IsRunning;
            }
            RenderHud(hasSession, hudManager.CaptureState());
        }

        private void RenderHud(bool hasSession) => RenderHud(hasSession, hudManager.CaptureState());

        private void RenderHud(bool hasSession, in HudSessionManager.HudStateSnapshot hudState)
        {
            NativeCore.HudRuntimeActive = hudState.ConnectionState is HudConnectionState.Connected or HudConnectionState.Initializing;
            if (hudSettings == null || HudStatusText == null) return;
            string connLabel = hudState.ConnectionState switch
            {
                HudConnectionState.Connecting => Localization.T("正在连接…"),
                HudConnectionState.Initializing => Localization.T("正在初始化…"),
                HudConnectionState.Connected => Localization.T("已连接"),
                HudConnectionState.Unsupported => Localization.T("版本未通过自检"),
                HudConnectionState.AccessDenied => Localization.T("权限不足"),
                HudConnectionState.Error => Localization.T("连接异常"),
                _ => Localization.T("未连接")
            };
            var snap = hudState.LastStatus;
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
            if (!string.IsNullOrEmpty(hudState.LastErrorKey))
            {
                statusLine += "\n" + Localization.T(hudState.LastErrorKey);
            }
            SetText(HudStatusText, statusLine);

            bool connected = hudState.ConnectionState == HudConnectionState.Connected && snap != null && snap.SelfCheckOk;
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
                SetText(HudHotkeyStatus, Localization.T("聚焦输入框后按新快捷键即可修改。"));
                SetForeground(HudHotkeyStatus, (Microsoft.UI.Xaml.Media.Brush)Application.Current.Resources["TextFillColorSecondaryBrush"]);
            }
        }

        private void FinishHudAction(bool clearBusy, bool repaint = true)
        {
            if (clearBusy) hudBusy = false;
            if (closed || closing)
            {
                hudPollPausedForVisibility = false;
                if (hudPoll.IsEnabled) hudPoll.Stop();
                return;
            }
            var hudState = hudManager.CaptureState();
            SyncHudPollTimerState(hudState.ConnectionState);
            if (!repaint) return;
            if (currentPageKey != "Game" || windowHidden) { gamePageDirty = true; return; }
            bool hasSession = !Demo && engine.CaptureStatus().IsRunning;
            RenderHud(hasSession, hudState);
        }

        private async void HudConnectClick(object sender, RoutedEventArgs e)
        {
            if (Demo || hudBusy || closed || closing) return;
            hudKnownIdleDisconnected = false;
            var engSnap = engine.CaptureSnapshot();
            string key = engSnap.IsRunning ? engSnap.ActiveGameKey : null;
            if (key == null)
            {
                RefreshHudSessionState(in engSnap);
                return;
            }
            hudBusy = true;
            hudCts?.Cancel();
            hudCts?.Dispose();
            hudCts = new CancellationTokenSource();
            RenderHud();
            try
            {
                bool connected=await hudManager.ConnectOrSyncAsync(
                    key, HudAgentDllPath, hudSettings.HotkeyVk, hudSettings.HotkeyMods, true, hudCts.Token);
                if(!connected && !closed && !closing && !hudCts.IsCancellationRequested)
                    Status("HUD 连接失败，请核对权限并使用同一发行包修复组件。",true,false);
            }
            catch (OperationCanceledException) { }
            catch (Exception ex) { DiagLogger.LogException("HUD", "Connect", ex); }
            finally
            {
                FinishHudAction(clearBusy: true);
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
            catch (OperationCanceledException) { }
            catch (Exception ex) { DiagLogger.LogException("HUD", "Toggle", ex); }
            finally
            {
                FinishHudAction(clearBusy: true);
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
            catch (OperationCanceledException) { }
            catch (Exception ex) { DiagLogger.LogException("HUD", "Restore", ex); }
            finally
            {
                FinishHudAction(clearBusy: true);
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
            string invalid = HudSettings.ValidateHotkey(vk, mods, out string warning, windowHandle);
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
            if (Demo || hudManager.ConnectionState is not (HudConnectionState.Connected or HudConnectionState.Initializing)
                || seq != Volatile.Read(ref hudHotkeyPushSeq)) return;
            try
            {
                await hudManager.PushHotkeyAsync(vk, mods, CancellationToken.None);
            }
            catch (OperationCanceledException) { }
            catch (Exception ex) { DiagLogger.LogException("HUD", "Hotkey", ex); }
            finally
            {
                FinishHudAction(clearBusy: false, repaint: seq == Volatile.Read(ref hudHotkeyPushSeq));
            }
        }
    }
}
