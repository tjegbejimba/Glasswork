# Glasswork agent bootstrap

Prefer the installed `glasswork` CLI when shell execution is available. If it is unavailable, use Glasswork's MCP tools; an MCP-only host can read `glasswork://guidance/bootstrap` and the task guide resource from its connected Glasswork MCP server.

Start with `glasswork --help`, `glasswork --version`, `glasswork capabilities --json`, and `glasswork guide manifest`. These discovery commands and `glasswork guide bootstrap` do not require a Vault. Use `glasswork vault resolve --json` to inspect the selected Vault before a task operation. A missing or invalid Vault is a setup failure: configure one explicitly with `--vault <vault-root>` or set up Glasswork's normal Vault preference; task commands never create a Vault.

The installed version reports its supported operations and managed-write guarantees. Task discovery, reads, and progress operations are available through `glasswork task list`, `glasswork task search`, `glasswork task read`, `glasswork task context`, and the guarded Task/Subtask update commands. Load the detailed, version-matched instructions only when needed:

- `glasswork guide task-read-update` for Task reads and Notes updates.
- `glasswork guide task-start-resume` for finding, orienting, starting, or resuming Task work.

For MCP-only hosts, read the matching `glasswork://guidance/task-read-update` or `glasswork://guidance/task-start-resume` resource. Use only tools advertised by that connected MCP server.

Select transport based on availability or the host's explicit preference. A missing CLI or unavailable shell is a transport-access condition; a rejected operation, missing precondition, stale Resource Revision, or permission boundary is an operation result and is not a reason to switch transports. If a write response is uncertain, reconcile using the same mutation identifier and managed reads/replay before deciding what to do; never blindly replay with a new identifier.

Capability reporting lists only operations and managed-write guarantees implemented by the installed version. It does not imply support for other Glasswork workflows.
