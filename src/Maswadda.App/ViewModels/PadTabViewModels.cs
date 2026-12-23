using Maswadda.Application.Models;

namespace Maswadda.App.ViewModels;

/// <summary>Tab-strip state of an open pad: pinned tab, position in the strip, and its tooltip hint.</summary>
public sealed partial class OpenPadViewModel
{
    private bool _isPinned;
    private int _position;
    private bool _isFirstUnpinned;

    /// <summary>
    /// A pinned TAB (not the sidebar's "Pinned pads" favourite): compact at the left, skipped by every close action
    /// except Force close all, and it stays on its pad (pads opened from it open in a new tab).
    /// </summary>
    public bool IsPinned
    {
        get => _isPinned;
        internal set => SetProperty(ref _isPinned, value, () => OnPropertyChanged(nameof(HintText)));
    }

    /// <summary>1-based position in the strip (Ctrl+1 to Ctrl+8 pick tabs 1 to 8).</summary>
    public int Position
    {
        get => _position;
        internal set => SetProperty(ref _position, value, () => OnPropertyChanged(nameof(HintText)));
    }

    /// <summary>True for the first unpinned tab after pinned ones (a divider is drawn before it).</summary>
    public bool IsFirstUnpinned
    {
        get => _isFirstUnpinned;
        internal set => SetProperty(ref _isFirstUnpinned, value);
    }

    /// <summary>Second tooltip line: shortcut and what the tab does.</summary>
    public string HintText
    {
        get
        {
            string keys = Position is >= 1 and <= 8 ? $" · Ctrl+{Position}" : string.Empty;
            return IsPinned
                ? $"Pinned tab {Position}{keys}. Stays open and on this pad: close actions skip it (only Force close all closes it). Right-click to unpin."
                : $"Tab {Position}{keys}. Ctrl+W, middle-click or × closes it; drag to reorder; right-click for more.";
        }
    }
}

/// <summary>Sidebar "open in a tab" indicator.</summary>
public sealed partial class BoardListItemViewModel
{
    private bool _isOpenInTab;

    /// <summary>True while at least one tab shows this pad (the sidebar row shows a dot).</summary>
    public bool IsOpenInTab
    {
        get => _isOpenInTab;
        set => SetProperty(ref _isOpenInTab, value);
    }
}

/// <summary>Parameter of a tab close command: the tab the action was started from and what to close.</summary>
public sealed record PadTabCloseRequest(OpenPadViewModel? Tab, PadTabCloseKind Kind);

/// <summary>A recently closed tab as listed on the "No pad open" panel (the title is live, from the shared pad item).</summary>
public sealed record ClosedTabItem(BoardListItemViewModel Pad, ClosedPadTab Entry);

/// <summary>Drop targets of the tab strip other than the tabs themselves.</summary>
public sealed class PadTabDropZone
{
    private PadTabDropZone(string name) => Name = name;

    /// <summary>The empty space after the last tab: drop a tab to move it to the end of its zone, or a sidebar pad to open it there.</summary>
    public static PadTabDropZone End { get; } = new("End");

    public string Name { get; }

    public override string ToString() => Name;
}
