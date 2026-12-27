using System.Windows;
using System.Windows.Input;
using Maswadda.App.Actions;
using Maswadda.App.ViewModels;
using Maswadda.Application.Elements;
using Maswadda.Domain.Entities;
using Maswadda.Domain.Enums;

namespace Maswadda.App.Elements;

/// <summary>Steps in order, as a process or as a stepper.</summary>
public sealed class StepsElementDefinition : ElementDefinition
{
    private static readonly string[] ProcessNames = ["process", "workflow", "procedure", "flow", "عملية", "إجراء", "سير العمل"];
    private static readonly string[] StepperNames = ["stepper", "wizard", "progress steps", "معالج", "مراحل", "تقدم الخطوات"];

    /// <summary>The same element for somebody who looks for a mode of it: its cards start in that mode. The registry lists neither.</summary>
    public static readonly StepsElementDefinition Process = new() { _mode = StepsMode.Process };

    public static readonly StepsElementDefinition Stepper = new() { _mode = StepsMode.Stepper };

    private StepsMode? _mode;

    public override CanvasItemType Type => CanvasItemType.Steps;
    public override string DisplayName => _mode?.ToString() ?? "Steps";
    public override IReadOnlyList<string> OtherNames => ["step", .. ProcessNames, .. StepperNames, "خطوات", "خطوة"];
    public override string Description => _mode switch
    {
        StepsMode.Process => "How something is done: connected boxes, each a step with a short note",
        StepsMode.Stepper => "Numbered steps with the one you are at, and Back and Next",
        _ => "Steps in order, as a process of connected boxes or as a stepper with Back and Next"
    };
    public override string BadgeText => "STEPS";
    public override string BadgeColor => "#0E7490";
    public override string IconKey => "IconElementSteps";
    public override ElementCategory Category => ElementCategory.Lists;
    public override int SliderOrder => 50;
    public override Size DefaultSize => new(420, 230);
    public override string? ResourceDictionaryPath => "Elements/TextRows/StepsElement.xaml";

    public override ElementDefinition SearchedAs(string word) =>
        word.Length < 3 ? this : Starts(ProcessNames, word) ? Process : Starts(StepperNames, word) && !"steps".StartsWith(word, StringComparison.OrdinalIgnoreCase) ? Stepper : this;

    public override IPersistedElementCore? LoadCore(string? storedText) => StepsElementCore.Load(storedText);

    protected override string? CreateInitialContent() => new StepsElementCore(_mode ?? StepsMode.Process).Save();

    protected override CanvasItemViewModel Create(CanvasItem model, ElementServices services) => new StepsElementViewModel(this, model, services);

    private static bool Starts(string[] names, string word) => names.Any(n => n.StartsWith(word, StringComparison.OrdinalIgnoreCase));
}

public sealed class StepRowViewModel(Step row) : TextRowViewModel(row)
{
    private int _number;
    private bool _isDone;
    private bool _isCurrent;
    private bool _isShown;
    private bool _isLast;

    public int Number { get => _number; internal set => Set(ref _number, value, nameof(Number), nameof(Mark), nameof(IsFirst), nameof(Name)); }

    /// <summary>In the circle: the number, or a tick when it is done.</summary>
    public string Mark => IsDone ? "✓" : $"{Number}";

    public bool IsFirst => Number == 1;

    public bool IsLast { get => _isLast; internal set => Set(ref _isLast, value); }

    public bool IsDone { get => _isDone; internal set => Set(ref _isDone, value, nameof(IsDone), nameof(Mark), nameof(Name)); }

    public bool IsCurrent { get => _isCurrent; internal set => Set(ref _isCurrent, value, nameof(IsCurrent), nameof(Name)); }

    /// <summary>Its text is under the circles.</summary>
    public bool IsShown { get => _isShown; internal set => Set(ref _isShown, value); }

    /// <summary>For a screen reader and the tooltip.</summary>
    public string Name => $"Step {Number}{(string.IsNullOrWhiteSpace(Text) ? string.Empty : $": {Text}")} ({(IsDone ? "done" : IsCurrent ? "current" : "next")})";

    internal void NotifyName() => OnPropertyChanged(nameof(Name));
}

public sealed class StepsElementViewModel : TextRowsElementViewModel<StepsElementCore, StepsData, Step>
{
    private StepRowViewModel? _typedIn;
    private StepsMode? _shownMode;

    public StepsElementViewModel(ElementDefinition definition, CanvasItem model, ElementServices services)
        : base(definition, model, services)
    {
        NextCommand = Go("Next Step", core => core.GoNext());
        BackCommand = Go("Previous Step", core => core.GoBack());
        RestartCommand = Go("Start Again", core => core.Restart());
        GoToCommand = RowCommand<StepRowViewModel>("Go to Step", row =>
        {
            if (row is null)
            {
                return false;
            }

            _typedIn = null;
            ElementCore.GoTo(RowOf(row));
            return true;
        });
        SetModeCommand = RowCommand("Switch Steps", mode =>
        {
            if (mode is not StepsMode next || next == Mode)
            {
                return false;
            }

            _typedIn = null;
            ElementCore.Mode = next;
            return true;
        });
    }

    public ICommand NextCommand { get; }

    public ICommand BackCommand { get; }

    public ICommand RestartCommand { get; }

    /// <summary>A click on a circle (parameter: the step).</summary>
    public ICommand GoToCommand { get; }

    public ICommand SetModeCommand { get; }

    public StepsMode Mode => ElementCore.Mode;

    public bool IsFinished => ElementCore.IsFinished;

    public bool CanGoNext => ElementCore.CanGoNext;

    public bool CanGoBack => ElementCore.CanGoBack;

    public string NextLabel => CanGoNext && ElementCore.Current == ElementCore.Filled[^1] ? "Finish" : "Next";

    /// <summary>
    /// The step whose text is under the circles, as a list of one, or none when all are done. It is the current step, or a step that
    /// was just added: writing the steps down does not move the place.
    /// </summary>
    public IReadOnlyList<StepRowViewModel> Shown { get; private set; } = [];

    /// <summary>Steps are one type of card with two modes, so the switch is this card's own.</summary>
    public override bool CanSwitchMode => true;

    public override IReadOnlyList<ActionDescriptor> ModeActions => [.. new[] { StepsElementDefinition.Process, StepsElementDefinition.Stepper }.Zip(Enum.GetValues<StepsMode>(), (d, mode) =>
        new ActionDescriptor($"card.mode.{mode}", d.DisplayName, SetModeCommand, mode) { IsChecked = mode == Mode, ToolTip = d.Description })];

    public override string RowNoun => "step";

    public override string RowHint => "What happens in this step?";

    public override string NoteHint => "Note";

    /// <summary>Clear takes the steps and leaves the mode.</summary>
    protected override string? EmptyContent => new StepsElementCore(Mode).Save();

    /// <summary>A change of the place or the mode alone is nothing that can be cleared.</summary>
    protected override bool HasOwnContent => ElementCore.Filled.Count > 0;

    protected override bool MovesWithArrows => Mode == StepsMode.Process;

    protected override TextRowViewModel CreateRow(Step row) => new StepRowViewModel(row);

    protected override void OnFocusRow(TextRowViewModel row)
    {
        _typedIn = (StepRowViewModel)row;
        ShowSteps();
    }

    protected override void OnRowsChanged()
    {
        if (_typedIn is not null && !Rows.Contains(_typedIn))
        {
            _typedIn = null;
        }

        bool isDone = true;
        for (int i = 0; i < Rows.Count; i++)
        {
            var row = (StepRowViewModel)Rows[i];
            row.IsCurrent = ReferenceEquals(row.Row, ElementCore.Current);
            isDone &= !row.IsCurrent;
            row.IsDone = isDone;
            row.Number = i + 1;
            row.IsLast = i == Rows.Count - 1;
            row.NotifyName();
        }

        ShowSteps();
        if (Mode != _shownMode)
        {
            _shownMode = Mode;
            RowToShow = Mode == StepsMode.Stepper ? Shown.FirstOrDefault() : null; // a process opens at its start
            Notify(nameof(Mode), nameof(ModeActions));
        }

        Notify(nameof(IsFinished), nameof(CanGoNext), nameof(CanGoBack), nameof(NextLabel));
    }

    private void ShowSteps()
    {
        StepRowViewModel? shown = _typedIn ?? Rows.Cast<StepRowViewModel>().FirstOrDefault(r => r.IsCurrent);
        foreach (StepRowViewModel row in Rows.Cast<StepRowViewModel>())
        {
            row.IsShown = row == shown;
        }

        if (Shown.FirstOrDefault() != shown)
        {
            Shown = shown is null ? [] : [shown];
            Notify(nameof(Shown));
            if (Mode == StepsMode.Stepper)
            {
                RowToShow = shown;
            }
        }
    }

    protected override RowEdit? MainKey(TextRowViewModel row)
    {
        AddNoteCommand.Execute(row);
        return new RowEdit(null, 0, Task.CompletedTask);
    }

    protected override IEnumerable<ActionDescriptor> OwnRowActions(TextRowViewModel row) =>
        Mode == StepsMode.Stepper && !((StepRowViewModel)row).IsCurrent ? [new ActionDescriptor("steps.goTo", "Go to this step", GoToCommand, row)] : [];

    private ICommand Go(string operation, Action<StepsElementCore> move) => RowCommand(operation, _ =>
    {
        _typedIn = null;
        move(ElementCore);
        return true;
    });
}
