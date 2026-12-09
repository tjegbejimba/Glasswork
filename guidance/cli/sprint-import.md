# Import and reconcile an ADO sprint

The installed Glasswork component is authoritative for this guide's version.
On a CLI host, run `glasswork capabilities --json`; on an MCP-only host, call
`get_capabilities` and inspect the available tool schemas. This workflow requires
`task.list`, `task.read`, `task.create`, `task.update`, `task.notes.update`,
`task.link.add`, and `task.ado.reconcile`. If an operation or named guarantee is
missing, report the limitation instead of emulating it with direct Vault edits.

ADO evidence collection stays in the user's existing ADO tools and authority
boundary. The CLI has no ADO credentials, network integration, or source-system
mutation capability.

## Resolve the sprint and collect evidence

Keep the existing workflow configuration:

```text
ORGANIZATION: msazure
PROJECT: One
ITERATION_PATTERN: One\FY*\Q*\2Wk\*
USER: authenticated identity (@Me)
```

Use the existing ADO tool to enumerate the iteration tree and choose the single
leaf matching `One\FY*\Q*\2Wk\*` whose start and finish dates contain today.
Record its exact iteration path, leaf name (without a displayed date suffix),
and finish date as `SPRINT_PATH`, `SPRINT_LEAF`, and `SPRINT_END`. If there is no
single match, stop and report that the sprint could not be resolved; never
guess a stale sprint.

Query the ADO tool for every assigned work item in that exact sprint:

```text
System.AssignedTo = @Me
AND System.IterationPath = '<SPRINT_PATH>'
AND System.State <> 'Removed'
AND System.WorkItemType IN ('Task', 'Bug', 'Product Backlog Item', 'User Story')
```

Fetch `System.Id`, `System.Title`, `System.State`, `System.IterationPath`,
`System.Parent`, and `System.WorkItemType`. Keep terminal items in the evidence
set. A missing result, reassignment, or iteration change is not evidence of
`Removed`; fetch each exact item separately before lifecycle reconciliation.
The CLI never queries ADO.

## Discover existing Tasks

Resolve the Vault read-only before task operations:

```text
glasswork vault resolve --json
glasswork task list --json
```

Pass `--vault <vault-root>` to each command if the host selected an isolated
Vault. A Vault argument is the Vault root, not `wiki/todo`. Discovery returns
the selected Vault, Task IDs, statuses, paths, primary fields, structured
Links, relationships, and Resource Revisions. It includes cancelled Tasks and
the historical `wiki/todo/done/` folder, and does not recurse into Artifact
folders.

Build the import index using each Task result's `primaryAdoIdStatus` and
`primaryAdoId`. Only `Resolved` with a non-null ID is a match; `Ambiguous` must
be skipped for manual review and `None` is not imported. The CLI reports this
identity from structured ADO Links and the existing legacy identity rules, so
do not independently scan Artifacts or guess from prose:

1. Structured `links` entries with `type: ado` are the primary identity. A
   legacy `ado_link` frontmatter value is exposed as an ADO Link.
2. With no structured ADO Link, the CLI uses the established legacy resolver:
   an anchored `ADO <id>` body marker plus canonical ADO work-item URLs. The
   exact resolver's `Ambiguous` result is not a match.
3. If multiple ADO Links resolve to different or invalid IDs, the result is
   ambiguous; do not choose one arbitrarily.

Never infer the represented work item from `parent_task_id`, a parent ADO
reference, `RelatedLinks`, other Link types, or Artifact content. Those can
mention another work item. In particular, do not scan Artifacts for IDs: a
cross-reference inside an Artifact is not the Artifact owner's primary ADO
identity. Treat ambiguous legacy matches as manual review, not as permission to
create a duplicate.

Before any existing-Task write, run `glasswork task read <task-id> --json`
again and use that read's `resource_revision`. Discovery revisions are not
write preconditions. For each new write, generate a unique `mutation_id`; reuse
it only for an exact retry of the same request. On `conflict`, read again,
re-evaluate the evidence and safeguards, and use a new ID only for a newly
prepared request. Never blindly replay a write with a different ID.

## Preserve the existing mappings

ADO state to Glasswork `status`:

| ADO state | Task status |
|---|---|
| `New`, `To Do`, `Committed` | `todo` |
| `Active`, `In Progress`, `In Review` | `in-progress` |
| `Resolved`, `Done`, `Closed` | `done` |

Skip and report unmapped states. Do not guess.

ADO work-item type to Glasswork Task type:

| ADO work-item type | Task type |
|---|---|
| `Task` | `task` (default; omit the `type` field) |
| `Bug` | `bug` |
| `Product Backlog Item`, `User Story` | `pbi` |

Do not silently expand that map. `pbi` is a container and does not self-promote
to My Day on its own sprint-end `due`; `bug` behaves as an actionable leaf.

Always use `priority: medium`; do not infer it from ADO Priority. Set `due_date`
to `SPRINT_END`, including for PBIs and done Tasks. Do not set `my_day`.
`System.Parent`, when present, is stored as the parent relationship value; it
may be an ADO ID and does not authorize creating the parent work item as a
Glasswork Task. Preserve the existing Task title, Description, Notes, Links,
relationships, and user-owned fields unless a specific rule below permits an
update. Never copy the ADO Description into Glasswork Description.

## Create a new import

For an item with no matching primary ADO identity:

1. Generate the same stable slug convention used by the existing import:
   lowercase title, replace non-alphanumeric runs with `-`, trim hyphens, and
   truncate to 54 characters.
2. If that ID already exists in discovery but represents another or ambiguous
   ADO identity, skip the item and report the collision. Do not overwrite or
   invent a suffix automatically.
3. Create with the caller-selected ID, a unique mutation ID, and the required
   create guard. Use one JSON object for the mapped fields and primary Link:

```text
glasswork task create <slug> --fields-json '<json-object>' --if-absent \
  --mutation-id <new-id> --vault <vault-root> --json
```

Example fields:

```json
{
  "title": "System.Title verbatim",
  "status": "todo",
  "priority": "medium",
  "type": "pbi",
  "due_date": "2026-09-10",
  "parent_task_id": "1234",
  "notes": "### 2026-09-01\nImported from ADO sprint pull (sprint 2Wk23).",
  "links": [
    {
      "type": "ado",
      "value": "https://msazure.visualstudio.com/One/_workitems/edit/5678",
      "label": "ADO 5678"
    }
  ]
}
```

Omit `type` for `Task`; use `bug` for Bug and `pbi` for Product Backlog Item or
User Story. Omit `parent_task_id` if `System.Parent` is absent. Never set
`my_day`. Use the ADO system ID in the primary Link, not the parent's ID or a
related work-item URL. For a `done` mapping, create with `"status":"done"` and
`"completed_at":"<today YYYY-MM-DD>"`. The managed operation keeps the Task in
its managed location; it does not move files. Do not write frontmatter directly.

`--if-absent` is mandatory. A stable-ID collision is a conflict, not permission
to replace the existing Task. The create mutation is journaled, replayable, and
Self-write tracked. The returned Task Resource Revision may be used for a later
guarded write after re-reading the Task.

## Reconcile a previously imported Task

For a matching existing Task, preserve the forward-only rules:

| Current Task status | ADO mapping | Action |
|---|---|---|
| `todo` | `todo` | leave unchanged |
| `todo` | `in-progress` | guarded status update |
| `in-progress` | `todo` | leave unchanged |
| `in-progress` | `in-progress` | leave unchanged |
| `todo` or `in-progress` | `done` | guarded completion only with the authorization below |
| `done` | any state | leave unchanged; never reopen |
| `cancelled` | `in-progress` | use only Authoritative ADO reconciliation below |
| `cancelled` | any other state | leave unchanged |
| `blocked` | any ordinary mapping | preserve the Blocked Task state |
| malformed/unknown | any state | leave unchanged and report for review |

Do not perform ordinary updates on done or cancelled Tasks. A cancelled Task
must use the dedicated reconciliation operation. A malformed Blocked Task is
protected until its blocker metadata is repaired through its supported path.
Never use an ordinary update to set `cancelled`.
The managed CLI `task update` also rejects new field mutations on an existing
`done` Task; an exact replay of a previously committed request remains safe.

Promoting an existing Task to `done` requires explicit user confirmation in an
interactive run. An unattended run requires the exact durable authorization
token `AUTHORIZED_AUTONOMOUS_RECONCILIATION`. Without the relevant
authorization, leave the Task unchanged and report it under pending user
action. This token authorizes only the described `todo`/`in-progress` to `done`
completion and the dedicated cancellation/restoration state machine; it does
not authorize unrelated moves, hard deletion, or ADO changes.

For an authorized completion, update both `status` and `completed_at` (today's
date) in the same guarded request. The managed metadata operation does not
derive `completed_at` from the status change.

For permitted non-terminal updates, update only the fields required by this
workflow (`status`, `type`, `due_date`, `parent_task_id`, `blocked_by`, or
`priority`) and retain all other fields. For example:

```text
glasswork task update <task-id> \
  --fields-json '{"status":"in-progress","due_date":"2026-09-10","type":"bug"}' \
  --if-revision <fresh-resource-revision> --mutation-id <new-id> \
  --vault <vault-root> --json
```

Refresh `due_date` only for existing `todo`, `in-progress`, or valid `blocked`
Tasks whose authoritative sprint end changed. Never add, remove, or change
`my_day`. Backfill `type` from the exact mapping above only when the Task is
eligible for an ordinary update; do not mutate done or cancelled Tasks.

Use `task notes-update` only when a deliberate Notes change is required. Do not
append the import-provenance paragraph on repeat imports. Add or repair a
structured Link with `task link-add`; it appends without replacing other Links,
is a no-op for a repeated identical Link, and refuses to replace a different
primary ADO identity:

```text
glasswork task link-add <task-id> --link-type ado --link-value <ado-url> \
  --label "ADO <id>" --if-revision <fresh-resource-revision> \
  --mutation-id <new-id> --vault <vault-root> --json
```

Update parent or dependency relationships through the guarded metadata update.
The `parent_task_id` value may represent the source ADO parent ID. `blocked_by`
is a Glasswork Task relationship; use only known Glasswork Task IDs.

## Authoritative ADO Cancellation and restoration

First verify `glasswork capabilities --json` reports
`authoritative_ado_reconciliation`. Reconciliation requires:

- the exact durable authorization token
  `AUTHORIZED_AUTONOMOUS_RECONCILIATION` in the workflow prompt;
- a fresh exact-ID ADO response with the exact state;
- the matching primary ADO identity from the discovery index; and
- a fresh `task read` and its Resource Revision.

Only exact `Removed` can cancel a matching `todo`, `in-progress`, or valid
`blocked` Task. Only exact `Active`, `In Progress`, or `In Review` can restore a
Cancelled Task directly to `in-progress`. The operation preserves Task content,
dates, Links, Artifacts, and relationships; Cancellation clears `my_day`.
Every other state is a no-op. A done Task always wins. Exact `Removed` must
never be inferred from sprint absence, staleness, reassignment, or iteration
movement.

Invoke only the dedicated managed operation:

```text
glasswork task reconcile-ado <task-id> \
  --ado-work-item-id <System.Id> --state "<exact System.State>" \
  --if-revision <fresh-resource-revision> --mutation-id <new-id> \
  --vault <vault-root> --json
```

Without the token or capability, do not cancel or restore; report the candidate
as pending user action. Never emulate lifecycle changes with raw frontmatter,
`restore_task`, a generic status update, or transport switching after rejection.
The operation cannot Hard-delete and never changes ADO.

## Stale items and repeat imports

A previously imported item absent from this sprint is **stale**, not Removed.
Exclude Tasks already in `done` from stale reconciliation; terminal Tasks are
not reopened or otherwise changed.
Fetch its exact ADO ID to determine current state and iteration. Apply only the
same forward-only state rules above; refresh a due date only when the exact
iteration maps to a dated sprint finish. Do not guess an undated date. A stale
Task outside the current sprint is still reported; never delete or cancel it
based on absence.

On a repeat import, run discovery again and match by primary ADO identity before
creating anything. Re-read each selected Task before mutation. Do not duplicate
Tasks, Links, or provenance Notes. A changed mutation request gets a new
mutation ID; an exact uncertain retry uses the original ID. A free-text mention
in Notes or Description, another Link type, a Related link, parent field, or
Artifact is not by itself a primary identity; use the CLI's explicit
`primaryAdoIdStatus` and `primaryAdoId`.

## External evidence and reporting

ADO iteration and work-item evidence is read only through the user's existing
ADO tools. Do not add credentials, query ADO from the CLI, or mutate ADO
assignment, iteration, state, comments, or content. Do not use production ADO
evidence for tests; fixtures and an isolated temporary Vault are sufficient.

Report counts and item details for Imported, Promoted, Due dates updated,
Cancelled, Restored, Stale, and Skipped. Use `(0): none` for empty sections.
List done/cancelled/protected items left unchanged and candidates pending
authorization explicitly. Include ADO ID, Task ID, status transition, reason,
and Task path for lifecycle actions. Do not write an aggregate wiki log.

## Compatibility and transport

The repository's `glasswork-import-sprint` skill is a compatibility entrypoint
to this guide. A CLI host reads `glasswork guide sprint-import`; an MCP-only
host reads `glasswork://guidance/sprint-import` from its connected Glasswork
server. Use the guide version supplied by the installed component.

Prefer CLI when available; MCP is acceptable when the host explicitly prefers
it or CLI/shell access is unavailable. For MCP, proceed only when the connected
server can provide complete Task discovery (including `done` and `cancelled`)
and the same primary-identity, Resource Revision, mutation-ID, and
create-if-absent guarantees. A packaged guide is not evidence that every
operation is exposed. Availability is not permission to change transport after
a rejected operation, conflict, missing precondition, or uncertain write.
Never switch transports to bypass a safeguard or blindly replay a write.
