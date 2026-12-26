using System;
using System.Net.Http;
using System.Text;
using System.Threading.Tasks;

namespace GameTracker.Services
{
    /// <summary>Posts messages to a Discord channel via its webhook URL (no bot/login needed).</summary>
    public static class DiscordService
    {
        private static readonly HttpClient _http = new() { Timeout = TimeSpan.FromSeconds(10) };

        // Pictures: more time, for a slow upload while streaming.
        private static readonly HttpClient _upload = new() { Timeout = TimeSpan.FromSeconds(45) };

        public static bool LooksLikeWebhook(string? url)
        {
            url = (url ?? string.Empty).Trim();
            return url.StartsWith("https://discord.com/api/webhooks/", StringComparison.OrdinalIgnoreCase)
                || url.StartsWith("https://discordapp.com/api/webhooks/", StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>
        /// Send a structured clip event to the companion bot's ingest endpoint,
        /// authenticated with the shared token. Returns false on any failure.
        /// </summary>
        public static async Task<bool> PostClipToBotAsync(string? ingestUrl, string? token, object payload)
        {
            ingestUrl = (ingestUrl ?? string.Empty).Trim();
            token = (token ?? string.Empty).Trim();
            if (ingestUrl.Length == 0 || token.Length == 0) return false;
            if (!ingestUrl.StartsWith("http://", StringComparison.OrdinalIgnoreCase)
                && !ingestUrl.StartsWith("https://", StringComparison.OrdinalIgnoreCase)) return false;

            try
            {
                var json = Newtonsoft.Json.JsonConvert.SerializeObject(payload);
                using var req = new HttpRequestMessage(HttpMethod.Post, ingestUrl)
                {
                    Content = new StringContent(json, Encoding.UTF8, "application/json"),
                };
                req.Headers.TryAddWithoutValidation("Authorization", "Bearer " + token);
                var resp = await _http.SendAsync(req);
                return resp.IsSuccessStatusCode;
            }
            catch { return false; }
        }

        /// <summary>
        /// Forward a chat "!" game command to the bot's /game bridge and return its reply
        /// text (or null on failure). Used for the cross-platform Tavern Tales play.
        /// </summary>
        public static async Task<string?> PlayGameAsync(string? ingestUrl, string? token, string platform, string user, string text)
        {
            ingestUrl = (ingestUrl ?? string.Empty).Trim();
            token = (token ?? string.Empty).Trim();
            if (ingestUrl.Length == 0 || token.Length == 0) return null;
            if (!ingestUrl.StartsWith("http", StringComparison.OrdinalIgnoreCase)) return null;

            try
            {
                var gameUrl = new Uri(new Uri(ingestUrl), "/game");
                var json = Newtonsoft.Json.JsonConvert.SerializeObject(new { platform, user, text });
                using var req = new HttpRequestMessage(HttpMethod.Post, gameUrl)
                {
                    Content = new StringContent(json, Encoding.UTF8, "application/json"),
                };
                req.Headers.TryAddWithoutValidation("Authorization", "Bearer " + token);
                var resp = await _http.SendAsync(req);
                if (!resp.IsSuccessStatusCode) return null;
                var body = await resp.Content.ReadAsStringAsync();
                return Newtonsoft.Json.Linq.JObject.Parse(body).Value<string?>("reply");
            }
            catch { return null; }
        }

        /// <summary>
        /// Post a stream recap to the companion bot's /recap endpoint. The bot renders it as an
        /// embed in the server's tavern/clips channel. Returns false on any failure.
        /// With a picture (PNG) the bot shows that instead of the text; a bot that doesn't take
        /// pictures yet turns it down, and gets the text on its own.
        /// </summary>
        public static async Task<bool> PostRecapToBotAsync(string? ingestUrl, string? token, string recap, byte[]? picture = null, string? accent = null)
        {
            ingestUrl = (ingestUrl ?? string.Empty).Trim();
            token = (token ?? string.Empty).Trim();
            recap = (recap ?? string.Empty).Trim();
            if (ingestUrl.Length == 0 || token.Length == 0 || recap.Length == 0) return false;
            if (!ingestUrl.StartsWith("http", StringComparison.OrdinalIgnoreCase)) return false;

            try
            {
                var recapUrl = new Uri(new Uri(ingestUrl), "/recap");
                async Task<System.Net.HttpStatusCode> Send(HttpClient http, object payload)
                {
                    using var req = new HttpRequestMessage(HttpMethod.Post, recapUrl)
                    {
                        Content = new StringContent(Newtonsoft.Json.JsonConvert.SerializeObject(payload), Encoding.UTF8, "application/json"),
                    };
                    req.Headers.TryAddWithoutValidation("Authorization", "Bearer " + token);
                    using var resp = await http.SendAsync(req);
                    return resp.StatusCode;
                }
                if (picture is { Length: > 0 })
                {
                    try
                    {
                        int code = (int)await Send(_upload, new { recap, accent, image = Convert.ToBase64String(picture) });
                        if (code is >= 200 and < 300) return true;
                        if (code is not (400 or 413)) return false;   // turned away for another reason: text would be too
                    }
                    catch (HttpRequestException) { }   // hung up on the size without answering
                }
                return (int)await Send(_http, new { recap }) is >= 200 and < 300;
            }
            catch { return false; }
        }

        /// <summary>
        /// Trigger a Tavern Tales raid on the companion bot (/raidnow) with a join timer.
        /// Returns the "Boss @ Zone" description on success, or null on failure.
        /// </summary>
        public static async Task<string?> SpawnRaidAsync(string? ingestUrl, string? token, int lobbyMinutes, int level = 0)
        {
            ingestUrl = (ingestUrl ?? string.Empty).Trim();
            token = (token ?? string.Empty).Trim();
            if (ingestUrl.Length == 0 || token.Length == 0) return null;
            if (!ingestUrl.StartsWith("http", StringComparison.OrdinalIgnoreCase)) return null;

            try
            {
                var raidUrl = new Uri(new Uri(ingestUrl), "/raidnow");
                var json = Newtonsoft.Json.JsonConvert.SerializeObject(new { lobbyMinutes, level });
                using var req = new HttpRequestMessage(HttpMethod.Post, raidUrl)
                {
                    Content = new StringContent(json, Encoding.UTF8, "application/json"),
                };
                req.Headers.TryAddWithoutValidation("Authorization", "Bearer " + token);
                var resp = await _http.SendAsync(req);
                if (!resp.IsSuccessStatusCode) return null;
                var body = await resp.Content.ReadAsStringAsync();
                var j = Newtonsoft.Json.Linq.JObject.Parse(body);
                if (j.Value<bool?>("ok") != true) return null;
                return (j.Value<string?>("boss") ?? "Boss") + " @ " + (j.Value<string?>("zone") ?? "zone");
            }
            catch { return null; }
        }

        public enum BotTest { NotConfigured, Unreachable, BadToken, NoClipChannel, Ok }

        /// <summary>
        /// Check the companion bot without posting anything: is it reachable, is the token
        /// valid, and does the server have a clips channel set. Powers the "Test bot" button.
        /// </summary>
        public static async Task<BotTest> VerifyBotAsync(string? ingestUrl, string? token)
        {
            ingestUrl = (ingestUrl ?? string.Empty).Trim();
            token = (token ?? string.Empty).Trim();
            if (ingestUrl.Length == 0 || token.Length == 0) return BotTest.NotConfigured;
            if (!ingestUrl.StartsWith("http", StringComparison.OrdinalIgnoreCase)) return BotTest.NotConfigured;

            try
            {
                var verifyUrl = new Uri(new Uri(ingestUrl), "/verify");   // /clip -> /verify on the same host
                using var req = new HttpRequestMessage(HttpMethod.Post, verifyUrl)
                {
                    Content = new StringContent("{}", Encoding.UTF8, "application/json"),
                };
                req.Headers.TryAddWithoutValidation("Authorization", "Bearer " + token);
                var resp = await _http.SendAsync(req);
                if ((int)resp.StatusCode == 401) return BotTest.BadToken;
                if (!resp.IsSuccessStatusCode) return BotTest.Unreachable;

                var body = await resp.Content.ReadAsStringAsync();
                bool hasChannel = false;
                try { hasChannel = Newtonsoft.Json.Linq.JObject.Parse(body).Value<bool?>("clipChannel") ?? false; }
                catch { /* treat unparseable as no channel */ }
                return hasChannel ? BotTest.Ok : BotTest.NoClipChannel;
            }
            catch { return BotTest.Unreachable; }
        }

        /// <summary>A recap through a plain webhook: the picture, or the text if there is none or it isn't taken.</summary>
        public static async Task<bool> PostRecapToWebhookAsync(string? webhookUrl, string recap, byte[]? picture, string? accent)
        {
            if (!LooksLikeWebhook(webhookUrl)) return false;
            if (picture is { Length: > 0 })
            {
                try
                {
                    using var body = RecapForm(recap, picture, accent);
                    using var resp = await _upload.PostAsync(webhookUrl!.Trim(), body);
                    if (resp.IsSuccessStatusCode) return true;
                }
                catch (HttpRequestException) { }
                catch { return false; }   // timed out: it may have arrived, so don't post it twice
            }
            return await PostAsync(webhookUrl, recap);
        }

        /// <summary>Discord's upload form: the message, and the picture its embed points at.</summary>
        internal static MultipartFormDataContent RecapForm(string recap, byte[] picture, string? accent)
        {
            int.TryParse((accent ?? "").TrimStart('#'), System.Globalization.NumberStyles.HexNumber, null, out int color);
            var message = new
            {
                embeds = new[] { new { title = "Stream Recap", color = color & 0xFFFFFF, image = new { url = "attachment://stream-recap.png" } } },
                attachments = new[] { new { id = 0, filename = "stream-recap.png", description = recap.Length > 1000 ? recap[..1000] : recap } },
            };
            var file = new ByteArrayContent(picture);
            file.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("image/png");
            return new MultipartFormDataContent
            {
                { new StringContent(Newtonsoft.Json.JsonConvert.SerializeObject(message), Encoding.UTF8, "application/json"), "payload_json" },
                { file, "files[0]", "stream-recap.png" },
            };
        }

        /// <summary>Fire-and-forget post; returns false if the URL is unusable or the send fails.</summary>
        public static async Task<bool> PostAsync(string? webhookUrl, string content)
        {
            webhookUrl = (webhookUrl ?? string.Empty).Trim();
            content = (content ?? string.Empty).Trim();
            if (!LooksLikeWebhook(webhookUrl) || content.Length == 0) return false;
            if (content.Length > 1900) content = content[..1900];   // Discord caps at 2000

            try
            {
                var json = Newtonsoft.Json.JsonConvert.SerializeObject(new { content });
                using var body = new StringContent(json, Encoding.UTF8, "application/json");
                var resp = await _http.PostAsync(webhookUrl, body);
                return resp.IsSuccessStatusCode;
            }
            catch { return false; }
        }
    }
}
