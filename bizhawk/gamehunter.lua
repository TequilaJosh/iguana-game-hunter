-- ============================================================================
--  Game Hunter -- BizHawk connector
--  Lets chat set off effects in whatever game is running.
--
--  Setup:  Tools -> Lua Console -> Open Script -> pick this file.
--          Or launch:  EmuHawk.exe --lua=C:\path\to\gamehunter.lua  rom.nes
--
--  It talks to Game Hunter's overlay server on this machine. Nothing is
--  exposed to the internet: the only address it ever contacts is the one in
--  HOST below, and it is the emulator that calls out -- Game Hunter never
--  reaches in.
--
--  If Game Hunter isn't running, this script does nothing but idle quietly.
-- ============================================================================

-- 127.0.0.1, not "localhost": that name resolves to the IPv6 ::1 first on
-- Windows, and Game Hunter's server listens on IPv4 only -- so every single
-- poll would pay for a failed connection first, and the game would stutter.
local HOST = "http://127.0.0.1:3620"     -- change if you moved the overlay port
local SCRIPT_VERSION = 2
local PROTOCOL = 1

local URL = HOST .. "/game/poll"

-- Poll pacing. Every call out blocks emulation until it returns, so we poll a
-- few times a second when connected and back right off when nothing answers.
local POLL_FRAMES = 10
local IDLE_POLL_FRAMES = 180
local HTTP_TIMEOUT_MS = 250

-- Nominal frame rates, used only as a backstop so an effect still ends if Game
-- Hunter disappears mid-effect. The app ending it is the normal path.
local FPS = {
  NES = 60, SNES = 60, N64 = 60, GB = 60, GBC = 60, GBA = 60, SGB = 60,
  SMS = 60, GG = 60, GEN = 60, PCE = 60, PSX = 60, A26 = 60, A78 = 60,
  C64 = 50, ZXSpectrum = 50, AmstradCPC = 50,
}

-- ---------------------------------------------------------------------------
--  State
-- ---------------------------------------------------------------------------

local active = {}          -- id -> { id, name, args, ends_frame, def }
local active_order = {}    -- ids, oldest first (stable reporting order)
local finished = {}        -- ids finished since the last poll
local failed = {}          -- "id:reason" since the last poll
local connected = false
local drew_last_frame = false  -- did anything of ours go on screen last frame?
local next_poll = 0
local last_poll_clock = 0
local rewind_seconds = 0     -- 0 = the app hasn't asked us to keep rewind snapshots
local banner = nil         -- { text = , until_frame = }

local function log(msg)
  print("[Game Hunter] " .. tostring(msg))
end

local function fps()
  local id = "NULL"
  pcall(function() id = emu.getsystemid() end)
  return FPS[id] or 60
end

local function now() return emu.framecount() end

-- Wall-clock seconds, used only to make sure we still call home while the game
-- is crawling along at 2% speed -- at which point "every 10 frames" would be
-- once every quarter of a minute.
local function clock()
  local ok, t = pcall(os.time)
  if ok and type(t) == "number" then return t end
  return 0
end

-- Effect arguments arrive as "k=v,k=v" (or "-" for none).
local function parse_args(s)
  local t = {}
  if not s or s == "" or s == "-" then return t end
  for pair in string.gmatch(s, "([^,]+)") do
    local k, v = string.match(pair, "^%s*([^=]+)=(.*)$")
    if k then t[k:lower()] = v end
  end
  return t
end

local function arg_num(args, key, fallback)
  local v = tonumber(args[key] or "")
  if v == nil then return fallback end
  return v
end

-- ---------------------------------------------------------------------------
--  Effects: filled in by the sections below. Each entry may provide
--    start(st)  once, when the effect begins
--    frame(st)  every frame while it runs  (this is where input/draw effects live)
--    stop(st)   once, when it ends or is cancelled
--  An effect with no duration is instant: start() runs and it's done.
-- ---------------------------------------------------------------------------

local effects = {}

-- A banner over the game, so the room can see what just happened even if the
-- effect itself is subtle. Drawn on the client surface so it survives whatever
-- the game is doing.
effects.message = {
  start = function(st)
    banner = { text = st.args.text or st.name, until_frame = now() + math.floor(fps() * 3) }
  end,
}

-- A no-op the app uses to check the script is alive and listening.
effects.ping = { start = function(_) end }

-- ---------------------------------------------------------------------------
--  Controller effects
--
--  joypad.set() only touches the buttons named in the table it is given, and
--  only for the current frame -- so every one of these runs every frame while
--  it lasts, and they stack: a blocked button still blocks while the d-pad is
--  inverted. Analog sticks are left alone (BizHawk's Lua can set an axis but
--  not read one, so there is nothing to invert them against).
-- ---------------------------------------------------------------------------

-- Which pad an effect applies to. "p=2" in the args for player two.
local function pad_of(st) return math.floor(arg_num(st.args, "p", 1)) end

-- Up/down and left/right under the names the different cores use.
local DPAD_PAIRS = {
  { "Up", "Down" }, { "Left", "Right" },
  { "DPad U", "DPad D" }, { "DPad L", "DPad R" },
  { "D-Pad Up", "D-Pad Down" }, { "D-Pad Left", "D-Pad Right" },
}

-- ---------------------------------------------------------------------------
--  What the player is really pressing
--
--  joypad.get() can't be trusted for this. It reports what the game received,
--  and that includes our own joypad.set() from the frame before: swap left and
--  right through it and the next frame swaps them straight back, so the player
--  goes nowhere. (joypad.getimmediate() does the same.) So the player's own keys
--  are read with input.get() and matched against BizHawk's own controller
--  bindings (Config > Controllers) -- the same thing BizHawk does itself.
-- ---------------------------------------------------------------------------

local bindings = nil        -- "P1 Left" -> { {"Left"}, {"J1 POV1L"}, {"Shift", "X"} ... }
local bindings_for = nil    -- the system/game they were read for
local bindings_at = nil     -- the frame they were read on

-- A Lua table in the tests, a .NET Dictionary inside BizHawk.
local function dict_pairs(d)
  if type(d) == "table" then return pairs(d) end
  local e = d:GetEnumerator()
  return function()
    if e:MoveNext() then
      local kv = e.Current
      return kv.Key, kv.Value
    end
  end
end

-- A copy as a plain Lua table. Looking a key up in a .NET Dictionary from Lua costs
-- about 3 ms a time, but walking through one is nearly free -- so the whole config is
-- copied once (a few ms) and everything after that is plain Lua.
local function to_table(d)
  if type(d) == "table" then return d end
  local t = {}
  for k, v in dict_pairs(d) do t[k] = v end
  return t
end

-- "Left, J1 POV1L, Shift+X" -> { {"Left"}, {"J1 POV1L"}, {"Shift", "X"} }
local function parse_binding(text)
  local list = {}
  for part in string.gmatch(tostring(text or ""), "[^,]+") do
    local combo = {}
    for key in string.gmatch(part, "[^+]+") do
      key = string.match(key, "^%s*(.-)%s*$")
      if key and #key > 0 then table.insert(combo, key) end
    end
    if #combo > 0 then table.insert(list, combo) end
  end
  return list
end

-- The bindings for the controller this core uses: the set in the config that binds
-- the most of its buttons, and the smallest of those if several do (an NES pad's
-- buttons are all in the SNES set too, but the NES set is the smaller one). The
-- console's own switches -- Power, Reset -- have no binding, so don't count.
local function load_bindings()
  local ok, found = pcall(function()
    local all = client.getconfig().AllTrollers
    local _, every = pcall(joypad.getimmediate)    -- every button, "P1 " and all
    local wanted = {}
    for name, v in pairs(every or {}) do
      if type(v) == "boolean" then table.insert(wanted, name) end
    end
    if #wanted == 0 then return nil end

    local best, best_hits, best_size = nil, 0, math.huge
    for _, section in dict_pairs(all) do
      local map = to_table(section)
      local hits = 0
      for _, name in ipairs(wanted) do
        if map[name] ~= nil then hits = hits + 1 end
      end
      if hits > 0 and hits >= best_hits then
        local size = 0
        for _ in pairs(map) do size = size + 1 end
        if hits > best_hits or size < best_size then best, best_hits, best_size = map, hits, size end
      end
    end
    -- Not even the d-pad: this isn't the right set, so don't guess.
    if not best or best_hits < 4 then return nil end

    local out = {}
    for _, name in ipairs(wanted) do
      if best[name] ~= nil then out[name] = parse_binding(best[name]) end
    end
    return out
  end)
  if ok then return found end
  return nil
end

-- Read again when the game changes, and every ten seconds or so in case they rebind
-- (a few milliseconds each time, so it never shows).
local function current_bindings()
  local key = "?"
  pcall(function() key = tostring(emu.getsystemid()) .. "/" .. tostring(gameinfo.getromhash()) end)
  if bindings_for ~= key or bindings_at == nil or math.abs(now() - bindings_at) > 600 then
    bindings = load_bindings()
    bindings_for = key
    bindings_at = now()
  end
  return bindings
end

local function combo_held(combo, keys)
  for _, k in ipairs(combo) do
    if not keys[k] then return false end
  end
  return true
end

local function read_pad(st)
  local p = pad_of(st)
  local ok, pad = pcall(joypad.get, p)
  if not ok or type(pad) ~= "table" then return {} end

  local map = current_bindings()
  local okk, keys = pcall(input.get)
  if not map or not okk or type(keys) ~= "table" then return pad end   -- the best we can do

  local real = {}
  for name, v in pairs(pad) do
    local bound = (type(v) == "boolean") and (map["P" .. p .. " " .. name] or map[name]) or nil
    if bound == nil then
      real[name] = v
    else
      local down = false
      for _, combo in ipairs(bound) do
        if combo_held(combo, keys) then down = true break end
      end
      real[name] = down
    end
  end
  return real
end

local function write_pad(st, changes)
  pcall(joypad.set, changes, pad_of(st))
end

-- Buttons the core actually has, as a list -- for the effects that need to
-- pick one at random or clear the lot.
local function button_names(pad)
  local names = {}
  for k, v in pairs(pad) do
    if type(v) == "boolean" then table.insert(names, k) end
  end
  table.sort(names)   -- a stable order, so "random" is seeded fairly across cores
  return names
end

-- Match a button name the streamer typed ("a", "start") to what the core calls
-- it ("A", "Start"), so the args don't have to know the core's spelling.
local function resolve_button(pad, wanted)
  if not wanted or wanted == "" then return nil end
  local want = string.lower(wanted)
  for _, name in ipairs(button_names(pad)) do
    if string.lower(name) == want then return name end
  end
  -- Loose match: "a" shouldn't catch "Analog", but "dpad u" should find "DPad U".
  for _, name in ipairs(button_names(pad)) do
    if string.lower(name) == want:gsub("%s+", "") then return name end
  end
  return nil
end

effects.invert_controls = {
  frame = function(st)
    local pad = read_pad(st)
    local out = {}
    for _, pair in ipairs(DPAD_PAIRS) do
      local a, b = pair[1], pair[2]
      if pad[a] ~= nil or pad[b] ~= nil then
        out[a] = pad[b] == true
        out[b] = pad[a] == true
      end
    end
    write_pad(st, out)
  end,
}

effects.mirror_dpad = {
  frame = function(st)
    local pad = read_pad(st)
    local out = {}
    for _, pair in ipairs({ { "Left", "Right" }, { "DPad L", "DPad R" }, { "D-Pad Left", "D-Pad Right" } }) do
      local a, b = pair[1], pair[2]
      if pad[a] ~= nil or pad[b] ~= nil then
        out[a] = pad[b] == true
        out[b] = pad[a] == true
      end
    end
    write_pad(st, out)
  end,
}

effects.block_button = {
  start = function(st)
    st.button = resolve_button(read_pad(st), st.args.btn or "A")
    if not st.button then error("no button called " .. tostring(st.args.btn)) end
    banner = { text = "No " .. st.button .. " for you", until_frame = now() + math.floor(fps() * 2) }
  end,
  frame = function(st) write_pad(st, { [st.button] = false }) end,
}

effects.hold_button = {
  start = function(st)
    st.button = resolve_button(read_pad(st), st.args.btn or "B")
    if not st.button then error("no button called " .. tostring(st.args.btn)) end
  end,
  frame = function(st) write_pad(st, { [st.button] = true }) end,
}

effects.no_inputs = {
  frame = function(st)
    local pad = read_pad(st)
    local out = {}
    for _, name in ipairs(button_names(pad)) do
      -- Leave the console's own switches alone; this is about the controller.
      if name ~= "Reset" and name ~= "Power" then out[name] = false end
    end
    write_pad(st, out)
  end,
}

-- Random presses on top of whatever they're doing. Changes its mind a few
-- times a second rather than every frame, so it reads as "drunk" and not as
-- "every button at once".
effects.drunk = {
  start = function(st)
    st.hold_until = 0
    st.picked = {}
    st.every = math.max(2, math.floor(fps() / 6))
  end,
  frame = function(st)
    local pad = read_pad(st)
    local names = button_names(pad)
    if #names == 0 then return end
    if now() >= st.hold_until then
      st.picked = {}
      local how_many = math.random(1, 2)
      for _ = 1, how_many do
        local name = names[math.random(#names)]
        if name ~= "Reset" and name ~= "Power" then st.picked[name] = true end
      end
      st.hold_until = now() + st.every
    end
    write_pad(st, st.picked)
  end,
}

-- Everything they press arrives a few frames late. The pad is recorded each
-- frame and played back from the back of the queue.
effects.input_lag = {
  start = function(st)
    st.delay = math.max(1, math.floor(arg_num(st.args, "frames", 6)))
    st.history = {}
  end,
  frame = function(st)
    local pad = read_pad(st)
    local snapshot = {}
    for _, name in ipairs(button_names(pad)) do snapshot[name] = pad[name] == true end
    table.insert(st.history, snapshot)

    if #st.history > st.delay then
      local old = table.remove(st.history, 1)
      write_pad(st, old)
    else
      -- Still filling the buffer: nothing has arrived yet.
      local blank = {}
      for _, name in ipairs(button_names(pad)) do
        if name ~= "Reset" and name ~= "Power" then blank[name] = false end
      end
      write_pad(st, blank)
    end
  end,
}

-- The face buttons trade places with their partner: A with B, X with Y.
local BUTTON_PAIRS = { { "A", "B" }, { "X", "Y" } }

effects.swap_buttons = {
  start = function(st)
    local pad = read_pad(st)
    local any = false
    for _, pair in ipairs(BUTTON_PAIRS) do
      if pad[pair[1]] ~= nil and pad[pair[2]] ~= nil then any = true end
    end
    if not any then error("this controller has no A and B to swap") end
  end,
  frame = function(st)
    local pad = read_pad(st)
    local out = {}
    for _, pair in ipairs(BUTTON_PAIRS) do
      local a, b = pair[1], pair[2]
      if pad[a] ~= nil and pad[b] ~= nil then
        out[a] = pad[b] == true
        out[b] = pad[a] == true
      end
    end
    write_pad(st, out)
  end,
}

-- Pressed, let go, pressed again: a held button only jumps once, so it has to be
-- released between presses for the game to see each one.
effects.mash_button = {
  start = function(st)
    st.button = resolve_button(read_pad(st), st.args.btn or "A")
    if not st.button then error("no button called " .. tostring(st.args.btn)) end
    st.every = math.max(4, math.floor(arg_num(st.args, "every", 20)))
    st.hold = math.max(1, math.min(st.every - 2, math.floor(arg_num(st.args, "hold", 6))))
  end,
  frame = function(st)
    local t = (now() - st.started) % st.every
    write_pad(st, { [st.button] = t < st.hold })
  end,
}

-- The d-pad directions under the names the different cores use.
local DIRECTIONS = {
  up = { "Up", "DPad U", "D-Pad Up" },
  down = { "Down", "DPad D", "D-Pad Down" },
  left = { "Left", "DPad L", "D-Pad Left" },
  right = { "Right", "DPad R", "D-Pad Right" },
}
local OPPOSITE = { up = "down", down = "up", left = "right", right = "left" }

local function find_direction(pad, which)
  for _, name in ipairs(DIRECTIONS[which or ""] or {}) do
    if pad[name] ~= nil then return name end
  end
  return nil
end

-- One direction held down the whole time, and the way back taken away so the
-- game never sees both at once. "run=B" holds the run button as well.
effects.cant_stop = {
  start = function(st)
    local pad = read_pad(st)
    local which = string.lower(st.args.dir or "right")
    st.go = find_direction(pad, which)
    if not st.go then error("no direction called " .. tostring(st.args.dir)) end
    st.back = find_direction(pad, OPPOSITE[which])
    if st.args.run and st.args.run ~= "" then
      st.run = resolve_button(pad, st.args.run)
      if not st.run then error("no button called " .. tostring(st.args.run)) end
    end
  end,
  frame = function(st)
    local out = { [st.go] = true }
    if st.back then out[st.back] = false end
    if st.run then out[st.run] = true end
    write_pad(st, out)
  end,
}

local function draw_banner()
  if not banner then return end
  drew_last_frame = true
  if now() > banner.until_frame then banner = nil return end
  local ok = pcall(function()
    gui.use_surface("client")
    gui.drawBox(0, 0, 600, 22, 0xC0000000, 0xC0000000)
    gui.drawText(6, 3, banner.text, 0xFFFFFFFF, 0x00000000, 14)
  end)
  if not ok then banner = nil end
end

-- ---------------------------------------------------------------------------
--  Running effects
-- ---------------------------------------------------------------------------

-- A snapshot of the running ids, so a loop can stop effects without walking a
-- table that is changing underneath it.
local function copy_ids()
  local out = {}
  for _, id in ipairs(active_order) do table.insert(out, id) end
  return out
end

-- The order to run them in this frame: oldest first, except that anything that
-- repaints the whole picture (a flip) goes before everything else that draws.
local function run_order()
  local out, rest = {}, {}
  for _, id in ipairs(active_order) do
    local st = active[id]
    if st and st.def.first then table.insert(out, id) else table.insert(rest, id) end
  end
  for _, id in ipairs(rest) do table.insert(out, id) end
  return out
end

local function remember_order(id)
  for _, v in ipairs(active_order) do if v == id then return end end
  table.insert(active_order, id)
end

local function forget_order(id)
  for i, v in ipairs(active_order) do
    if v == id then table.remove(active_order, i) return end
  end
end

-- One line per failure on the wire, and ";" separates them, so neither may appear inside.
local function report_failure(id, err)
  local why = string.gsub(tostring(err), "[%c;]", " ")
  table.insert(failed, id .. ":" .. why)
end

local function stop_effect(id, report)
  local st = active[id]
  if not st then return end
  if st.def.stop then
    local ok, err = pcall(st.def.stop, st)
    if not ok then report_failure(id, err) end
  end
  active[id] = nil
  forget_order(id)
  if report ~= false then table.insert(finished, id) end
end

local function stop_all()
  for _, id in ipairs(copy_ids()) do stop_effect(id) end
  for id, _ in pairs(active) do stop_effect(id) end   -- belt and braces
  banner = nil
end

local function start_effect(id, name, seconds, args)
  local def = effects[name]
  if not def then
    report_failure(id, "unknown effect " .. tostring(name))
    return
  end

  -- Same effect twice = the new one replaces the old, rather than two copies
  -- fighting over the same button.
  for other, st in pairs(active) do
    if st.name == name and other ~= id then stop_effect(other) end
  end

  local st = {
    id = id, name = name, args = args, def = def,
    started = now(),
    ends_frame = seconds > 0 and (now() + math.ceil(seconds * fps())) or nil,
  }

  if def.start then
    local ok, err = pcall(def.start, st)
    if not ok then
      report_failure(id, err)
      return
    end
  end

  if st.ends_frame then
    active[id] = st
    remember_order(id)
  else
    table.insert(finished, id)   -- instant: done the moment it ran
  end
end

local function run_frame()
  -- BizHawk keeps a Lua drawing on screen until it is cleared, so whatever we drew
  -- last frame is wiped before anything is drawn again -- otherwise a blackout, the
  -- bars or the fog would stay put after their effect had ended.
  if drew_last_frame then
    pcall(gui.clearGraphics, "emucore")
    pcall(gui.clearGraphics, "client")
    drew_last_frame = false
  end
  for _, id in ipairs(run_order()) do
    local st = active[id]
    if st then
      -- Game Hunter keeps the real clock and says when to stop. Counting frames only takes
      -- over without it -- or if something is badly overdue -- because frames run fast
      -- whenever the game is sped up, and a ten-second star would be over in five.
      local due = st.ends_frame and now() >= st.ends_frame
      local overdue = st.ends_frame and now() >= st.started + (st.ends_frame - st.started) * 4
      if due and (not connected or overdue) then
        stop_effect(id)
      elseif st.def.frame then
        local ok, err = pcall(st.def.frame, st)
        if not ok then
          report_failure(id, err)
          stop_effect(id)
        end
      end
    end
  end
  draw_banner()
end

-- ---------------------------------------------------------------------------
--  Speed, sound and window
--
--  BizHawk's pause is no good to us: while the emulator is paused this script
--  stops running too, so nothing would ever un-pause it. "Freeze" is therefore
--  a crawl rather than a stop.
-- ---------------------------------------------------------------------------

local function set_speed(percent)
  pcall(client.speedmode, math.floor(percent))
end

local function speed_effect(default_percent)
  return {
    start = function(st) set_speed(arg_num(st.args, "percent", default_percent)) end,
    stop  = function(_) set_speed(100) end,
  }
end

effects.slow_mo = speed_effect(50)
effects.hyper = speed_effect(200)
effects.freeze = speed_effect(2)

effects.mute_game = {
  start = function(st)
    st.was_on = true
    pcall(function() st.was_on = client.GetSoundOn() end)
    pcall(client.SetSoundOn, false)
  end,
  stop = function(st) pcall(client.SetSoundOn, st.was_on ~= false) end,
}

local function window_effect(size)
  return {
    start = function(st)
      st.was = 2
      pcall(function() st.was = client.getwindowsize() end)
      pcall(client.setwindowsize, size)
    end,
    stop = function(st) pcall(client.setwindowsize, st.was or 2) end,
  }
end

effects.tiny_window = window_effect(1)
effects.huge_window = window_effect(5)

-- ---------------------------------------------------------------------------
--  Screen
--
--  Drawn on the emucore surface so it covers the game picture itself, and
--  redrawn every frame because Lua drawings don't outlive the frame they were
--  made on. Sizes are deliberately over-generous: there is no reliable way to
--  ask every core how big its picture is, and an oversized box simply clips.
-- ---------------------------------------------------------------------------

local SCREEN_W, SCREEN_H = 1024, 768

local function on_game_surface(draw)
  drew_last_frame = true
  pcall(function()
    gui.use_surface("emucore")
    draw()
  end)
end

effects.blackout = {
  frame = function(_)
    on_game_surface(function()
      gui.drawBox(-10, -10, SCREEN_W, SCREEN_H, 0xFF000000, 0xFF000000)
    end)
  end,
}

effects.censor = {
  frame = function(_)
    on_game_surface(function()
      gui.drawBox(-10, 70, SCREEN_W, 130, 0xFF000000, 0xFF000000)
      gui.drawBox(-10, 190, SCREEN_W, 240, 0xFF000000, 0xFF000000)
    end)
  end,
}

-- Smears that sit still rather than flickering: the pattern is chosen once,
-- when the effect starts.
effects.fog = {
  start = function(st)
    st.blobs = {}
    for _ = 1, 14 do
      local x = math.random(0, 360)
      local y = math.random(0, 260)
      local w = math.random(40, 120)
      local h = math.random(30, 90)
      table.insert(st.blobs, { x, y, x + w, y + h })
    end
  end,
  frame = function(st)
    on_game_surface(function()
      for _, b in ipairs(st.blobs) do
        gui.drawBox(b[1], b[2], b[3], b[4], 0x90303030, 0x90303030)
      end
    end)
  end,
}

effects.big_image = {
  start = function(st)
    st.path = st.args.path or ""
    if st.path == "" then error("no image path given") end
  end,
  frame = function(st)
    on_game_surface(function()
      gui.drawImage(st.path, arg_num(st.args, "x", 0), arg_num(st.args, "y", 0),
                    arg_num(st.args, "w", 256), arg_num(st.args, "h", 224))
    end)
  end,
}

-- How big the game's own picture is, in the emucore surface's pixels.
local function buffer_size()
  local w, h = 256, 224
  pcall(function()
    local bw, bh = client.bufferwidth(), client.bufferheight()
    if type(bw) == "number" and bw > 0 then w = bw end
    if type(bh) == "number" and bh > 0 then h = bh end
  end)
  return w, h
end

-- A dark ring between two radii, drawn as slices so every piece is a simple
-- four-cornered shape (a shape with a hole in it doesn't fill reliably).
-- "overlap" stretches each slice a little into the next, so no hairline of the
-- game shows through where two meet (only for nearly solid colours, where the
-- doubled-up strip can't be seen: solid black).
local function dark_ring(cx, cy, inner, outer, color, overlap)
  local n = 32
  local extra = overlap and 0.4 or 0
  for i = 0, n - 1 do
    local a1, a2 = i / n * 2 * math.pi, (i + 1 + extra) / n * 2 * math.pi
    local c1, s1, c2, s2 = math.cos(a1), math.sin(a1), math.cos(a2), math.sin(a2)
    gui.drawPolygon({
      { math.floor(cx + inner * c1), math.floor(cy + inner * s1) },
      { math.floor(cx + outer * c1), math.floor(cy + outer * s1) },
      { math.floor(cx + outer * c2), math.floor(cy + outer * s2) },
      { math.floor(cx + inner * c2), math.floor(cy + inner * s2) },
    }, 0, 0, 0x00000000, color)    -- no outline: neighbours would darken each other's edges
  end
end

-- Dark everywhere but a circle in the middle of the screen, fading in at the edge.
local DARK_STEPS = { { 1.00, 1.08, 0x40000000 }, { 1.08, 1.16, 0x80000000 },
                     { 1.16, 1.24, 0xC0000000 } }

effects.darkness = {
  frame = function(st)
    local w, h = buffer_size()
    local r = math.min(w, h) * math.max(5, math.min(80, arg_num(st.args, "size", 30))) / 100
    on_game_surface(function()
      for _, step in ipairs(DARK_STEPS) do
        dark_ring(w / 2, h / 2, r * step[1], r * step[2], step[3])
      end
      dark_ring(w / 2, h / 2, r * 1.24, w + h, 0xFF000000, true)
    end)
  end,
}

-- A pea-green wash over the picture.
effects.gameboy = {
  frame = function(_)
    on_game_surface(function()
      gui.drawBox(-10, -10, SCREEN_W, SCREEN_H, 0x808BAC0F, 0x808BAC0F)
    end)
  end,
}

-- Flipping the picture. Lua can't touch the picture directly, but it can take a
-- screenshot (about a millisecond) and draw it back over the game the other way
-- round. These run before anything else that draws, so a blackout or the fog
-- still lands on top of a flipped screen rather than under it.
--
-- BizHawk puts "screenshot saved" on screen for every one of those, so its
-- on-screen messages are switched off while a flip runs. A note on disk says
-- what they were, so they come back even if BizHawk closes mid-flip.
local TEMP_DIR = os.getenv("TEMP") or os.getenv("TMP") or "."
local GRAB_FILE = TEMP_DIR .. "/gamehunter-frame.png"
local MESSAGES_NOTE = TEMP_DIR .. "/gamehunter-messages.txt"
local grabbers = 0
local messages_were = true
local messages_back_at = nil

local function messages_off()
  grabbers = grabbers + 1
  if grabbers > 1 then return end
  if messages_back_at then
    messages_back_at = nil         -- still off from the last flip: nothing to save
    return
  end
  messages_were = true
  pcall(function() messages_were = client.getconfig().DisplayMessages ~= false end)
  pcall(function()
    local f = io.open(MESSAGES_NOTE, "w")
    f:write(messages_were and "on" or "off")
    f:close()
  end)
  pcall(client.displaymessages, false)
end

-- Not straight away: the "saved" messages from the last couple of seconds are
-- still queued, and would all pop up the moment messages came back on.
local function messages_on_soon()
  grabbers = math.max(0, grabbers - 1)
  if grabbers == 0 then messages_back_at = now() + math.floor(fps() * 3) end
end

local function messages_on_now()
  messages_back_at = nil
  pcall(client.displaymessages, messages_were)
  pcall(os.remove, MESSAGES_NOTE)
end

local function restore_messages_if_due()
  if messages_back_at and (now() >= messages_back_at or now() < messages_back_at - fps() * 10) then
    messages_on_now()
  end
end

-- Left over from a BizHawk that closed mid-flip.
pcall(function()
  local f = io.open(MESSAGES_NOTE, "r")
  if not f then return end
  local was = f:read("*a")
  f:close()
  messages_were = not string.find(was or "", "off", 1, true)
  messages_on_now()
end)

local function flip_effect(mirror, upside_down)
  return {
    first = true,
    start = function(st)
      st.cfg = nil
      pcall(function() st.cfg = client.getconfig() end)
      messages_off()
      st.grabbing = true
    end,
    frame = function(st)
      local w, h = buffer_size()
      -- With "capture OSD" ticked the screenshot would include our own flipped
      -- picture, and flip it straight back.
      local osd = false
      pcall(function() osd = st.cfg.ScreenshotCaptureOsd == true end)
      if osd then pcall(client.setscreenshotosd, false) end
      local ok = pcall(client.screenshot, GRAB_FILE)
      if osd then pcall(client.setscreenshotosd, true) end
      if not ok then error("BizHawk wouldn't take a screenshot") end
      pcall(gui.clearImageCache)     -- same file name every frame: don't draw a stale one
      on_game_surface(function()
        gui.drawImageRegion(GRAB_FILE, 0, 0, w, h,
          mirror and w or 0, upside_down and h or 0,
          mirror and -w or w, upside_down and -h or h)
      end)
    end,
    stop = function(st)
      if st.grabbing then
        st.grabbing = false
        messages_on_soon()
      end
    end,
  }
end

effects.flip_screen = flip_effect(false, true)
effects.mirror_screen = flip_effect(true, false)

-- ---------------------------------------------------------------------------
--  Savestates
--
--  These are in-memory core states, not the streamer's save slots -- chat can
--  never overwrite a save the streamer made by hand.
-- ---------------------------------------------------------------------------

local checkpoint = nil        -- the one chat set deliberately
local rewind_ring = {}        -- { frame = , id = }, oldest first
local last_rewind_snap = 0

local function drop_state(id)
  if id then pcall(memorysavestate.removestate, id) end
end

-- Keep a short history so "rewind" has somewhere to go. Only runs when the
-- streamer has turned rewind on, because every snapshot costs memory and a
-- moment of the frame.
local function keep_rewind_history()
  if rewind_seconds <= 0 then
    for _, snap in ipairs(rewind_ring) do drop_state(snap.id) end
    rewind_ring = {}
    return
  end

  local every = math.max(30, math.floor(fps() * 2))
  if now() - last_rewind_snap < every then return end
  last_rewind_snap = now()

  local ok, id = pcall(memorysavestate.savecorestate)
  if not ok or not id then return end
  table.insert(rewind_ring, { frame = now(), id = id })

  local keep = math.max(2, math.ceil(rewind_seconds / 2) + 1)
  while #rewind_ring > keep do
    local old = table.remove(rewind_ring, 1)
    drop_state(old.id)
  end
end

effects.checkpoint = {
  start = function(_)
    local ok, id = pcall(memorysavestate.savecorestate)
    if not ok or not id then error("couldn't snapshot the game") end
    drop_state(checkpoint)
    checkpoint = id
    banner = { text = "Checkpoint set", until_frame = now() + math.floor(fps() * 2) }
  end,
}

effects.load_checkpoint = {
  start = function(_)
    if not checkpoint then error("no checkpoint has been set") end
    pcall(memorysavestate.loadcorestate, checkpoint)
    banner = { text = "Back to the checkpoint", until_frame = now() + math.floor(fps() * 2) }
  end,
}

effects.rewind = {
  start = function(st)
    if rewind_seconds <= 0 then error("rewind is switched off") end
    if #rewind_ring == 0 then error("nothing to rewind to yet") end

    local want = now() - math.floor(arg_num(st.args, "seconds", rewind_seconds) * fps())
    local pick = rewind_ring[1]
    for _, snap in ipairs(rewind_ring) do
      if snap.frame <= want then pick = snap end
    end
    pcall(memorysavestate.loadcorestate, pick.id)
    banner = { text = "Rewind!", until_frame = now() + math.floor(fps() * 2) }
  end,
}

effects.reboot = {
  start = function(_)
    banner = nil
    pcall(client.reboot_core)
  end,
}

-- ---------------------------------------------------------------------------
--  Memory pokes (per-game, set up in Game Hunter against a ROM)
-- ---------------------------------------------------------------------------

local function parse_address(text)
  if not text then return nil end
  local hex = string.match(text, "^%s*0[xX](%x+)%s*$")
  if hex then return tonumber(hex, 16) end
  local plain = string.match(text, "^%s*(%x+)[hH]%s*$")
  if plain then return tonumber(plain, 16) end
  return tonumber(text)
end

local function mem_write(addr, value, size, domain, be)
  if size == 2 then
    if be then memory.write_u16_be(addr, value, domain) else memory.write_u16_le(addr, value, domain) end
  elseif size == 4 then
    if be then memory.write_u32_be(addr, value, domain) else memory.write_u32_le(addr, value, domain) end
  else
    memory.write_u8(addr, value, domain)
  end
end

local function mem_read(addr, size, domain, be)
  if size == 2 then
    if be then return memory.read_u16_be(addr, domain) else return memory.read_u16_le(addr, domain) end
  elseif size == 4 then
    if be then return memory.read_u32_be(addr, domain) else return memory.read_u32_le(addr, domain) end
  end
  return memory.read_u8(addr, domain)
end

-- Extra writes that ride along with the main one: "0x0076:0;0x0091:80". Same size,
-- domain and endianness as the poke itself -- enough to drop an object into a slot
-- (id, x, y) without needing a redeem per byte.
--
-- A value can also be read from somewhere else instead of typed: "0x0095:@0x0090+56"
-- means "whatever is at 0x0090, plus 56". That is how you put something in front of
-- the player without knowing where the player is.
--
-- Or it can move what is already there: "+100" and "-5" add and take away, "|0x20"
-- switches bits on and "~0x20" switches them off. An energy tank raises the maximum
-- (the poke itself) and the energy with it (an extra); an item is marked collected
-- and equipped in one go.
local function parse_more(text)
  local list = {}
  if not text then return list end
  for pair in string.gmatch(text, "[^;]+") do
    local a, v = string.match(pair, "^%s*([^:]+):(.+)%s*$")
    -- The address may be worked out when the effect fires ("$+0x13", see eval_address),
    -- so only its text is kept here; resolve_more turns it into a number.
    local addr = a and string.match(a, "^%s*(.-)%s*$")
    if addr and addr ~= "" and v then
      local src, sign, offset = string.match(v, "^%s*@([%w%x]+)%s*([%+%-]?)%s*(%d*)%s*$")
      if src then
        local from = parse_address(src)
        if from then
          local off = tonumber(offset) or 0
          if sign == "-" then off = -off end
          table.insert(list, { addr = addr, from = from, offset = off })
        end
      else
        local rel, num = string.match(v, "^%s*([%+%-|~])%s*(%S+)%s*$")
        local value = tonumber(num or v)
        if value then
          table.insert(list, { addr = addr, value = math.floor(value), rel = rel })
        end
      end
    end
  end
  return list
end

local function ceiling_for(size)
  return (size == 1 and 255) or (size == 2 and 65535) or 4294967295
end

-- An address worked out when the effect fires, for the games where what to write moves
-- about: "a random unit", "the first free spot in the bag", "this unit's character data".
--   $       the slot that was picked (see pick_slot), or the free spot "into" found
--   [x]     the four bytes at x, read as a pointer
--   {x}     the byte at x
--   ( ) + - *  and hex (0x..) or plain numbers
-- "[$]+0x1C" is "0x1C into whatever the picked unit points at"; "{[$]+4}*16+0x0203E885"
-- is a table indexed by the byte that pointer leads to.
local function eval_address(text, base, domain)
  local s, pos = text, 1
  local function skip() pos = string.find(s, "%S", pos) or (#s + 1) end
  local function bad() error("bad address: " .. tostring(text)) end
  local expr
  local function factor()
    skip()
    local c = string.sub(s, pos, pos)
    if c == "$" then
      if base == nil then error("this poke needs a slot picked first: " .. text) end
      pos = pos + 1
      return base
    elseif c == "(" or c == "[" or c == "{" then
      local close = (c == "(" and ")") or (c == "[" and "]") or "}"
      pos = pos + 1
      local v = expr()
      skip()
      if string.sub(s, pos, pos) ~= close then bad() end
      pos = pos + 1
      if c == "[" then return memory.read_u32_le(v, domain) end
      if c == "{" then return memory.read_u8(v, domain) end
      return v
    end
    local hex = string.match(s, "^0[xX](%x+)", pos)
    if hex then pos = pos + 2 + #hex; return tonumber(hex, 16) end
    local dec = string.match(s, "^%d+", pos)
    if dec then pos = pos + #dec; return tonumber(dec) end
    bad()
  end
  local function term()
    local v = factor()
    while true do
      skip()
      if string.sub(s, pos, pos) ~= "*" then return v end
      pos = pos + 1
      v = v * factor()
    end
  end
  expr = function()
    local v = term()
    while true do
      skip()
      local c = string.sub(s, pos, pos)
      if c == "+" then pos = pos + 1; v = v + term()
      elseif c == "-" then pos = pos + 1; v = v - term()
      else return v end
    end
  end
  local v = expr()
  skip()
  if pos <= #s then bad() end
  return math.floor(v)
end

local function resolve_address(text, base, domain)
  return parse_address(text) or eval_address(tostring(text), base, domain)
end

-- Extra writes whose address can't be read are left out, as they always were.
local function resolve_more(list, base, domain)
  local kept = {}
  for _, m in ipairs(list) do
    local ok, a = pcall(resolve_address, m.addr, base, domain)
    if ok and a then m.addr = a; table.insert(kept, m) end
  end
  for i = #list, 1, -1 do list[i] = nil end
  for i, m in ipairs(kept) do list[i] = m end
end

local function three(spec, what)
  local a, b, c = string.match(spec or "", "^%s*(.-)%s*:%s*([^:]-)%s*:%s*([^:]-)%s*$")
  if not a then error("bad " .. what .. ": " .. tostring(spec)) end
  return a, b, c
end

local function two_numbers(spec, fallback_b)
  if not spec or spec == "" then return nil end
  local a, b = string.match(spec, "^%s*([^:]+):([^:]+)%s*$")
  return parse_address(a or spec), parse_address(b or "") or fallback_b
end

-- "into": the first spot in a short list that holds nothing yet, starting at an
-- address worked out from the picked slot ("$+0x1E:2:5" is a unit's five items).
-- Returns nil when there's no room, or when the value is already in the list and
-- st.unique says it mustn't be twice (a skill a unit already has).
local function free_spot(st, base)
  local e, s2, n2 = three(st.args.into, "into")
  local start = resolve_address(e, base, st.domain)
  local stride, count = parse_address(s2), parse_address(n2)
  if not (stride and count) then error("bad into: " .. tostring(st.args.into)) end
  if st.inside_lo and (start < st.inside_lo or start >= st.inside_hi) then return nil end
  local found = nil
  for k = 0, count - 1 do
    local a = start + k * stride
    local ok, v = pcall(mem_read, a, st.size, st.domain, st.be)
    if not ok then return nil end
    if st.unique and v == st.want then return nil end
    if v == 0 and not found then found = a end
  end
  return found
end

-- "pick": choose one slot of a table ("FIRST:STRIDE:COUNT") when the effect fires.
--   pickmode=random  a random slot that's in use (the default)
--   pickmode=empty   the first slot that isn't
--   pickmode=remove  take a random slot's entry out and close the gap behind it, for
--                    lists the game expects to stay packed (an inventory, a supply)
-- A slot is in use when the "need" field ("OFFSET:SIZE", default the start of the slot
-- at the poke's size) isn't zero, and it is passed over when "skip" ("OFFSET:MASK")
-- finds any of those bits set (a fallen unit, one left out of the battle).
-- Returns the address $ stands for, or nil when the work is already done (remove).
local function pick_slot(st)
  local f, s, n = three(st.args.pick, "pick")
  local first, stride, count = parse_address(f), parse_address(s), parse_address(n)
  if not (first and stride and count) then error("bad pick: " .. tostring(st.args.pick)) end
  local need_off, need_size = two_numbers(st.args.need, st.size)
  need_off = need_off or 0
  need_size = need_size or st.size
  local skip_off, skip_mask = two_numbers(st.args.skip, 0)
  local mode = string.lower(st.args.pickmode or "random")

  local used = {}
  for i = 0, count - 1 do
    local b = first + i * stride
    local ok, v = pcall(mem_read, b + need_off, need_size, st.domain, st.be)
    local filled = ok and v ~= 0
    if mode == "empty" then
      if ok and not filled then return b end
    elseif filled then
      local keep = true
      if skip_off and skip_mask and skip_mask ~= 0 then
        local ok2, flags = pcall(mem_read, b + skip_off, 4, st.domain, st.be)
        keep = ok2 and (flags & skip_mask) == 0
      end
      if keep then table.insert(used, b) end
    end
  end
  if mode == "empty" then error("there's no room left") end
  if #used == 0 then error("there's nothing to pick from") end

  -- Shuffled, so "into" can move on to the next one when this one has no room.
  for i = #used, 2, -1 do
    local j = math.random(i)
    used[i], used[j] = used[j], used[i]
  end

  if mode == "remove" then
    local b = used[1]
    local last = first + (count - 1) * stride
    for a = b, last - 1 do
      memory.write_u8(a, memory.read_u8(a + stride, st.domain), st.domain)
    end
    for a = last, last + stride - 1 do memory.write_u8(a, 0, st.domain) end
    return nil
  end

  if st.args.into and st.args.into ~= "" then
    for _, b in ipairs(used) do
      local spot = free_spot(st, b)
      if spot then return spot end
    end
    error(st.unique and "everyone who could take it has it already, or no room" or "nobody has room for it")
  end
  return used[1]
end

-- Switching bits on or off: "or" and "clear".
local function bits(op, cur, value)
  if op == "or" then return cur | value end
  return cur & ~value
end

-- What an extra write puts down: a number, whatever is somewhere else right now, or
-- what is there already moved along.
local function more_value(m, st)
  if m.from == nil and m.rel == nil then return m.value end
  local ceiling = ceiling_for(st.size)
  local ok, cur = pcall(mem_read, m.from or m.addr, st.size, st.domain, st.be)
  if not ok then return nil end
  local v
  if m.rel == "|" then v = bits("or", cur, m.value)
  elseif m.rel == "~" then v = bits("clear", cur, m.value)
  elseif m.rel == "+" then v = cur + m.value
  elseif m.rel == "-" then v = cur - m.value
  else v = cur + m.offset end
  if v < 0 then v = 0 elseif v > ceiling then v = ceiling end
  return math.floor(v)
end

effects.write_mem = {
  start = function(st)
    st.size = math.floor(arg_num(st.args, "size", 1))
    if st.size ~= 1 and st.size ~= 2 and st.size ~= 4 then st.size = 1 end
    st.domain = st.args.domain
    st.be = st.args.be == "1"
    st.restore = st.args.restore == "1"
    st.hold = st.args.hold == "1"
    st.more = parse_more(st.args.more)

    local amount = math.floor(arg_num(st.args, "value", 0))
    local op = st.args.op or "set"

    -- A slot picked now ("a random unit", "the next free spot in the supply") is what $
    -- stands for in the addresses below. A remove has done all its work once picked.
    local base = nil
    if st.args.pick and st.args.pick ~= "" then
      st.unique = st.args.unique == "1"
      st.want = amount
      st.inside_lo, st.inside_hi = two_numbers(st.args.inside, nil)
      base = pick_slot(st)
      if base == nil then return end
    end
    st.addr = resolve_address(st.args.addr, base, st.domain)
    if not st.addr then error("bad address: " .. tostring(st.args.addr)) end
    resolve_more(st.more, base, st.domain)

    -- The old value is read before anything is written, so "put it back" means the
    -- value the game had, not one of our own.
    local ok_old, old = pcall(mem_read, st.addr, st.size, st.domain, st.be)
    if st.restore then st.old = ok_old and old or nil end
    for _, m in ipairs(st.more) do
      if st.restore then
        local ok_m, prev = pcall(mem_read, m.addr, st.size, st.domain, st.be)
        m.old = ok_m and prev or nil
      end
    end

    -- "add" and "sub" need what is there now: give a life, take a coin. The result is
    -- clamped so a counter can't wrap round to 255 lives or below zero.
    if op == "or" or op == "clear" then
      -- Bits: give an item without taking the others away, or take just that one.
      st.value = bits(op, ok_old and old or 0, amount) & ceiling_for(st.size)
    elseif op == "add" or op == "sub" then
      local cur = ok_old and old or 0
      local ceiling = ceiling_for(st.size)
      local target = (op == "add") and (cur + amount) or (cur - amount)
      local lo = math.floor(arg_num(st.args, "min", 0))
      local hi = math.floor(arg_num(st.args, "max", ceiling))
      if hi > ceiling then hi = ceiling end
      if target < lo then target = lo end
      if target > hi then target = hi end
      st.value = math.floor(target)
    else
      st.value = amount
    end

    local ok, err = pcall(mem_write, st.addr, st.value, st.size, st.domain, st.be)
    if not ok then error(tostring(err)) end
    for _, m in ipairs(st.more) do
      local v = more_value(m, st)
      -- A copied value is worked out once, here, so holding it doesn't drag the thing
      -- along behind the player for the whole effect.
      m.wrote = v
      if v ~= nil then pcall(mem_write, m.addr, v, st.size, st.domain, st.be) end
    end
  end,
  -- "hold" keeps writing, for the values a game rewrites every frame itself. It holds
  -- the value it worked out at the start, so "add 1" adds one life, not one a frame.
  frame = function(st)
    if st.hold then
      pcall(mem_write, st.addr, st.value, st.size, st.domain, st.be)
      for _, m in ipairs(st.more) do
        if m.wrote ~= nil then pcall(mem_write, m.addr, m.wrote, st.size, st.domain, st.be) end
      end
    end
  end,
  stop = function(st)
    if not st.restore then return end
    if st.old ~= nil then pcall(mem_write, st.addr, st.old, st.size, st.domain, st.be) end
    for _, m in ipairs(st.more) do
      if m.old ~= nil then pcall(mem_write, m.addr, m.old, st.size, st.domain, st.be) end
    end
  end,
}

-- ---------------------------------------------------------------------------
--  Hiding what the console draws (NES for now: BizHawk's layer switches are
--  per-core, and these are the two the NES core offers).
-- ---------------------------------------------------------------------------

local function layer_supported()
  return nes ~= nil and nes.setdispsprites ~= nil and nes.setdispbackground ~= nil
end

effects.no_sprites = {
  start = function(st)
    if not layer_supported() then error("this console has no sprite switch in BizHawk") end
    local ok, was = pcall(nes.getdispsprites)
    st.was = (not ok) and true or was
    nes.setdispsprites(false)
  end,
  stop = function(st)
    pcall(nes.setdispsprites, st.was == nil and true or st.was)
  end,
}

effects.no_background = {
  start = function(st)
    if not layer_supported() then error("this console has no background switch in BizHawk") end
    local ok, was = pcall(nes.getdispbackground)
    st.was = (not ok) and true or was
    nes.setdispbackground(false)
    -- QuickNES (BizHawk's quick NES core) has a sprite switch but no background one, and
    -- quietly ignores this. Say so, rather than charge chat for nothing.
    local ok2, still_on = pcall(nes.getdispbackground)
    if ok2 and still_on then
      error("this NES core can't hide the background -- in BizHawk pick Config > Cores > NES > NesHawk, then reload the game")
    end
  end,
  stop = function(st)
    pcall(nes.setdispbackground, st.was == nil and true or st.was)
  end,
}

-- ---------------------------------------------------------------------------
--  Talking to Game Hunter
-- ---------------------------------------------------------------------------

-- The names of the memory domains this core offers, sent once per game so the poke
-- editor can offer them instead of asking the streamer to guess. BizHawk returns
-- either a table or a newline-separated string, depending on the build.
local domains_for = nil

local function domain_list()
  local ok, list = pcall(memory.getmemorydomainlist)
  if not ok or list == nil then return nil end
  local names = {}
  if type(list) == "table" then
    for _, name in pairs(list) do
      if type(name) == "string" and #name > 0 then table.insert(names, name) end
    end
  else
    for name in string.gmatch(tostring(list), "[^\r\n]+") do
      if #name > 0 then table.insert(names, name) end
    end
  end
  if #names == 0 then return nil end
  -- Commas separate the list on the wire, so a domain with one in its name is skipped
  -- rather than split in half.
  local clean = {}
  for _, name in ipairs(names) do
    if not string.find(name, ",", 1, true) then table.insert(clean, name) end
  end
  return table.concat(clean, ",")
end

local function status_body()
  local sys, rom, game = "NULL", "", ""
  pcall(function() sys = emu.getsystemid() end)
  pcall(function() rom = gameinfo.getromhash() end)
  pcall(function() game = gameinfo.getromname() end)

  local ids = {}
  for _, id in ipairs(active_order) do table.insert(ids, tostring(id)) end

  local body = "v=" .. PROTOCOL .. "\nscript=" .. SCRIPT_VERSION ..
               "\nsys=" .. tostring(sys) ..
               "\nrom=" .. tostring(rom) ..
               "\ngame=" .. tostring(game) ..
               "\nframe=" .. tostring(now()) ..
               "\nactive=" .. table.concat(ids, ",")

  if #finished > 0 then
    local f = {}
    for _, id in ipairs(finished) do table.insert(f, tostring(id)) end
    body = body .. "\ndone=" .. table.concat(f, ",")
  end
  if #failed > 0 then
    body = body .. "\nfailed=" .. table.concat(failed, ";")
  end

  -- Once per game: which memory domains this core has. With no game loaded BizHawk runs
  -- NullHawk, which has none, and asking prints "NullHawk does not implement memory
  -- domains" to the Lua console on every poll (pcall can't hide it), so don't ask then.
  local key = tostring(sys) .. "/" .. tostring(rom)
  if domains_for ~= key and sys ~= nil and sys ~= "" and sys ~= "NULL" then
    local doms = domain_list()
    if doms then
      body = body .. "\ndoms=" .. doms
      domains_for = key
    end
  end

  return body .. "\n"
end

local function handle_reply(reply)
  if not reply or reply == "" then return false end

  local lines = {}
  for line in string.gmatch(reply, "([^\n]+)") do table.insert(lines, line) end
  if #lines == 0 then return false end

  local magic = string.match(lines[1], "^GH%s+(%d+)")
  if not magic then
    -- Something else is on that port, or the app is too old to know us.
    return false
  end
  if tonumber(magic) ~= PROTOCOL then
    log("Game Hunter speaks protocol " .. magic .. ", this script speaks " .. PROTOCOL ..
        " -- update the script from Game Hunter (Game Effects -> Save script).")
    return false
  end

  for i = 2, #lines do
    local line = lines[i]
    if line == "clear=1" then
      stop_all()
    elseif string.sub(line, 1, 5) == "poll=" then
      POLL_FRAMES = math.max(2, tonumber(string.sub(line, 6)) or POLL_FRAMES)
    elseif string.sub(line, 1, 7) == "rewind=" then
      rewind_seconds = math.max(0, tonumber(string.sub(line, 8)) or 0)
    elseif string.sub(line, 1, 2) == "C " then
      local id, name, secs, args = string.match(line, "^C%s+(%d+)%s+(%S+)%s+([%d%.]+)%s*(.*)$")
      if id then
        start_effect(tonumber(id), name, tonumber(secs) or 0, parse_args(args))
      end
    elseif string.sub(line, 1, 2) == "X " then
      local id = tonumber(string.match(line, "^X%s+(%d+)"))
      if id then stop_effect(id) end
    end
  end
  return true
end

-- One place decides whether we are talking to Game Hunter, so every way of
-- failing -- an error, an empty answer, something else sitting on the port --
-- is reported the same way and only once.
local function set_connected(flag)
  if flag == connected then return end
  connected = flag
  if flag then
    log("connected to Game Hunter.")
  else
    log("lost Game Hunter -- effects already running will still time out on their own.")
  end
end

-- BizHawk only turns its web client on when EmuHawk is started with --url_post (or
-- --url_get). Without it comm.httpPost hands back nothing at all, which looks exactly
-- like Game Hunter not being there -- so say which it is, once.
local told_about_flag = false

local function poll()
  local body = status_body()
  local ok, reply = pcall(comm.httpPost, URL, body)

  if ok and reply == nil and not told_about_flag then
    told_about_flag = true
    log("BizHawk's web connection is switched off, so Game Hunter can't hear this script.")
    log("Easiest fix: close BizHawk and use the Start BizHawk button in Game Hunter's Game Effects window.")
    log("Or add this to EmuHawk's shortcut, after the .exe:  --url_post=" .. URL)
  end

  if not ok or reply == nil or reply == "" then
    set_connected(false)
    return false
  end

  -- Only forget what we reported once it has actually been delivered.
  finished = {}
  failed = {}

  local good = handle_reply(reply)
  set_connected(good)
  return good
end

-- ---------------------------------------------------------------------------
--  Main loop
-- ---------------------------------------------------------------------------

pcall(function() comm.httpSetTimeout(HTTP_TIMEOUT_MS) end)

log("v" .. SCRIPT_VERSION .. " started. Talking to " .. URL)
log("Leave this script running while you stream.")

event.onexit(function()
  stop_all()
  pcall(function() client.speedmode(100) end)
  pcall(function() client.SetSoundOn(true) end)
  pcall(function() gui.clearGraphics() end)
  if messages_back_at then messages_on_now() end
  for _, snap in ipairs(rewind_ring) do drop_state(snap.id) end
  drop_state(checkpoint)
end)

while true do
  run_frame()
  restore_messages_if_due()
  keep_rewind_history()

  local due = now() >= next_poll
  if not due and connected and clock() ~= last_poll_clock then due = true end
  if due then
    local ok = poll()
    last_poll_clock = clock()
    next_poll = now() + (ok and POLL_FRAMES or IDLE_POLL_FRAMES)
  end

  emu.frameadvance()
end
