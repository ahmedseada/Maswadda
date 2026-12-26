using Maswadda.App.Actions;
using Maswadda.App.Elements;

namespace Maswadda.App.ViewModels;

/// <summary>What a board does differently when it shows a pad that somebody else shares.</summary>
public sealed partial class BoardViewModel
{
    private Func<ActionDescriptor, bool>? _allowsAction;
    private string? _filesElsewhereText;

    /// <summary>The board shows another person's pad, so it offers no AI and only the actions a guest may use.</summary>
    public bool IsGuestPad => _allowsAction is not null;

    /// <summary>Where the files of this pad are, when they are not on this computer; null on the user's own pads.</summary>
    public string? FilesElsewhereText
    {
        get => _filesElsewhereText;
        set
        {
            if (SetProperty(ref _filesElsewhereText, value))
            {
                Items.OfType<FileElementViewModel>().ToList().ForEach(f => f.NotifyFilePlace());
            }
        }
    }

    /// <summary>Makes this the board of a guest: only actions for which <paramref name="allows"/> is true are offered, submenus included.</summary>
    internal void ShowAsGuest(Func<ActionDescriptor, bool> allows) => _allowsAction = allows;

    /// <summary>The pad looks different now; nothing is stored, and the cards stay as they are on the screen.</summary>
    internal void ShowBackground(string? style) => CanvasBackgroundStyle = string.IsNullOrWhiteSpace(style) ? "Doodle" : style;

    /// <summary>Shows who types in which card. Those cards take no input here, so they are not selected either.</summary>
    internal void ShowHolds(Func<Guid, string?> holder)
    {
        foreach (CanvasItemViewModel item in Items)
        {
            item.HeldBy = holder(item.Id);
        }

        if (PrimarySelectedItem is { IsHeld: true })
        {
            PrimarySelectedItem = Items.LastOrDefault(i => i.IsSelected);
        }

        OnPropertyChanged(nameof(HasSelection));
        ((AsyncRelayCommand)DeleteSelectedCommand).NotifyCanExecuteChanged();
    }

    internal IReadOnlyList<ActionDescriptor> LimitActions(IReadOnlyList<ActionDescriptor> actions) =>
        HidesAction is { } hides ? [.. actions.Where(a => !hides(a))]
        : _allowsAction is not { } allows ? actions
        : [.. actions.Where(a => !a.RequiresAi && allows(a)).Select(a => a.HasChildren ? a with { Children = LimitActions(a.ResolveChildren()), LazyChildren = null } : a)];
}
