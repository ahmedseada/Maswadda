using System.Collections.ObjectModel;
using System.IO;
using System.Windows;
using System.Windows.Input;
using Maswadda.Application.Models;
using Maswadda.Application.Ports;
using Maswadda.Application.Services;
using Maswadda.Domain.Entities;
using Maswadda.Infrastructure.Configuration;
using Microsoft.Extensions.Logging;
using Microsoft.Win32;

namespace Maswadda.App.ViewModels;

/// <summary>Sidebar item representing a scratchpad <see cref="Domain.Entities.Board"/>.</summary>
public sealed class BoardListItemViewModel : ObservableObject
{
    private string _title;
    private string _editableTitle;
    private bool _isRenaming;

    public BoardListItemViewModel(Board model)
    {
        Model = model ?? throw new ArgumentNullException(nameof(model));
        _title = model.Title;
        _editableTitle = model.Title;
    }

    public Board Model { get; private set; }
    public Guid Id => Model.Id;
    public string ShortBadge => string.IsNullOrWhiteSpace(Title)
        ? "B"
        : Title.Trim().Length <= 2
            ? Title.Trim().ToUpperInvariant()
            : Title.Trim()[..2].ToUpperInvariant();

    public string Title
    {
        get => _title;
        set => SetProperty(ref _title, value, () => OnPropertyChanged(nameof(ShortBadge)));
    }

    public string EditableTitle
    {
        get => _editableTitle;
        set => SetProperty(ref _editableTitle, value);
    }

    public bool IsRenaming
    {
        get => _isRenaming;
        set => SetProperty(ref _isRenaming, value);
    }

    public void UpdateModel(Board updated)
    {
        Model = updated;
        Title = updated.Title;
        EditableTitle = updated.Title;
    }
}

/// <summary>
/// Top-level workspace ViewModel orchestrating boards, FTS5 search, voice note recording,
/// file/clipboard capture, theme switching, and Notification Center / delivery bus subscriptions.
/// </summary>
public sealed class MainViewModel : ObservableObject, IDisposable
{
    private readonly BoardWorkspaceService _workspace;
    private readonly IVaultStorageService _vault;
    private readonly IAudioRecorderPort _audioRecorder;
    private readonly IShellLauncherPort _shellLauncher;
    private readonly ISettingsService _settingsService;
    private readonly IAiCapabilities _aiCapabilities;
    private readonly IOperationTracker _operationTracker;
    private readonly IUiDeliveryBus _deliveryBus;
    private readonly ILogger<MainViewModel> _logger;
    private readonly IDisposable _recordingSub;
    private readonly IDisposable _itemUpdatedSub;

    private BoardListItemViewModel? _selectedBoard;
    private string _searchQuery = string.Empty;
    private bool _isSearchPopupOpen;
    private bool _isSidebarOpen = true;
    private AppTheme _selectedTheme = AppTheme.Light;
    private bool _isRecording;
    private string _recordingElapsedText = "00:00";
    private string? _activeRecordingRelativePath;
    private Point _activeRecordingTarget;
    private CancellationTokenSource? _recordingTimerCts;
    private CancellationTokenSource? _searchCts;
    private int _suppressBoardSwitch;
    private int _disposed;

    public MainViewModel(
        BoardWorkspaceService workspace,
        IVaultStorageService vault,
        IAudioRecorderPort audioRecorder,
        IShellLauncherPort shellLauncher,
        ISettingsService settingsService,
        IAiCapabilities aiCapabilities,
        IOperationTracker operationTracker,
        IUiDeliveryBus deliveryBus,
        BoardViewModel board,
        QuickPreviewViewModel preview,
        NotificationCenterViewModel notifications,
        OperationsProgressViewModel operations,
        SettingsViewModel settings,
        AiWorkbenchViewModel aiWorkbench,
        ILogger<MainViewModel> logger,
        DialogViewModel? dialog = null)
    {
        _workspace = workspace;
        _vault = vault;
        _audioRecorder = audioRecorder;
        _shellLauncher = shellLauncher;
        _settingsService = settingsService;
        _aiCapabilities = aiCapabilities;
        _operationTracker = operationTracker;
        _deliveryBus = deliveryBus;
        Board = board;
        Preview = preview;
        Notifications = notifications;
        Operations = operations;
        Settings = settings;
        AiWorkbench = aiWorkbench;
        Dialog = dialog ?? new DialogViewModel(deliveryBus);
        _logger = logger;

        CreateBoardCommand = new AsyncRelayCommand(CreateBoardAsync, onError: ex => ReportFault("Create Board", ex));
        StartRenameBoardCommand = new RelayCommand<BoardListItemViewModel>(b => StartRenameBoard(b ?? SelectedBoard), onError: ex => ReportFault("Rename Board", ex));
        CommitRenameBoardCommand = new AsyncRelayCommand<BoardListItemViewModel>(b => CommitRenameBoardAsync(b ?? SelectedBoard), onError: ex => ReportFault("Rename Board", ex));
        CancelRenameBoardCommand = new RelayCommand<BoardListItemViewModel>(b => CancelRenameBoard(b ?? SelectedBoard), onError: ex => ReportFault("Cancel Rename", ex));
        DeleteBoardCommand = new AsyncRelayCommand<BoardListItemViewModel>(b => DeleteBoardAsync(b ?? SelectedBoard), _ => Boards.Count > 0, ex => ReportFault("Delete Board", ex));

        NewNoteCommand = new AsyncRelayCommand(CreateNoteAtCenterAsync, onError: ex => ReportFault("Create Note", ex));
        NewMinimalNoteCommand = new AsyncRelayCommand(CreateMinimalNoteAtCenterAsync, onError: ex => ReportFault("Create Quick Text", ex));
        NewBulletListCommand = new AsyncRelayCommand(CreateBulletListAtCenterAsync, onError: ex => ReportFault("Create Bullet List", ex));
        NewCodeSnippetCommand = new AsyncRelayCommand(CreateCodeSnippetAtCenterAsync, onError: ex => ReportFault("Create Code Block", ex));
        NewLinkCommand = new AsyncRelayCommand(CreateLinkAtCenterAsync, onError: ex => ReportFault("Create Link", ex));
        ToggleVoiceRecordingCommand = new AsyncRelayCommand(ToggleVoiceRecordingAsync, onError: ex => ReportFault("Voice Recording", ex));
        PasteCommand = new AsyncRelayCommand(PasteAtCenterAsync, onError: ex => ReportFault("Paste", ex));
        AddFilesCommand = new AsyncRelayCommand(AddFilesAsync, onError: ex => ReportFault("Add Files", ex));

        ToggleThemeCommand = new AsyncRelayCommand(CycleThemeAsync, onError: ex => ReportFault("Switch Theme", ex));
        ToggleSidebarCommand = new RelayCommand(() => IsSidebarOpen = !IsSidebarOpen, onError: ex => ReportFault("Toggle Sidebar", ex));
        OpenLogsFolderCommand = new RelayCommand(OpenLogsFolder, onError: ex => ReportFault("Open Logs", ex));
        JumpToSearchMatchCommand = new AsyncRelayCommand<SearchMatch>(m => m is not null ? JumpToSearchMatchAsync(m) : Task.CompletedTask, onError: ex => ReportFault("Jump to Search Match", ex));
        ClearSearchCommand = new RelayCommand(() => SearchQuery = string.Empty, onError: ex => ReportFault("Clear Search", ex));

        _recordingSub = _deliveryBus.Subscribe<RecordingStateMessage>(OnRecordingStateReceived);
        _itemUpdatedSub = _deliveryBus.Subscribe<CanvasItemUpdatedMessage>(OnCanvasItemUpdatedReceived);
        _settingsService.SettingsChanged += OnSettingsChanged;
    }

    public event EventHandler<AppTheme>? ThemeChanged;

    public IReadOnlyList<AppTheme> AvailableThemes { get; } = Enum.GetValues<AppTheme>();

    public BoardViewModel Board { get; }
    public QuickPreviewViewModel Preview { get; }
    public NotificationCenterViewModel Notifications { get; }
    public OperationsProgressViewModel Operations { get; }
    public SettingsViewModel Settings { get; }
    public AiWorkbenchViewModel AiWorkbench { get; }
    public DialogViewModel Dialog { get; }
    public ObservableCollection<BoardListItemViewModel> Boards { get; } = [];
    public ObservableCollection<SearchMatch> SearchResults { get; } = [];

    public string AiStatusBadge => !_settingsService.Current.EnableAiFeatures
        ? "Idrak AI (Off)"
        : _aiCapabilities.IsConfigured
            ? $"{_aiCapabilities.ProviderName} AI"
            : "Idrak AI";

    public ICommand CreateBoardCommand { get; }
    public ICommand StartRenameBoardCommand { get; }
    public ICommand CommitRenameBoardCommand { get; }
    public ICommand CancelRenameBoardCommand { get; }
    public ICommand DeleteBoardCommand { get; }
    public ICommand NewNoteCommand { get; }
    public ICommand NewMinimalNoteCommand { get; }
    public ICommand NewBulletListCommand { get; }
    public ICommand NewCodeSnippetCommand { get; }
    public ICommand NewLinkCommand { get; }
    public ICommand ToggleVoiceRecordingCommand { get; }
    public ICommand PasteCommand { get; }
    public ICommand AddFilesCommand { get; }
    public ICommand ToggleThemeCommand { get; }
    public ICommand ToggleSidebarCommand { get; }
    public ICommand OpenLogsFolderCommand { get; }
    public ICommand JumpToSearchMatchCommand { get; }
    public ICommand ClearSearchCommand { get; }

    public BoardListItemViewModel? SelectedBoard
    {
        get => _selectedBoard;
        set
        {
            if (SetProperty(ref _selectedBoard, value) && Volatile.Read(ref _suppressBoardSwitch) == 0 && value is not null)
            {
                _ = SwitchBoardSafeAsync(value.Id);
            }
        }
    }

    public string SearchQuery
    {
        get => _searchQuery;
        set
        {
            if (SetProperty(ref _searchQuery, value))
            {
                TriggerDebouncedSearch(value);
            }
        }
    }

    public bool IsSearchPopupOpen
    {
        get => _isSearchPopupOpen;
        set => SetProperty(ref _isSearchPopupOpen, value);
    }

    public bool IsSidebarOpen
    {
        get => _isSidebarOpen;
        set => SetProperty(ref _isSidebarOpen, value, () => OnPropertyChanged(nameof(IsSidebarCollapsed)));
    }

    public bool IsSidebarCollapsed => !IsSidebarOpen;

    public AppTheme SelectedTheme
    {
        get => _selectedTheme;
        set
        {
            if (SetProperty(ref _selectedTheme, value))
            {
                OnPropertyChanged(nameof(IsDarkTheme));
                OnPropertyChanged(nameof(ThemeButtonLabel));
                ThemeChanged?.Invoke(this, value);
                if (_settingsService.Current.Theme != value)
                {
                    _ = PersistThemeSafeAsync(value);
                }
            }
        }
    }

    public bool IsDarkTheme
    {
        get => _selectedTheme != AppTheme.Light;
        set => SelectedTheme = value
            ? (_selectedTheme == AppTheme.Light ? AppTheme.Dark : _selectedTheme)
            : AppTheme.Light;
    }

    public string ThemeButtonLabel => SelectedTheme switch
    {
        AppTheme.Light => "Theme: Light",
        AppTheme.Dark => "Theme: Dark (VS)",
        AppTheme.Dracula => "Theme: Dracula",
        _ => "Theme"
    };

    public bool IsRecording
    {
        get => _isRecording;
        private set
        {
            if (SetProperty(ref _isRecording, value))
            {
                OnPropertyChanged(nameof(VoiceButtonLabel));
            }
        }
    }

    public string RecordingElapsedText
    {
        get => _recordingElapsedText;
        private set
        {
            if (SetProperty(ref _recordingElapsedText, value))
            {
                OnPropertyChanged(nameof(VoiceButtonLabel));
            }
        }
    }

    public string VoiceButtonLabel => IsRecording ? $"Stop ({RecordingElapsedText})" : "Voice Note";

    public async Task InitializeAsync()
    {
        using IOperationHandle op = _operationTracker.Begin("Initializing workspace", "Loading boards & preferences");
        try
        {
            ApplySettings(_settingsService.Current);

            Board defaultBoard = await _workspace.EnsureDefaultBoardAsync();
            IReadOnlyList<Board> allBoards = await _workspace.GetBoardsAsync();

            Boards.Clear();
            foreach (Board b in allBoards)
            {
                Boards.Add(new BoardListItemViewModel(b));
            }

            BoardListItemViewModel target = Boards.FirstOrDefault(b => b.Id == defaultBoard.Id)
                ?? Boards.First();

            Interlocked.Exchange(ref _suppressBoardSwitch, 1);
            SelectedBoard = target;
            Interlocked.Exchange(ref _suppressBoardSwitch, 0);

            await LoadBoardByIdAsync(target.Id);
            ((AsyncRelayCommand)DeleteBoardCommand).NotifyCanExecuteChanged();
            op.Complete("Workspace ready");
        }
        catch (Exception ex)
        {
            op.Fail("Failed to initialize workspace", ex);
            ReportFault("Initialize Workspace", ex);
        }
    }

    public async Task SwitchBoardSafeAsync(Guid boardId)
    {
        try
        {
            await LoadBoardByIdAsync(boardId);
        }
        catch (Exception ex)
        {
            ReportFault("Switch Board", ex);
        }
    }

    private async Task LoadBoardByIdAsync(Guid boardId)
    {
        Preview.Close();
        Board.CancelConnectMode();

        BoardSnapshot? snapshot = await _workspace.LoadBoardAsync(boardId);
        if (snapshot is null)
        {
            Notifications.Publish("Board Not Found", "The selected board no longer exists.", ToastSeverity.Warning);
            return;
        }

        Board.LoadSnapshot(snapshot);
    }

    private async Task CreateBoardAsync()
    {
        string title = $"Board {Boards.Count + 1}";
        Board created = await _workspace.CreateBoardAsync(title);
        var item = new BoardListItemViewModel(created);
        Boards.Insert(0, item);

        Interlocked.Exchange(ref _suppressBoardSwitch, 1);
        SelectedBoard = item;
        Interlocked.Exchange(ref _suppressBoardSwitch, 0);

        await LoadBoardByIdAsync(created.Id);
        ((AsyncRelayCommand)DeleteBoardCommand).NotifyCanExecuteChanged();
        Notifications.Publish("Board Created", $"Switched to \"{created.Title}\".", ToastSeverity.Success);
    }

    private static void StartRenameBoard(BoardListItemViewModel? board)
    {
        if (board is null)
        {
            return;
        }

        board.EditableTitle = board.Title;
        board.IsRenaming = true;
    }

    private async Task CommitRenameBoardAsync(BoardListItemViewModel? board)
    {
        if (board is null || !board.IsRenaming)
        {
            return;
        }

        board.IsRenaming = false;
        string trimmed = board.EditableTitle.Trim();
        if (string.IsNullOrWhiteSpace(trimmed) || trimmed == board.Title)
        {
            board.EditableTitle = board.Title;
            return;
        }

        await _workspace.RenameBoardAsync(board.Id, trimmed);
        board.Title = trimmed;
        if (Board.ActiveBoard?.Id == board.Id)
        {
            Board.ActiveBoard.Rename(trimmed, DateTimeOffset.UtcNow);
        }

        Notifications.Publish("Board Renamed", $"Renamed board to \"{trimmed}\".", ToastSeverity.Success);
    }

    private static void CancelRenameBoard(BoardListItemViewModel? board)
    {
        if (board is null)
        {
            return;
        }

        board.EditableTitle = board.Title;
        board.IsRenaming = false;
    }

    private async Task DeleteBoardAsync(BoardListItemViewModel? board)
    {
        if (board is null)
        {
            return;
        }

        bool confirmed = await Dialog.ConfirmAsync(
            "Delete Board",
            $"Delete board \"{board.Title}\" and all its cards?",
            confirmLabel: "Delete Board",
            cancelLabel: "Cancel",
            tone: DialogTone.Danger);
        if (!confirmed)
        {
            return;
        }

        await _workspace.DeleteBoardAsync(board.Id);
        Boards.Remove(board);

        if (Boards.Count == 0)
        {
            Board fallback = await _workspace.EnsureDefaultBoardAsync();
            Boards.Add(new BoardListItemViewModel(fallback));
        }

        BoardListItemViewModel next = Boards[0];
        Interlocked.Exchange(ref _suppressBoardSwitch, 1);
        SelectedBoard = next;
        Interlocked.Exchange(ref _suppressBoardSwitch, 0);

        await LoadBoardByIdAsync(next.Id);
        ((AsyncRelayCommand)DeleteBoardCommand).NotifyCanExecuteChanged();
        Notifications.Publish("Board Deleted", $"Deleted \"{board.Title}\".", ToastSeverity.Info);
    }

    private async Task CreateNoteAtCenterAsync()
    {
        Point center = Board.GetViewportCenterWorld();
        await Board.CreateTextNoteAtAsync(center.X - 140, center.Y - 85);
    }

    private async Task CreateMinimalNoteAtCenterAsync()
    {
        Point center = Board.GetViewportCenterWorld();
        await Board.CreateTextNoteAtAsync(center.X - 110, center.Y - 44, enterEditMode: true, isMinimal: true);
    }

    private async Task CreateBulletListAtCenterAsync()
    {
        Point center = Board.GetViewportCenterWorld();
        await Board.CreateTextNoteAtAsync(
            center.X - 140,
            center.Y - 85,
            enterEditMode: true,
            isMinimal: false,
            initialText: "• First item\n• Second item\n• ",
            title: "Checklist");
    }

    private async Task CreateCodeSnippetAtCenterAsync()
    {
        Point center = Board.GetViewportCenterWorld();
        await Board.CreateTextNoteAtAsync(
            center.X - 140,
            center.Y - 85,
            enterEditMode: true,
            isMinimal: false,
            initialText: "// Scratch code...\n",
            title: "Code Snippet",
            fontFamily: "Consolas");
    }

    private async Task CreateLinkAtCenterAsync()
    {
        string? url = await Dialog.PromptAsync(
            "Add Web Link",
            "Enter a webpage URL to pin onto the current board:",
            initialValue: "https://",
            placeholder: "https://example.com",
            confirmLabel: "Add Link",
            cancelLabel: "Cancel");

        if (string.IsNullOrWhiteSpace(url) || string.Equals(url.Trim(), "https://", StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        Point center = Board.GetViewportCenterWorld();
        await Board.CreateLinkAtAsync(center.X - 140, center.Y - 56, url);
    }

    private async Task PasteAtCenterAsync()
    {
        Point center = Board.GetViewportCenterWorld();
        await Board.PasteAtAsync(center.X - 120, center.Y - 80);
    }

    private async Task AddFilesAsync()
    {
        var dialog = new OpenFileDialog
        {
            Title = "Add Files to Maswadda Board",
            Multiselect = true,
            CheckFileExists = true,
            Filter = "All Files (*.*)|*.*|Images (*.png;*.jpg;*.jpeg;*.webp;*.gif)|*.png;*.jpg;*.jpeg;*.webp;*.gif|Audio & Video (*.wav;*.mp3;*.m4a;*.mp4;*.webm)|*.wav;*.mp3;*.m4a;*.mp4;*.webm|Documents (*.pdf;*.txt;*.md)|*.pdf;*.txt;*.md"
        };

        if (dialog.ShowDialog() != true || dialog.FileNames.Length == 0)
        {
            return;
        }

        Point center = Board.GetViewportCenterWorld();
        await Board.ImportFilesAtAsync(dialog.FileNames, center.X - 140, center.Y - 80, copyToVault: null);
    }

    private async Task ToggleVoiceRecordingAsync()
    {
        if (Board.ActiveBoard is null)
        {
            return;
        }

        if (!IsRecording)
        {
            try
            {
                string absPath = _vault.AllocateVaultFilePath(Board.ActiveBoard.Id, ".wav", out string relPath);
                _activeRecordingRelativePath = relPath;
                Point center = Board.GetViewportCenterWorld();
                _activeRecordingTarget = new Point(center.X - 150, center.Y - 64);

                await _audioRecorder.StartRecordingAsync(absPath);
                StartRecordingTimer();
                _deliveryBus.Post(new RecordingStateMessage(true, TimeSpan.Zero));
                Notifications.Publish("Recording Started", "Capturing microphone audio...", ToastSeverity.Info, NotificationCategory.Feature);
            }
            catch (Exception ex)
            {
                StopRecordingTimer();
                _activeRecordingRelativePath = null;
                _deliveryBus.Post(new RecordingStateMessage(false, TimeSpan.Zero, ex.Message));
                Notifications.Publish(
                    "Microphone Unavailable",
                    "Could not start audio recording. Verify a working microphone is connected.",
                    ToastSeverity.Warning,
                    NotificationCategory.System,
                    ex.Message);
            }
        }
        else
        {
            StopRecordingTimer();
            using IOperationHandle op = _operationTracker.Begin("Saving voice note", "Finalizing WAV audio");
            try
            {
                long durationMs = await _audioRecorder.StopRecordingAsync();
                string? relPath = _activeRecordingRelativePath;
                _activeRecordingRelativePath = null;
                _deliveryBus.Post(new RecordingStateMessage(false, TimeSpan.Zero));

                if (!string.IsNullOrWhiteSpace(relPath))
                {
                    await Board.AddVoiceNoteAsync(relPath, durationMs, _activeRecordingTarget.X, _activeRecordingTarget.Y);
                }

                op.Complete("Voice note saved");
            }
            catch (Exception ex)
            {
                op.Fail("Voice recording failed", ex);
                _activeRecordingRelativePath = null;
                _deliveryBus.Post(new RecordingStateMessage(false, TimeSpan.Zero, ex.Message));
                ReportFault("Stop Voice Recording", ex);
            }
        }
    }

    private void StartRecordingTimer()
    {
        StopRecordingTimer();
        _recordingTimerCts = new CancellationTokenSource();
        CancellationToken ct = _recordingTimerCts.Token;
        DateTimeOffset startedAt = DateTimeOffset.UtcNow;

        _ = Task.Run(async () =>
        {
            using var timer = new PeriodicTimer(TimeSpan.FromMilliseconds(250));
            try
            {
                while (await timer.WaitForNextTickAsync(ct).ConfigureAwait(false))
                {
                    TimeSpan elapsed = DateTimeOffset.UtcNow - startedAt;
                    _deliveryBus.Post(new RecordingStateMessage(true, elapsed));
                }
            }
            catch (OperationCanceledException)
            {
                // Stopped cleanly.
            }
        }, ct);
    }

    private void StopRecordingTimer()
    {
        _recordingTimerCts?.Cancel();
        _recordingTimerCts?.Dispose();
        _recordingTimerCts = null;
    }

    private void OnRecordingStateReceived(RecordingStateMessage state)
    {
        IsRecording = state.IsRecording;
        RecordingElapsedText = state.Elapsed.TotalHours >= 1
            ? state.Elapsed.ToString(@"hh\:mm\:ss")
            : state.Elapsed.ToString(@"mm\:ss");

        if (!string.IsNullOrWhiteSpace(state.ErrorMessage))
        {
            _logger.LogWarning("Recording error reported via delivery bus: {Error}", state.ErrorMessage);
        }
    }

    private void OnCanvasItemUpdatedReceived(CanvasItemUpdatedMessage msg)
    {
        if (Board.ActiveBoard?.Id == msg.BoardId)
        {
            _ = Board.RefreshItemAsync(msg.ItemId);
        }
    }

    private void TriggerDebouncedSearch(string query)
    {
        _searchCts?.Cancel();
        _searchCts?.Dispose();

        if (string.IsNullOrWhiteSpace(query))
        {
            SearchResults.Clear();
            IsSearchPopupOpen = false;
            return;
        }

        _searchCts = new CancellationTokenSource();
        CancellationToken ct = _searchCts.Token;

        _ = Task.Run(async () =>
        {
            try
            {
                await Task.Delay(180, ct).ConfigureAwait(false);
                IReadOnlyList<SearchMatch> matches = await _workspace.SearchAsync(query.Trim(), boardId: null, ct).ConfigureAwait(false);

                await _deliveryBus.RunOnUiAsync(() =>
                {
                    if (ct.IsCancellationRequested)
                    {
                        return;
                    }

                    SearchResults.Clear();
                    foreach (SearchMatch match in matches)
                    {
                        SearchResults.Add(match);
                    }

                    IsSearchPopupOpen = SearchResults.Count > 0;
                }, ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                // Superseded by newer keystroke.
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "FTS5 search failed for query '{Query}'.", query);
            }
        }, ct);
    }

    private async Task JumpToSearchMatchAsync(SearchMatch match)
    {
        IsSearchPopupOpen = false;

        if (Board.ActiveBoard?.Id != match.BoardId)
        {
            BoardListItemViewModel? targetBoard = Boards.FirstOrDefault(b => b.Id == match.BoardId);
            if (targetBoard is not null)
            {
                Interlocked.Exchange(ref _suppressBoardSwitch, 1);
                SelectedBoard = targetBoard;
                Interlocked.Exchange(ref _suppressBoardSwitch, 0);
                await LoadBoardByIdAsync(targetBoard.Id);
            }
        }

        Board.CenterOnItem(match.ItemId);
    }

    private async Task CycleThemeAsync()
    {
        AppTheme next = SelectedTheme switch
        {
            AppTheme.Light => AppTheme.Dark,
            AppTheme.Dark => AppTheme.Dracula,
            _ => AppTheme.Light
        };

        SelectedTheme = next;
        await PersistThemeSafeAsync(next);
    }

    private async Task PersistThemeSafeAsync(AppTheme theme)
    {
        try
        {
            AppSettings updated = _settingsService.Current with { Theme = theme };
            await _settingsService.SaveAsync(updated);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed to persist selected theme {Theme}.", theme);
        }
    }

    private void OnSettingsChanged(AppSettings updated) =>
        _ = _deliveryBus.RunOnUiAsync(() => ApplySettings(updated));

    private void ApplySettings(AppSettings settings)
    {
        SelectedTheme = settings.Theme;
        Settings.LoadFromModel(settings);
        OnPropertyChanged(nameof(AiStatusBadge));
    }

    private void OpenLogsFolder()
    {
        string logsDir = MaswaddaStorageOptions.Default.LogsDirectory;
        try
        {
            Directory.CreateDirectory(logsDir);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Could not ensure logs directory exists.");
        }

        if (!_shellLauncher.OpenInDefaultApp(logsDir))
        {
            Notifications.Publish("Cannot Open Logs", "Could not open the logs directory.", ToastSeverity.Warning, details: logsDir);
        }
    }

    public async Task PrepareForCloseAsync()
    {
        if (IsRecording)
        {
            await ToggleVoiceRecordingAsync();
        }

        await Board.CommitAllEditsAsync();
    }

    public void HandleEscape()
    {
        if (Dialog.IsOpen)
        {
            Dialog.Cancel();
            return;
        }

        if (IsSearchPopupOpen)
        {
            IsSearchPopupOpen = false;
            return;
        }

        if (Board.IsConnectMode)
        {
            Board.CancelConnectMode();
            return;
        }

        if (Preview.IsOpen)
        {
            Preview.Close();
            return;
        }

        if (Operations.IsPopoverOpen)
        {
            Operations.IsPopoverOpen = false;
            return;
        }

        if (Settings.IsOpen)
        {
            Settings.Close();
            return;
        }

        if (AiWorkbench.IsOpen)
        {
            AiWorkbench.Close();
            return;
        }

        if (Notifications.IsDrawerOpen)
        {
            Notifications.IsDrawerOpen = false;
            return;
        }

        Board.ClearSelection();
    }

    private void ReportFault(string operation, Exception ex) =>
        Notifications.ReportCrash(operation, ex);

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        StopRecordingTimer();
        _searchCts?.Cancel();
        _searchCts?.Dispose();
        _recordingSub.Dispose();
        _itemUpdatedSub.Dispose();
        _settingsService.SettingsChanged -= OnSettingsChanged;
        Board.Dispose();
        Preview.Dispose();
        Notifications.Dispose();
        Operations.Dispose();
        AiWorkbench.Dispose();
    }
}
