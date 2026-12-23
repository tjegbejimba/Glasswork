using System.Diagnostics;

namespace Glasswork.Core.Host;

/// <summary>
/// Starts <c>Glasswork.Host</c> detached from the caller (no window, not in the caller's
/// job), so closing the first client never takes the host from clients that attached later.
/// </summary>
public sealed class ProcessHostLauncher(
    string fileName,
    IReadOnlyList<string>? leadingArguments = null,
    IReadOnlyList<string>? extraArguments = null) : IHostLauncher
{
    public void Start(HostEndpoint endpoint)
    {
        var info = new ProcessStartInfo(fileName)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            WorkingDirectory = Path.GetDirectoryName(Path.GetFullPath(fileName)) ?? Environment.CurrentDirectory,
        };
        foreach (var argument in leadingArguments ?? [])
            info.ArgumentList.Add(argument);
        info.ArgumentList.Add("serve");
        info.ArgumentList.Add("--vault");
        info.ArgumentList.Add(endpoint.VaultRoot);
        info.ArgumentList.Add("--ui-state-path");
        info.ArgumentList.Add(endpoint.UiStatePath);
        foreach (var argument in extraArguments ?? [])
            info.ArgumentList.Add(argument);

        var process = Process.Start(info);
        if (process is null) return;
        // Drain so a full pipe can never stall the host; the host logs nothing on stdout by design.
        process.OutputDataReceived += static (_, _) => { };
        process.ErrorDataReceived += static (_, _) => { };
        process.BeginOutputReadLine();
        process.BeginErrorReadLine();
    }
}
