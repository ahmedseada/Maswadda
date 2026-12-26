using System.Windows.Input;
using Maswadda.App.Elements;
using Maswadda.Application.Elements;

namespace Maswadda.App.ViewModels;

/// <summary>Format, beside Clear in every card's header: tidies the content without changing what it says.</summary>
public abstract partial class CanvasItemViewModel
{
    private ICommand? _formatContentCommand;

    /// <summary>The text that was tried last, and what came of it.</summary>
    private (string Text, TidyResult Result)? _tried;

    /// <summary>Tidies this card only, also when others are selected too.</summary>
    public ICommand FormatContentCommand => _formatContentCommand ??= new AsyncRelayCommand(
        () => Host?.FormatElementAsync(this) ?? Task.CompletedTask,
        onError: ex => Notifications.ReportCrash($"Format {Definition.DisplayName}", ex));

    /// <summary>Whether this kind of card has something to lay out; the button hides without it.</summary>
    public virtual bool CanFormat => false;

    /// <summary>False only when it is known that Format would change nothing. A mistake in the content keeps it on: the click names it.</summary>
    public bool HasFormat => CanFormat && !IsHeld && !(IsTried && _tried!.Value.Result.Text == _tried.Value.Text);

    public string FormatToolTip => HasFormat
        ? $"Tidy up this card's content ({Actions.ShortcutCatalog.KeysOf(Actions.ShortcutCatalog.Format)})"
        : _tried?.Result.Note is { } note && IsTried ? $"Tidy up this card's content: nothing to do. {note}" : "Tidy up this card's content: it is tidy already";

    /// <summary>True when a program outside Maswadda may do the work: then it is not tried before the click.</summary>
    protected virtual bool FormatsWithProgram => false;

    /// <summary>The stored text, tidied. It runs away from the UI thread, so it must read nothing of this view model.</summary>
    protected virtual TidyResult Tidy(string text) => new(text);

    /// <summary>Override when the work needs the view model or a program.</summary>
    protected virtual Task<TidyResult> TidyAsync(string text, CancellationToken ct) => Task.Run(() => Tidy(text), ct);

    /// <summary>For <see cref="Tidy"/> of an element with a core: changes the core made of the text and stores it again.</summary>
    protected static TidyResult TidyCore<TCore>(TCore core, string text, Func<TCore, string?> change)
        where TCore : IPersistedElementCore
    {
        string before = core.Save();
        string? note = change(core);
        string after = core.Save();
        return new TidyResult(after == before ? text : after, note);
    }

    internal async Task<TidyResult> TryFormatAsync(CancellationToken ct = default)
    {
        string text = Model.TextContent ?? string.Empty;
        TidyResult result = await TidyAsync(text, ct);
        _tried = (text, result);
        NotifyFormatState();
        return result;
    }

    /// <summary>Puts the tidied text in the card. The host saves the model.</summary>
    internal void ApplyFormat(string text, DateTimeOffset now)
    {
        Model.UpdateText(text, now);
        RefreshFromModel();
        _tried = (text, new TidyResult(text));
        NotifyContentState();
    }

    /// <summary>The same text may be laid out in another way now, for example in another language.</summary>
    protected void ForgetFormat()
    {
        _tried = null;
        NotifyFormatState();
    }

    private bool IsTried => _tried is { } tried && tried.Text == (Model.TextContent ?? string.Empty) && !HasUnsavedEdits;

    private void NotifyFormatState()
    {
        OnPropertyChanged(nameof(HasFormat));
        OnPropertyChanged(nameof(FormatToolTip));
    }

    /// <summary>Finds out whether there is something to do, while the header's buttons show.</summary>
    private async Task LookAtFormatAsync()
    {
        try
        {
            if (CanFormat && !IsHeld && !FormatsWithProgram && !IsTried && !HasUnsavedEdits)
            {
                await TryFormatAsync();
            }
        }
        catch (Exception ex)
        {
            Notifications.ReportCrash($"Format {Definition.DisplayName}", ex);
        }
    }
}
