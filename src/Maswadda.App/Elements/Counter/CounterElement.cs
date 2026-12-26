using System.Windows;
using System.Windows.Input;
using Maswadda.App.Actions;
using Maswadda.App.ViewModels;
using Maswadda.Application.Elements;
using Maswadda.Application.Ports;
using Maswadda.Domain.Entities;
using Maswadda.Domain.Enums;

namespace Maswadda.App.Elements;

/// <summary>Tally counter or progress tracker: − / + (buttons and keyboard), step, target, unit and a completion state.</summary>
public sealed class CounterElementDefinition : ElementDefinition
{
    public override CanvasItemType Type => CanvasItemType.Counter;
    public override string DisplayName => "Counter";
    public override IReadOnlyList<string> OtherNames => ["tally", "number", "progress", "goal", "عداد", "رقم"];
    public override string Description => "Tally counter or progress toward a target: − / + buttons or keys (+ − ↑ ↓), step, unit, progress bar";
    public override string BadgeText => "COUNT";
    public override string BadgeColor => "#059669";
    public override string IconKey => "IconElementCounter";
    public override ElementCategory Category => ElementCategory.Tools;
    public override int SliderOrder => 10;
    public override Size DefaultSize => new(240, 190);
    public override ElementCapabilities Capabilities => ElementCapabilities.TextFormatting;
    public override string? ResourceDictionaryPath => "Elements/Counter/CounterElement.xaml";

    public override IPersistedElementCore? LoadCore(string? storedText) => CounterElementCore.Load(storedText);

    protected override string? CreateInitialContent() => new CounterElementCore().Save();

    protected override CanvasItemViewModel Create(CanvasItem model, ElementServices services) =>
        new CounterElementViewModel(this, model, services);
}

/// <summary>Counter view model.</summary>
public sealed class CounterElementViewModel : CoreElementViewModel<CounterElementCore>
{
    private string _stepText = "1";
    private string _targetText = "100";
    private string _unitText = string.Empty;
    private string _resetValueText = "0";
    private bool _showSettings;

    public CounterElementViewModel(ElementDefinition definition, CanvasItem model, ElementServices services)
        : base(definition, model, services)
    {
        IncrementCommand = new AsyncRelayCommand(() => StepAsync(+1), onError: ex => Notifications.ReportCrash("Counter +", ex), allowReentrancy: true);
        DecrementCommand = new AsyncRelayCommand(() => StepAsync(-1), onError: ex => Notifications.ReportCrash("Counter −", ex), allowReentrancy: true);
        ResetCommand = CoreCommand(core => core.Reset(), "Reset Counter");
        SetModeCommand = new AsyncRelayCommand<string>(
            mode => ApplyAsync(core => core.Mode = string.Equals(mode, "Progress", StringComparison.OrdinalIgnoreCase) ? CounterMode.Progress : CounterMode.Counter),
            onError: ex => Notifications.ReportCrash("Counter Mode", ex));
        CommitSettingsCommand = new AsyncRelayCommand(CommitSettingsAsync, onError: ex => Notifications.ReportCrash("Counter Settings", ex), allowReentrancy: true);
        ToggleSettingsCommand = new RelayCommand(() => ShowSettings = !ShowSettings, onError: ex => Notifications.ReportCrash("Counter Settings", ex));
    }

    /// <summary>Adds one step (+, ↑ or → once the − / value / + area has focus).</summary>
    public ICommand IncrementCommand { get; }

    /// <summary>Subtracts one step (−, ↓ or ←).</summary>
    public ICommand DecrementCommand { get; }

    /// <summary>Back to the reset value (0 for progress).</summary>
    public ICommand ResetCommand { get; }

    /// <summary>Parameter "Counter" or "Progress".</summary>
    public ICommand SetModeCommand { get; }

    /// <summary>Applies the step / target / unit / reset boxes (their LostFocus and Enter).</summary>
    public ICommand CommitSettingsCommand { get; }

    public ICommand ToggleSettingsCommand { get; }

    public bool IsProgress => ElementCore.Mode == CounterMode.Progress;

    public bool IsCounter => ElementCore.Mode == CounterMode.Counter;

    public string ValueText => ElementCore.ValueText;

    public string? Unit => ElementCore.Unit;

    public bool HasUnit => ElementCore.Unit is not null;

    /// <summary>Counter mode shows the unit under the value (progress mode puts it in "of 100 km").</summary>
    public bool ShowUnitBelowValue => IsCounter && HasUnit;

    /// <summary>"12 / 100 (12%)" or "42 cups".</summary>
    public string DisplayText => ElementCore.DisplayText;

    public double Percent => ElementCore.Percent;

    public string PercentText => $"{InvariantNumber.Format(ElementCore.Percent, 0)}%";

    public string TargetLabel => $"of {InvariantNumber.Format(ElementCore.Target)}{(ElementCore.Unit is null ? string.Empty : " " + ElementCore.Unit)}";

    public bool IsComplete => ElementCore.IsComplete;

    public string KeyboardHint => "After clicking − / value / +, the keys + ↑ → add, − ↓ ← subtract and 0 resets";

    public bool ShowSettings
    {
        get => _showSettings;
        set => SetProperty(ref _showSettings, value);
    }

    public string StepText
    {
        get => _stepText;
        set => SetProperty(ref _stepText, value ?? string.Empty);
    }

    public string TargetText
    {
        get => _targetText;
        set => SetProperty(ref _targetText, value ?? string.Empty);
    }

    public string UnitText
    {
        get => _unitText;
        set => SetProperty(ref _unitText, value ?? string.Empty);
    }

    public string ResetValueText
    {
        get => _resetValueText;
        set => SetProperty(ref _resetValueText, value ?? string.Empty);
    }

    public string IncrementToolTip => $"Add {InvariantNumber.Format(ElementCore.Step)} (+ or ↑)";

    public string DecrementToolTip => $"Subtract {InvariantNumber.Format(ElementCore.Step)} (− or ↓)";

    protected override void OnCoreReloaded()
    {
        CounterElementCore core = ElementCore;
        StepText = InvariantNumber.Format(core.Step);
        TargetText = InvariantNumber.Format(core.Target);
        UnitText = core.Unit ?? string.Empty;
        ResetValueText = InvariantNumber.Format(core.ResetValue);
        NotifyValue();
        Notify(nameof(IsProgress), nameof(IsCounter), nameof(Unit), nameof(HasUnit), nameof(ShowUnitBelowValue), nameof(TargetLabel), nameof(IncrementToolTip), nameof(DecrementToolTip));
    }

    protected override string ContentName => "its count, step, target and unit";

    protected override void ContributeActions(ActionList actions, ElementActionContext context)
    {
        base.ContributeActions(actions, context);
        const ActionPlacement Menus = ActionPlacement.Popover | ActionPlacement.ContextMenu | ActionPlacement.CommandPalette;
        actions.Add(new ActionDescriptor("counter.increment", "Add One Step", IncrementCommand) { Group = ActionGroups.Element, Order = 0, Placement = Menus, IconKey = "IconPlus", Shortcut = "+" });
        actions.Add(new ActionDescriptor("counter.decrement", "Subtract One Step", DecrementCommand) { Group = ActionGroups.Element, Order = 10, Placement = Menus, IconKey = "IconMinus", Shortcut = "−" });
        actions.Add(new ActionDescriptor("counter.reset", "Reset", ResetCommand) { Group = ActionGroups.Element, Order = 20, Placement = Menus, Shortcut = "0" });
        actions.Add(new ActionDescriptor("counter.mode", "Mode")
        {
            Group = ActionGroups.Element, Order = 30, Placement = Menus,
            Children =
            [
                Child("counter.mode.counter", "Counter", SetModeCommand, "Counter", IsCounter),
                Child("counter.mode.progress", "Progress toward a Target", SetModeCommand, "Progress", IsProgress)
            ]
        });
    }

    private async Task StepAsync(int direction)
    {
        bool wasComplete = ElementCore.IsComplete;
        if (direction > 0)
        {
            ElementCore.Increment();
        }
        else
        {
            ElementCore.Decrement();
        }

        NotifyValue();
        await PersistAsync();
        if (!wasComplete && ElementCore.IsComplete)
        {
            Notifications.Publish(Title, $"Target reached: {ElementCore.DisplayText}", ToastSeverity.Success, NotificationCategory.Feature);
        }
    }

    private Task CommitSettingsAsync() => ApplyAsync(core =>
    {
        if (InvariantNumber.TryParse(_stepText, out decimal step))
        {
            core.Step = step;
        }

        if (InvariantNumber.TryParse(_targetText, out decimal target))
        {
            core.Target = target;
        }

        if (InvariantNumber.TryParse(_resetValueText, out decimal reset))
        {
            core.ResetValue = reset;
        }

        core.Unit = _unitText;
    });

    private void NotifyValue() =>
        Notify(nameof(ValueText), nameof(DisplayText), nameof(Percent), nameof(PercentText), nameof(IsComplete));
}
