-- Ultimate Control Center v10.50.0: Automatic Watch Progress, Completion Telemetry & Global Media Key IPC
local mp = require 'mp'
local options = require 'mp.options'

local opts = { ucc_out = '', ucc_ext_audio = '', ucc_sec_slang = '' }
options.read_options(opts, 'ucc')

local last_write = 0
local max_pos = 0
local last_dur = 0
local saw_eof = false
local cur_path = ''

local function hash_name(s)
  local h = 5381
  for i = 1, #s do h = (h * 33 + string.byte(s, i)) % 2147483647 end
  return string.format('wt_%08x.json', h)
end

local function json_esc(s)
  s = tostring(s or '')
  s = s:gsub('\\', '\\\\'):gsub('"', '\\"'):gsub('\r', ''):gsub('\n', '')
  return s
end

local function flush(force, eof_flag)
  if opts.ucc_out == '' or cur_path == '' then return end
  if not cur_path:match('^%a:[/\\]') and not cur_path:match('^\\\\') then return end
  local now = os.time()
  if not force and (now - last_write) < 15 then return end
  last_write = now
  local pos = max_pos
  local dur = last_dur
  local pct = 0
  if dur > 10 then pct = math.min(100, (pos / dur) * 100) end
  if eof_flag or saw_eof then
    pct = 100
    eof_flag = true
  end
  if pos < 30 and not eof_flag then return end
  local fp = opts.ucc_out .. '/' .. hash_name(cur_path:lower())
  local f = io.open(fp, 'w')
  if not f then return end
  f:write(string.format('{"path":"%s","posSec":%.2f,"durSec":%.2f,"pct":%.2f,"eof":%s,"ts":%d}',
    json_esc(cur_path), pos, dur, pct, eof_flag and 'true' or 'false', now))
  f:close()
end

local function smart_next()
  local pl_count = mp.get_property_number('playlist-count', 1) or 1
  local pl_pos = mp.get_property_number('playlist-pos', 0) or 0
  if pl_count > 1 and pl_pos + 1 < pl_count then
    mp.commandv('playlist-next')
    mp.osd_message('Next Track / Episode')
    return
  end
  local ch_count = mp.get_property_number('chapters', 0) or 0
  local ch_cur = mp.get_property_number('chapter', -1) or -1
  if ch_count > 1 and ch_cur + 1 < ch_count then
    mp.commandv('add', 'chapter', 1)
    mp.osd_message(string.format('Chapter %d / %d', ch_cur + 2, ch_count))
    return
  end
  mp.commandv('seek', 15, 'relative')
  mp.osd_message('Forward +15s')
end

local function smart_prev()
  local ch_count = mp.get_property_number('chapters', 0) or 0
  local ch_cur = mp.get_property_number('chapter', -1) or -1
  if ch_count > 1 and ch_cur > 0 then
    mp.commandv('add', 'chapter', -1)
    mp.osd_message(string.format('Chapter %d / %d', ch_cur, ch_count))
    return
  end
  local pl_count = mp.get_property_number('playlist-count', 1) or 1
  local pl_pos = mp.get_property_number('playlist-pos', 0) or 0
  if pl_count > 1 and pl_pos > 0 then
    mp.commandv('playlist-prev')
    mp.osd_message('Previous Track / Episode')
    return
  end
  mp.commandv('seek', -15, 'relative')
  mp.osd_message('Rewind -15s')
end

local function smart_toggle()
  mp.commandv('cycle', 'pause')
  local paused = mp.get_property_bool('pause', false)
  mp.osd_message(paused and 'Paused' or 'Playing')
  flush(true, false)
end

local function smart_stop()
  mp.set_property_bool('pause', true)
  mp.commandv('write-watch-later-config')
  flush(true, false)
  mp.osd_message('Stopped (Progress Saved)')
end

mp.register_script_message('ucc-media-next', smart_next)
mp.register_script_message('ucc-media-prev', smart_prev)
mp.register_script_message('ucc-media-toggle', smart_toggle)
mp.register_script_message('ucc-media-stop', smart_stop)
mp.add_forced_key_binding('NEXT', 'ucc_key_next', smart_next)
mp.add_forced_key_binding('PREV', 'ucc_key_prev', smart_prev)
mp.add_forced_key_binding('STOP', 'ucc_key_stop', smart_stop)

mp.register_event('file-loaded', function()
  cur_path = mp.get_property('path', '')
  max_pos = 0
  last_dur = mp.get_property_number('duration', 0) or 0
  saw_eof = false
  if opts.ucc_ext_audio == '1' then
    local tracks = mp.get_property_native('track-list') or {}
    for _, tr in ipairs(tracks) do
      if tr.type == 'audio' and tr.external == true and tr.id then
        mp.set_property_number('aid', tr.id)
        break
      end
    end
  end
  if opts.ucc_sec_slang ~= '' then
    local wanted = {}
    for tok in string.gmatch(opts.ucc_sec_slang:lower(), '[^,]+') do
      wanted[tok] = true
    end
    local tracks = mp.get_property_native('track-list') or {}
    local prim_sid = mp.get_property_number('sid', -1) or -1
    for _, tr in ipairs(tracks) do
      if tr.type == 'sub' and tr.id and tr.id ~= prim_sid then
        local tl = tostring(tr.lang or ''):lower()
        local tt = tostring(tr.title or ''):lower()
        local matched = wanted[tl]
        if not matched then
          for w, _ in pairs(wanted) do
            if (tl ~= '' and tl:find(w, 1, true)) or (tt ~= '' and tt:find('.' .. w .. '.', 1, true)) then
              matched = true
              break
            end
          end
        end
        if matched then
          mp.set_property_number('secondary-sid', tr.id)
          mp.set_property_number('secondary-sub-pos', 8)
          break
        end
      end
    end
  end
end)

mp.observe_property('time-pos', 'number', function(_, v)
  if v and v > max_pos then max_pos = v end
  local d = mp.get_property_number('duration', 0) or 0
  if d > 0 then last_dur = d end
  if max_pos >= 30 then flush(false, false) end
end)

mp.observe_property('eof-reached', 'bool', function(_, v)
  if v then saw_eof = true; flush(true, true) end
end)

mp.register_event('end-file', function(ev)
  if ev and ev.reason == 'eof' then saw_eof = true end
  flush(true, saw_eof)
end)

mp.register_event('shutdown', function()
  flush(true, saw_eof)
end)
