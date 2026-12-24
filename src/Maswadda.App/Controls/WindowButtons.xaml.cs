using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace Maswadda.App.Controls;

/// <summary>
/// Minimize, maximize / restore and close for the window this control is in: the one set of caption buttons for the main
/// window and every window with <c>ThemedWindowStyle</c>. A window that cannot be resized only shows Close.
/// </summary>
public partial class WindowButtons : UserControl
{
    public static readonly DependencyProperty CloseToolTipProperty = DependencyProperty.Register(
        nameof(CloseToolTip), typeof(string), typeof(WindowButtons), new PropertyMetadata("Close"));

    private Window? _window;

    public WindowButtons()
    {
        InitializeComponent();
        Loaded += (_, _) => Attach(Window.GetWindow(this));
        Unloaded += (_, _) => Attach(null);
    }

    public string CloseToolTip
    {
        get => (string)GetValue(CloseToolTipProperty);
        set => SetValue(CloseToolTipProperty, value);
    }

    private void Attach(Window? window)
    {
        if (_window is not null)
        {
            _window.StateChanged -= OnWindowStateChanged;
        }

        _window = window;
        if (window is null)
        {
            return;
        }

        window.StateChanged += OnWindowStateChanged;
        MinimizeButton.Visibility = window.ResizeMode == ResizeMode.NoResize ? Visibility.Collapsed : Visibility.Visible;
        MaximizeRestoreButton.Visibility = window.ResizeMode is ResizeMode.NoResize or ResizeMode.CanMinimize ? Visibility.Collapsed : Visibility.Visible;
        ShowState();
    }

    private void OnWindowStateChanged(object? sender, EventArgs e) => ShowState();

    private void ShowState() =>
        MaximizeRestoreIcon.Data = (Geometry)FindResource(_window?.WindowState == WindowState.Maximized ? "IconRestore" : "IconMax");

    private void OnMinimizeClick(object sender, RoutedEventArgs e)
    {
        if (_window is not null)
        {
            _window.WindowState = WindowState.Minimized;
        }
    }

    private void OnMaximizeRestoreClick(object sender, RoutedEventArgs e)
    {
        if (_window is not null)
        {
            _window.WindowState = _window.WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;
        }
    }

    private void OnCloseClick(object sender, RoutedEventArgs e) => _window?.Close();
}
