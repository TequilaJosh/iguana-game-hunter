using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using GameTracker.Models;
using Newtonsoft.Json.Linq;

namespace GameTracker.Services.Chat
{
    /// <summary>
    /// New followers of the signed-in streamer's own channel. Twitch's chat doesn't mention follows,
    /// so this looks at the follower list (newest first) every few seconds. Whoever was on it at the
    /// first look is an old follower and isn't announced.
    /// </summary>
    public sealed class TwitchFollows
    {
        private const string Url = "https://api.twitch.tv/helix/channels/followers?first=100&broadcaster_id=";
        internal static TimeSpan Every = TimeSpan.FromSeconds(10);   // shorter in tests
        // Not heard from Twitch for this long (the PC slept, the internet was out): start afresh
        // rather than announce hours of follows at once.
        internal static TimeSpan TooLong = TimeSpan.FromMinutes(10);
        private static readonly TimeSpan Fresh = TimeSpan.FromSeconds(45);

        private readonly HashSet<string> _seen = new(StringComparer.Ordinal);
        private string _whose = string.Empty;
        private DateTime _newest;      // Twitch's own times only: this PC's clock may be off
        private DateTime? _lastLook;

        /// <summary>It's reading follows now, so another source's copy of one isn't needed.</summary>
        public bool IsReading => _reading && _lastLook is { } at && DateTime.UtcNow - at < Fresh;
        private volatile bool _reading;

        /// <summary>Look until stopped. Waits quietly while nobody is signed in, or the sign-in can't see follows.</summary>
        public async Task RunAsync(string channel, Action<ChatMessage> raise, CancellationToken ct)
        {
            _reading = false;
            try
            {
                while (!ct.IsCancellationRequested)
                {
                    try
                    {
                        foreach (var m in await LookAsync(channel, ct).ConfigureAwait(false))
                            if (!ct.IsCancellationRequested) raise(m);
                    }
                    catch (Exception) when (!ct.IsCancellationRequested) { /* a hiccup: look again */ }
                    await Task.Delay(Every, ct).ConfigureAwait(false);
                }
            }
            catch (OperationCanceledException) { }
        }

        private async Task<List<ChatMessage>> LookAsync(string channel, CancellationToken ct)
        {
            var none = new List<ChatMessage>();
            // Twitch only shows a channel's followers to the streamer (or a mod): no use in another's chat.
            static bool Can(TwitchAuthService.SignIn? s, string channel) =>
                s is { Lapsed: false, CanSeeFollows: true } && string.Equals(s.Login, channel, StringComparison.OrdinalIgnoreCase);
            if (!Can(TwitchAuthService.Current, channel)) { _reading = false; return none; }

            var (state, who) = await TwitchAuthService.GetTokenAsync().ConfigureAwait(false);
            if (state != TwitchAuthService.TokenState.Ok || !Can(who, channel)) return none;
            var (code, body) = await GetAsync(who!, ct).ConfigureAwait(false);
            if (code == 401)
            {
                (state, who) = await TwitchAuthService.GetTokenAsync(rejected: who!.AccessToken).ConfigureAwait(false);
                if (state != TwitchAuthService.TokenState.Ok || !Can(who, channel)) return none;
                (code, body) = await GetAsync(who!, ct).ConfigureAwait(false);
            }
            if (code != 200) return none;
            var json = JObject.Parse(body);
            if (json["data"] is not JArray data) return none;
            // Without the permission Twitch gives the count and no names.
            if (data.Count == 0 && ((long?)json["total"] ?? 0) > 0) { _reading = false; return none; }

            var found = Read(who!.UserId, data, DateTime.UtcNow, channel);
            _reading = true;
            return found;
        }

        /// <summary>The new ones in Twitch's list, oldest first.</summary>
        internal List<ChatMessage> Read(string whose, JArray data, DateTime now, string channel)
        {
            var list = data.Select(d => (
                    Id: (string?)d["user_id"] ?? string.Empty,
                    Name: (string?)d["user_name"] is { Length: > 0 } n ? n : (string?)d["user_login"] ?? string.Empty,
                    At: When(d["followed_at"])))
                .Where(d => d.Id.Length > 0 && d.Name.Length > 0).ToList();

            bool first = _whose != whose || _lastLook is not { } last || now - last > TooLong;
            if (first) { _seen.Clear(); _newest = DateTime.MinValue; _whose = whose; }
            _lastLook = now;

            // Someone unfollowing brings an older follower onto the end of the list: not news.
            // Following again after an alert isn't either.
            var fresh = list.Where(d => _seen.Add(d.Id) && !first && d.At >= _newest).Reverse().ToList();
            if (list.Count > 0) _newest = new[] { _newest, list.Max(d => d.At) }.Max();

            return fresh.Select(d => new ChatMessage
            {
                Platform = "twitch", User = d.Name, EventKind = ChatEventKind.Follow, EventText = "followed",
                Channel = channel, SourceId = $"follow-{d.Id}", At = DateTime.Now,
            }).ToList();
        }

        private static DateTime When(JToken? t) => t?.Type == JTokenType.Date ? ((DateTime)t).ToUniversalTime()
            : DateTime.TryParse((string?)t, CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out var d) ? d
            : DateTime.MinValue;

        private static async Task<(int code, string body)> GetAsync(TwitchAuthService.SignIn who, CancellationToken ct)
        {
            using var req = new HttpRequestMessage(HttpMethod.Get, Url + Uri.EscapeDataString(who.UserId));
            req.Headers.TryAddWithoutValidation("Authorization", "Bearer " + who.AccessToken);
            req.Headers.TryAddWithoutValidation("Client-Id", TwitchAuthService.ClientId);
            using var resp = await TwitchAuthService.Http.SendAsync(req, ct).ConfigureAwait(false);
            return ((int)resp.StatusCode, await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false));
        }
    }
}
