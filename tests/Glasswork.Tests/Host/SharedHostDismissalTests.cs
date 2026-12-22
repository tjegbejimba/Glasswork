using Glasswork.Core.Host;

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
}
