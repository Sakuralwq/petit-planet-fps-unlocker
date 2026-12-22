using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Pipes;
using System.Text;
using System.Threading;

namespace EventPipeGc;

internal static class Program
{
    static void WriteIpcString(BinaryWriter bw, string s)
    {
        var bytes = Encoding.Unicode.GetBytes(s + "\0");
        bw.Write((uint)(s.Length + 1));
        bw.Write(bytes);
    }

    static byte[] BuildCollectTracing2(int intervalSec)
    {
        using var payload = new MemoryStream();
        using (var pbw = new BinaryWriter(payload, Encoding.Unicode, leaveOpen: true))
        {
            pbw.Write((uint)4); // circularBufferMB
            pbw.Write((uint)1); // format = NetTrace
            pbw.Write((uint)1); // provider count
            pbw.Write((ulong)0); // keywords
            pbw.Write((uint)4); // Informational
            WriteIpcString(pbw, "System.Runtime");
            WriteIpcString(pbw, $"EventCounterIntervalSec={intervalSec}");
            pbw.Write((byte)0); // requestRundown = false
        }
        var pBytes = payload.ToArray();
        using var pkt = new MemoryStream();
        using (var bw = new BinaryWriter(pkt, Encoding.ASCII, leaveOpen: true))
        {
            bw.Write(Encoding.ASCII.GetBytes("DOTNET_IPC_V1\0"));
            bw.Write((ushort)(20 + pBytes.Length));
            bw.Write((byte)0x02); // EventPipe
            bw.Write((byte)0x02); // CollectTracing2
            bw.Write((ushort)0);
            bw.Write(pBytes);
        }
        return pkt.ToArray();
    }

    static bool TryStopTracing(string pipeName, ulong sessionId)
    {
        try
        {
            using var p = new NamedPipeClientStream(".", pipeName, PipeDirection.InOut);
            p.Connect(2000);
            using var pkt = new MemoryStream();
            using (var bw = new BinaryWriter(pkt, Encoding.ASCII, leaveOpen: true))
            {
                bw.Write(Encoding.ASCII.GetBytes("DOTNET_IPC_V1\0"));
                bw.Write((ushort)28);
                bw.Write((byte)0x02);
                bw.Write((byte)0x01); // StopTracing
                bw.Write((ushort)0);
                bw.Write(sessionId);
            }
            var req = pkt.ToArray();
            p.Write(req, 0, req.Length);
            p.Flush();
            var resp = new byte[28];
            int got = 0;
            while (got < 20)
            {
                int r = p.Read(resp, got, resp.Length - got);
                if (r <= 0) break;
                got += r;
            }
            return got >= 20 && resp[16] == 0xFF && resp[17] == 0x00;
        }
        catch { return false; }
    }

    // Parse EventCounters PayloadFields from a raw NetTrace chunk by scanning known UTF-16LE counter names.
    // NetTrace v4+ EventCounter payload layout (after UTF-16LE Name + '\0' and UTF-16LE DisplayName + '\0'):
    // Double Mean/Increment? Actually layout varies by CounterType (Mean vs Sum):
    // For EventCounters in System.Runtime:
    //   Name (utf16z), DisplayName (utf16z), Mean (f64), StandardDeviation (f64), Count (i32), Min (f64), Max (f64), IntervalSec (f32), Series (utf16z), CounterType (utf16z), Metadata (utf16z), DisplayUnits (utf16z)
    //   For IncrementingEventCounter: Name (utf16z), DisplayName (utf16z), DisplayRateTimeScale (utf16z), Increment (f64), IntervalSec (f32), Metadata (utf16z), Series (utf16z), CounterType (utf16z), DisplayUnits (utf16z)
    static readonly (string key, bool isSum)[] Targets = {
        ("gc-heap-size", false),
        ("gen-0-gc-count", true),
        ("gen-1-gc-count", true),
        ("gen-2-gc-count", true),
        ("alloc-rate", true),
        ("gc-fragmentation", false),
        ("gc-committed", false),
        ("loh-size", false),
        ("poh-size", false),
        ("threadpool-thread-count", false),
        ("threadpool-queue-length", false),
        ("cpu-usage", false),
        ("working-set", false)
    };

    static string ReadUtf16Z(byte[] buf, int end, ref int pos)
    {
        int start = pos;
        while (pos + 1 < end)
        {
            if (buf[pos] == 0 && buf[pos + 1] == 0)
            {
                string s = Encoding.Unicode.GetString(buf, start, pos - start);
                pos += 2;
                return s;
            }
            pos += 2;
        }
        return null;
    }

    static void ScanCounters(byte[] buf, int len, Dictionary<string, double> latest)
    {
        foreach (var (key, isSum) in Targets)
        {
            byte[] needle = Encoding.Unicode.GetBytes(key + "\0");
            int idx = 0;
            while (idx <= len - needle.Length)
            {
                int found = -1;
                for (int i = idx; i <= len - needle.Length; i++)
                {
                    if (buf[i] != needle[0]) continue;
                    bool ok = true;
                    for (int j = 1; j < needle.Length; j++)
                    {
                        if (buf[i + j] != needle[j]) { ok = false; break; }
                    }
                    if (ok) { found = i; break; }
                }
                if (found < 0) break;
                int pos = found + needle.Length;
                // Must be preceded by 0x0000 or valid boundary (check prev 2 bytes if >=2 isn't ASCII letter/hyphen)
                if (found >= 2 && buf[found - 1] == 0 && (buf[found - 2] == '-' || (buf[found - 2] >= 'a' && buf[found - 2] <= 'z')))
                {
                    idx = pos;
                    continue;
                }
                string displayName = ReadUtf16Z(buf, len, ref pos);
                if (displayName == null) { idx = pos; continue; }
                if (isSum)
                {
                    string rateScale = ReadUtf16Z(buf, len, ref pos);
                    if (rateScale != null && pos + 12 <= len)
                    {
                        double inc = BitConverter.ToDouble(buf, pos);
                        float iv = BitConverter.ToSingle(buf, pos + 8);
                        if (double.IsFinite(inc) && inc >= 0 && inc < 1e14 && iv > 0 && iv < 3600)
                        {
                            // Accumulate incrementing counters only if requested; store last interval increment
                            latest[key] = inc;
                        }
                    }
                }
                else
                {
                    if (pos + 40 <= len)
                    {
                        double mean = BitConverter.ToDouble(buf, pos);
                        float iv = BitConverter.ToSingle(buf, pos + 36);
                        if (double.IsFinite(mean) && mean >= 0 && mean < 1e14 && iv > 0 && iv < 3600)
                        {
                            latest[key] = mean;
                        }
                    }
                }
                idx = pos;
            }
        }
    }

    static int Main(string[] args)
    {
        if (args.Length < 2)
        {
            Console.Error.WriteLine("Usage: EventPipeGc <pid> <durationSec> [intervalSec] [outCsv]");
            return 1;
        }
        int pid = int.Parse(args[0]);
        int durationSec = int.Parse(args[1]);
        int intervalSec = args.Length > 2 ? int.Parse(args[2]) : 10;
        string outCsv = args.Length > 3 ? args[3] : null;
        string pipeName = $"dotnet-diagnostic-{pid}";

        using var pipe = new NamedPipeClientStream(".", pipeName, PipeDirection.InOut);
        pipe.Connect(5000);
        var req = BuildCollectTracing2(intervalSec);
        pipe.Write(req, 0, req.Length);
        pipe.Flush();

        var hdr = new byte[28];
        int got = 0;
        while (got < 28)
        {
            int r = pipe.Read(hdr, got, 28 - got);
            if (r <= 0) { Console.Error.WriteLine($"IPC EOF at {got}"); return 2; }
            got += r;
        }
        if (hdr[16] != 0xFF || hdr[17] != 0x00)
        {
            Console.Error.WriteLine($"IPC error cmd={hdr[16]:X2}/{hdr[17]:X2}");
            return 3;
        }
        ulong sessionId = BitConverter.ToUInt64(hdr, 20);
        Console.WriteLine($"Connected sessionId={sessionId} pipe={pipeName}");

        var latest = new Dictionary<string, double>();
        double sumGen0 = 0, sumGen1 = 0, sumGen2 = 0, sumAlloc = 0;
        var seenGen = new Dictionary<string, long>();
        using var csv = outCsv != null ? new StreamWriter(outCsv, false, new UTF8Encoding(false)) : null;
        csv?.WriteLine("Sec,GcHeapMB,LohMB,PohMB,CommittedMB,FragPct,Gen0Cum,Gen1Cum,Gen2Cum,AllocBytesCum,TpThreads,TpQueue,CpuPct,WorkingSetMB");

        var startUtc = DateTime.UtcNow;
        var stopAt = startUtc.AddSeconds(durationSec);
        var stopThread = new Thread(() =>
        {
            int waitMs = Math.Max(100, (int)(stopAt - DateTime.UtcNow).TotalMilliseconds);
            Thread.Sleep(waitMs);
            TryStopTracing(pipeName, sessionId);
        }) { IsBackground = true };
        stopThread.Start();

        byte[] buf = new byte[128 * 1024];
        int carry = 0;
        int samples = 0;
        while (true)
        {
            int r = 0;
            try { r = pipe.Read(buf, carry, buf.Length - carry); }
            catch { break; }
            if (r <= 0) break;
            int total = carry + r;
            var snap = new Dictionary<string, double>();
            ScanCounters(buf, total, snap);
            if (snap.Count > 0)
            {
                samples++;
                foreach (var kv in snap) latest[kv.Key] = kv.Value;
                if (snap.TryGetValue("gen-0-gc-count", out double g0)) sumGen0 += g0;
                if (snap.TryGetValue("gen-1-gc-count", out double g1)) sumGen1 += g1;
                if (snap.TryGetValue("gen-2-gc-count", out double g2)) sumGen2 += g2;
                if (snap.TryGetValue("alloc-rate", out double ar)) sumAlloc += ar;
                double sec = (DateTime.UtcNow - startUtc).TotalSeconds;
                double heap = latest.GetValueOrDefault("gc-heap-size");
                double loh = latest.GetValueOrDefault("loh-size") / (1024.0 * 1024.0);
                double poh = latest.GetValueOrDefault("poh-size") / (1024.0 * 1024.0);
                double comm = latest.GetValueOrDefault("gc-committed");
                double frag = latest.GetValueOrDefault("gc-fragmentation");
                double tp = latest.GetValueOrDefault("threadpool-thread-count");
                double tq = latest.GetValueOrDefault("threadpool-queue-length");
                double cpu = latest.GetValueOrDefault("cpu-usage");
                double ws = latest.GetValueOrDefault("working-set");
                string line = $"{sec:F1},{heap:F2},{loh:F2},{poh:F2},{comm:F2},{frag:F2},{sumGen0:F0},{sumGen1:F0},{sumGen2:F0},{sumAlloc:F0},{tp:F0},{tq:F0},{cpu:F2},{ws:F1}";
                Console.WriteLine(line);
                csv?.WriteLine(line);
                csv?.Flush();
                carry = 0; // consumed
            }
            else
            {
                carry = Math.Min(total, 512);
                Buffer.BlockCopy(buf, total - carry, buf, 0, carry);
            }
        }
        Console.WriteLine($"Done. Samples={samples}");
        return samples > 0 ? 0 : 4;
    }
}
