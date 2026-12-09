using System.Globalization;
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
        _vaultPath = Path.Combine(
            FindRepositoryRoot(),
            ".artifacts",
            "test-vaults",
            "glasswork-task-operations-" + Guid.NewGuid().ToString("N"));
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

    private static string FindRepositoryRoot()
    {
        for (var directory = new DirectoryInfo(AppContext.BaseDirectory); directory is not null; directory = directory.Parent)
        {
            if (File.Exists(Path.Combine(directory.FullName, "Glasswork.slnx")))
                return directory.FullName;
        }

        throw new DirectoryNotFoundException("Could not locate the Glasswork repository root.");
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
        Assert.AreEqual("applied", result.Mutation.Outcome, result.Mutation.Error);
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
    public void SetMyDay_ConditionallyUpdatesOnlyTheDateAndPreservesTaskContent()
    {
        _vault.Save(new GlassworkTask
        {
            Id = "planning-pin",
            Title = "Planning pin",
            Description = "Stable framing",
            Notes = "Keep this note",
            Status = GlassworkTask.Statuses.Blocked,
            BlockedReason = "Waiting for review",
            BlockedAt = new DateTimeOffset(2030, 5, 1, 0, 0, 0, TimeSpan.Zero),
            BlockedFromStatus = GlassworkTask.Statuses.Todo,
            BlockedMetadataState = BlockedMetadataState.Valid,
            Due = new DateTime(2030, 5, 6),
            Subtasks = [new SubTask { Text = "Unrelated step" }],
        });
        var observed = _operations.ReadTask("planning-pin")!;

        var result = _operations.SetMyDay(
            observed,
            "planning-pin-write",
            observed.ResourceRevision,
            new DateTime(2030, 5, 8));

        var updated = _operations.ReadTask("planning-pin")!;
        Assert.AreEqual("applied", result.Mutation.Outcome);
        Assert.AreEqual(new DateTime(2030, 5, 8), updated.MyDay);
        Assert.AreEqual("Stable framing", updated.Description);
        Assert.AreEqual("Keep this note", updated.Notes);
        Assert.AreEqual(GlassworkTask.Statuses.Blocked, updated.Status);
        Assert.AreEqual("Waiting for review", updated.BlockedReason);
        Assert.AreEqual(new DateTime(2030, 5, 6), updated.Due);
        Assert.AreEqual("Unrelated step", updated.Subtasks.Single().Text);
    }

    [TestMethod]
    public void SetMyDay_UsesInvariantDateFormatting()
    {
        _vault.Save(new GlassworkTask { Id = "culture-pin", Title = "Culture pin" });
        var observed = _operations.ReadTask("culture-pin")!;
        var originalCulture = CultureInfo.CurrentCulture;
        string? outcome = null;
        DateTime? updatedDate = null;

        try
        {
            CultureInfo.CurrentCulture = new CultureInfo("ar-SA");
            var result = _operations.SetMyDay(
                observed,
                "culture-pin-write",
                observed.ResourceRevision,
                new DateTime(2030, 5, 8));
            outcome = result.Mutation.Outcome;
            updatedDate = _operations.ReadTask("culture-pin")!.MyDay;
        }
        finally
        {
            CultureInfo.CurrentCulture = originalCulture;
        }

        Assert.AreEqual("applied", outcome);
        Assert.AreEqual("2030-05-08", updatedDate?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
    }

    [TestMethod]
    public void SetMyDay_RejectsStaleRevisionWithoutChangingTheNewerTask()
    {
        _vault.Save(new GlassworkTask
        {
            Id = "stale-pin",
            Title = "Stale pin",
            Notes = "Original note",
        });
        var observed = _operations.ReadTask("stale-pin")!;
        var newer = _operations.ReadTask("stale-pin")!;
        newer.Notes = "Newer note";
        _vault.Save(newer);

        var result = _operations.SetMyDay(
            observed,
            "stale-pin-write",
            observed.ResourceRevision,
            new DateTime(2030, 5, 8));

        Assert.AreEqual("conflict", result.Mutation.Outcome);
        Assert.IsNull(_operations.ReadTask("stale-pin")!.MyDay);
        Assert.AreEqual("Newer note", _operations.ReadTask("stale-pin")!.Notes);
    }

}
