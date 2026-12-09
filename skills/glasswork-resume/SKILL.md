---
name: glasswork-resume
description: 'Resume an in-flight Glasswork task. Use when the user pastes "Resume Glasswork task: <task-id>", asks to pick a Glasswork task back up, or hits the Glasswork app''s "Resume" button.'
---

# Glasswork — Resume

This compatibility entry point preserves the `Resume Glasswork task: <task-id>` invocation and the Glasswork app's **Resume** prompt. The Task ID is the identifier in that prompt; do not infer a Vault path or use a personal Vault location.

Load the canonical `glasswork` skill, then load the version-matched `task-start-resume` guide from the installed component:

- CLI: `glasswork guide task-start-resume`
- MCP-only: `glasswork://guidance/task-start-resume`

Follow that guide to reload prior Notes/Subtask progress and related context, quote the latest dated Notes entry, respect the approval boundary, and continue through guarded managed operations. Resuming must not reset Task state, erase Notes, or recreate completed Subtasks. Do not read or write Task Markdown directly.
