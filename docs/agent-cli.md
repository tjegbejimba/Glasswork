# Glasswork CLI and workflow guides

The Glasswork CLI is the cross-platform transport for the supported start,
resume, wrap-up, My Day planning, and sprint-import workflows. It runs without
the Windows app. Workflow decisions, external evidence gathering, and approvals
remain with the agent and user; CLI commands perform explicit operations.

## Prerequisites and support boundary

- Install the .NET 10 runtime to run the `net10.0` tool. Install the .NET 10
  SDK to build and qualify it locally.
- Windows and Linux are the supported qualification targets for CLI/Core and
  shared managed operations. The WinUI app is Windows-only and is not required
  by the CLI.
- The qualification script is PowerShell 7+ and writes packages, the isolated
  tool install, skill copies, and its JSON result under the repository's
  `.artifacts\cli-package-qualification` directory.
- This CLI release is workflow-complete for the five workflows, not full MCP
  parity. Capability discovery is authoritative only for the component that
  produced it.

## Install and update

Build and install an isolated local package:

```powershell
dotnet pack src\Glasswork.Cli\Glasswork.Cli.csproj --configuration Release --output .artifacts\packages
dotnet tool install --tool-path .artifacts\tools --add-source .artifacts\packages glasswork-cli --version 0.3.0
```

For an existing tool-path installation, use `dotnet tool update` with the same
`--tool-path`, local package source, package ID, and package version. Hosts may
also use their normal .NET tool installation/update mechanism.

Install the repository-owned skill deliberately:

```powershell
pwsh -File scripts\Install-GlassworkSkill.ps1
```

This installs the single `glasswork` skill, whose description carries the
app's start, resume, and wrap-up prompts plus the My Day and sprint-import
triggers. It removes retired redirect skills (`glasswork-start-work`,
`glasswork-resume`, `glasswork-wrap-up`, `plan-my-day`,
`glasswork-import-sprint`) beside the destination and warns about any
same-named skill it does not recognize. An existing `glasswork` skill is never
replaced unless `-Force` is supplied. To qualify without touching personal skill
locations, pass a destination inside `.artifacts`, as the package qualification
script does.

## Vault targeting and discovery

Start with Vault-independent discovery:

```text
glasswork --help
glasswork --version
glasswork capabilities --json
glasswork guide manifest
glasswork guide bootstrap
```

The guidance manifest names the installed CLI version and available guides.
`glasswork capabilities --json` reports supported operations and managed-write
guarantees; it is local CLI capability discovery, not negotiation or a
downgrade request.

Inspect the resolved Vault before a task operation:

```text
glasswork vault resolve --json
glasswork vault resolve --vault <vault-root> --json
```

`--vault` takes a Vault root (not `wiki\todo`) and overrides normal discovery.
Without an explicit target, the CLI preserves `GLASSWORK_VAULT` and saved app
preference discovery. An invalid explicit or configured target fails closed;
it never silently falls through to another Vault. Resolution does not change
the saved app preference. Task-command JSON includes the resolved Vault.

## Version-matched guidance and fallback

For a CLI host, retrieve only the relevant guide:

```text
glasswork guide task-read-update
glasswork guide task-start-resume
glasswork guide wrap-up
glasswork guide plan-my-day
glasswork guide sprint-import
```

For an MCP-only or host-selected MCP session, read
`glasswork://guidance/manifest`, `glasswork://guidance/bootstrap`, and the
matching `glasswork://guidance/<guide-name>` resource from that connected
server. Use only its advertised tools and the version identified by its
manifest. The CLI package and MCP server contain the same authored guidance;
each identifies its own component version.

Select MCP because CLI/shell access is unavailable or the host explicitly
prefers it. A rejected operation, stale Resource Revision, missing
precondition, or permission boundary is not a reason to switch transports.
Do not retry through MCP to evade that result.

## Safe write recovery

Existing Task writes require the freshly observed Resource Revision and a new
mutation ID. Creation uses a stable caller-selected Task ID, `--if-absent`,
and a mutation ID. Keep the original mutation ID when a write response is
uncertain. Reconcile through managed reads and an exact replay of that same
request/identity; do not make a new mutation until the original outcome is
known. CLI and MCP share this managed-operation contract.

## Qualification evidence

Run the installed-package check:

```powershell
pwsh -NoProfile -File scripts\Invoke-CliPackageQualification.ps1
```

It packs the tool, installs it under the repository-owned `.artifacts` path,
retrieves the bootstrap and all five workflow guides, compares them with the
authored guidance, checks guide command references against installed help,
validates required capability guarantees, and deliberately installs all six
skills into an isolated location. It writes `qualification.json` beside the
package and tool.

Controlled scenario inputs are in
[`tests/fixtures/cli-qualification/controlled-external-evidence.json`](../tests/fixtures/cli-qualification/controlled-external-evidence.json).
They contain synthetic ADO and Microsoft 365 data and explicit approval
responses; no production services or Vault are used. The scenario and process
coverage is retained in:

- `Glasswork.Tests.GlassworkCliProcessTests`: start/resume entry-point
  compatibility, guarded fresh/repeated sprint import, Vault isolation, and
  stale-write conflicts.
- `Glasswork.Mcp.Tests.GlassworkCliPlanningProcessTests`: bounded My Day
  evidence, approved pinning without expanding to an unapproved Task, parked
  wrap-up, explicit completion, and cross-transport uncertain-write replay.
- `Glasswork.Mcp.Tests.AgentGuidanceResourceProcessTests`: MCP-only bootstrap
  and all five versioned workflow resources without shell access.

The run outcomes, failures, and platform limitations for this qualification
are recorded in [CLI qualification results](agent-cli-qualification-results.md).

Run the shared CLI/Core and MCP checks on each supported OS with a .NET 10
runtime:

```powershell
dotnet test tests\Glasswork.Tests\Glasswork.Tests.csproj --configuration Release --nologo --verbosity minimal
dotnet test tests\Glasswork.Mcp.Tests\Glasswork.Mcp.Tests.csproj --configuration Release --nologo --verbosity minimal
```

The package qualification script and process tests do not launch the app. A
successful local Windows run does not establish Linux results; record Linux
qualification only from an actual Linux execution of the same commands.
