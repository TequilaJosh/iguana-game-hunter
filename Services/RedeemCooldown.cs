using System;

namespace GameTracker.Services
{
    /// <summary>
    /// One cooldown shared by every kind of redeem: point and premium redeems, Tavern Control
    /// effects and sound alerts. Once one is accepted, no other can be bought by anyone until
    /// the streamer's number of seconds has passed. 0 = off. Chatters on the never-charge list
    /// skip it (and don't start it), so the streamer can test without holding chat up.
    /// </summary>
    public static class RedeemCooldown
    {
        private static readonly object _lock = new();
        private static DateTime _last = DateTime.MinValue;

        /// <summary>Seconds between redeems, from Chat Features.</summary>
        public static int Seconds { get; set; }

        /// <summary>Whole seconds until the next redeem can go ahead (0 = it can now).</summary>
        public static int Left
        {
            get
            {
                lock (_lock) return LeftCore(DateTime.UtcNow);
            }
        }

        private static int LeftCore(DateTime now)
        {
            if (Seconds <= 0 || _last == DateTime.MinValue) return 0;
            var left = Seconds - (now - _last).TotalSeconds;
            return left <= 0 ? 0 : (int)Math.Ceiling(left);
        }

        /// <summary>
        /// Claim the next slot. False (and how long is left) while it's still cooling down.
        /// <paramref name="ticket"/> hands the slot back with <see cref="GiveBack"/> when the
        /// redeem didn't happen after all and was refunded.
        /// </summary>
        public static bool TryTake(out int left, out DateTime ticket)
        {
            lock (_lock)
            {
                var now = DateTime.UtcNow;
                ticket = _last;
                left = LeftCore(now);
                if (left > 0) return false;
                if (Seconds > 0) _last = now;
                return true;
            }
        }

        /// <summary>The redeem was refunded: the cooldown it started doesn't count.</summary>
        public static void GiveBack(DateTime ticket)
        {
            lock (_lock) _last = ticket;
        }
    }
}
