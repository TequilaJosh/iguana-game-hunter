using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using GameTracker.Models;

namespace GameTracker.Services
{
    /// <summary>
    /// What chat can buy from the game right now, for the Tavern Control menu overlay
    /// (/menu). Two lists:
    ///
    ///   game — Tavern Control's ready-made effects for the game BizHawk has open (when the
    ///          streamer has switched that game on), plus any redeem aimed at one of this
    ///          game's own pokes;
    ///   any  — redeems that fire one of the universal effects, which work in every game.
    ///
    /// The rules are the ones chat meets when it types the command (ChatWindow): a redeem on
    /// the same command wins over a pack effect, a gem price needs premium coins switched on,
    /// a points price with points off is free.
    /// </summary>
    public static class TavernMenuService
    {
        /// <summary>The pack for the loaded game, if chat may buy from it right now.</summary>
        public static GamePack? LivePack()
        {
            var set = GameEffectService.Settings;
            if (!set.Enabled) return null;
            var pack = GameEffectService.LoadedPack();
            return pack != null && set.IsPackLive(pack.Id) ? pack : null;
        }

        /// <summary>Tavern Control's id for the any-game set. On unless switched off (GameEffectSettings.AnyGameOff).</summary>
        public const string AnyGameId = GameEffectSettings.AnyGameId;

        private static GamePack? _anyGame;

        /// <summary>
        /// The universal effects as a pack, so Tavern Control can sell them the same way: on/off,
        /// a command and a price each. The rough ones start off. The choices are keyed by the
        /// catalog id, which only Tavern Control reads — a redeem on the effect works as before.
        /// </summary>
        public static GamePack AnyGame => _anyGame ??= new GamePack
        {
            Id = AnyGameId,
            Name = "Any game",
            System = "every system",
            Note = "The universal effects: they work in whatever game BizHawk is running. An effect switched off on the " +
                   "Game Effects page can't be bought here either, and the rough ones need \"Allow the rough ones\" there. " +
                   "How long each lasts and its options are set on that page too.",
            // Poke memory only means something with an address from a redeem, so it isn't sold here;
            // the picture needs its path set on the Game Effects page first, so it starts off.
            Pokes = GameEffectCatalog.All.Where(d => d.Id != "write_mem").Select(d => new GameMemoryEffect
            {
                Id = d.Id, Label = d.Label, Note = d.Blurb, Seconds = d.Seconds,
                Enabled = !d.Destructive && d.Id != "big_image",
            }).ToList(),
        };

        /// <summary>Chat may buy the any-game effects with commands right now.</summary>
        public static bool AnyGameLive()
        {
            var set = GameEffectService.Settings;
            return set.Enabled && set.IsPackLive(AnyGameId);
        }

        /// <summary>The Game Effects page lets this universal effect fire (switched on; rough ones allowed).</summary>
        public static bool AnyEffectAllowed(GameEffectSettings set, string id)
        {
            var def = GameEffectCatalog.Find(id);
            if (def == null) return false;
            var opt = set.Options.FirstOrDefault(o => string.Equals(o.Id, def.Id, StringComparison.OrdinalIgnoreCase));
            if (opt is { Enabled: false }) return false;
            return !def.Destructive || set.AllowDestructive;
        }

        /// <summary>An any-game effect as it will run: its label, blurb and the length set on the Game Effects page.</summary>
        public static GameMemoryEffect AnyGamePoke(GameEffectSettings set, GameMemoryEffect p)
        {
            var opt = set.Options.FirstOrDefault(o => string.Equals(o.Id, p.Id, StringComparison.OrdinalIgnoreCase));
            return new GameMemoryEffect
            {
                Id = p.Id, Label = p.Label, Note = p.Note, Enabled = p.Enabled,
                Seconds = opt is { Seconds: > 0 } ? opt.Seconds : p.Seconds,
            };
        }

        /// <summary>A pack label as chat should see it: "Blind them (test me)" → "Blind them".</summary>
        public static string ChatLabel(string label) =>
            Regex.Replace(label ?? string.Empty, @"\s*\(test me\)", "", RegexOptions.IgnoreCase).Trim();

        /// <summary>One thing on the menu, in the form the overlay reads.</summary>
        public sealed class Item
        {
            public string cmd = string.Empty;     // "!fullheal"
            public string label = string.Empty;   // "Full heal"
            public string note = string.Empty;    // one line on what it does ("" = none)
            public int price;                     // 0 = free
            public string cur = "free";           // points | gems | free
            public double secs;                   // how long it lasts (0 = instant)
            public long fired;                    // unix ms it was last bought (0 = not yet)
            public int cd;                        // cooldown after a buy, in seconds
        }

        public sealed class Menu
        {
            public bool open;                     // master switch on
            public bool ready;                    // open, BizHawk connected and a game loaded
            public string status = string.Empty;  // why it isn't ready, in plain words
            public string hint = string.Empty;    // ready but nothing for sale: what to switch on
            public string game = string.Empty;    // the loaded game's name
            public string pointsName = "Points";
            public string premiumName = "Gems";
            public List<Item> gameItems = new();
            public List<Item> anyItems = new();
        }

        /// <summary>The menu as it stands, read from the saved settings.</summary>
        public static Menu Build() => Build(SettingsService.LoadChatFeatures());

        public static Menu Build(ChatFeatureSettings f)
        {
            var set = GameEffectService.Settings;
            var pack = LivePack();
            var menu = new Menu
            {
                open = set.Enabled,
                pointsName = string.IsNullOrWhiteSpace(f.PointsName) ? "Points" : f.PointsName.Trim(),
                premiumName = string.IsNullOrWhiteSpace(f.PremiumName) ? "Gems" : f.PremiumName.Trim(),
            };
            bool hasGame = GameEffectService.HasGame;
            menu.game = pack?.Name ?? (hasGame ? GameEffectService.GameName : string.Empty);
            menu.status = !set.Enabled ? "Game effects are switched off"
                        : !GameEffectService.IsConnected ? "Waiting for BizHawk"
                        : !hasGame ? "No game loaded"
                        : string.Empty;
            menu.ready = menu.status.Length == 0;

            // Redeems first: their commands win over a pack effect on the same word.
            var redeemCmds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var redeemPokes = new List<Item>();
            foreach (var r in f.Redeems)
            {
                var cmd = (r.Command ?? string.Empty).Trim();
                if (cmd.Length < 2) continue;
                redeemCmds.Add(cmd);
                if (string.IsNullOrWhiteSpace(r.GameEffect)) continue;

                var (price, cur) = RedeemPrice(r, f);
                var def = GameEffectCatalog.Find(r.GameEffect);
                if (def != null)
                {
                    var opt = set.Options.FirstOrDefault(o =>
                        string.Equals(o.Id, def.Id, StringComparison.OrdinalIgnoreCase));
                    if (opt is { Enabled: false }) continue;                    // Fire would refuse it
                    if (def.Destructive && !set.AllowDestructive) continue;
                    var secs = r.GameEffectSeconds > 0 ? r.GameEffectSeconds
                             : opt is { Seconds: > 0 } ? opt.Seconds : def.Seconds;
                    menu.anyItems.Add(Make(cmd, def.Label, def.Blurb, price, cur, secs, def.Id));
                    continue;
                }

                // A poke: it belongs to one game, so it's only on the menu while that game is open.
                var poke = GameEffectService.FindPoke(r.GameEffect);
                if (poke == null || !poke.Enabled) continue;
                redeemPokes.Add(Make(cmd, ChatLabel(poke.Label), poke.Note, price, cur,
                    r.GameEffectSeconds > 0 ? r.GameEffectSeconds : poke.Seconds, poke.Id));
            }

            if (pack != null)
            {
                foreach (var poke in pack.Pokes)
                {
                    var c = set.ChoiceFor(poke);
                    if (!c.Enabled || c.Command.Length <= 1) continue;
                    if (c.Gems && !f.PremiumEnabled) continue;        // chat couldn't pay for it
                    if (redeemCmds.Contains(c.Command)) continue;     // the redeem answers instead
                    var (price, cur) = ChoicePrice(c, f);
                    menu.gameItems.Add(Make(c.Command, ChatLabel(poke.Label), poke.Note, price, cur,
                        poke.Seconds, poke.Id));
                }
            }
            menu.gameItems.AddRange(redeemPokes);

            // Any game, from Tavern Control. Chat tries a redeem first, then the game's pack,
            // then these — so a command already taken above isn't listed twice.
            if (set.Enabled && set.IsPackLive(AnyGameId))
            {
                var taken = new HashSet<string>(menu.gameItems.Select(i => i.cmd), StringComparer.OrdinalIgnoreCase);
                var anyChoices = new List<Item>();
                foreach (var p in AnyGame.Pokes)
                {
                    var c = set.ChoiceFor(p);
                    if (!c.Enabled || c.Command.Length <= 1) continue;
                    if (!AnyEffectAllowed(set, p.Id)) continue;
                    if (c.Gems && !f.PremiumEnabled) continue;
                    if (redeemCmds.Contains(c.Command) || !taken.Add(c.Command)) continue;
                    var (price, cur) = ChoicePrice(c, f);
                    var live = AnyGamePoke(set, p);
                    anyChoices.Add(Make(c.Command, live.Label, live.Note, price, cur, live.Seconds, p.Id));
                }
                menu.anyItems.InsertRange(0, anyChoices);
            }
            if (menu.ready && menu.gameItems.Count == 0 && menu.anyItems.Count == 0)
                menu.hint = EmptyHint(set, pack);
            return menu;
        }

        // Ready but nothing listed: say what to switch on, so an empty menu isn't a mystery.
        private static string EmptyHint(GameEffectSettings set, GamePack? live)
        {
            const string redeem = "point a redeem at a game effect (Settings → Points & Redeems)";
            const string any = "switch ★ Any game back on in Tavern Control (Settings → Tavern Control)";
            if (live != null)
                return $"none of the {live.Name} effects in Tavern Control can be bought (all off, or gems-only with gems off) — tick some there, {any}, or {redeem}";
            if (set.IsPackLive(AnyGameId))
                return $"every Any game effect in Tavern Control is off (or switched off on the Game Effects page) — tick some there, or {redeem}";
            var loaded = GameEffectService.LoadedPack();
            if (loaded != null)
                return $"{loaded.Name} isn't switched on in Tavern Control — turn it on there (Settings → Tavern Control), {any.Replace(" (Settings → Tavern Control)", "")}, or {redeem}";
            return $"{any}, or {redeem}";
        }

        // Same as ChatWindow.BuyPackEffect: gems, or points (free while points are off).
        private static (int, string) ChoicePrice(PackEffectChoice c, ChatFeatureSettings f) =>
            c.Price <= 0 ? (0, "free")
            : c.Gems ? (c.Price, "gems")
            : f.PointsEnabled ? (c.Price, "points") : (0, "free");

        // Same order as ChatWindow.QueueRedeem: a premium price replaces the points price.
        private static (int, string) RedeemPrice(EffectRedeem r, ChatFeatureSettings f)
        {
            if (f.PremiumEnabled && r.PremiumCost > 0) return (r.PremiumCost, "gems");
            if (f.PointsEnabled && r.Cost > 0) return (r.Cost, "points");
            return (0, "free");
        }

        private static Item Make(string cmd, string label, string? note, int price, string cur,
                                 double secs, string effectId)
        {
            var fired = GameEffectService.LastFiredUtc(effectId);
            return new Item
            {
                cmd = cmd,
                label = string.IsNullOrWhiteSpace(label) ? cmd : label.Trim(),
                note = (note ?? string.Empty).Trim(),
                price = price,
                cur = cur,
                secs = Math.Max(0, secs),
                fired = fired.HasValue ? new DateTimeOffset(fired.Value, TimeSpan.Zero).ToUnixTimeMilliseconds() : 0,
                cd = Math.Max(0, GameEffectService.CooldownWindow(effectId)),
            };
        }
    }
}
