using System.Collections.Concurrent;
using Glasswork.Core.Host;

namespace Glasswork.Tests.Host;

[TestClass]
public sealed class SharedHostTaskDetailTests
{
    private const string Body = "Framing for the task.\n\n## Subtasks\n\n### [x] Done step\n### [ ] Open step\n";

    private static ConcurrentQueue<TaskDetailSnapshot> Collect(IHostSession session)
    {
        var seen = new ConcurrentQueue<TaskDetailSnapshot>();
        session.TaskDetailChanged += (_, detail) => seen.Enqueue(detail);
        return seen;
    }

    [TestMethod]
    public async Task OpenTaskDetail_ReturnsTheSharedProjectionWithIdentityHierarchyAndSubtaskState()
    {
        await using var h = new HostTestHarness();
        h.WriteTask("epic", "The epic", type: "pbi", myDay: h.D(0));
        h.WriteTask("child", "The child", parent: "epic", myDay: h.D(0), body: Body);
        var rex = await h.OpenLiveAsync("rex");

        var detail = await rex.OpenTaskDetailAsync("child", CancellationToken.None);
        var parent = await rex.GetTaskDetailAsync("epic", CancellationToken.None);

        Assert.AreEqual(TaskDetailAvailability.Readable, detail.Availability);
        Assert.IsTrue(detail.InMyDay);
        Assert.IsTrue(detail.IsWritable);
        var projection = detail.Projection!;
        Assert.AreEqual("child", projection.TaskId);
        Assert.AreEqual("The child", projection.Title);
        Assert.AreEqual("epic", projection.Parent);
        CollectionAssert.AreEqual(new[] { "Open step" }, projection.ActiveSubtasks.Select(s => s.Text).ToArray());
        CollectionAssert.AreEqual(new[] { "Done step" }, projection.CompletedSubtasks.Select(s => s.Text).ToArray());
        Assert.AreEqual(projection.ResourceRevision, detail.ResourceRevision);
        Assert.IsFalse(string.IsNullOrEmpty(detail.ResourceRevision));
        CollectionAssert.AreEqual(new[] { "child" }, parent.Projection!.Children.Select(c => c.Id).ToArray());

        var row = (await rex.GetMyDayAsync(CancellationToken.None)).Today
            .SelectMany(r => new[] { r }.Concat(r.Children ?? []))
            .Single(r => r.TaskId == "child");
        Assert.AreEqual(row.ResourceRevision, detail.ResourceRevision);
    }

    [TestMethod]
    public async Task OpenTaskDetail_PublishesChangesWithoutAnyRefresh()
    {
        await using var h = new HostTestHarness();
        h.WriteTask("t1", "Before", myDay: h.D(0), body: Body);
        var rex = await h.OpenLiveAsync("rex");
        var seen = Collect(rex);
        var first = await rex.OpenTaskDetailAsync("t1", CancellationToken.None);

        h.WriteTask("t1", "After", myDay: h.D(0), body: Body);

        Assert.IsTrue(await HostTestHarness.WaitUntilAsync(() => seen.Any(d => d.Projection?.Title == "After")));
        var changed = seen.Last(d => d.Projection?.Title == "After");
        Assert.AreNotEqual(first.ResourceRevision, changed.ResourceRevision);
    }

    [TestMethod]
    public async Task TaskThatLeavesMyDayWhileOpen_StaysReadableAndIsMarkedNotInMyDay()
    {
        await using var h = new HostTestHarness();
        h.WriteTask("anchor", "Anchor", myDay: h.D(0));
        h.WriteTask("due-only", "Due today", due: h.D(0), body: Body);
        var rex = await h.OpenLiveAsync("rex");
        var native = await h.OpenLiveAsync("native");
        var seen = Collect(rex);
        var open = await rex.OpenTaskDetailAsync("due-only", CancellationToken.None);
        Assert.IsTrue(open.InMyDay);
        var today = await native.GetMyDayAsync(CancellationToken.None);
        var row = today.Today.Single(r => r.TaskId == "due-only");

        await native.RemoveFromMyDayAsync(new RemoveFromMyDayCommand(
            "cmd-1", today.LocalDay, [new RemovalTarget("due-only", row.ResourceRevision)]), CancellationToken.None);

        Assert.IsTrue(await HostTestHarness.WaitUntilAsync(() => seen.Any(d => !d.InMyDay)));
        var after = seen.Last(d => d.TaskId == "due-only");
        Assert.AreEqual(TaskDetailAvailability.Readable, after.Availability);
        Assert.IsFalse(after.InMyDay);
        Assert.AreEqual("Due today", after.Projection!.Title);
        Assert.AreEqual(open.ResourceRevision, after.ResourceRevision);
    }

    [TestMethod]
    public async Task MissingTask_IsReportedAsMissingAndNotWritable()
    {
        await using var h = new HostTestHarness();
        h.WriteTask("t1", "Exists", myDay: h.D(0));
        var rex = await h.OpenLiveAsync("rex");

        var missing = await rex.OpenTaskDetailAsync("nope", CancellationToken.None);

        Assert.AreEqual(TaskDetailAvailability.Missing, missing.Availability);
        Assert.IsFalse(missing.IsWritable);
        Assert.IsNull(missing.Projection);
        Assert.AreEqual("nope", missing.TaskId);
        Assert.IsFalse(string.IsNullOrWhiteSpace(missing.Message));
    }

    [TestMethod]
    public async Task OpenTask_DeletedWhileOpen_BecomesMissing()
    {
        await using var h = new HostTestHarness();
        h.WriteTask("t1", "Exists", myDay: h.D(0));
        var rex = await h.OpenLiveAsync("rex");
        var seen = Collect(rex);
        await rex.OpenTaskDetailAsync("t1", CancellationToken.None);

        File.Delete(Path.Combine(h.TodoPath, "t1.md"));

        Assert.IsTrue(await HostTestHarness.WaitUntilAsync(
            () => seen.Any(d => d.Availability == TaskDetailAvailability.Missing)));
        Assert.IsFalse(seen.Last().IsWritable);
    }

    [TestMethod]
    public async Task UnreadableTask_IsReportedAsUnreadableAndNotWritable()
    {
        await using var h = new HostTestHarness();
        h.WriteTask("locked", "Locked", myDay: h.D(0));
        var rex = await h.OpenLiveAsync("rex");

        using (new FileStream(Path.Combine(h.TodoPath, "locked.md"), FileMode.Open, FileAccess.Read, FileShare.None))
        {
            var detail = await rex.GetTaskDetailAsync("locked", CancellationToken.None);

            Assert.AreEqual(TaskDetailAvailability.Unreadable, detail.Availability);
            Assert.IsFalse(detail.IsWritable);
            Assert.IsNull(detail.Projection);
        }
    }

    [TestMethod]
    public async Task ClosedTaskDetail_StopsPublishing()
    {
        await using var h = new HostTestHarness();
        h.WriteTask("t1", "Before", myDay: h.D(0));
        var rex = await h.OpenLiveAsync("rex");
        var seen = Collect(rex);
        await rex.OpenTaskDetailAsync("t1", CancellationToken.None);
        await rex.CloseTaskDetailAsync("t1", CancellationToken.None);

        h.WriteTask("t1", "After", myDay: h.D(0));
        var native = await h.OpenLiveAsync("native");
        await HostTestHarness.WaitUntilAsync(
            () => native.GetMyDayAsync(CancellationToken.None).Result.Today.Any(r => r.Title == "After"));
        await Task.Delay(300);

        Assert.IsTrue(seen.IsEmpty);
    }

    [TestMethod]
    public async Task OpenTaskDetail_AfterHostRestart_CatchesUpOnChangesMissedWhileDetached()
    {
        await using var h = new HostTestHarness();
        h.WriteTask("t1", "Before", myDay: h.D(0));
        var rex = await h.OpenLiveAsync("rex", h.Launcher(idleTimeoutMs: 400));
        var seen = Collect(rex);
        await rex.OpenTaskDetailAsync("t1", CancellationToken.None);
        var pid = rex.Host!.ProcessId;

        System.Diagnostics.Process.GetProcessById(pid).Kill(entireProcessTree: true);
        h.WriteTask("t1", "While away", myDay: h.D(0));

        Assert.IsTrue(await HostTestHarness.WaitUntilAsync(() => seen.Any(d => d.Projection?.Title == "While away")));
    }
}
