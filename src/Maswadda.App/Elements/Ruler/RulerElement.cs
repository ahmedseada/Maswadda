using System.Windows;
using System.Windows.Input;
using Maswadda.App.Actions;
using Maswadda.App.ScreenTools;
using Maswadda.App.ViewModels;
using Maswadda.Application.Elements;
using Maswadda.Domain.Entities;
using Maswadda.Domain.Enums;

namespace Maswadda.App.Elements;

/// <summary>Measures on the screen in real pixels and keeps the last size.</summary>
public sealed class RulerElementDefinition : ElementDefinition
{
    public override CanvasItemType Type => CanvasItemType.Ruler;
    public override string DisplayName => "Ruler";
    public override IReadOnlyList<string> OtherNames => ["measure", "pixels", "distance", "width", "screen size", "مسطرة", "قياس", "بكسل"];
    public override string Description => "Measure on the screen: drag from one point to another and see width, height and distance in real pixels";
    public override string BadgeColor => "#0D9488";
    public override string IconKey => "IconElementRuler";
    public override ElementCategory Category => ElementCategory.Tools;
    public override int SliderOrder => 17;
    public override Size DefaultSize => new(240, 140);
    public override string? ResourceDictionaryPath => "Elements/Ruler/RulerElement.xaml";

    public override IPersistedElementCore? LoadCore(string? storedText) => RulerElementCore.Load(storedText);

    protected override string? CreateInitialContent() => new RulerElementCore().Save();

    protected override CanvasItemViewModel Create(CanvasItem model, ElementServices services) => new RulerElementViewModel(this, model, services);
}

/// <summary>The size of the card and its one button. The measuring itself is in <see cref="IScreenPicker"/>.</summary>
public sealed class RulerElementViewModel : CoreElementViewModel<RulerElementCore>
{
    private bool _isMeasuring;

    public RulerElementViewModel(ElementDefinition definition, CanvasItem model, ElementServices services)
        : base(definition, model, services)
    {
        MeasureCommand = new AsyncRelayCommand(MeasureAsync, () => CanMeasure, ex => Notifications.ReportCrash("Measure", ex));
        CopySizeCommand = new RelayCommand(() => CopyText(ElementCore.Size, "The size"), () => HasSize, ex => Notifications.ReportCrash("Copy Size", ex));
        ToggleWindowCommand = CoreCommand(core => core.Data.KeepsWindow = !core.Data.KeepsWindow, "Hide Maswadda While Measuring");
    }

    public ICommand MeasureCommand { get; }

    public ICommand CopySizeCommand { get; }

    private ICommand ToggleWindowCommand { get; }

    public bool HasSize => !ElementCore.IsEmpty;

    public string Size => ElementCore.Size;

    public string Distance => ElementCore.Distance;

    /// <summary>This is the user's own pad, and nothing else is being marked.</summary>
    public bool CanMeasure => !_isMeasuring && !IsHeld && Host is BoardViewModel { IsGuestPad: false } && Picker is not null;

    public override bool CanPreviewInApp => false;

    protected override string ContentName => "its measurement";

    protected override bool HasOwnContent => HasSize;

    private IScreenPicker? Picker => GetAppService<IScreenPicker>();

    protected override void OnCoreReloaded()
    {
        Notify(nameof(HasSize), nameof(Size), nameof(Distance), nameof(CanMeasure));
        RaiseCanExecute(CopySizeCommand, MeasureCommand);
    }

    /// <summary>A double-click does nothing: only the button takes the screen.</summary>
    public override ActionDescriptor? GetPrimaryAction(ElementActionContext context) => null;

    private async Task MeasureAsync()
    {
        if (!CanMeasure || Picker is not { } picker)
        {
            return;
        }

        SetMeasuring(true);
        IDisposable? hidden = null;
        try
        {
            hidden = ElementCore.Data.KeepsWindow ? null : await WindowOutOfTheWay.HideAsync();
            if (await picker.PickAsync(ScreenPickKind.Measure) is { } line && !IsDisposed)
            {
                await ApplyAsync(core => (core.Data.Width, core.Data.Height) = (line.Width, line.Height));
            }
        }
        finally
        {
            hidden?.Dispose();
            SetMeasuring(false);
        }
    }

    private void SetMeasuring(bool isMeasuring)
    {
        _isMeasuring = isMeasuring;
        Notify(nameof(CanMeasure));
        RaiseCanExecute(MeasureCommand);
    }

    protected override void ContributeActions(ActionList actions, ElementActionContext context)
    {
        base.ContributeActions(actions, context);
        actions.Add("ruler.copy", "Copy Size", CopySizeCommand, ActionGroups.Element, 0, ActionPlacement.ContextMenu | ActionPlacement.CommandPalette, toolTip: "Copy width × height");
        actions.Add(new ActionDescriptor("ruler.hides", "Hide Maswadda While Measuring", ToggleWindowCommand)
        {
            Group = ActionGroups.Element, Order = 1, Placement = ActionPlacement.ContextMenu, IsChecked = !ElementCore.Data.KeepsWindow, IsEnabled = !IsHeld, ToolTip = "Off: also measure in Maswadda itself"
        });
    }
}
