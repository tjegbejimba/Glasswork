-- Separate Rex plugin process: runs `Glasswork.Host.exe bridge` and forwards each JSON line to
-- the block. The block call is deferred with rex.after (never call block.method from inside the
-- stdout callback) and the bridge is stopped when the block closes.
local session = assert(rex.args.session_id)
local block = assert(rex.args.block_id)
local settings = assert(rex.settings)
local buffer = ""
local bridge

rex.on("block_closed", function(_, ev)
  if ev.block_id == block then
    if bridge then bridge:kill() end
    rex.stop(0)
  end
end)

bridge = assert(rex.exec.start({
  settings.host_exe, "bridge",
  "--vault", settings.vault,
  "--ui-state-path", settings.ui_state_path,
}, {
  stdout = function(chunk)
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
}))
