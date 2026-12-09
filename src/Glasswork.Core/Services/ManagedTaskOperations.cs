using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using Glasswork.Core.Models;

namespace Glasswork.Core.Services;

public sealed record TaskNotesUpdate(string Value, bool Append);

public sealed record ManagedTaskUpdateResult(
    ResourceMutationOutcome Mutation,
    string[] UpdatedFields);

public sealed record ManagedTaskDiscoveryEntry(string Path, GlassworkTask Task);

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

    public IReadOnlyList<ManagedTaskDiscoveryEntry> ListTasks() =>
        _vault.LoadAllForDiscovery()
            .OrderBy(entry => entry.Task.Id, StringComparer.Ordinal)
            .ThenBy(entry => entry.Path, StringComparer.Ordinal)
            .ToArray();

    public ResourceMutationOutcome CreateTask(
        string? taskId,
        string? mutationId,
        bool? ifAbsent,
        JsonElement fields)
    {
        var safeId = TaskIdPolicy.Sanitize(taskId);
        if (safeId is null || !string.Equals(safeId, taskId?.Trim(), StringComparison.Ordinal))
        {
            return new ResourceMutationOutcome(
                mutationId ?? string.Empty,
                "validation_error",
                false,
                null,
                null,
                null,
                "task_id must contain only lowercase letters, digits, and hyphens.");
        }

        return _mutations.CreateTask(mutationId, safeId, ifAbsent, fields);
    }

    public ResourceMutationOutcome UpdateTaskFields(
        string? taskId,
        string? mutationId,
        string? ifRevision,
        JsonElement fields)
    {
        var safeId = TaskIdPolicy.Sanitize(taskId);
        if (safeId is null || !string.Equals(safeId, taskId?.Trim(), StringComparison.Ordinal))
        {
            return new ResourceMutationOutcome(
                mutationId ?? string.Empty,
                "validation_error",
                false,
                ifRevision,
                null,
                null,
                "task_id must contain only lowercase letters, digits, and hyphens.");
        }

        return _mutations.TransactSingleTask(
            mutationId,
            safeId,
            ifRevision,
            fields,
            protectDone: true);
    }

    public ResourceMutationOutcome ReconcileAdoTask(
        string? taskId,
        string? mutationId,
        string? ifRevision,
        int? adoWorkItemId,
        string? authoritativeState)
    {
        var safeId = TaskIdPolicy.Sanitize(taskId);
        if (safeId is null || !string.Equals(safeId, taskId?.Trim(), StringComparison.Ordinal))
        {
            return new ResourceMutationOutcome(
                mutationId ?? string.Empty,
                "validation_error",
                false,
                ifRevision,
                null,
                null,
                "task_id must contain only lowercase letters, digits, and hyphens.");
        }

        return _mutations.ReconcileAdoTask(mutationId, safeId, ifRevision, adoWorkItemId, authoritativeState);
    }

    public ResourceMutationOutcome AddLink(
        string? taskId,
        string? linkType,
        string? value,
        string? label,
        string? mutationId,
        string? ifRevision)
    {
        var safeId = TaskIdPolicy.Sanitize(taskId);
        if (safeId is null || !string.Equals(safeId, taskId?.Trim(), StringComparison.Ordinal))
            return ValidationOutcome(mutationId, ifRevision, "task_id must contain only lowercase letters, digits, and hyphens.");
        if (string.IsNullOrWhiteSpace(linkType))
            return ValidationOutcome(mutationId, ifRevision, "link_type is required.");
        if (string.IsNullOrWhiteSpace(value))
            return ValidationOutcome(mutationId, ifRevision, "url is required.");

        var task = ReadTask(safeId);
        if (task is null)
            return new ResourceMutationOutcome(mutationId ?? string.Empty, "not_found", false, ifRevision, null, null, $"Task '{safeId}' not found.");

        var normalizedType = TaskLink.Types.Normalize(linkType.Trim().ToLowerInvariant());
        var normalizedValue = value.Trim();
        var normalizedLabel = string.IsNullOrWhiteSpace(label) ? null : label.Trim();
        var matchingLinks = task.Links
            .Where(link => string.Equals(link.Type, normalizedType, StringComparison.Ordinal))
            .ToList();

        if (normalizedType == TaskLink.Types.Ado && matchingLinks.Count > 0)
        {
            var incomingId = AdoParentIdExtractor.TryExtractId(normalizedValue);
            var existingIds = matchingLinks
                .Select(link => AdoParentIdExtractor.TryExtractId(link.Value))
                .Distinct()
                .ToArray();
            if (incomingId is null || existingIds.Length != 1 || existingIds[0] != incomingId)
                return ValidationOutcome(mutationId, ifRevision, "Task already has a different or ambiguous primary ADO identity.");
        }

        if (!task.Links.Any(link =>
                string.Equals(link.Type, normalizedType, StringComparison.Ordinal)
                && string.Equals(link.Value, normalizedValue, StringComparison.Ordinal)))
        {
            task.Links.Add(new TaskLink
            {
                Type = normalizedType,
                Value = normalizedValue,
                Label = normalizedLabel,
            });
        }

        var fields = JsonSerializer.SerializeToElement(new
        {
            links = task.Links.Select(link => new Dictionary<string, object?>
            {
                ["type"] = link.Type,
                ["value"] = link.Value,
                ["label"] = link.Label,
            }).ToArray(),
        });
        return _mutations.TransactSingleTask(mutationId, safeId, ifRevision, fields);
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

    private static ResourceMutationOutcome ValidationOutcome(string? mutationId, string? ifRevision, string message) =>
        new(mutationId ?? string.Empty, "validation_error", false, ifRevision, null, null, message);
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
