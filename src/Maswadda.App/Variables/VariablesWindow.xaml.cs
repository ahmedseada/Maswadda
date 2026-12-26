using System.ComponentModel;
using System.Windows;
using System.Windows.Input;
using System.Windows.Threading;

namespace Maswadda.App.Variables;

/// <summary>The Variables window. A <see cref="System.Windows.Controls.PasswordBox"/> can't be bound, so its text is passed on here.</summary>
public partial class VariablesWindow : Window
{
    private readonly VariablesViewModel _viewModel;
    private bool _fillingSecret;

    public VariablesWindow(VariablesViewModel viewModel)
    {
        _viewModel = viewModel ?? throw new ArgumentNullException(nameof(viewModel));
        InitializeComponent();
        DataContext = viewModel;
        viewModel.PropertyChanged += OnViewModelChanged;
        viewModel.NameWanted += FocusFirst;
        Activated += (_, _) => viewModel.Refresh();
        Loaded += (_, _) => FocusFirst();
        Closed += (_, _) => viewModel.Dispose();
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        ArgumentNullException.ThrowIfNull(e);
        if (e.Key == Key.Escape)
        {
            e.Handled = true;
            if (_viewModel.Question is not null)
            {
                _viewModel.NoCommand.Execute(null);
            }
            else
            {
                Close();
            }
        }

        base.OnKeyDown(e);
    }

    /// <summary>The name, or the value when a new variable already has its name.</summary>
    private void FocusFirst() => Dispatcher.BeginInvoke(DispatcherPriority.Input, () => (_viewModel.IsNew && _viewModel.Name.Length > 0 ? ValueBox : NameBox).Focus());

    private void OnSecretTyped(object sender, RoutedEventArgs e)
    {
        if (!_fillingSecret)
        {
            _viewModel.Value = SecretBox.Password;
        }
    }

    private void OnViewModelChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(VariablesViewModel.Question) && _viewModel.Question is not null)
        {
            Dispatcher.BeginInvoke(DispatcherPriority.Input, () => YesButton.Focus());
        }
        else if (e.PropertyName == nameof(VariablesViewModel.Value))
        {
            string shown = _viewModel.IsSecret && !_viewModel.IsRevealed ? _viewModel.Value ?? string.Empty : string.Empty;
            if (SecretBox.Password != shown)
            {
                _fillingSecret = true;
                SecretBox.Password = shown;
                _fillingSecret = false;
            }
        }
    }
}
