using System.Collections.Generic;
using System.Linq;

namespace GameTracker.Models
{
    // The second batch of SNES packs from Crowd Control's list. Same rules as GamePacksSnes.cs:
    // each was tried in BizHawk 2.11 (Snes9x core) on the dump its note names, and anything
    // only seen to land ships switched off as "(test me)".
    public static partial class GamePackCatalog
    {
        private const string CartRam = "CARTRAM";

        // -----------------------------------------------------------------
        //  Super Mario World 2: Yoshi's Island
        // -----------------------------------------------------------------
        // brunovalads' disassembly wiki (WRAM and SuperFX RAM maps); tried on
        // "Super Mario World 2 - Yoshi's Island (USA) (Rev 1)". Yoshi's own state lives in the
        // SuperFX chip's RAM, which BizHawk shows as CARTRAM ($70:0000 is offset 0).
        private static GamePack YoshisIsland()
        {
            // The pause menu's item list: one byte a slot, the first at $0357.
            var items = new (string name, int id)[]
            {
                ("+10 stars", 1), ("+20 stars", 2), ("POW", 3), ("Full eggs", 4),
                ("Magnifying glass", 5), ("Watermelon", 7), ("Ice melon", 8), ("Fire melon", 9),
            };
            var pokes = new List<GameMemoryEffect>
            {
                // Stars are kept as tenths: 300 is 30 stars.
                Poke("Ten stars", 0x0396, 100, 2, op: "add", max: 300, note: "Counted up like the +10 item"),
                Poke("Take five stars", 0x03B6, 50, 2, op: "sub",
                     note: "While Baby Mario rides, the game tops a low count back up to 10"),
                Poke("Thirty stars", 0x03B6, 300, 2, note: "As much time as the countdown holds"),
                Poke("Give a life", 0x0379, 1, 2, op: "add", max: 999),
                Poke("Take a life", 0x0379, 1, 2, op: "sub"),
                Poke("Ten coins", 0x037B, 10, 2, op: "add", max: 999),
                Poke("Take ten coins", 0x037B, 10, 2, op: "sub"),
                Poke("Kill Yoshi", 0x00AC, 0x0E, 2, domain: CartRam, note: "The game's own spike death"),
                Poke("Hit Yoshi", 0x01D6, 0xA0, 2, domain: CartRam,
                     note: "Baby Mario floats off in his bubble and the countdown starts"),
            };
            foreach (var (name, id) in items)
                pokes.Add(Poke(name + " item (test me)", 0x0357, id, enabled: false,
                               note: "Into the first slot of the pause menu, replacing what's there"));
            pokes.Add(Poke("Random item (test me)", 0x0357, 1, values: string.Join(",", items.Select(i => i.id)),
                           enabled: false, note: "Into the first slot of the pause menu"));
            pokes.Add(Poke("Fire melon in his mouth (test me)", 0x016A, 1, 2, domain: CartRam,
                           extra: Also((0x0170, "30")), enabled: false, note: "Three fireballs to spit"));
            return Pack("yi", "Yoshi's Island", "yoshisisland",
                "Taken from the Yoshi's Island disassembly and tried in the real game (USA Rev 1). " +
                "Yoshi's state is in the cartridge's RAM, so those rows use the CARTRAM domain. " +
                "The pause-menu items wrote, but the menu wasn't seen.",
                pokes);
        }

        // -----------------------------------------------------------------
        //  Kirby Super Star
        // -----------------------------------------------------------------
        // Ankouno's disassembly of the US ROM ($6000-$7FFF window = CARTRAM - $6000), checked
        // against the US Action Replay codes; tried on "Kirby Super Star (USA)".
        private static GamePack KirbySuperStar()
        {
            var pokes = new List<GameMemoryEffect>
            {
                Poke("Kill Kirby", 0x137C, 0, 2, domain: CartRam),
                Poke("Hurt Kirby", 0x137C, 15, 2, op: "sub", min: 1, domain: CartRam),
                Poke("Full heal", 0x137C, 0x46, 2, domain: CartRam, extra: Also((0x137C, "@0x1380"))),
                Poke("One-hit KO (30 s)", 0x137C, 1, 2, seconds: 30, hold: true, domain: CartRam),
                Poke("Give a life", 0x137A, 1, 2, op: "add", max: 99, domain: CartRam),
                Poke("Take a life", 0x137A, 1, 2, op: "sub", domain: CartRam),
                Poke("Heal the helper (test me)", 0x137E, 0, 2, domain: CartRam, enabled: false,
                     extra: Also((0x137E, "@0x1382")), note: "Only when Kirby has a helper"),
                Poke("Boss nearly beaten (test me)", 0x1A19, 1, 2, domain: CartRam, enabled: false,
                     note: "One hit left in the boss"),
            };
            return Pack("kss", "Kirby Super Star", "kirbysuperstar",
                "Taken from the US disassembly and tried in the real game (USA). Everything is in the " +
                "cartridge's RAM (CARTRAM). Copy abilities are left out: writing one straight in " +
                "crashes the game, and candy invincibility lives in memory BizHawk can't reach.",
                pokes);
        }

        // -----------------------------------------------------------------
        //  Mega Man 7
        // -----------------------------------------------------------------
        // rom-studio's MM7 notes and the GameHacking code list; tried on "Mega Man 7 (USA)".
        private static GamePack MegaMan7()
        {
            var pokes = new List<GameMemoryEffect>
            {
                // Health is kept twice; both are written so neither puts the other back.
                Poke("Kill Mega Man", 0x0C2E, 0, extra: Also((0x0BD1, "0"))),
                Poke("Refill health", 0x0C2E, 0x1C, extra: Also((0x0BD1, "0x1C"))),
                Poke("Take 4 health", 0x0C2E, 4, op: "sub", min: 1, extra: Also((0x0BD1, "@0x0C2E"))),
                Poke("One-hit KO (30 s)", 0x0C2E, 1, seconds: 30, hold: true, extra: Also((0x0BD1, "1"))),
                Poke("Give a life", 0x0B81, 1, op: "add", max: 9),
                Poke("Take a life", 0x0B81, 1, op: "sub"),
                Poke("100 bolts", 0x0BA6, 100, 2, op: "add", max: 999),
                Poke("Take 100 bolts", 0x0BA6, 100, 2, op: "sub"),
                Poke("E-tank", 0x0BA0, 1, op: "add", max: 4),
                Poke("W-tank", 0x0BA1, 1, op: "add", max: 4),
                Poke("S-tank", 0x0BA2, 1, op: "add", max: 1),
                Poke("Back to the Mega Buster", 0x0BC7, 0),
                Poke("Odd colours (20 s)", 0x0C5E, 0x93, seconds: 20, hold: true,
                     note: "Shows from his next shot"),
                Poke("Invincible (test me)", 0x0C2F, 3, seconds: 15, hold: true, enabled: false),
            };
            // Each weapon's energy byte: bit 7 owned, the rest the bar (0x1C full).
            var weapons = new (string name, int n)[]
            {
                ("Freeze Cracker", 1), ("Thunder Bolt", 2), ("Junk Shield", 3), ("Scorch Wheel", 4),
                ("Slash Claw", 5), ("Noise Crush", 6), ("Danger Wrap", 7), ("Wild Coil", 8),
                ("Rush Search", 10), ("Rush Jet", 11), ("Rush Coil", 12),
            };
            foreach (var (name, n) in weapons)
                pokes.Add(Poke("Force " + name, 0x0B83 + 2 * n, 0x9C, extra: Also((0x0BC7, n.ToString())),
                               note: "Given full and switched to"));
            return Pack("mm7", "Mega Man 7", "megaman7",
                "Taken from rom-studio's notes and Action Replay codes, and tried in the real game (USA). " +
                "A forced weapon fires at once; Mega Man's colour catches up when the game redraws him.",
                pokes);
        }

        // -----------------------------------------------------------------
        //  Donkey Kong Country 2
        // -----------------------------------------------------------------
        // p4plus2's disassembly and the Archipelago client (both Rev 1); tried on
        // "Donkey Kong Country 2 - Diddy's Kong Quest (USA) (En,Fr) (Rev 1)".
        private static GamePack DonkeyKongCountry2()
        {
            var pokes = new List<GameMemoryEffect>
            {
                // The real count; the HUD counts itself up or down to it.
                Poke("Give a life", 0x08BE, 1, 2, op: "add", max: 99),
                Poke("Take a life", 0x08BE, 1, 2, op: "sub"),
                // Both Kongs' Y position (Diddy's slot, Dixie's slot) dropped below the level.
                Poke("Kill the Kongs", 0x0DEC, 0x0400, 2, extra: Also((0x0E4A, "0x400")),
                     note: "Drops them out of the level"),
                // Bananas are BCD: 0x0099 is 99.
                Poke("99 bananas", 0x096D, 0x0099, 2, note: "One away from a life"),
                Poke("A hundred bananas", 0x096D, 0x0100, 2, op: "add", max: 0x0999,
                     note: "Which the game turns into a life"),
                Poke("Take all bananas", 0x096D, 0, 2),
                Poke("Ten banana coins", 0x08CA, 10, 2, op: "add", max: 99),
                Poke("Take ten banana coins", 0x08CA, 10, 2, op: "sub"),
                Poke("Kremkoin", 0x08CC, 1, 2, op: "add", max: 99),
                Poke("Take a Kremkoin", 0x08CC, 1, 2, op: "sub"),
                Poke("DK coin", 0x08CE, 1, 2, op: "add", max: 99),
                Poke("Take a DK coin", 0x08CE, 1, 2, op: "sub"),
                Poke("All the KONG letters", 0x0902, 0x0F, note: "The life only comes from collecting them"),
                Poke("Invincible (15 s)", 0x16C8, 0xFF, 2, seconds: 15, hold: true,
                     extra: Also((0x16EE, "0xFF")), note: "Both Kongs flash and can't be hit"),
                Poke("Freeze the game (5 s)", 0x08C2, 0x40, op: "or", seconds: 5, hold: true,
                     note: "The pause flag, without the pause menu"),
            };
            return Pack("dkc2", "Donkey Kong Country 2", "donkeykongcountry2",
                "Taken from the disassembly and Archipelago's client, and tried in the real game " +
                "(USA Rev 1, the one Archipelago and Crowd Control use).",
                pokes);
        }

        // -----------------------------------------------------------------
        //  Super Ghouls 'n Ghosts
        // -----------------------------------------------------------------
        // FredYeye's disassembly (USA) and the US Action Replay codes; tried on
        // "Super Ghouls 'N Ghosts (USA)".
        private static GamePack SuperGhoulsNGhosts()
        {
            // Armor: $14BA what he wears, $14DD what a hit falls back from, $044A whether a hit
            // only breaks armor. Bit 0 of the weapon is its enchanted (bronze/gold) form, $14B2
            // the gold armor's magic.
            var pokes = new List<GameMemoryEffect>
            {
                Poke("Kill Arthur", 0x02A7, 0xFF, note: "Time over"),
                Poke("Gold armor", 0x14BA, 4,
                     extra: Also((0x14DD, "4"), (0x14B2, "1"), (0x14D3, "|1"), (0x044A, "1")),
                     note: "With magic and an enchanted weapon"),
                Poke("Bronze armor", 0x14BA, 3,
                     extra: Also((0x14DD, "3"), (0x14B2, "0"), (0x14D3, "|1"), (0x044A, "1"))),
                Poke("Steel armor", 0x14BA, 1,
                     extra: Also((0x14DD, "1"), (0x14B2, "0"), (0x14D3, "~1"), (0x044A, "1"))),
                Poke("Strip his armor", 0x14BA, 0,
                     extra: Also((0x14DD, "0"), (0x14B2, "0"), (0x14D3, "~1"), (0x044A, "0")),
                     note: "Boxers: the next hit kills"),
                Poke("Give a life", 0x02A4, 1, op: "add", max: 9, extra: Also((0x036D, "1"))),
                Poke("Take a life", 0x02A4, 1, op: "sub", extra: Also((0x036D, "1"))),
                Poke("Add a minute", 0x02A7, 1, op: "add", max: 9, extra: Also((0x0370, "1"))),
                Poke("Take a minute", 0x02A7, 1, op: "sub", extra: Also((0x0370, "1"))),
                Poke("Five seconds left", 0x02A7, 0,
                     extra: Also((0x02A8, "0"), (0x02A9, "5"), (0x0370, "1"))),
                Poke("Invincible (15 s)", 0x0276, 2, op: "or", seconds: 15, hold: true,
                     note: "Pits and the clock still kill"),
                Poke("Infinite jumps (15 s)", 0x14BC, 0, seconds: 15, hold: true),
                Poke("Moon gravity (test me)", 0x0458, 0x0F, seconds: 15, hold: true, enabled: false,
                     note: "Works, but when it ends mid-jump he may float until he jumps again"),
                Poke("Random weapon", 0x14D3, 0, values: "0,2,4,6,8,10,12", note: "Not enchanted"),
            };
            // Weapons keep their enchanted bit: clear the weapon, then set the new one.
            var weapons = new (string name, int id)[]
            {
                ("Lance", 0x00), ("Dagger", 0x02), ("Crossbow", 0x04), ("Scythe", 0x06),
                ("Torch", 0x08), ("Axe", 0x0A), ("Tri-blade", 0x0C),
            };
            foreach (var (name, id) in weapons)
                pokes.Add(Poke(name, 0x14D3, 0x0E, op: "clear",
                               extra: id == 0 ? "" : Also((0x14D3, "|" + Hex(id)))));
            return Pack("sgng", "Super Ghouls 'n Ghosts", "superghoulsnghosts",
                "Taken from the disassembly and tried in the real game (USA). The armor changes show " +
                "at once; the gold armor's shield only comes with a real pickup.",
                pokes);
        }

        // -----------------------------------------------------------------
        //  Zombies Ate My Neighbors
        // -----------------------------------------------------------------
        // Crowd Control's own open-source ZAMN pack (player 1's addresses); tried on
        // "Zombies Ate My Neighbors (USA)".
        private static GamePack ZombiesAteMyNeighbors()
        {
            var pokes = new List<GameMemoryEffect>
            {
                Poke("Kill the player", 0x1CB8, 0, note: "Player 1"),
                Poke("Hurt", 0x1CB8, 3, op: "sub", min: 1),
                Poke("Heal", 0x1CB8, 3, op: "add", max: 10),
                Poke("Full heal", 0x1CB8, 10),
                Poke("One-hit KO (30 s)", 0x1CB8, 1, seconds: 30, hold: true),
                Poke("Can't be hurt (30 s)", 0x1CB8, 10, seconds: 30, hold: true, note: "Health held full"),
                Poke("Give a life", 0x1D4C, 1, op: "add", max: 9),
                Poke("Take a life", 0x1D4C, 1, op: "sub"),
                Poke("Open the exit", 0x1D52, 0, extra: Also((0x1F9C, "+1")),
                     note: "No victims left, so the exit door appears; counts one more saved"),
                Poke("Squash the player (test me)", 0x0128, 0xF9D0, 2, enabled: false,
                     note: "Works while they're walking; at any other moment it may crash"),
                Poke("Monster form (test me)", 0x016A, 1, 2, extra: Also((0x016C, "1")), enabled: false,
                     note: "Didn't wear off in 30 s of testing"),
                Poke("Empty the squirt gun", 0x1CCC, 0, 2),
            };
            // Ammo and items are BCD: 0x0099 is 99. Adding one at a time and stopping at 9
            // keeps them valid.
            var guns = new (string name, int addr)[]
            {
                ("Squirt gun", 0x1CCC), ("Fire extinguisher", 0x1CCE), ("Martian bubble gun", 0x1CD0),
                ("Weed whacker", 0x1CD2), ("Ancient artifact", 0x1CD4), ("Bazooka", 0x1CD6),
                ("Soda cans", 0x1CD8), ("Tomatoes", 0x1CDA), ("Ice pops", 0x1CDC), ("Bananas", 0x1CDE),
                ("Plates", 0x1CE0), ("Silverware", 0x1CE2), ("Footballs", 0x1CE4), ("Flamethrower", 0x1CE6),
            };
            foreach (var (name, addr) in guns)
                pokes.Add(Poke(name + ": 99 shots", addr, 0x0099, 2));
            var items = new (string name, int addr)[]
            {
                ("Key", 0x1D0C), ("Sneakers", 0x1D0E), ("Monster potion", 0x1D10), ("Ghost potion", 0x1D12),
                ("Mystery potion", 0x1D14), ("First-aid kit", 0x1D1A), ("Pandora's box", 0x1D1C), ("Skull key", 0x1D1E),
            };
            foreach (var (name, addr) in items)
                pokes.Add(Poke(name, addr, 1, 2, op: "add", max: 9));
            return Pack("zamn", "Zombies Ate My Neighbors", "zombiesatemyneighbors",
                "Taken from Crowd Control's own pack for the game and tried in the real game (USA). " +
                "All of it is player 1's.",
                pokes);
        }
    }
}
