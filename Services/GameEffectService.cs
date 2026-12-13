using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using GameTracker.Models;

namespace GameTracker.Services
{
    /// <summary>One queued instruction for the emulator: "invert the controls for 15 seconds".</summary>
    public sealed class GameEffectCommand
    {
        public int Id;                                  // ours, so the script can report back about it
        public string Effect = string.Empty;            // catalog id, e.g. "invert_controls"
        public double Seconds;                          // 0 = instant
        public string Args = string.Empty;              // "k=v,k=v" — effect-specific, never contains a newline
        public string User = string.Empty;              // who set it off (for the overlay)
        public string Label = string.Empty;             // what to call it on screen
        public DateTime QueuedUtc = DateTime.UtcNow;
    }

    /// <summary>An effect the emulator says is running right now.</summary>
    public sealed class GameEffectActive
    {
        public int Id;
        public string Effect = string.Empty;
        public string Label = string.Empty;
        public string User = string.Empty;
        public DateTime EndsUtc;
        public double Seconds;                          // how long it was given, for the countdown bar
        public double Remaining => Math.Max(0, (EndsUtc - DateTime.UtcNow).TotalSeconds);
    }

    /// <summary>One line of "what chat just did to the game", for the overlay's feed.</summary>
    public sealed class GameEffectFired
    {
        public int Id;
        public string Effect = string.Empty;
        public string Label = string.Empty;
        public string User = string.Empty;
        public double Seconds;                          // 0 = it was an instant one
        public DateTime AtUtc = DateTime.UtcNow;
    }

    /// <summary>
    /// The bridge between chat and the game itself: Game Hunter queues effects here, and a Lua
    /// script running inside BizHawk collects them by polling <c>POST /game/poll</c> on the
    /// overlay server.
    ///
    /// The emulator is the one that calls us, never the other way round. BizHawk's Lua can only
    /// reach out (comm.httpPost), and every call it makes blocks emulation until it returns —
    /// so the poll answers immediately with whatever is waiting, and never holds the line open.
    /// </summary>
    public static class GameEffectService
    {
        /// <summary>Bumped when the wire format changes; the script refuses a server it doesn't know.</summary>
        public const int ProtocolVersion = 1;

        // No poll for this long and we call the emulator gone. The script polls several times a
        // second, so this is many missed polls, not one slow frame.
        private static readonly TimeSpan ConnectionTimeout = TimeSpan.FromSeconds(4);

        // How often the script should poll us, in frames (~6 times a second at 60fps). Sent in
        // every reply so it can be tuned here rather than in the script.
        private const int PollFrames = 10;

        private static readonly object Gate = new();
        private static readonly Queue<GameEffectCommand> Pending = new();
        private static readonly List<GameEffectActive> Active = new();
        private static int _nextId = 1;
        private static DateTime _lastPollUtc = DateTime.MinValue;
        private static bool _clearRequested;

        /// <summary>Raised when the connection, the queue or the running effects change.</summary>
        public static event Action? Changed;

        // ---- what the emulator last told us ----

        /// <summary>The core's system id ("NES", "SNES", "N64"…), or empty when nothing is loaded.</summary>
        public static string System { get; private set; } = string.Empty;

        /// <summary>Hash of the loaded ROM — how a per-game profile is recognised.</summary>
        public static string RomHash { get; private set; } = string.Empty;

        /// <summary>The game's name as the core reports it.</summary>
        public static string GameName { get; private set; } = string.Empty;

        /// <summary>The emulator's frame counter at the last poll.</summary>
        public static long Frame { get; private set; }

        /// <summary>The script's own version, so the UI can say when it's out of date.</summary>
        public static int ScriptVersion { get; private set; }

        /// <summary>
        /// The last thing the emulator couldn't do and why ("Hide the background: this NES
        /// core can't ..."), empty when nothing has gone wrong. A bad address or a switch the
        /// core doesn't have would otherwise fail where nobody can see it.
        /// </summary>
        public static string LastFailure { get { lock (Gate) return _lastFailure; } }
        public static DateTime LastFailureUtc { get { lock (Gate) return _lastFailureUtc; } }
        private static string _lastFailure = string.Empty;
        private static DateTime _lastFailureUtc;

        // What each command we sent was called, so a failure the script reports by id can be
        // shown by name. Only the recent ones matter.
        private static readonly Dictionary<int, string> SentLabels = new();
        private const int SentLabelsKeep = 64;

        private static string[] _domains = Array.Empty<string>();

        /// <summary>
        /// The memory domains this core offers, as the script read them out of BizHawk.
        /// Empty until a game is loaded; the poke editor offers them rather than asking
        /// the streamer to guess at "WRAM" or "System Bus".
        /// </summary>
        public static IReadOnlyList<string> Domains { get { lock (Gate) return _domains; } }

        /// <summary>True while the script is polling us.</summary>
        public static bool IsConnected
        {
            get { lock (Gate) return DateTime.UtcNow - _lastPollUtc < ConnectionTimeout; }
        }

        /// <summary>True when a ROM is actually loaded in the emulator (not just the script running).</summary>
        public static bool HasGame => IsConnected && System.Length > 0 && System != "NULL";

        /// <summary>Effects running in the emulator right now, soonest to end first.</summary>
        public static List<GameEffectActive> Running
        {
            get { lock (Gate) return Active.OrderBy(a => a.EndsUtc).ToList(); }
        }

        /// <summary>Effects queued but not yet collected by the emulator.</summary>
        public static int QueuedCount { get { lock (Gate) return Pending.Count; } }

        private static readonly List<int> Cancels = new();

        /// <summary>The last few effects that actually reached the emulator, newest last.</summary>
        private static readonly List<GameEffectFired> Fired = new();
        private const int FeedKeep = 8;
        private static readonly Dictionary<string, DateTime> LastFired =
            new(StringComparer.OrdinalIgnoreCase);

        // Settings are read from disk on demand but cached for a second: a redeem storm
        // shouldn't mean a storm of file reads.
        private static GameEffectSettings? _settings;
        private static DateTime _settingsAt = DateTime.MinValue;

        /// <summary>The current settings, re-read shortly after they're edited.</summary>
        public static GameEffectSettings Settings
        {
            get
            {
                lock (Gate)
                {
                    if (_override != null) return _override;
                    if (_settings == null || DateTime.UtcNow - _settingsAt > TimeSpan.FromSeconds(1))
                    {
                        _settings = SettingsService.LoadGameEffects();
                        _settingsAt = DateTime.UtcNow;
                    }
                    return _settings;
                }
            }
        }

        /// <summary>Forget the cached settings — call after the editor saves.</summary>
        public static void ReloadSettings()
        {
            lock (Gate) { _settings = null; _override = null; _settingsAt = DateTime.MinValue; }
            Changed?.Invoke();
        }

        // Settings held in memory instead of on disk: the editor applies a change the moment
        // it's made (so a tick takes effect before Save is pressed), and tests run against
        // their own settings rather than the streamer's real ones.
        private static GameEffectSettings? _override;

        /// <summary>Run on these settings until <see cref="ReloadSettings"/> puts the saved ones back.</summary>
        public static void UseSettings(GameEffectSettings settings)
        {
            lock (Gate) { _override = settings; _settings = settings; _settingsAt = DateTime.MaxValue; }
            Changed?.Invoke();
        }

        /// <summary>Why an effect didn't happen, so chat can be told something useful.</summary>
        public enum FireResult
        {
            Fired,
            Disabled,          // master switch off
            NotConnected,      // the script isn't running (or BizHawk is closed)
            NoGame,            // script running, no ROM loaded
            UnknownEffect,     // nothing in the catalog or the game's profile by that id
            EffectOff,         // switched off in the editor
            NeedsDestructive,  // marked rough and rough stuff isn't allowed
            Cooldown,          // bought too recently
            TooBusy,           // already at the concurrent-effects cap
        }

        /// <summary>Human wording for a result, for a chat reply or the status line.</summary>
        public static string Explain(FireResult r, string effectLabel, int cooldownLeft = 0) => r switch
        {
            FireResult.Fired => $"{effectLabel} is on its way",
            FireResult.Disabled => "game effects are switched off",
            FireResult.NotConnected => "the game isn't hooked up right now",
            FireResult.NoGame => "no game is loaded in the emulator",
            FireResult.UnknownEffect => "that effect isn't set up",
            FireResult.EffectOff => $"{effectLabel} is switched off",
            FireResult.NeedsDestructive => $"{effectLabel} is too rough to be allowed right now",
            FireResult.Cooldown => $"{effectLabel} is cooling down ({cooldownLeft}s)",
            FireResult.TooBusy => "too much is already going on in the game",
            _ => "that didn't work",
        };

        /// <summary>The cooldown for one effect in seconds: its own if it has one, else the global one.</summary>
        public static int CooldownWindow(string effectId)
        {
            var set = Settings;
            var opt = set.Options.FirstOrDefault(o =>
                string.Equals(o.Id, effectId, StringComparison.OrdinalIgnoreCase));
            return opt is { CooldownSeconds: >= 0 } ? opt.CooldownSeconds : set.CooldownSeconds;
        }

        /// <summary>When chat last set this effect off, or null if not since Game Hunter started.</summary>
        public static DateTime? LastFiredUtc(string effectId)
        {
            lock (Gate) return LastFired.TryGetValue(effectId, out var t) ? t : null;
        }

        /// <summary>How long until <paramref name="effectId"/> can be bought again, in seconds.</summary>
        public static int CooldownLeft(string effectId)
        {
            var window = CooldownWindow(effectId);
            if (window <= 0) return 0;
            lock (Gate)
            {
                if (!LastFired.TryGetValue(effectId, out var last)) return 0;
                var left = window - (DateTime.UtcNow - last).TotalSeconds;
                return left <= 0 ? 0 : (int)Math.Ceiling(left);
            }
        }

        /// <summary>
        /// Chat bought an effect. Runs every rule the streamer set — master switch, this
        /// effect's own switch, cooldown, how much is already running, whether the rough ones
        /// are allowed — and only then queues it. The caller gets back why, so a redeem can
        /// refund or explain rather than failing silently.
        /// </summary>
        /// <param name="test">The editor's ▶ button: the streamer trying something before chat
        /// can. It works with the master switch off and on effects switched off — that's the
        /// whole point of testing first — and ignores cooldowns. Nothing else is relaxed.</param>
        public static FireResult Fire(string effectId, string? user, double? secondsOverride = null,
                                      string? extraArgs = null, bool ignoreCooldown = false, bool test = false)
        {
            if (test) ignoreCooldown = true;
            var set = Settings;
            if (!set.Enabled && !test) return FireResult.Disabled;
            if (!IsConnected) return FireResult.NotConnected;

            var def = GameEffectCatalog.Find(effectId);
            GameMemoryEffect? poke = null;
            if (def == null)
            {
                // Not a built-in: it may be a memory poke from this game's own profile.
                poke = FindPoke(effectId);
                if (poke == null) return FireResult.UnknownEffect;

                // Once the streamer has set a pack effect in Tavern Control, that switch decides,
                // whichever way chat asks for it (a redeem pointing at it included). Until then
                // the poke's own switch does, as it always has.
                var choice = StoredPackChoice(effectId);
                var on = choice?.Enabled ?? poke.Enabled;
                if (!on && !test) return FireResult.EffectOff;
            }
            if (!HasGame) return FireResult.NoGame;

            var opt = set.Options.FirstOrDefault(o =>
                string.Equals(o.Id, effectId, StringComparison.OrdinalIgnoreCase));
            if (def != null && opt is { Enabled: false } && !test) return FireResult.EffectOff;
            if (def is { Destructive: true } && !set.AllowDestructive) return FireResult.NeedsDestructive;

            // The streamer's own hotkey isn't chat: it doesn't queue behind a cooldown that
            // exists to stop viewers spamming.
            if (!ignoreCooldown && CooldownLeft(effectId) > 0) return FireResult.Cooldown;

            var seconds = secondsOverride
                          ?? (poke != null ? poke.Seconds
                              : opt is { Seconds: > 0 } ? opt.Seconds : def!.Seconds);

            // A timed effect counts against the cap; instant ones never queue up.
            if (seconds > 0)
            {
                lock (Gate)
                {
                    var cap = Math.Max(1, set.MaxConcurrent);
                    if (Active.Count + Pending.Count(p => p.Seconds > 0) >= cap) return FireResult.TooBusy;
                }
            }

            // Two effects in the same group would fight over the same thing (two speeds, two
            // d-pad rewrites). The new one wins and the old one is told to stop.
            var group = def?.Group ?? string.Empty;
            if (group.Length > 0)
            {
                foreach (var running in Running.Where(a =>
                             string.Equals(GameEffectCatalog.Find(a.Effect)?.Group, group,
                                           StringComparison.OrdinalIgnoreCase)))
                    Cancel(running.Id);
            }

            var args = poke != null ? PokeArgs(poke) : JoinArgs(def!.ArgsHint, opt?.Args, extraArgs);
            var label = poke?.Label ?? def!.Label;
            var effect = poke != null ? "write_mem" : def!.Id;

            var cmd = Send(effect, seconds, args, user, label);
            if (cmd == null) return FireResult.NotConnected;

            lock (Gate) LastFired[effectId] = DateTime.UtcNow;
            return FireResult.Fired;
        }

        /// <summary>Tell the emulator to end one running effect early.</summary>
        public static void Cancel(int id)
        {
            lock (Gate)
            {
                Cancels.Add(id);
                Active.RemoveAll(a => a.Id == id);
            }
            Changed?.Invoke();
        }

        /// <summary>A memory poke defined for the game that's loaded right now.</summary>
        public static GameMemoryEffect? FindPoke(string id)
        {
            var rom = RomHash;
            if (string.IsNullOrEmpty(rom) || string.IsNullOrWhiteSpace(id)) return null;
            var profile = Settings.Profiles.FirstOrDefault(p =>
                string.Equals(p.RomHash, rom, StringComparison.OrdinalIgnoreCase));
            var own = profile?.Effects.FirstOrDefault(e =>
                string.Equals(e.Id, id, StringComparison.OrdinalIgnoreCase));
            if (own != null) return own;   // the streamer's own copy wins

            // A ready-made pack effect straight from the catalog, for the game that's loaded.
            // Its on/off lives in Tavern Control, so it comes back switched on and Fire asks
            // Tavern Control separately.
            var pack = LoadedPack();
            var src = pack?.Pokes.FirstOrDefault(e => string.Equals(e.Id, id, StringComparison.OrdinalIgnoreCase));
            if (src == null) return null;
            var copy = Newtonsoft.Json.JsonConvert.DeserializeObject<GameMemoryEffect>(
                           Newtonsoft.Json.JsonConvert.SerializeObject(src))!;
            copy.Enabled = Settings.ChoiceFor(src).Enabled;
            return copy;
        }

        /// <summary>The ready-made pack for the game BizHawk has open, or null.</summary>
        public static GamePack? LoadedPack() =>
            HasGame ? GamePackCatalog.For(GameName, System) : null;

        /// <summary>What the streamer set for this pack effect in Tavern Control, or null if never set.</summary>
        public static PackEffectChoice? StoredPackChoice(string id) =>
            Settings.PackChoices.FirstOrDefault(c => string.Equals(c.Id, id, StringComparison.OrdinalIgnoreCase));

        /// <summary>Every effect id a redeem could name right now: the catalog plus this game's pokes.</summary>
        public static List<(string Id, string Label)> Choices()
        {
            var list = GameEffectCatalog.All.Select(e => (e.Id, e.Label)).ToList();
            foreach (var p in Settings.Profiles)
                foreach (var e in p.Effects)
                    list.Add((e.Id, e.Label + "  (" + (p.GameName.Length > 0 ? p.GameName : p.RomHash) + ")"));
            return list;
        }

        private static readonly Random PokeRng = new();

        /// <summary>
        /// One of the poke's listed values, picked at random — "random power-up", "random
        /// enemy". Falls back to its single value when the list is empty or nonsense.
        /// </summary>
        private static long PokeValue(GameMemoryEffect p)
        {
            if (string.IsNullOrWhiteSpace(p.Values)) return p.Value;
            var choices = p.Values.Split(',', StringSplitOptions.RemoveEmptyEntries)
                .Select(x => x.Trim())
                .Select(x => (ok: TryNumber(x, out var n), n))
                .Where(x => x.ok)
                .Select(x => x.n)
                .ToList();
            if (choices.Count == 0) return p.Value;
            lock (PokeRng) return choices[PokeRng.Next(choices.Count)];
        }

        /// <summary>Hex with 0x, or plain decimal — the way the editor's boxes accept them.</summary>
        private static bool TryNumber(string text, out long value)
        {
            text = (text ?? string.Empty).Trim();
            if (text.StartsWith("0x", StringComparison.OrdinalIgnoreCase))
                return long.TryParse(text[2..], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out value);
            return long.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out value);
        }

        private static string PokeArgs(GameMemoryEffect p)
        {
            var op = (p.Op ?? "set").Trim().ToLowerInvariant();
            if (op is not ("add" or "sub" or "or" or "clear")) op = "set";

            var parts = new List<string>
            {
                "addr=" + p.Address,
                "value=" + PokeValue(p).ToString(CultureInfo.InvariantCulture),
                "size=" + Math.Clamp(p.Size, 1, 4),
            };
            if (op != "set") parts.Add("op=" + op);
            if (op is "add" or "sub")
            {
                if (p.Min > 0) parts.Add("min=" + p.Min.ToString(CultureInfo.InvariantCulture));
                if (p.Max > 0) parts.Add("max=" + p.Max.ToString(CultureInfo.InvariantCulture));
            }
            if (!string.IsNullOrWhiteSpace(p.Domain)) parts.Add("domain=" + p.Domain.Trim());
            if (p.BigEndian) parts.Add("be=1");
            if (p.Seconds > 0) parts.Add("restore=1");
            if (p.Hold && p.Seconds > 0) parts.Add("hold=1");

            // Extra writes travel as one value, semicolons inside: commas belong to the
            // argument list itself.
            var more = (p.Extra ?? string.Empty).Replace(",", ";").Trim(' ', ';');
            if (more.Length > 0) parts.Add("more=" + more);
            return string.Join(",", parts);
        }

        // Later args win, so a redeem can override the editor and the editor the catalog.
        private static string JoinArgs(params string?[] parts)
        {
            var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            var order = new List<string>();
            foreach (var part in parts)
            {
                if (string.IsNullOrWhiteSpace(part)) continue;
                foreach (var pair in part.Split(',', StringSplitOptions.RemoveEmptyEntries))
                {
                    var eq = pair.IndexOf('=');
                    if (eq <= 0) continue;
                    var k = pair[..eq].Trim();
                    if (k.Length == 0) continue;
                    if (!map.ContainsKey(k)) order.Add(k);
                    map[k] = pair[(eq + 1)..].Trim();
                }
            }
            return string.Join(",", order.Select(k => k + "=" + map[k]));
        }

        // -----------------------------------------------------------------
        //  Queueing
        // -----------------------------------------------------------------

        /// <summary>
        /// Queue one effect for the emulator. Returns the command (with its id) so the caller can
        /// follow it, or null when nothing is listening — chat shouldn't be charged for an effect
        /// that is going nowhere.
        /// </summary>
        public static GameEffectCommand? Send(string effect, double seconds, string? args,
                                              string? user, string? label)
        {
            if (string.IsNullOrWhiteSpace(effect)) return null;
            if (!IsConnected) return null;

            var cmd = new GameEffectCommand
            {
                Effect = effect.Trim(),
                Seconds = Math.Max(0, seconds),
                Args = Sanitize(args),
                User = Sanitize(user),
                Label = Sanitize(label),
            };
            lock (Gate)
            {
                cmd.Id = _nextId++;
                Pending.Enqueue(cmd);
            }
            Changed?.Invoke();
            return cmd;
        }

        /// <summary>
        /// What the overlay needs to draw: whether to draw at all, what the emulator is playing,
        /// what is running (with its countdown) and the last few things chat did. Seconds are
        /// sent as numbers and counted down in the page, so the overlay stays smooth between
        /// pushes instead of ticking once a poll.
        /// </summary>
        public static object OverlayState()
        {
            var st = Settings;
            List<GameEffectActive> running;
            List<GameEffectFired> feed;
            lock (Gate)
            {
                running = Active.OrderBy(a => a.EndsUtc).ToList();
                feed = Fired.AsEnumerable().Reverse().ToList();   // newest first, the way it reads
            }

            var now = DateTime.UtcNow;
            return new
            {
                show = st.Enabled && st.ShowOnOverlay,
                connected = IsConnected,
                game = GameName,
                system = System,
                running = running.Select(a => new
                {
                    id = a.Id,
                    effect = a.Effect,
                    label = a.Label,
                    user = a.User,
                    left = Math.Round(a.Remaining, 2),
                    total = Math.Round(a.Seconds, 2),
                }).ToArray(),
                feed = feed.Select(f => new
                {
                    id = f.Id,
                    effect = f.Effect,
                    label = f.Label,
                    user = f.User,
                    seconds = Math.Round(f.Seconds, 2),
                    ago = Math.Round((now - f.AtUtc).TotalSeconds, 1),
                }).ToArray(),
            };
        }

        /// <summary>Panic: drop everything queued and tell the emulator to end what's running.</summary>
        public static void Clear()
        {
            lock (Gate)
            {
                Pending.Clear();
                Active.Clear();
                Cancels.Clear();          // "stop everything" covers them
                LastFired.Clear();        // after a panic, nothing is "too recent"
                Fired.Clear();
                _clearRequested = true;
            }
            Changed?.Invoke();
        }

        // -----------------------------------------------------------------
        //  The poll itself
        // -----------------------------------------------------------------

        /// <summary>
        /// Answer one <c>POST /game/poll</c>. The body is the script's status; the reply is the
        /// commands it should carry out. Plain text both ways, one record per line, because
        /// BizHawk's Lua has no JSON of its own and a dependency the streamer has to install is
        /// a dependency that will go missing.
        ///
        /// Status in:  v=1  script=3  sys=NES  rom=ABC123  game=Super Mario Bros.
        ///             frame=12345  active=17,18  done=16  failed=14:bad domain
        /// Reply out:  GH 1
        ///             poll=10
        ///             clear=1                       (only when a panic is pending)
        ///             C 17 invert_controls 15.0 -
        ///             C 18 write_mem 0 addr=0x7E0019,value=2
        /// </summary>
        public static string Poll(string? body)
        {
            var fields = ParseFields(body);
            var finished = new List<int>();

            lock (Gate)
            {
                _lastPollUtc = DateTime.UtcNow;

                if (fields.TryGetValue("script", out var sv) && int.TryParse(sv, out var svi)) ScriptVersion = svi;
                if (fields.TryGetValue("sys", out var sys)) System = sys;
                if (fields.TryGetValue("rom", out var rom)) RomHash = rom;
                if (fields.TryGetValue("game", out var game)) GameName = game;
                if (fields.TryGetValue("doms", out var doms))
                    _domains = doms.Split(',', StringSplitOptions.RemoveEmptyEntries)
                                   .Select(d => d.Trim()).Where(d => d.Length > 0).ToArray();
                if (fields.TryGetValue("failed", out var fails))
                {
                    foreach (var f in fails.Split(';', StringSplitOptions.RemoveEmptyEntries))
                    {
                        var colon = f.IndexOf(':');
                        var idText = colon > 0 ? f[..colon] : f;
                        var why = colon > 0 ? f[(colon + 1)..].Trim() : "it didn't work";
                        int.TryParse(idText.Trim(), out var fid);
                        var name = SentLabels.TryGetValue(fid, out var l) ? l : "An effect";
                        _lastFailure = name + ": " + CleanReason(why);
                        _lastFailureUtc = DateTime.UtcNow;
                        Active.RemoveAll(a => a.Id == fid);
                    }
                }
                if (fields.TryGetValue("frame", out var fr) &&
                    long.TryParse(fr, NumberStyles.Integer, CultureInfo.InvariantCulture, out var fl)) Frame = fl;

                // "active" is the script's own list of what it is still running: it is the truth,
                // ours is a mirror. Anything we think is running that it doesn't mention has ended.
                if (fields.TryGetValue("active", out var act))
                {
                    var ids = act.Split(',', StringSplitOptions.RemoveEmptyEntries)
                                 .Select(x => int.TryParse(x.Trim(), out var i) ? i : -1)
                                 .Where(i => i > 0).ToHashSet();
                    foreach (var gone in Active.Where(a => !ids.Contains(a.Id)).ToList())
                    {
                        Active.Remove(gone);
                        finished.Add(gone.Id);
                    }
                }
            }

            // The app owns the clock. The script counts frames, which drift the moment an
            // effect changes the emulation speed -- fifteen seconds of slow motion is thirty
            // seconds of frames. So anything whose time is up is ended from here, and the
            // script's own count is left as the backstop for when the app isn't there.
            lock (Gate)
            {
                foreach (var done in Active.Where(a2 => DateTime.UtcNow >= a2.EndsUtc).ToList())
                {
                    Active.Remove(done);
                    Cancels.Add(done.Id);
                }
            }

            var reply = new StringBuilder();
            reply.Append("GH ").Append(ProtocolVersion).Append('\n');
            reply.Append("poll=").Append(PollFrames).Append('\n');
            reply.Append("rewind=").Append(Math.Clamp(Settings.RewindSeconds, 0, 60)).Append('\n');

            List<GameEffectCommand> send;
            bool clear;
            lock (Gate)
            {
                clear = _clearRequested;
                _clearRequested = false;
                send = new List<GameEffectCommand>();
                // One pollful at a time: a backlog shouldn't arrive as one wall of effects.
                while (Pending.Count > 0 && send.Count < 8) send.Add(Pending.Dequeue());
                foreach (var c in send) SentLabels[c.Id] = c.Label.Length > 0 ? c.Label : c.Effect;
                if (SentLabels.Count > SentLabelsKeep)
                    foreach (var old in SentLabels.Keys.OrderBy(k => k).Take(SentLabels.Count - SentLabelsKeep).ToList())
                        SentLabels.Remove(old);

                foreach (var c in send.Where(c => c.Seconds > 0))
                    Active.Add(new GameEffectActive
                    {
                        Id = c.Id,
                        Effect = c.Effect,
                        Label = c.Label.Length > 0 ? c.Label : c.Effect,
                        User = c.User,
                        Seconds = c.Seconds,
                        EndsUtc = DateTime.UtcNow.AddSeconds(c.Seconds),
                    });

                // The feed is "what reached the game", so it is written here rather than when
                // the redeem was bought -- a command sitting in the queue hasn't happened yet.
                foreach (var c in send)
                    Fired.Add(new GameEffectFired
                    {
                        Id = c.Id,
                        Effect = c.Effect,
                        Label = c.Label.Length > 0 ? c.Label : c.Effect,
                        User = c.User,
                        Seconds = c.Seconds,
                    });
                if (Fired.Count > FeedKeep) Fired.RemoveRange(0, Fired.Count - FeedKeep);
            }

            if (clear) reply.Append("clear=1\n");

            int[] cancels;
            lock (Gate) { cancels = Cancels.ToArray(); Cancels.Clear(); }
            foreach (var id in cancels) reply.Append("X ").Append(id).Append('\n');

            foreach (var c in send)
            {
                reply.Append("C ").Append(c.Id).Append(' ')
                     .Append(c.Effect).Append(' ')
                     .Append(c.Seconds.ToString("0.###", CultureInfo.InvariantCulture)).Append(' ')
                     .Append(c.Args.Length > 0 ? c.Args : "-").Append('\n');
            }

            if (send.Count > 0 || clear || cancels.Length > 0 || finished.Count > 0) Changed?.Invoke();
            return reply.ToString();
        }

        // -----------------------------------------------------------------
        //  Wire helpers
        // -----------------------------------------------------------------

        private static Dictionary<string, string> ParseFields(string? body)
        {
            var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            if (string.IsNullOrEmpty(body)) return map;
            body = Unwrap(body);
            foreach (var raw in body.Split('\n'))
            {
                var line = raw.Trim('\r', ' ', '\t');
                if (line.Length == 0) continue;
                var eq = line.IndexOf('=');
                if (eq <= 0) continue;
                map[line[..eq].Trim()] = line[(eq + 1)..].Trim();
            }
            return map;
        }

        // Lua errors arrive as "[string \"main\"]:42: bad address" or with a file path in front;
        // the streamer only needs the last part.
        private static string CleanReason(string why)
        {
            var w = why.Trim();
            var m = global::System.Text.RegularExpressions.Regex.Match(w, @":\d+:\s*(.+)$");
            if (m.Success) w = m.Groups[1].Value.Trim();
            return w.Length > 160 ? w[..160] + "..." : w;
        }

        /// <summary>
        /// BizHawk's comm.httpPost doesn't send the text as it is: it sends a form with one
        /// field, "payload", URL-encoded. Take the text back out of that; a raw body (a test,
        /// curl, a future BizHawk) passes straight through.
        /// </summary>
        internal static string Unwrap(string body)
        {
            var b = body.Trim();
            if (!b.StartsWith("payload=", StringComparison.Ordinal) || b.Contains('\n')) return body;
            foreach (var part in b.Split('&'))
                if (part.StartsWith("payload=", StringComparison.Ordinal))
                    return global::System.Net.WebUtility.UrlDecode(part["payload=".Length..]);
            return body;
        }

        // Nothing we send may break the line-per-record format, and nothing from chat may either:
        // a viewer name with a newline in it would otherwise forge a command.
        private static string Sanitize(string? s) =>
            string.IsNullOrEmpty(s) ? string.Empty
                : s.Replace('\n', ' ').Replace('\r', ' ').Trim();
    }
}
