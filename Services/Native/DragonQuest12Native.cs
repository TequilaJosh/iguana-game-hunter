using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;

namespace GameTracker.Services.Native
{
    /// <summary>
    /// DRAGON QUEST I &amp; II HD-2D Remake (Steam, app 2893570), a 64-bit Unreal Engine game.
    ///
    /// Every effect calls one of the game's own functions (<see cref="UnrealGame"/>), the ones
    /// its scripts use for gold, healing and damage, so the game keeps to its own limits. They
    /// only go in while a save is being played (the field or a battle), never on the title screen.
    /// </summary>
    public sealed class DragonQuest12Native : INativeGame
    {
        public const string GameTitle = "Dragon Quest I & II HD-2D";

        public static readonly NativeGameKind Kind = new()
        {
            Title = GameTitle,
            IsRunning = () => { using var p = Find(); return p != null; },
            Attach = () =>
            {
                using var p = Find();
                if (p == null) return (null, "it closed");
                var rp = RemoteProcess64.Open(p, out var why);
                if (rp == null) return (null, why);
                try
                {
                    var g = UnrealGame.Open(rp, out why);
                    if (g != null)
                    {
                        var fns = g.Functions(Needed, out var missing);
                        if (fns == null) why = "still starting up, or updated (missing " + missing + ")";
                        else if (g.Hook(out why)) return (new DragonQuest12Native(g, fns), string.Empty);
                    }
                }
                catch (Exception ex) { why = "couldn't hook it: " + ex.Message; }
                rp.Dispose();
                return (null, why);
            },
            AttachHint = "Effects need the Steam copy of DRAGON QUEST I & II HD-2D Remake.",
        };

        /// <summary>
        /// The running game, or null. Unreal games run as "Something-Win64-Shipping.exe" with a
        /// launcher exe in front, so it's picked out by the folder Steam installs it to
        /// ("DRAGON QUEST I&amp;II HD-2D Remake") and the window title as a fallback. Only processes
        /// whose names look like a game are opened up, to keep the check every few seconds cheap.
        /// </summary>
        private static Process? Find()
        {
            Process? game = null;
            foreach (var p in Process.GetProcesses())
            {
                if (game != null) { p.Dispose(); continue; }
                string n;
                try { n = p.ProcessName; } catch { p.Dispose(); continue; }   // it closed just now
                bool likely = n.EndsWith("-Shipping", StringComparison.OrdinalIgnoreCase) ||
                              n.Contains("DQ", StringComparison.OrdinalIgnoreCase) ||
                              n.Contains("DRAGON", StringComparison.OrdinalIgnoreCase);
                if (!likely) { p.Dispose(); continue; }
                try
                {
                    if (p.MainWindowHandle == IntPtr.Zero) { p.Dispose(); continue; }   // the launcher, or still starting up
                    string path = string.Empty;
                    try { path = p.MainModule?.FileName ?? string.Empty; } catch { }
                    if (IsDq12(path) || IsDq12(p.MainWindowTitle)) { game = p; continue; }
                }
                catch { }
                p.Dispose();
            }
            return game;
        }

        /// <summary>
        /// What the game holds in the battle being fought, as text, or null with why not. Uses its
        /// own way into the game, reading only, so chat's effects carry on meanwhile.
        /// </summary>
        public static (string? report, string why) ScanBattle(int hp, int mp, Action<string>? progress = null)
        {
            using var p = Find();
            if (p == null) return (null, "Dragon Quest I & II isn't running.");
            var rp = RemoteProcess64.Open(p, out var why);
            if (rp == null) return (null, why);
            using var g = UnrealGame.Open(rp, out why);
            if (g == null) { rp.Dispose(); return (null, why); }
            if (g.Functions(Needed, out var missing) == null) return (null, "The game is still starting up, or was updated (missing " + missing + ").");
            if (!DragonQuest12Battle.On(g)) return (null, "The game isn't in a battle right now. Get into one, then scan.");
            return (g.BattleReport(hp, mp, progress), string.Empty);
        }

        /// <summary>"DRAGON QUEST I&amp;II", "Dragon Quest I & II", "DQ I and II": the &amp; (or "and")
        /// is what tells it from III, which reads the same once the punctuation is gone.</summary>
        private static bool IsDq12(string s) => Dq12Name.IsMatch(s);

        private static readonly System.Text.RegularExpressions.Regex Dq12Name = new(
            @"(DRAGON[\s_-]*QUEST|DQ)[\s_-]*I[\s_-]*(&|AND|_)[\s_-]*II(?!I)",
            System.Text.RegularExpressions.RegexOptions.IgnoreCase | System.Text.RegularExpressions.RegexOptions.CultureInvariant);

        private const string Gold = "GameDataCoreFL.GetGameMoney", AddGold = "GameDataCoreFL.AddGameMoney",
                             TakeGold = "GameDataCoreFL.ReduceGameMoney", PartySize = "NicolaUnitDataFL.GetPartyMemberNum",
                             HealAll = "NicolaUnitDataFL.HealAllPartyMember",
                             HealHp = "NicolaUnitDataFL.HealPartyUnitHP", HurtHp = "NicolaUnitDataFL.ReducePartyUnitHP",
                             SafeHurt = "NicolaUnitDataFL.DebugModifyHp",
                             HealMp = "NicolaUnitDataFL.HealPartyUnitMP", DrainMp = "NicolaUnitDataFL.ReducePartyUnitMP",
                             AddExp = "NicolaUnitDataFL.DebugAddExp", LevelTo = "NicolaUnitDataFL.AddExpUnitlLevelUp",   // (the game's spelling)
                             AddItem = "NicolaItemDataFL.AddItem", ItemList = "NicolaItemDataFL.GetItemGopList",
                             FightsOn = "NicolaCheatManager.EnableEncount", FightsOff = "NicolaCheatManager.DisableEncount",
                             Fighting = "BattleFL.IsRunningBattle";
        private static readonly string[] Needed = { Gold, AddGold, TakeGold, PartySize, HealAll, HealHp, HurtHp, SafeHurt, HealMp, DrainMp,
                                                    AddExp, LevelTo, AddItem, ItemList, FightsOn, FightsOff, Fighting,
                                                    DragonQuest12Battle.ToText, DragonQuest12Battle.SetText, DragonQuest12Battle.SetBar };

        private readonly UnrealGame _g;
        private readonly Dictionary<string, UnrealGame.Fn> _fn;

        private DragonQuest12Native(UnrealGame g, Dictionary<string, UnrealGame.Fn> fn) { _g = g; _fn = fn; }

        public string Title => GameTitle;
        public string RomId => "dq12hd2d";
        public bool HasExited => _g.Mem.HasExited;

        public (bool playing, string status, string hint) Look()
        {
            var mode = _g.GameMode();
            // A battle runs on top of the field, so the mode stays "field" all through it.
            if (_g.IsA(mode, "NicolaFieldGameMode") || _g.IsA(mode, "NicolaBattleGameMode"))
            {
                _lastPlayed.Restart();
                return (true, GameTitle + ": playing", "Effects are live.");
            }
            // Walking through a door loads a map too: don't end "No monster fights" over that.
            if (_noFights.Count > 0 && mode == 0 && _lastPlayed.ElapsedMilliseconds < 15000)
                return (true, GameTitle + ": loading", "Effects are live.");
            return (false, GameTitle + ": title screen or loading", "Load a save or start a new game and the effects go live.");
        }

        // ---- the one effect that lasts: no monster fights. The game turns fights back on by
        // itself whenever it sets up an area, so they're turned off again every second.

        private readonly Dictionary<int, DateTime> _noFights = new();     // effect id -> when it's over
        private readonly Stopwatch _lastPlayed = Stopwatch.StartNew();
        private DateTime _nextFights;
        private bool _fightsBack = true;   // true to start with: a Game Hunter that closed mid-effect left them off

        public void Upkeep(bool playing)
        {
            foreach (var id in _noFights.Where(x => DateTime.UtcNow >= x.Value).Select(x => x.Key).ToList()) Stop(id);
            if (!playing || DateTime.UtcNow < _nextFights || (_noFights.Count == 0 && !_fightsBack)) return;
            _nextFights = DateTime.UtcNow.AddSeconds(1);
            if (_g.GameMode() == 0) return;           // between maps
            try
            {
                bool on = _noFights.Count == 0;
                Fights(on);
                if (on) _fightsBack = false;
            }
            catch (InvalidOperationException) { }     // loading: again in a second
        }

        private void Fights(bool on) => _g.Call((_fn[on ? FightsOn : FightsOff], Array.Empty<byte>()));

        public IEnumerable<int> ActiveIds => _noFights.Keys;

        public void Stop(int id)
        {
            if (!_noFights.Remove(id) || _noFights.Count > 0) return;
            _fightsBack = true;                       // Upkeep turns them back on, and keeps at it until it takes
            _nextFights = DateTime.MinValue;
        }

        public void StopAll() { foreach (var id in _noFights.Keys.ToList()) Stop(id); }

        public void Start(int id, double secs, string args)
        {
            var a = args.Split(',', StringSplitOptions.RemoveEmptyEntries).Select(x => x.Split('=', 2))
                        .Where(x => x.Length == 2).GroupBy(x => x[0].Trim()).ToDictionary(x => x.Key, x => x.Last()[1].Trim());
            int amount = a.TryGetValue("amount", out var t) && int.TryParse(t, out var n) ? n : 0;
            switch (a.GetValueOrDefault("fx"))
            {
                case "gold":
                    if (amount >= 0) { Run(AddGold, amount, 0, 0); return; }   // how much, into the bank?, (the new total)
                    int have = Run(Gold, 0);
                    if (have <= 0) throw new InvalidOperationException("there's no gold to take");
                    Run(TakeGold, Math.Min(have, -amount), 0);
                    return;
                case "healall":
                    if (InBattle()) { DragonQuest12Battle.Change(_g, _fn, int.MaxValue, int.MaxValue, "everyone's HP and MP is already full"); return; }
                    Party();
                    _g.Call((_fn[HealAll], new byte[] { 1 }));                 // 1: ailments too
                    return;
                case "hp":
                    if (InBattle()) { DragonQuest12Battle.Change(_g, _fn, amount, 0, amount >= 0 ? "everyone's HP is already full" : "nobody has HP to spare"); return; }
                    if (amount >= 0) Each(HealHp, amount); else Hurt(-amount);
                    return;
                case "mp":
                    if (InBattle()) { DragonQuest12Battle.Change(_g, _fn, 0, amount, amount >= 0 ? "everyone's MP is already full" : "nobody has MP to drain"); return; }
                    Each(amount >= 0 ? HealMp : DrainMp, Math.Abs(amount));
                    return;
                case "exp": NotInBattle(); Each(AddExp, amount); return;
                case "level": NotInBattle(); LevelUp(); return;
                case "item": NotInBattle(); GiveItem(a.GetValueOrDefault("item") ?? string.Empty, Math.Max(1, amount)); return;
                case "nofights":
                    Fights(false);
                    _noFights[id] = DateTime.UtcNow.AddSeconds(secs > 0 ? secs : 60);
                    return;
                case "fights":
                    if (_noFights.Count == 0) throw new InvalidOperationException("monster fights are already on");
                    Fights(true);
                    StopAll();
                    return;
                default: throw new InvalidOperationException("Dragon Quest doesn't have that effect");
            }
        }

        /// <summary>
        /// A battle works from its own copy of the party. The game's functions change the other copy,
        /// so what can't be done in the battle's own (<see cref="DragonQuest12Battle"/> does HP and
        /// MP) is turned down there, and refunded.
        /// </summary>
        private bool InBattle() => _g.Call((_fn[Fighting], new byte[_fn[Fighting].Size]))[0][0] != 0;

        private void NotInBattle()
        {
            if (InBattle()) throw new InvalidOperationException("not during a battle");
        }

        /// <summary>
        /// One level up for everyone. The game's function takes the level to reach and says whether
        /// they're at it now; below their level it changes nothing. So asking for 1, 2, 3... finds
        /// the level they're on, and one more ask raises it.
        /// </summary>
        private void LevelUp()
        {
            const int top = 99;
            int raised = 0;
            for (int who = 0, n = Party(); who < n; who++)
            {
                int at = 1;
                while (at < top && !Reach(who, at)) at++;
                if (at < top && Reach(who, at + 1)) raised++;
            }
            if (raised == 0) throw new InvalidOperationException("nobody can go up a level");
        }

        private bool Reach(int who, int level) =>
            _g.Call((_fn[LevelTo], Ints(who, level).Append((byte)0).ToArray()))[0][8] != 0;

        /// <summary>
        /// Into the first hero's pack, or the bag once that's full. <paramref name="ids"/> is one of
        /// the game's item ids, or several with | between to pick from. The game crashes on an id it
        /// doesn't have, so they're checked against its own list first. That list is
        /// only what the game being played has (I and II differ), so it's read fresh every time.
        /// </summary>
        private void GiveItem(string ids, int count)
        {
            Party();
            var items = _g.Names(_g.Call((_fn[ItemList], new byte[16]))[0], 0);
            var pick = ids.Split('|', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries).Where(items.ContainsKey).ToArray();
            if (pick.Length == 0) throw new InvalidOperationException("the game being played doesn't have that item");
            var args = items[pick[Random.Shared.Next(pick.Length)]]                 // which, how many, whose, squeeze it in?, (did it fit)
                .Concat(Ints(Math.Min(count, 20), 0)).Concat(new byte[] { 0, 0 }).ToArray();
            if (_g.Call((_fn[AddItem], args))[0][17] == 0) throw new InvalidOperationException("there's no room for it");
        }

        private int Party()
        {
            int n = Run(PartySize, 0);
            if (n is < 1 or > 8) throw new InvalidOperationException("there's no party yet");
            return n;
        }

        /// <summary>The same HP or MP change for everyone in the party, in one go.</summary>
        private void Each(string fn, int amount) =>
            _g.Call(Enumerable.Range(0, Party()).Select(i => (_fn[fn], Ints(i, amount))).ToArray());

        /// <summary>
        /// Take HP outside a battle, leaving everyone at least 1. SafeHurt (who, how much, may it
        /// kill?) does that, but puts somebody fallen on 1 HP while still fallen. Healing skips the
        /// fallen, so 1 up and 1 down again puts them back on 0 and changes nobody else.
        /// </summary>
        private void Hurt(int amount)
        {
            for (int who = 0, n = Party(); who < n; who++)
                _g.Call((_fn[SafeHurt], Ints(who, -amount, 0)), (_fn[HealHp], Ints(who, 1)), (_fn[HurtHp], Ints(who, 1)));
        }

        /// <summary>Call a function whose parameters are all 4 bytes apart; gives back the last, its return value.</summary>
        private int Run(string fn, params int[] args) => BitConverter.ToInt32(_g.Call((_fn[fn], Ints(args)))[0], (args.Length - 1) * 4);

        private static byte[] Ints(params int[] v) => v.SelectMany(BitConverter.GetBytes).ToArray();

        public void Dispose()
        {
            try { if (_noFights.Count > 0 && !HasExited) Fights(true); } catch { }
            _g.Dispose();
        }
    }
}
