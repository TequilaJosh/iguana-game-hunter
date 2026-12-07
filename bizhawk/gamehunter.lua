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

local HOST = "http://localhost:3620"     -- change if you moved the overlay port
local SCRIPT_VERSION = 1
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
local next_poll = 0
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

local function draw_banner()
  if not banner then return end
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

local function remember_order(id)
  for _, v in ipairs(active_order) do if v == id then return end end
  table.insert(active_order, id)
end

local function forget_order(id)
  for i, v in ipairs(active_order) do
    if v == id then table.remove(active_order, i) return end
  end
end

local function stop_effect(id, report)
  local st = active[id]
  if not st then return end
  if st.def.stop then
    local ok, err = pcall(st.def.stop, st)
    if not ok then table.insert(failed, id .. ":" .. tostring(err)) end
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
    table.insert(failed, id .. ":unknown effect " .. tostring(name))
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
      table.insert(failed, id .. ":" .. tostring(err))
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
  for _, id in ipairs(copy_ids()) do
    local st = active[id]
    if st then
      if st.ends_frame and now() >= st.ends_frame then
        stop_effect(id)
      elseif st.def.frame then
        local ok, err = pcall(st.def.frame, st)
        if not ok then
          table.insert(failed, id .. ":" .. tostring(err))
          stop_effect(id)
        end
      end
    end
  end
  draw_banner()
end

-- ---------------------------------------------------------------------------
--  Talking to Game Hunter
-- ---------------------------------------------------------------------------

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

local function poll()
  local body = status_body()
  local ok, reply = pcall(comm.httpPost, URL, body)

  if ok and reply then
    -- Only clear the reports once they've actually been delivered.
    finished = {}
    failed = {}
    local good = handle_reply(reply)
    if good and not connected then
      connected = true
      log("connected to Game Hunter.")
    elseif not good then
      connected = false
    end
    return good
  end

  if connected then
    log("lost Game Hunter -- effects will keep running until they time out.")
    connected = false
  end
  return false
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
end)

while true do
  run_frame()

  if now() >= next_poll then
    local ok = poll()
    next_poll = now() + (ok and POLL_FRAMES or IDLE_POLL_FRAMES)
  end

  emu.frameadvance()
end
