using System;
using System.Collections.Generic;
using System.Linq;

namespace GameTracker.Services
{
    /// <summary>
    /// What the app itself is saying out loud (chat read by text-to-speech). A viewer can type
    /// "clip that" and have it read over the speakers into the mic; the voice command checks here
    /// so that isn't taken for the streamer.
    /// </summary>
    public static class OwnSpeech
    {
        private sealed class Line { public object Speaker = null!; public string Text = ""; public DateTime? EndedUtc; }

        // The recognizer answers a moment after the words end, so a finished line still counts for a bit.
        private static readonly TimeSpan Tail = TimeSpan.FromSeconds(3);
        private static readonly object Gate = new();
        private static readonly List<Line> Lines = new();

        public static void Began(object speaker, string text)
        {
            lock (Gate)
            {
                End(speaker);
                Lines.Add(new Line { Speaker = speaker, Text = text ?? string.Empty });
            }
        }

        public static void Ended(object speaker) { lock (Gate) End(speaker); }

        private static void End(object speaker)
        {
            foreach (var l in Lines) if (ReferenceEquals(l.Speaker, speaker)) l.EndedUtc ??= DateTime.UtcNow;
            Lines.RemoveAll(l => l.EndedUtc is { } at && DateTime.UtcNow - at > Tail);
        }

        /// <summary>Is the app saying this phrase right now, or did it just finish?</summary>
        public static bool IsSaying(string phrase)
        {
            lock (Gate)
                return Lines.Any(l => (l.EndedUtc is not { } at || DateTime.UtcNow - at <= Tail)
                                      && VoicePhrase.Contains(l.Text, phrase));
        }
    }
}
