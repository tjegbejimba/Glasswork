# Glasswork agent bootstrap

Prefer the installed `glasswork` CLI when shell execution is available. If it is unavailable, use Glasswork's MCP tools; an MCP-only host can read `glasswork://guidance/bootstrap` and the task guide resource from its connected Glasswork MCP server.

Start with `glasswork --help`, `glasswork --version`, and `glasswork capabilities --json`. These discovery commands and `glasswork guide bootstrap` do not require a Vault. Use `glasswork vault resolve --json` to inspect the selected Vault before a task operation. A missing or invalid Vault is a setup failure: configure one explicitly with `--vault <vault-root>` or set up Glasswork's normal Vault preference; task commands never create a Vault.

This CLI slice supports only Task reads and guarded Notes updates. Read the Task and retain its `resource_revision` before changing Notes:

```text
glasswork task read <task-id> --json
glasswork task notes-update <task-id> --value <notes> --if-revision <resource-revision> --mutation-id <unique-id> --json
```

Read `glasswork guide task-read-update` for inputs, outcomes, and recovery. Use the same CLI version's packaged guidance: `glasswork guide task-read-update`, or the connected MCP server's `glasswork://guidance/task-read-update` resource.

Select transport based on availability or the host's explicit preference. A missing CLI or unavailable shell is a transport-access condition; a rejected operation, missing precondition, or permission boundary is an operation result and is not a reason to switch transports. If a write response is uncertain, reconcile using the same mutation identifier and a managed read/replay before deciding what to do; never blindly replay with a new identifier.

Capability reporting lists only operations and managed-write guarantees implemented by the installed version. It does not imply support for other Glasswork workflows.
