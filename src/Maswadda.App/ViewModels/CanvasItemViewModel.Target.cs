using System.Windows.Input;
using Maswadda.App.Actions;
using Maswadda.App.Services;

namespace Maswadda.App.ViewModels;

/// <summary>
/// A card that shows something from outside (a picture, an app, a pad…) is placed empty and then asks what it shows: with its
/// button, a drop or a paste (<c>Elements/EmptyCard.xaml</c>).
/// </summary>
public abstract partial class CanvasItemViewModel
{
    private string? _emptyNotice;
    private ICommand? _chooseCommand;
    private ICommand? _useFileCommand;

    /// <summary>True while the card is empty and can be given what it shows; never on another person's pad.</summary>
    public bool AsksForTarget => NeedsTarget && (Host as BoardViewModel)?.IsGuestPad != true;

    /// <summary>True for such a card while it shows nothing.</summary>
    protected virtual bool NeedsTarget => false;

    /// <summary>The button of the empty card ("Choose image…").</summary>
    public virtual string ChooseLabel => "Choose…";

    /// <summary>The other ways to fill it.</summary>
    public virtual string? ChooseHint => null;

    /// <summary>What happens with the last thing chosen, dropped or pasted, or what was wrong with it.</summary>
    public string? EmptyNotice { get => _emptyNotice; protected set => SetProperty(ref _emptyNotice, value); }

    public ICommand ChooseCommand => _chooseCommand ??= new AsyncRelayCommand(ChooseAsync, onError: ex => Notifications.ReportCrash(ChooseLabel, ex));

    /// <summary>Gets the path that was dropped on the empty card; null when the element takes no drop.</summary>
    public ICommand? UseFileCommand => !AsksForTarget || !TakesDrop ? null
        : _useFileCommand ??= new AsyncRelayCommand<string>(path => path is null ? Task.CompletedTask : UseFileAsync(path), onError: ex => Notifications.ReportCrash(ChooseLabel, ex));

    protected virtual bool TakesDrop => true;

    protected virtual Task ChooseAsync() => Task.CompletedTask;

    protected virtual Task UseFileAsync(string path) => Task.CompletedTask;

    /// <summary>The empty card's "Choose…" in its menus.</summary>
    protected void AddChooseAction(ActionList actions)
    {
        ArgumentNullException.ThrowIfNull(actions);
        if (AsksForTarget)
        {
            actions.Add("card.choose", ChooseLabel, ChooseCommand, ActionGroups.Open, 0, ActionPlacement.Popover | ActionPlacement.ContextMenu | ActionPlacement.CommandPalette, iconKey: "IconAttach");
        }
    }

    protected void NotifyTarget()
    {
        OnPropertyChanged(nameof(AsksForTarget));
        OnPropertyChanged(nameof(UseFileCommand));
        OnPropertyChanged(nameof(CanPreviewInApp));
    }
}
