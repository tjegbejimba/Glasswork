---
name: glasswork-import-sprint
description: 'Import current-sprint ADO work items into Glasswork as todo tasks. Use when the user says "Pull my sprint into Glasswork", "Import my current sprint from ADO", "Sync ADO sprint to my todos", or otherwise asks to bring their current Azure DevOps sprint into Glasswork. Does NOT trigger on read-only questions like "what''s in my sprint" — that''s a query, not an import.'
---

# Glasswork — Import Sprint

This skill is a compatibility entrypoint. Before importing, load the
canonical `glasswork` skill, then retrieve the version-matched guide from the
installed Glasswork component:

- CLI host: `glasswork guide sprint-import`
- MCP-only host: `glasswork://guidance/sprint-import` from the connected
  Glasswork MCP server. Read `glasswork://guidance/manifest` to identify the
  server build that supplied it.

The guide defines the supported managed Task operations, ADO-to-Task mappings,
primary ADO identity, revision and mutation preconditions, repeat-import rules,
and protected lifecycle behavior. Follow it as the sole source of operational
steps. Do not follow older copies of this skill or recreate its former direct
Markdown/frontmatter/file-move workflow.

ADO evidence collection remains external, using the user's existing ADO tools.
Do not query or mutate ADO from the Glasswork CLI, and do not write Task files
directly. If the installed guide, required operation, authorization, or
precondition is unavailable, stop that mutation and report the limitation; do
not switch transports to bypass a rejection or conflict.
