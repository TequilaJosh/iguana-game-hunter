using System.Collections.Generic;

namespace GameTracker.Models
{
    // Game Boy Advance packs, part 4: role-playing and strategy games. Addresses are the
    // console's own ("System Bus"); every poke was tried in BizHawk in the version each
    // pack's note names.
    public static partial class GamePackCatalog
    {
        // -----------------------------------------------------------------
        //  Fire Emblem (the Blazing Blade, FE7)
        // -----------------------------------------------------------------
        // The FE7 decompilation (7ucina/fireemblem7u): the same chapter state and unit layout as
        // FE8, at different addresses. Checked in BizHawk on the Prologue map (Lyn reads 16 HP;
        // the two bandits 21 and 20).
        private static GamePack FireEmblemBlazingBlade() =>
            GbaPack("fe7", "Fire Emblem (Blazing Blade)", "fireemblem",
                "Taken from the FE7 decompilation and checked in \"Fire Emblem (USA, Australia)\". " +
                "The army effects reach all 62 of your unit slots and all 50 enemy ones. The Japanese release is laid out differently.",
                FireEmblemPokes(play: 0x0202BBF8, blue: 0x0202BD50, red: 0x0202CEC0),
                "sacredstones", "seima", "fuuin", "bindingblade", "rekka", "andaronsaga", "rebellionsaga");

        // -----------------------------------------------------------------
        //  Final Fantasy IV Advance
        // -----------------------------------------------------------------
        // Found in BizHawk in the opening battle. Out of battle the party's records sit 0x48
        // apart (HP at 0x020069F8, max HP +2, MP +4, max MP +6). In battle the game works on
        // its own copy: five party slots 0x5C apart from 0x02024C40 (HP +4, max HP +0x28),
        // then the monsters. Empty slots ignore writes, and the battle still ends as normal.
        private static GamePack FinalFantasy4Advance()
        {
            const long Rec = 0x020069F8;                  // the first record's HP
            const int RecSize = 0x48, Party = 5;
            const long Bat = 0x02024C44;                  // the first battler's HP
            const int BatSize = 0x5C, BatMax = 0x24, Monsters = 8;
            long Mon = Bat + Party * BatSize;
            const long Gil = 0x020072BC;

            string Recs(int field, System.Func<long, string> v, int skip = 0) => EachSlot(Rec, RecSize, Party, field, v, skip);
            string Bats(long first, int count, System.Func<long, string> v, int skip = 0) => EachSlot(first, BatSize, count, 0, v, skip);
            var pokes = new List<GameMemoryEffect>
            {
                Gba("Give 1,000 gil", Gil, 1000, size: 4, op: "add", max: 9999999),
                Gba("Take 1,000 gil", Gil, 1000, size: 4, op: "sub"),
                Gba("Heal everyone", Rec, 0, size: 2, op: "or", extra: Recs(0, b => At(b + 2)) + ";" + Recs(4, b => At(b + 6)),
                    note: "Out of battle: everyone back to full HP and MP."),
                Gba("Party down to 1 HP", Rec, 1, size: 2, extra: Recs(0, _ => "1", skip: 1),
                    note: "Out of battle: everyone left on 1 HP for the next fight."),
                Gba("Drain the party's MP", Rec + 4, 0, size: 2, extra: Recs(4, _ => "0", skip: 1)),
                // ---- in battle ----
                Gba("Heal the party (battle)", Bat, 0, size: 2, op: "or", extra: Bats(Bat, Party, b => At(b + BatMax)),
                    note: "In battle: everyone back to full HP."),
                Gba("Party to 1 HP (battle)", Bat, 1, size: 2, extra: Bats(Bat, Party, _ => "1", skip: 1),
                    note: "In battle: one more hit takes anyone down."),
                Gba("Wipe out the party (battle)", Bat, 0, size: 2, extra: Bats(Bat, Party, _ => "0", skip: 1),
                    note: "In battle: game over — back to the last save."),
                Gba("Heal the monsters (battle)", Mon, 0, size: 2, op: "or", extra: Bats(Mon, Monsters, b => At(b + BatMax))),
                Gba("Monsters to 1 HP (battle)", Mon, 1, size: 2, extra: Bats(Mon, Monsters, _ => "1", skip: 1),
                    note: "In battle: any hit finishes them."),
                Gba("Tough monsters (battle)", Mon, 3000, size: 2, extra: Bats(Mon, Monsters, _ => "3000", skip: 1) + ";" +
                    Bats(Mon + BatMax, Monsters, _ => "3000"),
                    note: "In battle: every monster up to 3,000 HP."),
            };
            return GbaPack("ff4a", "Final Fantasy IV Advance", "finalfantasyivadvance",
                "Found in BizHawk in \"Final Fantasy IV Advance (USA)\". Other versions may differ — try ▶ first. " +
                "The (battle) ones only do something in a battle; the others are for between fights.",
                pokes);
        }

        // -----------------------------------------------------------------
        //  Final Fantasy VI Advance
        // -----------------------------------------------------------------
        // The GBA port keeps the SNES game's work RAM layout at 0x02000000, so the SNES RAM map
        // holds: character records (0x25 bytes, 16 of them) at 0x02001600 with HP +9, max HP
        // +0x0B, MP +0x0D, max MP +0x0F; gil (three bytes) at 0x02001860; and in battle the HP
        // table at 0x02003BF4 (party 0-3, monsters 4-9), MP +0x14, max HP +0x28, max MP +0x3C.
        // Checked in BizHawk in the first battle (Terra 63, Wedge 68, Biggs 70, the guards 40).
        // HP 0 alone doesn't fell anyone (that's a status), so there's no wipe.
        private static GamePack FinalFantasy6Advance()
        {
            const long Rec = 0x02001600; const int RecSize = 0x25, Chars = 16;
            const int Hp = 0x09, MaxHp = 0x0B, Mp = 0x0D, MaxMp = 0x0F;
            const long Gil = 0x02001860;
            const long BHp = 0x02003BF4; const int BMp = 0x14, BMaxHp = 0x28, BMaxMp = 0x3C;
            long Mon = BHp + 4 * 2;

            string Recs(int field, System.Func<long, string> v) => EachSlot(Rec, RecSize, Chars, field, v);
            string Slots(long first, int count, int field, System.Func<long, string> v, int skip = 0) => EachSlot(first, 2, count, field, v, skip);
            var pokes = new List<GameMemoryEffect>
            {
                Gba("Give 1,000 gil", Gil, 1000, size: 2, op: "add", max: 65535, note: "Up to 65,535 (the low part of the gil)."),
                Gba("Take all the gil", Gil, 0, size: 2, extra: To(Gil + 1, "0")),
                Gba("Heal everyone", Rec + Hp, 0, size: 2, op: "or", extra: Recs(Hp, b => At(b + MaxHp)) + ";" + Recs(Mp, b => At(b + MaxMp)),
                    note: "Out of battle: every character back to full HP and MP."),
                // ---- in battle ----
                Gba("Heal the party (battle)", BHp, 0, size: 2, op: "or", extra: Slots(BHp, 4, 0, b => At(b + BMaxHp))),
                Gba("Restore MP (battle)", BHp + BMp, 0, size: 2, op: "or", extra: Slots(BHp, 4, BMp, b => At(b + BMaxMp))),
                Gba("Party to 1 HP (battle)", BHp, 1, size: 2, extra: Slots(BHp, 4, 0, _ => "1", skip: 1),
                    note: "In battle: one more hit takes anyone down."),
                Gba("Drain the party's MP (battle)", BHp + BMp, 0, size: 2, extra: Slots(BHp, 4, BMp, _ => "0", skip: 1)),
                Gba("Heal the monsters (battle)", Mon, 0, size: 2, op: "or", extra: Slots(Mon, 6, 0, b => At(b + BMaxHp))),
                Gba("Monsters to 1 HP (battle)", Mon, 1, size: 2, extra: Slots(Mon, 6, 0, _ => "1", skip: 1),
                    note: "In battle: any hit finishes them. Empty slots stay empty."),
                Gba("Tough monsters (battle)", Mon, 5000, size: 2, extra: Slots(Mon, 6, 0, _ => "5000", skip: 1) + ";" + Slots(Mon, 6, BMaxHp, _ => "5000"),
                    note: "In battle: every monster up to 5,000 HP."),
            };
            return GbaPack("ff6a", "Final Fantasy VI Advance", "finalfantasyviadvance",
                "The SNES game's memory layout, checked in BizHawk in \"Final Fantasy VI Advance (USA)\". Other versions may differ — try ▶ first. " +
                "The (battle) ones only do something in a battle.",
                pokes);
        }

        // -----------------------------------------------------------------
        //  Final Fantasy V Advance
        // -----------------------------------------------------------------
        // The four party records sit 0x64 apart from 0x0200DAB0 (HP +0x14, max HP +0x16, MP
        // +0x18, max MP +0x1A), found in BizHawk. Battles work on a copy, so these are for
        // between fights.
        private static GamePack FinalFantasy5Advance()
        {
            const long Hp = 0x0200DAC4; const int Size = 0x64;
            string All(int field, System.Func<long, string> v, int skip = 0) => EachSlot(Hp, Size, 4, field, v, skip);
            var pokes = new List<GameMemoryEffect>
            {
                Gba("Heal the party", Hp, 0, size: 2, op: "or", extra: All(0, b => At(b + 2)) + ";" + All(4, b => At(b + 6)),
                    note: "Out of battle: everyone back to full HP and MP."),
                Gba("Restore MP", Hp + 4, 0, size: 2, op: "or", extra: All(4, b => At(b + 6))),
                Gba("Party down to 1 HP", Hp, 1, size: 2, extra: All(0, _ => "1", skip: 1),
                    note: "Out of battle: everyone goes into the next fight on 1 HP."),
                Gba("Drain the party's MP", Hp + 4, 0, size: 2, extra: All(4, _ => "0", skip: 1)),
            };
            return GbaPack("ff5a", "Final Fantasy V Advance", "finalfantasyvadvance",
                "Found in BizHawk in \"Final Fantasy V Advance (USA)\". Other versions may differ — try ▶ first. " +
                "These work between fights: in battle the game uses its own copy.",
                pokes);
        }

        // -----------------------------------------------------------------
        //  Mario & Luigi: Superstar Saga
        // -----------------------------------------------------------------
        // The game's CodeBreaker codes, checked in BizHawk: Mario's stats from 0x02004866, Luigi's
        // from 0x020048A2 (HP, max HP +4, BP +6, max BP +0x0A, POW +0x0C/+0x0E, DEF +0x14/+0x16);
        // coins at 0x020048E0.
        private static GamePack MarioLuigiSuperstarSaga()
        {
            const long Mario = 0x02004866, Luigi = 0x020048A2, Coins = 0x020048E0;
            const int MaxHp = 0x04, Bp = 0x06, MaxBp = 0x0A;
            string Luigi1(int field, string v) => To(Luigi + field, v);
            var pokes = new List<GameMemoryEffect>
            {
                Gba("Give 100 coins", Coins, 100, size: 2, op: "add", max: 9999),
                Gba("Take 100 coins", Coins, 100, size: 2, op: "sub"),
                Gba("Heal the brothers", Mario, 0, size: 2, op: "or",
                    extra: To(Mario, At(Mario + MaxHp)) + ";" + To(Luigi, At(Luigi + MaxHp)) + ";" +
                           To(Mario + Bp, At(Mario + MaxBp)) + ";" + To(Luigi + Bp, At(Luigi + MaxBp)),
                    note: "Both back to full HP and BP."),
                Gba("Brothers down to 1 HP", Mario, 1, size: 2, extra: Luigi1(0, "1")),
                Gba("Mario down to 1 HP", Mario, 1, size: 2),
                Gba("Luigi down to 1 HP", Luigi, 1, size: 2),
                Gba("Drain the BP", Mario + Bp, 0, size: 2, extra: Luigi1(Bp, "0"), note: "No Bros. Attacks until they refill."),
                Gba("+3 POW for both", Mario + 0x0C, 3, size: 2, op: "add", max: 999,
                    extra: To(Mario + 0x0E, "+3") + ";" + To(Luigi + 0x0C, "+3") + ";" + To(Luigi + 0x0E, "+3")),
                Gba("+3 DEF for both", Mario + 0x14, 3, size: 2, op: "add", max: 999,
                    extra: To(Mario + 0x16, "+3") + ";" + To(Luigi + 0x14, "+3") + ";" + To(Luigi + 0x16, "+3")),
            };
            return GbaPack("mlss", "Mario & Luigi: Superstar Saga", "marioluigisuperstarsaga",
                "From the game's CodeBreaker codes, checked in BizHawk in \"Mario & Luigi - Superstar Saga (USA)\". " +
                "Other versions may differ — try ▶ first.",
                pokes);
        }

        // -----------------------------------------------------------------
        //  Advance Wars, Advance Wars 2
        // -----------------------------------------------------------------
        // Each army has a record: funds (u32) first, the CO power meter +0x20 in Advance Wars.
        // Advance Wars: the records sit 0x68 apart from 0x0201AB9C (from the game's v1.0
        // CodeBreaker codes; Rev 1 keeps them in the same place). Advance Wars 2: Orange Star's
        // funds at 0x020232C0, found in BizHawk (G. on screen changes at once).
        private static GamePack AdvanceWars()
        {
            const long You = 0x0201AB9C, Foe = You + 0x68; const int Power = 0x20;
            const long Fog = 0x0300431D;
            var pokes = new List<GameMemoryEffect>
            {
                Gba("Give 5,000 funds", You, 5000, size: 4, op: "add", max: 999999),
                Gba("Take 5,000 funds", You, 5000, size: 4, op: "sub"),
                Gba("Empty your funds", You, 0, size: 4),
                Gba("Give the enemy 10,000 funds", Foe, 10000, size: 4, op: "add", max: 999999),
                Gba("Empty the enemy's funds", Foe, 0, size: 4),
                Gba("Fill your CO meter", You + Power, 0xFFFF, size: 2, note: "Your CO Power (or Super CO Power) is ready."),
                Gba("Empty your CO meter", You + Power, 0, size: 2),
                Gba("Fill the enemy's CO meter", Foe + Power, 0xFFFF, size: 2),
                Gba("Empty the enemy's CO meter", Foe + Power, 0, size: 2),
                Gba("Fog of war (2 min)", Fog, 1, seconds: 120, note: "From the next turn the map is dark beyond your units' sight."),
            };
            return GbaPack("aw1", "Advance Wars", "advancewars",
                "From the game's CodeBreaker codes; the army records sit in the same place in \"Advance Wars (USA) (Rev 1)\". " +
                "\"Your\" army is the first one (Orange Star in the campaign), the enemy the second.",
                pokes, "advancewars2", "dualstrike", "daysofruin", "darkconflict", "reboot");
        }

        private static GamePack AdvanceWars2()
        {
            const long You = 0x020232C0;
            var pokes = new List<GameMemoryEffect>
            {
                Gba("Give 5,000 funds", You, 5000, size: 4, op: "add", max: 999999),
                Gba("Take 5,000 funds", You, 5000, size: 4, op: "sub"),
                Gba("Empty your funds", You, 0, size: 4),
            };
            return GbaPack("aw2", "Advance Wars 2: Black Hole Rising", "advancewars2",
                "Found in BizHawk in \"Advance Wars 2 - Black Hole Rising (USA)\": your army's funds (the first army).",
                pokes);
        }

        // -----------------------------------------------------------------
        //  Golden Sun
        // -----------------------------------------------------------------
        // Coins from the game's CodeBreaker code; the party's records (0x14C apart from
        // 0x02000500: Isaac, Garet, Ivan, Mia) checked in BizHawk on the menu: max HP +0x34,
        // max PP +0x36, HP +0x38, PP +0x3A.
        private static List<GameMemoryEffect> GoldenSunPokes(long coins, long party, int members)
        {
            const int Size = 0x14C, MaxHp = 0x34, MaxPp = 0x36, Hp = 0x38, Pp = 0x3A;
            string All(int field, System.Func<long, string> v, int skip = 0) => EachSlot(party, Size, members, field, v, skip);
            return new List<GameMemoryEffect>
            {
                Gba("Give 500 coins", coins, 500, size: 4, op: "add", max: 999999),
                Gba("Take 500 coins", coins, 500, size: 4, op: "sub"),
                Gba("Empty the purse", coins, 0, size: 4),
                Gba("Heal the party", party + Hp, 0, size: 2, op: "or", extra: All(Hp, b => At(b + MaxHp)) + ";" + All(Pp, b => At(b + MaxPp)),
                    note: "Everyone back to full HP and PP."),
                Gba("Restore PP", party + Pp, 0, size: 2, op: "or", extra: All(Pp, b => At(b + MaxPp))),
                Gba("Party down to 1 HP", party + Hp, 1, size: 2, extra: All(Hp, _ => "1", skip: 1),
                    note: "Everyone left on 1 HP. Members who haven't joined yet are set too, harmlessly."),
                Gba("Drain the party's PP", party + Pp, 0, size: 2, extra: All(Pp, _ => "0", skip: 1),
                    note: "No Psynergy until they rest or walk it back."),
            };
        }

        private static GamePack GoldenSun() =>
            GbaPack("gs1", "Golden Sun", "goldensun",
                "Coins from the game's CodeBreaker code, the party found in BizHawk, in \"Golden Sun (USA, Europe)\". " +
                "Other versions may differ — try ▶ first.",
                GoldenSunPokes(coins: 0x02000250, party: 0x02000500, members: 4),
                "lostage", "darkdawn");

        // The Lost Age keeps the same records 0x20 further on (all eight Adepts, from Isaac at
        // 0x02000520 to Piers), and its coins in the same place.
        private static GamePack GoldenSunLostAge() =>
            GbaPack("gs2", "Golden Sun: The Lost Age", "goldensunthelostage",
                "Found in BizHawk in \"Golden Sun - The Lost Age (USA, Europe)\". Other versions may differ — try ▶ first. " +
                "The party effects reach all eight Adepts, in the party yet or not.",
                GoldenSunPokes(coins: 0x02000250, party: 0x02000520, members: 8));

        // -----------------------------------------------------------------
        //  Final Fantasy Tactics Advance
        // -----------------------------------------------------------------
        // The game's CodeBreaker codes: gil at 0x02001F54 and the first unit's record (Marche)
        // with HP at 0x02000098, max HP +2, MP +4, max MP +6. BizHawk shows Marche's record there
        // (59/59 HP, 16/16 MP) from the start, but the game wasn't played far enough to watch
        // these work, so they come switched off.
        private static GamePack FinalFantasyTacticsAdvance()
        {
            const long Gil = 0x02001F54, Hp = 0x02000098;
            var pokes = new List<GameMemoryEffect>
            {
                Gba("Give 5,000 gil (test me)", Gil, 5000, size: 4, op: "add", max: 9999999, enabled: false),
                Gba("Take 5,000 gil (test me)", Gil, 5000, size: 4, op: "sub", enabled: false),
                Gba("Heal Marche (test me)", Hp, 0, size: 2, op: "or", extra: To(Hp, At(Hp + 2)) + ";" + To(Hp + 4, At(Hp + 6)), enabled: false),
                Gba("Marche down to 1 HP (test me)", Hp, 1, size: 2, enabled: false),
                Gba("Drain Marche's MP (test me)", Hp + 4, 0, size: 2, enabled: false),
            };
            return GbaPack("ffta", "Final Fantasy Tactics Advance", "finalfantasytacticsadvance",
                "From the game's CodeBreaker codes; Marche's record was seen in BizHawk in \"Final Fantasy Tactics Advance (USA)\", " +
                "but nobody has watched these work in play yet, so they come switched off.",
                pokes);
        }

        // -----------------------------------------------------------------
        //  Pokémon Ruby and Sapphire
        // -----------------------------------------------------------------
        // pret's pokeruby symbol files: the party at 0x03004360, the battle tables at 0x02024A80
        // and the weather at 0x02024DB8 in every release of both (1.0, 1.1, 1.2). Same layouts
        // as Emerald.
        private static GamePack PokemonRubySapphire() =>
            GbaPack("pkrs", "Pokémon Ruby / Sapphire", "pokemonrubyversion|pokemonsapphireversion",
                "Taken from pret's pokeruby symbol files (the same in every release of both) and tried in " +
                "\"Pokemon - Ruby Version (USA, Europe) (Rev 2)\" and Sapphire (Rev 2). Money and the bag move around in memory, " +
                "so they aren't here. The battle ones only do something in a battle.",
                Gen3Pokes(party: 0x03004360, battlers: 0x02024A80, weather: 0x02024DB8));
    }
}
