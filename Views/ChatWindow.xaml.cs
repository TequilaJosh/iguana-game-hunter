using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Linq;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using GameTracker.Models;
using GameTracker.Services;
using GameTracker.Services.Chat;

namespace GameTracker.Views
{
    /// <summary>Merged live-chat window: Twitch, YouTube, TikTok, Social Stream Ninja, Restream.</summary>
    public partial class ChatWindow : Window
    {
        private const int MaxMessages = 400;
        private int _overlayLines = 20;   // how many recent messages feed the overlay (user-set)

        private readonly TwitchChatConnector _twitch = new();
        private readonly SocialStreamConnector _ssn = new();
        private readonly RestreamConnector _restream = new();
        private readonly YouTubeChatConnector _youtube = new();
        private readonly KickChatConnector _kick = new();
        private readonly TikTokChatConnector _tiktok = new();
        private readonly TikFinityConnector _tikfinity = new();
        private readonly ObservableCollection<ChatRow> _rows = new();
        private readonly List<ChatMessage> _recent = new();
        private readonly DispatcherTimer _overlayTimer;
        private bool _pinned;
        private bool _collapsed;
        private bool _chatDirty;

        private readonly SoundService _sound = new();
        private readonly TtsService _tts = new();
        private readonly ChatterVoiceService _voices = new();
        private ChatTtsSettings _ttsSettings = new();

        /// <summary>The live chat window, if open — lets Settings push changes to it.</summary>
        public static ChatWindow? Current { get; private set; }

        private bool _docsMode;

        /// <summary>Docs capture: placeholder values instead of personal ones, and never
        /// persist anything on close (the placeholders must not overwrite real settings).</summary>
        public void SanitizeForDocs()
        {
            _docsMode = true;
            TwitchBox.Text = "yourchannel";
            SsnBox.Text = "your-session-id";
            RestreamBox.Text = string.Empty;
            TikTokBox.Text = "@yourname";
            TikTokKeyBox.Password = string.Empty;
            TikFinityCheck.IsChecked = false;
            ShowTikTokMode();
            ShowLogins();
        }

        private const string AllChats = "All chats";
        private readonly ObservableCollection<string> _sendTargets = new() { AllChats };

        private ChatFeatureSettings _features = new();
        private readonly ChattersService _chattersSvc = new();
        private readonly StreakService _streaks = new();
        private DispatcherTimer? _chattersTimer;
        private ChattersWindow? _chattersWindow;
        private bool _chattersDirty;
        private int _boxColorIdx;

        /// <summary>Raised when a viewer runs "!request &lt;game&gt;" — (game title, requester, platform).</summary>
        public Action<string, string, string>? OnGameRequested;

        /// <summary>Raised when a clip happens in chat (!clip or a clip link) — (user, note/url).</summary>
        public Action<string, string>? OnClip;

        // Twitch clip links dropped in chat (clips.twitch.tv/… or twitch.tv/<ch>/clip/<id>),
        // with or without the https:// prefix.
        private static readonly System.Text.RegularExpressions.Regex ClipLinkRx = new(
            @"(?:https?://)?(?:clips\.twitch\.tv/[\w-]+|(?:www\.)?twitch\.tv/[\w-]+/clip/[\w-]+)",
            System.Text.RegularExpressions.RegexOptions.Compiled |
            System.Text.RegularExpressions.RegexOptions.IgnoreCase);

        private static readonly Brush DefaultUser = Frozen("#a8c488");

        public ChatWindow()
        {
            InitializeComponent();
            MessageList.ItemsSource = _rows;

            Wire(_twitch, s => TwitchStatus.Text = s);
            Wire(_ssn, s => SsnStatus.Text = s);
            Wire(_restream, s => RestreamStatus.Text = s);
            Wire(_youtube, s => YouTubeStatus.Text = s);
            Wire(_kick, s => KickStatus.Text = s);
            Wire(_tiktok, s => TikTokStatus.Text = s);
            Wire(_tikfinity, s => TikTokStatus.Text = s);

            // SSN sends recent chat again when it (re)connects: be wary of familiar lines for a bit.
            _ssn.StatusChanged += s =>
            {
                if (s.StartsWith("Connected", StringComparison.Ordinal))
                    Dispatcher.Invoke(() => _repeats.Settle(DateTime.UtcNow.AddSeconds(10)));
            };

            // Discover send targets from the platforms flowing through SSN.
            _ssn.MessageReceived += m => Dispatcher.Invoke(() => AddSendTarget(m.Platform));

            Current = this;

            // Restore saved connection details (the SSN session ID is persistent).
            var saved = SettingsService.LoadChat();
            TwitchBox.Text = saved.TwitchChannel;
            SsnBox.Text = saved.SsnSession;
            RestreamBox.Text = saved.RestreamToken;
            TikTokBox.Text = saved.TikTokUser;
            TikTokKeyBox.Password = saved.TikTokSignKey;
            TikFinityCheck.IsChecked = saved.TikTokUseFinity;
            ShowTikTokMode();
            ShowLogins();
            _twitchAs = TwitchAs();
            TwitchAuthService.Changed += OnTwitchLoginChanged;
            YouTubeAuthService.Changed += OnYouTubeLoginChanged;
            KickAuthService.Changed += OnKickLoginChanged;

            // The connect bar scrolls rather than push the chat and the send bar off a short window.
            SizeChanged += (_, _) => ConnectScroll.MaxHeight = Math.Max(120, ActualHeight - 260);

            // Window transparency (set in Settings) applies to this window.
            Opacity = saved.Opacity is >= 0.25 and <= 1.0 ? saved.Opacity : 1.0;

            // Randomizer tracker dock: same height and open/closed state as last time.
            _trackerHeight = saved.TrackerDockHeight is >= 60 and <= 1200 ? saved.TrackerDockHeight : 240;
            TrackerDock.PopOutRequested += PopOutTracker;
            // save: false — restoring the saved state must not write settings back out
            // (docs capture builds this window with placeholder values in the boxes).
            ShowTrackerDock(saved.TrackerDock && TrackerWindow.Current == null, save: false);

            // Send-target picker: "All chats" + platforms seen via SSN. Always starts on
            // All chats so a leftover platform pick can't surprise the streamer later.
            SendTargetCombo.ItemsSource = _sendTargets;
            SendTargetCombo.SelectedItem = AllChats;

            _sound.MatchAnywhereGlobally = SettingsService.LoadSoundAlertsMatchAnywhere();
            _sound.OutputDevice = SettingsService.LoadSoundAlertsOutputDevice();
            _sound.SetAlerts(SettingsService.LoadSoundAlerts());
            UpdateMuteButton();

            _ttsSettings = SettingsService.LoadTts();
            _voices.SetProfiles(TtsService.AllProfiles(_ttsSettings.Custom));
            ApplyBadWordFilter();

            // The alert queue and the chat voice share one stage: no redeem starts while a line
            // is being read, and no line is read while a redeem is playing.
            AlertQueue.SpeechBusy = () => _tts.IsBusy;
            AlertQueue.HoldSpeech = _tts.HoldFor;

            // The chaos timer has no chat of its own: it hands its lines to whichever chat
            // window is open.
            GameChaosService.Say += OnChaosSaid;

            // A finished clip, by voice or by chat command, is posted to chat with its link.
            VoiceClipService.ClipMade += OnClipMade;

            // Chat features: counts, chatters list, points, style, redeems.
            _features = SettingsService.LoadChatFeatures();
            AlertQueue.GapSeconds = _features.AlertGapSeconds;
            RedeemCooldown.Seconds = _features.RedeemCooldownSeconds;
            RebuildRedeemMatchers();
            ApplyChatTemplate();
            UpdateChattersUi();
            _chattersTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(3) };
            _chattersTimer.Tick += (_, _) =>
            {
                var (changed, awards) = _chattersSvc.Tick(3, _features);
                if (awards > 0) StreamStatsService.CountPoints(awards * _features.PointsPerInterval);
                if (_features.LevelsEnabled)
                {
                    // Only while they're active: someone who went quiet stops earning time.
                    foreach (var c in _chattersSvc.Snapshot())
                        if (c.State == ChatterState.Active && !KnownBots.Contains(c.User))
                            LevelUp(c.Platform, c.User, LevelService.CountTime(c.Platform, c.User, 3, _features));
                    LevelService.Save();
                }
                var key = BalanceKey();
                if (changed || awards > 0 || _chattersDirty || key != _balanceKey)
                {
                    _chattersDirty = false;
                    _balanceKey = key;
                    UpdateChattersUi();
                }
            };
            _chattersTimer.Start();

            _overlayLines = SettingsService.LoadOverlayChatLines();

            // Refresh the OBS chat.html a few times a second when there's new chat.
            _overlayTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(700) };
            _overlayTimer.Tick += (_, _) =>
            {
                if (!_chatDirty) return;
                _chatDirty = false;
                OverlayService.WriteChatHtml(_recent.TakeLast(_overlayLines).ToList());
            };
            _overlayTimer.Start();
        }

        private void Wire(IChatConnector c, Action<string> status)
        {
            c.MessageReceived += OnMessage;
            c.StatusChanged += s => Dispatcher.Invoke(() => status(s));
        }

        private static SolidColorBrush Frozen(string hex)
        {
            var b = new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex));
            b.Freeze();
            return b;
        }

        // ── Duplicate suppression ──────────────────────────────────────────────
        // One chat line can reach us twice: through Twitch direct and Social Stream Ninja, or
        // again when SSN replays its recent messages after reconnecting (an SSN "refresh").
        // RepeatFilter tells those from a chatter really saying the same thing again, which has
        // to count: a Tavern Control command bought twice in a few minutes runs twice.
        // Only ordinary chat is checked; stream events pass through untouched.
        private readonly RepeatFilter _repeats = new();

        // Zero-width characters and Unicode "tag" characters (U+E0000–E007F). Chat clients
        // like 7TV/Chatterino append U+E0000 to bypass Twitch's repeat filter, and one
        // connector may keep it while another strips it — ignore them when comparing.
        private static readonly System.Text.RegularExpressions.Regex InvisibleChars = new(
            @"[\u200B-\u200D\u2060\uFEFF\u034F\u180E]|\uDB40[\uDC00-\uDC7F]",
            System.Text.RegularExpressions.RegexOptions.Compiled);

        private RepeatFilter.Result CheckRepeat(ChatMessage m)
        {
            // Direct Twitch is the only connection with no name of its own that gives message ids.
            bool twitch = string.Equals(m.Platform, "twitch", StringComparison.OrdinalIgnoreCase);
            bool kick = m.Via == "kick";       // straight from Kick, with its own ids too
            bool direct = kick || (twitch && m.Via.Length == 0 && m.PlatformId.Length > 0);
            return _repeats.Check(ChatKey(m), ViaOf(m, direct), m.PlatformId, m.SourceId,
                                  direct, (twitch && _twitch.IsConnected) || (m.Platform == "kick" && _kick.IsLive), DateTime.UtcNow,
                                  spammable: ChatWordMatch.Typed(InvisibleChars.Replace(m.Text ?? string.Empty, ""), SpiderSecret.Command) > 0);
        }

        private static string ViaOf(ChatMessage m, bool direct) =>
            m.Via.Length > 0 ? m.Via : direct ? "twitch" : "restream";

        /// <summary>
        /// Identity of a chat line for duplicate checks: platform + user + the message's
        /// normalized PLAIN TEXT (not its segment structure). The same Twitch line arrives from
        /// Twitch direct (emotes split into their own segments) and from Social Stream Ninja /
        /// Restream (parsed from HTML/plain text) — different segments, same words; YouTube's and
        /// TikTok's do the same, and one may write "@name" where the other has "name". Invisible
        /// characters are stripped, whitespace collapsed, everything case-folded. Image-only
        /// messages (no text) fall back to their URLs so two different GIFs aren't merged.
        /// </summary>
        private static string ChatKey(ChatMessage m)
        {
            var text = InvisibleChars.Replace(m.Text ?? string.Empty, "");
            text = System.Text.RegularExpressions.Regex.Replace(text, @"\s+", " ").Trim().ToLowerInvariant();
            var content = text.Length > 0
                ? text
                : string.Concat(m.Segments.Select(s => ChatText.ImageKey(s.Url) + "⁤"));
            return PointsService.Plain((m.Platform ?? string.Empty).Trim().ToLowerInvariant() + "␟" +
                   (m.User ?? string.Empty).Trim().TrimStart('@').ToLowerInvariant() + "␟" + content);
        }

        // ---- TTS replay guard ----
        // When Social Stream Ninja refreshes it re-sends the chat still on its page. On a slow
        // chat those lines are older than the 3-minute duplicate window above, so they'd be read
        // aloud a second time. TTS keeps its own, longer memory of what it has already read: the
        // same person's same line isn't spoken again within SpokenWindow. Only TTS uses this —
        // chat display and commands use RepeatFilter, so a deliberate repeat still works.
        private readonly Dictionary<string, DateTime> _spoken = new();
        private DateTime _spokenPruned = DateTime.MinValue;
        private static readonly TimeSpan SpokenWindow = TimeSpan.FromMinutes(30);

        /// <summary>True if this line was already read aloud recently; otherwise records it as read.</summary>
        private bool AlreadySpoken(ChatMessage m)
        {
            var now = DateTime.UtcNow;
            if (now - _spokenPruned > TimeSpan.FromMinutes(1))
            {
                _spokenPruned = now;
                foreach (var k in _spoken.Where(kv => now - kv.Value > SpokenWindow).Select(kv => kv.Key).ToList())
                    _spoken.Remove(k);
            }
            var key = ChatKey(m);
            if (_spoken.TryGetValue(key, out var t) && now - t <= SpokenWindow) return true;
            _spoken[key] = now;
            return false;
        }

        private void OnMessage(ChatMessage m)
        {
            Dispatcher.Invoke(() =>
            {
                // Stream events (gifts, follows, subs…) are handled separately — no chat row,
                // TTS, points or command parsing; they drive alerts, the feed and the recap.
                if (m.IsEvent) { HandleEvent(m); return; }

                // Skip SSN reconnect replays / cross-connector echoes of the same line.
                var repeat = CheckRepeat(m);
                if (repeat == RepeatFilter.Result.Duplicate) return;

                bool atBottom = MsgScroll.VerticalOffset >= MsgScroll.ScrollableHeight - 4;

                // SSN relays every Twitch chat open in the browser. A line from someone else's
                // channel shows here, dimmed and marked with its channel, but it isn't this
                // stream's: no overlay, read-aloud, points, chatters, stats or commands.
                if (IsElsewhere(m))
                {
                    _rows.Add(ToRow(m));
                    while (_rows.Count > MaxMessages) _rows.RemoveAt(0);
                    if (atBottom) MsgScroll.ScrollToEnd();
                    return;
                }

                _rows.Add(ToRow(m));
                while (_rows.Count > MaxMessages) _rows.RemoveAt(0);

                _recent.Add(m);
                while (_recent.Count > _overlayLines) _recent.RemoveAt(0);
                _chatDirty = true;

                _chattersSvc.OnMessage(m);
                _chattersDirty = true;

                StreamStatsService.CountMessage(m.Platform, m.User);
                AwardPerks(m);
                // Saying the same thing over and over doesn't earn levels (levels can pay premium coins).
                if (repeat == RepeatFilter.Result.New &&
                    _features.LevelsEnabled && !string.IsNullOrWhiteSpace(m.User) && !KnownBots.Contains(m.User) && !IsOwnEcho(m.Text))
                    LevelUp(m.Platform, m.User, LevelService.CountMessage(m.Platform, m.User, _features));
                SpeakMessage(m);
                HandleCommands(m);

                if (atBottom) MsgScroll.ScrollToEnd();
            });
        }

        // ---- carry the chat across an update restart ----

        /// <summary>The chat as it stands (every shown message, oldest first) plus whether any
        /// source was connected — saved just before the app restarts to apply an update.</summary>
        public ChatSnapshot Snapshot() => Dispatcher.Invoke(() => new ChatSnapshot
        {
            WasConnected = _twitch.IsConnected || _ssn.IsConnected || _restream.IsConnected
                        || _youtube.IsConnected || _kick.IsConnected || _tiktok.IsConnected || _tikfinity.IsConnected,
            Messages = _rows.Select(r => r.Source).Where(s => s != null).Select(s => s!).ToList(),
        });

        /// <summary>
        /// Put the pre-update chat back: rows in the window and the overlay's recent lines.
        /// Display only — no TTS, points, commands or stats fire again. Each line is also
        /// registered with the duplicate filter, so when SSN replays its recent history on
        /// reconnect those lines don't appear twice. Reconnects if chat was live before.
        /// </summary>
        public void RestoreHistory(ChatSnapshot? snapshot)
        {
            if (snapshot == null) return;
            _repeats.Settle(DateTime.UtcNow.AddSeconds(30));
            foreach (var m in snapshot.Messages)
            {
                if (m == null || m.IsEvent) continue;
                _repeats.Note(ChatKey(m), ViaOf(m, m.Via.Length == 0 && m.PlatformId.Length > 0), m.PlatformId, m.SourceId, DateTime.UtcNow);
                _rows.Add(ToRow(m));
                if (IsElsewhere(m)) continue;   // another channel's line: shown here, never on the overlay
                _recent.Add(m);
                _spoken[ChatKey(m)] = DateTime.UtcNow;   // was read before the update — don't re-read it on an SSN replay
            }
            while (_rows.Count > MaxMessages) _rows.RemoveAt(0);
            while (_recent.Count > _overlayLines) _recent.RemoveAt(0);
            _chatDirty = true;   // the overlay timer pushes the restored lines to OBS
            MsgScroll.ScrollToEnd();

            if (snapshot.WasConnected) ConnectSaved();
        }

        // Whole-word matchers for the redeems allowed to fire mid-sentence, built when the
        // features load rather than rebuilt on every message. Same rule as sound alerts.
        private List<(int Index, Regex Word)> _redeemAnywhere = new();

        private void RebuildRedeemMatchers()
        {
            var list = new List<(int, Regex)>();
            for (var i = 0; i < _features.Redeems.Count; i++)
            {
                if (!_features.Redeems[i].MatchAnywhere) continue;
                foreach (var phrase in _features.Redeems[i].Phrases)
                    if (ChatWordMatch.For(phrase) is { } word) list.Add((i, word));
            }
            _redeemAnywhere = list;
        }

        private void HandleCommands(ChatMessage m)
        {
            var text = m.Text ?? string.Empty;

            // Our own replies come back from SSN as ordinary chat lines. Acting on one is
            // what turned a mid-sentence redeem into a loop: the reply "@viewer redeemed
            // chaos!" contains "chaos", so it fired the redeem again, and the reply to that
            // fired it once more until the dedupe window finally caught the repeat. Nothing
            // we said ourselves is ever a chatter's command.
            if (IsOwnEcho(text) || CommandList.IsPage(text)) return;

            // Sound alerts: if the first word matches a configured command, it takes its turn in
            // the alert line, so it never plays over a redeem or a gift alert.
            // (Not for "!chaos": that's built in, so a sound on the same word doesn't answer it too.)
            bool chaos = GameEffectService.Settings.Enabled && ChaosRedeem.Typed(InvisibleChars.Replace(text, string.Empty));
            var soundHit = chaos ? null : _sound.Match(text);
            // The global redeem cooldown covers sound alerts too; a sound that's cooling down just
            // doesn't play (they're free, so there's nothing to tell anyone).
            if (soundHit != null && !_features.IsFreeUser(m.User) && !RedeemCooldown.TryTake(out _, out _))
                soundHit = null;
            if (soundHit != null)
            {
                var path = SoundService.NextFile(soundHit);
                var vol = soundHit.Volume;
                AlertQueue.Enqueue(AlertQueue.LengthOf(path, null), () =>
                {
                    if (!_sound.Muted) _sound.Play(path, vol);
                });
            }

            // Auto-repost any Twitch clip link dropped in chat to the Discord channel.
            if (_features.PostClips)
            {
                var link = ClipLinkRx.Match(text);
                if (link.Success && !_ownClips.Any(own => link.Value.EndsWith(own, StringComparison.OrdinalIgnoreCase)))
                {
                    var url = link.Value.StartsWith("http", StringComparison.OrdinalIgnoreCase)
                        ? link.Value : "https://" + link.Value;
                    PostClip(m.User ?? string.Empty, url, null, "clip");
                }
            }

            // Commands are matched without regard to case ("!SheepPlague" = "!sheepplague"), and
            // without the invisible characters some chat relays tuck into a line, which would
            // otherwise make a command that looks right never match. Any whitespace splits it.
            var parts = InvisibleChars.Replace(text, string.Empty).TrimStart()
                                      .Split(new[] { ' ', '\t', '\u00A0' }, 2);
            var cmd = parts.Length > 0 ? parts[0].Trim() : string.Empty;
            if (cmd.Length == 0) return;

            // Tavern Tales: forward RPG commands to the Discord bot and relay its reply.
            // Everything is "tt <command>"; legacy "!command" still forwards too.
            if (_features.RpgEnabled && (IsTavernCommand(cmd) || IsGameCommand(cmd)) &&
                !string.IsNullOrWhiteSpace(_features.BotIngestUrl) &&
                !string.IsNullOrWhiteSpace(_features.BotIngestToken))
            {
                _ = ForwardGameCommand(m, text.TrimStart());
                return;
            }

            // "!chaos" -> 100 gems for something at random in the open game. Built in, so it comes
            // before any redeem or effect set up on the same word.
            if (chaos)
            {
                BuyChaos(m);
                return;
            }

            // "!clip [note]" -> mark a highlight and post it to Discord.
            if (string.Equals(cmd, "!clip", StringComparison.OrdinalIgnoreCase))
            {
                var note = parts.Length == 2 ? parts[1].Trim() : string.Empty;
                OnClip?.Invoke(m.User ?? string.Empty, note);   // adds a session marker for the recap
                if (_features.PostClips)
                    PostClip(m.User ?? string.Empty, null, string.IsNullOrEmpty(note) ? null : note, "highlight");
                StreamStatsService.CountClip();
                OverlayServer.Toast($"🎬 {m.User} clipped it!", confetti: false);
                OverlayServer.PushActivity("clip", m.User, $"{m.User} clipped it 🎬", m.Platform);
                return;
            }

            // "!clipit" / "!clipthat" -> a real Twitch clip, the same as saying the phrase out loud.
            // The link is posted to chat once Twitch has made it.
            if (string.Equals(cmd, "!clipit", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(cmd, "!clipthat", StringComparison.OrdinalIgnoreCase))
            {
                _ = ClipFromChat(m);
                return;
            }

            // "!request <game>" -> hand off to the board (deduped there).
            if (parts.Length == 2 && string.Equals(cmd, "!request", StringComparison.OrdinalIgnoreCase))
            {
                var game = parts[1].Trim();
                if (game.Length > 0) OnGameRequested?.Invoke(game, m.User, m.Platform ?? string.Empty);
                return;
            }

            // "!ghhelp [topic]" -> command/redeem/points help, replied to the asker's chat.
            if (string.Equals(cmd, "!ghhelp", StringComparison.OrdinalIgnoreCase))
            {
                HandleHelp(m, parts.Length == 2 ? parts[1].Trim() : string.Empty);
                return;
            }

            // A bare number ("2", "#2") while a poll is open is a vote too, same as "!vote 2".
            // Only the whole message counts, so "2 more minutes" is still just chat.
            if (PollService.IsOpen && (parts.Length == 1 || parts[1].Trim().Length == 0) &&
                int.TryParse(cmd.TrimStart('#'), out int bare))
            {
                PollService.Vote(m.Platform, m.User, bare);
                return;
            }

            // "!vote N" -> poll vote (one per person; revoting switches).
            if (string.Equals(cmd, "!vote", StringComparison.OrdinalIgnoreCase))
            {
                if (parts.Length == 2 && int.TryParse(parts[1].Trim(), out int opt))
                    PollService.Vote(m.Platform, m.User, opt);
                return;
            }

            // "!roll [NdM[+K]]" -> roll dice: "1d10" -> 7; "3d6" -> 4, 2, 6 = 12. Bare "!roll" = 1d20.
            if (string.Equals(cmd, "!roll", StringComparison.OrdinalIgnoreCase))
            {
                var spec = parts.Length == 2 ? parts[1].Trim() : string.Empty;
                if (DiceService.TryRoll(spec, out var roll, out var error))
                {
                    var result = $"rolled {roll!.Spec}: {roll.Describe()}";
                    OverlayServer.Toast($"🎲 {m.User} {result}", confetti: false);
                    SendChatReply($"@{m.User} 🎲 {result}", m.Platform);
                }
                else
                {
                    SendChatReply($"@{m.User} 🎲 {error} — try !roll 1d20 or !roll 3d6", m.Platform);
                }
                return;
            }

            // "!gems" (or "!<premium name>") -> premium balance. Checked before points so a
            // premium name that happens to match the points command still answers for gems.
            if (_features.PremiumEnabled && IsPremiumBalanceCommand(cmd))
            {
                var gems = PremiumService.Get(m.Platform, m.User ?? string.Empty);
                OverlayServer.Toast($"{m.User} has {gems} {_features.PremiumName} 💎");
                SendChatReply($"@{m.User} you have {gems} {_features.PremiumName} 💎", m.Platform);
                return;
            }

            // "!givegems <user> <amount>" -> broadcaster/mods put right a missed sub or gift
            // (a negative amount takes coins away). Same platform as the person giving.
            if (_features.PremiumEnabled && IsPremiumGiveCommand(cmd))
            {
                HandlePremiumGive(m, parts.Length == 2 ? parts[1] : string.Empty);
                return;
            }

            // "!level" -> the viewer's level and what the next one takes.
            if (_features.LevelsEnabled && string.Equals(cmd, LevelCommand(), StringComparison.OrdinalIgnoreCase))
            {
                int level = LevelService.Get(m.Platform, m.User ?? string.Empty, _features);
                var next = LevelService.ToNext(m.Platform, m.User ?? string.Empty, _features);
                OverlayServer.Toast($"⭐ {m.User} is level {level}");
                SendChatReply($"@{m.User} you're level {level} ⭐" + (next.Length > 0 ? $" Next level: {next}." : ""), m.Platform);
                return;
            }

            // "!effects" -> what chat can do to the game that's loaded, and what each costs.
            if (string.Equals(cmd, "!effects", StringComparison.OrdinalIgnoreCase) && LivePackEffects() is { } menu)
            {
                SendChatReplyOrToast(m, menu);
                return;
            }

            // "!listcommands [page or word]" -> all of that and the redeems, a page at a time.
            if (CommandList.Typed(cmd))
            {
                bool inChat = CanReply(m.Platform);
                // Leaves the same room for nearly every name, so page 3 is the same page whoever asks.
                int name = Math.Max(20, (m.User ?? string.Empty).Length) + 2;
                SendChatReplyOrToast(m, CommandList.Reply(CommandList.Build(_features, TavernMenuService.Build(_features)),
                    parts.Length == 2 ? parts[1] : string.Empty,
                    inChat ? CommandList.Room(m.Platform) - name : 195));
                return;
            }

            // "!points" (or "!<points name>") -> balance toast + optional chat reply.
            if (_features.PointsEnabled && IsBalanceCommand(cmd))
            {
                var bal = PointsService.Get(m.Platform, m.User);
                var gems = _features.PremiumEnabled ? PremiumService.Get(m.Platform, m.User) : 0;
                var extra = gems > 0 ? $" and {gems} {_features.PremiumName} 💎" : "";
                OverlayServer.Toast($"{m.User} has {bal} {_features.PointsName}{extra}");
                SendChatReply($"@{m.User} you have {bal} {_features.PointsName}{extra}", m.Platform);
                return;
            }

            // Point redeems. The command typed as the first word always fires; on top of that,
            // every redeem set to fire mid-sentence whose word turns up in the message fires
            // too, in the order the words appear. Three redeem words in one line now play all
            // three — one after another on the alert queue, not three videos at once.
            var hits = new List<(int Index, int At, bool MidSentence)>();
            // Any of a redeem's phrases counts; the longest one typed wins, so "!boom loud" isn't "!boom".
            var line = InvisibleChars.Replace(text, string.Empty);
            int typed = -1, typedLength = 0;
            for (int i = 0; i < _features.Redeems.Count; i++)
                foreach (var phrase in _features.Redeems[i].Phrases)
                    if (ChatWordMatch.Typed(line, phrase) is var length && length > typedLength)
                        (typed, typedLength) = (i, length);
            if (typed >= 0) hits.Add((typed, -1, false));   // -1: the command goes first

            // Tavern Control: a ready-made effect for the game that's loaded, bought with its
            // own command. A redeem on the same command wins, so nothing set up before changes.
            if (typed < 0 && TryPackCommand(m, line)) return;

            // The secret one. Only its picture gives it away: no reply, no message, no feed line.
            // Anything the streamer set up on the same command came first.
            if (typed < 0 && string.Equals(cmd, SpiderSecret.Command, StringComparison.OrdinalIgnoreCase))
            {
                // No cooldown stops it and it starts none. It's next in line, straight after what's playing.
                AlertQueue.EnqueueNext(TimeSpan.FromMilliseconds(SpiderSecret.ShowMs), () =>
                    OverlayServer.TriggerEffect("custom", SpiderSecret.Next(), SpiderSecret.ShowMs, fill: true));
                return;
            }

            // A line of the shape "<user> redeemed <reward>" is an announcement, not someone
            // saying the word — ours, another bot's, or Twitch's own relay. It never counts
            // as a mid-sentence trigger, so no echo of a redeem can set it off again.
            if (!IsRedeemAnnouncement(text, m.User))
            {
                foreach (var (i, word) in _redeemAnywhere)
                {
                    if (i == typed) continue;               // already firing as the command
                    var hit = word.Match(text);
                    if (!hit.Success) continue;
                    // Several of its phrases in one message still set it off once, where the first one is.
                    var had = hits.FindIndex(h => h.Index == i);
                    if (had < 0) hits.Add((i, hit.Index, true));
                    else if (hit.Index < hits[had].At) hits[had] = (i, hit.Index, true);
                }
            }

            foreach (var h in hits.OrderBy(h => h.At))
                QueueRedeem(h.Index, h.MidSentence, m);
        }

        /// <summary>
        /// Charge for one redeem and put it on the alert queue. It isn't played here: the queue
        /// gives each alert the stage on its own, once the one before it has finished and the
        /// chat voice has stopped talking, so nothing lands on top of anything else.
        /// </summary>
        private void QueueRedeem(int idx, bool midSentence, ChatMessage m)
        {
            if (idx < 0 || idx >= _features.Redeems.Count) return;
            var r = _features.Redeems[idx];
            // Backed up: don't charge for an alert that won't play. What a redeem does to the game
            // doesn't wait for the alert line, so that part still goes ahead without its alert.
            bool room = AlertQueue.HasRoom;
            if (!room && string.IsNullOrWhiteSpace(r.GameEffect))
            {
                if (!midSentence) Refuse($"@{m.User} too many redeems are waiting to play, try {r.Command.Trim()} again in a bit", m.Platform);
                return;
            }
            // On the never-charge list (Chat Features): the redeem goes ahead as normal, nothing is taken.
            bool free = _features.IsFreeUser(m.User);

            // Global redeem cooldown (Chat Features): checked before anything is charged. Someone who
            // only said the word mid-sentence didn't ask for anything, so they get no reply.
            var cdTicket = DateTime.MaxValue;   // MaxValue: nothing taken, so nothing to give back
            if (!free && !RedeemCooldown.TryTake(out var cdLeft, out cdTicket))
            {
                if (!midSentence) Refuse($"@{m.User} redeems are cooling down — try again in {cdLeft}s", m.Platform);
                return;
            }
            void GiveCooldownBack() { if (cdTicket != DateTime.MaxValue) RedeemCooldown.GiveBack(cdTicket); }

            // A premium price replaces the points price. Premium redeems only fire when the
            // command is typed: saying the word mid-sentence never spends real-money coins.
            bool premium = _features.PremiumEnabled && r.PremiumCost > 0;
            if (premium)
            {
                if (midSentence) { GiveCooldownBack(); return; }
                if (!free && !PremiumService.TrySpend(m.Platform, m.User, r.PremiumCost, $"redeemed {r.Command.Trim()}"))
                {
                    var short_ = r.PremiumCost - PremiumService.Get(m.Platform, m.User);
                    OverlayServer.Toast($"{m.User} needs {short_} more {_features.PremiumName} for {r.Command}");
                    SendChatReply($"@{m.User} you need {short_} more {_features.PremiumName} 💎 for {r.Command}", m.Platform);
                    GiveCooldownBack();
                    return;
                }
                PremiumService.Save();
            }
            else if (!free && _features.PointsEnabled && r.Cost > 0 &&
                !PointsService.TrySpend(m.Platform, m.User, r.Cost))
            {
                // Only nag when they actually typed the command. Someone who merely used the
                // word in a sentence didn't ask to buy anything.
                GiveCooldownBack();
                if (midSentence) return;
                var missing = r.Cost - PointsService.Get(m.Platform, m.User);
                OverlayServer.Toast($"{m.User} needs {missing} more {_features.PointsName} for {r.Command}");
                SendChatReply($"@{m.User} you need {missing} more {_features.PointsName} for {r.Command}", m.Platform);
                return;
            }
            if (!premium) PointsService.Save();

            var user = m.User;
            var platform = m.Platform;
            var name = r.Command.TrimStart('!');

            // Reaching into the game happens now, not when the alert queue gets round to it:
            // chat should see the controls go haywire while they can still remember typing
            // the command, even if a video is queued ahead of it.
            if (!string.IsNullOrWhiteSpace(r.GameEffect))
            {
                var def = GameEffectCatalog.Find(r.GameEffect);
                var poke = def == null ? GameEffectService.FindPoke(r.GameEffect) : null;
                var what = def?.Label ?? poke?.Label ?? name;
                var secs = r.GameEffectSeconds > 0 ? r.GameEffectSeconds : poke?.DurationSeconds ?? def?.Seconds ?? 0;
                var cost = premium ? r.PremiumCost : r.Cost;
                var platformNow = m.Platform;
                var cmdText = r.Command.Trim();

                // A redeem that was only ever about the game has nothing left to give, so the
                // points go back. One that also has a video or a sound still has something to
                // show for itself and keeps the cost.
                var gameOnly = !room ||
                               (string.IsNullOrWhiteSpace(r.SoundPath) &&
                                string.IsNullOrWhiteSpace(r.VideoPath) &&
                                string.IsNullOrWhiteSpace(r.MorphPreset));

                void Announce()
                {
                    // "Say in chat what fired and who paid for it" (Game Effects editor).
                    if (GameEffectService.Settings.AnnounceInChat)
                        SendChatReply(secs > 0 ? $"🎮 @{user} set off {what} for {secs:0}s" : $"🎮 @{user} set off {what}", platform);
                }

                // Returns true when the points went back (a game-only redeem).
                bool Missed(GameEffectService.FireResult outcome, bool quiet) =>
                    GiveBack(GameEffectService.Explain(outcome, what, GameEffectService.CooldownLeft(r.GameEffect)), quiet);

                bool GiveBack(string why, bool quiet)
                {
                    if (gameOnly && !free)   // nothing was taken from a free user, so nothing goes back
                    {
                        if (premium)
                        {
                            PremiumService.Add(platformNow, user, cost, $"refund {cmdText}: game effect didn't fire");
                            PremiumService.Save();
                            why += $" — {_features.PremiumName} refunded";
                        }
                        else if (_features.PointsEnabled && cost > 0)
                        {
                            PointsService.Add(platformNow, user, cost);
                            PointsService.Save();
                            why += " — points refunded";
                        }
                    }
                    if (!quiet) Refuse($"@{user} {why}", platform);
                    return gameOnly;
                }

                // Too much running: it waits in line and starts by itself; dropped from the line,
                // it's refunded as above. Anything to watch or hear plays now either way.
                var outcome = GameEffectService.FireOrQueue(r.GameEffect, user,
                    r.GameEffectSeconds > 0 ? r.GameEffectSeconds : null,
                    string.IsNullOrWhiteSpace(r.GameEffectArgs) ? null : r.GameEffectArgs, what,
                    later => Dispatcher.BeginInvoke(() =>
                    {
                        if (later == GameEffectService.FireResult.Fired) Announce(); else Missed(later, quiet: false);
                    }), out var place,
                    // Sent, but the game turned it down ("not during a battle").
                    failed: why => Dispatcher.BeginInvoke(() => GiveBack($"{what} didn't happen: {why}", quiet: false)));

                if (outcome == GameEffectService.FireResult.Fired) Announce();
                else if (outcome == GameEffectService.FireResult.Queued)
                {
                    if (!midSentence) Refuse($"@{user} ⏳ {what} is in line — #{place}, it starts when there's room", platform);
                }
                else if (Missed(outcome, quiet: midSentence)) { GiveCooldownBack(); return; }

                if (!room)
                {
                    StreamStatsService.CountRedeem();
                    OverlayServer.PushActivity("redeem", user, $"{user} redeemed {name}", platform);
                    return;
                }
            }

            var (snd, vid) = RedeemMedia.Next(r);   // one of its files: a random one, or the next in order
            AlertQueue.Enqueue(AlertQueue.LengthOf(snd, vid), () =>
            {
                if (!_sound.Muted && !string.IsNullOrWhiteSpace(snd))
                    _sound.Play(snd, r.Volume);
                OverlayServer.TriggerEffect(r.Effect,
                    r.Effect == "custom" && !string.IsNullOrWhiteSpace(r.ImagePath) ? "/fx/" + idx : null);
                if (!string.IsNullOrWhiteSpace(vid))
                    OverlayServer.PlayVideo(OverlayServer.PickedVideoUrl(vid), (int)(Math.Clamp(r.Volume, 0, 1) * 100));
                if (!string.IsNullOrWhiteSpace(r.MorphPreset))
                    VoiceMorphService.ActivateByName(r.MorphPreset);   // overlay shows the countdown
                StreamStatsService.CountRedeem();
                if (!string.IsNullOrWhiteSpace(vid)) StreamStatsService.CountVideo();
                if (!string.IsNullOrWhiteSpace(r.MorphPreset)) StreamStatsService.CountMorph();
                OverlayServer.Toast($"{user} redeemed {name}!", confetti: false);
                OverlayServer.PushActivity("redeem", user, $"{user} redeemed {name}", platform);
                // Said in passing: the streamer can have it play without a line in chat every time.
                if (!midSentence || _features.AnnounceSentenceRedeems)
                    SendChatReply($"@{user} redeemed {name}!", platform);
            }, audible: AlertQueue.IsAudible(snd, vid));
        }

        // ─── Stream events: gifts (tiered alerts), follows, subs → feed + toast + recap ───
        private void HandleEvent(ChatMessage m)
        {
            // Bits, raids, follows and subs in someone else's channel (SSN relays every Twitch
            // chat open in the browser) aren't this stream's: no alert, feed row, stats or gems.
            if (IsElsewhere(m)) return;
            // TikFinity brings TikTok's gifts, subs and follows itself: SSN's copy of the same one
            // would show, count and pay it twice.
            // The direct TikTok connection does too, and the YouTube one brings Super Chats and memberships.
            if (m.Via == "ssn" && m.Platform == "tiktok" && (_tikfinity.IsLive || _tiktok.IsLive)) return;
            if (m.Via == "ssn" && IsYouTube(m) && _youtube.IsLive &&
                (m.DonationUsd > 0 || m.EventKind == ChatEventKind.Subscribe)) return;
            // Logged in to Kick, its follows, subs and KICKs come from Kick itself.
            if (m.Via == "ssn" && m.Platform == "kick" && _kick.Hears(m.EventKind)) return;
            var user = string.IsNullOrWhiteSpace(m.User) ? "Someone" : m.User;
            switch (m.EventKind)
            {
                case ChatEventKind.Gift:
                    // Bits come straight from Twitch too: SSN's copy would count and pay them twice.
                    if (m.Bits > 0 && m.Via == "ssn" && _twitch.IsConnected) break;
                    StreamStatsService.CountGift(m.User, m.CoinValue);
                    HandleGiftAlert(m, user, CreditPremiumForGift(m));
                    break;
                case ChatEventKind.Follow:
                    // Straight from Twitch too, once the log in allows it. Each person counts once, whoever said it first.
                    if (m.Platform == "twitch" && ((m.Via == "ssn" && _twitch.ReadsFollows) ||
                        (m.User.Trim().Length > 0 && !_twitchFollowed.Add(m.User.Trim())))) break;
                    if (m.Platform == "kick" && m.User.Trim().Length > 0 && !_kickFollowed.Add(m.User.Trim())) break;
                    StreamStatsService.CountFollow();
                    AnnounceAlert(m, "follow", user, $"{user} followed 💚", toast: false);
                    break;
                case ChatEventKind.Subscribe:
                    // With the direct Twitch connection up, Twitch's own sub notices (tier,
                    // gift count) arrive there. SSN's relay of the same sub says less and
                    // would count and pay it twice, so it's dropped.
                    if (!m.HasSubDetails && m.Platform == "twitch" && _twitch.IsConnected) break;
                    StreamStatsService.CountSubscribe();
                    var subText = string.IsNullOrWhiteSpace(m.EventText) ? "subscribed" : m.EventText;
                    AnnounceAlert(m, "sub", user, $"{user} {subText} ⭐" + PremiumSuffix(CreditPremiumForSub(m)));
                    break;
                case ChatEventKind.Share:
                    AnnounceAlert(m, "share", user, $"{user} shared the stream 🔗");
                    break;
                case ChatEventKind.Raid:
                    // Straight from Twitch as well, with how many came along.
                    if (m.Platform == "twitch" && m.Via == "ssn" && _twitch.IsConnected) break;
                    AnnounceAlert(m, "raid", user, $"{user} {(string.IsNullOrWhiteSpace(m.EventText) ? "raided" : m.EventText)} ⚔️");
                    break;
                // Likes and unclassified events are too frequent/ambiguous to surface.
            }
        }

        private readonly HashSet<string> _twitchFollowed = new(StringComparer.OrdinalIgnoreCase);
        private readonly HashSet<string> _kickFollowed = new(StringComparer.OrdinalIgnoreCase);

        // With the Twitch box empty (SSN-only streamers), the first Twitch channel SSN names this
        // session is taken as the streamer's. After a raid SSN's tab moves to the raided channel,
        // and without this every line from there counted as this stream and fired effects.
        private string _learnedTwitch = string.Empty;
        // SSN has named the channel of a Twitch line this session, so a line it sends without
        // one is the odd one out.
        private bool _ssnNamesTwitch;

        private static string NormChannel(string? v)
        {
            v = (v ?? string.Empty).Trim().TrimEnd('/');
            int slash = v.LastIndexOf('/');
            if (slash >= 0) v = v[(slash + 1)..];
            return v.TrimStart('#', '@').ToLowerInvariant();
        }

        /// <summary>The streamer's Twitch channel: the Twitch box, else the one learned from SSN.</summary>
        private string OwnTwitchChannel()
        {
            var typed = NormChannel(TwitchBox.Text);
            return typed.Length > 0 ? typed : _learnedTwitch;
        }

        /// <summary>
        /// A Twitch line or event from a channel other than the streamer's. The streamer's is the
        /// one in the Twitch box, or with that empty, the first channel SSN names this session.
        /// A line with no channel counts as this stream (direct Twitch and Restream only carry
        /// the streamer's own chat), except an SSN chat line once SSN has been naming channels:
        /// that's the kind of line that slipped through from a raided channel.
        /// </summary>
        private bool IsElsewhere(ChatMessage m)
        {
            if (!string.Equals(m.Platform, "twitch", StringComparison.OrdinalIgnoreCase)) return false;
            bool viaSsn = string.Equals(m.Via, "ssn", StringComparison.OrdinalIgnoreCase);
            var where = NormChannel(m.Channel);
            if (where.Length > 0)
            {
                if (viaSsn) _ssnNamesTwitch = true;
                var own = OwnTwitchChannel();
                if (own.Length == 0)
                {
                    LearnTwitchChannel(where);
                    return false;
                }
                return where != own;
            }
            return viaSsn && !m.IsEvent && _ssnNamesTwitch && OwnTwitchChannel().Length > 0;
        }

        private void LearnTwitchChannel(string channel)
        {
            _learnedTwitch = channel;
            // Say so where the streamer would look, so a wrong guess (another Twitch tab open in
            // the browser) is easy to spot and fix.
            TwitchStatus.Text = $"Treating #{channel} as your Twitch channel (heard through SSN). " +
                                "Type your channel here if that's wrong; other channels' chat can't set off effects.";
        }

        private static bool IsYouTube(ChatMessage m) => m.Platform.StartsWith("youtube", StringComparison.OrdinalIgnoreCase);

        // A wave of follows or shares only gets this many alerts in line, so it can't hold up redeems
        // for minutes. The rest still show in the feed. What people pay for is never skipped.
        private const int MostWaiting = 3;

        /// <summary>
        /// Plays an event's sound, video and effect, in line with redeems and sound alerts so it never
        /// lands on top of one. The words come up with it. False when there's nothing to play.
        /// </summary>
        private bool PlayAlert(ChatMessage m, string words, bool confetti = false)
        {
            var a = EventAlerts.For(_features, m, m.EventKind == ChatEventKind.Gift ? PickCoinTier(m.CoinValue) : null);
            if (a == null || !AlertQueue.HasRoom) return false;
            bool free = m.EventKind is ChatEventKind.Follow or ChatEventKind.Share;
            var kind = m.EventKind.ToString();
            if (free && AlertQueue.QueuedOf(kind) >= MostWaiting) return false;
            bool toast = _features.EventFeedEnabled;
            AlertQueue.Enqueue(AlertQueue.LengthOf(a.Sound, a.Video), () =>
            {
                if (!_sound.Muted && a.Sound.Length > 0) _sound.Play(a.Sound, a.Volume);
                if (a.Effect.Length > 0) OverlayServer.TriggerEffect(a.Effect);
                if (a.Video.Length > 0)
                {
                    OverlayServer.PlayVideo(OverlayServer.PickedVideoUrl(a.Video), (int)(a.Volume * 100));
                    StreamStatsService.CountVideo();
                }
                if (toast) OverlayServer.Toast(words, confetti);
            }, audible: AlertQueue.IsAudible(a.Sound, a.Video), kind: kind);
            return true;
        }

        private void HandleGiftAlert(ChatMessage m, string user, long premium = 0)
        {
            var label = string.IsNullOrWhiteSpace(m.GiftName) ? "a gift" : m.GiftName;
            var combo = m.Repeat > 1 ? $"{m.Repeat}× " : "";
            var coins = m.CoinValue > 0 && m.DonationUsd <= 0 ? $" ({m.CoinValue} 🪙)" : "";
            if (m.DonationUsd > 0 && m.Text.Trim() is { Length: > 0 } said)
                coins = $": {(said.Length > 60 ? said[..60] + "…" : said)}";
            var did = m.Bits > 0 ? $"cheered {m.Bits} {(m.Bits == 1 ? "bit" : "bits")}" : $"sent {combo}{label}{coins}";
            AnnounceAlert(m, "gift", user, $"{user} {did}" + PremiumSuffix(premium), m.CoinValue, confetti: m.CoinValue >= 100);
        }

        // ─── Tavern Control: ready-made game effects bought with their own commands ───

        // The pack for the loaded game, if chat may buy from it right now.
        // Replies in the asker's chat when we can send there; otherwise an overlay toast, so the
        // answer still shows somewhere (same as !ghhelp).
        private void SendChatReplyOrToast(ChatMessage m, string text)
        {
            if (CanReply(m.Platform)) SendChatReply($"@{m.User} {text}", m.Platform);
            else OverlayServer.Toast(text);
        }

        private static string ChatLabel(string label) => TavernMenuService.ChatLabel(label);

        /// <summary>Tavern Control sells something right now: this game's own effects, or the any-game ones.</summary>
        private static bool TavernLive()
        {
            var set = GameEffectService.Settings;
            return TavernMenuService.GameSellables(set).Count > 0 || TavernMenuService.AnySellables(set).Count > 0;
        }

        /// <summary>
        /// "King's Field: !fullheal (100) · !hurtthem (💎50) | Any game: !drunkmode (100) …", or null
        /// when Tavern Control sells nothing. Read from the same list as the /menu overlay.
        /// </summary>
        private string? LivePackEffects()
        {
            if (!TavernLive() && !ChaosRedeem.ForSale(_features)) return null;
            var menu = TavernMenuService.Build(_features);
            static string Price(TavernMenuService.Item i) =>
                (i.cur == "gems" ? $"💎{i.price}" : i.cur == "points" ? i.price.ToString() : "free") +
                (i.amt.Length > 0 ? " " + i.amt : "");
            var all = menu.gameItems.Select(i => (Head: menu.game, Item: i))
                          .Concat(menu.anyItems.Select(i => (Head: "Any game", Item: i))).ToList();
            if (all.Count == 0)
                return string.IsNullOrEmpty(menu.game) ? "Nothing to buy right now." : $"Nothing to buy in {menu.game} right now.";
            var text = string.Empty;
            string? head = null;
            int shown = 0;
            foreach (var (h, i) in all)
            {
                var item = (h != head ? (head == null ? "" : " |") + $" {h}:" : " ·") + $" {i.cmd} ({Price(i)})";
                if (text.Length + item.Length > 400) break;   // one chat line
                text += item;
                head = h;
                shown++;
            }
            if (shown < all.Count) text += $" · +{all.Count - shown} more: {CommandList.Command}";
            return text.Trim();
        }

        private bool TryPackCommand(ChatMessage m, string line)
        {
            // This game's own effects first (its pack, then the streamer's own), then Any game —
            // the same order the /menu overlay lists them in. An Any game effect switched off on
            // the Game Effects page isn't in the list, so its command stays an ordinary word.
            var set = GameEffectService.Settings;
            // Any of an effect's phrases buys it; the longest one typed wins.
            TavernMenuService.Sellable? hit = null;
            int length = 0;
            foreach (var s in TavernMenuService.GameSellables(set).Concat(TavernMenuService.AnySellables(set)))
            {
                if (!s.Choice.Enabled) continue;
                foreach (var phrase in s.Choice.Phrases)
                    if (ChatWordMatch.Typed(line, phrase) is var n && n > length) (hit, length) = (s, n);
            }
            // Nobody set that word up for anything, a mid-sentence redeem or a sound alert included:
            // then it may be the standard command an effect also answers to.
            if (hit == null && !_redeemAnywhere.Any(r => r.Word.IsMatch(line)) && _sound.Match(line) == null)
                foreach (var s in TavernMenuService.GameSellables(set).Concat(TavernMenuService.AnySellables(set)))
                {
                    if (!s.Choice.Enabled) continue;
                    length = ChatWordMatch.Typed(line, s.Choice.StandardCopy(s.Poke.Label));
                    if (length > 0) { hit = s; break; }
                }
            if (hit == null) return false;
            BuyPackEffect(m, hit.Poke, hit.Choice, line.Substring(length));
            return true;
        }

        private void BuyPackEffect(ChatMessage m, GameMemoryEffect poke, PackEffectChoice c, string rest = "")
        {
            var user = m.User ?? string.Empty;
            var what = ChatLabel(poke.Label);

            // Some effects come by the handful ("!spawn 5"): a number after the command, up to the
            // effect's limit, and the price is that many times over.
            int count = 1;
            string? extraArgs = null, capped = null;
            if (poke.CountMax > 1)
            {
                var first = rest.Trim().Split(' ', 2)[0].TrimStart('x', 'X', '#');
                if (int.TryParse(first, out var n)) count = Math.Clamp(n, 1, poke.CountMax);
                extraArgs = "count=" + count;
                if (count > 1) what = $"{count}× {what}";
            }
            int price = (int)Math.Min(int.MaxValue, (long)c.Price * count);

            // Effects the streamer opened up take an amount ("!heal 60"): the price goes with it, and
            // no number means one lot, the amount the price is for.
            if (c.Amounts && EffectAmount.Of(poke) is { } kind)
            {
                int step = EffectAmount.StepOf(c, kind), most = EffectAmount.MaxOf(c, kind);
                var asked = EffectAmount.Asked(rest);
                int amount = asked <= 0 ? step : EffectAmount.Fit(kind, Math.Min(asked, most));
                price = EffectAmount.PriceOf(c.Price, amount, step);
                extraArgs = EffectAmount.Arg(amount);
                what = ChatLabel(EffectAmount.With(poke, amount).Label);
                if (asked > most) capped = $"@{user} {most:#,0} is the most at once, so that's what you're getting: {what}";
            }
            c = new PackEffectChoice { Id = c.Id, Enabled = c.Enabled, Command = c.Command, Gems = c.Gems,
                                       Price = price,
                                       SoundPath = c.SoundPath, VideoPath = c.VideoPath, Volume = c.Volume,
                                       MoreSounds = c.MoreSounds, MoreVideos = c.MoreVideos, MediaInOrder = c.MediaInOrder };

            // On the never-charge list (Chat Features): it goes ahead as normal, nothing is taken
            // (and so nothing is refunded if it doesn't fire).
            bool free = _features.IsFreeUser(user);

            // Global redeem cooldown (Chat Features), before anything is charged.
            var cdTicket = DateTime.MaxValue;
            if (!free && !RedeemCooldown.TryTake(out var cdLeft, out cdTicket))
            {
                Refuse($"@{user} redeems are cooling down — try again in {cdLeft}s", m.Platform);
                return;
            }
            void GiveCooldownBack() { if (cdTicket != DateTime.MaxValue) RedeemCooldown.GiveBack(cdTicket); }
            bool gemPrice = c.Gems && c.Price > 0;
            bool gems = gemPrice && !free;
            bool points = !c.Gems && c.Price > 0 && _features.PointsEnabled && !free;

            // Gems switched off: nobody can pay in them, but someone on the never-charge list
            // isn't paying anyway, so it goes ahead for them.
            if (gemPrice && !_features.PremiumEnabled && !free)
            {
                Refuse($"@{user} {what} is paid for in premium coins, and those aren't switched on.", m.Platform);
                GiveCooldownBack();
                return;
            }
            if (gems && !PremiumService.TrySpend(m.Platform, user, c.Price, $"bought {what} ({c.Command})"))
            {
                var need = c.Price - PremiumService.Get(m.Platform, user);
                Refuse($"@{user} you need {need} more {_features.PremiumName} 💎 for {c.Command}", m.Platform);
                GiveCooldownBack();
                return;
            }
            if (points && !PointsService.TrySpend(m.Platform, user, c.Price))
            {
                var need = c.Price - PointsService.Get(m.Platform, user);
                Refuse($"@{user} you need {need} more {_features.PointsName} for {c.Command}", m.Platform);
                GiveCooldownBack();
                return;
            }
            if (gems) PremiumService.Save();
            if (points) PointsService.Save();
            if (capped != null) Refuse(capped, m.Platform);

            var platform = m.Platform;

            // Nothing happened, so nothing is kept.
            void Refund(GameEffectService.FireResult outcome) =>
                GiveBack(GameEffectService.Explain(outcome, what, GameEffectService.CooldownLeft(poke.Id)), outcome.ToString());

            void GiveBack(string why, string ledger)
            {
                if (gems)
                {
                    PremiumService.Add(platform, user, c.Price, $"refund {c.Command}: {ledger}");
                    PremiumService.Save();
                    why += $" — {_features.PremiumName} refunded";
                }
                else if (points)
                {
                    PointsService.Add(platform, user, c.Price);
                    PointsService.Save();
                    why += " — points refunded";
                }
                Refuse($"@{user} {why}", platform);
            }

            void Started()
            {
                StreamStatsService.CountRedeem();
                PackAlerts.Enqueue(c, _sound);   // its sound / video, if Tavern Control gave it one
                OverlayServer.Toast($"🎮 {user} set off {what}", confetti: false);
                OverlayServer.PushActivity("redeem", user, $"{user} set off {what}", platform);
                if (GameEffectService.Settings.AnnounceInChat)
                    SendChatReply(poke.DurationSeconds > 0 ? $"🎮 @{user} set off {what} for {poke.DurationSeconds:0}s" : $"🎮 @{user} set off {what}",
                                  platform);
            }

            // Too much running: it waits in line and starts by itself; dropped from the line, it's refunded.
            var result = GameEffectService.FireOrQueue(poke.Id, user, null, extraArgs, what,
                later => Dispatcher.BeginInvoke(() =>
                {
                    if (later == GameEffectService.FireResult.Fired) Started(); else Refund(later);
                }), out var place,
                // Sent, but the game turned it down ("not during a battle"): nothing is kept.
                failed: why => Dispatcher.BeginInvoke(() =>
                {
                    OverlayServer.Toast($"{what} didn't happen: {why}", confetti: false);
                    GiveBack($"{what} didn't happen: {why}", why);
                }));
            if (result == GameEffectService.FireResult.Fired) Started();
            else if (result == GameEffectService.FireResult.Queued)
            {
                OverlayServer.Toast($"⏳ {user} queued {what} (#{place})", confetti: false);
                SendChatReply($"@{user} ⏳ {what} is in line — #{place}, it starts when there's room", platform);
            }
            else { Refund(result); GiveCooldownBack(); }
        }

        /// <summary>
        /// "!chaos": 100 gems, always, for something at random in the open game. If a pick can't
        /// happen it tries another, and if nothing can the gems go back.
        /// </summary>
        private void BuyChaos(ChatMessage m)
        {
            var user = m.User ?? string.Empty;
            var platform = m.Platform;
            var set = GameEffectService.Settings;
            bool free = _features.IsFreeUser(user);

            if (!_features.PremiumEnabled && !free)
            {
                Refuse($"@{user} {ChaosRedeem.Command} is paid for in premium coins, and those aren't switched on.", platform);
                return;
            }
            if (!GameEffectService.HasGame)
            {
                Refuse($"@{user} {ChaosRedeem.Command} needs a game: {GameEffectService.Explain(
                    GameEffectService.IsConnected ? GameEffectService.FireResult.NoGame : GameEffectService.FireResult.NotConnected, "chaos")}", platform);
                return;
            }
            var pool = ChaosRedeem.Pool(set);
            if (pool.Count == 0)
            {
                Refuse($"@{user} there's nothing for {ChaosRedeem.Command} to pick from in this game.", platform);
                return;
            }

            var cdTicket = DateTime.MaxValue;
            if (!free && !RedeemCooldown.TryTake(out var cdLeft, out cdTicket))
            {
                Refuse($"@{user} redeems are cooling down — try again in {cdLeft}s", platform);
                return;
            }
            void GiveCooldownBack() { if (cdTicket != DateTime.MaxValue) RedeemCooldown.GiveBack(cdTicket); }

            if (!free && !PremiumService.TrySpend(platform, user, ChaosRedeem.Price, $"bought {ChaosRedeem.Command}"))
            {
                var need = ChaosRedeem.Price - PremiumService.Get(platform, user);
                Refuse($"@{user} you need {need} more {_features.PremiumName} 💎 for {ChaosRedeem.Command}", platform);
                GiveCooldownBack();
                return;
            }
            if (!free) PremiumService.Save();

            new ChaosRedeem.Roll
            {
                User = user,
                Post = a => Dispatcher.BeginInvoke(a),
                Started = (pick, what) =>
                {
                    StreamStatsService.CountRedeem();
                    PackAlerts.Enqueue(pick.Choice, _sound);   // the effect's own sound / video, if it has one
                    OverlayServer.Toast($"🎲 {user} rolled chaos: {what}", confetti: false);
                    OverlayServer.PushActivity("redeem", user, $"{user} rolled chaos: {what}", platform);
                    if (GameEffectService.Settings.AnnounceInChat)
                        SendChatReply($"🎲 @{user} rolled chaos and got {what}" +
                                      (pick.Poke.DurationSeconds > 0 ? $" for {pick.Poke.DurationSeconds:0}s" : ""), platform);
                },
                Queued = (what, place) =>
                {
                    OverlayServer.Toast($"⏳ {user} rolled chaos: {what} (#{place} in line)", confetti: false);
                    SendChatReply($"@{user} ⏳ chaos picked {what}. It's in line — #{place}, it starts when there's room", platform);
                },
                GaveUp = why =>
                {
                    if (!free)
                    {
                        PremiumService.Add(platform, user, ChaosRedeem.Price, $"refund {ChaosRedeem.Command}: {why}");
                        PremiumService.Save();
                        why += $" — {_features.PremiumName} refunded";
                    }
                    GiveCooldownBack();
                    Refuse($"@{user} no chaos this time: {why}", platform);
                },
            }.Go(pool);
        }

        // ─── Premium coins: earned from subs, memberships, gift subs, bits, TikTok gifts and Super Chats ───

        /// <summary>Pay the subscriber, or the gifter (per sub gifted). Returns what was credited.</summary>
        private long CreditPremiumForSub(ChatMessage m)
        {
            if (!_features.PremiumEnabled || string.IsNullOrWhiteSpace(m.User) || m.PaysNoPremium) return 0;   // anonymous gifts pay nobody
            if (!PremiumService.TryClaim(m.Platform, m.User, m.SourceId, $"sub{m.SubTier}x{m.GiftSubCount}")) return 0;   // a replay, already paid
            long each = Math.Max(0, _features.PremiumForSub(m.Platform, m.SubTier));
            long amount = each * Math.Max(1, m.GiftSubCount);
            if (amount <= 0) return 0;
            var why = m.GiftSubCount > 0
                ? $"gifted {m.GiftSubCount} sub(s), tier {Math.Max(1, m.SubTier)}"
                : $"sub, tier {Math.Max(1, m.SubTier)}";
            PremiumService.Add(m.Platform, m.User, amount, $"{m.Platform} {why}");
            PremiumService.Save();
            ThankForPremium(m, amount);
            return amount;
        }

        /// <summary>Twitch bits pay by the bit, TikTok gifts by coin value and YouTube Super Chats by the
        /// dollar, each at the streamer's rate. Other platforms' "gifts" (KICKs) don't pay premium coins.</summary>
        private long CreditPremiumForGift(ChatMessage m)
        {
            if (!_features.PremiumEnabled || string.IsNullOrWhiteSpace(m.User)) return 0;
            if (m.DonationUsd > 0)
            {
                if (!PremiumService.TryClaim(m.Platform, m.User, m.SourceId, m.GiftName)) return 0;   // a replay, already paid
                // Counted in cents, so $4.99 isn't rounded down to $4.
                long paid = PremiumService.AddAtRate(m.Platform, m.User, (long)Math.Round(m.DonationUsd * 100),
                    _features.PremiumPerSuperChatDollar / 100.0, $"{m.Platform} {m.GiftName}, about ${m.DonationUsd:0.00}");
                PremiumService.Save();
                if (paid > 0) ThankForPremium(m, paid);
                return paid;
            }
            if (m.Bits > 0)
            {
                if (!PremiumService.TryClaim(m.Platform, m.User, m.SourceId, $"bits={m.Bits}")) return 0;   // a replay, already paid
                long forBits = PremiumService.AddAtRate(m.Platform, m.User, m.Bits, _features.PremiumPerBit, $"{m.Platform} cheered {m.Bits} bits");
                PremiumService.Save();
                if (forBits > 0) ThankForPremium(m, forBits);
                return forBits;
            }
            if (m.Platform != "tiktok" || m.CoinValue <= 0) return 0;
            if (!PremiumService.TryClaim(m.Platform, m.User, m.SourceId, $"{m.GiftName}x{m.Repeat}={m.CoinValue}")) return 0;   // a replay, already paid
            var gift = string.IsNullOrWhiteSpace(m.GiftName) ? "gift" : m.GiftName;
            var combo = m.Repeat > 1 ? $"{m.Repeat}x " : "";
            long amount = PremiumService.AddAtRate(m.Platform, m.User, m.CoinValue, _features.PremiumPerTikTokCoin,
                $"tiktok {combo}{gift} worth {m.CoinValue} coins");
            if (amount <= 0) { PremiumService.Save(); return 0; }   // a fraction carried over
            PremiumService.Save();
            ThankForPremium(m, amount);
            return amount;
        }

        private void ThankForPremium(ChatMessage m, long amount)
        {
            var bal = PremiumService.Get(m.Platform, m.User);
            SendChatReply($"@{m.User} thank you! +{amount} {_features.PremiumName} 💎 (you have {bal})", m.Platform);
        }

        private string PremiumSuffix(long amount) =>
            amount > 0 ? $" · +{amount} {_features.PremiumName} 💎" : "";

        private void HandlePremiumGive(ChatMessage m, string args)
        {
            var giveCmd = PremiumGiveCommand();
            if (!m.IsMod)
            {
                SendChatReply($"@{m.User} only the streamer and mods can use {giveCmd}", m.Platform);
                return;
            }
            var bits = args.Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
            if (bits.Length < 2 || !long.TryParse(bits[1], out var amount) || amount == 0)
            {
                SendChatReply($"@{m.User} usage: {giveCmd} <user> <amount> (negative takes away)", m.Platform);
                return;
            }
            var target = bits[0].TrimStart('@');
            amount = Math.Clamp(amount, -1_000_000, 1_000_000);
            var bal = PremiumService.Add(m.Platform, target, amount, $"{(amount > 0 ? "given" : "taken")} by {m.User} via {giveCmd}");
            PremiumService.Save();
            var verb = amount > 0 ? $"gave {target} {amount}" : $"took {-amount} from {target}";
            OverlayServer.Toast($"💎 {m.User} {verb} {_features.PremiumName}");
            SendChatReply($"@{m.User} {verb} {_features.PremiumName} — {target} now has {bal}", m.Platform);
        }

        private string PremiumGiveCommand() =>
            string.IsNullOrWhiteSpace(_features.PremiumGiveCommand) ? "!givegems" : _features.PremiumGiveCommand.Trim();

        private bool IsPremiumGiveCommand(string cmd) =>
            string.Equals(cmd, PremiumGiveCommand(), StringComparison.OrdinalIgnoreCase);

        private string PremiumBalanceCommand() =>
            string.IsNullOrWhiteSpace(_features.PremiumBalanceCommand) ? "!gems" : _features.PremiumBalanceCommand.Trim();

        private bool IsPremiumBalanceCommand(string cmd)
        {
            if (string.Equals(cmd, PremiumBalanceCommand(), StringComparison.OrdinalIgnoreCase)) return true;
            var custom = "!" + new string((_features.PremiumName ?? "").Where(char.IsLetterOrDigit).ToArray());
            return custom.Length > 1 && string.Equals(cmd, custom, StringComparison.OrdinalIgnoreCase);
        }

        // The highest-threshold tier a gift qualifies for (null if none configured/qualify).
        private Models.CoinAlertTier? PickCoinTier(int coins)
        {
            var effective = Math.Max(coins, 1);
            return _features.CoinTiers
                .Where(t => t.MinCoins <= effective)
                .OrderByDescending(t => t.MinCoins)
                .FirstOrDefault();
        }

        /// <summary>An event's alert and its line in the feed. The words on screen come up with the alert when it
        /// has one (it may have to wait its turn), else right away.</summary>
        private void AnnounceAlert(ChatMessage m, string kind, string user, string text, int amount = 0,
            bool toast = true, bool confetti = false)
        {
            bool played = PlayAlert(m, text, confetti);
            AnnounceEvent(kind, user, m.Platform, text, amount, toast && !played, confetti);
        }

        private void AnnounceEvent(string kind, string user, string platform, string text, int amount,
            bool toast, bool confetti = false)
        {
            if (!_features.EventFeedEnabled) return;
            OverlayServer.PushActivity(kind, user, text, platform, amount);
            if (toast) OverlayServer.Toast(text, confetti);
        }

        // First-chatter and daily-streak bonuses (need points enabled to mean anything).
        private void AwardPerks(ChatMessage m)
        {
            if (!_features.PointsEnabled || string.IsNullOrWhiteSpace(m.User)) return;
            var (firstChatter, newDay, streak) = _streaks.OnMessage(m.Platform, m.User);

            if (firstChatter && _features.FirstChatterBonus > 0)
            {
                PointsService.Add(m.Platform, m.User, _features.FirstChatterBonus);
                PointsService.Save();
                StreamStatsService.CountPoints(_features.FirstChatterBonus);
                OverlayServer.Toast($"🥇 {m.User} is first in chat! +{_features.FirstChatterBonus} {_features.PointsName}", confetti: true);
            }

            if (newDay && _features.StreakBonusPerDay > 0)
            {
                // Bonus grows with the streak (capped so decade-long streaks stay sane).
                int bonus = _features.StreakBonusPerDay * Math.Min(streak, 10);
                PointsService.Add(m.Platform, m.User, bonus);
                PointsService.Save();
                StreamStatsService.CountPoints(bonus);
                if (streak >= 3)   // only celebrate real streaks to avoid toast spam
                    OverlayServer.Toast($"🔥 {m.User} is on a {streak}-day streak! +{bonus} {_features.PointsName}");
            }
        }

        /// <summary>Pay for and announce a level up. <paramref name="level"/> is the one reached; 0 = there wasn't one.</summary>
        private void LevelUp(string? platform, string? user, int level)
        {
            if (level <= 0 || string.IsNullOrWhiteSpace(user)) return;
            var where = platform ?? string.Empty;
            string pay = string.Empty;
            if (_features.PremiumEnabled && _features.LevelGems > 0)
            {
                PremiumService.Add(where, user, _features.LevelGems, $"reached level {level}");
                PremiumService.Save();
                pay = $" +{_features.LevelGems} {_features.PremiumName} 💎";
            }
            LevelService.Save(now: true);
            OverlayServer.Toast($"⭐ {user} reached level {level}!{pay}", confetti: true);
            SendChatReply($"@{user} you reached level {level}! ⭐{pay}", platform);
        }

        private string LevelCommand() =>
            string.IsNullOrWhiteSpace(_features.LevelCommand) ? "!level" : _features.LevelCommand.Trim();

        // The viewer-facing help menu (!ghhelp). Replies in the asker's chat when SSN can
        // send; otherwise falls back to an overlay toast so the answer still shows somewhere.
        private void HandleHelp(ChatMessage m, string topic)
        {
            var balanceCmd = string.IsNullOrWhiteSpace(_features.BalanceCommand)
                ? "!points" : _features.BalanceCommand.Trim();
            var pointsName = _features.PointsName;
            string text;

            switch (topic.ToLowerInvariant())
            {
                case "commands":
                case "command":
                    text = $"Commands: {balanceCmd} = your {pointsName} · " +
                           (_features.PremiumEnabled ? $"{PremiumBalanceCommand()} = your {_features.PremiumName} · " : "") +
                           (_features.LevelsEnabled ? $"{LevelCommand()} = your level · " : "") +
                           (ChaosRedeem.ForSale(_features) ? $"{ChaosRedeem.Command} = something random happens to the game ({ChaosRedeem.Price} {_features.PremiumName}) · " : "") +
                           (TavernLive() || ChaosRedeem.ForSale(_features) ? "!effects = what you can do to the game · " : "") +
                           $"{CommandList.Command} = everything you can buy · " +
                           "!request <game> = suggest a game · !clipit = clip the stream · " +
                           "type the number (or !vote <#>) = vote in the poll · !roll 3d6 = roll dice · !ghhelp redeems = spendable rewards";
                    break;

                case "redeems":
                case "redeem":
                case "pointredeems":
                case "rewards":
                    var redeems = _features.Redeems
                        .Where(r => !string.IsNullOrWhiteSpace(r.Command) && r.Command.Trim() != "!")
                        .Take(8)
                        .Select(r => _features.PremiumEnabled && r.PremiumCost > 0
                            ? $"{r.Command.Trim()} ({r.PremiumCost} {_features.PremiumName})"
                            : r.Cost > 0 ? $"{r.Command.Trim()} ({r.Cost})" : r.Command.Trim())
                        .ToList();
                    int more = Math.Max(0, _features.Redeems.Count(r => !string.IsNullOrWhiteSpace(r.Command)) - 8);
                    text = redeems.Count == 0
                        ? "No point redeems are set up yet."
                        : $"Spend {pointsName} on: " + string.Join(" · ", redeems) +
                          (more > 0 ? $" (+{more} more: {CommandList.Command})" : "");
                    break;

                case "points":
                case "point":
                    text = $"Chat to earn {_features.PointsPerInterval} {pointsName} every " +
                           $"{_features.PointsIntervalMinutes} min while active. " +
                           (_features.FirstChatterBonus > 0 ? $"First chatter of the stream: +{_features.FirstChatterBonus}. " : "") +
                           (_features.StreakBonusPerDay > 0 ? "Daily streaks pay a growing bonus. " : "") +
                           $"Check yours with {balanceCmd}.";
                    break;

                case "premium":
                case "gems":
                    if (!_features.PremiumEnabled) goto default;
                    text = $"{_features.PremiumName} 💎 come from supporting the stream: " +
                           $"Twitch sub {_features.PremiumTier1} (Tier 2 {_features.PremiumTier2}, Tier 3 {_features.PremiumTier3}), " +
                           "gift subs pay the gifter the same per sub, " +
                           $"Kick sub {_features.PremiumForSub("kick", 0)}, YouTube membership {_features.PremiumForSub("youtube", 0)}, " +
                           $"Twitch bits {_features.PremiumPerBit:0.##} per bit, " +
                           $"Super Chats {_features.PremiumPerSuperChatDollar:0.##} per $1, " +
                           $"TikTok gifts {_features.PremiumPerTikTokCoin:0.##} per coin. " +
                           $"Spend them on premium redeems (!ghhelp redeems). Check yours with {PremiumBalanceCommand()}.";
                    break;

                case "levels":
                case "level":
                    if (!_features.LevelsEnabled) goto default;
                    var ways = new List<string>();
                    if (_features.LevelMessages > 0) ways.Add($"every {_features.LevelMessages} messages");
                    if (_features.LevelMinutes > 0) ways.Add($"every {_features.LevelMinutes} min active in chat");
                    text = (ways.Count > 0 ? $"Go up a level {string.Join(" and ", ways)}. " : "") +
                           (_features.PremiumEnabled && _features.LevelGems > 0 ? $"Each level pays {_features.LevelGems} {_features.PremiumName} 💎. " : "") +
                           $"Check yours with {LevelCommand()}.";
                    break;

                default:
                    text = "Help topics: !ghhelp commands · !ghhelp redeems · !ghhelp points" +
                           (_features.PremiumEnabled ? " · !ghhelp premium" : "") +
                           (_features.LevelsEnabled ? " · !ghhelp levels" : "");
                    break;
            }

            if (CanReply(m.Platform))
                SendChatReply($"@{m.User} {text}", m.Platform);
            else
                OverlayServer.Toast(text);
        }

        private bool IsBalanceCommand(string cmd)
        {
            var configured = string.IsNullOrWhiteSpace(_features.BalanceCommand)
                ? "!points" : _features.BalanceCommand.Trim();
            if (string.Equals(cmd, configured, StringComparison.OrdinalIgnoreCase)) return true;
            var custom = "!" + new string(_features.PointsName.Where(char.IsLetterOrDigit).ToArray());
            return custom.Length > 1 && string.Equals(cmd, custom, StringComparison.OrdinalIgnoreCase);
        }

        private void Mute_Click(object sender, RoutedEventArgs e)
        {
            _sound.Muted = !_sound.Muted;
            RedeemAudioService.Muted = _sound.Muted;
            // panic: kill alerts, TTS + redeem video sound, and drop whatever was still queued
            if (_sound.Muted)
            {
                _sound.StopAll(); _tts.StopAll(); RedeemAudioService.StopAll();
                AlertQueue.Clear();
                GameEffectService.Clear();   // and put the game back to normal
            }
            UpdateMuteButton();
        }

        private void UpdateMuteButton()
        {
            MuteButton.Content = _sound.Muted ? "\U0001F507" : "\U0001F50A";   // 🔇 / 🔊
            MuteButton.Foreground = _sound.Muted
                ? new SolidColorBrush(Color.FromRgb(0xd4, 0x5a, 0x37))         // red when muted
                : new SolidColorBrush(Color.FromRgb(0x7a, 0x90, 0x70));        // gray when active
            MuteButton.ToolTip = _sound.Muted
                ? "Sound alerts muted — click to unmute"
                : "Stop sound alerts (panic): kill the current alert and mute incoming";
        }

        // ---- live updates pushed from the Settings window ----

        /// <summary>Re-read chat features (counts/points/style/redeems) after they're edited elsewhere.</summary>
        public void ReloadFeatures()
        {
            _features = SettingsService.LoadChatFeatures();
            AlertQueue.GapSeconds = _features.AlertGapSeconds;
            RedeemCooldown.Seconds = _features.RedeemCooldownSeconds;
            RebuildRedeemMatchers();
            ApplyChatTemplate();
            OverlayServer.SetStyle(_features.ChatStyle, _features.BoxColors);
            UpdateChattersUi();
        }

        /// <summary>Re-read sound-alert bindings after they're edited elsewhere.</summary>
        public void ReloadSoundAlerts()
        {
            _sound.MatchAnywhereGlobally = SettingsService.LoadSoundAlertsMatchAnywhere();
            _sound.OutputDevice = SettingsService.LoadSoundAlertsOutputDevice();
            _sound.SetAlerts(SettingsService.LoadSoundAlerts());
        }

        /// <summary>Re-read text-to-speech settings after they're changed in Settings.</summary>
        public void ReloadTts()
        {
            _ttsSettings = SettingsService.LoadTts();
            _voices.SetProfiles(TtsService.AllProfiles(_ttsSettings.Custom));
            ApplyBadWordFilter();
            if (!_ttsSettings.Enabled) _tts.StopAll();
        }

        // Push runtime TTS config (bad-word filter + output device) into the engine.
        private void ApplyBadWordFilter()
        {
            _tts.BleepBadWords = _ttsSettings.BleepBadWords;
            _tts.SetBadWords(_ttsSettings.BadWords);
            _tts.OutputDevice = _ttsSettings.OutputDevice ?? string.Empty;
        }

        // Known chat/service bots (streamscharts.com/tools/bots) — never read aloud.
        // Built-in and intentionally not surfaced in the UI; the streamer's own
        // "Ignore users" list layers on top of this.
        private static readonly HashSet<string> KnownBots = new(StringComparer.OrdinalIgnoreCase)
        {
            "taverntalesbot",  // our own game bot — never read its replies aloud
            "streamelements", "nightbot", "silent_kev1n", "alex_north_play", "vibing_offline",
            "mmatcha_enjoyer", "kinda_lost_tbh", "casual_tryhard_tapp", "toasst_cruncher",
            "sleepy_slava", "f0x_in_the_city", "vova_chillzone", "cyberdmitry", "mistylunac_",
            "sery_bot", "wizebot", "tangiabot", "kofistreambot", "moobot", "botrixoficial",
            "own3d", "raiim", "creatisbot", "fossabot", "streamlabs", "swiftyspiffy",
            "frostytools",
        };

        // URLs in chat: http(s)/www links plus bare domains like "twitch.tv/name". Stripped
        // from spoken text so TTS never reads out "h t t p s colon slash slash…".
        private static readonly System.Text.RegularExpressions.Regex LinkPattern = new(
            @"(?:https?://|www\.)\S+|\b[\w-]+(?:\.[\w-]+)*\.(?:com|net|org|io|gg|tv|co|me|dev|app|xyz|stream|live|link)\b(?:/\S*)?",
            System.Text.RegularExpressions.RegexOptions.IgnoreCase |
            System.Text.RegularExpressions.RegexOptions.Compiled);

        // "<user> redeemed <reward> [cost]" — Twitch channel-point announcements relayed as
        // chat text. Only matches the announcement shape (first word = the sender's own name,
        // or an @mention bot reply) so normal sentences like "I redeemed my coupon" still read.
        private static bool IsRedeemAnnouncement(string text, string? user)
        {
            var parts = text.Split(' ', 3, StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length < 3 ||
                !parts[1].Equals("redeemed", StringComparison.OrdinalIgnoreCase)) return false;
            if (parts[0].StartsWith('@')) return true;                      // "@viewer redeemed …" (bot echo)
            return PointsService.SameName(parts[0], user);
        }

        // Read an incoming message aloud, honoring the TTS options.
        private void SpeakMessage(ChatMessage m)
        {
            if (!_ttsSettings.Enabled || _sound.Muted) return;   // panic mute also silences TTS
            var text = (m.Text ?? string.Empty).Trim();
            if (text.Length == 0) return;

            // Ignore chat emotes: read only the text runs; if it was nothing but emotes, stay quiet.
            if (_ttsSettings.SkipEmotes && m.Segments.Any(s => s.Kind == ChatSegmentKind.Emote))
            {
                text = string.Concat(m.Segments.Where(s => s.Kind != ChatSegmentKind.Emote).Select(s => s.Text));
                text = System.Text.RegularExpressions.Regex.Replace(text, @"\s{2,}", " ").Trim();
                if (text.Length == 0) return;
            }

            if (_ttsSettings.SkipCommands && text.StartsWith("!", StringComparison.Ordinal)) return;

            // Tavern Tales: never read game commands or the bot's echoed replies aloud.
            if (_features.RpgEnabled)
            {
                var w0 = text.Split(' ')[0];
                if (IsTavernCommand(w0) || IsGameCommand(w0)) return;
                if (_recentGameReplies.Contains(text)) return;
            }

            // Ignore rules: known bots, muted users, muted keywords, redeem announcements.
            if (KnownBots.Contains((m.User ?? string.Empty).Trim())) return;
            if (_ttsSettings.IgnoreUsers.Any(u =>
                    PointsService.SameName(u, m.User)))
                return;
            if (_ttsSettings.IgnoreKeywords.Any(k =>
                    !string.IsNullOrWhiteSpace(k) &&
                    text.Contains(k.Trim(), StringComparison.OrdinalIgnoreCase)))
                return;
            if (_ttsSettings.SkipRedeemMessages && IsRedeemAnnouncement(text, m.User)) return;

            // Links: read the message without them; if nothing but links, say nothing.
            if (_ttsSettings.SkipLinks && LinkPattern.IsMatch(text))
            {
                text = LinkPattern.Replace(text, " ").Trim();
                text = System.Text.RegularExpressions.Regex.Replace(text, @"\s{2,}", " ");
                if (text.Length == 0) return;
            }
            if (_ttsSettings.MaxChars > 0 && text.Length > _ttsSettings.MaxChars)
            {
                // Cut at the last word boundary so it doesn't chop mid-word.
                var cut = text.LastIndexOf(' ', _ttsSettings.MaxChars - 1);
                text = text[..(cut > _ttsSettings.MaxChars / 2 ? cut : _ttsSettings.MaxChars)].TrimEnd();
            }
            // SSN refresh re-sent a line TTS already read — don't read it again.
            if (AlreadySpoken(m)) return;

            var spoken = _ttsSettings.ReadName && !string.IsNullOrWhiteSpace(m.User)
                ? $"{m.User} says: {text}"
                : text;

            string voice, effect;
            if (_ttsSettings.PerChatterVoices)
                (voice, effect) = _voices.For(m.Platform, m.User ?? "");   // same person → same voice, saved
            else { voice = _ttsSettings.Voice; effect = _ttsSettings.Effect; }

            _tts.Speak(spoken, voice, effect, _ttsSettings.Rate, _ttsSettings.Volume);
        }

        // ---- right-click a chat row: copy it, or mute that person in TTS ----

        private static ChatRow? RowOf(object sender) =>
            (sender as FrameworkElement)?.DataContext as ChatRow;

        private bool IsTtsIgnored(string user) =>
            _ttsSettings.IgnoreUsers.Any(u =>
                PointsService.SameName(u, user));

        /// <summary>Label the TTS entry for whoever this row belongs to, and hide it on rows
        /// with no sender (system lines, raids and the like).</summary>
        private void RowMenu_Opened(object sender, RoutedEventArgs e)
        {
            if (sender is not System.Windows.Controls.ContextMenu menu) return;
            var user = (menu.DataContext as ChatRow)?.User?.Trim() ?? string.Empty;
            var show = user.Length > 0 ? Visibility.Visible : Visibility.Collapsed;

            foreach (var item in menu.Items.OfType<FrameworkElement>())
            {
                if ((item.Tag as string) != "tts") continue;
                item.Visibility = show;
                if (item is System.Windows.Controls.MenuItem mi && user.Length > 0)
                    mi.Header = IsTtsIgnored(user)
                        ? $"\U0001F50A  Read {user} aloud again"
                        : $"\U0001F507  Never read {user} aloud";
            }
        }

        private static void CopyToClipboard(string? text)
        {
            if (string.IsNullOrWhiteSpace(text)) return;
            try { Clipboard.SetText(text); }
            catch { /* clipboard can be momentarily locked by another app */ }
        }

        private void CopyMessage_Click(object sender, RoutedEventArgs e) =>
            CopyToClipboard(RowOf(sender)?.PlainText);

        private void CopyName_Click(object sender, RoutedEventArgs e) =>
            CopyToClipboard(RowOf(sender)?.User);

        private void CopyBoth_Click(object sender, RoutedEventArgs e)
        {
            if (RowOf(sender) is not { } row) return;
            CopyToClipboard(string.IsNullOrWhiteSpace(row.User)
                ? row.PlainText
                : $"{row.User}: {row.PlainText}");
        }

        /// <summary>Add or remove this row's sender from the TTS "ignore users" list — the same
        /// list Settings shows, so the two stay in step.</summary>
        private void ToggleTtsBan_Click(object sender, RoutedEventArgs e)
        {
            var user = RowOf(sender)?.User?.Trim();
            if (string.IsNullOrWhiteSpace(user)) return;

            var wasIgnored = IsTtsIgnored(user);

            // Round-trip through saved settings rather than the in-memory copy, so this
            // doesn't clobber anything changed in the Settings window meanwhile.
            var tts = SettingsService.LoadTts();
            tts.IgnoreUsers.RemoveAll(u =>
                PointsService.SameName(u, user));
            if (!wasIgnored) tts.IgnoreUsers.Add(user);
            SettingsService.SaveTts(tts);
            ReloadTts();

            // You normally hit this because they're being read right now, so cut it off.
            if (!wasIgnored) _tts.StopAll();
        }

        /// <summary>Re-read the overlay chat-line count after it's changed in Settings.</summary>
        public void ReloadOverlayLines() => _overlayLines = SettingsService.LoadOverlayChatLines();

        /// <summary>Apply live window transparency from the Settings slider.</summary>
        public void ApplyChatOpacity(double value) => Opacity = Math.Clamp(value, 0.25, 1.0);

        private int _zebra;
        private static readonly Brush ZebraNone = Brushes.Transparent;
        private static readonly Brush ZebraDark = Frozen("#22000000");

        private ChatRow ToRow(ChatMessage m)
        {
            Brush userBrush = DefaultUser;
            if (!string.IsNullOrWhiteSpace(m.UserColor))
            {
                try { userBrush = Frozen(m.UserColor); } catch { /* keep default */ }
            }

            Brush symbolBrush = DefaultUser;
            try { symbolBrush = Frozen(OverlayService.ChatColorHex(m.Platform)); } catch { }

            // Avatar: photo if provided, otherwise a colored circle with the user's initial.
            Brush avatarBrush = symbolBrush;
            string initial = string.Empty;
            bool hasPhoto = false;
            if (IsHttp(m.AvatarUrl))
            {
                try { avatarBrush = AvatarImage(m.AvatarUrl); hasPhoto = true; } catch { }
            }
            if (!hasPhoto) initial = FirstLetter(m.User);

            Brush boxBrush = DefaultUser;
            if (_features.BoxColors.Count > 0)
            {
                try { boxBrush = Frozen(_features.BoxColors[_boxColorIdx++ % _features.BoxColors.Count]); }
                catch { }
            }

            bool elsewhere = IsElsewhere(m);
            return new ChatRow
            {
                Symbol = OverlayService.ChatSymbol(m.Platform) + (elsewhere ? " #" + m.Channel.Trim().TrimStart('#') : ""),
                Opacity = elsewhere ? 0.5 : 1.0,
                SymbolBrush = symbolBrush,
                User = m.User,
                Segments = m.Segments,
                Badges = m.Badges ?? new List<ChatBadge>(),
                UserBrush = userBrush,
                AvatarBrush = avatarBrush,
                Initial = initial,
                RowBrush = (_zebra++ % 2 == 0) ? ZebraNone : ZebraDark,
                BoxBrush = boxBrush,
                Source = m,
            };
        }

        // ---- chat features (counts / chatters / points / style) ----

        private void ApplyChatTemplate()
        {
            var key = _features.ChatStyle == "boxes" ? "BoxRow" : "LogRow";
            if (MessageList.Resources[key] is DataTemplate t)
                MessageList.ItemTemplate = t;
        }

        private void UpdateChattersUi()
        {
            // In-app count bar.
            CountBar.Visibility = _features.ShowCount ? Visibility.Visible : Visibility.Collapsed;
            if (_features.ShowCount)
            {
                CountText.Inlines.Clear();
                CountText.Inlines.Add(new System.Windows.Documents.Run("\U0001F465 ")
                { Foreground = Frozen("#7a9070") });
                if (_features.CountPerSource)
                {
                    bool first = true;
                    foreach (var (platform, n) in _chattersSvc.PerSource().OrderBy(kv => kv.Key))
                    {
                        if (!first) CountText.Inlines.Add(new System.Windows.Documents.Run("   "));
                        first = false;
                        Brush b = DefaultUser;
                        try { b = Frozen(OverlayService.ChatColorHex(platform)); } catch { }
                        CountText.Inlines.Add(new System.Windows.Documents.Run(
                            OverlayService.ChatSymbol(platform) + " " + n)
                        { Foreground = b, FontWeight = FontWeights.Bold });
                    }
                    if (first) CountText.Inlines.Add(new System.Windows.Documents.Run("0 chatting")
                    { Foreground = Frozen("#7a9070") });
                }
                else
                {
                    CountText.Inlines.Add(new System.Windows.Documents.Run(
                        _chattersSvc.Count + " chatting")
                    { Foreground = Frozen("#a8c488"), FontWeight = FontWeights.Bold });
                }
            }

            // In-app chatters window.
            _chattersWindow?.Refresh(_chattersSvc.Snapshot(), _features);

            // Overlay.
            OverlayServer.SetChatters(BuildChattersPayload());
        }

        private object BuildChattersPayload() => new
        {
            showCount = _features.ShowCount,
            onOverlay = _features.CountOnOverlay,
            perSourceMode = _features.CountPerSource,
            total = _chattersSvc.Count,
            perSource = _chattersSvc.PerSource().OrderBy(kv => kv.Key).Select(kv => new
            {
                platform = kv.Key,
                symbol = OverlayService.ChatSymbol(kv.Key),
                symbolColor = OverlayService.ChatColorHex(kv.Key),
                count = kv.Value,
            }).ToArray(),
            showList = _features.ShowChattersOnOverlay,
            list = _chattersSvc.Snapshot().Select(c => new
            {
                u = c.User,
                s = c.State == ChatterState.Lurking ? "l" : "a",
                symbol = OverlayService.ChatSymbol(c.Platform),
                symbolColor = OverlayService.ChatColorHex(c.Platform),
                // Balances always ride along, so viewers see them without typing a command.
                // Null when that currency is turned off.
                p = _features.PointsEnabled ? PointsService.Get(c.Platform, c.User) : (long?)null,
                g = _features.PremiumEnabled ? PremiumService.Get(c.Platform, c.User) : (long?)null,
                l = _features.LevelsEnabled ? LevelService.Get(c.Platform, c.User, _features) : (int?)null,
            }).ToArray(),
            pName = _features.PointsName,
            gName = _features.PremiumName,
        };

        /// <summary>Every shown balance in one string, so the 3-second tick can tell when a
        /// buy, gift or payout changed one and redraw the chatters list.</summary>
        private string BalanceKey()
        {
            var sb = new System.Text.StringBuilder();
            foreach (var c in _chattersSvc.Snapshot())
            {
                sb.Append(c.Platform).Append(':').Append(c.User).Append('=');
                if (_features.PointsEnabled) sb.Append(PointsService.Get(c.Platform, c.User));
                sb.Append('/');
                if (_features.PremiumEnabled) sb.Append(PremiumService.Get(c.Platform, c.User));
                if (_features.LevelsEnabled) sb.Append('/').Append(LevelService.Get(c.Platform, c.User, _features));
                sb.Append(';');
            }
            return sb.ToString();
        }
        private string _balanceKey = string.Empty;

        private PollWindow? _pollWindow;

        private void Poll_Click(object sender, RoutedEventArgs e)
        {
            if (_pollWindow != null) { _pollWindow.Activate(); return; }
            _pollWindow = new PollWindow { Owner = this };
            _pollWindow.Closed += (_, _) => _pollWindow = null;
            _pollWindow.Show();
        }

        private static string RaidDiff(int lvl) =>
            lvl <= 2 ? "Easy" : lvl <= 4 ? "Normal" : lvl <= 6 ? "Hard" : "Brutal";

        // Clicking Raid pops a boss-level picker; choosing one spawns the raid.
        private void Raid_Click(object sender, RoutedEventArgs e)
        {
            if (!_features.RpgEnabled ||
                string.IsNullOrWhiteSpace(_features.BotIngestUrl) ||
                string.IsNullOrWhiteSpace(_features.BotIngestToken))
            {
                MessageBox.Show(this,
                    "Connect the Tavern Tales bot first (Settings → Chat features → Discord bot), then try again.",
                    "Raid", MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }
            var menu = new System.Windows.Controls.ContextMenu();
            menu.Items.Add(new System.Windows.Controls.MenuItem { Header = "Choose boss level:", IsEnabled = false });
            for (int lvl = 1; lvl <= 8; lvl++)
            {
                int L = lvl;
                var mi = new System.Windows.Controls.MenuItem { Header = $"⚔️  Level {L}  ({RaidDiff(L)})" };
                mi.Click += async (_, __) => await SpawnRaid(L);
                menu.Items.Add(mi);
            }
            menu.PlacementTarget = RaidBtn;
            menu.Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom;
            menu.IsOpen = true;
        }

        private async System.Threading.Tasks.Task SpawnRaid(int level)
        {
            if (MessageBox.Show(this,
                    $"Spawn a Level {level} ({RaidDiff(level)}) raid with a 5-minute join timer?\nViewers join with  tt raid join",
                    "Spawn Raid", MessageBoxButton.OKCancel, MessageBoxImage.Question) != MessageBoxResult.OK)
                return;

            RaidBtn.IsEnabled = false;
            try
            {
                var desc = await DiscordService.SpawnRaidAsync(_features.BotIngestUrl, _features.BotIngestToken, 5, level);
                if (desc != null)
                    OverlayServer.Toast($"⚔️ RAID: {desc} — join with tt raid join! (5 min)", confetti: true);
                else
                    MessageBox.Show(this, "Couldn't start a raid. A raid may already be active, or check the bot connection in Settings.",
                        "Raid", MessageBoxButton.OK, MessageBoxImage.Warning);
            }
            finally { RaidBtn.IsEnabled = true; }
        }

        private StreamStatsWindow? _statsWindow;

        private void Stats_Click(object sender, RoutedEventArgs e)
        {
            if (_statsWindow != null) { _statsWindow.Activate(); return; }
            _statsWindow = new StreamStatsWindow { Owner = this };
            _statsWindow.Closed += (_, _) => _statsWindow = null;
            _statsWindow.Show();
        }

        private void Chatters_Click(object sender, RoutedEventArgs e)
        {
            if (_chattersWindow != null) { _chattersWindow.Activate(); return; }
            _chattersWindow = new ChattersWindow { Owner = this };
            _chattersWindow.Closed += (_, _) => _chattersWindow = null;
            _chattersWindow.Refresh(_chattersSvc.Snapshot(), _features);
            _chattersWindow.Show();
        }

        private static bool IsHttp(string? s) =>
            !string.IsNullOrWhiteSpace(s) &&
            (s.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ||
             s.StartsWith("https://", StringComparison.OrdinalIgnoreCase));

        private static string FirstLetter(string? user) =>
            string.IsNullOrWhiteSpace(user) ? "?" : user.Trim()[0].ToString().ToUpperInvariant();

        private static ImageBrush AvatarImage(string url)
        {
            var bmp = new BitmapImage();
            bmp.BeginInit();
            bmp.CacheOption = BitmapCacheOption.OnLoad;
            bmp.UriSource = new Uri(url, UriKind.Absolute);
            bmp.DecodePixelWidth = 44;
            bmp.EndInit();
            return new ImageBrush(bmp) { Stretch = Stretch.UniformToFill };
        }

        // Persist connection fields, preserving auto-connect/opacity (now owned by Settings).
        private void SaveChat()
        {
            if (_docsMode) return;   // docs screenshots must never overwrite real settings
            var s = SettingsService.LoadChat();
            s.TwitchChannel = TwitchBox.Text.Trim();
            s.SsnSession = SsnBox.Text.Trim();
            s.RestreamToken = RestreamBox.Text.Trim();
            s.TikTokUser = TikTokBox.Text.Trim();
            s.TikTokUseFinity = TikFinityCheck.IsChecked == true;
            if (s.TikTokSignKey != TikTokKeyBox.Password.Trim()) s.TikTokSignKey = TikTokKeyBox.Password.Trim();
            s.TrackerDock = _trackerDocked;
            if (_trackerDocked && TrackerRow.ActualHeight >= 60) s.TrackerDockHeight = TrackerRow.ActualHeight;
            SettingsService.SaveChat(s);
        }

        // ---- randomizer tracker dock ----

        private bool _trackerDocked;
        private double _trackerHeight = 240;

        /// <summary>
        /// Show or hide the tracker under the chat. Hiding leaves the row at zero height so
        /// the chat gets the space back; the height the streamer dragged it to is remembered.
        /// </summary>
        public void ShowTrackerDock(bool show) => ShowTrackerDock(show, save: true);

        private void ShowTrackerDock(bool show, bool save)
        {
            if (show && TrackerWindow.Current is { } popped)
            {
                // It's living in its own window — bring that forward instead of having two.
                popped.Activate();
                return;
            }

            if (!show && _trackerDocked && TrackerRow.ActualHeight >= 60)
                _trackerHeight = TrackerRow.ActualHeight;   // remember where they left it

            _trackerDocked = show;
            TrackerRow.Height = show ? new GridLength(_trackerHeight) : new GridLength(0);
            TrackerDock.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
            TrackerSplitter.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
            TrackerButton.Foreground = show
                ? new SolidColorBrush(Color.FromRgb(0xd4, 0xa4, 0x37))
                : new SolidColorBrush(Color.FromRgb(0x7a, 0x90, 0x70));
            TrackerButton.ToolTip = show
                ? "Hide the randomizer tracker"
                : "Randomizer tracker — tick off key items and quests as you find them";
            if (show) TrackerDock.RefreshAll();
            if (save) SaveChat();
        }

        private void Tracker_Click(object sender, RoutedEventArgs e)
        {
            if (TrackerWindow.Current is { } popped) { popped.Activate(); return; }
            ShowTrackerDock(!_trackerDocked);
        }

        // The dock's ⬍ button: move the tracker out into its own window.
        private void PopOutTracker()
        {
            ShowTrackerDock(false);
            TrackerWindow.Open(Application.Current.MainWindow);
        }

        private void SsnGuide_Click(object sender, RoutedEventArgs e) =>
            new SsnGuideWindow { Owner = this }.ShowDialog();

        // ---- two-way chat (outgoing via Social Stream Ninja) ----

        /// <summary>
        /// Send an @mention reply through SSN if "Reply in chat" is enabled and SSN is
        /// connected. When <paramref name="platform"/> is a real platform name, the reply
        /// goes only to that chat so the others aren't spammed. Fire-and-forget.
        /// </summary>
        /// <summary>A line from the chaos timer, said in chat on the timer's thread.</summary>
        private void OnChaosSaid(string line) =>
            Dispatcher.BeginInvoke(() => { try { SendChatReply(line); } catch { } });

        public void SendChatReply(string text, string? platform = null)
        {
            if (string.IsNullOrWhiteSpace(text) || !CanReply(platform)) return;
            RememberSentLine(text);
            var to = ReplyTarget(platform);
            if (to == "kick" && KickUp) { _ = ReplyOnKickAsync(text); return; }
            if (_ssn.IsConnected) { _ = _ssn.SendChatAsync(text, to); return; }
            if (to == null && KickUp) _ = ReplyOnKickAsync(text);
            if (!_twitch.CanSend) return;
            text = TwitchChatConnector.OneLine(text);
            RememberSentLine(text);
            _ = ReplyOnTwitchAsync(text);
        }

        /// <summary>
        /// Why something someone asked for didn't happen (too few points, cooling down, refunded).
        /// Said in their chat, or on the overlay when we can't write there (YouTube and TikTok
        /// without SSN), so it never looks like nothing happened.
        /// </summary>
        private void Refuse(string text, string? platform)
        {
            if (CanReply(platform)) { SendChatReply(text, platform); return; }
            if (!_features.ReplyInChat) return;   // replies are switched off
            // One person hammering a command doesn't fill the screen.
            var now = DateTime.UtcNow;
            var who = platform + "|" + text.Split(' ')[0];
            foreach (var k in _refusedAt.Where(x => now - x.Value > RefuseGap).Select(x => x.Key).ToList()) _refusedAt.Remove(k);
            if (_refusedAt.TryAdd(who, now)) OverlayServer.Toast(text);
        }
        private readonly Dictionary<string, DateTime> _refusedAt = new();
        private static readonly TimeSpan RefuseGap = TimeSpan.FromSeconds(4);

        /// <summary>Kick is logged in and its chat is up, so replies can go straight there.</summary>
        private bool KickUp => KickAuthService.CanSend && _kick.IsLive;

        private static async System.Threading.Tasks.Task ReplyOnKickAsync(string text) =>
            await KickAuthService.SendAsync(text.Length > 500 ? text[..499] + "…" : text);     // how it went is in the connection log

        private async System.Threading.Tasks.Task ReplyOnTwitchAsync(string text)
        {
            if (await _twitch.SendMessageAsync(text)) ShowSent(text);
        }

        /// <summary>
        /// Automatic replies can reach this platform's chat (no platform: any chat). Without SSN
        /// they go out on Twitch and Kick only: every message sent to YouTube uses up a daily allowance that
        /// everyone using the app shares, so that's kept for what the streamer types.
        /// </summary>
        private bool CanReply(string? platform) => _features.ReplyInChat &&
            (_ssn.IsConnected || (_twitch.CanSend && ReplyTarget(platform) is null or "twitch") || (KickUp && ReplyTarget(platform) is null or "kick"));

        // Twitch doesn't send our own messages back, so what we send there is shown here. If SSN is
        // connected too, the duplicate filter drops its copy.
        private void ShowSent(string text)
        {
            if (TwitchAuthService.Current is not { } me) return;
            var m = new ChatMessage
            {
                Platform = "twitch", User = me.Login, At = DateTime.Now, Channel = NormChannel(TwitchBox.Text),
                PlatformId = "sent-" + Guid.NewGuid().ToString("N"),   // each one is its own message, even the same words twice
            };
            m.Segments.Add(ChatSegment.PlainText(text));
            OnMessage(m);
        }

        // The last few lines we sent to chat ourselves, normalized the way ChatKey normalizes
        // an incoming one. SSN relays our own replies back as incoming messages, and a reply
        // that trips a command (a redeem word, a sound alert, a clip link) would answer itself
        // forever. Small ring: a chatter who happens to repeat our exact wording within the
        // last 40 replies is simply not answered that once.
        private readonly HashSet<string> _sentLines = new();
        private readonly Queue<string> _sentOrder = new();

        private static string NormalizeLine(string? text) =>
            Regex.Replace(InvisibleChars.Replace(text ?? string.Empty, ""), @"\s+", " ")
                 .Trim().ToLowerInvariant();

        private void RememberSentLine(string text)
        {
            var key = NormalizeLine(text);
            if (key.Length == 0) return;
            if (_sentLines.Add(key)) _sentOrder.Enqueue(key);
            while (_sentOrder.Count > 40) _sentLines.Remove(_sentOrder.Dequeue());
        }

        private bool IsOwnEcho(string? text) => _sentLines.Contains(NormalizeLine(text));

        // Tavern Tales command words that get forwarded to the bot's /game bridge.
        private static readonly HashSet<string> GameCommands = new(StringComparer.OrdinalIgnoreCase)
        {
            "!play", "!link", "!confirm", "!create", "!char", "!sheet", "!me", "!skills",
            "!zones", "!classes", "!races", "!adventure", "!explore", "!hunt",
            "!attack", "!skill", "!cast", "!use", "!potion", "!flee", "!run",
            "!status", "!inv", "!inventory", "!bag", "!equip", "!rest",
            "!shop", "!store", "!buy", "!sell", "!boss", "!raid",
            "!leaderboard", "!rpg", "!tavern", "!deletechar", "!help", "!commands",
        };

        private static bool IsGameCommand(string cmd) => GameCommands.Contains(cmd.Trim());

        // The unified Tavern Tales prefix: every command is "tt <command>".
        private static bool IsTavernCommand(string cmd) => string.Equals(cmd?.Trim(), "tt", StringComparison.OrdinalIgnoreCase);

        // Recently-sent game replies — so when SSN echoes them back into chat, TTS skips them.
        private readonly HashSet<string> _recentGameReplies = new();
        private readonly Queue<string> _recentGameOrder = new();

        private void RememberGameReply(string full)
        {
            _recentGameReplies.Add(full);
            _recentGameOrder.Enqueue(full);
            while (_recentGameOrder.Count > 40) _recentGameReplies.Remove(_recentGameOrder.Dequeue());
        }

        // Send a chat game command to the bot and relay its one-line reply to the chatter.
        private async System.Threading.Tasks.Task ForwardGameCommand(ChatMessage m, string text)
        {
            var reply = await DiscordService.PlayGameAsync(
                _features.BotIngestUrl, _features.BotIngestToken,
                string.IsNullOrWhiteSpace(m.Platform) ? "chat" : m.Platform, m.User ?? string.Empty, text);
            if (!string.IsNullOrWhiteSpace(reply))
            {
                var full = $"@{m.User} {reply}";
                RememberGameReply(full);   // so TTS ignores it when it echoes back
                SendChatReply(full, m.Platform);
            }
        }

        // Links of the clips we posted to chat ourselves. They've gone to Discord already, so
        // seeing one come back in chat doesn't post it there again.
        private readonly List<string> _ownClips = new();

        private void OnClipMade(DateTime askedAt, string url, string? chatter) => Dispatcher.BeginInvoke(() =>
        {
            var slug = url.TrimEnd('/').Split('/')[^1];
            _ownClips.Add(slug);
            if (_ownClips.Count > 40) _ownClips.RemoveAt(0);
            SendChatReply(chatter == null ? $"🎬 New clip: {url}" : $"🎬 New clip from @{chatter}: {url}");
        });

        private async System.Threading.Tasks.Task ClipFromChat(ChatMessage m)
        {
            var why = await VoiceClipService.ClipForChatAsync(m.User ?? string.Empty);
            if (why != null) Refuse($"@{m.User} {why}", m.Platform);
        }

        // Post a clip to Discord (fire-and-forget). Prefers the companion bot's ingest
        // endpoint when configured; otherwise falls back to a plain channel webhook.
        private void PostClip(string user, string? url, string? note, string type) =>
            ClipSharing.Post(_features, user, url, note, type);

        // Map a message's platform to an SSN send target. Unknown/aggregate sources
        // ("social", "restream", empty) have no reliable SSN label -> send to all.
        private static string? ReplyTarget(string? platform)
        {
            var p = (platform ?? string.Empty).Trim().ToLowerInvariant();
            return p.Length == 0 || p == "social" || p == "restream" ? null : p;
        }

        private void AddSendTarget(string? platform)
        {
            platform = (platform ?? string.Empty).Trim().ToLowerInvariant();
            if (platform.Length == 0 || platform == "social") return;
            if (!_sendTargets.Contains(platform)) _sendTargets.Add(platform);
        }

        private string? SelectedSendTarget()
        {
            var t = SendTargetCombo.SelectedItem as string;
            return string.IsNullOrWhiteSpace(t) || t == AllChats ? null : t;
        }

        private void SendTarget_Changed(object sender, System.Windows.Controls.SelectionChangedEventArgs e)
        {
            // Selection is intentionally session-only (always defaults back to All chats).
        }

        private void SendBox_KeyDown(object sender, System.Windows.Input.KeyEventArgs e)
        {
            if (e.Key == System.Windows.Input.Key.Enter) { _ = SendMessageAsync(); e.Handled = true; }
        }

        private void Send_Click(object sender, RoutedEventArgs e) => _ = SendMessageAsync();

        private async System.Threading.Tasks.Task SendMessageAsync()
        {
            var text = SendBox.Text.Trim();
            if (text.Length == 0) return;

            var target = SelectedSendTarget();   // null = all of them
            var sent = new List<string>();
            var failed = new List<string>();
            SendBtn.IsEnabled = false;
            try
            {
                async System.Threading.Tasks.Task Twitch()
                {
                    var line = TwitchChatConnector.OneLine(text);
                    if (await _twitch.SendMessageAsync(line)) { sent.Add("Twitch"); ShowSent(line); }
                    else failed.Add("Twitch (it didn't go through)");
                }
                async System.Threading.Tasks.Task YouTube()
                {
                    var (ok, why) = await YouTubeAuthService.SendAsync(text);
                    if (ok) sent.Add("YouTube"); else failed.Add($"YouTube ({why})");
                }
                async System.Threading.Tasks.Task Kick()
                {
                    // Kick sends our own message back with the rest of the chat, so it isn't shown here.
                    var (ok, why) = await KickAuthService.SendAsync(text);
                    if (ok) sent.Add("Kick"); else failed.Add($"Kick ({why})");
                }

                if (target == "twitch" && _twitch.CanSend) await Twitch();
                else if (target == "youtube" && YouTubeAuthService.CanSend) await YouTube();
                else if (target == "kick" && KickAuthService.CanSend) await Kick();
                else if (_ssn.IsConnected)
                {
                    // SSN sends to every platform it has open; the message echoes back through its feed.
                    if (await _ssn.SendChatAsync(text, target)) sent.Add(target ?? "all chats");
                    else failed.Add("Social Stream Ninja (is it running with remote API control on?)");
                }
                else if (target == null)
                {
                    if (_twitch.CanSend) await Twitch();
                    if (YouTubeAuthService.CanSend && _youtube.IsConnected) await YouTube();
                    if (KickUp) await Kick();
                }

                if (sent.Count > 0) SendBox.Clear();
                SendNote(failed.Count > 0
                    ? "⚠ Not sent to " + string.Join(", ", failed) + (sent.Count > 0 ? ". Sent to " + string.Join(", ", sent) + "." : "")
                    : sent.Count > 0 ? "Sent to " + string.Join(", ", sent) + "."
                    : target != null ? $"⚠ Can't send to {target}: log in and connect above, or connect Social Stream Ninja."
                    : "⚠ To send, log in and connect Twitch, YouTube or Kick above, or connect Social Stream Ninja.");
            }
            finally { SendBtn.IsEnabled = true; }
        }

        // Shown by the send bar, which is there whether or not the connect bar is hidden.
        private void SendNote(string text)
        {
            SendNoteText.Text = text;
            SendNoteText.Visibility = Visibility.Visible;
            _sendNoteTimer ??= new DispatcherTimer(TimeSpan.FromSeconds(8), DispatcherPriority.Background, (_, _) =>
            {
                _sendNoteTimer!.Stop();
                SendNoteText.Visibility = Visibility.Collapsed;
            }, Dispatcher);
            _sendNoteTimer.Stop();
            _sendNoteTimer.Start();
        }
        private DispatcherTimer? _sendNoteTimer;

        /// <summary>Connect every source that has a saved value and isn't already connected.</summary>
        public void ConnectSaved()
        {
            if (!string.IsNullOrWhiteSpace(TwitchBox.Text) && !Wanted(TwitchBtn))
                Twitch_Click(this, new RoutedEventArgs());
            if (!string.IsNullOrWhiteSpace(SsnBox.Text) && !Wanted(SsnBtn))
                Ssn_Click(this, new RoutedEventArgs());
            if (!string.IsNullOrWhiteSpace(RestreamBox.Text) && !Wanted(RestreamBtn))
                Restream_Click(this, new RoutedEventArgs());
            if (YouTubeAuthService.CanSend && !Wanted(YouTubeBtn))
                YouTube_Click(this, new RoutedEventArgs());
            if (KickAuthService.CanSend && !Wanted(KickBtn))
                Kick_Click(this, new RoutedEventArgs());
            if ((TikFinityCheck.IsChecked == true || !string.IsNullOrWhiteSpace(TikTokBox.Text)) && !Wanted(TikTokBtn))
                TikTok_Click(this, new RoutedEventArgs());
        }

        // The button says what a click does. A source that lost its connection keeps trying to come
        // back, and "Disconnect" has to stop that too, not only a connection that's up.
        private static bool Wanted(System.Windows.Controls.Button b) => b.Content as string == "Disconnect";

        private async void Twitch_Click(object sender, RoutedEventArgs e)
        {
            if (Wanted(TwitchBtn)) { await _twitch.DisconnectAsync(); TwitchBtn.Content = "Connect"; }
            else { SaveChat(); if (TwitchBox.Text.Trim().Length > 0) TwitchBtn.Content = "Disconnect"; await _twitch.ConnectAsync(TwitchBox.Text); }
        }

        private async void Ssn_Click(object sender, RoutedEventArgs e)
        {
            if (Wanted(SsnBtn)) { await _ssn.DisconnectAsync(); SsnBtn.Content = "Connect"; }
            else { SaveChat(); if (SsnBox.Text.Trim().Length > 0) SsnBtn.Content = "Disconnect"; await _ssn.ConnectAsync(SsnBox.Text); }
        }

        private async void Restream_Click(object sender, RoutedEventArgs e)
        {
            if (Wanted(RestreamBtn)) { await _restream.DisconnectAsync(); RestreamBtn.Content = "Connect"; }
            else { SaveChat(); if (RestreamBox.Text.Trim().Length > 0) RestreamBtn.Content = "Disconnect"; await _restream.ConnectAsync(RestreamBox.Text); }
        }

        // ---- logging in ----

        private System.Threading.CancellationTokenSource? _twitchLogin, _youtubeLogin;
        private TwitchAuthService.DeviceCode? _twitchCode;
        private string _twitchAs = string.Empty;   // who Twitch chat was last connected as
        private bool _closed;

        /// <summary>Who Twitch chat can sign in as, or empty: nobody, or a sign-in that only allows clips.</summary>
        private static string TwitchChatLogin() =>
            TwitchAuthService.Current is { Lapsed: false, CanChat: true } who ? who.Login : string.Empty;

        /// <summary>Who that is and whether they can see follows: when it changes, chat connects again.</summary>
        private static string TwitchAs() =>
            TwitchChatLogin() + (TwitchAuthService.Current is { CanSeeFollows: true } ? "+" : "");

        private void ShowLogins()
        {
            // Docs pictures never show who's logged in.
            var twitch = _docsMode ? null : TwitchAuthService.Current;
            var youtube = _docsMode ? null : YouTubeAuthService.Current;

            bool twitchIn = twitch is { Lapsed: false, CanChat: true };
            // A log in from before follow alerts can't see follows: logging in again adds that.
            TwitchLoginBtn.Content = !twitchIn ? "Log in" : twitch!.CanSeeFollows ? "Log out" : "Log in again";
            TwitchLoginBtn.ToolTip = twitchIn && !twitch!.CanSeeFollows
                ? "Follow alerts need one more permission from Twitch. Log in again to allow it; everything else keeps working until you do"
                : "Log in with Twitch to send messages and replies from this window, make clips, and get follow alerts";
            TwitchLoginBtn.IsEnabled = _twitchLogin == null;
            if (!Wanted(TwitchBtn))
                TwitchStatus.Text = twitchIn ? $"Twitch — logged in as {twitch!.Login}"
                    : twitch is { Lapsed: true } ? $"⚠ Your Twitch log in as {twitch.Login} ran out. Log in again to send"
                    : twitch != null ? "Twitch — logged in for clips only. Log in again to send"
                    : "Twitch — channel name to read, log in to send";

            // Without the relay's address in the build there's nothing to log in to.
            KickRow.Visibility = KickAuthService.Available ? Visibility.Visible : Visibility.Collapsed;
            var kick = _docsMode ? null : KickAuthService.Current;
            bool kickIn = kick is { Lapsed: false };
            KickLoginBtn.Content = _kickLogin != null ? "Cancel" : kickIn ? "Log out" : "Log in";
            KickBtn.Visibility = kickIn || Wanted(KickBtn) ? Visibility.Visible : Visibility.Collapsed;
            if (!Wanted(KickBtn))
                KickStatus.Text = kickIn ? $"Kick — {kick!.Name}"
                    : kick != null ? $"⚠ Your Kick log in ({kick.Name}) ran out. Log in again"
                    : "Kick — not logged in";
            if (kickIn && KickAuthService.Available) AddSendTarget("kick");

            bool youtubeIn = youtube is { Lapsed: false };
            YouTubeLoginBtn.Content = _youtubeLogin != null ? "Cancel" : youtubeIn ? "Log out" : "Log in";
            YouTubeBtn.Visibility = youtubeIn || Wanted(YouTubeBtn) ? Visibility.Visible : Visibility.Collapsed;
            if (!Wanted(YouTubeBtn))
                YouTubeStatus.Text = youtubeIn ? $"YouTube — {youtube!.Title}"
                    : youtube != null ? $"⚠ Your YouTube log in ({youtube.Title}) ran out. Log in again"
                    : "YouTube — not logged in";

            if (twitchIn) AddSendTarget("twitch");
            if (youtubeIn) AddSendTarget("youtube");
        }

        // Raised by this window and by Voice Clips, which shares the log in.
        private void OnTwitchLoginChanged() => Dispatcher.BeginInvoke(async () =>
        {
            if (_closed) return;
            var now = TwitchChatLogin();
            var asWhom = TwitchAs();
            bool changed = !string.Equals(asWhom, _twitchAs, StringComparison.OrdinalIgnoreCase);
            _twitchAs = asWhom;
            if (now.Length > 0 && TwitchBox.Text.Trim().Length == 0) { TwitchBox.Text = now; SaveChat(); }
            ShowLogins();
            // Connect again as whoever it is now (or as nobody).
            if (changed && Wanted(TwitchBtn)) await _twitch.ConnectAsync(TwitchBox.Text);
        });

        private void OnYouTubeLoginChanged() => Dispatcher.BeginInvoke(ShowLogins);

        /// <summary>Start logging in to Twitch, with the code where it can be seen. Never logs anyone out.</summary>
        public void StartTwitchLogin()
        {
            if (!TwitchAuthService.NeedsNewLogin && TwitchAuthService.Current != null) return;
            if (_collapsed) Collapse_Click(this, new RoutedEventArgs());
            ConnectScroll.ScrollToTop();
            TwitchLogin_Click(this, new RoutedEventArgs());
        }

        private async void TwitchLogin_Click(object sender, RoutedEventArgs e)
        {
            if (_twitchLogin != null) return;
            if (TwitchChatLogin().Length > 0 && TwitchAuthService.Current is { CanSeeFollows: true }) { await TwitchAuthService.SignOutAsync(); return; }

            var cts = _twitchLogin = new System.Threading.CancellationTokenSource();
            string? problem = null;
            bool ok = false;
            TwitchLoginBtn.IsEnabled = false;
            _twitchCode = await TwitchAuthService.BeginAsync();
            if (_twitchCode == null) problem = "Couldn't reach Twitch. Check your internet connection and try again";
            else if (!_closed)
            {
                CodeText.Text = _twitchCode.UserCode;
                CodePanel.Visibility = Visibility.Visible;
                (ok, var why) = await TwitchAuthService.CompleteAsync(_twitchCode, cts.Token);
                if (!ok && !cts.IsCancellationRequested) problem = why;
            }
            _twitchLogin = null;
            _twitchCode = null;
            cts.Dispose();
            if (_closed) return;
            CodePanel.Visibility = Visibility.Collapsed;
            ShowLogins();
            if (problem != null) TwitchStatus.Text = "⚠ " + problem;
            else if (ok && !Wanted(TwitchBtn))
            {
                if (TwitchBox.Text.Trim().Length == 0) TwitchBox.Text = TwitchChatLogin();
                Twitch_Click(this, new RoutedEventArgs());
            }
        }

        private void OpenTwitch_Click(object sender, RoutedEventArgs e)
        {
            try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(TwitchAuthService.PageFor(_twitchCode)) { UseShellExecute = true }); } catch { }
        }

        private void CopyCode_Click(object sender, RoutedEventArgs e)
        {
            try { Clipboard.SetText(CodeText.Text); } catch { /* clipboard busy: the code is on screen */ }
        }

        private void CancelTwitchLogin_Click(object sender, RoutedEventArgs e) => _twitchLogin?.Cancel();

        private async void YouTubeLogin_Click(object sender, RoutedEventArgs e)
        {
            // While the browser is open, the button gives up waiting for it.
            if (_youtubeLogin != null) { _youtubeLogin.Cancel(); return; }
            if (YouTubeAuthService.CanSend)
            {
                await _youtube.DisconnectAsync();
                YouTubeBtn.Content = "Connect";
                YouTubeAuthService.SignOut();
                return;
            }
            var cts = _youtubeLogin = new System.Threading.CancellationTokenSource();
            YouTubeLoginBtn.Content = "Cancel";
            YouTubeStatus.Text = "Log in on the page in your browser…";
            var (ok, why) = await YouTubeAuthService.LoginAsync(cts.Token);
            bool cancelled = cts.IsCancellationRequested;
            _youtubeLogin = null;
            cts.Dispose();
            if (_closed) return;
            ShowLogins();
            if (ok) { if (!Wanted(YouTubeBtn)) YouTube_Click(this, new RoutedEventArgs()); }
            else if (!cancelled) YouTubeStatus.Text = "⚠ " + why;
        }

        private async void YouTube_Click(object sender, RoutedEventArgs e)
        {
            if (Wanted(YouTubeBtn)) { await _youtube.DisconnectAsync(); YouTubeBtn.Content = "Connect"; ShowLogins(); }
            else if (YouTubeAuthService.Current is { } who) { YouTubeBtn.Content = "Disconnect"; await _youtube.ConnectAsync(who.ChannelId); }
        }

        // ---- Kick ----

        private System.Threading.CancellationTokenSource? _kickLogin;

        // It ran out while the window is open: the button goes back to Connect with it.
        private void OnKickLoginChanged() => Dispatcher.BeginInvoke(() =>
        {
            if (_closed || _kickLogin != null) return;
            if (KickAuthService.Current is not { Lapsed: false }) KickBtn.Content = "Connect";
            ShowLogins();
        });

        private async void KickLogin_Click(object sender, RoutedEventArgs e)
        {
            // While the browser is open, the button gives up waiting for it.
            if (_kickLogin != null) { _kickLogin.Cancel(); return; }
            if (KickAuthService.CanSend)
            {
                await _kick.DisconnectAsync();
                KickBtn.Content = "Connect";
                KickAuthService.SignOut();
                return;
            }
            var cts = _kickLogin = new System.Threading.CancellationTokenSource();
            KickLoginBtn.Content = "Cancel";
            KickStatus.Text = "Log in on the page in your browser…";
            var (ok, why) = await KickAuthService.LoginAsync(cts.Token);
            bool cancelled = cts.IsCancellationRequested;
            _kickLogin = null;
            cts.Dispose();
            if (_closed) return;
            ShowLogins();
            if (ok) { if (!Wanted(KickBtn)) Kick_Click(this, new RoutedEventArgs()); }
            else if (!cancelled) KickStatus.Text = "⚠ " + why;
        }

        private async void Kick_Click(object sender, RoutedEventArgs e)
        {
            if (Wanted(KickBtn)) { await _kick.DisconnectAsync(); KickBtn.Content = "Connect"; ShowLogins(); }
            else if (KickAuthService.CanSend) { KickBtn.Content = "Disconnect"; await _kick.ConnectAsync(string.Empty); }
        }

        // ---- TikTok: a username, or the TikFinity app ----

        private async void TikTok_Click(object sender, RoutedEventArgs e)
        {
            if (Wanted(TikTokBtn))
            {
                TikTokBtn.Content = "Connect";
                await _tiktok.DisconnectAsync();
                await _tikfinity.DisconnectAsync();
                TikTokStatus.Text = "Disconnected";
                return;
            }
            SaveChat();
            if (TikFinityCheck.IsChecked == true)
            {
                TikTokBtn.Content = "Disconnect";
                await _tikfinity.ConnectAsync(string.Empty);
            }
            else
            {
                if (TikTokBox.Text.Trim().TrimStart('@').Length > 0) TikTokBtn.Content = "Disconnect";
                _tiktok.SignApiKey = TikTokKeyBox.Password.Trim();
                await _tiktok.ConnectAsync(TikTokBox.Text);
            }
        }

        private async void TikFinity_Click(object sender, RoutedEventArgs e)
        {
            SaveChat();
            ShowTikTokMode();
            if (!Wanted(TikTokBtn)) return;
            // Switch over what's connected.
            await _tiktok.DisconnectAsync();
            await _tikfinity.DisconnectAsync();
            TikTokBtn.Content = "Connect";
            TikTok_Click(this, new RoutedEventArgs());
        }

        private void ShowTikTokMode()
        {
            bool finity = TikFinityCheck.IsChecked == true;
            TikTokBox.IsEnabled = !finity;
            TikTokKeyBox.Visibility = !finity && TikTokKeyBox.Password.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
            TikTokKeyLink.IsEnabled = !finity;
            if (!Wanted(TikTokBtn))
                TikTokStatus.Text = finity ? "TikTok — through the TikFinity app." : "TikTok — @username.";
        }

        private void TikTokKey_Click(object sender, RoutedEventArgs e)
        {
            if (TikTokKeyBox.Visibility != Visibility.Visible) { TikTokKeyBox.Visibility = Visibility.Visible; return; }
            try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("https://www.eulerstream.com") { UseShellExecute = true }); } catch { }
        }

        private void Pin_Click(object sender, RoutedEventArgs e)
        {
            _pinned = !_pinned;
            Topmost = _pinned;
            PinButton.Foreground = _pinned
                ? new SolidColorBrush(Color.FromRgb(0xd4, 0xa4, 0x37))
                : new SolidColorBrush(Color.FromRgb(0x7a, 0x90, 0x70));
            PinButton.ToolTip = _pinned ? "Unpin" : "Pin on top";
        }

        private void Collapse_Click(object sender, RoutedEventArgs e)
        {
            _collapsed = !_collapsed;
            ConnectPanel.Visibility = _collapsed ? Visibility.Collapsed : Visibility.Visible;
            CollapseButton.Content = _collapsed ? "▼" : "▲"; // ▼ / ▲
            CollapseButton.ToolTip = _collapsed ? "Show the connect bar" : "Hide the connect bar (clean chat box)";
        }

        private void Close_Click(object sender, RoutedEventArgs e) => Close();

        protected override void OnClosed(EventArgs e)
        {
            if (ReferenceEquals(Current, this)) Current = null;
            SaveChat();
            _closed = true;
            TwitchAuthService.Changed -= OnTwitchLoginChanged;
            YouTubeAuthService.Changed -= OnYouTubeLoginChanged;
            KickAuthService.Changed -= OnKickLoginChanged;
            _twitchLogin?.Cancel();
            _youtubeLogin?.Cancel();
            _kickLogin?.Cancel();
            _sendNoteTimer?.Stop();
            TrackerService.Flush();   // a tick made in the last half-second still counts
            _chattersTimer?.Stop();
            PointsService.Save();
            LevelService.Save(now: true);
            _overlayTimer.Stop();
            OverlayService.ClearChatHtml();
            AlertQueue.SpeechBusy = null;      // this window owned the voice the queue asks about
            AlertQueue.HoldSpeech = null;
            GameChaosService.Say -= OnChaosSaid;
            VoiceClipService.ClipMade -= OnClipMade;
            AlertQueue.Clear();
            _tts.Dispose();
            _sound.Dispose();
            _twitch.Dispose();
            _kick.Dispose();
            _ssn.Dispose();
            _restream.Dispose();
            _youtube.Dispose();
            _tiktok.Dispose();
            _tikfinity.Dispose();
            base.OnClosed(e);
        }

        public class ChatRow
        {
            public string Symbol { get; set; } = string.Empty;
            public Brush SymbolBrush { get; set; } = Brushes.Gray;
            public string User { get; set; } = string.Empty;
            public List<ChatSegment> Segments { get; set; } = new();
            public List<ChatBadge> Badges { get; set; } = new();
            public Brush UserBrush { get; set; } = Brushes.White;
            public Brush AvatarBrush { get; set; } = Brushes.Gray;
            public string Initial { get; set; } = string.Empty;
            /// <summary>The row's words with emotes flattened to their names — what "Copy message" puts
            /// on the clipboard.</summary>
            public string PlainText => string.Concat(Segments.Select(s => s.Text)).Trim();
            public Brush RowBrush { get; set; } = Brushes.Transparent;
            public Brush BoxBrush { get; set; } = Brushes.DarkOliveGreen;
            /// <summary>Dimmed for a line from another streamer's channel.</summary>
            public double Opacity { get; set; } = 1.0;
            /// <summary>The message this row shows — kept so the chat can be saved across an update restart.</summary>
            public ChatMessage? Source { get; set; }
        }
    }
}
