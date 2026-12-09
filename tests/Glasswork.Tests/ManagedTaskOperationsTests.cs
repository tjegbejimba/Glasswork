using Glasswork.Core.Models;
using Glasswork.Core.Services;

namespace Glasswork.Tests;

[TestClass]
public class ManagedTaskOperationsTests
{
    private string _vaultPath = null!;
    private VaultService _vault = null!;
    private ManagedTaskOperations _operations = null!;

    [TestInitialize]
    public void Setup()
    {
        _vaultPath = Path.Combine(Path.GetTempPath(), "glasswork-task-operations-" + Guid.NewGuid().ToString("N"));
        _vault = new VaultService(_vaultPath);
        _operations = new ManagedTaskOperations(
            _vault,
            new ResourceMutationService(_vaultPath, _vault));
    }

    [TestCleanup]
    public void Cleanup()
    {
        if (Directory.Exists(_vaultPath))
            Directory.Delete(_vaultPath, recursive: true);
    }

    [TestMethod]
    public void ReadTask_ReturnsManagedTaskAndResourceRevision()
    {
        _vault.Save(new GlassworkTask
        {
            Id = "managed-task",
            Title = "Managed task",
            Description = "Stable framing",
            Notes = "Scratch note",
            Subtasks = [new SubTask { Text = "Keep this step" }],
        });

        var task = _operations.ReadTask("managed-task");

        Assert.IsNotNull(task);
        Assert.AreEqual("Managed task", task.Title);
        Assert.AreEqual("Stable framing", task.Description);
        Assert.AreEqual("Scratch note", task.Notes);
        Assert.AreEqual("Keep this step", task.Subtasks.Single().Text);
        Assert.AreEqual(
            ResourceMutationService.Revision(File.ReadAllBytes(Path.Combine(_vaultPath, "managed-task.md"))),
            task.ResourceRevision);
    }

    [TestMethod]
    public void UpdateTask_AppendsNotesAndPreservesDescriptionAndSubtasks()
    {
        _vault.Save(new GlassworkTask
        {
            Id = "notes-task",
            Title = "Notes task",
            Description = "Stable Description",
            Notes = "Existing Notes\n\n",
            Subtasks = [new SubTask { Text = "Unrelated Subtask" }],
        });

        var task = _operations.ReadTask("notes-task")!;
        var result = _operations.UpdateTask(
            task,
            "notes-append",
            task.ResourceRevision,
            new TaskNotesUpdate("Appended Notes", Append: true),
            Array.Empty<string>());

        var updated = _operations.ReadTask("notes-task")!;
        Assert.AreEqual("applied", result.Mutation.Outcome);
        Assert.AreEqual("Existing Notes\n\nAppended Notes", updated.Notes);
        Assert.AreEqual("Stable Description", updated.Description);
        Assert.AreEqual("Unrelated Subtask", updated.Subtasks.Single().Text);
    }

    [TestMethod]
    public void UpdateTask_WithEqualNotesIsSemanticNoOpAndPreservesFileBytes()
    {
        _vault.Save(new GlassworkTask
        {
            Id = "noop-notes",
            Title = "No-op Notes",
            Description = "Keep this Description",
            Notes = "Unchanged Notes",
            Subtasks = [new SubTask { Text = "Keep this Subtask" }],
        });
        var originalBytes = File.ReadAllBytes(Path.Combine(_vaultPath, "noop-notes.md"));
        var task = _operations.ReadTask("noop-notes")!;

        var result = _operations.UpdateTask(
            task,
            "notes-noop",
            task.ResourceRevision,
            new TaskNotesUpdate("Unchanged Notes", Append: false),
            Array.Empty<string>());

        CollectionAssert.AreEqual(originalBytes, File.ReadAllBytes(Path.Combine(_vaultPath, "noop-notes.md")));
        Assert.AreEqual("no_op", result.Mutation.Outcome);
        Assert.IsEmpty(result.UpdatedFields);
    }

    [TestMethod]
    public void UpdateTask_ExactAppendReplayDoesNotDuplicateNotes()
    {
        _vault.Save(new GlassworkTask
        {
            Id = "replay-notes",
            Title = "Replay Notes",
            Notes = "Original Notes",
        });
        var originalTask = _operations.ReadTask("replay-notes")!;
        var update = new TaskNotesUpdate("Once only", Append: true);

        var first = _operations.UpdateTask(
            originalTask,
            "notes-replay",
            originalTask.ResourceRevision,
            update,
            Array.Empty<string>());
        var bytesAfterFirstWrite = File.ReadAllBytes(Path.Combine(_vaultPath, "replay-notes.md"));

        var replay = _operations.UpdateTask(
            _operations.ReadTask("replay-notes")!,
            "notes-replay",
            originalTask.ResourceRevision,
            update,
            Array.Empty<string>());

        Assert.AreEqual("applied", first.Mutation.Outcome);
        Assert.IsTrue(replay.Mutation.Replayed);
        Assert.AreEqual("Original Notes\n\nOnce only", _operations.ReadTask("replay-notes")!.Notes);
        CollectionAssert.AreEqual(bytesAfterFirstWrite, File.ReadAllBytes(Path.Combine(_vaultPath, "replay-notes.md")));
    }

    [TestMethod]
    public void UpdateTask_RejectsStaleResourceRevisionWithoutChangingCurrentNotes()
    {
        _vault.Save(new GlassworkTask { Id = "stale-notes", Title = "Stale Notes", Notes = "Original" });
        var staleSnapshot = _operations.ReadTask("stale-notes")!;
        var externallyChanged = _vault.Load("stale-notes")!;
        externallyChanged.Notes = "Newer external Notes";
        _vault.Save(externallyChanged);

        var result = _operations.UpdateTask(
            staleSnapshot,
            "notes-stale",
            staleSnapshot.ResourceRevision,
            new TaskNotesUpdate("Stale write", Append: false),
            Array.Empty<string>());

        Assert.AreEqual("conflict", result.Mutation.Outcome);
        Assert.AreEqual("Newer external Notes", _operations.ReadTask("stale-notes")!.Notes);
    }

    [TestMethod]
    public void UpdateTask_RejectsChangedInputForPreviouslyUsedMutationId()
    {
        _vault.Save(new GlassworkTask { Id = "reused-id", Title = "Reused ID" });
        var task = _operations.ReadTask("reused-id")!;

        _operations.UpdateTask(
            task,
            "notes-changed-request",
            task.ResourceRevision,
            new TaskNotesUpdate("First value", Append: false),
            Array.Empty<string>());
        var changedRequest = _operations.UpdateTask(
            _operations.ReadTask("reused-id")!,
            "notes-changed-request",
            task.ResourceRevision,
            new TaskNotesUpdate("Different value", Append: false),
            Array.Empty<string>());

        Assert.AreEqual("mutation_id_reused", changedRequest.Mutation.Outcome);
        Assert.AreEqual("First value", _operations.ReadTask("reused-id")!.Notes);
    }

    [TestMethod]
    public void ReadTask_PathLikeIdCannotReadOutsideVault()
    {
        var outsidePath = Path.Combine(Path.GetDirectoryName(_vaultPath)!, "outside-task.md");
        File.WriteAllText(outsidePath, "outside the task directory");

        try
        {
            Assert.IsNull(_operations.ReadTask("../outside-task"));
        }
        finally
        {
            File.Delete(outsidePath);
        }
    }

    [TestMethod]
    public void UpdateTask_RequiresMutationIdAndResourceRevision()
    {
        _vault.Save(new GlassworkTask { Id = "guarded-notes", Title = "Guarded Notes" });
        var task = _operations.ReadTask("guarded-notes")!;

        var result = _operations.UpdateTask(
            task,
            mutationId: null,
            ifRevision: task.ResourceRevision,
            notesUpdate: new TaskNotesUpdate("Not written", Append: false),
            updatedFields: Array.Empty<string>());

        Assert.AreEqual("precondition_required", result.Mutation.Outcome);
        Assert.AreEqual(string.Empty, _operations.ReadTask("guarded-notes")!.Notes);
    }

    [TestMethod]
    public void UpdateTaskStatus_PreservesTaskContentAndReplaysWithoutResettingProgress()
    {
        _vault.Save(new GlassworkTask
        {
            Id = "status-replay",
            Title = "Status replay",
            Description = "Stable Description",
            Notes = "Prior work",
            Subtasks =
            [
                new SubTask { Text = "Completed step", Status = "done", IsCompleted = true },
                new SubTask { Text = "Current step", Status = "in_progress" },
            ],
        });
        var snapshot = _operations.ReadTask("status-replay")!;

        var first = _operations.UpdateTaskStatus(
            snapshot.Id,
            "in-progress",
            "status-update-once",
            snapshot.ResourceRevision);
        var replay = _operations.UpdateTaskStatus(
            snapshot.Id,
            "in-progress",
            "status-update-once",
            snapshot.ResourceRevision);

        var updated = _operations.ReadTask(snapshot.Id)!;
        Assert.AreEqual("applied", first.Mutation.Outcome);
        Assert.IsTrue(replay.Mutation.Replayed);
        Assert.AreEqual(GlassworkTask.Statuses.InProgress, updated.Status);
        Assert.AreEqual("Stable Description", updated.Description);
        Assert.AreEqual("Prior work", updated.Notes);
        Assert.AreEqual("done", updated.Subtasks[0].Status);
        Assert.AreEqual("Current step", updated.Subtasks[1].Text);
    }

    [TestMethod]
    public void UpdateTaskStatus_RejectsStaleRevisionWithoutReplacingNewerNotes()
    {
        _vault.Save(new GlassworkTask
        {
            Id = "status-stale",
            Title = "Status stale",
            Notes = "Original Notes",
        });
        var staleSnapshot = _operations.ReadTask("status-stale")!;
        var taskPath = Path.Combine(_vaultPath, "status-stale.md");
        var newerContent = File.ReadAllText(taskPath).Replace("Original Notes", "Newer Notes", StringComparison.Ordinal);
        File.WriteAllText(taskPath, newerContent);

        var result = _operations.UpdateTaskStatus(
            staleSnapshot.Id,
            "in-progress",
            "status-stale-write",
            staleSnapshot.ResourceRevision);

        Assert.AreEqual("conflict", result.Mutation.Outcome);
        var current = _operations.ReadTask(staleSnapshot.Id)!;
        Assert.AreEqual("todo", current.Status);
        Assert.AreEqual("Newer Notes", current.Notes);
    }

    [TestMethod]
    public void UpdateTaskStatus_DoesNotCompleteTaskOutsideStartResumeWorkflow()
    {
        _vault.Save(new GlassworkTask { Id = "status-scope", Title = "Status scope" });
        var snapshot = _operations.ReadTask("status-scope")!;

        var result = _operations.UpdateTaskStatus(
            snapshot.Id,
            "done",
            "status-out-of-scope",
            snapshot.ResourceRevision);

        Assert.AreEqual("validation_error", result.Mutation.Outcome);
        Assert.AreEqual("todo", _operations.ReadTask(snapshot.Id)!.Status);
    }

    [TestMethod]
    public void AddSubtask_ExactReplayDoesNotDuplicateProgress()
    {
        _vault.Save(new GlassworkTask
        {
            Id = "subtask-replay",
            Title = "Subtask replay",
            Description = "Stable Description",
            Notes = "Existing Notes",
            Subtasks = [new SubTask { Text = "Completed", Status = "done", IsCompleted = true }],
        });
        var snapshot = _operations.ReadTask("subtask-replay")!;

        var first = _operations.AddSubtask(
            snapshot.Id,
            "Current step",
            "subtask-create-once",
            snapshot.ResourceRevision);
        var replay = _operations.AddSubtask(
            snapshot.Id,
            "Current step",
            "subtask-create-once",
            snapshot.ResourceRevision);

        var updated = _operations.ReadTask(snapshot.Id)!;
        Assert.AreEqual("applied", first.Mutation!.Outcome);
        Assert.IsTrue(replay.Mutation!.Replayed);
        Assert.HasCount(2, updated.Subtasks);
        Assert.AreEqual("Completed", updated.Subtasks[0].Text);
        Assert.AreEqual("Current step", updated.Subtasks[1].Text);
        Assert.AreEqual("Stable Description", updated.Description);
        Assert.AreEqual("Existing Notes", updated.Notes);
    }

    [TestMethod]
    public void UpdateSubtask_BlockerReasonIsManagedAndClearedWhenUnblocked()
    {
        _vault.Save(new GlassworkTask
        {
            Id = "subtask-blocker",
            Title = "Subtask blocker",
            Subtasks = [new SubTask { Text = "Blocked step", Status = "in_progress" }],
        });
        var task = _operations.ReadTask("subtask-blocker")!;

        var missingReason = _operations.UpdateSubtask(
            task.Id,
            0,
            new ManagedSubtaskUpdate(HasStatus: true, Status: "blocked"),
            "subtask-block-missing",
            task.ResourceRevision);
        Assert.AreEqual("invalid_blocker", missingReason.ErrorCode);

        var blocked = _operations.UpdateSubtask(
            task.Id,
            0,
            new ManagedSubtaskUpdate(HasStatus: true, Status: "blocked", HasBlocker: true, Blocker: "Waiting for review"),
            "subtask-block",
            task.ResourceRevision);
        Assert.AreEqual("applied", blocked.Mutation!.Outcome);
        Assert.AreEqual("Waiting for review", _operations.ReadTask(task.Id)!.Subtasks[0].Metadata["blocker"]);

        var blockedTask = _operations.ReadTask(task.Id)!;
        var resumed = _operations.UpdateSubtask(
            task.Id,
            0,
            new ManagedSubtaskUpdate(HasStatus: true, Status: "in_progress"),
            "subtask-unblock",
            blockedTask.ResourceRevision);

        Assert.AreEqual("applied", resumed.Mutation!.Outcome);
        var updatedSubtask = _operations.ReadTask(task.Id)!.Subtasks[0];
        Assert.AreEqual("in_progress", updatedSubtask.Status);
        Assert.IsFalse(updatedSubtask.Metadata.ContainsKey("blocker"));
    }
}
