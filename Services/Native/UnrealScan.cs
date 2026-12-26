using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace GameTracker.Services.Native
{
    // The battle scan: writes down what a running Unreal game calls its battle functions and what
    // its battle objects hold right now, so an effect can be aimed at the right place instead of
    // guessed at. It only ever reads: nothing here calls into the game or changes its memory.
    public sealed partial class UnrealGame
    {
        // More UE 4.27 layouts, used by the scan alone
        private const int SSize = 0x58, FClassOf = 0x08, FDim = 0x38, FElement = 0x3C, FFlags = 0x40, FExtra = 0x78, FnFlags = 0xB0;
        private const ulong OutParm = 0x100, ReturnParm = 0x400;

        private static readonly Regex OurClass = new("Nicola|Battle", RegexOptions.IgnoreCase | RegexOptions.Compiled);
        private static readonly Regex Holds = new("Battle|Unit|Party|Chara|Status|Member|Combat", RegexOptions.IgnoreCase | RegexOptions.Compiled);

        private readonly record struct Prop(string Name, string Type, int Offset, int Size, int Dim, ulong Flags, ulong Extra);

        /// <summary>
        /// The report. <paramref name="hp"/> and <paramref name="mp"/> are what the battle screen
        /// shows for one party member right now (0 = not given): every battle object holding
        /// both close together is listed, which finds the battle's own copy of the party even
        /// where the game doesn't name it.
        /// </summary>
        public string BattleReport(int hp, int mp, Action<string>? progress = null)
        {
            var functions = new List<ulong>();
            var types = new List<ulong>();
            var live = new Dictionary<string, List<ulong>>(StringComparer.Ordinal);
            int seen = 0;
            progress?.Invoke("Reading the game's objects…");
            foreach (var o in Objects())
            {
                seen++;
                var cls = NameOf(ClassOf(o));
                if (cls == "Function") { if (OurClass.IsMatch(NameOf(Ptr(o + OOuter)))) functions.Add(o); continue; }
                if (cls is "Class" or "BlueprintGeneratedClass" or "ScriptStruct" or "UserDefinedStruct")
                { if (OurClass.IsMatch(NameOf(o))) types.Add(o); continue; }
                if (!OurClass.IsMatch(cls) || NameOf(o).StartsWith("Default__", StringComparison.Ordinal)) continue;
                if (!live.TryGetValue(cls, out var list)) live[cls] = list = new List<ulong>();
                list.Add(o);
            }

            var mode = GameMode();
            var s = new StringBuilder();
            s.AppendLine("GAME HUNTER BATTLE SCAN 1");
            s.AppendLine($"taken {DateTime.Now:yyyy-MM-dd HH:mm:ss}   objects {seen}   game mode {NameOf(ClassOf(mode))}   hp {hp}   mp {mp}");

            if (hp > 0 && mp > 0)
            {
                progress?.Invoke("Looking for the party's HP and MP…");
                s.AppendLine().AppendLine($"== WHERE {hp} HP AND {mp} MP ARE TOGETHER ==");
                Together(s, live, hp, mp);
            }

            progress?.Invoke("Writing down the functions…");
            s.AppendLine().AppendLine("== FUNCTIONS ==");
            foreach (var g in functions.GroupBy(f => NameOf(Ptr(f + OOuter))).OrderBy(g => g.Key, StringComparer.Ordinal))
            {
                s.AppendLine(g.Key);
                foreach (var f in g.OrderBy(NameOf, StringComparer.Ordinal))
                {
                    var flags = Mem.TryRead(f + FnFlags, 4, out var fb) ? BitConverter.ToUInt32(fb, 0) : 0;
                    var size = Mem.TryRead(f + FnParmsSize, 2, out var sb2) ? BitConverter.ToUInt16(sb2, 0) : 0;
                    s.Append("  ").Append(NameOf(f)).Append('(')
                     .Append(string.Join(", ", Props(f).Select(p => (((p.Flags & ReturnParm) != 0) ? "return " : (p.Flags & OutParm) != 0 ? "out " : "") + Show(p))))
                     .Append($")  size={size} flags={flags:X}").AppendLine((flags & 0x2000) != 0 ? " static" : "");
                }
            }

            s.AppendLine().AppendLine("== TYPES ==");
            foreach (var t in types.OrderBy(NameOf, StringComparer.Ordinal))
            {
                var size = Mem.TryRead(t + SSize, 4, out var b) ? BitConverter.ToInt32(b, 0) : 0;
                s.AppendLine($"{NameOf(ClassOf(t))} {NameOf(t)} : {NameOf(Ptr(t + SSuper))}  size={size}");
                foreach (var p in Props(t)) s.Append("  ").AppendLine(Show(p));
            }

            progress?.Invoke("Writing down what the battle holds…");
            s.AppendLine().AppendLine("== LIVE OBJECTS ==");
            foreach (var (cls, list) in live.OrderBy(x => x.Key, StringComparer.Ordinal))
            {
                s.AppendLine($"{cls} x{list.Count}");
                if (!Holds.IsMatch(cls)) continue;
                foreach (var o in list.Take(8))
                {
                    if (s.Length > 12_000_000) { s.AppendLine("(cut short)"); return s.ToString(); }
                    s.AppendLine($"  {NameOf(o)} @{o:X} in {NameOf(Ptr(o + OOuter))}");
                    foreach (var c in Lineage(ClassOf(o)).TakeWhile(c => NameOf(c) is not ("Object" or "Actor" or "ActorComponent" or "UserWidget" or "Widget")))
                        foreach (var p in Props(c)) Value(s, o, p, 2, 0);
                }
            }
            return s.ToString();
        }

        private IEnumerable<ulong> Lineage(ulong cls)
        {
            for (int i = 0; cls != 0 && i < 32; i++, cls = Ptr(cls + SSuper)) yield return cls;
        }

        /// <summary>The properties a class, struct or function has of its own.</summary>
        private List<Prop> Props(ulong type)
        {
            var all = new List<Prop>();
            var f = Ptr(type + SProps);
            for (int i = 0; f != 0 && i < 2000; i++)
            {
                if (!TryProp(f, out var p)) break;
                all.Add(p);
                f = Ptr(f + FNext);
            }
            return all;
        }

        private bool TryProp(ulong f, out Prop p)
        {
            p = default;
            if (!Mem.TryRead(f, 0x80, out var b)) return false;
            p = new Prop(Name(f + FName), Name(BitConverter.ToUInt64(b, FClassOf)), BitConverter.ToInt32(b, FOffset),
                         BitConverter.ToInt32(b, FElement), BitConverter.ToInt32(b, FDim), BitConverter.ToUInt64(b, FFlags), BitConverter.ToUInt64(b, FExtra));
            return p.Type.EndsWith("Property", StringComparison.Ordinal);
        }

        private string Show(Prop p)
        {
            var of = p.Type switch
            {
                "StructProperty" or "ObjectProperty" or "ClassProperty" or "WeakObjectProperty" => "<" + NameOf(p.Extra) + ">",
                "ArrayProperty" => TryProp(p.Extra, out var inner) ? "<" + Show(inner) + ">" : "",
                _ => "",
            };
            return $"{p.Name}:{p.Type.Replace("Property", "")}{of}{(p.Dim > 1 ? $"[{p.Dim}]" : "")}@{p.Offset:X}/{p.Size}";
        }

        private void Value(StringBuilder s, ulong at, Prop p, int indent, int depth)
        {
            var pad = new string(' ', indent * 2);
            for (int d = 0; d < Math.Clamp(p.Dim, 1, 16); d++)
            {
                var a = at + (ulong)p.Offset + (ulong)d * (ulong)Math.Max(0, p.Size);
                var name = p.Name + (p.Dim > 1 ? $"[{d}]" : "");
                switch (p.Type)
                {
                    case "StructProperty":
                        if (depth >= 4 || p.Extra == 0) break;
                        s.AppendLine($"{pad}{name} {{{NameOf(p.Extra)}}} +{p.Offset:X}");
                        foreach (var t in Lineage(p.Extra)) foreach (var q in Props(t)) Value(s, a, q, indent + 1, depth + 1);
                        break;
                    case "ArrayProperty":
                        if (!Mem.TryRead(a, 16, out var arr) || !TryProp(p.Extra, out var inner)) break;
                        var data = BitConverter.ToUInt64(arr, 0);
                        int n = BitConverter.ToInt32(arr, 8);
                        s.AppendLine($"{pad}{name} [{n}] +{p.Offset:X}");
                        if (data == 0 || n is <= 0 or > 10_000 || depth >= 4 || inner.Size <= 0) break;
                        for (int i = 0; i < Math.Min(n, 8); i++)
                            Value(s, data + (ulong)i * (ulong)inner.Size, inner with { Name = $"[{i}]", Offset = 0, Dim = 1 }, indent + 1, depth + 1);
                        break;
                    default:
                        if (Plain(a, p) is { } v) s.AppendLine($"{pad}{name} = {v}  +{p.Offset:X}");
                        break;
                }
            }
        }

        private string? Plain(ulong a, Prop p)
        {
            if (p.Type is not ("IntProperty" or "UInt32Property" or "Int64Property" or "Int16Property" or "UInt16Property" or "Int8Property" or "ByteProperty"
                               or "FloatProperty" or "NameProperty" or "EnumProperty" or "ObjectProperty")) return null;
            if (p.Size is < 1 or > 8 || !Mem.TryRead(a, p.Size, out var b)) return null;
            if (p.Type == "FloatProperty") return p.Size == 4 ? BitConverter.ToSingle(b, 0).ToString("0.###", CultureInfo.InvariantCulture) : null;
            if (p.Type == "NameProperty") return Name(a);
            var wide = new byte[8];
            b.CopyTo(wide, 0);
            if (p.Type == "ObjectProperty")
            {
                var o = BitConverter.ToUInt64(wide, 0);
                return o == 0 ? "none" : $"{NameOf(o)} ({NameOf(ClassOf(o))}) @{o:X}";
            }
            return (p.Size == 4 && p.Type == "IntProperty" ? BitConverter.ToInt32(b, 0) : BitConverter.ToInt64(wide, 0)).ToString(CultureInfo.InvariantCulture);
        }

        // Every battle object, and whatever it points straight at, that has both numbers within
        // 0x100 of each other.
        private void Together(StringBuilder s, Dictionary<string, List<ulong>> live, int hp, int mp)
        {
            var looked = new HashSet<ulong>();
            int hits = 0;
            foreach (var (cls, list) in live.OrderByDescending(x => Holds.IsMatch(x.Key)).ThenBy(x => x.Key, StringComparer.Ordinal))
            {
                var size = Mem.TryRead(ClassOf(list[0]) + SSize, 4, out var sz) ? Math.Clamp(BitConverter.ToInt32(sz, 0), 0x30, 0x10000) : 0x400;
                foreach (var o in list.Take(64))
                {
                    if (!looked.Add(o) || !Mem.TryRead(o, size & ~7, out var body)) continue;
                    foreach (var at in Pairs(body, hp, mp)) Hit($"{cls} {NameOf(o)} @{o:X} {at}");
                    for (int i = 0x28; i + 8 <= body.Length; i += 8)
                    {
                        var to = BitConverter.ToUInt64(body, i);
                        if (to < 0x10000 || to > 0x7FFF_FFFF_FFFF || (to & 7) != 0 || !looked.Add(to)) continue;
                        if (!Mem.TryRead(to, 0x1000, out var there) && !Mem.TryRead(to, 0x200, out there)) continue;
                        foreach (var at in Pairs(there, hp, mp)) Hit($"{cls} {NameOf(o)} @{o:X} +{i:X} -> {to:X} {at}");
                    }
                    if (hits >= 400 || looked.Count > 400_000) { s.AppendLine("(cut short)"); return; }
                }
            }
            if (hits == 0) s.AppendLine("nowhere");

            void Hit(string line) { hits++; s.AppendLine("  " + line); }
        }

        internal static IEnumerable<string> Pairs(byte[] b, int hp, int mp)
        {
            var (hps, mps) = (Spots(b, hp), Spots(b, mp));
            int shown = 0;
            foreach (var h in hps)
                foreach (var m in mps)
                    if (h.At != m.At && Math.Abs(h.At - m.At) <= 0x100 && h.Kind == m.Kind && shown++ < 12)
                        yield return $"hp+{h.At:X} mp+{m.At:X} as {h.Kind}";
        }

        private static List<(int At, string Kind)> Spots(byte[] b, int want)
        {
            var found = new List<(int, string)>();
            for (int i = 0; i + 4 <= b.Length; i += 4)
                if (BitConverter.ToInt32(b, i) == want) found.Add((i, "int"));
                else if (BitConverter.ToSingle(b, i) == want) found.Add((i, "float"));
            for (int i = 0; i + 2 <= b.Length; i += 2)
                if (BitConverter.ToUInt16(b, i) == want && (i % 4 != 0 || i + 4 > b.Length || BitConverter.ToInt32(b, i) != want)) found.Add((i, "short"));
            return found;
        }
    }
}
