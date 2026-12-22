using System.Collections.Concurrent;
using Glasswork.Core.Host;
using Glasswork.Host;

namespace Glasswork.Tests.Host;

[TestClass]
public sealed class SharedHostSubtaskCompletionTests
{
    private const string Body = "Framing.\n\n## Subtasks\n\n### [ ] First step\n### [ ] Second step\n### [ ] Third step\n";

    private sealed class NeverLauncher : IHostLauncher
    {
        public void Start(HostEndpoint endpoint) { }
    }

    private sealed class RunningHost(HostServer server, Task run) : IAsyncDisposable
    {
        public async ValueTask DisposeAsync()
        {
            await server.DisposeAsync();
            await run;
        }
    }

    private static RunningHost StartHost(HostTestHarness h, string? interruptAt = null)
    {
        var server = new HostServer(new HostServerOptions(
            h.VaultRoot, h.UiStatePath, TimeSpan.FromMinutes(5), TimeSpan.FromMilliseconds(50), TimeProvider.System,
            interruptAt is null ? null : point => { if (point == interruptAt) throw new HostInterruptedException(point); }));
        return new RunningHost(server, server.RunAsync(CancellationToken.None));
    }

    private static async Task<IHostSession> OpenLiveAsync(HostTestHarness h, string role)
    {
        var session = new PipeHostClient(h.Endpoint, new NeverLauncher()).Open(new HostClientInfo(role, "test"));
        Assert.IsTrue(await HostTestHarness.WaitUntilAsync(() => session.State == HostConnectionState.Live));
        return session;
    }

    private static CompleteSubtaskCommand Complete(TaskDetailSnapshot detail, string text, string? commandId = null, int occurrence = 0)
    {
        var target = detail.Subtasks!.Where(s => s.Text == text).ElementAt(occurrence);
        return new CompleteSubtaskCommand(commandId ?? $"cmd-{Guid.NewGuid():N}", detail.TaskId, detail.ResourceRevision!, target);
    }

    private static string TaskFile(HostTestHarness h, string id) => File.ReadAllText(Path.Combine(h.TodoPath, id + ".md"));

    private static int CountOccurrences(string text, string value) =>
        text.Split(value).Length - 1;

    [TestMethod]
    public async Task Complete_MarksOnlyTheDisplayedSubtaskDoneAndPushesTheCommittedResultToBothClients()
    {
        await using var h = new HostTestHarness();
        h.WriteTask("task-a", "Task A", myDay: h.D(0), body: Body);
        await using var host = StartHost(h);
        await using var rex = await OpenLiveAsync(h, "rex");
        await using var native = await OpenLiveAsync(h, "native");
        var detail = await rex.OpenTaskDetailAsync("task-a", CancellationToken.None);
        await native.OpenTaskDetailAsync("task-a", CancellationToken.None);
        var nativeSeen = new ConcurrentQueue<TaskDetailSnapshot>();
        native.TaskDetailChanged += (_, d) => nativeSeen.Enqueue(d);
        var rexSeen = new ConcurrentQueue<TaskDetailSnapshot>();
        rex.TaskDetailChanged += (_, d) => rexSeen.Enqueue(d);
        CollectionAssert.AreEqual(new[] { 0, 1, 2 }, detail.Subtasks!.Select(s => s.Index).ToArray());

        var outcome = await rex.CompleteSubtaskAsync(Complete(detail, "Second step"), CancellationToken.None);

        Assert.AreEqual(CommandStatus.Committed, outcome.Status);
        var file = TaskFile(h, "task-a");
        StringAssert.Contains(file, "[ ] First step");
        StringAssert.Contains(file, "[x] Second step");
        StringAssert.Contains(file, "[ ] Third step");
        Assert.AreNotEqual(detail.ResourceRevision, outcome.Detail!.ResourceRevision);
        CollectionAssert.AreEqual(
            new[] { "First step", "Third step" },
            outcome.Detail.Projection!.ActiveSubtasks.Select(s => s.Text).ToArray());
        Assert.IsTrue(await HostTestHarness.WaitUntilAsync(() => !nativeSeen.IsEmpty));
        Assert.IsTrue(nativeSeen.Last().Projection!.CompletedSubtasks.Any(s => s.Text == "Second step"));
    }

    [TestMethod]
    public async Task StaleRevisionAfterReorder_NeverCompletesADifferentRowAndAsksForAFreshAction()
    {
        await using var h = new HostTestHarness();
        h.WriteTask("task-a", "Task A", myDay: h.D(0), body: Body);
        await using var host = StartHost(h);
        await using var rex = await OpenLiveAsync(h, "rex");
        var detail = await rex.GetTaskDetailAsync("task-a", CancellationToken.None);
        var command = Complete(detail, "First step");
        h.WriteTask("task-a", "Task A", myDay: h.D(0),
            body: "Framing.\n\n## Subtasks\n\n### [ ] Second step\n### [ ] First step\n### [ ] Third step\n");
        var before = TaskFile(h, "task-a");

        var outcome = await rex.CompleteSubtaskAsync(command, CancellationToken.None);

        Assert.AreEqual(CommandStatus.Conflict, outcome.Status);
        Assert.AreEqual(before, TaskFile(h, "task-a"), "A stale key must not write anything.");
        Assert.AreEqual(
            "Second step", outcome.Detail!.Subtasks![0].Text,
            "The reply carries the freshly reread Task so the user can act again deliberately.");
    }

    [TestMethod]
    public async Task StaleRevision_WhenTheSameSubtaskIsAlreadyDone_ReportsItWithoutAnotherWrite()
    {
        await using var h = new HostTestHarness();
        h.WriteTask("task-a", "Task A", myDay: h.D(0), body: Body);
        await using var host = StartHost(h);
        await using var rex = await OpenLiveAsync(h, "rex");
        await using var native = await OpenLiveAsync(h, "native");
        var detail = await rex.GetTaskDetailAsync("task-a", CancellationToken.None);
        var first = await native.CompleteSubtaskAsync(Complete(detail, "First step"), CancellationToken.None);
        Assert.AreEqual(CommandStatus.Committed, first.Status);
        var committed = TaskFile(h, "task-a");
        var committedAt = File.GetLastWriteTimeUtc(Path.Combine(h.TodoPath, "task-a.md"));
        await Task.Delay(50);

        var replay = await rex.CompleteSubtaskAsync(Complete(detail, "First step"), CancellationToken.None);

        Assert.AreEqual(CommandStatus.AlreadyDone, replay.Status);
        Assert.IsFalse(replay.Replayed);
        Assert.AreEqual(committed, TaskFile(h, "task-a"));
        Assert.AreEqual(committedAt, File.GetLastWriteTimeUtc(Path.Combine(h.TodoPath, "task-a.md")));
        Assert.IsTrue(replay.Detail!.Projection!.CompletedSubtasks.Any(s => s.Text == "First step"));
    }

    [TestMethod]
    public async Task CompetingClients_CompleteTheSameSubtaskOnceAndNeitherReversesIt()
    {
        await using var h = new HostTestHarness();
        h.WriteTask("task-a", "Task A", myDay: h.D(0), body: Body);
        await using var host = StartHost(h);
        await using var rex = await OpenLiveAsync(h, "rex");
        await using var native = await OpenLiveAsync(h, "native");
        var detail = await rex.GetTaskDetailAsync("task-a", CancellationToken.None);

        var results = await Task.WhenAll(
            rex.CompleteSubtaskAsync(Complete(detail, "First step"), CancellationToken.None),
            native.CompleteSubtaskAsync(Complete(detail, "First step"), CancellationToken.None));

        CollectionAssert.AreEquivalent(
            new[] { CommandStatus.Committed, CommandStatus.AlreadyDone },
            results.Select(r => r.Status).ToArray());
        var file = TaskFile(h, "task-a");
        Assert.AreEqual(1, CountOccurrences(file, "[x] First step"));
        Assert.AreEqual(0, CountOccurrences(file, "[ ] First step"));
    }

    [TestMethod]
    public async Task StaleRevision_WithDuplicateTitles_IsAmbiguousAndNeverRetargets()
    {
        await using var h = new HostTestHarness();
        h.WriteTask("task-a", "Task A", myDay: h.D(0),
            body: "## Subtasks\n\n### [ ] Review\n### [ ] Review\n### [ ] Other\n");
        await using var host = StartHost(h);
        await using var rex = await OpenLiveAsync(h, "rex");
        var detail = await rex.GetTaskDetailAsync("task-a", CancellationToken.None);
        Assert.AreEqual(2, detail.Subtasks![1].TextCount);
        var command = Complete(detail, "Review", occurrence: 1);
        h.WriteTask("task-a", "Task A", myDay: h.D(0),
            body: "## Subtasks\n\n### [ ] Other\n### [x] Review\n### [ ] Review\n");
        var before = TaskFile(h, "task-a");

        var outcome = await rex.CompleteSubtaskAsync(command, CancellationToken.None);

        Assert.AreEqual(CommandStatus.Ambiguous, outcome.Status);
        Assert.AreEqual(before, TaskFile(h, "task-a"));
    }

    [TestMethod]
    public async Task StaleRevision_WhenTheSubtaskOrTaskIsGone_IsNotFoundWithoutAWrite()
    {
        await using var h = new HostTestHarness();
        h.WriteTask("task-a", "Task A", myDay: h.D(0), body: Body);
        h.WriteTask("task-b", "Task B", myDay: h.D(0), body: Body);
        await using var host = StartHost(h);
        await using var rex = await OpenLiveAsync(h, "rex");
        var detailA = await rex.GetTaskDetailAsync("task-a", CancellationToken.None);
        var detailB = await rex.GetTaskDetailAsync("task-b", CancellationToken.None);
        var removeSubtask = Complete(detailA, "Third step");
        var removeTask = Complete(detailB, "First step");
        h.WriteTask("task-a", "Task A", myDay: h.D(0), body: "## Subtasks\n\n### [ ] First step\n### [ ] Second step\n");
        File.Delete(Path.Combine(h.TodoPath, "task-b.md"));
        var before = TaskFile(h, "task-a");

        var missingSubtask = await rex.CompleteSubtaskAsync(removeSubtask, CancellationToken.None);
        var missingTask = await rex.CompleteSubtaskAsync(removeTask, CancellationToken.None);

        Assert.AreEqual(CommandStatus.NotFound, missingSubtask.Status);
        Assert.AreEqual(before, TaskFile(h, "task-a"));
        Assert.AreEqual(CommandStatus.NotFound, missingTask.Status);
    }

    [TestMethod]
    public async Task LostAcknowledgement_ResubmittingTheSameCommandReplaysTheCommitWithoutRepeatingIt()
    {
        await using var h = new HostTestHarness();
        h.WriteTask("task-a", "Task A", myDay: h.D(0), body: Body);
        var host = StartHost(h, interruptAt: "subtask-committed");
        await using var rex = await OpenLiveAsync(h, "rex");
        var detail = await rex.GetTaskDetailAsync("task-a", CancellationToken.None);
        var command = Complete(detail, "Second step");

        await Assert.ThrowsExactlyAsync<HostUnavailableException>(
            () => rex.CompleteSubtaskAsync(command, CancellationToken.None));
        await host.DisposeAsync();
        var committed = TaskFile(h, "task-a");
        StringAssert.Contains(committed, "[x] Second step");

        await using var restarted = StartHost(h);
        Assert.IsTrue(await HostTestHarness.WaitUntilAsync(() => rex.State == HostConnectionState.Live));
        var outcome = await rex.CompleteSubtaskAsync(command, CancellationToken.None);

        Assert.AreEqual(CommandStatus.Committed, outcome.Status);
        Assert.IsTrue(outcome.Replayed);
        Assert.AreEqual(committed, TaskFile(h, "task-a"));
    }

    [TestMethod]
    public async Task Complete_IsRefusedWhenTheSessionIsNotLive()
    {
        await using var h = new HostTestHarness();
        h.WriteTask("task-a", "Task A", myDay: h.D(0), body: Body);
        await using var rex = new PipeHostClient(h.Endpoint, new NeverLauncher()).Open(new HostClientInfo("rex", "test"));
        var target = new SubtaskTarget(0, "First step", 1, "todo", false);

        await Assert.ThrowsExactlyAsync<HostUnavailableException>(() => rex.CompleteSubtaskAsync(
            new CompleteSubtaskCommand("c1", "task-a", "rev", target), CancellationToken.None));
        StringAssert.Contains(TaskFile(h, "task-a"), "[ ] First step");
    }

    [TestMethod]
    public async Task HostCompleteCommand_CompletesForRexAndAReplayOfTheSameCommandIdDoesNotRepeatTheWrite()
    {
        await using var h = new HostTestHarness();
        h.WriteTask("task-a", "Task A", myDay: h.D(0), body: Body);
        await using var host = StartHost(h);
        await using var rex = await OpenLiveAsync(h, "rex");
        var detail = await rex.OpenTaskDetailAsync("task-a", CancellationToken.None);
        var target = detail.Subtasks!.Single(s => s.Text == "Second step");

        string Run()
        {
            var start = new System.Diagnostics.ProcessStartInfo(
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "dotnet", "dotnet.exe"))
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                WorkingDirectory = h.Root,
            };
            foreach (var a in new[]
            {
                HostTestHarness.HostDllPath(), "complete", "--vault", h.VaultRoot, "--ui-state-path", h.UiStatePath,
                "--idle-timeout-ms", "1500", "--task-id", "task-a", "--observed-revision", detail.ResourceRevision!,
                "--command-id", "rex-key-1", "--index", target.Index.ToString(), "--text", target.Text,
                "--text-count", target.TextCount.ToString(),
            }) start.ArgumentList.Add(a);
            using var p = System.Diagnostics.Process.Start(start)!;
            var output = p.StandardOutput.ReadToEnd();
            Assert.IsTrue(p.WaitForExit(30_000));
            return output;
        }

        var first = System.Text.Json.JsonDocument.Parse(Run()).RootElement;
        Assert.AreEqual("completion", first.GetProperty("type").GetString());
        Assert.AreEqual("Committed", first.GetProperty("outcome").GetProperty("status").GetString());
        var written = TaskFile(h, "task-a");

        var again = System.Text.Json.JsonDocument.Parse(Run()).RootElement.GetProperty("outcome");
        Assert.AreEqual("Committed", again.GetProperty("status").GetString());
        Assert.IsTrue(again.GetProperty("replayed").GetBoolean());
        Assert.AreEqual(written, TaskFile(h, "task-a"));
    }
}
