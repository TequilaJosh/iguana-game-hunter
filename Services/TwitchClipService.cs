using System;
using System.Net.Http;
using System.Threading.Tasks;
using GameTracker.Services.Chat;
using Newtonsoft.Json.Linq;

namespace GameTracker.Services
{
    public enum ClipOutcome { Made, NotSignedIn, SignInLapsed, ScopeMissing, NotLive, ClipsOff, NotClippable, Busy, Unreachable, NeverAppeared }

    public sealed record ClipResult(ClipOutcome Outcome, string Url = "")
    {
        public bool Ok => Outcome == ClipOutcome.Made;

        /// <summary>What to tell the streamer.</summary>
        public string Message => Outcome switch
        {
            ClipOutcome.Made => "Clip made: " + Url,
            ClipOutcome.NotSignedIn => "No clip: sign in to Twitch first (Settings → Voice Clips).",
            ClipOutcome.SignInLapsed => "No clip: your Twitch sign-in ran out. Sign in again in Settings → Voice Clips.",
            ClipOutcome.ScopeMissing => "No clip: your Twitch sign-in doesn't allow clips. Sign out and in again in Settings → Voice Clips.",
            ClipOutcome.NotLive => "No clip: Twitch says you're not live. Right after going live it can take a minute.",
            ClipOutcome.ClipsOff => "No clip: clips are off, or only for followers or subscribers, on your channel (Twitch Creator Dashboard → Settings → Stream).",
            ClipOutcome.NotClippable => "No clip: Twitch doesn't allow clips in this stream's category.",
            ClipOutcome.Busy => "No clip: Twitch is busy. Try again in a moment.",
            ClipOutcome.Unreachable => "No clip: couldn't reach Twitch. Check your internet connection.",
            _ => "Twitch took the request, but the clip never showed up. Try again.",
        };

        /// <summary>What to tell a chatter who asked for it.</summary>
        public string ChatMessage => Outcome switch
        {
            ClipOutcome.Made => "clip made: " + Url,
            ClipOutcome.NotSignedIn or ClipOutcome.SignInLapsed or ClipOutcome.ScopeMissing => "clips aren't set up on this stream right now.",
            ClipOutcome.NotLive => "no clip: Twitch says the stream isn't live yet.",
            ClipOutcome.ClipsOff or ClipOutcome.NotClippable => "no clip: Twitch isn't allowing clips on this stream.",
            _ => "that clip didn't go through. Try again in a moment.",
        };
    }

    /// <summary>Asks Twitch for a clip of the signed-in streamer's own channel.</summary>
    public static class TwitchClipService
    {
        private const string ClipsUrl = "https://api.twitch.tv/helix/clips";

        // Twitch makes the clip after answering, and says to call it failed after 60 seconds.
        internal static TimeSpan GiveUpAfter = TimeSpan.FromSeconds(60);
        internal static TimeSpan PollEvery = TimeSpan.FromSeconds(2);

        public static async Task<ClipResult> CreateAsync()
        {
            var (state, who) = await TwitchAuthService.GetTokenAsync().ConfigureAwait(false);
            if (Refused(state) is { } early) return early;
            if (!who!.CanClip) return new(ClipOutcome.ScopeMissing);

            string id;
            try
            {
                var url = ClipsUrl + "?broadcaster_id=" + Uri.EscapeDataString(who.UserId);
                var (code, body) = await SendAsync(HttpMethod.Post, url, who.AccessToken).ConfigureAwait(false);
                if (code == 401)
                {
                    if (body.Contains("scope", StringComparison.OrdinalIgnoreCase)) return new(ClipOutcome.ScopeMissing);
                    // The token died early (a password change, say): renew it once and ask again.
                    (state, who) = await TwitchAuthService.GetTokenAsync(rejected: who.AccessToken).ConfigureAwait(false);
                    if (Refused(state) is { } late) return late;
                    (code, body) = await SendAsync(HttpMethod.Post, url, who!.AccessToken).ConfigureAwait(false);
                }
                if (code is < 200 or >= 300)
                    return new(code switch
                    {
                        400 => ClipOutcome.NotClippable,
                        401 => ClipOutcome.SignInLapsed,
                        403 => ClipOutcome.ClipsOff,
                        404 => ClipOutcome.NotLive,
                        _ => ClipOutcome.Busy,
                    });
                id = (string?)JObject.Parse(body)["data"]?[0]?["id"] ?? "";
                if (id.Length == 0) return new(ClipOutcome.Busy);
            }
            catch { return new(ClipOutcome.Unreachable); }

            var giveUp = DateTime.UtcNow + GiveUpAfter;
            while (DateTime.UtcNow < giveUp)
            {
                await Task.Delay(PollEvery).ConfigureAwait(false);
                try
                {
                    var (code, body) = await SendAsync(HttpMethod.Get, ClipsUrl + "?id=" + Uri.EscapeDataString(id), who.AccessToken).ConfigureAwait(false);
                    if (code == 200 && JObject.Parse(body)["data"] is JArray { Count: > 0 } data)
                        return new(ClipOutcome.Made, (string?)data[0]["url"] ?? "https://clips.twitch.tv/" + id);
                }
                catch { /* a hiccup: look again */ }
            }
            return new(ClipOutcome.NeverAppeared);
        }

        private static ClipResult? Refused(TwitchAuthService.TokenState state) => state switch
        {
            TwitchAuthService.TokenState.Ok => null,
            TwitchAuthService.TokenState.NotSignedIn => new(ClipOutcome.NotSignedIn),
            TwitchAuthService.TokenState.Lapsed => new(ClipOutcome.SignInLapsed),
            _ => new(ClipOutcome.Unreachable),
        };

        private static async Task<(int code, string body)> SendAsync(HttpMethod method, string url, string token)
        {
            using var req = new HttpRequestMessage(method, url);
            req.Headers.TryAddWithoutValidation("Authorization", "Bearer " + token);
            req.Headers.TryAddWithoutValidation("Client-Id", TwitchAuthService.ClientId);
            using var resp = await TwitchAuthService.Http.SendAsync(req).ConfigureAwait(false);
            return ((int)resp.StatusCode, await resp.Content.ReadAsStringAsync().ConfigureAwait(false));
        }
    }
}
