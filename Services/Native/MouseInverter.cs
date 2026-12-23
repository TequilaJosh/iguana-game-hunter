using System;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Threading;

namespace GameTracker.Services.Native
{
    /// <summary>
    /// Turns the mouse back to front while one game's window is in front: move right and the
    /// pointer goes left, move up and it goes down. A low-level mouse hook swallows each real
    /// move and puts the pointer where the opposite move would have taken it. Anywhere else
    /// on the desktop the mouse works as normal, and it all comes off when stopped.
    /// </summary>
    public sealed class MouseInverter : IDisposable
    {
        private const int WH_MOUSE_LL = 14, WM_MOUSEMOVE = 0x0200, WM_QUIT = 0x0012;
        private const uint LLMHF_INJECTED = 0x01;

        [StructLayout(LayoutKind.Sequential)] private struct POINT { public int X, Y; }
        [StructLayout(LayoutKind.Sequential)] private struct RECT { public int L, T, R, B; }
        [StructLayout(LayoutKind.Sequential)]
        private struct MSLLHOOKSTRUCT { public POINT pt; public uint mouseData, flags, time; public IntPtr extra; }
        [StructLayout(LayoutKind.Sequential)]
        private struct MSG { public IntPtr hwnd; public uint message; public IntPtr w, l; public uint time; public POINT pt; }

        private delegate IntPtr HookProc(int code, IntPtr w, IntPtr l);
        [DllImport("user32.dll", SetLastError = true)] private static extern IntPtr SetWindowsHookEx(int id, HookProc fn, IntPtr mod, uint thread);
        [DllImport("user32.dll")] private static extern bool UnhookWindowsHookEx(IntPtr h);
        [DllImport("user32.dll")] private static extern IntPtr CallNextHookEx(IntPtr h, int code, IntPtr w, IntPtr l);
        [DllImport("user32.dll")] private static extern int GetMessage(out MSG m, IntPtr hwnd, uint min, uint max);
        [DllImport("user32.dll")] private static extern bool PostThreadMessage(uint thread, uint msg, IntPtr w, IntPtr l);
        [DllImport("user32.dll")] private static extern bool GetCursorPos(out POINT p);
        [DllImport("user32.dll")] private static extern bool SetCursorPos(int x, int y);
        [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
        [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);
        [DllImport("user32.dll")] private static extern bool GetWindowRect(IntPtr h, out RECT r);
        [DllImport("kernel32.dll")] private static extern uint GetCurrentThreadId();
        [DllImport("kernel32.dll")] private static extern IntPtr GetModuleHandle(string? name);

        private readonly int _pid;
        private readonly Thread _thread;
        private HookProc? _proc;          // held so the collector never takes it while hooked
        private uint _threadId;
        private volatile bool _invertX = true, _invertY = true;

        public MouseInverter(int gamePid, bool invertX = true, bool invertY = true)
        {
            _pid = gamePid;
            _invertX = invertX; _invertY = invertY;
            var ready = new ManualResetEventSlim();
            _thread = new Thread(() => Run(ready)) { IsBackground = true, Name = "Mouse inverter" };
            _thread.Start();
            ready.Wait(2000);
        }

        private void Run(ManualResetEventSlim ready)
        {
            _threadId = GetCurrentThreadId();
            _proc = Hook;
            var h = SetWindowsHookEx(WH_MOUSE_LL, _proc, GetModuleHandle(null), 0);
            ready.Set();
            if (h == IntPtr.Zero) return;
            try { while (GetMessage(out _, IntPtr.Zero, 0, 0) > 0) { } }
            finally { UnhookWindowsHookEx(h); }
        }

        private bool GameInFront()
        {
            var fg = GetForegroundWindow();
            if (fg == IntPtr.Zero) return false;
            GetWindowThreadProcessId(fg, out var pid);
            return pid == _pid;
        }

        private IntPtr Hook(int code, IntPtr w, IntPtr l)
        {
            try
            {
                if (code >= 0 && (int)w == WM_MOUSEMOVE)
                {
                    var info = Marshal.PtrToStructure<MSLLHOOKSTRUCT>(l);
                    if ((info.flags & LLMHF_INJECTED) == 0 && GameInFront() && GetCursorPos(out var now))
                    {
                        // Where the move would have gone, turned round about where the pointer is.
                        int dx = info.pt.X - now.X, dy = info.pt.Y - now.Y;
                        int x = now.X + (_invertX ? -dx : dx), y = now.Y + (_invertY ? -dy : dy);
                        if (GetWindowRect(GetForegroundWindow(), out var r))
                        {
                            x = Math.Clamp(x, r.L, r.R - 1);
                            y = Math.Clamp(y, r.T, r.B - 1);
                        }
                        SetCursorPos(x, y);
                        return (IntPtr)1;   // the real move never happens
                    }
                }
            }
            catch { /* never take the mouse down with us */ }
            return CallNextHookEx(IntPtr.Zero, code, w, l);
        }

        public void Dispose()
        {
            if (_threadId != 0) PostThreadMessage(_threadId, WM_QUIT, IntPtr.Zero, IntPtr.Zero);
            _thread.Join(1000);
        }
    }
}
