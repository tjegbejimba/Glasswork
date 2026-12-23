using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using Glasswork.Core.Host;
using Glasswork.Host;

// glasswork-host serve  --vault <root> --ui-state-path <file> [--idle-timeout-ms N]
// glasswork-host bridge --vault <root> --ui-state-path <file> [--idle-timeout-ms N]
// glasswork-host --version
if (args.Contains("--version"))
{
    Console.WriteLine(HostServer.HostVersion);
    return 0;
}

var mode = args.FirstOrDefault();
if (mode is not ("serve" or "bridge" or "detail" or "complete" or "drain"))
{
    Console.Error.WriteLine("usage: glasswork-host <serve|bridge|detail|complete> --vault <root> --ui-state-path <file> [--idle-timeout-ms <ms>] [--task-id <id>]\n       glasswork-host drain --install-dir <dir> [--timeout-ms <ms>]");
    return 2;
}

string? Arg(string name)
{
    var i = Array.IndexOf(args, name);
    return i >= 0 && i + 1 < args.Length ? args[i + 1] : null;
}

var runtimeDir = Arg("--runtime-dir") ?? HostRuntimeDirectory.Default;

if (mode == "drain")
    return await RunDrainAsync(runtimeDir, Arg("--install-dir"), int.TryParse(Arg("--timeout-ms"), out var drainMs) ? drainMs : 30_000);

var vault = Arg("--vault");
var uiState = Arg("--ui-state-path");
if (string.IsNullOrWhiteSpace(vault) || string.IsNullOrWhiteSpace(uiState))
{
    Console.Error.WriteLine($"{mode} requires --vault and --ui-state-path.");
    return 2;
}

var idle = int.TryParse(Arg("--idle-timeout-ms"), out var idleMs) ? idleMs : 10_000;

// While an updater is replacing the install directory nothing may start from it: a new host
// or bridge here would lock the binaries the updater is about to move.
if (mode is "serve" or "bridge" && HostRuntimeDirectory.IsUpdateInProgress(runtimeDir))
{
    if (mode == "bridge")
    {
        Console.Out.WriteLine(JsonSerializer.Serialize(
            new { type = "state", state = nameof(HostConnectionState.Updating), reason = "Glasswork is updating." }, HostProtocol.Json));
        return 0;
    }

    Console.Error.WriteLine("Glasswork is updating; the host was not started.");
    return 3;
}

if (mode == "bridge")
    return await RunBridgeAsync(vault, uiState, idle);

if (mode == "detail")
    return await RunDetailAsync(vault, uiState, idle, Arg("--task-id"));

if (mode == "complete")
{
    // glasswork-host complete --task-id <id> --observed-revision <rev> --index <n> --text <title>
    //   --text-count <n> --command-id <id>
    if (Arg("--task-id") is not { Length: > 0 } completeTaskId
        || Arg("--observed-revision") is not { Length: > 0 } observedRevision
        || Arg("--command-id") is not { Length: > 0 } commandId
        || Arg("--text") is not { } subtaskText
        || !int.TryParse(Arg("--index"), out var subtaskIndex))
    {
        Console.Error.WriteLine("complete requires --task-id, --observed-revision, --command-id, --index and --text.");
        return 2;
    }

    var textCount = int.TryParse(Arg("--text-count"), out var parsedCount) ? parsedCount : 0;
    return await RunCompleteAsync(vault, uiState, idle, new CompleteSubtaskCommand(
        commandId, completeTaskId, observedRevision,
        new SubtaskTarget(subtaskIndex, subtaskText, textCount, string.Empty, false)));
}

var rollover = int.TryParse(Arg("--rollover-poll-ms"), out var rolloverMs) ? rolloverMs : 30_000;
IDisposable? registration = null;
await using var server = new HostServer(new HostServerOptions(
    vault, uiState, TimeSpan.FromMilliseconds(idle), TimeSpan.FromMilliseconds(rollover), TimeProvider.System,
    // Registered only once this process owns the endpoint, so a duplicate never appears as a live host.
    OnClaimed: () => registration = HostRuntimeDirectory.Register(
        runtimeDir, new RegisteredHost(Environment.ProcessId, vault, uiState, AppContext.BaseDirectory))));
await server.RunAsync(CancellationToken.None);
registration?.Dispose();
return 0;

// Updater entry point: drains every registered host running from --install-dir, then waits for
// those processes to exit. Never kills anything, so an accepted write is never cut off.
static async Task<int> RunDrainAsync(string runtimeDir, string? installDir, int timeoutMs)
{
    static int Report(bool drained, string message, int code)
    {
        Console.Out.WriteLine(JsonSerializer.Serialize(new { type = "drain", drained, message }, HostProtocol.Json));
        return code;
    }

    if (string.IsNullOrWhiteSpace(installDir))
    {
        Console.Error.WriteLine("drain requires --install-dir.");
        return 2;
    }

    var hosts = HostRuntimeDirectory.ListLive(runtimeDir)
        .Where(h => HostRuntimeDirectory.IsUnder(h.BaseDirectory, installDir)).ToList();
    var timeout = TimeSpan.FromMilliseconds(timeoutMs);
    var deadline = DateTime.UtcNow + timeout;
    foreach (var host in hosts)
    {
        await using var session = new PipeHostClient(new HostEndpoint(host.VaultRoot, host.UiStatePath), new NoLauncher())
            .Open(new HostClientInfo("updater", Assembly.GetEntryAssembly()?.GetName().Version?.ToString() ?? "0.0.0"));
        try
        {
            while (session.State is not (HostConnectionState.Live or HostConnectionState.Updating))
            {
                if (DateTime.UtcNow >= deadline || !HostRuntimeDirectory.IsRunning(host.ProcessId))
                    break;
                await Task.Delay(50);
            }

            if (HostRuntimeDirectory.IsRunning(host.ProcessId))
            {
                var remaining = deadline - DateTime.UtcNow;
                if (remaining <= TimeSpan.Zero)
                    return Report(false, $"Glasswork host {host.ProcessId} did not become reachable to drain within {timeoutMs} ms.", 1);
                var outcome = await session.DrainAsync(remaining, CancellationToken.None);
                if (!outcome.Drained)
                    return Report(false, $"Glasswork host {host.ProcessId} did not drain: {outcome.Message}", 1);
            }
        }
        catch (HostUnavailableException ex)
        {
            return Report(false, $"Glasswork host {host.ProcessId} could not be drained: {ex.Message}", 1);
        }
    }

    foreach (var host in hosts)
    {
        while (HostRuntimeDirectory.IsRunning(host.ProcessId))
        {
            if (DateTime.UtcNow >= deadline)
                return Report(false, $"Glasswork host {host.ProcessId} drained but did not exit within {timeoutMs} ms.", 1);
            await Task.Delay(50);
        }
    }

    return Report(true, hosts.Count == 0 ? "No Glasswork host was running." : $"Drained {hosts.Count} Glasswork host(s).", 0);
}

// One-shot completion for Rex's completion key. Prints one "completion" line with the host's
// outcome, or a "completionError" line when the outcome is unknown. Re-running with the same
// --command-id reconciles rather than repeats the write.
static async Task<int> RunCompleteAsync(string vault, string uiState, int idleTimeoutMs, CompleteSubtaskCommand command)
{
    var self = Environment.ProcessPath ?? throw new InvalidOperationException("Process path unavailable.");
    var leading = Path.GetFileNameWithoutExtension(self).Equals("dotnet", StringComparison.OrdinalIgnoreCase)
        ? new[] { Assembly.GetEntryAssembly()!.Location }
        : [];
    var launcher = new ProcessHostLauncher(self, leading, ["--idle-timeout-ms", idleTimeoutMs.ToString()]);
    var version = Assembly.GetEntryAssembly()?.GetName().Version?.ToString() ?? "0.0.0";

    await using var session = new PipeHostClient(new HostEndpoint(vault, uiState), launcher)
        .Open(new HostClientInfo("rex", version));
    try
    {
        // A write only goes out on a live, caught-up session, so wait for the first read.
        await session.GetTaskDetailAsync(command.TaskId, CancellationToken.None);
        var outcome = await session.CompleteSubtaskAsync(command, CancellationToken.None);
        Console.Out.WriteLine(JsonSerializer.Serialize(new { type = "completion", outcome }, HostProtocol.Json));
    }
    catch (HostUnavailableException ex)
    {
        Console.Out.WriteLine(JsonSerializer.Serialize(
            new { type = "completionError", commandId = command.CommandId, message = ex.Message }, HostProtocol.Json));
    }

    return 0;
}

// One-shot read for Rex, whose block can run a command but cannot write to the bridge's stdin:
// prints a single "detail" (or "detailError") line and exits.
static async Task<int> RunDetailAsync(string vault, string uiState, int idleTimeoutMs, string? taskId)
{
    if (string.IsNullOrWhiteSpace(taskId))
    {
        Console.Error.WriteLine("detail requires --task-id.");
        return 2;
    }

    var self = Environment.ProcessPath ?? throw new InvalidOperationException("Process path unavailable.");
    var leading = Path.GetFileNameWithoutExtension(self).Equals("dotnet", StringComparison.OrdinalIgnoreCase)
        ? new[] { Assembly.GetEntryAssembly()!.Location }
        : [];
    var launcher = new ProcessHostLauncher(self, leading, ["--idle-timeout-ms", idleTimeoutMs.ToString()]);
    var version = Assembly.GetEntryAssembly()?.GetName().Version?.ToString() ?? "0.0.0";

    await using var session = new PipeHostClient(new HostEndpoint(vault, uiState), launcher)
        .Open(new HostClientInfo("rex", version));
    try
    {
        var detail = await session.GetTaskDetailAsync(taskId, CancellationToken.None);
        Console.Out.WriteLine(JsonSerializer.Serialize(new { type = "detail", detail }, HostProtocol.Json));
    }
    catch (HostUnavailableException ex)
    {
        Console.Out.WriteLine(JsonSerializer.Serialize(new { type = "detailError", taskId, message = ex.Message }, HostProtocol.Json));
    }

    return 0;
}

// Rex's Lua runtime has no named-pipe client, so the Rex adapter reads the host through this
// stdio proxy: one JSON line per snapshot or connection-state change; closing stdin ends it.
static async Task<int> RunBridgeAsync(string vault, string uiState, int idleTimeoutMs)
{
    var self = Environment.ProcessPath ?? throw new InvalidOperationException("Process path unavailable.");
    var leading = Path.GetFileNameWithoutExtension(self).Equals("dotnet", StringComparison.OrdinalIgnoreCase)
        ? new[] { Assembly.GetEntryAssembly()!.Location }
        : [];
    var launcher = new ProcessHostLauncher(self, leading, ["--idle-timeout-ms", idleTimeoutMs.ToString()]);
    var version = Assembly.GetEntryAssembly()?.GetName().Version?.ToString() ?? "0.0.0";

    await using var session = new PipeHostClient(new HostEndpoint(vault, uiState), launcher)
        .Open(new HostClientInfo("rex", version));
    var gate = new object();
    var leaveGate = new object();
    var pendingCommands = 0;
    var leaving = false;
    void LeaveIfDrained()
    {
        lock (leaveGate)
        {
            if (leaving && pendingCommands == 0) Environment.Exit(0);
        }
    }

    void BeginCommand() { lock (leaveGate) pendingCommands++; }
    void EndCommand()
    {
        lock (leaveGate) pendingCommands--;
        LeaveIfDrained();
    }

    void Emit(object message)
    {
        var line = JsonSerializer.Serialize(message, HostProtocol.Json);
        lock (gate)
        {
            Console.Out.WriteLine(line);
            Console.Out.Flush();
        }
    }

    session.Changed += (_, snapshot) => Emit(new { type = "snapshot", snapshot });
    session.StateChanged += (_, state) =>
    {
        Emit(new { type = "state", state = state.ToString(), reason = session.IncompatibleReason });
        // Leave so the updater can replace this executable; Rex restarts the bridge afterwards and
        // the new session takes a fresh snapshot. Commands already sent get their reply first,
        // bounded so a stuck one cannot hold the updater up.
        if (state == HostConnectionState.Updating)
        {
            lock (leaveGate) leaving = true;
            _ = Task.Delay(TimeSpan.FromSeconds(10)).ContinueWith(_ => Environment.Exit(0));
            LeaveIfDrained();
        }
    };
    Emit(new { type = "state", state = session.State.ToString(), reason = session.IncompatibleReason });

    session.TaskDetailChanged += (_, detail) => Emit(new { type = "detail", detail });

    // Rex cannot hold a pipe, so its gestures are JSON lines on stdin:
    //   {"type":"remove","commandId":...,"observedDay":...,"targets":[{"taskId":...,"observedRevision":...}]}
    //   {"type":"completeSubtask","commandId":...,"taskId":...,"observedRevision":...,"target":{"index":..,"text":..,"textCount":..}}\n    //   {"type":"openDetail","taskId":...}  /  {"type":"closeDetail","taskId":...}
    // Replies are "outcome", "completion" and "detail" lines (a detail keeps streaming until closed). A
    // disconnected host is reported as a failed outcome or a "detailError", never queued.
    while (await Console.In.ReadLineAsync() is { } input)
    {
        JsonNode? node;
        try { node = JsonNode.Parse(input); }
        catch (JsonException) { continue; }

        switch (node?["type"]?.GetValue<string>())
        {
            case "remove":
            {
                RemoveFromMyDayCommand? command;
                try { command = node.Deserialize<RemoveFromMyDayCommand>(HostProtocol.Json); }
                catch (Exception ex) when (ex is JsonException or InvalidOperationException or FormatException) { continue; }
                if (command is null) continue;
                BeginCommand();
                try
                {
                    var outcome = await session.RemoveFromMyDayAsync(command, CancellationToken.None);
                    Emit(new { type = "outcome", outcome });
                }
                catch (HostUnavailableException ex)
                {
                    Emit(new { type = "outcome", outcome = new { commandId = command.CommandId, status = "Failed", message = ex.Message } });
                }
                finally { EndCommand(); }
                break;
            }
            case "completeSubtask":
            {
                CompleteSubtaskCommand? command;
                try { command = node.Deserialize<CompleteSubtaskCommand>(HostProtocol.Json); }
                catch (Exception ex) when (ex is JsonException or InvalidOperationException or FormatException) { continue; }
                if (command is null) continue;
                BeginCommand();
                try
                {
                    var outcome = await session.CompleteSubtaskAsync(command, CancellationToken.None);
                    Emit(new { type = "completion", outcome });
                }
                catch (HostUnavailableException ex)
                {
                    Emit(new { type = "completionError", commandId = command.CommandId, message = ex.Message });
                }
                finally { EndCommand(); }
                break;
            }
            case "openDetail" when node["taskId"]?.GetValue<string>() is { Length: > 0 } taskId:
                try
                {
                    var detail = await session.OpenTaskDetailAsync(taskId, CancellationToken.None);
                    Emit(new { type = "detail", detail });
                }
                catch (HostUnavailableException ex)
                {
                    Emit(new { type = "detailError", taskId, message = ex.Message });
                }
                break;
            case "closeDetail" when node["taskId"]?.GetValue<string>() is { Length: > 0 } taskId:
                await session.CloseTaskDetailAsync(taskId, CancellationToken.None);
                break;
        }
    }

    return 0;
}
// The updater only talks to hosts that are already running; it must never start one.
internal sealed class NoLauncher : IHostLauncher
{
    public void Start(HostEndpoint endpoint) { }
}
