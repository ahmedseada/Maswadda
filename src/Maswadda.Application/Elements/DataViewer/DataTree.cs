namespace Maswadda.Application.Elements.DataViewer;

/// <summary>Search, filter and flattening of a <see cref="DataNode"/> tree into the rows a tree view shows.</summary>
public static class DataTree
{
    /// <summary>Every node of the tree, depth first, root included.</summary>
    public static IEnumerable<DataNode> Descendants(DataNode root)
    {
        ArgumentNullException.ThrowIfNull(root);
        var stack = new Stack<DataNode>();
        stack.Push(root);
        while (stack.Count > 0)
        {
            DataNode node = stack.Pop();
            yield return node;
            for (int i = node.Children.Count - 1; i >= 0; i--)
            {
                stack.Push(node.Children[i]);
            }
        }
    }

    /// <summary>
    /// Finds nodes whose key or scalar value contains <paramref name="query"/> (case-insensitive). Visible paths are the
    /// matches, their ancestors (so they can be reached) and everything under a matching object or array.
    /// </summary>
    public static DataSearchResult Search(DataNode root, string? query)
    {
        ArgumentNullException.ThrowIfNull(root);
        string needle = query?.Trim() ?? string.Empty;
        if (needle.Length == 0)
        {
            return DataSearchResult.None;
        }

        var matches = new HashSet<string>(StringComparer.Ordinal);
        var visible = new HashSet<string>(StringComparer.Ordinal);
        var ancestorsOfMatches = new HashSet<string>(StringComparer.Ordinal);
        Visit(root, [], insideMatch: false);
        return new DataSearchResult(matches.Count, matches, visible, ancestorsOfMatches);

        void Visit(DataNode node, List<string> ancestors, bool insideMatch)
        {
            bool isMatch = Contains(node.Key, needle) || (!node.IsContainer && Contains(node.Scalar, needle));
            if (isMatch)
            {
                matches.Add(node.Path);
                visible.UnionWith(ancestors);
                ancestorsOfMatches.UnionWith(ancestors);
            }

            if (isMatch || insideMatch)
            {
                visible.Add(node.Path);
            }

            ancestors.Add(node.Path);
            foreach (DataNode child in node.Children)
            {
                Visit(child, ancestors, insideMatch || (isMatch && node.IsContainer));
            }

            ancestors.RemoveAt(ancestors.Count - 1);
        }
    }

    /// <summary>
    /// Flattens the tree into visible rows. Children of a collapsed path are hidden. With a filter, only the search's
    /// visible paths are shown and the ancestors of matches are expanded even if they were collapsed.
    /// </summary>
    public static IReadOnlyList<DataTreeRow> Flatten(DataNode root, IReadOnlySet<string>? collapsedPaths = null, string? filter = null)
    {
        ArgumentNullException.ThrowIfNull(root);
        DataSearchResult search = Search(root, filter);
        bool filtering = !string.IsNullOrWhiteSpace(filter);
        var rows = new List<DataTreeRow>();
        Add(root, 0);
        return rows;

        void Add(DataNode node, int depth)
        {
            if (filtering && !search.VisiblePaths.Contains(node.Path))
            {
                return;
            }

            bool isMatch = search.MatchPaths.Contains(node.Path);
            bool forcedOpen = filtering && search.AncestorPaths.Contains(node.Path);
            bool expanded = node.HasChildren && (forcedOpen || collapsedPaths is null || !collapsedPaths.Contains(node.Path));
            rows.Add(new DataTreeRow(node, depth, expanded, isMatch));
            if (!expanded)
            {
                return;
            }

            foreach (DataNode child in node.Children)
            {
                Add(child, depth + 1);
            }
        }
    }

    /// <summary>Paths of every object and array except the root, i.e. what "Collapse all" collapses.</summary>
    public static IReadOnlyList<string> ContainerPaths(DataNode root) =>
        Descendants(root).Where(node => node.HasChildren && !ReferenceEquals(node, root)).Select(node => node.Path).ToList();

    private static bool Contains(string? text, string needle) =>
        text is not null && text.Contains(needle, StringComparison.OrdinalIgnoreCase);
}
