using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.Windows.Input;
using Maswadda.App.Behaviors;
using Maswadda.Application.Models;
using Maswadda.Application.Ports;
using Microsoft.Extensions.Logging;

namespace Maswadda.App.ViewModels;

/// <summary>
/// The open-pad tab strip, built on the pad navigation API in MainViewModel.Pads.cs (<see cref="OpenPads"/>,
/// <see cref="ActiveOpenPad"/>, <see cref="OpenPadAsync"/>, per-tab Back / Forward).
/// <list type="bullet">
/// <item>Pinned tabs are compact, kept at the left, and only "Force close all" closes them.</item>
/// <item>Close, Close others / to the right / to the left / all; "Keep current tab open in bulk closes" is one remembered
/// choice of the tab menu: when on, the bulk closes never close the tab you are on, and their labels say so.</item>
/// <item>Closing the last tab shows the "No pad open" panel (nothing is reopened behind your back);
/// Ctrl+Shift+T reopens closed tabs with their place, pin and history.</item>
/// <item>Ctrl+Tab / Ctrl+Shift+Tab go to the next / previous tab by position (the order you see), Ctrl+1–8 pick a
/// tab, Ctrl+9 the last one.</item>
/// <item>Open tabs, pins, order, the active tab and recently closed tabs are restored on restart (ui-state.json).</item>
/// </list>
/// </summary>
public sealed partial class MainViewModel
{
    private readonly ClosedPadTabStack _closedTabs = new();
    private IClipboardPort? _clipboard;
    private bool _keepCurrentTabOnBulkClose;
    private bool _suppressTabsSave;
    private bool _tabsRestored;
    private PadTabsState? _pendingTabsState;
    private Task _tabsSaveTask = Task.CompletedTask;

    /// <summary>Raised by "Reveal in sidebar" after the sidebar and the pad's section are expanded; the view scrolls to the row.</summary>
    public event EventHandler<Guid>? PadRevealRequested;

    public bool HasOpenTabs => OpenPads.Count > 0;

    /// <summary>True when every tab is closed: the canvas shows the "No pad open" panel.</summary>
    public bool HasNoOpenTabs => OpenPads.Count == 0;

    public bool CanReopenClosedTab => _closedTabs.Count > 0;

    /// <summary>Recently closed pads (one entry per pad, newest first) for the "No pad open" panel.</summary>
    public ObservableCollection<ClosedTabItem> RecentlyClosedTabs { get; } = [];

    public bool HasRecentlyClosedTabs => RecentlyClosedTabs.Count > 0;

    public string AllTabsToolTip => OpenPads.Count == 0
        ? "No open tabs"
        : $"All open tabs ({OpenPads.Count}). Click to jump to one.";

    /// <summary>
    /// The tab menu's remembered "Keep current tab open in bulk closes": when on, Close others / to the right / to the
    /// left / all never close the active tab.
    /// </summary>
    public bool KeepCurrentTabOnBulkClose
    {
        get => _keepCurrentTabOnBulkClose;
        set => SetProperty(ref _keepCurrentTabOnBulkClose, value, ScheduleTabsSave);
    }

    public ICommand ActivateTabCommand { get; private set; } = null!;
    public ICommand CloseTabCommand { get; private set; } = null!;
    public ICommand CloseTabsCommand { get; private set; } = null!;
    public ICommand CloseActiveTabCommand { get; private set; } = null!;
    public ICommand ToggleTabPinCommand { get; private set; } = null!;
    public ICommand ReopenClosedTabCommand { get; private set; } = null!;
    public ICommand NextTabCommand { get; private set; } = null!;
    public ICommand PreviousTabCommand { get; private set; } = null!;
    public ICommand GoToTabCommand { get; private set; } = null!;
    public ICommand CopyPadNameCommand { get; private set; } = null!;
    public ICommand RevealPadInSidebarCommand { get; private set; } = null!;
    public ICommand ToggleKeepCurrentTabCommand { get; private set; } = null!;
    public ICommand TabDropCommand { get; private set; } = null!;
    public ICommand OpenBoardInNewTabCommand { get; private set; } = null!;

    // WAVE2-MERGE: B1 — register Next/Previous tab, Close tab (Ctrl+W), Reopen closed tab (Ctrl+Shift+T) and Go to tab 1–9
    // as action descriptors for the command palette; the keys themselves are handled in MainWindow.Tabs.cs.
    private void InitializeTabCommands(IClipboardPort? clipboard)
    {
        _clipboard = clipboard;
        ActivateTabCommand = PadCommand(p => p is OpenPadViewModel tab ? ActivateOpenPadAsync(tab) : Task.CompletedTask, "Switch Tab");
        CloseTabCommand = PadCommand(p => p is OpenPadViewModel tab ? CloseTabsAsync(tab, PadTabCloseKind.Close) : CloseActiveTabAsync(), "Close Tab");
        CloseTabsCommand = PadCommand(p => p is PadTabCloseRequest r ? CloseTabsAsync(r.Tab, r.Kind) : Task.CompletedTask, "Close Tabs");
        CloseActiveTabCommand = PadCommand(_ => CloseActiveTabAsync(), "Close Tab");
        ToggleTabPinCommand = PadCommand(p => { ToggleTabPin(p as OpenPadViewModel ?? ActiveOpenPad); return Task.CompletedTask; }, "Pin Tab");
        ReopenClosedTabCommand = PadCommand(p => ReopenClosedTabAsync(p as ClosedTabItem), "Reopen Closed Tab");
        NextTabCommand = PadCommand(_ => SelectAdjacentTabAsync(1), "Next Tab");
        PreviousTabCommand = PadCommand(_ => SelectAdjacentTabAsync(-1), "Previous Tab");
        GoToTabCommand = PadCommand(p => p is int n ? SelectTabByNumberAsync(n) : Task.CompletedTask, "Go to Tab");
        CopyPadNameCommand = new RelayCommand(p => CopyPadName(p as OpenPadViewModel ?? ActiveOpenPad), onError: ex => ReportFault("Copy Pad Name", ex));
        RevealPadInSidebarCommand = PadCommand(p => RevealPadInSidebarAsync((p as OpenPadViewModel)?.Pad ?? ResolvePad(p)), "Reveal in Sidebar");
        ToggleKeepCurrentTabCommand = new RelayCommand(() => KeepCurrentTabOnBulkClose = !KeepCurrentTabOnBulkClose, onError: ex => ReportFault("Keep Current Tab", ex));
        TabDropCommand = PadCommand(DropOnTabsAsync, "Move Tab", p => p is DropRequest request && PlanTabDrop(request) is not null);
        OpenBoardInNewTabCommand = PadCommand(p => ResolvePad(p) is { } pad ? OpenPadAsync(pad.Id, inNewTab: true) : Task.CompletedTask, "Open in New Tab");

        OpenPads.CollectionChanged += OnOpenPadsChanged;
    }

    // ---------------------------------------------------------------- opening

    /// <summary>Goes to the tab that already shows the pad, otherwise opens the pad in a new tab.</summary>
    public Task ShowPadAsync(Guid padId) => OpenPadAsync(padId, inNewTab: true);

    /// <summary>
    /// A portal card works like a link: it goes to the tab that already shows the pad, otherwise it opens the pad in this
    /// tab, so Back returns to the pad with the portal.
    /// </summary>
    public async Task FollowPortalAsync(Guid padId)
    {
        try
        {
            await OpenPadAsync(padId, inNewTab: FindTab(padId) is not null);
        }
        catch (Exception ex)
        {
            ReportFault("Open Pad", ex);
        }
    }

    /// <summary>The tab that shows a pad: the active one first, when several do.</summary>
    private OpenPadViewModel? FindTab(Guid padId) =>
        ActiveOpenPad is { } active && active.PadId == padId ? active : OpenPads.FirstOrDefault(t => t.PadId == padId);

    /// <summary>Where a brand-new tab goes: right after the active tab, but never inside the pinned zone.</summary>
    private int NewTabIndex()
    {
        int after = ActiveOpenPad is { } active ? OpenPads.IndexOf(active) + 1 : OpenPads.Count;
        return PadTabRules.ClampToZone(PinnedFlags(), after, isPinned: false);
    }

    // ---------------------------------------------------------------- closing

    /// <summary>Ctrl+W: closes the active tab (a pinned tab says how to close it instead).</summary>
    public Task CloseActiveTabAsync() =>
        ActiveOpenPad is { } tab ? CloseTabsAsync(tab, PadTabCloseKind.Close) : Task.CompletedTask;

    /// <summary>The tabs a close action would close, by the shared rules (pinned tabs only go with Force close all).</summary>
    public IReadOnlyList<OpenPadViewModel> PlanTabClose(OpenPadViewModel? anchor, PadTabCloseKind kind) =>
        PlanTabClose(anchor, kind, KeepCurrentTabOnBulkClose);

    private IReadOnlyList<OpenPadViewModel> PlanTabClose(OpenPadViewModel? anchor, PadTabCloseKind kind, bool keepCurrent)
    {
        int anchorIndex = anchor is null ? -1 : OpenPads.IndexOf(anchor);
        int activeIndex = ActiveOpenPad is null ? -1 : OpenPads.IndexOf(ActiveOpenPad);
        return PadTabRules.PlanClose(PinnedFlags(), anchorIndex, activeIndex, kind, keepCurrent).Select(i => OpenPads[i]).ToList();
    }

    /// <summary>
    /// Runs a close action from <paramref name="anchor"/> (the tab that was clicked or right-clicked). Closed tabs go on
    /// the reopen stack; when the active tab closes, the anchor (or the nearest tab) is shown; when none is left, the
    /// "No pad open" panel is shown.
    /// </summary>
    public async Task CloseTabsAsync(OpenPadViewModel? anchor, PadTabCloseKind kind)
    {
        int anchorIndex = anchor is null ? -1 : OpenPads.IndexOf(anchor);
        int activeIndex = ActiveOpenPad is null ? -1 : OpenPads.IndexOf(ActiveOpenPad);
        IReadOnlyList<int> plan = PadTabRules.PlanClose(PinnedFlags(), anchorIndex, activeIndex, kind, KeepCurrentTabOnBulkClose);
        if (plan.Count == 0)
        {
            if (kind == PadTabCloseKind.Close && anchor is { IsPinned: true })
            {
                Notifications.Publish(
                    "Pinned Tab",
                    $"\"{anchor.Pad.Title}\" is a pinned tab, so it stays open. Right-click it > Unpin tab, or use Force close all.",
                    ToastSeverity.Info);
            }

            return;
        }

        int nextIndex = PadTabRules.ChooseActiveAfterClose(OpenPads.Count, plan, activeIndex, anchorIndex);
        OpenPadViewModel? next = nextIndex >= 0 ? OpenPads[nextIndex] : null;

        // Remember right-to-left, so reopening brings them back left-to-right into their old places.
        foreach (int index in plan.OrderByDescending(i => i))
        {
            OpenPadViewModel tab = OpenPads[index];
            _closedTabs.Push(new ClosedPadTab
            {
                PadId = tab.PadId,
                IsPinned = tab.IsPinned,
                Index = index,
                Back = tab.BackStack.ToList(),
                Forward = tab.ForwardStack.ToList()
            });
            OpenPads.RemoveAt(index);
        }

        OnClosedTabsChanged();
        if (next is null)
        {
            ShowNoOpenPad();
        }
        else if (!ReferenceEquals(next, ActiveOpenPad))
        {
            await ActivateOpenPadAsync(next);
        }

        if (plan.Count > 1)
        {
            Notifications.Publish("Tabs Closed", $"Closed {plan.Count} tabs. Ctrl+Shift+T reopens them one by one.", ToastSeverity.Info);
        }
    }

    /// <summary>Closes every tab of a deleted pad (pinned ones too). The pad is gone, so nothing goes on the reopen stack.</summary>
    private async Task CloseTabsOfDeletedPadAsync(Guid padId, Guid? neighbour)
    {
        _closedTabs.ForgetPad(padId);
        OnClosedTabsChanged();

        var doomed = OpenPads.Select((tab, index) => (tab, index)).Where(x => x.tab.PadId == padId).Select(x => x.index).ToList();
        if (doomed.Count == 0)
        {
            return;
        }

        int activeIndex = ActiveOpenPad is null ? -1 : OpenPads.IndexOf(ActiveOpenPad);
        int nextIndex = PadTabRules.ChooseActiveAfterClose(OpenPads.Count, doomed, activeIndex, -1);
        OpenPadViewModel? next = nextIndex >= 0 ? OpenPads[nextIndex] : null;
        bool activeClosed = activeIndex >= 0 && doomed.Contains(activeIndex);
        foreach (int index in doomed.OrderByDescending(i => i))
        {
            OpenPads.RemoveAt(index);
        }

        if (!activeClosed)
        {
            return;
        }

        if (next is not null)
        {
            await ActivateOpenPadAsync(next);
            return;
        }

        // The only tab showed the deleted pad: open its neighbour in the sidebar (as before tabs existed).
        BoardListItemViewModel? fallback = (neighbour is { } id ? FindPad(id) : null) ?? Boards.FirstOrDefault();
        if (fallback is null)
        {
            ShowNoOpenPad();
            return;
        }

        await OpenPadAsync(fallback.Id, inNewTab: true, recordHistory: false);
    }

    /// <summary>No tab is open: the canvas is cleared and the "No pad open" panel shows (pending loads are dropped).</summary>
    private void ShowNoOpenPad()
    {
        Interlocked.Increment(ref _loadSequence);
        ActiveOpenPad = null;
        Preview.Close();
        Board.CancelConnectMode();
        Board.Unload();
        UpdateActivePad();
        NotifyHistoryChanged();
    }

    // ---------------------------------------------------------------- reopening

    /// <summary>
    /// Ctrl+Shift+T: reopens the most recently closed tab (or the chosen one) in its old place, with its pin and history.
    /// If that pad is already open in another tab, that tab is shown instead.
    /// </summary>
    public async Task ReopenClosedTabAsync(ClosedTabItem? item = null)
    {
        ClosedPadTab? entry = item is null
            ? _closedTabs.Pop(id => FindPad(id) is not null)
            : _closedTabs.Remove(item.Entry) && FindPad(item.Entry.PadId) is not null ? item.Entry : null;
        OnClosedTabsChanged();
        if (entry is null || FindPad(entry.PadId) is not { } pad)
        {
            Notifications.Publish("Nothing to Reopen", "No recently closed tab is left to reopen.", ToastSeverity.Info);
            return;
        }

        if (OpenPads.FirstOrDefault(t => t.PadId == entry.PadId) is { } alreadyOpen)
        {
            await ActivateOpenPadAsync(alreadyOpen);
            return;
        }

        HashSet<Guid> known = Boards.Select(b => b.Id).ToHashSet();
        var tab = new OpenPadViewModel(pad) { IsPinned = entry.IsPinned };
        tab.BackStack.AddRange(entry.Back.Where(known.Contains));
        tab.ForwardStack.AddRange(entry.Forward.Where(known.Contains));
        OpenPads.Insert(PadTabRules.ClampToZone(PinnedFlags(), entry.Index, entry.IsPinned), tab);
        await ActivateOpenPadAsync(tab);
    }

    private void OnClosedTabsChanged()
    {
        HashSet<Guid> seen = [];
        List<ClosedTabItem> items = [];
        foreach (ClosedPadTab entry in _closedTabs.MostRecentFirst)
        {
            if (items.Count < 6 && seen.Add(entry.PadId) && FindPad(entry.PadId) is { } pad)
            {
                items.Add(new ClosedTabItem(pad, entry));
            }
        }

        CollectionSync.Sync(RecentlyClosedTabs, items, (a, b) => a == b, b => b);
        OnPropertyChanged(nameof(CanReopenClosedTab));
        OnPropertyChanged(nameof(HasRecentlyClosedTabs));
        ((AsyncRelayCommand)ReopenClosedTabCommand).NotifyCanExecuteChanged();
        ScheduleTabsSave();
    }

    // ---------------------------------------------------------------- pin, reorder, switch

    /// <summary>Pins a tab (it moves to the end of the pinned zone) or unpins it (it moves to the start of the unpinned zone).</summary>
    public void ToggleTabPin(OpenPadViewModel? tab)
    {
        int index = tab is null ? -1 : OpenPads.IndexOf(tab);
        if (index < 0)
        {
            return;
        }

        int pinnedCount = PadTabRules.PinnedCount(PinnedFlags());
        bool pin = !tab!.IsPinned;
        tab.IsPinned = pin;
        int target = pin ? pinnedCount : pinnedCount - 1;
        if (target != index)
        {
            OpenPads.Move(index, target);
        }
        else
        {
            UpdateTabStrip();
            ScheduleTabsSave();
        }
    }

    /// <summary>Moves a tab within its zone (drag and drop); false when the move crosses zones or changes nothing.</summary>
    public bool MoveTab(OpenPadViewModel tab, OpenPadViewModel target, bool after)
    {
        int? to = PadTabRules.PlanMove(PinnedFlags(), OpenPads.IndexOf(tab), OpenPads.IndexOf(target), after);
        if (to is not { } index)
        {
            return false;
        }

        OpenPads.Move(OpenPads.IndexOf(tab), index);
        return true;
    }

    public Task SelectAdjacentTabAsync(int delta)
    {
        int index = PadTabRules.Cycle(OpenPads.Count, ActiveOpenPad is null ? -1 : OpenPads.IndexOf(ActiveOpenPad), delta);
        return index >= 0 ? ActivateOpenPadAsync(OpenPads[index]) : Task.CompletedTask;
    }

    /// <summary>Ctrl+1 to Ctrl+8 pick tabs 1 to 8; Ctrl+9 the last tab.</summary>
    public Task SelectTabByNumberAsync(int number)
    {
        int index = PadTabRules.IndexForNumber(OpenPads.Count, number);
        return index >= 0 ? ActivateOpenPadAsync(OpenPads[index]) : Task.CompletedTask;
    }

    private sealed record TabDropPlan(Func<Task> Execute);

    private Task DropOnTabsAsync(object? parameter) =>
        parameter is DropRequest request && PlanTabDrop(request) is { } plan ? plan.Execute() : Task.CompletedTask;

    /// <summary>
    /// Drops on the strip: a tab between tabs of its own zone reorders it; a tab on the empty end moves it to the end of
    /// its zone; a sidebar pad on a tab or the end opens it in a new tab there (or shows the tab that already has it).
    /// </summary>
    private TabDropPlan? PlanTabDrop(DropRequest request)
    {
        bool[] pinned = PinnedFlags();
        switch (request.Payload, request.Target, request.Placement)
        {
            case (OpenPadViewModel tab, OpenPadViewModel target, DropPlacement.Before or DropPlacement.After)
                when PadTabRules.PlanMove(pinned, OpenPads.IndexOf(tab), OpenPads.IndexOf(target), request.Placement == DropPlacement.After) is not null:
                return new TabDropPlan(() =>
                {
                    MoveTab(tab, target, request.Placement == DropPlacement.After);
                    return Task.CompletedTask;
                });

            case (OpenPadViewModel tab, PadTabDropZone, DropPlacement.Into)
                when PadTabRules.PlanMoveToZoneEnd(pinned, OpenPads.IndexOf(tab)) is { } end:
                return new TabDropPlan(() =>
                {
                    OpenPads.Move(OpenPads.IndexOf(tab), end);
                    return Task.CompletedTask;
                });

            case (PadRowViewModel row, OpenPadViewModel target, DropPlacement.Before or DropPlacement.After):
                int at = OpenPads.IndexOf(target) + (request.Placement == DropPlacement.After ? 1 : 0);
                return new TabDropPlan(() => OpenPadInNewTabAtAsync(row.Pad, at));

            case (PadRowViewModel row, PadTabDropZone, DropPlacement.Into):
                return new TabDropPlan(() => OpenPadInNewTabAtAsync(row.Pad, OpenPads.Count));

            default:
                return null;
        }
    }

    private async Task OpenPadInNewTabAtAsync(BoardListItemViewModel pad, int index)
    {
        if (OpenPads.FirstOrDefault(t => t.PadId == pad.Id) is { } open)
        {
            await ActivateOpenPadAsync(open);
            return;
        }

        var tab = new OpenPadViewModel(pad);
        OpenPads.Insert(PadTabRules.ClampToZone(PinnedFlags(), index, isPinned: false), tab);
        await ActivateOpenPadAsync(tab);
    }

    // ---------------------------------------------------------------- copy, reveal

    private void CopyPadName(OpenPadViewModel? tab)
    {
        if (tab is null)
        {
            return;
        }

        if (_clipboard is null)
        {
            Notifications.Publish("Copy Pad Name", "The clipboard is not available.", ToastSeverity.Warning);
            return;
        }

        _clipboard.SetText(tab.Pad.Title);
        Notifications.Publish("Copied", $"Copied the pad name \"{tab.Pad.Title}\".", ToastSeverity.Success);
    }

    /// <summary>Opens the sidebar, expands the pad's folder and section, and asks the view to scroll to and focus its row.</summary>
    public async Task RevealPadInSidebarAsync(BoardListItemViewModel? pad)
    {
        if (pad is null)
        {
            return;
        }

        IsSidebarOpen = true;
        await RevealSectionAsync(HomeSectionOf(pad));
        PadRevealRequested?.Invoke(this, pad.Id);
    }

    // ---------------------------------------------------------------- menus

    /// <summary>The tab's right-click menu. Labels say exactly what each close does (counts, "keeps current").</summary>
    public IReadOnlyList<SidebarAction> GetTabMenu(OpenPadViewModel tab)
    {
        bool keep = KeepCurrentTabOnBulkClose;
        int forceCount = OpenPads.Count;

        SidebarAction CloseItem(string label, PadTabCloseKind kind)
        {
            IReadOnlyList<OpenPadViewModel> plan = PlanTabClose(tab, kind, keep);
            bool keepsCurrent = keep && ActiveOpenPad is { } active && !plan.Contains(active) &&
                                PlanTabClose(tab, kind, keepCurrent: false).Contains(active);
            if (kind == PadTabCloseKind.All && keepsCurrent)
            {
                label = "Close all but current";
            }
            else if (keepsCurrent)
            {
                label += " (keeps current)";
            }

            if (plan.Count > 0)
            {
                label += $" ({plan.Count})";
            }

            return new SidebarAction(label, CloseTabsCommand, new PadTabCloseRequest(tab, kind), IsEnabled: plan.Count > 0);
        }

        return
        [
            tab.IsPinned
                ? new SidebarAction("Close (pinned tab: unpin it first)", IsEnabled: false)
                : new SidebarAction("Close", CloseTabsCommand, new PadTabCloseRequest(tab, PadTabCloseKind.Close), "Ctrl+W"),
            CloseItem("Close others", PadTabCloseKind.Others),
            CloseItem("Close to the right", PadTabCloseKind.ToTheRight),
            CloseItem("Close to the left", PadTabCloseKind.ToTheLeft),
            CloseItem("Close all", PadTabCloseKind.All),
            new SidebarAction("Keep current tab open in bulk closes", ToggleKeepCurrentTabCommand, IsChecked: keep),
            SidebarAction.Separator,
            new SidebarAction($"Force close all, pinned too ({forceCount})", CloseTabsCommand, new PadTabCloseRequest(tab, PadTabCloseKind.ForceAll), IsEnabled: forceCount > 0),
            SidebarAction.Separator,
            new SidebarAction(tab.IsPinned ? "Unpin tab" : "Pin tab", ToggleTabPinCommand, tab),
            new SidebarAction("Reopen closed tab", ReopenClosedTabCommand, null, "Ctrl+Shift+T", IsEnabled: CanReopenClosedTab),
            SidebarAction.Separator,
            .. ShareMenu(tab.PadId),
            .. DeployMenu(tab.PadId),
            new SidebarAction("Copy pad name", CopyPadNameCommand, tab),
            new SidebarAction("Reveal in sidebar", RevealPadInSidebarCommand, tab),
        ];
    }

    /// <summary>The "▾" list of every open tab (the active one checked; Ctrl+1–8 shown for the first eight).</summary>
    public IReadOnlyList<SidebarAction> GetOpenTabsMenu()
    {
        List<SidebarAction> items = OpenPads
            .Select((tab, i) => new SidebarAction(
                tab.IsPinned ? $"{tab.Pad.Title}  (pinned)" : tab.Pad.Title,
                ActivateTabCommand,
                tab,
                i < 8 ? $"Ctrl+{i + 1}" : i == OpenPads.Count - 1 ? "Ctrl+9" : null,
                IsChecked: tab.IsActive))
            .ToList();
        if (items.Count == 0)
        {
            items.Add(new SidebarAction("No open tabs", IsEnabled: false));
        }

        items.Add(SidebarAction.Separator);
        items.Add(new SidebarAction("Reopen closed tab", ReopenClosedTabCommand, null, "Ctrl+Shift+T", IsEnabled: CanReopenClosedTab));
        return items;
    }

    // ---------------------------------------------------------------- strip state and persistence

    private bool[] PinnedFlags() => OpenPads.Select(t => t.IsPinned).ToArray();

    private void OnOpenPadsChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        UpdateTabStrip();
        UpdateOpenTabIndicators();
        OnPropertyChanged(nameof(HasOpenTabs));
        OnPropertyChanged(nameof(HasNoOpenTabs));
        OnPropertyChanged(nameof(AllTabsToolTip));
        ScheduleTabsSave();
    }

    private void UpdateTabStrip()
    {
        bool seenPinned = false;
        bool seenUnpinned = false;
        for (int i = 0; i < OpenPads.Count; i++)
        {
            OpenPadViewModel tab = OpenPads[i];
            tab.Position = i + 1;
            tab.IsFirstUnpinned = !tab.IsPinned && seenPinned && !seenUnpinned;
            seenPinned |= tab.IsPinned;
            seenUnpinned |= !tab.IsPinned;
        }
    }

    /// <summary>Sidebar rows show a dot for every pad that is open in a tab.</summary>
    private void UpdateOpenTabIndicators()
    {
        HashSet<Guid> open = OpenPads.Select(t => t.PadId).ToHashSet();
        foreach (BoardListItemViewModel pad in Boards)
        {
            pad.IsOpenInTab = open.Contains(pad.Id);
        }
    }

    private PadTabsState BuildTabsState() => new()
    {
        Tabs = OpenPads.Select(t => new PadTabState { PadId = t.PadId, IsPinned = t.IsPinned, Back = t.BackStack.ToList(), Forward = t.ForwardStack.ToList() }).ToList(),
        ActiveIndex = ActiveOpenPad is null ? -1 : OpenPads.IndexOf(ActiveOpenPad),
        KeepCurrentOnBulkClose = KeepCurrentTabOnBulkClose,
        RecentlyClosed = _closedTabs.OldestFirst
    };

    /// <summary>Queues a write of the tab strip; writes run in order and only the newest state is written.</summary>
    private void ScheduleTabsSave()
    {
        // Nothing is written before the last run's tabs are read back, or the empty start-up state would overwrite them.
        if (_uiState is null || _suppressTabsSave || !_tabsRestored)
        {
            return;
        }

        Volatile.Write(ref _pendingTabsState, BuildTabsState());
        _tabsSaveTask = _tabsSaveTask.ContinueWith(_ => WritePendingTabsStateAsync(), TaskScheduler.Default).Unwrap();
    }

    private async Task WritePendingTabsStateAsync()
    {
        if (Interlocked.Exchange(ref _pendingTabsState, null) is not { } state || _uiState is null)
        {
            return;
        }

        try
        {
            await _uiState.SaveAsync(PadTabsState.StorageKey, state).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Could not save the open tabs.");
        }
    }

    /// <summary>Waits until the last queued tab-strip write is on disk (app close, tests).</summary>
    public Task FlushTabsSaveAsync() => _tabsSaveTask;

    /// <summary>Start-up: restores the last run's tabs, or opens <paramref name="defaultPadId"/> when there are none.</summary>
    private async Task RestoreTabsOrOpenAsync(Guid defaultPadId)
    {
        try
        {
            if (!await RestoreTabsAsync())
            {
                await OpenPadAsync(defaultPadId, recordHistory: false);
            }
        }
        finally
        {
            _tabsRestored = true;
            ScheduleTabsSave();
        }
    }

    /// <summary>
    /// Restores the tabs of the last run. False when there is nothing to restore (first run, or every saved pad was
    /// deleted), so the caller opens the default pad; a run that ended with every tab closed restores "No pad open".
    /// </summary>
    private async Task<bool> RestoreTabsAsync()
    {
        if (_uiState is null)
        {
            return false;
        }

        PadTabsState? state;
        try
        {
            state = await _uiState.LoadAsync<PadTabsState>(PadTabsState.StorageKey);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Could not load the open tabs; opening the default pad.");
            return false;
        }

        if (state is null)
        {
            return false;
        }

        HashSet<Guid> known = Boards.Select(b => b.Id).ToHashSet();
        var saved = (state.Tabs ?? []).Select((tab, index) => (tab, index)).Where(x => x.tab is not null && known.Contains(x.tab.PadId)).ToList();
        if (saved.Count == 0 && (state.Tabs?.Count ?? 0) > 0)
        {
            return false;
        }

        _suppressTabsSave = true;
        OpenPadViewModel? active = null;
        try
        {
            _keepCurrentTabOnBulkClose = state.KeepCurrentOnBulkClose;
            OnPropertyChanged(nameof(KeepCurrentTabOnBulkClose));
            _closedTabs.Load((state.RecentlyClosed ?? []).Where(t => t is not null && known.Contains(t.PadId)));

            // Pinned tabs first, keeping their saved order (OrderBy is stable).
            foreach ((PadTabState tab, int index) in saved.OrderBy(x => !x.tab.IsPinned))
            {
                var vm = new OpenPadViewModel(FindPad(tab.PadId)!) { IsPinned = tab.IsPinned };
                vm.BackStack.AddRange((tab.Back ?? []).Where(known.Contains));
                vm.ForwardStack.AddRange((tab.Forward ?? []).Where(known.Contains));
                OpenPads.Add(vm);
                if (index == state.ActiveIndex)
                {
                    active = vm;
                }
            }

            OnClosedTabsChanged();
            if (OpenPads.Count == 0)
            {
                ShowNoOpenPad();
                return true;
            }

            SetActiveOpenPad(active ?? OpenPads[0]);
            PruneHistory();
        }
        finally
        {
            _suppressTabsSave = false;
        }

        await LoadActiveOpenPadAsync(undoLastPush: false);
        return true;
    }
}
