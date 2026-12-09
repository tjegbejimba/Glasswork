---
name: glasswork-wrap-up
description: 'Wrap up a Glasswork task that''s done or being parked. Use when the user pastes "Wrap up Glasswork task: <task-id>", asks to finish/close a Glasswork task, or hits the Glasswork app''s "Wrap up" button.'
---

# Glasswork — Wrap Up

This compatibility entry point preserves the `Wrap up Glasswork task: <task-id>`
invocation and the Glasswork app's **Wrap up** prompt. The Task ID is the
identifier in that prompt; do not infer a Vault path or use a personal Vault
location.

Load the canonical `glasswork` skill, then retrieve the version-matched
`wrap-up` guide from the installed component:

- CLI: `glasswork guide wrap-up`
- MCP-only: `glasswork://guidance/wrap-up`

Follow that guide for progress preservation, Notes and Artifact handling,
parking unfinished work, and explicit completion. The installed guide is the
only source of workflow policy. Never edit Task Artifacts in the app or write
Task/Artifact Markdown directly.
