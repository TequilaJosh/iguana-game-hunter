using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using GameTracker.Models;

namespace GameTracker.Services
{
    /// <summary>
    /// The sound and video a Tavern Control effect plays when it starts. They take their turn in
    /// the same line as redeem alerts, so two never talk over each other or over the chat voice.
    /// </summary>
    public static class PackAlerts
    {
        /// <summary>Line the alert up to play. False when the effect has none (or its files are gone).</summary>
        public static bool Enqueue(PackEffectChoice c, SoundService sound)
        {
            var (snd, vid) = Files(c);
            if (snd == null && vid == null) return false;
            var vol = Math.Clamp(c.Volume, 0, 100);
            AlertQueue.Enqueue(AlertQueue.LengthOf(snd, vid), () => Play(snd, vid, vol, sound), audible: true);
            return true;
        }

        /// <summary>Play it now (the ▶ in Tavern Control's alert menu), skipping the line.</summary>
        public static string? PlayNow(PackEffectChoice c, SoundService sound)
        {
            var (snd, vid) = Files(c);
            if (snd == null && vid == null)
                return c.HasAlert ? "Its file isn't there any more — pick it again." : "No sound or video picked yet.";
            if (vid != null && !OverlayServer.IsRunning) return "The overlay isn't running, so the video can't show.";
            Play(snd, vid, Math.Clamp(c.Volume, 0, 100), sound);
            return null;
        }

        /// <summary>An alert already set up elsewhere in the app, to reuse on an effect.</summary>
        public sealed record Existing(string Group, string Name, string Sound, string Video, int Volume);

        /// <summary>
        /// Every alert already set up that has a sound or a video: sound alerts, redeems, gift
        /// alerts. The same files twice are listed once.
        /// </summary>
        public static List<Existing> ExistingAlerts() =>
            ExistingAlerts(SettingsService.LoadSoundAlerts(), SettingsService.LoadChatFeatures());

        public static List<Existing> ExistingAlerts(IEnumerable<SoundAlert> sounds, ChatFeatureSettings features)
        {
            static int Pct(double v) => (int)Math.Round(Math.Clamp(v, 0, 1) * 100);
            static string Clean(string? p) => string.IsNullOrWhiteSpace(p) ? string.Empty : p.Trim();
            var all = new List<Existing>();
            foreach (var a in sounds ?? Enumerable.Empty<SoundAlert>())
                all.Add(new("Sound alerts", a.Command, Clean(a.FilePath), string.Empty, Pct(a.Volume)));
            foreach (var r in features?.Redeems ?? new List<EffectRedeem>())
                all.Add(new("Redeems", r.Command, Clean(r.SoundPath), Clean(r.VideoPath), Pct(r.Volume)));
            foreach (var t in features?.CoinTiers ?? new List<CoinAlertTier>())
                all.Add(new("Gift alerts", string.IsNullOrWhiteSpace(t.Name) ? $"{t.MinCoins}+ coins" : t.Name,
                            Clean(t.SoundPath), string.Empty, Pct(t.Volume)));
            return all.Where(a => a.Sound.Length > 0 || a.Video.Length > 0)
                      .GroupBy(a => (a.Sound.ToLowerInvariant(), a.Video.ToLowerInvariant()))
                      .Select(g => g.First() with { Name = string.IsNullOrWhiteSpace(g.First().Name) ? FileName(g.First()) : g.First().Name.Trim() })
                      .ToList();
        }

        private static string FileName(Existing a) => Path.GetFileName(a.Video.Length > 0 ? a.Video : a.Sound);

        /// <summary>"!airhorn — airhorn.mp3" / "!boom — 🎬 boom.mp4 + 🔊 boom.wav", for the menu.</summary>
        public static string Describe(Existing a)
        {
            var parts = new List<string>();
            if (a.Video.Length > 0) parts.Add("\U0001F3AC " + Path.GetFileName(a.Video));
            if (a.Sound.Length > 0) parts.Add("\U0001F50A " + Path.GetFileName(a.Sound));
            return $"{a.Name}  —  {string.Join(" + ", parts)}";
        }

        private static (string? sound, string? video) Files(PackEffectChoice c)
        {
            var snd = PackEffectChoice.Media(c.SoundPath);
            var vid = PackEffectChoice.Media(c.VideoPath);
            return (snd != null && File.Exists(snd) ? snd : null, vid != null && File.Exists(vid) ? vid : null);
        }

        private static void Play(string? snd, string? vid, int vol, SoundService sound)
        {
            if (snd != null && !sound.Muted) sound.Play(snd, vol / 100.0);
            if (vid != null) OverlayServer.PlayVideo(OverlayServer.PickedVideoUrl(vid), vol);
            if (vid != null) StreamStatsService.CountVideo();
        }
    }
}
