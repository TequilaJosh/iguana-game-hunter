using System;
using System.Collections.Generic;
using System.Linq;

namespace GameTracker.Models
{
    /// <summary>A stream effect viewers can trigger by spending points.</summary>
    public class EffectRedeem
    {
        public string Command { get; set; } = string.Empty;   // e.g. "!confetti"
        public string Effect { get; set; } = "confetti";      // confetti | fireworks | shake | custom
        public int Cost { get; set; } = 100;
        public string SoundPath { get; set; } = string.Empty; // custom: optional sound (played in-app)
        public string ImagePath { get; set; } = string.Empty; // custom: optional image (shown on overlay)
        public string VideoPath { get; set; } = string.Empty; // optional video played on the overlay
        public HotkeyBinding? Hotkey { get; set; }            // optional global hotkey (fires free)
        public string MorphPreset { get; set; } = string.Empty; // optional streamer voice-morph to activate
        public double Volume { get; set; } = 1.0;

        // Fire when the command's bare word (no leading "!") appears anywhere in a message,
        // the way sound alerts can — not just as the first word. Whole words only, so a
        // redeem on "boom" fires on "that was boom" but not on "boombox". A mid-sentence
        // hit that the chatter can't afford stays silent instead of nagging them.
        public bool MatchAnywhere { get; set; } = false;

        // Up to five of each (RedeemMedia.Max): the first is Command / SoundPath / VideoPath above,
        // the rest are here. Any of the phrases sets the redeem off, once per message.
        public List<string> MorePhrases { get; set; } = new();
        public List<string> MoreSounds { get; set; } = new();
        public List<string> MoreVideos { get; set; } = new();

        // With several files: false = a random one each time, true = the next one each time.
        public bool MediaInOrder { get; set; } = false;

        [Newtonsoft.Json.JsonIgnore]
        public List<string> Phrases => Services.RedeemMedia.All(Command, MorePhrases);

        // Reach into the game itself (BizHawk): the id of a catalog effect, or of a memory
        // poke set up against a ROM. Empty = this redeem doesn't touch the game.
        public string GameEffect { get; set; } = string.Empty;

        // How long it should last, overriding the effect's own default. 0 = use the default.
        public double GameEffectSeconds { get; set; }

        // Extra arguments for the effect, "k=v,k=v" — e.g. which button to take away.
        public string GameEffectArgs { get; set; } = string.Empty;

        // Price in premium coins (earned from subs, gift subs and TikTok gifts). 0 = none.
        // When set it replaces the points price: the redeem costs premium coins only. A
        // premium redeem never fires mid-sentence — nobody should spend money by just
        // saying a word.
        public int PremiumCost { get; set; }
    }

    /// <summary>
    /// A gift-alert tier: when a gift's coin value reaches <see cref="MinCoins"/>, play its
    /// sound (and optional overlay effect). The highest-threshold matching tier wins.
    /// </summary>
    public class CoinAlertTier
    {
        public string Name { get; set; } = string.Empty;     // label shown on the feed, e.g. "Big gift"
        public int MinCoins { get; set; } = 1;               // inclusive coin threshold
        public string SoundPath { get; set; } = string.Empty; // sound to play (optional)
        public string VideoPath { get; set; } = string.Empty; // video to play on the overlay (optional)
        public double Volume { get; set; } = 1.0;
        public string Effect { get; set; } = string.Empty;   // "" | confetti | fireworks | shake
    }

    /// <summary>Streamer-configurable chat features: counts, chatters list, points, style, redeems.</summary>
    public class ChatFeatureSettings
    {
        // Chatter count header
        public bool ShowCount { get; set; } = true;
        public bool CountPerSource { get; set; } = false;   // false = cumulative
        public bool CountOnOverlay { get; set; } = true;    // false = streamer chat only

        // Active chatters list
        public bool ShowChattersOnOverlay { get; set; } = false;
        public int LurkMinutes { get; set; } = 5;           // active -> lurking after this idle time
        public int RemoveMinutes { get; set; } = 15;        // lurking -> removed after this much longer

        // Reply in chat (via Social Stream Ninja) with @mentions for requests/points/redeems.
        public bool ReplyInChat { get; set; } = true;

        // Say "@viewer redeemed …" in chat for a redeem set off by a word in a sentence. Off: it
        // still plays and pops up on the overlay. One typed as a command is always announced.
        public bool AnnounceSentenceRedeems { get; set; } = true;

        // Redeem videos: Game Hunter plays the soundtrack itself (and the overlay shows the
        // video muted), so it reaches the stream through Desktop Audio or an OBS capture of the
        // app (e.g. the Voice Morpher source) — no "Control audio via OBS" needed. On by default;
        // turn off only if OBS captures neither and you rely on the browser source's own audio.
        public bool VideoAudioThroughApp { get; set; } = true;

        // Alert spacing: how long the stage stays quiet after one alert ends before the next one
        // in line starts (redeems, Tavern Control alerts, gift alerts and sound alerts all share
        // the line). 0 = straight after each other, with only a short breath between.
        public double AlertGapSeconds { get; set; } = 0;

        // Global redeem cooldown: after any redeem (point or premium redeem, Tavern Control
        // effect, sound alert) nobody can redeem anything for this many seconds. 0 = off.
        public int RedeemCooldownSeconds { get; set; } = 0;

        // Points (on by default: 25 points every 5 minutes)
        public bool PointsEnabled { get; set; } = true;
        public string PointsName { get; set; } = "Points";
        public string BalanceCommand { get; set; } = "!points"; // change if it collides with another bot

        // Chatters who are never charged points or gems for redeems and Tavern Control effects.
        // Shown (and editable) in Chat Features, so every streamer can see who's on it. Starts with
        // TequilaJosh, Game Hunter's maker, for testing in streams; anyone can take the name off.
        public List<string> FreeUsers { get; set; } = new() { "TequilaJosh" };

        /// <summary>This chatter is on the never-charge list (any platform, case and a leading @ ignored).</summary>
        public bool IsFreeUser(string? user)
        {
            var name = (user ?? string.Empty).Trim().TrimStart('@');
            return name.Length > 0 && FreeUsers.Any(u =>
                Services.PointsService.SameName((u ?? string.Empty).Trim().TrimStart('@'), name));
        }
        public int PointsIntervalMinutes { get; set; } = 5;
        public int PointsPerInterval { get; set; } = 25;

        // Perks: first chatter of the stream + daily visit streaks (0 = off).
        public int FirstChatterBonus { get; set; } = 50;
        public int StreakBonusPerDay { get; set; } = 10;

        // Chat style
        public string ChatStyle { get; set; } = "log";      // log | boxes
        public List<string> BoxColors { get; set; } = new()
        {
            "#7cc44a", "#d4a437", "#4aa3c4", "#c44a7c", "#9146FF",
        };

        // Premium coins: a second currency paid for with real support — Twitch subs and
        // gift subs (by tier) and TikTok gifts (by coin value). Spent on redeems that carry
        // a premium price. Balances live in premium.json, every change in premium-ledger.log.
        public bool PremiumEnabled { get; set; } = false;
        public string PremiumName { get; set; } = "Gems";
        public string PremiumBalanceCommand { get; set; } = "!gems";
        public string PremiumGiveCommand { get; set; } = "!givegems";   // broadcaster/mods: !givegems <user> <n>
        public int PremiumTier1 { get; set; } = 100;   // Tier 1 and Prime subs (also TikTok subs)
        public int PremiumTier2 { get; set; } = 200;
        public int PremiumTier3 { get; set; } = 500;
        // Premium coins per TikTok coin (1 = a 100-coin gift pays 100). Fractions carry
        // over per viewer, so a rate under 1 still lets small gifts add up.
        public double PremiumPerTikTokCoin { get; set; } = 1.0;
        // Premium coins per Twitch bit cheered (1 = 100 bits pay 100). Fractions carry over too.
        public double PremiumPerBit { get; set; } = 1.0;
        // Kick subs and YouTube memberships have no Twitch tiers: one price each, paid to the
        // gifter per sub when gifted. -1 = the same as a Twitch Tier 1 sub.
        public int PremiumKickSub { get; set; } = -1;
        public int PremiumYouTubeMember { get; set; } = -1;
        // Premium coins per US dollar of a YouTube Super Chat. Other currencies are converted roughly.
        public double PremiumPerSuperChatDollar { get; set; } = 20.0;

        /// <summary>What one sub pays on this platform. An unknown tier counts as Tier 1.</summary>
        public int PremiumForSub(string? platform, int tier)
        {
            var p = (platform ?? string.Empty).ToLowerInvariant();
            if (p == "kick") return PremiumKickSub >= 0 ? PremiumKickSub : PremiumTier1;
            if (p.StartsWith("youtube", System.StringComparison.Ordinal))
                return PremiumYouTubeMember >= 0 ? PremiumYouTubeMember : PremiumTier1;
            return tier switch { 3 => PremiumTier3, 2 => PremiumTier2, _ => PremiumTier1 };
        }

        // Chat levels: a viewer goes up a level by sending enough messages or by being active in
        // chat long enough, whichever counter fills first, and each level pays premium coins
        // (while those are switched on). 0 on a counter switches that way up off.
        public bool LevelsEnabled { get; set; } = false;
        public int LevelStart { get; set; } = 1;        // the level everyone begins at
        public int LevelMessages { get; set; } = 50;    // messages per level
        public int LevelMinutes { get; set; } = 60;     // minutes active in chat per level
        public int LevelGems { get; set; } = 10;        // premium coins per level up
        public string LevelCommand { get; set; } = "!level";

        // Point redeems
        public List<EffectRedeem> Redeems { get; set; } = new();

        // Discord: post clips (the !clip command and any Twitch clip links dropped in
        // chat) to a channel. If a bot ingest URL + token are set, clips go to the
        // companion bot; otherwise they fall back to a plain webhook.
        public string DiscordWebhook { get; set; } = "";
        public bool PostClips { get; set; } = true;
        public string BotIngestUrl { get; set; } = "";     // e.g. https://your-host/clip
        public string BotIngestToken { get; set; } = "";   // matches the bot's INGEST_TOKEN

        // Tavern Tales: let chatters play the Discord bot's RPG from chat (via the bot).
        public bool RpgEnabled { get; set; } = false;

        // Gift alerts (TikTok gifts, etc.): tiered sound + effect by coin value.
        public bool GiftAlertsEnabled { get; set; } = true;
        public List<CoinAlertTier> CoinTiers { get; set; } = new()
        {
            new CoinAlertTier { Name = "Gift",      MinCoins = 1,    Effect = "" },
            new CoinAlertTier { Name = "Big gift",  MinCoins = 100,  Effect = "confetti" },
            new CoinAlertTier { Name = "Huge gift", MinCoins = 1000, Effect = "fireworks" },
        };

        // YouTube support, beside the coin tiers (MinCoins isn't used). A Super Chat with no sound or
        // effect of its own here takes them from the tier its dollars reach, as it always has.
        public CoinAlertTier SuperChatAlert { get; set; } = new() { Name = "Super Chat" };
        public CoinAlertTier MemberAlert { get; set; } = new() { Name = "New or gifted member", Effect = "confetti" };

        // The rest of what viewers do, on any platform that tells us. Nothing plays until the streamer
        // picks something. Bits with no file of their own use the coin tiers, gift subs the new sub's.
        public CoinAlertTier FollowAlert { get; set; } = new() { Name = "Follow" };
        public CoinAlertTier SubAlert { get; set; } = new() { Name = "Sub" };
        public CoinAlertTier GiftSubAlert { get; set; } = new() { Name = "Gift subs" };
        public CoinAlertTier BitsAlert { get; set; } = new() { Name = "Bits" };
        public CoinAlertTier RaidAlert { get; set; } = new() { Name = "Raid" };
        public CoinAlertTier ShareAlert { get; set; } = new() { Name = "Share" };

        // Show stream events (gifts, follows, subs) on the overlay activity feed + a toast.
        public bool EventFeedEnabled { get; set; } = true;
    }
}
