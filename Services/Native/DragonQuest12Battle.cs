using System;
using System.Collections.Generic;
using System.Linq;
using Fns = System.Collections.Generic.Dictionary<string, GameTracker.Services.Native.UnrealGame.Fn>;

namespace GameTracker.Services.Native
{
    /// <summary>
    /// The fighters in a running Dragon Quest battle. A battle keeps its own record of everybody's
    /// HP and MP, which the game's party functions don't reach, so these are changed where they
    /// are. The layout was read from a live fight: research/dq12-battle-map.md.
    /// </summary>
    internal static class DragonQuest12Battle
    {
        private const int Holder = 0x168, List = 0x28, Count = 0x30;                       // BattleLogic, and what it points to
        private const int Slots = 24, FirstOfParty = 20, SlotSize = 16;                    // 20 for monsters, then the party's 4
        private const int MaxHp = 0x1A0, Hp = 0x1A4, MaxMp = 0x1A8, Mp = 0x1AC;            // in one fighter, 4 bytes each
        private const int Most = 99999;

        // One person's box on the battle screen: whose it is, then in a bar its material, and in that its settings.
        private const string Box = "UIBattleWindowStatus1Player";
        private const int BoxOf = 0x88, BarMaterial = 0x150, Settings = 0xE0, SettingSize = 16;
        public const string ToText = "KismetTextLibrary.Conv_IntToText", SetText = "TextBlock.SetText",
                            SetBar = "MaterialInstanceDynamic.SetScalarParameterValueByInfo";
        private static List<ulong> _boxes = new();

        private readonly record struct Fighter(ulong At, int MaxHp, int Hp, int MaxMp, int Mp);

        /// <summary>
        /// Change the party's HP and MP. HP never goes below 1: what the game does with somebody
        /// who runs out from the outside isn't known. The fallen stay fallen. Throws, with nothing
        /// changed, if it can't be done or would change nothing (it's refunded then).
        /// </summary>
        public static void Change(UnrealGame g, Fns fn, int hp, int mp, string pointless)
        {
            string? no = null;
            var now = new List<Fighter>();
            // The game stands still for this moment, so a hit can't land between reading and writing.
            g.Mem.Frozen(() =>
            {
                var party = Party(g, out no);
                if (no != null) return;
                bool any = false;
                foreach (var f in party.Where(f => f.Hp > 0))
                {
                    int h = hp >= 0 ? (int)Math.Min(f.MaxHp, (long)f.Hp + hp) : Math.Max(1, f.Hp + hp);
                    int m = (int)Math.Clamp((long)f.Mp + mp, 0, f.MaxMp);
                    if (h != f.Hp) { g.Mem.W32(f.At + Hp, h); any = true; }
                    if (m != f.Mp) { g.Mem.W32(f.At + Mp, m); any = true; }
                    now.Add(f with { Hp = h, Mp = m });
                }
                if (!any) no = pointless;
            });
            if (no != null) throw new InvalidOperationException(no);
            // It's done by now. If the screen can't be redrawn, the game does it itself later on.
            try { Redraw(g, fn, now); } catch (InvalidOperationException) { }
        }

        /// <summary>The game only redraws HP and MP when something happens in the fight, so put the new numbers and bars up now.</summary>
        private static void Redraw(UnrealGame g, Fns fn, List<Fighter> party)
        {
            ulong Whose(ulong box) => g.Mem.TryRead(box + BoxOf, 8, out var b) ? BitConverter.ToUInt64(b, 0) : 0;
            bool Fits(ulong box) => g.NameOf(g.ClassOf(box)) == Box;
            if (!party.All(f => _boxes.Any(b => Fits(b) && Whose(b) == f.At))) _boxes = g.Named(Box);

            var texts = new List<(ulong text, int number)>();
            var bars = new List<(UnrealGame.Fn, byte[])>();
            foreach (var box in _boxes.Where(Fits))
            {
                var f = party.FirstOrDefault(x => x.At == Whose(box));
                if (f.At == 0) continue;
                foreach (var (text, bar, n, max) in new[] { ("TextHPValue", "ImageHP", f.Hp, f.MaxHp), ("TextMPValue", "ImageMP", f.Mp, f.MaxMp) })
                {
                    var t = g.Held(box, text);
                    if (g.IsA(t, "TextBlock")) texts.Add((t, n));
                    var image = g.Held(box, bar);
                    if (max <= 0 || image == 0 || !g.Mem.TryRead(image + BarMaterial, 8, out var mb)) continue;
                    var material = BitConverter.ToUInt64(mb, 0);
                    if (!g.IsA(material, "MaterialInstanceDynamic") || !g.Mem.TryRead(material + Settings, 12, out var sb)) continue;
                    var setting = BitConverter.ToUInt64(sb, 0);      // it has just the one: how full
                    if (BitConverter.ToInt32(sb, 8) != 1 || !g.Mem.TryRead(setting, SettingSize, out var which)) continue;
                    bars.Add((fn[SetBar] with { Obj = material }, which.Concat(BitConverter.GetBytes(n / (float)max)).ToArray()));
                }
            }
            if (texts.Count is 0 or > 8 || bars.Count > 8) return;

            // number, no plus sign, no thousands, 1 to 9 digits -> the engine's kind of text, 24 bytes from +10 on
            var made = g.Call(texts.Select(t => (fn[ToText], BitConverter.GetBytes(t.number).Concat(new byte[4])
                .Concat(BitConverter.GetBytes(1)).Concat(BitConverter.GetBytes(9)).Concat(new byte[24]).ToArray())).ToArray());
            g.Call(texts.Select((t, i) => (fn[SetText] with { Obj = t.text }, made[i][16..40])).Concat(bars).ToArray());
        }

        /// <summary>There's a party in a battle right now. Only reads memory.</summary>
        public static bool On(UnrealGame g) { Party(g, out var no); return no == null; }

        private static List<Fighter> Party(UnrealGame g, out string? no)
        {
            var party = new List<Fighter>();
            no = "the battle is just starting or ending";
            var logic = g.BattleLogic();
            if (logic == 0 || !g.Mem.TryRead(logic + Holder, 8, out var hb)) return party;
            var holder = BitConverter.ToUInt64(hb, 0);
            if (holder == 0 || !g.Mem.TryRead(holder + List, 12, out var lb)) return party;
            var list = BitConverter.ToUInt64(lb, 0);
            int n = BitConverter.ToInt32(lb, Count - List);
            if (list == 0 || n == 0) return party;

            const string changed = "this version of the game keeps its battles somewhere else";
            if (n != Slots || !g.Mem.TryRead(list, Slots * SlotSize, out var slots)) { no = changed; return party; }
            for (int i = FirstOfParty; i < Slots; i++)
            {
                var at = BitConverter.ToUInt64(slots, i * SlotSize);
                if (at == 0) continue;
                // Anything that doesn't look like a fighter means this isn't the list it's taken for: hands off.
                if (!g.Mem.TryRead(at, 8, out var kind) || !g.Mem.TryRead(at + MaxHp, 16, out var b)) { no = changed; return party; }
                var vt = BitConverter.ToUInt64(kind, 0);
                var f = new Fighter(at, BitConverter.ToInt32(b, 0), BitConverter.ToInt32(b, Hp - MaxHp),
                                    BitConverter.ToInt32(b, MaxMp - MaxHp), BitConverter.ToInt32(b, Mp - MaxHp));
                if (vt < g.Mem.ModuleBase || vt >= g.Mem.ModuleBase + g.Mem.ModuleSize ||
                    f.MaxHp is < 1 or > Most || f.Hp < 0 || f.Hp > f.MaxHp || f.MaxMp is < 0 or > Most || f.Mp < 0 || f.Mp > f.MaxMp)
                { no = changed; return party; }
                party.Add(f);
            }
            if (party.Count > 0) no = null;
            return party;
        }
    }
}
