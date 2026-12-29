using System;
using System.Linq;
using System.Text;

namespace GameTracker.Services
{
    /// <summary>The rules for the spoken phrase: tidying it, and deciding whether it was said.</summary>
    public static class VoicePhrase
    {
        public const int MaxWords = 8;

        /// <summary>At the end of a sentence the score covers all of it, so a good match scores this much lower.</summary>
        public const double SentenceAllowance = 0.40;

        /// <summary>Lower-case words only: "Clip that!" and "clip  that" are the same phrase.</summary>
        public static string[] Words(string? text)
        {
            var sb = new StringBuilder();
            foreach (var c in (text ?? string.Empty).Replace('’', '\'').Normalize(NormalizationForm.FormC))
                sb.Append(char.IsLetterOrDigit(c) || c == '\'' ? char.ToLowerInvariant(c) : ' ');
            return sb.ToString().Split(' ', StringSplitOptions.RemoveEmptyEntries)
                     .Select(w => w.Trim('\'')).Where(w => w.Length > 0).ToArray();
        }

        public static string Clean(string? text) => string.Join(' ', Words(text).Take(MaxWords));

        public static bool Contains(string? text, string? phrase)
        {
            var t = Words(text); var p = Words(phrase);
            if (p.Length == 0) return false;
            for (int i = 0; i + p.Length <= t.Length; i++)
                if (t.AsSpan(i, p.Length).SequenceEqual(p)) return true;
            return false;
        }

        /// <summary>
        /// Was the phrase said as a command? Either it was heard as the phrase itself, surely
        /// enough, or it ends a sentence ("oh my god, clip that"). In the middle of one
        /// ("clip that way") it's just talking.
        /// </summary>
        public static bool IsCommand(string? heard, double confidence, bool heardAsPhrase, string? phrase, int strictness)
        {
            double need = Math.Clamp(strictness, 60, 97) / 100.0;
            if (heardAsPhrase) return confidence >= need;
            var t = Words(heard); var p = Words(phrase);
            // One word on its own turns up at the end of ordinary sentences far too often.
            if (p.Length < 2 || t.Length < p.Length) return false;
            return confidence >= need - SentenceAllowance && t.AsSpan(t.Length - p.Length).SequenceEqual(p);
        }
    }
}
