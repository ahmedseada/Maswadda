using System.Windows;
using System.Windows.Input;

namespace Maswadda.App.Giphy;

/// <summary>Floating, non-modal host window for <see cref="GiphyPickerPanel"/> (drag it by any empty area).</summary>
public partial class GiphyPickerWindow : Window
{
    public GiphyPickerWindow(GiphyPickerViewModel viewModel)
    {
        ArgumentNullException.ThrowIfNull(viewModel);
        InitializeComponent();
        DataContext = viewModel;
        Loaded += (_, _) => Panel.FocusSearch();
    }

    private void OnWindowMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ButtonState == MouseButtonState.Pressed)
        {
            try
            {
                DragMove();
            }
            catch (InvalidOperationException)
            {
                // DragMove throws if the button was released before the drag started.
            }
        }
    }
}
