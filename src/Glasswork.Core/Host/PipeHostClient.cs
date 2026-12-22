using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Pipes;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;

namespace Glasswork.Core.Host;

/// <summary>Starts a host process on demand. Must not tie the host's lifetime to the caller.</summary>
public interface IHostLauncher
{
    void Start(HostEndpoint endpoint);
}

/// <summary>
/// Client for the shared local host over a same-user named pipe (ADR 0029). Newline-delimited
/// JSON: requests carry an <c>id</c> and get one response; the host also pushes
/// <c>{"type":"push"}</c> lines carrying a new My Day snapshot.
/// </summary>
public sealed class PipeHostClient(
    HostEndpoint endpoint,
    IHostLauncher launcher,
    TimeSpan? readTimeout = null) : IGlassworkHostClient
{
    private static readonly TimeSpan DefaultReadTimeout = TimeSpan.FromSeconds(12);

    public IHostSession Open(HostClientInfo info) =>
        new Session(endpoint, launcher, info, readTimeout ?? DefaultReadTimeout);

    private sealed class Session : IHostSession
    {
        private readonly HostEndpoint _endpoint;
        private readonly IHostLauncher _launcher;
        private readonly HostClientInfo _info;
        private readonly TimeSpan _readTimeout;
        private readonly CancellationTokenSource _cts = new();
        private readonly Task _loop;
        private readonly SemaphoreSlim _writeLock = new(1, 1);
        private readonly object _gate = new();
        private readonly Dictionary<long, TaskCompletionSource<JsonNode?>> _pending = [];
        private readonly HashSet<string> _watched = new(StringComparer.Ordinal);
        private StreamWriter? _writer;
        private long _nextId;
        private HostConnectionState _state = HostConnectionState.Connecting;

        public Session(HostEndpoint endpoint, IHostLauncher launcher, HostClientInfo info, TimeSpan readTimeout)
        {
            _endpoint = endpoint;
            _launcher = launcher;
            _info = info;
            _readTimeout = readTimeout;
            _loop = Task.Run(RunAsync);
        }

        public HostConnectionState State { get { lock (_gate) return _state; } }
        public HostInfo? Host { get; private set; }
        public string? IncompatibleReason { get; private set; }
        public event EventHandler<MyDaySnapshot>? Changed;
        public event EventHandler<HostConnectionState>? StateChanged;
        public event EventHandler<TaskDetailSnapshot>? TaskDetailChanged;

        public async Task<MyDaySnapshot> GetMyDayAsync(CancellationToken cancellationToken) =>
            await ReadAsync<MyDaySnapshot>("getMyDay", null, "snapshot", cancellationToken).ConfigureAwait(false);

        public Task<TaskDetailSnapshot> GetTaskDetailAsync(string taskId, CancellationToken cancellationToken) =>
            ReadAsync<TaskDetailSnapshot>(
                "getTaskDetail", new JsonObject { ["taskId"] = taskId }, "Task detail", cancellationToken);

        public async Task<TaskDetailSnapshot> OpenTaskDetailAsync(string taskId, CancellationToken cancellationToken)
        {
            lock (_gate) _watched.Add(taskId);
            try
            {
                return await ReadAsync<TaskDetailSnapshot>(
                    "openTaskDetail", new JsonObject { ["taskId"] = taskId }, "Task detail", cancellationToken)
                    .ConfigureAwait(false);
            }
            catch
            {
                lock (_gate) _watched.Remove(taskId);
                throw;
            }
        }

        public async Task CloseTaskDetailAsync(string taskId, CancellationToken cancellationToken)
        {
            lock (_gate) _watched.Remove(taskId);
            if (State != HostConnectionState.Live) return;
            try
            {
                await RequestAsync(
                    "closeTaskDetail", new JsonObject { ["taskId"] = taskId },
                    DateTime.UtcNow + _readTimeout, cancellationToken).ConfigureAwait(false);
            }
            catch (HostUnavailableException)
            {
                // A reconnect only re-opens what is still watched, so a lost close is harmless.
            }
        }

        private async Task<T> ReadAsync<T>(string type, JsonObject? args, string what, CancellationToken cancellationToken)
        {
            var deadline = DateTime.UtcNow + _readTimeout;
            while (true)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var state = State;
                if (state == HostConnectionState.Incompatible)
                    throw new HostUnavailableException(IncompatibleReason ?? "Glasswork host protocol is incompatible.");
                if (state == HostConnectionState.Closed)
                    throw new HostUnavailableException("The Glasswork host session is closed.");
                if (state == HostConnectionState.Live)
                {
                    try
                    {
                        var result = await RequestAsync(type, args?.DeepClone() as JsonObject, deadline, cancellationToken).ConfigureAwait(false);
                        return result.Deserialize<T>(HostProtocol.Json)
                               ?? throw new HostUnavailableException($"The Glasswork host returned an empty {what}.");
                    }
                    catch (HostUnavailableException ex) when (ex is not HostRejectedException && DateTime.UtcNow < deadline)
                    {
                        // Connection dropped mid-read; wait for the reconnect.
                    }
                }
                if (DateTime.UtcNow >= deadline)
                    throw new HostUnavailableException("The Glasswork host did not become available in time.");
                await Task.Delay(25, cancellationToken).ConfigureAwait(false);
            }
        }

        public Task<CommandOutcome> RemoveFromMyDayAsync(
            RemoveFromMyDayCommand command, CancellationToken cancellationToken) =>
            WriteAsync("removeFromMyDay", new JsonObject
            {
                ["command"] = JsonSerializer.SerializeToNode(command, HostProtocol.Json),
            }, cancellationToken);

        public Task<CommandOutcome> GetCommandOutcomeAsync(
            string commandId, CancellationToken cancellationToken) =>
            WriteAsync<CommandOutcome>("getCommandOutcome", new JsonObject { ["commandId"] = commandId }, cancellationToken);

        public Task<SubtaskCompletionOutcome> CompleteSubtaskAsync(
            CompleteSubtaskCommand command, CancellationToken cancellationToken) =>
            WriteAsync<SubtaskCompletionOutcome>("completeSubtask", new JsonObject
            {
                ["command"] = JsonSerializer.SerializeToNode(command, HostProtocol.Json),
            }, cancellationToken);

        private Task<CommandOutcome> WriteAsync(
            string type, JsonObject args, CancellationToken cancellationToken) =>
            WriteAsync<CommandOutcome>(type, args, cancellationToken);

        // Writes never wait for a reconnect and are never queued: only a Live session (attached
        // and already caught up with a fresh snapshot) may send one.
        private async Task<TOutcome> WriteAsync<TOutcome>(
            string type, JsonObject args, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            switch (State)
            {
                case HostConnectionState.Live:
                    break;
                case HostConnectionState.Incompatible:
                    throw new HostUnavailableException(
                        IncompatibleReason ?? "Glasswork host protocol is incompatible.");
                default:
                    throw new HostUnavailableException(
                        "The Glasswork host is not connected, so this change was not made.");
            }

            var result = await RequestAsync(
                type, args, DateTime.UtcNow + _readTimeout, cancellationToken).ConfigureAwait(false);
            return result.Deserialize<TOutcome>(HostProtocol.Json)
                   ?? throw new HostUnavailableException("The Glasswork host returned an empty outcome.");
        }

        public async ValueTask DisposeAsync()
        {
            if (!_cts.IsCancellationRequested) _cts.Cancel();
            SetState(HostConnectionState.Closed);
            try { await _loop.ConfigureAwait(false); }
            catch (OperationCanceledException) { }
            _cts.Dispose();
        }

        private async Task RunAsync()
        {
            var ct = _cts.Token;
            var lastLaunch = DateTime.MinValue;
            var backoff = 50;
            while (!ct.IsCancellationRequested)
            {
                NamedPipeClientStream? pipe = null;
                try
                {
                    pipe = new NamedPipeClientStream(
                        ".", _endpoint.PipeName, PipeDirection.InOut,
                        PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
                    using var connectTimeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
                    connectTimeout.CancelAfter(300);
                    await pipe.ConnectAsync(connectTimeout.Token).ConfigureAwait(false);
                }
                catch (Exception) when (!ct.IsCancellationRequested)
                {
                    pipe?.Dispose();
                    if (State == HostConnectionState.Live) SetState(HostConnectionState.Stale);
                    if (DateTime.UtcNow - lastLaunch > TimeSpan.FromSeconds(3))
                    {
                        lastLaunch = DateTime.UtcNow;
                        try { _launcher.Start(_endpoint); } catch { /* surfaced as unavailable reads */ }
                    }
                    await SafeDelay(backoff, ct).ConfigureAwait(false);
                    backoff = Math.Min(backoff * 2, 400);
                    continue;
                }
                catch (OperationCanceledException)
                {
                    pipe?.Dispose();
                    break;
                }

                backoff = 50;
                try
                {
                    await ServeConnectionAsync(pipe, ct).ConfigureAwait(false);
                }
                catch (Exception) when (!ct.IsCancellationRequested) { }
                catch (OperationCanceledException) { }
                finally
                {
                    pipe.Dispose();
                    FailPending();
                }

                if (State == HostConnectionState.Incompatible) break;
                if (!ct.IsCancellationRequested) SetState(HostConnectionState.Stale);
            }
        }

        private async Task ServeConnectionAsync(NamedPipeClientStream pipe, CancellationToken ct)
        {
            var reader = new StreamReader(pipe, new UTF8Encoding(false));
            _writer = new StreamWriter(pipe, new UTF8Encoding(false)) { AutoFlush = true, NewLine = "\n" };

            var readerTask = ReadLoopAsync(reader, ct);

            var deadline = DateTime.UtcNow.AddSeconds(10);
            var hello = await RequestAsync("hello", new JsonObject
            {
                ["protocolMajor"] = _info.ProtocolMajor,
                ["protocolMinor"] = _info.ProtocolMinor,
                ["role"] = _info.Role,
                ["componentVersion"] = _info.ComponentVersion,
                ["buildId"] = _info.BuildId,
            }, deadline, ct).ConfigureAwait(false);
            var host = hello.Deserialize<HostInfo>(HostProtocol.Json)!;
            Host = host;
            if (host.ProtocolMajor != _info.ProtocolMajor)
            {
                IncompatibleReason =
                    $"Glasswork host speaks protocol {host.ProtocolMajor}.{host.ProtocolMinor} " +
                    $"but this {_info.Role} client speaks {_info.ProtocolMajor}.{_info.ProtocolMinor}.";
                SetState(HostConnectionState.Incompatible);
                return;
            }

            var first = await RequestAsync("subscribe", null, deadline, ct).ConfigureAwait(false);
            var snapshot = first.Deserialize<MyDaySnapshot>(HostProtocol.Json)!;
            SetState(HostConnectionState.Live);
            Changed?.Invoke(this, snapshot);

            // Catch up every open Task detail: anything that changed while detached is re-read now.
            string[] watched;
            lock (_gate) watched = [.. _watched];
            foreach (var taskId in watched)
            {
                var detail = await RequestAsync("openTaskDetail", new JsonObject { ["taskId"] = taskId }, deadline, ct).ConfigureAwait(false);
                if (detail.Deserialize<TaskDetailSnapshot>(HostProtocol.Json) is { } reopened)
                    TaskDetailChanged?.Invoke(this, reopened);
            }

            await readerTask.ConfigureAwait(false);
        }

        private async Task ReadLoopAsync(StreamReader reader, CancellationToken ct)
        {
            while (!ct.IsCancellationRequested)
            {
                var line = await reader.ReadLineAsync(ct).ConfigureAwait(false);
                if (line is null) return;
                JsonNode? node;
                try { node = JsonNode.Parse(line); }
                catch (JsonException) { continue; }
                if (node is not JsonObject obj) continue;

                if (obj["type"]?.GetValue<string>() == "detailPush")
                {
                    var detail = obj["detail"].Deserialize<TaskDetailSnapshot>(HostProtocol.Json);
                    bool stillOpen;
                    lock (_gate) stillOpen = detail is not null && _watched.Contains(detail.TaskId);
                    if (stillOpen) TaskDetailChanged?.Invoke(this, detail!);
                    continue;
                }

                if (obj["type"]?.GetValue<string>() == "push")
                {
                    var snapshot = obj["snapshot"].Deserialize<MyDaySnapshot>(HostProtocol.Json);
                    if (snapshot is not null) Changed?.Invoke(this, snapshot);
                    continue;
                }

                if (obj["id"] is not { } idNode) continue;
                TaskCompletionSource<JsonNode?>? tcs;
                lock (_gate)
                {
                    _pending.Remove(idNode.GetValue<long>(), out tcs);
                }
                if (tcs is null) continue;
                if (obj["ok"]?.GetValue<bool>() == true)
                    tcs.TrySetResult(obj["result"]);
                else
                    tcs.TrySetException(new HostRejectedException(
                        obj["error"]?.GetValue<string>() ?? "The Glasswork host rejected the request."));
            }
        }

        private async Task<JsonNode> RequestAsync(
            string type, JsonObject? args, DateTime deadline, CancellationToken ct)
        {
            var writer = _writer ?? throw new HostUnavailableException("Not connected to the Glasswork host.");
            var id = Interlocked.Increment(ref _nextId);
            var tcs = new TaskCompletionSource<JsonNode?>(TaskCreationOptions.RunContinuationsAsynchronously);
            lock (_gate) _pending[id] = tcs;
            var message = args ?? new JsonObject();
            message["id"] = id;
            message["type"] = type;
            try
            {
                await _writeLock.WaitAsync(ct).ConfigureAwait(false);
                try { await writer.WriteLineAsync(message.ToJsonString()).ConfigureAwait(false); }
                finally { _writeLock.Release(); }
            }
            catch (Exception ex) when (ex is IOException or ObjectDisposedException)
            {
                lock (_gate) _pending.Remove(id);
                throw new HostUnavailableException("Lost the connection to the Glasswork host.", ex);
            }

            var remaining = deadline - DateTime.UtcNow;
            if (remaining < TimeSpan.Zero) remaining = TimeSpan.Zero;
            var completed = await Task.WhenAny(tcs.Task, Task.Delay(remaining, ct)).ConfigureAwait(false);
            if (completed != tcs.Task)
            {
                lock (_gate) _pending.Remove(id);
                ct.ThrowIfCancellationRequested();
                throw new HostUnavailableException($"The Glasswork host did not answer '{type}' in time.");
            }
            return await tcs.Task.ConfigureAwait(false) ?? new JsonObject();
        }

        private void FailPending()
        {
            List<TaskCompletionSource<JsonNode?>> pending;
            lock (_gate)
            {
                pending = [.. _pending.Values];
                _pending.Clear();
            }
            _writer = null;
            foreach (var tcs in pending)
                tcs.TrySetException(new HostUnavailableException("Lost the connection to the Glasswork host."));
        }

        private void SetState(HostConnectionState state)
        {
            lock (_gate)
            {
                if (_state == state || _state == HostConnectionState.Closed) return;
                _state = state;
            }
            StateChanged?.Invoke(this, state);
        }

        private static async Task SafeDelay(int ms, CancellationToken ct)
        {
            try { await Task.Delay(ms, ct).ConfigureAwait(false); }
            catch (OperationCanceledException) { }
        }
    }
}
