using System.Windows;
using Maswadda.App.ViewModels;
using Maswadda.Application.Ports;
using Maswadda.Application.Variables;

namespace Maswadda.App.Variables;

/// <summary>Opens the one Variables window from the pad's menu, the command palette and a text selection on a card.</summary>
public sealed class VariablesHost(MainViewModel main, PadVariables store, INotificationCenter notifications)
{
    private MainWindow? _mainWindow;
    private VariablesWindow? _window;
    private VariablesViewModel? _viewModel;

    public void Attach(MainWindow mainWindow)
    {
        ArgumentNullException.ThrowIfNull(mainWindow);
        _mainWindow = mainWindow;
        VariableOffer.Register();
        mainWindow.VariablesButton.Click += (_, _) => Open();
        main.CommandEntryProviders.Add(CommandEntries);
        main.Board.NewVariable = value => Open().NewFromSelectionAsync(value);
    }

    public IEnumerable<QuickOpenEntry> CommandEntries() =>
    [
        new QuickOpenEntry(QuickOpenKind.Command, "CMD", "Variables", "Names for values you use on several cards, written {{name}}", null, () => Open())
        {
            Group = QuickOpenViewModel.CommandsGroup
        }
    ];

    private VariablesViewModel Open()
    {
        if (_window is null || _viewModel is null)
        {
            _viewModel = new VariablesViewModel(store, main.Board, ex => notifications.ReportCrash("Variables", ex));
            _window = new VariablesWindow(_viewModel) { Owner = _mainWindow };
            _window.Closed += (_, _) => _window = null;
            _window.Show();
        }
        else
        {
            if (_window.WindowState == WindowState.Minimized)
            {
                _window.WindowState = WindowState.Normal;
            }

            _window.Activate();
        }

        return _viewModel;
    }
}
