# Glasswork agent bootstrap

Prefer the installed `glasswork` CLI when shell execution is available. If it is unavailable, use Glasswork's MCP tools; an MCP-only host can read `glasswork://guidance/bootstrap` and the relevant workflow guide from its connected Glasswork MCP server.

Start with `glasswork --help`, `glasswork --version`, `glasswork capabilities --json`, and `glasswork guide manifest`. These discovery commands and `glasswork guide bootstrap` do not require a Vault. Use `glasswork vault resolve --json` to inspect the selected Vault before a task operation. A missing or invalid Vault is a setup failure: configure one explicitly with `--vault <vault-root>` or set up Glasswork's normal Vault preference; task commands never create a Vault.

The installed version reports its supported operations and managed-write guarantees. Task discovery, reads, and progress operations are available through `glasswork task list`, `glasswork task search`, `glasswork task read`, `glasswork task context`, and the guarded Task/Subtask update commands. It also exposes sprint-import Task mutations and bounded My Day planning evidence and guarded pin updates. Load the detailed, version-matched instructions only when needed:

- `glasswork guide task-read-update` for Task reads and Notes updates.
- `glasswork guide task-start-resume` for finding, orienting, starting, or resuming Task work.
- `glasswork guide wrap-up` for recording a handoff, managing Artifacts, parking work, or explicitly completing an eligible Task.
- `glasswork guide sprint-import` for guarded Task creation, updates, and ADO reconciliation.
- `glasswork guide plan-my-day` for My Day planning evidence and guarded changes.

The installed CLI reports the exact supported operation set with
`glasswork capabilities --json`. The sprint-import workflow uses guarded Task
discovery, creation, metadata updates, Notes updates, Link updates, and ADO
reconciliation. Read `glasswork guide sprint-import` before importing.

For any existing-Task write, read the Task immediately before mutation and use
its `resource_revision` with a fresh `mutation_id`. Creation requires
`--if-absent` and a stable caller-selected Task ID. Link and relationship
updates are managed mutations, not instructions to edit Markdown.

For planning, `glasswork my-day list`, `glasswork backlog list`,
`glasswork overdue list`, `glasswork task query`, and `glasswork task search`
provide bounded candidate evidence; `glasswork task my-day-set` and
`glasswork task my-day-toggle` apply guarded date-scoped My Day changes. These
commands do not autonomously rank or plan tasks. Read
`glasswork guide plan-my-day` for evidence limits, approvals, and recovery.

```text
glasswork task read <task-id> --json
glasswork task notes-update <task-id> --value <notes> --if-revision <resource-revision> --mutation-id <unique-id> --json
glasswork task list --json
glasswork task create <task-id> --fields-json <object> --if-absent --mutation-id <unique-id> --json
glasswork task update <task-id> --fields-json <object> --if-revision <resource-revision> --mutation-id <unique-id> --json
glasswork task link-add <task-id> --link-type ado --link-value <url> --if-revision <resource-revision> --mutation-id <unique-id> --json
glasswork task reconcile-ado <task-id> --ado-work-item-id <id> --state <exact-state> --if-revision <resource-revision> --mutation-id <unique-id> --json
glasswork task complete <task-id> --if-revision <resource-revision> --mutation-id <unique-id> --json
glasswork artifact get <task-id> <filename> --json
glasswork artifact add <task-id> <filename> --value <content> --if-absent --mutation-id <unique-id> --json
```

Read the relevant guide before the operation. For MCP-only hosts, read the matching `glasswork://guidance/task-read-update`, `glasswork://guidance/task-start-resume`, `glasswork://guidance/wrap-up`, `glasswork://guidance/sprint-import`, or `glasswork://guidance/plan-my-day` resource. Use only tools advertised by that connected MCP server.

Select transport based on availability or the host's explicit preference. A missing CLI or unavailable shell is a transport-access condition; a rejected operation, missing precondition, stale Resource Revision, or permission boundary is an operation result and is not a reason to switch transports. If a write response is uncertain, reconcile using the same mutation identifier and managed reads/replay before deciding what to do; never blindly replay with a new identifier.

Capability reporting lists only operations and managed-write guarantees implemented by the installed version. It does not imply support for other Glasswork workflows.
