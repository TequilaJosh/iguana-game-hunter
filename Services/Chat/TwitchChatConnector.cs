using System;
using System.Collections.Generic;
using System.Net.WebSockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using GameTracker.Models;

namespace GameTracker.Services.Chat
{
    /// <summary>
    /// Reads Twitch chat anonymously over IRC-WebSocket (no login required).
    /// </summary>
    public sealed class TwitchChatConnector : IChatConnector
    {
        private const string Endpoint = "wss://irc-ws.chat.twitch.tv:443";

        public string Name => "Twitch";
        public bool IsConnected { get; private set; }

        public event Action<ChatMessage>? MessageReceived;
        public event Action<string>? StatusChanged;

        private ClientWebSocket? _ws;
        private CancellationTokenSource? _cts;
        private string _channel = string.Empty;
        private readonly Random _rng = new();

        public async Task ConnectAsync(string channel)
        {
            await DisconnectAsync();

            _channel = (channel ?? string.Empty).Trim().TrimStart('#').ToLowerInvariant();
            if (string.IsNullOrEmpty(_channel))
            {
                StatusChanged?.Invoke("Enter a channel");
                return;
            }

            _cts = new CancellationTokenSource();
            _ws = new ClientWebSocket();
            try
            {
                StatusChanged?.Invoke("Connecting…");
                await _ws.ConnectAsync(new Uri(Endpoint), _cts.Token);

                await SendAsync("CAP REQ :twitch.tv/tags twitch.tv/commands");
                await SendAsync("PASS SCHMOOPIIE");
                await SendAsync($"NICK justinfan{_rng.Next(10000, 99999)}");
                await SendAsync($"JOIN #{_channel}");

                IsConnected = true;
                StatusChanged?.Invoke($"Connected — #{_channel}");
                _ = ReceiveLoop(_cts.Token);
            }
            catch (Exception ex)
            {
                IsConnected = false;
                StatusChanged?.Invoke("Error: " + ex.Message);
            }
        }

        private async Task SendAsync(string line)
        {
            if (_ws is null || _cts is null) return;
            var bytes = Encoding.UTF8.GetBytes(line + "\r\n");
            await _ws.SendAsync(bytes, WebSocketMessageType.Text, true, _cts.Token);
        }

        private async Task ReceiveLoop(CancellationToken ct)
        {
            var buffer = new byte[8192];
            var sb = new StringBuilder();
            try
            {
                while (_ws is { State: WebSocketState.Open } && !ct.IsCancellationRequested)
                {
                    var result = await _ws.ReceiveAsync(buffer, ct);
                    if (result.MessageType == WebSocketMessageType.Close) break;

                    sb.Append(Encoding.UTF8.GetString(buffer, 0, result.Count));
                    var content = sb.ToString();
                    int nl;
                    while ((nl = content.IndexOf("\r\n", StringComparison.Ordinal)) >= 0)
                    {
                        await HandleLine(content.Substring(0, nl));
                        content = content[(nl + 2)..];
                    }
                    sb.Clear();
                    sb.Append(content);
                }
            }
            catch (OperationCanceledException) { }
            catch (Exception ex) { StatusChanged?.Invoke("Disconnected: " + ex.Message); }

            IsConnected = false;
            StatusChanged?.Invoke("Disconnected");
        }

        private async Task HandleLine(string line)
        {
            if (line.StartsWith("PING", StringComparison.Ordinal))
            {
                await SendAsync("PONG :tmi.twitch.tv");
                return;
            }
            if (line.Contains(" USERNOTICE ", StringComparison.Ordinal))
            {
                var evt = ParseUserNotice(line, _packs, DateTime.UtcNow);
                if (evt != null) MessageReceived?.Invoke(evt);
                return;
            }
            if (!line.Contains("PRIVMSG", StringComparison.Ordinal)) return;

            // @tags :nick!nick@nick.tmi.twitch.tv PRIVMSG #channel :message text
            string tags = string.Empty;
            string rest = line;
            if (line.StartsWith("@", StringComparison.Ordinal))
            {
                int sp = line.IndexOf(' ');
                if (sp < 0) return;
                tags = line.Substring(1, sp - 1);
                rest = line[(sp + 1)..];
            }

            int privIdx = rest.IndexOf("PRIVMSG", StringComparison.Ordinal);
            int msgIdx = rest.IndexOf(" :", privIdx, StringComparison.Ordinal);
            if (msgIdx < 0) return;
            string message = rest[(msgIdx + 2)..].TrimEnd();

            string nick = string.Empty;
            if (rest.StartsWith(":", StringComparison.Ordinal))
            {
                int bang = rest.IndexOf('!');
                if (bang > 1) nick = rest.Substring(1, bang - 1);
            }

            string display = nick, color = string.Empty, emotes = string.Empty, badges = string.Empty, id = string.Empty;
            string room = string.Empty, sourceRoom = string.Empty;
            int bits = 0;
            foreach (var kv in tags.Split(';'))
            {
                int eq = kv.IndexOf('=');
                if (eq < 0) continue;
                var k = kv[..eq];
                var v = kv[(eq + 1)..];
                if (k == "display-name" && v.Length > 0) display = v;
                else if (k == "color" && v.Length > 0) color = v;
                else if (k == "emotes") emotes = v;
                else if (k == "badges") badges = v;
                else if (k == "id") id = v;
                else if (k == "bits") int.TryParse(v, out bits);
                else if (k == "room-id") room = v;
                else if (k == "source-room-id") sourceRoom = v;
            }

            if (message.Length == 0) return;
            MessageReceived?.Invoke(new ChatMessage
            {
                Platform = "twitch",
                User = display,
                Segments = ChatText.ParseTwitch(message, emotes),
                UserColor = color,
                Badges = ParseBadges(badges),
                IsMod = IsModBadges(badges),
                PlatformId = id,
                Channel = _channel,   // the one channel this connection joined
            });

            // A cheer is a chat line with bits on it: shown and read as chat above, then counted as
            // a gift. In a shared chat, one made in the other streamer's channel isn't ours.
            if (bits <= 0 || (sourceRoom.Length > 0 && sourceRoom != room)) return;
            MessageReceived?.Invoke(new ChatMessage
            {
                Platform = "twitch",
                User = nick.Equals("ananonymouscheerer", StringComparison.OrdinalIgnoreCase) ? string.Empty : display,
                Badges = ParseBadges(badges),
                EventKind = ChatEventKind.Gift,
                GiftName = "bits",
                CoinValue = bits,
                Bits = bits,
                EventText = $"cheered {bits} bits",
                SourceId = id,
                Channel = _channel,
            });
        }

        // ── Subs and gift subs (USERNOTICE) ─────────────────────────────────────
        // A mystery-gift pack ("X is gifting 5 subs") arrives as one submysterygift line and
        // then one subgift line per recipient. The pack line is the one that counts; the
        // recipient lines that follow it are dropped, so the gifter isn't paid twice and the
        // feed doesn't fill with fifty "gifted a sub to…" rows. Keyed by gifter login.
        private readonly Dictionary<string, (int Left, DateTime At)> _packs = new(StringComparer.OrdinalIgnoreCase);
        private static readonly TimeSpan PackWindow = TimeSpan.FromSeconds(90);

        /// <summary>
        /// Turn a Twitch USERNOTICE line into a Subscribe event (null if it isn't a sub, or is
        /// one recipient of a gift pack already counted). Public so the test suite can feed it
        /// real lines; <paramref name="packs"/> carries the pack state between calls.
        /// </summary>
        public static ChatMessage? ParseUserNotice(string line,
            Dictionary<string, (int Left, DateTime At)> packs, DateTime nowUtc)
        {
            if (string.IsNullOrEmpty(line) || line[0] != '@') return null;
            int sp = line.IndexOf(' ');
            if (sp < 0) return null;
            var tags = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var kv in line.Substring(1, sp - 1).Split(';'))
            {
                int eq = kv.IndexOf('=');
                if (eq > 0) tags[kv[..eq]] = UnescapeTag(kv[(eq + 1)..]);
            }
            string T(string k) => tags.TryGetValue(k, out var v) ? v : string.Empty;

            var id = T("msg-id");
            var login = T("login");
            var user = T("display-name").Length > 0 ? T("display-name") : login;
            int tier = TierOf(T("msg-param-sub-plan"));
            bool anon = id.StartsWith("anon", StringComparison.Ordinal) ||
                        string.Equals(login, "ananonymousgifter", StringComparison.OrdinalIgnoreCase);

            // Forget packs whose recipient lines never all turned up.
            foreach (var stale in new List<string>(packs.Keys))
                if (nowUtc - packs[stale].At > PackWindow) packs.Remove(stale);

            var m = new ChatMessage
            {
                Platform = "twitch",
                User = anon ? string.Empty : user,
                Badges = ParseBadges(T("badges")),
                EventKind = ChatEventKind.Subscribe,
                SubTier = tier,
                HasSubDetails = true,
                SourceId = T("id"),
            };
            string tierText = tier > 1 ? $" (Tier {tier})" : T("msg-param-sub-plan") == "Prime" ? " (Prime)" : "";

            switch (id)
            {
                case "sub":
                case "resub":
                    int months = int.TryParse(T("msg-param-cumulative-months"), out var mo) ? mo : 0;
                    m.EventText = id == "resub" && months > 1
                        ? $"resubscribed for {months} months{tierText}" : $"subscribed{tierText}";
                    return m;

                case "submysterygift":
                case "anonsubmysterygift":
                    int count = int.TryParse(T("msg-param-mass-gift-count"), out var c) && c > 0 ? c : 1;
                    if (!anon) packs[login.Length > 0 ? login : user] = (count, nowUtc);
                    m.GiftSubCount = count;
                    m.EventText = count == 1 ? $"gifted a sub{tierText}" : $"gifted {count} subs{tierText}";
                    return m;

                case "subgift":
                case "anonsubgift":
                    var key = login.Length > 0 ? login : user;
                    if (!anon && packs.TryGetValue(key, out var pack))
                    {
                        if (pack.Left <= 1) packs.Remove(key); else packs[key] = (pack.Left - 1, pack.At);
                        return null;   // one recipient of a pack already counted
                    }
                    if (anon && T("msg-param-community-gift-id").Length > 0) return null;
                    m.GiftSubCount = 1;
                    m.Recipient = T("msg-param-recipient-display-name");
                    m.EventText = m.Recipient.Length > 0
                        ? $"gifted a sub to {m.Recipient}{tierText}" : $"gifted a sub{tierText}";
                    return m;

                // Someone on a gifted (or Prime) sub starts paying for it themselves.
                case "giftpaidupgrade":
                case "anongiftpaidupgrade":
                case "primepaidupgrade":
                    if (m.SubTier == 0) m.SubTier = 1;
                    m.EventText = "continued their sub" + (m.SubTier > 1 ? $" (Tier {m.SubTier})" : "");
                    return m;
            }
            return null;   // raids, announcements, bits badges and the rest aren't subs
        }

        private static bool IsModBadges(string badges) =>
            badges.Contains("broadcaster/", StringComparison.Ordinal) ||
            badges.Contains("moderator/", StringComparison.Ordinal);

        private static int TierOf(string plan) => plan switch
        {
            "Prime" => 1,
            "1000" => 1,
            "2000" => 2,
            "3000" => 3,
            _ => 0,
        };

        // IRCv3 tag escapes: \s space, \: semicolon, \\ backslash.
        private static string UnescapeTag(string v)
        {
            if (v.IndexOf('\\') < 0) return v;
            var sb = new StringBuilder(v.Length);
            for (int i = 0; i < v.Length; i++)
            {
                if (v[i] != '\\' || i + 1 >= v.Length) { sb.Append(v[i]); continue; }
                char n = v[++i];
                sb.Append(n switch { 's' => ' ', ':' => ';', 'r' => '\r', 'n' => '\n', _ => n });
            }
            return sb.ToString();
        }

        // Twitch "badges" tag -> role labels. e.g. "broadcaster/1,subscriber/12,moderator/1".
        private static readonly Dictionary<string, (string label, string color)> BadgeMap =
            new(StringComparer.OrdinalIgnoreCase)
            {
                { "broadcaster", ("HOST",  "#e91916") },
                { "moderator",   ("MOD",   "#00ad03") },
                { "vip",         ("VIP",   "#e005b9") },
                { "subscriber",  ("SUB",   "#6441a5") },
                { "founder",     ("SUB",   "#6441a5") },
                { "staff",       ("STAFF", "#666666") },
                { "admin",       ("ADMIN", "#666666") },
                { "global_mod",  ("GMOD",  "#0c6f20") },
                { "partner",     ("✓",     "#9146FF") },
                { "turbo",       ("TURBO", "#6441a5") },
                { "premium",     ("PRIME", "#00a0d1") },
            };

        private static List<ChatBadge> ParseBadges(string badges)
        {
            var list = new List<ChatBadge>();
            if (string.IsNullOrEmpty(badges)) return list;
            foreach (var b in badges.Split(','))
            {
                var name = b.Split('/')[0];
                if (BadgeMap.TryGetValue(name, out var m))
                    list.Add(new ChatBadge { Label = m.label, Color = m.color });
                if (list.Count >= 3) break;
            }
            return list;
        }

        public async Task DisconnectAsync()
        {
            try { _cts?.Cancel(); } catch { }
            try
            {
                if (_ws is { State: WebSocketState.Open })
                    await _ws.CloseAsync(WebSocketCloseStatus.NormalClosure, string.Empty, CancellationToken.None);
            }
            catch { }
            _ws?.Dispose();
            _ws = null;
            IsConnected = false;
        }

        public void Dispose() => _ = DisconnectAsync();
    }
}
