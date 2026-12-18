using System.Collections.Generic;

namespace GameTracker.Models
{
    // Game Boy Advance packs, part 3: the three Sonic Advance games, A Link to the Past,
    // the Classic NES Series Zeldas and Mega Man Zero 2-4. Addresses are the console's own
    // ("System Bus"); every poke was tried in BizHawk in the dump its pack's note names.
    public static partial class GamePackCatalog
    {
        // -----------------------------------------------------------------
        //  Sonic Advance 1-3
        // -----------------------------------------------------------------
        // Rings and lives: SAT-R's sa3 decompilation (gStageData at 0x030008A0, rings +0xAC,
        // lives +0xB4) and, for the first two, found in BizHawk by collecting rings and an
        // extra life. Sonic Advance 1 and 2 keep one more life than the counter shows.
        // Shields, invincibility and speed shoes are flags the decompilations name, but
        // setting them doesn't bring up their graphics, so they aren't here.
        private static List<GameMemoryEffect> SonicPokes(long rings, long lives, int lastLife, string livesNote)
        {
            return new List<GameMemoryEffect>
            {
                Gba("Give 10 rings", rings, 10, size: 2, op: "add", max: 999),
                Gba("Give 50 rings", rings, 50, size: 2, op: "add", max: 999),
                Gba("99 rings", rings, 99, size: 2, note: "One more ring is an extra life."),
                Gba("Lose all the rings", rings, 0, size: 2, note: "The next hit is a lost life."),
                Gba("Give a life", lives, 1, op: "add", max: 99, note: livesNote),
                Gba("Give 5 lives", lives, 5, op: "add", max: 99, note: livesNote),
                Gba("Take a life", lives, 1, op: "sub", min: lastLife, note: "Never below the last one. " + livesNote),
            };
        }

        private const string SonicLivesNote = "The lives counter catches up when it's next redrawn.";

        private static GamePack SonicAdvance() =>
            GbaPack("sa1", "Sonic Advance", "sonicadvance",
                "Rings and lives found in BizHawk in \"Sonic Advance (USA) (En,Ja)\". Other versions may differ — try ▶ first.",
                SonicPokes(rings: 0x03004FEC, lives: 0x03005024, lastLife: 2, SonicLivesNote),
                "sonicadvance2", "sonicadvance3", "combopack", "pinball");

        private static GamePack SonicAdvance2() =>
            GbaPack("sa2", "Sonic Advance 2", "sonicadvance2",
                "Rings and lives found in BizHawk in \"Sonic Advance 2 (USA) (En,Ja,Fr,De,Es,It)\". Other versions may differ — try ▶ first.",
                SonicPokes(rings: 0x030053F0, lives: 0x03005448, lastLife: 2, SonicLivesNote));

        private static GamePack SonicAdvance3() =>
            GbaPack("sa3", "Sonic Advance 3", "sonicadvance3",
                "Taken from SAT-R's sa3 decompilation and tried in \"Sonic Advance 3 (USA) (En,Ja,Fr,De,Es,It)\". " +
                "Other versions may differ — try ▶ first.",
                SonicPokes(rings: 0x0300094C, lives: 0x03000954, lastLife: 1, SonicLivesNote));

        // -----------------------------------------------------------------
        //  A Link to the Past (GBA)
        // -----------------------------------------------------------------
        // The GBA version keeps the SNES game's save block ($7EF000 on the SNES) at 0x02001FE0,
        // so the SNES pack's numbers carry over (see zelda3). Damage itself lives elsewhere, so
        // there's no kill: an empty heart meter only ends Link on the next hit.
        private static GamePack LinkToThePastGba()
        {
            static long S(int snes) => 0x02001FE0 + (snes - 0xF000);
            var pokes = new List<GameMemoryEffect>
            {
                Gba("Heal three hearts", S(0xF372), 24, note: "Fills up heart by heart, like a pickup."),
                Gba("Full heal", S(0xF372), 0xA0),
                Gba("Take a heart", S(0xF36D), 8, op: "sub", min: 1, note: "Never below a sliver: this one can't kill."),
                Gba("Down to a quarter heart", S(0xF36D), 2, note: "One more hit and Link is down."),
                Gba("Heart container", S(0xF36C), 8, op: "add", max: 0xA0, extra: To(S(0xF372), "+8")),
                Gba("Take a heart container", S(0xF36C), 8, op: "sub", min: 24),
                Gba("Refill magic", S(0xF373), 0x80),
                Gba("Drain magic", S(0xF36E), 0),
                Gba("Fifty rupees", S(0xF360), 50, size: 2, op: "add", max: 999),
                Gba("Take fifty rupees", S(0xF360), 50, size: 2, op: "sub"),
                Gba("Ten bombs", S(0xF375), 10, note: "Up to the bag's limit."),
                Gba("Take five bombs", S(0xF343), 5, op: "sub"),
                Gba("Ten arrows", S(0xF376), 10, note: "Up to the quiver's limit."),
                Gba("Take ten arrows", S(0xF377), 10, op: "sub"),
                Gba("Upgrade sword", S(0xF359), 1, op: "add", max: 4, note: "Hits harder at once; the blade's look catches up later."),
                Gba("Downgrade sword", S(0xF359), 1, op: "sub", min: 1),
                Gba("Better armor", S(0xF35B), 1, op: "add", max: 2),
                Gba("Worse armor", S(0xF35B), 1, op: "sub"),
                Gba("Fairy in a bottle", S(0xF35C), 6, note: "Into the first bottle (gives one if they have none)."),
                Gba("Bee in a bottle", S(0xF35C), 7),
                Gba("Red potion", S(0xF35C), 3),
            };
            return GbaPack("alttpgba", "A Link to the Past (GBA)", "linktothepast",
                "The SNES game's save block, found at 0x02001FE0 and tried in \"Legend of Zelda, The - A Link to the Past & Four Swords (USA)\". " +
                "Four Swords (the multiplayer game) isn't covered.",
                pokes);
        }

        // -----------------------------------------------------------------
        //  Classic NES Series: The Legend of Zelda, Zelda II
        // -----------------------------------------------------------------
        // These run the NES game in an emulator, which keeps the NES's 2 KB of RAM at
        // 0x03007200: NES address $xxxx is at 0x03007200 + $xxxx. Addresses from Data
        // Crystal's NES RAM maps.
        private static long Nes(int addr) => 0x03007200 + addr;

        private static GamePack ClassicZelda()
        {
            const int Rupees = 0x066D, AddRupees = 0x067D, TakeRupees = 0x067E, Bombs = 0x0658, Keys = 0x066E;
            const int Hearts = 0x066F, Partial = 0x0670, Sword = 0x0657, Potion = 0x065E, Ring = 0x0662;
            var pokes = new List<GameMemoryEffect>
            {
                // Hearts are a nibble pair: containers - 1 above, filled - 1 below, plus the
                // part-filled one at $0670.
                Gba("Kill Link", Nes(Hearts), 0x0F, op: "clear", extra: To(Nes(Partial), "0"), note: "Link falls a moment later."),
                Gba("Down to half a heart", Nes(Hearts), 0x0F, op: "clear", extra: To(Nes(Partial), "0x7F")),
                Gba("Heart container", Nes(Hearts), 0x11, op: "add", max: 0xFF, note: "One more heart, filled."),
                Gba("Take a heart container", Nes(Hearts), 0x11, op: "sub", min: 0x22, note: "Never below three."),
                Gba("Life potion", Nes(Potion), 1, note: "Drink it from the item screen to heal."),
                Gba("Second potion", Nes(Potion), 2),
                Gba("Give 50 rupees", Nes(AddRupees), 50, note: "Counted up on screen, up to 255."),
                Gba("Take 50 rupees", Nes(TakeRupees), 50, note: "Counted down on screen."),
                Gba("Empty the wallet", Nes(Rupees), 0),
                Gba("Four bombs", Nes(Bombs), 4, op: "add", max: 16),
                Gba("Take the bombs", Nes(Bombs), 0),
                Gba("A key", Nes(Keys), 1, op: "add", max: 9),
                Gba("Take the sword", Nes(Sword), 0),
                Gba("Wooden sword", Nes(Sword), 1),
                Gba("White sword", Nes(Sword), 2),
                Gba("Magical sword", Nes(Sword), 3),
                Gba("Blue ring", Nes(Ring), 1, note: "Halves the damage Link takes (his colour doesn't change)."),
                Gba("Red ring", Nes(Ring), 2, note: "Quarters the damage Link takes."),
                Gba("Take the ring", Nes(Ring), 0),
            };
            return GbaPack("cz1", "Classic NES: The Legend of Zelda", "classicnesseriesthelegendofzelda",
                "The NES game's RAM, inside the GBA at 0x03007200; addresses from Data Crystal's NES RAM map, " +
                "tried in \"Classic NES Series - The Legend of Zelda (USA, Europe)\".",
                pokes);
        }

        private static GamePack ClassicZelda2()
        {
            const int Lives = 0x0700, Magic = 0x0773, Life = 0x0774, Attack = 0x0777, MagicLvl = 0x0778, LifeLvl = 0x0779;
            const int Keys = 0x0793, Thrusts = 0x0796;
            GameMemoryEffect Spell(string name, int at) =>
                Gba("Lend the " + name + " spell (60 s)", Nes(at), 1, seconds: 60, note: "Taken back after a minute (unless Link knew it already).");
            var pokes = new List<GameMemoryEffect>
            {
                Gba("Give a life", Nes(Lives), 1, op: "add", max: 9),
                Gba("Take a life", Nes(Lives), 1, op: "sub", min: 1, note: "Never below the last one."),
                Gba("Take a chunk of life", Nes(Life), 0x20, op: "sub", min: 1, note: "Never below a sliver: this one can't kill."),
                Gba("Down to a sliver of life", Nes(Life), 1, note: "One more hit and Link is down."),
                Gba("Drain the magic", Nes(Magic), 0),
                Gba("A key", Nes(Keys), 1, op: "add", max: 9),
                Gba("Attack level up", Nes(Attack), 1, op: "add", max: 8),
                Gba("Attack level down", Nes(Attack), 1, op: "sub", min: 1),
                Gba("Magic level up", Nes(MagicLvl), 1, op: "add", max: 8),
                Gba("Life level up", Nes(LifeLvl), 1, op: "add", max: 8),
                Spell("Jump", 0x077C),
                Spell("Fairy", 0x077E),
                Spell("Shield", 0x077B),
                Spell("Fire", 0x077F),
                Spell("Reflect", 0x0780),
                Spell("Thunder", 0x0782),
                Gba("Lend the up and down thrusts (60 s)", Nes(Thrusts), 0x14, op: "or", seconds: 60),
            };
            return GbaPack("cz2", "Classic NES: Zelda II", "zeldaiitheadventureoflink",
                "The NES game's RAM, inside the GBA at 0x03007200; addresses from Data Crystal's NES RAM map, " +
                "tried in \"Classic NES Series - Zelda II - The Adventure of Link (USA, Europe)\". " +
                "An empty life meter only ends Link on the next hit, so there's no kill.",
                pokes);
        }

        // -----------------------------------------------------------------
        //  Mega Man Zero 2, 3 and 4
        // -----------------------------------------------------------------
        // Addresses from each game's (unencrypted) CodeBreaker codes, checked in BizHawk. Zero's
        // health sits 0x10 past his invincibility timer in all three. Zero 1's codes are
        // encrypted, so it has no pack yet.
        private static List<GameMemoryEffect> ZeroPokes(long hp, long lives, long? maxHp, long? crystals)
        {
            long invincible = hp - 0x10;
            var list = new List<GameMemoryEffect>
            {
                Gba("Take 4 health", hp, 4, op: "sub", min: 1, note: "Never below 1: this one can't kill."),
                Gba("Down to 1 health", hp, 1, note: "One more hit and Zero is down."),
                Gba("Kill Zero", hp, 0, note: "Zero loses a life and starts the area again."),
                Gba("Invincible (15 s)", invincible, 2, hold: true, seconds: 15, note: "Hits do nothing for 15 seconds."),
                Gba("Give a life", lives, 1, op: "add", max: 9),
                Gba("Take a life", lives, 1, op: "sub", note: "Never below the last one."),
            };
            if (maxHp is long m) list.Insert(0, Gba("Refill health", hp, 0, op: "or", extra: To(hp, At(m))));
            if (crystals is long c)
            {
                list.Add(Gba("Give 500 E-crystals", c, 500, size: 2, op: "add", max: 9999));
                list.Add(Gba("Take 500 E-crystals", c, 500, size: 2, op: "sub"));
            }
            return list;
        }

        private static GamePack MegaManZero2() =>
            GbaPack("mmz2", "Mega Man Zero 2", "megamanzero2",
                "From the game's CodeBreaker codes, tried in \"Mega Man Zero 2 (USA)\". Other versions are laid out differently — try ▶ first.",
                ZeroPokes(hp: 0x02037D94, lives: 0x02036BB4, maxHp: 0x02037EED, crystals: 0x02037EEE));

        private static GamePack MegaManZero3() =>
            GbaPack("mmz3", "Mega Man Zero 3", "megamanzero3",
                "From the game's CodeBreaker codes, tried in \"Mega Man Zero 3 (USA)\". Other versions are laid out differently — try ▶ first.",
                ZeroPokes(hp: 0x02038044, lives: 0x020372B0, maxHp: null, crystals: 0x0203805A));

        private static GamePack MegaManZero4() =>
            GbaPack("mmz4", "Mega Man Zero 4", "megamanzero4",
                "From the game's CodeBreaker codes, tried in \"Mega Man Zero 4 (USA)\". Other versions are laid out differently — try ▶ first.",
                ZeroPokes(hp: 0x020366A4, lives: 0x02035910, maxHp: null, crystals: null));
    }
}
