using System.Collections.ObjectModel;
using Maswadda.Application.Elements;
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
    public override string Description => "Foldable hierarchical outline";
    public override string BadgeText => "TREE";
    public override string IconKey => "IconTree";
    public override ElementCategory Category => ElementCategory.Lists;
    public override int SliderOrder => 20;
    public override ElementCapabilities Capabilities => ElementCapabilities.TextFormatting;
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

public sealed class TreeViewElementViewModel : CanvasItemViewModel
{
    private bool _syncingNodes;

    public TreeViewElementViewModel(ElementDefinition definition, CanvasItem model, ElementServices services)
        : base(definition, model, services)
    {
        ToggleNodeCommand = new RelayCommand<TreeNodeRowViewModel>(n => { if (n is not null) { ToggleTreeNodeExpand(n); } }, onError: ex => Notifications.ReportCrash("Fold Node", ex));
        AddRootCommand = new AsyncRelayCommand(async () => { AddTreeNode(null, "New Node"); await CommitEditsAsync(); }, onError: ex => Notifications.ReportCrash("Add Node", ex));
        AddChildCommand = new AsyncRelayCommand<TreeNodeRowViewModel>(async n => { AddTreeNode(n, "Sub-node"); await CommitEditsAsync(); }, onError: ex => Notifications.ReportCrash("Add Node", ex));
        RemoveNodeCommand = new AsyncRelayCommand<TreeNodeRowViewModel>(async n => { if (n is not null) { RemoveTreeNode(n); await CommitEditsAsync(); } }, onError: ex => Notifications.ReportCrash("Remove Node", ex));
    }

    public ObservableCollection<TreeNodeRowViewModel> Nodes { get; } = [];

    public ICommand ToggleNodeCommand { get; }
    public ICommand AddRootCommand { get; }
    public ICommand AddChildCommand { get; }
    public ICommand RemoveNodeCommand { get; }

    public void ToggleTreeNodeExpand(TreeNodeRowViewModel node)
    {
        ArgumentNullException.ThrowIfNull(node);
        node.IsExpanded = !node.IsExpanded;
        RefreshVisibility();
    }

    public void AddTreeNode(TreeNodeRowViewModel? parent, string title)
    {
        int insertIndex = parent is null ? Nodes.Count : Nodes.IndexOf(parent) + 1;
        int depth = parent is null ? 0 : Math.Min(5, parent.Depth + 1);
        if (parent is not null)
        {
            parent.IsExpanded = true;
            parent.HasChildren = true;
            while (insertIndex < Nodes.Count && Nodes[insertIndex].Depth > parent.Depth)
            {
                insertIndex++;
            }
        }

        Nodes.Insert(insertIndex, new TreeNodeRowViewModel(title, depth));
        RefreshHierarchy();
        WriteElementData();
    }

    public void RemoveTreeNode(TreeNodeRowViewModel node)
    {
        int idx = Nodes.IndexOf(node);
        if (idx < 0)
        {
            return;
        }

        int targetDepth = node.Depth;
        Nodes.RemoveAt(idx);
        while (idx < Nodes.Count && Nodes[idx].Depth > targetDepth)
        {
            Nodes.RemoveAt(idx);
        }

        RefreshHierarchy();
        WriteElementData();
    }

    public override string ToPlainText() => string.Join('\n', Nodes.Select(n => $"{new string(' ', n.Depth * 2)}{n.Title}"));

    public override string ToMarkdown() =>
        MarkdownBlocks.Heading(Title) + string.Join('\n', Nodes.Select(n => $"{new string(' ', n.Depth * 2)}- {n.Title}"));

    protected override void LoadElementData() => RebuildNodes();

    protected override void OnTextContentChanged()
    {
        base.OnTextContentChanged();
        if (!_syncingNodes)
        {
            RebuildNodes();
        }
    }

    protected override void WriteElementData()
    {
        _syncingNodes = true;
        try
        {
            TextContent = ToPlainText();
        }
        finally
        {
            _syncingNodes = false;
        }
    }

    private void RebuildNodes()
    {
        Nodes.Clear();
        foreach (string rawLine in (TextContent ?? string.Empty).Split('\n'))
        {
            string line = rawLine.TrimEnd('\r');
            if (string.IsNullOrWhiteSpace(line))
            {
                continue;
            }

            int spaces = 0;
            while (spaces < line.Length && (line[spaces] == ' ' || line[spaces] == '\t'))
            {
                spaces++;
            }

            Nodes.Add(new TreeNodeRowViewModel(line[spaces..].Trim(), Math.Clamp(spaces / 2, 0, 5)));
        }

        RefreshHierarchy();
    }

    private void RefreshHierarchy()
    {
        for (int i = 0; i < Nodes.Count; i++)
        {
            Nodes[i].HasChildren = i + 1 < Nodes.Count && Nodes[i + 1].Depth > Nodes[i].Depth;
        }

        RefreshVisibility();
    }

    private void RefreshVisibility()
    {
        int? collapsedParentDepth = null;
        foreach (TreeNodeRowViewModel node in Nodes)
        {
            if (collapsedParentDepth.HasValue && node.Depth > collapsedParentDepth.Value)
            {
                node.IsVisible = false;
                continue;
            }

            collapsedParentDepth = null;
            node.IsVisible = true;
            if (node.HasChildren && !node.IsExpanded)
            {
                collapsedParentDepth = node.Depth;
            }
        }
    }
}
