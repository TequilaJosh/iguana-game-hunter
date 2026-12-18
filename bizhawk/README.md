# Chat plays the game — BizHawk + Game Hunter

Let chat reach into whatever you're emulating: invert the controls, slow the game to a
crawl, black the screen out, hand someone 999 rupees. This is the Crowd-Control-shaped
half of Game Hunter, and it runs entirely on your own PC.

**How it fits together**

```
   Twitch / YouTube / Kick chat
             │  a redeem, a chaos timer, or a chat vote
             ▼
   Game Hunter  ──  overlay server on 127.0.0.1:3620
             ▲
             │  gamehunter.lua polls a few times a second (it calls out; nothing calls in)
   BizHawk (Lua Console)  ──  does the deed: controller, speed, screen, sound, savestates, RAM
```

Nothing is exposed to the internet. The script's only address is `http://127.0.0.1:3620`
— your own machine — and it is always the emulator that calls out. With Game Hunter
closed the script idles quietly; with BizHawk closed Game Hunter simply says so.

---

## 1. What you need

| | |
|---|---|
| BizHawk | On the same PC. Built against 2.9 / 2.10, tested in the real emulator on 2.11. |
| A ROM | Anything BizHawk emulates: NES, SNES, N64, GB/GBC/GBA, Genesis, PS1, the rest. |
| Game Hunter | Running at the same time, overlay server on (it is, by default). |
| The script | `gamehunter.lua` — the **▶ Start BizHawk** button writes it and loads it for you. |

Everything is configured in one window: **Settings → 🕹 Tavern Control → 🎮 Game Effects**. The
window also has a **? Guide** button that opens the same walkthrough inside the app.

---

## 2. Hooking it up (one-time)

1. **Settings → 🕹 Tavern Control → 🎮 Game Effects** and tick **let chat touch the game** at the top.
   Nothing can fire while that is off.
2. Click **▶ Start BizHawk**. The first time, it asks where `EmuHawk.exe` is; after that it
   remembers (Shift-click the button to pick a different one). BizHawk opens with the
   Lua Console already running the script, so there's nothing to load by hand.
3. Load your ROM (**File → Open ROM**). Within a second the dot at the top of the Game
   Effects window goes green and reads *Hooked up to \<your game\>*.
4. **Leave the Lua Console open.** Closing it — or unticking the script in its list —
   stops everything. Minimise it. Its output pane is also where the script talks; every
   line it prints starts with `[Game Hunter]`.

That's it. Order doesn't matter either: start Game Hunter or BizHawk first — the script
retries quietly and backs off to about one poll every three seconds while nothing
answers, so waiting costs the emulator nothing.

### Starting BizHawk yourself (a shortcut, a launcher, a frontend)

BizHawk keeps its web connection **switched off** unless EmuHawk is started with a
`--url_post` flag. Without it the script runs but every message it sends goes nowhere —
the dot stays grey and the Lua Console says *BizHawk's web connection is switched off*.
The **▶ Start BizHawk** button adds the flag for you; if you start BizHawk any other way,
add it yourself:

1. Click **Save script…** and put `gamehunter.lua` somewhere you'll find it again. The file
   is written with your current overlay port baked in, and the flag is copied to your
   clipboard at the same time.
2. Make a shortcut to `EmuHawk.exe` and put this on the end of its **Target**, after the
   closing quote (3620 is the default overlay port; use yours):

   ```
   --url_post=http://127.0.0.1:3620/game/poll --lua="C:\path\to\gamehunter.lua"
   ```

   You can add the ROM's path at the end of the same line to load the game too. Leave out
   the `--lua` part if you'd rather open the script by hand: **Tools → Lua Console →
   Script → Open Script…**.
3. **Changed the overlay port?** Save the script again and fix the number in the shortcut.
   The port has to match the app, or every poll pays for a failed connection first and
   the game stutters. (The ▶ Start BizHawk button always uses the right one.)

Test before you go live: the **▶** button beside any effect fires it for real — even with
the master switch still off and the effect itself unticked, cooldowns ignored — so you can
try everything before chat can touch anything. Watch what it does to your game, then
decide whether chat gets it. **Chat** needs the master switch ticked.

---

## 3. The effects

Thirty-one of them. Each row in the editor has its own **tick** (on/off), **duration**, **cooldown** (blank =
use the global one) and **options**. Options are `k=v` pairs separated by commas; the grey
text in the box is the default, and leaving it alone means the effect keeps following the
app if that default ever moves.

### Controller

| Effect | Default | Options | What it does |
|---|---|---|---|
| Invert controls | 15s | | Left is right and up is down, for the whole d-pad. |
| Mirror left/right | 20s | | Only left and right swap. Subtler, somehow worse. |
| Take a button away | 15s | `btn=A` | That button stops working. Jumping is optional now. |
| Hold a button down | 10s | `btn=B` | The button is held for them whether they like it or not. |
| Drunk mode | 15s | | Random extra presses land on top of whatever they're doing. |
| Input lag | 20s | `frames=6` | Every press arrives a few frames late. |
| Drop the controller | 5s | | Nothing gets through. Short on purpose. |
| Swap the buttons | 15s | | A does B's job and B does A's (X and Y swap too). Stacks with Invert controls. |
| Button mash | 10s | `btn=A` | Pressed over and over for them: jump, jump, jump. `every=20` frames, `hold=6` of them down. |
| Can't stop running | 8s | `dir=Right` | That direction is held and the way back is gone. Add `run=B` to hold run too. |

Button names are BizHawk's own, spelled the way BizHawk spells them in its controller
config: `A B X Y L R Start Select Up Down Left Right`, and the likes of `Z`, `C-Up` on an
N64 pad.

### Speed

| Effect | Default | Options | What it does |
|---|---|---|---|
| Slow motion | 15s | `percent=50` | The whole game runs at half pace. |
| Hyper speed | 10s | `percent=200` | Double speed. Good luck. |
| Freeze the game | 3s | | A hard crawl, mid-action. |

*Freeze is deliberately a crawl rather than a real pause: BizHawk's pause stops Lua too,
which would stop the script along with the game.*

### Screen

| Effect | Default | Options | What it does |
|---|---|---|---|
| Blackout | 5s | | Screen goes dark. The game does not stop. |
| Fog the screen | 20s | | Patches covered up, like a dirty window. |
| Censor bars | 15s | | Black bars across the picture. |
| Slap an image on screen | 8s | `path=C:\pics\lizard.png` | Drops a picture over the game. |
| Banner message | instant | `text=hello` | A line of text across the top of the emulator. |
| Lights out | 15s | `size=30` | Dark everywhere except a circle in the middle (size = % of the screen). |
| Game Boy mode | 20s | | A pea-green wash over everything. |
| Upside-down screen | 15s | | The picture turns upside down. The controls don't. |
| Mirror the screen | 15s | | The picture flips left to right. Stack it with *Mirror left/right* to be kind. |

The emulator draws these itself, so they land inside your **game capture** — not on the
overlay. They're in your recording too.

The two flips work by taking a screenshot every frame (about a millisecond) and drawing it
back the other way round, underneath anything else chat has put on screen. BizHawk would
say "screenshot saved" sixty times a second, so its on-screen messages are switched off
while a flip runs and come back on a few seconds after. If BizHawk is closed mid-flip, the
script puts them back the next time it starts. Upside-down and mirror can't run together.

These, and the controller effects above, cover what Crowd Control offers across most games
that doesn't depend on one game's memory. Inverting the colours is the one it has that
BizHawk's Lua can't do.

| Effect | Default | What it does |
|---|---|---|
| Hide the sprites | 10s | The console stops drawing sprites: the player and every enemy go invisible at once, the level stays. **NES.** |
| Hide the background | 10s | The level vanishes and everyone floats in the void. **NES, NesHawk core only.** |

These two use BizHawk's NES layer switches; on other consoles they tell chat they can't.
BizHawk runs many NES games (SMB3 included) on its quick core, **QuickNES**, which can hide
sprites but not the background — there, *Hide the background* reports that it couldn't
instead of doing nothing. To have both, pick **Config → Cores → NES → NesHawk** and reload
the game.

### Sound & window

| Effect | Default | What it does |
|---|---|---|
| Mute the game | 15s | Game audio off. Your mic, TTS and alerts are untouched. |
| Shrink the window | 15s | Emulator window drops to its smallest size. |
| Blow up the window | 15s | Emulator window jumps to a silly size. |

### Savestates

| Effect | Options | What it does |
|---|---|---|
| Set a checkpoint | | Quietly snapshots the game so chat can send you back to it. |
| Back to the checkpoint | | Sends you back to the last one. |
| Rewind | `seconds=10` | Jumps back to how things were a few seconds ago. |
| Reset the game | | Reboots the core. Marked **destructive**. |

Rewind and *back to the checkpoint* need the **Rewind** box above 0 — the emulator only
starts snapshotting itself when it is, so it costs nothing while it's off. *Reset the
game* does nothing unless **allow destructive effects** is ticked as well; everything
since the last in-game save is gone.

### House rules

- Two effects that would fight over the same thing can't run together (two speeds, two
  d-pad rewrites). The new one takes over and the old one ends early.
- **Game Hunter keeps the clock, not the emulator.** Fifteen seconds of slow motion is
  fifteen real seconds, not fifteen seconds' worth of slowed-down frames. If Game Hunter
  disappears mid-effect, the script ends it by itself as a backstop.
- **How many at once** caps the timed effects running together. A buy over the cap waits
  in **the line** (up to **Line** buys, 10 to start with) and starts by itself as room frees
  up; the buyer is told their place ("#2"), and the line shows as *Up next* on `/gamefx`.
  A buy that would cut short a running effect of its kind (two speeds, two d-pad rewrites)
  lets the next one go first. One that never gets to start — **Stop everything**, BizHawk
  closed for 20 seconds, 10 minutes in line, or switched off meanwhile — is refunded. With
  the line full, or **Line** set to 0, a buy over the cap is turned down and refunded at once.
  (A redeem that also plays a video or sound keeps its cost, as it always has.)

---

## 4. Letting chat set them off

1. **Settings → Chat → ⚙ Features → Point redeems.** Every redeem row has a game-effect
   box: pick an effect, and optionally give *this* redeem its own duration and options.
2. A redeem can do both — play its video *and* invert the controls. The game effect
   happens immediately, while the viewer still remembers typing it, even if a video is
   queued ahead of it.
3. Cost works as usual (0 = free), and **mid-sentence** makes it fire on a word in any
   message instead of a typed command. Or give it a **💎 price** and it costs premium
   coins instead (earned from subs, gift subs and TikTok gifts — turn them on under
   *Points & Redeems → Premium coins*). A premium redeem only fires when the command is
   typed, never mid-sentence.
4. Cooldowns are **per effect, not per viewer**: one global number plus an override on any
   row. Your own hotkey redeems ignore cooldowns.
5. With **say in chat what fired** ticked, each one gets a line in the chat the viewer
   used: `🎮 @someone set off Invert controls for 15s`.
6. If BizHawk isn't connected, no game is loaded, or the effect is off, the viewer is told
   why — and a redeem that was *only* about the game refunds their points (or premium
   coins). One that also
   plays a video or sound keeps the cost, since it still has something to show.
7. The **🔇** button in the chat window's title bar ends every running effect and empties
   the queue, as does **Stop everything** in the editor.

### Tavern Control — ready-made effects with their own commands

For every game with a ready-made pack (below), **Settings → 🕹 Tavern Control → 🕹 Tavern Control**
lets chat buy its effects directly, Crowd-Control style, without a redeem per effect and
without showing a single address:

- Pick the game and tick **Chat can buy these with commands** (each game starts off).
- Each effect has an on/off tick, a command (made from its name — `!fullheal` — or your
  own), a price, and whether it's paid in **points** or **💎 gems** (premium coins).
- **▶** tries it for real, free, when that game is open in BizHawk. *(test me)* rows
  start off until you've seen them work.
- Viewers type `!effects` for the list and prices, then the command. If the effect can't
  happen, the points or gems go back.
- The switches above still apply: chat has to be allowed to touch the game, and cooldowns,
  the running cap and the chat announcements work the same. A redeem on the same command wins.
- **★ Any game** (second in the game list) sells the universal effects the same way — invert
  controls, drunk mode, slow motion and the rest — in whatever game is open. These are on from
  the start, at 100 points each: nothing to set up. Untick **Chat can buy these with commands**
  for it to stop selling them, or change any command or price. Their length and options come from the Game Effects
  page, and one switched off there (or a rough one, while rough ones aren't allowed) isn't for
  sale. If a game's effect and an any-game effect share a command, the game's wins.
- **Any game effects here** (the switch above the list, for every game in it): turn the Any game
  effects off for that one game, or give them another price or command there. Rows you leave
  alone follow ★ Any game.
- **+ Add a game** (beside the game list) covers any game BizHawk runs: type its name as BizHawk
  shows it, or a piece of it — `Zelda` fits every ROM with Zelda in its name. It's added
  switched on and marked ✎. **✎ Edit its pokes** opens the poke editor on it to make effects
  of its own, which then sell with a command and a price like a ready-made game's. Games you
  made pokes for on the Game Effects page appear as ✎ games too (tick them on to sell).
- Commands are kept exactly as typed: `!heal`, `heal`, `1` and `a` all work.
- **🔔 Alert**: give any effect a sound and/or a video (with a volume) that plays when it
  starts — pick files, or **Use an alert you already have** to reuse one of your sound
  alerts, redeems or gift alerts (its sound, video and volume together). It plays when it
  starts — straight away, or when a queued buy gets its turn; a refunded buy plays nothing.
  It waits its turn with redeem alerts and the chat voice. The video plays where redeem
  videos do (the effects overlay if it's connected, else the main one). **▶ Play it now** in
  the same menu tries it. An alert on a ★ Any game effect plays in every game; a game's
  *Any game effects here* view can change or remove it for that game alone.

---

## 5. The chaos timer & chat votes

- **Chaos every N min** sets something off on its own, free, with nobody buying anything.
  0 turns it off.
- It only picks effects that need no setting up and no aim: controller, speed, sound,
  window, view. Pokes, banners, images, savestates and resets are never random — they stay
  for chat to buy on purpose.
- Nothing happens while BizHawk has no game open, and the wait **restarts** rather than
  banking up, so a ROM loading doesn't bring four effects at once.
- Tick **chat votes** and the timer offers three instead. Chat votes `!vote 1`, `!vote 2`,
  `!vote 3`; the winner happens when the seconds box runs out. A tie is a coin toss, and
  if nobody votes the timer picks for itself.
- The vote *is* an ordinary poll, so `!vote` behaves as always and it draws in the
  overlay's Poll block. The result sits there about twelve seconds, then clears. A poll you
  started yourself is never pushed aside — chaos just fires something instead.
- **🎲 Chaos now** does one immediately (or opens the vote).

---

## 6. The countdown overlay

**Settings → Overlay → Copy game effects URL** (the `/gamefx` page) → add to OBS as its
own Browser source, over your game capture.

A card per running effect — what it is, who bought it, a bar counting down — then **Up
next**: the buys waiting in line, in order, with who bought each and how long they've
waited — and a short feed of who set off what. While the game is left alone it draws **nothing**, so it can sit
on top of everything.

Options on the URL:

| Option | Default | |
|---|---|---|
| `corner=` | `tl` | `tl` `tr` `bl` `br` |
| `scale=` | `1` | 0.4 – 3 |
| `width=` | `360` | pixels |
| `feed=` | `4` | lines of feed; 0 hides it |
| `feedsecs=` | `25` | how long a line lingers |
| `header=` | `1` | `0` hides the "Chat vs the game" strip |
| `queue=` | `5` | lines of Up next; 0 hides it |

e.g. `http://localhost:3620/gamefx?corner=br&scale=0.8&feed=2`

Untick **show running effects on the overlay** in the editor to keep the page blank
without touching OBS.

### The menu: what chat can buy

**Settings → 🕹 Tavern Control → Copy menu URL** (the `/menu` page; the same buttons are
under Settings → Overlay) → add to OBS as its own Browser source.

It lists every command chat can buy right now, with its price in points or 💎 gems: Tavern
Control's effects for the game that's open, then the ones that work in any game (Tavern
Control's ★ Any game, plus redeems that set off a universal effect). It keeps up by itself when you load another game, switch an effect off or
change a price. What's cooling down greys out with a countdown, a fresh buy lights up, and
the whole panel hides while nothing can be bought (effects off, BizHawk closed, no game).

**Copy editor URL** opens `/menu?edit`: style it live in a browser — list, cards or a
one-line bar; font, size, colours; the title; which sections and details to show; and for a
long list, shrink the text, scroll, or show a page at a time. It saves by itself and OBS
follows at once. With no game loaded the editor shows sample items to style.

For a second copy, options on its URL win over the saved style:

| Option | |
|---|---|
| `layout=` | `list` `grid` (cards) `bar` (one line) |
| `game=0` / `any=0` | hide this game's effects / the any-game ones |
| `size=` `cols=` `w=` `x=` `y=` | text size, cards per row, width and position on a 1280×720 stage |
| `accent=` `ink=` `panel=` `pts=` `gem=` | colours, as `ff0066` |
| `long=` | `shrink` `scroll` `pages` |
| `sort=` | `menu` `price` `name` `cmd` |
| `title=` | `0` hides it, anything else replaces it |

e.g. `http://localhost:3620/menu?layout=bar&y=670&w=1230&any=0`

---

## 7. Memory pokes — your own game

### Ready-made: Super Mario Bros. 3

Load SMB3 and a **+ Super Mario Bros. 3 pokes** button appears under the poke list. One
click adds the lot as your own rows — rename them, retune them, point redeems at them.
Pressing it again only adds what's missing. Taken from the **USA Rev 1 (PRG1)** dump and
**tried in the real game** (BizHawk 2.11): every row below was fired through Game Hunter
and checked in the game's memory and on screen. A different revision can move an
address, so still try each one with ▶ before chat gets it.

| Poke | Address | How | Notes |
|---|---|---|---|
| Take their power-up | `$0578` | set 1 | Back to little Mario |
| Fire flower / Raccoon leaf / Tanooki / Hammer suit | `$0578` | set 3 / 4 / 6 / 7 | `$0578` is the game's own "change form" byte |
| Random power-up | `$0578` | random 2–7 | |
| Frog suit | `$0578` | set 5 | Off by default — useless on land, which may be the point |
| Give a life / Take a life | `$0736` | add 1 (max 99) / sub 1 | Never wraps to 255 |
| Give five lives | `$0736` | add 5 | Off by default |
| Give / take ten coins | `$7DA2` | add 10 (max 99) / sub 10 | Cart RAM, via the **System Bus** domain |
| Kill them outright | `$00F1` | set 1 | The "player is dying" byte |
| Kill them (down a pit) | `$00B4` | set `$C0` | Drops them off the bottom of the screen |
| Time's up! | `$05EE`–`$05F0` | zero all three | Instant time-out |
| Stop the clock | `$05F3` | set 1, 20s, hold | Clock runs again after |
| Star power | `$0553` | `$FF`, 10s, hold | |
| Full P-meter | `$03DD` | set `$7F` | Ready to fly |
| No running | `$03DD` | set 0, 15s, hold | Can't build a run |
| Spawn an enemy | slot 4 | random enemy, copied in front of the player | Only inside a level |

**Making Mario invisible** — use the universal **Hide the sprites** effect. SMB3 has no
documented "hide just Mario" switch, so the player and the enemies vanish together;
**Hide the background** is its mirror image. "Enemies invisible but Mario visible" isn't
possible without one.

**About the spawn.** Slot 4's id (`$0675`), position (`$007A`/`$0095`/`$008C`/`$00A7`) and
its state (`$0665`) are written together, with the position copied from the player's plus
56 pixels. The state is set to 1, "starting up": the game then sets the enemy up itself,
marks it alive (2) and it walks. One of a goomba, green or red koopa, spiny, bob-omb or
boomerang bro, picked at random. On the world map it does nothing.

### Ready-made: SNES

The same **+ … pokes** button turns up for eighteen SNES games. Each was built from public RAM
maps and **tried in the real game** in BizHawk 2.11 (Snes9x core): every row fired
through Game Hunter from a saved state, the writes the script made checked against what
the row says, and the effect watched in RAM and on screen. Rows named **(test me)** come
switched off — the value lands, but the effect couldn't be seen from where the test stood.
Most addresses are in the main memory (WRAM), so the domain stays blank; Yoshi's Island
and Kirby Super Star keep their state in the cartridge's own RAM, so those rows say `CARTRAM`.

| Game | Dump it was tried on | What's in it |
|---|---|---|
| Super Mario World | USA | Power-ups and the item box, lives (with the 1-up sound), coins, star, kill, time's up / ±100 s / stop the clock, underwater, ice physics, blue and silver P-switch, freeze Mario, launch, screen shake, end the level, spawn a koopa, drop a mushroom or a 1-up |
| Super Metroid | Japan, USA | Kill, full heal, take 30, one-hit KO, energy and reserve tanks, missiles / supers / power bombs up and down, refill ammo, hyper beam for 20 s, shinespark charge, slow Samus, and give / take every item and beam |
| A Link to the Past | USA | Kill, take a heart, heal, heart container up and down, magic, rupees, bombs, arrows, sword and armor up and down, bottles (fairy, bee, red potion), bunny for a while |
| Mega Man X | USA Rev 1 | Kill, refill / take health, heart tank, lives, full sub-tank, force any weapon (given full), back to the buster |
| Super Castlevania IV | USA (Anniversary Collection) | Kill, heal / hurt, lives, hearts, every subweapon, double / triple shot, whip up and down, ±100 s, time's up |
| Donkey Kong Country | USA Rev 2 | Lives, bananas (100 turns into a life), hit the Kong, runaway Kong, freeze everything |
| Yoshi's Island | USA Rev 1 | Stars up / down / full, lives, coins, kill Yoshi, hit Yoshi (Baby Mario floats off); pause-menu items and a fire melon are (test me) |
| Kirby Super Star | USA | Kill, hurt, full heal, one-hit KO, lives; helper heal and boss HP are (test me) |
| Mega Man 7 | USA | Kill, refill / take health, one-hit KO, lives, bolts, E / W / S-tanks, force any of 11 weapons (given full), back to the buster, odd colours |
| Donkey Kong Country 2 | USA Rev 1 | Lives, kill the Kongs, bananas, banana coins, Kremkoins, DK coins, KONG letters, invincible, freeze the game |
| Super Ghouls 'n Ghosts | USA | Kill (time over), gold / bronze / steel armor or none, every weapon (keeps its enchantment), lives, the clock, invincible, infinite jumps |
| Zombies Ate My Neighbors | USA | Kill, hurt / heal, one-hit KO, can't be hurt, lives, open the exit, 99 shots of any of 14 weapons, keys, potions and the other items |
| Donkey Kong Country 3 | USA | Lives, kill the Kongs, hurt the lead Kong, bananas, Bear Coins, Bonus and DK Coins, KONG letters, invincible (the barrel's timer), freeze the game |
| EarthBound | USA | Hurt / heal / kill Ness, heal the party, restore or steal PP, money, fast walk, poison, a cold, cure; mushroomize and win the battle are (test me) |
| Super Mario Kart | USA | Any item (or a random one), the item roulette, take the item, coins, shrink, spin out; star power and laps are (test me) |
| Super Mario RPG | USA | Coins, Frog Coins, refill / drain FP, max FP up and down, hurt Mario, heal the party; the in-battle rows are (test me) |
| Bubsy in Claws Encounters | USA | Kill (time-out), lives, ten lives, last life, yarn, ± a minute, freeze the clock, can't stop running |
| SimCity | USA | Money up and down, fire, flood, tornado, earthquake, Bowser attack, game speed, stop time, a year later; plane crash is (test me) |

Things the tests turned up, so they don't surprise you on stream:

- **Spawning needs the graphics.** An enemy the level hasn't loaded comes out as garbled
  tiles. SMW's koopas, mushrooms and 1-ups are always loaded, so those are on; the
  galoomba is (test me). Zelda's spawns are left out for the same reason.
- **Some changes show later.** A new beam in Super Metroid is used from the next shot a
  moment later; a suit's colour, Link's new sword and armor, and X's colour for a forced
  weapon catch up when the game next reloads them. What they do changes at once.
- **Killing is done the game's way.** Zelda and Castlevania only kill on a hit, so their
  kill pokes deal one; Super Metroid's empties the reserve too so auto-reserve can't save
  her; SMW's writes exactly what the game's own death routine does.
- **Donkey Kong Country** was mapped on v1.0 and checked on Rev 2; other revisions are untested.
- **Kirby's copy abilities are left out.** Writing one straight in crashes the game (it
  skips the routine that loads the ability's graphics), and candy invincibility sits in
  chip memory BizHawk doesn't expose.
- **Zombies Ate My Neighbors** comes from Crowd Control's own open-source pack for the
  game. Its character swap didn't change the sprite here, so it's left out; the monster
  form works but didn't wear off in 30 seconds, so it's (test me).
- **Super Mario Kart's item box** only redraws through the roulette, so a given item
  is in hand (A uses it) while the box keeps showing what it showed. "Spin the item
  roulette" lets the game pick and shows it properly.
- **EarthBound's HP and PP roll.** The rows write the rolling meter too, so a change
  shows at once. Poison outside battle drains HP fast enough to kill.
- **Super Mario RPG** was tried at the start of the game, where the menu is shut, so
  the field rows were checked in RAM rather than on a screen; the battle rows are (test me).
- **Bubsy and SimCity** have no public RAM map; their addresses were traced in the ROM.
  Bubsy's lives, yarn and clock are decimal digits, so his amounts step in tens where needed.

### Ready-made: PlayStation

| Game | Disc | What's in it |
|---|---|---|
| King's Field | USA (SLUS-00158) — **tried in the game** | Full heal, hurt (never below 1), down to 1 HP, refill / drain MP, give / take 500 gold, blind for 30 s. *(test me)*: tired arms / rapid swings / no magic power, poison, curse, slow, paralyse, cure everything, invincible, see hidden doors, give / take potions |
| Castlevania: Symphony of the Night | USA (SLUS-00067) | Refill HP / MP / hearts, HP to 1, drain MP, hearts to 1, give / take 1000 gold, give the Stopwatch / Holy Water / Axe / Cross / Bible, take the subweapon, poison. *(test me)*: invincible, curse, equip the Crissaegrim — **tried in the game** |
| Mega Man 8 | USA (SLUS-00453) | Refill health, hurt (never below 1), down to 1, give / take a life. *(test me)*: invincible, refill every weapon, kill |
| Mega Man X4 | USA (SLUS-00561) | Refill health, hurt (never below 1), down to 1, give / take a life. *(test me)*: invincible, refill / empty every weapon |
| Mega Man Legends | USA (SLUS-00603) | Give / take 100 or 1000 zenny. *(test me)*: refill life, hurt, down to 1, invincible, invisible |
| Pepsiman | Japan (SLPS-01762), the only release | All *(test me)*: refill / drain energy, give / take a life, give / take 10 cans, give / take 10 seconds, invincible |
| Rayman | USA (SLUS-00005) | Give / take a life, fully upgraded fist. *(test me)*: restore health, give / take 10 tings, 69 tings, give a continue, weak fist |
| Resident Evil | USA (SLUS-00170), not the Director's Cut | All *(test me)*: full health, hurt (never below 1), danger, skating mode |
| Spyro the Dragon | USA (SCUS-94228) | Heal (Sparx to gold), damage (never below green), no Sparx, give / take a life. *(test me)*: give / take 50 gems, super flame |
| Tony Hawk's Pro Skater 2 | USA (SLUS-01066) | All *(test me)*: full special, and the game's own cheats for a while — always special, perfect balance, moon physics, big heads, kid mode, wireframe, slow tricks, sim mode, disco, mirrored level |

The US "King's Field" is the series' second game (Japan's *King's Field II*); the Japanese
and European discs, and the US *King's Field II*, don't match this pack. Its addresses come
from two published cheat-code lists for this disc. HP, MP, gold and blind **have been tried
in BizHawk** and are on; the rest is *(test me)*. The lists don't say which of the MP pair is
which: `$19942A` is max MP and `$19942C` the MP the HUD shows (v1.0.94 had them the wrong way
round, so its Drain MP zeroed the *maximum*). Blind is the timer at `$19946E` — stored negative,
counting up to 0 at 20 a second, flickering the screen dark until it gets there; the code
list's `$199470` is wiped straight back to 0 by the game.
The other nine are the PlayStation games on Crowd Control's list. **Symphony of the Night has
been tried in BizHawk** (US disc, Richter's prologue, where Alucard's stats are Richter's): HP,
MP, hearts, gold, subweapons and poison all land and the HUD follows; curse was cleared at once
and the rest needs Alucard. The other eight haven't been tried in the game yet: an effect is on only where two separate sources agree on its
address (SotnApi — the list SotnRandoTools uses in BizHawk — for Symphony of the Night; two
code lists plus the BizHawk shuffler's Mega Man plugin for the Mega Man games; two code lists
for Rayman and Spyro). Pepsiman, Resident Evil and Tony Hawk 2 each have one code list, so
everything in them is *(test me)*.

PlayStation rows use BizHawk's `MainRAM` domain.

### Ready-made: Game Boy, Game Boy Color and Game Boy Advance

Packs for forty-four games (the two Fire Emblem hacks with packs of their own), each built from the game's disassembly or decompilation, its
CodeBreaker codes or a search of its memory, and **tried in the real game** in BizHawk 2.11
(Gambatte for GB/GBC, mGBA for GBA): every row fired through Game Hunter from a saved state,
the writes checked, and the main ones watched in RAM and on screen.

| Game | Dump it was tried on | What's in it |
|---|---|---|
| Pokémon Red / Blue | Red (USA, Europe) (SGB Enhanced) | Max / take money, fill the coin case, heal / cure / poison / paralyse / sleep the party, Repel, a random badge, Rare Candies, a Master Ball, and in battle: heal or 1 HP either side, status on the foe, burn yours, Attack / Speed up, the foe's accuracy down and evasion up, drain PP |
| Pokémon Crystal | Crystal (USA, Europe) (Rev 1) | The same but a random Johto or Kanto badge and no Master Ball, plus rain / sun / sandstorm in battle |
| Pokémon FireRed / LeafGreen / Emerald / Ruby / Sapphire | FireRed and LeafGreen (USA, Europe) (Rev 1), Emerald (USA, Europe), Ruby and Sapphire (USA, Europe) (Rev 2) | Party heal / 1 HP / cure / poison / paralyse / sleep, the battle set as above, and weather. **No money or bag**: the save data moves around in memory and the money is scrambled |
| Link's Awakening DX | (USA, Europe) (Rev 2) | Give / take rupees (they count on screen), restore / take hearts, kill, heart containers, refill bombs / arrows / powder, lend a better sword / shield / bracelet, red or blue tunic |
| Oracle of Ages / Seasons | (USA, Australia) | Max / take rupees, health, kill (the game's own death trigger), heart containers, bombs, bombchus, seeds, gasha seeds, swords, the mirror shield; Seasons adds ore chunks and changing the season |
| The Minish Cap | (USA) | Rupees, health (written to Link's own copy too, so a kill is a real game over), heart containers, bombs, arrows, mysterious shells |
| Metroid Fusion | (USA) | Energy, kill, energy tanks, missiles, power bombs, lend a beam / Super Missiles / Speed Booster / Space Jump / Screw Attack / suit for a minute, disable the Morph Ball / beams / missiles for 30 s, freeze Samus |
| Wario Land 4 | (USA, Europe) | Hearts, kill, set the coins (999,990 / 50,000 / none), flaming / zombie / snowman / bouncy / puffy Wario and back to normal |
| Fire Emblem: The Sacred Stones | (USA, Australia) | Give / take 1,000 gold, heal or 1 HP either army, poison / sleep / berserk / silence, cure, +1 Strength all round, +3 Defense for the enemy, +2 Move, nearly-broken enemy weapons, five minutes of fog of war |
| Andaron Saga / Rebellion Saga | Andaron Saga Rebuild, Rebellion Saga | Everything in The Sacred Stones, plus: heal / 1 HP / poison the lord (Baudimon, Gideon) and five minutes of +5 Strength or Magic and +5 Defense for him, +3 Move; Magic up for either side, enemies' or your army's Magic to 0; a random stat booster into the supply, a random item out of it, and (Rebellion) a random skill scroll; Devil's Whim / Devil's Curse or a random skill for a random unit; a random unit's growth rates up or down 20; a random weapon for a random unit |
| Fire Emblem (Blazing Blade) | (USA, Australia) | The same set as The Sacred Stones |
| Metroid: Zero Mission | (USA) | Energy, kill, energy tanks, missiles, Super Missiles, power bombs, lend a beam or a suit upgrade for a minute, disable the Morph Ball / bombs / beams for 30 s |
| Castlevania: Aria of Sorrow | (USA) | HP, MP, max HP, gold, Strength / Constitution / Luck. No kill: HP 0 doesn't end Soma |
| Castlevania: Harmony of Dissonance | (USA) | HP, kill, MP, max HP, hearts, gold, Strength |
| Castlevania: Circle of the Moon | (USA) | HP, MP, max HP, hearts, set or take the sub-weapon. No kill |
| Super Mario Advance 2 | (USA, Australia) | Lives, kill, coins, small / Super / cape / fire Mario, the reserve box, a star |
| Super Mario Advance 4 | (USA, Australia) (Rev 1) | Lives, coins, every suit (Super, Fire, Raccoon, Frog, Tanooki, Hammer, Cape) or a random one, a star, a P-switch |
| Kirby & The Amazing Mirror | (USA) | Heal, take HP, lives, the phone's battery. No kill or abilities (writing them garbles Kirby) |
| Kirby: Nightmare in Dream Land | (USA) | Heal, down to one bar, lives |
| Sonic Advance 1, 2 and 3 | (USA) | Give / set / lose rings, give and take lives |
| A Link to the Past (GBA) | & Four Swords (USA) | Heal (filling up like a pickup), take hearts, heart containers, magic, rupees, bombs, arrows, swords, armor, a fairy / bee / red potion in a bottle |
| Classic NES Series: The Legend of Zelda | (USA, Europe) | Kill, half a heart, heart containers, potions, rupees (counted on screen), bombs, keys, the three swords, the rings |
| Classic NES Series: Zelda II | (USA, Europe) | Lives, take life, a sliver of life, drain magic, keys, levels, lend a spell or the thrusts for a minute |
| Mega Man Zero 2, 3 and 4 | (USA) | Take health, 1 health, kill, 15 s of invincibility, lives, E-crystals (2 and 3), refill (2) |
| Final Fantasy IV Advance | (USA) | Gil; between fights heal / 1 HP / drain MP; in battle heal, 1 HP, wipe out the party, heal / 1 HP / toughen the monsters |
| Final Fantasy V Advance | (USA) | Between fights only: heal, restore MP, 1 HP, drain MP |
| Final Fantasy VI Advance | (USA) | Gil, heal everyone; in battle heal, MP, 1 HP, drain MP, heal / 1 HP / toughen the monsters |
| Final Fantasy Tactics Advance | (USA) | Gil and Marche's HP / MP — all **(test me)**: the game wasn't played far enough to watch them |
| Golden Sun / The Lost Age | (USA, Europe) | Coins, heal, restore PP, 1 HP, drain PP |
| Mario & Luigi: Superstar Saga | (USA) | Coins, heal the brothers, 1 HP (either or both), drain BP, +3 POW / DEF for both |
| Advance Wars | (USA) (Rev 1) | Funds either side, fill or empty either CO meter, two minutes of fog of war |
| Advance Wars 2: Black Hole Rising | (USA) | Your funds |

- One pack can fit several systems: Red / Blue is offered on GB, GBC and SGB, since
  BizHawk may open it as any of them.
- GB and GBC rows use the `WRAM` domain, whose offsets start at 0 for `$C000` (and run on
  through the GBC's switchable banks), so `$D347` is written as `0x1347`. GBA rows use
  `System Bus` with the real addresses (`0x0202BCF0`).
- The two Fire Emblem hacks keep the original's memory layout, so their packs carry every
  Sacred Stones effect under the same ids (prices and commands set for those carry over).
  Their own effects use what the hacks add: a separate Magic stat, a 200-item supply, the
  Skill System's learned skills (four per character), Rebellion Saga's skill scrolls.
- The "random unit" effects pick one of your units that is on the map and alive, when the
  effect fires; that needs the version 2 BizHawk script, which Game Hunter writes each time
  it opens BizHawk (a BizHawk you start your own way needs "Save script…" again, and an
  effect that needs it is refused, not charged, until then).
- Growth rates aren't in memory: each level-up reads them from the ROM. The growth effects
  change BizHawk's running copy of the game, which lasts until BizHawk loads the game again;
  stats already gained are kept. Magic's growth is kept elsewhere and isn't changed.
- Andaron Saga has no skill scroll item, so it gets "a random unit learns a random skill"
  instead (Rebellion Saga has both).
- Wario Land 4's fat, frozen and flat forms don't show when written straight in, and the mask
  form crashes the game, so they're left out.
- The RPGs keep a separate copy while a battle runs: effects marked (battle) write that copy
  and only work in a fight; the others are for between fights.
- Not covered: Mega Man Zero 1 (its codes are scrambled and its health couldn't be found),
  Pokémon Mystery Dungeon (its dungeon data is allocated as it goes) and Four Swords.

A poke writes a value straight into the game's RAM: 999 rupees, one life left, full
health, no health. Every game's memory map is its own, so **pokes belong to one ROM and
you write them yourself**. It's the one part with homework, and the part that gets the
biggest reaction.

### Setting one up

1. The right-hand column of the Game Effects window is per-game. The picker at the top
   lists the game BizHawk has open (marked ▶) and every game you've set pokes up for
   before — so you can prepare one with the ROM nowhere near the emulator. After those
   comes every game with ready-made pokes (marked *· ready-made*): pick one to see what it
   comes with — each poke's name, whether it's ready or off until tried, and its note.
   They're copied in once the game is open in BizHawk.
2. **+ Add poke** gives you a row:

   | Field | |
   |---|---|
   | Label | What chat sees. |
   | Address | Hex with `0x` (`0x7EF360`) or plain decimal. |
   | set / add / sub / bit+ / bit- | *set* writes the value; *add* and *sub* move what's there by it (give a life, take ten coins), never below 0 or past what the size holds. *bit+* and *bit-* switch the value's bits on or off and leave the rest — for games that keep each item as one bit. |
   | Value | What to write, or how much to add / take. |
   | random | Optional: several values, commas between — one is picked each time. |
   | also | Optional: more writes at the same moment, `address:value;address:value`. `@address` copies a value from elsewhere, `+N`/`-N` shifts it: `0x0095:@0x0090+56`. A value of `+N`, `-N`, `\|N` or `~N` moves what's already there (add, take, bits on, bits off): `0x09C2:+100`. |
   | Size | Bytes: 1 for most counters, 2 for anything over 255, 4 rarely. |
   | Domain | Blank = the core's main memory (right most of the time). Once a game is loaded the box lists the domains BizHawk says it has — pick from that. |
   | Seconds | 0 writes it and leaves it. Above 0 and the old value goes back when time's up. |
   | On | Off means chat can't fire it, whatever a redeem says. |
   | Hold | Keep writing it every frame while it runs. |
   | Big-endian | For 2- and 4-byte values on N64, GameCube, Genesis. |

3. The grey `poke1` / `poke2` at the bottom of the row is its **id** — what a redeem points
   at. It never changes under you.
4. **Hold matters.** Most health bars, timers and HUD counters are rewritten by the game
   every frame; without Hold your poke is gone the frame after it lands.
5. Nothing is written to disk until you press **Save**. Clearing a game's last poke forgets
   the game.

### Finding an address

**The honest way — BizHawk → Tools → RAM Search:**

1. Pick the domain, then **New Search**.
2. Make the number change in-game — spend a rupee, take a hit.
3. Filter: *Less Than Previous* for a counter that went down, *Changed* if you're not sure.
4. Do that three or four times and you're down to a handful of addresses.
5. Double-click a candidate to send it to **RAM Watch**, then right-click it there →
   **Poke address** and type a value. If the game changes on screen, that's your address.
6. Copy it into Game Hunter, set a value, press **▶**.

**The quick way:** published RAM maps exist for most well-known games
(`datacrystal.tcrf.net` is the usual place). Addresses there are often for one region or
revision, so check one in RAM Watch before trusting it.

### Rules

- Pokes never cross games: Game Hunter matches on the **ROM hash** BizHawk reports, so a
  redeem pointing at another game's poke does nothing while this one is loaded, and ▶ says
  so rather than writing into the wrong game.
- A different region or revision can move everything, so a dump that isn't the one you set
  up against needs its own pokes.
- Test on something you don't mind breaking. A poke is a poke; the game may well save over
  whatever you did.

---

## 8. When it doesn't work

| What you see | What it means |
|---|---|
| Grey dot, *BizHawk isn't connected* | Lua Console not open, script not loaded, or it's still backed off — give it three seconds. Check the console's output pane for `[Game Hunter]` lines. |
| Lua Console says *BizHawk's web connection is switched off* | BizHawk was started without the `--url_post` flag. Close it and use **▶ Start BizHawk**, or add the flag to your shortcut (section 2). |
| *⚠ didn't work: …* next to the status | The emulator tried and couldn't — a bad address or domain in a poke, or a switch the core doesn't have. Hover it for the whole reason. |
| *Script running, no game loaded* | The script is talking to the app; BizHawk is on its menu. Open a ROM. |
| A redeem does nothing | Master switch → the effect's own tick → its cooldown → *how many at once* → (for Reset) *allow destructive*. The viewer's reply says which it was. |
| `comm is nil` in the Lua Console | BizHawk is too old for the HTTP calls the script needs. Update it. |
| The game stutters | Almost always the port: save the script again so it picks up the app's current one. |
| An effect seemed to stick | The script ends anything it's running if the app goes quiet, and tidies up fully when BizHawk closes. **Stop everything** / **🔇** clears the lot by hand. |
| A poke does nothing | Wrong domain, wrong address for your revision, or the game writes its own value back — try **Hold**. |
| Chat can't tell what's going on | Add the `/gamefx` Browser source and tick *say in chat what fired*. |

---

## 9. For the curious — how the two halves talk

- The emulator polls `POST /game/poll` on Game Hunter's overlay server, roughly every 10
  frames while connected and every 180 while nothing answers. Lua can only call out, and
  every call blocks emulation until it returns, so the app answers immediately with
  whatever is waiting and never holds the line open (250 ms timeout, IPv4 only).
- Plain text both ways, one record per line, because BizHawk's Lua has no JSON and a
  dependency the streamer has to install is a dependency that will go missing. (BizHawk
  itself wraps what the script sends as a form field, `payload=`, URL-encoded; the app
  unwraps it.) The web client only exists when EmuHawk was started with `--url_post`.

  ```
  → v=1  script=1  sys=SNES  rom=DEAD01  game=Super Metroid  frame=12345  active=17,18
  ← GH 1
    poll=10
    rewind=0
    C 17 invert_controls 15 -
    C 18 write_mem 0 addr=0x7EF360,value=999,size=2,restore=1,hold=1
    X 16
  ```

- `C` starts an effect, `X` ends one, `clear=1` is the panic button. The app owns the
  clock and sends the `X`; the script's own frame count is only the backstop for when the
  app isn't there (or for an effect four times overdue) — frames run fast whenever the
  game is sped up, and a ten-second star shouldn't be over in five.
- `failed=17:reason` in the status says something couldn't be done; the app shows it
  beside the status, by name.
- The script is embedded in the app and served at `/game/script`, so
  `http://localhost:3620/game/script` always hands back the version that matches your
  build.
