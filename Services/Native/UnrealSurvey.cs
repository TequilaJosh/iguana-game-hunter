using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace GameTracker.Services.Native
{
    /// <summary>
    /// Writes down what a running Unreal game is made of: its version, and the names of its types,
    /// functions, lists and table rows. It's for a game nobody here owns yet, run by somebody who does,
    /// so it takes nothing for granted: the engine's tables are found by their shape, the layout is
    /// tried out before it's trusted, and what didn't fit goes in the report for the next version.
    ///
    /// The game is opened for reading only, so this can't change anything in it. No player names,
    /// folders, chat or save contents go in the report.
    /// </summary>
    public sealed class UnrealSurvey : IDisposable
    {
        private const int OIndex = 0x0C, OClass = 0x10, OName = 0x18, OOuter = 0x20;   // UObject: the same from 4.2x to 5.x
        private const int ChunkItems = 65536;
        private const int MaxText = 60_000_000;

        /// <summary>Where a type keeps its own things. UE 5.3 made the owner of a property 8 bytes smaller.</summary>
        private readonly record struct Layout(int Props, int Shift)
        {
            public int Super => Props - 0x10;
            public int Size => Props + 8;
            public int FnFlags => Props + 0x60;
            public int FnParms => Props + 0x66;
            public int Next => 0x20 - Shift;
            public int Name => 0x28 - Shift;
            public int Dim => 0x38 - Shift;
            public int Element => 0x3C - Shift;
            public int Flags => 0x40 - Shift;
            public int Offset => 0x4C - Shift;
            public int Extra => 0x78 - Shift;
        }

        private readonly record struct Prop(string Name, string Type, int Offset, int Size, int Dim, ulong Flags, ulong Extra, ulong Extra2);

        private readonly RemoteProcess64 _m;
        private readonly StringBuilder _s = new();
        private readonly Dictionary<uint, string> _names = new();
        private readonly Dictionary<ulong, string> _packages = new();
        private ulong _pool, _objects;
        private int _item;
        private Layout _l;

        private UnrealSurvey(RemoteProcess64 m) => _m = m;
        public void Dispose() => _m.Dispose();

        public sealed record Result(string? Text, bool Complete, string Message);

        /// <summary>The game's process, or null when it isn't up.</summary>
        public static Process? FindPalworld()
        {
            Process? found = null;
            foreach (var n in new[] { "Palworld-Win64-Shipping", "Palworld-WinGDK-Shipping" })
                foreach (var p in Process.GetProcessesByName(n))
                    if (found == null) found = p; else p.Dispose();
            return found;
        }

        /// <summary>
        /// The whole report. <paramref name="module"/> is the game's own code package ("Pal" for /Script/Pal).
        /// Text is null only when the game couldn't be read at all, or is on somebody else's server.
        /// </summary>
        public static Result Take(Process game, string module, Action<string>? progress = null)
        {
            var m = RemoteProcess64.Open(game, out var why, readOnly: true);
            if (m == null) return new(null, false, why + ".");
            using var u = new UnrealSurvey(m);
            u.About(game);
            try { return u.Run(module, progress ?? (_ => { })); }
            catch (Exception e) when (e is not OutOfMemoryException)
            {
                if (m.HasExited) return new(null, false, "The game closed during the scan. Start it again and retry.");
                u.Line().Line("== STOPPED EARLY ==").Line(e.GetType().Name + " in " + (e.TargetSite?.Name ?? "?"));
                return new(u._s.ToString(), false, "Part of it couldn't be read.");
            }
        }

        private UnrealSurvey Line(string s = "") { _s.AppendLine(s); return this; }

        private Result Run(string module, Action<string> progress)
        {
            progress("Looking for the game's name list…");
            FindTables();
            Line().Line("== TABLES ==")
                .Line(_pool == 0 ? "names: not found" : $"names: +{_pool - _m.ModuleBase:X}")
                .Line(_objects == 0 ? "objects: not found" : $"objects: +{_objects - _m.ModuleBase:X} count={_m.I32(_objects + 0x14)} item={_item}");
            if (_pool == 0 || _objects == 0)
            {
                Engine();
                return new(_s.ToString(), false, "The game's lists weren't where they were expected.");
            }

            progress("Reading the game's objects…");
            var all = Objects().ToList();
            var byClass = new Dictionary<string, int>(StringComparer.Ordinal);
            var functions = new List<ulong>();
            var types = new List<ulong>();
            var enums = new List<ulong>();
            var tables = new List<ulong>();
            var drivers = new List<ulong>();
            ulong vector = 0, guid = 0, plain = 0;
            foreach (var o in all)
            {
                var name = NameOf(o);
                var cls = NameOf(ClassOf(o));
                byClass[cls] = byClass.GetValueOrDefault(cls) + 1;
                if (name == "Default__Object") plain = o;
                switch (cls)
                {
                    case "Function": case "DelegateFunction": case "SparseDelegateFunction": functions.Add(o); break;
                    case "ScriptStruct":
                        types.Add(o);
                        if (name == "Vector") vector = o; else if (name == "Guid") guid = o;
                        break;
                    case "Enum": case "UserDefinedEnum": enums.Add(o); break;
                    case "DataTable": case "CompositeDataTable": if (!Default(name)) tables.Add(o); break;
                    default:
                        if (cls == "Class" || cls.EndsWith("GeneratedClass", StringComparison.Ordinal) || cls == "UserDefinedStruct") types.Add(o);
                        else if (cls.EndsWith("NetDriver", StringComparison.Ordinal) && !Default(name)) drivers.Add(o);
                        break;
                }
            }
            Line($"read {all.Count}: {types.Count} types, {functions.Count} functions, {enums.Count} lists, {tables.Count} tables");

            if (!FindLayout(vector, guid))
            {
                Line("layout: not one this version knows");
                Hex("Vector", vector, 0x100); Hex("Vector's class", ClassOf(vector), 0x100); Hex("Guid", guid, 0x100);
                foreach (var at in new[] { 0x48, 0x50, 0x58, 0x60 }) { Hex($"Vector +{at:X} points at", Ptr(vector + (ulong)at), 0xA0); }
                Engine();
                return new(_s.ToString(), false, "The game keeps its types in a way this version doesn't know yet.");
            }
            Line($"layout: properties at {_l.Props:X}, owner {(_l.Shift == 0 ? 16 : 8)} bytes");

            // Joined to somebody else's server: that's not a place to be looking around in.
            foreach (var d in drivers)
                if (Held(d, "ServerConnection") is { } c && c != 0)
                    return new(null, false, "You're on a server. Leave it, load a world of your own and scan again.");

            Engine();
            CodeOf(plain);

            var ours = "/Script/" + module;
            bool Ours(ulong o) => PackageOf(o) == ours;
            var own = types.Where(Ours).ToList();
            var ownFunctions = functions.Where(Ours).ToLookup(o => Ptr(o + OOuter));
            Line($"in {ours}: {own.Count} types, {ownFunctions.Sum(g => g.Count())} functions");
            if (own.Count == 0)
                Line("packages: " + string.Join(" ", types.Select(PackageOf).Where(p => p.StartsWith("/Script/", StringComparison.Ordinal)).Distinct().OrderBy(p => p, StringComparer.Ordinal)));

            progress("Writing down the types and functions…");
            Line().Line("== TYPES ==");
            foreach (var t in own.OrderBy(NameOf, StringComparer.Ordinal))
            {
                if (Full()) break;
                Line($"{NameOf(ClassOf(t))} {NameOf(t)} : {NameOf(Ptr(t + (ulong)_l.Super))} size={Int(t + (ulong)_l.Size):X}");
                foreach (var p in Props(t)) Line("  " + Show(p));
                foreach (var f in ownFunctions[t].OrderBy(NameOf, StringComparer.Ordinal)) Line("  " + Signature(f));
            }

            progress("Writing down the lists…");
            Line().Line("== LISTS ==");
            foreach (var e in enums.Where(Ours).OrderBy(NameOf, StringComparer.Ordinal))
            {
                if (Full()) break;
                Line(NameOf(e) + ": " + string.Join(" ", EnumOf(e)));
            }

            progress("Writing down the tables…");
            Line().Line("== TABLE ROWS ==");
            foreach (var t in tables.OrderBy(NameOf, StringComparer.Ordinal))
            {
                if (Full()) break;
                var rows = Rows(t, out var note);
                Line($"{NameOf(t)} <{NameOf(Ptr(t + 0x28))}> {rows.Count}{note}: {string.Join(" | ", rows)}");
            }

            progress("Counting what's loaded…");
            Line().Line("== THE GAME'S OWN BLUEPRINTS ==");
            foreach (var t in types.Where(t => !PackageOf(t).StartsWith("/Script/", StringComparison.Ordinal)).OrderBy(NameOf, StringComparer.Ordinal))
            {
                if (Full()) break;
                Line($"{NameOf(t)} : {NameOf(Ptr(t + (ulong)_l.Super))}");
            }
            Line().Line("== LOADED RIGHT NOW ==");
            foreach (var (cls, n) in byClass.OrderBy(x => x.Key, StringComparer.Ordinal)) Line($"{cls} x{n}");
            Line().Line(Full() ? "== CUT SHORT ==" : "== END ==");
            return own.Count == 0 ? new(_s.ToString(), false, "The game's own part wasn't found.") : new(_s.ToString(), !Full(), "All read.");
        }

        private bool Full() => _s.Length > MaxText;
        private static bool Default(string name) => name.StartsWith("Default__", StringComparison.Ordinal);

        // -----------------------------------------------------------------
        //  What it is
        // -----------------------------------------------------------------

        private void About(Process game)
        {
            Line("GAME HUNTER GAME SCAN 1")
                .Line($"taken {DateTime.UtcNow:yyyy-MM-dd HH:mm} UTC by Game Hunter {typeof(UnrealSurvey).Assembly.GetName().Version}")
                .Line($"program {game.ProcessName} size={_m.ModuleSize:X}");
            try
            {
                var exe = game.MainModule?.FileName;
                if (exe == null) return;
                var v = FileVersionInfo.GetVersionInfo(exe);
                var file = new FileInfo(exe);
                Line($"file version {v.FileVersion} / {v.ProductVersion} / {v.ProductName}   {file.Length} bytes");
                // Only the build number: the rest of Steam's file says whose account it is.
                for (var d = file.Directory; d != null; d = d.Parent)
                    if (d.Name.Equals("steamapps", StringComparison.OrdinalIgnoreCase))
                    {
                        var acf = Path.Combine(d.FullName, "appmanifest_1623730.acf");
                        if (File.Exists(acf) && Regex.Match(File.ReadAllText(acf), "\"buildid\"\\s+\"(\\d+)\"") is { Success: true } b) Line("steam build " + b.Groups[1].Value);
                        break;
                    }
                var here = file.DirectoryName!;
                Line("mod loader: " + (File.Exists(Path.Combine(here, "UE4SS.dll")) || Directory.Exists(Path.Combine(here, "ue4ss")) ? "UE4SS beside the game" : "none beside the game"));
            }
            catch (Exception e) when (e is System.ComponentModel.Win32Exception or IOException or UnauthorizedAccessException or InvalidOperationException or NotSupportedException)
            {
                Line("(the game's file couldn't be looked at)");
            }
        }

        private void Engine()
        {
            // "++UE5+Release-5.1" is in every Unreal game, as plain or wide text.
            var found = new SortedSet<string>(StringComparer.Ordinal);
            var rx = new Regex(@"\+\+[A-Za-z0-9_]+\+[A-Za-z0-9_.\-]{4,40}", RegexOptions.Compiled);
            foreach (var (at, buf) in Data(writable: false))
            {
                foreach (Match x in rx.Matches(Encoding.Latin1.GetString(buf))) found.Add(x.Value);
                foreach (var from in new[] { 0, 1 })
                    foreach (Match x in rx.Matches(Encoding.Unicode.GetString(buf, from, (buf.Length - from) & ~1))) found.Add(x.Value);
                if (found.Count > 8) break;
            }
            Line("engine: " + (found.Count == 0 ? "not named" : string.Join(" ", found.Take(8))));
        }

        /// <summary>Where the engine's own object functions start, to tell its "run a function" routine by.</summary>
        private void CodeOf(ulong plain)
        {
            var table = Ptr(plain);
            if (table == 0) return;
            Line().Line("== ENGINE ROUTINES ==");
            for (int i = 0; i < 110; i++)
            {
                var f = Ptr(table + (ulong)i * 8);
                if (f < _m.ModuleBase || f >= _m.ModuleBase + _m.ModuleSize || !_m.TryRead(f, 24, out var b)) break;
                Line($"{i:X2} +{f - _m.ModuleBase:X} {Convert.ToHexString(b)}");
            }
        }

        private void Hex(string what, ulong at, int n)
        {
            if (at != 0 && _m.TryRead(at, n, out var b)) Line($"{what}: {Convert.ToHexString(b)}");
            else Line(what + ": nothing there");
        }

        // -----------------------------------------------------------------
        //  Finding the engine's two tables
        // -----------------------------------------------------------------

        /// <summary>The exe's sections in pieces of up to 4 MB, each a little into the next.</summary>
        private IEnumerable<(ulong at, byte[] buf)> Data(bool writable)
        {
            const int piece = 4 << 20, extra = 0x100;
            var pe = _m.ModuleBase + (ulong)_m.I32(_m.ModuleBase + 0x3C);
            int count = _m.U16(pe + 6);
            var first = pe + 0x18 + _m.U16(pe + 0x14);
            for (int i = 0; i < Math.Min(count, 96); i++)
            {
                var h = _m.Read(first + (ulong)i * 40, 40);
                var flags = BitConverter.ToUInt32(h, 36);
                bool isWritable = (flags & 0x80000000) != 0, code = (flags & 0x20000000) != 0;
                if (writable ? !isWritable : isWritable || code) continue;
                ulong at = _m.ModuleBase + BitConverter.ToUInt32(h, 12);
                long size = Math.Min(BitConverter.ToUInt32(h, 8), (long)(_m.ModuleBase + _m.ModuleSize - at));
                for (long off = 0; off < size; off += piece)
                    yield return (at + (ulong)off, _m.ReadLoose(at + (ulong)off, (int)Math.Min(piece + extra, size - off)));
            }
        }

        private void FindTables()
        {
            foreach (var (at, b) in Data(writable: true))
                for (int i = 0; i + 0x20 <= b.Length; i += 8)
                {
                    if (_pool == 0 && NamesShape(b, i) && NamesHere(at + (ulong)i)) _pool = at + (ulong)i;
                    if (_objects == 0 && ObjectsShape(b, i) && ObjectsHere(at + (ulong)i, out var item)) { _objects = at + (ulong)i; _item = item; }
                    if (_pool != 0 && _objects != 0) return;
                }
        }

        private static bool Heap(ulong p) => p is > 0x10000 and < 0x7FFF_FFFF_0000 && (p & 7) == 0;

        // The name pool: a lock, the block in use, how far into it, then the blocks.
        private static bool NamesShape(byte[] b, int i) =>
            BitConverter.ToUInt32(b, i + 8) < 8192 && BitConverter.ToUInt32(b, i + 12) is > 0 and <= 0x20000 && Heap(BitConverter.ToUInt64(b, i + 16));

        private bool NamesHere(ulong at)
        {
            var first = Ptr(at + 0x10);
            return _m.TryRead(first, 20, out var t) && Encoding.Latin1.GetString(t, 2, 4) == "None" && Encoding.Latin1.GetString(t, 8, 12) == "ByteProperty"
                   && Heap(Ptr(at + 0x10 + 8UL * _m.U32(at + 8)));
        }

        // The object table: its pieces, then most / how many objects, most / how many pieces.
        private static bool ObjectsShape(byte[] b, int i)
        {
            if (!Heap(BitConverter.ToUInt64(b, i))) return false;
            int max = BitConverter.ToInt32(b, i + 16), n = BitConverter.ToInt32(b, i + 20), maxPieces = BitConverter.ToInt32(b, i + 24), pieces = BitConverter.ToInt32(b, i + 28);
            return n is > 500 and < 50_000_000 && max >= n && maxPieces >= pieces && Math.Abs(maxPieces - max / ChunkItems) <= 1
                   && pieces >= (n + ChunkItems - 1) / ChunkItems && pieces <= n / ChunkItems + 2;
        }

        private bool ObjectsHere(ulong at, out int item)
        {
            // Every object knows its own number, which also tells how far apart they are.
            var chunk = Ptr(Ptr(at));
            foreach (var size in new[] { 24, 16, 32, 20, 40 })
            {
                item = size;
                if (chunk == 0 || !_m.TryRead(chunk, 200 * size, out var b)) continue;
                int right = 0, there = 0;
                for (int i = 0; i < 200; i++)
                {
                    var o = BitConverter.ToUInt64(b, i * size);
                    if (!Heap(o)) continue;
                    there++;
                    if (_m.TryRead(o + OIndex, 4, out var n) && BitConverter.ToInt32(n, 0) == i) right++;
                }
                if (there > 100 && right > there * 0.9) return true;
            }
            item = 0;
            return false;
        }

        private bool FindLayout(ulong vector, ulong guid)
        {
            if (vector == 0) return false;
            foreach (var props in new[] { 0x50, 0x48, 0x58, 0x60 })
                foreach (var shift in new[] { 0, 8 })
                {
                    _l = new Layout(props, shift);
                    var v = Props(vector);
                    if (!v.Select(p => p.Name).SequenceEqual(new[] { "X", "Y", "Z" }) || v[0].Offset != 0 || v[1].Offset != v[0].Size || v[2].Offset != 2 * v[0].Size) continue;
                    if (guid != 0 && Props(guid) is var g && !(g.Count == 4 && g[3].Offset == 12)) continue;
                    if (Int(vector + (ulong)_l.Size) != 3 * v[0].Size) continue;
                    return true;
                }
            return false;
        }

        // -----------------------------------------------------------------
        //  Reading it
        // -----------------------------------------------------------------

        private ulong Ptr(ulong a) => a != 0 && _m.TryRead(a, 8, out var b) ? BitConverter.ToUInt64(b, 0) : 0;
        private int Int(ulong a) => a != 0 && _m.TryRead(a, 4, out var b) ? BitConverter.ToInt32(b, 0) : 0;
        private ulong ClassOf(ulong o) => o == 0 ? 0 : Ptr(o + OClass);
        private string NameOf(ulong o) => o == 0 ? string.Empty : NameAt(o + OName);
        private string NameAt(ulong at) => _m.TryRead(at, 8, out var b) ? Name(b, 0) : string.Empty;

        /// <summary>A name as the game says it. Its number is kept apart, one up: "Arrow_2" is Arrow and 3.</summary>
        private string Name(byte[] b, int at)
        {
            var text = Word(BitConverter.ToUInt32(b, at));
            var number = BitConverter.ToInt32(b, at + 4);
            return number > 0 ? text + "_" + (number - 1) : text;
        }

        private string Word(uint idx)
        {
            if (_names.TryGetValue(idx, out var known)) return known;
            if (idx >> 16 >= 8192) return string.Empty;
            var entry = Ptr(_pool + 0x10 + (idx >> 16) * 8UL);
            if (entry == 0) return string.Empty;
            entry += (idx & 0xFFFF) * 2UL;
            if (!_m.TryRead(entry, 2, out var h)) return string.Empty;
            var head = BitConverter.ToUInt16(h, 0);
            bool wide = (head & 1) != 0;
            int len = (head >> 6) * (wide ? 2 : 1);
            if (len == 0 || !_m.TryRead(entry + 2, len, out var text)) return string.Empty;
            return _names[idx] = (wide ? Encoding.Unicode : Encoding.Latin1).GetString(text);
        }

        private IEnumerable<ulong> Objects()
        {
            int num = _m.I32(_objects + 0x14);
            var chunks = Ptr(_objects);
            for (int done = 0; done < num; done += ChunkItems)
            {
                var chunk = Ptr(chunks + (ulong)(done / ChunkItems) * 8);
                int n = Math.Min(ChunkItems, num - done);
                if (chunk == 0 || !_m.TryRead(chunk, n * _item, out var items)) continue;
                for (int i = 0; i < n; i++)
                    if (BitConverter.ToUInt64(items, i * _item) is var o && Heap(o)) yield return o;
            }
        }

        /// <summary>The package it's in: "/Script/Pal" for the game's own code, "/Game/..." for its content.</summary>
        private string PackageOf(ulong o)
        {
            var top = o;
            for (int i = 0; i < 32 && Ptr(top + OOuter) is var up && up != 0; i++) top = up;
            if (!_packages.TryGetValue(top, out var name)) _packages[top] = name = NameOf(top);
            return name;
        }

        private List<Prop> Props(ulong type)
        {
            var all = new List<Prop>();
            var f = Ptr(type + (ulong)_l.Props);
            for (int i = 0; f != 0 && i < 4000 && TryProp(f, out var p); i++, f = Ptr(f + (ulong)_l.Next)) all.Add(p);
            return all;
        }

        private bool TryProp(ulong f, out Prop p)
        {
            p = default;
            if (!Heap(f) || !_m.TryRead(f, 0x88, out var b)) return false;
            // The kind is a small table of its own that starts with its name.
            var kind = NameAt(BitConverter.ToUInt64(b, 8));
            if (!kind.EndsWith("Property", StringComparison.Ordinal)) return false;
            p = new Prop(Name(b, _l.Name), kind, BitConverter.ToInt32(b, _l.Offset), BitConverter.ToInt32(b, _l.Element), BitConverter.ToInt32(b, _l.Dim),
                         BitConverter.ToUInt64(b, _l.Flags), BitConverter.ToUInt64(b, _l.Extra), BitConverter.ToUInt64(b, _l.Extra + 8));
            return true;
        }

        private string Show(Prop p, int depth = 0)
        {
            string Inner(ulong at) => depth < 3 && TryProp(at, out var i) ? Kind(i, depth + 1) : "?";
            string Kind(Prop q, int d) => Show(q with { Name = "" }, d).Split('@')[0].TrimStart(':');
            var of = p.Type switch
            {
                "StructProperty" or "ObjectProperty" or "ClassProperty" or "WeakObjectProperty" or "SoftObjectProperty" or "SoftClassProperty" or "InterfaceProperty"
                    => "<" + NameOf(p.Extra) + ">",
                "ByteProperty" => p.Extra != 0 ? "<" + NameOf(p.Extra) + ">" : "",
                "EnumProperty" => "<" + NameOf(p.Extra2) + ">",
                // Which of the two comes first has changed between versions.
                "ArrayProperty" or "SetProperty" => "<" + (Inner(p.Extra) is var a && a != "?" ? a : Inner(p.Extra2)) + ">",
                "MapProperty" => "<" + Inner(p.Extra) + "," + Inner(p.Extra2) + ">",
                _ => "",
            };
            return $"{p.Name}:{p.Type[..^"Property".Length]}{of}{(p.Dim > 1 ? $"[{p.Dim}]" : "")}@{p.Offset:X}/{p.Size}";
        }

        private string Signature(ulong f)
        {
            const ulong outParm = 0x100, returnParm = 0x400;
            var flags = (uint)Int(f + (ulong)_l.FnFlags);
            var size = _m.TryRead(f + (ulong)_l.FnParms, 2, out var b) ? BitConverter.ToUInt16(b, 0) : 0;
            var args = Props(f).Where(p => (p.Flags & 0x80) != 0)      // a blueprint's own workings aren't parameters
                .Select(p => ((p.Flags & returnParm) != 0 ? "return " : (p.Flags & outParm) != 0 ? "out " : "") + Show(p));
            return $"{NameOf(f)}({string.Join(", ", args)}) size={size:X} flags={flags:X}{((flags & 0x2000) != 0 ? " static" : "")}";
        }

        /// <summary>The object an object's named property holds. Null when it has no such property.</summary>
        private ulong? Held(ulong o, string prop)
        {
            var c = ClassOf(o);
            for (int i = 0; c != 0 && i < 32; i++, c = Ptr(c + (ulong)_l.Super))
                foreach (var p in Props(c)) if (p.Name == prop) return Ptr(o + (ulong)p.Offset);
            return null;
        }

        private IEnumerable<string> EnumOf(ulong e)
        {
            var data = Ptr(e + 0x40);
            int n = Int(e + 0x48);
            if (n is <= 0 or > 20_000 || !_m.TryRead(data, n * 16, out var b)) { yield return "?"; yield break; }
            for (int i = 0; i < n; i++)
            {
                var name = Name(b, i * 16);
                yield return $"{name[(name.LastIndexOf(':') + 1)..]}={BitConverter.ToInt64(b, i * 16 + 8)}";
            }
        }

        /// <summary>A table's row names, which is where a game keeps its item and creature ids.</summary>
        private List<string> Rows(ulong table, out string note)
        {
            note = string.Empty;
            var rows = new List<string>();
            var data = Ptr(table + 0x30);
            int n = Int(table + 0x38), bits = Int(table + 0x58);
            if (n == 0) return rows;
            if (n is < 0 or > 200_000 || bits < n || !_m.TryRead(data, n * 24, out var b)) { note = " (couldn't be read)"; return rows; }
            // Which places are in use: up to 128 of them are marked in the table itself, more somewhere else.
            var more = Ptr(table + 0x50);
            if (!_m.TryRead(more != 0 ? more : table + 0x40, (n + 31) / 32 * 4, out var used)) { note = " (couldn't be read)"; return rows; }
            for (int i = 0; i < n; i++)
                if ((used[i / 8] >> (i % 8) & 1) != 0) rows.Add(Name(b, i * 24));
            return rows;
        }
    }
}
