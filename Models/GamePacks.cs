using System;
using System.Collections.Generic;
using System.Linq;

namespace GameTracker.Models
{
    /// <summary>
    /// A ready-made set of memory pokes for one game, so a streamer doesn't have to go
    /// address-hunting before chat can do anything interesting. Adding a pack copies its
    /// pokes into the profile for the ROM that's loaded — from then on they're the
    /// streamer's own, to rename, retune or throw away.
    ///
    /// Addresses in a pack are only ever as good as the dump they were written against,
    /// which is why every pack says which version it was taken from and why the ▶ button
    /// exists. Nothing here is guesswork dressed up as fact: anything that couldn't be
    /// confirmed ships switched off, with "test me" in its name.
    /// </summary>
    public sealed class GamePack
    {
        public string Id { get; init; } = string.Empty;          // poke-id prefix, e.g. "smb3" (pokes are smb3_1, smb3_2…)
        public string Name { get; init; } = string.Empty;        // shown on the button
        public string System { get; init; } = string.Empty;      // BizHawk's system id, e.g. "NES"; "GB,GBC,SGB" for several
        public string Match { get; init; } = string.Empty;       // normalised substring of the game's name; "a|b" for either
        public string[] Avoid { get; init; } = Array.Empty<string>();   // ...unless it also has one of these (the sequels)
        public string Note { get; init; } = string.Empty;        // what to check before going live
        public List<GameMemoryEffect> Pokes { get; init; } = new();

        /// <summary>Letters and digits only, lowercased: ROM names are punctuated every which way.</summary>
        public static string Normalise(string? name) =>
            new string((name ?? string.Empty).Where(char.IsLetterOrDigit).ToArray()).ToLowerInvariant();

        public bool Fits(string? gameName, string? system)
        {
            var name = Normalise(gameName);
            return Match.Split('|').Any(m => m.Length > 0 && name.Contains(m)) &&
                   !Avoid.Any(a => name.Contains(a)) &&
                   (System.Length == 0 || System.Split(',').Any(s =>
                       string.Equals(s.Trim(), system, StringComparison.OrdinalIgnoreCase)));
        }
    }

    public static partial class GamePackCatalog
    {
        /// <summary>The pack for a game, or null when we have nothing for it.</summary>
        public static GamePack? For(string? gameName, string? system) =>
            All.FirstOrDefault(p => p.Fits(gameName, system));

        public static readonly List<GamePack> All = new()
        {
            Smb3(), SuperMarioWorld(), SuperMetroid(), LinkToThePast(), MegaManX(),
            SuperCastlevania4(), DonkeyKongCountry(),
            YoshisIsland(), KirbySuperStar(), MegaMan7(), DonkeyKongCountry2(), SuperGhoulsNGhosts(), ZombiesAteMyNeighbors(),
            EarthBound(), SuperMarioKart(), SuperMarioRpg(), DonkeyKongCountry3(), Bubsy(), SimCity(),
            KingsField(), SymphonyOfTheNight(), MegaMan8(), MegaManX4(), MegaManLegends(), Pepsiman(),
            Rayman(), ResidentEvil(), Spyro(), TonyHawk2(),
            AndaronSaga(), RebellionSaga(), FireEmblemSacredStones(),
            PokemonRedBlue(), PokemonCrystal(), PokemonFireRed(), PokemonEmerald(),
            LinksAwakeningDx(), OracleOfAges(), OracleOfSeasons(), MinishCap(), MetroidFusion(), WarioLand4(),
            MetroidZeroMission(), AriaOfSorrow(), HarmonyOfDissonance(), CircleOfTheMoon(),
            SuperMarioAdvance2(), SuperMarioAdvance4(), KirbyAmazingMirror(), KirbyNightmareInDreamLand(),
            SonicAdvance(), SonicAdvance2(), SonicAdvance3(), LinkToThePastGba(), ClassicZelda(), ClassicZelda2(),
            MegaManZero2(), MegaManZero3(), MegaManZero4(),
            FireEmblemBlazingBlade(), FinalFantasy4Advance(), GoldenSun(), PokemonRubySapphire(),
            FinalFantasy6Advance(), FinalFantasy5Advance(), MarioLuigiSuperstarSaga(), AdvanceWars(), AdvanceWars2(),
            GoldenSunLostAge(), FinalFantasyTacticsAdvance(),
            Warcraft2(), CommandAndConquer(), DragonQuest12(), LookOutside(),
        };

        /// <summary>The pack a poke id belongs to ("kf_3" → King's Field), or null.</summary>
        public static GamePack? OwnerOf(string? pokeId) =>
            string.IsNullOrWhiteSpace(pokeId) ? null
                : All.FirstOrDefault(p => p.Pokes.Any(x => string.Equals(x.Id, pokeId, StringComparison.OrdinalIgnoreCase)));

        // -----------------------------------------------------------------
        //  Super Mario Bros. 3
        // -----------------------------------------------------------------
        // Addresses from the Data Crystal RAM map and the Southbird disassembly, which is
        // built against the USA PRG1 dump ("Rev 1"). The two agree on everything used here
        // except where noted. PRG0 may differ — test with ▶ before you trust it.
        private static GamePack Smb3()
        {
            const int PlayerX = 0x0090, PlayerXHi = 0x0075, PlayerY = 0x00A2, PlayerYHi = 0x0087;
            const int Slot = 4;                                   // an object slot well clear of the first few

            var pokes = new List<GameMemoryEffect>
            {
                // ---- power-ups: $0578 is the documented "change the player's form" byte.
                // 01 small, 02 super, 03 fire, 04 raccoon, 05 frog, 06 tanooki, 07 hammer.
                New("Take their power-up", 0x0578, 1, label: "Back to little Mario"),
                New("Fire flower", 0x0578, 3),
                New("Raccoon leaf", 0x0578, 4),
                New("Tanooki suit", 0x0578, 6),
                New("Hammer suit", 0x0578, 7),
                Random("Random power-up", 0x0578, "2,3,4,5,6,7"),
                New("Frog suit (on land)", 0x0578, 5, enabled: false),

                // ---- lives: $0736 is Mario's life counter.
                Add("Give a life", 0x0736, 1, max: 99),
                Sub("Take a life", 0x0736, 1),
                Add("Give five lives", 0x0736, 5, max: 99, enabled: false),

                // ---- coins live in the cart's own RAM at $7DA2, which BizHawk reaches
                // through the System Bus domain rather than main RAM.
                Add("Give ten coins", 0x7DA2, 10, max: 99, domain: "System Bus"),
                Sub("Take ten coins", 0x7DA2, 10, domain: "System Bus"),

                // ---- kill them. Both tried in the real game (BizHawk 2.11, Rev 1): the
                // first is the "player is dying" byte, the second drops them off the bottom
                // of the screen, so it plays as falling down a pit.
                New("Kill them outright", 0x00F1, 1),
                New("Kill them (down a pit)", 0x00B4, 0xC0),

                // ---- the clock. $05EE-$05F0 are the three digits; zero all three and
                // time is up whichever order they're in. $05F3 freezes the countdown.
                Multi("Time's up!", 0x05EE, 0, "0x05EF:0;0x05F0:0"),
                Timed("Stop the clock", 0x05F3, 1, seconds: 20, hold: true),

                // ---- odds and ends that are plainly documented.
                Timed("Star power", 0x0553, 0xFF, seconds: 10, hold: true),
                New("Full P-meter", 0x03DD, 0x7F),
                Timed("No running", 0x03DD, 0, seconds: 15, hold: true,
                      label: "Pins the P-meter at nothing, so they can't build a run"),

                // ---- spawning something in front of them. Tried in the real game: a slot
                // marked 1 ("starting up") gets set up by the game itself, comes alive (2)
                // and walks. Only does anything inside a level.
                Spawn("Spawn an enemy", Slot),
            };

            for (int i = 0; i < pokes.Count; i++) pokes[i].Id = "smb3_" + (i + 1);

            return new GamePack
            {
                Id = "smb3",
                Name = "Super Mario Bros. 3",
                System = "NES",
                Match = "supermariobros3",
                Note = "Taken from the USA Rev 1 (PRG1) dump and tried in the real game. Another revision " +
                       "can move an address, so try each one with ▶ before chat gets it.",
                Pokes = pokes,
            };

            // ---- little builders, so the list above reads like a list ----
            GameMemoryEffect Base(string name, int addr, long value, bool enabled, string? domain, string? label) =>
                new()
                {
                    Label = name,
                    Address = "0x" + addr.ToString("X4"),
                    Value = value,
                    Size = 1,
                    Enabled = enabled,
                    Domain = domain ?? string.Empty,
                    Note = label ?? string.Empty,
                };

            GameMemoryEffect New(string name, int addr, long value, bool enabled = true,
                                 string? domain = null, string? label = null) =>
                Base(name, addr, value, enabled, domain, label);

            GameMemoryEffect Random(string name, int addr, string values) =>
                new()
                {
                    Label = name, Address = "0x" + addr.ToString("X4"), Value = 0, Size = 1,
                    Values = values,
                };

            GameMemoryEffect Add(string name, int addr, long by, int max = 0, string? domain = null,
                                 bool enabled = true) =>
                new()
                {
                    Label = name, Address = "0x" + addr.ToString("X4"), Value = by, Size = 1,
                    Op = "add", Max = max, Domain = domain ?? string.Empty, Enabled = enabled,
                };

            GameMemoryEffect Sub(string name, int addr, long by, string? domain = null) =>
                new()
                {
                    Label = name, Address = "0x" + addr.ToString("X4"), Value = by, Size = 1,
                    Op = "sub", Min = 0, Domain = domain ?? string.Empty,
                };

            GameMemoryEffect Multi(string name, int addr, long value, string extra) =>
                new()
                {
                    Label = name, Address = "0x" + addr.ToString("X4"), Value = value, Size = 1,
                    Extra = extra,
                };

            GameMemoryEffect Timed(string name, int addr, long value, double seconds,
                                   bool hold = false, string? label = null) =>
                new()
                {
                    Label = name, Address = "0x" + addr.ToString("X4"), Value = value, Size = 1,
                    Seconds = seconds, Hold = hold, Note = label ?? string.Empty,
                };

            // Object slot N: its id, and its position copied from the player's so it turns
            // up in front of them rather than wherever it was last time.
            //   id      $0671+N      x      $0091+N      x hi  $0076+N
            //   state   $0661+N      y      $00A3+N      y hi  $0088+N
            GameMemoryEffect Spawn(string name, int slot) =>
                new()
                {
                    Label = name,
                    Address = "0x" + (0x0671 + slot).ToString("X4"),
                    Values = "0x72,0x6C,0x6D,0x71,0x55,0x82",   // goomba, green/red koopa, spiny, bob-omb, boomerang bro
                    Size = 1,
                    Extra = string.Join(";", new[]
                    {
                        $"0x{0x0661 + slot:X4}:1",                        // "starting up": the game does the rest
                        $"0x{0x0076 + slot:X4}:@0x{PlayerXHi:X4}",        // same screen as the player
                        $"0x{0x0091 + slot:X4}:@0x{PlayerX:X4}+56",       // a little way in front
                        $"0x{0x0088 + slot:X4}:@0x{PlayerYHi:X4}",
                        $"0x{0x00A3 + slot:X4}:@0x{PlayerY:X4}",
                    }),
                };
        }
    }
}
