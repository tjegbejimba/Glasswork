-- Separate Rex plugin process: runs `Glasswork.Host.exe bridge` and forwards each JSON line to
-- the block. The block call is deferred with rex.after (never call block.method from inside the
-- stdout callback) and the bridge is stopped when the block closes.
local session = assert(rex.args.session_id)
local block = assert(rex.args.block_id)
local settings = assert(rex.settings)
local buffer = ""
local bridge
local closed = false
local start

rex.on("block_closed", function(_, ev)
  if ev.block_id == block then
    closed = true
    if bridge then bridge:kill() end
    rex.stop(0)
  end
end)

-- The host bridge exits 0 while an app update holds the update lock, and also if the host dies.
-- Restart it with backoff so Rex reconnects to the replacement host (the block stays stale and
-- read-only meanwhile). ASSUMPTION (unverified in real Rex): rex.exec.start accepts an `exit` callback.
local delay = 1
function start()
  buffer = ""
  bridge = assert(rex.exec.start({
    settings.host_exe, "bridge",
    "--vault", settings.vault,
    "--ui-state-path", settings.ui_state_path,
  }, {
    stdout = function(chunk)
      delay = 1
      buffer = buffer .. chunk
      while true do
        local nl = buffer:find("\n", 1, true)
        if not nl then break end
        local line = buffer:sub(1, nl - 1):gsub("\r$", "")
        buffer = buffer:sub(nl + 1)
        rex.after(0, function()
          rex.call("block.method", {
            session_id = session, block_id = block, method = "apply", args = { line = line },
          })
        end)
      end
    end,
    stderr = function(chunk) io.stderr:write(chunk) end,
    exit = function()
      if closed then return end
      local wait = delay
      delay = math.min(delay * 2, 15)
      rex.after(wait * 1000, start)
    end,
  }))
end

start()