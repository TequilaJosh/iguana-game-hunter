using System.Collections.Generic;

namespace GameTracker.Models
{
    // The PlayStation games on Crowd Control's list. Same rules as King's Field in
    // GamePacksPsx.cs: offsets into BizHawk's "MainRAM", taken from GameShark / CodeBreaker
    // code lists and open-source tools for each disc. None of these has been tried in the
    // real game yet. An effect ships switched on only where two separate sources agree on
    // the address; anything that rests on one source alone ships off, marked "(test me)".
    public static partial class GamePackCatalog
    {
        // -----------------------------------------------------------------
        //  Castlevania: Symphony of the Night (USA) — SLUS-00067
        // -----------------------------------------------------------------
        // From SotnApi, the address list behind SotnRandoTools (the randomizer's BizHawk
        // tool, whose "Khaos" mode is a chat-controls-the-game mode of its own). Alucard's
        // stats are 32-bit; subweapon, hand slots and the invincibility timer are one byte.
        //
        // Tried in BizHawk (Nymashock) on the US disc, in Richter's prologue, where the same
        // stats belong to Richter: HP, MP, hearts, gold and the subweapon all land and the
        // HUD follows, and the game counts poison down. Curse was cleared at once (Richter
        // may not take it), and invincibility and the Crissaegrim need Alucard to judge.
        private static GamePack SymphonyOfTheNight()
        {
            const int Hp = 0x097BA0, MaxHp = 0x097BA4, Hearts = 0x097BA8, MaxHearts = 0x097BAC;
            const int Mp = 0x097BB0, MaxMp = 0x097BB4, Gold = 0x097BF0, Subweapon = 0x097BFC;
            const int RightHand = 0x097C00, Poison = 0x072F00, Curse = 0x072F03, PotionInvincible = 0x072F1C;

            var pokes = new List<GameMemoryEffect>
            {
                Ps("Refill HP", Hp, 0, size: 4, op: "add", extra: Also((Hp, From(MaxHp))), note: "HP back to the maximum"),
                Ps("Set HP to 1", Hp, 1, size: 4, note: "One hit from death"),
                Ps("Refill MP", Mp, 0, size: 4, op: "add", extra: Also((Mp, From(MaxMp)))),
                Ps("Drain MP", Mp, 0, size: 4, note: "No spells or forms until it recovers"),
                Ps("Refill hearts", Hearts, 0, size: 4, op: "add", extra: Also((Hearts, From(MaxHearts)))),
                Ps("Set hearts to 1", Hearts, 1, size: 4, note: "One subweapon throw left"),
                Ps("Give 1000 gold", Gold, 1000, size: 4, op: "add", max: 999999),
                Ps("Take 1000 gold", Gold, 1000, size: 4, op: "sub"),

                // ---- subweapons: one byte, 0 none, 1 dagger ... 6 stopwatch.
                Ps("Give the Stopwatch", Subweapon, 6, size: 1),
                Ps("Give Holy Water", Subweapon, 3, size: 1),
                Ps("Give the Axe", Subweapon, 2, size: 1),
                Ps("Give the Cross", Subweapon, 4, size: 1),
                Ps("Give the Bible", Subweapon, 5, size: 1),
                Ps("Take their subweapon", Subweapon, 0, size: 1),

                // ---- one source's timers and slots: try them first.
                Ps("Invincible (15 s) (test me)", PotionInvincible, 0x80, size: 1, seconds: 15, hold: true, enabled: false,
                   note: "The timer a Resist potion's invincibility uses"),
                Ps("Poison them", Poison, 0x0400, note: "Weaker attacks until it wears off"),
                Ps("Curse them (test me)", Curse, 0x0400, enabled: false, note: "Can't attack until it wears off"),
                Ps("Equip the Crissaegrim (test me)", RightHand, 164, size: 1, enabled: false,
                   note: "Puts it straight in the right hand; whatever was there is lost, and the stats may " +
                         "only update after the menu is opened"),
            };

            return PsxPack("sotn", "Castlevania: Symphony of the Night", "castlevaniasymphonyofthenight",
                "For the US disc (SLUS-00067). Addresses from SotnApi, the list SotnRandoTools uses inside " +
                "BizHawk, and tried in the game: HP, MP, hearts, gold, subweapons and poison work. " +
                "Invincibility, curse and the Crissaegrim are off as \"(test me)\" until seen on Alucard.",
                pokes, "japan", "europe", "dracula", "psp", "saturn");
        }

        // -----------------------------------------------------------------
        //  Mega Man 8 (USA) — SLUS-00453
        // -----------------------------------------------------------------
        // PSX Data Center's and Almar's Guides' code lists agree on health (the high byte of
        // the 16-bit $15E282, so $15E283, full at 40) and lives ($1C3370); the BizHawk
        // shuffler's Mega Man plugin reads the same two bytes. Weapons are four bytes each
        // from $1B1EB0: "have it" then energy in the second half's high byte.
        private static GamePack MegaMan8()
        {
            const int Hp = 0x15E283, Lives = 0x1C3370, Invincible = 0x15E2AB, Weapons = 0x1B1EB2;

            var refillWeapons = new List<(int, string)>();
            for (int i = 1; i < 9; i++) refillWeapons.Add((Weapons + 4 * i, "0x2800"));

            var pokes = new List<GameMemoryEffect>
            {
                Ps("Refill health", Hp, 40, size: 1),
                Ps("Hurt Mega Man", Hp, 8, size: 1, op: "sub", min: 1, note: "8 of 40, never below 1"),
                Ps("Down to 1 health", Hp, 1, size: 1),
                Ps("Give a life", Lives, 1, size: 1, op: "add", max: 9),
                Ps("Take a life", Lives, 1, size: 1, op: "sub"),

                Ps("Invincible (15 s) (test me)", Invincible, 0x2D, size: 1, seconds: 15, hold: true, enabled: false,
                   note: "The code lists' invincibility, held"),
                Ps("Refill every weapon (test me)", Weapons, 0x2800, extra: Also(refillWeapons.ToArray()), enabled: false,
                   note: "Only the weapons they already have"),
                Ps("Kill Mega Man (test me)", Hp, 0, size: 1, enabled: false,
                   note: "Health to 0; the game may wait for the next hit to notice"),
            };

            return PsxPack("mm8", "Mega Man 8", "megaman8",
                "For the US disc (SLUS-00453). Health and lives come from two code lists and the BizHawk " +
                "shuffler's Mega Man plugin; not yet tried here. The rest is off as \"(test me)\".",
                pokes, "japan", "europe", "saturn", "rockman");
        }

        // -----------------------------------------------------------------
        //  Mega Man X4 (USA) — SLUS-00561
        // -----------------------------------------------------------------
        // Both code lists and the shuffler plugin: health $141924 (low 7 bits), max health
        // $172206, lives $172204. Weapon energy is one byte per weapon from $141970.
        private static GamePack MegaManX4()
        {
            const int Hp = 0x141924, MaxHp = 0x172206, Lives = 0x172204, Invincible = 0x141929, Weapons = 0x141970;

            var pokes = new List<GameMemoryEffect>
            {
                Ps("Refill health", Hp, 0, size: 1, op: "add", extra: Also((Hp, From(MaxHp)))),
                Ps("Hurt X", Hp, 4, size: 1, op: "sub", min: 1, note: "4 health, never below 1"),
                Ps("Down to 1 health", Hp, 1, size: 1),
                Ps("Give a life", Lives, 1, size: 1, op: "add", max: 9),
                Ps("Take a life", Lives, 1, size: 1, op: "sub"),

                Ps("Invincible (15 s) (test me)", Invincible, 1, size: 1, seconds: 15, hold: true, enabled: false),
                Ps("Refill every weapon (test me)", Weapons, 0x3030,
                   extra: Also((Weapons + 2, "0x3030"), (Weapons + 4, "0x3030"), (Weapons + 6, "0x3030"), (Weapons + 8, "0x3030")),
                   enabled: false, note: "Only the weapons they already have"),
                Ps("Empty every weapon (test me)", Weapons, 0,
                   extra: Also((Weapons + 2, "0"), (Weapons + 4, "0"), (Weapons + 6, "0"), (Weapons + 8, "0")),
                   enabled: false, note: "Buster only until they refill"),
            };

            return PsxPack("mmx4", "Mega Man X4", "megamanx4",
                "For the US disc (SLUS-00561). Health and lives come from two code lists and the BizHawk " +
                "shuffler's Mega Man plugin; not yet tried here. Weapons and invincibility are off as \"(test me)\".",
                pokes, "japan", "europe", "saturn", "rockman");
        }

        // -----------------------------------------------------------------
        //  Mega Man Legends (USA) — SLUS-00603
        // -----------------------------------------------------------------
        // Both code lists: life at $0B521E (16-bit) and zenny at $0C1B2C (32-bit). The
        // shuffler plugin reads life there too, and its max at $0B5260.
        private static GamePack MegaManLegends()
        {
            const int Life = 0x0B521E, MaxLife = 0x0B5260, Zenny = 0x0C1B2C;
            const int Invincible = 0x0B52C0, Invisible = 0x0B52C1;

            var pokes = new List<GameMemoryEffect>
            {
                Ps("Give 100 zenny", Zenny, 100, size: 4, op: "add", max: 999999),
                Ps("Give 1000 zenny", Zenny, 1000, size: 4, op: "add", max: 999999),
                Ps("Take 100 zenny", Zenny, 100, size: 4, op: "sub"),
                Ps("Take 1000 zenny", Zenny, 1000, size: 4, op: "sub"),

                Ps("Refill life (test me)", Life, 0, op: "add", extra: Also((Life, From(MaxLife))), enabled: false,
                   note: "Copies the max from the one address only the shuffler plugin names"),
                Ps("Hurt Mega Man (test me)", Life, 8, op: "sub", min: 1, enabled: false),
                Ps("Down to 1 life (test me)", Life, 1, enabled: false),
                Ps("Invincible (15 s) (test me)", Invincible, 1, size: 1, seconds: 15, hold: true, enabled: false),
                Ps("Invisible Mega Man (15 s) (test me)", Invisible, 0x1F, size: 1, seconds: 15, hold: true, enabled: false),
            };

            return PsxPack("mml", "Mega Man Legends", "megamanlegends",
                "For the US disc (SLUS-00603). Zenny is where two code lists agree; life, invincibility and " +
                "invisibility rest on one list and are off as \"(test me)\". Not yet tried here.",
                pokes, "legends2", "japan", "europe", "misadventures", "tron");
        }

        // -----------------------------------------------------------------
        //  Pepsiman (Japan) — SLPS-01762
        // -----------------------------------------------------------------
        // Pepsiman only came out in Japan (in English). One CodeBreaker list for it, so
        // everything is "(test me)".
        private static GamePack Pepsiman()
        {
            const int Lives = 0x095770, Energy = 0x0958A8, Cans = 0x0958E8, Time = 0x095988, Invincible = 0x09EF40;

            var pokes = new List<GameMemoryEffect>
            {
                Ps("Refill energy (test me)", Energy, 3, size: 1, enabled: false),
                Ps("Drain energy (test me)", Energy, 1, size: 1, enabled: false, note: "One more knock and he's down"),
                Ps("Give an extra life (test me)", Lives, 1, size: 1, op: "add", max: 99, enabled: false),
                Ps("Take a life (test me)", Lives, 1, size: 1, op: "sub", enabled: false),
                Ps("Give 10 Pepsi cans (test me)", Cans, 10, size: 1, op: "add", max: 255, enabled: false),
                Ps("Take 10 Pepsi cans (test me)", Cans, 10, size: 1, op: "sub", enabled: false),
                Ps("Give 10 seconds (test me)", Time, 600, op: "add", max: 30000, enabled: false,
                   note: "Assumes the clock counts frames (60 a second)"),
                Ps("Take 10 seconds (test me)", Time, 600, op: "sub", min: 60, enabled: false),
                Ps("Invincible (15 s) (test me)", Invincible, 0xFF, size: 1, seconds: 15, hold: true, enabled: false),
            };

            return PsxPack("pepsi", "Pepsiman", "pepsiman",
                "For the Japanese disc (SLPS-01762), the only release. From one CodeBreaker list, so every " +
                "effect is off as \"(test me)\". Try each with ▶ before chat gets it.",
                pokes);
        }

        // -----------------------------------------------------------------
        //  Rayman (USA) — SLUS-00005
        // -----------------------------------------------------------------
        // PSX Data Center's and Almar's Guides' GameShark lists agree on lives ($1E4D50) and
        // the glove ($0AE9C8). Almar's Action Replay list puts tings six bytes after lives.
        // The lists disagree about health, so that one is off.
        private static GamePack Rayman()
        {
            const int Lives = 0x1E4D50, Tings = 0x1E4D56, Health = 0x1F6200, Continues = 0x1E6068, Glove = 0x0AE9C8;

            var pokes = new List<GameMemoryEffect>
            {
                Ps("Give a life", Lives, 1, size: 1, op: "add", max: 99),
                Ps("Take a life", Lives, 1, size: 1, op: "sub"),
                Ps("Fully upgraded fist", Glove, 0x0D0D, note: "The golden fist, at full power"),

                Ps("Restore health (test me)", Health, 2, size: 1, enabled: false,
                   note: "The lists don't agree this is health"),
                Ps("Give 10 tings (test me)", Tings, 10, size: 1, op: "add", max: 99, enabled: false),
                Ps("Take 10 tings (test me)", Tings, 10, size: 1, op: "sub", enabled: false),
                Ps("69 tings (test me)", Tings, 69, size: 1, enabled: false),
                Ps("Give a continue (test me)", Continues, 1, size: 1, op: "add", max: 9, enabled: false),
                Ps("Weak fist (test me)", Glove, 0, enabled: false, note: "Back to the starting fist"),
            };

            return PsxPack("rayman", "Rayman", "rayman",
                "For the US disc (SLUS-00005). Lives and the fist are where two code lists agree; health, " +
                "tings and continues are off as \"(test me)\". Not yet tried here.",
                pokes, "rayman2", "rayman3", "brain", "junior", "jr", "rush", "japan", "europe", "forever");
        }

        // -----------------------------------------------------------------
        //  Resident Evil (USA) — SLUS-00170
        // -----------------------------------------------------------------
        // Almar's Guides' GameShark and CodeBreaker lists: health is $0C51AC, full at 140
        // (the "Version 1" code). One site, so it's all "(test me)".
        private static GamePack ResidentEvil()
        {
            const int Health = 0x0C51AC, Skating = 0x0C51E2;

            var pokes = new List<GameMemoryEffect>
            {
                Ps("Full health (test me)", Health, 140, enabled: false),
                Ps("Hurt them (test me)", Health, 30, op: "sub", min: 1, enabled: false, note: "30 of 140, never below 1"),
                Ps("Danger! (test me)", Health, 20, enabled: false, note: "Health down to the red"),
                Ps("Skating mode (20 s) (test me)", Skating, 0x0101, seconds: 20, enabled: false,
                   note: "The code list's slide-everywhere mode"),
            };

            return PsxPack("re1", "Resident Evil", "residentevil",
                "For the original US disc (SLUS-00170), not the Director's Cut. From one site's code lists, " +
                "so every effect is off as \"(test me)\". Try each with ▶ before chat gets it.",
                pokes, "residentevil2", "residentevil3", "directorscut", "survivor", "nemesis", "codeveronica", "japan", "europe", "biohazard");
        }

        // -----------------------------------------------------------------
        //  Spyro the Dragon (USA) — SCUS-94228
        // -----------------------------------------------------------------
        // PSX Data Center's and Almar's Guides' lists agree on lives ($07582C) and Sparx
        // ($078BBC: 3 gold, 2 blue, 1 green, 0 gone). Gems and the superflame come from
        // Almar's list alone.
        private static GamePack Spyro()
        {
            const int Lives = 0x07582C, Sparx = 0x078BBC, Gems = 0x075860, Superflame = 0x078768;

            var pokes = new List<GameMemoryEffect>
            {
                Ps("Heal Spyro", Sparx, 3, note: "Sparx back to gold"),
                Ps("Damage Spyro", Sparx, 1, op: "sub", min: 1, note: "Sparx loses a colour, never below green"),
                Ps("No Sparx", Sparx, 0, note: "The next hit costs a life"),
                Ps("Give a life", Lives, 1, op: "add", max: 99),
                Ps("Take a life", Lives, 1, op: "sub"),

                Ps("Give 50 gems (test me)", Gems, 50, op: "add", max: 65535, enabled: false,
                   note: "Changes the overall gem count, not the level's"),
                Ps("Take 50 gems (test me)", Gems, 50, op: "sub", enabled: false),
                Ps("Super flame (20 s) (test me)", Superflame, 0x02DA, seconds: 20, hold: true, enabled: false),
            };

            return PsxPack("spyro", "Spyro the Dragon", "spyrothedragon",
                "For the US disc (SCUS-94228). Lives and Sparx are where two code lists agree; gems and the " +
                "super flame are off as \"(test me)\". Not yet tried here.",
                pokes, "japan", "europe", "demo");
        }

        // -----------------------------------------------------------------
        //  Tony Hawk's Pro Skater 2 (USA) — SLUS-01066
        // -----------------------------------------------------------------
        // The game's own cheat switches sit in a row from $0BBD3C, four bytes each, written
        // as two 16-bit 1s by Almar's Guides' GameShark list. Turning one on
        // for a while and back off is the same as the pause-menu cheat. One site, so they're
        // all "(test me)".
        private static GamePack TonyHawk2()
        {
            const long On = 0x00010001;
            GameMemoryEffect Cheat(string label, int addr, double seconds, string note = "") =>
                Ps(label + " (" + seconds + " s) (test me)", addr, On, size: 4, seconds: seconds, enabled: false, note: note);

            var pokes = new List<GameMemoryEffect>
            {
                Ps("Full special (test me)", 0x1EB9DC, 0x02EF, enabled: false, note: "Fills the special meter"),
                Cheat("Always special", 0x0BBD48, 20),
                Cheat("Perfect balance", 0x0BBD44, 20),
                Cheat("Moon physics", 0x0BBD68, 20, "Low gravity"),
                Cheat("Big heads", 0x0BBD5C, 30),
                Cheat("Kid mode", 0x0BBD40, 30),
                Cheat("Wireframe", 0x0BBD54, 20),
                Cheat("Slow tricks", 0x0BBD58, 20),
                Cheat("Sim mode", 0x0BBD60, 20, "Realistic physics"),
                Cheat("Disco", 0x0BBD6C, 20),
                Cheat("Mirror the level", 0x0BBD70, 30),
            };

            return PsxPack("thps2", "Tony Hawk's Pro Skater 2", "tonyhawksproskater2",
                "For the US disc (SLUS-01066). The game's own cheat switches, from one site's code list, so " +
                "every effect is off as \"(test me)\". Try each with ▶ before chat gets it.",
                pokes, "japan", "europe");
        }
    }
}
