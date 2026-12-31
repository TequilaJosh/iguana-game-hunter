using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using Newtonsoft.Json;
using GameTracker.Models;

namespace GameTracker.Services
{
    /// <summary>Per-source chat connection settings, remembered between runs.</summary>
    public class ChatSettings
    {
        public string TwitchChannel { get; set; } = string.Empty;
        public bool TwitchLoginPromptOff { get; set; }               // "Don't ask again" about logging in for follow alerts
        public string SsnSession { get; set; } = string.Empty;
        public string RestreamToken { get; set; } = string.Empty;
        public string TikTokUser { get; set; } = string.Empty;       // @username; there's no sign-in for TikTok
        public bool TikTokUseFinity { get; set; }                    // read TikTok from the TikFinity app instead
        public string TikTokKeyEncrypted { get; set; } = string.Empty; // the streamer's own Euler Stream key (DPAPI)
        [JsonIgnore]
        public string TikTokSignKey
        {
            get
            {
                try
                {
                    return TikTokKeyEncrypted.Length == 0 ? string.Empty : System.Text.Encoding.UTF8.GetString(
                        System.Security.Cryptography.ProtectedData.Unprotect(Convert.FromBase64String(TikTokKeyEncrypted), null,
                            System.Security.Cryptography.DataProtectionScope.CurrentUser));
                }
                catch { return string.Empty; }   // copied from another PC: enter it again
            }
            set => TikTokKeyEncrypted = string.IsNullOrEmpty(value) ? string.Empty : Convert.ToBase64String(
                System.Security.Cryptography.ProtectedData.Protect(System.Text.Encoding.UTF8.GetBytes(value), null,
                    System.Security.Cryptography.DataProtectionScope.CurrentUser));
        }
        public bool AutoConnect { get; set; } = true; // connect saved sources when a session starts
        public double Opacity { get; set; } = 1.0;    // chat window transparency (0.25–1.0)
        public string SendTarget { get; set; } = "";  // outgoing SSN target platform ("" = all)
        public bool TrackerDock { get; set; }         // randomizer tracker docked under the chat
        public double TrackerDockHeight { get; set; } = 240; // how tall the streamer left it
    }

    /// <summary>Persists app settings (hotkeys, chat connections) to settings.json.</summary>
    public static class SettingsService
    {
        private static readonly string Folder = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            "LazerGuanas Game Hunter");
        private static readonly string SettingsFile = Path.Combine(Folder, "settings.json");
        private static readonly string BackupFile = SettingsFile + ".bak";   // the save before the last one

        private class AppSettings
        {
            public HotkeyConfig Hotkeys { get; set; } = new();
            public ChatSettings Chat { get; set; } = new();
            public List<string>? SuggestionTypes { get; set; } // null = use built-in defaults
            public List<string> SeedsApplied { get; set; } = new(); // bundled games already offered
            public List<SoundAlert> SoundAlerts { get; set; } = new(); // chat command -> sound file
            public bool SoundAlertsMatchAnywhere { get; set; }         // every alert fires mid-sentence
            public string SoundAlertsOutputDevice { get; set; } = ""; // "" = system default output
            public int OverlayPort { get; set; } = 3620; // port for the live OBS overlay server
            public int OverlayChatLines { get; set; } = 20; // chat lines shown on the overlay
            public string? OverlayLayout { get; set; } // JSON: per-element position/size/font (null = default)
            public string? OverlayPresets { get; set; } // JSON array of saved layout presets
            public ChatFeatureSettings Features { get; set; } = new(); // counts/chatters/points/style/redeems
            public List<TextPanel> TextPanels { get; set; } = new();   // custom OBS text overlays (max 5)
            public ThemeSettings Theme { get; set; } = new();          // app colour theme
            public List<ThemeSettings> CustomThemes { get; set; } = new(); // user-built palettes (Theme Builder)
            public ChatTtsSettings Tts { get; set; } = new();          // read chat aloud
            public List<StreamGoal> Goals { get; set; } = new();       // overlay goal bars
            public List<GameCounter> Counters { get; set; } = new();   // per-game on-stream counters
            public int MigrationRev { get; set; }                      // one-time defaults migrations applied
            public MorphSettings Morph { get; set; } = new();          // live mic voice morph
            public string? OverlayTicker { get; set; }                 // JSON: ticker banner config (null = default)
            public string? OverlayFrame { get; set; }                  // JSON: game frame border config (null = default)
            public List<WheelPreset> WheelPresets { get; set; } = new(); // reusable named challenge lists
            public List<WheelPreset> WheelGamePresets { get; set; } = new(); // named game-picker sets (by title)
            public List<TrackerSet> Trackers { get; set; } = new();    // randomizer item/quest boards
            public string TrackerActiveId { get; set; } = "";          // which board is on the dashboard
            public string? OverlayTracker { get; set; }                // JSON: tracker overlay config (null = default)
            public string? OverlayMenu { get; set; }                   // JSON: Tavern Control menu overlay config (null = default)
            public GameEffectSettings GameEffects { get; set; } = new(); // chat-controlled BizHawk effects
            public VoiceClipSettings VoiceClips { get; set; } = new(); // say "clip that" for a Twitch clip
        }

        // Replace initialized collections instead of appending to them — otherwise lists
        // with non-empty defaults (e.g. Features.BoxColors) duplicate on every load/save.
        private static readonly JsonSerializerSettings LoadSettings = new()
        {
            ObjectCreationHandling = ObjectCreationHandling.Replace,
        };

        // Settings are read and saved from several threads: the windows, the overlay's editors, and
        // the menu that looks at them every second. Everything below goes through this one lock, and
        // a change holds it from reading to saving (Exclusive), so two changes at once both stick.
        private static readonly object Gate = new();
        private static string? _lastGood;       // the text last read or saved without trouble
        private static bool _setAside;

        private readonly struct Hold : IDisposable { public void Dispose() => Monitor.Exit(Gate); }
        private static Hold Exclusive() { Monitor.Enter(Gate); return default; }

        private static AppSettings? Parse(string? text) =>
            string.IsNullOrWhiteSpace(text) ? null : JsonConvert.DeserializeObject<AppSettings>(text, LoadSettings);

        private static AppSettings LoadAll()
        {
            lock (Gate)
            {
                if (!File.Exists(SettingsFile)) return new AppSettings();
                string? text = null;
                try
                {
                    text = SafeFile.Read(SettingsFile);
                    if (Parse(text) is { } s) { _lastGood = text; return s; }
                }
                catch { /* below */ }

                // There are settings but they can't be read. Never carry on with the defaults if there's
                // anything better: the next thing saved would put them over everything the streamer set up.
                if (text != null && !_setAside) { _setAside = true; SafeFile.SetAside(SettingsFile); }
                try { if (Parse(_lastGood) is { } s) return s; } catch { }
                try { if (Parse(SafeFile.Read(BackupFile)) is { } s) return s; } catch { }
                return new AppSettings();
            }
        }

        private static void SaveAll(AppSettings s)
        {
            lock (Gate)
            {
                try
                {
                    var text = JsonConvert.SerializeObject(s, Formatting.Indented);
                    if (SafeFile.Write(SettingsFile, text, BackupFile)) { _lastGood = text; _setAside = false; }
                }
                catch { /* best-effort */ }
            }
        }

        // Ticker banner config as raw JSON (edited live in /ticker?edit), mirroring the layout.
        public static string? LoadOverlayTicker() => LoadAll().OverlayTicker;

        public static void SaveOverlayTicker(string? tickerJson)
        {
            using var hold = Exclusive();
            var s = LoadAll();
            s.OverlayTicker = tickerJson;
            SaveAll(s);
        }

        // Game frame border config as raw JSON (edited live in /frame?edit), same deal.
        public static string? LoadOverlayFrame() => LoadAll().OverlayFrame;

        public static void SaveOverlayFrame(string? frameJson)
        {
            using var hold = Exclusive();
            var s = LoadAll();
            s.OverlayFrame = frameJson;
            SaveAll(s);
        }

        // Randomizer tracker boards (item/quest checklists) and which one is showing.
        public static List<TrackerSet> LoadTrackers() => LoadAll().Trackers ?? new List<TrackerSet>();

        public static void SaveTrackers(List<TrackerSet> sets)
        {
            using var hold = Exclusive();
            var s = LoadAll();
            s.Trackers = sets ?? new List<TrackerSet>();
            SaveAll(s);
        }

        public static string LoadTrackerActiveId() => LoadAll().TrackerActiveId ?? "";

        public static void SaveTrackerActiveId(string? id)
        {
            using var hold = Exclusive();
            var s = LoadAll();
            s.TrackerActiveId = id ?? "";
            SaveAll(s);
        }

        /// <summary>Both at once — the tracker changes them together on every edit.</summary>
        public static void SaveTrackers(List<TrackerSet> sets, string? activeId)
        {
            using var hold = Exclusive();
            var s = LoadAll();
            s.Trackers = sets ?? new List<TrackerSet>();
            s.TrackerActiveId = activeId ?? "";
            SaveAll(s);
        }

        // Tracker overlay config as raw JSON (edited live in /tracker?edit), like the ticker.
        public static string? LoadOverlayMenu() => LoadAll().OverlayMenu;

        public static void SaveOverlayMenu(string? menuJson)
        {
            using var hold = Exclusive();
            var s = LoadAll();
            s.OverlayMenu = menuJson;
            SaveAll(s);
        }

        public static string? LoadOverlayTracker() => LoadAll().OverlayTracker;

        public static void SaveOverlayTracker(string? trackerJson)
        {
            using var hold = Exclusive();
            var s = LoadAll();
            s.OverlayTracker = trackerJson;
            SaveAll(s);
        }

        public static HotkeyConfig LoadHotkeys() => LoadAll().Hotkeys ?? new HotkeyConfig();

        public static void SaveHotkeys(HotkeyConfig hotkeys)
        {
            using var hold = Exclusive();
            var s = LoadAll();
            s.Hotkeys = hotkeys;
            SaveAll(s);
        }

        public static ChatSettings LoadChat() => LoadAll().Chat ?? new ChatSettings();

        public static void SaveChat(ChatSettings chat)
        {
            using var hold = Exclusive();
            var s = LoadAll();
            s.Chat = chat;
            SaveAll(s);
        }

        /// <summary>Saved suggestion types, or null if the user has never customized them.</summary>
        public static List<string>? LoadSuggestionTypes() => LoadAll().SuggestionTypes;

        public static void SaveSuggestionTypes(List<string> types)
        {
            using var hold = Exclusive();
            var s = LoadAll();
            s.SuggestionTypes = types;
            SaveAll(s);
        }

        public static List<string> LoadAppliedSeeds() => LoadAll().SeedsApplied ?? new List<string>();

        public static void SaveAppliedSeeds(List<string> keys)
        {
            using var hold = Exclusive();
            var s = LoadAll();
            s.SeedsApplied = keys;
            SaveAll(s);
        }

        public static List<WheelPreset> LoadWheelPresets() => LoadAll().WheelPresets ?? new List<WheelPreset>();

        public static void SaveWheelPresets(List<WheelPreset> presets)
        {
            using var hold = Exclusive();
            var s = LoadAll();
            s.WheelPresets = presets ?? new List<WheelPreset>();
            SaveAll(s);
        }

        public static List<WheelPreset> LoadWheelGamePresets() => LoadAll().WheelGamePresets ?? new List<WheelPreset>();

        public static void SaveWheelGamePresets(List<WheelPreset> presets)
        {
            using var hold = Exclusive();
            var s = LoadAll();
            s.WheelGamePresets = presets ?? new List<WheelPreset>();
            SaveAll(s);
        }

        public static List<SoundAlert> LoadSoundAlerts() => LoadAll().SoundAlerts ?? new List<SoundAlert>();

        public static void SaveSoundAlerts(List<SoundAlert> alerts)
        {
            using var hold = Exclusive();
            var s = LoadAll();
            s.SoundAlerts = alerts;
            SaveAll(s);
        }

        /// <summary>Global override: every alert fires mid-sentence, not just as the first word.</summary>
        public static bool LoadSoundAlertsMatchAnywhere() => LoadAll().SoundAlertsMatchAnywhere;

        public static void SaveSoundAlertsMatchAnywhere(bool on)
        {
            using var hold = Exclusive();
            var s = LoadAll();
            s.SoundAlertsMatchAnywhere = on;
            SaveAll(s);
        }

        /// <summary>Output device alerts play to ("" = system default).</summary>
        public static string LoadSoundAlertsOutputDevice() => LoadAll().SoundAlertsOutputDevice ?? "";

        public static void SaveSoundAlertsOutputDevice(string? device)
        {
            using var hold = Exclusive();
            var s = LoadAll();
            s.SoundAlertsOutputDevice = device ?? "";
            SaveAll(s);
        }

        /// <summary>TCP port for the live OBS overlay server (defaults to 3620).</summary>
        public static int LoadOverlayPort()
        {
            int p = LoadAll().OverlayPort;
            return (p is >= 1 and <= 65535) ? p : 3620;
        }

        public static void SaveOverlayPort(int port)
        {
            using var hold = Exclusive();
            var s = LoadAll();
            s.OverlayPort = (port is >= 1 and <= 65535) ? port : 3620;
            SaveAll(s);
        }

        /// <summary>How many chat lines the OBS overlay shows (clamped 5–100, default 20).</summary>
        public static int LoadOverlayChatLines()
        {
            int n = LoadAll().OverlayChatLines;
            return (n is >= 5 and <= 100) ? n : 20;
        }

        public static void SaveOverlayChatLines(int lines)
        {
            using var hold = Exclusive();
            var s = LoadAll();
            s.OverlayChatLines = (lines is >= 5 and <= 100) ? lines : 20;
            SaveAll(s);
        }

        /// <summary>Saved overlay layout JSON (per-element position/size/font), or null for the default.</summary>
        public static string? LoadOverlayLayout() => LoadAll().OverlayLayout;

        public static void SaveOverlayLayout(string? layoutJson)
        {
            using var hold = Exclusive();
            var s = LoadAll();
            s.OverlayLayout = layoutJson;
            SaveAll(s);
        }

        /// <summary>Saved overlay layout presets (JSON array), or null if none.</summary>
        public static string? LoadOverlayPresets() => LoadAll().OverlayPresets;

        public static void SaveOverlayPresets(string? presetsJson)
        {
            using var hold = Exclusive();
            var s = LoadAll();
            s.OverlayPresets = presetsJson;
            SaveAll(s);
        }

        /// <summary>One-time default migrations for users updating from older versions.</summary>
        public static void RunMigrations()
        {
            using var hold = Exclusive();
            var s = LoadAll();
            if (s.MigrationRev >= 4) return;

            if (s.MigrationRev < 1)
            {
                // Rev 1: points became on-by-default at 25 per 5 min. Flip users still on the
                // old shipped default (off @ 10) — anyone who customized keeps their numbers.
                s.Features ??= new ChatFeatureSettings();
                if (!s.Features.PointsEnabled)
                {
                    s.Features.PointsEnabled = true;
                    if (s.Features.PointsPerInterval == 10) s.Features.PointsPerInterval = 25;
                }
            }

            if (s.MigrationRev < 2)
            {
                // Rev 2: TTS max spoken length default went 200 -> 500 (long messages were
                // audibly cutting off). Only bump users still on the old shipped default.
                s.Tts ??= new ChatTtsSettings();
                if (s.Tts.MaxChars == 200) s.Tts.MaxChars = 500;
            }

            // Rev 3: redeem video sound through Game Hunter became on-by-default. v1.0.85
            // shipped it off (and saved that), so anyone with it off is on the old default —
            // turn it on once; it stays whatever the streamer picks after this.
            if (s.MigrationRev < 3)
            {
                s.Features ??= new ChatFeatureSettings();
                s.Features.VideoAudioThroughApp = true;
            }

            // Rev 4: the chaos vote's default went 25 -> 30 seconds. Only the old shipped
            // default moves; a time the streamer picked themselves stays.
            if (s.MigrationRev < 4 && s.GameEffects is { VoteSeconds: 25 }) s.GameEffects.VoteSeconds = 30;

            s.MigrationRev = 4;
            SaveAll(s);
        }

        /// <summary>Chat-controlled game effects (the BizHawk bridge).</summary>
        public static GameEffectSettings LoadGameEffects()
        {
            var set = LoadAll().GameEffects ?? new GameEffectSettings();
            set.FollowAnyGamePrices();
            set.SplitFe8HackChoices();
            return set;
        }

        public static void SaveGameEffects(GameEffectSettings effects)
        {
            using var hold = Exclusive();
            var s = LoadAll();
            s.GameEffects = effects;
            SaveAll(s);
        }

        public static ChatFeatureSettings LoadChatFeatures()
        {
            var f = LoadAll().Features ?? new ChatFeatureSettings();
            // Repair files written before the append-duplication fix (cap is 10 colors).
            if (f.BoxColors.Count > 10)
                f.BoxColors = f.BoxColors.GetRange(0, 10);
            return f;
        }

        public static void SaveChatFeatures(ChatFeatureSettings features)
        {
            using var hold = Exclusive();
            var s = LoadAll();
            s.Features = features;
            SaveAll(s);
        }

        public static List<TextPanel> LoadTextPanels() => LoadAll().TextPanels ?? new List<TextPanel>();

        public static void SaveTextPanels(List<TextPanel> panels)
        {
            using var hold = Exclusive();
            var s = LoadAll();
            s.TextPanels = panels;
            SaveAll(s);
        }

        public static ThemeSettings LoadTheme() => LoadAll().Theme ?? new ThemeSettings();

        public static void SaveTheme(ThemeSettings theme)
        {
            using var hold = Exclusive();
            var s = LoadAll();
            s.Theme = theme;
            SaveAll(s);
        }

        /// <summary>User-built palettes from the overlay Theme Builder.</summary>
        public static List<ThemeSettings> LoadCustomThemes() => LoadAll().CustomThemes ?? new();

        /// <summary>Add or replace a custom theme by name (case-insensitive) and persist.</summary>
        public static void SaveCustomTheme(ThemeSettings theme)
        {
            if (theme == null || string.IsNullOrWhiteSpace(theme.PresetName)) return;
            using var hold = Exclusive();
            var s = LoadAll();
            s.CustomThemes ??= new();
            s.CustomThemes.RemoveAll(t => string.Equals(t.PresetName, theme.PresetName, StringComparison.OrdinalIgnoreCase));
            s.CustomThemes.Add(theme);
            SaveAll(s);
        }

        /// <summary>Remove a custom theme by name and persist.</summary>
        public static void DeleteCustomTheme(string name)
        {
            if (string.IsNullOrWhiteSpace(name)) return;
            using var hold = Exclusive();
            var s = LoadAll();
            if (s.CustomThemes == null) return;
            s.CustomThemes.RemoveAll(t => string.Equals(t.PresetName, name, StringComparison.OrdinalIgnoreCase));
            SaveAll(s);
        }

        public static MorphSettings LoadMorph() => LoadAll().Morph ?? new MorphSettings();

        public static void SaveMorph(MorphSettings morph)
        {
            using var hold = Exclusive();
            var s = LoadAll();
            s.Morph = morph;
            SaveAll(s);
        }

        public static VoiceClipSettings LoadVoiceClips() => LoadAll().VoiceClips ?? new VoiceClipSettings();

        public static void SaveVoiceClips(VoiceClipSettings voiceClips)
        {
            using var hold = Exclusive();
            var s = LoadAll();
            s.VoiceClips = voiceClips;
            SaveAll(s);
        }

        public static List<StreamGoal> LoadGoals() => LoadAll().Goals ?? new List<StreamGoal>();

        public static void SaveGoals(List<StreamGoal> goals)
        {
            using var hold = Exclusive();
            var s = LoadAll();
            s.Goals = goals;
            SaveAll(s);
        }

        public static List<GameCounter> LoadCounters()
        {
            var list = LoadAll().Counters ?? new List<GameCounter>();
            foreach (var c in list) c.MigrateLegacy();   // upgrade v1.0.55/56 single-value counters
            return list;
        }

        public static void SaveCounters(List<GameCounter> counters)
        {
            using var hold = Exclusive();
            var s = LoadAll();
            s.Counters = counters;
            SaveAll(s);
        }

        public static ChatTtsSettings LoadTts()
        {
            var t = LoadAll().Tts ?? new ChatTtsSettings();
            // Seed the editable bad-word list with the defaults the first time only,
            // so a streamer who deliberately clears it doesn't get it re-filled.
            if (!t.BadWordsInit)
            {
                t.BadWords = new List<string>(BadWordDefaults.Words);
                t.BadWordsInit = true;
            }
            return t;
        }

        public static void SaveTts(ChatTtsSettings tts)
        {
            using var hold = Exclusive();
            var s = LoadAll();
            s.Tts = tts;
            SaveAll(s);
        }
    }
}
