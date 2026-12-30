using System.IO;
using System.Reflection;
using Newtonsoft.Json.Linq;

namespace GameTracker.Services.Chat
{
    /// <summary>
    /// Keys built into the app from chat-keys.json, which is kept out of the public repository
    /// (release builds write it from the repository's secrets). A build without the file works,
    /// just without YouTube sign-in and with TikTok's more limited shared signer.
    /// </summary>
    internal static class ChatKeys
    {
        public static readonly string YouTubeClientSecret, TikTokSignKey;

        static ChatKeys()
        {
            string youtube = string.Empty, tiktok = string.Empty;
            try
            {
                using var s = Assembly.GetExecutingAssembly().GetManifestResourceStream("chat-keys.json");
                if (s != null)
                {
                    using var r = new StreamReader(s);
                    var o = JObject.Parse(r.ReadToEnd());
                    youtube = ((string?)o["youtubeClientSecret"] ?? string.Empty).Trim();
                    tiktok = ((string?)o["tiktokSignKey"] ?? string.Empty).Trim();
                }
            }
            catch { /* as if there were none */ }
            YouTubeClientSecret = youtube;
            TikTokSignKey = tiktok;
        }
    }
}
