using System.Globalization;
using System.Windows;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using Maswadda.App.Actions;
using Maswadda.App.ViewModels;
using Maswadda.Application.Elements;
using Maswadda.Domain.Entities;
using Maswadda.Domain.Enums;

namespace Maswadda.App.Elements;

/// <summary>Flowchart shape (process, decision, start/end, input/output, document, database) with centred, editable text.</summary>
public sealed class FlowShapeElementDefinition : ElementDefinition
{
    public override CanvasItemType Type => CanvasItemType.FlowShape;
    public override string DisplayName => "Flow Shape";
    public override IReadOnlyList<string> OtherNames => ["flowchart", "rectangle", "diamond", "box", "شكل", "مخطط"];
    public override string Description => "Flowchart shape: process, decision, start / end, input / output, document or database, with centred text";
    public override string BadgeText => "SHAPE";
    public override string BadgeColor => "#0D9488";
    public override string IconKey => "IconElementFlowShape";
    public override ElementCategory Category => ElementCategory.Structure;
    public override int SliderOrder => 30;

    public override Size DefaultSize
    {
        get
        {
            (double w, double h) = FlowShapeElementCore.DefaultSize(FlowShapeKind.Process);
            return new Size(w, h);
        }
    }

    public override ElementCapabilities Capabilities =>
        ElementCapabilities.TextFormatting | ElementCapabilities.EditableText | ElementCapabilities.Direction;

    /// <summary>The shape is the card: no frame, so connections meet the drawn outline (header shows on hover / selection).</summary>
    public override ElementChromeMode ChromeMode => ElementChromeMode.Frameless;

    public override string? ResourceDictionaryPath => "Elements/FlowShape/FlowShapeElement.xaml";

    public override IPersistedElementCore? LoadCore(string? storedText) => FlowShapeElementCore.Load(storedText);

    protected override string? CreateInitialContent() => new FlowShapeElementCore(new FlowShapeElementData()).Save();

    protected override CanvasItemViewModel Create(CanvasItem model, ElementServices services) =>
        new FlowShapeElementViewModel(this, model, services);
}

/// <summary>An entry of the shape switcher.</summary>
public sealed record FlowShapeOption(FlowShapeKind Kind, string Name)
{
    public override string ToString() => Name;
}

/// <summary>Flow shape view model: shape kind, text and connection anchors from <see cref="FlowShapeGeometry"/>.</summary>
public sealed class FlowShapeElementViewModel : CoreElementViewModel<FlowShapeElementCore>
{
    public FlowShapeElementViewModel(ElementDefinition definition, CanvasItem model, ElementServices services)
        : base(definition, model, services)
    {
        SetShapeCommand = new AsyncRelayCommand<string>(
            name => Enum.TryParse(name, out FlowShapeKind kind) ? SetShapeAsync(kind) : Task.CompletedTask,
            onError: ex => Notifications.ReportCrash("Change Shape", ex));
        NextShapeCommand = new AsyncRelayCommand(() => SetShapeAsync(NextOf(ElementCore.Shape)), onError: ex => Notifications.ReportCrash("Change Shape", ex));
    }

    public static IReadOnlyList<FlowShapeOption> ShapeOptions { get; } =
        FlowShapeElementCore.AllShapes.Select(k => new FlowShapeOption(k, FlowShapeElementCore.DisplayName(k))).ToList();

    /// <summary>Parameter: a <see cref="FlowShapeKind"/> name.</summary>
    public ICommand SetShapeCommand { get; }

    public ICommand NextShapeCommand { get; }

    public FlowShapeKind Shape => ElementCore.Shape;

    public string ShapeName => FlowShapeElementCore.DisplayName(ElementCore.Shape);

    /// <summary>Two-way with the header's shape switcher.</summary>
    public FlowShapeOption? SelectedShape
    {
        get => ShapeOptions.FirstOrDefault(o => o.Kind == ElementCore.Shape);
        set
        {
            if (value is not null && value.Kind != ElementCore.Shape)
            {
                _ = SetShapeAsync(value.Kind);
            }
        }
    }

    /// <summary>The centred label (edited in place: double-click, Edit Text or F2-free typing after Edit).</summary>
    public string Text
    {
        get => ElementCore.Text;
        set
        {
            if (value != ElementCore.Text)
            {
                ElementCore.Text = value;
                OnPropertyChanged();
            }
        }
    }

    /// <summary>Double-click edits the label.</summary>
    public override ActionDescriptor? GetPrimaryAction(ElementActionContext context) =>
        new("card.edit", "Edit Text", context?.Board.EditPrimaryCommand);

    /// <summary>
    /// While the shape fills the card (frameless, unfolded), connections attach where <see cref="FlowShapeGeometry.Anchor"/>
    /// says, so arrows meet the outline (the slanted sides of input / output, the wavy bottom of a document).
    /// </summary>
    public override Point GetConnectionAnchor(ShapeAnchorSide side)
    {
        if (IsCollapsed || !IsFrameless)
        {
            return base.GetConnectionAnchor(side);
        }

        ShapePoint p = ElementCore.Anchor(Width, EffectiveHeight, side);
        return new Point(p.X, p.Y);
    }

    protected override void OnCoreReloaded()
    {
        Notify(nameof(Shape), nameof(ShapeName), nameof(SelectedShape), nameof(Text));
        NotifyConnectionAnchorsChanged();
    }

    protected override string ContentName => "its label";

    /// <summary>The shape stays: it is how the card looks.</summary>
    protected override string? EmptyContent => new FlowShapeElementCore(new FlowShapeElementData { Shape = ElementCore.Shape }).Save();

    protected override void ContributeActions(ActionList actions, ElementActionContext context)
    {
        base.ContributeActions(actions, context);
        const ActionPlacement Menus = ActionPlacement.Popover | ActionPlacement.ContextMenu | ActionPlacement.CommandPalette;
        actions.Add(new ActionDescriptor("shape.kind", "Shape")
        {
            Group = ActionGroups.Element, Order = 0, Placement = Menus, IconKey = "IconElementFlowShape",
            Children = ShapeOptions.Select(o => Child($"shape.kind.{o.Kind}", o.Name, SetShapeCommand, o.Kind.ToString(), o.Kind == ElementCore.Shape)).ToList()
        });
        actions.Add(new ActionDescriptor("shape.next", "Next Shape", NextShapeCommand)
        {
            Group = ActionGroups.Element, Order = 10, Placement = Menus, ToolTip = "Cycle Process → Decision → Start / End → Input / Output → Document → Database"
        });
    }

    private Task SetShapeAsync(FlowShapeKind kind) =>
        kind == ElementCore.Shape ? Task.CompletedTask : ApplyAsync(core => core.Shape = kind);

    private static FlowShapeKind NextOf(FlowShapeKind kind)
    {
        IReadOnlyList<FlowShapeKind> all = FlowShapeElementCore.AllShapes;
        int index = all.ToList().IndexOf(kind);
        return all[(index + 1) % all.Count];
    }
}

/// <summary>[kind, width, height] → the shape's outline geometry at that size (exact, no stretching).</summary>
public sealed class FlowShapeGeometryConverter : IMultiValueConverter
{
    public object Convert(object[] values, Type targetType, object parameter, CultureInfo culture)
    {
        if (!FlowShapeConverterInputs.TryRead(values, out FlowShapeKind kind, out double width, out double height))
        {
            return Geometry.Empty;
        }

        Geometry geometry = Geometry.Parse(FlowShapeGeometry.PathData(kind, width, height, inset: 1.5));
        geometry.Freeze();
        return geometry;
    }

    public object[] ConvertBack(object value, Type[] targetTypes, object parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}

/// <summary>[kind, width, height] → a margin that keeps the label inside the shape's text area.</summary>
public sealed class FlowShapeTextMarginConverter : IMultiValueConverter
{
    public object Convert(object[] values, Type targetType, object parameter, CultureInfo culture)
    {
        if (!FlowShapeConverterInputs.TryRead(values, out FlowShapeKind kind, out double width, out double height))
        {
            return new Thickness(8);
        }

        ShapeRect area = FlowShapeGeometry.TextArea(kind, width, height);
        return new Thickness(area.X, area.Y, Math.Max(0, width - area.X - area.Width), Math.Max(0, height - area.Y - area.Height));
    }

    public object[] ConvertBack(object value, Type[] targetTypes, object parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}

/// <summary>[kind, width, height] + side (Top/Right/Bottom/Left) → the top-left margin of an 8 px anchor dot.</summary>
public sealed class FlowShapeAnchorMarginConverter : IMultiValueConverter
{
    public const double DotSize = 8;

    public object Convert(object[] values, Type targetType, object parameter, CultureInfo culture)
    {
        if (!FlowShapeConverterInputs.TryRead(values, out FlowShapeKind kind, out double width, out double height) ||
            !Enum.TryParse(parameter as string, out ShapeAnchorSide side))
        {
            return new Thickness(0);
        }

        ShapePoint p = FlowShapeGeometry.Anchor(kind, width, height, side);
        return new Thickness(p.X - (DotSize / 2), p.Y - (DotSize / 2), 0, 0);
    }

    public object[] ConvertBack(object value, Type[] targetTypes, object parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}

internal static class FlowShapeConverterInputs
{
    public static bool TryRead(object[] values, out FlowShapeKind kind, out double width, out double height)
    {
        kind = FlowShapeKind.Process;
        width = 0;
        height = 0;
        if (values is not { Length: >= 3 } || values[0] is not FlowShapeKind k || values[1] is not double w || values[2] is not double h ||
            double.IsNaN(w) || double.IsNaN(h) || w <= 2 || h <= 2)
        {
            return false;
        }

        kind = k;
        width = w;
        height = h;
        return true;
    }
}
