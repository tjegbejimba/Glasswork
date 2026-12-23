using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Text.Json;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Glasswork.Core.Models;
using Glasswork.Core.Queries;
using Glasswork.Core.Services;

namespace Glasswork.ViewModels;

public partial class MyDayViewModel : ObservableObject
{
    private readonly TaskService _taskService;
    private readonly VaultService _vault;
    private readonly IndexService _index;
    private readonly ResourceMutationService _mutations;
    private readonly IUiStateService? _uiState;
    private readonly IPerformanceTracer _performanceTracer;
    private readonly ITaskQuery _taskQuery;
    private readonly Glasswork.Core.Host.IMyDaySnapshotSource? _snapshotSource;
    private readonly PlannerSubtaskIdentityStore _plannerIdentities = new();
    internal IReadOnlyDictionary<string, GlassworkTask> LastRefreshTasks { get; private set; } =
        new Dictionary<string, GlassworkTask>(StringComparer.Ordinal);
    internal IReadOnlySet<string> LastRefreshIndependentlyPromotedTaskIds { get; private set; } =
        new HashSet<string>(StringComparer.Ordinal);

    public ObservableCollection<GlassworkTask> TodayTasks { get; } = [];
    public ObservableCollection<GlassworkTask> RecentlyCompletedTasks { get; } = [];
    public ObservableCollection<GlassworkTask> Suggestions { get; } = [];

    [ObservableProperty] public partial bool ShowSuggestions { get; set; }

    /// <summary>
    /// Non-null when the last My Day mutation could not be applied — a Resource Revision
    /// conflict, a missing Task, a malformed Task file, or a read-only (cancelled/blocked)
    /// Task. Surfaced by <c>MyDayPage</c> in an error InfoBar, mirroring
    /// <c>PlannerViewModel.ErrorMessage</c>. Cleared by the next fully successful mutation,
    /// or by <see cref="DismissError"/> when the user closes the InfoBar.
    /// </summary>
    [ObservableProperty] public partial string? ErrorMessage { get; set; }

    /// <summary>
    /// Acknowledges the current error. The page re-opens its InfoBar from
    /// <see cref="ErrorMessage"/> on every refresh, so closing the bar without clearing
    /// the view model's state would let the next unrelated refresh — a file-watcher tick,
    /// a navigation, the Refresh button — resurrect a message the user already dismissed.
    /// Deliberately does not refresh: acknowledging an error is not a Vault operation.
    /// </summary>
    public void DismissError() => ErrorMessage = null;

    public MyDayViewModel(VaultService vault, TaskService taskService, IUiStateService? uiState = null)
        : this(vault, taskService, EnsureSeededIndex(vault), uiState, null, null) { }

    public MyDayViewModel(
        VaultService vault,
        TaskService taskService,
        IndexService index,
        IUiStateService? uiState = null,
        ITaskQuery? taskQuery = null)
        : this(vault, taskService, index, uiState, taskQuery, null) { }

    public MyDayViewModel(
        VaultService vault,
        TaskService taskService,
        IndexService index,
        IUiStateService? uiState,
        ITaskQuery? taskQuery,
        IPerformanceTracer? performanceTracer)
        : this(vault, taskService, index, uiState, taskQuery, performanceTracer, null) { }

    /// <param name="snapshotSource">
    /// When supplied (the native app, ADR 0029) My Day reads come from the shared local
    /// host asynchronously. A failed read is surfaced, never answered from the local Index.
    /// </param>
    public MyDayViewModel(
        VaultService vault,
        TaskService taskService,
        IndexService index,
        IUiStateService? uiState,
        ITaskQuery? taskQuery,
        IPerformanceTracer? performanceTracer,
        Glasswork.Core.Host.IMyDaySnapshotSource? snapshotSource)
    {
        _vault = vault ?? throw new ArgumentNullException(nameof(vault));
        _taskService = taskService ?? throw new ArgumentNullException(nameof(taskService));
        _index = index ?? throw new ArgumentNullException(nameof(index));
        _mutations = _vault.Mutations;
        _uiState = uiState;
        _performanceTracer = performanceTracer ?? PerformanceTracer.Disabled;
        _taskQuery = taskQuery ?? new WarmIndexTaskQuery(index, new BacklinkIndex());
        _snapshotSource = snapshotSource;
    }

    private static IndexService EnsureSeededIndex(VaultService vault)
    {
        var idx = new IndexService(vault);
        idx.EnsureLoaded();
        return idx;
    }

    private static string DismissKey(string taskId) =>
        MyDayDismissals.KeyFor(taskId, System.DateOnly.FromDateTime(System.DateTime.Today));

    internal void ReconcilePlannerIdentities(GlassworkTask task) =>
        _plannerIdentities.Reconcile(task);

    [RelayCommand]
    public void Refresh()
    {
        if (_snapshotSource is not null)
        {
            _ = RefreshFromHostAsync();
            return;
        }

        Refreshing?.Invoke();
        using (var trace = _performanceTracer.BeginSpan("my_day.refresh_data"))
        {
            try
            {
                RefreshData(trace);
            }
            catch
            {
                trace.SetOutcome("error");
                throw;
            }
        }
        Refreshed?.Invoke();
    }

    private int _hostRefreshRequests;
    private int _hostRefreshRunning;
    private string? _hostError;

    // Coalesces overlapping requests: one read in flight, one more queued if anything
    // asked while it ran. The await continuation resumes on the caller's (UI) context.
    private async System.Threading.Tasks.Task RefreshFromHostAsync()
    {
        System.Threading.Interlocked.Increment(ref _hostRefreshRequests);
        if (System.Threading.Interlocked.Exchange(ref _hostRefreshRunning, 1) == 1)
            return;

        try
        {
            while (true)
            {
                var observed = System.Threading.Volatile.Read(ref _hostRefreshRequests);
                Glasswork.Core.Host.MyDaySnapshot? snapshot = null;
                string? failure = null;
                try
                {
                    snapshot = await _snapshotSource!.GetMyDayAsync(default);
                }
                catch (Exception ex)
                {
                    failure = ex.Message;
                }

                Refreshing?.Invoke();
                if (snapshot is not null)
                {
                    _hostLocalDay = snapshot.LocalDay;
                    using var trace = _performanceTracer.BeginSpan("my_day.refresh_data");
                    ApplyComposition(Glasswork.Core.Host.MyDaySnapshotHydrator.ToComposition(snapshot), trace);
                    if (_hostError is not null && ErrorMessage == _hostError) ErrorMessage = null;
                    _hostError = null;
                }
                else
                {
                    _hostError = $"Glasswork host unavailable — showing the last known My Day. {failure}";
                    ErrorMessage = _hostError;
                }
                Refreshed?.Invoke();

                if (System.Threading.Interlocked.CompareExchange(ref _hostRefreshRequests, 0, observed) == observed)
                    return;
            }
        }
        finally
        {
            System.Threading.Interlocked.Exchange(ref _hostRefreshRunning, 0);
        }
    }

    private void RefreshData(IPerformanceTraceScope trace)
    {
        var composition = MyDayComposer.Compose(
            _taskQuery,
            _index.Tasks.Keys,
            (taskId, day) => _uiState?.Get<bool>(MyDayDismissals.KeyFor(taskId, day)) ?? false,
            TimeProvider.System.GetLocalNow());

        LastRefreshTasks = composition.SourceTasks;
        foreach (var task in composition.SourceTasks.Values)
            _plannerIdentities.Reconcile(task);
        foreach (var task in composition.TodayTasks)
            _plannerIdentities.Reconcile(task);
        LastRefreshIndependentlyPromotedTaskIds = composition.IndependentlyPromotedTaskIds;
        ApplyComposition(composition, trace);
    }

    private void ApplyComposition(MyDayComposition composition, IPerformanceTraceScope trace)
    {
        ReconcileTaskCollection(TodayTasks, composition.TodayTasks);
        ReconcileTaskCollection(RecentlyCompletedTasks, composition.RecentlyCompleted);
        ReconcileTaskCollection(Suggestions, composition.Suggestions);

        trace.SetCount("today_count", TodayTasks.Count);
        trace.SetCount("recently_completed_count", RecentlyCompletedTasks.Count);
        trace.SetCount("suggestion_count", Suggestions.Count);
    }

    private static void ReconcileTaskCollection(
        ObservableCollection<GlassworkTask> collection,
        IReadOnlyList<GlassworkTask> target)
    {
        var liveIds = target.Select(t => t.Id).ToHashSet(StringComparer.Ordinal);
        for (var i = collection.Count - 1; i >= 0; i--)
        {
            if (!liveIds.Contains(collection[i].Id))
            {
                collection.RemoveAt(i);
            }
        }

        for (var targetIndex = 0; targetIndex < target.Count; targetIndex++)
        {
            var desired = target[targetIndex];
            var existingIndex = IndexOfTask(collection, desired.Id, targetIndex);
            if (existingIndex < 0)
            {
                collection.Insert(targetIndex, desired);
                continue;
            }

            if (existingIndex != targetIndex)
            {
                collection.Move(existingIndex, targetIndex);
            }

            CopyTaskState(collection[targetIndex], desired);
        }
    }

    private static int IndexOfTask(
        ObservableCollection<GlassworkTask> collection,
        string taskId,
        int startIndex)
    {
        for (var i = startIndex; i < collection.Count; i++)
        {
            if (string.Equals(collection[i].Id, taskId, StringComparison.Ordinal))
            {
                return i;
            }
        }

        return -1;
    }

    /// <summary>
    /// Refreshes a bound row in place while keeping its object identity, so WinUI does not
    /// tear down and rebuild the visual for a Task that is merely being updated.
    ///
    /// Durable state comes from <see cref="GlassworkTask.CopyDurableStateFrom"/> — the single
    /// definition of a Task's serialized state — so the row can never end up showing refreshed
    /// content while carrying a stale <see cref="GlassworkTask.ResourceRevision"/> or dropped
    /// durable fields. That drift was the v1.4.11 My Day crash: a suggestion row that looked
    /// current but failed its next optimistic-concurrency precondition.
    ///
    /// Only documented transient UI state is handled here: <see cref="GlassworkTask.IsManuallyCollapsed"/>
    /// is preserved from the existing row (it is per-page state owned by <c>IUiStateService</c>),
    /// while the My Day presentation fields are taken from the freshly computed source.
    /// </summary>
    private static void CopyTaskState(GlassworkTask target, GlassworkTask source)
    {
        var isManuallyCollapsed = target.IsManuallyCollapsed;

        target.CopyDurableStateFrom(source);

        target.TodaysSubtasks = source.TodaysSubtasks;
        target.TodaysChildren = source.TodaysChildren;
        target.IsManuallyCollapsed = isManuallyCollapsed;
    }

    /// <summary>
    /// Raised synchronously at the very top of <see cref="Refresh"/>, BEFORE
    /// any of <see cref="TodayTasks"/>, <see cref="RecentlyCompletedTasks"/>, or
    /// <see cref="Suggestions"/> are reconciled. Subscribers can read the pre-refresh
    /// state of those collections (e.g. to snapshot UI state that depends on them,
    /// like <c>ScrollViewer.VerticalOffset</c> of the bound My Day <c>ListView</c>).
    ///
    /// Contract (mirrors <see cref="Refreshed"/>):
    /// <list type="bullet">
    ///   <item><description>Fires synchronously on whichever thread called
    ///     <see cref="Refresh"/>. All current call sites invoke <see cref="Refresh"/>
    ///     on the UI thread; subscribers that touch XAML controls should still
    ///     verify <c>HasThreadAccess</c> defensively.</description></item>
    ///   <item><description>Fires exactly once per <see cref="Refresh"/> call,
    ///     and always BEFORE <see cref="Refreshed"/>.</description></item>
    ///   <item><description>Subscribers must not throw — an exception will propagate
    ///     out of <see cref="Refresh"/> and prevent the refresh from running.</description></item>
    ///   <item><description>Subscribers must not call <see cref="Refresh"/> re-entrantly.</description></item>
    /// </list>
    /// </summary>
    public event Action? Refreshing;

    /// <summary>
    /// Raised exactly once at the end of <see cref="Refresh"/> after all collections
    /// (<see cref="TodayTasks"/>, <see cref="RecentlyCompletedTasks"/>,
    /// <see cref="Suggestions"/>) have been fully populated. Page hosts subscribe to
    /// this instead of individual <c>CollectionChanged</c> events so post-refresh work
    /// (empty-state UI, per-task collapse-state hydration, scroll restore) is computed
    /// against the final state after any inserts, removes, moves, or item updates.
    ///
    /// Contract:
    /// <list type="bullet">
    ///   <item><description>Fires synchronously on whichever thread called
    ///     <see cref="Refresh"/>. All current call sites invoke <see cref="Refresh"/>
    ///     on the UI thread (commands and watcher callbacks dispatched via
    ///     <c>DispatcherQueue.TryEnqueue</c>); subscribers that touch XAML controls
    ///     should still verify <c>HasThreadAccess</c> defensively.</description></item>
    ///   <item><description>Subscribers must not throw — an exception will propagate
    ///     out of <see cref="Refresh"/> and skip any later subscribers.</description></item>
    ///   <item><description>Subscribers must not call <see cref="Refresh"/> re-entrantly —
    ///     <see cref="Refresh"/> is not designed for recursion.</description></item>
    /// </list>
    /// </summary>
    public event Action? Refreshed;

    [RelayCommand]
    public void AddToMyDay(GlassworkTask? task)
    {
        if (task is null) return;

        var failures = new List<string>();
        // A Task already pinned to today needs no Vault write, so the dismissal clear IS the
        // whole operation and must still run. Otherwise the dismissal may only be cleared
        // once the durable my_day actually landed: clearing it on a write that never happened
        // would resurrect the row in Today while disk still says it isn't there.
        var persisted = task.IsMyDay || SetMyDay(task, DateTime.Today, "Add to My Day", failures);

        if (persisted)
        {
            // Clear any prior dismiss for today so an "add" overrides it.
            _uiState?.Remove(DismissKey(task.Id));
        }

        FinishMutation(failures);
    }

    [RelayCommand]
    public void CarryAll()
    {
        var failures = new List<string>();
        foreach (var task in Suggestions.ToList())
        {
            // Carry forward is an explicit "put this in today", never a toggle: a carryover
            // row's my_day is a PAST date, so toggling would clear it instead of carrying it.
            SetMyDay(task, DateTime.Today, "Carry to My Day", failures);
        }

        FinishMutation(failures);
    }

    [RelayCommand]
    public void RemoveFromMyDay(GlassworkTask? task)
    {
        if (task is null) return;

        if (_snapshotSource is Glasswork.Core.Host.IHostSession host)
        {
            _ = RemoveViaHostAsync(host, task);
            return;
        }

        var failures = new List<string>();
        // A PBI container's X removes the WHOLE group: apply the removal plan to each
        // nested child (so the group leaves My Day) and to the container PBI itself (so
        // an independently promoted PBI can't pop back as a standalone row). For a plain
        // row this is just the row itself. See ADR 0017 / issue #337.
        foreach (var target in MyDayRemovalPolicy.RemovalTargets(task))
        {
            var plan = MyDayRemovalPolicy.PlanRemoval(target);

            // When the plan needs no durable clear (a virtual row surfaced by its due date,
            // never pinned), the dismissal alone IS the removal and always applies. When it
            // does need one, dismiss only if that clear landed — dismissing a target whose
            // clear failed would hide the failure today and let the still-pinned Task recur
            // tomorrow. Gating per target keeps a partial failure honest: the targets that
            // cleared disappear, the one that didn't stays visible under the error bar.
            var cleared = !plan.ClearMyDayFlag
                // Explicit clear, not a toggle: a carryover row (my_day in the past) is not
                // "in My Day today", so toggling it would PIN it to today — the inverse of
                // what the user asked for.
                || SetMyDay(target, null, "Remove from My Day", failures);

            if (plan.SetDismissForToday && cleared)
            {
                _uiState?.Set(DismissKey(target.Id), true);
            }
        }

        FinishMutation(failures);
    }

    /// <summary>
    /// Native removal when the shared host is attached (ADR 0029): the host applies the same
    /// removal plan, persists dismissals in DevBox-local UI state and recovers an interrupted
    /// pinned removal. A success is only ever the host's committed outcome; a conflict or an
    /// unreachable host is shown and the view is refreshed from the host, never patched locally.
    /// </summary>
    private async System.Threading.Tasks.Task RemoveViaHostAsync(
        Glasswork.Core.Host.IHostSession host,
        GlassworkTask task)
    {
        var targets = MyDayRemovalPolicy.RemovalTargets(task)
            .Select(target => new Glasswork.Core.Host.RemovalTarget(target.Id, target.ResourceRevision))
            .ToList();
        var command = new Glasswork.Core.Host.RemoveFromMyDayCommand(
            $"native-{Guid.NewGuid():N}",
            _hostLocalDay ?? DateTime.Today.ToString("yyyy-MM-dd"),
            targets);

        string? error = null;
        var watch = new Glasswork.Core.Host.CommandOutcomeWatch(host, command.CommandId);
        var keepWatching = false;
        try
        {
            var outcome = await host.RemoveFromMyDayAsync(command, default);
            if (outcome.Status != Glasswork.Core.Host.CommandStatus.Committed)
            {
                var detail = string.Join(
                    " ",
                    outcome.Targets
                        .Where(t => t.Status != Glasswork.Core.Host.CommandStatus.Committed && t.Message is not null)
                        .Select(t => t.Message!)
                        .Append(outcome.Message ?? string.Empty)
                        .Where(s => s.Length > 0)
                        .Distinct());
                error = $"Remove from My Day for \"{task.Title}\" was not applied. {detail} The view was refreshed.".Trim();
            }
        }
        catch (Glasswork.Core.Host.HostUnavailableException ex) when (ex.OutcomeUnknown)
        {
            // The host may have committed this; never claim "not applied" before it settles.
            error = $"Checking whether \"{task.Title}\" was removed from My Day…";
            var title = task.Title;
            keepWatching = true;
            var inline = true;
            watch.WhenSettled(settled =>
            {
                var applied = settled.Status is Glasswork.Core.Host.CommandStatus.Committed
                    or Glasswork.Core.Host.CommandStatus.AlreadyDone;
                var message = applied
                    ? null
                    : $"Remove from My Day for \"{title}\" was not applied. {settled.Message} The view was refreshed.".Trim();
                if (inline)
                {
                    error = message;
                    return;
                }

                ErrorMessage = message;
                Refresh();
            });
            inline = false;
        }
        catch (Exception ex) when (ex is Glasswork.Core.Host.HostUnavailableException or OperationCanceledException)
        {
            error = $"Remove from My Day for \"{task.Title}\" was not applied: {ex.Message}";
        }
        finally
        {
            if (!keepWatching) watch.Dispose();
        }

        ErrorMessage = error;
        Refresh();
    }

    private string? _hostLocalDay;

    /// <summary>
    /// Durably clears the Task's own due date. Unlike <see cref="RemoveFromMyDay"/> — which
    /// only dismisses a due-surfaced row for today — this removes the signal that virtually
    /// promotes the Task (ADR 0008), so a Task parked back on the ADO backlog stops
    /// re-surfacing as Overdue. A pin is a separate fact and is left alone, and nested
    /// children keep their own due dates.
    /// </summary>
    [RelayCommand]
    public void ClearDueDate(GlassworkTask? task)
    {
        if (task is null) return;

        var failures = new List<string>();
        ApplyFields(
            task,
            "Clear due date",
            failures,
            new Dictionary<string, object?> { ["due_date"] = null });
        FinishMutation(failures);
    }

    [RelayCommand]
    public void SetStatus(string newStatus)
    {
        // Applied to the task in context (via parameter binding)
    }

    [RelayCommand]
    public void CompleteTask(GlassworkTask? task)
    {
        if (task is null) return;

        var failures = new List<string>();
        SetTaskStatus(task, GlassworkTask.Statuses.Done, "Complete task", failures);
        FinishMutation(failures);
    }

    [RelayCommand]
    public void UncompleteTask(GlassworkTask? task)
    {
        if (task is null) return;

        var failures = new List<string>();
        SetTaskStatus(task, GlassworkTask.Statuses.Todo, "Reopen task", failures);
        FinishMutation(failures);
    }

    /// <summary>
    /// Applies an explicit My Day date (or clears it when <paramref name="value"/> is null)
    /// to the Task's current Vault state under the mutation lease. Returns false when the
    /// change did not persist.
    /// </summary>
    private bool SetMyDay(GlassworkTask task, DateTime? value, string operation, List<string> failures) =>
        ApplyFields(
            task,
            operation,
            failures,
            new Dictionary<string, object?>
            {
                ["scheduled"] = value?.ToString("yyyy-MM-dd"),
            });

    /// <summary>
    /// Applies an explicit target status. <c>set_task_fields</c> routes <c>status</c> through
    /// the same <see cref="TaskService"/> transition helper the in-app command used, so
    /// <c>completed_at</c> stamping and the cancelled/blocked guards are preserved. Returns
    /// false when the change did not persist.
    /// </summary>
    private bool SetTaskStatus(GlassworkTask task, string status, string operation, List<string> failures) =>
        ApplyFields(
            task,
            operation,
            failures,
            new Dictionary<string, object?>
            {
                ["status"] = status,
            });

    /// <summary>
    /// Commits an explicit-intent field set against the Task's <b>current</b> Vault state,
    /// guarded by the revision the row is displaying.
    ///
    /// This replaces the previous read-modify-write-the-whole-object path
    /// (<c>TaskService.ToggleMyDay</c>/<c>SetStatus</c> → <c>VaultService.Save</c>), which
    /// serialized the entire in-memory row and therefore let any field the row failed to
    /// refresh overwrite newer Vault bytes. Sending only the intended fields means a
    /// concurrent external edit to an unrelated field is preserved rather than clobbered.
    ///
    /// A conflict is reported, never retried: silently replaying against newer bytes would
    /// re-introduce the lost-update the optimistic-concurrency guard exists to prevent.
    /// </summary>
    private bool ApplyFields(
        GlassworkTask task,
        string operation,
        List<string> failures,
        Dictionary<string, object?> fields)
    {
        var mutationId = $"my-day-{Guid.NewGuid():N}";
        var payload = JsonSerializer.SerializeToElement(fields);

        ResourceMutationOutcome outcome;
        try
        {
            outcome = _mutations.TransactSingleTask(
                mutationId,
                task.Id,
                task.ResourceRevision,
                payload);
        }
        catch (Exception ex) when (IsMutationPersistenceFailure(ex))
        {
            failures.Add($"{operation} failed for \"{task.Title}\": {ex.Message}");
            return false;
        }

        if (outcome.Outcome is "applied" or "no_op") return true;

        failures.Add(DescribeFailure(operation, task, outcome));
        return false;
    }

    private static string DescribeFailure(
        string operation,
        GlassworkTask task,
        ResourceMutationOutcome outcome)
    {
        var detail = outcome.Outcome switch
        {
            "conflict" =>
                "it changed in the vault after this view loaded. Refresh and try again.",
            "not_found" => "it no longer exists in the vault.",
            "precondition_required" =>
                "its vault revision is unknown here. Refresh and try again.",
            _ => outcome.Diagnostics?.FirstOrDefault()?.Message
                 ?? outcome.Error
                 ?? $"the vault reported '{outcome.Outcome}'.",
        };

        return $"{operation} failed for \"{task.Title}\" — {detail}";
    }

    /// <summary>
    /// Refreshes the view and publishes the outcome of the mutation batch. Multi-target
    /// operations (Carry all, container removal) run every target before reporting, so one
    /// conflicting Task never silently aborts the rest of the group.
    /// </summary>
    private void FinishMutation(List<string> failures)
    {
        ErrorMessage = failures.Count == 0 ? null : string.Join(" ", failures);
        // The host reads dismissals from the UI state file, not from this process's memory.
        if (_snapshotSource is not null) _uiState?.Save();
        Refresh();
    }

    private static bool IsMutationPersistenceFailure(Exception exception) =>
        ResourceMutationService.IsExpectedPersistenceFailure(exception);
}
