using System;
using System.Collections.Generic;
using System.Linq;
using Glasswork.Core.Models;
using Glasswork.Core.Queries;

namespace Glasswork.Core.Services;

/// <summary>The My Day rows composed for one local day.</summary>
public sealed record MyDayComposition(
    DateOnly Today,
    IReadOnlyList<GlassworkTask> TodayTasks,
    IReadOnlyList<GlassworkTask> RecentlyCompleted,
    IReadOnlyList<GlassworkTask> Suggestions,
    IReadOnlyDictionary<string, GlassworkTask> SourceTasks,
    IReadOnlySet<string> IndependentlyPromotedTaskIds);

/// <summary>
/// Pure My Day composition (ADR 0013, 0017, 0029): Task Query selection, virtual Subtask
/// promotion, PBI container grouping, recently-completed and suggestions, all against one
/// injected local day. Shared by the native view model and the shared local host so both
/// clients see the same plan.
/// </summary>
public static class MyDayComposer
{
    public static MyDayComposition Compose(
        ITaskQuery taskQuery,
        IEnumerable<string> indexedTaskIds,
        Func<string, DateOnly, bool> isDismissed,
        DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(taskQuery);
        ArgumentNullException.ThrowIfNull(indexedTaskIds);
        ArgumentNullException.ThrowIfNull(isDismissed);

        var today = DateOnly.FromDateTime(now.Date);
        TaskQueryRequest CreateRequest(IEnumerable<string> taskIds) =>
            new(
                now,
                new MyDayTaskSelection(
                    taskIds.Where(id => isDismissed(id, today)).ToHashSet(StringComparer.Ordinal),
                    IncludeDone: false,
                    IncludeSubtasks: false));

        var queryResult = taskQuery is IWarmTaskQueryExecution warm
            ? warm.ExecuteWithSnapshotContext(CreateRequest)
            : taskQuery.Execute(CreateRequest(indexedTaskIds));
        EnsureSuccessful(queryResult);

        var all = queryResult.MaterializeSourceTasks();
        var promoted = new List<GlassworkTask>();
        foreach (var task in queryResult.MaterializeTasks())
        {
            // A PBI is a container: its own import-stamped due must not count as a direct
            // promotion, otherwise its actionable children would be hidden.
            var directlyPromoted =
                task.MyDay.HasValue ||
                (task.Type != GlassworkTask.Types.Pbi
                 && task.Due.HasValue
                 && DateOnly.FromDateTime(task.Due.Value.Date) <= today
                 && task.Status != GlassworkTask.Statuses.Done);
            task.TodaysSubtasks = task.Type == GlassworkTask.Types.Pbi || !directlyPromoted
                ? MyDayPromotionPolicy.TodaysSubtasks(task, today)
                : null;
            promoted.Add(task);
        }

        var grouped = MyDayContainerGrouper.Group(promoted, all, today);

        var recentlyCompleted = all.Values
            .Where(task => IsRecentlyCompleted(task, today))
            .OrderByDescending(task => task.CompletedAt)
            .ToList();

        var alreadyToday = new HashSet<string>(StringComparer.Ordinal);
        foreach (var row in grouped)
        {
            alreadyToday.Add(row.Id);
            if (row.TodaysChildren is null) continue;
            foreach (var child in row.TodaysChildren) alreadyToday.Add(child.Id);
        }

        var suggestions = all.Values.Where(task =>
                !task.IsTerminal &&
                task.Status != GlassworkTask.Statuses.Blocked &&
                !alreadyToday.Contains(task.Id) &&
                ((task.MyDay.HasValue && DateOnly.FromDateTime(task.MyDay.Value.Date) < today) ||
                 task.Priority is "high" or "urgent"))
            .Take(10)
            .ToList();

        return new MyDayComposition(
            today,
            grouped,
            recentlyCompleted,
            suggestions,
            all,
            promoted.Select(task => task.Id).ToHashSet(StringComparer.Ordinal));
    }

    private static bool IsRecentlyCompleted(GlassworkTask task, DateOnly today)
    {
        if (task.Status != GlassworkTask.Statuses.Done) return false;
        if (!task.CompletedAt.HasValue) return false;
        if (DateOnly.FromDateTime(task.CompletedAt.Value.Date) != today) return false;
        var realMyDay = task.MyDay.HasValue && DateOnly.FromDateTime(task.MyDay.Value.Date) == today;
        var virtualDueToday = task.Due.HasValue && DateOnly.FromDateTime(task.Due.Value.Date) <= today;
        return realMyDay || virtualDueToday;
    }

    private static void EnsureSuccessful(TaskQueryResult result)
    {
        if (result.IsSuccess) return;
        var diagnostics = string.Join(
            "; ",
            result.Diagnostics.Select(d => $"{d.Code}: {d.Message}"));
        throw new InvalidOperationException($"My Day Task Query failed: {diagnostics}");
    }
}
