using System;
using System.Globalization;
using System.Linq;
using System.Runtime.InteropServices;
using System.Speech.AudioFormat;
using System.Speech.Recognition;
using System.Threading;

namespace GameTracker.Services
{
    public enum ListenState { Off, Starting, Listening, NoMic, NoRecognizer, Problem }

    /// <summary>
    /// Listens for one phrase on the mic, with the speech recognizer built into Windows. It all
    /// happens on this PC: sound goes from the mic to the recognizer in memory, and is never
    /// saved or sent. Everything slow or fragile runs on its own thread, which keeps trying while
    /// the mic is missing.
    /// </summary>
    internal sealed class VoiceClipListener
    {
        public sealed record Config(string Phrase, string InputDevice);

        /// <summary>One thing that was heard. AsPhrase: matched the phrase itself, not general talking.</summary>
        public sealed record Heard(string Text, double Confidence, bool AsPhrase);

        public const string NoRecognizerHelp =
            "Windows speech recognition isn't installed. In Windows: Settings → Time & language → Language & region → " +
            "the ⋯ next to English (or your language) → Language options → download Speech. Then restart Game Hunter.";

        private const string PhraseGrammar = "phrase";
        private static readonly TimeSpan Tick = TimeSpan.FromSeconds(2);

        public event Action<Heard>? HeardSomething;
        public event Action? StateChanged;

        public ListenState State { get; private set; } = ListenState.Off;
        public string Detail { get; private set; } = string.Empty;

        private int _peak;
        /// <summary>Loudest the mic has been (0–1) since this was last read.</summary>
        public double TakePeak() => Interlocked.Exchange(ref _peak, 0) / 32768.0;

        private readonly Func<string, IMicSource?> _openMic;
        private readonly Func<CultureInfo?> _pickLanguage;
        private readonly object _gate = new();
        private readonly AutoResetEvent _wake = new(false);
        private readonly ManualResetEventSlim _idle = new(true);
        private Thread? _thread;
        private Config? _want;

        // Only the listening thread touches these.
        private Config? _have;
        private IMicSource? _mic;
        private PcmPipe? _pipe;
        private SpeechRecognitionEngine? _engine;
        private volatile bool _engineEnded;
        private volatile SpeechLeveler _leveler = new();

        public VoiceClipListener(Func<string, IMicSource?>? openMic = null, Func<CultureInfo?>? pickLanguage = null)
        {
            _openMic = openMic ?? MicSource.Open;
            _pickLanguage = pickLanguage ?? PickLanguage;
        }

        /// <summary>Start listening, change what's listened for, or (null) stop. Returns at once.</summary>
        public void Set(Config? want)
        {
            lock (_gate)
            {
                _want = want;
                if (want != null)
                {
                    _idle.Reset();
                    if (_thread == null)
                    {
                        _thread = new Thread(Run) { IsBackground = true, Name = "Voice clip listener" };
                        _thread.Start();
                    }
                }
            }
            _wake.Set();
        }

        /// <summary>Stop, and wait briefly for the mic to be let go (used when the app closes).</summary>
        public bool StopAndWait(int milliseconds)
        {
            Set(null);
            return _idle.Wait(milliseconds);
        }

        private void Run()
        {
            while (true)
            {
                Config? want;
                lock (_gate) want = _want;
                try
                {
                    if (want != null) Step(want);
                    else { TearDown(); Report(ListenState.Off, string.Empty); }
                }
                catch (Exception ex)
                {
                    TearDown();
                    Report(ListenState.Problem, Explain(ex));
                }
                if (want == null) lock (_gate) if (_want == null) _idle.Set();
                _wake.WaitOne(want == null ? Timeout.InfiniteTimeSpan : Tick);
            }
        }

        private void Step(Config want)
        {
            if (_engineEnded || want != _have) TearDown();
            if (_engine == null)
            {
                Report(ListenState.Starting, string.Empty);
                var language = _pickLanguage();
                if (language == null) { Report(ListenState.NoRecognizer, NoRecognizerHelp); return; }
                StartEngine(want, language);
            }
            if (_mic is { Alive: false }) { _mic.Dispose(); _mic = null; }
            if (_mic == null)
            {
                _mic = _openMic(want.InputDevice);
                if (_mic == null)
                {
                    Report(ListenState.NoMic, want.InputDevice.Length == 0
                        ? "No microphone found. It will start listening when you plug one in."
                        : $"\"{want.InputDevice}\" isn't connected. It will start listening when it's back.");
                    return;
                }
                _leveler = new SpeechLeveler();
                _mic.Data += OnSound;
                try { _mic.Start(); }
                catch { _mic.Dispose(); _mic = null; throw; }
            }
            Report(ListenState.Listening, string.Empty);
        }

        private void StartEngine(Config want, CultureInfo language)
        {
            var engine = new SpeechRecognitionEngine(language);
            try
            {
                // Windows' recognizer can tune itself to a voice and store what it learned. Not here.
                foreach (var setting in new[] { "AdaptationOn", "PersistedBackgroundAdaptation" })
                    try { engine.UpdateRecognizerSetting(setting, 0); } catch { /* not on every version */ }

                engine.LoadGrammar(new Grammar(new GrammarBuilder(want.Phrase) { Culture = language })
                    { Name = PhraseGrammar, Priority = 10 });
                // With only the phrase to choose from, "click that" is a perfect "clip that". General
                // dictation listens alongside, so other words have something better to match.
                engine.LoadGrammar(new DictationGrammar { Name = "talk", Weight = 0.5f });

                // "Oh my god, clip that": the phrase at the end of other words. Plain dictation often
                // mishears it there. One word ends ordinary sentences too often to allow this.
                if (VoicePhrase.Words(want.Phrase).Length > 1)
                {
                    var ending = new GrammarBuilder { Culture = language };
                    ending.AppendDictation();
                    ending.Append(want.Phrase);
                    engine.LoadGrammar(new Grammar(ending) { Name = "ending", Priority = 5, Weight = 0.5f });
                }

                engine.SpeechRecognized += (_, e) => HeardSomething?.Invoke(
                    new Heard(e.Result.Text, e.Result.Confidence, e.Result.Grammar?.Name == PhraseGrammar));
                engine.RecognizeCompleted += (_, _) => { if (ReferenceEquals(engine, _engine)) { _engineEnded = true; _wake.Set(); } };

                var pipe = new PcmPipe(MicSource.Rate * 2 * 4);   // at most four seconds behind
                engine.SetInputToAudioStream(pipe, new SpeechAudioFormatInfo(MicSource.Rate, AudioBitsPerSample.Sixteen, AudioChannel.Mono));
                _engineEnded = false;
                _engine = engine;
                _pipe = pipe;
                _have = want;
                engine.RecognizeAsync(RecognizeMode.Multiple);
            }
            catch
            {
                if (_engine == null) engine.Dispose();
                throw;
            }
        }

        private void OnSound(byte[] pcm, int count)
        {
            int peak = 0;
            for (int i = 0; i + 1 < count; i += 2) peak = Math.Max(peak, Math.Abs((int)(short)(pcm[i] | pcm[i + 1] << 8)));
            if (peak > Volatile.Read(ref _peak)) Volatile.Write(ref _peak, peak);
            var (level, bytes) = _leveler.Process(pcm, count);
            _pipe?.Write(level, 0, bytes);
        }

        private void TearDown()
        {
            var engine = _engine;
            _engine = null;
            _have = null;
            _engineEnded = false;
            try { _mic?.Dispose(); } catch { }
            _mic = null;
            try { _pipe?.Close(); } catch { }   // first: the recognizer may be waiting on it for sound
            _pipe = null;
            if (engine != null)
            {
                try { engine.RecognizeAsyncCancel(); } catch { }
                try { engine.Dispose(); } catch { }
            }
            Interlocked.Exchange(ref _peak, 0);
        }

        private void Report(ListenState state, string detail)
        {
            if (State == state && Detail == detail) return;
            Detail = detail;
            State = state;
            StateChanged?.Invoke();
        }

        private static string Explain(Exception ex) => ex switch
        {
            UnauthorizedAccessException => "Windows is blocking the microphone. In Windows: Settings → Privacy & security → " +
                                           "Microphone → turn on \"Let desktop apps access your microphone\".",
            COMException { HResult: unchecked((int)0x8889000A) } => "Another program has the microphone all to itself. Trying again…",
            _ => ex.Message + " Trying again…",
        };

        /// <summary>The recognizer for the Windows language if there is one, else English, else any. Null = none installed.</summary>
        private static CultureInfo? PickLanguage()
        {
            var have = SpeechRecognitionEngine.InstalledRecognizers().Select(r => r.Culture).ToList();
            var ui = CultureInfo.CurrentUICulture;
            return have.FirstOrDefault(c => c.Name == ui.Name)
                ?? have.FirstOrDefault(c => c.TwoLetterISOLanguageName == ui.TwoLetterISOLanguageName)
                ?? have.FirstOrDefault(c => c.TwoLetterISOLanguageName == "en")
                ?? have.FirstOrDefault();
        }
    }
}
