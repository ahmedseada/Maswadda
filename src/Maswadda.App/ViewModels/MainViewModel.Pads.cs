using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Windows.Input;
using Maswadda.App.Behaviors;
using Maswadda.Application.Models;
using Maswadda.Application.Ports;
using Maswadda.Application.Services;
using Maswadda.Domain.Entities;
using Microsoft.Extensions.Logging;

namespace Maswadda.App.ViewModels;

/// <summary>
/// Pads sidebar and pad navigation: Pinned pads / Folders / Pads sections (sort, collapse), rename, pin, move,
/// reorder, drag-and-drop, delete, task badges and the tasks summary, and open pads with per-pad Back / Forward.
/// <para>Every edit goes through a column-scoped workspace call and the sidebar is then re-read from the database, so
/// the sidebar never holds (or writes back) a stale copy of a pad.</para>
/// <para>Navigation API (built for a future tab strip): <see cref="OpenPads"/> with one <see cref="ActiveOpenPad"/>;
/// every "open this pad" request goes through <see cref="OpenPadAsync"/>; each open pad keeps its own history;
/// <see cref="ActivateOpenPadAsync"/> / <see cref="CloseOpenPadAsync"/> switch and close; <see cref="PadDeleted"/>
/// fires after a pad is deleted (open instances are already moved off it). Titles update live everywhere because
/// every view shares the same <see cref="BoardListItemViewModel"/>.</para>
/// </summary>
public sealed partial class MainViewModel
{
    private const int MaxHistoryLength = 64;

    private readonly IUiStateStore? _uiState;
    private readonly SemaphoreSlim _sidebarGate = new(1, 1);
    private BoardListItemViewModel? _selectedBoard;
    private OpenPadViewModel? _activeOpenPad;
    private bool _isSidebarDragActive;
    private bool _preferencesLoaded;
    private int _loadSequence;

    private enum PadLoadResult
    {
        Applied,
        Superseded,
        Missing
    }

    /// <summary>Raised after a pad is deleted. Its tabs are already closed and a neighbouring tab or pad is shown.</summary>
    public event EventHandler<Guid>? PadDeleted;

    /// <summary>
    /// WAVE2-MERGE: B2's tasks dashboard subscribes here (or replaces <see cref="OpenTasksDashboardAsync"/>).
    /// Until something handles it, the footer jumps to the next pad with open tasks.
    /// </summary>
    public event EventHandler? TasksDashboardRequested;

    /// <summary>All pads (pinned first), used by Quick Open and the collapsed rail.</summary>
    public ObservableCollection<BoardListItemViewModel> Boards { get; } = [];
    public ObservableCollection<BoardFolderViewModel> Folders { get; } = [];
    public PadSectionViewModel PinnedSection { get; } = new(
        PadSectionRef.Pinned,
        "PINNED PADS",
        description: "Pinned pads are favourites: they also stay in their folder. Drop a pad here to pin it.");

    public SidebarGroupViewModel FoldersGroup { get; } = new(
        "folders",
        "FOLDERS",
        "Folders group pads. Drop a pad on a folder to add it; drag a folder to reorder.");

    public PadSectionViewModel UngroupedSection { get; } = new(
        PadSectionRef.Ungrouped,
        "PADS",
        description: "Pads that are not in a folder. Drop a pad here to take it out of its folder.");

    public IReadOnlyList<BoardListItemViewModel> PinnedBoards => PinnedSection.Rows.Select(r => r.Pad).ToList();
    public IReadOnlyList<BoardListItemViewModel> UngroupedBoards => UngroupedSection.Rows.Select(r => r.Pad).ToList();
    public bool HasFolders => Folders.Count > 0;

    /// <summary>The PINNED PADS section shows when it has pads, and while a pad is being dragged (to drop it there).</summary>
    public bool ShowPinnedSection => PinnedSection.HasRows || IsSidebarDragActive;

    public bool IsSidebarDragActive
    {
        get => _isSidebarDragActive;
        set => SetProperty(ref _isSidebarDragActive, value, () => OnPropertyChanged(nameof(ShowPinnedSection)));
    }

    /// <summary>Open pads, one per tab of the tab strip (pinned tabs first); empty when every tab is closed.</summary>
    public ObservableCollection<OpenPadViewModel> OpenPads { get; } = [];

    public OpenPadViewModel? ActiveOpenPad
    {
        get => _activeOpenPad;
        private set => SetProperty(ref _activeOpenPad, value);
    }

    /// <summary>
    /// The pad shown on the canvas. Setting it navigates; list controls that push null when their items change are
    /// ignored, so the open pad is never lost.
    /// </summary>
    public BoardListItemViewModel? SelectedBoard
    {
        get => _selectedBoard;
        set
        {
            if (value is null)
            {
                OnPropertyChanged();
                return;
            }

            if (!ReferenceEquals(value, _selectedBoard))
            {
                _ = ShowPadSafeAsync(value.Id);
            }
        }
    }

    /// <summary>The pad the user is on (the one asked for last, even while it is still loading).</summary>
    public Guid? CurrentPadId => ActiveOpenPad?.PadId ?? Board.ActiveBoard?.Id;
    public BoardListItemViewModel? CurrentPad => CurrentPadId is { } id ? FindPad(id) : null;

    public string AddCurrentPadToolTip => CurrentPad is { } pad
        ? $"Add the open pad \"{pad.Title}\" to this folder"
        : "Add the open pad to this folder";

    public bool CanGoBackBoard => ActiveOpenPad?.BackStack.Count > 0;
    public bool CanGoForwardBoard => ActiveOpenPad?.ForwardStack.Count > 0;
    public string BackBreadcrumbText => CanGoBackBoard ? $"← {TitleOf(ActiveOpenPad!.BackStack[^1])}" : string.Empty;
    public string ForwardBreadcrumbText => CanGoForwardBoard ? $"{TitleOf(ActiveOpenPad!.ForwardStack[^1])} →" : string.Empty;
    public string BackToolTip => HistoryToolTip("Back to", ActiveOpenPad?.BackStack, "Alt+← or mouse Back button");
    public string ForwardToolTip => HistoryToolTip("Forward to", ActiveOpenPad?.ForwardStack, "Alt+→ or mouse Forward button");
    public IReadOnlyList<Guid> BackHistory => (ActiveOpenPad?.BackStack ?? []).AsReadOnly();
    public IReadOnlyList<Guid> ForwardHistory => (ActiveOpenPad?.ForwardStack ?? []).AsReadOnly();

    public ICommand CreateBoardCommand { get; private set; } = null!;
    public ICommand CreatePadInFolderCommand { get; private set; } = null!;
    public ICommand OpenBoardCommand { get; private set; } = null!;
    public ICommand StartRenameBoardCommand { get; private set; } = null!;
    public ICommand CommitRenameBoardCommand { get; private set; } = null!;
    public ICommand CancelRenameBoardCommand { get; private set; } = null!;
    public ICommand DeleteBoardCommand { get; private set; } = null!;
    public ICommand LinkPadFolderCommand { get; private set; } = null!;
    public ICommand TogglePinBoardCommand { get; private set; } = null!;
    public ICommand MoveBoardToFolderCommand { get; private set; } = null!;
    public ICommand MoveBoardToNewFolderCommand { get; private set; } = null!;
    public ICommand RemoveBoardFromFolderCommand { get; private set; } = null!;
    public ICommand MoveBoardUpCommand { get; private set; } = null!;
    public ICommand MoveBoardDownCommand { get; private set; } = null!;
    public ICommand SidebarDropCommand { get; private set; } = null!;
    public ICommand CreateFolderCommand { get; private set; } = null!;
    public ICommand ToggleFolderCollapsedCommand { get; private set; } = null!;
    public ICommand StartRenameFolderCommand { get; private set; } = null!;
    public ICommand CommitRenameFolderCommand { get; private set; } = null!;
    public ICommand CancelRenameFolderCommand { get; private set; } = null!;
    public ICommand DeleteFolderCommand { get; private set; } = null!;
    public ICommand MoveFolderUpCommand { get; private set; } = null!;
    public ICommand MoveFolderDownCommand { get; private set; } = null!;
    public ICommand AddCurrentPadToFolderCommand { get; private set; } = null!;
    public ICommand ToggleGroupCollapsedCommand { get; private set; } = null!;
    public ICommand SetGroupSortCommand { get; private set; } = null!;
    public ICommand OpenTasksDashboardCommand { get; private set; } = null!;
    public ICommand NavigateBackBoardCommand { get; private set; } = null!;
    public ICommand NavigateForwardBoardCommand { get; private set; } = null!;

    private void InitializePadCommands()
    {
        CreateBoardCommand = PadCommand(_ => CreatePadAsync(null), "Create Pad");
        CreatePadInFolderCommand = PadCommand(p => CreatePadAsync(p as BoardFolderViewModel), "Create Pad");
        OpenBoardCommand = PadCommand(p => ResolvePad(p) is { } pad ? ShowPadAsync(pad.Id) : Task.CompletedTask, "Open Pad");
        LinkPadFolderCommand = PadCommand(p => ResolvePad(p) is { } pad ? LinkPadFolderAsync(pad) : Task.CompletedTask, "Link Project Folder");
        StartRenameBoardCommand = new RelayCommand(p => StartRenamePad(ResolveRow(p)), onError: ex => ReportFault("Rename Pad", ex));
        CommitRenameBoardCommand = PadCommand(p => CommitRenamePadAsync(ResolveRow(p)), "Rename Pad");
        CancelRenameBoardCommand = new RelayCommand(p => CancelRenamePad(ResolveRow(p)), onError: ex => ReportFault("Rename Pad", ex));
        DeleteBoardCommand = PadCommand(DeletePadWithConfirmAsync, "Delete Pad", _ => Boards.Count > 0);
        TogglePinBoardCommand = PadCommand(p => ResolvePad(p) is { } pad ? EditAsync(() => _workspace.SetBoardPinnedAsync(pad.Id, !pad.IsPinned)) : Task.CompletedTask, "Pin Pad");
        MoveBoardToFolderCommand = PadCommand(p => p is PadFolderMove move ? MovePadToFolderAsync(move.Pad, move.Folder) : Task.CompletedTask, "Move Pad");
        MoveBoardToNewFolderCommand = PadCommand(p => MovePadToNewFolderAsync(ResolvePad(p)), "Move Pad");
        RemoveBoardFromFolderCommand = PadCommand(p => ResolvePad(p) is { } pad ? MovePadToFolderAsync(pad, null) : Task.CompletedTask, "Remove from Folder");
        MoveBoardUpCommand = PadCommand(p => MovePadWithinSectionAsync(ResolveRow(p), -1), "Reorder Pad");
        MoveBoardDownCommand = PadCommand(p => MovePadWithinSectionAsync(ResolveRow(p), 1), "Reorder Pad");
        SidebarDropCommand = PadCommand(DropAsync, "Drop Pad", p => p is DropRequest request && PlanDrop(request) is not null);

        CreateFolderCommand = PadCommand(_ => CreateFolderWithPromptAsync(), "Create Folder");
        ToggleFolderCollapsedCommand = PadCommand(p => p is BoardFolderViewModel f ? SetFolderCollapsedAsync(f, !f.IsCollapsed) : Task.CompletedTask, "Toggle Folder");
        StartRenameFolderCommand = new RelayCommand(p => StartRenameFolder(p as BoardFolderViewModel), onError: ex => ReportFault("Rename Folder", ex));
        CommitRenameFolderCommand = PadCommand(p => CommitRenameFolderAsync(p as BoardFolderViewModel), "Rename Folder");
        CancelRenameFolderCommand = new RelayCommand(p => CancelRenameFolder(p as BoardFolderViewModel), onError: ex => ReportFault("Rename Folder", ex));
        DeleteFolderCommand = PadCommand(p => DeleteFolderWithConfirmAsync(p as BoardFolderViewModel), "Delete Folder");
        MoveFolderUpCommand = PadCommand(p => MoveFolderByAsync(p as BoardFolderViewModel, -1), "Reorder Folder");
        MoveFolderDownCommand = PadCommand(p => MoveFolderByAsync(p as BoardFolderViewModel, 1), "Reorder Folder");
        AddCurrentPadToFolderCommand = PadCommand(p => AddCurrentPadToFolderAsync(p as BoardFolderViewModel), "Add Pad to Folder");
        ToggleGroupCollapsedCommand = PadCommand(p => p is SidebarGroupViewModel g ? SetGroupCollapsedAsync(g, !g.IsCollapsed) : Task.CompletedTask, "Collapse Section");
        SetGroupSortCommand = PadCommand(p => p is SidebarSortChoice choice ? SetGroupSortAsync(choice.Group, choice.Mode) : Task.CompletedTask, "Sort Section");
        OpenTasksDashboardCommand = PadCommand(_ => OpenTasksDashboardAsync(), "Tasks");

        NavigateBackBoardCommand = PadCommand(_ => NavigateHistoryAsync(back: true), "Navigate Back", _ => CanGoBackBoard);
        NavigateForwardBoardCommand = PadCommand(_ => NavigateHistoryAsync(back: false), "Navigate Forward", _ => CanGoForwardBoard);

        Board.PropertyChanged += OnBoardTaskStatsChanged;
    }

    // ---------------------------------------------------------------- loading and refreshing

    public async Task InitializeAsync()
    {
        using IOperationHandle op = _operationTracker.Begin("Initializing workspace", "Loading pads & preferences");
        try
        {
            ApplySettings(_settingsService.Current);
            await LoadSidebarPreferencesAsync();
            Board defaultBoard = await _workspace.EnsureDefaultBoardAsync();
            await RefreshSidebarAsync();
            await RestoreTabsOrOpenAsync(FindPad(defaultBoard.Id)?.Id ?? Boards[0].Id);

            op.Complete("Workspace ready");
        }
        catch (Exception ex)
        {
            op.Fail("Failed to initialize workspace", ex);
            ReportFault("Initialize Workspace", ex);
        }
    }

    /// <summary>Re-reads every pad, folder and task count from the database and syncs the sidebar to it.</summary>
    public async Task RefreshSidebarAsync()
    {
        await _sidebarGate.WaitAsync();
        try
        {
            await RefreshSidebarCoreAsync();
        }
        finally
        {
            _sidebarGate.Release();
        }
    }

    /// <summary>Re-sorts the known pads into the Pinned pads, folder and Pads sections, honouring each sort mode.</summary>
    public void RebuildSidebarGroups()
    {
        HashSet<Guid> folderIds = Folders.Select(f => f.Id).ToHashSet();
        IReadOnlyList<BoardListItemViewModel> PadsOf(PadSectionRef section, PadSortMode mode) =>
            PadOrdering.ApplySort(PadOrdering.PadsInSection(Boards, p => p.Model, section, folderIds), mode, p => p.Title, p => p.LastEditedAt);

        PinnedSection.SyncRows(PadsOf(PinnedSection.Reference, PinnedSection.SortMode));
        CollectionSync.Sync(Folders, PadOrdering.ApplySort(PadOrdering.SortFolders(Folders, f => f.Model), FoldersGroup.SortMode, f => f.Name, LastEditedIn));
        foreach (BoardFolderViewModel folder in Folders)
        {
            folder.Section.SortMode = FoldersGroup.SortMode;
            folder.Section.SyncRows(PadsOf(folder.Section.Reference, FoldersGroup.SortMode));
        }

        UngroupedSection.SyncRows(PadsOf(UngroupedSection.Reference, UngroupedSection.SortMode));
        OnPropertyChanged(nameof(PinnedBoards));
        OnPropertyChanged(nameof(UngroupedBoards));
        OnPropertyChanged(nameof(HasFolders));
        OnPropertyChanged(nameof(ShowPinnedSection));
    }

    private async Task RefreshSidebarCoreAsync()
    {
        IReadOnlyList<Board> boards = await _workspace.GetBoardsAsync();
        IReadOnlyList<BoardFolder> folders = await _workspace.GetFoldersAsync();
        IReadOnlyList<PadActivity> activity = await _workspace.GetPadActivityAsync();

        Dictionary<Guid, BoardListItemViewModel> pads = Boards.ToDictionary(b => b.Id);
        List<BoardListItemViewModel> desiredPads = PadOrdering.SortPads(boards, b => b)
            .OrderByDescending(b => b.IsPinned)
            .Select(b =>
            {
                if (!pads.TryGetValue(b.Id, out BoardListItemViewModel? vm))
                {
                    return new BoardListItemViewModel(b);
                }

                vm.UpdateModel(b);
                return vm;
            })
            .ToList();
        CollectionSync.Sync(Boards, desiredPads);

        Dictionary<Guid, BoardFolderViewModel> existingFolders = Folders.ToDictionary(f => f.Id);
        List<BoardFolderViewModel> desiredFolders = PadOrdering.SortFolders(folders, f => f)
            .Select(f =>
            {
                if (!existingFolders.TryGetValue(f.Id, out BoardFolderViewModel? vm))
                {
                    return new BoardFolderViewModel(f);
                }

                if (!vm.IsRenaming)
                {
                    vm.UpdateModel(f);
                }

                return vm;
            })
            .ToList();
        CollectionSync.Sync(Folders, desiredFolders);

        ApplyActivity(activity);
        RebuildSidebarGroups();
        UpdateActivePad();
        PruneHistory();
        ((AsyncRelayCommand)DeleteBoardCommand).NotifyCanExecuteChanged();
    }

    /// <summary>Runs one sidebar edit (serialised with the others), then re-reads the truth.</summary>
    private async Task EditAsync(Func<Task> edit)
    {
        await _sidebarGate.WaitAsync();
        try
        {
            await edit();
            await RefreshSidebarCoreAsync();
        }
        finally
        {
            _sidebarGate.Release();
        }
    }

    // ---------------------------------------------------------------- open pads and history

    /// <summary>
    /// The one entry point for opening a pad. Everything that opens a pad for the user (sidebar, Quick Open, search, a new
    /// pad) comes through <see cref="ShowPadAsync"/>, which never replaces the pad of a tab; portals use <see cref="FollowPortalAsync"/>.
    /// With <paramref name="inNewTab"/> the pad gets its own open instance (or the existing one is activated);
    /// otherwise the active instance switches to it and records the previous pad in its history.
    /// </summary>
    public async Task OpenPadAsync(Guid padId, bool inNewTab = false, bool recordHistory = true)
    {
        BoardListItemViewModel? pad = FindPad(padId);
        if (pad is null)
        {
            Notifications.Publish("Pad Missing", "That pad was deleted or does not exist.", ToastSeverity.Warning);
            RemoveFromHistory(padId);
            return;
        }

        OpenPadViewModel? tab = ActiveOpenPad;

        // A pinned tab stays on its pad: another pad opened from it gets its own tab.
        inNewTab |= tab is { IsPinned: true } && tab.PadId != padId;
        if (inNewTab || tab is null)
        {
            if (inNewTab && FindTab(padId) is { } existing)
            {
                if (ReferenceEquals(existing, tab) && Board.ActiveBoard?.Id == padId)
                {
                    return; // already shown
                }

                await ActivateOpenPadAsync(existing);
                return;
            }

            tab = new OpenPadViewModel(pad);
            OpenPads.Insert(NewTabIndex(), tab);
            SetActiveOpenPad(tab);
            await LoadActiveOpenPadAsync(undoLastPush: false);
            return;
        }

        if (tab.PadId == padId && Board.ActiveBoard?.Id == padId)
        {
            return;
        }

        bool pushed = false;
        if (recordHistory && tab.PadId != padId)
        {
            Push(tab.BackStack, tab.PadId);
            tab.ForwardStack.Clear();
            pushed = true;
        }

        tab.Pad = pad;
        await LoadActiveOpenPadAsync(pushed);
    }

    /// <summary>Opens a pad in the active tab, with Back to the pad it showed.</summary>
    public Task NavigateToBoardAsync(Guid boardId, bool pushHistory = true) =>
        OpenPadAsync(boardId, inNewTab: false, recordHistory: pushHistory);

    public Task SwitchBoardSafeAsync(Guid boardId) => ShowPadSafeAsync(boardId);

    /// <summary>Makes an open pad the active one and shows it.</summary>
    public async Task ActivateOpenPadAsync(OpenPadViewModel openPad)
    {
        if (!OpenPads.Contains(openPad))
        {
            return;
        }

        SetActiveOpenPad(openPad);
        await LoadActiveOpenPadAsync(undoLastPush: false);
    }

    /// <summary>
    /// Closes an open pad (a pinned tab stays open) and shows its neighbour when it was active. Closing the last tab
    /// shows the "No pad open" panel; see MainViewModel.Tabs.cs for every close variant.
    /// </summary>
    public Task CloseOpenPadAsync(OpenPadViewModel openPad) => CloseTabsAsync(openPad, PadTabCloseKind.Close);

    private async Task ShowPadSafeAsync(Guid boardId)
    {
        try
        {
            await ShowPadAsync(boardId);
        }
        catch (Exception ex)
        {
            ReportFault("Open Pad", ex);
        }
    }

    private async Task NavigateHistoryAsync(bool back)
    {
        PruneHistory();
        if (ActiveOpenPad is not { } tab)
        {
            return;
        }

        List<Guid> from = back ? tab.BackStack : tab.ForwardStack;
        List<Guid> to = back ? tab.ForwardStack : tab.BackStack;
        if (from.Count == 0 || FindPad(from[^1]) is not { } target)
        {
            return;
        }

        from.RemoveAt(from.Count - 1);
        Push(to, tab.PadId);
        tab.Pad = target;
        await LoadActiveOpenPadAsync(undoLastPush: false);
    }

    private void SetActiveOpenPad(OpenPadViewModel openPad)
    {
        foreach (OpenPadViewModel tab in OpenPads)
        {
            tab.IsActive = ReferenceEquals(tab, openPad);
        }

        ActiveOpenPad = openPad;
        NotifyHistoryChanged();
    }

    private async Task LoadActiveOpenPadAsync(bool undoLastPush)
    {
        if (ActiveOpenPad is not { } tab)
        {
            return;
        }

        Guid padId = tab.PadId;
        NotifyHistoryChanged();
        PadLoadResult result = await LoadBoardByIdAsync(padId);
        if (result == PadLoadResult.Missing)
        {
            if (undoLastPush && tab.BackStack.Count > 0 && FindPad(tab.BackStack[^1]) is { } previous)
            {
                tab.BackStack.RemoveAt(tab.BackStack.Count - 1);
                tab.Pad = previous;
            }

            await RefreshSidebarAsync();
        }

        NotifyHistoryChanged();
    }

    /// <summary>
    /// Loads a pad onto the canvas. Each call takes a ticket; if a newer pad was asked for meanwhile, this result is
    /// dropped, so rapid clicks never show one pad's cards under another pad's title.
    /// </summary>
    private async Task<PadLoadResult> LoadBoardByIdAsync(Guid boardId)
    {
        int ticket = Interlocked.Increment(ref _loadSequence);
        Preview.Close();
        Board.CancelConnectMode();

        BoardSnapshot? snapshot = await _workspace.LoadBoardAsync(boardId);
        if (ticket != Volatile.Read(ref _loadSequence))
        {
            return PadLoadResult.Superseded;
        }

        if (snapshot is null)
        {
            Notifications.Publish("Pad Not Found", "The selected pad no longer exists.", ToastSeverity.Warning);
            return PadLoadResult.Missing;
        }

        Board.LoadSnapshot(snapshot);
        UpdateActivePad();
        ApplyLiveTaskCounts();
        return PadLoadResult.Applied;
    }

    private void UpdateActivePad()
    {
        BoardListItemViewModel? active = Board.ActiveBoard is { } board ? FindPad(board.Id) : null;
        foreach (BoardListItemViewModel pad in Boards)
        {
            pad.IsActive = ReferenceEquals(pad, active);
        }

        if (!ReferenceEquals(active, _selectedBoard))
        {
            _selectedBoard = active;
            OnPropertyChanged(nameof(SelectedBoard));
        }

        OnPropertyChanged(nameof(CurrentPad));
        OnPropertyChanged(nameof(AddCurrentPadToolTip));
        UpdateOpenTabIndicators();
    }

    private static void Push(List<Guid> stack, Guid id)
    {
        if (stack.Count > 0 && stack[^1] == id)
        {
            return;
        }

        stack.Add(id);
        if (stack.Count > MaxHistoryLength)
        {
            stack.RemoveAt(0);
        }
    }

    private void RemoveFromHistory(Guid boardId)
    {
        foreach (OpenPadViewModel tab in OpenPads)
        {
            tab.BackStack.RemoveAll(id => id == boardId);
            tab.ForwardStack.RemoveAll(id => id == boardId);
        }

        PruneHistory();
    }

    /// <summary>Drops deleted pads, repeated neighbours, and entries equal to the shown pad from every open pad's history.</summary>
    private void PruneHistory()
    {
        HashSet<Guid> known = Boards.Select(b => b.Id).ToHashSet();
        foreach (OpenPadViewModel tab in OpenPads)
        {
            foreach (List<Guid> stack in new[] { tab.BackStack, tab.ForwardStack })
            {
                stack.RemoveAll(id => !known.Contains(id));
                for (int i = stack.Count - 1; i > 0; i--)
                {
                    if (stack[i] == stack[i - 1])
                    {
                        stack.RemoveAt(i);
                    }
                }

                while (stack.Count > 0 && stack[^1] == tab.PadId)
                {
                    stack.RemoveAt(stack.Count - 1);
                }
            }
        }

        NotifyHistoryChanged();
    }

    private void NotifyHistoryChanged()
    {
        OnPropertyChanged(nameof(CanGoBackBoard));
        OnPropertyChanged(nameof(CanGoForwardBoard));
        OnPropertyChanged(nameof(BackBreadcrumbText));
        OnPropertyChanged(nameof(ForwardBreadcrumbText));
        OnPropertyChanged(nameof(BackToolTip));
        OnPropertyChanged(nameof(ForwardToolTip));
        ((AsyncRelayCommand)NavigateBackBoardCommand).NotifyCanExecuteChanged();
        ((AsyncRelayCommand)NavigateForwardBoardCommand).NotifyCanExecuteChanged();
        ScheduleTabsSave();
    }

    private string HistoryToolTip(string verb, List<Guid>? stack, string keys)
    {
        if (stack is not { Count: > 0 })
        {
            return string.Empty;
        }

        string text = $"{verb} \"{TitleOf(stack[^1])}\" ({keys})";
        if (stack.Count > 1)
        {
            IEnumerable<string> earlier = stack.Take(stack.Count - 1).Reverse().Take(6).Select(TitleOf);
            text += $"\nThen: {string.Join(" › ", earlier)}{(stack.Count > 7 ? " › …" : string.Empty)}";
        }

        return text;
    }

    private string TitleOf(Guid id) => FindPad(id)?.Title ?? "Pad";

    // ---------------------------------------------------------------- pads

    private async Task CreatePadAsync(BoardFolderViewModel? folder)
    {
        Board? created = null;
        await EditAsync(async () =>
            created = await _workspace.CreatePadAsync(PadOrdering.NextDefaultPadTitle(Boards.Select(b => b.Title)), folder?.Id));
        if (created is null)
        {
            return;
        }

        if (folder is { IsCollapsed: true })
        {
            await SetFolderCollapsedAsync(folder, false);
        }

        if (folder is null && UngroupedSection.IsCollapsed)
        {
            await SetGroupCollapsedAsync(UngroupedSection, false);
        }

        await ShowPadAsync(created.Id);
        if (IsSidebarOpen && FindPad(created.Id) is { } pad)
        {
            StartRenamePad(ResolveRow(pad));
        }
    }

    private void StartRenamePad(PadRowViewModel? row)
    {
        if (row is null)
        {
            return;
        }

        CancelAllRenames();
        row.EditableTitle = row.Pad.Title;
        row.IsRenaming = true;
    }

    private async Task CommitRenamePadAsync(PadRowViewModel? row)
    {
        if (row is null || !row.IsRenaming)
        {
            return;
        }

        row.IsRenaming = false;
        string trimmed = row.EditableTitle.Trim();
        if (trimmed.Length == 0 || trimmed == row.Pad.Title)
        {
            row.EditableTitle = row.Pad.Title;
            return;
        }

        await RenamePadAsync(row.Pad, trimmed);
    }

    private async Task RenamePadAsync(BoardListItemViewModel pad, string trimmed)
    {
        pad.Title = trimmed;
        await EditAsync(() => _workspace.RenameBoardAsync(pad.Id, trimmed));
        if (Board.ActiveBoard?.Id == pad.Id)
        {
            Board.ActiveBoard.Rename(trimmed, DateTimeOffset.UtcNow);
        }

        // Portal cards on the open pad show the new name at once (D22).
        await Board.RefreshPortalTitlesAsync();
        NotifyHistoryChanged();
    }

    private static void CancelRenamePad(PadRowViewModel? row)
    {
        if (row is null)
        {
            return;
        }

        row.EditableTitle = row.Pad.Title;
        row.IsRenaming = false;
    }

    private void CancelAllRenames()
    {
        foreach (PadRowViewModel row in AllRows().Where(r => r.IsRenaming))
        {
            CancelRenamePad(row);
        }

        foreach (BoardFolderViewModel folder in Folders.Where(f => f.IsRenaming))
        {
            CancelRenameFolder(folder);
        }
    }

    private async Task MovePadToFolderAsync(BoardListItemViewModel pad, BoardFolderViewModel? folder)
    {
        await EditAsync(() => _workspace.MovePadAsync(pad.Id, folder is null ? PadSectionRef.Ungrouped : PadSectionRef.Folder(folder.Id)));
        await RevealSectionAsync(folder is null ? UngroupedSection : folder.Section);
    }

    private async Task MovePadToNewFolderAsync(BoardListItemViewModel? pad)
    {
        if (pad is null)
        {
            return;
        }

        string? name = await Dialog.PromptAsync(
            "New Folder",
            $"Name the new folder for \"{pad.Title}\":",
            initialValue: NextFolderName(),
            placeholder: "Project Ideas",
            confirmLabel: "Create and Move",
            cancelLabel: "Cancel");
        if (!string.IsNullOrWhiteSpace(name) && await CreateFolderNamedAsync(name) is { } folder)
        {
            await MovePadToFolderAsync(pad, folder);
        }
    }

    private Task MovePadWithinSectionAsync(PadRowViewModel? row, int delta)
    {
        if (row is null)
        {
            return Task.CompletedTask;
        }

        if (!row.Section.IsManualSort)
        {
            Notifications.Publish(
                "Sorted Automatically",
                $"This list is sorted {SidebarGroupViewModel.SortLabel(row.Section.SortMode).ToLowerInvariant()}. Choose \"…\" > Manual on the section header to order it by hand.",
                ToastSeverity.Info);
            return Task.CompletedTask;
        }

        return EditAsync(() => _workspace.MovePadWithinSectionAsync(row.Pad.Id, row.Section.Reference, delta));
    }

    private async Task AddCurrentPadToFolderAsync(BoardFolderViewModel? folder)
    {
        if (folder is null)
        {
            return;
        }

        if (CurrentPad is not { } pad)
        {
            Notifications.Publish("No Open Pad", "Open a pad first, then add it to the folder.", ToastSeverity.Info);
            return;
        }

        await MovePadToFolderAsync(pad, folder);
    }

    private async Task DeletePadWithConfirmAsync(object? parameter)
    {
        BoardListItemViewModel? pad = ResolvePad(parameter);
        if (pad is null)
        {
            return;
        }

        bool confirmed = await Dialog.ConfirmAsync(
            "Delete Pad",
            $"Delete \"{pad.Title}\" and all its cards? This cannot be undone.",
            confirmLabel: "Delete Pad",
            cancelLabel: "Cancel",
            tone: DialogTone.Danger);
        if (confirmed)
        {
            await DeletePadAsync(pad, (parameter as PadRowViewModel)?.Section);
        }
    }

    /// <summary>
    /// Deletes a pad. Deleting a pad that is not open leaves you where you are; its tabs close (pinned ones too) and the
    /// neighbouring tab is shown, or, when it was the only tab, its neighbour in the same section (the next row, else the
    /// previous one) opens. Raises <see cref="PadDeleted"/>.
    /// </summary>
    public async Task DeletePadAsync(BoardListItemViewModel pad, PadSectionViewModel? fromSection = null)
    {
        Guid? neighbour = FindNeighbourPad(pad, fromSection);
        await EditAsync(async () =>
        {
            await _workspace.DeleteBoardAsync(pad.Id);
            if ((await _workspace.GetBoardsAsync()).Count == 0)
            {
                neighbour = (await _workspace.EnsureDefaultBoardAsync()).Id;
            }
        });

        RemoveFromHistory(pad.Id);
        await CloseTabsOfDeletedPadAsync(pad.Id, neighbour);

        Notifications.Publish("Pad Deleted", $"Deleted \"{pad.Title}\".", ToastSeverity.Info);
        PadDeleted?.Invoke(this, pad.Id);
    }

    private Guid? FindNeighbourPad(BoardListItemViewModel pad, PadSectionViewModel? fromSection)
    {
        PadSectionViewModel section = fromSection ?? HomeSectionOf(pad);
        int index = section.IndexOf(pad);
        if (index >= 0 && index + 1 < section.Rows.Count)
        {
            return section.Rows[index + 1].Pad.Id;
        }

        if (index > 0)
        {
            return section.Rows[index - 1].Pad.Id;
        }

        return Boards.FirstOrDefault(b => b.Id != pad.Id)?.Id;
    }

    // ---------------------------------------------------------------- folders

    private async Task CreateFolderWithPromptAsync()
    {
        string? name = await Dialog.PromptAsync(
            "New Folder",
            "Name the folder. Then drag pads onto it, or use a pad's \"…\" menu > Move to folder.",
            initialValue: NextFolderName(),
            placeholder: "Project Ideas",
            confirmLabel: "Create Folder",
            cancelLabel: "Cancel");
        if (!string.IsNullOrWhiteSpace(name))
        {
            await CreateFolderNamedAsync(name);
        }
    }

    public async Task<BoardFolderViewModel?> CreateFolderNamedAsync(string name)
    {
        BoardFolder? created = null;
        await EditAsync(async () => created = await _workspace.CreateFolderAsync(name.Trim()));
        if (FoldersGroup.IsCollapsed)
        {
            await SetGroupCollapsedAsync(FoldersGroup, false);
        }

        return created is null ? null : Folders.FirstOrDefault(f => f.Id == created.Id);
    }

    private async Task SetFolderCollapsedAsync(BoardFolderViewModel folder, bool collapsed)
    {
        folder.IsCollapsed = collapsed;
        await EditAsync(() => _workspace.SetFolderCollapsedAsync(folder.Id, collapsed));
    }

    private Task MoveFolderByAsync(BoardFolderViewModel? folder, int delta)
    {
        if (folder is null)
        {
            return Task.CompletedTask;
        }

        if (!FoldersGroup.IsManualSort)
        {
            Notifications.Publish("Sorted Automatically", "Folders are sorted automatically. Choose \"…\" > Manual on the FOLDERS header to order them by hand.", ToastSeverity.Info);
            return Task.CompletedTask;
        }

        return EditAsync(() => _workspace.MoveFolderByAsync(folder.Id, delta));
    }

    private void StartRenameFolder(BoardFolderViewModel? folder)
    {
        if (folder is null)
        {
            return;
        }

        CancelAllRenames();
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
        if (trimmed.Length == 0 || trimmed == folder.Name)
        {
            folder.EditableName = folder.Name;
            return;
        }

        folder.Name = trimmed;
        await EditAsync(() => _workspace.RenameFolderAsync(folder.Id, trimmed));
    }

    private static void CancelRenameFolder(BoardFolderViewModel? folder)
    {
        if (folder is null)
        {
            return;
        }

        folder.EditableName = folder.Name;
        folder.IsRenaming = false;
    }

    private async Task DeleteFolderWithConfirmAsync(BoardFolderViewModel? folder)
    {
        if (folder is null)
        {
            return;
        }

        int count = folder.Rows.Count;
        bool confirmed = await Dialog.ConfirmAsync(
            "Delete Folder",
            count == 0
                ? $"Delete the empty folder \"{folder.Name}\"?"
                : $"Delete the folder \"{folder.Name}\"? Its {count} pad(s) are kept and move to PADS.",
            confirmLabel: "Delete Folder",
            cancelLabel: "Cancel",
            tone: DialogTone.Warning);
        if (confirmed)
        {
            await DeleteFolderAsync(folder);
        }
    }

    /// <summary>Deletes a folder; its pads are never deleted, they become ungrouped.</summary>
    public Task DeleteFolderAsync(BoardFolderViewModel folder) =>
        EditAsync(() => _workspace.DeleteFolderAsync(folder.Id));

    private string NextFolderName()
    {
        var taken = Folders.Select(f => f.Name).ToHashSet(StringComparer.CurrentCultureIgnoreCase);
        int n = Folders.Count + 1;
        while (taken.Contains($"Folder {n}"))
        {
            n++;
        }

        return $"Folder {n}";
    }

    private DateTimeOffset LastEditedIn(BoardFolderViewModel folder) =>
        folder.Rows.Select(r => r.Pad.LastEditedAt).DefaultIfEmpty(folder.Model.UpdatedAt).Max();

    // ---------------------------------------------------------------- sections: collapse, sort, preferences

    private async Task SetGroupCollapsedAsync(SidebarGroupViewModel group, bool collapsed)
    {
        group.IsCollapsed = collapsed;
        await SaveSidebarPreferencesAsync();
    }

    private async Task SetGroupSortAsync(SidebarGroupViewModel group, PadSortMode mode)
    {
        group.SortMode = mode;
        RebuildSidebarGroups();
        await SaveSidebarPreferencesAsync();
    }

    private async Task RevealSectionAsync(PadSectionViewModel section)
    {
        if (section.Folder is { IsCollapsed: true } folder)
        {
            await SetFolderCollapsedAsync(folder, false);
        }

        SidebarGroupViewModel group = section.Kind == PadSectionKind.Folder ? FoldersGroup : section;
        if (group.IsCollapsed)
        {
            await SetGroupCollapsedAsync(group, false);
        }
    }

    private async Task LoadSidebarPreferencesAsync()
    {
        if (_preferencesLoaded || _uiState is null)
        {
            return;
        }

        _preferencesLoaded = true;
        try
        {
            SidebarPreferences prefs = await _uiState.LoadAsync<SidebarPreferences>(SidebarPreferences.StorageKey) ?? new SidebarPreferences();
            PinnedSection.SortMode = prefs.PinnedSort;
            FoldersGroup.SortMode = prefs.FoldersSort;
            UngroupedSection.SortMode = prefs.PadsSort;
            PinnedSection.IsCollapsed = prefs.PinnedCollapsed;
            FoldersGroup.IsCollapsed = prefs.FoldersCollapsed;
            UngroupedSection.IsCollapsed = prefs.PadsCollapsed;
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Could not load sidebar preferences; using defaults.");
        }
    }

    private async Task SaveSidebarPreferencesAsync()
    {
        if (_uiState is null)
        {
            return;
        }

        try
        {
            await _uiState.SaveAsync(SidebarPreferences.StorageKey, new SidebarPreferences
            {
                PinnedSort = PinnedSection.SortMode,
                FoldersSort = FoldersGroup.SortMode,
                PadsSort = UngroupedSection.SortMode,
                PinnedCollapsed = PinnedSection.IsCollapsed,
                FoldersCollapsed = FoldersGroup.IsCollapsed,
                PadsCollapsed = UngroupedSection.IsCollapsed
            });
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Could not save sidebar preferences.");
        }
    }

    // ---------------------------------------------------------------- tasks: badges and summary

    private void ApplyActivity(IReadOnlyList<PadActivity> activity)
    {
        TaskCountService? shared = Board.TaskCounts;
        foreach (PadActivity entry in activity)
        {
            if (FindPad(entry.BoardId) is { } pad)
            {
                pad.LastEditedAt = entry.LastEditedAt;
                if (shared is null)
                {
                    pad.OpenTaskCount = entry.OpenTasks;
                    pad.DoneTaskCount = entry.DoneTasks;
                }
            }
        }

        ApplySharedTaskCounts();
    }

    /// <summary>Pad badges come from the ONE shared task count (the same numbers as the toolbar pill and dashboard).</summary>
    private void ApplySharedTaskCounts()
    {
        if (Board.TaskCounts is { } shared)
        {
            foreach (BoardListItemViewModel pad in Boards)
            {
                PadTaskCount count = shared.For(pad.Id);
                pad.OpenTaskCount = count.Open;
                pad.DoneTaskCount = count.Done;
            }
        }

        ApplyLiveTaskCounts();
    }

    /// <summary>The open pad's counts come from the canvas (instant); the others from the last database read.</summary>
    private void ApplyLiveTaskCounts()
    {
        if (Board.ActiveBoard is { } board && FindPad(board.Id) is { } pad)
        {
            pad.OpenTaskCount = Board.TotalTasksCount - Board.FinishedTasksCount;
            pad.DoneTaskCount = Board.FinishedTasksCount;
        }

    }

    private void OnBoardTaskStatsChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(BoardViewModel.TotalTasksCount) or nameof(BoardViewModel.FinishedTasksCount))
        {
            ApplyLiveTaskCounts();
        }
    }

    // WAVE2-MERGE: B2 — open the tasks dashboard from here (subscribe to TasksDashboardRequested or replace the fallback).
    private async Task OpenTasksDashboardAsync()
    {
        if (TasksDashboardRequested is { } open)
        {
            open(this, EventArgs.Empty);
            return;
        }

        List<BoardListItemViewModel> withOpenTasks = Boards.Where(b => b.OpenTaskCount > 0).ToList();
        if (withOpenTasks.Count == 0)
        {
            Notifications.Publish("No Open Tasks", "Nothing left to do. Mark a card as a task with ✓ Task.", ToastSeverity.Info);
            return;
        }

        int start = withOpenTasks.FindIndex(b => b.Id == CurrentPadId) + 1;
        BoardListItemViewModel next = withOpenTasks[start % withOpenTasks.Count];
        await ShowPadAsync(next.Id);
    }

    // ---------------------------------------------------------------- drag and drop

    private sealed record DropPlan(Func<Task> Execute);

    private Task DropAsync(object? parameter) =>
        parameter is DropRequest request && PlanDrop(request) is { } plan ? plan.Execute() : Task.CompletedTask;

    /// <summary>
    /// Decides what a drop means (null when it is not allowed):
    /// a pad between rows = move it into that row's section at that spot (or just into the section when it is sorted
    /// automatically); a pad on a folder header = add it to the folder; a pad on the Pinned pads / Pads header = pin it
    /// / take it out of its folder; a folder between folders = reorder folders (manual sort only).
    /// </summary>
    private DropPlan? PlanDrop(DropRequest request) =>
        (request.Payload, request.Target, request.Placement) switch
        {
            (PadRowViewModel source, PadRowViewModel target, DropPlacement.Before or DropPlacement.After)
                when !ReferenceEquals(source.Pad, target.Pad) =>
                target.Section.IsManualSort
                    ? new DropPlan(() => DropPadAsync(source.Pad, target.Section, target.Pad.Id, request.Placement == DropPlacement.After))
                    : new DropPlan(() => DropPadAsync(source.Pad, target.Section, null, false)),
            (PadRowViewModel source, PadSectionViewModel section, DropPlacement.Into) =>
                new DropPlan(() => DropPadAsync(source.Pad, section, null, false)),
            (PadRowViewModel source, BoardFolderViewModel folder, DropPlacement.Into) =>
                new DropPlan(() => DropPadAsync(source.Pad, folder.Section, null, false)),
            (BoardFolderViewModel source, BoardFolderViewModel target, DropPlacement.Before or DropPlacement.After)
                when !ReferenceEquals(source, target) && FoldersGroup.IsManualSort =>
                new DropPlan(() => EditAsync(() => _workspace.MoveFolderAsync(source.Id, target.Id, request.Placement == DropPlacement.After))),
            _ => null
        };

    private async Task DropPadAsync(BoardListItemViewModel pad, PadSectionViewModel section, Guid? anchor, bool after)
    {
        await EditAsync(() => _workspace.MovePadAsync(pad.Id, section.Reference, anchor, after));
        await RevealSectionAsync(section);
    }

    // ---------------------------------------------------------------- menus (rendered generically by the view)

    public IReadOnlyList<SidebarAction> GetPadMenu(PadRowViewModel row)
    {
        BoardListItemViewModel pad = row.Pad;
        int index = row.Section.IndexOf(pad);
        bool manual = row.Section.IsManualSort;
        bool inFolder = pad.FolderId is { } fid && Folders.Any(f => f.Id == fid);

        List<SidebarAction> moveTo = Folders
            .Select(f => new SidebarAction(f.Name, MoveBoardToFolderCommand, new PadFolderMove(pad, f), IsEnabled: pad.FolderId != f.Id, IsChecked: pad.FolderId == f.Id))
            .ToList();
        if (moveTo.Count > 0)
        {
            moveTo.Add(SidebarAction.Separator);
        }

        moveTo.Add(new SidebarAction("New folder…", MoveBoardToNewFolderCommand, pad));
        moveTo.Add(new SidebarAction("Remove from folder", RemoveBoardFromFolderCommand, pad, IsEnabled: inFolder));

        return
        [
            new SidebarAction("Open in new tab", OpenBoardInNewTabCommand, pad, "Ctrl+Click"),
            new SidebarAction("Rename", StartRenameBoardCommand, row, "F2"),
            new SidebarAction("Move to folder", Children: moveTo),
            new SidebarAction(pad.IsPinned ? "Remove from Pinned pads" : "Add to Pinned pads", TogglePinBoardCommand, pad),
            new SidebarAction("Move up", MoveBoardUpCommand, row, "Alt+↑", IsEnabled: manual && index > 0),
            new SidebarAction("Move down", MoveBoardDownCommand, row, "Alt+↓", IsEnabled: manual && index >= 0 && index < row.Section.Count - 1),
            new SidebarAction(pad.Model.ProjectFolder is null ? "Link project folder…" : "Change project folder…", LinkPadFolderCommand, pad),
            .. ShareMenu(pad.Id),
            .. DeployMenu(pad.Id),
            SidebarAction.Separator,
            new SidebarAction("Delete pad…", DeleteBoardCommand, row, "Del"),
        ];
    }

    /// <summary>Links a folder to any pad in the sidebar. The open pad shows it on the toolbar; another pad gets a message.</summary>
    private async Task LinkPadFolderAsync(BoardListItemViewModel pad)
    {
        if (await ProjectFolder.ChooseAsync(pad.Id, pad.Model.ProjectFolder) && pad.Id != Board.ActiveBoard?.Id
            && await _workspace.GetBoardAsync(pad.Id) is { } saved)
        {
            pad.UpdateModel(saved);
            Notifications.Publish("Project Folder", $"\"{Shorten(pad.Title)}\" now uses {saved.ProjectFolder}", ToastSeverity.Success);
        }
    }

    public IReadOnlyList<SidebarAction> GetFolderMenu(BoardFolderViewModel folder)
    {
        int index = Folders.IndexOf(folder);
        bool manual = FoldersGroup.IsManualSort;
        BoardListItemViewModel? current = CurrentPad;
        string addLabel = current is null ? "Add the open pad here" : $"Add \"{Shorten(current.Title)}\" here";
        return
        [
            new SidebarAction("Rename", StartRenameFolderCommand, folder, "F2"),
            new SidebarAction(addLabel, AddCurrentPadToFolderCommand, folder, IsEnabled: current is not null && current.FolderId != folder.Id),
            new SidebarAction("New pad in this folder", CreatePadInFolderCommand, folder),
            new SidebarAction(folder.IsCollapsed ? "Expand" : "Collapse", ToggleFolderCollapsedCommand, folder, "Enter"),
            new SidebarAction("Move folder up", MoveFolderUpCommand, folder, "Alt+↑", IsEnabled: manual && index > 0),
            new SidebarAction("Move folder down", MoveFolderDownCommand, folder, "Alt+↓", IsEnabled: manual && index >= 0 && index < Folders.Count - 1),
            SidebarAction.Separator,
            new SidebarAction("Delete folder (keeps its pads)…", DeleteFolderCommand, folder, "Del"),
        ];
    }

    /// <summary>The "…" menu of a section header: sort choices (remembered), the section's "new" action, collapse.</summary>
    public IReadOnlyList<SidebarAction> GetGroupMenu(SidebarGroupViewModel group)
    {
        List<SidebarAction> items = Enum.GetValues<PadSortMode>()
            .Select(mode => new SidebarAction($"Sort: {SortMenuLabel(mode)}", SetGroupSortCommand, new SidebarSortChoice(group, mode), IsChecked: group.SortMode == mode))
            .ToList();
        items.Add(SidebarAction.Separator);
        if (ReferenceEquals(group, FoldersGroup))
        {
            items.Add(new SidebarAction("New folder…", CreateFolderCommand));
        }
        else if (ReferenceEquals(group, UngroupedSection))
        {
            items.Add(new SidebarAction("New pad", CreateBoardCommand));
        }

        items.Add(new SidebarAction(group.IsCollapsed ? "Expand section" : "Collapse section", ToggleGroupCollapsedCommand, group));
        return items;
    }

    private static string SortMenuLabel(PadSortMode mode) => mode switch
    {
        PadSortMode.Name => "Name",
        PadSortMode.RecentlyEdited => "Recently edited",
        _ => "Manual (drag)"
    };

    /// <summary>Commits sidebar renames in progress and saves a pending pan/zoom before the app closes.</summary>
    private async Task CommitPadEditsForCloseAsync()
    {
        foreach (PadRowViewModel row in AllRows().Where(r => r.IsRenaming).ToList())
        {
            await CommitRenamePadAsync(row);
        }

        foreach (BoardFolderViewModel folder in Folders.Where(f => f.IsRenaming).ToList())
        {
            await CommitRenameFolderAsync(folder);
        }

        Board.FlushPendingViewportSave();
        await FlushTabsSaveAsync();
    }

    // ---------------------------------------------------------------- helpers

    private BoardListItemViewModel? FindPad(Guid id) => Boards.FirstOrDefault(b => b.Id == id);

    private PadSectionViewModel HomeSectionOf(BoardListItemViewModel pad) =>
        pad.FolderId is { } fid && Folders.FirstOrDefault(f => f.Id == fid) is { } folder ? folder.Section : UngroupedSection;

    private IEnumerable<PadRowViewModel> AllRows() =>
        PinnedSection.Rows.Concat(Folders.SelectMany(f => f.Rows)).Concat(UngroupedSection.Rows);

    /// <summary>A row for the parameter: the row itself, or the pad's row in its home section.</summary>
    private PadRowViewModel? ResolveRow(object? parameter) =>
        parameter switch
        {
            PadRowViewModel row => row,
            BoardListItemViewModel pad => HomeSectionOf(pad).Rows.FirstOrDefault(r => ReferenceEquals(r.Pad, pad))
                ?? PinnedSection.Rows.FirstOrDefault(r => ReferenceEquals(r.Pad, pad)),
            _ => CurrentPad is { } current ? ResolveRow(current) : null
        };

    private BoardListItemViewModel? ResolvePad(object? parameter) =>
        parameter switch
        {
            PadRowViewModel row => row.Pad,
            BoardListItemViewModel pad => pad,
            _ => CurrentPad
        };

    private AsyncRelayCommand PadCommand(Func<object?, Task> run, string operation, Func<object?, bool>? canRun = null) =>
        new(run, canRun, ex => ReportFault(operation, ex), allowReentrancy: true);

    private static string Shorten(string text) => text.Length <= 24 ? text : $"{text[..23]}…";
}
