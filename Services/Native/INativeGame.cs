using System;
using System.Collections.Generic;

namespace GameTracker.Services.Native
{
    /// <summary>
    /// One PC game Game Hunter has hooked by itself (no BizHawk). <see cref="NativeGameHost"/>
    /// runs every one the same way: it asks where the game is at, keeps its effects ticking,
    /// and hands it the "native" commands chat buys.
    /// </summary>
    public interface INativeGame : IDisposable
    {
        /// <summary>The game's name, as Tavern Control is told it (the pack's Match finds it).</summary>
        string Title { get; }

        /// <summary>Which build of it this is, sent as the rom id.</summary>
        string RomId { get; }

        bool HasExited { get; }

        /// <summary>
        /// Where the game is at, checked every 100 ms: <c>playing</c> is true only when chat's
        /// effects may go in right now. The two lines are what the windows show.
        /// </summary>
        (bool playing, string status, string hint) Look();

        /// <summary>Runs every 100 ms, after <see cref="Look"/>: timed effects, window care.</summary>
        void Upkeep(bool playing);

        IEnumerable<int> ActiveIds { get; }
        void Start(int id, double secs, string args);
        void Stop(int id);
        void StopAll();
    }

    /// <summary>A PC game Game Hunter knows how to find and hook.</summary>
    public sealed class NativeGameKind
    {
        /// <summary>Shown while it can't be hooked: "Warcraft II: why".</summary>
        public string Title { get; init; } = string.Empty;

        /// <summary>Cheap check, every few seconds: is the game running at all?</summary>
        public Func<bool> IsRunning { get; init; } = () => false;

        /// <summary>Hook it, or null with the reason why not.</summary>
        public Func<(INativeGame? game, string why)> Attach { get; init; } = () => (null, "not supported");

        /// <summary>What to tell the streamer when hooking fails.</summary>
        public string AttachHint { get; init; } = string.Empty;
    }
}
