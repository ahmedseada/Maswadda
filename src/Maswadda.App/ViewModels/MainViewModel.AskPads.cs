using Maswadda.App.AskPads;

namespace Maswadda.App.ViewModels;

/// <summary>The "Ask my pads" panel's place in the shell: Quick Open's row, the palette, and going to a source card.</summary>
public sealed partial class MainViewModel
{
    /// <summary>Questions over every pad (null in tests that do not wire it).</summary>
    public AskPadsViewModel? AskPads { get; private set; }

    private void InitializeAskPads(AskPadsViewModel? askPads)
    {
        AskPads = askPads;
        if (askPads is not null)
        {
            askPads.AttachShell(id => Boards.FirstOrDefault(b => b.Id == id)?.Title, OpenCardSafeAsync);
            EscapeHandlers.Add(askPads.CloseOnEscape);
        }
    }

    /// <summary>Quick Open's "Ask my pads" action; null while AI is off.</summary>
    private Action<string>? AskPadsAction =>
        AskPads is { } ask && _settingsService.Current.EnableAiFeatures ? question => _ = ask.AskAsync(question) : null;
}
