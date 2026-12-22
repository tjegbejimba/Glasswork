using System.IO.Pipes;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Glasswork.Core.Host;
using Glasswork.Core.Queries;
using Glasswork.Core.Services;

namespace Glasswork.Host;

public sealed record HostServerOptions(
    string VaultRoot,
    string UiStatePath,
    TimeSpan IdleTimeout,
    TimeSpan RolloverPoll,
    TimeProvider Clock,
    Action<string>? Checkpoint = null);

/// <summary>
/// The shared local host (ADR 0029): one same-user process per Vault + UI state that composes
/// the canonical My Day and serves it to every attached client. It exits when its last client
/// has been gone for the idle timeout, so it never needs to be installed or managed.
/// </summary>
public sealed class HostServer : IAsyncDisposable
{
    private readonly HostServerOptions _options;
    private readonly string _pipeName;
    private readonly object _computeLock = new();
    private readonly object _clientLock = new();
    private readonly List<ClientConnection> _clients = [];
    private readonly CancellationTokenSource _stop = new();
    private readonly VaultService _vault;
    private readonly IndexService _index;
    private readonly ITaskQuery _query;
    private readonly FileWatcherService _vaultWatcher;
    private readonly FileSystemWatcher _uiStateWatcher;
    private readonly Debouncer _recompute;
    private readonly MyDayRemoval _removal;
    private MyDaySnapshot? _current;
    private string? _currentFingerprint;
    private long _revision;
    private DateTime _lastActivityUtc = DateTime.UtcNow;
    private int _inFlight;
    private int _needsRehydrate;
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, TaskFileChange> _pendingChanges = new();

    public HostServer(HostServerOptions options)
    {
        _options = options;
        _pipeName = new HostEndpoint(options.VaultRoot, options.UiStatePath).PipeName;

        var paths = VaultPathResolver.Resolve(options.VaultRoot);
        Directory.CreateDirectory(paths.TaskDirectory);
        _vault = new VaultService(paths.TaskDirectory, new SelfWriteCoordinator(paths.TaskDirectory));
        _index = new IndexService(_vault);
        _index.EnsureLoaded();
        _query = new WarmIndexTaskQuery(_index, new BacklinkIndex());
        _removal = new MyDayRemoval(
            _vault,
            new ResourceMutationService(paths.TaskDirectory, _vault),
            options.UiStatePath,
            options.Clock,
            options.Checkpoint);
        _removal.RecoverPending();

        _recompute = new Debouncer(TimeSpan.FromMilliseconds(100), RecomputeAfterChange);
        _vaultWatcher = new FileWatcherService(paths.TaskDirectory);
        _vaultWatcher.TaskFileChange += (_, change) =>
        {
            _pendingChanges[change.NewFileName] = change;
            _recompute.Trigger();
        };
        _vaultWatcher.Overflowed += (_, _) =>
        {
            Volatile.Write(ref _needsRehydrate, 1);
            _recompute.Trigger();
        };
        _vaultWatcher.Start();

        var uiDir = Path.GetDirectoryName(Path.GetFullPath(options.UiStatePath))!;
        Directory.CreateDirectory(uiDir);
        _uiStateWatcher = new FileSystemWatcher(uiDir, Path.GetFileName(options.UiStatePath))
        {
            NotifyFilter = NotifyFilters.LastWrite | NotifyFilters.FileName | NotifyFilters.CreationTime | NotifyFilters.Size,
        };
        _uiStateWatcher.Changed += (_, _) => _recompute.Trigger();
        _uiStateWatcher.Created += (_, _) => _recompute.Trigger();
        _uiStateWatcher.Renamed += (_, _) => _recompute.Trigger();
        _uiStateWatcher.EnableRaisingEvents = true;
    }

    public int ClientCount { get { lock (_clientLock) return _clients.Count; } }

    /// <summary>Runs until idle or stopped. Returns false when another host already owns the endpoint.</summary>
    public async Task<bool> RunAsync(CancellationToken cancellationToken)
    {
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, _stop.Token);
        var ct = linked.Token;

        NamedPipeServerStream first;
        try { first = CreateServerPipe(firstInstance: true); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }

        Publish();
        var housekeeping = HousekeepingAsync(linked, ct);
        var pipe = first;
        try
        {
            while (!ct.IsCancellationRequested)
            {
                try { await pipe.WaitForConnectionAsync(ct).ConfigureAwait(false); }
                catch (OperationCanceledException) { pipe.Dispose(); break; }
                var accepted = pipe;
                pipe = CreateServerPipe(firstInstance: false);
                _ = Task.Run(() => HandleClientAsync(accepted, ct), CancellationToken.None);
            }
        }
        finally
        {
            pipe.Dispose();
        }
        await housekeeping.ConfigureAwait(false);
        return true;
    }

    private NamedPipeServerStream CreateServerPipe(bool firstInstance)
    {
        var options = PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly;
        if (firstInstance) options |= PipeOptions.FirstPipeInstance;
        return new NamedPipeServerStream(
            _pipeName, PipeDirection.InOut, NamedPipeServerStream.MaxAllowedServerInstances,
            PipeTransmissionMode.Byte, options);
    }

    private async Task HousekeepingAsync(CancellationTokenSource linked, CancellationToken ct)
    {
        var lastDay = _current?.LocalDay;
        var nextRollover = DateTime.UtcNow + _options.RolloverPoll;
        while (!ct.IsCancellationRequested)
        {
            try { await Task.Delay(25, ct).ConfigureAwait(false); }
            catch (OperationCanceledException) { return; }

            if (DateTime.UtcNow >= nextRollover)
            {
                nextRollover = DateTime.UtcNow + _options.RolloverPoll;
                var day = DateOnly.FromDateTime(_options.Clock.GetLocalNow().Date).ToString("yyyy-MM-dd");
                if (day != lastDay)
                {
                    lastDay = day;
                    Publish();
                }
            }

            if (ClientCount == 0 && Volatile.Read(ref _inFlight) == 0
                && DateTime.UtcNow - _lastActivityUtc > _options.IdleTimeout)
            {
                linked.Cancel();
                return;
            }
        }
    }

    // Applied once writes have been quiet, so a file seen mid-write is read in its final state.
    private void RecomputeAfterChange()
    {
        foreach (var key in _pendingChanges.Keys.ToArray())
        {
            if (!_pendingChanges.TryRemove(key, out var change)) continue;
            try { _index.OnFileChangedOnDisk(change); }
            catch { Volatile.Write(ref _needsRehydrate, 1); }
        }
        Publish();
    }

    private void Touch() => _lastActivityUtc = DateTime.UtcNow;

    private async Task HandleClientAsync(NamedPipeServerStream pipe, CancellationToken ct)
    {
        Touch();
        var client = new ClientConnection(pipe);
        try
        {
            using var reader = new StreamReader(pipe, new UTF8Encoding(false));
            while (!ct.IsCancellationRequested)
            {
                var line = await reader.ReadLineAsync(ct).ConfigureAwait(false);
                if (line is null) break;
                Interlocked.Increment(ref _inFlight);
                try { await HandleRequestAsync(client, line).ConfigureAwait(false); }
                finally { Interlocked.Decrement(ref _inFlight); }
            }
        }
        catch (Exception ex) when (ex is IOException or OperationCanceledException or ObjectDisposedException) { }
        finally
        {
            lock (_clientLock) _clients.Remove(client);
            client.Dispose();
            Touch();
        }
    }

    private async Task HandleRequestAsync(ClientConnection client, string line)
    {
        JsonObject? request;
        try { request = JsonNode.Parse(line) as JsonObject; }
        catch (JsonException) { return; }
        if (request is null) return;
        var id = request["id"]?.GetValue<long>() ?? 0;
        var type = request["type"]?.GetValue<string>();

        try
        {
            switch (type)
            {
                case "hello":
                    client.Role = request["role"]?.GetValue<string>() ?? "unknown";
                    await client.SendAsync(Ok(id, JsonSerializer.SerializeToNode(new HostInfo(
                        HostProtocol.Major,
                        HostProtocol.Minor,
                        HostVersion,
                        Environment.ProcessId,
                        [HostProtocol.CapabilityMyDayRead]), HostProtocol.Json)));
                    break;
                case "subscribe":
                {
                    MyDaySnapshot snapshot;
                    lock (_clientLock)
                    {
                        // Registering and reading the first snapshot atomically means no
                        // revision can slip between the initial read and the first push.
                        snapshot = Publish(broadcast: false);
                        if (!_clients.Contains(client)) _clients.Add(client);
                    }
                    await client.SendAsync(Ok(id, JsonSerializer.SerializeToNode(snapshot, HostProtocol.Json)));
                    break;
                }
                case "removeFromMyDay":
                {
                    var command = request["command"].Deserialize<RemoveFromMyDayCommand>(HostProtocol.Json)
                        ?? throw new JsonException("Missing command.");
                    var outcome = _removal.Execute(command);
                    // A conflict means disk moved on; do not wait for the watcher to say so.
                    foreach (var target in command.Targets)
                    {
                        try { _index.OnFileChangedOnDisk(target.TaskId); }
                        catch { Volatile.Write(ref _needsRehydrate, 1); }
                    }
                    // Publish after the commit so peers see it before the caller's acknowledgement.
                    var snapshot = Publish();
                    await client.SendAsync(Ok(id, JsonSerializer.SerializeToNode(
                        outcome with { Snapshot = snapshot }, HostProtocol.Json)));
                    break;
                }
                case "getCommandOutcome":
                {
                    var outcome = _removal.Lookup(request["commandId"]?.GetValue<string>() ?? "");
                    await client.SendAsync(Ok(id, JsonSerializer.SerializeToNode(
                        outcome with { Snapshot = Publish() }, HostProtocol.Json)));
                    break;
                }
                case "getMyDay":
                    await client.SendAsync(Ok(id, JsonSerializer.SerializeToNode(
                        Publish(), HostProtocol.Json)));
                    break;
                default:
                    await client.SendAsync(Error(id, $"Unknown request '{type}'."));
                    break;
            }
        }
        catch (HostInterruptedException)
        {
            // Simulates the host dying mid-command: no reply, no further work.
            client.Dispose();
            _stop.Cancel();
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            await client.SendAsync(Error(id, ex.Message));
        }
    }

    public static string HostVersion =>
        typeof(HostServer).Assembly.GetName().Version?.ToString() ?? "0.0.0";

    /// <summary>
    /// Recomputes My Day from disk. The revision only moves, and clients are only pushed to,
    /// when the content actually changed.
    /// </summary>
    private MyDaySnapshot Publish(bool broadcast = true)
    {
        MyDaySnapshot snapshot;
        bool changed;
        lock (_computeLock)
        {
            if (Interlocked.Exchange(ref _needsRehydrate, 0) == 1) _index.Rehydrate();
            var uiState = new JsonFileUiStateService(_options.UiStatePath);
            var composition = MyDayComposer.Compose(
                _query,
                _index.Tasks.Keys,
                (taskId, day) => uiState.Get<bool>(MyDayDismissals.KeyFor(taskId, day)),
                _options.Clock.GetLocalNow());
            var candidate = MyDaySnapshotHydrator.ToSnapshot(0, composition);
            var fingerprint = JsonSerializer.Serialize(candidate, HostProtocol.Json);
            changed = fingerprint != _currentFingerprint;
            if (changed)
            {
                _revision++;
                _currentFingerprint = fingerprint;
                _current = candidate with { Revision = _revision };
            }
            snapshot = _current!;
        }

        if (changed && broadcast) Broadcast(snapshot);
        Touch();
        return snapshot;
    }

    private void Broadcast(MyDaySnapshot snapshot)
    {
        ClientConnection[] targets;
        lock (_clientLock) targets = [.. _clients];
        var push = new JsonObject
        {
            ["type"] = "push",
            ["snapshot"] = JsonSerializer.SerializeToNode(snapshot, HostProtocol.Json),
        };
        foreach (var client in targets)
            _ = client.SendAsync(push);
    }

    private static JsonObject Ok(long id, JsonNode? result) =>
        new() { ["id"] = id, ["ok"] = true, ["result"] = result };

    private static JsonObject Error(long id, string message) =>
        new() { ["id"] = id, ["ok"] = false, ["error"] = message };

    public ValueTask DisposeAsync()
    {
        _stop.Cancel();
        _recompute.Dispose();
        _vaultWatcher.Dispose();
        _uiStateWatcher.Dispose();
        return ValueTask.CompletedTask;
    }

    private sealed class ClientConnection(NamedPipeServerStream pipe) : IDisposable
    {
        private readonly SemaphoreSlim _lock = new(1, 1);
        private readonly StreamWriter _writer = new(pipe, new UTF8Encoding(false)) { AutoFlush = true, NewLine = "\n" };
        public string Role { get; set; } = "unknown";

        public async Task SendAsync(JsonObject message)
        {
            try
            {
                await _lock.WaitAsync().ConfigureAwait(false);
                try { await _writer.WriteLineAsync(message.ToJsonString()).ConfigureAwait(false); }
                finally { _lock.Release(); }
            }
            catch (Exception ex) when (ex is IOException or ObjectDisposedException) { }
        }

        public void Dispose() => pipe.Dispose();
    }
}
