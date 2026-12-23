using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Runtime.InteropServices;

namespace GameTracker.Services.Native
{
    /// <summary>Warcraft II (the GOG Battle.net Edition 2.02, or the Remaster), as the native host runs it.</summary>
    public sealed class War2Native : INativeGame
    {
        public static readonly NativeGameKind Kind = new()
        {
            Title = "Warcraft II",
            IsRunning = () => War2Game.ProcessNames.Any(n => Process.GetProcessesByName(n).Length > 0),
            Attach = () =>
            {
                var g = War2Game.Attach(out var why);
                return (g == null ? null : new War2Native(g), why);
            },
            AttachHint = "Effects need Warcraft II: Battle.net Edition 2.02, the GOG copy.",
        };

        /// <summary>
        /// The Remaster, only when the streamer has said yes to it: it's a game signed in to
        /// Battle.net, and Blizzard's terms don't allow changing it, so the risk is theirs to take.
        /// </summary>
        public static readonly NativeGameKind RemasterKind = new()
        {
            Title = "Warcraft II Remastered",
            IsRunning = () => GameEffectService.Settings.War2Remaster && Process.GetProcessesByName(War2Game.RemasterProcess).Length > 0,
            Attach = () =>
            {
                var g = War2Game.AttachRemaster(out var why);
                return (g == null ? null : new War2Native(g), why);
            },
            AttachHint = "The GOG copy of Warcraft II works with every effect.",
        };

        private readonly War2Game _game;
        private readonly War2Effects _fx;
        private uint _lastBeat;
        private DateTime _lastBeatUtc;

        private War2Native(War2Game game)
        {
            _game = game;
            _fx = new War2Effects(game);
            _lastBeat = game.Heartbeat;
            _lastBeatUtc = DateTime.UtcNow;
        }

        public string Title => _game.Remaster ? "Warcraft II Remastered" : "Warcraft II";
        public string RomId => _game.Remaster ? "war2remastered" : "war2bne202";
        public bool HasExited => _game.HasExited;

        public (bool playing, string status, string hint) Look()
        {
            bool hooked;
            try { hooked = _game.KeepHook(GameEffectService.Settings.War2Remaster); }
            catch (Exception ex) when (!_game.HasExited)
            {
                return (false, Title + ": effects can't go in", ex.Message + ". The GOG copy works with every effect.");
            }
            if (!hooked)
            {
                if (_game.Multiplayer)
                    return (false, "Warcraft II Remastered: multiplayer (effects off)", "Effects only work in single-player.");
                return (false, "Warcraft II Remastered: in the menus", "Start a single-player game and the effects go live.");
            }

            // The hook's heartbeat only goes up while a game is being played.
            var beat = _game.Heartbeat;
            if (beat != _lastBeat) { _lastBeat = beat; _lastBeatUtc = DateTime.UtcNow; }
            bool playing = DateTime.UtcNow - _lastBeatUtc < TimeSpan.FromSeconds(1.5) && !_game.Multiplayer;

            if (playing) return (true, Title + ": in a game", "Effects are live.");
            if (_game.Multiplayer)
                return (false, Title + ": multiplayer (effects off)",
                        "Effects stay off in multiplayer, so nobody's game splits from the others'.");
            return (false, Title + ": in the menus", "Start a single-player game and the effects go live.");
        }

        public void Upkeep(bool playing)
        {
            NotOnTop();
            if (playing) { _fx.Tick(); KeepMapStill(); }
        }

        public IEnumerable<int> ActiveIds => _fx.ActiveIds;
        public void Start(int id, double secs, string args) => _fx.Start(id, secs, args);
        public void Stop(int id) => _fx.Stop(id);
        public void StopAll() => _fx.StopAll();

        public void Dispose()
        {
            try { _fx.Dispose(); } catch { }
            try { _game.Dispose(); } catch { }
        }

        // ---- the window and the mouse, now that the mouse can leave the game window ----

        [StructLayout(LayoutKind.Sequential)] private struct RECT { public int L, T, R, B; }
        [StructLayout(LayoutKind.Sequential)] private struct POINT { public int X, Y; }
        [DllImport("user32.dll")] private static extern bool GetCursorPos(out POINT p);
        [DllImport("user32.dll")] private static extern bool GetWindowRect(IntPtr h, out RECT r);
        [DllImport("user32.dll")] private static extern bool GetClientRect(IntPtr h, out RECT r);
        [DllImport("user32.dll")] private static extern bool IsIconic(IntPtr h);
        [DllImport("user32.dll")] private static extern bool PostMessageW(IntPtr h, uint msg, IntPtr w, IntPtr l);
        [DllImport("user32.dll", EntryPoint = "GetWindowLongW")] private static extern int GetWindowLong(IntPtr h, int i);
        [DllImport("user32.dll")] private static extern bool SetWindowPos(IntPtr h, IntPtr after, int x, int y, int cx, int cy, uint flags);

        /// <summary>
        /// The DirectX wrapper makes its window "always on top" even when windowed, so it covers
        /// the poke tester, OBS and everything else. Take that off whenever it's put back (it is,
        /// each time the game comes to the front); the game is still on top while you're in it.
        /// </summary>
        private void NotOnTop()
        {
            var h = _game.Window;
            if (h == IntPtr.Zero || (GetWindowLong(h, -20 /* GWL_EXSTYLE */) & 0x8 /* WS_EX_TOPMOST */) == 0) return;
            SetWindowPos(h, new IntPtr(-2) /* HWND_NOTOPMOST */, 0, 0, 0, 0,
                         0x0001 | 0x0002 | 0x0010 | 0x0200);   // no size, no move, no activate, no owner order
        }

        private bool _mouseInside = true;

        /// <summary>
        /// The game only learns where the mouse is from mouse-move messages, so when it leaves the
        /// window (to click the poke tester) the game still thinks it's on the edge it went over,
        /// and scrolls the map that way until it comes back. Once, as it leaves, tell the game the
        /// mouse is well inside instead. A third of the way in sits inside whether or not the
        /// wrapper scales the window down to the game's 640×480.
        /// </summary>
        private void KeepMapStill()
        {
            var h = _game.Window;
            if (h == IntPtr.Zero || IsIconic(h) || !GetCursorPos(out var p) || !GetWindowRect(h, out var w)) return;
            bool inside = p.X >= w.L && p.X < w.R && p.Y >= w.T && p.Y < w.B;
            if (inside) { _mouseInside = true; return; }
            if (!_mouseInside) return;
            _mouseInside = false;
            if (!GetClientRect(h, out var c)) return;
            int x = (c.R - c.L) / 3, y = (c.B - c.T) / 3;
            PostMessageW(h, 0x0200 /* WM_MOUSEMOVE */, IntPtr.Zero, new IntPtr((y << 16) | (x & 0xFFFF)));
        }
    }
}
