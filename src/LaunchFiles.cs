using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace PetitPlanetFpsUnlocker
{
    // One owner at a time: launch attempt, then monitoring worker. A confirmation
    // carries only values across the UI prompt, never a stream or a trust result.
    internal sealed class LaunchFiles : IDisposable, IAuthenticodeVerifier, IBinaryContentInspector
    {
        private readonly List<SafeFileHandle> directories = new List<SafeFileHandle>();
        private FileStream exe, dll;
        private string exePath, dllPath;
        internal string ImagePath { get; private set; }
        private string physicalImagePath, directoryPath;
        internal string Identity { get; private set; }
        internal string DisplayIdentity { get; private set; }

        private LaunchFiles() { }

        internal static LaunchFiles Open(string path, string unityPath)
        {
            var files = new LaunchFiles();
            try
            {
                files.exePath = path;
                files.dllPath = unityPath;
                files.exe = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.Read);
                files.dll = File.Open(unityPath, FileMode.Open, FileAccess.Read, FileShare.Read);
                files.physicalImagePath = FinalName(files.exe, 1); // resolved volume GUID path, independent of drive aliases
                files.directoryPath = Path.GetDirectoryName(files.physicalImagePath);
                files.ImagePath = FinalName(files.exe, 0);
                if (files.ImagePath.Length < 260 && files.ImagePath.StartsWith(@"\\?\", StringComparison.Ordinal))
                    files.ImagePath = files.ImagePath.Substring(4);
                if (!string.Equals(Path.GetFileName(files.ImagePath), Path.GetFileName(path), StringComparison.OrdinalIgnoreCase))
                    throw new IOException("实际 EXE 文件名与所选目标不一致。");
                files.PinDirectories();
                files.CheckNames();
                return files;
            }
            catch
            {
                files.Dispose();
                throw;
            }
        }

        internal string GetLaunchPath()
        {
            string plain = ImagePath.StartsWith(@"\\?\", StringComparison.Ordinal) ? ImagePath.Substring(4) : ImagePath;
            if (plain.Length < 260) return plain;
            var alias = new StringBuilder(32768);
            uint length = NativeMethods.GetShortPathNameW(ImagePath, alias, (uint)alias.Capacity);
            if (length == 0 || length >= alias.Capacity)
                throw new IOException("无法取得游戏 EXE 的短路径。", new Win32Exception());
            string candidate = alias.ToString();
            if (candidate.StartsWith(@"\\?\", StringComparison.Ordinal)) candidate = candidate.Substring(4);
            if (candidate.Length >= 260)
                throw new IOException("游戏 EXE 短路径仍达到或超过 260 个字符，已拒绝创建进程。");
            CheckFileId(@"\\?\" + candidate, exe);
            return candidate;
        }

        internal string GetWorkingDirectory()
        {
            string directory = Path.GetDirectoryName(ImagePath);
            if (directory.StartsWith(@"\\?\", StringComparison.Ordinal) && directory.Length - 4 < 260)
                return directory.Substring(4);
            if (directory.Length < 260) return directory;

            // CreateProcessW can reject an extended current directory with ERROR_DIRECTORY.
            // Use the existing DOS short name for the same pinned directory when available.
            var buffer = new StringBuilder(32768);
            uint count = NativeMethods.GetShortPathNameW(directory, buffer, (uint)buffer.Capacity);
            if (count > 0 && count < buffer.Capacity)
            {
                string shortName = buffer.ToString();
                if (shortName.StartsWith(@"\\?\", StringComparison.Ordinal)) shortName = shortName.Substring(4);
                if (shortName.Length < 260)
                {
                    CheckFileId(@"\\?\" + Path.Combine(shortName, Path.GetFileName(ImagePath)), exe);
                    return shortName;
                }
            }
            throw new IOException("游戏工作目录过长，Windows 未提供可用于启动的同目录短路径。");
        }

        private static string FinalName(FileStream stream, uint volumeFormat)
        {
            var name = new StringBuilder(32768);
            uint count = NativeMethods.GetFinalPathNameByHandleW(stream.SafeFileHandle, name, (uint)name.Capacity, volumeFormat);
            if (count == 0 || count >= name.Capacity)
                throw new IOException("无法确认本地文件的最终路径。", new Win32Exception());
            return name.ToString();
        }

        private void PinDirectories()
        {
            // Pin resolved ancestors against rename. OPEN_REPARSE_POINT lets us reject
            // a substituted junction on this physical path without following it.
            const uint traverseAndReadAttributes = 0x20 | 0x80;
            const uint backupSemantics = 0x02000000, openReparsePoint = 0x00200000;
            int rootEnd = physicalImagePath.IndexOf('\\', 4);
            if (!physicalImagePath.StartsWith(@"\\?\Volume{", StringComparison.Ordinal) || rootEnd < 0)
                throw new IOException("未能确认本地卷。");
            for (int i = physicalImagePath.IndexOf('\\', rootEnd + 1); i >= 0; i = physicalImagePath.IndexOf('\\', i + 1))
            {
                var directory = NativeMethods.CreateFileW(physicalImagePath.Substring(0, i), traverseAndReadAttributes, (uint)(FileShare.Read | FileShare.Write),
                    IntPtr.Zero, 3, backupSemantics | openReparsePoint, IntPtr.Zero);
                directories.Add(directory);
                NativeMethods.FileInformation info;
                if (directory.IsInvalid || !NativeMethods.GetFileInformationByHandle(directory, out info) ||
                    ((FileAttributes)info.Attributes & (FileAttributes.Directory | FileAttributes.ReparsePoint)) != FileAttributes.Directory)
                    throw new IOException("无法保护游戏目录的实际位置。", new Win32Exception());
            }
        }

        private static string FileId(FileStream stream)
        {
            NativeMethods.FileIdInformation id;
            const int fileIdInfo = 18;
            if (NativeMethods.GetFileInformationByHandleEx(stream.SafeFileHandle, fileIdInfo, out id, 24))
            {
                if (id.FileIdHigh == 0 && id.FileIdLow == 0) throw new IOException("卷未提供有效的文件标识。");
                return string.Format("{0:X16}:{1:X16}{2:X16}", id.VolumeSerialNumber, id.FileIdHigh, id.FileIdLow);
            }
            int error = System.Runtime.InteropServices.Marshal.GetLastWin32Error();
            if (error != 1 && error != 50 && error != 87)
                throw new IOException("无法读取文件标识。", new Win32Exception(error));
            // Volumes without FileIdInfo may expose the older volume serial + file index.
            NativeMethods.FileInformation info;
            if (!NativeMethods.GetFileInformationByHandle(stream.SafeFileHandle, out info) ||
                (info.FileIndexHigh == 0 && info.FileIndexLow == 0))
                throw new IOException("无法确认文件标识。", new Win32Exception());
            return string.Format("{0:X8}{1:X8}{2:X8}", info.VolumeSerialNumber, info.FileIndexHigh, info.FileIndexLow);
        }

        internal static bool SameFile(FileStream first, FileStream second)
        {
            return FileId(first) == FileId(second);
        }

        internal void CheckNames()
        {
            string expectedDll = Path.Combine(directoryPath, "UnityPlayer.dll");
            if (!string.Equals(FinalName(exe, 1), physicalImagePath, StringComparison.Ordinal) ||
                !string.Equals(FinalName(dll, 1), expectedDll, StringComparison.OrdinalIgnoreCase))
                throw new IOException("验证期间文件位置已变化，或两个文件未位于同一实际目录。");

            // Bind BOTH the selected names and the physical names consumed by the loader.
            CheckFileId(exePath, exe);
            CheckFileId(dllPath, dll);
            CheckFileId(ImagePath, exe);
            CheckFileId(physicalImagePath, exe);
            CheckFileId(expectedDll, dll);
        }

        private static void CheckFileId(string path, FileStream expected)
        {
            using (var current = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.Read))
                if (FileId(current) != FileId(expected))
                    throw new IOException("文件身份在验证期间已改变，已中止。");
        }

        private FileStream StreamFor(string path)
        {
            if (string.Equals(path, exePath, StringComparison.Ordinal)) return exe;
            if (string.Equals(path, dllPath, StringComparison.Ordinal)) return dll;
            throw new IOException("验证路径与已打开的文件不一致。");
        }

        public bool VerifyFile(string path, out int hr, out int lastError, out string cn, out string subject)
        {
            FileStream file = StreamFor(path);
            return FpsUnlockerEngine.WinTrustAuthenticodeVerifier.VerifyOpenFile(FinalName(file, 1), file,
                out hr, out lastError, out cn, out subject);
        }

        public bool VerifyPe64Header(string path, out string error)
        {
            return FpsUnlockerEngine.VerifyPe64Header(StreamFor(path), out error);
        }

        public void ReadAuxiliaryFileVersionInfo(string path, TargetIdentityInfo info, string displayName)
        {
            FpsUnlockerEngine.RealBinaryContentInspector.Instance.ReadAuxiliaryFileVersionInfo(
                FinalName(StreamFor(path), 1), info, displayName);
        }

        internal void CaptureIdentity(TargetIdentityInfo exeInfo, TargetIdentityInfo dllInfo)
        {
            string exeHash = Hash(exe), dllHash = Hash(dll);
            DisplayIdentity = Describe("PetitPlanet.exe", exeInfo, exeHash) + "\n" + Describe("UnityPlayer.dll", dllInfo, dllHash);
            Identity = physicalImagePath + "\n" + FileId(exe) + FileId(dll) + "\n" + exeInfo.TrustClassification + "\n" +
                dllInfo.TrustClassification + "\n" + DisplayIdentity;
        }

        private static string Describe(string name, TargetIdentityInfo info, string hash)
        {
            return name + "  CN=" + (string.IsNullOrEmpty(info.SignerCommonName) ? "（无可用发布者）" : info.SignerCommonName) +
                "\nSHA-256=" + hash;
        }

        private static string Hash(FileStream stream)
        {
            stream.Position = 0;
            using (var sha = SHA256.Create())
                return BitConverter.ToString(sha.ComputeHash(stream)).Replace("-", "");
        }

        internal bool Scan(out uint rva, out uint size, out string error)
        {
            dll.Position = 0;
            byte[] bytes = new byte[checked((int)dll.Length)];
            if (FpsUnlockerEngine.ReadExact(dll, bytes, 0, bytes.Length) != bytes.Length)
                throw new EndOfStreamException("未能完整读取已验签的 UnityPlayer.dll。");
            if (!FpsUnlockerEngine.ResolveFpsRvaFromBytes(bytes, out rva, out size, out instructionRva, out error)) return false;
            displacement = checked((int)((long)rva - instructionRva - 6));
            return true;
        }

        private ImageVerifier processImage, unityImage;
        internal ModuleResult Failure { get; private set; }
        private uint instructionRva;
        private int displacement;
        private readonly byte[] instruction = new byte[FpsUnlockerEngine.PrimaryPattern.Length];

        internal bool MatchesProcess(IntPtr process)
        {
            if (process == IntPtr.Zero || process == NativeMethods.INVALID_HANDLE_VALUE) return false;
            if (processImage == null) processImage = new ImageVerifier(exe, FinalName(exe, 2), physicalImagePath);
            bool ok = processImage.VerifyRunningProcessImageIdentity(process);
            Failure = processImage.Failure;
            return ok;
        }

        internal bool MatchesModule(IntPtr process, IntPtr moduleBase)
        {
            if (unityImage == null) unityImage = new ImageVerifier(dll, FinalName(dll, 2), FinalName(dll, 1));
            bool ok = unityImage.VerifyLoadedModuleIdentity(process, moduleBase);
            Failure = unityImage.Failure;
            return ok;
        }

        internal bool CanAccessTarget(IntPtr process, IntPtr moduleBase, IntPtr address)
        {
            Failure = ModuleResult.Fail(ModuleState.IdentityFailed, "Target/Instruction");
            if (instructionRva == 0 || instructionRva > int.MaxValue) return false;
            int error;
            if (!ImageVerifier.CheckRange(process, moduleBase, address, 4, ImageVerifier.RegionAccess.Data, out error))
            {
                Failure = ModuleResult.Fail(ModuleState.IdentityFailed, "VirtualQueryEx/Data", error);
                return false;
            }
            IntPtr code = IntPtr.Add(moduleBase, (int)instructionRva);
            IntPtr read;
            if (!ImageVerifier.CheckRange(process, moduleBase, code, instruction.Length, ImageVerifier.RegionAccess.Code, out error))
            {
                Failure = ModuleResult.Fail(ModuleState.IdentityFailed, "VirtualQueryEx/Instruction", error);
                return false;
            }
            if (!NativeMethods.ReadProcessMemory(process, code, instruction, instruction.Length, out read))
            {
                Failure = ModuleResult.Fail(ModuleState.IdentityFailed, "ReadProcessMemory/Instruction", Marshal.GetLastWin32Error());
                return false;
            }
            if (read.ToInt64() != instruction.Length || BitConverter.ToInt32(instruction, 2) != displacement ||
                code.ToInt64() + 6 + displacement != address.ToInt64()) return false;
            for (int i = 0; i < instruction.Length; i++)
            {
                int expected = FpsUnlockerEngine.PrimaryPattern[i];
                if (expected >= 0 && instruction[i] != expected) return false;
            }
            Failure = new ModuleResult();
            return true;
        }

        public void Dispose()
        {
            if (dll != null) dll.Dispose();
            if (exe != null) exe.Dispose();
            for (int i = directories.Count - 1; i >= 0; i--) directories[i].Dispose();
            directories.Clear();
        }
    }
}
