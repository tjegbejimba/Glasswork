# Glasswork agent bootstrap

Prefer the installed `glasswork` CLI when shell execution is available. If it is unavailable, use Glasswork's MCP tools; an MCP-only host can read `glasswork://guidance/bootstrap` and the relevant workflow guide from its connected Glasswork MCP server.

Start with `glasswork --help`, `glasswork --version`, and `glasswork capabilities --json`. These discovery commands and `glasswork guide bootstrap` do not require a Vault. Use `glasswork guide plan-my-day` for the version-matched My Day planning workflow. Use `glasswork vault resolve --json` to inspect the selected Vault before a task operation. A missing or invalid Vault is a setup failure: configure one explicitly with `--vault <vault-root>` or set up Glasswork's normal Vault preference; task commands never create a Vault.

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
```

Read `glasswork guide task-read-update` for Task reads and Notes updates, and
`glasswork guide sprint-import` for import mappings, repeat-import behavior,
authorization, and reconciliation. The connected MCP server exposes those same
version-matched guides at `glasswork://guidance/task-read-update`,
`glasswork://guidance/sprint-import`, and `glasswork://guidance/plan-my-day`; its
manifest identifies the server version that supplied them.

Select transport based on availability or the host's explicit preference. A missing CLI or unavailable shell is a transport-access condition; a rejected operation, missing precondition, or permission boundary is an operation result and is not a reason to switch transports. If a write response is uncertain, reconcile using the same mutation identifier and a managed read/replay before deciding what to do; never blindly replay with a new identifier.

Capability reporting lists only operations and managed-write guarantees implemented by the installed version. It does not imply support for other Glasswork workflows.
