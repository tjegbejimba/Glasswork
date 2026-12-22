using System.Diagnostics;
using System.Text.Json;
using Glasswork.Core.Host;

namespace Glasswork.Tests.Host;

/// <summary>
/// An isolated Vault + UI state + host launcher for process-level host tests. Every instance
/// owns unique directories, so host endpoints never collide under method-level parallelism.
/// </summary>
internal sealed class HostTestHarness : IAsyncDisposable
{
    private readonly List<IHostSession> _sessions = [];
    private readonly HashSet<int> _hostPids = [];

    public string Root { get; }
    public string VaultRoot { get; }
    public string TodoPath { get; }
    public string UiStatePath { get; }
    public HostEndpoint Endpoint => new(VaultRoot, UiStatePath);
    public DateOnly Today { get; } = DateOnly.FromDateTime(DateTime.Today);

    public HostTestHarness()
    {
        Root = Path.Combine(FindRepositoryRoot(), ".artifacts", "host-tests", Guid.NewGuid().ToString("N"));
        VaultRoot = Path.Combine(Root, "vault");
        TodoPath = Path.Combine(VaultRoot, "wiki", "todo");
        UiStatePath = Path.Combine(Root, "state", "ui-state.json");
        Directory.CreateDirectory(TodoPath);
        Directory.CreateDirectory(Path.GetDirectoryName(UiStatePath)!);
        File.WriteAllText(UiStatePath, "{}");
    }

    public static string FindRepositoryRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "Glasswork.slnx")))
            dir = dir.Parent;
        return dir?.FullName ?? throw new InvalidOperationException("Repository root not found.");
    }

    // The host is launched from its own build output; the test project builds it as a dependency.
    public static string HostDllPath()
    {
        var baseDir = new DirectoryInfo(AppContext.BaseDirectory.TrimEnd('\\', '/'));
        var framework = baseDir.Name;
        var configuration = baseDir.Parent!.Name;
        var path = Path.Combine(
            FindRepositoryRoot(), "src", "Glasswork.Host", "bin", configuration, framework, "Glasswork.Host.dll");
        return File.Exists(path)
            ? path
            : throw new InvalidOperationException($"Host build output missing (setup failure, not RED): {path}");
    }

    public IHostLauncher Launcher(int idleTimeoutMs = 1500, params string[] extra) =>
        new ProcessHostLauncher(
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "dotnet", "dotnet.exe"),
            [HostDllPath()],
            ["--idle-timeout-ms", idleTimeoutMs.ToString(), .. extra]);

    public IHostSession Open(string role, IHostLauncher? launcher = null)
    {
        var session = new PipeHostClient(Endpoint, launcher ?? Launcher()).Open(new HostClientInfo(role, "test"));
        _sessions.Add(session);
        return session;
    }

    public async Task<IHostSession> OpenLiveAsync(string role, IHostLauncher? launcher = null)
    {
        var session = Open(role, launcher);
        await session.GetMyDayAsync(CancellationToken.None);
        TrackHost(session);
        return session;
    }

    public void TrackHost(IHostSession session)
    {
        if (session.Host is { } host) _hostPids.Add(host.ProcessId);
    }

    public void WriteTask(string id, string title, string? due = null, string? myDay = null,
        string status = "todo", string? parent = null, string type = "task", string? body = null)
    {
        var lines = new List<string> { "---", $"id: {id}", $"title: {title}", $"status: {status}", "priority: medium", $"type: {type}" };
        if (due is not null) lines.Add($"due: {due}");
        if (myDay is not null) lines.Add($"my_day: {myDay}");
        if (parent is not null) lines.Add($"parent: {parent}");
        lines.Add("---");
        lines.Add(body ?? "");
        File.WriteAllText(Path.Combine(TodoPath, id + ".md"), string.Join("\n", lines));
    }

    public void SetDismissed(string taskId, DateOnly day, bool dismissed = true)
    {
        var state = JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(File.ReadAllText(UiStatePath))
                    ?? [];
        var key = $"dismissed.{day:yyyy-MM-dd}.{taskId}";
        if (dismissed) state[key] = JsonSerializer.SerializeToElement(true);
        else state.Remove(key);
        var temp = UiStatePath + ".tmp";
        File.WriteAllText(temp, JsonSerializer.Serialize(state));
        File.Move(temp, UiStatePath, overwrite: true);
    }

    public string D(int offsetDays) => Today.AddDays(offsetDays).ToString("yyyy-MM-dd");

    public static bool IsRunning(int pid)
    {
        try { return !Process.GetProcessById(pid).HasExited; }
        catch (ArgumentException) { return false; }
    }

    public static async Task<bool> WaitUntilAsync(Func<bool> condition, int timeoutMs = 15000)
    {
        var deadline = DateTime.UtcNow.AddMilliseconds(timeoutMs);
        while (DateTime.UtcNow < deadline)
        {
            if (condition()) return true;
            await Task.Delay(50);
        }
        return condition();
    }

    public async ValueTask DisposeAsync()
    {
        foreach (var session in _sessions)
        {
            TrackHost(session);
            await session.DisposeAsync();
        }
        foreach (var pid in _hostPids)
        {
            try { Process.GetProcessById(pid).Kill(entireProcessTree: true); }
            catch (Exception ex) when (ex is ArgumentException or InvalidOperationException) { }
        }
        try { Directory.Delete(Root, recursive: true); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }
}
