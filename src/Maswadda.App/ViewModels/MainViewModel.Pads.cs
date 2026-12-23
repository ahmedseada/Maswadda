using System.Collections.ObjectModel;
using System.Windows.Input;
using Maswadda.App.Behaviors;
using Maswadda.Application.Models;
using Maswadda.Application.Ports;
using Maswadda.Application.Services;
using Maswadda.Domain.Entities;

namespace Maswadda.App.ViewModels;

/// <summary>
/// Pads sidebar and pad navigation: pinned / folder / ungrouped sections, rename, pin, move, reorder, drag-and-drop,
/// delete, and the Back / Forward history.
/// <para>Every edit goes through a column-scoped workspace call and the sidebar is then re-read from the database, so
/// the sidebar never holds (or writes back) a stale copy of a pad.</para>
/// </summary>
public sealed partial class MainViewModel
{
    private const int MaxHistoryLength = 64;

    private readonly SemaphoreSlim _sidebarGate = new(1, 1);
    private readonly List<Guid> _backStack = [];
    private readonly List<Guid> _forwardStack = [];
    private BoardListItemViewModel? _selectedBoard;
    private Guid? _currentPadId;
    private int _loadSequence;

    private enum PadLoadResult
    {
        Applied,
        Superseded,
        Missing
    }

    /// <summary>All pads (pinned first), used by the collapsed rail and Quick Open.</summary>
    public ObservableCollection<BoardListItemViewModel> Boards { get; } = [];
    public ObservableCollection<BoardFolderViewModel> Folders { get; } = [];
    public PadSectionViewModel PinnedSection { get; } = new(PadSectionRef.Pinned);
    public PadSectionViewModel UngroupedSection { get; } = new(PadSectionRef.Ungrouped);

    public IReadOnlyList<BoardListItemViewModel> PinnedBoards => PinnedSection.Rows.Select(r => r.Pad).ToList();
    public IReadOnlyList<BoardListItemViewModel> UngroupedBoards => UngroupedSection.Rows.Select(r => r.Pad).ToList();
    public string UngroupedHeader => Folders.Count == 0 ? "PADS" : "UNGROUPED";

    /// <summary>
    /// The open pad. Setting it (e.g. from the collapsed rail) navigates; list controls that push null when their
    /// items change are ignored, so the open pad is never lost.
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
                _ = NavigateSafeAsync(value.Id);
            }
        }
    }

    /// <summary>The pad the user is on (the last one asked for, even while it is still loading).</summary>
    public Guid? CurrentPadId => _currentPadId ?? Board.ActiveBoard?.Id;
    public BoardListItemViewModel? CurrentPad => CurrentPadId is { } id ? FindPad(id) : null;

    public string AddCurrentPadToolTip => CurrentPad is { } pad
        ? $"Add the open pad \"{pad.Title}\" to this folder"
        : "Add the open pad to this folder";

    public bool CanGoBackBoard => _backStack.Count > 0;
    public bool CanGoForwardBoard => _forwardStack.Count > 0;
    public string BackBreadcrumbText => _backStack.Count > 0 ? $"← {TitleOf(_backStack[^1])}" : string.Empty;
    public string ForwardBreadcrumbText => _forwardStack.Count > 0 ? $"{TitleOf(_forwardStack[^1])} →" : string.Empty;
    public string BackToolTip => HistoryToolTip("Back to", _backStack, "Alt+← or mouse Back button");
    public string ForwardToolTip => HistoryToolTip("Forward to", _forwardStack, "Alt+→ or mouse Forward button");
    public IReadOnlyList<Guid> BackHistory => _backStack.AsReadOnly();
    public IReadOnlyList<Guid> ForwardHistory => _forwardStack.AsReadOnly();

    public ICommand CreateBoardCommand { get; private set; } = null!;
    public ICommand CreatePadInFolderCommand { get; private set; } = null!;
    public ICommand OpenBoardCommand { get; private set; } = null!;
    public ICommand StartRenameBoardCommand { get; private set; } = null!;
    public ICommand CommitRenameBoardCommand { get; private set; } = null!;
    public ICommand CancelRenameBoardCommand { get; private set; } = null!;
    public ICommand DeleteBoardCommand { get; private set; } = null!;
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
    public ICommand NavigateBackBoardCommand { get; private set; } = null!;
    public ICommand NavigateForwardBoardCommand { get; private set; } = null!;

    private void InitializePadCommands()
    {
        CreateBoardCommand = PadCommand(_ => CreatePadAsync(null), "Create Pad");
        CreatePadInFolderCommand = PadCommand(p => CreatePadAsync(p as BoardFolderViewModel), "Create Pad");
        OpenBoardCommand = PadCommand(p => ResolvePad(p) is { } pad ? NavigateToBoardAsync(pad.Id) : Task.CompletedTask, "Open Pad");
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
        MoveFolderUpCommand = PadCommand(p => p is BoardFolderViewModel f ? EditAsync(() => _workspace.MoveFolderByAsync(f.Id, -1)) : Task.CompletedTask, "Reorder Folder");
        MoveFolderDownCommand = PadCommand(p => p is BoardFolderViewModel f ? EditAsync(() => _workspace.MoveFolderByAsync(f.Id, 1)) : Task.CompletedTask, "Reorder Folder");
        AddCurrentPadToFolderCommand = PadCommand(p => AddCurrentPadToFolderAsync(p as BoardFolderViewModel), "Add Pad to Folder");

        NavigateBackBoardCommand = PadCommand(_ => NavigateHistoryAsync(back: true), "Navigate Back", _ => CanGoBackBoard);
        NavigateForwardBoardCommand = PadCommand(_ => NavigateHistoryAsync(back: false), "Navigate Forward", _ => CanGoForwardBoard);
    }

    // ---------------------------------------------------------------- loading and refreshing

    public async Task InitializeAsync()
    {
        using IOperationHandle op = _operationTracker.Begin("Initializing workspace", "Loading pads & preferences");
        try
        {
            ApplySettings(_settingsService.Current);
            Board defaultBoard = await _workspace.EnsureDefaultBoardAsync();
            await RefreshSidebarAsync();
            await NavigateToBoardAsync(FindPad(defaultBoard.Id)?.Id ?? Boards[0].Id, pushHistory: false);
            op.Complete("Workspace ready");
        }
        catch (Exception ex)
        {
            op.Fail("Failed to initialize workspace", ex);
            ReportFault("Initialize Workspace", ex);
        }
    }

    /// <summary>Re-reads every pad and folder from the database and syncs the sidebar to it.</summary>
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

    /// <summary>Re-sorts the existing pads into the Pinned, folder and Ungrouped sections.</summary>
    public void RebuildSidebarGroups()
    {
        HashSet<Guid> folderIds = Folders.Select(f => f.Id).ToHashSet();
        PinnedSection.SyncRows(PadOrdering.PadsInSection(Boards, p => p.Model, PinnedSection.Reference, folderIds));
        foreach (BoardFolderViewModel folder in Folders)
        {
            folder.Section.SyncRows(PadOrdering.PadsInSection(Boards, p => p.Model, folder.Section.Reference, folderIds));
        }

        UngroupedSection.SyncRows(PadOrdering.PadsInSection(Boards, p => p.Model, UngroupedSection.Reference, folderIds));
        OnPropertyChanged(nameof(PinnedBoards));
        OnPropertyChanged(nameof(UngroupedBoards));
        OnPropertyChanged(nameof(UngroupedHeader));
    }

    private async Task RefreshSidebarCoreAsync()
    {
        IReadOnlyList<Board> boards = await _workspace.GetBoardsAsync();
        IReadOnlyList<BoardFolder> folders = await _workspace.GetFoldersAsync();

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

    // ---------------------------------------------------------------- navigation and history

    public async Task NavigateToBoardAsync(Guid boardId, bool pushHistory = true)
    {
        Guid? current = CurrentPadId;
        if (current == boardId && Board.ActiveBoard?.Id == boardId)
        {
            return;
        }

        if (FindPad(boardId) is null)
        {
            Notifications.Publish("Pad Missing", "That pad was deleted or does not exist.", ToastSeverity.Warning);
            RemoveFromHistory(boardId);
            return;
        }

        bool pushed = false;
        if (pushHistory && current is { } from && from != boardId)
        {
            Push(_backStack, from);
            _forwardStack.Clear();
            pushed = true;
        }

        await GoToAsync(boardId, pushed);
    }

    public async Task SwitchBoardSafeAsync(Guid boardId) => await NavigateSafeAsync(boardId);

    private async Task NavigateSafeAsync(Guid boardId)
    {
        try
        {
            await NavigateToBoardAsync(boardId);
        }
        catch (Exception ex)
        {
            ReportFault("Open Pad", ex);
        }
    }

    private async Task NavigateHistoryAsync(bool back)
    {
        PruneHistory();
        List<Guid> from = back ? _backStack : _forwardStack;
        List<Guid> to = back ? _forwardStack : _backStack;
        if (from.Count == 0)
        {
            return;
        }

        Guid target = from[^1];
        from.RemoveAt(from.Count - 1);
        if (CurrentPadId is { } current && current != target)
        {
            Push(to, current);
        }

        await GoToAsync(target, undoLastPush: false);
    }

    private async Task GoToAsync(Guid boardId, bool undoLastPush)
    {
        _currentPadId = boardId;
        NotifyHistoryChanged();

        PadLoadResult result = await LoadBoardByIdAsync(boardId);
        if (result == PadLoadResult.Missing)
        {
            if (undoLastPush && _backStack.Count > 0)
            {
                _backStack.RemoveAt(_backStack.Count - 1);
            }

            if (_currentPadId == boardId)
            {
                _currentPadId = Board.ActiveBoard?.Id;
            }

            RemoveFromHistory(boardId);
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
        _backStack.RemoveAll(id => id == boardId);
        _forwardStack.RemoveAll(id => id == boardId);
        PruneHistory();
    }

    /// <summary>Drops deleted pads, repeated neighbours, and entries equal to the current pad from the history.</summary>
    private void PruneHistory()
    {
        HashSet<Guid> known = Boards.Select(b => b.Id).ToHashSet();
        foreach (List<Guid> stack in new[] { _backStack, _forwardStack })
        {
            stack.RemoveAll(id => !known.Contains(id));
            for (int i = stack.Count - 1; i > 0; i--)
            {
                if (stack[i] == stack[i - 1])
                {
                    stack.RemoveAt(i);
                }
            }

            while (stack.Count > 0 && stack[^1] == CurrentPadId)
            {
                stack.RemoveAt(stack.Count - 1);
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
    }

    private string HistoryToolTip(string verb, List<Guid> stack, string keys)
    {
        if (stack.Count == 0)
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

        await NavigateToBoardAsync(created.Id);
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

        BoardListItemViewModel pad = row.Pad;
        pad.Title = trimmed;
        await EditAsync(() => _workspace.RenameBoardAsync(pad.Id, trimmed));
        if (Board.ActiveBoard?.Id == pad.Id)
        {
            Board.ActiveBoard.Rename(trimmed, DateTimeOffset.UtcNow);
        }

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
        if (folder is { IsCollapsed: true })
        {
            await SetFolderCollapsedAsync(folder, false);
        }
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

    private Task MovePadWithinSectionAsync(PadRowViewModel? row, int delta) =>
        row is null
            ? Task.CompletedTask
            : EditAsync(() => _workspace.MovePadWithinSectionAsync(row.Pad.Id, row.Section.Reference, delta));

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
    /// Deletes a pad. Deleting a pad that is not open leaves you where you are; deleting the open pad opens its
    /// neighbour in the same section (the next row, else the previous one).
    /// </summary>
    public async Task DeletePadAsync(BoardListItemViewModel pad, PadSectionViewModel? fromSection = null)
    {
        bool wasOpen = CurrentPadId == pad.Id || Board.ActiveBoard?.Id == pad.Id;
        Guid? next = wasOpen ? FindNeighbourPad(pad, fromSection) : null;

        await EditAsync(async () =>
        {
            await _workspace.DeleteBoardAsync(pad.Id);
            if ((await _workspace.GetBoardsAsync()).Count == 0)
            {
                next = (await _workspace.EnsureDefaultBoardAsync()).Id;
                wasOpen = true;
            }
        });

        RemoveFromHistory(pad.Id);
        if (wasOpen)
        {
            if (_currentPadId == pad.Id)
            {
                _currentPadId = null;
            }

            await NavigateToBoardAsync(next is { } id && FindPad(id) is not null ? id : Boards[0].Id, pushHistory: false);
        }

        Notifications.Publish("Pad Deleted", $"Deleted \"{pad.Title}\".", ToastSeverity.Info);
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
            "Name the folder. Then drag pads onto it, or right-click a pad > Move to folder.",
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
        return created is null ? null : Folders.FirstOrDefault(f => f.Id == created.Id);
    }

    private async Task SetFolderCollapsedAsync(BoardFolderViewModel folder, bool collapsed)
    {
        folder.IsCollapsed = collapsed;
        await EditAsync(() => _workspace.SetFolderCollapsedAsync(folder.Id, collapsed));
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
                : $"Delete the folder \"{folder.Name}\"? Its {count} pad(s) are kept and move to Ungrouped.",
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

    // ---------------------------------------------------------------- drag and drop

    private sealed record DropPlan(Func<Task> Execute);

    private Task DropAsync(object? parameter) =>
        parameter is DropRequest request && PlanDrop(request) is { } plan ? plan.Execute() : Task.CompletedTask;

    /// <summary>
    /// Decides what a drop means (null when it is not allowed):
    /// a pad between rows = move it into that row's section at that spot; a pad on a folder header = add it to the
    /// folder; a pad on the Pinned / Ungrouped header = pin it / take it out of its folder; a folder between folders =
    /// reorder folders.
    /// </summary>
    private DropPlan? PlanDrop(DropRequest request) =>
        (request.Payload, request.Target, request.Placement) switch
        {
            (PadRowViewModel source, PadRowViewModel target, DropPlacement.Before or DropPlacement.After)
                when !ReferenceEquals(source.Pad, target.Pad) =>
                new DropPlan(() => DropPadAsync(source.Pad, target.Section, target.Pad.Id, request.Placement == DropPlacement.After)),
            (PadRowViewModel source, PadSectionViewModel section, DropPlacement.Into) =>
                new DropPlan(() => DropPadAsync(source.Pad, section, null, false)),
            (PadRowViewModel source, BoardFolderViewModel folder, DropPlacement.Into) =>
                new DropPlan(() => DropPadAsync(source.Pad, folder.Section, null, false)),
            (BoardFolderViewModel source, BoardFolderViewModel target, DropPlacement.Before or DropPlacement.After)
                when !ReferenceEquals(source, target) =>
                new DropPlan(() => EditAsync(() => _workspace.MoveFolderAsync(source.Id, target.Id, request.Placement == DropPlacement.After))),
            _ => null
        };

    private async Task DropPadAsync(BoardListItemViewModel pad, PadSectionViewModel section, Guid? anchor, bool after)
    {
        await EditAsync(() => _workspace.MovePadAsync(pad.Id, section.Reference, anchor, after));
        if (section.Folder is { IsCollapsed: true } folder)
        {
            await SetFolderCollapsedAsync(folder, false);
        }
    }

    // ---------------------------------------------------------------- menus (rendered generically by the view)

    public IReadOnlyList<SidebarAction> GetPadMenu(PadRowViewModel row)
    {
        BoardListItemViewModel pad = row.Pad;
        int index = row.Section.IndexOf(pad);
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
            new SidebarAction("Open", OpenBoardCommand, pad, "Enter", IsEnabled: !pad.IsActive),
            new SidebarAction("Rename", StartRenameBoardCommand, row, "F2"),
            new SidebarAction("Move to folder", Children: moveTo),
            new SidebarAction(pad.IsPinned ? "Unpin" : "Pin to top", TogglePinBoardCommand, pad),
            new SidebarAction("Move up", MoveBoardUpCommand, row, "Alt+↑", IsEnabled: index > 0),
            new SidebarAction("Move down", MoveBoardDownCommand, row, "Alt+↓", IsEnabled: index >= 0 && index < row.Section.Count - 1),
            SidebarAction.Separator,
            new SidebarAction("Delete pad…", DeleteBoardCommand, row, "Del"),
        ];
    }

    public IReadOnlyList<SidebarAction> GetFolderMenu(BoardFolderViewModel folder)
    {
        int index = Folders.IndexOf(folder);
        BoardListItemViewModel? current = CurrentPad;
        string addLabel = current is null ? "Add the open pad here" : $"Add \"{Shorten(current.Title)}\" here";
        return
        [
            new SidebarAction("Rename", StartRenameFolderCommand, folder, "F2"),
            new SidebarAction(addLabel, AddCurrentPadToFolderCommand, folder, IsEnabled: current is not null && current.FolderId != folder.Id),
            new SidebarAction("New pad in this folder", CreatePadInFolderCommand, folder),
            new SidebarAction(folder.IsCollapsed ? "Expand" : "Collapse", ToggleFolderCollapsedCommand, folder, "Enter"),
            new SidebarAction("Move folder up", MoveFolderUpCommand, folder, "Alt+↑", IsEnabled: index > 0),
            new SidebarAction("Move folder down", MoveFolderDownCommand, folder, "Alt+↓", IsEnabled: index >= 0 && index < Folders.Count - 1),
            SidebarAction.Separator,
            new SidebarAction("Delete folder (keeps its pads)…", DeleteFolderCommand, folder, "Del"),
        ];
    }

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
