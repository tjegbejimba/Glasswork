---
name: glasswork-start-work
description: 'Start fresh work on a Glasswork task. Use when the user pastes "Start work on Glasswork task: <task-id>", asks to begin a Glasswork task, or kicks off a new task from the Glasswork app''s "Start work" button.'
---

# Glasswork — Start Work

This compatibility entry point preserves the `Start work on Glasswork task: <task-id>` invocation and the Glasswork app's **Start work** prompt. The Task ID is the identifier in that prompt; do not infer a Vault path or use a personal Vault location.

Load the canonical `glasswork` skill, then load the version-matched `task-start-resume` guide from the installed component:

- CLI: `glasswork guide task-start-resume`
- MCP-only: `glasswork://guidance/task-start-resume`

Follow that guide for Task discovery, context, approval boundaries, and managed progress updates. It is the only source of workflow policy; do not read or write Task Markdown directly.
