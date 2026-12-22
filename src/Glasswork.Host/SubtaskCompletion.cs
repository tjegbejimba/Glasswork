using Glasswork.Core.Host;
using Glasswork.Core.Models;
using Glasswork.Core.Services;

namespace Glasswork.Host;

public sealed record SubtaskCompletionResult(CommandStatus Status, bool Replayed, string? Message, bool Wrote);

/// <summary>
/// Guarded Subtask completion (ADR 0029). The host enforces mutation preconditions only: the
/// observed parent Resource Revision, the exact Subtask the client displayed and the mutation
/// ID. It never retargets a Subtask on its own; consent for agent-initiated writes is a
/// separate concern that lives in the Copilot conversation, not here.
/// </summary>
public sealed class SubtaskCompletion(VaultService vault, ResourceMutationService mutations)
{
    public SubtaskCompletionResult Execute(CompleteSubtaskCommand command)
    {
        if (string.IsNullOrWhiteSpace(command.CommandId)
            || string.IsNullOrWhiteSpace(command.TaskId)
            || string.IsNullOrWhiteSpace(command.ObservedRevision)
            || command.Target is null
            || command.Target.Index < 0)
            return Result(CommandStatus.Rejected, "A command id, Task, observed revision and Subtask are required.");

        ResourceMutationOutcome outcome;
        try
        {
            outcome = mutations.CompleteSubtask(
                command.CommandId, command.TaskId, command.ObservedRevision,
                command.Target.Index, command.Target.Text);
        }
        catch (Exception ex) when (ResourceMutationService.IsExpectedPersistenceFailure(ex))
        {
            return Result(CommandStatus.Failed, $"The Subtask could not be saved: {ex.Message}");
        }

        return outcome.Outcome switch
        {
            "applied" => new(CommandStatus.Committed, outcome.Replayed, null, !outcome.Replayed),
            "no_op" => new(CommandStatus.AlreadyDone, outcome.Replayed, "The Subtask is already done.", false),
            "not_found" => Result(CommandStatus.NotFound, "The Task no longer exists."),
            "conflict" => ResolveStale(command),
            "validation_error" when outcome.Error == ResourceMutationService.SubtaskTargetMismatchError =>
                Result(CommandStatus.Conflict, "The Subtask moved or changed. Refresh and try again."),
            _ => Result(CommandStatus.Rejected, outcome.Error ?? $"The change was refused ({outcome.Outcome})."),
        };
    }

    // The Task moved on after the client looked. Never write; only decide what to tell the user.
    private SubtaskCompletionResult ResolveStale(CompleteSubtaskCommand command)
    {
        GlassworkTask? current;
        try { current = vault.Load(command.TaskId); }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return Result(CommandStatus.Failed, $"The Task cannot be read right now: {ex.Message}");
        }
        if (current is null) return Result(CommandStatus.NotFound, "The Task no longer exists.");

        var matches = current.Subtasks.Where(s => s.Text == command.Target.Text).ToList();
        if (matches.Count == 0)
            return Result(CommandStatus.NotFound, "The Subtask no longer exists. Refresh and choose again.");
        // Only a title that was unique then and is unique now identifies the same Subtask.
        if (command.Target.TextCount != 1 || matches.Count != 1)
            return Result(CommandStatus.Ambiguous, "Several Subtasks share this title, so the host cannot tell which one you meant. Refresh and choose again.");
        if (matches[0].Status != "dropped" && matches[0].IsEffectivelyDone)
            return Result(CommandStatus.AlreadyDone, "The Subtask is already done.");
        return Result(CommandStatus.Conflict, "The Task changed since you looked. Refresh and complete the Subtask again.");
    }

    private static SubtaskCompletionResult Result(CommandStatus status, string message) =>
        new(status, false, message, false);

    public static IReadOnlyList<SubtaskTarget> Targets(GlassworkTask task) =>
        [.. task.Subtasks.Select((s, i) => new SubtaskTarget(
            i,
            s.Text,
            task.Subtasks.Count(o => o.Text == s.Text),
            s.Status ?? (s.IsCompleted ? "done" : "todo"),
            s.IsEffectivelyDone))];
}
