using System.Collections.ObjectModel;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Input;
using Maswadda.App.Actions;
using Maswadda.App.Behaviors;
using Maswadda.App.Services;
using Maswadda.App.ViewModels;
using Maswadda.Application.Calendar;
using Maswadda.Application.Elements;
using Maswadda.Application.Ports;
using Maswadda.Domain.Entities;
using Maswadda.Domain.Enums;
using static Maswadda.App.Elements.ElementBehaviors;

namespace Maswadda.App.Elements;

/// <summary>The stages of a project in order, each with its tasks and days.</summary>
public sealed class PhasesElementDefinition : ElementDefinition
{
    public override CanvasItemType Type => CanvasItemType.Phases;
    public override string DisplayName => "Phases";
    public override IReadOnlyList<string> OtherNames =>
        ["phase", "stages", "stage", "milestones", "milestone", "roadmap", "project plan", "مراحل", "مرحلة", "مراحل المشروع"];
    public override string Description => "The stages of a project in a row, each with its tasks and dates, and the one you are in";
    public override string BadgeText => "PHASES";
    public override string BadgeColor => "#0F766E";
    public override string IconKey => "IconElementPhases";
    public override ElementCategory Category => ElementCategory.Lists;
    public override int SliderOrder => 60;
    public override Size DefaultSize => new(520, 280);
    public override string? ResourceDictionaryPath => "Elements/TextRows/PhasesElement.xaml";
    public override IPersistedElementCore? LoadCore(string? storedContent) => PhasesElementCore.Load(storedContent);
    protected override string? CreateInitialContent() => new PhasesElementCore().Save();
    protected override CanvasItemViewModel Create(CanvasItem model, ElementServices services) => new PhasesElementViewModel(this, model, services);
}

/// <summary>One phase as the card shows it.</summary>
public sealed class PhaseRowViewModel(Phase row) : TextRowViewModel(row)
{
    private string _count = string.Empty;
    private string _days = string.Empty;
    private double _progress;
    private bool _hasTasks;
    private bool _isDone;
    private bool _isCurrent;
    private bool _isShown;
    private bool _isLate;
    private bool _isLast;

    public Phase Phase => (Phase)Row;

    /// <summary>"3 of 5"; empty without tasks.</summary>
    public string Count { get => _count; internal set => Set(ref _count, value, nameof(Count), nameof(Name)); }

    /// <summary>"1 Dec – 10 Dec"; empty without days.</summary>
    public string Days { get => _days; internal set => Set(ref _days, value, nameof(Days), nameof(DaysToolTip)); }

    public string DaysToolTip => IsLate ? $"Late: it was to end on {Phase.End:D}" : "Change the dates";

    /// <summary>From 0 to 1.</summary>
    public double Progress { get => _progress; internal set => Set(ref _progress, value); }

    /// <summary>A phase without tasks has no bar and no count.</summary>
    public bool HasTasks { get => _hasTasks; internal set => Set(ref _hasTasks, value); }

    public bool IsDone { get => _isDone; internal set => Set(ref _isDone, value, nameof(IsDone), nameof(Name)); }

    /// <summary>The project is in it.</summary>
    public bool IsCurrent { get => _isCurrent; internal set => Set(ref _isCurrent, value, nameof(IsCurrent), nameof(Name)); }

    /// <summary>Its tasks are on the card.</summary>
    public bool IsShown { get => _isShown; internal set => Set(ref _isShown, value); }

    public bool IsLate { get => _isLate; internal set => Set(ref _isLate, value, nameof(IsLate), nameof(DaysToolTip), nameof(Name)); }

    public bool IsLast { get => _isLast; internal set => Set(ref _isLast, value); }

    /// <summary>For a screen reader.</summary>
    public string Name => string.Join(", ", new[] { "Phase", IsDone ? "finished" : IsCurrent ? "current" : "to come", Count, IsLate ? "late" : string.Empty }.Where(p => p.Length > 0));
}

/// <summary>One task of the phase that is shown.</summary>
public sealed class PhaseTaskRowViewModel(PhaseTask row) : TextRowViewModel(row)
{
    private bool _isDone = row.Done;
    private bool _hasBox;

    public bool IsDone { get => _isDone; internal set => Set(ref _isDone, value); }

    /// <summary>An empty line has nothing to tick.</summary>
    public bool HasBox { get => _hasBox; internal set => Set(ref _hasBox, value); }
}

/// <summary>
/// The Phases card. It shows the tasks of one phase at a time: the one the project is in, or the one the user last clicked or typed
/// in. Looking at another phase does not move the project.
/// </summary>
public sealed class PhasesElementViewModel : TextRowsElementViewModel<PhasesElementCore, PhasesData, Phase>
{
    private readonly CultureInfo _culture = CalendarText.ScreenCulture(CultureInfo.CurrentCulture);
    private IDateTimeProvider? _clock;
    private IDisposable? _live;
    private DateOnly _today;
    private PhaseRowViewModel? _chosen;
    private PhaseRowViewModel? _shown;
    private bool _isEndDay;
    private readonly Dictionary<string, object> _told = [];

    public PhasesElementViewModel(ElementDefinition definition, CanvasItem model, ElementServices services)
        : base(definition, model, services)
    {
        NextCommand = Go("Next Phase", core => core.GoNext());
        BackCommand = Go("Previous Phase", core => core.GoBack());
        RestartCommand = Go("Start Again", core => core.Restart());
        GoToCommand = RowCommand<PhaseRowViewModel>("Go to Phase", row =>
        {
            if (row is null || !Rows.Contains(row))
            {
                return false;
            }

            _chosen = null;
            ElementCore.GoTo(RowOf(row));
            return true;
        });
        ShowCommand = new RelayCommand<object>(row => Show(row as PhaseRowViewModel));
        ToggleTaskCommand = RowCommand<PhaseTaskRowViewModel>("Tick Task", Toggle);
        AddTaskCommand = RowCommand("Add Task", _ => _shown is not null && AddRowTo(_shown.Phase.Tasks, Tasks, CreateTask));
        SetViewCommand = RowCommand("Show Phases As", view =>
        {
            if (view is not PhasesView next || next == View)
            {
                return false;
            }

            ElementCore.View = next;
            return true;
        });
        OpenDatesCommand = new RelayCommand<PhaseRowViewModel>(OpenDates);
        CloseDatesCommand = new RelayCommand(CloseDates);
        ChooseDayCommand = new RelayCommand<object>(which =>
        {
            _isEndDay = which is "End";
            NotifyDates();
        });
        NoDayCommand = new RelayCommand(() => ChosenDay = null);
        PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(IsSelected) && !IsSelected)
            {
                CloseDates();
            }
        };
    }

    public ICommand NextCommand { get; }

    public ICommand BackCommand { get; }

    public ICommand RestartCommand { get; }

    /// <summary>The project is in this phase now (parameter: the phase).</summary>
    public ICommand GoToCommand { get; }

    /// <summary>Shows the tasks of a phase (parameter: the phase).</summary>
    public ICommand ShowCommand { get; }

    public ICommand ToggleTaskCommand { get; }

    /// <summary>"+ Add task": to the phase that is shown.</summary>
    public ICommand AddTaskCommand { get; }

    public ICommand SetViewCommand { get; }

    /// <summary>The tasks of the phase that is shown, with an empty line when there are none.</summary>
    public ObservableCollection<TextRowViewModel> Tasks { get; } = [];

    /// <summary>The list view: the phases, with <see cref="Tasks"/> under the one that is shown.</summary>
    public ObservableCollection<TextRowViewModel> Lines { get; } = [];

    public PhasesView View => ElementCore.View;

    /// <summary>A new card is one empty name and nothing else.</summary>
    public bool HasPhases => ElementCore.Filled.Count > 0;

    public bool HasShown => _shown is not null && HasPhases;

    public bool IsFinished => ElementCore.IsFinished;

    public bool CanGoNext => ElementCore.CanGoNext;

    /// <summary>All tasks of this phase are done, so the way on is offered and not only there under the mouse.</summary>
    public bool IsReady => ElementCore.IsReadyToGoOn;

    public string NextLabel => CanGoNext && ElementCore.Current == ElementCore.Filled[^1] ? "Finish" : "Next phase";

    public double Overall => ElementCore.Overall;

    /// <summary>Rounded down: 100% is only shown when everything is done.</summary>
    public string OverallText => $"{(int)Math.Floor((ElementCore.Overall * 100) + 1e-9)}%";

    public string OverallToolTip
    {
        get
        {
            IReadOnlyList<Phase> all = ElementCore.Filled;
            int tasks = all.Sum(p => p.Tasks.Count);
            string phases = $"{all.Count(ElementCore.IsDone)} of {Counted(all.Count, "phase", "phases")} finished";
            return tasks == 0 ? phases : $"{phases}, {all.Sum(p => p.Tasks.DoneCount)} of {Counted(tasks, "task", "tasks")} done";
        }
    }

    public override string RowNoun => "phase";

    public override string RowHint => HasPhases ? "Name this phase" : "Name the first phase, such as Plan";

    /// <summary>The faint words in an empty task.</summary>
    public string TaskHint => "Add a task";

    /// <summary>Phases have no second line.</summary>
    public override string NoteHint => string.Empty;

    /// <summary>Clear takes the phases and leaves the view.</summary>
    protected override string? EmptyContent => new PhasesElementCore(View).Save();

    /// <summary>A change of the view alone is nothing that can be cleared.</summary>
    protected override bool HasOwnContent => HasPhases;

    private IDateTimeProvider Clock => _clock ??= GetAppService<IDateTimeProvider>() ?? ElementAppServicesRegistration.SystemClock;

    protected override void LoadElementData()
    {
        _live ??= GetAppService<ScheduledAlertService>()?.SubscribeLive(RefreshDay, LiveTickRate.Minute);
        base.LoadElementData();
    }

    protected override void OnDisposing()
    {
        _live?.Dispose();
        base.OnDisposing();
    }

    /// <summary>At midnight a phase can become late.</summary>
    public void RefreshDay()
    {
        if (Today() != _today)
        {
            OnRowsChanged();
        }
    }

    protected override void ContributeActions(ActionList actions, ElementActionContext context)
    {
        base.ContributeActions(actions, context);
        const ActionPlacement Places = ActionPlacement.ContextMenu | ActionPlacement.CommandPalette;
        if (IsFinished)
        {
            actions.Add("phases.restart", "Start Again", RestartCommand, ActionGroups.Element, 0, Places, toolTip: "Back to the first phase; the ticks stay");
        }
        else if (HasPhases)
        {
            actions.Add("phases.next", NextLabel == "Finish" ? "Finish" : "Next Phase", NextCommand, ActionGroups.Element, 0, Places, toolTip: "This phase is finished");
        }

        if (ElementCore.CanGoBack)
        {
            actions.Add("phases.back", "Previous Phase", BackCommand, ActionGroups.Element, 1, Places, toolTip: "Back to the phase before");
        }

        actions.Add(new ActionDescriptor("phases.view", "Show Phases As")
        {
            Group = ActionGroups.Element, Order = 2, Placement = Places,
            Children =
            [
                ViewChoice(PhasesView.Auto, "Automatic", "A row on a wide card, a list on a narrow one"),
                ViewChoice(PhasesView.Row, "Row", "The phases beside each other"),
                ViewChoice(PhasesView.List, "List", "The phases below each other")
            ]
        });
    }

    private ActionDescriptor ViewChoice(PhasesView view, string label, string toolTip) =>
        new($"phases.view.{view}".ToLowerInvariant(), label, SetViewCommand, view) { IsChecked = view == View, ToolTip = toolTip };

    // ------------------------------------------------------------------ rows

    protected override TextRowViewModel CreateRow(Phase row) => new PhaseRowViewModel(row);

    private static TextRowViewModel CreateTask(PhaseTask task) => new PhaseTaskRowViewModel(task);

    protected override void OnFocusRow(TextRowViewModel row)
    {
        if (row is PhaseRowViewModel phase)
        {
            Show(phase);
        }
    }

    private void Show(PhaseRowViewModel? phase)
    {
        if (phase is not null && phase != _shown && Rows.Contains(phase))
        {
            _chosen = phase;
            OnRowsChanged();
        }
    }

    protected override void OnRowsChanged()
    {
        _today = Today();
        PhaseRowViewModel? current = null;
        for (int i = 0; i < Rows.Count; i++)
        {
            var row = (PhaseRowViewModel)Rows[i];
            Phase phase = row.Phase;
            row.IsCurrent = phase == ElementCore.Current;
            row.IsDone = !phase.IsBlank && ElementCore.IsDone(phase);
            row.IsLate = ElementCore.IsLate(phase, _today);
            row.IsLast = i == Rows.Count - 1;
            row.HasTasks = phase.Tasks.HasTasks;
            row.Progress = ElementCore.Progress(phase);
            row.Count = row.HasTasks ? $"{phase.Tasks.DoneCount} of {phase.Tasks.Count}" : string.Empty;
            row.Days = DaysOf(phase);
            current = row.IsCurrent ? row : current;
        }

        _chosen = _chosen is not null && Rows.Contains(_chosen) ? _chosen : null;
        ShowTasks(_chosen ?? current);
        if (DatesOf is not null)
        {
            DatesOf = Rows.Contains(DatesOf) ? DatesOf : null;
            NotifyDates();
        }

        Tell(nameof(View), View);
        Tell(nameof(HasPhases), HasPhases);
        Tell(nameof(HasShown), HasShown);
        Tell(nameof(RowHint), RowHint);
        Tell(nameof(IsFinished), IsFinished);
        Tell(nameof(CanGoNext), CanGoNext);
        Tell(nameof(IsReady), IsReady);
        Tell(nameof(NextLabel), NextLabel);
        Tell(nameof(Overall), Overall);
        Tell(nameof(OverallText), OverallText);
        Tell(nameof(OverallToolTip), OverallToolTip);
    }

    /// <summary>Tells the view only what changed: this runs for every key that is typed.</summary>
    private void Tell(string name, object value)
    {
        if (!_told.TryGetValue(name, out object? before) || !before.Equals(value))
        {
            _told[name] = value;
            OnPropertyChanged(name);
        }
    }

    private void ShowTasks(PhaseRowViewModel? shown)
    {
        if (shown != _shown)
        {
            _shown = shown;
            Tasks.Clear();
            RowToShow = shown;
        }

        foreach (PhaseRowViewModel row in Rows.Cast<PhaseRowViewModel>())
        {
            row.IsShown = row == shown;
        }

        Follow(Tasks, shown is null ? [] : shown.Phase.Tasks.Rows, CreateTask);
        foreach (PhaseTaskRowViewModel task in Tasks.Cast<PhaseTaskRowViewModel>())
        {
            task.IsDone = ((PhaseTask)task.Row).Done;
            task.HasBox = !task.IsBlank;
        }

        ShowLines([.. Rows.SelectMany(r => r == shown && HasPhases ? Tasks.Prepend(r) : [r])]);
    }

    /// <summary>Changes only what differs, so a line that stays keeps its cursor.</summary>
    private void ShowLines(IReadOnlyList<TextRowViewModel> lines)
    {
        var kept = new HashSet<TextRowViewModel>(lines);
        for (int i = Lines.Count - 1; i >= 0; i--)
        {
            if (!kept.Contains(Lines[i]))
            {
                Lines.RemoveAt(i);
            }
        }

        var there = new HashSet<TextRowViewModel>(Lines);
        for (int i = 0; i < lines.Count; i++)
        {
            if (i < Lines.Count && Lines[i] == lines[i])
            {
                continue;
            }

            if (there.Contains(lines[i]))
            {
                Lines.Move(Lines.IndexOf(lines[i]), i);
            }
            else
            {
                Lines.Insert(i, lines[i]);
            }
        }
    }

    private bool Toggle(PhaseTaskRowViewModel? task)
    {
        if (task is null || task.IsBlank || !Tasks.Contains(task))
        {
            return false;
        }

        var row = (PhaseTask)task.Row;
        row.Done = !row.Done;
        return true;
    }

    // ------------------------------------------------------------------ keyboard, menu, dragging

    protected override RowEdit? EditRow(RowKeyAction action, object row, int caret)
    {
        if (row is PhaseTaskRowViewModel && _shown is not null)
        {
            return EditRowOf(_shown.Phase.Tasks, Tasks, action, row, caret, arrows: true)
                ?? (action == RowKeyAction.FocusAbove || (action == RowKeyAction.RemoveEmptyRow && ((PhaseTaskRowViewModel)row).IsBlank)
                    ? new RowEdit(_shown, int.MaxValue, Task.CompletedTask) : null);
        }

        // Below the name of the phase that is shown are its tasks.
        if (action == RowKeyAction.FocusBelow && row == _shown && HasPhases && Tasks.Count > 0)
        {
            return new RowEdit(Tasks[0], caret, Task.CompletedTask);
        }

        return base.EditRow(action, row, caret);
    }

    /// <summary>Ctrl+Enter ticks a task, and goes from the name of a phase to a new task in it.</summary>
    protected override RowEdit? MainKey(TextRowViewModel row)
    {
        if (row is PhaseTaskRowViewModel task)
        {
            return Toggle(task) ? new RowEdit(null, 0, SaveRowsAsync()) : null;
        }

        if (row is not PhaseRowViewModel phase || phase.IsBlank)
        {
            return null;
        }

        Show(phase);
        phase.Phase.Tasks.AddLast();
        Task saved = SaveRowsAsync();
        return new RowEdit(Tasks[^1], int.MaxValue, saved);
    }

    protected override RowEdit? PasteInto(object row, int start, int length, string text)
    {
        bool isTask = row is PhaseTaskRowViewModel;
        if (isTask && _shown is null)
        {
            return null;
        }

        RowEdit? pasted = isTask ? PasteIntoRowOf(_shown!.Phase.Tasks, Tasks, row, start, length, text) : base.PasteInto(row, start, length, text);
        if (pasted is not null && (isTask ? _shown!.Phase.Tasks.IsFull : ElementCore.IsFull))
        {
            Notifications.Publish("The list is full", isTask ? $"A phase holds {PhaseTasks.Max} tasks. Lines after them were left out." : $"A Phases card holds {PhasesElementCore.Max} phases. Lines after them were left out.",
                ToastSeverity.Warning, NotificationCategory.Feature);
        }

        return pasted;
    }

    protected override IEnumerable<ActionDescriptor> OwnRowActions(TextRowViewModel row) => [];

    protected override IReadOnlyList<ActionDescriptor> RowMenu(object row) => row switch
    {
        PhaseTaskRowViewModel task =>
        [
            new ActionDescriptor("phase.task.done", "Done", ToggleTaskCommand, task) { IsChecked = task.IsDone, IsEnabled = !task.IsBlank },
            new ActionDescriptor("phase.task.remove", "Remove this task", RemoveRowCommand, task)
        ],
        PhaseRowViewModel phase =>
        [
            new ActionDescriptor("phase.goTo", "Go to this phase", GoToCommand, phase) { IsEnabled = !phase.IsCurrent && !phase.IsBlank, ToolTip = "The project is in this phase now" },
            new ActionDescriptor("phase.dates", "Dates…", OpenDatesCommand, phase) { ToolTip = "Its first and last day" },
            new ActionDescriptor("phase.remove", "Remove this phase", RemoveRowCommand, phase) { ToolTip = "Its tasks go with it; Ctrl+Z brings them back" }
        ],
        _ => []
    };

    protected override bool Remove(TextRowViewModel? row) =>
        row is PhaseTaskRowViewModel task ? _shown is not null && Tasks.Contains(task) && _shown.Phase.Tasks.Remove((PhaseTask)task.Row) is not null : base.Remove(row);

    /// <summary>A task goes to another place in its phase, or onto another phase.</summary>
    protected override bool CanDrop(DropRequest request) => request?.Payload is PhaseTaskRowViewModel task
        ? CanDropIn(Tasks, request) || (Tasks.Contains(task) && request.Target is PhaseRowViewModel to && to != _shown && Rows.Contains(to))
        : request is not null && base.CanDrop(request);

    protected override bool Drop(DropRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (request.Payload is not PhaseTaskRowViewModel task || _shown is null)
        {
            return base.Drop(request);
        }

        return request.Target is PhaseRowViewModel to
            ? PhasesElementCore.MoveTask(_shown.Phase, (PhaseTask)task.Row, to.Phase)
            : DropIn(_shown.Phase.Tasks, Tasks, request);
    }

    // ------------------------------------------------------------------ days

    /// <summary>The phase whose days are being chosen; the calendar is then on the card in place of the phases.</summary>
    public PhaseRowViewModel? DatesOf { get; private set; }

    public bool IsChoosingDates => DatesOf is not null;

    public ICommand OpenDatesCommand { get; }

    public ICommand CloseDatesCommand { get; }

    /// <summary>Parameter: "Start" or "End".</summary>
    public ICommand ChooseDayCommand { get; }

    public ICommand NoDayCommand { get; }

    public bool IsStartDay => !_isEndDay;

    public bool IsEndDay => _isEndDay;

    public string StartText => $"Start: {DayText(DatesOf?.Phase.Start)}";

    public string EndText => $"End: {DayText(DatesOf?.Phase.End)}";

    /// <summary>The day in the calendar: the first or the last day of the phase. A day has no time zone.</summary>
    public DateTime? ChosenDay
    {
        get => (_isEndDay ? DatesOf?.Phase.End : DatesOf?.Phase.Start)?.ToDateTime(TimeOnly.MinValue);
        set
        {
            if (DatesOf is not { } row || value?.Date == ChosenDay)
            {
                return;
            }

            DateOnly? day = value is { } date ? DateOnly.FromDateTime(date) : null;
            if (_isEndDay)
            {
                row.Phase.SetEnd(day);
            }
            else
            {
                row.Phase.SetStart(day);
                _isEndDay = day is not null && row.Phase.End is null; // the last day is chosen next
            }

            _ = SaveDayAsync();
        }
    }

    /// <summary>The month the calendar opens at.</summary>
    public DateTime CalendarMonth => ChosenDay ?? (DatesOf?.Phase.Start ?? DatesOf?.Phase.End ?? _today).ToDateTime(TimeOnly.MinValue);

    private async Task SaveDayAsync()
    {
        try
        {
            await SaveRowsAsync();
        }
        catch (Exception ex)
        {
            Notifications.ReportCrash("Dates of a Phase", ex);
        }
    }

    private void OpenDates(PhaseRowViewModel? phase)
    {
        if (phase is null || !Rows.Contains(phase))
        {
            return;
        }

        DatesOf = phase;
        _isEndDay = false;
        Show(phase);
        NotifyDates();
    }

    private void CloseDates()
    {
        if (DatesOf is not null)
        {
            DatesOf = null;
            NotifyDates();
        }
    }

    private void NotifyDates() =>
        Notify(nameof(DatesOf), nameof(IsChoosingDates), nameof(IsStartDay), nameof(IsEndDay), nameof(StartText), nameof(EndText), nameof(CalendarMonth), nameof(ChosenDay));

    private DateOnly Today() => DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(Clock.UtcNow, TimeZoneInfo.Local).DateTime);

    /// <summary>The year is only said when the day is more than half a year away.</summary>
    private string DayText(DateOnly? day) => day is { } at ? at.ToString(Math.Abs(at.DayNumber - _today.DayNumber) < 183 ? "d MMM" : "d MMM yyyy", _culture) : "none";

    private string DaysOf(Phase phase) => (phase.Start, phase.End) switch
    {
        ({ } start, { } end) => start == end ? DayText(end) : $"{DayText(start)} – {DayText(end)}",
        ({ } start, null) => $"from {DayText(start)}",
        (null, { } end) => $"until {DayText(end)}",
        _ => string.Empty
    };

    private ICommand Go(string operation, Action<PhasesElementCore> move) => RowCommand(operation, _ =>
    {
        _chosen = null;
        move(ElementCore);
        return true;
    });
}

/// <summary>Whether the phases stand in a row: from the chosen view, or by the width of the card.</summary>
public sealed class PhasesInARowConverter : IMultiValueConverter
{
    /// <summary>From this width on, three phases fit beside each other.</summary>
    public const double RowWidth = 340;

    public static PhasesInARowConverter Instance { get; } = new();

    /// <summary>Null while the card has no width yet.</summary>
    public object? Convert(object[] values, Type targetType, object? parameter, CultureInfo culture) => values switch
    {
        [PhasesView.Auto, double width] => width > 0 ? width >= RowWidth : null,
        [PhasesView view, _] => view == PhasesView.Row,
        _ => null
    };

    public object[] ConvertBack(object value, Type[] targetTypes, object? parameter, CultureInfo culture) => throw new NotSupportedException();
}

/// <summary>A calendar that gives the mouse back after a click on a day, so the next click works at once.</summary>
public sealed class CardCalendar : System.Windows.Controls.Calendar
{
    protected override void OnGotMouseCapture(MouseEventArgs e)
    {
        base.OnGotMouseCapture(e);
        if (e.OriginalSource is CalendarDayButton or CalendarButton or CalendarItem)
        {
            ((UIElement)e.OriginalSource).ReleaseMouseCapture();
        }
    }
}
