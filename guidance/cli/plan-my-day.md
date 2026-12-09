# Plan My Day

This version-matched guide is packaged with the installed Glasswork CLI. Check
`glasswork guide manifest` before relying on its operation list. An MCP-only host
can retrieve the same guide from `glasswork://guidance/plan-my-day`.

## Purpose and operating modes

Help the user decide which existing Glasswork Backlog Tasks belong in My Day
for a specific local date. The Vault is the task source of truth; bounded
Microsoft 365 context may be used only as evidence for prioritization. The CLI
provides evidence and guarded writes—it does not autonomously rank or plan.

Determine the mode from the user's request:

| Mode | When | Behavior |
|---|---|---|
| Interactive approval | Default when asked to plan a day or choose tasks. | Present a ranked shortlist and ask which Tasks to add. Write only the approved set. |
| Guarded autopilot | Only when explicitly asked to run automatically, use weekday/Scout/OpenClaw autopilot, or “just add the high-confidence ones.” | Write only high-confidence candidates with hard evidence and an exact Task match. If confidence is mixed, make no changes and report suggestions. |
| Dry run | Asked for a preview, what would be added, or no changes. | Rank and explain; make no writes. |

Use today's local date unless the user specifies another planning date. A
planning trigger is not blanket approval. Never expand an approved set, number
of changes, evidence sources, or explicitly configured autopilot limits.

## Gather bounded evidence

First inspect the version and available operations; all listed commands support
JSON for structured results:

```text
glasswork guide manifest
glasswork capabilities --json
glasswork vault resolve --json
glasswork my-day list --limit 50 --json
glasswork backlog list --limit 50 --json
```

Read My Day first: existing items, capacity, and carryover constrain what to
recommend. Prefer bounded discovery next:

```text
glasswork overdue list --limit 50 --json
glasswork task query --status todo --status doing --limit 50 --json
glasswork task search "<candidate topic>" --limit 20 --json
glasswork task read <task-id> --json
```

Use the smallest useful candidate query and inspect only promising Tasks.
`task query` supports status, type, parent, tag, blocker, ordering, cursor, and
limit filters. Continue with `--cursor <nextCursor>` when its response supplies
one, and account for unreviewed pages before judging the candidate set.
`task search` searches titles, Description, Notes, Subtasks, and tags; its
snippets may contain task prose, so retrieve only targeted results. Search is
discovery, not proof that no other candidate exists.
Use broader Backlog/list results only when narrower reads cannot evaluate
eligibility. Only add existing Backlog Tasks unless the user explicitly asks to
create tasks.

The Backlog query includes active Tasks, including blocked Tasks, and reports
readiness, blocker details, type, due/scheduled dates, and Resource Revision.
`ready: false` or `status: blocked` is not an invitation to schedule blocked
work. The My Day query uses the app's promotion policy: today's direct pins,
eligible due-date promotion, and eligible Subtask promotion; blocked and
terminal Tasks are excluded. `scheduled` is the direct pin date, while
`inMyDayToday` reports effective membership. Pins are date-scoped; an old pin
does not mean the Task is in My Day today. A PBI's due date alone does not
promote its container. Treat Tasks already in My Day today as constraints or
carryover, not new candidates.

The Vault must already be configured and readable. A missing/invalid Vault,
failed query, truncation that cannot be resolved, or missing eligibility
evidence is a blocked planning result—not evidence that nothing qualifies.
For truncated lists, increase the limit up to 100 and account for any remaining
truncation.

## Microsoft 365 evidence boundary

Microsoft 365 access remains in the host's existing Work IQ/Microsoft 365 tools;
the Glasswork CLI does not access calendars, mail, Teams, ADO, or other external
systems. Derive candidate topics, exact Task titles, links, IDs, people, and
commitments from Glasswork before requesting external context. Query only
context that can discriminate among those candidates.

Bound the evidence window to “since the last Plan My Day run,” capped at three
calendar days. If last-run state is unavailable, use the last three days. On
Monday, include the prior Friday through Monday. For Teams, inspect only
recently active chats relevant to candidate Tasks; do not broadly collect
messages or message bodies. Ask for summarized signals, not raw email/Teams
bodies. Prefer source/sender, channel or mailbox, timestamp, subject/title, and
a short citation. Fetch the minimum evidence needed to establish or reject a
match. Read referenced files only when the message or calendar context points
to them and they affect prioritization.

Do not copy full Teams messages, email bodies, or meeting transcripts into the
Vault. Evidence belongs in the planning response/notification, not Task Notes
or Artifacts by default. Do not write rationale into Notes or Artifacts unless
the user explicitly asks, create tasks from communications unless explicitly
asked, or send external messages, invitations, or comments.

## Confidence and ranking

A candidate is high-confidence only when it has at least one hard signal:

- Due today or overdue.
- An explicit recent ask from another person.
- A meeting follow-up, action item, or preparation item tied to today's or
  recent meetings.
- A blocker/unblock signal that changes what the user can work on.
- Already in progress and related to recent Teams, email, or calendar activity.

The signal must map defensibly to the exact Glasswork Task through its title,
description/context, shared link or work-item/incident/PR ID, or a clearly
matching commitment/action item. A meeting topic, email subject, keyword, or
general project overlap alone is not an exact match. If multiple Tasks could
fit, do not add any automatically. Vague topical overlap, old context, and
“this seems important” are soft signals, not autopilot evidence. In interactive
mode, soft-signal Tasks may appear only as lower-confidence suggestions after
the high-confidence shortlist.

Rank by expected value for today's work:

1. Time-sensitive due/overdue work.
2. Explicit asks and commitments to other people.
3. Meeting preparation/follow-up needed today.
4. Active blockers/unblocks.
5. Work already in progress with recent context.
6. Priority and recency as tie-breakers.

There is no fixed task cap. Recommend/add every Task that clears the applicable
confidence bar without padding the list. If eligibility evidence cannot be
evaluated, report blocked rather than “nothing qualifies.”

## Interactive approval

1. Read My Day constraints, then discover bounded Backlog candidates.
2. Derive candidate identifiers/topics and gather only bounded,
   candidate-relevant Microsoft 365 signals.
3. Inspect likely Task details with `task read` or a targeted query/search.
4. Present a ranked shortlist, not a one-by-one walk through every Backlog
   Task. Include Task IDs/titles, confidence, hard signal, concise evidence,
   carryover constraints, and meaningful uncertainty.
5. Ask which Tasks to add. If an approval/choice tool is available, offer a
   compact choice such as “Add all high-confidence,” “Choose individually,” or
   “Dry run only.”
6. For approved Tasks only, apply the guarded operation below.
7. Report what changed and what was intentionally left out.

## Guarded autopilot

Use only after an explicit request for automation or no-review behavior. Gather
the same bounded evidence as interactive mode, then add only candidates meeting
the high-confidence rule and exact-match requirement. If eligibility was
successfully evaluated and no high-confidence candidates qualify, make no
writes and report “No tasks added.” Report ambiguous/low-confidence candidates
as suggestions without adding them. Keep an automation notification brief.

Autopilot's sole write is a direct My Day pin for an existing Task. Never modify
Notes, Artifacts, status, priority, due dates, Subtasks, email, Teams, or
calendar.

## Apply only approved/eligible changes

Immediately before each write, read that Task again and use the fresh
`resourceRevision`. Generate a unique mutation ID for each distinct request.
Serialize writes:

```text
glasswork task my-day-set <task-id> --date <yyyy-MM-dd> --if-revision <resource-revision> --mutation-id <unique-id> --json
glasswork task my-day-toggle <task-id> --in-my-day true --if-revision <resource-revision> --mutation-id <unique-id> --json
```

`my-day-set` defaults to today's local date if `--date` is omitted.
`my-day-toggle --in-my-day false` clears only the direct pin; a Task can remain
in My Day through due-date or Subtask promotion. These are guarded Task updates
through the shared managed mutation boundary; they do not write Markdown
directly. A successful response includes the outcome, mutation ID, and
revisions. Verify the resulting state before claiming a Task was added.

A `conflict` means the Resource Revision changed. Re-read the Task and
reassess the proposal before preparing a new request with a new mutation ID.
If a response is uncertain, reconcile the same mutation through managed reads
and its mutation ID. Do not blindly retry, switch transports to bypass a
rejection, or start a second request before resolving the first. Continue only
with Tasks whose eligibility can still be evaluated safely, and report partial
write failures accurately.

## Response formats

Interactive planning:

```markdown
## Recommended for My Day

| Rank | Task | Confidence | Hard signal | Evidence |
|---:|---|---|---|---|
| 1 | `task-id` - Task title | High | Due today | Due YYYY-MM-DD; concise related signal/source and time |

## Already in My Day

Brief carryover constraints, if any.

## Not adding automatically

Low-confidence or ambiguous items, with one-line reasons.
```

Autopilot:

```markdown
Added to My Day for YYYY-MM-DD:
- `task-id` - Task title (hard signal; short evidence)

Not added:
- `task-id` - reason
```

Use “No tasks added to My Day for YYYY-MM-DD” only after successful Glasswork
reads and successful eligibility evaluation. If startup/read fails, candidate
details cannot be evaluated, or required Microsoft 365 evidence is unavailable,
report a blocked result instead:

```markdown
Planning blocked for YYYY-MM-DD. No My Day changes were attempted.
- Failed stage: Glasswork startup/read or candidate eligibility
- Error: concise actionable error
```

For partial writes, report each Task accurately:

```markdown
My Day update partially completed for YYYY-MM-DD.
- Added and verified: `task-id`
- Failed/not verified: `task-id` - concise error
```

Never report “nothing qualifies” when retrieval/evaluation failed, or claim a
Task was added unless the write was verified.

## MCP-only host

If shell execution or the CLI is unavailable, retrieve the version-matched guide
and manifest through the connected Glasswork MCP server. Use the existing
`get_my_day`, `list_overdue`, bounded `query_tasks`/`search_tasks`, and Task
read/context tools for evidence. Apply an approved pin or clear through
`set_my_day` or `toggle_my_day` with the observed Resource Revision and a
client-generated unique mutation ID. Serialize updates and verify the result.
A rejected MCP write remains rejected; transport fallback is not a way around
preconditions or permission boundaries. Do not use a separate helper or
workflow-specific mutation path.
