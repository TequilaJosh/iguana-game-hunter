using System;
using System.Collections.Generic;
using System.Linq;

namespace GameTracker.Services.Chat
{
    /// <summary>
    /// Tells a chatter who says the same thing again ("3a", then "3a" a minute later) apart from
    /// the same line reaching us twice. One line can arrive through two connections (Twitch direct
    /// and Social Stream Ninja), and SSN sends old lines again when it reconnects or a chat page
    /// reloads. Those must not count twice; a real repeat must, or a command bought twice in a
    /// few minutes would do nothing the second time.
    ///
    /// Each connection's copies of a line are counted. The first copy from the second connection
    /// only catches up with the first one, so it's a duplicate; a second copy from the SAME
    /// connection is the chatter repeating themselves, unless it looks like a replay.
    ///
    /// Not thread-safe: the chat window calls it on the UI thread. Takes its clock as an argument
    /// so it can be tested.
    /// </summary>
    public sealed class RepeatFilter
    {
        public enum Result { New, Repeat, Duplicate }

        /// <summary>How long a line is remembered after it was last seen.</summary>
        public static readonly TimeSpan Window = TimeSpan.FromMinutes(3);
        /// <summary>How long message ids are remembered: a reloaded page can replay older lines.</summary>
        public static readonly TimeSpan IdsKept = TimeSpan.FromMinutes(60);
        /// <summary>A second connection's copy of a line turns up within this long.</summary>
        public static readonly TimeSpan EchoWindow = TimeSpan.FromSeconds(20);
        /// <summary>With no message id to go by, the same line sooner than this is the same message.</summary>
        public static readonly TimeSpan MinGap = TimeSpan.FromSeconds(4);
        /// <summary>The same for a command that's meant to be spammed.</summary>
        public static readonly TimeSpan SpamGap = TimeSpan.FromMilliseconds(400);
        /// <summary>Lines closer together than this came in a burst: a replay, not people typing.</summary>
        public static readonly TimeSpan BurstGap = TimeSpan.FromMilliseconds(120);

        private sealed class Line
        {
            public int Accepted;
            public DateTime AcceptedAt, SeenAt;
            public readonly Dictionary<string, int> Copies = new(StringComparer.OrdinalIgnoreCase);
        }

        private readonly Dictionary<string, Line> _lines = new();
        private readonly Dictionary<string, DateTime> _ids = new();
        private readonly Dictionary<string, DateTime> _lastFrom = new(StringComparer.OrdinalIgnoreCase);
        private DateTime _pruned = DateTime.MinValue;
        private DateTime _settledAt = DateTime.MinValue;

        /// <summary>A connection just (re)opened: until <paramref name="until"/>, a line seen before
        /// that carries no message id is taken for a replay.</summary>
        public void Settle(DateTime until) { if (until > _settledAt) _settledAt = until; }

        /// <summary>Remember a line that was already dealt with (the chat put back after an update).</summary>
        public void Note(string key, string via, string? platformId, string? relayId, DateTime now)
        {
            SeenId(key, platformId, now);
            SeenId(key, "relay:" + relayId, now, !string.IsNullOrEmpty(relayId));
            if (!_lines.TryGetValue(key, out var line)) _lines[key] = line = new Line();
            line.Accepted++;
            line.AcceptedAt = line.SeenAt = now;
            line.Copies[via] = line.Accepted;
        }

        /// <param name="key">Platform, user and words of the line.</param>
        /// <param name="via">Which connection brought it.</param>
        /// <param name="platformId">The platform's own message id, if known: the same after a page reload.</param>
        /// <param name="relayId">SSN's own id for it: the same when its buffer is replayed.</param>
        /// <param name="direct">This connection is the platform's own chat, which never replays.</param>
        /// <param name="directUp">The platform's own chat is connected, so only it can say a line was repeated.</param>
        /// <param name="spammable">A command people send several times in a row on purpose.</param>
        public Result Check(string key, string via, string? platformId, string? relayId,
                            bool direct, bool directUp, DateTime now, bool spammable = false)
        {
            Prune(now);
            bool burst = !direct && _lastFrom.TryGetValue(via, out var last) && now - last < BurstGap;
            _lastFrom[via] = now;

            // The very same message again: a replay, or the other connection's copy.
            // SSN's copy of a line the platform's own chat has yet to bring isn't recorded: it would
            // make the real one look like the duplicate.
            bool known = SeenId(key, platformId, now, record: direct || !directUp);
            bool relayed = SeenId(key, "relay:" + relayId, now, !string.IsNullOrEmpty(relayId));

            if (!_lines.TryGetValue(key, out var line) || now - line.SeenAt > Window)
            {
                if (known || relayed) return Result.Duplicate;
                SeenId(key, platformId, now);
                _lines[key] = line = new Line { Accepted = 1, AcceptedAt = now, SeenAt = now };
                line.Copies[via] = 1;
                return Result.New;
            }

            if (known || relayed)
            {
                // It still counts as this connection's copy, so the connections stay in step.
                line.Copies[via] = Math.Min(line.Accepted, line.Copies.GetValueOrDefault(via) + 1);
                return Result.Duplicate;
            }

            var since = now - line.SeenAt;
            line.SeenAt = now;
            int copies = line.Copies.GetValueOrDefault(via) + 1;
            bool catchingUp = copies <= line.Accepted && now - line.AcceptedAt <= EchoWindow;

            bool repeat = !catchingUp;
            if (repeat && !direct)
            {
                if (directUp) repeat = false;
                // A new platform id is a new message. Without one, go by the timing.
                else if (string.IsNullOrEmpty(platformId))
                    repeat = since >= (spammable ? SpamGap : MinGap) && !burst && now >= _settledAt;
            }

            if (!repeat)
            {
                line.Copies[via] = Math.Min(copies, line.Accepted);
                return Result.Duplicate;
            }
            line.Accepted++;
            line.AcceptedAt = now;
            line.Copies[via] = line.Accepted;
            return Result.Repeat;
        }

        // True if this id was seen before on this line; records it otherwise.
        private bool SeenId(string key, string? id, DateTime now, bool given = true, bool record = true)
        {
            if (!given || string.IsNullOrWhiteSpace(id)) return false;
            var k = id + "\u241F" + key;
            bool seen = _ids.TryGetValue(k, out var at) && now - at <= IdsKept;
            if (record || seen) _ids[k] = now;
            return seen;
        }

        private void Prune(DateTime now)
        {
            if (now - _pruned < TimeSpan.FromMinutes(1)) return;
            _pruned = now;
            foreach (var k in _lines.Where(l => now - l.Value.SeenAt > Window).Select(l => l.Key).ToList()) _lines.Remove(k);
            foreach (var k in _ids.Where(i => now - i.Value > IdsKept).Select(i => i.Key).ToList()) _ids.Remove(k);
        }
    }
}
