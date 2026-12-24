using System.Windows;
using Microsoft.Win32;

namespace Maswadda.App.ClaudeCode;

/// <summary>Shows the agent, the project folder and the prompt before anything starts (<see cref="SendToClaudeCodeViewModel"/>).</summary>
public partial class SendToClaudeCodeWindow : Window
{
    private readonly SendToClaudeCodeViewModel _viewModel;

    public SendToClaudeCodeWindow(SendToClaudeCodeViewModel viewModel)
    {
        InitializeComponent();
        _viewModel = viewModel;
        DataContext = viewModel;
        viewModel.CloseRequested += (_, _) => Close();
        Loaded += (_, _) => viewModel.Start();
        Closed += (_, _) => viewModel.Stop();
    }

    private void OnBrowseClick(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFolderDialog { Title = "Project folder for the agent", Multiselect = false };
        if (_viewModel.SelectedFolder is { Length: > 0 } folder)
        {
            dialog.InitialDirectory = folder;
        }

        if (dialog.ShowDialog(this) == true)
        {
            _viewModel.AddFolder(dialog.FolderName);
        }
    }
}
