using System.Diagnostics;
using System.Text.Json;
using System.Text;
using System.Text.RegularExpressions;
using System.Globalization;
using Glasswork.Core.Models;

namespace Glasswork.Core.Services;

public sealed record TaskNotesUpdate(string Value, bool Append);

public sealed record ManagedTaskContext(
    GlassworkTask Task,
    IReadOnlyList<ManagedTaskArtifact> Artifacts,
    IReadOnlyList<ManagedTaskContextNode> Subtasks,
    IReadOnlyList<ManagedTaskBacklink> Backlinks);

public sealed record ManagedTaskContextNode(
    GlassworkTask Task,
    IReadOnlyList<ManagedTaskArtifact> Artifacts,
    IReadOnlyList<ManagedTaskContextNode> Subtasks);

public sealed record ManagedTaskArtifact(
    string Filename,
    string Path,
    string? Content,
    string Kind,
    long Size,
    string Mtime,
    bool Inline,
    string? Reason,
    string ResourceRevision);

public sealed record ManagedTaskBacklink(
    string SourcePath,
    string SourceTitle,
    string PageType);

public sealed record ManagedTaskUpdateResult(
    ResourceMutationOutcome Mutation,
    string[] UpdatedFields);

public sealed record ManagedArtifactReadResult(
    string? ErrorCode,
    string? ErrorMessage,
    string? Content,
    string? Path,
    string? ResourceRevision);

public sealed record ManagedArtifactWriteResult(
    string? ErrorCode,
    string? ErrorMessage,
    string? Path,
    string? Kind,
    long? Size,
    bool? Inline,
    string? Reason,
    ResourceMutationOutcome? Mutation);

public sealed record ManagedTaskCompletionResult(
    ResourceMutationOutcome Mutation,
    string? Path);

public sealed record ManagedSubtaskUpdate(
    bool HasStatus = false,
    string? Status = null,
    bool HasTitle = false,
    string? Title = null,
    bool HasNotes = false,
    string? Notes = null,
    bool HasSize = false,
    string? Size = null,
    bool HasBlocker = false,
    string? Blocker = null);

public sealed record ManagedSubtaskWriteResult(
    string? ErrorCode,
    string? ErrorMessage,
    ResourceMutationOutcome? Mutation,
    GlassworkTask? Task,
    int? SubtaskIndex,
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
    private readonly string _vaultRoot;

    public ManagedTaskOperations(VaultService vault, ResourceMutationService mutations, string? vaultRoot = null)
    {
        _vault = vault ?? throw new ArgumentNullException(nameof(vault));
        _mutations = mutations ?? throw new ArgumentNullException(nameof(mutations));
        _vaultRoot = Path.GetFullPath(vaultRoot ?? VaultPathResolver.Resolve(vault.VaultPath).VaultRoot);
    }

    public GlassworkTask? ReadTask(string? taskId)
    {
        var safeId = TaskIdPolicy.Sanitize(taskId);
        return safeId is null ? null : _vault.Load(safeId) ?? _vault.LoadArchivedTask(safeId);
    }

    public ManagedTaskContext? LoadContext(string? taskId, int depth = 1)
        => LoadContext(taskId, depth, null);

    public ManagedTaskContext? LoadContext(
        string? taskId,
        int depth,
        Action<string, long>? recordPhase)
    {
        var safeId = TaskIdPolicy.Sanitize(taskId);
        if (safeId is null)
            return null;

        var taskTimer = Stopwatch.StartNew();
        var allTasks = _vault.LoadAll();
        recordPhase?.Invoke("load_task", taskTimer.ElapsedMilliseconds);
        var rootTask = allTasks.FirstOrDefault(task => string.Equals(task.Id, safeId, StringComparison.Ordinal));
        rootTask ??= _vault.LoadArchivedTask(safeId);
        if (rootTask is null)
            return null;

        var artifactsTimer = Stopwatch.StartNew();
        var artifacts = LoadContextArtifacts(safeId);
        recordPhase?.Invoke("load_artifacts", artifactsTimer.ElapsedMilliseconds);

        var subtasksTimer = Stopwatch.StartNew();
        var byParent = allTasks
            .Where(task => !string.IsNullOrEmpty(task.Parent))
            .GroupBy(task => task.Parent!, StringComparer.Ordinal)
            .ToDictionary(group => group.Key, group => group.ToList(), StringComparer.Ordinal);
        var visited = new HashSet<string>(StringComparer.Ordinal) { safeId };
        var subtasks = BuildContextSubtasks(safeId, Math.Clamp(depth, 0, 3), byParent, visited);
        recordPhase?.Invoke("load_subtasks", subtasksTimer.ElapsedMilliseconds);

        var backlinksTimer = Stopwatch.StartNew();
        var backlinkIndex = new BacklinkIndex();
        backlinkIndex.Build(_vaultRoot);
        var backlinks = backlinkIndex.GetBacklinks(safeId)
            .Select(backlink => new ManagedTaskBacklink(
                ToVaultRelative(backlink.LinkingPagePath),
                backlink.LinkingPageTitle,
                backlink.PageType.ToString().ToLowerInvariant()))
            .ToArray();
        recordPhase?.Invoke("load_backlinks", backlinksTimer.ElapsedMilliseconds);

        return new ManagedTaskContext(rootTask, artifacts, subtasks, backlinks);
    }

    public IReadOnlyList<ManagedTaskDiscoveryEntry> ListTasks() =>
        _vault.LoadAllForDiscovery()
            .OrderBy(entry => entry.Task.Id, StringComparer.Ordinal)
            .ThenBy(entry => entry.Path, StringComparer.Ordinal)
            .ToArray();

    public ManagedArtifactReadResult ReadArtifact(string? taskId, string? filename)
    {
        var safeId = TaskIdPolicy.Sanitize(taskId);
        if (safeId is null || !string.Equals(safeId, taskId?.Trim(), StringComparison.Ordinal))
            return ArtifactReadError("not_found", $"Task '{taskId}' not found.");
        if (_vault.Load(safeId) is null)
            return ArtifactReadError("not_found", $"Task '{safeId}' not found.");
        if (string.IsNullOrWhiteSpace(filename))
            return ArtifactReadError("invalid_filename", "filename is required.");
        if (filename.Contains('/') || filename.Contains('\\'))
            return ArtifactReadError("path_traversal", $"Filename '{filename}' is not allowed. Use a simple filename without path separators or '..'.");

        var path = ResolveArtifactPath(safeId, filename);
        if (path is null)
            return ArtifactReadError("path_traversal", $"Filename '{filename}' is not allowed. Use a simple filename without path separators or '..'.");

        if (!File.Exists(path) || !ArtifactCommitPolicy.IsCommitted(path))
            return ArtifactReadError("not_found", $"Artifact '{filename}' not found for task '{safeId}'.");

        var bytes = _mutations.ReadTaskOwnedFile(path);
        if (bytes is null || !ArtifactCommitPolicy.IsCommitted(path))
            return ArtifactReadError("not_found", $"Artifact '{filename}' not found for task '{safeId}'.");

        return new ManagedArtifactReadResult(
            null,
            null,
            Encoding.UTF8.GetString(bytes),
            $"{safeId}.artifacts/{Path.GetFileName(path)}",
            ResourceMutationService.Revision(bytes));
    }

    public ManagedArtifactWriteResult AddArtifact(
        string? taskId,
        string? filename,
        string? content,
        string? mutationId,
        bool? ifAbsent,
        string? ifRevision,
        string? mode = null)
    {
        var safeId = TaskIdPolicy.Sanitize(taskId);
        if (safeId is null || !string.Equals(safeId, taskId?.Trim(), StringComparison.Ordinal))
            return ArtifactWriteError("not_found", $"Task '{taskId}' not found.");
        if (_vault.Load(safeId) is null)
            return ArtifactWriteError("not_found", $"Task '{safeId}' not found.");
        if (string.IsNullOrWhiteSpace(filename))
            return ArtifactWriteError("invalid_filename", "filename is required.");
        if (filename.Contains('/') || filename.Contains('\\'))
            return ArtifactWriteError("path_traversal", $"Filename '{filename}' is not allowed. Use a simple filename without path separators or '..'.");
        if (content is null)
            return ArtifactWriteError("invalid_content", "content is required.");

        var effectiveMode = mode?.Trim().ToLowerInvariant() ?? "create";
        if (effectiveMode is not ("create" or "overwrite"))
            return ArtifactWriteError("invalid_mode", $"Invalid mode '{mode}'. Valid values: create, overwrite.");

        var path = ResolveArtifactPath(safeId, filename);
        if (path is null)
            return ArtifactWriteError("path_traversal", $"Filename '{filename}' is not allowed. Use a simple filename without path separators or '..'.");

        var kind = ArtifactKindResolver.Resolve(path);
        if (kind is ArtifactKind.Image or ArtifactKind.Other)
            return ArtifactWriteError("invalid_filename",
                $"Filename '{filename}' has a binary extension. Use add_artifact only for text files. Binary artifacts are not created through this operation.");

        if (string.IsNullOrWhiteSpace(mutationId)
            || (effectiveMode == "create" && (ifAbsent != true || ifRevision is not null))
            || (effectiveMode == "overwrite"
                && !((ifAbsent == true && string.IsNullOrWhiteSpace(ifRevision))
                     || (ifAbsent is null && !string.IsNullOrWhiteSpace(ifRevision)))))
        {
            return new ManagedArtifactWriteResult(
                "precondition_required",
                "mutation_id and exactly one applicable artifact precondition are required: if_absent: true for creation or if_revision for overwrite.",
                null,
                null,
                null,
                null,
                null,
                null);
        }

        var mutation = _mutations.CommitTaskOwnedFileConditional(
            path,
            Encoding.UTF8.GetBytes(content),
            overwrite: effectiveMode == "overwrite",
            mutationId,
            ifRevision,
            ifAbsent);
        if (mutation.Error is not null || mutation.Outcome is not ("applied" or "no_op"))
            return new ManagedArtifactWriteResult(null, null, null, null, null, null, null, mutation);
        if (mutation.Replayed)
            return new ManagedArtifactWriteResult(null, null, null, null, null, null, null, mutation);

        var size = new FileInfo(path).Length;
        var inline = kind is ArtifactKind.Markdown or ArtifactKind.Text
            && size <= ArtifactCaps.InlineTextBytes;
        var reason = inline
            ? null
            : size > ArtifactCaps.InlineTextBytes
                ? "over_cap"
                : kind is ArtifactKind.Html or ArtifactKind.Image or ArtifactKind.Other
                    ? "binary"
                    : null;

        return new ManagedArtifactWriteResult(
            null,
            null,
            $"{safeId}.artifacts/{Path.GetFileName(path)}",
            kind.ToString(),
            size,
            inline,
            reason,
            mutation);
    }

    public ManagedTaskCompletionResult CompleteTask(
        string? taskId,
        string? mutationId,
        string? ifRevision)
    {
        var safeId = TaskIdPolicy.Sanitize(taskId);
        if (safeId is null || !string.Equals(safeId, taskId?.Trim(), StringComparison.Ordinal))
            return new ManagedTaskCompletionResult(
                RejectedTaskUpdate(mutationId, ifRevision, "validation_error", "task_id must contain only lowercase letters, digits, and hyphens.").Mutation,
                null);
        if (string.IsNullOrWhiteSpace(mutationId) || string.IsNullOrWhiteSpace(ifRevision))
            return new ManagedTaskCompletionResult(
                RejectedTaskUpdate(mutationId, ifRevision, "precondition_required", "mutation_id and if_revision are required.").Mutation,
                null);

        var locations = _vault.LoadAllForDiscovery()
            .Where(entry => string.Equals(entry.Task.Id, safeId, StringComparison.Ordinal))
            .Select(entry => entry.Path)
            .Distinct(StringComparer.Ordinal)
            .ToArray();
        if (locations.Length == 0 || _vault.Load(safeId) is null)
        {
            return new ManagedTaskCompletionResult(
                RejectedTaskUpdate(mutationId, ifRevision, "not_found", $"Task '{safeId}' not found.").Mutation,
                null);
        }
        if (locations.Length > 1)
        {
            return new ManagedTaskCompletionResult(
                RejectedTaskUpdate(mutationId, ifRevision, "validation_error", $"Task '{safeId}' has more than one Vault location.").Mutation,
                null);
        }

        var fields = JsonSerializer.SerializeToElement(new Dictionary<string, string>
        {
            ["status"] = GlassworkTask.Statuses.Done,
        });
        var mutation = _mutations.TransactSingleTask(
            mutationId,
            safeId,
            ifRevision,
            fields,
            protectDone: true);
        return new ManagedTaskCompletionResult(mutation, NormalizeOutputPath(locations[0]));
    }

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

    public ManagedTaskUpdateResult UpdateTaskStatus(
        string? taskId,
        string? status,
        string? mutationId,
        string? ifRevision)
    {
        if (string.IsNullOrWhiteSpace(mutationId) || string.IsNullOrWhiteSpace(ifRevision))
            return RejectedTaskUpdate(mutationId, ifRevision, "precondition_required", "mutation_id and if_revision are required.");

        var safeId = TaskIdPolicy.Sanitize(taskId);
        if (safeId is null)
            return RejectedTaskUpdate(mutationId, ifRevision, "not_found", $"Task '{taskId}' not found.");

        var task = _vault.Load(safeId);
        if (task is null)
            return RejectedTaskUpdate(mutationId, ifRevision, "not_found", $"Task '{taskId}' not found.");
        if (task.IsCancelled)
            return RejectedTaskUpdate(
                mutationId,
                ifRevision,
                "validation_error",
                "Cancelled tasks must be restored before they can be changed.");
        if (task.IsBlocked && task.NeedsBlockerDetails)
            return RejectedTaskUpdate(
                mutationId,
                ifRevision,
                "validation_error",
                "Blocked task needs blocker details before it can be changed.");

        var normalizedStatus = status?.Trim().ToLowerInvariant() switch
        {
            "todo" => GlassworkTask.Statuses.Todo,
            "doing" or GlassworkTask.Statuses.InProgress => GlassworkTask.Statuses.InProgress,
            _ => null,
        };
        if (normalizedStatus is null)
            return RejectedTaskUpdate(
                mutationId,
                ifRevision,
                "validation_error",
                "status must be todo, doing, or in-progress.");

        var updatedFields = task.Status == normalizedStatus
            ? []
            : task.IsBlocked
                ? new[] { "status", "blocked_reason", "blocked_at", "blocked_from_status" }
                : new[] { "status" };
        var fields = JsonSerializer.SerializeToElement(new Dictionary<string, string>
        {
            ["status"] = normalizedStatus,
        });
        var mutation = _mutations.TransactSingleTask(mutationId, safeId, ifRevision, fields);
        return new ManagedTaskUpdateResult(mutation, OrderUpdatedFields(updatedFields));
    }

    public ManagedSubtaskWriteResult AddSubtask(
        string? taskId,
        string? title,
        string? mutationId,
        string? ifRevision,
        string? size = null)
    {
        if (string.IsNullOrWhiteSpace(mutationId) || string.IsNullOrWhiteSpace(ifRevision))
            return RejectedSubtaskWrite("precondition_required", "mutation_id and if_revision are required.");
        if (string.IsNullOrWhiteSpace(title))
            return RejectedSubtaskWrite("invalid_title", "Subtask title cannot be empty.");
        if (ValidateSize(size) is { } sizeError)
            return MutationValidation(mutationId, ifRevision, sizeError);

        var safeId = TaskIdPolicy.Sanitize(taskId);
        if (safeId is null)
            return RejectedSubtaskWrite("not_found", $"Task '{taskId}' not found.");

        var task = _vault.Load(safeId);
        if (task is null)
            return RejectedSubtaskWrite("not_found", $"Task '{taskId}' not found.");

        var mutation = _mutations.AppendSubtask(
            mutationId,
            safeId,
            ifRevision,
            title,
            size);
        return new ManagedSubtaskWriteResult(
            null,
            null,
            mutation,
            _vault.Load(safeId),
            null,
            []);
    }

    public ManagedSubtaskWriteResult UpdateSubtask(
        string? taskId,
        int subtaskIndex,
        ManagedSubtaskUpdate update,
        string? mutationId,
        string? ifRevision)
    {
        ArgumentNullException.ThrowIfNull(update);
        if (string.IsNullOrWhiteSpace(mutationId) || string.IsNullOrWhiteSpace(ifRevision))
            return RejectedSubtaskWrite("precondition_required", "mutation_id and if_revision are required.");

        var safeId = TaskIdPolicy.Sanitize(taskId);
        if (safeId is null)
            return RejectedSubtaskWrite("not_found", $"Task '{taskId}' not found.");

        var task = _vault.Load(safeId);
        if (task is null)
            return RejectedSubtaskWrite("not_found", $"Task '{taskId}' not found.");
        if (subtaskIndex < 0 || subtaskIndex >= task.Subtasks.Count)
            return RejectedSubtaskWrite(
                "index_out_of_range",
                $"Subtask index {subtaskIndex} out of range. Task has {task.Subtasks.Count} subtasks.");
        if (update.HasSize && ValidateSize(update.Size) is { } sizeError)
            return MutationValidation(mutationId, ifRevision, sizeError);

        var subtask = task.Subtasks[subtaskIndex];
        var updatedFields = new List<string>();
        if (update.HasStatus)
        {
            var validStatuses = new[] { "todo", "in_progress", "blocked", "done", "dropped" };
            if (update.Status is not null && !validStatuses.Contains(update.Status, StringComparer.Ordinal))
                return RejectedSubtaskWrite(
                    "invalid_status",
                    $"Invalid status '{update.Status}'. Must be one of: {string.Join(", ", validStatuses)}.");

            if (!EqualityComparer<string?>.Default.Equals(subtask.Status, update.Status))
                updatedFields.Add("status");
        }
        var resultingStatus = update.HasStatus ? update.Status : subtask.Status;
        var blocker = update.HasBlocker
            ? update.Blocker?.Trim()
            : subtask.Metadata.GetValueOrDefault("blocker");
        if ((update.HasStatus || update.HasBlocker)
            && resultingStatus == "blocked"
            && string.IsNullOrWhiteSpace(blocker))
            return RejectedSubtaskWrite("invalid_blocker", "A blocker reason is required when a Subtask is blocked.");
        if (update.HasBlocker && resultingStatus != "blocked")
            return RejectedSubtaskWrite("invalid_blocker", "A blocker reason can only be set on a blocked Subtask.");
        if (update.HasBlocker
            && !string.Equals(subtask.Metadata.GetValueOrDefault("blocker"), update.Blocker, StringComparison.Ordinal))
            updatedFields.Add("blocker");
        if (subtask.Status == "blocked" && resultingStatus != "blocked" && subtask.Metadata.ContainsKey("blocker"))
            updatedFields.Add("blocker");

        if (update.HasTitle)
        {
            if (!string.Equals(subtask.Text, update.Title ?? string.Empty, StringComparison.Ordinal))
                updatedFields.Add("title");
        }
        if (update.HasNotes)
        {
            if (!string.Equals(subtask.Notes, update.Notes ?? string.Empty, StringComparison.Ordinal))
                updatedFields.Add("notes");
        }
        if (update.HasSize)
        {
            if (!string.Equals(subtask.Size, SizeBuckets.NormalizeRaw(update.Size), StringComparison.Ordinal))
                updatedFields.Add("size");
        }

        var mutation = _mutations.UpdateSubtask(
            mutationId,
            safeId,
            ifRevision,
            subtaskIndex,
            update);
        return new ManagedSubtaskWriteResult(
            null,
            null,
            mutation,
            _vault.Load(safeId),
            subtaskIndex,
            updatedFields.ToArray());
    }

    private static ManagedSubtaskWriteResult RejectedSubtaskWrite(string code, string message) =>
        new(code, message, null, null, null, []);

    private static ManagedTaskUpdateResult RejectedTaskUpdate(
        string? mutationId,
        string? ifRevision,
        string outcome,
        string message) =>
        new(
            new ResourceMutationOutcome(
                mutationId ?? string.Empty,
                outcome,
                false,
                ifRevision,
                null,
                null,
                message),
            []);

    private static ManagedSubtaskWriteResult MutationValidation(
        string mutationId,
        string ifRevision,
        string message) =>
        new(
            null,
            null,
            new ResourceMutationOutcome(mutationId, "validation_error", false, ifRevision, null, null, message),
            null,
            null,
            []);

    private static string? ValidateSize(string? size) =>
        string.IsNullOrWhiteSpace(size) || SizeBuckets.TryParse(size, out _)
            ? null
            : "size must be quick, short, focus, deep, break_down, or null.";

    private string? ResolveArtifactPath(string taskId, string filename)
    {
        var artifactDirectory = Path.Combine(_vault.VaultPath, taskId + ".artifacts");
        var resolved = Path.GetFullPath(Path.Combine(artifactDirectory, filename));
        var prefix = Path.GetFullPath(artifactDirectory)
            .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
            + Path.DirectorySeparatorChar;
        var comparison = OperatingSystem.IsWindows()
            ? StringComparison.OrdinalIgnoreCase
            : StringComparison.Ordinal;
        return resolved.StartsWith(prefix, comparison) ? resolved : null;
    }

    private static ManagedArtifactReadResult ArtifactReadError(string code, string message) =>
        new(code, message, null, null, null);

    private static ManagedArtifactWriteResult ArtifactWriteError(string code, string message) =>
        new(code, message, null, null, null, null, null, null);

    private IReadOnlyList<ManagedTaskContextNode> BuildContextSubtasks(
        string parentId,
        int remainingDepth,
        IReadOnlyDictionary<string, List<GlassworkTask>> byParent,
        ISet<string> visited)
    {
        if (remainingDepth <= 0 || !byParent.TryGetValue(parentId, out var children))
            return Array.Empty<ManagedTaskContextNode>();

        var result = new List<ManagedTaskContextNode>(children.Count);
        foreach (var child in children.OrderBy(task => task.Created).ThenBy(task => task.Id, StringComparer.Ordinal))
        {
            if (!visited.Add(child.Id))
                continue;

            result.Add(new ManagedTaskContextNode(
                child,
                LoadContextArtifacts(child.Id),
                BuildContextSubtasks(child.Id, remainingDepth - 1, byParent, visited)));
        }

        return result;
    }

    private IReadOnlyList<ManagedTaskArtifact> LoadContextArtifacts(string taskId)
    {
        var artifactDirectory = Path.Combine(_vault.VaultPath, taskId + ".artifacts");
        if (!Directory.Exists(artifactDirectory))
            return Array.Empty<ManagedTaskArtifact>();

        var artifacts = new List<ManagedTaskArtifact>();
        foreach (var filePath in Directory.EnumerateFiles(artifactDirectory, "*", SearchOption.TopDirectoryOnly))
        {
            if (!ArtifactCommitPolicy.IsCommitted(filePath))
                continue;

            var filename = Path.GetFileName(filePath);
            var kind = ArtifactKindResolver.Resolve(filePath);
            var fileInfo = new FileInfo(filePath);
            var bytes = File.ReadAllBytes(filePath);
            var size = bytes.LongLength;
            string? content = null;
            string? reason = null;
            var inline = false;

            if ((kind == ArtifactKind.Markdown || kind == ArtifactKind.Text) && size <= ArtifactCaps.InlineTextBytes)
            {
                try
                {
                    content = System.Text.Encoding.UTF8.GetString(bytes);
                    inline = true;
                }
                catch
                {
                    reason = "read_error";
                }
            }
            else if (size > ArtifactCaps.InlineTextBytes)
            {
                reason = "over_cap";
            }
            else if (kind is ArtifactKind.Html or ArtifactKind.Image or ArtifactKind.Other)
            {
                reason = "binary";
            }

            artifacts.Add(new ManagedTaskArtifact(
                filename,
                NormalizeOutputPath($"{taskId}.artifacts/{filename}"),
                content,
                kind.ToString(),
                size,
                fileInfo.LastWriteTimeUtc.ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture),
                inline,
                reason,
                ResourceMutationService.Revision(bytes)));
        }

        return artifacts
            .OrderBy(artifact => artifact.Filename, StringComparer.OrdinalIgnoreCase)
            .ToArray();
    }

    private string ToVaultRelative(string path)
    {
        try
        {
            return NormalizeOutputPath(Path.GetRelativePath(_vaultRoot, path));
        }
        catch
        {
            return NormalizeOutputPath(path);
        }
    }

    private static string NormalizeOutputPath(string path) =>
        path.Replace(Path.DirectorySeparatorChar, '/').Replace(Path.AltDirectorySeparatorChar, '/');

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
