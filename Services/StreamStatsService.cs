using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using Newtonsoft.Json;

namespace GameTracker.Services
{
    /// <summary>
    /// Running stats for the current stream: messages, chatters, redeems, points given, games
    /// played, challenges rolled. A stream starts when the app does, or when something happens
    /// after <see cref="QuietGap"/> of nothing (the app left open from one day to the next).
    /// Each stream's numbers are kept in streams.json, so an earlier one can still be shared.
    /// </summary>
    public static class StreamStatsService
    {
        private static readonly object Gate = new();
        private static readonly Dictionary<string, int> MessagesByUser = new();   // display name -> count
        private static readonly Dictionary<string, int> MessagesByPlatform = new();
        private static readonly HashSet<string> GamesPlayed = new();
        private static readonly Dictionary<string, int> GiftCoinsByUser = new(); // gifter -> total coins
        private static int _redeems, _requests, _pointsGiven, _challenges, _morphs, _videos, _clips;
        private static int _follows, _subs, _giftCount, _giftCoins;
        public static DateTime StartedAt { get; private set; } = DateTime.Now;

        /// <summary>This long with nothing happening, and the next thing to happen starts a new stream.</summary>
        public static readonly TimeSpan QuietGap = TimeSpan.FromHours(4);
        /// <summary>How many streams are kept; the oldest go first.</summary>
        public const int Kept = 100;

        /// <summary>Where past streams are kept. Tests point this somewhere else.</summary>
        public static string FilePath { get; set; } = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "LazerGuanas Game Hunter", "streams.json");
        /// <summary>The clock. Tests set their own.</summary>
        public static Func<DateTime> Now { get; set; } = () => DateTime.Now;

        private static DateTime _lastActivity = DateTime.MinValue;
        private static bool _dirty;
        private static readonly List<Snapshot> Ended = new();   // over, but not written yet
        private static readonly object FileGate = new();
        private static Timer? _saver;

        // Something happened on stream. Caller holds Gate.
        private static void Touch()
        {
            var now = Now();
            if (_lastActivity != DateTime.MinValue && now - _lastActivity >= QuietGap)
            {
                if (WorthKeeping()) Ended.Add(Build(_lastActivity));
                MessagesByUser.Clear(); MessagesByPlatform.Clear(); GamesPlayed.Clear(); GiftCoinsByUser.Clear();
                _redeems = _requests = _pointsGiven = _challenges = _morphs = _videos = _clips = 0;
                _follows = _subs = _giftCount = _giftCoins = 0;
                StartedAt = now;
            }
            _lastActivity = now;
            _dirty = true;
            // Written once a minute, so a crash loses a minute at most.
            _saver ??= new Timer(_ => Save(), null, TimeSpan.FromMinutes(1), TimeSpan.FromMinutes(1));
        }

        // Opening the app without streaming isn't a stream.
        private static bool WorthKeeping() =>
            MessagesByUser.Count > 0 || _redeems > 0 || _follows > 0 || _subs > 0 || _giftCount > 0 || _clips > 0;

        public static void CountMessage(string platform, string user)
        {
            lock (Gate)
            {
                Touch();
                var u = string.IsNullOrWhiteSpace(user) ? "?" : user;
                MessagesByUser[u] = MessagesByUser.TryGetValue(u, out var n) ? n + 1 : 1;
                var p = string.IsNullOrWhiteSpace(platform) ? "other" : platform;
                MessagesByPlatform[p] = MessagesByPlatform.TryGetValue(p, out var pn) ? pn + 1 : 1;
            }
        }

        public static void CountRedeem() { lock (Gate) { Touch(); _redeems++; } }
        public static void CountRequest() { lock (Gate) { Touch(); _requests++; } }
        public static void CountPoints(int amount) { lock (Gate) { Touch(); _pointsGiven += amount; } }
        public static void CountChallenges(int rolled) { lock (Gate) { Touch(); _challenges += rolled; } }
        public static void CountMorph() { lock (Gate) { Touch(); _morphs++; } }
        public static void CountVideo() { lock (Gate) { Touch(); _videos++; } }
        public static void CountClip() { lock (Gate) { Touch(); _clips++; } }
        public static void CountFollow() { lock (Gate) { Touch(); _follows++; } }
        public static void CountSubscribe() { lock (Gate) { Touch(); _subs++; } }
        public static void CountGift(string user, int coins)
        {
            lock (Gate)
            {
                Touch();
                _giftCount++;
                _giftCoins += Math.Max(0, coins);
                var u = string.IsNullOrWhiteSpace(user) ? "?" : user;
                GiftCoinsByUser[u] = (GiftCoinsByUser.TryGetValue(u, out var n) ? n : 0) + Math.Max(0, coins);
            }
        }
        public static void CountGame(string title)
        {
            if (string.IsNullOrWhiteSpace(title)) return;
            lock (Gate) { Touch(); GamesPlayed.Add(title.Trim()); }
        }

        public sealed record Snapshot(
            TimeSpan Uptime, int TotalMessages, int UniqueChatters,
            List<(string user, int count)> TopChatters,
            List<(string platform, int count)> ByPlatform,
            List<string> Games, int Redeems, int Requests, int PointsGiven, int Challenges,
            int Morphs, int Videos, int Clips,
            int Follows, int Subs, int GiftCount, int GiftCoins,
            List<(string user, int coins)> TopGifters, DateTime Started);

        public static Snapshot Get()
        {
            lock (Gate) return Build(Now());
        }

        /// <summary>This stream as it stands, or null if nothing has happened on it yet.</summary>
        public static Snapshot? Current()
        {
            lock (Gate) return WorthKeeping() ? Build(Now()) : null;
        }

        // Caller holds Gate.
        private static Snapshot Build(DateTime until)
        {
            return new Snapshot(
                until > StartedAt ? until - StartedAt : TimeSpan.Zero,
                MessagesByUser.Values.Sum(),
                MessagesByUser.Count,
                MessagesByUser.OrderByDescending(kv => kv.Value).Take(5)
                              .Select(kv => (kv.Key, kv.Value)).ToList(),
                MessagesByPlatform.OrderByDescending(kv => kv.Value)
                                  .Select(kv => (kv.Key, kv.Value)).ToList(),
                GamesPlayed.ToList(),
                _redeems, _requests, _pointsGiven, _challenges, _morphs, _videos, _clips,
                _follows, _subs, _giftCount, _giftCoins,
                GiftCoinsByUser.OrderByDescending(kv => kv.Value).Take(5)
                               .Select(kv => (kv.Key, kv.Value)).ToList(),
                StartedAt);
        }

        // ---- past streams ----

        /// <summary>Streams before this one, newest first.</summary>
        public static List<Snapshot> Past()
        {
            Save();
            DateTime current;
            lock (Gate) current = StartedAt;
            lock (FileGate)
                return (ReadFile() ?? new()).Where(s => s.Started != current).OrderByDescending(s => s.Started).ToList();
        }

        /// <summary>Write this stream's numbers (and any that just ended) if they changed.</summary>
        public static void Save()
        {
            lock (FileGate)
            {
                var write = new List<Snapshot>();
                int ended;
                lock (Gate)
                {
                    ended = Ended.Count;
                    write.AddRange(Ended);
                    if (_dirty && WorthKeeping()) write.Add(Build(_lastActivity));   // until the last thing that happened
                    if (write.Count == 0) return;
                    _dirty = false;
                }
                try
                {
                    // Read fresh each time: a restored backup may have changed it.
                    var all = ReadFile();
                    if (all == null)
                    {
                        // Unreadable: keep it to one side rather than saving over it.
                        File.Copy(FilePath, FilePath + ".unreadable", true);
                        all = new();
                    }
                    foreach (var s in write)
                    {
                        all.RemoveAll(x => x.Started == s.Started);
                        all.Add(s);
                    }
                    all = all.OrderBy(s => s.Started).TakeLast(Kept).ToList();
                    Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
                    var tmp = FilePath + ".tmp";
                    File.WriteAllText(tmp, JsonConvert.SerializeObject(all, Formatting.Indented));
                    if (File.Exists(FilePath)) File.Replace(tmp, FilePath, null);
                    else File.Move(tmp, FilePath);
                    lock (Gate) Ended.RemoveRange(0, ended);
                }
                catch { lock (Gate) _dirty = true; }   // tried again in a minute
            }
        }

        // Null: there is a file, but it can't be read.
        private static List<Snapshot>? ReadFile()
        {
            try
            {
                if (!File.Exists(FilePath)) return new();
                return JsonConvert.DeserializeObject<List<Snapshot>>(File.ReadAllText(FilePath))?
                    .Where(s => s?.TopChatters != null && s.ByPlatform != null && s.Games != null && s.TopGifters != null).ToList();
            }
            catch { return null; }
        }

        /// <summary>A Discord-ready text summary of this stream, or of an earlier one (with its date).</summary>
        public static string AsText(Snapshot? past = null)
        {
            var s = past ?? Get();
            var lines = new List<string>
            {
                "🦎 Stream recap" + (past != null ? $" — {s.Started:ddd, MMM d, yyyy}" : ""),
                $"⏱ Uptime: {(int)s.Uptime.TotalHours}h {s.Uptime.Minutes}m",
                $"💬 {s.TotalMessages} messages from {s.UniqueChatters} chatters",
            };
            if (s.TopChatters.Count > 0)
                lines.Add("🏆 Top chatters: " + string.Join(", ",
                    s.TopChatters.Select(t => $"{t.user} ({t.count})")));
            if (s.Games.Count > 0)
                lines.Add("🎮 Played: " + string.Join(", ", s.Games));
            if (s.GiftCount > 0)
            {
                lines.Add($"🎁 Gifts: {s.GiftCount}" + (s.GiftCoins > 0 ? $" ({s.GiftCoins} coins)" : ""));
                if (s.TopGifters.Count > 0 && s.GiftCoins > 0)
                    lines.Add("💝 Top gifters: " + string.Join(", ", s.TopGifters.Select(t => $"{t.user} ({t.coins})")));
            }
            if (s.Follows > 0) lines.Add($"➕ New followers: {s.Follows}");
            if (s.Subs > 0) lines.Add($"⭐ New subs/members: {s.Subs}");
            if (s.Challenges > 0) lines.Add($"🎡 Challenges rolled: {s.Challenges}");
            if (s.Redeems > 0) lines.Add($"✨ Redeems fired: {s.Redeems}" + (s.Morphs > 0 ? $" ({s.Morphs} voice morphs)" : ""));
            if (s.Requests > 0) lines.Add($"📥 Game requests: {s.Requests}");
            if (s.Clips > 0) lines.Add($"🎬 Clips: {s.Clips}");
            if (s.PointsGiven > 0) lines.Add($"🪙 Points handed out: {s.PointsGiven}");
            return string.Join(Environment.NewLine, lines);
        }
    }
}
