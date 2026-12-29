using System;
using System.IO;
using System.Text;

namespace PetitPlanetFpsUnlocker
{
    // Main-edition-only preferences for the Game HUD module.
    // Thin adapter backed by Rust `petit_planet_core.dll` (`pp_hud_settings_*`, `pp_hud_validate_hotkey`).
    internal sealed class HudSettings : IDisposable
    {
        internal const int DefaultHotkeyVk = 0x79; // VK_F10
        internal const int ModAlt = 1;
        internal const int ModCtrl = 2;
        internal const int ModShift = 4;
        private const string FileName = "hud.ini";

        private readonly PpHudSettingsSafeHandle handle;

        internal string FilePath { get; }
        internal int HotkeyVk { get; private set; } = DefaultHotkeyVk;
        internal int HotkeyMods { get; private set; }
        internal bool SaveBlocked { get; private set; }
        internal string LastCleanupWarningKey { get; private set; }
        internal string LastCleanupWarningDetail { get; private set; } = string.Empty;

        private HudSettings(string filePath, PpHudSettingsSafeHandle handle)
        {
            FilePath = filePath;
            this.handle = handle;
            SyncFromNative();
        }

        internal static string DefaultFilePath =>
            Path.Combine(Path.GetDirectoryName(AppLifetime.ConfigPath), FileName);

        private void SyncFromNative()
        {
            if (handle == null || handle.IsInvalid || handle.IsClosed) return;
            if (NativeCore.pp_hud_settings_get(handle, out int vk, out int mods, out uint blocked) == NativeCore.PP_OK)
            {
                HotkeyVk = vk;
                HotkeyMods = mods;
                SaveBlocked = blocked != 0;
            }
        }

        internal static HudSettings Load(string path, out string warning)
        {
            var warnBuf = new byte[2048];
            int st = NativeCore.pp_hud_settings_load(
                NativeCore.ToUtf8Null(path ?? DefaultFilePath),
                out IntPtr ptr,
                warnBuf, (uint)warnBuf.Length, out uint wLen);
            warning = wLen > 0 ? NativeCore.DecodeUtf8(warnBuf, wLen) : null;
            if (st != NativeCore.PP_OK || ptr == IntPtr.Zero)
                throw new InvalidOperationException($"Failed to load native HUD settings (status={st}).");
            return new HudSettings(path ?? DefaultFilePath, new PpHudSettingsSafeHandle(ptr));
        }

        internal bool SaveHotkey(int vk, int mods, out string error)
        {
            bool ok = SaveHotkey(vk, mods, out string errorKey, out string errorDetail);
            error = ok ? null : (errorKey + errorDetail);
            return ok;
        }

        internal bool SaveHotkey(int vk, int mods, out string errorKey, out string errorDetail)
        {
            errorKey = null;
            errorDetail = string.Empty;
            LastCleanupWarningKey = null;
            LastCleanupWarningDetail = string.Empty;

            var ekBuf = new byte[1024];
            var edBuf = new byte[1024];
            var ckBuf = new byte[1024];
            var cdBuf = new byte[1024];
            int st = NativeCore.pp_hud_settings_save(
                handle, vk, mods,
                ekBuf, (uint)ekBuf.Length, out uint ekLen,
                edBuf, (uint)edBuf.Length, out uint edLen,
                ckBuf, (uint)ckBuf.Length, out uint ckLen,
                cdBuf, (uint)cdBuf.Length, out uint cdLen);
            SyncFromNative();
            if (ckLen > 0)
            {
                LastCleanupWarningKey = NativeCore.DecodeUtf8(ckBuf, ckLen);
                LastCleanupWarningDetail = cdLen > 0 ? NativeCore.DecodeUtf8(cdBuf, cdLen) : string.Empty;
            }
            if (st == NativeCore.PP_OK) return true;
            errorKey = ekLen > 0 ? NativeCore.DecodeUtf8(ekBuf, ekLen) : "保存 HUD 配置失败：";
            errorDetail = edLen > 0 ? NativeCore.DecodeUtf8(edBuf, edLen) : string.Empty;
            return false;
        }

        internal static string FormatHotkey(int vk, int mods)
        {
            if (vk <= 0) return Localization.T("未设置");
            var sb = new StringBuilder();
            if ((mods & ModCtrl) != 0) sb.Append("Ctrl+");
            if ((mods & ModAlt) != 0) sb.Append("Alt+");
            if ((mods & ModShift) != 0) sb.Append("Shift+");
            sb.Append(FormatKeyName(vk));
            return sb.ToString();
        }

        internal static string FormatKeyName(int vk)
        {
            if (vk >= 0x70 && vk <= 0x7B) return "F" + (vk - 0x6F);
            if (vk >= 0x41 && vk <= 0x5A) return ((char)vk).ToString();
            if (vk >= 0x30 && vk <= 0x39) return ((char)vk).ToString();
            return vk switch
            {
                0x09 => "Tab",
                0x1B => "Esc",
                0x20 => "Space",
                0xC0 => "`",
                0xBD => "-",
                0xBB => "=",
                0xDB => "[",
                0xDD => "]",
                _ => "VK_" + vk.ToString("X2")
            };
        }

        internal static string ValidateHotkey(int vk, int mods, out string warningKey, IntPtr hwnd)
        {
            var errBuf = new byte[1024];
            var warnBuf = new byte[1024];
            int st = NativeCore.pp_hud_validate_hotkey(
                vk, mods, hwnd,
                errBuf, (uint)errBuf.Length, out uint eLen,
                warnBuf, (uint)warnBuf.Length, out uint wLen);
            warningKey = wLen > 0 ? NativeCore.DecodeUtf8(warnBuf, wLen) : null;
            if (st == NativeCore.PP_OK) return null;
            return eLen > 0 ? NativeCore.DecodeUtf8(errBuf, eLen) : "快捷键参数无效。";
        }

        public void Dispose() => handle?.Dispose();
    }
}
