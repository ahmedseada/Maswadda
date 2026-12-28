using System.Collections.ObjectModel;
using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Input;
using Maswadda.App.Elements;
using Maswadda.App.Emoji;
using Maswadda.App.Services;
using Maswadda.App.ViewModels.Ai;
using Maswadda.App.CanvasIntelligence;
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

    /// <summary>
    /// Two-letter rail badge: initials of the first two words ("Board 4" = "B4"), else the first two letters. A title that
    /// starts with an emoji has that emoji alone.
    /// </summary>
    public string ShortBadge
    {
        get
        {
            if (EmojiRules.Split(Title.TrimStart()) is [{ IsEmoji: true } first, ..])
            {
                return first.Text;
            }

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
public sealed partial class MainViewModel : ObservableObject, IElementCreationServices, IDisposable
{
    private readonly BoardWorkspaceService _workspace;
    private readonly IPendingWrites? _pendingWrites;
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
    private readonly ModelArenaLauncher? _arenaLauncher;
    private readonly IDisposable _recordingSub;
    private readonly IDisposable _itemUpdatedSub;

    private HardwareTelemetrySnapshot? _telemetrySnapshot;

    private bool _isSidebarOpen = true;
    private AppTheme _selectedTheme = AppTheme.Light;
    private bool _isRecording;
    private string _recordingElapsedText = "00:00";
    private string? _activeRecordingRelativePath;
    private Point _activeRecordingTarget;
    private CancellationTokenSource? _recordingTimerCts;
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
        TasksDashboardViewModel? tasks = null,
        PadOptionsViewModel? padOptions = null,
        IClipboardPort? clipboard = null,
        Voice.VoiceExperiencesViewModel? voice = null,
        AiPersonaViewModel? persona = null,
        ModelArenaLauncher? arenaLauncher = null,
        CanvasIntelligenceViewModel? canvasIntelligence = null,
        IPlaceholderTextPort? placeholderText = null,
        RelatedCards.LinkSuggestionsViewModel? linkSuggestions = null,
        WritingHelp.WritingHelpViewModel? writingHelp = null,
        MyWeek.MyWeekViewModel? myWeek = null,
        AskPads.AskPadsViewModel? askPads = null,
        PadChat.PadChatViewModel? padChat = null,
        IPendingWrites? pendingWrites = null)
    {
        _pendingWrites = pendingWrites;
        WritingHelp = writingHelp;
        MyWeek = myWeek;
        Voice = voice;
        if (Voice is not null)
        {
            // Narrated tour and flashcard quiz commands (palette and Quick Open).
            CommandEntryProviders.Add(Voice.QuickOpenEntries);
        }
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
        Persona = persona;
        _logger = logger;
        _telemetry = telemetry;
        _boardRasterizer = boardRasterizer;
        _uiState = uiState;
        Tasks = tasks;
        PadOptions = padOptions;
        ProjectFolder = new ProjectFolders.PadProjectFolderViewModel(board, shellLauncher, notifications);
        PadAgent = new ClaudeCode.PadAgentViewModel(board, settingsService, notifications);
        if (PadOptions is not null)
        {
            PadOptions.PropertyChanged += (_, e) =>
            {
                if (e.PropertyName == nameof(PadOptionsViewModel.IsOpen) && PadOptions.IsOpen)
                {
                    ProjectFolder.Refresh();
                    PadAgent.Refresh();
                    OnPropertyChanged(nameof(IsInboxPadOpen));
                }
            };
        }

        _arenaLauncher = arenaLauncher;
        CanvasIntelligence = canvasIntelligence;
        CanvasIntelligence?.AttachNavigation(ShowPadAsync);
        SortInboxCommand = new RelayCommand(() =>
        {
            if (PadOptions is not null)
            {
                PadOptions.IsOpen = false;
            }

            CanvasIntelligence?.SortInboxCommand.Execute(null);
        }, onError: ex => ReportFault("Sort Inbox", ex));
        if (Preview.Related is { } related)
        {
            related.AttachShell(id => Boards.FirstOrDefault(b => b.Id == id)?.Title, (padId, cardId) =>
            {
                Preview.Close();
                return OpenCardSafeAsync(padId, cardId);
            });
            Board.CardActionProviders.Add(related);
        }

        if (Preview.AskText is { } askText)
        {
            askText.Attach(Board, Preview);
            EscapeHandlers.Add(askText.CloseOnEscape);
        }

        if (linkSuggestions is not null)
        {
            SuggestLinksCommand = new RelayCommand(() =>
            {
                if (PadOptions is not null)
                {
                    PadOptions.IsOpen = false;
                }

                linkSuggestions.SuggestCommand.Execute(null);
            }, onError: ex => ReportFault("Suggest Links", ex));
            EscapeHandlers.Add(linkSuggestions.CloseOnEscape);
        }

        // Card context menu: "Move to pad ▸" lists the pads (K1's card actions come through ICardActionProvider).
        Board.PadDirectory = () => Boards.Select(b => new PadChoice(b.Id, b.Title)).ToList();

        InitializePadCommands();
        InitializeTabCommands(clipboard);
        InitializeAppCommands(placeholderText);
        InitializeAskPads(askPads);
        InitializePadChat(padChat);
        ExportBoardPngCommand = new AsyncRelayCommand(() => SavePicture?.Invoke() ?? Task.CompletedTask, onError: ex => ReportFault("Export Board Image", ex));
        ExportStudySheetCommand = new RelayCommand<object>(p => ExportStudySheetRequested?.Invoke(this, ParsePaperStyle(p)), onError: ex => ReportFault("Export Study Sheet", ex));

        NewNoteCommand = new AsyncRelayCommand(() => CreateElementAtCenterAsync(ElementRegistry.Default.Get(CanvasItemType.Text)), onError: ex => ReportFault("Create Note", ex));
        CreateElementCommand = new AsyncRelayCommand<ElementDefinition>(CreateElementAtCenterAsync, onError: ex => ReportFault("Create Element", ex));
        ToggleElementsToolbarLayoutCommand = new AsyncRelayCommand(
            () => _settingsService.SaveAsync(_settingsService.Current with
            {
                ElementsToolbarLayout = IsElementsToolbarGrouped ? ElementsToolbarLayout.Free : ElementsToolbarLayout.Grouped
            }),
            onError: ex => ReportFault("Elements Toolbar Layout", ex));
        ToggleVoiceRecordingCommand = new AsyncRelayCommand(ToggleVoiceRecordingAsync, onError: ex => ReportFault("Voice Recording", ex));
        PasteCommand = new AsyncRelayCommand(PasteAtCenterAsync, onError: ex => ReportFault("Paste", ex));
        OpenQuickOpenCommand = new AsyncRelayCommand(() => OpenQuickOpenAsync(commandMode: false), onError: ex => ReportFault("Quick Open", ex));
        OpenAddElementCommand = new AsyncRelayCommand(() => OpenQuickOpenAsync(commandMode: false, QuickOpenViewModel.AddElementPrefix), onError: ex => ReportFault("Add an Element", ex));
        OpenCommandPaletteCommand = new AsyncRelayCommand(() => OpenQuickOpenAsync(commandMode: true), onError: ex => ReportFault("Command Palette", ex));

        ToggleThemeCommand = new AsyncRelayCommand(CycleThemeAsync, onError: ex => ReportFault("Switch Theme", ex));
        ToggleSidebarCommand = new RelayCommand(() => IsSidebarOpen = !IsSidebarOpen, onError: ex => ReportFault("Toggle Sidebar", ex));
        OpenLogsFolderCommand = new AsyncRelayCommand(OpenLogsFolderAsync, onError: ex => ReportFault("Open Logs", ex));

        Board.NavigateToBoardRequested += (_, targetBoardId) => _ = FollowPortalAsync(targetBoardId);
        Board.CreationServices = this;
        Board.BoardTitleResolver = id => Boards.FirstOrDefault(b => b.Id == id)?.Title;

        if (Board.TaskCounts is { } sharedTaskCounts)
        {
            sharedTaskCounts.Changed += () => _ = _deliveryBus.RunOnUiAsync(ApplySharedTaskCounts);
        }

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

            // The sidebar's copy of the pad, so its menu says "Change" once a folder is linked.
            if (e.PropertyName == nameof(BoardViewModel.ProjectFolder) && Board.ActiveBoard is { } open)
            {
                FindPad(open.Id)?.Model.SetProjectFolder(open.ProjectFolder, open.UpdatedAt);
            }
            else if (e.PropertyName == nameof(BoardViewModel.AgentCommand) && Board.ActiveBoard is { } pad)
            {
                FindPad(pad.Id)?.Model.SetAgentCommand(pad.AgentCommand, pad.UpdatedAt);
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
        _aiCapabilities.Changed += OnAiCapabilitiesChanged;
        if (_telemetry is not null)
        {
            _telemetry.SnapshotChanged += OnTelemetrySnapshotChanged;
            _ = ReadTelemetryAsync(_telemetry);
        }
    }

    public event EventHandler<AppTheme>? ThemeChanged;

    /// <summary>The window's part of a picture of the pad: it asks where, saves it and returns the file's name; null when the user did not want it.</summary>
    public Func<Task<string?>>? SavePicture { get; set; }

    /// <summary>Raised by Export ▾ › Study sheet; carries the chosen paper style (null = the Settings default).</summary>
    public event EventHandler<StudySheetPaperStyle?>? ExportStudySheetRequested;

    public IReadOnlyList<AppTheme> AvailableThemes { get; } = Enum.GetValues<AppTheme>();

    public BoardViewModel Board { get; }
    public QuickPreviewViewModel Preview { get; }
    public NotificationCenterViewModel Notifications { get; }
    public OperationsProgressViewModel Operations { get; }
    public SettingsViewModel Settings { get; }
    public AiWorkbenchViewModel AiWorkbench { get; }

    /// <summary>Narrated tour (S-B7) and oral flashcard quiz (L4.13), hosted over the canvas (agent M2).</summary>
    public Voice.VoiceExperiencesViewModel? Voice { get; }

    /// <summary>"Correct My Writing" and "Explain More Simply" of text cards; it adds itself to the card menus.</summary>
    public WritingHelp.WritingHelpViewModel? WritingHelp { get; }

    /// <summary>"My week" of the tasks panel; it adds its button to <see cref="Tasks"/>.</summary>
    public MyWeek.MyWeekViewModel? MyWeek { get; }
    public DialogViewModel Dialog { get; }
    public QuickOpenViewModel QuickOpen { get; }

    /// <summary>Duplicates / Auto-file drawer (null in tests that do not wire it).</summary>
    public CanvasIntelligenceViewModel? CanvasIntelligence { get; }

    /// <summary>Pad ▾ › "Suggest links" (null when the feature is not registered).</summary>
    public ICommand? SuggestLinksCommand { get; }

    /// <summary>"Sort this Inbox…" in Pad ▾, offered only on a pad named "Inbox".</summary>
    public ICommand SortInboxCommand { get; }

    public bool IsInboxPadOpen => CanvasIntelligence?.IsInboxOpen == true;

    /// <summary>Per-pad AI persona (Pad ▾ › AI persona…) and its editor (L3.26); null when not wired (tests).</summary>
    public AiPersonaViewModel? Persona { get; }

    /// <summary>Tasks dashboard (toolbar tasks pill); null only in tests that do not need it.</summary>
    public TasksDashboardViewModel? Tasks { get; }

    /// <summary>"Pad ▾" popover on the canvas toolbar (background gallery and snap grid).</summary>
    public PadOptionsViewModel? PadOptions { get; }

    /// <summary>The project folder linked to the open pad (Pad ▾, its sign on the toolbar, the sidebar menu, the palette).</summary>
    public ProjectFolders.PadProjectFolderViewModel ProjectFolder { get; }

    /// <summary>The open pad's own agent, in Pad ▾.</summary>
    public ClaudeCode.PadAgentViewModel PadAgent { get; }

    /// <summary>Settings › General › "Include the pad background in PNG exports".</summary>
    public bool ExportIncludesBackground => _settingsService.Current.ExportIncludesBackground;

    /// <summary>Paper styles offered under Export ▾ › Study sheet.</summary>
    public IReadOnlyList<StudySheetPaperStyle> StudySheetPaperStyles { get; } = Enum.GetValues<StudySheetPaperStyle>();

    public string AiStatusBadge => !_settingsService.Current.EnableAiFeatures
        ? "Idrak AI (Off)"
        : _aiCapabilities.IsConfigured
            ? _aiCapabilities.ProviderName
            : "Idrak AI";

    public string TelemetryBadgeText
    {
        get
        {
            HardwareTelemetrySnapshot? s = _telemetrySnapshot;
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
            HardwareTelemetrySnapshot? s = _telemetrySnapshot;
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

    /// <summary>Creates a new card of the element given as parameter (an <see cref="ElementDefinition"/>) at the viewport centre.</summary>
    public ICommand CreateElementCommand { get; }

    /// <summary>Elements shown in the elements slider, straight from the registry (legacy types excluded).</summary>
    public IReadOnlyList<ElementDefinition> ElementSliderEntries => ElementRegistry.Default.SliderEntries;

    /// <summary>What the elements toolbar shows: every element, or the primary element and the groups.</summary>
    public IReadOnlyList<object> ElementsToolbarEntries =>
        IsElementsToolbarGrouped ? ElementRegistry.Default.GroupedSliderEntries : ElementSliderEntries;

    public bool IsElementsToolbarGrouped => _settingsService.Current.ElementsToolbarLayout == ElementsToolbarLayout.Grouped;

    /// <summary>Switches the elements toolbar between Free and Grouped; the setting is the only copy of the choice.</summary>
    public ICommand ToggleElementsToolbarLayoutCommand { get; }

    public ICommand ToggleVoiceRecordingCommand { get; }
    public ICommand PasteCommand { get; }
    public ICommand OpenQuickOpenCommand { get; }
    public ICommand OpenCommandPaletteCommand { get; }

    /// <summary>Quick Open on the elements that can be added (the toolbar's search button).</summary>
    public ICommand OpenAddElementCommand { get; }
    public ICommand ToggleThemeCommand { get; }
    public ICommand ToggleSidebarCommand { get; }
    public ICommand OpenLogsFolderCommand { get; }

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

    private async Task CreateElementAtCenterAsync(ElementDefinition? definition)
    {
        if (definition is null)
        {
            return;
        }

        if (!Board.HasActiveBoard)
        {
            Notifications.Publish("No pad is open", $"Open or create a pad first, then add “{definition.DisplayName}” to it.", ToastSeverity.Warning);
            return;
        }

        if (await definition.CreateNewAsync(new ElementCreationContext(Board, Board.GetViewportCenterWorld(), this)) is not null)
        {
            _recentElements.RemoveAll(e => e == definition || e.Modes.Contains(definition.Type));
            _recentElements.Insert(0, definition);
        }
    }

    /// <summary>The file dialog (title, filter); tests answer it themselves.</summary>
    public Func<string, string, string?> AskForFile { get; set; } = ShowFileDialog;

    // IElementCreationServices: prompts and pickers element definitions use while creating a card.
    Task<string?> IElementCreationServices.PromptAsync(string title, string message, string initialValue, string? placeholder, string confirmLabel) =>
        Dialog.PromptAsync(title, message, initialValue, placeholder ?? string.Empty, confirmLabel, "Cancel");

    string? IElementCreationServices.PickFolder(string title)
    {
        var dialog = new OpenFolderDialog { Title = title };
        return dialog.ShowDialog() == true && !string.IsNullOrWhiteSpace(dialog.FolderName) ? dialog.FolderName : null;
    }

    string? IElementCreationServices.PickFile(string title, string filter) => AskForFile(title, filter);

    private static string? ShowFileDialog(string title, string filter)
    {
        var dialog = new OpenFileDialog { Title = title, CheckFileExists = true, Filter = filter };
        return dialog.ShowDialog() == true && !string.IsNullOrWhiteSpace(dialog.FileName) ? dialog.FileName : null;
    }

    Task<ElementBoardChoice?> IElementCreationServices.PickBoardAsync(string title) => PickPadAsync(title, Dialog, Board.ActiveBoard?.Id);

    /// <summary>Lets the user choose a pad for a portal, asked in the window of <paramref name="dialog"/>.</summary>
    internal async Task<ElementBoardChoice?> PickPadAsync(string title, IDialogService dialog, Guid? openPad)
    {
        // D22: a real list picker (filterable, pinned first) instead of the free-text prompt; cancel returns null.
        List<PadPickerEntry> pads = Boards
            .Select(b => new PadPickerEntry(b.Id, b.Title, b.IsPinned, Folders.FirstOrDefault(f => f.Id == b.FolderId)?.Name))
            .ToList();
        DialogChoice? picked = await dialog.PickAsync(
            title,
            "Choose the pad this portal opens:",
            PadPicker.BuildChoices(pads, openPad),
            confirmLabel: "Link Pad",
            filterPlaceholder: "Type to filter pads");
        if (picked is null)
        {
            return null;
        }

        if (picked.Key != PadPicker.NewPadKey)
        {
            return PadPicker.Resolve(picked, pads);
        }

        string? name = await dialog.PromptAsync("New Pad", "Name of the new pad:", $"Sub-Pad {Boards.Count + 1}", confirmLabel: "Create Pad");
        if (string.IsNullOrWhiteSpace(name))
        {
            return null;
        }

        Board created = await AddPadAsync(name.Trim());
        return new ElementBoardChoice(created.Id, created.Title);
    }

    /// <summary>A new pad in the sidebar; the open pad stays open.</summary>
    internal async Task<Board> AddPadAsync(string name)
    {
        Board created = await _workspace.CreateBoardAsync(name);
        Boards.Add(new BoardListItemViewModel(created));
        RebuildSidebarGroups();
        return created;
    }

    private async Task PasteAtCenterAsync()
    {
        // A card with the focus, or the selected one, takes what is meant for it.
        IInputElement? focused = System.Windows.Application.Current?.MainWindow is { } window ? FocusManager.GetFocusedElement(window) : null;
        object? card = (focused is DependencyObject part ? Elements.ElementChrome.GetOwner(part) : null) ?? Board.PrimarySelectedItem;
        if (card is Elements.IPasteTarget target && await target.PasteAsync())
        {
            return;
        }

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

    private void OnAiCapabilitiesChanged() => _ = _deliveryBus.RunOnUiAsync(() =>
    {
        OnPropertyChanged(nameof(AiStatusBadge));
        Settings.RefreshAiStatus();
    });

    // The first reading makes Idrak choose a device, which starts the GPU drivers; the badge says "CPU" until then.
    private async Task ReadTelemetryAsync(IHardwareTelemetryPort telemetry)
    {
        try
        {
            HardwareTelemetrySnapshot first = await Task.Run(telemetry.GetSnapshot);
            await _deliveryBus.RunOnUiAsync(() =>
            {
                if (_telemetrySnapshot is null)
                {
                    ShowTelemetry(first);
                }
            });
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            ReportFault("Hardware Telemetry", ex);
        }
    }

    private void OnTelemetrySnapshotChanged(HardwareTelemetrySnapshot snapshot) =>
        _ = _deliveryBus.RunOnUiAsync(() => ShowTelemetry(snapshot));

    private void ShowTelemetry(HardwareTelemetrySnapshot snapshot)
    {
        _telemetrySnapshot = snapshot;
        OnPropertyChanged(nameof(TelemetryBadgeText));
        OnPropertyChanged(nameof(TelemetryTooltip));
    }

    private void ApplySettings(AppSettings settings)
    {
        SelectedTheme = settings.Theme;
        Settings.LoadFromModel(settings);
        OnPropertyChanged(nameof(AiStatusBadge));
        OnPropertyChanged(nameof(IsElementsToolbarGrouped));
        OnPropertyChanged(nameof(ElementsToolbarEntries));
    }

    private async Task OpenLogsFolderAsync()
    {
        string logsDir = MaswaddaStorageOptions.Default.LogsDirectory;
        try
        {
            await Task.Run(() => Directory.CreateDirectory(logsDir));
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Could not ensure logs directory exists.");
        }

        if (!await _shellLauncher.OpenInDefaultAppAsync(logsDir))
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
        await ReleaseDeletedCardFilesAsync();
        await FinishWritesAsync();
    }

    // Saving goes on in the background, also saves that nobody waits for. A disk that hangs must not keep the app open for ever.
    private async Task FinishWritesAsync()
    {
        try
        {
            await (_pendingWrites?.WhenWrittenAsync() ?? Task.CompletedTask).WaitAsync(TimeSpan.FromSeconds(30));
        }
        catch (TimeoutException ex)
        {
            _logger.LogWarning(ex, "Closing before every change was written.");
        }
    }

    /// <summary>
    /// Undo ends with the app, so the vault files kept only to undo a deletion are removed now. Last step of closing, after
    /// every edit is saved; files that stay in use never hold the app open for longer than the limit.
    /// </summary>
    private async Task ReleaseDeletedCardFilesAsync()
    {
        if (Board.History is not { } history)
        {
            return;
        }

        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        try
        {
            await history.ExpireAllAsync(limit.Token);
        }
        catch (OperationCanceledException ex)
        {
            _logger.LogWarning(ex, "Closing before every deleted card's vault file was removed.");
        }
    }

    /// <summary>
    /// Escape for panels this class does not know (the Checker and Validation drawers): each closes its panel and returns
    /// true, or returns false when it is not open.
    /// </summary>
    public IList<Func<bool>> EscapeHandlers { get; } = [];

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

        if (Persona?.IsEditorOpen == true)
        {
            Persona.CloseEditorCommand.Execute(null);
            return;
        }

        if (Voice?.Quiz.IsOpen == true)
        {
            Voice.Quiz.CloseCommand.Execute(null);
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

        if (EscapeHandlers.Any(close => close()))
        {
            return;
        }

        if (CanvasIntelligence?.IsOpen == true)
        {
            CanvasIntelligence.Close();
            return;
        }

        if (Voice?.Tour.IsOpen == true)
        {
            Voice.Tour.StopCommand.Execute(null);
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

    /// <summary>A link to a card was clicked, in the popup of a Markdown card.</summary>
    public void OpenCardLink(Guid boardId, Guid cardId)
    {
        Preview.Close();
        OnTaskOpenCardRequested(this, (boardId, cardId));
    }

    private void OnTaskOpenCardRequested(object? sender, (Guid BoardId, Guid ItemId) target) =>
        _ = _deliveryBus.RunOnUiAsync(async () =>
        {
            try
            {
                Settings.Close();
                if (Board.ActiveBoard?.Id != target.BoardId)
                {
                    await ShowPadAsync(target.BoardId);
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
        // Panels first, because the others lie on them.
        var cards = Board.ShownItems.OrderBy(i => i is not PanelElementViewModel).Select(i => new BoardRasterCard(
            i.Filled(i.Title),
            i is PanelElementViewModel ? string.Empty : i.FillsBody ? i.Filled(i.TextContent) : i.TextContent ?? string.Empty,
            i.X,
            i.Y,
            i.Width,
            i.EffectiveHeight,
            i.AccentColor,
            i.BorderColor,
            i.BackgroundColor,
            i.Direction == FlowDirection.RightToLeft)).ToList();

        var edges = Board.Connections.Where(c => !c.IsHidden).Select(c => new BoardRasterEdge(
            c.Source.DrawnAs.X + c.Source.DrawnAs.Width * 0.5,
            c.Source.DrawnAs.Y + c.Source.DrawnAs.EffectiveHeight * 0.5,
            c.Target.DrawnAs.X + c.Target.DrawnAs.Width * 0.5,
            c.Target.DrawnAs.Y + c.Target.DrawnAs.EffectiveHeight * 0.5,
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
        ProjectFolder.Dispose();
        PadAgent.Dispose();
        Preview.SpawnTextCardRequested -= OnPreviewSpawnTextCardRequested;
        if (Tasks is not null)
        {
            Tasks.OpenCardRequested -= OnTaskOpenCardRequested;
        }

        _recordingSub.Dispose();
        _itemUpdatedSub.Dispose();
        _settingsService.SettingsChanged -= OnSettingsChanged;
        _aiCapabilities.Changed -= OnAiCapabilitiesChanged;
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
