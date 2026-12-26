using System.Windows.Input;
using Maswadda.App.Actions;
using Maswadda.App.ViewModels;
using Maswadda.Domain.Entities;
using Maswadda.Domain.Enums;

namespace Maswadda.App.Elements;

/// <summary>Bullet list with seven marker styles (column <c>bullet_marker_style</c>), one row per line.</summary>
public sealed class BulletListElementDefinition : ElementDefinition
{
    public override CanvasItemType Type => CanvasItemType.BulletList;
    public override string DisplayName => "Bullets";
    public override IReadOnlyList<string> OtherNames => ["bullet list", "points", "قائمة", "نقاط"];
    public override string Description => "Bullet list with custom markers";
    public override string BadgeText => "LIST";
    public override string IconKey => "IconBulletList";
    public override ElementCategory Category => ElementCategory.Lists;
    public override int SliderOrder => 0;
    // Direction: Arabic lists read right-to-left (markers, checkboxes and indents on the right) and the choice is saved (D06/D09).
    public override ElementCapabilities Capabilities => ElementCapabilities.TextFormatting | ElementCapabilities.Direction;
    public override string? ResourceDictionaryPath => "Elements/Lists/BulletListElement.xaml";

    protected override CanvasItemViewModel Create(CanvasItem model, ElementServices services) =>
        new BulletListElementViewModel(this, model, services);

    public override Task<CanvasItemViewModel?> CreateNewAsync(ElementCreationContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        System.Windows.Point origin = context.TopLeftFor(DefaultSize);
        return context.Board.CreateElementAtAsync(
            Type,
            origin.X,
            origin.Y,
            title: "Bullet List",
            textContent: "Key takeaway one\nImportant point two\nNext action",
            bulletMarkerStyle: "Disc",
            enterEditMode: false,
            size: DefaultSize);
    }
}

public sealed class BulletListElementViewModel : StructuredListElementViewModel
{
    private string? _bulletMarkerStyle;

    public BulletListElementViewModel(ElementDefinition definition, CanvasItem model, ElementServices services)
        : base(definition, model, services)
    {
        SetMarkerCommand = new AsyncRelayCommand<string>(SetMarkerAsync, onError: ex => Notifications.ReportCrash("Set Bullet Marker", ex));
    }

    public static IReadOnlyList<(string Label, string Value)> MarkerStyles { get; } =
    [
        ("• Disc", "Disc"),
        ("◦ Circle", "Circle"),
        ("▪ Square", "Square"),
        ("— Dash", "Dash"),
        ("▸ Arrow", "Arrow"),
        ("1. Numbered", "Numbered"),
        ("✓ Check", "Check")
    ];

    /// <summary>Sets this card's marker style (parameter: the style value, e.g. "Numbered") and saves it.</summary>
    public ICommand SetMarkerCommand { get; }

    public string BulletMarkerStyle
    {
        get => string.IsNullOrWhiteSpace(_bulletMarkerStyle) ? "Disc" : _bulletMarkerStyle;
        private set
        {
            if (SetProperty(ref _bulletMarkerStyle, value))
            {
                OnPropertyChanged(nameof(BulletMarkerLabel));
                Refresh();
            }
        }
    }

    public string BulletMarkerLabel => MarkerStyles.FirstOrDefault(m => m.Value == BulletMarkerStyle).Label ?? "• Disc";

    /// <summary>The "Marker ▾" choices (the card's marker button, the popover and the context menu share them).</summary>
    public IReadOnlyList<ActionDescriptor> MarkerActions =>
        MarkerStyles.Select(m => Child($"bullets.marker.{m.Value}", m.Label, SetMarkerCommand, m.Value, m.Value == BulletMarkerStyle)).ToList();

    protected override string NewRowText => "New item";

    protected override string RowMarkerStyle => BulletMarkerStyle;

    protected override int MarkdownIndentWidth => BulletMarkerStyle == "Numbered" ? 3 : 2;

    protected override ParsedListRow? ParseLine(string content, int depth, int lineCount)
    {
        string clean = StripLeadingBulletMarker(content);
        return lineCount == 1 && string.IsNullOrWhiteSpace(clean) ? null : new ParsedListRow(clean, depth);
    }

    protected override string FormatLine(ListRowViewModel row) => row.Text;

    protected override string ToMarkdownLine(ListRowViewModel row) =>
        BulletMarkerStyle == "Numbered" ? $"{row.Number}. {row.Text}" : $"- {row.Text}";

    protected override void LoadElementData()
    {
        BulletMarkerStyle = Model.BulletMarkerStyle ?? "Disc";
        base.LoadElementData();
    }

    protected override void ContributeActions(ActionList actions, ElementActionContext context)
    {
        base.ContributeActions(actions, context);

        // D08: one "Marker ▾" whose choices set exactly the marker picked (no more "always Numbered" quick button).
        actions.Add(new ActionDescriptor("bullets.marker", "Marker ▾")
        {
            ShortLabel = "Marker",
            Group = ActionGroups.Element,
            Order = 0,
            Placement = ActionPlacement.Popover | ActionPlacement.ContextMenu | ActionPlacement.CommandPalette,
            ToolTip = "Choose the bullet marker: disc, circle, square, dash, arrow, numbered or check",
            Children = MarkerActions
        });
    }

    /// <summary>Sets the marker style on this card and saves it.</summary>
    public async Task SetMarkerAsync(string? style)
    {
        if (string.IsNullOrWhiteSpace(style) || MarkerStyles.All(m => m.Value != style) || style == BulletMarkerStyle)
        {
            return;
        }

        Model.SetBulletMarkerStyle(style, DateTimeOffset.UtcNow);
        BulletMarkerStyle = style;
        if (Host is not null)
        {
            await Host.SaveElementAsync(this);
        }
    }
}
