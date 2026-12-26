using System.Collections.Concurrent;
using System.Collections.ObjectModel;
using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Input;
using System.Windows.Threading;
using Maswadda.App.Actions;
using Maswadda.App.Elements;
using Maswadda.App.ProjectFolders;
using Maswadda.App.ViewModels;
using Maswadda.Application.Ports;
using Maswadda.Application.Validation;
using Maswadda.Application.Workspaces;
using Maswadda.Domain.Enums;
using Microsoft.Extensions.Logging;
using Microsoft.Win32;

namespace Maswadda.App.Validation;

/// <summary>One failure row in the panel and on the result card.</summary>
public sealed class ValidationFailureRow
{
    public ValidationFailureRow(TestFailure failure, string? target)
    {
        Failure = failure;
        LocationText = ValidationReportFormatter.Location(failure, target);
    }

    public TestFailure Failure { get; }
    public string Name => Failure.Name;
    public string Message => Failure.Message;
    public string? Details => Failure.Details;
    public string? LocationText { get; }
    public bool CanOpen => Failure.FilePath is not null;
    public string OpenToolTip => CanOpen ? $"Open {Failure.FilePath}{(Failure.Line is { } l ? $" at line {l}" : string.Empty)}" : "Line in the Code card";
}

/// <summary>
/// The Validation panel: target (card or folder), detected project and command, per-folder override, live output,
/// status and failures. Owns the run lifecycle: badge "running" state, persistence of the result with the card, and
/// the linked "Test results" card.
/// </summary>
public sealed class ValidationPanelViewModel : DrawerViewModelBase, ICardActionProvider
{
    private const int MaxOutputChars = 400_000;

    private readonly IValidationRunner _runner;
    private readonly IValidationResultRepository _repository;
    private readonly IIsolatedWorkspaceFactory _workspaces;
    private readonly ValidationBadgeStore _store;
    private readonly BoardViewModel _board;
    private readonly INotificationCenter _notifications;
    private readonly IShellLauncherPort _shell;
    private readonly ILogger<ValidationPanelViewModel> _logger;
    private readonly ConcurrentQueue<string> _pendingLines = new();
    private readonly StringBuilder _output = new();
    private readonly DispatcherTimer _flushTimer;
    private CancellationTokenSource? _runCts;

    private Guid? _sourceItemId;
    private Guid _sourceBoardId;
    private string _sourceTitle = string.Empty;
    private string? _folderPath;
    private string _targetText = "Right-click a Code or FolderShortcut card → Run Tests in Sandbox, or choose a folder.";
    private string _projectText = string.Empty;
    private string _commandText = string.Empty;
    private string _stageText = string.Empty;
    private string _statusGlyph = string.Empty;
    private string _statusText = "Not run yet";
    private ValidationBadgeTone _statusTone = ValidationBadgeTone.Neutral;
    private string _durationText = string.Empty;
    private string _notesText = string.Empty;
    private string _outputText = string.Empty;
    private bool _isRunning;
    private bool _includeUncommittedChanges = true;
    private int _timeoutMinutes = 10;
    private bool _preferVsCode = ValidationEditorLauncher.IsVsCodeAvailable;
    private string _overrideExecutable = string.Empty;
    private string _overrideArguments = string.Empty;
    private string _overrideStatus = "Using the detected command.";
    private bool _hasSavedOverride;

    public ValidationPanelViewModel(
        IValidationRunner runner,
        IValidationResultRepository repository,
        IIsolatedWorkspaceFactory workspaces,
        ValidationBadgeStore store,
        BoardViewModel board,
        INotificationCenter notifications,
        IShellLauncherPort shell,
        CommandAllowlist allowlist,
        ILogger<ValidationPanelViewModel> logger)
    {
        _runner = runner;
        _repository = repository;
        _workspaces = workspaces;
        _store = store;
        _board = board;
        _notifications = notifications;
        _shell = shell;
        _logger = logger;
        ValidationBadgeStore.Current = store;
        board.CardActionProviders.Add(this);
        OverrideExecutables = [string.Empty, .. allowlist.UserSelectableExecutables];

        RunCommand = new AsyncRelayCommand(RunCurrentAsync, () => !IsRunning && HasTarget, ex => Fault("Run tests", ex));
        CancelCommand = new RelayCommand(CancelRun, () => IsRunning, ex => Fault("Cancel", ex));
        BrowseFolderCommand = new AsyncRelayCommand(BrowseFolderAsync, () => !IsRunning, ex => Fault("Choose folder", ex));
        SaveOverrideCommand = new AsyncRelayCommand(SaveOverrideAsync, () => _folderPath is not null && !IsRunning, ex => Fault("Save override", ex));
        ClearOverrideCommand = new AsyncRelayCommand(ClearOverrideAsync, () => _folderPath is not null && !IsRunning, ex => Fault("Reset override", ex));
        OpenFailureCommand = new RelayCommand<ValidationFailureRow>(OpenFailure, row => row?.CanOpen == true, ex => Fault("Open file", ex));
        CopyOutputCommand = new RelayCommand(() => Clipboard.SetText(_output.Length == 0 ? OutputText : _output.ToString()), () => OutputText.Length > 0, ex => Fault("Copy output", ex));
        ShowSourceCardCommand = new RelayCommand(() => { if (_sourceItemId is { } id) { _board.CenterOnItem(id); } }, () => _sourceItemId is not null, ex => Fault("Show card", ex));

        _flushTimer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(120) };
        _flushTimer.Tick += (_, _) => FlushOutput();
    }

    public ICommand RunCommand { get; }
    public ICommand CancelCommand { get; }
    public ICommand BrowseFolderCommand { get; }
    public ICommand SaveOverrideCommand { get; }
    public ICommand ClearOverrideCommand { get; }
    public ICommand OpenFailureCommand { get; }
    public ICommand CopyOutputCommand { get; }
    public ICommand ShowSourceCardCommand { get; }

    public ObservableCollection<ValidationFailureRow> Failures { get; } = [];
    public IReadOnlyList<string> OverrideExecutables { get; }
    public IReadOnlyList<int> TimeoutChoices { get; } = [2, 5, 10, 20, 30, 60];

    public bool HasTarget => _sourceItemId is not null || _folderPath is not null;
    public bool HasFolderTarget => _folderPath is not null;
    public bool HasSourceCard => _sourceItemId is not null;
    public bool HasFailures => Failures.Count > 0;
    public bool IsVsCodeAvailable => ValidationEditorLauncher.IsVsCodeAvailable;

    public string SourceTitle { get => _sourceTitle; private set => SetProperty(ref _sourceTitle, value); }
    public string TargetText { get => _targetText; private set => SetProperty(ref _targetText, value); }
    public string ProjectText { get => _projectText; private set => SetProperty(ref _projectText, value); }
    public string CommandText { get => _commandText; private set => SetProperty(ref _commandText, value); }
    public string StageText { get => _stageText; private set => SetProperty(ref _stageText, value); }
    public string StatusGlyph { get => _statusGlyph; private set => SetProperty(ref _statusGlyph, value); }
    public string StatusText { get => _statusText; private set => SetProperty(ref _statusText, value); }
    public ValidationBadgeTone StatusTone { get => _statusTone; private set => SetProperty(ref _statusTone, value); }
    public string DurationText { get => _durationText; private set => SetProperty(ref _durationText, value); }
    public string NotesText { get => _notesText; private set => SetProperty(ref _notesText, value); }
    public string OutputText { get => _outputText; private set => SetProperty(ref _outputText, value); }
    public string OverrideStatus { get => _overrideStatus; private set => SetProperty(ref _overrideStatus, value); }
    public bool HasSavedOverride { get => _hasSavedOverride; private set => SetProperty(ref _hasSavedOverride, value); }

    public bool IsRunning
    {
        get => _isRunning;
        private set
        {
            if (SetProperty(ref _isRunning, value))
            {
                RefreshCommands();
            }
        }
    }

    public bool IncludeUncommittedChanges { get => _includeUncommittedChanges; set => SetProperty(ref _includeUncommittedChanges, value); }
    public int TimeoutMinutes { get => _timeoutMinutes; set => SetProperty(ref _timeoutMinutes, Math.Clamp(value, 1, 240)); }
    public bool PreferVsCode { get => _preferVsCode; set => SetProperty(ref _preferVsCode, value); }

    public string OverrideExecutable
    {
        get => _overrideExecutable;
        set
        {
            if (SetProperty(ref _overrideExecutable, value ?? string.Empty))
            {
                _ = RefreshPreviewAsync();
            }
        }
    }

    public string OverrideArguments
    {
        get => _overrideArguments;
        set
        {
            if (SetProperty(ref _overrideArguments, value ?? string.Empty))
            {
                _ = RefreshPreviewAsync();
            }
        }
    }

    /// <summary>Loads stored badges and removes sandboxes a crash left behind (background).</summary>
    public async Task InitializeAsync()
    {
        try
        {
            _store.Load(await _repository.GetAllAsync());
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Could not load validation badges.");
        }

        _ = Task.Run(async () =>
        {
            try
            {
                await _workspaces.CleanupLeftoversAsync();
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Leftover sandbox cleanup failed.");
            }
        });
    }

    /// <summary>Card context menu (and palette) of validatable cards (code, folder shortcut): "Run Tests in Sandbox".</summary>
    public void ContributeCardActions(CanvasItemViewModel element, ActionList actions, ElementActionContext context)
    {
        if (!ValidationTargetResolver.CanValidate(element.ItemType))
        {
            return;
        }

        actions.Add(
            "validation.runTests",
            "Run Tests in Sandbox",
            new AsyncRelayCommand(() => RunForCardAsync(element), onError: ex => Fault("Run tests", ex)),
            ActionGroups.Code,
            90,
            ActionPlacement.ContextMenu | ActionPlacement.CommandPalette,
            toolTip: "Build and test this card's project (or snippet) in an isolated copy and show a pass/fail badge");
    }

    /// <summary>"Run tests" on a card: target it, open the panel and start.</summary>
    public async Task RunForCardAsync(CanvasItemViewModel card)
    {
        if (IsRunning)
        {
            Open();
            _notifications.Publish("Run tests", "A run is already in progress. Cancel it first, or wait for it to finish.", ToastSeverity.Warning, NotificationCategory.Feature);
            return;
        }

        if (!ValidationTargetResolver.CanValidate(card.ItemType))
        {
            _notifications.Publish("Run tests", "Run tests works on Code cards and FolderShortcut (project folder) cards.", ToastSeverity.Warning, NotificationCategory.Feature);
            return;
        }

        TargetCard(card);
        Open();
        await RunCurrentAsync();
    }

    /// <summary>Opens the panel on a card's stored result (badge click).</summary>
    public void ShowResultForCard(Guid itemId)
    {
        CanvasItemViewModel? card = _board.Items.FirstOrDefault(i => i.Id == itemId);
        StoredValidationResult? stored = _store.Get(itemId) ?? _store.GetByResultCard(itemId);
        if (stored is not null && stored.ItemId != itemId)
        {
            card = _board.Items.FirstOrDefault(i => i.Id == stored.ItemId) ?? card;
        }

        if (!IsRunning && card is not null && ValidationTargetResolver.CanValidate(card.ItemType))
        {
            TargetCard(card);
        }

        if (!IsRunning && stored is not null)
        {
            ShowResult(stored.Result);
            OutputText = stored.Result.OutputTail;
            _output.Clear().Append(stored.Result.OutputTail);
        }

        Open();
    }

    public void CancelRun()
    {
        try
        {
            _runCts?.Cancel();
        }
        catch (ObjectDisposedException)
        {
        }
    }

    private void TargetCard(CanvasItemViewModel card)
    {
        _sourceItemId = card.Id;
        _sourceBoardId = card.BoardId;
        SourceTitle = card.Title;
        _folderPath = card.IsFolderShortcutCard ? ProjectFolderOrder.PathOf(card) : FoldersFor(_board, card).FirstOrDefault();
        TargetText = card.IsFolderShortcutCard
            ? $"Folder card '{card.Title}': {_folderPath ?? "(folder missing)"}"
            : _folderPath is not null
                ? $"Code card '{card.Title}' in {_folderPath}" + (ValidationTargetResolver.TargetFileFor(card.Title, _folderPath) is { } file ? $" (its code replaces {file} in the sandbox)" : string.Empty)
                : $"Code card '{card.Title}' ({card.Model.CodeLanguage ?? "no language"} snippet, built on its own)";
        NotifyTargetChanged();
        _ = LoadOverrideAndPreviewAsync();
    }

    private async Task BrowseFolderAsync()
    {
        var dialog = new OpenFolderDialog { Title = "Choose a project folder to build and test in a sandbox", InitialDirectory = ProjectFolderOrder.PadFolder(_board) ?? string.Empty };
        if (dialog.ShowDialog() != true || string.IsNullOrWhiteSpace(dialog.FolderName))
        {
            return;
        }

        _sourceItemId = null;
        SourceTitle = string.Empty;
        _folderPath = dialog.FolderName;
        TargetText = $"Folder: {_folderPath} (no card: results show here only)";
        NotifyTargetChanged();
        await LoadOverrideAndPreviewAsync();
    }

    private async Task LoadOverrideAndPreviewAsync()
    {
        ValidationOverride? saved = null;
        if (_folderPath is not null)
        {
            try
            {
                saved = await _repository.GetOverrideAsync(_folderPath);
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Could not read the validation override for {Folder}.", _folderPath);
            }
        }

        _overrideExecutable = saved?.Executable ?? string.Empty;
        _overrideArguments = saved is null ? string.Empty : string.Join(' ', saved.Arguments.Select(CommandLineText.Quote));
        OnPropertyChanged(nameof(OverrideExecutable));
        OnPropertyChanged(nameof(OverrideArguments));
        HasSavedOverride = saved is not null;
        OverrideStatus = saved is not null ? "Saved command for this folder is used." : "Using the detected command.";
        await RefreshPreviewAsync();
    }

    private async Task RefreshPreviewAsync()
    {
        if (_sourceItemId is { } id && _folderPath is null && _board.Items.FirstOrDefault(i => i.Id == id) is { } card)
        {
            SnippetProject? project = SnippetProjectScaffolder.Create(card.Model.CodeLanguage, card.TextContent, "net10.0", out string? problem);
            ProjectText = project?.Detection.Description ?? problem ?? string.Empty;
            CommandText = project is null ? string.Empty : ValidationPlanner.CreatePlan(project.Detection, "<sandbox>").Display;
            return;
        }

        if (_folderPath is null)
        {
            ProjectText = CommandText = string.Empty;
            return;
        }

        string folder = _folderPath;
        ValidationOverride? current = CurrentOverride();
        ValidationPlan plan = await Task.Run(() => _runner.Preview(folder, current));
        if (folder != _folderPath)
        {
            return;
        }

        ProjectText = plan.Detection.Description;
        CommandText = plan.CanRun ? plan.Display : plan.Problem ?? string.Empty;
    }

    private ValidationOverride? CurrentOverride() =>
        _folderPath is null || string.IsNullOrWhiteSpace(_overrideExecutable)
            ? null
            : new ValidationOverride
            {
                FolderPath = _folderPath,
                Executable = _overrideExecutable.Trim(),
                Arguments = CommandLineText.Split(_overrideArguments)
            };

    private async Task SaveOverrideAsync()
    {
        ValidationOverride? value = CurrentOverride();
        if (value is null)
        {
            OverrideStatus = "Pick a program first (or use Reset to go back to the detected command).";
            return;
        }

        string? refusal = CommandAllowlist.Default.Validate(new SandboxCommand(value.Executable!, value.Arguments, _folderPath!), out _);
        if (refusal is not null)
        {
            OverrideStatus = $"Not saved: {refusal}";
            return;
        }

        await _repository.SaveOverrideAsync(value);
        HasSavedOverride = true;
        OverrideStatus = "Saved for this folder.";
        await RefreshPreviewAsync();
    }

    private async Task ClearOverrideAsync()
    {
        await _repository.DeleteOverrideAsync(_folderPath!);
        _overrideExecutable = string.Empty;
        _overrideArguments = string.Empty;
        OnPropertyChanged(nameof(OverrideExecutable));
        OnPropertyChanged(nameof(OverrideArguments));
        HasSavedOverride = false;
        OverrideStatus = "Using the detected command.";
        await RefreshPreviewAsync();
    }

    private async Task RunCurrentAsync()
    {
        if (IsRunning || !HasTarget)
        {
            return;
        }

        CanvasItemViewModel? card = _sourceItemId is { } id ? _board.Items.FirstOrDefault(i => i.Id == id) : null;
        if (_sourceItemId is not null && card is null)
        {
            ShowProblem("The card is not on the open pad any more. Open its pad, or choose a folder.");
            return;
        }

        var options = new ValidationRunOptions { Override = CurrentOverride(), Timeout = TimeSpan.FromMinutes(TimeoutMinutes) };
        ValidationRequest? request;
        string? problem = null;
        if (card is not null)
        {
            var info = new CardValidationInfo(card.Id, card.ItemType, card.Title, card.TextContent, card.Model.CodeLanguage, card.IsFolderShortcutCard ? ProjectFolderOrder.PathOf(card) : null);
            request = ValidationTargetResolver.Resolve(info, FoldersFor(_board, card), options, IncludeUncommittedChanges, out problem);
        }
        else
        {
            request = ValidationRequest.ForFolder(_folderPath!, options) with { IncludeUncommittedChanges = IncludeUncommittedChanges };
        }

        if (request is null)
        {
            ShowProblem(problem ?? "Nothing to run.");
            return;
        }

        Guid? sourceId = card?.Id;
        Guid boardId = card?.BoardId ?? Guid.Empty;
        string sourceTitle = card?.Title ?? string.Empty;
        ResetForRun();
        IsRunning = true;
        if (sourceId is { } runningId)
        {
            _store.SetRunning(runningId, CommandText);
        }

        _runCts = new CancellationTokenSource();
        CancellationToken token = _runCts.Token;
        var progress = new SyncProgress<ValidationProgress>(p =>
        {
            if (p.Line is not null)
            {
                _pendingLines.Enqueue(p.Line);
            }

            if (p.Stage is { } stage)
            {
                System.Windows.Application.Current?.Dispatcher.BeginInvoke(() => StageText = stage);
            }
        });

        _flushTimer.Start();
        ValidationResult result;
        try
        {
            result = await Task.Run(() => _runner.RunAsync(request, progress, token), CancellationToken.None);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Validation run failed unexpectedly.");
            result = ValidationResult.CouldNotRun(request.Display, ex.Message, DateTimeOffset.Now);
        }
        finally
        {
            _flushTimer.Stop();
            FlushOutput();
            _runCts.Dispose();
            _runCts = null;
            IsRunning = false;
            StageText = string.Empty;
            if (sourceId is { } done)
            {
                _store.ClearRunning(done);
            }
        }

        ShowResult(result);
        if (sourceId is { } itemId)
        {
            await PersistAsync(itemId, boardId, sourceTitle, result);
        }

        Announce(result);
    }

    private async Task PersistAsync(Guid itemId, Guid boardId, string sourceTitle, ValidationResult result)
    {
        Guid? resultCardId = _store.Get(itemId)?.ResultItemId;
        try
        {
            resultCardId = await UpsertResultCardAsync(itemId, resultCardId, sourceTitle, result);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Could not create the test results card.");
        }

        var stored = new StoredValidationResult(itemId, boardId, result, resultCardId);
        _store.Set(stored);
        try
        {
            await _repository.SaveAsync(stored);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Could not save the validation badge for {ItemId}.", itemId);
        }
    }

    /// <summary>Creates (failures) or refreshes (re-run) the linked "Test results" card next to the source card.</summary>
    private Task<Guid?> UpsertResultCardAsync(Guid sourceId, Guid? existingId, string sourceTitle, ValidationResult result) =>
        _board.RunAsOneStepAsync($"Test results of “{sourceTitle}”", () => SaveResultCardAsync(sourceId, existingId, sourceTitle, result));

    private async Task<Guid?> SaveResultCardAsync(Guid sourceId, Guid? existingId, string sourceTitle, ValidationResult result)
    {
        CanvasItemViewModel? source = _board.Items.FirstOrDefault(i => i.Id == sourceId);
        CanvasItemViewModel? existing = existingId is { } e ? _board.Items.FirstOrDefault(i => i.Id == e) : null;
        string markdown = ValidationReportFormatter.ToMarkdown(result, sourceTitle);
        if (existing is not null)
        {
            existing.TextContent = markdown;
            await _board.SaveItemTextAsync(existing);
            return existing.Id;
        }

        if (source is null || result.Failures.Count == 0)
        {
            // Pad switched mid-run: keep the link to a card that may still exist there; else nothing to show.
            return source is null ? existingId : null;
        }

        double height = Math.Clamp(150 + 46 * Math.Min(result.Failures.Count, 6), 220, 460);
        System.Windows.Point at = _board.FreeSpot(source.X + source.Width + 48, source.Y, 440, height);
        CanvasItemViewModel? card = await _board.CreateElementAtAsync(
            CanvasItemType.Code,
            at.X,
            at.Y,
            title: $"Test results: {sourceTitle}",
            textContent: markdown,
            codeLanguage: "markdown",
            enterEditMode: false);
        if (card is null)
        {
            return null;
        }

        card.UpdateSizeFromResize(440, height, DateTimeOffset.UtcNow);
        await _board.SaveResizedItemAsync(card);
        await _board.ConnectCardsAsync(source, card, "test results");
        return card.Id;
    }

    private void ShowResult(ValidationResult result)
    {
        ValidationBadge badge = ValidationBadge.From(result);
        StatusGlyph = badge.Glyph;
        StatusText = ValidationReportFormatter.Headline(result) + (result.Reason is { Length: > 0 } reason && result.Status != ValidationStatus.Failed ? $": {reason}" : string.Empty);
        StatusTone = badge.Tone;
        DurationText = result.Duration > TimeSpan.Zero
            ? $"{ValidationBadge.FormatDuration(result.Duration)} · {result.StartedAt.ToLocalTime():HH:mm}"
            : string.Empty;
        if (!string.IsNullOrWhiteSpace(result.Command))
        {
            CommandText = result.Command;
        }

        NotesText = string.Join("\n", result.Notes);
        Failures.Clear();
        foreach (TestFailure failure in result.Failures)
        {
            Failures.Add(new ValidationFailureRow(failure, result.Target));
        }

        OnPropertyChanged(nameof(HasFailures));
    }

    private void ShowProblem(string message)
    {
        StatusGlyph = "⚠";
        StatusText = $"⚠ Couldn't run: {message}";
        StatusTone = ValidationBadgeTone.Warning;
        Open();
    }

    private void ResetForRun()
    {
        _output.Clear();
        while (_pendingLines.TryDequeue(out _))
        {
        }

        OutputText = string.Empty;
        Failures.Clear();
        OnPropertyChanged(nameof(HasFailures));
        NotesText = string.Empty;
        DurationText = string.Empty;
        StatusGlyph = "◌";
        StatusText = "Running in a sandbox…";
        StatusTone = ValidationBadgeTone.Running;
    }

    private void FlushOutput()
    {
        if (_pendingLines.IsEmpty)
        {
            return;
        }

        while (_pendingLines.TryDequeue(out string? line))
        {
            _output.Append(line).Append('\n');
        }

        if (_output.Length > MaxOutputChars)
        {
            _output.Remove(0, _output.Length - MaxOutputChars * 3 / 4);
        }

        OutputText = _output.ToString();
    }

    private void Announce(ValidationResult result)
    {
        ToastSeverity severity = result.Status switch
        {
            ValidationStatus.Passed => ToastSeverity.Success,
            ValidationStatus.Failed => ToastSeverity.Error,
            _ => ToastSeverity.Warning
        };
        string message = ValidationReportFormatter.Headline(result) + (result.Reason is { Length: > 0 } r && result.Status != ValidationStatus.Failed ? $": {r}" : string.Empty);
        _notifications.Publish("Run tests", message, severity, NotificationCategory.Feature);
    }

    private void OpenFailure(ValidationFailureRow? row)
    {
        if (row is not null)
        {
            OpenFailureLocation(row.Failure);
        }
    }

    /// <summary>Opens a failure's file at its line (VS Code when preferred and installed, else the default app).</summary>
    public void OpenFailureLocation(TestFailure failure)
    {
        if (failure.FilePath is { } path)
        {
            _ = ValidationEditorLauncher.OpenAsync(path, failure.Line, PreferVsCode, _shell, _notifications);
        }
    }

    /// <summary>
    /// The project folder of a Code card, in the shared order. The pad's folder applies when the card is one of its files
    /// (its title names the file); any other snippet still runs on its own.
    /// </summary>
    public static IReadOnlyList<string> FoldersFor(BoardViewModel board, CanvasItemViewModel card) =>
        ProjectFolderOrder.CardFolders(board, card) is { Count: > 0 } own ? own
        : ProjectFolderOrder.PadFolder(board) is { } pad && ValidationTargetResolver.TargetFileFor(card.Title, pad) is not null ? [pad]
        : [];

    private void NotifyTargetChanged()
    {
        OnPropertyChanged(nameof(HasTarget));
        OnPropertyChanged(nameof(HasFolderTarget));
        OnPropertyChanged(nameof(HasSourceCard));
        RefreshCommands();
    }

    private void RefreshCommands() =>
        NotifyCommands(RunCommand, CancelCommand, BrowseFolderCommand, SaveOverrideCommand, ClearOverrideCommand, ShowSourceCardCommand, CopyOutputCommand);

    private void Fault(string action, Exception ex)
    {
        _logger.LogError(ex, "Validation panel action {Action} failed.", action);
        _notifications.Publish("Run tests", $"{action} failed: {ex.Message}", ToastSeverity.Error, NotificationCategory.Feature, ex.ToString());
    }
}
