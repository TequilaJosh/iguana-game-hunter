using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using NAudio.CoreAudioApi;
using NAudio.Wave;
using NAudio.Wave.SampleProviders;
using NAudio.Vorbis;
using GameTracker.Models;

namespace GameTracker.Services
{
    /// <summary>
    /// Plays streamer-defined sound alerts when their command appears in chat.
    /// Uses NAudio so it isn't limited to Windows Media Foundation codecs:
    ///   - .ogg            -> NAudio.Vorbis (managed Ogg Vorbis decoder)
    ///   - everything else -> NAudio AudioFileReader (wav/mp3/aiff natively;
    ///                        wma/m4a/aac/flac via Media Foundation)
    /// Output goes through WaveOutEvent, or WasapiOut when a device is chosen; neither
    /// needs a window or UI thread. Per-alert volume is applied as gain on the samples,
    /// never through IWavePlayer.Volume (see Play).
    /// </summary>
    public sealed class SoundService : IDisposable
    {
        // Each alert plus, when it's allowed to fire mid-sentence, cached whole-word
        // matchers for its bare phrases (built once in SetAlerts, not per message).
        private sealed class Entry
        {
            public SoundAlert Alert = null!;
            public List<Regex> Words = new();
        }

        private List<Entry> _alerts = new();
        private readonly List<IWavePlayer> _active = new(); // keep players alive until they finish (lock it)

        /// <summary>When true, incoming chat commands won't trigger sounds (panic/anti-spam).</summary>
        public bool Muted { get; set; }

        /// <summary>Global override: treat every alert as mid-sentence, whatever its own setting says.</summary>
        public bool MatchAnywhereGlobally
        {
            get => _matchAnywhereGlobally;
            set { _matchAnywhereGlobally = value; Rebuild(); }
        }
        private bool _matchAnywhereGlobally;

        // Playback target: "" = system default output. Set this to a device OBS isn't
        // capturing to stop alerts being picked up twice (see the Sound Alerts window).
        // Alerts can overlap, so the resolved-device cache is guarded.
        public string OutputDevice { get; set; } = "";
        private MMDevice? _outDev;
        private string _outDevName = "\0";   // sentinel so the first resolve always runs
        private readonly object _devGate = new();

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
            lock (_devGate)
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
        }

        /// <summary>Immediately stop and dispose every currently-playing alert.</summary>
        public void StopAll()
        {
            List<IWavePlayer> playing;
            lock (_active) { playing = _active.ToList(); _active.Clear(); }
            foreach (var p in playing)
            {
                try { p.Stop(); } catch { }
                try { p.Dispose(); } catch { }
            }
        }

        /// <summary>The window that owned this is closing: stop its sounds and let the device go.</summary>
        public void Dispose()
        {
            StopAll();
            ForgetDevice();
        }

        // The device was unplugged, or its driver restarted: the next sound looks it up afresh.
        private void ForgetDevice()
        {
            lock (_devGate)
            {
                try { _outDev?.Dispose(); } catch { }
                _outDev = null;
                _outDevName = "\0";
            }
        }

        public void SetAlerts(IEnumerable<SoundAlert>? alerts)
        {
            _source = (alerts ?? Enumerable.Empty<SoundAlert>())
                .Where(a => !string.IsNullOrWhiteSpace(a.Command) && !string.IsNullOrWhiteSpace(a.FilePath))
                .ToList();
            Rebuild();
        }

        private List<SoundAlert> _source = new();

        private void Rebuild() =>
            _alerts = _source
                .Select(a => new Entry
                {
                    Alert = a,
                    Words = (_matchAnywhereGlobally || a.MatchAnywhere)
                        ? a.Phrases.Select(WordMatcher).OfType<Regex>().ToList() : new(),
                })
                .ToList();

        // Shared with point redeems so both fire mid-sentence by the same rule.
        private static Regex? WordMatcher(string? command) => ChatWordMatch.For(command);

        /// <summary>
        /// Play the alert this message triggers, if any. An exact first-word match on the
        /// full command always wins; otherwise alerts allowed to fire mid-sentence match
        /// their bare word anywhere in the text. Returns the command played.
        /// </summary>
        public string? CheckAndPlay(string? message)
        {
            var hit = Match(message);
            if (hit == null) return null;
            Play(NextFile(hit), hit.Volume);
            return hit.Command;
        }

        /// <summary>The file this alert plays this time: a random one, or the next in order.</summary>
        public static string NextFile(SoundAlert a) =>
            RedeemMedia.Pick("sound:" + a.Command, a.FilePath, a.MoreSounds, a.MediaInOrder);

        /// <summary>
        /// The alert this message triggers, by the same rules as <see cref="CheckAndPlay"/>, without
        /// playing it, so the chat window can put it in line with the other alerts. Null when
        /// muted or nothing matches.
        /// </summary>
        public SoundAlert? Match(string? message)
        {
            if (Muted || string.IsNullOrWhiteSpace(message) || _alerts.Count == 0) return null;

            // The longest phrase it starts with, so "!boom loud" isn't taken for "!boom".
            var hit = _alerts.Select(e => (Entry: e, Length: e.Alert.Phrases.Max(p => ChatWordMatch.Typed(message, p))))
                             .Where(x => x.Length > 0)
                             .OrderByDescending(x => x.Length)
                             .Select(x => x.Entry).FirstOrDefault();

            hit ??= _alerts.FirstOrDefault(e => e.Words.Any(w => w.IsMatch(message)));
            return hit?.Alert;
        }

        public void Play(string filePath) => Play(filePath, 1.0, null);

        /// <summary>Play a sound at <paramref name="volume"/> (0–1). <paramref name="onError"/> reports failures.</summary>
        public void Play(string filePath, double volume, Action<string>? onError = null)
        {
            if (string.IsNullOrWhiteSpace(filePath)) { onError?.Invoke("No sound file set."); return; }
            if (!File.Exists(filePath)) { onError?.Invoke("File not found: " + filePath); return; }

            WaveStream reader;
            try
            {
                var ext = Path.GetExtension(filePath).ToLowerInvariant();
                reader = ext == ".ogg"
                    ? new VorbisWaveReader(filePath)
                    : new AudioFileReader(filePath);
            }
            catch (Exception ex)
            {
                onError?.Invoke("Couldn't open this file: " + ex.Message);
                return;
            }

            IWavePlayer output;
            try { output = BuildOutput(); }
            catch (Exception ex)
            {
                reader.Dispose();
                onError?.Invoke("Couldn't play: " + ex.Message);
                return;
            }
            void Cleanup()
            {
                try { output.Dispose(); } catch { }
                try { reader.Dispose(); } catch { }
                lock (_active) _active.Remove(output);
            }
            output.PlaybackStopped += (_, e) =>
            {
                if (e.Exception != null) { ForgetDevice(); onError?.Invoke("Couldn't play: " + e.Exception.Message); }
                Cleanup();
            };

            try
            {
                // Apply the alert's volume as gain on the samples, NOT via output.Volume.
                // IWavePlayer.Volume writes the app's Windows session volume: it moves our
                // slider in the Windows volume mixer, outlives the sound, persists across
                // restarts, and drags every other sound the app makes (the voice morph
                // included) down with it until some louder alert happens to reset it.
                output.Init(new VolumeSampleProvider(reader.ToSampleProvider())
                {
                    Volume = (float)Math.Clamp(volume, 0.0, 1.0),
                });
                lock (_active) _active.Add(output);
                output.Play();
            }
            catch (Exception ex)
            {
                Cleanup();
                ForgetDevice();
                onError?.Invoke("Couldn't play: " + ex.Message);
            }
        }
    }
}
