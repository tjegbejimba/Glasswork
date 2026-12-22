-- Glasswork My Day block for Rex (opt-in). Read-only: it renders the snapshot pushed by
-- bridge.lua and keeps only selection state locally. It never reads Glasswork files.
local config = rex.settings or {}

local function decode(json)
  local ok, value = pcall(rex.json.decode, json)
  return ok and value or nil
end

rex.block_type{
  name = "local.glasswork.my_day",
  title = "Glasswork My Day",
  create = function(self)
    self.state.selected = self.state.selected or 1
    self.state.status = self.state.status or "Connecting"
    self.state.rows = self.state.rows or {}
  end,
  draw = function(self, frame)
    local items = {}
    for i, row in ipairs(self.state.rows) do
      items[i] = row.title .. "  [" .. row.status .. "]"
    end
    if #items == 0 then items[1] = "Nothing in My Day" end
    if self.state.status ~= "Live" then
      items[#items + 1] = "(" .. self.state.status .. " - read-only)"
    end
    self.cache.list = frame:list{ items = items, selected = self.state.selected, last = self.cache.list }
  end,
  keys = {
    up = function(self)
      self.state.selected = math.max(1, self.state.selected - 1)
      self:redraw()
    end,
    down = function(self)
      self.state.selected = math.min(math.max(1, #self.state.rows), self.state.selected + 1)
      self:redraw()
    end,
  },
  methods = {
    apply = {
      description = "Apply a host event line (snapshot or connection state)",
      args = { line = "string" },
      run = function(self, args)
        local event = decode(args.line)
        if not event then return { applied = false } end
        if event.type == "snapshot" then
          self.state.rows = event.snapshot.today or {}
          self.state.status = "Live"
          self.state.selected = math.min(self.state.selected, math.max(1, #self.state.rows))
        elseif event.type == "state" then
          self.state.status = event.state
          if event.reason then self.state.status = event.state .. ": " .. event.reason end
        end
        self:redraw()
        return { applied = true }
      end,
    },
  },
}
