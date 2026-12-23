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
public sealed partial class BoardListItemViewModel : ObservableObject
{
    private string _title;
    private Guid? _folderId;
    private bool _isPinned;
    private int _sortOrder;
    private bool _isActive;
    private int _openTaskCount;
    private int _doneTaskCount;
    private DateTimeOffset _lastEditedAt;

    public BoardListItemViewModel(Board model)
    {
        Model = model ?? throw new ArgumentNullException(nameof(model));
        AccentColor = SidebarPalette.ColorFor(model.Id);
        _lastEditedAt = model.UpdatedAt;
        _title = model.Title;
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

    /// <summary>Two-letter rail badge: initials of the first two words ("Board 4" = "B4"), else the first two letters.</summary>
    public string ShortBadge
    {
        get
        {
            string[] words = Title.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
            string badge = words.Length switch
            {
                0 => "P",
                1 => words[0].Length <= 2 ? words[0] : words[0][..2],
                _ => $"{words[0][0]}{words[1][0]}"
            };
            return badge.ToUpperInvariant();
        }
    }

    public string Title
    {
        get => _title;
        set => SetProperty(ref _title, value, () => OnPropertyChanged(nameof(ShortBadge)));
    }

    /// <summary>True for the pad that is open on the canvas; every row of this pad is highlighted.</summary>
    public bool IsActive
    {
        get => _isActive;
        set => SetProperty(ref _isActive, value);
    }

    /// <summary>Stable icon colour for this pad.</summary>
    public string AccentColor { get; }

    /// <summary>Open card tasks on this pad (shown as a badge when above zero).</summary>
    public int OpenTaskCount
    {
        get => _openTaskCount;
        set => SetProperty(ref _openTaskCount, value, () =>
        {
            OnPropertyChanged(nameof(HasOpenTasks));
            OnPropertyChanged(nameof(TaskBadgeToolTip));
        });
    }

    public int DoneTaskCount
    {
        get => _doneTaskCount;
        set => SetProperty(ref _doneTaskCount, value, () => OnPropertyChanged(nameof(TaskBadgeToolTip)));
    }

    public bool HasOpenTasks => OpenTaskCount > 0;
    public string TaskBadgeToolTip => $"{OpenTaskCount} open task(s), {DoneTaskCount} done";

    /// <summary>Last time the pad or any of its cards changed (used by "Recently edited" sorting).</summary>
    public DateTimeOffset LastEditedAt
    {
        get => _lastEditedAt;
        set => SetProperty(ref _lastEditedAt, value);
    }

    public void UpdateModel(Board updated)
    {
        Model = updated;
        Title = updated.Title;
        FolderId = updated.FolderId;
        IsPinned = updated.IsPinned;
        SortOrder = updated.SortOrder;
    }
}

/// <summary>
/// Top-level workspace ViewModel orchestrating boards, FTS5 search, voice note recording,
/// file/clipboard capture, theme switching, and Notification Center / delivery bus subscriptions.
/// </summary>
public sealed partial class MainViewModel : ObservableObject, IDisposable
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
        IUiStateStore? uiState = null,
        IClipboardPort? clipboard = null)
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
        _uiState = uiState;

        InitializePadCommands();
        InitializeTabCommands(clipboard);
        ExportBoardPngCommand = new RelayCommand(() => ExportBoardImageRequested?.Invoke(this, EventArgs.Empty), onError: ex => ReportFault("Export Board Image", ex));
        ExportStudySheetCommand = new RelayCommand(() => ExportStudySheetRequested?.Invoke(this, EventArgs.Empty), onError: ex => ReportFault("Export Study Sheet", ex));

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

        Board.NavigateToBoardRequested += (_, targetBoardId) => _ = NavigateSafeAsync(targetBoardId);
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
    public event EventHandler? ExportStudySheetRequested;

    public IReadOnlyList<AppTheme> AvailableThemes { get; } = Enum.GetValues<AppTheme>();

    public BoardViewModel Board { get; }
    public QuickPreviewViewModel Preview { get; }
    public NotificationCenterViewModel Notifications { get; }
    public OperationsProgressViewModel Operations { get; }
    public SettingsViewModel Settings { get; }
    public AiWorkbenchViewModel AiWorkbench { get; }
    public DialogViewModel Dialog { get; }
    public QuickOpenViewModel QuickOpen { get; }
    public ObservableCollection<SearchMatch> SearchResults { get; } = [];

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
        entries.Add(new QuickOpenEntry(QuickOpenKind.Command, "CMD", "Toggle Hand Pan / Box Select Tool", "Canvas interaction mode", "H / V", () => Board.TogglePanToolCommand.Execute(null)));
        entries.Add(new QuickOpenEntry(QuickOpenKind.Command, "CMD", "Toggle Code Line Numbers (Current Pad)", "Show or hide line gutter globally on this pad", null, () => Board.ToggleBoardCodeLineNumbersCommand.Execute(null)));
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
                    $"{capturedFolder.Rows.Count} pad(s)",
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

        await NavigateToBoardAsync(match.BoardId);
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
        await CommitPadEditsForCloseAsync();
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
