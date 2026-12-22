using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Glasswork.Core.Models;

namespace Glasswork.Core.Host;

/// <summary>A composed My Day at one host revision (ADR 0029). Rows are display-ready for any client.</summary>
public sealed record MyDaySnapshot(
    long Revision,
    string LocalDay,
    IReadOnlyList<MyDayRow> Today,
    IReadOnlyList<MyDayRow> RecentlyCompleted,
    IReadOnlyList<MyDayRow> Suggestions);

/// <summary>
/// One My Day row. <see cref="Markdown"/> carries the Task in its canonical file form so native
/// Glasswork can rebuild its full row model; lightweight clients read the flat fields.
/// <see cref="TodaysSubtasks"/> are the promoted inline Subtasks (distinct from
/// <see cref="Children"/>, the child Tasks nested under a PBI container).
/// </summary>
public sealed record MyDayRow(
    string TaskId,
    string Title,
    string Status,
    string Priority,
    string Type,
    string? Due,
    string? MyDay,
    string? ParentId,
    string? ResourceRevision,
    string Markdown,
    IReadOnlyList<MyDaySubtask>? TodaysSubtasks,
    IReadOnlyList<MyDayRow>? Children);

public sealed record MyDaySubtask(int Index, string Text, bool IsCompleted, string Status);

/// <summary>Anything that can produce the canonical My Day. Native My Day reads only through this.</summary>
public interface IMyDaySnapshotSource
{
    Task<MyDaySnapshot> GetMyDayAsync(CancellationToken cancellationToken);
}

/// <summary>
/// One Task a removal acts on. <see cref="ObservedRevision"/> is the Resource Revision the
/// client displayed; the host uses it to refuse clearing a pin from a Task that has changed.
/// </summary>
public sealed record RemovalTarget(string TaskId, string? ObservedRevision);

/// <summary>
/// Remove Tasks from My Day for the day the client is looking at. <see cref="CommandId"/> is the
/// client's idempotency key: resubmitting or reconciling it never repeats the removal.
/// </summary>
public sealed record RemoveFromMyDayCommand(
    string CommandId,
    string ObservedDay,
    IReadOnlyList<RemovalTarget> Targets);

public enum CommandStatus
{
    /// <summary>Every target is removed and its changes are durable.</summary>
    Committed,
    /// <summary>
    /// The day or a Task changed since the client looked, or a recovery could not safely
    /// finish. Nothing was overwritten; <see cref="CommandOutcome.Snapshot"/> is fresh.
    /// </summary>
    Conflict,
    /// <summary>The host could not persist the change. The intent is retained for recovery.</summary>
    Failed,
    /// <summary>The host has no record of this command.</summary>
    Unknown,
    /// <summary>
    /// The exact Subtask is provably already done (for example another client completed it).
    /// Nothing was written by this command.
    /// </summary>
    AlreadyDone,
    /// <summary>The Task or the Subtask no longer exists. Nothing was written.</summary>
    NotFound,
    /// <summary>
    /// The Task changed and the Subtask can no longer be identified without guessing (for
    /// example identical titles). Nothing was written; the user must act again on a fresh view.
    /// </summary>
    Ambiguous,
    /// <summary>The host understood the request but the Task or Subtask cannot be completed.</summary>
    Rejected,
}

/// <summary>
/// One Subtask as displayed at a Task's Resource Revision. <see cref="Index"/> is its position
/// in the Task's full Subtask list at that revision, and <see cref="TextCount"/> how many
/// Subtasks share its exact title then. The index is only meaningful together with the
/// revision; it is never an identity on its own.
/// </summary>
public sealed record SubtaskTarget(int Index, string Text, int TextCount, string Status, bool IsCompleted);

/// <summary>
/// Mark the exact <see cref="Target"/> Subtask done (never toggle) while the Task is still at
/// <see cref="ObservedRevision"/>. <see cref="CommandId"/> is the mutation ID: resubmitting the
/// identical command after an uncertain outcome never repeats or reverses the completion.
/// </summary>
public sealed record CompleteSubtaskCommand(
    string CommandId,
    string TaskId,
    string ObservedRevision,
    SubtaskTarget Target);

public sealed record SubtaskCompletionOutcome(
    string CommandId,
    CommandStatus Status,
    bool Replayed,
    string? Message,
    TaskDetailSnapshot? Detail,
    MyDaySnapshot? Snapshot);

public sealed record TargetOutcome(string TaskId, CommandStatus Status, string? Message);

public sealed record CommandOutcome(
    string CommandId,
    CommandStatus Status,
    bool Replayed,
    IReadOnlyList<TargetOutcome> Targets,
    string? Message,
    MyDaySnapshot? Snapshot);

public enum TaskDetailAvailability
{
    Readable,
    /// <summary>No Task has this id (never existed, deleted or moved). Nothing can be written to it.</summary>
    Missing,
    /// <summary>The Task file exists but cannot be read right now. Nothing can be written to it.</summary>
    Unreadable,
}

/// <summary>
/// One Task's detail as the host sees it: the shared presentation-neutral
/// <see cref="TaskDetailProjection"/> plus the My Day context a client needs to keep a Task open
/// after it leaves My Day. Identified by <see cref="TaskId"/>, never by a list position.
/// <see cref="IsWritable"/> is false whenever the Task is missing, unreadable or read-only.
/// </summary>
public sealed record TaskDetailSnapshot(
    string TaskId,
    TaskDetailAvailability Availability,
    string? Message,
    bool InMyDay,
    bool IsWritable,
    string? ResourceRevision,
    TaskDetailProjection? Projection,
    IReadOnlyList<SubtaskTarget>? Subtasks = null);

public enum HostConnectionState
{
    /// <summary>Starting or attaching to the host; no snapshot yet.</summary>
    Connecting,
    /// <summary>Attached, with a current snapshot. The only state that serves reads.</summary>
    Live,
    /// <summary>Connection lost; reconnecting. Reads fail rather than serve old data.</summary>
    Stale,
    /// <summary>The host speaks an incompatible protocol; an update or restart is required.</summary>
    Incompatible,
    /// <summary>
    /// The host is draining for a Glasswork update. Writes are disabled; the session reconnects
    /// to the replacement host by itself.
    /// </summary>
    Updating,
    Closed,
}

/// <summary>Identifies a client at handshake. <see cref="Role"/> is e.g. "native", "rex" or "test".</summary>
public sealed record HostClientInfo(string Role, string ComponentVersion, string BuildId = "")
{
    public int ProtocolMajor { get; init; } = HostProtocol.Major;
    public int ProtocolMinor { get; init; } = HostProtocol.Minor;
}

public sealed record HostInfo(
    int ProtocolMajor,
    int ProtocolMinor,
    string HostVersion,
    int ProcessId,
    IReadOnlyList<string> Capabilities,
    bool Draining = false);

/// <summary>Result of asking a host to drain for an update. <see cref="Drained"/> means it accepted no more writes, finished the ones in flight and is exiting.</summary>
public sealed record HostDrainOutcome(bool Drained, string? Message);

/// <summary>
/// What the host recorded for a command whose outcome was unknown when the connection dropped.
/// Raised once per uncertain command, before the session accepts writes again.
/// </summary>
public sealed record ReconciledCommand(string CommandId, CommandStatus Status, bool Replayed, string? Message);

/// <summary>
/// One client's attachment to the shared host. Opening never blocks: connecting, starting the
/// host on demand and reconnecting happen in the background. There is deliberately no direct
/// file fallback: when not <see cref="HostConnectionState.Live"/> a read fails with
/// <see cref="HostUnavailableException"/>.
/// </summary>
public interface IHostSession : IMyDaySnapshotSource, IAsyncDisposable
{
    HostConnectionState State { get; }
    HostInfo? Host { get; }

    /// <summary>Reason the session is <see cref="HostConnectionState.Incompatible"/>, if it is.</summary>
    string? IncompatibleReason { get; }

    /// <summary>
    /// Raised with the current snapshot on every attach (initial read and each reconnect catch-up)
    /// and whenever the host publishes a new revision. Raised on a background thread.
    /// </summary>
    event EventHandler<MyDaySnapshot>? Changed;

    event EventHandler<HostConnectionState>? StateChanged;

    /// <summary>
    /// Raised for each write whose outcome was unknown when the connection dropped, after the
    /// session reconciled it with the host by its original command id and before it is
    /// <see cref="HostConnectionState.Live"/> again.
    /// </summary>
    event EventHandler<ReconciledCommand>? CommandReconciled;

    /// <summary>
    /// Asks the host to pause writes, finish the accepted ones and exit so its binaries can be
    /// replaced (the updater's side of ADR 0029). Returns not-drained, leaving the host running
    /// and writable, when in-flight writes do not finish within <paramref name="timeout"/>.
    /// </summary>
    Task<HostDrainOutcome> DrainAsync(TimeSpan timeout, CancellationToken cancellationToken);

    /// <summary>
    /// Removes Tasks from My Day through the host. Only a live, caught-up session may write:
    /// otherwise this throws <see cref="HostUnavailableException"/>. There is no offline queue
    /// and no direct file fallback. If the connection drops mid-command the exception means
    /// "outcome unknown": call <see cref="GetCommandOutcomeAsync"/> with the same command id.
    /// </summary>
    Task<CommandOutcome> RemoveFromMyDayAsync(RemoveFromMyDayCommand command, CancellationToken cancellationToken);

    /// <summary>What the host recorded for a command id, or <see cref="CommandStatus.Unknown"/>.</summary>
    Task<CommandOutcome> GetCommandOutcomeAsync(string commandId, CancellationToken cancellationToken);

    /// <summary>
    /// Completes one Subtask through the host's managed write path. Same write rules as
    /// <see cref="RemoveFromMyDayAsync"/>: only a live session writes, nothing is queued, and a
    /// <see cref="HostUnavailableException"/> mid-command means "outcome unknown". Reconcile by
    /// resubmitting the identical command: the host replays the recorded result by command id.
    /// </summary>
    Task<SubtaskCompletionOutcome> CompleteSubtaskAsync(CompleteSubtaskCommand command, CancellationToken cancellationToken);

    /// <summary>Reads one Task's detail without watching it.</summary>
    Task<TaskDetailSnapshot> GetTaskDetailAsync(string taskId, CancellationToken cancellationToken);

    /// <summary>
    /// Reads one Task's detail and keeps it open: <see cref="TaskDetailChanged"/> then fires
    /// whenever the host sees a different state for it (including after a reconnect), whether or
    /// not the Task is still in My Day. Release with <see cref="CloseTaskDetailAsync"/>.
    /// </summary>
    Task<TaskDetailSnapshot> OpenTaskDetailAsync(string taskId, CancellationToken cancellationToken);

    Task CloseTaskDetailAsync(string taskId, CancellationToken cancellationToken);

    /// <summary>Raised on a background thread for every open Task detail whose state changed.</summary>
    event EventHandler<TaskDetailSnapshot>? TaskDetailChanged;
}

public interface IGlassworkHostClient
{
    IHostSession Open(HostClientInfo info);
}

public class HostUnavailableException(string message, Exception? inner = null)
    : Exception(message, inner)
{
    /// <summary>
    /// True when the request was sent but its acknowledgement was lost: the host may have
    /// committed it. Never report such a write as "not applied" until
    /// <see cref="IHostSession.CommandReconciled"/> delivers the settled outcome.
    /// </summary>
    public bool OutcomeUnknown { get; init; }
}

/// <summary>The host answered but refused the request, so retrying the same request cannot help.</summary>
public sealed class HostRejectedException(string message) : HostUnavailableException(message);
