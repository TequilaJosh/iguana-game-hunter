using System;
using System.Collections.Generic;
using System.IO;
using Newtonsoft.Json;

namespace GameTracker.Services
{
    /// <summary>
    /// Premium coins: the currency viewers earn with real support (subs, gift subs, TikTok
    /// gifts). Balances live in premium.json, keyed like points ("platform|username"), and
    /// every credit, spend and refund is appended to premium-ledger.log with its reason, so
    /// "I subbed and got nothing" can be settled by reading the log.
    /// </summary>
    public static class PremiumService
    {
        private static readonly string Dir = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "LazerGuanas Game Hunter");

        /// <summary>Where balances are kept. Tests point this somewhere else.</summary>
        public static string FilePath { get; set; } = Path.Combine(Dir, "premium.json");
        public static string LedgerPath { get; set; } = Path.Combine(Dir, "premium-ledger.log");

        private class Store
        {
            public Dictionary<string, long> Balances { get; set; } = new();
            // Fractions of a premium coin owed from TikTok gifts, so small gifts add up
            // when the rate is under one premium coin per TikTok coin.
            public Dictionary<string, double> Carry { get; set; } = new();
            // Events already paid for, with when. SSN replays its recent buffer when its
            // dock reconnects; this stops a replayed gift or sub paying twice, even across
            // an app restart. Entries age out, because a source whose ids are only a
            // counter will hand the same id out again some day.
            public Dictionary<string, DateTime> Paid { get; set; } = new();
        }

        private static readonly TimeSpan PaidKept = TimeSpan.FromHours(12);

        private static Store? _store;
        private static readonly object Gate = new();

        private static Store Load()
        {
            if (_store != null) return _store;
            try
            {
                _store = File.Exists(FilePath)
                    ? JsonConvert.DeserializeObject<Store>(File.ReadAllText(FilePath)) ?? new Store()
                    : new Store();
            }
            catch { _store = new Store(); }
            _store.Balances ??= new();
            _store.Carry ??= new();
            _store.Paid ??= new();
            JoinSpellings(_store);
            return _store;
        }

        // Balances kept under two spellings of one name become one, once. The file as it was is
        // kept beside it, and the ledger says what was joined.
        private static void JoinSpellings(Store s)
        {
            var notes = new List<(string Key, long Added, long Now)>();
            s.Balances = PointsService.JoinSpellings(s.Balances, (a, b) => a + b, (k, added, now) => notes.Add((k, added, now)));
            s.Carry = PointsService.JoinSpellings(s.Carry, (a, b) => a + b);
            s.Paid = PointsService.JoinSpellings(s.Paid, (a, b) => a > b ? a : b);
            if (notes.Count == 0) return;
            try { File.Copy(FilePath, FilePath + ".before-joining-names", false); } catch { /* there already */ }
            Save();
            foreach (var (k, added, now) in notes) Ledger(k, added, now, "joined with the same name spelled another way");
        }

        /// <summary>
        /// Claim an event for payment. False if this id was paid before. Events with no id
        /// (the source doesn't give one) can't be recognised and are always paid.
        /// </summary>
        public static bool TryClaim(string platform, string user, string eventId, string what)
        {
            if (string.IsNullOrWhiteSpace(eventId)) return true;
            var key = PointsService.Plain(PointsService.Key(platform, user) + "|" + eventId.Trim() + "|" + what);
            var now = DateTime.UtcNow;
            lock (Gate)
            {
                var paid = Load().Paid;
                foreach (var old in new List<string>(paid.Keys))
                    if (now - paid[old] > PaidKept) paid.Remove(old);
                if (paid.ContainsKey(key)) return false;
                paid[key] = now;
                return true;
            }
        }

        /// <summary>Forget what's in memory (tests, or after the file is swapped underneath).</summary>
        public static void Reset() { lock (Gate) _store = null; }

        public static long Get(string platform, string user)
        {
            lock (Gate) return Load().Balances.TryGetValue(PointsService.Key(platform, user), out var v) ? v : 0;
        }

        /// <summary>Add (or, with a negative amount, take — never below zero). Returns the new balance.</summary>
        public static long Add(string platform, string user, long amount, string reason)
        {
            lock (Gate)
            {
                var b = Load().Balances;
                var k = PointsService.Key(platform, user);
                var now = Math.Max(0, (b.TryGetValue(k, out var v) ? v : 0) + amount);
                b[k] = now;
                Ledger(k, now - v, now, reason);
                return now;
            }
        }

        /// <summary>
        /// Credit a TikTok-style coin value at <paramref name="rate"/> premium coins per coin,
        /// carrying the fraction over to the viewer's next gift. Returns the whole coins credited.
        /// </summary>
        public static long AddAtRate(string platform, string user, long coins, double rate, string reason)
        {
            if (coins <= 0 || rate <= 0 || double.IsNaN(rate) || double.IsInfinity(rate)) return 0;
            lock (Gate)
            {
                var s = Load();
                var k = PointsService.Key(platform, user);
                double owed = coins * rate + (s.Carry.TryGetValue(k, out var c) ? c : 0);
                long whole = (long)Math.Floor(owed + 1e-9);
                double left = owed - whole;
                if (left < 1e-9) s.Carry.Remove(k); else s.Carry[k] = left;
                if (whole > 0)
                {
                    var bal = (s.Balances.TryGetValue(k, out var v) ? v : 0) + whole;
                    s.Balances[k] = bal;
                    Ledger(k, whole, bal, reason);
                }
                return whole;
            }
        }

        /// <summary>Deduct if the viewer can afford it. Returns false (no change) otherwise.</summary>
        public static bool TrySpend(string platform, string user, long cost, string reason)
        {
            lock (Gate)
            {
                var b = Load().Balances;
                var k = PointsService.Key(platform, user);
                var bal = b.TryGetValue(k, out var v) ? v : 0;
                if (bal < cost) return false;
                b[k] = bal - cost;
                Ledger(k, -cost, bal - cost, reason);
                return true;
            }
        }

        public static void Save()
        {
            try
            {
                lock (Gate)
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
                    // Write beside it and swap in, so a crash mid-write can't eat paid-for balances.
                    var tmp = FilePath + ".tmp";
                    File.WriteAllText(tmp, JsonConvert.SerializeObject(Load(), Formatting.Indented));
                    if (File.Exists(FilePath)) File.Replace(tmp, FilePath, null);
                    else File.Move(tmp, FilePath);
                }
            }
            catch { /* best-effort, like points */ }
        }

        // Caller holds Gate.
        private static void Ledger(string key, long change, long balance, string reason)
        {
            if (change == 0) return;
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(LedgerPath)!);
                File.AppendAllText(LedgerPath,
                    $"{DateTime.Now:yyyy-MM-dd HH:mm:ss}\t{key}\t{(change > 0 ? "+" : "")}{change}\t= {balance}\t{reason}{Environment.NewLine}");
            }
            catch { /* the balance still counts even if the log can't be written */ }
        }
    }
}
