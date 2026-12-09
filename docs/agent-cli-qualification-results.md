# CLI qualification results

Run date: 2026-12-09

## Installed package

Environment: Windows x64, .NET SDK 11.0.101, .NET runtime 10.0.16. No
Glasswork app process was needed.

`pwsh -NoProfile -File scripts\Invoke-CliPackageQualification.ps1` passed. It
packed and installed `glasswork-cli` 0.3.0 under the isolated repository-owned
`.artifacts\cli-package-qualification` directory, retrieved the bootstrap and
all five workflow guides, matched their content to `guidance/cli/`, validated
24 guide command references against installed help and capabilities, checked
the managed-write guarantees, and installed all six repository-owned skills
into the isolated skills directory. The generated `qualification.json` records
the platform and exact guide, command, operation, guarantee, and skill lists.

## Controlled process scenarios

The deterministic process-level acceptance drivers use the synthetic external
evidence and approval inputs in
[`tests/fixtures/cli-qualification/controlled-external-evidence.json`](../tests/fixtures/cli-qualification/controlled-external-evidence.json).
They make no ADO/Microsoft 365 service calls and perform no production Vault
writes.

- CLI process tests passed 26/26 after fixing the explicit `task context
  --depth` option; the test invokes the executable with `--depth 1` and checks
  the returned context.
- MCP planning/workflow process tests: 8 passed, including bounded planning,
  one approved direct pin with an unapproved Task left unpinned, parked
  wrap-up, explicit completion, stale-write rejection without a second
  transport mutation, and a deliberately discarded CLI Artifact response
  reconciled by MCP replay using the original mutation ID.
- MCP-only resource-process test is part of the MCP suite; it starts the server
  without shell-based guide retrieval and reads the manifest, bootstrap, and
  all five guides.
- The new `Install-GlassworkSkill.Tests.ps1` passed: all six skills were
  installed from repository sources, an existing copy was not overwritten
  without `-Force`, and an explicit force update refreshed it.

These are deterministic operation/transport scenarios, not a run of a
generative agent host. No production external-system integration was used.

## Trace summary

| Scenario | Recorded action trace | Observed outcome |
| --- | --- | --- |
| Start/resume | Load start/resume guide; read Task context; perform guarded status/Notes/Subtask progress; attempt stale update. | Existing work is retained; stale write conflicts without replacing newer content. |
| Parked wrap-up | Add/retrieve Artifact; append dated Notes; inspect Task and unfinished Subtask. | Artifact is available; Task remains unfinished and the Subtask remains `in_progress`. |
| Explicit completion | After the fixture's `explicitTaskCompletion: approve`, call guarded `task complete`; replay with the same mutation ID through MCP. | Completion replays once; stable Description, Notes, Subtask state, and allowed Task location are preserved. |
| My Day | Read bounded My Day/Backlog candidates; pin one Task with its Resource Revision and explicit approval; submit stale pin attempt. | Approved date pin is applied; stale mutation conflicts; unapproved candidate stays unpinned. |
| Sprint import | Create Task from fixture ADO item 42 with stable ID, mappings, Notes provenance, and primary Link; list; add the same Link again. | Exactly one Task remains; the primary ADO identity and mapped metadata persist; repeated Link operation is a no-op. |
| Protected ADO item | Reconcile fixture item 43 (`Removed`) against its primary Link; first try related item 42; separately reconcile a done Task. | Related ID 42 is rejected; matching primary item 43 cancels the active Task; the done Task remains done. |
| Rejected write | Attempt a Notes update using a stale Resource Revision; then read the Task through MCP. | CLI returns `conflict`; no alternate-transport write is issued; MCP reads the unchanged newer Notes. |
| Uncertain write | Persist Artifact through CLI while discarding the response; replay through MCP with `lost-cli-artifact-response`; read Artifact. | MCP reports replay, the original mutation identity is retained, and one Artifact is present. |
| MCP-only guidance | Start the standalone server; initialize/list resources; read manifest, bootstrap, and each workflow guide without invoking the CLI. | All six versioned resources are available and the manifest reports the server supplying them. |

## Manual controlled-agent trace

A manual agent used the installed CLI 0.3.0 and MCP 0.12.0 against a newly
created isolated Vault on Windows 11. The run did not access the production
Vault, live ADO, Microsoft 365, or personal skill locations. Fixture values
provided approvals; this does not prove native interactive approval behavior.

Start/resume, parked wrap-up, fixture-approved completion, one fixture-approved
My Day pin, sprint import/reimport, stale-write rejection without transport
fallback, and same-mutation-ID MCP replay passed. The run exposed an explicit
`--depth 1` rejection even though the guide advertised the option. Commit
`df6c64d` fixes the option validation; the CLI process regression and all 26
`GlassworkCliProcessTests` pass.

Remaining limits: the My Day pin used the fixture date 2026-09-09, not the
host date 2026-12-09; no live ADO or Microsoft 365 calls were made; exact
sprint iteration/assignee resolution was not testable from fixture evidence;
and fixture approval values are not native user-interactive approvals.

## Acceptance runs and environment constraints

| Check | Result | Evidence |
| --- | --- | --- |
| Windows CI | Passed | [Run 48417295849](https://github.com/tjegbejimba/Glasswork/actions/runs/48417295849): Core 1537/1537, MCP 419/419, Canvas Host 82/82, PowerShell script tests 216/216; app lint and installed CLI qualification passed. |
| Linux CI | Passed | [Run 48417295849](https://github.com/tjegbejimba/Glasswork/actions/runs/48417295849): Core 1535 passed, 2 skipped (1537 total), MCP 419/419, and installed CLI qualification passed. |
| CLI process regression suite | Passed: 26/26 | `FullyQualifiedName~GlassworkCliProcessTests` on Windows after the explicit-depth fix. |
| Installed package qualification | Passed on Windows and Linux | CLI 0.3.0, six guides, 24 command references, and six skills; CI uploaded per-platform qualification JSON. |

This qualification does not cover macOS or live external-service behavior.
