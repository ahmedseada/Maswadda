using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Maswadda.App.ViewModels;

namespace Maswadda.App.Controls;

/// <summary>Settings → Voice input (self-contained: it binds to <see cref="VoiceSettingsViewModel"/>, not the drawer's view model).</summary>
public partial class VoiceSettingsPanel : UserControl
{
    public VoiceSettingsPanel()
    {
        InitializeComponent();
        // Not the drawer's view model: bind to the voice settings explicitly.
        Loaded += (_, _) =>
        {
            if (SharedViewModel is not null)
            {
                DataContext = SharedViewModel;
            }
        };
    }

    /// <summary>The voice settings view model, set once at startup by the main window.</summary>
    public static VoiceSettingsViewModel? SharedViewModel { get; set; }

    private void OnHotkeyBoxKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter && DataContext is VoiceSettingsViewModel vm)
        {
            vm.ApplyHotkeyCommand.Execute(null);
            e.Handled = true;
        }
    }

    private void OnHotkeyBoxLostFocus(object sender, RoutedEventArgs e)
    {
        if (DataContext is VoiceSettingsViewModel vm)
        {
            vm.ApplyHotkeyCommand.Execute(null);
        }
    }
}
