using System.ComponentModel;
using System.IO;
using System.Windows;
using Maswadda.App.Services;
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

    /// <summary>
    /// Closes without asking (the app is exiting). The draft folder is deleted now; a staging copy, or a draft that could
    /// not be deleted in time, is removed at the next start.
    /// </summary>
    public void CloseWithoutPrompt()
    {
        _closeConfirmed = true;
        Close();
        Task.WaitAny([_viewModel.DraftCleanup], TimeSpan.FromSeconds(3));
    }

    private async void OnBrowseFolderClick(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFolderDialog
        {
            Title = "Choose the project folder",
            Multiselect = false
        };
        if (await QuickDisk.FolderExistsAsync(_viewModel.TargetFolder))
        {
            dialog.InitialDirectory = _viewModel.TargetFolder;
        }

        if (dialog.ShowDialog(this) == true)
        {
            _viewModel.TargetFolder = dialog.FolderName;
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
