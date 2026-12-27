using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Maswadda.App.ViewModels.Ai;

namespace Maswadda.App.Controls.Ai;

/// <summary>The gear beside the model of a chat, and its panel.</summary>
public partial class ChatModelSettings : UserControl
{
    private bool _isPicking;

    public ChatModelSettings() => InitializeComponent();

    private void OnGear(object sender, RoutedEventArgs e) => Panel.IsOpen = true;

    private void OnOpened(object? sender, EventArgs e)
    {
        Gear.IsHitTestVisible = false; // the click that closes the panel must not open it again
        if (!_isPicking)
        {
            Run(async settings =>
            {
                Task opening = settings.OpenAsync();
                _ = Body.MoveFocus(new TraversalRequest(FocusNavigationDirection.First));
                await opening;
            });
        }
    }

    private void OnClosed(object? sender, EventArgs e)
    {
        _ = Dispatcher.BeginInvoke(() => Gear.IsHitTestVisible = true);
        if (!_isPicking)
        {
            Run(settings => settings.CloseAsync());
        }
    }

    private void OnKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            e.Handled = true;
            Panel.IsOpen = false;
            Gear.Focus();
        }
        else if (e.Key == Key.Enter && e.OriginalSource is TextBox)
        {
            e.Handled = true;
            Run(settings => settings.SaveAnswersAsync());
        }
    }

    private void OnNumberLeft(object sender, KeyboardFocusChangedEventArgs e) => Run(settings => settings.SaveAnswersAsync());

    // The window that asks for a folder closes the panel, which comes back as it was.
    private void OnPickFolder(object sender, RoutedEventArgs e)
    {
        _isPicking = true;
        try
        {
            (DataContext as ChatModelSettingsViewModel)?.PickFolderCommand.Execute(null);
            Panel.IsOpen = true;
        }
        finally
        {
            _isPicking = false;
        }
    }

    private async void Run(Func<ChatModelSettingsViewModel, Task> action)
    {
        try
        {
            await (DataContext is ChatModelSettingsViewModel settings ? action(settings) : Task.CompletedTask);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            System.Diagnostics.Trace.TraceWarning($"The settings of the model could not do that: {ex}");
        }
    }
}
