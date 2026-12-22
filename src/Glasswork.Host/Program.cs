using Glasswork.Host;

// glasswork-host serve --vault <root> --ui-state-path <file> [--idle-timeout-ms N]
// glasswork-host --version
if (args.Contains("--version"))
{
    Console.WriteLine(HostServer.HostVersion);
    return 0;
}

if (args.FirstOrDefault() != "serve")
{
    Console.Error.WriteLine("usage: glasswork-host serve --vault <root> --ui-state-path <file> [--idle-timeout-ms <ms>]");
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
    Console.Error.WriteLine("serve requires --vault and --ui-state-path.");
    return 2;
}

var idle = int.TryParse(Arg("--idle-timeout-ms"), out var idleMs) ? idleMs : 10_000;
var rollover = int.TryParse(Arg("--rollover-poll-ms"), out var rolloverMs) ? rolloverMs : 30_000;

await using var server = new HostServer(new HostServerOptions(
    vault, uiState, TimeSpan.FromMilliseconds(idle), TimeSpan.FromMilliseconds(rollover), TimeProvider.System));
await server.RunAsync(CancellationToken.None);
return 0;
