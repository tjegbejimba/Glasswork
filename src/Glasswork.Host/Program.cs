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
if (mode is not ("serve" or "bridge" or "detail" or "complete"))
{
    Console.Error.WriteLine("usage: glasswork-host <serve|bridge|detail|complete> --vault <root> --ui-state-path <file> [--idle-timeout-ms <ms>] [--task-id <id>]");
    return 2;
}

string? Arg(string name)
{
    var i = Array.IndexOf(args, name);
    return i >= 0 && i + 1 < args.Length ? args[i + 1] : null;
}

var vault = Arg("--vault");
var uiState = Arg("--ui-state-path");
if (string.IsNullOrWhiteSpace(vault) || string.IsNullOrWhiteSpace(uiState))
{
    Console.Error.WriteLine($"{mode} requires --vault and --ui-state-path.");
    return 2;
}

var idle = int.TryParse(Arg("--idle-timeout-ms"), out var idleMs) ? idleMs : 10_000;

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
await using var server = new HostServer(new HostServerOptions(
    vault, uiState, TimeSpan.FromMilliseconds(idle), TimeSpan.FromMilliseconds(rollover), TimeProvider.System));
await server.RunAsync(CancellationToken.None);
return 0;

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
    session.StateChanged += (_, state) => Emit(new { type = "state", state = state.ToString(), reason = session.IncompatibleReason });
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
                try
                {
                    var outcome = await session.RemoveFromMyDayAsync(command, CancellationToken.None);
                    Emit(new { type = "outcome", outcome });
                }
                catch (HostUnavailableException ex)
                {
                    Emit(new { type = "outcome", outcome = new { commandId = command.CommandId, status = "Failed", message = ex.Message } });
                }
                break;
            }
            case "completeSubtask":
            {
                CompleteSubtaskCommand? command;
                try { command = node.Deserialize<CompleteSubtaskCommand>(HostProtocol.Json); }
                catch (Exception ex) when (ex is JsonException or InvalidOperationException or FormatException) { continue; }
                if (command is null) continue;
                try
                {
                    var outcome = await session.CompleteSubtaskAsync(command, CancellationToken.None);
                    Emit(new { type = "completion", outcome });
                }
                catch (HostUnavailableException ex)
                {
                    Emit(new { type = "completionError", commandId = command.CommandId, message = ex.Message });
                }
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