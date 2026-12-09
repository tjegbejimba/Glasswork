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
}
