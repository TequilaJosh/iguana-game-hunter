using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Net.WebSockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using GameTracker.Models;
using Newtonsoft.Json.Linq;

namespace GameTracker.Services.Chat
{
    /// <summary>
    /// The logged in streamer's own Kick chat, follows, subs and KICKs. Kick only sends those to a
    /// web address, so the relay takes them in and passes them down a connection this keeps open.
    /// </summary>
    public sealed class KickChatConnector : IChatConnector
    {
        public string Name => "Kick";
        public bool IsConnected { get; private set; }
        /// <summary>The connection is up and Kick has been told to send this channel's chat.</summary>
        public bool IsLive { get; private set; }

        public event Action<ChatMessage>? MessageReceived;
        public event Action<string>? StatusChanged;

        private const string Source = "Kick relay";
        internal static TimeSpan GiftWait = TimeSpan.FromSeconds(3), CheckEvery = TimeSpan.FromMinutes(30), FirstWait = TimeSpan.FromSeconds(2);

        private CancellationTokenSource? _cts;
        private volatile HashSet<string> _on = new();
        private readonly object _gate = new();
        private readonly HashSet<string> _seen = new();
        private readonly Queue<string> _seenOrder = new();
        private readonly Dictionary<string, DateTime> _giftees = new(StringComparer.OrdinalIgnoreCase);

        /// <summary>Kick itself is telling us about this kind of event, so another source's copy isn't needed.</summary>
        public bool Hears(ChatEventKind kind) => IsLive && KickEvents.Covers(_on, kind);

        /// <param name="input">Not used: it's always the channel that's logged in.</param>
        public async Task ConnectAsync(string input)
        {
            await StopAsync(release: false);
            if (!KickAuthService.CanSend) { StatusChanged?.Invoke("⚠ Log in to Kick first"); return; }
            var cts = _cts = new CancellationTokenSource();
            IsConnected = true;
            StatusChanged?.Invoke("Kick — connecting…");
            _ = Task.Run(() => RunAsync(cts.Token));
        }

        public Task DisconnectAsync() => StopAsync(release: true);
        public void Dispose() => _ = DisconnectAsync();

        private async Task StopAsync(bool release)
        {
            bool was = IsConnected;
            IsConnected = IsLive = false;
            try { _cts?.Cancel(); } catch { }
            _cts = null;
            if (!was) return;
            StatusChanged?.Invoke("Disconnected");
            if (!release) return;
            // Taken now: a log out right after this would leave nothing to say it with.
            var token = KickAuthService.TokenInHand;
            if (token != null) _ = Task.Run(() => ReleaseAsync(token));
        }

        // Nobody's listening any more: have Kick stop sending. The relay leaves it alone if the
        // streamer's other app is still open.
        private async Task ReleaseAsync(string token)
        {
            try
            {
                await Task.Delay(1500).ConfigureAwait(false);     // so our own connection isn't the one it sees
                if (IsConnected) return;
                using var resp = await AskAsync("Stop listening", "/release", token, CancellationToken.None).ConfigureAwait(false);
            }
            catch { /* in the connection log; it only means Kick keeps sending to nobody */ }
        }

        private static Task<HttpResponseMessage> AskAsync(string what, string path, string token, CancellationToken ct)
        {
            var url = KickAuthService.Relay + path;
            return ConnectionLog.CallAsync(Source, what, url, () =>
            {
                var req = new HttpRequestMessage(HttpMethod.Post, url);
                req.Headers.TryAddWithoutValidation("Authorization", "Bearer " + token);
                return KickAuthService.Http.SendAsync(req, ct);
            });
        }

        private async Task RunAsync(CancellationToken ct)
        {
            var wait = FirstWait;
            while (!ct.IsCancellationRequested)
            {
                string problem;
                try
                {
                    var (url, why) = await OpenAsync(ct).ConfigureAwait(false);
                    if (url != null)
                    {
                        using var ws = new ClientWebSocket();
                        ws.Options.KeepAliveInterval = TimeSpan.FromSeconds(20);
                        ConnectionLog.Add(Source, "Open the live connection", ConnectionResult.Attempt, new Uri(url).Host);
                        try { await ws.ConnectAsync(new Uri(url), ct).ConfigureAwait(false); }
                        catch (Exception ex) when (!ct.IsCancellationRequested)
                        {
                            ConnectionLog.Add(Source, "Open the live connection", ConnectionResult.Failure, new Uri(url).Host, ex);
                            throw;
                        }
                        ConnectionLog.Add(Source, "Open the live connection", ConnectionResult.Success, new Uri(url).Host);
                        wait = FirstWait;
                        if (ct.IsCancellationRequested) return;
                        IsLive = true;
                        StatusChanged?.Invoke($"Kick — connected to {KickAuthService.Current?.Name}'s chat" +
                            (_on.Count < 6 ? " (Kick isn't sending every kind of alert)" : ""));
                        await ListenAsync(ws, ct).ConfigureAwait(false);
                        problem = "the connection dropped";
                    }
                    else if (KickAuthService.Current is not { Lapsed: false })
                    {
                        if (ct.IsCancellationRequested) return;
                        IsConnected = IsLive = false;
                        StatusChanged?.Invoke("⚠ Your Kick log in ran out. Log in again");
                        return;
                    }
                    else problem = why;
                }
                catch (Exception) when (ct.IsCancellationRequested) { return; }
                catch (Exception ex) { problem = ex.Message; }

                if (ct.IsCancellationRequested) return;
                IsLive = false;
                StatusChanged?.Invoke($"⚠ Kick — {problem.TrimEnd('.')}. Trying again…");
                try { await Task.Delay(wait, ct).ConfigureAwait(false); } catch { return; }
                wait = TimeSpan.FromSeconds(Math.Min(60, Math.Max(1, wait.TotalSeconds) * 2));
            }
        }

        /// <summary>Has Kick send this channel's events, and says where to listen for them.</summary>
        private async Task<(string? url, string why)> OpenAsync(CancellationToken ct)
        {
            string? refused = null;
            for (int go = 0; go < 2; go++)
            {
                var token = await KickAuthService.GetTokenAsync(refused).ConfigureAwait(false);
                if (token == null) return (null, "couldn't reach the Kick relay");
                using var resp = await AskAsync("Ask for this channel's chat", "/connect", token, ct).ConfigureAwait(false);
                var json = KickAuthService.Parse(await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false));
                if (resp.IsSuccessStatusCode && (string?)json?["url"] is { Length: > 0 } url)
                {
                    _on = (json["events"] as JArray ?? new JArray()).Select(e => (string?)e ?? "").ToHashSet();
                    return (url, "");
                }
                if ((int)resp.StatusCode != 401) return (null, (string?)json?["error"] ?? $"the relay had a problem ({(int)resp.StatusCode})");
                refused = token;
            }
            return (null, "Kick didn't accept the log in");
        }

        private async Task ListenAsync(ClientWebSocket ws, CancellationToken ct)
        {
            using var done = CancellationTokenSource.CreateLinkedTokenSource(ct);
            // Kick drops a channel's events after trouble of its own: ask again now and then.
            _ = Task.Run(async () =>
            {
                try { while (true) { await Task.Delay(CheckEvery, done.Token).ConfigureAwait(false); await OpenAsync(done.Token).ConfigureAwait(false); } }
                catch { }
            });
            int lines = 0;
            var buf = new byte[16 * 1024];
            using var whole = new MemoryStream();
            try
            {
                while (true)
                {
                    whole.SetLength(0);
                    WebSocketReceiveResult r;
                    do
                    {
                        r = await ws.ReceiveAsync(new ArraySegment<byte>(buf), ct).ConfigureAwait(false);
                        if (r.MessageType == WebSocketMessageType.Close)
                        {
                            ConnectionLog.Add(Source, "The live connection closed", ConnectionResult.Failure, $"{r.CloseStatus} {r.CloseStatusDescription}; {lines} chat line(s) came in", incoming: true);
                            return;
                        }
                        whole.Write(buf, 0, r.Count);
                        if (whole.Length > 1024 * 1024) throw new InvalidDataException("The relay sent something far too big.");
                    } while (!r.EndOfMessage);

                    if (KickAuthService.Parse(Encoding.UTF8.GetString(whole.GetBuffer(), 0, (int)whole.Length)) is not { } msg) continue;
                    try
                    {
                        // Every alert is logged; chat only when the first line arrives, or it would bury everything else.
                        var type = (string?)msg["type"] ?? "";
                        if (type != KickEvents.Chat) ConnectionLog.Add(Source, "Event from Kick", ConnectionResult.Success, type, incoming: true);
                        else if (++lines == 1) ConnectionLog.Add(Source, "Chat is coming in", ConnectionResult.Success, incoming: true);
                        Take(type, (string?)msg["id"] ?? "", msg["data"] as JObject ?? new JObject(), ct);
                    }
                    catch (Exception ex) { ConnectionLog.Add(Source, "Read an event", ConnectionResult.Failure, "", ex, incoming: true); }
                }
            }
            catch (Exception ex) when (!ct.IsCancellationRequested)
            {
                ConnectionLog.Add(Source, "The live connection broke", ConnectionResult.Failure, $"{lines} chat line(s) came in", ex, incoming: true);
                throw;
            }
            finally { done.Cancel(); }
        }

        private void Take(string type, string id, JObject data, CancellationToken ct)
        {
            lock (_gate)
            {
                // Kick sends a delivery again when it isn't sure the first arrived.
                if (id.Length > 0)
                {
                    if (!_seen.Add(id)) return;
                    _seenOrder.Enqueue(id);
                    while (_seenOrder.Count > 2000) _seen.Remove(_seenOrder.Dequeue());
                }
                if (type == KickEvents.GiftedSubs)
                    foreach (var who in KickEvents.Giftees(data)) _giftees[who] = DateTime.UtcNow;
            }
            if (KickEvents.Read(type, id, data) is not { } m) return;
            if (type != KickEvents.NewSub) { MessageReceived?.Invoke(m); return; }
            // Someone given a sub may be announced as a new subscriber as well. The gift already
            // paid for it, so wait a moment to see whether that's what this is.
            _ = Task.Run(async () =>
            {
                try { await Task.Delay(GiftWait, ct).ConfigureAwait(false); } catch { return; }
                lock (_gate)
                {
                    foreach (var k in _giftees.Where(g => DateTime.UtcNow - g.Value > TimeSpan.FromMinutes(5)).Select(g => g.Key).ToList()) _giftees.Remove(k);
                    if (_giftees.Remove(m.User)) return;
                }
                MessageReceived?.Invoke(m);
            });
        }
    }
}
