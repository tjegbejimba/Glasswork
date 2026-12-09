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

- Core CLI and prompt/compatibility tests: an earlier run passed 36/36,
  including the three app-generated lifecycle prompt forms, all five
  compatibility triggers, start/resume context and progress, and fresh/repeat
  ADO-backed import with primary-link and metadata assertions. After the ADO
  fixture was wired into the protected-item scenario, the class run passed
  35/36; `StartAndResumeProgressOperationsReconcileStaleRevisionAndPreserveExistingWork`
  returned exit code 6 during `addSubtask`. The same test passed when run
  alone (1/1), so the class-level Windows result remains mixed.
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

## Acceptance runs and environment constraints

| Check | Result | Evidence |
| --- | --- | --- |
| Targeted Core CLI/prompt suite | Mixed: earlier 36/36; latest 35/36 | `GlassworkCliProcessTests` and `TaskInvocationFormatterTests`; the single failed method passed alone on diagnostic rerun. |
| Targeted MCP workflow process suite | Passed: 8/8 | `FullyQualifiedName~GlassworkCliPlanningProcessTests` |
| Targeted MCP-only guidance delivery | Passed: 1/1 | `FullyQualifiedName~AgentGuidanceResourceProcessTests` |
| Full `Glasswork.Tests` | Failed: 1501 passed, 33 failed | Run exposed a stale expected capability count (corrected; targeted tests passed) plus Windows file-replacement IO errors and file-watcher/debounce timeouts. |
| Full `Glasswork.Mcp.Tests` | Failed: 417 passed, 2 failed | `ListTasks_FilterByStatus_DoingReturnsInProgress` and `ListSubtasks_ReturnsChildFieldsSizeAndRevisionFromOneSnapshot` failed with `System.IO.IOException: Unable to remove the file to be replaced.` |
| Full PowerShell script suite | Failed: 215 passed, 1 failed | `CiWorkflow.Tests.ps1`'s Linux portability check could not start Bash: `execvpe(/bin/bash) failed: No such file or directory`; it then observed 1 command instead of 23. The new installer test passed. |
| Linux CLI/Core/shared-operation runs | Not run | WSL lists only `docker-desktop`; its Bash is absent. `docker info` could not connect to `dockerDesktopLinuxEngine`. Linux results therefore remain unverified. |

The first full Core run preceded correction of its outdated expected operation
list, so the complete Core suite has not been demonstrated green on Windows.
The targeted CLI class has both a clean 36/36 run and a later mixed run after
the fixture update; the one failing method passed alone. Linux must be qualified
on a real Linux runner with the .NET 10 runtime; Windows results do not imply
Linux success. macOS is not part of this qualification matrix.
