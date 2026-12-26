using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Text;
using System.Threading;

namespace GameTracker.Services.Native
{
    /// <summary>
    /// A running Unreal Engine 4.27 game, opened up from outside: its objects by name, and a
    /// way to call the game's own functions on the game's own thread.
    ///
    /// Calls go through a mailbox. The engine runs every script-visible function through one
    /// routine, ProcessEvent; a detour at its start checks (on the game thread only) whether
    /// Game Hunter has left calls waiting, runs them, and carries on. The detour stays in the
    /// game until it closes and does nothing while the mailbox is empty; a restarted Game Hunter
    /// finds it there and uses it again.
    /// </summary>
    public sealed partial class UnrealGame : IDisposable
    {
        // UE 4.27 layouts
        private const int OClass = 0x10, OName = 0x18, OOuter = 0x20;                 // UObject
        private const int SSuper = 0x40, SProps = 0x50;                               // UStruct
        private const int FNext = 0x20, FName = 0x28, FOffset = 0x4C;                 // FField / FProperty
        private const int FnParmsSize = 0xB6;                                         // UFunction

        // The mailbox block: +0 asked, +4 done, +8 busy, +C game thread, +10 how many calls,
        // +20 the calls (object, function, parameters), +200 parameters, +800 the detour, +A00 the
        // instructions it replaced.
        private const int BCalls = 0x20, BParams = 0x200, BHook = 0x800, BTramp = 0xA00, MaxCalls = 16;

        private const string Start = "40 55 56 57 41 54 41 55 41 56 41 57 48 81 EC F0 00 00 00";
        private const string After = " 48 8D 6C 24 30";
        private static readonly byte[] StartBytes = Convert.FromHexString(Start.Replace(" ", ""));
        private static readonly byte[] FarJump = { 0xFF, 0x25, 0, 0, 0, 0 };          // jmp [the 8 bytes that follow]

        public RemoteProcess64 Mem { get; }
        private readonly ulong _names, _objects;
        private readonly Dictionary<uint, string> _nameCache = new();
        private readonly Dictionary<string, int> _offsets = new();
        private ulong _block, _engine, _battles;

        private UnrealGame(RemoteProcess64 mem, ulong names, ulong objects) { Mem = mem; _names = names; _objects = objects; }

        /// <summary>Open the game's tables, or null with why not. Nothing in the game is changed yet.</summary>
        public static UnrealGame? Open(RemoteProcess64 mem, out string why)
        {
            why = string.Empty;
            ulong names = 0, objects = 0;
            foreach (var pat in new[] { "48 8D 0D ?? ?? ?? ?? E8 ?? ?? ?? ?? C6 05 ?? ?? ?? ?? 01 0F 10",
                                        "48 8D 05 ?? ?? ?? ?? EB ?? 48 8D 0D ?? ?? ?? ?? E8 ?? ?? ?? ?? C6 05",
                                        "4C 8D 05 ?? ?? ?? ?? EB 16 48 8D 0D ?? ?? ?? ?? E8" })
                foreach (var at in mem.ScanAll(pat))
                    foreach (var off in new ulong[] { 0, 9 })
                        if (names == 0 && LooksLikeNames(mem, mem.RipTarget(at + off, 3, 7))) names = mem.RipTarget(at + off, 3, 7);
            if (names != 0)
                foreach (var at in mem.ScanAll("48 8B 05 ?? ?? ?? ?? 48 8B 0C C8 ?? 8D 04 D1"))
                    if (objects == 0 && LooksLikeObjects(mem, mem.RipTarget(at, 3, 7))) objects = mem.RipTarget(at, 3, 7);
            if (names == 0 || objects == 0)
            {
                why = "still starting up, or a version Game Hunter doesn't know";
                return null;
            }
            return new UnrealGame(mem, names, objects);
        }

        private static ulong Ptr(RemoteProcess64 m, ulong a) => a != 0 && m.TryRead(a, 8, out var b) ? BitConverter.ToUInt64(b, 0) : 0;
        private ulong Ptr(ulong a) => Ptr(Mem, a);

        private static bool LooksLikeNames(RemoteProcess64 m, ulong pool)
        {
            var first = Ptr(m, pool + 0x10);
            return first != 0 && m.TryRead(first + 2, 4, out var b) && Encoding.ASCII.GetString(b) == "None";
        }

        private static bool LooksLikeObjects(RemoteProcess64 m, ulong arr) =>
            Ptr(m, Ptr(m, Ptr(m, arr))) != 0 && m.TryRead(arr + 0x14, 4, out var n) && BitConverter.ToInt32(n, 0) is > 1000 and < 10_000_000;

        // -----------------------------------------------------------------
        //  Objects
        // -----------------------------------------------------------------

        private string Name(ulong at)
        {
            if (!Mem.TryRead(at, 4, out var raw)) return string.Empty;
            var idx = BitConverter.ToUInt32(raw, 0);
            if (_nameCache.TryGetValue(idx, out var known)) return known;
            var entry = Ptr(_names + 0x10 + (idx >> 16) * 8UL);
            if (entry == 0) return string.Empty;
            entry += (idx & 0xFFFF) * 2UL;
            if (!Mem.TryRead(entry, 2, out var h)) return string.Empty;
            var head = BitConverter.ToUInt16(h, 0);
            bool wide = (head & 1) != 0;
            int len = (head >> 6) * (wide ? 2 : 1);
            if (len == 0 || !Mem.TryRead(entry + 2, len, out var text)) return string.Empty;
            return _nameCache[idx] = (wide ? Encoding.Unicode : Encoding.Latin1).GetString(text);
        }

        public string NameOf(ulong obj) => obj == 0 ? string.Empty : Name(obj + OName);
        public ulong ClassOf(ulong obj) => Ptr(obj + OClass);

        /// <summary>The object's class, or one it's built on, has this name.</summary>
        public bool IsA(ulong obj, string className)
        {
            var c = obj == 0 ? 0 : ClassOf(obj);
            for (int i = 0; c != 0 && i < 32; i++, c = Ptr(c + SSuper))
                if (NameOf(c) == className) return true;
            return false;
        }

        private IEnumerable<ulong> Objects()
        {
            int num = Mem.I32(_objects + 0x14);
            var chunks = Mem.U64(_objects);
            for (int done = 0; done < num; done += 65536)
            {
                var chunk = Ptr(chunks + (ulong)(done / 65536) * 8);
                int n = Math.Min(65536, num - done);
                if (chunk == 0 || !Mem.TryRead(chunk, n * 24, out var items)) continue;
                for (int i = 0; i < n; i++)
                {
                    var o = BitConverter.ToUInt64(items, i * 24);
                    if (o != 0) yield return o;
                }
            }
        }

        /// <summary>Every object of just this class whose name is the class's own too.</summary>
        internal List<ulong> Named(string className) =>
            Objects().Where(o => NameOf(o) == className && NameOf(ClassOf(o)) == className).ToList();

        /// <summary>A function to call: the class's default object, the function, and its parameters' size.</summary>
        public readonly record struct Fn(ulong Obj, ulong Func, int Size);

        /// <summary>
        /// Look up static functions, "Class.Function" each. All or nothing: missing ones mean the
        /// game is still loading or was patched, and <paramref name="missing"/> says which.
        /// </summary>
        public Dictionary<string, Fn>? Functions(string[] wanted, out string missing)
        {
            var classes = wanted.Select(w => w.Split('.')[0]).ToHashSet();
            var funcs = wanted.Select(w => w.Split('.')[1]).ToHashSet();
            var defaults = new Dictionary<string, ulong>();
            var found = new Dictionary<string, ulong>();
            foreach (var o in Objects())
            {
                var n = NameOf(o);
                if (n.StartsWith("Default__", StringComparison.Ordinal))
                { if (classes.Contains(n[9..])) defaults[n[9..]] = o; }
                else if (funcs.Contains(n) && NameOf(ClassOf(o)) == "Function")
                {
                    var full = NameOf(Ptr(o + OOuter)) + "." + n;
                    if (wanted.Contains(full)) found[full] = o;
                }
                else if (_engine == 0 && n == "GameEngine" && IsA(o, "GameEngine")) _engine = o;
                else if (_battles == 0 && n == "BattleSubsystem" && NameOf(ClassOf(o)) == n) _battles = o;
            }
            missing = string.Join(", ", wanted.Where(w => !found.ContainsKey(w) || !defaults.ContainsKey(w.Split('.')[0])));
            if (missing.Length == 0 && _engine == 0) missing = "the engine";
            if (missing.Length > 0) return null;
            return wanted.ToDictionary(w => w, w => new Fn(defaults[w.Split('.')[0]], found[w], Mem.U16(found[w] + FnParmsSize)));
        }

        /// <summary>
        /// The names in an array of names a function handed back (its parameter at
        /// <paramref name="at"/>), each with the 8 bytes that go back in to mean that name.
        /// </summary>
        public Dictionary<string, byte[]> Names(byte[] args, int at)
        {
            var found = new Dictionary<string, byte[]>(StringComparer.Ordinal);
            var data = BitConverter.ToUInt64(args, at);
            int n = BitConverter.ToInt32(args, at + 8);
            if (data == 0 || n is <= 0 or > 100_000 || !Mem.TryRead(data, n * 8, out var raw)) return found;
            for (int i = 0; i < n; i++)
            {
                if (BitConverter.ToInt32(raw, i * 8 + 4) != 0) continue;   // "Name_3": a numbered copy, not the name itself
                var name = Name(data + (ulong)i * 8);
                if (name.Length > 0) found[name] = raw[(i * 8)..(i * 8 + 8)];
            }
            return found;
        }

        /// <summary>Follow an object's named property to the object it holds (0 = none).</summary>
        internal ulong Held(ulong obj, string prop)
        {
            if (obj == 0) return 0;
            if (!_offsets.TryGetValue(prop, out var off))
            {
                off = -1;
                var c = ClassOf(obj);
                for (int i = 0; c != 0 && off < 0 && i < 32; i++, c = Ptr(c + SSuper))
                {
                    var f = Ptr(c + SProps);
                    for (int j = 0; f != 0 && j < 2000; j++, f = Ptr(f + FNext))
                        if (Name(f + FName) == prop) { off = Mem.I32(f + FOffset); break; }
                }
                if (off < 0) return 0;
                _offsets[prop] = off;
            }
            return Ptr(obj + (ulong)off);
        }

        /// <summary>The game mode of the world on screen (0 while a map loads). Only reads memory.</summary>
        public ulong GameMode() => Held(Held(Held(_engine, "GameViewport"), "World"), "AuthorityGameMode");

        /// <summary>Dragon Quest's battle keeper (0 = none). It stays between fights, with nobody in it. Only reads memory.</summary>
        public ulong BattleLogic() => Held(_battles, "Logic");

        // -----------------------------------------------------------------
        //  Calling the game's functions
        // -----------------------------------------------------------------

        /// <summary>Put the mailbox in (or find the one already there). False with why not.</summary>
        public bool Hook(out string why)
        {
            why = string.Empty;
            var old = Mem.ScanAll("FF 25 00 00 00 00 ?? ?? ?? ?? ?? ?? ?? ?? 90 90 90 90 90" + After);
            if (old.Count == 1)
            {
                // Only ours if what it jumps to starts the way our detour does, naming its own block.
                var to = Mem.U64(old[0] + 6);
                if (Mem.TryRead(to, 13, out var c) && c[0] == 0x49 && c[1] == 0xBB && c[10] == 0x41 && c[11] == 0x8B && c[12] == 0x03 &&
                    BitConverter.ToUInt64(c, 2) == to - BHook)
                { _block = to - BHook; return true; }
                why = "another mod is already hooked in the same place";
                return false;
            }

            var spots = Mem.ScanAll(Start + After);
            if (spots.Count != 1) { why = "this version of the game isn't one Game Hunter knows"; return false; }
            var at = spots[0];

            uint thread;
            using (var p = Process.GetProcessById(Mem.Pid))
                thread = (uint)p.Threads.Cast<ProcessThread>().OrderBy(t => t.StartTime).First().Id;

            var b = Mem.Alloc(0x1000);
            Mem.Write(b, new byte[BCalls]);
            Mem.Write(b + 0xC, BitConverter.GetBytes(thread));
            Mem.Write(b + BHook, Detour(b));
            Mem.Write(b + BTramp, StartBytes.Concat(FarJump).Concat(BitConverter.GetBytes(at + (ulong)StartBytes.Length)).ToArray());
            var jump = FarJump.Concat(BitConverter.GetBytes(b + BHook)).Concat(Enumerable.Repeat((byte)0x90, StartBytes.Length - 14)).ToArray();
            Mem.Frozen(() => Mem.Patch(at, jump));
            _block = b;
            return true;
        }

        private static byte[] Detour(ulong block)
        {
            var c = new List<byte>();
            void B(params byte[] x) => c.AddRange(x);
            void Q(ulong v) => c.AddRange(BitConverter.GetBytes(v));
            int J(byte op) { B(op, 0); return c.Count - 1; }                 // a short jump, aimed later
            void Aim(int j) => c[j] = checked((byte)(sbyte)(c.Count - (j + 1)));

            B(0x49, 0xBB); Q(block);                                         // mov r11, block
            B(0x41, 0x8B, 0x03, 0x41, 0x3B, 0x43, 0x04); int j1 = J(0x74);   // asked == done: nothing waiting
            B(0x65, 0x8B, 0x04, 0x25, 0x48, 0, 0, 0);                        // this thread's id
            B(0x41, 0x3B, 0x43, 0x0C); int j2 = J(0x75);                     // not the game thread
            B(0x41, 0x83, 0x7B, 0x08, 0x00); int j3 = J(0x75);               // already inside one of our calls
            B(0x41, 0xC7, 0x43, 0x08, 1, 0, 0, 0);                           // busy = 1
            B(0x51, 0x52, 0x41, 0x50, 0x41, 0x51, 0x53, 0x56);               // push rcx rdx r8 r9 rbx rsi
            B(0x48, 0x83, 0xEC, 0x28);                                       // sub rsp, 28h
            B(0x49, 0x8D, 0x73, BCalls);                                     // lea rsi, calls
            B(0x41, 0x8B, 0x5B, 0x10);                                       // mov ebx, count
            int loop = c.Count;
            B(0x85, 0xDB); int end = J(0x74);
            B(0x48, 0x8B, 0x0E, 0x48, 0x8B, 0x56, 0x08, 0x4C, 0x8B, 0x46, 0x10);   // object, function, parameters
            B(0x48, 0xB8); Q(block + BTramp); B(0xFF, 0xD0);                 // call ProcessEvent
            B(0x48, 0x83, 0xC6, 0x18, 0xFF, 0xCB);                           // next one
            B(0xEB, unchecked((byte)(sbyte)(loop - (c.Count + 2))));
            Aim(end);
            B(0x49, 0xBB); Q(block);
            B(0x41, 0x8B, 0x03, 0x41, 0x89, 0x43, 0x04);                     // done = asked
            B(0x41, 0xC7, 0x43, 0x08, 0, 0, 0, 0);                           // busy = 0
            B(0x48, 0x83, 0xC4, 0x28);
            B(0x5E, 0x5B, 0x41, 0x59, 0x41, 0x58, 0x5A, 0x59);               // pop them back
            Aim(j1); Aim(j2); Aim(j3);
            B(0x48, 0xB8); Q(block + BTramp); B(0xFF, 0xE0);                 // on to ProcessEvent itself
            return c.ToArray();
        }

        /// <summary>
        /// Run some calls together on the game thread and give back each one's parameters as the
        /// call left them (return values are in there). Throws if the game doesn't get to them
        /// (a loading screen), and takes them back out so they can't go off later.
        /// </summary>
        public byte[][] Call(params (Fn fn, byte[] args)[] calls)
        {
            if (_block == 0) throw new InvalidOperationException("the game isn't hooked");
            if (calls.Length == 0) return Array.Empty<byte[]>();
            if (calls.Length > MaxCalls) throw new ArgumentException("too many calls at once");

            // Something from before (a Game Hunter that closed mid-call) has to finish first.
            uint asked = Mem.U32(_block);
            if (!Wait(asked, 1000)) throw new InvalidOperationException("the game is busy");

            var spots = new ulong[calls.Length];
            var at = _block + BParams;
            for (int i = 0; i < calls.Length; i++)
            {
                var (fn, args) = calls[i];
                if (args.Length != fn.Size) throw new InvalidOperationException("the game was updated and this effect no longer fits it");
                int room = (Math.Max(fn.Size, 8) + 15) & ~15;
                if (at + (ulong)room > _block + BHook) throw new ArgumentException("too much for one go");
                spots[i] = at;
                Mem.Write(at, args);
                Mem.Write(_block + BCalls + (ulong)i * 24, BitConverter.GetBytes(fn.Obj)
                    .Concat(BitConverter.GetBytes(fn.Func)).Concat(BitConverter.GetBytes(at)).ToArray());
                at += (ulong)room;
            }
            Mem.W32(_block + 0x10, calls.Length);
            Mem.W32(_block, unchecked((int)(asked + 1)));

            if (!Wait(asked + 1, 1500))
            {
                // Take it back, unless the game is in the middle of it right now.
                bool gone = false;
                Mem.Frozen(() =>
                {
                    if (Mem.U32(_block + 8) != 0 || Mem.U32(_block + 4) == asked + 1) return;
                    Mem.W32(_block, unchecked((int)asked));
                    gone = true;
                });
                if (gone || !Wait(asked + 1, 3000)) throw new InvalidOperationException("the game is loading");
            }
            return calls.Select((c, i) => c.fn.Size == 0 ? Array.Empty<byte>() : Mem.Read(spots[i], c.fn.Size)).ToArray();
        }

        private bool Wait(uint done, int ms)
        {
            var until = Stopwatch.StartNew();
            while (Mem.U32(_block + 4) != done)
            {
                if (until.ElapsedMilliseconds > ms || Mem.HasExited) return false;
                Thread.Sleep(5);
            }
            return true;
        }

        public void Dispose() => Mem.Dispose();
    }
}
