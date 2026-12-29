using System;
using System.Collections.Generic;
using System.Linq;

namespace GameTracker.Services
{
    /// <summary>
    /// The secret "!spood": free, listed nowhere (no help, menu, editor or reply), it puts a
    /// random spider on the overlay. No cooldown holds it back, and it cuts to the front of the
    /// alert line: sent three times in a row, three spiders come out one after another.
    /// The pictures come straight from Tenor when shown, so they
    /// aren't copied into the app.
    /// </summary>
    public static class SpiderSecret
    {
        public const string Command = "!spood";
        public const int ShowMs = 6000;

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
