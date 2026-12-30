using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using GameTracker.Models;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace GameTracker.Services.Chat
{
    /// <summary>
    /// Reads a YouTube live stream's chat with ONLY the streamer's channel handle/name —
    /// no API key. It resolves youtube.com/@handle/live to the live watch page, lifts the
    /// live-chat continuation token + InnerTube key from the page, then polls YouTube's
    /// internal live_chat endpoint. This uses YouTube's private (unofficial) API, so it can
    /// break if YouTube changes their page shape; it degrades to a status message, never a crash.
    /// </summary>
    public sealed class YouTubeChatConnector : IChatConnector
    {
        public string Name => "YouTube";
        public bool IsConnected { get; private set; }
        /// <summary>It's reading a live chat right now, not just waiting for one.</summary>
        public bool IsLive { get; private set; }

        public event Action<ChatMessage>? MessageReceived;
        public event Action<string>? StatusChanged;

        private static readonly HttpClient Http = CreateHttp();
        private CancellationTokenSource? _cts;
        private string _input = string.Empty;
        private DateTime _since;                       // when the streamer connected (UTC)
        private readonly HashSet<string> _seen = new();
        private readonly Queue<string> _seenOrder = new();

        private static HttpClient CreateHttp()
        {
            var h = new HttpClient { Timeout = TimeSpan.FromSeconds(20) };
            h.DefaultRequestHeaders.TryAddWithoutValidation("User-Agent",
                "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/124.0 Safari/537.36");
            h.DefaultRequestHeaders.TryAddWithoutValidation("Accept-Language", "en-US,en;q=0.9");
            // Skip the EU consent interstitial so the page returns its real HTML.
            h.DefaultRequestHeaders.TryAddWithoutValidation("Cookie", "CONSENT=YES+1");
            return h;
        }

        public async Task ConnectAsync(string input)
        {
            await DisconnectAsync();
            _input = (input ?? string.Empty).Trim();
            if (_input.Length == 0) { StatusChanged?.Invoke("Enter a channel"); return; }

            _cts = new CancellationTokenSource();
            _since = DateTime.UtcNow;
            _seen.Clear(); _seenOrder.Clear();
            IsConnected = true;
            StatusChanged?.Invoke("Connecting…");
            _ = RunAsync(_cts.Token);
        }

        public Task DisconnectAsync()
        {
            bool was = IsConnected;
            IsConnected = IsLive = false;
            try { _cts?.Cancel(); } catch { }
            _cts = null;
            if (was) StatusChanged?.Invoke("Disconnected");
            return Task.CompletedTask;
        }

        public void Dispose() => _ = DisconnectAsync();

        // Turn whatever the streamer typed into candidate /live URLs.
        private IEnumerable<string> LiveUrls()
        {
            var s = _input;
            if (s.StartsWith("http", StringComparison.OrdinalIgnoreCase))
            {
                yield return s.TrimEnd('/') + "/live";
                yield break;
            }
            var handle = s.TrimStart('@');
            if (handle.StartsWith("UC", StringComparison.Ordinal) && handle.Length == 24)
                yield return $"https://www.youtube.com/channel/{handle}/live";
            else
            {
                yield return $"https://www.youtube.com/@{handle}/live";
                yield return $"https://www.youtube.com/c/{handle}/live";
                yield return $"https://www.youtube.com/user/{handle}/live";
            }
        }

        private async Task RunAsync(CancellationToken ct)
        {
            int backoff = 0;
            while (!ct.IsCancellationRequested)
            {
                Session? session = null;
                try { session = await ResolveAsync(ct); }
                catch (OperationCanceledException) { return; }
                catch { session = null; }

                if (ct.IsCancellationRequested) return;
                if (session == null)
                {
                    // Not live (or couldn't resolve) — wait and retry so "go live" is picked up.
                    StatusChanged?.Invoke("Waiting for a live stream…");
                    backoff = Math.Min(backoff + 1, 6);
                    try { await Task.Delay(TimeSpan.FromSeconds(10 + backoff * 5), ct); } catch { return; }
                    continue;
                }

                backoff = 0;
                StatusChanged?.Invoke("Connected — YouTube live");
                IsLive = true;
                try { await PollLoopAsync(session, ct); }
                catch (OperationCanceledException) { return; }
                catch { /* stream ended or token expired — re-resolve */ }
                finally { if (_cts == null || _cts.Token == ct) IsLive = false; }

                if (ct.IsCancellationRequested) return;
                StatusChanged?.Invoke("Reconnecting…");
                try { await Task.Delay(TimeSpan.FromSeconds(5), ct); } catch { return; }
            }
        }

        private sealed class Session
        {
            public string ApiKey = "";
            public string ClientVersion = "2.20240101.00.00";
            public string Continuation = "";
        }

        // Fetch the /live page and lift the InnerTube key, client version, and the live-chat
        // continuation token. Returns null when the channel isn't currently live.
        private async Task<Session?> ResolveAsync(CancellationToken ct)
        {
            foreach (var url in LiveUrls())
            {
                string html;
                try
                {
                    using var resp = await Http.GetAsync(url, ct);
                    if (!resp.IsSuccessStatusCode) continue;
                    html = await resp.Content.ReadAsStringAsync(ct);
                }
                catch (OperationCanceledException) { throw; }
                catch { continue; }

                var apiKey = Match(html, "\"INNERTUBE_API_KEY\":\"([\\w-]+)\"");
                var clientVer = Match(html, "\"INNERTUBE_CONTEXT_CLIENT_VERSION\":\"([\\d.]+)\"");
                var initial = ExtractJson(html, "ytInitialData");
                if (apiKey == null || initial == null) continue;

                string? cont = null;
                try
                {
                    var lcr = JObject.Parse(initial)
                        ?["contents"]?["twoColumnWatchNextResults"]?["conversationBar"]?["liveChatRenderer"];
                    cont = (string?)lcr?["continuations"]?[0]?["reloadContinuationData"]?["continuation"];
                }
                catch { }
                if (string.IsNullOrEmpty(cont)) continue;   // page loaded but no live chat = not live

                return new Session
                {
                    ApiKey = apiKey,
                    ClientVersion = clientVer ?? "2.20240101.00.00",
                    Continuation = cont!,
                };
            }
            return null;
        }

        private async Task PollLoopAsync(Session s, CancellationToken ct)
        {
            var endpoint = $"https://www.youtube.com/youtubei/v1/live_chat/get_live_chat?key={s.ApiKey}&prettyPrint=false";
            bool all = false;           // asked for every message yet?
            string? before = null;      // where to carry on from if that's refused
            while (!ct.IsCancellationRequested)
            {
                var body = new JObject
                {
                    ["context"] = new JObject { ["client"] = new JObject { ["clientName"] = "WEB", ["clientVersion"] = s.ClientVersion } },
                    ["continuation"] = s.Continuation,
                }.ToString(Formatting.None);

                JObject root;
                using (var resp = await Http.PostAsync(endpoint, new StringContent(body, Encoding.UTF8, "application/json"), ct))
                {
                    if (!resp.IsSuccessStatusCode && before != null) { s.Continuation = before; before = null; continue; }
                    if (!resp.IsSuccessStatusCode) throw new Exception("poll " + (int)resp.StatusCode);
                    root = JObject.Parse(await resp.Content.ReadAsStringAsync(ct));
                }

                var lc = root["continuationContents"]?["liveChatContinuation"];
                if (lc == null) return;   // chat ended

                if (lc["actions"] is JArray actions)
                    foreach (var a in actions)
                    {
                        if (ct.IsCancellationRequested) return;
                        EmitAction(a);
                    }

                // Next token + how long YouTube wants us to wait before the next poll.
                var next = lc["continuations"]?[0];
                var contData = next?.First?.First;   // the single continuation-kind object
                var token = (string?)contData?["continuation"];
                if (string.IsNullOrEmpty(token)) return;
                s.Continuation = token!;
                before = null;

                // It starts on "Top chat", which leaves some messages out, and a command could be one
                // of them. The first answer says how to get "Live chat", the one with everything.
                if (!all)
                {
                    all = true;
                    var views = lc["header"]?["liveChatHeaderRenderer"]?["viewSelector"]
                        ?["sortFilterSubMenuRenderer"]?["subMenuItems"] as JArray;
                    if (views is { Count: > 1 } && (bool?)views[1]?["selected"] != true &&
                        (string?)views[1]?["continuation"]?["reloadContinuationData"]?["continuation"] is { Length: > 0 } live)
                    {
                        before = s.Continuation;
                        s.Continuation = live;
                        continue;
                    }
                }

                // YouTube's own page is told of new messages and only looks now and then (every 10 s).
                // We aren't told, and a command shouldn't take that long.
                int timeout = Math.Clamp((int?)contData?["timeoutMs"] ?? 3000, 800, 3000);
                try { await Task.Delay(timeout, ct); } catch { return; }
            }
        }

        private void EmitAction(JToken action)
        {
            try
            {
                var item = action["addChatItemAction"]?["item"];
                var support = YouTubeEvents.Read(item);   // a Super Chat, sticker or membership
                var r = support?.Item ?? item?["liveChatTextMessageRenderer"];
                if (r == null) return;   // YouTube's own notices

                // The first look brings the last minutes of chat with it, and so does every reconnect.
                // Commands in lines from before we connected must not go off now, nor old alerts.
                var id = (string?)r["id"] ?? "";
                if (long.TryParse((string?)r["timestampUsec"], out var usec) &&
                    DateTime.UnixEpoch.AddTicks(usec * 10) < _since.AddSeconds(-2)) return;
                if (id.Length > 0)
                {
                    if (!_seen.Add(id)) return;
                    _seenOrder.Enqueue(id);
                    if (_seenOrder.Count > 2000) _seen.Remove(_seenOrder.Dequeue());
                }

                if (support is { } s)
                {
                    SocialStreamConnector.EventDebug(new JObject { ["direct"] = "youtube", ["item"] = item }, s.Message.EventKind, s.Message.EventText);
                    MessageReceived?.Invoke(s.Message);
                    return;
                }

                var user = (string?)r["authorName"]?["simpleText"] ?? "";
                if (string.IsNullOrEmpty(user)) return;

                var msg = new ChatMessage { Platform = "youtube", Via = "youtube", PlatformId = id, User = user, At = DateTime.Now };

                var photo = (r["authorPhoto"]?["thumbnails"] as JArray)?.LastOrDefault();
                msg.AvatarUrl = (string?)photo?["url"] ?? "";

                msg.Segments = YouTubeEvents.Segments(r["message"]);
                if (msg.Segments.Count == 0) return;

                // Author badges (member/moderator/owner/verified) as small labels.
                if (r["authorBadges"] is JArray badges)
                    foreach (var b in badges)
                    {
                        var label = (string?)b["liveChatAuthorBadgeRenderer"]?["tooltip"];
                        var icon = (string?)b["liveChatAuthorBadgeRenderer"]?["icon"]?["iconType"];
                        if (icon is "OWNER" or "MODERATOR") msg.IsMod = true;
                        if (!string.IsNullOrEmpty(label))
                            msg.Badges.Add(new ChatBadge { Label = label!.ToUpperInvariant(), Color = "#c00000" });
                    }

                MessageReceived?.Invoke(msg);
            }
            catch { /* skip a malformed item */ }
        }

        private static string? Match(string s, string pattern)
        {
            var m = Regex.Match(s, pattern);
            return m.Success ? m.Groups[1].Value : null;
        }

        // Pull a `<name> = { ... }` JSON object out of the page HTML by matching braces
        // (string-aware, so braces inside string values don't throw off the count).
        private static string? ExtractJson(string html, string varName)
        {
            var m = Regex.Match(html, Regex.Escape(varName) + @"\s*=\s*\{");
            if (!m.Success) return null;
            int start = m.Index + m.Length - 1;   // index of the opening '{'
            int depth = 0; bool inStr = false, esc = false;
            for (int i = start; i < html.Length; i++)
            {
                char c = html[i];
                if (inStr)
                {
                    if (esc) esc = false;
                    else if (c == '\\') esc = true;
                    else if (c == '"') inStr = false;
                }
                else if (c == '"') inStr = true;
                else if (c == '{') depth++;
                else if (c == '}')
                {
                    if (--depth == 0) return html.Substring(start, i - start + 1);
                }
            }
            return null;
        }
    }
}
