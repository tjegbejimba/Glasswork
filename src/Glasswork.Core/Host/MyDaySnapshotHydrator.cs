using System;
using System.Collections.Generic;
using System.Linq;
using Glasswork.Core.Models;
using Glasswork.Core.Services;

namespace Glasswork.Core.Host;

/// <summary>Maps a composed My Day to and from the wire snapshot.</summary>
public static class MyDaySnapshotHydrator
{
    private static readonly FrontmatterParser Parser = new();

    public static MyDaySnapshot ToSnapshot(long revision, MyDayComposition composition) =>
        new(
            revision,
            composition.Today.ToString("yyyy-MM-dd"),
            composition.TodayTasks.Select(ToRow).ToList(),
            composition.RecentlyCompleted.Select(ToRow).ToList(),
            composition.Suggestions.Select(ToRow).ToList());

    /// <summary>
    /// Rebuilds native row models. Source-task bookkeeping (<see cref="MyDayComposition.SourceTasks"/>)
    /// is not carried: it exists for the in-process Planner, which never uses the host.
    /// </summary>
    public static MyDayComposition ToComposition(MyDaySnapshot snapshot) =>
        new(
            DateOnly.ParseExact(snapshot.LocalDay, "yyyy-MM-dd"),
            snapshot.Today.Select(ToTask).ToList(),
            snapshot.RecentlyCompleted.Select(ToTask).ToList(),
            snapshot.Suggestions.Select(ToTask).ToList(),
            new Dictionary<string, GlassworkTask>(StringComparer.Ordinal),
            new HashSet<string>(StringComparer.Ordinal));

    private static MyDayRow ToRow(GlassworkTask task)
    {
        var promoted = task.TodaysSubtasks?
            .Select(sub => (Sub: sub, Index: IndexOfReference(task.Subtasks, sub)))
            .Where(pair => pair.Index >= 0)
            .Select(pair => new MyDaySubtask(pair.Index, pair.Sub.Text, pair.Sub.IsCompleted, pair.Sub.Status ?? ""))
            .ToList();
        return new MyDayRow(
            task.Id,
            task.Title,
            task.Status,
            task.Priority,
            task.Type,
            task.Due?.ToString("yyyy-MM-dd"),
            task.MyDay?.ToString("yyyy-MM-dd"),
            task.Parent,
            task.ResourceRevision,
            Parser.Serialize(task),
            promoted,
            task.TodaysChildren?.Select(ToRow).ToList());
    }

    private static GlassworkTask ToTask(MyDayRow row)
    {
        var task = Parser.Parse(row.Markdown);
        task.ResourceRevision = row.ResourceRevision;
        if (row.TodaysSubtasks is not null)
        {
            task.TodaysSubtasks = row.TodaysSubtasks
                .Where(sub => sub.Index >= 0 && sub.Index < task.Subtasks.Count)
                .Select(sub => task.Subtasks[sub.Index])
                .ToList();
        }
        if (row.Children is not null)
            task.TodaysChildren = row.Children.Select(ToTask).ToList();
        return task;
    }

    private static int IndexOfReference(IReadOnlyList<SubTask> subtasks, SubTask target)
    {
        for (var i = 0; i < subtasks.Count; i++)
            if (ReferenceEquals(subtasks[i], target)) return i;
        return -1;
    }
}
