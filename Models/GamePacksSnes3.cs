using System.Collections.Generic;
using System.Linq;

namespace GameTracker.Models
{
    // The last six SNES packs from Crowd Control's list. Same rules as GamePacksSnes.cs:
    // each was tried in BizHawk 2.11 (Snes9x core) on the dump its note names, and anything
    // only seen to land ships switched off as "(test me)".
    public static partial class GamePackCatalog
    {
        // -----------------------------------------------------------------
        //  EarthBound
        // -----------------------------------------------------------------
        // The ebsrc disassembly, Data Crystal's RAM map and Archipelago's client; tried on
        // "EarthBound (USA)". Each party member has a $5F-byte record from $99CE: Ness, Paula,
        // Jeff, Poo. HP and PP each have a target (what the meter rolls towards) and the
        // rolling value; writing both makes a change show at once.
        private static GamePack EarthBound()
        {
            // (max HP, rolling HP, target HP) for Paula, Jeff and Poo.
            var others = new (int max, int roll, int target)[] { (0x9A37, 0x9A72, 0x9A74), (0x9A96, 0x9AD1, 0x9AD3), (0x9AF5, 0x9B30, 0x9B32) };
            var healAll = new List<(int, string)> { (0x9A15, "@0x99D8"), (0x9A13, "@0x99D8") };
            foreach (var (max, roll, target) in others) { healAll.Add((target, "@0x" + max.ToString("X4"))); healAll.Add((roll, "@0x" + max.ToString("X4"))); }

            // The battle table: enemies from slot 8 at $A21C, $4E bytes each; +29 is the first
            // status byte, where 1 means knocked out.
            var foes = Enumerable.Range(1, 7).Select(i => (0xA239 + i * 0x4E, "1")).ToArray();

            var pokes = new List<GameMemoryEffect>
            {
                Poke("Hurt Ness", 0x9A15, 10, 2, op: "sub", min: 1, extra: Also((0x9A13, "@0x9A15")),
                     note: "10 HP, never below 1"),
                Poke("Heal Ness", 0x9A15, 0, 2, op: "or", extra: Also((0x9A15, "@0x99D8"), (0x9A13, "@0x99D8")),
                     note: "Back to his maximum"),
                Poke("Heal the whole party", 0x9A15, 0, 2, op: "or", extra: Also(healAll.ToArray()),
                     note: "Ness, Paula, Jeff and Poo back to their maximum"),
                Poke("Kill Ness", 0x9A15, 0, 2, extra: Also((0x9A13, "0")),
                     note: "He falls unconscious; with nobody else standing it's game over"),
                Poke("Restore everyone's PP", 0x9A1B, 0, 2, op: "or",
                     extra: Also((0x9A1B, "@0x99DA"), (0x9A19, "@0x99DA"), (0x9A7A, "@0x9A39"), (0x9A78, "@0x9A39"),
                                 (0x9B38, "@0x9AF7"), (0x9B36, "@0x9AF7"))),
                Poke("Steal Ness's PP", 0x9A1B, 0, 2, extra: Also((0x9A19, "0"))),
                Poke("Give $100", 0x9831, 100, 4, op: "add", max: 99999),
                Poke("Give $1,000", 0x9831, 1000, 4, op: "add", max: 99999),
                Poke("Take $100", 0x9831, 100, 4, op: "sub"),
                Poke("Fast walk (30 s)", 0x9840, 3, seconds: 30, note: "The Skip Sandwich speed"),
                Poke("Poison Ness", 0x99DC, 5, note: "Drains his HP as he walks, and it can kill"),
                Poke("Give Ness a cold", 0x99DC, 7, note: "Drains a little HP now and then"),
                Poke("Cure Ness", 0x99DC, 0, extra: Also((0x99DD, "0"))),
                Poke("Mushroomize Ness (test me)", 0x99DD, 1, enabled: false,
                     note: "Should scramble his directions; it hadn't in a short walk"),
                Poke("Win the battle (test me)", 0xA239, 1, extra: Also(foes), enabled: false,
                     note: "Knocks out every enemy, so no EXP or money"),
            };
            return Pack("eb", "EarthBound", "earthbound",
                "Taken from the ebsrc disassembly and Archipelago's client, and tried in the real game (USA). " +
                "HP and PP rows write the rolling meter too, so the change shows at once. " +
                "Battle rows weren't seen in a battle.",
                pokes);
        }

        // -----------------------------------------------------------------
        //  Super Mario Kart
        // -----------------------------------------------------------------
        // MrL314 and Catador's RAM map (SMW Central) and Data Crystal; tried on
        // "Super Mario Kart (USA)". Player 1's kart is the $100-byte block at $1000.
        private static GamePack SuperMarioKart()
        {
            var items = new (string name, int id)[]
            {
                ("Mushroom", 0), ("Feather", 1), ("Star", 2), ("Banana", 3),
                ("Green shell", 4), ("Red shell", 5), ("Coin", 7), ("Lightning", 8),
            };
            const string boxNote = "In hand and used with A, though the box at the top keeps showing what it showed";
            var pokes = new List<GameMemoryEffect>();
            foreach (var (name, id) in items)
                pokes.Add(Poke(name, 0x0D70, id, extra: Also((0x0D71, "0xC0")), note: boxNote));
            pokes.Add(Poke("Random item", 0x0D70, 0, values: string.Join(",", items.Select(i => i.id)),
                           extra: Also((0x0D71, "0xC0")), note: boxNote));
            pokes.AddRange(new[]
            {
                Poke("Spin the item roulette", 0x0D71, 0xA0, note: "The game picks the item and shows it"),
                Poke("Take their item", 0x0D71, 0),
                Poke("Give a coin", 0x0E00, 1, 2, op: "add", max: 99, note: "Each coin raises the top speed"),
                Poke("Five coins", 0x0E00, 5, 2, op: "add", max: 99),
                Poke("Take a coin", 0x0E00, 1, 2, op: "sub"),
                Poke("Shrink them", 0x1084, 0x200, 2, note: "As if hit by lightning, for about eight seconds"),
                Poke("Spin out", 0x10A6, 0x0C, note: "As if they hit a banana"),
                Poke("Star power (test me)", 0x1086, 0x1F0, 2, enabled: false,
                     note: "The timer runs; the star's speed and music may not come with it"),
                Poke("Add a lap (test me)", 0x10C1, 1, op: "add", max: 0x85, enabled: false,
                     note: "Stored as lap + 128; the counter moved but no lap was finished in the test"),
                Poke("Take a lap (test me)", 0x10C1, 1, op: "sub", min: 0x80, enabled: false),
            });
            return Pack("smk", "Super Mario Kart", "supermariokart",
                "Taken from MrL314's RAM map and tried in the real game (USA), in a 50cc Grand Prix race. " +
                "Everything here is player 1's. A given item is real, but the box only redraws through the roulette.",
                pokes);
        }

        // -----------------------------------------------------------------
        //  Super Mario RPG: Legend of the Seven Stars
        // -----------------------------------------------------------------
        // Data Crystal's RAM map, the Yoshifanatic disassembly and the Archipelago world;
        // tried on "Super Mario RPG - Legend of the Seven Stars (USA)". The party's records
        // are at $7F:F800 (WRAM 0x1F800, $14 bytes each: Mario, Toadstool, Bowser, Geno,
        // Mallow); a battle works on its own copy at $7E:FA80, $80 bytes a slot.
        private static GamePack SuperMarioRpg()
        {
            var heal = new[] { 0x1F801, 0x1F815, 0x1F829, 0x1F83D, 0x1F851 }
                .Select(hp => (hp, "@0x" + (hp + 2).ToString("X5"))).ToArray();
            var pokes = new List<GameMemoryEffect>
            {
                Poke("Ten coins", 0x1F8AF, 10, 2, op: "add", max: 9999),
                Poke("Take ten coins", 0x1F8AF, 10, 2, op: "sub"),
                Poke("Give a Frog Coin", 0x1F8B3, 1, 2, op: "add", max: 999),
                Poke("Take a Frog Coin", 0x1F8B3, 1, 2, op: "sub"),
                Poke("Refill FP", 0x1F8B1, 0, op: "or", extra: Also((0x1F8B1, "@0x1F8B2"))),
                Poke("Drain FP", 0x1F8B1, 0),
                Poke("Five more max FP", 0x1F8B2, 5, op: "add", max: 99),
                Poke("Five less max FP", 0x1F8B2, 5, op: "sub", min: 1),
                Poke("Hurt Mario", 0x1F801, 10, 2, op: "sub", min: 1, note: "Outside battle; 10 HP, never below 1"),
                Poke("Heal the party", 0x1F801, 0, 2, op: "or", extra: Also(heal), note: "Outside battle"),
            };
            // In battle: Mario's slot. Status bits: 1 mute, 2 sleep, 4 poison, 8 fear,
            // $10 berserk, $20 mushroom, $40 scarecrow, $80 invincible.
            pokes.Add(Poke("Heal Mario in battle (test me)", 0xFA91, 0, 2, op: "or", extra: Also((0xFA91, "@0xFA93")), enabled: false));
            foreach (var (name, bit) in new[] { ("Invincible", 0x80), ("Poison", 4), ("Fear", 8), ("Berserk", 0x10), ("Mushroom", 0x20), ("Scarecrow", 0x40) })
                pokes.Add(Poke(name + " Mario in battle (test me)", 0xFAC0, bit, op: "or", enabled: false));
            pokes.Add(Poke("Cure Mario in battle (test me)", 0xFAC0, 0x7F, op: "clear", enabled: false));
            return Pack("smrpg", "Super Mario RPG", "supermariorpg",
                "Taken from Data Crystal's RAM map and the disassembly, and tried in the real game (USA) at Bowser's Keep. " +
                "The field rows wrote and held; the menu was shut there, so they weren't seen on a screen. " +
                "The battle rows weren't tried in a battle.",
                pokes);
        }

        // -----------------------------------------------------------------
        //  Donkey Kong Country 3
        // -----------------------------------------------------------------
        // BlueImp78's disassembly and practice hack, checked against Archipelago; tried on
        // "Donkey Kong Country 3 - Dixie Kong's Double Trouble! (USA) (En,Fr)". Bananas are
        // BCD and have a separate HUD copy at $18CD.
        private static GamePack DonkeyKongCountry3()
        {
            var pokes = new List<GameMemoryEffect>
            {
                Poke("Give a life", 0x05D5, 1, 2, op: "add", max: 99, note: "The HUD counts up to it"),
                Poke("Take a life", 0x05D5, 1, 2, op: "sub"),
                Poke("Kill the Kongs", 0x05AF, 0x4000, 2, op: "clear",
                     extra: Also((0x17C6, "0x23"), (0x17C8, "@0x04F9")), note: "Drops the second Kong, then hurts the one left"),
                Poke("Hurt the lead Kong", 0x17C6, 0x23, 2, extra: Also((0x17C8, "@0x04F9")),
                     note: "The game's own hit: the other Kong takes over, or a lone Kong dies"),
                Poke("Ten bananas", 0x05D3, 0x10, 2, op: "add", max: 0x99, extra: Also((0x18CD, "@0x05D3")),
                     note: "Bananas are decimal digits; the HUD counts up"),
                Poke("99 bananas", 0x05D3, 0x99, 2, extra: Also((0x18CD, "0x99"))),
                Poke("Take all the bananas", 0x05D3, 0, 2, extra: Also((0x18CD, "0"), (0x18CB, "0"))),
                Poke("Ten Bear Coins", 0x05C9, 10, 2, op: "add", max: 999),
                Poke("Take ten Bear Coins", 0x05C9, 10, 2, op: "sub"),
                Poke("Give a Bonus Coin", 0x05CB, 1, 2, op: "add", max: 99),
                Poke("Give a DK Coin", 0x05CF, 1, 2, op: "add", max: 99),
                Poke("Take a DK Coin", 0x05CF, 1, 2, op: "sub"),
                Poke("All the KONG letters", 0x05D7, 0x0F, 2, note: "The life only comes from collecting them"),
                Poke("Take the KONG letters", 0x05D7, 0, 2),
                Poke("Invincible (10 s)", 0x00CA, 600, 2, note: "The invincibility barrel's timer, flashing and all"),
                Poke("Freeze the game (5 s)", 0x05AF, 0x40, 2, op: "or", seconds: 5, hold: true,
                     note: "The pause flag, without the pause menu"),
            };
            return Pack("dkc3", "Donkey Kong Country 3", "donkeykongcountry3",
                "Taken from BlueImp78's disassembly and Archipelago's client, and tried in the real game " +
                "(USA, the one Archipelago uses) in Lakeside Limbo.",
                pokes);
        }

        // -----------------------------------------------------------------
        //  Bubsy in Claws Encounters of the Furred Kind
        // -----------------------------------------------------------------
        // No public RAM map, so these were traced in the ROM and checked against the
        // Game Genie and Action Replay codes; tried on "Bubsy in - Claws Encounters of the
        // Furred Kind (USA)". Lives, yarn and the clock are decimal digits (BCD), and the
        // lives counter shows one more than it holds.
        private static GamePack Bubsy()
        {
            var pokes = new List<GameMemoryEffect>
            {
                Poke("Kill Bubsy", 0x00DF, 0, extra: Also((0x00E0, "0")),
                     note: "Runs the clock out: he dies of time-out once he's on the ground"),
                Poke("Give a life", 0x020D, 1, op: "add", max: 9, note: "Single digits only, so it stops at 10 shown"),
                Poke("Ten lives", 0x020D, 0x10, op: "add", max: 0x98),
                Poke("Down to his last life", 0x020D, 0),
                Poke("Hundred yarn balls", 0x0219, 0x100, 2, op: "add", max: 0x9999),
                Poke("Take all his yarn", 0x0219, 0, 2),
                Poke("Add a minute", 0x00E0, 1, op: "add", max: 9),
                Poke("Take a minute", 0x00E0, 1, op: "sub"),
                Poke("Freeze the clock (30 s)", 0x00DF, 0, op: "or", seconds: 30, hold: true),
                Poke("Can't stop running (10 s)", 0x0016, 0x0600, 2, seconds: 10, hold: true,
                     note: "Pushed right at full tilt"),
            };
            return Pack("bubsy", "Bubsy", "bubsyinclaws",
                "Traced in the ROM (there is no public RAM map) and tried in the real game (USA), in chapter 1. " +
                "Lives, yarn and the clock are decimal digits, which is why the amounts are what they are.",
                pokes);
        }

        // -----------------------------------------------------------------
        //  SimCity
        // -----------------------------------------------------------------
        // Traced in the ROM, with the TASVideos thread and the Action Replay codes; tried on
        // "SimCity (USA)". Nearly every variable is a 16-bit word; funds are 32-bit binary.
        private static GamePack SimCity()
        {
            var pokes = new List<GameMemoryEffect>
            {
                Poke("Give $1,000", 0x0B9D, 1000, 4, op: "add", max: 999999),
                Poke("Give $10,000", 0x0B9D, 10000, 4, op: "add", max: 999999),
                Poke("Take $10,000", 0x0B9D, 10000, 4, op: "sub"),
                Poke("Fire", 0x0197, 1, 2, op: "or", note: "Dr. Wright tells them about it"),
                Poke("Flood", 0x0197, 2, 2, op: "or"),
                Poke("Tornado", 0x0197, 8, 2, op: "or"),
                Poke("Earthquake", 0x0197, 0x10, 2, op: "or"),
                Poke("Bowser attack", 0x0197, 0x20, 2, op: "or"),
                Poke("Plane crash (test me)", 0x0197, 4, 2, op: "or", enabled: false,
                     note: "Only happens if a plane is already flying"),
                Poke("Fast speed", 0x0193, 0, 2),
                Poke("Medium speed", 0x0193, 1, 2),
                Poke("Slow speed", 0x0193, 2, 2),
                Poke("Stop time (30 s)", 0x0193, 3, 2, seconds: 30, note: "Then back to the speed it was"),
                Poke("A year later", 0x0B53, 1, 2, op: "add"),
            };
            return Pack("simcity", "SimCity", "simcity",
                "Traced in the ROM and tried in the real game (USA) on a new city. " +
                "A disaster waits while one of Dr. Wright's messages is still up.",
                pokes, "simcity2000", "simcityjr");
        }
    }
}
