using System;
using System.Collections.Generic;
using System.Linq;
using GameTracker.Models;
using TikTokLiveSharp.Events;
using TikTokLiveSharp.Models.Protobuf.Messages.Enums;
using TikUser = TikTokLiveSharp.Events.Objects.User;

namespace GameTracker.Services.Chat
{
    /// <summary>
    /// Gifts, subs, follows and shares from the direct TikTok connection, turned into the same
    /// messages TikFinity and Social Stream Ninja give, so they're shown and paid the same way.
    ///
    /// A gift that can be sent in a row ("Rose x1, x2, x3…") comes as one message per step, each
    /// with the total so far. It counts once, when TikTok says the row is over. If that last
    /// message never comes, <see cref="Due"/> counts what was seen, and a later total only
    /// adds the difference.
    /// </summary>
    public sealed class TikTokEvents
    {
        /// <summary>A row with nothing new for this long is over, whether TikTok said so or not.</summary>
        public static readonly TimeSpan RowOver = TimeSpan.FromSeconds(15);
        // How long a finished row is remembered, so the same one isn't counted twice.
        private static readonly TimeSpan Remember = TimeSpan.FromMinutes(10);
        // TikTok tells one sub in two ways, and lets people share over and over.
        private static readonly TimeSpan SameThing = TimeSpan.FromSeconds(60);

        private sealed class Row
        {
            public string User = "", Name = "", Id = "";
            public int Each; public long Total, Counted; public bool Over; public DateTime At;
        }

        private readonly object _gate = new();
        private readonly Dictionary<string, Row> _rows = new(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, DateTime> _said = new(StringComparer.OrdinalIgnoreCase);
        private readonly HashSet<string> _followed = new(StringComparer.OrdinalIgnoreCase);

        /// <summary>The name chat shows, so gems land on the same balance the viewer spends from.</summary>
        public static string NameOf(TikUser? u) => !string.IsNullOrEmpty(u?.NickName) ? u!.NickName : u?.UniqueId ?? string.Empty;

        /// <summary>A gift to show and pay, or null while its row is still going.</summary>
        public ChatMessage? Gift(GiftMessage? g, DateTime now)
        {
            var user = NameOf(g?.User);
            if (g == null || user.Length == 0) return null;
            long total = Math.Max(1, g.RepeatCount > 0 ? g.RepeatCount : g.Amount);
            bool inARow = g.Gift?.IsStreakable == true;
            // GroupId is TikTok's number for the row. Without one it's this person and this gift.
            var key = $"{user}|{g.GiftId}|{(inARow ? g.GroupId : g.MessageId)}";
            lock (_gate)
            {
                foreach (var k in _rows.Where(r => now - r.Value.At > Remember).Select(r => r.Key).ToList()) _rows.Remove(k);
                // A lower total after a finished row is a new row.
                if (!_rows.TryGetValue(key, out var row) || (row.Over && total < row.Counted) || (row.Over && g.GroupId == 0 && inARow))
                    _rows[key] = row = new Row();
                row.User = user;
                row.Name = string.IsNullOrWhiteSpace(g.Gift?.Name) ? "gift" : g.Gift!.Name;
                row.Each = Math.Max(0, g.Gift?.DiamondCost ?? 0);
                row.Total = Math.Max(row.Total, total);
                row.Id = g.MessageId != 0 ? g.MessageId.ToString() : string.Empty;
                row.At = now;
                if (inARow && !g.StreakEnd) return null;
                row.Over = true;
                return Count(row);
            }
        }

        /// <summary>Rows whose last message never came. All of them when the connection is over.</summary>
        public List<ChatMessage> Due(DateTime now, bool all = false)
        {
            lock (_gate)
                return _rows.Values.Where(r => !r.Over && r.Counted < r.Total && (all || now - r.At > RowOver)).ToList()
                            .Select(Count).OfType<ChatMessage>().ToList();
        }

        private static ChatMessage? Count(Row row)
        {
            var n = (int)Math.Min(row.Total - row.Counted, 1_000_000);
            if (n <= 0) return null;
            row.Counted = row.Total;
            var m = Make(row.User, ChatEventKind.Gift, row.Id, $"sent {n}× {row.Name}");
            m.GiftName = row.Name;
            m.Repeat = n;
            m.CoinValue = (int)Math.Min((long)row.Each * n, 100_000_000);
            return m;
        }

        public ChatMessage? Sub(Subscribe? s, DateTime now) => Sub(s?.User, s?.MessageId ?? 0, now);

        /// <summary>TikTok's fuller sub notice. The other kinds are reminders to the host, goals and gift boxes.</summary>
        public ChatMessage? Sub(SubNotify? s, DateTime now) =>
            s?.MessageType == MessageType.MessageType_SubSuccess ? Sub(s.Sender, s.MessageId, now) : null;

        private ChatMessage? Sub(TikUser? u, long id, DateTime now) =>
            First("sub", NameOf(u), now) ? Make(NameOf(u), ChatEventKind.Subscribe, id != 0 ? id.ToString() : "", "subscribed") : null;

        /// <summary>One alert per person: following, unfollowing and following again isn't news.</summary>
        public ChatMessage? Follow(Follow? f)
        {
            var user = NameOf(f?.User);
            if (user.Length == 0) return null;
            lock (_gate) if (!_followed.Add(user)) return null;
            return Make(user, ChatEventKind.Follow, "", "followed");
        }

        public ChatMessage? Share(Share? s, DateTime now) =>
            First("share", NameOf(s?.User), now) ? Make(NameOf(s?.User), ChatEventKind.Share, "", "shared the stream") : null;

        private bool First(string what, string user, DateTime now)
        {
            if (user.Length == 0) return false;
            lock (_gate)
            {
                foreach (var k in _said.Where(x => now - x.Value > SameThing).Select(x => x.Key).ToList()) _said.Remove(k);
                return _said.TryAdd(what + "|" + user, now);
            }
        }

        private static ChatMessage Make(string user, ChatEventKind kind, string id, string text) => new()
        {
            Platform = "tiktok", Via = "tiktok", User = user, EventKind = kind, SourceId = id, EventText = text, At = DateTime.Now,
        };
    }
}
