using System;
using System.Collections.Generic;
using System.Linq;

namespace GameTracker.Models
{
    /// <summary>What part of the emulator an effect messes with. Drives the editor's grouping.</summary>
    public enum GameEffectKind { Input, Speed, Screen, Audio, Window, State, Memory }

    /// <summary>
    /// One thing chat can do to the game. These are fixed in code — the Lua script has a
    /// handler for each id — while what they cost, how long they last and whether they're
    /// switched on at all is the streamer's business (<see cref="GameEffectOption"/>).
    /// </summary>
    public sealed class GameEffectDef
    {
        public string Id = string.Empty;          // must match the handler name in gamehunter.lua
        public string Label = string.Empty;       // shown in the editor and on stream
        public string Blurb = string.Empty;       // one line explaining it
        public GameEffectKind Kind;
        public string Group = string.Empty;       // two effects in one group can't run at once
        public double Seconds;                    // 0 = instant, otherwise the default duration
        public bool Destructive;                  // needs the "allow rough stuff" tick
        public string ArgsHint = string.Empty;    // free-text args, e.g. "btn=A"

        public bool Timed => Seconds > 0;

        /// <summary>
        /// Whether the chaos timer may pick this one on its own. It picks things that need no
        /// setting up and no aim: messing with the controller, the speed, the sound, the
        /// window, or the view. Memory pokes need an address, a banner needs words, and the
        /// savestate effects undo the streamer's own run -- those stay for chat to buy on
        /// purpose.
        /// </summary>
        public bool GoodForChaos =>
            !Destructive &&
            (Kind is GameEffectKind.Input or GameEffectKind.Speed or GameEffectKind.Audio
                     or GameEffectKind.Window
             || (Kind == GameEffectKind.Screen && Id is "blackout" or "fog" or "censor" or "darkness" or "flip_screen"
                                                or "mirror_screen" or "gameboy"));
    }

    /// <summary>The streamer's settings for one catalog effect.</summary>
    public sealed class GameEffectOption
    {
        public string Id { get; set; } = string.Empty;
        public bool Enabled { get; set; } = true;
        public double Seconds { get; set; }          // 0 = use the catalog default
        public string Args { get; set; } = string.Empty; // overrides/extends the catalog args
    }

    /// <summary>
    /// A memory poke for one specific game, recognised by ROM hash: "set lives to 1",
    /// "give 99 rupees". Written by the streamer, since every game's RAM map is its own.
    /// </summary>
    public sealed class GameMemoryEffect
    {
        public string Id { get; set; } = string.Empty;       // used as the effect id on a redeem
        public string Label { get; set; } = string.Empty;
        public string Domain { get; set; } = string.Empty;   // "" = the core's main memory
        public string Address { get; set; } = string.Empty;  // hex ("0x7E0019") or decimal
        public long Value { get; set; }
        public int Size { get; set; } = 1;                   // 1, 2 or 4 bytes
        public bool BigEndian { get; set; }
        public double Seconds { get; set; }                  // >0: put the old value back after

        /// <summary>
        /// Keep writing the value every frame while the effect runs. Plenty of games write
        /// their own counters back each frame (lives, health, a HUD), and a single poke just
        /// gets overwritten; this holds it. Only means anything with Seconds above zero.
        /// </summary>
        public bool Hold { get; set; }

        /// <summary>
        /// What to do with <see cref="Value"/>: "set" writes it, "add" and "sub" read what
        /// is there and move it by that much (clamped between <see cref="Min"/> and
        /// <see cref="Max"/>). Add and sub are how "give a life" and "take ten coins" work
        /// without knowing what the counter was on. "or" switches the value's bits on and
        /// "clear" switches them off, leaving the rest alone — for games that keep their
        /// items as one bit each.
        /// </summary>
        public string Op { get; set; } = "set";

        /// <summary>
        /// Several values, comma separated — one is picked at random each time it fires.
        /// Empty means always <see cref="Value"/>. "random power-up", "random enemy".
        /// </summary>
        public string Values { get; set; } = string.Empty;

        /// <summary>Floor for add/sub (and nothing else). Default 0.</summary>
        public int Min { get; set; }

        /// <summary>Ceiling for add/sub. 0 = as high as the size allows.</summary>
        public int Max { get; set; }

        /// <summary>
        /// Further addresses written at the same time, "0x0076:0;0x0091:80" (address:value,
        /// semicolons between). Same size, domain and endianness as the poke itself —
        /// enough to drop an object into a slot (its id, its x, its y) in one go.
        /// A value can be copied from elsewhere ("@0x0090+56"), or move what is there:
        /// "+100", "-5", "|0x20" (bits on), "~0x20" (bits off).
        /// </summary>
        public string Extra { get; set; } = string.Empty;

        // ---- PC games (no BizHawk) ---------------------------------------------------------
        /// <summary>
        /// For a game Game Hunter drives itself (Warcraft II): what to do, as "k=v,k=v" for that
        /// game's own effects code ("fx=res,kind=gold,side=player,amount=10000"). When set, the
        /// address fields above mean nothing and the effect goes out as a "native" command.
        /// </summary>
        public string Native { get; set; } = string.Empty;

        /// <summary>Chat may ask for up to this many at once ("!spawn 5"); the price goes up to
        /// match. 0 = one at a time, a number after the command is ignored.</summary>
        public int CountMax { get; set; }

        // ---- Picking a slot when it fires (needs the version 2 script) -------------------
        // For games where what to write moves about: "a random unit", "the next free spot in
        // the supply". The script picks one slot of a table, and "$" in Address and in the
        // extras' addresses stands for it. Addresses may then be worked out too: [x] reads a
        // pointer at x, {x} a byte, with + - * between ("[$]+0x1C" is 0x1C into the data the
        // picked unit points at). Empty Pick = none of this, the poke writes where it says.

        /// <summary>The table to pick from, "FIRST:STRIDE:COUNT" ("0x0202BE4C:0x48:62").</summary>
        public string Pick { get; set; } = string.Empty;

        /// <summary>"random" (a random slot in use, the default), "empty" (the first free one)
        /// or "remove" (take a random slot's entry out and close the gap, for packed lists).</summary>
        public string PickMode { get; set; } = string.Empty;

        /// <summary>The field that says a slot is in use, "OFFSET:SIZE" within it (not zero = in use).
        /// Empty = the slot's first bytes, at the poke's size.</summary>
        public string PickNeed { get; set; } = string.Empty;

        /// <summary>Slots to pass over, "OFFSET:MASK": any of those bits set in the four bytes there
        /// (a fallen unit, one left out of the battle).</summary>
        public string PickSkip { get; set; } = string.Empty;

        /// <summary>A short list inside the picked slot to put the value in, "EXPR:STRIDE:COUNT":
        /// the first spot holding zero becomes "$" ("$+0x1E:2:5" is a unit's five items). A slot
        /// with no room is passed over for another.</summary>
        public string Into { get; set; } = string.Empty;

        /// <summary>With Into: a slot whose list already holds the value is passed over too
        /// (no unit learns the same skill twice).</summary>
        public bool IntoUnique { get; set; }

        /// <summary>With Into: "LOW:HIGH", where the list may start; outside it the slot is passed
        /// over (a unit with no entry in a table indexed by its character).</summary>
        public string IntoInside { get; set; } = string.Empty;

        /// <summary>True when the script must pick a slot, which version 1 scripts can't.</summary>
        [Newtonsoft.Json.JsonIgnore]
        public bool PicksSlot => !string.IsNullOrWhiteSpace(Pick);

        /// <summary>A line about what it does or what to watch for. Ready-made packs fill it in.</summary>
        public string Note { get; set; } = string.Empty;

        public bool Enabled { get; set; } = true;

        // ---- Timers the game runs itself -------------------------------------------------
        // Some conditions (King's Field's poison, curse, blind…) are one number the game counts
        // down by itself: the poke writes it once and the game does the rest. How long it lasts
        // is then the number written, not Seconds. TimerRate says how fast the game counts, so
        // a duration in seconds can be turned into the number to write.

        /// <summary>
        /// Ticks a second the game counts this timer by. Above zero, <see cref="Value"/> is a
        /// timer the game runs itself and the effect lasts Value ÷ TimerRate seconds. 0 = not one.
        /// </summary>
        public double TimerRate { get; set; }

        /// <summary>The timer is kept negative and counts up to 0 (King's Field's blind): the
        /// number written is 2^bits − ticks.</summary>
        public bool TimerNegative { get; set; }

        [Newtonsoft.Json.JsonIgnore]
        public bool IsTimer => TimerRate > 0;

        /// <summary>It lasts a while: held/put back after Seconds, or a timer the game runs.</summary>
        [Newtonsoft.Json.JsonIgnore]
        public bool HasDuration => Seconds > 0 || IsTimer;

        private long TimerSpan => 1L << (8 * Math.Clamp(Size, 1, 4));

        /// <summary>How long it lasts, in seconds (0 = instant).</summary>
        [Newtonsoft.Json.JsonIgnore]
        public double DurationSeconds
        {
            get
            {
                if (!IsTimer) return Math.Max(0, Seconds);
                var ticks = TimerNegative ? TimerSpan - Value : Value;
                return ticks <= 0 ? 0 : ticks / TimerRate;
            }
        }

        /// <summary>The longest it can be made to last: a timer can't count past what its size holds.</summary>
        [Newtonsoft.Json.JsonIgnore]
        public double MaxDurationSeconds => IsTimer ? (TimerSpan - 1) / TimerRate : 3600;

        /// <summary>
        /// A copy that lasts <paramref name="seconds"/>: a new Seconds, or for a timer the number
        /// that makes the game count that long. "(30 s)" in the name follows the new length.
        /// </summary>
        public GameMemoryEffect WithDuration(double seconds)
        {
            var copy = Newtonsoft.Json.JsonConvert.DeserializeObject<GameMemoryEffect>(
                           Newtonsoft.Json.JsonConvert.SerializeObject(this))!;
            seconds = Math.Clamp(seconds, 0.1, MaxDurationSeconds);
            if (IsTimer)
            {
                var ticks = (long)Math.Clamp(Math.Round(seconds * TimerRate), 1, TimerSpan - 1);
                copy.Value = TimerNegative ? TimerSpan - ticks : ticks;
            }
            else copy.Seconds = seconds;
            copy.Label = WithSecondsInName(Label, copy.DurationSeconds);
            return copy;
        }

        /// <summary>"Blind them (30 s)" → "Blind them (45 s)". A name with no "(N s)" is left as it is.</summary>
        public static string WithSecondsInName(string label, double seconds) =>
            System.Text.RegularExpressions.Regex.Replace(label ?? string.Empty, @"\(\d+(?:\.\d+)?\s?s\)",
                "(" + Math.Round(seconds, 1).ToString("0.#", System.Globalization.CultureInfo.InvariantCulture) + " s)");
    }

    /// <summary>
    /// The streamer's choices for one ready-made pack effect in the Tavern Control section:
    /// whether chat can buy it, the command that buys it, and its price in points or premium
    /// gems. Only what the streamer changed is stored; a missing entry means the defaults.
    /// </summary>
    public sealed class PackEffectChoice
    {
        public string Id { get; set; } = string.Empty;       // the pack poke's id, e.g. "kf_1"
        public bool Enabled { get; set; } = true;
        public string Command { get; set; } = string.Empty;  // "!heal"; empty = made from the name
        public int Price { get; set; } = PackEffectChoice.DefaultPrice;
        public bool Gems { get; set; }                       // true = costs premium gems, not points
        /// <summary>Sound to play when it starts. Empty = none ("follow ★ Any game" in a game's
        /// own Any game settings); <see cref="NoMedia"/> = none even though ★ Any game has one.</summary>
        public string SoundPath { get; set; } = string.Empty;
        /// <summary>Video to play on the overlay when it starts; empty and "-" as for the sound.</summary>
        public string VideoPath { get; set; } = string.Empty;
        /// <summary>The second to fifth sound and video; the first of each is above.</summary>
        public List<string> MoreSounds { get; set; } = new();
        public List<string> MoreVideos { get; set; } = new();
        /// <summary>With several files: false = a random one each time, true = the next one each time.</summary>
        public bool MediaInOrder { get; set; }
        /// <summary>The second to fifth phrase that buys it; the first is <see cref="Command"/>.</summary>
        public List<string> MorePhrases { get; set; } = new();
        /// <summary>The streamer emptied the 2nd command box. Otherwise, with no other phrase set, the
        /// effect's standard command (made from its name) works as a second one: it's worked out
        /// when needed and never written here, so nothing saved is changed by it.</summary>
        public bool OneCommand { get; set; }
        /// <summary>The phrases the streamer set (the first may be the standard command).</summary>
        [Newtonsoft.Json.JsonIgnore]
        public List<string> Phrases => Services.RedeemMedia.All(Command, MorePhrases);
        /// <summary>The second command it has without anyone setting one: a copy of the standard
        /// one. "" when it adds nothing or was taken away.</summary>
        public string StandardCopy(string label)
        {
            if (OneCommand || MorePhrases.Count > 0) return string.Empty;
            var standard = CommandFrom(label);
            return string.Equals(standard, Command?.Trim(), StringComparison.OrdinalIgnoreCase) ? string.Empty : standard;
        }
        public int Volume { get; set; } = 100;               // the alert's loudness, 0–100
        /// <summary>How long it lasts, for an effect that lasts a while (Tavern Control's TIME box).
        /// 0 = as long as the pack or poke says.</summary>
        public double Seconds { get; set; }

        /// <summary>Chat may say how much ("!heal 60"), and pays for that much. Off until the streamer
        /// switches it on; only means anything where <see cref="Services.EffectAmount.Of"/> says it can.</summary>
        public bool Amounts { get; set; }
        /// <summary>What the price buys, and what no number gets: 100 points for every 20. 0 = what the effect does as it comes.</summary>
        public int AmountStep { get; set; }
        /// <summary>The most at once. 0 = ten times <see cref="AmountStep"/>.</summary>
        public int AmountMax { get; set; }

        public const int DefaultPrice = 100;
        /// <summary>
        /// The price in a game's own Any game settings when that game hasn't changed it: the
        /// price and paid-in follow ★ Any game, so changing them there reaches this game too.
        /// </summary>
        public const int FollowPrice = -1;
        public const string NoMedia = "-";

        /// <summary>A stored sound or video as a file to play, or null for none.</summary>
        public static string? Media(string? path) =>
            string.IsNullOrWhiteSpace(path) || path == NoMedia ? null : path;

        [Newtonsoft.Json.JsonIgnore]
        public bool HasAlert => Media(SoundPath) != null || Media(VideoPath) != null;

        /// <summary>"Full heal" → "!fullheal": letters and digits of the name, lowercased.</summary>
        public static string CommandFrom(string label)
        {
            var core = new string((label ?? string.Empty)
                .TakeWhile(c => c != '(')                 // "Tired arms (15 s)" → "tiredarms"
                .Where(char.IsLetterOrDigit).ToArray()).ToLowerInvariant();
            return core.Length == 0 ? string.Empty : "!" + core;
        }
    }

    /// <summary>
    /// Everything that belongs to one game. Usually matched on the ROM hash BizHawk reports;
    /// a game added by name in Tavern Control has "name:" plus its normalised name instead,
    /// and matches any ROM whose name contains it (any system unless <see cref="System"/> says).
    /// </summary>
    public sealed class GameRomProfile
    {
        public string RomHash { get; set; } = string.Empty;
        public string GameName { get; set; } = string.Empty;
        public string System { get; set; } = string.Empty;
        public List<GameMemoryEffect> Effects { get; set; } = new();

        public const string NamePrefix = "name:";

        /// <summary>Added by name rather than seen in BizHawk: kept even with no pokes yet.</summary>
        [Newtonsoft.Json.JsonIgnore]
        public bool ByName => RomHash.StartsWith(NamePrefix, StringComparison.OrdinalIgnoreCase);

        /// <summary>The key a game typed in by name is stored under, or "" if the name has no letters or digits.</summary>
        public static string NameKey(string? name)
        {
            var n = GamePack.Normalise(name);
            return n.Length == 0 ? string.Empty : NamePrefix + n;
        }

        /// <summary>This profile is for the game BizHawk reports (hash for a played game, name for a typed one).</summary>
        public bool Matches(string? romHash, string? gameName, string? system)
        {
            if (!ByName)
                return RomHash.Length > 0 && string.Equals(RomHash, romHash, StringComparison.OrdinalIgnoreCase);
            var want = RomHash.Substring(NamePrefix.Length);
            if (want.Length == 0 || !GamePack.Normalise(gameName).Contains(want)) return false;
            return string.IsNullOrWhiteSpace(System) || string.Equals(System, system, StringComparison.OrdinalIgnoreCase);
        }
    }

    /// <summary>
    /// Tavern Control's Any game effects, set differently for one game: some switched off, a
    /// different price or command, or none at all. Only what differs from ★ Any game is stored.
    /// </summary>
    public sealed class GameAnyOverride
    {
        /// <summary>A ready-made pack's id ("kf"), or a profile's key (its ROM hash, or "name:…").</summary>
        public string Game { get; set; } = string.Empty;

        /// <summary>No Any game effects at all while this game is open.</summary>
        public bool Off { get; set; }

        public List<PackEffectChoice> Choices { get; set; } = new();
    }

    /// <summary>Game-effects settings as a whole.</summary>
    public sealed class GameEffectSettings
    {
        /// <summary>Master switch. Off means chat can't touch the game, whatever the redeems say.</summary>
        public bool Enabled { get; set; }

        /// <summary>Allow the effects marked destructive (rebooting the core, mainly).</summary>
        public bool AllowDestructive { get; set; }

        /// <summary>How many timed effects may run at once. Keeps a spike of redeems playable.</summary>
        public int MaxConcurrent { get; set; } = 3;

        /// <summary>
        /// How many buys may wait in line while that many are running; they start by themselves
        /// as room frees up, and a buy dropped from the line is refunded. 0 = no line: a buy is
        /// turned down (and refunded) straight away, as before.
        /// </summary>
        public int MaxQueue { get; set; } = 10;

        /// <summary>Say in chat what fired and who paid for it.</summary>
        public bool AnnounceInChat { get; set; } = true;

        /// <summary>Show the running effects and their countdowns on the overlay.</summary>
        public bool ShowOnOverlay { get; set; } = true;

        /// <summary>Let effects into Warcraft II: Remastered (single-player only). Off until the streamer accepts the risk to their Battle.net account.</summary>
        public bool War2Remaster { get; set; }

        /// <summary>Fire a random enabled effect every so often, free (0 = off).</summary>
        public int ChaosMinutes { get; set; }

        /// <summary>
        /// When the chaos timer comes round, put three effects up for a vote instead of
        /// firing one at random. Chat votes with "1"-"3" (or "!vote 1-3") and the winner happens.
        /// </summary>
        public bool ChaosVote { get; set; }

        /// <summary>How long a chaos vote stays open.</summary>
        public int VoteSeconds { get; set; } = 30;

        /// <summary>
        /// How far back "Rewind" can go, in seconds (0 = off). The emulator has to snapshot
        /// itself every couple of seconds to make this possible, so it is off unless asked for.
        /// </summary>
        public int RewindSeconds { get; set; }

        /// <summary>Where EmuHawk.exe is, for the "Start BizHawk" button (empty until picked).</summary>
        public string EmuHawkPath { get; set; } = string.Empty;

        /// <summary>Look Outside's folder, for installing its plugin (empty until picked).</summary>
        public string LookOutsideFolder { get; set; } = string.Empty;

        /// <summary>Per-effect overrides, keyed by catalog id.</summary>
        public List<GameEffectOption> Options { get; set; } = new();

        /// <summary>Per-game memory pokes.</summary>
        public List<GameRomProfile> Profiles { get; set; } = new();

        /// <summary>
        /// Packs whose effects chat can buy with their own commands (Tavern Control), by pack
        /// id. Off until the streamer switches a game on, so adding packs never surprises anyone.
        /// </summary>
        public List<string> LivePacks { get; set; } = new();

        /// <summary>Tavern Control choices per pack effect (on/off, command, price).</summary>
        public List<PackEffectChoice> PackChoices { get; set; } = new();

        /// <summary>Tavern Control's id for the any-game effects (see TavernMenuService.AnyGame).</summary>
        public const string AnyGameId = "anygame";

        /// <summary>
        /// The any-game effects are for sale with their commands from the start — they work in
        /// every game, so there's nothing to set up. This is the streamer switching them off.
        /// </summary>
        public bool AnyGameOff { get; set; }

        /// <summary>Per-game changes to the Any game effects (Tavern Control, a game's "Any game effects here").</summary>
        public List<GameAnyOverride> AnyGameOverrides { get; set; } = new();

        public GameAnyOverride? OverrideFor(string game) =>
            AnyGameOverrides.FirstOrDefault(o => string.Equals(o.Game, game, StringComparison.OrdinalIgnoreCase));

        /// <summary>
        /// Before v1.0.103 a game that changed anything about an Any game effect (its command,
        /// say) kept that effect's price too, so a new ★ Any game price never reached it. A
        /// stored price that's the same as ★ Any game's is put back to following it: nothing
        /// costs anything different today, and the next change made in ★ Any game gets there.
        /// </summary>
        public void FollowAnyGamePrices()
        {
            foreach (var ov in AnyGameOverrides)
                foreach (var c in ov.Choices.Where(c => c.Price >= 0))
                {
                    var global = PackChoices.FirstOrDefault(g => string.Equals(g.Id, c.Id, StringComparison.OrdinalIgnoreCase));
                    var price = global?.Price ?? PackEffectChoice.DefaultPrice;
                    var gems = global?.Gems ?? false;
                    if (c.Price == price && c.Gems == gems) { c.Price = PackEffectChoice.FollowPrice; c.Gems = false; }
                }
        }

        /// <summary>The Sacred Stones hacks whose copies of its effects were split off.</summary>
        public static readonly string[] Fe8Hacks = { "andaron", "rebellion" };

        /// <summary>Set once the hacks' copies of the Sacred Stones effects have their own choices.</summary>
        public bool Fe8HacksSplit { get; set; }

        /// <summary>
        /// Andaron Saga and Rebellion Saga used to share the Sacred Stones effects' ids (fe8_1 …),
        /// so a price set in one was the price in all three. Their copies now have ids of their
        /// own (andaron_fe8_1 …). Once, each hack's copy gets what was set under the shared id
        /// (price, gems, command, on/off, alert), so nothing costs anything different today;
        /// from then on each game keeps its own.
        /// </summary>
        public void SplitFe8HackChoices()
        {
            if (Fe8HacksSplit) return;
            foreach (var old in PackChoices.Where(c => c.Id.StartsWith("fe8_", StringComparison.OrdinalIgnoreCase)).ToList())
                foreach (var hack in Fe8Hacks)
                {
                    var id = hack + "_" + old.Id;
                    if (PackChoices.Any(c => string.Equals(c.Id, id, StringComparison.OrdinalIgnoreCase))) continue;
                    PackChoices.Add(new PackEffectChoice
                    {
                        Id = id, Enabled = old.Enabled, Command = old.Command, Price = old.Price, Gems = old.Gems,
                        SoundPath = old.SoundPath, VideoPath = old.VideoPath, Volume = old.Volume,
                        MoreSounds = old.MoreSounds.ToList(), MoreVideos = old.MoreVideos.ToList(),
                        MediaInOrder = old.MediaInOrder, MorePhrases = old.MorePhrases.ToList(),
                        OneCommand = old.OneCommand,
                        Seconds = old.Seconds,
                    });
                }
            Fe8HacksSplit = true;
        }

        public bool IsPackLive(string packId) =>
            string.Equals(packId, AnyGameId, StringComparison.OrdinalIgnoreCase)
                ? !AnyGameOff
                : LivePacks.Any(p => string.Equals(p, packId, StringComparison.OrdinalIgnoreCase));

        /// <summary>
        /// The choice for one pack effect, filled in with the defaults if the streamer never
        /// touched it: on if the pack ships it on, a command made from its name, 100 points.
        /// Returns a detached copy when there's no stored entry — store it to keep changes.
        /// </summary>
        public PackEffectChoice ChoiceFor(GameMemoryEffect packPoke)
        {
            var hit = PackChoices.FirstOrDefault(c =>
                string.Equals(c.Id, packPoke.Id, StringComparison.OrdinalIgnoreCase));
            var c = hit ?? new PackEffectChoice { Id = packPoke.Id, Enabled = packPoke.Enabled };
            if (string.IsNullOrWhiteSpace(c.Command)) c.Command = PackEffectChoice.CommandFrom(packPoke.Label);
            return c;
        }

        /// <summary>
        /// A pack effect or poke as it will run: with the length set in Tavern Control, if one was
        /// set. The same object back when nothing changes. Work out its command and price from the
        /// original (<see cref="ChoiceFor"/>), not from this.
        /// </summary>
        public GameMemoryEffect Effective(GameMemoryEffect p)
        {
            if (!p.HasDuration) return p;
            var hit = PackChoices.FirstOrDefault(c => string.Equals(c.Id, p.Id, StringComparison.OrdinalIgnoreCase));
            if (hit is not { Seconds: > 0 } || Math.Abs(hit.Seconds - p.DurationSeconds) < 0.05) return p;
            return p.WithDuration(hit.Seconds);
        }

        public GameEffectOption OptionFor(string id)
        {
            var hit = Options.FirstOrDefault(o =>
                string.Equals(o.Id, id, StringComparison.OrdinalIgnoreCase));
            if (hit != null) return hit;
            var fresh = new GameEffectOption { Id = id };
            Options.Add(fresh);
            return fresh;
        }
    }

    /// <summary>
    /// The effects the Lua script knows how to carry out. Adding one here means adding a
    /// handler of the same id in bizhawk/gamehunter.lua — the id is the contract between
    /// the two halves.
    /// </summary>
    public static class GameEffectCatalog
    {
        public static readonly List<GameEffectDef> All = new()
        {
            // ---- controller ----
            new() { Id = "invert_controls", Label = "Invert controls", Kind = GameEffectKind.Input,
                    Group = "dpad", Seconds = 15,
                    Blurb = "Left is right and up is down, for everything on the d-pad." },
            new() { Id = "mirror_dpad", Label = "Mirror left/right", Kind = GameEffectKind.Input,
                    Group = "dpad", Seconds = 20,
                    Blurb = "Only left and right swap — subtler, and somehow worse." },
            new() { Id = "block_button", Label = "Take a button away", Kind = GameEffectKind.Input,
                    Group = "block", Seconds = 15, ArgsHint = "btn=A",
                    Blurb = "That button stops working. Jumping is optional now." },
            new() { Id = "hold_button", Label = "Hold a button down", Kind = GameEffectKind.Input,
                    Group = "hold", Seconds = 10, ArgsHint = "btn=B",
                    Blurb = "The button is held for them whether they like it or not." },
            new() { Id = "drunk", Label = "Drunk mode", Kind = GameEffectKind.Input,
                    Group = "input", Seconds = 15,
                    Blurb = "Random extra inputs land on top of whatever they're pressing." },
            new() { Id = "input_lag", Label = "Input lag", Kind = GameEffectKind.Input,
                    Group = "input", Seconds = 20, ArgsHint = "frames=6",
                    Blurb = "Every press arrives a few frames late, like a bad connection." },
            new() { Id = "no_inputs", Label = "Drop the controller", Kind = GameEffectKind.Input,
                    Group = "input", Seconds = 5,
                    Blurb = "Nothing they press reaches the game. Short, on purpose." },
            new() { Id = "swap_buttons", Label = "Swap the buttons", Kind = GameEffectKind.Input,
                    Group = "buttons", Seconds = 15,
                    Blurb = "A does B's job and B does A's (X and Y swap too). Stacks with Invert controls." },
            new() { Id = "mash_button", Label = "Button mash", Kind = GameEffectKind.Input,
                    Group = "hold", Seconds = 10, ArgsHint = "btn=A",
                    Blurb = "Chat presses the button over and over for them. Jump. Jump. Jump." },
            new() { Id = "cant_stop", Label = "Can't stop running", Kind = GameEffectKind.Input,
                    Group = "dpad", Seconds = 8, ArgsHint = "dir=Right",
                    Blurb = "One direction is held down and the way back is gone. Add run=B to hold run too." },

            // ---- speed ----
            new() { Id = "slow_mo", Label = "Slow motion", Kind = GameEffectKind.Speed,
                    Group = "speed", Seconds = 15, ArgsHint = "percent=50",
                    Blurb = "The whole game runs at half pace." },
            new() { Id = "hyper", Label = "Hyper speed", Kind = GameEffectKind.Speed,
                    Group = "speed", Seconds = 10, ArgsHint = "percent=200",
                    Blurb = "Double speed. Good luck." },
            new() { Id = "freeze", Label = "Freeze the game", Kind = GameEffectKind.Speed,
                    Group = "speed", Seconds = 3,
                    Blurb = "Pauses the emulator for a few seconds mid-action." },

            // ---- screen ----
            new() { Id = "blackout", Label = "Blackout", Kind = GameEffectKind.Screen,
                    Group = "screen", Seconds = 5,
                    Blurb = "The screen goes dark. The game does not stop." },
            new() { Id = "fog", Label = "Fog the screen", Kind = GameEffectKind.Screen,
                    Group = "screen", Seconds = 20,
                    Blurb = "Patches of the screen are covered up, like a dirty window." },
            new() { Id = "censor", Label = "Censor bars", Kind = GameEffectKind.Screen,
                    Group = "screen", Seconds = 15,
                    Blurb = "Black bars across the middle of the picture." },
            new() { Id = "big_image", Label = "Slap an image on screen", Kind = GameEffectKind.Screen,
                    Group = "screen", Seconds = 8, ArgsHint = @"path=C:\pics\lizard.png",
                    Blurb = "Drops a picture over the game for a few seconds." },
            new() { Id = "message", Label = "Banner message", Kind = GameEffectKind.Screen,
                    Group = "", Seconds = 0, ArgsHint = "text=hello",
                    Blurb = "A line of text across the top of the emulator." },
            new() { Id = "darkness", Label = "Lights out", Kind = GameEffectKind.Screen,
                    Group = "screen", Seconds = 15, ArgsHint = "size=30",
                    Blurb = "Dark everywhere except a small circle in the middle of the screen." },
            new() { Id = "flip_screen", Label = "Upside-down screen", Kind = GameEffectKind.Screen,
                    Group = "flip", Seconds = 15,
                    Blurb = "The picture turns upside down. The controls don't." },
            new() { Id = "mirror_screen", Label = "Mirror the screen", Kind = GameEffectKind.Screen,
                    Group = "flip", Seconds = 15,
                    Blurb = "The picture flips left to right. The controls stay put, unless you add Mirror left/right." },
            new() { Id = "gameboy", Label = "Game Boy mode", Kind = GameEffectKind.Screen,
                    Group = "tint", Seconds = 20,
                    Blurb = "A pea-green wash over everything, like it's 1989." },

            // ---- audio / window ----
            new() { Id = "mute_game", Label = "Mute the game", Kind = GameEffectKind.Audio,
                    Group = "audio", Seconds = 15,
                    Blurb = "Game audio off. Your mic and alerts are untouched." },
            new() { Id = "tiny_window", Label = "Shrink the window", Kind = GameEffectKind.Window,
                    Group = "window", Seconds = 15,
                    Blurb = "Emulator window drops to its smallest size." },
            new() { Id = "huge_window", Label = "Blow up the window", Kind = GameEffectKind.Window,
                    Group = "window", Seconds = 15,
                    Blurb = "Emulator window jumps to a silly size." },

            // ---- savestates ----
            new() { Id = "checkpoint", Label = "Set a checkpoint", Kind = GameEffectKind.State,
                    Group = "", Seconds = 0,
                    Blurb = "Quietly snapshots the game so chat can send them back to it." },
            new() { Id = "rewind", Label = "Rewind", Kind = GameEffectKind.State,
                    Group = "", Seconds = 0, ArgsHint = "seconds=10",
                    Blurb = "Jumps back to how things were a few seconds ago." },
            new() { Id = "load_checkpoint", Label = "Back to the checkpoint", Kind = GameEffectKind.State,
                    Group = "", Seconds = 0,
                    Blurb = "Sends them back to the last checkpoint." },
            new() { Id = "reboot", Label = "Reset the game", Kind = GameEffectKind.State,
                    Group = "", Seconds = 0, Destructive = true,
                    Blurb = "Reboots the core. Everything since the last save is gone." },

            // ---- what the console draws ----
            new() { Id = "no_sprites", Label = "Hide the sprites", Kind = GameEffectKind.Screen,
                    Group = "layers", Seconds = 10,
                    Blurb = "Everything the console draws as a sprite vanishes — the player, the enemies, the lot. Background stays. (NES)" },
            new() { Id = "no_background", Label = "Hide the background", Kind = GameEffectKind.Screen,
                    Group = "layers", Seconds = 10,
                    Blurb = "The level disappears and everyone floats in the void. Sprites stay. (NES)" },

            // ---- per-game ----
            new() { Id = "write_mem", Label = "Poke memory", Kind = GameEffectKind.Memory,
                    Group = "", Seconds = 0, ArgsHint = "addr=0x7E0019,value=2,size=1",
                    Blurb = "Writes a value straight into the game's RAM (per-game setup)." },
        };

        public static GameEffectDef? Find(string? id) =>
            string.IsNullOrWhiteSpace(id) ? null
                : All.FirstOrDefault(e => string.Equals(e.Id, id, StringComparison.OrdinalIgnoreCase));

        public static IEnumerable<GameEffectDef> OfKind(GameEffectKind kind) => All.Where(e => e.Kind == kind);
    }
}
