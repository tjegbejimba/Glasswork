# Glasswork Rex adapter (opt-in)

Shows the canonical, dismissal-aware My Day from the shared Glasswork host in a Rex block
(ADR 0029). Installing or updating Glasswork never edits your Rex config; this adapter is
loaded only if you add the snippet below yourself.

Files (shipped beside `Glasswork.exe` under `RexAdapter\`):

- `block.lua` - the read-only `local.glasswork.my_day` block.
- `bridge.lua` - runs `Host\Glasswork.Host.exe bridge` and pushes its JSON lines to the block.

Snippet for your own Rex `init.lua` (adjust `rex_exe` and the Vault path):

```lua
local glasswork = [[C:\Users\<you>\AppData\Local\Programs\Glasswork]]
rex.plugin{
  name = "glasswork",
  command = { rex_exe, "__internal", "lua-plugin", "--file", glasswork .. [[\RexAdapter\block.lua]], "--root", glasswork .. [[\RexAdapter]] },
  settings = {
    host_exe = glasswork .. [[\Host\Glasswork.Host.exe]],
    vault = [[C:\path\to\vault]],
    ui_state_path = [[C:\Users\<you>\AppData\Local\Glasswork\ui-state.json]],
  },
}
```

The bridge starts the host on demand and the host exits after its last client leaves. When the
host is unreachable or incompatible the block shows the state and stays read-only; it never reads
the Vault or UI state itself.

The bridge also accepts a `remove` JSON line on stdin (`commandId`, `observedDay`, `targets[]` of
`taskId`/`observedRevision`) and answers with an `outcome` line. While disconnected it answers
`Failed`; nothing is queued. The block itself has no dismissal key yet: it stays stale/read-only
until the Rex-side gesture is verified on a real Rex install.

Task Detail: `enter` (or `right`) opens the selected Task's detail and `escape` (`backspace`,
`left`) returns to the list with the same Task selected. Selection and the open Task are tracked by
Task id, never by row position, and scroll stays Rex-local across refreshes. The detail is the
shared Task Detail Projection read through `Glasswork.Host.exe detail --task-id <id>` (also
available as `openDetail`/`closeDetail` stdin lines on the bridge, which stream `detail` lines).
The block re-reads the open Task on every host change. A Task that leaves My Day stays open and is
marked "Not in My Day"; a missing or unreadable Task, or a stale connection, is shown as read-only.
Backlinks and artifacts are not part of the host detail.

Completing a Subtask: in the detail view put the cursor on a Subtask and press `x` (or `space`).
The block runs `Glasswork.Host.exe complete --task-id --observed-revision --command-id --index
--text --text-count` (also a `completeSubtask` stdin line on the bridge, answered by a
`completion` or `completionError` line). The command is "complete", never "toggle", and carries the
Subtask's index and exact title with the Task revision the detail was read at. The host applies it
only if that revision is current and the Subtask still sits there with that title; otherwise it
rereads and reports: already done (no write), changed (press again on what you mean), several
Subtasks with the same title (complete it in Glasswork), moved/removed, or refused. It never
retargets another Subtask. The feedback line shows the result. If the result is unknown (host lost
mid-write), pressing `x` again reuses the same command id, so the host replays the recorded
outcome instead of writing twice. Not connected or read-only Tasks never write. The key still
needs a walkthrough on a real Rex install (Mac) before it is considered verified.
## App updates

During an app update the host drains and the bridge exits; the block shows stale/read-only data and `bridge.lua` restarts the bridge with backoff (1s to 15s) until a compatible host is available, then the block takes a fresh snapshot. Writes re-enable only after any uncertain command is reconciled. Assumes Rex's `rex.exec.start` supports an `exit` callback (unverified; see the release-acceptance checklist).
