using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;

namespace PetitPlanetFpsUnlocker;

internal enum Win32DialogResult
{
    None = 0,
    Ok = 1,
    Cancel = 2,
    Yes = 6,
    No = 7
}

internal enum Win32MessageButtons : uint
{
    Ok = 0x00000000,
    YesNo = 0x00000004,
    YesNoCancel = 0x00000003
}

internal enum Win32MessageIcon : uint
{
    None = 0x00000000,
    Warning = 0x00000030,
    Information = 0x00000040
}

internal enum Win32MessageDefault : uint
{
    Button1 = 0x00000000,
    Button2 = 0x00000100,
    Button3 = 0x00000200
}

internal static class Win32Desktop
{
    [StructLayout(LayoutKind.Sequential)]
    private struct HIGHCONTRASTW
    {
        public uint cbSize;
        public uint dwFlags;
        public IntPtr lpszDefaultScheme;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct OPENFILENAMEW
    {
        public uint lStructSize;
        public IntPtr hwndOwner;
        public IntPtr hInstance;
        public string lpstrFilter;
        public IntPtr lpstrCustomFilter;
        public uint nMaxCustFilter;
        public uint nFilterIndex;
        public IntPtr lpstrFile;
        public uint nMaxFile;
        public IntPtr lpstrFileTitle;
        public uint nMaxFileTitle;
        public string lpstrInitialDir;
        public string lpstrTitle;
        public uint Flags;
        public ushort nFileOffset;
        public ushort nFileExtension;
        public string lpstrDefExt;
        public IntPtr lCustData;
        public IntPtr lpfnHook;
        public string lpTemplateName;
        public IntPtr pvReserved;
        public uint dwReserved;
        public uint FlagsEx;
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern int MessageBoxW(IntPtr hWnd, string text, string caption, uint type);
    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool SystemParametersInfoW(uint uiAction, uint uiParam, ref HIGHCONTRASTW pvParam, uint fWinIni);
    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool OpenClipboard(IntPtr hWndNewOwner);
    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool CloseClipboard();
    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool EmptyClipboard();
    [DllImport("user32.dll", SetLastError = true)]
    private static extern IntPtr SetClipboardData(uint uFormat, IntPtr hMem);
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr GlobalAlloc(uint uFlags, nuint dwBytes);
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr GlobalLock(IntPtr hMem);
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GlobalUnlock(IntPtr hMem);
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr GlobalFree(IntPtr hMem);
    [DllImport("comdlg32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool GetOpenFileNameW(ref OPENFILENAMEW ofn);
    [DllImport("comdlg32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool GetSaveFileNameW(ref OPENFILENAMEW ofn);

    internal static Win32DialogResult ShowMessage(
        nint owner,
        string text,
        string caption,
        Win32MessageButtons buttons = Win32MessageButtons.Ok,
        Win32MessageIcon icon = Win32MessageIcon.None,
        Win32MessageDefault defaultButton = Win32MessageDefault.Button1)
    {
        uint flags = (uint)buttons | (uint)icon | (uint)defaultButton;
        int result = MessageBoxW(owner, text ?? string.Empty, caption ?? string.Empty, flags);
        if (result == 0)
            DiagLogger.LogWarning("UI", "Action=Config; Success=false");
        return (Win32DialogResult)result;
    }

    // Only explicit No discards edits; Yes requires persistence to succeed; Cancel/0/unknown/exceptions keep editing and restore window.
    internal static bool TryResolveUnsavedQuit(Func<Win32DialogResult> prompt, Func<bool> saveOnYes, out bool restoreWindow)
    {
        restoreWindow = true;
        Win32DialogResult choice;
        try
        {
            choice = prompt != null ? prompt() : Win32DialogResult.None;
        }
        catch (Exception ex)
        {
            DiagLogger.LogException("UI", "QuitPrompt", ex);
            return false;
        }
        if (choice == Win32DialogResult.No)
        {
            restoreWindow = false;
            return true;
        }
        if (choice == Win32DialogResult.Yes)
        {
            bool saved = false;
            try
            {
                saved = saveOnYes != null && saveOnYes();
            }
            catch (Exception ex)
            {
                DiagLogger.LogException("UI", "QuitSave", ex);
                saved = false;
            }
            if (saved)
            {
                restoreWindow = false;
                return true;
            }
            return false;
        }
        return false;
    }

    internal static bool ShouldHideToTray(bool trayRegistered, bool isCloseToTray, out bool minimizeInstead)
    {
        if (trayRegistered)
        {
            minimizeInstead = false;
            return true;
        }
        minimizeInstead = !isCloseToTray;
        return false;
    }

    internal static bool IsHighContrast()
    {
        var hc = new HIGHCONTRASTW { cbSize = (uint)Marshal.SizeOf<HIGHCONTRASTW>() };
        return SystemParametersInfoW(0x0042, hc.cbSize, ref hc, 0) && (hc.dwFlags & 1u) != 0;
    }

    internal static void SetClipboardText(string text)
    {
        if (text == null) throw new ArgumentNullException(nameof(text));
        bool opened = false;
        for (int attempt = 0; attempt < 10; attempt++)
        {
            if (OpenClipboard(IntPtr.Zero)) { opened = true; break; }
            if (attempt < 9) System.Threading.Thread.Sleep(25);
        }
        if (!opened)
            throw new InvalidOperationException("OpenClipboard failed.");
        try
        {
            if (!EmptyClipboard())
                throw new InvalidOperationException("EmptyClipboard failed.");
            int byteCount = checked((text.Length + 1) * 2);
            IntPtr hMem = GlobalAlloc(0x0042, (nuint)byteCount); // GHND = GMEM_MOVEABLE | GMEM_ZEROINIT
            if (hMem == IntPtr.Zero)
                throw new OutOfMemoryException("GlobalAlloc failed.");
            bool transferred = false;
            try
            {
                IntPtr ptr = GlobalLock(hMem);
                if (ptr == IntPtr.Zero)
                    throw new InvalidOperationException("GlobalLock failed.");
                try
                {
                    Marshal.Copy(text.ToCharArray(), 0, ptr, text.Length);
                    Marshal.WriteInt16(ptr, text.Length * 2, 0);
                }
                finally
                {
                    GlobalUnlock(hMem);
                }
                if (SetClipboardData(13, hMem) == IntPtr.Zero) // CF_UNICODETEXT
                    throw new InvalidOperationException("SetClipboardData failed.");
                transferred = true;
            }
            finally
            {
                if (!transferred) GlobalFree(hMem);
            }
        }
        finally
        {
            CloseClipboard();
        }
    }

    internal static bool PickOpenFile(nint owner, string filter, out string fileName)
    {
        fileName = null;
        const int maxChars = 32768;
        IntPtr buffer = Marshal.AllocHGlobal(maxChars * 2);
        try
        {
            Marshal.WriteInt16(buffer, 0);
            var ofn = new OPENFILENAMEW
            {
                lStructSize = (uint)Marshal.SizeOf<OPENFILENAMEW>(),
                hwndOwner = owner,
                lpstrFilter = filter,
                nFilterIndex = 1,
                lpstrFile = buffer,
                nMaxFile = maxChars,
                Flags = 0x00080000 | 0x00001000 | 0x00000800 | 0x00000008 // EXPLORER | FILEMUSTEXIST | PATHMUSTEXIST | NOCHANGEDIR
            };
            if (!GetOpenFileNameW(ref ofn)) return false;
            fileName = Marshal.PtrToStringUni(buffer);
            return !string.IsNullOrEmpty(fileName);
        }
        finally
        {
            Marshal.FreeHGlobal(buffer);
        }
    }

    internal static bool PickSaveFile(nint owner, string title, string defaultFileName, string filter, out string fileName, string defaultExt = null)
    {
        fileName = null;
        const int maxChars = 32768;
        IntPtr buffer = Marshal.AllocHGlobal(maxChars * 2);
        try
        {
            string seed = defaultFileName ?? string.Empty;
            int copyLen = Math.Min(seed.Length, maxChars - 1);
            if (copyLen > 0) Marshal.Copy(seed.ToCharArray(), 0, buffer, copyLen);
            Marshal.WriteInt16(buffer, copyLen * 2, 0);
            var ofn = new OPENFILENAMEW
            {
                lStructSize = (uint)Marshal.SizeOf<OPENFILENAMEW>(),
                hwndOwner = owner,
                lpstrTitle = title,
                lpstrFilter = filter,
                nFilterIndex = 1,
                lpstrFile = buffer,
                nMaxFile = maxChars,
                lpstrDefExt = defaultExt,
                Flags = 0x00080000 | 0x00000800 | 0x00000008 // EXPLORER | PATHMUSTEXIST | NOCHANGEDIR
            };
            if (!GetSaveFileNameW(ref ofn)) return false;
            fileName = Marshal.PtrToStringUni(buffer);
            return !string.IsNullOrEmpty(fileName);
        }
        finally
        {
            Marshal.FreeHGlobal(buffer);
        }
    }
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr GetModuleHandleW(string lpModuleName);
    [DllImport("user32.dll", EntryPoint = "LoadImageW", SetLastError = true)]
    private static extern IntPtr LoadImageResourceW(IntPtr hInst, IntPtr name, uint type, int cx, int cy, uint fuLoad);
    [DllImport("user32.dll")]
    private static extern int GetSystemMetrics(int nIndex);
    [DllImport("user32.dll")]
    private static extern int GetSystemMetricsForDpi(int nIndex, uint dpi);
    [DllImport("user32.dll")]
    private static extern uint GetDpiForWindow(IntPtr hwnd);
    [DllImport("user32.dll")]
    private static extern IntPtr SendMessageW(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);

    private const int SM_CXICON = 11;
    private const int SM_CYICON = 12;
    private const int SM_CXSMICON = 49;
    private const int SM_CYSMICON = 50;
    private const uint IMAGE_ICON = 1;
    private const uint LR_SHARED = 0x8000;
    private const uint WM_SETICON = 0x0080;
    private static readonly IntPtr IDI_APPLICATION = new(32512);

    /// <summary>
    /// Loads the application icon embedded in the host executable's PE resources (#32512,
    /// populated by &lt;ApplicationIcon&gt;) at the target window's per-monitor DPI without
    /// requiring a duplicate .ico file on disk.
    /// </summary>
    internal static IntPtr LoadEmbeddedAppIcon(bool small, bool shared, nint hwnd = 0)
    {
        IntPtr hModule = GetModuleHandleW(null);
        if (hModule == IntPtr.Zero) return IntPtr.Zero;
        uint dpi = hwnd != 0 ? GetDpiForWindow(hwnd) : 0;
        int cx = dpi != 0
            ? GetSystemMetricsForDpi(small ? SM_CXSMICON : SM_CXICON, dpi)
            : GetSystemMetrics(small ? SM_CXSMICON : SM_CXICON);
        int cy = dpi != 0
            ? GetSystemMetricsForDpi(small ? SM_CYSMICON : SM_CYICON, dpi)
            : GetSystemMetrics(small ? SM_CYSMICON : SM_CYICON);
        if (cx <= 0) cx = small ? 16 : 32;
        if (cy <= 0) cy = small ? 16 : 32;
        return LoadImageResourceW(hModule, IDI_APPLICATION, IMAGE_ICON, cx, cy, shared ? LR_SHARED : 0u);
    }

    internal static void SetWindowSmallIcon(nint hwnd, IntPtr hIcon)
    {
        if (hwnd != 0 && hIcon != IntPtr.Zero)
            SendMessageW(hwnd, WM_SETICON, IntPtr.Zero, hIcon);
    }
}

internal sealed class Win32TrayItem
{
    internal readonly uint Id;
    internal readonly Action OnClick;
    internal readonly List<Win32TrayItem> Children;
    internal readonly bool Translatable;
    internal string SourceText;
    internal string Text;
    internal bool Enabled;

    internal Win32TrayItem(uint id, string text, bool enabled, Action onClick, bool translatable = true, List<Win32TrayItem> children = null)
    {
        Id = id;
        SourceText = text ?? string.Empty;
        Text = translatable ? Localization.T(SourceText) : SourceText;
        Enabled = enabled;
        OnClick = onClick;
        Translatable = translatable;
        Children = children;
    }
}

internal sealed class Win32TrayHost : IDisposable
{
    internal const uint TrayCallbackMessage = 0x8050;
    private const uint TrayIconId = 1;
    private const uint NIM_ADD = 0x00000000;
    private const uint NIM_MODIFY = 0x00000001;
    private const uint NIM_DELETE = 0x00000002;
    private const uint NIF_MESSAGE = 0x00000001;
    private const uint NIF_ICON = 0x00000002;
    private const uint NIF_TIP = 0x00000004;
    private const uint MF_STRING = 0x00000000;
    private const uint MF_GRAYED = 0x00000001;
    private const uint MF_DISABLED = 0x00000002;
    private const uint MF_POPUP = 0x00000010;
    private const uint TPM_RIGHTBUTTON = 0x0002;
    private const uint TPM_RETURNCMD = 0x0100;
    private const uint TPM_NONOTIFY = 0x0080;
    private const uint WM_NULL = 0x0000;
    private const uint WM_CONTEXTMENU = 0x007B;
    private const uint WM_LBUTTONDBLCLK = 0x0203;
    private const uint WM_RBUTTONUP = 0x0205;
    private const int SM_CXSMICON = 49;
    private const int SM_CYSMICON = 50;
    private const uint IMAGE_ICON = 1;
    private const uint LR_LOADFROMFILE = 0x0010;
    private static readonly IntPtr IDI_APPLICATION = new(32512);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    internal struct NOTIFYICONDATAW
    {
        public uint cbSize;
        public IntPtr hWnd;
        public uint uID;
        public uint uFlags;
        public uint uCallbackMessage;
        public IntPtr hIcon;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)]
        public string szTip;
        public uint dwState;
        public uint dwStateMask;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)]
        public string szInfo;
        public uint uTimeoutOrVersion;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 64)]
        public string szInfoTitle;
        public uint dwInfoFlags;
        public Guid guidItem;
        public IntPtr hBalloonIcon;
    }

    internal delegate bool NotifyIconSender(uint message, ref NOTIFYICONDATAW data);
    private static readonly int[] DefaultRetryDelaysMs = { 500, 1000, 2000, 4000, 8000 };

    [StructLayout(LayoutKind.Sequential)]
    private struct POINT { public int X, Y; }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern bool Shell_NotifyIconW(uint dwMessage, ref NOTIFYICONDATAW data);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern uint RegisterWindowMessageW(string lpString);
    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr LoadImageW(IntPtr hInst, string name, uint type, int cx, int cy, uint fuLoad);
    [DllImport("user32.dll")]
    private static extern IntPtr LoadIconW(IntPtr hInst, IntPtr name);
    [DllImport("user32.dll")]
    private static extern bool DestroyIcon(IntPtr hIcon);
    [DllImport("user32.dll")]
    private static extern int GetSystemMetrics(int nIndex);
    [DllImport("user32.dll")]
    private static extern IntPtr CreatePopupMenu();
    [DllImport("user32.dll")]
    private static extern bool DestroyMenu(IntPtr hMenu);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern bool AppendMenuW(IntPtr hMenu, uint uFlags, nuint uIDNewItem, string lpNewItem);
    [DllImport("user32.dll")]
    private static extern bool GetCursorPos(out POINT lpPoint);
    [DllImport("user32.dll")]
    private static extern bool SetForegroundWindow(IntPtr hWnd);
    [DllImport("user32.dll")]
    private static extern uint TrackPopupMenuEx(IntPtr hMenu, uint uFlags, int x, int y, IntPtr hwnd, IntPtr lptpm);
    [DllImport("user32.dll")]
    private static extern bool PostMessageW(IntPtr hWnd, uint msg, nuint wp, nint lp);

    private readonly object sync = new();
    private readonly nint owner;
    private readonly uint taskbarCreatedMsg;
    private readonly NotifyIconSender sender;
    private readonly int[] retryDelaysMs;
    private readonly List<Win32TrayItem> items = new();
    private readonly Dictionary<uint, Win32TrayItem> byId = new();
    private uint nextId = 1001;
    private IntPtr iconHandle;
    private bool ownsIcon;
    private string tooltip = string.Empty;
    private bool desiredVisible;
    private bool added;
    private bool disposed;
    private bool retryScheduled;
    private int retryIndex;
    private int attempt;
    private System.Threading.Timer retryTimer;
    internal bool MenuEnabled = true;
    internal Action DoubleClicked;
    internal event Action<bool> RegistrationChanged;

    internal static uint RegisterTaskbarCreatedMessage() => RegisterWindowMessageW("TaskbarCreated");

    internal bool IsIconRegistered
    {
        get { lock (sync) return added && !disposed; }
    }

    internal bool IsRetryScheduled
    {
        get { lock (sync) return retryScheduled && !disposed; }
    }

    internal Win32TrayHost(nint ownerWindow, string iconPath, string initialTip,
        NotifyIconSender customSender = null, int[] customRetryDelaysMs = null, bool skipIconLoad = false)
    {
        owner = ownerWindow;
        sender = customSender ?? Shell_NotifyIconW;
        retryDelaysMs = customRetryDelaysMs ?? DefaultRetryDelaysMs;
        taskbarCreatedMsg = RegisterTaskbarCreatedMessage();
        tooltip = TruncateTip(initialTip);
        if (!skipIconLoad)
        {
            if (!string.IsNullOrEmpty(iconPath))
            {
                int cx = GetSystemMetrics(SM_CXSMICON);
                int cy = GetSystemMetrics(SM_CYSMICON);
                if (cx <= 0) cx = 16;
                if (cy <= 0) cy = 16;
                iconHandle = LoadImageW(IntPtr.Zero, iconPath, IMAGE_ICON, cx, cy, LR_LOADFROMFILE);
                ownsIcon = iconHandle != IntPtr.Zero;
            }
            if (iconHandle == IntPtr.Zero)
            {
                iconHandle = Win32Desktop.LoadEmbeddedAppIcon(small: true, shared: false, hwnd: owner);
                ownsIcon = iconHandle != IntPtr.Zero;
            }
            if (iconHandle == IntPtr.Zero)
                iconHandle = LoadIconW(IntPtr.Zero, IDI_APPLICATION);
        }
    }

    internal Win32TrayItem AddItem(string text, bool enabled, Action onClick, bool translatable = true)
    {
        var item = new Win32TrayItem(nextId++, text, enabled, onClick, translatable);
        items.Add(item);
        byId[item.Id] = item;
        return item;
    }

    internal Win32TrayItem AddSubmenu(string text)
    {
        var item = new Win32TrayItem(nextId++, text, true, null, true, new List<Win32TrayItem>());
        items.Add(item);
        byId[item.Id] = item;
        return item;
    }

    internal Win32TrayItem AddChild(Win32TrayItem parent, string text, Action onClick)
    {
        var child = new Win32TrayItem(nextId++, text, true, onClick, false);
        parent.Children.Add(child);
        byId[child.Id] = child;
        return child;
    }

    internal void SetItemText(Win32TrayItem item, string sourceText)
    {
        item.SourceText = sourceText ?? string.Empty;
        item.Text = item.Translatable ? Localization.T(item.SourceText) : item.SourceText;
    }

    internal Action BindLabels()
    {
        return () =>
        {
            foreach (var item in items)
                if (item.Translatable) item.Text = Localization.T(item.SourceText);
        };
    }

    private static string TruncateTip(string value)
    {
        if (string.IsNullOrEmpty(value)) return string.Empty;
        return value.Length > 127 ? value[..127] : value;
    }

    private void CancelRetryLocked()
    {
        attempt++;
        retryScheduled = false;
        retryIndex = 0;
        var t = retryTimer;
        retryTimer = null;
        t?.Dispose();
    }

    private void ScheduleNextRetryLocked()
    {
        if (disposed || !desiredVisible || added || retryIndex >= retryDelaysMs.Length)
        {
            retryScheduled = false;
            var old = retryTimer;
            retryTimer = null;
            old?.Dispose();
            return;
        }
        int delay = Math.Max(1, retryDelaysMs[retryIndex++]);
        retryScheduled = true;
        if (retryTimer == null)
            retryTimer = new System.Threading.Timer(OnRetryTimer, null, delay, System.Threading.Timeout.Infinite);
        else
            retryTimer.Change(delay, System.Threading.Timeout.Infinite);
    }

    private void OnRetryTimer(object state)
    {
        TryAddIcon(resetRetry: false, fromRetry: true);
    }

    private void NotifyRegistrationChanged(bool ok)
    {
        Action<bool> handler;
        lock (sync)
        {
            if (disposed) return;
            handler = RegistrationChanged;
        }
        handler?.Invoke(ok);
    }

    private bool TryAddIcon(bool resetRetry, bool fromRetry)
    {
        int current;
        NOTIFYICONDATAW data;
        lock (sync)
        {
            if (disposed || !desiredVisible) return false;
            if (added) return true;
            if (resetRetry) CancelRetryLocked();
            if (fromRetry && !retryScheduled) return false;
            current = ++attempt;
            data = BuildDataLocked();
        }
        bool ok = false;
        try { ok = sender(NIM_ADD, ref data); }
        catch { ok = false; }
        bool notify = false;
        bool notifyValue = false;
        bool cleanupGhost = false;
        lock (sync)
        {
            if (disposed || !desiredVisible)
            {
                cleanupGhost = ok;
            }
            else if (current != attempt)
            {
                // A newer Explorer rebuild or foreground request owns registration.
                return added;
            }
            else if (ok)
            {
                added = true;
                CancelRetryLocked();
                notify = true;
                notifyValue = true;
            }
            else
            {
                added = false;
                ScheduleNextRetryLocked();
                if (!fromRetry) { notify = true; notifyValue = false; }
            }
        }
        if (cleanupGhost)
        {
            try { sender(NIM_DELETE, ref data); } catch { }
            return false;
        }
        if (notify) NotifyRegistrationChanged(notifyValue);
        return ok;
    }

    internal void SetTooltip(string value)
    {
        string next = TruncateTip(value);
        NOTIFYICONDATAW data;
        lock (sync)
        {
            if (tooltip == next) return;
            tooltip = next;
            if (!desiredVisible || disposed || !added) return;
            data = BuildDataLocked();
        }
        bool ok = false;
        try { ok = sender(NIM_MODIFY, ref data); }
        catch { ok = false; }
        if (!ok)
        {
            bool shouldNotify = false;
            lock (sync)
            {
                if (!disposed && desiredVisible)
                {
                    if (added) { added = false; shouldNotify = true; }
                    if (!retryScheduled) { retryIndex = 0; ScheduleNextRetryLocked(); }
                }
            }
            if (shouldNotify) NotifyRegistrationChanged(false);
        }
    }

    internal bool SetVisible(bool show)
    {
        if (show)
        {
            lock (sync)
            {
                if (disposed) return false;
                desiredVisible = true;
                if (added) return true;
            }
            return TryAddIcon(resetRetry: true, fromRetry: false);
        }
        NOTIFYICONDATAW data;
        bool needDelete;
        lock (sync)
        {
            if (disposed) return false;
            desiredVisible = false;
            CancelRetryLocked();
            needDelete = added;
            added = false;
            data = BuildDataLocked();
        }
        if (needDelete)
        {
            try { sender(NIM_DELETE, ref data); } catch { }
        }
        return true;
    }

    internal bool EnsureVisible()
    {
        lock (sync)
        {
            if (disposed) return false;
            desiredVisible = true;
            if (added) return true;
        }
        return TryAddIcon(resetRetry: false, fromRetry: false);
    }

    private NOTIFYICONDATAW BuildDataLocked() => new()
    {
        cbSize = (uint)Marshal.SizeOf<NOTIFYICONDATAW>(),
        hWnd = owner,
        uID = TrayIconId,
        uFlags = NIF_MESSAGE | NIF_ICON | NIF_TIP,
        uCallbackMessage = TrayCallbackMessage,
        hIcon = iconHandle,
        szTip = tooltip ?? string.Empty,
        szInfo = string.Empty,
        szInfoTitle = string.Empty
    };

    internal bool HandleWindowMessage(uint msg, nint lp)
    {
        bool shouldRebuild = false;
        lock (sync)
        {
            if (disposed) return false;
            if (taskbarCreatedMsg != 0 && msg == taskbarCreatedMsg)
            {
                added = false;
                CancelRetryLocked();
                shouldRebuild = desiredVisible;
            }
        }
        if (taskbarCreatedMsg != 0 && msg == taskbarCreatedMsg)
        {
            if (shouldRebuild) TryAddIcon(resetRetry: true, fromRetry: false);
            return true;
        }
        if (msg != TrayCallbackMessage) return false;
        uint evt = (uint)(lp & 0xFFFF);
        if (evt == WM_LBUTTONDBLCLK)
            DoubleClicked?.Invoke();
        else if (evt is WM_RBUTTONUP or WM_CONTEXTMENU)
            ShowContextMenu();
        return true;
    }

    private void ShowContextMenu()
    {
        if (!MenuEnabled || disposed) return;
        IntPtr root = CreatePopupMenu();
        if (root == IntPtr.Zero) return;
        try
        {
            foreach (var item in items)
            {
                if (item.Children != null)
                {
                    IntPtr sub = CreatePopupMenu();
                    if (sub == IntPtr.Zero) continue;
                    foreach (var child in item.Children)
                    {
                        uint cFlags = MF_STRING | (child.Enabled ? 0u : MF_GRAYED | MF_DISABLED);
                        AppendMenuW(sub, cFlags, child.Id, child.Text);
                    }
                    uint pFlags = MF_POPUP | (item.Enabled ? 0u : MF_GRAYED | MF_DISABLED);
                    if (!AppendMenuW(root, pFlags, (nuint)sub.ToInt64(), item.Text))
                        DestroyMenu(sub);
                }
                else
                {
                    uint flags = MF_STRING | (item.Enabled ? 0u : MF_GRAYED | MF_DISABLED);
                    AppendMenuW(root, flags, item.Id, item.Text);
                }
            }
            if (!GetCursorPos(out var pt)) return;
            SetForegroundWindow(owner);
            uint chosen = TrackPopupMenuEx(root, TPM_RIGHTBUTTON | TPM_RETURNCMD | TPM_NONOTIFY, pt.X, pt.Y, owner, IntPtr.Zero);
            PostMessageW(owner, WM_NULL, 0, 0);
            if (!disposed && MenuEnabled && chosen != 0 && byId.TryGetValue(chosen, out var target) && target.Enabled)
                target.OnClick?.Invoke();
        }
        finally
        {
            DestroyMenu(root); // Destroying the root HMENU also destroys attached submenus.
        }
    }

    public void Dispose()
    {
        NOTIFYICONDATAW data;
        bool needDelete;
        IntPtr toDestroy = IntPtr.Zero;
        lock (sync)
        {
            if (disposed) return;
            disposed = true;
            desiredVisible = false;
            CancelRetryLocked();
            RegistrationChanged = null;
            needDelete = added;
            added = false;
            data = BuildDataLocked();
            if (ownsIcon && iconHandle != IntPtr.Zero)
            {
                toDestroy = iconHandle;
                iconHandle = IntPtr.Zero;
                ownsIcon = false;
            }
        }
        if (needDelete)
        {
            try { sender(NIM_DELETE, ref data); } catch { }
        }
        if (toDestroy != IntPtr.Zero)
            DestroyIcon(toDestroy);
    }
}
