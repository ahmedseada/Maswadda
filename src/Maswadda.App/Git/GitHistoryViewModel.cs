using System.Collections.ObjectModel;
using System.Globalization;
using Maswadda.App.ViewModels;
using Maswadda.Application.Git;

namespace Maswadda.App.Git;

/// <summary>A commit in the history, with its part of the graph.</summary>
public sealed record GitCommitRow(GitCommit Commit, GraphRow Graph)
{
    public string DateText => Commit.Date.ToLocalTime().ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture);

    /// <summary>The labels that fit beside the message, the current branch first.</summary>
    public IEnumerable<GitLabel> Labels => Ordered.Take(MaxLabels);

    public string? MoreLabels => Commit.Labels.Count > MaxLabels ? $"+{Commit.Labels.Count - MaxLabels}" : null;

    public string AllLabels => string.Join('\n', Ordered.Select(l => l.Name));

    private const int MaxLabels = 3;

    private IEnumerable<GitLabel> Ordered => Commit.Labels.OrderByDescending(l => l.Kind is GitLabelKind.CurrentBranch or GitLabelKind.Head);

    public override string ToString() => $"{Commit.Subject}, {Commit.Author}, {DateText}";
}

/// <summary>The commits of all branches as a graph, a page at a time, and what one of them changed. It only reads.</summary>
public sealed class GitHistoryViewModel : ObservableObject
{
    private readonly GitRepository _git;
    private readonly HashSet<string> _known = new(StringComparer.Ordinal);
    private CancellationTokenSource _reading = new();
    private CommitGraph _graph = new();
    private GitStatus? _status;
    private int _read;
    private int _fileNumber;
    private int _diffNumber;
    private bool _hasMore;
    private bool _isLoading;
    private bool _isLoaded;
    private string? _note;
    private GitCommitRow? _selected;
    private IReadOnlyList<GitFileRow> _files = [];
    private GitFileRow? _selectedFile;
    private GitDiff? _diff;

    public GitHistoryViewModel(GitRepository git)
    {
        _git = git ?? throw new ArgumentNullException(nameof(git));
        MoreCommand = new AsyncRelayCommand(MoreAsync, () => HasMore && !IsLoading, ex => Note = ex.Message);
    }

    public AsyncRelayCommand MoreCommand { get; }

    public ObservableCollection<GitCommitRow> Commits { get; } = [];

    /// <summary>The branches may have changed since the commits were read.</summary>
    public bool IsStale { get; set; }

    public bool IsLoaded
    {
        get => _isLoaded;
        private set => SetProperty(ref _isLoaded, value);
    }

    public bool IsLoading
    {
        get => _isLoading;
        private set => SetProperty(ref _isLoading, value, MoreCommand.NotifyCanExecuteChanged);
    }

    public bool HasMore
    {
        get => _hasMore;
        private set => SetProperty(ref _hasMore, value, MoreCommand.NotifyCanExecuteChanged);
    }

    /// <summary>Why there are no commits, or null.</summary>
    public string? Note
    {
        get => _note;
        private set => SetProperty(ref _note, value);
    }

    public GitCommitRow? Selected
    {
        get => _selected;
        set
        {
            if (SetProperty(ref _selected, value))
            {
                OnPropertyChanged(nameof(DetailsNote));
                _ = LoadFilesAsync();
            }
        }
    }

    public string? DetailsNote => _selected?.Commit.Parents.Count > 1 ? "A merge: compared with its first parent." : null;

    public IReadOnlyList<GitFileRow> Files
    {
        get => _files;
        private set => SetProperty(ref _files, value);
    }

    public GitFileRow? SelectedFile
    {
        get => _selectedFile;
        set
        {
            if (SetProperty(ref _selectedFile, value))
            {
                _ = LoadDiffAsync();
            }
        }
    }

    public GitDiff? Diff
    {
        get => _diff;
        private set => SetProperty(ref _diff, value);
    }

    /// <summary>Reads the newest commits again. When nothing is new, the list stays as it is.</summary>
    public async Task ReloadAsync(GitStatus status)
    {
        ArgumentNullException.ThrowIfNull(status);
        CancellationToken ct = Restart();
        IsStale = false;
        _status = status;
        IsLoading = true;
        try
        {
            GitResult<IReadOnlyList<GitCommit>> page = await Task.Run(() => _git.ReadLogAsync(status, 0, ct), CancellationToken.None);
            if (ct.IsCancellationRequested)
            {
                return;
            }

            if (page.IsSuccess && IsLoaded && Same(page.Value!))
            {
                return;
            }

            string? selected = _selected?.Commit.Hash;
            Commits.Clear();
            _known.Clear();
            _graph = new CommitGraph();
            _read = 0;
            Show(page);
            Selected = Commits.FirstOrDefault(c => c.Commit.Hash == selected);
        }
        catch (OperationCanceledException)
        {
            // Read again, or another folder.
        }
        finally
        {
            if (!ct.IsCancellationRequested)
            {
                IsLoading = false;
            }
        }
    }

    public void Clear()
    {
        Restart();
        _status = null;
        _read = 0;
        _known.Clear();
        _graph = new CommitGraph();
        Commits.Clear();
        Selected = null;
        HasMore = false;
        IsLoading = false;
        IsLoaded = false;
        Note = null;
    }

    private CancellationToken Restart()
    {
        _reading.Cancel();
        _reading.Dispose();
        _reading = new CancellationTokenSource();
        return _reading.Token;
    }

    private async Task MoreAsync()
    {
        if (_status is not { } status)
        {
            return;
        }

        CancellationToken ct = _reading.Token;
        IsLoading = true;
        try
        {
            GitResult<IReadOnlyList<GitCommit>> page = await Task.Run(() => _git.ReadLogAsync(status, _read, ct), CancellationToken.None);
            if (!ct.IsCancellationRequested)
            {
                Show(page);
            }
        }
        catch (OperationCanceledException)
        {
            // Read again meanwhile.
        }
        finally
        {
            if (!ct.IsCancellationRequested)
            {
                IsLoading = false;
            }
        }
    }

    private void Show(GitResult<IReadOnlyList<GitCommit>> page)
    {
        if (page.Value is not { } commits)
        {
            Note = page.Error;
            HasMore = _read > 0;
            return;
        }

        _read += commits.Count;
        foreach (GitCommit commit in commits.Where(c => _known.Add(c.Hash))) // a commit made meanwhile moves the pages
        {
            Commits.Add(new GitCommitRow(commit, _graph.Add(commit)));
        }

        HasMore = commits.Count == GitRepository.PageSize;
        IsLoaded = true;
        Note = Commits.Count == 0 ? "This repository has no commits yet." : null;
    }

    private bool Same(IReadOnlyList<GitCommit> newest) =>
        newest.Count == Math.Min(Commits.Count, GitRepository.PageSize)
        && newest.Zip(Commits).All(p => p.First.Hash == p.Second.Commit.Hash && p.First.Labels.SequenceEqual(p.Second.Commit.Labels));

    private async Task LoadFilesAsync()
    {
        int number = ++_fileNumber;
        SelectedFile = null;
        Files = [];
        if (_selected is not { } row || _status is not { } status)
        {
            return;
        }

        GitResult<IReadOnlyList<GitFile>> files = await Task.Run(() => _git.ReadCommitFilesAsync(status.Location.Root, row.Commit));
        if (number == _fileNumber)
        {
            Files = [.. (files.Value ?? []).Select(f => new GitFileRow(f, true))];
            SelectedFile = Files.Count > 0 ? Files[0] : null;
            if (Files.Count == 0)
            {
                Diff = new GitDiff([], files.Error ?? "This commit changed no files.");
            }
        }
    }

    private async Task LoadDiffAsync()
    {
        int number = ++_diffNumber;
        GitDiff? diff = null;
        if (_selectedFile is { } file && _selected is { } row && _status is { } status)
        {
            diff = await Task.Run(() => _git.ReadCommitDiffAsync(status.Location.Root, row.Commit, file.File));
        }

        if (number == _diffNumber)
        {
            Diff = diff;
        }
    }
}
