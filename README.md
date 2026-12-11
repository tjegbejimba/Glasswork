![Glasswork logo](assets/logo.png)

# Glasswork

**A Windows-native task manager that turns Azure DevOps work into Obsidian-backed Markdown tasks — readable by you, your vault, and your AI agents.**

[Why Glasswork](#what-makes-glasswork-different) · [Agent contract](#agent-friendly-by-design) · [Architecture](#architecture) · [Getting started](#getting-started)

[![Release workflow](https://github.com/tjegbejimba/Glasswork/actions/workflows/release.yml/badge.svg)](https://github.com/tjegbejimba/Glasswork/actions/workflows/release.yml)
[![App release](https://img.shields.io/github/v/tag/tjegbejimba/Glasswork?filter=v%2A&label=app)](https://github.com/tjegbejimba/Glasswork/releases)
[![MCP release](https://img.shields.io/github/v/tag/tjegbejimba/Glasswork?filter=mcp-v%2A&label=mcp)](https://github.com/tjegbejimba/Glasswork/releases)
![Platform: Windows 11](https://img.shields.io/badge/platform-Windows%2011-0078D4)
![.NET 10](https://img.shields.io/badge/.NET-10.0-512BD4)
![License: source-visible personal project](https://img.shields.io/badge/license-source--visible-lightgrey)

<!--
README screenshot slots, once real app captures are available:

Recommended captures before sharing externally:

- My Day: active task cards, today's subtasks, and footer status bar.
- Task Detail: Description, Notes, Links, Backlinks, and Artifacts.
- Backlog board or Work Log, depending on the story you want to tell.

Suggested filenames: docs/images/readme/my-day-light.png and my-day-dark.png.
Insert them after the badges using a <picture> block with descriptive alt text.
-->

Glasswork bridges the gap between engineering work tracking and personal task ownership. Azure DevOps work items become contextual **Tasks**, broken into actionable **Subtasks**, stored as plain Markdown with YAML frontmatter in an Obsidian **Vault**.

The app is intentionally single-user and agentic by design: the Vault remains the source of truth, while the WinUI 3 app, MCP server, Obsidian, and coding agents all work against the same durable task model.

## What makes Glasswork different

- **Obsidian-native storage** — Tasks are `.md` files in the Vault, so they can be searched, edited, linked, backed up, and versioned outside the app.
- **My Day as a planning surface** — direct pins, due dates, flagged Subtasks, and virtual promotion decide what is **in My Day today** without polluting the task file.
- **Blocked work stays visible without becoming actionable** — first-class task status `blocked` keeps blocked Tasks in a dedicated Backlog surface with blocker metadata, while automatically excluding them from Ready work, My Day, and suggestions.
- **ADO-to-personal-work bridge** — Azure DevOps Links and imports keep upstream work visible while letting the user decompose it into personal execution steps.
- **Agent-readable task state** — `_index.md`, `_today.md`, and the MCP server expose structured task context without requiring agents to scrape the UI.
- **Rich task context** — Description, Notes, Links, Backlinks, and read-only Artifacts keep implementation plans, investigations, PRs, and wiki references next to the work.

## Product surfaces

| Page | What it does |
| --- | --- |
| **My Day** | Default landing page for tasks in focus today, including virtually promoted parent tasks and today's subtasks. |
| **Backlog** | Active work not currently in My Day, including a dedicated blocked column / list section for blocked Tasks. |
| **Task Detail** | Full task context: Description, Subtasks, Notes, Links, Backlinks, and agent-produced Artifacts. |
| **Work Log** | Completed work history for weekly review and cross-season reporting. |
| **Settings** | Vault selection, update checks, feedback, and app configuration. |

## Agent-friendly by design

> [!NOTE]
> Glasswork treats agents as first-class collaborators. Agents can read task context, add Artifacts, search prior work, and plan My Day without rewriting arbitrary task files directly.

The companion [`glasswork-mcp`](src/Glasswork.Mcp/README.md) server exposes typed tools over stdio. The cross-platform `glasswork` .NET tool provides bounded Task discovery, context and reads, guarded Notes and Task/Subtask progress operations, planning evidence, and guarded My Day changes. It uses shared Core operations and does not require the Windows app or an MCP process.

Build and install the CLI package from a local feed:

```powershell
dotnet pack src\Glasswork.Cli\Glasswork.Cli.csproj -o .artifacts\packages
dotnet tool install --tool-path .artifacts\tools --add-source .artifacts\packages glasswork-cli --version 0.3.0
.artifacts\tools\glasswork.exe --help
```

The tool targets `net10.0` and requires the .NET 10 runtime. The same package and managed operations are supported on Windows and Linux; the Windows-only Glasswork app is not required.

`glasswork --help`, `glasswork --version`, `glasswork capabilities`, and guide retrieval do not require a Vault. The installed CLI packages the canonical guides from [`guidance/cli/`](guidance/cli/); `glasswork guide manifest` reports the CLI version that supplies them. The MCP server exposes those same authored guides as read-only resources at `glasswork://guidance/manifest`, `glasswork://guidance/bootstrap`, `glasswork://guidance/task-read-update`, `glasswork://guidance/task-start-resume`, `glasswork://guidance/sprint-import`, and `glasswork://guidance/plan-my-day`; its manifest identifies the MCP server version supplying them.

The single thin `glasswork` skill is [`skills/glasswork/SKILL.md`](skills/glasswork/SKILL.md); its description carries the app's start, resume, and wrap-up prompts plus the My Day and sprint-import triggers. Deliberately install it with `pwsh -File scripts\Install-GlassworkSkill.ps1`, which also removes the retired redirect skills from the same skills folder; an existing copy is not overwritten unless `-Force` is supplied. It lives outside `.github/skills/` so it is installed into user skill folders rather than loaded as a project skill here.

The My Day planning guide is [`guidance/cli/plan-my-day.md`](guidance/cli/plan-my-day.md); the `glasswork` skill routes to that version-matched guide. The CLI provides bounded `backlog list`, `my-day list`, `overdue list`, `task query`, and `task search` evidence operations. For an approved date-scoped pin, read the Task's Resource Revision and use `glasswork task my-day-set`; use `glasswork task my-day-toggle --in-my-day false` to clear its direct pin. These are explicit guarded operations only: the CLI does not rank or autonomously plan, and Microsoft 365 evidence remains in the host's existing tools.

The CLI reports its supported discovery, context, read, Notes, Task-status, and Subtask progress operations through `glasswork capabilities --json`. Its capability manifest also lists planning evidence, guarded My Day updates, Task creation/metadata/link/reconciliation, and Notes operations supported by the installed version. Every existing-resource write requires its observed Resource Revision and a unique mutation ID; see the packaged workflow guides before using them. The CLI does not claim support for other MCP operations or lifecycle workflows.

See [the CLI and workflow guide](docs/agent-cli.md) for runtime prerequisites, Vault targeting, install/update and discovery steps, MCP-only retrieval, rejection/recovery rules, and qualification evidence. Run `pwsh -NoProfile -File scripts\Invoke-CliPackageQualification.ps1` to pack and install the tool into an isolated repository-owned `.artifacts` location and verify versioned guides, command references, and skill entry points.

| Tool | Purpose |
| --- | --- |
| `list_tasks` | Enumerate task summaries by status, parent, or projected fields. |
| `get_task` / `load_context` | Fetch full task context, including recursive subtasks and related context. |
| `search_tasks` | Discover tasks by topic across titles, Description, Notes, Subtasks, and tags. |
| `add_task` | Create a new Markdown-backed Task. |
| `add_artifact` | Attach an agent-produced Markdown work-product to a Task. |
| `set_my_day` | Direct-pin an existing Task into My Day for a date. |
| `toggle_my_day` | Add or remove a direct My Day pin using the managed mutation boundary. |

Artifacts follow a documented write protocol so the app never renders half-written files. See [`docs/agent-contract.md`](docs/agent-contract.md).

## Architecture

```mermaid
flowchart LR
    Vault["Obsidian Vault<br/>wiki/todo/*.md"] --> VaultSync["Vault Sync<br/>VaultService + FileWatcherService"]
    VaultSync --> TaskModel["Task Model + Managed Operations<br/>Glasswork.Core"]
    VaultSync --> Index["Index<br/>IndexService + _index.md/_today.md"]
    Index --> Presentation["Presentation<br/>WinUI 3 Pages + ViewModels"]
    Presentation --> UiState["UI State<br/>%LocalAppData%/Glasswork"]
    Presentation --> AppUpdate["App Update<br/>Release check + Self-update"]
    Agents["AI agents"] --> Cli["Glasswork.Cli<br/>cross-platform .NET tool"]
    Agents --> Mcp["Glasswork.Mcp"]
    Cli --> TaskModel
    Mcp --> TaskModel
```

The domain model is documented in [`ARCHITECTURE.md`](ARCHITECTURE.md), canonical terms live in [`GLOSSARY.md`](GLOSSARY.md), and durable design decisions are tracked in [`docs/adr/`](docs/adr/).

## Feature status

| Capability | App | MCP | CLI |
| --- | :---: | :---: | :---: |
| Obsidian Vault task storage | Yes | Yes | Read and guarded updates |
| My Day planning | Yes | `get_my_day`, `set_my_day`, `toggle_my_day` | Version-matched guide; bounded reads and guarded pins |
| Backlog board | Yes | Read via `list_tasks` | Bounded Backlog query |
| Task search | UI navigation | `search_tasks` | `task search` |
| Task detail context | Yes | `get_task` / `load_context` | `task read` |
| Agent Artifacts | Read-only surface | `add_artifact` | Not supported |
| Links and Backlinks | Yes | Included in context | Task Links only |
| Work Log | Yes | Planned | Not supported |
| App self-update | Yes | N/A | N/A |

## Getting started

### Requirements

- Windows 11. `Glasswork.App` is a WinUI 3 desktop app targeting `net10.0-windows10.0.26100.0`.
- [.NET 10 SDK](https://dotnet.microsoft.com/download).
- An Obsidian Vault. Glasswork task files live under `wiki/todo/` inside the Vault.
- Optional: Azure DevOps access for ADO import and Links.

### Build from source

```powershell
dotnet restore
dotnet build src\Glasswork.App\Glasswork.csproj -c Debug -p:Platform=x64
dotnet run --project src\Glasswork.App\Glasswork.csproj --property:Platform=x64
```

`Glasswork.Core` and `Glasswork.Mcp` are cross-platform .NET 10 projects. The WinUI app itself must be built and run on Windows.

### Run tests

```powershell
dotnet test tests\Glasswork.Tests\Glasswork.Tests.csproj
```

## Releases

Glasswork ships independently versioned components:

- **Glasswork.App** — WinUI 3 desktop app. Latest documented release: [`v1.4.2`](docs/releases/v1.4.2.md).
- **Glasswork.Mcp** — MCP server packaged as the `glasswork-mcp` .NET tool. Current package version: `0.9.0`.
- **Glasswork.Cli** — cross-platform `glasswork` .NET tool. The CLI package version is also the version of the guidance returned by that CLI.

Release notes live in [`docs/releases/`](docs/releases/) and the project changelog lives in [`CHANGELOG.md`](CHANGELOG.md).

## Why I built this

Azure DevOps is good at team-level work tracking, but it is not a personal execution system. Obsidian is great at long-lived knowledge, but it is not a structured task UI. Glasswork sits between them: a daily-driver Windows app that keeps work items, personal notes, task decomposition, wiki context, and agent-produced artifacts in one plain-text Vault.

## Development notes

- `Glasswork.Core` contains the pure task model, Vault parsing, indexing, search, and update/version logic.
- `Glasswork.App` contains the WinUI 3 Pages, controls, and service-locator wiring.
- `Glasswork.Mcp` exposes the Vault through a typed Model Context Protocol server for agents.
- Any code that writes the Vault must register with `SelfWriteCoordinator` so file-watcher events do not echo the app's own writes.
- Local startup and refresh measurements are available through the opt-in [performance trace](docs/performance-tracing.md).
- The latest ten unhandled exception reports are stored locally under `%LocalAppData%\Glasswork\logs`.

## Contributing and feedback

This is a personal project built for private daily use, but issues, questions, and design feedback are welcome. Start with the architecture docs before proposing changes: [`ARCHITECTURE.md`](ARCHITECTURE.md), [`GLOSSARY.md`](GLOSSARY.md), and [`docs/adr/`](docs/adr/).

## Security and privacy

Glasswork stores task data in the user's local Obsidian Vault. The app checks GitHub releases for updates and can link to Azure DevOps work items, but Vault contents are not uploaded to a Glasswork service.

## License

All rights reserved. This repository is source-visible as a portfolio and evaluation artifact; it is not licensed for redistribution or use in other products.