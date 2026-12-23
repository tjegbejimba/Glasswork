using System.Diagnostics;
using System.Text.Json;

namespace Glasswork.Core.Host;

/// <summary>A running host as recorded for an updater (ADR 0029).</summary>
public sealed record RegisteredHost(int ProcessId, string VaultRoot, string UiStatePath, string BaseDirectory);

/// <summary>
/// Machine-local rendezvous between hosts and the app updater: each host records itself here so
/// an updater can drain exactly the hosts whose binaries it is about to replace, and the updater
/// raises <c>update.lock</c> so nothing starts a new host from the install directory meanwhile.
/// </summary>
public static class HostRuntimeDirectory
{
    public const string UpdateLockFileName = "update.lock";
    public static readonly TimeSpan UpdateLockLifetime = TimeSpan.FromMinutes(10);

    // The environment override lets tests and the updater agree on a directory without touching the user's real one.
    public static string Default =>
        Environment.GetEnvironmentVariable("GLASSWORK_HOST_RUNTIME_DIR") is { Length: > 0 } overridden
            ? overridden
            : Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Glasswork", "host-runtime");

    public static bool IsUpdateInProgress(string directory, DateTime? nowUtc = null)
    {
        var path = Path.Combine(directory, UpdateLockFileName);
        if (!File.Exists(path)) return false;
        // A crashed updater must not wedge the app forever.
        return (nowUtc ?? DateTime.UtcNow) - File.GetLastWriteTimeUtc(path) < UpdateLockLifetime;
    }

    public static IDisposable Register(string directory, RegisteredHost host)
    {
        Directory.CreateDirectory(directory);
        var path = Path.Combine(directory, $"host-{host.ProcessId}.json");
        File.WriteAllText(path, JsonSerializer.Serialize(host));
        return new Registration(path);
    }

    public static IReadOnlyList<RegisteredHost> ListLive(string directory)
    {
        var hosts = new List<RegisteredHost>();
        if (!Directory.Exists(directory)) return hosts;
        foreach (var file in Directory.EnumerateFiles(directory, "host-*.json"))
        {
            RegisteredHost? host;
            try { host = JsonSerializer.Deserialize<RegisteredHost>(File.ReadAllText(file)); }
            catch (Exception ex) when (ex is IOException or JsonException) { continue; }
            if (host is null) continue;
            if (!IsRunning(host.ProcessId))
            {
                try { File.Delete(file); } catch (IOException) { }
                continue;
            }

            hosts.Add(host);
        }

        return hosts;
    }

    public static bool IsRunning(int processId)
    {
        try { return !Process.GetProcessById(processId).HasExited; }
        catch (ArgumentException) { return false; }
        catch (InvalidOperationException) { return false; }
    }

    public static bool IsUnder(string baseDirectory, string installDirectory)
    {
        var root = Path.GetFullPath(installDirectory).TrimEnd('\\', '/') + Path.DirectorySeparatorChar;
        var candidate = Path.GetFullPath(baseDirectory).TrimEnd('\\', '/') + Path.DirectorySeparatorChar;
        return candidate.StartsWith(root, StringComparison.OrdinalIgnoreCase);
    }

    private sealed class Registration(string path) : IDisposable
    {
        public void Dispose()
        {
            try { File.Delete(path); } catch (IOException) { }
        }
    }
}
