using System;
using System.Threading;
using System.Threading.Tasks;
using GameTracker.Models;
using GameTracker.Services.Chat;
using NAudio.Wave;
using NAudio.Wave.SampleProviders;

namespace GameTracker.Services
{
    /// <summary>
    /// The voice command: the streamer says the phrase, Twitch makes a clip, and it's shared and
    /// counted like a chat !clip. The mic is only open while the command is switched on, or while
    /// its window is testing the phrase (a test never makes a clip).
    /// </summary>
    public static class VoiceClipService
    {
        /// <summary>Something was said while testing: what was heard, how sure (0–1), and whether it would have clipped.</summary>
        public static event Action<string, double, bool>? TestHeard;

        /// <summary>News for the streamer, on any thread.</summary>
        public static event Action<string>? Said;

        /// <summary>A clip was made: when it was asked for, the link, and the chatter who asked
        /// (null = the streamer's voice).</summary>
        public static event Action<DateTime, string, string?>? ClipMade;

        /// <summary>The listening state changed, on any thread.</summary>
        public static event Action? StateChanged;

        // Replaced in tests, so nothing reaches Twitch, the mic or the speakers.
        internal static Func<Task<ClipResult>> MakeClip = TwitchClipService.CreateAsync;
        internal static Action<bool> Chime = PlayChime;
        internal static Func<DateTime> Now = () => DateTime.UtcNow;

        private static readonly TimeSpan AfterFailure = TimeSpan.FromSeconds(5);
        private static readonly object Gate = new();
        private static VoiceClipListener _listener = Wire(new VoiceClipListener());
        private static VoiceClipSettings _settings = new();
        private static bool _testing, _busy;
        private static DateTime _quietUntil = DateTime.MinValue;
        private static Timer? _signInCheck;

        public static ListenState State => _listener.State;
        public static string StateDetail => _listener.Detail;
        public static double TakePeak() => _listener.TakePeak();
        public static string LastNews { get; private set; } = string.Empty;

        private static VoiceClipListener Wire(VoiceClipListener l)
        {
            l.HeardSomething += OnHeard;
            l.StateChanged += () => StateChanged?.Invoke();
            return l;
        }

        internal static void UseListener(VoiceClipListener l) { _listener.StopAndWait(3000); _listener = Wire(l); }

        /// <summary>Follow the saved settings: listen if the command is on. Returns at once.</summary>
        public static void Start() => Apply(SettingsService.LoadVoiceClips());

        public static void Apply(VoiceClipSettings s)
        {
            lock (Gate) _settings = s;
            Listen();
            lock (Gate)
            {
                if (s.Enabled)
                    _signInCheck ??= new Timer(_ => _ = TwitchAuthService.CheckAsync(), null, TimeSpan.FromSeconds(5), TimeSpan.FromHours(1));
                else { _signInCheck?.Dispose(); _signInCheck = null; }
            }
        }

        /// <summary>While testing, the phrase is reported to the window instead of making a clip.</summary>
        public static void SetTesting(bool on)
        {
            lock (Gate) _testing = on;
            Listen();
        }

        /// <summary>The app is closing: let the mic go.</summary>
        public static void Stop()
        {
            lock (Gate) { _testing = false; _settings = new VoiceClipSettings(); _signInCheck?.Dispose(); _signInCheck = null; }
            _listener.StopAndWait(2000);
        }

        private static void Listen()
        {
            lock (Gate)
            {
                var phrase = VoicePhrase.Clean(_settings.Phrase);
                _listener.Set((_settings.Enabled || _testing) && phrase.Length > 0
                    ? new VoiceClipListener.Config(phrase, _settings.InputDevice ?? string.Empty) : null);
            }
        }

        private static void OnHeard(VoiceClipListener.Heard h)
        {
            VoiceClipSettings s; bool testing;
            lock (Gate) { s = _settings; testing = _testing; }
            bool match = VoicePhrase.IsCommand(h.Text, h.Confidence, h.AsPhrase, s.Phrase, s.Strictness);
            if (match && OwnSpeech.IsSaying(s.Phrase)) match = false;   // our own voice reading chat
            if (testing) { TestHeard?.Invoke(h.Text, h.Confidence, match); return; }
            if (match && s.Enabled) _ = TriggerAsync(s);
        }

        /// <summary>
        /// A chatter typed !clipit or !clipthat: the same clip as the voice command, sharing its wait
        /// between clips. Works whether or not the voice command is on, once Twitch is signed in.
        /// Returns what to tell the chatter when there's no clip, or null when there is one
        /// (<see cref="ClipMade"/> carries the link).
        /// </summary>
        public static async Task<string?> ClipForChatAsync(string user)
        {
            VoiceClipSettings s;
            lock (Gate) s = _settings;
            var (result, wait) = await TriggerAsync(s, user).ConfigureAwait(false);
            return result == null ? wait : result.Ok ? null : result.ChatMessage;
        }

        internal static async Task<(ClipResult? Result, string? Wait)> TriggerAsync(VoiceClipSettings s, string? chatter = null)
        {
            var saidAt = DateTime.Now;
            string? wait = null;
            lock (Gate)
            {
                if (_busy) wait = "Still making the last clip.";
                else if (Now() < _quietUntil)
                    wait = $"Just clipped: ready again in {Math.Ceiling((_quietUntil - Now()).TotalSeconds):0}s.";
                else _busy = true;
            }
            if (wait != null) { if (chatter == null) Tell(wait); return (null, wait); }

            ClipResult result;
            try
            {
                Tell(chatter == null ? "Heard you! Making a clip…" : $"{chatter} asked for a clip. Making it…");
                result = await MakeClip().ConfigureAwait(false);
            }
            catch { result = new(ClipOutcome.Unreachable); }
            lock (Gate)
            {
                _busy = false;
                _quietUntil = Now() + (result.Ok ? TimeSpan.FromSeconds(Math.Clamp(s.CooldownSeconds, 5, 300)) : AfterFailure);
            }
            if (result.Ok) Share(saidAt, result.Url, chatter);
            Tell(result.Message);
            if (s.Sounds && chatter == null) try { Chime(result.Ok); } catch { /* no speakers */ }
            return (result, null);
        }

        // The same as a chat !clip, plus the link: Discord, the stream stats, the overlay, the recap.
        private static void Share(DateTime saidAt, string url, string? chatter)
        {
            try
            {
                var user = chatter ?? TwitchAuthService.Current?.Login ?? string.Empty;
                var features = SettingsService.LoadChatFeatures();
                if (features.PostClips) ClipSharing.Post(features, user, url, null, "clip");
                StreamStatsService.CountClip();
                OverlayServer.Toast("🎬 Clip made!", confetti: false);
                OverlayServer.PushActivity("clip", user, $"{user} clipped it 🎬", "twitch");
            }
            catch { /* the clip itself is safe on Twitch */ }
            ClipMade?.Invoke(saidAt, url, chatter);
        }

        private static void Tell(string news) { LastNews = news; Said?.Invoke(news); }

        // Two short notes up for a clip, one low one for a problem.
        private static void PlayChime(bool ok)
        {
            static ISampleProvider Note(double hz, int ms) =>
                new SignalGenerator(44100, 1) { Gain = 0.12, Frequency = hz, Type = SignalGeneratorType.Sin }.Take(TimeSpan.FromMilliseconds(ms));
            var sound = ok ? Note(880, 90).FollowedBy(Note(1320, 140)) : Note(220, 260);
            var output = new WasapiOut(NAudio.CoreAudioApi.AudioClientShareMode.Shared, 100);
            output.PlaybackStopped += (_, _) => output.Dispose();
            try { output.Init(sound); output.Play(); }
            catch { output.Dispose(); throw; }
        }
    }
}
