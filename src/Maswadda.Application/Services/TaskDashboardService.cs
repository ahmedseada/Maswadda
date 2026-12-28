using Maswadda.Application.CardGraph;
using Maswadda.Application.Calendar;
using Maswadda.Application.Elements;
using Maswadda.Application.Ports;
using Maswadda.Application.Proposals;
using Maswadda.Domain.Entities;
using Maswadda.Domain.Enums;

namespace Maswadda.Application.Services;

/// <summary>Where a dashboard task comes from.</summary>
public enum TaskEntryKind
{
    /// <summary>A whole card marked as a task (its header checkbox).</summary>
    Card = 0,

    /// <summary>One checklist row of a Task List card, or one task of a Phases card.</summary>
    ChecklistRow = 1
}

/// <summary>One task shown on the tasks dashboard.</summary>
/// <param name="BoardId">Pad holding the card.</param>
/// <param name="ItemId">Card id.</param>
/// <param name="Kind">Card task or checklist row.</param>
/// <param name="RowIndex">Checklist row index; -1 for card tasks.</param>
/// <param name="Text">Task text: the card title, or the row label.</param>
/// <param name="CardTitle">Title of the card that holds the task.</param>
/// <param name="ItemType">Card type.</param>
/// <param name="IsDone">Whether the task is finished.</param>
/// <param name="Due">When a card task is due; null when it has no date, and for checklist rows.</param>
public sealed record TaskEntry(
    Guid BoardId,
    Guid ItemId,
    TaskEntryKind Kind,
    int RowIndex,
    string Text,
    string CardTitle,
    CanvasItemType ItemType,
    bool IsDone,
    ReadDate? Due = null);

/// <summary>The tasks of one pad.</summary>
public sealed record PadTaskGroup(Guid BoardId, string BoardTitle, IReadOnlyList<TaskEntry> Tasks)
{
    public int TotalCount => Tasks.Count;
    public int DoneCount => Tasks.Count(t => t.IsDone);
}

/// <summary>Every task across every pad, grouped by pad.</summary>
public sealed record TaskDashboard(IReadOnlyList<PadTaskGroup> Pads)
{
    public static TaskDashboard Empty { get; } = new([]);

    public int TotalCount => Pads.Sum(p => p.TotalCount);
    public int DoneCount => Pads.Sum(p => p.DoneCount);
    public int OpenCount => TotalCount - DoneCount;
}

/// <summary>
/// Builds the workspace-wide tasks dashboard straight from persisted data (cards marked as task plus the rows of
/// every Task List and Phases card) and checks tasks off in storage.
/// </summary>
public sealed class TaskDashboardService
{
    private readonly IBoardRepository _boards;
    private readonly ICanvasItemRepository _items;
    private readonly IDateTimeProvider _clock;

    public TaskDashboardService(IBoardRepository boards, ICanvasItemRepository items, IDateTimeProvider clock)
    {
        _boards = boards;
        _items = items;
        _clock = clock;
    }

    /// <summary>Loads the tasks of every pad. Pads without tasks are left out; pads keep the sidebar order.</summary>
    public async Task<TaskDashboard> LoadAsync(CancellationToken ct = default)
    {
        IReadOnlyList<Board> boards = await _boards.GetAllAsync(ct).ConfigureAwait(false);
        var groups = new List<PadTaskGroup>();
        foreach (Board board in boards)
        {
            IReadOnlyList<CanvasItem> items = await _items.GetByBoardIdAsync(board.Id, ct).ConfigureAwait(false);
            List<TaskEntry> tasks = CollectTasks(board.Id, items);
            if (tasks.Count > 0)
            {
                groups.Add(new PadTaskGroup(board.Id, board.Title, tasks));
            }
        }

        return new TaskDashboard(groups);
    }

    /// <summary>Extracts the tasks of one pad's cards, ordered top-to-bottom, left-to-right as they sit on the canvas.</summary>
    public static List<TaskEntry> CollectTasks(Guid boardId, IEnumerable<CanvasItem> items)
    {
        var tasks = new List<TaskEntry>();
        foreach (CanvasItem item in items.OrderBy(i => i.Bounds.Y).ThenBy(i => i.Bounds.X))
        {
            if (item.IsTask)
            {
                tasks.Add(new TaskEntry(boardId, item.Id, TaskEntryKind.Card, -1, item.Title, item.Title, item.ItemType, item.IsTaskDone, TaskDue.Of(item.Metadata)));
            }

            if (item.ItemType is CanvasItemType.TaskList or CanvasItemType.Phases)
            {
                foreach (TaskListRow row in RowsOf(item))
                {
                    tasks.Add(new TaskEntry(boardId, item.Id, TaskEntryKind.ChecklistRow, row.RowIndex, row.Text, item.Title, item.ItemType, row.IsDone));
                }
            }
        }

        return tasks;
    }

    private static IReadOnlyList<TaskListRow> RowsOf(CanvasItem item) =>
        item.ItemType == CanvasItemType.Phases ? PhasesElementCore.TasksIn(item.TextContent) : TaskListText.Parse(item.TextContent);

    /// <summary>Ticks or unticks a task in storage and returns the updated card, or null when the card no longer exists.</summary>
    public Task<CanvasItem?> SetDoneAsync(TaskEntry entry, bool done, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(entry);
        return CardWrites.OneByOneAsync(_items, () => SetDoneCoreAsync(entry, done, ct), ct);
    }

    private async Task<CanvasItem?> SetDoneCoreAsync(TaskEntry entry, bool done, CancellationToken ct)
    {
        CanvasItem? item = await _items.GetByIdAsync(entry.ItemId, ct).ConfigureAwait(false);
        if (item is null)
        {
            return null;
        }

        DateTimeOffset now = _clock.UtcNow;
        if (entry.Kind == TaskEntryKind.Card)
        {
            item.SetTaskDone(done, now);
        }
        else if (item.ItemType == CanvasItemType.Phases)
        {
            if (PhasesElementCore.WithTaskDone(item.TextContent, entry.RowIndex, done) is not { } text)
            {
                return null;
            }

            item.UpdateText(text, now);
        }
        else
        {
            if (entry.RowIndex < 0 || entry.RowIndex >= TaskListText.Parse(item.TextContent).Count)
            {
                return null;
            }

            item.UpdateText(TaskListText.SetRowDone(item.TextContent, entry.RowIndex, done), now);
        }

        await _items.SaveAsync(item, ct).ConfigureAwait(false);
        return item;
    }
}
