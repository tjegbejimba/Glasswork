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
                    "backlog.list",
                    "my-day.list",
                    "overdue.list",
                    "task.query",
                    "task.list",
                    "task.read",
                    "task.create",
                    "task.link.add",
                    "task.ado.reconcile",
                    "task.search",
                    "task.my-day.set",
                    "task.my-day.toggle",
                    "task.update",
                    "task.notes.update",
                    "task.context.read",
                    "task.status.update",
                    "task.complete",
                    "artifact.read",
                    "artifact.create",
                    "subtask.create",
                    "subtask.status.update",
                    "vault.resolve",
                ],
                [
                    "resource_revisions",
                    "client_mutation_ids",
                    "creation_if_absent",
                    "guarded_updates",
                    "idempotent_replay",
                    "recoverable_atomic_commit",
                    "vault_containment",
                    "self_write_tracking",
                    "authoritative_ado_reconciliation",
                ]);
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

        if (args.Length >= 2 && args[0] == "backlog" && args[1] == "list")
            return ListPlanningTasks(args[2..], myDay: false);

        if (args.Length >= 2 && args[0] == "my-day" && args[1] == "list")
            return ListPlanningTasks(args[2..], myDay: true);

        if (args.Length >= 2 && args[0] == "overdue" && args[1] == "list")
            return ListOverdueTasks(args[2..]);

        if (args.Length >= 3 && args[0] == "task" && args[1] == "read")
            return ReadTask(args[2], args[3..]);

        if (args.Length >= 3 && args[0] == "task" && args[1] == "context")
            return ReadTaskContext(args[2], args[3..]);

        if (args.Length >= 2 && args[0] == "task" && args[1] == "list")
            return ListTasks(args[2..]);

        if (args.Length >= 3 && args[0] == "task" && args[1] == "create")
            return CreateTask(args[2], args[3..]);

        if (args.Length >= 3 && args[0] == "task" && args[1] == "update")
            return UpdateTask(args[2], args[3..]);

        if (args.Length >= 3 && args[0] == "task" && args[1] == "link-add")
            return AddTaskLink(args[2], args[3..]);

        if (args.Length >= 3 && args[0] == "task" && args[1] == "reconcile-ado")
            return ReconcileAdoTask(args[2], args[3..]);

        if (args.Length >= 3 && args[0] == "task" && args[1] == "search")
            return SearchTasks(args[2], args[3..]);

        if (args.Length >= 2 && args[0] == "task" && args[1] == "query")
            return QueryTasks(args[2..]);

        if (args.Length >= 3 && args[0] == "task" && args[1] == "notes-update")
            return UpdateTaskNotes(args[2], args[3..]);

        if (args.Length >= 3 && args[0] == "task" && args[1] == "status-update")
            return UpdateTaskStatus(args[2], args[3..]);

        if (args.Length >= 3 && args[0] == "task" && args[1] == "complete")
            return CompleteTask(args[2], args[3..]);

        if (args.Length >= 3 && args[0] == "task" && args[1] == "subtask-add")
            return AddSubtask(args[2], args[3..]);

        if (args.Length >= 4 && args[0] == "task" && args[1] == "subtask-status")
            return UpdateSubtaskStatus(args[2], args[3], args[4..]);

        if (args.Length >= 3 && args[0] == "task" && args[1] == "my-day-set")
            return SetTaskMyDay(args[2], args[3..], toggle: false);

        if (args.Length >= 3 && args[0] == "task" && args[1] == "my-day-toggle")
            return SetTaskMyDay(args[2], args[3..], toggle: true);

        if (args.Length >= 4 && args[0] == "artifact" && args[1] == "get")
            return ReadArtifact(args[2], args[3], args[4..]);

        if (args.Length >= 4 && args[0] == "artifact" && args[1] == "add")
            return AddArtifact(args[2], args[3], args[4..]);

        return Fail(
            "invalid_command",
            "Use 'glasswork --help' to list supported commands.",
            2,
            args.Contains("--json"));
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

    private static int CompleteTask(string taskId, string[] args)
    {
        if (!TryParseArguments(args, allowAppend: false, out var options, out var error))
            return Fail("invalid_command", error!, 2, args.Contains("--json"));
        if (!IsValidTaskId(taskId))
            return Fail("invalid_input", "Task ID must contain only letters, digits, and hyphens.", 3, options.Json);
        if (options.Positional.Length > 0
            || options.Value is not null
            || options.FieldsJson is not null
            || options.Mode is not null
            || options.Append
            || options.IfAbsent
            || options.IfRevision is null
            || options.MutationId is null)
            return Fail("precondition_required", "--if-revision and --mutation-id are required.", 3, options.Json);

        var target = ResolveTarget(options.Vault);
        if (target.Error is not null)
            return Fail(target.Error.Code, target.Error.Message, target.Error.ExitCode, options.Json);

        try
        {
            var vault = new VaultService(target.TaskDirectory!);
            var operations = new ManagedTaskOperations(vault, new ResourceMutationService(target.TaskDirectory!, vault));
            var completion = operations.CompleteTask(taskId, options.MutationId, options.IfRevision);
            var mutation = completion.Mutation;
            var path = completion.Path;
            var task = mutation.Outcome is "applied" or "no_op" or "conflict"
                ? operations.ReadTask(taskId)
                : null;
            var errorResult = mutation.Outcome is "applied" or "no_op"
                ? null
                : new CliError(MutationErrorCode(mutation.Outcome), mutation.Error ?? $"Task completion was rejected: {mutation.Outcome}.");
            var result = new TaskCompletionResult(
                errorResult is null,
                target.VaultRoot!,
                taskId,
                path,
                task is null ? null : ToTaskResult(task, path),
                ToMutationResult(mutation, ["status"]),
                errorResult);

            if (options.Json)
                WriteJson(result);
            else if (errorResult is null)
                Console.Out.WriteLine($"Task '{taskId}' marked done at '{path}'.");
            else
                Console.Error.WriteLine($"{errorResult.Code}: {errorResult.Message}");

            return errorResult is null
                ? 0
                : mutation.Outcome switch
                {
                    "conflict" or "mutation_id_reused" => 5,
                    "not_found" => 4,
                    _ => 3,
                };
        }
        catch (Exception exception)
        {
            return Fail("vault_error", exception.Message, 6, options.Json, target.VaultRoot);
        }
    }

    private static int ReadArtifact(string taskId, string filename, string[] args)
    {
        if (!TryParseArguments(args, allowAppend: false, out var options, out var error))
            return Fail("invalid_command", error!, 2, args.Contains("--json"));
        if (!IsValidTaskId(taskId))
            return Fail("invalid_input", "Task ID must contain only letters, digits, and hyphens.", 3, options.Json);
        if (options.Positional.Length > 0 || HasUnsupportedTaskOptions(options, allowDepth: false))
            return Fail("invalid_command", "Artifact read accepts only --vault and --json.", 2, options.Json);

        var target = ResolveTarget(options.Vault);
        if (target.Error is not null)
            return Fail(target.Error.Code, target.Error.Message, target.Error.ExitCode, options.Json);

        try
        {
            var vault = new VaultService(target.TaskDirectory!);
            var operations = new ManagedTaskOperations(vault, new ResourceMutationService(target.TaskDirectory!, vault));
            var artifact = operations.ReadArtifact(taskId, filename);
            var result = new ArtifactReadResult(
                artifact.ErrorCode is null,
                target.VaultRoot!,
                artifact.Path,
                artifact.Content,
                artifact.ResourceRevision,
                artifact.ErrorCode is null ? null : new CliError(artifact.ErrorCode, artifact.ErrorMessage ?? artifact.ErrorCode));
            if (options.Json)
                WriteJson(result);
            else if (artifact.ErrorCode is null)
                Console.Out.WriteLine(artifact.Content);
            else
                Console.Error.WriteLine($"{artifact.ErrorCode}: {artifact.ErrorMessage}");
            return artifact.ErrorCode switch
            {
                null => 0,
                "not_found" => 4,
                _ => 3,
            };
        }
        catch (Exception exception)
        {
            return Fail("vault_error", exception.Message, 6, options.Json, target.VaultRoot);
        }
    }

    private static int AddArtifact(string taskId, string filename, string[] args)
    {
        if (!TryParseArguments(args, allowAppend: false, out var options, out var error, allowIfAbsent: true))
            return Fail("invalid_command", error!, 2, args.Contains("--json"));
        if (!IsValidTaskId(taskId))
            return Fail("invalid_input", "Task ID must contain only letters, digits, and hyphens.", 3, options.Json);
        if (options.Positional.Length > 0
            || options.Value is null
            || options.FieldsJson is not null
            || options.LinkType is not null
            || options.LinkValue is not null
            || options.Label is not null
            || options.IfRevision is null && options.Mode == "overwrite" && !options.IfAbsent
            || string.IsNullOrWhiteSpace(options.MutationId))
            return Fail("precondition_required", "--value, --mutation-id, and the applicable artifact precondition are required.", 3, options.Json);

        var target = ResolveTarget(options.Vault);
        if (target.Error is not null)
            return Fail(target.Error.Code, target.Error.Message, target.Error.ExitCode, options.Json);

        try
        {
            var vault = new VaultService(target.TaskDirectory!);
            var operations = new ManagedTaskOperations(vault, new ResourceMutationService(target.TaskDirectory!, vault));
            var artifact = operations.AddArtifact(
                taskId,
                filename,
                options.Value,
                options.MutationId,
                options.IfAbsent ? true : null,
                options.IfRevision,
                options.Mode);
            var mutation = artifact.Mutation;
            var mutationResult = mutation is null ? null : ToMutationResult(mutation, Array.Empty<string>());
            var errorResult = artifact.ErrorCode is not null
                ? new CliError(artifact.ErrorCode, artifact.ErrorMessage ?? artifact.ErrorCode)
                : mutation is not null && mutation.Outcome is not ("applied" or "no_op")
                    ? new CliError(MutationErrorCode(mutation.Outcome), mutation.Error ?? $"Artifact write was rejected: {mutation.Outcome}.")
                    : null;
            var result = new ArtifactWriteResult(
                errorResult is null,
                target.VaultRoot!,
                artifact.Path,
                artifact.Kind,
                artifact.Size,
                artifact.Inline,
                artifact.Reason,
                mutationResult,
                errorResult);
            if (options.Json)
                WriteJson(result);
            else if (errorResult is null)
                Console.Out.WriteLine($"Artifact '{artifact.Path}' {mutation!.Outcome}.");
            else
                Console.Error.WriteLine($"{errorResult.Code}: {errorResult.Message}");

            return errorResult is null
                ? 0
                : mutation?.Outcome switch
                {
                    "conflict" or "mutation_id_reused" => 5,
                    "not_found" => 4,
                    _ => 3,
                };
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
        if (options.Positional.Length > 0
            || HasNotesUpdateOptions(options)
            || HasMyDayOptions(options)
            || options.Limit is not null
            || options.MyDayOnly)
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
        if (options.Positional.Length > 0
            || HasNotesUpdateOptions(options)
            || HasMyDayOptions(options)
            || options.Limit is not null
            || options.MyDayOnly)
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
        if (options.Positional.Length > 0 || HasUnsupportedTaskOptions(options, allowDepth: true))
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

    private static int ListTasks(string[] args)
    {
        if (!TryParseArguments(args, allowAppend: false, out var options, out var error))
            return Fail("invalid_command", error!, 2, args.Contains("--json"));
        if (options.Positional.Length > 0 || HasNotesUpdateOptions(options))
            return Fail("invalid_command", "Unexpected argument for Task discovery.", 2, options.Json);

        var target = ResolveTarget(options.Vault);
        if (target.Error is not null)
            return Fail(target.Error.Code, target.Error.Message, target.Error.ExitCode, options.Json);

        try
        {
            var vault = new VaultService(target.TaskDirectory!);
            var operations = new ManagedTaskOperations(vault, new ResourceMutationService(target.TaskDirectory!, vault));
            var tasks = operations.ListTasks()
                .Select(entry => ToTaskResult(entry.Task, $"wiki/todo/{entry.Path}"))
                .ToArray();
            if (options.Json)
                WriteJson(new TaskListResult(true, target.VaultRoot!, tasks));
            else
                foreach (var task in tasks)
                    Console.Out.WriteLine($"{task.Id}\t{task.Status}\t{task.Title}");
            return 0;
        }
        catch (Exception exception)
        {
            return Fail("vault_error", exception.Message, 6, options.Json, target.VaultRoot);
        }
    }

    private static int CreateTask(string taskId, string[] args)
    {
        if (!TryParseArguments(args, allowAppend: false, out var options, out var error, allowIfAbsent: true))
            return Fail("invalid_command", error!, 2, args.Contains("--json"));
        if (options.Positional.Length > 0)
            return Fail("invalid_command", "Unexpected positional argument.", 2, options.Json);
        if (!IsValidTaskId(taskId))
            return Fail("invalid_input", "Task ID must contain only lowercase letters, digits, and hyphens.", 3, options.Json);
        if (string.IsNullOrWhiteSpace(options.FieldsJson)
            || !options.IfAbsent
            || string.IsNullOrWhiteSpace(options.MutationId))
            return Fail("precondition_required", "--fields-json, --if-absent, and --mutation-id are required.", 3, options.Json);

        JsonDocument fieldsDocument;
        try
        {
            fieldsDocument = JsonDocument.Parse(options.FieldsJson);
        }
        catch (JsonException exception)
        {
            return Fail("invalid_input", $"--fields-json must be valid JSON: {exception.Message}", 3, options.Json);
        }

        using (fieldsDocument)
        {
            if (fieldsDocument.RootElement.ValueKind != JsonValueKind.Object)
                return Fail("invalid_input", "--fields-json must contain a JSON object.", 3, options.Json);

            var target = ResolveTarget(options.Vault);
            if (target.Error is not null)
                return Fail(target.Error.Code, target.Error.Message, target.Error.ExitCode, options.Json);

            try
            {
                var vault = new VaultService(target.TaskDirectory!);
                var operations = new ManagedTaskOperations(vault, new ResourceMutationService(target.TaskDirectory!, vault));
                var mutation = operations.CreateTask(taskId, options.MutationId, options.IfAbsent, fieldsDocument.RootElement);
                var mutationResult = ToMutationResult(mutation, fieldsDocument.RootElement.EnumerateObject().Select(property => property.Name));
                var errorResult = mutation.Outcome is "applied" or "no_op"
                    ? null
                    : new CliError(MutationErrorCode(mutation.Outcome), mutation.Error ?? $"Task creation was rejected: {mutation.Outcome}.");
                var task = mutation.Outcome is "applied" or "no_op" or "conflict"
                    ? operations.ReadTask(taskId)
                    : null;
                var result = new TaskCreateResult(
                    errorResult is null,
                    target.VaultRoot!,
                    taskId,
                    task is null ? null : ToTaskResult(task),
                    mutationResult,
                    errorResult);

                if (errorResult is null)
                {
                    if (options.Json)
                        WriteJson(result);
                    else
                        Console.Out.WriteLine($"Task '{taskId}' {mutation.Outcome}.");
                    return 0;
                }

                if (options.Json)
                    WriteJson(result);
                else
                    Console.Error.WriteLine($"{errorResult.Code}: {errorResult.Message}");
                return mutation.Outcome switch
                {
                    "conflict" or "mutation_id_reused" => 5,
                    "not_found" => 4,
                    _ => 3,
                };
            }
            catch (Exception exception)
            {
                return Fail("vault_error", exception.Message, 6, options.Json, target.VaultRoot);
            }
        }
    }

    private static int UpdateTask(string taskId, string[] args)
    {
        if (!TryParseArguments(args, allowAppend: false, out var options, out var error))
            return Fail("invalid_command", error!, 2, args.Contains("--json"));
        if (options.Positional.Length > 0 || options.Value is not null || options.Append || options.IfAbsent)
            return Fail("invalid_command", "Unexpected argument for Task update.", 2, options.Json);
        if (!IsValidTaskId(taskId))
            return Fail("invalid_input", "Task ID must contain only letters, digits, and hyphens.", 3, options.Json);
        if (string.IsNullOrWhiteSpace(options.FieldsJson)
            || string.IsNullOrWhiteSpace(options.IfRevision)
            || string.IsNullOrWhiteSpace(options.MutationId))
            return Fail("precondition_required", "--fields-json, --if-revision, and --mutation-id are required.", 3, options.Json);

        JsonDocument fieldsDocument;
        try
        {
            fieldsDocument = JsonDocument.Parse(options.FieldsJson);
        }
        catch (JsonException exception)
        {
            return Fail("invalid_input", $"--fields-json must be valid JSON: {exception.Message}", 3, options.Json);
        }

        using (fieldsDocument)
        {
            if (fieldsDocument.RootElement.ValueKind != JsonValueKind.Object)
                return Fail("invalid_input", "--fields-json must contain a JSON object.", 3, options.Json);
            var unsupported = fieldsDocument.RootElement.EnumerateObject()
                .FirstOrDefault(property => !AllowedImportUpdateFields.Contains(property.Name));
            if (fieldsDocument.RootElement.EnumerateObject().Any(property => !AllowedImportUpdateFields.Contains(property.Name)))
                return Fail("invalid_input", $"Field '{unsupported.Name}' is not supported by the sprint-import update operation.", 3, options.Json);

            if (fieldsDocument.RootElement.TryGetProperty("status", out var statusProperty)
                && (statusProperty.ValueKind != JsonValueKind.String
                    || statusProperty.GetString() is not ("todo" or "doing" or "in-progress" or "done")))
                return Fail("invalid_input", "status must be todo, doing, in-progress, or done.", 3, options.Json);

            var target = ResolveTarget(options.Vault);
            if (target.Error is not null)
                return Fail(target.Error.Code, target.Error.Message, target.Error.ExitCode, options.Json);

            try
            {
                var vault = new VaultService(target.TaskDirectory!);
                var operations = new ManagedTaskOperations(vault, new ResourceMutationService(target.TaskDirectory!, vault));
                var mutation = operations.UpdateTaskFields(
                    taskId,
                    options.MutationId,
                    options.IfRevision,
                    fieldsDocument.RootElement);
                var mutationResult = ToMutationResult(mutation, fieldsDocument.RootElement.EnumerateObject().Select(property => property.Name));
                var errorResult = mutation.Outcome is "applied" or "no_op"
                    ? null
                    : new CliError(MutationErrorCode(mutation.Outcome), mutation.Error ?? $"Task update was rejected: {mutation.Outcome}.");
                var task = mutation.Outcome is "applied" or "no_op" or "conflict"
                    ? operations.ReadTask(taskId)
                    : null;
                var result = new TaskUpdateResult(
                    errorResult is null,
                    target.VaultRoot!,
                    taskId,
                    task is null ? null : ToTaskResult(task),
                    mutationResult,
                    errorResult);

                if (errorResult is null)
                {
                    if (options.Json)
                        WriteJson(result);
                    else
                        Console.Out.WriteLine($"Task '{taskId}' {mutation.Outcome}.");
                    return 0;
                }

                if (options.Json)
                    WriteJson(result);
                else
                    Console.Error.WriteLine($"{errorResult.Code}: {errorResult.Message}");
                return mutation.Outcome switch
                {
                    "conflict" or "mutation_id_reused" => 5,
                    "not_found" => 4,
                    _ => 3,
                };
            }
            catch (Exception exception)
            {
                return Fail("vault_error", exception.Message, 6, options.Json, target.VaultRoot);
            }
        }
    }

    private static int AddTaskLink(string taskId, string[] args)
    {
        if (!TryParseArguments(args, allowAppend: false, out var options, out var error))
            return Fail("invalid_command", error!, 2, args.Contains("--json"));
        if (options.Positional.Length > 0
            || options.Value is not null
            || options.FieldsJson is not null
            || options.IfAbsent
            || options.LinkType is null
            || options.LinkValue is null
            || string.IsNullOrWhiteSpace(options.IfRevision)
            || string.IsNullOrWhiteSpace(options.MutationId))
            return Fail("precondition_required", "--link-type, --link-value, --if-revision, and --mutation-id are required.", 3, options.Json);
        if (!IsValidTaskId(taskId))
            return Fail("invalid_input", "Task ID must contain only letters, digits, and hyphens.", 3, options.Json);

        var target = ResolveTarget(options.Vault);
        if (target.Error is not null)
            return Fail(target.Error.Code, target.Error.Message, target.Error.ExitCode, options.Json);

        try
        {
            var vault = new VaultService(target.TaskDirectory!);
            var operations = new ManagedTaskOperations(vault, new ResourceMutationService(target.TaskDirectory!, vault));
            var mutation = operations.AddLink(
                taskId,
                options.LinkType,
                options.LinkValue,
                options.Label,
                options.MutationId,
                options.IfRevision);
            var mutationResult = ToMutationResult(mutation, ["links"]);
            var errorResult = mutation.Outcome is "applied" or "no_op"
                ? null
                : new CliError(MutationErrorCode(mutation.Outcome), mutation.Error ?? $"Task Link update was rejected: {mutation.Outcome}.");
            var task = mutation.Outcome is "applied" or "no_op" or "conflict"
                ? operations.ReadTask(taskId)
                : null;
            var result = new TaskUpdateResult(
                errorResult is null,
                target.VaultRoot!,
                taskId,
                task is null ? null : ToTaskResult(task),
                mutationResult,
                errorResult);

            if (options.Json)
                WriteJson(result);
            else if (errorResult is null)
                Console.Out.WriteLine($"Link {mutation.Outcome} for Task '{taskId}'.");
            else
                Console.Error.WriteLine($"{errorResult.Code}: {errorResult.Message}");

            return errorResult is null ? 0 : mutation.Outcome switch
            {
                "conflict" or "mutation_id_reused" => 5,
                "not_found" => 4,
                _ => 3,
            };
        }
        catch (Exception exception)
        {
            return Fail("vault_error", exception.Message, 6, options.Json, target.VaultRoot);
        }
    }

    private static int ReconcileAdoTask(string taskId, string[] args)
    {
        if (!TryParseArguments(args, allowAppend: false, out var options, out var error))
            return Fail("invalid_command", error!, 2, args.Contains("--json"));
        if (options.Positional.Length > 0
            || options.Value is not null
            || options.FieldsJson is not null
            || options.IfAbsent
            || options.AdoWorkItemId is null
            || options.State is null
            || string.IsNullOrWhiteSpace(options.IfRevision)
            || string.IsNullOrWhiteSpace(options.MutationId))
            return Fail("precondition_required", "--ado-work-item-id, --state, --if-revision, and --mutation-id are required.", 3, options.Json);
        if (!IsValidTaskId(taskId))
            return Fail("invalid_input", "Task ID must contain only letters, digits, and hyphens.", 3, options.Json);
        if (!int.TryParse(options.AdoWorkItemId, out var adoWorkItemId) || adoWorkItemId <= 0)
            return Fail("invalid_input", "--ado-work-item-id must be a positive integer.", 3, options.Json);

        var target = ResolveTarget(options.Vault);
        if (target.Error is not null)
            return Fail(target.Error.Code, target.Error.Message, target.Error.ExitCode, options.Json);

        try
        {
            var vault = new VaultService(target.TaskDirectory!);
            var operations = new ManagedTaskOperations(vault, new ResourceMutationService(target.TaskDirectory!, vault));
            var mutation = operations.ReconcileAdoTask(
                taskId,
                options.MutationId,
                options.IfRevision,
                adoWorkItemId,
                options.State);
            var mutationResult = ToMutationResult(mutation, []);
            var errorResult = mutation.Outcome is "applied" or "no_op"
                ? null
                : new CliError(MutationErrorCode(mutation.Outcome), mutation.Error ?? $"ADO reconciliation was rejected: {mutation.Outcome}.");
            var task = mutation.Outcome is "applied" or "no_op" or "conflict"
                ? operations.ReadTask(taskId)
                : null;
            var result = new TaskUpdateResult(
                errorResult is null,
                target.VaultRoot!,
                taskId,
                task is null ? null : ToTaskResult(task),
                mutationResult,
                errorResult);

            if (options.Json)
                WriteJson(result);
            else if (errorResult is null)
                Console.Out.WriteLine($"ADO reconciliation {mutation.Outcome} for Task '{taskId}'.");
            else
                Console.Error.WriteLine($"{errorResult.Code}: {errorResult.Message}");

            return errorResult is null ? 0 : mutation.Outcome switch
            {
                "conflict" or "mutation_id_reused" => 5,
                "not_found" => 4,
                _ => 3,
            };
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
        if (HasMyDayOptions(options) || options.Limit is not null || options.MyDayOnly)
            return Fail("invalid_command", "Unexpected option for Notes update.", 2, options.Json);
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

    private static int ListPlanningTasks(string[] args, bool myDay)
    {
        if (!TryParseArguments(args, allowAppend: false, out var options, out var error))
            return Fail("invalid_command", error!, 2, args.Contains("--json"));
        if (options.Positional.Length > 0
            || options.Value is not null
            || options.IfRevision is not null
            || options.MutationId is not null
            || options.Append
            || HasMyDayOptions(options)
            || options.MyDayOnly)
            return Fail("invalid_command", "Unexpected argument for Task list.", 2, options.Json);

        var target = ResolveTarget(options.Vault);
        if (target.Error is not null)
            return Fail(target.Error.Code, target.Error.Message, target.Error.ExitCode, options.Json);

        try
        {
            var vault = new VaultService(target.TaskDirectory!);
            var query = new FreshVaultTaskQuery(vault, target.VaultRoot!);
            var queryTime = DateTimeOffset.Now;
            var selection = myDay
                ? (TaskQuerySelection)new MyDayTaskSelection(new HashSet<string>(StringComparer.Ordinal), false, false)
                : new BacklogTaskSelection();
            var result = query.Execute(new TaskQueryRequest(queryTime, selection));
            if (!result.IsSuccess)
                return Fail("query_failed", "The Task query could not be completed.", 6, options.Json, target.VaultRoot);

            var limit = options.Limit ?? 50;
            var tasks = result.Tasks
                .Take(limit)
                .Select(ToPlanningTaskResult)
                .ToArray();
            var list = new PlanningTaskListResult(
                true,
                target.VaultRoot!,
                queryTime.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture),
                result.Tasks.Count,
                limit,
                result.Tasks.Count > limit,
                tasks);
            if (options.Json)
                WriteJson(list);
            else
                Console.Out.WriteLine($"{list.Count} {(myDay ? "My Day" : "Backlog")} Tasks (showing {tasks.Length}; as of {list.AsOf}).");
            return 0;
        }
        catch (Exception exception)
        {
            return Fail("vault_error", exception.Message, 6, options.Json, target.VaultRoot);
        }
    }

    private static int ListOverdueTasks(string[] args)
    {
        if (!TryParseArguments(args, allowAppend: false, out var options, out var error))
            return Fail("invalid_command", error!, 2, args.Contains("--json"));
        if (options.Positional.Length > 0
            || options.Value is not null
            || options.IfRevision is not null
            || options.MutationId is not null
            || options.Append
            || HasMyDayOptions(options))
            return Fail("invalid_command", "Unexpected argument for overdue Task list.", 2, options.Json);

        var target = ResolveTarget(options.Vault);
        if (target.Error is not null)
            return Fail(target.Error.Code, target.Error.Message, target.Error.ExitCode, options.Json);

        try
        {
            var vault = new VaultService(target.TaskDirectory!);
            var query = new FreshVaultTaskQuery(vault, target.VaultRoot!);
            var now = DateTimeOffset.Now;
            var today = DateOnly.FromDateTime(now.Date);
            var result = query.Execute(new TaskQueryRequest(now, new BacklogTaskSelection()));
            var overdue = result.Tasks
                .Where(task => task.Due.HasValue
                    && DateOnly.FromDateTime(task.Due.Value.Date) < today
                    && (!options.MyDayOnly
                        || task.MyDay.HasValue && DateOnly.FromDateTime(task.MyDay.Value.Date) == today))
                .OrderBy(task => task.Due)
                .ThenBy(task => task.Id, StringComparer.Ordinal)
                .ToArray();
            var limit = options.Limit ?? 50;
            var tasks = overdue
                .Take(limit)
                .Select(task => new OverdueTaskResult(
                    task.Id,
                    task.ResourceRevision,
                    task.Title,
                    task.RawStatus == GlassworkTask.Statuses.InProgress ? "doing" : task.RawStatus,
                    task.Type switch
                    {
                        TaskQueryType.Task => GlassworkTask.Types.Task,
                        TaskQueryType.Pbi => GlassworkTask.Types.Pbi,
                        TaskQueryType.Bug => GlassworkTask.Types.Bug,
                        _ => throw new ArgumentOutOfRangeException(nameof(task.Type), task.Type, null),
                    },
                    task.Due!.Value.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture),
                    (today.DayNumber - DateOnly.FromDateTime(task.Due.Value.Date).DayNumber),
                    task.Priority,
                    task.Size,
                    task.MyDay.HasValue && DateOnly.FromDateTime(task.MyDay.Value.Date) == today))
                .ToArray();
            var response = new OverdueTaskListResult(
                true,
                target.VaultRoot!,
                today.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture),
                overdue.Length,
                limit,
                overdue.Length > limit,
                tasks);
            if (options.Json)
                WriteJson(response);
            else
                Console.Out.WriteLine($"{tasks.Length} overdue Tasks (as of {response.AsOf}).");
            return 0;
        }
        catch (Exception exception)
        {
            return Fail("vault_error", exception.Message, 6, options.Json, target.VaultRoot);
        }
    }

    private static int SearchTasks(string search, string[] args)
    {
        if (!TryParseArguments(args, allowAppend: false, out var options, out var error))
            return Fail("invalid_command", error!, 2, args.Contains("--json"));
        if (options.Positional.Length > 0
            || options.Value is not null
            || options.IfRevision is not null
            || options.MutationId is not null
            || options.Append
            || options.MyDayOnly
            || HasMyDayOptions(options))
            return Fail("invalid_command", "Unexpected argument for Task search.", 2, options.Json);
        if (string.IsNullOrWhiteSpace(search) || search.Length > 500)
            return Fail("invalid_input", "Search text is required and must be 500 characters or fewer.", 3, options.Json);

        var target = ResolveTarget(options.Vault);
        if (target.Error is not null)
            return Fail(target.Error.Code, target.Error.Message, target.Error.ExitCode, options.Json);

        try
        {
            var vault = new VaultService(target.TaskDirectory!);
            var queryTime = DateTimeOffset.Now;
            var query = new FreshVaultTaskQuery(vault, target.VaultRoot!);
            var projection = new SelectedTaskFieldsProjection(new HashSet<TaskQueryField>
            {
                TaskQueryField.Title,
                TaskQueryField.Status,
                TaskQueryField.Type,
                TaskQueryField.ParentId,
                TaskQueryField.Priority,
                TaskQueryField.Size,
                TaskQueryField.Due,
                TaskQueryField.MyDay,
                TaskQueryField.DeferUntil,
                TaskQueryField.Ready,
                TaskQueryField.UrgencyScore,
                TaskQueryField.BacklinkCount,
                TaskQueryField.InMyDayToday,
            });
            var queryItems = query.Execute(new TaskQueryRequest(
                queryTime,
                new ListTaskSelection(Projection: projection))).Tasks
                .ToDictionary(task => task.Id, StringComparer.Ordinal);
            var hits = new TaskSearchService(vault).Search(search, limit: options.Limit ?? 20);
            var results = hits.Select(hit =>
            {
                queryItems.TryGetValue(hit.Id, out var task);
                return new TaskSearchResult(
                    hit.Id,
                    hit.Title,
                    hit.Status,
                    hit.ParentId,
                    hit.MatchedIn.ToArray(),
                    hit.Snippet,
                    hit.Size,
                    task?.ResourceRevision,
                    task?.Type.ToString().ToLowerInvariant(),
                    task?.Priority,
                    task?.Due?.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture),
                    task?.MyDay?.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture),
                    task?.Ready,
                    task?.UrgencyScore,
                    task?.InMyDayToday);
            }).ToArray();
            var response = new TaskSearchResultSet(true, target.VaultRoot!, results.Length, options.Limit ?? 20, results);
            if (options.Json)
                WriteJson(response);
            else
                Console.Out.WriteLine($"{results.Length} matching Tasks.");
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

    private static int QueryTasks(string[] args)
    {
        if (!TryParsePlanningQueryArguments(args, out var options, out var error))
            return Fail("invalid_command", error!, 2, args.Contains("--json"));
        if (options.BlockedByEmpty && options.BlockedByStatuses.Length > 0)
            return Fail("invalid_input", "--blocked-by-empty cannot be combined with --blocked-by-status.", 3, options.Json);

        var statuses = new HashSet<TaskQueryStatus>();
        foreach (var status in options.Statuses)
        {
            if (!TryMapQueryStatus(status, out var mapped))
                return Fail("invalid_input", $"Invalid Task status '{status}'.", 3, options.Json);
            statuses.Add(mapped);
        }
        var blockerStatuses = new HashSet<TaskQueryStatus>();
        foreach (var status in options.BlockedByStatuses)
        {
            if (!TryMapQueryStatus(status, out var mapped))
                return Fail("invalid_input", $"Invalid blocker status '{status}'.", 3, options.Json);
            blockerStatuses.Add(mapped);
        }

        TaskQueryType? type = options.Type?.Trim().ToLowerInvariant() switch
        {
            null => null,
            "task" => TaskQueryType.Task,
            "pbi" => TaskQueryType.Pbi,
            "bug" => TaskQueryType.Bug,
            _ => (TaskQueryType?)null,
        };
        if (options.Type is not null && type is null)
            return Fail("invalid_input", "--type must be task, pbi, or bug.", 3, options.Json);
        if (options.OrderBy is not ("id" or "created_id"))
            return Fail("invalid_input", "--order-by must be id or created_id.", 3, options.Json);

        TaskRelationshipPredicate? relationship = options.BlockedByEmpty
            ? new BlockedByEmptyRelation()
            : blockerStatuses.Count > 0
                ? new BlockedByStatusesRelation(blockerStatuses)
                : null;
        var target = ResolveTarget(options.Vault);
        if (target.Error is not null)
            return Fail(target.Error.Code, target.Error.Message, target.Error.ExitCode, options.Json);

        try
        {
            var vault = new VaultService(target.TaskDirectory!);
            var query = new FreshVaultTaskQuery(vault, target.VaultRoot!);
            var queryTime = DateTimeOffset.Now;
            var result = query.Execute(new TaskQueryRequest(
                queryTime,
                new RelationTaskSelection(
                    options.ParentId,
                    statuses,
                    type,
                    options.Tags,
                    relationship,
                    options.OrderBy == "created_id" ? TaskQueryOrder.CreatedThenId : TaskQueryOrder.Id,
                    options.Limit,
                    options.Cursor)));
            if (!result.IsSuccess)
                return Fail("query_failed", string.Join("; ", result.Diagnostics.Select(diagnostic => diagnostic.Message)), 3, options.Json, target.VaultRoot);

            var response = new TaskQueryResultSet(
                true,
                target.VaultRoot!,
                queryTime.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture),
                result.Tasks.Select(ToPlanningTaskResult).ToArray(),
                result.ReadBasis.Select(ToPlanningTaskResult).ToArray(),
                result.NextCursor);
            if (options.Json)
                WriteJson(response);
            else
                Console.Out.WriteLine($"{response.Tasks.Length} queried Tasks (as of {response.AsOf}).");
            return 0;
        }
        catch (Exception exception)
        {
            return Fail("vault_error", exception.Message, 6, options.Json, target.VaultRoot);
        }
    }

    private static int SetTaskMyDay(string taskId, string[] args, bool toggle)
    {
        if (!TryParseArguments(args, allowAppend: false, out var options, out var error))
            return Fail("invalid_command", error!, 2, args.Contains("--json"));
        if (!IsValidTaskId(taskId))
            return Fail("invalid_input", "Task ID must contain only letters, digits, and hyphens.", 3, options.Json);
        if (options.Positional.Length > 0
            || options.Value is not null
            || options.Append
            || options.Limit is not null
            || options.MyDayOnly)
            return Fail("invalid_command", "Unexpected argument for My Day update.", 2, options.Json);

        DateTime? myDay;
        if (toggle)
        {
            if (options.InMyDay is null
                || !bool.TryParse(options.InMyDay, out var inMyDay))
                return Fail("invalid_input", "--in-my-day must be true or false.", 3, options.Json);
            myDay = inMyDay ? DateTime.Today : null;
            if (options.Date is not null)
                return Fail("invalid_command", "--date is only valid for a My Day set.", 2, options.Json);
        }
        else
        {
            if (options.InMyDay is not null)
                return Fail("invalid_command", "--in-my-day is only valid for a My Day toggle.", 2, options.Json);

            if (options.Date is null)
            {
                myDay = DateTime.Today;
            }
            else if (DateTime.TryParseExact(
                         options.Date,
                         "yyyy-MM-dd",
                         System.Globalization.CultureInfo.InvariantCulture,
                         System.Globalization.DateTimeStyles.None,
                         out var parsedDate))
            {
                myDay = parsedDate;
            }
            else
            {
                return Fail("invalid_input", "--date must be a date in yyyy-MM-dd format.", 3, options.Json);
            }
        }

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

            var update = operations.SetMyDay(task, options.MutationId, options.IfRevision, myDay);
            var mutation = update.Mutation;
            if (mutation.Outcome is "applied" or "no_op")
            {
                if (options.Json)
                    WriteJson(new TaskMyDayUpdateResult(
                        true,
                        target.VaultRoot!,
                        myDay?.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture),
                        ToMutationResult(mutation, update.UpdatedFields),
                        null));
                else
                    Console.Out.WriteLine($"My Day {(mutation.Outcome == "no_op" ? "unchanged" : "updated")} for Task '{taskId}'.");
                return 0;
            }

            var code = MutationErrorCode(mutation.Outcome);
            var exitCode = mutation.Outcome switch
            {
                "conflict" or "mutation_id_reused" => 5,
                "not_found" => 4,
                _ => 3,
            };
            var message = mutation.Error ?? $"Managed My Day update was rejected: {mutation.Outcome}.";
            if (options.Json)
                WriteJson(new TaskMyDayUpdateResult(
                    false,
                    target.VaultRoot!,
                    myDay?.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture),
                    ToMutationResult(mutation, update.UpdatedFields),
                    new CliError(code, message)));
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
        out string? error,
        bool allowIfAbsent = false)
    {
        string? vault = null;
        string? value = null;
        string? fieldsJson = null;
        string? linkType = null;
        string? linkValue = null;
        string? label = null;
        string? adoWorkItemId = null;
        string? state = null;
        string? revision = null;
        string? mutationId = null;
        string? depth = null;
        string? blocker = null;
        string? date = null;
        string? inMyDay = null;
        string? mode = null;
        int? limit = null;
        var myDayOnly = false;
        var json = false;
        var append = false;
        var ifAbsent = false;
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
            else if (argument == "--if-absent" && allowIfAbsent)
            {
                ifAbsent = true;
            }
            else if (argument == "--my-day-only")
            {
                myDayOnly = true;
            }
            else if (argument is "--vault" or "--value" or "--fields-json" or "--link-type" or "--link-value" or "--label"
                     or "--ado-work-item-id" or "--state" or "--if-revision" or "--mutation-id"
                     or "--blocker" or "--date" or "--in-my-day" or "--limit" or "--mode")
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
                    case "--fields-json":
                        fieldsJson = optionValue;
                        break;
                    case "--link-type":
                        linkType = optionValue;
                        break;
                    case "--link-value":
                        linkValue = optionValue;
                        break;
                    case "--label":
                        label = optionValue;
                        break;
                    case "--ado-work-item-id":
                        adoWorkItemId = optionValue;
                        break;
                    case "--state":
                        state = optionValue;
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
                    case "--date":
                        date = optionValue;
                        break;
                    case "--in-my-day":
                        inMyDay = optionValue;
                        break;
                    case "--mode":
                        mode = optionValue;
                        break;
                    case "--limit":
                        if (!int.TryParse(optionValue, out var parsedLimit) || parsedLimit is < 1 or > 100)
                        {
                            options = default!;
                            error = "--limit must be an integer from 1 to 100.";
                            return false;
                        }
                        limit = parsedLimit;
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

        options = new ParsedOptions(
            vault, value, fieldsJson, linkType, linkValue, label, adoWorkItemId, state,
            revision, mutationId, depth, blocker, date, inMyDay, mode, limit, myDayOnly, json, append, ifAbsent,
            positional.ToArray());
        error = null;
        return true;
    }

    private static bool TryParsePlanningQueryArguments(
        string[] args,
        out PlanningQueryOptions options,
        out string? error)
    {
        string? vault = null;
        string? type = null;
        string? parentId = null;
        string? orderBy = null;
        string? cursor = null;
        var statuses = new List<string>();
        var blockedByStatuses = new List<string>();
        var tags = new List<string>();
        var limit = 20;
        var blockedByEmpty = false;
        var json = false;
        var seenSingleOptions = new HashSet<string>(StringComparer.Ordinal);

        for (var index = 0; index < args.Length; index++)
        {
            var argument = args[index];
            if (argument == "--json")
            {
                if (!seenSingleOptions.Add(argument))
                {
                    options = default!;
                    error = "Option '--json' may only be supplied once.";
                    return false;
                }
                json = true;
                continue;
            }
            if (argument == "--blocked-by-empty")
            {
                if (!seenSingleOptions.Add(argument))
                {
                    options = default!;
                    error = "Option '--blocked-by-empty' may only be supplied once.";
                    return false;
                }
                blockedByEmpty = true;
                continue;
            }

            if (argument is not ("--vault" or "--type" or "--parent-id" or "--order-by"
                or "--cursor" or "--status" or "--blocked-by-status" or "--tag" or "--limit"))
            {
                options = default!;
                error = $"Unknown query option '{argument}'.";
                return false;
            }
            if (++index >= args.Length || args[index].StartsWith("--", StringComparison.Ordinal))
            {
                options = default!;
                error = $"Option '{argument}' requires a value.";
                return false;
            }

            var value = args[index];
            if (argument is "--status" or "--blocked-by-status" or "--tag")
            {
                if (argument == "--status")
                    statuses.Add(value);
                else if (argument == "--blocked-by-status")
                    blockedByStatuses.Add(value);
                else
                    tags.Add(value);
                continue;
            }

            if (!seenSingleOptions.Add(argument))
            {
                options = default!;
                error = $"Option '{argument}' may only be supplied once.";
                return false;
            }
            switch (argument)
            {
                case "--vault":
                    vault = value;
                    break;
                case "--type":
                    type = value;
                    break;
                case "--parent-id":
                    parentId = value;
                    break;
                case "--order-by":
                    orderBy = value;
                    break;
                case "--cursor":
                    cursor = value;
                    break;
                case "--limit":
                    if (!int.TryParse(value, out limit) || limit is < 1 or > 100)
                    {
                        options = default!;
                        error = "--limit must be an integer from 1 to 100.";
                        return false;
                    }
                    break;
            }
        }

        options = new PlanningQueryOptions(
            vault,
            type,
            parentId,
            orderBy ?? "id",
            cursor,
            statuses.ToArray(),
            blockedByStatuses.ToArray(),
            tags.ToArray(),
            limit,
            blockedByEmpty,
            json);
        error = null;
        return true;
    }

    private static bool TryMapQueryStatus(string raw, out TaskQueryStatus status)
    {
        switch (raw.Trim().ToLowerInvariant())
        {
            case "todo":
                status = TaskQueryStatus.Todo;
                return true;
            case "doing":
            case "in-progress":
                status = TaskQueryStatus.InProgress;
                return true;
            case "blocked":
                status = TaskQueryStatus.Blocked;
                return true;
            case "done":
                status = TaskQueryStatus.Done;
                return true;
            case "cancelled":
                status = TaskQueryStatus.Cancelled;
                return true;
            default:
                status = default;
                return false;
        }
    }

    private static bool HasNotesUpdateOptions(ParsedOptions options) =>
        options.Value is not null
        || options.FieldsJson is not null
        || options.IfRevision is not null
        || options.MutationId is not null
        || options.Append
        || options.Blocker is not null
        || options.Depth is not null
        || options.IfAbsent
        || options.LinkType is not null
        || options.LinkValue is not null
        || options.Label is not null
        || options.AdoWorkItemId is not null
        || options.State is not null
        || options.Date is not null
        || options.InMyDay is not null
        || options.Mode is not null
        || options.Limit is not null
        || options.MyDayOnly;

    private static bool HasUnsupportedTaskOptions(ParsedOptions options, bool allowDepth) =>
        options.Value is not null
        || options.FieldsJson is not null
        || options.IfRevision is not null
        || options.MutationId is not null
        || options.Append
        || options.IfAbsent
        || options.Blocker is not null
        || (!allowDepth && options.Depth is not null)
        || options.LinkType is not null
        || options.LinkValue is not null
        || options.Label is not null
        || options.AdoWorkItemId is not null
        || options.State is not null
        || options.Date is not null
        || options.InMyDay is not null
        || options.Mode is not null
        || options.Limit is not null
        || options.MyDayOnly;

    private static bool HasMyDayOptions(ParsedOptions options) =>
        options.Date is not null
        || options.InMyDay is not null;

    private static bool IsValidTaskId(string taskId) =>
        !string.IsNullOrWhiteSpace(taskId)
        && taskId.All(character => char.IsAsciiLetterOrDigit(character) || character == '-')
        && char.IsAsciiLetterOrDigit(taskId[0]);

    private static readonly HashSet<string> AllowedImportUpdateFields = new(StringComparer.Ordinal)
    {
        "status",
        "type",
        "priority",
        "due_date",
        "scheduled",
        "parent_task_id",
        "blocked_by",
    };

    private static string MutationErrorCode(string outcome) => outcome switch
    {
        "conflict" => "conflict",
        "mutation_id_reused" => "mutation_id_reused",
        "precondition_required" => "precondition_required",
        "not_found" => "not_found",
        _ => "mutation_rejected",
    };

    private static TaskResult ToTaskResult(GlassworkTask task, string? path = null)
    {
        var primaryAdoId = ResolvePrimaryAdoId(task);
        return new(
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
            task.ResourceRevision,
            primaryAdoId.Status.ToString(),
            primaryAdoId.Id,
            path);
    }

    private static AdoIdResolution ResolvePrimaryAdoId(GlassworkTask task)
    {
        var adoLinks = task.Links
            .Where(link => string.Equals(link.Type, TaskLink.Types.Ado, StringComparison.Ordinal))
            .ToArray();
        if (adoLinks.Length > 0)
        {
            var ids = adoLinks
                .Select(link => AdoParentIdExtractor.TryExtractId(link.Value))
                .ToArray();
            return ids.All(id => id.HasValue) && ids.Distinct().Count() == 1
                ? AdoIdResolution.Resolved(ids[0]!.Value)
                : AdoIdResolution.Ambiguous;
        }

        return TaskTypeBackfillService.ResolveAdoId(new FrontmatterParser().Serialize(task));
    }

    private static MutationResult ToMutationResult(ResourceMutationOutcome mutation, string[] updatedFields) =>
        new(
            mutation.MutationId,
            mutation.Outcome,
            mutation.Replayed,
            mutation.ExpectedRevision,
            mutation.CurrentRevision,
            updatedFields);

    private static PlanningTaskResult ToPlanningTaskResult(TaskQueryItem task) =>
        new(
            task.Id,
            task.ResourceRevision,
            task.Title,
            task.RawStatus == GlassworkTask.Statuses.InProgress ? "doing" : task.RawStatus,
            task.Type switch
            {
                TaskQueryType.Task => GlassworkTask.Types.Task,
                TaskQueryType.Pbi => GlassworkTask.Types.Pbi,
                TaskQueryType.Bug => GlassworkTask.Types.Bug,
                _ => throw new ArgumentOutOfRangeException(nameof(task.Type), task.Type, null),
            },
            task.Priority,
            task.Size,
            task.ParentId,
            task.Created.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture),
            task.Due?.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture),
            task.Start?.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture),
            task.MyDay?.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture),
            task.DeferUntil?.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture),
            task.Ready,
            task.UrgencyScore,
            task.InMyDayToday,
            task.BlockedReason,
            task.BlockedAt?.ToString("O", System.Globalization.CultureInfo.InvariantCulture),
            task.RawBlockedFromStatus is null
                ? null
                : task.RawBlockedFromStatus == GlassworkTask.Statuses.InProgress
                    ? "doing"
                    : task.RawBlockedFromStatus,
            task.NeedsBlockerDetails,
            task.BlockedBy.ToArray(),
            task.Links.Select(link => new PlanningTaskLink(link.Type, link.Value, link.Label)).ToArray());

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

    private static MutationResult ToMutationResult(ResourceMutationOutcome mutation, IEnumerable<string> updatedFields) =>
        new(
            mutation.MutationId,
            mutation.Outcome,
            mutation.Replayed,
            mutation.ExpectedRevision,
            mutation.CurrentRevision,
            updatedFields.Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToArray());

    private static void WriteJson<T>(T value) =>
        Console.Out.WriteLine(JsonSerializer.Serialize(value, JsonOptions));

    private const string HelpText = """
        Glasswork CLI

        Usage:
          glasswork --help
          glasswork --version
          glasswork capabilities [--json]
          glasswork guide <manifest|bootstrap|task-read-update|task-start-resume|wrap-up|sprint-import|plan-my-day>
          glasswork vault resolve [--vault <vault-root>] [--json]
          glasswork task list [--vault <vault-root>] [--json]
          glasswork task create <task-id> --fields-json <object> --if-absent --mutation-id <id> [--vault <vault-root>] [--json]
          glasswork task update <task-id> --fields-json <object> --if-revision <revision> --mutation-id <id> [--vault <vault-root>] [--json]
          glasswork task link-add <task-id> --link-type <type> --link-value <value> [--label <text>] --if-revision <revision> --mutation-id <id> [--vault <vault-root>] [--json]
          glasswork task reconcile-ado <task-id> --ado-work-item-id <id> --state <exact-ado-state> --if-revision <revision> --mutation-id <id> [--vault <vault-root>] [--json]
          glasswork backlog list [--limit <1-100>] [--vault <vault-root>] [--json]
          glasswork my-day list [--limit <1-100>] [--vault <vault-root>] [--json]
          glasswork overdue list [--my-day-only] [--limit <1-100>] [--vault <vault-root>] [--json]
          glasswork task query [--status <status>] [--type <type>] [--parent-id <id>] [--tag <tag>] [--blocked-by-empty|--blocked-by-status <status>] [--order-by <id|created_id>] [--limit <1-100>] [--cursor <cursor>] [--vault <vault-root>] [--json]
          glasswork task read <task-id> [--vault <vault-root>] [--json]
          glasswork task search <query> [--limit <1-100>] [--vault <vault-root>] [--json]
          glasswork task notes-update <task-id> --value <text> --if-revision <revision> --mutation-id <id> [--append] [--vault <vault-root>] [--json]
          glasswork task context <task-id> [--depth <0-3>] [--vault <vault-root>] [--json]
          glasswork task status-update <task-id> --value <todo|in-progress> --if-revision <revision> --mutation-id <id> [--vault <vault-root>] [--json]
          glasswork task complete <task-id> --if-revision <revision> --mutation-id <id> [--vault <vault-root>] [--json]
          glasswork artifact get <task-id> <filename> [--vault <vault-root>] [--json]
          glasswork artifact add <task-id> <filename> --value <content> --if-absent|--if-revision <revision> --mutation-id <id> [--mode <create|overwrite>] [--vault <vault-root>] [--json]
          glasswork task subtask-add <task-id> --value <title> --if-revision <revision> --mutation-id <id> [--vault <vault-root>] [--json]
          glasswork task subtask-status <task-id> <index> --value <todo|in_progress|blocked|done|dropped> [--blocker <reason>] --if-revision <revision> --mutation-id <id> [--vault <vault-root>] [--json]
          glasswork task my-day-set <task-id> [--date <yyyy-MM-dd>] --if-revision <revision> --mutation-id <id> [--vault <vault-root>] [--json]
          glasswork task my-day-toggle <task-id> --in-my-day <true|false> --if-revision <revision> --mutation-id <id> [--vault <vault-root>] [--json]
        """;

    private sealed record CapabilitiesResult(
        [property: JsonPropertyName("operations")] string[] Operations,
        [property: JsonPropertyName("managedWriteGuarantees")] string[] ManagedWriteGuarantees);
    private sealed record VaultResult(bool Ok, string Vault);
    private sealed record TaskReadResult(bool Ok, string Vault, TaskResult Task);
    private sealed record TaskListResult(bool Ok, string Vault, TaskResult[] Tasks);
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
    private sealed record TaskCreateResult(
        bool Ok,
        string Vault,
        string TaskId,
        TaskResult? Task,
        MutationResult Mutation,
        CliError? Error);
    private sealed record TaskUpdateResult(
        bool Ok,
        string Vault,
        string TaskId,
        TaskResult? Task,
        MutationResult Mutation,
        CliError? Error);
    private sealed record TaskCompletionResult(
        bool Ok,
        string Vault,
        string TaskId,
        string? Path,
        TaskResult? Task,
        MutationResult Mutation,
        CliError? Error);
    private sealed record ArtifactReadResult(
        bool Ok,
        string Vault,
        string? Path,
        string? Content,
        string? ResourceRevision,
        CliError? Error);
    private sealed record ArtifactWriteResult(
        bool Ok,
        string Vault,
        string? Path,
        string? Kind,
        long? Size,
        bool? Inline,
        string? Reason,
        MutationResult? Mutation,
        CliError? Error);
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
    private sealed record TaskMyDayUpdateResult(
        bool Ok,
        string Vault,
        string? MyDay,
        MutationResult Mutation,
        CliError? Error);
    private sealed record PlanningTaskListResult(
        bool Ok,
        string Vault,
        string AsOf,
        int Count,
        int Limit,
        bool Truncated,
        PlanningTaskResult[] Tasks);
    private sealed record TaskQueryResultSet(
        bool Ok,
        string Vault,
        string AsOf,
        PlanningTaskResult[] Tasks,
        PlanningTaskResult[] ReadBasis,
        string? NextCursor);
    private sealed record TaskSearchResultSet(
        bool Ok,
        string Vault,
        int Count,
        int Limit,
        TaskSearchResult[] Tasks);
    private sealed record TaskSearchResult(
        string Id,
        string Title,
        string Status,
        string? ParentId,
        string[] MatchedIn,
        string Snippet,
        string? Size,
        string? ResourceRevision,
        string? Type,
        string? Priority,
        string? DueDate,
        string? Scheduled,
        bool? Ready,
        double? UrgencyScore,
        bool? InMyDayToday);
    private sealed record OverdueTaskListResult(
        bool Ok,
        string Vault,
        string AsOf,
        int Count,
        int Limit,
        bool Truncated,
        OverdueTaskResult[] Tasks);
    private sealed record OverdueTaskResult(
        string Id,
        string? ResourceRevision,
        string Title,
        string Status,
        string Type,
        string DueDate,
        int DaysOverdue,
        string Priority,
        string? Size,
        bool InMyDay);
    private sealed record PlanningTaskResult(
        string Id,
        string? ResourceRevision,
        string Title,
        string Status,
        string Type,
        string Priority,
        string? Size,
        string? ParentId,
        string Created,
        string? DueDate,
        string? Start,
        string? Scheduled,
        string? DeferUntil,
        bool Ready,
        double UrgencyScore,
        bool InMyDayToday,
        string? BlockedReason,
        string? BlockedAt,
        string? BlockedFromStatus,
        bool NeedsBlockerDetails,
        string[] BlockedBy,
        PlanningTaskLink[] Links);
    private sealed record PlanningTaskLink(string Type, string Url, string? Title);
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
        string? ResourceRevision,
        string PrimaryAdoIdStatus,
        int? PrimaryAdoId,
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Path = null);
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
        string? FieldsJson,
        string? LinkType,
        string? LinkValue,
        string? Label,
        string? AdoWorkItemId,
        string? State,
        string? IfRevision,
        string? MutationId,
        string? Depth,
        string? Blocker,
        string? Date,
        string? InMyDay,
        string? Mode,
        int? Limit,
        bool MyDayOnly,
        bool Json,
        bool Append,
        bool IfAbsent,
        string[] Positional);
    private sealed record PlanningQueryOptions(
        string? Vault,
        string? Type,
        string? ParentId,
        string OrderBy,
        string? Cursor,
        string[] Statuses,
        string[] BlockedByStatuses,
        string[] Tags,
        int Limit,
        bool BlockedByEmpty,
        bool Json);
    private sealed record ResolvedTarget(string? VaultRoot, string? TaskDirectory, TargetError? Error)
    {
        public static ResolvedTarget Failed(string code, string message, int exitCode) =>
            new(null, null, new TargetError(code, message, exitCode));
    }
    private sealed record TargetError(string Code, string Message, int ExitCode);
}
