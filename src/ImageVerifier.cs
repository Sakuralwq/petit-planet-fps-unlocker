using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;

namespace PetitPlanetFpsUnlocker
{
    // One verifier per pinned file, owned by one worker. Remote names are evidence of
    // origin, not file handles. Compare mapped structure and executable bytes as well.
    internal sealed class ImageVerifier
    {
        private readonly FileStream file;
        private readonly string ntName, volumeName;
        private readonly StringBuilder name = new StringBuilder(32768);
        private byte[] headers, remoteHeaders;
        private uint imageSize;
        private IntPtr verifiedBase, verifiedProcess;
        private readonly List<Sample> samples = new List<Sample>();
        private readonly byte[] scratch = new byte[512];
        private int cursor;
        internal ModuleResult Failure { get; private set; }
        internal delegate UIntPtr RegionQuery(IntPtr process, IntPtr address, out NativeMethods.MemoryRegion info, UIntPtr length);
        internal delegate bool MemoryReader(IntPtr process, IntPtr address, byte[] bytes, int count, out IntPtr read, out int error);
        internal static bool ReadNative(IntPtr process, IntPtr address, byte[] data, int count, out IntPtr read, out int error)
        {
            bool ok = NativeMethods.ReadProcessMemory(process, address, data, count, out read);
            error = ok ? 0 : Marshal.GetLastWin32Error();
            return ok;
        }
        private readonly MemoryReader reader;
        private static readonly RegionQuery query = NativeMethods.VirtualQueryEx;
        private static readonly UIntPtr RegionSize = (UIntPtr)Marshal.SizeOf(typeof(NativeMethods.MemoryRegion));

        private struct Sample
        {
            internal int Rva;
            internal byte[] Expected;
        }

        private bool Failed(string api, int code = 0)
        {
            Failure = ModuleResult.Fail(ModuleState.IdentityFailed, api, code);
            verifiedBase = verifiedProcess = IntPtr.Zero;
            samples.Clear();
            return false;
        }
        private int sectionStart, sections, optional;

        internal ImageVerifier(FileStream stream, string nativeName, string volumePath, MemoryReader read = null)
        {
            reader = read ?? ReadNative;
            file = stream;
            ntName = nativeName;
            volumeName = volumePath;
        }

        private bool MatchesName(string actual)
        {
            if (actual == ntName) return true;
            int root = volumeName.IndexOf('\\', 4);
            if (root < 0) return false;
            string suffix = volumeName.Substring(root);
            if (!ntName.EndsWith(suffix, StringComparison.OrdinalIgnoreCase)) return false;
            string device = ntName.Substring(0, ntName.Length - suffix.Length);
            if (!actual.StartsWith(device + "\\", StringComparison.OrdinalIgnoreCase)) return false;

            // Resolve short components only within the pinned volume. Reject alternate
            // streams and traversal. A second open here only checks an on-disk alias.
            string relative = actual.Substring(device.Length + 1);
            foreach (string part in relative.Split('\\'))
                if (part.Length == 0 || part == "." || part == ".." || part.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
                    return false;
            using (var alias = File.OpenRead(volumeName.Substring(0, root + 1) + relative))
                return LaunchFiles.SameFile(file, alias);
        }

        internal bool VerifyRunningProcessImageIdentity(IntPtr process)
        {
            name.Clear();
            int length = name.Capacity;
            if (!NativeMethods.QueryFullProcessImageNameW(process, 1, name, ref length))
                return Failed("QueryFullProcessImageNameW", Marshal.GetLastWin32Error());
            if (length <= 0 || length >= name.Capacity || !MatchesName(name.ToString()))
                return Failed("QueryFullProcessImageNameW/Path");
            var main = new IntPtr[1];
            uint needed;
            // This call obtains only the first module. Target uniqueness is checked by ModuleQuery.
            if (!NativeMethods.EnumProcessModulesEx(process, main, (uint)IntPtr.Size, out needed, NativeMethods.LIST_MODULES_64BIT))
                return Failed("EnumProcessModulesEx/Main", Marshal.GetLastWin32Error());
            if (needed < IntPtr.Size || needed % IntPtr.Size != 0) return Failed("EnumProcessModulesEx/MainSize");
            return VerifyLoadedModuleIdentity(process, main[0]);
        }

        internal enum RegionAccess { Header, Code, Data }

        internal static bool CheckRange(IntPtr process, IntPtr image, IntPtr address, int bytes, RegionAccess access,
            out int error, RegionQuery inspect = null)
        {
            error = 0;
            long current = address.ToInt64();
            if (image.ToInt64() <= 0 || current < image.ToInt64() || bytes <= 0 || current > long.MaxValue - bytes) return false;
            long end = current + bytes;
            while (current < end)
            {
                NativeMethods.MemoryRegion region;
                UIntPtr result = (inspect ?? query)(process, new IntPtr(current), out region, RegionSize);
                if (result == UIntPtr.Zero) { error = Marshal.GetLastWin32Error(); return false; }
                if (result != RegionSize || region.AllocationBase != image || region.State != 0x1000 ||
                    region.Type != 0x1000000 || (region.Protect & 0x101) != 0) return false;
                uint protection = region.Protect & 0xff;
                if (access == RegionAccess.Code && protection != 0x20) return false; // PAGE_EXECUTE_READ only
                if (access == RegionAccess.Data && protection != 4 && protection != 8) return false;
                if (access == RegionAccess.Header && protection != 2 && protection != 4 && protection != 8 && protection != 0x20)
                    return false;
                long start = region.BaseAddress.ToInt64();
                ulong size = region.RegionSize.ToUInt64();
                if (start < image.ToInt64() || start > current || size > (ulong)(long.MaxValue - start) ||
                    size <= (ulong)(current - start)) return false;
                current = start + (long)size;
                // A single four-byte write must stay in one validated region.
                if (access == RegionAccess.Data && current < end) return false;
            }
            return true;
        }

        private bool ReadImage(IntPtr process, IntPtr image, IntPtr address, byte[] data, int count, RegionAccess access)
        {
            int error;
            if (!CheckRange(process, image, address, count, access, out error))
                return Failed("VirtualQueryEx/" + access, error);
            IntPtr read;
            if (!reader(process, address, data, count, out read, out error)) return Failed("ReadProcessMemory/" + access, error);
            return read.ToInt64() == count || Failed("ReadProcessMemory/Short");
        }

        private bool ReadFile(long offset, byte[] buffer, int count)
        {
            if (offset < 0 || offset + count > file.Length) return false;
            file.Position = offset;
            return FpsUnlockerEngine.ReadExact(file, buffer, 0, count) == count;
        }

        private bool LoadHeaders()
        {
            byte[] prefix = new byte[64];
            if (!ReadFile(0, prefix, prefix.Length) || BitConverter.ToUInt16(prefix, 0) != 0x5a4d) return false;
            int pe = BitConverter.ToInt32(prefix, 60);
            if (pe < 64 || pe > 65536 || !ReadFile(pe, prefix, 64) ||
                BitConverter.ToUInt32(prefix, 0) != 0x4550 || BitConverter.ToUInt16(prefix, 4) != 0x8664 ||
                BitConverter.ToUInt16(prefix, 24) != 0x20b) return false;
            sections = BitConverter.ToUInt16(prefix, 6);
            int optionalSize = BitConverter.ToUInt16(prefix, 20);
            if (sections < 1 || sections > 96 || optionalSize < 240) return false;
            optional = pe + 24;
            sectionStart = optional + optionalSize;
            byte[] data = new byte[sectionStart + 40 * sections];
            if (!ReadFile(0, data, data.Length) || data.Length > BitConverter.ToUInt32(data, optional + 60)) return false;
            imageSize = BitConverter.ToUInt32(data, optional + 56);
            if (imageSize < data.Length || imageSize > int.MaxValue) return false;
            headers = data;
            remoteHeaders = new byte[data.Length];
            return true;
        }

        private uint Field(int offset) { return BitConverter.ToUInt32(headers, offset); }

        private bool ReadRva(uint rva, byte[] buffer)
        {
            for (int s = sectionStart; s < headers.Length; s += 40)
            {
                long delta = (long)rva - Field(s + 12);
                if (delta >= 0 && delta + buffer.Length <= Field(s + 16))
                    return ReadFile(Field(s + 20) + delta, buffer, buffer.Length);
            }
            return false;
        }

        private bool ReadRelocations(HashSet<uint> offsets)
        {
            if (Field(optional + 108) <= 5) return true;
            uint size = Field(optional + 156);
            if (size == 0) return true;
            if (size > 8 * 1024 * 1024) return false;
            byte[] table = new byte[size];
            if (!ReadRva(Field(optional + 152), table)) return false;
            for (int pos = 0; pos < table.Length; )
            {
                if (table.Length - pos < 8) return false;
                uint page = BitConverter.ToUInt32(table, pos);
                int block = BitConverter.ToInt32(table, pos + 4);
                if (block < 8 || block > table.Length - pos || (block & 1) != 0 || page >= imageSize) return false;
                for (int entry = pos + 8; entry < pos + block; entry += 2)
                {
                    ushort fixup = BitConverter.ToUInt16(table, entry);
                    if ((fixup >> 12) == 0) continue;
                    if ((fixup >> 12) != 10 || !offsets.Add(page + (uint)(fixup & 4095))) return false;
                }
                pos += block;
            }
            return true;
        }

        // Preserve verified bytes outside the loader-written IAT. Always sample
        // the beginning of .text, plus one rotating window per subsequent check.
        private void Remember(uint rva, byte[] expected, int start, int length, uint imports, uint importSize, bool primary)
        {
            int end = start + length;
            while (start < end && samples.Count < 256)
            {
                int first = start;
                while (start < end && (uint)(rva + start - imports) >= importSize) start++;
                if (start > first)
                {
                    var sample = new Sample { Rva = (int)rva + first, Expected = new byte[start - first] };
                    Buffer.BlockCopy(expected, first, sample.Expected, 0, sample.Expected.Length);
                    if (primary) samples.Insert(0, sample);
                    else samples.Add(sample);
                }
                while (start < end && (uint)(rva + start - imports) < importSize) start++;
            }
        }

        private bool Recheck(IntPtr process, IntPtr image, Sample sample)
        {
            if (!ReadImage(process, image, IntPtr.Add(image, sample.Rva), scratch, sample.Expected.Length, RegionAccess.Code))
                return false;
            for (int i = 0; i < sample.Expected.Length; i++)
                if (scratch[i] != sample.Expected[i]) return Failed("Code/Window");
            return true;
        }

        private bool VerifyCode(IntPtr process, IntPtr image)
        {
            samples.Clear();
            cursor = 0;
            var relocations = new HashSet<uint>();
            if (!ReadRelocations(relocations)) return false;
            uint[] sortedRelocs = relocations.Count == 0 ? new uint[0] : new uint[relocations.Count];
            if (sortedRelocs.Length > 0)
            {
                relocations.CopyTo(sortedRelocs);
                Array.Sort(sortedRelocs);
            }
            long delta = unchecked(image.ToInt64() - BitConverter.ToInt64(headers, optional + 24));
            uint imports = Field(optional + 108) > 12 ? Field(optional + 208) : 0;
            uint importSize = Field(optional + 108) > 12 ? Field(optional + 212) : 0;
            // Stream-verify executable sections in 64 KB chunks to avoid multi-tens-of-MB LOH allocations.
            const int ChunkSize = 65536;
            byte[] remote = new byte[ChunkSize];
            byte[] expected = new byte[ChunkSize];
            byte[] fixupBytes = new byte[8];
            int compared = 0;
            bool hasText = false;
            for (int s = sectionStart; s < headers.Length; s += 40)
            {
                if ((Field(s + 36) & 0x20000000) == 0) continue;
                string section = Encoding.ASCII.GetString(headers, s, 8).TrimEnd('\0');
                // Windows forwarder thunks are patched to their destinations at load time.
                if (section == "fothk") continue;
                if (section == ".text") hasText = true;
                uint rva = Field(s + 12);
                uint length = Math.Min(Field(s + 8), Field(s + 16));
                uint rawOffset = Field(s + 20);
                if ((Field(s + 36) & 0x80000000) != 0 || length == 0 || length > 128 * 1024 * 1024 ||
                    (ulong)rva + length > imageSize || (long)rawOffset + length > file.Length) return false;

                // Validate relocation bounds against this section and locate first relocation overlapping it.
                int relStartIdx = 0;
                while (relStartIdx < sortedRelocs.Length && sortedRelocs[relStartIdx] < rva) relStartIdx++;
                uint secEnd = rva + length;
                int relEndIdx = relStartIdx;
                while (relEndIdx < sortedRelocs.Length && sortedRelocs[relEndIdx] < secEnd)
                {
                    if ((ulong)sortedRelocs[relEndIdx] + 8UL > secEnd) return false;
                    relEndIdx++;
                }

                // Precompute sample windows matching the original Remember() sampling distribution.
                int window = Math.Min(scratch.Length, (int)length);
                int windows = Math.Min(8, ((int)length + window - 1) / window);
                int[] winStarts = new int[windows];
                byte[][] winBufs = new byte[windows][];
                for (int k = 0; k < windows; k++)
                {
                    winStarts[k] = ((int)length - window) * k / Math.Max(1, windows - 1);
                    winBufs[k] = new byte[window];
                }

                int relCursor = relStartIdx;
                int totalLen = (int)length;
                for (int i = 0; i < totalLen; i += ChunkSize)
                {
                    int count = Math.Min(ChunkSize, totalLen - i);
                    if (!ReadFile((long)rawOffset + i, expected, count)) return false;

                    uint chunkRva = rva + (uint)i;
                    uint chunkEndRva = chunkRva + (uint)count;
                    // Apply any relocations that start before this chunk and spill into it.
                    for (int r = relCursor; r < relEndIdx; r++)
                    {
                        uint fixup = sortedRelocs[r];
                        if (fixup >= chunkEndRva) break;
                        if (fixup + 8U <= chunkRva) { relCursor = r + 1; continue; }
                        long filePos = (long)rawOffset + (fixup - rva);
                        if (!ReadFile(filePos, fixupBytes, 8)) return false;
                        long relocated = unchecked(BitConverter.ToInt64(fixupBytes, 0) + delta);
                        for (int b = 0; b < 8; b++)
                        {
                            uint byteRva = fixup + (uint)b;
                            if (byteRva >= chunkRva && byteRva < chunkEndRva)
                                expected[byteRva - chunkRva] = (byte)((relocated >> (8 * b)) & 0xFF);
                        }
                    }

                    // Fill any overlapping sample window slices with post-relocation expected bytes.
                    for (int k = 0; k < windows; k++)
                    {
                        int ws = winStarts[k];
                        int we = ws + window;
                        int os = Math.Max(i, ws);
                        int oe = Math.Min(i + count, we);
                        if (os < oe)
                            Buffer.BlockCopy(expected, os - i, winBufs[k], os - ws, oe - os);
                    }

                    IntPtr address = IntPtr.Add(image, (int)chunkRva);
                    if (!ReadImage(process, image, address, remote, count, RegionAccess.Code)) return false;
                    for (int j = 0; j < count; j++)
                    {
                        // The loader writes import addresses, including the CLR bootstrap IAT.
                        uint current = chunkRva + (uint)j;
                        if (current >= imports && current - imports < importSize) continue;
                        if (remote[j] != expected[j]) return false;
                        compared++;
                    }
                }

                int previous = samples.Count;
                for (int k = 0; k < windows; k++)
                    Remember(rva + (uint)winStarts[k], winBufs[k], 0, window, imports, importSize, section == ".text" && k == 0);
                if (section == ".text" && samples.Count == previous) return false;
            }
            return hasText && compared > 0 && samples.Count > 0;
        }

        internal bool VerifyLoadedModuleIdentity(IntPtr process, IntPtr image)
        {
            Failure = new ModuleResult();
            if (image == IntPtr.Zero || process == IntPtr.Zero || file.SafeFileHandle.IsClosed ||
                (headers == null && !LoadHeaders())) return Failed("PE/Headers");
            if (verifiedBase != IntPtr.Zero && (verifiedProcess != process || verifiedBase != image))
                return Failed("Image/BaseChanged");
            name.Clear();
            uint length = NativeMethods.GetMappedFileNameW(process, image, name, (uint)name.Capacity);
            if (length == 0) return Failed("GetMappedFileNameW", Marshal.GetLastWin32Error());
            if (length >= name.Capacity || !MatchesName(name.ToString())) return Failed("GetMappedFileNameW/Path");
            NativeMethods.MODULEINFO info;
            if (!NativeMethods.GetModuleInformation(process, image, out info, (uint)Marshal.SizeOf(typeof(NativeMethods.MODULEINFO))))
                return Failed("GetModuleInformation", Marshal.GetLastWin32Error());
            if (info.lpBaseOfDll != image || info.SizeOfImage != imageSize) return Failed("GetModuleInformation/Image");
            if (!ReadImage(process, image, image, remoteHeaders, headers.Length, RegionAccess.Header)) return false;
            for (int i = 0; i < headers.Length; i++)
            {
                // Windows can rebase ImageBase in the mapped optional header.
                if (i == optional + 24)
                {
                    long mapped = BitConverter.ToInt64(remoteHeaders, i);
                    if (mapped != image.ToInt64() && mapped != BitConverter.ToInt64(headers, i)) return Failed("PE/ImageBase");
                    i += 7;
                }
                else if (headers[i] != remoteHeaders[i]) return Failed("PE/Headers");
            }
            if (verifiedBase != IntPtr.Zero)
            {
                if (!Recheck(process, image, samples[0])) return false;
                if (samples.Count == 1) return true;
                cursor = cursor % (samples.Count - 1) + 1;
                return Recheck(process, image, samples[cursor]);
            }
            if (!VerifyCode(process, image))
            {
                if (Failure.State == ModuleState.Unknown) Failed("Code/Full");
                return false;
            }
            verifiedProcess = process;
            verifiedBase = image;
            return true;
        }
    }
}
