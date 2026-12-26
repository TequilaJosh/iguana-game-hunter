using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace GameTracker.Services
{
    /// <summary>
    /// The numbers behind the graphs from stream to stream: the Graphs window and the /history
    /// overlay. Totals only, never who said or gave what. The sample streams are made up on the
    /// spot, for screenshots and for seeing what it looks like before there is any history; they
    /// are never written to disk.
    /// </summary>
    public static class StreamHistory
    {
        public sealed record Metric(string Key, string Label, Func<StreamStatsService.Snapshot, int> Value);

        public static readonly IReadOnlyList<Metric> Metrics = new Metric[]
        {
            new("messages", "Messages", s => s.TotalMessages),
            new("chatters", "Chatters", s => s.UniqueChatters),
            new("followers", "New followers", s => s.Follows),
            new("subs", "Subs & members", s => s.Subs),
            new("gifts", "Gifts", s => s.GiftCount),
            new("redeems", "Redeems", s => s.Redeems),
        };

        private static bool _sampleMode;
        /// <summary>The Stats and Graphs windows are showing the sample streams.</summary>
        public static bool SampleMode
        {
            get => _sampleMode;
            set { if (_sampleMode == value) return; _sampleMode = value; SampleModeChanged?.Invoke(); }
        }
        public static event Action? SampleModeChanged;

        /// <summary>Oldest first, the stream going on now last (once something has happened on it).</summary>
        public static List<(StreamStatsService.Snapshot Stats, bool Live)> Streams(int count, bool sample)
        {
            var all = (sample ? Sample() : StreamStatsService.Past()).OrderBy(s => s.Started).Select(s => (s, false)).ToList();
            if (!sample && StreamStatsService.Current() is { } now) all.Add((now, true));
            return all.TakeLast(Math.Clamp(count, 1, StreamStatsService.Kept)).ToList();
        }

        /// <summary>A round number at or above <paramref name="max"/> for the top of a graph; always
        /// even above 1, so the half-way line is a whole number too.</summary>
        public static int NiceTop(int max)
        {
            if (max <= 2) return 2;
            double unit = Math.Pow(10, Math.Floor(Math.Log10(max)));
            foreach (var step in new[] { 1, 1.2, 1.6, 2, 3, 4, 5, 6, 8, 10 })
            {
                double top = Math.Round(step * unit, 3);
                if (top >= max && top % 2 == 0) return (int)top;
            }
            return max + max % 2;
        }

        /// <summary>1,284 in full, 12.9K from ten thousand, 1.2M from a million.</summary>
        public static string Short(double v) =>
            v >= 999_950 ? (v / 1_000_000).ToString("0.#", CultureInfo.InvariantCulture) + "M"
            : v >= 10_000 ? (v / 1000).ToString(v % 1000 == 0 ? "0" : "0.#", CultureInfo.InvariantCulture) + "K"
                        : v.ToString("#,0", CultureInfo.InvariantCulture);

        /// <summary>What the /history page reads.</summary>
        public static object Wire(bool sample)
        {
            var streams = Streams(StreamStatsService.Kept, sample);
            var theme = ThemeService.Current;
            return new
            {
                sample,
                // The streamer's own colours, like the rest of the overlays.
                theme = new { accent = theme.Accent, surface = theme.BgBase, border = theme.AccentDeep, dim = theme.TextDim, text = theme.Text },
                metrics = Metrics.Select(m => new { key = m.Key, label = m.Label, values = streams.Select(s => m.Value(s.Stats)) }),
                streams = streams.Select(s => new
                {
                    day = s.Stats.Started.ToString("MMM d", CultureInfo.InvariantCulture),
                    full = s.Stats.Started.ToString("ddd, MMM d", CultureInfo.InvariantCulture),
                    length = $"{(int)s.Stats.Uptime.TotalHours}h {s.Stats.Uptime.Minutes}m",
                    live = s.Live,
                }),
            };
        }

        /// <summary>Twenty-four made-up streams over the last two months, a channel growing with good
        /// nights and slow ones. The same every time, so screenshots match each other.</summary>
        public static List<StreamStatsService.Snapshot> Sample()
        {
            var rng = new Random(7);
            string[] names = { "PixelPirate", "MossyKnight", "CaptainNoodle", "RetroRaccoon", "LadyLagspike", "BeepBoopBen", "SirSnacksalot" };
            string[] games = { "Super Mario Bros. 3", "Dragon Quest II", "Chrono Trigger", "Mega Man X", "Final Fantasy VI", "Super Metroid" };
            const int n = 24;
            var list = new List<StreamStatsService.Snapshot>();
            for (int i = 0; i < n; i++)
            {
                double grow = 0.45 + 0.55 * i / (n - 1), mood = 0.75 + rng.NextDouble() * 0.5;
                if (i is 9 or 17) mood = 1.75;   // a raid night
                int Of(double at) => (int)Math.Round(at * grow * mood * (0.85 + rng.NextDouble() * 0.3));
                int messages = Of(820), gifts = Of(26);
                int tiktok = messages * 3 / 10, kick = messages / 10;
                var who = names.OrderBy(_ => rng.Next()).Take(5).ToList();
                list.Add(new StreamStatsService.Snapshot(
                    TimeSpan.FromMinutes(150 + rng.Next(130)), messages, Of(64),
                    who.Select((w, r) => (w, messages / (9 + r * 3))).ToList(),
                    new() { ("twitch", messages - tiktok - kick), ("tiktok", tiktok), ("kick", kick) },
                    new() { games[i / 4 % games.Length] },
                    Of(42), Of(4), Of(5200), 0, Of(3), Of(12), Of(4),
                    Of(17), Of(7), gifts, gifts * 38,
                    who.Take(3).Select((w, r) => (w, gifts * 38 / (3 + r * 2))).ToList(),
                    DateTime.Today.AddDays(-1 - (n - 1 - i) * 5 / 2).AddHours(18).AddMinutes(rng.Next(50))));
            }
            return list;
        }
    }
}
