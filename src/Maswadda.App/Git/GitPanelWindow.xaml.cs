using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Microsoft.Win32;

namespace Maswadda.App.Git;

/// <summary>The Git window. Closing it stops the model and the watching; the typed message is kept.</summary>
public partial class GitPanelWindow : Window
{
    private readonly GitPanelViewModel _viewModel;

    public GitPanelWindow(GitPanelViewModel viewModel)
    {
        _viewModel = viewModel ?? throw new ArgumentNullException(nameof(viewModel));
        InitializeComponent();
        DataContext = viewModel;
        StateChanged += (_, _) => viewModel.SetHidden(WindowState == WindowState.Minimized);
        Closed += (_, _) => viewModel.Pause();
    }

    protected override void OnPreviewKeyDown(KeyEventArgs e)
    {
        ArgumentNullException.ThrowIfNull(e);
        if (Keyboard.Modifiers == ModifierKeys.Control && (e.Key is Key.D1 or Key.D2))
        {
            _viewModel.ShowsHistory = e.Key == Key.D2;
            e.Handled = true;
        }

        base.OnPreviewKeyDown(e);
    }

    private void OnFileKey(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Space && (sender as ListBox)?.SelectedItem is GitFileRow row)
        {
            (row.IsStaged ? _viewModel.UnstageCommand : _viewModel.StageCommand).Execute(row);
            e.Handled = true;
        }
    }

    private void OnChooseFolder(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFolderDialog { Title = "Folder of a git repository", Multiselect = false, InitialDirectory = _viewModel.Folder ?? string.Empty };
        if (dialog.ShowDialog(this) == true)
        {
            _ = _viewModel.OpenAsync(dialog.FolderName);
        }
    }
}
