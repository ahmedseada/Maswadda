using System.Collections.ObjectModel;
using Maswadda.App.ViewModels;
using Maswadda.Domain.Entities;
using Maswadda.Domain.Enums;

namespace Maswadda.App.Elements;

/// <summary>Foldable outline stored as indented lines (two spaces per level).</summary>
public sealed class TreeViewElementDefinition : ElementDefinition
{
    public override CanvasItemType Type => CanvasItemType.TreeView;
    public override string DisplayName => "Tree View";
    public override string ModeName => "Tree";
    public override IReadOnlyList<string> OtherNames => ["outline", "hierarchy", "nested list", "شجرة"];
    public override string Description => "Foldable hierarchical outline";
    public override string BadgeText => "TREE";
    public override string IconKey => "IconTree";
    public override ElementCategory Category => ElementCategory.Lists;
    public override int SliderOrder => 20;
    public override IReadOnlyList<CanvasItemType> Modes => StructuredListElementViewModel.Modes;
    public override string NewTitle => "List";
    // Direction: Arabic lists read right-to-left (markers, checkboxes and indents on the right) and the choice is saved (D06/D09).
    public override ElementCapabilities Capabilities => ElementCapabilities.TextFormatting | ElementCapabilities.Direction;
    public override string? ResourceDictionaryPath => "Elements/Lists/ListElement.xaml";

    protected override CanvasItemViewModel Create(CanvasItem model, ElementServices services) =>
        new TreeViewElementViewModel(this, model, services);
}

/// <summary>
/// Tree View on the shared row model. Stored as indented lines (two spaces per level); a folded node is written with
/// a leading "▸ " so the fold survives reload, and a node with children and an empty title is kept (its line
/// holds only the indentation), so its children no longer jump to another parent (D12).
/// </summary>
public sealed class TreeViewElementViewModel : StructuredListElementViewModel
{
    /// <summary>Prefix of a folded node's stored line.</summary>
    public const string FoldedMarker = "▸ ";

    public TreeViewElementViewModel(ElementDefinition definition, CanvasItem model, ElementServices services)
        : base(definition, model, services)
    {
    }

    /// <summary>The tree's nodes (the shared <see cref="StructuredListElementViewModel.Rows"/>).</summary>
    public ObservableCollection<ListRowViewModel> Nodes => Rows;

    public override bool SupportsFolding => true;

    protected override string RowMarkerStyle => "Disc";

    public void ToggleTreeNodeExpand(ListRowViewModel node)
    {
        ArgumentNullException.ThrowIfNull(node);
        ToggleFold(node);
    }

    /// <summary>Adds a node: under <paramref name="parent"/> (after its last child) or at the end as a root.</summary>
    public ListRowViewModel AddTreeNode(ListRowViewModel? parent, string title)
    {
        if (parent is null || !Rows.Contains(parent))
        {
            return AppendRow(title);
        }

        int index = Rows.IndexOf(parent);
        int insertAt = index + 1;
        while (insertAt < Rows.Count && Rows[insertAt].Depth > parent.Depth)
        {
            insertAt++;
        }

        parent.IsExpanded = true;
        var node = new ListRowViewModel(title, Math.Min(MaxDepth, parent.Depth + 1), markerStyle: RowMarkerStyle);
        Rows.Insert(insertAt, node);
        Refresh();
        return node;
    }

    protected override string ToMarkdownLine(ListRowViewModel row) => $"- {row.Text}";

    protected override string ToPlainLine(ListRowViewModel row) => row.Text;

    protected override ParsedListRow? ParseLine(string content, int depth, int lineCount)
    {
        bool folded = content.StartsWith(FoldedMarker, StringComparison.Ordinal);
        string title = (folded ? content[FoldedMarker.Length..] : content).Trim();
        return new ParsedListRow(title, depth, IsExpanded: !folded);
    }

    /// <summary>Blank lines at the very end are a trailing newline, not nodes; blank lines inside are empty nodes.</summary>
    protected override void OnRowsParsed()
    {
        while (Rows.Count > 0 && Rows[^1].Depth == 0 && Rows[^1].Text.Length == 0)
        {
            Rows.RemoveAt(Rows.Count - 1);
        }
    }
}
