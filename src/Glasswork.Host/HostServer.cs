using System.IO.Pipes;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Glasswork.Core.Host;
using Glasswork.Core.Models;
using Glasswork.Core.Queries;
using Glasswork.Core.Services;

namespace Glasswork.Host;

public sealed record HostServerOptions(
    string VaultRoot,
    string UiStatePath,
    TimeSpan IdleTimeout,
    TimeSpan RolloverPoll,
    TimeProvider Clock,
    Action<string>? Checkpoint = null,
    Action? OnClaimed = null);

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
    // Built by Initialize, only once this process owns the endpoint.
    private VaultService _vault = null!;
    private IndexService _index = null!;
    private ITaskQuery _query = null!;
    private FileWatcherService? _vaultWatcher;
    private FileSystemWatcher? _uiStateWatcher;
    private Debouncer? _recompute;
    private MyDayRemoval _removal = null!;
    private SubtaskCompletion _completion = null!;
    private TaskDetailProjectionService _detail = null!;
    private MyDaySnapshot? _current;
    private string? _currentFingerprint;
    private long _revision;
    private DateTime _lastActivityUtc = DateTime.UtcNow;
    private int _inFlight;
    private int _needsRehydrate;
    private readonly object _writeGate = new();
    private int _writesInFlight;
    private bool _draining;
    private bool _shuttingDown;
    private int _connections;
    private readonly System.Collections.Concurrent.ConcurrentDictionary<Task, byte> _handlers = new();
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, TaskFileChange> _pendingChanges = new();

    public HostServer(HostServerOptions options)
    {
        _options = options;
        _pipeName = new HostEndpoint(options.VaultRoot, options.UiStatePath).PipeName;
    }

    private void Initialize()
    {
        var options = _options;
        var paths = VaultPathResolver.Resolve(options.VaultRoot);
        Directory.CreateDirectory(paths.TaskDirectory);
        _vault = new VaultService(paths.TaskDirectory, new SelfWriteCoordinator(paths.TaskDirectory));
        _index = new IndexService(_vault);
        _index.EnsureLoaded();
        _query = new WarmIndexTaskQuery(_index, new BacklinkIndex());
        _detail = new TaskDetailProjectionService(_vault, index: _index);
        var mutations = new ResourceMutationService(paths.TaskDirectory, _vault);
        _completion = new SubtaskCompletion(_vault, mutations);
        _removal = new MyDayRemoval(
            _vault,
            mutations,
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

        // Claim the endpoint before touching the Vault, the journal or the runtime registry, so a
        // would-be duplicate host does none of that work.
        NamedPipeServerStream first;
        try { first = CreateServerPipe(firstInstance: true); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }

        var pipe = first;
        Task housekeeping;
        try
        {
            _options.OnClaimed?.Invoke();
            Initialize();
            Publish();
            housekeeping = HousekeepingAsync(linked, ct);
        }
        catch
        {
            pipe.Dispose();
            throw;
        }

        try
        {
            while (!ct.IsCancellationRequested)
            {
                try { await pipe.WaitForConnectionAsync(ct).ConfigureAwait(false); }
                catch (OperationCanceledException) { pipe.Dispose(); break; }
                var accepted = pipe;
                pipe = CreateServerPipe(firstInstance: false);
                Interlocked.Increment(ref _connections);
                var handler = Task.Run(() => HandleClientAsync(accepted, ct), CancellationToken.None);
                _handlers[handler] = 0;
                _ = handler.ContinueWith(t => _handlers.TryRemove(t, out _), TaskScheduler.Default);
            }
        }
        finally
        {
            pipe.Dispose();
        }
        await housekeeping.ConfigureAwait(false);
        // Accepted writes finish and their replies go out before the process may exit.
        try { await Task.WhenAll(_handlers.Keys).WaitAsync(TimeSpan.FromSeconds(10)).ConfigureAwait(false); }
        catch (Exception ex) when (ex is TimeoutException or OperationCanceledException) { }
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

            if (TryBeginIdleShutdown())
            {
                linked.Cancel();
                return;
            }
        }
    }

    // Decided under the write gate, so a write cannot be accepted between the check and the exit:
    // later writes are refused (never accepted-then-dropped) and the client retries on a new host.
    private bool TryBeginIdleShutdown()
    {
        lock (_writeGate)
        {
            if (_writesInFlight != 0 || ClientCount != 0 || Volatile.Read(ref _connections) != 0
                || Volatile.Read(ref _inFlight) != 0
                || DateTime.UtcNow - _lastActivityUtc <= _options.IdleTimeout)
                return false;
            _shuttingDown = true;
            return true;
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
            Interlocked.Decrement(ref _connections);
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

        // An incompatible client may say hello and ask the host to drain, nothing else: it can
        // neither read nor write until it is updated or restarted.
        if (client.Incompatible && type is not ("hello" or "drain"))
        {
            await client.SendAsync(Error(id, "This client's protocol is incompatible with the Glasswork host; update or restart the client."));
            return;
        }

        var isWrite = type is "removeFromMyDay" or "completeSubtask";
        if (isWrite && !TryBeginWrite())
        {
            await client.SendAsync(Error(id, "The Glasswork host is draining or shutting down, so this change was not made. Try again in a moment."));
            return;
        }

        try
        {
            switch (type)
            {
                case "hello":
                    client.Role = request["role"]?.GetValue<string>() ?? "unknown";
                    client.Incompatible = (request["protocolMajor"]?.GetValue<int>() ?? HostProtocol.Major) != HostProtocol.Major;
                    await client.SendAsync(Ok(id, JsonSerializer.SerializeToNode(new HostInfo(
                        HostProtocol.Major,
                        HostProtocol.Minor,
                        HostVersion,
                        Environment.ProcessId,
                        [HostProtocol.CapabilityMyDayRead, HostProtocol.CapabilityTaskDetailRead, HostProtocol.CapabilitySubtaskComplete, HostProtocol.CapabilityDrain],
                        Draining: Volatile.Read(ref _draining)), HostProtocol.Json)));
                    break;
                case "drain":
                    await client.SendAsync(Ok(id, JsonSerializer.SerializeToNode(
                        await DrainAsync(TimeSpan.FromMilliseconds(request["timeoutMs"]?.GetValue<long>() ?? 30_000)),
                        HostProtocol.Json)));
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
                case "completeSubtask":
                {
                    var command = request["command"].Deserialize<CompleteSubtaskCommand>(HostProtocol.Json)
                        ?? throw new JsonException("Missing command.");
                    var result = _completion.Execute(command);
                    if (result.Wrote)
                    {
                        try { _index.OnFileChangedOnDisk(command.TaskId); }
                        catch { Volatile.Write(ref _needsRehydrate, 1); }
                        // Simulates losing the acknowledgement of an already committed write.
                        _options.Checkpoint?.Invoke("subtask-committed");
                    }
                    else if (result.Status is not CommandStatus.Committed)
                    {
                        // A refusal means disk moved on; reread so the reply carries the truth.
                        try { _index.OnFileChangedOnDisk(command.TaskId); }
                        catch { Volatile.Write(ref _needsRehydrate, 1); }
                    }
                    // Publish after the commit so peers see it before the caller's acknowledgement.
                    var day = Publish();
                    var outcome = new SubtaskCompletionOutcome(
                        command.CommandId, result.Status, result.Replayed, result.Message,
                        BuildDetail(command.TaskId, day), day);
                    await client.SendAsync(Ok(id, JsonSerializer.SerializeToNode(outcome, HostProtocol.Json)));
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
                case "getTaskDetail":
                {
                    var detail = BuildDetail(RequiredTaskId(request), Publish());
                    await client.SendAsync(Ok(id, JsonSerializer.SerializeToNode(detail, HostProtocol.Json)));
                    break;
                }
                case "openTaskDetail":
                {
                    var taskId = RequiredTaskId(request);
                    // Publishing first keeps the initial read from also arriving as a push.
                    var day = Publish();
                    lock (client.OpenDetails) client.OpenDetails[taskId] = null;
                    var detail = BuildDetail(taskId, day);
                    lock (client.OpenDetails) client.OpenDetails[taskId] = DetailFingerprint(detail);
                    await client.SendAsync(Ok(id, JsonSerializer.SerializeToNode(detail, HostProtocol.Json)));
                    break;
                }
                case "closeTaskDetail":
                    lock (client.OpenDetails) client.OpenDetails.Remove(RequiredTaskId(request));
                    await client.SendAsync(Ok(id, null));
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
        finally
        {
            if (isWrite) EndWrite();
        }
    }

    private bool TryBeginWrite()
    {
        lock (_writeGate)
        {
            if (_draining || _shuttingDown) return false;
            _writesInFlight++;
            return true;
        }
    }

    private void EndWrite()
    {
        lock (_writeGate) _writesInFlight--;
    }

    // Pauses writes, lets the accepted ones finish, then stops the host so an updater can
    // replace its binaries. Abandons the drain (and resumes writes) if they do not finish in
    // time, so a stuck write is never cut off and the host is never left half-paused.
    private async Task<HostDrainOutcome> DrainAsync(TimeSpan timeout)
    {
        lock (_writeGate) _draining = true;
        Broadcast(new JsonObject { ["type"] = "draining" });
        var deadline = DateTime.UtcNow + timeout;
        while (true)
        {
            int inFlight;
            lock (_writeGate) inFlight = _writesInFlight;
            if (inFlight == 0) break;
            if (DateTime.UtcNow >= deadline)
            {
                lock (_writeGate) _draining = false;
                Broadcast(new JsonObject { ["type"] = "resumed" });
                return new HostDrainOutcome(
                    false, $"{inFlight} accepted write(s) still in flight after {timeout.TotalMilliseconds:0} ms; the host keeps running.");
            }
            await Task.Delay(20).ConfigureAwait(false);
        }

        // Stop only after the reply has gone out, so the caller sees "drained" rather than a dropped pipe.
        _ = Task.Run(async () =>
        {
            await Task.Delay(100).ConfigureAwait(false);
            _stop.Cancel();
        });
        return new HostDrainOutcome(true, null);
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
        if (broadcast) PushOpenDetails(snapshot);
        Touch();
        return snapshot;
    }

    private static string RequiredTaskId(JsonObject request) =>
        request["taskId"]?.GetValue<string>() is { Length: > 0 } taskId
            ? taskId
            : throw new JsonException("Missing taskId.");

    private static string DetailFingerprint(TaskDetailSnapshot detail) =>
        JsonSerializer.Serialize(detail, HostProtocol.Json);

    // The detail is read from the Task file itself, so a Task that left My Day (or was never
    // in it) stays readable; only the InMyDay flag reflects the plan.
    private TaskDetailSnapshot BuildDetail(string taskId, MyDaySnapshot day)
    {
        var inMyDay = ContainsTask(day.Today, taskId);
        GlassworkTask? task;
        try { task = _vault.Load(taskId); }
        catch (ArgumentException) { task = null; }
        catch (Exception ex)
        {
            return new TaskDetailSnapshot(
                taskId, TaskDetailAvailability.Unreadable, $"Task '{taskId}' cannot be read right now: {ex.Message}",
                inMyDay, false, null, null);
        }

        if (task is null)
            return new TaskDetailSnapshot(
                taskId, TaskDetailAvailability.Missing, $"Task '{taskId}' no longer exists.",
                inMyDay, false, null, null);

        var projection = _detail.Build(task, includeArtifacts: false);
        return new TaskDetailSnapshot(
            taskId, TaskDetailAvailability.Readable, null, inMyDay,
            !projection.Visibility.IsReadOnly, projection.ResourceRevision, projection,
            SubtaskCompletion.Targets(task));
    }

    private static bool ContainsTask(IReadOnlyList<MyDayRow> rows, string taskId) =>
        rows.Any(row => row.TaskId == taskId || (row.Children is { } children && ContainsTask(children, taskId)));

    private void PushOpenDetails(MyDaySnapshot day)
    {
        ClientConnection[] targets;
        lock (_clientLock) targets = [.. _clients];
        var cache = new Dictionary<string, TaskDetailSnapshot>(StringComparer.Ordinal);
        foreach (var client in targets)
        {
            string[] open;
            lock (client.OpenDetails) open = [.. client.OpenDetails.Keys];
            foreach (var taskId in open)
            {
                if (!cache.TryGetValue(taskId, out var detail))
                    cache[taskId] = detail = BuildDetail(taskId, day);
                var fingerprint = DetailFingerprint(detail);
                lock (client.OpenDetails)
                {
                    if (!client.OpenDetails.TryGetValue(taskId, out var last) || last == fingerprint) continue;
                    client.OpenDetails[taskId] = fingerprint;
                }
                _ = client.SendAsync(new JsonObject
                {
                    ["type"] = "detailPush",
                    ["detail"] = JsonSerializer.SerializeToNode(detail, HostProtocol.Json),
                });
            }
        }
    }

    private void Broadcast(MyDaySnapshot snapshot) =>
        Broadcast(new JsonObject
        {
            ["type"] = "push",
            ["snapshot"] = JsonSerializer.SerializeToNode(snapshot, HostProtocol.Json),
        });

    private void Broadcast(JsonObject push)
    {
        ClientConnection[] targets;
        lock (_clientLock) targets = [.. _clients];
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
        _recompute?.Dispose();
        _vaultWatcher?.Dispose();
        _uiStateWatcher?.Dispose();
        return ValueTask.CompletedTask;
    }

    private sealed class ClientConnection(NamedPipeServerStream pipe) : IDisposable
    {
        private readonly SemaphoreSlim _lock = new(1, 1);
        private readonly StreamWriter _writer = new(pipe, new UTF8Encoding(false)) { AutoFlush = true, NewLine = "\n" };
        public string Role { get; set; } = "unknown";
        public bool Incompatible { get; set; }
        public Dictionary<string, string?> OpenDetails { get; } = new(StringComparer.Ordinal);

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
