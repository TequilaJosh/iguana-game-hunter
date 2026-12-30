using System;
using System.Net.WebSockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using GameTracker.Models;
using Newtonsoft.Json.Linq;

namespace GameTracker.Services.Chat
{
    /// <summary>
    /// Reads TikTok LIVE chat (and gifts/follows/subs) from the TikFinity desktop app's local
    /// Event API WebSocket (ws://127.0.0.1:21213). TikFinity does the hard part — connecting to
    /// TikTok and decoding events — and re-broadcasts everything locally, so this needs no
    /// username or signing key; TikFinity Desktop just has to be running on the same PC.
    /// </summary>
    public sealed class TikFinityConnector : IChatConnector
    {
        public string Name => "TikFinity";
        public bool IsConnected { get; private set; }
        /// <summary>TikFinity itself is answering, not just switched on here.</summary>
        public bool IsLive => _ws?.State == WebSocketState.Open;

        public event Action<ChatMessage>? MessageReceived;
        public event Action<string>? StatusChanged;

        private const string DefaultEndpoint = "ws://127.0.0.1:21213/";
        private ClientWebSocket? _ws;
        private CancellationTokenSource? _cts;
        private string _endpoint = DefaultEndpoint;

        public async Task ConnectAsync(string input)
        {
            await DisconnectAsync();
            // input is optional: a custom ws:// URL or just a port. Default to localhost:21213.
            _endpoint = ResolveEndpoint(input);
            _cts = new CancellationTokenSource();
            IsConnected = true;                 // "watcher active"; the loop keeps trying
            StatusChanged?.Invoke("Connecting to TikFinity…");
            _ = RunLoop(_cts.Token);
        }

        private static string ResolveEndpoint(string? input)
        {
            input = (input ?? string.Empty).Trim();
            if (input.Length == 0) return DefaultEndpoint;
            if (input.StartsWith("ws://", StringComparison.OrdinalIgnoreCase) ||
                input.StartsWith("wss://", StringComparison.OrdinalIgnoreCase)) return input;
            if (int.TryParse(input, out var port)) return $"ws://127.0.0.1:{port}/";
            return DefaultEndpoint;
        }

        private async Task RunLoop(CancellationToken ct)
        {
            while (!ct.IsCancellationRequested)
            {
                try
                {
                    _ws = new ClientWebSocket();
                    await _ws.ConnectAsync(new Uri(_endpoint), ct);
                    StatusChanged?.Invoke("Connected — TikFinity");
                    await ReceiveLoop(_ws, ct);
                }
                catch (OperationCanceledException) { return; }
                catch
                {
                    // TikFinity not running / not ready yet — retry quietly.
                    StatusChanged?.Invoke("Waiting for TikFinity (is it running?)…");
                }
                if (ct.IsCancellationRequested) return;
                try { await Task.Delay(TimeSpan.FromSeconds(4), ct); } catch { return; }
            }
        }

        private async Task ReceiveLoop(ClientWebSocket ws, CancellationToken ct)
        {
            var buffer = new byte[16384];
            var sb = new StringBuilder();
            while (ws.State == WebSocketState.Open && !ct.IsCancellationRequested)
            {
                WebSocketReceiveResult r;
                try { r = await ws.ReceiveAsync(buffer, ct); }
                catch { break; }
                if (r.MessageType == WebSocketMessageType.Close) break;
                sb.Append(Encoding.UTF8.GetString(buffer, 0, r.Count));
                if (!r.EndOfMessage) continue;
                var msg = sb.ToString(); sb.Clear();
                try { Handle(msg); } catch { /* skip malformed frame */ }
            }
        }

        private void Handle(string msg)
        {
            var o = JToken.Parse(msg) as JObject;
            var ev = (string?)o?["event"];
            var d = o?["data"] as JObject;
            if (ev == null || d == null) return;   // config handshake / non-event frame

            switch (ev)
            {
                case "chat":
                {
                    var m = Base(d, ChatEventKind.Chat);
                    var text = (string?)d["comment"] ?? string.Empty;
                    m.Segments.Add(ChatSegment.PlainText(text));
                    if (string.IsNullOrEmpty(text)) return;
                    MessageReceived?.Invoke(m);
                    break;
                }
                case "gift":
                {
                    // TikTok sends streak updates; only count a gift when the streak ends
                    // (or for non-streakable gifts). repeatEnd/giftType guard against double-counts.
                    bool streakable = (int?)d["giftType"] == 1;
                    bool repeatEnd = (bool?)d["repeatEnd"] ?? true;
                    if (streakable && !repeatEnd) return;
                    var m = Base(d, ChatEventKind.Gift);
                    m.GiftName = (string?)d["giftName"] ?? "gift";
                    m.Repeat = (int?)d["repeatCount"] ?? 1;
                    m.CoinValue = ((int?)d["diamondCount"] ?? 0) * Math.Max(1, m.Repeat);
                    m.EventText = $"sent {m.Repeat}× {m.GiftName}";
                    MessageReceived?.Invoke(m);
                    break;
                }
                case "subscribe":
                {
                    var m = Base(d, ChatEventKind.Subscribe);
                    m.EventText = "subscribed";
                    MessageReceived?.Invoke(m);
                    break;
                }
                case "social":
                {
                    // follow / share come through as "social" with a displayType hint.
                    var hint = ((string?)d["displayType"] ?? (string?)d["label"] ?? "").ToLowerInvariant();
                    var kind = hint.Contains("share") ? ChatEventKind.Share : ChatEventKind.Follow;
                    var m = Base(d, kind);
                    m.EventText = kind == ChatEventKind.Share ? "shared the stream" : "followed";
                    MessageReceived?.Invoke(m);
                    break;
                }
            }
        }

        // Build a ChatMessage with the common TikTok user fields filled in.
        private static ChatMessage Base(JObject d, ChatEventKind kind)
        {
            var user = (string?)d["nickname"];
            if (string.IsNullOrEmpty(user)) user = (string?)d["uniqueId"];
            var m = new ChatMessage
            {
                Platform = "tiktok",
                Via = "tikfinity",
                PlatformId = (string?)d["msgId"] ?? "",
                User = user ?? "",
                AvatarUrl = (string?)d["profilePictureUrl"] ?? "",
                EventKind = kind,
                At = DateTime.Now,
            };
            if ((bool?)d["isModerator"] == true) m.Badges.Add(new ChatBadge { Label = "MOD", Color = "#2e7d32" });
            if ((bool?)d["isSubscriber"] == true) m.Badges.Add(new ChatBadge { Label = "SUB", Color = "#c2185b" });
            return m;
        }

        public Task DisconnectAsync()
        {
            IsConnected = false;
            try { _cts?.Cancel(); } catch { }
            try { _ws?.Abort(); } catch { }
            try { _ws?.Dispose(); } catch { }
            _ws = null; _cts = null;
            return Task.CompletedTask;
        }

        public void Dispose() => _ = DisconnectAsync();
    }
}
