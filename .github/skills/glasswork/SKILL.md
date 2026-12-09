---
name: glasswork
description: Route Glasswork Task discovery, reads, context, Notes updates, and start/resume progress through version-matched guidance packaged with the installed Glasswork CLI or MCP server.
---

# Glasswork

Load guidance from the connected Glasswork component before using its task operations; that component is the authority for its version and available capabilities.

1. If shell execution is available, prefer the installed CLI. Check `glasswork capabilities --json` and load `glasswork guide bootstrap`.
2. For an MCP-only or host-selected MCP session, read `glasswork://guidance/manifest` and `glasswork://guidance/bootstrap` from the connected Glasswork MCP server.
3. Before starting or resuming a Task, load the version-matched `task-start-resume` guide (`glasswork guide task-start-resume` or `glasswork://guidance/task-start-resume`).
4. For a Task read or Notes update outside that workflow, load `task-read-update` from the same installed component.

Use the older `glasswork-start-work` and `glasswork-resume` entry points as compatible routes into the same guide; they do not define separate workflow policy. Never switch transports to bypass a rejected write, missing precondition, stale Resource Revision, or permission boundary. Never update Task Markdown directly.
