using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace Maswadda.App.Voice;

/// <summary>
/// Hosts the voice experiences over the canvas, reports the canvas size to the tour, and binds <see cref="VoiceCommands"/>
/// on the main window so the card menu, the popup and any other surface can raise them.
/// </summary>
public partial class VoiceExperiencesHost : UserControl
{
    private Window? _window;
    private IReadOnlyList<CommandBinding> _bindings = [];

    public VoiceExperiencesHost()
    {
        InitializeComponent();
        Loaded += (_, _) => AttachBindings();
        Unloaded += (_, _) => DetachBindings();
        DataContextChanged += (_, _) =>
        {
            DetachBindings();
            AttachBindings();
            ReportSize();
        };
    }

    private void OnSizeChanged(object sender, SizeChangedEventArgs e) => ReportSize();

    private void ReportSize()
    {
        if (DataContext is VoiceExperiencesViewModel voice && ActualWidth > 0 && ActualHeight > 0)
        {
            voice.Tour.UpdateViewportSize(ActualWidth, ActualHeight);
        }
    }

    private void AttachBindings()
    {
        if (!IsLoaded || DataContext is not VoiceExperiencesViewModel voice || Window.GetWindow(this) is not { } window)
        {
            return;
        }

        _window = window;
        _bindings = voice.CreateCommandBindings();
        foreach (CommandBinding binding in _bindings)
        {
            window.CommandBindings.Add(binding);
        }

        ReportSize();
    }

    private void DetachBindings()
    {
        if (_window is not null)
        {
            foreach (CommandBinding binding in _bindings)
            {
                _window.CommandBindings.Remove(binding);
            }
        }

        _window = null;
        _bindings = [];
    }
}
