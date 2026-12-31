using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Threading;
using GameTracker.Models;

namespace GameTracker.Services
{
    /// <summary>
    /// One stage for on-stream alerts, so two of them never talk over each other.
    ///
    /// Redeems used to fire the instant the message arrived. Say three redeem words in one
    /// sentence and all three videos started together — three soundtracks at once, and only
    /// the loudest was audible. Everything queued here takes its turn instead: the next alert
    /// waits for the current one's video or sound to run out, plus a breath.
    ///
    /// Chat TTS shares the stage. A redeem never starts while the voice is mid-sentence, and
    /// the voice holds off while a redeem is playing — that's the whole reason a redeem used
    /// to drown out the chat reader.
    /// </summary>
    public static class AlertQueue
    {
        /// <summary>True while chat TTS is speaking or has a line waiting. Set by the chat window.</summary>
        public static Func<bool>? SpeechBusy;

        /// <summary>Keep TTS quiet for this long — an alert just took the stage. Set by the chat window.</summary>
        public static Action<TimeSpan>? HoldSpeech;

        // How many alerts can wait their turn. More than this are turned away (and not charged for).
        private const int MaxQueued = 100;

        // Breath between alerts, so two clips don't run into each other. The streamer can ask for
        // a longer wait (GapSeconds, from Chat Features), but never less than this.
        private static readonly TimeSpan Breath = TimeSpan.FromMilliseconds(400);

        /// <summary>Seconds to wait after an alert ends before the next starts (Chat Features →
        /// "seconds between alerts"). Set by the chat window. 0 = just the short breath.</summary>
        public static double GapSeconds { get; set; }

        private static TimeSpan Gap =>
            GapSeconds > 0 ? TimeSpan.FromSeconds(Math.Min(GapSeconds, 600)) : Breath;

        // What a plain effect (confetti/fireworks/shake/image) occupies — OverlayServer.TriggerEffect's
        // own default duration.
        private static readonly TimeSpan EffectLength = TimeSpan.FromSeconds(4);

        // Fallbacks when a file's length can't be read, and the longest any one alert may hold
        // the stage — a file that reports an absurd length can't jam the queue.
        private static readonly TimeSpan UnknownVideo = TimeSpan.FromSeconds(8);
        private static readonly TimeSpan UnknownSound = TimeSpan.FromSeconds(4);
        private static readonly TimeSpan MaxLength = TimeSpan.FromSeconds(120);

        // Busy chat can keep the voice reading without a gap for minutes. An alert gives way to
        // the reader, but only for so long — after this it goes on anyway, rather than leaving
        // the chatter who redeemed it wondering whether it worked.
        private static readonly TimeSpan Patience = TimeSpan.FromSeconds(10);

        private sealed record Pending(TimeSpan Length, bool Audible, Action Fire, DateTime QueuedUtc, bool Next = false, string? Kind = null);

        private static readonly object Gate = new();
        private static readonly List<Pending> Waiting = new();
        private static DispatcherTimer? _timer;
        private static DateTime _freeAtUtc = DateTime.MinValue;   // the gap after what's playing has passed
        private static DateTime _endsAtUtc = DateTime.MinValue;   // what's playing is over

        /// <summary>Alerts still waiting their turn.</summary>
        public static int Queued { get { lock (Gate) return Waiting.Count; } }

        /// <summary>How many alerts of this kind are waiting ("follow"), so a wave of them can be held to a few.</summary>
        public static int QueuedOf(string kind) { lock (Gate) return Waiting.Count(p => p.Kind == kind); }

        /// <summary>Room for one more. Checked before a redeem charges points, so a chatter is
        /// never billed for an alert the queue is too full to play.</summary>
        public static bool HasRoom { get { lock (Gate) return Waiting.Count(p => !p.Next) < MaxQueued; } }

        /// <summary>
        /// How long an alert holds the stage: its video, else its sound (either may be empty), else
        /// the effect's own four seconds. A morph preset doesn't count — it's a voice that stays on
        /// for a minute in the background, not an alert the next one should wait for.
        /// </summary>
        public static TimeSpan LengthOf(string? soundPath, string? videoPath)
        {
            var len = TimeSpan.Zero;
            if (!string.IsNullOrWhiteSpace(videoPath))
                len = MediaDuration.Of(videoPath) ?? UnknownVideo;
            if (!string.IsNullOrWhiteSpace(soundPath))
            {
                var sound = MediaDuration.Of(soundPath) ?? UnknownSound;
                if (sound > len) len = sound;
            }
            if (len <= TimeSpan.Zero) len = EffectLength;
            return len > MaxLength ? MaxLength : len;
        }

        /// <summary>Does this alert make a noise? A silent confetti burst has no quarrel with the
        /// chat voice — only a video or a sound needs the room to itself.</summary>
        public static bool IsAudible(string? soundPath, string? videoPath) =>
            !string.IsNullOrWhiteSpace(videoPath) || !string.IsNullOrWhiteSpace(soundPath);

        /// <summary>
        /// Take a turn on the stage. <paramref name="length"/> is how long the alert runs;
        /// <paramref name="audible"/> says it makes a noise, so it waits for the chat voice and
        /// keeps it quiet while it plays; <paramref name="fire"/> plays it, on the UI thread.
        /// </summary>
        public static void Enqueue(TimeSpan length, Action fire, bool audible = true, string? kind = null)
        {
            if (fire == null) return;
            lock (Gate)
            {
                // Full: drop this one rather than what's already waiting — the earlier redeems
                // were asked for first, and they're the ones chat is still expecting to see.
                if (Waiting.Count(p => !p.Next) >= MaxQueued) return;
                Waiting.Add(new Pending(length, audible, fire, DateTime.UtcNow, Kind: kind));
            }
            OnUi(Pump);
        }

        /// <summary>
        /// Cut in line: this plays the moment what's on now is over, with no gap, ahead of everything
        /// else waiting. Several of these play one after another in the order they came. A full
        /// line doesn't turn them away; they have room of their own.
        /// </summary>
        public static void EnqueueNext(TimeSpan length, Action fire)
        {
            if (fire == null) return;
            lock (Gate)
            {
                int ahead = Waiting.Count(p => p.Next);   // they're all at the front
                if (ahead >= MaxQueued) return;
                Waiting.Insert(ahead, new Pending(length, false, fire, DateTime.UtcNow, Next: true));
            }
            OnUi(Pump);
        }

        /// <summary>Panic mute: forget everything still waiting (what's playing is stopped by the caller).</summary>
        public static void Clear()
        {
            lock (Gate)
            {
                Waiting.Clear();
                _freeAtUtc = _endsAtUtc = DateTime.MinValue;
            }
        }

        private static void Pump()
        {
            Pending? next = null;
            lock (Gate)
            {
                if (Waiting.Count == 0) { _timer?.Stop(); return; }
                var head = Waiting[0];
                var yieldToVoice = head.Audible
                                   && DateTime.UtcNow - head.QueuedUtc < Patience
                                   && SpeechBusy?.Invoke() == true;
                if (DateTime.UtcNow >= (head.Next ? _endsAtUtc : _freeAtUtc) && !yieldToVoice)
                {
                    next = head;
                    Waiting.RemoveAt(0);
                    // The next alert waits out the gap; the chat voice only waits for this one to finish.
                    _endsAtUtc = DateTime.UtcNow + next.Length;
                    _freeAtUtc = _endsAtUtc + Gap;
                }
            }

            if (next != null)
            {
                if (next.Audible) HoldSpeech?.Invoke(next.Length + Breath);
                try { next.Fire(); } catch { }
            }

            // Keep ticking while anything is still waiting its turn.
            lock (Gate) if (Waiting.Count == 0) { _timer?.Stop(); return; }
            if (_timer == null)
            {
                _timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(200) };
                _timer.Tick += (_, _) => Pump();
            }
            // One that cut in line shouldn't lose a fifth of a second to the clock.
            bool cutIn;
            lock (Gate) cutIn = Waiting.Count > 0 && Waiting[0].Next;
            _timer.Interval = TimeSpan.FromMilliseconds(cutIn ? 30 : 200);
            _timer.Start();
        }

        private static void OnUi(Action work)
        {
            var app = Application.Current;
            if (app == null) { work(); return; }
            if (app.Dispatcher.CheckAccess()) work();
            else app.Dispatcher.BeginInvoke(work);
        }
    }
}
