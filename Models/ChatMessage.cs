using System;
using System.Collections.Generic;
using System.Linq;

namespace GameTracker.Models
{
    public enum ChatSegmentKind { Text, Emote, Gif }

    /// <summary>A piece of a chat message: plain text, an emote image, or a GIF (Giphy).</summary>
    public class ChatSegment
    {
        public ChatSegmentKind Kind { get; set; } = ChatSegmentKind.Text;
        public string Text { get; set; } = string.Empty;   // text run, or the emote's alt/name
        public string Url { get; set; } = string.Empty;    // emote/GIF image URL

        public static ChatSegment PlainText(string t) => new() { Kind = ChatSegmentKind.Text, Text = t };
        public static ChatSegment Emote(string url, string alt) =>
            new() { Kind = ChatSegmentKind.Emote, Url = url, Text = alt };
        // GIFs (e.g. Twitch's Giphy picker) render large and inline. Text is kept empty
        // so a GIF-only message reads as blank for TTS/matching.
        public static ChatSegment Gif(string url) =>
            new() { Kind = ChatSegmentKind.Gif, Url = url, Text = string.Empty };
    }

    /// <summary>A chat badge: an image (Url) if available, else a short colored text label.</summary>
    public class ChatBadge
    {
        public string Label { get; set; } = string.Empty;  // e.g. "MOD" (used when no image)
        public string Url { get; set; } = string.Empty;    // badge image URL (preferred if set)
        public string Color { get; set; } = "#4a7c3a";     // background for the text label
    }

    /// <summary>What kind of stream event a message represents. Chat = an ordinary message.</summary>
    public enum ChatEventKind { Chat, Gift, Follow, Subscribe, Like, Share, Raid, Other }

    /// <summary>A single chat message from a connected live source.</summary>
    public class ChatMessage
    {
        /// <summary>Originating platform name, lowercase (e.g. "twitch", "youtube", "tiktok", "kick", "restream").</summary>
        public string Platform { get; set; } = string.Empty;
        public string User { get; set; } = string.Empty;
        public string UserColor { get; set; } = string.Empty; // hex (#RRGGBB) if provided
        public string AvatarUrl { get; set; } = string.Empty; // account photo, if the source provides one
        public List<ChatBadge> Badges { get; set; } = new();  // role/platform badges
        public DateTime At { get; set; } = DateTime.Now;

        /// <summary>The message broken into text + emote segments (for rich rendering).</summary>
        public List<ChatSegment> Segments { get; set; } = new();

        // ── Stream events (gifts, follows, subs…) ──────────────────────────────
        /// <summary>The event this message represents. Default Chat = a normal message.</summary>
        public ChatEventKind EventKind { get; set; } = ChatEventKind.Chat;
        /// <summary>Gift name if this is a gift (e.g. "Rose", "Galaxy"). Empty otherwise.</summary>
        public string GiftName { get; set; } = string.Empty;
        /// <summary>Coin/diamond value of a gift (TikTok coins), or generic donation amount. 0 if unknown.</summary>
        public int CoinValue { get; set; }
        /// <summary>Gift combo/repeat count (TikTok gifts can be sent in bursts). 1 by default.</summary>
        public int Repeat { get; set; } = 1;
        /// <summary>Human-readable event summary for logs/feed (e.g. "sent 5× Rose", "followed").</summary>
        public string EventText { get; set; } = string.Empty;

        /// <summary>Sub tier 1-3 (Prime counts as 1). 0 = unknown (e.g. a sub relayed by SSN).</summary>
        public int SubTier { get; set; }
        /// <summary>How many subs this event gifted (a gift sub or a mystery-gift pack). 0 = not a gift.</summary>
        public int GiftSubCount { get; set; }
        /// <summary>Who received a single gifted sub, if known.</summary>
        public string Recipient { get; set; } = string.Empty;
        /// <summary>True when the platform said exactly what kind of sub this was (Twitch's own
        /// sub notices). A bare "subscribed" relayed by SSN leaves it false.</summary>
        public bool HasSubDetails { get; set; }
        /// <summary>Shown, but pays no premium coins: a gift pack SSN didn't give the size of,
        /// whose recipients are paid one by one instead.</summary>
        public bool PaysNoPremium { get; set; }
        /// <summary>The channel it happened in, when the source says (SSN's sourceName). SSN
        /// relays every Twitch chat open in the browser, not just the streamer's own.</summary>
        public string Channel { get; set; } = string.Empty;
        /// <summary>Which connection brought it in: "ssn", or empty for the direct Twitch and
        /// Restream connections (which only ever carry the streamer's own chat).</summary>
        public string Via { get; set; } = string.Empty;
        /// <summary>The source's own id for this message/event, if it gives one (Twitch "id"
        /// tag, SSN "id"). Lets a replayed event be recognised so it isn't paid twice.</summary>
        public string SourceId { get; set; } = string.Empty;

        /// <summary>The platform's own id for a chat line (the same through every connection and
        /// after a page reload), when the source passes it on. Empty otherwise.</summary>
        public string PlatformId { get; set; } = string.Empty;

        /// <summary>A Super Chat's worth in US dollars. 0 for anything else.</summary>
        public double DonationUsd { get; set; }

        /// <summary>Twitch bits cheered. 0 for anything else.</summary>
        public int Bits { get; set; }

        /// <summary>The sender is the broadcaster or a moderator, as far as the source can tell.</summary>
        public bool IsMod { get; set; }

        public bool IsEvent => EventKind != ChatEventKind.Chat;

        /// <summary>Plain-text form (emotes flattened to their alt/name) for matching and logging.</summary>
        public string Text => string.Concat(Segments.Select(s => s.Text));
    }
}
