using System;
using System.Collections.Generic;
using System.Linq;
using GameTracker.Models;

namespace GameTracker.Services
{
    /// <summary>
    /// "!listcommands": everything chat can buy right now, a chat message at a time.
    /// "!listcommands 2" is the second page and "!listcommands heal" only what matches, so a game
    /// with a hundred effects can be read in chat without the list filling the screen.
    /// </summary>
    public static class CommandList
    {
        public const string Command = "!listcommands";
        private const string Mark = "📜 ";   // starts every page

        public sealed record Entry(string Section, string Cmd, string Cmd2, string Label, string Price);

        public static bool Typed(string? cmd) =>
            string.Equals(cmd, Command, StringComparison.OrdinalIgnoreCase) ||
            string.Equals(cmd, "!listcommand", StringComparison.OrdinalIgnoreCase);

        /// <summary>One of our own pages coming back from chat. It's full of commands, so none of it may count as one.</summary>
        public static bool IsPage(string? text) =>
            text != null && text.TrimStart().StartsWith('@') && text.Contains(" " + Mark, StringComparison.Ordinal);

        /// <summary>The longest message each site takes, so a page is never cut off half way through.</summary>
        public static int Room(string? platform)
        {
            var p = (platform ?? string.Empty).ToLowerInvariant();
            return p.Contains("twitch") || p.Contains("kick") ? 480
                 : p.Contains("tiktok") ? 145
                 : 195;   // YouTube's is 200
        }

        /// <summary>What's for sale now: the open game's effects, the any-game ones, then the streamer's redeems.</summary>
        public static List<Entry> Build(ChatFeatureSettings f, TavernMenuService.Menu menu)
        {
            var list = new List<Entry>();
            var listed = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            void Add(string section, IEnumerable<TavernMenuService.Item> items)
            {
                foreach (var i in items)
                {
                    listed.Add(i.cmd);
                    list.Add(new Entry(section, i.cmd, i.cmd2, i.label,
                        Price(i.cur == "gems", i.cur == "free" ? 0 : i.price) + (i.amt.Length > 0 ? " " + i.amt : "")));
                }
            }
            if (menu.ready)
            {
                Add(menu.game.Length > 0 ? menu.game : "This game", menu.gameItems);
                Add("Any game", menu.anyItems);
            }
            foreach (var r in f.Redeems)
            {
                var phrases = r.Phrases.Select(p => p.Trim()).Where(p => p.TrimStart('!').Length > 0).ToList();
                if (phrases.Count == 0 || !listed.Add(phrases[0])) continue;
                // One that only touches the game is listed above when it can happen, and not at all when it can't.
                if (!string.IsNullOrWhiteSpace(r.GameEffect) && string.IsNullOrWhiteSpace(r.SoundPath) &&
                    string.IsNullOrWhiteSpace(r.VideoPath) && string.IsNullOrWhiteSpace(r.MorphPreset)) continue;
                bool gems = f.PremiumEnabled && r.PremiumCost > 0;
                list.Add(new Entry("Redeems", phrases[0], phrases.Count > 1 ? phrases[1] : string.Empty, string.Empty,
                    Price(gems, gems ? r.PremiumCost : f.PointsEnabled ? r.Cost : 0)));
            }
            return list;
        }

        private static string Price(bool gems, int price) => price <= 0 ? "free" : gems ? $"💎{price}" : price.ToString();

        /// <summary>The answer to "!listcommands <paramref name="arg"/>", in at most <paramref name="room"/> characters.</summary>
        public static string Reply(IReadOnlyList<Entry> all, string? arg, int room)
        {
            if (all.Count == 0) return Mark + "Nothing to buy right now.";

            // A number at the end is the page; anything before it is what to look for.
            var words = (arg ?? string.Empty).Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).ToList();
            int page = 1;
            if (words.Count > 0 && words[^1].All(char.IsAsciiDigit))
            {
                page = int.TryParse(words[^1], out var n) ? Math.Max(1, n) : int.MaxValue;
                words.RemoveAt(words.Count - 1);
            }
            var found = words.Count == 0 ? all : all.Where(e =>
            {
                var hay = $"{e.Cmd} {e.Cmd2} {e.Label}";
                return words.All(w => hay.Contains(w, StringComparison.OrdinalIgnoreCase));
            }).ToList();
            // What they typed isn't repeated, so nobody can put words in the streamer's mouth.
            if (found.Count == 0) return Mark + $"No command matches that. {Command} shows them all.";

            var again = Command + (words.Count > 0 ? " " + string.Join(' ', words) : "");
            // Room for "📜 12/34 " in front and " | Next: !listcommands heal 13" behind.
            int body = Math.Max(40, room - 12 - (" | Next: " + again + " 999").Length);
            var pages = new List<string>();
            string text = string.Empty, section = string.Empty;
            foreach (var e in found)
            {
                var item = Show(e);
                var add = text.Length == 0 ? $"{e.Section}: {item}" : e.Section != section ? $" | {e.Section}: {item}" : $" · {item}";
                if (text.Length > 0 && text.Length + add.Length > body)
                {
                    pages.Add(text);
                    text = string.Empty;
                    add = $"{e.Section}: {item}";
                }
                if (text.Length == 0 && add.Length > body) add = Cut(item, body);   // no room for a long game name as well
                text += add;
                section = e.Section;
            }
            pages.Add(text);
            if (pages.Count == 1) return Mark + pages[0];
            page = Math.Min(page, pages.Count);
            return $"{Mark}{page}/{pages.Count} {pages[page - 1]}" + (page < pages.Count ? $" | Next: {again} {page + 1}" : "");
        }

        // "7c / !fullhp (100)". A short code on its own says what it does: "7c = Full HP (100)".
        private static string Show(Entry e) =>
            e.Cmd + (e.Cmd2.Length > 0 ? " / " + e.Cmd2
                   : e.Label.Length > 0 && e.Cmd.TrimStart('!').Length <= 3 ? " = " + e.Label : "") + $" ({e.Price})";

        private static string Cut(string s, int max) =>
            s.Length <= max ? s : s[..(char.IsHighSurrogate(s[max - 2]) ? max - 2 : max - 1)] + "…";
    }
}
