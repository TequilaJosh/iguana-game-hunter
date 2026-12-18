using System.Collections.Generic;

namespace GameTracker.Models
{
    // More Game Boy Advance packs: Metroid Zero Mission, the three Castlevanias, Super Mario
    // Advance 2 and 4 and the two Kirbys. Addresses are the console's own ("System Bus"), as
    // in GamePacksGba.cs. Where a RAM map was used it is named; the rest were found in
    // BizHawk by poking candidates and watching the screen, and every poke here was tried
    // in the dump its pack's note names.
    public static partial class GamePackCatalog
    {
        private static string To(long addr, string value) => "0x" + addr.ToString("X8") + ":" + value;

        // -----------------------------------------------------------------
        //  Metroid: Zero Mission
        // -----------------------------------------------------------------
        // The metroidret/mzm decompilation's struct Equipment (include/structs/samus.h) and
        // its flags (include/constants/samus.h); gEquipment sits at 0x03001530 in the USA
        // release. Each item has an "owned" byte and an "switched on" byte next to it, and
        // lending one sets both.
        private static GamePack MetroidZeroMission()
        {
            const long Eq = 0x03001530;
            const long MaxEnergy = Eq + 0x0, MaxMissiles = Eq + 0x2, MaxSupers = Eq + 0x4, MaxPowerBombs = Eq + 0x5;
            const long Energy = Eq + 0x6, Missiles = Eq + 0x8, Supers = Eq + 0xA, PowerBombs = Eq + 0xB;
            const long Beams = Eq + 0xC, BeamsOn = Eq + 0xD, Suit = Eq + 0xE, SuitOn = Eq + 0xF;
            GameMemoryEffect Lend(string what, long at, long on, int bit) =>
                Gba("Lend " + what + " (60 s)", at, bit, op: "or", seconds: 60, extra: To(on, "|" + bit),
                    note: "Taken back after a minute (unless Samus had it already).");
            GameMemoryEffect Disable(string what, long at, long on, int bits) =>
                Gba("Disable " + what + " (30 s)", at, bits, op: "clear", seconds: 30, extra: To(on, "~" + bits),
                    note: "Given back after 30 seconds.");

            var pokes = new List<GameMemoryEffect>
            {
                Gba("Refill energy", Energy, 0, size: 2, op: "or", extra: To(Energy, At(MaxEnergy))),
                Gba("Take 50 energy", Energy, 50, size: 2, op: "sub", min: 1, note: "Never below 1: this one can't kill."),
                Gba("Down to 1 energy", Energy, 1, size: 2),
                Gba("Kill Samus", Energy, 0, size: 2, note: "Straight to the game-over screen."),
                Gba("Give an energy tank", MaxEnergy, 100, size: 2, op: "add", max: 1299, extra: To(Energy, At(MaxEnergy))),
                Gba("Take an energy tank", MaxEnergy, 100, size: 2, op: "sub", min: 99, extra: To(Energy, At(MaxEnergy))),
                Gba("Refill missiles", Missiles, 0, size: 2, op: "or", extra: To(Missiles, At(MaxMissiles))),
                Gba("Take all the missiles", Missiles, 0, size: 2),
                Gba("Refill super missiles", Supers, 0, op: "or", extra: To(Supers, At(MaxSupers))),
                Gba("Take the super missiles", Supers, 0),
                Gba("Refill power bombs", PowerBombs, 0, op: "or", extra: To(PowerBombs, At(MaxPowerBombs))),
                Gba("Take the power bombs", PowerBombs, 0),
                Lend("the Long Beam", Beams, BeamsOn, 0x01),
                Lend("the Ice Beam", Beams, BeamsOn, 0x02),
                Lend("the Wave Beam", Beams, BeamsOn, 0x04),
                Lend("the Plasma Beam", Beams, BeamsOn, 0x08),
                Lend("the Charge Beam", Beams, BeamsOn, 0x10),
                Lend("the Hi-Jump Boots", Suit, SuitOn, 0x01),
                Lend("the Speed Booster", Suit, SuitOn, 0x02),
                Lend("Space Jump", Suit, SuitOn, 0x04),
                Lend("Screw Attack", Suit, SuitOn, 0x08),
                Lend("the Varia Suit", Suit, SuitOn, 0x10),
                Lend("the Gravity Suit", Suit, SuitOn, 0x20),
                Disable("the Morph Ball", Suit, SuitOn, 0x40),
                Disable("the bombs", Beams, BeamsOn, 0x80),
                Disable("the beams", Beams, BeamsOn, 0x1F),
            };
            return GbaPack("mzm", "Metroid: Zero Mission", "metroidzeromission",
                "Taken from the metroidret/mzm decompilation and tried in \"Metroid - Zero Mission (USA)\". " +
                "Other versions are laid out differently — try ▶ first.",
                pokes);
        }

        // -----------------------------------------------------------------
        //  Castlevania: Aria of Sorrow, Harmony of Dissonance, Circle of the Moon
        // -----------------------------------------------------------------
        // Data Crystal's RAM maps for each, checked by poking in BizHawk. In Aria of Sorrow and
        // Circle of the Moon an empty HP bar doesn't kill (the hero only falls on the next
        // hit), so those packs stop at 1 HP; Harmony of Dissonance goes straight to game over.
        private static List<GameMemoryEffect> VaniaHealth(string hero, long hp, long maxHp, long mp, long maxMp, bool zeroKills)
        {
            var list = new List<GameMemoryEffect>
            {
                Gba("Refill HP", hp, 0, size: 2, op: "or", extra: To(hp, At(maxHp))),
                Gba("Take 50 HP", hp, 50, size: 2, op: "sub", min: 1, note: "Never below 1: this one can't kill."),
                Gba("Down to 1 HP", hp, 1, size: 2, note: "One more hit and " + hero + " falls."),
                Gba("Refill MP", mp, 0, size: 2, op: "or", extra: To(mp, At(maxMp))),
                Gba("Drain the MP", mp, 0, size: 2),
                Gba("Give 20 max HP", maxHp, 20, size: 2, op: "add", max: 9999, extra: To(hp, At(maxHp)), note: "And fills the HP up to it."),
                Gba("Take 20 max HP", maxHp, 20, size: 2, op: "sub", min: 30, extra: To(hp, At(maxHp)), note: "Leaves the HP full, at the new top."),
            };
            if (zeroKills) list.Insert(3, Gba("Kill " + hero, hp, 0, size: 2, note: "Straight to the game-over screen."));
            return list;
        }

        private static GamePack AriaOfSorrow()
        {
            const long Hp = 0x0201327A, Mp = 0x0201327C, MaxHp = 0x0201327E, MaxMp = 0x02013280;
            const long Str = 0x02013282, Con = 0x02013284, Lck = 0x02013288, Gold = 0x02013290;
            var pokes = VaniaHealth("Soma", Hp, MaxHp, Mp, MaxMp, zeroKills: false);
            pokes.AddRange(new[]
            {
                Gba("Give 1,000 gold", Gold, 1000, size: 4, op: "add", max: 999999),
                Gba("Take 1,000 gold", Gold, 1000, size: 4, op: "sub"),
                Gba("Empty the purse", Gold, 0, size: 4),
                Gba("Max out the gold (999,999)", Gold, 999999, size: 4),
                Gba("Give 5 Strength", Str, 5, size: 2, op: "add", max: 999),
                Gba("Take 5 Strength", Str, 5, size: 2, op: "sub", min: 1),
                Gba("Give 5 Constitution", Con, 5, size: 2, op: "add", max: 999),
                Gba("Give 10 Luck", Lck, 10, size: 2, op: "add", max: 999),
            });
            return GbaPack("aos", "Castlevania: Aria of Sorrow", "ariaofsorrow",
                "Taken from Data Crystal's RAM map and tried in \"Castlevania - Aria of Sorrow (USA)\". " +
                "An empty HP bar doesn't kill Soma here, so there's no kill: Down to 1 HP leaves him one hit from it.",
                pokes);
        }

        private static GamePack HarmonyOfDissonance()
        {
            const long Hp = 0x0201854E, Mp = 0x02018550, MaxHp = 0x02018786, MaxMp = 0x02018788, MaxHearts = 0x0201878A;
            const long Str = 0x0201878C, Hearts = 0x02018794, Gold = 0x0201879C;
            var pokes = VaniaHealth("Juste", Hp, MaxHp, Mp, MaxMp, zeroKills: true);
            pokes.AddRange(new[]
            {
                Gba("Refill the hearts", Hearts, 0, size: 2, op: "or", extra: To(Hearts, At(MaxHearts))),
                Gba("Take all the hearts", Hearts, 0, size: 2),
                Gba("Give 1,000 gold", Gold, 1000, size: 4, op: "add", max: 999999),
                Gba("Take 1,000 gold", Gold, 1000, size: 4, op: "sub"),
                Gba("Empty the purse", Gold, 0, size: 4),
                Gba("Give 5 Strength", Str, 5, size: 2, op: "add", max: 999),
                Gba("Take 5 Strength", Str, 5, size: 2, op: "sub", min: 1),
            });
            return GbaPack("hod", "Castlevania: Harmony of Dissonance", "harmonyofdissonance",
                "Taken from Data Crystal's RAM map and tried in \"Castlevania - Harmony of Dissonance (USA)\".",
                pokes);
        }

        private static GamePack CircleOfTheMoon()
        {
            const long Hp = 0x0202562E, MaxHp = 0x02025632, Mp = 0x02025636, MaxMp = 0x0202563A;
            const long Hearts = 0x0202563C, MaxHearts = 0x0202563E, SubWeapon = 0x02025640;
            var pokes = VaniaHealth("Nathan", Hp, MaxHp, Mp, MaxMp, zeroKills: false);
            pokes.AddRange(new[]
            {
                Gba("Refill the hearts", Hearts, 0, size: 2, op: "or", extra: To(Hearts, At(MaxHearts))),
                Gba("Take all the hearts", Hearts, 0, size: 2),
                Gba("Dagger", SubWeapon, 1),
                Gba("Axe", SubWeapon, 2),
                Gba("Holy water", SubWeapon, 3),
                Gba("Cross", SubWeapon, 4),
                Gba("Stopwatch", SubWeapon, 5),
                Gba("Random sub-weapon", SubWeapon, 1, values: "1,2,3,4,5"),
                Gba("Take the sub-weapon", SubWeapon, 0),
            });
            return GbaPack("cotm", "Castlevania: Circle of the Moon", "circleofthemoon",
                "Taken from Data Crystal's RAM map and tried in \"Castlevania - Circle of the Moon (USA)\". " +
                "An empty HP bar doesn't kill Nathan here, so there's no kill: Down to 1 HP leaves him one hit from it.",
                pokes);
        }

        // -----------------------------------------------------------------
        //  Super Mario Advance 2 and 4
        // -----------------------------------------------------------------
        // Data Crystal's RAM maps (USA/Australia), checked in BizHawk. Both keep lives as
        // "lives - 1", as the originals did: 4 shows as 5.
        private static GamePack SuperMarioAdvance2()
        {
            const long Lives = 0x030042BC, LivesCopy = 0x03004326, Coins = 0x030042FF, Power = 0x03004300, Reserve = 0x03004301;
            const long State = 0x03003FA0, Star = 0x030054D0;
            string BothLives = To(LivesCopy, At(Lives));
            var pokes = new List<GameMemoryEffect>
            {
                Gba("Give a life", Lives, 1, op: "add", max: 98, extra: BothLives),
                Gba("Give 5 lives", Lives, 5, op: "add", max: 98, extra: BothLives),
                Gba("Take a life", Lives, 1, op: "sub", extra: BothLives, note: "Never below the last one."),
                Gba("Down to the last life", Lives, 0, extra: BothLives),
                Gba("Kill Mario", State, 9, note: "Mario loses a life and goes back to the map."),
                Gba("Give 50 coins", Coins, 50, op: "add", max: 99, note: "Coins past 99 turn into a life as usual."),
                Gba("Take all the coins", Coins, 0),
                Gba("Small Mario", Power, 0),
                Gba("Super Mario", Power, 1),
                Gba("Cape Mario", Power, 2),
                Gba("Fire Mario", Power, 3),
                Gba("Mushroom in reserve", Reserve, 1),
                Gba("Fire Flower in reserve", Reserve, 2),
                Gba("Star in reserve", Reserve, 3),
                Gba("Cape Feather in reserve", Reserve, 4),
                Gba("Empty the reserve box", Reserve, 0),
                Gba("Star power", Star, 0xFF, note: "Mario is invincible for a while."),
            };
            return GbaPack("sma2", "Super Mario Advance 2", "supermarioadvance2",
                "Taken from Data Crystal's RAM map and tried in \"Super Mario Advance 2 - Super Mario World (USA, Australia)\". " +
                "The European and Japanese versions are laid out differently — try ▶ first.",
                pokes);
        }

        private static GamePack SuperMarioAdvance4()
        {
            // Mario's own counters; playing as Luigi, his are at 0x03002A6C and 0x03002C83.
            const long Lives = 0x03002A6A, Coins = 0x03002C58, SetPower = 0x03003F74, Star = 0x03003F80;
            const long PSwitch = 0x03003CF8;
            // Writing the power-up wanted (plus one) to 0x03003F74 changes Mario properly,
            // puff of smoke and colours included; writing the power-up itself doesn't.
            GameMemoryEffect Suit(string label, int power) => Gba(label, SetPower, power + 1, note: "In a level.");
            var pokes = new List<GameMemoryEffect>
            {
                Gba("Give a life", Lives, 1, size: 2, op: "add", max: 98),
                Gba("Give 5 lives", Lives, 5, size: 2, op: "add", max: 98),
                Gba("Take a life", Lives, 1, size: 2, op: "sub", note: "Never below the last one."),
                Gba("Down to the last life", Lives, 0, size: 2),
                Gba("Give 50 coins", Coins, 50, op: "add", max: 99),
                Gba("Take all the coins", Coins, 0),
                Suit("Small Mario", 0),
                Suit("Super Mario", 1),
                Suit("Fire Mario", 2),
                Suit("Raccoon Mario", 3),
                Suit("Frog Suit", 4),
                Suit("Tanooki Suit", 5),
                Suit("Hammer Suit", 6),
                Suit("Cape Mario", 7),
                Gba("Random suit", SetPower, 2, values: "2,3,4,5,6,7,8", note: "In a level."),
                Gba("Star power", Star, 1, note: "In a level: Mario is invincible for a while."),
                Gba("P-Switch", PSwitch, 0xFF, note: "In a level: blocks and coins swap places for a while."),
            };
            return GbaPack("sma4", "Super Mario Advance 4", "supermarioadvance4",
                "Taken from Data Crystal's RAM map and tried in \"Super Mario Advance 4 - Super Mario Bros. 3 (USA, Australia) (Rev 1)\". " +
                "Lives and coins are Mario's: playing as Luigi, they won't change his. Other versions may differ — try ▶ first.",
                pokes);
        }

        // -----------------------------------------------------------------
        //  Kirby & The Amazing Mirror, Kirby: Nightmare in Dream Land
        // -----------------------------------------------------------------
        // Amazing Mirror: the jiangzhengwenjz/katam decompilation's struct Kirby
        // (include/kirby.h); the player's Kirby is the first of gKirbys, at 0x02020EE0 in the
        // USA release. Writing his copy ability straight in only garbles him, so that isn't
        // here, and an empty health bar doesn't cost a life, so neither is a kill.
        private static GamePack KirbyAmazingMirror()
        {
            const long Kirby = 0x02020EE0;
            const long Hp = Kirby + 0x100, MaxHp = Kirby + 0x101, Lives = Kirby + 0x102, Battery = Kirby + 0xDC;
            var pokes = new List<GameMemoryEffect>
            {
                Gba("Heal Kirby", Hp, 0, op: "or", extra: To(Hp, At(MaxHp))),
                Gba("Take a hit point", Hp, 1, op: "sub", min: 1, note: "Never below 1: this one can't kill."),
                Gba("Down to 1 HP", Hp, 1, note: "One more hit and Kirby is down."),
                Gba("Give a life", Lives, 1, op: "add", max: 99),
                Gba("Give 5 lives", Lives, 5, op: "add", max: 99),
                Gba("Take a life", Lives, 1, op: "sub"),
                Gba("No lives left", Lives, 0, note: "The next fall is game over."),
                Gba("Recharge the phone", Battery, 3, note: "Three bars: three calls for help."),
                Gba("Flat phone battery", Battery, 0, note: "No calling the other Kirbys until it's charged."),
            };
            return GbaPack("katam", "Kirby & The Amazing Mirror", "kirbytheamazingmirror",
                "Taken from the jiangzhengwenjz/katam decompilation and tried in \"Kirby & The Amazing Mirror (USA)\". " +
                "Other versions are laid out differently — try ▶ first.",
                pokes);
        }

        // Nightmare in Dream Land: health and lives from the game's CodeBreaker codes, checked in
        // BizHawk. Health is kept in eighths of a bar (48 is all six). The bar on screen is only
        // redrawn when Kirby is hit or eats something, but the game uses the new value at once:
        // at one bar, the next hit costs a life.
        private static GamePack KirbyNightmareInDreamLand()
        {
            const long Health = 0x02005588, Lives = 0x02007D48;
            var pokes = new List<GameMemoryEffect>
            {
                Gba("Heal Kirby", Health, 48, note: "The bar shows it after the next hit or snack."),
                Gba("Down to one bar", Health, 8, note: "The next hit costs a life. The bar shows it after that hit."),
                Gba("Give a life", Lives, 1, op: "add", max: 99, note: "The counter shows it at the next screen."),
                Gba("Give 5 lives", Lives, 5, op: "add", max: 99, note: "The counter shows it at the next screen."),
                Gba("Take a life", Lives, 1, op: "sub", note: "The counter shows it at the next screen."),
                Gba("No lives left", Lives, 0, note: "The next lost life is game over."),
            };
            return GbaPack("kndl", "Kirby: Nightmare in Dream Land", "nightmareindreamland",
                "Health and lives from the game's CodeBreaker codes, tried in \"Kirby - Nightmare in Dream Land (USA)\". " +
                "The game only redraws its health bar and lives counter now and then, so a change can take a moment to show.",
                pokes);
        }
    }
}
