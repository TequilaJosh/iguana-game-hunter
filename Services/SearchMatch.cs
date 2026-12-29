using System;
using System.Collections.Generic;
using System.Linq;

namespace GameTracker.Services
{
    /// <summary>
    /// The one definition of "this row matches what was typed", for every list with a search box.
    /// The phrases chat types count first; names, files and notes come after them.
    /// </summary>
    public static class SearchMatch
    {
        public const int None = -1;

        /// <summary>Lowercase, with no "!" and no spaces: "Full heal", "!fullheal" and "full HEAL" are the same.</summary>
        public static string Squash(string? text) =>
            new string((text ?? string.Empty).Where(c => c != '!' && !char.IsWhiteSpace(c)).ToArray()).ToLowerInvariant();

        /// <summary>Nothing to search for: empty, or just a "!".</summary>
        public static bool IsEmpty(string? query) => Squash(query).Length == 0;

        /// <summary>
        /// How well a row matches; lower is better. 0 = a phrase is exactly it, 1 = one starts with
        /// it, 2 = one contains it, 3 = found in the other fields, <see cref="None"/> = no match.
        /// </summary>
        public static int Rank(string? query, IEnumerable<string?> phrases, IEnumerable<string?> others)
        {
            var q = Squash(query);
            if (q.Length == 0) return 0;
            int best = int.MaxValue;
            foreach (var p in phrases.Select(Squash))
            {
                if (p == q) return 0;
                if (p.StartsWith(q, StringComparison.Ordinal)) best = Math.Min(best, 1);
                else if (p.Contains(q, StringComparison.Ordinal)) best = Math.Min(best, 2);
            }
            if (best != int.MaxValue) return best;

            // Elsewhere: the words can be apart ("heal party" finds "Heal the party").
            var text = others.Where(o => !string.IsNullOrWhiteSpace(o)).ToList();
            if (text.Any(o => Squash(o).Contains(q, StringComparison.Ordinal))) return 3;
            var words = (query ?? string.Empty).Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)
                                               .Select(w => w.Trim('!')).Where(w => w.Length > 0).ToList();
            return words.All(w => text.Any(o => o!.Contains(w, StringComparison.OrdinalIgnoreCase))) ? 3 : None;
        }
    }
}
