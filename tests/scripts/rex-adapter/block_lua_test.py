"""Behavioral test of rex-adapter/block.lua against a stubbed `rex` API (needs `pip install lupa`).

Exit code 0 = all scenarios passed. Run: python block_lua_test.py <path-to-block.lua>
"""
import json
import sys

import lupa

BLOCK = sys.argv[1]


def to_lua(lua, value):
    if isinstance(value, dict):
        return lua.table_from({k: to_lua(lua, v) for k, v in value.items()})
    if isinstance(value, list):
        return lua.table_from([to_lua(lua, v) for v in value])
    return value


def detail_event(revision, subtasks):
    return {
        "type": "detail",
        "detail": {
            "taskId": "T1", "availability": "Readable", "inMyDay": True, "isWritable": True,
            "resourceRevision": revision,
            "projection": {"title": "Task", "status": {"label": "Todo"}, "priority": "p1", "type": "task",
                           "activeSubtasks": [{"text": s["text"]} for s in subtasks if not s["isCompleted"]],
                           "completedSubtasks": [{"text": s["text"]} for s in subtasks if s["isCompleted"]]},
            "subtasks": subtasks,
        },
    }


def sub(index, text, done=False, count=1):
    return {"index": index, "text": text, "textCount": count,
            "status": "done" if done else "todo", "isCompleted": done}


def make_block(detail_replies, complete_replies):
    lua = lupa.LuaRuntime(unpack_returned_tuples=True)
    calls = []

    def exec_(argv, _opts):
        argv = [argv[i] for i in range(1, len(argv) + 1)]
        calls.append(argv)
        queue = detail_replies if argv[1] == "detail" else complete_replies
        reply = queue.pop(0) if len(queue) > 1 else queue[0]
        return to_lua(lua, {"ok": True, "stdout": json.dumps(reply), "stderr": ""})

    def decode(text):
        return to_lua(lua, json.loads(text))

    lua.globals().pyexec = exec_
    lua.globals().pydecode = decode
    lua.execute("""
        captured = {}
        rex = {
          settings = { host_exe = 'host.exe', vault = 'v', ui_state_path = 'u' },
          json = { decode = pydecode },
          exec = function(argv, opts) return pyexec(argv, opts) end,
          block_type = function(def) captured.def = def end,
        }
    """)
    with open(BLOCK, encoding="utf-8") as f:
        lua.execute(f.read())
    block = lua.eval("""function()
        local self = { state = {}, cache = {}, redraw = function() end }
        captured.def.create(self)
        self.state.status = 'Live'
        self.state.rows = { { taskId = 'T1', title = 'Task', status = 'todo' } }
        return self
    end""")()
    return lua, block, calls


def rendered(lua, block):
    captured = {}
    frame = lua.eval("""function(capture)
        return { list = function(_, a) capture(a.items); return {} end }
    end""")(lambda items: captured.__setitem__("items", [items[i] for i in range(1, len(items) + 1)]))
    lua.eval("function(self, f) captured.def.draw(self, f) end")(block, frame)
    return captured["items"]


def press(lua, block, key):
    lua.eval("function(self, key) captured.def.keys[key](self) end")(block, key)


def open_and_select(lua, block, row_text):
    press(lua, block, "enter")
    items = rendered(lua, block)
    cursor = items.index(row_text) + 1
    block.state.detail_cursor = cursor


def flag(name, ok):
    print(("PASS " if ok else "FAIL ") + name)
    return ok


results = []

# Scenario 1: rows render and x completes the displayed Subtask with its index/text/revision.
lua, block, calls = make_block(
    [detail_event("rev1", [sub(0, "alpha"), sub(1, "beta"), sub(2, "done one", done=True)])],
    [{"type": "completion", "outcome": {"status": "Committed"}}],
)
open_and_select(lua, block, "  [ ] beta")
items = rendered(lua, block)
results.append(flag("subtask rows render", "  [ ] alpha" in items and "  [x] done one" in items))
press(lua, block, "x")
complete = [c for c in calls if c[1] == "complete"]
args = dict(zip(complete[0][2::2], complete[0][3::2])) if complete else {}
results.append(flag("x issues complete with displayed target",
                    len(complete) == 1 and args.get("--index") == "1" and args.get("--text") == "beta"
                    and args.get("--observed-revision") == "rev1" and args.get("--task-id") == "T1"
                    and args.get("--text-count") == "1"))

# Scenario 2: the list moved under the cursor (host re-read shows a different order); pressing x on
# a stale line must send what the cursor line shows at the revision it was read, never a re-pick.
lua, block, calls = make_block(
    [detail_event("rev1", [sub(0, "alpha"), sub(1, "beta")])],
    [{"type": "completion", "outcome": {"status": "Conflict"}}],
)
open_and_select(lua, block, "  [ ] alpha")
press(lua, block, "x")
complete = [c for c in calls if c[1] == "complete"]
args = dict(zip(complete[0][2::2], complete[0][3::2])) if complete else {}
results.append(flag("stale target keeps displayed index/text/revision",
                    args.get("--index") == "0" and args.get("--text") == "alpha" and args.get("--observed-revision") == "rev1"))
results.append(flag("conflict feedback shown, nothing retargeted",
                    "press x again" in (block.state.feedback or "") and len(complete) == 1))

# Scenario 3: a non-Subtask line and a completed row never issue a command.
lua, block, calls = make_block(
    [detail_event("rev1", [sub(0, "alpha"), sub(1, "fin", done=True)])],
    [{"type": "completion", "outcome": {"status": "Committed"}}],
)
open_and_select(lua, block, "  [x] fin")
press(lua, block, "x")
block.state.detail_cursor = 1
press(lua, block, "x")
results.append(flag("completed row / title line issue no command", not [c for c in calls if c[1] == "complete"]))

sys.exit(0 if all(results) else 1)
