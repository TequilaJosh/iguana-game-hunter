using System;
using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;

namespace GameTracker.Services.Native
{
    /// <summary>
    /// Reading and writing another program's memory: what the BizHawk Lua script does from
    /// inside the emulator, done from outside for a PC game that runs on its own. Every
    /// address is a 32-bit one, since the old games this is for are 32-bit programs.
    /// </summary>
    public sealed class RemoteProcess : IDisposable
    {
        private const uint PROCESS_VM_READ = 0x0010, PROCESS_VM_WRITE = 0x0020, PROCESS_VM_OPERATION = 0x0008,
                            PROCESS_QUERY_INFORMATION = 0x0400, PROCESS_SUSPEND_RESUME = 0x0800, SYNCHRONIZE = 0x00100000;
        private const uint MEM_COMMIT = 0x1000, MEM_RESERVE = 0x2000, PAGE_EXECUTE_READWRITE = 0x40;

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern IntPtr OpenProcess(uint access, bool inherit, int pid);
        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool CloseHandle(IntPtr h);
        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool ReadProcessMemory(IntPtr h, IntPtr addr, byte[] buf, int size, out IntPtr read);
        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool WriteProcessMemory(IntPtr h, IntPtr addr, byte[] buf, int size, out IntPtr written);
        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern IntPtr VirtualAllocEx(IntPtr h, IntPtr addr, UIntPtr size, uint type, uint protect);
        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool VirtualProtectEx(IntPtr h, IntPtr addr, UIntPtr size, uint protect, out uint old);
        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool FlushInstructionCache(IntPtr h, IntPtr addr, UIntPtr size);
        [DllImport("kernel32.dll")]
        private static extern uint WaitForSingleObject(IntPtr h, uint ms);
        [DllImport("ntdll.dll")]
        private static extern int NtSuspendProcess(IntPtr h);
        [DllImport("ntdll.dll")]
        private static extern int NtResumeProcess(IntPtr h);

        private IntPtr _h;
        public int Pid { get; }
        public string Name { get; }

        private RemoteProcess(IntPtr h, int pid, string name) { _h = h; Pid = pid; Name = name; }

        /// <summary>Is a program by this name running? Asked every few seconds, so nothing is left open.</summary>
        public static bool IsRunning(string name)
        {
            var found = Process.GetProcessesByName(name);
            foreach (var p in found) p.Dispose();
            return found.Length > 0;
        }

        /// <summary>Open a running program by its process id, or null if Windows won't let us.</summary>
        public static RemoteProcess? Open(Process p)
        {
            var h = OpenProcess(PROCESS_VM_READ | PROCESS_VM_WRITE | PROCESS_VM_OPERATION | PROCESS_QUERY_INFORMATION |
                                PROCESS_SUSPEND_RESUME | SYNCHRONIZE, false, p.Id);
            return h == IntPtr.Zero ? null : new RemoteProcess(h, p.Id, p.ProcessName);
        }

        [DllImport("psapi.dll", SetLastError = true)]
        private static extern bool EnumProcessModulesEx(IntPtr h, [Out] IntPtr[] mods, int cb, out int needed, uint filter);
        [DllImport("psapi.dll", CharSet = CharSet.Unicode)]
        private static extern uint GetModuleBaseNameW(IntPtr h, IntPtr mod, System.Text.StringBuilder name, int size);

        /// <summary>Where a DLL is loaded in the (32-bit) program, by file name, or null.</summary>
        public uint? ModuleBase(string fileName)
        {
            var mods = new IntPtr[1024];
            if (!EnumProcessModulesEx(_h, mods, mods.Length * IntPtr.Size, out var needed, 0x01 /* LIST_MODULES_32BIT */))
                return null;
            var sb = new System.Text.StringBuilder(260);
            for (int i = 0; i < Math.Min(mods.Length, needed / IntPtr.Size); i++)
            {
                sb.Clear();
                if (GetModuleBaseNameW(_h, mods[i], sb, sb.Capacity) == 0) continue;
                if (string.Equals(sb.ToString(), fileName, StringComparison.OrdinalIgnoreCase))
                    return (uint)mods[i].ToInt64();
            }
            return null;
        }

        /// <summary>
        /// The slot in a loaded module's import table that holds <paramref name="dll"/>!<paramref name="func"/>,
        /// read from the module's own headers in memory; null if it doesn't import it by name.
        /// </summary>
        public uint? ImportSlot(uint module, string dll, string func)
        {
            if (!TryRead(module + 0x3C, 4, out var lf)) return null;
            var nt = module + BitConverter.ToUInt32(lf, 0);
            if (!TryRead(nt + 0x80, 8, out var dir)) return null;          // PE32: the import directory
            var imp = BitConverter.ToUInt32(dir, 0);
            if (imp == 0) return null;
            for (uint d = module + imp; ; d += 20)
            {
                if (!TryRead(d, 20, out var desc)) return null;
                uint oft = BitConverter.ToUInt32(desc, 0), name = BitConverter.ToUInt32(desc, 12), ft = BitConverter.ToUInt32(desc, 16);
                if (name == 0) return null;
                if (!string.Equals(CString(module + name), dll, StringComparison.OrdinalIgnoreCase)) continue;
                var names = oft != 0 ? oft : ft;
                for (uint i = 0; ; i++)
                {
                    var thunk = U32(module + names + 4 * i);
                    if (thunk == 0) break;
                    if ((thunk & 0x80000000) != 0) continue;              // by ordinal
                    if (CString(module + thunk + 2) == func) return module + ft + 4 * i;
                }
            }
        }

        private string CString(uint at)
        {
            if (!TryRead(at, 64, out var b)) return string.Empty;
            var n = Array.IndexOf(b, (byte)0);
            return System.Text.Encoding.ASCII.GetString(b, 0, n < 0 ? b.Length : n);
        }

        /// <summary>The program has closed.</summary>
        public bool HasExited => _h == IntPtr.Zero || WaitForSingleObject(_h, 0) == 0;

        public byte[] Read(uint addr, int size)
        {
            var buf = new byte[size];
            if (size == 0) return buf;
            if (!ReadProcessMemory(_h, (IntPtr)addr, buf, size, out var got) || got.ToInt64() != size)
                throw new Win32Exception(Marshal.GetLastWin32Error(), $"couldn't read 0x{addr:X8}");
            return buf;
        }

        public bool TryRead(uint addr, int size, out byte[] buf)
        {
            buf = new byte[size];
            return ReadProcessMemory(_h, (IntPtr)addr, buf, size, out var got) && got.ToInt64() == size;
        }

        public byte U8(uint a) => Read(a, 1)[0];
        public ushort U16(uint a) => BitConverter.ToUInt16(Read(a, 2), 0);
        public uint U32(uint a) => BitConverter.ToUInt32(Read(a, 4), 0);

        public void Write(uint addr, byte[] data)
        {
            if (data.Length == 0) return;
            if (!WriteProcessMemory(_h, (IntPtr)addr, data, data.Length, out var put) || put.ToInt64() != data.Length)
                throw new Win32Exception(Marshal.GetLastWin32Error(), $"couldn't write 0x{addr:X8}");
        }

        public void W8(uint a, byte v) => Write(a, new[] { v });
        public void W16(uint a, ushort v) => Write(a, BitConverter.GetBytes(v));
        public void W32(uint a, uint v) => Write(a, BitConverter.GetBytes(v));

        /// <summary>Change code: lift the page's write protection for the length of the write.</summary>
        public void Patch(uint addr, byte[] data)
        {
            if (!VirtualProtectEx(_h, (IntPtr)addr, (UIntPtr)(uint)data.Length, PAGE_EXECUTE_READWRITE, out var old))
                throw new Win32Exception(Marshal.GetLastWin32Error(), $"couldn't unprotect 0x{addr:X8}");
            try { Write(addr, data); }
            finally
            {
                VirtualProtectEx(_h, (IntPtr)addr, (UIntPtr)(uint)data.Length, old, out _);
                FlushInstructionCache(_h, (IntPtr)addr, (UIntPtr)(uint)data.Length);
            }
        }

        /// <summary>Memory of our own inside the program, readable, writable and runnable. Stays until it closes.</summary>
        public uint Alloc(int size)
        {
            var p = VirtualAllocEx(_h, IntPtr.Zero, (UIntPtr)(uint)size, MEM_COMMIT | MEM_RESERVE, PAGE_EXECUTE_READWRITE);
            if (p == IntPtr.Zero) throw new Win32Exception(Marshal.GetLastWin32Error(), "couldn't allocate in the game");
            var v = p.ToInt64();
            if (v > uint.MaxValue) throw new InvalidOperationException("the game isn't a 32-bit program");
            return (uint)v;
        }

        /// <summary>Stop every thread in the program while <paramref name="work"/> runs, so code is never changed under it.</summary>
        public void Frozen(Action work)
        {
            var suspended = NtSuspendProcess(_h) == 0;
            try { work(); }
            finally { if (suspended) NtResumeProcess(_h); }
        }

        public void Dispose()
        {
            if (_h != IntPtr.Zero) { CloseHandle(_h); _h = IntPtr.Zero; }
        }
    }
}
