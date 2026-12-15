using System;
using System.Collections.Generic;
using System.Linq;

namespace GameTracker.Models
{
    // Ready-made packs for Game Boy and Game Boy Color games. Addresses are offsets into
    // BizHawk's "WRAM" domain rather than the bus, so banked RAM (the Color's D000-DFFF,
    // which the game switches between eight banks) is reached whichever bank is showing:
    // C000-CFFF is 0x0000-0x0FFF, and bank n of D000-DFFF is n×0x1000 plus the offset.
    // Bank 1 — where almost everything lives — so comes out as the address minus 0xC000.
    //
    // Each pack was tried in BizHawk 2.11 (Gambatte core) against the dump named in its
    // note: every poke fired through the app and the real script from a saved state, the
    // writes checked, and the ones that can be seen followed into the game.
    public static partial class GamePackCatalog
    {
        private const string Wram = "WRAM";

        /// <summary>A WRAM offset from the address the disassemblies use (bank 1 for D000-DFFF unless told).</summary>
        private static long W(long addr, int bank = 1) =>
            addr < 0xD000 ? addr - 0xC000 : bank * 0x1000L + (addr - 0xD000);

        private static GameMemoryEffect Gb(string label, long addr, long value, int size = 1, bool be = true,
            string op = "set", int min = 0, int max = 0, string extra = "", double seconds = 0,
            bool hold = false, string values = "", string note = "", bool enabled = true, int bank = 1) =>
            new()
            {
                Label = label,
                Domain = Wram,
                Address = "0x" + W(addr, bank).ToString("X4"),
                Value = value,
                Size = size,
                BigEndian = be && size > 1,
                Op = op,
                Min = min,
                Max = max,
                Extra = extra,
                Seconds = seconds,
                Hold = hold,
                Values = values,
                Note = note,
                Enabled = enabled,
            };

        /// <summary>"0x1348:0x99;0x1349:0x99" from (address, value) pairs, addresses as the disassemblies give them.</summary>
        private static string GbAlso(params (long addr, string value)[] writes) =>
            string.Join(";", writes.Select(w => "0x" + W(w.addr).ToString("X4") + ":" + w.value));

        private static string GbFrom(long addr) => "@0x" + W(addr).ToString("X4");

        /// <summary>The same field for each of the six party Pokémon.</summary>
        private static string Party(long first, int stride, int field, Func<long, string> value, int skip = 0) =>
            GbAlso(Enumerable.Range(skip, 6 - skip).Select(i => (first + i * stride + field, value(first + i * stride))).ToArray());

        private static GamePack GbPack(string id, string name, string match, string systems, string note,
                                       List<GameMemoryEffect> pokes, params string[] avoid)
        {
            for (int i = 0; i < pokes.Count; i++) pokes[i].Id = id + "_" + (i + 1);
            return new GamePack { Id = id, Name = name, System = systems, Match = match, Avoid = avoid, Note = note, Pokes = pokes };
        }

        // Status byte, the same in both generations: bits 0-2 are turns of sleep left.
        private const int Asleep = 0x03, Poisoned = 0x08, Burned = 0x10, Frozen = 0x20, Paralyzed = 0x40;

        // -----------------------------------------------------------------
        //  Pokémon Red / Blue
        // -----------------------------------------------------------------
        // pret/pokered's symbol file (built from the same ROM), tried in "Pokemon - Red
        // Version (USA, Europe)". Blue's RAM is laid out the same. Money and game-corner
        // coins are kept as decimal digits (BCD), so they are set rather than counted.
        private static GamePack PokemonRedBlue()
        {
            const long Money = 0xD347, Coins = 0xD5A4, Badges = 0xD356, Repel = 0xD0DB, Bag = 0xD31E;
            const long Mon1 = 0xD16B; const int Mon = 0x2C, Hp = 0x01, Status = 0x04, MaxHp = 0x22;
            const long BattleHp = 0xD015, BattleMax = 0xD023, BattleStatus = 0xD018, BattlePp = 0xD02D;
            const long FoeHp = 0xCFE6, FoeMax = 0xCFF4, FoeStatus = 0xCFE9;
            const long MyAtk = 0xCD1A, MySpd = 0xCD1C, FoeAcc = 0xCD32, FoeEva = 0xCD33;   // stat stages: 7 is normal, 1-13

            string Heal() => Party(Mon1, Mon, Hp, b => GbFrom(b + MaxHp));
            GameMemoryEffect AllStatus(string label, int v, string note = "") =>
                Gb(label, Mon1 + Status, v, extra: Party(Mon1, Mon, Status, _ => Hex(v), skip: 1), note: note);

            var pokes = new List<GameMemoryEffect>
            {
                Gb("Max out money (₽999,999)", Money, 0x99, extra: GbAlso((Money + 1, "0x99"), (Money + 2, "0x99"))),
                Gb("Take all the money", Money, 0, extra: GbAlso((Money + 1, "0"), (Money + 2, "0"))),
                Gb("Fill the coin case (9,999)", Coins, 0x9999, size: 2),
                Gb("Heal the party", Mon1 + Hp, 0, size: 2, op: "or", extra: Heal(), note: "Every Pokémon in the party back to full HP."),
                AllStatus("Cure the party", 0, "Clears poison, burns, sleep, freezing and paralysis."),
                AllStatus("Poison the party", Poisoned, "Poisoned Pokémon lose HP as you walk, too."),
                AllStatus("Paralyze the party", Paralyzed),
                AllStatus("Put the party to sleep", Asleep),
                Gb("Repel (200 steps)", Repel, 200),
                Gb("Give a random badge", Badges, 1, op: "or", values: "1,2,4,8,16,32,64,128",
                    note: "One of the eight badges, picked at random (nothing new if it's one they have)."),
                Gb("First bag item becomes 5 Rare Candies", Bag, 0x28, extra: GbAlso((Bag + 1, "5")),
                    note: "Whatever sits at the top of the bag turns into Rare Candies. Needs at least one item in the bag."),
                Gb("First bag item becomes a Master Ball", Bag, 0x01, extra: GbAlso((Bag + 1, "1")),
                    note: "Whatever sits at the top of the bag turns into one Master Ball. Needs at least one item in the bag."),
                // ---- in battle ----
                Gb("Heal your Pokémon (battle)", BattleHp, 0, size: 2, op: "or", extra: GbAlso((BattleHp, GbFrom(BattleMax))),
                    note: "In battle: the Pokémon out now back to full HP."),
                Gb("Your Pokémon to 1 HP (battle)", BattleHp, 1, size: 2),
                Gb("Heal the enemy (battle)", FoeHp, 0, size: 2, op: "or", extra: GbAlso((FoeHp, GbFrom(FoeMax)))),
                Gb("Enemy to 1 HP (battle)", FoeHp, 1, size: 2, note: "In battle: one more hit and it faints — or it's easy to catch."),
                Gb("Poison the enemy (battle)", FoeStatus, Poisoned),
                Gb("Paralyze the enemy (battle)", FoeStatus, Paralyzed),
                Gb("Put the enemy to sleep (battle)", FoeStatus, Asleep),
                Gb("Burn your Pokémon (battle)", BattleStatus, Burned),
                Gb("Sharply raise your Attack (battle)", MyAtk, 2, op: "add", max: 13, note: "Two stages up, as Swords Dance."),
                Gb("Max out your Speed (battle)", MySpd, 13),
                Gb("Enemy's accuracy down (battle)", FoeAcc, 2, op: "sub", min: 1, note: "Two stages down, as Sand-Attack twice."),
                Gb("Enemy's evasion way up (battle)", FoeEva, 13, note: "Six stages: your moves will mostly miss."),
                Gb("Drain your PP (battle)", BattlePp, 0, extra: GbAlso((BattlePp + 1, "0"), (BattlePp + 2, "0"), (BattlePp + 3, "0")),
                    note: "In battle: the Pokémon out now has no PP left on any move — Struggle time."),
            };
            return GbPack("pkrb", "Pokémon Red / Blue", "pokemonredversion|pokemonblueversion", "GB,GBC,SGB",
                "Taken from pret's pokered symbol file and tried in \"Pokemon - Red Version (USA, Europe)\" (Blue's RAM is the same). " +
                "The battle ones only do something in a battle.",
                pokes);
        }

        // -----------------------------------------------------------------
        //  Pokémon Crystal
        // -----------------------------------------------------------------
        // pret/pokecrystal's symbol file for the revision BizHawk calls "(Rev A)" (No-Intro's
        // "Rev 1"), tried in that dump. Money is a plain three-byte number here.
        private static GamePack PokemonCrystal()
        {
            const long Money = 0xD84E, Coins = 0xD855, Johto = 0xD857, Kanto = 0xD858, Repel = 0xDCA1, Bag = 0xD893;
            const long Mon1 = 0xDCDF; const int Mon = 0x30, Status = 0x20, Hp = 0x22, MaxHp = 0x24;
            const long BattleHp = 0xC63C, BattleMax = 0xC63E, BattleStatus = 0xC63A, BattlePp = 0xC634;
            const long FoeHp = 0xD216, FoeMax = 0xD218, FoeStatus = 0xD214;
            const long MyAtk = 0xC6CC, MySpd = 0xC6CE, FoeAcc = 0xC6D9, FoeEva = 0xC6DA;   // 7 is normal, 1-13
            const long Weather = 0xC70A, WeatherTurns = 0xC70B;

            string Heal() => Party(Mon1, Mon, Hp, b => GbFrom(b + MaxHp));
            GameMemoryEffect AllStatus(string label, int v, string note = "") =>
                Gb(label, Mon1 + Status, v, extra: Party(Mon1, Mon, Status, _ => Hex(v), skip: 1), note: note);
            GameMemoryEffect Sky(string label, int kind) =>
                Gb(label, Weather, kind, extra: GbAlso((WeatherTurns, "5")), note: "In battle: five turns of it.");

            var pokes = new List<GameMemoryEffect>
            {
                Gb("Max out money (₽999,999)", Money, 0x0F, extra: GbAlso((Money + 1, "0x42"), (Money + 2, "0x3F"))),
                Gb("Take all the money", Money, 0, extra: GbAlso((Money + 1, "0"), (Money + 2, "0"))),
                Gb("Fill the coin case (9,999)", Coins, 9999, size: 2),
                Gb("Heal the party", Mon1 + Hp, 0, size: 2, op: "or", extra: Heal(), note: "Every Pokémon in the party back to full HP."),
                AllStatus("Cure the party", 0, "Clears poison, burns, sleep, freezing and paralysis."),
                AllStatus("Poison the party", Poisoned, "Poisoned Pokémon lose HP as you walk, too."),
                AllStatus("Paralyze the party", Paralyzed),
                AllStatus("Put the party to sleep", Asleep),
                Gb("Repel (200 steps)", Repel, 200),
                Gb("Give a random Johto badge", Johto, 1, op: "or", values: "1,2,4,8,16,32,64,128"),
                Gb("Give a random Kanto badge", Kanto, 1, op: "or", values: "1,2,4,8,16,32,64,128"),
                Gb("First bag item becomes 5 Rare Candies", Bag, 0x20, extra: GbAlso((Bag + 1, "5")),
                    note: "Whatever sits at the top of the Items pocket turns into Rare Candies. Needs at least one item there."),
                // ---- in battle ----
                Gb("Heal your Pokémon (battle)", BattleHp, 0, size: 2, op: "or", extra: GbAlso((BattleHp, GbFrom(BattleMax)))),
                Gb("Your Pokémon to 1 HP (battle)", BattleHp, 1, size: 2),
                Gb("Heal the enemy (battle)", FoeHp, 0, size: 2, op: "or", extra: GbAlso((FoeHp, GbFrom(FoeMax)))),
                Gb("Enemy to 1 HP (battle)", FoeHp, 1, size: 2, note: "In battle: one more hit and it faints — or it's easy to catch."),
                Gb("Poison the enemy (battle)", FoeStatus, Poisoned),
                Gb("Paralyze the enemy (battle)", FoeStatus, Paralyzed),
                Gb("Put the enemy to sleep (battle)", FoeStatus, Asleep),
                Gb("Burn your Pokémon (battle)", BattleStatus, Burned),
                Gb("Sharply raise your Attack (battle)", MyAtk, 2, op: "add", max: 13),
                Gb("Max out your Speed (battle)", MySpd, 13),
                Gb("Enemy's accuracy down (battle)", FoeAcc, 2, op: "sub", min: 1),
                Gb("Enemy's evasion way up (battle)", FoeEva, 13),
                Gb("Drain your PP (battle)", BattlePp, 0, extra: GbAlso((BattlePp + 1, "0"), (BattlePp + 2, "0"), (BattlePp + 3, "0"))),
                Sky("Rain (battle)", 1),
                Sky("Harsh sunlight (battle)", 2),
                Sky("Sandstorm (battle)", 3),
            };
            return GbPack("pkc", "Pokémon Crystal", "pokemoncrystal", "GBC,GB",
                "Taken from pret's pokecrystal symbol file and tried in \"Pokemon - Crystal Version (USA, Europe) (Rev 1)\" " +
                "(BizHawk calls it Rev A). The first release may differ — try ▶ first. The battle ones only do something in a battle.",
                pokes);
        }
        // -----------------------------------------------------------------
        //  The Legend of Zelda: Link's Awakening DX
        // -----------------------------------------------------------------
        // The zladx disassembly's WRAM map (src/constants/memory/wram.asm), tried in "Legend of
        // Zelda, The - Link's Awakening DX (USA, Europe) (Rev 2)". Health is in eighths of a
        // heart. Rupees go through the game's own add and take counters, so the wallet counts
        // up or down on screen just as when Link picks some up.
        private static GamePack LinksAwakeningDx()
        {
            const long Health = 0xDB5A, MaxHearts = 0xDB5B, AddRupees = 0xDB90, TakeRupees = 0xDB92;
            const long AddHealth = 0xDB93, TakeHealth = 0xDB94;
            const long Bombs = 0xDB4D, MaxBombs = 0xDB77, Arrows = 0xDB45, MaxArrows = 0xDB78, Powder = 0xDB4C, MaxPowder = 0xDB76;
            const long Sword = 0xDB4E, Shield = 0xDB44, Bracelet = 0xDB43, Tunic = 0xDC0F;

            var pokes = new List<GameMemoryEffect>
            {
                Gb("Give 50 rupees", AddRupees, 50),
                Gb("Give 200 rupees", AddRupees, 200),
                Gb("Take 50 rupees", TakeRupees, 50, note: "The wallet counts down; it stops at zero."),
                Gb("Restore health", AddHealth, 0x80, note: "Fills every heart, counting up as a fairy does."),
                Gb("Take a heart", TakeHealth, 8),
                Gb("Take three hearts", TakeHealth, 24),
                Gb("Kill Link", Health, 0, note: "Link falls; a fairy in a bottle saves him."),
                Gb("Give a heart container", MaxHearts, 1, op: "add", max: 14, extra: GbAlso((AddHealth, "8"))),
                Gb("Take a heart container", MaxHearts, 1, op: "sub", min: 3),
                Gb("Refill bombs", Bombs, 0, op: "or", extra: GbAlso((Bombs, GbFrom(MaxBombs))), note: "Only shows once Link has bombs."),
                Gb("Take the bombs", Bombs, 0),
                Gb("Refill arrows", Arrows, 0, op: "or", extra: GbAlso((Arrows, GbFrom(MaxArrows))), note: "Only shows once Link has the bow."),
                Gb("Refill magic powder", Powder, 0, op: "or", extra: GbAlso((Powder, GbFrom(MaxPowder)))),
                Gb("Wooden sword (2 min)", Sword, 1, seconds: 120, note: "Back to the first sword for a while; nothing if he has none."),
                Gb("Lend the Level 2 sword (2 min)", Sword, 2, seconds: 120),
                Gb("Lend the mirror shield (2 min)", Shield, 2, seconds: 120),
                Gb("Lend the power bracelet L2 (2 min)", Bracelet, 2, seconds: 120),
                Gb("Red tunic (2 min)", Tunic, 1, seconds: 120, hold: true, note: "Red: Link hits twice as hard."),
                Gb("Blue tunic (2 min)", Tunic, 2, seconds: 120, hold: true, note: "Blue: Link takes half damage."),
            };
            return GbPack("ladx", "Link's Awakening DX", "linksawakeningdx", "GBC,GB",
                "Taken from the zladx disassembly and tried in \"Legend of Zelda, The - Link's Awakening DX (USA, Europe) (Rev 2)\". " +
                "Other revisions may differ — try ▶ first.",
                pokes);
        }

        // -----------------------------------------------------------------
        //  The Legend of Zelda: Oracle of Ages / Oracle of Seasons
        // -----------------------------------------------------------------
        // The oracles-disasm WRAM map (include/wram.s), which gives both games' addresses.
        // Health is in quarter hearts. Rupees, bombs and seeds are kept as decimal digits
        // (BCD), so they are set rather than counted.
        private static List<GameMemoryEffect> OraclePokes(bool seasons)
        {
            long A(long ages, long sea) => seasons ? sea : ages;
            long health = A(0xC6AA, 0xC6A2), max = A(0xC6AB, 0xC6A3), rupees = A(0xC6AD, 0xC6A5);
            long shield = A(0xC6AF, 0xC6A9), bombs = A(0xC6B0, 0xC6AA), maxBombs = A(0xC6B1, 0xC6AB), sword = A(0xC6B2, 0xC6AC);
            long bombchus = A(0xC6B3, 0xC6AD), ember = A(0xC6B9, 0xC6B5), gasha = A(0xC6BE, 0xC6BA);
            long die = A(0xCDD5, 0xCC34);     // "write anything here to make Link die"

            var pokes = new List<GameMemoryEffect>
            {
                Gb("Max out rupees (999)", rupees, 0x0999, size: 2, be: false),
                Gb("Take all the rupees", rupees, 0, size: 2, be: false),
                Gb("Restore health", health, 0, op: "or", extra: GbAlso((health, GbFrom(max)))),
                Gb("Take a heart", health, 4, op: "sub", min: 1, note: "Never below a quarter heart: this one can't kill."),
                Gb("Down to a quarter heart", health, 1),
                Gb("Kill Link", health, 0, extra: GbAlso((die, "1")), note: "Link falls; a fairy in a bottle or a ring may save him."),
                Gb("Give a heart container", max, 4, op: "add", max: 56, extra: GbAlso((health, "+4"))),
                Gb("Take a heart container", max, 4, op: "sub", min: 12, extra: GbAlso((health, GbFrom(max)))),
                Gb("Ten bombs", bombs, 0x10, note: "Shows once Link has bombs; more than his bag holds is fine."),
                Gb("Refill bombs", bombs, 0, op: "or", extra: GbAlso((bombs, GbFrom(maxBombs)))),
                Gb("Take the bombs", bombs, 0),
                Gb("Ten bombchus", bombchus, 0x10),
                Gb("Twenty of every seed", ember, 0x20, extra: string.Join(";", Enumerable.Range(1, 4).Select(i => "0x" + W(ember + i).ToString("X4") + ":0x20")),
                    note: "Ember, scent, pegasus, gale and mystery seeds: only the kinds Link can use show up."),
                Gb("Take the seeds", ember, 0, extra: string.Join(";", Enumerable.Range(1, 4).Select(i => "0x" + W(ember + i).ToString("X4") + ":0"))),
                Gb("Five gasha seeds", gasha, 0x05),
                Gb("Wooden sword (2 min)", sword, 1, seconds: 120, note: "Back to the first sword for a while; nothing if he has none."),
                Gb("Lend the noble sword (2 min)", sword, 2, seconds: 120),
                Gb("Lend the mirror shield (2 min)", shield, 3, seconds: 120),
            };
            if (seasons)
            {
                long ore = 0xC6A7, season = 0xCC4E;
                pokes.Insert(2, Gb("Max out ore chunks (999)", ore, 0x0999, size: 2, be: false));
                pokes.Add(Gb("Make it winter", season, 3, note: "From the next screen Link walks into."));
                pokes.Add(Gb("Make it summer", season, 1, note: "From the next screen Link walks into."));
                pokes.Add(Gb("Random season", season, 0, values: "0,1,2,3", note: "Spring, summer, autumn or winter, from the next screen."));
            }
            return pokes;
        }

        private static GamePack OracleOfAges() =>
            GbPack("ooa", "Oracle of Ages", "oracleofages", "GBC",
                "Taken from the oracles-disasm RAM map and tried in \"Legend of Zelda, The - Oracle of Ages (USA, Australia)\".",
                OraclePokes(seasons: false));

        private static GamePack OracleOfSeasons() =>
            GbPack("oos", "Oracle of Seasons", "oracleofseasons", "GBC",
                "Taken from the oracles-disasm RAM map and tried in \"Legend of Zelda, The - Oracle of Seasons (USA, Australia)\". " +
                "A new season shows from the next screen Link walks into.",
                OraclePokes(seasons: true));
    }
}
