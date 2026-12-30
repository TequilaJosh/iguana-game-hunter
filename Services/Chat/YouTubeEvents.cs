using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using GameTracker.Models;
using Newtonsoft.Json.Linq;

namespace GameTracker.Services.Chat
{
    /// <summary>
    /// Super Chats, Super Stickers and memberships from YouTube's own live chat, turned into the
    /// same messages Social Stream Ninja's become (see <see cref="SupportEvents"/>), so they're
    /// shown and paid the same way.
    /// </summary>
    public static class YouTubeEvents
    {
        private const int MostGifts = 1000;   // a number beyond this was misread, not gifted

        /// <summary>The support in one chat item, or null when it's something else (the line for whoever
        /// received a gifted membership included: the giver's line is the one that pays).</summary>
        public static (ChatMessage Message, JToken Item)? Read(JToken? item)
        {
            if (item?["liveChatPaidMessageRenderer"] is { } paid) return Paid(paid, "Super Chat") is { } m ? (m, paid) : null;
            if (item?["liveChatPaidStickerRenderer"] is { } sticker) return Paid(sticker, "Super Sticker") is { } s ? (s, sticker) : null;
            if (item?["liveChatMembershipItemRenderer"] is { } member) return Member(member) is { } n ? (n, member) : null;
            if (item?["liveChatSponsorshipsGiftPurchaseAnnouncementRenderer"] is { } gift) return Gifted(gift) is { } g ? (g, gift) : null;
            return null;
        }

        private static ChatMessage? Paid(JToken r, string what)
        {
            var amount = Words(r["purchaseAmountText"]).Replace('\u00A0', ' ').Trim();
            var m = Make(r, r, ChatEventKind.Gift);
            if (m == null || amount.Length == 0) return null;
            // An amount in a currency we have no rate for still gets its alert, but can't be paid.
            Money.TryUsd(amount, out var usd);
            m.DonationUsd = usd;
            // Gift alert tiers go by whole dollars, the same as for a Super Chat through SSN.
            m.CoinValue = usd > 0 ? (int)Math.Clamp(Math.Round(usd), 1, 1_000_000) : 0;
            m.GiftName = $"a {amount} {what}";
            m.EventText = $"sent a {amount} {what}";
            m.Segments = Segments(r["message"]);
            return m;
        }

        private static ChatMessage? Member(JToken r)
        {
            var m = Make(r, r, ChatEventKind.Subscribe);
            if (m == null) return null;
            // A milestone says "Member for 6 months" above; a new member and an upgrade only have the line below.
            var months = Regex.Match(Words(r["headerPrimaryText"]), @"\d+");
            m.EventText = months.Success ? $"has been a member for {months.Value} month{(months.Value == "1" ? "" : "s")}"
                : r["headerPrimaryText"] != null ? "is still a member"
                : Words(r["headerSubtext"]).StartsWith("Upgraded", StringComparison.OrdinalIgnoreCase) ? "upgraded their membership"
                : "became a member";
            m.Segments = Segments(r["message"]);
            return m;
        }

        private static ChatMessage? Gifted(JToken r)
        {
            var head = r["header"]?["liveChatSponsorshipsHeaderRenderer"];
            var m = head == null ? null : Make(r, head, ChatEventKind.Subscribe);
            if (m == null) return null;
            // "Sent 5 <channel> gift memberships": the number comes first, whatever the channel is called.
            var n = Regex.Match(Words(head!["primaryText"]), @"\d[\d,]*");
            int count = n.Success && int.TryParse(n.Value.Replace(",", ""), out var c) && c is >= 1 and <= MostGifts ? c : 1;
            m.GiftSubCount = count;
            m.EventText = count == 1 ? "gifted a membership" : $"gifted {count} memberships";
            return m;
        }

        // "who" holds the name and photo: the item itself, or a gift's header.
        private static ChatMessage? Make(JToken item, JToken who, ChatEventKind kind)
        {
            var user = Words(who["authorName"]).Trim();
            if (user.Length == 0) return null;
            var id = (string?)item["id"] ?? string.Empty;
            return new ChatMessage
            {
                Platform = "youtube", Via = "youtube", User = user, EventKind = kind, At = DateTime.Now,
                // YouTube's id is the same after a reconnect and through SSN, so the same support is never paid twice.
                SourceId = id, PlatformId = id,
                AvatarUrl = (string?)(who["authorPhoto"]?["thumbnails"] as JArray)?.LastOrDefault()?["url"] ?? string.Empty,
            };
        }

        /// <summary>YouTube's text comes whole ("simpleText") or in pieces ("runs").</summary>
        private static string Words(JToken? t) =>
            (string?)t?["simpleText"] ?? (t?["runs"] is JArray runs ? string.Concat(runs.Select(r => (string?)r["text"] ?? "")) : string.Empty);

        /// <summary>A message's words and emoji.</summary>
        public static List<ChatSegment> Segments(JToken? message)
        {
            var list = new List<ChatSegment>();
            if (message?["runs"] is not JArray runs) return list;
            foreach (var run in runs)
            {
                var text = (string?)run["text"];
                if (text != null) { list.Add(ChatSegment.PlainText(text)); continue; }
                var emoji = run["emoji"];
                if (emoji == null) continue;
                var url = (string?)(emoji["image"]?["thumbnails"] as JArray)?.LastOrDefault()?["url"];
                var alt = (string?)(emoji["shortcuts"] as JArray)?.FirstOrDefault()
                          ?? (string?)emoji["emojiId"] ?? "";
                if (!string.IsNullOrEmpty(url)) list.Add(ChatSegment.Emote(url!, alt));
                else if (!string.IsNullOrEmpty(alt)) list.Add(ChatSegment.PlainText(alt));
            }
            return list;
        }
    }
}
