using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO.MemoryMappedFiles;
using System.Linq;
using System.Text;
using System.Threading;

namespace GameTracker.Services.Native
{
    /// <summary>
    /// Command &amp; Conquer Remastered (Red Alert and Tiberian Dawn). Nothing of the game's is
    /// touched from here: the effects live in the Tavern Control mod, which the streamer switches
    /// on in the game's own Mods menu. The app and the mod share one small block of memory: a
    /// command goes in, the game carries it out between two frames, and the answer comes back.
    /// The layout is TAVERN/TavernShared.h in the mod.
    /// </summary>
    public sealed class CncNative : INativeGame
    {
        private const string Block = "Local\\TavernControl.CnCRemastered";
        private const string ClientProcess = "ClientG";
        private const int Magic = 0x43435654;

        // Where each field is, in bytes.
        private const int AtMagic = 0, AtGame = 8, AtBeat = 16, AtState = 20, AtAppBeat = 24, AtCmdSeq = 28, AtCmdOp = 32,
                          AtCmdId = 36, AtCmdMs = 40, AtCmdArgs = 44, AtAckSeq = 300, AtAckOk = 304, AtAckText = 308,
                          AtActiveCount = 436, AtActiveIds = 440;
        private const int OpNothing = 0, OpStart = 1, OpStop = 2, OpStopAll = 3;

        public static readonly NativeGameKind Kind = new()
        {
            Title = "Command & Conquer",
            IsRunning = () => IsCnc(),
            Attach = () =>
            {
                var p = Process.GetProcessesByName(ClientProcess).FirstOrDefault();
                return p == null ? (null, "it isn't running") : (new CncNative(p), string.Empty);
            },
            AttachHint = "Start it again and it's picked up by itself.",
        };

        private static bool IsCnc() => Process.GetProcessesByName(ClientProcess).Length > 0;

        private readonly Process _client;
        private readonly MemoryMappedFile _map;
        private readonly MemoryMappedViewAccessor _m;
        private readonly List<int> _stopLater = new();
        private bool _playing, _justLeft, _stopAllLater;
        private MouseInverter? _mouse;
        private int _mouseId;
        private DateTime _mouseEnds;

        private CncNative(Process client)
        {
            _client = client;
            _map = MemoryMappedFile.CreateOrOpen(Block, 4096);
            _m = _map.CreateViewAccessor(0, 4096);
        }

        private bool ModSeen => _m.ReadInt32(AtMagic) == Magic;

        /// <summary>The mod stamps every frame, so an old stamp is the menus, or a paused game.</summary>
        private bool Fresh => ModSeen && unchecked((uint)(Environment.TickCount - _m.ReadInt32(AtBeat))) < 1500;

        public string Title => !ModSeen ? "Command & Conquer"
                             : _m.ReadInt32(AtGame) == 1 ? "Command & Conquer: Tiberian Dawn" : "Command & Conquer: Red Alert";
        public string RomId => "cncremastered";
        public bool HasExited { get { try { return _client.HasExited; } catch { return true; } } }

        public (bool playing, string status, string hint) Look()
        {
            bool fresh = Fresh, alone = _m.ReadInt32(AtState) == 1;
            bool playing = fresh && alone;
            _justLeft = _playing && !playing;
            _playing = playing;

            if (playing) return (true, Title + ": in a game", "Effects are live.");
            if (fresh) return (false, Title + ": multiplayer (effects off)", "Effects stay off when other people are playing.");
            if (ModSeen) return (false, Title + ": in the menus, or paused", "Play a mission or skirmish and the effects go live.");
            if (CncMod.Check() == CncMod.State.Missing)
                return (false, Title + ": the Tavern Control mod isn't installed",
                        "Close the game, then press Install mod in the app's Tavern Control window, under Command & Conquer.");
            return (false, Title + ": waiting for the Tavern Control mod",
                    "In the game: Options, Mods, tick Tavern Control. Then start a new mission or skirmish (older saves don't have the mod in them).");
        }

        public void Upkeep(bool playing)
        {
            _m.Write(AtAppBeat, Environment.TickCount);   // the mod ends everything if this stops
            if (_mouse != null && (!playing || DateTime.UtcNow >= _mouseEnds)) EndMouse();
            if (!playing) return;
            if (_stopAllLater) { Send(OpStopAll, 0, 0, string.Empty); _stopAllLater = false; _stopLater.Clear(); }
            foreach (var id in _stopLater) Send(OpStop, id, 0, string.Empty);
            _stopLater.Clear();
        }

        public IEnumerable<int> ActiveIds
        {
            get
            {
                var ids = new List<int>();
                if (_mouse != null) ids.Add(_mouseId);
                if (!ModSeen) return ids;
                int n = Math.Clamp(_m.ReadInt32(AtActiveCount), 0, 16);
                for (int i = 0; i < n; i++) ids.Add(_m.ReadInt32(AtActiveIds + 4 * i));
                return ids;
            }
        }

        public void Start(int id, double secs, string args)
        {
            if (args.Split(',').Contains("fx=invert_mouse"))
            {
                EndMouse();
                _mouse = new MouseInverter(_client.Id);
                _mouseId = id;
                _mouseEnds = DateTime.UtcNow.AddSeconds(secs > 0 ? secs : 30);
                return;
            }
            var no = Send(OpStart, id, (int)(secs * 1000), args);
            if (no != null) throw new InvalidOperationException(no);
        }

        public void Stop(int id)
        {
            if (_mouse != null && id == _mouseId) { EndMouse(); return; }
            if (_playing) Send(OpStop, id, 0, string.Empty); else _stopLater.Add(id);
        }

        /// <summary>
        /// The host calls this the moment play stops, which for this game may only be a pause.
        /// What's running then stays put (the mod doesn't count paused time, and drops everything
        /// itself when another mission starts), so a pause doesn't eat something chat paid for.
        /// </summary>
        public void StopAll()
        {
            EndMouse();
            if (_justLeft) { _justLeft = false; return; }
            if (_playing) Send(OpStopAll, 0, 0, string.Empty); else _stopAllLater = true;
        }

        private void EndMouse() { _mouse?.Dispose(); _mouse = null; }

        /// <summary>One command to the mod, waiting for its answer. Null when it worked, else the reason why not.</summary>
        private string? Send(int op, int id, int ms, string args)
        {
            var text = new byte[256];
            var raw = Encoding.ASCII.GetBytes(args);
            if (raw.Length > 255) return "that command is too long";
            raw.CopyTo(text, 0);
            _m.Write(AtAppBeat, Environment.TickCount);
            _m.WriteArray(AtCmdArgs, text, 0, 256);
            _m.Write(AtCmdId, id);
            _m.Write(AtCmdMs, ms);
            _m.Write(AtCmdOp, op);
            Thread.MemoryBarrier();
            int seq = unchecked(_m.ReadInt32(AtCmdSeq) + 1);
            _m.Write(AtCmdSeq, seq);

            for (int i = 0; i < 100; i++)      // a frame is 15 to 70 ms, so this is normally the first few goes
            {
                Thread.Sleep(10);
                if (_m.ReadInt32(AtAckSeq) != seq) continue;
                if (_m.ReadInt32(AtAckOk) != 0) return null;
                var why = new byte[128];
                _m.ReadArray(AtAckText, why, 0, 128);
                var said = Encoding.ASCII.GetString(why).Split('\0')[0];
                return said.Length > 0 ? said : "the game turned it down";
            }
            _m.Write(AtCmdOp, OpNothing);      // paused as it went in: don't let it go off later
            return "the game is paused";
        }

        public void Dispose()
        {
            EndMouse();
            try { if (_playing && !HasExited) Send(OpStopAll, 0, 0, string.Empty); } catch { }
            _m.Dispose();
            _map.Dispose();
            _client.Dispose();
        }
    }
}
