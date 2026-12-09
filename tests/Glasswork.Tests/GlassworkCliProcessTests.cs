using System.Diagnostics;
using System.Text.Json;
using Glasswork.Core.Models;
using Glasswork.Core.Services;

namespace Glasswork.Tests;

[TestClass]
public sealed class GlassworkCliProcessTests
{
    private string _sandbox = null!;

    [TestInitialize]
    public void Setup()
    {
        var repoRoot = FindRepositoryRoot();
        _sandbox = Path.Combine(repoRoot, ".artifacts", "cli-process-tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_sandbox);
    }

    [TestCleanup]
    public void Cleanup()
    {
        if (Directory.Exists(_sandbox))
            Directory.Delete(_sandbox, recursive: true);
    }

    [TestMethod]
    public async Task DiscoveryAndBootstrapGuideWorkWithoutAConfiguredVault()
    {
        var help = await RunCliAsync("--help");
        Assert.AreEqual(0, help.ExitCode, help.StandardError);
        StringAssert.Contains(help.StandardOutput, "glasswork task read");
        Assert.AreEqual(string.Empty, help.StandardError);

        var version = await RunCliAsync("--version");
        Assert.AreEqual(0, version.ExitCode, version.StandardError);
        StringAssert.Matches(version.StandardOutput.Trim(), new System.Text.RegularExpressions.Regex(@"^\d+\.\d+\.\d+$"));
        Assert.AreEqual(string.Empty, version.StandardError);

        var capabilities = await RunCliAsync("capabilities", "--json");
        Assert.AreEqual(0, capabilities.ExitCode, capabilities.StandardError);
        Assert.AreEqual(string.Empty, capabilities.StandardError);
        using var document = JsonDocument.Parse(capabilities.StandardOutput);
        var supported = document.RootElement.GetProperty("operations")
            .EnumerateArray()
            .Select(operation => operation.GetString())
            .ToArray();
        CollectionAssert.AreEquivalent(
            new[]
            {
                "task.context.read", "task.list", "task.notes.update", "task.read", "task.search",
                "task.status.update", "subtask.create", "subtask.status.update", "vault.resolve"
            },
            supported);

        var guide = await RunCliAsync("guide", "bootstrap");
        Assert.AreEqual(0, guide.ExitCode, guide.StandardError);
        StringAssert.Contains(guide.StandardOutput, "Prefer the installed `glasswork` CLI");
        StringAssert.Contains(guide.StandardOutput, "glasswork task read");
        Assert.AreEqual(string.Empty, guide.StandardError);

        var startResumeGuide = await RunCliAsync("guide", "task-start-resume");
        Assert.AreEqual(0, startResumeGuide.ExitCode, startResumeGuide.StandardError);
        StringAssert.Contains(startResumeGuide.StandardOutput, "glasswork task context");
        StringAssert.Contains(startResumeGuide.StandardOutput, "Resource Revision");
        StringAssert.Contains(startResumeGuide.StandardOutput, "Resuming does not recreate completed Subtasks");

        var manifest = await RunCliAsync("guide", "manifest");
        Assert.AreEqual(0, manifest.ExitCode, manifest.StandardError);
        using var manifestDocument = JsonDocument.Parse(manifest.StandardOutput);
        Assert.AreEqual("glasswork-cli", manifestDocument.RootElement.GetProperty("provider").GetString());
        Assert.AreEqual(version.StandardOutput.Trim(), manifestDocument.RootElement.GetProperty("version").GetString());
    }

    [TestMethod]
    public void StartAndResumeCompatibilitySkillsRouteToVersionedGuide()
    {
        var repoRoot = FindRepositoryRoot();
        var startSkill = File.ReadAllText(Path.Combine(repoRoot, "skills", "glasswork-start-work", "SKILL.md"));
        var resumeSkill = File.ReadAllText(Path.Combine(repoRoot, "skills", "glasswork-resume", "SKILL.md"));

        StringAssert.Contains(startSkill, "name: glasswork-start-work");
        StringAssert.Contains(startSkill, "Start work on Glasswork task: <task-id>");
        StringAssert.Contains(startSkill, "Start work");
        StringAssert.Contains(startSkill, "glasswork://guidance/task-start-resume");
        StringAssert.Contains(resumeSkill, "name: glasswork-resume");
        StringAssert.Contains(resumeSkill, "Resume Glasswork task: <task-id>");
        StringAssert.Contains(resumeSkill, "Resume");
        StringAssert.Contains(resumeSkill, "glasswork://guidance/task-start-resume");
        Assert.DoesNotContain("C:\\Users\\", startSkill, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("C:\\Users\\", resumeSkill, StringComparison.OrdinalIgnoreCase);
    }

    [TestMethod]
    public async Task ReadTaskReturnsItsResourceRevisionAndSelectedVault()
    {
        var vaultRoot = CreateVaultWithTask();
        var result = await RunCliAsync("task", "read", "process-task", "--vault", vaultRoot, "--json");

        Assert.AreEqual(0, result.ExitCode, result.StandardError);
        Assert.AreEqual(string.Empty, result.StandardError);
        using var document = JsonDocument.Parse(result.StandardOutput);
        var root = document.RootElement;
        Assert.AreEqual(Path.GetFullPath(vaultRoot), root.GetProperty("vault").GetString());
        var task = root.GetProperty("task");
        Assert.AreEqual("process-task", task.GetProperty("id").GetString());
        Assert.AreEqual("Process task", task.GetProperty("title").GetString());
        Assert.AreEqual("Stable Description", task.GetProperty("description").GetString());
        Assert.AreEqual("Existing Notes", task.GetProperty("notes").GetString());
        Assert.IsFalse(string.IsNullOrWhiteSpace(task.GetProperty("resourceRevision").GetString()));
    }

    [TestMethod]
    public async Task ContextReturnsPriorProgressRelationshipsArtifactsAndBacklinks()
    {
        var vaultRoot = Path.Combine(_sandbox, "resume");
        var taskDirectory = Path.Combine(vaultRoot, "wiki", "todo");
        Directory.CreateDirectory(taskDirectory);
        var vault = new VaultService(taskDirectory);
        vault.Save(new GlassworkTask
        {
            Id = "resume-task",
            Title = "Resume task",
            Status = GlassworkTask.Statuses.InProgress,
            Description = "Stable Description",
            Notes = "### 2026-12-08\nPrior progress",
            BlockedBy = ["prerequisite-task"],
            Subtasks =
            [
                new SubTask { Text = "Completed step", Status = "done", IsCompleted = true },
                new SubTask { Text = "Current step", Status = "in_progress", Notes = "Still underway" },
            ],
        });
        vault.Save(new GlassworkTask
        {
            Id = "child-task",
            Title = "Related child",
            Parent = "resume-task",
        });

        var artifacts = Path.Combine(taskDirectory, "resume-task.artifacts");
        Directory.CreateDirectory(artifacts);
        File.WriteAllText(Path.Combine(artifacts, "plan.md"), "# Existing plan\n\nKeep going.");
        var concepts = Path.Combine(vaultRoot, "wiki", "concepts");
        Directory.CreateDirectory(concepts);
        File.WriteAllText(Path.Combine(concepts, "design.md"), "See [[resume-task]].");

        var result = await RunCliAsync("task", "context", "resume-task", "--vault", vaultRoot, "--json");

        Assert.AreEqual(0, result.ExitCode, result.StandardError);
        Assert.AreEqual(string.Empty, result.StandardError);
        using var document = JsonDocument.Parse(result.StandardOutput);
        var root = document.RootElement;
        var resumedTask = root.GetProperty("task");
        Assert.AreEqual("resume-task", resumedTask.GetProperty("id").GetString());
        Assert.AreEqual("Stable Description", resumedTask.GetProperty("description").GetString());
        Assert.AreEqual("### 2026-12-08\nPrior progress", resumedTask.GetProperty("notes").GetString());
        CollectionAssert.AreEqual(
            new[] { "prerequisite-task" },
            resumedTask.GetProperty("blockedBy").EnumerateArray().Select(value => value.GetString()).ToArray());
        CollectionAssert.AreEqual(
            new[] { "done", "in_progress" },
            resumedTask.GetProperty("subtasks").EnumerateArray()
                .Select(value => value.GetProperty("status").GetString()).ToArray());
        Assert.AreEqual(
            "# Existing plan\n\nKeep going.",
            root.GetProperty("artifacts")[0].GetProperty("content").GetString());
        Assert.AreEqual("child-task", root.GetProperty("subtasks")[0].GetProperty("task").GetProperty("id").GetString());
        StringAssert.Contains(
            root.GetProperty("backlinks")[0].GetProperty("sourcePath").GetString()!,
            "wiki/concepts/design.md");
        Assert.IsFalse(string.IsNullOrWhiteSpace(resumedTask.GetProperty("resourceRevision").GetString()));
    }

    [TestMethod]
    public async Task TaskDiscoveryListsActiveTasksAndSearchesPriorProgress()
    {
        var vaultRoot = Path.Combine(_sandbox, "discovery");
        var taskDirectory = Path.Combine(vaultRoot, "wiki", "todo");
        Directory.CreateDirectory(taskDirectory);
        var vault = new VaultService(taskDirectory);
        vault.Save(new GlassworkTask
        {
            Id = "searchable-task",
            Title = "Searchable task",
            Status = GlassworkTask.Statuses.InProgress,
            Notes = "Investigate the glacier pipeline",
            Subtasks = [new SubTask { Text = "Check glacier telemetry" }],
        });
        vault.Save(new GlassworkTask
        {
            Id = "finished-task",
            Title = "Finished task",
            Status = GlassworkTask.Statuses.Done,
        });
        vault.Save(new GlassworkTask
        {
            Id = "cancelled-task",
            Title = "Cancelled task",
            Status = GlassworkTask.Statuses.Cancelled,
        });

        var listed = await RunCliAsync("task", "list", "--vault", vaultRoot, "--json");
        var searched = await RunCliAsync("task", "search", "glacier", "--vault", vaultRoot, "--json");

        Assert.AreEqual(0, listed.ExitCode, listed.StandardError);
        using var listDocument = JsonDocument.Parse(listed.StandardOutput);
        CollectionAssert.AreEquivalent(
            new[] { "searchable-task", "finished-task" },
            listDocument.RootElement.GetProperty("tasks").EnumerateArray()
                .Select(task => task.GetProperty("id").GetString()).ToArray());

        Assert.AreEqual(0, searched.ExitCode, searched.StandardError);
        using var searchDocument = JsonDocument.Parse(searched.StandardOutput);
        var hit = searchDocument.RootElement.GetProperty("tasks").EnumerateArray().Single();
        Assert.AreEqual("searchable-task", hit.GetProperty("id").GetString());
        CollectionAssert.Contains(
            hit.GetProperty("matchedIn").EnumerateArray().Select(value => value.GetString()).ToArray(),
            "notes");
        StringAssert.Contains(hit.GetProperty("snippet").GetString()!, "glacier");
    }

    [TestMethod]
    public async Task ReadThenGuardedNotesUpdatePreservesOtherTaskContent()
    {
        var vaultRoot = CreateVaultWithTask();
        var read = await RunCliAsync("task", "read", "process-task", "--vault", vaultRoot, "--json");
        using var readDocument = JsonDocument.Parse(read.StandardOutput);
        var revision = readDocument.RootElement.GetProperty("task").GetProperty("resourceRevision").GetString()!;

        var update = await RunCliAsync(
            "task", "notes-update", "process-task",
            "--value", "Added by CLI",
            "--if-revision", revision,
            "--mutation-id", "cli-notes-write-1",
            "--append",
            "--vault", vaultRoot,
            "--json");

        Assert.AreEqual(0, update.ExitCode, update.StandardError);
        Assert.AreEqual(string.Empty, update.StandardError);
        using var updateDocument = JsonDocument.Parse(update.StandardOutput);
        var root = updateDocument.RootElement;
        Assert.AreEqual(Path.GetFullPath(vaultRoot), root.GetProperty("vault").GetString());
        var mutation = root.GetProperty("mutation");
        Assert.AreEqual("cli-notes-write-1", mutation.GetProperty("mutationId").GetString());
        Assert.AreEqual("applied", mutation.GetProperty("outcome").GetString());
        Assert.IsFalse(mutation.GetProperty("replayed").GetBoolean());
        Assert.IsFalse(string.IsNullOrWhiteSpace(mutation.GetProperty("currentRevision").GetString()));

        var updated = new VaultService(Path.Combine(vaultRoot, "wiki", "todo")).Load("process-task")!;
        Assert.AreEqual("Existing Notes\n\nAdded by CLI", updated.Notes);
        Assert.AreEqual("Stable Description", updated.Description);
        Assert.AreEqual("Preserve this", updated.Subtasks.Single().Text);
    }

    [TestMethod]
    public async Task StartAndResumeProgressOperationsReconcileStaleRevisionAndPreserveExistingWork()
    {
        var vaultRoot = Path.Combine(_sandbox, "progress");
        var taskDirectory = Path.Combine(vaultRoot, "wiki", "todo");
        Directory.CreateDirectory(taskDirectory);
        var vault = new VaultService(taskDirectory);
        vault.Save(new GlassworkTask
        {
            Id = "progress-task",
            Title = "Progress task",
            Description = "Stable Description",
            Notes = "Earlier progress",
            Subtasks =
            [
                new SubTask { Text = "Completed work", Status = "done", IsCompleted = true },
                new SubTask { Text = "Current work", Status = "in_progress" },
            ],
        });

        var initialRead = await RunCliAsync("task", "read", "progress-task", "--vault", vaultRoot, "--json");
        using var initialDocument = JsonDocument.Parse(initialRead.StandardOutput);
        var staleRevision = initialDocument.RootElement.GetProperty("task").GetProperty("resourceRevision").GetString()!;
        var taskPath = Path.Combine(taskDirectory, "progress-task.md");
        var externallyUpdated = File.ReadAllText(taskPath).Replace("Earlier progress", "Newer user progress", StringComparison.Ordinal);
        File.WriteAllText(taskPath, externallyUpdated);

        var staleWrite = await RunCliAsync(
            "task", "status-update", "progress-task",
            "--value", "in-progress",
            "--if-revision", staleRevision,
            "--mutation-id", "progress-stale-status",
            "--vault", vaultRoot, "--json");
        Assert.AreEqual(5, staleWrite.ExitCode);
        using (var staleDocument = JsonDocument.Parse(staleWrite.StandardOutput))
            Assert.AreEqual("conflict", staleDocument.RootElement.GetProperty("error").GetProperty("code").GetString());

        var refreshedRead = await RunCliAsync("task", "read", "progress-task", "--vault", vaultRoot, "--json");
        using var refreshedDocument = JsonDocument.Parse(refreshedRead.StandardOutput);
        var refreshedRevision = refreshedDocument.RootElement.GetProperty("task").GetProperty("resourceRevision").GetString()!;
        var statusWrite = await RunCliAsync(
            "task", "status-update", "progress-task",
            "--value", "in-progress",
            "--if-revision", refreshedRevision,
            "--mutation-id", "progress-status-1",
            "--vault", vaultRoot, "--json");
        Assert.AreEqual(0, statusWrite.ExitCode, statusWrite.StandardError);

        var afterStatus = await RunCliAsync("task", "read", "progress-task", "--vault", vaultRoot, "--json");
        using var afterStatusDocument = JsonDocument.Parse(afterStatus.StandardOutput);
        Assert.AreEqual(
            "done",
            afterStatusDocument.RootElement.GetProperty("task").GetProperty("subtasks")[0].GetProperty("status").GetString());
        var statusRevision = afterStatusDocument.RootElement.GetProperty("task").GetProperty("resourceRevision").GetString()!;
        var subtaskWrite = await RunCliAsync(
            "task", "subtask-status", "progress-task", "1",
            "--value", "done",
            "--if-revision", statusRevision,
            "--mutation-id", "progress-subtask-done",
            "--vault", vaultRoot, "--json");
        Assert.AreEqual(0, subtaskWrite.ExitCode, subtaskWrite.StandardError);

        var afterSubtask = await RunCliAsync("task", "read", "progress-task", "--vault", vaultRoot, "--json");
        using var afterSubtaskDocument = JsonDocument.Parse(afterSubtask.StandardOutput);
        var subtaskRevision = afterSubtaskDocument.RootElement.GetProperty("task").GetProperty("resourceRevision").GetString()!;
        var addSubtask = await RunCliAsync(
            "task", "subtask-add", "progress-task",
            "--value", "Next step",
            "--if-revision", subtaskRevision,
            "--mutation-id", "progress-subtask-add",
            "--vault", vaultRoot, "--json");
        Assert.AreEqual(0, addSubtask.ExitCode, addSubtask.StandardError);

        var afterAdd = await RunCliAsync("task", "read", "progress-task", "--vault", vaultRoot, "--json");
        using var afterAddDocument = JsonDocument.Parse(afterAdd.StandardOutput);
        var newSubtaskRevision = afterAddDocument.RootElement.GetProperty("task").GetProperty("resourceRevision").GetString()!;
        var blockSubtask = await RunCliAsync(
            "task", "subtask-status", "progress-task", "2",
            "--value", "blocked",
            "--blocker", "Waiting for review",
            "--if-revision", newSubtaskRevision,
            "--mutation-id", "progress-subtask-block",
            "--vault", vaultRoot, "--json");
        Assert.AreEqual(0, blockSubtask.ExitCode, blockSubtask.StandardError);

        var afterBlock = await RunCliAsync("task", "read", "progress-task", "--vault", vaultRoot, "--json");
        using var afterBlockDocument = JsonDocument.Parse(afterBlock.StandardOutput);
        var blockedRevision = afterBlockDocument.RootElement.GetProperty("task").GetProperty("resourceRevision").GetString()!;
        var resumeSubtask = await RunCliAsync(
            "task", "subtask-status", "progress-task", "2",
            "--value", "in_progress",
            "--if-revision", blockedRevision,
            "--mutation-id", "progress-subtask-unblock",
            "--vault", vaultRoot, "--json");
        Assert.AreEqual(0, resumeSubtask.ExitCode, resumeSubtask.StandardError);

        var updated = new VaultService(taskDirectory).Load("progress-task")!;
        Assert.AreEqual(GlassworkTask.Statuses.InProgress, updated.Status);
        Assert.AreEqual("Stable Description", updated.Description);
        Assert.AreEqual("Newer user progress", updated.Notes);
        Assert.AreEqual("done", updated.Subtasks[0].Status);
        Assert.IsTrue(updated.Subtasks[0].IsCompleted);
        Assert.AreEqual("done", updated.Subtasks[1].Status);
        Assert.IsTrue(updated.Subtasks[1].IsCompleted);
        Assert.AreEqual("Next step", updated.Subtasks[2].Text);
        Assert.AreEqual("in_progress", updated.Subtasks[2].Status);
        Assert.IsFalse(updated.Subtasks[2].IsCompleted);
        Assert.IsFalse(updated.Subtasks[2].Metadata.ContainsKey("blocker"));
    }

    [TestMethod]
    public async Task ExplicitVaultWinsOverEnvironmentAndAppPreferenceWithoutChangingEither()
    {
        var explicitVault = CreateVault("explicit", "Explicit target");
        var environmentVault = CreateVault("environment", "Environment target");
        var appVault = CreateVault("app", "App preference");
        var statePath = CreateAppState(appVault);
        var stateBefore = File.ReadAllBytes(statePath);

        var result = await RunCliAsync(
            new Dictionary<string, string?> { ["GLASSWORK_VAULT"] = environmentVault },
            "vault", "resolve", "--vault", explicitVault, "--json");

        Assert.AreEqual(0, result.ExitCode, result.StandardError);
        Assert.AreEqual(string.Empty, result.StandardError);
        using var document = JsonDocument.Parse(result.StandardOutput);
        Assert.AreEqual(Path.GetFullPath(explicitVault), document.RootElement.GetProperty("vault").GetString());
        CollectionAssert.AreEqual(stateBefore, File.ReadAllBytes(statePath));
    }

    [TestMethod]
    public async Task InvalidExplicitVaultFailsClosedEvenWhenEnvironmentVaultIsValid()
    {
        var environmentVault = CreateVault("environment", "Environment target");
        var invalidVault = Path.Combine(_sandbox, "missing");

        var result = await RunCliAsync(
            new Dictionary<string, string?> { ["GLASSWORK_VAULT"] = environmentVault },
            "vault", "resolve", "--vault", invalidVault, "--json");

        Assert.AreEqual(6, result.ExitCode);
        Assert.AreEqual(string.Empty, result.StandardError);
        using var document = JsonDocument.Parse(result.StandardOutput);
        Assert.AreEqual("invalid_vault", document.RootElement.GetProperty("error").GetProperty("code").GetString());
        Assert.IsFalse(Directory.Exists(invalidVault));
    }

    [TestMethod]
    public async Task ExplicitTaskDirectoryIsRejectedAsAVaultRoot()
    {
        var vaultRoot = CreateVaultWithTask();
        var taskDirectory = Path.Combine(vaultRoot, "wiki", "todo");

        var result = await RunCliAsync("vault", "resolve", "--vault", taskDirectory, "--json");

        Assert.AreEqual(6, result.ExitCode);
        using var document = JsonDocument.Parse(result.StandardOutput);
        Assert.AreEqual("invalid_vault", document.RootElement.GetProperty("error").GetProperty("code").GetString());
    }

    [TestMethod]
    public async Task VaultDependentCommandFailsClearlyWhenNoVaultExists()
    {
        var result = await RunCliAsync("task", "read", "missing-task", "--json");

        Assert.AreEqual(6, result.ExitCode);
        Assert.AreEqual(string.Empty, result.StandardError);
        using var document = JsonDocument.Parse(result.StandardOutput);
        Assert.AreEqual("vault_not_configured", document.RootElement.GetProperty("error").GetProperty("code").GetString());
        Assert.IsFalse(Directory.Exists(Path.Combine(_sandbox, "wiki", "todo")));
    }

    [TestMethod]
    public async Task InvalidEnvironmentVaultDoesNotFallBackToAppPreference()
    {
        var appVault = CreateVault("app", "App preference");
        CreateAppState(appVault);
        var invalidVault = Path.Combine(_sandbox, "nonexistent-environment-target");

        var result = await RunCliAsync(
            new Dictionary<string, string?> { ["GLASSWORK_VAULT"] = invalidVault },
            "vault", "resolve", "--json");

        Assert.AreEqual(6, result.ExitCode);
        using var document = JsonDocument.Parse(result.StandardOutput);
        Assert.AreEqual("vault_not_configured", document.RootElement.GetProperty("error").GetProperty("code").GetString());
        StringAssert.Contains(document.RootElement.GetProperty("error").GetProperty("message").GetString()!, invalidVault);
    }

    [TestMethod]
    public async Task EnvironmentVaultPrecedesSavedPreferenceAndSavedPreferenceRemainsFallback()
    {
        var appVault = CreateVault("app", "App preference");
        var environmentVault = CreateVault("environment", "Environment target");
        CreateAppState(appVault);

        var fromEnvironment = await RunCliAsync(
            new Dictionary<string, string?> { ["GLASSWORK_VAULT"] = environmentVault },
            "vault", "resolve", "--json");
        var fromAppPreference = await RunCliAsync("vault", "resolve", "--json");

        Assert.AreEqual(0, fromEnvironment.ExitCode, fromEnvironment.StandardError);
        Assert.AreEqual(0, fromAppPreference.ExitCode, fromAppPreference.StandardError);
        using var environmentDocument = JsonDocument.Parse(fromEnvironment.StandardOutput);
        using var appDocument = JsonDocument.Parse(fromAppPreference.StandardOutput);
        Assert.AreEqual(Path.GetFullPath(environmentVault), environmentDocument.RootElement.GetProperty("vault").GetString());
        Assert.AreEqual(Path.GetFullPath(appVault), appDocument.RootElement.GetProperty("vault").GetString());
    }

    [TestMethod]
    public async Task StaleNotesUpdateReturnsConflictWithoutOverwritingNewerContent()
    {
        var vaultRoot = CreateVaultWithTask();
        var read = await RunCliAsync("task", "read", "process-task", "--vault", vaultRoot, "--json");
        using var readDocument = JsonDocument.Parse(read.StandardOutput);
        var staleRevision = readDocument.RootElement.GetProperty("task").GetProperty("resourceRevision").GetString()!;
        var vault = new VaultService(Path.Combine(vaultRoot, "wiki", "todo"));
        var newer = vault.Load("process-task")!;
        newer.Notes = "Newer external Notes";
        vault.Save(newer);

        var result = await RunCliAsync(
            "task", "notes-update", "process-task",
            "--value", "Stale CLI Notes",
            "--if-revision", staleRevision,
            "--mutation-id", "cli-stale-write",
            "--vault", vaultRoot,
            "--json");

        Assert.AreEqual(5, result.ExitCode);
        Assert.AreEqual(string.Empty, result.StandardError);
        using var resultDocument = JsonDocument.Parse(result.StandardOutput);
        Assert.AreEqual("conflict", resultDocument.RootElement.GetProperty("error").GetProperty("code").GetString());
        Assert.AreEqual("conflict", resultDocument.RootElement.GetProperty("mutation").GetProperty("outcome").GetString());
        Assert.AreEqual("Newer external Notes", vault.Load("process-task")!.Notes);
    }

    [TestMethod]
    public async Task ExactNotesUpdateReplayDoesNotDuplicateEffects()
    {
        var vaultRoot = CreateVaultWithTask();
        var read = await RunCliAsync("task", "read", "process-task", "--vault", vaultRoot, "--json");
        using var readDocument = JsonDocument.Parse(read.StandardOutput);
        var revision = readDocument.RootElement.GetProperty("task").GetProperty("resourceRevision").GetString()!;
        var command = new[]
        {
            "task", "notes-update", "process-task",
            "--value", "Exactly once",
            "--if-revision", revision,
            "--mutation-id", "cli-replay-write",
            "--append",
            "--vault", vaultRoot,
            "--json",
        };

        var first = await RunCliAsync(command);
        var replay = await RunCliAsync(command);

        Assert.AreEqual(0, first.ExitCode, first.StandardError);
        Assert.AreEqual(0, replay.ExitCode, replay.StandardError);
        using var replayDocument = JsonDocument.Parse(replay.StandardOutput);
        var mutation = replayDocument.RootElement.GetProperty("mutation");
        Assert.AreEqual("applied", mutation.GetProperty("outcome").GetString());
        Assert.IsTrue(mutation.GetProperty("replayed").GetBoolean());
        var notes = new VaultService(Path.Combine(vaultRoot, "wiki", "todo")).Load("process-task")!.Notes;
        Assert.AreEqual("Existing Notes\n\nExactly once", notes);
    }

    [TestMethod]
    public async Task MissingMutationPreconditionIsStructuredAndHasNoDiagnosticStdoutNoise()
    {
        var vaultRoot = CreateVaultWithTask();
        var result = await RunCliAsync(
            "task", "notes-update", "process-task",
            "--value", "Should not write",
            "--mutation-id", "missing-revision",
            "--vault", vaultRoot,
            "--json");

        Assert.AreEqual(3, result.ExitCode);
        Assert.AreEqual(string.Empty, result.StandardError);
        using var document = JsonDocument.Parse(result.StandardOutput);
        Assert.AreEqual("precondition_required", document.RootElement.GetProperty("error").GetProperty("code").GetString());
        Assert.AreEqual("Existing Notes", new VaultService(Path.Combine(vaultRoot, "wiki", "todo")).Load("process-task")!.Notes);
    }

    [TestMethod]
    public async Task TaskIdCannotBeUsedAsAPath()
    {
        var vaultRoot = CreateVaultWithTask();
        var result = await RunCliAsync("task", "read", "../process-task", "--vault", vaultRoot, "--json");

        Assert.AreEqual(3, result.ExitCode);
        using var document = JsonDocument.Parse(result.StandardOutput);
        Assert.AreEqual("invalid_input", document.RootElement.GetProperty("error").GetProperty("code").GetString());
    }

    private Task<CliResult> RunCliAsync(params string[] arguments) =>
        RunCliAsync(new Dictionary<string, string?>(), arguments);

    private async Task<CliResult> RunCliAsync(
        IReadOnlyDictionary<string, string?> environment,
        params string[] arguments)
    {
        var repoRoot = FindRepositoryRoot();
        var configuration = new DirectoryInfo(AppContext.BaseDirectory.TrimEnd(Path.DirectorySeparatorChar)).Parent!.Name;
        var assemblyPath = Path.Combine(
            repoRoot,
            "src",
            "Glasswork.Cli",
            "bin",
            configuration,
            "net10.0",
            "Glasswork.Cli.dll");
        Assert.IsTrue(File.Exists(assemblyPath), $"CLI assembly was not built: {assemblyPath}");

        var startInfo = new ProcessStartInfo("dotnet")
        {
            WorkingDirectory = repoRoot,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
        };
        startInfo.ArgumentList.Add(assemblyPath);
        foreach (var argument in arguments)
            startInfo.ArgumentList.Add(argument);

        startInfo.Environment.Remove("GLASSWORK_VAULT");
        startInfo.Environment["LOCALAPPDATA"] = _sandbox;
        startInfo.Environment["USERPROFILE"] = _sandbox;
        startInfo.Environment["HOME"] = _sandbox;
        startInfo.Environment["APPDATA"] = _sandbox;
        startInfo.Environment["XDG_DATA_HOME"] = Path.Combine(_sandbox, "data");
        foreach (var (name, value) in environment)
        {
            if (value is null)
                startInfo.Environment.Remove(name);
            else
                startInfo.Environment[name] = value;
        }

        using var process = Process.Start(startInfo)!;
        var stdout = process.StandardOutput.ReadToEndAsync();
        var stderr = process.StandardError.ReadToEndAsync();
        await process.WaitForExitAsync();
        return new CliResult(process.ExitCode, await stdout, await stderr);
    }

    private string CreateVaultWithTask()
        => CreateVault("vault", "Process task");

    private string CreateVault(string name, string title)
    {
        var root = Path.Combine(_sandbox, name);
        var taskDirectory = Path.Combine(root, "wiki", "todo");
        var vault = new VaultService(taskDirectory);
        vault.Save(new GlassworkTask
        {
            Id = "process-task",
            Title = title,
            Description = "Stable Description",
            Notes = "Existing Notes",
            Subtasks = [new SubTask { Text = "Preserve this" }],
        });
        return root;
    }

    private string CreateAppState(string vaultPath)
    {
        var path = OperatingSystem.IsWindows()
            ? Path.Combine(_sandbox, "Glasswork", "ui-state.json")
            : Path.Combine(_sandbox, "data", "Glasswork", "ui-state.json");
        var state = new JsonFileUiStateService(path);
        state.Set(VaultDiscovery.VaultPathKey, vaultPath);
        state.Save();
        return path;
    }

    private static string FindRepositoryRoot()
    {
        for (var directory = new DirectoryInfo(AppContext.BaseDirectory); directory is not null; directory = directory.Parent)
        {
            if (File.Exists(Path.Combine(directory.FullName, "Glasswork.slnx")))
                return directory.FullName;
        }

        throw new DirectoryNotFoundException("Could not locate the Glasswork repository root.");
    }

    private sealed record CliResult(int ExitCode, string StandardOutput, string StandardError);
}
