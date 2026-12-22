-- Glasswork My Day block for Rex (opt-in). Read-only: it renders what the shared local host
-- sends (My Day snapshots from bridge.lua, Task Detail reads from `Glasswork.Host.exe detail`)
-- and keeps only Rex-local view state: which view, the selected/open Task id, and scroll. It
-- never reads Glasswork files and never targets a Task by row position.
local config = rex.settings or {}

local function decode(json)
  local ok, value = pcall(rex.json.decode, json)
  return ok and value or nil
end

local function index_of(rows, id)
  for i, row in ipairs(rows) do
    if row.taskId == id then return i end
  end
  return nil
end

-- The selected Task is tracked by id; the index is only derived for drawing. If the Task left the
-- list, the cursor stays near where it was without adopting another Task as "the" selection.
local function list_index(state)
  local i = state.selected_id and index_of(state.rows, state.selected_id)
  if i then return i end
  return math.min(math.max(1, state.selected), math.max(1, #state.rows))
end

local function read_detail(task_id)
  local result = rex.exec({
    config.host_exe, "detail", "--task-id", task_id,
    "--vault", config.vault,
    "--ui-state-path", config.ui_state_path,
  }, { timeout = 15 })
  if not result or not result.ok then
    return nil, (result and result.stderr ~= "" and result.stderr) or "host unavailable"
  end
  local event = decode(result.stdout)
  if event and event.type == "detail" then return event.detail end
  if event and event.type == "detailError" then return nil, event.message end
  return nil, "unreadable host reply"
end

local function subtask_lines(lines, title, subtasks, mark)
  if subtasks and #subtasks > 0 then
    lines[#lines + 1] = ""
    lines[#lines + 1] = title
    for _, sub in ipairs(subtasks) do lines[#lines + 1] = "  " .. mark .. " " .. sub.text end
  end
end

local function detail_lines(state)
  local lines = {}
  local detail = state.detail
  if state.status ~= "Live" then
    lines[#lines + 1] = "(" .. state.status .. " - read-only)"
  end
  if state.detail_error then
    lines[#lines + 1] = "Cannot read this Task: " .. state.detail_error .. " (read-only)"
    return lines
  end
  if not detail then
    lines[#lines + 1] = "Loading..."
    return lines
  end
  if detail.availability ~= "Readable" then
    lines[#lines + 1] = (detail.message or "This Task cannot be read.") .. " (read-only)"
    return lines
  end
  local p = detail.projection or {}
  if not detail.inMyDay then lines[#lines + 1] = "Not in My Day" end
  if detail.isWritable == false then lines[#lines + 1] = "(read-only Task)" end
  lines[#lines + 1] = p.title or state.detail_id
  lines[#lines + 1] = "[" .. ((p.status and p.status.label) or "") .. "]  " .. (p.priority or "") .. "  " .. (p.type or "")
  if p.parent and p.parent ~= "" then lines[#lines + 1] = "Parent: " .. p.parent end
  if p.description and p.description ~= "" then
    lines[#lines + 1] = ""
    for line in (p.description .. "\n"):gmatch("(.-)\r?\n") do lines[#lines + 1] = line end
  end
  subtask_lines(lines, "Subtasks", p.activeSubtasks, "[ ]")
  subtask_lines(lines, "Completed", p.completedSubtasks, "[x]")
  local children = p.directChildren
  if children and #children > 0 then
    lines[#lines + 1] = ""
    lines[#lines + 1] = "Children"
    for _, child in ipairs(children) do lines[#lines + 1] = "  " .. child.title end
  end
  return lines
end

local function open_detail(self)
  local state = self.state
  local id = state.selected_id
  if not id then
    local row = state.rows[list_index(state)]
    id = row and row.taskId
  end
  if not id then return end
  state.selected_id = id
  state.view = "detail"
  state.detail_id = id
  state.detail_cursor = 1
  self.cache.detail = nil
  state.detail, state.detail_error = read_detail(id)
  self:redraw()
end

local function close_detail(self)
  local state = self.state
  state.view = "list"
  state.detail_id, state.detail, state.detail_error = nil, nil, nil
  self:redraw()
end

local function move(self, delta)
  local state = self.state
  if state.view == "detail" then
    local count = #detail_lines(state)
    state.detail_cursor = math.min(math.max(1, state.detail_cursor + delta), math.max(1, count))
  else
    local i = math.min(math.max(1, list_index(state) + delta), math.max(1, #state.rows))
    state.selected = i
    state.selected_id = state.rows[i] and state.rows[i].taskId or nil
  end
  self:redraw()
end

local function open_key(self)
  if self.state.view == "list" then open_detail(self) end
end

local function back_key(self)
  if self.state.view == "detail" then close_detail(self) end
end

rex.block_type{
  name = "local.glasswork.my_day",
  title = "Glasswork My Day",
  create = function(self)
    local state = self.state
    state.selected = state.selected or 1
    state.status = state.status or "Connecting"
    state.rows = state.rows or {}
    state.view = state.view or "list"
    state.detail_cursor = state.detail_cursor or 1
  end,
  draw = function(self, frame)
    local state = self.state
    if state.view == "detail" then
      self.cache.detail = frame:list{
        items = detail_lines(state), selected = state.detail_cursor, last = self.cache.detail,
      }
      return
    end
    local items = {}
    for i, row in ipairs(state.rows) do
      items[i] = row.title .. "  [" .. row.status .. "]"
    end
    if #items == 0 then items[1] = "Nothing in My Day" end
    if state.status ~= "Live" then
      items[#items + 1] = "(" .. state.status .. " - read-only)"
    end
    self.cache.list = frame:list{ items = items, selected = list_index(state), last = self.cache.list }
  end,
  keys = {
    up = function(self) move(self, -1) end,
    down = function(self) move(self, 1) end,
    enter = open_key,
    right = open_key,
    escape = back_key,
    backspace = back_key,
    left = back_key,
  },
  methods = {
    apply = {
      description = "Apply a host event line (snapshot or connection state)",
      args = { line = "string" },
      run = function(self, args)
        local event = decode(args.line)
        if not event then return { applied = false } end
        local state = self.state
        if event.type == "snapshot" then
          state.rows = event.snapshot.today or {}
          state.status = "Live"
          local i = state.selected_id and index_of(state.rows, state.selected_id)
          if i then
            state.selected = i
          else
            state.selected = math.min(state.selected, math.max(1, #state.rows))
          end
        elseif event.type == "state" then
          state.status = event.state
          if event.reason then state.status = event.state .. ": " .. event.reason end
        end
        -- Any host change may touch the open Task (even one that left My Day), so re-read it by id.
        if state.view == "detail" and state.detail_id and (event.type == "snapshot" or event.type == "state") then
          local detail, err = read_detail(state.detail_id)
          if detail then
            state.detail, state.detail_error = detail, nil
          elseif not state.detail then
            state.detail_error = err
          end
        end
        self:redraw()
        return { applied = true }
      end,
    },
  },
}
