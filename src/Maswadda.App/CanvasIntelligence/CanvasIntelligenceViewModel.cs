using System.Collections.Specialized;
using System.Windows.Input;
using Maswadda.App.ViewModels;
using Maswadda.Application.CanvasIntelligence;
using Maswadda.Application.CardGraph;
using Maswadda.Application.Models;
using Maswadda.Application.Ports;
using Maswadda.Application.Services;
using Maswadda.Domain.Entities;
using Microsoft.Extensions.Logging;

namespace Maswadda.App.CanvasIntelligence;

/// <summary>What the three panels need from their host drawer.</summary>
public interface ICanvasIntelligenceHost
{
    BoardViewModel Board { get; }

    Guid? ActiveBoardId { get; }

    /// <summary>Keyword matching forced by the user (weak machines), or null to use the model when it can run.</summary>
    SimilarityMode? ForcedMode { get; }

    /// <summary>Runs a cancellable job with the shared busy/progress strip; refusals become toasts.</summary>
    Task RunAsync(string label, Func<IProgress<EmbeddingProgress>, CancellationToken, Task> work);

    Task<bool> ConfirmAsync(string title, string message, string confirmLabel);

    void Notify(string title, string message, ToastSeverity severity = ToastSeverity.Info);

    /// <summary>Opens the card's pad if needed and centres the card.</summary>
    Task ShowCardAsync(Guid boardId, Guid itemId);
}

/// <summary>
/// Drawer hosting the embedding-driven canvas tools: Organize (clusters, preview, TOC), Duplicates (find and merge)
/// and Auto-file (suggest a pad, move/copy). Owns the shared busy strip, the keyword-only switch, Undo/Redo of the
/// card-graph history, and the refresh of the open pad after any change.
/// </summary>
public sealed class CanvasIntelligenceViewModel : DrawerViewModelBase, ICanvasIntelligenceHost, IDisposable
{
    public const int OrganizeTab = 0;
    public const int DuplicatesTab = 1;
    public const int AutoFileTab = 2;

    private readonly BoardWorkspaceService _workspace;
    private readonly ICanvasChangeHistory _history;
    private readonly INotificationCenter _notifications;
    private readonly IUiDeliveryBus _ui;
    private readonly ISettingsService _settings;
    private readonly IDialogService? _dialog;
    private readonly ILogger<CanvasIntelligenceViewModel> _logger;

    private CancellationTokenSource? _jobCts;
    private Func<Guid, Task>? _navigateToBoard;
    private int _selectedTab;
    private bool _isBusy;
    private string _busyText = string.Empty;
    private double _busyPercent;
    private bool _useKeywordMatchingOnly;
    private int _disposed;

    public CanvasIntelligenceViewModel(
        BoardViewModel board,
        BoardWorkspaceService workspace,
        SpatialOrganizerService organizer,
        DuplicateFinderService duplicates,
        AutoFileService autoFile,
        CardEmbeddingIndex index,
        ICanvasChangeHistory history,
        INotificationCenter notifications,
        IUiDeliveryBus ui,
        ISettingsService settings,
        ILogger<CanvasIntelligenceViewModel> logger,
        IDialogService? dialog = null)
        : base(ex => notifications.ReportCrash("Canvas intelligence", ex))
    {
        Board = board ?? throw new ArgumentNullException(nameof(board));
        _workspace = workspace ?? throw new ArgumentNullException(nameof(workspace));
        _history = history ?? throw new ArgumentNullException(nameof(history));
        _notifications = notifications ?? throw new ArgumentNullException(nameof(notifications));
        _ui = ui ?? throw new ArgumentNullException(nameof(ui));
        _settings = settings ?? throw new ArgumentNullException(nameof(settings));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
        _dialog = dialog;

        Organizer = new OrganizerPanelViewModel(this, organizer, index);
        Duplicates = new DuplicatesPanelViewModel(this, duplicates);
        AutoFile = new AutoFilePanelViewModel(this, autoFile, settings);

        Action<Exception> onError = ex => ReportFault(ex);
        OpenOrganizerCommand = new RelayCommand(() => OpenTab(OrganizeTab), onError: onError);
        OpenDuplicatesCommand = new RelayCommand(() => OpenTab(DuplicatesTab), onError: onError);
        OpenAutoFileCommand = new RelayCommand(OpenAutoFileForSelection, onError: onError);
        OrganizeNowCommand = new AsyncRelayCommand(async () => { OpenTab(OrganizeTab); await Organizer.AnalyzeAsync(); }, onError: onError);
        FindDuplicatesNowCommand = new AsyncRelayCommand(async () => { OpenTab(DuplicatesTab); await Duplicates.ScanAsync(); }, onError: onError);
        AutoFileSelectedNowCommand = new AsyncRelayCommand(() => AutoFileCardAsync(Board.PrimarySelectedItem?.Id), onError: onError);
        InsertTableOfContentsCommand = new AsyncRelayCommand(async () => { OpenTab(OrganizeTab); await Organizer.InsertTableOfContentsAsync(); }, onError: onError);
        CancelJobCommand = new RelayCommand(() => _jobCts?.Cancel(), () => IsBusy, onError);
        UndoCommand = new AsyncRelayCommand(UndoAsync, () => _history.CanUndo && !IsBusy, onError);
        RedoCommand = new AsyncRelayCommand(RedoAsync, () => _history.CanRedo && !IsBusy, onError);

        Actions = CanvasIntelligenceActions.Build(this);

        _history.Changed += OnHistoryChanged;
        Board.Items.CollectionChanged += OnBoardItemsChanged;
    }

    public BoardViewModel Board { get; }
    public OrganizerPanelViewModel Organizer { get; }
    public DuplicatesPanelViewModel Duplicates { get; }
    public AutoFilePanelViewModel AutoFile { get; }

    /// <summary>The feature's actions for menus, the palette and Quick Open (see <see cref="CanvasIntelligenceActions"/>).</summary>
    public IReadOnlyList<CanvasIntelligenceAction> Actions { get; }

    public ICommand OpenOrganizerCommand { get; }
    public ICommand OpenDuplicatesCommand { get; }
    public ICommand OpenAutoFileCommand { get; }
    public ICommand OrganizeNowCommand { get; }
    public ICommand FindDuplicatesNowCommand { get; }
    public ICommand AutoFileSelectedNowCommand { get; }
    public ICommand InsertTableOfContentsCommand { get; }
    public ICommand CancelJobCommand { get; }
    public ICommand UndoCommand { get; }
    public ICommand RedoCommand { get; }

    public Guid? ActiveBoardId => Board.ActiveBoard?.Id;

    public SimilarityMode? ForcedMode => UseKeywordMatchingOnly ? SimilarityMode.Keyword : null;

    public int SelectedTab
    {
        get => _selectedTab;
        set
        {
            if (SetProperty(ref _selectedTab, Math.Clamp(value, 0, 2)))
            {
                OnPropertyChanged(nameof(IsOrganizeTab));
                OnPropertyChanged(nameof(IsDuplicatesTab));
                OnPropertyChanged(nameof(IsAutoFileTab));

                // The ghost layout belongs to the Organize tab: hide it while another tab is in front.
                Organizer.IsPreviewVisible = _selectedTab == OrganizeTab && Organizer.HasPlan && IsOpen;
            }
        }
    }

    public bool IsOrganizeTab
    {
        get => SelectedTab == OrganizeTab;
        set
        {
            if (value)
            {
                SelectedTab = OrganizeTab;
            }
        }
    }

    public bool IsDuplicatesTab
    {
        get => SelectedTab == DuplicatesTab;
        set
        {
            if (value)
            {
                SelectedTab = DuplicatesTab;
            }
        }
    }

    public bool IsAutoFileTab
    {
        get => SelectedTab == AutoFileTab;
        set
        {
            if (value)
            {
                SelectedTab = AutoFileTab;
            }
        }
    }

    /// <summary>Skip the embedding model and compare shared words only (fast on any machine).</summary>
    public bool UseKeywordMatchingOnly
    {
        get => _useKeywordMatchingOnly;
        set => SetProperty(ref _useKeywordMatchingOnly, value);
    }

    public bool IsBusy
    {
        get => _isBusy;
        private set
        {
            if (SetProperty(ref _isBusy, value))
            {
                NotifyCommands(CancelJobCommand, UndoCommand, RedoCommand);
            }
        }
    }

    public string BusyText
    {
        get => _busyText;
        private set => SetProperty(ref _busyText, value);
    }

    public double BusyPercent
    {
        get => _busyPercent;
        private set => SetProperty(ref _busyPercent, value);
    }

    public string UndoToolTip => _history.UndoDescription is { } d ? $"Undo: {d}" : "Nothing to undo";
    public string RedoToolTip => _history.RedoDescription is { } d ? $"Redo: {d}" : "Nothing to redo";

    /// <summary>The compact suggestion shown when a card lands in a pad named "Inbox" (opt-in).</summary>
    public AutoFilePopupViewModel InboxPopup => AutoFile.InboxPopup;

    /// <summary>Lets the shell open another pad (cross-pad duplicates, filed cards).</summary>
    public void AttachNavigation(Func<Guid, Task> navigateToBoard) => _navigateToBoard = navigateToBoard;

    /// <summary>Opens the drawer on one tab.</summary>
    public void OpenTab(int tab)
    {
        SelectedTab = tab;
        Open();
        _logger.LogDebug("Canvas intelligence drawer opened on tab {Tab}.", tab);
    }

    /// <summary>Entry point for "Suggest a pad for this card": opens Auto-file and ranks pads for the card.</summary>
    public async Task AutoFileCardAsync(Guid? itemId)
    {
        OpenTab(AutoFileTab);
        if (itemId is { } id)
        {
            await AutoFile.SuggestForAsync(id);
        }
    }

    /// <summary>Entry point for "Find duplicates of this card": scans this pad and the others, focused on the card.</summary>
    public async Task FindDuplicatesOfCardAsync(Guid itemId)
    {
        OpenTab(DuplicatesTab);
        await Duplicates.ScanForCardAsync(itemId);
    }

    public async Task RunAsync(string label, Func<IProgress<EmbeddingProgress>, CancellationToken, Task> work)
    {
        ArgumentNullException.ThrowIfNull(work);
        if (IsBusy)
        {
            Notify("Still working", "Wait for the current job to finish, or press Cancel.");
            return;
        }

        using var cts = new CancellationTokenSource();
        _jobCts = cts;
        IsBusy = true;
        BusyText = label;
        BusyPercent = 0;
        var progress = new Progress<EmbeddingProgress>(p =>
        {
            BusyText = p.Message;
            BusyPercent = p.Total > 0 ? Math.Clamp(100.0 * p.Done / p.Total, 0, 100) : 0;
        });

        try
        {
            await Board.CommitAllEditsAsync();
            await work(progress, cts.Token);
        }
        catch (OperationCanceledException)
        {
            Notify("Cancelled", $"{label} was cancelled.");
        }
        catch (CardGraphException refusal)
        {
            Notify(label, refusal.Message, ToastSeverity.Warning);
        }
        catch (Exception ex)
        {
            ReportFault(ex, label);
        }
        finally
        {
            _jobCts = null;
            IsBusy = false;
            BusyText = string.Empty;
            BusyPercent = 0;
        }
    }

    public Task<bool> ConfirmAsync(string title, string message, string confirmLabel) =>
        _dialog?.ConfirmAsync(title, message, confirmLabel, "Cancel", DialogTone.Warning) ?? Task.FromResult(true);

    public void Notify(string title, string message, ToastSeverity severity = ToastSeverity.Info) =>
        _notifications.Publish(title, message, severity, NotificationCategory.Feature);

    public async Task ShowCardAsync(Guid boardId, Guid itemId)
    {
        if (ActiveBoardId != boardId && _navigateToBoard is not null)
        {
            await _navigateToBoard(boardId);
        }

        Board.CenterOnItem(itemId);
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        _history.Changed -= OnHistoryChanged;
        Board.Items.CollectionChanged -= OnBoardItemsChanged;
        _jobCts?.Cancel();
    }

    protected override void OnClosed()
    {
        Organizer.IsPreviewVisible = false;
    }

    protected override void OnOpened()
    {
        Organizer.IsPreviewVisible = Organizer.HasPlan && SelectedTab == OrganizeTab;
    }

    private void OpenAutoFileForSelection()
    {
        OpenTab(AutoFileTab);
        if (Board.PrimarySelectedItem is { } selected)
        {
            _ = AutoFile.SuggestForAsync(selected.Id);
        }
    }

    private async Task UndoAsync()
    {
        CanvasChangeSet? change = await _history.UndoAsync();
        if (change is not null)
        {
            Notify("Undone", change.Description);
        }
    }

    private async Task RedoAsync()
    {
        CanvasChangeSet? change = await _history.RedoAsync();
        if (change is not null)
        {
            Notify("Redone", change.Description);
        }
    }

    private void OnHistoryChanged(CanvasChangeEvent evt) =>
        _ = _ui.RunOnUiAsync(async () =>
        {
            OnPropertyChanged(nameof(UndoToolTip));
            OnPropertyChanged(nameof(RedoToolTip));
            NotifyCommands(UndoCommand, RedoCommand);
            if (ActiveBoardId is { } active && evt.Change.AffectedBoardIds.Contains(active))
            {
                await ReloadActiveBoardAsync(active);
            }

            Organizer.OnCanvasChanged(evt.Change);
            if (evt.Kind != CanvasChangeKind.Applied)
            {
                Duplicates.OnCanvasChanged(evt.Change);
            }
        });

    /// <summary>Reloads the open pad after a rewrite, keeping the user's pan and zoom.</summary>
    private async Task ReloadActiveBoardAsync(Guid boardId)
    {
        try
        {
            (double panX, double panY, double zoom) = (Board.PanX, Board.PanY, Board.Zoom);
            BoardSnapshot? snapshot = await _workspace.LoadBoardAsync(boardId);
            if (snapshot is null || ActiveBoardId != boardId)
            {
                return;
            }

            Board.LoadSnapshot(snapshot);
            Board.ApplyViewport(panX, panY, zoom, persist: false);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Could not refresh pad {BoardId} after a canvas change.", boardId);
        }
    }

    private void OnBoardItemsChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        if (e.Action != NotifyCollectionChangedAction.Add || e.NewItems is null || !_settings.Current.AutoFileSuggestOnInboxPaste)
        {
            return;
        }

        Board? board = Board.ActiveBoard;
        if (board is null || !AutoFilePanelViewModel.IsInboxPad(board.Title))
        {
            return;
        }

        DateTimeOffset cutoff = DateTimeOffset.UtcNow.AddSeconds(-15);
        CanvasItemViewModel? fresh = e.NewItems.OfType<CanvasItemViewModel>().LastOrDefault(i => i.Model.CreatedAt >= cutoff);
        if (fresh is not null)
        {
            AutoFile.QueueInboxSuggestion(fresh.Id);
        }
    }

    private void ReportFault(Exception ex, string? context = null)
    {
        _logger.LogError(ex, "Canvas intelligence failed ({Context}).", context ?? "command");
        _notifications.Publish(
            context ?? "Canvas intelligence",
            $"Something went wrong: {ex.Message}",
            ToastSeverity.Error,
            NotificationCategory.Feature,
            ex.ToString());
    }
}
