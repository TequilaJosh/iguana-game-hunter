using System;
using System.Collections.Generic;
using System.Linq;

namespace GameTracker.Models
{
    // Ready-made packs for Game Boy Advance games. Addresses are the console's own ("System
    // Bus": 0x02000000 is the start of EWRAM, 0x03000000 IWRAM), the same numbers the RAM
    // maps and decompilations use, so they can be checked against those directly.
    //
    // Each pack was tried in BizHawk 2.11 (mGBA core) against the dump named in its note:
    // every poke fired through the app and the real script from a saved state, the writes
    // checked, and the ones that can be seen followed into the game.
    public static partial class GamePackCatalog
    {
        private const string Bus = "System Bus";

        private static GameMemoryEffect Gba(string label, long addr, long value, int size = 1,
            string op = "set", int min = 0, int max = 0, string extra = "", double seconds = 0,
            bool hold = false, string values = "", string note = "", bool enabled = true) =>
            new()
            {
                Label = label,
                Domain = Bus,
                Address = "0x" + addr.ToString("X8"),
                Value = value,
                Size = size,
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

        /// <summary>The same field in a run of slots: "0x0202BE5F:@0x0202BE5E" and so on.
        /// <paramref name="value"/> is the text for each slot, given the slot's own base.</summary>
        private static string EachSlot(long first, int stride, int count, int field, Func<long, string> value, int skip = 0) =>
            string.Join(";", Enumerable.Range(skip, count - skip).Select(i =>
            {
                long b = first + (long)i * stride;
                return "0x" + (b + field).ToString("X8") + ":" + value(b);
            }));

        private static string At(long addr) => "@0x" + addr.ToString("X8");

        private static GamePack GbaPack(string id, string name, string match, string note,
                                        List<GameMemoryEffect> pokes, params string[] avoid)
        {
            for (int i = 0; i < pokes.Count; i++) pokes[i].Id = id + "_" + (i + 1);
            return new GamePack { Id = id, Name = name, System = "GBA", Match = match, Avoid = avoid, Note = note, Pokes = pokes };
        }

        // -----------------------------------------------------------------
        //  Pokémon FireRed and Emerald
        // -----------------------------------------------------------------
        // pret's pokefirered (rev 1) and pokeemerald symbol files. The party and the battle
        // tables sit at fixed addresses; money and the bag don't (the game moves its save
        // blocks around in memory on every map change, and money is encrypted), so they
        // aren't here. Struct layouts from pokeemerald's include/pokemon.h:
        //   party Pokémon (100 bytes): status +0x50 (u32), HP +0x56, max HP +0x58
        //   battler (0x58 bytes): stat stages +0x18 (6 = normal, 0-12), PP +0x24, HP +0x28,
        //   max HP +0x2C, status +0x4C. Battler 0 is yours, battler 1 the one you're facing.
        private static List<GameMemoryEffect> Gen3Pokes(long party, long battlers, long weather)
        {
            const int Mon = 100, Status = 0x50, Hp = 0x56, MaxHp = 0x58;
            const int Battler = 0x58, Stages = 0x18, Pp = 0x24, BHp = 0x28, BMax = 0x2C, BStatus = 0x4C;
            long me = battlers, foe = battlers + Battler;
            string Six(int field, Func<long, string> v, int skip = 0) => EachSlot(party, Mon, 6, field, v, skip);
            GameMemoryEffect AllStatus(string label, int v, string note = "") =>
                Gba(label, party + Status, v, size: 4, extra: Six(Status, _ => Hex(v), skip: 1), note: note);
            const int Asleep3 = 0x03, Poison3 = 0x08, Burn3 = 0x10, Para3 = 0x40, Toxic3 = 0x80;
            // Weather that lasts the rest of the battle (the "permanent" kind abilities set).
            const int Rain = 0x04, Sand = 0x10, Sun = 0x40;

            return new List<GameMemoryEffect>
            {
                Gba("Heal the party", party + Hp, 0, size: 2, op: "or", extra: Six(Hp, b => At(b + MaxHp)),
                    note: "Every Pokémon in the party back to full HP (outside battle)."),
                Gba("Party down to 1 HP", party + Hp, 1, size: 2, extra: EachSlot(party, Mon, 6, Hp, _ => "1", skip: 1),
                    note: "Outside battle: every Pokémon in the party is left on 1 HP — fainted ones come back on 1 HP too."),
                AllStatus("Cure the party", 0, "Clears poison, burns, sleep, freezing and paralysis (outside battle)."),
                AllStatus("Poison the party", Poison3, "Poisoned Pokémon lose HP as you walk, too."),
                AllStatus("Paralyze the party", Para3),
                AllStatus("Put the party to sleep", Asleep3),
                // ---- in battle ----
                Gba("Heal your Pokémon (battle)", me + BHp, 0, size: 2, op: "or", extra: "0x" + (me + BHp).ToString("X8") + ":" + At(me + BMax),
                    note: "In battle: the Pokémon out now back to full HP."),
                Gba("Your Pokémon to 1 HP (battle)", me + BHp, 1, size: 2),
                Gba("Heal the enemy (battle)", foe + BHp, 0, size: 2, op: "or", extra: "0x" + (foe + BHp).ToString("X8") + ":" + At(foe + BMax)),
                Gba("Enemy to 1 HP (battle)", foe + BHp, 1, size: 2, note: "In battle: one more hit and it faints — or it's easy to catch."),
                Gba("Poison the enemy (battle)", foe + BStatus, Poison3, size: 4),
                Gba("Badly poison the enemy (battle)", foe + BStatus, Toxic3, size: 4),
                Gba("Paralyze the enemy (battle)", foe + BStatus, Para3, size: 4),
                Gba("Put the enemy to sleep (battle)", foe + BStatus, Asleep3, size: 4),
                Gba("Burn your Pokémon (battle)", me + BStatus, Burn3, size: 4),
                Gba("Sharply raise your Attack (battle)", me + Stages + 1, 2, op: "add", max: 12, note: "Two stages up, as Swords Dance."),
                Gba("Max out your Speed (battle)", me + Stages + 3, 12),
                Gba("Enemy's accuracy down (battle)", foe + Stages + 6, 2, op: "sub", note: "Two stages down."),
                Gba("Enemy's evasion way up (battle)", foe + Stages + 7, 12, note: "Six stages: your moves will mostly miss."),
                Gba("Drain your PP (battle)", me + Pp, 0, size: 4, note: "In battle: no PP left on any move — Struggle time."),
                Gba("Rain for the rest of the battle", weather, Rain, size: 2),
                Gba("Sandstorm for the rest of the battle", weather, Sand, size: 2),
                Gba("Harsh sunlight for the rest of the battle", weather, Sun, size: 2),
                Gba("Clear the weather (battle)", weather, 0, size: 2),
            };
        }

        private static GamePack PokemonFireRed() =>
            GbaPack("pkfr", "Pokémon FireRed / LeafGreen", "pokemonfireredversion|pokemonleafgreenversion",
                "Taken from pret's pokefirered symbol files (LeafGreen's addresses are the same) and tried in " +
                "\"Pokemon - FireRed Version (USA, Europe) (Rev 1)\" and \"Pokemon - LeafGreen Version (USA, Europe) (Rev 1)\" " +
                "(the first releases use the same addresses). Money and the bag move around in memory, so they aren't here. " +
                "The battle ones only do something in a battle.",
                Gen3Pokes(party: 0x02024284, battlers: 0x02023BE4, weather: 0x02023F1C));

        private static GamePack PokemonEmerald() =>
            GbaPack("pkem", "Pokémon Emerald", "pokemonemeraldversion",
                "Taken from pret's pokeemerald symbol file and tried in \"Pokemon - Emerald Version (USA, Europe)\". " +
                "Money and the bag move around in memory, so they aren't here. The battle ones only do something in a battle.",
                Gen3Pokes(party: 0x020244EC, battlers: 0x02024084, weather: 0x020243CC));

        // -----------------------------------------------------------------
        //  The Legend of Zelda: The Minish Cap
        // -----------------------------------------------------------------
        // The zeldaret/tmc decompilation: gSave sits at 0x02002A40 and its Stats block at
        // +0xA8 (include/save.h, include/player.h). Health is in eighths of a heart.
        // Tried in "Legend of Zelda, The - The Minish Cap (USA)".
        private static GamePack MinishCap()
        {
            const long Stats = 0x02002AE8;
            const long Health = Stats + 0x02, MaxHealth = Stats + 0x03, Bombs = Stats + 0x04, Arrows = Stats + 0x05;
            const long Rupees = Stats + 0x18, Shells = Stats + 0x1A;
            // Link's entity (gPlayerEntity, 0x03001160) keeps its own copy of his health at
            // +0x45, and that is the one the game acts on: zeroing only the saved health empties
            // the hearts but he keeps walking. Every health effect ends by copying the new
            // health into it.
            const long LinkHealth = 0x03001160 + 0x45;
            string Sync = "0x" + LinkHealth.ToString("X8") + ":" + At(Health);
            string H(string value) => "0x" + Health.ToString("X8") + ":" + value;

            var pokes = new List<GameMemoryEffect>
            {
                Gba("Give 100 rupees", Rupees, 100, size: 2, op: "add", max: 999),
                Gba("Take 100 rupees", Rupees, 100, size: 2, op: "sub"),
                Gba("Empty the wallet", Rupees, 0, size: 2),
                Gba("Restore health", Health, 0, op: "or", extra: H(At(MaxHealth)) + ";" + Sync),
                Gba("Take a heart", Health, 8, op: "sub", min: 1, extra: Sync, note: "Never below an eighth of a heart: this one can't kill."),
                Gba("Down to a quarter heart", Health, 2, extra: Sync),
                Gba("Kill Link", Health, 0, extra: Sync, note: "Straight to the game-over screen (a fairy in a bottle saves him)."),
                Gba("Give a heart container", MaxHealth, 8, op: "add", max: 160, extra: H("+8") + ";" + Sync),
                Gba("Take a heart container", MaxHealth, 8, op: "sub", min: 24, extra: H(At(MaxHealth)) + ";" + Sync,
                    note: "Leaves Link on full health of what's left."),
                Gba("Ten bombs", Bombs, 10, op: "add", max: 99, note: "Shows once Link has a bomb bag."),
                Gba("Take the bombs", Bombs, 0),
                Gba("Ten arrows", Arrows, 10, op: "add", max: 99, note: "Shows once Link has the bow."),
                Gba("Take the arrows", Arrows, 0),
                Gba("Ten mysterious shells", Shells, 10, size: 2, op: "add", max: 999),
                Gba("Take ten mysterious shells", Shells, 10, size: 2, op: "sub"),
            };
            return GbaPack("tmc", "The Minish Cap", "minishcap",
                "Taken from the zeldaret/tmc decompilation and tried in \"Legend of Zelda, The - The Minish Cap (USA)\". " +
                "The European and Japanese versions are laid out differently — try ▶ first.",
                pokes);
        }

        // -----------------------------------------------------------------
        //  Metroid Fusion
        // -----------------------------------------------------------------
        // The metroidret/mf decompilation: gEquipment at 0x03001310 (include/structs/samus.h),
        // flags from include/constants/samus.h. Tried in "Metroid Fusion (USA)".
        private static GamePack MetroidFusion()
        {
            const long Eq = 0x03001310;
            const long Energy = Eq + 0x0, MaxEnergy = Eq + 0x2, Missiles = Eq + 0x4, MaxMissiles = Eq + 0x6;
            const long PowerBombs = Eq + 0x8, MaxPowerBombs = Eq + 0x9, Beams = Eq + 0xA, Weapons = Eq + 0xB, Suit = Eq + 0xC;
            const long Frozen = 0x03001348;   // gPreventMovementTimer
            string Copy(long to, long from) => "0x" + to.ToString("X8") + ":" + At(from);
            GameMemoryEffect Lend(string what, long at, int bit) =>
                Gba("Lend " + what + " (60 s)", at, bit, op: "or", seconds: 60, note: "Taken back after a minute (unless Samus had it already).");
            GameMemoryEffect Disable(string what, long at, int bit) =>
                Gba("Disable " + what + " (30 s)", at, bit, op: "clear", seconds: 30, note: "Given back after 30 seconds.");

            var pokes = new List<GameMemoryEffect>
            {
                Gba("Refill energy", Energy, 0, size: 2, op: "or", extra: Copy(Energy, MaxEnergy)),
                Gba("Take 50 energy", Energy, 50, size: 2, op: "sub", min: 1, note: "Never below 1: this one can't kill."),
                Gba("Down to 1 energy", Energy, 1, size: 2),
                Gba("Kill Samus", Energy, 0, size: 2, note: "Straight to the game-over screen."),
                Gba("Give an energy tank", MaxEnergy, 100, size: 2, op: "add", max: 2099, extra: Copy(Energy, MaxEnergy)),
                Gba("Take an energy tank", MaxEnergy, 100, size: 2, op: "sub", min: 99, extra: Copy(Energy, MaxEnergy)),
                Gba("Refill missiles", Missiles, 0, size: 2, op: "or", extra: Copy(Missiles, MaxMissiles)),
                Gba("Take all the missiles", Missiles, 0, size: 2),
                Gba("Refill power bombs", PowerBombs, 0, op: "or", extra: Copy(PowerBombs, MaxPowerBombs)),
                Gba("Take the power bombs", PowerBombs, 0),
                Lend("the Charge Beam", Beams, 0x01),
                Lend("the Wave Beam", Beams, 0x08),
                Lend("the Ice Beam", Beams, 0x10),
                Lend("Super Missiles", Weapons, 0x02),
                Lend("the Speed Booster", Suit, 0x02),
                Lend("Space Jump", Suit, 0x04),
                Lend("Screw Attack", Suit, 0x08),
                Lend("the Varia Suit", Suit, 0x10),
                Lend("the Gravity Suit", Suit, 0x20),
                Disable("the Morph Ball", Suit, 0x40),
                Disable("the beams", Beams, 0x1F),
                Disable("missiles", Weapons, 0x0F),
                Gba("Freeze Samus (5 s)", Frozen, 2, size: 2, hold: true, seconds: 5, note: "Samus can't move for five seconds."),
            };
            return GbaPack("mf", "Metroid Fusion", "metroidfusion",
                "Taken from the metroidret/mf decompilation and tried in \"Metroid Fusion (USA)\". " +
                "Other versions are laid out differently — try ▶ first.",
                pokes);
        }

        // -----------------------------------------------------------------
        //  Wario Land 4
        // -----------------------------------------------------------------
        // The lilDavid/warioland4 decompilation's RAM map (linker.ld, include/wario.h): Wario's
        // data at 0x03001898 (its first byte is his "reaction" — fat, frozen, zombie and so
        // on), the heart meter at 0x03001910, the stage's coin score at 0x03000BF8.
        // Tried in "Wario Land 4 (USA, Europe)".
        private static GamePack WarioLand4()
        {
            const long Reaction = 0x03001898, Hearts = 0x03001910;
            // The stage's coins are kept in tens (gStageScore, 0x03000BF8); the counter on screen
            // is drawn from five digit bytes (gScoreDigits, 0x03000BFC) whenever 0x03000C02 is set.
            // So a coin effect writes the score, its digits and that flag together, which only
            // works for fixed amounts.
            const long Redraw = 0x03000C02;
            static string Coins(int tens)
            {
                var bytes = BitConverter.GetBytes(tens);
                var parts = Enumerable.Range(0, 4).Select(i => $"0x{0x03000BF8 + i:X8}:{bytes[i]}")
                    .Concat(Enumerable.Range(0, 5).Select(i => $"0x{0x03000BFC + i:X8}:{tens / (int)Math.Pow(10, i) % 10}"));
                return string.Join(";", parts);
            }

            var pokes = new List<GameMemoryEffect>
            {
                Gba("Refill the hearts", Hearts, 8),
                Gba("Down to one heart", Hearts, 1),
                Gba("Kill Wario", Hearts, 0, note: "Wario is thrown out of the level, losing what he picked up there."),
                Gba("Coins to 999,990", Redraw, 1, extra: Coins(99999)),
                Gba("Lose all the coins", Redraw, 1, extra: Coins(0)),
                Gba("Coins to 50,000", Redraw, 1, extra: Coins(5000)),
                Gba("Flaming Wario", Reaction, 2, note: "Wario catches fire and runs about."),
                Gba("Zombie Wario", Reaction, 5),
                Gba("Snowman Wario", Reaction, 6),
                Gba("Bouncy Wario", Reaction, 7),
                Gba("Puffy Wario", Reaction, 8, note: "Wario puffs up and floats."),
                Gba("Back to normal Wario", Reaction, 0),
            };
            return GbaPack("wl4", "Wario Land 4", "warioland4",
                "Taken from the lilDavid/warioland4 decompilation and tried in \"Wario Land 4 (USA, Europe)\". " +
                "The fat, frozen and flat forms aren't here: written straight into memory they don't show, " +
                "and the mask form crashes the game. The Japanese version is laid out differently.",
                pokes);
        }

        // -----------------------------------------------------------------
        //  Fire Emblem: The Sacred Stones (and hacks built on it)
        // -----------------------------------------------------------------
        // The FE8 decompilation (FireEmblemUniverse/fireemblem8u) and the FEU unit-struct
        // notes, checked in "Fire Emblem - The Sacred Stones (USA, Australia)": on the
        // Prologue map Seth reads 30/13 HP, 14 Str, 13 Skl, and Eirika 16 HP with a Rapier.
        //
        // Hacks made from FE8 almost always keep these tables where they are. Andaron Saga and
        // Rebellion Saga have packs of their own (below), built on this one.
        private static GamePack FireEmblemSacredStones() =>
            GbaPack("fe8", "Fire Emblem: The Sacred Stones", "fireemblemthesacredstones",
                "Taken from the FE8 decompilation and checked in \"Fire Emblem - The Sacred Stones (USA, Australia)\". " +
                "The army effects reach all 62 of your unit slots and all 50 enemy ones. " +
                "Other hacks built on FE8 usually keep the same tables: add the game by name and try ▶ first.",
                FireEmblemPokes(play: 0x0202BCF0, blue: 0x0202BE4C, red: 0x0202CFBC));

        // -----------------------------------------------------------------
        //  Andaron Saga and Rebellion Saga (Mangs's FE8 hacks)
        // -----------------------------------------------------------------
        // Both keep FE8's unit tables, so they get every Sacred Stones effect, each under an id
        // of its own (andaron_fe8_1, rebellion_fe8_1 …), so its price is apart from Sacred
        // Stones'. GameEffectSettings.SplitFe8HackChoices carries over, once, what a streamer
        // had set under the fe8_ ids when the hacks shared them. On top of that,
        // what the hacks have that FE8 doesn't, checked in "Andaron Saga Rebuild" and
        // "Rebellion Saga" from saves on their first maps:
        //  - Magic is a stat of its own (the strength/magic split), at byte 0x3A of each unit;
        //    the stat screen's Mag line reads it. Strength no longer feeds spells.
        //  - The lords: Andaron Saga loads Jakka then Baudimon in the prologue, so Baudimon is
        //    the second unit slot; Rebellion Saga's Gideon is the first. Units keep the slot
        //    they joined in for the whole game, and a lord can't leave, so these follow him.
        //  - The Skill System. A unit's own and its class's skills sit in tables in the ROM, but
        //    the ones it learns (from a level-up or a scroll) are kept per character, four of
        //    them, in bytes 1-4 of the character's record at 0x0203E884 + 16 x its number
        //    (the number is byte 4 of the character data the unit points at). The list ends
        //    at the first empty byte. Found by having Gideon read a Discipline scroll, and
        //    checked on the stat screen.
        //  - The supply is bigger and moved: 200 items at 0x0203B200, kept packed (a gap there
        //    and the Take list shows nothing), each "id | uses << 8".
        //  - Rebellion Saga's skill scroll is item 0xFF, the skill riding in its uses byte
        //    (its events give "0x12FF" for Discipline). Andaron Saga has no scroll item.
        //  - Growth rates aren't in memory at all: each level-up reads them from the
        //    character's entry in the ROM (0x1C-0x22: HP, Str, Skl, Spd, Def, Res, Lck).
        //    BizHawk lets a script change its running copy of the ROM, so the growth effects
        //    do that, which lasts until BizHawk loads the game again.
        // The "random unit" effects pick one of your units that is on the map and alive.
        private static GamePack AndaronSaga() =>
            Fe8Hack("andaron", "Andaron Saga", "andaronsaga",
                "Built on the Sacred Stones pack and tried in \"Andaron Saga Rebuild\". Adds effects on Baudimon " +
                "(the unit slot he takes in the prologue), on the Mag stat the hack adds, and random gifts, " +
                "skills and growth changes for your units.",
                lord: "Baudimon", lordSlot: 1, lordBoost: ("Strength", 0x14),
                devil: "Devil's Whim", boosters: AndaronBoosters, weapons: AndaronWeapons, skills: AndaronSkills,
                scrolls: false);

        private static GamePack RebellionSaga() =>
            Fe8Hack("rebellion", "Rebellion Saga", "rebellionsaga",
                "Built on the Sacred Stones pack and tried in \"Rebellion Saga\". Adds effects on Gideon " +
                "(the first unit slot, his from chapter 1), on the Mag stat the hack adds, and random gifts, " +
                "skills, scrolls and growth changes for your units.",
                lord: "Gideon", lordSlot: 0, lordBoost: ("Magic", 0x3A),
                devil: "Devil's Curse", boosters: RebellionBoosters, weapons: RebellionWeapons, skills: RebellionSkills,
                scrolls: true);

        private static GamePack Fe8Hack(string id, string name, string match, string note,
                                        string lord, int lordSlot, (string Name, int Field) lordBoost,
                                        string devil, (int Value, string Name)[] boosters,
                                        (int Value, string Name)[] weapons, (int Value, string Name)[] skills,
                                        bool scrolls)
        {
            const long Blue = 0x0202BE4C, Red = 0x0202CFBC;
            const int Unit = 0x48, Army = 62, Foes = 50;
            const int MaxHp = 0x12, Hp = 0x13, Def = 0x17, Move = 0x1D, Status = 0x30, Mag = 0x3A;
            const int Poison = 0x31;
            long L = Blue + lordSlot * Unit;
            string All(long table, int count, int field, string v) => EachSlot(table, Unit, count, field, _ => v);
            string Rest(long table, int count, int field, string v) => EachSlot(table, Unit, count, field, _ => v, skip: 1);

            var own = new List<GameMemoryEffect>
            {
                Gba("Heal " + lord, L + Hp, 0, op: "or", extra: To(L + Hp, At(L + MaxHp)),
                    note: lord + " back to full HP."),
                Gba(lord + " down to 1 HP", L + Hp, 1,
                    note: "One hit and he falls, and with him the game. Heal him or keep him out of reach."),
                Gba("Poison " + lord, L + Status, Poison, note: "A little HP lost each turn until it wears off."),
                Gba("+5 " + lordBoost.Name + " for " + lord + " (5 min)", L + lordBoost.Field, 5, op: "add", max: 255, seconds: 300,
                    note: "Back to what it was after five minutes (a level-up in between is undone too)."),
                Gba("+5 Defense for " + lord + " (5 min)", L + Def, 5, op: "add", max: 255, seconds: 300,
                    note: "Back to what it was after five minutes."),
                Gba("+3 Move for " + lord + " (2 min)", L + Move, 3, op: "add", max: 255, seconds: 120),
                Gba("+2 Magic for everyone", Blue + Mag, 2, op: "add", max: 255, extra: Rest(Blue, Army, Mag, "+2"),
                    note: "Permanent: the Mag stat two higher for every unit of yours."),
                Gba("+3 Magic for the enemies", Red + Mag, 3, op: "add", max: 255, extra: Rest(Red, Foes, Mag, "+3"),
                    note: "For the rest of the chapter: enemy spells and staves hit harder."),
                Gba("Enemies lose their magic", Red + Mag, 0, extra: All(Red, Foes, Mag, "0"),
                    note: "For the rest of the chapter enemy spells only do the tome's own might."),
                Gba("Army's magic to 0 (2 min)", Blue + Mag, 0, seconds: 120, extra: All(Blue, Army, Mag, "0"),
                    note: "Your spells only do the tome's own might for two minutes, then Mag comes back."),
            };

            // ---- picked when it fires (script version 2) ----
            const string Units = "0x0202BE4C:0x48:62";      // your army
            const string Alive = "0x0C:0x0C";               // passed over: fallen (4), not on the map (8)
            const string Supply = "0x0203B200:2:200";
            const string Learned = "{[$]+4}*16+0x0203E885:1:4";
            const string Records = "0x0203E895:0x0203ECE5"; // characters 1 to 0x45 have a record
            GameMemoryEffect OnUnit(string label, string address, long value, int size, string note, string op = "set",
                                    int min = 0, int max = 0, string extra = "", string values = "",
                                    string into = "", bool unique = false, string inside = "") => new()
            {
                Label = label, Domain = Bus, Address = address, Value = value, Size = size, Op = op,
                Min = min, Max = max, Extra = extra, Values = values, Note = note,
                Pick = Units, PickNeed = "0:4", PickSkip = Alive, Into = into, IntoUnique = unique, IntoInside = inside,
            };
            GameMemoryEffect OnSupply(string label, string mode, string values, string note) => new()
            {
                Label = label, Domain = Bus, Address = "$", Value = 0, Size = 2, Values = values, Note = note,
                Pick = Supply, PickMode = mode,
            };
            string Growths(string by) => string.Join(";", Enumerable.Range(1, 6).Select(k => $"[$]+0x{0x1C + k:X}:{by}"));
            const string GrowthNote = "Changes BizHawk's running copy of the game, so it lasts until BizHawk loads the game again " +
                                      "(closing it, or reopening the ROM). Stats gained on level-ups before then are kept.";

            var picked = new List<GameMemoryEffect>();
            if (scrolls)
                picked.Add(OnSupply("Random skill scroll (to the supply)", "empty",
                    string.Join(",", skills.Select(x => "0x" + ((x.Value << 8) | 0xFF).ToString("X"))),
                    "A scroll for one of the hack's skills goes into the supply, for a unit to read."));
            picked.AddRange(new[]
            {
                OnSupply("Random stat booster (to the supply)", "empty", ValueList(boosters),
                    "One of the hack's stat boosters goes into the supply."),
                OnSupply("Lose a supply item (random)", "remove", "",
                    "Something from the supply is gone for good (it does nothing if the supply is empty)."),
                OnUnit(devil + " (random unit)", "$", 0xB7, 1, into: Learned, unique: true, inside: Records,
                    note: "One of your units learns " + devil + ": cursed with Devil Reversal, and the curse spreads to whoever " +
                          "it fights. Passes over a unit that has it already or has four learned skills."),
                OnUnit("Random skill (random unit)", "$", 0, 1, values: ValueList(skills),
                    into: Learned, unique: true, inside: Records,
                    note: "Any of the hack's skills, for one of your units with a learned-skill slot free."),
                OnUnit("Better growths (+20, random unit)", "[$]+0x1C", 20, 1, op: "add", max: 255, extra: Growths("+20"),
                    note: "Every growth rate 20 points higher (Magic's is kept elsewhere). " + GrowthNote),
                OnUnit("Worse growths (-20, random unit)", "[$]+0x1C", 20, 1, op: "sub", extra: Growths("-20"),
                    note: "Every growth rate 20 points lower, not below 0 (Magic's is kept elsewhere). " + GrowthNote),
                OnUnit("Random weapon (random unit)", "$", 0, 2, values: ValueList(weapons), into: "$+0x1E:2:5",
                    note: "Any of the hack's weapons, new, for one of your units with room in their bag."),
            });
            own.AddRange(picked);
            for (int i = 0; i < own.Count; i++) own[i].Id = id + "_" + (i + 1);

            var shared = FireEmblemSacredStones().Pokes;
            foreach (var p in shared) p.Id = id + "_" + p.Id;   // andaron_fe8_1: priced apart from Sacred Stones
            var str = shared.First(p => p.Label.StartsWith("+1 Strength"));
            str.Note = "Permanent: strength one higher for every unit of yours (magic is its own stat here).";
            return new GamePack
            {
                Id = id, Name = name, System = "GBA", Match = match, Note = note,
                Pokes = own.Concat(shared).ToList(),
            };
        }

        // FE7 and FE8 share the chapter state and unit layouts; only where they sit differs.
        private static List<GameMemoryEffect> FireEmblemPokes(long play, long blue, long red)
        {
            long Play = play;                        // the chapter's state
            long Gold = Play + 0x08;                 // u32
            long Vision = Play + 0x0D;               // fog of war: 0 = none, else how far units see
            long Blue = blue, Red = red;
            const int Unit = 0x48, Army = 62, Foes = 50;   // every slot of each table
            const int MaxHp = 0x12, Hp = 0x13, Pow = 0x14, Def = 0x17, Move = 0x1D, Uses1 = 0x1F, Status = 0x30;

            string All(long table, int count, int field, Func<long, string> v) => EachSlot(table, Unit, count, field, v);
            // For add-style pokes the poke itself moves the first slot; the rest ride along.
            string Rest(long table, int count, int field, string move) => EachSlot(table, Unit, count, field, _ => move, skip: 1);
            string Heal(long table, int count) => All(table, count, Hp, b => At(b + MaxHp));

            // Status byte: the low four bits say which, the high four how many turns are left.
            const int Poison = 0x31, Sleep = 0x32, Silence = 0x33, Berserk = 0x34;

            var pokes = new List<GameMemoryEffect>
            {
                Gba("Give 1,000 gold", Gold, 1000, size: 4, op: "add", max: 999999),
                Gba("Take 1,000 gold", Gold, 1000, size: 4, op: "sub"),
                Gba("Heal the army", Blue + Hp, 0, op: "or", extra: Heal(Blue, Army),
                    note: "Every unit of yours back to full HP."),
                Gba("Heal the enemies", Red + Hp, 0, op: "or", extra: Heal(Red, Foes)),
                Gba("Army down to 1 HP", Blue + Hp, 1, extra: All(Blue, Army, Hp, _ => "1"),
                    note: "Everyone of yours left on 1 HP: one hit from anything and they fall."),
                Gba("Enemies down to 1 HP", Red + Hp, 1, extra: All(Red, Foes, Hp, _ => "1")),
                Gba("Poison the army", Blue + Status, Poison, extra: All(Blue, Army, Status, _ => Hex(Poison)),
                    note: "Poison for three turns: a little HP lost each turn."),
                Gba("Poison the enemies", Red + Status, Poison, extra: All(Red, Foes, Status, _ => Hex(Poison))),
                Gba("Put the enemies to sleep", Red + Status, Sleep, extra: All(Red, Foes, Status, _ => Hex(Sleep)),
                    note: "Sleeping units can't act or dodge for three turns."),
                Gba("Berserk the enemies", Red + Status, Berserk, extra: All(Red, Foes, Status, _ => Hex(Berserk)),
                    note: "Berserk units attack whoever is nearest, their own side too."),
                Gba("Silence the army", Blue + Status, Silence, extra: All(Blue, Army, Status, _ => Hex(Silence)),
                    note: "No magic or staves for three turns."),
                Gba("Cure the army", Blue + Status, 0, extra: All(Blue, Army, Status, _ => "0"),
                    note: "Clears poison, sleep, silence and berserk from your units."),
                Gba("+1 Strength for everyone", Blue + Pow, 1, op: "add", max: 255, extra: Rest(Blue, Army, Pow, "+1"),
                    note: "Permanent: strength (or magic) one higher for every unit of yours."),
                Gba("+3 Defense for the enemies", Red + Def, 3, op: "add", max: 255, extra: Rest(Red, Foes, Def, "+3"),
                    note: "For the rest of the chapter: enemies are tougher to hurt."),
                Gba("+2 Move for the army (2 min)", Blue + Move, 2, op: "add", max: 255, seconds: 120,
                    extra: Rest(Blue, Army, Move, "+2"),
                    note: "Everyone of yours moves two squares further, then back to normal."),
                Gba("Enemy weapons nearly broken", Red + Uses1, 1, extra: All(Red, Foes, Uses1, _ => "1"),
                    note: "The weapon each enemy holds has one use left, then breaks."),
                Gba("Fog of war (5 min)", Vision, 3, seconds: 300,
                    note: "From the next turn the map is dark beyond three squares of your units; it clears the turn after it ends."),
            };
            return pokes;
        }
    }
}
