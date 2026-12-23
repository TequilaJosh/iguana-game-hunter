namespace GameTracker.Services.Native
{
    /// <summary>
    /// Where one build of Warcraft II keeps the things the effects use. The GOG copy and the
    /// Remaster are the same game compiled twice: same units, same functions, other addresses.
    /// </summary>
    public sealed class War2Layout
    {
        // ---- globals
        public uint LocalPlayer { get; init; }
        public uint Gold { get; init; }
        public uint Lumber { get; init; }
        public uint Oil { get; init; }
        public uint Units { get; init; }
        public uint UnitCount { get; init; }
        public uint Ctrl { get; init; }
        public uint Race { get; init; }
        public uint FogVisible { get; init; }
        public uint FogExplored { get; init; }
        public uint FogSeen { get; init; }
        public uint MapSize { get; init; }
        public uint Tick { get; init; }
        public uint Multiplayer { get; init; }
        public uint LocalSelected { get; init; }
        /// <summary>How many units <see cref="LocalSelected"/> has room for.</summary>
        public int SelectedSlots { get; init; } = 9;
        public uint TypeSize { get; init; }
        public uint TypeMaxHp { get; init; }
        public uint GameSpeed { get; init; }
        public uint Enhanced { get; init; }
        /// <summary>The view's place in tiles and where it was last drawn; 0 where the view is drawn afresh every frame.</summary>
        public uint CameraX { get; init; }
        public uint CameraY { get; init; }
        public uint LastCameraX { get; init; }

        // ---- functions
        public uint FnUnitCreate { get; init; }
        public uint FnUnitKill { get; init; }
        public uint FnCapture { get; init; }
        public uint FnSelect { get; init; }
        public uint FnConvertType { get; init; }
        public uint FnSetOrder { get; init; }
        public uint FnDamage { get; init; }
        public uint FnBulletCreate { get; init; }
        public uint FnStatusRedraw { get; init; }
        public uint FnSetCamera { get; init; }

        /// <summary>Battle.net Edition 2.02, the GOG copy (always loaded at the same place).</summary>
        public static readonly War2Layout Gog = new()
        {
            LocalPlayer = War2Game.ALocalPlayer, Gold = War2Game.AGold, Lumber = War2Game.ALumber, Oil = War2Game.AOil,
            Units = War2Game.AUnits, UnitCount = War2Game.AUnitCount, Ctrl = War2Game.ACtrl, Race = War2Game.ARace,
            FogVisible = War2Game.AFogVisible, FogExplored = War2Game.AFogExplored, FogSeen = War2Game.AFogSeen,
            MapSize = War2Game.AMapSize, Tick = War2Game.ATick, Multiplayer = War2Game.AMultiplayer,
            LocalSelected = War2Game.ALocalSelected, TypeSize = War2Game.ATypeSize, TypeMaxHp = War2Game.ATypeMaxHp,
            GameSpeed = War2Game.AGameSpeed, Enhanced = War2Game.AEnhanced,
            CameraX = War2Game.ACameraX, CameraY = War2Game.ACameraY, LastCameraX = War2Game.ALastCameraX,
            FnUnitCreate = War2Game.FUnitCreate, FnUnitKill = War2Game.FUnitKill, FnCapture = War2Game.FCapture,
            FnSelect = War2Game.FSelect, FnConvertType = War2Game.FConvertType, FnSetOrder = War2Game.FSetOrder,
            FnDamage = War2Game.FDamage, FnBulletCreate = War2Game.FBulletCreate,
            FnStatusRedraw = War2Game.FStatusRedraw, FnSetCamera = War2Game.FSetCamera,
        };

        /// <summary>
        /// The Remaster (exe built with time stamp <see cref="War2Game.RemasterStamp"/>). Windows
        /// loads it somewhere new each time, so everything moves by <paramref name="d"/>.
        /// </summary>
        public static War2Layout Remaster(uint d) => new()
        {
            LocalPlayer = d + 0x918CCD, Gold = d + 0x919128, Lumber = d + 0x9190E8, Oil = d + 0x919168,
            Units = d + 0x91C704, UnitCount = d + 0x91BFB8, Ctrl = d + 0x918CAC, Race = d + 0x9191B0,
            FogVisible = d + 0x91AD5C, FogExplored = d + 0x91AD60, FogSeen = d + 0x91AD64,
            MapSize = d + 0x918D10, Tick = d + 0x919824, Multiplayer = d + 0x922F5B,
            LocalSelected = d + 0x933F98, SelectedSlots = 12, TypeSize = d + 0x917AD0, TypeMaxHp = d + 0x9177C0,
            GameSpeed = d + 0x964CA8, Enhanced = d + 0x91C178,
            FnUnitCreate = d + 0x4EE3E0, FnUnitKill = d + 0x4EE7C0, FnCapture = d + 0x4ED5F0,
            FnSelect = d + 0x4F28E0, FnConvertType = d + 0x4EDE90, FnSetOrder = d + 0x4EF4B0,
            FnDamage = d + 0x4BDC20, FnBulletCreate = d + 0x4AFA60,
            FnStatusRedraw = d + 0x4E7890, FnSetCamera = d + 0x4B0090,
        };
    }
}
