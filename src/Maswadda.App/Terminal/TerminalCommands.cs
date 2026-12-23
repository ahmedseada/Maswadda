using System.Windows.Input;

namespace Maswadda.App.Terminal;

/// <summary>
/// Routed commands other parts of the UI use to reach the terminal without a reference to it: raise them on any
/// element inside the main window (e.g. <c>TerminalCommands.OpenFolder.Execute(path, this)</c>) and the window's
/// <see cref="TerminalPanelHost"/> handles them.
/// </summary>
public static class TerminalCommands
{
    /// <summary>Opens a new terminal tab in the folder given as the command parameter.</summary>
    public static readonly RoutedUICommand OpenFolder =
        new("Open in Terminal", nameof(OpenFolder), typeof(TerminalCommands));

    /// <summary>Shows or hides the terminal panel.</summary>
    public static readonly RoutedUICommand TogglePanel =
        new("Toggle Terminal", nameof(TogglePanel), typeof(TerminalCommands));
}
