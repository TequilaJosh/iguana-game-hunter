using System.Collections.Generic;

namespace GameTracker.Models
{
    // PlayStation packs. BizHawk's PSX cores (Nymashock / Octoshock) call the console's
    // 2 MB of work RAM "MainRAM"; a GameShark / CodeBreaker code 80xxxxxx writes 16 bits
    // at offset xxxxxx of it, little-endian. That is where these addresses come from.
    public static partial class GamePackCatalog
    {
        /// <summary>A PlayStation pack: like <see cref="Pack"/>, but matched only when BizHawk runs a PSX core.</summary>
        private static GamePack PsxPack(string id, string name, string match, string note,
                                        List<GameMemoryEffect> pokes, params string[] avoid)
        {
            var pack = Pack(id, name, match, note, pokes, avoid);
            return new GamePack
            {
                Id = pack.Id, Name = pack.Name, System = "PSX", Match = pack.Match, Avoid = pack.Avoid,
                Note = pack.Note, Pokes = pack.Pokes,
            };
        }

        /// <summary>A poke into the PlayStation's 2 MB of work RAM (16-bit unless told otherwise).</summary>
        private static GameMemoryEffect Ps(string label, int addr, long value, int size = 2, string op = "set",
                                           int min = 0, int max = 0, string extra = "", double seconds = 0,
                                           bool hold = false, string values = "", string note = "", bool enabled = true) =>
            Poke(label, addr, value, size, op: op, min: min, max: max, extra: extra, seconds: seconds,
                 hold: hold, values: values, note: note, enabled: enabled, domain: "MainRAM");

        /// <summary>The "@0x…" source of a copy-from-another-address extra write.</summary>
        private static string From(int addr) => "@0x" + addr.ToString("X6");

        // -----------------------------------------------------------------
        //  King's Field (USA) — SLUS-00158
        // -----------------------------------------------------------------
        // The US "King's Field" is the second game of the series (Japan's King's Field II).
        // Addresses from two independent code lists for this disc: PSX Data Center's
        // GameShark codes and Almar's Guides' CodeBreaker and "have item" lists.
        //
        // NOT yet tried in the game — the disc wasn't to hand. HP, MP and gold are where
        // both lists agree, so they ship on; everything that rests on one list alone ships
        // switched off as "(test me)". Try each with ▶ before chat gets it.
        //
        // The player record (all 16-bit):
        //   $199426 max HP   $199428 HP   $19942A MP   $19942C max MP
        //   $19942E weapon-power gauge   $199432 magic-power gauge   $199440 gold
        //   $199468.. condition timers (poison, curse, dark, slow, paralyse)
        // Inventory counts are one byte per item from $09B52C.
        private static GamePack KingsField()
        {
            const int MaxHp = 0x199426, Hp = 0x199428, Mp = 0x19942A, MaxMp = 0x19942C;
            const int Swing = 0x19942E, Spell = 0x199432, Gold = 0x199440;
            const int Poison = 0x199468, Curse = 0x19946A, Dark = 0x199470, Slow = 0x199472, Paralyse = 0x199474;
            const int Invincible = 0x19943C, SeeHidden = 0x19947E;
            const int RedPotion = 0x09B57A, GreenPotion = 0x09B57B;
            const string Ram = "MainRAM";

            GameMemoryEffect W(string label, int addr, long value, int size = 2, string op = "set", int min = 0,
                               int max = 0, string extra = "", double seconds = 0, bool hold = false,
                               string note = "", bool enabled = true) =>
                Poke(label, addr, value, size, op: op, min: min, max: max, extra: extra, seconds: seconds,
                     hold: hold, note: note, enabled: enabled, domain: Ram);

            var pokes = new List<GameMemoryEffect>
            {
                // ---- health and magic: both code lists agree on these addresses.
                W("Full heal", Hp, 0, op: "add", extra: Also((Hp, "@0x" + MaxHp.ToString("X6"))),
                  note: "HP back to the maximum"),
                W("Hurt them", Hp, 20, op: "sub", min: 1, note: "20 HP, never below 1"),
                W("Down to 1 HP", Hp, 1, note: "One hit from death"),
                W("Refill MP", Mp, 0, op: "add", extra: Also((Mp, "@0x" + MaxMp.ToString("X6"))),
                  note: "MP back to the maximum"),
                W("Drain their MP", Mp, 0, note: "No spells until it recovers"),

                // ---- gold.
                W("Give 500 gold", Gold, 500, op: "add", max: 65535),
                W("Take 500 gold", Gold, 500, op: "sub"),

                // ---- the attack gauges. "Rapid weapon usage" in the code list holds the
                // weapon gauge at 5000; holding it at 0 should do the opposite.
                W("Tired arms (15 s) (test me)", Swing, 0, seconds: 15, hold: true, enabled: false,
                  note: "The weapon gauge never fills, so every swing is a weak one"),
                W("Rapid swings (15 s) (test me)", Swing, 5000, seconds: 15, hold: true, enabled: false,
                  note: "The weapon gauge stays full: swing after swing at full power"),
                W("No magic power (15 s) (test me)", Spell, 0, seconds: 15, hold: true, enabled: false,
                  note: "The magic gauge never fills"),

                // ---- conditions. The code list sets each to 50000; nothing says how fast
                // the game counts them down, so they're off until seen.
                W("Poison them (test me)", Poison, 50000, enabled: false, note: "Drains HP as they walk"),
                W("Curse them (test me)", Curse, 50000, enabled: false),
                W("Blind them (test me)", Dark, 50000, enabled: false, note: "The 'dark' condition"),
                W("Slow them (test me)", Slow, 50000, enabled: false),
                W("Paralyse them (test me)", Paralyse, 50000, enabled: false),
                W("Cure everything (test me)", Poison, 0, enabled: false,
                  extra: Also((0x19946A, "0"), (0x19946C, "0"), (0x19946E, "0"), (Dark, "0"), (Slow, "0"), (Paralyse, "0")),
                  note: "Clears poison, curse, dark, slow and paralysis"),

                // ---- helping hands.
                W("Invincible (20 s) (test me)", Invincible, 50000, seconds: 20, hold: true, enabled: false,
                  note: "The code list's 'mega-strong and invincible'"),
                W("See hidden doors (30 s) (test me)", SeeHidden, 50000, seconds: 30, hold: true, enabled: false,
                  note: "Hidden doors and walls turn see-through"),

                // ---- items: one byte per item, the count.
                W("Give a Red Potion (test me)", RedPotion, 1, size: 1, op: "add", max: 99, enabled: false),
                W("Give a Green Potion (test me)", GreenPotion, 1, size: 1, op: "add", max: 99, enabled: false),
                W("Take their potions (test me)", RedPotion, 0, size: 1, enabled: false,
                  extra: Also((GreenPotion, "0")), note: "Every Red and Green Potion gone"),
            };

            return PsxPack("kf", "King's Field", "kingsfield",
                "For the US disc (SLUS-00158) — the one sold here as plain \"King's Field\". Taken from two " +
                "cheat-code lists, not yet tried in the game: HP, MP and gold are on, the rest is off as " +
                "\"(test me)\". Try each with ▶ before chat gets it.",
                pokes, "kingsfieldii", "kingsfield2", "kingsfield3", "japan", "europe");
        }
    }
}
