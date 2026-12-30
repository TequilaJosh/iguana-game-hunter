using System;
using System.Collections.Generic;
using System.Net.Http;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using GameTracker.Models;
using TikTokLiveSharp.Client;
using TikTokLiveSharp.Errors.Connections;
using TikChat = TikTokLiveSharp.Events.Chat;

namespace GameTracker.Services.Chat
{
    /// <summary>
    /// Reads a TikTok LIVE stream's chat with only the streamer's @username, via the
    /// TikTokLiveSharp client. TikTok's live socket is signed, so a (free) Euler Stream
    /// signing key is used when provided (set <see cref="SignApiKey"/> first) — without one
    /// the shared public signer is heavily rate-limited and often can't connect. This is an
    /// unofficial path and can break when TikTok changes; it degrades to a status, not a crash.
    ///
    /// The library makes one connection and doesn't come back from a stream that isn't live yet, a drop
    /// or a refused key, so <see cref="Watch"/> does: a fresh client each time, until it's told to stop.
    /// </summary>
    public sealed class TikTokChatConnector : IChatConnector
    {
        public string Name => "TikTok";
        public bool IsConnected { get; private set; }

        /// <summary>Euler Stream signing API key (optional but strongly recommended).</summary>
        public string SignApiKey { get; set; } = string.Empty;

        public event Action<ChatMessage>? MessageReceived;
        public event Action<string>? StatusChanged;

        // How long to leave it before looking for the live again, and how long a connection may say nothing.
        // A live sends its viewer count every few seconds, so silence means it has gone.
        private static readonly TimeSpan NotLiveWait = TimeSpan.FromSeconds(30), Quiet = TimeSpan.FromMinutes(2);

        private CancellationTokenSource? _cts;

        public async Task ConnectAsync(string input)
        {
            await DisconnectAsync();

            var user = UserFrom(input);
            if (user.Length == 0) { StatusChanged?.Invoke("Enter a username"); return; }

            // IsConnected tracks "watcher active" (the toggle), not the socket's momentary state.
            IsConnected = true;
            var cts = _cts = new CancellationTokenSource();
            StatusChanged?.Invoke("Connecting…");
            _ = Task.Run(() => Watch(user, SignApiKey?.Trim() ?? string.Empty, cts));
        }

        /// <summary>"name", "@name" or a link to the page.</summary>
        private static string UserFrom(string? input)
        {
            var s = (input ?? string.Empty).Trim();
            var link = Regex.Match(s, @"tiktok\.com/@([^/?#\s]+)", RegexOptions.IgnoreCase);
            return link.Success ? link.Groups[1].Value : s.TrimStart('@').Trim();
        }

        private async Task Watch(string user, string ownKey, CancellationTokenSource cts)
        {
            var stop = cts.Token;
            // Once stopped or replaced it has no say any more.
            void Say(string status) { if (!stop.IsCancellationRequested) StatusChanged?.Invoke(status); }

            var seen = new Seen();
            bool useOwn = ownKey.Length > 0;
            int failures = 0;
            while (!stop.IsCancellationRequested)
            {
                TimeSpan wait;
                try
                {
                    // The streamer's own key has its own allowance; the one built in is shared by everyone.
                    var key = useOwn ? ownKey : ChatKeys.TikTokSignKey.Length > 0 ? ChatKeys.TikTokSignKey : null;
                    var (lasted, ended) = await Session(user, key, seen, Say, stop);
                    if (stop.IsCancellationRequested) return;
                    seen.Joined = true;
                    // Every connection uses some of the key's allowance: one that keeps dropping waits longer each time.
                    failures = lasted > TimeSpan.FromMinutes(1) ? 0 : failures + 1;
                    wait = ended ? NotLiveWait : Backoff(failures);
                    Say(ended ? "Stream ended — waiting for the next one…" : "Reconnecting…");
                }
                catch (OperationCanceledException) when (stop.IsCancellationRequested) { return; }
                catch (Exception ex)
                {
                    if (NotLive(ex))
                    {
                        // From here on, everything in the live's chat is new.
                        if (!NoSuchPage(ex)) seen.Joined = true;
                        failures = 0;
                        wait = NotLiveWait;
                        Say(NoSuchPage(ex) ? $"⚠ No live found for @{user}. Check the name. Still looking…"
                                           : $"@{user} isn't live yet — waiting…");
                    }
                    else if (useOwn && KeyRefused(ex))
                    {
                        useOwn = false;
                        wait = TimeSpan.FromSeconds(1);
                        Say("Your TikTok key was refused, using the built-in one…");
                    }
                    else
                    {
                        wait = Backoff(++failures);
                        Say($"⚠ TikTok: {ex.Message} Trying again in {wait.TotalSeconds:0}s…");
                    }
                }
                try { await Task.Delay(wait, stop); } catch (OperationCanceledException) { return; }
            }
        }

        private static TimeSpan Backoff(int failures) => TimeSpan.FromSeconds(Math.Min(120, 5 * Math.Pow(2, Math.Max(0, failures - 1))));

        private static readonly HttpClient Web = MakeWeb();
        private static HttpClient MakeWeb()
        {
            var c = new HttpClient { Timeout = TimeSpan.FromSeconds(20) };
            c.DefaultRequestHeaders.UserAgent.ParseAdd("Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/131.0.0.0 Safari/537.36");
            return c;
        }

        /// <summary>
        /// Whether the last stream on their page is over. The library doesn't look: it joins the room left
        /// from last time, says it's connected, and hears nothing even once they go live in a new one.
        /// Anything but a clear "over" is left for the library to find out.
        /// </summary>
        private static async Task<bool> IsOver(string user, CancellationToken stop)
        {
            try
            {
                var page = await Web.GetStringAsync($"https://www.tiktok.com/@{Uri.EscapeDataString(user)}/live", stop);
                return Regex.IsMatch(page, @"""user"":\{[^{}]*""roomId"":""\d+""[^{}]*""status"":4\b");
            }
            catch (Exception e) when (e is HttpRequestException || (e is OperationCanceledException && !stop.IsCancellationRequested)) { return false; }
        }

        /// <summary>One connection, from start to end. Throws if it never got in.</summary>
        private async Task<(TimeSpan lasted, bool ended)> Session(string user, string? key, Seen seen, Action<string> say, CancellationToken stop)
        {
            if (await IsOver(user, stop)) throw new LiveNotFoundException("not live");
            using var own = CancellationTokenSource.CreateLinkedTokenSource(stop);
            var client = new TikTokLiveClient(uniqueID: user, signingServerApiKey: key);
            long heard = Environment.TickCount64;
            bool live = false, ended = false, dropped = false;
            void Heard() => Interlocked.Exchange(ref heard, Environment.TickCount64);

            client.OnDisconnected += (_, _) => dropped = true;
            client.OnLiveEnded += (_, _) => ended = true;
            client.OnRoomUpdate += (_, _) => Heard();
            client.OnLike += (_, _) => Heard();
            client.OnJoin += (_, _) => Heard();
            client.OnChatMessage += (_, chat) =>
            {
                Heard();
                // What arrives while connecting is chat from before, up to an hour of it.
                if (!stop.IsCancellationRequested && seen.IsNew(chat, old: !live)) Emit(chat);
            };

            try
            {
                var room = await client.Start(own.Token, null, false);
                stop.ThrowIfCancellationRequested();
                if (string.IsNullOrEmpty(room)) throw new InvalidOperationException("couldn't connect.");
                live = true;
                Heard();
                var since = Environment.TickCount64;
                say("Connected — @" + user);
                while (!ended && !dropped && client.Connected && Environment.TickCount64 - Interlocked.Read(ref heard) < Quiet.TotalMilliseconds)
                    await Task.Delay(1000, stop);
                return (TimeSpan.FromMilliseconds(Environment.TickCount64 - since), ended);
            }
            finally
            {
                try { own.Cancel(); } catch { }
                try { await client.Stop().WaitAsync(TimeSpan.FromSeconds(5)); } catch { }
            }
        }

        /// <summary>What has been passed on already. Every connection starts by repeating recent chat, and a repeated command mustn't run twice.</summary>
        private sealed class Seen
        {
            private readonly HashSet<long> _ids = new();
            private readonly Queue<long> _order = new();
            private long _newest;

            /// <summary>We've been in, or watched it go live, so older chat we haven't seen is chat we missed.</summary>
            public bool Joined;

            public bool IsNew(TikChat? chat, bool old)
            {
                if (chat == null) return false;
                lock (_ids)
                {
                    if (chat.MessageId != 0 && !_ids.Add(chat.MessageId)) return false;
                    if (chat.MessageId != 0) _order.Enqueue(chat.MessageId);
                    if (_order.Count > 2000) _ids.Remove(_order.Dequeue());
                    // Compared with TikTok's own times only: this PC's clock may be off.
                    bool missed = Joined && chat.TimeStamp >= _newest;
                    _newest = Math.Max(_newest, chat.TimeStamp);
                    return !old || missed;
                }
            }
        }

        // The library blames the country for any page without a live room, a mistyped name included.
        private static bool NotLive(Exception ex) => ex is LiveNotFoundException || ex.Message.Contains("RoomId", StringComparison.OrdinalIgnoreCase);
        private static bool NoSuchPage(Exception ex) => ex.Message.Contains("country", StringComparison.OrdinalIgnoreCase);
        private static bool KeyRefused(Exception ex) => ex.Message.Contains("[401]") || ex.Message.Contains("[403]");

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

        public Task DisconnectAsync()
        {
            IsConnected = false;
            var old = _cts;
            _cts = null;
            if (old != null)
            {
                try { old.Cancel(); } catch { }
                StatusChanged?.Invoke("Disconnected");
            }
            return Task.CompletedTask;
        }

        public void Dispose() => _ = DisconnectAsync();
    }
}
