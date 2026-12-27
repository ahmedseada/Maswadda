using System.Windows.Input;
using Maswadda.App.Elements;
using Maswadda.Application.Elements;

namespace Maswadda.App.ViewModels;

/// <summary>What every card's header offers for its content: Clear, which puts it back to what a new card has.</summary>
public abstract partial class CanvasItemViewModel
{
    private ICommand? _clearContentCommand;

    /// <summary>Asks, then clears this card only, also when others are selected too.</summary>
    public ICommand ClearContentCommand => _clearContentCommand ??= new AsyncRelayCommand(
        () => Host?.ClearElementAsync(this) ?? Task.CompletedTask,
        onError: ex => Notifications.ReportCrash($"Clear {Definition.DisplayName}", ex));

    /// <summary>What ends when this card is deleted, as a sentence for the question; null when nothing does.</summary>
    internal virtual string? EndsWhenDeleted => null;

    /// <summary>False when the card is only a file, a shortcut or a door: there is no content of its own to clear.</summary>
    public virtual bool CanClear => !Definition.Has(ElementCapabilities.FileBacked) || CanEditCaption;

    /// <summary>True when Clear would change something. It is asked while the header's buttons show.</summary>
    public bool HasContent => CanClear && !IsHeld && HasOwnContent;

    public string ClearToolTip => HasContent ? "Clear this card's content" : "Clear this card's content: it is empty already";

    /// <summary>Whether the content differs from a new card's. Default: compares what would be stored.</summary>
    protected virtual bool HasOwnContent =>
        !SameContent((Core as IPersistedElementCore)?.Save() ?? TextContent, Definition.LoadCore(EmptyContent)?.Save() ?? EmptyContent);

    /// <summary>The stored text of a cleared card. Override to keep what is a choice of the card's look, such as a shape.</summary>
    protected virtual string? EmptyContent => Definition.InitialContent;

    /// <summary>What Clear takes away, for the question: "its 3 tasks". Never a secret, and never more than names and counts.</summary>
    protected virtual string ContentName => "its content";

    /// <summary>What the user may fear for and Clear leaves alone, as a sentence; null when the question says enough.</summary>
    protected virtual string? ClearNote => null;

    /// <summary>The question before a clear.</summary>
    internal string ClearQuestion =>
        $"{char.ToUpper(ContentName[0], System.Globalization.CultureInfo.CurrentCulture)}{ContentName[1..]} will be removed. " +
        (ClearNote is { } note ? note + " " : string.Empty) +
        "The card, its title, size, colours and links stay. Ctrl+Z brings the content back.";

    /// <summary>True while something is typed that is not in the card's text yet.</summary>
    protected virtual bool HasUnsavedEdits =>
        IsEditing || TextContent != Model.TextContent || (PersistedCore is { } core && core.Save() != Definition.LoadCore(TextContent)?.Save());

    /// <summary>Something is typed here that is not saved yet.</summary>
    internal bool IsTypedIn => HasUnsavedEdits;

    /// <summary>Saves what is typed, so that an undo brings it back too.</summary>
    internal virtual Task CommitTypedAsync() => HasUnsavedEdits ? CommitEditsAsync() : Task.CompletedTask;

    /// <summary>Puts the content back to a new card's. The host saves the model.</summary>
    internal void ClearContent(DateTimeOffset now)
    {
        StopWork();
        ResetContent(now);
        RefreshFromModel();
        NotifyContentState();
    }

    /// <summary>Ends what runs on the card and drops what was only shown (an answer, a result) before it is cleared.</summary>
    protected virtual void StopWork()
    {
        _job?.Cancel();
        StopMedia();
    }

    /// <summary>Changes <see cref="Model"/> to a cleared card. Override when content is kept in another place than its text.</summary>
    protected virtual void ResetContent(DateTimeOffset now) => Model.UpdateText(EmptyContent, now);

    /// <summary>The header's buttons ask again what they can do.</summary>
    internal void NotifyContentState()
    {
        OnPropertyChanged(nameof(HasContent));
        OnPropertyChanged(nameof(ClearToolTip));
        OnPropertyChanged(nameof(CanFill));
        NotifyFormatState();
        _ = LookAtFormatAsync();
    }

    protected static string Counted(int count, string one, string many) => count == 1 ? $"its {one}" : $"its {count} {many}";

    private static bool SameContent(string? a, string? b) =>
        string.IsNullOrWhiteSpace(a) ? string.IsNullOrWhiteSpace(b) : string.Equals(a, b, StringComparison.Ordinal);
}
