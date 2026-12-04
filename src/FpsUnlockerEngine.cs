using System;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;

namespace PetitPlanetFpsUnlocker
{
    /// <summary>
    /// Locates Unity's Application.targetFrameRate variable in UnityPlayer.dll via PE pattern scanning,
    /// launches the game process, and keeps the target frame rate applied while the game runs.
    /// </summary>
    public sealed class FpsUnlockerEngine : IDisposable
    {
        private const int ModuleWaitTimeoutSeconds = 60;
        private const int ModulePollIntervalMs = 250;
        private const int FpsPollIntervalMs = 1000;
        private const int MaxConsecutiveWriteErrors = 5;
        private const int MaxConsecutiveReadErrors = 30;
        private const int SaneMaxReadFps = 1000;

        // Byte signature in Unity 2022.3.x UnityPlayer.dll (.text) where Application.targetFrameRate is loaded
        // and divided into 1.0f to compute target frame time. Wildcards are represented by -1.
        //
        // 8B 05 ?? ?? ?? ??       mov eax, [rip + disp32]  ; g_TargetFrameRate
        // 0F 5B C9                cvtdq2ps xmm1, xmm1
        // F3 0F 59 0D ?? ?? ?? ?? mulss xmm1, [rip + ...]
        // F3 0F 58 C8             addss xmm1, xmm0
        // F3 0F 11 4B 1C          movss [rbx+0x1C], xmm1
        // 85 C0                   test eax, eax
        // 7E ??                   jle +??
        // F3 0F 10 0D ?? ?? ?? ?? movss xmm1, [rip + 1.0f]
        // 66 0F 6E C0             movd xmm0, eax
        // 0F 5B C0                cvtdq2ps xmm0, xmm0
        // F3 0F 5E C8             divss xmm1, xmm0         ; 1.0f / targetFrameRate
        private static readonly int[] PrimaryPattern = new int[]
        {
            0x8B, 0x05, -1, -1, -1, -1,
            0x0F, 0x5B, 0xC9,
            0xF3, 0x0F, 0x59, 0x0D, -1, -1, -1, -1,
            0xF3, 0x0F, 0x58, 0xC8,
            0xF3, 0x0F, 0x11, 0x4B, 0x1C,
            0x85, 0xC0,
            0x7E, -1,
            0xF3, 0x0F, 0x10, 0x0D, -1, -1, -1, -1,
            0x66, 0x0F, 0x6E, 0xC0,
            0x0F, 0x5B, 0xC0,
            0xF3, 0x0F, 0x5E, 0xC8
        };

        private volatile int _targetFps = AppConfig.DefaultFps;
        private volatile bool _stopRequested;
        private Thread _workerThread;
        private IntPtr _hProcess = IntPtr.Zero;

        public event Action<string, bool> StatusChanged;
        public event Action GameExited;

        public int TargetFps
        {
            get { return _targetFps; }
            set { _targetFps = Math.Max(AppConfig.MinFps, Math.Min(AppConfig.MaxFps, value)); }
        }

        public bool IsRunning
        {
            get { return _workerThread != null && _workerThread.IsAlive; }
        }

        /// <summary>
        /// Parses UnityPlayer.dll on disk and returns the RVA of Unity's internal targetFrameRate int32.
        /// Validates that the resolved RVA lies in .data and is initialized to -1.
        /// </summary>
        public static bool ResolveFpsRva(string unityPlayerDllPath, out uint fpsRva, out string unityVersion, out string error)
        {
            fpsRva = 0;
            unityVersion = string.Empty;
            error = null;

            if (!File.Exists(unityPlayerDllPath))
            {
                error = "未找到 UnityPlayer.dll：" + unityPlayerDllPath;
                return false;
            }

            try
            {
                var fvi = FileVersionInfo.GetVersionInfo(unityPlayerDllPath);
                unityVersion = string.IsNullOrEmpty(fvi.ProductVersion) ? fvi.FileVersion : fvi.ProductVersion;
            }
            catch
            {
                unityVersion = "未知版本";
            }

            byte[] data;
            try
            {
                data = File.ReadAllBytes(unityPlayerDllPath);
            }
            catch (Exception ex)
            {
                error = "读取 UnityPlayer.dll 失败：" + ex.Message;
                return false;
            }

            if (data.Length < 0x200)
            {
                error = "UnityPlayer.dll 文件异常。";
                return false;
            }

            int peOff = BitConverter.ToInt32(data, 0x3C);
            if (peOff < 0 || peOff + 24 >= data.Length ||
                data[peOff] != 'P' || data[peOff + 1] != 'E' || data[peOff + 2] != 0 || data[peOff + 3] != 0)
            {
                error = "无效的 PE 文件头。";
                return false;
            }

            ushort numSections = BitConverter.ToUInt16(data, peOff + 6);
            ushort optHeaderSize = BitConverter.ToUInt16(data, peOff + 20);
            int secTableOff = peOff + 24 + optHeaderSize;

            uint textVa = 0, textRaw = 0, textRawSize = 0;
            uint dataVa = 0, dataVSize = 0, dataRaw = 0, dataRawSize = 0;

            for (int i = 0; i < numSections; i++)
            {
                int off = secTableOff + i * 40;
                if (off + 40 > data.Length)
                    break;

                string name = Encoding.ASCII.GetString(data, off, 8).TrimEnd('\0');
                uint vsize = BitConverter.ToUInt32(data, off + 8);
                uint vaddr = BitConverter.ToUInt32(data, off + 12);
                uint rsize = BitConverter.ToUInt32(data, off + 16);
                uint raddr = BitConverter.ToUInt32(data, off + 20);

                if (name == ".text")
                {
                    textVa = vaddr;
                    textRaw = raddr;
                    textRawSize = rsize;
                }
                else if (name == ".data")
                {
                    dataVa = vaddr;
                    dataVSize = vsize;
                    dataRaw = raddr;
                    dataRawSize = rsize;
                }
            }

            if (textRawSize == 0 || textRaw + textRawSize > data.Length)
            {
                error = "未能解析 UnityPlayer.dll 的 .text 段。";
                return false;
            }

            int matchIdx = FindPattern(data, (int)textRaw, (int)textRawSize, PrimaryPattern);
            if (matchIdx < 0)
            {
                error = "未匹配到帧率特征码（游戏可能已更新引擎版本，请查看仓库更新）。";
                return false;
            }

            // Compute RIP-relative target address from `mov eax, [rip + disp32]` (6-byte instruction)
            uint matchRva = textVa + (uint)(matchIdx - textRaw);
            int disp = BitConverter.ToInt32(data, matchIdx + 2);
            uint candidateRva = (uint)((long)matchRva + 6L + disp);

            // Safety check: ensure the resolved variable sits in .data and starts at Unity's default (-1)
            if (dataVa > 0 && candidateRva >= dataVa && candidateRva < dataVa + dataVSize)
            {
                uint offsetInData = candidateRva - dataVa;
                if (offsetInData + 4 <= dataRawSize && dataRaw + offsetInData + 4 <= data.Length)
                {
                    int initVal = BitConverter.ToInt32(data, (int)(dataRaw + offsetInData));
                    if (initVal != -1)
                    {
                        error = string.Format("定位到地址 0x{0:X}，但初始值为 {1}（预期 -1），已中止写入以确保安全。", candidateRva, initVal);
                        return false;
                    }
                }
            }

            fpsRva = candidateRva;
            return true;
        }

        private static int FindPattern(byte[] data, int start, int length, int[] pattern)
        {
            int end = start + length - pattern.Length;
            byte first = (byte)pattern[0];

            for (int i = start; i <= end; i++)
            {
                if (data[i] != first)
                    continue;

                bool matched = true;
                for (int j = 1; j < pattern.Length; j++)
                {
                    int expected = pattern[j];
                    if (expected != -1 && data[i + j] != (byte)expected)
                    {
                        matched = false;
                        break;
                    }
                }

                if (matched)
                    return i;
            }

            return -1;
        }

        public bool StartGameAndUnlock(string gameExePath, string launchArgs, out string error)
        {
            error = null;

            if (IsRunning)
            {
                error = "游戏已在通过本工具运行中。";
                return false;
            }

            if (string.IsNullOrWhiteSpace(gameExePath) || !File.Exists(gameExePath))
            {
                error = "游戏主程序不存在，请先选择有效的 PetitPlanet.exe。";
                return false;
            }

            string gameDir = Path.GetDirectoryName(gameExePath);
            string unityDllPath = Path.Combine(gameDir, "UnityPlayer.dll");

            uint fpsRva;
            string unityVer;
            if (!ResolveFpsRva(unityDllPath, out fpsRva, out unityVer, out error))
                return false;

            string cmdLine = "\"" + gameExePath + "\"";
            if (!string.IsNullOrWhiteSpace(launchArgs))
                cmdLine += " " + launchArgs.Trim();

            var si = new NativeMethods.STARTUPINFO();
            si.cb = (uint)Marshal.SizeOf(typeof(NativeMethods.STARTUPINFO));
            NativeMethods.PROCESS_INFORMATION pi;

            bool created = NativeMethods.CreateProcessW(
                gameExePath,
                cmdLine,
                IntPtr.Zero,
                IntPtr.Zero,
                false,
                0,
                IntPtr.Zero,
                gameDir,
                ref si,
                out pi);

            if (!created)
            {
                int err = Marshal.GetLastWin32Error();
                error = string.Format("启动游戏失败 (Win32 Error {0})，请确认已以管理员身份运行。", err);
                return false;
            }

            NativeMethods.CloseHandle(pi.hThread);
            _hProcess = pi.hProcess;
            uint pid = pi.dwProcessId;
            _stopRequested = false;

            RaiseStatus(string.Format("游戏已启动 (PID: {0})，正在等待 UnityPlayer.dll 加载...", pid), false);

            _workerThread = new Thread(() => WorkerLoop(pid, fpsRva))
            {
                IsBackground = true,
                Name = "FpsUnlockerWorker"
            };
            _workerThread.Start();

            return true;
        }

        private void WorkerLoop(uint pid, uint fpsRva)
        {
            try
            {
                IntPtr unityBase = WaitForUnityModule(pid);
                if (_stopRequested)
                    return;

                if (unityBase == IntPtr.Zero)
                {
                    if (NativeMethods.WaitForSingleObject(_hProcess, 0) != NativeMethods.WAIT_TIMEOUT)
                        RaiseStatus("游戏进程已退出。", false);
                    else
                        RaiseStatus("等待 UnityPlayer.dll 加载超时，无法应用帧率解锁。", true);
                    return;
                }

                IntPtr fpsAddr = new IntPtr(unityBase.ToInt64() + fpsRva);
                int lastAppliedFps = -999;
                int consecutiveErrors = 0;

                while (!_stopRequested)
                {
                    if (NativeMethods.WaitForSingleObject(_hProcess, 0) != NativeMethods.WAIT_TIMEOUT)
                    {
                        RaiseStatus("游戏已退出，等待下次启动。", false);
                        return;
                    }

                    int desiredFps = _targetFps;
                    byte[] readBuf = new byte[4];
                    IntPtr bytesRead;
                    bool readOk = NativeMethods.ReadProcessMemory(_hProcess, fpsAddr, readBuf, 4, out bytesRead);

                    if (readOk && bytesRead.ToInt32() == 4)
                    {
                        int currentVal = BitConverter.ToInt32(readBuf, 0);
                        bool isSaneFpsValue = currentVal == -1 || (currentVal >= 1 && currentVal <= SaneMaxReadFps);

                        if (currentVal != desiredFps && isSaneFpsValue)
                        {
                            byte[] writeBuf = BitConverter.GetBytes(desiredFps);
                            IntPtr bytesWritten;
                            bool writeOk = NativeMethods.WriteProcessMemory(_hProcess, fpsAddr, writeBuf, 4, out bytesWritten);

                            if (writeOk && bytesWritten.ToInt32() == 4)
                            {
                                consecutiveErrors = 0;
                                if (lastAppliedFps != desiredFps)
                                {
                                    lastAppliedFps = desiredFps;
                                    RaiseStatus(string.Format("已解锁 {0} FPS (UnityPlayer.dll + 0x{1:X})", desiredFps, fpsRva), false);
                                }
                            }
                            else
                            {
                                consecutiveErrors++;
                                if (consecutiveErrors >= MaxConsecutiveWriteErrors)
                                {
                                    int err = Marshal.GetLastWin32Error();
                                    RaiseStatus(string.Format("写入帧率失败 (Win32 Error {0})，可能受系统保护限制。", err), true);
                                    return;
                                }
                            }
                        }
                        else if (currentVal == desiredFps && lastAppliedFps != desiredFps)
                        {
                            lastAppliedFps = desiredFps;
                            RaiseStatus(string.Format("已解锁 {0} FPS (UnityPlayer.dll + 0x{1:X})", desiredFps, fpsRva), false);
                        }
                    }
                    else
                    {
                        consecutiveErrors++;
                        if (consecutiveErrors >= MaxConsecutiveReadErrors)
                        {
                            int err = Marshal.GetLastWin32Error();
                            RaiseStatus(string.Format("读取游戏内存失败 (Win32 Error {0})。", err), true);
                            return;
                        }
                    }

                    Thread.Sleep(FpsPollIntervalMs);
                }
            }
            finally
            {
                CloseProcessHandle();
                var exited = GameExited;
                if (exited != null)
                    exited();
            }
        }

        private IntPtr WaitForUnityModule(uint pid)
        {
            var sw = Stopwatch.StartNew();
            while (!_stopRequested && sw.Elapsed.TotalSeconds < ModuleWaitTimeoutSeconds)
            {
                if (NativeMethods.WaitForSingleObject(_hProcess, 0) != NativeMethods.WAIT_TIMEOUT)
                    return IntPtr.Zero;

                IntPtr unityBase = GetModuleBaseAddress(_hProcess, pid, "UnityPlayer.dll");
                if (unityBase != IntPtr.Zero)
                    return unityBase;

                Thread.Sleep(ModulePollIntervalMs);
            }
            return IntPtr.Zero;
        }

        private static IntPtr GetModuleBaseAddress(IntPtr hProcess, uint pid, string moduleName)
        {
            // Method 1: EnumProcessModulesEx using the handle returned by CreateProcessW
            try
            {
                IntPtr[] modules = new IntPtr[1024];
                uint needed;
                if (NativeMethods.EnumProcessModulesEx(
                    hProcess,
                    modules,
                    (uint)(modules.Length * IntPtr.Size),
                    out needed,
                    NativeMethods.LIST_MODULES_64BIT))
                {
                    int count = Math.Min(modules.Length, (int)(needed / IntPtr.Size));
                    var sb = new StringBuilder(260);
                    for (int i = 0; i < count; i++)
                    {
                        sb.Clear();
                        if (NativeMethods.GetModuleBaseNameW(hProcess, modules[i], sb, (uint)sb.Capacity) > 0 &&
                            string.Equals(sb.ToString(), moduleName, StringComparison.OrdinalIgnoreCase))
                        {
                            return modules[i];
                        }
                    }
                }
            }
            catch
            {
                // Fall back to Toolhelp32 snapshot
            }

            // Method 2: CreateToolhelp32Snapshot fallback
            IntPtr snap = NativeMethods.CreateToolhelp32Snapshot(
                NativeMethods.TH32CS_SNAPMODULE | NativeMethods.TH32CS_SNAPMODULE32,
                pid);

            if (snap != IntPtr.Zero && snap.ToInt64() != -1)
            {
                try
                {
                    var me = new NativeMethods.MODULEENTRY32W();
                    me.dwSize = (uint)Marshal.SizeOf(typeof(NativeMethods.MODULEENTRY32W));
                    if (NativeMethods.Module32FirstW(snap, ref me))
                    {
                        do
                        {
                            if (string.Equals(me.szModule, moduleName, StringComparison.OrdinalIgnoreCase))
                                return me.modBaseAddr;
                        } while (NativeMethods.Module32NextW(snap, ref me));
                    }
                }
                finally
                {
                    NativeMethods.CloseHandle(snap);
                }
            }

            return IntPtr.Zero;
        }

        private void RaiseStatus(string message, bool isError)
        {
            var handler = StatusChanged;
            if (handler != null)
                handler(message, isError);
        }

        private void CloseProcessHandle()
        {
            IntPtr h = Interlocked.Exchange(ref _hProcess, IntPtr.Zero);
            if (h != IntPtr.Zero)
                NativeMethods.CloseHandle(h);
        }

        public void StopMonitoring()
        {
            _stopRequested = true;
            if (_workerThread != null && _workerThread.IsAlive)
                _workerThread.Join(1500);
            CloseProcessHandle();
        }

        public void Dispose()
        {
            StopMonitoring();
        }
    }
}
