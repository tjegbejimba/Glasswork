namespace Glasswork.Core.Host;

/// <summary>
/// Follows one write whose acknowledgement may be lost. Create it before sending the command,
/// then, if the send throws <see cref="HostUnavailableException.OutcomeUnknown"/>, call
/// <see cref="WhenSettled"/>: the callback receives the host's settled outcome (from the
/// session's reconcile by command id), immediately if it already arrived. Until then the caller
/// must show "checking" rather than claim the write was not applied. Dispose when the send
/// completes normally.
/// </summary>
public sealed class CommandOutcomeWatch : IDisposable
{
    private readonly IHostSession _host;
    private readonly string _commandId;
    private readonly object _gate = new();
    private ReconciledCommand? _settled;
    private Action<ReconciledCommand>? _callback;
    private bool _disposed;

    public CommandOutcomeWatch(IHostSession host, string commandId)
    {
        _host = host;
        _commandId = commandId;
        _host.CommandReconciled += OnReconciled;
    }

    public void WhenSettled(Action<ReconciledCommand> callback)
    {
        ReconciledCommand? already;
        lock (_gate)
        {
            already = _settled;
            if (already is null) _callback = callback;
        }

        if (already is not null)
        {
            callback(already);
            Dispose();
        }
    }

    private void OnReconciled(object? sender, ReconciledCommand command)
    {
        if (command.CommandId != _commandId) return;
        Action<ReconciledCommand>? callback;
        lock (_gate)
        {
            _settled = command;
            callback = _callback;
        }

        if (callback is null) return;
        callback(command);
        Dispose();
    }

    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed) return;
            _disposed = true;
        }

        _host.CommandReconciled -= OnReconciled;
    }
}
