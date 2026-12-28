using Maswadda.App.ViewModels;
using Maswadda.Application.Ai.Commands;
using Maswadda.Application.Ports;
using Maswadda.Application.Services;
using Maswadda.Domain.Entities;
using Maswadda.Domain.Enums;
using Microsoft.Extensions.DependencyInjection;

namespace Maswadda.App.Services;

/// <summary>
/// <see cref="IBoardCommandSurface"/> over the open pad (<see cref="BoardViewModel"/>) and the sidebar
/// (<see cref="MainViewModel"/>). Called on the UI thread; every change is persisted through the same services the
/// toolbar and menus use, so Ask Maswadda changes look and save exactly like manual ones.
/// </summary>
public sealed class BoardCommandSurface : IBoardCommandSurface
{
    private readonly BoardViewModel _board;
    private readonly BoardWorkspaceService _workspace;
    private readonly SpatialSelectionService _selection;
    private readonly ItemCaptureService _capture;
    private readonly IDateTimeProvider _clock;
    private readonly IServiceProvider _services;

    public BoardCommandSurface(
        BoardViewModel board,
        BoardWorkspaceService workspace,
        SpatialSelectionService selection,
        ItemCaptureService capture,
        IDateTimeProvider clock,
        IServiceProvider services)
    {
        _board = board;
        _workspace = workspace;
        _selection = selection;
        _capture = capture;
        _clock = clock;
        _services = services;
    }

    // Resolved lazily: MainViewModel depends (through Quick Open) on the Ask Maswadda view model that uses this surface.
    private MainViewModel? Main => _services.GetService<MainViewModel>();

    /// <inheritdoc />
    public BoardCommandBoardState? CaptureState()
    {
        Board? active = _board.ActiveBoard;
        if (active is null)
        {
            return null;
        }

        List<BoardCommandItemState> items = _board.Items.Select(ToState).ToList();
        List<BoardCommandConnectionState> connections = _board.Connections
            .Select(c => new BoardCommandConnectionState(c.Id, c.Source.Id, c.Target.Id))
            .ToList();

        MainViewModel? main = Main;
        List<BoardCommandPadState> pads = main?.Boards
            .Select(b => new BoardCommandPadState(b.Id, b.Title, b.FolderId, b.Id == active.Id))
            .ToList() ?? [new BoardCommandPadState(active.Id, active.Title, active.FolderId, true)];
        List<BoardCommandFolderState> folders = main?.Folders
            .Select(f => new BoardCommandFolderState(f.Id, f.Name))
            .ToList() ?? [];

        System.Windows.Point center = _board.GetViewportCenterWorld();
        return new BoardCommandBoardState(active.Id, active.Title, items, connections, pads, folders, center.X, center.Y);
    }

    /// <inheritdoc />
    public async Task UpdateItemsAsync(IReadOnlyList<BoardCommandItemState> states, CancellationToken ct = default)
    {
        DateTimeOffset now = _clock.UtcNow;
        List<CanvasItem> changed = [];
        foreach (BoardCommandItemState state in states)
        {
            CanvasItemViewModel? vm = FindItem(state.Id);
            if (vm is null)
            {
                continue;
            }

            CanvasItem model = vm.Model;
            if (Math.Abs(model.Bounds.X - state.X) > 0.01 || Math.Abs(model.Bounds.Y - state.Y) > 0.01)
            {
                model.MoveTo(state.X, state.Y, now);
            }

            if (model.IsCollapsed != state.IsCollapsed)
            {
                model.SetCollapsed(state.IsCollapsed, now);
            }

            if (model.IsTask != state.IsTask || model.IsTaskDone != state.IsTaskDone)
            {
                model.SetTask(state.IsTask, now);
                model.SetTaskDone(state.IsTaskDone, now);
            }

            model.SetAccentColor(state.AccentColor, now);
            model.SetBackgroundColor(state.BackgroundColor, now);
            model.SetBorderColor(state.BorderColor, now);
            model.SetTextColor(state.TextColor, now);
            vm.RefreshFromModel();
            changed.Add(model);
        }

        if (changed.Count > 0)
        {
            await _board.SaveCardsAsync("Change cards", changed);
            _board.NotifyTaskStatsChanged();
        }
    }

    /// <inheritdoc />
    public async Task<Guid> CreateItemAsync(CanvasItemType type, string title, string? text, double x, double y, CancellationToken ct = default)
    {
        System.Windows.Size size = Elements.ElementRegistry.Default.Get(type).DefaultSize;
        System.Windows.Point at = _board.FreeSpot(x, y, size.Width, size.Height);
        CanvasItemViewModel? vm = await _board.CreateElementAtAsync(
            type,
            at.X,
            at.Y,
            title: title,
            textContent: text,
            codeLanguage: type == CanvasItemType.Code ? "plaintext" : null,
            enterEditMode: false);
        return vm?.Id ?? throw new InvalidOperationException("No pad is open.");
    }

    /// <inheritdoc />
    public async Task DeleteCreatedItemsAsync(IReadOnlyList<Guid> itemIds, CancellationToken ct = default)
    {
        HashSet<Guid> ids = [.. itemIds];
        List<CanvasItemViewModel> targets = _board.Items.Where(i => ids.Contains(i.Id)).ToList();
        if (targets.Count == 0)
        {
            return;
        }

        await _selection.DeleteItemsAsync(targets.Select(t => t.Model).ToList(), ct);
        for (int i = _board.Connections.Count - 1; i >= 0; i--)
        {
            ConnectionViewModel conn = _board.Connections[i];
            if (ids.Contains(conn.Source.Id) || ids.Contains(conn.Target.Id))
            {
                conn.Dispose();
                _board.Connections.RemoveAt(i);
            }
        }

        foreach (CanvasItemViewModel vm in targets)
        {
            vm.IsSelected = false;
            vm.Dispose();
            _board.Items.Remove(vm);
        }

        _board.ClearSelection();
        _board.NotifyTaskStatsChanged();
    }

    /// <inheritdoc />
    public async Task<Guid> ConnectAsync(Guid fromItemId, Guid toItemId, CancellationToken ct = default)
    {
        Board active = _board.ActiveBoard ?? throw new InvalidOperationException("No pad is open.");
        CanvasItemViewModel from = FindItem(fromItemId) ?? throw new InvalidOperationException("A card to link no longer exists.");
        CanvasItemViewModel to = FindItem(toItemId) ?? throw new InvalidOperationException("A card to link no longer exists.");
        CanvasConnection connection = await _capture.ConnectItemsAsync(active.Id, from.Id, to.Id, ct: ct);
        _board.Connections.Add(new ConnectionViewModel(connection, from, to));
        return connection.Id;
    }

    /// <inheritdoc />
    public async Task DeleteConnectionAsync(Guid connectionId, CancellationToken ct = default)
    {
        await _capture.DeleteConnectionAsync(connectionId, ct);
        ConnectionViewModel? vm = _board.Connections.FirstOrDefault(c => c.Id == connectionId);
        if (vm is not null)
        {
            vm.Dispose();
            _board.Connections.Remove(vm);
        }
    }

    // WAVE2-MERGE: agent A reworks pads and folders (BoardWorkspaceService.CreateFolderAsync(name, sortOrder?),
    // MoveBoardToFolderAsync(boardId, folderId) with targeted UPDATEs, and a sidebar that re-reads truth after each
    // edit). When merging, call A's workspace methods here and A's sidebar refresh instead of RebuildSidebarGroups.

    /// <inheritdoc />
    public async Task<Guid> CreateFolderAsync(string name, CancellationToken ct = default)
    {
        MainViewModel main = Main ?? throw new InvalidOperationException("The sidebar is not available.");
        BoardFolder folder = await _workspace.CreateFolderAsync(name.Trim(), main.Folders.Count, ct);
        main.Folders.Add(new BoardFolderViewModel(folder));
        main.RebuildSidebarGroups();
        return folder.Id;
    }

    /// <inheritdoc />
    public async Task DeleteFolderAsync(Guid folderId, CancellationToken ct = default)
    {
        MainViewModel main = Main ?? throw new InvalidOperationException("The sidebar is not available.");
        await _workspace.DeleteFolderAsync(folderId, ct);
        BoardFolderViewModel? folder = main.Folders.FirstOrDefault(f => f.Id == folderId);
        if (folder is not null)
        {
            main.Folders.Remove(folder);
        }

        main.RebuildSidebarGroups();
    }

    /// <inheritdoc />
    public async Task MovePadToFolderAsync(Guid padId, Guid? folderId, CancellationToken ct = default)
    {
        MainViewModel main = Main ?? throw new InvalidOperationException("The sidebar is not available.");
        BoardListItemViewModel pad = main.Boards.FirstOrDefault(b => b.Id == padId)
            ?? throw new InvalidOperationException("That pad no longer exists.");
        pad.Model.MoveToFolder(folderId, _clock.UtcNow);
        await _workspace.SaveBoardAsync(pad.Model, ct);
        pad.UpdateModel(pad.Model);
        main.RebuildSidebarGroups();
    }

    private CanvasItemViewModel? FindItem(Guid id) => _board.Items.FirstOrDefault(i => i.Id == id);

    private static BoardCommandItemState ToState(CanvasItemViewModel vm)
    {
        CanvasItem m = vm.Model;
        return new BoardCommandItemState(
            m.Id,
            m.ItemType,
            m.Title,
            m.TextContent,
            m.Bounds.X,
            m.Bounds.Y,
            m.Bounds.Width,
            m.Bounds.Height,
            vm.EffectiveHeight,
            vm.IsSelected,
            m.IsCollapsed,
            m.IsTask,
            m.IsTaskDone,
            m.AccentColor,
            m.BackgroundColor,
            m.BorderColor,
            m.TextColor)
        {
            PanelId = vm.Panel?.Id
        };
    }
}
