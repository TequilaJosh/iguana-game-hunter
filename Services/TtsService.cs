using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using NAudio.CoreAudioApi;
using NAudio.Wave;
using NAudio.Wave.SampleProviders;
using Windows.Media.SpeechSynthesis;

namespace GameTracker.Services
{
    /// <summary>A "funny voice" = a base engine voice + an effect (pitch/rate + audio DSP).</summary>
    public sealed class VoiceProfile
    {
        public string Label { get; set; } = string.Empty;   // e.g. "David (robot)"
        public string Voice { get; set; } = string.Empty;   // OneCore voice display name
        public string Effect { get; set; } = "normal";      // effect key
    }

    /// <summary>
    /// Text-to-speech via the Windows OneCore engine, with offline "funny voice" effects
    /// (chipmunk/deep/robot/ghost/alien/demon) layered on with NAudio. Utterances play one
    /// at a time; on floods, extra messages are dropped.
    /// </summary>
    public sealed class TtsService : IDisposable
    {
        private readonly SpeechSynthesizer _synth = new();
        private readonly Queue<Item> _q = new();
        private readonly object _gate = new();
        private bool _speaking;
        private IWavePlayer? _out;
        private List<IDisposable>? _parts;   // readers/streams for the current utterance
        private int _turn;                   // counts lines (and stops), so an old one can't touch the new one's sound
        private bool _disposed;

        // Lines that may wait to be read. Ten is the floor in every case: five dropped too much
        // of a busy chat, and a backlog is only ever a few seconds of reading.
        public int MaxBacklog { get; set; } = 10;

        // While an alert has the stage the voice is holding, so chat stacks up behind it. Those
        // lines aren't being read slowly — they're waiting on a video — so the queue is allowed
        // to run this much deeper for that stretch, instead of throwing the room away. Back to
        // the normal backlog the moment it's talking again.
        private const int HeldBacklogFactor = 2;

        // Read under _gate: the cap that applies right now.
        private int BacklogLimit =>
            DateTime.UtcNow < _holdUntilUtc ? MaxBacklog * HeldBacklogFactor : MaxBacklog;

        /// <summary>True while a line is being read or waiting to be read. The alert queue asks,
        /// so a redeem never starts on top of the voice.</summary>
        public bool IsBusy { get { lock (_gate) return _speaking || _q.Count > 0; } }

        // A redeem is playing until this moment: queued lines wait rather than being read under
        // a video's soundtrack. They aren't dropped, just held.
        private DateTime _holdUntilUtc = DateTime.MinValue;
        private bool _holdPumpQueued;

        /// <summary>Hold the voice for <paramref name="span"/> — an alert has the stage. Extends an
        /// existing hold, never shortens it.</summary>
        public void HoldFor(TimeSpan span)
        {
            if (span <= TimeSpan.Zero) return;
            var until = DateTime.UtcNow + span;
            lock (_gate) if (until > _holdUntilUtc) _holdUntilUtc = until;
        }

        // Playback target: "" = system default output. Resolved device is cached.
        public string OutputDevice { get; set; } = "";
        private MMDevice? _outDev;
        private string _outDevName = "\0";   // sentinel so the first resolve always runs

        public static List<string> OutputDevices()
        {
            try
            {
                return AudioDevices.Names(DataFlow.Render);
            }
            catch { return new List<string>(); }
        }

        // Pick the output player: WASAPI to a named device (resampled to the device's mix
        // format by NAudio in shared mode), or the default WaveOut when none is chosen.
        private IWavePlayer BuildOutput()
        {
            var name = OutputDevice ?? string.Empty;
            // Not found last time: look again, it may have been plugged in since.
            if (name != _outDevName || (_outDev == null && name.Length > 0))
            {
                try { _outDev?.Dispose(); } catch { }
                _outDev = null;
                _outDevName = name;
                if (name.Length > 0)
                {
                    try { _outDev = AudioDevices.Named(DataFlow.Render, name); }
                    catch { _outDev = null; }
                }
            }
            if (_outDev != null)
            {
                try { return new WasapiOut(_outDev, AudioClientShareMode.Shared, true, 120); }
                catch { /* device busy/unsupported — fall back */ }
            }
            return new WaveOutEvent();
        }

        // ── Bad-word filter ─────────────────────────────────────────────────
        // When on, listed words are replaced with a chicken "bawk" in the spoken
        // audio. A built-in profanity list always applies; the streamer adds extras.
        public bool BleepBadWords { get; set; } = true;

        // The exact tokens to bleep, taken from the streamer's editable word list
        // (seeded from Models.BadWordDefaults). Whole-word, case-insensitive matching
        // avoids false positives like "spices" from a "spic" entry.
        private readonly HashSet<string> _bleep = new(StringComparer.OrdinalIgnoreCase);
        private static readonly Regex WordRx = new(@"[A-Za-z']+", RegexOptions.Compiled);
        private static readonly Regex SplitRx = new(@"([A-Za-z']+)", RegexOptions.Compiled);

        /// <summary>Rebuild the bleep set from the streamer's (seeded, editable) word list.</summary>
        public void SetBadWords(IEnumerable<string>? words)
        {
            var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            if (words != null)
                foreach (var w in words)
                {
                    var b = LettersOnly(w).ToLowerInvariant();
                    if (b.Length >= 2) set.Add(b);
                }
            lock (_gate) { _bleep.Clear(); foreach (var w in set) _bleep.Add(w); }
        }

        private bool HasBadWords { get { lock (_gate) return _bleep.Count > 0; } }

        private static string LettersOnly(string s) =>
            new string(s.Where(char.IsLetter).ToArray());

        // Break text into ordered parts, flagging which are bad words to bleep.
        private List<(bool beep, string text)> Segment(string text)
        {
            var parts = new List<(bool, string)>();
            var buf = new StringBuilder();
            foreach (var piece in SplitRx.Split(text))
            {
                if (string.IsNullOrEmpty(piece)) continue;
                bool isWord = WordRx.IsMatch(piece) && piece.All(c => char.IsLetter(c) || c == '\'');
                bool bad;
                lock (_gate) bad = isWord && _bleep.Contains(LettersOnly(piece));
                if (bad)
                {
                    if (buf.Length > 0) { parts.Add((false, buf.ToString())); buf.Clear(); }
                    parts.Add((true, piece));
                }
                else buf.Append(piece);
            }
            if (buf.Length > 0) parts.Add((false, buf.ToString()));
            return parts;
        }

        // Build a combined provider: clean speech segments with a beep tone over each bad word.
        private async Task<ISampleProvider> BuildBleepedAsync(List<(bool beep, string text)> parts, List<IDisposable> mine)
        {
            var built = new ISampleProvider?[parts.Count];
            WaveFormat? fmt = null;
            for (int i = 0; i < parts.Count; i++)
            {
                if (parts[i].beep) continue;
                var stream = (await _synth.SynthesizeTextToStreamAsync(parts[i].text)).AsStreamForRead();
                var reader = new WaveFileReader(stream);
                mine.Add(reader); mine.Add(stream);
                var sp = reader.ToSampleProvider();
                fmt ??= sp.WaveFormat;
                built[i] = sp;
            }
            int sr = fmt?.SampleRate ?? 22050;
            int ch = fmt?.Channels ?? 1;
            for (int i = 0; i < parts.Count; i++)
                if (parts[i].beep) built[i] = MakeCensor(sr, ch, parts[i].text.Length);

            return new ConcatenatingSampleProvider(built.Where(x => x != null).Select(x => x!).ToList());
        }

        // The bundled chicken "bawk" clip, decoded once to mono float at its native rate.
        private static float[]? _chicken;
        private static int _chickenSr;
        private static readonly object _chickenLock = new();

        private static void EnsureChicken()
        {
            if (_chicken != null) return;
            lock (_chickenLock)
            {
                if (_chicken != null) return;
                try
                {
                    var asm = typeof(TtsService).Assembly;
                    using var s = asm.GetManifestResourceStream("GameTracker.Assets.chicken.wav")
                                  ?? throw new FileNotFoundException("chicken.wav resource missing");
                    using var reader = new WaveFileReader(s);
                    ISampleProvider sp = reader.ToSampleProvider();
                    if (sp.WaveFormat.Channels == 2) sp = new StereoToMonoSampleProvider(sp);
                    _chickenSr = sp.WaveFormat.SampleRate;
                    var all = new List<float>(1 << 16);
                    var tmp = new float[4096];
                    int n;
                    while ((n = sp.Read(tmp, 0, tmp.Length)) > 0)
                        for (int i = 0; i < n; i++) all.Add(tmp[i]);
                    _chicken = all.ToArray();
                }
                catch { _chicken = Array.Empty<float>(); }
            }
        }

        // Censor sound: the bundled chicken "bawk" resampled to the speech format, padded
        // with a little silence. Falls back to a synth squawk if the clip won't load.
        private static ISampleProvider MakeCensor(int sampleRate, int channels, int wordLen)
        {
            EnsureChicken();
            ISampleProvider clip;
            if (_chicken != null && _chicken.Length > 0)
            {
                clip = new ClipSampleProvider(_chicken, _chickenSr);
                if (_chickenSr != sampleRate) clip = new WdlResamplingSampleProvider(clip, sampleRate);
            }
            else
            {
                clip = new ChickenSquawkProvider(sampleRate, 1, 0.5, wordLen);
            }
            if (channels == 2) clip = new MonoToStereoSampleProvider(clip);
            return new OffsetSampleProvider(clip)
            {
                DelayBy = TimeSpan.FromMilliseconds(30),
                LeadOut = TimeSpan.FromMilliseconds(30),
            };
        }

        private readonly record struct Item(string Text, string Voice, string Effect, int Rate, int Volume,
                                            Models.MorphPreset? Morph = null);

        // The effect palette. Pitch/Rate feed the engine; Dsp is applied to the audio.
        // Pool = included in the shipped defaults (voice picker + per-chatter random pool).
        // Echo-based effects stay defined — saved custom voices and existing per-chatter
        // assignments keep working, and the Voice Lab still offers them deliberately —
        // but they're no longer handed out by default.
        public sealed record Effect(string Key, string Label, double Pitch, double Rate, string Dsp,
                                    bool Pool = true);

        public static readonly Effect[] Effects =
        {
            new("normal",   "",         1.00, 1.00, "none"),
            new("deep",     "deep",     0.80, 0.95, "none"),
            new("high",     "high",     1.30, 1.05, "none"),
            new("chipmunk", "chipmunk", 1.75, 1.35, "none"),
            new("robot",    "robot",    1.00, 1.00, "robot"),
            new("ghost",    "ghost",    0.90, 0.95, "echo", Pool: false),
            new("alien",    "alien",    1.15, 1.00, "tremolo"),
            new("demon",    "demon",    0.50, 0.85, "echo", Pool: false),
            // NWaves-powered extras (shared with the streamer voice-morph engine)
            new("whisper",  "whisper",  1.00, 0.95, "nw:whisper"),
            new("gremlin",  "gremlin",  1.45, 1.10, "nw:distortion"),
            new("underwater","underwater",0.95, 0.95, "nw:autowah"),
            new("wobbly",   "wobbly",   1.00, 1.00, "nw:flanger"),
            new("haunted",  "haunted",  0.75, 0.90, "nw:vibrato"),
            // "Voice of God" family — deep + reverberant space, big cathedral, ethereal choir.
            new("yhwh",     "yhwh",     0.89, 0.95, "nw:yhwh",      Pool: false),
            new("cathedral","cathedral",0.82, 0.95, "nw:cathedral", Pool: false),
            new("angelic",  "angelic",  1.15, 1.02, "nw:angelic",   Pool: false),
            new("skeletor", "skeletor", 1.41, 1.00, "nw:skeletor",  Pool: false),
        };

        private static Effect Find(string? key) =>
            Effects.FirstOrDefault(e => e.Key == key) ?? Effects[0];

        // Voices to hide from the picker (odd/unwanted OneCore entries).
        private static readonly string[] Blocked = { "Jakub", "Helle" };

        public static List<string> InstalledVoices()
        {
            try
            {
                return SpeechSynthesizer.AllVoices
                    .Select(v => v.DisplayName)
                    .Where(name => !Blocked.Any(b => name.Contains(b, StringComparison.OrdinalIgnoreCase)))
                    .ToList();
            }
            catch { return new List<string>(); }
        }

        public static List<VoiceProfile> BuildProfiles()
        {
            var list = new List<VoiceProfile>();
            foreach (var v in InstalledVoices())
            {
                var shortName = v.Replace("Microsoft ", "").Trim();
                foreach (var e in Effects.Where(x => x.Pool))
                    list.Add(new VoiceProfile
                    {
                        Voice = v,
                        Effect = e.Key,
                        Label = e.Label.Length == 0 ? shortName : $"{shortName} ({e.Label})",
                    });
            }
            return list;
        }

        /// <summary>The user's custom voices first, then the full built-in palette.</summary>
        public static List<VoiceProfile> AllProfiles(IEnumerable<Models.CustomVoice>? custom)
        {
            var list = new List<VoiceProfile>();
            if (custom != null)
                foreach (var c in custom)
                    if (!string.IsNullOrWhiteSpace(c.Name) && !string.IsNullOrWhiteSpace(c.Voice))
                        list.Add(new VoiceProfile { Label = "★ " + c.Name, Voice = c.Voice, Effect = c.Effect });
            list.AddRange(BuildProfiles());
            return list;
        }

        public void Speak(string text, string? voice, string? effect, int rate, int volume)
        {
            if (string.IsNullOrWhiteSpace(text)) return;
            lock (_gate)
            {
                if (_q.Count >= BacklogLimit) return;
                _q.Enqueue(new Item(text, voice ?? string.Empty, effect ?? "normal", rate, volume));
            }
            Pump();
        }

        /// <summary>Speak a line through a live voice-morph preset's exact modulation (pitch +
        /// mixer effects) — lets the Voice Morph window test a modulation without using the mic.</summary>
        public void SpeakMorphTest(string text, string? voice, Models.MorphPreset morph, int volume = 100)
        {
            if (string.IsNullOrWhiteSpace(text)) return;
            lock (_gate)
            {
                if (_q.Count >= BacklogLimit) return;
                _q.Enqueue(new Item(text, voice ?? string.Empty, "normal", 0, volume, morph));
            }
            Pump();
        }

        private async void Pump()
        {
            Item it;
            int turn;
            lock (_gate)
            {
                if (_disposed || _speaking || _q.Count == 0) return;

                // An alert is playing: wait it out rather than read chat under it, then pump again.
                var wait = _holdUntilUtc - DateTime.UtcNow;
                if (wait > TimeSpan.Zero)
                {
                    if (_holdPumpQueued) return;
                    _holdPumpQueued = true;
                    _ = Task.Delay(wait + TimeSpan.FromMilliseconds(60)).ContinueWith(_ =>
                    {
                        lock (_gate) _holdPumpQueued = false;
                        Pump();
                    });
                    return;
                }

                it = _q.Dequeue();
                _speaking = true;
                turn = ++_turn;
            }
            var mine = new List<IDisposable>();   // this line's own sound, let go when it ends
            IWavePlayer? output = null;
            try
            {
                var sp = await RenderAsync(it, mine);

                // Stopped while Windows was still making the sound: say nothing.
                lock (_gate) if (turn != _turn) { Release(null, mine); return; }

                var player = output = BuildOutput();
                player.PlaybackStopped += (_, e) => Finish(turn, player, mine, e.Exception != null);
                player.Init(sp);
                lock (_gate)
                {
                    if (turn != _turn) { Release(player, mine); return; }
                    _out = player;
                    _parts = mine;
                    OwnSpeech.Began(this, it.Text);
                }
                player.Play();
            }
            catch { Finish(turn, output, mine, failed: true); }
        }

        // A line is over (or couldn't be read): let go of its sound, and on to the next one. After
        // Stop another line may already be talking; then only this one's own things are touched.
        private void Finish(int turn, IWavePlayer? player, List<IDisposable> mine, bool failed)
        {
            Release(player, mine);
            lock (_gate)
            {
                if (failed) _outDevName = "\0";   // the device may be gone: look it up again
                if (turn != _turn) return;
                _speaking = false;
                _out = null;
                _parts = null;
                OwnSpeech.Ended(this);
            }
            Pump();
        }

        private static void Release(IWavePlayer? player, List<IDisposable> mine)
        {
            try { player?.Dispose(); } catch { }
            foreach (var d in mine) { try { d.Dispose(); } catch { } }
        }

        /// <summary>The line as sound, in its voice and with its effect.</summary>
        private async Task<ISampleProvider> RenderAsync(Item it, List<IDisposable> mine)
        {
            var fx = Find(it.Effect);
            if (!string.IsNullOrEmpty(it.Voice))
            {
                var v = SpeechSynthesizer.AllVoices.FirstOrDefault(x => x.DisplayName == it.Voice);
                if (v != null) _synth.Voice = v;
            }
            bool morphMode = it.Morph != null;
            // In morph-test mode the modulation (incl. pitch) comes from the morph chain,
            // so synthesize a clean, neutral voice and let the filters do the work.
            _synth.Options.AudioPitch = morphMode ? 1.0 : Math.Clamp(fx.Pitch, 0.0, 2.0);
            _synth.Options.SpeakingRate = morphMode ? 1.0 : Math.Clamp(fx.Rate * (1.0 + it.Rate * 0.05), 0.5, 6.0);
            _synth.Options.AudioVolume = Math.Clamp(it.Volume, 0, 100) / 100.0;

            ISampleProvider sp;
            var parts = (!morphMode && BleepBadWords && HasBadWords) ? Segment(it.Text) : null;
            if (parts != null && parts.Any(p => p.beep))
            {
                sp = await BuildBleepedAsync(parts, mine);
            }
            else
            {
                var stream = (await _synth.SynthesizeTextToStreamAsync(it.Text)).AsStreamForRead();
                var reader = new WaveFileReader(stream);
                mine.Add(reader); mine.Add(stream);
                sp = reader.ToSampleProvider();
            }
            int sr = sp.WaveFormat.SampleRate;
            if (morphMode)
            {
                var filters = VoiceMorphService.BuildFilters(it.Morph!, sr);
                if (filters.Length > 0) sp = new NWavesProvider(sp, filters);
            }
            else
            sp = fx.Dsp switch
            {
                "robot" => new RingModProvider(sp),
                "echo" => new EchoProvider(sp),
                "tremolo" => new TremoloProvider(sp),
                "nw:whisper" => new NWavesProvider(sp, new NWaves.Effects.WhisperEffect(hopSize: 128, fftSize: 512)),
                "nw:distortion" => new NWavesProvider(sp,
                    new NWaves.Effects.DistortionEffect(NWaves.Effects.DistortionMode.SoftClipping, 18)),
                "nw:autowah" => new NWavesProvider(sp, new NWaves.Effects.AutowahEffect(sr)),
                "nw:flanger" => new NWavesProvider(sp, new NWaves.Effects.FlangerEffect(sr)),
                "nw:vibrato" => new NWavesProvider(sp, new NWaves.Effects.VibratoEffect(sr)),
                // Matches the YHWH mixer default: warm tone + light chorus, reverb and echo.
                "nw:yhwh" => new NWavesProvider(sp,
                    new WetDryFilter(new OnePoleLowpassFilter(sr, 1100f), 0.30f),
                    new WetDryFilter(new NWaves.Effects.ChorusEffect(sr, new[] { 0.6f, 1.1f }, new[] { 0.002f, 0.0025f }), 0.19f),
                    new WetDryFilter(new ReverbFilter(sr, roomSize: 0.90f, damp: 0.20f, wet: 0.90f), 0.10f),
                    new WetDryFilter(new NWaves.Effects.EchoEffect(sr, 0.28f, 0.40f), 0.10f)),
                "nw:cathedral" => new NWavesProvider(sp,
                    new ReverbFilter(sr, roomSize: 0.94f, damp: 0.15f, wet: 0.60f),
                    new NWaves.Effects.EchoEffect(sr, 0.35f, 0.35f)),
                "nw:angelic" => new NWavesProvider(sp,
                    new NWaves.Effects.ChorusEffect(sr, new[] { 0.8f, 1.2f, 1.6f }, new[] { 0.0025f, 0.003f, 0.0035f }),
                    new ReverbFilter(sr, roomSize: 0.85f, damp: 0.30f, wet: 0.50f)),
                // Skeletor — matches the mixer preset: heavy raspy grit + a strong wobble.
                "nw:skeletor" => new NWavesProvider(sp,
                    new WetDryFilter(new NWaves.Effects.DistortionEffect(NWaves.Effects.DistortionMode.SoftClipping, 22), 0.76f),
                    new WetDryFilter(new NWaves.Effects.TremoloEffect(sr, 0.7f, 6), 0.69f)),
                _ => sp,
            };

            return sp;
        }

        public void StopAll()
        {
            IWavePlayer? stop;
            lock (_gate)
            {
                _q.Clear();
                _holdUntilUtc = DateTime.MinValue;
                _turn++;            // whatever is being read, or made ready to be, is no longer wanted
                _speaking = false;
                stop = _out;
                _out = null;
                _parts = null;
                OwnSpeech.Ended(this);
            }
            try { stop?.Stop(); } catch { }   // its own Finish lets go of the sound
        }

        public void Dispose()
        {
            IWavePlayer? playing;
            List<IDisposable>? parts;
            lock (_gate) { _disposed = true; playing = _out; parts = _parts; }
            StopAll();
            if (parts != null) Release(playing, parts);
            try { _outDev?.Dispose(); } catch { }
            _outDev = null;
            try { _synth.Dispose(); } catch { }
        }
    }
}
