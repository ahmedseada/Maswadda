using System.ComponentModel;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using Maswadda.App.ViewModels;
using Microsoft.Win32;

namespace Maswadda.App.StagedWriting;

/// <summary>The staged-changes panel: plan, per-file diffs, the Claude Code review step and Apply (see <see cref="StagedChangesViewModel"/>).</summary>
public partial class StagedChangesWindow : Window
{
    private readonly StagedChangesViewModel _viewModel;
    private bool _closeConfirmed;
    private bool _closePromptOpen;

    public StagedChangesWindow(StagedChangesViewModel viewModel, DialogViewModel dialog)
    {
        InitializeComponent();
        _viewModel = viewModel;
        DataContext = viewModel;
        DialogOverlay.DataContext = dialog;
        Closed += (_, _) => _viewModel.Dispose();
    }

    public StagedChangesViewModel ViewModel => _viewModel;

    /// <summary>Closes without asking (the app is exiting); a staging copy stays on disk and is offered for clean-up next time.</summary>
    public void CloseWithoutPrompt()
    {
        _closeConfirmed = true;
        Close();
    }

    private void OnBrowseFolderClick(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFolderDialog
        {
            Title = "Folder (repository) to change",
            Multiselect = false
        };
        if (Directory.Exists(_viewModel.TargetFolder))
        {
            dialog.InitialDirectory = _viewModel.TargetFolder;
        }

        if (dialog.ShowDialog(this) == true)
        {
            _viewModel.TargetFolder = dialog.FolderName;
        }
    }

    private void OnLiveOutputChanged(object sender, TextChangedEventArgs e)
    {
        if (sender is TextBox box)
        {
            box.ScrollToEnd();
        }
    }

    protected override async void OnClosing(CancelEventArgs e)
    {
        if (_closeConfirmed)
        {
            base.OnClosing(e);
            return;
        }

        e.Cancel = true;
        if (_closePromptOpen)
        {
            return;
        }

        _closePromptOpen = true;
        try
        {
            if (await _viewModel.ConfirmCloseAsync())
            {
                _closeConfirmed = true;
                Close();
            }
        }
        finally
        {
            _closePromptOpen = false;
        }
    }
}
