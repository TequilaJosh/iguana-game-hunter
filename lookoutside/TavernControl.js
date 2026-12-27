//=============================================================================
// TavernControl.js
//=============================================================================
/*:
 * @target MZ
 * @plugindesc Lets chat change the game through Tavern Control.
 * @help
 * The game's half of Tavern Control (Tequilas' Tavern and Game Hunter). It opens a named pipe on
 * this computer and does what the app sends; the app reads chat, takes payment
 * and decides what is allowed. Without the app running it does nothing.
 *
 * One JSON message per line:
 *   app  -> game  {"seq":1,"op":"start","id":7,"ms":20000,"args":"fx=drunk"}
 *                 op is start, stop or stopall
 *   game -> app   {"ack":1,"ok":true,"why":"","active":[7]}
 *                 {"playing":true,"active":[7]}   four times a second
 */
(() => {
    "use strict";

    const PIPE = "\\\\.\\pipe\\TavernControl.LookOutside";
    const FPS = 60;
    const MAX_PENDING = 5;
    // Only states the game itself removes when a battle ends.
    const CURSES = [6, 8, 118];             // Panic, Confusion, Nausea
    const BLESSINGS = [76, 116, 131, 169];  // Stam Regen, Overdrive, Nitro Boost, Invulnerable
    const SNACKS = [18, 19, 20, 21, 22, 23, 24, 25, 26, 27, 28];
    const LAUGHS = ["CannedLaugh1", "CannedLaugh2", "CannedLaugh3", "CannedLaugh4"];

    let frame = 0;              // counts only while the map or a battle is running
    let running = new Map();    // app's id -> { fx, ends }
    let scheduled = [];
    let pending = [];           // curses and blessings waiting for a battle round
    let nextLaugh = 0;

    const pick = list => list[Math.floor(Math.random() * list.length)];
    const isRunning = fx => [...running.values()].some(r => r.fx === fx);
    const later = (seconds, fn) => scheduled.push({ at: frame + seconds * FPS, fn });
    const sound = (name, volume = 90, pan = 0, pitch = 100) =>
        AudioManager.playSe({ name, volume, pan, pitch });

    const isPlaying = () => {
        const scene = SceneManager._scene;
        return (scene instanceof Scene_Map || scene instanceof Scene_Battle) && scene.isActive();
    };

    //--- Effects ------------------------------------------------------------
    // Throwing refuses the effect: the app then refunds whoever bought it.
    const instant = {
        knock() {
            const pan = pick([-70, 70]);
            sound("DoorKnock", 100, pan);
            later(2.5, () => sound("DoorKnock", 100, pan, 90));
            later(5, () => sound("DoorOpenCreaky", 90, pan));
        },
        behind() {
            const pan = pick([-80, 80]);
            sound("Monster_Breathing", 90, pan);
            later(4, () => sound("Monster_LowBreath", 100, -pan));
        },
        money(args) {
            const amount = Number(args.amount) || 0;
            if (amount < 0 && $gameParty.gold() <= 0) throw new Error("there's no money to take");
            $gameParty.gainGold(amount);
            sound(amount > 0 ? "Shop_Buy" : "CoinHitground", 80);
        },
        givesnack() {
            const options = SNACKS.map(id => $dataItems[id])
                .filter(item => $gameParty.numItems(item) < $gameParty.maxItems(item));
            if (!options.length) throw new Error("there's no room for more snacks");
            $gameParty.gainItem(pick(options), 1);
        },
        takesnack() {
            const options = SNACKS.map(id => $dataItems[id]).filter(item => $gameParty.numItems(item) > 0);
            if (!options.length) throw new Error("there are no snacks to take");
            $gameParty.loseItem(pick(options), 1);
        },
        heal(args) {
            const hurt = $gameParty.aliveMembers().filter(a => a.hp < a.mhp);
            if (!hurt.length) throw new Error("nobody is hurt");
            hurt.forEach(a => a.setHp(Math.min(a.mhp, a.hp + percentOf(a, args))));
        },
        hurt(args) {
            const members = $gameParty.aliveMembers().filter(a => a.hp > 1);
            if (!members.length) throw new Error("nobody can lose more health");
            // Never kills anyone.
            members.forEach(a => a.setHp(Math.max(1, a.hp - percentOf(a, args))));
        },
        curse: () => addPending("curse", CURSES),
        bless: () => addPending("bless", BLESSINGS)
    };

    const timed = {
        blackout() {
            sound("Blackout", 70);
            later(8, () => {
                if (isRunning("blackout")) sound("Monster_LowBreath", 80, pick([-60, 60]));
            });
        },
        laugh() {
            sound("CannedLaugh1", 70);
        },
        drunk() {},
        reverse() {},
        upsidedown() {},
        quake() {
            sound("ObjectCreak", 90);
        }
    };

    const percentOf = (actor, args) =>
        Math.max(1, Math.round((actor.mhp * (Number(args.percent) || 20)) / 100));

    function addPending(name, states) {
        if (pending.length >= MAX_PENDING) throw new Error("too many are waiting for a battle already");
        pending.push({ name, states });
    }

    function start(id, ms, args) {
        if (!isPlaying()) throw new Error("no game is being played");
        const fx = args.fx;
        if (Object.prototype.hasOwnProperty.call(timed, fx)) {
            if (isRunning(fx)) throw new Error("that's already going on");
            running.set(id, { fx, ends: frame + ((ms > 0 ? ms : 20000) * FPS) / 1000 });
            timed[fx]();
        } else if (Object.prototype.hasOwnProperty.call(instant, fx)) {
            instant[fx](args);
        } else {
            throw new Error("this version of the mod doesn't know that effect");
        }
    }

    function stopAll() {
        running.clear();
        scheduled = [];
        pending = [];
        updateScreen();
    }

    //--- Screen -------------------------------------------------------------
    // Done to the page, not with the game's own tint, shake and pictures, so
    // none of it can end up in a save.
    let shade = null;

    function updateScreen() {
        const canvas = Graphics._canvas;
        if (!canvas) return;
        const t = frame / FPS;
        const moves = [];
        let filter = "";
        if (isRunning("upsidedown")) moves.push("rotate(180deg)");
        if (isRunning("quake")) {
            moves.push(`translate(${(Math.random() - 0.5) * 16}px, ${(Math.random() - 0.5) * 16}px)`);
        }
        if (isRunning("drunk")) {
            moves.push(`rotate(${Math.sin(t * 1.3) * 2.5}deg) skewX(${Math.sin(t * 0.9) * 3}deg) scale(1.04)`);
            filter = `blur(${(0.6 + Math.sin(t * 2) * 0.6).toFixed(2)}px) hue-rotate(${Math.sin(t) * 35}deg)`;
        }
        canvas.style.transform = moves.join(" ");
        canvas.style.filter = filter;
        updateShade(canvas);
    }

    function updateShade(canvas) {
        if (!isRunning("blackout") || !isPlaying()) {
            if (shade) shade.style.display = "none";
            return;
        }
        if (!shade) {
            shade = document.createElement("div");
            shade.id = "tavernControlShade";
            shade.style.cssText = "position:fixed;pointer-events:none;z-index:5;";
            document.body.append(shade);
        }
        let x = 0.5;
        let y = 0.5;
        let dark = 0.6;
        if (SceneManager._scene instanceof Scene_Map) {
            x = $gamePlayer.screenX() / Graphics.width;
            y = ($gamePlayer.screenY() - 24) / Graphics.height;
            if (isRunning("upsidedown")) {
                x = 1 - x;
                y = 1 - y;
            }
            // Dialogue and choices stay readable.
            if (!$gameMessage.isBusy()) dark = 0.96;
        }
        if (Math.random() < 0.03) dark -= 0.25;
        const height = canvas.offsetHeight;
        Object.assign(shade.style, {
            display: "block",
            left: canvas.offsetLeft + "px",
            top: canvas.offsetTop + "px",
            width: canvas.offsetWidth + "px",
            height: height + "px",
            background:
                `radial-gradient(circle at ${x * 100}% ${y * 100}%, transparent ${height * 0.06}px, ` +
                `rgba(0,0,0,${dark}) ${height * 0.24}px)`
        });
    }

    //--- Hooks into the game ------------------------------------------------
    const _Scene_Base_update = Scene_Base.prototype.update;
    Scene_Base.prototype.update = function() {
        _Scene_Base_update.apply(this, arguments);
        if (isPlaying()) {
            frame++;
            for (const [id, r] of running) if (r.ends <= frame) running.delete(id);
            const due = scheduled.filter(s => s.at <= frame);
            scheduled = scheduled.filter(s => s.at > frame);
            due.forEach(s => s.fn());
        }
        updateScreen();
    };

    // Back at the title: nothing carries into the next game.
    const _Scene_Title_start = Scene_Title.prototype.start;
    Scene_Title.prototype.start = function() {
        stopAll();
        _Scene_Title_start.apply(this, arguments);
    };

    const _Game_Player_getInputDirection = Game_Player.prototype.getInputDirection;
    Game_Player.prototype.getInputDirection = function() {
        let direction = _Game_Player_getInputDirection.apply(this, arguments);
        if (direction > 0 && isRunning("reverse")) direction = 10 - direction;
        if (direction > 0 && isRunning("drunk") && Math.random() < 0.2) direction = pick([2, 4, 6, 8]);
        return direction;
    };

    const _Game_Battler_onDamage = Game_Battler.prototype.onDamage;
    Game_Battler.prototype.onDamage = function(value) {
        _Game_Battler_onDamage.apply(this, arguments);
        if (value > 0 && this.isActor() && isRunning("laugh") && frame >= nextLaugh) {
            nextLaugh = frame + 2 * FPS;
            sound(pick(LAUGHS), 80);
        }
    };

    // Before a round's commands are made: a state landing while the player is
    // choosing one could pull the action out from under the menu.
    const _BattleManager_startInput = BattleManager.startInput;
    BattleManager.startInput = function() {
        applyPending();
        _BattleManager_startInput.apply(this, arguments);
    };

    function applyPending() {
        if (!pending.length) return;
        const options = [];
        for (const actor of $gameParty.aliveMembers()) {
            for (const id of pending[0].states) {
                if ($dataStates[id].removeAtBattleEnd && actor.isStateAddable(id) && !actor.isStateAffected(id)) {
                    options.push({ actor, id });
                }
            }
        }
        if (!options.length) return;    // tried again next round
        pending.shift();
        const { actor, id } = pick(options);
        actor.addState(id);
    }

    //--- The app ------------------------------------------------------------
    const parseArgs = text => Object.fromEntries(String(text || "").split(",").map(p => p.split("=", 2)));

    function handle(message) {
        try {
            if (message.op === "start") start(message.id, message.ms, parseArgs(message.args));
            else if (message.op === "stop") running.delete(message.id);
            else if (message.op === "stopall") stopAll();
            else throw new Error("unknown command");
            return { ack: message.seq, ok: true, why: "" };
        } catch (e) {
            return { ack: message.seq, ok: false, why: e.message };
        }
    }

    const state = () => ({ playing: isPlaying(), active: [...running.keys()] });

    function listen() {
        const server = require("net").createServer(socket => {
            const send = data => socket.writable && socket.write(JSON.stringify(data) + "\n");
            const beat = setInterval(() => send(state()), 250);
            let buffer = "";
            socket.setEncoding("utf8");
            socket.on("data", chunk => {
                buffer += chunk;
                const lines = buffer.split("\n");
                buffer = lines.pop();
                for (const line of lines) {
                    try {
                        // With what is running now, so the app never goes by an older list.
                        send({ ...handle(JSON.parse(line)), active: state().active });
                    } catch (e) {
                        console.warn("TavernControl: unreadable message", e);
                    }
                }
            });
            socket.on("error", () => {});
            socket.on("close", () => {
                clearInterval(beat);
                stopAll();
            });
            send(state());
        });
        server.maxConnections = 1;
        server.on("error", e => console.warn("TavernControl: can't open its pipe", e));
        server.listen(PIPE);
    }

    window.TavernControl = { handle, state };
    if (typeof require === "function") listen();
})();
