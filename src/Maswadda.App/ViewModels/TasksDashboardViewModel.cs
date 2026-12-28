using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Windows.Input;
using Maswadda.Application.Ports;
using Maswadda.Application.Services;
using Maswadda.Domain.Entities;
using Microsoft.Extensions.Logging;

namespace Maswadda.App.ViewModels;

/// <summary>Which tasks the dashboard lists.</summary>
public enum TaskDashboardFilter
{
    All = 0,
    Open = 1,
    Done = 2
}

/// <summary>A task row on the dashboard (a card marked as task, or one Task List row).</summary>
public sealed class TaskDashboardItemViewModel : ObservableObject
{
    private readonly TasksDashboardViewModel _owner;
    private TaskEntry _entry;
    private bool _isDone;

    public TaskDashboardItemViewModel(TasksDashboardViewModel owner, TaskEntry entry)
    {
        _owner = owner;
        _entry = entry;
        _isDone = entry.IsDone;
    }

    public TaskEntry Entry => _entry;

    public string Text => string.IsNullOrWhiteSpace(_entry.Text) ? "(untitled)" : _entry.Text;

    /// <summary>"in Task Checklist" for checklist rows; the card type for card tasks.</summary>
    public string Context => _entry.Kind == TaskEntryKind.ChecklistRow
        ? $"in {(_entry.CardTitle.Length > 0 ? _entry.CardTitle : "Task List")}"
        : _entry.Due is { } due ? $"{_entry.ItemType} card · due {Maswadda.Application.Calendar.TaskDue.Format(due)}" : $"{_entry.ItemType} card";

    /// <summary>The task is open and its due date has passed.</summary>
    public bool IsOverdue => !_isDone && _entry.Due is { } due && Maswadda.Application.Calendar.TaskDue.IsOverdue(due, DateTime.Now);

    public bool IsChecklistRow => _entry.Kind == TaskEntryKind.ChecklistRow;

    /// <summary>Checking it off here writes straight to the card.</summary>
    public bool IsDone
    {
        get => _isDone;
        set
        {
            if (SetProperty(ref _isDone, value))
            {
                OnPropertyChanged(nameof(IsOverdue));
                _ = _owner.SetDoneAsync(this, value);
            }
        }
    }

    internal void Apply(TaskEntry entry)
    {
        _entry = entry;
        if (_isDone != entry.IsDone)
        {
            _isDone = entry.IsDone;
            OnPropertyChanged(nameof(IsDone));
        }
    }
}

/// <summary>One pad's block on the dashboard.</summary>
public sealed class TaskDashboardPadViewModel : ObservableObject
{
    public TaskDashboardPadViewModel(Guid boardId, string title, IReadOnlyList<TaskDashboardItemViewModel> items, int total, int done)
    {
        BoardId = boardId;
        Title = title;
        Items = items;
        Summary = $"{done} of {total} done";
    }

    public Guid BoardId { get; }

    public string Title { get; }

    public string Summary { get; }

    public IReadOnlyList<TaskDashboardItemViewModel> Items { get; }
}

/// <summary>
/// Tasks dashboard opened from the toolbar tasks pill: every task across all pads (cards marked as task plus Task List
/// rows), grouped by pad, with totals and Open / Done filters. Ticking an item updates its card; clicking it opens the
/// pad and pans to the card. Data comes from storage through <see cref="TaskDashboardService"/>.
/// </summary>
public sealed class TasksDashboardViewModel : DrawerViewModelBase, IDisposable
{
    private readonly TaskDashboardService _service;
    private readonly TaskCountService? _counts;
    private readonly BoardViewModel _board;
    private readonly IUiDeliveryBus _deliveryBus;
    private readonly INotificationCenter _notifications;
    private readonly ILogger<TasksDashboardViewModel> _logger;
    private readonly List<TaskDashboardItemViewModel> _allItems = [];
    private TaskDashboard _dashboard = TaskDashboard.Empty;
    private TaskDashboardFilter _filter = TaskDashboardFilter.Open;
    private CancellationTokenSource? _refreshCts;
    private bool _isLoading;
    private int _disposed;

    public TasksDashboardViewModel(
        TaskDashboardService service,
        BoardViewModel board,
        IUiDeliveryBus deliveryBus,
        INotificationCenter notifications,
        ILogger<TasksDashboardViewModel> logger,
        TaskCountService? counts = null)
    {
        _service = service;
        _counts = counts;
        if (counts is not null)
        {
            board.TaskCounts = counts;
        }

        _board = board;
        _deliveryBus = deliveryBus;
        _notifications = notifications;
        _logger = logger;

        OpenItemCommand = new AsyncRelayCommand<TaskDashboardItemViewModel>(OpenItemAsync, onError: ex => _notifications.ReportCrash("Open Task", ex));
        BreakIntoStepsCommand = new RelayCommand<TaskDashboardItemViewModel>(item =>
        {
            if (item is not null)
            {
                BreakIntoStepsRequested?.Invoke(this, item.Entry);
            }
        }, item => item is not null && Proposals.TaskStepsProposal.IsFor(item.Entry));
        SetFilterCommand = new RelayCommand<object>(p =>
        {
            if (p is TaskDashboardFilter f)
            {
                Filter = f;
            }
            else if (p is string s && Enum.TryParse(s, ignoreCase: true, out TaskDashboardFilter parsed))
            {
                Filter = parsed;
            }
        });
        RefreshCommand = new AsyncRelayCommand(() => RefreshAsync(), onError: ex => _notifications.ReportCrash("Refresh Tasks", ex));

        _board.PropertyChanged += OnBoardPropertyChanged;
    }

    /// <summary>Raised when an item is clicked: open this pad, then pan to and select this card.</summary>
    public event EventHandler<(Guid BoardId, Guid ItemId)>? OpenCardRequested;

    /// <summary>"Break into steps…" (O11) was picked on a task.</summary>
    public event EventHandler<TaskEntry>? BreakIntoStepsRequested;

    public ICommand BreakIntoStepsCommand { get; }
    public ICommand OpenItemCommand { get; }
    public ICommand SetFilterCommand { get; }
    public ICommand RefreshCommand { get; }

    /// <summary>"My week" (O10), set by its view model.</summary>
    public ICommand? MyWeekCommand { get; set; }

    public ObservableCollection<TaskDashboardPadViewModel> Pads { get; } = [];

    public TaskDashboardFilter Filter
    {
        get => _filter;
        set
        {
            if (SetProperty(ref _filter, value))
            {
                OnPropertyChanged(nameof(IsFilterAll));
                OnPropertyChanged(nameof(IsFilterOpen));
                OnPropertyChanged(nameof(IsFilterDone));
                RebuildGroups();
            }
        }
    }

    public bool IsFilterAll => _filter == TaskDashboardFilter.All;
    public bool IsFilterOpen => _filter == TaskDashboardFilter.Open;
    public bool IsFilterDone => _filter == TaskDashboardFilter.Done;

    public int TotalCount => _dashboard.TotalCount;
    public int DoneCount => _dashboard.DoneCount;
    public int OpenCount => _dashboard.OpenCount;
    public int PadCount => _dashboard.Pads.Count;

    public double CompletionPercent => TotalCount == 0 ? 0 : DoneCount * 100.0 / TotalCount;

    /// <summary>Text of the toolbar pill, for example "3 / 8 tasks".</summary>
    public string PillText => TotalCount == 0 ? "No tasks" : $"{DoneCount} / {TotalCount} tasks";

    public string PillTooltip => TotalCount == 0
        ? "Tasks dashboard: mark any card as a task (✓ Task) or add a Task List to track it here"
        : $"Tasks dashboard: {OpenCount} open, {DoneCount} done across {PadCount} pad(s). Click to open.";

    public string Subtitle => TotalCount == 0
        ? "No tasks yet"
        : $"{DoneCount} of {TotalCount} done · {OpenCount} open · {PadCount} pad(s)";

    public bool IsEmpty => Pads.Count == 0;

    public string EmptyText => TotalCount == 0
        ? "No tasks yet. Mark any card as a task with \"✓ Task\" on its toolbar, or add a Task List element: its rows show up here."
        : _filter == TaskDashboardFilter.Open
            ? "Everything is done. Nice work."
            : "Nothing finished yet.";

    public bool IsLoading
    {
        get => _isLoading;
        private set => SetProperty(ref _isLoading, value);
    }

    /// <summary>Reloads every pad's tasks from storage.</summary>
    public async Task RefreshAsync(CancellationToken ct = default)
    {
        IsLoading = true;
        try
        {
            // The shared task count reads storage once; the pill, this list and the pad badges all use it.
            TaskDashboard dashboard = _counts is not null ? await _counts.RefreshAsync(ct) : await _service.LoadAsync(ct);
            await _deliveryBus.RunOnUiAsync(() => Apply(dashboard), ct);
        }
        finally
        {
            IsLoading = false;
        }
    }

    /// <summary>Writes a tick/untick to the card in storage and refreshes the open pad if the card is on it.</summary>
    public async Task SetDoneAsync(TaskDashboardItemViewModel item, bool done)
    {
        try
        {
            CanvasItem? updated = await _service.SetDoneAsync(item.Entry, done);
            if (updated is null)
            {
                _notifications.Publish("Task Missing", "That card was deleted or changed. The list was refreshed.", ToastSeverity.Warning);
                await RefreshAsync();
                return;
            }

            if (_board.ActiveBoard?.Id == item.Entry.BoardId)
            {
                await _board.RefreshItemAsync(item.Entry.ItemId);
                _board.NotifyTaskStatsChanged();
            }

            await RefreshAsync();
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Could not update task on item {ItemId}.", item.Entry.ItemId);
            _notifications.ReportCrash("Update Task", ex);
        }
    }

    protected override void OnOpened() => _ = RefreshSafeAsync();

    private Task OpenItemAsync(TaskDashboardItemViewModel? item)
    {
        if (item is null)
        {
            return Task.CompletedTask;
        }

        Close();
        OpenCardRequested?.Invoke(this, (item.Entry.BoardId, item.Entry.ItemId));
        return Task.CompletedTask;
    }

    private void Apply(TaskDashboard dashboard)
    {
        _dashboard = dashboard;
        _allItems.Clear();
        foreach (PadTaskGroup pad in dashboard.Pads)
        {
            foreach (TaskEntry entry in pad.Tasks)
            {
                _allItems.Add(new TaskDashboardItemViewModel(this, entry));
            }
        }

        RebuildGroups();
        OnPropertyChanged(nameof(TotalCount));
        OnPropertyChanged(nameof(DoneCount));
        OnPropertyChanged(nameof(OpenCount));
        OnPropertyChanged(nameof(PadCount));
        OnPropertyChanged(nameof(CompletionPercent));
        OnPropertyChanged(nameof(PillText));
        OnPropertyChanged(nameof(PillTooltip));
        OnPropertyChanged(nameof(Subtitle));
    }

    private void RebuildGroups()
    {
        Pads.Clear();
        foreach (PadTaskGroup pad in _dashboard.Pads)
        {
            List<TaskDashboardItemViewModel> items = _allItems
                .Where(i => i.Entry.BoardId == pad.BoardId)
                .Where(i => _filter switch
                {
                    TaskDashboardFilter.Open => !i.Entry.IsDone,
                    TaskDashboardFilter.Done => i.Entry.IsDone,
                    _ => true
                })
                .ToList();
            if (items.Count > 0)
            {
                Pads.Add(new TaskDashboardPadViewModel(pad.BoardId, pad.BoardTitle, items, pad.TotalCount, pad.DoneCount));
            }
        }

        OnPropertyChanged(nameof(IsEmpty));
        OnPropertyChanged(nameof(EmptyText));
    }

    private void OnBoardPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        // Task counts change on the open pad (mark as task, tick, delete, pad switch): refresh the pill shortly after.
        if (e.PropertyName is nameof(BoardViewModel.TotalTasksCount) or nameof(BoardViewModel.ActiveBoard))
        {
            ScheduleRefresh();
        }
    }

    /// <summary>Debounced refresh so a burst of changes costs one query.</summary>
    public void ScheduleRefresh()
    {
        _refreshCts?.Cancel();
        _refreshCts?.Dispose();
        _refreshCts = new CancellationTokenSource();
        CancellationToken ct = _refreshCts.Token;
        _ = Task.Run(async () =>
        {
            try
            {
                await Task.Delay(350, ct).ConfigureAwait(false);
                await RefreshAsync(ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                // Superseded by a newer refresh.
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Background tasks dashboard refresh failed.");
            }
        }, ct);
    }

    private async Task RefreshSafeAsync()
    {
        try
        {
            await RefreshAsync();
        }
        catch (Exception ex)
        {
            _notifications.ReportCrash("Load Tasks", ex);
        }
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        _board.PropertyChanged -= OnBoardPropertyChanged;
        _refreshCts?.Cancel();
        _refreshCts?.Dispose();
    }
}
