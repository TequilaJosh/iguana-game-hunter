using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace GameTracker.Services.Native
{
    /// <summary>
    /// What chat can do to Warcraft II. One command from Tavern Control arrives as a handler
    /// name and its settings ("fx=res,kind=gold,side=enemy,amount=-10000"); instant ones happen
    /// there and then, timed ones are held by <see cref="Tick"/> (ten times a second) until
    /// they end, and are undone where there's something to undo.
    ///
    /// "player" is whoever is at this computer; "enemy" is every computer player still in
    /// the game (one of them at random where only one makes sense: who a unit goes to).
    /// </summary>
    public sealed class War2Effects : IDisposable
    {
        private readonly War2Game _g;
        private readonly Random _rng = new();

        public War2Effects(War2Game game) { _g = game; }

        private sealed class Running
        {
            public int Id;
            public string Fx = string.Empty;
            public Dictionary<string, string> Args = new();
            public DateTime Ends;
            public HashSet<uint> Touched = new();         // units we changed, to put back at the end
            public HashSet<uint> Known = new();           // chaos: units that were already there
            public uint[] OurSelection = Array.Empty<uint>();
            public MouseInverter? Mouse;
            public uint BuildMask;
            public DateTime Next;                         // the next time a stepped effect does its thing
            public uint SavedSpeed;                       // speed: what to put back
            public byte[]? SavedExpl, SavedVis;           // reveal: the player's own map, to put back
        }

        private readonly List<Running> _running = new();
        private readonly HashSet<uint> _spawned = new();  // units chat made, which chaos leaves alone

        /// <summary>The ids of timed effects still going.</summary>
        public IEnumerable<int> ActiveIds => _running.Select(r => r.Id).ToList();

        // ---- the lists units are drawn from

        private static readonly byte[] HumanUnits =
            { War2Game.Footman, War2Game.Footman, War2Game.Archer, War2Game.Archer, War2Game.Knight,
              War2Game.Ballista, War2Game.Mage, War2Game.Dwarves, War2Game.Peasant };
        private static readonly byte[] OrcUnits =
            { War2Game.Grunt, War2Game.Grunt, War2Game.Axethrower, War2Game.Axethrower, War2Game.Ogre,
              War2Game.Catapult, War2Game.DeathKnight, War2Game.Sappers, War2Game.Peon };

        // -----------------------------------------------------------------
        //  Starting one
        // -----------------------------------------------------------------

        /// <summary>
        /// Carry out one command. Throws with a reason chat can be told when it can't happen
        /// (nobody on that side, nowhere to put a unit, the game didn't take the call).
        /// </summary>
        public void Start(int id, double seconds, string args)
        {
            var a = Parse(args);
            var fx = Get(a, "fx");
            switch (fx)
            {
                case "res": Resources(a); return;
                case "spawn": Spawn(a); return;
                case "kill": Kill(a); return;
                case "defect": Defect(a); return;
                case "revolt": Revolt(a); return;
                case "swap": Swap(a); return;
                case "critters": Critters(a); return;
                case "bigdrop": BigDrop(a); return;
                case "demolish": Demolish(a); return;
                case "hp": SetHp(a); return;
                case "sheep": Sheep(a); return;
            }

            // Everything else is timed.
            if (seconds <= 0) seconds = 30;
            var r = new Running { Id = id, Fx = fx, Args = a, Ends = DateTime.UtcNow.AddSeconds(seconds) };

            // One of each kind at a time per side: a second buy restarts the clock rather than stacking.
            foreach (var old in _running.Where(o => o.Fx == fx && Get(o.Args, "side") == Get(a, "side")).ToList())
                End(old);

            switch (fx)
            {
                case "build":
                    r.BuildMask = SideMask(Get(a, "side", "player"));
                    if (r.BuildMask == 0) throw new InvalidOperationException("nobody on that side to build for");
                    break;
                case "chaos":
                    if (_g.Enemies().Count == 0) throw new InvalidOperationException("there's no enemy to swap with");
                    foreach (var u in _g.Units()) r.Known.Add(u.Addr);
                    break;
                case "invert_mouse":
                    r.Mouse = new MouseInverter(_g.Mem.Pid, Get(a, "x", "1") != "0", Get(a, "y", "1") != "0");
                    break;
                case "blind":
                    if (Get(a, "side", "player") == "enemy" && _g.Enemies().Count == 0)
                        throw new InvalidOperationException("there's no enemy to blind");
                    break;
                case "invincible":
                case "random_select":
                case "haste":
                case "bloodlust":
                case "drunk":
                case "tax":
                    break;
                case "firerain":
                    if (Players(Get(a, "side", "enemy")).Count == 0) throw new InvalidOperationException("nobody on that side to rain on");
                    break;
                case "speed":
                    r.SavedSpeed = _g.Mem.U32(_g.At.GameSpeed);
                    var enhanced = _g.Mem.U32(_g.At.Enhanced) != 0;
                    var fast = Get(a, "mode", "random") switch { "fast" => true, "slow" => false, _ => _rng.Next(2) == 0 };
                    r.Args["mode"] = fast ? "fast" : "slow";
                    _g.Mem.W32(_g.At.GameSpeed, fast ? (enhanced ? 8u : 7u) : (enhanced ? 0u : 1u));
                    break;
                case "reveal":
                {
                    var n = _g.Mem.U16(_g.At.MapSize);
                    if (n == 0 || n > 128) throw new InvalidOperationException("the map isn't loaded");
                    r.SavedExpl = _g.Mem.Read(_g.Mem.U32(_g.At.FogExplored), n * n);
                    r.SavedVis = _g.Mem.Read(_g.Mem.U32(_g.At.FogVisible), n * n);
                    break;
                }
                default:
                    throw new InvalidOperationException($"Warcraft II has no \"{fx}\" effect");
            }
            _running.Add(r);
            Hold(r);
        }

        /// <summary>Stop one timed effect early (Tavern Control's stop, or its time is up).</summary>
        public void Stop(int id)
        {
            foreach (var r in _running.Where(r => r.Id == id).ToList()) End(r);
        }

        public void StopAll()
        {
            foreach (var r in _running.ToList()) End(r);
        }

        /// <summary>Ten times a second: keep every timed effect held, and end the ones whose time is up.</summary>
        public void Tick()
        {
            foreach (var r in _running.ToList())
            {
                if (DateTime.UtcNow >= r.Ends) { End(r); continue; }
                try { Hold(r); } catch { /* a missed tick is caught up on the next */ }
            }
        }

        // -----------------------------------------------------------------
        //  Instant ones
        // -----------------------------------------------------------------

        private void Resources(Dictionary<string, string> a)
        {
            var table = Get(a, "kind") switch
            {
                "gold" => _g.At.Gold,
                "lumber" => _g.At.Lumber,
                "oil" => _g.At.Oil,
                var k => throw new InvalidOperationException($"no resource called \"{k}\""),
            };
            var amount = Int(a, "amount", 10000);
            var who = Players(Get(a, "side", "player"));
            if (who.Count == 0) throw new InvalidOperationException("nobody on that side");
            foreach (var p in who)
            {
                long now = _g.Resource(table, p);
                var next = (uint)Math.Clamp(now + amount, 0, 9_999_999);
                _g.SetResource(table, p, next);
            }
        }

        private void Spawn(Dictionary<string, string> a)
        {
            var side = Get(a, "side", "player");
            var count = Math.Clamp(Int(a, "count", 1), 1, 30);
            var kind = Get(a, "unit", "random");
            var units = _g.Units();
            var owners = Players(side, units);
            if (owners.Count == 0) throw new InvalidOperationException("nobody on that side");

            var calls = new List<(uint, uint[])>();
            for (int i = 0; i < count; i++)
            {
                var owner = owners[_rng.Next(owners.Count)];
                var orc = _g.Race(owner) == 1;
                byte type = kind switch
                {
                    "ranged" => orc ? War2Game.Axethrower : War2Game.Archer,
                    _ => (orc ? OrcUnits : HumanUnits)[_rng.Next(HumanUnits.Length)],
                };
                calls.Add((_g.At.FnUnitCreate, new uint[] { 0, 0, type, (uint)owner, _g.At.TypeSize + 4u * type }));
            }

            // "near a building": one building picked for the whole group, so they arrive together.
            foreach (var group in calls.GroupBy(c => c.Item2[3]))
            {
                var owner = (byte)group.Key;
                var homes = units.Where(u => u.Alive && u.Owner == owner && u.IsBuilding && u.Completed).ToList();
                if (homes.Count == 0) homes = units.Where(u => u.Alive && u.Owner == owner && !u.Inside).ToList();
                if (homes.Count == 0) throw new InvalidOperationException("there's nowhere on the map to put them");
                var at = homes[_rng.Next(homes.Count)];
                foreach (var c in group) { c.Item2[0] = at.TileX; c.Item2[1] = at.TileY; }
            }

            var made = _g.Call(calls);
            if (made.All(m => m is null)) throw new InvalidOperationException("the game didn't take it (paused?)");
            foreach (var m in made) if (m is > 0) _spawned.Add(m.Value);
            if (made.All(m => m is null or 0)) throw new InvalidOperationException("there was no room to put them");
        }

        // ---- one of theirs comes over (side=enemy, the default), or one of yours runs off (side=player)
        private void Defect(Dictionary<string, string> a)
        {
            var side = Get(a, "side", "enemy");
            var units = _g.Units();
            var from = Players(side, units).ToHashSet();
            var to = side == "player" ? _g.Enemies(units) : new List<int> { _g.LocalPlayer };
            if (to.Count == 0) throw new InvalidOperationException("there's nobody for them to go to");
            var pool = units.Where(u => u.Alive && !u.Inside && u.IsMobile && u.Type != War2Game.EyeOfKilrogg &&
                                        from.Contains(u.Owner)).ToList();
            if (pool.Count == 0) throw new InvalidOperationException("they have no units to send over");
            var count = Math.Clamp(Int(a, "count", 1), 1, 30);
            var calls = pool.OrderBy(_ => _rng.Next()).Take(count)
                            .Select(u => _g.Capture(u.Addr, (uint)to[_rng.Next(to.Count)])).ToList();
            if (_g.Call(calls).All(x => x is null)) throw new InvalidOperationException("the game didn't take it (paused?)");
        }

        // ---- the workers down tools and join the other side
        private void Revolt(Dictionary<string, string> a)
        {
            var side = Get(a, "side", "player");
            var units = _g.Units();
            var from = Players(side, units).ToHashSet();
            var to = side == "player" ? _g.Enemies(units) : new List<int> { _g.LocalPlayer };
            if (to.Count == 0) throw new InvalidOperationException("there's nobody for them to join");
            var pool = units.Where(u => u.Alive && !u.Inside && from.Contains(u.Owner) &&
                                        u.Type is War2Game.Peasant or War2Game.Peon).ToList();
            if (pool.Count == 0) throw new InvalidOperationException("no workers out to revolt (they may all be inside)");
            var count = Math.Clamp(Int(a, "count", 3), 1, 30);
            var calls = pool.OrderBy(_ => _rng.Next()).Take(count)
                            .Select(u => _g.Capture(u.Addr, (uint)to[_rng.Next(to.Count)])).ToList();
            if (_g.Call(calls).All(x => x is null)) throw new InvalidOperationException("the game didn't take it (paused?)");
        }

        // ---- the player and one enemy trade everything they have
        private void Swap(Dictionary<string, string> a)
        {
            var enemies = _g.Enemies();
            if (enemies.Count == 0) throw new InvalidOperationException("there's no enemy to swap with");
            int me = _g.LocalPlayer, them = enemies[_rng.Next(enemies.Count)];
            foreach (var t in new[] { _g.At.Gold, _g.At.Lumber, _g.At.Oil })
            {
                uint mine = _g.Resource(t, me), theirs = _g.Resource(t, them);
                _g.SetResource(t, me, theirs);
                _g.SetResource(t, them, mine);
            }
        }

        // ---- a flock of critters (sheep, pigs, seals: the map's own) all over a side's base
        private void Critters(Dictionary<string, string> a)
        {
            var units = _g.Units();
            var owners = Players(Get(a, "side", "player"), units).ToHashSet();
            var homes = units.Where(u => u.Alive && owners.Contains(u.Owner) && u.IsBuilding && u.Completed).ToList();
            if (homes.Count == 0) homes = units.Where(u => u.Alive && owners.Contains(u.Owner) && !u.Inside).ToList();
            if (homes.Count == 0) throw new InvalidOperationException("there's nowhere on the map to put them");
            var count = Math.Clamp(Int(a, "count", 20), 1, 40);
            var calls = new List<(uint, uint[])>();
            for (int i = 0; i < count; i++)
            {
                var at = homes[_rng.Next(homes.Count)];
                calls.Add((_g.At.FnUnitCreate, new uint[] { (uint)Math.Max(0, at.TileX + _rng.Next(-3, 4)), (uint)Math.Max(0, at.TileY + _rng.Next(-3, 4)),
                                                              War2Game.Critter, War2Game.Neutral, _g.At.TypeSize + 4u * War2Game.Critter }));
            }
            var made = _g.Call(calls);
            if (made.All(m => m is null or 0)) throw new InvalidOperationException("there was no room to put them");
        }

        // ---- a gryphon rider (human) or dragon (orc) lands right next to the other side's base
        private void BigDrop(Dictionary<string, string> a)
        {
            var side = Get(a, "side", "player");
            var units = _g.Units();
            var owners = Players(side, units);
            if (owners.Count == 0) throw new InvalidOperationException("nobody on that side");
            var owner = owners[_rng.Next(owners.Count)];
            var victims = (side == "player" ? _g.Enemies(units) : new List<int> { _g.LocalPlayer }).ToHashSet();
            var near = units.Where(u => u.Alive && victims.Contains(u.Owner) && u.IsBuilding && u.Completed).ToList();
            if (near.Count == 0) near = units.Where(u => u.Alive && victims.Contains(u.Owner) && !u.Inside).ToList();
            if (near.Count == 0) throw new InvalidOperationException("there's no base to land next to");
            var at = near[_rng.Next(near.Count)];
            var type = _g.Race(owner) == 1 ? War2Game.Dragon : War2Game.Gryphon;
            var count = Math.Clamp(Int(a, "count", 1), 1, 5);
            var calls = Enumerable.Range(0, count).Select(_ => (_g.At.FnUnitCreate,
                new uint[] { at.TileX, at.TileY, type, (uint)owner, _g.At.TypeSize + 4u * type })).ToList();
            var made = _g.Call(calls);
            foreach (var m in made) if (m is > 0) _spawned.Add(m.Value);
            if (made.All(m => m is null or 0)) throw new InvalidOperationException("there was no room to put it");
        }

        // ---- a random building falls down (never a town hall, unless that's all there is and all=1)
        private void Demolish(Dictionary<string, string> a)
        {
            var units = _g.Units();
            var owners = Players(Get(a, "side", "enemy"), units).ToHashSet();
            var pool = units.Where(u => u.Alive && owners.Contains(u.Owner) && u.IsBuilding &&
                                        u.Type is not (War2Game.GoldMine or War2Game.OilPatch) &&
                                        (Get(a, "all") == "1" || !War2Game.IsTownHall(u.Type))).ToList();
            if (pool.Count == 0) throw new InvalidOperationException("they have no building that can fall");
            var count = Math.Clamp(Int(a, "count", 1), 1, 10);
            var calls = pool.OrderBy(_ => _rng.Next()).Take(count).Select(u => (_g.At.FnUnitKill, new[] { u.Addr })).ToList();
            if (_g.Call(calls).All(x => x is null)) throw new InvalidOperationException("the game didn't take it (paused?)");
        }

        // ---- hp=full heals every unit on a side; hp=1 leaves them all on their last legs
        private void SetHp(Dictionary<string, string> a)
        {
            var owners = Players(Get(a, "side", "player")).ToHashSet();
            var full = Get(a, "hp", "full") == "full";
            int n = 0;
            foreach (var u in _g.Units())
            {
                if (!u.Alive || !u.IsMobile || !owners.Contains(u.Owner)) continue;
                var max = _g.Mem.U16(_g.At.TypeMaxHp + 2u * u.Type);
                _g.Mem.W16(u.Addr + 0x22, full ? max : (ushort)1);
                n++;
            }
            if (n == 0) throw new InvalidOperationException("they have no units");
        }

        // ---- Polymorph on a whole regiment: every unit of one kind a side has becomes a critter,
        // through the game's own "this type becomes that type" (it fixes hit points and sprites).
        private void Sheep(Dictionary<string, string> a)
        {
            var units = _g.Units();
            var owners = Players(Get(a, "side", "enemy"), units);
            var mobile = units.Where(u => u.Alive && u.IsMobile && owners.Contains(u.Owner) &&
                                          u.Type != War2Game.EyeOfKilrogg && u.Type < 26 /* land units, not ships or flyers */).ToList();
            if (mobile.Count == 0) throw new InvalidOperationException("they have no units to turn");
            // The kind they have most of: the biggest flock.
            var pick = mobile.GroupBy(u => (u.Owner, u.Type)).OrderByDescending(g => g.Count()).First().Key;
            var before = mobile.Where(u => u.Owner == pick.Owner && u.Type == pick.Type).Select(u => u.Addr).ToList();
            var done = _g.Call(_g.At.FnConvertType, pick.Owner, pick.Type, War2Game.Critter, 0);
            if (done is null) throw new InvalidOperationException("the game didn't take it (paused?)");
            // The conversion keeps whatever the unit was doing. A worker on its way back with gold
            // would go on to "drop off cargo" as a critter, and the game stops with "order:1 57 a8".
            // So: no cargo, nothing half done, and the order a critter really has.
            foreach (var addr in before)
            {
                _g.Mem.W16(addr + 0x1E, (ushort)(_g.Mem.U16(addr + 0x1E) & ~0x28));
                _g.Mem.W8(addr + 0x74, 0);
                _g.Mem.W8(addr + 0x75, 0);
                _g.Mem.W8(addr + 0x2E, 2);
            }
            // Polymorphed critters belong to nobody, so they don't count as the side's army any more.
            var calls = new List<(uint, uint[])>();
            foreach (var addr in before)
            {
                calls.Add(_g.Capture(addr, War2Game.Neutral));
                calls.Add((_g.At.FnSetOrder, new uint[] { addr, 2 }));
            }
            _g.Call(calls);
        }

        private void Kill(Dictionary<string, string> a)
        {
            var count = Math.Clamp(Int(a, "count", 1), 1, 30);
            var units = _g.Units();
            var owners = Players(Get(a, "side", "enemy"), units).ToHashSet();
            var pool = units.Where(u => u.Alive && !u.Inside && u.IsMobile && owners.Contains(u.Owner)).ToList();
            if (pool.Count == 0) throw new InvalidOperationException("they have no units left to lose");
            var victims = pool.OrderBy(_ => _rng.Next()).Take(count).ToList();
            var done = _g.Call(victims.Select(v => (_g.At.FnUnitKill, new[] { v.Addr })).ToList());
            if (done.All(d => d is null)) throw new InvalidOperationException("the game didn't take it (paused?)");
        }

        // -----------------------------------------------------------------
        //  Timed ones: what each does every tick, and how it ends
        // -----------------------------------------------------------------

        private void Hold(Running r)
        {
            switch (r.Fx)
            {
                case "build":
                    _g.InstantBuildMask = _running.Where(x => x.Fx == "build").Aggregate(0u, (m, x) => m | x.BuildMask);
                    break;
                case "chaos": HoldChaos(r); break;
                case "blind": HoldBlind(r); break;
                case "invincible": HoldInvincible(r); break;
                case "random_select": HoldRandomSelect(r); break;
                case "haste": HoldTimer(r, 0x4A, 600); break;       // > 0 haste (< 0 would be slow)
                case "bloodlust": HoldTimer(r, 0x48, 600); break;
                case "drunk": HoldDrunk(r); break;
                case "tax": HoldTax(r); break;
                case "firerain": HoldFireRain(r); break;
                case "reveal": HoldReveal(r); break;
                case "speed":   // the game puts its own speed back if the menu is opened; ours wins again
                    var enh = _g.Mem.U32(_g.At.Enhanced) != 0;
                    var want = Get(r.Args, "mode") == "fast" ? (enh ? 8u : 7u) : (enh ? 0u : 1u);
                    if (_g.Mem.U32(_g.At.GameSpeed) != want) _g.Mem.W32(_g.At.GameSpeed, want);
                    break;
            }
        }

        private void End(Running r)
        {
            _running.Remove(r);
            // The Remaster's match is over: its units and map are gone, so only the mouse and the speed go back.
            if (_g.Remaster && !_g.HasExited && r.Fx is not ("speed" or "invert_mouse") && !_g.SinglePlayerMatch) return;
            try
            {
                switch (r.Fx)
                {
                    case "build":
                        _g.InstantBuildMask = _running.Where(x => x.Fx == "build").Aggregate(0u, (m, x) => m | x.BuildMask);
                        break;
                    case "invincible":
                        // Their armour comes off; anything we didn't give it keeps its own.
                        foreach (var u in _g.Units().Where(u => r.Touched.Contains(u.Addr) && u.Alive))
                            _g.Mem.W16(u.Addr + 0x46, 0);
                        break;
                    case "invert_mouse":
                        r.Mouse?.Dispose();
                        break;
                    case "haste":
                    case "bloodlust":
                        var off = r.Fx == "haste" ? 0x4Au : 0x48u;
                        foreach (var u in _g.Units().Where(u => r.Touched.Contains(u.Addr) && u.Alive))
                            _g.Mem.W16(u.Addr + off, 0);
                        break;
                    case "speed":
                        _g.Mem.W32(_g.At.GameSpeed, r.SavedSpeed);
                        break;
                    case "reveal":
                        EndReveal(r);
                        break;
                }
            }
            catch { /* the game may have closed */ }
        }

        // Every unit trained while it runs changes sides: the player's go to an enemy, the enemy's to the player.
        private void HoldChaos(Running r)
        {
            var units = _g.Units();
            var local = _g.LocalPlayer;
            var enemies = _g.Enemies(units);
            var calls = new List<(uint, uint[])>();
            foreach (var u in units)
            {
                if (!r.Known.Add(u.Addr)) continue;   // seen before: not new
                if (!u.Alive || !u.IsMobile || u.Type == War2Game.EyeOfKilrogg || _spawned.Contains(u.Addr)) continue;
                if (u.Owner == local && enemies.Count > 0)
                    calls.Add(_g.Capture(u.Addr, (uint)enemies[_rng.Next(enemies.Count)]));
                else if (enemies.Contains(u.Owner))
                    calls.Add(_g.Capture(u.Addr, (uint)local));
            }
            // Slots that were freed may be filled again by the next unit, which is new.
            var alive = units.Select(u => u.Addr).ToHashSet();
            r.Known.RemoveWhere(a => !alive.Contains(a));
            if (calls.Count > 0) _g.Call(calls);
        }

        // Fog: 0 is clear, 16 is never seen. The seen mask has a player's bit clear where they see now.
        private void HoldBlind(Running r)
        {
            var n = _g.Mem.U16(_g.At.MapSize);
            if (n == 0 || n > 128) return;
            var cells = n * n;
            var seenAt = _g.Mem.U32(_g.At.FogSeen);
            var seen = _g.Mem.Read(seenAt, cells);

            if (Get(r.Args, "side", "player") == "enemy")
            {
                // Their eyes shut: every cell marked as unseen by them. The game opens the ones
                // their units look at again each turn, and we shut them again.
                var mask = (byte)SideMask("enemy");
                for (int i = 0; i < cells; i++) seen[i] |= mask;
                _g.Mem.Write(seenAt, seen);
                return;
            }

            // The player's map goes black again everywhere their units can't see right now.
            var bit = (byte)(1 << _g.LocalPlayer);
            uint visAt = _g.Mem.U32(_g.At.FogVisible), explAt = _g.Mem.U32(_g.At.FogExplored);
            var vis = _g.Mem.Read(visAt, cells);
            var expl = _g.Mem.Read(explAt, cells);
            bool changed = false;
            for (int i = 0; i < cells; i++)
            {
                if ((seen[i] & bit) == 0) continue;   // in sight
                if (expl[i] != 16 || vis[i] != 16) { expl[i] = 16; vis[i] = 16; changed = true; }
            }
            if (!changed) return;
            _g.Mem.Write(explAt, expl);
            _g.Mem.Write(visAt, vis);
            RedrawMap();
        }

        // The game skips damage to a unit with Unholy Armour on it (unit +0x46, ticks left). Kept topped up.
        private void HoldInvincible(Running r)
        {
            var owners = Players(Get(r.Args, "side", "player")).ToHashSet();
            foreach (var u in _g.Units())
            {
                if (!u.Alive || !u.IsMobile || !owners.Contains(u.Owner)) continue;
                if (u.Shield < 100) _g.Mem.W16(u.Addr + 0x46, 400);
                r.Touched.Add(u.Addr);
            }
        }

        // Whatever the player picks, they get one of their own units at random instead. Done the
        // way the game puts back a saved selection: the panel's list, the select command, a redraw.
        private void HoldRandomSelect(Running r)
        {
            var local = _g.LocalPlayer;
            int slots = _g.At.SelectedSlots;
            var raw = _g.Mem.Read(_g.At.LocalSelected, slots * 4);
            var sel = Enumerable.Range(0, slots).Select(i => BitConverter.ToUInt32(raw, i * 4)).Where(p => p != 0).ToArray();
            if (sel.Length == 0 || sel.SequenceEqual(r.OurSelection)) return;

            var own = _g.Units().Where(u => u.Alive && u.Owner == local).ToList();
            var mine = own.Where(u => !u.Inside && (u.IsMobile || u.IsBuilding)).Select(u => u.Addr).ToList();
            if (mine.Count == 0) return;
            uint pick;
            do pick = mine[_rng.Next(mine.Count)]; while (mine.Count > 1 && sel.Length == 1 && pick == sel[0]);

            // The green box is a bit on each unit (+0x1F, 0x20): off on what they picked, on for ours.
            foreach (var u in own.Where(u => u.Addr != pick && (u.Flags & 0x2000) != 0))
                _g.Mem.W8(u.Addr + 0x1F, (byte)(_g.Mem.U8(u.Addr + 0x1F) & ~0x20));
            _g.Mem.W8(pick + 0x1F, (byte)(_g.Mem.U8(pick + 0x1F) | 0x20));

            var list = new byte[slots * 4];
            BitConverter.GetBytes(pick).CopyTo(list, 0);
            _g.Mem.Write(_g.At.LocalSelected, list);
            var done = _g.Call(new List<(uint, uint[])>
            {
                (_g.At.FnSelect, new uint[] { 1, _g.At.LocalSelected }),
                (_g.At.FnStatusRedraw, Array.Empty<uint>()),
            });
            RedrawMap();   // buildings are kept drawn, boxes and all
            if (done[0] != null) r.OurSelection = new[] { pick };
        }

        // ---- spell timers on every unit of a side (haste +0x4A, bloodlust +0x48), like the armour
        private void HoldTimer(Running r, uint off, ushort ticks)
        {
            var owners = Players(Get(r.Args, "side", "player")).ToHashSet();
            foreach (var u in _g.Units())
            {
                if (!u.Alive || !u.IsMobile || !owners.Contains(u.Owner)) continue;
                if ((short)_g.Mem.U16(u.Addr + off) < 100) _g.Mem.W16(u.Addr + off, ticks);
                r.Touched.Add(u.Addr);
            }
        }

        // ---- the camera lurches somewhere new every few seconds
        private void HoldDrunk(Running r)
        {
            if (DateTime.UtcNow < r.Next) return;
            r.Next = DateTime.UtcNow.AddSeconds(Math.Max(1, Int(r.Args, "every", 3)));
            var n = _g.Mem.U16(_g.At.MapSize);
            if (n == 0) return;
            // Somewhere the player has units now and then, so it isn't always black fog.
            var mine = _g.Units().Where(u => u.Alive && u.Owner == _g.LocalPlayer && !u.Inside).ToList();
            int x, y;
            if (mine.Count > 0 && _rng.Next(3) == 0) { var u = mine[_rng.Next(mine.Count)]; x = u.TileX - 7; y = u.TileY - 5; }
            else { x = _rng.Next(n); y = _rng.Next(n); }
            _g.Call(_g.At.FnSetCamera, (uint)Math.Max(0, x), (uint)Math.Max(0, y));   // it clamps to the map itself
        }

        // ---- the taxman: gold off every few seconds
        private void HoldTax(Running r)
        {
            if (DateTime.UtcNow < r.Next) return;
            if (r.Next == default) { r.Next = DateTime.UtcNow.AddSeconds(Int(r.Args, "every", 10)); return; }   // first bill after one wait
            r.Next = DateTime.UtcNow.AddSeconds(Math.Max(1, Int(r.Args, "every", 10)));
            var amount = Int(r.Args, "amount", 500);
            foreach (var p in Players(Get(r.Args, "side", "player")))
                _g.SetResource(_g.At.Gold, p, (uint)Math.Max(0, (long)_g.Resource(_g.At.Gold, p) - amount));
        }

        // ---- fire from the sky: blasts on a side's units, with the game's own damage
        private void HoldFireRain(Running r)
        {
            if (DateTime.UtcNow < r.Next) return;
            r.Next = DateTime.UtcNow.AddSeconds(1);
            var units = _g.Units();
            var targets = Players(Get(r.Args, "side", "enemy"), units).ToHashSet();
            var pool = units.Where(u => u.Alive && !u.Inside && targets.Contains(u.Owner) &&
                                        (u.IsMobile || (u.IsBuilding && u.Completed))).ToList();
            if (pool.Count == 0) return;
            // Damage needs someone to have dealt it (for the kill count): anyone not on the side hit.
            var blamed = units.FirstOrDefault(u => u.Alive && !targets.Contains(u.Owner) && u.Owner != War2Game.Neutral &&
                                                   (u.IsMobile || u.IsBuilding));
            var dmg = (uint)Math.Clamp(Int(r.Args, "damage", 30), 1, 255);
            var calls = new List<(uint, uint[])>();
            for (int i = 0; i < Math.Clamp(Int(r.Args, "strikes", 3), 1, 8); i++)
            {
                var at = pool[_rng.Next(pool.Count)];
                calls.Add((_g.At.FnBulletCreate, new uint[] { at.TileX * 32u + 16, at.TileY * 32u + 16, 23 }));
                if (blamed.Addr == 0) continue;
                foreach (var v in pool.Where(v => Math.Abs(v.TileX - at.TileX) <= 1 && Math.Abs(v.TileY - at.TileY) <= 1))
                    calls.Add((_g.At.FnDamage, new[] { blamed.Addr, v.Addr, dmg }));
            }
            _g.Call(calls);
        }

        // ---- the whole map in view: fog cleared and the player's bit off the "can't see" mask
        private void HoldReveal(Running r)
        {
            var n = _g.Mem.U16(_g.At.MapSize);
            if (n == 0 || n > 128) return;
            var cells = n * n;
            var bit = (byte)(1 << _g.LocalPlayer);
            uint visAt = _g.Mem.U32(_g.At.FogVisible), explAt = _g.Mem.U32(_g.At.FogExplored), seenAt = _g.Mem.U32(_g.At.FogSeen);
            var seen = _g.Mem.Read(seenAt, cells);
            bool any = false;
            for (int i = 0; i < cells; i++) if ((seen[i] & bit) != 0) { seen[i] = (byte)(seen[i] & ~bit); any = true; }
            if (any) _g.Mem.Write(seenAt, seen);
            var vis = _g.Mem.Read(visAt, cells);
            if (vis.Any(v => v != 0))
            {
                _g.Mem.Write(visAt, new byte[cells]);
                _g.Mem.Write(explAt, new byte[cells]);
                RedrawMap();
            }
        }

        // What they had explored comes back (the bits they really saw since stay seen: the game
        // marks those again as their units look about).
        private void EndReveal(Running r)
        {
            var n = _g.Mem.U16(_g.At.MapSize);
            if (r.SavedExpl == null || r.SavedVis == null || n * n != r.SavedExpl.Length) return;
            _g.Mem.Write(_g.Mem.U32(_g.At.FogExplored), r.SavedExpl);
            _g.Mem.Write(_g.Mem.U32(_g.At.FogVisible), r.SavedVis);
            RedrawMap();
        }

        /// <summary>
        /// The map view keeps its tiles drawn (fog, buildings and their selection boxes) and
        /// draws them again when the camera moves. Make it think it has, and put it where it is.
        /// </summary>
        private void RedrawMap()
        {
            if (_g.At.LastCameraX == 0) return;   // the Remaster draws the whole view every frame
            _g.Mem.W16(_g.At.LastCameraX, 0xFFFF);
            _g.Call(_g.At.FnSetCamera, _g.Mem.U16(_g.At.CameraX), _g.Mem.U16(_g.At.CameraY));
        }

        // -----------------------------------------------------------------
        //  Helpers
        // -----------------------------------------------------------------

        private List<int> Players(string side, List<War2Unit>? units = null) => side switch
        {
            "player" => new List<int> { _g.LocalPlayer },
            "enemy" => _g.Enemies(units),
            "both" => new List<int> { _g.LocalPlayer }.Concat(_g.Enemies(units)).ToList(),
            _ => throw new InvalidOperationException($"no side called \"{side}\""),
        };

        private uint SideMask(string side) => Players(side).Aggregate(0u, (m, p) => m | (1u << p));

        private static Dictionary<string, string> Parse(string args)
        {
            var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var pair in (args ?? string.Empty).Split(',', StringSplitOptions.RemoveEmptyEntries))
            {
                var eq = pair.IndexOf('=');
                if (eq > 0) map[pair[..eq].Trim()] = pair[(eq + 1)..].Trim().ToLowerInvariant();
            }
            return map;
        }

        private static string Get(Dictionary<string, string> a, string k, string def = "") =>
            a.TryGetValue(k, out var v) && v.Length > 0 ? v : def;

        private static int Int(Dictionary<string, string> a, string k, int def) =>
            int.TryParse(Get(a, k), NumberStyles.Integer, CultureInfo.InvariantCulture, out var v) ? v : def;

        public void Dispose() => StopAll();
    }
}
