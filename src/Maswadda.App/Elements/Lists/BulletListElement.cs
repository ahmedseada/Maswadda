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
    public override string Description => "Bullet list with custom markers";
    public override string BadgeText => "LIST";
    public override string IconKey => "IconBulletList";
    public override ElementCategory Category => ElementCategory.Lists;
    public override int SliderOrder => 0;
    public override ElementCapabilities Capabilities => ElementCapabilities.TextFormatting;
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

    public string BulletMarkerStyle
    {
        get => string.IsNullOrWhiteSpace(_bulletMarkerStyle) ? "Disc" : _bulletMarkerStyle;
        private set
        {
            if (SetProperty(ref _bulletMarkerStyle, value))
            {
                OnPropertyChanged(nameof(BulletMarkerLabel));
                foreach (StructuredListRowViewModel row in Rows)
                {
                    row.MarkerStyle = BulletMarkerStyle;
                }
            }
        }
    }

    public string BulletMarkerLabel => MarkerStyles.FirstOrDefault(m => m.Value == BulletMarkerStyle).Label ?? "• Disc";

    protected override string NewRowText => "New item";

    protected override string RowMarkerStyle => BulletMarkerStyle;

    protected override (string Text, bool IsChecked)? ParseLine(string line, int lineCount)
    {
        string clean = StripLeadingBulletMarker(line);
        return lineCount == 1 && string.IsNullOrWhiteSpace(clean) ? null : (clean, false);
    }

    protected override string FormatLine(StructuredListRowViewModel row) => row.Text;

    protected override string ToMarkdownLine(StructuredListRowViewModel row) =>
        BulletMarkerStyle == "Numbered" ? $"{row.RowIndex + 1}. {row.Text}" : $"- {row.Text}";

    protected override void LoadElementData()
    {
        BulletMarkerStyle = Model.BulletMarkerStyle ?? "Disc";
        base.LoadElementData();
    }

    protected override void ContributeActions(ActionList actions, ElementActionContext context)
    {
        base.ContributeActions(actions, context);
        BoardViewModel b = context.Board;
        actions.Add(new ActionDescriptor("bullets.marker", "Bullet Marker Style")
        {
            Group = ActionGroups.Element,
            Order = 0,
            Children = MarkerStyles.Select(m => Child($"bullets.marker.{m.Value}", m.Label, b.SetPrimaryBulletMarkerCommand, m.Value, m.Value == BulletMarkerStyle)).ToList()
        });
        actions.Add("bullets.marker.quick", "Marker", b.SetPrimaryBulletMarkerCommand, ActionGroups.Element, 1, ActionPlacement.Popover,
            parameter: "Numbered", toolTip: "Switch Bullet Marker (Right-click for all marker styles)");
    }
}
