using Maswadda.App.PadChat;

namespace Maswadda.App.ViewModels;

/// <summary>The chat beside the pad: its place in the shell.</summary>
public sealed partial class MainViewModel
{
    /// <summary>The chat panel (null in tests that do not wire it).</summary>
    public PadChatViewModel? PadChat { get; private set; }

    private void InitializePadChat(PadChatViewModel? padChat)
    {
        PadChat = padChat;
        if (padChat is null)
        {
            return;
        }

        EscapeHandlers.Add(padChat.CloseOnEscape);
        if (AskPads is { } ask)
        {
            // Both sit at the right edge: the one opened last is shown.
            padChat.PropertyChanged += (_, e) => CloseOther(e.PropertyName, padChat, ask);
            ask.PropertyChanged += (_, e) => CloseOther(e.PropertyName, ask, padChat);
        }
    }

    private static void CloseOther(string? changed, DrawerViewModelBase opened, DrawerViewModelBase other)
    {
        if (changed == nameof(DrawerViewModelBase.IsOpen) && opened.IsOpen)
        {
            other.Close();
        }
    }
}
