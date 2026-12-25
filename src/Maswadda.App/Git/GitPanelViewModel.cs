using System.IO;
using System.Windows.Input;
using Maswadda.App.ViewModels;
using Maswadda.Application.CodeHelp;
using Maswadda.Application.Git;
using Maswadda.Application.Ports;

namespace Maswadda.App.Git;

/// <summary>A changed file in one of the lists.</summary>
public sealed record GitFileRow(GitFile File, bool IsStaged)
{
    public string Name => Path.GetFileName(File.Path.TrimEnd('/')) is { Length: > 0 } name ? name : File.Path;

    public string Folder => Path.GetDirectoryName(File.Path.TrimEnd('/'))?.Replace('\\', '/') ?? string.Empty;

    public string KindText => File.Kind switch
    {
        GitFileKind.Added => "Added",
        GitFileKind.Deleted => "Deleted",
        GitFileKind.Renamed => "Renamed",
        GitFileKind.Untracked => "New",
        GitFileKind.Conflict => "Conflict",
        _ => "Changed"
    };

    public string ToolTip => File.OldPath is null ? File.Path : $"{File.OldPath} → {File.Path}";

    public override string ToString() => $"{KindText}: {ToolTip}";
}

/// <summary>A question the window asks before it goes on.</summary>
/// <param name="NoLabel">A second way to go on; null when there is only yes and cancel.</param>
public sealed record GitQuestion(string Text, string YesLabel, string? NoLabel, ICommand Yes, ICommand No, ICommand Cancel);

/// <summary>
/// The Git window: the changed files with their diffs, stage and unstage, the commit message (written by hand or by the C9
/// model) and the commit. The history is in <see cref="History"/>. Everything here runs on the UI thread, git itself does not.
/// </summary>
public sealed class GitPanelViewModel : ObservableObject, IDisposable
{
    private readonly GitRepository _git;
    private readonly FolderChangesReader _reader;
    private readonly ICodeHelpPort _port;
    private readonly IUiDeliveryBus _bus;
    private readonly Func<bool> _isAiEnabled;
    private readonly Dictionary<string, string> _drafts = new(StringComparer.OrdinalIgnoreCase);
    private GitFolderWatcher? _watcher;
    private CancellationTokenSource? _asking;
    private CancellationTokenSource _reading = new();
    private TaskCompletionSource<bool?>? _answer;
    private Task? _refreshing;
    private bool _refreshAgain;
    private bool _isStale;
    private bool _isHidden;
    private int _diffNumber;
    private string? _folder;
    private GitStatus? _status;
    private string? _problemText;
    private string? _resultText;
    private bool _resultIsBad;
    private string _message = string.Empty;
    private string? _messageNote;
    private AnswerPreview? _preview;
    private GitQuestion? _question;
    private bool _isWorking;
    private bool _showsHistory;
    private GitFileRow? _selected;
    private GitDiff? _diff;

    public GitPanelViewModel(GitRepository git, FolderChangesReader reader, ICodeHelpPort port, IUiDeliveryBus bus, Func<bool> isAiEnabled)
    {
        _git = git ?? throw new ArgumentNullException(nameof(git));
        _reader = reader ?? throw new ArgumentNullException(nameof(reader));
        _port = port ?? throw new ArgumentNullException(nameof(port));
        _bus = bus ?? throw new ArgumentNullException(nameof(bus));
        _isAiEnabled = isAiEnabled ?? throw new ArgumentNullException(nameof(isAiEnabled));
        History = new GitHistoryViewModel(git);
        RefreshCommand = new AsyncRelayCommand(() => RefreshAsync(withHistory: true), () => Folder is not null, Report, allowReentrancy: true);
        StageCommand = new AsyncRelayCommand(row => StageAsync(row as GitFileRow), _ => CanWork, Report);
        UnstageCommand = new AsyncRelayCommand(row => UnstageAsync(row as GitFileRow), _ => CanWork, Report);
        StageAllCommand = new AsyncRelayCommand(StageAllAsync, () => CanWork && NotStaged.Count > 0, Report);
        UnstageAllCommand = new AsyncRelayCommand(UnstageAllAsync, () => CanWork && Staged.Count > 0, Report);
        CommitCommand = new AsyncRelayCommand(CommitAsync, CanCommit, Report);
        GenerateCommand = new AsyncRelayCommand(GenerateAsync, () => CanWork && (Staged.Count > 0 || NotStaged.Count > 0), Report);
        StopCommand = new RelayCommand(StopModel);
    }

    public GitHistoryViewModel History { get; }

    public AsyncRelayCommand RefreshCommand { get; }
    public AsyncRelayCommand StageCommand { get; }
    public AsyncRelayCommand UnstageCommand { get; }
    public AsyncRelayCommand StageAllCommand { get; }
    public AsyncRelayCommand UnstageAllCommand { get; }
    public AsyncRelayCommand CommitCommand { get; }
    public AsyncRelayCommand GenerateCommand { get; }
    public ICommand StopCommand { get; }

    /// <summary>The folder the window was opened for.</summary>
    public string? Folder
    {
        get => _folder;
        private set
        {
            if (SetProperty(ref _folder, value))
            {
                OnPropertyChanged(nameof(FolderText));
                RefreshCommand.NotifyCanExecuteChanged();
            }
        }
    }

    public string FolderText => _status?.Location.Root ?? Folder ?? "No folder yet";

    /// <summary>The repository as last read; null when there is none to show.</summary>
    public GitStatus? Status
    {
        get => _status;
        private set
        {
            _status = value;
            foreach (string name in (string[])[nameof(Status), nameof(HasRepository), nameof(FolderText), nameof(BranchText), nameof(StateText), nameof(Staged), nameof(NotStaged),
                nameof(StagedTitle), nameof(NotStagedTitle), nameof(IsClean), nameof(OffersStageAll), nameof(OffersCommit)])
            {
                OnPropertyChanged(name);
            }

            NotifyWork();
        }
    }

    public bool HasRepository => _status is not null;

    /// <summary>Why there is no repository to show, or null.</summary>
    public string? ProblemText
    {
        get => _problemText;
        private set => SetProperty(ref _problemText, value);
    }

    public string BranchText
    {
        get
        {
            if (_status is not { } status)
            {
                return string.Empty;
            }

            string where = status.Branch ?? $"No branch (at {status.Head?[..Math.Min(8, status.Head.Length)]})";
            return status.Upstream is null ? where
                : status.Ahead is null ? $"{where} · {status.Upstream} is gone"
                : status is { Ahead: 0, Behind: 0 } ? $"{where} · same as {status.Upstream}"
                : $"{where} · {status.Ahead} ahead, {status.Behind} behind {status.Upstream}";
        }
    }

    /// <summary>What is special now (a merge, no branch, no commit yet), or null.</summary>
    public string? StateText => _status switch
    {
        null => null,
        { Operation: GitOperation.Rebase } => "A rebase is in progress. Finish it in a terminal: Maswadda does not commit during a rebase.",
        { HasConflicts: true } => "Some files have conflicts. Choose what stays in your editor and stage each of them, then commit.",
        { Operation: GitOperation.Merge } => "A merge is in progress. A commit finishes it.",
        { Operation: GitOperation.CherryPick } => "A cherry-pick is in progress. A commit finishes it.",
        { Operation: GitOperation.Revert } => "A revert is in progress. A commit finishes it.",
        { Head: null } => "This repository has no commit yet. Yours will be the first.",
        { Branch: null } => "You are not on a branch. A commit made here is easy to lose: make a branch in a terminal first.",
        _ => null
    };

    public IReadOnlyList<GitFileRow> Staged { get; private set; } = [];

    public IReadOnlyList<GitFileRow> NotStaged { get; private set; } = [];

    public string StagedTitle => $"Staged ({Staged.Count})";

    public string NotStagedTitle => $"Not staged ({NotStaged.Count})";

    public bool IsClean => HasRepository && Staged.Count == 0 && NotStaged.Count == 0;

    public GitFileRow? SelectedStaged
    {
        get => _selected is { IsStaged: true } ? _selected : null;
        set => Select(value, isStaged: true);
    }

    public GitFileRow? SelectedNotStaged
    {
        get => _selected is { IsStaged: false } ? _selected : null;
        set => Select(value, isStaged: false);
    }

    public string? DiffTitle => _selected is null ? null : $"{_selected.ToolTip} ({(_selected.IsStaged ? "staged" : "not staged")})";

    public GitDiff? Diff
    {
        get => _diff;
        private set => SetProperty(ref _diff, value);
    }

    public string Message
    {
        get => _message;
        set
        {
            if (SetProperty(ref _message, value ?? string.Empty))
            {
                CommitCommand.NotifyCanExecuteChanged();
            }
        }
    }

    /// <summary>Who wrote the message, and what it does not cover; or why there is none.</summary>
    public string? MessageNote
    {
        get => _messageNote;
        private set => SetProperty(ref _messageNote, value);
    }

    /// <summary>The message being written by the model, or null.</summary>
    public AnswerPreview? Preview
    {
        get => _preview;
        private set
        {
            if (SetProperty(ref _preview, value))
            {
                OnPropertyChanged(nameof(IsGenerating));
                OnPropertyChanged(nameof(ShowsGenerate));
                NotifyWork();
            }
        }
    }

    public bool IsGenerating => _preview is not null;

    public bool ShowsGenerate => !IsGenerating && _isAiEnabled();

    public GitQuestion? Question
    {
        get => _question;
        private set => SetProperty(ref _question, value);
    }

    /// <summary>What the last action did, or git's own message when it failed.</summary>
    public string? ResultText
    {
        get => _resultText;
        private set => SetProperty(ref _resultText, value);
    }

    public bool ResultIsBad
    {
        get => _resultIsBad;
        private set => SetProperty(ref _resultIsBad, value);
    }

    /// <summary>Git is staging or committing now.</summary>
    public bool IsWorking
    {
        get => _isWorking;
        private set
        {
            if (SetProperty(ref _isWorking, value))
            {
                NotifyWork();
            }
        }
    }

    /// <summary>With nothing staged the main button stages, and does not commit.</summary>
    public bool OffersStageAll => Staged.Count == 0 && _status is not { Operation: GitOperation.Merge, HasConflicts: false };

    public bool OffersCommit => !OffersStageAll;

    public bool ShowsHistory
    {
        get => _showsHistory;
        set
        {
            if (SetProperty(ref _showsHistory, value))
            {
                OnPropertyChanged(nameof(ShowsChanges));
                if (value && _status is not null && !History.IsLoaded)
                {
                    _ = LoadHistoryAsync();
                }
            }
        }
    }

    public bool ShowsChanges
    {
        get => !_showsHistory;
        set => ShowsHistory = !value;
    }

    private bool CanWork => HasRepository && !IsWorking && !IsGenerating && Question is null;

    /// <summary>Shows the repository of <paramref name="folder"/>; null asks the user to choose one.</summary>
    public async Task OpenAsync(string? folder)
    {
        OnPropertyChanged(nameof(ShowsGenerate));
        _isHidden = false;
        if (!string.Equals(folder, Folder, StringComparison.OrdinalIgnoreCase) || folder is null)
        {
            StopModel();
            Leave();
            Folder = folder;
            ProblemText = folder is null ? "Choose the folder of a git repository. A Folder card, or a pad with a project folder, opens here at once." : null;
        }

        if (folder is not null)
        {
            await RefreshAsync(withHistory: true);
        }
    }

    /// <summary>The window is closed: nothing is watched any more. The message stays for the next time.</summary>
    public void Pause()
    {
        StopModel();
        _answer?.TrySetResult(null);
        _watcher?.Dispose();
        _watcher = null;
    }

    /// <summary>While the window is minimized, changes are only remembered.</summary>
    public void SetHidden(bool isHidden)
    {
        _isHidden = isHidden;
        if (!isHidden && _isStale)
        {
            _ = RefreshAsync(withHistory: true);
        }
    }

    /// <summary>Reads the repository again. A call during a read makes it read once more.</summary>
    public Task RefreshAsync(bool withHistory)
    {
        if (withHistory)
        {
            History.IsStale = true;
        }

        _refreshAgain = true;
        return _refreshing ??= RefreshLoopAsync();
    }

    public void Dispose()
    {
        Pause();
        _reading.Cancel();
        _reading.Dispose();
    }

    private async Task RefreshLoopAsync()
    {
        await Task.Yield(); // so that _refreshing is set before anything finishes
        try
        {
            while (_refreshAgain && Folder is { } folder)
            {
                _refreshAgain = false;
                _isStale = false;
                CancellationToken ct = _reading.Token;
                GitResult<GitStatus> read = await Task.Run(() => _git.ReadStatusAsync(folder, ct), CancellationToken.None);
                if (!ct.IsCancellationRequested)
                {
                    await ShowAsync(read);
                }
            }
        }
        catch (OperationCanceledException)
        {
            // Another folder was chosen.
        }
        finally
        {
            _refreshing = null;
        }

        if (_refreshAgain && Folder is not null)
        {
            await RefreshAsync(withHistory: false);
        }
    }

    private async Task ShowAsync(GitResult<GitStatus> read)
    {
        if (!read.IsSuccess)
        {
            _watcher?.Dispose();
            _watcher = null;
            _selected = null;
            Staged = [];
            NotStaged = [];
            Diff = null;
            History.Clear();
            Status = null;
            NotifySelection();
            ProblemText = read.Error;
            return;
        }

        GitStatus status = read.Value!;
        bool isNew = _status is null;
        GitFileRow? selected = _selected;
        _selected = null;
        Staged = [.. status.Staged.Select(f => new GitFileRow(f, true))];
        NotStaged = [.. status.NotStaged.Select(f => new GitFileRow(f, false))];
        ProblemText = null;
        Status = status;
        if (isNew)
        {
            Message = _drafts.GetValueOrDefault(status.Location.Root, string.Empty);
        }

        _watcher ??= new GitFolderWatcher(status.Location, OnFolderChanged);
        if (Message.Length == 0 && status.Operation is GitOperation.Merge or GitOperation.CherryPick or GitOperation.Revert
            && await GitRepository.ReadPreparedMessageAsync(status.Location) is { } prepared && Message.Length == 0)
        {
            Message = prepared;
        }

        // The same file stays open; one that was just staged stays open in the other list.
        _selected = selected is null ? null
            : Staged.Concat(NotStaged).FirstOrDefault(r => r.File.Path == selected.File.Path && r.IsStaged == selected.IsStaged)
              ?? Staged.Concat(NotStaged).FirstOrDefault(r => r.File.Path == selected.File.Path);
        NotifySelection();
        await LoadDiffAsync();
        if (ShowsHistory && (History.IsStale || !History.IsLoaded))
        {
            await LoadHistoryAsync();
        }
    }

    private Task LoadHistoryAsync() => _status is { } status ? History.ReloadAsync(status) : Task.CompletedTask;

    private void OnFolderChanged(bool historyChanged) =>
        _ = _bus.RunOnUiAsync(() =>
        {
            History.IsStale |= historyChanged;
            if (_watcher is null)
            {
                return;
            }

            if (_isHidden)
            {
                _isStale = true;
            }
            else
            {
                _ = RefreshAsync(historyChanged);
            }
        });

    private void Leave()
    {
        if (_status is { } old)
        {
            _drafts[old.Location.Root] = Message;
        }

        _reading.Cancel();
        _reading.Dispose();
        _reading = new CancellationTokenSource();
        _answer?.TrySetResult(null);
        _watcher?.Dispose();
        _watcher = null;
        _selected = null;
        Staged = [];
        NotStaged = [];
        Diff = null;
        Message = string.Empty;
        MessageNote = null;
        ResultText = null;
        History.Clear();
        Status = null;
        NotifySelection();
    }

    private void Select(GitFileRow? row, bool isStaged)
    {
        // A list clears its selection when its rows are replaced, or when the other list got the selection.
        if (row is null ? _selected?.IsStaged != isStaged : row == _selected)
        {
            return;
        }

        _selected = row;
        NotifySelection();
        _ = LoadDiffAsync();
    }

    private void NotifySelection()
    {
        OnPropertyChanged(nameof(SelectedStaged));
        OnPropertyChanged(nameof(SelectedNotStaged));
        OnPropertyChanged(nameof(DiffTitle));
    }

    private async Task LoadDiffAsync()
    {
        int number = ++_diffNumber;
        GitDiff? diff = null;
        if (_selected is { } row && _status is { } status)
        {
            try
            {
                CancellationToken ct = _reading.Token;
                diff = await Task.Run(() => _git.ReadDiffAsync(status.Location.Root, row.File, row.IsStaged, ct), CancellationToken.None);
            }
            catch (OperationCanceledException)
            {
                return;
            }
        }

        if (number == _diffNumber && !SameDiff(diff, Diff))
        {
            Diff = diff; // an unchanged diff keeps its scroll position
        }
    }

    private static bool SameDiff(GitDiff? a, GitDiff? b) => a is null ? b is null : b is not null && a.Note == b.Note && a.Lines.SequenceEqual(b.Lines);

    private async Task StageAsync(GitFileRow? row)
    {
        if (row is null || _status is not { } status)
        {
            return;
        }

        if (row.File.Path.EndsWith('/'))
        {
            Tell($"{row.File.Path} is another git repository, so it is not staged.", isBad: true);
            return;
        }

        if (row.File.Kind == GitFileKind.Conflict && await GitRepository.HasConflictMarksAsync(status.Location.Root, row.File)
            && await AskAsync($"{row.File.Path} still has the conflict lines (<<<<<<<). Stage it anyway?", "Stage it", null) != true)
        {
            return;
        }

        await StageFilesAsync(status, [row.File], string.Empty);
    }

    private async Task StageAllAsync()
    {
        if (_status is not { } status)
        {
            return;
        }

        GitFile[] files = [.. status.NotStaged.Where(f => f.Kind != GitFileKind.Conflict && !f.Path.EndsWith('/'))];
        int left = status.NotStaged.Count - files.Length;
        await StageFilesAsync(status, files, left == 0 ? string.Empty : $" {left} left out: files with conflicts, and other git repositories.");
    }

    private Task StageFilesAsync(GitStatus status, IReadOnlyList<GitFile> files, string note) => WorkAsync(async () =>
    {
        IReadOnlyList<(GitFile File, string Reason)> keys = await GitRepository.FindKeyFilesAsync(status.Location.Root, files);
        if (keys.Count > 0)
        {
            string names = string.Join("\n", keys.Take(8).Select(k => $"{k.File.Path}: {k.Reason}")) + (keys.Count > 8 ? $"\nand {keys.Count - 8} more" : string.Empty);
            bool hasOthers = keys.Count < files.Count;
            bool? answer = await AskAsync(
                $"These files may hold keys or passwords. In a commit, everyone with the repository can read them.\n{names}",
                keys.Count == 1 ? "Stage it anyway" : "Stage them anyway",
                hasOthers ? "Stage only the others" : null);
            if (answer is null)
            {
                return null;
            }

            if (answer == false)
            {
                files = [.. files.Except(keys.Select(k => k.File))];
            }
        }

        string? error = await Task.Run(() => _git.StageAsync(status.Location.Root, files));
        return error is null ? (note.Length == 0 ? null : (note.Trim(), false)) : (error, true);
    });

    private Task UnstageAsync(GitFileRow? row) =>
        row is null || _status is not { } status ? Task.CompletedTask : UnstageFilesAsync(status, [row.File]);

    private Task UnstageAllAsync() => _status is { } status ? UnstageFilesAsync(status, status.Staged) : Task.CompletedTask;

    private Task UnstageFilesAsync(GitStatus status, IReadOnlyList<GitFile> files) =>
        WorkAsync(async () => await Task.Run(() => _git.UnstageAsync(status, files)) is { } error ? (error, true) : null);

    private bool CanCommit() =>
        CanWork && OffersCommit && !string.IsNullOrWhiteSpace(Message) && _status is { HasConflicts: false } and not { Operation: GitOperation.Rebase };

    private Task CommitAsync() => WorkAsync(async () =>
    {
        string root = _status!.Location.Root;
        string message = Message;
        GitResult<string> result = await Task.Run(() => _git.CommitAsync(root, message));
        if (!result.IsSuccess)
        {
            return (result.Error!, true);
        }

        _drafts.Remove(root);
        if (_status?.Location.Root == root && Message == message)
        {
            Message = string.Empty;
            MessageNote = null;
        }

        History.IsStale = true;
        return (result.Value!, false);
    });

    /// <summary>One thing at a time, then the lists are read again: also after a failure, which can have done a part.</summary>
    private async Task WorkAsync(Func<Task<(string Text, bool IsBad)?>> work)
    {
        IsWorking = true;
        ResultText = null;
        try
        {
            if (await work() is { } result)
            {
                Tell(result.Text, result.IsBad);
            }
        }
        finally
        {
            IsWorking = false;
        }

        await RefreshAsync(withHistory: false);
    }

    private async Task GenerateAsync()
    {
        if (_status is not { } status
            || (Message.Trim().Length > 0 && await AskAsync("Replace the message you have now?", "Replace it", null) != true))
        {
            return;
        }

        bool stagedOnly = status.Staged.Count > 0;
        var asking = new CancellationTokenSource();
        _asking = asking;
        MessageNote = null;
        var preview = new AnswerPreview("Commit message", _bus, _ => { });
        Preview = preview;
        try
        {
            AiResult<ChangeSummary> result = await Task.Run(
                async () =>
                {
                    AiResult<FolderChanges> changes = await _reader.ReadAsync(status.Location.Root, preview, asking.Token, stagedOnly);
                    return changes.IsSuccess ? await _port.SummarizeChangesAsync(changes.Value!, preview, asking.Token) : AiResult<ChangeSummary>.Fail(changes.Message!);
                },
                CancellationToken.None);
            if (_asking != asking)
            {
                return; // stopped, or another folder
            }

            if (result.Value is not { } summary)
            {
                MessageNote = result.Message;
                return;
            }

            Message = summary.CommitMessage;
            string about = stagedOnly ? "the staged changes" : "all changes, as nothing is staged";
            MessageNote = string.Join('\n', new[] { $"Written by {summary.Model} about {about}. The model can be wrong: check it before you commit.", summary.Notice }
                .Concat(summary.LeftOut.Select(l => $"Not covered: {l}")).Where(l => !string.IsNullOrEmpty(l)));
        }
        catch (OperationCanceledException)
        {
            // Stopped by the user.
        }
        finally
        {
            preview.Close();
            if (_asking == asking)
            {
                _asking = null;
                Preview = null;
            }

            asking.Dispose();
        }
    }

    private void StopModel()
    {
        CancellationTokenSource? asking = _asking;
        _asking = null;
        asking?.Cancel();
        Preview?.Close();
        Preview = null;
    }

    private async Task<bool?> AskAsync(string text, string yes, string? no)
    {
        var answer = new TaskCompletionSource<bool?>();
        _answer = answer;
        Question = new GitQuestion(
            text, yes, no, new RelayCommand(() => answer.TrySetResult(true)), new RelayCommand(() => answer.TrySetResult(false)), new RelayCommand(() => answer.TrySetResult(null)));
        NotifyWork();
        try
        {
            return await answer.Task;
        }
        finally
        {
            _answer = null;
            Question = null;
            NotifyWork();
        }
    }

    private void Tell(string text, bool isBad)
    {
        ResultIsBad = isBad;
        ResultText = text;
    }

    private void Report(Exception ex) => Tell(ex.Message, isBad: true);

    private void NotifyWork() => NotifyCommands(StageCommand, UnstageCommand, StageAllCommand, UnstageAllCommand, CommitCommand, GenerateCommand);
}
