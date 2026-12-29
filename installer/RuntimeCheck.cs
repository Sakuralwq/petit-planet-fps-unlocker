// Isolated x64 setup helper. Runs only from Setup's temporary directory.
// 0 = usable, 10 = absent, 11 = incompatible, 12 = inconclusive.
using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using Microsoft.Win32;

internal static class RuntimeCheck
{
    const int Absent = 10, Incompatible = 11, Unknown = 12;
    const int PrevValid = 30, PrevMissing = 31, PrevEmpty = 32, PrevIncomplete = 33,
              PrevVolumeOffline = 34, PrevAccessDenied = 35, PrevInvalidPath = 36,
              PrevReparse = 37, PrevUnknown = 38;
    const int DestInvalidPath = 41, DestVolumeOffline = 42, DestAccessDenied = 43,
              DestReparse = 44, DestGameDir = 45, DestNotEmpty = 46, DestUpgradeInvalid = 47;
    const uint INVALID_FILE_ATTRIBUTES = 0xFFFFFFFF;
    const uint FILE_ATTRIBUTE_DIRECTORY = 0x10;
    const uint FILE_ATTRIBUTE_REPARSE_POINT = 0x400;
    const int ERROR_FILE_NOT_FOUND = 2, ERROR_PATH_NOT_FOUND = 3, ERROR_ACCESS_DENIED = 5,
              ERROR_INVALID_DRIVE = 15, ERROR_NOT_READY = 21, ERROR_SECTOR_NOT_FOUND = 27,
              ERROR_SHARING_VIOLATION = 32, ERROR_BAD_NETPATH = 53, ERROR_DEV_NOT_EXIST = 55,
              ERROR_DISK_CHANGE = 107, ERROR_PATH_BUSY = 148, ERROR_UNRECOGNIZED_VOLUME = 1005,
              ERROR_DEVICE_NOT_CONNECTED = 1167, ERROR_PRIVILEGE_NOT_HELD = 1314;

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct WIN32_FIND_DATAW
    {
        public uint dwFileAttributes;
        public System.Runtime.InteropServices.ComTypes.FILETIME ftCreationTime, ftLastAccessTime, ftLastWriteTime;
        public uint nFileSizeHigh, nFileSizeLow, dwReserved0, dwReserved1;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)]
        public string cFileName;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 14)]
        public string cAlternateFileName;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true, ExactSpelling = true)]
    static extern uint GetFileAttributesW(string lpFileName);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true, ExactSpelling = true)]
    static extern IntPtr FindFirstFileW(string lpFileName, out WIN32_FIND_DATAW lpFindFileData);
    [DllImport("kernel32.dll", ExactSpelling = true)]
    static extern bool FindClose(IntPtr hFindFile);
    static readonly IntPtr INVALID_HANDLE_VALUE = new IntPtr(-1);
    static readonly string Folder = AppDomain.CurrentDomain.BaseDirectory;

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    static extern IntPtr LoadLibraryEx(string name, IntPtr reserved, uint flags);
    [DllImport("kernel32.dll", CharSet = CharSet.Ansi, ExactSpelling = true)]
    static extern IntPtr GetProcAddress(IntPtr module, string name);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl, CharSet = CharSet.Unicode)]
    delegate int Initialize(string config, IntPtr options, out IntPtr context);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    delegate int Close(IntPtr context);

    static int Desktop()
    {
        // apphost checks environment overrides first. Never claim successful
        // detection against a different installation than the app will use.
        var root = Environment.GetEnvironmentVariable("DOTNET_ROOT_X64") ??
                   Environment.GetEnvironmentVariable("DOTNET_ROOT");
        if (string.IsNullOrEmpty(root))
        {
            using (var machine = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry32))
            using (var key = machine.OpenSubKey(@"SOFTWARE\dotnet\Setup\InstalledVersions\x64"))
                root = key == null ? null : key.GetValue("InstallLocation") as string;
            if (string.IsNullOrEmpty(root))
                root = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "dotnet");
        }
        if (!Path.IsPathRooted(root) || root.StartsWith(@"\\") || !Environment.Is64BitProcess) return Unknown;
        string host = Path.Combine(root, @"host\fxr");
        if (!Directory.Exists(host))
        {
            if (Directory.Exists(root) || Environment.GetEnvironmentVariable("DOTNET_ROOT_X64") != null ||
                Environment.GetEnvironmentVariable("DOTNET_ROOT") != null) return Unknown;
            return Directory.Exists(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86),
                @"dotnet\shared\Microsoft.NETCore.App")) ? Incompatible : Absent;
        }
        Version v;
        var dir = Directory.GetDirectories(host).Where(p => Version.TryParse(Path.GetFileName(p), out v))
            .OrderByDescending(p => Version.Parse(Path.GetFileName(p))).FirstOrDefault();
        if (dir == null) return Incompatible;
        var dll = LoadLibraryEx(Path.Combine(dir, "hostfxr.dll"), IntPtr.Zero, 0x1100);
        if (dll == IntPtr.Zero) return Unknown;
        var init = (Initialize)Marshal.GetDelegateForFunctionPointer(
            GetProcAddress(dll, "hostfxr_initialize_for_runtime_config"), typeof(Initialize));
        var close = (Close)Marshal.GetDelegateForFunctionPointer(GetProcAddress(dll, "hostfxr_close"), typeof(Close));
        IntPtr context;
        var status = init(Path.Combine(Folder, "PetitPlanetFpsUnlocker.runtimeconfig.json"), IntPtr.Zero, out context);
        if (status >= 0 && context != IntPtr.Zero)
        {
            close(context);
            return 0;
        }
        if ((uint)status != 0x80008096) return Unknown;
        var runtime = Path.Combine(root, @"shared\Microsoft.NETCore.App");
        var x86 = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86),
                               @"dotnet\shared\Microsoft.NETCore.App");
        return Directory.Exists(runtime) || Directory.Exists(x86) ? Incompatible : Absent;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    static extern int GetPackagesByPackageFamily(string family, ref uint count, IntPtr names,
        ref uint chars, IntPtr buffer);
    [DllImport("Microsoft.WindowsAppRuntime.Bootstrap.dll", ExactSpelling = true, CharSet = CharSet.Unicode)]
    static extern int MddBootstrapInitialize2(uint series, string tag, ulong minimum, uint options);
    [DllImport("Microsoft.WindowsAppRuntime.Bootstrap.dll", ExactSpelling = true)]
    static extern void MddBootstrapShutdown();

    static int WindowsApp()
    {
        // Same stable series and minimum as this project's NuGet-generated
        // MddBootstrapAutoInitializer, suppressing its standalone error dialog.
        int hr = MddBootstrapInitialize2(0x00020007, "", 0x0002000700020000UL, 0);
        if (hr >= 0) { MddBootstrapShutdown(); return 0; }
        if ((uint)hr != 0x80070490 && (uint)hr != 0x80073CF1 && (uint)hr != 0x80073D54) return Unknown;
        uint count = 0, chars = 0;
        int status = GetPackagesByPackageFamily("Microsoft.WindowsAppRuntime.2_8wekyb3d8bbwe",
            ref count, IntPtr.Zero, ref chars, IntPtr.Zero);
        if (status == 0 && count == 0) return Absent;
        if (status != 122 || count == 0 || count > 4096 || chars > 1048576) return Unknown;
        var names = Marshal.AllocHGlobal(checked((int)count * IntPtr.Size));
        var buffer = Marshal.AllocHGlobal(checked((int)chars * 2));
        try
        {
            status = GetPackagesByPackageFamily("Microsoft.WindowsAppRuntime.2_8wekyb3d8bbwe",
                ref count, names, ref chars, buffer);
            if (status != 0) return Unknown;
            for (int i = 0; i < count; i++)
            {
                var parts = Marshal.PtrToStringUni(Marshal.ReadIntPtr(names, i * IntPtr.Size)).Split('_');
                if (parts.Length < 3) return Unknown;
                if (parts[2] == "x64" && Version.Parse(parts[1]) >= new Version(2,7,2,0))
                    return Unknown; // Registered but unusable. Don't guess how to repair it.
            }
            return Incompatible;
        }
        finally { Marshal.FreeHGlobal(buffer); Marshal.FreeHGlobal(names); }
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct FileInfoNative { public uint size; public string path; public IntPtr handle, subject; }
    [StructLayout(LayoutKind.Sequential)]
    struct TrustData
    {
        public uint size;
        public IntPtr policy, sip;
        public uint ui, revoke, kind;
        public IntPtr file;
        public uint action;
        public IntPtr state, url;
        public uint flags, context;
        public IntPtr settings;
    }
    [DllImport("wintrust.dll", ExactSpelling = true)]
    static extern int WinVerifyTrust(IntPtr window, ref Guid action, ref TrustData data);

    static bool Trusted(string path, FileStream stream, string expected)
    {
        Guid action = new Guid("00AAC56B-CD44-11d0-8CC2-00C04FC295EE");
        var file = new FileInfoNative { size = (uint)Marshal.SizeOf(typeof(FileInfoNative)),
            path = path, handle = stream.SafeFileHandle.DangerousGetHandle() };
        var trust = new TrustData { size = (uint)Marshal.SizeOf(typeof(TrustData)),
            ui = 2, revoke = 1, kind = 1, flags = 0x80, action = 1,
            file = Marshal.AllocHGlobal((int)file.size) };
        Marshal.StructureToPtr(file, trust.file, false);
        try
        {
            if (WinVerifyTrust(new IntPtr(-1), ref action, ref trust) != 0) return false;
            using (var signed = X509Certificate.CreateFromSignedFile(path))
            using (var cert = new X509Certificate2(signed))
                return cert.Subject == expected;
        }
        finally
        {
            if (trust.state != IntPtr.Zero) { trust.action = 2; WinVerifyTrust(new IntPtr(-1), ref action, ref trust); }
            Marshal.DestroyStructure(trust.file, typeof(FileInfoNative));
            Marshal.FreeHGlobal(trust.file);
        }
    }

    static int Install(bool dotnet, bool verifyOnly)
    {
        string path = Path.Combine(Folder, dotnet ? "DesktopRuntime.exe" : "WindowsAppRuntimeInstall.exe");
        string expected = dotnet ? "CB64D47D25E65B95D9A33ACACABC8742BF432DB2CC687E0642765566FC3A3FD3"
                                 : "868F590FB7C3D714F00DE4131B2C2B7108147FE3F52E4C6CB00A343918305F4F";
        string signer = (dotnet ? "CN=.NET" : "CN=Microsoft Corporation") +
                        ", O=Microsoft Corporation, L=Redmond, S=Washington, C=US";
        using (var stream = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.Read))
        using (var hash = SHA256.Create())
        {
            if (BitConverter.ToString(hash.ComputeHash(stream)).Replace("-", "") != expected) return 20;
            stream.Position = 0;
            if (!Trusted(path, stream, signer)) return 21;
            if (verifyOnly) return 0;
            var info = new ProcessStartInfo(path, dotnet ? "/install /quiet /norestart" : "--quiet")
            {
                WorkingDirectory = Folder, UseShellExecute = true,
                Verb = dotnet ? "runas" : "open", WindowStyle = ProcessWindowStyle.Hidden
            };
            using (var child = Process.Start(info))
            {
                if (child == null || !child.WaitForExit(900000)) return 22;
                return child.ExitCode;
            }
        }
    }

    static bool IsOfflineWin32Error(int err)
    {
        return err == ERROR_INVALID_DRIVE || err == ERROR_NOT_READY || err == ERROR_SECTOR_NOT_FOUND ||
               err == ERROR_BAD_NETPATH || err == ERROR_DEV_NOT_EXIST || err == ERROR_DISK_CHANGE ||
               err == ERROR_PATH_BUSY || err == ERROR_UNRECOGNIZED_VOLUME || err == ERROR_DEVICE_NOT_CONNECTED;
    }

    static bool IsAccessWin32Error(int err)
    {
        return err == ERROR_ACCESS_DENIED || err == ERROR_PRIVILEGE_NOT_HELD || err == ERROR_SHARING_VIOLATION;
    }

    static bool TryNormalizeLocalPath(string path, out string full, out int failCode, bool prevMode)
    {
        full = null;
        int invalid = prevMode ? PrevInvalidPath : DestInvalidPath;
        int offline = prevMode ? PrevVolumeOffline : DestVolumeOffline;
        int denied = prevMode ? PrevAccessDenied : DestAccessDenied;
        failCode = invalid;
        if (string.IsNullOrEmpty(path) || path.Length < 4 ||
            !((path[0] >= 'A' && path[0] <= 'Z') || (path[0] >= 'a' && path[0] <= 'z')) ||
            path[1] != ':' || path[2] != '\\' || path.IndexOf(':', 2) >= 0 ||
            path.IndexOf('/') >= 0 || path.IndexOf('"') >= 0) return false;
        for (int i = 0; i < path.Length; i++)
            if (path[i] < 32) return false;
        string trimmed = path.Length > 3 && path.EndsWith("\\", StringComparison.Ordinal)
            ? path.Substring(0, path.Length - 1) : path;
        if (trimmed.Length < 4 || trimmed.EndsWith("\\", StringComparison.Ordinal)) return false;
        foreach (var seg in trimmed.Substring(3).Split('\\'))
        {
            if (seg.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 ||
                System.Text.RegularExpressions.Regex.IsMatch(seg.Split('.')[0].TrimEnd(),
                    @"^(CON|PRN|AUX|NUL|CONIN\$|CONOUT\$|(?:COM|LPT)[1-9\u00B9\u00B2\u00B3])$",
                    System.Text.RegularExpressions.RegexOptions.IgnoreCase | System.Text.RegularExpressions.RegexOptions.CultureInvariant) ||
                seg.Length == 0 || seg == "." || seg == ".." ||
                seg.EndsWith(" ", StringComparison.Ordinal) || seg.EndsWith(".", StringComparison.Ordinal))
                return false;
        }
        try
        {
            full = Path.GetFullPath(trimmed);
        }
        catch (Exception) { return false; }
        if (full.Length < 4 || full.IndexOf(':', 2) >= 0) return false;
        try
        {
            var root = Path.GetPathRoot(full);
            var drive = new DriveInfo(root);
            var dtype = drive.DriveType;
            if (dtype == DriveType.NoRootDirectory || dtype == DriveType.Unknown)
            {
                failCode = offline;
                return false;
            }
            if (!drive.IsReady)
            {
                failCode = offline;
                return false;
            }
            if (dtype != DriveType.Fixed)
            {
                failCode = invalid;
                return false;
            }
        }
        catch (DriveNotFoundException) { failCode = offline; return false; }
        catch (UnauthorizedAccessException) { failCode = denied; return false; }
        catch (IOException) { failCode = offline; return false; }
        return true;
    }

    static int ProbeDirectoryReadable(string dir, out bool isEmpty, bool prevMode)
    {
        isEmpty = true;
        int offline = prevMode ? PrevVolumeOffline : DestVolumeOffline;
        int denied = prevMode ? PrevAccessDenied : DestAccessDenied;
        int unknown = prevMode ? PrevUnknown : Unknown;
        string pattern = dir.EndsWith("\\", StringComparison.Ordinal) ? dir + "*" : dir + "\\*";
        WIN32_FIND_DATAW data;
        IntPtr handle = FindFirstFileW(pattern, out data);
        if (handle == INVALID_HANDLE_VALUE)
        {
            int err = Marshal.GetLastWin32Error();
            if (err == ERROR_FILE_NOT_FOUND) { isEmpty = true; return 0; }
            if (IsAccessWin32Error(err)) return denied;
            if (IsOfflineWin32Error(err)) return offline;
            return unknown;
        }
        try
        {
            // FindFirstFileW returns '.' and '..' first on NTFS; check for any real entry (including hidden/system).
            if (data.cFileName != "." && data.cFileName != "..")
            {
                isEmpty = false;
                return 0;
            }
            while (FindNextFileW(handle, out data))
            {
                if (data.cFileName != "." && data.cFileName != "..")
                {
                    isEmpty = false;
                    return 0;
                }
            }
            int nextErr = Marshal.GetLastWin32Error();
            if (nextErr != 0 && nextErr != ERROR_NO_MORE_FILES)
            {
                if (IsAccessWin32Error(nextErr)) return denied;
                if (IsOfflineWin32Error(nextErr)) return offline;
                return unknown;
            }
            isEmpty = true;
            return 0;
        }
        finally
        {
            FindClose(handle);
        }
    }

    const int ERROR_NO_MORE_FILES = 18;
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true, ExactSpelling = true)]
    static extern bool FindNextFileW(IntPtr hFindFile, out WIN32_FIND_DATAW lpFindFileData);

    static int InspectAncestors(string fullPath, out string nearestExistingDir, out bool targetExists, out uint targetAttrs, bool prevMode)
    {
        nearestExistingDir = null;
        targetExists = false;
        targetAttrs = INVALID_FILE_ATTRIBUTES;
        int invalid = prevMode ? PrevInvalidPath : DestGameDir;
        int offline = prevMode ? PrevVolumeOffline : DestVolumeOffline;
        int denied = prevMode ? PrevAccessDenied : DestAccessDenied;
        int reparse = prevMode ? PrevReparse : DestReparse;
        int fileOccupied = prevMode ? PrevIncomplete : DestNotEmpty;
        int unknown = prevMode ? PrevUnknown : Unknown;

        var cur = new DirectoryInfo(fullPath);
        if (cur.Parent == null) return prevMode ? PrevInvalidPath : DestInvalidPath;
        bool isTarget = true;
        for (; cur != null; cur = cur.Parent)
        {
            uint attrs = GetFileAttributesW(cur.FullName);
            if (attrs == INVALID_FILE_ATTRIBUTES)
            {
                int err = Marshal.GetLastWin32Error();
                if (err == ERROR_FILE_NOT_FOUND || err == ERROR_PATH_NOT_FOUND)
                {
                    isTarget = false;
                    continue;
                }
                if (IsAccessWin32Error(err)) return denied;
                if (IsOfflineWin32Error(err)) return offline;
                return unknown;
            }
            if ((attrs & FILE_ATTRIBUTE_REPARSE_POINT) != 0) return reparse;
            if ((attrs & FILE_ATTRIBUTE_DIRECTORY) == 0) return fileOccupied;
            if (isTarget)
            {
                targetExists = true;
                targetAttrs = attrs;
            }
            if (nearestExistingDir == null) nearestExistingDir = cur.FullName;

            foreach (var marker in new[] { "PetitPlanet.exe", "UnityPlayer.dll" })
            {
                string markerPath = Path.Combine(cur.FullName, marker);
                uint ma = GetFileAttributesW(markerPath);
                if (ma == INVALID_FILE_ATTRIBUTES)
                {
                    int merr = Marshal.GetLastWin32Error();
                    if (merr == ERROR_FILE_NOT_FOUND || merr == ERROR_PATH_NOT_FOUND) continue;
                    if (IsAccessWin32Error(merr)) return denied;
                    if (IsOfflineWin32Error(merr)) return offline;
                    return unknown;
                }
                if ((ma & FILE_ATTRIBUTE_DIRECTORY) == 0) return invalid;
            }
            isTarget = false;
        }
        return nearestExistingDir == null ? offline : 0;
    }

    static bool IsValidUninsStem(string stem)
    {
        if (string.IsNullOrEmpty(stem) || stem.Length != 8) return false;
        if (!stem.StartsWith("unins", StringComparison.OrdinalIgnoreCase)) return false;
        return stem[5] >= '0' && stem[5] <= '9' &&
               stem[6] >= '0' && stem[6] <= '9' &&
               stem[7] >= '0' && stem[7] <= '9';
    }

    static int InspectInstallMarkers(string dir, string expectedUninsStem, out bool hasReparseChild, out bool hasValidExe, out bool hasValidUninsDat, out bool isEmpty, bool prevMode)
    {
        hasReparseChild = false;
        hasValidExe = false;
        hasValidUninsDat = false;
        isEmpty = true;
        int offline = prevMode ? PrevVolumeOffline : DestVolumeOffline;
        int denied = prevMode ? PrevAccessDenied : DestAccessDenied;
        int unknown = prevMode ? PrevUnknown : Unknown;

        // Only a matching, non-empty Inno pair (and matching registered uninsNNN stem when specified)
        // is an upgrade marker.
        var uninstallers = new System.Collections.Generic.HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var dataFiles = new System.Collections.Generic.HashSet<string>(StringComparer.OrdinalIgnoreCase);
        string pattern = dir.EndsWith("\\", StringComparison.Ordinal) ? dir + "*" : dir + "\\*";
        WIN32_FIND_DATAW data;
        IntPtr handle = FindFirstFileW(pattern, out data);
        if (handle == INVALID_HANDLE_VALUE)
        {
            int err = Marshal.GetLastWin32Error();
            if (err == ERROR_FILE_NOT_FOUND) { isEmpty = true; return 0; }
            if (IsAccessWin32Error(err)) return denied;
            if (IsOfflineWin32Error(err)) return offline;
            return unknown;
        }
        try
        {
            do
            {
                string name = data.cFileName;
                if (name == "." || name == "..") continue;
                isEmpty = false;
                if ((data.dwFileAttributes & FILE_ATTRIBUTE_REPARSE_POINT) != 0)
                {
                    hasReparseChild = true;
                    continue;
                }
                if ((data.dwFileAttributes & FILE_ATTRIBUTE_DIRECTORY) != 0) continue;
                if (data.nFileSizeLow == 0 && data.nFileSizeHigh == 0) continue;
                if (string.Equals(name, "PetitPlanetFpsUnlocker.exe", StringComparison.OrdinalIgnoreCase))
                    hasValidExe = true;
                else if (name.Length == 12 && IsValidUninsStem(name.Substring(0, 8)))
                {
                    if (name.EndsWith(".dat", StringComparison.OrdinalIgnoreCase)) dataFiles.Add(name.Substring(0, 8));
                    if (name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) uninstallers.Add(name.Substring(0, 8));
                }
            } while (FindNextFileW(handle, out data));
            int nextErr = Marshal.GetLastWin32Error();
            if (nextErr != 0 && nextErr != ERROR_NO_MORE_FILES)
            {
                if (IsAccessWin32Error(nextErr)) return denied;
                if (IsOfflineWin32Error(nextErr)) return offline;
                return unknown;
            }
            hasValidUninsDat = expectedUninsStem != null
                ? (uninstallers.Contains(expectedUninsStem) && dataFiles.Contains(expectedUninsStem))
                : uninstallers.Overlaps(dataFiles);
            return 0;
        }
        finally
        {
            FindClose(handle);
        }
    }

    static int InspectPrevious(string path, string expectedUninsStem)
    {
        if (expectedUninsStem != null && !IsValidUninsStem(expectedUninsStem)) return PrevUnknown;
        string full;
        int code;
        if (!TryNormalizeLocalPath(path, out full, out code, true)) return code;
        string nearest;
        bool exists;
        uint attrs;
        int anc = InspectAncestors(full, out nearest, out exists, out attrs, true);
        if (anc != 0) return anc;
        if (!exists)
        {
            bool parentEmpty;
            int pr = ProbeDirectoryReadable(nearest, out parentEmpty, true);
            if (pr != 0) return pr;
            return PrevMissing;
        }
        bool hasReparse, hasExe, hasDat, isEmpty;
        int mr = InspectInstallMarkers(full, expectedUninsStem, out hasReparse, out hasExe, out hasDat, out isEmpty, true);
        if (mr != 0) return mr;
        if (isEmpty) return PrevEmpty;
        if (hasReparse) return PrevReparse;
        if (hasExe && hasDat) return PrevValid;
        return PrevIncomplete;
    }

    static int Destination(string path, bool upgrade, string expectedUninsStem)
    {
        if (upgrade && expectedUninsStem != null && !IsValidUninsStem(expectedUninsStem)) return Unknown;
        string full;
        int code;
        if (!TryNormalizeLocalPath(path, out full, out code, false)) return code;
        string nearest;
        bool exists;
        uint attrs;
        int anc = InspectAncestors(full, out nearest, out exists, out attrs, false);
        if (anc != 0) return anc;
        if (exists)
        {
            bool hasReparse, hasExe, hasDat, isEmpty;
            int mr = InspectInstallMarkers(full, upgrade ? expectedUninsStem : null, out hasReparse, out hasExe, out hasDat, out isEmpty, false);
            if (mr != 0) return mr;
            if (!upgrade && !isEmpty) return DestNotEmpty;
            if (upgrade)
            {
                if (hasReparse) return DestReparse;
                if (!hasExe || !hasDat) return DestUpgradeInvalid;
            }
        }
        else if (upgrade)
        {
            return DestUpgradeInvalid;
        }

        try
        {
            var probe = Path.Combine(nearest, Path.GetRandomFileName());
            using (new FileStream(probe, FileMode.CreateNew, FileAccess.Write, FileShare.None,
                                  4096, FileOptions.DeleteOnClose)) { }
        }
        catch (UnauthorizedAccessException) { return DestAccessDenied; }
        catch (DirectoryNotFoundException) { return DestVolumeOffline; }
        catch (IOException ex)
        {
            int win32 = ex.HResult & 0xFFFF;
            if (IsAccessWin32Error(win32)) return DestAccessDenied;
            if (IsOfflineWin32Error(win32)) return DestVolumeOffline;
            return Unknown;
        }
        return 0;
    }

    static int Main(string[] args)
    {
        try
        {
            if (args.Length == 2 || args.Length == 3)
            {
                if (args[0] == "inspect-prev")
                    return InspectPrevious(args[1], args.Length == 3 ? args[2] : null);
                if (args[0] == "fresh" && args.Length == 2)
                    return Destination(args[1], false, null);
                if (args[0] == "upgrade")
                    return Destination(args[1], true, args.Length == 3 ? args[2] : null);
                return Unknown;
            }
            if (args.Length != 1 || !Environment.Is64BitProcess) return Unknown;
            switch (args[0])
            {
                case "desktop": return Desktop();
                case "app": return WindowsApp();
                case "verify-desktop": return Install(true, true);
                case "verify-app": return Install(false, true);
                case "install-desktop": return Install(true, false);
                case "install-app": return Install(false, false);
                default: return Unknown;
            }
        }
        catch (UnauthorizedAccessException) { return (args.Length >= 2 && args[0] == "inspect-prev") ? PrevAccessDenied : DestAccessDenied; }
        catch (System.ComponentModel.Win32Exception e) { return e.NativeErrorCode == 1223 ? 1223 : Unknown; }
        catch (Exception) { return (args.Length >= 2 && args[0] == "inspect-prev") ? PrevUnknown : Unknown; }
    }
}
