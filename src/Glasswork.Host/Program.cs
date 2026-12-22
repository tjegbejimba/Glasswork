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
if (mode is not ("serve" or "bridge"))
{
    Console.Error.WriteLine("usage: glasswork-host <serve|bridge> --vault <root> --ui-state-path <file> [--idle-timeout-ms <ms>]");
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

var rollover = int.TryParse(Arg("--rollover-poll-ms"), out var rolloverMs) ? rolloverMs : 30_000;
await using var server = new HostServer(new HostServerOptions(
    vault, uiState, TimeSpan.FromMilliseconds(idle), TimeSpan.FromMilliseconds(rollover), TimeProvider.System));
await server.RunAsync(CancellationToken.None);
return 0;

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

    // Rex cannot hold a pipe, so its write gesture is one JSON line:
    // {"type":"remove","commandId":...,"observedDay":...,"targets":[{"taskId":...,"observedRevision":...}]}.
    // The reply is an "outcome" line; a disconnected host is reported as a failed outcome, never queued.
    while (await Console.In.ReadLineAsync() is { } input)
    {
        RemoveFromMyDayCommand? command;
        try
        {
            var node = JsonNode.Parse(input);
            if (node?["type"]?.GetValue<string>() != "remove") continue;
            command = node.Deserialize<RemoveFromMyDayCommand>(HostProtocol.Json);
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException or FormatException)
        {
            continue;
        }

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
    }

    return 0;
}
