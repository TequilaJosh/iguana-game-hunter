using System;
using System.Collections.Generic;
using System.Net.Http;
using System.Net.WebSockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using GameTracker.Models;

namespace GameTracker.Services.Chat
{
    /// <summary>
    /// Reads merged chat from Social Stream Ninja via its WebSocket relay (channel 4).
    /// No login — just the session ID from your dock URL. Auto-reconnects on timeout.
    /// </summary>
    public sealed class SocialStreamConnector : IChatConnector
    {
        public string Name => "Social Stream Ninja";
        public bool IsConnected { get; private set; }

        public event Action<ChatMessage>? MessageReceived;
        public event Action<string>? StatusChanged;

        private CancellationTokenSource? _cts;
        private string _session = string.Empty;
        private volatile bool _want;

        // Outgoing messages primarily use SSN's stateless HTTP endpoint (routes to the
        // extension no matter how channels are wired). A WebSocket on the extension's
        // command channel (3) is kept as a fallback if HTTP transport is unavailable.
        private ClientWebSocket? _sendWs;
        private readonly SemaphoreSlim _sendLock = new(1, 1);
        private static readonly HttpClient _http = new() { Timeout = TimeSpan.FromSeconds(8) };

        public async Task ConnectAsync(string input)
        {
            await DisconnectAsync();
            _session = (input ?? string.Empty).Trim();
            if (string.IsNullOrEmpty(_session)) { StatusChanged?.Invoke("Enter your session ID"); return; }
            _want = true;
            _cts = new CancellationTokenSource();
            _ = RunLoop(_cts.Token);
        }

        private async Task RunLoop(CancellationToken ct)
        {
            while (_want && !ct.IsCancellationRequested)
            {
                ClientWebSocket? ws = null;
                try
                {
                    ws = new ClientWebSocket();
                    Say(ct, "Connecting…");
                    // Documented "read chat" method: join the session listening on channel 4.
                    // The URL alone subscribes us; no extra join frame is needed (and sending
                    // one without an "in" channel can drop the channel-4 subscription).
                    await ws.ConnectAsync(
                        new Uri($"wss://io.socialstream.ninja/join/{_session}/4"), ct);

                    if (ct.IsCancellationRequested) break;
                    IsConnected = true;
                    Say(ct, "Connected — waiting for chat");

                    var buffer = new byte[16384];
                    var text = new Utf8Text();
                    while (ws.State == WebSocketState.Open && !ct.IsCancellationRequested)
                    {
                        var result = await ws.ReceiveAsync(buffer, ct);
                        if (result.MessageType == WebSocketMessageType.Close) break;
                        text.Add(buffer, result.Count, result.EndOfMessage);
                        if (result.EndOfMessage) HandlePayload(text.Take());
                    }
                }
                catch (OperationCanceledException) { }
                catch (Exception ex) { Say(ct, "Reconnecting… " + ex.Message); }
                finally
                {
                    if (Current(ct)) IsConnected = false;
                    try { ws?.Dispose(); } catch { }
                }

                if (_want && !ct.IsCancellationRequested)
                {
                    Say(ct, "Reconnecting…");
                    try { await Task.Delay(1500, ct); } catch { }
                }
            }
            Say(ct, "Disconnected");
        }

        // Connecting again starts a new loop while the old one is still winding down. Only the
        // newest may say what state the connection is in, or the old one's goodbye shows a live
        // connection as "Disconnected".
        private bool Current(CancellationToken ct) => _cts is { } c && c.Token == ct;
        private void Say(CancellationToken ct, string status) { if (Current(ct)) StatusChanged?.Invoke(status); }

        private void HandlePayload(string text)
        {
            try
            {
                var token = JToken.Parse(text);
                if (token is JArray arr)
                    foreach (var t in arr) Emit(t as JObject);
                else
                    Emit(token as JObject);
            }
            catch { /* ignore non-JSON keepalives */ }
        }

        private void Emit(JObject? o)
        {
            if (o == null) return;
            // The chat object is usually top-level, but may be wrapped.
            var msg = o["chatmessage"] != null ? o
                    : (o["contents"] as JObject) ?? (o["message"] as JObject) ?? o;
            if (msg == null) return;

            var name = ChatText.Plain((string?)msg["chatname"]);
            var segments = ChatText.WithImage(ChatText.Parse((string?)msg["chatmessage"]), Str(msg, "contentimg"));

            // Twitch subs and gift subs first: SSN names a gift pack "giftpurchase" or
            // "subscription_gift", and the gift check below would take it for a TikTok-style
            // gift worth nothing.
            List<TwitchSub>? subs;
            lock (_gifts) subs = _gifts.Feed(msg, name, ChatText.Plain((string?)msg["chatmessage"]), DateTime.UtcNow);
            if (subs != null)
            {
                EventDebug(msg, ChatEventKind.Subscribe, subs.Count == 0 ? "waits for its pack line" : string.Join("; ", subs.ConvertAll(Describe)));
                foreach (var s in subs) if (!s.Drop) RaiseSub(s);
                if (subs.Count == 0) _giftTimer ??= new Timer(_ => FlushGifts(false), null, 1000, 1000);
                return;
            }

            // Kick subs, YouTube memberships and Super Chats, for the same reason.
            SupportEvent? support;
            lock (_support) support = _support.Feed(msg, name, ChatText.Plain((string?)msg["chatmessage"]), DateTime.UtcNow);
            if (support != null)
            {
                var kind = support.Usd > 0 ? ChatEventKind.Gift : ChatEventKind.Subscribe;
                EventDebug(msg, kind, support.Drop ? "dropped" : support.Text);
                if (support.Drop) return;
                var stable = SupportEvents.MessageId(msg);
                MessageReceived?.Invoke(new ChatMessage
                {
                    Platform = ((string?)msg["type"] ?? "social").ToLowerInvariant(),
                    User = support.User,
                    Segments = segments,
                    UserColor = (string?)msg["nameColor"] ?? string.Empty,
                    AvatarUrl = (string?)msg["chatimg"] ?? string.Empty,
                    Badges = ParseBadges(msg["chatbadges"]),
                    // The platform's id survives a page reload, so the same support is never paid twice.
                    SourceId = stable.Length > 0 ? stable : Str(msg, "id") ?? string.Empty,
                    Channel = Str(msg, "sourceName") ?? string.Empty,
                    Via = "ssn",
                    EventKind = kind,
                    GiftSubCount = support.Gifts,
                    Recipient = support.Recipient,
                    GiftName = support.Usd > 0 ? $"a {support.Amount} Super Chat" : string.Empty,
                    DonationUsd = support.Usd,
                    // Gift alert tiers go by whole dollars, as they always have for Super Chats.
                    CoinValue = support.Usd > 0 ? (int)Math.Clamp(Math.Round(support.Usd), 1, 1_000_000) : 0,
                    EventText = support.Text,
                });
                return;
            }

            // Classify gifts / follows / subs / likes / shares before the chat-only early-return,
            // so event frames (which often carry no chatmessage) still come through.
            var evt = Classify(msg, name, ChatText.Plain((string?)msg["chatmessage"]));

            if (evt.Kind == ChatEventKind.Chat && string.IsNullOrWhiteSpace(name) && segments.Count == 0)
                return;

            int bits = evt.Kind == ChatEventKind.Gift ? BitsIn(msg) : 0;
            if (bits > 0 && name.Contains("anonymous", StringComparison.OrdinalIgnoreCase)) name = string.Empty;
            var platformId = SupportEvents.MessageId(msg);
            MessageReceived?.Invoke(new ChatMessage
            {
                Platform = ((string?)msg["type"] ?? "social").ToLowerInvariant(),
                User = name,
                Segments = segments,
                UserColor = (string?)msg["nameColor"] ?? string.Empty,
                AvatarUrl = (string?)msg["chatimg"] ?? string.Empty,   // SSN forwards the avatar
                Badges = ParseBadges(msg["chatbadges"]),
                IsMod = IsModFrame(msg),
                // The platform's id survives a page reload, so the same bits are never paid twice.
                SourceId = bits > 0 && platformId.Length > 0 ? platformId : Str(msg, "id") ?? string.Empty,
                PlatformId = platformId,
                EventKind = evt.Kind,
                GiftName = bits > 0 ? "bits" : evt.GiftName,
                CoinValue = bits > 0 ? bits : evt.Coins,
                Repeat = bits > 0 ? 1 : evt.Repeat,
                Bits = bits,
                EventText = bits > 0 ? $"cheered {bits} bits" : evt.Text,
                Channel = Str(msg, "sourceName") ?? string.Empty,
                Via = "ssn",
            });
        }

        /// <summary>Twitch bits in a frame: SSN puts them in hasDonation as "500 bits". 0 = none.</summary>
        public static int BitsIn(JObject msg)
        {
            if (!string.Equals(Str(msg, "type"), "twitch", StringComparison.OrdinalIgnoreCase)) return 0;
            var m = System.Text.RegularExpressions.Regex.Match(ChatText.Plain(Str(msg, "hasDonation")).Trim(),
                @"^(\d[\d,]*)\s*bits?$", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
            return m.Success ? DigitsIn(m.Value) : 0;
        }

        private readonly TwitchGifts _gifts = new();
        private readonly SupportEvents _support = new();
        private Timer? _giftTimer;

        private static string Describe(TwitchSub s) => s.Drop ? "dropped"
            : s.Pays && s.Gifts > 0 ? $"pays {(s.User.Length > 0 ? s.User : "nobody")} for {s.Gifts} gift(s), tier {Math.Max(1, s.Tier)}"
            : s.Gifts == 0 && s.Pays ? $"sub by {s.User}, tier {Math.Max(1, s.Tier)}" : "shown, pays nothing";

        private void FlushGifts(bool all)
        {
            List<TwitchSub> due;
            lock (_gifts) due = _gifts.Flush(DateTime.UtcNow, all);
            foreach (var s in due)
            {
                if (s.Frame != null) EventDebug(s.Frame, ChatEventKind.Subscribe, "no pack line came: " + Describe(s));
                RaiseSub(s);
            }
        }

        private void RaiseSub(TwitchSub sub)
        {
            var f = sub.Frame ?? new JObject();
            MessageReceived?.Invoke(new ChatMessage
            {
                Platform = "twitch",
                User = sub.User,
                Segments = ChatText.Parse((string?)f["chatmessage"]),
                UserColor = (string?)f["nameColor"] ?? string.Empty,
                AvatarUrl = (string?)f["chatimg"] ?? string.Empty,
                Badges = ParseBadges(f["chatbadges"]),
                SourceId = Str(f, "id") ?? string.Empty,
                Channel = Str(f, "sourceName") ?? string.Empty,
                Via = "ssn",
                EventKind = ChatEventKind.Subscribe,
                SubTier = sub.Tier,
                GiftSubCount = sub.Gifts,
                Recipient = sub.Recipient,
                PaysNoPremium = !sub.Pays,
                EventText = sub.Text,
            });
        }

        // ── Twitch subs and gift subs, as SSN relays them ──────────────────────────────
        // A gift pack is one "X is gifting 10 Tier 1 Subs to Y's community!" line and one
        // "X gifted a Tier 1 Sub to Z!" line per recipient, in either order: the recipient
        // lines often arrive first. The pack line pays the gifter for every sub, and its
        // recipient lines are not paid again. A recipient line with no pack line yet waits a
        // few seconds for one; if none comes it's paid as a gift of its own. A gift that really
        // is on its own says so ("They've given 5 Gift Subs in the channel!") and pays straight
        // away. Read from the Twitch API instead, SSN says "X has gifted 10 tier 1000 subs!"
        // with a total, and each recipient comes as a new subscriber marked isGift, which
        // pays nobody: the gifter is the one who paid.

        public sealed class TwitchSub
        {
            /// <summary>Not an event of its own: a recipient of a gift already counted, or a repeat.</summary>
            public bool Drop { get; init; }
            /// <summary>Who to pay: the subscriber, or the gifter. Empty for an anonymous gift.</summary>
            public string User { get; init; } = string.Empty;
            public int Tier { get; init; }
            /// <summary>Subs to pay the gifter for; 0 for someone's own sub.</summary>
            public int Gifts { get; init; }
            public string Recipient { get; init; } = string.Empty;
            public string Text { get; init; } = string.Empty;
            /// <summary>False for a gift line that pays nothing itself (a pack of unknown size,
            /// or one whose subs were already paid as they arrived).</summary>
            public bool Pays { get; init; } = true;
            /// <summary>The SSN frame it came from (name, badges, avatar, channel).</summary>
            public JObject? Frame { get; init; }
        }

        /// <summary>
        /// Twitch sub and gift-sub lines from SSN, turned into what to pay. Keeps the gift-pack
        /// state between lines; not thread-safe (the connector locks around it). Public so the
        /// test suite can feed it real lines and its own clock.
        /// </summary>
        public sealed class TwitchGifts
        {
            public static readonly TimeSpan PackWindow = TimeSpan.FromSeconds(90);
            // The same pack told twice (once from chat, once from the API) within this long is one pack.
            public static readonly TimeSpan SamePackWindow = TimeSpan.FromSeconds(20);
            // How long a recipient line waits for its pack line.
            public static readonly TimeSpan HoldFor = TimeSpan.FromSeconds(5);

            private sealed class Held { public string User = ""; public int Tier; public readonly List<string> To = new(); public DateTime At; public JObject? Frame; }

            private readonly Dictionary<string, (int Left, DateTime At)> _open = new(StringComparer.OrdinalIgnoreCase);
            private readonly Dictionary<string, (int Count, DateTime At)> _told = new(StringComparer.OrdinalIgnoreCase);
            private readonly Dictionary<string, (int Count, DateTime At)> _loose = new(StringComparer.OrdinalIgnoreCase);
            private readonly Dictionary<string, Held> _held = new(StringComparer.OrdinalIgnoreCase);

            public bool HasHeld => _held.Count > 0;

            private static readonly System.Text.RegularExpressions.RegexOptions I = System.Text.RegularExpressions.RegexOptions.IgnoreCase;
            // The name can run straight into "is gifting" ("tequilajoshis gifting 10 …"), and a
            // tier can run into the next number ("Tier 1159 / 1.6K"), so only its first digit counts.
            private static readonly System.Text.RegularExpressions.Regex PackLine = new(
                @"^\s*(?<g>.*?)\s*(?:is\s+gifting|has\s+gifted)\s+(?<n>\d[\d,]*)\s+(?:tier\s+(?<t>[1-3])\d*\s+)?subs?\b", I);
            private static readonly System.Text.RegularExpressions.Regex GiftLine = new(
                @"^\s*(?<g>.*?)\s*\bgifted\s+an?\s+(?:tier\s+(?<t>[1-3])\d*\s+)?sub(?:scription)?\b(?:\s+to\s+(?<r>[^\s!.,]+))?", I);
            private static readonly System.Text.RegularExpressions.Regex TierIn = new(@"\btier\s+(?<t>[1-3])", I);
            private static readonly System.Text.RegularExpressions.Regex OnItsOwn = new(
                @"\b(?:they'?ve\s+given|they\s+have\s+given|this\s+is\s+their\s+first)\b", I);
            private static readonly System.Text.RegularExpressions.Regex Subbed = new(@"\bsubscribed\b", I);
            private static readonly System.Text.RegularExpressions.Regex Resubbed = new(@"\bsubscribed\s+for\s+\d|\bmonths?\b", I);

            private static readonly HashSet<string> SubEvents = new(StringComparer.OrdinalIgnoreCase)
            {
                "subscription_gift", "giftpurchase", "subgift", "anonsubgift", "submysterygift", "anonsubmysterygift",
                "new_subscriber", "resub", "sub", "giftpaidupgrade", "anongiftpaidupgrade", "primepaidupgrade",
            };

            /// <summary>
            /// One SSN frame. Null: not a Twitch sub line (it goes through the ordinary event
            /// check). Empty: taken, with nothing to show yet (a recipient line waiting for its
            /// pack). Otherwise what to show and pay.
            /// </summary>
            public List<TwitchSub>? Feed(JObject msg, string name, string plain, DateTime nowUtc)
            {
                if (!string.Equals(Str(msg, "type"), "twitch", StringComparison.OrdinalIgnoreCase)) return null;
                var evt = msg["event"] is { Type: JTokenType.String } e ? ((string?)e ?? "").Trim() : string.Empty;
                plain = (plain ?? string.Empty).Trim();
                name = (name ?? string.Empty).Trim();
                var pack = PackLine.Match(plain);
                var gift = pack.Success ? System.Text.RegularExpressions.Match.Empty : GiftLine.Match(plain);
                bool known = SubEvents.Contains(evt);
                // A notice SSN only flagged as "an event" counts when its words say it's a sub.
                if (!known && !(IsTruthy(msg["event"]) && (pack.Success || gift.Success || Subbed.IsMatch(plain)))) return null;

                Expire(nowUtc);
                JObject? meta = msg["meta"] as JObject;
                int tier = TierOf(msg["tier"]) is int ft and > 0 ? ft
                         : meta != null && TierOf(meta["tier"]) is int mt and > 0 ? mt
                         : TierOf(pack.Success ? pack.Groups["t"].Value : gift.Success ? gift.Groups["t"].Value : TierIn.Match(plain).Groups["t"].Value);
                if (tier == 0 && plain.Contains("Prime", StringComparison.OrdinalIgnoreCase)) tier = 1;
                string tierText = tier > 1 ? $" (Tier {tier})" : "";
                List<TwitchSub> One(TwitchSub s) => new() { s };

                // A recipient's own "new subscriber" line for a gifted sub: the gift line pays the gifter.
                if (IsTruthy(msg["isGift"]) || (meta != null && IsTruthy(meta["isGift"])))
                    return One(new TwitchSub { Drop = true });

                bool upgrade = evt.Contains("paidupgrade", StringComparison.OrdinalIgnoreCase);
                bool isGift = (evt.Contains("gift", StringComparison.OrdinalIgnoreCase) && !upgrade) || pack.Success || gift.Success;
                if (!isGift)
                {
                    bool resub = evt.Equals("resub", StringComparison.OrdinalIgnoreCase) || Resubbed.IsMatch(plain);
                    return One(new TwitchSub
                    {
                        User = name, Frame = msg,
                        Tier = upgrade && tier == 0 ? 1 : tier,
                        Text = upgrade ? "continued their sub" + tierText : resub ? "resubscribed" + tierText : "subscribed" + tierText,
                    });
                }

                string gifter = name.Length > 0 ? name
                              : pack.Success ? pack.Groups["g"].Value.Trim() : gift.Success ? gift.Groups["g"].Value.Trim() : string.Empty;
                bool anon = evt.StartsWith("anon", StringComparison.OrdinalIgnoreCase) ||
                            gifter.Contains("anonymous", StringComparison.OrdinalIgnoreCase);
                if (anon) gifter = string.Empty;
                string key = gifter.Length > 0 ? gifter : "~anonymous";

                int count = FirstInt(msg, "total") ?? (meta != null ? FirstInt(meta, "total") : null) ?? 0;
                if (count <= 0 && pack.Success && int.TryParse(pack.Groups["n"].Value.Replace(",", ""), out var n)) count = n;
                string recipient = gift.Success ? gift.Groups["r"].Value.Trim() : string.Empty;

                if (count > 0)
                {
                    // The same pack again (chat and the API both told it): already counted.
                    if (_told.TryGetValue(key, out var seen) && seen.Count == count && nowUtc - seen.At <= SamePackWindow)
                        return One(new TwitchSub { Drop = true });
                    _told[key] = (count, nowUtc);
                    // Its recipient lines that came first are part of it, not gifts of their own.
                    int early = _held.Remove(key, out var h) ? h.To.Count : 0;
                    // Ones that waited too long were already paid as gifts of their own.
                    int paid = _loose.Remove(key, out var l) ? l.Count : 0;
                    int left = count - early - paid;
                    if (left > 0) _open[key] = (left, nowUtc); else _open.Remove(key);
                    int owed = Math.Max(0, count - paid);
                    return One(new TwitchSub
                    {
                        User = gifter, Tier = tier, Gifts = owed, Pays = owed > 0, Frame = msg,
                        Text = (count == 1 ? "gifted a sub" : $"gifted {count} subs") + tierText,
                    });
                }

                if (recipient.Length > 0)
                {
                    if (_open.TryGetValue(key, out var open) && open.Left > 0)
                    {
                        if (open.Left <= 1) _open.Remove(key); else _open[key] = (open.Left - 1, open.At);
                        return One(new TwitchSub { Drop = true });   // one recipient of a pack already counted
                    }
                    if (OnItsOwn.IsMatch(plain))
                    {
                        _told[key] = (1, nowUtc);
                        return One(new TwitchSub
                        {
                            User = gifter, Tier = tier, Gifts = 1, Recipient = recipient, Frame = msg,
                            Text = $"gifted a sub to {recipient}{tierText}",
                        });
                    }
                    if (!_held.TryGetValue(key, out var held))
                        _held[key] = held = new Held { User = gifter, Tier = tier, At = nowUtc, Frame = msg };
                    held.To.Add(recipient);
                    return new List<TwitchSub>();   // waits for its pack line
                }

                // "X gifted a sub" with no recipient and no count: a pack of unknown size. Shown,
                // but its recipients, which follow one line each, are what pays.
                return One(new TwitchSub { User = gifter, Tier = tier, Text = "is gifting subs" + tierText, Pays = false, Frame = msg });
            }

            /// <summary>Recipient lines whose pack line never came, paid as gifts of their own
            /// (all of them with <paramref name="all"/>, when the connection closes).</summary>
            public List<TwitchSub> Flush(DateTime nowUtc, bool all = false)
            {
                var due = new List<TwitchSub>();
                foreach (var key in new List<string>(_held.Keys))
                {
                    var h = _held[key];
                    if (!all && nowUtc - h.At < HoldFor) continue;
                    _held.Remove(key);
                    int n = h.To.Count;
                    _loose[key] = ((_loose.TryGetValue(key, out var l) ? l.Count : 0) + n, nowUtc);
                    string tierText = h.Tier > 1 ? $" (Tier {h.Tier})" : "";
                    due.Add(new TwitchSub
                    {
                        User = h.User, Tier = h.Tier, Gifts = n, Recipient = n == 1 ? h.To[0] : string.Empty, Frame = h.Frame,
                        Text = (n == 1 ? $"gifted a sub to {h.To[0]}" : $"gifted {n} subs") + tierText,
                    });
                }
                return due;
            }

            private void Expire(DateTime nowUtc)
            {
                foreach (var k in new List<string>(_open.Keys)) if (nowUtc - _open[k].At > PackWindow) _open.Remove(k);
                foreach (var k in new List<string>(_told.Keys)) if (nowUtc - _told[k].At > PackWindow) _told.Remove(k);
                foreach (var k in new List<string>(_loose.Keys)) if (nowUtc - _loose[k].At > PackWindow) _loose.Remove(k);
            }
        }

        // "1000"/"2000"/"3000" (Twitch's plan codes), 1-3, "Prime" → 1. 0 = unknown.
        private static int TierOf(JToken? t)
        {
            if (t == null || t.Type == JTokenType.Null) return 0;
            return TierOf(t.Type == JTokenType.String ? (string?)t ?? "" : t.ToString());
        }

        private static int TierOf(string s)
        {
            s = (s ?? string.Empty).Trim();
            if (s.Equals("prime", StringComparison.OrdinalIgnoreCase)) return 1;
            if (!int.TryParse(s, out var v) || v <= 0) return 0;
            if (v >= 1000) v /= 1000;
            return v is >= 1 and <= 3 ? v : 0;
        }

        private readonly record struct EventInfo(ChatEventKind Kind, string GiftName, int Coins, int Repeat, string Text);

        /// <summary>
        /// Best-effort classification of a Social Stream Ninja frame into a stream event.
        /// SSN merges every platform, so field names vary; we check the common ones and log
        /// anything event-like (raw) to help tune mappings against real data.
        /// </summary>
        private EventInfo Classify(JObject msg, string name, string plainMessage)
        {
            string donation = (Str(msg, "hasDonation") ?? Str(msg, "donation") ?? string.Empty).Trim();
            string membership = (Str(msg, "membership") ?? Str(msg, "subtitle") ?? string.Empty).Trim();
            string giftName = (Str(msg, "giftName") ?? Str(msg, "gift") ?? Str(msg, "donationType") ?? string.Empty).Trim();
            string evtRaw = (Str(msg, "event") ?? Str(msg, "eventType") ?? Str(msg, "type2") ?? string.Empty).Trim().ToLowerInvariant();
            bool eventFlag = IsTruthy(msg["event"]);
            int coins = FirstInt(msg, "coins", "diamonds", "amount", "value", "donationAmount", "valueNumeric", "priceInCoins", "repeatCount") ?? DigitsIn(donation);
            int repeat = FirstInt(msg, "repeatCount", "comboCount", "count") ?? 1;
            if (repeat < 1) repeat = 1;

            bool looksGift = !string.IsNullOrEmpty(giftName) || !string.IsNullOrEmpty(donation) || coins > 0
                             || evtRaw.Contains("gift") || evtRaw.Contains("dono") || evtRaw.Contains("super") || evtRaw.Contains("cheer") || evtRaw.Contains("bits");

            ChatEventKind kind = ChatEventKind.Chat;
            string text = string.Empty;

            var haystack = (evtRaw + " " + plainMessage + " " + membership).ToLowerInvariant();
            if (looksGift)
            {
                kind = ChatEventKind.Gift;
                if (string.IsNullOrEmpty(giftName)) giftName = GuessGiftName(plainMessage);
                text = giftName.Length > 0
                    ? (repeat > 1 ? $"sent {repeat}× {giftName}" : $"sent {giftName}") + (coins > 0 ? $" ({coins})" : "")
                    : (coins > 0 ? $"sent a gift worth {coins}" : "sent a gift");
            }
            // Only treat this as a non-gift event when there's a real event signal — NOT just a
            // `membership` field, which SSN may attach to ordinary messages from members/subscribers
            // (treating that as a sub would misclassify every member's chat line).
            else if (eventFlag || evtRaw.Length > 0)
            {
                if (haystack.Contains("follow")) { kind = ChatEventKind.Follow; text = "followed"; }
                else if (haystack.Contains("subscrib") || haystack.Contains("member")) { kind = ChatEventKind.Subscribe; text = "subscribed"; }
                else if (haystack.Contains("raid") || haystack.Contains("host")) { kind = ChatEventKind.Raid; text = "raided"; }
                else if (haystack.Contains("share")) { kind = ChatEventKind.Share; text = "shared the stream"; }
                else if (haystack.Contains("like")) { kind = ChatEventKind.Like; text = "liked the stream"; }
            }

            // Log real events for tuning — but not high-frequency likes (they'd flood the log).
            if (kind != ChatEventKind.Chat && kind != ChatEventKind.Like) EventDebug(msg, kind);
            return new EventInfo(kind, giftName, Math.Max(0, coins), repeat, text);
        }

        private static string GuessGiftName(string plain)
        {
            plain = (plain ?? string.Empty).Trim();
            if (plain.Length == 0) return string.Empty;
            // Strip common lead-ins ("sent", "gifted", emoji) and take the first few words.
            var t = System.Text.RegularExpressions.Regex.Replace(plain, @"^(sent|gifted|donated)\s+", "", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
            return t.Length > 40 ? t[..40] : t;
        }

        private static string? Str(JObject o, string key)
        {
            var t = o[key];
            return t == null || t.Type == JTokenType.Null ? null : (string?)t;
        }

        private static int? FirstInt(JObject o, params string[] keys)
        {
            foreach (var k in keys)
            {
                var t = o[k];
                if (t == null || t.Type == JTokenType.Null) continue;
                if (t.Type == JTokenType.Integer) return (int)t;
                if (t.Type == JTokenType.Float) return (int)(double)t;
                if (t.Type == JTokenType.String)
                {
                    var d = DigitsIn((string?)t ?? string.Empty);
                    if (d > 0) return d;
                }
            }
            return null;
        }

        private static int DigitsIn(string s)
        {
            var m = System.Text.RegularExpressions.Regex.Match(s ?? string.Empty, @"\d[\d,]*");
            return m.Success && int.TryParse(m.Value.Replace(",", ""), out var n) ? n : 0;
        }

        // Role flags SSN may put on a message. Only a real true counts: a string field that
        // happens to share one of these names must not hand a viewer mod powers.
        private static bool IsModFrame(JObject msg)
        {
            foreach (var k in new[] { "mod", "moderator", "isModerator", "host", "isHost", "admin", "broadcaster", "owner" })
                if (msg[k] is { Type: JTokenType.Boolean } t && (bool)t) return true;
            return false;
        }

        private static bool IsTruthy(JToken? t)
        {
            if (t == null) return false;
            return t.Type switch
            {
                JTokenType.Boolean => (bool)t,
                JTokenType.Integer => (int)t != 0,
                JTokenType.String => !string.IsNullOrWhiteSpace((string?)t) && !string.Equals((string?)t, "false", StringComparison.OrdinalIgnoreCase) && (string?)t != "0",
                _ => false,
            };
        }

        // Append raw event JSON to a capped debug log so real gift/follow/sub shapes can be verified.
        private static readonly object _dbgLock = new();
        internal static void EventDebug(JObject msg, ChatEventKind kind, string? note = null)
        {
            try
            {
                var dir = System.IO.Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "LazerGuanas Game Hunter");
                System.IO.Directory.CreateDirectory(dir);
                var path = System.IO.Path.Combine(dir, "events-debug.log");
                lock (_dbgLock)
                {
                    try { if (new System.IO.FileInfo(path).Exists && new System.IO.FileInfo(path).Length > 256_000) System.IO.File.Delete(path); }
                    catch { }
                    System.IO.File.AppendAllText(path, $"{DateTime.Now:HH:mm:ss} [{kind}{(note != null ? ": " + note : "")}] {msg.ToString(Newtonsoft.Json.Formatting.None)}{Environment.NewLine}");
                }
            }
            catch { /* diagnostics only — never disrupt chat */ }
        }

        // SSN "chatbadges": an array of image URLs (strings) or objects with a url field.
        private static List<ChatBadge> ParseBadges(JToken? badges)
        {
            var list = new List<ChatBadge>();
            if (badges is not JArray arr) return list;
            foreach (var b in arr)
            {
                string url = b.Type == JTokenType.String
                    ? (string?)b ?? string.Empty
                    : (string?)b["url"] ?? (string?)b["src"] ?? string.Empty;
                if (url.StartsWith("http", StringComparison.OrdinalIgnoreCase))
                    list.Add(new ChatBadge { Url = url });
                if (list.Count >= 3) break;
            }
            return list;
        }

        /// <summary>
        /// Send a chat message out through Social Stream Ninja: the SSN extension posts it
        /// into the connected platforms' chat boxes using the streamer's own logins.
        /// <paramref name="target"/> limits it to one platform (e.g. "twitch"); null/empty = all.
        /// Returns false if it couldn't be sent.
        /// </summary>
        public async Task<bool> SendChatAsync(string message, string? target = null)
        {
            message = (message ?? string.Empty).Trim();
            if (message.Length == 0 || string.IsNullOrEmpty(_session)) return false;

            // "null" is SSN's placeholder for "all platforms".
            var tgt = string.IsNullOrWhiteSpace(target) || target == "*"
                ? "null" : target.Trim().ToLowerInvariant();

            // Primary: the documented stateless HTTP endpoint
            //   https://io.socialstream.ninja/SESSION/sendEncodedChat/TARGET/URLENCODED
            // The relay hands this straight to the extension, so it doesn't depend on
            // which WebSocket channel the extension happens to be listening on. The
            // response body reports delivery: "failed" means the relay had no listener
            // (extension not running) — report that honestly rather than a false success.
            try
            {
                var url = $"https://io.socialstream.ninja/{Uri.EscapeDataString(_session)}" +
                          $"/sendEncodedChat/{tgt}/{Uri.EscapeDataString(message)}";
                using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(8));
                var resp = await _http.GetAsync(url, cts.Token);
                if (resp.IsSuccessStatusCode)
                {
                    var body = (await resp.Content.ReadAsStringAsync()).Trim();
                    return !(body.StartsWith("failed", StringComparison.OrdinalIgnoreCase)
                          || body.StartsWith("error", StringComparison.OrdinalIgnoreCase));
                }
                // Non-2xx: fall through to the WebSocket path.
            }
            catch { /* HTTP transport unavailable — fall through to the WebSocket path. */ }

            // Fallback: WebSocket command on channel 3 (where the extension picks up
            // commands). The old code joined the default channel, which the extension
            // does not read sendChat from — that's why sends silently did nothing.
            await _sendLock.WaitAsync();
            try
            {
                if (_sendWs is not { State: WebSocketState.Open })
                {
                    try { _sendWs?.Dispose(); } catch { }
                    _sendWs = new ClientWebSocket();
                    using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(6));
                    // /join/SESSION/IN/OUT — send OUT on channel 3.
                    await _sendWs.ConnectAsync(
                        new Uri($"wss://io.socialstream.ninja/join/{_session}/1/3"), cts.Token);
                }

                var payload = tgt == "null"
                    ? Newtonsoft.Json.JsonConvert.SerializeObject(
                          new { action = "sendChat", value = message })
                    : Newtonsoft.Json.JsonConvert.SerializeObject(
                          new { action = "sendChat", value = message, target = tgt });
                using var sendCts = new CancellationTokenSource(TimeSpan.FromSeconds(6));
                await _sendWs.SendAsync(Encoding.UTF8.GetBytes(payload),
                    WebSocketMessageType.Text, true, sendCts.Token);
                return true;
            }
            catch
            {
                try { _sendWs?.Dispose(); } catch { }
                _sendWs = null;
                return false;
            }
            finally
            {
                _sendLock.Release();
            }
        }

        public Task DisconnectAsync()
        {
            _want = false;
            try { _giftTimer?.Dispose(); } catch { }
            _giftTimer = null;
            FlushGifts(true);   // gifts still waiting for a pack line are paid, not lost
            try { _cts?.Cancel(); } catch { }
            try { _sendWs?.Dispose(); } catch { }
            _sendWs = null;
            IsConnected = false;
            return Task.CompletedTask;
        }

        public void Dispose() => _ = DisconnectAsync();
    }
}
