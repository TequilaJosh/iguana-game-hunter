using System;
using System.Collections.Generic;
using System.IO;
using Newtonsoft.Json;

namespace GameTracker.Services
{
    /// <summary>
    /// Persistent per-viewer points (points.json). Keyed by "platform|username"
    /// so the same name on different platforms stays separate.
    /// </summary>
    public static class PointsService
    {
        private static readonly string File_ = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            "LazerGuanas Game Hunter", "points.json");

        private static Dictionary<string, long>? _points;
        private static readonly object Gate = new();

        public static string Key(string platform, string user) =>
            Plain((platform ?? "").ToLowerInvariant() + "|" + (user ?? "").Trim().ToLowerInvariant());

        /// <summary>
        /// One spelling for names that look the same. TikTok sends an emoji in a name with or
        /// without an invisible "draw this in colour" mark (U+FE0F) depending on where the name
        /// came from, and an accented letter can be one character or two; each spelling used to
        /// be a viewer of its own, with a balance of its own.
        /// </summary>
        public static string Plain(string? s)
        {
            s ??= string.Empty;
            bool ascii = true;
            foreach (var c in s) if (c > 127) { ascii = false; break; }
            if (ascii) return s;
            s = s.Replace("\uFE0F", "").Replace("\uFE0E", "");
            try { return s.Normalize(System.Text.NormalizationForm.FormC); }
            catch (ArgumentException) { return s; }   // half an emoji: leave it as it came
        }

        /// <summary>The same viewer name, whatever the case and however its emoji were sent.</summary>
        public static bool SameName(string? a, string? b) =>
            string.Equals(Plain(a).Trim(), Plain(b).Trim(), StringComparison.OrdinalIgnoreCase);

        /// <summary>
        /// Records saved under two spellings of one name, put together under one.
        /// <paramref name="joined"/> hears about each record that was added to another.
        /// </summary>
        public static Dictionary<string, T> JoinSpellings<T>(Dictionary<string, T> saved, Func<T, T, T> join,
                                                             Action<string, T, T>? joined = null)
        {
            var result = new Dictionary<string, T>();
            foreach (var (old, value) in saved)
            {
                var key = Plain(old);
                if (result.TryGetValue(key, out var have))
                {
                    result[key] = join(have, value);
                    joined?.Invoke(key, value, result[key]);
                }
                else result[key] = value;
            }
            return result;
        }

        private static Dictionary<string, long> Load()
        {
            if (_points != null) return _points;
            try
            {
                _points = File.Exists(File_)
                    ? JsonConvert.DeserializeObject<Dictionary<string, long>>(SafeFile.Read(File_))
                      ?? new Dictionary<string, long>()
                    : new Dictionary<string, long>();
            }
            catch
            {
                SafeFile.SetAside(File_);   // unreadable: keep it, rather than saving an empty list over everyone's points
                _points = new Dictionary<string, long>();
            }
            _points = JoinSpellings(_points, (a, b) => a + b);
            return _points;
        }

        public static long Get(string platform, string user)
        {
            lock (Gate) return Load().TryGetValue(Key(platform, user), out var v) ? v : 0;
        }

        public static void Add(string platform, string user, long amount)
        {
            lock (Gate)
            {
                var p = Load();
                var k = Key(platform, user);
                p[k] = Math.Max(0, (p.TryGetValue(k, out var v) ? v : 0) + amount);
            }
        }

        /// <summary>Deduct if the viewer can afford it. Returns false (no change) otherwise.</summary>
        public static bool TrySpend(string platform, string user, long cost)
        {
            lock (Gate)
            {
                var p = Load();
                var k = Key(platform, user);
                var bal = p.TryGetValue(k, out var v) ? v : 0;
                if (bal < cost) return false;
                p[k] = bal - cost;
                return true;
            }
        }

        public static void Save()
        {
            try
            {
                lock (Gate)
                {
                    SafeFile.Write(File_, JsonConvert.SerializeObject(Load(), Formatting.Indented));
                }
            }
            catch { /* best-effort */ }
        }
    }
}
