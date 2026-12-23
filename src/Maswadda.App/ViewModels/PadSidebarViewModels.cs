using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.Windows.Input;
using Maswadda.Application.Models;

namespace Maswadda.App.ViewModels;

/// <summary>
/// One sidebar section (Pinned, a folder, or Ungrouped). Its rows are synced in place from the workspace truth,
/// so a refresh never recreates rows (focus, hover and rename state survive).
/// </summary>
public sealed class PadSectionViewModel : ObservableObject
{
    public PadSectionViewModel(PadSectionRef reference, BoardFolderViewModel? folder = null)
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
/// One entry of a sidebar menu (pad row, folder header). The view renders these generically into a context menu,
/// so menu content is decided (and tested) in the view model.
/// </summary>
/// <remarks>WAVE2-MERGE: replace with agent F's shared action descriptor once it lands.</remarks>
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
}

/// <summary>A pad and where to move it: a folder, or null for "remove from folder".</summary>
public sealed record PadFolderMove(BoardListItemViewModel Pad, BoardFolderViewModel? Folder);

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
