using System;
using System.Linq;
using System.Text.RegularExpressions;

namespace GameTracker.Services
{
    /// <summary>
    /// The one definition of "this command's word turned up in a message".
    ///
    /// Sound alerts and point redeems both offer mid-sentence firing, and they have to
    /// behave identically — a streamer who learns the rule on one expects it on the other.
    /// Keeping the matcher here is what stops the two drifting apart.
    /// </summary>
    public static class ChatWordMatch
    {
        /// <summary>
        /// A whole-word matcher for <paramref name="command"/> with any leading "!" stripped,
        /// so "!right" fires on "you're right" but not on "bright". Null when there's no word
        /// left to match. The lookarounds (rather than \b) stay correct for commands that
        /// start or end with punctuation.
        /// </summary>
        public static Regex? For(string? command)
        {
            var bare = (command ?? string.Empty).Trim().TrimStart('!').Trim();
            if (bare.Length == 0) return null;
            // A phrase of several words matches however they're spaced.
            var words = bare.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).Select(Regex.Escape);
            return new Regex(@"(?<!\w)" + string.Join(@"\s+", words) + @"(?!\w)",
                             RegexOptions.IgnoreCase | RegexOptions.Compiled);
        }

        /// <summary>
        /// Does the message start with this phrase, as whole words? Returns how much of the message
        /// it takes up (what follows is the rest of the line), or 0 when it doesn't.
        /// </summary>
        public static int Typed(string? message, string? phrase)
        {
            var text = message ?? string.Empty;
            int at = 0;
            while (at < text.Length && char.IsWhiteSpace(text[at])) at++;
            var words = (phrase ?? string.Empty).Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
            if (words.Length == 0) return 0;
            for (int i = 0; i < words.Length; i++)
            {
                if (i > 0) while (at < text.Length && char.IsWhiteSpace(text[at])) at++;
                var w = words[i];
                if (string.Compare(text, at, w, 0, w.Length, StringComparison.OrdinalIgnoreCase) != 0) return 0;
                at += w.Length;
                if (at < text.Length && !char.IsWhiteSpace(text[at])) return 0;   // "!boomer" isn't "!boom"
            }
            return at;
        }
    }
}
