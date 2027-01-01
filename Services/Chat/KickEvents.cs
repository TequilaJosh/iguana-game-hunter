using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;
using GameTracker.Models;
using Newtonsoft.Json.Linq;

namespace GameTracker.Services.Chat
{
    /// <summary>Turns what Kick sends (chat, follows, subs, gifted subs, KICKs) into chat messages and events.</summary>
    public static class KickEvents
    {
        public const string Chat = "chat.message.sent", Followed = "channel.followed", NewSub = "channel.subscription.new",
                            Renewed = "channel.subscription.renewal", GiftedSubs = "channel.subscription.gifts", Kicks = "kicks.gifted";

        /// <summary>The Kick event an SSN event of this kind would be a second copy of.</summary>
        public static bool Covers(ICollection<string> on, ChatEventKind kind) => kind switch
        {
            ChatEventKind.Follow => on.Contains(Followed),
            ChatEventKind.Subscribe => on.Contains(NewSub) && on.Contains(Renewed) && on.Contains(GiftedSubs),
            ChatEventKind.Gift => on.Contains(Kicks),
            _ => false,
        };

        private static readonly Regex Emote = new(@"\[emote:(\d+):([^\]]*)\]", RegexOptions.Compiled);

        /// <summary>Null: nothing to show.</summary>
        public static ChatMessage? Read(string type, string id, JObject d)
        {
            var m = new ChatMessage { Platform = "kick", Via = "kick", SourceId = id, PlatformId = id, At = DateTime.Now };
            switch (type)
            {
                case Chat:
                {
                    var from = d["sender"] as JObject;
                    m.User = Str(from?["username"]);
                    var text = Str(d["content"]);
                    if (m.User.Length == 0 || text.Length == 0) return null;
                    if (Str(d["message_id"]) is { Length: > 0 } mid) m.SourceId = m.PlatformId = mid;
                    m.AvatarUrl = Str(from?["profile_picture"]);
                    var who = from?["identity"] as JObject;
                    var color = Str(who?["username_color"]);
                    if (Regex.IsMatch(color, "^#[0-9a-fA-F]{6}$")) m.UserColor = color;
                    foreach (var b in who?["badges"] as JArray ?? new JArray())
                    {
                        var kind = Str(b["type"]).ToLowerInvariant();
                        if (kind is "broadcaster" or "moderator") m.IsMod = true;
                        (string label, string paint)? show = kind switch
                        {
                            "broadcaster" => ("HOST", "#c2185b"), "moderator" => ("MOD", "#00ad03"), "vip" => ("VIP", "#e005b9"),
                            "og" => ("OG", "#00838f"), "founder" => ("FOUNDER", "#b8860b"), "subscriber" => ("SUB", "#5a3ea6"), _ => null,
                        };
                        if (show is { } s) m.Badges.Add(new ChatBadge { Label = s.label, Color = s.paint });
                    }
                    int at = 0;
                    foreach (Match e in Emote.Matches(text))
                    {
                        if (e.Index > at) m.Segments.Add(ChatSegment.PlainText(text[at..e.Index]));
                        m.Segments.Add(ChatSegment.Emote($"https://files.kick.com/emotes/{e.Groups[1].Value}/fullsize", e.Groups[2].Value));
                        at = e.Index + e.Length;
                    }
                    if (at < text.Length) m.Segments.Add(ChatSegment.PlainText(text[at..]));
                    return m;
                }
                case Followed:
                    m.EventKind = ChatEventKind.Follow;
                    m.User = Str(d["follower"]?["username"]);
                    m.EventText = "followed";
                    return m.User.Length > 0 ? m : null;

                case NewSub or Renewed:
                {
                    m.EventKind = ChatEventKind.Subscribe;
                    m.HasSubDetails = true;
                    m.User = Str(d["subscriber"]?["username"]);
                    int months = Int(d["duration"]);
                    m.EventText = type == NewSub ? "subscribed" : months > 1 ? $"resubscribed for {months} months" : "resubscribed";
                    return m.User.Length > 0 ? m : null;
                }
                case GiftedSubs:
                {
                    var to = Giftees(d);
                    m.EventKind = ChatEventKind.Subscribe;
                    m.HasSubDetails = true;
                    m.User = (bool?)d["gifter"]?["is_anonymous"] == true ? "" : Str(d["gifter"]?["username"]);
                    m.GiftSubCount = Math.Max(1, to.Count);
                    m.Recipient = to.Count == 1 ? to[0] : "";
                    m.EventText = m.GiftSubCount == 1 ? "gifted a sub" + (m.Recipient.Length > 0 ? " to " + m.Recipient : "") : $"gifted {m.GiftSubCount} subs";
                    return m;
                }
                case Kicks:
                {
                    m.EventKind = ChatEventKind.Gift;
                    m.User = Str(d["sender"]?["username"]);
                    m.CoinValue = Int(d["gift"]?["amount"]);
                    var name = Str(d["gift"]?["name"]);
                    m.GiftName = name.Length > 0 ? name : "KICKs";
                    m.EventText = $"sent {m.GiftName}";
                    return m.CoinValue > 0 ? m : null;
                }
                default: return null;
            }
        }

        public static List<string> Giftees(JObject d) =>
            (d["giftees"] as JArray ?? new JArray()).Select(g => Str(g["username"])).Where(n => n.Length > 0).ToList();

        private static string Str(JToken? t) => t is JValue { Value: not null } v ? Convert.ToString(v.Value, CultureInfo.InvariantCulture)!.Trim() : "";
        private static int Int(JToken? t) => int.TryParse(Str(t), NumberStyles.Integer, CultureInfo.InvariantCulture, out var n) ? n : 0;
    }
}
