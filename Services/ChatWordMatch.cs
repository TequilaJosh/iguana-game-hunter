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
            return new Regex(@"(?<!\w)" + Regex.Escape(bare) + @"(?!\w)",
                             RegexOptions.IgnoreCase | RegexOptions.Compiled);
        }
    }
}
