using System.Collections.ObjectModel;
using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Input;
using Maswadda.Application.Models;
using Maswadda.Application.Ports;
using Maswadda.Application.Services;
using Maswadda.Domain.Entities;
using Maswadda.Domain.Enums;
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
    private Guid? _folderId;
    private bool _isPinned;
    private int _sortOrder;

    public BoardListItemViewModel(Board model)
    {
        Model = model ?? throw new ArgumentNullException(nameof(model));
        _title = model.Title;
        _editableTitle = model.Title;
        _folderId = model.FolderId;
        _isPinned = model.IsPinned;
        _sortOrder = model.SortOrder;
    }

    public Board Model { get; private set; }
    public Guid Id => Model.Id;
    public Guid? FolderId
    {
        get => _folderId;
        private set => SetProperty(ref _folderId, value);
    }

    public bool IsPinned
    {
        get => _isPinned;
        private set => SetProperty(ref _isPinned, value);
    }

    public int SortOrder
    {
        get => _sortOrder;
        private set => SetProperty(ref _sortOrder, value);
    }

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
        FolderId = updated.FolderId;
        IsPinned = updated.IsPinned;
        SortOrder = updated.SortOrder;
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
    private readonly IHardwareTelemetryPort? _telemetry;
    private readonly IBoardRasterExportPort? _boardRasterizer;
    private readonly IDisposable _recordingSub;
    private readonly IDisposable _itemUpdatedSub;

    private HardwareTelemetrySnapshot? _telemetrySnapshot;

    private BoardListItemViewModel? _selectedBoard;
    private string _searchQuery = string.Empty;
    private bool _isSearchPopupOpen;
    private bool _isSidebarOpen = true;
    private AppTheme _selectedTheme = AppTheme.Light;
    private bool _isRecording;
    private string _recordingElapsedText = "00:00";
    private string? _activeRecordingRelativePath;
    private Point _activeRecordingTarget;
    private readonly Stack<(Guid BoardId, string Title)> _boardHistory = new();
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
        DialogViewModel? dialog = null,
        QuickOpenViewModel? quickOpen = null,
        IHardwareTelemetryPort? telemetry = null,
        IBoardRasterExportPort? boardRasterizer = null,
        TasksDashboardViewModel? tasks = null,
        PadOptionsViewModel? padOptions = null)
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
        QuickOpen = quickOpen ?? new QuickOpenViewModel(notifications);
        _logger = logger;
        _telemetry = telemetry;
        _boardRasterizer = boardRasterizer;
        Tasks = tasks;
        PadOptions = padOptions;

        CreateBoardCommand = new AsyncRelayCommand(CreateBoardAsync, onError: ex => ReportFault("Create Board", ex));
        CreateFolderCommand = new AsyncRelayCommand(CreateFolderAsync, onError: ex => ReportFault("Create Folder", ex));
        ToggleFolderCollapsedCommand = new AsyncRelayCommand<BoardFolderViewModel>(ToggleFolderCollapsedAsync, onError: ex => ReportFault("Toggle Folder", ex));
        StartRenameFolderCommand = new RelayCommand<BoardFolderViewModel>(StartRenameFolder, onError: ex => ReportFault("Rename Folder", ex));
        CommitRenameFolderCommand = new AsyncRelayCommand<BoardFolderViewModel>(CommitRenameFolderAsync, onError: ex => ReportFault("Rename Folder", ex));
        DeleteFolderCommand = new AsyncRelayCommand<BoardFolderViewModel>(DeleteFolderAsync, onError: ex => ReportFault("Delete Folder", ex));

        StartRenameBoardCommand = new RelayCommand<BoardListItemViewModel>(b => StartRenameBoard(b ?? SelectedBoard), onError: ex => ReportFault("Rename Board", ex));
        CommitRenameBoardCommand = new AsyncRelayCommand<BoardListItemViewModel>(b => CommitRenameBoardAsync(b ?? SelectedBoard), onError: ex => ReportFault("Rename Board", ex));
        CancelRenameBoardCommand = new RelayCommand<BoardListItemViewModel>(b => CancelRenameBoard(b ?? SelectedBoard), onError: ex => ReportFault("Cancel Rename", ex));
        DeleteBoardCommand = new AsyncRelayCommand<BoardListItemViewModel>(b => DeleteBoardAsync(b ?? SelectedBoard), _ => Boards.Count > 0, ex => ReportFault("Delete Board", ex));
        TogglePinBoardCommand = new AsyncRelayCommand<BoardListItemViewModel>(b => TogglePinBoardAsync(b ?? SelectedBoard), onError: ex => ReportFault("Pin Board", ex));
        MoveBoardToFolderCommand = new AsyncRelayCommand<(BoardListItemViewModel Board, BoardFolderViewModel? Folder)>(MoveBoardToFolderAsync, onError: ex => ReportFault("Move Board", ex));
        RemoveBoardFromFolderCommand = new AsyncRelayCommand<BoardListItemViewModel>(RemoveBoardFromFolderAsync, onError: ex => ReportFault("Remove from Folder", ex));
        MoveBoardUpCommand = new AsyncRelayCommand<BoardListItemViewModel>(b => ReorderBoardAsync(b ?? SelectedBoard, -1), onError: ex => ReportFault("Reorder Board", ex));
        MoveBoardDownCommand = new AsyncRelayCommand<BoardListItemViewModel>(b => ReorderBoardAsync(b ?? SelectedBoard, 1), onError: ex => ReportFault("Reorder Board", ex));
        NavigateBackBoardCommand = new AsyncRelayCommand(NavigateBackBoardAsync, () => CanGoBackBoard, ex => ReportFault("Navigate Back", ex));
        ExportBoardPngCommand = new RelayCommand(() => ExportBoardImageRequested?.Invoke(this, EventArgs.Empty), onError: ex => ReportFault("Export Board Image", ex));
        ExportStudySheetCommand = new RelayCommand<object>(p => ExportStudySheetRequested?.Invoke(this, ParsePaperStyle(p)), onError: ex => ReportFault("Export Study Sheet", ex));

        NewNoteCommand = new AsyncRelayCommand(CreateNoteAtCenterAsync, onError: ex => ReportFault("Create Note", ex));
        NewBulletListCommand = new AsyncRelayCommand(() => CreatePresetAtCenterAsync(CanvasItemType.BulletList), onError: ex => ReportFault("Create Bullet List", ex));
        NewTaskListCommand = new AsyncRelayCommand(() => CreatePresetAtCenterAsync(CanvasItemType.TaskList), onError: ex => ReportFault("Create Task List", ex));
        NewCodeSnippetCommand = new AsyncRelayCommand(() => CreatePresetAtCenterAsync(CanvasItemType.Code), onError: ex => ReportFault("Create Code Block", ex));
        NewTreeViewCommand = new AsyncRelayCommand(() => CreatePresetAtCenterAsync(CanvasItemType.TreeView), onError: ex => ReportFault("Create Tree View", ex));
        NewMarkdownCommand = new AsyncRelayCommand(() => CreatePresetAtCenterAsync(CanvasItemType.Markdown), onError: ex => ReportFault("Create Markdown Card", ex));
        NewSectionHeaderCommand = new AsyncRelayCommand(() => CreatePresetAtCenterAsync(CanvasItemType.SectionHeader), onError: ex => ReportFault("Create Section Header", ex));
        NewCalloutCommand = new AsyncRelayCommand(() => CreatePresetAtCenterAsync(CanvasItemType.Callout), onError: ex => ReportFault("Create Callout", ex));
        NewLinkCommand = new AsyncRelayCommand(() => CreateWebElementAtCenterAsync(CanvasItemType.Link), onError: ex => ReportFault("Create Link", ex));
        NewEmbedBrowserCommand = new AsyncRelayCommand(() => CreateWebElementAtCenterAsync(CanvasItemType.EmbedBrowser), onError: ex => ReportFault("Create Browser Card", ex));
        NewFolderShortcutCommand = new AsyncRelayCommand(CreateFolderShortcutAtCenterAsync, onError: ex => ReportFault("Create Folder Shortcut", ex));
        NewAppShortcutCommand = new AsyncRelayCommand(CreateAppShortcutAtCenterAsync, onError: ex => ReportFault("Create App Shortcut", ex));
        NewBoardPortalCommand = new AsyncRelayCommand(CreateBoardPortalAtCenterAsync, onError: ex => ReportFault("Create Pad Portal", ex));
        ToggleVoiceRecordingCommand = new AsyncRelayCommand(ToggleVoiceRecordingAsync, onError: ex => ReportFault("Voice Recording", ex));
        PasteCommand = new AsyncRelayCommand(PasteAtCenterAsync, onError: ex => ReportFault("Paste", ex));
        OpenQuickOpenCommand = new AsyncRelayCommand(() => OpenQuickOpenAsync(commandMode: false), onError: ex => ReportFault("Quick Open", ex));
        OpenCommandPaletteCommand = new AsyncRelayCommand(() => OpenQuickOpenAsync(commandMode: true), onError: ex => ReportFault("Command Palette", ex));

        ToggleThemeCommand = new AsyncRelayCommand(CycleThemeAsync, onError: ex => ReportFault("Switch Theme", ex));
        ToggleSidebarCommand = new RelayCommand(() => IsSidebarOpen = !IsSidebarOpen, onError: ex => ReportFault("Toggle Sidebar", ex));
        OpenLogsFolderCommand = new RelayCommand(OpenLogsFolder, onError: ex => ReportFault("Open Logs", ex));
        JumpToSearchMatchCommand = new AsyncRelayCommand<SearchMatch>(m => m is not null ? JumpToSearchMatchAsync(m) : Task.CompletedTask, onError: ex => ReportFault("Jump to Search Match", ex));
        ClearSearchCommand = new RelayCommand(() => { SearchQuery = string.Empty; SearchResults.Clear(); IsSearchPopupOpen = false; }, onError: ex => ReportFault("Clear Search", ex));

        Board.NavigateToBoardRequested += (_, targetBoardId) => _ = NavigateToBoardAsync(targetBoardId, pushHistory: true);
        if (Tasks is not null)
        {
            Tasks.OpenCardRequested += OnTaskOpenCardRequested;
        }

        // Opening another pad (sidebar, portal, search) leaves the Settings page and shows that pad.
        Board.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(BoardViewModel.ActiveBoard) && Settings.IsOpen)
            {
                Settings.Close();
            }
        };

        // The Settings page takes the whole content area: close the board-level panels it would cover.
        Settings.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(SettingsViewModel.IsOpen) && Settings.IsOpen)
            {
                Tasks?.Close();
                if (PadOptions is not null)
                {
                    PadOptions.IsOpen = false;
                }
            }
        };

        Preview.SpawnTextCardRequested += OnPreviewSpawnTextCardRequested;
        _recordingSub = _deliveryBus.Subscribe<RecordingStateMessage>(OnRecordingStateReceived);
        _itemUpdatedSub = _deliveryBus.Subscribe<CanvasItemUpdatedMessage>(OnCanvasItemUpdatedReceived);
        _settingsService.SettingsChanged += OnSettingsChanged;
        if (_telemetry is not null)
        {
            _telemetrySnapshot = _telemetry.GetSnapshot();
            _telemetry.SnapshotChanged += OnTelemetrySnapshotChanged;
        }
    }

    public event EventHandler<AppTheme>? ThemeChanged;
    public event EventHandler? ExportBoardImageRequested;
    /// <summary>Raised by Export ▾ › Study sheet; carries the chosen paper style (null = the Settings default).</summary>
    public event EventHandler<StudySheetPaperStyle?>? ExportStudySheetRequested;

    public IReadOnlyList<AppTheme> AvailableThemes { get; } = Enum.GetValues<AppTheme>();

    public BoardViewModel Board { get; }
    public QuickPreviewViewModel Preview { get; }
    public NotificationCenterViewModel Notifications { get; }
    public OperationsProgressViewModel Operations { get; }
    public SettingsViewModel Settings { get; }
    public AiWorkbenchViewModel AiWorkbench { get; }
    public DialogViewModel Dialog { get; }
    public QuickOpenViewModel QuickOpen { get; }

    /// <summary>Tasks dashboard (toolbar tasks pill); null only in tests that do not need it.</summary>
    public TasksDashboardViewModel? Tasks { get; }

    /// <summary>"Pad ▾" popover on the canvas toolbar (background gallery and snap grid).</summary>
    public PadOptionsViewModel? PadOptions { get; }

    /// <summary>Settings › General › "Include the pad background in PNG exports".</summary>
    public bool ExportIncludesBackground => _settingsService.Current.ExportIncludesBackground;

    /// <summary>Paper styles offered under Export ▾ › Study sheet.</summary>
    public IReadOnlyList<StudySheetPaperStyle> StudySheetPaperStyles { get; } = Enum.GetValues<StudySheetPaperStyle>();
    public ObservableCollection<BoardListItemViewModel> Boards { get; } = [];
    public ObservableCollection<BoardFolderViewModel> Folders { get; } = [];
    public ObservableCollection<BoardListItemViewModel> PinnedBoards { get; } = [];
    public ObservableCollection<BoardListItemViewModel> UngroupedBoards { get; } = [];
    public ObservableCollection<SearchMatch> SearchResults { get; } = [];

    public bool CanGoBackBoard => _boardHistory.Count > 0;
    public string BackBreadcrumbText => _boardHistory.Count > 0 ? $"← {_boardHistory.Peek().Title}" : string.Empty;

    public string AiStatusBadge => !_settingsService.Current.EnableAiFeatures
        ? "Idrak AI (Off)"
        : _aiCapabilities.IsConfigured
            ? $"{_aiCapabilities.ProviderName} AI"
            : "Idrak AI";

    public string TelemetryBadgeText
    {
        get
        {
            HardwareTelemetrySnapshot? s = _telemetrySnapshot ?? _telemetry?.GetSnapshot();
            if (s is null)
            {
                return "CPU";
            }

            string mem = s.TotalMemoryBytes is > 0 && s.UsedMemoryBytes.HasValue
                ? string.Create(CultureInfo.InvariantCulture, $" • {s.UsedMemoryBytes.Value / (1024.0 * 1024.0 * 1024.0):0.0}/{s.TotalMemoryBytes.Value / (1024.0 * 1024.0 * 1024.0):0.0}GB")
                : s.UsedMemoryBytes is > 0
                    ? string.Create(CultureInfo.InvariantCulture, $" • {s.UsedMemoryBytes.Value / (1024.0 * 1024.0):0}MB")
                    : string.Empty;

            string tok = s.LastTokensPerSecond > 0.05
                ? string.Create(CultureInfo.InvariantCulture, $" • {s.LastTokensPerSecond:0.0} tok/s")
                : string.Empty;

            return $"{s.ActiveBackend}{mem}{tok}";
        }
    }

    public string TelemetryTooltip
    {
        get
        {
            HardwareTelemetrySnapshot? s = _telemetrySnapshot ?? _telemetry?.GetSnapshot();
            if (s is null)
            {
                return "Hardware Telemetry";
            }

            return string.Create(
                CultureInfo.InvariantCulture,
                $"Backend: {s.ActiveBackend} ({s.DeviceName})\nCached Models: {s.LoadedModelsCount}\nLast Throughput: {s.LastTokensPerSecond:0.0} tok/s");
        }
    }

    public ICommand CreateBoardCommand { get; }
    public ICommand CreateFolderCommand { get; }
    public ICommand ToggleFolderCollapsedCommand { get; }
    public ICommand StartRenameFolderCommand { get; }
    public ICommand CommitRenameFolderCommand { get; }
    public ICommand DeleteFolderCommand { get; }
    public ICommand StartRenameBoardCommand { get; }
    public ICommand CommitRenameBoardCommand { get; }
    public ICommand CancelRenameBoardCommand { get; }
    public ICommand DeleteBoardCommand { get; }
    public ICommand TogglePinBoardCommand { get; }
    public ICommand MoveBoardToFolderCommand { get; }
    public ICommand RemoveBoardFromFolderCommand { get; }
    public ICommand MoveBoardUpCommand { get; }
    public ICommand MoveBoardDownCommand { get; }
    public ICommand NavigateBackBoardCommand { get; }
    public ICommand ExportBoardPngCommand { get; }
    public ICommand ExportStudySheetCommand { get; }

    public ICommand NewNoteCommand { get; }
    public ICommand NewBulletListCommand { get; }
    public ICommand NewTaskListCommand { get; }
    public ICommand NewCodeSnippetCommand { get; }
    public ICommand NewTreeViewCommand { get; }
    public ICommand NewMarkdownCommand { get; }
    public ICommand NewSectionHeaderCommand { get; }
    public ICommand NewCalloutCommand { get; }
    public ICommand NewLinkCommand { get; }
    public ICommand NewEmbedBrowserCommand { get; }
    public ICommand NewFolderShortcutCommand { get; }
    public ICommand NewAppShortcutCommand { get; }
    public ICommand NewBoardPortalCommand { get; }
    public ICommand ToggleVoiceRecordingCommand { get; }
    public ICommand PasteCommand { get; }
    public ICommand OpenQuickOpenCommand { get; }
    public ICommand OpenCommandPaletteCommand { get; }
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
            IReadOnlyList<BoardFolder> allFolders = await _workspace.GetFoldersAsync();

            Boards.Clear();
            foreach (Board b in allBoards)
            {
                Boards.Add(new BoardListItemViewModel(b));
            }

            Folders.Clear();
            foreach (BoardFolder f in allFolders)
            {
                Folders.Add(new BoardFolderViewModel(f));
            }

            RebuildSidebarGroups();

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

    public void RebuildSidebarGroups()
    {
        PinnedBoards.Clear();
        UngroupedBoards.Clear();
        foreach (BoardFolderViewModel folder in Folders)
        {
            folder.Boards.Clear();
        }

        IOrderedEnumerable<BoardListItemViewModel> ordered = Boards
            .OrderByDescending(b => b.IsPinned)
            .ThenBy(b => b.SortOrder)
            .ThenByDescending(b => b.Model.UpdatedAt);

        foreach (BoardListItemViewModel board in ordered)
        {
            if (board.IsPinned)
            {
                PinnedBoards.Add(board);
                continue;
            }

            BoardFolderViewModel? group = board.FolderId.HasValue
                ? Folders.FirstOrDefault(f => f.Id == board.FolderId.Value)
                : null;
            if (group is not null)
            {
                group.Boards.Add(board);
            }
            else
            {
                UngroupedBoards.Add(board);
            }
        }
    }

    public async Task NavigateToBoardAsync(Guid boardId, bool pushHistory = true)
    {
        if (Board.ActiveBoard?.Id == boardId)
        {
            return;
        }

        BoardListItemViewModel? next = Boards.FirstOrDefault(b => b.Id == boardId);
        if (next is null)
        {
            Notifications.Publish("Scratchpad Missing", "Target scratchpad was deleted or does not exist.", ToastSeverity.Warning);
            return;
        }

        if (pushHistory && Board.ActiveBoard is { } current)
        {
            _boardHistory.Push((current.Id, current.Title));
            NotifyHistoryChanged();
        }

        Interlocked.Exchange(ref _suppressBoardSwitch, 1);
        SelectedBoard = next;
        Interlocked.Exchange(ref _suppressBoardSwitch, 0);
        await LoadBoardByIdAsync(next.Id);
    }

    private async Task NavigateBackBoardAsync()
    {
        if (_boardHistory.Count == 0)
        {
            return;
        }

        (Guid prevId, _) = _boardHistory.Pop();
        NotifyHistoryChanged();
        await NavigateToBoardAsync(prevId, pushHistory: false);
    }

    private void NotifyHistoryChanged()
    {
        OnPropertyChanged(nameof(CanGoBackBoard));
        OnPropertyChanged(nameof(BackBreadcrumbText));
        ((AsyncRelayCommand)NavigateBackBoardCommand).NotifyCanExecuteChanged();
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
        RebuildSidebarGroups();

        Interlocked.Exchange(ref _suppressBoardSwitch, 1);
        SelectedBoard = item;
        Interlocked.Exchange(ref _suppressBoardSwitch, 0);

        await LoadBoardByIdAsync(created.Id);
        ((AsyncRelayCommand)DeleteBoardCommand).NotifyCanExecuteChanged();
        Notifications.Publish("Board Created", $"Switched to \"{created.Title}\".", ToastSeverity.Success);
    }

    private async Task CreateFolderAsync()
    {
        string? name = await Dialog.PromptAsync(
            "New Folder Group",
            "Enter a name for the folder to group scratchpads:",
            initialValue: $"Group {Folders.Count + 1}",
            placeholder: "Project Ideas",
            confirmLabel: "Create Folder",
            cancelLabel: "Cancel");

        if (string.IsNullOrWhiteSpace(name))
        {
            return;
        }

        BoardFolder folder = await _workspace.CreateFolderAsync(name.Trim(), Folders.Count);
        Folders.Add(new BoardFolderViewModel(folder));
        RebuildSidebarGroups();
    }

    private async Task ToggleFolderCollapsedAsync(BoardFolderViewModel? folder)
    {
        if (folder is null)
        {
            return;
        }

        folder.Model.SetCollapsed(!folder.IsCollapsed, DateTimeOffset.UtcNow);
        folder.IsCollapsed = folder.Model.IsCollapsed;
        await _workspace.SaveFolderAsync(folder.Model);
    }

    private static void StartRenameFolder(BoardFolderViewModel? folder)
    {
        if (folder is null)
        {
            return;
        }

        folder.EditableName = folder.Name;
        folder.IsRenaming = true;
    }

    private async Task CommitRenameFolderAsync(BoardFolderViewModel? folder)
    {
        if (folder is null || !folder.IsRenaming)
        {
            return;
        }

        folder.IsRenaming = false;
        string trimmed = folder.EditableName.Trim();
        if (string.IsNullOrWhiteSpace(trimmed) || trimmed == folder.Name)
        {
            folder.EditableName = folder.Name;
            return;
        }

        folder.Model.Rename(trimmed, DateTimeOffset.UtcNow);
        folder.Name = trimmed;
        await _workspace.SaveFolderAsync(folder.Model);
    }

    private async Task DeleteFolderAsync(BoardFolderViewModel? folder)
    {
        if (folder is null)
        {
            return;
        }

        await _workspace.DeleteFolderAsync(folder.Id);
        foreach (BoardListItemViewModel b in Boards.Where(b => b.FolderId == folder.Id))
        {
            b.Model.MoveToFolder(null, DateTimeOffset.UtcNow);
            b.UpdateModel(b.Model);
        }

        Folders.Remove(folder);
        RebuildSidebarGroups();
    }

    private async Task TogglePinBoardAsync(BoardListItemViewModel? board)
    {
        if (board is null)
        {
            return;
        }

        board.Model.SetPinned(!board.IsPinned, DateTimeOffset.UtcNow);
        await _workspace.SaveBoardAsync(board.Model);
        board.UpdateModel(board.Model);
        RebuildSidebarGroups();
    }

    private async Task MoveBoardToFolderAsync((BoardListItemViewModel Board, BoardFolderViewModel? Folder) args)
    {
        if (args.Board is null)
        {
            return;
        }

        args.Board.Model.MoveToFolder(args.Folder?.Id, DateTimeOffset.UtcNow);
        await _workspace.SaveBoardAsync(args.Board.Model);
        args.Board.UpdateModel(args.Board.Model);
        RebuildSidebarGroups();
    }

    private async Task RemoveBoardFromFolderAsync(BoardListItemViewModel? board)
    {
        if (board is null)
        {
            return;
        }

        board.Model.MoveToFolder(null, DateTimeOffset.UtcNow);
        await _workspace.SaveBoardAsync(board.Model);
        board.UpdateModel(board.Model);
        RebuildSidebarGroups();
    }

    private async Task ReorderBoardAsync(BoardListItemViewModel? board, int delta)
    {
        if (board is null)
        {
            return;
        }

        List<BoardListItemViewModel> list = Boards
            .OrderByDescending(b => b.IsPinned)
            .ThenBy(b => b.SortOrder)
            .ToList();
        int idx = list.IndexOf(board);
        int targetIdx = idx + delta;
        if (idx < 0 || targetIdx < 0 || targetIdx >= list.Count)
        {
            return;
        }

        (list[idx], list[targetIdx]) = (list[targetIdx], list[idx]);
        DateTimeOffset now = DateTimeOffset.UtcNow;
        for (int i = 0; i < list.Count; i++)
        {
            list[i].Model.SetSortOrder(i, now);
            await _workspace.SaveBoardAsync(list[i].Model);
            list[i].UpdateModel(list[i].Model);
        }

        RebuildSidebarGroups();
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

        RebuildSidebarGroups();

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

    private async Task CreatePresetAtCenterAsync(CanvasItemType type)
    {
        Point center = Board.GetViewportCenterWorld();
        await Board.CreatePresetElementAtAsync(type, center.X - 150, center.Y - 100);
    }

    private async Task CreateWebElementAtCenterAsync(CanvasItemType type)
    {
        bool isBrowser = type == CanvasItemType.EmbedBrowser;
        string? url = await Dialog.PromptAsync(
            isBrowser ? "Add Embedded Web Browser" : "Add Web Link",
            isBrowser ? "Enter URL to browse interactively on the scratchpad:" : "Enter webpage URL to pin onto the board:",
            initialValue: "https://",
            placeholder: "https://example.com",
            confirmLabel: "Add",
            cancelLabel: "Cancel");

        if (string.IsNullOrWhiteSpace(url) || string.Equals(url.Trim(), "https://", StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        string normalized = url.Trim();
        if (!normalized.Contains("://", StringComparison.Ordinal))
        {
            normalized = $"https://{normalized}";
        }

        Point center = Board.GetViewportCenterWorld();
        if (isBrowser)
        {
            await Board.CreateElementAtAsync(
                CanvasItemType.EmbedBrowser,
                center.X - 230,
                center.Y - 170,
                title: Uri.TryCreate(normalized, UriKind.Absolute, out Uri? u) ? u.Host : "Browser",
                textContent: normalized,
                enterEditMode: false);
        }
        else
        {
            await Board.CreateLinkAtAsync(center.X - 150, center.Y - 65, normalized);
        }
    }

    private async Task CreateFolderShortcutAtCenterAsync()
    {
        var dialog = new OpenFolderDialog
        {
            Title = "Select Local Folder Shortcut"
        };

        if (dialog.ShowDialog() != true || string.IsNullOrWhiteSpace(dialog.FolderName))
        {
            return;
        }

        string folderPath = dialog.FolderName;
        string name = Path.GetFileName(folderPath.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
        Point center = Board.GetViewportCenterWorld();
        await Board.CreateElementAtAsync(
            CanvasItemType.FolderShortcut,
            center.X - 140,
            center.Y - 62,
            title: string.IsNullOrWhiteSpace(name) ? folderPath : name,
            textContent: folderPath,
            filePath: folderPath,
            originalFileName: name,
            enterEditMode: false);
    }

    private async Task CreateAppShortcutAtCenterAsync()
    {
        var dialog = new OpenFileDialog
        {
            Title = "Select App / Executable Shortcut",
            CheckFileExists = true,
            Filter = "Applications & Shortcuts (*.exe;*.lnk;*.bat;*.cmd)|*.exe;*.lnk;*.bat;*.cmd|All Files (*.*)|*.*"
        };

        if (dialog.ShowDialog() != true || string.IsNullOrWhiteSpace(dialog.FileName))
        {
            return;
        }

        string appPath = dialog.FileName;
        Point center = Board.GetViewportCenterWorld();
        await Board.CreateElementAtAsync(
            CanvasItemType.AppShortcut,
            center.X - 140,
            center.Y - 62,
            title: Path.GetFileNameWithoutExtension(appPath),
            textContent: appPath,
            filePath: appPath,
            originalFileName: Path.GetFileName(appPath),
            enterEditMode: false);
    }

    private async Task CreateBoardPortalAtCenterAsync()
    {
        List<BoardListItemViewModel> others = Boards.Where(b => b.Id != Board.ActiveBoard?.Id).ToList();
        if (others.Count == 0)
        {
            Board extra = await _workspace.CreateBoardAsync($"Sub-Pad {Boards.Count + 1}");
            var newVm = new BoardListItemViewModel(extra);
            Boards.Add(newVm);
            RebuildSidebarGroups();
            others.Add(newVm);
        }

        BoardListItemViewModel target = others[0];
        if (others.Count > 1)
        {
            string? picked = await Dialog.PromptAsync(
                "Link Another Scratchpad",
                $"Target board name (available: {string.Join(", ", others.Select(o => o.Title))}):",
                initialValue: target.Title,
                confirmLabel: "Create Pad Link",
                cancelLabel: "Cancel");
            if (string.IsNullOrWhiteSpace(picked))
            {
                return;
            }

            target = others.FirstOrDefault(o => string.Equals(o.Title, picked.Trim(), StringComparison.OrdinalIgnoreCase))
                ?? others.FirstOrDefault(o => o.Title.Contains(picked.Trim(), StringComparison.OrdinalIgnoreCase))
                ?? target;
        }

        Point center = Board.GetViewportCenterWorld();
        await Board.CreateElementAtAsync(
            CanvasItemType.BoardPortal,
            center.X - 140,
            center.Y - 67,
            title: $"Pad: {target.Title}",
            textContent: target.Id.ToString("D"),
            borderColor: "#8B5CF6",
            enterEditMode: false);
    }

    private async Task OpenQuickOpenAsync(bool commandMode)
    {
        List<QuickOpenEntry> entries = [];

        entries.Add(new QuickOpenEntry(QuickOpenKind.Command, "CMD", "Theme: Cycle Light / Dark / Dracula", "Appearance", "Alt+T", () => ToggleThemeCommand.Execute(null)));
        entries.Add(new QuickOpenEntry(QuickOpenKind.Command, "CMD", "Export Scratchpad as PNG Image", "Render full board to image file", "Ctrl+E", () => ExportBoardPngCommand.Execute(null)));
        entries.Add(new QuickOpenEntry(QuickOpenKind.Command, "CMD", "Fold All Elements", "Collapse all cards on current pad", null, () => Board.FoldAllCommand.Execute(null)));
        entries.Add(new QuickOpenEntry(QuickOpenKind.Command, "CMD", "Unfold All Elements", "Expand all cards on current pad", null, () => Board.UnfoldAllCommand.Execute(null)));
        entries.Add(new QuickOpenEntry(QuickOpenKind.Command, "CMD", "Fit All Elements to Screen", "Auto-zoom viewport", "Ctrl+0", () => Board.FitToContentCommand.Execute(null)));
        entries.Add(new QuickOpenEntry(QuickOpenKind.Command, "CMD", "New Text Note", "Create note card", "Ctrl+N", () => NewNoteCommand.Execute(null)));
        entries.Add(new QuickOpenEntry(QuickOpenKind.Command, "CMD", "New Code Snippet", "Create code block with language & line numbers", null, () => NewCodeSnippetCommand.Execute(null)));
        entries.Add(new QuickOpenEntry(QuickOpenKind.Command, "CMD", "New Bullet List", "Create interactive bulleted list", null, () => NewBulletListCommand.Execute(null)));
        entries.Add(new QuickOpenEntry(QuickOpenKind.Command, "CMD", "New Task Checklist", "Create checkable multi-task card", null, () => NewTaskListCommand.Execute(null)));
        entries.Add(new QuickOpenEntry(QuickOpenKind.Command, "CMD", "New Foldable Tree View", "Create hierarchical foldable outline", null, () => NewTreeViewCommand.Execute(null)));
        entries.Add(new QuickOpenEntry(QuickOpenKind.Command, "CMD", "New Embedded Web Browser", "Browse URL right inside pad / previewer", null, () => NewEmbedBrowserCommand.Execute(null)));
        entries.Add(new QuickOpenEntry(QuickOpenKind.Command, "CMD", "New Folder Shortcut", "Pin local folder opening in Explorer", null, () => NewFolderShortcutCommand.Execute(null)));
        entries.Add(new QuickOpenEntry(QuickOpenKind.Command, "CMD", "New App Shortcut", "Pin executable/app launcher", null, () => NewAppShortcutCommand.Execute(null)));
        entries.Add(new QuickOpenEntry(QuickOpenKind.Command, "CMD", "New Nested Pad Link", "Link another scratchpad for instant navigation", null, () => NewBoardPortalCommand.Execute(null)));
        entries.Add(new QuickOpenEntry(QuickOpenKind.Command, "CMD", "New Folder Group (Sidebar)", "Group boards cleanly into a folder", null, () => CreateFolderCommand.Execute(null)));
        entries.Add(new QuickOpenEntry(QuickOpenKind.Command, "CMD", "Open Idrak AI Workbench", "Run local AI assistant", null, () => AiWorkbench.ToggleDrawerCommand.Execute(null)));
        entries.Add(new QuickOpenEntry(QuickOpenKind.Command, "CMD", "Open Settings & AI Preferences", "Configure app and Idrak device", "Ctrl+,", () => Settings.OpenSettingsCommand.Execute(null)));

        if (!commandMode)
        {
            foreach (CanvasItemViewModel item in Board.Items)
            {
                CanvasItemViewModel capturedItem = item;
                string previewSub = string.IsNullOrWhiteSpace(capturedItem.TextContent)
                    ? (capturedItem.OriginalFileName ?? "Active Board Element")
                    : capturedItem.TextContent.Replace('\n', ' ');
                if (previewSub.Length > 72)
                {
                    previewSub = $"{previewSub[..69]}...";
                }

                entries.Add(new QuickOpenEntry(
                    QuickOpenKind.Element,
                    capturedItem.TypeBadge,
                    capturedItem.Title,
                    previewSub,
                    null,
                    () => Board.CenterOnItem(capturedItem.Id)));
            }

            foreach (BoardListItemViewModel b in Boards)
            {
                BoardListItemViewModel capturedBoard = b;
                entries.Add(new QuickOpenEntry(
                    QuickOpenKind.Board,
                    capturedBoard.IsPinned ? "PIN" : "PAD",
                    capturedBoard.Title,
                    "Switch to scratchpad",
                    null,
                    () => _ = NavigateToBoardAsync(capturedBoard.Id, pushHistory: true)));
            }

            foreach (BoardFolderViewModel f in Folders)
            {
                BoardFolderViewModel capturedFolder = f;
                entries.Add(new QuickOpenEntry(
                    QuickOpenKind.Folder,
                    "GRP",
                    capturedFolder.Name,
                    $"{capturedFolder.Boards.Count} pad(s)",
                    null,
                    () => { IsSidebarOpen = true; capturedFolder.IsCollapsed = false; }));
            }
        }

        QuickOpen.Open(commandMode, entries);
        await Task.CompletedTask;
    }

    public void ReopenSearchPopup()
    {
        if (!string.IsNullOrWhiteSpace(SearchQuery))
        {
            if (SearchResults.Count > 0)
            {
                IsSearchPopupOpen = true;
            }
            else
            {
                TriggerDebouncedSearch(SearchQuery);
            }
        }
    }

    private async Task PasteAtCenterAsync()
    {
        Point center = Board.GetViewportCenterWorld();
        await Board.PasteAtAsync(center.X - 120, center.Y - 80);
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

                    // Settings > General "Longest voice note": stop and save automatically at the limit.
                    TimeSpan limit = TimeSpan.FromMinutes(Math.Clamp(_settingsService.Current.MaxVoiceNoteMinutes, 1, 120));
                    if (elapsed >= limit)
                    {
                        await _deliveryBus.RunOnUiAsync(async () =>
                        {
                            if (IsRecording)
                            {
                                await ToggleVoiceRecordingAsync();
                                Notifications.Publish("Voice Note Saved", $"Recording stopped at the {limit.TotalMinutes:0}-minute limit (Settings › General).", ToastSeverity.Info, NotificationCategory.Feature);
                            }
                        }, CancellationToken.None).ConfigureAwait(false);
                        break;
                    }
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

    private void OnTelemetrySnapshotChanged(HardwareTelemetrySnapshot snapshot) =>
        _ = _deliveryBus.RunOnUiAsync(() =>
        {
            _telemetrySnapshot = snapshot;
            OnPropertyChanged(nameof(TelemetryBadgeText));
            OnPropertyChanged(nameof(TelemetryTooltip));
        });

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
        if (QuickOpen.IsOpen)
        {
            QuickOpen.Close();
            return;
        }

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

        if (PadOptions?.IsOpen == true)
        {
            PadOptions.IsOpen = false;
            return;
        }

        if (Tasks?.IsOpen == true)
        {
            Tasks.Close();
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

    private static StudySheetPaperStyle? ParsePaperStyle(object? parameter) => parameter switch
    {
        StudySheetPaperStyle style => style,
        string text when Enum.TryParse(text, ignoreCase: true, out StudySheetPaperStyle parsed) => parsed,
        _ => null
    };

    private void OnTaskOpenCardRequested(object? sender, (Guid BoardId, Guid ItemId) target) =>
        _ = _deliveryBus.RunOnUiAsync(async () =>
        {
            try
            {
                Settings.Close();
                if (Board.ActiveBoard?.Id != target.BoardId)
                {
                    await NavigateToBoardAsync(target.BoardId, pushHistory: true);
                }

                Board.CenterOnItem(target.ItemId);
            }
            catch (Exception ex)
            {
                ReportFault("Open Task Card", ex);
            }
        });

    private void OnPreviewSpawnTextCardRequested(object? sender, SpawnCardFromPreviewRequest req)
    {
        _ = _deliveryBus.RunOnUiAsync(async () =>
        {
            if (Board.ActiveBoard is null)
            {
                return;
            }

            Point center = Board.GetViewportCenterWorld();
            CanvasItemViewModel? vm = await Board.CreateTextNoteWithContentAsync(
                center.X - 140,
                center.Y - 80,
                req.Title,
                req.Content,
                select: true);

            if (vm is not null && req.IsRightToLeft)
            {
                vm.ApplyDirectionFromText(req.Content);
            }

            Notifications.Publish("OCR Line Card", $"Created \"{req.Title}\" on board.", ToastSeverity.Success, NotificationCategory.Feature);
        });
    }

    /// <summary>
    /// Exports the active board as a headless pure-C# Arabic/Bidi high-DPI PNG or skeuomorphic paper study sheet (L2.12, L2.13).
    /// </summary>
    public async Task<bool> ExportStudySheetAsync(
        string outputFilePath,
        StudySheetPaperStyle? styleOverride = null,
        CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(outputFilePath) || Board.ActiveBoard is null)
        {
            return false;
        }

        if (_boardRasterizer is null)
        {
            Notifications.Publish("Study Sheet Exporter Unavailable", "Headless Idrak.Imaging rasterizer is not wired.", ToastSeverity.Info);
            return false;
        }

        StudySheetPaperStyle style = styleOverride ?? _settingsService.Current.DefaultStudySheetPaperStyle;
        var cards = Board.Items.Select(i => new BoardRasterCard(
            i.Title,
            i.TextContent ?? string.Empty,
            i.X,
            i.Y,
            i.Width,
            i.EffectiveHeight,
            i.AccentColor,
            i.BorderColor,
            i.BackgroundColor,
            i.Direction == FlowDirection.RightToLeft)).ToList();

        var edges = Board.Connections.Select(c => new BoardRasterEdge(
            c.Source.X + c.Source.Width * 0.5,
            c.Source.Y + c.Source.EffectiveHeight * 0.5,
            c.Target.X + c.Target.Width * 0.5,
            c.Target.Y + c.Target.EffectiveHeight * 0.5,
            c.Label,
            c.Style == ConnectionStyle.Dashed)).ToList();

        var options = new BoardRasterExportOptions(
            Width: 1600,
            Height: 1200,
            Dpi: 150,
            PaperStyle: style,
            DarkTheme: _settingsService.Current.IsDarkTheme,
            HeaderTitle: Board.BoardTitle);

        AiResult<byte[]> result = await Task.Run(() => _boardRasterizer.RasterizeBoardAsync(cards, edges, options, ct), ct).ConfigureAwait(false);
        if (!result.IsSuccess)
        {
            await _deliveryBus.RunOnUiAsync(() =>
            {
                Notifications.Publish("Study Sheet Export Failed", result.Message ?? "Could not rasterize board.", ToastSeverity.Warning);
            }, ct).ConfigureAwait(false);
            return false;
        }

        string? dir = Path.GetDirectoryName(Path.GetFullPath(outputFilePath));
        if (!string.IsNullOrEmpty(dir))
        {
            Directory.CreateDirectory(dir);
        }

        await File.WriteAllBytesAsync(outputFilePath, result.Value!, ct).ConfigureAwait(false);
        await _deliveryBus.RunOnUiAsync(() =>
        {
            Notifications.Publish("Study Sheet Exported", $"Saved {style} high-DPI PNG to \"{Path.GetFileName(outputFilePath)}\".", ToastSeverity.Success, NotificationCategory.Feature);
        }, ct).ConfigureAwait(false);
        return true;
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        StopRecordingTimer();
        _searchCts?.Cancel();
        _searchCts?.Dispose();
        Preview.SpawnTextCardRequested -= OnPreviewSpawnTextCardRequested;
        if (Tasks is not null)
        {
            Tasks.OpenCardRequested -= OnTaskOpenCardRequested;
        }

        _recordingSub.Dispose();
        _itemUpdatedSub.Dispose();
        _settingsService.SettingsChanged -= OnSettingsChanged;
        if (_telemetry is not null)
        {
            _telemetry.SnapshotChanged -= OnTelemetrySnapshotChanged;
        }
        Board.Dispose();
        Preview.Dispose();
        Notifications.Dispose();
        Operations.Dispose();
        AiWorkbench.Dispose();
    }
}
