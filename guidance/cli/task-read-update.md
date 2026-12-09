# Read a Task and update Notes

The installed `glasswork` executable is the authority for this guide's version. `glasswork capabilities --json` lists the operations actually supported by that executable.

## Read

```text
glasswork task read <task-id> [--vault <vault-root>] --json
```

The result includes the selected Vault root and the Task's `resource_revision`. Use that revision as the write precondition. A Task ID is a Task identifier, not a path.

For discovery, related Task context, Artifact/Backlink context, and guarded start/resume progress, load `glasswork guide task-start-resume`. MCP-only hosts can read `glasswork://guidance/task-start-resume`.

## Update Notes

```text
glasswork task notes-update <task-id> --value <text> --if-revision <resource-revision> --mutation-id <unique-id> [--append] [--vault <vault-root>] --json
```

Without `--append`, `--value` replaces Notes. With `--append`, the managed operation appends the value as a paragraph while preserving existing Notes. Description, Subtasks, and other Task fields are not replaced by this operation.

Every write requires both `--if-revision` and a unique, client-generated `--mutation-id`. A successful result reports the mutation ID, outcome, replay status, updated fields, and current Resource Revision. `conflict` means the observed revision is stale; read again and decide whether to prepare a new request with a new mutation ID. Reusing an ID for changed input is rejected. An exact replay with the same ID and request returns the prior outcome without duplicating effects.

With `--json`, read success is `{ "ok": true, "vault": "...", "task": { ... } }`. Update success is `{ "ok": true, "vault": "...", "mutation": { "mutationId": "...", "outcome": "applied|no_op", "replayed": false, "expectedRevision": "...", "currentRevision": "...", "updatedFields": [...] }, "error": null }`. Errors are `{ "ok": false, "error": { "code": "...", "message": "..." } }`; a Task operation whose Vault was resolved also includes `vault`.

Stable error codes and exit codes: `invalid_command` (2), `invalid_input`, `precondition_required`, or `mutation_rejected` (3), `not_found` (4), `conflict` or `mutation_id_reused` (5), `invalid_vault`, `vault_not_configured`, or `vault_error` (6). A managed Notes-update rejection returns its mutation identity and outcome. JSON results go to stdout; diagnostics go to stderr.

## Vault selection

`--vault` must name an existing Vault root containing `wiki/todo`; it takes precedence over `GLASSWORK_VAULT` and the app's saved Vault preference without changing either. It does not accept a Task directory. Without an override, `GLASSWORK_VAULT` takes precedence over the app preference. A configured but invalid target fails closed rather than falling through.
