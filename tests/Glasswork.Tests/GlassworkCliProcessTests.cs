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
                "task.status.update", "subtask.create", "subtask.status.update",
                "backlog.list", "my-day.list", "overdue.list", "task.query",
                "task.create", "task.link.add", "task.ado.reconcile",
                "task.my-day.set", "task.my-day.toggle", "task.update", "task.complete",
                "artifact.read", "artifact.create", "vault.resolve"
            },
            supported);
        var guarantees = document.RootElement.GetProperty("managedWriteGuarantees")
            .EnumerateArray()
            .Select(guarantee => guarantee.GetString())
            .ToArray();
        CollectionAssert.IsSubsetOf(
            new[]
            {
                "resource_revisions",
                "client_mutation_ids",
                "creation_if_absent",
                "guarded_updates",
                "idempotent_replay",
                "self_write_tracking",
                "authoritative_ado_reconciliation",
            },
            guarantees);

        var guide = await RunCliAsync("guide", "bootstrap");
        Assert.AreEqual(0, guide.ExitCode, guide.StandardError);
        StringAssert.Contains(guide.StandardOutput, "Prefer the installed `glasswork` CLI");
        StringAssert.Contains(guide.StandardOutput, "glasswork task read");
        StringAssert.Contains(guide.StandardOutput, "glasswork guide sprint-import");
        Assert.AreEqual(string.Empty, guide.StandardError);

        var startResumeGuide = await RunCliAsync("guide", "task-start-resume");
        Assert.AreEqual(0, startResumeGuide.ExitCode, startResumeGuide.StandardError);
        StringAssert.Contains(startResumeGuide.StandardOutput, "glasswork task context");
        StringAssert.Contains(startResumeGuide.StandardOutput, "Resource Revision");
        StringAssert.Contains(startResumeGuide.StandardOutput, "Resuming does not recreate completed Subtasks");
        var sprintGuide = await RunCliAsync("guide", "sprint-import");
        Assert.AreEqual(0, sprintGuide.ExitCode, sprintGuide.StandardError);
        StringAssert.Contains(sprintGuide.StandardOutput, "primary ADO identity");
        StringAssert.Contains(sprintGuide.StandardOutput, "resource_revision");
        StringAssert.Contains(sprintGuide.StandardOutput, "AUTHORIZED_AUTONOMOUS_RECONCILIATION");
        StringAssert.Contains(sprintGuide.StandardOutput, "repeat imports");
        Assert.IsFalse(sprintGuide.StandardOutput.Contains("edit the frontmatter", StringComparison.OrdinalIgnoreCase));
        Assert.AreEqual(string.Empty, sprintGuide.StandardError);

        var canonicalSkill = File.ReadAllText(Path.Combine(
            FindRepositoryRoot(),
            "skills",
            "glasswork",
            "SKILL.md"));
        StringAssert.Contains(canonicalSkill, "glasswork guide sprint-import");
        StringAssert.Contains(canonicalSkill, "glasswork://guidance/sprint-import");
        Assert.IsFalse(canonicalSkill.Contains("Promotions to done", StringComparison.Ordinal));
        Assert.IsFalse(canonicalSkill.Contains("in-place frontmatter edit", StringComparison.Ordinal));

        var manifest = await RunCliAsync("guide", "manifest");
        Assert.AreEqual(0, manifest.ExitCode, manifest.StandardError);
        using var manifestDocument = JsonDocument.Parse(manifest.StandardOutput);
        Assert.AreEqual("glasswork-cli", manifestDocument.RootElement.GetProperty("provider").GetString());
        Assert.AreEqual(version.StandardOutput.Trim(), manifestDocument.RootElement.GetProperty("version").GetString());
        StringAssert.Contains(manifestDocument.RootElement.GetProperty("guides").ToString(), "task-start-resume");
        StringAssert.Contains(manifestDocument.RootElement.GetProperty("guides").ToString(), "sprint-import");
        StringAssert.Contains(manifestDocument.RootElement.GetProperty("guides").ToString(), "plan-my-day");
    }

    [TestMethod]
    public async Task CanonicalSkillCarriesEveryWorkflowTriggerAndRoutesToComponentGuidance()
    {
        var repoRoot = FindRepositoryRoot();
        var canonicalSkill = File.ReadAllText(Path.Combine(repoRoot, "skills", "glasswork", "SKILL.md"));
        var description = canonicalSkill.Split('\n')
            .Single(line => line.StartsWith("description:", StringComparison.Ordinal));
        var workflows = new[]
        {
            ("task-start-resume", "Start work on Glasswork task: <task-id>"),
            ("task-start-resume", "Resume Glasswork task: <task-id>"),
            ("wrap-up", "Wrap up Glasswork task: <task-id>"),
            ("plan-my-day", "what should I work on today?"),
            ("sprint-import", "Pull my sprint into Glasswork"),
        };

        foreach (var (guideName, trigger) in workflows)
        {
            StringAssert.Contains(description, trigger);
            StringAssert.Contains(canonicalSkill, "glasswork guide " + guideName);
            StringAssert.Contains(canonicalSkill, "glasswork://guidance/" + guideName);
        }

        foreach (var retiredEntryPoint in new[]
        {
            "glasswork-start-work", "glasswork-resume", "glasswork-wrap-up", "plan-my-day", "glasswork-import-sprint",
        })
        {
            Assert.IsFalse(
                Directory.Exists(Path.Combine(repoRoot, "skills", retiredEntryPoint)),
                $"'{retiredEntryPoint}' should be folded into the canonical glasswork skill.");
        }

        Assert.IsFalse(
            Directory.Exists(Path.Combine(repoRoot, ".github", "skills", "glasswork")),
            "The canonical skill is installed into user skill folders, not loaded as a project skill.");
        Assert.DoesNotContain("C:\\Users\\", canonicalSkill, StringComparison.OrdinalIgnoreCase);
        StringAssert.Contains(canonicalSkill, "name: glasswork");
        StringAssert.Contains(canonicalSkill, "glasswork capabilities --json");
        StringAssert.Contains(canonicalSkill, "glasswork://guidance/manifest");

        var manifest = await RunCliAsync("guide", "manifest");
        using var manifestDocument = JsonDocument.Parse(manifest.StandardOutput);
        var packagedGuides = manifestDocument.RootElement.GetProperty("guides")
            .EnumerateArray().Select(guide => guide.GetString()).ToArray();
        foreach (var guideName in workflows.Select(workflow => workflow.Item1).Distinct())
        {
            Assert.IsTrue(packagedGuides.Contains(guideName), $"Installed component does not advertise '{guideName}'.");
            var cliGuide = await RunCliAsync("guide", guideName);
            Assert.AreEqual(0, cliGuide.ExitCode, cliGuide.StandardError);
            Assert.IsFalse(string.IsNullOrWhiteSpace(cliGuide.StandardOutput));
        }
    }

    [TestMethod]
    public async Task ReadTaskReturnsItsResourceRevisionAndSelectedVault()
    {
        var vaultRoot = CreateVaultWithTask();
        var result = await RunCliAsync("task", "read", "process-task", "--vault", vaultRoot, "--json");

        Assert.AreEqual(0, result.ExitCode, result.StandardError + result.StandardOutput);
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

        var result = await RunCliAsync("task", "context", "resume-task", "--depth", "1", "--vault", vaultRoot, "--json");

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
    public async Task TaskDiscoveryReturnsEveryTaskIncludingDoneAndCancelledWithPrimaryLinks()
    {
        var vaultRoot = CreateVault("discovery", "Active item");
        var vault = new VaultService(Path.Combine(vaultRoot, "wiki", "todo"));
        vault.Save(new GlassworkTask
        {
            Id = "done-item",
            Title = "Done item",
            Status = GlassworkTask.Statuses.Done,
            Links = [new TaskLink { Type = TaskLink.Types.Ado, Value = "https://dev.azure.com/org/project/_workitems/edit/42" }],
        });
        var doneDirectory = Path.Combine(vaultRoot, "wiki", "todo", "done");
        Directory.CreateDirectory(doneDirectory);
        File.Move(
            Path.Combine(vaultRoot, "wiki", "todo", "done-item.md"),
            Path.Combine(doneDirectory, "done-item.md"));
        vault.Save(new GlassworkTask
        {
            Id = "cancelled-item",
            Title = "Cancelled item",
            Status = GlassworkTask.Statuses.Cancelled,
            CancellationReason = "No longer needed",
        });
        vault.Save(new GlassworkTask
        {
            Id = "legacy-import",
            Title = "Legacy imported item",
            Description = "ADO 99 — https://dev.azure.com/org/project/_workitems/edit/99",
        });

        var result = await RunCliAsync("task", "list", "--vault", vaultRoot, "--json");

        Assert.AreEqual(0, result.ExitCode, result.StandardError);
        Assert.AreEqual(string.Empty, result.StandardError);
        using var document = JsonDocument.Parse(result.StandardOutput);
        Assert.AreEqual(Path.GetFullPath(vaultRoot), document.RootElement.GetProperty("vault").GetString());
        var tasks = document.RootElement.GetProperty("tasks").EnumerateArray().ToArray();
        CollectionAssert.AreEquivalent(
            new[] { "process-task", "done-item", "cancelled-item", "legacy-import" },
            tasks.Select(task => task.GetProperty("id").GetString()).ToArray());
        var done = tasks.Single(task => task.GetProperty("id").GetString() == "done-item");
        Assert.AreEqual(GlassworkTask.Statuses.Done, done.GetProperty("status").GetString());
        Assert.AreEqual("wiki/todo/done/done-item.md", done.GetProperty("path").GetString());
        Assert.AreEqual(
            "https://dev.azure.com/org/project/_workitems/edit/42",
            done.GetProperty("links")[0].GetProperty("value").GetString());
        Assert.IsFalse(string.IsNullOrWhiteSpace(done.GetProperty("resourceRevision").GetString()));
        var legacy = tasks.Single(task => task.GetProperty("id").GetString() == "legacy-import");
        Assert.AreEqual("Resolved", legacy.GetProperty("primaryAdoIdStatus").GetString());
        Assert.AreEqual(99, legacy.GetProperty("primaryAdoId").GetInt32());
    }

    [TestMethod]
    public async Task ListedArchivedTaskCanBeReadAndLoadedAsContext()
    {
        var vaultRoot = CreateVault("archived-read-context", "Unrelated task");
        var taskDirectory = Path.Combine(vaultRoot, "wiki", "todo");
        var vault = new VaultService(taskDirectory);
        vault.Save(new GlassworkTask
        {
            Id = "archived-item",
            Title = "Archived item",
            Status = GlassworkTask.Statuses.Done,
            Notes = "Completed notes",
        });
        var doneDirectory = Path.Combine(taskDirectory, "done");
        Directory.CreateDirectory(doneDirectory);
        File.Move(
            Path.Combine(taskDirectory, "archived-item.md"),
            Path.Combine(doneDirectory, "archived-item.md"));

        var listed = await RunCliAsync("task", "list", "--vault", vaultRoot, "--json");
        Assert.AreEqual(0, listed.ExitCode, listed.StandardError);
        using var listDocument = JsonDocument.Parse(listed.StandardOutput);
        var archivedEntry = listDocument.RootElement.GetProperty("tasks").EnumerateArray()
            .Single(task => task.GetProperty("id").GetString() == "archived-item");
        Assert.AreEqual("wiki/todo/done/archived-item.md", archivedEntry.GetProperty("path").GetString());

        var read = await RunCliAsync("task", "read", "archived-item", "--vault", vaultRoot, "--json");
        Assert.AreEqual(0, read.ExitCode, read.StandardError + read.StandardOutput);
        using var readDocument = JsonDocument.Parse(read.StandardOutput);
        Assert.AreEqual("Archived item", readDocument.RootElement.GetProperty("task").GetProperty("title").GetString());

        var context = await RunCliAsync("task", "context", "archived-item", "--vault", vaultRoot, "--json");
        Assert.AreEqual(0, context.ExitCode, context.StandardError + context.StandardOutput);
        using var contextDocument = JsonDocument.Parse(context.StandardOutput);
        Assert.AreEqual(
            "Completed notes",
            contextDocument.RootElement.GetProperty("task").GetProperty("notes").GetString());
    }

    [TestMethod]
    public async Task TaskDiscoverySearchesPriorProgress()
    {
        var vaultRoot = Path.Combine(_sandbox, "search-discovery");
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
        vault.Save(new GlassworkTask { Id = "finished-task", Title = "Finished task", Status = GlassworkTask.Statuses.Done });
        vault.Save(new GlassworkTask { Id = "cancelled-task", Title = "Cancelled task", Status = GlassworkTask.Statuses.Cancelled });

        var listed = await RunCliAsync("task", "list", "--vault", vaultRoot, "--json");
        var searched = await RunCliAsync("task", "search", "glacier", "--vault", vaultRoot, "--json");

        Assert.AreEqual(0, listed.ExitCode, listed.StandardError);
        using var listDocument = JsonDocument.Parse(listed.StandardOutput);
        CollectionAssert.AreEquivalent(
            new[] { "searchable-task", "finished-task", "cancelled-task" },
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
    public async Task GuardedCreateUsesStableTaskIdAndExactReplayDoesNotDuplicateImport()
    {
        var vaultRoot = CreateVault("create", "Existing task");
        var fields = JsonSerializer.Serialize(new
        {
            title = "Imported PBI",
            status = "todo",
            priority = "medium",
            type = "pbi",
            due_date = "2026-09-10",
            notes = "Imported from ADO sprint pull.",
            links = new[]
            {
                new
                {
                    type = "ado",
                    value = "https://dev.azure.com/org/project/_workitems/edit/42",
                    label = "ADO 42",
                },
            },
        });
        var command = new[]
        {
            "task", "create", "imported-pbi",
            "--fields-json", fields,
            "--if-absent",
            "--mutation-id", "cli-import-42",
            "--vault", vaultRoot,
            "--json",
        };

        var first = await RunCliAsync(command);
        var replay = await RunCliAsync(command);

        Assert.AreEqual(0, first.ExitCode, first.StandardError);
        Assert.AreEqual(0, replay.ExitCode, replay.StandardError);
        Assert.AreEqual(string.Empty, first.StandardError);
        using var firstDocument = JsonDocument.Parse(first.StandardOutput);
        using var replayDocument = JsonDocument.Parse(replay.StandardOutput);
        Assert.AreEqual(Path.GetFullPath(vaultRoot), firstDocument.RootElement.GetProperty("vault").GetString());
        Assert.AreEqual("applied", firstDocument.RootElement.GetProperty("mutation").GetProperty("outcome").GetString());
        Assert.IsTrue(replayDocument.RootElement.GetProperty("mutation").GetProperty("replayed").GetBoolean());
        var task = new VaultService(Path.Combine(vaultRoot, "wiki", "todo")).Load("imported-pbi")!;
        Assert.AreEqual("pbi", task.Type);
        Assert.AreEqual("2026-09-10", task.Due!.Value.ToString("yyyy-MM-dd"));
        Assert.AreEqual("Imported from ADO sprint pull.", task.Notes);
        Assert.AreEqual(1, task.Links.Count(link => link.Type == TaskLink.Types.Ado));

        var collision = await RunCliAsync(
            "task", "create", "imported-pbi",
            "--fields-json", fields,
            "--if-absent",
            "--mutation-id", "cli-import-42-new-attempt",
            "--vault", vaultRoot,
            "--json");
        Assert.AreEqual(5, collision.ExitCode);
        using var collisionDocument = JsonDocument.Parse(collision.StandardOutput);
        Assert.AreEqual("conflict", collisionDocument.RootElement.GetProperty("error").GetProperty("code").GetString());
        Assert.AreEqual("Imported PBI", task.Title);
    }

    [TestMethod]
    public async Task GuardedCreateRejectsIdCollisionWithArchivedTask()
    {
        var vaultRoot = CreateVault("archived-collision", "Placeholder");
        var vault = new VaultService(Path.Combine(vaultRoot, "wiki", "todo"));
        vault.Save(new GlassworkTask { Id = "stable-id", Title = "Archived owner", Status = GlassworkTask.Statuses.Done });
        var doneDirectory = Path.Combine(vaultRoot, "wiki", "todo", "done");
        Directory.CreateDirectory(doneDirectory);
        File.Move(
            Path.Combine(vaultRoot, "wiki", "todo", "stable-id.md"),
            Path.Combine(doneDirectory, "stable-id.md"));

        var create = await RunCliAsync(
            "task", "create", "stable-id",
            "--fields-json", "{\"title\":\"Unrelated new task\"}",
            "--if-absent",
            "--mutation-id", "cli-archived-collision",
            "--vault", vaultRoot,
            "--json");

        Assert.AreEqual(5, create.ExitCode);
        using var document = JsonDocument.Parse(create.StandardOutput);
        Assert.AreEqual("conflict", document.RootElement.GetProperty("error").GetProperty("code").GetString());
        Assert.IsFalse(File.Exists(Path.Combine(vaultRoot, "wiki", "todo", "stable-id.md")));
        Assert.AreEqual("Archived owner", new VaultService(doneDirectory).Load("stable-id")?.Title);
        var discovered = await RunCliAsync("task", "list", "--vault", vaultRoot, "--json");
        using var discoveredDocument = JsonDocument.Parse(discovered.StandardOutput);
        Assert.AreEqual(
            1,
            discoveredDocument.RootElement.GetProperty("tasks").EnumerateArray()
                .Count(task => task.GetProperty("id").GetString() == "stable-id"));
    }

    [TestMethod]
    public async Task FreshAndRepeatedImportKeepsOneTaskProvenanceAndPrimaryAdoLink()
    {
        var vaultRoot = CreateVault("repeat-import", "Unrelated task");
        using var fixture = JsonDocument.Parse(File.ReadAllText(Path.Combine(
            FindRepositoryRoot(),
            "tests",
            "fixtures",
            "cli-qualification",
            "controlled-external-evidence.json")));
        var fixtureRoot = fixture.RootElement;
        var activeWorkItem = fixtureRoot.GetProperty("azureDevOps").GetProperty("workItems")
            .EnumerateArray()
            .Single(item => item.GetProperty("state").GetString() == "Active");
        var workItemId = activeWorkItem.GetProperty("id").GetInt32();
        var taskId = fixtureRoot.GetProperty("expected").GetProperty("importTaskId").GetString()!;
        Assert.AreEqual(
            fixtureRoot.GetProperty("expected").GetProperty("importPrimaryAdoId").GetInt32(),
            workItemId);
        var adoUrl = activeWorkItem.GetProperty("primaryLink").GetString()!;
        var dueDate = activeWorkItem.GetProperty("dueDate").GetString()!;
        var parentTaskId = activeWorkItem.GetProperty("parentTaskId").GetString()!;
        var sprint = fixtureRoot.GetProperty("azureDevOps").GetProperty("sprint").GetString();
        var provenance = $"### 2026-09-01\nImported from ADO sprint pull (sprint {sprint}).";
        var fields = JsonSerializer.Serialize(new
        {
            title = activeWorkItem.GetProperty("title").GetString(),
            status = "todo",
            priority = "medium",
            type = activeWorkItem.GetProperty("type").GetString(),
            due_date = dueDate,
            parent_task_id = parentTaskId,
            notes = provenance,
            links = new[] { new { type = "ado", value = adoUrl, label = $"ADO {workItemId}" } },
        });

        var created = await RunCliAsync(
            "task", "create", taskId,
            "--fields-json", fields,
            "--if-absent",
            "--mutation-id", $"fresh-import-{workItemId}",
            "--vault", vaultRoot,
            "--json");
        Assert.AreEqual(0, created.ExitCode, created.StandardError);

        var discovery = await RunCliAsync("task", "list", "--vault", vaultRoot, "--json");
        Assert.AreEqual(0, discovery.ExitCode, discovery.StandardError);
        using var discoveryDocument = JsonDocument.Parse(discovery.StandardOutput);
        var matchingTasks = discoveryDocument.RootElement.GetProperty("tasks")
            .EnumerateArray()
            .Where(task => task.GetProperty("primaryAdoIdStatus").GetString() == "Resolved"
                && task.GetProperty("primaryAdoId").GetInt32() == workItemId)
            .ToArray();
        Assert.HasCount(
            fixtureRoot.GetProperty("expected").GetProperty("importRepeatCount").GetInt32(),
            matchingTasks);
        Assert.AreEqual(taskId, matchingTasks[0].GetProperty("id").GetString());
        var currentRevision = matchingTasks[0].GetProperty("resourceRevision").GetString();
        Assert.IsFalse(string.IsNullOrWhiteSpace(currentRevision));

        var repeatedLink = await RunCliAsync(
            "task", "link-add", taskId,
            "--link-type", "ado",
            "--link-value", adoUrl,
            "--label", $"ADO {workItemId}",
            "--if-revision", currentRevision!,
            "--mutation-id", "repeat-import-link-42",
            "--vault", vaultRoot,
            "--json");
        Assert.AreEqual(0, repeatedLink.ExitCode, repeatedLink.StandardError);
        using var repeatedLinkDocument = JsonDocument.Parse(repeatedLink.StandardOutput);
        Assert.AreEqual("no_op", repeatedLinkDocument.RootElement.GetProperty("mutation").GetProperty("outcome").GetString());

        var storedTask = new VaultService(Path.Combine(vaultRoot, "wiki", "todo")).Load(taskId)!;
        Assert.AreEqual(activeWorkItem.GetProperty("type").GetString(), storedTask.Type);
        Assert.AreEqual("todo", storedTask.Status);
        Assert.AreEqual(dueDate, storedTask.Due!.Value.ToString("yyyy-MM-dd"));
        Assert.AreEqual(parentTaskId, storedTask.Parent);
        Assert.AreEqual(provenance, storedTask.Notes);
        Assert.AreEqual(1, storedTask.Links.Count(link => link.Type == TaskLink.Types.Ado));

        var finalDiscovery = await RunCliAsync("task", "list", "--vault", vaultRoot, "--json");
        Assert.AreEqual(0, finalDiscovery.ExitCode, finalDiscovery.StandardError);
        using var finalDocument = JsonDocument.Parse(finalDiscovery.StandardOutput);
        Assert.HasCount(2, finalDocument.RootElement.GetProperty("tasks").EnumerateArray());
    }

    [TestMethod]
    public async Task GuardedMetadataUpdatePreservesNotesAndSetsTypeDateAndRelationships()
    {
        var vaultRoot = CreateVaultWithTask();
        var vault = new VaultService(Path.Combine(vaultRoot, "wiki", "todo"));
        vault.Save(new GlassworkTask { Id = "parent-task", Title = "Parent task" });
        vault.Save(new GlassworkTask { Id = "blocked-task", Title = "Blocking task" });
        var read = await RunCliAsync("task", "read", "process-task", "--vault", vaultRoot, "--json");
        using var readDocument = JsonDocument.Parse(read.StandardOutput);
        var revision = readDocument.RootElement.GetProperty("task").GetProperty("resourceRevision").GetString()!;
        var fields = JsonSerializer.Serialize(new
        {
            type = "bug",
            due_date = "2026-09-10",
            parent_task_id = "parent-task",
            blocked_by = new[] { "blocked-task" },
        });

        var result = await RunCliAsync(
            "task", "update", "process-task",
            "--fields-json", fields,
            "--if-revision", revision,
            "--mutation-id", "cli-metadata-1",
            "--vault", vaultRoot,
            "--json");

        Assert.AreEqual(0, result.ExitCode, result.StandardError + result.StandardOutput);
        using var document = JsonDocument.Parse(result.StandardOutput);
        Assert.AreEqual("applied", document.RootElement.GetProperty("mutation").GetProperty("outcome").GetString());
        var updated = vault.Load("process-task")!;
        Assert.AreEqual("bug", updated.Type);
        Assert.AreEqual("2026-09-10", updated.Due!.Value.ToString("yyyy-MM-dd"));
        Assert.AreEqual("parent-task", updated.Parent);
        CollectionAssert.AreEqual(new[] { "blocked-task" }, updated.BlockedBy);
        Assert.AreEqual("Existing Notes", updated.Notes);
        Assert.AreEqual("Stable Description", updated.Description);
    }

    [TestMethod]
    public async Task GuardedMetadataUpdateProtectsDoneTasksAndReplaysCompletionExactly()
    {
        var vaultRoot = CreateVaultWithTask();
        var vault = new VaultService(Path.Combine(vaultRoot, "wiki", "todo"));
        vault.Save(new GlassworkTask
        {
            Id = "done-task",
            Title = "Completed task",
            Status = GlassworkTask.Statuses.Done,
            CompletedAt = DateTime.Today,
        });

        var doneRead = await RunCliAsync("task", "read", "done-task", "--vault", vaultRoot, "--json");
        using var doneReadDocument = JsonDocument.Parse(doneRead.StandardOutput);
        var doneRevision = doneReadDocument.RootElement.GetProperty("task").GetProperty("resourceRevision").GetString()!;
        var protectedUpdate = await RunCliAsync(
            "task", "update", "done-task",
            "--fields-json", "{\"due_date\":\"2026-09-10\"}",
            "--if-revision", doneRevision,
            "--mutation-id", "done-task-protected-update",
            "--vault", vaultRoot,
            "--json");

        Assert.AreEqual(3, protectedUpdate.ExitCode);
        using var protectedDocument = JsonDocument.Parse(protectedUpdate.StandardOutput);
        Assert.AreEqual("validation_error", protectedDocument.RootElement.GetProperty("mutation").GetProperty("outcome").GetString());
        Assert.IsNull(vault.Load("done-task")!.Due);

        var activeRead = await RunCliAsync("task", "read", "process-task", "--vault", vaultRoot, "--json");
        using var activeReadDocument = JsonDocument.Parse(activeRead.StandardOutput);
        var activeRevision = activeReadDocument.RootElement.GetProperty("task").GetProperty("resourceRevision").GetString()!;
        var completionCommand = new[]
        {
            "task", "update", "process-task",
            "--fields-json", "{\"status\":\"done\"}",
            "--if-revision", activeRevision,
            "--mutation-id", "complete-process-task",
            "--vault", vaultRoot,
            "--json",
        };
        var completion = await RunCliAsync(completionCommand);
        var replay = await RunCliAsync(completionCommand);

        Assert.AreEqual(0, completion.ExitCode, completion.StandardError + completion.StandardOutput);
        Assert.AreEqual(0, replay.ExitCode, replay.StandardError + replay.StandardOutput);
        using var replayDocument = JsonDocument.Parse(replay.StandardOutput);
        Assert.IsTrue(replayDocument.RootElement.GetProperty("mutation").GetProperty("replayed").GetBoolean());
        Assert.AreEqual(GlassworkTask.Statuses.Done, vault.Load("process-task")!.Status);
    }

    [TestMethod]
    public async Task GuardedPrimaryAdoLinkAddIsIdempotentAcrossRepeatedImport()
    {
        var vaultRoot = CreateVaultWithTask();
        var firstRead = await RunCliAsync("task", "read", "process-task", "--vault", vaultRoot, "--json");
        using var firstReadDocument = JsonDocument.Parse(firstRead.StandardOutput);
        var firstRevision = firstReadDocument.RootElement.GetProperty("task").GetProperty("resourceRevision").GetString()!;
        var linkValue = "https://dev.azure.com/org/project/_workitems/edit/42";

        var first = await RunCliAsync(
            "task", "link-add", "process-task",
            "--link-type", "ado",
            "--link-value", linkValue,
            "--label", "ADO 42",
            "--if-revision", firstRevision,
            "--mutation-id", "cli-link-42-first",
            "--vault", vaultRoot,
            "--json");
        var secondRead = await RunCliAsync("task", "read", "process-task", "--vault", vaultRoot, "--json");
        using var secondReadDocument = JsonDocument.Parse(secondRead.StandardOutput);
        var secondRevision = secondReadDocument.RootElement.GetProperty("task").GetProperty("resourceRevision").GetString()!;
        var repeated = await RunCliAsync(
            "task", "link-add", "process-task",
            "--link-type", "ado",
            "--link-value", linkValue,
            "--label", "ADO 42",
            "--if-revision", secondRevision,
            "--mutation-id", "cli-link-42-repeat",
            "--vault", vaultRoot,
            "--json");

        Assert.AreEqual(0, first.ExitCode, first.StandardError);
        Assert.AreEqual(0, repeated.ExitCode, repeated.StandardError);
        using var firstDocument = JsonDocument.Parse(first.StandardOutput);
        using var repeatedDocument = JsonDocument.Parse(repeated.StandardOutput);
        Assert.AreEqual("applied", firstDocument.RootElement.GetProperty("mutation").GetProperty("outcome").GetString());
        Assert.AreEqual("no_op", repeatedDocument.RootElement.GetProperty("mutation").GetProperty("outcome").GetString());
        var task = new VaultService(Path.Combine(vaultRoot, "wiki", "todo")).Load("process-task")!;
        Assert.AreEqual(1, task.Links.Count(link => link.Type == TaskLink.Types.Ado));
        Assert.AreEqual("Existing Notes", task.Notes);
    }

    [TestMethod]
    public async Task AdoReconciliationRequiresMatchingPrimaryIdentityAndNeverCancelsDoneTask()
    {
        var vaultRoot = CreateVaultWithTask();
        using var fixture = JsonDocument.Parse(File.ReadAllText(Path.Combine(
            FindRepositoryRoot(),
            "tests",
            "fixtures",
            "cli-qualification",
            "controlled-external-evidence.json")));
        var workItems = fixture.RootElement.GetProperty("azureDevOps").GetProperty("workItems")
            .EnumerateArray().ToArray();
        var activeWorkItem = workItems.Single(item => item.GetProperty("state").GetString() == "Active");
        var removedWorkItem = workItems.Single(item => item.GetProperty("state").GetString() == "Removed");
        var relatedAdoId = activeWorkItem.GetProperty("id").GetInt32();
        var primaryAdoId = removedWorkItem.GetProperty("id").GetInt32();
        Assert.AreEqual(
            fixture.RootElement.GetProperty("expected").GetProperty("protectedWorkItemId").GetInt32(),
            primaryAdoId);
        var vault = new VaultService(Path.Combine(vaultRoot, "wiki", "todo"));
        var active = vault.Load("process-task")!;
        active.Status = GlassworkTask.Statuses.InProgress;
        active.Links = [new TaskLink { Type = TaskLink.Types.Ado, Value = removedWorkItem.GetProperty("primaryLink").GetString()! }];
        active.Notes = $"Related ADO {relatedAdoId} is only a mention, not this Task identity.";
        active.RelatedLinks = [new RelatedLink { Slug = $"ADO-{relatedAdoId}", DisplayName = $"Related ADO {relatedAdoId}" }];
        vault.Save(active);
        vault.Save(new GlassworkTask
        {
            Id = "done-task",
            Title = "Already done",
            Status = GlassworkTask.Statuses.Done,
            Links = [new TaskLink { Type = TaskLink.Types.Ado, Value = "https://dev.azure.com/org/project/_workitems/edit/52" }],
        });

        var wrongIdentityRead = await RunCliAsync("task", "read", "process-task", "--vault", vaultRoot, "--json");
        using var wrongReadDocument = JsonDocument.Parse(wrongIdentityRead.StandardOutput);
        var wrongIdentityRevision = wrongReadDocument.RootElement.GetProperty("task").GetProperty("resourceRevision").GetString()!;
        var wrongIdentity = await RunCliAsync(
            "task", "reconcile-ado", "process-task",
            "--ado-work-item-id", relatedAdoId.ToString(),
            "--state", "Removed",
            "--if-revision", wrongIdentityRevision,
            "--mutation-id", "cli-wrong-ado-id",
            "--vault", vaultRoot,
            "--json");

        Assert.AreEqual(3, wrongIdentity.ExitCode);
        using var wrongIdentityDocument = JsonDocument.Parse(wrongIdentity.StandardOutput);
        Assert.AreEqual("mutation_rejected", wrongIdentityDocument.RootElement.GetProperty("error").GetProperty("code").GetString());
        Assert.AreEqual(GlassworkTask.Statuses.InProgress, vault.Load("process-task")!.Status);

        var activeRevision = vault.Load("process-task")!.ResourceRevision!;
        var removed = await RunCliAsync(
            "task", "reconcile-ado", "process-task",
            "--ado-work-item-id", primaryAdoId.ToString(),
            "--state", "Removed",
            "--if-revision", activeRevision,
            "--mutation-id", "cli-matching-ado-id",
            "--vault", vaultRoot,
            "--json");
        Assert.AreEqual(0, removed.ExitCode, removed.StandardError);
        Assert.AreEqual(GlassworkTask.Statuses.Cancelled, vault.Load("process-task")!.Status);

        var doneRevision = vault.Load("done-task")!.ResourceRevision!;
        var done = await RunCliAsync(
            "task", "reconcile-ado", "done-task",
            "--ado-work-item-id", "52",
            "--state", "Removed",
            "--if-revision", doneRevision,
            "--mutation-id", "cli-done-ado-id",
            "--vault", vaultRoot,
            "--json");
        Assert.AreEqual(0, done.ExitCode, done.StandardError + done.StandardOutput);
        using var doneDocument = JsonDocument.Parse(done.StandardOutput);
        Assert.AreEqual("no_op", doneDocument.RootElement.GetProperty("mutation").GetProperty("outcome").GetString());
       Assert.AreEqual(GlassworkTask.Statuses.Done, vault.Load("done-task")!.Status);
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
