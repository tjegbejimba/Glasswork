# ADR 0029: Native Glasswork and Rex share an on-demand local host

## Status

Accepted. Not yet implemented.

## Context

Rex must work with the native window closed. A DevBox spike demonstrated an
external `rex.plugin` block on a Mac and live Vault updates. But a due Task
dismissed in native My Day still appeared in the CLI list. Watching Markdown
alone misses dismissals in [UI State](0001-ui-state-storage.md). Independent
clients would each have to reconcile those two sources.

## Decision

Bundle the host and an opt-in external `rex.plugin` adapter with the Windows
app. The first client starts one host for the user's Vault on the DevBox.
Both clients connect to the same local endpoint, restricted to that Windows
user. The Mac talks only to Rex. The host exits when idle after the last
client leaves and pending work finishes.

Move **My Day, Task Detail reads and Subtask completion** behind one interface.
Native uses it even without Rex, preserving existing screens and gestures.
Reuse the [Task Detail Projection](0026-session-task-set-canvas.md). Other
native operations, the [CLI](0028-cli-workflow-guidance.md) and
[MCP](0007-mcp-server.md) keep their existing paths.

- Keep the Vault authoritative for Tasks. Compute My Day from the Vault and
  DevBox-local UI State. Coordinate managed writes, push updates after commit
  and refresh on outside changes to either store. Direct Vault edits remain
  supported; detect conflicts rather than promise serialization with outside
  writers.
- Treat [removing a Task from My Day](0013-my-day-date-scoped-pins.md) as
  one recoverable action. When both clearing `my_day` and saving a dismissal
  are required, report success only after both persist. Resume interrupted
  work only on the same day with the expected Task state; otherwise refresh
  and report a conflict. In Rex, keep the open Task marked "Not in My Day".
- A direct completion submits immediately. The host checks the Task's
  Resource Revision and mutation ID. On conflict, refresh. If the same
  Subtask is clearly already done, no write is needed; otherwise require a
  fresh action. Never retarget by row number.
- Copilot, not the host, obtains approval in the conversation for each
  agent write. Reuse approval only after a fresh read proves the same
  unambiguous target and operation.

The host enforces only preconditions (Resource Revision, exact Subtask
identity, mutation ID); it does not model approval. In practice a Copilot
approval for "complete this Subtask" carries over to a retry only when a
fresh read of the Task shows that exact Subtask still present, unique by
title, and still open. A stale, moved, duplicated or missing target
needs a new approval.

## Consequences

No direct fallback or offline write queue. On disconnect, Rex shows stale
data read-only; native preserves drafts and pauses only affected actions.
Reconnect automatically. Reconcile uncertain writes by mutation ID and fetch
a fresh snapshot after reconnect or missed updates before enabling writes.
App updates drain writes and reconnect clients; incompatible versions require
an explicit restart or update. The updater holds an update lock, asks hosts
to drain (bounded timeout, failure leaves the old install running), and waits
for them to exit before moving the install directory, because a running
`Glasswork.Host.exe` would block the move.

First prove that Rex starts alone, native joins and dismisses a due Task,
and Rex reflects the dismissal live and after reconnect. Then prove guarded
completion from Task Detail. The first target is Mac Rex with native Windows
Glasswork; Windows Rex rendering is not a prerequisite.
