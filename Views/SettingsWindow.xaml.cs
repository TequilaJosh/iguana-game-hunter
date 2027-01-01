using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using GameTracker.Models;
using GameTracker.Services;
using Newtonsoft.Json.Linq;

namespace GameTracker.Views
{
    /// <summary>Consolidated settings hub: Appearance (theme), Chat, and Overlay.</summary>
    public partial class SettingsWindow : Window
    {
        private ThemeSettings _theme;
        private bool _ready;
        private TextPanelsWindow? _textPanelsWindow;
        private readonly TtsService _ttsTest = new();
        private const string DefaultOutputLabel = "Default (system output)";
        private List<VoiceProfile> _profiles = new();

        // The chosen TTS output device ("" = system default).
        private string SelectedTtsOutput()
        {
            var s = TtsOutput.SelectedItem as string;
            return string.IsNullOrEmpty(s) || s == DefaultOutputLabel ? string.Empty : s;
        }
        private readonly List<(string label, Func<ThemeSettings, string> get, Action<ThemeSettings, string> set)> _slots;

        public SettingsWindow()
        {
            InitializeComponent();
            _theme = Clone(ThemeService.Current);

            _slots = new()
            {
                ("Accent",           t => t.Accent,     (t, v) => t.Accent = v),
                ("Accent (deep)",    t => t.AccentDeep, (t, v) => t.AccentDeep = v),
                ("Accent 2 (amber)", t => t.Accent2,    (t, v) => t.Accent2 = v),
                ("Background",       t => t.BgBase,     (t, v) => t.BgBase = v),
                ("Background lines", t => t.BgTile,     (t, v) => t.BgTile = v),
            };

            PresetList.ItemsSource = BuildPresetVms();
            BuildCustomRows();

            // Chat
            var chat = SettingsService.LoadChat();
            AutoConnectCheck.IsChecked = chat.AutoConnect;
            OpacitySlider.Value = chat.Opacity is >= 0.25 and <= 1.0 ? chat.Opacity : 1.0;

            // Text to speech
            var tts = SettingsService.LoadTts();
            _profiles = TtsService.AllProfiles(tts.Custom);
            TtsVoice.ItemsSource = _profiles;
            var match = _profiles.FirstOrDefault(p => p.Voice == tts.Voice && p.Effect == tts.Effect)
                        ?? _profiles.FirstOrDefault();
            TtsVoice.SelectedItem = match;
            TtsOutput.Items.Clear();
            TtsOutput.Items.Add(DefaultOutputLabel);
            foreach (var d in TtsService.OutputDevices()) TtsOutput.Items.Add(d);
            TtsOutput.SelectedItem = !string.IsNullOrEmpty(tts.OutputDevice) && TtsOutput.Items.Contains(tts.OutputDevice)
                ? tts.OutputDevice : DefaultOutputLabel;
            TtsEnabled.IsChecked = tts.Enabled;
            TtsPerChatter.IsChecked = tts.PerChatterVoices;
            TtsRate.Value = tts.Rate;
            TtsVolume.Value = tts.Volume;
            TtsReadName.IsChecked = tts.ReadName;
            TtsSkipCommands.IsChecked = tts.SkipCommands;
            TtsSkipRedeems.IsChecked = tts.SkipRedeemMessages;
            TtsSkipLinks.IsChecked = tts.SkipLinks;
            TtsSkipEmotes.IsChecked = tts.SkipEmotes;
            TtsBleepBadWords.IsChecked = tts.BleepBadWords;
            TtsIgnoreUsers.Text = string.Join(", ", tts.IgnoreUsers);
            TtsIgnoreKeywords.Text = string.Join(", ", tts.IgnoreKeywords);
            TtsBadWords.Text = string.Join(", ", tts.BadWords);
            TtsMaxChars.Text = tts.MaxChars.ToString();
            UpdateVoicePickerState();

            // Overlay
            PortBox.Text = OverlayServer.Port.ToString();
            ChatLinesBox.Text = SettingsService.LoadOverlayChatLines().ToString();
            UpdateOverlayStatus();
            RenderTickerPreview();

            _ready = true;
        }

        // ---- left nav ----

        private void Nav_Click(object sender, RoutedEventArgs e)
        {
            // Editor entries open their own editor rather than switching an inline panel,
            // so they keep the current page visible behind the editor window.
            if (sender == NavPoints) { OpenFeatures(true); return; }
            if (sender == NavVoiceMorph) { VoiceMorph_Click(sender, e); return; }
            if (sender == NavVoiceClips) { VoiceClips_Click(sender, e); return; }
            if (sender == NavGoals) { Goals_Click(sender, e); return; }
            if (sender == NavCounters) { Counters_Click(sender, e); return; }
            if (sender == NavTracker) { Tracker_Click(sender, e); return; }
            if (sender == NavTextOverlays) { TextPanels_Click(sender, e); return; }

            NavAppearance.Tag = NavChat.Tag = NavVoice.Tag = NavAlerts.Tag = NavTavern.Tag = NavOverlay.Tag =
                NavHelp.Tag = NavBackup.Tag = NavHotkeys.Tag = null;
            PanelAppearance.Visibility = PanelChat.Visibility = PanelVoice.Visibility =
                PanelAlerts.Visibility = PanelTavern.Visibility = PanelOverlay.Visibility = PanelHelp.Visibility = PanelBackup.Visibility = PanelHotkeys.Visibility = Visibility.Collapsed;

            if (sender == NavVoice) { NavVoice.Tag = "active"; PanelVoice.Visibility = Visibility.Visible; }
            else if (sender == NavAlerts) { NavAlerts.Tag = "active"; PanelAlerts.Visibility = Visibility.Visible; }
            else if (sender == NavTavern) { NavTavern.Tag = "active"; PanelTavern.Visibility = Visibility.Visible; }
            else if (sender == NavAppearance) { NavAppearance.Tag = "active"; PanelAppearance.Visibility = Visibility.Visible; }
            else if (sender == NavOverlay) { NavOverlay.Tag = "active"; PanelOverlay.Visibility = Visibility.Visible; RenderTickerPreview(); }
            else if (sender == NavBackup) { NavBackup.Tag = "active"; PanelBackup.Visibility = Visibility.Visible; }
            else if (sender == NavHotkeys)
            {
                NavHotkeys.Tag = "active"; PanelHotkeys.Visibility = Visibility.Visible;
                BuildHotkeys();
            }
            else if (sender == NavHelp)
            {
                NavHelp.Tag = "active"; PanelHelp.Visibility = Visibility.Visible;
                BuildHelp();
            }
            else { NavChat.Tag = "active"; PanelChat.Visibility = Visibility.Visible; }
        }

        // ---- how-to guides ----

        private bool _helpBuilt;
        // Section title → an action that expands it and scrolls it into view (for deep-links).
        private readonly Dictionary<string, Action> _helpSections =
            new(StringComparer.OrdinalIgnoreCase);
        public const string VoiceMorphObsSection = "Voice Morph → OBS (get it on stream)";
        public const string GameEffectsSection = "Chat plays the game (BizHawk) — what you need";

        /// <summary>Open the How-To page and jump to a section by title (used by editors' help buttons).</summary>
        public void ShowHelpSection(string title)
        {
            Nav_Click(NavHelp, new RoutedEventArgs());   // switch to the How-To page + build it
            Activate();
            if (_helpSections.TryGetValue(title, out var open))
                Dispatcher.BeginInvoke(open, System.Windows.Threading.DispatcherPriority.Loaded);
        }

        private void BuildHelp()
        {
            if (_helpBuilt) return;
            _helpBuilt = true;

            // Collapsible sections: a clickable "▸ title" header revealing its steps.
            var sections = new List<(TextBlock header, StackPanel panel, string title)>();
            StackPanel? current = null;

            void SetOpen((TextBlock header, StackPanel panel, string title) s, bool open)
            {
                s.panel.Visibility = open ? Visibility.Visible : Visibility.Collapsed;
                s.header.Text = (open ? "▾  " : "▸  ") + s.title;
            }

            void Section(string title)
            {
                var header = new TextBlock
                {
                    Text = "▸  " + title,
                    Foreground = (System.Windows.Media.Brush)FindResource("ThemeAccent"),
                    FontSize = 14, FontWeight = FontWeights.Bold, Margin = new Thickness(0, 10, 0, 3),
                    TextWrapping = TextWrapping.Wrap,
                    Cursor = System.Windows.Input.Cursors.Hand,
                };
                var panel = new StackPanel
                {
                    Visibility = Visibility.Collapsed,
                    Margin = new Thickness(6, 0, 0, 6),
                };
                var entry = (header, panel, title);
                sections.Add(entry);
                header.MouseLeftButtonUp += (_, _) =>
                    SetOpen(entry, panel.Visibility != Visibility.Visible);
                HelpContent.Children.Add(header);
                HelpContent.Children.Add(panel);
                current = panel;
                // Register a deep-link opener: expand this section and scroll it into view.
                _helpSections[title] = () => { SetOpen(entry, true); header.BringIntoView(); };
            }

            void Add(UIElement el)
            {
                if (current != null) current.Children.Add(el);
                else HelpContent.Children.Add(el);
            }
            void Body(string text)
            {
                Add(new TextBlock
                {
                    Text = text,
                    Foreground = Brush("#c4d4a8"), FontSize = 12, TextWrapping = TextWrapping.Wrap,
                    LineHeight = 17, Margin = new Thickness(0, 0, 0, 4),
                });
            }
            void Step(int n, string text)
            {
                var tb = new TextBlock
                {
                    TextWrapping = TextWrapping.Wrap, FontSize = 12, LineHeight = 17,
                    Margin = new Thickness(8, 1, 0, 1),
                };
                tb.Inlines.Add(new System.Windows.Documents.Run($"{n}.  ")
                {
                    Foreground = (System.Windows.Media.Brush)FindResource("ThemeAccent"),
                    FontWeight = FontWeights.Bold,
                });
                tb.Inlines.Add(new System.Windows.Documents.Run(text) { Foreground = Brush("#e8e0c4") });
                Add(tb);
            }
            void Img(string file)
            {
                try
                {
                    var img = new System.Windows.Controls.Image
                    {
                        Source = new System.Windows.Media.Imaging.BitmapImage(
                            new Uri($"pack://application:,,,/Docs/Screens/{file}")),
                        MaxWidth = 420,
                        HorizontalAlignment = HorizontalAlignment.Left,
                        Stretch = System.Windows.Media.Stretch.Uniform,
                    };
                    System.Windows.Media.RenderOptions.SetBitmapScalingMode(
                        img, System.Windows.Media.BitmapScalingMode.HighQuality);
                    Add(new Border
                    {
                        Child = img,
                        BorderBrush = (System.Windows.Media.Brush)FindResource("ThemeBorder"),
                        BorderThickness = new Thickness(1),
                        CornerRadius = new CornerRadius(4),
                        Margin = new Thickness(8, 6, 0, 6),
                        HorizontalAlignment = HorizontalAlignment.Left,
                    });
                }
                catch { /* screenshot missing — text still stands alone */ }
            }

            HelpContent.Children.Add(new TextBlock
            {
                Text = "How to use LazerGuanas Game Hunter",
                Foreground = Brush("#e8e0c4"), FontSize = 16, FontWeight = FontWeights.Bold,
                Margin = new Thickness(0, 0, 0, 2),
            });
            HelpContent.Children.Add(new TextBlock
            {
                Text = "Click a section to expand it. Hover most controls for a tooltip too.",
                Foreground = Brush("#7a9070"), FontSize = 11, TextWrapping = TextWrapping.Wrap,
            });

            var btnRow = new StackPanel
            {
                Orientation = Orientation.Horizontal, Margin = new Thickness(0, 8, 0, 4),
            };
            Button MiniBtn(string label)
            {
                var b = new Button { Content = label, Style = (Style)FindResource("Btn"),
                                     Margin = new Thickness(0, 0, 7, 0), Padding = new Thickness(9, 3, 9, 3) };
                btnRow.Children.Add(b);
                return b;
            }
            MiniBtn("Expand all").Click += (_, _) => { foreach (var s in sections) SetOpen(s, true); };
            MiniBtn("Collapse all").Click += (_, _) => { foreach (var s in sections) SetOpen(s, false); };
            HelpContent.Children.Add(btnRow);

            Section("The board (Dormant / Hunting / Devoured)");
            Body("Your games live in three columns, and a game's whole life happens by moving across them:");
            Step(1, "DORMANT is the backlog — games you own or plan to play but haven't started.");
            Step(2, "HUNTING is what you're actively playing. Press ▶ Start on a card to begin a timed session; the card moves here automatically.");
            Step(3, "DEVOURED is finished games. Drag a card there (or right-click → Move to DEVOURED) and give it a ★ rating from the card.");
            Step(4, "Drag cards between columns any time, right-click a card for the full menu, and click a card to open its details, notes, and rating.");

            Section("Adding games");
            Step(1, "Click + Add Game (top-right) and fill in the title — platform, who suggested it, and a suggestion type are optional but searchable later.");
            Step(2, "Viewers can add games for you: anyone typing !request <game> in chat adds it straight to Dormant (duplicates are ignored), with a confirmation toast on the overlay.");

            Section("Sessions & the stream timer");
            Step(1, "Press ▶ Start on a Hunting game. The session timer starts and shows in the Now Playing block on your OBS overlay.");
            Step(2, "Press ■ Stop when you're done — playtime is added to the game's total. Your total hours show on each card.");
            Step(3, "Starting a session also auto-connects your saved chats (toggle in Settings → Chat) and counts the game in your Stream Stats.");

            Section("The challenge wheel");
            Step(1, "Right-click a game → 🎡 Wheel (or use the Spin button in the top bar).");
            Step(2, "Add your own challenge entries, set how many the wheel holds at once (\"max on wheel\"), and hit Randomize to shuffle from your full pool.");
            Step(3, "Spin! Landed challenges are removed from rotation, replaced by unused ones, and appear on the overlay's Challenges block in real time — even before a session starts.");

            Section("Chat — connecting");
            Img("chat.png");
            Step(1, "Open Chat from the top bar. Every source can run at once — use any or all.");
            Step(2, "TW (Twitch): type just your channel name and Connect to read chat, no log in needed. Press Log in to send messages and replies too: it shows a code, you approve it on Twitch, and it's the same log in Voice Clips uses. It also lets Game Hunter see new follows on your own channel. If you logged in with an older version, the button says \"Log in again\": press it once to allow follows too.");
            Step(3, "YT (YouTube): press Log in, pick the Google account you stream on in your browser, and approve. Your live chat connects by itself when you go live. It reads chat, Super Chats, Super Stickers and memberships (new, renewed and gifted), and pays gems for them.");
            Step(4, "TT (TikTok): TikTok has no log in for apps like this, so type your @username and Connect while you're live. That reads chat, gifts, subs, follows and shares, and pays gems for gifts and subs. If TikTok won't connect, run the TikFinity app on this PC and tick \"Use the TikFinity app instead\". Sending to TikTok needs Social Stream Ninja.");
            Step(5, "KI (Kick): press Log in and approve it on Kick in your browser. Your chat, follows, subs, gifted subs and KICKs come straight from Kick, and messages and replies go back to it. If it won't connect, look in Settings → Backup → Connection log.");
            Step(6, "SSN (Social Stream Ninja): one session ID brings in every platform SSN supports (YouTube, TikTok, Kick and more). See the next section for the one-time setup.");
            Step(7, "RS (Restream): paste an access token from a Restream app if you use their service.");
            Step(8, "\"Auto-connect when a game session starts\" (Settings → Chat) reconnects your saved sources every time you press Start — set it and forget it.");

            Section("Chat — Social Stream Ninja setup (one-time)");
            Body("Social Stream Ninja (SSN) merges chat from every platform — YouTube, TikTok, Kick and more — into one feed. It runs as a browser extension OR the SSN desktop app; either one works, you just need to open its settings screen once.");
            Step(1, "In SSN, open \"Global settings and tools\" (the 🛠 options screen).");
            Img("ssn-settings.png");
            Step(2, "Open \"Experimental Features\" near the top. The two switches you need live HERE — not under Mechanics.");
            Step(3, "Turn ON \"Enable remote API control of extension\" — this lets Game Tracker send commands, including your send-to-all chat messages.");
            Step(4, "Turn ON \"Send chat messages to API server (for external listeners)\" — the key switch that pipes chat into the app; without it, no chat arrives.");
            Img("ssn-api.png");
            Step(5, "Copy the session ID from your SSN dock URL (the part after session=) into the SSN box in Game Tracker and Connect.");
            Body("The other SSN screens (Mechanics, etc.) don't affect the connection — you can leave them at their defaults.");
            Img("ssn-mechanics.png");
            Step(6, "Stuck? The \"SSN not showing chat? Setup guide\" link under the SSN box walks through this with more detail.");

            Section("Chat — sending & auto-replies");
            Step(1, "Type in the bar at the bottom of the chat window and press Enter — your message goes out to your chats: through SSN when it's connected, or straight to Twitch and YouTube if you've logged in to them.");
            Step(2, "The dropdown next to Send picks the destination: All chats, or one platform. It always resets to All chats on open.");
            Step(3, "The app auto-replies with @mentions for !request confirmations, balance checks, and redeems — only in the chat the viewer used, so other platforms aren't spammed. Toggle in Settings → Chat → Features.");
            Step(4, "Viewers can type !ghhelp any time for a self-serve menu: !ghhelp commands, !ghhelp redeems, !ghhelp points (and !ghhelp premium when premium coins are on). !listcommands lists everything they can buy with prices: the open game's effects, then your redeems. !listcommands 2 is the next page, and !listcommands heal finds the ones with \"heal\" in them.");

            Section("Chatters, points & perks");
            Img("chatters.png");
            Step(1, "The 👥 Chatters button shows who's in the room: green dot = chatted recently, yellow = lurking. Idle timers are set in Features.");
            Step(2, "Points are ON by default: everyone on the chatters list earns 25 points every 5 minutes (rename them, change amounts, or turn off in Features → Points).");
            Step(3, "The first person to chat each stream gets a bonus with a confetti toast, and chatting on back-to-back stream days builds a growing streak bonus.");
            Step(4, "Viewers check their balance with your balance command (default !points — change it in Features if another bot like StreamElements also answers that, e.g. to !gh).");

            Section("Premium coins — paid for with subs and gifts");
            Body("A second currency, separate from points, that viewers earn by supporting the stream: Twitch and Kick subs, YouTube memberships, gift subs, Twitch bits, Super Chats and TikTok gifts (and from chat levels, if you switch those on). Spend them on redeems you give a 💎 price — the big ones, like taking over the game. Off until you switch it on.");
            Step(1, "Settings → Chat → ⚙ Features → 🪙 Points & Redeems → PREMIUM COINS: tick the box, name them (default Gems), and set what each kind of support pays.");
            Step(2, "Twitch subs pay by tier: Tier 1 / Prime 100, Tier 2 200, Tier 3 500 to start with. Resubs pay the same as a new sub, and so does someone switching a gifted or Prime sub to one they pay for. Subs whose tier isn't known — TikTok subs, or a sub relayed by Social Stream Ninja — pay the Tier 1 amount. Kick subs (through Social Stream Ninja) and paid YouTube memberships have a box each: leave it empty to match Tier 1. Free YouTube subscribes don't pay.");
            Step(3, "Gift subs pay the gifter the tier's value for every sub gifted, so a five-pack of Tier 1 pays 500. The recipients get nothing for it and anonymous gifts pay nobody. Tier and gift counts come from your Twitch channel connection in the chat window, so keep that connected: with it up, the less detailed copy of each Twitch sub that SSN relays is ignored so nothing is paid twice.");
            Step(4, "TikTok gifts pay by coin value: 1 premium coin per TikTok coin to start with, so a 100-coin gift pays 100. Set a rate under 1 (0.25 = one per four coins) and the leftover fraction is kept for that viewer's next gift, so Roses still add up. YouTube Super Chats pay by the dollar (20 per $1 to start with), with other currencies converted at a rough fixed rate. Twitch bits pay 1 premium coin per bit to start with: that's bits cheered in chat, not bits spent on Power-ups or extensions, and anonymous cheers pay nobody. KICKs don't pay.");
            Step(5, "Pricing: every redeem row has a 💎 price box next to its voice morph. Give it a price and that redeem costs premium coins instead of points, and it only fires when the command is typed — saying the word mid-sentence never spends them. Leave it at 0 and the redeem stays on points. A game-only redeem that can't reach the game refunds its premium coins just as it would points.");
            Step(6, "Viewers check their balance with !gems (or !<your name for them>; change the command in the same section). Your points command also mentions premium coins for anyone who has some. Supporters get a thank-you reply with what they earned, and the alert toast shows it too.");
            Step(7, "Fixing a missed one: you and your mods type !givegems <user> <amount> in chat (a negative amount takes coins away). On Twitch the mod badge is read directly; through Social Stream Ninja it relies on SSN marking the message as from a mod or the host.");
            Step(8, "Every coin in and out — sub, gift, redeem, refund, mod give — is written with its reason to premium-ledger.log in %AppData%\\LazerGuanas Game Hunter, so \"I subbed and got nothing\" can be settled by reading it. Balances live in premium.json next to it and go into your backups with everything else. The 👥 Chatters list, in the app and in the overlay's Chatters box, always shows each viewer's points (🪙) and 💎 next to their name, so viewers can see what they can spend without typing a command.");

            Section("Chat levels — rewards for being active");
            Body("Viewers go up levels just by taking part, and each level can pay premium coins. Off until you switch it on: Settings → Chat → ⚙ Features → 🪙 Points & Redeems → CHAT LEVELS.");
            Step(1, "Pick the level everyone starts at, how many messages make a level, how many minutes active in chat make a level, and how many 💎 a level up pays.");
            Step(2, "Messages and minutes are separate counters. Each one gives a level when it fills, then starts over, so someone who chats a lot and stays a long time earns from both. Set one to 0 to switch it off.");
            Step(3, "A viewer's messages count at most once every 5 seconds, and the clock only runs while they're active: once they've been quiet for the lurking time on the Chat tab, it waits for their next message. Known chat bots don't level up.");
            Step(4, "The 💎 need PREMIUM COINS switched on. If you want gems from levels only, switch it on and set the sub and gift amounts to 0.");
            Step(5, "Level ups show on the overlay and in chat. Viewers type !level (you can change it) to see their level and what the next one takes, and the 👥 Chatters list shows everyone's level (⭐). Levels are kept between streams.");

            Section("Features — counts, chat style & redeems");
            Img("features.png");
            Step(1, "Settings → Chat → ⚙ Features is the control room for chat: the chatter-count header (total or per platform, on the overlay or not), points, perks, replies, and redeems.");
            Step(2, "Chat style: classic log, or colored boxes — pick up to 10 rotating colors (click a swatch for the color picker).");
            Step(3, "Point redeems: map a !command to Confetti, Fireworks, Screen shake, a Custom image, a Video, or one of your saved voice morphs. Set the point cost (0 = free), and use ▶ to test any of them instantly.");
            Body("🎲 More phrases & files, on every redeem row (also in Sound Alerts, and in Tavern Control's 🔔 menu): up to 5 phrases that set it off, 5 sounds and 5 videos. Pick whether it plays a random one each time or works through them in order. Several of its phrases in one message still play it once.");
            Step(4, "Tick \"mid-sentence\" on a redeem and it fires on its word anywhere in a message, exactly like a sound alert — so a video or a sound can play when someone just says the word, no ! and no command. Ticking it sets the cost to 0, because nobody typed a command to buy anything; type a cost back in if you want it to charge anyway. Whole words only (\"boom\" won't fire on \"boombox\"), typing the command still works, and a chatter who can't afford a priced one is passed over quietly instead of being told off.");
            Step(5, "One message can set off several redeems — every mid-sentence word in it fires, in the order the words appear. They take turns: each alert waits for the one before it to finish, and an alert with sound waits for TTS to stop reading (and keeps it quiet while it plays) so nothing is drowned out. Hotkey redeems join the same queue; the 🔇 panic button empties it.");

            Section("Sound alerts");
            Img("soundalerts.png");
            Step(1, "Settings → Chat → 🔊 Sound Alerts maps chat commands to your own sound files (mp3, wav, ogg, flac and more).");
            Step(2, "Every alert has its own volume slider and ▶ Test button.");
            Step(3, "If chat spams sounds, hit the 🔇 button in the chat window's title bar — it kills the current sound and mutes everything (including TTS) until you click it again.");

            Section("Text to speech (TTS)");
            Img("settings-chat.png");
            Step(1, "Settings → Chat → Text to Speech. Turn on \"Read incoming chat messages aloud\".");
            Step(2, "\"Give each chatter their own random voice\" assigns every viewer a voice from the palette — saved per person, so they sound the same every stream. Or untick it and pick one voice for everybody.");
            Step(3, "Set speed and volume, whether to say names, and whether to skip ! commands.");
            Step(4, "Ignore rules: users listed in \"Ignore users\" (StreamElements by default) are never read; \"Ignore keywords\" mutes any message containing them; and point-redeem announcements (\"user redeemed …\") are skipped by default.");
            Step(5, "Add more Windows voices any time (Windows Settings → Time & language → Speech) — they appear here automatically.");

            Section("Voice Lab — make chatter voices");
            Img("voicelab.png");
            Step(1, "Settings → Chat → 🎤 Voice Lab. Pick a base voice and a funny effect (chipmunk, robot, ghost, demon, whisper, gremlin, underwater and more).");
            Step(2, "Type any phrase and ▶ Test to hear it.");
            Step(3, "Name it and Save — it joins the voice list and the random per-chatter pool, marked with a ★.");

            Section("Voice Morph — build a morphed voice");
            Img("voicemorph.png");
            Body("The morph runs your microphone through the app in real time and plays the changed voice back out. When no morph is active you sound normal; a redeem (or a click) switches your voice for a set number of seconds, then it reverts on its own.");
            Step(1, "Settings → 🎙 Voice Morph (left menu). Tick \"Use the app as my audio source (always on)\" — this runs your mic through the app continuously (your normal voice) so OBS can capture it, and it stays live and auto-recovers while the app is open. No VoiceMeeter or virtual cable needed.");
            Step(2, "Input = your microphone (e.g. \"Microphone (Razer Kiyo)\"). Output = 🎧 System default. (Output is only what YOU hear back — see the OBS section below; OBS captures the morph no matter what Output is set to. Pick 🔇 None if you don't want to hear yourself at all.)");
            Step(3, "Build a voice with the Voice Mixer: each effect has a bar that rests at neutral — push it right to add that effect (Reverb, Echo, Chorus, Robot, Wobble). Two bars go BOTH ways: Pitch (deeper ↔ higher) and Tone (drag left = warm/mellow, right = grit/bright). Or hit Load on a starter voice (YHWH, Cathedral, Angelic, Skeletor) in YOUR VOICES to drop its bars in, then tweak. Click \"▶ Try it live\" and talk to hear it on your mic, or \"🔊 Test with TTS\" to hear it on a spoken line without touching your mic.");
            Step(4, "Give it a Name, set Timer (how many seconds it stays on when redeemed), and click \"💾 Save voice\" — saving with an existing name overwrites that voice. Every voice in YOUR VOICES can be attached to a point redeem in the 🪙 Points & Redeems section.");

            Section("Voice Morph → OBS (get it on stream)");
            Body("This is the part that trips people up. Your morphed voice comes out of Game Tracker as an application, so OBS must capture the APP — not a microphone. Using the wrong OBS source is the #1 reason the morph never reaches your stream.");
            Step(1, "In OBS, under Sources click ➕ and choose \"Application Audio Capture (BETA)\" — NOT \"Audio Input Capture\" and NOT \"Audio Output Capture\". Audio Input Capture only grabs a physical mic and will sit silent forever; it's the usual mistake.");
            Img("obs-1-add-source.png");
            Step(2, "Create new, name it something like \"Morphed Voice\", and click OK.");
            Img("obs-2-create-source.png");
            Step(3, "In its Properties, open the Window dropdown and pick \"[GameTracker.exe]: Game Tracker\". (Game Tracker must be running for it to appear in the list.) Leave Window Match Priority on its default. Click OK.");
            Img("obs-3-window.png");
            Step(4, "Turn a morph on in the app (click ▶ Activate on a saved morph, or ▶ Try it live) and talk. The new \"Morphed Voice\" channel in OBS's Audio Mixer should now bounce. If it moves, you're done.");
            Step(5, "Mute your raw mic in OBS. Your normal \"Mic/Aux\" source is still live and un-morphed — click its speaker icon to mute it, otherwise viewers hear your real voice on top of the morph. (Only the morphed capture should be unmuted while you're morphing.)");
            Step(6, "You do NOT need to hear the morph yourself for OBS to get it — Application Audio Capture grabs the app's sound regardless of which Output device you picked or whether it's your default. If you WANT to monitor it, set Output to the headphones you're actually wearing.");
            Body("Gotchas: (a) Keep a morph active while testing — a redeem/preview auto-reverts after its Timer and then there's nothing distinctive to hear. (b) \"Application Audio Capture (BETA)\" needs Windows 10 (2004+) or Windows 11 and OBS 28 or newer; if it isn't in the source list, that's why — use a free virtual audio cable instead (send the morph Output to the cable and capture it with an Audio Input Capture source). (c) If the meter still won't move, confirm Game Tracker is the selected Window and that a morph is actually active (the Voice Morph window shows \"morph active\").");
            Step(7, "Attach saved morphs to point redeems on the 🪙 Points & Redeems page — viewers spend points to change YOUR voice. The overlay shows the morph name with a live countdown, and your voice reverts automatically at zero.");

            Section("Voice Clips — say \"clip that\"");
            Body("Say a phrase out loud while you're live and Twitch makes a clip of the last 30 seconds or so. It's off until you switch it on, and the mic is only listened to while it's on (or while you're testing).");
            Step(1, "Settings → 🎬 Voice Clips → Sign in. Approve the code on Twitch with the account you stream on. The same log in lets the Chat window send to your Twitch chat.");
            Step(2, "Pick your microphone. OBS, Discord and Voice Morph can all use the same one at the same time. Pick the mic itself, not a mix that has your PC's sound in it.");
            Step(3, "Press \"Start test\" and say your phrase a few times. ✔ means it would have clipped; nothing is clipped during a test. If it misses you, lower Strictness; if other words set it off, raise it.");
            Step(4, "Tick \"Listen for my phrase and make a clip\". Say it on its own after a short pause, or at the end of a sentence (\"oh my god, clip that\"). Two words or more work much better than one.");
            Step(5, "The clip goes where chat's !clip goes: your Discord (if \"Post clips\" is on), the stream stats, the overlay, and the recap with its link. Text-to-speech reading your phrase aloud can't set it off.");
            Step(6, "Chat can do it too: !clipit or !clipthat makes the same Twitch clip, for anyone, even with the voice phrase switched off (you still need to be signed in). They share the wait between clips with the voice command. When a clip is ready, however it was asked for, its link is posted to chat; that needs \"Reply in chat\" on, and either Social Stream Ninja or Twitch chat connected. The older !clip still just marks the moment.");
            Step(7, "Nothing happening? The line under the tick box and the bar at the bottom of the main window say why: not signed in, not live, clips switched off on your channel, or no mic. If it says speech recognition isn't installed, add it in Windows Settings → Time & language → Language & region → ⋯ next to your language → Language options → Speech.");

            Section("Appearance — themes");
            Img("settings-appearance.png");
            Step(1, "Settings → Appearance. Click a preset (Reptile, Amber, Ocean, Royal, Crimson, Mono) — the entire app re-colors instantly.");
            Step(2, "Or build your own: click any custom color swatch to open the picker (accent, deep accent, second accent, background, background lines).");
            Step(3, "\"Reset to default\" brings back the classic Reptile look.");

            Section("OBS overlay — setup");
            Img("settings-overlay.png");
            Step(1, "Settings → Overlay → Copy URL. In OBS add a Browser source, paste the URL, and set its size to 1280×720.");
            Step(2, "Click \"Edit overlay layout\" to open the editor in your browser: drag blocks, resize with the corner handle, set per-block fonts (every font on your PC, plus MR. Saturn), text color, and background opacity.");
            Step(3, "Use the Elements checkboxes to choose which blocks exist: Now Playing, Challenges, Live Chat, Chatters, Goals, Poll.");
            Step(4, "Save up to 10 layout presets, or Reset to default. Everything saves automatically and updates OBS live.");

            Section("Effects overlay — where redeems play");
            Step(1, "Settings → Overlay → \"Copy effects overlay URL\" (the /effects page). Add it to OBS as its own Browser source.");
            Step(2, "It's fully transparent — size and place it wherever you want redeem videos and images to appear (e.g. the top half of the screen).");
            Step(3, "While it's connected, video/image redeems play there instead of on the main overlay, so they never cover your chat or timer. Without it, they fall back to the main overlay.");

            Section("Text overlays — custom panels");
            Img("textpanels.png");
            Step(1, "Settings → Overlay → 📝 Text overlays. Add up to 5 panels — each gets its own URL (Copy URL) to add as an OBS Browser source.");
            Step(2, "Each panel has a styled header, a divider, and up to 10 lines — every line with its own font, size, color, optional image, and optional marquee scrolling with a speed slider.");
            Step(3, "Add bordered Left/Right side blocks with text and images — vertical (credits-style scroll) or horizontal (ticker scroll).");
            Step(4, "Set each panel's background opacity from solid to glass. Everything updates in OBS live as you type.");

            Section("Polls (!vote)");
            Img("poll.png");
            Step(1, "Chat window → 🗳 Poll. Type a question and 2–6 options, then ▶ Start poll.");
            Step(2, "Viewers vote by typing the number on its own (1, 2 …) or with !vote 1 — one vote each; revoting switches their vote.");
            Step(3, "Results show as live bars in the overlay's Poll block (enable it in the layout editor).");
            Step(4, "■ End voting closes the poll, highlights the winner in gold, and announces it with a toast. ✕ Clear removes it from the overlay.");

            Section(GameEffectsSection);
            Body("Game Hunter can let chat reach into the game itself, the way Crowd Control does: " +
                 "invert the controls, slow the game to a crawl, black the screen out, or write straight " +
                 "into the game's memory. It works through BizHawk — a small Lua script runs inside the " +
                 "emulator and does the work.");
            Step(1, "You need: BizHawk on this PC (built against 2.9/2.10, tested in the real emulator on 2.11), Game Hunter running at the same time, and a ROM open in BizHawk. Any system BizHawk emulates works — NES, SNES, N64, GB/GBC/GBA, Genesis, PS1 and the rest.");
            Step(2, "Nothing goes near the internet. The script only ever calls 127.0.0.1 — your own machine — and it is always the emulator that calls out; Game Hunter never reaches into BizHawk. With Game Hunter closed the script just idles.");
            Step(3, "Everything is set up in one place: Settings → 🕹 Tavern Control → 🎮 Game Effects. Master switch, which effects chat may use, how long they last, how many at once, the chaos timer, and per-game memory pokes.");
            Step(4, "Nothing can happen until you tick \"let chat touch the game\" at the top of that window. It starts off.");

            Section("Chat plays the game — hooking up BizHawk (one-time)");
            Step(1, "Settings → 🕹 Tavern Control → 🎮 Game Effects → tick the master switch at the top.");
            Step(2, "Click \"▶ Start BizHawk\". The first time it asks where EmuHawk.exe is, then remembers it (Shift-click the button to pick a different one). BizHawk opens with its Lua Console already running the script — nothing to load by hand.");
            Step(3, "Load your ROM in BizHawk (File → Open ROM). Within a second or so the dot at the top of the Game Effects window turns green and reads \"Hooked up to <your game>\".");
            Step(4, "Leave the Lua Console open. Closing it, or unticking the script in its list, stops everything — minimise it instead. (Its output pane is also where the script talks: look for lines starting with [Game Hunter].)");
            Step(5, "Order doesn't matter. Start Game Hunter first or BizHawk first; the script keeps trying quietly and drops to a slow poll (about every three seconds) while nothing answers, so it costs the emulator nothing to sit there waiting.");
            Step(6, "Starting BizHawk your own way (a shortcut, a launcher)? BizHawk keeps its web connection switched off unless EmuHawk is started with a --url_post flag, and without it the script can't reach Game Hunter at all. Click \"Save script…\" (it also copies the flag), then put this on the end of your EmuHawk shortcut's Target: --url_post=http://127.0.0.1:3620/game/poll --lua=\"C:\\path\\to\\gamehunter.lua\" (3620 is the default overlay port — use yours).");
            Step(7, "If you change the overlay port (Settings → Overlay) and start BizHawk your own way, save the script again and fix the port in your shortcut. The \"▶ Start BizHawk\" button always uses the right one.");
            Step(8, "Test before you go live: the ▶ button beside any effect in the editor fires it for real — even with the master switch still off and the effect unticked, cooldowns ignored — so you can try everything before chat can touch anything. Watch what it does to your game, then decide whether chat gets it. Chat itself needs the master switch ticked.");

            Section("Chat plays the game — the effects, one by one");
            Body("Thirty-one built-in effects. Each row in the editor has its own tick (on/off), duration in seconds " +
                 "and options box. Options are k=v pairs separated by commas, " +
                 "and the grey text in the box is what it does by default — leave it alone and it follows the app.");
            Step(1, "Controller: Invert controls (the whole d-pad), Mirror left/right (subtler, somehow worse), Take a button away (btn=A), Hold a button down (btn=B), Drunk mode (random extra presses), Input lag (frames=6), Drop the controller (nothing gets through — short on purpose), Swap the buttons (A and B trade jobs, X and Y too), Button mash (btn=A — pressed over and over, jump jump jump), Can't stop running (dir=Right — that way is held and the way back is gone; add run=B to hold run too).");
            Step(2, "Button names are BizHawk's own, spelled the way BizHawk spells them in its controller config: A, B, X, Y, L, R, Start, Select, Up, Down, Left, Right (and the likes of Z, C-Up on an N64 pad).");
            Step(3, "Speed: Slow motion (percent=50), Hyper speed (percent=200), Freeze. \"Freeze\" is a crawl rather than a real pause, because BizHawk's pause stops Lua too — which would stop the script along with the game.");
            Step(4, "Screen: Blackout, Fog the screen, Censor bars, Slap an image on screen (path=C:\\pics\\lizard.png), Banner message (text=hello). The emulator draws these itself, so they land inside your game capture rather than on the overlay.");
            Step(5, "Lights out (size=30 — dark but for a circle in the middle), Game Boy mode (a pea-green wash), Upside-down screen and Mirror the screen. Only the picture flips, not the controls — stack Mirror the screen with Mirror left/right to be kind. The flips copy the picture every frame (about a millisecond), and BizHawk's own on-screen messages are off while one runs, because it would say \"screenshot saved\" sixty times a second; they come back a few seconds after.");
            Step(6, "Hide the sprites and Hide the background (NES): the console stops drawing one layer. Hide the sprites makes the player and every enemy invisible at once while the level stays; hide the background leaves everyone floating in the void. On other consoles they tell chat they can't, rather than doing something odd. Many NES games (SMB3 too) run on BizHawk's QuickNES core, which can hide sprites but not the background — Hide the background says so beside the status; pick Config → Cores → NES → NesHawk and reload the game to have both.");
            Step(7, "Sound and window: Mute the game (your mic, TTS and alerts are untouched), Shrink the window, Blow up the window.");
            Step(8, "Savestates: Set a checkpoint, Back to the checkpoint, Rewind (seconds=10). Rewind and \"back to the checkpoint\" need the Rewind box set above 0 — the emulator only starts snapshotting itself when it is, so it costs nothing while it's off.");
            Step(9, "Reset the game is marked rough stuff: it does nothing unless \"allow destructive effects\" is also ticked. Everything since the last in-game save is gone, so leave it off unless you mean it.");
            Step(10, "Two effects that would fight over the same thing can't run together — two speeds, two d-pad rewrites, two flips. The new one takes over and the old one ends early.");
            Step(11, "Game Hunter keeps the clock, not the emulator: fifteen seconds of slow motion is fifteen real seconds, not fifteen seconds' worth of slowed-down frames. If Game Hunter disappears mid-effect, the script ends it by itself as a backstop.");

            Section("Chat plays the game — letting chat set them off");
            Step(1, "Settings → Chat → ⚙ Features → Point redeems. Every redeem row has a game-effect box: pick an effect, and optionally give this redeem its own duration and options.");
            Step(2, "A redeem can do both at once — play its video and invert the controls. The game effect happens immediately, while the viewer still remembers typing it, even if a video is queued ahead of it.");
            Step(3, "Set the point cost as usual (0 = free), and tick \"mid-sentence\" if you want it to fire on a word in any message instead of a typed command. Or give it a 💎 price to make it a premium-coin redeem — paid for with subs and gifts, and only ever fired by typing the command.");
            Step(4, "There is one cooldown for every redeem: Chat Features → \"Global cooldown\". The same effect can be bought again as soon as it has passed; 0 = straight away. Your own hotkey redeems ignore it.");
            Step(5, "\"At once\" caps the timed effects that can run together. Buy one over the cap and it waits in line (\"Line\", 10 to start with) and starts by itself when there's room; the viewer is told their place. One that never gets to start — Stop everything, BizHawk closed, 10 minutes waiting, or switched off meanwhile — is refunded. Line 0 turns the line off: over the cap is turned down and refunded at once.");
            Step(6, "With \"say in chat what fired\" ticked, each one gets a line in the chat the viewer used: 🎮 @someone set off Invert controls for 15s.");
            Step(7, "If BizHawk isn't connected, or no game is loaded, or the effect is switched off, the viewer is told why — and a redeem that was only ever about the game refunds their points (or premium coins). One that also plays a video or sound keeps the cost, since it still has something to show for itself.");
            Step(8, "The 🔇 panic button in the chat window's title bar ends every running effect and empties the queue, as does \"Stop everything\" in the editor.");

            Section("Chat plays the game — Tavern Control (ready-made effects per game)");
            Body("For the games Game Hunter already knows — ten PlayStation games, Super Mario Bros. 3, eighteen SNES games and forty-four Game Boy, Game Boy Color and Game Boy Advance games — chat can buy effects with their own commands, Crowd-Control style, with no redeems to set up and no addresses to look at.");
            Step(1, "Settings → 🕹 Tavern Control → 🕹 Tavern Control. Pick the game from the list (the one BizHawk has open comes first) and tick \"Chat can buy these with commands\". Each game is off until you switch it on.");
            Step(2, "Every effect is one row: a tick for whether chat can buy it, its command (made from its name, e.g. !fullheal — type your own; it's kept exactly as typed, so heal, 1 or a work too), its price, and whether that price is in points or 💎 gems. 0 = free. \"All on\" and \"All off\" flip the whole list. The 🔔 gives it a sound and/or a video (with a volume) that plays when it starts — pick files, or reuse one of your sound alerts, redeems or gift alerts with \"Use an alert you already have\" — after a wait in line too, never for a refunded buy — taking its turn with redeem alerts; ▶ Play it now in that menu tries it.");
            Body("🔍 Search: type in the box above the effects to narrow the list. Commands count first, then names; the ! and capitals don't matter. Games with a match show under the box, and clicking one takes you there. While you search, All on and All off change only the rows showing. Nothing hidden is lost when you save. Point redeems, Sound Alerts and the poke list have the same box.");
            Body("Two commands each: the 2nd COMMAND box starts as a copy of the standard command, so you can make one descriptive and the other quick to type. Either buys the effect at the same price. Commands you set yourself always win over these copies. Clear the box to have only one. The menu overlay shows the second under the first when they differ; !effects shows only the first.");
            Body("Let chat pick how much: effects that give or take an amount (HP, gold, lives, ammo) have a ± button. It's off until you click it. Then set what the price buys and the most at once: at 100 points for every 20, \"!hurtthem 60\" costs 300, and \"!hurtthem\" on its own does 20. If they ask for more than the most, they get the most and pay for that.");
            Step(3, "▶ fires one for real and free, so you can see what it does before chat can. It only works when that game is open in BizHawk. Rows named (test me) haven't been seen working yet and come switched off — try them, then tick the ones that behave.");
            Step(4, "Viewers type !effects to see what's on sale for the game you're playing, with prices, then type the command. If it doesn't all fit in one message, !listcommands goes through the whole list page by page, or !listcommands heal finds one. Points or gems come off first; if the effect can't happen (BizHawk closed, cooldown, too many running) they get them back and are told why.");
            Step(5, "Gem prices need premium coins switched on (Features → Points & Redeems → PREMIUM COINS). With them off, gem-priced effects are left off the !effects list and can't be bought.");
            Step(6, "The Game Effects switches still rule: \"Let chat touch the game\" must be on, and the global cooldown, \"how many at once\" and \"say what fired in chat\" apply here too. A redeem on the same command as an effect wins, so nothing you set up before changes.");
            Step(7, "King's Field (USA, the one sold here as plain \"King's Field\", SLUS-00158): full heal, hurt, down to 1 HP, refill or drain MP, give or take 500 gold, and 30 seconds of blindness (the screen flickers dark) are on — all tried in BizHawk. The weapon and magic gauges, poison/curse/slow/paralyse, cure, invincibility, see-hidden-doors and potions are (test me): they come from cheat-code lists — ▶ each one before going live.");
            Step(8, "The other PlayStation games are the ones on Crowd Control's list: Symphony of the Night, Mega Man 8, Mega Man X4, Mega Man Legends, Pepsiman, Rayman, Resident Evil, Spyro the Dragon and Tony Hawk's Pro Skater 2 — US discs, except Pepsiman, which only came out in Japan. Symphony of the Night has been tried in BizHawk: HP, MP, hearts, gold, subweapons and poison work. The others haven't been tried in the game yet. Health, lives, money and the like are on where two sources agree; the rest is (test me), and Pepsiman, Resident Evil and Tony Hawk 2 are (test me) throughout.");
            Step(9, "Game Boy, Game Boy Color and Game Boy Advance: Pokémon Red / Blue, Crystal, FireRed, LeafGreen, Ruby, Sapphire and Emerald; Link's Awakening DX, Oracle of Ages and Seasons, The Minish Cap, A Link to the Past and the Classic NES Zelda and Zelda II; Metroid Fusion and Zero Mission; Castlevania Aria of Sorrow, Harmony of Dissonance and Circle of the Moon; Super Mario Advance 2 and 4; Mario & Luigi: Superstar Saga; Wario Land 4; Kirby & The Amazing Mirror and Nightmare in Dream Land; Sonic Advance 1, 2 and 3; Mega Man Zero 2, 3 and 4; Final Fantasy IV, V, VI and Tactics Advance; Golden Sun and The Lost Age; Advance Wars 1 and 2; and Fire Emblem (Blazing Blade), The Sacred Stones and the Andaron Saga and Rebellion Saga hacks. Each was tried in BizHawk on the US (or USA/Europe) dump its note names: money, health, lives, ammo, items, power-ups, status and battle effects, by what each game has.");
            Step(10, "The Gen 3 Pokémon games (FireRed, LeafGreen, Ruby, Sapphire, Emerald) can't give or take money or bag items: the game moves its save data around in memory and scrambles the money, so a fixed address can't reach them. Their party, battle and weather effects work. Wario Land 4's coin effects set amounts (999,990, 50,000 or none) rather than adding, because the counter on screen is kept apart from the coins. In the Final Fantasy games the (battle) effects work in a fight and the others between fights, since a battle runs on its own copy. Final Fantasy Tactics Advance's rows come switched off as (test me). Andaron Saga and Rebellion Saga get every Sacred Stones effect plus their own: the lord, the Magic stat, random gifts into the supply, skills and weapons for a random unit, and growth rates up or down 20. The growth effects change BizHawk's copy of the game, so they last until BizHawk loads it again. The random-unit effects need the newer BizHawk script: Game Hunter writes it whenever it opens BizHawk; if you start BizHawk your own way, press \"Save script…\" again.");
            Step(11, "TIME (S): effects that last a while (a held value, or a condition the game counts down itself, like King's Field's poison or blindness) have a box for how long they go on, in seconds. Leave it empty for the pack's own length. A name like \"Blind them (30 s)\" follows the new length.");

            Section("Chat plays the game — any game in BizHawk (★ Any game and your own games)");
            Body("Every game BizHawk runs gets the ★ Any game effects — invert controls, drunk mode, slow motion, screen effects and the rest — with nothing to set up. For a game with no ready-made pack you can add your own.");
            Step(1, "★ Any game (in Tavern Control's game list) sets those effects for every game: on or off, command and price. Untick \"Chat can buy these with commands\" there to stop selling them altogether.");
            Step(2, "+ Add a game, beside the game list: type the name the way BizHawk shows it, or a piece of it (\"Zelda\" fits every ROM with Zelda in its name). It's added switched on and marked ✎ in the list.");
            Step(3, "Any game effects here (above the list, for any game in it — your own or ready-made): switch the Any game effects off for just this game, or give them another price or command there. Rows you leave alone follow ★ Any game.");
            Step(4, "✎ Edit its pokes opens the poke editor (Game Effects) on that game, to make effects of its own: an address, a value, and what to do with it. Back in Tavern Control each poke is a row with a command and a price, like a ready-made game. Games you made pokes for on the Game Effects page show up as ✎ games too — tick \"Chat can buy these with commands\" to sell their pokes.");
            Step(5, "Remove game forgets one of your games: its pokes, its switch and its Any game changes (when you press Save).");

            Section("Chat plays the game: Warcraft II (a PC game, no BizHawk)");
            Body("Warcraft II: Battle.net Edition 2.02 (the GOG copy) gets its own Tavern Control effects. Game Hunter finds and hooks the game by itself whenever it's running, so there's no BizHawk and no script to load.");
            Step(1, "Settings → 🕹 Tavern Control. Pick Warcraft II (PC) in the game list and tick \"Chat can buy these with commands\", the same as any other game.");
            Step(2, "Start Warcraft II and begin a single-player game. Effects only go live during a match: in the menus, and in any multiplayer game, chat's buys are turned down and refunded. Changing one player's game in multiplayer would split it from everyone else's.");
            Step(3, "Where it's at shows in Tavern Control and at the top of Game Effects: \"Warcraft II: in a game\", \"in the menus\", \"multiplayer (effects off)\", or why it couldn't hook the game (usually a different version of it).");
            Step(4, "The effects: give or take 10,000 gold, lumber or oil (for you or the enemy), instant build, spawn units (\"!spawn 5\" for up to 10, at that many times the price), kill enemy units, four archers at a building, invincible units for a minute, five minutes of Chaos mode (whatever is trained goes to the other side), blindness for 30 seconds, an inverted mouse and random selection. Kill your units comes switched off.");
            Step(5, "Inverting the mouse moves the real cursor, so OBS shows it, and only while Warcraft II is the window in front. Everything chat started ends when the match does, so nothing carries into the next one.");
            Step(6, "The TIME (S) box sets how long each timed one lasts, as for any game. ▶ tries one for real while a match is on.");

            Section("Chat plays the game: Command & Conquer Remastered (a PC game, no BizHawk)");
            Body("Red Alert and Tiberian Dawn, through a small mod that comes with Game Hunter. Pick Command & Conquer (PC) in Tavern Control and click the button there to install it, tick \"Chat can buy these with commands\", then switch it on in each game: Options → Mods → tick Tavern Control.");
            Body("Start a new mission or skirmish with the mod on, and effects go live. Bought at any other time, they're refunded. \"Remove mod\" in the same place takes it out again.");

            Section("Chat plays the game: Look Outside (a PC game, no BizHawk)");
            Body("Look Outside needs a small plugin that comes with Game Hunter. Pick Look Outside (PC) in Tavern Control, close the game, click Install plugin and pick the game's Game.exe. After that the game is found by itself. Then tick \"Chat can buy these with commands\".");
            Body("Effects go live while you're walking around or in a battle. Timed ones keep counting down while a menu is open. Blessing and Curse wait for the next battle round. \"Hurt the party\" starts switched off, and never kills anyone.");

            Section("Chat plays the game: Dragon Quest I & II HD-2D (a PC game, no BizHawk)");
            Body("The Steam copy of DRAGON QUEST I & II HD-2D Remake works the same way: Game Hunter finds and hooks it by itself. Pick Dragon Quest I & II HD-2D (PC) in Tavern Control's game list and tick \"Chat can buy these with commands\".");
            Body("Effects go live once you're playing a save. On the title screen and while the game loads, chat's buys are turned down and refunded. \"Hurt the party\" starts switched off.");
            Body("Healing, HP and MP effects work in battles too, for whoever is still standing; \"Full HP\", \"Full MP\", \"Drain all HP\" and \"Drain all MP\" go all the way at once. Hurting and draining HP always leave everyone at least 1 HP, in a battle or out of it. Experience, level ups and items wait for the field: bought during a battle, they're refunded. \"No monster fights\" stops random fights for a minute (bosses still fight), and \"Monster fights back on\" ends it early.");

            Section("Chat plays the game — !chaos");
            Body("Anyone can type !chaos to spend 100 💎 premium gems on something at random in whatever game is open. It's built in and always on, and the price can't be changed. It needs Game Effects and premium coins switched on.");
            Step(1, "It picks from everything the open game has, including effects you've switched off in Tavern Control. In BizHawk games the Any game effects are in the mix too. Resetting the game is only picked if \"Allow the rough ones\" is ticked on the Game Effects page.");
            Step(2, "If a pick can't happen right then, it tries another. If nothing can, the gems go back.");
            Step(3, "A redeem, sound alert or effect of your own on !chaos won't answer while Game Effects is on, so give it another command.");
            Step(4, "People on your never-charge list roll for free, which is how to try it. This isn't the chaos timer below: that one goes off by itself.");

            Section("Chat plays the game — the chaos timer & chat votes");
            Step(1, "\"Chaos every N min\" in the editor sets something off on its own every N minutes, free, with nobody buying anything. 0 turns it off.");
            Step(2, "It only picks effects that need no setting up and no aim: the controller, the speed, the sound, the window, the view. Memory pokes, banners, images, savestates and resets are never chosen at random — those stay for chat to buy on purpose.");
            Step(3, "Nothing happens while BizHawk has no game open. The wait restarts instead of banking up, so you don't get four effects at once the moment a ROM loads.");
            Step(4, "Tick \"chat votes\" and the timer offers three effects instead of firing one. Chat votes by typing 1, 2 or 3 (or !vote 1) and the winner happens when the seconds box runs out. A tie is settled by a coin toss; if nobody votes at all, the timer picks for itself.");
            Step(5, "The vote is an ordinary poll, so a bare number and !vote both work and it draws in the overlay's Poll block. The result sits there about twelve seconds, then clears itself. A poll you started yourself is never pushed aside — chaos just fires something instead.");
            Step(6, "🎲 Chaos now (next to \"Stop everything\") does one immediately, or opens the vote if votes are ticked.");

            Section("Chat plays the game — the countdown overlay");
            Step(1, "Settings → Overlay → \"Copy game effects URL\" (the /gamefx page). Add it to OBS as its own Browser source and put it over your game capture.");
            Step(2, "It shows a card for each running effect — what it is, who bought it, and a bar counting down — then Up next, the buys waiting their turn with who bought each and how long they've waited, plus a short feed of who set off what. While the game is left alone it draws nothing at all, so it can sit on top of everything.");
            Step(3, "Options on the URL, if you want it somewhere else or smaller: ?corner=tl|tr|bl|br & scale=1 & width=360 & feed=4 & feedsecs=25 & header=0 & queue=5 (corner tl is top-left, br bottom-right; feed=0 hides the feed, queue=0 hides Up next).");
            Step(4, "Untick \"show running effects on the overlay\" in the editor to keep the page blank without touching OBS.");

            Section("Chat plays the game — the menu overlay (what chat can buy)");
            Step(1, "Settings → 🕹 Tavern Control (or Settings → Overlay) → \"Copy menu URL\" (the /menu page). Add it to OBS as its own Browser source.");
            Step(2, "It lists every command chat can buy right now, with its price in points or 💎 gems: Tavern Control's effects for the game BizHawk has open, then the ones that work in any game — Tavern Control's ★ Any game, plus redeems that set off a universal effect. The ★ Any game effects are on from the start; a game's own effects show once you tick Chat can buy these with commands for that game in Tavern Control. It follows you — load another game, switch an effect off or change a price and it updates by itself. Something that's cooling down greys out with a countdown, and an effect lights up the moment someone buys it.");
            Step(3, "It hides itself while nothing can be bought: game effects switched off, BizHawk closed, or no game loaded.");
            Step(4, "\"Copy editor URL\" and open it in a browser to style it live: a list, cards or a one-line bar along the bottom; the font and size; the accent, text, panel, points and gem colours; the title; which sections to show and what they're called ({game} becomes the game's name); and what each item shows (name, price, how long it lasts, what it does). Drag the panel to move it and the green corner to size it. Everything saves by itself and OBS updates at once. Until a game is loaded the editor shows sample items, so you can style it any time.");
            Step(5, "Too long for the space: \"Shrink the text\" steps it down until it fits (and scrolls if even small text won't), \"Scroll\" runs it slowly up and down (a bar runs round like a ticker), and \"Show a page at a time\" flips through whole pages every few seconds.");
            Step(6, "For a second copy styled differently, add options to its URL: ?layout=list|grid|bar & game=0 (hide this game's effects) & any=0 (hide the any-game ones) & size=14 & accent=ff0066 & long=shrink|scroll|pages & sort=price.");

            Section("Chat plays the game — memory pokes for your own game");
            Body("A poke writes a value straight into the game's RAM: 999 rupees, one life left, full health, " +
                 "no health. Every game's memory map is its own, so pokes belong to one ROM and you write them " +
                 "yourself. It is the one part of this with homework — and the part that gets the biggest reaction.");
            Step(1, "Ready-made pokes come first. For a game we already know, a \"+ … pokes\" button appears under the list while it's the game being edited: Super Mario Bros. 3 on the NES, and eighteen SNES games: Super Mario World, Yoshi's Island, Super Mario Kart, Super Mario RPG, Super Metroid, A Link to the Past, EarthBound, Mega Man X, Mega Man 7, Super Castlevania IV, Super Ghouls 'n Ghosts, Donkey Kong Country 1, 2 and 3, Kirby Super Star, Zombies Ate My Neighbors, Bubsy and SimCity; and forty-four Game Boy, Game Boy Color and Game Boy Advance games (Pokémon, the Zeldas, Metroid, Castlevania, Mario, Kirby, Sonic, Mega Man Zero, Final Fantasy, Golden Sun, Advance Wars, Wario Land 4 and Fire Emblem with two hacks). It adds a full set — power-ups, lives, health, ammo, items, the clock, killing them and more — as your own rows to rename and retune. Pressing it again only adds what's missing. Every pack was tried in the real game on the dump its note names; a different revision can move an address, so still try each with ▶ first. Rows marked (test me) come switched off: the value lands, but nobody has watched it work in play yet.");
            Step(2, "The right-hand column of the Game Effects window is per-game. The picker at the top shows the game BizHawk has open (marked ▶) and every game you've set pokes up for before, so you can prepare one with the ROM nowhere near the emulator. After those comes every game with ready-made pokes (marked · ready-made): pick one to see what it comes with — each poke's name, whether it's ready or off until tried, and what to watch for. Open the game in BizHawk to copy them in.");
            Step(3, "+ Add poke gives you a row: a label (what chat sees), the address, set/add/sub, the value, the size in bytes, the memory domain, a duration, a \"random\" box, an \"also\" box, and three switches. Its id — poke1, poke2 and so on, shown in grey at the bottom of the row — is what a redeem points at, and it never changes under you.");
            Step(4, "Address: hex with the 0x on the front (0x7EF360) or plain decimal, whichever you have. Size is how many bytes the value takes: 1 for most counters, 2 for anything over 255, 4 rarely.");
            Step(5, "set / add / sub: \"set\" writes the value. \"add\" and \"sub\" read what's there and move it by the value — that's how give-a-life and take-ten-coins work without knowing what the counter was on. They never go below zero, never past what the size can hold, and the ready-made ones stop at the game's own limit (99 lives, 99 coins). bit+ and bit- are for games that keep each item as one bit: bit+ switches the value's bits on and bit- switches them off, leaving every other item alone — Super Metroid's morph ball is 0x0004 in one word.");
            Step(6, "Domain: leave it blank for the core's main memory, which is right most of the time. Once a game is loaded the box offers the domains BizHawk says that game has, so pick from the list rather than guessing. On the NES, cart RAM (where SMB3 keeps its coins) is reached through System Bus.");
            Step(7, "random: several values with commas between, and one is picked each time it fires. Random power-up is 2,3,4,5,6,7 in SMB3; random enemy is a list of enemy ids. Leave it empty to always write the value.");
            Step(8, "also: more addresses written at the same moment, address:value with semicolons between — 0x05EF:0;0x05F0:0. Start a value with @ to copy it from somewhere else, with + or - to shift it: 0x0095:@0x0090+56 puts something 56 pixels in front of where the player is right now. That's how Spawn an enemy finds the player. A value can also move what's already there: +100 and -5 add and take, |0x20 and ~0x20 switch bits on and off — an energy tank raises the maximum and the energy with it in one poke.");
            Step(9, "Duration 0 writes the value once and leaves it. Anything above 0 and Game Hunter puts the old value back when the time is up — borrowed, not given.");
            Step(10, "Hold keeps writing the value every frame while the effect runs. You need it whenever the game writes its own value back each frame, which is most health bars, timers and HUD counters: without Hold the poke is gone the frame after it lands.");
            Step(11, "Big-endian is for 2- and 4-byte values on big-endian systems — N64, GameCube, Genesis. If a two-byte poke comes out as a wild number, try it.");
            Step(12, "Finding an address, the honest way: BizHawk → Tools → RAM Search. Pick the domain, start a new search, then narrow it — change the number in-game (spend a rupee, take a hit) and filter by \"changed\" or \"less than previous\"; do it three or four times and you're down to a handful.");
            Step(13, "Double-click a candidate to send it to RAM Watch, then right-click it there → Poke address and type a value. If the game changes on screen, that's your address — copy it into Game Hunter.");
            Step(14, "Or look it up: published RAM maps exist for most well-known games (datacrystal.tcrf.net is the usual place). Addresses there are often for one region or revision, so check one in RAM Watch before trusting it.");
            Step(15, "Pokes never cross games. Game Hunter matches on the ROM hash BizHawk reports, so a redeem pointing at another game's poke simply does nothing while this one is loaded — and the ▶ test button says so rather than writing into the wrong game.");
            Step(16, "A different region or revision of the same game can move everything, so a dump that isn't the one you set up against will need its own pokes.");
            Step(17, "Clearing a game's last poke forgets the game. Everything in this window is only written when you press Save.");

            Section("Chat plays the game — when it doesn't work");
            Step(1, "Grey dot, \"BizHawk isn't connected\": the Lua Console isn't open, the script isn't loaded, or it's still backed off — give it three seconds. The Lua Console's output pane shows what the script thinks, with every line starting [Game Hunter].");
            Step(2, "\"Script running, no game loaded\": the script is talking to the app but BizHawk is sitting on its menu. Open a ROM.");
            Step(3, "The Lua Console says BizHawk's web connection is switched off: BizHawk was started without the --url_post flag, so nothing the script sends gets out. Close BizHawk and use \"▶ Start BizHawk\", or add the flag to your shortcut (see hooking up, step 6).");
            Step(4, "\"⚠ didn't work: …\" beside the status: the emulator tried and couldn't — a bad address or domain in a poke, or a switch that core doesn't have. Hover it for the whole reason.");
            Step(5, "A redeem does nothing: check the master switch, then the effect's own tick, then the global cooldown, then \"how many at once\", and finally — for Reset the game — \"allow destructive effects\". The viewer's reply says which it was.");
            Step(6, "The Lua Console says comm is nil (or similar): your BizHawk is too old for the HTTP calls the script needs. Update BizHawk.");
            Step(7, "The game stutters while this is running: almost always the port. The script talks to one port and one address; if the app has moved, every poll pays for a failed connection first. Save the script again from the editor so it picks the new port up.");
            Step(8, "An effect seemed to stick: the script ends anything it is running by itself if the app goes quiet, and tidies up completely when BizHawk closes. \"Stop everything\" / 🔇 clears the lot by hand.");
            Step(9, "A poke does nothing: wrong domain, wrong address for your ROM revision, or the game is writing its own value straight back — try Hold. Test it with ▶ while the right game is loaded.");
            Step(10, "Chat can't see what's happening: add the /gamefx Browser source (Settings → Overlay → Copy game effects URL) and tick \"say in chat what fired\".");

            Section("Where redeems pop up");
            Step(1, "Settings → Overlay → open the layout editor. \"Redeem video / image\" is the outlined area: drag its green tab to move it, drag the corner to resize it. Clips scale to fit and keep their shape. The separate /effects source follows the same box.");
            Step(2, "\"Redeem message\" is the big \"viewer redeemed …\" text (the other pop-up messages use it too). Drag and resize it like any block, and set its font, size and colours in the panel.");
            Step(3, "Untick either one to keep it off the stream; a hidden clip's sound still plays. ↺ puts one back where it started.");

            Section("Goals (progress bars)");
            Img("goals.png");
            Step(1, "Settings → Overlay → 🎯 Goals. Add up to 8 goals: name, current, target, and a bar color.");
            Step(2, "Enable the Goals block in the layout editor to show them on stream.");
            Step(3, "Keep the window open during the stream and tap +1 (or type a number) as things happen — OBS updates instantly.");

            Section("Randomizer tracker (key items & quests)");
            Body("A board of key items, quests and bosses you click off as you find them — on your screen and on stream at the same time. Built for randomizers, where the whole point is \"what have I got so far?\".");
            Step(1, "Open it from the chat window's 🎲 button (it docks under the chat), or Settings → Overlay → 🎲 Randomizer tracker for its own window. The ⬍ button moves it between the two, and the pop-out window pins on top for a second monitor.");
            Step(2, "Hit 📚 and add a built-in set — 60 of them across NES, SNES, PS1 and PS2 (Final Fantasy, Dragon Warrior, Chrono Trigger, Zelda, Super Metroid, Kingdom Hearts, Persona…). It's copied into your own list, so edit it however you like.");
            Step(3, "Click an item when you find it: it lights up here and on the overlay instantly. Right-click takes it back. Counter items (Mini Medals 7/110) go up one per click, or ten with Shift held.");
            Step(4, "✎ edits the board: rename items, remove them, add your own, add and delete groups. Typing \"Dragon Orbs *8\" makes a counter out of eight. ↺ resets the run without losing the list.");
            Step(5, "Link a board to a game in the ✎ footer and it comes up by itself when you start that game's session.");
            Step(6, "For stream: Settings → Overlay → RANDOMIZER TRACKER → copy the tracker URL into an OBS Browser source, then open the editor URL in a browser to size it, set columns, colour and whether found items stay or disappear. It saves as you go.");
            Step(7, "The overlay panel fits itself to the list: it grows and shrinks as the board changes, and steps the text down instead of cutting the bottom off. Untick \"Auto-fit to the list\" in the editor if you'd rather set the height yourself.");
            Step(8, "It starts two columns wide — set any number you like in the editor's Columns box (the slider goes to 8, the box up to 24). Colours follow whatever theme the app is wearing; 🎨 in the ✎ footer gives one board its own colour instead, and right-clicking 🎨 hands it back to the theme.");

            Section("Stream stats & recap");
            Img("stats.png");
            Step(1, "Chat window → 📊 Stats: uptime, messages, unique chatters, top 5 chatters, games played, redeems, requests, and points handed out — live.");
            Step(2, "\"Copy\" puts a ready-to-paste summary on your clipboard for Discord or socials, and \"Share to Discord\" posts it for you.");
            Step(3, "Forgot to share one? Pick an earlier stream from the list at the top of Stats, then copy or share it as usual; its date goes in the recap. The last 100 streams are kept. A new stream starts when you open the app, or when chat picks up again after 4 quiet hours.");
            Step(4, "\"📈 Graphs\" in Stats shows your numbers from stream to stream; point at a bar for its date and value. Tick \"Sample data\" for made-up streams to take screenshots of: Stats shows them too, nothing is saved, and yours come back when you untick it.");
            Step(5, "Let viewers see the graphs: Settings → Overlay → \"Copy graphs URL\", added to OBS as a Browser source. Add ?view=one for one big graph at a time.");

            Section("Hotkeys");
            Step(1, "Settings → Hotkeys: click any box, press a key combo, done. All hotkeys work globally, even mid-game.");
            Step(2, "Give every redeem its own hotkey — pressing it fires the redeem instantly and free (sound, effect, video, and voice morph included). Or click \"Apply defaults\" to map Ctrl+Shift+1–9 to your first nine.");
            Step(3, "The panic key (default Ctrl+Shift+0) stops effects and ends the active voice morph.");
            Step(4, "Session hotkeys live here too: start/stop the session, clip a moment, and quick note.");

            Section("Backup & restore");
            Img("settings-backup.png");
            Step(1, "Settings → Backup → \"Export backup…\" writes one zip containing everything: games, settings, theme, overlays, points, custom voices, morphs, and streaks.");
            Step(2, "\"Import backup…\" restores a zip — your current data is saved to a safety backup first, then the app restarts with the imported data.");
            Step(3, "Great for reinstalls or moving to a new PC.");

            Section("Follow, sub & gift alerts, and the activity feed");
            Body("Play your own sound or video when someone follows, subs, gifts subs, cheers bits, raids, shares or sends a gift. A live Activity Feed can also show all of it on your overlay.");
            Step(1, "Settings → Chat → 🎁 Follow, Sub & Gift Alerts: every kind has its own row. Click \"Pick a sound…\" or \"Pick a video…\", set the volume, add an effect if you like, and press ▶ to try it. Videos show on your overlay in OBS, in the same spot as redeem videos; use MP4 or WebM. If the video has its own sound, leave the sound empty.");
            Body("Gifts go by coin value: the highest tier a gift reaches is the one that plays, so a small gift can play a chime and a 1000-coin gift your big video. Bits and Super Chats use those tiers too unless you pick something for them, and gift subs use the new sub's. Super Chats and YouTube members have their own rows at the bottom.");
            Body("Alerts wait their turn behind redeems, so two never play at once. In a rush of follows or shares only a few play and the rest just show in the feed. Twitch subs, bits and raids come straight from your Twitch connection. Twitch follows need you logged in to Twitch in the Chat window as the channel you stream on, and can take about 10 seconds to show. Kick follows need Social Stream Ninja. YouTube doesn't tell anyone about free subscribes.");
            Step(2, "Two ways to show it. (a) Activity Feed — a live scrolling list: open the overlay with ?edit, tick \"Activity Feed\", drag it where you like; new gifts/follows/subs/raids/redeems slide in. (b) Activity Ticker — a separate banner (Settings → Overlay → \"Copy ticker URL\") that shows the latest of each and swaps the name in place. Add the ticker URL as its own OBS Browser source, then click \"Copy editor URL\", open it in a browser, and design the ticker live — pick slots with checkboxes, set size, scroll direction & speed, position, colour and opacity. Changes save and update OBS instantly, exactly like the main overlay's edit mode.");
            Step(3, "Gifts, follows and subs are also tallied in Stream Stats and included in the recap.");
            Step(4, "Share the recap to Discord: open Stream Stats → \"📤 Share to Discord\". It goes as a picture in your theme's colours: the numbers graphed against your earlier streams, with top chatters and gifters. It posts through the companion bot (into your recap/tavern/clips channel) or a webhook if that's all you've set. Admins can pick the recap channel in Discord with !gh setup recapchannel.");
            Step(5, "Gifts, follows and subs come from the YouTube and TikTok connections themselves, TikFinity, Twitch or Social Stream Ninja. With both a direct connection and SSN on, each one counts once. If a gift ever doesn't trigger, a diagnostic log at %AppData%\\LazerGuanas Game Hunter\\events-debug.log captures the raw event so mappings can be tuned.");

            Section("Bot update announcements (Discord)");
            Body("The companion bot can announce new Game Hunter releases in your Discord.");
            Step(1, "In the Discord channel you want announcements in, an admin types: !gh setup updatechannel. The bot posts there whenever a new Game Hunter version is released. Turn it off with !gh setup updateoff.");

            Section("Tavern Tales — the chat RPG (needs the companion bot)");
            Body("A text RPG your community plays by typing \"tt <command>\" — in Discord and in your stream chat, sharing one character. It runs on the LazerGuanas Discord bot; Game Hunter forwards chat commands to it.");
            Step(1, "Set up the bot (see its README) and, in Settings → Chat → ⚙ Features → Discord, paste the Bot ingest URL + token, then tick \"Let chatters play Tavern Tales from chat\".");
            Step(2, "Every command starts with tt. Discord players just start: tt create <class> <race> [name], then tt adventure. Everyone in the channel sees the fights — great for drawing a crowd. Want a fresh start? tt new <class> <race> [name].");
            Step(3, "Stream-chat viewers link first: tt play <their Discord @username> → the bot DMs them a code → they type tt confirm <code> in chat. Now their chat and Discord share the same hero.");
            Step(4, "Play commands: tt help (menu) · tt char · tt skills · tt zones · tt adventure · in combat tt attack / tt skill <#> / tt use / tt flee · tt inv · tt equip <#> · tt shop / tt buy / tt sell · tt rest · tt leaderboard.");
            Step(5, "Gather & craft: tt chop / mine / fish / forage / dig / scavenge for materials, then tt recipes · tt craft <#> · tt brew <#> · tt enchant <#> to make and upgrade gear. Sell surplus with tt sell junk.");
            Step(6, "Progression & raids: beat a zone's boss with tt boss to unlock the next zone. Raids (a shared boss) are announced every 6–12 hours — viewers tt raid join, then it auto-battles and everyone who joins shares the loot (fall in a raid and you revive after, with reduced rewards).");
            Step(7, "Tavern Tales chat is auto-ignored by TTS (both commands and the bot's replies), so it won't spam your text-to-speech.");

            Section("Updates");
            Step(1, "The app checks for updates at launch and installs them silently — windows you had open reopen afterward, and your data is untouched.");
            Step(2, "The ↻ button in the top bar checks manually any time.");
        }

        // ---- theme ----

        // Copies every field — the text colours and pattern included, or picking the
        // Light preset would silently keep the dark theme's cream text.
        private static ThemeSettings Clone(ThemeSettings t) => new()
        {
            PresetName = t.PresetName, Accent = t.Accent, AccentDeep = t.AccentDeep,
            Accent2 = t.Accent2, BgBase = t.BgBase, BgTile = t.BgTile,
            Text = t.Text, TextDim = t.TextDim, TextFaint = t.TextFaint,
            Pattern = t.Pattern,
        };

        private static List<PresetVm> BuildPresetVms()
        {
            var list = new List<PresetVm>();
            foreach (var p in ThemeSettings.Presets) list.Add(new PresetVm(p));
            return list;
        }

        private void BuildCustomRows()
        {
            CustomColors.Children.Clear();
            foreach (var slot in _slots)
                CustomColors.Children.Add(BuildColorRow(slot.label, slot.get(_theme), hex =>
                {
                    slot.set(_theme, hex);
                    _theme.PresetName = "Custom";
                    ApplyLive();
                    BuildCustomRows();
                }));
            SyncPatternCombo();
        }

        // ── Background pattern ───────────────────────────────────────────────
        private bool _syncingPattern;

        /// <summary>Points the pattern dropdown at the theme's current pattern without
        /// firing a re-apply. Runs whenever the theme object is swapped or rebuilt.</summary>
        private void SyncPatternCombo()
        {
            _syncingPattern = true;
            try
            {
                if (PatternCombo.ItemsSource == null) PatternCombo.ItemsSource = ThemeSettings.Patterns;
                var current = ThemeSettings.Patterns.FirstOrDefault(
                    x => string.Equals(x, _theme.Pattern, StringComparison.OrdinalIgnoreCase)) ?? "Scales";
                PatternCombo.SelectedItem = current;
            }
            finally { _syncingPattern = false; }
        }

        private void Pattern_Changed(object sender, SelectionChangedEventArgs e)
        {
            if (_syncingPattern || PatternCombo.SelectedItem is not string pattern) return;
            _theme.Pattern = pattern;      // a preset with a different pattern is still that preset
            ApplyLive();
        }

        private FrameworkElement BuildColorRow(string label, string hex, Action<string> onPick)
        {
            var row = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 5) };
            row.Children.Add(new TextBlock
            {
                Text = label, Foreground = Brush("#a8c488"), FontSize = 12,
                VerticalAlignment = VerticalAlignment.Center, Width = 128,
            });
            var swatch = new Border
            {
                Width = 26, Height = 22, CornerRadius = new CornerRadius(3),
                BorderBrush = Brush("#4a7c3a"), BorderThickness = new Thickness(1),
                Background = Brush(hex), Margin = new Thickness(0, 0, 8, 0),
                Cursor = System.Windows.Input.Cursors.Hand, ToolTip = "Pick a color",
            };
            swatch.MouseLeftButtonUp += (_, _) =>
            {
                var picked = ColorPickerWindow.Pick(this, hex);
                if (picked != null) onPick(picked);
            };
            row.Children.Add(swatch);
            row.Children.Add(new TextBlock
            {
                Text = hex, Foreground = Brush("#e8e0c4"), FontFamily = new FontFamily("Consolas"),
                FontSize = 12, VerticalAlignment = VerticalAlignment.Center,
            });
            return row;
        }

        private void Preset_Click(object sender, RoutedEventArgs e)
        {
            if (sender is FrameworkElement fe && fe.Tag is PresetVm vm)
            {
                _theme = Clone(vm.Source);
                ApplyLive();
                BuildCustomRows();
            }
        }

        private void ResetTheme_Click(object sender, RoutedEventArgs e)
        {
            _theme = Clone(ThemeSettings.Presets[0]);
            ApplyLive();
            BuildCustomRows();
        }

        private void ApplyLive() => ThemeService.Apply(_theme);

        /// <summary>Opens (creating if needed) the per-user ThemeArt folder in Explorer so the
        /// streamer can drop artwork without hunting for the AppData path.</summary>
        private void OpenThemeArt_Click(object sender, RoutedEventArgs e)
        {
            OverlayServer.OpenThemeArtFolder();
        }

        private static SolidColorBrush Brush(string hex) => GameTracker.Services.ThemeService.MapBrush(hex);

        // ---- chat ----

        private void AutoConnect_Changed(object sender, RoutedEventArgs e)
        {
            if (!_ready) return;
            var s = SettingsService.LoadChat();
            s.AutoConnect = AutoConnectCheck.IsChecked == true;
            SettingsService.SaveChat(s);
        }

        private void Opacity_Changed(object sender, RoutedPropertyChangedEventArgs<double> e)
        {
            if (!_ready) return;
            var s = SettingsService.LoadChat();
            s.Opacity = OpacitySlider.Value;
            SettingsService.SaveChat(s);
            ChatWindow.Current?.ApplyChatOpacity(OpacitySlider.Value);
        }

        // ---- text to speech ----

        private ChatTtsSettings ReadTtsUi()
        {
            // Mutate the stored settings so fields this page doesn't own (e.g. the Voice
            // Lab's custom voices) survive every save.
            var t = SettingsService.LoadTts();
            var profile = TtsVoice.SelectedItem as VoiceProfile;
            t.Enabled = TtsEnabled.IsChecked == true;
            t.OutputDevice = SelectedTtsOutput();
            t.PerChatterVoices = TtsPerChatter.IsChecked == true;
            t.Voice = profile?.Voice ?? string.Empty;
            t.Effect = profile?.Effect ?? "normal";
            t.Rate = (int)TtsRate.Value;
            t.Volume = (int)TtsVolume.Value;
            t.ReadName = TtsReadName.IsChecked == true;
            t.SkipCommands = TtsSkipCommands.IsChecked == true;
            t.SkipRedeemMessages = TtsSkipRedeems.IsChecked == true;
            t.SkipLinks = TtsSkipLinks.IsChecked == true;
            t.SkipEmotes = TtsSkipEmotes.IsChecked == true;
            t.BleepBadWords = TtsBleepBadWords.IsChecked == true;
            t.IgnoreUsers = SplitList(TtsIgnoreUsers.Text);
            t.IgnoreKeywords = SplitList(TtsIgnoreKeywords.Text);
            t.BadWords = SplitList(TtsBadWords.Text);
            // Max spoken length: 0 = no limit, else clamp to something sane.
            if (int.TryParse(TtsMaxChars.Text.Trim(), out var maxCh))
                t.MaxChars = maxCh <= 0 ? 0 : Math.Clamp(maxCh, 50, 2000);
            return t;
        }

        private static List<string> SplitList(string text) =>
            (text ?? string.Empty)
                .Split(new[] { ',', '\n', '\r' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .Where(s => s.Length > 0)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();

        private void ResetBadWords_Click(object sender, RoutedEventArgs e)
        {
            TtsBadWords.Text = string.Join(", ", GameTracker.Models.BadWordDefaults.Words);
            SaveTts();   // persist immediately so a reset sticks even without leaving the field
        }

        private void BadWordTest_Click(object sender, RoutedEventArgs e)
        {
            // Play a sample containing a censored word through the current voice so the
            // streamer hears the chicken bawk. Uses the words currently in the box.
            var words = SplitList(TtsBadWords.Text);
            _ttsTest.BleepBadWords = TtsBleepBadWords.IsChecked == true;
            _ttsTest.SetBadWords(words);
            _ttsTest.OutputDevice = SelectedTtsOutput();

            var sample = words.FirstOrDefault(w => w.Length >= 3) ?? "shit";
            var profile = TtsVoice.SelectedItem as VoiceProfile;
            _ttsTest.StopAll();
            _ttsTest.Speak($"Bad word filter test. That was some real {sample}, right there.",
                profile?.Voice, profile?.Effect ?? "normal", (int)TtsRate.Value, (int)TtsVolume.Value);
        }

        private void UpdateVoicePickerState()
        {
            bool perChatter = TtsPerChatter.IsChecked == true;
            TtsVoice.IsEnabled = !perChatter;
            TtsVoiceLbl.Foreground = new SolidColorBrush(
                perChatter ? Color.FromRgb(0x50, 0x60, 0x50) : Color.FromRgb(0xa8, 0xc4, 0x88));
        }

        private void SaveTts()
        {
            if (!_ready) return;
            SettingsService.SaveTts(ReadTtsUi());
            ChatWindow.Current?.ReloadTts();
        }

        private void Tts_Changed(object sender, RoutedEventArgs e) => SaveTts();
        private void Tts_Slider(object sender, RoutedPropertyChangedEventArgs<double> e) => SaveTts();

        private void TtsPerChatter_Changed(object sender, RoutedEventArgs e)
        {
            UpdateVoicePickerState();
            SaveTts();
        }

        private void VoiceLab_Click(object sender, RoutedEventArgs e)
        {
            new VoiceLabWindow { Owner = this }.ShowDialog();
            // Refresh the voice list — custom voices may have been added/removed.
            var tts = SettingsService.LoadTts();
            var selected = TtsVoice.SelectedItem as VoiceProfile;
            _profiles = TtsService.AllProfiles(tts.Custom);
            TtsVoice.ItemsSource = _profiles;
            TtsVoice.SelectedItem = _profiles.FirstOrDefault(p =>
                selected != null && p.Voice == selected.Voice && p.Effect == selected.Effect)
                ?? _profiles.FirstOrDefault();
        }

        private void VoiceMorph_Click(object sender, RoutedEventArgs e)
        {
            var w = new VoiceMorphWindow { Owner = this };
            w.ShowDialog();
            if (w.OpenObsHelpRequested) ShowHelpSection(VoiceMorphObsSection);
        }

        private void TtsTest_Click(object sender, RoutedEventArgs e)
        {
            // Test the currently-selected single voice (random-per-chatter picks live in chat).
            var profile = TtsVoice.SelectedItem as VoiceProfile;
            _ttsTest.OutputDevice = SelectedTtsOutput();
            _ttsTest.StopAll();
            _ttsTest.Speak("This is a text to speech test. Your chat will sound like this.",
                profile?.Voice, profile?.Effect ?? "normal", (int)TtsRate.Value, (int)TtsVolume.Value);
        }

        private void Features_Click(object sender, RoutedEventArgs e) => OpenFeatures(false);

        private void OpenFeatures(bool pointsTab)
        {
            var win = new ChatFeaturesWindow(pointsTab) { Owner = this };
            if (win.ShowDialog() == true)
            {
                ChatWindow.Current?.ReloadFeatures();
                Main?.RefreshHotkeys();   // redeem list (and its hotkeys) may have changed
            }
        }

        private void SoundAlerts_Click(object sender, RoutedEventArgs e)
        {
            var win = new SoundAlertsWindow { Owner = this };
            if (win.ShowDialog() == true) ChatWindow.Current?.ReloadSoundAlerts();
        }

        private void GameEffects_Click(object sender, RoutedEventArgs e)
        {
            var w = new GameEffectsWindow { Owner = this };
            w.ShowDialog();
            if (w.OpenHelpRequested) ShowHelpSection(GameEffectsSection);
        }

        private void ScanPalworld_Click(object sender, RoutedEventArgs e) => new GameScanWindow { Owner = this }.Show();

        private void TavernControl_Click(object sender, RoutedEventArgs e) =>
            new TavernControlWindow { Owner = this }.ShowDialog();

        private void GiftAlerts_Click(object sender, RoutedEventArgs e)
        {
            // The window persists and calls ChatWindow.ReloadFeatures() itself on Save.
            new GiftAlertsWindow { Owner = this }.ShowDialog();
        }

        // ---- overlay ----

        private string OverlayUrl => $"http://localhost:{OverlayServer.Port}/";

        private void ApplyPort_Click(object sender, RoutedEventArgs e)
        {
            if (!int.TryParse(PortBox.Text.Trim(), out int port) || port is < 1 or > 65535)
            {
                OverlayStatus.Text = "Enter a port between 1 and 65535 (default 3620).";
                return;
            }
            SettingsService.SaveOverlayPort(port);
            OverlayServer.Restart();
            PortBox.Text = OverlayServer.Port.ToString();
            UpdateOverlayStatus();
        }

        private void CopyUrl_Click(object sender, RoutedEventArgs e)
        {
            try { Clipboard.SetText(OverlayUrl); OverlayStatus.Text = "Copied: " + OverlayUrl; }
            catch { /* clipboard can be momentarily locked */ }
        }

        private void CopyEffectsUrl_Click(object sender, RoutedEventArgs e)
        {
            var url = OverlayUrl + "effects";
            try { Clipboard.SetText(url); OverlayStatus.Text = "Copied: " + url + " — add as a transparent OBS Browser source."; }
            catch { /* clipboard can be momentarily locked */ }
        }

        private void CopyHistoryUrl_Click(object sender, RoutedEventArgs e)
        {
            var url = OverlayUrl + "history";
            try { Clipboard.SetText(url); OverlayStatus.Text = "Copied: " + url + " — add as its own OBS Browser source, 1280 x 720."; }
            catch { OverlayStatus.Text = "Couldn't reach the clipboard — the URL is " + url; }
        }

        private void CopyGameFxUrl_Click(object sender, RoutedEventArgs e)
        {
            var url = OverlayUrl + "gamefx";
            try
            {
                Clipboard.SetText(url);
                OverlayStatus.Text = "Copied: " + url +
                    " — add as its own OBS Browser source over your game; it only draws while an effect is running.";
            }
            catch { /* clipboard can be momentarily locked */ }
        }

        // The Tavern Control menu has buttons on two pages; say "copied" on the one in view.
        private void MenuCopied(string text)
        {
            OverlayStatus.Text = text;
            TavernStatus.Text = text;
        }

        private void CopyMenuUrl_Click(object sender, RoutedEventArgs e)
        {
            var url = OverlayUrl + "menu";
            try { Clipboard.SetText(url); MenuCopied("Copied: " + url + " — add as its own OBS Browser source; it hides itself while nothing is for sale."); }
            catch { /* clipboard can be momentarily locked */ }
        }

        private void CopyMenuEditUrl_Click(object sender, RoutedEventArgs e)
        {
            var url = OverlayUrl + "menu?edit";
            try { Clipboard.SetText(url); MenuCopied("Copied editor URL — open it in a browser to style the menu; changes save & update OBS live."); }
            catch { /* clipboard can be momentarily locked */ }
        }

        private void CopyFrameUrl_Click(object sender, RoutedEventArgs e)
        {
            var url = OverlayUrl + "frame";
            try { Clipboard.SetText(url); OverlayStatus.Text = "Copied: " + url + " — add as a Browser source and resize it around your game."; }
            catch { /* clipboard can be momentarily locked */ }
        }

        private void CopyFrameEditUrl_Click(object sender, RoutedEventArgs e)
        {
            var url = OverlayUrl + "frame?edit";
            try { Clipboard.SetText(url); OverlayStatus.Text = "Copied editor URL — open it in a browser to design the frame; changes save & update OBS live."; }
            catch { /* clipboard can be momentarily locked */ }
        }

        private void CopyTickerUrl_Click(object sender, RoutedEventArgs e)
        {
            var url = OverlayUrl + "ticker";
            try { Clipboard.SetText(url); OverlayStatus.Text = "Copied: " + url + " — add as its own OBS Browser source (a thin banner)."; }
            catch { /* clipboard can be momentarily locked */ }
        }

        private void CopyTickerEditUrl_Click(object sender, RoutedEventArgs e)
        {
            var url = OverlayUrl + "ticker?edit";
            try { Clipboard.SetText(url); OverlayStatus.Text = "Copied editor URL — open it in a browser to design the ticker; changes save & update OBS live."; }
            catch { /* clipboard can be momentarily locked */ }
        }

        private void CopyTrackerUrl_Click(object sender, RoutedEventArgs e)
        {
            var url = OverlayUrl + "tracker";
            try { Clipboard.SetText(url); OverlayStatus.Text = "Copied: " + url + " — add as its own OBS Browser source for the item board."; }
            catch { /* clipboard can be momentarily locked */ }
        }

        private void CopyTrackerEditUrl_Click(object sender, RoutedEventArgs e)
        {
            var url = OverlayUrl + "tracker?edit";
            try { Clipboard.SetText(url); OverlayStatus.Text = "Copied editor URL — open it in a browser to design the board; changes save & update OBS live."; }
            catch { /* clipboard can be momentarily locked */ }
        }

        private void Tracker_Click(object sender, RoutedEventArgs e) =>
            TrackerWindow.Open(Application.Current.MainWindow);

        private static readonly Dictionary<string, (string icon, string label)> TickerSlotDefs = new()
        {
            ["sub"] = ("⭐", "Newest Sub"), ["follow"] = ("➕", "Newest Follower"), ["gift"] = ("🎁", "Latest Gift"),
            ["raid"] = ("⚔️", "Latest Raid"), ["redeem"] = ("✨", "Last Redeem"), ["clip"] = ("🎬", "Last Clip"),
        };

        // A small WPF stand-in for the /ticker overlay, built from the saved config.
        private void RenderTickerPreview()
        {
            if (TickerPreviewBar == null) return;
            TickerPreviewBar.Children.Clear();

            var kinds = new List<string> { "sub", "follow", "gift" };
            string accent = "#7cc44a";
            bool labels = true;
            try
            {
                var json = SettingsService.LoadOverlayTicker();
                if (!string.IsNullOrWhiteSpace(json))
                {
                    var o = JObject.Parse(json);
                    if (o["kinds"] is JArray a && a.Count > 0)
                        kinds = a.Select(x => (string?)x ?? "").Where(s => s.Length > 0).ToList();
                    accent = (string?)o["accent"] ?? accent;
                    if (o["labels"] != null) labels = (bool)o["labels"]!;
                }
            }
            catch { /* fall back to defaults */ }

            var accentBrush = Brush2(accent);
            bool first = true;
            foreach (var k in kinds)
            {
                if (!TickerSlotDefs.TryGetValue(k, out var d)) continue;
                if (!first)
                    TickerPreviewBar.Children.Add(new Border
                    { Width = 1, Background = new SolidColorBrush(Color.FromArgb(70, 124, 196, 74)), Margin = new Thickness(0, 6, 0, 6) });
                first = false;

                var slot = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(10, 6, 10, 6), VerticalAlignment = VerticalAlignment.Center };
                slot.Children.Add(new TextBlock { Text = d.icon, FontSize = 16, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 7, 0) });
                var txt = new StackPanel();
                if (labels)
                    txt.Children.Add(new TextBlock { Text = d.label.ToUpperInvariant(), FontSize = 8, FontWeight = FontWeights.Bold, Foreground = accentBrush });
                txt.Children.Add(new TextBlock { Text = "—", FontSize = 14, FontWeight = FontWeights.Bold, Foreground = Brushes.White });
                slot.Children.Add(txt);
                TickerPreviewBar.Children.Add(slot);
            }
        }

        private static SolidColorBrush Brush2(string hex)
        {
            try { return new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex)); }
            catch { return new SolidColorBrush(Color.FromRgb(0x7c, 0xc4, 0x4a)); }
        }

        private void ChatLines_Changed(object sender, RoutedEventArgs e)
        {
            if (!_ready || !int.TryParse(ChatLinesBox.Text.Trim(), out int n)) return;
            n = Math.Clamp(n, 5, 100);
            ChatLinesBox.Text = n.ToString();
            SettingsService.SaveOverlayChatLines(n);
            ChatWindow.Current?.ReloadOverlayLines();
            OverlayStatus.Text = $"Chat set to {n} lines — refresh the OBS source to apply.";
        }

        private void EditLayout_Click(object sender, RoutedEventArgs e)
        {
            if (!OverlayServer.IsRunning)
            {
                OverlayStatus.Text = "Overlay server isn't running — can't open the editor.";
                return;
            }
            var url = OverlayUrl + "?edit=1";
            try
            {
                Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
                OverlayStatus.Text = "Opened the layout editor in your browser — it saves automatically.";
            }
            catch { OverlayStatus.Text = "Couldn't open a browser. Go to " + url + " manually."; }
        }

        private void TextPanels_Click(object sender, RoutedEventArgs e)
        {
            if (_textPanelsWindow != null) { _textPanelsWindow.Activate(); return; }
            _textPanelsWindow = new TextPanelsWindow { Owner = this };
            _textPanelsWindow.Closed += (_, _) => _textPanelsWindow = null;
            _textPanelsWindow.Show();
        }

        private GoalsWindow? _goalsWindow;

        private void Goals_Click(object sender, RoutedEventArgs e)
        {
            if (_goalsWindow != null) { _goalsWindow.Activate(); return; }
            _goalsWindow = new GoalsWindow { Owner = this };
            _goalsWindow.Closed += (_, _) => _goalsWindow = null;
            _goalsWindow.Show();
        }

        private CountersWindow? _countersWindow;

        private VoiceClipWindow? _voiceClipWindow;

        private void VoiceClips_Click(object sender, RoutedEventArgs e)
        {
            if (_voiceClipWindow != null) { _voiceClipWindow.Activate(); return; }
            _voiceClipWindow = new VoiceClipWindow { Owner = this };
            _voiceClipWindow.Closed += (_, _) => _voiceClipWindow = null;
            _voiceClipWindow.Show();
        }

        private void Counters_Click(object sender, RoutedEventArgs e)
        {
            if (_countersWindow != null) { _countersWindow.Activate(); return; }
            _countersWindow = new CountersWindow { Owner = this };
            _countersWindow.Closed += (_, _) => _countersWindow = null;
            _countersWindow.Show();
        }

        private void UpdateOverlayStatus() =>
            OverlayStatus.Text = OverlayServer.IsRunning
                ? $"Serving at {OverlayUrl} — use this as the OBS Browser source URL."
                : "Overlay server is not running" +
                  (string.IsNullOrEmpty(OverlayServer.LastError) ? "." : $": {OverlayServer.LastError}. Try another port.");

        // ---- hotkeys ----

        private Action<HotkeyBinding>? _hotkeyCapture;
        private Button? _hotkeyCaptureBtn;
        private string _hotkeyCaptureOldLabel = string.Empty;

        private static MainWindow? Main => Application.Current.MainWindow as MainWindow;

        private void BuildHotkeys()
        {
            EndHotkeyCapture(cancel: true);
            HotkeysContent.Children.Clear();

            void Head(string t) => HotkeysContent.Children.Add(new TextBlock
            {
                Text = t, Foreground = (System.Windows.Media.Brush)FindResource("ThemeAccent"),
                FontSize = 13, FontWeight = FontWeights.Bold, Margin = new Thickness(0, 12, 0, 6),
            });
            void Note(string t) => HotkeysContent.Children.Add(new TextBlock
            {
                Text = t, Foreground = Brush("#7a9070"), FontSize = 11,
                TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 6),
            });

            Button KeyBtn(HotkeyBinding? current, Action<HotkeyBinding> apply)
            {
                var b = new Button
                {
                    Content = current?.Display ?? "click to set…",
                    Style = (Style)FindResource("Btn"),
                    MinWidth = 150,
                    Padding = new Thickness(9, 3, 9, 3),
                };
                b.Click += (_, _) => StartHotkeyCapture(b, apply);
                return b;
            }

            Grid Row(string label, HotkeyBinding? current, Action<HotkeyBinding> apply, Action? clear)
            {
                var g = new Grid { Margin = new Thickness(0, 0, 0, 5) };
                g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                var lb = new TextBlock
                {
                    Text = label, Foreground = Brush("#e8e0c4"), FontSize = 12,
                    VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis,
                };
                g.Children.Add(lb);
                var kb = KeyBtn(current, apply);
                Grid.SetColumn(kb, 1);
                g.Children.Add(kb);
                if (clear != null)
                {
                    var cb = new Button
                    {
                        Content = "✕", Style = (Style)FindResource("Btn"),
                        Margin = new Thickness(5, 0, 0, 0), Padding = new Thickness(7, 3, 7, 3),
                        ToolTip = "Remove this hotkey",
                    };
                    cb.Click += (_, _) => clear();
                    Grid.SetColumn(cb, 2);
                    g.Children.Add(cb);
                }
                return g;
            }

            Note("Click a box, then press the key combo you want. Esc cancels. Hotkeys work globally, even while you're in-game.");

            Head("SESSION");
            var cfg = SettingsService.LoadHotkeys();
            HotkeysContent.Children.Add(Row("Start / stop session", cfg.Toggle,
                b => { var c = SettingsService.LoadHotkeys(); c.Toggle = b; SettingsService.SaveHotkeys(c); Main?.RefreshHotkeys(); BuildHotkeys(); }, null));
            HotkeysContent.Children.Add(Row("Clip a moment", cfg.Clip,
                b => { var c = SettingsService.LoadHotkeys(); c.Clip = b; SettingsService.SaveHotkeys(c); Main?.RefreshHotkeys(); BuildHotkeys(); }, null));
            HotkeysContent.Children.Add(Row("Quick note", cfg.Note,
                b => { var c = SettingsService.LoadHotkeys(); c.Note = b; SettingsService.SaveHotkeys(c); Main?.RefreshHotkeys(); BuildHotkeys(); }, null));

            Head("EFFECTS");
            HotkeysContent.Children.Add(Row("Panic: stop effects + end morph", cfg.FxStop,
                b => { var c = SettingsService.LoadHotkeys(); c.FxStop = b; SettingsService.SaveHotkeys(c); Main?.RefreshHotkeys(); BuildHotkeys(); }, null));

            Head("REDEEMS (fire free, no point cost)");
            var features = SettingsService.LoadChatFeatures();
            if (features.Redeems.Count == 0)
                Note("No redeems yet — create some in Settings → Chat → Features first.");
            for (int i = 0; i < features.Redeems.Count && i < 24; i++)
            {
                int idx = i;
                var r = features.Redeems[i];
                var label = string.IsNullOrWhiteSpace(r.Command) ? $"(redeem {i + 1})" : r.Command;
                HotkeysContent.Children.Add(Row(label, r.Hotkey,
                    b =>
                    {
                        var f = SettingsService.LoadChatFeatures();
                        if (idx < f.Redeems.Count) f.Redeems[idx].Hotkey = b;
                        SettingsService.SaveChatFeatures(f);
                        Main?.RefreshHotkeys();
                        BuildHotkeys();
                    },
                    () =>
                    {
                        var f = SettingsService.LoadChatFeatures();
                        if (idx < f.Redeems.Count) f.Redeems[idx].Hotkey = null;
                        SettingsService.SaveChatFeatures(f);
                        Main?.RefreshHotkeys();
                        BuildHotkeys();
                    }));
            }

            if (features.Redeems.Count > 0)
            {
                var defBtn = new Button
                {
                    Content = "Apply defaults: Ctrl+Shift+1…9 to the first nine",
                    Style = (Style)FindResource("Btn"),
                    HorizontalAlignment = HorizontalAlignment.Left,
                    Margin = new Thickness(0, 6, 0, 0),
                };
                defBtn.Click += (_, _) =>
                {
                    var f = SettingsService.LoadChatFeatures();
                    for (int i = 0; i < f.Redeems.Count && i < 9; i++)
                        f.Redeems[i].Hotkey = new HotkeyBinding(
                            System.Windows.Input.ModifierKeys.Control | System.Windows.Input.ModifierKeys.Shift,
                            System.Windows.Input.Key.D1 + i);
                    SettingsService.SaveChatFeatures(f);
                    Main?.RefreshHotkeys();
                    BuildHotkeys();
                };
                HotkeysContent.Children.Add(defBtn);
            }

            Note("Counter +/- hotkeys are set per counter in Settings → Overlay → Counters.");
        }

        private void StartHotkeyCapture(Button b, Action<HotkeyBinding> apply)
        {
            EndHotkeyCapture(cancel: true);
            Main?.PauseHotkeys();          // release globals so the combo reaches us
            _hotkeyCapture = apply;
            _hotkeyCaptureBtn = b;
            _hotkeyCaptureOldLabel = b.Content as string ?? "";
            b.Content = "press keys… (Esc cancels)";
            PreviewKeyDown += HotkeyCapture_KeyDown;
        }

        private void EndHotkeyCapture(bool cancel)
        {
            PreviewKeyDown -= HotkeyCapture_KeyDown;
            if (cancel && _hotkeyCaptureBtn != null)
                _hotkeyCaptureBtn.Content = _hotkeyCaptureOldLabel;
            _hotkeyCapture = null;
            _hotkeyCaptureBtn = null;
            Main?.RefreshHotkeys();        // re-register whatever is saved
        }

        private void HotkeyCapture_KeyDown(object sender, System.Windows.Input.KeyEventArgs e)
        {
            if (_hotkeyCapture == null) return;
            var key = e.Key == System.Windows.Input.Key.System ? e.SystemKey : e.Key;
            if (key is System.Windows.Input.Key.LeftCtrl or System.Windows.Input.Key.RightCtrl
                    or System.Windows.Input.Key.LeftShift or System.Windows.Input.Key.RightShift
                    or System.Windows.Input.Key.LeftAlt or System.Windows.Input.Key.RightAlt
                    or System.Windows.Input.Key.LWin or System.Windows.Input.Key.RWin) return;
            e.Handled = true;

            if (key == System.Windows.Input.Key.Escape) { EndHotkeyCapture(cancel: true); return; }

            var apply = _hotkeyCapture;
            _hotkeyCapture = null;
            PreviewKeyDown -= HotkeyCapture_KeyDown;
            apply(new HotkeyBinding(System.Windows.Input.Keyboard.Modifiers, key));
        }

        // ---- backup / restore ----

        private void ConnectionLog_Click(object sender, RoutedEventArgs e) => ConnectionLogWindow.Open(this);

        private void ExportBackup_Click(object sender, RoutedEventArgs e)
        {
            var dlg = new Microsoft.Win32.SaveFileDialog
            {
                Title = "Export backup",
                Filter = "Game Hunter backup (*.zip)|*.zip",
                FileName = $"GameHunter-backup-{DateTime.Now:yyyy-MM-dd}.zip",
            };
            if (dlg.ShowDialog(this) != true) return;
            try
            {
                BackupService.Export(dlg.FileName);
                BackupStatus.Text = "Backup saved: " + dlg.FileName;
            }
            catch (Exception ex) { BackupStatus.Text = "Export failed: " + ex.Message; }
        }

        private void ImportBackup_Click(object sender, RoutedEventArgs e)
        {
            var dlg = new Microsoft.Win32.OpenFileDialog
            {
                Title = "Import backup",
                Filter = "Game Hunter backup (*.zip)|*.zip",
            };
            if (dlg.ShowDialog(this) != true) return;
            if (!BackupService.LooksValid(dlg.FileName))
            {
                BackupStatus.Text = "That file doesn't look like a Game Hunter backup.";
                return;
            }
            if (MessageBox.Show(this,
                "Restore this backup? Your current data is saved to a safety backup first, then the app restarts.",
                "Import backup", MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes) return;

            try
            {
                var safety = BackupService.Import(dlg.FileName);
                BackupStatus.Text = "Restored. Safety backup: " + safety + " — restarting…";
                // Relaunch after a short delay so the single-instance mutex is free by the
                // time the new process starts.
                var exe = Environment.ProcessPath;
                if (exe != null)
                    System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(
                        "cmd.exe", $"/c timeout /t 2 /nobreak >nul & start \"\" \"{exe}\"")
                    { CreateNoWindow = true, UseShellExecute = false });
                Application.Current.Shutdown();
            }
            catch (Exception ex) { BackupStatus.Text = "Import failed: " + ex.Message; }
        }

        /// <summary>Docs capture: switch to a nav panel without a click event.</summary>
        public void ShowPanelForDocs(string panel) =>
            Nav_Click(panel switch
            {
                "chat" => NavChat, "overlay" => NavOverlay, "tavern" => NavTavern,
                "backup" => NavBackup, "help" => NavHelp, "hotkeys" => NavHotkeys,
                _ => NavAppearance,
            }, new RoutedEventArgs());

        private void Close_Click(object sender, RoutedEventArgs e) => Close();

        protected override void OnClosed(EventArgs e)
        {
            _ttsTest.Dispose();
            base.OnClosed(e);
        }

        public class PresetVm
        {
            public ThemeSettings Source { get; }
            public string PresetName => Source.PresetName;
            public Color AccentColor => Parse(Source.Accent);
            public Color Accent2Color => Parse(Source.Accent2);
            public Color BgColor => Parse(Source.BgBase);
            public PresetVm(ThemeSettings s) => Source = s;
            private static Color Parse(string hex)
            {
                try { return (Color)ColorConverter.ConvertFromString(hex); }
                catch { return Colors.Gray; }
            }
        }
    }
}
