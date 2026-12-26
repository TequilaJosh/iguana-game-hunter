using System;
using System.Collections.Generic;
using System.IO;
using GameTracker.Models;
using Newtonsoft.Json;

namespace GameTracker.Services
{
    /// <summary>
    /// Chat levels. Each viewer has two counters, messages sent and minutes active in chat;
    /// filling either one is a level up, and the counter that filled starts over. Kept in
    /// levels.json, keyed like points ("platform|username").
    ///
    /// What's stored is the levels gained, not the level itself, so the streamer can move the
    /// starting level later and everyone moves with it, without anybody being paid for it.
    /// </summary>
    public static class LevelService
    {
        private class Entry
        {
            public int Gained { get; set; }
            public int Messages { get; set; }        // toward the next level
            public double Seconds { get; set; }      // toward the next level
            public long TotalMessages { get; set; }
            public double TotalSeconds { get; set; }
            [JsonIgnore] public DateTime LastCounted;
        }

        /// <summary>A viewer's messages count at most this often, so flooding chat isn't the quick way up.</summary>
        public static readonly TimeSpan MessageGap = TimeSpan.FromSeconds(5);

        private static readonly TimeSpan SaveEvery = TimeSpan.FromMinutes(1);

        /// <summary>Where levels are kept. Tests point this somewhere else.</summary>
        public static string FilePath { get; set; } = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "LazerGuanas Game Hunter", "levels.json");

        private static Dictionary<string, Entry>? _map;
        private static bool _dirty;
        private static DateTime _saved = DateTime.UtcNow;
        private static readonly object Gate = new();

        private static Dictionary<string, Entry> Load()
        {
            if (_map != null) return _map;
            try
            {
                _map = File.Exists(FilePath)
                    ? JsonConvert.DeserializeObject<Dictionary<string, Entry>>(File.ReadAllText(FilePath)) ?? new()
                    : new();
            }
            catch
            {
                // Unreadable: keep it to one side rather than saving an empty list over everyone's levels.
                try { File.Copy(FilePath, FilePath + ".unreadable", true); } catch { }
                _map = new();
            }
            _map = PointsService.JoinSpellings(_map, Join);
            return _map;
        }

        // One viewer's progress under two spellings of their name.
        private static Entry Join(Entry a, Entry b)
        {
            if (a == null || b == null) return a ?? b!;
            return new Entry
            {
                Gained = a.Gained + b.Gained,
                Messages = a.Messages + b.Messages,
                Seconds = a.Seconds + b.Seconds,
                TotalMessages = a.TotalMessages + b.TotalMessages,
                TotalSeconds = a.TotalSeconds + b.TotalSeconds,
            };
        }

        private static Entry Of(string platform, string user)
        {
            var m = Load();
            var k = PointsService.Key(platform, user);
            if (!m.TryGetValue(k, out var e) || e == null) m[k] = e = new Entry();
            return e;
        }

        /// <summary>Forget what's in memory (tests, or after the file is swapped underneath).</summary>
        public static void Reset() { lock (Gate) { _map = null; _dirty = false; } }

        public static int Get(string platform, string user, ChatFeatureSettings f)
        {
            lock (Gate) return f.LevelStart + (Load().TryGetValue(PointsService.Key(platform, user), out var e) ? e.Gained : 0);
        }

        /// <summary>Count a chat message. The new level if that was a level up, otherwise 0.</summary>
        public static int CountMessage(string platform, string user, ChatFeatureSettings f, DateTime? at = null)
        {
            if (!f.LevelsEnabled || string.IsNullOrWhiteSpace(user)) return 0;
            var now = at ?? DateTime.UtcNow;
            lock (Gate)
            {
                var e = Of(platform, user);
                if (now - e.LastCounted < MessageGap) return 0;
                e.LastCounted = now;
                e.TotalMessages++;
                _dirty = true;
                if (f.LevelMessages <= 0) return 0;          // this counter is switched off
                if (++e.Messages < f.LevelMessages) return 0;
                e.Messages = 0;
                return f.LevelStart + ++e.Gained;
            }
        }

        /// <summary>Count time spent active in chat. The new level if that was a level up, otherwise 0.</summary>
        public static int CountTime(string platform, string user, double seconds, ChatFeatureSettings f)
        {
            if (!f.LevelsEnabled || string.IsNullOrWhiteSpace(user) || seconds <= 0) return 0;
            lock (Gate)
            {
                var e = Of(platform, user);
                e.TotalSeconds += seconds;
                _dirty = true;
                if (f.LevelMinutes <= 0) return 0;           // this counter is switched off
                e.Seconds += seconds;
                double need = f.LevelMinutes * 60.0;
                if (e.Seconds < need) return 0;
                e.Seconds %= need;    // one level at a time, even if the streamer just made levels much quicker
                return f.LevelStart + ++e.Gained;
            }
        }

        /// <summary>"12 more messages or 25 more minutes in chat": what's left until the next level.</summary>
        public static string ToNext(string platform, string user, ChatFeatureSettings f)
        {
            lock (Gate)
            {
                Load().TryGetValue(PointsService.Key(platform, user), out var e);
                var ways = new List<string>();
                if (f.LevelMessages > 0)
                {
                    int left = Math.Max(1, f.LevelMessages - (e?.Messages ?? 0));
                    ways.Add($"{left} more message{(left == 1 ? "" : "s")}");
                }
                if (f.LevelMinutes > 0)
                {
                    int left = Math.Max(1, (int)Math.Ceiling(f.LevelMinutes - (e?.Seconds ?? 0) / 60.0));
                    ways.Add($"{left} more minute{(left == 1 ? "" : "s")} active in chat");
                }
                return string.Join(" or ", ways);
            }
        }

        /// <summary>Save if anything changed and it's been a minute, or straight away with <paramref name="now"/>.</summary>
        public static void Save(bool now = false)
        {
            try
            {
                lock (Gate)
                {
                    if (!_dirty || _map == null || (!now && DateTime.UtcNow - _saved < SaveEvery)) return;
                    Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
                    // Write beside it and swap in, so a crash mid-write can't eat everyone's levels.
                    var tmp = FilePath + ".tmp";
                    File.WriteAllText(tmp, JsonConvert.SerializeObject(_map, Formatting.Indented));
                    if (File.Exists(FilePath)) File.Replace(tmp, FilePath, null);
                    else File.Move(tmp, FilePath);
                    _dirty = false;
                    _saved = DateTime.UtcNow;
                }
            }
            catch { /* best-effort, like points; it stays marked and is tried again */ }
        }
    }
}
