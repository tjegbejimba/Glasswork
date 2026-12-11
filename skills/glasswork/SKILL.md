---
name: glasswork
description: 'Glasswork Task workflows, routed through version-matched guidance from the installed Glasswork CLI or MCP server. Use for the Glasswork app prompts "Start work on Glasswork task: <task-id>", "Resume Glasswork task: <task-id>", and "Wrap up Glasswork task: <task-id>"; for planning My Day ("what should I work on today?"); for importing the current ADO sprint ("Pull my sprint into Glasswork"); and for finding, reading, or updating Glasswork Tasks and their Notes.'
---

# Glasswork

Load guidance from the connected Glasswork component before using its task operations; that component is the authority for its version and available capabilities.

1. If shell execution is available, prefer the installed CLI. Check `glasswork capabilities --json` and load `glasswork guide bootstrap`.
2. For an MCP-only or host-selected MCP session, read `glasswork://guidance/manifest` and `glasswork://guidance/bootstrap` from the connected Glasswork MCP server.
3. Load the relevant workflow guide from that same component:
   - Start or resume work (`Start work on Glasswork task: <task-id>`, `Resume Glasswork task: <task-id>`): `task-start-resume` (`glasswork guide task-start-resume` or `glasswork://guidance/task-start-resume`).
   - Wrap up or explicitly complete work (`Wrap up Glasswork task: <task-id>`): `wrap-up` (`glasswork guide wrap-up` or `glasswork://guidance/wrap-up`).
   - Plan My Day: `plan-my-day` (`glasswork guide plan-my-day` or `glasswork://guidance/plan-my-day`).
   - Import a sprint: `sprint-import` (`glasswork guide sprint-import` or `glasswork://guidance/sprint-import`). A read-only question about the sprint is not an import.
   - Read a Task or update Notes outside those workflows: `task-read-update` (`glasswork guide task-read-update` or `glasswork://guidance/task-read-update`).

In the app prompts, the Task ID is the identifier after the colon; resolve it through the component rather than inferring a Vault path. Never switch transports to bypass a rejected write, missing precondition, stale Resource Revision, or permission boundary. Never update Task Markdown directly.
