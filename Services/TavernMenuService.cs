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
    ///   game — Tavern Control's effects for the game BizHawk has open: its ready-made pack and
    ///          the streamer's own games (added by name, or pokes made on the Game Effects
    ///          page) that are switched on, plus any redeem aimed at one of this game's pokes;
    ///   any  — ★ Any game's universal effects (with this game's own changes to them), and
    ///          redeems that fire a universal effect.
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

        /// <summary>Chat may buy the any-game effects with commands right now (and this game hasn't switched them off).</summary>
        public static bool AnyGameLive()
        {
            var set = GameEffectService.Settings;
            return set.Enabled && set.IsPackLive(AnyGameId) && LoadedOverride(set) is not { Off: true } &&
                   !GameEffectService.IsPcGame;   // they all work on the emulator, and a PC game has none
        }

        /// <summary>One thing chat can buy with a Tavern Control command, before the price and command checks.</summary>
        public sealed record Sellable(GameMemoryEffect Poke, PackEffectChoice Choice, string Game);

        /// <summary>A name for one of the streamer's own games.</summary>
        public static string ProfileName(GameRomProfile p) =>
            p.GameName.Length > 0 ? p.GameName : p.RomHash.Length > 0 ? p.RomHash : "this game";

        /// <summary>
        /// Where per-game settings for the open game can live, most particular first: the
        /// streamer's profile for this exact ROM, games they added by name that fit, the ready-made pack.
        /// </summary>
        public static List<string> LoadedGameKeys()
        {
            var keys = GameEffectService.LoadedProfiles().Select(p => p.RomHash).ToList();
            var pack = GameEffectService.LoadedPack();
            if (pack != null) keys.Add(pack.Id);
            return keys;
        }

        /// <summary>This game's changes to the Any game effects, if it has any.</summary>
        public static GameAnyOverride? LoadedOverride(GameEffectSettings set) =>
            set.AnyGameOverrides.Count == 0 ? null
            : LoadedGameKeys().Select(set.OverrideFor).FirstOrDefault(o => o != null);

        /// <summary>An Any game effect's choice in one game: that game's change if it made one, else ★ Any game's.</summary>
        public static PackEffectChoice AnyChoiceFor(GameEffectSettings set, GameMemoryEffect p, GameAnyOverride? ov)
        {
            var global = set.ChoiceFor(p);
            var hit = ov?.Choices.FirstOrDefault(c => string.Equals(c.Id, p.Id, StringComparison.OrdinalIgnoreCase));
            if (hit == null) return global;
            // A price this game left alone follows ★ Any game, like the command and the alert.
            bool follow = hit.Price < 0;
            return new PackEffectChoice
            {
                Id = p.Id, Enabled = hit.Enabled,
                Price = follow ? global.Price : hit.Price,
                Gems = follow ? global.Gems : hit.Gems,
                Command = string.IsNullOrWhiteSpace(hit.Command) ? global.Command : hit.Command,
                MorePhrases = string.IsNullOrWhiteSpace(hit.Command) ? global.MorePhrases : hit.MorePhrases,
                OneCommand = string.IsNullOrWhiteSpace(hit.Command) ? global.OneCommand : hit.OneCommand,
                SoundPath = Inherit(hit.SoundPath, global.SoundPath),
                VideoPath = Inherit(hit.VideoPath, global.VideoPath),
                // The rest of the files come from wherever the first one does.
                MoreSounds = string.IsNullOrWhiteSpace(hit.SoundPath) ? global.MoreSounds : hit.MoreSounds,
                MoreVideos = string.IsNullOrWhiteSpace(hit.VideoPath) ? global.MoreVideos : hit.MoreVideos,
                MediaInOrder = string.IsNullOrWhiteSpace(hit.SoundPath) && string.IsNullOrWhiteSpace(hit.VideoPath)
                    ? global.MediaInOrder : hit.MediaInOrder,
                Volume = hit.Volume,
            };

            // Empty follows ★ Any game; "-" is "none here" even though ★ Any game has one.
            static string Inherit(string mine, string theirs) =>
                string.IsNullOrWhiteSpace(mine) ? theirs : mine == PackEffectChoice.NoMedia ? string.Empty : mine;
        }

        /// <summary>
        /// The open game's own effects for sale with commands: the ready-made pack if switched on,
        /// then each of the streamer's own games for it that's switched on.
        /// </summary>
        public static List<Sellable> GameSellables(GameEffectSettings set)
        {
            var list = new List<Sellable>();
            if (!set.Enabled || !GameEffectService.HasGame) return list;
            var pack = GameEffectService.LoadedPack();
            if (pack != null && set.IsPackLive(pack.Id))
                list.AddRange(pack.Pokes.Select(p => new Sellable(set.Effective(p), set.ChoiceFor(p), pack.Name)));
            foreach (var prof in GameEffectService.LoadedProfiles())
                if (set.IsPackLive(prof.RomHash))
                    list.AddRange(prof.Effects.Select(p => new Sellable(set.Effective(p), set.ChoiceFor(p), ProfileName(prof))));
            return list;
        }

        /// <summary>The Any game effects for sale in the open game, with its own changes, leaving out what can't fire.</summary>
        public static List<Sellable> AnySellables(GameEffectSettings set)
        {
            if (!set.Enabled || !set.IsPackLive(AnyGameId) || GameEffectService.IsPcGame) return new();
            var ov = LoadedOverride(set);
            if (ov is { Off: true }) return new();
            return AnyGame.Pokes.Where(p => AnyEffectAllowed(set, p.Id))
                          .Select(p => new Sellable(AnyGamePoke(set, p), AnyChoiceFor(set, p, ov), AnyGame.Name))
                          .ToList();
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

        /// <summary>
        /// Every phrase that buys this effect with these settings, the standard copy included. Only
        /// looks: unlike ChoiceFor it never fills anything in, so searching changes no settings.
        /// </summary>
        public static List<string> PhrasesOf(GameEffectSettings set, GameMemoryEffect p) =>
            PhrasesOf(set.PackChoices.FirstOrDefault(c => string.Equals(c.Id, p.Id, StringComparison.OrdinalIgnoreCase)), p);

        public static List<string> PhrasesOf(PackEffectChoice? c, GameMemoryEffect p)
        {
            var standard = PackEffectChoice.CommandFrom(p.Label);
            if (c == null) return RedeemMedia.All(standard, null);
            var phrases = RedeemMedia.All(string.IsNullOrWhiteSpace(c.Command) ? standard : c.Command, c.MorePhrases);
            var copy = c.StandardCopy(p.Label);
            if (copy.Length > 0 && !phrases.Contains(copy, StringComparer.OrdinalIgnoreCase)) phrases.Add(copy);
            return phrases;
        }

        /// <summary>A pack label as chat should see it: "Blind them (test me)" → "Blind them".</summary>
        public static string ChatLabel(string label) =>
            Regex.Replace(label ?? string.Empty, @"\s*\(test me\)", "", RegexOptions.IgnoreCase).Trim();

        /// <summary>One thing on the menu, in the form the overlay reads.</summary>
        public sealed class Item
        {
            public string cmd = string.Empty;     // "!fullheal"
            public string cmd2 = string.Empty;    // a second command that does the same ("" = none)
            public string label = string.Empty;   // "Full heal"
            public string note = string.Empty;    // one line on what it does ("" = none)
            public int price;                     // 0 = free
            public string cur = "free";           // points | gems | free
            public double secs;                   // how long it lasts (0 = instant)
            public long fired;                    // unix ms it was last bought (0 = not yet)
            public string amt = string.Empty;     // chat picks how much: "per 20, up to 200" ("" = it doesn't)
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
            var mine = GameSellables(set);
            var menu = new Menu
            {
                open = set.Enabled,
                pointsName = string.IsNullOrWhiteSpace(f.PointsName) ? "Points" : f.PointsName.Trim(),
                premiumName = string.IsNullOrWhiteSpace(f.PremiumName) ? "Gems" : f.PremiumName.Trim(),
            };
            bool hasGame = GameEffectService.HasGame;
            menu.game = pack?.Name ?? mine.FirstOrDefault()?.Game ?? (hasGame ? GameEffectService.GameName : string.Empty);
            menu.status = !set.Enabled ? "Game effects are switched off"
                        : Native.NativeGameHost.Waiting ? Native.NativeGameHost.Status   // Warcraft II in its menus
                        : !GameEffectService.IsConnected ? "Waiting for BizHawk"
                        : !hasGame ? "No game loaded"
                        : string.Empty;
            menu.ready = menu.status.Length == 0;

            // Redeems first: their commands win over a pack effect on the same word.
            var redeemCmds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var redeemWords = new HashSet<string>(StringComparer.OrdinalIgnoreCase);   // mid-sentence ones, without the "!"
            var redeemPokes = new List<Item>();
            foreach (var r in f.Redeems)
            {
                var cmd = (r.Command ?? string.Empty).Trim();
                if (!Usable(cmd)) continue;
                redeemCmds.UnionWith(r.Phrases);
                if (r.MatchAnywhere) redeemWords.UnionWith(r.Phrases.Select(p => p.TrimStart('!')));
                var cmd2 = r.Phrases.Skip(1).FirstOrDefault(Usable) ?? string.Empty;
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
                    menu.anyItems.Add(Make(cmd, cmd2, def.Label, def.Blurb, price, cur, secs, def.Id));
                    continue;
                }

                // A poke: it belongs to one game, so it's only on the menu while that game is open.
                var poke = GameEffectService.FindPoke(r.GameEffect);
                if (poke == null || !poke.Enabled) continue;
                redeemPokes.Add(Make(cmd, cmd2, ChatLabel(poke.Label), poke.Note, price, cur,
                    r.GameEffectSeconds > 0 ? r.GameEffectSeconds : poke.DurationSeconds, poke.Id));
            }

            // Chat tries a redeem first, then the game's own effects (pack, then the streamer's
            // own), then Any game — so a command already taken isn't listed twice.
            var taken = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            // The first two of its commands that reach it: not a redeem's, and not an earlier effect's.
            // A copy of a standard command gives way to anything set up on the same word.
            var any = AnySellables(set);
            var chosen = mine.Concat(any).Where(s => s.Choice.Enabled).SelectMany(s => s.Choice.Phrases)
                           .ToHashSet(StringComparer.OrdinalIgnoreCase);
            (string First, string Second)? Free(Sellable s)
            {
                var free = s.Choice.Phrases.Where(p => Usable(p) && !redeemCmds.Contains(p) && taken.Add(p)).ToList();
                var copy = s.Choice.StandardCopy(s.Poke.Label);
                if (copy.Length > 0 && !redeemCmds.Contains(copy) && !redeemWords.Contains(copy.TrimStart('!')) &&
                    !chosen.Contains(copy) && taken.Add(copy)) free.Add(copy);
                return free.Count == 0 ? null : (free[0], free.Count > 1 ? free[1] : string.Empty);
            }

            foreach (var s in mine)
            {
                var c = s.Choice;
                if (!c.Enabled) continue;
                if (c.Gems && !f.PremiumEnabled) continue;        // chat couldn't pay for it
                if (Free(s) is not { } cmd) continue;
                var (price, cur) = ChoicePrice(c, f);
                var amount = c.Amounts ? EffectAmount.Of(s.Poke) : null;
                var poke = amount == null ? s.Poke : EffectAmount.With(s.Poke, EffectAmount.StepOf(c, amount));
                var item = Make(cmd.First, cmd.Second, ChatLabel(poke.Label), poke.Note, price, cur, poke.DurationSeconds, poke.Id);
                if (amount != null) item.amt = EffectAmount.Offer(c, amount);
                menu.gameItems.Add(item);
            }
            menu.gameItems.AddRange(redeemPokes);

            var anyChoices = new List<Item>();
            foreach (var s in any)
            {
                var c = s.Choice;
                if (!c.Enabled) continue;
                if (c.Gems && !f.PremiumEnabled) continue;
                if (Free(s) is not { } cmd) continue;
                var (price, cur) = ChoicePrice(c, f);
                anyChoices.Add(Make(cmd.First, cmd.Second, s.Poke.Label, s.Poke.Note, price, cur, s.Poke.Seconds, s.Poke.Id));
            }
            menu.anyItems.InsertRange(0, anyChoices);

            if (menu.ready && menu.gameItems.Count == 0 && menu.anyItems.Count == 0)
                menu.hint = EmptyHint(set, mine.FirstOrDefault()?.Game, menu.game);
            AddChaos(menu, f);
            return menu;
        }

        // !chaos goes first, in this game's own list if it has one. It's built in, so nothing else answers to it.
        private static void AddChaos(Menu menu, ChatFeatureSettings f)
        {
            if (!menu.ready || !ChaosRedeem.ForSale(f)) return;
            bool Same(string c) => string.Equals(c, ChaosRedeem.Command, StringComparison.OrdinalIgnoreCase);
            foreach (var list in new[] { menu.gameItems, menu.anyItems })
            {
                list.RemoveAll(i => Same(i.cmd) && i.cmd2.Length == 0);
                foreach (var i in list) { if (Same(i.cmd2)) i.cmd2 = string.Empty; if (Same(i.cmd)) (i.cmd, i.cmd2) = (i.cmd2, string.Empty); }
            }
            (menu.gameItems.Count > 0 || menu.anyItems.Count == 0 ? menu.gameItems : menu.anyItems).Insert(0, new Item
            {
                cmd = ChaosRedeem.Command, label = "Chaos", note = "Something at random. Anything in this game could happen.",
                price = ChaosRedeem.Price, cur = "gems", cd = GameEffectService.CooldownWindow,
                fired = ChaosRedeem.LastUtc is { } at ? new DateTimeOffset(at, TimeSpan.Zero).ToUnixTimeMilliseconds() : 0,
            });
        }

        // Ready but nothing listed: say what to switch on, so an empty menu isn't a mystery.
        private static string EmptyHint(GameEffectSettings set, string? live, string game)
        {
            const string redeem = "point a redeem at a game effect (Settings → Points & Redeems)";
            const string any = "switch ★ Any game back on in Tavern Control (Settings → Tavern Control)";
            if (live != null)
                return $"none of the {live} effects in Tavern Control can be bought (all off, or gems-only with gems off) — tick some there, {any}, or {redeem}";
            if (set.IsPackLive(AnyGameId) && LoadedOverride(set) is { Off: true })
                return $"Any game effects are switched off for {game} in Tavern Control — switch them back on there, or {redeem}";
            if (set.IsPackLive(AnyGameId))
                return $"every Any game effect in Tavern Control is off (or switched off on the Game Effects page) — tick some there, or {redeem}";
            var loaded = GameEffectService.LoadedPack();
            if (loaded != null)
                return $"{loaded.Name} isn't switched on in Tavern Control — turn it on there (Settings → Tavern Control), {any.Replace(" (Settings → Tavern Control)", "")}, or {redeem}";
            return $"{any}, or {redeem}";
        }

        /// <summary>A trigger chat can type: any word, "1" and "a" included — just not empty or a bare "!".</summary>
        public static bool Usable(string? cmd) => !string.IsNullOrWhiteSpace(cmd) && cmd.Trim() != "!";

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

        private static Item Make(string cmd, string cmd2, string label, string? note, int price, string cur,
                                 double secs, string effectId)
        {
            var fired = GameEffectService.LastFiredUtc(effectId);
            return new Item
            {
                cmd = cmd,
                cmd2 = cmd2,
                label = string.IsNullOrWhiteSpace(label) ? cmd : label.Trim(),
                note = (note ?? string.Empty).Trim(),
                price = price,
                cur = cur,
                secs = Math.Max(0, secs),
                fired = fired.HasValue ? new DateTimeOffset(fired.Value, TimeSpan.Zero).ToUnixTimeMilliseconds() : 0,
                cd = GameEffectService.CooldownWindow,
            };
        }
    }
}
