using System.Windows.Input;

namespace Maswadda.App.Actions;

/// <summary>
/// Collects action contributions (base first, then each override appends, replaces or removes by id)
/// and returns them sorted by group rank, then order, then insertion.
/// </summary>
public sealed class ActionList
{
    private readonly List<ActionDescriptor> _items = [];

    public int Count => _items.Count;

    /// <summary>Adds an action; an existing action with the same id is replaced in place.</summary>
    public ActionList Add(ActionDescriptor action)
    {
        ArgumentNullException.ThrowIfNull(action);
        int existing = _items.FindIndex(a => a.Id == action.Id);
        if (existing >= 0)
        {
            _items[existing] = action;
        }
        else
        {
            _items.Add(action);
        }

        return this;
    }

    /// <summary>Shorthand for the common case.</summary>
    public ActionList Add(
        string id,
        string label,
        ICommand? command,
        string group,
        int order,
        ActionPlacement placement = ActionPlacement.MenuAndPalette,
        object? parameter = null,
        string? toolTip = null,
        string? iconKey = null,
        string? shortcut = null,
        bool requiresAi = false) =>
        Add(new ActionDescriptor(id, label, command, parameter)
        {
            Group = group,
            Order = order,
            Placement = placement,
            ToolTip = toolTip,
            IconKey = iconKey,
            Shortcut = shortcut,
            RequiresAi = requiresAi
        });

    public bool Remove(string id) => _items.RemoveAll(a => a.Id == id) > 0;

    public bool Contains(string id) => _items.Exists(a => a.Id == id);

    public ActionDescriptor? Find(string id) => _items.Find(a => a.Id == id);

    /// <summary>Sorted snapshot of every collected action.</summary>
    public IReadOnlyList<ActionDescriptor> Build() =>
        _items
            .Select((a, index) => (a, index))
            .OrderBy(t => ActionGroups.RankOf(t.a.Group))
            .ThenBy(t => t.a.Order)
            .ThenBy(t => t.index)
            .Select(t => t.a)
            .ToList();

    /// <summary>Sorted snapshot filtered to one placement.</summary>
    public IReadOnlyList<ActionDescriptor> Build(ActionPlacement placement) =>
        Build().Where(a => (a.Placement & placement) != 0).ToList();
}
