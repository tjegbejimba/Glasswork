using System.Diagnostics;
using System.Text.Json;
using Glasswork.Core.Host;

namespace Glasswork.Tests.Host;

/// <summary>
/// The updater's view of the host (ADR 0029): a real <c>Glasswork.Host</c> process is drained
/// through its CLI, and nothing new starts from the install directory while the update lock is held.
/// </summary>
[TestClass]
public sealed class SharedHostUpdateDrainProcessTests
{
    private static string Dotnet => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "dotnet", "dotnet.exe");

    private static Process StartHostCli(HostTestHarness h, string runtimeDir, params string[] cliArgs)
    {
        var start = new ProcessStartInfo(Dotnet)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            WorkingDirectory = h.Root,
        };
        start.ArgumentList.Add(HostTestHarness.HostDllPath());
        foreach (var a in cliArgs) start.ArgumentList.Add(a);
        return Process.Start(start)!;
    }

    private static string[] ServeArgs(HostTestHarness h, string runtimeDir) =>
        ["serve", "--vault", h.VaultRoot, "--ui-state-path", h.UiStatePath, "--idle-timeout-ms", "60000", "--runtime-dir", runtimeDir];

    private static async Task<RegisteredHost> WaitRegisteredAsync(string runtimeDir, int pid)
    {
        RegisteredHost? found = null;
        Assert.IsTrue(await HostTestHarness.WaitUntilAsync(() =>
            (found = HostRuntimeDirectory.ListLive(runtimeDir).FirstOrDefault(r => r.ProcessId == pid)) is not null));
        return found!;
    }

    [TestMethod]
    public async Task DrainCommand_DrainsTheHostRunningFromTheInstallDirectoryAndWaitsForItToExit()
    {
        await using var h = new HostTestHarness();
        var runtimeDir = Path.Combine(h.Root, "runtime");
        using var host = StartHostCli(h, runtimeDir, ServeArgs(h, runtimeDir));
        var registered = await WaitRegisteredAsync(runtimeDir, host.Id);
        await using var rex = await h.OpenLiveAsync("rex", new HostLauncherNone());

        using var drain = StartHostCli(h, runtimeDir,
            "drain", "--install-dir", registered.BaseDirectory, "--timeout-ms", "20000", "--runtime-dir", runtimeDir);
        var output = await drain.StandardOutput.ReadToEndAsync();
        Assert.IsTrue(drain.WaitForExit(30_000));

        Assert.AreEqual(0, drain.ExitCode, output);
        Assert.IsTrue(JsonDocument.Parse(output).RootElement.GetProperty("drained").GetBoolean());
        Assert.IsTrue(host.WaitForExit(5000), "The drained host must have exited.");
        Assert.IsTrue(await HostTestHarness.WaitUntilAsync(() => rex.State != HostConnectionState.Live));
    }

    [TestMethod]
    public async Task DrainCommand_LeavesHostsFromOtherInstallDirectoriesAlone()
    {
        await using var h = new HostTestHarness();
        var runtimeDir = Path.Combine(h.Root, "runtime");
        using var host = StartHostCli(h, runtimeDir, ServeArgs(h, runtimeDir));
        await WaitRegisteredAsync(runtimeDir, host.Id);

        using var drain = StartHostCli(h, runtimeDir,
            "drain", "--install-dir", Path.Combine(h.Root, "elsewhere"), "--timeout-ms", "5000", "--runtime-dir", runtimeDir);
        var output = await drain.StandardOutput.ReadToEndAsync();
        Assert.IsTrue(drain.WaitForExit(15_000));

        Assert.AreEqual(0, drain.ExitCode, output);
        Assert.IsFalse(host.HasExited, "A host outside the install directory must not be drained.");
        host.Kill(true);
    }

    [TestMethod]
    public async Task ServeAndBridge_DoNotStartFromTheInstallDirectoryWhileTheUpdateLockIsHeld()
    {
        await using var h = new HostTestHarness();
        var runtimeDir = Path.Combine(h.Root, "runtime");
        Directory.CreateDirectory(runtimeDir);
        File.WriteAllText(Path.Combine(runtimeDir, HostRuntimeDirectory.UpdateLockFileName), "updater");

        using var serve = StartHostCli(h, runtimeDir, ServeArgs(h, runtimeDir));
        Assert.IsTrue(serve.WaitForExit(15_000));
        Assert.AreEqual(3, serve.ExitCode);

        using var bridge = StartHostCli(h, runtimeDir,
            "bridge", "--vault", h.VaultRoot, "--ui-state-path", h.UiStatePath, "--runtime-dir", runtimeDir);
        var line = await bridge.StandardOutput.ReadLineAsync();
        Assert.IsTrue(bridge.WaitForExit(15_000));
        Assert.AreEqual(0, bridge.ExitCode);
        Assert.AreEqual("Updating", JsonDocument.Parse(line!).RootElement.GetProperty("state").GetString());
    }

    private sealed class HostLauncherNone : IHostLauncher
    {
        public void Start(HostEndpoint endpoint) { }
    }
}
