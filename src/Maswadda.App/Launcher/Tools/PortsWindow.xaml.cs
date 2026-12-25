using System.Windows;
using System.Windows.Input;

namespace Maswadda.App.Launcher.Tools;

/// <summary>The Ports window. Closing it answers an open question with no.</summary>
public partial class PortsWindow : Window
{
    private readonly PortsViewModel _viewModel;

    public PortsWindow(PortsViewModel viewModel)
    {
        _viewModel = viewModel ?? throw new ArgumentNullException(nameof(viewModel));
        InitializeComponent();
        DataContext = viewModel;
        Loaded += (_, _) => FilterBox.Focus();
        Closed += (_, _) => viewModel.CancelQuestion();
    }

    protected override void OnPreviewKeyDown(KeyEventArgs e)
    {
        ArgumentNullException.ThrowIfNull(e);
        if (e.Key == Key.F && Keyboard.Modifiers == ModifierKeys.Control)
        {
            FilterBox.Focus();
            FilterBox.SelectAll();
            e.Handled = true;
        }

        base.OnPreviewKeyDown(e);
    }

    private void OnListKey(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Delete && _viewModel.FreeCommand.CanExecute(null))
        {
            _viewModel.FreeCommand.Execute(null);
            e.Handled = true;
        }
    }
}
