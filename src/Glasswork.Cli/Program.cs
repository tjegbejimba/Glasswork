using System.Text.Json;
using System.Text.Json.Serialization;
using Glasswork.Core.Models;
using Glasswork.Core.Queries;
using Glasswork.Core.Services;

return GlassworkCli.Run(args);

internal static class GlassworkCli
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = false,
    };

    public static int Run(string[] args)
    {
        if (args.Length == 0 || args is ["--help"] or ["-h"] or ["help"])
        {
            Console.Out.Write(HelpText);
            return 0;
        }

        if (args is ["--version"] or ["version"])
        {
            Console.Out.WriteLine(typeof(GlassworkCli).Assembly.GetName().Version?.ToString(3) ?? "unknown");
            return 0;
        }

        if (args.Length >= 1 && args[0] == "capabilities")
        {
            if (args.Length > 2 || (args.Length == 2 && args[1] != "--json"))
                return Fail("invalid_command", "Usage: glasswork capabilities [--json]", 2, args.Contains("--json"));

            var capabilities = new CapabilitiesResult(
                [
                    "task.context.read", "task.list", "task.notes.update", "task.read", "task.search",
                    "task.status.update", "subtask.create", "subtask.status.update", "vault.resolve"
                ],
                ["resource_revisions", "client_mutation_ids", "guarded_updates", "idempotent_replay", "recoverable_atomic_commit"]);
            if (args.Contains("--json"))
                WriteJson(capabilities);
            else
                Console.Out.WriteLine($"Operations: {string.Join(", ", capabilities.Operations)}\nManaged writes: {string.Join(", ", capabilities.ManagedWriteGuarantees)}");
            return 0;
        }

        if (args.Length == 2 && args[0] == "guide")
        {
            if (args[1] == "manifest")
            {
                var version = typeof(GlassworkCli).Assembly.GetName().Version?.ToString(3) ?? "unknown";
                Console.Out.WriteLine(AgentGuideCatalog.CreateManifest("glasswork-cli", version));
                return 0;
            }

            var guide = AgentGuideCatalog.Read(args[1]);
            if (guide is null)
                return Fail("invalid_input", $"Unknown guide '{args[1]}'.", 3, json: false);

            Console.Out.Write(guide);
            return 0;
        }

        if (args.Length >= 2 && args[0] == "vault" && args[1] == "resolve")
            return ResolveVault(args[2..]);

        if (args.Length >= 3 && args[0] == "task" && args[1] == "read")
            return ReadTask(args[2], args[3..]);

        if (args.Length >= 3 && args[0] == "task" && args[1] == "context")
            return ReadTaskContext(args[2], args[3..]);

        if (args.Length >= 3 && args[0] == "task" && args[1] == "notes-update")
            return UpdateTaskNotes(args[2], args[3..]);

        if (args.Length >= 2 && args[0] == "task" && args[1] == "list")
            return ListTasks(args[2..]);

        if (args.Length >= 3 && args[0] == "task" && args[1] == "search")
            return SearchTasks(args[2..]);

        if (args.Length >= 3 && args[0] == "task" && args[1] == "status-update")
            return UpdateTaskStatus(args[2], args[3..]);

        if (args.Length >= 3 && args[0] == "task" && args[1] == "subtask-add")
            return AddSubtask(args[2], args[3..]);

        if (args.Length >= 4 && args[0] == "task" && args[1] == "subtask-status")
            return UpdateSubtaskStatus(args[2], args[3], args[4..]);

        return Fail(
            "invalid_command",
            "Use 'glasswork --help' to list supported commands.",
            2,
            args.Contains("--json"));
    }

    private static int ListTasks(string[] args)
    {
        if (!TryParseArguments(args, allowAppend: false, out var options, out var error))
            return Fail("invalid_command", error!, 2, args.Contains("--json"));
        if (options.Positional.Length > 0 || HasTaskUpdateOptions(options) || options.Depth is not null)
            return Fail("invalid_command", "Unexpected argument for Task list.", 2, options.Json);

        var target = ResolveTarget(options.Vault);
        if (target.Error is not null)
            return Fail(target.Error.Code, target.Error.Message, target.Error.ExitCode, options.Json);

        try
        {
            var vault = new VaultService(target.TaskDirectory!);
            _ = new ResourceMutationService(target.TaskDirectory!, vault);
            var query = new FreshVaultTaskQuery(vault, target.VaultRoot!).Execute(new TaskQueryRequest(
                DateTimeOffset.Now,
                new ListTaskSelection(
                    Projection: new SelectedTaskFieldsProjection(new HashSet<TaskQueryField>
                    {
                        TaskQueryField.Id,
                        TaskQueryField.ResourceRevision,
                        TaskQueryField.Title,
                        TaskQueryField.Status,
                        TaskQueryField.Type,
                        TaskQueryField.ParentId,
                    }))));
            var tasks = query.Tasks
                .Select(task => new TaskListItem(
                    task.Id,
                    task.Title,
                    ToExternalStatus(task.RawStatus),
                    task.Type.ToString().ToLowerInvariant(),
                    task.ParentId,
                    task.ResourceRevision))
                .ToArray();
            if (options.Json)
                WriteJson(new TaskListResult(true, target.VaultRoot!, tasks));
            else
                foreach (var task in tasks)
                    Console.Out.WriteLine($"{task.Id} | {task.Title} [{task.Status}]");
            return 0;
        }
        catch (Exception exception)
        {
            return Fail("vault_error", exception.Message, 6, options.Json, target.VaultRoot);
        }
    }

    private static int SearchTasks(string[] args)
    {
        if (!TryParseArguments(args, allowAppend: false, out var options, out var error))
            return Fail("invalid_command", error!, 2, args.Contains("--json"));
        if (HasTaskUpdateOptions(options) || options.Depth is not null)
            return Fail("invalid_command", "Unexpected Task search option.", 2, options.Json);
        var query = string.Join(' ', options.Positional).Trim();
        if (string.IsNullOrWhiteSpace(query))
            return Fail("invalid_input", "A Task search query is required.", 3, options.Json);

        var target = ResolveTarget(options.Vault);
        if (target.Error is not null)
            return Fail(target.Error.Code, target.Error.Message, target.Error.ExitCode, options.Json);

        try
        {
            var vault = new VaultService(target.TaskDirectory!);
            _ = new ResourceMutationService(target.TaskDirectory!, vault);
            var hits = new TaskSearchService(vault).Search(query);
            var tasks = hits.Select(hit => new TaskSearchResultItem(
                hit.Id,
                hit.Title,
                hit.Status,
                hit.ParentId,
                hit.MatchedIn.ToArray(),
                hit.Snippet,
                hit.Size)).ToArray();
            if (options.Json)
                WriteJson(new TaskSearchResult(true, target.VaultRoot!, tasks));
            else
                foreach (var task in tasks)
                    Console.Out.WriteLine($"{task.Id} | {task.Title} [{task.Status}] — {task.Snippet}");
            return 0;
        }
        catch (ArgumentException exception)
        {
            return Fail("invalid_input", exception.Message, 3, options.Json, target.VaultRoot);
        }
        catch (Exception exception)
        {
            return Fail("vault_error", exception.Message, 6, options.Json, target.VaultRoot);
        }
    }

    private static int UpdateTaskStatus(string taskId, string[] args)
    {
        if (!TryParseArguments(args, allowAppend: false, out var options, out var error))
            return Fail("invalid_command", error!, 2, args.Contains("--json"));
        if (!IsValidTaskId(taskId))
            return Fail("invalid_input", "Task ID must contain only letters, digits, and hyphens.", 3, options.Json);
        if (options.Positional.Length > 0 || options.Depth is not null || options.Append || options.Blocker is not null
            || options.Value is null || string.IsNullOrWhiteSpace(options.IfRevision) || string.IsNullOrWhiteSpace(options.MutationId))
            return Fail("precondition_required", "--value, --if-revision, and --mutation-id are required.", 3, options.Json);

        var target = ResolveTarget(options.Vault);
        if (target.Error is not null)
            return Fail(target.Error.Code, target.Error.Message, target.Error.ExitCode, options.Json);

        try
        {
            var vault = new VaultService(target.TaskDirectory!);
            var operations = new ManagedTaskOperations(vault, new ResourceMutationService(target.TaskDirectory!, vault));
            var result = operations.UpdateTaskStatus(taskId, options.Value, options.MutationId, options.IfRevision);
            return WriteTaskMutationResult(taskId, result, target.VaultRoot!, options.Json);
        }
        catch (Exception exception)
        {
            return Fail("vault_error", exception.Message, 6, options.Json, target.VaultRoot);
        }
    }

    private static int AddSubtask(string taskId, string[] args)
    {
        if (!TryParseArguments(args, allowAppend: false, out var options, out var error))
            return Fail("invalid_command", error!, 2, args.Contains("--json"));
        if (!IsValidTaskId(taskId))
            return Fail("invalid_input", "Task ID must contain only letters, digits, and hyphens.", 3, options.Json);
        if (options.Positional.Length > 0 || options.Depth is not null || options.Append || options.Blocker is not null
            || options.Value is null || string.IsNullOrWhiteSpace(options.IfRevision) || string.IsNullOrWhiteSpace(options.MutationId))
            return Fail("precondition_required", "--value, --if-revision, and --mutation-id are required.", 3, options.Json);
        if (string.IsNullOrWhiteSpace(options.Value))
            return Fail("invalid_input", "Subtask title cannot be empty.", 3, options.Json);

        var target = ResolveTarget(options.Vault);
        if (target.Error is not null)
            return Fail(target.Error.Code, target.Error.Message, target.Error.ExitCode, options.Json);

        try
        {
            var vault = new VaultService(target.TaskDirectory!);
            var operations = new ManagedTaskOperations(vault, new ResourceMutationService(target.TaskDirectory!, vault));
            var result = operations.AddSubtask(taskId, options.Value, options.MutationId, options.IfRevision);
            if (result.ErrorCode is not null)
                return Fail(result.ErrorCode, result.ErrorMessage ?? result.ErrorCode, result.ErrorCode == "not_found" ? 4 : 3, options.Json, target.VaultRoot);
            return WriteTaskMutationResult(
                taskId,
                new ManagedTaskUpdateResult(result.Mutation!, result.UpdatedFields),
                target.VaultRoot!,
                options.Json);
        }
        catch (Exception exception)
        {
            return Fail("vault_error", exception.Message, 6, options.Json, target.VaultRoot);
        }
    }

    private static int UpdateSubtaskStatus(string taskId, string indexText, string[] args)
    {
        if (!TryParseArguments(args, allowAppend: false, out var options, out var error))
            return Fail("invalid_command", error!, 2, args.Contains("--json"));
        if (!IsValidTaskId(taskId))
            return Fail("invalid_input", "Task ID must contain only letters, digits, and hyphens.", 3, options.Json);
        if (!int.TryParse(indexText, out var index) || index < 0)
            return Fail("invalid_input", "Subtask index must be a non-negative integer.", 3, options.Json);
        if (options.Positional.Length > 0 || options.Depth is not null || options.Append
            || options.Value is null || string.IsNullOrWhiteSpace(options.IfRevision) || string.IsNullOrWhiteSpace(options.MutationId))
            return Fail("precondition_required", "--value, --if-revision, and --mutation-id are required.", 3, options.Json);

        var target = ResolveTarget(options.Vault);
        if (target.Error is not null)
            return Fail(target.Error.Code, target.Error.Message, target.Error.ExitCode, options.Json);

        try
        {
            var vault = new VaultService(target.TaskDirectory!);
            var operations = new ManagedTaskOperations(vault, new ResourceMutationService(target.TaskDirectory!, vault));
            var result = operations.UpdateSubtask(
                taskId,
                index,
                new ManagedSubtaskUpdate(
                    HasStatus: true,
                    Status: options.Value,
                    HasBlocker: options.Blocker is not null,
                    Blocker: options.Blocker),
                options.MutationId,
                options.IfRevision);
            if (result.ErrorCode is not null)
                return Fail(result.ErrorCode, result.ErrorMessage ?? result.ErrorCode, result.ErrorCode == "not_found" ? 4 : 3, options.Json, target.VaultRoot);
            return WriteTaskMutationResult(
                taskId,
                new ManagedTaskUpdateResult(result.Mutation!, result.UpdatedFields),
                target.VaultRoot!,
                options.Json);
        }
        catch (Exception exception)
        {
            return Fail("vault_error", exception.Message, 6, options.Json, target.VaultRoot);
        }
    }

    private static int WriteTaskMutationResult(
        string taskId,
        ManagedTaskUpdateResult result,
        string vaultRoot,
        bool json)
    {
        var mutation = result.Mutation;
        var mutationResult = new MutationResult(
            mutation.MutationId,
            mutation.Outcome,
            mutation.Replayed,
            mutation.ExpectedRevision,
            mutation.CurrentRevision,
            result.UpdatedFields);
        if (mutation.Outcome is "applied" or "no_op")
        {
            if (json)
                WriteJson(new TaskOperationResult(true, vaultRoot, taskId, mutationResult, null));
            else
                Console.Out.WriteLine($"Task '{taskId}' update {mutation.Outcome}.");
            return 0;
        }

        var code = MutationErrorCode(mutation.Outcome);
        var exitCode = mutation.Outcome switch
        {
            "conflict" or "mutation_id_reused" => 5,
            "not_found" => 4,
            _ => 3,
        };
        var message = mutation.Error ?? $"Managed Task update was rejected: {mutation.Outcome}.";
        if (json)
            WriteJson(new TaskOperationResult(false, vaultRoot, taskId, mutationResult, new CliError(code, message)));
        else
            Console.Error.WriteLine($"{code}: {message}");
        return exitCode;
    }

    private static string ToExternalStatus(string status) =>
        status == GlassworkTask.Statuses.InProgress ? "doing" : status;

    private static int ResolveVault(string[] args)
    {
        if (!TryParseArguments(args, allowAppend: false, out var options, out var error))
            return Fail("invalid_command", error!, 2, args.Contains("--json"));
        if (options.Positional.Length > 0 || HasNotesUpdateOptions(options))
            return Fail("invalid_command", "Unexpected argument for Vault discovery.", 2, options.Json);

        var target = ResolveTarget(options.Vault);
        if (target.Error is not null)
            return Fail(target.Error.Code, target.Error.Message, target.Error.ExitCode, options.Json);

        if (options.Json)
        {
            WriteJson(new VaultResult(true, target.VaultRoot!));
        }
        else
        {
            Console.Out.WriteLine($"Vault: {target.VaultRoot}");
        }

        return 0;
    }

    private static int ReadTask(string taskId, string[] args)
    {
        if (!TryParseArguments(args, allowAppend: false, out var options, out var error))
            return Fail("invalid_command", error!, 2, args.Contains("--json"));
        if (options.Positional.Length > 0 || HasNotesUpdateOptions(options))
            return Fail("invalid_command", "Unexpected argument for Task read.", 2, options.Json);
        if (!IsValidTaskId(taskId))
            return Fail("invalid_input", "Task ID must contain only letters, digits, and hyphens.", 3, options.Json);

        var target = ResolveTarget(options.Vault);
        if (target.Error is not null)
            return Fail(target.Error.Code, target.Error.Message, target.Error.ExitCode, options.Json);

        try
        {
            var vault = new VaultService(target.TaskDirectory!);
            var operations = new ManagedTaskOperations(vault, new ResourceMutationService(target.TaskDirectory!, vault));
            var task = operations.ReadTask(taskId);
            if (task is null)
                return Fail("not_found", $"Task '{taskId}' was not found.", 4, options.Json, target.VaultRoot);

            var result = new TaskReadResult(true, target.VaultRoot!, ToTaskResult(task));
            if (options.Json)
                WriteJson(result);
            else
                Console.Out.WriteLine($"{task.Title} ({task.Id}) [{task.Status}]");
            return 0;
        }
        catch (Exception exception)
        {
            return Fail("vault_error", exception.Message, 6, options.Json, target.VaultRoot);
        }
    }

    private static int ReadTaskContext(string taskId, string[] args)
    {
        if (!TryParseArguments(args, allowAppend: false, out var options, out var error))
            return Fail("invalid_command", error!, 2, args.Contains("--json"));
        if (options.Positional.Length > 0 || HasTaskUpdateOptions(options))
            return Fail("invalid_command", "Unexpected argument for Task context.", 2, options.Json);
        if (!IsValidTaskId(taskId))
            return Fail("invalid_input", "Task ID must contain only letters, digits, and hyphens.", 3, options.Json);
        if (options.Depth is not null && !int.TryParse(options.Depth, out _))
            return Fail("invalid_command", "--depth must be an integer.", 2, options.Json);

        var target = ResolveTarget(options.Vault);
        if (target.Error is not null)
            return Fail(target.Error.Code, target.Error.Message, target.Error.ExitCode, options.Json);

        try
        {
            var vault = new VaultService(target.TaskDirectory!);
            var operations = new ManagedTaskOperations(
                vault,
                new ResourceMutationService(target.TaskDirectory!, vault),
                target.VaultRoot);
            var context = operations.LoadContext(taskId, options.Depth is null ? 1 : int.Parse(options.Depth));
            if (context is null)
                return Fail("not_found", $"Task '{taskId}' was not found.", 4, options.Json, target.VaultRoot);

            var result = new TaskContextResult(
                true,
                target.VaultRoot!,
                ToTaskResult(context.Task),
                context.Artifacts.Select(ToContextArtifactResult).ToArray(),
                context.Subtasks.Select(ToContextNodeResult).ToArray(),
                context.Backlinks);
            if (options.Json)
                WriteJson(result);
            else
                Console.Out.WriteLine($"{context.Task.Title} ({context.Task.Id}) [{context.Task.Status}]");
            return 0;
        }
        catch (Exception exception)
        {
            return Fail("vault_error", exception.Message, 6, options.Json, target.VaultRoot);
        }
    }

    private static int UpdateTaskNotes(string taskId, string[] args)
    {
        if (!TryParseArguments(args, allowAppend: true, out var options, out var error))
            return Fail("invalid_command", error!, 2, args.Contains("--json"));
        if (!IsValidTaskId(taskId))
            return Fail("invalid_input", "Task ID must contain only letters, digits, and hyphens.", 3, options.Json);
        if (options.Positional.Length > 0)
            return Fail("invalid_command", "Unexpected positional argument.", 2, options.Json);
        if (options.Value is null || string.IsNullOrWhiteSpace(options.IfRevision) || string.IsNullOrWhiteSpace(options.MutationId))
            return Fail("precondition_required", "--value, --if-revision, and --mutation-id are required.", 3, options.Json);

        var target = ResolveTarget(options.Vault);
        if (target.Error is not null)
            return Fail(target.Error.Code, target.Error.Message, target.Error.ExitCode, options.Json);

        try
        {
            var vault = new VaultService(target.TaskDirectory!);
            var operations = new ManagedTaskOperations(vault, new ResourceMutationService(target.TaskDirectory!, vault));
            var task = operations.ReadTask(taskId);
            if (task is null)
                return Fail("not_found", $"Task '{taskId}' was not found.", 4, options.Json, target.VaultRoot);

            var result = operations.UpdateTask(
                task,
                options.MutationId,
                options.IfRevision,
                new TaskNotesUpdate(options.Value, options.Append),
                Array.Empty<string>());

            var mutation = result.Mutation;
            var mutationResult = new MutationResult(
                mutation.MutationId,
                mutation.Outcome,
                mutation.Replayed,
                mutation.ExpectedRevision,
                mutation.CurrentRevision,
                result.UpdatedFields);
            if (mutation.Outcome is "applied" or "no_op")
            {
                if (options.Json)
                    WriteJson(new TaskNotesUpdateResult(true, target.VaultRoot!, mutationResult, null));
                else
                    Console.Out.WriteLine($"Notes {mutation.Outcome} for Task '{taskId}'.");
                return 0;
            }

            var code = MutationErrorCode(mutation.Outcome);
            var exitCode = mutation.Outcome switch
            {
                "conflict" or "mutation_id_reused" => 5,
                "not_found" => 4,
                _ => 3,
            };
            var message = mutation.Error ?? $"Managed Notes update was rejected: {mutation.Outcome}.";
            if (options.Json)
                WriteJson(new TaskNotesUpdateResult(false, target.VaultRoot!, mutationResult, new CliError(code, message)));
            else
                Console.Error.WriteLine($"{code}: {message}");
            return exitCode;
        }
        catch (Exception exception)
        {
            return Fail("vault_error", exception.Message, 6, options.Json, target.VaultRoot);
        }
    }

    private static ResolvedTarget ResolveTarget(string? explicitVault)
    {
        string? root;
        string diagnostic;
        if (explicitVault is not null)
        {
            if (string.IsNullOrWhiteSpace(explicitVault))
                return ResolvedTarget.Failed("invalid_vault", "--vault must name an existing Vault root.", 6);

            try
            {
                root = Path.GetFullPath(explicitVault);
            }
            catch (Exception exception) when (exception is ArgumentException or IOException or NotSupportedException)
            {
                return ResolvedTarget.Failed("invalid_vault", $"Invalid Vault path: {exception.Message}", 6);
            }

            var segments = new DirectoryInfo(root);
            if (segments.Name.Equals("todo", StringComparison.OrdinalIgnoreCase)
                && segments.Parent?.Name.Equals("wiki", StringComparison.OrdinalIgnoreCase) == true)
                return ResolvedTarget.Failed("invalid_vault", "--vault must name the Vault root, not its Task directory.", 6);

            if (!Directory.Exists(root) || !Directory.Exists(Path.Combine(root, "wiki", "todo")))
                return ResolvedTarget.Failed("invalid_vault", $"Vault root '{root}' must contain an existing wiki/todo directory.", 6);
        }
        else
        {
            root = VaultDiscovery.TryDiscover(out diagnostic);
            if (root is null)
                return ResolvedTarget.Failed("vault_not_configured", diagnostic, 6);
        }

        var paths = VaultPathResolver.Resolve(root);
        if (!Directory.Exists(paths.TaskDirectory))
            return ResolvedTarget.Failed("invalid_vault", $"Task directory '{paths.TaskDirectory}' does not exist.", 6);

        return new ResolvedTarget(Path.GetFullPath(paths.VaultRoot), Path.GetFullPath(paths.TaskDirectory), null);
    }

    private static bool TryParseArguments(
        string[] args,
        bool allowAppend,
        out ParsedOptions options,
        out string? error)
    {
        string? vault = null;
        string? value = null;
        string? revision = null;
        string? mutationId = null;
        string? depth = null;
        string? blocker = null;
        var json = false;
        var append = false;
        var seenOptions = new HashSet<string>(StringComparer.Ordinal);
        var positional = new List<string>();
        for (var index = 0; index < args.Length; index++)
        {
            var argument = args[index];
            if (argument.StartsWith("--", StringComparison.Ordinal) && !seenOptions.Add(argument))
            {
                options = default!;
                error = $"Option '{argument}' may only be supplied once.";
                return false;
            }

            if (argument == "--json")
            {
                json = true;
            }
            else if (argument == "--append" && allowAppend)
            {
                append = true;
            }
            else if (argument is "--vault" or "--value" or "--if-revision" or "--mutation-id" or "--blocker")
            {
                if (++index >= args.Length || args[index].StartsWith("--", StringComparison.Ordinal))
                {
                    options = default!;
                    error = $"Option '{argument}' requires a value.";
                    return false;
                }

                var optionValue = args[index];
                switch (argument)
                {
                    case "--vault":
                        vault = optionValue;
                        break;
                    case "--value":
                        value = optionValue;
                        break;
                    case "--if-revision":
                        revision = optionValue;
                        break;
                    case "--mutation-id":
                        mutationId = optionValue;
                        break;
                    case "--blocker":
                        blocker = optionValue;
                        break;
                }
            }
            else if (argument == "--depth")
            {
                if (++index >= args.Length || args[index].StartsWith("--", StringComparison.Ordinal))
                {
                    options = default!;
                    error = "Option '--depth' requires a value.";
                    return false;
                }

                depth = args[index];
            }
            else if (argument.StartsWith("--", StringComparison.Ordinal))
            {
                options = default!;
                error = $"Unknown option '{argument}'.";
                return false;
            }
            else
            {
                positional.Add(argument);
            }
        }

        options = new ParsedOptions(vault, value, revision, mutationId, depth, blocker, json, append, positional.ToArray());
        error = null;
        return true;
    }

    private static bool HasNotesUpdateOptions(ParsedOptions options) =>
        options.Value is not null
        || options.IfRevision is not null
        || options.MutationId is not null
        || options.Append
        || options.Blocker is not null
        || options.Depth is not null;

    private static bool HasTaskUpdateOptions(ParsedOptions options) =>
        options.Value is not null
        || options.IfRevision is not null
        || options.MutationId is not null
        || options.Append
        || options.Blocker is not null;

    private static bool IsValidTaskId(string taskId) =>
        !string.IsNullOrWhiteSpace(taskId)
        && taskId.All(character => char.IsAsciiLetterOrDigit(character) || character == '-')
        && char.IsAsciiLetterOrDigit(taskId[0]);

    private static string MutationErrorCode(string outcome) => outcome switch
    {
        "conflict" => "conflict",
        "mutation_id_reused" => "mutation_id_reused",
        "precondition_required" => "precondition_required",
        "not_found" => "not_found",
        _ => "mutation_rejected",
    };

    private static TaskResult ToTaskResult(GlassworkTask task) =>
        new(
            task.Id,
            task.Title,
            task.Status,
            task.Priority,
            task.Type,
            task.Size,
            task.Parent,
            task.Created,
            task.CompletedAt,
            task.CancelledAt,
            task.CancellationReason,
            task.BlockedReason,
            task.BlockedAt,
            task.BlockedFromStatus,
            task.Due,
            task.Start,
            task.MyDay,
            task.DeferUntil,
            task.Links,
            task.BlockedBy.ToArray(),
            task.Description,
            task.Notes,
            task.ContextLinks.ToArray(),
            task.Tags.ToArray(),
            task.Subtasks.Select(subtask => new SubtaskResult(
                subtask.Text,
                subtask.IsCompleted,
                subtask.Status ?? (subtask.IsCompleted ? "done" : "todo"),
                subtask.Notes,
                subtask.Size,
                subtask.Metadata)).ToArray(),
            task.RelatedLinks,
            task.ResourceRevision);

    private static TaskContextNodeResult ToContextNodeResult(ManagedTaskContextNode node) =>
        new(
            ToTaskResult(node.Task),
            node.Artifacts.Select(ToContextArtifactResult).ToArray(),
            node.Subtasks.Select(ToContextNodeResult).ToArray());

    private static ContextArtifactResult ToContextArtifactResult(ManagedTaskArtifact artifact) =>
        new(
            artifact.Filename,
            artifact.Path,
            artifact.Content,
            artifact.Kind,
            artifact.Size,
            artifact.Mtime,
            artifact.Inline,
            artifact.Reason,
            artifact.ResourceRevision);

    private static int Fail(string code, string message, int exitCode, bool json, string? vault = null)
    {
        if (json)
            WriteJson(new ErrorResult(false, new CliError(code, message), vault));
        else
            Console.Error.WriteLine($"{code}: {message}");
        return exitCode;
    }

    private static void WriteJson<T>(T value) =>
        Console.Out.WriteLine(JsonSerializer.Serialize(value, JsonOptions));

    private const string HelpText = """
        Glasswork CLI

        Usage:
          glasswork --help
          glasswork --version
          glasswork capabilities [--json]
          glasswork guide <manifest|bootstrap|task-read-update|task-start-resume>
          glasswork vault resolve [--vault <vault-root>] [--json]
          glasswork task list [--vault <vault-root>] [--json]
          glasswork task search <query> [--vault <vault-root>] [--json]
          glasswork task read <task-id> [--vault <vault-root>] [--json]
          glasswork task context <task-id> [--depth <0-3>] [--vault <vault-root>] [--json]
          glasswork task notes-update <task-id> --value <text> --if-revision <revision> --mutation-id <id> [--append] [--vault <vault-root>] [--json]
          glasswork task status-update <task-id> --value <todo|in-progress> --if-revision <revision> --mutation-id <id> [--vault <vault-root>] [--json]
          glasswork task subtask-add <task-id> --value <title> --if-revision <revision> --mutation-id <id> [--vault <vault-root>] [--json]
          glasswork task subtask-status <task-id> <index> --value <todo|in_progress|blocked|done|dropped> [--blocker <reason>] --if-revision <revision> --mutation-id <id> [--vault <vault-root>] [--json]
        """;

    private sealed record CapabilitiesResult(
        [property: JsonPropertyName("operations")] string[] Operations,
        [property: JsonPropertyName("managedWriteGuarantees")] string[] ManagedWriteGuarantees);
    private sealed record VaultResult(bool Ok, string Vault);
    private sealed record TaskReadResult(bool Ok, string Vault, TaskResult Task);
    private sealed record TaskListResult(bool Ok, string Vault, TaskListItem[] Tasks);
    private sealed record TaskListItem(
        string Id,
        string Title,
        string Status,
        string Type,
        string? ParentId,
        string? ResourceRevision);
    private sealed record TaskSearchResult(bool Ok, string Vault, TaskSearchResultItem[] Tasks);
    private sealed record TaskSearchResultItem(
        string Id,
        string Title,
        string Status,
        string? ParentId,
        string[] MatchedIn,
        string Snippet,
        string? Size);
    private sealed record TaskContextResult(
        bool Ok,
        string Vault,
        TaskResult Task,
        ContextArtifactResult[] Artifacts,
        TaskContextNodeResult[] Subtasks,
        IReadOnlyList<ManagedTaskBacklink> Backlinks);
    private sealed record TaskContextNodeResult(
        TaskResult Task,
        ContextArtifactResult[] Artifacts,
        TaskContextNodeResult[] Subtasks);
    private sealed record ContextArtifactResult(
        string Filename,
        string Path,
        string? Content,
        string Kind,
        long Size,
        string Mtime,
        bool Inline,
        string? Reason,
        string ResourceRevision);
    private sealed record TaskNotesUpdateResult(
        bool Ok,
        string Vault,
        MutationResult Mutation,
        CliError? Error);
    private sealed record TaskOperationResult(
        bool Ok,
        string Vault,
        string TaskId,
        MutationResult Mutation,
        CliError? Error);
    private sealed record MutationResult(
        string MutationId,
        string Outcome,
        bool Replayed,
        string? ExpectedRevision,
        string? CurrentRevision,
        string[] UpdatedFields);
    private sealed record TaskResult(
        string Id,
        string Title,
        string Status,
        string Priority,
        string Type,
        string? Size,
        string? ParentTaskId,
        DateTime Created,
        DateTime? CompletedAt,
        DateTimeOffset? CancelledAt,
        string? CancellationReason,
        string? BlockedReason,
        DateTimeOffset? BlockedAt,
        string? BlockedFromStatus,
        DateTime? Due,
        DateTime? Start,
        DateTime? MyDay,
        DateTime? DeferUntil,
        object Links,
        string[] BlockedBy,
        string Description,
        string Notes,
        string[] ContextLinks,
        string[] Tags,
        SubtaskResult[] Subtasks,
        object RelatedLinks,
        string? ResourceRevision);
    private sealed record SubtaskResult(
        string Text,
        bool IsCompleted,
        string? Status,
        string Notes,
        string? Size,
        object Metadata);
    private sealed record ErrorResult(
        bool Ok,
        CliError Error,
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Vault = null);
    private sealed record CliError(string Code, string Message);
    private sealed record ParsedOptions(
        string? Vault,
        string? Value,
        string? IfRevision,
        string? MutationId,
        string? Depth,
        string? Blocker,
        bool Json,
        bool Append,
        string[] Positional);
    private sealed record ResolvedTarget(string? VaultRoot, string? TaskDirectory, TargetError? Error)
    {
        public static ResolvedTarget Failed(string code, string message, int exitCode) =>
            new(null, null, new TargetError(code, message, exitCode));
    }
    private sealed record TargetError(string Code, string Message, int ExitCode);
}
