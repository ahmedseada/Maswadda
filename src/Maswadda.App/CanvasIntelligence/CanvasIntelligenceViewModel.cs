using System.Collections.Specialized;
using System.ComponentModel;
using System.Windows.Input;
using Maswadda.App.Elements;
using Maswadda.App.ViewModels;
using Maswadda.Application.CanvasIntelligence;
using Maswadda.Application.CardGraph;
using Maswadda.Application.Models;
using Maswadda.Application.Ports;
using Maswadda.Application.Services;
using Maswadda.Domain.Entities;
using Microsoft.Extensions.Logging;

namespace Maswadda.App.CanvasIntelligence;

/// <summary>What the panels need from their host drawer.</summary>
public interface ICanvasIntelligenceHost
{
    BoardViewModel Board { get; }

    Guid? ActiveBoardId { get; }

    /// <summary>Runs a cancellable job with the shared busy/progress strip; refusals become toasts.</summary>
    Task RunAsync(string label, Func<IProgress<EmbeddingProgress>, CancellationToken, Task> work);

    Task<bool> ConfirmAsync(string title, string message, string confirmLabel);

    void Notify(string title, string message, ToastSeverity severity = ToastSeverity.Info);

    /// <summary>Opens the card's pad if needed and centres the card.</summary>
    Task ShowCardAsync(Guid boardId, Guid itemId);
}

/// <summary>
/// Drawer hosting the embedding-driven canvas tools: Duplicates (find and merge), Auto-file (suggest a pad,
/// move/copy) and, on an Inbox pad, Sort Inbox (all its cards at once). Owns the shared busy strip, Undo/Redo of the
/// card-graph history, and the refresh of the open pad after any change.
/// </summary>
public sealed class CanvasIntelligenceViewModel : DrawerViewModelBase, ICanvasIntelligenceHost, ICardActionProvider, IDisposable
{
    public const int DuplicatesTab = 0;
    public const int AutoFileTab = 1;
    public const int SortInboxTab = 2;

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
    private int _disposed;

    public CanvasIntelligenceViewModel(
        BoardViewModel board,
        BoardWorkspaceService workspace,
        DuplicateFinderService duplicates,
        AutoFileService autoFile,
        ICanvasChangeHistory history,
        INotificationCenter notifications,
        IUiDeliveryBus ui,
        ISettingsService settings,
        ILogger<CanvasIntelligenceViewModel> logger,
        IDialogService? dialog = null)
        : base(ex => notifications.ReportCrash("Canvas intelligence", ex))
    {
        Board = board ?? throw new ArgumentNullException(nameof(board));
        ArgumentNullException.ThrowIfNull(workspace);
        _history = history ?? throw new ArgumentNullException(nameof(history));
        _notifications = notifications ?? throw new ArgumentNullException(nameof(notifications));
        _ui = ui ?? throw new ArgumentNullException(nameof(ui));
        _settings = settings ?? throw new ArgumentNullException(nameof(settings));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
        _dialog = dialog;

        Duplicates = new DuplicatesPanelViewModel(this, duplicates);
        AutoFile = new AutoFilePanelViewModel(this, autoFile, settings);
        SortInbox = new SortInboxPanelViewModel(this, autoFile);

        Action<Exception> onError = ex => ReportFault(ex);
        OpenDuplicatesCommand = new RelayCommand(() => OpenTab(DuplicatesTab), onError: onError);
        OpenAutoFileCommand = new RelayCommand(OpenAutoFileForSelection, onError: onError);
        FindDuplicatesNowCommand = new AsyncRelayCommand(async () => { OpenTab(DuplicatesTab); await Duplicates.ScanAsync(); }, onError: onError);
        AutoFileSelectedNowCommand = new AsyncRelayCommand(() => AutoFileCardAsync(Board.PrimarySelectedItem?.Id), onError: onError);
        SortInboxCommand = new AsyncRelayCommand(SortInboxAsync, () => IsInboxOpen, onError);
        CancelJobCommand = new RelayCommand(() => _jobCts?.Cancel(), () => IsBusy, onError);
        // One undo system: these run the pad's Ctrl+Z / Ctrl+Y history (merge, auto-file and every card edit).
        UndoCommand = new AsyncRelayCommand(() => Board.UndoAsync(), () => _history.CanUndo && !IsBusy, onError);
        RedoCommand = new AsyncRelayCommand(() => Board.RedoAsync(), () => _history.CanRedo && !IsBusy, onError);

        Actions = CanvasIntelligenceActions.Build(this);

        _history.Changed += OnHistoryChanged;
        Board.Items.CollectionChanged += OnBoardItemsChanged;
        Board.PropertyChanged += OnBoardPropertyChanged;
        Board.CardActionProviders.Add(this); // card context menu: auto-file and near-duplicates of the card
    }

    public BoardViewModel Board { get; }

    /// <inheritdoc />
    public void ContributeCardActions(CanvasItemViewModel element, Actions.ActionList actions, ElementActionContext context)
    {
        foreach (Actions.ActionDescriptor action in CanvasIntelligenceActions.ToCardDescriptors(this, element))
        {
            actions.Add(action);
        }
    }
    public DuplicatesPanelViewModel Duplicates { get; }
    public AutoFilePanelViewModel AutoFile { get; }
    public SortInboxPanelViewModel SortInbox { get; }

    /// <summary>The feature's actions for menus, the palette and Quick Open (see <see cref="CanvasIntelligenceActions"/>).</summary>
    public IReadOnlyList<CanvasIntelligenceAction> Actions { get; }

    public ICommand OpenDuplicatesCommand { get; }
    public ICommand OpenAutoFileCommand { get; }
    public ICommand FindDuplicatesNowCommand { get; }
    public ICommand AutoFileSelectedNowCommand { get; }

    /// <summary>"Sort this Inbox…": opens the Inbox tab and suggests a pad for every card.</summary>
    public ICommand SortInboxCommand { get; }

    public ICommand CancelJobCommand { get; }
    public ICommand UndoCommand { get; }
    public ICommand RedoCommand { get; }

    public Guid? ActiveBoardId => Board.ActiveBoard?.Id;

    /// <summary>The open pad is the Inbox (named "Inbox"), so its cards can be sorted together.</summary>
    public bool IsInboxOpen => AutoFilePanelViewModel.IsInboxPad(Board.ActiveBoard?.Title);

    public int SelectedTab
    {
        get => _selectedTab;
        set
        {
            if (SetProperty(ref _selectedTab, Math.Clamp(value, DuplicatesTab, SortInboxTab)))
            {
                OnPropertyChanged(nameof(IsDuplicatesTab));
                OnPropertyChanged(nameof(IsAutoFileTab));
                OnPropertyChanged(nameof(IsSortInboxTab));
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

    public bool IsSortInboxTab
    {
        get => SelectedTab == SortInboxTab;
        set
        {
            if (value)
            {
                SelectedTab = SortInboxTab;
            }
        }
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
        OnPropertyChanged(nameof(IsInboxOpen)); // a rename does not say so itself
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

    /// <summary>Entry point for "Sort this Inbox…".</summary>
    public async Task SortInboxAsync()
    {
        OpenTab(SortInboxTab);
        await SortInbox.SuggestAsync();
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
        Board.PropertyChanged -= OnBoardPropertyChanged;
        _jobCts?.Cancel();
    }

    private void OpenAutoFileForSelection()
    {
        OpenTab(AutoFileTab);
        if (Board.PrimarySelectedItem is { } selected)
        {
            _ = AutoFile.SuggestForAsync(selected.Id);
        }
    }

    private void OnHistoryChanged(CanvasChangeEvent evt) =>
        _ = _ui.RunOnUiAsync(async () =>
        {
            OnPropertyChanged(nameof(UndoToolTip));
            OnPropertyChanged(nameof(RedoToolTip));
            NotifyCommands(UndoCommand, RedoCommand);

            // The board mirrors every change into the open pad itself (BoardViewModel.ApplyChangeToView).
            await Task.CompletedTask;
            if (evt.Kind != CanvasChangeKind.Applied)
            {
                Duplicates.OnCanvasChanged(evt.Change);
            }
        });

    private void OnBoardPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(BoardViewModel.ActiveBoard))
        {
            SortInbox.Reset(); // the list belongs to the pad it was made for
            OnPropertyChanged(nameof(IsInboxOpen));
            NotifyCommands(SortInboxCommand);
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
