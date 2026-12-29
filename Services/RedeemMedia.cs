using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using GameTracker.Models;

namespace GameTracker.Services
{
    /// <summary>
    /// The phrases and files a redeem can have: up to five of each. The first one sits where it
    /// always has (Command, SoundPath, VideoPath) and the rest in a list beside it, so settings
    /// saved by older versions load unchanged. This also decides which file plays each time.
    /// </summary>
    public static class RedeemMedia
    {
        public const int Max = 5;

        /// <summary>The first one and the rest as one list: no blanks, no repeats, five at most.</summary>
        public static List<string> All(string? first, IEnumerable<string>? more) =>
            new[] { first ?? string.Empty }.Concat(more ?? Enumerable.Empty<string>())
                .Select(s => (s ?? string.Empty).Trim())
                .Where(s => s.Length > 0)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .Take(Max).ToList();

        /// <summary>Everything after the first, to store beside it.</summary>
        public static List<string> More(string? first, IEnumerable<string>? more) => All(first, more).Skip(1).ToList();

        // Where each redeem's "in order" has got to. Starts from the top when the app does.
        private static readonly Dictionary<string, int> _turn = new(StringComparer.OrdinalIgnoreCase);
        private static readonly object _gate = new();

        // Replaced in tests.
        internal static Func<string, bool> Exists = File.Exists;

        /// <summary>
        /// The file to play this time: a random one, or the next in order (back to the first after
        /// the last). Files that are gone are passed over while any other is left. "" = none set.
        /// </summary>
        public static string Pick(string key, string? first, IEnumerable<string>? more, bool inOrder)
        {
            var files = All(first, more);
            if (files.Count == 0) return string.Empty;
            if (files.Count == 1) return files[0];
            var there = files.Where(f => Exists(f)).ToList();
            if (there.Count == 0) return files[0];
            if (!inOrder) return there[Random.Shared.Next(there.Count)];
            lock (_gate)
            {
                int at = _turn.GetValueOrDefault(key) % files.Count;
                while (!there.Contains(files[at])) at = (at + 1) % files.Count;
                _turn[key] = at + 1;
                return files[at];
            }
        }

        /// <summary>The sound and video a point redeem plays this time ("" = none).</summary>
        public static (string Sound, string Video) Next(EffectRedeem r, string where = "redeem") =>
            (Pick($"{where}:sound:{r.Command}", r.SoundPath, r.MoreSounds, r.MediaInOrder),
             Pick($"{where}:video:{r.Command}", r.VideoPath, r.MoreVideos, r.MediaInOrder));

        /// <summary>"boom.mp3  +2 more" for a row in an editor.</summary>
        public static string Describe(string? first, IEnumerable<string>? more)
        {
            var all = All(first, more);
            return all.Count == 0 ? "(none)" : Path.GetFileName(all[0]) + (all.Count > 1 ? $"  +{all.Count - 1} more" : "");
        }
    }
}
