using Glasswork.Core.Host;

namespace Glasswork.Tests.Host;

[TestClass]
public sealed class SharedHostMyDayTests
{
    private static string[] Ids(IEnumerable<MyDayRow> rows) => rows.Select(r => r.TaskId).ToArray();

    [TestMethod]
    public async Task RexAlone_StartsTheHostOnDemandAndReadsTheCanonicalMyDay()
    {
        await using var h = new HostTestHarness();
        h.WriteTask("pinned", "Pinned today", myDay: h.D(0));
        h.WriteTask("due-only", "Due yesterday", due: h.D(-1));
        h.WriteTask("dismissed", "Dismissed today", due: h.D(-1));
        h.WriteTask("later", "Due next week", due: h.D(7));
        h.SetDismissed("dismissed", h.Today);

        var rex = await h.OpenLiveAsync("rex");
        var snapshot = await rex.GetMyDayAsync(CancellationToken.None);

        CollectionAssert.AreEquivalent(new[] { "pinned", "due-only" }, Ids(snapshot.Today));
        Assert.AreEqual(h.Today.ToString("yyyy-MM-dd"), snapshot.LocalDay);
        Assert.AreEqual(HostConnectionState.Live, rex.State);
    }
}
