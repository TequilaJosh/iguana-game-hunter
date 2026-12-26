using System;
using System.Collections.Generic;
using System.Text.RegularExpressions;
using Newtonsoft.Json.Linq;

namespace GameTracker.Services.Chat
{
    /// <summary>One Kick sub, YouTube membership or Super Chat, read from what SSN sent.</summary>
    public sealed class SupportEvent
    {
        /// <summary>Nothing to show or pay: the same support told twice, or someone receiving a gift.</summary>
        public bool Drop { get; init; }
        /// <summary>Who to pay. Empty for an anonymous gift.</summary>
        public string User { get; init; } = string.Empty;
        /// <summary>Subs or memberships gifted; 0 for someone's own.</summary>
        public int Gifts { get; init; }
        public string Recipient { get; init; } = string.Empty;
        public string Text { get; init; } = string.Empty;
        /// <summary>A Super Chat's worth in US dollars; 0 for a sub or membership.</summary>
        public double Usd { get; init; }
        /// <summary>A Super Chat's amount as YouTube showed it ("CA$5.00").</summary>
        public string Amount { get; init; } = string.Empty;
    }

    /// <summary>
    /// Kick and YouTube support as Social Stream Ninja relays it. SSN calls a Kick gift pack
    /// "subscription_gift" and a YouTube one "giftpurchase", which the general event check takes
    /// for a TikTok-style gift worth nothing, and a new YouTube member "sponsorship", which it
    /// doesn't know at all. Not thread-safe (the connector locks around it); takes its clock as
    /// an argument so it can be tested.
    /// </summary>
    public sealed class SupportEvents
    {
        /// <summary>The same gift told twice (by chat and by the platform's event feed) within this long is one.</summary>
        public static readonly TimeSpan SameGift = TimeSpan.FromSeconds(10);
        public static readonly TimeSpan SameSub = TimeSpan.FromSeconds(60);
        private const int MostGifts = 1000;   // a number beyond this was misread, not gifted

        private sealed class Gifted
        {
            public int Count; public DateTime At; public string Event = ""; public string Id = "";
            public readonly HashSet<string> To = new(StringComparer.OrdinalIgnoreCase);
        }
        private readonly Dictionary<string, Gifted> _gifts = new(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, DateTime> _subs = new(StringComparer.OrdinalIgnoreCase);

        private const RegexOptions I = RegexOptions.IgnoreCase | RegexOptions.Compiled;
        private static readonly Regex KickGift = new(
            @"^\s*(?<g>.*?)\s*\b(?:has\s+)?gifted\s+(?:(?<n>\d[\d,]*)|an?)\s+(?:\S+\s+){0,3}?sub(?:scription)?s?\b(?:\s+to\s+(?<r>[^\s!.,]+))?", I);
        private static readonly Regex KickSub = new(@"\b(?:subscribed|renewed\s+their\s+sub)\b", I);
        private static readonly Regex YouTubeGift = new(@"^\s*(?:\S+\s+)?(?:gifted|sent)\s+(?<n>\d[\d,]*)\b", I);
        private static readonly Regex Months = new(@"\b(?<n>\d+)\s+months?\b", I);
        private static readonly Regex FirstNumber = new(@"\d[\d,]*", RegexOptions.Compiled);

        /// <summary>Null: not Kick or YouTube support, so it goes through the ordinary event check.</summary>
        public SupportEvent? Feed(JObject msg, string name, string plain, DateTime now)
        {
            var type = Str(msg["type"]).ToLowerInvariant();
            bool youtube = type.StartsWith("youtube", StringComparison.Ordinal);
            if (!youtube && type != "kick") return null;

            var evt = Str(msg["event"]).Trim().ToLowerInvariant();
            var donation = Str(msg["hasDonation"]).Trim();
            name = (name ?? string.Empty).Trim();
            plain = (plain ?? string.Empty).Trim();
            foreach (var k in new List<string>(_subs.Keys)) if (now - _subs[k] > SameSub) _subs.Remove(k);
            foreach (var k in new List<string>(_gifts.Keys)) if (now - _gifts[k].At > SameGift) _gifts.Remove(k);

            return youtube ? YouTube(msg, type, evt, donation, name, plain, now)
                           : Kick(msg, evt, donation, name, plain, now);
        }

        private SupportEvent? YouTube(JObject msg, string type, string evt, string donation, string name, string plain, DateTime now)
        {
            if (donation.Length > 0)
            {
                // YouTube's Jewels gifts and charity donations aren't Super Chats.
                if (evt is "jeweldonation" or "donation" || !Money.TryUsd(donation, out var usd)) return null;
                return new SupportEvent { User = name, Usd = usd, Amount = donation, Text = $"sent a {donation} Super Chat" };
            }

            // The line for whoever received one: the giver's line is the one that pays.
            if (evt == "giftredemption") return new SupportEvent { Drop = true };

            var gift = YouTubeGift.Match(plain);
            if (evt == "giftpurchase" || (evt == "sponsorship" && gift.Success))
            {
                int n = gift.Success ? Number(gift.Groups["n"].Value) : 0;
                if (n <= 0) n = Number(FirstNumber.Match(Str(msg["subtitle"])).Value);
                if (n <= 0) n = Number(FirstNumber.Match(plain).Value);
                return Gift(msg, type, evt, name, n, string.Empty, "membership", now);
            }

            if (evt is not ("sponsorship" or "membermilestone" or "resub" or "newsponsor" or "new_member" or "membership")) return null;
            // The gift line's own header can come through as a membership too.
            if (_gifts.ContainsKey(type + "|" + name)) return new SupportEvent { Drop = true };
            var months = Months.Match(Str(msg["subtitle"]));
            return Own(type, name, now,
                evt == "resub" ? "upgraded their membership"
                : evt == "membermilestone" ? (months.Success ? $"has been a member for {months.Groups["n"].Value} months" : "is still a member")
                : "became a member");
        }

        private SupportEvent? Kick(JObject msg, string evt, string donation, string name, string plain, DateTime now)
        {
            if (donation.Length > 0) return null;   // KICKs, not a sub
            var line = KickGift.Match(plain);
            // A notice SSN only flagged as "an event" counts when its words say it's a sub.
            bool flagged = evt is "true" or "1";

            if (evt == "subscription_gift" || (flagged && line.Success))
            {
                int n = Number(Str((msg["meta"] as JObject)?["totalGifted"]));
                if (n <= 0 && line.Success) n = Number(line.Groups["n"].Value);
                var gifter = name.Length > 0 ? name : line.Groups["g"].Value.Trim();
                return Gift(msg, "kick", evt, gifter, n, line.Success ? line.Groups["r"].Value.Trim() : string.Empty, "sub", now);
            }
            if (evt is "new_subscriber" or "resub" || (flagged && KickSub.IsMatch(plain)))
            {
                var months = Months.Match(plain);
                return Own("kick", name, now, evt == "resub" || months.Success
                    ? "resubscribed" + (months.Success ? $" for {months.Groups["n"].Value} months" : "") : "subscribed");
            }
            return null;
        }

        private SupportEvent Own(string type, string user, DateTime now, string text)
        {
            if (user.Length > 0)
            {
                var key = type + "|" + user;
                if (_subs.ContainsKey(key)) return new SupportEvent { Drop = true };
                _subs[key] = now;
            }
            return new SupportEvent { User = user, Text = text };
        }

        private SupportEvent Gift(JObject msg, string type, string evt, string gifter, int count, string to, string what, DateTime now)
        {
            count = count is >= 1 and <= MostGifts ? count : 1;
            if (gifter.Contains("anonymous", StringComparison.OrdinalIgnoreCase)) gifter = string.Empty;
            var id = MessageId(msg);
            var key = type + "|" + (gifter.Length > 0 ? gifter : "~anonymous");
            int owed = count;

            if (_gifts.TryGetValue(key, out var seen))
            {
                // Two messages of the same kind with ids of their own are two gifts, and so is a
                // single gift to somebody else. Otherwise it's the same one told again, perhaps
                // with a better count.
                bool another = (id.Length > 0 && seen.Id.Length > 0 && id != seen.Id && evt == seen.Event)
                               || (count == 1 && seen.Count <= seen.To.Count && to.Length > 0 && !seen.To.Contains(to));
                if (!another) owed = count - seen.Count;
                if (to.Length > 0) seen.To.Add(to);
                if (owed <= 0) return new SupportEvent { Drop = true };
                seen.Count = another ? seen.Count + count : count;
                seen.At = now; seen.Event = evt; seen.Id = id;
            }
            else
            {
                _gifts[key] = seen = new Gifted { Count = count, At = now, Event = evt, Id = id };
                if (to.Length > 0) seen.To.Add(to);
            }

            return new SupportEvent
            {
                User = gifter, Gifts = owed, Recipient = owed == 1 ? to : string.Empty,
                Text = owed == 1 ? $"gifted a {what}" + (to.Length > 0 ? " to " + to : "") : $"gifted {owed} {what}s",
            };
        }

        /// <summary>The platform's own id for the message, when SSN passes it on. Unlike SSN's own
        /// counter it stays the same when the chat page is reloaded.</summary>
        public static string MessageId(JObject msg) => Str((msg["meta"] as JObject)?["messageId"]).Trim();

        private static int Number(string s) => int.TryParse((s ?? "").Replace(",", ""), out var n) ? n : 0;

        private static string Str(JToken? t) => t is JValue { Value: not null } v
            ? Convert.ToString(v.Value, System.Globalization.CultureInfo.InvariantCulture) ?? string.Empty : string.Empty;
    }
}
