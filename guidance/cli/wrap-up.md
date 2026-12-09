# Wrap up Glasswork Task work

This guide is version-matched to the installed Glasswork component. Use the CLI
when available; MCP-only hosts can use the equivalent tools below. Wrapping up
records a handoff. It does not by itself complete a Task.

## Re-read before writing

Read the current Task and its context before preparing a handoff:

```text
glasswork task read <task-id> [--vault <vault-root>] --json
glasswork task context <task-id> [--depth 0-3] [--vault <vault-root>] --json
```

Use the returned Resource Revision for each guarded write. Review the current
Notes, Subtasks, blockers, relationships, and Artifacts. Do not infer completion
from an elapsed session or from a useful deliverable.

Keep the prose model intact:

- **Description** is stable framing; do not replace it with a session summary.
- **Notes** are working context and handoff history. Append the concise outcome,
  remaining work, and follow-ups without deleting or rewriting unrelated Notes.
- **Artifacts** are separate agent-produced work-products, not editable Task
  prose. Create or retrieve them only through the supported operations.

## Record the handoff

Use `task notes-update` with `--append` to add a concise dated entry. Refresh the
Task read and Resource Revision before each write:

```text
glasswork task notes-update <task-id> --value "### YYYY-MM-DD
Wrapped up: <what changed and what remains>. <Artifact filenames, if any>." --append --if-revision <resource-revision> --mutation-id <unique-id> [--vault <vault-root>] --json
```

Do not append an empty date heading if the note adds no useful context. Preserve
completed and unfinished Subtasks as they are; change a Subtask only when its
actual work state changed. Do not mark unfinished Subtasks done to make the
parent appear complete.

## Store or retrieve a deliverable

Use a task-owned Artifact for a standalone document that future work should
re-read. The managed creation operation accepts text Artifact kinds and returns
the todo-relative path, kind, size, inline decision, and Resource Revision:

```text
glasswork artifact add <task-id> <filename> --value "<complete artifact content>" --if-absent --mutation-id <unique-id> [--vault <vault-root>] --json
```

For an existing Artifact, read it first and use its current
`resourceRevision` with `--mode overwrite` and `--if-revision`:

```text
glasswork artifact get <task-id> <filename> [--vault <vault-root>] --json
glasswork artifact add <task-id> <filename> --value "<replacement content>" --mode overwrite --if-revision <artifact-resource-revision> --mutation-id <unique-id> [--vault <vault-root>] --json
```

Use `artifact get` when a listed Artifact was not inlined in Task context. Keep
filenames simple and place each deliverable under the owning Task. The managed
operation rejects path traversal, unsupported/binary content, missing
preconditions, stale revisions, and conflicting creates. Do not write Task or
Artifact files directly with the shell, an editor, or another transport as a
fallback. If an Artifact kind is not supported by this operation, explain the
limitation rather than bypassing managed writes.

After an uncertain write, retry the exact request with the same mutation ID or
reconcile its outcome before creating a new request. For a conflict, read the
latest Task/Artifact state, incorporate the intervening change, and use a new
mutation ID only if another write is still appropriate. A rejection is not a
reason to switch transports.

## Park unfinished work or explicitly complete it

For parked, interrupted, or handed-off work, append the handoff and leave the
Task and unfinished Subtasks in their current states. Do not invoke completion.

Only mark work done after the user explicitly confirms completion. Check that
the Task is eligible under the existing lifecycle rules and that every
Subtask is genuinely done, dropped with its reason recorded, or explicitly
carried forward. A cancelled Task must be restored first; a blocked Task
missing blocker details must be repaired first. Explain any unresolved work
instead of completing the parent.

After confirmation, re-read the Task and complete it with its current Resource
Revision:

```text
glasswork task complete <task-id> --if-revision <resource-revision> --mutation-id <unique-id> [--vault <vault-root>] --json
```

Completion changes the Task status through the shared managed lifecycle
operation, records the existing completion timestamp behavior, and returns the
Task's current path relative to `wiki/todo`. It does **not** move the Task into `done/`,
create an archive rule, or mark Subtasks done. Preserve the location returned by
the operation unless a separately approved workflow provides a permitted
managed move.

## MCP-only equivalent

Use only the connected Glasswork MCP server:

- Read Task/progress: `get_task` and `load_context`.
- Append Notes: `update_task` with a Notes append and the current Task Resource
  Revision.
- Create an Artifact: `add_artifact` with `mutation_id` and `if_absent: true`.
- Replace an Artifact: `get_artifact` first, then `add_artifact` in overwrite
  mode with its current Artifact Resource Revision and a new mutation ID.
- Explicit completion after confirmation: `complete_task` with the latest Task
  Resource Revision and a unique mutation ID.

The CLI and MCP adapters share these guarded operations and outcomes. Do not
replay through another transport after a rejected write, and never write
Task/Artifact Markdown directly.
