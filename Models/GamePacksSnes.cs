using System;
using System.Collections.Generic;
using System.Linq;

namespace GameTracker.Models
{
    // Ready-made packs for the SNES games Crowd Control covers. Addresses are offsets into
    // BizHawk's main SNES memory ("WRAM": 0x0000 is $7E0000, 0x10000 is $7F0000), so a
    // poke leaves Domain empty -- except where a game keeps its state in the cartridge's own
    // RAM (Yoshi's Island, Kirby Super Star), which BizHawk calls "CARTRAM".
    //
    // Each pack was tried against the dump named in its note, in BizHawk 2.11 (Snes9x core):
    // the poke made, the game run on, and RAM and the screen checked. Anything that only
    // got as far as "the value stuck" — no way to see the effect from where the test stood —
    // ships switched off with "(test me)" in its name.
    public static partial class GamePackCatalog
    {
        // ---- builders shared by the SNES packs ----

        private static GameMemoryEffect Poke(string label, int addr, long value, int size = 1,
            string op = "set", int min = 0, int max = 0, string extra = "", double seconds = 0,
            bool hold = false, string values = "", string note = "", bool enabled = true, string domain = "") =>
            new()
            {
                Label = label,
                Domain = domain,
                Address = "0x" + addr.ToString("X4"),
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

        /// <summary>"0x0F32:0;0x0F33:1" from (address, value) pairs. Values are text so they
        /// can copy ("@0x0094+40") or move ("+100", "|0x20", "~0x08").</summary>
        private static string Also(params (int addr, string value)[] writes) =>
            string.Join(";", writes.Select(w => "0x" + w.addr.ToString("X4") + ":" + w.value));

        private static string Hex(long v) => "0x" + v.ToString("X");

        private static GamePack Pack(string id, string name, string match, string note,
                                     List<GameMemoryEffect> pokes, params string[] avoid)
        {
            for (int i = 0; i < pokes.Count; i++) pokes[i].Id = id + "_" + (i + 1);
            return new GamePack { Id = id, Name = name, System = "SNES", Match = match, Avoid = avoid, Note = note, Pokes = pokes };
        }

        // -----------------------------------------------------------------
        //  Super Mario World
        // -----------------------------------------------------------------
        // SMW Central's RAM map and the SMWDisX disassembly; tried on "Super Mario World (USA)".
        private static GamePack SuperMarioWorld()
        {
            var kill = Also((0x007D, "0x90"), (0x1DFB, "9"), (0x0DDA, "0xFF"), (0x140D, "0"),
                            (0x1496, "0x30"), (0x009D, "0x30"), (0x1407, "0"), (0x188A, "0"));
            var pokes = new List<GameMemoryEffect>
            {
                // ---- power-ups: $19 is Mario's form. 0 small, 1 big, 2 cape, 3 fire.
                Poke("Take their power-up", 0x0019, 0, note: "Back to small Mario"),
                Poke("Mushroom", 0x0019, 1),
                Poke("Cape feather", 0x0019, 2),
                Poke("Fire flower", 0x0019, 3),
                Poke("Random power-up", 0x0019, 1, values: "1,2,3"),
                // ---- the item box: 1 mushroom, 2 flower, 3 star, 4 feather.
                Poke("Mushroom in the item box", 0x0DC2, 1),
                Poke("Random item in the box", 0x0DC2, 1, values: "1,2,3,4"),

                // ---- lives and coins. Giving goes through the game's own queues, so it
                // counts up with the 1-up sound and turns 100 coins into a life by itself.
                Poke("Give a life", 0x18E4, 1, note: "With the 1-up sound"),
                Poke("Take a life", 0x0DBE, 1, op: "sub"),
                Poke("Ten coins", 0x13CC, 10),

                Poke("Star power", 0x1490, 0xFF, extra: Also((0x1DFB, "0x0D")), note: "With the star music"),
                // What the game's own kill routine writes.
                Poke("Kill them", 0x0071, 9, extra: kill),

                // ---- the clock: one decimal digit a byte. The game only kills on the tick
                // from 001 to 000, so "time's up" leaves it at 001 and lets it run out.
                Poke("Time's up!", 0x0F31, 0, extra: Also((0x0F32, "0"), (0x0F33, "1"), (0x0F30, "0"))),
                Poke("Add 100 seconds", 0x0F31, 1, op: "add", max: 9),
                Poke("Take 100 seconds", 0x0F31, 1, op: "sub"),
                Poke("Stop the clock", 0x0F30, 0x28, seconds: 20, hold: true,
                     note: "Keeps the second counter from ever running down"),

                // ---- physics. Both are the level's own flags, so they stay until put back.
                Poke("Underwater", 0x0085, 1, seconds: 15, note: "Swimming everywhere"),
                Poke("Ice physics", 0x0086, 0x80, seconds: 20, note: "Everything is slippery"),
                Poke("Blue P-switch", 0x14AD, 0xB0, extra: Also((0x1DFB, "0x0E"))),
                Poke("Silver P-switch", 0x14AE, 0xB0, extra: Also((0x1DFB, "0x0E")),
                     note: "Enemies on screen turn into silver coins"),
                Poke("Freeze Mario", 0x13FB, 1, seconds: 5, hold: true,
                     note: "He can't move, but the enemies can"),
                Poke("Launch them", 0x007D, 0x80, note: "Up into the air"),
                Poke("Screen shake", 0x1887, 0x40),
                Poke("End the level", 0x1493, 0xFF, note: "Walks off like they hit the goal"),

                // ---- spawning. A free-ish slot (9) is filled the way the game's own spawn
                // code does it, the sprite's property bytes copied from the ROM tables, and
                // marked "initialise": the game sets it going next frame.
                SmwSpawn("Spawn a koopa", 0x04, new byte[] { 0x10, 0x40, 0x0A, 0x00, 0x02, 0xA0 }, 40),
                SmwSpawn("Drop a mushroom", 0x74, new byte[] { 0x00, 0x00, 0x08, 0xC2, 0x28, 0x40 }, 30),
                SmwSpawn("Drop a 1-up", 0x78, new byte[] { 0x00, 0x00, 0x0A, 0xC2, 0x08, 0x40 }, 30),
                SmwSpawn("Spawn a galoomba (test me)", 0x0F, new byte[] { 0x10, 0x00, 0x04, 0x18, 0x00, 0x80 }, 40,
                         enabled: false, note: "Only looks right in levels that load galoomba graphics"),
            };
            return Pack("smw", "Super Mario World", "supermarioworld",
                "Taken from the SMW Central RAM map and tried in the real game (USA). Spawned enemies " +
                "come out garbled in levels that don't load their graphics — koopas, mushrooms and 1-ups " +
                "are always loaded.",
                pokes, "supermarioworld2", "allstars");
        }

        // Sprite slot 9 set up the way the game's own spawn routine leaves one.
        private static GameMemoryEffect SmwSpawn(string label, int number, byte[] tweakers, int ahead,
                                                 bool enabled = true, string note = "")
        {
            const int X = 9;
            // Tables the game zeroes for a new sprite.
            int[] zero = { 0xC2, 0xAA, 0xB6, 0x14EC, 0x14F8, 0x151C, 0x1528, 0x1534, 0x1540, 0x154C, 0x1558,
                           0x1564, 0x1570, 0x157C, 0x1588, 0x1594, 0x15A0, 0x15C4, 0x15D0, 0x15DC, 0x1602,
                           0x160E, 0x1626, 0x1632, 0x163E, 0x164A, 0x187B, 0x1504, 0x1FD6, 0x1FE2 };
            int[] tweak = { 0x1656, 0x1662, 0x166E, 0x167A, 0x1686, 0x190F };
            var w = new List<(int, string)>();
            foreach (var z in zero) w.Add((z + X, "0"));
            for (int i = 0; i < tweak.Length; i++) w.Add((tweak[i] + X, Hex(tweakers[i])));
            w.Add((0x15F6 + X, Hex(tweakers[2] & 0x0F)));             // palette, from the third byte
            w.Add((0x00E4 + X, "@0x0094+" + ahead));                  // in front of Mario
            w.Add((0x14E0 + X, "@0x0095"));
            w.Add((0x00D8 + X, "@0x0096"));
            w.Add((0x14D4 + X, "@0x0097"));
            w.Add((0x161A + X, "0xFF"));                              // not one of the level's own
            w.Add((0x14C8 + X, "1"));                                 // "initialise": last
            return Poke(label, 0x009E + X, number, extra: Also(w.ToArray()), enabled: enabled, note: note);
        }

        // -----------------------------------------------------------------
        //  Super Metroid
        // -----------------------------------------------------------------
        // P.JBoy's RAM map and bank logs; tried on "Super Metroid (Japan, USA)".
        private static GamePack SuperMetroid()
        {
            const int Energy = 0x09C2, MaxEnergy = 0x09C4, Items = 0x09A2, GotItems = 0x09A4,
                      Beams = 0x09A6, GotBeams = 0x09A8;
            var pokes = new List<GameMemoryEffect>
            {
                // Energy 0 with the reserve emptied too, or auto-reserve saves her.
                Poke("Kill Samus", Energy, 0, 2, extra: Also((0x09D6, "0"))),
                Poke("Full heal", Energy, 0, 2, extra: Also((Energy, "@" + Hex(MaxEnergy)))),
                Poke("Take 30 energy", Energy, 30, 2, op: "sub", min: 1),
                Poke("One-hit KO (30 s)", Energy, 1, 2, seconds: 30, hold: true,
                     note: "Energy pinned at 1; it comes back afterwards"),
                Poke("Energy tank", MaxEnergy, 100, 2, op: "add", max: 1499, extra: Also((Energy, "+100"))),
                Poke("Reserve tank", 0x09D4, 100, 2, op: "add", max: 400, extra: Also((0x09C0, "1")),
                     note: "Sets the reserve to auto"),
                Poke("Five missiles", 0x09C8, 5, 2, op: "add", max: 230, extra: Also((0x09C6, "+5")),
                     note: "Raises the capacity too, so it works before they've found any"),
                Poke("Take five missiles", 0x09C6, 5, 2, op: "sub"),
                Poke("Five super missiles", 0x09CC, 5, 2, op: "add", max: 50, extra: Also((0x09CA, "+5"))),
                Poke("Take five supers", 0x09CA, 5, 2, op: "sub"),
                Poke("Five power bombs", 0x09D0, 5, 2, op: "add", max: 50, extra: Also((0x09CE, "+5"))),
                Poke("Take five power bombs", 0x09CE, 5, 2, op: "sub"),
                Poke("Refill all ammo", 0x09C6, 0, 2,
                     extra: Also((0x09C6, "@0x09C8"), (0x09CA, "@0x09CC"), (0x09CE, "@0x09D0"))),

                Poke("Hyper beam (20 s)", 0x0A76, 0x8000, 2, extra: Also((Beams, "0x1009")), seconds: 20,
                     note: "Their own beams come back afterwards"),
                Poke("Shinespark charge", 0x0A68, 0xB4, 2, extra: Also((0x0ACC, "1"), (0x0ACE, "0"))),
                Poke("Slow Samus (15 s)", 0x0A66, 4, 2, seconds: 15, hold: true),
                Poke("Invincible (test me)", 0x18A8, 0x60, 2, seconds: 15, hold: true, enabled: false,
                     note: "Her after-hit timer, held: she blinks and takes no contact damage"),
            };

            // Items and beams: give marks it collected and equipped, take just unequips it
            // (they can switch it back on from the pause menu).
            (string name, int bit)[] items =
            {
                ("morph ball", 0x0004), ("bombs", 0x1000), ("spring ball", 0x0002), ("varia suit", 0x0001),
                ("gravity suit", 0x0020), ("hi-jump boots", 0x0100), ("space jump", 0x0200),
                ("screw attack", 0x0008), ("speed booster", 0x2000), ("grapple", 0x4000), ("x-ray", 0x8000),
            };
            foreach (var (name, bit) in items)
            {
                pokes.Add(Poke("Give " + name, GotItems, bit, 2, op: "or", extra: Also((Items, "|" + Hex(bit))),
                               note: name.EndsWith("suit") ? "The suit's colour changes when the game next reloads it" : ""));
                pokes.Add(Poke("Take " + name, Items, bit, 2, op: "clear"));
            }
            (string name, int bit, int clash)[] beams =
            {
                ("charge beam", 0x1000, 0), ("wave beam", 0x0001, 0), ("ice beam", 0x0002, 0),
                ("spazer", 0x0004, 0x0008), ("plasma beam", 0x0008, 0x0004),
            };
            foreach (var (name, bit, clash) in beams)
            {
                var also = new List<(int, string)> { (Beams, "|" + Hex(bit)) };
                if (clash != 0) also.Add((Beams, "~" + Hex(clash)));   // spazer and plasma don't mix
                pokes.Add(Poke("Give " + name, GotBeams, bit, 2, op: "or", extra: Also(also.ToArray())));
                pokes.Add(Poke("Take " + name, Beams, bit, 2, op: "clear"));
            }

            return Pack("sm", "Super Metroid", "supermetroid",
                "Taken from P.JBoy's RAM map and tried in the real game (Japan, USA). A new beam is " +
                "used from the next shot a moment later.",
                pokes);
        }

        // -----------------------------------------------------------------
        //  The Legend of Zelda: A Link to the Past
        // -----------------------------------------------------------------
        // The zelda3 reimplementation's variables and spannerisms' practice hack; tried on
        // "Legend of Zelda, The - A Link to the Past (USA)".
        private static GamePack LinkToThePast()
        {
            var pokes = new List<GameMemoryEffect>
            {
                // Health is 8 a heart. Death only happens through damage, so "kill" leaves
                // one heart and hits for one heart. A bottled fairy still saves them.
                Poke("Kill Link", 0xF36D, 8, extra: Also((0x0373, "8"))),
                Poke("Take a heart", 0x0373, 8, note: "Real damage: the cape and a fairy still count"),
                Poke("Heal three hearts", 0xF372, 24, note: "Fills up heart by heart, like a pickup"),
                Poke("Full heal", 0xF372, 0xA0),
                Poke("Heart container", 0xF36C, 8, op: "add", max: 0xA0, extra: Also((0xF372, "+8"))),
                Poke("Take a heart container", 0xF36C, 8, op: "sub", min: 24),
                Poke("Refill magic", 0xF373, 0x80),
                Poke("Drain magic", 0xF36E, 0),
                Poke("Fifty rupees", 0xF360, 50, 2, op: "add", max: 999),
                Poke("Take fifty rupees", 0xF360, 50, 2, op: "sub"),
                Poke("Ten bombs", 0xF375, 10, note: "Up to their bag's limit"),
                Poke("Take five bombs", 0xF343, 5, op: "sub"),
                Poke("Ten arrows", 0xF376, 10, note: "Up to their quiver's limit"),
                Poke("Take ten arrows", 0xF377, 10, op: "sub"),
                Poke("Upgrade sword", 0xF359, 1, op: "add", max: 4,
                     note: "Hits harder at once; the blade's look changes when the game next reloads it"),
                Poke("Downgrade sword", 0xF359, 1, op: "sub", min: 1),
                Poke("Better armor", 0xF35B, 1, op: "add", max: 2, note: "The colour catches up at the next reload"),
                Poke("Worse armor", 0xF35B, 1, op: "sub"),
                Poke("Fairy in a bottle", 0xF35C, 6, note: "Into the first bottle (gives one if they have none)"),
                Poke("Bee in a bottle", 0xF35C, 7),
                Poke("Red potion", 0xF35C, 3),
                Poke("Bunny for a while", 0x03F5, 0x0100, 2, note: "About four seconds, then back to Link"),

                Poke("Better shield (test me)", 0xF35A, 1, op: "add", max: 3, enabled: false),
                Poke("Half magic (test me)", 0xF37B, 1, enabled: false),
                Poke("Silver arrows (test me)", 0xF340, 3, enabled: false),
                Poke("Flute with the bird (test me)", 0xF34C, 3, enabled: false),
                Poke("Bug net (test me)", 0xF34D, 1, enabled: false),
                Poke("Cane of Byrna (test me)", 0xF351, 1, enabled: false),
                Poke("Invincible (test me)", 0x037B, 1, seconds: 15, hold: true, enabled: false),
                Poke("Freeze Link (test me)", 0x02E4, 1, seconds: 5, hold: true, enabled: false),
            };
            return Pack("alttp", "A Link to the Past", "linktothepast",
                "Taken from the zelda3 project and tried in the real game (USA). Spawning things is " +
                "left out: anything whose graphics the room hasn't loaded comes out garbled.",
                pokes);
        }

        // -----------------------------------------------------------------
        //  Mega Man X
        // -----------------------------------------------------------------
        // The disassembly, Data Crystal and the Archipelago client; tried on
        // "Mega Man X (USA) (Rev 1)". Health, boss health and ammo carry a "redraw" bit
        // (0x80), set again after any change so the bar catches up.
        private static GamePack MegaManX()
        {
            var pokes = new List<GameMemoryEffect>
            {
                Poke("Kill X", 0x0BCF, 0x80, extra: Also((0x0BAA, "0x0C"), (0x0BAB, "0"), (0x0BD8, "0x0C")),
                     note: "What the game's own death routine writes"),
                Poke("Refill health", 0x0BCF, 0, extra: Also((0x0BCF, "@0x1F9A"), (0x0BCF, "|0x80"))),
                Poke("Take four health", 0x0BCF, 4, op: "sub", min: 1, extra: Also((0x0BCF, "|0x80"))),
                Poke("Heart tank", 0x1F9A, 2, op: "add", max: 0x20, note: "Two more health, up to the full 32"),
                Poke("Give a life", 0x1F80, 1, op: "add", max: 9),
                Poke("Take a life", 0x1F80, 1, op: "sub"),
                Poke("Full sub-tank", 0x1F83, 0x8E, extra: Also((0x1F99, "|0x10"))),
                Poke("X-Buster", 0x0BDB, 0, note: "Back to the buster"),
            };
            // Each weapon: owned and full (0xDC), and switched to. X keeps his blue colour
            // until they next change weapon themselves, but the shots are the real thing.
            (string name, int ammo)[] weapons =
            {
                ("Homing Torpedo", 0x1F88), ("Chameleon Sting", 0x1F8A), ("Rolling Shield", 0x1F8C),
                ("Fire Wave", 0x1F8E), ("Storm Tornado", 0x1F90), ("Electric Spark", 0x1F92),
                ("Boomerang Cutter", 0x1F94), ("Shotgun Ice", 0x1F96),
            };
            for (int i = 0; i < weapons.Length; i++)
                pokes.Add(Poke("Force " + weapons[i].name, weapons[i].ammo, 0xDC,
                               extra: Also((0x0BDB, Hex((i + 1) * 2)))));

            pokes.Add(Poke("Dash boots (test me)", 0x1F99, 0x08, op: "or", enabled: false,
                           note: "The leg parts: dash. The armour may only show after the stage"));
            pokes.Add(Poke("Hadouken (test me)", 0x1F7E, 0x80, op: "or", enabled: false,
                           note: "Fires with full health and the buster selected"));
            pokes.Add(Poke("Invincible (test me)", 0x0C13, 0x3C, seconds: 10, hold: true, enabled: false));

            return Pack("mmx", "Mega Man X", "megamanx",
                "Taken from the disassembly and Data Crystal and tried in the real game (USA Rev 1).",
                pokes, "megamanx2", "megamanx3");
        }

        // -----------------------------------------------------------------
        //  Super Castlevania IV
        // -----------------------------------------------------------------
        // TASVideos' watch file, the Stable-Retro data file and Pro Action Replay codes;
        // tried on "Super Castlevania IV (USA) (Castlevania Anniversary Collection)".
        // Lives, hearts and the clock are decimal (BCD): adding 0x10 adds ten.
        private static GamePack SuperCastlevania4()
        {
            var pokes = new List<GameMemoryEffect>
            {
                // Health 0 on its own does nothing until the next hit, so this is a hit.
                Poke("Kill Simon", 0x13F4, 0, extra: Also((0x0070, "0x0A"))),
                Poke("Small heal", 0x13F4, 4, op: "add", max: 0x10),
                Poke("Big heal", 0x13F4, 8, op: "add", max: 0x10),
                Poke("Small hurt", 0x13F4, 4, op: "sub", min: 1),
                Poke("Big hurt", 0x13F4, 8, op: "sub", min: 1),
                Poke("Give a life", 0x007C, 1, op: "add", max: 9),
                Poke("Take a life", 0x007C, 1, op: "sub"),
                Poke("Ten hearts", 0x13F2, 0x10, op: "add", max: 0x99),
                Poke("Take ten hearts", 0x13F2, 0x10, op: "sub"),
                Poke("Dagger", 0x008E, 1),
                Poke("Axe", 0x008E, 2),
                Poke("Holy water", 0x008E, 3),
                Poke("Cross", 0x008E, 4),
                Poke("Stopwatch", 0x008E, 5),
                Poke("Random subweapon", 0x008E, 1, values: "1,2,3,4,5"),
                Poke("Take the subweapon", 0x008E, 0),
                Poke("Double shot", 0x0090, 1),
                Poke("Triple shot", 0x0090, 2),
                Poke("Take the multiplier", 0x0090, 0),
                Poke("Full whip", 0x0092, 2),
                Poke("Leather whip", 0x0092, 0, note: "Back to the shortest whip"),
                Poke("Add 100 seconds", 0x13F0, 0x100, 2, op: "add", max: 0x999),
                Poke("Take 100 seconds", 0x13F0, 0x100, 2, op: "sub", min: 1),
                Poke("Time's up!", 0x13F0, 1, 2, note: "One second left on the clock"),
                Poke("Invincible (test me)", 0x00BC, 2, 2, seconds: 15, hold: true, enabled: false),
            };
            return Pack("scv4", "Super Castlevania IV", "supercastlevaniaiv",
                "Taken from TASVideos' watch file and Action Replay codes, and tried in the real game " +
                "(the USA dump from the Anniversary Collection, the one in your set).",
                pokes);
        }

        // -----------------------------------------------------------------
        //  Donkey Kong Country
        // -----------------------------------------------------------------
        // Yoshifanatic's disassembly (built on v1.0); tried on "Donkey Kong Country (USA) (Rev 2)".
        private static GamePack DonkeyKongCountry()
        {
            var pokes = new List<GameMemoryEffect>
            {
                // Lives are kept twice: the real count and the one on the HUD.
                Poke("Give a life", 0x0575, 1, 2, op: "add", max: 99, extra: Also((0x0577, "+1"))),
                Poke("Take a life", 0x0575, 1, 2, op: "sub", extra: Also((0x0577, "-1"))),
                Poke("Ten bananas", 0x057B, 10, 2, op: "add", max: 999),
                Poke("A hundred bananas", 0x057B, 100, 2, op: "add", max: 999, note: "Which the game turns into a life"),
                // The game's own "you've been hit" flag, on DK's slot.
                Poke("Hit the Kong", 0x1597, 1, 2,
                     note: "Loses a Kong, or a life when there's only one. Aimed at DK's slot"),
                Poke("Runaway Kong (5 s)", 0x0E8B, 0x0400, 2, seconds: 5, hold: true,
                     extra: Also((0x0E8D, "0x400")), note: "Both Kongs pushed to the right, whatever they press"),
                Poke("Freeze everything", 0x1929, 0xFF10, 2, note: "About four seconds"),
            };
            return Pack("dkc", "Donkey Kong Country", "donkeykongcountry",
                "Taken from the v1.0 disassembly and tried in the real game on the Rev 2 dump — the " +
                "addresses held. Other revisions are untested.",
                pokes, "donkeykongcountry2", "donkeykongcountry3");
        }
    }
}
