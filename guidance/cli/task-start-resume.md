# Find, start, or resume Task work

This guide is version-matched to the installed Glasswork component. Use its CLI operations when available; MCP-only hosts can use the equivalent tools listed below. Do not write Task Markdown directly.

## Discover and orient

Use the supported CLI commands:

```text
glasswork task list [--vault <vault-root>] --json
glasswork task search <query> [--vault <vault-root>] --json
glasswork task read <task-id> [--vault <vault-root>] --json
glasswork task context <task-id> [--depth 0-3] [--vault <vault-root>] --json
```

By default, `list` excludes Cancelled Tasks. `search` matches Title, Description, Notes, Subtasks, and tags; it does not search Artifact bodies. Treat a search result as a lead and read its Task before acting.

`task context` returns the Task's Description, Notes, Links, blockers, inline Subtasks, related child Tasks, committed Artifacts, Backlinks, and Resource Revision. Child context is bounded to depth 0–3 (default 1), with cycle protection. Artifact bodies are included only when the installed component's inline limits allow it; a listed Artifact without inline content is not permission to read the Vault file through the shell.

Keep the prose model intact: Description is stable framing, Notes are free-form working context, and Artifacts are separate agent-produced work-products. Do not replace Description or Notes to record progress. Preserve completed Subtasks and existing Notes when resuming.

## Starting work

Confirm that the selected Task is the one named by the invocation. Summarize its Title, status, Description, current Notes/progress, relevant relationships and blockers, and the next useful step. Respect the user's approval boundary: an app-generated start prompt authorizes orientation, not unrelated work or external actions. If the user has not already authorized implementation, ask which next step to begin.

For an active, unblocked Task that should move into progress, first read its current Resource Revision, then use:

```text
glasswork task status-update <task-id> --value in-progress --if-revision <resource-revision> --mutation-id <unique-id> [--vault <vault-root>] --json
```

Record a concise kickoff in Notes only when useful and authorized. If Notes already has a heading for today's date, append the entry without repeating the heading; otherwise include a `### YYYY-MM-DD` heading followed by the entry. Pass the resulting text as one `--value` argument, using the current shell's quoting syntax:

```text
glasswork task notes-update <task-id> --value "<dated entry and short plan>" --append --if-revision <resource-revision> --mutation-id <unique-id> [--vault <vault-root>] --json
```

Use the actual current date. Re-read before each write because each successful mutation advances the Task's Resource Revision. The `--append` operation preserves existing Notes and appends the supplied text as a paragraph.

Do not silently resume a Cancelled or Done Task. Do not bypass a Blocked Task or missing blocker details; explain the state and wait for an authorized decision. Status changes cannot transition a Task to `blocked` or `cancelled`; those lifecycle actions have separate guarded policies.

## Resuming work

Read `task context` before proposing a next step. Find the last dated entry in Notes and quote it verbatim to the user, then summarize existing completed and in-progress Subtasks, blockers, relationships, and relevant Artifact context. Ask whether that is the correct handoff and what to tackle next unless the user's prompt already supplies that authorization.

Resuming does not recreate completed Subtasks, reset Task status, erase Notes, or infer that the work is finished. Once authorized, continue the existing progress. Change Task status only if the user requested it and the Task lifecycle permits it. Append a resume note only when it adds useful durable context.

To mark an existing Subtask's status, use its zero-based index from the current Task read:

```text
glasswork task subtask-status <task-id> <index> --value in_progress --if-revision <resource-revision> --mutation-id <unique-id> [--vault <vault-root>] --json
```

Valid status values are `todo`, `in_progress`, `blocked`, `done`, and `dropped`. When blocking a Subtask, provide its blocker reason with `--blocker`; moving it out of `blocked` clears that reason:

```text
glasswork task subtask-status <task-id> <index> --value blocked --blocker "<reason>" --if-revision <resource-revision> --mutation-id <unique-id> [--vault <vault-root>] --json
```

Add a new Subtask only when the work genuinely needs a new step:

```text
glasswork task subtask-add <task-id> --value "<new Subtask title>" --if-revision <resource-revision> --mutation-id <unique-id> [--vault <vault-root>] --json
```

After every write, retain the returned outcome and current Resource Revision. On `conflict`, re-read Task context, reconcile the newer progress, and prepare a new request with a new mutation ID only if a write is still appropriate. On an uncertain result, retry the exact request with the same mutation ID; never reuse an ID for changed input. A `mutation_id_reused`, validation rejection, or missing precondition is not permission to switch transports.

## MCP-only equivalent

Use only tools available from the connected Glasswork MCP server:

- Discover: `list_tasks` or `search_tasks`.
- Read relevant context: `load_context` (including its Task, Subtasks, Artifact and Backlink data).
- Change Task status: `update_task` with `fields.status`.
- Add a Subtask: `add_subtask`.
- Change a Subtask: `update_subtask` (include `blocker` when setting status to `blocked`).
- Append Notes: `update_task` with a Notes append request.

For every existing-resource mutation, pass the Resource Revision from the latest managed read and a unique client-generated `mutation_id`. MCP and CLI both use the same managed mutation guarantees; do not write Markdown as a fallback.
