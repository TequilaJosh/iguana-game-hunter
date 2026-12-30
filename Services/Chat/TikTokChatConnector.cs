using System;
using System.Threading;
using System.Threading.Tasks;
using GameTracker.Models;
using TikTokLiveSharp.Client;
using TikChat = TikTokLiveSharp.Events.Chat;

namespace GameTracker.Services.Chat
{
    /// <summary>
    /// Reads a TikTok LIVE stream's chat with only the streamer's @username, via the
    /// TikTokLiveSharp client. TikTok's live socket is signed, so a (free) Euler Stream
    /// signing key is used when provided (set <see cref="SignApiKey"/> first) — without one
    /// the shared public signer is heavily rate-limited and often can't connect. This is an
    /// unofficial path and can break when TikTok changes; it degrades to a status, not a crash.
    /// </summary>
    public sealed class TikTokChatConnector : IChatConnector
    {
        public string Name => "TikTok";
        public bool IsConnected { get; private set; }

        /// <summary>Euler Stream signing API key (optional but strongly recommended).</summary>
        public string SignApiKey { get; set; } = string.Empty;

        public event Action<ChatMessage>? MessageReceived;
        public event Action<string>? StatusChanged;

        private TikTokLiveClient? _client;
        private CancellationTokenSource? _cts;

        public async Task ConnectAsync(string input)
        {
            await DisconnectAsync();

            var user = (input ?? string.Empty).Trim().TrimStart('@');
            if (user.Length == 0) { StatusChanged?.Invoke("Enter a username"); return; }

            try
            {
                _cts = new CancellationTokenSource();
                // The streamer's own key has its own allowance; the one built in is shared by everyone.
                var key = !string.IsNullOrWhiteSpace(SignApiKey) ? SignApiKey.Trim()
                        : ChatKeys.TikTokSignKey.Length > 0 ? ChatKeys.TikTokSignKey : null;
                var client = _client = new TikTokLiveClient(uniqueID: user, signingServerApiKey: key);
                // A client that has been replaced or stopped has no say any more.
                void Say(string status) { if (ReferenceEquals(_client, client)) StatusChanged?.Invoke(status); }

                // IsConnected tracks "watcher active" (the toggle), not the socket's momentary
                // state: it keeps reconnecting, so a brief drop shouldn't flip it.
                IsConnected = true;
                client.OnConnected += (_, _) => Say("Connected — @" + user);
                client.OnDisconnected += (_, _) => Say("Reconnecting…");
                client.OnLiveEnded += (_, _) => Say("Stream ended — waiting…");
                client.OnChatMessage += (_, chat) => { if (ReferenceEquals(_client, client)) Emit(chat); };
                client.OnException += (_, ex) => Say(Explain(ex, user));

                StatusChanged?.Invoke("Connecting…");
                // retryConnection: keeps trying / waits for the streamer to go live.
                _ = client.Start(_cts.Token, ex => Say(Explain(ex, user)), true);
            }
            catch (Exception ex)
            {
                IsConnected = false;
                StatusChanged?.Invoke("Error: " + ex.Message);
            }
        }

        // The library blames the country for any page without a live room, a mistyped name included.
        private static string Explain(Exception ex, string user) =>
            ex.Message.Contains("RoomId", StringComparison.OrdinalIgnoreCase)
                ? $"⚠ No live stream found for @{user}. Check the name, and connect once you're live"
                : "⚠ TikTok: " + ex.Message;

        private void Emit(TikChat chat)
        {
            try
            {
                var user = chat?.Sender?.NickName;
                if (string.IsNullOrEmpty(user)) user = chat?.Sender?.UniqueId;
                var text = chat?.Message ?? string.Empty;
                if (string.IsNullOrEmpty(user)) return;

                var m = new ChatMessage { Platform = "tiktok", Via = "tiktok", User = user!, At = DateTime.Now };
                m.Segments.Add(ChatSegment.PlainText(text));
                MessageReceived?.Invoke(m);
            }
            catch { /* skip a malformed message */ }
        }

        public async Task DisconnectAsync()
        {
            IsConnected = false;
            try { _cts?.Cancel(); } catch { }
            _cts = null;
            var old = _client;
            _client = null;
            if (old != null)
            {
                try { await old.Stop(); } catch { }
                StatusChanged?.Invoke("Disconnected");
            }
        }

        public void Dispose() => _ = DisconnectAsync();
    }
}
