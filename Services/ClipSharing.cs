using System;
using GameTracker.Models;

namespace GameTracker.Services
{
    /// <summary>Posts a clip to the streamer's Discord, for chat's !clip and the voice command alike.</summary>
    public static class ClipSharing
    {
        /// <summary>
        /// Fire-and-forget. Prefers the companion bot's ingest endpoint when configured;
        /// otherwise falls back to a plain channel webhook.
        /// </summary>
        public static void Post(ChatFeatureSettings features, string user, string? url, string? note, string type)
        {
            if (!string.IsNullOrWhiteSpace(features.BotIngestUrl) &&
                !string.IsNullOrWhiteSpace(features.BotIngestToken))
            {
                _ = DiscordService.PostClipToBotAsync(features.BotIngestUrl, features.BotIngestToken,
                    new { user, url, note, type });
                return;
            }
            if (DiscordService.LooksLikeWebhook(features.DiscordWebhook))
            {
                var tail = string.IsNullOrEmpty(note) ? "" : $" — {note}";
                var body = url != null
                    ? $"🎬 **{user}** shared a clip{tail}:\n{url}"
                    : $"🎬 **{user}** clipped this moment{(string.IsNullOrEmpty(note) ? "" : $": {note}")} — {DateTime.Now:h:mm tt}";
                _ = DiscordService.PostAsync(features.DiscordWebhook, body);
            }
        }
    }
}
