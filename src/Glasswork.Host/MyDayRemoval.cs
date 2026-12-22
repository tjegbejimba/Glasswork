using System.Text;
using System.Text.Json;
using Glasswork.Core.Host;
using Glasswork.Core.Models;
using Glasswork.Core.Services;

namespace Glasswork.Host;

/// <summary>Raised by a test checkpoint to simulate the host dying between two stores.</summary>
public sealed class HostInterruptedException(string point) : Exception($"Host interrupted at '{point}'.")
{
    public string Point { get; } = point;
}

/// <summary>
/// Removes Tasks from My Day (ADR 0029). A due-only dismissal only writes DevBox-local UI state.
/// Removing a pinned Task changes two stores (the Task's pin and the day's dismissal), so the
/// command first persists an intent, performs both, and acknowledges only after both are
/// durable. After an interruption the intent is finished only if the original local day and the
/// expected Task state still match; otherwise the outcome is an explicit conflict and nothing
/// is overwritten.
/// </summary>
internal sealed class MyDayRemoval
{
    private const int OutcomeRetention = 200;

    private readonly object _gate = new();
    private readonly string _journalPath;
    private readonly string _uiStatePath;
    private readonly VaultService _vault;
    private readonly ResourceMutationService _mutations;
    private readonly TimeProvider _clock;
    private readonly Action<string>? _checkpoint;

    public MyDayRemoval(
        VaultService vault,
        ResourceMutationService mutations,
        string uiStatePath,
        TimeProvider clock,
        Action<string>? checkpoint)
    {
        _vault = vault;
        _mutations = mutations;
        _uiStatePath = uiStatePath;
        _journalPath = Path.ChangeExtension(Path.GetFullPath(uiStatePath), ".host-intents.json");
        _clock = clock;
        _checkpoint = checkpoint;
    }

    private string Today => _clock.GetLocalNow().ToString("yyyy-MM-dd");

    public CommandOutcome Execute(RemoveFromMyDayCommand command)
    {
        lock (_gate)
        {
            var journal = ReadJournal();
            if (journal.Outcomes.FirstOrDefault(o => o.CommandId == command.CommandId) is { } recorded)
                return recorded with { Replayed = true };

            var pending = journal.Intents.FirstOrDefault(i => i.CommandId == command.CommandId);
            if (pending is null)
            {
                if (CorruptJournalCopies().FirstOrDefault() is { } aside)
                    return new CommandOutcome(command.CommandId, CommandStatus.Failed, false, [],
                        $"The My Day removal journal was corrupt and was set aside at {aside}. Nothing was changed; remove or restore that file, then try again.", null);
                RecoverPendingUnsafe();
                journal = ReadJournal();
                if (command.ObservedDay != Today)
                    return Record(journal, Conflict(command.CommandId,
                        "My Day moved to a new day since this view loaded. Nothing was changed."));

                var plan = Plan(command, out var early);
                if (plan is null) return Record(journal, early!);
                pending = plan;
                journal.Intents.Add(pending);
                WriteJournal(journal);
                _checkpoint?.Invoke("intent-saved");
            }

            return Complete(pending, recovering: false);
        }
    }

    /// <summary>Finishes or conflicts every intent left by an earlier interruption.</summary>
    public void RecoverPending()
    {
        lock (_gate) RecoverPendingUnsafe();
    }

    public CommandOutcome Lookup(string commandId)
    {
        lock (_gate)
        {
            var journal = ReadJournal();
            if (journal.Outcomes.FirstOrDefault(o => o.CommandId == commandId) is { } recorded)
                return recorded with { Replayed = true };
            if (journal.Intents.Any(i => i.CommandId == commandId))
                return new CommandOutcome(commandId, CommandStatus.Failed, false, [],
                    "The removal is not finished yet; it will be completed or reported as a conflict.", null);
            if (CorruptJournalCopies().FirstOrDefault() is { } aside)
                return new CommandOutcome(commandId, CommandStatus.Failed, false, [],
                    $"The My Day removal journal was corrupt and was set aside at {aside}; this command's outcome cannot be determined.", null);
            return new CommandOutcome(commandId, CommandStatus.Unknown, false, [], null, null);
        }
    }

    private void RecoverPendingUnsafe()
    {
        foreach (var intent in ReadJournal().Intents.ToList())
        {
            try { Complete(intent, recovering: true); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
            {
                // Intent stays journaled; the next command or restart retries.
            }
        }
    }

    private Intent? Plan(RemoveFromMyDayCommand command, out CommandOutcome? early)
    {
        early = null;
        var targets = new List<IntentTarget>();
        var rejected = new List<TargetOutcome>();
        foreach (var target in command.Targets.DistinctBy(t => t.TaskId))
        {
            GlassworkTask? task;
            try { task = _vault.Load(target.TaskId); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or FormatException or InvalidOperationException)
            {
                rejected.Add(new TargetOutcome(target.TaskId, CommandStatus.Failed, ex.Message));
                continue;
            }

            if (task is null)
            {
                rejected.Add(new TargetOutcome(target.TaskId, CommandStatus.Conflict, "The Task no longer exists."));
                continue;
            }

            var clearPin = task.MyDay.HasValue;
            if (clearPin && target.ObservedRevision is not null && task.ResourceRevision != target.ObservedRevision)
            {
                rejected.Add(new TargetOutcome(target.TaskId, CommandStatus.Conflict,
                    "The Task changed after this view loaded."));
                continue;
            }

            targets.Add(new IntentTarget(
                target.TaskId,
                task.ResourceRevision,
                clearPin,
                $"my-day-remove-{command.CommandId}-{target.TaskId}"));
        }

        if (targets.Count == 0)
        {
            early = new CommandOutcome(command.CommandId, CommandStatus.Conflict, false, rejected,
                "Nothing was removed.", null);
            return null;
        }

        return new Intent(command.CommandId, Today, targets, rejected);
    }

    private CommandOutcome Complete(Intent intent, bool recovering)
    {
        var results = new List<TargetOutcome>(intent.Rejected);

        if (intent.Day != Today)
        {
            foreach (var target in intent.Targets)
                results.Add(new TargetOutcome(target.TaskId, CommandStatus.Conflict,
                    "My Day moved to a new day before this removal finished. Nothing was changed."));
            return Finish(intent, results, "The day changed; the removal was not applied.");
        }

        var clearedOrDue = new List<string>();
        foreach (var target in intent.Targets)
        {
            if (target.ClearPin)
            {
                var payload = JsonSerializer.SerializeToElement(new Dictionary<string, object?> { ["scheduled"] = null });
                ResourceMutationOutcome outcome;
                try
                {
                    outcome = _mutations.TransactSingleTask(
                        target.MutationId, target.TaskId, target.ExpectedRevision, payload);
                }
                catch (Exception ex) when (ResourceMutationService.IsExpectedPersistenceFailure(ex))
                {
                    results.Add(new TargetOutcome(target.TaskId, CommandStatus.Failed, ex.Message));
                    continue;
                }

                if (outcome.Outcome is "applied" or "no_op")
                {
                    clearedOrDue.Add(target.TaskId);
                    results.Add(new TargetOutcome(target.TaskId, CommandStatus.Committed, null));
                }
                else
                {
                    results.Add(new TargetOutcome(target.TaskId, CommandStatus.Conflict,
                        "The Task changed in the vault, so its pin was not cleared."));
                }
            }
            else
            {
                var task = recovering ? SafeLoad(target.TaskId) : null;
                if (recovering && (task is null || task.ResourceRevision != target.ExpectedRevision))
                {
                    results.Add(new TargetOutcome(target.TaskId, CommandStatus.Conflict,
                        "The Task changed before this removal finished."));
                    continue;
                }

                clearedOrDue.Add(target.TaskId);
                results.Add(new TargetOutcome(target.TaskId, CommandStatus.Committed, null));
            }
        }

        _checkpoint?.Invoke("pin-cleared");

        if (clearedOrDue.Count > 0)
        {
            // A fresh instance reloads the file, so keys written by other processes are kept.
            var state = new JsonFileUiStateService(_uiStatePath);
            foreach (var id in clearedOrDue)
                state.Set(MyDayDismissals.KeyFor(id, DateOnly.ParseExact(intent.Day, "yyyy-MM-dd")), true);
            state.Save();
        }

        _checkpoint?.Invoke("dismissal-saved");

        if (results.Any(r => r.Status == CommandStatus.Failed))
            return new CommandOutcome(intent.CommandId, CommandStatus.Failed, false, results,
                "Some changes could not be saved; the removal will be retried.", null);

        return Finish(intent, results, null);
    }

    private GlassworkTask? SafeLoad(string taskId)
    {
        try { return _vault.Load(taskId); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or FormatException or InvalidOperationException)
        {
            return null;
        }
    }

    private CommandOutcome Finish(Intent intent, List<TargetOutcome> results, string? message)
    {
        var status = results.All(r => r.Status == CommandStatus.Committed)
            ? CommandStatus.Committed
            : CommandStatus.Conflict;
        var outcome = new CommandOutcome(intent.CommandId, status, false, results, message, null);
        var journal = ReadJournal();
        journal.Intents.RemoveAll(i => i.CommandId == intent.CommandId);
        return Record(journal, outcome);
    }

    private CommandOutcome Record(Journal journal, CommandOutcome outcome)
    {
        journal.Outcomes.RemoveAll(o => o.CommandId == outcome.CommandId);
        journal.Outcomes.Add(outcome with { Snapshot = null });
        if (journal.Outcomes.Count > OutcomeRetention)
            journal.Outcomes.RemoveRange(0, journal.Outcomes.Count - OutcomeRetention);
        WriteJournal(journal);
        return outcome;
    }

    private static CommandOutcome Conflict(string commandId, string message) =>
        new(commandId, CommandStatus.Conflict, false, [], message, null);

    private Journal ReadJournal()
    {
        if (!File.Exists(_journalPath)) return new Journal();
        try
        {
            return JsonSerializer.Deserialize<Journal>(File.ReadAllText(_journalPath), HostProtocol.Json) ?? new Journal();
        }
        catch (JsonException)
        {
            // Never start over from an empty journal: pending intents and replay outcomes would
            // be lost. Keep the bytes and refuse new removals until the copy is handled.
            File.Move(_journalPath, $"{_journalPath}.corrupt-{DateTime.UtcNow:yyyyMMddHHmmssfff}");
            return new Journal();
        }
    }

    private string[] CorruptJournalCopies() =>
        Directory.Exists(Path.GetDirectoryName(_journalPath))
            ? Directory.GetFiles(Path.GetDirectoryName(_journalPath)!, Path.GetFileName(_journalPath) + ".corrupt-*")
            : [];

    private void WriteJournal(Journal journal)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(_journalPath)!);
        var temp = $"{_journalPath}.{Guid.NewGuid():N}.tmp";
        File.WriteAllText(temp, JsonSerializer.Serialize(journal, HostProtocol.Json), new UTF8Encoding(false));
        File.Move(temp, _journalPath, overwrite: true);
    }

    private sealed class Journal
    {
        public List<Intent> Intents { get; set; } = [];
        public List<CommandOutcome> Outcomes { get; set; } = [];
    }

    private sealed record IntentTarget(string TaskId, string? ExpectedRevision, bool ClearPin, string MutationId);

    private sealed record Intent(
        string CommandId,
        string Day,
        List<IntentTarget> Targets,
        List<TargetOutcome> Rejected);
}
