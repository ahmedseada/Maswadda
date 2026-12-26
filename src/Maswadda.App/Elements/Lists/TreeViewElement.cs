using System.Collections.ObjectModel;
using System.Windows.Input;
using Maswadda.App.ViewModels;
using Maswadda.Domain.Entities;
using Maswadda.Domain.Enums;

namespace Maswadda.App.Elements;

/// <summary>Foldable outline stored as indented lines (two spaces per level).</summary>
public sealed class TreeViewElementDefinition : ElementDefinition
{
    public override CanvasItemType Type => CanvasItemType.TreeView;
    public override string DisplayName => "Tree View";
    public override IReadOnlyList<string> OtherNames => ["outline", "hierarchy", "nested list", "شجرة"];
    public override string Description => "Foldable hierarchical outline";
    public override string BadgeText => "TREE";
    public override string IconKey => "IconTree";
    public override ElementCategory Category => ElementCategory.Lists;
    public override int SliderOrder => 20;
    // Direction: Arabic lists read right-to-left (markers, checkboxes and indents on the right) and the choice is saved (D06/D09).
    public override ElementCapabilities Capabilities => ElementCapabilities.TextFormatting | ElementCapabilities.Direction;
    public override string? ResourceDictionaryPath => "Elements/Lists/TreeViewElement.xaml";

    protected override CanvasItemViewModel Create(CanvasItem model, ElementServices services) =>
        new TreeViewElementViewModel(this, model, services);

    public override Task<CanvasItemViewModel?> CreateNewAsync(ElementCreationContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        System.Windows.Point origin = context.TopLeftFor(DefaultSize);
        return context.Board.CreateElementAtAsync(
            Type,
            origin.X,
            origin.Y,
            title: "Project Tree",
            textContent: "Root\n  Architecture\n    Domain\n    Application\n  UI Layer\n    Canvas",
            enterEditMode: false,
            size: DefaultSize);
    }
}

/// <summary>
/// Tree View on the shared row model. Stored as indented lines (two spaces per level); a folded node is written with
/// a leading "▸ " so the fold survives reload, and a node with an empty title is kept (its line holds only the
/// indentation), so its children no longer jump to another parent (D12).
/// </summary>
public sealed class TreeViewElementViewModel : StructuredListElementViewModel
{
    /// <summary>Prefix of a folded node's stored line.</summary>
    public const string FoldedMarker = "▸ ";

    public TreeViewElementViewModel(ElementDefinition definition, CanvasItem model, ElementServices services)
        : base(definition, model, services)
    {
        AddRootCommand = new AsyncRelayCommand(() => EditAndSaveAsync(() => AddTreeNode(null, "New Node")), onError: ex => Notifications.ReportCrash("Add Node", ex));
        AddChildCommand = new AsyncRelayCommand<ListRowViewModel>(n => EditAndSaveAsync(() => n is null ? null : AddTreeNode(n, "Sub-node")), onError: ex => Notifications.ReportCrash("Add Node", ex));
    }

    /// <summary>The tree's nodes (the shared <see cref="StructuredListElementViewModel.Rows"/>).</summary>
    public ObservableCollection<ListRowViewModel> Nodes => Rows;

    public ICommand AddRootCommand { get; }

    /// <summary>"+" on a node: adds a child at the end of its children and unfolds it.</summary>
    public ICommand AddChildCommand { get; }

    /// <summary>"×" on a node removes it with its children (the shared remove command).</summary>
    public ICommand RemoveNodeCommand => RemoveRowCommand;

    /// <summary>The chevron (the shared fold command; the fold is saved).</summary>
    public ICommand ToggleNodeCommand => ToggleRowFoldCommand;

    public override bool SupportsFolding => true;

    protected override string NewRowText => "New Node";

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

    public void RemoveTreeNode(ListRowViewModel node)
    {
        RemoveRowWithChildren(node);
        WriteElementData();
    }

    protected override string ToMarkdownLine(ListRowViewModel row) => $"- {row.Text}";

    protected override string ToPlainLine(ListRowViewModel row) => row.Text;

    protected override ParsedListRow? ParseLine(string content, int depth, int lineCount)
    {
        bool folded = content.StartsWith(FoldedMarker, StringComparison.Ordinal);
        string title = (folded ? content[FoldedMarker.Length..] : content).Trim();
        return new ParsedListRow(title, depth, IsExpanded: !folded);
    }

    protected override string FormatLine(ListRowViewModel row) => row.IsFolded ? FoldedMarker + row.Text : row.Text;

    /// <summary>Blank lines at the very end are a trailing newline, not nodes; blank lines inside are empty nodes.</summary>
    protected override void OnRowsParsed()
    {
        while (Rows.Count > 0 && Rows[^1].Depth == 0 && Rows[^1].Text.Length == 0)
        {
            Rows.RemoveAt(Rows.Count - 1);
        }
    }
}
