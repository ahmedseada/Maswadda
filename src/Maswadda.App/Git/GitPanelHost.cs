using System.Windows;
using Maswadda.App.Actions;
using Maswadda.App.Elements;
using Maswadda.App.ProjectFolders;
using Maswadda.App.ViewModels;
using Maswadda.Application.CodeHelp;
using Maswadda.Application.Git;
using Maswadda.Application.Ports;
using Maswadda.App.Validation;

namespace Maswadda.App.Git;

/// <summary>Opens the one Git window from the toolbar, the command palette and Folder cards.</summary>
public sealed class GitPanelHost(MainViewModel main, FolderChangesReader reader, ICodeHelpPort port, IUiDeliveryBus bus, ISettingsService settings) : ICardActionProvider, IDisposable
{
    public const string ActionId = "git.open";

    // Its own runner: what the rest of the app may run does not grow by what this window needs.
    private readonly GitPanelViewModel _viewModel = new(
        new GitRepository(new ProcessSandboxedCommandRunner(GitPanelAllowlist.Create())), reader, port, bus, () => settings.Current.EnableAiFeatures);

    private MainWindow? _mainWindow;
    private GitPanelWindow? _window;

    public void Attach(MainWindow mainWindow)
    {
        ArgumentNullException.ThrowIfNull(mainWindow);
        _mainWindow = mainWindow;
        mainWindow.GitButton.Click += (_, _) => Open(FolderNow());
        main.CommandEntryProviders.Add(CommandEntries);
        main.Board.CardActionProviders.Add(this);
    }

    public IEnumerable<QuickOpenEntry> CommandEntries() =>
    [
        new QuickOpenEntry(QuickOpenKind.Command, "CMD", "Open Git", "See what changed, stage and commit it, and look at the history", null, () => Open(FolderNow()))
        {
            Group = QuickOpenViewModel.CommandsGroup
        }
    ];

    public void ContributeCardActions(CanvasItemViewModel element, ActionList actions, ElementActionContext context)
    {
        ArgumentNullException.ThrowIfNull(element);
        ArgumentNullException.ThrowIfNull(actions);
        if (element is FolderShortcutElementViewModel)
        {
            actions.Add(
                ActionId, "Git: Changes and History…", new RelayCommand(() => Open(ProjectFolderOrder.PathOf(element))), ActionGroups.Open, 40,
                ActionPlacement.ContextMenu | ActionPlacement.CommandPalette, toolTip: "See what changed in this folder, stage and commit it, and look at the history");
        }
    }

    public void Dispose() => _viewModel.Dispose();

    /// <summary>The selected Folder card's folder, else the pad's project folder.</summary>
    private string? FolderNow() =>
        main.Board.PrimarySelectedItem is { IsFolderShortcutCard: true } card && ProjectFolderOrder.PathOf(card) is { } path ? path : ProjectFolderOrder.PadFolder(main.Board);

    private void Open(string? folder)
    {
        if (_window is null)
        {
            _window = new GitPanelWindow(_viewModel) { Owner = _mainWindow };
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

        // With no folder to offer, the one that is open stays.
        _ = _viewModel.OpenAsync(folder ?? _viewModel.Folder);
    }
}
