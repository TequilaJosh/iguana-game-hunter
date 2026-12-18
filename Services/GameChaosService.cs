using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using GameTracker.Models;

namespace GameTracker.Services
{
    /// <summary>
    /// The clock that lets chat's game effects happen without chat: every so many minutes it
    /// either fires something at random or puts three effects up for a vote and does whatever
    /// chat picks. Votes run through the ordinary poll (so "!vote 1" works and the overlay's
    /// poll block draws it) and never interrupt one the streamer started themselves.
    ///
    /// Nothing happens unless a game is actually loaded — the timer waits rather than banks
    /// up chaos while BizHawk sits on its menu.
    /// </summary>
    public static class GameChaosService
    {
        /// <summary>Who the effects are credited to, on the overlay and in chat.</summary>
        public const string Who = "the chaos timer";

        private static readonly object Gate = new();
        private static readonly Random Rng = new();
        private static Timer? _timer;
        private static DateTime _nextUtc = DateTime.MaxValue;
        private static DateTime _voteEndsUtc = DateTime.MaxValue;
        private static List<GameEffectDef> _ballot = new();
        // The result of our own vote stays on the overlay for a few seconds after it closes,
        // then clears itself -- otherwise it would sit there until the streamer noticed it,
        // and the next vote would find the poll block busy for the rest of the stream.
        private static DateTime _clearPollUtc = DateTime.MaxValue;
        private static bool _ourPoll;
        private static readonly TimeSpan ResultLingers = TimeSpan.FromSeconds(12);

        /// <summary>A line to say in chat. Nothing is said when no chat window is listening.</summary>
        public static event Action<string>? Say;

        /// <summary>Raised when the state changes, for anything showing the countdown.</summary>
        public static event Action? Changed;

        /// <summary>When the next chaos is due (null = never, it's switched off).</summary>
        public static DateTime? NextUtc
        {
            get { lock (Gate) return _nextUtc == DateTime.MaxValue ? null : _nextUtc; }
        }

        /// <summary>Seconds until the next one, or -1 when it's off.</summary>
        public static int SecondsLeft
        {
            get
            {
                var at = NextUtc;
                return at == null ? -1 : Math.Max(0, (int)Math.Round((at.Value - DateTime.UtcNow).TotalSeconds));
            }
        }

        /// <summary>True while a chaos vote of ours is open.</summary>
        public static bool VoteOpen { get { lock (Gate) return _ballot.Count > 0; } }

        /// <summary>Start the clock. Safe to call more than once.</summary>
        public static void Start()
        {
            lock (Gate) _timer ??= new Timer(_ => { try { Tick(); } catch { } }, null, 2000, 1000);
            Reschedule();
        }

        /// <summary>Stop the clock and forget any vote (shutdown, and the tests).</summary>
        public static void Stop()
        {
            Timer? t;
            lock (Gate)
            {
                t = _timer; _timer = null;
                _nextUtc = DateTime.MaxValue;
                _voteEndsUtc = DateTime.MaxValue;
                _ballot = new List<GameEffectDef>();
                _ourPoll = false;
                _clearPollUtc = DateTime.MaxValue;
            }
            try { t?.Dispose(); } catch { }
        }

        /// <summary>
        /// Don't wait for the clock: do it now. The editor's "chaos now" button, and how a
        /// streamer sets one off on purpose.
        /// </summary>
        public static void Now()
        {
            if (VoteOpen) return;                     // chat is already being asked
            var set = GameEffectService.Settings;
            if (set.ChaosVote && PollFree()) StartVote(set);
            else FireRandom();
        }

        /// <summary>Put the next one a full interval away (after a change of settings, or a fire).</summary>
        public static void Reschedule()
        {
            var minutes = GameEffectService.Settings.ChaosMinutes;
            lock (Gate)
                _nextUtc = minutes > 0 && GameEffectService.Settings.Enabled
                    ? DateTime.UtcNow.AddMinutes(minutes)
                    : DateTime.MaxValue;
            Changed?.Invoke();
        }

        /// <summary>
        /// One beat of the clock. Public so the tests can drive it without sitting through
        /// the minutes.
        /// </summary>
        public static void Tick()
        {
            var set = GameEffectService.Settings;

            // A vote of ours in progress: see it through, whatever the settings now say.
            if (VoteOpen)
            {
                if (DateTime.UtcNow >= VoteEnds()) FinishVote();
                return;
            }

            // Take our own finished result off the overlay once it has had its moment.
            bool drop;
            lock (Gate) drop = _ourPoll && DateTime.UtcNow >= _clearPollUtc;
            if (drop)
            {
                lock (Gate) { _ourPoll = false; _clearPollUtc = DateTime.MaxValue; }
                if (!PollService.IsOpen) PollService.Clear();
            }

            if (!set.Enabled || set.ChaosMinutes <= 0)
            {
                lock (Gate) _nextUtc = DateTime.MaxValue;
                return;
            }


            if (NextUtc == null) { Reschedule(); return; }        // was off, now on

            // No game, no chaos — and no backlog either: the wait starts when there's
            // something to mess with.
            if (!GameEffectService.HasGame) { Reschedule(); return; }
            if (DateTime.UtcNow < NextUtc!.Value) return;

            if (set.ChaosVote && PollFree()) StartVote(set);
            else FireRandom();
        }

        private static DateTime VoteEnds() { lock (Gate) return _voteEndsUtc; }

        /// <summary>
        /// True when the poll block is ours to use: empty, or still holding the result of our
        /// own last vote. A poll the streamer started is never pushed aside.
        /// </summary>
        private static bool PollFree()
        {
            if (!PollService.HasPoll) return true;
            lock (Gate) return _ourPoll && !PollService.IsOpen;
        }

        /// <summary>Effects the timer is allowed to pick: switched on, and self-contained.</summary>
        public static List<GameEffectDef> Eligible()
        {
            var set = GameEffectService.Settings;
            return GameEffectCatalog.All
                .Where(d => d.GoodForChaos)
                .Where(d => set.OptionFor(d.Id).Enabled)
                .ToList();
        }

        private static void FireRandom()
        {
            var pool = Eligible();
            if (pool.Count == 0) { Reschedule(); return; }

            var def = pool[Rng.Next(pool.Count)];
            var result = GameEffectService.Fire(def.Id, Who, ignoreCooldown: true);
            if (result == GameEffectService.FireResult.Fired)
            {
                Announce("🎲 Chaos! " + def.Label + (def.Timed ? "" : " (just the once)"));
                Reschedule();
                return;
            }

            // Too much happening at once: come back in a few seconds rather than lose the turn.
            if (result is GameEffectService.FireResult.TooBusy or GameEffectService.FireResult.Cooldown)
                lock (Gate) _nextUtc = DateTime.UtcNow.AddSeconds(10);
            else
                Reschedule();
        }

        private static void StartVote(GameEffectSettings set)
        {
            var pool = Eligible();
            if (pool.Count < 2) { FireRandom(); return; }

            var picks = pool.OrderBy(_ => Rng.Next()).Take(Math.Min(3, pool.Count)).ToList();
            var seconds = Math.Clamp(set.VoteSeconds, 5, 300);
            lock (Gate)
            {
                _ballot = picks;
                _voteEndsUtc = DateTime.UtcNow.AddSeconds(seconds);
                _ourPoll = true;
                _clearPollUtc = DateTime.MaxValue;
            }

            PollService.Start("What happens to the game?", picks.Select(p => p.Label).ToList());
            Announce("🗳️ Chaos vote! Type the number: " +
                     string.Join("  ", picks.Select((p, i) => $"{i + 1} = {p.Label}")) +
                     $"  ({seconds}s)");
            Changed?.Invoke();
        }

        private static void FinishVote()
        {
            List<GameEffectDef> ballot;
            lock (Gate)
            {
                ballot = _ballot;
                _ballot = new List<GameEffectDef>();
                _voteEndsUtc = DateTime.MaxValue;
            }
            if (ballot.Count == 0) return;

            var counts = PollService.Counts();
            PollService.End();
            lock (Gate) _clearPollUtc = DateTime.UtcNow + ResultLingers;

            // Nobody voted? Then the timer picks, so the stream still gets its chaos.
            int best = counts.Length > 0 ? counts.Max() : 0;
            GameEffectDef? winner = null;
            if (best > 0)
            {
                // A tie is settled by a coin toss, not by who happens to be first in the list.
                var tied = Enumerable.Range(0, Math.Min(counts.Length, ballot.Count))
                                     .Where(i => counts[i] == best).ToList();
                winner = ballot[tied[Rng.Next(tied.Count)]];
            }

            if (winner == null)
            {
                Announce("🗳️ Nobody voted, so the game gets whatever I like.");
                FireRandom();
                return;
            }

            var result = GameEffectService.Fire(winner.Id, Who, ignoreCooldown: true);
            Announce(result == GameEffectService.FireResult.Fired
                ? $"🗳️ Chat chose: {winner.Label}!"
                : $"🗳️ Chat chose {winner.Label}, but it couldn't happen: " +
                  GameEffectService.Explain(result, winner.Label).TrimEnd('.'));
            Reschedule();
        }

        private static void Announce(string line)
        {
            if (!GameEffectService.Settings.AnnounceInChat) return;
            try { Say?.Invoke(line); } catch { }
        }
    }
}
