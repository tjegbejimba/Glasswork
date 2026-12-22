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

local function is_done(sub)
  return sub.isCompleted or sub.status == "done"
end

local function subtask_lines(lines, targets, title, subtasks, mark)
  if #subtasks == 0 then return end
  lines[#lines + 1] = ""
  lines[#lines + 1] = title
  for _, sub in ipairs(subtasks) do
    lines[#lines + 1] = "  " .. mark .. " " .. sub.text
    targets[#lines] = sub
  end
end

local function partition(subtasks)
  local active, done, dropped = {}, {}, {}
  for _, sub in ipairs(subtasks or {}) do
    if sub.status == "dropped" then dropped[#dropped + 1] = sub
    elseif is_done(sub) then done[#done + 1] = sub
    else active[#active + 1] = sub end
  end
  return active, done, dropped
end
local function detail_lines(state)
  local lines, targets = {}, {}
  local detail = state.detail
  if state.status ~= "Live" then
    lines[#lines + 1] = "(" .. state.status .. " - read-only)"
  end
  if state.detail_error then
    lines[#lines + 1] = "Cannot read this Task: " .. state.detail_error .. " (read-only)"
    return lines, {}
  end
  if not detail then
    lines[#lines + 1] = "Loading..."
    return lines, {}
  end
  if detail.availability ~= "Readable" then
    lines[#lines + 1] = (detail.message or "This Task cannot be read.") .. " (read-only)"
    return lines, {}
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
  -- Rows come from the host's targets (index, title count, status at this revision) because
  -- projection items carry no index; the cursor line is then exactly what gets sent.
  local active, done = partition(detail.subtasks)
  subtask_lines(lines, targets, "Subtasks", active, "[ ]")
  subtask_lines(lines, targets, "Completed", done, "[x]")
  local children = p.directChildren
  if children and #children > 0 then
    lines[#lines + 1] = ""
    lines[#lines + 1] = "Children"
    for _, child in ipairs(children) do lines[#lines + 1] = "  " .. child.title end
  end
  return lines, targets
end

local function new_command_id()
  local ok, id = pcall(function() return string.format("rex-%d-%d", os.time(), math.random(1, 2147483646)) end)
  return ok and id or tostring(os.clock())
end

local FEEDBACK = {
  Committed = "Completed.",
  AlreadyDone = "Already completed - nothing written.",
  Conflict = "Task changed - re-read; press x again on the Subtask you mean.",
  Ambiguous = "Several Subtasks share this title - complete it in Glasswork.",
  NotFound = "Subtask moved or removed - re-read; nothing written.",
  Rejected = "Glasswork refused the change - nothing written.",
}

-- Completes the Subtask on the cursor line, never "the Nth row": the host gets the Subtask's
-- index and exact title plus the revision this view was read at, and rereads before deciding.
-- A command id is kept while the outcome is unknown so pressing again reconciles, not repeats.
local function complete_key(self)
  local state = self.state
  if state.view ~= "detail" then return end
  if state.status ~= "Live" then
    state.feedback = "Not connected - read-only; nothing written."
    return self:redraw()
  end
  local detail = state.detail
  if not detail or detail.availability ~= "Readable" or detail.isWritable == false then
    state.feedback = "This Task is read-only."
    return self:redraw()
  end
  local _, targets = detail_lines(state)
  local sub = targets[state.detail_cursor]
  if not sub then
    state.feedback = "Move the cursor to a Subtask first."
    return self:redraw()
  end
  if sub.status == "dropped" or is_done(sub) then
    state.feedback = is_done(sub) and "Already completed." or "Dropped Subtasks cannot be completed."
    return self:redraw()
  end
  local revision = detail.resourceRevision
  local pending = state.pending
  if not (pending and pending.task == state.detail_id and pending.revision == revision
      and pending.index == sub.index and pending.text == sub.text) then
    pending = { task = state.detail_id, revision = revision, index = sub.index, text = sub.text, id = new_command_id() }
    state.pending = pending
  end
  local result = rex.exec({
    config.host_exe, "complete",
    "--vault", config.vault,
    "--ui-state-path", config.ui_state_path,
    "--task-id", state.detail_id,
    "--observed-revision", revision,
    "--command-id", pending.id,
    "--index", tostring(sub.index),
    "--text", sub.text,
    "--text-count", tostring(sub.textCount or 0),
  }, { timeout = 20 })
  local event = result and result.ok and decode(result.stdout) or nil
  if event and event.type == "completion" and event.outcome then
    state.pending = nil
    local status = event.outcome.status
    state.feedback = FEEDBACK[status] or event.outcome.message or ("Not applied: " .. tostring(status))
    local fresh = read_detail(state.detail_id)
    if fresh then state.detail, state.detail_error = fresh, nil end
  else
    local why = (event and event.message) or (result and result.stderr ~= "" and result.stderr) or "host unavailable"
    state.feedback = "Result unknown (" .. why .. ") - press x again to reconcile; it will not repeat."
  end
  self:redraw()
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
    local count = #(detail_lines(state))
    state.detail_cursor = math.min(math.max(1, state.detail_cursor + delta), math.max(1, count))
    state.feedback = nil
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
    x = complete_key,
    space = complete_key,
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
