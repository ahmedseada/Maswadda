using Maswadda.Domain.Entities;

namespace Maswadda.Application.Services;

/// <summary>Open and done tasks of one pad.</summary>
public readonly record struct PadTaskCount(int Open, int Done)
{
    public int Total => Open + Done;
}

/// <summary>
/// The ONE task count of the app. The toolbar tasks pill, the tasks dashboard, the pad rows' task badges and the open
/// pad's live numbers all come from here, with one rule: cards marked as tasks plus every Task List row
/// (<see cref="TaskDashboardService.CollectTasks"/>).
/// </summary>
public sealed class TaskCountService
{
    private readonly TaskDashboardService _dashboard;
    private readonly object _sync = new();
    private Dictionary<Guid, PadTaskCount> _pads = [];

    public TaskCountService(TaskDashboardService dashboard)
    {
        _dashboard = dashboard ?? throw new ArgumentNullException(nameof(dashboard));
    }

    /// <summary>Raised after the counts changed (from storage or from the open pad).</summary>
    public event Action? Changed;

    /// <summary>The last dashboard read from storage.</summary>
    public TaskDashboard Last { get; private set; } = TaskDashboard.Empty;

    public int Open
    {
        get
        {
            lock (_sync)
            {
                return _pads.Values.Sum(p => p.Open);
            }
        }
    }

    public int Done
    {
        get
        {
            lock (_sync)
            {
                return _pads.Values.Sum(p => p.Done);
            }
        }
    }

    public int Total => Open + Done;

    /// <summary>The counts of one pad (zero when it has no tasks).</summary>
    public PadTaskCount For(Guid padId)
    {
        lock (_sync)
        {
            return _pads.TryGetValue(padId, out PadTaskCount count) ? count : default;
        }
    }

    /// <summary>Re-reads every pad's tasks from storage.</summary>
    public async Task<TaskDashboard> RefreshAsync(CancellationToken ct = default)
    {
        TaskDashboard dashboard = await _dashboard.LoadAsync(ct).ConfigureAwait(false);
        lock (_sync)
        {
            Last = dashboard;
            _pads = dashboard.Pads.ToDictionary(p => p.BoardId, p => new PadTaskCount(p.TotalCount - p.DoneCount, p.DoneCount));
        }

        Changed?.Invoke();
        return dashboard;
    }

    /// <summary>Updates one pad from its live cards (the open pad, before its edits reach storage).</summary>
    public void UpdatePad(Guid padId, IEnumerable<CanvasItem> items)
    {
        PadTaskCount count = Count(padId, items);
        bool changed;
        lock (_sync)
        {
            changed = !_pads.TryGetValue(padId, out PadTaskCount old) || old != count;
            if (count.Total == 0)
            {
                _pads.Remove(padId);
            }
            else
            {
                _pads[padId] = count;
            }
        }

        if (changed)
        {
            Changed?.Invoke();
        }
    }

    /// <summary>The counts of a set of cards under the one rule (marked cards plus Task List rows).</summary>
    public static PadTaskCount Count(Guid padId, IEnumerable<CanvasItem> items)
    {
        List<TaskEntry> tasks = TaskDashboardService.CollectTasks(padId, items);
        int done = tasks.Count(t => t.IsDone);
        return new PadTaskCount(tasks.Count - done, done);
    }
}
