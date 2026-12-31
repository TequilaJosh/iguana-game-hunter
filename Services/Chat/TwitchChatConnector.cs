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
    /// Reads Twitch chat over IRC-WebSocket: anonymously, or as the signed-in streamer, who can send too.
    /// </summary>
    public sealed class TwitchChatConnector : IChatConnector
    {
        internal static string Endpoint = "wss://irc-ws.chat.twitch.tv:443";   // replaced in tests

        public string Name => "Twitch";
        public bool IsConnected { get; private set; }

        public event Action<ChatMessage>? MessageReceived;
        public event Action<string>? StatusChanged;

        private ClientWebSocket? _ws;
        private CancellationTokenSource? _cts;
        private string _channel = string.Empty;
        private readonly Random _rng = new();
        private volatile bool _canSend;
        private string? _refused;      // a token Twitch's chat turned down
        private int _refusals;

        private readonly TwitchFollows _follows = new();
        /// <summary>Follows come straight from Twitch right now.</summary>
        public bool ReadsFollows => IsConnected && _follows.IsReading;

        /// <summary>Connected as the signed-in streamer, so messages can be sent.</summary>
        public bool CanSend => _canSend && IsConnected;

        /// <summary>Send to the joined channel. False if not signed in, or it didn't go out.</summary>
        public async Task<bool> SendMessageAsync(string text)
        {
            // One line, whatever a viewer's name or a song title had in it: a line break would be
            // the start of another command to Twitch.
            var line = OneLine(text);
            var ws = _ws; var cts = _cts;
            if (!CanSend || line.Length == 0 || ws == null || cts == null) return false;
            try { await SendAsync(ws, $"PRIVMSG #{_channel} :{line}", cts.Token); return true; }
            catch { return false; }
        }

        internal static string OneLine(string? text)
        {
            var sb = new StringBuilder();
            foreach (var c in text ?? string.Empty) sb.Append(char.IsControl(c) ? ' ' : c);
            var s = sb.ToString().Trim();
            if (s.Length <= 500) return s;   // Twitch's limit
            return s[..(char.IsHighSurrogate(s[498]) ? 498 : 499)] + "…";
        }

        public async Task ConnectAsync(string channel)
        {
            await DisconnectAsync();

            _channel = (channel ?? string.Empty).Trim().TrimStart('#').ToLowerInvariant();
            if (string.IsNullOrEmpty(_channel))
            {
                StatusChanged?.Invoke("Enter a channel");
                return;
            }

            _refused = null; _refusals = 0;
            _cts = new CancellationTokenSource();
            _ = RunLoop(_cts.Token);
            _ = _follows.RunAsync(_channel, Follow, _cts.Token);
        }

        private void Follow(ChatMessage m)
        {
            SocialStreamConnector.EventDebug(new Newtonsoft.Json.Linq.JObject { ["direct"] = "twitch", ["user"] = m.User }, m.EventKind, m.EventText);
            MessageReceived?.Invoke(m);
        }

        // Twitch closes long connections now and then (it asks clients to come back), and the
        // internet drops: keep coming back until the streamer disconnects.
        private async Task RunLoop(CancellationToken ct)
        {
            var wait = FirstRetry;
            while (!ct.IsCancellationRequested)
            {
                var ws = new ClientWebSocket();
                try
                {
                    Say(ct, "Connecting…");
                    await ws.ConnectAsync(new Uri(Endpoint), ct);
                    await SendAsync(ws, "CAP REQ :twitch.tv/tags twitch.tv/commands", ct);
                    var me = await SignedInAsync();
                    await SendAsync(ws, me == null ? "PASS SCHMOOPIIE" : "PASS oauth:" + me.AccessToken, ct);
                    await SendAsync(ws, me == null ? $"NICK justinfan{_rng.Next(10000, 99999)}" : "NICK " + me.Login.ToLowerInvariant(), ct);
                    await SendAsync(ws, $"JOIN #{_channel}", ct);
                    if (ct.IsCancellationRequested) break;

                    _ws = ws;
                    IsConnected = true;
                    wait = FirstRetry;
                    Say(ct, $"Connected — #{_channel}");
                    await ReceiveLoop(ws, me, ct);
                }
                catch (OperationCanceledException) { }
                catch (Exception ex) { Say(ct, "Reconnecting… " + ex.Message); }
                finally
                {
                    if (Current(ct)) { IsConnected = false; _canSend = false; }
                    ws.Dispose();
                }

                if (ct.IsCancellationRequested) break;
                Say(ct, "Reconnecting…");
                try { await Task.Delay(wait, ct); } catch (OperationCanceledException) { break; }
                wait = TimeSpan.FromSeconds(Math.Min(30, wait.TotalSeconds * 2));
            }
            Say(ct, "Disconnected");
        }

        private static readonly TimeSpan FirstRetry = TimeSpan.FromSeconds(2);

        // Connecting again starts a new loop while the old one winds down: only the newest may say
        // what state the connection is in.
        private bool Current(CancellationToken ct) => _cts is { } c && c.Token == ct;
        private void Say(CancellationToken ct, string status) { if (Current(ct)) StatusChanged?.Invoke(status); }

        // The sign-in to connect with, or null to read anonymously. A token Twitch turned down is
        // renewed once; if the new one is turned down too, chat is still read without it.
        private async Task<TwitchAuthService.SignIn?> SignedInAsync()
        {
            if (_refusals > 1 || TwitchAuthService.Current is not { Lapsed: false, CanChat: true }) return null;
            var (state, s) = await TwitchAuthService.GetTokenAsync(rejected: _refused);
            return state == TwitchAuthService.TokenState.Ok && s is { CanChat: true } ? s : null;
        }

        // ClientWebSocket allows one send at a time: a PONG and a chat reply can meet.
        private readonly SemaphoreSlim _sending = new(1, 1);

        private async Task SendAsync(ClientWebSocket ws, string line, CancellationToken ct)
        {
            var bytes = Encoding.UTF8.GetBytes(line + "\r\n");
            await _sending.WaitAsync(ct);
            try { await ws.SendAsync(bytes, WebSocketMessageType.Text, true, ct); }
            finally { _sending.Release(); }
        }

        private async Task ReceiveLoop(ClientWebSocket ws, TwitchAuthService.SignIn? me, CancellationToken ct)
        {
            var buffer = new byte[8192];
            var text = new Utf8Text();
            var content = string.Empty;
            while (ws.State == WebSocketState.Open && !ct.IsCancellationRequested)
            {
                var result = await ws.ReceiveAsync(buffer, ct);
                if (result.MessageType == WebSocketMessageType.Close) break;

                text.Add(buffer, result.Count, result.EndOfMessage);
                content += text.Take();
                int nl;
                while ((nl = content.IndexOf("\r\n", StringComparison.Ordinal)) >= 0)
                {
                    var line = content[..nl];
                    content = content[(nl + 2)..];
                    if (line.StartsWith("PING", StringComparison.Ordinal)) { await SendAsync(ws, "PONG :tmi.twitch.tv", ct); continue; }
                    if (me != null && line.StartsWith(":tmi.twitch.tv ", StringComparison.Ordinal))
                    {
                        if (line.StartsWith(":tmi.twitch.tv 001 ", StringComparison.Ordinal))
                        {
                            _refused = null; _refusals = 0;
                            if (Current(ct)) _canSend = true;
                            Say(ct, $"Connected — #{_channel}, sending as {me.Login}" +
                                (me.CanSeeFollows || !string.Equals(me.Login, _channel, StringComparison.OrdinalIgnoreCase)
                                    ? "" : ". Log in again for follow alerts"));
                            continue;
                        }
                        if (line.Contains(" NOTICE * :", StringComparison.Ordinal) &&
                            (line.Contains("authentication failed", StringComparison.OrdinalIgnoreCase) ||
                             line.Contains("improperly formatted", StringComparison.OrdinalIgnoreCase)))
                        {
                            _refused = me.AccessToken; _refusals++;
                            return;   // round again: renewed, or anonymously
                        }
                    }
                    // One line that can't be handled costs that line, not the connection.
                    try { HandleLine(line); }
                    catch (Exception ex) when (ex is not OperationCanceledException)
                    { System.Diagnostics.Debug.WriteLine("[Twitch] line: " + ex.Message); }
                }
            }
        }

        private void HandleLine(string line)
        {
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

            string display = nick, color = string.Empty, emotes = string.Empty, gifs = string.Empty, badges = string.Empty, id = string.Empty;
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
                else if (k == "gifs") gifs = UnescapeTag(v);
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
                Segments = ChatText.ParseTwitch(message, emotes, gifs),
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
        /// Turn a Twitch USERNOTICE line into a Subscribe or Raid event (null if it's neither, or is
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

                case "raid":
                    if (T("msg-param-displayName").Length > 0) m.User = T("msg-param-displayName");
                    m.EventKind = ChatEventKind.Raid;
                    m.EventText = int.TryParse(T("msg-param-viewerCount"), out var viewers) && viewers > 0
                        ? $"raided with {viewers} viewer{(viewers == 1 ? "" : "s")}" : "raided";
                    return m;
            }
            return null;   // announcements, bits badges and the rest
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
            _canSend = false;
        }

        public void Dispose() => _ = DisconnectAsync();
    }
}
