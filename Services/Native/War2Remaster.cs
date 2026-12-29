using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;

namespace GameTracker.Services.Native
{
    // Warcraft II: Remastered. Single-player only, in three layers:
    //   * the hook goes in once a single-player match is up, and every change to the game's code
    //     comes out again when it ends (or if the game says it's multiplayer);
    //   * the hook itself asks the game, on the game's own thread, whether this is multiplayer,
    //     and does nothing if so;
    //   * no effect starts, and no memory is written, outside a single-player match.
    // Nothing here hides from the game or from Battle.net, and nothing should be made to: if a
    // patch of theirs turns these changes away, the answer is that the Remaster isn't supported.
    public sealed partial class War2Game
    {
        /// <summary>The one build of the Remaster these addresses are for (its PE time stamp and image size).</summary>
        public const uint RemasterStamp = 0x6B21AC6C, RemasterImage = 0x62B000;
        public const string RemasterProcess = "Warcraft II";
        private const uint RemasterVersion = 101;   // told apart from the GOG block's versions

        private const uint RHookCall = 0x4C578F, RHookTarget = 0x4E9F00;      // the running-match loop: call the resource counters
        private const uint RBuildCheck = 0x4ED934, RTrainCheck = 0x4AD595;    // test byte [cheats], 2 in the two progress ticks
        private const uint RCheats = 0x91B270, RInMatch = 0x91C6C5, RLoopMultiplayer = 0x91C6F4;
        private const uint RSpriteRefresh = 0x4C9910;

        private uint _d;               // how far from its preferred place Windows loaded the game
        private bool _hooked;

        public bool Remaster { get; private init; }

        /// <summary>The running Remaster, looked at but not changed, or null with why not.</summary>
        public static War2Game? AttachRemaster(out string why)
        {
            why = "Warcraft II Remastered isn't running";
            foreach (var p in Process.GetProcessesByName(RemasterProcess))
            {
                using var process = p;
                var mem = RemoteProcess.Open(p);
                if (mem == null) { why = "Windows or the game wouldn't let Game Hunter in"; continue; }
                try
                {
                    var at = mem.ModuleBase(RemasterProcess + ".exe");
                    if (at != null && IsRemaster(mem, at.Value))
                    {
                        var d = unchecked(at.Value - 0x400000);
                        return new War2Game(mem, War2Layout.Remaster(d)) { Remaster = true, _d = d };
                    }
                    why = "this version of Warcraft II Remastered isn't the one Game Hunter knows (it may have been patched)";
                }
                catch (Exception ex) { why = "couldn't read Warcraft II Remastered: " + ex.Message; }
                mem.Dispose();
            }
            return null;
        }

        private static bool IsRemaster(RemoteProcess mem, uint at)
        {
            var nt = at + mem.U32(at + 0x3C);
            return mem.U32(nt + 8) == RemasterStamp && mem.U32(nt + 0x50) == RemasterImage;
        }

        /// <summary>
        /// A single-player match is up. The Remaster is asked three ways: in a match, not
        /// multiplayer, and the match loop itself wasn't started as a multiplayer one.
        /// </summary>
        public bool SinglePlayerMatch => !Multiplayer &&
            (!Remaster || (Mem.U8(_d + RInMatch) != 0 && Mem.U32(_d + RLoopMultiplayer) == 0));

        /// <summary>In when a single-player match is up and it's allowed, out otherwise. Called ten times a second.</summary>
        public bool KeepHook(bool allowed)
        {
            if (!Remaster) return true;
            var want = allowed && SinglePlayerMatch;
            if (want && !_hooked) HookRemaster();
            else if (!want && _hooked) UnhookRemaster();
            return _hooked;
        }

        private byte[] CheckBytes()
        {
            var b = new List<byte> { 0xF6, 0x05 };
            b.AddRange(Le(_d + RCheats)); b.Add(0x02);
            return b.ToArray();
        }

        private static byte[] Jump(uint at, uint to)
        {
            var b = new List<byte> { 0xE9 };
            b.AddRange(Rel(at, to)); b.Add(0x90); b.Add(0x90);
            return b.ToArray();
        }

        private void HookRemaster()
        {
            uint call = _d + RHookCall, target = _d + RHookTarget, build = _d + RBuildCheck, train = _d + RTrainCheck;
            var op = Mem.Read(call, 5);
            var goesTo = (uint)(call + 5 + BitConverter.ToInt32(op, 1));
            if (op[0] != 0xE8) throw new InvalidOperationException("the game's code isn't what was expected");

            if (goesTo != target)
            {
                // Ours, left behind by a Game Hunter that didn't get to close? Anyone else's: hands off.
                if (!Mem.TryRead(goesTo + OffMagic, 8, out var mv) || BitConverter.ToUInt32(mv, 0) != Magic ||
                    BitConverter.ToUInt32(mv, 4) != RemasterVersion)
                    throw new InvalidOperationException("something else is already changing the game");
                _block = goesTo;
            }
            else
            {
                if (!Mem.Read(build, 7).SequenceEqual(CheckBytes()) || !Mem.Read(train, 7).SequenceEqual(CheckBytes()))
                    throw new InvalidOperationException("the game's code isn't what was expected");
                if (_block == 0) _block = Mem.Alloc(BlockSize);
            }

            if (goesTo == target)
            {
                Mem.Write(_block, RemasterCode(_block, _d));
                Mem.W32(_block + OffMagic, Magic);
                Mem.W32(_block + OffVersion, RemasterVersion);
            }
            Mem.Write(_block + OffSlots, new byte[SlotCount * SlotSize]);
            Mem.W32(_block + OffBuildMask, 0);
            Mem.Frozen(() =>
            {
                // Each of these replaces one whole instruction, so no thread can be stopped half way through it.
                Mem.Patch(build, Jump(build, _block + OffBuildCave));
                Mem.Patch(train, Jump(train, _block + OffTrainCave));
                Mem.Patch(call + 1, Rel(call, _block + OffStub));
            });
            _hooked = true;
        }

        /// <summary>The game's code exactly as it was. Our block stays (the game may be in it this instant) but nothing leads there.</summary>
        private void UnhookRemaster()
        {
            Mem.W32(_block + OffBuildMask, 0);
            uint call = _d + RHookCall;
            Mem.Frozen(() =>
            {
                Mem.Patch(call + 1, Rel(call, _d + RHookTarget));
                Mem.Patch(_d + RBuildCheck, CheckBytes());
                Mem.Patch(_d + RTrainCheck, CheckBytes());
            });
            _hooked = false;
        }

        /// <summary>Everything we run inside the Remaster, laid out for a block at <paramref name="block"/>.</summary>
        public static byte[] RemasterCode(uint block, uint d)
        {
            var code = new byte[OffHeartbeat];
            uint mp = d + 0x922F5B;

            // ---- once a pass of the match loop: make the calls waiting in the mailboxes
            var a = new Asm(block + OffStub);
            a.Db(0x60, 0x9C);                                     // pushad; pushfd
            a.Db(0x80, 0x3D).Dd(mp).Db(0).Jcc(0x85, "end");       // multiplayer: touch nothing
            a.Db(0x83, 0x3D).Dd(d + RLoopMultiplayer).Db(0).Jcc(0x85, "end");
            a.Db(0xFF, 0x05).Dd(block + OffHeartbeat);            // inc [heartbeat]
            a.Db(0xBE).Dd(block + OffSlots);                      // mov esi, slots
            a.Db(0xBB).Dd(SlotCount);                             // mov ebx, count
            a.Label("slot").Db(0x83, 0x3E, 0x01).Jcc(0x85, "next");   // cmp dword [esi], 1
            a.Db(0x89, 0xE5);                                     // mov ebp, esp
            a.Db(0x8B, 0x4E, 0x08);                               // mov ecx, [esi+8]
            a.Label("arg").Db(0x85, 0xC9).Jcc(0x84, "call");      // test ecx, ecx
            a.Db(0x49, 0xFF, 0x74, 0x8E, 0x0C).Jmp("arg");        // dec ecx; push [esi+ecx*4+0xC]
            a.Label("call").Db(0xFF, 0x56, 0x04);                 // call [esi+4]
            a.Db(0x89, 0xEC);                                     // mov esp, ebp
            a.Db(0x89, 0x46, 0x2C);                               // mov [esi+0x2C], eax
            a.Db(0xC7, 0x06).Dd(2);                               // mov dword [esi], 2
            a.Label("next").Db(0x83, 0xC6, SlotSize).Db(0x4B).Jcc(0x85, "slot");   // next mailbox
            a.Label("end").Db(0x9D, 0x61).JmpTo(d + RHookTarget); // popfd; popad; on to what was called here
            a.Put(code, OffStub, OffTrainCave);

            // ---- training and research: unit in esi, progress in ecx, total in edi, step wanted in eax
            a = new Asm(block + OffTrainCave);
            a.Db(0x80, 0x3D).Dd(mp).Db(0).Jcc(0x85, "asis");
            a.Db(0x0F, 0xB6, 0x46, 0x2C);                         // movzx eax, byte [esi+0x2C] (owner)
            a.Db(0x0F, 0xA3, 0x05).Dd(block + OffBuildMask).Jcc(0x82, "now");   // bt [mask], eax
            a.Label("asis").Db(0xF6, 0x05).Dd(d + RCheats).Db(2).JmpTo(d + RTrainCheck + 7);
            a.Label("now").Db(0x89, 0xF8, 0x29, 0xC8).JmpTo(d + 0x4AD5B9);      // eax = all that's left
            a.Put(code, OffTrainCave, OffBuildCave);

            // ---- construction: unit in ebx. Full hit points, out of the foundation, counter past any build time.
            a = new Asm(block + OffBuildCave);
            a.Db(0x80, 0x3D).Dd(mp).Db(0).Jcc(0x85, "asis");
            a.Db(0x0F, 0xB6, 0x43, 0x2C);                         // movzx eax, byte [ebx+0x2C]
            a.Db(0x0F, 0xA3, 0x05).Dd(block + OffBuildMask).Jcc(0x82, "now");
            a.Label("asis").Db(0xF6, 0x05).Dd(d + RCheats).Db(2).JmpTo(d + RBuildCheck + 7);
            a.Label("now").Db(0x0F, 0xB6, 0x43, 0x27);            // movzx eax, byte [ebx+0x27] (type)
            a.Db(0x66, 0x8B, 0x04, 0x45).Dd(d + 0x9177C0);        // mov ax, [eax*2 + maxHp]
            a.Db(0x66, 0x89, 0x43, 0x22);                         // mov [ebx+0x22], ax
            a.Db(0x66, 0xF7, 0x43, 0x1E, 0x00, 0x01).Jcc(0x84, "up");   // test word [ebx+0x1E], 0x100
            a.Db(0x66, 0x81, 0x63, 0x1E, 0xFF, 0xFE);             // and word [ebx+0x1E], 0xFEFF
            a.Db(0x53).CallTo(d + RSpriteRefresh).Db(0x83, 0xC4, 0x04);
            a.Label("up").Db(0x66, 0xC7, 0x83, 0x84, 0, 0, 0, 0xF0, 0x7F);      // mov word [ebx+0x84], 0x7FF0
            a.JmpTo(d + 0x4ED969);
            a.Put(code, OffBuildCave, OffHeartbeat);
            return code;
        }

        /// <summary>Just enough of an assembler to not count jump distances by hand.</summary>
        private sealed class Asm
        {
            private readonly uint _at;
            private readonly List<byte> _b = new();
            private readonly Dictionary<string, int> _labels = new();
            private readonly List<(int pos, string label)> _fix = new();
            public Asm(uint at) { _at = at; }
            public Asm Db(params byte[] b) { _b.AddRange(b); return this; }
            public Asm Dd(uint v) { _b.AddRange(Le(v)); return this; }
            public Asm Label(string n) { _labels[n] = _b.Count; return this; }
            public Asm Jcc(byte near, string to) { Db(0x0F, near); return Later(to); }
            public Asm Jmp(string to) { Db(0xE9); return Later(to); }
            public Asm JmpTo(uint to) { Db(0xE9); return Dd(unchecked(to - (_at + (uint)_b.Count + 4))); }
            public Asm CallTo(uint to) { Db(0xE8); return Dd(unchecked(to - (_at + (uint)_b.Count + 4))); }
            private Asm Later(string to) { _fix.Add((_b.Count, to)); return Dd(0); }
            public void Put(byte[] into, uint off, uint limit)
            {
                var a = _b.ToArray();
                foreach (var (pos, label) in _fix) BitConverter.GetBytes(_labels[label] - (pos + 4)).CopyTo(a, pos);
                if (off + a.Length > limit) throw new InvalidOperationException("that code doesn't fit its place");
                a.CopyTo(into, off);
            }
        }
    }
}
