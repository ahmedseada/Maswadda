using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.Windows.Input;
using Maswadda.Application.Models;

namespace Maswadda.App.ViewModels;

/// <summary>
/// A collapsible, sortable sidebar group: the PINNED, FOLDERS and PADS sections (and each folder's pad list).
/// Collapse state and sort mode of the top-level groups are remembered between runs.
/// </summary>
public class SidebarGroupViewModel : ObservableObject
{
    private bool _isCollapsed;
    private PadSortMode _sortMode;

    public SidebarGroupViewModel(string key, string title, string? description = null)
    {
        Key = key;
        Title = title;
        Description = description ?? title;
    }

    public string Key { get; }
    public string Title { get; }

    /// <summary>Tooltip of the section header.</summary>
    public string Description { get; }

    public bool IsCollapsed
    {
        get => _isCollapsed;
        set => SetProperty(ref _isCollapsed, value, () => OnPropertyChanged(nameof(IsExpanded)));
    }

    public bool IsExpanded => !IsCollapsed;

    public PadSortMode SortMode
    {
        get => _sortMode;
        set => SetProperty(ref _sortMode, value, () =>
        {
            OnPropertyChanged(nameof(IsManualSort));
            OnPropertyChanged(nameof(SortToolTip));
        });
    }

    public bool IsManualSort => SortMode == PadSortMode.Manual;

    public string SortToolTip => $"{Title}: sorted {SortLabel(SortMode).ToLowerInvariant()}. Click for sort options.";

    public static string SortLabel(PadSortMode mode) => mode switch
    {
        PadSortMode.Name => "By name",
        PadSortMode.RecentlyEdited => "By recently edited",
        _ => "Manually (drag to reorder)"
    };
}

/// <summary>
/// One sidebar section (Pinned, a folder, or Ungrouped). Its rows are synced in place from the workspace truth,
/// so a refresh never recreates rows (focus, hover and rename state survive).
/// </summary>
public sealed class PadSectionViewModel : SidebarGroupViewModel
{
    public PadSectionViewModel(PadSectionRef reference, string title, BoardFolderViewModel? folder = null, string? description = null)
        : base(reference.Kind == PadSectionKind.Folder ? $"folder:{reference.FolderId:D}" : reference.Kind.ToString().ToLowerInvariant(), title, description)
    {
        Reference = reference;
        Folder = folder;
        Rows.CollectionChanged += OnRowsChanged;
    }

    public PadSectionRef Reference { get; }
    public PadSectionKind Kind => Reference.Kind;

    /// <summary>The folder this section belongs to, when <see cref="Kind"/> is Folder.</summary>
    public BoardFolderViewModel? Folder { get; }

    public ObservableCollection<PadRowViewModel> Rows { get; } = [];
    public bool IsEmpty => Rows.Count == 0;
    public bool HasRows => Rows.Count > 0;
    public int Count => Rows.Count;

    /// <summary>Makes <see cref="Rows"/> show exactly <paramref name="pads"/>, in order, reusing existing rows.</summary>
    public void SyncRows(IReadOnlyList<BoardListItemViewModel> pads) =>
        CollectionSync.Sync(Rows, pads, (row, pad) => ReferenceEquals(row.Pad, pad), pad => new PadRowViewModel(pad, this));

    public int IndexOf(BoardListItemViewModel pad)
    {
        for (int i = 0; i < Rows.Count; i++)
        {
            if (ReferenceEquals(Rows[i].Pad, pad))
            {
                return i;
            }
        }

        return -1;
    }

    private void OnRowsChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        OnPropertyChanged(nameof(IsEmpty));
        OnPropertyChanged(nameof(HasRows));
        OnPropertyChanged(nameof(Count));
    }
}

/// <summary>
/// A pad as shown in ONE section. The same pad can appear in Pinned and in its folder; each appearance is its own
/// row (so renaming happens in the row you clicked) while title, pin and active state come from the shared pad.
/// </summary>
public sealed class PadRowViewModel : ObservableObject
{
    private string _editableTitle = string.Empty;
    private bool _isRenaming;

    public PadRowViewModel(BoardListItemViewModel pad, PadSectionViewModel section)
    {
        Pad = pad ?? throw new ArgumentNullException(nameof(pad));
        Section = section ?? throw new ArgumentNullException(nameof(section));
    }

    public BoardListItemViewModel Pad { get; }
    public PadSectionViewModel Section { get; }

    public string EditableTitle
    {
        get => _editableTitle;
        set => SetProperty(ref _editableTitle, value);
    }

    public bool IsRenaming
    {
        get => _isRenaming;
        set => SetProperty(ref _isRenaming, value);
    }
}

/// <summary>
/// One entry of a sidebar or tab menu (pad row, folder header, tab): a compact way for the view models to describe a
/// menu (content decided and tested there). Menus are rendered through the app's ONE action model:
/// <see cref="ToDescriptors"/> turns a list into <see cref="Actions.ActionDescriptor"/>s (separators become groups) for
/// <see cref="Actions.ActionMenuBuilder"/>.
/// </summary>
public sealed record SidebarAction(
    string Label,
    ICommand? Command = null,
    object? Parameter = null,
    string? Gesture = null,
    bool IsEnabled = true,
    bool IsChecked = false,
    IReadOnlyList<SidebarAction>? Children = null)
{
    public static SidebarAction Separator { get; } = new("—");

    public bool IsSeparator => ReferenceEquals(this, Separator);

    /// <summary>The list as action descriptors: one group per run between separators, children as submenus.</summary>
    public static IReadOnlyList<Actions.ActionDescriptor> ToDescriptors(IReadOnlyList<SidebarAction> actions, string idPrefix = "menu")
    {
        ArgumentNullException.ThrowIfNull(actions);
        var result = new List<Actions.ActionDescriptor>(actions.Count);
        int group = 0;
        for (int i = 0; i < actions.Count; i++)
        {
            SidebarAction action = actions[i];
            if (action.IsSeparator)
            {
                group++;
                continue;
            }

            result.Add(new Actions.ActionDescriptor($"{idPrefix}.{i}", action.Label, action.Command, action.Parameter)
            {
                Group = $"{idPrefix}.group{group}",
                Order = i,
                Shortcut = action.Gesture,
                IsEnabled = action.IsEnabled,
                IsChecked = action.IsChecked ? true : null,
                Placement = Actions.ActionPlacement.ContextMenu,
                Children = action.Children is { Count: > 0 } children ? ToDescriptors(children, $"{idPrefix}.{i}") : []
            });
        }

        return result;
    }
}

/// <summary>A pad and where to move it: a folder, or null for "remove from folder".</summary>
public sealed record PadFolderMove(BoardListItemViewModel Pad, BoardFolderViewModel? Folder);

/// <summary>A sort-mode choice for one sidebar group.</summary>
public sealed record SidebarSortChoice(SidebarGroupViewModel Group, PadSortMode Mode);

/// <summary>
/// One open pad = one tab of the tab strip (see PadTabViewModels.cs for its pin and position). Each open pad owns its
/// own Back / Forward history, so a tab keeps its history when you switch tabs.
/// </summary>
public sealed partial class OpenPadViewModel : ObservableObject
{
    private BoardListItemViewModel _pad;
    private bool _isActive;

    public OpenPadViewModel(BoardListItemViewModel pad)
    {
        _pad = pad ?? throw new ArgumentNullException(nameof(pad));
    }

    /// <summary>The pad this tab shows (its title updates live on rename, it is the shared sidebar item).</summary>
    public BoardListItemViewModel Pad
    {
        get => _pad;
        internal set => SetProperty(ref _pad, value, () => OnPropertyChanged(nameof(PadId)));
    }

    public Guid PadId => Pad.Id;

    public bool IsActive
    {
        get => _isActive;
        internal set => SetProperty(ref _isActive, value);
    }

    /// <summary>Pads to go Back to, oldest first (the last item is the previous pad).</summary>
    public List<Guid> BackStack { get; } = [];

    /// <summary>Pads to go Forward to, oldest first (the last item is the next pad).</summary>
    public List<Guid> ForwardStack { get; } = [];
}

/// <summary>Stable per-id accent colours for pad icons and folder dots (folders and pads have no stored colour).</summary>
public static class SidebarPalette
{
    private static readonly string[] Colors = ["#6366F1", "#0EA5E9", "#10B981", "#F59E0B", "#EF4444", "#EC4899", "#8B5CF6", "#14B8A6"];

    public static string ColorFor(Guid id) => Colors[(uint)id.GetHashCode() % (uint)Colors.Length];
}

/// <summary>Minimal in-place sync of an <see cref="ObservableCollection{T}"/> (moves, inserts and removes only).</summary>
public static class CollectionSync
{
    public static void Sync<TItem, TSource>(
        ObservableCollection<TItem> target,
        IReadOnlyList<TSource> desired,
        Func<TItem, TSource, bool> matches,
        Func<TSource, TItem> create)
    {
        for (int i = 0; i < desired.Count; i++)
        {
            int existing = -1;
            for (int j = i; j < target.Count; j++)
            {
                if (matches(target[j], desired[i]))
                {
                    existing = j;
                    break;
                }
            }

            if (existing == i)
            {
                continue;
            }

            if (existing > i)
            {
                target.Move(existing, i);
            }
            else
            {
                target.Insert(i, create(desired[i]));
            }
        }

        while (target.Count > desired.Count)
        {
            target.RemoveAt(target.Count - 1);
        }
    }

    /// <summary>Same-instance overload: the collection should contain exactly <paramref name="desired"/>.</summary>
    public static void Sync<TItem>(ObservableCollection<TItem> target, IReadOnlyList<TItem> desired) where TItem : class =>
        Sync(target, desired, ReferenceEquals, item => item);
}
