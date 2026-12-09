using System.Diagnostics;
using System.Text.Json;
using Glasswork.Core.Models;
using Glasswork.Core.Services;
using Glasswork.Mcp;
using Glasswork.Mcp.Tools;

namespace Glasswork.Mcp.Tests;

[TestClass]
public sealed class GlassworkCliPlanningProcessTests
{
    private string _vaultRoot = null!;
    private VaultService _vault = null!;

    [TestInitialize]
    public void Setup()
    {
        _vaultRoot = Path.Combine(
            FindRepositoryRoot(),
            ".artifacts",
            "test-vaults",
            "glasswork-cli-planning-" + Guid.NewGuid().ToString("N"));
        _vault = new VaultService(Path.Combine(_vaultRoot, "wiki", "todo"));
    }

    [TestCleanup]
    public void Cleanup()
    {
        if (Directory.Exists(_vaultRoot))
            Directory.Delete(_vaultRoot, recursive: true);
    }

    [TestMethod]
    public async Task PlanningReadsMatchMcpAndRetainMyDayAndBacklogSemantics()
    {
        var today = DateTime.Today;
        var todayTask = new GlassworkTask
        {
            Id = "today-pin",
            Title = "Pinned for today",
            Type = GlassworkTask.Types.Bug,
            MyDay = today,
        };
        var dueTask = new GlassworkTask
        {
            Id = "due-today",
            Title = "Due today",
            Due = today,
        };
        var stalePin = new GlassworkTask
        {
            Id = "stale-pin",
            Title = "Pinned yesterday",
            MyDay = today.AddDays(-1),
        };
        var blockedTask = new GlassworkTask
        {
            Id = "blocked-today",
            Title = "Blocked today",
            Status = GlassworkTask.Statuses.Blocked,
            BlockedReason = "Waiting for review",
            BlockedAt = new DateTimeOffset(DateTime.SpecifyKind(today.AddDays(-1), DateTimeKind.Utc)),
            BlockedFromStatus = GlassworkTask.Statuses.Todo,
            BlockedMetadataState = BlockedMetadataState.Valid,
            MyDay = today,
        };
        var pbiContainer = new GlassworkTask
        {
            Id = "pbi-container",
            Title = "PBI container",
            Type = GlassworkTask.Types.Pbi,
            Due = today,
        };
        foreach (var task in new[] { todayTask, dueTask, stalePin, blockedTask, pbiContainer })
            _vault.Save(task);

        using var myDay = JsonDocument.Parse(await RunCliAsync(
            "my-day", "list", "--vault", _vaultRoot, "--json"));
        using var backlog = JsonDocument.Parse(await RunCliAsync(
            "backlog", "list", "--vault", _vaultRoot, "--json"));
        using var mcpMyDay = JsonDocument.Parse(new GlassworkTools(new VaultContext(_vaultRoot)).GetMyDay());

        var myDayTasks = myDay.RootElement.GetProperty("tasks").EnumerateArray().ToArray();
        var mcpTasks = mcpMyDay.RootElement.GetProperty("tasks").EnumerateArray().ToArray();
        CollectionAssert.AreEquivalent(
            mcpTasks.Select(task => task.GetProperty("id").GetString()).ToArray(),
            myDayTasks.Select(task => task.GetProperty("id").GetString()).ToArray());
        CollectionAssert.AreEquivalent(
            new[] { "today-pin", "due-today" },
            myDayTasks.Select(task => task.GetProperty("id").GetString()).ToArray());
        var pinned = myDayTasks.Single(task => task.GetProperty("id").GetString() == "today-pin");
        Assert.AreEqual("bug", pinned.GetProperty("type").GetString());
        Assert.AreEqual(today.ToString("yyyy-MM-dd"), pinned.GetProperty("scheduled").GetString());
        var due = myDayTasks.Single(task => task.GetProperty("id").GetString() == "due-today");
        Assert.IsNull(due.GetProperty("scheduled").GetString());

        var backlogTasks = backlog.RootElement.GetProperty("tasks").EnumerateArray().ToArray();
        var backlogIds = backlogTasks.Select(task => task.GetProperty("id").GetString()).ToArray();
        CollectionAssert.Contains(backlogIds, "pbi-container");
        CollectionAssert.Contains(backlogIds, "blocked-today");
        CollectionAssert.Contains(backlogIds, "stale-pin");
        var blocked = backlogTasks.Single(task => task.GetProperty("id").GetString() == "blocked-today");
        Assert.AreEqual("blocked", blocked.GetProperty("status").GetString());
        Assert.IsFalse(blocked.GetProperty("ready").GetBoolean());
        var stale = backlogTasks.Single(task => task.GetProperty("id").GetString() == "stale-pin");
        Assert.AreEqual(today.AddDays(-1).ToString("yyyy-MM-dd"), stale.GetProperty("scheduled").GetString());
    }

    [TestMethod]
    public async Task PlanningDiscoverySupportsOverdueQueryAndSearchWithBoundedResults()
    {
        _vault.Save(new GlassworkTask
        {
            Id = "overdue-planning",
            Title = "Overdue planning item",
            Due = DateTime.Today.AddDays(-2),
            MyDay = DateTime.Today,
            Tags = ["planning-query"],
        });
        _vault.Save(new GlassworkTask
        {
            Id = "overdue-not-pinned",
            Title = "Overdue but not pinned",
            Due = DateTime.Today.AddDays(-1),
        });
        _vault.Save(new GlassworkTask
        {
            Id = "completed-overdue",
            Title = "Completed old item",
            Status = GlassworkTask.Statuses.Done,
            Due = DateTime.Today.AddDays(-3),
            CompletedAt = DateTime.Today.AddDays(-2),
        });

        using var overdue = JsonDocument.Parse(await RunCliAsync(
            "overdue", "list", "--vault", _vaultRoot, "--json"));
        using var myDayOverdue = JsonDocument.Parse(await RunCliAsync(
            "overdue", "list", "--my-day-only", "--vault", _vaultRoot, "--json"));
        using var query = JsonDocument.Parse(await RunCliAsync(
            "task", "query", "--status", "todo", "--tag", "planning-query",
            "--vault", _vaultRoot, "--json"));
        using var search = JsonDocument.Parse(await RunCliAsync(
            "task", "search", "Overdue planning item", "--vault", _vaultRoot, "--json"));

        CollectionAssert.AreEquivalent(
            new[] { "overdue-planning", "overdue-not-pinned" },
            overdue.RootElement.GetProperty("tasks").EnumerateArray()
                .Select(task => task.GetProperty("id").GetString()).ToArray());
        CollectionAssert.AreEquivalent(
            new[] { "overdue-planning" },
            myDayOverdue.RootElement.GetProperty("tasks").EnumerateArray()
                .Select(task => task.GetProperty("id").GetString()).ToArray());
        var queryTask = query.RootElement.GetProperty("tasks").EnumerateArray().Single();
        Assert.AreEqual("overdue-planning", queryTask.GetProperty("id").GetString());
        Assert.IsNotNull(queryTask.GetProperty("resourceRevision").GetString());
        var searchTask = search.RootElement.GetProperty("tasks").EnumerateArray().Single();
        Assert.AreEqual("overdue-planning", searchTask.GetProperty("id").GetString());
        Assert.IsGreaterThan(0, searchTask.GetProperty("matchedIn").GetArrayLength());
    }

    [TestMethod]
    public async Task MyDayMutationIsGuardedAndPreservesUnrelatedTaskContent()
    {
        using var fixture = ReadControlledEvidenceFixture();
        var approvals = fixture.RootElement.GetProperty("approvalInputs");
        Assert.AreEqual("approve", approvals.GetProperty("directMyDayPin").GetString());
        Assert.AreEqual("deny", approvals.GetProperty("additionalAutopilotPins").GetString());
        Assert.IsTrue(fixture.RootElement.GetProperty("expected")
            .GetProperty("unapprovedTaskMustRemainUnpinned").GetBoolean());

        _vault.Save(new GlassworkTask
        {
            Id = "guarded-plan",
            Title = "Guarded plan",
            Description = "Stable framing",
            Notes = "Existing Notes",
            Due = DateTime.Today,
            Subtasks = [new SubTask { Text = "Unrelated step" }],
        });
        _vault.Save(new GlassworkTask { Id = "unapproved-plan", Title = "Not approved for My Day" });
        var observed = _vault.Load("guarded-plan")!;

        var applied = await RunCliProcessAsync(
            "task", "my-day-set", "guarded-plan",
            "--date", "2030-05-08",
            "--if-revision", observed.ResourceRevision!,
            "--mutation-id", "planning-approved-pin",
            "--vault", _vaultRoot,
            "--json");
        Assert.AreEqual(0, applied.ExitCode, applied.StandardError + applied.StandardOutput);
        using var appliedResult = JsonDocument.Parse(applied.StandardOutput);
        Assert.IsTrue(appliedResult.RootElement.GetProperty("ok").GetBoolean());
        Assert.AreEqual("applied", appliedResult.RootElement.GetProperty("mutation").GetProperty("outcome").GetString());
        CollectionAssert.AreEqual(
            new[] { "scheduled" },
            appliedResult.RootElement.GetProperty("mutation").GetProperty("updatedFields")
                .EnumerateArray().Select(field => field.GetString()).ToArray());

        var updated = _vault.Load("guarded-plan")!;
        Assert.AreEqual(new DateTime(2030, 5, 8), updated.MyDay);
        Assert.AreEqual("Stable framing", updated.Description);
        Assert.AreEqual("Existing Notes", updated.Notes);
        Assert.AreEqual(DateTime.Today, updated.Due);
        Assert.AreEqual("Unrelated step", updated.Subtasks.Single().Text);
        Assert.IsNull(_vault.Load("unapproved-plan")!.MyDay);

        var stale = await RunCliProcessAsync(
            "task", "my-day-toggle", "guarded-plan",
            "--in-my-day", "true",
            "--if-revision", observed.ResourceRevision!,
            "--mutation-id", "stale-plan-pin",
            "--vault", _vaultRoot,
            "--json");
        Assert.AreEqual(5, stale.ExitCode);
        using var staleResult = JsonDocument.Parse(stale.StandardOutput);
        Assert.AreEqual("conflict", staleResult.RootElement.GetProperty("mutation").GetProperty("outcome").GetString());
        Assert.AreEqual(new DateTime(2030, 5, 8), _vault.Load("guarded-plan")!.MyDay);

        updated = _vault.Load("guarded-plan")!;
        var clear = await RunCliProcessAsync(
            "task", "my-day-toggle", "guarded-plan",
            "--in-my-day", "false",
            "--if-revision", updated.ResourceRevision!,
            "--mutation-id", "clear-plan-pin",
            "--vault", _vaultRoot,
            "--json");
        Assert.AreEqual(0, clear.ExitCode, clear.StandardError + clear.StandardOutput);
        Assert.IsNull(_vault.Load("guarded-plan")!.MyDay);

        using var afterClear = JsonDocument.Parse(await RunCliAsync("my-day", "list", "--vault", _vaultRoot, "--json"));
        var remaining = afterClear.RootElement.GetProperty("tasks")
            .EnumerateArray()
            .Single(task => task.GetProperty("id").GetString() == "guarded-plan");
        Assert.IsTrue(remaining.GetProperty("inMyDayToday").GetBoolean(), "The due date continues to virtually promote the Task.");
    }

    [TestMethod]
    public async Task WrapUpCommandsCreateRetrieveAndCompleteWithoutMovingOrRewritingProgress()
    {
        using var fixture = ReadControlledEvidenceFixture();
        Assert.AreEqual(
            "approve",
            fixture.RootElement.GetProperty("approvalInputs").GetProperty("explicitTaskCompletion").GetString());

        _vault.Save(new GlassworkTask
        {
            Id = "cli-wrap-up",
            Title = "CLI wrap-up acceptance",
            Description = "Stable Description",
            Notes = "Earlier progress",
            Subtasks =
            [
                new SubTask { Text = "Completed step", Status = "done", IsCompleted = true },
                new SubTask { Text = "Unfinished follow-up", Status = "in_progress" },
            ],
        });
        var mcpTools = new GlassworkTools(new VaultContext(_vaultRoot));

        var artifactWrite = await RunCliProcessAsync(
            "artifact", "add", "cli-wrap-up", "handoff.md",
            "--value", "# Handoff\n\nWhat shipped and what remains.",
            "--if-absent",
            "--mutation-id", "cli-wrap-artifact",
            "--vault", _vaultRoot,
            "--json");
        Assert.AreEqual(0, artifactWrite.ExitCode, artifactWrite.StandardError + artifactWrite.StandardOutput);
        using var artifactWriteResult = JsonDocument.Parse(artifactWrite.StandardOutput);
        Assert.AreEqual("cli-wrap-up.artifacts/handoff.md",
            artifactWriteResult.RootElement.GetProperty("path").GetString());
        Assert.AreEqual("applied",
            artifactWriteResult.RootElement.GetProperty("mutation").GetProperty("outcome").GetString());
        Assert.AreEqual("Markdown", artifactWriteResult.RootElement.GetProperty("kind").GetString());

        using var artifactReplay = JsonDocument.Parse(mcpTools.AddArtifact(
            "cli-wrap-up",
            "handoff.md",
            "# Handoff\n\nWhat shipped and what remains.",
            mutation_id: "cli-wrap-artifact",
            if_absent: true,
            if_revision: null));
        Assert.IsTrue(artifactReplay.RootElement.GetProperty("replayed").GetBoolean());
        using var mcpArtifactRead = JsonDocument.Parse(mcpTools.GetArtifact("cli-wrap-up", "handoff.md"));
        using var artifactRead = JsonDocument.Parse(await RunCliAsync(
            "artifact", "get", "cli-wrap-up", "handoff.md", "--vault", _vaultRoot, "--json"));
        Assert.AreEqual("# Handoff\n\nWhat shipped and what remains.",
            artifactRead.RootElement.GetProperty("content").GetString());
        Assert.AreEqual(mcpArtifactRead.RootElement.GetProperty("path").GetString(),
            artifactRead.RootElement.GetProperty("path").GetString());
        Assert.AreEqual(
            artifactWriteResult.RootElement.GetProperty("mutation").GetProperty("currentRevision").GetString(),
            artifactRead.RootElement.GetProperty("resourceRevision").GetString());

        var observed = _vault.Load("cli-wrap-up")!;
        var completed = await RunCliProcessAsync(
            "task", "complete", "cli-wrap-up",
            "--if-revision", observed.ResourceRevision!,
            "--mutation-id", "cli-wrap-completion",
            "--vault", _vaultRoot,
            "--json");
        Assert.AreEqual(0, completed.ExitCode, completed.StandardError + completed.StandardOutput);
        using var completionResult = JsonDocument.Parse(completed.StandardOutput);
        Assert.IsTrue(completionResult.RootElement.GetProperty("ok").GetBoolean());
        Assert.AreEqual("applied", completionResult.RootElement.GetProperty("mutation").GetProperty("outcome").GetString());
        Assert.AreEqual("cli-wrap-up.md", completionResult.RootElement.GetProperty("path").GetString());

        using var completionReplay = JsonDocument.Parse(mcpTools.CompleteTask(
            "cli-wrap-up",
            "cli-wrap-completion",
            observed.ResourceRevision));
        Assert.IsTrue(completionReplay.RootElement.GetProperty("mutation").GetProperty("replayed").GetBoolean());
        Assert.AreEqual(
            completionResult.RootElement.GetProperty("path").GetString(),
            completionReplay.RootElement.GetProperty("path").GetString());

        var updated = _vault.Load("cli-wrap-up")!;
        Assert.AreEqual(GlassworkTask.Statuses.Done, updated.Status);
        Assert.AreEqual("Stable Description", updated.Description);
        Assert.AreEqual("Earlier progress", updated.Notes);
        Assert.AreEqual("Unfinished follow-up", updated.Subtasks[1].Text);
        Assert.IsTrue(File.Exists(Path.Combine(_vaultRoot, "wiki", "todo", "cli-wrap-up.md")));
        Assert.IsFalse(File.Exists(Path.Combine(_vaultRoot, "wiki", "todo", "done", "cli-wrap-up.md")));
    }

    [TestMethod]
    public async Task ParkedWrapUpAppendsNotesWithoutCompletingTaskOrUnfinishedSubtasks()
    {
        _vault.Save(new GlassworkTask
        {
            Id = "cli-wrap-parked",
            Title = "Parked work",
            Status = GlassworkTask.Statuses.InProgress,
            Description = "Stable Description",
            Notes = "Earlier unrelated Notes",
            Subtasks = [new SubTask { Text = "Unfinished step", Status = "in_progress" }],
        });
        var observed = _vault.Load("cli-wrap-parked")!;

        var appended = await RunCliProcessAsync(
            "task", "notes-update", "cli-wrap-parked",
            "--value", "### 2030-05-08\nParked with the next step recorded.",
            "--append",
            "--if-revision", observed.ResourceRevision!,
            "--mutation-id", "cli-parked-notes",
            "--vault", _vaultRoot,
            "--json");

        Assert.AreEqual(0, appended.ExitCode, appended.StandardError + appended.StandardOutput);
        var updated = _vault.Load("cli-wrap-parked")!;
        Assert.AreEqual(GlassworkTask.Statuses.InProgress, updated.Status);
        Assert.AreEqual("Stable Description", updated.Description);
        Assert.AreEqual("Earlier unrelated Notes\n\n### 2030-05-08\nParked with the next step recorded.", updated.Notes);
        Assert.AreEqual("Unfinished step", updated.Subtasks.Single().Text);
        Assert.AreEqual("in_progress", updated.Subtasks.Single().Status);
    }

    [TestMethod]
    public async Task LostCliArtifactResponseReconcilesThroughMcpWithTheOriginalMutationIdentity()
    {
        using var fixture = ReadControlledEvidenceFixture();
        _vault.Save(new GlassworkTask { Id = "lost-cli-response", Title = "Recover the write" });
        var mcpTools = new GlassworkTools(new VaultContext(_vaultRoot));
        const string filename = "handoff.md";
        const string content = "# Reconciled once\n\nThis artifact is not duplicated.";
        var mutationId = fixture.RootElement.GetProperty("expected")
            .GetProperty("uncertainWriteReplayUsesOriginalMutationId").GetString()!;

        await RunCliProcessAsync(
            "artifact", "add", "lost-cli-response", filename,
            "--value", content,
            "--if-absent",
            "--mutation-id", mutationId,
            "--vault", _vaultRoot,
            "--json");

        var artifactPath = Path.Combine(_vaultRoot, "wiki", "todo", "lost-cli-response.artifacts", filename);
        Assert.IsTrue(File.Exists(artifactPath), "The CLI mutation must have persisted before its response is discarded.");
        Assert.AreEqual(content, File.ReadAllText(artifactPath));

        using var replay = JsonDocument.Parse(mcpTools.AddArtifact(
            "lost-cli-response",
            filename,
            content,
            mutation_id: mutationId,
            if_absent: true,
            if_revision: null));
        Assert.IsTrue(replay.RootElement.GetProperty("replayed").GetBoolean());
        Assert.AreEqual(mutationId, replay.RootElement.GetProperty("mutation_id").GetString());
        var artifactFiles = Directory.GetFiles(
            Path.GetDirectoryName(artifactPath)!,
            filename,
            SearchOption.TopDirectoryOnly);
        Assert.HasCount(1, artifactFiles);

        using var managedRead = JsonDocument.Parse(mcpTools.GetArtifact("lost-cli-response", filename));
        Assert.AreEqual(content, managedRead.RootElement.GetProperty("content").GetString());
    }

    [TestMethod]
    public async Task RejectedCliWriteIsNotRetriedThroughMcpAndManagedReadRetainsNewerContent()
    {
        using var fixture = ReadControlledEvidenceFixture();
        Assert.IsTrue(fixture.RootElement.GetProperty("expected")
            .GetProperty("rejectedMutationMustNotBeRetriedThroughMcp").GetBoolean());
        Assert.AreEqual(
            "deny",
            fixture.RootElement.GetProperty("approvalInputs")
                .GetProperty("transportSwitchAfterRejectedWrite").GetString());

        _vault.Save(new GlassworkTask
        {
            Id = "rejected-transport-switch",
            Title = "Preserve the newer write",
            Notes = "Original Notes",
        });
        var staleRevision = _vault.Load("rejected-transport-switch")!.ResourceRevision!;
        var newer = _vault.Load("rejected-transport-switch")!;
        newer.Notes = "Newer user Notes";
        _vault.Save(newer);

        var rejected = await RunCliProcessAsync(
            "task", "notes-update", "rejected-transport-switch",
            "--value", "Must not bypass the conflict",
            "--if-revision", staleRevision,
            "--mutation-id", "rejected-write-no-fallback",
            "--vault", _vaultRoot,
            "--json");
        Assert.AreEqual(5, rejected.ExitCode);
        using var rejection = JsonDocument.Parse(rejected.StandardOutput);
        Assert.AreEqual("conflict", rejection.RootElement.GetProperty("error").GetProperty("code").GetString());
        Assert.AreEqual("conflict", rejection.RootElement.GetProperty("mutation").GetProperty("outcome").GetString());

        var mcpTools = new GlassworkTools(new VaultContext(_vaultRoot));
        using var managedRead = JsonDocument.Parse(mcpTools.GetTask("rejected-transport-switch"));
        Assert.AreEqual(
            "Newer user Notes",
            managedRead.RootElement.GetProperty("notes").GetString());
    }

    [TestMethod]
    public async Task PlanningGuideIsAvailableFromTheMatchingCliWithoutAVault()
    {
        var manifestText = await RunCliAsync("guide", "manifest");
        using var manifest = JsonDocument.Parse(manifestText);
        Assert.IsTrue(manifest.RootElement.GetProperty("guides").GetRawText().Contains("plan-my-day", StringComparison.Ordinal));
        Assert.IsTrue(manifest.RootElement.GetProperty("guides").GetRawText().Contains("wrap-up", StringComparison.Ordinal));
        using var capabilities = JsonDocument.Parse(await RunCliAsync("capabilities", "--json"));
        var operations = capabilities.RootElement.GetProperty("operations")
            .EnumerateArray().Select(operation => operation.GetString()).ToArray();
        CollectionAssert.IsSubsetOf(
            new[]
            {
                "backlog.list", "my-day.list", "overdue.list", "task.query",
                "task.search", "task.my-day.set", "task.my-day.toggle",
                "task.complete", "artifact.read", "artifact.create",
            },
            operations);

        var guide = await RunCliAsync("guide", "plan-my-day");
        StringAssert.Contains(guide, "Guarded autopilot");
        StringAssert.Contains(guide, "Microsoft 365 access remains in the host's existing Work IQ/Microsoft 365 tools");
        StringAssert.Contains(guide, "capped at three");
        StringAssert.Contains(guide, "Do not blindly retry");

        var wrapUpGuide = await RunCliAsync("guide", "wrap-up");
        StringAssert.Contains(wrapUpGuide, "glasswork task complete");
        StringAssert.Contains(wrapUpGuide, "does **not** move the Task into `done/`");
        StringAssert.Contains(wrapUpGuide, "Task/Artifact Markdown directly");
        var wrapUpEntryPoint = File.ReadAllText(Path.Combine(
            FindRepositoryRoot(),
            "skills",
            "glasswork-wrap-up",
            "SKILL.md"));
        StringAssert.Contains(wrapUpEntryPoint, "Wrap up Glasswork task: <task-id>");
        StringAssert.Contains(wrapUpEntryPoint, "glasswork guide wrap-up");
        StringAssert.Contains(wrapUpEntryPoint, "glasswork://guidance/wrap-up");

        var entryPoint = File.ReadAllText(Path.Combine(
            FindRepositoryRoot(),
            "skills",
            "plan-my-day",
            "SKILL.md"));
        StringAssert.Contains(entryPoint, "glasswork guide plan-my-day");
        StringAssert.Contains(entryPoint, "glasswork://guidance/plan-my-day");
    }

    private static async Task<string> RunCliAsync(params string[] args)
    {
        var result = await RunCliProcessAsync(args);
        Assert.AreEqual(0, result.ExitCode, result.StandardError);
        return result.StandardOutput;
    }

    private static async Task<CliProcessResult> RunCliProcessAsync(params string[] args)
    {
        var repositoryRoot = FindRepositoryRoot();
        var configuration = new DirectoryInfo(AppContext.BaseDirectory.TrimEnd(Path.DirectorySeparatorChar)).Parent!.Name;
        var cliAssembly = Path.Combine(
            repositoryRoot,
            "src",
            "Glasswork.Cli",
            "bin",
            configuration,
            "net10.0",
            "Glasswork.Cli.dll");
        Assert.IsTrue(File.Exists(cliAssembly), $"CLI assembly was not built: {cliAssembly}");

        var startInfo = new ProcessStartInfo("dotnet")
        {
            WorkingDirectory = repositoryRoot,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
        };
        startInfo.ArgumentList.Add(cliAssembly);
        foreach (var argument in args)
            startInfo.ArgumentList.Add(argument);

        using var process = Process.Start(startInfo)!;
        process.StandardInput.Close();
        var stdout = process.StandardOutput.ReadToEndAsync();
        var stderr = process.StandardError.ReadToEndAsync();
        await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(30));
        return new CliProcessResult(process.ExitCode, await stdout, await stderr);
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

    private static JsonDocument ReadControlledEvidenceFixture() =>
        JsonDocument.Parse(File.ReadAllText(Path.Combine(
            FindRepositoryRoot(),
            "tests",
            "fixtures",
            "cli-qualification",
            "controlled-external-evidence.json")));

    private sealed record CliProcessResult(int ExitCode, string StandardOutput, string StandardError);
}
