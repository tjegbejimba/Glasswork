using System.Diagnostics;
using Glasswork.Core.Host;
using Glasswork.Core.Services;
using Glasswork.Host;
using Glasswork.ViewModels;

namespace Glasswork.Tests.Host;

[TestClass]
public sealed class SharedHostLifetimeAndSyncTests
{
    private static string[] Ids(IEnumerable<MyDayRow> rows) => rows.Select(r => r.TaskId).OrderBy(x => x).ToArray();

    private sealed class NeverLauncher : IHostLauncher
    {
        public void Start(HostEndpoint endpoint) { }
    }

    private sealed class CountingLauncher(IHostLauncher inner) : IHostLauncher
    {
        public int Starts;
        public void Start(HostEndpoint endpoint) { Interlocked.Increment(ref Starts); inner.Start(endpoint); }
    }

    private sealed class ManualClock(DateTimeOffset start) : TimeProvider
    {
        private DateTimeOffset _now = start;
        public override DateTimeOffset GetUtcNow() => _now;
        public override TimeZoneInfo LocalTimeZone => TimeZoneInfo.Utc;
        public void Advance(TimeSpan by) => _now += by;
    }

    [TestMethod]
    public async Task NativeJoiningSecond_SharesTheSameHostAndTheSameMyDay()
    {
        await using var h = new HostTestHarness();
        h.WriteTask("pinned", "Pinned", myDay: h.D(0));

        var rex = await h.OpenLiveAsync("rex");
        var native = await h.OpenLiveAsync("native");

        Assert.AreEqual(rex.Host!.ProcessId, native.Host!.ProcessId);
        var a = await rex.GetMyDayAsync(CancellationToken.None);
        var b = await native.GetMyDayAsync(CancellationToken.None);
        CollectionAssert.AreEqual(Ids(a.Today), Ids(b.Today));
        Assert.AreEqual(a.Revision, b.Revision);
    }

    [TestMethod]
    public async Task ConcurrentFirstStarts_ConvergeOnOneHost()
    {
        await using var h = new HostTestHarness();
        h.WriteTask("pinned", "Pinned", myDay: h.D(0));
        var counting = new CountingLauncher(h.Launcher(idleTimeoutMs: 3000));

        var sessions = await Task.WhenAll(
            Enumerable.Range(0, 4).Select(i => h.OpenLiveAsync(i % 2 == 0 ? "rex" : "native", counting)));

        Assert.AreEqual(1, sessions.Select(s => s.Host!.ProcessId).Distinct().Count());
    }

    [TestMethod]
    public async Task HostOutlivesTheFirstClientAndExitsAfterTheLastIsGone()
    {
        await using var h = new HostTestHarness();
        h.WriteTask("pinned", "Pinned", myDay: h.D(0));
        var launcher = h.Launcher(idleTimeoutMs: 1000);

        var first = await h.OpenLiveAsync("rex", launcher);
        var second = await h.OpenLiveAsync("native", launcher);
        var pid = first.Host!.ProcessId;

        await first.DisposeAsync();
        await Task.Delay(2500);
        Assert.IsTrue(HostTestHarness.IsRunning(pid), "The host must survive while a client remains.");
        await second.GetMyDayAsync(CancellationToken.None);

        await second.DisposeAsync();
        Assert.IsTrue(
            await HostTestHarness.WaitUntilAsync(() => !HostTestHarness.IsRunning(pid), 15000),
            "The host must exit once the last client has been gone for the idle timeout.");
    }

    [TestMethod]
    public async Task ExternalVaultAndDismissalEdits_ReachBothClientsWithoutInput()
    {
        await using var h = new HostTestHarness();
        h.WriteTask("pinned", "Pinned", myDay: h.D(0));
        var rex = await h.OpenLiveAsync("rex");
        var native = await h.OpenLiveAsync("native");
        var rexSeen = new List<MyDaySnapshot>();
        var nativeSeen = new List<MyDaySnapshot>();
        rex.Changed += (_, s) => { lock (rexSeen) rexSeen.Add(s); };
        native.Changed += (_, s) => { lock (nativeSeen) nativeSeen.Add(s); };

        h.WriteTask("agent-added", "Added by an agent", myDay: h.D(0));
        Assert.IsTrue(await HostTestHarness.WaitUntilAsync(() =>
            Contains(rexSeen, "agent-added") && Contains(nativeSeen, "agent-added")));

        h.SetDismissed("agent-added", h.Today);
        Assert.IsTrue(await HostTestHarness.WaitUntilAsync(() =>
            LastLacks(rexSeen, "agent-added") && LastLacks(nativeSeen, "agent-added")));
    }

    private static bool Contains(List<MyDaySnapshot> seen, string id)
    {
        lock (seen) return seen.Count > 0 && seen[^1].Today.Any(r => r.TaskId == id);
    }

    private static bool LastLacks(List<MyDaySnapshot> seen, string id)
    {
        lock (seen) return seen.Count > 0 && seen[^1].Today.All(r => r.TaskId != id);
    }

    [TestMethod]
    public async Task WhenTheHostCannotStart_OpenDoesNotBlockAndReadsFailWithNoFallback()
    {
        await using var h = new HostTestHarness();
        h.WriteTask("pinned", "Pinned", myDay: h.D(0));

        var stopwatch = Stopwatch.StartNew();
        var session = new PipeHostClient(h.Endpoint, new NeverLauncher(), TimeSpan.FromMilliseconds(600))
            .Open(new HostClientInfo("native", "test"));
        Assert.IsTrue(stopwatch.ElapsedMilliseconds < 500, "Open must return without waiting for the host.");

        await Assert.ThrowsExactlyAsync<HostUnavailableException>(
            () => session.GetMyDayAsync(CancellationToken.None));
        await session.DisposeAsync();
    }

    [TestMethod]
    public async Task KilledHost_GoesStaleThenRecoversWithCatchUp()
    {
        await using var h = new HostTestHarness();
        h.WriteTask("pinned", "Pinned", myDay: h.D(0));
        var session = await h.OpenLiveAsync("native", h.Launcher(idleTimeoutMs: 5000));
        var states = new List<HostConnectionState>();
        var snapshots = new List<MyDaySnapshot>();
        session.StateChanged += (_, s) => { lock (states) states.Add(s); };
        session.Changed += (_, s) => { lock (snapshots) snapshots.Add(s); };
        var oldPid = session.Host!.ProcessId;

        Process.GetProcessById(oldPid).Kill(entireProcessTree: true);
        h.WriteTask("while-away", "Added while the host was down", myDay: h.D(0));

        Assert.IsTrue(await HostTestHarness.WaitUntilAsync(() => Contains(snapshots, "while-away")));
        lock (states) CollectionAssert.Contains(states, HostConnectionState.Stale);
        Assert.AreEqual(HostConnectionState.Live, session.State);
        Assert.AreNotEqual(oldPid, session.Host!.ProcessId);
        h.TrackHost(session);
    }

    [TestMethod]
    public async Task Rollover_PublishesTheNextDaysEligibilityToClients()
    {
        await using var h = new HostTestHarness();
        h.WriteTask("due-tomorrow", "Due tomorrow", due: h.D(1));
        var clock = new ManualClock(new DateTimeOffset(h.Today.ToDateTime(new TimeOnly(12, 0)), TimeSpan.Zero));

        await using var server = new HostServer(new HostServerOptions(
            h.VaultRoot, h.UiStatePath, TimeSpan.FromMinutes(5), TimeSpan.FromMilliseconds(50), clock));
        var run = server.RunAsync(CancellationToken.None);
        var session = new PipeHostClient(h.Endpoint, new NeverLauncher()).Open(new HostClientInfo("rex", "test"));
        var seen = new List<MyDaySnapshot>();
        session.Changed += (_, s) => { lock (seen) seen.Add(s); };

        Assert.IsTrue(await HostTestHarness.WaitUntilAsync(() => seen.Count > 0));
        Assert.IsFalse(Contains(seen, "due-tomorrow"));

        clock.Advance(TimeSpan.FromDays(1));
        Assert.IsTrue(await HostTestHarness.WaitUntilAsync(() => Contains(seen, "due-tomorrow")));
        Assert.AreEqual(h.Today.AddDays(1).ToString("yyyy-MM-dd"), seen[^1].LocalDay);

        await session.DisposeAsync();
        await server.DisposeAsync();
        await run;
    }

    [TestMethod]
    public async Task Snapshot_CarriesPbiGroupingAndPromotedSubtasksForNativeRehydration()
    {
        await using var h = new HostTestHarness();
        h.WriteTask("pbi", "Container PBI", type: "pbi", due: h.D(0));
        h.WriteTask("child", "Child under PBI", parent: "pbi", myDay: h.D(0));
        h.WriteTask(
            "with-sub", "Has flagged subtask",
            body: "## Subtasks\n\n### [ ] First\n\n### [ ] Flagged\n- my_day: true\n");

        var session = await h.OpenLiveAsync("native");
        var snapshot = await session.GetMyDayAsync(CancellationToken.None);

        var pbi = snapshot.Today.Single(r => r.TaskId == "pbi");
        CollectionAssert.AreEqual(new[] { "child" }, pbi.Children!.Select(c => c.TaskId).ToArray());
        var withSub = snapshot.Today.Single(r => r.TaskId == "with-sub");
        Assert.AreEqual(1, withSub.TodaysSubtasks!.Single().Index);

        var composition = MyDaySnapshotHydrator.ToComposition(snapshot);
        var rebuilt = composition.TodayTasks.Single(t => t.Id == "with-sub");
        Assert.AreEqual("Flagged", rebuilt.TodaysSubtasks!.Single().Text);
        Assert.AreEqual(2, rebuilt.Subtasks.Count);
        Assert.AreEqual("child", composition.TodayTasks.Single(t => t.Id == "pbi").TodaysChildren!.Single().Id);
    }

    [TestMethod]
    public async Task IncompatibleProtocolMajor_IsReportedNotServed()
    {
        await using var h = new HostTestHarness();
        h.WriteTask("pinned", "Pinned", myDay: h.D(0));
        await h.OpenLiveAsync("rex");

        var future = new PipeHostClient(h.Endpoint, new NeverLauncher(), TimeSpan.FromSeconds(5))
            .Open(new HostClientInfo("native", "test") { ProtocolMajor = HostProtocol.Major + 1 });
        await Assert.ThrowsExactlyAsync<HostUnavailableException>(
            () => future.GetMyDayAsync(CancellationToken.None));
        Assert.AreEqual(HostConnectionState.Incompatible, future.State);
        await future.DisposeAsync();
    }

    private static MyDayViewModel NativeViewModel(HostTestHarness h, IMyDaySnapshotSource source)
    {
        var vault = new VaultService(h.TodoPath);
        var index = new IndexService(vault);
        index.EnsureLoaded();
        return new MyDayViewModel(vault, new TaskService(vault, index), index, null, null, null, source);
    }

    [TestMethod]
    public async Task NativeMyDay_ReadsRowsThroughTheHostWithoutBlockingTheCaller()
    {
        await using var h = new HostTestHarness();
        h.WriteTask("pinned", "Pinned", myDay: h.D(0));
        h.WriteTask("dismissed", "Dismissed", myDay: h.D(0));
        h.SetDismissed("dismissed", h.Today);
        var session = h.Open("native");
        var vm = NativeViewModel(h, session);

        var stopwatch = Stopwatch.StartNew();
        vm.Refresh();
        Assert.IsTrue(stopwatch.ElapsedMilliseconds < 500, "Refresh must not block on the host.");

        Assert.IsTrue(await HostTestHarness.WaitUntilAsync(() => vm.TodayTasks.Count == 1));
        Assert.AreEqual("pinned", vm.TodayTasks[0].Id);
        h.TrackHost(session);
    }

    [TestMethod]
    public async Task NativeMyDay_WithADeadHostShowsAnErrorInsteadOfReadingFilesDirectly()
    {
        await using var h = new HostTestHarness();
        h.WriteTask("pinned", "Pinned", myDay: h.D(0));
        var session = new PipeHostClient(h.Endpoint, new NeverLauncher(), TimeSpan.FromMilliseconds(400))
            .Open(new HostClientInfo("native", "test"));
        var vm = NativeViewModel(h, session);

        vm.Refresh();

        Assert.IsTrue(await HostTestHarness.WaitUntilAsync(() => vm.ErrorMessage is not null));
        Assert.AreEqual(0, vm.TodayTasks.Count);
        await session.DisposeAsync();
    }
}
