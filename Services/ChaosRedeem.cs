using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using GameTracker.Models;

namespace GameTracker.Services
{
    /// <summary>
    /// "!chaos": 100 premium gems for something at random in the game that's open. It's built in,
    /// so there's no switch, price or command for it anywhere in the settings.
    ///
    /// It picks from everything the open game has, whether or not that effect is switched on in
    /// Tavern Control: the game's ready-made effects, the streamer's own pokes for it, and on
    /// BizHawk the Any game effects too. Two things still hold: the Game Effects master switch,
    /// and "Allow the rough ones" for the ones that lose progress (resetting the game).
    /// </summary>
    public static class ChaosRedeem
    {
        public const string Command = "!chaos";
        public const int Price = 100;

        public sealed record Pick(GameMemoryEffect Poke, PackEffectChoice Choice);

        /// <summary>When chat last got something out of it, or null if not since Game Hunter started.</summary>
        public static DateTime? LastUtc { get; private set; }

        /// <summary>The line is somebody typing the command (it has to come first, on its own word).</summary>
        public static bool Typed(string? line) => ChatWordMatch.Typed(line, Command) > 0;

        /// <summary>Chat could buy it right now: effects and gems on, a game open, something to pick.</summary>
        public static bool ForSale(ChatFeatureSettings f) =>
            f.PremiumEnabled && GameEffectService.Settings.Enabled && Pool(GameEffectService.Settings).Count > 0;

        /// <summary>Everything it may pick from in the open game.</summary>
        public static List<Pick> Pool(GameEffectSettings set)
        {
            var list = new List<Pick>();
            if (!GameEffectService.HasGame) return list;

            foreach (var p in GameEffectService.LoadedPack()?.Pokes ?? new())
                list.Add(new(set.Effective(p), set.ChoiceFor(p)));
            foreach (var p in GameEffectService.LoadedProfiles().SelectMany(g => g.Effects))
                list.Add(new(set.Effective(p), set.ChoiceFor(p)));

            // The Any game effects are the emulator's. A PC game has none.
            if (!GameEffectService.IsPcGame)
            {
                var ov = TavernMenuService.LoadedOverride(set);
                foreach (var p in TavernMenuService.AnyGame.Pokes.Where(p => CanWork(set, p.Id)))
                    list.Add(new(TavernMenuService.AnyGamePoke(set, p), TavernMenuService.AnyChoiceFor(set, p, ov)));
            }
            return list.Where(p => p.Poke.Id.Length > 0)
                       .GroupBy(p => p.Poke.Id, StringComparer.OrdinalIgnoreCase).Select(g => g.First()).ToList();
        }

        // Leaves out what would do nothing anybody sees here: a quiet checkpoint, no picture or words set up, no rewind being kept,
        // a trick only the NES core knows. And the rough ones, unless they're allowed.
        private static bool CanWork(GameEffectSettings set, string id)
        {
            var def = GameEffectCatalog.Find(id);
            if (def == null || (def.Destructive && !set.AllowDestructive)) return false;
            return def.Id switch
            {
                "big_image" or "message" => set.Options.Any(o =>
                    string.Equals(o.Id, id, StringComparison.OrdinalIgnoreCase) && !string.IsNullOrWhiteSpace(o.Args)),
                "checkpoint" => false,
                "rewind" => set.RewindSeconds > 0,
                "no_sprites" or "no_background" => string.Equals(GameEffectService.System, "NES", StringComparison.OrdinalIgnoreCase),
                _ => true,
            };
        }

        /// <summary>
        /// One buy. It tries effects in a random order until one happens, so a pick the game turns
        /// down isn't what the viewer paid for. It ends with Started or with GaveUp.
        /// Only a game that's slow to say no gets both: chat was told, and then the gems go back.
        /// Everything runs through <see cref="Post"/> (the window's thread).
        /// </summary>
        public sealed class Roll
        {
            public required string User { get; init; }
            public required Action<Action> Post { get; init; }
            /// <summary>It happened: what it was.</summary>
            public required Action<Pick, string> Started { get; init; }
            /// <summary>Picked, but it has to wait for room: what, and its place in line.</summary>
            public required Action<string, int> Queued { get; init; }
            /// <summary>Nothing could happen: why. The gems go back.</summary>
            public required Action<string> GaveUp { get; init; }

            /// <summary>How long the game gets to turn a pick down before chat is told about it.</summary>
            public TimeSpan Settle { get; init; } = TimeSpan.FromSeconds(1.5);

            /// <summary>Picks the game may turn down before it's called off.</summary>
            public const int MaxRefusals = 8;

            private Queue<Pick> _left = new();
            private int _refused;
            private bool _over, _takenBack;
            private string _why = "there's nothing to pick from in this game";

            public void Go(IEnumerable<Pick> pool)
            {
                _left = new Queue<Pick>(pool.OrderBy(_ => Random.Shared.Next()));
                Next();
            }

            private void Next()
            {
                while (!_over && _left.Count > 0 && _refused < MaxRefusals)
                {
                    var pick = _left.Dequeue();
                    var (args, what) = OneLot(pick);
                    bool answered = false;   // this pick is dealt with
                    bool told = false;       // chat has heard that it happened

                    void Refused(string why) => Post(() =>
                    {
                        if (told && !_takenBack) { _takenBack = true; GaveUp($"{what} didn't happen: {why}"); }
                        if (answered) return;
                        answered = true;
                        _refused++;
                        _why = $"{what} didn't happen: {why}";
                        Next();
                    });
                    void Landed() => _ = Task.Delay(Settle).ContinueWith(_ => Post(() =>
                    {
                        if (answered || _over) return;
                        answered = told = _over = true;
                        LastUtc = DateTime.UtcNow;
                        Started(pick, what);
                    }), TaskScheduler.Default);

                    var r = GameEffectService.FireOrQueue(pick.Poke.Id, User, null, args, what,
                        later => Post(() =>
                        {
                            if (answered || _over) return;
                            if (later == GameEffectService.FireResult.Fired) { Landed(); return; }
                            answered = true;
                            _why = GameEffectService.Explain(later, what);
                            // The streamer dropped it, or it waited too long: that's a refund, not another go.
                            if (later is GameEffectService.FireResult.Cancelled or GameEffectService.FireResult.TimedOut) End();
                            else Next();
                        }), out var place, Refused, evenIfOff: true);

                    if (r == GameEffectService.FireResult.Fired) { Landed(); return; }
                    if (r == GameEffectService.FireResult.Queued) { Queued(what, place); return; }
                    _why = GameEffectService.Explain(r, what);
                    // Nothing else would get through either.
                    if (r is GameEffectService.FireResult.Disabled or GameEffectService.FireResult.NotConnected
                          or GameEffectService.FireResult.NoGame) break;
                }
                End();
            }

            private void End()
            {
                if (_over) return;
                _over = true;
                GaveUp(_why);
            }

            // One lot of it, the amount one price buys: "!spawn" once, "Heal 20 HP".
            private static (string? Args, string What) OneLot(Pick pick)
            {
                var (poke, c) = pick;
                if (poke.CountMax > 1) return ("count=1", TavernMenuService.ChatLabel(poke.Label));
                if (c.Amounts && EffectAmount.Of(poke) is { } kind)
                {
                    int step = EffectAmount.StepOf(c, kind);
                    return (EffectAmount.Arg(step), TavernMenuService.ChatLabel(EffectAmount.With(poke, step).Label));
                }
                return (null, TavernMenuService.ChatLabel(poke.Label));
            }
        }
    }
}
