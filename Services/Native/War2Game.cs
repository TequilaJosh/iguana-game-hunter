using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading;

namespace GameTracker.Services.Native
{
    /// <summary>One unit (or building) as the game holds it, read in one go.</summary>
    public readonly record struct War2Unit(uint Addr, ushort TileX, ushort TileY, ushort Flags, ushort Hp,
                                           byte Type, byte Owner, ushort Shield)
    {
        public bool Free => (Flags & 0x0001) != 0;
        public bool Dying => (Flags & 0x0006) != 0;
        public bool Inside => (Flags & 0x0008) != 0;        // in a building, a mine or a transport
        public bool Completed => (Flags & 0x0080) != 0;
        public bool Alive => !Free && !Dying;
        public bool IsBuilding => Type >= War2Game.FirstBuilding && Type < War2Game.DeadBody;
        public bool IsMobile => Type < War2Game.Critter;    // people, ships, flyers: not critters, buildings or corpses
    }

    /// <summary>
    /// Warcraft II: Battle.net Edition 2.02 — the GOG copy, "Warcraft II BNE.exe" or its _dx twin.
    ///
    /// Addresses come from the War2 modding community's reverse engineering (the Peon2k plugin
    /// headers and the wc2replay viewer, both written against the War2Combat build of 2.02).
    /// The GOG exe has the same code at the same places, but every global sits 0x50 bytes
    /// further on — all 26 checked against the code that uses them line up with that one shift.
    ///
    /// Two kinds of change: plain memory (gold, the fog, a unit's timers) written from out
    /// here, and the game's own functions (make a unit, kill one, hand one over, select) run
    /// on the game's own thread. For those a small hook goes into the main loop: once a pass it
    /// looks at a row of mailboxes in memory we allocate inside the game, makes any call left
    /// there and writes back what it returned. Nothing runs in the game from another thread.
    /// </summary>
    public sealed partial class War2Game : IDisposable
    {
        // ---- unit types (Peon2k names.h)
        public const byte Footman = 0, Grunt = 1, Peasant = 2, Peon = 3, Ballista = 4, Catapult = 5, Knight = 6, Ogre = 7,
                          Archer = 8, Axethrower = 9, Mage = 10, DeathKnight = 11, Dwarves = 14, Sappers = 15,
                          Ranger = 18, Berserker = 19, EyeOfKilrogg = 45, Skeleton = 55, Daemon = 56,
                          Critter = 57, FirstBuilding = 58, TownHall = 74, GreatHall = 75, GoldMine = 92, OilPatch = 93,
                          DeadBody = 105, Gryphon = 42, Dragon = 43,
                          Keep = 88, Stronghold = 89, Castle = 90, Fortress = 91;

        /// <summary>Town halls and their upgrades: what Demolition leaves standing.</summary>
        public static bool IsTownHall(byte t) => t is TownHall or GreatHall or Keep or Stronghold or Castle or Fortress;

        /// <summary>Critters and anything Polymorph made belong to nobody: player 15.</summary>
        public const int Neutral = 15;

        // ---- globals (War2Combat address + 0x50)
        public const uint ALocalPlayer = 0x4ACB68;   // u8
        public const uint AGold = 0x4ABB18, ALumber = 0x4ACB6C, AOil = 0x4ABBFC;   // u32[16]
        public const uint AUnits = 0x4AEC94, AUnitCount = 0x4AE270;               // Unit*, u32 (stride 0x98)
        public const uint ACtrl = 0x4ACBAC;          // u8[16]: 0 human, 1 computer, 2 passive, 3 nobody, ...
        public const uint ARace = 0x4ABD78;          // u8[16]: 0 human, 1 orc
        public const uint AFogVisible = 0x4AD608, AFogExplored = 0x4AD630, AFogSeen = 0x4AD65C;   // u8* (map row-major)
        public const uint AMapSize = 0x4ACC2C;       // u16 tiles a side
        public const uint ACheats = 0x4AD9DC;        // u32 cheat bits
        public const uint ATick = 0x4ACEC8;          // u32 sim ticks
        public const uint AMultiplayer = 0x4B49CE;   // u8
        public const uint ASelected = 0x4BB728;      // Unit*[8][9] per player
        public const uint ALocalSelected = 0x4BB84C; // Unit*[9]: what this computer's player has picked (the panel)
        public const uint ATypeSize = 0x4CEE6C;      // u16[2] per type (what UnitCreate is handed)
        public const uint ATypeMaxHp = 0x4CFD84;     // u16 per type
        public const int UnitStride = 0x98;

        // ---- functions (cdecl)
        public const uint FUnitCreate = 0x451A70;    // (x, y, type, owner, &TypeSize[type]) -> Unit* or 0
        public const uint FUnitKill = 0x4514C0;      // (unit)
        public const uint FCapture = 0x452C70;       // (unit, newOwner)
        public const uint FSelect = 0x456420;        // (count, Unit**) — the local player's selection
        public const uint FConvertType = 0x4532A0;   // (player, fromType, toType, 0): every unit of that type the player has
        public const uint FSetOrder = 0x453130;      // (unit, order): queues the unit's next order; 2 is what idle critters do
        public const uint FDamage = 0x4184D0;        // (attacker, victim, damage u8): unholy armour, kill credit and death included
        public const uint FBulletCreate = 0x410000;  // (x px, y px, kind) -> Bullet*; kind 23 is a fiery blast
        public const uint AGameSpeed = 0x4D6B38;     // classic: 1 slowest .. 7 fastest; enhanced: 0 .. 8
        public const uint AEnhanced = 0x4AE26C;      // non-zero: the Enhanced ruleset (speeds stored as they are)
        public const uint FStatusRedraw = 0x44A940;  // () the panel under the minimap, drawn again
        public const uint FSetCamera = 0x411B00;     // (tileX, tileY): moves the view, redrawing it if it moved
        public const uint ACameraX = 0x4ABF4A, ACameraY = 0x4ABF48;      // u16 tiles
        public const uint ALastCameraX = 0x4AD654, ALastCameraY = 0x4AD656;   // where the view was last drawn

        // ---- where we hook
        private const uint HookCall = 0x420EFD;      // Game_Run's main loop: call Ui_AnimateResourceCounters
        private const uint HookTarget = 0x44CAF0;
        // "test byte [cheats], 2 / je" — the make-it-so check — in the two progress ticks:
        // training and research (progress +0x6E up to +0x70), and construction (counter +0x84).
        private const uint TrainCheck = 0x40E1FF, BuildCheck = 0x452743;
        private static readonly byte[] TrainCheckBytes = { 0xF6, 0x05, 0xDC, 0xD9, 0x4A, 0x00, 0x02, 0x74, 0x13 };
        private static readonly byte[] BuildCheckBytes = { 0xF6, 0x05, 0xDC, 0xD9, 0x4A, 0x00, 0x02, 0x74, 0x0A };
        private static readonly byte[] UnitCreateStart = { 0x83, 0xEC, 0x08, 0x66, 0x8B, 0x4C, 0x24, 0x10 };

        // ---- our block inside the game
        private const int BlockSize = 0x1000;
        private const uint OffStub = 0x000, OffTrainCave = 0x100, OffBuildCave = 0x140, OffHeartbeat = 0x200,
                           OffBuildMask = 0x204, OffMagic = 0x208, OffVersion = 0x20C, OffChain = 0x210,
                           OffSlots = 0x300, OffScratch = 0x900;
        private const int SlotCount = 32, SlotSize = 48;
        private const uint Magic = 0x4E525654;      // "TVRN"
        private const uint StubVersion = 5;
        private const uint OffFocusCave = 0x1C0, OffNoClip = 0x1E0;

        // ---- staying alive in the background
        // The window procedure's WM_ACTIVATEAPP case stores wParam in the "app is active" flag,
        // and the game skips its per-frame work (drawing, the timers) while that's 0. Its first
        // two instructions, "xor eax, eax / mov [flag], ecx", go to a cave that says "active"
        // whatever Windows said, so it keeps playing while you click about elsewhere.
        public const uint AAppActive = 0x4CE7E8;
        public const uint AGameHwnd = 0x4CE808;
        private const uint FocusCheck = 0x45EF01;
        private static readonly byte[] FocusCheckBytes = { 0x33, 0xC0, 0x89, 0x0D, 0xE8, 0xE7, 0x4C, 0x00 };

        public static readonly string[] ProcessNames = { "Warcraft II BNE", "Warcraft II BNE_dx" };

        public RemoteProcess Mem { get; }
        private uint _block;
        private readonly object _callGate = new();

        /// <summary>Where this build keeps everything.</summary>
        public War2Layout At { get; }

        private War2Game(RemoteProcess mem, War2Layout at) { Mem = mem; At = at; }

        /// <summary>The call that hands a unit to another player. The last argument has it seen and heard, as when units are captured.</summary>
        public (uint, uint[]) Capture(uint unit, uint owner) => (At.FnCapture, new uint[] { unit, owner, 1 });

        /// <summary>The running game, hooked and ready, or null with why not.</summary>
        public static War2Game? Attach(out string why)
        {
            why = string.Empty;
            foreach (var name in ProcessNames)
                foreach (var p in Process.GetProcessesByName(name))
                {
                    using var process = p;
                    var mem = RemoteProcess.Open(p);
                    if (mem == null) { why = "Windows wouldn't let Game Hunter into Warcraft II (is it running as administrator?)"; continue; }
                    var g = new War2Game(mem, War2Layout.Gog);
                    try
                    {
                        if (!g.Recognised()) { why = "this Warcraft II exe isn't the 2.02 one Game Hunter knows"; g.Dispose(); continue; }
                        g.InstallHook();
                        return g;
                    }
                    catch (Exception ex) { why = "couldn't hook Warcraft II: " + ex.Message; g.Dispose(); }
                }
            if (why.Length == 0) why = "Warcraft II isn't running";
            return null;
        }

        private bool Recognised()
        {
            if (!Mem.TryRead(FUnitCreate, UnitCreateStart.Length, out var code)) return false;
            if (!code.SequenceEqual(UnitCreateStart)) return false;
            return Mem.TryRead(HookCall, 1, out var op) && op[0] == 0xE8;
        }

        public bool HasExited => Mem.HasExited;

        // -----------------------------------------------------------------
        //  The hook
        // -----------------------------------------------------------------

        private void InstallHook()
        {
            var rel = BitConverter.ToInt32(Mem.Read(HookCall + 1, 4), 0);
            var target = (uint)(HookCall + 5 + rel);

            // Ours already (Game Hunter was restarted with the game still open)?
            if (target != HookTarget && Mem.TryRead(target + OffMagic, 12, out var mv) &&
                BitConverter.ToUInt32(mv, 0) == Magic)
            {
                if (BitConverter.ToUInt32(mv, 4) == StubVersion)
                {
                    _block = target;      // the same block: start it clean
                    Mem.Write(_block + OffSlots, new byte[SlotCount * SlotSize]);
                    Mem.W32(_block + OffBuildMask, 0);
                    StayAwake();
                    return;
                }
                // An older copy of ours: replace it, carrying on into what it carried on into.
                var chained = BitConverter.ToUInt32(mv, 8);
                target = chained != 0 ? chained : HookTarget;
            }

            _block = Mem.Alloc(BlockSize);
            // Anything else already hooked here (another plugin) keeps running after us.
            Mem.Write(_block + OffStub, MainStub(_block, target));
            Mem.Write(_block + OffTrainCave, MaskCave(_block + OffTrainCave, _block, 0x40E208, 0x40E21B,
                new byte[] { 0x89, 0xCA }, 0x40E21C));                                   // progress = total
            Mem.Write(_block + OffBuildCave, MaskCave(_block + OffBuildCave, _block, 0x45274C, 0x452756,
                BuildInstant(_block + OffBuildCave + 0x20), 0x452774));                                             // full HP, counter = 0x7FF0
            Mem.Write(_block + OffFocusCave, FocusCave(_block + OffFocusCave));
            Mem.Write(_block + OffNoClip, new byte[] { 0x33, 0xC0, 0x40, 0xC2, 0x04, 0x00 });   // xor eax,eax / inc eax / ret 4
            Mem.W32(_block + OffMagic, Magic);
            Mem.W32(_block + OffVersion, StubVersion);
            Mem.W32(_block + OffChain, target);

            Mem.Frozen(() =>
            {
                Mem.Patch(HookCall + 1, BitConverter.GetBytes((int)(_block + OffStub - (HookCall + 5))));
                Detour(TrainCheck, TrainCheckBytes, _block + OffTrainCave);
                Detour(BuildCheck, BuildCheckBytes, _block + OffBuildCave);
                Detour(FocusCheck, FocusCheckBytes, _block + OffFocusCave);
            });
            StayAwake();
        }

        // ecx = 1 (active), then what the two moved instructions did, then back after them.
        private static byte[] FocusCave(uint at)
        {
            var b = new List<byte> { 0xB9, 1, 0, 0, 0, 0x33, 0xC0, 0x89, 0x0D };
            b.AddRange(Le(AAppActive));
            b.Add(0xE9); b.AddRange(Rel(at + (uint)b.Count - 1, FocusCheck + (uint)FocusCheckBytes.Length));
            return b.ToArray();
        }

        /// <summary>
        /// Keep the game going and the mouse free: say "active" now (it may already have been
        /// told otherwise), and stop the DirectX wrapper holding the cursor inside the window, by
        /// pointing its ClipCursor import at "return TRUE". The tester and the rest of the desktop
        /// can then be clicked without alt-tabbing out of the game.
        /// </summary>
        private void StayAwake()
        {
            Mem.W32(AAppActive, 1);
            foreach (var dll in new[] { "xdraw.dll", "ddraw.dll" })
            {
                var mod = Mem.ModuleBase(dll);
                if (mod == null) continue;
                var slot = Mem.ImportSlot(mod.Value, "USER32.dll", "ClipCursor");
                if (slot != null) Mem.Patch(slot.Value, Le(_block + OffNoClip));
            }
            ClipCursor(IntPtr.Zero);   // let go of the clip it already made
        }

        [System.Runtime.InteropServices.DllImport("user32.dll")]
        private static extern bool ClipCursor(IntPtr rect);

        /// <summary>The game's window (0 before it has one).</summary>
        public IntPtr Window => Remaster ? IntPtr.Zero : new IntPtr(Mem.U32(AGameHwnd));

        /// <summary>
        /// Finishing a building outright, the way the game would have got there: HP to the
        /// type's maximum (construction raises HP as it goes, so finishing early would leave
        /// it burning), the "still a foundation" flag cleared with the call the game makes
        /// when it clears it halfway up (the sprite moves on), then the counter jumped past
        /// any build time. <paramref name="at"/> is where this code will sit (for the call).
        /// </summary>
        private static byte[] BuildInstant(uint at)
        {
            var b = new List<byte>();
            b.AddRange(new byte[] { 0x0F, 0xB6, 0x46, 0x27 });                           // movzx eax, byte [esi+0x27] (type)
            b.AddRange(new byte[] { 0x66, 0x8B, 0x04, 0x45 }); b.AddRange(Le(ATypeMaxHp)); // mov ax, [eax*2 + maxHp]
            b.AddRange(new byte[] { 0x66, 0x89, 0x46, 0x22 });                           // mov [esi+0x22], ax
            b.AddRange(new byte[] { 0x66, 0xF7, 0x46, 0x1E, 0x00, 0x01 });               // test word [esi+0x1E], 0x100
            b.AddRange(new byte[] { 0x74, 0x0F });                                       // jz SKIP
            b.AddRange(new byte[] { 0x66, 0x81, 0x66, 0x1E, 0xFF, 0xFE });               // and word [esi+0x1E], 0xFEFF
            b.Add(0x56);                                                                 // push esi
            b.Add(0xE8); b.AddRange(Rel(at + (uint)b.Count - 1, 0x423AB0));             // call 0x423AB0
            b.AddRange(new byte[] { 0x83, 0xC4, 0x04 });                                 // add esp, 4
            b.AddRange(new byte[] { 0x66, 0xC7, 0x86, 0x84, 0, 0, 0, 0xF0, 0x7F });      // SKIP: mov word [esi+0x84], 0x7FF0
            return b.ToArray();
        }

        /// <summary>Send a 9-byte check off to a cave of ours: a jump, then four NOPs.</summary>
        private void Detour(uint at, byte[] original, uint cave)
        {
            var check = Mem.Read(at, original.Length);
            if (!check.SequenceEqual(original) && check[0] != 0xE9) return;   // someone else changed it: leave it be
            var jmp = new byte[original.Length];
            jmp[0] = 0xE9;
            BitConverter.GetBytes((int)(cave - (at + 5))).CopyTo(jmp, 1);
            for (int i = 5; i < jmp.Length; i++) jmp[i] = 0x90;
            Mem.Patch(at, jmp);
        }

        private static byte[] Le(uint v) => BitConverter.GetBytes(v);
        private static byte[] Rel(uint from, uint to) => BitConverter.GetBytes((int)(to - (from + 5)));

        /// <summary>
        /// Once a pass of the main loop: count the pass, make every call waiting in a mailbox
        /// (state 1: function, argument count, up to eight arguments) and mark it done (state 2)
        /// with what it returned, then carry on into what was called here before.
        /// </summary>
        private static byte[] MainStub(uint block, uint chainTo)
        {
            var b = new List<byte>();
            b.AddRange(new byte[] { 0x60, 0x9C });                                  // pushad; pushfd
            b.AddRange(new byte[] { 0xFF, 0x05 }); b.AddRange(Le(block + OffHeartbeat));   // inc [heartbeat]
            b.Add(0xBE); b.AddRange(Le(block + OffSlots));                            // mov esi, slots
            b.AddRange(new byte[] { 0xBB, SlotCount, 0, 0, 0 });                       // mov ebx, count
            b.AddRange(new byte[]
            {
                0x83, 0x3E, 0x01,             // L:  cmp dword [esi], 1
                0x75, 0x1E,                   //     jne NEXT
                0x89, 0xE5,                   //     mov ebp, esp
                0x8B, 0x4E, 0x08,             //     mov ecx, [esi+8]
                0x85, 0xC9,                   // PL: test ecx, ecx
                0x74, 0x07,                   //     jz DC
                0x49,                         //     dec ecx
                0xFF, 0x74, 0x8E, 0x0C,       //     push [esi+ecx*4+0xC]
                0xEB, 0xF5,                   //     jmp PL
                0xFF, 0x56, 0x04,             // DC: call [esi+4]
                0x89, 0xEC,                   //     mov esp, ebp
                0x89, 0x46, 0x2C,             //     mov [esi+0x2C], eax
                0xC7, 0x06, 0x02, 0, 0, 0,    //     mov dword [esi], 2
                0x83, 0xC6, SlotSize,         // NEXT: add esi, 48
                0x4B,                         //     dec ebx
                0x75, 0xD7,                   //     jnz L
                0x9D, 0x61,                   //     popfd; popad
            });
            var at = block + OffStub + (uint)b.Count;
            b.Add(0xE9); b.AddRange(Rel(at, chainTo));                                // jmp the original
            return b.ToArray();
        }

        /// <summary>
        /// The progress ticks ask "is the make-it-so cheat on?" and, if so, hurry things along —
        /// for every player at once. The cave asks one more thing: is the building's owner
        /// (unit in esi, owner at +0x2C) in our mask? Then <paramref name="instant"/> runs,
        /// which finishes it outright, and the tick carries on at <paramref name="after"/>.
        /// </summary>
        private static byte[] MaskCave(uint cave, uint block, uint fast, uint slow, byte[] instant, uint after)
        {
            var b = new List<byte>();
            b.AddRange(new byte[] { 0xF6, 0x05 }); b.AddRange(Le(ACheats)); b.Add(0x02);   // test byte [cheats], 2
            b.AddRange(new byte[] { 0x75, 0x12 });                                          // jnz FAST
            b.AddRange(new byte[] { 0x0F, 0xB6, 0x46, 0x2C });                              // movzx eax, byte [esi+0x2C]
            b.AddRange(new byte[] { 0x0F, 0xA3, 0x05 }); b.AddRange(Le(block + OffBuildMask)); // bt [mask], eax
            b.AddRange(new byte[] { 0x72, 0x0A });                                          // jc INSTANT
            b.Add(0xE9); b.AddRange(new byte[4]);                                           // jmp slow (as if no cheat)
            b.Add(0xE9); b.AddRange(new byte[4]);                                           // FAST: jmp fast (the cheat)
            b.AddRange(instant);                                                            // INSTANT: ...
            b.Add(0xE9); b.AddRange(new byte[4]);                                           // jmp after
            var a = b.ToArray();
            void Jmp(int at, uint to) => BitConverter.GetBytes((int)(to - (cave + (uint)at + 5))).CopyTo(a, at + 1);
            Jmp(0x16, slow);
            Jmp(0x1B, fast);
            Jmp(0x20 + instant.Length, after);
            return a;
        }

        /// <summary>Main-loop passes so far — it only moves while a game is being played.</summary>
        public uint Heartbeat => _block == 0 ? 0 : Mem.U32(_block + OffHeartbeat);

        /// <summary>Which players' buildings finish the moment they start (bit per player).</summary>
        public uint InstantBuildMask
        {
            get => Mem.U32(_block + OffBuildMask);
            set => Mem.W32(_block + OffBuildMask, value);
        }

        /// <summary>A spare corner of our block, for arrays a call needs (a selection).</summary>
        public uint Scratch => _block + OffScratch;

        /// <summary>Where our block sits in the game, for checking it by hand.</summary>
        public uint Block => _block;

        /// <summary>
        /// Run game functions on the game's thread, all in the same pass of its loop, and
        /// wait for them. Null where a call didn't happen in time (the game is paused in a
        /// menu, or not in a game at all).
        /// </summary>
        public uint?[] Call(IReadOnlyList<(uint Fn, uint[] Args)> calls, int timeoutMs = 2000)
        {
            var results = new uint?[calls.Count];
            lock (_callGate)
            {
                for (int start = 0; start < calls.Count; start += SlotCount)
                {
                    var n = Math.Min(SlotCount, calls.Count - start);
                    for (int i = 0; i < n; i++)
                    {
                        var (fn, args) = calls[start + i];
                        if (args.Length > 8) throw new ArgumentException("eight arguments at most");
                        var slot = new byte[SlotSize];
                        BitConverter.GetBytes(fn).CopyTo(slot, 4);
                        BitConverter.GetBytes((uint)args.Length).CopyTo(slot, 8);
                        for (int k = 0; k < args.Length; k++) BitConverter.GetBytes(args[k]).CopyTo(slot, 12 + 4 * k);
                        var at = _block + OffSlots + (uint)(i * SlotSize);
                        Mem.Write(at, slot);          // state 0 while it's filled in...
                    }
                    for (int i = 0; i < n; i++)       // ...then all go at once
                        Mem.W32(_block + OffSlots + (uint)(i * SlotSize), 1);

                    var sw = Stopwatch.StartNew();
                    var done = new bool[n];
                    while (sw.ElapsedMilliseconds < timeoutMs)
                    {
                        var all = Mem.Read(_block + OffSlots, n * SlotSize);
                        int left = 0;
                        for (int i = 0; i < n; i++)
                        {
                            if (done[i]) continue;
                            if (BitConverter.ToUInt32(all, i * SlotSize) == 2)
                            {
                                done[i] = true;
                                results[start + i] = BitConverter.ToUInt32(all, i * SlotSize + 44);
                            }
                            else left++;
                        }
                        if (left == 0) break;
                        Thread.Sleep(5);
                    }
                    // Whatever didn't run is withdrawn, so it can't go off later by surprise.
                    for (int i = 0; i < n; i++)
                    {
                        var at = _block + OffSlots + (uint)(i * SlotSize);
                        Mem.W32(at, 0);
                    }
                    if (done.Any(d => !d)) break;
                }
            }
            return results;
        }

        public uint? Call(uint fn, params uint[] args) => Call(new[] { (fn, args) })[0];

        // -----------------------------------------------------------------
        //  Reading the state
        // -----------------------------------------------------------------

        public byte LocalPlayer => Mem.U8(At.LocalPlayer);
        public bool Multiplayer => Mem.U8(At.Multiplayer) != 0;
        public uint Tick => Mem.U32(At.Tick);

        /// <summary>Every slot of the unit table that holds something, dead or alive.</summary>
        public List<War2Unit> Units()
        {
            var list = new List<War2Unit>();
            var basePtr = Mem.U32(At.Units);
            var count = Mem.U32(At.UnitCount);
            if (basePtr == 0 || count == 0 || count > 1600) return list;
            if (!Mem.TryRead(basePtr, (int)count * UnitStride, out var all)) return list;
            for (int i = 0; i < count; i++)
            {
                int o = i * UnitStride;
                var flags = BitConverter.ToUInt16(all, o + 0x1E);
                if ((flags & 1) != 0) continue;
                list.Add(new War2Unit((uint)(basePtr + o), BitConverter.ToUInt16(all, o + 0x18), BitConverter.ToUInt16(all, o + 0x1A),
                                      flags, BitConverter.ToUInt16(all, o + 0x22), all[o + 0x27], all[o + 0x2C],
                                      BitConverter.ToUInt16(all, o + 0x46)));
            }
            return list;
        }

        public byte[] Controllers() => Mem.Read(At.Ctrl, 16);
        public byte Race(int player) => Mem.U8(At.Race + (uint)player);

        /// <summary>The computer players still in the game: the "enemy" of every effect.</summary>
        public List<int> Enemies(List<War2Unit>? units = null)
        {
            var ctrl = Controllers();
            var local = LocalPlayer;
            units ??= Units();
            var alive = units.Where(u => u.Alive).Select(u => (int)u.Owner).ToHashSet();
            var list = new List<int>();
            for (int p = 0; p < 8; p++)
                if (p != local && ctrl[p] == 1 && alive.Contains(p)) list.Add(p);
            return list;
        }

        public uint Resource(uint table, int player) => Mem.U32(table + 4 * (uint)player);
        public void SetResource(uint table, int player, uint value) => Mem.W32(table + 4 * (uint)player, value);

        public void Dispose()
        {
            try
            {
                if (_block != 0 && !Mem.HasExited) InstantBuildMask = 0;
                if (_hooked && !Mem.HasExited) UnhookRemaster();
            }
            catch { }
            Mem.Dispose();
        }
    }
}
