using System.IO;
using System;
using GameTracker.Models;

namespace GameTracker.Services
{
    /// <summary>
    /// Which sound, video and effect a follow, sub, gift, raid… plays. Each kind has a row of its
    /// own in the alerts window. Bits and Super Chats without a file of their own use the gift tier
    /// they reach, and gift subs use the new sub's.
    /// </summary>
    public static class EventAlerts
    {
        /// <summary>The effect that says "nothing", for the rows where blank means "same as…".</summary>
        public const string NoEffect = "none";

        public sealed record Alert(string Sound, string Video, double Volume, string Effect)
        {
            public bool IsEmpty => Sound.Length == 0 && Video.Length == 0 && Effect.Length == 0;
        }

        /// <summary>What this event plays, or null for nothing.</summary>
        /// <param name="tier">The gift tier it reaches, for gifts.</param>
        public static Alert? For(ChatFeatureSettings f, ChatMessage m, CoinAlertTier? tier)
        {
            if (!f.GiftAlertsEnabled) return null;
            bool youtube = m.Platform.StartsWith("youtube", StringComparison.OrdinalIgnoreCase);
            var a = m.EventKind switch
            {
                ChatEventKind.Follow => Mix(f.FollowAlert, null),
                ChatEventKind.Share => Mix(f.ShareAlert, null),
                ChatEventKind.Raid => Mix(f.RaidAlert, null),
                // Whoever received a gifted sub (or a pack we'll hear about sub by sub): the gift itself has the alert.
                ChatEventKind.Subscribe when m.PaysNoPremium => null,
                ChatEventKind.Subscribe when youtube => Mix(f.MemberAlert, null),
                ChatEventKind.Subscribe => m.GiftSubCount > 0 ? Mix(f.GiftSubAlert, f.SubAlert) : Mix(f.SubAlert, null),
                ChatEventKind.Gift when m.Bits > 0 => Mix(f.BitsAlert, tier),
                ChatEventKind.Gift when youtube && m.GiftName.Contains("Super", StringComparison.Ordinal) => SuperChat(f.SuperChatAlert, tier),
                ChatEventKind.Gift => Mix(tier, null),
                _ => null,
            };
            return a == null || a.IsEmpty ? null : a;
        }

        /// <summary>A Super Chat with nothing set up anywhere still gets some confetti.</summary>
        public static Alert SuperChat(CoinAlertTier? own, CoinAlertTier? tier)
        {
            var a = Mix(own, tier);
            return a.IsEmpty && string.IsNullOrWhiteSpace(own?.Effect) ? a with { Effect = "confetti" } : a;
        }

        /// <summary>
        /// Its own files if it has any, else the other's. The sound and video go together, so one
        /// row's video never plays over another row's sound.
        /// </summary>
        public static Alert Mix(CoinAlertTier? own, CoinAlertTier? other)
        {
            var (snd, vid) = (There(own?.SoundPath), There(own?.VideoPath));
            double vol = own?.Volume ?? 1;
            if (snd.Length == 0 && vid.Length == 0 && other != null)
                (snd, vid, vol) = (There(other.SoundPath), There(other.VideoPath), other.Volume);
            var effect = (string.IsNullOrWhiteSpace(own?.Effect) ? other?.Effect : own!.Effect)?.Trim() ?? string.Empty;
            if (effect == NoEffect) effect = string.Empty;
            return new Alert(snd, vid, Math.Clamp(vol, 0, 1), effect);
        }

        // A file that's been moved or deleted counts as not set.
        private static string There(string? path) =>
            string.IsNullOrWhiteSpace(path) || !File.Exists(path.Trim()) ? string.Empty : path.Trim();
    }
}
