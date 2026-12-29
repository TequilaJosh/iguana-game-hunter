using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Threading;

namespace GameTracker.Services.Native
{
    /// <summary>
    /// Tavern Control for PC games that don't run in BizHawk. It stands in for the BizHawk Lua
    /// script: it polls <see cref="GameEffectService.Poll"/> itself, saying which game is up,
    /// and carries out the "native" commands that come back inside the game's own process.
    ///
    /// It only speaks while a game it knows is running, so it never talks over BizHawk. While
    /// that game sits in its menus (or in a multiplayer match, where changing one computer's
    /// game would split it from everyone else's) it says "no game", and chat's buys wait.
    /// </summary>
    public static class NativeGameHost
    {
        public const string PcSystem = "PC";

        private static Thread? _thread;
        private static volatile bool _stop;

        /// <summary>The game it's hooked into right now, for the status line ("" = none).</summary>
        public static string Status { get; private set; } = string.Empty;

        /// <summary>One line on what to do next, to go under <see cref="Status"/> ("" = none).</summary>
        public static string Hint { get; private set; } = string.Empty;

        /// <summary>A PC game is running but no match is being played (menus, multiplayer, or it
        /// couldn't be hooked): the windows say so instead of talking about BizHawk.</summary>
        public static bool Waiting => Status.Length > 0 && !GameEffectService.HasGame;

        private static void Say(string status, string hint) { Status = status; Hint = hint; }

        public static void Start()
        {
            if (_thread != null) return;
            _stop = false;
            _thread = new Thread(Run) { IsBackground = true, Name = "Native game effects" };
            _thread.Start();
        }

        /// <summary>The app is closing: end every effect and let go of the game (the Remaster gets its own code back) first.</summary>
        public static void Stop()
        {
            _stop = true;
            _thread?.Join(2000);
        }

        // Game Hunter and Tequilas' Tavern can both do this, and may both be open. Only one at a
        // time may be inside a game, or they'd write over each other's calls.
        private static Mutex? _turn;

        private static bool TakeTurn()
        {
            if (_turn != null) return true;
            var m = new Mutex(false, "Local\\TavernControl.NativeGame");
            bool mine;
            try { mine = m.WaitOne(0); } catch (AbandonedMutexException) { mine = true; }   // the other one crashed
            if (mine) _turn = m; else m.Dispose();
            return mine;
        }

        private static void GiveTurn()
        {
            if (_turn == null) return;
            try { _turn.ReleaseMutex(); } catch { }
            _turn.Dispose();
            _turn = null;
        }

        /// <summary>Every PC game Game Hunter can hook, looked for in this order.</summary>
        private static readonly NativeGameKind[] Kinds = { War2Native.Kind, War2Native.RemasterKind, CncNative.Kind, DragonQuest12Native.Kind, LookOutsideNative.Kind };

        private static void Run()
        {
            INativeGame? game = null;
            var nextLook = DateTime.MinValue;
            var failed = new List<string>();
            bool wasPlaying = false;

            while (!_stop)
            {
                try
                {
                    // ---- find a game (every few seconds, and only when one is actually running)
                    if (game == null || game.HasExited)
                    {
                        if (game != null) { Drop(ref game); Say(string.Empty, string.Empty); wasPlaying = false; }
                        if (DateTime.UtcNow < nextLook) { Thread.Sleep(250); continue; }
                        nextLook = DateTime.UtcNow.AddSeconds(3);

                        var kind = Kinds.FirstOrDefault(k => { try { return k.IsRunning(); } catch { return false; } });
                        if (kind == null)
                        {
                            Say(string.Empty, string.Empty);   // closed after a failed hook: nothing to report
                            continue;
                        }

                        if (!TakeTurn())
                        {
                            Say(kind.Title + ": another app is running its effects",
                                "Game Hunter and Tequilas' Tavern can't both do it. Close the other one to use this one.");
                            continue;
                        }
                        INativeGame? hooked = null; string why;
                        try { (hooked, why) = kind.Attach(); }
                        finally { if (hooked == null) GiveTurn(); }
                        if (hooked == null)
                        {
                            Say(kind.Title + ": " + why, kind.AttachHint);
                            nextLook = DateTime.UtcNow.AddSeconds(10);
                            continue;
                        }
                        game = hooked;
                    }

                    var (playing, status, hint) = game.Look();
                    if (!playing && wasPlaying) game.StopAll();   // the match ended: nothing carries into the next
                    wasPlaying = playing;
                    Say(status, hint);
                    game.Upkeep(playing);

                    // ---- talk to Tavern Control, as the BizHawk script would
                    var body = new StringBuilder();
                    body.Append("script=2\n");
                    body.Append("sys=").Append(playing ? PcSystem : "NULL").Append('\n');
                    body.Append("rom=").Append(game.RomId).Append('\n');
                    body.Append("game=").Append(game.Title).Append('\n');
                    body.Append("active=").Append(string.Join(",", game.ActiveIds)).Append('\n');
                    if (failed.Count > 0) { body.Append("failed=").Append(string.Join(";", failed)).Append('\n'); failed.Clear(); }

                    var reply = GameEffectService.Poll(body.ToString());
                    foreach (var raw in reply.Split('\n'))
                    {
                        var line = raw.Trim();
                        if (line == "clear=1") { game.StopAll(); continue; }
                        if (line.StartsWith("X ", StringComparison.Ordinal) && int.TryParse(line[2..].Trim(), out var xid))
                        { game.Stop(xid); continue; }
                        if (!line.StartsWith("C ", StringComparison.Ordinal)) continue;

                        // C id effect secs args
                        var parts = line.Split(' ', 5);
                        if (parts.Length < 4 || !int.TryParse(parts[1], out var id)) continue;
                        double.TryParse(parts[3], NumberStyles.Float, CultureInfo.InvariantCulture, out var secs);
                        var args = parts.Length > 4 && parts[4] != "-" ? parts[4] : string.Empty;
                        try
                        {
                            if (parts[2] != "native") throw new InvalidOperationException($"only {game.Title}'s own effects work here");
                            if (!playing) throw new InvalidOperationException("no game is being played");
                            game.Start(id, secs, args);
                        }
                        catch (Exception ex)
                        {
                            failed.Add(id + ":" + ex.Message.Replace(';', ',').Replace('\n', ' '));
                        }
                    }
                }
                catch
                {
                    // The game closed under us, or a read failed mid-change: start over.
                    if (game != null && game.HasExited) Drop(ref game);
                }
                Thread.Sleep(100);
            }
            Drop(ref game);
            Say(string.Empty, string.Empty);
        }

        private static void Drop(ref INativeGame? game)
        {
            try { game?.Dispose(); } catch { }
            game = null;
            GiveTurn();
        }
    }
}
