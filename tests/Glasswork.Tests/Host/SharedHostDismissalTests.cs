using Glasswork.Core.Host;
using Glasswork.Host;

namespace Glasswork.Tests.Host;

[TestClass]
public sealed class SharedHostDismissalTests
{
    private static bool Lacks(List<MyDaySnapshot> seen, string id)
    {
        lock (seen) return seen.Count > 0 && seen[^1].Today.All(r => r.TaskId != id);
    }

    private static RemoveFromMyDayCommand Remove(MyDaySnapshot view, params string[] ids) =>
        new(Guid.NewGuid().ToString("N"), view.LocalDay,
            ids.Select(id => new RemovalTarget(id, view.Today.Single(r => r.TaskId == id).ResourceRevision)).ToList());

    [TestMethod]
    public async Task NativeDismissalOfADueOnlyTask_UpdatesRexWithoutInput_LeavesTheFileAlone_AndSurvivesReconnect()
    {
        await using var h = new HostTestHarness();
        h.WriteTask("due-only", "Due yesterday", due: h.D(-1));
        h.WriteTask("anchor", "Selection anchor", myDay: h.D(0));
        var taskFile = Path.Combine(h.TodoPath, "due-only.md");
        var before = File.ReadAllBytes(taskFile);

        var rex = await h.OpenLiveAsync("rex");
        var rexSeen = new List<MyDaySnapshot>();
        rex.Changed += (_, s) => { lock (rexSeen) rexSeen.Add(s); };
        var native = await h.OpenLiveAsync("native");
        var nativeSeen = new List<MyDaySnapshot>();
        native.Changed += (_, s) => { lock (nativeSeen) nativeSeen.Add(s); };
        var view = await native.GetMyDayAsync(CancellationToken.None);
        CollectionAssert.AreEquivalent(new[] { "due-only", "anchor" }, view.Today.Select(r => r.TaskId).ToArray());

        var outcome = await native.RemoveFromMyDayAsync(Remove(view, "due-only"), CancellationToken.None);

        Assert.AreEqual(CommandStatus.Committed, outcome.Status);
        Assert.IsTrue(await HostTestHarness.WaitUntilAsync(() => Lacks(rexSeen, "due-only") && Lacks(nativeSeen, "due-only")));
        CollectionAssert.AreEqual(before, File.ReadAllBytes(taskFile), "A due-only dismissal must not rewrite the Task.");
        Assert.IsTrue(rexSeen[^1].Today.Any(r => r.TaskId == "anchor"));

        await rex.DisposeAsync();
        var reconnected = await h.OpenLiveAsync("rex");
        var fresh = await reconnected.GetMyDayAsync(CancellationToken.None);
        CollectionAssert.AreEqual(new[] { "anchor" }, fresh.Today.Select(r => r.TaskId).ToArray());
        CollectionAssert.AreEqual(before, File.ReadAllBytes(taskFile));
    }

    [TestMethod]
    public async Task NativeMyDayRemoval_GoesThroughTheHost_RemovesFromBothClients_AndKeepsTheTaskFile()
    {
        await using var h = new HostTestHarness();
        h.WriteTask("due-only", "Due yesterday", due: h.D(-1));
        h.WriteTask("pinned-due", "Pinned and due", due: h.D(-1), myDay: h.D(0));
        h.WriteTask("anchor", "Anchor", myDay: h.D(0));
        var dueOnlyBytes = File.ReadAllBytes(Path.Combine(h.TodoPath, "due-only.md"));
        var rex = await h.OpenLiveAsync("rex");
        var rexSeen = new List<MyDaySnapshot>();
        rex.Changed += (_, s) => { lock (rexSeen) rexSeen.Add(s); };
        var native = h.Open("native");
        var vm = NativeViewModel(h, native);
        vm.Refresh();
        Assert.IsTrue(await HostTestHarness.WaitUntilAsync(() => vm.TodayTasks.Count == 3));

        vm.RemoveFromMyDayCommand.Execute(vm.TodayTasks.Single(t => t.Id == "due-only"));
        vm.RemoveFromMyDayCommand.Execute(vm.TodayTasks.Single(t => t.Id == "pinned-due"));

        Assert.IsTrue(await HostTestHarness.WaitUntilAsync(() =>
            vm.TodayTasks.Select(t => t.Id).SequenceEqual(["anchor"])));
        Assert.IsTrue(await HostTestHarness.WaitUntilAsync(() =>
        {
            lock (rexSeen) return rexSeen.Count > 0 && rexSeen[^1].Today.Select(r => r.TaskId).SequenceEqual(["anchor"]);
        }));
        CollectionAssert.AreEqual(dueOnlyBytes, File.ReadAllBytes(Path.Combine(h.TodoPath, "due-only.md")));
        Assert.DoesNotContain("my_day", File.ReadAllText(Path.Combine(h.TodoPath, "pinned-due.md")));
        Assert.IsNull(vm.ErrorMessage);
        h.TrackHost(native);
    }

    [TestMethod]
    public async Task NativeMyDayRemoval_OfAStaleRow_ShowsTheConflictAndRefreshesWithoutOverwriting()
    {
        await using var h = new HostTestHarness();
        h.WriteTask("pinned", "Pinned", myDay: h.D(0), body: "v1");
        var native = h.Open("native");
        var vm = NativeViewModel(h, native);
        vm.Refresh();
        Assert.IsTrue(await HostTestHarness.WaitUntilAsync(() => vm.TodayTasks.Count == 1));
        var row = vm.TodayTasks[0];
        var staleRevision = row.ResourceRevision;
        h.WriteTask("pinned", "Pinned", myDay: h.D(0), body: "v2 newer");

        vm.RemoveFromMyDayCommand.Execute(row);

        Assert.IsTrue(await HostTestHarness.WaitUntilAsync(() => vm.ErrorMessage is not null));
        StringAssert.Contains(File.ReadAllText(Path.Combine(h.TodoPath, "pinned.md")), "v2 newer");
        Assert.IsTrue(await HostTestHarness.WaitUntilAsync(() =>
            vm.TodayTasks.Count == 1 && vm.TodayTasks[0].ResourceRevision != staleRevision));
        h.TrackHost(native);
    }

    private static Glasswork.ViewModels.MyDayViewModel NativeViewModel(HostTestHarness h, IMyDaySnapshotSource source)
    {
        var vault = new Glasswork.Core.Services.VaultService(h.TodoPath);
        var index = new Glasswork.Core.Services.IndexService(vault);
        index.EnsureLoaded();
        return new Glasswork.ViewModels.MyDayViewModel(
            vault, new Glasswork.Core.Services.TaskService(vault, index), index, null, null, null, source);
    }

    private sealed class NeverLauncher : IHostLauncher
    {
        public void Start(HostEndpoint endpoint) { }
    }

    private sealed class ManualClock(DateTimeOffset start) : TimeProvider
    {
        private DateTimeOffset _now = start;
        public override DateTimeOffset GetUtcNow() => _now;
        public override TimeZoneInfo LocalTimeZone => TimeZoneInfo.Utc;
        public void Advance(TimeSpan by) => _now += by;
    }

    private sealed class RunningHost(HostServer server, Task run) : IAsyncDisposable
    {
        public async ValueTask DisposeAsync()
        {
            await server.DisposeAsync();
            await run;
        }
    }

    private static RunningHost StartHost(HostTestHarness h, ManualClock clock, string? interruptAt = null)
    {
        var server = new HostServer(new HostServerOptions(
            h.VaultRoot, h.UiStatePath, TimeSpan.FromMinutes(5), TimeSpan.FromMilliseconds(50), clock,
            interruptAt is null ? null : point => { if (point == interruptAt) throw new HostInterruptedException(point); }));
        return new RunningHost(server, server.RunAsync(CancellationToken.None));
    }

    private static ManualClock ClockFor(HostTestHarness h) =>
        new(new DateTimeOffset(h.Today.ToDateTime(new TimeOnly(12, 0)), TimeSpan.Zero));

    private static IHostSession OpenSession(HostTestHarness h, string role = "native") =>
        new PipeHostClient(h.Endpoint, new NeverLauncher()).Open(new HostClientInfo(role, "test"));

    private static async Task WaitLiveAsync(IHostSession session) =>
        Assert.IsTrue(await HostTestHarness.WaitUntilAsync(() => session.State == HostConnectionState.Live));

    private string ReadUiState(HostTestHarness h) => File.ReadAllText(h.UiStatePath);

    private static void SeedUnrelatedUiState(HostTestHarness h) =>
        File.WriteAllText(h.UiStatePath, "{\"unrelated.key\":\"keep-me\",\"view.sort\":42}");

    private static void AssertUnrelatedUiStatePreserved(HostTestHarness h)
    {
        var text = File.ReadAllText(h.UiStatePath);
        StringAssert.Contains(text, "keep-me");
        StringAssert.Contains(text, "view.sort");
    }

    [TestMethod]
    public async Task PinnedAndDueRemoval_ClearsThePinAndDismissesBeforeReportingSuccess()
    {
        await using var h = new HostTestHarness();
        h.WriteTask("pinned-due", "Pinned and due", due: h.D(-1), myDay: h.D(0), body: "Keep this body.");
        SeedUnrelatedUiState(h);
        await using var host = StartHost(h, ClockFor(h));
        await using var session = OpenSession(h);
        await WaitLiveAsync(session);
        var view = await session.GetMyDayAsync(CancellationToken.None);

        var outcome = await session.RemoveFromMyDayAsync(Remove(view, "pinned-due"), CancellationToken.None);

        Assert.AreEqual(CommandStatus.Committed, outcome.Status);
        var file = File.ReadAllText(Path.Combine(h.TodoPath, "pinned-due.md"));
        Assert.DoesNotContain("my_day", file);
        StringAssert.Contains(file, "Keep this body.");
        StringAssert.Contains(file, "due:");
        StringAssert.Contains(ReadUiState(h), $"dismissed.{h.D(0)}.pinned-due");
        AssertUnrelatedUiStatePreserved(h);
        CollectionAssert.DoesNotContain(
            outcome.Snapshot!.Today.Select(r => r.TaskId).ToArray(), "pinned-due");
    }

    [TestMethod]
    public async Task InterruptionBetweenStores_IsNotReportedAsSuccessAndRecoversWhenStateStillMatches()
    {
        await using var h = new HostTestHarness();
        h.WriteTask("pinned-due", "Pinned and due", due: h.D(-1), myDay: h.D(0));
        h.WriteTask("anchor", "Anchor", myDay: h.D(0));
        SeedUnrelatedUiState(h);
        var clock = ClockFor(h);
        var host = StartHost(h, clock, interruptAt: "pin-cleared");
        await using var session = OpenSession(h);
        await WaitLiveAsync(session);
        var view = await session.GetMyDayAsync(CancellationToken.None);
        var command = Remove(view, "pinned-due");

        var unknown = await Assert.ThrowsExactlyAsync<HostUnavailableException>(
            () => session.RemoveFromMyDayAsync(command, CancellationToken.None));
        Assert.IsTrue(unknown.OutcomeUnknown, "A lost acknowledgement must be distinguishable from a refused write.");
        await host.DisposeAsync();
        Assert.DoesNotContain("my_day", File.ReadAllText(Path.Combine(h.TodoPath, "pinned-due.md")));
        Assert.DoesNotContain("dismissed.", ReadUiState(h), "The dismissal was never saved.");

        await using var restarted = StartHost(h, clock);
        await WaitLiveAsync(session);
        var outcome = await session.GetCommandOutcomeAsync(command.CommandId, CancellationToken.None);

        Assert.AreEqual(CommandStatus.Committed, outcome.Status);
        StringAssert.Contains(ReadUiState(h), $"dismissed.{h.D(0)}.pinned-due");
        AssertUnrelatedUiStatePreserved(h);
        var fresh = await session.GetMyDayAsync(CancellationToken.None);
        CollectionAssert.AreEqual(new[] { "anchor" }, fresh.Today.Select(r => r.TaskId).ToArray());
    }

    [TestMethod]
    public async Task ACorruptRemovalJournal_IsSetAsideAndRefusesNewRemovalsInsteadOfBeingOverwritten()
    {
        await using var h = new HostTestHarness();
        h.WriteTask("due-only", "Due yesterday", due: h.D(-1));
        h.WriteTask("anchor", "Anchor", myDay: h.D(0));
        var journal = Path.ChangeExtension(Path.GetFullPath(h.UiStatePath), ".host-intents.json");
        File.WriteAllText(journal, "{ \"intents\": [ {truncated");
        await using var host = StartHost(h, ClockFor(h));
        await using var session = OpenSession(h);
        await WaitLiveAsync(session);
        var view = await session.GetMyDayAsync(CancellationToken.None);

        var outcome = await session.RemoveFromMyDayAsync(Remove(view, "due-only"), CancellationToken.None);

        Assert.AreNotEqual(CommandStatus.Committed, outcome.Status);
        StringAssert.Contains(outcome.Message ?? string.Empty, "corrupt");
        var aside = Directory.GetFiles(Path.GetDirectoryName(journal)!, Path.GetFileName(journal) + ".corrupt-*");
        Assert.HasCount(1, aside);
        Assert.AreEqual("{ \"intents\": [ {truncated", File.ReadAllText(aside[0]));
        Assert.IsFalse(File.Exists(journal), "No new journal may be written while the corrupt one is unhandled.");
    }

    [TestMethod]
    public async Task ASecondHostForTheSameEndpoint_ClaimsNothingAndNeverRegistersOrRecovers()
    {
        await using var h = new HostTestHarness();
        h.WriteTask("anchor", "Anchor", myDay: h.D(0));
        var clock = ClockFor(h);
        await using var first = StartHost(h, clock);
        await using var session = OpenSession(h);
        await WaitLiveAsync(session);
        var claimed = 0;
        var second = new HostServer(new HostServerOptions(
            h.VaultRoot, h.UiStatePath, TimeSpan.FromMinutes(5), TimeSpan.FromMilliseconds(50), clock,
            OnClaimed: () => Interlocked.Increment(ref claimed)));

        Assert.IsFalse(await second.RunAsync(CancellationToken.None));
        await second.DisposeAsync();

        Assert.AreEqual(0, claimed);
    }

    [TestMethod]
    public async Task AConnectedClientThatHasNotSubscribedYet_KeepsAnIdleHostAlive()
    {
        await using var h = new HostTestHarness();
        h.WriteTask("anchor", "Anchor", myDay: h.D(0));
        await using var server = new HostServer(new HostServerOptions(
            h.VaultRoot, h.UiStatePath, TimeSpan.FromMilliseconds(200), TimeSpan.FromMilliseconds(50), ClockFor(h)));
        var run = server.RunAsync(CancellationToken.None);
        await using var pipe = new System.IO.Pipes.NamedPipeClientStream(
            ".", h.Endpoint.PipeName, System.IO.Pipes.PipeDirection.InOut,
            System.IO.Pipes.PipeOptions.Asynchronous | System.IO.Pipes.PipeOptions.CurrentUserOnly);
        await pipe.ConnectAsync(5000);

        await Task.Delay(1500);

        Assert.IsFalse(run.IsCompleted, "A connected client must hold the host open.");
    }

    [TestMethod]
    public async Task OutcomeWatch_DeliversTheSettledOutcomeOfAWriteWhoseAcknowledgementWasLost()
    {
        await using var h = new HostTestHarness();
        h.WriteTask("pinned-due", "Pinned and due", due: h.D(-1), myDay: h.D(0));
        h.WriteTask("anchor", "Anchor", myDay: h.D(0));
        var clock = ClockFor(h);
        var host = StartHost(h, clock, interruptAt: "pin-cleared");
        await using var session = OpenSession(h);
        await WaitLiveAsync(session);
        var view = await session.GetMyDayAsync(CancellationToken.None);
        var command = Remove(view, "pinned-due");
        using var watch = new CommandOutcomeWatch(session, command.CommandId);

        var unknown = await Assert.ThrowsExactlyAsync<HostUnavailableException>(
            () => session.RemoveFromMyDayAsync(command, CancellationToken.None));
        Assert.IsTrue(unknown.OutcomeUnknown);
        var settled = new TaskCompletionSource<ReconciledCommand>(TaskCreationOptions.RunContinuationsAsynchronously);
        watch.WhenSettled(settled.SetResult);
        await host.DisposeAsync();

        await using var restarted = StartHost(h, clock);
        var result = await settled.Task.WaitAsync(TimeSpan.FromSeconds(30));

        Assert.AreEqual(command.CommandId, result.CommandId);
        Assert.AreEqual(CommandStatus.Committed, result.Status);
    }

    [TestMethod]
    public async Task InterruptionBeforeAnyStoreChanges_ThenAnEditToTheTask_RecoversAsAConflictWithoutOverwriting()
    {
        await using var h = new HostTestHarness();
        h.WriteTask("pinned-due", "Pinned and due", due: h.D(-1), myDay: h.D(0));
        SeedUnrelatedUiState(h);
        var clock = ClockFor(h);
        var host = StartHost(h, clock, interruptAt: "intent-saved");
        await using var session = OpenSession(h);
        await WaitLiveAsync(session);
        var view = await session.GetMyDayAsync(CancellationToken.None);
        var command = Remove(view, "pinned-due");
        await Assert.ThrowsExactlyAsync<HostUnavailableException>(
            () => session.RemoveFromMyDayAsync(command, CancellationToken.None));
        await host.DisposeAsync();

        h.WriteTask("pinned-due", "Edited elsewhere meanwhile", due: h.D(-1), myDay: h.D(0));
        var editedBytes = File.ReadAllBytes(Path.Combine(h.TodoPath, "pinned-due.md"));

        await using var restarted = StartHost(h, clock);
        await WaitLiveAsync(session);
        var outcome = await session.GetCommandOutcomeAsync(command.CommandId, CancellationToken.None);

        Assert.AreEqual(CommandStatus.Conflict, outcome.Status);
        CollectionAssert.AreEqual(editedBytes, File.ReadAllBytes(Path.Combine(h.TodoPath, "pinned-due.md")));
        Assert.DoesNotContain("dismissed.", ReadUiState(h));
        AssertUnrelatedUiStatePreserved(h);
        var fresh = await session.GetMyDayAsync(CancellationToken.None);
        Assert.AreEqual("Edited elsewhere meanwhile", fresh.Today.Single(r => r.TaskId == "pinned-due").Title);
    }

    [TestMethod]
    public async Task InterruptionAcrossMidnight_RecoversAsAConflictAndNeverDismissesAnotherDay()
    {
        await using var h = new HostTestHarness();
        h.WriteTask("pinned-due", "Pinned and due", due: h.D(-1), myDay: h.D(0));
        SeedUnrelatedUiState(h);
        var clock = ClockFor(h);
        var host = StartHost(h, clock, interruptAt: "intent-saved");
        await using var session = OpenSession(h);
        await WaitLiveAsync(session);
        var view = await session.GetMyDayAsync(CancellationToken.None);
        var command = Remove(view, "pinned-due");
        await Assert.ThrowsExactlyAsync<HostUnavailableException>(
            () => session.RemoveFromMyDayAsync(command, CancellationToken.None));
        await host.DisposeAsync();
        var before = File.ReadAllBytes(Path.Combine(h.TodoPath, "pinned-due.md"));

        clock.Advance(TimeSpan.FromDays(1));
        await using var restarted = StartHost(h, clock);
        await WaitLiveAsync(session);
        var outcome = await session.GetCommandOutcomeAsync(command.CommandId, CancellationToken.None);

        Assert.AreEqual(CommandStatus.Conflict, outcome.Status);
        CollectionAssert.AreEqual(before, File.ReadAllBytes(Path.Combine(h.TodoPath, "pinned-due.md")));
        Assert.DoesNotContain("dismissed.", ReadUiState(h));
        AssertUnrelatedUiStatePreserved(h);
        var fresh = await session.GetMyDayAsync(CancellationToken.None);
        Assert.AreEqual(h.Today.AddDays(1).ToString("yyyy-MM-dd"), fresh.LocalDay);
    }

    [TestMethod]
    public async Task ARemovalFromAViewOfAnEarlierDay_IsAConflictAndChangesNothing()
    {
        await using var h = new HostTestHarness();
        h.WriteTask("due-only", "Due yesterday", due: h.D(-1));
        var clock = ClockFor(h);
        await using var host = StartHost(h, clock);
        await using var session = OpenSession(h);
        await WaitLiveAsync(session);
        var view = await session.GetMyDayAsync(CancellationToken.None);
        clock.Advance(TimeSpan.FromDays(1));

        var outcome = await session.RemoveFromMyDayAsync(Remove(view, "due-only"), CancellationToken.None);

        Assert.AreEqual(CommandStatus.Conflict, outcome.Status);
        Assert.DoesNotContain("dismissed.", ReadUiState(h));
    }

    [TestMethod]
    public async Task StaleTargetRevision_ForAPinnedTask_IsAConflictAndKeepsTheNewerContent()
    {
        await using var h = new HostTestHarness();
        h.WriteTask("pinned", "Pinned", myDay: h.D(0), body: "v1");
        await using var host = StartHost(h, ClockFor(h));
        await using var session = OpenSession(h);
        await WaitLiveAsync(session);
        var view = await session.GetMyDayAsync(CancellationToken.None);
        h.WriteTask("pinned", "Pinned", myDay: h.D(0), body: "v2 newer");

        var outcome = await session.RemoveFromMyDayAsync(Remove(view, "pinned"), CancellationToken.None);

        Assert.AreEqual(CommandStatus.Conflict, outcome.Status);
        StringAssert.Contains(File.ReadAllText(Path.Combine(h.TodoPath, "pinned.md")), "v2 newer");
        StringAssert.Contains(File.ReadAllText(Path.Combine(h.TodoPath, "pinned.md")), "my_day");
        Assert.DoesNotContain("dismissed.", ReadUiState(h));
    }

    [TestMethod]
    public async Task ResubmittingACommandAfterALostReply_ReturnsTheRecordedOutcomeWithoutRepeatingIt()
    {
        await using var h = new HostTestHarness();
        h.WriteTask("pinned-due", "Pinned and due", due: h.D(-1), myDay: h.D(0));
        await using var host = StartHost(h, ClockFor(h));
        await using var session = OpenSession(h);
        await WaitLiveAsync(session);
        var view = await session.GetMyDayAsync(CancellationToken.None);
        var command = Remove(view, "pinned-due");
        var first = await session.RemoveFromMyDayAsync(command, CancellationToken.None);
        var bytes = File.ReadAllBytes(Path.Combine(h.TodoPath, "pinned-due.md"));

        var again = await session.RemoveFromMyDayAsync(command, CancellationToken.None);

        Assert.AreEqual(CommandStatus.Committed, first.Status);
        Assert.AreEqual(CommandStatus.Committed, again.Status);
        Assert.IsTrue(again.Replayed);
        CollectionAssert.AreEqual(bytes, File.ReadAllBytes(Path.Combine(h.TodoPath, "pinned-due.md")));
        Assert.AreEqual(CommandStatus.Unknown,
            (await session.GetCommandOutcomeAsync("never-sent", CancellationToken.None)).Status);
    }

    [TestMethod]
    public async Task RemovingAPbiGroup_DismissesTheContainerAndItsChildrenTogether()
    {
        await using var h = new HostTestHarness();
        h.WriteTask("pbi", "Container PBI", type: "pbi", due: h.D(0));
        h.WriteTask("child", "Child under PBI", parent: "pbi", myDay: h.D(0));
        h.WriteTask("other", "Other", myDay: h.D(0));
        await using var host = StartHost(h, ClockFor(h));
        await using var session = OpenSession(h);
        await WaitLiveAsync(session);
        var view = await session.GetMyDayAsync(CancellationToken.None);
        var group = view.Today.Single(r => r.TaskId == "pbi");
        var targets = group.Children!.Select(c => new RemovalTarget(c.TaskId, c.ResourceRevision))
            .Append(new RemovalTarget("pbi", group.ResourceRevision)).ToList();

        var outcome = await session.RemoveFromMyDayAsync(
            new RemoveFromMyDayCommand("group-1", view.LocalDay, targets), CancellationToken.None);

        Assert.AreEqual(CommandStatus.Committed, outcome.Status);
        CollectionAssert.AreEqual(new[] { "other" }, outcome.Snapshot!.Today.Select(r => r.TaskId).ToArray());
    }

    [TestMethod]
    public async Task WhileDisconnected_WritesAreRejectedNotQueued_AndReconnectCatchesUpBeforeWritesResume()
    {
        await using var h = new HostTestHarness();
        h.WriteTask("due-only", "Due yesterday", due: h.D(-1));
        var clock = ClockFor(h);
        var host = StartHost(h, clock);
        await using var session = OpenSession(h);
        var seen = new List<MyDaySnapshot>();
        session.Changed += (_, s) => { lock (seen) seen.Add(s); };
        await WaitLiveAsync(session);
        var view = await session.GetMyDayAsync(CancellationToken.None);
        var command = Remove(view, "due-only");
        await host.DisposeAsync();
        Assert.IsTrue(await HostTestHarness.WaitUntilAsync(() => session.State == HostConnectionState.Stale));
        h.WriteTask("missed", "Added while disconnected", myDay: h.D(0));

        await Assert.ThrowsExactlyAsync<HostUnavailableException>(
            () => session.RemoveFromMyDayAsync(command, CancellationToken.None));

        await using var restarted = StartHost(h, clock);
        await WaitLiveAsync(session);
        Assert.IsTrue(await HostTestHarness.WaitUntilAsync(() =>
        {
            lock (seen) return seen[^1].Today.Any(r => r.TaskId == "missed");
        }), "Reconnect must deliver a fresh snapshot with the missed change.");
        var fresh = await session.GetMyDayAsync(CancellationToken.None);
        CollectionAssert.AreEquivalent(new[] { "due-only", "missed" }, fresh.Today.Select(r => r.TaskId).ToArray());
        Assert.DoesNotContain("dismissed.", ReadUiState(h), "The rejected write must not have been queued.");
    }

    [TestMethod]
    public async Task AnExternalDismissalAndItsUndo_ReachClientsThroughTheUiStateWatcher()
    {
        await using var h = new HostTestHarness();
        h.WriteTask("due-only", "Due yesterday", due: h.D(-1));
        await using var host = StartHost(h, ClockFor(h));
        await using var session = OpenSession(h);
        var seen = new List<MyDaySnapshot>();
        session.Changed += (_, s) => { lock (seen) seen.Add(s); };
        await WaitLiveAsync(session);

        h.SetDismissed("due-only", h.Today);
        Assert.IsTrue(await HostTestHarness.WaitUntilAsync(() => Lacks(seen, "due-only")));

        h.SetDismissed("due-only", h.Today, dismissed: false);
        Assert.IsTrue(await HostTestHarness.WaitUntilAsync(() =>
        {
            lock (seen) return seen[^1].Today.Any(r => r.TaskId == "due-only");
        }));
    }
}
