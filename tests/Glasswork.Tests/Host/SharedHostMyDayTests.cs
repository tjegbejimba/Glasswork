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

    [TestMethod]
    public async Task RexBridge_StreamsTheSameSnapshotAsJsonLinesAndFollowsLaterChanges()
    {
        await using var h = new HostTestHarness();
        h.WriteTask("pinned", "Pinned today", myDay: h.D(0));

        var start = new System.Diagnostics.ProcessStartInfo(
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "dotnet", "dotnet.exe"))
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            WorkingDirectory = h.Root,
        };
        foreach (var a in new[] { HostTestHarness.HostDllPath(), "bridge", "--vault", h.VaultRoot, "--ui-state-path", h.UiStatePath, "--idle-timeout-ms", "1500" })
            start.ArgumentList.Add(a);
        using var bridge = System.Diagnostics.Process.Start(start)!;
        try
        {
            async Task<System.Text.Json.JsonElement> NextSnapshotAsync()
            {
                using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(30));
                while (true)
                {
                    var line = await bridge.StandardOutput.ReadLineAsync(cts.Token) ?? throw new AssertFailedException("Bridge closed.");
                    var doc = System.Text.Json.JsonDocument.Parse(line).RootElement.Clone();
                    if (doc.GetProperty("type").GetString() == "snapshot") return doc.GetProperty("snapshot");
                }
            }

            var first = await NextSnapshotAsync();
            Assert.AreEqual("pinned", first.GetProperty("today")[0].GetProperty("taskId").GetString());

            h.WriteTask("second", "Second pinned", myDay: h.D(0));
            System.Text.Json.JsonElement next;
            do { next = await NextSnapshotAsync(); } while (next.GetProperty("today").GetArrayLength() < 2);
            Assert.IsGreaterThan(first.GetProperty("revision").GetInt64(), next.GetProperty("revision").GetInt64());
        }
        finally
        {
            try { bridge.StandardInput.Close(); } catch (IOException) { }
            if (!bridge.WaitForExit(5000)) bridge.Kill(entireProcessTree: true);
        }
    }
}
