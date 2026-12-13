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
                    var (price, cur) = c.Price <= 0 ? (0, "free")
                                     : c.Gems ? (c.Price, "gems")
                                     : f.PointsEnabled ? (c.Price, "points") : (0, "free");
                    menu.gameItems.Add(Make(c.Command, ChatLabel(poke.Label), poke.Note, price, cur,
                        poke.Seconds, poke.Id));
                }
            }
            menu.gameItems.AddRange(redeemPokes);
            return menu;
        }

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
