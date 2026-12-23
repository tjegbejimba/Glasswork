using System.Collections.Concurrent;
using Glasswork.Core.Host;
using Glasswork.Host;

namespace Glasswork.Tests.Host;

/// <summary>
/// Update handoff (ADR 0029): the host drains for an updater, clients pause and then reconnect
/// to the replacement host, and an uncertain write is reconciled before writes resume.
/// </summary>
[TestClass]
public sealed class SharedHostUpdateHandoffTests
{
    private const string Body = "Framing.\n\n## Subtasks\n\n### [ ] First step\n### [ ] Second step\n";

    private sealed class NeverLauncher : IHostLauncher
    {
        public void Start(HostEndpoint endpoint) { }
    }

    private sealed class RunningHost(HostServer server, Task<bool> run) : IAsyncDisposable
    {
        public Task<bool> Run => run;

        public async ValueTask DisposeAsync()
        {
            await server.DisposeAsync();
            await run;
        }
    }

    private static RunningHost StartHost(HostTestHarness h, Action<string>? checkpoint = null)
    {
        var server = new HostServer(new HostServerOptions(
            h.VaultRoot, h.UiStatePath, TimeSpan.FromMinutes(5), TimeSpan.FromMilliseconds(50), TimeProvider.System,
            checkpoint));
        return new RunningHost(server, server.RunAsync(CancellationToken.None));
    }

    private static async Task<IHostSession> OpenLiveAsync(HostTestHarness h, string role, HostClientInfo? info = null)
    {
        var session = new PipeHostClient(h.Endpoint, new NeverLauncher(), TimeSpan.FromSeconds(10))
            .Open(info ?? new HostClientInfo(role, "test"));
        Assert.IsTrue(await HostTestHarness.WaitUntilAsync(() => session.State == HostConnectionState.Live));
        return session;
    }

    private static CompleteSubtaskCommand Complete(TaskDetailSnapshot detail, string text, string? commandId = null) =>
        new(commandId ?? $"cmd-{Guid.NewGuid():N}", detail.TaskId, detail.ResourceRevision!,
            detail.Subtasks!.First(s => s.Text == text));

    private static string TaskFile(HostTestHarness h) => File.ReadAllText(Path.Combine(h.TodoPath, "task-a.md"));

    [TestMethod]
    public async Task UncertainWrite_IsReconciledByItsOriginalCommandIdBeforeWritesResume()
    {
        await using var h = new HostTestHarness();
        h.WriteTask("task-a", "Task A", myDay: h.D(0), body: Body);
        var dying = StartHost(h, point =>
        {
            if (point == "subtask-committed") throw new HostInterruptedException(point);
        });
        await using var rex = await OpenLiveAsync(h, "rex");
        var detail = await rex.GetTaskDetailAsync("task-a", CancellationToken.None);
        var command = Complete(detail, "First step", "cmd-original");
        var reconciled = new ConcurrentQueue<(ReconciledCommand Result, HostConnectionState State)>();
        rex.CommandReconciled += (_, r) => reconciled.Enqueue((r, rex.State));

        await Assert.ThrowsExactlyAsync<HostUnavailableException>(
            () => rex.CompleteSubtaskAsync(command, CancellationToken.None));
        await dying.DisposeAsync();
        var committed = TaskFile(h);
        StringAssert.Contains(committed, "[x] First step");

        await using var replacement = StartHost(h);

        Assert.IsTrue(await HostTestHarness.WaitUntilAsync(() => rex.State == HostConnectionState.Live));
        Assert.AreEqual(1, reconciled.Count);
        Assert.IsTrue(reconciled.TryPeek(out var first));
        Assert.AreEqual("cmd-original", first.Result.CommandId);
        Assert.AreEqual(CommandStatus.Committed, first.Result.Status);
        Assert.IsTrue(first.Result.Replayed);
        Assert.AreNotEqual(HostConnectionState.Live, first.State, "Reconciliation must finish before writes are re-enabled.");
        Assert.AreEqual(committed, TaskFile(h), "Reconciling must not repeat the write.");
    }

    [TestMethod]
    [DataRow(1, "client")]
    [DataRow(-1, "host")]
    public async Task IncompatibleVersions_KeepWritesDisabledAndNameWhichSideToUpdate(int delta, string who)
    {
        await using var h = new HostTestHarness();
        h.WriteTask("task-a", "Task A", myDay: h.D(0), body: Body);
        await using var host = StartHost(h);
        await using var session = new PipeHostClient(h.Endpoint, new NeverLauncher(), TimeSpan.FromSeconds(5))
            .Open(new HostClientInfo("native", "test") { ProtocolMajor = HostProtocol.Major + delta });
        Assert.IsTrue(await HostTestHarness.WaitUntilAsync(() => session.State == HostConnectionState.Incompatible));
        StringAssert.Contains(session.IncompatibleReason!, "Update or restart");
        StringAssert.Contains(session.IncompatibleReason!, who, StringComparison.OrdinalIgnoreCase);

        var target = new SubtaskTarget(0, "First step", 1, "todo", false);
        var ex = await Assert.ThrowsExactlyAsync<HostUnavailableException>(() => session.CompleteSubtaskAsync(
            new CompleteSubtaskCommand("c1", "task-a", "rev", target), CancellationToken.None));
        StringAssert.Contains(ex.Message, "Update or restart");
        StringAssert.DoesNotMatch(TaskFile(h), new System.Text.RegularExpressions.Regex(@"\[x\]"));
    }

    [TestMethod]
    public async Task AnIncompatibleClient_IsRefusedWritesByTheHostItself()
    {
        await using var h = new HostTestHarness();
        h.WriteTask("task-a", "Task A", myDay: h.D(0), body: Body);
        await using var host = StartHost(h);
        await using var rex = await OpenLiveAsync(h, "rex");
        var detail = await rex.GetTaskDetailAsync("task-a", CancellationToken.None);
        var command = Complete(detail, "First step");

        await using var pipe = new System.IO.Pipes.NamedPipeClientStream(".", h.Endpoint.PipeName, System.IO.Pipes.PipeDirection.InOut, System.IO.Pipes.PipeOptions.Asynchronous);
        await pipe.ConnectAsync(5000);
        using var reader = new StreamReader(pipe);
        await using var writer = new StreamWriter(pipe, new System.Text.UTF8Encoding(false)) { AutoFlush = true, NewLine = "\n" };
        await writer.WriteLineAsync($$"""{"id":1,"type":"hello","role":"old","protocolMajor":{{HostProtocol.Major + 1}}}""");
        var hello = await reader.ReadLineAsync().WaitAsync(TimeSpan.FromSeconds(5));
        Assert.IsNotNull(hello);
        var args = System.Text.Json.Nodes.JsonNode.Parse(
            System.Text.Json.JsonSerializer.Serialize(new { command }, HostProtocol.Json))!;
        await writer.WriteLineAsync($$"""{"id":2,"type":"completeSubtask","command":{{args["command"]!.ToJsonString()}}}""");

        var reply = await reader.ReadLineAsync().WaitAsync(TimeSpan.FromSeconds(5));

        StringAssert.Contains(reply!, "\"ok\":false");
        StringAssert.DoesNotMatch(TaskFile(h), new System.Text.RegularExpressions.Regex(@"\[x\]"));
    }

    [TestMethod]
    public async Task Drain_PausesWritesFinishesAcceptedOnesAndLetsTheHostExit()
    {
        await using var h = new HostTestHarness();
        h.WriteTask("task-a", "Task A", myDay: h.D(0), body: Body);
        var host = StartHost(h);
        await using var rex = await OpenLiveAsync(h, "rex");
        await using var native = await OpenLiveAsync(h, "native");
        var detail = await rex.GetTaskDetailAsync("task-a", CancellationToken.None);

        var outcome = await native.DrainAsync(TimeSpan.FromSeconds(5), CancellationToken.None);

        Assert.IsTrue(outcome.Drained, outcome.Message);
        Assert.IsTrue(await Task.WhenAny(host.Run, Task.Delay(5000)) == host.Run, "The host must exit once drained.");
        Assert.IsTrue(await HostTestHarness.WaitUntilAsync(() => rex.State == HostConnectionState.Stale
            || rex.State == HostConnectionState.Updating));
        var ex = await Assert.ThrowsExactlyAsync<HostUnavailableException>(
            () => rex.CompleteSubtaskAsync(Complete(detail, "First step"), CancellationToken.None));
        StringAssert.Contains(ex.Message, "not connected", StringComparison.OrdinalIgnoreCase);
        StringAssert.DoesNotMatch(TaskFile(h), new System.Text.RegularExpressions.Regex(@"\[x\]"));
        await host.DisposeAsync();
    }

    [TestMethod]
    public async Task Drain_WaitsForAnAcceptedWriteBeforeReportingDrained()
    {
        await using var h = new HostTestHarness();
        h.WriteTask("task-a", "Task A", myDay: h.D(0), body: Body);
        using var committed = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        await using var host = StartHost(h, point =>
        {
            if (point != "subtask-committed") return;
            committed.Set();
            release.Wait(TimeSpan.FromSeconds(20));
        });
        await using var rex = await OpenLiveAsync(h, "rex");
        await using var updater = await OpenLiveAsync(h, "test");
        var detail = await rex.GetTaskDetailAsync("task-a", CancellationToken.None);

        var write = rex.CompleteSubtaskAsync(Complete(detail, "First step"), CancellationToken.None);
        Assert.IsTrue(committed.Wait(TimeSpan.FromSeconds(10)));
        var drain = updater.DrainAsync(TimeSpan.FromSeconds(15), CancellationToken.None);
        await Task.Delay(400);
        Assert.IsFalse(drain.IsCompleted, "Drain must not finish while an accepted write is in flight.");
        Assert.IsFalse(host.Run.IsCompleted);

        release.Set();

        Assert.AreEqual(CommandStatus.Committed, (await write).Status, "An accepted write is never cut off.");
        Assert.IsTrue((await drain).Drained);
        StringAssert.Contains(TaskFile(h), "[x] First step");
    }

    [TestMethod]
    public async Task Drain_TimeoutLeavesTheHostRunningAndWritableAgain()
    {
        await using var h = new HostTestHarness();
        h.WriteTask("task-a", "Task A", myDay: h.D(0), body: Body);
        using var committed = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        await using var host = StartHost(h, point =>
        {
            if (point != "subtask-committed") return;
            committed.Set();
            release.Wait(TimeSpan.FromSeconds(20));
        });
        await using var rex = await OpenLiveAsync(h, "rex");
        await using var updater = await OpenLiveAsync(h, "test");
        var detail = await rex.GetTaskDetailAsync("task-a", CancellationToken.None);
        var write = rex.CompleteSubtaskAsync(Complete(detail, "First step"), CancellationToken.None);
        Assert.IsTrue(committed.Wait(TimeSpan.FromSeconds(10)));

        var outcome = await updater.DrainAsync(TimeSpan.FromMilliseconds(300), CancellationToken.None);

        Assert.IsFalse(outcome.Drained);
        StringAssert.Contains(outcome.Message!, "in flight", StringComparison.OrdinalIgnoreCase);
        release.Set();
        await write;
        Assert.IsTrue(await HostTestHarness.WaitUntilAsync(() => rex.State == HostConnectionState.Live),
            "A drain that gave up must hand writes back to clients.");
        var fresh = await rex.GetTaskDetailAsync("task-a", CancellationToken.None);
        var second = await rex.CompleteSubtaskAsync(Complete(fresh, "Second step"), CancellationToken.None);
        Assert.AreEqual(CommandStatus.Committed, second.Status);
    }

    [TestMethod]
    public async Task AfterAnUpdate_ClientsReconnectToTheReplacementHostWithAFreshSnapshotAndCanWriteAgain()
    {
        await using var h = new HostTestHarness();
        h.WriteTask("task-a", "Task A", myDay: h.D(0), body: Body);
        var old = StartHost(h);
        await using var rex = await OpenLiveAsync(h, "rex");
        await using var native = await OpenLiveAsync(h, "native");
        var snapshots = new ConcurrentQueue<MyDaySnapshot>();
        rex.Changed += (_, s) => snapshots.Enqueue(s);
        Assert.IsTrue((await native.DrainAsync(TimeSpan.FromSeconds(5), CancellationToken.None)).Drained);
        await old.Run;
        await old.DisposeAsync();
        // Something changed while no host was running.
        h.WriteTask("task-b", "Task B", myDay: h.D(0));

        await using var replacement = StartHost(h);

        Assert.IsTrue(await HostTestHarness.WaitUntilAsync(() => rex.State == HostConnectionState.Live
            && native.State == HostConnectionState.Live));
        Assert.IsTrue(await HostTestHarness.WaitUntilAsync(() => snapshots.Any(s => s.Today.Any(r => r.TaskId == "task-b"))),
            "Catch-up must deliver a fresh snapshot, not the pre-update one.");
        var detail = await rex.GetTaskDetailAsync("task-a", CancellationToken.None);
        Assert.AreEqual(CommandStatus.Committed,
            (await rex.CompleteSubtaskAsync(Complete(detail, "First step"), CancellationToken.None)).Status);
    }
}
