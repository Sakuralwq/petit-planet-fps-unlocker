using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;

namespace PerfProbeR2;

internal static class Native
{
    [StructLayout(LayoutKind.Sequential)]
    internal struct PROCESS_MEMORY_COUNTERS_EX
    {
        public uint cb, PageFaultCount;
        public nuint PeakWorkingSetSize, WorkingSetSize, QuotaPeakPagedPoolUsage, QuotaPagedPoolUsage;
        public nuint QuotaPeakNonPagedPoolUsage, QuotaNonPagedPoolUsage, PagefileUsage, PeakPagefileUsage, PrivateUsage;
    }
    [StructLayout(LayoutKind.Sequential)]
    internal struct IO_COUNTERS
    {
        public ulong ReadOperationCount, WriteOperationCount, OtherOperationCount;
        public ulong ReadTransferCount, WriteTransferCount, OtherTransferCount;
    }
    [StructLayout(LayoutKind.Sequential)]
    internal struct MODULEINFO { public IntPtr lpBaseOfDll; public uint SizeOfImage; public IntPtr EntryPoint; }
    [StructLayout(LayoutKind.Sequential)]
    internal struct UNICODE_STRING { public ushort Length, MaximumLength; public IntPtr Buffer; }

    [DllImport("kernel32.dll", SetLastError = true)] internal static extern IntPtr OpenProcess(uint access, bool inherit, uint pid);
    [DllImport("kernel32.dll", SetLastError = true)] internal static extern bool CloseHandle(IntPtr h);
    [DllImport("kernel32.dll")] internal static extern IntPtr GetCurrentProcess();
    [DllImport("psapi.dll", SetLastError = true)] internal static extern bool GetProcessMemoryInfo(IntPtr h, out PROCESS_MEMORY_COUNTERS_EX c, uint cb);
    [DllImport("psapi.dll", SetLastError = true)] internal static extern bool QueryWorkingSet(IntPtr h, IntPtr pv, uint cb);
    [DllImport("user32.dll")] internal static extern uint GetGuiResources(IntPtr h, uint flags);
    [DllImport("kernel32.dll", SetLastError = true)] internal static extern bool GetProcessIoCounters(IntPtr h, out IO_COUNTERS c);
    [DllImport("kernel32.dll", SetLastError = true)] internal static extern bool GetProcessHandleCount(IntPtr h, out uint count);
    [DllImport("ntdll.dll")] internal static extern int NtQuerySystemInformation(int cls, IntPtr buf, uint len, out uint retLen);
    [DllImport("ntdll.dll")] internal static extern int NtDuplicateObject(IntPtr srcProc, IntPtr srcHandle, IntPtr dstProc, out IntPtr dstHandle, uint access, uint attrs, uint opts);
    [DllImport("ntdll.dll")] internal static extern int NtQueryObject(IntPtr handle, int cls, IntPtr buf, uint len, out uint retLen);
    [DllImport("psapi.dll", SetLastError = true)] internal static extern bool EnumProcessModulesEx(IntPtr h, [Out] IntPtr[] mods, uint cb, out uint needed, uint filter);
    [DllImport("psapi.dll", SetLastError = true, CharSet = CharSet.Unicode)] internal static extern uint GetModuleBaseNameW(IntPtr h, IntPtr mod, StringBuilder sb, uint size);
    [DllImport("psapi.dll", SetLastError = true)] internal static extern bool GetModuleInformation(IntPtr h, IntPtr mod, out MODULEINFO info, uint cb);
    [DllImport("kernel32.dll")] internal static extern IntPtr OpenThread(uint access, bool inherit, uint tid);
    [DllImport("kernel32.dll")] internal static extern int GetThreadDescription(IntPtr ht, out IntPtr desc);
    [DllImport("kernel32.dll")] internal static extern IntPtr LocalFree(IntPtr h);
    [DllImport("ntdll.dll")] internal static extern int NtQueryInformationThread(IntPtr ht, int cls, out IntPtr val, int len, out int retLen);

    internal static (double ws, double privWs, double privBytes, uint pf) ReadMem(IntPtr h)
    {
        var pmc = new PROCESS_MEMORY_COUNTERS_EX { cb = (uint)Marshal.SizeOf<PROCESS_MEMORY_COUNTERS_EX>() };
        if (!GetProcessMemoryInfo(h, out pmc, pmc.cb)) return (0, 0, 0, 0);
        double ws = pmc.WorkingSetSize / 1048576.0;
        double pb = pmc.PrivateUsage / 1048576.0;
        double pws = 0;
        uint bufBytes = 256 * 1024;
        for (int attempt = 0; attempt < 6; attempt++)
        {
            IntPtr pv = Marshal.AllocHGlobal((int)bufBytes);
            try
            {
                if (QueryWorkingSet(h, pv, bufBytes))
                {
                    long count = Marshal.ReadIntPtr(pv).ToInt64();
                    long privPages = 0;
                    for (long i = 0; i < count; i++)
                    {
                        ulong entry = (ulong)Marshal.ReadInt64(pv, (int)(8 + i * 8));
                        if ((entry & (1UL << 8)) == 0) privPages++;
                    }
                    pws = (privPages * 4096.0) / 1048576.0;
                    break;
                }
                if (Marshal.GetLastWin32Error() != 24) break;
                bufBytes *= 2;
            }
            finally { Marshal.FreeHGlobal(pv); }
        }
        return (ws, pws, pb, pmc.PageFaultCount);
    }

    internal sealed class ThreadInfo
    {
        public uint Tid, ContextSwitches;
        public long Kernel100ns, User100ns;
        public IntPtr StartAddr, Win32StartAddr;
        public int State, WaitReason;
        public string Module, Desc;
    }

    internal static Dictionary<uint, ThreadInfo> QueryThreads(uint pid)
    {
        var result = new Dictionary<uint, ThreadInfo>();
        uint size = 1024 * 1024;
        for (int attempt = 0; attempt < 6; attempt++)
        {
            IntPtr buf = Marshal.AllocHGlobal((int)size);
            try
            {
                int st = NtQuerySystemInformation(5, buf, size, out uint needed);
                if (st == unchecked((int)0xC0000004)) { size = Math.Max(size * 2, needed + 65536); continue; }
                if (st != 0) return result;
                long offset = 0;
                while (true)
                {
                    IntPtr p = IntPtr.Add(buf, (int)offset);
                    uint nextOffset = (uint)Marshal.ReadInt32(p, 0);
                    uint numThreads = (uint)Marshal.ReadInt32(p, 4);
                    long uniquePid = Marshal.ReadIntPtr(p, 80).ToInt64();
                    if ((uint)uniquePid == pid)
                    {
                        for (uint i = 0; i < numThreads; i++)
                        {
                            IntPtr tp = IntPtr.Add(p, (int)(256 + i * 80));
                            uint tid = (uint)Marshal.ReadIntPtr(tp, 48).ToInt64();
                            result[tid] = new ThreadInfo
                            {
                                Tid = tid,
                                Kernel100ns = Marshal.ReadInt64(tp, 0),
                                User100ns = Marshal.ReadInt64(tp, 8),
                                StartAddr = Marshal.ReadIntPtr(tp, 32),
                                ContextSwitches = (uint)Marshal.ReadInt32(tp, 64),
                                State = Marshal.ReadInt32(tp, 68),
                                WaitReason = Marshal.ReadInt32(tp, 72)
                            };
                        }
                        break;
                    }
                    if (nextOffset == 0) break;
                    offset += nextOffset;
                }
                return result;
            }
            finally { Marshal.FreeHGlobal(buf); }
        }
        return result;
    }

    internal static Dictionary<string, int> QueryHandleTypes(uint pid)
    {
        var counts = new Dictionary<string, int>(StringComparer.Ordinal);
        var typeNamesByIdx = new Dictionary<ushort, string>();
        IntPtr hDupSrc = OpenProcess(0x0040 | 0x1000, false, pid); // PROCESS_DUP_HANDLE | QUERY_LIMITED
        if (hDupSrc == IntPtr.Zero) return counts;
        try
        {
            uint size = 4 * 1024 * 1024;
            IntPtr buf = IntPtr.Zero;
            try
            {
                for (int attempt = 0; attempt < 8; attempt++)
                {
                    if (buf != IntPtr.Zero) Marshal.FreeHGlobal(buf);
                    buf = Marshal.AllocHGlobal((int)size);
                    int st = NtQuerySystemInformation(64, buf, size, out uint needed); // SystemExtendedHandleInformation
                    if (st == unchecked((int)0xC0000004)) { size = Math.Max(size * 2, needed + 524288); continue; }
                    if (st != 0) return counts;
                    long handleCount = Marshal.ReadIntPtr(buf, 0).ToInt64();
                    // x64 SYSTEM_HANDLE_TABLE_ENTRY_INFO_EX: size=40, offset=16 for array start
                    // Object(0,8), UniqueProcessId(8,8), HandleValue(16,8), GrantedAccess(24,4), CreatorBackTraceIndex(28,2), ObjectTypeIndex(30,2), HandleAttributes(32,4), Reserved(36,4)
                    IntPtr typeBuf = Marshal.AllocHGlobal(4096);
                    try
                    {
                        for (long i = 0; i < handleCount; i++)
                        {
                            IntPtr ep = IntPtr.Add(buf, (int)(16 + i * 40));
                            long ownerPid = Marshal.ReadIntPtr(ep, 8).ToInt64();
                            if ((uint)ownerPid != pid) continue;
                            ushort typeIdx = (ushort)Marshal.ReadInt16(ep, 30);
                            if (!typeNamesByIdx.TryGetValue(typeIdx, out string typeName))
                            {
                                IntPtr hv = Marshal.ReadIntPtr(ep, 16);
                                if (NtDuplicateObject(hDupSrc, hv, GetCurrentProcess(), out IntPtr dup, 0, 0, 0) == 0 && dup != IntPtr.Zero)
                                {
                                    try
                                    {
                                        if (NtQueryObject(dup, 2, typeBuf, 4096, out _) == 0)
                                        {
                                            var us = Marshal.PtrToStructure<UNICODE_STRING>(typeBuf);
                                            typeName = (us.Length > 0 && us.Buffer != IntPtr.Zero)
                                                ? Marshal.PtrToStringUni(us.Buffer, us.Length / 2)
                                                : $"Type#{typeIdx}";
                                        }
                                        else typeName = $"Type#{typeIdx}";
                                    }
                                    finally { CloseHandle(dup); }
                                }
                                else
                                {
                                    typeName = $"Type#{typeIdx}";
                                }
                                typeNamesByIdx[typeIdx] = typeName;
                            }
                            counts.TryGetValue(typeName, out int c);
                            counts[typeName] = c + 1;
                        }
                    }
                    finally { Marshal.FreeHGlobal(typeBuf); }
                    break;
                }
            }
            finally { if (buf != IntPtr.Zero) Marshal.FreeHGlobal(buf); }
        }
        finally { CloseHandle(hDupSrc); }
        return counts;
    }

    internal static void AnnotateThreads(IntPtr hProc, IEnumerable<ThreadInfo> threads)
    {
        var mods = new List<(ulong s, ulong e, string n)>();
        var hs = new IntPtr[512];
        if (EnumProcessModulesEx(hProc, hs, (uint)(hs.Length * IntPtr.Size), out uint needed, 3))
        {
            int cnt = (int)Math.Min(hs.Length, needed / IntPtr.Size);
            var sb = new StringBuilder(260);
            for (int i = 0; i < cnt; i++)
            {
                if (GetModuleInformation(hProc, hs[i], out var mi, (uint)Marshal.SizeOf<MODULEINFO>()))
                {
                    sb.Clear();
                    GetModuleBaseNameW(hProc, hs[i], sb, (uint)sb.Capacity);
                    ulong s = (ulong)mi.lpBaseOfDll.ToInt64();
                    mods.Add((s, s + mi.SizeOfImage, sb.ToString()));
                }
            }
        }
        string Res(IntPtr a)
        {
            ulong u = (ulong)a.ToInt64();
            if (u == 0) return "?";
            foreach (var m in mods) if (u >= m.s && u < m.e) return $"{m.n}+0x{u - m.s:X}";
            return $"0x{u:X}";
        }
        foreach (var t in threads)
        {
            IntPtr ht = OpenThread(0x0400 | 0x0040, false, t.Tid);
            if (ht != IntPtr.Zero)
            {
                try
                {
                    if (NtQueryInformationThread(ht, 9, out IntPtr w32, IntPtr.Size, out _) == 0) t.Win32StartAddr = w32;
                    if (GetThreadDescription(ht, out IntPtr pD) >= 0 && pD != IntPtr.Zero) { t.Desc = Marshal.PtrToStringUni(pD); LocalFree(pD); }
                }
                finally { CloseHandle(ht); }
            }
            t.Module = Res(t.Win32StartAddr != IntPtr.Zero ? t.Win32StartAddr : t.StartAddr);
        }
    }
}

internal static class Program
{
    static int Main(string[] args)
    {
        if (args.Length < 2) return 1;
        string cmd = args[0];
        if (cmd == "probe-pid") return ProbePid(uint.Parse(args[1]));
        if (cmd == "handle-types") return HandleTypes(uint.Parse(args[1]));
        if (cmd == "snapshot") return Snapshot(uint.Parse(args[1]), args.Length > 2 ? int.Parse(args[2]) : 30);
        return 1;
    }

    static int ProbePid(uint pid)
    {
        IntPtr h = Native.OpenProcess(0x0400 | 0x0010 | 0x1000, false, pid);
        if (h == IntPtr.Zero) return 2;
        try
        {
            var (ws, pws, pb, pf) = Native.ReadMem(h);
            uint gdi = Native.GetGuiResources(h, 0), usr = Native.GetGuiResources(h, 1);
            Native.GetProcessHandleCount(h, out uint handles);
            Native.GetProcessIoCounters(h, out var io);
            using var p = Process.GetProcessById((int)pid);
            var threads = Native.QueryThreads(pid);
            long ctx = threads.Values.Sum(t => (long)t.ContextSwitches);
            Console.WriteLine($"WS={ws:F2},PrivWS={pws:F2},PrivBytes={pb:F2},CPUms={p.TotalProcessorTime.TotalMilliseconds:F1},Threads={threads.Count},Handles={handles},GDI={gdi},User={usr},IoROps={io.ReadOperationCount},IoWOps={io.WriteOperationCount},IoRBytes={io.ReadTransferCount},IoWBytes={io.WriteTransferCount},PageFaults={pf},CtxSwTotal={ctx}");
            return 0;
        }
        finally { Native.CloseHandle(h); }
    }

    static int HandleTypes(uint pid)
    {
        var map = Native.QueryHandleTypes(pid);
        int total = map.Values.Sum();
        Console.WriteLine($"TOTAL={total};" + string.Join(";", map.OrderByDescending(kv => kv.Value).Select(kv => $"{kv.Key}={kv.Value}")));
        return 0;
    }

    static int Snapshot(uint pid, int winSec)
    {
        IntPtr h = Native.OpenProcess(0x0400 | 0x0010 | 0x1000, false, pid);
        if (h == IntPtr.Zero) return 2;
        try
        {
            var t0 = Native.QueryThreads(pid);
            Native.GetProcessHandleCount(h, out uint h0);
            Native.GetProcessIoCounters(h, out var io0);
            double cpu0; using (var p = Process.GetProcessById((int)pid)) cpu0 = p.TotalProcessorTime.TotalMilliseconds;
            var sw = Stopwatch.StartNew(); Thread.Sleep(winSec * 1000); sw.Stop();
            var t1 = Native.QueryThreads(pid);
            Native.GetProcessHandleCount(h, out uint h1);
            Native.GetProcessIoCounters(h, out var io1);
            double cpu1; using (var p = Process.GetProcessById((int)pid)) cpu1 = p.TotalProcessorTime.TotalMilliseconds;
            Native.AnnotateThreads(h, t1.Values);
            long surv = 0, newC = 0; int exited = 0;
            var active = new List<(uint tid, long dCtx, double dCpu, string mod, string desc)>();
            foreach (var kv in t0) if (!t1.ContainsKey(kv.Key)) exited++;
            foreach (var kv in t1)
            {
                bool existed = t0.TryGetValue(kv.Key, out var o);
                long d = existed ? (long)kv.Value.ContextSwitches - o.ContextSwitches : kv.Value.ContextSwitches;
                long curCpu = kv.Value.Kernel100ns + kv.Value.User100ns;
                double dCpu = existed ? (curCpu - (o.Kernel100ns + o.User100ns)) / 10000.0 : curCpu / 10000.0;
                if (existed) surv += d; else newC += d;
                if (d > 0) active.Add((kv.Key, d, dCpu, kv.Value.Module ?? "?", kv.Value.Desc ?? ""));
            }
            long appCtx = 0, imeGpuCtx = 0, osCtx = 0;
            foreach (var a in active)
            {
                string m = a.mod.ToLowerInvariant();
                if (m.Contains("wetype") || m.Contains("nvwgf") || m.Contains("nvoglv") || m.Contains("nvldumdx") || m.Contains("igdum") || m.Contains("amdxx"))
                    imeGpuCtx += a.dCtx;
                else if (m.Contains("petitplanet") || m.Contains("petit_planet") || m.Contains("coreclr") || m.Contains("clr.dll") || m.Contains("mscorwks"))
                    appCtx += a.dCtx;
                else
                    osCtx += a.dCtx;
            }
            Console.WriteLine($"WindowSec={sw.Elapsed.TotalSeconds:F2} Threads={t0.Count}->{t1.Count}(exited={exited}) Handles={h0}->{h1}");
            Console.WriteLine($"CpuDeltaMs={cpu1 - cpu0:F1} IoROpsDelta={io1.ReadOperationCount - io0.ReadOperationCount} IoWOpsDelta={io1.WriteOperationCount - io0.WriteOperationCount}");
            Console.WriteLine($"CtxSw: surviving={surv} new={newC} total={surv + newC} rate={(surv + newC) / sw.Elapsed.TotalSeconds:F1}/s app={appCtx} ime_gpu={imeGpuCtx} os={osCtx}");
            foreach (var a in active.OrderByDescending(x => x.dCtx).Take(8))
                Console.WriteLine($"  Thread tid={a.tid} dCtx={a.dCtx} dCpuMs={a.dCpu:F1} mod={a.mod} desc={a.desc}");
            return 0;
        }
        finally { Native.CloseHandle(h); }
    }
}
