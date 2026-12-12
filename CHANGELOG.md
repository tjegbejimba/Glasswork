# Changelog

All notable changes to Glasswork are documented in this file.

The format is loosely based on [Keep a Changelog](https://keepachangelog.com/en/1.1.0/),
and the project broadly follows [Semantic Versioning](https://semver.org/spec/v2.0.0.html).

Glasswork ships two versioned components:

- **Glasswork.App** — the WinUI 3 desktop app (`src/Glasswork.App/Glasswork.csproj`)
- **Glasswork.Mcp** — the MCP server packaged as a dotnet tool (`src/Glasswork.Mcp/Glasswork.Mcp.csproj`)

Each component is versioned independently. Entries below note the component when changes are scoped.

## [Unreleased]

### Fixed

#### App
- **Update checks behind shared API limits** — app and MCP release discovery now
  fall back to GitHub's complete public tag advertisement plus Release-asset
  verification when the anonymous API quota is exhausted. A remote MCP check
  failure also keeps showing the locally installed version instead of
  incorrectly reporting "Not installed."
- **MCP update lock guidance** — when an active Copilot or agent session keeps
  the installed MCP tool open, Settings now shows one clear close-and-retry
  instruction instead of raw PowerShell stack output and ANSI control codes.

### Changed

#### App
- **Non-disruptive MCP updates** — verified MCP builds install side by side and
  atomically update Copilot's Glasswork command. Existing agent sessions keep
  running their loaded build while new sessions use the update.
- **Independent app/MCP updates** — GitHub Release detection now filters stable
  `vX.Y.Z` app releases separately from `mcp-vX.Y.Z` MCP releases. Settings can
  install a verified MCP-only update without restarting Glasswork, and app
  Release packages bundle the exact-version MCP updater.

#### Mcp
- **One Glasswork skill** — the `glasswork` skill now carries the app's start,
  resume, and wrap-up prompts plus the My Day and sprint-import triggers, so the
  five redirect skills are retired. `Install-GlassworkSkill.ps1` drops
  `-IncludeCompatibility` and removes leftover redirect copies it recognizes.
- **GitHub Release distribution** — `Publish MCP` now attaches the immutable
  `.nupkg` and SHA-256 assets to an `mcp-vX.Y.Z` GitHub Release. The installer
  verifies those assets and the release tag commit before replacing the global
  tool.

## App v1.5.6 — 2026-12-12

### Breaking

- None.

### Features

- None.

### Fixes

- None.

### Maintenance

- Consolidate Glasswork agent workflows into a self-documenting CLI ([#627](https://github.com/tjegbejimba/Glasswork/pull/627)) — @tjegbejimba
- Consolidate Glasswork redirect skills into a single skill ([#631](https://github.com/tjegbejimba/Glasswork/pull/631)) — @tjegbejimba

## Mcp v0.11.7 — 2026-10-23

### Breaking

- None.

### Features

- None.

### Fixes

- None.

### Maintenance

- Add a way to clear due dates from My Day and task details. ([#616](https://github.com/tjegbejimba/Glasswork/pull/616)) — @tjegbejimba

## App v1.5.5 — 2026-10-22

### Breaking

- None.

### Features

- None.

### Fixes

- None.

### Maintenance

- Add a way to clear due dates from overdue tasks ([#616](https://github.com/tjegbejimba/Glasswork/pull/616)) — @tjegbejimba
- Adopt the GLOSSARY.md convention ([commit de0246a](https://github.com/tjegbejimba/Glasswork/commit/de0246a2e8a4310dbefcfdd189dda7dfe8010a1b)) — TJ Egbejimba

## Mcp v0.11.6 — 2026-10-02

### Breaking

- None.

### Features

- None.

### Fixes

- None.

### Maintenance

- Improve contrast for canvas buttons ([#610](https://github.com/tjegbejimba/Glasswork/pull/610)) — @tjegbejimba
- Adopt the GLOSSARY.md convention ([commit de0246a](https://github.com/tjegbejimba/Glasswork/commit/de0246a2e8a4310dbefcfdd189dda7dfe8010a1b)) — TJ Egbejimba

## App v1.5.4 — 2026-09-30

### Breaking

- None.

### Features

- None.

### Fixes

- None.

### Maintenance

- Improve button contrast and theme handling in the Tasks canvas ([#610](https://github.com/tjegbejimba/Glasswork/pull/610)) — @tjegbejimba

## Mcp v0.11.5 — 2026-09-23

### Breaking

- None.

### Features

- None.

### Fixes

- None.

### Maintenance

- Reduce redundant UI-state writes and Backlog row rebuilds ([#606](https://github.com/tjegbejimba/Glasswork/pull/606)) — @tjegbejimba
- Show determinate progress during restart updates ([#608](https://github.com/tjegbejimba/Glasswork/pull/608)) — @tjegbejimba

## App v1.5.3 — 2026-09-22

### Breaking

- None.

### Features

- None.

### Fixes

- None.

### Maintenance

- Show determinate progress during restart updates ([#608](https://github.com/tjegbejimba/Glasswork/pull/608)) — @tjegbejimba

## App v1.5.2 — 2026-09-21

### Breaking

- None.

### Features

- None.

### Fixes

- None.

### Maintenance

- Add an optional Wiki Page agenda to the Work Log ([#601](https://github.com/tjegbejimba/Glasswork/pull/601)) — @tjegbejimba
- Reduce redundant UI-state writes and Backlog row rebuilds ([#606](https://github.com/tjegbejimba/Glasswork/pull/606)) — @tjegbejimba

## Mcp v0.11.4 — 2026-09-16

### Breaking

- None.

### Features

- None.

### Fixes

- None.

### Maintenance

- Ensure restart-to-update reopens the app after an active updater finishes. ([#599](https://github.com/tjegbejimba/Glasswork/pull/599)) — @tjegbejimba
- Release Glasswork v1.5.1. ([#600](https://github.com/tjegbejimba/Glasswork/pull/600)) — @tjegbejimba
- Add an optional Wiki Page agenda to Work Log. ([#601](https://github.com/tjegbejimba/Glasswork/pull/601)) — @tjegbejimba

## App v1.5.0 — 2026-09-11

### Breaking

- None.

### Features

- Make startup responsive before vault initialization ([#590](https://github.com/tjegbejimba/Glasswork/pull/590)) — @tjegbejimba

### Fixes

- None.

### Maintenance

- Improve release evaluator recovery ([#586](https://github.com/tjegbejimba/Glasswork/pull/586)) — @tjegbejimba
- Strengthen MCP update rate-limit handling ([#588](https://github.com/tjegbejimba/Glasswork/pull/588)) — @tjegbejimba
- Make CI failures authoritative and improve test evidence ([#589](https://github.com/tjegbejimba/Glasswork/pull/589)) — @tjegbejimba
- Improve release update reliability and progress feedback ([#591](https://github.com/tjegbejimba/Glasswork/pull/591)) — @tjegbejimba
- Publish MCP changelog entries in release notes ([#592](https://github.com/tjegbejimba/Glasswork/pull/592)) — @tjegbejimba
- Improve Linux Core test portability ([#593](https://github.com/tjegbejimba/Glasswork/pull/593)) — @tjegbejimba
- Prevent transient empty topics during research renames ([#596](https://github.com/tjegbejimba/Glasswork/pull/596)) — @tjegbejimba

## Mcp v0.11.3 — 2026-09-11

### Breaking

- None.

### Features

- None.

### Fixes

- None.

### Maintenance

- Improve MCP update rate-limit fallback ([#588](https://github.com/tjegbejimba/Glasswork/pull/588)) — @tjegbejimba
- Strengthen CI authority and test evidence ([#589](https://github.com/tjegbejimba/Glasswork/pull/589)) — @tjegbejimba
- Improve release update reliability and progress feedback ([#591](https://github.com/tjegbejimba/Glasswork/pull/591)) — @tjegbejimba
- Publish MCP changelog in release notes ([#592](https://github.com/tjegbejimba/Glasswork/pull/592)) — @tjegbejimba
- Improve Linux Core test portability ([#593](https://github.com/tjegbejimba/Glasswork/pull/593)) — @tjegbejimba
- Prevent ResearchCatalog rename/delete race conditions ([#596](https://github.com/tjegbejimba/Glasswork/pull/596)) — @tjegbejimba

## Mcp v0.11.2 — 2026-09-04

### Breaking

- None.

### Features

- None.

### Fixes

- None.

### Maintenance

- Refresh guarded Ralph slice reconciliation ([#537](https://github.com/tjegbejimba/Glasswork/pull/537)) — @tjegbejimba
- Refresh Ralph reconciliation linkage scripts ([#538](https://github.com/tjegbejimba/Glasswork/pull/538)) — @tjegbejimba
- Refresh Ralph stale-reference reconciliation ([#539](https://github.com/tjegbejimba/Glasswork/pull/539)) — @tjegbejimba
- Refresh canonical Ralph run selection ([#540](https://github.com/tjegbejimba/Glasswork/pull/540)) — @tjegbejimba
- Refresh Ralph reconciliation timestamp guard ([#542](https://github.com/tjegbejimba/Glasswork/pull/542)) — @tjegbejimba
- Refresh Ralph guarded startup progress scripts ([#543](https://github.com/tjegbejimba/Glasswork/pull/543)) — @tjegbejimba
- Refresh Ralph worker recovery script ([#545](https://github.com/tjegbejimba/Glasswork/pull/545)) — @tjegbejimba
- Refresh Ralph failed-delivery reconciliation ([#547](https://github.com/tjegbejimba/Glasswork/pull/547)) — @tjegbejimba
- Fix App release automation path discovery ([#551](https://github.com/tjegbejimba/Glasswork/pull/551)) — @tjegbejimba
- Publish the session task set canvas architecture decision ([#564](https://github.com/tjegbejimba/Glasswork/pull/564)) — @tjegbejimba
- Refresh Ralph human-in-the-loop recovery scripts ([#565](https://github.com/tjegbejimba/Glasswork/pull/565)) — @tjegbejimba
- Share Task Detail semantics through a unified projection ([#566](https://github.com/tjegbejimba/Glasswork/pull/566)) — @tjegbejimba
- Add an isolated Task canvas host ([#568](https://github.com/tjegbejimba/Glasswork/pull/568)) — @tjegbejimba
- Render task artifacts safely in the canvas ([#569](https://github.com/tjegbejimba/Glasswork/pull/569)) — @tjegbejimba
- Install the Tasks canvas extension for every Copilot session ([#570](https://github.com/tjegbejimba/Glasswork/pull/570)) — @tjegbejimba
- Add Session Task Set master-detail canvas support ([#571](https://github.com/tjegbejimba/Glasswork/pull/571)) — @tjegbejimba
- Restore Session Task Sets safely across sessions ([#572](https://github.com/tjegbejimba/Glasswork/pull/572)) — @tjegbejimba
- Match task relationships and enable safe canvas navigation ([#573](https://github.com/tjegbejimba/Glasswork/pull/573)) — @tjegbejimba
- Activate canvas updates with visible health status ([#574](https://github.com/tjegbejimba/Glasswork/pull/574)) — @tjegbejimba
- Refresh loaded tasks live without losing context ([#575](https://github.com/tjegbejimba/Glasswork/pull/575)) — @tjegbejimba
- Enforce native and canvas Task Detail parity ([#576](https://github.com/tjegbejimba/Glasswork/pull/576)) — @tjegbejimba
- Fix delayed automated release evaluation ([#577](https://github.com/tjegbejimba/Glasswork/pull/577)) — @tjegbejimba
- Fix release evaluator scratch-file rejection ([#580](https://github.com/tjegbejimba/Glasswork/pull/580)) — @tjegbejimba
- Fix release evaluator recovery ([#586](https://github.com/tjegbejimba/Glasswork/pull/586)) — @tjegbejimba

## App v1.4.12 — 2026-09-04

### Breaking

- None.

### Features

- None.

### Fixes

- None.

### Maintenance

- Added Ralph TDD loop scaffolding ([#334](https://github.com/tjegbejimba/Glasswork/pull/334)) — @tjegbejimba
- Fixed Ralph enqueue handling under Windows CRLF ([#517](https://github.com/tjegbejimba/Glasswork/pull/517)) — @tjegbejimba
- Improved Ralph coordinator worktree safety ([#518](https://github.com/tjegbejimba/Glasswork/pull/518)) — @tjegbejimba
- Improved task scrolling and navigation performance ([#519](https://github.com/tjegbejimba/Glasswork/pull/519)) — @tjegbejimba
- Refreshed Ralph's default worker model ([#520](https://github.com/tjegbejimba/Glasswork/pull/520)) — @tjegbejimba
- Improved Ralph linked-worktree startup ([#521](https://github.com/tjegbejimba/Glasswork/pull/521)) — @tjegbejimba
- Fixed a My Day crash caused by stale row revisions ([#522](https://github.com/tjegbejimba/Glasswork/pull/522)) — @tjegbejimba
- Improved Ralph launcher exclude path handling ([#523](https://github.com/tjegbejimba/Glasswork/pull/523)) — @tjegbejimba
- Improved Ralph stale PRD recovery ([#524](https://github.com/tjegbejimba/Glasswork/pull/524)) — @tjegbejimba
- Refreshed Ralph Windows startup lifecycle scripts ([#525](https://github.com/tjegbejimba/Glasswork/pull/525)) — @tjegbejimba
- Fixed Research context file resolution ([#526](https://github.com/tjegbejimba/Glasswork/pull/526)) — @tjegbejimba
- Added one-click stable ID copying ([#527](https://github.com/tjegbejimba/Glasswork/pull/527)) — @tjegbejimba
- Improved Ralph zero-item recovery ([#528](https://github.com/tjegbejimba/Glasswork/pull/528)) — @tjegbejimba
- Automated App and MCP releases ([#530](https://github.com/tjegbejimba/Glasswork/pull/530)) — @tjegbejimba
- Refreshed Ralph PRD branch recovery scripts ([#531](https://github.com/tjegbejimba/Glasswork/pull/531)) — @tjegbejimba
- Queued the next PRD slice ([#532](https://github.com/tjegbejimba/Glasswork/pull/532)) — @tjegbejimba
- Fixed release evaluator native output parsing ([#534](https://github.com/tjegbejimba/Glasswork/pull/534)) — @tjegbejimba
- Queued the next PRD wave ([#535](https://github.com/tjegbejimba/Glasswork/pull/535)) — @tjegbejimba
- Refreshed guarded Ralph slice reconciliation ([#537](https://github.com/tjegbejimba/Glasswork/pull/537)) — @tjegbejimba
- Refreshed Ralph reconciliation linkage scripts ([#538](https://github.com/tjegbejimba/Glasswork/pull/538)) — @tjegbejimba
- Improved Ralph stale-reference reconciliation ([#539](https://github.com/tjegbejimba/Glasswork/pull/539)) — @tjegbejimba
- Refreshed the canonical Ralph run selector ([#540](https://github.com/tjegbejimba/Glasswork/pull/540)) — @tjegbejimba
- Refreshed Ralph reconciliation timestamp guards ([#542](https://github.com/tjegbejimba/Glasswork/pull/542)) — @tjegbejimba
- Refreshed Ralph guarded startup progress scripts ([#543](https://github.com/tjegbejimba/Glasswork/pull/543)) — @tjegbejimba
- Refreshed Ralph worker recovery scripts ([#545](https://github.com/tjegbejimba/Glasswork/pull/545)) — @tjegbejimba
- Improved Ralph failed-delivery reconciliation ([#547](https://github.com/tjegbejimba/Glasswork/pull/547)) — @tjegbejimba
- Fixed App release automation path discovery ([#551](https://github.com/tjegbejimba/Glasswork/pull/551)) — @tjegbejimba
- Published the session task set canvas architecture decision ([#564](https://github.com/tjegbejimba/Glasswork/pull/564)) — @tjegbejimba
- Refreshed Ralph HITL recovery scripts ([#565](https://github.com/tjegbejimba/Glasswork/pull/565)) — @tjegbejimba
- Shared Task Detail semantics through one projection ([#566](https://github.com/tjegbejimba/Glasswork/pull/566)) — @tjegbejimba
- Added an isolated Task canvas host ([#568](https://github.com/tjegbejimba/Glasswork/pull/568)) — @tjegbejimba
- Improved artifact rendering safety in the Task canvas ([#569](https://github.com/tjegbejimba/Glasswork/pull/569)) — @tjegbejimba
- Installed the Tasks canvas extension for Copilot sessions ([#570](https://github.com/tjegbejimba/Glasswork/pull/570)) — @tjegbejimba
- Added the Session Task Set master-detail canvas ([#571](https://github.com/tjegbejimba/Glasswork/pull/571)) — @tjegbejimba
- Restored Session Task Sets safely across sessions ([#572](https://github.com/tjegbejimba/Glasswork/pull/572)) — @tjegbejimba
- Aligned Task relationships and viewer navigation in the canvas ([#573](https://github.com/tjegbejimba/Glasswork/pull/573)) — @tjegbejimba
- Activated canvas updates with visible health status ([#574](https://github.com/tjegbejimba/Glasswork/pull/574)) — @tjegbejimba
- Refreshed Loaded Tasks live without losing context ([#575](https://github.com/tjegbejimba/Glasswork/pull/575)) — @tjegbejimba
- Locked native and canvas parity into release quality ([#576](https://github.com/tjegbejimba/Glasswork/pull/576)) — @tjegbejimba
- Fixed delayed automated release evaluation ([#577](https://github.com/tjegbejimba/Glasswork/pull/577)) — @tjegbejimba
- Fixed release evaluator scratch-file rejection ([#580](https://github.com/tjegbejimba/Glasswork/pull/580)) — @tjegbejimba

## Mcp v0.11.1 — 2026-08-26

### Breaking

- None.

### Features

- None.

### Fixes

- None.

### Maintenance

- Add Ralph TDD loop infrastructure ([#334](https://github.com/tjegbejimba/Glasswork/pull/334)) — @tjegbejimba
- Resolve Research provenance through source summaries ([#492](https://github.com/tjegbejimba/Glasswork/pull/492)) — @tjegbejimba
- Authenticate MCP metadata requests when available ([#494](https://github.com/tjegbejimba/Glasswork/pull/494)) — @tjegbejimba
- Release Glasswork 1.4.8 ([#495](https://github.com/tjegbejimba/Glasswork/pull/495)) — @tjegbejimba
- Persist Planner sizes and define actionable scope ([#496](https://github.com/tjegbejimba/Glasswork/pull/496)) — @tjegbejimba
- Clarify locked MCP update failures ([#497](https://github.com/tjegbejimba/Glasswork/pull/497)) — @tjegbejimba
- Release Glasswork 1.4.9 ([#498](https://github.com/tjegbejimba/Glasswork/pull/498)) — @tjegbejimba
- Add Planner profiles and Not today recovery ([#499](https://github.com/tjegbejimba/Glasswork/pull/499)) — @tjegbejimba
- Enable side-by-side MCP updates ([#500](https://github.com/tjegbejimba/Glasswork/pull/500)) — @tjegbejimba
- Release Glasswork 1.4.10 ([#501](https://github.com/tjegbejimba/Glasswork/pull/501)) — @tjegbejimba
- Fall back from GitHub API rate limits ([#503](https://github.com/tjegbejimba/Glasswork/pull/503)) — @tjegbejimba
- Release Glasswork 1.4.11 ([#504](https://github.com/tjegbejimba/Glasswork/pull/504)) — @tjegbejimba
- Fix Ralph enqueue handling for Windows line endings ([#517](https://github.com/tjegbejimba/Glasswork/pull/517)) — @tjegbejimba
- Make Ralph coordinator preflight safe for worktrees ([#518](https://github.com/tjegbejimba/Glasswork/pull/518)) — @tjegbejimba
- Improve WinUI task scrolling and navigation performance ([#519](https://github.com/tjegbejimba/Glasswork/pull/519)) — @tjegbejimba
- Refresh Ralph's default worker model ([#520](https://github.com/tjegbejimba/Glasswork/pull/520)) — @tjegbejimba
- Improve Ralph linked-worktree startup ([#521](https://github.com/tjegbejimba/Glasswork/pull/521)) — @tjegbejimba
- Fix My Day crashes from stale row revisions ([#522](https://github.com/tjegbejimba/Glasswork/pull/522)) — @tjegbejimba
- Refresh Ralph launcher path handling ([#523](https://github.com/tjegbejimba/Glasswork/pull/523)) — @tjegbejimba
- Improve Ralph stale PRD recovery ([#524](https://github.com/tjegbejimba/Glasswork/pull/524)) — @tjegbejimba
- Refresh Ralph Windows startup lifecycle scripts ([#525](https://github.com/tjegbejimba/Glasswork/pull/525)) — @tjegbejimba
- Fix Research context file resolution ([#526](https://github.com/tjegbejimba/Glasswork/pull/526)) — @tjegbejimba
- Add one-click stable ID copying ([#527](https://github.com/tjegbejimba/Glasswork/pull/527)) — @tjegbejimba
- Refresh Ralph zero-item recovery scripts ([#528](https://github.com/tjegbejimba/Glasswork/pull/528)) — @tjegbejimba
- Automate App and MCP releases ([#530](https://github.com/tjegbejimba/Glasswork/pull/530)) — @tjegbejimba
- Refresh Ralph PRD branch recovery scripts ([#531](https://github.com/tjegbejimba/Glasswork/pull/531)) — @tjegbejimba
- Queue the next PRD slice ([#532](https://github.com/tjegbejimba/Glasswork/pull/532)) — @tjegbejimba
- Fix release evaluator native output parsing ([#534](https://github.com/tjegbejimba/Glasswork/pull/534)) — @tjegbejimba
- Queue the next PRD wave ([#535](https://github.com/tjegbejimba/Glasswork/pull/535)) — @tjegbejimba

## [App 1.3.0 / Mcp 0.5.0] — 2026-05-26

First versioned release since `v1.2.0` (2026-04-20). This release covers ~35 merged PRs across the
Backlog board view, structured-links system, Index aggregate refactor, and a substantial MCP
surface expansion.

### Added

#### App
- **Backlog board view** — kanban-style read-only board with drag-to-change-status and undo for
  mark-done operations (#148, #149, #150).
- **Structured links** — first-class `TaskLink` model with a `LinkUriPolicy` deep module that
  generates per-type URIs, a read-only `## Links` section on `TaskDetailPage`, and full add/delete
  UI for all link types. Includes lazy `ado_link` migration from legacy frontmatter (#127, #128,
  #129, #162, #163, #164, #169).
- **Markdown rendering in cards** — Backlog and My Day card descriptions render markdown and
  surface `glasswork://` deep-links (#123).
- **Sticky reload/conflict banners** — banners on `TaskDetailPage` now pin to the top instead of
  scrolling away with content (#176).
- **Sun icon feedback** + quick agent-command menu on My Day (#152, #156).
- **`scripts/launch-ralph.ps1`** — wrapper that lets Ralph's TDD loop launch reliably from any
  PowerShell-spawned bash on Windows, plus agent-facing docs (#158).

#### Mcp
- **`load_context` tool** — gives agents the same project context the in-app skill loads (#137,
  #177).
- **`search_tasks` tool** — topic discovery across task content (#191).
- **`glasswork-import-sprint` skill** for importing ADO sprint items as todos (#179).
- **Detection-before-display pattern** applied across MCP tools so agents see error states before
  rendering (#141, #178).

### Changed

#### App
- **`IndexService` deepened into an in-memory aggregate with a delta channel** — central
  architectural refactor per ADR 0010. Migrated all consumers (`MainWindow`, `SettingsPage`,
  UI-state GC, `BacklogViewModel`, `MyDayViewModel`, `WorkLogService`, `TaskService`,
  `TaskDetailPage`) to read from `Index.Tasks` and subscribe to `Index.Changed` instead of
  re-loading the vault. Deleted `TaskFileChangedExternally`, `_indexDebouncer`, and the
  `Index.Refresh()` shim (#184, #186, #187, #188, #189, #190, #192, #194, #196, #197, #198, #199).
- **Card blurbs render as plain text** instead of full `VaultMarkdownView` for performance and
  visual consistency (#185, #193).
- **`copilot-instructions.md`** updated with the XAML init-order architectural hard rule (#154).
- **Triage workflow** stopped auto-assigning Copilot to user-report issues (#171).
- **`glasswork-start-work` skill** now transitions task status to `in-progress` at kickoff (#168).

### Fixed

#### App
- **XAML init-order crashes** on Backlog navigation — handlers that reach for sibling named
  elements during `InitializeComponent` now gate on null; full defensive sweep across pages
  (#153).
- **Board view empty-state regression** that left the board permanently blank after a status
  change via context menu, hardened against refresh-order races (#170, #181).
- **Scroll position preservation** across mark-done refresh on the Backlog (#183, carried forward
  through the Index migration in #197).
- **Flaky `Debouncer.Trigger_FiresAgainAfterQuietPeriodElapses`** — replaced `Thread.Sleep` with
  signal-based waits (#155, #195).
- **Build of `Glasswork.App` on main** after a regression (#151).
- **Launcher POSIX path conversion** and **detach behavior** for Git Bash (#159, #160).
- **GitHub Actions workflows** fail loudly when `COPILOT_ASSIGN_TOKEN` is missing or rejected
  instead of silently no-op'ing (#167).

### Internal / Docs
- ADR 0010 — Index in-memory aggregate with delta channel.
- Structured links design recorded as an ADR (#130).
- Backlog scroll-preservation and board empty-state regressions documented inline.

## [App 1.2.0] — 2026-04-20

Initial tagged release. Pre-1.2.0 history is preserved in `git log`.

[Unreleased]: https://github.com/tjegbejimba/Glasswork/compare/v1.3.0...HEAD
[App 1.3.0 / Mcp 0.5.0]: https://github.com/tjegbejimba/Glasswork/compare/v1.2.0...v1.3.0
[App 1.2.0]: https://github.com/tjegbejimba/Glasswork/releases/tag/v1.2.0