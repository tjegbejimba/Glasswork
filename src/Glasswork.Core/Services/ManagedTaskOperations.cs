using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using Glasswork.Core.Models;

namespace Glasswork.Core.Services;

public sealed record TaskNotesUpdate(string Value, bool Append);

public sealed record ManagedTaskUpdateResult(
    ResourceMutationOutcome Mutation,
    string[] UpdatedFields);

public sealed class ManagedTaskOperations
{
    private static readonly string[] UpdatedFieldOrder =
    [
        "title", "status", "blocked_reason", "blocked_at", "blocked_from_status", "description", "notes",
        "priority", "type", "size", "parent_task_id", "ado_link", "ado_title", "due_date", "scheduled"
    ];

    private readonly VaultService _vault;
    private readonly ResourceMutationService _mutations;

    public ManagedTaskOperations(VaultService vault, ResourceMutationService mutations)
    {
        _vault = vault ?? throw new ArgumentNullException(nameof(vault));
        _mutations = mutations ?? throw new ArgumentNullException(nameof(mutations));
    }

    public GlassworkTask? ReadTask(string? taskId)
    {
        var safeId = TaskIdPolicy.Sanitize(taskId);
        return safeId is null ? null : _vault.Load(safeId);
    }

    public ManagedTaskUpdateResult UpdateTask(
        GlassworkTask task,
        string? mutationId,
        string? ifRevision,
        TaskNotesUpdate? notesUpdate,
        IEnumerable<string> updatedFields)
    {
        ArgumentNullException.ThrowIfNull(task);
        ArgumentNullException.ThrowIfNull(updatedFields);

        if (string.IsNullOrWhiteSpace(mutationId) || string.IsNullOrWhiteSpace(ifRevision))
        {
            return new ManagedTaskUpdateResult(
                new ResourceMutationOutcome(
                    mutationId ?? string.Empty,
                    "precondition_required",
                    false,
                    ifRevision,
                    null,
                    null,
                    "mutation_id and if_revision are required."),
                []);
        }

        var safeId = TaskIdPolicy.Sanitize(task.Id);
        if (safeId is null)
        {
            return new ManagedTaskUpdateResult(
                new ResourceMutationOutcome(
                    mutationId,
                    "not_found",
                    false,
                    ifRevision,
                    null,
                    null,
                    $"Task '{task.Id}' not found."),
                []);
        }

        var changedFields = updatedFields.ToList();
        var mutationFields = TaskMutationFields.Create(task);
        if (notesUpdate is not null)
        {
            var updatedNotes = TaskNotesUpdatePolicy.Apply(task.Notes, notesUpdate);
            if (!string.Equals(task.Notes, updatedNotes, StringComparison.Ordinal))
                changedFields.Add("notes");

            mutationFields["notes"] = notesUpdate.Append
                ? new Dictionary<string, object?>
                {
                    ["append"] = notesUpdate.Value,
                    ["append_style"] = "paragraph",
                }
                : updatedNotes;
        }

        var mutation = _mutations.TransactSingleTask(
            mutationId,
            safeId,
            ifRevision,
            JsonSerializer.SerializeToElement(mutationFields));

        return new ManagedTaskUpdateResult(mutation, OrderUpdatedFields(changedFields));
    }

    public ManagedTaskUpdateResult SetMyDay(
        GlassworkTask task,
        string? mutationId,
        string? ifRevision,
        DateTime? myDay)
    {
        ArgumentNullException.ThrowIfNull(task);

        if (string.IsNullOrWhiteSpace(mutationId) || string.IsNullOrWhiteSpace(ifRevision))
        {
            return new ManagedTaskUpdateResult(
                new ResourceMutationOutcome(
                    mutationId ?? string.Empty,
                    "precondition_required",
                    false,
                    ifRevision,
                    null,
                    null,
                    "mutation_id and if_revision are required."),
                []);
        }

        var safeId = TaskIdPolicy.Sanitize(task.Id);
        if (safeId is null)
        {
            return new ManagedTaskUpdateResult(
                new ResourceMutationOutcome(
                    mutationId,
                    "not_found",
                    false,
                    ifRevision,
                    null,
                    null,
                    $"Task '{task.Id}' not found."),
                []);
        }

        var mutation = _mutations.TransactSingleTask(
            mutationId,
            safeId,
            ifRevision,
            JsonSerializer.SerializeToElement(new Dictionary<string, object?>
            {
                ["scheduled"] = myDay?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            }));

        string[] updatedFields = task.MyDay?.Date == myDay?.Date
            ? []
            : ["scheduled"];
        return new ManagedTaskUpdateResult(mutation, updatedFields);
    }

    private static string[] OrderUpdatedFields(IEnumerable<string> updatedFields) =>
        updatedFields
            .Distinct(StringComparer.Ordinal)
            .OrderBy(field =>
            {
                var index = Array.IndexOf(UpdatedFieldOrder, field);
                return index >= 0 ? index : int.MaxValue;
            })
            .ThenBy(field => field, StringComparer.Ordinal)
            .ToArray();
}

public static class TaskIdPolicy
{
    public static string? Sanitize(string? taskId)
    {
        if (string.IsNullOrWhiteSpace(taskId))
            return null;

        var sanitized = Regex.Replace(taskId.Trim().ToLowerInvariant(), @"[^a-z0-9\-]", "");
        return string.IsNullOrEmpty(sanitized) ? null : sanitized;
    }
}

public static class TaskMutationFields
{
    public static Dictionary<string, object?> Create(GlassworkTask task)
    {
        ArgumentNullException.ThrowIfNull(task);

        var fields = new Dictionary<string, object?>
        {
            ["title"] = task.Title,
            ["status"] = task.Status,
            ["priority"] = task.Priority,
            ["type"] = task.Type,
            ["size"] = task.Size,
            ["parent_task_id"] = task.Parent,
            ["description"] = task.Description,
            ["notes"] = task.Notes,
            ["due_date"] = task.Due?.ToString("yyyy-MM-dd"),
            ["scheduled"] = task.MyDay?.ToString("yyyy-MM-dd"),
            ["ado_link"] = task.AdoLink,
            ["ado_title"] = task.AdoTitle,
            ["tags"] = task.Tags,
            ["blocked_by"] = task.BlockedBy,
            ["links"] = task.Links.Select(link => new Dictionary<string, object?>
            {
                ["type"] = link.Type,
                ["value"] = link.Value,
                ["label"] = link.Label
            }).ToArray(),
            ["subtasks"] = task.Subtasks.Select(subtask => new Dictionary<string, object?>
            {
                ["text"] = subtask.Text,
                ["is_completed"] = subtask.IsCompleted,
                ["status"] = subtask.Status,
                ["notes"] = subtask.Notes,
                ["size"] = subtask.Size,
                ["metadata"] = subtask.Metadata
            }).ToArray(),
        };

        if (task.IsBlocked)
        {
            fields["blocked_reason"] = task.BlockedReason;
            fields["blocked_from_status"] = task.BlockedFromStatus;
        }

        return fields;
    }
}

internal static class TaskNotesUpdatePolicy
{
    public static string Apply(string existing, TaskNotesUpdate update)
    {
        if (!update.Append)
            return update.Value;

        var trimmed = existing.TrimEnd();
        return trimmed.Length == 0 ? update.Value : trimmed + "\n\n" + update.Value;
    }
}
