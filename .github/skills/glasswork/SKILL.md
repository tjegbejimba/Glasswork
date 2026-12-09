---
name: glasswork
description: Route Glasswork Task reads and Notes updates through guidance packaged with the installed Glasswork CLI or MCP server. Use when an agent needs to inspect a Task, update its Notes, or discover supported Glasswork task operations.
---

# Glasswork

Load guidance from the connected Glasswork component before using its task operations; that component is the authority for its version.

1. If shell execution is available, prefer the installed CLI and run `glasswork guide bootstrap`.
2. For an MCP-only or host-selected MCP session, read `glasswork://guidance/manifest` and `glasswork://guidance/bootstrap` from the connected Glasswork MCP server.
3. Before reading a Task or updating Notes, load `glasswork guide task-read-update` or `glasswork://guidance/task-read-update` from that same component.
