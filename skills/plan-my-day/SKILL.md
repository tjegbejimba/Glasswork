---
name: plan-my-day
description: Plan the user's Glasswork My Day from Backlog tasks and bounded Microsoft 365 context. Use whenever the user asks to plan their day, choose what to work on today, add likely work to My Day, review Backlog against Teams/email/calendar context, run a weekday Scout/OpenClaw-style day planner, or automate daily Glasswork planning. Also trigger for "what should I work on today?", "pick my focus tasks", "daily planning", "Scout plan my day", or "add high-confidence tasks to My Day", even without naming Glasswork.
---

# Plan My Day compatibility entry point

Load the canonical `glasswork` skill, then retrieve the version-matched planning guide from the installed Glasswork component; this entry point contains no separate planning policy.

- With shell access and the CLI installed, retrieve `glasswork guide plan-my-day`.
- For an MCP-only host, read `glasswork://guidance/plan-my-day` from the connected Glasswork MCP server.

Follow that guide's evidence, approval, autopilot, and guarded My Day operation boundaries. Do not rank or mutate through an alternate workflow-specific implementation.
