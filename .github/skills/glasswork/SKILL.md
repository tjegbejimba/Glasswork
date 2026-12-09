---
name: glasswork
description: Route Glasswork Task start, resume, wrap-up, My Day planning, sprint import, discovery, reads, and Notes updates through version-matched guidance packaged with the installed Glasswork CLI or MCP server.
---

# Glasswork

Load guidance from the connected Glasswork component before using its task operations; that component is the authority for its version and available capabilities.

1. If shell execution is available, prefer the installed CLI. Check `glasswork capabilities --json` and load `glasswork guide bootstrap`.
2. For an MCP-only or host-selected MCP session, read `glasswork://guidance/manifest` and `glasswork://guidance/bootstrap` from the connected Glasswork MCP server.
3. Load the relevant workflow guide from that same component:
   - Start or resume work: `task-start-resume` (`glasswork guide task-start-resume` or `glasswork://guidance/task-start-resume`).
   - Wrap up or explicitly complete work: `wrap-up` (`glasswork guide wrap-up` or `glasswork://guidance/wrap-up`).
   - Plan My Day: `plan-my-day` (`glasswork guide plan-my-day` or `glasswork://guidance/plan-my-day`).
   - Import a sprint: `sprint-import` (`glasswork guide sprint-import` or `glasswork://guidance/sprint-import`).
   - Read a Task or update Notes outside those workflows: `task-read-update` (`glasswork guide task-read-update` or `glasswork://guidance/task-read-update`).

The `glasswork-start-work`, `glasswork-resume`, `glasswork-wrap-up`, `plan-my-day`, and `glasswork-import-sprint` entry points preserve their existing triggers and route into this skill and the matching versioned guide. They do not define separate workflow policy. Never switch transports to bypass a rejected write, missing precondition, stale Resource Revision, or permission boundary. Never update Task Markdown directly.
