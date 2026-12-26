using System.ComponentModel;
using System.IO;
using System.Windows.Input;
using Maswadda.App.Terminal;
using Maswadda.App.ViewModels;
using Maswadda.Application.Ports;
using Microsoft.Win32;

namespace Maswadda.App.ProjectFolders;

/// <summary>
/// The open pad's linked project folder: its section in Pad ▾, its sign on the toolbar, and linking any pad from the
/// sidebar. It only reads the folder (does it exist, which git branch), away from the UI thread.
/// </summary>
public sealed class PadProjectFolderViewModel : ObservableObject, IDisposable
{
    private readonly BoardViewModel _board;
    private readonly IShellLauncherPort _shell;
    private readonly INotificationCenter? _notifications;
    private readonly AsyncRelayCommand _open;
    private readonly AsyncRelayCommand _unlink;
    private string _typedPath = string.Empty;
    private string? _problem;
    private string? _branch;
    private bool _isMissing;
    private int _reading;

    public PadProjectFolderViewModel(BoardViewModel board, IShellLauncherPort shell, INotificationCenter? notifications = null)
    {
        _board = board;
        _shell = shell;
        _notifications = notifications;
        ChooseCommand = new AsyncRelayCommand(() => ChooseAsync(_board.ActiveBoard?.Id, FolderPath), onError: Report);
        LinkTypedCommand = new AsyncRelayCommand(LinkTypedAsync, onError: Report);
        _open = new AsyncRelayCommand(OpenAsync, () => HasFolder && !IsMissing, Report);
        _unlink = new AsyncRelayCommand(UnlinkAsync, () => HasFolder, Report);
        _board.PropertyChanged += OnBoardPropertyChanged;
        LastRead = ReadFolderAsync();
    }

    /// <summary>Asks for a folder (parameters: title and start folder). Tests replace it.</summary>
    public Func<string, string?, string?> PickFolder { get; set; } = static (title, start) =>
    {
        var dialog = new OpenFolderDialog { Title = title, InitialDirectory = start ?? string.Empty };
        return dialog.ShowDialog() == true && !string.IsNullOrWhiteSpace(dialog.FolderName) ? dialog.FolderName : null;
    };

    public ICommand ChooseCommand { get; }

    public ICommand LinkTypedCommand { get; }

    public ICommand OpenCommand => _open;

    public ICommand UnlinkCommand => _unlink;

    public string? FolderPath => _board.ProjectFolder;

    public bool HasFolder => FolderPath is not null;

    public string Name => TerminalPaths.LeafName(FolderPath);

    /// <summary>The git branch checked out in the folder; null when it is not in a repository.</summary>
    public string? Branch { get => _branch; private set => SetProperty(ref _branch, value); }

    /// <summary>The linked folder no longer exists. The link is kept, but no feature uses it.</summary>
    public bool IsMissing { get => _isMissing; private set => SetProperty(ref _isMissing, value); }

    public string ToolTip => IsMissing
        ? $"{FolderPath}\nThis folder was not found, so it is not used. Click to change it."
        : $"{FolderPath}{(Branch is null ? string.Empty : $"\nGit branch: {Branch}")}\nThis pad's project folder: the default for Send to Agent, the code and test writers, the Checker and new terminals.";

    public string ChooseLabel => HasFolder ? "Change folder…" : "Choose folder…";

    /// <summary>The path typed or pasted in Pad ▾.</summary>
    public string TypedPath
    {
        get => _typedPath;
        set
        {
            if (SetProperty(ref _typedPath, value ?? string.Empty))
            {
                Problem = null;
            }
        }
    }

    /// <summary>Why the typed path was not linked.</summary>
    public string? Problem { get => _problem; private set => SetProperty(ref _problem, value); }

    /// <summary>The last look at the folder on disk (tests wait for it).</summary>
    public Task LastRead { get; private set; }

    /// <summary>Looks again: the folder can be moved, or another branch checked out, while the pad stays open.</summary>
    public void Refresh() => LastRead = ReadFolderAsync();

    /// <summary>Asks for a folder and links it to the pad (the open one or another).</summary>
    public async Task<bool> ChooseAsync(Guid? padId, string? current)
    {
        if (padId is not { } id || PickFolder("Choose this pad's project folder", ProjectFolderOrder.Existing([current]).FirstOrDefault()) is not { } picked)
        {
            return false;
        }

        (string? folder, string? problem) = await Task.Run(() => ProjectFolderText.Read(picked));
        if (folder is null)
        {
            _notifications?.Publish("Project Folder", problem!, ToastSeverity.Warning);
            return false;
        }

        await _board.SetProjectFolderAsync(id, folder);
        return true;
    }

    private async Task LinkTypedAsync()
    {
        if (_board.ActiveBoard?.Id is not { } id)
        {
            return;
        }

        string typed = TypedPath;
        (string? folder, string? problem) = await Task.Run(() => ProjectFolderText.Read(typed));
        if (folder is null)
        {
            Problem = problem;
            return;
        }

        await _board.SetProjectFolderAsync(id, folder);
        TypedPath = string.Empty;
    }

    private async Task OpenAsync()
    {
        if (FolderPath is { } folder && !await Task.Run(() => Directory.Exists(folder) && _shell.OpenInDefaultApp(folder)))
        {
            _notifications?.Publish("Project Folder", $"This folder could not be opened: {folder}", ToastSeverity.Warning);
            Refresh();
        }
    }

    private async Task UnlinkAsync()
    {
        if (_board.ActiveBoard?.Id is { } id)
        {
            await _board.SetProjectFolderAsync(id, null);
        }
    }

    private void OnBoardPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName != nameof(BoardViewModel.ProjectFolder))
        {
            return;
        }

        TypedPath = string.Empty;
        Problem = null;
        IsMissing = false;
        Branch = null;
        NotifyFolder();
        Refresh();
    }

    private async Task ReadFolderAsync()
    {
        int reading = ++_reading;
        string? folder = FolderPath;
        (bool exists, string? branch) = folder is null
            ? (true, null)
            : await Task.Run(() => Directory.Exists(folder) ? (true, GitBranchResolver.TryGetBranch(folder)) : (false, null));
        if (reading == _reading)
        {
            IsMissing = !exists;
            Branch = branch;
            NotifyFolder();
        }
    }

    private void NotifyFolder()
    {
        OnPropertyChanged(nameof(FolderPath));
        OnPropertyChanged(nameof(HasFolder));
        OnPropertyChanged(nameof(Name));
        OnPropertyChanged(nameof(ToolTip));
        OnPropertyChanged(nameof(ChooseLabel));
        _open.NotifyCanExecuteChanged();
        _unlink.NotifyCanExecuteChanged();
    }

    private void Report(Exception ex) => _notifications?.ReportCrash("Project Folder", ex);

    public void Dispose() => _board.PropertyChanged -= OnBoardPropertyChanged;
}
