using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;
using GameTracker.Models;

namespace GameTracker.Services
{
    /// <summary>
    /// Letting chat pick how much: "!heal 60" for an effect that heals 20, at the price of three.
    /// Off until the streamer switches it on for an effect in Tavern Control, and only offered for
    /// effects that move a number by some amount (HP, gold, lives, ammo), up or down.
    ///
    /// Amounts are counted the way the effect's name does: "Give 100 gold" goes by gold, "Give a
    /// life" by lives, whatever number the game keeps for it.
    /// </summary>
    public static class EffectAmount
    {
        /// <summary>What an effect's amount can be.</summary>
        /// <param name="Base">What it does as it comes: 20 for "Heal 20 HP", 1 for "Give a life".</param>
        /// <param name="Unit">The smallest step the game can take: 100 for "Add 100 seconds" when it counts hundreds.</param>
        /// <param name="Most">The most the game can take at once.</param>
        /// <param name="Raw">The number the effect writes for <paramref name="Base"/>.</param>
        public sealed record Info(int Base, int Unit, int Most, long Raw);

        /// <summary>The key a picked amount travels under, from the chat window to the effect.</summary>
        private const string Key = "units";
        private const int Limit = 999_999;

        private static readonly Dictionary<string, int> Words = new(StringComparer.OrdinalIgnoreCase)
        {
            ["two"] = 2, ["three"] = 3, ["four"] = 4, ["five"] = 5, ["six"] = 6, ["seven"] = 7, ["eight"] = 8,
            ["nine"] = 9, ["ten"] = 10, ["twenty"] = 20, ["thirty"] = 30, ["fifty"] = 50, ["hundred"] = 100, ["thousand"] = 1000,
        };
        // The number in a name: "Give 1,000 gold", "+2 Magic", "A hundred bananas", "Take four health".
        private static readonly Regex InName = new(
            @"(?<![\w.,])(?<n>\d+(?:,\d{3})*)(?![\w.])|\b(?:an?\s+)?(?<w>two|three|four|five|six|seven|eight|nine|ten|twenty|thirty|fifty|hundred|thousand)\b",
            RegexOptions.IgnoreCase | RegexOptions.Compiled);
        private static readonly Regex NativeAmount = new(@"(?<=(?:^|,)amount=)-?\d+(?=,|$)", RegexOptions.Compiled);
        private static readonly Regex NativeKind = new(@"(?:^|,)fx=(?:res|gold|money|hp|mp|exp)(?:,|$)", RegexOptions.Compiled);
        private static readonly Regex Moves = new(@"^[+-](\d+)$", RegexOptions.Compiled);

        private static (int Number, Match Where)? NumberIn(string? text)
        {
            var m = InName.Match(text ?? string.Empty);
            if (!m.Success) return null;
            if (m.Groups["w"].Success) return (Words[m.Groups["w"].Value], m);
            return int.TryParse(m.Groups["n"].Value.Replace(",", ""), out var n) && n > 0 ? (n, m) : null;
        }

        /// <summary>How this effect's amount works, or null when it hasn't got one to pick.</summary>
        public static Info? Of(GameMemoryEffect p)
        {
            if (p.CountMax > 1 || p.HasDuration || !string.IsNullOrWhiteSpace(p.Values)) return null;

            if (p.Native.Length > 0)
            {
                // A PC game's own effect. 9999 HP is "all of it", not an amount.
                var a = NativeAmount.Match(p.Native);
                if (!a.Success || !NativeKind.IsMatch(p.Native) || !long.TryParse(a.Value, out var v)) return null;
                v = Math.Abs(v);
                if (v == 0 || (v >= 9999 && Regex.IsMatch(p.Native, @"fx=(hp|mp)(,|$)"))) return null;
                return new((int)Math.Min(v, Limit), 1, Limit, v);
            }

            if (p.Op is not ("add" or "sub") || p.Value <= 0) return null;
            // Its other writes: ones that move something must move by the same number, to grow along
            // with it. A plain value or a copy of another number is right whatever the amount.
            foreach (var x in Extras(p.Extra))
                if (Moves.Match(x.Value) is { Success: true } mv && mv.Groups[1].Value != p.Value.ToString(CultureInfo.InvariantCulture)) return null;

            long span = (1L << (8 * Math.Clamp(p.Size, 1, 4))) - 1;
            long top = p.Op == "add" && p.Max > 0 ? Math.Min(span, p.Max) : span;
            if (p.Value > top) return null;

            int named = NumberIn(p.Label)?.Number
                        // "Hurt them", with "20 HP, never below 1" as its note.
                        ?? (Regex.Match(p.Note ?? string.Empty, @"^\d+") is { Success: true } note && note.Value == p.Value.ToString(CultureInfo.InvariantCulture)
                            ? (int)Math.Min(p.Value, Limit) : 0);
            int unit = 1;
            if (named > 0 && p.Value != named)
            {
                // Kept as decimal digits (ten is stored as 0x10): other amounts would leave digits that aren't.
                if (long.TryParse(named.ToString(CultureInfo.InvariantCulture), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var digits) &&
                    digits == p.Value) return null;
                if (named % p.Value == 0) unit = (int)(named / p.Value);
                else if (p.Value % named != 0) named = 0;     // the name's number is about something else
            }
            if (named == 0) named = 1;                        // "Give a life", "Small heal": so many times over
            int most = (int)Math.Clamp(top * named / p.Value, named, Limit);
            return most <= unit ? null : new(named, unit, most, p.Value);   // room for one only (Mega Man 7's S-tank)
        }

        private static IEnumerable<(string Address, string Value)> Extras(string? extra) =>
            (extra ?? string.Empty).Split(';', StringSplitOptions.RemoveEmptyEntries)
                .Select(x => x.Trim().Split(':', 2)).Where(x => x.Length == 2).Select(x => (x[0], x[1].Trim()));

        /// <summary>The nearest amount the game can do, no more than asked for but always something.</summary>
        public static int Fit(Info i, long amount)
        {
            amount = Math.Clamp(amount, 1, i.Most);
            return (int)Math.Max(i.Unit, amount - amount % i.Unit);
        }

        /// <summary>What one lot is: what the price is for, and what a chatter who gives no number gets.</summary>
        public static int StepOf(PackEffectChoice c, Info i) => Fit(i, c.AmountStep > 0 ? c.AmountStep : i.Base);

        /// <summary>The most a chatter may ask for: ten lots unless the streamer set it.</summary>
        public static int MaxOf(PackEffectChoice c, Info i)
        {
            int step = StepOf(c, i);
            return Math.Max(step, Fit(i, c.AmountMax > 0 ? c.AmountMax : 10L * step));
        }

        /// <summary>The number typed after the command: "60", "60hp", "x3", "1,000". 0 = none.</summary>
        public static long Asked(string? rest)
        {
            var m = Regex.Match(rest ?? string.Empty, @"^\s*[x#+]?(\d[\d,]*)", RegexOptions.IgnoreCase);
            if (!m.Success) return 0;
            return long.TryParse(m.Groups[1].Value.Replace(",", ""), out var n) ? n : long.MaxValue;   // too long to be a number: as much as allowed
        }

        /// <summary>The price for this much, in proportion to the price of one lot, never rounded down.</summary>
        public static int PriceOf(int price, int amount, int step) =>
            (int)Math.Min(int.MaxValue, ((long)Math.Max(0, price) * amount + step - 1) / step);

        /// <summary>A copy of the effect that does this much, named to match: "Heal 60 HP", "Give a life ×3".</summary>
        public static GameMemoryEffect With(GameMemoryEffect p, int amount)
        {
            if (Of(p) is not { } i) return p;
            amount = Fit(i, amount);
            if (amount == i.Base) return p;
            var copy = Newtonsoft.Json.JsonConvert.DeserializeObject<GameMemoryEffect>(Newtonsoft.Json.JsonConvert.SerializeObject(p))!;
            long raw = Math.Max(1, i.Raw * amount / i.Base);
            if (p.Native.Length > 0)
                copy.Native = NativeAmount.Replace(p.Native, m => (m.Value.StartsWith('-') ? "-" : "") + raw.ToString(CultureInfo.InvariantCulture));
            else
            {
                copy.Value = raw;
                if (!string.IsNullOrWhiteSpace(p.Extra))
                    copy.Extra = string.Join(";", Extras(p.Extra).Select(x =>
                        x.Address + ":" + (Moves.IsMatch(x.Value) ? x.Value[0] + raw.ToString(CultureInfo.InvariantCulture) : x.Value)));
            }
            copy.Label = Named(p.Label, i, amount);
            return copy;
        }

        private static string Named(string label, Info i, int amount)
        {
            var text = amount.ToString("#,0", CultureInfo.InvariantCulture);
            if (NumberIn(label) is { } n && n.Number == i.Base)
                return label[..n.Where.Index] + text + label[(n.Where.Index + n.Where.Length)..];
            var add = i.Base == 1 ? "×" + text : "(" + text + ")";
            int test = label.IndexOf(" (test me)", StringComparison.OrdinalIgnoreCase);
            return test < 0 ? label + " " + add : label[..test] + " " + add + label[test..];
        }

        /// <summary>The argument that carries a picked amount to the effect.</summary>
        public static string Arg(int amount) => Key + "=" + amount.ToString(CultureInfo.InvariantCulture);

        /// <summary>Take a picked amount out of an effect's arguments. 0 = none there.</summary>
        public static int Take(ref string? args)
        {
            if (string.IsNullOrEmpty(args) || !args.Contains(Key + "=", StringComparison.Ordinal)) return 0;
            var parts = args.Split(',').ToList();
            var mine = parts.FirstOrDefault(x => x.Trim().StartsWith(Key + "=", StringComparison.Ordinal));
            if (mine == null) return 0;
            parts.Remove(mine);
            args = parts.Count == 0 ? null : string.Join(",", parts);
            return int.TryParse(mine.Trim()[(Key.Length + 1)..], out var n) && n > 0 ? n : 0;
        }

        /// <summary>For the menu and !effects: "per 20, up to 200", or "each, up to 10".</summary>
        public static string Offer(PackEffectChoice c, Info i)
        {
            int step = StepOf(c, i), most = MaxOf(c, i);
            string N(int n) => n.ToString("#,0", CultureInfo.InvariantCulture);
            return (step == 1 ? "each" : "per " + N(step)) + (most > step ? ", up to " + N(most) : "");
        }
    }
}
