using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;

namespace GameTracker.Services.Native
{
    /// <summary>
    /// Reading and writing a 64-bit game's memory from outside, for modern PC games (Unreal and
    /// Unity ones). Unlike <see cref="RemoteProcess"/>, which is for old 32-bit games with fixed
    /// addresses, these games move about with every patch and every launch, so things are found
    /// by a byte pattern in the game's code and then followed through pointers.
    /// </summary>
    public sealed class RemoteProcess64 : IDisposable
    {
        private const uint PROCESS_VM_READ = 0x0010, PROCESS_VM_WRITE = 0x0020, PROCESS_VM_OPERATION = 0x0008,
                            PROCESS_QUERY_INFORMATION = 0x0400, PROCESS_SUSPEND_RESUME = 0x0800, SYNCHRONIZE = 0x00100000;

        [DllImport("kernel32.dll", SetLastError = true)] private static extern IntPtr OpenProcess(uint access, bool inherit, int pid);
        [DllImport("kernel32.dll", SetLastError = true)] private static extern bool CloseHandle(IntPtr h);
        [DllImport("kernel32.dll", SetLastError = true)] private static extern bool ReadProcessMemory(IntPtr h, IntPtr addr, byte[] buf, IntPtr size, out IntPtr read);
        [DllImport("kernel32.dll", SetLastError = true)] private static extern bool WriteProcessMemory(IntPtr h, IntPtr addr, byte[] buf, IntPtr size, out IntPtr written);
        [DllImport("kernel32.dll", SetLastError = true)] private static extern bool IsWow64Process(IntPtr h, out bool wow64);
        [DllImport("kernel32.dll")] private static extern uint WaitForSingleObject(IntPtr h, uint ms);
        [DllImport("psapi.dll", SetLastError = true)] private static extern bool EnumProcessModulesEx(IntPtr h, [Out] IntPtr[] mods, int cb, out int needed, uint filter);
        [DllImport("psapi.dll", SetLastError = true)] private static extern bool GetModuleInformation(IntPtr h, IntPtr mod, out MODULEINFO info, int cb);

        [DllImport("kernel32.dll", SetLastError = true)] private static extern IntPtr VirtualAllocEx(IntPtr h, IntPtr addr, UIntPtr size, uint type, uint protect);
        [DllImport("kernel32.dll", SetLastError = true)] private static extern bool VirtualProtectEx(IntPtr h, IntPtr addr, UIntPtr size, uint protect, out uint old);
        [DllImport("kernel32.dll", SetLastError = true)] private static extern bool FlushInstructionCache(IntPtr h, IntPtr addr, UIntPtr size);
        [DllImport("ntdll.dll")] private static extern int NtSuspendProcess(IntPtr h);
        [DllImport("ntdll.dll")] private static extern int NtResumeProcess(IntPtr h);

        [StructLayout(LayoutKind.Sequential)]
        private struct MODULEINFO { public IntPtr Base; public uint Size; public IntPtr Entry; }

        private IntPtr _h;
        public int Pid { get; }
        public string Name { get; }

        /// <summary>Where the game's own exe sits in memory, and how big it is.</summary>
        public ulong ModuleBase { get; private set; }
        public uint ModuleSize { get; private set; }

        private RemoteProcess64(IntPtr h, int pid, string name) { _h = h; Pid = pid; Name = name; }

        /// <summary>
        /// Open a running 64-bit program, or null with the reason. <paramref name="readOnly"/> asks Windows
        /// for reading alone, so nothing here could change the program even by mistake.
        /// </summary>
        public static RemoteProcess64? Open(Process p, out string why, bool readOnly = false)
        {
            why = string.Empty;
            var h = OpenProcess(PROCESS_VM_READ | PROCESS_QUERY_INFORMATION | SYNCHRONIZE |
                                (readOnly ? 0 : PROCESS_VM_WRITE | PROCESS_VM_OPERATION | PROCESS_SUSPEND_RESUME),
                                false, p.Id);
            if (h == IntPtr.Zero) { why = "Windows wouldn't let Game Hunter open it (try running both the same way, not one as admin)"; return null; }
            if (IsWow64Process(h, out var wow) && wow) { CloseHandle(h); why = "it's a 32-bit program"; return null; }

            var rp = new RemoteProcess64(h, p.Id, p.ProcessName);
            var mods = new IntPtr[1];
            if (!EnumProcessModulesEx(h, mods, IntPtr.Size, out _, 0x02 /* LIST_MODULES_64BIT */) ||
                !GetModuleInformation(h, mods[0], out var info, Marshal.SizeOf<MODULEINFO>()))
            {
                rp.Dispose(); why = "couldn't find the game's code in memory"; return null;
            }
            rp.ModuleBase = (ulong)info.Base.ToInt64();
            rp.ModuleSize = info.Size;
            return rp;
        }

        public bool HasExited => _h == IntPtr.Zero || WaitForSingleObject(_h, 0) == 0;

        public byte[] Read(ulong addr, int size)
        {
            var buf = new byte[size];
            if (size == 0) return buf;
            if (!ReadProcessMemory(_h, (IntPtr)(long)addr, buf, (IntPtr)size, out var got) || got.ToInt64() != size)
                throw new Win32Exception(Marshal.GetLastWin32Error(), $"couldn't read 0x{addr:X}");
            return buf;
        }

        public bool TryRead(ulong addr, int size, out byte[] buf)
        {
            buf = new byte[size];
            return size > 0 && ReadProcessMemory(_h, (IntPtr)(long)addr, buf, (IntPtr)size, out var got) && got.ToInt64() == size;
        }

        public byte U8(ulong a) => Read(a, 1)[0];
        public ushort U16(ulong a) => BitConverter.ToUInt16(Read(a, 2), 0);
        public int I32(ulong a) => BitConverter.ToInt32(Read(a, 4), 0);
        public uint U32(ulong a) => BitConverter.ToUInt32(Read(a, 4), 0);
        public ulong U64(ulong a) => BitConverter.ToUInt64(Read(a, 8), 0);
        public float F32(ulong a) => BitConverter.ToSingle(Read(a, 4), 0);

        public void Write(ulong addr, byte[] data)
        {
            if (data.Length == 0) return;
            if (!WriteProcessMemory(_h, (IntPtr)(long)addr, data, (IntPtr)data.Length, out var put) || put.ToInt64() != data.Length)
                throw new Win32Exception(Marshal.GetLastWin32Error(), $"couldn't write 0x{addr:X}");
        }

        public void W8(ulong a, byte v) => Write(a, new[] { v });
        public void W16(ulong a, ushort v) => Write(a, BitConverter.GetBytes(v));
        public void W32(ulong a, int v) => Write(a, BitConverter.GetBytes(v));
        public void WF32(ulong a, float v) => Write(a, BitConverter.GetBytes(v));

        /// <summary>
        /// Follow a pointer chain: read the pointer at <paramref name="start"/>, add the next
        /// offset, read again..., the last offset added without reading. 0 if a link is empty.
        /// </summary>
        public ulong Follow(ulong start, params int[] offsets)
        {
            ulong a = start;
            for (int i = 0; i < offsets.Length; i++)
            {
                if (!TryRead(a, 8, out var b)) return 0;
                a = BitConverter.ToUInt64(b, 0);
                if (a == 0) return 0;
                a += (ulong)(long)offsets[i];
            }
            return a;
        }

        /// <summary>
        /// Find every place a byte pattern shows up in the game's exe ("48 8B 05 ?? ?? ?? ?? 48 85 C0",
        /// ?? for any byte). Read in chunks with an overlap, so a match across two is still found.
        /// </summary>
        public List<ulong> ScanAll(string pattern)
        {
            var (bytes, mask) = ParsePattern(pattern);
            var hits = new List<ulong>();
            const int chunk = 1 << 20;
            int overlap = bytes.Length - 1;
            for (ulong off = 0; off < ModuleSize; off += (ulong)(chunk - overlap))
            {
                int len = (int)Math.Min((ulong)chunk, ModuleSize - off);
                if (len < bytes.Length) break;
                if (!TryRead(ModuleBase + off, len, out var buf)) buf = ReadByPage(ModuleBase + off, len);
                for (int from = 0; ;)
                {
                    int hit = Find(buf, len, bytes, mask, from);
                    if (hit < 0) break;
                    hits.Add(ModuleBase + off + (ulong)hit);
                    from = hit + 1;
                }
            }
            return hits;
        }

        /// <summary>A stretch that may have unreadable pages in it: those come back as zeroes.</summary>
        internal byte[] ReadLoose(ulong addr, int size) => TryRead(addr, size, out var b) ? b : ReadByPage(addr, size);

        /// <summary>A stretch with unreadable pages in it: those come back as zeroes.</summary>
        private byte[] ReadByPage(ulong addr, int size)
        {
            var all = new byte[size];
            for (int at = 0; at < size;)
            {
                int n = Math.Min(size - at, 0x1000 - (int)((addr + (ulong)at) & 0xFFF));
                if (TryRead(addr + (ulong)at, n, out var page)) Array.Copy(page, 0, all, at, n);
                at += n;
            }
            return all;
        }

        /// <summary>Change code: lift the page's write protection for the length of the write.</summary>
        public void Patch(ulong addr, byte[] data)
        {
            var size = (UIntPtr)(uint)data.Length;
            if (!VirtualProtectEx(_h, (IntPtr)(long)addr, size, 0x40 /* PAGE_EXECUTE_READWRITE */, out var old))
                throw new Win32Exception(Marshal.GetLastWin32Error(), $"couldn't unprotect 0x{addr:X}");
            try { Write(addr, data); }
            finally
            {
                VirtualProtectEx(_h, (IntPtr)(long)addr, size, old, out _);
                FlushInstructionCache(_h, (IntPtr)(long)addr, size);
            }
        }

        /// <summary>Memory of our own inside the game, readable, writable and runnable. Stays until it closes.</summary>
        public ulong Alloc(int size)
        {
            var p = VirtualAllocEx(_h, IntPtr.Zero, (UIntPtr)(uint)size, 0x3000 /* commit, reserve */, 0x40);
            if (p == IntPtr.Zero) throw new Win32Exception(Marshal.GetLastWin32Error(), "couldn't allocate in the game");
            return (ulong)p.ToInt64();
        }

        /// <summary>Stop every thread in the game while <paramref name="work"/> runs, so code is never changed under it.</summary>
        public void Frozen(Action work)
        {
            var suspended = NtSuspendProcess(_h) == 0;
            try { work(); }
            finally { if (suspended) NtResumeProcess(_h); }
        }

        /// <summary>
        /// x64 code reaches its globals relative to the next instruction: the 4-byte offset at
        /// <paramref name="at"/> + <paramref name="dispOffset"/>, counted from the instruction's
        /// end (<paramref name="at"/> + <paramref name="instrLength"/>). This gives the global's address.
        /// </summary>
        public ulong RipTarget(ulong at, int dispOffset, int instrLength) =>
            at == 0 ? 0 : (ulong)((long)at + instrLength + I32(at + (ulong)dispOffset));

        private static (byte[] bytes, bool[] mask) ParsePattern(string pattern)
        {
            var parts = pattern.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            var bytes = new byte[parts.Length];
            var mask = new bool[parts.Length];
            for (int i = 0; i < parts.Length; i++)
            {
                if (parts[i].StartsWith('?')) continue;
                bytes[i] = byte.Parse(parts[i], NumberStyles.HexNumber, CultureInfo.InvariantCulture);
                mask[i] = true;
            }
            return (bytes, mask);
        }

        private static int Find(byte[] buf, int len, byte[] pat, bool[] mask, int from)
        {
            int first = Array.IndexOf(mask, true);
            if (first < 0) return -1;
            for (int i = first + from; i <= len - pat.Length + first; i++)
            {
                i = Array.IndexOf(buf, pat[first], i, len - pat.Length + first - i + 1);
                if (i < 0) return -1;
                int s = i - first, j = 0;
                for (; j < pat.Length; j++)
                    if (mask[j] && buf[s + j] != pat[j]) break;
                if (j == pat.Length) return s;
            }
            return -1;
        }

        public void Dispose()
        {
            if (_h != IntPtr.Zero) { CloseHandle(_h); _h = IntPtr.Zero; }
        }
    }
}
