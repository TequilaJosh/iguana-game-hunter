using System;
using System.Collections.Generic;
using System.Linq;

namespace GameTracker.Services
{
    /// <summary>
    /// The secret "!spider": free, listed nowhere (no help, menu, editor or reply), it puts a
    /// random spider on the overlay. The pictures come straight from Tenor when shown, so they
    /// aren't copied into the app.
    /// </summary>
    public static class SpiderSecret
    {
        public const string Command = "!spider";
        public const int ShowMs = 6000;

        /// <summary>It's free, so one at a time: seconds before the next spider can come out.</summary>
        public static readonly TimeSpan Rest = TimeSpan.FromSeconds(20);

        public static readonly string[] Gifs =
        {
            "https://media1.tenor.com/m/FqYpjfQW38gAAAAC/eight-legged-freaks-spider.gif",
            "https://media1.tenor.com/m/kbBp8U194jkAAAAC/spider-creepy-crawly.gif",
            "https://media1.tenor.com/m/42eTk98izUMAAAAC/spider-spider-screen.gif",
            "https://media1.tenor.com/m/o9myNIVrM-8AAAAC/spider-angry.gif",
            "https://media1.tenor.com/m/y3Urx-WZPcUAAAAC/spider-dance-undertale.gif",
        };

        private static readonly Queue<string> _bag = new();
        private static string _last = string.Empty;
        private static DateTime _restUntil = DateTime.MinValue;

        /// <summary>Has the last spider rested long enough? Claims the turn if so.</summary>
        public static bool TryWake(DateTime now, bool skipRest = false)
        {
            if (skipRest) return true;
            if (now < _restUntil) return false;
            _restUntil = now + Rest;
            return true;
        }

        /// <summary>A random one. All of them come round before any repeats, and never the same twice running.</summary>
        public static string Next()
        {
            if (_bag.Count == 0)
            {
                var mix = Gifs.OrderBy(_ => Random.Shared.Next()).ToList();
                if (mix[0] == _last) { mix.RemoveAt(0); mix.Add(_last); }
                foreach (var g in mix) _bag.Enqueue(g);
            }
            return _last = _bag.Dequeue();
        }
    }
}
