using System.Collections.Generic;

namespace GameTracker.Models
{
    public static partial class GamePackCatalog
    {
        // -----------------------------------------------------------------
        //  Warcraft II: Battle.net Edition (PC, not BizHawk)
        // -----------------------------------------------------------------
        // Game Hunter hooks the game itself (Services/Native): every effect is a "native"
        // command carried out by War2Effects inside the game's process. Built against the
        // GOG 2.02 exe and tried in a single-player custom game. Effects stay off in
        // multiplayer, where changing one computer's game would split it from the others'.
        // The ids are names, not numbers, so adding one later never moves another's settings.
        private static GamePack Warcraft2()
        {
            GameMemoryEffect N(string id, string label, string native, double secs = 0, int countMax = 0,
                               bool enabled = true, string note = "") =>
                new()
                {
                    Id = "w2_" + id, Label = label, Native = native, Seconds = secs, CountMax = countMax,
                    Enabled = enabled, Note = note,
                };

            var pokes = new List<GameMemoryEffect>
            {
                // ---- resources (the counters are clamped between 0 and 9,999,999)
                N("gold_p", "Give 10000 gold", "fx=res,kind=gold,side=player,amount=10000"),
                N("lumber_p", "Give 10000 lumber", "fx=res,kind=lumber,side=player,amount=10000"),
                N("oil_p", "Give 10000 oil", "fx=res,kind=oil,side=player,amount=10000"),
                N("gold_e", "Give the enemy 10000 gold", "fx=res,kind=gold,side=enemy,amount=10000"),
                N("lumber_e", "Give the enemy 10000 lumber", "fx=res,kind=lumber,side=enemy,amount=10000"),
                N("oil_e", "Give the enemy 10000 oil", "fx=res,kind=oil,side=enemy,amount=10000"),
                N("tgold_p", "Take 10000 gold", "fx=res,kind=gold,side=player,amount=-10000"),
                N("tlumber_p", "Take 10000 lumber", "fx=res,kind=lumber,side=player,amount=-10000"),
                N("toil_p", "Take 10000 oil", "fx=res,kind=oil,side=player,amount=-10000"),
                N("tgold_e", "Take the enemy's gold (10000)", "fx=res,kind=gold,side=enemy,amount=-10000"),
                N("tlumber_e", "Take the enemy's lumber (10000)", "fx=res,kind=lumber,side=enemy,amount=-10000"),
                N("toil_e", "Take the enemy's oil (10000)", "fx=res,kind=oil,side=enemy,amount=-10000"),

                // ---- building and training finish the moment they start (and any under way, too)
                N("build_p", "Instant build", "fx=build,side=player", secs: 60),
                N("build_e", "Instant build for the enemy", "fx=build,side=enemy", secs: 60),
                N("build_b", "Instant build for everyone", "fx=build,side=both", secs: 60),

                // ---- units
                N("spawn_p", "Spawn units", "fx=spawn,side=player,unit=random", countMax: 10,
                  note: "A number after the command picks how many (up to 10); the price is that many times over."),
                N("spawn_e", "Spawn enemy units", "fx=spawn,side=enemy,unit=random", countMax: 10,
                  note: "A number after the command picks how many (up to 10); the price is that many times over."),
                N("kill_e", "Kill enemy units", "fx=kill,side=enemy", countMax: 10,
                  note: "A number after the command picks how many (up to 10)."),
                N("kill_p", "Kill your units", "fx=kill,side=player", countMax: 10, enabled: false,
                  note: "A number after the command picks how many (up to 10)."),
                N("ranged_p", "4 archers at a building", "fx=spawn,side=player,unit=ranged,count=4",
                  note: "Archers (or axethrowers for orcs) next to one of the player's buildings."),
                N("ranged_e", "4 enemy archers at their base", "fx=spawn,side=enemy,unit=ranged,count=4",
                  note: "Archers (or axethrowers for orcs) next to one of the enemy's buildings."),
                N("invuln_p", "Invincible units", "fx=invincible,side=player", secs: 60,
                  note: "The game's own Unholy Armor, held on every unit for a minute."),
                N("invuln_e", "Invincible enemy", "fx=invincible,side=enemy", secs: 60,
                  note: "The game's own Unholy Armor, held on every enemy unit for a minute."),

                // ---- chaos: everything trained or summoned goes to the other side
                N("chaos", "Chaos mode", "fx=chaos", secs: 300,
                  note: "Five minutes in which units you make go to the enemy and theirs come to you."),

                // ---- seeing
                N("blind_p", "Blind the player", "fx=blind,side=player", secs: 30,
                  note: "The map goes back to black except what units and buildings can see right now."),
                N("blind_e", "Blind the enemy", "fx=blind,side=enemy", secs: 30,
                  note: "Wipes what the enemy has seen. The computer player mostly ignores the fog, so this " +
                        "matters most against a human; against the computer it's for show."),

                // ---- the streamer's hands
                N("invert_mouse", "Invert the mouse", "fx=invert_mouse,x=1,y=1", secs: 20,
                  note: "Only while Warcraft II is the window in front. Moves the real cursor, so OBS shows it."),
                N("random_select", "Random selection", "fx=random_select", secs: 30,
                  note: "Whatever the streamer selects, they get one of their own units at random instead."),

                // ---- changing sides
                N("defect", "Defector", "fx=defect,side=enemy", countMax: 5,
                  note: "A random enemy unit comes over to the player. A number after the command: how many (up to 5)."),
                N("runaway", "Runaway", "fx=defect,side=player", countMax: 5,
                  note: "A random unit of the player's runs off to the enemy. A number after the command: how many (up to 5)."),
                N("revolt", "Peasant revolt", "fx=revolt,side=player,count=3", countMax: 10,
                  note: "The player's workers join the enemy: 3, or the number after the command (up to 10)."),
                N("swap", "Swap the treasury", "fx=swap",
                  note: "The player and the enemy trade all their gold, lumber and oil."),

                // ---- money
                N("tax", "Tax collector", "fx=tax,side=player,amount=500,every=10", secs: 60,
                  note: "500 gold off the player every 10 seconds, for a minute."),

                // ---- things arriving
                N("critters", "Critter stampede", "fx=critters,side=player,count=20",
                  note: "20 of the map's critters (sheep, pigs or seals) all over the player's base, in the way."),
                N("bigdrop_p", "Big drop", "fx=bigdrop,side=player",
                  note: "A gryphon rider (human) or dragon (orc) for the player lands right next to the enemy's base."),
                N("bigdrop_e", "Big drop for the enemy", "fx=bigdrop,side=enemy",
                  note: "A gryphon rider or dragon for the enemy lands right next to the player's base."),

                // ---- things leaving
                N("demolish_e", "Demolition", "fx=demolish,side=enemy",
                  note: "A random enemy building collapses. Never the town hall."),
                N("demolish_p", "Demolish your own", "fx=demolish,side=player",
                  note: "A random building of the player's collapses. Never the town hall."),
                N("sheep", "Sheep plague", "fx=sheep,side=enemy",
                  note: "Every enemy unit of their most common kind turns into a critter, the way Polymorph does."),

                // ---- health
                N("medic", "Field medic", "fx=hp,side=player,hp=full", note: "Every unit of the player's back to full health."),
                N("glass_e", "Glass army", "fx=hp,side=enemy,hp=1", note: "Every enemy unit down to 1 HP."),
                N("glass_p", "Glass army on you", "fx=hp,side=player,hp=1", enabled: false,
                  note: "Every unit of the player's down to 1 HP."),

                // ---- spells for everyone
                N("haste_p", "Haste for everyone", "fx=haste,side=player", secs: 30,
                  note: "The game's own Haste on every unit of the player's for 30 seconds."),
                N("bloodlust_p", "Bloodlust for everyone", "fx=bloodlust,side=player", secs: 30,
                  note: "The game's own Bloodlust on every unit of the player's for 30 seconds."),
                N("haste_e", "Haste the enemy", "fx=haste,side=enemy", secs: 30, enabled: false,
                  note: "Haste on every enemy unit for 30 seconds."),
                N("bloodlust_e", "Bloodlust the enemy", "fx=bloodlust,side=enemy", secs: 30, enabled: false,
                  note: "Bloodlust on every enemy unit for 30 seconds."),
                N("firerain_e", "Fire from the sky", "fx=firerain,side=enemy,strikes=3,damage=30", secs: 15,
                  note: "Fiery blasts land on enemy units, 3 a second for 15 seconds, 30 damage each to everything next to them."),
                N("firerain_p", "Fire on you", "fx=firerain,side=player,strikes=3,damage=30", secs: 15,
                  note: "Fiery blasts land on the player's units, 3 a second for 15 seconds, 30 damage each."),

                // ---- the screen and the clock
                N("drunk", "Drunk camera", "fx=drunk,every=3", secs: 20,
                  note: "The view lurches somewhere new on the map every 3 seconds."),
                N("reveal", "Reveal the map", "fx=reveal", secs: 30,
                  note: "The whole map in view for 30 seconds, enemy and all. What was explored before comes back after."),
                N("speed", "Speed chaos", "fx=speed,mode=random", secs: 30,
                  note: "The game jumps to its fastest or its slowest speed for 30 seconds, then back."),
            };

            return new GamePack
            {
                Id = "w2",
                Name = "Warcraft II",
                System = Services.Native.NativeGameHost.PcSystem,
                Match = "warcraftii",
                Note = "Not a BizHawk game: Game Hunter hooks Warcraft II: Battle.net Edition 2.02 (the GOG copy) " +
                       "by itself whenever it's running. Start a single-player game and the effects go live; " +
                       "they stay off in the menus and in multiplayer.",
                Pokes = pokes,
            };
        }

        // -----------------------------------------------------------------
        //  Command & Conquer Remastered (PC, through the Tavern Control mod)
        // -----------------------------------------------------------------
        // Carried out by the mod (Services/Native/CncNative talks to it) in Red Alert and
        // Tiberian Dawn. Ideas from Luitpold.
        private static GamePack CommandAndConquer()
        {
            GameMemoryEffect N(string id, string label, string native, double secs = 0, bool enabled = true, string note = "") =>
                new() { Id = "cnc_" + id, Label = label, Native = native, Seconds = secs, Enabled = enabled, Note = note };

            var pokes = new List<GameMemoryEffect>
            {
                N("money_p", "Give money", "fx=money,side=player,amount=5000", note: "5,000 credits for the player."),
                N("tmoney_p", "Take money", "fx=money,side=player,amount=-5000", note: "Up to 5,000 credits off the player."),
                N("money_e", "Give the enemy money", "fx=money,side=enemy,amount=5000", note: "5,000 credits for the enemy."),
                N("tech_e", "Give the enemy tech", "fx=tech,count=2",
                  note: "Two units the enemy shouldn't have on this level turn up at their base, and come hunting."),
                N("apc_all", "Delete all APCs", "fx=apc,which=all", note: "Every APC of the player's blows up."),
                N("apc_sel", "Delete selected APCs", "fx=apc,which=selected", note: "Only the APCs the player has selected right now."),
                N("wall_sell", "Sell a wall", "fx=sellwall,count=3", note: "Three joined pieces of the player's wall are sold, leaving a gap."),
                N("wall_attack", "Attack a wall", "fx=attackwall,count=5",
                  note: "The enemy units nearest a random wall of the player's are sent to break it."),
                N("vortex_r", "Chrono vortex", "fx=vortex,at=random", secs: 60, note: "Red Alert only. Opens somewhere on the map and wanders about, zapping things."),
                N("vortex_m", "Chrono vortex on the mouse", "fx=vortex,at=mouse", secs: 60, note: "Red Alert only. Opens right where the player is pointing."),
                N("random_build", "Random units", "fx=randombuild", secs: 600,
                  note: "For ten minutes, whatever vehicle or soldier the player orders, a random one comes out."),
                N("invert_mouse", "Invert the mouse", "fx=invert_mouse", secs: 20,
                  note: "Only while the game is the window in front. Moves the real cursor, so OBS shows it."),
                N("tower_loud", "Loud towers", "fx=towerloud", secs: 120, enabled: false, note: "Guard towers, turrets and pillboxes fire at full volume wherever the player is looking."),
                N("tower_mute", "Silent towers", "fx=towermute", secs: 120, enabled: false, note: "Guard towers, turrets and pillboxes make no sound when they fire."),
            };

            return new GamePack
            {
                Id = "cnc",
                Name = "Command & Conquer",
                System = Services.Native.NativeGameHost.PcSystem,
                Match = "commandconquer",
                Note = "Command & Conquer Remastered: Red Alert and Tiberian Dawn, with the Tavern Control mod switched on in " +
                       "the game's Options, Mods. Works in missions and skirmishes started with the mod on.",
                Pokes = pokes,
            };
        }

        // -----------------------------------------------------------------
        //  Dragon Quest I & II HD-2D Remake (PC, Steam)
        // -----------------------------------------------------------------
        // Carried out by DragonQuest12Native through the game's own functions. Item ids are the game's own.
        private static GamePack DragonQuest12()
        {
            GameMemoryEffect N(string id, string label, string native, double secs = 0, bool enabled = true, string note = "") =>
                new() { Id = "dq12_" + id, Label = label, Native = native, Seconds = secs, Enabled = enabled, Note = note };

            return new GamePack
            {
                Id = "dq12",
                Name = "Dragon Quest I & II HD-2D",
                System = Services.Native.NativeGameHost.PcSystem,
                Match = "dragonquestiiihd2d",   // "I & II HD-2D" once the & and spaces are gone
                Note = "Not a BizHawk game: Game Hunter hooks the Steam copy of DRAGON QUEST I & II HD-2D Remake by itself " +
                       "whenever it's running. Effects go live once a save is being played, and stay off on the title screen.",
                Pokes = new List<GameMemoryEffect>
                {
                    N("gold100", "Give 100 gold", "fx=gold,amount=100"),
                    N("gold1000", "Give 1000 gold", "fx=gold,amount=1000"),
                    N("tgold100", "Take 100 gold", "fx=gold,amount=-100", note: "Takes what there is if the party has less. Refunded if they have none."),
                    N("tgold1000", "Take 1000 gold", "fx=gold,amount=-1000", note: "Takes what there is if the party has less. Refunded if they have none."),
                    N("healall", "Heal the party", "fx=healall", note: "Everyone back to full health, ailments cured. In a battle: HP and MP, for whoever is still standing."),
                    N("heal", "Heal 20 HP", "fx=hp,amount=20", note: "Everyone in the party. In a battle, whoever is still standing."),
                    N("hurt", "Hurt the party", "fx=hp,amount=-5", enabled: false,
                      note: "5 HP off everyone, but it always leaves them at least 1."),
                    N("healfull", "Full HP", "fx=hp,amount=9999", note: "Everyone's HP to the top. The fallen stay fallen."),
                    N("drainfull", "Drain all HP", "fx=hp,amount=-9999", note: "Everyone down to 1 HP. Nobody dies from it, but the next hit might do it."),
                    N("mp", "Restore 10 MP", "fx=mp,amount=10", note: "Everyone in the party. In a battle, whoever is still standing."),
                    N("drain", "Drain 10 MP", "fx=mp,amount=-10", note: "Everyone in the party. In a battle, whoever is still standing."),
                    N("mpfull", "Full MP", "fx=mp,amount=9999", note: "Everyone's MP to the top. In a battle, whoever is still standing."),
                    N("mpempty", "Drain all MP", "fx=mp,amount=-9999", note: "Everyone down to 0 MP. In a battle, whoever is still standing."),

                    // ---- experience (not during a battle: refunded)
                    N("exp100", "Give 100 experience", "fx=exp,amount=100", note: "Everyone in the party, and they go up a level if it's enough. Not during a battle."),
                    N("exp1000", "Give 1000 experience", "fx=exp,amount=1000", note: "Everyone in the party, and they go up as many levels as it's worth. Not during a battle."),
                    N("level", "Level up the party", "fx=level", note: "One level for everyone. Not during a battle."),

                    // ---- items (not during a battle; refunded if there's no room)
                    N("seed", "Give a random seed",
                      "fx=item,item=ITEM_USE_ITEM_SEED_OF_STRENGTH|ITEM_USE_ITEM_SEED_OF_AGILITY|ITEM_USE_ITEM_SEED_OF_RESILIENCE|" +
                      "ITEM_USE_ITEM_SEED_OF_WISDOM|ITEM_USE_ITEM_SEED_OF_LUCK",
                      note: "Strength, agility, resilience, wisdom or luck. Not during a battle."),
                    N("leaf", "Give a Yggdrasil leaf", "fx=item,item=ITEM_USE_ITEM_YGGDRASIL_LEAF", note: "Dragon Quest II only: there's no leaf in I, so it's refunded there. Not during a battle."),
                    N("herb", "Give a medicinal herb", "fx=item,item=ITEM_USE_ITEM_MEDICAL_HERB", note: "Not during a battle."),
                    N("wing", "Give a chimaera wing", "fx=item,item=ITEM_USE_ITEM_CHIMERA_WING", note: "Not during a battle."),
                    N("holywater", "Give holy water", "fx=item,item=ITEM_USE_ITEM_HOLY_WATER", note: "Not during a battle."),

                    // ---- monster fights
                    N("nofights", "No monster fights", "fx=nofights", secs: 60,
                      note: "No random fights for a minute. Bosses and story fights still happen."),
                    N("fights", "Monster fights back on", "fx=fights", note: "Ends \"No monster fights\" early. Refunded if fights are already on."),
                },
            };
        }

        // -----------------------------------------------------------------
        //  Look Outside (PC, through the Tavern Control plugin)
        // -----------------------------------------------------------------
        // Carried out by lookoutside/TavernControl.js inside the game; fx names are its handlers.
        private static GamePack LookOutside()
        {
            GameMemoryEffect N(string id, string label, string native, double secs = 0, bool enabled = true, string note = "") =>
                new() { Id = "lo_" + id, Label = label, Native = native, Seconds = secs, Enabled = enabled, Note = note };

            return new GamePack
            {
                Id = "lookoutside",
                Name = "Look Outside",
                System = Services.Native.NativeGameHost.PcSystem,
                Match = "lookoutside",
                Note = "Look Outside, with its Tavern Control plugin installed (the button below). Effects go live while you're walking " +
                       "around or in a battle. Timed ones keep counting down while a menu is open.",
                Pokes = new List<GameMemoryEffect>
                {
                    // ---- scares
                    N("knock", "Knock knock", "fx=knock", note: "Someone knocks twice, then a door creaks. Nobody is there."),
                    N("behind", "Behind you", "fx=behind", note: "Something breathes on one side, then the other."),
                    N("blackout", "Lights out", "fx=blackout", secs: 20,
                      note: "Dark except right around the player. Lighter during dialogue and battles so they can be read."),

                    // ---- the screen and the controls
                    N("drunk", "Drunk", "fx=drunk", secs: 25, note: "The picture sways and blurs, and the player staggers."),
                    N("reverse", "Reverse controls", "fx=reverse", secs: 20, note: "Walking only. Menus and battles work as usual."),
                    N("upsidedown", "Upside down", "fx=upsidedown", secs: 20),
                    N("quake", "Earthquake", "fx=quake", secs: 8),
                    N("laugh", "Sitcom mode", "fx=laugh", secs: 90, note: "An audience laughs whenever the party gets hurt."),

                    // ---- money and snacks (these stay in the save)
                    N("money", "Give money", "fx=money,amount=20", note: "20 dollars."),
                    N("tmoney", "Take money", "fx=money,amount=-20", note: "20 dollars, or what there is if they have less. Refunded if they have none."),
                    N("snack", "Give a snack", "fx=givesnack", note: "A random snack."),
                    N("tsnack", "Steal a snack", "fx=takesnack", note: "A random snack they're carrying. Refunded if they have none."),

                    // ---- the party
                    N("heal", "Heal the party", "fx=heal,percent=30", note: "30% of everyone's health. The fallen stay fallen. Refunded if nobody is hurt."),
                    N("hurt", "Hurt the party", "fx=hurt,percent=20", enabled: false,
                      note: "20% of everyone's health, but it always leaves them at least 1."),
                    N("bless", "Blessing", "fx=bless",
                      note: "A random boost for someone in the party until the battle ends. Lands at the start of the next battle round, so it waits if there's no battle."),
                    N("curse", "Curse", "fx=curse",
                      note: "Panic, confusion or nausea for someone in the party, until the battle ends at most. Waits for a battle round, like Blessing."),
                },
            };
        }
    }
}
